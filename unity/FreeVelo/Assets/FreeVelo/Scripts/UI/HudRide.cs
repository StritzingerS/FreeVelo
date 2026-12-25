using System.Collections.Generic;
using System.Linq;
using FreeVelo.App;
using FreeVelo.Core.Ui;
using FreeVelo.Core.Workouts;
using FreeVelo.Net;
using FreeVelo.Ride;
using FreeVelo.Shared.Api;
using FreeVelo.Shared.Live;
using FreeVelo.World;
using UnityEngine;
using UnityEngine.UIElements;
using Route = FreeVelo.Core.World.Route;

namespace FreeVelo.UI
{
    /// <summary>
    /// The ride screen on UI Toolkit (it was IMGUI until 9 Dec 2026): metrics bar, side cards, elevation and workout
    /// profiles, gears, group ride, cues. Built once per ride; every frame only what changed is written (texts are
    /// formatted only when their rounded value changes, profiles are drawn again only when they would look different),
    /// so the layout is not recomputed while riding. Laid out with flexbox in dp like the menus, so the rider's text
    /// size applies here too.
    /// </summary>
    public sealed partial class Hud
    {
        private VisualElement _rideRoot;
        private VisualElement _rideContent;
        private Vector4 _ridePadding;
        private string _rideKey;

        // Regions
        private VisualElement _rideLeft;
        private VisualElement _rideRight;
        private VisualElement _rideTags;
        private VisualElement _rideBottom;
        private VisualElement _rideMiddle;
        private VisualElement _rideCentre;
        private bool _rideNarrow;

        // Top
        private VisualElement _pauseIcon;
        private bool? _pauseShown;
        private VisualElement _metricBar;
        private readonly RideMetric[] _metrics = new RideMetric[6];
        private const float NarrowMetricIcon = 24; // the icon beside the value and its margin (stylesheet)
        private Label _powerValue;
        private Label _powerSub;
        private int _powerKey = int.MinValue, _powerSubKey = int.MinValue, _powerColor = -1;

        // Middle
        private VisualElement _gradeChip;
        private Label _gradeText;
        private VisualElement _gradeIcon;
        private int _gradeKey = int.MinValue;
        private VisualElement _brakeChip;
        private Label _warning;
        private VisualElement _cue;
        private Label _cueText;

        // Workout card and profile
        private VisualElement _workoutCard, _workoutActive, _workoutDone;
        private Label _wKind, _wTarget, _wRemaining, _wCadence, _wNext, _wIntensity, _wDoneInfo;
        private VisualElement _wZone, _wProgress;
        private int _wKindKey = int.MinValue, _wTargetKey = int.MinValue, _wRemainingKey = int.MinValue, _wNextKey = int.MinValue, _wCadenceKey = int.MinValue, _wIntensityKey = int.MinValue, _wProgressKey = -1, _wDoneKey = -1;
        private VisualElement _workoutStrip, _workoutCanvas;
        private Label _workoutClock;
        private int _workoutClockKey = -1, _workoutDrawKey = -1;

        // Elevation strip
        private VisualElement _strip, _stripCanvas;
        private Label _stripTitle, _stripCorner;
        private float _stripAt;
        private bool _stripShown, _stripClimbing;
        private Route _stripRoute;
        private long _stripDrawKey = long.MinValue;

        // Junction, climb, gears
        private VisualElement _junctionCard, _junctionOptions;
        private Label _junctionIn;
        private int _junctionBuilt = -1;
        private int _junctionInKey = -1;
        private readonly List<VisualElement> _junctionRows = new List<VisualElement>();
        private VisualElement _climbCard, _climbProgress;
        private Label _climbName, _climbClock, _climbGap, _climbToGo, _climbGain, _climbBestText;
        private string _climbRecordFor;
        private (double BestS, int Count)? _climbRecord;
        private int _climbClockKey = -1, _climbGapKey = int.MinValue, _climbToGoKey = -1, _climbGainKey = -1, _climbProgressKey = -1;
        private VisualElement _gearPill, _gearMinus, _gearPlus;
        private Label _gearValue;
        private int _gearKey = -1;

        // Group ride
        private VisualElement _groupCard, _groupRows, _groupStatus, _emojiRow, _emojiBubbles;
        private Label _groupTitle, _groupStatusText;
        private float _groupAt;
        private readonly List<GroupRow> _groupRowPool = new List<GroupRow>();
        private readonly Dictionary<ushort, NameTag> _tags = new Dictionary<ushort, NameTag>();
        private readonly List<VisualElement> _ownBubbles = new List<VisualElement>();

        // End confirm
        private VisualElement _endConfirm;

        // Fitting the side columns
        private int _placement = -1;
        private float _compactBelow = -1;

        private sealed class RideMetric
        {
            public Label Value;
            public int Key = int.MinValue;
        }

        private sealed class GroupRow
        {
            public VisualElement Row, Dot, Tow;
            public Label Name, Wkg, Gap;
        }

        private sealed class NameTag
        {
            public VisualElement Root, Dot, Bubble, BubbleIcon;
            public Label Name;
            public bool Used;
        }

        // ------------------------------------------------------------------ lifecycle

        private bool RideScreenWanted => _ble != null && _ride != null && _ride.State == RideState.Riding && (_world == null || _world.IsLoaded);

        /// <summary>Shows and updates the ride screen while riding; removes it afterwards.</summary>
        private void UpdateRideScreen()
        {
            if (_rideRoot != null && RideScreenWanted) ReadRideKeys(); // may end the ride
            if (!RideScreenWanted)
            {
                if (_uiPanel != null) _uiPanel.Riding = false;
                if (_rideRoot != null)
                {
                    _rideRoot.RemoveFromHierarchy();
                    _rideRoot = null;
                    _tags.Clear();
                    _groupRowPool.Clear();
                    _ownBubbles.Clear();
                    _junctionRows.Clear();
                }

                _confirmEnd = false;
                return;
            }

            if (_uiPanel == null) _uiPanel = UiPanel.Create();
            string key = UiKey();
            _uiPanel.Riding = true;
            if (_rideRoot == null || !ReferenceEquals(key, _rideKey)) BuildRideScreen(key);
            PlaceRideScreen();
            UpdateRide();
        }

        /// <summary>
        /// Keys while riding on a PC (listed in Settings → App): the same as the buttons on the screen. Not on Android,
        /// where the back gesture arrives as Esc.
        /// </summary>
        private void ReadRideKeys()
        {
            var keys = UnityEngine.InputSystem.Keyboard.current;
            if (keys == null || !_uiPanel.Desktop) return;
            // Windows' own shortcuts: Windows key + arrows moves the window, Alt+Enter is full screen.
            if (keys.leftMetaKey.isPressed || keys.rightMetaKey.isPressed || keys.altKey.isPressed || keys.ctrlKey.isPressed) return;

            if (keys.escapeKey.wasPressedThisFrame) _confirmEnd = !_confirmEnd;
            if (_confirmEnd)
            {
                // The dialog is open: nothing behind it reacts, as with the mouse.
                if (keys.enterKey.wasPressedThisFrame || keys.numpadEnterKey.wasPressedThisFrame)
                {
                    _confirmEnd = false;
                    _ride.EndRide();
                }

                return;
            }

            if (keys.spaceKey.wasPressedThisFrame) _ride.TogglePause();
            if (keys.upArrowKey.wasPressedThisFrame) _ride.Shift(+1);
            if (keys.downArrowKey.wasPressedThisFrame) _ride.Shift(-1);

            // The options are in order from left to right; only while the junction card shows them.
            int turn = (keys.rightArrowKey.wasPressedThisFrame ? 1 : 0) - (keys.leftArrowKey.wasPressedThisFrame ? 1 : 0);
            var junction = turn != 0 && _junctionCard.parent != null ? _ride.NextJunction() : null;
            if (junction != null) _ride.ChooseTurn(Mathf.Clamp(junction.Chosen + turn, 0, junction.Options.Count - 1));
        }

        private void PlaceRideScreen()
        {
            var size = _uiPanel.ScreenPixels;
            var safe = _uiPanel.SafeArea;
            float s = _uiPanel.Scale;
            if (_uiPanel.Narrow != _rideNarrow) ArrangeRideScreen(_uiPanel.Narrow);
            float edge = _rideNarrow ? 10 : 16;
            var padding = new Vector4(((size.y - safe.yMax) / s) + (edge * 0.75f), (safe.y / s) + edge, (safe.x / s) + edge, ((size.x - safe.xMax) / s) + edge);
            if (padding == _ridePadding) return;
            _ridePadding = padding;
            _rideContent.style.paddingTop = padding.x;
            _rideContent.style.paddingBottom = padding.y;
            _rideContent.style.paddingLeft = padding.z;
            _rideContent.style.paddingRight = padding.w;
        }

        /// <summary>
        /// A narrow window on a PC: no room for a centre between the two columns, so its chips and warnings go above
        /// them and the emoji buttons below (the rest is in the stylesheet, .fv-narrow).
        /// </summary>
        private void ArrangeRideScreen(bool narrow)
        {
            _rideNarrow = narrow;
            if (narrow)
            {
                _rideContent.Insert(_rideContent.IndexOf(_rideMiddle), _rideCentre);
                _rideContent.Insert(_rideContent.IndexOf(_rideBottom), _emojiRow);
            }
            else
            {
                _rideMiddle.Insert(1, _rideCentre);
                _rideCentre.Add(_emojiRow);
            }
        }

        // ------------------------------------------------------------------ building

