using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using FreeVelo.App;
using FreeVelo.Devices.Ble;
using FreeVelo.Devices.Logging;
using FreeVelo.Devices.Session;
using FreeVelo.Devices.Tacx;
using UnityEngine;

namespace FreeVelo.Ble
{
    /// <summary>A device seen while scanning or connected.</summary>
    public sealed class DeviceInfo
    {
        public string Address;
        public string Name;
        public int Rssi;
        public HashSet<Guid> Services = new HashSet<Guid>();

        /// <summary>Connection state, null if not connected.</summary>
        public string State;

        public bool IsConnected => State != null && State != "DISCONNECTED";

        public string Tags
        {
            get
            {
                var tags = new List<string>();
                if (Services.Contains(GattUuids.FromShort(GattUuids.FitnessMachineService))) tags.Add("FTMS");
                if (Services.Contains(TacxFec.Service)) tags.Add("FE-C");
                if (Services.Contains(GattUuids.FromShort(GattUuids.CyclingPowerService))) tags.Add(L.Get("power"));
                if (Services.Contains(GattUuids.FromShort(GattUuids.HeartRateService))) tags.Add("HR");
                return string.Join(" · ", tags);
            }
        }
    }

    /// <summary>
    /// Owns the BLE backend and the <see cref="DeviceHub"/>. Backend callbacks are queued and handled on the Unity thread.
    /// </summary>
    public sealed class BleService : MonoBehaviour, IBleCallbacks, IBleWriter
    {
        private const float TickInterval = 0.25f;

        /// <summary>Enough for a long ride with a message a minute, reconnects and the gear checks of every free ride.</summary>
        private const int MaxLogMessages = 600;

        private static readonly Stopwatch Clock = Stopwatch.StartNew();

        private readonly ConcurrentQueue<Action> _queue = new ConcurrentQueue<Action>();
        private readonly Dictionary<string, DeviceInfo> _devices = new Dictionary<string, DeviceInfo>();
        private readonly List<string> _log = new List<string>();
        private IBleBackend _backend;
        private float _tickTimer;
        private float _scanUntil;

        /// <summary>
        /// Remembered devices that are not connected are searched for again and again: a short scan every
        /// <see cref="AutoScanFirstEvery"/> seconds (a trainer or strap switched on after the app still connects by
        /// itself), less often the longer nothing turns up (up to <see cref="AutoScanMaxEvery"/>): a remembered
        /// device that stays switched off must not keep the radio scanning through a whole ride.
        /// </summary>
        private const float AutoScanFirstEvery = 10f, AutoScanMaxEvery = 60f, AutoScanSeconds = 4f;

        private float _autoScanEvery = AutoScanFirstEvery;

        private float _autoScanTimer;
        private string _lastLogMessage;
        private DateTime _lastLogTime;
        private bool _autoScanning;

        public DeviceHub Hub { get; private set; }

        public IEnumerable<DeviceInfo> Devices =>
            _devices.Values.OrderByDescending(d => d.IsConnected).ThenByDescending(d => d.Services.Count).ThenByDescending(d => d.Rssi);

        public bool IsScanning => Time.time < _scanUntil;

        public IReadOnlyList<string> Log => _log;

        public string BackendName => _backend?.Name ?? "-";

        public string LogFilePath => _backend?.LogFilePath ?? string.Empty;

        /// <summary>
        /// A copy of the BLE log for sharing, with the app's recent messages (start-up times, connections, errors)
        /// on top as "#" comment lines: the log file itself only records the Bluetooth traffic. Falls back to the
        /// log file when the copy cannot be written.
        /// </summary>
        /// <summary>The app's recent messages as plain text, oldest first (for copying or sharing as text).</summary>
        public string AppMessagesText()
        {
            var text = new System.Text.StringBuilder();
            text.Append("FreeVelo ").Append(Application.version).Append(" · ").Append(SystemInfo.deviceModel).Append(" · ").Append(SystemInfo.operatingSystem).Append('\n');
            for (int i = _log.Count - 1; i >= 0; i--) text.Append(_log[i].Replace("\n", " ")).Append('\n');
            return text.ToString();
        }

        public string LogFileForSharing()
        {
            string path = LogFilePath;
            if (string.IsNullOrEmpty(path)) return path;
            try
            {
                // In the app's files (the share provider only serves the app's own files and cache folders).
                string folder = System.IO.Path.Combine(Application.persistentDataPath, "shared-logs");
                System.IO.Directory.CreateDirectory(folder);
                string copy = System.IO.Path.Combine(folder, System.IO.Path.GetFileName(path));
                using (var reader = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite))
                using (var writer = new System.IO.StreamWriter(copy, false))
                {
                    var text = new System.IO.StreamReader(reader).ReadToEnd();
                    int firstBreak = text.IndexOf('\n');
                    // Keep the header line first, then the app messages (oldest first), then the rest of the log.
                    writer.Write(firstBreak >= 0 ? text.Substring(0, firstBreak + 1) : BleLogEntry.Header + "\n");
                    writer.Write("# App messages (oldest first)\n");
                    for (int i = _log.Count - 1; i >= 0; i--) writer.Write("# " + _log[i].Replace("\n", " ") + "\n");
                    writer.Write(firstBreak >= 0 ? text.Substring(firstBreak + 1) : text);
                }

                return copy;
            }
            catch (Exception)
            {
                return path;
            }
        }

