#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using FreeVelo.Devices.Logging;
using FreeVelo.Devices.Session;
using UnityEngine;

namespace FreeVelo.Ble
{
    /// <summary>
    /// Bluetooth LE on Windows through the native plugin FreeVeloBle.dll (windows/ble, C++/WinRT; Assets/Plugins/x86_64,
    /// downloaded by the editor like the Android plugin). The plugin queues its events; they are fetched every frame.
    /// Writes the same byte log as the Android library (logs/ble-*.csv).
    /// </summary>
    public sealed class WindowsBleBackend : IBleBackend
    {
        private const string Dll = "FreeVeloBle";

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        private static extern int fvble_init();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        private static extern void fvble_start_scan(int lowLatency);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        private static extern void fvble_stop_scan();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
        private static extern void fvble_connect(string address);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
        private static extern void fvble_disconnect(string address);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
        private static extern int fvble_write(string address, string characteristic, byte[] data, int length);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
        private static extern int fvble_poll(StringBuilder buffer, int capacity);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        private static extern void fvble_shutdown();

        private IBleCallbacks _callbacks;
        private StringBuilder _buffer = new StringBuilder(1024);
        private StreamWriter _log;
        private bool _available;

        public string Name => "Windows";

        public string LogFilePath { get; private set; } = string.Empty;

        public void Initialize(IBleCallbacks callbacks)
        {
            _callbacks = callbacks;
            OpenLog();
            int status;
            try
            {
                status = fvble_init();
            }
            catch (DllNotFoundException)
            {
                callbacks.OnError(string.Empty, "FreeVeloBle.dll is missing – Bluetooth is not available");
                return;
            }
            catch (EntryPointNotFoundException)
            {
                callbacks.OnError(string.Empty, "FreeVeloBle.dll is outdated – Bluetooth is not available");
                return;
            }

            _available = status == 0 || status == 3;
            switch (status)
            {
                case 1:
                    callbacks.OnError(string.Empty, "No Bluetooth adapter found");
                    break;
                case 2:
                    callbacks.OnError(string.Empty, "This Bluetooth adapter does not support Bluetooth LE");
                    break;
                case 3:
                    callbacks.OnError(string.Empty, "Bluetooth is switched off");
                    break;
                case -1:
                    callbacks.OnError(string.Empty, "Bluetooth could not be started");
                    break;
            }
        }

        public void StartScan(bool lowLatency = true)
        {
            if (_available) fvble_start_scan(lowLatency ? 1 : 0);
        }

        public void StopScan()
        {
            if (_available) fvble_stop_scan();
        }

        public void Connect(string address)
        {
            if (_available && !string.IsNullOrEmpty(address)) fvble_connect(address);
        }

        public void Disconnect(string address)
        {
            if (_available && !string.IsNullOrEmpty(address)) fvble_disconnect(address);
        }

        public void Write(string address, Guid characteristic, byte[] data)
        {
            if (!_available || fvble_write(address, characteristic.ToString(), data, data.Length) == 0)
            {
                _callbacks.OnWriteFailed(address, characteristic.ToString());
            }
        }

        // The app keeps running in the background on Windows (Run In Background), so Unity's own loop does the work.
        public void ScheduleWrites(IReadOnlyList<ScheduledWrite> writes)
        {
        }

        public void CancelScheduledWrites()
        {
        }

        public void StartBackgroundTicks(Action<float> tick, int intervalMs)
        {
        }

        public void StopBackgroundTicks()
        {
        }

        public void Update(float deltaTime)
        {
            if (!_available) return;
            for (int i = 0; i < 2000; i++)
            {
                int length = fvble_poll(_buffer, _buffer.Capacity);
                if (length == 0) return;
                if (length < 0)
                {
                    _buffer = new StringBuilder(-length + 64);
                    continue;
                }

                Handle(_buffer.ToString(0, Math.Min(length, _buffer.Length)));
            }
        }

        private void Handle(string line)
        {
            string[] f = line.Split('\t');
            if (f.Length < 2) return;
            string address = f[1];
            switch (f[0])
            {
                case "S" when f.Length >= 5:
                    int.TryParse(f[3], out int rssi);
                    _callbacks.OnScanResult(address, f[2], rssi, f[4]);
                    break;
                case "C" when f.Length >= 3:
                    _callbacks.OnConnectionState(address, f[2]);
                    break;
                case "R" when f.Length >= 3:
                    _callbacks.OnReady(address, f[2]);
                    break;
                case "D" when f.Length >= 4:
                    Log(address, f[2], f.Length >= 5 && f[4] == "R" ? 'R' : 'N', f[3]);
                    _callbacks.OnData(address, f[2], f[3]);
                    break;
                case "W" when f.Length >= 4:
                    Log(address, f[2], 'W', f[3]);
                    break;
                case "F" when f.Length >= 3:
                    _callbacks.OnWriteFailed(address, f[2]);
                    break;
                case "E" when f.Length >= 3:
                    _callbacks.OnError(address, f[2]);
                    break;
                case "L" when f.Length >= 3:
                    Comment(address + " " + f[2]);
                    break;
            }
        }

        private void OpenLog()
        {
            try
            {
                string dir = Path.Combine(Application.persistentDataPath, "logs");
                Directory.CreateDirectory(dir);
                LogFilePath = Path.Combine(dir, "ble-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".csv");
                _log = new StreamWriter(LogFilePath, false, new UTF8Encoding(false)) { AutoFlush = true };
                _log.WriteLine(BleLogEntry.Header);
            }
            catch (Exception e)
            {
                Debug.LogWarning("FreeVelo: no BLE byte log – " + e.Message);
                _log = null;
                LogFilePath = string.Empty;
            }
        }

        private void Log(string address, string characteristic, char direction, string hex)
        {
            _log?.WriteLine($"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()},{address},{characteristic},{direction},{hex}");
        }

        private void Comment(string text) => _log?.WriteLine("# " + text);

        public void Dispose()
        {
            if (_available)
            {
                try
                {
                    fvble_shutdown();
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }

            _available = false;
            _log?.Dispose();
            _log = null;
        }
    }
}
#endif