        private void BuildRideScreen(string key)
        {
            _rideRoot?.RemoveFromHierarchy();
            _tags.Clear();
            _groupRowPool.Clear();
            _ownBubbles.Clear();
            _junctionRows.Clear();
            _rideKey = key;
            _placement = -1;
            _junctionBuilt = -1;
            _compactBelow = -1;
            _pauseShown = null;
            ResetRideKeys();

            _rideRoot = new VisualElement { pickingMode = PickingMode.Ignore };
            _rideRoot.AddToClassList("fv-ride-screen");

            // Name tags over the other riders' heads (under the cards).
            _rideTags = Layer();
            _rideRoot.Add(_rideTags);

            var content = new VisualElement { pickingMode = PickingMode.Ignore };
            content.AddToClassList("fv-r-content");
            _rideRoot.Add(content);
            _rideContent = content;
            _ridePadding = new Vector4(-1, -1, -1, -1);

            content.Add(BuildRideTop());

            var middle = new VisualElement { pickingMode = PickingMode.Ignore };
            middle.AddToClassList("fv-r-middle");
            content.Add(middle);
            _rideMiddle = middle;
            _rideNarrow = false; // built for a wide screen, PlaceRideScreen rearranges it

            _rideLeft = Stack("fv-r-left");
            var leftColumn = new VisualElement { pickingMode = PickingMode.Ignore };
            leftColumn.AddToClassList("fv-r-column");
            leftColumn.Add(_rideLeft);
            middle.Add(leftColumn);

            var centre = BuildRideCentre();
            middle.Add(centre);
            _rideCentre = centre;

            _rideRight = Stack("fv-r-right");
            var rightColumn = new VisualElement { pickingMode = PickingMode.Ignore };
            rightColumn.AddToClassList("fv-r-column");
            rightColumn.AddToClassList("fv-r-column--right");
            rightColumn.Add(_rideRight);
            middle.Add(rightColumn);

            // Group rides: the emoji buttons at the foot of the centre, between the columns (a row across the screen
            // took the columns' height: the workout card no longer fitted beside the rider list, 10 Dec 2026).
            _emojiRow = BuildEmojiRow();
            centre.Add(_emojiRow);

            _rideBottom = new VisualElement { pickingMode = PickingMode.Ignore };
            _rideBottom.AddToClassList("fv-r-bottom");
            content.Add(_rideBottom);
            _workoutStrip = BuildWorkoutStrip();
            _rideBottom.Add(_workoutStrip);
            _strip = BuildElevationStrip();
            _rideBottom.Add(_strip);
            _gearPill = BuildGearPill();
            _rideBottom.Add(_gearPill);

            // The cards that move between the columns (built once, placed by UpdatePlacement).
            _workoutCard = BuildWorkoutCard();
            _junctionCard = BuildJunctionCard();
            _climbCard = BuildClimbCard();
            _groupCard = BuildGroupCard();

            _cue = BuildCue();
            _rideRoot.Add(_cue);
            _endConfirm = BuildEndConfirm();
            _rideRoot.Add(_endConfirm);

            _rideLeft.RegisterCallback<GeometryChangedEvent>(_ => FitLeft());
            _rideRight.RegisterCallback<GeometryChangedEvent>(_ => FitRight());
            // The columns keep their size when only a card in them changes (placed, a line more, larger text): the
            // cards report that themselves (the workout card stuck out of the right column, 10 Dec 2026).
            foreach (var card in new[] { _workoutCard, _junctionCard, _climbCard, _groupCard })
            {
                card.RegisterCallback<GeometryChangedEvent>(_ =>
                {
                    if (card.parent == _rideLeft) FitLeft();
                    else if (card.parent == _rideRight) FitRight();
                });
            }
            _uiPanel.Root.Add(_rideRoot);
        }

        private void ResetRideKeys()
        {
            foreach (var m in _metrics)
            {
                if (m != null) m.Key = int.MinValue;
            }

            _powerKey = _powerSubKey = _gradeKey = int.MinValue;
            _powerColor = -1;
            _wKindKey = _wTargetKey = _wRemainingKey = _wNextKey = _wCadenceKey = _wIntensityKey = int.MinValue;
            _wProgressKey = _wDoneKey = _workoutClockKey = _workoutDrawKey = -1;
            _stripAt = 0;
            _stripDrawKey = long.MinValue;
            _junctionInKey = _climbClockKey = _climbToGoKey = _climbGainKey = _climbProgressKey = _gearKey = -1;
            _climbGapKey = int.MinValue;
            _climbRecordFor = null;
            _groupAt = 0;
        }

        private static VisualElement Layer()
        {
            var layer = new VisualElement { pickingMode = PickingMode.Ignore };
            layer.AddToClassList("fv-r-layer");
            return layer;
        }

        private static VisualElement Stack(string classes)
        {
            var stack = new VisualElement { pickingMode = PickingMode.Ignore };
            stack.AddToClassList("fv-r-stack");
            stack.AddToClassList(classes);
            return stack;
        }

        private static VisualElement RideCard(string extra = null)
        {
            var card = new VisualElement { pickingMode = PickingMode.Ignore };
            card.AddToClassList("fv-r-card");
            if (extra != null) card.AddToClassList(extra);
            return card;
        }

        private static Label RideText(string classes, string text = "")
        {
            var label = new Label(text) { pickingMode = PickingMode.Ignore };
            label.AddToClassList("fv-text");
            foreach (string c in classes.Split(' '))
            {
                if (c.Length > 0) label.AddToClassList(c);
            }

            return label;
        }

        private static VisualElement TintedIcon(Icon icon, Color color, string classes = null)
        {
            var i = Kit.IconImage(icon);
            i.style.unityBackgroundImageTintColor = color;
            if (classes != null) i.AddToClassList(classes);
            return i;
        }

        /// <summary>A round touch button with an icon (no text); <paramref name="classes"/> sizes it.</summary>
        private static VisualElement RideIconButton(Icon icon, System.Action click, string classes)
        {
            var button = Kit.Button(null, null, click, icon: icon);
            foreach (string c in classes.Split(' '))
            {
                if (c.Length > 0) button.AddToClassList(c);
            }

            return button;
        }

        private VisualElement BuildRideTop()
        {
            var top = new VisualElement { pickingMode = PickingMode.Ignore };
            top.AddToClassList("fv-r-top");

            var controls = new VisualElement { pickingMode = PickingMode.Ignore };
            controls.AddToClassList("fv-r-controls");
            var pause = RideIconButton(Icon.Pause, () => _ride.TogglePause(), "fv-r-control");
            _pauseIcon = pause.Q(className: "fv-icon");
            controls.Add(pause);
            controls.Add(RideIconButton(Icon.Stop, () => _confirmEnd = true, "fv-r-control"));
            top.Add(controls);

            // Metrics bar: the ride so far left, power in the middle, live values right (icons, no words: fits every language).
            _metricBar = new VisualElement { pickingMode = PickingMode.Ignore };
            _metricBar.AddToClassList("fv-r-bar");
            var icons = new (Icon Icon, Color Color)[]
            {
                (Icon.Timer, Theme.Text), (Icon.Distance, Theme.Info), (Icon.Ascent, Theme.Success),
                (Icon.Speed, Theme.Text), (Icon.Cadence, Theme.Text), (Icon.Heart, Theme.HeartRed),
            };
            // Three on each side of the power: side by side, or below each other in a narrow window.
            VisualElement side = null;
            for (int i = 0; i < 6; i++)
            {
                if (i == 3) _metricBar.Add(BuildPowerCell());
                if (i % 3 == 0)
                {
                    side = new VisualElement { pickingMode = PickingMode.Ignore };
                    side.AddToClassList("fv-r-metrics");
                    _metricBar.Add(side);
                }

                var cell = new VisualElement { pickingMode = PickingMode.Ignore };
                cell.AddToClassList("fv-r-metric");
                cell.Add(TintedIcon(icons[i].Icon, icons[i].Color));
                var value = RideText("fv-r-metric-value");
                cell.Add(value);
                side.Add(cell);
                _metrics[i] = new RideMetric { Value = value };
            }

            _metrics[0].Value.parent.RegisterCallback<GeometryChangedEvent>(_ => FitMetricFont());
            top.Add(_metricBar);

            // The same width on the right, so the bar stays in the middle of the screen.
            var balance = new VisualElement { pickingMode = PickingMode.Ignore };
            balance.AddToClassList("fv-r-controls");
            balance.AddToClassList("fv-r-balance");
            top.Add(balance);
            return top;
        }

        private VisualElement BuildPowerCell()
        {
            var power = new VisualElement { pickingMode = PickingMode.Ignore };
            power.AddToClassList("fv-r-power");
            power.AddToClassList("fv-overhang"); // taller than the bar on purpose
            power.Add(RideText("fv-r-overline fv-r-center", L.Get("power").ToUpperInvariant()));
            _powerValue = RideText("fv-r-power-value");
            power.Add(_powerValue);
            _powerSub = RideText("fv-r-caption fv-r-center fv-one-line");
            power.Add(_powerSub);
            return power;
        }

        /// <summary>
        /// One font size for all six values: the largest at which the widest value of each field fits its cell
        /// ("8:88:88", "188.8 km", "88.8 km/h"); it depends only on the bar's width, so it does not change while riding.
        /// In a narrow window the icon stands beside the value, and three rows share the bar's height.
        /// </summary>
        private void FitMetricFont()
        {
            var cell = _metrics[0].Value.parent;
            float w = cell.contentRect.width;
            if (w <= 1) return;
            float size = _rideNarrow
                ? Mathf.Clamp(Mathf.Floor((w - NarrowMetricIcon - 6) / 3.9f), 14, 22)
                : Mathf.Clamp(Mathf.Floor((w - 6) / 3.9f), 14, 36);
            foreach (var m in _metrics)
            {
                if (Mathf.Abs(m.Value.resolvedStyle.fontSize - size) > 0.5f) m.Value.style.fontSize = size;
            }
        }

