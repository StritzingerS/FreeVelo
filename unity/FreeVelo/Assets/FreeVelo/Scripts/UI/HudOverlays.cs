using FreeVelo.App;
using FreeVelo.Core.Ui;
using UnityEngine;
using UnityEngine.UIElements;

namespace FreeVelo.UI
{
    /// <summary>
    /// What lies on top of every screen, on UI Toolkit: the loading screen at start-up, the benchmark card, friend
    /// requests and toasts. One layer, always the panel's last child, so it covers menus and the ride screen.
    /// </summary>
    public sealed partial class Hud
    {
        private VisualElement _overlay;
        private string _overlayKey;
        private Vector4 _overlayPadding;

        private VisualElement _loading, _loadingSweep;
        private Label _loadingStep;
        private Texture2D _splashLogo;
        private float _worldBuiltAt = -1;
        private const float LoadingFadeS = 0.45f;

        private VisualElement _benchCard, _benchProgress;
        private Label _benchStatus;
        private int _benchProgressKey = -1;

        private VisualElement _friendCard;
        private Label _friendText;
        private object _friendShown;

        private VisualElement _toast;
        private Label _toastText;

        private string _uiKey, _uiKeyLanguage;
        private bool _uiKeyStretch;

        /// <summary>
        /// What the built screens depend on (language, stretched test texts), as one string that is made again only
        /// when it changes: compared by reference every frame without allocating.
        /// </summary>
        private string UiKey()
        {
            string language = AppSettings.Language;
            if (_uiKey == null || !ReferenceEquals(language, _uiKeyLanguage) || _uiKeyStretch != L.Stretch)
            {
                _uiKeyLanguage = language;
                _uiKeyStretch = L.Stretch;
                _uiKey = language + "|" + L.Stretch;
            }

            return _uiKey;
        }

        private void UpdateOverlays()
        {
            if (!string.IsNullOrEmpty(WorkoutStore.LastMessage))
            {
                Ui.Toast(WorkoutStore.LastMessage);
                WorkoutStore.LastMessage = null;
            }

            if (_uiPanel == null) _uiPanel = UiPanel.Create();
            string key = UiKey();
            if (_overlay == null || !ReferenceEquals(key, _overlayKey)) BuildOverlays(key);

            // Always on top: menus, screens and the ride screen are added to the panel later.
            var root = _uiPanel.Root;
            if (root.IndexOf(_overlay) != root.childCount - 1) _overlay.BringToFront();

            var size = _uiPanel.ScreenPixels;
            var safe = _uiPanel.SafeArea;
            float s = _uiPanel.Scale;
            var padding = new Vector4((size.y - safe.yMax) / s, safe.y / s, safe.x / s, (size.x - safe.xMax) / s);
            if (padding != _overlayPadding)
            {
                _overlayPadding = padding;
                _overlay.style.paddingTop = padding.x;
                _overlay.style.paddingBottom = padding.y;
                _overlay.style.paddingLeft = padding.z;
                _overlay.style.paddingRight = padding.w;
            }

            UpdateLoading();
            UpdateBenchmarkCard();
            UpdateFriendRequest();
            UpdateToast();
        }

