using UnityEngine;
using UnityEngine.UIElements;

namespace FreeVelo.UI
{
    /// <summary>
    /// The UI Toolkit counterpart of <see cref="UiCheck"/> (editor and development builds): after a layout, finds
    /// FreeVelo elements that stick out of their parent and one-line texts that are cut without "…". Flexbox makes
    /// both rare, but a fixed width or a min-width can still cause them. Problems are logged once
    /// ("UI overflow: …"), outlined in red and listed in <see cref="UiCheck.Problems"/>.
    /// </summary>
    public static class UiLayoutCheck
    {
        private const float Tolerance = 1.5f;

        public static void Run(VisualElement root, string screen)
        {
            if (!UiCheck.Active || root == null) return;
            Walk(root, $"{screen} @ {root.layout.width:0}×{root.layout.height:0} dp");
        }

        private static void Walk(VisualElement e, string screen)
        {
            if (e.resolvedStyle.display == DisplayStyle.None || e.resolvedStyle.visibility == Visibility.Hidden) return;
            bool ours = IsOurs(e);
            bool bad = false;
            var parent = e.hierarchy.parent;

            // Sticking out of the parent: not for the scroll view's content (taller than its viewport on purpose),
            // nor for positioned parts (slider knob), nor for parts marked .fv-overhang (the ride screen's power cell).
            if (ours && parent != null && e.resolvedStyle.position == Position.Relative && !parent.ClassListContains(ScrollView.viewportUssClassName) && !e.ClassListContains("fv-overhang"))
            {
                var p = parent.worldBound;
                var r = e.worldBound;
                if (r.xMin < p.xMin - Tolerance || r.xMax > p.xMax + Tolerance || r.yMin < p.yMin - Tolerance || r.yMax > p.yMax + Tolerance)
                {
                    bad = true;
                    Report(screen, e, $"sticks out of its parent ({Describe(r)} in {Describe(p)})");
                }
            }

            // A one-line text that does not fit and is not cut with "…".
            if (ours && e is TextElement t && !string.IsNullOrEmpty(t.text) && t.resolvedStyle.whiteSpace == WhiteSpace.NoWrap && t.resolvedStyle.textOverflow != TextOverflow.Ellipsis)
            {
                var need = t.MeasureTextSize(t.text, 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined);
                if (need.x > t.contentRect.width + Tolerance)
                {
                    bad = true;
                    Report(screen, e, $"text \"{Short(t.text)}\" needs {need.x:0} dp, has {t.contentRect.width:0}");
                }
            }

            e.EnableInClassList("fv-check-bad", bad);
            for (int i = 0; i < e.hierarchy.childCount; i++) Walk(e.hierarchy[i], screen);
        }

        private static bool IsOurs(VisualElement e)
        {
            foreach (string c in e.GetClasses())
            {
                if (c.StartsWith("fv-")) return true;
            }

            return false;
        }

        private static void Report(string screen, VisualElement e, string what)
        {
            var list = new System.Collections.Generic.List<string>(e.GetClasses());
            list.Remove("fv-check-bad");
            string classes = string.Join(".", list);
            string text = e is TextElement t ? Short(t.text) : string.Empty;
            UiCheck.Report($"uitk|{screen}|{classes}|{text}", $"UI overflow on {screen}: .{classes} {what}");
        }

        private static string Short(string s) => s.Length > 40 ? s.Substring(0, 40) + "…" : s;

        private static string Describe(Rect r) => $"({r.x:0},{r.y:0} {r.width:0}×{r.height:0})";
    }
}
