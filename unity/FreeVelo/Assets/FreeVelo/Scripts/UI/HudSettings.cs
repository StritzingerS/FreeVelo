using System;
using FreeVelo.App;
using FreeVelo.Ble;
using FreeVelo.Core.Training;
using FreeVelo.Core.Ui;
using FreeVelo.Devices.Session;
using FreeVelo.Ride;
using FreeVelo.Shared.Api;
using UnityEngine;
using UnityEngine.UIElements;

namespace FreeVelo.UI
{
    /// <summary>
    /// Settings on UI Toolkit (shell in HudMenu.cs): categories on the left, the chosen one on the right, so the
    /// page no longer is one long scroll of a dozen cards.
    /// </summary>
    public sealed partial class Hud
    {
        private static readonly (string Key, Icon Icon)[] SettingsCategories =
        {
            ("section_profile", Icon.Bike),
            ("section_trainer", Icon.Trainer),
            ("section_together", Icon.Group),
            ("section_data_accounts", Icon.Import),
            ("app", Icon.Gear),
        };

        private int _settingsCategory;
        private bool _confirmZoneReset;

        /// <summary>Raised to build the settings page again (e.g. the zones were reset: new objects).</summary>
        private int _settingsRebuild;

        /// <summary>The settings in the menu: categories on the left, the chosen one on the right.</summary>
        private void BuildSettings(VisualElement host, Binder b)
        {
            var screen = new VisualElement();
            screen.AddToClassList("fv-screen");

            // The categories scroll too: with a large text size on a small phone they are taller than the screen.
            var navScroll = NewScroll("fv-nav");
            var nav = navScroll.contentContainer;
            nav.Add(Kit.Text(L.Get("settings"), "fv-title fv-nav-title"));
            for (int i = 0; i < SettingsCategories.Length; i++)
            {
                int index = i;
                var item = new VisualElement();
                item.AddToClassList("fv-nav-item");
                item.Add(Kit.IconImage(SettingsCategories[i].Icon));
                var texts = new VisualElement { pickingMode = PickingMode.Ignore };
                texts.AddToClassList("fv-nav-texts");
                texts.Add(Kit.Text(L.Get(SettingsCategories[i].Key), "fv-body fv-strong"));
                texts.Add(Kit.Text(b, () => CategorySummary(index), "fv-hint fv-one-line"));
                item.Add(texts);
                item.AddManipulator(new Clickable(() =>
                {
                    _settingsCategory = index;
                    b.Run();
                }));
                b.Add(() => item.EnableInClassList("fv-nav-item--selected", _settingsCategory == index));
                nav.Add(item);
            }

            var detail = NewScroll("fv-detail");
            detail.contentContainer.AddToClassList("fv-detail-content");
            // Built again when what its structure depends on changes; in between the values just update.
            detail.Add(Kit.Dynamic(b, SettingsPageKey, (page, pb) =>
            {
                page.Add(Kit.Text(L.Get(SettingsCategories[_settingsCategory].Key), "fv-title fv-page-title"));
                switch (_settingsCategory)
                {
                    case 0: BuildProfilePage(page, pb); break;
                    case 1: BuildTrainerPage(page, pb); break;
                    case 2: BuildTogetherPage(page, pb); break;
                    case 3: BuildDataPage(page, pb); break;
                    default: BuildAppPage(page, pb); break;
                }
            }));

            screen.Add(navScroll);
            screen.Add(detail);
            host.Add(screen);
        }

        /// <summary>What the page's structure depends on; when it changes the page is built again (values just update).</summary>
        private string SettingsPageKey()
        {
            int strava = _strava == null ? 0 : _strava.Connected ? (_strava.CanImport ? 3 : 2) : _strava.Connecting ? 1 : 4;
            return $"{_settingsCategory}|{_settingsRebuild}|{AppSettings.Rider != null}|{AppSettings.HrZoneBasis}|{AppSettings.Zones.UsesWatts}|{AppSettings.Zones.Zones.Count}|{strava}|{_ble.BackendName}";
        }