        private void BuildOverlays(string key)
        {
            _overlay?.RemoveFromHierarchy();
            _overlayKey = key;
            _friendShown = null;
            _benchProgressKey = -1;
            _overlayPadding = new Vector4(-1, -1, -1, -1);
            _overlay = new VisualElement { pickingMode = PickingMode.Ignore };
            _overlay.AddToClassList("fv-overlay");

            // Loading screen: like the splash screen (same background and logo), covering everything.
            _loading = new VisualElement();
            _loading.AddToClassList("fv-loading");
            _splashLogo ??= Resources.Load<Texture2D>("FreeVeloSplash");
            var logo = new VisualElement { pickingMode = PickingMode.Ignore };
            logo.AddToClassList("fv-loading-logo");
            if (_splashLogo != null)
            {
                logo.style.backgroundImage = new StyleBackground(_splashLogo);
                logo.style.unityBackgroundScaleMode = ScaleMode.ScaleToFit;
            }

            _loading.Add(logo);
            // Indeterminate progress: a short bar sweeping left to right (moved with a transform, no layout).
            var track = new VisualElement { pickingMode = PickingMode.Ignore };
            track.AddToClassList("fv-loading-track");
            _loadingSweep = new VisualElement { pickingMode = PickingMode.Ignore, usageHints = UsageHints.DynamicTransform };
            _loadingSweep.AddToClassList("fv-loading-sweep");
            track.Add(_loadingSweep);
            _loading.Add(track);
            _loadingStep = Kit.Text(string.Empty, "fv-body fv-muted fv-loading-step");
            _loading.Add(_loadingStep);
            _overlay.Add(_loading);

            // Benchmark: only a small card (stretch, progress, cancel), so the screen costs next to nothing.
            _benchCard = new VisualElement();
            _benchCard.AddToClassList("fv-card");
            _benchCard.AddToClassList("fv-bench");
            var texts = new VisualElement { pickingMode = PickingMode.Ignore };
            texts.AddToClassList("fv-grow");
            texts.Add(Kit.Overline(L.Get("benchmark")));
            _benchStatus = Kit.Text(string.Empty, "fv-card-title fv-one-line");
            texts.Add(_benchStatus);
            var bar = new VisualElement { pickingMode = PickingMode.Ignore };
            bar.AddToClassList("fv-progress");
            bar.AddToClassList("fv-gap-top-small");
            _benchProgress = new VisualElement { pickingMode = PickingMode.Ignore };
            _benchProgress.AddToClassList("fv-progress-fill");
            _benchProgress.style.backgroundColor = Theme.Success;
            bar.Add(_benchProgress);
            texts.Add(bar);
            _benchCard.Add(texts);
            var cancel = Kit.Button(L.Get("cancel"), () => Benchmark.Instance?.Cancel(), ButtonKind.Ghost);
            cancel.AddToClassList("fv-gap-left");
            _benchCard.Add(cancel);
            _overlay.Add(_benchCard);

            // Friend request (on every screen): accept or decline.
            _friendCard = new VisualElement();
            _friendCard.AddToClassList("fv-card");
            _friendCard.AddToClassList("fv-friend-request");
            var head = Kit.Row();
            var icon = Kit.IconImage(Icon.Group);
            icon.AddToClassList("fv-friend-request-icon");
            head.Add(icon);
            _friendText = Kit.Text(string.Empty, "fv-card-title fv-grow fv-gap-left");
            head.Add(_friendText);
            _friendCard.Add(head);
            var actions = Kit.Actions(
                Kit.Button(L.Get("decline"), () => RespondFriend(false)),
                Kit.Button(L.Get("accept"), () => RespondFriend(true), ButtonKind.Primary, Icon.Check));
            actions.AddToClassList("fv-dialog-actions");
            _friendCard.Add(actions);
            _overlay.Add(_friendCard);

            // Toast at the bottom.
            _toast = new VisualElement { pickingMode = PickingMode.Ignore };
            _toast.AddToClassList("fv-toast");
            _toastText = Kit.Text(string.Empty, "fv-body fv-toast-text");
            _toast.Add(_toastText);
            _overlay.Add(_toast);

            _uiPanel.Root.Add(_overlay);
        }

        // ------------------------------------------------------------------ loading screen

        /// <summary>Start-up: covers the app until terrain, scenery and the mountain are built, then fades out.</summary>
        private void UpdateLoading()
        {
            float alpha = _world == null ? 0 : 1;
            if (_world != null && _world.IsLoaded)
            {
                if (_worldBuiltAt < 0) _worldBuiltAt = Time.unscaledTime;
                alpha = 1 - ((Time.unscaledTime - _worldBuiltAt) / LoadingFadeS);
            }

            Show(_loading, alpha > 0);
            if (alpha <= 0) return;
            if (Mathf.Abs(_loading.resolvedStyle.opacity - alpha) > 0.01f) _loading.style.opacity = alpha;
            // During the fade the app is already usable: the taps go through.
            _loading.pickingMode = _world.IsLoaded ? PickingMode.Ignore : PickingMode.Position;
            Kit.SetText(_loadingStep, L.Get(FreeVeloApp.LoadingStep));

            // In at the left edge, out at the right, again; eased so it speeds up and slows down.
            float width = _loadingSweep.parent.contentRect.width;
            float t = Mathf.Repeat(Time.unscaledTime / 1.3f, 1f);
            t = t * t * (3 - (2 * t));
            float seg = width * 0.3f;
            _loadingSweep.style.translate = new Translate(-seg + ((width + seg) * t), 0);
        }

        // ------------------------------------------------------------------ benchmark

        private void UpdateBenchmarkCard()
        {
            bool on = Benchmark.Running && _ride != null && _ride.State != FreeVelo.Ride.RideState.Riding;
            Show(_benchCard, on);
            if (!on) return;
            Kit.SetText(_benchStatus, Benchmark.Status);
            _benchProgressKey = SetProgress(_benchProgress, Benchmark.Progress, _benchProgressKey);
        }

        // ------------------------------------------------------------------ friend requests

        private void UpdateFriendRequest()
        {
            bool on = FriendRequestShown && (_world == null || _world.IsLoaded);
            Show(_friendCard, on);
            if (!on)
            {
                _friendShown = null;
                return;
            }

            var request = _group.FriendRequests[0];
            if (!ReferenceEquals(request, _friendShown))
            {
                _friendShown = request;
                _friendText.text = string.Format(L.Get("friend_request"), request.fromName);
            }
        }

        private void RespondFriend(bool accept)
        {
            if (_group == null || _group.FriendRequests.Count == 0) return;
            var request = _group.FriendRequests[0];
            if (accept) _group.AcceptFriend(request);
            else _group.DeclineFriend(request);
        }

        // ------------------------------------------------------------------ toast

        private void UpdateToast()
        {
            bool on = Ui.CurrentToast(out string text, out float alpha);
            Show(_toast, on);
            if (!on) return;
            Kit.SetText(_toastText, text);
            if (Mathf.Abs(_toast.resolvedStyle.opacity - alpha) > 0.01f) _toast.style.opacity = alpha;
        }
    }
}
