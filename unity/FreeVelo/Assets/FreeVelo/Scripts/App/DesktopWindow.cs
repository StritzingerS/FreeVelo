#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
using UnityEngine;

namespace FreeVelo.App
{
    /// <summary>
    /// The window on a PC. FreeVelo runs in a window that fits beside a video; Alt+Enter switches to full screen and
    /// back. Unity itself remembers size and mode from one start to the next.
    /// </summary>
    public sealed class DesktopWindow : MonoBehaviour
    {
        private const string SetUpKey = "desktopWindow";

        private FullScreenMode _mode;
        private Vector2Int _windowed;

        /// <summary>
        /// Once per PC: into a window. Needed because Unity remembers the mode of the last start, and the first Windows
        /// builds ran in full screen.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSplashScreen)]
        private static void FirstStart()
        {
            if (PlayerPrefs.GetInt(SetUpKey, 0) == 1) return;
            PlayerPrefs.SetInt(SetUpKey, 1);
            PlayerPrefs.Save();
            var size = DefaultSize();
            Screen.SetResolution(size.x, size.y, FullScreenMode.Windowed);
        }

        /// <summary>Half the screen's width (the other half is for the video), but wide enough for the usual layout.</summary>
        private static Vector2Int DefaultSize()
        {
            float screenW = Display.main.systemWidth, screenH = Display.main.systemHeight;
            float scaling = Screen.dpi > 50 ? Screen.dpi / 96f : 1f;
            float w = Mathf.Min(Mathf.Max(screenW * 0.5f, 960f * scaling), screenW * 0.9f);
            float h = Mathf.Min(w * 0.6f, screenH * 0.8f);
            return new Vector2Int(Mathf.RoundToInt(w), Mathf.RoundToInt(h));
        }

        private void Awake() => _mode = Screen.fullScreenMode;

        private void Update()
        {
            var mode = Screen.fullScreenMode;
            if (mode == FullScreenMode.Windowed)
            {
                if (_mode != FullScreenMode.Windowed)
                {
                    // Back from full screen: the size from before, not a window as large as the screen.
                    var size = _windowed.x > 0 ? _windowed : DefaultSize();
                    Screen.SetResolution(size.x, size.y, FullScreenMode.Windowed);
                }
                else if (Screen.width < Display.main.systemWidth || Screen.height < Display.main.systemHeight)
                {
                    _windowed = new Vector2Int(Screen.width, Screen.height);
                }
            }

            _mode = mode;
        }
    }
}
#endif