        private string CategorySummary(int index)
        {
            switch (index)
            {
                case 0: return $"FTP {AppSettings.FtpW} W · {AppSettings.RiderWeightKg:0} kg";
                case 1: return $"{L.Get("virtual_gears")}: {(AppSettings.VirtualGears ? L.Get("on") : L.Get("off"))}";
                case 2: return AppSettings.HasOwnServer ? L.Get("own_server") : L.Get("default_server");
                case 3: return _strava != null && _strava.Connected ? L.Get("strava_connected_short") : L.Get("strava_not_connected");
                default:
                    return $"{(AppSettings.Language == "de" ? "Deutsch" : "English")} · {L.Get("graphics_quality")} {GraphicsQuality.Names[AppSettings.Quality == GraphicsQuality.Low ? 0 : 1]}";
            }
        }

        // ------------------------------------------------------------------ profile

        private void BuildProfilePage(VisualElement page, Binder b)
        {
            var rider = Kit.Card(L.Get("rider"), Icon.Bike);
            rider.Add(Kit.Field(L.Get("ftp"), Kit.Stepper(b, () => AppSettings.FtpW, v =>
            {
                AppSettings.FtpW = v;
                HistoryStore.RecordFtp(v, "manual");
            }, "W", 1, 10, 50, 600)));
            rider.Add(Kit.Field(L.Get("weight"), Kit.Stepper(b, () => Mathf.RoundToInt(AppSettings.RiderWeightKg), v => AppSettings.RiderWeightKg = v, "kg", 1, 5, 30, 200)));
            rider.Add(Kit.Text(b, () => $"{AppSettings.FtpW / Mathf.Max(1f, AppSettings.RiderWeightKg):0.00} W/kg", "fv-body fv-strong fv-accent fv-gap-top"));
            page.Add(rider);

            page.Add(NameCard(b));
            page.Add(PowerZonesCard(b));
            page.Add(HeartRateZonesCard(b));
        }

        private VisualElement NameCard(Binder b)
        {
            var card = Kit.Card(L.Get("your_name"), Icon.Group);
            var rider = AppSettings.Rider;
            if (rider == null)
            {
                card.Add(Kit.Text(L.Get("name_not_set"), "fv-hint"));
                return card;
            }

            var input = Kit.Input(rider.displayName, RiderRules.MaxDisplayNameLength, rider.displayName);
            bool Changed()
            {
                string name = input.value.Trim();
                return AppSettings.Rider != null && name != AppSettings.Rider.displayName && name.Length >= RiderRules.MinDisplayNameLength;
            }

            var row = Kit.Row();
            row.Add(input);
            row.Add(Kit.Button(b, () => "OK", () => _group?.Rename(input.value), enabled: () => Changed() && _group != null && !_group.Busy));
            input.RegisterValueChangedCallback(_ => b.Run());
            card.Add(Kit.Field(null, row, L.Get("name_settings_hint")));
            return card;
        }

