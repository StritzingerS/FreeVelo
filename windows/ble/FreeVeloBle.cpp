// FreeVelo Bluetooth LE for Windows (C++/WinRT, Windows 10 1809+).
//
// The Windows counterpart of the Kotlin library in android/ble: it only moves bytes (scan, connect, subscribe,
// read, write); the protocols are parsed in C# (FreeVelo.Devices). Unity loads it as a native plugin
// (Assets/Plugins/x86_64/FreeVeloBle.dll) through WindowsBleBackend.cs.
//
// Threading: WinRT events arrive on thread-pool threads. Every GATT operation of a device runs on that device's
// own worker thread, one after the other (like the Android GATT queue). Events for C# are queued here and fetched
// by fvble_poll() on the Unity thread, so no callbacks cross into managed code.
//
// Event format (UTF-16, fields separated by '\t'): type, address, then
//   S  name, rssi, services csv    scan result
//   C  state                       DISCONNECTED, CONNECTING, CONNECTED, READY, RECONNECTING
//   R  services csv                ready (all subscriptions done)
//   D  characteristic, hex, N|R    notification / read value
//   W  characteristic, hex         write sent (for the byte log)
//   F  characteristic              write failed
//   E  message                     error
//   L  message                     log line

#include <windows.h>
#include <combaseapi.h>

#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Foundation.Metadata.h>
#include <winrt/Windows.Devices.Bluetooth.h>
#include <winrt/Windows.Devices.Bluetooth.Advertisement.h>
#include <winrt/Windows.Devices.Bluetooth.GenericAttributeProfile.h>
#include <winrt/Windows.Devices.Radios.h>
#include <winrt/Windows.Storage.Streams.h>

#include <atomic>
#include <chrono>
#include <condition_variable>
#include <cstdint>
#include <cstdio>
#include <deque>
#include <functional>
#include <map>
#include <memory>
#include <mutex>
#include <set>
#include <string>
#include <thread>
#include <vector>

using namespace winrt;
using namespace winrt::Windows::Foundation;
using namespace winrt::Windows::Devices::Bluetooth;
using namespace winrt::Windows::Devices::Bluetooth::Advertisement;
using namespace winrt::Windows::Devices::Bluetooth::GenericAttributeProfile;
using namespace winrt::Windows::Devices::Radios;
using namespace winrt::Windows::Storage::Streams;

#define FVBLE_API extern "C" __declspec(dllexport)

namespace
{
    // ------------------------------------------------------------------------------------------------ UUIDs

    // Characteristics FreeVelo subscribes to, in this order (mirrors GattUuids.SUBSCRIBE in the Android library):
    // the FTMS control point first, its indications must be on before commands are written.
    const wchar_t* const SubscribeOrder[] = {
        L"00002ad9-0000-1000-8000-00805f9b34fb", // FTMS control point
        L"00002ad2-0000-1000-8000-00805f9b34fb", // indoor bike data
        L"00002ada-0000-1000-8000-00805f9b34fb", // fitness machine status
        L"00002ad3-0000-1000-8000-00805f9b34fb", // training status
        L"6e40fec2-b5a3-f393-e0a9-e50e24dcca9e", // Tacx FE-C rx
        L"00002a63-0000-1000-8000-00805f9b34fb", // cycling power measurement
        L"00002a37-0000-1000-8000-00805f9b34fb", // heart rate measurement
        L"00002a19-0000-1000-8000-00805f9b34fb", // battery level
        L"00000004-19ca-4651-86e5-fa29dcdd09d1", // Zwift sync tx
        L"00000002-19ca-4651-86e5-fa29dcdd09d1", // Zwift async
    };

    // Read once after connecting (GattUuids.READ_ON_CONNECT).
    const wchar_t* const ReadOnConnect[] = {
        L"00002acc-0000-1000-8000-00805f9b34fb", // fitness machine feature
        L"00002ad8-0000-1000-8000-00805f9b34fb", // supported power range
        L"00002a19-0000-1000-8000-00805f9b34fb", // battery level
    };

    constexpr auto OpTimeout = std::chrono::seconds(5);
    constexpr auto ConnectTimeout = std::chrono::seconds(20);
    constexpr int ReconnectBaseDelayMs = 2000;
    constexpr int MaxReconnectDelayMs = 30000;