        private VisualElement BuildRideCentre()
        {
            var centre = new VisualElement { pickingMode = PickingMode.Ignore };
            centre.AddToClassList("fv-r-centre");

            var chips = new VisualElement { pickingMode = PickingMode.Ignore };
            chips.AddToClassList("fv-r-chips");
            _gradeChip = new VisualElement { pickingMode = PickingMode.Ignore };
            _gradeChip.AddToClassList("fv-r-chip");
            _gradeIcon = TintedIcon(Icon.GradeUp, Theme.Warning);
            _gradeChip.Add(_gradeIcon);
            _gradeText = RideText("fv-r-chip-text");
            _gradeChip.Add(_gradeText);
            chips.Add(_gradeChip);
            _brakeChip = new VisualElement { pickingMode = PickingMode.Ignore };
            _brakeChip.AddToClassList("fv-r-chip");
            _brakeChip.Add(TintedIcon(Icon.Hand, Theme.Warning));
            _brakeChip.Add(RideText("fv-r-chip-text", L.Get("braking")));
            chips.Add(_brakeChip);
            centre.Add(chips);

            _warning = RideText("fv-r-warning");
            centre.Add(_warning);
            return centre;
        }

        private VisualElement BuildCue()
        {
            var layer = Layer();
            layer.AddToClassList("fv-r-cue-layer");
            var card = new VisualElement { pickingMode = PickingMode.Ignore };
            card.AddToClassList("fv-r-cue");
            _cueText = RideText("fv-r-cue-text");
            card.Add(_cueText);
            layer.Add(card);
            Show(layer, false);
            return layer;
        }

        private VisualElement BuildEndConfirm()
        {
            var dim = new VisualElement();
            dim.AddToClassList("fv-fullscreen");
            dim.AddToClassList("fv-fullscreen--dim");
            var card = new VisualElement();
            card.AddToClassList("fv-dialog");
            card.Add(Kit.Text(L.Get("end_ride_q"), "fv-title"));
            card.Add(Kit.Text(L.Get("end_ride_hint"), "fv-body fv-muted fv-gap-top-small"));
            var actions = Kit.Actions(
                Kit.Button(L.Get("continue_riding"), () => _confirmEnd = false),
                Kit.Button(L.Get("end_ride"), () =>
                {
                    _confirmEnd = false;
                    _ride.EndRide();
                }, ButtonKind.Primary, Icon.Stop));
            actions.AddToClassList("fv-dialog-actions");
            card.Add(actions);
            dim.Add(card);
            Show(dim, false);
            return dim;
        }

        private VisualElement BuildWorkoutCard()
        {
            var card = RideCard("fv-r-workout");

            _workoutActive = new VisualElement { pickingMode = PickingMode.Ignore };
            var head = new VisualElement { pickingMode = PickingMode.Ignore };
            head.AddToClassList("fv-r-workout-head");
            var texts = new VisualElement { pickingMode = PickingMode.Ignore };
            texts.AddToClassList("fv-grow");
            _wKind = RideText("fv-r-overline fv-one-line");
            texts.Add(_wKind);
            var target = new VisualElement { pickingMode = PickingMode.Ignore };
            target.AddToClassList("fv-row");
            _wZone = new VisualElement { pickingMode = PickingMode.Ignore };
            _wZone.AddToClassList("fv-r-zone");
            target.Add(_wZone);
            _wTarget = RideText("fv-r-target fv-one-line");
            target.Add(_wTarget);
            texts.Add(target);
            head.Add(texts);
            // Skip: top right, well away from the intensity buttons at the bottom.
            head.Add(RideIconButton(Icon.Skip, () => _ride.SkipBlock(), "fv-r-skip"));
            _workoutActive.Add(head);

            _wRemaining = RideText("fv-r-remaining");
            _workoutActive.Add(_wRemaining);
            var track = new VisualElement { pickingMode = PickingMode.Ignore };
            track.AddToClassList("fv-progress");
            track.AddToClassList("fv-r-progress");
            _wProgress = new VisualElement { pickingMode = PickingMode.Ignore };
            _wProgress.AddToClassList("fv-progress-fill");
            _wProgress.style.backgroundColor = Theme.Accent;
            track.Add(_wProgress);
            _workoutActive.Add(track);

            // What comes next: optional lines, left out first when the screen is low (compact).
            _wCadence = RideText("fv-r-info fv-one-line fv-r-optional");
            _workoutActive.Add(_wCadence);
            _wNext = RideText("fv-r-info fv-one-line fv-r-optional");
            _workoutActive.Add(_wNext);

            // Intensity: big targets for a finger while riding.
            var intensity = new VisualElement { pickingMode = PickingMode.Ignore };
            intensity.AddToClassList("fv-r-intensity");
            intensity.Add(RideIconButton(Icon.ChevronLeft, () => _ride.AdjustBlockIntensity(-0.02), "fv-r-big"));
            _wIntensity = RideText("fv-r-intensity-value");
            intensity.Add(_wIntensity);
            intensity.Add(RideIconButton(Icon.ChevronRight, () => _ride.AdjustBlockIntensity(0.02), "fv-r-big"));
            _workoutActive.Add(intensity);
            card.Add(_workoutActive);

            // Done: the ride goes on as a free ride (the trainer simulates the road).
            _workoutDone = new VisualElement { pickingMode = PickingMode.Ignore };
            var done = RideText("fv-r-overline", L.Get("finished").ToUpperInvariant());
            done.style.color = Theme.Success;
            _workoutDone.Add(done);
            _workoutDone.Add(RideText("fv-r-target", L.Get("free_ride_on")));
            _wDoneInfo = RideText("fv-r-caption");
            _workoutDone.Add(_wDoneInfo);
            card.Add(_workoutDone);
            return card;
        }

        private VisualElement BuildWorkoutStrip()
        {
            var card = RideCard("fv-r-strip");
            card.AddToClassList("fv-r-strip--workout");
            _workoutClock = RideText("fv-r-caption fv-one-line");
            card.Add(_workoutClock);
            _workoutCanvas = Kit.Canvas((p, r) =>
            {
                var engine = _ride?.Engine;
                if (engine != null) DrawWorkoutProfile(p, new Rect(r.x - 6, r.y - 6, r.width + 12, r.height + 12), engine.Workout, engine.ElapsedS);
            }, "fv-r-graph");
            card.Add(_workoutCanvas);
            return card;
        }

        private VisualElement BuildElevationStrip()
        {
            var card = RideCard("fv-r-strip");
            var head = new VisualElement { pickingMode = PickingMode.Ignore };
            head.AddToClassList("fv-r-strip-head");
            _stripTitle = RideText("fv-r-caption fv-one-line fv-grow");
            head.Add(_stripTitle);
            _stripCorner = RideText("fv-r-caption fv-r-strip-corner");
            head.Add(_stripCorner);
            card.Add(head);
            _stripCanvas = Kit.Canvas(DrawStripProfile, "fv-r-graph");
            card.Add(_stripCanvas);
            return card;
        }

        private VisualElement BuildGearPill()
        {
            var pill = RideCard("fv-r-gears");
            _gearMinus = RideIconButton(Icon.Minus, () => _ride.Shift(-1), "fv-r-gear-btn");
            pill.Add(_gearMinus);
            var mid = new VisualElement { pickingMode = PickingMode.Ignore };
            mid.AddToClassList("fv-r-gear-mid");
            mid.Add(RideText("fv-r-overline fv-r-center", L.Get("gear").ToUpperInvariant()));
            _gearValue = RideText("fv-r-gear-value");
            mid.Add(_gearValue);
            pill.Add(mid);
            _gearPlus = RideIconButton(Icon.Plus, () => _ride.Shift(+1), "fv-r-gear-btn");
            pill.Add(_gearPlus);
            return pill;
        }

        private VisualElement BuildJunctionCard()
        {
            var card = RideCard("fv-r-junction");
            card.Add(RideText("fv-r-overline", L.Get("junction").ToUpperInvariant()));
            _junctionIn = RideText("fv-r-h3");
            card.Add(_junctionIn);
            _junctionOptions = new VisualElement { pickingMode = PickingMode.Ignore };
            card.Add(_junctionOptions);
            return card;
        }

        private VisualElement BuildClimbCard()
        {
            var card = RideCard("fv-r-climb");
            var overline = RideText("fv-r-overline", L.Get("climb").ToUpperInvariant());
            overline.style.color = Theme.Accent;
            card.Add(overline);
            _climbName = RideText("fv-r-h3 fv-one-line");
            card.Add(_climbName);
            var clockRow = new VisualElement { pickingMode = PickingMode.Ignore };
            clockRow.AddToClassList("fv-r-climb-clock");
            _climbClock = RideText("fv-r-display");
            clockRow.Add(_climbClock);
            _climbGap = RideText("fv-r-h3 fv-r-right-text");
            clockRow.Add(_climbGap);
            card.Add(clockRow);
            var track = new VisualElement { pickingMode = PickingMode.Ignore };
            track.AddToClassList("fv-progress");
            track.AddToClassList("fv-r-progress");
            _climbProgress = new VisualElement { pickingMode = PickingMode.Ignore };
            _climbProgress.AddToClassList("fv-progress-fill");
            _climbProgress.style.backgroundColor = Theme.Accent;
            track.Add(_climbProgress);
            card.Add(track);
            _climbToGo = RideText("fv-r-caption fv-r-optional");
            card.Add(_climbToGo);
            var gainRow = new VisualElement { pickingMode = PickingMode.Ignore };
            gainRow.AddToClassList("fv-r-climb-gain");
            gainRow.Add(TintedIcon(Icon.Ascent, Theme.Success));
            _climbGain = RideText("fv-r-info fv-grow");
            gainRow.Add(_climbGain);
            _climbBestText = RideText("fv-r-caption fv-r-right-text");
            gainRow.Add(_climbBestText);
            card.Add(gainRow);
            return card;
        }

