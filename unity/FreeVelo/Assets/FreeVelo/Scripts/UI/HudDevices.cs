using System.Linq;
using FreeVelo.App;
using FreeVelo.Ble;
using FreeVelo.Core.Ui;
using FreeVelo.Devices.Zwift;
using UnityEngine;
using UnityEngine.UIElements;

namespace FreeVelo.UI
{
    /// <summary>Devices page (UI Toolkit): your setup, nearby devices, the BLE log.</summary>
    public sealed partial class Hud
    {
        private void BuildDevicesPage(VisualElement page, Binder b)
        {
            page.Add(Kit.Dynamic(b, () => _ble.IsScanning ? "scan" : "idle", (box, _) =>
            {
                bool scanning = _ble.IsScanning;
                box.Add(Kit.PageHeader(L.Get("devices"), _ble.BackendName, Kit.Button(scanning ? L.Get("stop_scan") : L.Get("scan"), () =>
                {
                    if (_ble.IsScanning) _ble.StopScan();
                    else _ble.StartScan();
                    b.Run();
                }, scanning ? ButtonKind.Secondary : ButtonKind.Primary, scanning ? Icon.Stop : Icon.Search)));
            }));

            // Your setup: trainer, power meter, heart rate, Zwift Click.
            var setup = Kit.Grid(230);
            var hub = _ble.Hub;
            setup.Add(RoleCard(b, Icon.Trainer, L.Get("trainer"), () => hub.TrainerAddress, () => hub.TrainerAddress != null ? ProtocolName(hub.TrainerProtocol.ToString()) : null));
            setup.Add(RoleCard(b, Icon.Bolt, L.Get("power_meter"), () => hub.PowerMeterAddress, () => null));
            setup.Add(RoleCard(b, Icon.Heart, L.Get("heart_rate"), () => hub.HeartRateSource, () => null));
            setup.Add(Kit.Dynamic(b, ControllerKey, (box, _) => box.Add(ControllerCard())));
            page.Add(setup);

            // Nearby devices
            page.Add(Section(L.Get("nearby"), Kit.Button(b, () => _showLog ? L.Get("hide_log") : L.Get("show_log"), () => _showLog = !_showLog, () => ButtonKind.Ghost)));
            page.Add(Kit.Dynamic(b, () => string.Join(";", NearbyDevices().Select(d => $"{d.Address}|{d.Name}|{d.State}|{d.Services.Count}")) + L.Stretch, (box, bb) =>
            {
                var devices = NearbyDevices().ToList();
                if (devices.Count == 0)
                {
                    box.Add(Kit.Empty(Icon.Bluetooth, L.Get("no_devices")));
                    return;
                }

                foreach (var d in devices) box.Add(DeviceRow(bb, d));
            }));

            page.Add(Kit.Dynamic(b, () => _showLog + "|" + string.IsNullOrEmpty(_ble.LogFilePath), (box, bb) =>
            {
                if (_showLog) box.Add(LogBox(bb));
            }));
        }

        /// <summary>Connected first, then by kind and name: a steady order (signal strength only changes the bars).</summary>
        private System.Collections.Generic.IEnumerable<DeviceInfo> NearbyDevices() =>
            _ble.Devices.OrderByDescending(d => d.IsConnected).ThenByDescending(d => d.Services.Count).ThenBy(d => d.Name ?? d.Address);

        private VisualElement RoleCard(Binder b, Icon icon, string label, System.Func<string> address, System.Func<string> detail) =>
            Kit.Dynamic(b, () => address() + "|" + detail(), (box, _) =>
            {
                string a = address();
                bool ok = a != null;
                var card = Kit.Card(null);
                card.AddToClassList("fv-card--row");
                card.Add(Kit.IconBadge(icon, Theme.Success, ok));
                var texts = new VisualElement { pickingMode = PickingMode.Ignore };
                texts.AddToClassList("fv-texts");
                texts.Add(Kit.Overline(label));
                texts.Add(Kit.Text(ok ? _ble.NameOf(a) : L.Get("not_connected"), ok ? "fv-body fv-strong fv-one-line" : "fv-body fv-muted fv-one-line"));
                string d = detail();
                if (d != null) texts.Add(Kit.Text(d, "fv-hint fv-one-line"));
                card.Add(texts);
                box.Add(card);
            });

        private string ControllerKey() =>
            string.Join(";", _ble.Hub.Controllers.Take(2).Select(c => $"{c.State}|{c.Battery}")) + L.Stretch;

        /// <summary>The Zwift controller(s): state and battery; a locked one explains itself on tap.</summary>
        private VisualElement ControllerCard()
        {
            var controllers = _ble.Hub.Controllers;
            bool any = controllers.Count > 0;
            bool locked = controllers.Any(c => c.State == ZwiftControllerState.Locked);
            bool ready = controllers.Any(c => c.State == ZwiftControllerState.Ready);
            var color = ready ? Theme.Success : locked ? Theme.Warning : Theme.Faint;
            var card = Kit.Card(null);
            card.AddToClassList("fv-card--row");
            card.Add(Kit.IconBadge(Icon.Cadence, color, any));
            var texts = new VisualElement { pickingMode = PickingMode.Ignore };
            texts.AddToClassList("fv-texts");
            texts.Add(Kit.Overline("Zwift Click"));
            if (!any) texts.Add(Kit.Text(L.Get("not_connected"), "fv-body fv-muted fv-one-line"));
            foreach (var c in controllers.Take(2))
            {
                string state = L.Get("zwift_" + c.State.ToString().ToLowerInvariant());
                string battery = c.Battery.HasValue ? $" · {c.Battery} %" : "";
                var line = Kit.Text(state + battery, "fv-body fv-one-line");
                if (c.State == ZwiftControllerState.Locked) line.AddToClassList("fv-warning");
                else if (c.State != ZwiftControllerState.Ready) line.AddToClassList("fv-muted");
                texts.Add(line);
            }

            card.Add(texts);
            if (locked) card.AddManipulator(new Clickable(() => Ui.Toast(L.Get("zwift_locked_hint"), 8f)));
            return card;
        }