    std::wstring GuidText(const guid& g)
    {
        wchar_t buf[40];
        swprintf_s(buf, L"%08x-%04x-%04x-%02x%02x-%02x%02x%02x%02x%02x%02x", g.Data1, g.Data2, g.Data3, g.Data4[0], g.Data4[1],
                   g.Data4[2], g.Data4[3], g.Data4[4], g.Data4[5], g.Data4[6], g.Data4[7]);
        return buf;
    }

    bool ParseGuid(const std::wstring& text, guid& result)
    {
        unsigned long d1;
        unsigned int d2, d3, b[8];
        if (swscanf_s(text.c_str(), L"%8lx-%4x-%4x-%2x%2x-%2x%2x%2x%2x%2x%2x", &d1, &d2, &d3, &b[0], &b[1], &b[2], &b[3], &b[4], &b[5], &b[6],
                      &b[7]) != 11)
        {
            return false;
        }

        result.Data1 = d1;
        result.Data2 = static_cast<uint16_t>(d2);
        result.Data3 = static_cast<uint16_t>(d3);
        for (int i = 0; i < 8; i++) result.Data4[i] = static_cast<uint8_t>(b[i]);
        return true;
    }

    std::wstring AddressText(uint64_t address)
    {
        wchar_t buf[24];
        swprintf_s(buf, L"%02X:%02X:%02X:%02X:%02X:%02X", static_cast<unsigned>((address >> 40) & 0xFF), static_cast<unsigned>((address >> 32) & 0xFF),
                   static_cast<unsigned>((address >> 24) & 0xFF), static_cast<unsigned>((address >> 16) & 0xFF), static_cast<unsigned>((address >> 8) & 0xFF),
                   static_cast<unsigned>(address & 0xFF));
        return buf;
    }

    bool ParseAddress(const std::wstring& text, uint64_t& result)
    {
        uint64_t value = 0;
        int digits = 0;
        for (wchar_t c : text)
        {
            int v;
            if (c >= L'0' && c <= L'9') v = c - L'0';
            else if (c >= L'a' && c <= L'f') v = c - L'a' + 10;
            else if (c >= L'A' && c <= L'F') v = c - L'A' + 10;
            else if (c == L':' || c == L'-') continue;
            else return false;
            value = (value << 4) | static_cast<uint64_t>(v);
            digits++;
        }

        if (digits != 12) return false;
        result = value;
        return true;
    }

    std::wstring Hex(const uint8_t* data, size_t length)
    {
        static const wchar_t digits[] = L"0123456789abcdef";
        std::wstring text;
        text.reserve(length * 2);
        for (size_t i = 0; i < length; i++)
        {
            text.push_back(digits[data[i] >> 4]);
            text.push_back(digits[data[i] & 0x0F]);
        }

        return text;
    }

    std::wstring Hex(const IBuffer& buffer)
    {
        if (!buffer || buffer.Length() == 0) return std::wstring();
        std::vector<uint8_t> bytes(buffer.Length());
        DataReader::FromBuffer(buffer).ReadBytes(bytes);
        return Hex(bytes.data(), bytes.size());
    }

    struct GuidLess
    {
        bool operator()(const guid& a, const guid& b) const { return memcmp(&a, &b, sizeof(guid)) < 0; }
    };

    /// Tabs and line breaks would break the event format.
    std::wstring Clean(std::wstring text)
    {
        for (auto& c : text)
        {
            if (c == L'\t' || c == L'\r' || c == L'\n') c = L' ';
        }

        return text;
    }

    std::wstring ErrorText(const hresult_error& e)
    {
        wchar_t code[16];
        swprintf_s(code, L"0x%08X", static_cast<unsigned>(e.code().value));
        return Clean(std::wstring(e.message().c_str()) + L" (" + code + L")");
    }

    std::wstring StatusText(GattCommunicationStatus status)
    {
        switch (status)
        {
        case GattCommunicationStatus::Success: return L"success";
        case GattCommunicationStatus::Unreachable: return L"unreachable";
        case GattCommunicationStatus::ProtocolError: return L"protocol error";
        case GattCommunicationStatus::AccessDenied: return L"access denied";
        default: return L"status " + std::to_wstring(static_cast<int>(status));
        }
    }

    // ------------------------------------------------------------------------------------------------ events