        private VisualElement BuildGroupCard()
        {
            var group = new VisualElement { pickingMode = PickingMode.Ignore };
            group.AddToClassList("fv-r-group");
            var card = RideCard("fv-r-group-card");
            _groupTitle = RideText("fv-r-overline fv-one-line");
            card.Add(_groupTitle);
            _groupRows = new VisualElement { pickingMode = PickingMode.Ignore };
            card.Add(_groupRows);
            group.Add(card);
            _groupStatus = new VisualElement { pickingMode = PickingMode.Ignore };
            _groupStatus.AddToClassList("fv-r-group-status");
            _groupStatusText = RideText("fv-r-caption fv-r-center");
            _groupStatusText.style.color = Theme.Background;
            _groupStatus.Add(_groupStatusText);
            group.Add(_groupStatus);
            return group;
        }

        private VisualElement BuildEmojiRow()
        {
            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.AddToClassList("fv-r-emojis");
            foreach (var (emoji, icon, color) in Emojis)
            {
                var e = emoji;
                var b = new VisualElement();
                b.AddToClassList("fv-r-emoji");
                b.Add(TintedIcon(icon, color));
                b.AddManipulator(new Clickable(() => _group?.SendEmoji(e)));
                row.Add(b);
            }

            // Own emojis rise from the buttons, so the rider sees they were sent.
            _emojiBubbles = Layer();
            row.Add(_emojiBubbles);
            Show(row, false);
            return row;
        }

        private static VisualElement EmojiBubble(out VisualElement icon)
        {
            var bubble = new VisualElement { pickingMode = PickingMode.Ignore, usageHints = UsageHints.DynamicTransform };
            bubble.AddToClassList("fv-r-bubble");
            icon = new VisualElement { pickingMode = PickingMode.Ignore };
            icon.AddToClassList("fv-icon");
            bubble.Add(icon);
            return bubble;
        }

        private static int EmojiIndex(Emoji emoji)
        {
            for (int i = 0; i < Emojis.Length; i++)
            {
                if (Emojis[i].Emoji == emoji) return i;
            }

            return 0;
        }