        private VisualElement DeviceRow(Binder b, DeviceInfo d)
        {
            string address = d.Address;
            var card = Kit.Card(null);
            card.AddToClassList("fv-card--row");
            if (d.IsConnected) card.AddToClassList("fv-card--connected");
            string tags = d.Tags;
            var icon = tags.Contains("FTMS") || tags.Contains("FE-C") ? Icon.Trainer
                : tags.Contains("HR") ? Icon.Heart
                : tags.Contains(L.Get("power")) ? Icon.Bolt
                : Icon.Bluetooth;
            card.Add(Kit.IconBadge(icon, Theme.Success, d.IsConnected));

            var texts = new VisualElement { pickingMode = PickingMode.Ignore };
            texts.AddToClassList("fv-texts");
            texts.Add(Kit.Text(string.IsNullOrEmpty(d.Name) ? d.Address : d.Name, "fv-body fv-strong fv-one-line"));
            texts.Add(Kit.Text(string.IsNullOrEmpty(tags) ? d.Address : tags, "fv-hint fv-one-line"));
            card.Add(texts);

            // Signal strength: 4 bars.
            var signal = new VisualElement { pickingMode = PickingMode.Ignore };
            signal.AddToClassList("fv-signal");
            var bars = new VisualElement[4];
            for (int i = 0; i < 4; i++)
            {
                bars[i] = new VisualElement { pickingMode = PickingMode.Ignore };
                bars[i].style.height = 8 + (i * 5);
                signal.Add(bars[i]);
            }

            b.Add(() =>
            {
                var now = _ble.Devices.FirstOrDefault(x => x.Address == address);
                int rssi = now?.Rssi ?? -100;
                int on = rssi >= -60 ? 4 : rssi >= -70 ? 3 : rssi >= -80 ? 2 : 1;
                for (int i = 0; i < 4; i++) bars[i].EnableInClassList("fv-signal--on", i < on);
            });
            card.Add(signal);

            if (d.State != null && !d.IsConnected) card.Add(Kit.Chip(d.State, Theme.Warning));
            card.Add(d.IsConnected
                ? Kit.Button(L.Get("disconnect"), () => _ble.Disconnect(address), ButtonKind.Secondary, Icon.Close)
                : Kit.Button(L.Get("connect"), () => _ble.Connect(address), ButtonKind.Primary));
            return card;
        }

        private VisualElement LogBox(Binder b)
        {
            var log = new VisualElement();
            log.AddToClassList("fv-log");
            for (int i = 0; i < 4; i++)
            {
                int index = i;
                log.Add(Kit.Text(b, () => index < _ble.Log.Count ? _ble.Log[index] : string.Empty, "fv-log-line"));
            }

            string path = _ble.LogFilePath;
            if (!string.IsNullOrEmpty(path)) log.Add(Kit.Text(System.IO.Path.GetFileName(path), "fv-hint fv-one-line fv-gap-top-small"));

            // A ride without a trainer through four stretches of the world, one perf line each (Benchmark); also in
            // the editor, where there is no log file (the lines then go to the log shown here and the console).
            var benchmark = Kit.Button(L.Get("benchmark"), () =>
            {
                if (Benchmark.Instance == null) return;
                _showLog = false;
                Benchmark.Instance.Run();
            }, ButtonKind.Secondary, Icon.Bolt);

            // Copies the app messages (start-up times, performance lines, errors) as text: works on every phone,
            // also where sharing or saving the file fails (it did on a OnePlus Nord 2), and in the editor.
            var copy = Kit.Button(L.Get("copy_log"), () =>
            {
                GUIUtility.systemCopyBuffer = _ble.AppMessagesText();
                Ui.Toast("✓ " + L.Get("log_copied"));
            }, ButtonKind.Secondary, Icon.Copy);

            VisualElement share = null, save = null;
            if (!string.IsNullOrEmpty(path))
            {
                // Android/data cannot be opened by other apps (Android 11+): share or save the log from here.
                share = Kit.Button(L.Get("share_log"), () =>
                {
                    string error = FileActions.Share(_ble.LogFileForSharing(), L.Get("share_log"));
                    if (error != null) ShareLogAsText(error);
                }, ButtonKind.Secondary, Icon.Share);

                // The system's "save as" dialog: writing to Downloads directly did nothing on the owner's phones
                // (25 Nov 2026), the dialog works everywhere and shows where the file goes.
                save = Kit.Button(L.Get("save_log"), () =>
                {
                    string error = FileActions.SaveAs(_ble.LogFileForSharing());
                    if (error != null) ShareLogAsText(error);
                }, ButtonKind.Secondary, Icon.Download);
            }

            log.Add(Kit.Actions(benchmark, copy, share, save));
            return log;
        }
    }
}