    std::mutex g_eventsLock;
    std::deque<std::wstring> g_events;

    void Emit(std::initializer_list<std::wstring> fields)
    {
        std::wstring line;
        bool first = true;
        for (const auto& f : fields)
        {
            if (!first) line.push_back(L'\t');
            line += f;
            first = false;
        }

        std::lock_guard<std::mutex> lock(g_eventsLock);
        if (g_events.size() > 20000) g_events.pop_front(); // nobody polls: do not grow forever
        g_events.push_back(std::move(line));
    }

    void EmitError(const std::wstring& address, const std::wstring& message) { Emit({L"E", address, Clean(message)}); }

    void EmitLog(const std::wstring& address, const std::wstring& message) { Emit({L"L", address, Clean(message)}); }

    template <typename TAsync> bool Wait(const TAsync& op, std::chrono::milliseconds timeout)
    {
        if (op.wait_for(timeout) == AsyncStatus::Completed) return true;
        try
        {
            op.Cancel();
        }
        catch (...)
        {
        }

        return false;
    }

    // ------------------------------------------------------------------------------------------------ device

    /// One remembered device: its link, its characteristics and the worker thread that runs its GATT operations.
    class Device : public std::enable_shared_from_this<Device>
    {
    public:
        Device(uint64_t address, std::wstring text) : _address(address), _text(std::move(text)) {}

        ~Device()
        {
            if (_thread.joinable()) _thread.detach();
        }

        void Start()
        {
            Post([this] { Connect(); });
            // The thread holds the device until it has released the link.
            _thread = std::thread([self = shared_from_this()] { self->Run(); });
            _thread.detach();
        }

        /// Stops the worker, which then drops the link (Windows disconnects once no one holds the device any more).
        /// Does not wait: an operation still running (up to its timeout) must not block the Unity thread.
        void Stop()
        {
            {
                std::lock_guard<std::mutex> lock(_lock);
                if (_stopping) return;
                _stopping = true;
                _queue.clear();
            }

            _wake.notify_all();
        }

        void Write(const guid& characteristic, std::vector<uint8_t> data)
        {
            Post([this, characteristic, data = std::move(data)] { DoWrite(characteristic, data); });
        }

        const std::wstring& Text() const { return _text; }

    private:
        uint64_t _address;
        std::wstring _text;

        std::thread _thread;
        std::mutex _lock;
        std::condition_variable _wake;
        std::deque<std::function<void()>> _queue;
        bool _stopping = false;

        // Touched on the worker thread only (except the event handlers' tokens, revoked there too).
        BluetoothLEDevice _device{nullptr};
        GattSession _session{nullptr};
        std::vector<GattDeviceService> _services;
        std::map<guid, GattCharacteristic, GuidLess> _characteristics;
        std::vector<std::pair<GattCharacteristic, event_token>> _subscriptions;
        event_token _statusToken{};
        event_token _linkToken{};
        std::atomic<bool> _ready{false};
        std::atomic<bool> _setUpPending{false};
        std::atomic<bool> _dropped{false}; // the link went down since the current set-up began
        int _reconnectAttempts = 0;
        std::chrono::steady_clock::time_point _reconnectAt{};
        bool _reconnectScheduled = false;

        void Post(std::function<void()> action)
        {
            {
                std::lock_guard<std::mutex> lock(_lock);
                if (_stopping) return;
                _queue.push_back(std::move(action));
            }

            _wake.notify_all();
        }

        void Run()
        {
            init_apartment(apartment_type::multi_threaded);
            for (;;)
            {
                std::function<void()> action;
                {
                    std::unique_lock<std::mutex> lock(_lock);
                    if (_reconnectScheduled)
                    {
                        _wake.wait_until(lock, _reconnectAt, [this] { return _stopping || !_queue.empty(); });
                    }
                    else
                    {
                        _wake.wait(lock, [this] { return _stopping || !_queue.empty(); });
                    }

                    if (_stopping) break;
                    if (!_queue.empty())
                    {
                        action = std::move(_queue.front());
                        _queue.pop_front();
                    }
                    else if (_reconnectScheduled && std::chrono::steady_clock::now() >= _reconnectAt)
                    {
                        _reconnectScheduled = false;
                        action = [this] { Connect(); };
                    }
                }

                if (!action) continue;
                try
                {
                    action();
                }
                catch (const hresult_error& e)
                {
                    EmitError(_text, L"Bluetooth: " + ErrorText(e));
                }
                catch (...)
                {
                    EmitError(_text, L"Bluetooth: unexpected error");
                }
            }

            Release();
            Emit({L"C", _text, L"DISCONNECTED"});
            uninit_apartment();
        }

