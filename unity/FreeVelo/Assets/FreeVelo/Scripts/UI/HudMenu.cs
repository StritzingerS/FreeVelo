using System.Linq;
using FreeVelo.App;
using FreeVelo.Core.Ui;
using FreeVelo.Core.Workouts;
using FreeVelo.Ride;
using UnityEngine;
using UnityEngine.UIElements;

namespace FreeVelo.UI
{
    /// <summary>
    /// The menus on UI Toolkit (<see cref="UiPanel"/>, <see cref="Kit"/>): the rail on the left and the page beside
    /// it; the ride summary and the workout editor as full-screen views without the rail. The ride screen is in
    /// HudRide.cs, the overlays (loading screen, toasts, friend requests) in HudOverlays.cs, all on the same panel.
    /// </summary>
    public sealed partial class Hud
    {
        private UiPanel _uiPanel;
        private VisualElement _menu;
        private VisualElement _rail;
        private VisualElement _pageHost;
        private readonly Binder _railBinder = new Binder();
        private readonly Binder _pageBinder = new Binder();
        private string _menuKey;
        private Page? _builtPage;
        private float _menuRefreshAt;
        private bool _checkPending;
        private float _checkAt;

        /// <summary>The panel shows the menu this frame.</summary>
        private bool _uiMenuVisible;

        /// <summary>Full-screen views without the rail: the ride summary and the workout editor.</summary>
        private enum UiScreen
        {
            None,
            Menu,
            Summary,
            Editor,
        }

        private VisualElement _screen;
        private readonly Binder _screenBinder = new Binder();
        private UiScreen _builtScreen;
        private string _screenKey;
        private float _screenRefreshAt;
        private bool _screenVisible;

#if UNITY_EDITOR || FREEVELO_SHOTS
        /// <summary>Render shots: a made-up summary shown instead of the menu.</summary>
        private FreeVelo.Ride.RideSummary _shotSummary;
#else
        private const FreeVelo.Ride.RideSummary _shotSummary = null;
#endif

        private FreeVelo.Ride.RideSummary ShownSummary => _shotSummary ?? _ride.Summary;

        /// <summary>Pages in the menu (with the rail); the workout editor is a screen of its own.</summary>
        private static bool IsUiPage(Page page) => page != Page.Editor;

        private void LateUpdate()
        {
            if (_ble == null || _ride == null) return;
            using (PerfTimes.Measure("hud"))
            {
                UpdateMenuScreen();
                UpdateRideScreen();
                UpdateOverlays(); // last: it stays the panel's top layer
            }
        }

        private UiScreen WantedScreen()
        {
            if (_ble == null || _ride == null || (_world != null && !_world.IsLoaded)) return UiScreen.None;
            if (_shotSummary != null) return UiScreen.Summary;
            if (_ride.State == RideState.Riding || Benchmark.Running) return UiScreen.None;
            if (_ride.State == RideState.Finished) return _ride.Summary != null ? UiScreen.Summary : UiScreen.None;
            if (_page == Page.Editor)
            {
                if (_editor != null) return UiScreen.Editor;
                _page = Page.Workouts;
            }

            return UiScreen.Menu;
        }

        private void UpdateMenuScreen()
        {
            var want = WantedScreen();
            UpdateFullScreen(want);
            if (want != UiScreen.Menu)
            {
                if (_menu != null) _menu.style.display = DisplayStyle.None;
                _uiMenuVisible = false;
                return;
            }

            if (_uiPanel == null) _uiPanel = UiPanel.Create();
            string key = AppSettings.Language + "|" + L.Stretch + "|" + _uiPanel.Desktop;
            if (_menu == null || key != _menuKey) BuildMenu(key);
            _menu.style.display = DisplayStyle.Flex;
            PlaceMenu();
            _uiMenuVisible = true;

            // While a friend request is shown (on top), the menu underneath is disabled.
            bool modal = FriendRequestShown;
            if (_menu.enabledSelf == modal) _menu.SetEnabled(!modal);

            bool ui = IsUiPage(_page);
            _pageHost.EnableInClassList("fv-page-host--filled", ui && _page != Page.Home);
            if (_builtPage != _page)
            {
                _builtPage = _page;
                _pageHost.Clear();
                _pageBinder.Clear();
                if (ui) BuildPage(_page, _pageHost, _pageBinder);
                _railBinder.Run();
            }
            else if (Time.unscaledTime >= _menuRefreshAt)
            {
                _menuRefreshAt = Time.unscaledTime + 0.2f;
                _railBinder.Run();
                _pageBinder.Run();
            }
        }