        private VisualElement PowerZonesCard(Binder b)
        {
            var card = Kit.Card(L.Get("zones"), Icon.Target);
            bool watts = AppSettings.Zones.UsesWatts;
            card.Add(Kit.Segmented(b, new[] { "% FTP", L.Get("watts") }, () => AppSettings.Zones.UsesWatts ? 1 : 0, i =>
            {
                AppSettings.Zones.SetUnit(i == 1, AppSettings.FtpW);
                AppSettings.SaveZones();
            }));

            string u = watts ? "W" : "%";
            int count = AppSettings.Zones.Zones.Count;
            var colors = new Color[count];
            for (int i = 0; i < count; i++) colors[i] = ColorUtility.TryParseHtmlString(AppSettings.Zones.Zones[i].ColorHex, out var zc) ? zc : Color.gray;

            // The zones side by side, as wide as they are (the open top zone a quarter of its lower bound).
            var strip = new VisualElement { pickingMode = PickingMode.Ignore };
            strip.AddToClassList("fv-zone-strip");
            for (int i = 0; i < count; i++)
            {
                int index = i;
                var part = new VisualElement { pickingMode = PickingMode.Ignore };
                part.style.backgroundColor = colors[i];
                b.Add(() =>
                {
                    var zones = AppSettings.Zones.Zones;
                    if (index >= zones.Count) return;
                    var z = zones[index];
                    double lower = z.Lower.Value, upper = z.Upper.HasValue ? z.Upper.Value.Value : lower * 1.25;
                    part.style.flexGrow = (float)System.Math.Max(1, upper - lower);
                });
                strip.Add(part);
            }

            card.Add(strip);

            // One line per zone: colour, number and name over the range; on the right its upper bound (= the next
            // zone's lower bound) with ‹ › – held down they run.
            for (int i = 0; i < count; i++)
            {
                int index = i;
                var z = AppSettings.Zones.Zones[i];
                var row = new VisualElement();
                row.AddToClassList("fv-zone-row");
                var bar = new VisualElement { pickingMode = PickingMode.Ignore };
                bar.AddToClassList("fv-zone-bar");
                bar.style.backgroundColor = colors[i];
                row.Add(bar);

                var texts = new VisualElement { pickingMode = PickingMode.Ignore };
                texts.AddToClassList("fv-zone-texts");
                var title = new VisualElement { pickingMode = PickingMode.Ignore };
                title.AddToClassList("fv-zone-title");
                title.Add(Kit.Text($"Z{z.Number}", "fv-body fv-strong fv-zone-number"));
                title.Add(Kit.Text(z.Name.Get(AppSettings.Language), "fv-body fv-zone-name fv-one-line"));
                texts.Add(title);
                texts.Add(Kit.Text(b, () => ZoneRange(index, watts, u), "fv-hint fv-one-line"));
                row.Add(texts);

                if (z.Upper.HasValue)
                {
                    var stepper = Kit.Stepper(b, () => Mathf.RoundToInt((float)AppSettings.Zones.Zones[index].Upper.Value.Value), v =>
                    {
                        AppSettings.Zones.SetBoundary(index, v);
                        AppSettings.SaveZones();
                        _confirmZoneReset = false;
                    }, u, watts ? 5 : 1, 0, 1, watts ? 3000 : 400);
                    stepper.AddToClassList("fv-stepper--small");
                    row.Add(stepper);
                }
                else
                {
                    row.Add(Kit.Text(b, () => $"≥ {AppSettings.Zones.Zones[index].Lower.Value:0} {u}", "fv-body fv-strong fv-zone-open"));
                }

                card.Add(row);
            }

            card.Add(Kit.Actions(Kit.Button(b, () => _confirmZoneReset ? L.Get("confirm_reset") : L.Get("reset_default"), () =>
            {
                if (_confirmZoneReset)
                {
                    AppSettings.ResetZones();
                    _confirmZoneReset = false;
                    _settingsRebuild++; // the zones are new objects
                    Ui.Toast("✓ " + L.Get("zones_reset"));
                    return;
                }

                _confirmZoneReset = true;
            }, () => _confirmZoneReset ? ButtonKind.Danger : ButtonKind.Secondary, Icon.Reset)));
            return card;
        }

        private static string ZoneRange(int index, bool watts, string u)
        {
            var zones = AppSettings.Zones.Zones;
            if (index >= zones.Count) return string.Empty;
            var z = zones[index];
            int ftp = AppSettings.FtpW;
            double lower = z.Lower.Value;
            string range = z.Upper.HasValue ? $"{lower:0}–{z.Upper.Value.Value:0} {u}" : $"≥ {lower:0} {u}";
            if (watts) return range;
            return range + (z.Upper.HasValue ? $" · {z.Lower.ToWatts(ftp):0}–{z.Upper.Value.ToWatts(ftp):0} W" : $" · ≥ {z.Lower.ToWatts(ftp):0} W");
        }