        /// Opens the device and sets it up; on failure tries again later (2 s, 4 s … 30 s).
        void Connect()
        {
            if (!Guarded([this] { return Open() && SetUp(); })) ScheduleReconnect();
        }

        /// A WinRT exception counts as a failure, so that it leads to another attempt too.
        template <typename TAction> bool Guarded(TAction action)
        {
            try
            {
                return action();
            }
            catch (const hresult_error& e)
            {
                EmitError(_text, L"Connecting: " + ErrorText(e));
                return false;
            }
            catch (...)
            {
                EmitError(_text, L"Connecting: unexpected error");
                return false;
            }
        }

        bool Open()
        {
            Emit({L"C", _text, _reconnectAttempts == 0 ? L"CONNECTING" : L"RECONNECTING"});
            Release();

            auto open = BluetoothLEDevice::FromBluetoothAddressAsync(_address);
            if (Wait(open, ConnectTimeout)) _device = open.GetResults(); // once: a second call may return nothing
            if (!_device)
            {
                EmitError(_text, L"Device not found, trying again");
                return false;
            }

            std::weak_ptr<Device> weak = weak_from_this();
            _statusToken = _device.ConnectionStatusChanged([weak](const BluetoothLEDevice& sender, const IInspectable&) {
                if (auto self = weak.lock()) self->OnStatusChanged(sender.ConnectionStatus());
            });

            if (Metadata::ApiInformation::IsEventPresent(L"Windows.Devices.Bluetooth.BluetoothLEDevice", L"ConnectionParametersChanged"))
            {
                _linkToken = _device.ConnectionParametersChanged([weak](const BluetoothLEDevice& sender, const IInspectable&) {
                    if (auto self = weak.lock()) self->LogLinkParameters(sender);
                });
            }

            // Keeps the link up and lets Windows reconnect on its own after a drop.
            try
            {
                auto sessionOp = GattSession::FromDeviceIdAsync(_device.BluetoothDeviceId());
                if (Wait(sessionOp, OpTimeout))
                {
                    _session = sessionOp.GetResults();
                    if (_session) _session.MaintainConnection(true);
                }
            }
            catch (const hresult_error& e)
            {
                EmitLog(_text, L"No GATT session: " + ErrorText(e));
            }

            return true;
        }

        /// Discovers services, subscribes and reads like the Android library, then reports READY.
        bool SetUp()
        {
            _setUpPending = false;
            _ready = false;
            _dropped = false;
            DropSubscriptions();
            _characteristics.clear();
            for (auto& s : _services)
            {
                try
                {
                    s.Close();
                }
                catch (...)
                {
                }
            }

            _services.clear();

            // Uncached: the first call connects; a stale cache would hide services after a firmware update.
            auto servicesOp = _device.GetGattServicesAsync(BluetoothCacheMode::Uncached);
            if (!Wait(servicesOp, ConnectTimeout))
            {
                EmitError(_text, L"Service discovery timed out");
                return false;
            }

            auto servicesResult = servicesOp.GetResults();
            if (servicesResult.Status() != GattCommunicationStatus::Success)
            {
                EmitError(_text, L"Service discovery failed: " + StatusText(servicesResult.Status()));
                return false;
            }

            Emit({L"C", _text, L"CONNECTED"});

            std::wstring servicesCsv;
            std::wstring layout = L"GATT:";
            for (const auto& service : servicesResult.Services())
            {
                _services.push_back(service);
                std::wstring uuid = GuidText(service.Uuid());
                if (!servicesCsv.empty()) servicesCsv += L",";
                servicesCsv += uuid;
                layout += L" [" + uuid + L"]";

                auto charsOp = service.GetCharacteristicsAsync(BluetoothCacheMode::Uncached);
                if (!Wait(charsOp, OpTimeout)) continue;
                auto charsResult = charsOp.GetResults();
                if (charsResult.Status() != GattCommunicationStatus::Success) continue;
                for (const auto& ch : charsResult.Characteristics())
                {
                    _characteristics.emplace(ch.Uuid(), ch);
                    layout += L" " + GuidText(ch.Uuid());
                }
            }

            EmitLog(_text, layout);

            // "Success" with an empty list happens on a disturbed link (seen on Android, see LinkCheck.kt): the device
            // would look ready and stay silent, so it counts as a failed set-up.
            if (_characteristics.empty())
            {
                EmitError(_text, L"No services found, reconnecting");
                return false;
            }

            LogLinkParameters(_device);

            for (const wchar_t* text : SubscribeOrder)
            {
                guid uuid;
                ParseGuid(text, uuid);
                auto it = _characteristics.find(uuid);
                if (it == _characteristics.end()) continue;
                Subscribe(it->second);
            }

            for (const wchar_t* text : ReadOnConnect)
            {
                guid uuid;
                ParseGuid(text, uuid);
                auto it = _characteristics.find(uuid);
                if (it == _characteristics.end()) continue;
                Read(it->second);
            }

            // Lost during the set-up, maybe already back: the subscriptions are gone, so it would stay silent.
            _ready = true;
            if (_dropped || _device.ConnectionStatus() != BluetoothConnectionStatus::Connected)
            {
                _ready = false;
                EmitError(_text, L"Connection lost during the set-up");
                return false;
            }

            // Windows may have reconnected before our own next attempt was due: that would drop the working link.
            {
                std::lock_guard<std::mutex> lock(_lock);
                _reconnectScheduled = false;
            }

            _reconnectAttempts = 0;
            Emit({L"C", _text, L"READY"});
            Emit({L"R", _text, servicesCsv});
            return true;
        }