        /// <summary>The emoji's icon and colour (set only when it changes).</summary>
        private static void SetEmoji(VisualElement icon, Emoji emoji)
        {
            if (icon.userData is Emoji shown && shown == emoji) return;
            icon.userData = emoji;
            foreach (var (e, i, c) in Emojis)
            {
                if (e != emoji) continue;
                icon.style.backgroundImage = new StyleBackground(Ui.IconTexture(i));
                icon.style.unityBackgroundImageTintColor = c;
                return;
            }
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>
        /// Shown or hidden by a class, not an inline style: an inline display would beat the stylesheet's compact rule
        /// (.fv-r-optional lines stayed in compact mode, 10 Dec 2026).
        /// </summary>
        private static void Show(VisualElement e, bool on)
        {
            if (e.ClassListContains("fv-r-off") == on) e.EnableInClassList("fv-r-off", !on);
        }

        private static void SetColor(VisualElement e, Color c)
        {
            if (e.style.color.keyword != StyleKeyword.Undefined || e.style.color.value != c) e.style.color = c;
        }

        private static void SetBackground(VisualElement e, Color c)
        {
            if (e.style.backgroundColor.keyword != StyleKeyword.Undefined || e.style.backgroundColor.value != c) e.style.backgroundColor = c;
        }

        /// <summary>Width of a progress fill in steps of 0.5 %, so the layout changes only now and then.</summary>
        private static int SetProgress(VisualElement fill, float fraction, int lastKey)
        {
            int key = Mathf.RoundToInt(Mathf.Clamp01(fraction) * 200);
            if (key != lastKey) fill.style.width = Length.Percent(key / 2f);
            return key;
        }

        private static string WithUnit(string value, string unit) => $"{value}<size=40%><color=#B3BECA> {unit}</color></size>";

        // ------------------------------------------------------------------ updating

        private void UpdateRide()
        {
            var live = _ble.Hub.Live;
            var state = _ride.WorkoutState;
            bool workout = _ride.Engine != null && state != null;
            bool group = _ride.IsGroupRide && _group != null;

            if (_pauseShown != _ride.IsPaused)
            {
                _pauseShown = _ride.IsPaused;
                _pauseIcon.style.backgroundImage = new StyleBackground(Ui.IconTexture(_ride.IsPaused ? Icon.Play : Icon.Pause));
            }

            UpdateMetrics(live, state, workout);
            UpdateChipsAndWarning();
            UpdatePlacement(workout, group);

            if (workout) UpdateWorkout();
            Show(_workoutStrip, workout);
            if (!workout) UpdateStrip();
            else Show(_strip, false);

            if (_junctionCard.parent != null) UpdateJunction();
            if (_climbCard.parent != null) UpdateClimb();
            Show(_gearPill, _ride.GearsActive);
            if (_ride.GearsActive) UpdateGears();
            _gearPill.EnableInClassList("fv-r-gears--workout", workout);

            Show(_emojiRow, group);
            if (group) UpdateGroup();
            else HideTags();

            UpdateCue();
            Show(_endConfirm, _confirmEnd);
        }

        private void UpdateMetrics(FreeVelo.Devices.Session.LiveData live, WorkoutState state, bool workout)
        {
            int t = (int)System.Math.Floor(_ride.ElapsedS);
            if (_metrics[0].Key != t)
            {
                _metrics[0].Key = t;
                _metrics[0].Value.text = Ui.Clock(t);
            }

            // The key is the value as shown (rounded like the text), so the text is written exactly when it changes.
            double km = _ride.RideDistanceM / 1000;
            int hundredths = (int)System.Math.Round(km * 100);
            int kmKey = hundredths < 1000 ? hundredths : 100000 + (int)System.Math.Round(km * 10);
            if (_metrics[1].Key != kmKey)
            {
                _metrics[1].Key = kmKey;
                _metrics[1].Value.text = WithUnit(kmKey < 100000 ? $"{kmKey / 100.0:0.00}" : $"{(kmKey - 100000) / 10.0:0.0}", "km");
            }

            int ascent = (int)System.Math.Round(_ride.AscentM);
            if (_metrics[2].Key != ascent)
            {
                _metrics[2].Key = ascent;
                _metrics[2].Value.text = WithUnit(ascent.ToString(), "m");
            }

            int speed = (int)System.Math.Round(_ride.SpeedMps * 36);
            if (_metrics[3].Key != speed)
            {
                _metrics[3].Key = speed;
                _metrics[3].Value.text = WithUnit($"{speed / 10.0:0.0}", "km/h");
            }

            int cadence = live.CadenceRpm.HasValue ? (int)System.Math.Round(live.CadenceRpm.Value) : -1;
            if (_metrics[4].Key != cadence)
            {
                _metrics[4].Key = cadence;
                _metrics[4].Value.text = WithUnit(cadence >= 0 ? cadence.ToString() : "–", "rpm");
            }

            int hr = live.HeartRateBpm.HasValue ? (int)live.HeartRateBpm.Value : -1;
            if (_metrics[5].Key != hr)
            {
                _metrics[5].Key = hr;
                _metrics[5].Value.text = WithUnit(hr >= 0 ? hr.ToString() : "–", "bpm");
            }

            // Power, coloured by how well the target is held. While the trainer is silent nobody knows it.
            bool silent = _ride.IsTrainerSilent;
            int power = silent ? -1 : (int)System.Math.Round(_ride.PowerShown);
            if (_powerKey != power)
            {
                _powerKey = power;
                _powerValue.text = $"{(silent ? "–" : power.ToString())}<size=40%><color=#B3BECA> W</color></size>";
            }

            int colorIndex = 0;
            if (workout && !silent && state.TargetW.HasValue && state.TargetW.Value > 0)
            {
                double ratio = _ride.PowerShown / state.TargetW.Value;
                colorIndex = ratio < 0.94 ? 1 : ratio > 1.06 ? 2 : 3;
            }

            if (_powerColor != colorIndex)
            {
                _powerColor = colorIndex;
                _powerValue.style.color = colorIndex == 1 ? Theme.Warning : colorIndex == 2 ? Theme.Danger : colorIndex == 3 ? Theme.Success : Theme.Text;
            }

            int subKey = workout && state.TargetW.HasValue ? 1000000 + state.TargetW.Value : silent ? -1 : (int)System.Math.Round(_ride.PowerShown / Mathf.Max(1f, AppSettings.RiderWeightKg) * 10);
            if (_powerSubKey != subKey)
            {
                _powerSubKey = subKey;
                _powerSub.text = subKey >= 1000000 ? $"{L.Get("target")} {state.TargetW} W" : silent ? "– W/kg" : $"{subKey / 10.0:0.0} W/kg";
            }
        }

        private void UpdateChipsAndWarning()
        {
            // The gradient only on climbs from 3 % (not on flat roads or descents).
            double grade = _ride.Position.GradePercent;
            bool showGrade = grade >= 3;
            Show(_gradeChip, showGrade);
            if (showGrade)
            {
                int key = (int)System.Math.Round(grade * 10);
                if (key != _gradeKey)
                {
                    _gradeKey = key;
                    _gradeText.text = $"{key / 10.0:+0.0;-0.0;0.0} %";
                    _gradeIcon.style.unityBackgroundImageTintColor = grade > 4 ? Theme.Danger : grade > 1.5 ? Theme.Warning : Theme.Muted;
                }
            }

            Show(_brakeChip, _ride.IsBraking);

            string warning = _ble.Hub.TrainerAddress == null ? L.Get("no_trainer")
                : _ride.IsTrainerSilent ? L.Get(_ride.IsAutoPaused ? "paused_silent" : "trainer_silent")
                : _ride.IsAutoPaused ? L.Get("paused_pedal")
                : _ble.Hub.LowCadenceProtectionActive ? L.Get("low_cadence")
                : _ble.Hub.ErgSpeedTooHigh ? (_ble.Hub.ErgMaxSpeedKmh is double max && max >= 5
                    ? string.Format(L.Get("erg_too_fast_kmh"), max)
                    : L.Get("erg_too_fast"))
                : _ride.IsPaused ? L.Get("paused")
                : _ride.GearsLimited && _ride.GearsActive && _ride.Gears.IsHardest ? L.Get("gear_limit")
                : _ride.GearsLimited && _ride.AllOutSoon ? L.Get("gear_limit_soon")
                : null;
            Show(_warning, warning != null);
            if (warning != null) Kit.SetText(_warning, warning);
        }

        private void UpdateCue()
        {
            bool on = !string.IsNullOrEmpty(_ride.CueText) && _ride.ClockS < _ride.CueUntil;
            Show(_cue, on);
            if (!on) return;
            if (_cueText.text != _ride.CueText)
            {
                _cueText.text = _ride.CueText;
                // Longer cues get a smaller font (they wrap within the gap between the side cards).
                int length = _ride.CueText.Length;
                _cueText.EnableInClassList("fv-r-cue-text--long", length > 40 && length <= 80);
                _cueText.EnableInClassList("fv-r-cue-text--longer", length > 80);
            }

            float a = Mathf.Clamp01((_ride.CueUntil - _ride.ClockS) / 1.5f);
            if (Mathf.Abs(_cue.resolvedStyle.opacity - a) > 0.02f) _cue.style.opacity = a;
        }

        // ------------------------------------------------------------------ placement of the side cards

        /// <summary>
        /// Which card goes where: the workout card on the right; the junction card (solo rides) on the right, or at the
        /// top of the left column in workouts; the climb timer on the right in group rides without a workout (the rider
        /// list is on the left), otherwise in the left column; the rider list below them.
        /// </summary>
        private void UpdatePlacement(bool workout, bool group)
        {
            var junction = group ? null : _ride.NextJunction();
            double ahead = junction != null ? junction.DistanceM - _ride.DistanceM : -1;
            bool showJunction = junction != null && junction.Options.Count >= 2 && ahead >= 0 && ahead <= 400;
            bool showClimb = _ride.ActiveClimb != null;
            bool climbRight = group && !workout;

            int placement = (workout ? 1 : 0) | (showJunction ? 2 : 0) | (showClimb ? 4 : 0) | (group ? 8 : 0);
            if (placement == _placement) return;
            _placement = placement;
            _compactBelow = -1;
            _rideRoot.RemoveFromClassList("fv-ride-screen--compact");

            _workoutCard.RemoveFromHierarchy();
            _junctionCard.RemoveFromHierarchy();
            _climbCard.RemoveFromHierarchy();
            _groupCard.RemoveFromHierarchy();
            foreach (var card in new[] { _workoutCard, _junctionCard, _climbCard, _groupCard }) card.style.visibility = StyleKeyword.Null;

            if (workout) _rideRight.Add(_workoutCard);
            if (showJunction) (workout ? _rideLeft : _rideRight).Add(_junctionCard);
            if (showClimb) (climbRight ? _rideRight : _rideLeft).Add(_climbCard);
            if (group) _rideLeft.Add(_groupCard);
            _junctionBuilt = -1;
        }

        /// <summary>
        /// The left column is a stack: a card that does not fit any more below the others is hidden for now (never cut in
        /// half or laid over another). The rider list takes the room that is left (see <see cref="UpdateGroup"/>).
        /// </summary>
        private void FitLeft()
        {
            float height = _rideLeft.contentRect.height;
            foreach (var child in _rideLeft.Children())
            {
                bool fits = child.layout.yMax <= height + 0.5f || child == _groupCard;
                var v = fits ? Visibility.Visible : Visibility.Hidden;
                if (child.resolvedStyle.visibility != v) child.style.visibility = v;
            }
        }

        /// <summary>
        /// The right column: when its card does not fit (low screen, large text) the ride screen goes compact (optional
        /// lines left out, smaller big numbers), and back once there is room again.
        /// </summary>
        private void FitRight()
        {
            float height = _rideRight.contentRect.height;
            float need = 0;
            foreach (var child in _rideRight.Children()) need = Mathf.Max(need, child.layout.yMax);
            bool compact = _rideRoot.ClassListContains("fv-ride-screen--compact");
            if (!compact && need > height + 0.5f)
            {
                _compactBelow = height + 1;
                _rideRoot.AddToClassList("fv-ride-screen--compact");
            }
            else if (compact && height > _compactBelow + 40)
            {
                _rideRoot.RemoveFromClassList("fv-ride-screen--compact");
            }
        }

        // ------------------------------------------------------------------ workout

        private void UpdateWorkout()
        {
            var engine = _ride.Engine;
            var state = _ride.WorkoutState;
            int ftp = engine.FtpW;
            bool complete = _ride.WorkoutComplete;
            bool active = state.Segment != null && !complete;
            Show(_workoutActive, active);
            Show(_workoutDone, complete);

            if (complete)
            {
                int key = (int)_ride.ElapsedS;
                if (key != _wDoneKey)
                {
                    _wDoneKey = key;
                    _wDoneInfo.text = $"Workout {Ui.Clock(engine.TotalDurationS)} · {L.Get("time")} {Ui.Clock(_ride.ElapsedS)}";
                }
            }
            else if (active)
            {
                var seg = state.Segment;
                int kindKey = seg.Index;
                if (kindKey != _wKindKey)
                {
                    _wKindKey = kindKey;
                    _wKind.text = (seg.Repeat.HasValue ? $"{L.Get("interval")} {seg.Repeat}" : L.Get("block")).ToUpperInvariant();
                }

                // RPO 1–12 test, in an all-out effort: the average so far and the FTP it would give, in place of "free ride".
                var live = state.TargetW.HasValue ? null : _ride.FtpTestLive;
                int targetKey = state.TargetW ?? (live.HasValue ? -(2 + (live.Value.AvgW * 4096) + (live.Value.FtpW ?? 0)) : -1);
                if (targetKey != _wTargetKey)
                {
                    _wTargetKey = targetKey;
                    Show(_wZone, state.TargetW.HasValue);
                    if (state.TargetW.HasValue)
                    {
                        _wZone.style.backgroundColor = ZoneColor(state.TargetW.Value, ftp);
                        _wTarget.text = $"{state.TargetW} W <size=50%><color=#B3BECA>{state.TargetW.Value * 100.0 / ftp:0} %</color></size>";
                    }
                    else if (live.HasValue)
                    {
                        string avg = string.Format(L.Get("effort_avg"), live.Value.AvgW);
                        _wTarget.text = live.Value.FtpW.HasValue ? $"{avg} <size=50%><color=#B3BECA>FTP ≈ {live.Value.FtpW} W</color></size>" : avg;
                    }
                    else
                    {
                        _wTarget.text = L.Get("free");
                    }
                }

                int remaining = Mathf.Max(0, Mathf.FloorToInt((float)state.SegmentRemainingS));
                if (remaining != _wRemainingKey)
                {
                    _wRemainingKey = remaining;
                    _wRemaining.text = Ui.Clock(remaining);
                }

                float progress = seg.DurationS > 0 ? (float)(1 - (state.SegmentRemainingS / seg.DurationS)) : 0;
                _wProgressKey = SetProgress(_wProgress, progress, _wProgressKey);

                int cadenceKey = state.Cadence.HasValue ? seg.Index : -1;
                if (cadenceKey != _wCadenceKey)
                {
                    _wCadenceKey = cadenceKey;
                    Show(_wCadence, state.Cadence.HasValue);
                    if (state.Cadence.HasValue) _wCadence.text = $"{L.Get("cadence")}: {state.Cadence}";
                }

                var next = state.NextSegment;
                double? nextW = next?.BaseTargetW(0, ftp);
                int nextKey = next == null ? -1 : (next.Index * 100003) + (nextW.HasValue ? (int)System.Math.Round(nextW.Value * engine.GlobalIntensity) : -2);
                if (nextKey != _wNextKey)
                {
                    _wNextKey = nextKey;
                    Show(_wNext, next != null);
                    if (next != null)
                    {
                        string nextText = nextW.HasValue ? $"{nextW.Value * engine.GlobalIntensity:0} W" : L.Get("free");
                        _wNext.text = $"{L.Get("next")}: {Ui.Clock(next.DurationS)} @ {nextText}";
                    }
                }

                int intensity = (int)System.Math.Round(state.SegmentIntensity * 100);
                if (intensity != _wIntensityKey)
                {
                    _wIntensityKey = intensity;
                    _wIntensity.text = $"{intensity} %";
                }
            }

            // Workout profile at the bottom: drawn again when the position marker moves by a pixel (or the FTP changes).
            int clock = (int)engine.ElapsedS;
            if (clock != _workoutClockKey)
            {
                _workoutClockKey = clock;
                _workoutClock.text = $"{Ui.Clock(engine.ElapsedS)} / {Ui.Clock(engine.TotalDurationS)}";
            }

            float width = _workoutCanvas.contentRect.width;
            int drawKey = (Mathf.FloorToInt(width * (float)(engine.ElapsedS / Mathf.Max(1, engine.TotalDurationS))) * 31) ^ ftp ^ (int)(state.SegmentIntensity * 100);
            if (drawKey != _workoutDrawKey)
            {
                _workoutDrawKey = drawKey;
                _workoutCanvas.MarkDirtyRepaint();
            }
        }

        // ------------------------------------------------------------------ elevation strip

        /// <summary>
        /// Free rides: the next 500 m coloured by gradient on climbs; rounds: the whole round when not climbing. Which of
        /// them, and the numbers in the title row, are worked out five times a second; the drawing follows the rider.
        /// </summary>
        private void UpdateStrip()
        {
            var route = _ride.Route;
            if (route == null)
            {
                Show(_strip, false);
                return;
            }

            double d = _ride.DistanceM;
            if (Time.unscaledTime >= _stripAt)
            {
                _stripAt = Time.unscaledTime + 0.2f;
                // Free ride: the way ahead including the default turns beyond the next junction.
                var ahead = !route.IsLoop && _ride.Path != null && _ride.Route == _ride.Path.Route ? _ride.Path.Preview(d + ClimbAheadM + 100) : route;
                double to = route.IsLoop ? d + ClimbAheadM : System.Math.Min(d + ClimbAheadM, ahead.LengthM);
                var (up, _) = Climbing(ahead, d, to);
                double avg = to > d ? (ahead.Sample(to).Y - ahead.Sample(d).Y) / (to - d) * 100 : 0;
                _stripClimbing = _ride.ActiveClimb != null || avg >= 3;
                _stripShown = _stripClimbing || route.IsLoop;
                _stripRoute = _stripClimbing ? ahead : route;
                if (_stripShown)
                {
                    if (_stripClimbing)
                    {
                        Kit.SetText(_stripTitle, _ride.ActiveClimb != null ? $"{_ride.ActiveClimb.Name} · {L.Get("next_500m")}" : L.Get("next_500m"));
                        Kit.SetText(_stripCorner, $"<color=#4ADE80>↑</color> <b>{up:0} m</b>   Ø <b>{System.Math.Max(0, avg):0.0} %</b>");
                    }
                    else
                    {
                        Kit.SetText(_stripTitle, $"{RouteLabel(route)} · {route.LengthM / 1000:0.0} km");
                        // Climbing still to come in this round, of the whole round.
                        double pos = d % route.LengthM;
                        var climbed = ClimbedAlong(route);
                        double total = climbed[climbed.Length - 1];
                        double done = climbed[Mathf.Clamp((int)(pos / 10), 0, climbed.Length - 1)];
                        Kit.SetText(_stripCorner, string.Format(L.Get("ascent_left"), $"<color=#4ADE80>↑</color> <b>{total - done:0} m</b>", $"{total:0} m"));
                    }
                }
            }

            Show(_strip, _stripShown);
            if (!_stripShown) return;

            // Drawn again when the picture moves by a pixel: the climb view scrolls under the rider, the round's marker
            // moves along it.
            float width = Mathf.Max(1, _stripCanvas.contentRect.width);
            long key = _stripClimbing
                ? (long)System.Math.Floor(d / ((ClimbAheadM + ClimbBehindM) / width)) * 4 + 1
                : (long)System.Math.Floor((d % route.LengthM) / route.LengthM * width) * 4 + 2;
            if (_stripRoute != null) key ^= (long)_stripRoute.GetHashCode() << 32;
            if (key != _stripDrawKey)
            {
                _stripDrawKey = key;
                _stripCanvas.MarkDirtyRepaint();
            }
        }

        private void DrawStripProfile(Painter2D p, Rect r)
        {
            if (_ride == null || _ride.State != RideState.Riding || _stripRoute == null) return;
            if (_stripClimbing) DrawClimbProfile(p, r, _stripRoute, _ride.DistanceM);
            else DrawRoundProfile(p, r, _stripRoute, _ride.DistanceM % _stripRoute.LengthM);
        }

        // ------------------------------------------------------------------ junction

        private void UpdateJunction()
        {
            var junction = _ride.NextJunction();
            if (junction == null) return;
            int ahead = Mathf.Max(0, (int)System.Math.Round(junction.DistanceM - _ride.DistanceM));
            if (ahead != _junctionInKey)
            {
                _junctionInKey = ahead;
                _junctionIn.text = $"{L.Get("in")} {ahead} m";
            }

            int built = (junction.Node * 131) + junction.Options.Count + ((int)junction.DistanceM * 7);
            if (built != _junctionBuilt)
            {
                _junctionBuilt = built;
                _junctionOptions.Clear();
                _junctionRows.Clear();
                var map = _ride.Map;
                for (int i = 0; i < junction.Options.Count; i++)
                {
                    var o = junction.Options[i];
                    int index = i;
                    var row = new VisualElement();
                    row.AddToClassList("fv-r-option");
                    var icon = o.TurnDegrees < -25 ? Icon.TurnLeft : o.TurnDegrees > 25 ? Icon.TurnRight : Icon.Straight;
                    row.Add(Kit.IconImage(icon));
                    var texts = new VisualElement { pickingMode = PickingMode.Ignore };
                    texts.AddToClassList("fv-grow");
                    // Where the road leads: the next village, or the climb's name.
                    var edge = map?.Edges[o.Edge.Edge];
                    string name = edge == null ? L.Get("side_road")
                        : edge.Kind == FreeVelo.Core.World.Gen.RoadKind.Climb ? map.Mountain?.Find(edge.ClimbId)?.Data.Name ?? edge.ClimbId
                        : map.Nodes[o.Edge.Forward ? edge.To : edge.From].Name;
                    texts.Add(RideText("fv-r-option-name fv-one-line", name));
                    texts.Add(RideText("fv-r-option-hint fv-one-line", $"{o.LengthM / 1000:0.0} km {L.Get("to_next_junction")}"));
                    row.Add(texts);
                    row.AddManipulator(new Clickable(() => _ride.ChooseTurn(index)));
                    _junctionOptions.Add(row);
                    _junctionRows.Add(row);
                }
            }

            for (int i = 0; i < _junctionRows.Count; i++)
            {
                bool chosen = i == junction.Chosen;
                if (_junctionRows[i].ClassListContains("fv-r-option--chosen") != chosen) _junctionRows[i].EnableInClassList("fv-r-option--chosen", chosen);
            }
        }

        // ------------------------------------------------------------------ climb timer

        private void UpdateClimb()
        {
            var c = _ride.ActiveClimb;
            if (c == null) return;
            if (_climbRecordFor != c.Id)
            {
                // The best time is looked up once per climb (it scans the history).
                _climbRecordFor = c.Id;
                _climbRecord = ClimbRecords().TryGetValue(c.Id, out var rec) ? rec : ((double, int)?)null;
                _climbName.text = c.Name;
                _climbBestText.text = _climbRecord.HasValue ? $"{L.Get("best_time")} {Ui.Clock(_climbRecord.Value.BestS)}" : string.Empty;
                _climbClockKey = _climbGapKey = _climbToGoKey = _climbGainKey = _climbProgressKey = -1;
            }

            double elapsed = _ride.ElapsedS - _ride.ActiveClimbStartS;
            int clock = (int)elapsed;
            if (clock != _climbClockKey)
            {
                _climbClockKey = clock;
                _climbClock.text = Ui.Clock(elapsed);
            }

            float frac = c.LengthM > 0 ? Mathf.Clamp01((float)(_ride.ActiveClimbProgressM / c.LengthM)) : 0;
            _climbProgressKey = SetProgress(_climbProgress, frac, _climbProgressKey);

            int toGo = (int)(System.Math.Max(0, c.LengthM - _ride.ActiveClimbProgressM) / 100);
            if (toGo != _climbToGoKey)
            {
                _climbToGoKey = toGo;
                _climbToGo.text = $"{toGo / 10.0:0.0} km {L.Get("to_summit")}";
            }

            // Elevation gained on the climb so far, of its total gain.
            int gained = (int)System.Math.Round(System.Math.Min(System.Math.Max(0, _ride.Position.Y - _ride.Route.Sample(c.StartM).Y), c.GainM));
            if (gained != _climbGainKey)
            {
                _climbGainKey = gained;
                _climbGain.text = $"<b>{gained} m</b> <color=#B3BECA>/ {c.GainM:0} m</color>";
            }

            // Gap to the best time, assuming the best ascent went at an even pace over the distance.
            bool hasBest = _climbRecord.HasValue && frac > 0.02f;
            Show(_climbGap, hasBest);
            Show(_climbBestText, _climbRecord.HasValue);
            if (hasBest)
            {
                double gap = elapsed - (_climbRecord.Value.BestS * frac);
                int key = (int)System.Math.Round(gap);
                if (key != _climbGapKey)
                {
                    _climbGapKey = key;
                    _climbGap.text = (gap > 0 ? "+" : "−") + Ui.Clock(System.Math.Abs(gap));
                    SetColor(_climbGap, gap > 0 ? Theme.Danger : Theme.Success);
                }
            }
        }

        // ------------------------------------------------------------------ gears

        private void UpdateGears()
        {
            var gears = _ride.Gears;
            int key = (gears.Gear * 1000) + gears.Count;
            if (key == _gearKey) return;
            _gearKey = key;
            _gearValue.text = (gears.Gear + 1).ToString();
            _gearMinus.SetEnabled(gears.Gear > 0);
            _gearPlus.SetEnabled(gears.Gear < gears.Count - 1);
        }

        // ------------------------------------------------------------------ group ride

        private void UpdateGroup()
        {
            double now = GroupRideService.NowS;
            bool hasMe = _group.State.TryGetMine(now, out var me);
            var recent = _group.State.EmojisSince(now - 3.5);
            UpdateNameTags(now, recent);
            UpdateOwnEmojis(now, recent, hasMe);

            // The list and the status change with the server's snapshots (4 a second).
            if (Time.unscaledTime < _groupAt) return;
            _groupAt = Time.unscaledTime + 0.25f;

            Kit.SetText(_groupTitle, (_group.Lobby?.name ?? L.Get("group")).ToUpperInvariant());
            string status = !_group.IsConnected ? L.Get("connecting")
                : hasMe && (me.Flags & RiderFlags.Towed) != 0 && _group.Mode == LobbyMode.KeepTogether ? L.Get("towed")
                : null;
            Show(_groupStatus, status != null);
            if (status != null)
            {
                Kit.SetText(_groupStatusText, status);
                SetBackground(_groupStatus, _group.IsConnected ? Theme.Info : Theme.Warning);
            }

            // As many riders as fit below the cards above the list (at most 8): those around me.
            var riders = _group.State.Riders(now);
            float rowH = _groupRowPool.Count > 0 && _groupRowPool[0].Row.layout.height > 1 ? _groupRowPool[0].Row.layout.height + 2 : 30;
            float room = _rideLeft.contentRect.height - _groupCard.layout.y - 44 - (status != null ? _groupStatus.layout.height + 8 : 0);
            int rows = Mathf.Clamp(Mathf.FloorToInt(room / rowH), 1, Mathf.Min(8, Mathf.Max(1, riders.Count)));
            var ordered = riders.OrderByDescending(r => r.DistanceM).ToList();
            int mine = Mathf.Max(0, ordered.FindIndex(r => r.IsMe));
            int first = Mathf.Clamp(mine - (rows / 2), 0, Mathf.Max(0, ordered.Count - rows));
            while (_groupRowPool.Count < rows) _groupRowPool.Add(NewGroupRow());
            for (int i = 0; i < _groupRowPool.Count; i++)
            {
                var row = _groupRowPool[i];
                int index = first + i;
                bool used = i < rows && index < ordered.Count;
                Show(row.Row, used);
                if (!used) continue;
                var r = ordered[index];
                row.Row.EnableInClassList("fv-r-rider--me", r.IsMe);
                SetBackground(row.Dot, GroupAvatars.JerseyOf(r.Slot, r.IsMe));
                Kit.SetText(row.Name, r.DisplayName);
                SetColor(row.Name, (r.Flags & RiderFlags.Connected) == 0 ? Theme.Faint : Theme.Text);
                Kit.SetText(row.Wkg, $"{r.Wkg:0.0}");
                bool towed = (r.Flags & RiderFlags.Towed) != 0;
                Show(row.Tow, towed);
                Show(row.Gap, !towed);
                if (!towed) Kit.SetText(row.Gap, r.IsMe || !hasMe ? string.Empty : $"{r.DistanceM - me.DistanceM:+0;-0;0} m");
            }
        }

        private GroupRow NewGroupRow()
        {
            var row = new GroupRow { Row = new VisualElement { pickingMode = PickingMode.Ignore } };
            row.Row.AddToClassList("fv-r-rider");
            row.Dot = new VisualElement { pickingMode = PickingMode.Ignore };
            row.Dot.AddToClassList("fv-r-rider-dot");
            row.Row.Add(row.Dot);
            row.Name = RideText("fv-r-rider-name fv-one-line");
            row.Row.Add(row.Name);
            row.Wkg = RideText("fv-r-rider-value");
            row.Row.Add(row.Wkg);
            row.Gap = RideText("fv-r-rider-value fv-r-rider-gap");
            row.Row.Add(row.Gap);
            row.Tow = TintedIcon(Icon.Tow, Theme.Info, "fv-r-rider-tow");
            row.Row.Add(row.Tow);
            _groupRows.Add(row.Row);
            return row;
        }

        /// <summary>Name tags (and fresh emojis) above the other riders: moved with a transform, never by layout.</summary>
        private void UpdateNameTags(double now, List<ReceivedEmoji> recent)
        {
            foreach (var tag in _tags.Values) tag.Used = false;
            var cam = Camera.main;
            if (cam != null && _groupAvatars != null)
            {
                float s = _uiPanel.Scale;
                float screenH = _uiPanel.ScreenPixels.y;
                foreach (var (rider, head) in _groupAvatars.Visible)
                {
                    var sp = cam.WorldToScreenPoint(head);
                    if (sp.z <= 0.5f || sp.z > 160f) continue;
                    if (!_tags.TryGetValue(rider.Slot, out var tag))
                    {
                        tag = NewNameTag();
                        _tags[rider.Slot] = tag;
                    }

                    tag.Used = true;
                    Show(tag.Root, true);
                    tag.Root.style.translate = new Translate(sp.x / s, (screenH - sp.y) / s);
                    float alpha = Mathf.Clamp01((160f - sp.z) / 40f);
                    if (Mathf.Abs(tag.Root.resolvedStyle.opacity - alpha) > 0.02f) tag.Root.style.opacity = alpha;
                    Kit.SetText(tag.Name, rider.DisplayName);
                    SetBackground(tag.Dot, GroupAvatars.JerseyOf(rider.Slot));

                    ReceivedEmoji? emoji = null;
                    foreach (var e in recent)
                    {
                        if (e.Slot != rider.Slot) continue;
                        emoji = e;
                        break;
                    }

                    Show(tag.Bubble, emoji.HasValue);
                    if (emoji.HasValue)
                    {
                        SetEmoji(tag.BubbleIcon, emoji.Value.Emoji);
                        tag.Bubble.style.translate = new Translate(0, -(float)(now - emoji.Value.ReceivedS) * 9f);
                    }
                }
            }

            foreach (var tag in _tags.Values)
            {
                if (!tag.Used) Show(tag.Root, false);
            }
        }

        private void HideTags()
        {
            foreach (var tag in _tags.Values) Show(tag.Root, false);
        }

        private NameTag NewNameTag()
        {
            var tag = new NameTag { Root = new VisualElement { pickingMode = PickingMode.Ignore, usageHints = UsageHints.DynamicTransform } };
            tag.Root.AddToClassList("fv-r-tag-anchor");
            var box = new VisualElement { pickingMode = PickingMode.Ignore };
            box.AddToClassList("fv-r-tag");
            tag.Dot = new VisualElement { pickingMode = PickingMode.Ignore };
            tag.Dot.AddToClassList("fv-r-tag-dot");
            box.Add(tag.Dot);
            tag.Name = RideText("fv-r-tag-name");
            box.Add(tag.Name);
            tag.Root.Add(box);
            tag.Bubble = EmojiBubble(out tag.BubbleIcon);
            tag.Bubble.AddToClassList("fv-r-tag-bubble");
            tag.Root.Add(tag.Bubble);
            _rideTags.Add(tag.Root);
            return tag;
        }

        private void UpdateOwnEmojis(double now, List<ReceivedEmoji> recent, bool hasMe)
        {
            int used = 0;
            if (hasMe)
            {
                foreach (var e in recent)
                {
                    if (e.Slot != _group.State.MySlot || used >= 8) continue;
                    if (used == _ownBubbles.Count)
                    {
                        var b = EmojiBubble(out _);
                        b.AddToClassList("fv-r-own-bubble");
                        _emojiBubbles.Add(b);
                        _ownBubbles.Add(b);
                    }

                    var bubble = _ownBubbles[used++];
                    Show(bubble, true);
                    SetEmoji(bubble[0], e.Emoji);
                    int index = EmojiIndex(e.Emoji);
                    bubble.style.translate = new Translate(index * 48, -(float)(now - e.ReceivedS) * 22f);
                }
            }

            for (int i = used; i < _ownBubbles.Count; i++) Show(_ownBubbles[i], false);
        }

        // ------------------------------------------------------------------ profiles (Painter2D)

        /// <summary>
        /// A profile between two distances: <see cref="X"/> and <see cref="Y"/> map a distance to the drawing; heights
        /// come from samples tied to the road (<see cref="ProfileSamples"/>), so the outline glides when it scrolls.
        /// </summary>
        private readonly struct ProfileView
        {
            public readonly Rect R;
            public readonly double From, To, Min, Span, Start, Step;
            public readonly double[] E;

            public ProfileView(Rect r, double from, double to, double[] e, double start, double step, double min, double span)
            {
                R = r;
                From = from;
                To = to;
                E = e;
                Start = start;
                Step = step;
                Min = min;
                Span = span;
            }

            public float X(double d) => R.x + (R.width * (float)((d - From) / (To - From)));

            public double D(float x) => From + ((To - From) * (x - R.x) / R.width);

            public float Y(double d) => R.yMax - (6 + ((float)((SampleAt(E, Start, Step, d) - Min) / Span) * (R.height - 6)));
        }

        /// <summary>The profile from <paramref name="d0"/> to <paramref name="d1"/> as one filled shape in one colour.</summary>
        private static void FillProfile(Painter2D p, in ProfileView v, double d0, double d1, Color color)
        {
            if (d1 <= d0) return;
            float x0 = v.X(d0), x1 = v.X(d1);
            int n = Mathf.Max(1, Mathf.CeilToInt((x1 - x0) / 3f));
            p.fillColor = color;
            p.BeginPath();
            p.MoveTo(new Vector2(x0, v.R.yMax));
            for (int i = 0; i <= n; i++)
            {
                double d = d0 + ((d1 - d0) * i / n);
                p.LineTo(new Vector2(v.X(d), v.Y(d)));
            }

            p.LineTo(new Vector2(x1, v.R.yMax));
            p.ClosePath();
            p.Fill();
        }

        private static void Marker(Painter2D p, Rect r, float x, Color color) => Kit.FillRect(p, new Rect(x - 1.5f, r.y, 3, r.height), color);

        /// <summary>The whole round, ridden part orange, the rest blue; the rider's position marked.</summary>
        private void DrawRoundProfile(Painter2D p, Rect r, Route route, double position)
        {
            const int count = 240;
            double step = route.LengthM / count;
            if (_roundProfileRoute != route)
            {
                _roundProfile = ProfileSamples(route, step / 2, step, count, double.MaxValue);
                _roundProfileRoute = route;
            }

            var e = _roundProfile;
            double min = e.Min(), max = e.Max();
            var v = new ProfileView(r, 0, route.LengthM, e, step / 2, step, min, System.Math.Max(MinRoundSpanM, max - min));
            var bg = Theme.Background;
            FillProfile(p, v, 0, position, Color.Lerp(bg, Theme.Accent, 0.78f));
            FillProfile(p, v, position, route.LengthM, Color.Lerp(bg, Theme.Info, 0.4f));
            Marker(p, r, v.X(position), Theme.Text);
        }

        /// <summary>
        /// The next 500 m (and a little behind), coloured by gradient like ClimbPro; the ridden part dimmed, beyond the
        /// next junction fainter (the way on can still change). Runs of one colour are one shape each.
        /// </summary>
        private void DrawClimbProfile(Painter2D p, Rect r, Route route, double distance)
        {
            double from = distance - ClimbBehindM, to = distance + ClimbAheadM;
            double end = route.IsLoop ? double.MaxValue : route.LengthM;
            var upcoming = _ride.NextJunction();
            double fixedUntil = upcoming != null ? upcoming.DistanceM : end;

            // Samples every 5 m tied to the road, 30 m beyond both ends (the colour uses the gradient over ±10 m).
            const double step = 5;
            long first = (long)System.Math.Floor(from / step) - 6;
            int count = (int)((to - from) / step) + 14;
            if (_aheadRoute != route || _aheadFirst != first || _aheadSamples == null || _aheadSamples.Length != count)
            {
                _aheadSamples = ProfileSamples(route, first * step, step, count, end);
                _aheadRoute = route;
                _aheadFirst = first;
            }

            var samples = _aheadSamples;
            double s0 = first * step;
            double min = double.MaxValue, max = double.MinValue;
            for (double d = from; d <= to; d += step)
            {
                double y = SampleAt(samples, s0, step, d);
                min = System.Math.Min(min, y);
                max = System.Math.Max(max, y);
            }

            var v = new ProfileView(r, from, to, samples, s0, step, min, System.Math.Max(MinAheadSpanM, max - min));

            Color ColorAt(double d)
            {
                double g = (SampleAt(samples, s0, step, d + 10) - SampleAt(samples, s0, step, d - 10)) / 20 * 100;
                var c = ClimbColor(g);
                if (d < distance) c = Color.Lerp(Theme.Background, c, 0.45f);
                return d > end ? Color.Lerp(Theme.Background, c, 0.25f) : d > fixedUntil ? Color.Lerp(Theme.Background, c, 0.6f) : c;
            }

            // Columns of 4 px, each split where the rider or the junction is; neighbours of one colour make one shape.
            const float colW = 4f;
            int cols = Mathf.Max(1, Mathf.FloorToInt(r.width / colW));
            double runStart = from;
            var runColor = ColorAt(from);
            for (int c = 0; c < cols; c++)
            {
                double a = from + ((to - from) * c / cols), b = from + ((to - from) * (c + 1) / cols);
                double cut1 = System.Math.Min(distance, fixedUntil), cut2 = System.Math.Max(distance, fixedUntil);
                double m1 = cut1 > a && cut1 < b ? cut1 : b;
                double m2 = cut2 > m1 && cut2 < b ? cut2 : b;
                Piece(a, m1);
                if (m1 < b) Piece(m1, m2);
                if (m2 < b) Piece(m2, b);
            }

            FillProfile(p, v, runStart, to, runColor);

            void Piece(double a, double b)
            {
                var color = ColorAt((a + b) / 2);
                if (color == runColor) return;
                FillProfile(p, v, runStart, a, runColor);
                runStart = a;
                runColor = color;
            }

            Marker(p, r, v.X(distance), Theme.Text);

            // Junction marker: a dashed yellow line.
            if (upcoming != null && upcoming.DistanceM < to && upcoming.DistanceM > from)
            {
                float jx = v.X(upcoming.DistanceM);
                var color = Theme.Alpha(Theme.Warning, 0.95f);
                for (float y = r.y; y < r.yMax; y += 9) Kit.FillRect(p, new Rect(jx - 1, y, 2, Mathf.Min(5, r.yMax - y)), color);
            }
        }

#if UNITY_EDITOR || FREEVELO_SHOTS
        private Coroutine _shotRide;

        /// <summary>
        /// Render shots of the ride screen: a real ride with the simulated trainer, put where the variant shows
        /// something: 0 free ride, 1 workout (in an interval), 2 a climb (round the Stelvio), 3 a junction ahead,
        /// 4 a workout on the climb, 5 the end-ride dialog, 6 a group ride, 7 a group ride with a workout (made-up riders,
        /// no server), 8 a free ride in the hardest virtual gear, 9 the RPO test half a minute before its all-out minute,
        /// 10 in that minute in the hardest gear. Dropped afterwards, never saved; the rider's own lobby is put back.
        /// </summary>
        internal void ShotRide(int variant)
        {
            if (_shotRide != null) StopCoroutine(_shotRide);
            _shotRide = StartCoroutine(ShotRideSteps(variant));
        }

        internal void ShotRideClose()
        {
            if (_shotRide != null) StopCoroutine(_shotRide);
            _shotRide = null;
            _confirmEnd = false;
            _ride?.ShotDrop();
            _group?.ShotEnd();
        }

        private System.Collections.IEnumerator ShotRideSteps(int variant)
        {
            _ride.ShotDrop();
            _group?.ShotEnd();
            _confirmEnd = false;
            if (_ble.Hub.TrainerAddress == null && _ble.BackendName == "Simulator") _ble.Connect(FreeVelo.Ble.SimulatedBleBackend.TrainerAddress);

            bool group = (variant == 6 || variant == 7) && _group != null;
            bool allOut = variant == 9 || variant == 10;
            bool workout = variant == 1 || variant == 4 || variant == 7 || allOut, climb = variant == 2 || variant == 4;
            var w = allOut ? FreeVelo.Core.Training.FtpTests.Create(FreeVelo.Core.Training.FtpTestKind.RecordPowerOutput, AppSettings.FtpW)
                : workout ? WorkoutStore.Library.Templates.FirstOrDefault(x => x.Id == "sweetspot-3x15") ?? WorkoutStore.Library.Templates.FirstOrDefault() : null;
            if (group)
            {
                _group.ShotBegin(new LobbyDetails
                {
                    id = "shot", code = "000000", name = "Sonntagsrunde", mode = LobbyMode.Free, maxRiders = 8,
                    routeId = FreeVelo.Core.World.BuiltInRoutes.DefaultId, workoutId = w?.Id ?? "",
                });
            }

            if (climb) _ride.StartRoute(FreeVelo.Core.World.BuiltInRoutes.StelvioId, w);
            else _ride.StartRide(w);
            if (allOut) _ride.Engine.SeekTo(_ride.Engine.Segments.First(s => s.Block is FreeRideBlock).StartS + (variant == 9 ? -30 : 20));
            else if (workout) _ride.SkipBlock(); // past the warm-up, into the first interval
            if (variant == 8 || variant == 10) _ride.Gears.Set(_ride.Gears.Count - 1);
            if (group) ShotGroupStart();
            yield return null;

            // Ride time: in a workout as far as the workout is (past its warm-up), otherwise half an hour.
            double time = workout && _ride.Engine != null ? _ride.Engine.ElapsedS : 1834;
            if (climb && _ride.Route.Climbs.Count > 0)
            {
                // A while up the climb (the round starts at its foot, so the climb's timer started with the ride).
                var c = _ride.Route.Climbs[0];
                double up = workout ? 0.2 : 0.42;
                _ride.ShotJump(c.StartM + 5, 1, 0, 4.2);
                yield return null;
                yield return null;
                _ride.ShotJump(c.StartM + (c.LengthM * up), time, c.GainM * up, 4.2, System.Math.Min(time - 60, 842));
            }
            else
            {
                var junction = _ride.NextJunction();
                double start = _ride.DistanceM, at = start + (time * 8.6);
                if (junction != null && variant == 3) at = junction.DistanceM - 180;
                else if (junction != null && junction.DistanceM - 900 > start) at = System.Math.Min(at, junction.DistanceM - 900);
                _ride.ShotJump(System.Math.Max(start, at), time, time * 0.17, 9.1);
            }

            if (variant == 5) _confirmEnd = true;
            if (!group)
            {
                _shotRide = null;
                yield break;
            }

            // The others ride along: positions 4 times a second (as the server sends them) round the own one, and a
            // few emojis.
            var emojis = new[] { (2, Emoji.ThumbsUp), (1, Emoji.Fire), (5, Emoji.Heart) };
            for (int tick = 0; ; tick++)
            {
                double now = GroupRideService.NowS;
                _group.State.Apply(ShotSnapshot(), now);
                if (tick < emojis.Length * 2 && tick % 2 == 0)
                {
                    var (slot, emoji) = emojis[tick / 2];
                    _group.State.Apply(new EmojiEventMessage { Slot = (ushort)slot, Emoji = emoji }, now);
                }

                yield return new WaitForSecondsRealtime(0.25f);
            }
        }

        /// <summary>The made-up others: (slot, name, metres from the own rider, W/kg); a long name among them.</summary>
        private static readonly (ushort Slot, string Name, double Gap, float Wkg)[] ShotRiders =
        {
            (1, "", 0, 0), (2, "Anna", 14, 2.9f), (3, "Ben K.", -6, 2.7f), (4, "Carla", 42, 3.4f),
            (5, "Eva-Maria Oberhuber-Steinbacher", -110, 2.1f), (6, "Dominik", 380, 3.8f), (7, "Fritz", -900, 1.6f),
        };

        private void ShotGroupStart()
        {
            double now = GroupRideService.NowS;
            _group.State.Apply(new WelcomeMessage { YourSlot = 1, Mode = LobbyMode.Free, StartDistanceM = _ride.DistanceM }, now);
            var roster = new RosterMessage();
            foreach (var r in ShotRiders)
                roster.Riders.Add(new RosterEntry { Slot = r.Slot, RiderId = "shot-" + r.Slot, DisplayName = r.Slot == 1 ? (AppSettings.Rider?.displayName ?? "Ich") : r.Name, HomeLaneM = (r.Slot % 3) - 1 });
            _group.State.Apply(roster, now);
            _group.State.Apply(ShotSnapshot(), now);
        }

        private SnapshotMessage ShotSnapshot()
        {
            var snapshot = new SnapshotMessage();
            double d = _ride.DistanceM;
            float speed = (float)_ride.SpeedMps;
            foreach (var r in ShotRiders)
            {
                snapshot.Riders.Add(new SnapshotEntry
                {
                    Slot = r.Slot, DistanceM = d + r.Gap, LaneM = (r.Slot % 3) - 1, SpeedMps = speed,
                    Wkg = r.Slot == 1 ? (float)(_ride.PowerShown / Mathf.Max(1, AppSettings.RiderWeightKg)) : r.Wkg,
                    CadenceRpm = 88, Flags = RiderFlags.Active | RiderFlags.Connected,
                });
            }

            return snapshot;
        }
#endif
    }
}
