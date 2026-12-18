using System.Collections.Generic;
using System.Linq;
using FreeVelo.App;
using FreeVelo.Core.Training;
using FreeVelo.Core.Ui;
using FreeVelo.Core.Workouts;
using UnityEngine;
using UnityEngine.UIElements;

namespace FreeVelo.UI
{
    /// <summary>Workouts page (UI Toolkit): templates, own workouts and FTP tests as cards in columns.</summary>
    public sealed partial class Hud
    {
        private void BuildWorkoutsPage(VisualElement page, Binder b)
        {
            page.Add(Kit.Dynamic(b, () => ((int)_workoutTab).ToString(), (box, bb) =>
            {
                var tabs = Kit.Segmented(bb, new[] { L.Get("templates"), L.Get("my_workouts"), L.Get("ftp_tests") }, () => (int)_workoutTab, i =>
                {
                    _workoutTab = (WorkoutTab)i;
                    _confirmDelete = null;
                    _confirmReset = null;
                    b.Run();
                });
                tabs.AddToClassList("fv-tabs");
                VisualElement import = null, create = null;
                if (_workoutTab == WorkoutTab.Mine)
                {
                    import = Kit.Button(L.Get("import"), WorkoutStore.PickFiles, ButtonKind.Secondary, Icon.Import);
                    create = Kit.Button(L.Get("new"), () => OpenEditor(null, false), ButtonKind.Primary, Icon.Plus);
                }

                // Tabs right after the title, the buttons pushed right: the tabs stay put when "Meine Workouts"
                // brings its buttons along.
                var head = Kit.PageHeader(L.Get("workouts"), null, import, create);
                head.AddToClassList("fv-page-head--tabs");
                head.Insert(1, tabs);
                box.Add(head);
            }));

            page.Add(Kit.Dynamic(b, WorkoutListKey, (box, bb) =>
            {
                var list = WorkoutList();
                if (list.Count == 0)
                {
                    box.Add(Kit.Empty(Icon.Import, L.Get("no_own_workouts")));
                    return;
                }

                var grid = Kit.Grid(300);
                foreach (var w in list) grid.Add(WorkoutCard(bb, w));
                box.Add(grid);
            }));
        }

        private IReadOnlyList<Workout> _ftpTests;

        private IReadOnlyList<Workout> WorkoutList()
        {
            var library = WorkoutStore.Library;
            if (_workoutTab == WorkoutTab.Library) return library.Templates;
            if (_workoutTab == WorkoutTab.Mine) return library.Workouts;
            return _ftpTests ??= new[] { FtpTests.Create(FtpTestKind.Ramp), FtpTests.Create(FtpTestKind.TwentyMinute), FtpTests.Create(FtpTestKind.TwoByEight), FtpTests.Create(FtpTestKind.RecordPowerOutput) };
        }

        /// <summary>
        /// What the cards depend on: the list, changed templates, a pending confirmation, the FTP (TSS). Each workout
        /// also by its object: saving in the editor puts a new object in the library under the same id and name, and
        /// the cards (their profile, and the workout "edit" opens) must follow it.
        /// </summary>
        private string WorkoutListKey()
        {
            var library = WorkoutStore.Library;
            var list = WorkoutList();
            return $"{_workoutTab}|{_confirmDelete}|{_confirmReset}|{AppSettings.FtpW}|{L.Stretch}|"
                + string.Join(";", list.Select(w => w.Id + "#" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(w)
                    + (_workoutTab == WorkoutTab.Library && library.IsModified(w.Id) ? "*" : "") + w.Name.Get(AppSettings.Language)));
        }