        private void Awake()
        {
            Hub = new DeviceHub(this, () => 1000 + Clock.ElapsedMilliseconds);
            Hub.Log += AddLog;
            Hub.ChainGearChanged += AppSettings.SetChainGear;
            ApplySettings();

#if UNITY_ANDROID && !UNITY_EDITOR
            _backend = new AndroidBleBackend();
#elif UNITY_STANDALONE_WIN && !UNITY_EDITOR
            _backend = new WindowsBleBackend();
#else
            _backend = new SimulatedBleBackend();
#endif
            try
            {
                _backend.Initialize(this);
            }
            catch (Exception e)
            {
                AddLog("BLE init failed: " + e.Message);
                UnityEngine.Debug.LogException(e);
            }

            // Reconnect remembered devices: right away, then every few seconds while one of them is missing.
            if (AnyRememberedMissing()) AutoScan(fast: true);
        }

        /// <summary>Applies settings that the hub uses (weight, difficulty, power source).</summary>
        public void ApplySettings()
        {
            Hub.RiderWeightKg = AppSettings.RiderWeightKg;
            Hub.TrainerDifficulty = AppSettings.TrainerDifficulty;
            Hub.PowerSource = AppSettings.PowerSource;
        }

        /// <summary>
        /// Guards the device hub and the ride: normally used on the Unity thread, while the app is in the
        /// background by the Android plugin's ticks (Unity's frame loop is paused then).
        /// </summary>
        public static readonly object Sync = new object();

        private void Update()
        {
            lock (Sync)
            {
                ProcessQueue();
                UpdateOnMainThread();
            }
        }

