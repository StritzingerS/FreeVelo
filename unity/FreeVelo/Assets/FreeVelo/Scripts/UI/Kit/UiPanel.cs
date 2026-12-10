using FreeVelo.App;
using UnityEngine;
using UnityEngine.UIElements;

namespace FreeVelo.UI
{
    /// <summary>
    /// The UI Toolkit panel of all FreeVelo screens (menus, ride screen, overlays). Sizes in the stylesheet are dp:
    /// the panel is scaled by the screen's density (dpi / 160) and the rider's text size, so text has the same
    /// physical size on every phone. The old IMGUI screens instead scaled a 720-unit canvas to the screen height,
    /// which made text small on phones (a 16-unit caption was about 9 dp).
    /// </summary>
    public sealed class UiPanel : MonoBehaviour
    {
        /// <summary>Text size factors for <see cref="AppSettings.TextSize"/> 0, 1, 2.</summary>
        public static readonly float[] TextFactors = { 1f, 1.15f, 1.3f };

        /// <summary>
        /// Everything smaller than Material's sizes (owner, 29 Nov 2026: "a bit smaller", twice): body text about
        /// 13 dp, touch targets about 39 dp – still above the old IMGUI menus (about 11 dp), and the pages get more
        /// columns.
        /// </summary>
        public const float BaseFactor = 0.8f;

        private PanelSettings _settings;
        private UIDocument _document;
        private RenderTexture _shotTarget;
        private float _shotDpi;

        /// <summary>The panel's root (has the FreeVelo stylesheet and the <c>fv-root</c> class).</summary>
        public VisualElement Root { get; private set; }

        /// <summary>Screen pixels per stylesheet pixel (density × text size).</summary>
        public float Scale { get; private set; } = 1f;

        /// <summary>The size the panel is drawn at: the screen, or the texture of a render shot.</summary>
        public Vector2 ScreenPixels => _shotTarget != null ? new Vector2(_shotTarget.width, _shotTarget.height) : new Vector2(Screen.width, Screen.height);

        /// <summary>Safe area in screen pixels (origin bottom left, like <see cref="Screen.safeArea"/>).</summary>
        public Rect SafeArea => _shotTarget != null ? new Rect(_shotSafeLeft, 0, _shotTarget.width - _shotSafeLeft, _shotTarget.height) : Screen.safeArea;

        /// <summary>Render shots: a camera cut-out on the left, in pixels (as a phone held sideways has).</summary>
        private float _shotSafeLeft;

        public static UiPanel Create()
        {
            var go = new GameObject("FreeVeloUiPanel");
            go.SetActive(false); // UIDocument builds its panel in OnEnable: the settings have to be there first
            var panel = go.AddComponent<UiPanel>();
            panel._settings = ScriptableObject.CreateInstance<PanelSettings>();
            panel._settings.name = "FreeVeloPanelSettings";
            panel._settings.themeStyleSheet = Resources.Load<ThemeStyleSheet>("UI/FreeVeloTheme");
            panel._settings.scaleMode = PanelScaleMode.ConstantPixelSize;
            panel._settings.sortingOrder = 10;
            panel._settings.clearColor = false;
            panel._document = go.AddComponent<UIDocument>();
            panel._document.panelSettings = panel._settings;
            go.SetActive(true);

            panel.Root = panel._document.rootVisualElement;
            var sheet = Resources.Load<StyleSheet>("UI/FreeVelo");
            if (sheet != null) panel.Root.styleSheets.Add(sheet);
            else Debug.LogWarning("UI: Resources/UI/FreeVelo.uss is missing");
            panel.Root.AddToClassList("fv-root");
            panel.Root.pickingMode = PickingMode.Ignore; // empty parts let touches through
            panel.ApplyScale();
            return panel;
        }

        private void Update() => ApplyScale();

        private void ApplyScale()
        {
            float scale = Density() * BaseFactor * TextFactors[AppSettings.TextSize];
            if (Mathf.Abs(scale - Scale) < 0.001f && Mathf.Abs(_settings.scale - scale) < 0.001f) return;
            Scale = scale;
            _settings.scale = scale;
        }

        /// <summary>Screen pixels per dp.</summary>
        private float Density()
        {
            var size = ScreenPixels;
            float density;
            if (_shotTarget != null) density = _shotDpi / 160f;
            else if (Application.isMobilePlatform && !Application.isEditor && Screen.dpi > 50) density = Screen.dpi / 160f;
            // Editor and desktop: the screen shown like a phone held sideways (about 400 dp high), so the Game view
            // shows what the phone shows.
            else density = size.y / 400f;

            // Never fewer than 320 dp of height (very wide, low screens).
            return Mathf.Max(0.5f, Mathf.Min(density, size.y / 320f));
        }

        /// <summary>Render shots: draw the panel into <paramref name="target"/> as on a phone with this dpi.</summary>
        public void BeginShot(RenderTexture target, float dpi, float safeLeft = 0)
        {
            _shotTarget = target;
            _shotDpi = dpi;
            _shotSafeLeft = Mathf.Clamp(safeLeft, 0, target.width / 4f);
            _settings.targetTexture = target;
            // A bright stand-in for the 3D world behind the menus: what does not cover it shows plainly.
            _settings.clearColor = true;
            _settings.colorClearValue = new Color(0.45f, 0.6f, 0.35f);
            ApplyScale();
        }

        public void EndShot()
        {
            _shotTarget = null;
            _settings.targetTexture = null;
            _settings.clearColor = false;
            ApplyScale();
        }

        private void OnDestroy()
        {
            if (_settings != null) Destroy(_settings);
        }
    }
}