        void Subscribe(const GattCharacteristic& ch)
        {
            auto props = ch.CharacteristicProperties();
            bool notify = (props & GattCharacteristicProperties::Notify) == GattCharacteristicProperties::Notify;
            bool indicate = (props & GattCharacteristicProperties::Indicate) == GattCharacteristicProperties::Indicate;
            if (!notify && !indicate) return;

            std::weak_ptr<Device> weak = weak_from_this();
            std::wstring uuid = GuidText(ch.Uuid());
            auto token = ch.ValueChanged([weak, uuid](const GattCharacteristic&, const GattValueChangedEventArgs& args) {
                if (auto self = weak.lock()) Emit({L"D", self->_text, uuid, Hex(args.CharacteristicValue()), L"N"});
            });
            _subscriptions.emplace_back(ch, token);

            auto value = notify ? GattClientCharacteristicConfigurationDescriptorValue::Notify
                                : GattClientCharacteristicConfigurationDescriptorValue::Indicate;
            auto op = ch.WriteClientCharacteristicConfigurationDescriptorWithResultAsync(value);
            if (!Wait(op, OpTimeout))
            {
                EmitError(_text, L"Subscribing timed out: " + uuid);
                return;
            }

            auto status = op.GetResults().Status();
            if (status != GattCommunicationStatus::Success) EmitError(_text, L"Subscribing failed: " + uuid + L" (" + StatusText(status) + L")");
        }

        void Read(const GattCharacteristic& ch)
        {
            if ((ch.CharacteristicProperties() & GattCharacteristicProperties::Read) != GattCharacteristicProperties::Read) return;
            auto op = ch.ReadValueAsync(BluetoothCacheMode::Uncached);
            if (!Wait(op, OpTimeout)) return;
            auto result = op.GetResults();
            if (result.Status() == GattCommunicationStatus::Success) Emit({L"D", _text, GuidText(ch.Uuid()), Hex(result.Value()), L"R"});
        }

        void DoWrite(const guid& uuid, const std::vector<uint8_t>& data)
        {
            std::wstring uuidText = GuidText(uuid);
            auto it = _characteristics.find(uuid);
            if (!_ready || it == _characteristics.end())
            {
                Emit({L"F", _text, uuidText});
                return;
            }

            Emit({L"W", _text, uuidText, Hex(data.data(), data.size())});
            DataWriter writer;
            writer.WriteBytes(array_view<const uint8_t>(data.data(), data.data() + data.size()));
            auto props = it->second.CharacteristicProperties();
            auto option = (props & GattCharacteristicProperties::Write) == GattCharacteristicProperties::Write ? GattWriteOption::WriteWithResponse
                                                                                                                : GattWriteOption::WriteWithoutResponse;
            auto op = it->second.WriteValueWithResultAsync(writer.DetachBuffer(), option);
            if (!Wait(op, OpTimeout))
            {
                EmitError(_text, L"Write timed out: " + uuidText);
                Emit({L"F", _text, uuidText});
                return;
            }

            auto status = op.GetResults().Status();
            if (status != GattCommunicationStatus::Success)
            {
                EmitError(_text, L"Write failed: " + uuidText + L" (" + StatusText(status) + L")");
                Emit({L"F", _text, uuidText});
            }
        }