        private void ProcessQueue()
        {
            while (_queue.TryDequeue(out var action))
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    UnityEngine.Debug.LogException(e);
                }
            }
        }

        /// <summary>One background step (caller holds <see cref="Sync"/>): Bluetooth events and trainer commands.</summary>
        public void BackgroundTick()
        {
            ProcessQueue();
            Hub.Tick();
        }

        /// <summary>Lets the platform call <paramref name="tick"/> regularly while Unity is paused.</summary>
        public void StartBackgroundTicks(Action<float> tick, int intervalMs) => _backend?.StartBackgroundTicks(tick, intervalMs);

        public void StopBackgroundTicks() => _backend?.StopBackgroundTicks();

        private void UpdateOnMainThread()
        {
            _backend?.Update(Time.unscaledDeltaTime);

            if (_scanUntil > 0 && Time.time >= _scanUntil)
            {
                _scanUntil = 0;
                _autoScanning = false;
                _backend?.StopScan();
            }

            // Automatic reconnection: search while a remembered device is missing; stop an automatic search as soon
            // as all of them are there (a search started on the devices page runs its full time).
            bool missing = AnyRememberedMissing();
            if (_autoScanning && !missing) StopScan();
            _autoScanTimer += Time.unscaledDeltaTime;
            if (!missing) _autoScanEvery = AutoScanFirstEvery;
            if (_autoScanTimer >= _autoScanEvery)
            {
                _autoScanTimer = 0;
                if (missing && !IsScanning)
                {
                    AutoScan();
                    _autoScanEvery = Mathf.Min(AutoScanMaxEvery, _autoScanEvery * 1.5f);
                }
            }

            AppSettings.SaveChainGears(); // read in the background or just now

            _tickTimer += Time.unscaledDeltaTime;
            if (_tickTimer >= TickInterval)
            {
                _tickTimer = 0;
                Hub.Tick();
            }
        }

        private void OnDestroy() => _backend?.Dispose();

        // ------------------------------------------------------------------ user actions

        /// <summary>Lets the platform send these writes on its own (app in the background).</summary>
        public void ScheduleBackgroundWrites(IReadOnlyList<ScheduledWrite> writes)
        {
            _backend?.ScheduleWrites(writes);
            if (writes.Count > 0) AddLog($"Background: {writes.Count} trainer commands scheduled");
        }

        public void CancelBackgroundWrites() => _backend?.CancelScheduledWrites();

        public void StartScan(float seconds = 20f)
        {
            if (_autoScanning) _backend?.StopScan(); // the gentle automatic search → a full one
            _autoScanning = false;
            _scanUntil = Time.time + seconds;
            _backend?.StartScan();
        }

        public void StopScan()
        {
            _scanUntil = 0;
            _autoScanning = false;
            _backend?.StopScan();
        }

        /// <summary><paramref name="fast"/>: full scan (at app start, when the rider is waiting to connect).</summary>
        private void AutoScan(bool fast = false)
        {
            _scanUntil = Time.time + AutoScanSeconds;
            _autoScanning = true;
            _backend?.StartScan(lowLatency: fast);
        }

        /// <summary>A remembered device is not connected (nor connecting).</summary>
        private bool AnyRememberedMissing()
        {
            foreach (string address in AppSettings.RememberedDevices)
            {
                if (!_devices.TryGetValue(address, out var d) || !d.IsConnected) return true;
            }

            return false;
        }

        public void Connect(string address)
        {
            AppSettings.RememberDevice(address, true);
            if (_devices.TryGetValue(address, out var d)) d.State = "CONNECTING";
            _backend?.Connect(address);
        }

        public void Disconnect(string address)
        {
            AppSettings.RememberDevice(address, false);
            _backend?.Disconnect(address);
            Hub.Forget(address);
            if (_devices.TryGetValue(address, out var d)) d.State = null;
        }

        public string NameOf(string address) =>
            address != null && _devices.TryGetValue(address, out var d) && !string.IsNullOrEmpty(d.Name) ? d.Name : address ?? L.Get("none");

        public void AddLog(string message)
        {
            // The same message again (e.g. "Bluetooth is switched off" from every automatic search): once is enough.
            if (message == _lastLogMessage && (DateTime.Now - _lastLogTime).TotalMinutes < 10) return;
            _lastLogMessage = message;
            _lastLogTime = DateTime.Now;
            _log.Insert(0, DateTime.Now.ToString("HH:mm:ss ") + message);
            if (_log.Count > MaxLogMessages) _log.RemoveAt(_log.Count - 1);
        }

        // ------------------------------------------------------------------ IBleWriter (DeviceHub → backend)

        bool IBleWriter.Write(string address, Guid characteristic, byte[] data)
        {
            if (_backend == null) return false;
            _backend.Write(address, characteristic, data);
            return true;
        }

        // ------------------------------------------------------------------ IBleCallbacks (any thread → queue)

        void IBleCallbacks.OnScanResult(string address, string name, int rssi, string servicesCsv) => _queue.Enqueue(() =>
        {
            var d = GetOrAdd(address);
            if (!string.IsNullOrEmpty(name)) d.Name = name;
            d.Rssi = rssi;
            foreach (var s in ParseGuids(servicesCsv)) d.Services.Add(s);
            if (!d.IsConnected && AppSettings.RememberedDevices.Contains(address))
            {
                d.State = "CONNECTING";
                _backend.Connect(address);
            }
        });

        void IBleCallbacks.OnConnectionState(string address, string state) => _queue.Enqueue(() =>
        {
            var d = GetOrAdd(address);
            d.State = state == "DISCONNECTED" ? null : state;
            if (state == "DISCONNECTED" || state == "RECONNECTING") Hub.OnDisconnected(address);
            AddLog($"{NameOf(address)}: {state}");
        });

        void IBleCallbacks.OnReady(string address, string servicesCsv) => _queue.Enqueue(() =>
        {
            var d = GetOrAdd(address);
            var services = ParseGuids(servicesCsv).ToList();
            foreach (var s in services) d.Services.Add(s);
            Hub.OnReady(address, services);
            // The gear the bike was in last time, until the trainer shows the present one.
            if (address == Hub.TrainerAddress && AppSettings.ChainGear(address) is double gear) Hub.RememberChainGear(gear);
        });

        void IBleCallbacks.OnData(string address, string characteristic, string hex) => _queue.Enqueue(() =>
        {
            if (Guid.TryParse(characteristic, out var uuid)) Hub.OnData(address, uuid, BleLogEntry.FromHex(hex));
        });

        void IBleCallbacks.OnWriteFailed(string address, string characteristic) => _queue.Enqueue(() =>
        {
            AddLog($"⚠ {NameOf(address)}: Write failed: {characteristic}");
            if (Guid.TryParse(characteristic, out var uuid)) Hub.OnWriteFailed(address, uuid);
        });

        void IBleCallbacks.OnError(string address, string message) => _queue.Enqueue(() =>
            AddLog($"⚠ {(string.IsNullOrEmpty(address) ? string.Empty : NameOf(address) + ": ")}{message}"));

        void IBleCallbacks.OnLog(string address, string message) => _queue.Enqueue(() =>
            AddLog($"{(string.IsNullOrEmpty(address) ? string.Empty : NameOf(address) + ": ")}{message}"));

        private DeviceInfo GetOrAdd(string address)
        {
            if (!_devices.TryGetValue(address, out var d))
            {
                d = new DeviceInfo { Address = address, Name = string.Empty };
                _devices[address] = d;
            }

            return d;
        }

        private static IEnumerable<Guid> ParseGuids(string csv)
        {
            foreach (var part in (csv ?? string.Empty).Split(','))
            {
                if (Guid.TryParse(part.Trim(), out var g)) yield return g;
            }
        }
    }
}