        private void BuildPage(Page page, VisualElement host, Binder b)
        {
            switch (page)
            {
                case Page.Home: BuildHomePage(host, b); break;
                case Page.Group: BuildGroupPage(Scrolling(host), b); break;
                case Page.Settings: BuildSettings(host, b); break;
                case Page.Devices: BuildDevicesPage(Scrolling(host), b); break;
                case Page.Workouts: BuildWorkoutsPage(Scrolling(host), b); break;
                case Page.Training: BuildTrainingPage(Scrolling(host), b); break;
                case Page.RideDetail: BuildRideDetailPage(Scrolling(host), b); break;
            }
        }

        private bool FriendRequestShown => _group != null && _group.FriendRequests.Count > 0;

        /// <summary>Shows, builds or hides the summary / editor screen.</summary>
        private void UpdateFullScreen(UiScreen want)
        {
            if (want != UiScreen.Summary && want != UiScreen.Editor)
            {
                if (_screen != null && _builtScreen != UiScreen.None)
                {
                    _screen.RemoveFromHierarchy();
                    _screen = null;
                    _screenBinder.Clear();
                    _builtScreen = UiScreen.None;
                }

                _screenVisible = false;
                return;
            }

            if (_uiPanel == null) _uiPanel = UiPanel.Create();
            string key = AppSettings.Language + "|" + L.Stretch + "|" + _uiPanel.Desktop;
            if (_screen == null || _builtScreen != want || key != _screenKey)
            {
                _screen?.RemoveFromHierarchy();
                _screenBinder.Clear();
                _builtScreen = want;
                _screenKey = key;
                _screen = new VisualElement();
                _screen.AddToClassList("fv-fullscreen");
                if (want == UiScreen.Summary) BuildSummary(_screen, _screenBinder, ShownSummary);
                else BuildEditor(_screen, _screenBinder);
                _uiPanel.Root.Add(_screen);
            }
            else if (Time.unscaledTime >= _screenRefreshAt)
            {
                _screenRefreshAt = Time.unscaledTime + 0.2f;
                _screenBinder.Run();
            }

            var size = _uiPanel.ScreenPixels;
            var safe = _uiPanel.SafeArea;
            float s = _uiPanel.Scale;
            _screen.style.paddingTop = (size.y - safe.yMax) / s;
            _screen.style.paddingBottom = safe.y / s;
            _screen.style.paddingLeft = safe.x / s;
            _screen.style.paddingRight = (size.x - safe.xMax) / s;
            bool modal = FriendRequestShown;
            if (_screen.enabledSelf == modal) _screen.SetEnabled(!modal);
            _screenVisible = true;
        }

        /// <summary>The usual page: one scrolling column with padding; returns where the content goes.</summary>
        private VisualElement Scrolling(VisualElement host)
        {
            var scroll = NewScroll("fv-page");
            scroll.contentContainer.AddToClassList("fv-page-content");
            host.Add(scroll);
            return scroll.contentContainer;
        }