        /// What Windows and the device agreed on, for the log (Windows 11, like onConnectionUpdated on Android): interval in
        /// units of 1.25 ms, supervision timeout in units of 10 ms.
        ///
        /// Nothing is asked for, unlike on Android. With Windows held to the short interval (ThroughputOptimized) a Tacx
        /// Neo 2 hung up every 95 s for a whole ride (26 Dec 2026), while the heart rate strap, for which nothing was asked,
        /// stayed connected. 95 s is 5 + 3 x 30 s: how long a device with Nordic's usual settings asks for an interval of
        /// its own before it gives up and disconnects.
        void LogLinkParameters(const BluetoothLEDevice& device)
        {
            try
            {
                if (!Metadata::ApiInformation::IsMethodPresent(L"Windows.Devices.Bluetooth.BluetoothLEDevice", L"GetConnectionParameters")) return;
                auto link = device.GetConnectionParameters();
                if (!link) return;
                wchar_t text[96];
                swprintf_s(text, L"Link: connection interval %.2f ms, latency %u, timeout %u ms", link.ConnectionInterval() * 1.25,
                           static_cast<unsigned>(link.ConnectionLatency()), static_cast<unsigned>(link.LinkTimeout()) * 10);
                EmitLog(_text, text);
            }
            catch (...)
            {
                // Only for the log.
            }
        }

        void OnStatusChanged(BluetoothConnectionStatus status)
        {
            if (status == BluetoothConnectionStatus::Disconnected)
            {
                _dropped = true;
                if (_ready.exchange(false)) Emit({L"C", _text, L"RECONNECTING"});
                return;
            }

            // Windows reconnected on its own (MaintainConnection): subscriptions of unbonded devices are gone, set up again.
            if (!_ready && !_setUpPending.exchange(true))
            {
                Post([this] {
                    _setUpPending = false;
                    if (!_ready && _device && _device.ConnectionStatus() == BluetoothConnectionStatus::Connected && !Guarded([this] { return SetUp(); }))
                    {
                        ScheduleReconnect();
                    }
                });
            }
        }

        void ScheduleReconnect()
        {
            int delay = ReconnectBaseDelayMs << (_reconnectAttempts < 4 ? _reconnectAttempts : 4);
            if (delay > MaxReconnectDelayMs) delay = MaxReconnectDelayMs;
            _reconnectAttempts++;
            Emit({L"C", _text, L"RECONNECTING"});
            std::lock_guard<std::mutex> lock(_lock);
            _reconnectScheduled = true;
            _reconnectAt = std::chrono::steady_clock::now() + std::chrono::milliseconds(delay);
        }

        void DropSubscriptions()
        {
            for (auto& [ch, token] : _subscriptions)
            {
                try
                {
                    ch.ValueChanged(token);
                }
                catch (...)
                {
                }
            }

            _subscriptions.clear();
        }

        void Release()
        {
            _ready = false;
            DropSubscriptions();
            _characteristics.clear();
            for (auto& s : _services)
            {
                try
                {
                    s.Close();
                }
                catch (...)
                {
                }
            }

            _services.clear();
            if (_session)
            {
                try
                {
                    _session.MaintainConnection(false);
                    _session.Close();
                }
                catch (...)
                {
                }

                _session = nullptr;
            }

            if (_device)
            {
                try
                {
                    _device.ConnectionStatusChanged(_statusToken);
                    if (_linkToken) _device.ConnectionParametersChanged(_linkToken);
                    _device.Close();
                }
                catch (...)
                {
                }

                _device = nullptr;
                _linkToken = {};
            }
        }
    };

    // ------------------------------------------------------------------------------------------------ manager

