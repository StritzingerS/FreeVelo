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
    /// FreeVelo user interface (IMGUI with the <see cref="Theme"/> / <see cref="Ui"/> design system), laid out on a
    /// virtual canvas of 720 units height that is scaled to the screen. Menus: navigation rail on the left with
    /// Ride, Workouts, Devices and Settings; the 3D rider stays visible beside the content.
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

        private const float RefH = 720f;
        private BleService _ble;
        private RideController _ride;
        private Page _page = Page.Home;
        private WorkoutTab _workoutTab;
        private float _w;
        private float _h;
        private Rect _full;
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

        private void OnGUI()
        {
            using (PerfTimes.Measure("hud")) Gui();
        }

        private void Gui()
        {
            if (_ble == null || _ride == null) return;
            Theme.Ensure();

            // Layout inside the safe area (camera hole, rounded corners); height-based scale, narrow (4:3)
            // tablets get at least 1152 units width. _full covers the whole screen for backgrounds.
            var safe = Screen.safeArea;
            float scale = Mathf.Min(safe.height / RefH, safe.width / 1152f);
            _w = safe.width / scale;
            _h = safe.height / scale;
            float offsetX = safe.x, offsetY = Screen.height - safe.yMax;
            _full = new Rect(-offsetX / scale, -offsetY / scale, Screen.width / scale, Screen.height / scale);
            GUI.matrix = Matrix4x4.TRS(new Vector3(offsetX, offsetY, 0), Quaternion.identity, new Vector3(scale, scale, 1));
            _guiScale = scale;
            _guiOffset = new Vector2(offsetX, offsetY);

            UiCheck.Begin(_ride.State == RideState.Riding ? "ride" : _ride.State == RideState.Finished ? "summary" : _page.ToString());
            if (!string.IsNullOrEmpty(WorkoutStore.LastMessage))
            {
                Ui.Toast(WorkoutStore.LastMessage);
                WorkoutStore.LastMessage = null;
            }

            // Start-up: the loading screen until the world is built (the menus come in as it fades out).
            if (_world != null && !_world.IsLoaded)
            {
                DrawLoadingScreen();
                return;
            }

            if (Benchmark.Running && _ride.State != RideState.Riding)
            {
                DrawBenchmark();
                Ui.DrawToast(_w, _h);
                UiCheck.End();
                return;
            }

            switch (_ride.State)
            {
                case RideState.Riding:
                    DrawRide();
                    break;
                case RideState.Finished:
                    DrawSummary();
                    break;
                default:
                    if (_page == Page.Editor)
                    {
                        if (_editor != null) DrawEditor();
                        else _page = Page.Workouts;
                    }

                    // The menus themselves are a UI Toolkit panel (HudMenu.cs); IMGUI only draws the overlays below.

                    break;
            }

            UiCheck.Modal();
            DrawLoadingScreen(); // fading out
            Ui.DrawToast(_w, _h);
            UiCheck.Modal();
            DrawFriendRequests();
            Ui.DrawKeyboardBar(_w);
            UiCheck.End();
        }

        // ------------------------------------------------------------------ navigation

        private void Navigate(Page page)
        {
            if (_page == Page.Settings && page != Page.Settings) _ble.ApplySettings();
            _page = page;
            _confirmDelete = null;
            _confirmReset = null;
        }

        /// <summary>Width of one column of an elevation profile (GUI units).</summary>
        private const float ProfileColumnW = 3f;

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

        /// <summary>
        /// Draws an elevation profile as thin solid columns (no seams, no overlapping see-through bars): ridden part orange
        /// left of <paramref name="rider"/>, the rest blue with <paramref name="alphaAt"/> (fainter where the way can still
        /// change). Heights are interpolated from samples tied to the road, so the outline glides smoothly when it scrolls.
        /// </summary>
        private static void ProfileColumns(Rect r, double from, double to, double[] e, double start, double step, double min, double span,
            double rider, System.Func<double, float> alphaAt) =>
            ProfileColumns(r, from, to, e, start, step, min, span, rider, d => Color.Lerp(Theme.Background, Theme.Info, alphaAt(d)), null);

        /// <summary>
        /// Same with a colour per distance; the ridden part orange, or (<paramref name="dimRidden"/>) its own colour dimmed.
        /// </summary>
        private static void ProfileColumns(Rect r, double from, double to, double[] e, double start, double step, double min, double span,
            double rider, System.Func<double, Color> colorAt, float? dimRidden)
        {
            int cols = Mathf.Max(1, Mathf.FloorToInt(r.width / ProfileColumnW));
            float cw = r.width / cols;
            // Opaque colours (blended over the card): neighbouring columns never double up into lighter lines.
            var bg = Theme.Background;
            var done = Color.Lerp(bg, Theme.Accent, 0.78f);
            float px = r.x + (r.width * (float)((rider - from) / (to - from)));
            for (int c = 0; c < cols; c++)
            {
                double d = from + ((to - from) * (c + 0.5) / cols);
                float h = 8 + (float)((SampleAt(e, start, step, d) - min) / span) * (r.height - 8);
                float x0 = r.x + (c * cw), x1 = x0 + cw;
                var ahead = colorAt(d);
                float split = Mathf.Clamp(px, x0, x1);
                if (split > x0) Ui.Rect(new Rect(x0, r.yMax - h, split - x0, h), dimRidden.HasValue ? Color.Lerp(bg, ahead, dimRidden.Value) : done, 0);
                if (split < x1) Ui.Rect(new Rect(split, r.yMax - h, x1 - split, h), ahead, 0);
            }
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

        private void DrawElevation(Rect r, FreeVelo.Core.World.Route route, double position)
        {
            // The whole round: samples worked out once per route (about one per column).
            const int count = 240;
            double step = route.LengthM / count;
            if (_roundProfileRoute != route)
            {
                _roundProfile = ProfileSamples(route, step / 2, step, count, double.MaxValue);
                _roundProfileRoute = route;
            }

            var e = _roundProfile;
            double min = e.Min(), max = e.Max();
            double span = System.Math.Max(MinRoundSpanM, max - min);
            ProfileColumns(r, 0, route.LengthM, e, step / 2, step, min, span, position >= 0 ? position : double.NegativeInfinity, _ => 0.4f);
            if (position >= 0)
            {
                float px = r.x + (r.width * (float)(position / route.LengthM));
                Ui.Rect(new Rect(px - 1.5f, r.y, 3, r.height), Theme.Text, 1);
            }
        }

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

        private static GUIStyle Clip(GUIStyle style) => Theme.Clipped(style);

        /// <summary>Workout profile in zone colours; <paramref name="progressS"/> ≥ 0 marks the current position.</summary>
        private void WorkoutProfile(Rect r, Workout w, bool background, double progressS = -1)
        {
            if (background) Ui.Rect(r, Theme.Alpha(Theme.Background, 0.5f), Theme.RadiusSmall);
            var info = Info(w);
            int ftp = info.Ftp;
            float total = Mathf.Max(1, w.TotalDurationS);
            var inner = background ? new Rect(r.x + 8, r.y + 8, r.width - 16, r.height - 16) : r;
            float maxPct = 1.6f;
            foreach (var seg in info.Segments)
            {
                float x0 = inner.x + (inner.width * seg.StartS / total);
                float width = inner.width * seg.DurationS / total;
                int steps = seg.Block is RampBlock ? Mathf.Max(1, Mathf.CeilToInt(width / 4)) : 1;
                for (int s = 0; s < steps; s++)
                {
                    double? watts = seg.BaseTargetW(seg.DurationS * (s + 0.5) / steps, ftp);
                    float pct = watts.HasValue ? (float)(watts.Value / ftp) : 0.75f;
                    float h = Mathf.Clamp(pct / maxPct, 0.06f, 1f) * inner.height;
                    var col = watts.HasValue ? ZoneColor(watts.Value, ftp) : Theme.Faint;
                    bool past = progressS >= 0 && seg.StartS + (seg.DurationS * (s + 1f) / steps) <= progressS;
                    Ui.Rect(new Rect(x0 + (s * width / steps), inner.yMax - h, Mathf.Max(1, (width / steps) + (steps == 1 ? -1 : 0.7f)), h), Theme.Alpha(col, past ? 0.45f : 1f), steps == 1 ? 2 : 0);
                }
            }

            if (progressS >= 0)
            {
                float px = inner.x + (inner.width * (float)(progressS / total));
                Ui.Rect(new Rect(px - 1.5f, r.y + 2, 3, r.height - 4), Theme.Text, 1.5f);
            }
        }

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

        /// <summary>The benchmark run: only a small card (stretch, progress, cancel), so the HUD costs next to nothing.</summary>
        private void DrawBenchmark()
        {
            var r = new Rect(24, 24, 360, 104);
            Ui.Card(r);
            GUI.Label(new Rect(r.x + 18, r.y + 14, r.width - 36, 18), L.Get("benchmark").ToUpperInvariant(), Theme.Overline);
            GUI.Label(new Rect(r.x + 18, r.y + 34, r.width - 150, 28), Benchmark.Status, Theme.With(Theme.H3, size: 18));
            var bar = new Rect(r.x + 18, r.yMax - 26, r.width - 150, 8);
            Ui.Rect(bar, Theme.Surface2, 4);
            Ui.Rect(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(Benchmark.Progress), bar.height), Theme.Success, 4);
            if (Ui.Button(new Rect(r.xMax - 122, r.y + 32, 106, 40), L.Get("cancel"), ButtonKind.Ghost)) Benchmark.Instance?.Cancel();
        }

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

        // ------------------------------------------------------------------ settings

        private static void SectionTitle(Rect card, string title, Icon icon)
        {
            Ui.DrawIcon(new Rect(card.x + 24, card.y + 22, 24, 24), icon, Theme.Accent);
            GUI.Label(new Rect(card.x + 58, card.y + 18, card.width - 80, 32), title, Theme.H2);
        }

        // ------------------------------------------------------------------ ride

        // Top of the cards at the right / left side of the ride screen (set by DrawRide).
        private float _sideTop = 24, _leftTop = 100;
        private float _leftY = 100, _leftBottom = 500;

        /// <summary>
        /// The next free place in the left column of the ride screen for a card of this size; false if it does not
        /// fit any more (the card is then left out for now). Cards never choose their own height on the screen, so
        /// they cannot lie on top of each other.
        /// </summary>
        private bool TakeLeft(float width, float height, out Rect card)
        {
            card = new Rect(24, _leftY, width, height);
            if (_leftY + height > _leftBottom + 0.5f) return false;
            _leftY += height + 12;
            return true;
        }

        private void DrawRide()
        {
            var live = _ble.Hub.Live;
            var pos = _ride.Position;
            var state = _ride.WorkoutState;
            int ftp = AppSettings.FtpW;
            bool workout = _ride.Engine != null && state != null;

            // Top left: pause / end
            if (Ui.IconButton(new Rect(24, 24, 60, 60), _ride.IsPaused ? Icon.Play : Icon.Pause)) _ride.TogglePause();
            if (Ui.IconButton(new Rect(92, 24, 60, 60), Icon.Stop)) _confirmEnd = true;

            // Metrics bar (top centre, as wide as the pause / stop buttons allow); the side cards go below it.
            float barW = Mathf.Min(1080, _w - (2 * 172));
            var bar = new Rect((_w - barW) / 2f, 16, barW, 124);
            Ui.Card(bar, Theme.Alpha(Theme.Background, 0.88f));
            float powerW = barW * 0.2f;
            float side = (barW - powerW) / 6f;

            // Left: the ride so far (time, distance, elevation gained); right: live values (speed, cadence, heart rate).
            // All six share one fixed font size: the largest at which the widest value of each field fits (it only
            // depends on the screen width, so it does not change while riding).
            double km = _ride.RideDistanceM / 1000;
            var metrics = new (Icon Icon, string Value, string Unit, Color Color)[]
            {
                (Icon.Timer, Ui.Clock(_ride.ElapsedS), null, Theme.Text),
                (Icon.Distance, km < 10 ? $"{km:0.00}" : $"{km:0.0}", "km", Theme.Info),
                (Icon.Ascent, $"{_ride.AscentM:0}", "m", Theme.Success),
                (Icon.Speed, $"{_ride.SpeedMps * 3.6:0.0}", "km/h", Theme.Text),
                (Icon.Cadence, live.CadenceRpm.HasValue ? $"{live.CadenceRpm:0}" : "–", "rpm", Theme.Text),
                (Icon.Heart, live.HeartRateBpm.HasValue ? $"{live.HeartRateBpm}" : "–", "bpm", Theme.HeartRed),
            };
            var metricStyle = Theme.With(Theme.Value, anchor: TextAnchor.MiddleCenter, size: MetricFontSize(side));

            for (int i = 0; i < 3; i++) Metric(new Rect(bar.x + (i * side), bar.y, side, bar.height), metrics[i].Icon, metrics[i].Value, metrics[i].Unit, metrics[i].Color, metricStyle);

            // Power (centre), coloured by how well the target is held.
            var p = new Rect(bar.x + (3 * side), bar.y - 8, powerW, bar.height + 16);
            Ui.Card(p, Theme.Surface2, overlaps: true); // taller than the bar on purpose
            Color powerColor = Theme.Text;
            if (workout && state.TargetW.HasValue && state.TargetW.Value > 0)
            {
                double ratio = _ride.PowerShown / state.TargetW.Value;
                powerColor = ratio < 0.94 ? Theme.Warning : ratio > 1.06 ? Theme.Danger : Theme.Success;
            }

            GUI.Label(new Rect(p.x, p.y + 10, p.width, 18), L.Get("power").ToUpperInvariant(), Theme.With(Theme.Overline, anchor: TextAnchor.MiddleCenter));
            GUI.Label(new Rect(p.x, p.y + 26, p.width, 70), $"{_ride.PowerShown:0}<size=24><color=#B3BECA> W</color></size>", Theme.With(Theme.Display, powerColor, 60));
            string sub = workout && state.TargetW.HasValue ? $"{L.Get("target")} {state.TargetW} W" : $"{_ride.PowerShown / Mathf.Max(1f, AppSettings.RiderWeightKg):0.0} W/kg";
            GUI.Label(new Rect(p.x, p.yMax - 32, p.width, 22), sub, Theme.With(Theme.Caption, anchor: TextAnchor.MiddleCenter));

            for (int i = 3; i < 6; i++) Metric(new Rect(p.xMax + ((i - 3) * side), bar.y, side, bar.height), metrics[i].Icon, metrics[i].Value, metrics[i].Unit, metrics[i].Color, metricStyle);

            // Chips under the bar: gradient (and braking)
            float cy = bar.yMax + 16;
            // The side cards start right under the bar where the screen is wide enough that the chips and warnings in
            // the middle cannot reach them (phones); on narrow screens they stay below those.
            _sideTop = _w - 344 > (_w / 2f) + 300 ? bar.yMax + 14 : cy + 54;
            _leftTop = _sideTop;

            // The left column is a stack: each card takes the next free place (TakeLeft), down to the bottom strip
            // (in group rides to the row of emoji buttons above it).
            _leftY = _leftTop;
            _leftBottom = _h - 136 - 12 - (_ride.IsGroupRide ? 70 : 0);
            string grade = $"{pos.GradePercent:+0.0;-0.0;0.0} %";
            var gradeColor = pos.GradePercent > 4 ? Theme.Danger : pos.GradePercent > 1.5 ? Theme.Warning : pos.GradePercent < -1.5 ? Theme.Info : Theme.Muted;
            var chipStyle = Theme.With(Theme.H3, size: 17, anchor: TextAnchor.MiddleLeft);
            // The gradient only on climbs from 3 % (not on flat roads or descents).
            bool showGrade = pos.GradePercent >= 3;
            float w2 = showGrade ? chipStyle.CalcSize(new GUIContent(grade)).x + 56 : 0;
            string brake = L.Get("braking");
            float w3 = _ride.IsBraking ? chipStyle.CalcSize(new GUIContent(brake)).x + 56 : 0;
            float cx = (_w - (w2 + w3 + (w2 > 0 && w3 > 0 ? 10 : 0))) / 2f;
            if (showGrade) InfoChip(new Rect(cx, cy, w2, 38), Icon.GradeUp, grade, gradeColor, chipStyle);
            if (_ride.IsBraking) InfoChip(new Rect(cx + w2 + (w2 > 0 ? 10 : 0), cy, w3, 38), Icon.Hand, brake, Theme.Warning, chipStyle);

            // Warnings
            string warning = _ble.Hub.TrainerAddress == null ? L.Get("no_trainer")
                : _ride.IsAutoPaused ? L.Get("paused_pedal")
                : _ble.Hub.LowCadenceProtectionActive ? L.Get("low_cadence")
                : _ble.Hub.ErgSpeedTooHigh ? (_ble.Hub.ErgMaxSpeedKmh is double max && max >= 5
                    ? string.Format(L.Get("erg_too_fast_kmh"), max)
                    : L.Get("erg_too_fast"))
                : _ride.IsPaused ? L.Get("paused")
                : null;
            if (warning != null)
            {
                // Big enough to read at a glance; shrunk if it would reach the cards at the sides.
                float maxW = _w - (2 * 376);
                var style = Theme.With(Theme.Body, Theme.Background, 23, TextAnchor.MiddleCenter);
                float ww = style.CalcSize(new GUIContent(warning)).x + 56;
                if (ww > maxW)
                {
                    style = Theme.With(Theme.Body, Theme.Background, Mathf.Max(16, Mathf.FloorToInt(23 * (maxW - 56) / (ww - 56))), TextAnchor.MiddleCenter);
                    ww = Mathf.Min(maxW, style.CalcSize(new GUIContent(warning)).x + 56);
                }

                var wr = new Rect((_w - ww) / 2f, cy + 48, ww, 54);
                Ui.Rect(wr, Theme.Warning, 27);
                GUI.Label(wr, warning, Clip(style));
            }

            if (workout) DrawWorkoutPanel();
            else DrawRideStrip();
            if (!_ride.IsGroupRide) DrawJunctionCard(workout);
            DrawClimbTimer();
            if (_ride.GearsActive) DrawGearControl(rowHeight: workout ? 112 : 96);
            if (_ride.IsGroupRide && _group != null) DrawGroupOverlay();

            // Cue
            if (!string.IsNullOrEmpty(_ride.CueText) && _ride.ClockS < _ride.CueUntil)
            {
                float a = Mathf.Clamp01((_ride.CueUntil - _ride.ClockS) / 1.5f);
                var old = GUI.color;
                GUI.color = new Color(1, 1, 1, a);
                // Only as wide as the gap between the side cards (workout panel on the right, left column): longer
                // cues wrap onto more lines, and the font shrinks if they would still get too tall.
                var content = new GUIContent(_ride.CueText);
                float maxW = Mathf.Max(260, _w - (2 * 368));
                var style = Theme.With(Theme.H1, size: 40, anchor: TextAnchor.MiddleCenter);
                float cw = Mathf.Min(maxW, style.CalcSize(content).x + 80); // measured on one line
                style = Theme.With(Theme.H1, size: 40, anchor: TextAnchor.MiddleCenter, wrap: true);
                float ch = style.CalcHeight(content, cw - 48) + 36;
                for (int size = 36; ch > 170 && size >= 22; size -= 4)
                {
                    style = Theme.With(Theme.H1, size: size, anchor: TextAnchor.MiddleCenter, wrap: true);
                    ch = style.CalcHeight(content, cw - 48) + 36;
                }

                ch = Mathf.Max(100, ch);
                var r = new Rect((_w - cw) / 2f, (_h - ch) / 2f, cw, ch);
                Ui.Card(r, Theme.Alpha(Theme.Background, 0.85f), 28);
                GUI.Label(new Rect(r.x + 24, r.y, r.width - 48, r.height), content, style);
                GUI.color = old;
            }

            if (_confirmEnd)
            {
                UiCheck.Modal();
                DrawEndConfirm();
            }
        }

        /// <summary>Metric in the ride bar: icon above, value with unit (no text label, so it fits in every language).</summary>
        /// <summary>Widest value of each field in the ride bar (the font is sized for these).</summary>
        private static readonly (string Value, string Unit)[] WidestMetrics =
        {
            ("8:88:88", null), ("188.8", "km"), ("8888", "m"), ("88.8", "km/h"), ("188", "rpm"), ("188", "bpm"),
        };

        private float _metricFontWidth = -1;
        private int _metricFontSize;

        private int MetricFontSize(float width)
        {
            if (Mathf.Abs(width - _metricFontWidth) < 0.5f) return _metricFontSize;
            var style = Theme.With(Theme.Value, size: 48, anchor: TextAnchor.MiddleCenter);
            foreach (var (value, unit) in WidestMetrics)
            {
                while (style.fontSize > 18 && style.CalcSize(new GUIContent(MetricText(value, unit))).x > width - 8) style.fontSize -= 1;
            }

            _metricFontWidth = width;
            _metricFontSize = style.fontSize;
            return _metricFontSize;
        }

        private static string MetricText(string value, string unit) => unit != null ? $"{value}<size=15><color=#B3BECA> {unit}</color></size>" : value;

        /// <summary>Metric in the ride bar: icon above, value with unit (no text label, so it fits in every language).</summary>
        private static void Metric(Rect r, Icon icon, string value, string unit, Color iconColor, GUIStyle style)
        {
            Ui.DrawIcon(new Rect(r.center.x - 10, r.y + 16, 20, 20), icon, iconColor);
            GUI.Label(new Rect(r.x, r.y + 38, r.width, 72), MetricText(value, unit), style);
        }

        private static void InfoChip(Rect r, Icon icon, string text, Color iconColor, GUIStyle style)
        {
            Ui.Card(r, Theme.Alpha(Theme.Background, 0.85f), r.height / 2f);
            Ui.DrawIcon(new Rect(r.x + 14, r.center.y - 9, 18, 18), icon, iconColor);
            GUI.Label(new Rect(r.x + 40, r.y, r.width - 48, r.height), text, style);
        }

        private void DrawEndConfirm()
        {
            Ui.Rect(_full, new Color(0, 0, 0, 0.5f), 0);
            var r = new Rect((_w - 520) / 2f, (_h - 230) / 2f, 520, 230);
            Ui.Card(r, Theme.Surface, 24);
            GUI.Label(new Rect(r.x + 32, r.y + 28, r.width - 64, 40), L.Get("end_ride_q"), Theme.H2);
            GUI.Label(new Rect(r.x + 32, r.y + 70, r.width - 64, 50), L.Get("end_ride_hint"), Theme.BodyMuted);
            if (Ui.Button(new Rect(r.x + 32, r.yMax - 84, 216, 56), L.Get("continue_riding"), ButtonKind.Secondary)) _confirmEnd = false;
            if (Ui.Button(new Rect(r.xMax - 248, r.yMax - 84, 216, 56), L.Get("end_ride"), ButtonKind.Primary, Icon.Stop))
            {
                _confirmEnd = false;
                _ride.EndRide();
            }
        }

        private void DrawWorkoutPanel()
        {
            var engine = _ride.Engine;
            var state = _ride.WorkoutState;
            int ftp = engine.FtpW;

            // Interval card (right)
            var card = new Rect(_w - 344, _sideTop, 320, 344);
            if (_ride.WorkoutComplete)
            {
                // Done: the ride continues as a free ride (trainer simulates the road).
                card.height = 150;
                Ui.Card(card, Theme.Alpha(Theme.Background, 0.88f));
                GUI.Label(new Rect(card.x + 22, card.y + 18, card.width - 44, 18), L.Get("finished").ToUpperInvariant(), Theme.With(Theme.Overline, Theme.Success));
                GUI.Label(new Rect(card.x + 22, card.y + 42, card.width - 44, 48), L.Get("free_ride_on"), Theme.With(Theme.H1, size: 30));
                GUI.Label(new Rect(card.x + 22, card.y + 92, card.width - 44, 44), $"Workout {Ui.Clock(engine.TotalDurationS)} · {L.Get("time")} {Ui.Clock(_ride.ElapsedS)}", Theme.Caption);
            }
            else
            {
                Ui.Card(card, Theme.Alpha(Theme.Background, 0.88f));
            }

            if (state.Segment != null && !_ride.WorkoutComplete)
            {
                var seg = state.Segment;
                // Skip: top-right corner of the card, well away from the intensity buttons at the bottom.
                const float skipS = 56;
                var skip = new Rect(card.xMax - 12 - skipS, card.y + 12, skipS, skipS);
                if (Ui.IconButton(skip, Icon.Skip, ButtonKind.Ghost)) _ride.SkipBlock();
                Ui.Outline(skip, Theme.Alpha(Theme.Text, 0.35f), 2, Theme.RadiusSmall + 2);
                float headW = card.width - 22 - 12 - skipS - 8;

                string kind = seg.Repeat.HasValue ? $"{L.Get("interval")} {seg.Repeat}" : L.Get("block");
                GUI.Label(new Rect(card.x + 22, card.y + 18, headW, 18), kind.ToUpperInvariant(), Theme.Overline);
                if (state.TargetW.HasValue)
                {
                    var zc = ZoneColor(state.TargetW.Value, ftp);
                    Ui.Rect(new Rect(card.x + 22, card.y + 46, 8, 40), zc, 4);
                    GUI.Label(new Rect(card.x + 40, card.y + 42, headW - 18, 48), $"{state.TargetW} W <size=18><color=#B3BECA>{state.TargetW.Value * 100.0 / ftp:0} %</color></size>", Theme.With(Theme.H1, size: 34));
                }
                else
                {
                    GUI.Label(new Rect(card.x + 22, card.y + 42, headW, 48), L.Get("free"), Theme.With(Theme.H1, size: 30));
                }

                GUI.Label(new Rect(card.x, card.y + 92, card.width, 76), Ui.Clock(state.SegmentRemainingS), Theme.With(Theme.Display, size: 64));
                float progress = seg.DurationS > 0 ? Mathf.Clamp01((float)(1 - (state.SegmentRemainingS / seg.DurationS))) : 0;
                var pb = new Rect(card.x + 22, card.y + 172, card.width - 44, 8);
                Ui.Rect(pb, Theme.Surface3, 4);
                Ui.Rect(new Rect(pb.x, pb.y, pb.width * progress, pb.height), Theme.Accent, 4);

                // What comes next, big enough to read while riding; shrunk if a long text would not fit the card.
                var infoStyle = Clip(Theme.With(Theme.Body, Theme.Muted, 20));
                float y = card.y + 190;
                if (state.Cadence.HasValue)
                {
                    GUI.Label(new Rect(card.x + 22, y, card.width - 44, 28), $"{L.Get("cadence")}: {state.Cadence}", infoStyle);
                    y += 30;
                }

                if (state.NextSegment != null)
                {
                    var next = state.NextSegment;
                    double? nextW = next.BaseTargetW(0, ftp);
                    string nextText = nextW.HasValue ? $"{nextW.Value * engine.GlobalIntensity:0} W" : L.Get("free");
                    string nextLine = $"{L.Get("next")}: {Ui.Clock(next.DurationS)} @ {nextText}";
                    float fit = infoStyle.CalcSize(new GUIContent(nextLine)).x;
                    if (fit > card.width - 44) infoStyle = Clip(Theme.With(Theme.Body, Theme.Muted, Mathf.Max(14, Mathf.FloorToInt(20 * (card.width - 44) / fit))));
                    GUI.Label(new Rect(card.x + 22, y, card.width - 44, 28), nextLine, infoStyle);
                }

                // Intensity: big targets for a finger while riding, spread over the whole card width.
                const float bs = 64;
                var row = new Rect(card.x + 22, card.yMax - 20 - bs, card.width - 44, bs);
                if (Ui.IconButton(new Rect(row.x, row.y, bs, bs), Icon.ChevronLeft)) _ride.AdjustBlockIntensity(-0.02);
                GUI.Label(new Rect(row.x + bs, row.y, row.width - (2 * bs), bs), $"{state.SegmentIntensity * 100:0} %", Theme.With(Theme.H3, size: 26, anchor: TextAnchor.MiddleCenter));
                if (Ui.IconButton(new Rect(row.xMax - bs, row.y, bs, bs), Icon.ChevronRight)) _ride.AdjustBlockIntensity(0.02);
            }

            // Workout profile (bottom)
            var graph = new Rect(24, _h - 136, BottomRowWidth, 112);
            Ui.Card(graph, Theme.Alpha(Theme.Background, 0.85f));
            WorkoutProfile(new Rect(graph.x + 16, graph.y + 30, graph.width - 32, graph.height - 42), engine.Workout, false, engine.ElapsedS);
            GUI.Label(new Rect(graph.x + 18, graph.y + 6, 300, 22), $"{Ui.Clock(engine.ElapsedS)} / {Ui.Clock(engine.TotalDurationS)}", Theme.Caption);
        }

        // ------------------------------------------------------------------ summary

        private void DrawSummary()
        {
            var s = _ride.Summary;
            Ui.Rect(_full, new Color(0, 0, 0, 0.45f), 0);
            float cw = Mathf.Min(900, _w - 80);
            const int tileCount = 6, cols = 3; // always two full rows
            // Header (title, FTP result), the stats in the middle (scrolls if the screen is too low for them), and
            // the two rows of buttons at the bottom: nothing overlaps whatever the ride contains.
            const float headerH = 108, actionsH = 164;
            float middleH = (((tileCount + cols - 1) / cols) * 92) + 8 + (s.PowerCurve != null && s.PowerCurve.Count > 0 ? 146 : 0) + SummaryClimbsH(s);
            float ch = Mathf.Min(_h - 40, headerH + middleH + actionsH);
            var r = new Rect((_w - cw) / 2f, (_h - ch) / 2f, cw, ch);
            Ui.Card(r, Theme.Surface, 24);
            float x = r.x + 32, w = r.width - 64;

            // FTP test result: in the header, right of the title.
            float ftpW = 0;
            if (s.EstimatedFtpW.HasValue)
            {
                bool changed = s.EstimatedFtpW != AppSettings.FtpW;
                float aw = changed ? Ui.ButtonWidth(L.Get("apply_short"), true, 44) : 0;
                var valueStyle = Theme.With(Theme.Value, size: 24);
                string value = changed
                    ? $"{s.EstimatedFtpW} W  <size=16><color=#B3BECA>({L.Get("ftp_before")} {AppSettings.FtpW} W)</color></size>"
                    : $"{s.EstimatedFtpW} W  <size=16><color=#B3BECA>= {L.Get("ftp_current")}</color></size>";
                float textW = Mathf.Max(valueStyle.CalcSize(new GUIContent(value)).x, 150);
                ftpW = 58 + textW + (changed ? aw + 24 : 16);
                var f = new Rect(x + w - ftpW, r.y + 24, ftpW, 64);
                Ui.Rect(f, Theme.Alpha(Theme.Accent, 0.14f), Theme.RadiusSmall);
                Ui.DrawIcon(new Rect(f.x + 16, f.center.y - 13, 26, 26), Icon.Target, Theme.Accent);
                GUI.Label(new Rect(f.x + 54, f.y + 8, textW, 18), L.Get("new_ftp").ToUpperInvariant(), Theme.Overline);
                GUI.Label(new Rect(f.x + 54, f.y + 26, textW + 4, 32), value, valueStyle);
                if (changed && Ui.Button(new Rect(f.xMax - 10 - aw, f.y + 10, aw, 44), L.Get("apply_short"), ButtonKind.Primary, Icon.Check))
                {
                    AppSettings.FtpW = s.EstimatedFtpW.Value;
                    HistoryStore.RecordFtp(s.EstimatedFtpW.Value, "test");
                    Ui.Toast("✓ FTP " + AppSettings.FtpW + " W");
                }
            }

            float titleW = w - 68 - (ftpW > 0 ? ftpW + 16 : 0);
            Ui.Rect(new Rect(x, r.y + 30, 52, 52), Theme.Alpha(Theme.Success, 0.18f), 26);
            Ui.DrawIcon(new Rect(x + 13, r.y + 43, 26, 26), Icon.Check, Theme.Success);
            GUI.Label(new Rect(x + 68, r.y + 26, titleW, 36), L.Get("ride_complete"), Clip(Theme.With(Theme.H1)));
            GUI.Label(new Rect(x + 68, r.y + 62, titleW, 24), s.Title, Clip(Theme.With(Theme.BodyMuted)));

            // Middle: scrolls when it is taller than the room between header and buttons.
            var middle = new Rect(x, r.y + headerH, w, ch - headerH - actionsH);
            bool scroll = middleH > middle.height + 0.5f;
            float mx = x, y = middle.y;
            if (scroll)
            {
                Ui.BeginScroll(1900, middle, middleH);
                mx = 0;
                y = 0;
            }

            // Stat tiles: the ride (time, distance, elevation), then the effort (power, calories, heart rate).
            var tiles = new List<(string Label, string Value)>
            {
                (L.Get("time"), Ui.Clock(s.DurationS)),
                (L.Get("distance"), $"{s.DistanceM / 1000:0.00} km"),
                (L.Get("ascent"), $"{s.AscentM:0} m"),
                (L.Get("avg_power"), $"{s.AvgPowerW:0} W"),
                (L.Get("calories"), $"{s.Kcal:0} kcal"),
                s.AvgHeartRate.HasValue
                    ? (L.Get("avg_hr"), $"{s.AvgHeartRate:0} bpm")
                    : (L.Get("max_power"), $"{s.MaxPowerW ?? 0} W"),
            };
            float tw = (w - (12 * (cols - 1))) / cols;
            for (int i = 0; i < tiles.Count; i++)
            {
                var t = new Rect(mx + ((i % cols) * (tw + 12)), y + ((i / cols) * 92), tw, 80);
                Ui.Rect(t, Theme.Surface2, Theme.RadiusSmall);
                GUI.Label(new Rect(t.x + 16, t.y + 12, t.width - 32, 18), tiles[i].Label.ToUpperInvariant(), Theme.Overline);
                GUI.Label(new Rect(t.x + 16, t.y + 32, t.width - 32, 40), tiles[i].Value, Theme.With(Theme.Value, size: 28));
            }

            y += (((tiles.Count + cols - 1) / cols) * 92) + 8;

            // Power curve as bars
            if (s.PowerCurve != null && s.PowerCurve.Count > 0)
            {
                GUI.Label(new Rect(mx, y, 300, 18), L.Get("power_curve").ToUpperInvariant(), Theme.Overline);
                var curve = s.PowerCurve.ToList();
                double max = curve.Max(kv => kv.Value);
                float bw = (w - (10 * (curve.Count - 1))) / curve.Count; // bars share the full width
                for (int i = 0; i < curve.Count; i++)
                {
                    float h = 14 + (float)(curve[i].Value / max) * 50;
                    var b = new Rect(mx + (i * (bw + 10)), y + 116 - h, bw, h);
                    Ui.Rect(b, ZoneColor(curve[i].Value, AppSettings.FtpW), 6);
                    GUI.Label(new Rect(b.x, b.y - 22, bw, 20), $"{curve[i].Value:0}", Theme.With(Theme.Caption, Theme.Text, 14, TextAnchor.MiddleCenter));
                    GUI.Label(new Rect(b.x, y + 118, bw, 20), FormatDuration(curve[i].Key), Theme.With(Theme.Caption, size: 13, anchor: TextAnchor.MiddleCenter));
                }

                y += 146;
            }

            DrawSummaryClimbs(s, mx, y, w);
            if (scroll) Ui.EndScroll(1900, middle, middleH);

            // Buttons. Row 1: what to do with the file, sharing the full width. Row 2: Garmin on the left, "Done"
            // (the main action) on the right.
            const float bh = 56, gap = 12;
            float row1 = r.yMax - 24 - bh - gap - bh, row2 = r.yMax - 24 - bh;
            bool hasFile = !string.IsNullOrEmpty(s.FitPath);
            if (hasFile)
            {
                float w1 = Ui.ButtonWidth(L.Get("share"), true, bh), w2 = Ui.ButtonWidth(L.Get("save_downloads"), true, bh);
                // Wide enough for each of its states (upload / uploading / view), so the button never changes size.
                float w3 = Mathf.Max(Ui.ButtonWidth(L.Get("strava_uploading"), true, bh),
                    Mathf.Max(Ui.ButtonWidth(L.Get("strava_upload"), true, bh), Ui.ButtonWidth(L.Get("strava_view"), true, bh)));
                // Stretch (or, on narrow screens, shrink) the three so the row is exactly as wide as the card's content.
                float k = (w - (2 * gap)) / (w1 + w2 + w3);
                w1 *= k;
                w2 *= k;
                w3 = w - (2 * gap) - w1 - w2;
                if (Ui.Button(new Rect(x, row1, w1, bh), L.Get("share"), ButtonKind.Secondary, Icon.Share)) Ui.Toast(FileActions.Share(s.FitPath, L.Get("share")));
                if (Ui.Button(new Rect(x + w1 + gap, row1, w2, bh), L.Get("save_downloads"), ButtonKind.Secondary, Icon.Download)) Ui.Toast(FileActions.SaveToDownloads(s.FitPath));
                DrawSummaryStravaButton(new Rect(x + w1 + w2 + (2 * gap), row1, w3, bh), s.FitPath, s.Title);

                // Garmin has no upload for individuals: save the FIT file to Downloads and open Garmin Connect's import page.
                float gw = Mathf.Min(Ui.ButtonWidth(L.Get("garmin_open_import"), true, bh), w - 200 - gap);
                if (Ui.Button(new Rect(x, row2, gw, bh), L.Get("garmin_open_import"), ButtonKind.Secondary, Icon.Share))
                {
                    string saved = FileActions.SaveToDownloads(s.FitPath);
                    if (saved.StartsWith("✗")) Ui.Toast(saved);
                    else
                    {
                        Ui.Toast(string.Format(L.Get("garmin_import_hint"), System.IO.Path.GetFileName(s.FitPath)));
                        Application.OpenURL(GarminImportPage);
                    }
                }
            }

            if (Ui.Button(new Rect(x + w - 200, row2, 200, bh), L.Get("done"), ButtonKind.Primary, Icon.Check))
            {
                _ride.Close();
                Navigate(Page.Home);
            }
        }

        /// <summary>Garmin Connect's page for uploading activity files (manual import).</summary>
        private const string GarminImportPage = "https://connect.garmin.com/app/import-data";

        private static string FormatDuration(int seconds) => seconds < 60 ? $"{seconds}s" : seconds < 3600 ? $"{seconds / 60}m" : $"{seconds / 3600}h";

        private static string FormatTime(double seconds) => Ui.Clock(seconds);
    }
}