        private VisualElement HeartRateZonesCard(Binder b)
        {
            var card = Kit.Card(L.Get("hr_zones"), Icon.Heart);
            card.Add(Kit.Segmented(b, new[] { L.Get("max_hr_short"), "LTHR" }, () => (int)AppSettings.HrZoneBasis, i => AppSettings.HrZoneBasis = (HeartRateZoneBasis)i));
            bool lthr = AppSettings.HrZoneBasis == HeartRateZoneBasis.Lthr;
            var stepper = lthr
                ? Kit.Stepper(b, () => AppSettings.Lthr, v => AppSettings.Lthr = v, "bpm", 1, 5, 100, 220)
                : Kit.Stepper(b, () => AppSettings.MaxHr, v => AppSettings.MaxHr = v, "bpm", 1, 5, 120, 230);
            card.Add(Kit.Field(lthr ? L.Get("lthr_long") : L.Get("max_hr"), stepper, lthr ? L.Get("lthr_hint") : L.Get("max_hr_hint")));

            int count = AppSettings.HrZones.Zones.Count;
            for (int i = 0; i < count; i++)
            {
                int index = i;
                var z = AppSettings.HrZones.Zones[i];
                var row = new VisualElement { pickingMode = PickingMode.Ignore };
                row.AddToClassList("fv-zone");
                var info = new VisualElement { pickingMode = PickingMode.Ignore };
                info.AddToClassList("fv-zone-info");
                var bar = new VisualElement { pickingMode = PickingMode.Ignore };
                bar.AddToClassList("fv-zone-bar");
                bar.style.backgroundColor = ColorUtility.TryParseHtmlString(z.ColorHex, out var col) ? col : Color.gray;
                info.Add(bar);
                info.Add(Kit.Text($"Z{z.Number}", "fv-body fv-strong fv-zone-number"));
                info.Add(Kit.Text(z.Name.Get(AppSettings.Language), "fv-body fv-zone-name fv-one-line"));
                info.Add(Kit.Text(b, () =>
                {
                    var zones = AppSettings.HrZones.Zones;
                    if (index >= zones.Count) return string.Empty;
                    var zz = zones[index];
                    string range = zz.UpperBpm.HasValue ? (index == 0 ? $"< {zz.UpperBpm}" : $"{zz.LowerBpm}–{zz.UpperBpm - 1}") : $"≥ {zz.LowerBpm}";
                    return range + " bpm";
                }, "fv-body fv-zone-range"));
                row.Add(info);
                card.Add(row);
            }

            return card;
        }

        // ------------------------------------------------------------------ trainer & shifting

        private void BuildTrainerPage(VisualElement page, Binder b)
        {
            var trainer = Kit.Card(L.Get("trainer"), Icon.Trainer);
            var head = Kit.Row();
            head.Add(Kit.Text(L.Get("difficulty"), "fv-label fv-grow"));
            head.Add(Kit.Text(b, () => $"{AppSettings.TrainerDifficulty * 100:0} %", "fv-value"));
            var difficulty = new VisualElement();
            difficulty.AddToClassList("fv-field");
            difficulty.Add(head);
            difficulty.Add(Kit.Slider(b, () => AppSettings.TrainerDifficulty, v =>
            {
                float d = Mathf.Round(v * 20) / 20;
                if (Mathf.Abs(d - AppSettings.TrainerDifficulty) > 0.001f) AppSettings.TrainerDifficulty = d;
            }, 0f, 1f));
            trainer.Add(difficulty);
            trainer.Add(Kit.Field(L.Get("power_source"), Kit.Segmented(b, new[] { L.Get("trainer"), L.Get("power_meter") },
                () => AppSettings.PowerSource == PowerSource.Trainer ? 0 : 1,
                i => AppSettings.PowerSource = i == 0 ? PowerSource.Trainer : PowerSource.PowerMeter)));
            page.Add(trainer);

            var gears = Kit.Card(L.Get("virtual_gears"), Icon.Cadence);
            gears.Add(Kit.Segmented(b, new[] { L.Get("off"), L.Get("on") }, () => AppSettings.VirtualGears ? 1 : 0, i => AppSettings.VirtualGears = i == 1));
            gears.Add(Kit.Text(b, GearsHint, "fv-hint fv-gap-top"));
            var workout = Kit.Row("fv-gap-top");
            var target = Kit.IconImage(Icon.Target);
            target.style.width = 18;
            target.style.height = 18;
            target.style.marginRight = 10;
            target.style.unityBackgroundImageTintColor = Theme.Accent;
            target.style.alignSelf = Align.FlexStart;
            target.style.flexShrink = 0;
            workout.Add(target);
            workout.Add(Kit.Text(L.Get("gears_workout_hint"), "fv-hint fv-grow"));
            gears.Add(workout);
            page.Add(gears);

            page.Add(ClickButtonsCard(b));

            if (_ble.BackendName == "Simulator")
            {
                var sim = Kit.Card(L.Get("sim_power"), Icon.Bolt);
                var row = Kit.Row();
                row.Add(Kit.Slider(b, () => SimulatedBleBackend.RiderPowerW, v => SimulatedBleBackend.RiderPowerW = Mathf.Round(v / 5) * 5, 0f, 500f));
                row[0].AddToClassList("fv-grow");
                row.Add(Kit.Text(b, () => $"{SimulatedBleBackend.RiderPowerW:0} W", "fv-value fv-gap-left"));
                sim.Add(row);
                page.Add(sim);
            }
        }