    std::mutex g_lock;
    std::map<uint64_t, std::shared_ptr<Device>> g_devices;
    BluetoothLEAdvertisementWatcher g_watcher{nullptr};
    event_token g_receivedToken{};
    event_token g_stoppedToken{};
    bool g_initialized = false;

    struct SeenDevice
    {
        std::wstring name;
        std::set<std::wstring> services;
        std::chrono::steady_clock::time_point lastReport{};
        std::wstring lastReported;
    };

    std::mutex g_seenLock;
    std::map<uint64_t, SeenDevice> g_seen;

    void OnAdvertisement(const BluetoothLEAdvertisementReceivedEventArgs& args)
    {
        uint64_t address = args.BluetoothAddress();
        auto ad = args.Advertisement();
        std::wstring name = Clean(std::wstring(ad.LocalName().c_str()));
        std::wstring report;
        {
            std::lock_guard<std::mutex> lock(g_seenLock);
            auto& seen = g_seen[address];
            // The name often only comes in the scan response, the services only in the advertisement: merge them.
            if (!name.empty()) seen.name = name;
            for (const auto& uuid : ad.ServiceUuids()) seen.services.insert(GuidText(uuid));

            std::wstring csv;
            for (const auto& s : seen.services)
            {
                if (!csv.empty()) csv += L",";
                csv += s;
            }

            // At most twice a second per device, unless something new turned up.
            auto now = std::chrono::steady_clock::now();
            std::wstring key = seen.name + L"|" + csv;
            if (key == seen.lastReported && now - seen.lastReport < std::chrono::milliseconds(500)) return;
            seen.lastReport = now;
            seen.lastReported = key;
            report = seen.name + L"\t" + std::to_wstring(args.RawSignalStrengthInDBm()) + L"\t" + csv;
        }

        Emit({L"S", AddressText(address), report});
    }

    std::shared_ptr<Device> Find(const wchar_t* addressText, uint64_t& address)
    {
        if (!addressText || !ParseAddress(addressText, address)) return nullptr;
        std::lock_guard<std::mutex> lock(g_lock);
        auto it = g_devices.find(address);
        return it == g_devices.end() ? nullptr : it->second;
    }
}

// ---------------------------------------------------------------------------------------------------- C API

/// Returns 0 when Bluetooth LE can be used, 1 without an adapter, 2 without LE support, 3 when Bluetooth is off
/// (still usable once it is switched on), -1 on other errors.
FVBLE_API int fvble_init()
{
    // Runs on its own MTA thread: the caller (Unity's main thread) may be an STA, which must not block on WinRT.
    int result = -1;
    std::thread worker([&result] {
        init_apartment(apartment_type::multi_threaded);
        // Keeps the MTA (and with it the watcher) alive after this thread ends.
        static CO_MTA_USAGE_COOKIE mtaCookie = nullptr;
        if (!mtaCookie) CoIncrementMTAUsage(&mtaCookie);
        try
        {
            result = 0;
            auto adapterOp = BluetoothAdapter::GetDefaultAsync();
            BluetoothAdapter adapter{nullptr};
            if (Wait(adapterOp, std::chrono::seconds(5))) adapter = adapterOp.GetResults();
            if (!adapter)
            {
                result = 1;
                return;
            }

            if (!adapter.IsLowEnergySupported())
            {
                result = 2;
                return;
            }

            auto radioOp = adapter.GetRadioAsync();
            Radio radio{nullptr};
            if (Wait(radioOp, std::chrono::seconds(5))) radio = radioOp.GetResults();
            if (radio && radio.State() != RadioState::On) result = 3;

            std::lock_guard<std::mutex> lock(g_lock);
            if (g_initialized) return;
            g_watcher = BluetoothLEAdvertisementWatcher();
            g_receivedToken = g_watcher.Received([](const BluetoothLEAdvertisementWatcher&, const BluetoothLEAdvertisementReceivedEventArgs& args) {
                try
                {
                    OnAdvertisement(args);
                }
                catch (...)
                {
                }
            });
            g_stoppedToken = g_watcher.Stopped([](const BluetoothLEAdvertisementWatcher&, const BluetoothLEAdvertisementWatcherStoppedEventArgs& args) {
                auto error = args.Error();
                if (error == BluetoothError::RadioNotAvailable) EmitError(L"", L"Bluetooth is switched off");
                else if (error != BluetoothError::Success) EmitError(L"", L"Scan stopped (error " + std::to_wstring(static_cast<int>(error)) + L")");
            });
            g_initialized = true;
        }
        catch (const hresult_error& e)
        {
            EmitError(L"", L"Bluetooth adapter: " + ErrorText(e));
            result = -1;
        }
        catch (...)
        {
            result = -1;
        }
    });
    worker.join();
    return result;
}