        private ScrollView NewScroll(string classes)
        {
            var scroll = new ScrollView(ScrollViewMode.Vertical)
            {
                horizontalScrollerVisibility = ScrollerVisibility.Hidden,
                // With a mouse a bar shows that there is more, and where; a finger just moves the page.
                verticalScrollerVisibility = _uiPanel.Desktop && (classes == "fv-page" || classes == "fv-detail") ? ScrollerVisibility.Auto : ScrollerVisibility.Hidden,
                touchScrollBehavior = ScrollView.TouchScrollBehavior.Clamped,
                mouseWheelScrollSize = 60,
            };
            scroll.AddToClassList(classes);
            // The overflow check waits until the layout has settled (compact steppers change it once more).
            scroll.contentContainer.RegisterCallback<GeometryChangedEvent>(_ =>
            {
                _checkPending = true;
                _checkAt = Time.unscaledTime + 0.3f;
            });
            return scroll;
        }

        /// <summary>
        /// Least width of the rail without the camera cut-out (dp; the stylesheet's .fv-rail has the same); a longer
        /// label (another language) makes it wider.
        /// </summary>
        private const float RailWidth = 104, NarrowRailWidth = 84;

        /// <summary>Full screen; the safe area as padding (the rail reaches the left edge, its items do not).</summary>
        private void PlaceMenu()
        {
            var size = _uiPanel.ScreenPixels;
            var safe = _uiPanel.SafeArea;
            float s = _uiPanel.Scale;
            _menu.style.paddingTop = (size.y - safe.yMax) / s;
            _menu.style.paddingBottom = safe.y / s;
            _menu.style.paddingRight = (size.x - safe.xMax) / s;
            // The camera cut-out on the left: the rail grows by it (its items keep their full width; with the padding
            // inside a fixed width the labels were cut on both sides, owner's phone 30 Nov 2026).
            float inset = safe.x / s;
            _rail.style.paddingLeft = inset;
            _rail.style.minWidth = (_uiPanel.Narrow ? NarrowRailWidth : RailWidth) + inset;
        }

        private void BuildMenu(string key)
        {
            _menuKey = key;
            _builtPage = null;
            _menu?.RemoveFromHierarchy();
            _railBinder.Clear();

            _menu = new VisualElement();
            _menu.AddToClassList("fv-menu");
            _rail = BuildRail();
            _pageHost = new VisualElement();
            _pageHost.AddToClassList("fv-page-host");
            _menu.Add(_rail);
            _menu.Add(_pageHost);
            _uiPanel.Root.Add(_menu);
        }

        private Texture2D _railLogo;

        private VisualElement BuildRail()
        {
            var rail = new VisualElement();
            rail.AddToClassList("fv-rail");
            var items = NewScroll("fv-rail-items");

            var logo = new VisualElement { pickingMode = PickingMode.Ignore };
            logo.AddToClassList("fv-rail-logo");
            _railLogo ??= Resources.Load<Texture2D>("FreeVeloLogoBike"); // the bike of the app icon
            var bike = new VisualElement { pickingMode = PickingMode.Ignore };
            if (_railLogo != null) bike.style.backgroundImage = new StyleBackground(_railLogo);
            else
            {
                bike.style.backgroundImage = new StyleBackground(Ui.IconTexture(Icon.Bike));
                bike.style.unityBackgroundImageTintColor = Color.white;
            }

            logo.Add(bike);
            items.Add(logo);

            var entries = new (Page Page, Icon Icon, string Label)[]
            {
                (Page.Home, Icon.Bike, L.Get("ride")),
                (Page.Group, Icon.Group, L.Get("group")),
                (Page.Workouts, Icon.List, L.Get("workouts")),
                (Page.Training, Icon.Target, L.Get("training")),
                (Page.Devices, Icon.Bluetooth, L.Get("devices")),
                (Page.Settings, Icon.Gear, L.Get("settings")),
            };
            foreach (var entry in entries)
            {
                var target = entry.Page;
                var item = new VisualElement();
                item.AddToClassList("fv-rail-item");
                var pill = new VisualElement { pickingMode = PickingMode.Ignore };
                pill.AddToClassList("fv-rail-pill");
                pill.Add(Kit.IconImage(entry.Icon));
                item.Add(pill);
                // No "…": a rail label must always fit, and the overflow check reports one that does not.
                item.Add(Kit.Text(entry.Label, "fv-rail-label"));
                item.AddManipulator(new Clickable(() =>
                {
                    Navigate(target);
                    _railBinder.Run();
                }));
                _railBinder.Add(() => item.EnableInClassList("fv-rail-item--selected", _page == target || (_page == Page.RideDetail && target == Page.Training)));
                items.Add(item);
            }

            rail.Add(items);

            // Trainer status at the bottom.
            var status = new VisualElement { pickingMode = PickingMode.Ignore };
            status.AddToClassList("fv-rail-status");
            var dot = new VisualElement { pickingMode = PickingMode.Ignore };
            dot.AddToClassList("fv-dot");
            status.Add(dot);
            _railBinder.Add(() => dot.EnableInClassList("fv-dot--on", _ble.Hub.TrainerAddress != null));
            rail.Add(status);
            return rail;
        }

