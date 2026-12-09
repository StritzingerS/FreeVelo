using System;
using System.Collections.Generic;
using FreeVelo.Core.Ui;
using UnityEngine;

namespace FreeVelo.UI
{
    /// <summary>
    /// Colours of the FreeVelo interface (dark theme, orange accent), for drawings and colours set from code; the
    /// stylesheet (Resources/UI/FreeVelo.uss) has the same values as variables.
    /// </summary>
    public static class Theme
    {
        public static readonly Color Background = Hex(0x0C1015);
        public static readonly Color Surface = Hex(0x161C24);
        public static readonly Color Surface2 = Hex(0x202833);
        public static readonly Color Surface3 = Hex(0x2B3542);
        public static readonly Color Stroke = Hex(0x323D4B);
        public static readonly Color Text = Hex(0xF3F6F9);
        public static readonly Color Muted = Hex(0xB3BECA);
        public static readonly Color Faint = Hex(0x76828F);
        public static readonly Color Accent = Hex(0xFF6A2B);
        public static readonly Color AccentDark = Hex(0xD9541C);
        public static readonly Color Success = Hex(0x35C97D);
        public static readonly Color Warning = Hex(0xF5B83D);
        public static readonly Color Danger = Hex(0xFF4D5E);
        public static readonly Color Info = Hex(0x4DA3FF);
        public static readonly Color HeartRed = Hex(0xFF4D6A);

        public static Color Hex(int rgb, float alpha = 1f) => new Color(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, alpha);

        public static Color Alpha(Color c, float a) => new Color(c.r, c.g, c.b, c.a * a);
    }

    public enum ButtonKind
    {
        Primary,
        Secondary,
        Ghost,
        Danger,
    }

    /// <summary>Shared pieces of the interface: icon textures, the toast message, time formats.</summary>
    public static class Ui
    {
        private static readonly Dictionary<Icon, Texture2D> IconCache = new Dictionary<Icon, Texture2D>();
        private static string _toast;
        private static float _toastUntil;

        /// <summary>
        /// With "Enter Play Mode Options" (no domain reload) the toast of the last play session stayed: its end time
        /// was measured on that session's clock, which starts again at 0 (a finished benchmark's toast stood for
        /// minutes, 28 Nov 2026).
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetToast()
        {
            _toast = null;
            _toastUntil = 0f;
        }

        /// <summary>An icon as a white texture with alpha (tinted where it is shown), made once per icon.</summary>
        public static Texture2D IconTexture(Icon icon)
        {
            if (IconCache.TryGetValue(icon, out var tex) && tex != null) return tex;
            const int size = 96;
            var alpha = IconPainter.Render(icon, size);
            tex = new Texture2D(size, size, TextureFormat.RGBA32, true) { name = "Icon" + icon, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    // IconPainter rows go top-down, Unity textures bottom-up.
                    pixels[((size - 1 - y) * size) + x] = new Color32(255, 255, 255, (byte)(alpha[(y * size) + x] * 255));
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(true, true);
            IconCache[icon] = tex;
            return tex;
        }

        // ------------------------------------------------------------------ toast

        /// <summary>A short message at the bottom of the screen (shown by HudOverlays.cs) for a few seconds.</summary>
        public static void Toast(string text, float seconds = 4f)
        {
            _toast = text;
            _toastUntil = Time.realtimeSinceStartup + seconds;
        }

        /// <summary>The toast to show now and its opacity (it fades out over its last 0.4 s); false if there is none.</summary>
        public static bool CurrentToast(out string text, out float alpha)
        {
            text = _toast;
            alpha = Mathf.Clamp01((_toastUntil - Time.realtimeSinceStartup) / 0.4f);
            return !string.IsNullOrEmpty(_toast) && alpha > 0;
        }

        // ------------------------------------------------------------------ helpers

        public static string Clock(double seconds)
        {
            int s = Mathf.Max(0, Mathf.FloorToInt((float)seconds));
            return s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
        }

        public static string Minutes(int seconds) => seconds >= 3600 ? $"{seconds / 3600}h {seconds / 60 % 60:00}m" : $"{Math.Max(1, seconds / 60)} min";
    }
}