        private string GearsHint()
        {
            var hub = _ble.Hub;
            if (!AppSettings.VirtualGears) return L.Get("gears_off_hint");
            string hint = L.Get("gears_on_hint");
            if (hub.TrainerAddress == null) return hint;
            if (!hub.TrainerSupportsShifting) return $"{hint} {L.Get("gears_grade_hint")}";
            if (!hub.HasVirtualGearLimit) return $"{hint} {L.Get("gears_trainer_hint")}";

            // Tacx: how far the virtual gears go depends on the gear of the bike, which the trainer shows.
            hint += " " + string.Format(L.Get("gears_limit_hint"), FreeVelo.Devices.Tacx.NeoShifting.CutOff);
            if (!(hub.ChainGear is double gear) || !(hub.HardestVirtualGear is double hardest)) return $"{hint}\n\n{L.Get("gears_limit_unknown")}";
            string read = string.Format(L.Get(hub.IsChainGearMeasured ? "bike_gear_now" : "bike_gear_last"), gear);
            hardest = System.Math.Min(hardest, FreeVelo.Core.Physics.VirtualGears.HighestRatio);
            return $"{hint}\n\n{read} {string.Format(L.Get(hardest < FreeVelo.Core.Physics.VirtualGears.SprintRatio ? "gears_limit_low" : "gears_limit_ok"), hardest)}";
        }

        private VisualElement ClickButtonsCard(Binder b)
        {
            var card = Kit.Card(L.Get("click_buttons"), Icon.Cadence);
            card.Add(Kit.Field(L.Get("gear_count"), Kit.Stepper(b, () => AppSettings.GearCount, v => AppSettings.GearCount = v, null, 1, 4, AppSettings.MinGears, AppSettings.MaxGears)));
            card.Add(Kit.Field(L.Get("erg_step"), Kit.Stepper(b, () => AppSettings.ErgStepPercent, v => AppSettings.ErgStepPercent = v, "%", 1, 1, 1, 5)));

            // Button tiles: a tap cycles harder → easier → nothing.
            var tiles = new VisualElement();
            tiles.AddToClassList("fv-tiles");
            foreach (var button in AppSettings.MappableButtons)
            {
                var zb = button;
                var tile = new VisualElement();
                tile.AddToClassList("fv-tile");
                tile.Add(Kit.Text(ButtonLabel(zb), "fv-value"));
                tile.Add(Kit.Text(b, () =>
                {
                    int a = AppSettings.ButtonAction(zb);
                    return a > 0 ? L.Get("harder") : a < 0 ? L.Get("easier") : "–";
                }, "fv-hint"));
                tile.AddManipulator(new Clickable(() =>
                {
                    int a = AppSettings.ButtonAction(zb);
                    AppSettings.SetButtonAction(zb, a > 0 ? -1 : a < 0 ? 0 : 1);
                    b.Run();
                }));
                b.Add(() =>
                {
                    int a = AppSettings.ButtonAction(zb);
                    tile.EnableInClassList("fv-tile--harder", a > 0);
                    tile.EnableInClassList("fv-tile--easier", a < 0);
                });
                tiles.Add(tile);
            }

            card.Add(Kit.Field(L.Get("click_buttons"), tiles, L.Get("click_buttons_hint")));
            card.Add(Kit.Actions(Kit.Button(L.Get("reset_default"), () =>
            {
                AppSettings.ResetButtonMap();
                b.Run();
            }, ButtonKind.Ghost, Icon.Reset)));
            return card;
        }