        /// <summary>Editor / development builds: the overflow check once the page's layout has settled.</summary>
        private void Update()
        {
            // Besides after a size change of the page: once a second. A part built again in place (the editor's block
            // panel) may lay out wrongly without the page changing its size, and then nothing else would look.
            if (UiCheck.Active && !_checkPending && Time.unscaledTime >= _checkAt + 1f)
            {
                _checkPending = true;
                _checkAt = Time.unscaledTime;
            }

            if (!_checkPending || Time.unscaledTime < _checkAt) return;
            if (_rideRoot != null)
            {
                _checkPending = false;
                UiLayoutCheck.Run(_rideRoot, "ride");
                return;
            }

            if (_screenVisible && _screen != null)
            {
                _checkPending = false;
                UiLayoutCheck.Run(_screen, _builtScreen.ToString());
                return;
            }

            if (_menu == null || !_uiMenuVisible || !IsUiPage(_page)) return;
            _checkPending = false;
            string name = _page == Page.Settings ? "settings/" + SettingsCategories[_settingsCategory].Key : _page.ToString();
            UiLayoutCheck.Run(_menu, name);
        }

        /// <summary>A section label with an optional action on the right.</summary>
        private static VisualElement Section(string title, VisualElement action = null)
        {
            var row = new VisualElement();
            row.AddToClassList("fv-section");
            row.Add(Kit.Overline(title));
            if (action != null) row.Add(action);
            return row;
        }

#if UNITY_EDITOR || FREEVELO_SHOTS
        /// <summary>Render shots: open a menu page ("settings", "devices", …); <paramref name="category"/> for the settings.</summary>
        internal void ShotPage(string page, int category)
        {
            _shotSummary = null;
            _builtScreen = UiScreen.None;
            _screen?.RemoveFromHierarchy();
            _screen = null;
            if (page == "ride")
            {
                ShotRide(category);
                return;
            }

            ShotRideClose();
            if (page == "summary")
            {
                _shotSummary = ShotSummary(category);
                UpdateMenuScreen();
                return;
            }

            if (page == "editor")
            {
                var list = WorkoutStore.Library.Templates;
                var w = list.FirstOrDefault(x => x.Id == (category == 1 ? "sweetspot-3x15" : "vo2max-4x4")) ?? list.FirstOrDefault();
                OpenEditor(w, true);
                // 1: inside the repeat block; 2: nothing selected; 3: the repeat block selected; 4: a ramp; 5: back pressed inside the intervals.
                if (category == 1)
                {
                    _editor.Selected = _editor.Blocks.FindIndex(b => b is RepeatBlock);
                    if (_editor.Selected >= 0) _editor.OpenSelectedRepeat();
                    _editor.Selected = 0;
                }
                else if (category == 2) _editor.Selected = -1;
                else _editor.Selected = Mathf.Min(1, _editor.Blocks.Count - 1);

                UpdateMenuScreen();
                if (category == 5)
                {
                    // Inside the intervals, then the back button: the whole workout again, still in the editor.
                    var ed5 = _editor;
                    ed5.Selected = ed5.Blocks.FindIndex(b => b is RepeatBlock);
                    if (ed5.Selected >= 0) ed5.OpenSelectedRepeat();
                    _screenBinder.Run();
                    _screen.schedule.Execute(() =>
                    {
                        EditorBack(_screenBinder);
                        UpdateMenuScreen();
                    }).StartingIn(120);
                }

                if (category == 3 || category == 4)
                {
                    // Switched to after the first layout, like a tap on the timeline: the block panel is built again
                    // in place (where its layout once went wrong).
                    var ed = _editor;
                    _screen.schedule.Execute(() =>
                    {
                        ed.Selected = ed.Blocks.FindIndex(b => category == 3 ? b is RepeatBlock : b is RampBlock);
                        _screenBinder.Run();
                    }).StartingIn(120);
                }

                return;
            }

            if (!System.Enum.TryParse<Page>(page ?? "Settings", true, out var p)) p = Page.Settings;
            _editor = null;
            Navigate(p);
            _builtPage = null;
            _settingsCategory = Mathf.Clamp(category, 0, SettingsCategories.Length - 1);
            _trainingTab = Mathf.Clamp(category, 0, 1);
            _workoutTab = (WorkoutTab)Mathf.Clamp(category, 0, 2);
            if (p == Page.RideDetail && HistoryStore.Rides.Count > 0) OpenRideDetail(HistoryStore.Rides[HistoryStore.Rides.Count - 1]);
            _menuKey = null; // built again: language and stretched texts may have changed
            UpdateMenuScreen();
        }

