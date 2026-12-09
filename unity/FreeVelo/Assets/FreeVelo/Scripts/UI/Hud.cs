using System;
using System.Collections.Generic;
using System.Linq;
using FreeVelo.App;
using FreeVelo.Ble;
using FreeVelo.Core.Training;
using FreeVelo.Core.Ui;
using FreeVelo.Core.Workouts;
using FreeVelo.Devices.Session;
using FreeVelo.Ride;
using UnityEngine;

namespace FreeVelo.UI
{
    /// <summary>
    /// FreeVelo user interface, all on UI Toolkit (<see cref="UiPanel"/>, <see cref="Kit"/>, Resources/UI/FreeVelo.uss):
    /// menus, ride summary and workout editor (HudMenu.cs), the ride screen (HudRide.cs) and what lies on top of
    /// everything – loading screen, benchmark card, friend requests, toasts (HudOverlays.cs). Until 9 Dec 2026 the ride
    /// screen and the overlays were IMGUI, which Unity calls a legacy system not meant for runtime UI.
    /// </summary>
    public sealed partial class Hud : MonoBehaviour
    {
        private enum Page
        {
            Home,
            Group,
            Workouts,
            Training,
            Devices,
            Settings,
            Editor,
            RideDetail,
        }

        private enum WorkoutTab
        {
            Library,
            Mine,
            Tests,
        }

        private BleService _ble;
        private RideController _ride;
        private Page _page = Page.Home;
        private WorkoutTab _workoutTab;
        private readonly Dictionary<Workout, (int Ftp, double Tss, IReadOnlyList<WorkoutSegment> Segments)> _workoutInfo =
            new Dictionary<Workout, (int, double, IReadOnlyList<WorkoutSegment>)>();

        private string _confirmDelete;
        private string _confirmReset;
        private bool _confirmEnd;
        private bool _showLog;

        public void Initialize(BleService ble, RideController ride)
        {
            _ble = ble;
            _ride = ride;
        }

        // ------------------------------------------------------------------ navigation

        private void Navigate(Page page)
        {
            if (_page == Page.Settings && page != Page.Settings) _ble.ApplySettings();
            _page = page;
            _confirmDelete = null;
            _confirmReset = null;
        }

        /// <summary>
        /// Elevation samples every <paramref name="step"/> metres from <paramref name="start"/> (<paramref name="count"/> of
        /// them): each the mean of its stretch (4 samples), then evened out with its neighbours (1-2-1).
        /// </summary>
        private static double[] ProfileSamples(FreeVelo.Core.World.Route route, double start, double step, int count, double clampAt)
        {
            const int samples = 4;
            var raw = new double[count];
            for (int i = 0; i < count; i++)
            {
                double sum = 0;
                for (int k = 0; k < samples; k++) sum += route.Sample(System.Math.Min(clampAt, start + (step * (i - 0.5 + ((k + 0.5) / samples))))).Y;
                raw[i] = sum / samples;
            }

            var e = new double[count];
            for (int i = 0; i < count; i++) e[i] = (raw[System.Math.Max(0, i - 1)] + (2 * raw[i]) + raw[System.Math.Min(count - 1, i + 1)]) / 4;
            return e;
        }

        /// <summary>Elevation at a distance, interpolated between the samples (start, step).</summary>
        private static double SampleAt(double[] e, double start, double step, double d)
        {
            double f = (d - start) / step;
            int i = Mathf.Clamp((int)System.Math.Floor(f), 0, e.Length - 1);
            int j = System.Math.Min(e.Length - 1, i + 1);
            double t = System.Math.Max(0, System.Math.Min(1, f - i));
            return e[i] + ((e[j] - e[i]) * t);
        }

        /// <summary>Height range a whole-round profile shows at least, so small hills don't look like mountains.</summary>
        private const double MinRoundSpanM = 100;

        /// <summary>Same for the climb view (next 500 m).</summary>
        private const double MinAheadSpanM = 40;

        /// <summary>Metres up and down between two distances (sampled every 10 m).</summary>
        private static (double Up, double Down) Climbing(FreeVelo.Core.World.Route route, double from, double to)
        {
            double up = 0, down = 0, last = route.Sample(from).Y;
            for (double d = from + 10; d <= to; d += 10)
            {
                double y = route.Sample(d).Y;
                if (y > last) up += y - last;
                else down += last - y;
                last = y;
            }

            return (up, down);
        }

        private FreeVelo.Core.World.Route _roundProfileRoute;
        private double[] _roundProfile;

        // ------------------------------------------------------------------ workouts

        private (int Ftp, double Tss, IReadOnlyList<WorkoutSegment> Segments) Info(Workout w)
        {
            int ftp = AppSettings.FtpW;
            if (!_workoutInfo.TryGetValue(w, out var info) || info.Ftp != ftp)
            {
                info = (ftp, WorkoutEditor.EstimateTss(w, ftp), w.Flatten());
                _workoutInfo[w] = info;
            }

            return info;
        }

        /// <summary>Duration and TSS (not for FTP tests: their length and load depend on the rider).</summary>
        private string Meta(Workout w) => w.Category == WorkoutCategory.FtpTest ? Ui.Minutes(w.TotalDurationS) : $"{Ui.Minutes(w.TotalDurationS)} · TSS {Info(w).Tss:0}";

        private Color ZoneColor(double watts, int ftp)
        {
            var zone = AppSettings.Zones.ZoneFor(watts, ftp);
            return ColorUtility.TryParseHtmlString(zone.ColorHex, out var c) ? c : Color.gray;
        }

        private void ResetTemplate(Workout w)
        {
            WorkoutStore.Library.ResetToDefault(w.Id);
            Ui.Toast("✓ " + L.Get("reset_done") + ": " + w.Name.Get(AppSettings.Language));
            _confirmReset = null;
        }

        // ------------------------------------------------------------------ devices

        /// <summary>
        /// When the log file cannot be shared or saved: the app messages are copied and offered in the share sheet as
        /// plain text (no file provider involved); the toast says what went wrong with the file.
        /// </summary>
        private void ShareLogAsText(string fileError)
        {
            string text = _ble.AppMessagesText();
            GUIUtility.systemCopyBuffer = text;
            string error = FileActions.ShareText(text, L.Get("share_log"));
            Ui.Toast(fileError + " · " + L.Get(error == null ? "log_shared_as_text" : "log_copied"));
        }

        private static string ProtocolName(string protocol) =>
            protocol.Equals("ftms", System.StringComparison.OrdinalIgnoreCase) ? "FTMS"
            : protocol.ToLowerInvariant().Contains("fec") ? "Tacx FE-C"
            : protocol;
    }
}