        // ------------------------------------------------------------------ riding together

        private void BuildTogetherPage(VisualElement page, Binder b)
        {
            var server = Kit.Card(L.Get("group_rides"), Icon.Signal);

            // Empty field = the default server (shown as placeholder); an own address replaces it.
            var input = Kit.Input(AppSettings.HasOwnServer ? AppSettings.ServerUrl : string.Empty, 120, AppSettings.DefaultServerUrl);
            string Wanted() => input.value.Trim().Length == 0 ? AppSettings.DefaultServerUrl : NormalizeServer(input.value);
            var row = Kit.Row();
            row.Add(input);
            row.Add(Kit.Button(b, () => "OK", () =>
            {
                AppSettings.ServerUrl = Wanted();
                input.SetValueWithoutNotify(AppSettings.HasOwnServer ? AppSettings.ServerUrl : string.Empty);
                Ui.Toast("✓ " + L.Get("saved"));
            }, enabled: () => Wanted() != AppSettings.ServerUrl));
            input.RegisterValueChangedCallback(_ => b.Run());
            server.Add(Kit.Field(L.Get("server"), row, L.Get("server_own_hint")));

            // Friend code: a new one cuts off everyone who had the old one.
            server.Add(Kit.Divider());
            server.Add(Kit.Field(L.Get("friends"), Kit.Actions(Kit.Button(b, () => _confirmFriendReset ? L.Get("confirm_reset") : L.Get("reset_friend_code"), () =>
            {
                if (_confirmFriendReset && _group != null)
                {
                    _group.ResetFriendCode();
                    Ui.Toast("✓ " + L.Get("friend_code_reset"));
                }

                _confirmFriendReset = !_confirmFriendReset;
            }, () => _confirmFriendReset ? ButtonKind.Danger : ButtonKind.Secondary, Icon.Reset)), L.Get("friend_code_hint")));
            page.Add(server);
        }

        // ------------------------------------------------------------------ accounts & data

        private void BuildDataPage(VisualElement page, Binder b)
        {
            var strava = Kit.Card("Strava", Icon.Import);
            if (_strava != null)
            {
                if (_strava.Connected)
                {
                    strava.Add(Kit.Text(b, () => string.Format(L.Get("strava_connected_as"), $"<b>{_strava.AthleteName}</b>"), "fv-body"));
                    strava.Add(Kit.Field(L.Get("strava_upload"), Kit.Segmented(b, new[] { L.Get("strava_auto"), L.Get("strava_manual") },
                        () => _strava.AutoUpload ? 0 : 1, i => _strava.AutoUpload = i == 0)));
                    if (!_strava.CanImport)
                    {
                        // Connected before the import existed: Strava only allowed uploads.
                        strava.Add(Kit.Text(L.Get("strava_reconnect_hint"), "fv-hint fv-gap-top"));
                        strava.Add(Kit.Actions(Kit.Button(L.Get("strava_reconnect"), () => _strava.Connect())));
                    }
                    else
                    {
                        var status = Kit.Text(b, () => _strava.Importing ? L.Get("strava_importing")
                            : _strava.ImportError.Length > 0 ? _strava.ImportError
                            : _strava.LastImport.HasValue ? string.Format(L.Get("strava_import_status"), _strava.LastImport.Value.ToString("dd.MM. HH:mm"), _strava.LastImported)
                            : L.Get("strava_import_what"), "fv-hint fv-gap-top");
                        b.Add(() => status.EnableInClassList("fv-warning", _strava.ImportError.Length > 0 && !_strava.Importing));
                        strava.Add(status);
                        strava.Add(Kit.Actions(Kit.Button(b, () => L.Get("strava_import_now"), () => _strava.Import(), icon: Icon.Download, enabled: () => !_strava.Importing)));
                    }

                    strava.Add(Kit.Divider());
                    strava.Add(Kit.Actions(Kit.Button(b, () => _confirmStravaDisconnect ? L.Get("confirm_disconnect") : L.Get("disconnect"), () =>
                    {
                        if (_confirmStravaDisconnect) _strava.Disconnect();
                        _confirmStravaDisconnect = !_confirmStravaDisconnect;
                    }, () => _confirmStravaDisconnect ? ButtonKind.Danger : ButtonKind.Secondary)));
                }
                else if (_strava.Connecting)
                {
                    strava.Add(Kit.Text(L.Get("strava_waiting"), "fv-body"));
                    strava.Add(Kit.Actions(Kit.Button(L.Get("cancel"), () => _strava.CancelConnect())));
                }
                else
                {
                    strava.Add(Kit.Text(L.Get("strava_hint"), "fv-hint"));
                    var connect = Kit.Button(L.Get("strava_connect"), () => _strava.Connect());
                    connect.AddToClassList("fv-btn--strava");
                    strava.Add(Kit.Actions(connect));
                }
            }

            page.Add(strava);

            var backup = Kit.Card(L.Get("backup"), Icon.Download);
            backup.Add(Kit.Text(L.Get("backup_hint"), "fv-hint"));
            backup.Add(Kit.Actions(
                Kit.Button(L.Get("backup_export"), () => Ui.Toast(Backup.Export()), ButtonKind.Secondary, Icon.Share),
                Kit.Button(L.Get("backup_import"), WorkoutStore.PickFiles, ButtonKind.Secondary, Icon.Import)));
            page.Add(backup);
        }

