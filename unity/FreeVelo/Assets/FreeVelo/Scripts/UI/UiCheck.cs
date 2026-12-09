using System.Collections.Generic;
using UnityEngine;

namespace FreeVelo.UI
{
    /// <summary>
    /// The list of UI layout problems found while the app runs, in the editor and in development builds only (the
    /// checks themselves are in <see cref="UiLayoutCheck"/>): each is logged once and kept in <see cref="Problems"/>
    /// for the render-shot tooling. Until 9 Dec 2026 this also checked the IMGUI screens for overlapping rectangles.
    /// </summary>
    public static class UiCheck
    {
        private static readonly HashSet<string> Reported = new HashSet<string>();

        /// <summary>Problems found so far (for tooling), newest last.</summary>
        public static readonly List<string> Problems = new List<string>();

        public static bool Active => Application.isEditor || Debug.isDebugBuild;

        /// <summary>A problem; logged once per <paramref name="key"/>.</summary>
        public static void Report(string key, string what)
        {
            if (!Reported.Add(key)) return;
            Problems.Add(what);
            Debug.LogWarning(what);
        }
    }
}