        private VisualElement WorkoutCard(Binder b, Workout w)
        {
            var library = WorkoutStore.Library;
            var card = Kit.Card(null);
            card.AddToClassList("fv-workout");

            var head = Kit.Row("fv-workout-head");
            var titles = new VisualElement { pickingMode = PickingMode.Ignore };
            titles.AddToClassList("fv-texts");
            titles.AddToClassList("fv-grow");
            titles.Add(Kit.Text(w.Name.Get(AppSettings.Language), "fv-card-title"));
            titles.Add(Kit.Text(Meta(w), "fv-hint"));
            head.Add(titles);
            bool modified = _workoutTab == WorkoutTab.Library && library.IsModified(w.Id);
            if (modified) head.Add(Kit.Chip(L.Get("modified"), Theme.Warning, Icon.Edit));
            card.Add(head);

            if (_workoutTab == WorkoutTab.Tests) card.Add(Kit.Text(w.Description?.Get(AppSettings.Language) ?? string.Empty, "fv-hint fv-gap-top-small"));

            card.Add(Kit.Canvas((p, r) => DrawWorkoutProfile(p, r, w), "fv-workout-profile"));

            var spacer = new VisualElement { pickingMode = PickingMode.Ignore };
            spacer.AddToClassList("fv-grow");
            card.Add(spacer);

            // Actions: Start on the left, the rest as icons on the right (or the one confirmation).
            var actions = Kit.Row("fv-workout-actions");
            actions.Add(Kit.Button(L.Get("start"), () => _ride.StartRide(w), ButtonKind.Primary, Icon.Play));
            var gap = new VisualElement { pickingMode = PickingMode.Ignore };
            gap.AddToClassList("fv-grow");
            actions.Add(gap);
            switch (_workoutTab)
            {
                case WorkoutTab.Library:
                    if (modified && _confirmReset == w.Id)
                    {
                        actions.Add(Kit.Button(L.Get("confirm_reset"), () => ResetTemplate(w), ButtonKind.Danger));
                        break;
                    }

                    if (modified) actions.Add(IconAction(Icon.Reset, () => _confirmReset = w.Id));
                    actions.Add(IconAction(Icon.Edit, () => OpenEditor(w, true)));
                    break;

                case WorkoutTab.Mine:
                    if (_confirmDelete == w.Id)
                    {
                        actions.Add(Kit.Button(L.Get("confirm_delete"), () =>
                        {
                            WorkoutStore.Delete(w);
                            _confirmDelete = null;
                        }, ButtonKind.Danger));
                        break;
                    }

                    actions.Add(IconAction(Icon.Edit, () => OpenEditor(w, false)));
                    actions.Add(IconAction(Icon.Share, () => WorkoutStore.Share(w)));
                    actions.Add(IconAction(Icon.Trash, () => _confirmDelete = w.Id));
                    break;
            }

            card.Add(actions);
            return card;
        }

        private static VisualElement IconAction(Icon icon, System.Action click)
        {
            var button = Kit.Button(null, null, click, icon: icon);
            button.AddToClassList("fv-gap-left-small");
            return button;
        }

        /// <summary>
        /// Workout profile in zone colours on a dark plate; <paramref name="progressS"/> ≥ 0 marks the position
        /// (the ridden part faded).
        /// </summary>
        private void DrawWorkoutProfile(Painter2D p, Rect r, Workout w, double progressS = -1)
        {
            var info = Info(w);
            int ftp = info.Ftp;
            float total = Mathf.Max(1, w.TotalDurationS);
            var inner = new Rect(r.x + 6, r.y + 6, r.width - 12, r.height - 12);
            const float maxPct = 1.6f;
            foreach (var seg in info.Segments)
            {
                float x0 = inner.x + (inner.width * seg.StartS / total);
                float width = inner.width * seg.DurationS / total;
                int steps = seg.Block is RampBlock ? Mathf.Max(1, Mathf.CeilToInt(width / 3)) : 1;
                for (int s = 0; s < steps; s++)
                {
                    double? watts = seg.BaseTargetW(seg.DurationS * (s + 0.5) / steps, ftp);
                    float pct = watts.HasValue ? (float)(watts.Value / ftp) : 0.75f;
                    float h = Mathf.Clamp(pct / maxPct, 0.06f, 1f) * inner.height;
                    var col = watts.HasValue ? ZoneColor(watts.Value, ftp) : Theme.Faint;
                    bool past = progressS >= 0 && seg.StartS + (seg.DurationS * (s + 1f) / steps) <= progressS;
                    float sw = width / steps;
                    Kit.FillRect(p, new Rect(x0 + (s * sw), inner.yMax - h, Mathf.Max(1, sw + (steps == 1 ? -1 : 0.5f)), h), Theme.Alpha(col, past ? 0.45f : 1f));
                }
            }

            if (progressS >= 0)
            {
                float px = inner.x + (inner.width * (float)(progressS / total));
                Kit.FillRect(p, new Rect(px - 1.5f, r.y + 2, 3, r.height - 4), Theme.Text);
            }
        }
    }
}