        /// <summary>Render shots done: back to the home page, no made-up summary, no open editor.</summary>
        internal void ShotDone()
        {
            _shotSummary = null;
            _editor = null;
            ShotRideClose();
            Navigate(Page.Home);
            _builtPage = null;
            _menuKey = null;
            UpdateMenuScreen();
        }

        /// <summary>A made-up summary: 0 a workout with power curve and an FTP test result, 1 with climbs, no heart rate, 2 a short free ride.</summary>
        private static FreeVelo.Ride.RideSummary ShotSummary(int variant)
        {
            var s = new FreeVelo.Ride.RideSummary
            {
                Title = variant == 1 ? "Almrunde · Stelvio" : "Sweet Spot 3×15",
                DurationS = 3912,
                DistanceM = 38420,
                AvgPowerW = 214,
                NormalizedPowerW = 231,
                IntensityFactor = 0.86,
                Tss = 78,
                AvgHeartRate = variant == 1 ? (double?)null : 148,
                MaxPowerW = 612,
                AscentM = variant == 1 ? 1840 : 412,
                Kcal = 836,
                EstimatedFtpW = variant == 0 ? 262 : (int?)null,
                PowerCurve = new System.Collections.Generic.Dictionary<int, double> { { 5, 612 }, { 15, 520 }, { 60, 388 }, { 300, 291 }, { 1200, 246 }, { 3600, 214 } },
                FitPath = "shot.fit",
            };
            if (variant == 2)
            {
                // A short free ride: two points on the power curve, no FTP result, no climbs.
                s.Title = "Freie Fahrt";
                s.DurationS = 27;
                s.DistanceM = 170;
                s.AscentM = 0;
                s.PowerCurve = new System.Collections.Generic.Dictionary<int, double> { { 5, 183 }, { 15, 182 } };
            }

            if (variant == 1)
            {
                s.Climbs.Add(new FreeVelo.Core.History.ClimbEffort { id = "stelvio", name = "Passo dello Stelvio", timeS = 5321 });
                s.Climbs.Add(new FreeVelo.Core.History.ClimbEffort { id = "alpe", name = "Alpe d'Huez", timeS = 3488 });
            }

            return s;
        }

        internal UiPanel ShotPanel
        {
            get
            {
                if (_uiPanel == null) _uiPanel = UiPanel.Create();
                return _uiPanel;
            }
        }
#endif
    }
}
