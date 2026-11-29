using FreeVelo.App;
using FreeVelo.Core.Ui;
using FreeVelo.Ride;
using UnityEngine;
using UnityEngine.UIElements;

namespace FreeVelo.UI
{
    /// <summary>
    /// The menus on UI Toolkit (<see cref="UiPanel"/>, <see cref="Kit"/>): the rail on the left and the page beside
    /// it. IMGUI still draws the ride HUD, the ride summary, the workout editor and the overlays (toasts, friend
    /// requests), on top of this panel.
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

        /// <summary>Pages on UI Toolkit: all menus; the workout editor is still IMGUI (full screen, no rail).</summary>
        private static bool IsUiPage(Page page) => page != Page.Editor;

        private void LateUpdate() => UpdateMenuScreen();

        private void UpdateMenuScreen()
        {
            bool visible = _ble != null && _ride != null && _page != Page.Editor
                && (_world == null || _world.IsLoaded) && !Benchmark.Running
                && _ride.State != RideState.Riding && _ride.State != RideState.Finished;
            if (!visible)
            {
                if (_menu != null) _menu.style.display = DisplayStyle.None;
                _uiMenuVisible = false;
                return;
            }

            if (_uiPanel == null) _uiPanel = UiPanel.Create();
            string key = AppSettings.Language + "|" + L.Stretch;
            if (_menu == null || key != _menuKey) BuildMenu(key);
            _menu.style.display = DisplayStyle.Flex;
            PlaceMenu();
            _uiMenuVisible = true;

            // A friend request (IMGUI, drawn on top) takes the taps: the panel underneath must not get them too.
            bool modal = _group != null && _group.FriendRequests.Count > 0;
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
                verticalScrollerVisibility = ScrollerVisibility.Hidden,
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

        /// <summary>Full screen; the safe area as padding (the rail reaches the left edge, its items do not).</summary>
        private void PlaceMenu()
        {
            var size = _uiPanel.ScreenPixels;
            var safe = _uiPanel.SafeArea;
            float s = _uiPanel.Scale;
            _menu.style.paddingTop = (size.y - safe.yMax) / s;
            _menu.style.paddingBottom = safe.y / s;
            _menu.style.paddingRight = (size.x - safe.xMax) / s;
            _rail.style.paddingLeft = safe.x / s;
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
                item.Add(Kit.Text(entry.Label, "fv-rail-label fv-one-line"));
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
            if (!_checkPending || Time.unscaledTime < _checkAt || _menu == null || !_uiMenuVisible || !IsUiPage(_page)) return;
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
            if (!System.Enum.TryParse<Page>(page ?? "Settings", true, out var p)) p = Page.Settings;
            Navigate(p);
            _builtPage = null;
            _settingsCategory = Mathf.Clamp(category, 0, SettingsCategories.Length - 1);
            _trainingTab = Mathf.Clamp(category, 0, 1);
            _workoutTab = (WorkoutTab)Mathf.Clamp(category, 0, 2);
            if (p == Page.RideDetail && HistoryStore.Rides.Count > 0) OpenRideDetail(HistoryStore.Rides[HistoryStore.Rides.Count - 1]);
            _menuKey = null; // built again: language and stretched texts may have changed
            UpdateMenuScreen();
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