/// No filter: some trainers do not advertise all their services (as on Android).
FVBLE_API void fvble_start_scan(int lowLatency)
{
    std::lock_guard<std::mutex> lock(g_lock);
    if (!g_watcher) return;
    try
    {
        if (g_watcher.Status() == BluetoothLEAdvertisementWatcherStatus::Started) return;
        // Active: asks for the scan response, which carries the name of most trainers and sensors.
        g_watcher.ScanningMode(BluetoothLEScanningMode::Active);
        (void)lowLatency;
        g_watcher.Start();
    }
    catch (const hresult_error& e)
    {
        EmitError(L"", L"Scan: " + ErrorText(e));
    }
}

FVBLE_API void fvble_stop_scan()
{
    std::lock_guard<std::mutex> lock(g_lock);
    if (!g_watcher) return;
    try
    {
        g_watcher.Stop();
    }
    catch (...)
    {
    }
}

FVBLE_API void fvble_connect(const wchar_t* addressText)
{
    uint64_t address = 0;
    if (Find(addressText, address)) return; // already connected or trying
    if (!addressText || !ParseAddress(addressText, address))
    {
        EmitError(addressText ? addressText : L"", L"Not a Bluetooth address");
        return;
    }

    auto device = std::make_shared<Device>(address, AddressText(address));
    {
        std::lock_guard<std::mutex> lock(g_lock);
        if (g_devices.count(address)) return;
        g_devices[address] = device;
    }

    device->Start();
}

FVBLE_API void fvble_disconnect(const wchar_t* addressText)
{
    uint64_t address = 0;
    auto device = Find(addressText, address);
    if (!device) return;
    {
        std::lock_guard<std::mutex> lock(g_lock);
        g_devices.erase(address);
    }

    device->Stop();
}

/// Queues a write; 0 if the device is not connected (nothing is sent then).
FVBLE_API int fvble_write(const wchar_t* addressText, const wchar_t* characteristic, const uint8_t* data, int length)
{
    uint64_t address = 0;
    auto device = Find(addressText, address);
    guid uuid;
    if (!device || !characteristic || !ParseGuid(characteristic, uuid) || length < 0 || (length > 0 && !data)) return 0;
    device->Write(uuid, std::vector<uint8_t>(data, data + length));
    return 1;
}

/// Copies the next event into buffer (UTF-16, zero terminated). Returns its length, 0 if there is none, or minus
/// the needed capacity if the buffer is too small (the event stays queued).
FVBLE_API int fvble_poll(wchar_t* buffer, int capacity)
{
    std::lock_guard<std::mutex> lock(g_eventsLock);
    if (g_events.empty()) return 0;
    const auto& next = g_events.front();
    int needed = static_cast<int>(next.size()) + 1;
    if (!buffer || capacity < needed) return -needed;
    wmemcpy(buffer, next.c_str(), next.size());
    buffer[next.size()] = 0;
    int length = static_cast<int>(next.size());
    g_events.pop_front();
    return length;
}

FVBLE_API void fvble_shutdown()
{
    std::map<uint64_t, std::shared_ptr<Device>> devices;
    {
        std::lock_guard<std::mutex> lock(g_lock);
        devices.swap(g_devices);
        if (g_watcher)
        {
            try
            {
                g_watcher.Stop();
                g_watcher.Received(g_receivedToken);
                g_watcher.Stopped(g_stoppedToken);
            }
            catch (...)
            {
            }

            g_watcher = nullptr;
        }

        g_initialized = false;
    }

    for (auto& [address, device] : devices) device->Stop();
    {
        std::lock_guard<std::mutex> lock(g_seenLock);
        g_seen.clear();
    }

    std::lock_guard<std::mutex> lock(g_eventsLock);
    g_events.clear();
}

/// Version of this library, so the app can tell an outdated plugin apart.
FVBLE_API int fvble_version() { return 1; }