        // ------------------------------------------------------------------ app

        private void BuildAppPage(VisualElement page, Binder b)
        {
            var display = Kit.Card(L.Get("app"), Icon.Gear);
            display.Add(Kit.Field(L.Get("language"), Kit.Segmented(b, new[] { "English", "Deutsch" }, () => AppSettings.Language == "de" ? 1 : 0, i => AppSettings.Language = i == 1 ? "de" : "en")));
            display.Add(Kit.Field(L.Get("text_size"), Kit.Segmented(b, new[] { L.Get("text_normal"), L.Get("text_large"), L.Get("text_larger") }, () => AppSettings.TextSize, i => AppSettings.TextSize = i), L.Get("text_size_hint")));

            // Graphics quality: resolution, edge smoothing and shadows (lower = smoother on older phones).
            display.Add(Kit.Field(L.Get("graphics_quality"), Kit.Segmented(b, GraphicsQuality.Names, () => AppSettings.Quality == GraphicsQuality.Low ? 0 : 1, i =>
            {
                int quality = i == 0 ? GraphicsQuality.Low : GraphicsQuality.High;
                AppSettings.Quality = quality;
                // High chosen by hand after the app had dropped to low: the rider wants it, no automatic switch.
                if (quality == GraphicsQuality.High && AppSettings.QualityAutoLowered) AppSettings.QualityChosenByHand = true;
                GraphicsQuality.Apply(quality);
                FindAnyObjectByType<AutoQuality>()?.Restart();
            }), L.Get("graphics_quality_hint")));

            // Camera motion: wider view with speed and roll in bends, or a calm camera.
            display.Add(Kit.Field(L.Get("camera_motion"), Kit.Segmented(b, new[] { L.Get("camera_calm"), L.Get("camera_normal") }, () => AppSettings.ReducedMotion ? 0 : 1, i => AppSettings.ReducedMotion = i == 0)));
            page.Add(display);

            if (!_uiPanel.Desktop) return;
            var keyboard = Kit.Card(L.Get("keyboard"), Icon.List);
            keyboard.Add(Kit.Text(L.Get("keyboard_hint"), "fv-hint"));
            foreach (string key in new[] { "key_space", "key_up_down", "key_left_right", "key_esc", "key_alt_enter" })
            {
                var row = Kit.Row("fv-key-row");
                row.Add(Kit.Text(L.Get(key), "fv-body fv-strong fv-key"));
                row.Add(Kit.Text(L.Get(key + "_does"), "fv-body fv-grow"));
                keyboard.Add(row);
            }

            page.Add(keyboard);
        }

    }
}
