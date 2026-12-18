using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FreeVelo.App;
using FreeVelo.Core.History;
using FreeVelo.Core.Plans;
using FreeVelo.Core.Training;
using FreeVelo.Core.Ui;
using FreeVelo.Core.World.Gen;
using FreeVelo.Net;
using UnityEngine;
using UnityEngine.UIElements;

namespace FreeVelo.UI
{
    /// <summary>
    /// Training page on UI Toolkit: the plan (choose, follow, adapt) and the history (fitness, calendar, volume,
    /// power curve, FTP, climbs, rides); and the detail of one ride.
    /// </summary>
    public sealed partial class Hud
    {
        private void BuildTrainingPage(VisualElement page, Binder b)
        {
            var tabs = Kit.Segmented(b, new[] { L.Get("plan"), L.Get("history") }, () => _trainingTab, i =>
            {
                _trainingTab = i;
                b.Run();
            });
            tabs.AddToClassList("fv-tabs");
            page.Add(Kit.PageHeader(L.Get("training"), null, tabs));

            page.Add(Kit.Dynamic(b, TrainingKey, (box, bb) =>
            {
                if (_trainingTab == 1) BuildHistory(box, bb);
                else if (PlanStore.Plan == null || PlanStore.Plan.IsFinished(DateTime.Now)) BuildPlanChooser(box, bb);
                else BuildPlan(box, bb);
            }));
        }

        /// <summary>What the training page's structure depends on (values in between just update).</summary>
        private string TrainingKey()
        {
            var plan = PlanStore.Plan;
            string planKey = plan == null ? "none" : $"{plan.templateId}|{plan.Start:yyyyMMdd}|{plan.weeks}|{string.Join(",", plan.weekdays)}|{plan.sessions.Count}|{plan.sessions.Count(s => s.Status != SessionStatus.Planned)}|{plan.IsFinished(DateTime.Now)}";
            return _trainingTab == 1
                ? $"h|{HistoryStore.Rides.Count}|{HistoryStore.Importing}|{_calendarMonth:yyyyMM}|{HistoryStore.Data.ftpHistory.Count}|{DateTime.Now.Date:yyyyMMdd}|{L.Stretch}"
                : $"p|{planKey}|{_planTemplate}|{_editingDays}|{DateTime.Now.Date:yyyyMMdd}|{L.Stretch}";
        }

        // ------------------------------------------------------------------ plan: choose

        private void BuildPlanChooser(VisualElement page, Binder b)
        {
            var chosen = PlanTemplates.Find(_planTemplate) ?? PlanTemplates.All[0];
            if (!_planDaysSet) UseRecommendedDays(chosen);

            // A test at the start when the last FTP test is too old (or there was none), at the end in build blocks.
            var lastTest = TrainingLoad.LastFtpTest(HistoryStore.Data.ftpHistory);
            bool startTest = PlanTemplates.NeedsStartTest(lastTest, DateTime.Now);
            bool showTests = chosen.EndsWithTest || startTest;

            if (PlanStore.Plan != null) page.Add(Kit.Text(L.Get("plan_finished"), "fv-body fv-gap-top-small").WithColor(Theme.Success));

            // The four plans as 2 × 2 (one column only when really narrow).
            var grid = Kit.Grid(240, 16, 2);
            foreach (var t in PlanTemplates.All)
            {
                var template = t;
                var card = Kit.Card(null);
                card.AddToClassList("fv-choice");
                card.EnableInClassList("fv-choice--selected", t.Id == _planTemplate);
                card.Add(Kit.Text(t.Name.Get(AppSettings.Language), "fv-card-title"));
                card.Add(Kit.Text(t.Description.Get(AppSettings.Language), "fv-hint fv-gap-top-small"));
                var spacer = new VisualElement { pickingMode = PickingMode.Ignore };
                spacer.AddToClassList("fv-grow");
                card.Add(spacer);
                card.Add(Kit.Text($"{t.MinWeeks}–{t.MaxWeeks} {L.Get("weeks")} · {string.Format(L.Get("days_per_week"), t.RecommendedDays)}", "fv-label fv-gap-top-small"));
                card.AddManipulator(new Clickable(() =>
                {
                    if (_planTemplate != template.Id) UseRecommendedDays(template);
                    _planTemplate = template.Id;
                    _planWeeks = Mathf.Clamp(_planWeeks, template.MinWeeks, template.MaxWeeks);
                }));
                grid.Add(card);
            }

            page.Add(grid);

            var setup = Kit.Card(null);
            setup.Add(Kit.Field(L.Get("weeks"), Kit.Stepper(b, () => _planWeeks, v => _planWeeks = v, null, 1, 1, chosen.MinWeeks, chosen.MaxWeeks)));
            setup.Add(Kit.Field(L.Get("training_days"), DayToggles(b, _planDays)));

            // How many days this plan works best with, and why (a warning when the chosen days are outside the range).
            var advice = Kit.Text(b, () =>
            {
                string range = chosen.MinRecommendedDays == chosen.MaxRecommendedDays ? "" : $" ({chosen.MinRecommendedDays}–{chosen.MaxRecommendedDays})";
                bool ok = chosen.IsRecommendedDays(_planDays.Count);
                return string.Format(L.Get(ok ? "plan_days_recommended" : "plan_days_off"), chosen.RecommendedDays, range) + " " + chosen.DaysReason.Get(AppSettings.Language);
            }, "fv-hint fv-gap-top-small");
            b.Add(() => advice.EnableInClassList("fv-warning", !chosen.IsRecommendedDays(_planDays.Count)));
            setup.Add(advice);

            if (showTests)
            {
                // Which FTP test the plan uses (start and/or end), with a recommendation for each.
                setup.Add(Kit.Field(L.Get("plan_test"), Kit.Segmented(b, new[] { L.Get("test_20min"), L.Get("test_ramp"), L.Get("test_2x8"), L.Get("test_rpo") }, () => _planTest, i => _planTest = i)));
                setup.Add(Kit.Text(b, () => L.Get(_planTest == 0 ? "test_hint_20min" : _planTest == 1 ? "test_hint_ramp" : _planTest == 2 ? "test_hint_2x8" : "test_hint_rpo"), "fv-hint fv-gap-top-small"));
                if (startTest)
                {
                    string why = lastTest.HasValue
                        ? string.Format(L.Get("plan_start_test_old"), (int)((DateTime.Now - lastTest.Value).TotalDays / 7))
                        : L.Get("plan_start_test_none");
                    setup.Add(Kit.Text(why, "fv-hint fv-accent fv-gap-top-small"));
                }
            }

            setup.Add(Kit.Divider());
            bool Valid() => _planDays.Count >= PlanTemplates.MinSessions && _planDays.Count <= PlanTemplates.MaxSessions;
            var summary = Kit.Text(b, () => Valid() ? string.Format(L.Get("plan_summary"), _planWeeks, _planDays.Count) : L.Get("plan_days_hint"), "fv-hint fv-gap-top");
            b.Add(() => summary.EnableInClassList("fv-warning", !Valid()));
            setup.Add(summary);
            setup.Add(Kit.Actions(Kit.Button(b, () => L.Get("plan_start"), () =>
            {
                PlanStore.Start(chosen, _planWeeks, _planDays, PlanTests[_planTest], startTest);
                PlanStore.UpdateForToday();
            }, () => ButtonKind.Primary, Icon.Play, Valid)));
            setup.AddToClassList("fv-gap-top");
            page.Add(setup);
        }

        /// <summary>Seven day buttons Monday → Sunday that toggle the set.</summary>
        private static VisualElement DayToggles(Binder b, HashSet<DayOfWeek> days)
        {
            var row = new VisualElement();
            row.AddToClassList("fv-days");
            foreach (var d in MondayFirst)
            {
                var day = d;
                var button = new VisualElement();
                button.AddToClassList("fv-day");
                button.Add(Kit.Text(DayShort(day), "fv-body fv-strong fv-one-line"));
                button.AddManipulator(new Clickable(() =>
                {
                    if (!days.Remove(day)) days.Add(day);
                    b.Run();
                }));
                b.Add(() => button.EnableInClassList("fv-day--on", days.Contains(day)));
                row.Add(button);
            }

            return row;
        }

        // ------------------------------------------------------------------ plan: running

        private void BuildPlan(VisualElement page, Binder b)
        {
            var plan = PlanStore.Plan;
            var template = PlanTemplates.Find(plan.templateId);
            var today = DateTime.Now.Date;
            int week = Mathf.Clamp((int)((today - plan.Start).TotalDays / 7), 0, plan.weeks - 1);

            // Head: plan, week and progress; the next session beside it.
            var head = Kit.Card(null);
            var row = new VisualElement();
            row.AddToClassList("fv-plan-head");
            var texts = new VisualElement { pickingMode = PickingMode.Ignore };
            texts.AddToClassList("fv-texts");
            texts.Add(Kit.Overline(template?.Name.Get(AppSettings.Language) ?? plan.templateId));
            texts.Add(Kit.Text(string.Format(L.Get("plan_week"), week + 1, plan.weeks), "fv-title"));
            int done = plan.sessions.Count(s => s.Status == SessionStatus.Done);
            int total = plan.sessions.Count;
            var progress = Kit.Progress(b, () => done / (float)Mathf.Max(1, total), Theme.Success);
            progress.AddToClassList("fv-gap-top");
            texts.Add(progress);
            texts.Add(Kit.Text(string.Format(L.Get("plan_progress"), done, total), "fv-hint fv-gap-top-small"));
            row.Add(texts);

            var next = plan.Next(today);
            var panel = new VisualElement();
            panel.AddToClassList("fv-next");
            if (next != null)
            {
                var workout = PlanStore.WorkoutOf(next);
                bool isToday = next.Date == today;
                var when = Kit.Overline(isToday ? L.Get("today") : DayLabel(next.Date));
                if (!isToday) when.style.color = Theme.Muted;
                panel.Add(when);
                panel.Add(Kit.Text(workout?.Name.Get(AppSettings.Language) ?? next.workoutId, "fv-card-title fv-gap-top-small"));
                var chips = new VisualElement { pickingMode = PickingMode.Ignore };
                chips.AddToClassList("fv-chips");
                chips.Add(Kit.Chip(KindName(next.Kind), KindColor(next.Kind)));
                if (next.adjustPercent != 0) chips.Add(Kit.Chip($"{next.adjustPercent:+0;-0} %", next.adjustPercent > 0 ? Theme.Warning : Theme.Info));
                if (next.note.Length > 0) chips.Add(Kit.Chip(L.Get("note_" + next.note), Theme.Muted));
                panel.Add(chips);
                if (workout != null)
                {
                    panel.Add(Kit.Actions(Kit.Button(L.Get("start"), () => _ride.StartRide(workout, next.Intensity), isToday ? ButtonKind.Primary : ButtonKind.Secondary, Icon.Play)));
                }
            }
            else
            {
                panel.Add(Kit.Text(L.Get("plan_nothing_left"), "fv-body fv-muted"));
            }

            row.Add(panel);
            head.Add(row);
            page.Add(head);

            // This week and next week
            for (int wk = 0; wk < 2 && week + wk < plan.weeks; wk++) page.Add(PlanWeek(plan, plan.Start.AddDays(7 * (week + wk)), week + wk, today));

            // Training days / end plan
            if (_editingDays)
            {
                var card = Kit.Card(L.Get("training_days"), Icon.Edit);
                card.Add(DayToggles(b, _planDays));
                card.Add(Kit.Text(L.Get("plan_days_regenerate"), "fv-hint fv-gap-top-small"));
                bool Valid() => _planDays.Count >= PlanTemplates.MinSessions && _planDays.Count <= PlanTemplates.MaxSessions;
                card.Add(Kit.Actions(
                    Kit.Button(L.Get("cancel"), () => _editingDays = false),
                    Kit.Button(b, () => L.Get("apply"), () =>
                    {
                        PlanStore.ChangeDays(_planDays);
                        _editingDays = false;
                    }, () => ButtonKind.Primary, Icon.Check, Valid)));
                page.Add(card);
            }
            else
            {
                page.Add(Kit.Actions(
                    Kit.Button(L.Get("change_days"), () =>
                    {
                        _planDays.Clear();
                        foreach (int d in plan.weekdays) _planDays.Add((DayOfWeek)d);
                        _editingDays = true;
                    }, ButtonKind.Secondary, Icon.Edit),
                    Kit.Button(b, () => _confirmStopPlan ? L.Get("confirm_stop_plan") : L.Get("stop_plan"), () =>
                    {
                        if (_confirmStopPlan) PlanStore.Stop();
                        _confirmStopPlan = !_confirmStopPlan;
                    }, () => _confirmStopPlan ? ButtonKind.Danger : ButtonKind.Ghost, Icon.Trash)));
            }
        }

        private VisualElement PlanWeek(TrainingPlan plan, DateTime monday, int week, DateTime today)
        {
            var box = new VisualElement();
            var template = PlanTemplates.Find(plan.templateId);
            bool recoveryWeek = template != null && PlanTemplates.IsRecoveryWeek(template, week, plan.weeks);
            box.Add(Section(string.Format(L.Get("week_n"), week + 1) + (recoveryWeek ? " · " + L.Get("recovery_week") : "")));
            var row = new VisualElement();
            row.AddToClassList("fv-week");
            for (int i = 0; i < 7; i++)
            {
                var day = monday.AddDays(i);
                var session = plan.On(day).FirstOrDefault();
                var cell = new VisualElement { pickingMode = PickingMode.Ignore };
                cell.AddToClassList("fv-week-day");
                cell.EnableInClassList("fv-week-day--empty", session == null);
                cell.EnableInClassList("fv-week-day--today", day == today);
                var label = Kit.Text($"{DayShort(day.DayOfWeek)} {day:dd.MM.}", "fv-hint fv-one-line");
                if (day == today) label.style.color = Theme.Accent;
                cell.Add(label);
                if (session != null)
                {
                    var s = new VisualElement { pickingMode = PickingMode.Ignore };
                    s.AddToClassList("fv-session");
                    var bar = new VisualElement { pickingMode = PickingMode.Ignore };
                    bar.AddToClassList("fv-session-bar");
                    bar.style.backgroundColor = KindColor(session.Kind);
                    s.Add(bar);
                    var workout = PlanStore.WorkoutOf(session);
                    var name = Kit.Text(workout?.Name.Get(AppSettings.Language) ?? session.workoutId, "fv-body");
                    if (session.Status == SessionStatus.Missed) name.style.color = Theme.Faint;
                    s.Add(name);
                    cell.Add(s);
                    string mark = session.Status == SessionStatus.Done ? "✓" : session.Status == SessionStatus.Missed ? "✕" : session.adjustPercent != 0 ? $"{session.adjustPercent:+0;-0} %" : null;
                    if (mark != null)
                    {
                        var m = Kit.Text(mark, "fv-hint");
                        if (session.Status == SessionStatus.Done) m.style.color = Theme.Success;
                        m.style.alignSelf = Align.FlexEnd;
                        cell.Add(m);
                    }
                }

                row.Add(cell);
            }

            box.Add(row);
            return box;
        }

        // ------------------------------------------------------------------ history

        private void BuildHistory(VisualElement page, Binder b)
        {
            var rides = HistoryStore.Rides;
            var today = DateTime.Now.Date;
            if (rides.Count == 0)
            {
                page.Add(Kit.Empty(Icon.Heart, HistoryStore.Importing ? L.Get("history_importing") : L.Get("history_empty")));
                return;
            }

            // Fitness (CTL / ATL / TSB), last 90 days
            var fitness = TrainingLoad.Fitness(rides, today);
            var fit = Kit.Card(L.Get("fitness"), Icon.Heart);
            if (fitness.Count > 0)
            {
                var last = fitness[fitness.Count - 1];
                var legend = new VisualElement { pickingMode = PickingMode.Ignore };
                legend.AddToClassList("fv-legend");
                legend.Add(LegendItem(L.Get("fitness_ctl"), last.Ctl, CtlColor));
                legend.Add(LegendItem(L.Get("fatigue"), last.Atl, AtlColor));
                legend.Add(LegendItem(L.Get("form"), last.Tsb, last.Tsb >= 0 ? Theme.Success : Theme.Warning));
                fit.Add(legend);
                var days = fitness.Skip(Math.Max(0, fitness.Count - 90)).ToList();
                fit.Add(Kit.Canvas((p, r) => DrawFitnessChart(p, r, days), "fv-chart fv-chart--tall"));
            }

            page.Add(fit);
            page.Add(CalendarCard(b));

            // Weekly volume (12 weeks)
            var weeks = TrainingLoad.Weekly(rides, today, 12);
            var vol = Kit.Card(L.Get("weekly_volume"), Icon.Timer);
            vol.Add(Kit.Columns(null, weeks.Count, i => weeks[i].Seconds > 0 ? $"{weeks[i].Seconds / 3600.0:0.#} h" : "", "fv-axis-value"));
            vol.Add(Kit.Canvas((p, r) => DrawWeekBars(p, r, weeks), "fv-chart"));
            vol.Add(Kit.Columns(null, weeks.Count, i => weeks[i].Monday.ToString("dd.MM.")));
            page.Add(vol);

            // Power curve (90 days vs. all time) and FTP history
            var pair = Kit.Grid(300);
            var recent = TrainingLoad.BestPowerCurve(rides.Where(r => r.StartUtc >= DateTime.UtcNow.AddDays(-90)));
            var allTime = TrainingLoad.BestPowerCurve(rides);
            var durations = RideAnalysis.CurveDurations;
            var curve = Kit.Card(L.Get("power_curve"), Icon.Bolt);
            curve.Add(Kit.Columns(null, durations.Length, i => recent[i] > 0 ? recent[i].ToString() : "", "fv-axis-value"));
            curve.Add(Kit.Canvas((p, r) => DrawCurveBars(p, r, recent, allTime), "fv-chart"));
            curve.Add(Kit.Columns(null, durations.Length, i => durations[i] < 60 ? $"{durations[i]}s" : $"{durations[i] / 60}m"));
            pair.Add(curve);

            var ftpCard = Kit.Card(L.Get("ftp_history"), Icon.Target);
            foreach (var f in HistoryStore.Data.ftpHistory.AsEnumerable().Reverse().Take(5))
            {
                var line = Kit.Row("fv-gap-top-small");
                line.Add(Kit.Text(DateTimeOffset.FromUnixTimeSeconds(f.timeUtc).LocalDateTime.ToString("dd.MM.yyyy"), "fv-body fv-muted fv-grow"));
                line.Add(Kit.Text($"{f.ftpW} W", "fv-body fv-strong"));
                if (f.source == "test") line.Add(Kit.Chip(L.Get("ftp_test_short"), Theme.Accent).WithMarginLeft(8));
                ftpCard.Add(line);
            }

            pair.Add(ftpCard);
            page.Add(pair);

            // Legendary climbs: best times
            var records = ClimbRecords();
            if (records.Count > 0)
            {
                var climbs = Kit.Card(L.Get("climbs"), Icon.Timer);
                climbs.AddToClassList("fv-gap-top");
                var cols = Kit.Grid(200);
                foreach (string id in ClimbIds)
                {
                    var data = ClimbData.Load(id);
                    var col = new VisualElement { pickingMode = PickingMode.Ignore };
                    col.Add(Kit.Text(data.Name, "fv-body fv-one-line"));
                    col.Add(records.TryGetValue(data.Id, out var rec)
                        ? Kit.Text($"{Ui.Clock(rec.BestS)} <size=60%><color=#B3BECA>{string.Format(L.Get("ascents"), rec.Count)}</color></size>", "fv-value")
                        : Kit.Text(L.Get("no_ascent_yet"), "fv-body fv-muted"));
                    cols.Add(col);
                }

                climbs.Add(cols);
                page.Add(climbs);
            }

            // Rides
            page.Add(Section(string.Format(L.Get("rides_count"), rides.Count), HistoryStore.Importing ? Kit.Text(L.Get("history_importing"), "fv-hint") : null));
            foreach (var r in rides.Reverse().Take(30)) page.Add(RideRow(b, r));
        }

        private static VisualElement LegendItem(string label, double value, Color color)
        {
            var item = new VisualElement { pickingMode = PickingMode.Ignore };
            item.AddToClassList("fv-legend-item");
            var dot = new VisualElement { pickingMode = PickingMode.Ignore };
            dot.AddToClassList("fv-dot");
            dot.style.backgroundColor = color;
            item.Add(dot);
            item.Add(Kit.Text($"{label} <b>{value:0}</b>", "fv-body"));
            return item;
        }

        /// <summary>One ride: when, title, numbers; tap opens the detail; Strava / share / save on the right.</summary>
        private VisualElement RideRow(Binder b, RideRecord r)
        {
            var row = new VisualElement();
            row.AddToClassList("fv-ride");
            var when = r.StartUtc.ToLocalTime();
            var whenBox = new VisualElement { pickingMode = PickingMode.Ignore };
            whenBox.AddToClassList("fv-ride-when");
            whenBox.Add(Kit.Text(when.ToString("ddd dd.MM.yy"), "fv-label fv-one-line"));
            whenBox.Add(Kit.Text(when.ToString("HH:mm"), "fv-hint"));
            row.Add(whenBox);
            row.Add(Kit.Text(r.title, "fv-body fv-strong fv-one-line fv-ride-title"));

            var stats = new VisualElement { pickingMode = PickingMode.Ignore };
            stats.AddToClassList("fv-ride-stats");
            stats.Add(Kit.Text(Ui.Clock(r.durationS), "fv-text"));
            stats.Add(Kit.Text(r.normalizedPowerW > 0 ? $"{r.normalizedPowerW} W NP" : "–", "fv-text"));
            stats.Add(Kit.Text($"{r.tss:0} TSS", "fv-text"));
            stats.Add(Kit.Text(r.distanceM > 0 ? $"{r.distanceM / 1000:0.0} km" : "–", "fv-text"));
            row.Add(stats);

            // Actions on the FIT file: Strava, share, Downloads (as long as the file is on the phone)
            string fitPath = Path.Combine(HistoryStore.RidesFolder, r.id);
            if (File.Exists(fitPath)) row.Add(FileActionsRow(b, fitPath, r.title, ButtonKind.Ghost));

            row.AddManipulator(new Clickable(() => OpenRideDetail(r)));
            return row;
        }

        /// <summary>Strava (view or upload), share and save of a FIT file, as icon buttons.</summary>
        private VisualElement FileActionsRow(Binder b, string fitPath, string name, ButtonKind kind)
        {
            var actions = new VisualElement();
            actions.AddToClassList("fv-ride-actions");
            actions.Add(Kit.Dynamic(b, () => StravaKey(fitPath), (box, _) =>
            {
                var strava = StravaRideAction(fitPath, name, kind);
                if (strava != null) box.Add(strava);
            }));
            actions.Add(Kit.Button(null, null, () => Ui.Toast(FileActions.Share(fitPath, L.Get("share"))), () => kind, Icon.Share));
            actions.Add(Kit.Button(null, null, () => Ui.Toast(FileActions.SaveToDownloads(fitPath)), () => kind, Icon.Download));
            return actions;
        }

        private string StravaKey(string fitPath)
        {
            var item = _strava?.Status(fitPath);
            return $"{_strava != null && _strava.Connected}|{item?.Status}|{item?.activityId}";
        }

        /// <summary>A saved ride's Strava button: view the activity, or upload it; null when there is none.</summary>
        private VisualElement StravaRideAction(string fitPath, string name, ButtonKind kind)
        {
            if (_strava == null) return null;
            var item = _strava.Status(fitPath);
            if (item != null && item.Status == FreeVelo.Shared.Strava.StravaItemStatus.Done && item.activityId > 0)
            {
                long id = item.activityId;
                return Kit.Button(null, null, () => StravaService.OpenActivity(id), () => kind, Icon.Check);
            }

            if (!_strava.Connected) return null;
            bool busy = item != null && (item.Status == FreeVelo.Shared.Strava.StravaItemStatus.Waiting || item.Status == FreeVelo.Shared.Strava.StravaItemStatus.Processing);
            return Kit.Button(null, null, () =>
            {
                _strava.Upload(fitPath, name);
                Ui.Toast(L.Get("strava_uploading"));
            }, () => kind, Icon.Import, () => !busy);
        }

        // ------------------------------------------------------------------ charts

        /// <summary>CTL as filled area, ATL as a line, TSB as bars around a zero line (separate scale, lower third).</summary>
        private static void DrawFitnessChart(Painter2D p, Rect r, List<FitnessDay> days)
        {
            if (days.Count == 0) return;
            double max = Math.Max(20, days.Max(d => Math.Max(d.Ctl, d.Atl)));
            double tsbRange = Math.Max(20, days.Max(d => Math.Abs(d.Tsb)));
            float colW = r.width / days.Count;
            float tsbH = r.height * 0.3f;
            float mainH = r.height - tsbH - 8;
            float zero = r.yMax - (tsbH / 2f);
            Kit.FillRect(p, new Rect(r.x, zero, r.width, 1), Theme.Stroke);
            var atl = new List<Vector2>(days.Count);
            for (int i = 0; i < days.Count; i++)
            {
                var d = days[i];
                float x = r.x + (i * colW);
                float ctlH = (float)(d.Ctl / max) * mainH;
                Kit.FillRect(p, new Rect(x, r.y + mainH - ctlH, Mathf.Max(1, colW + 0.3f), ctlH), Theme.Alpha(CtlColor, 0.45f));
                atl.Add(new Vector2(x + (colW / 2), r.y + mainH - ((float)(d.Atl / max) * mainH)));
                float tsb = (float)(d.Tsb / tsbRange) * (tsbH / 2f);
                var col = d.Tsb >= 0 ? Theme.Alpha(Theme.Success, 0.8f) : Theme.Alpha(Theme.Warning, 0.8f);
                Kit.FillRect(p, tsb >= 0 ? new Rect(x, zero - tsb, Mathf.Max(1, colW - 0.5f), tsb) : new Rect(x, zero, Mathf.Max(1, colW - 0.5f), -tsb), col);
            }

            Kit.Polyline(p, atl, AtlColor, 2.5f);
        }

        private static void DrawWeekBars(Painter2D p, Rect r, List<WeekVolume> weeks)
        {
            double maxH = Math.Max(1, weeks.Max(w => w.Seconds / 3600.0));
            float bw = r.width / weeks.Count;
            for (int i = 0; i < weeks.Count; i++)
            {
                float h = (float)(weeks[i].Seconds / 3600.0 / maxH) * r.height;
                Kit.FillRect(p, new Rect(r.x + (i * bw) + 4, r.yMax - h, bw - 8, h), i == weeks.Count - 1 ? Theme.Accent : Theme.Alpha(Theme.Accent, 0.55f));
            }
        }

        private static void DrawCurveBars(Painter2D p, Rect r, int[] recent, int[] allTime)
        {
            int max = Math.Max(1, allTime.DefaultIfEmpty(0).Max());
            float bw = r.width / Math.Max(1, allTime.Length);
            for (int i = 0; i < allTime.Length; i++)
            {
                float hAll = allTime[i] / (float)max * r.height;
                float hRecent = recent[i] / (float)max * r.height;
                float x = r.x + (i * bw) + 3;
                Kit.FillRect(p, new Rect(x, r.yMax - hAll, bw - 6, hAll), Theme.Alpha(Theme.Accent, 0.25f));
                Kit.FillRect(p, new Rect(x, r.yMax - hRecent, bw - 6, hRecent), Theme.Accent);
            }
        }

        // ------------------------------------------------------------------ calendar

        /// <summary>A month with the rides (TSS) and the plan's sessions; tap a ride day for its detail.</summary>
        private VisualElement CalendarCard(Binder b)
        {
            var month = _calendarMonth;
            string title = month.ToString("MMMM yyyy", AppSettings.Language == "de" ? new System.Globalization.CultureInfo("de-DE") : System.Globalization.CultureInfo.InvariantCulture);
            var card = Kit.Card(title, Icon.Timer);
            var head = card[0];
            head.Add(Kit.Button(null, null, () => _calendarMonth = month.AddMonths(-1), () => ButtonKind.Ghost, Icon.ChevronLeft));
            head.Add(Kit.Button(null, null, () => _calendarMonth = month.AddMonths(1), () => ButtonKind.Ghost, Icon.ChevronRight));

            var names = new VisualElement { pickingMode = PickingMode.Ignore };
            names.AddToClassList("fv-calendar-row");
            foreach (var d in MondayFirst) names.Add(Kit.Text(DayShort(d).ToUpperInvariant(), "fv-axis"));
            card.Add(names);

            var first = TrainingLoad.Monday(month);
            var today = DateTime.Now.Date;
            var rides = HistoryStore.Rides;
            var plan = PlanStore.Plan;
            for (int w = 0; w < 6; w++)
            {
                var row = new VisualElement();
                row.AddToClassList("fv-calendar-row");
                for (int i = 0; i < 7; i++)
                {
                    var day = first.AddDays((w * 7) + i);
                    var cell = new VisualElement();
                    cell.AddToClassList("fv-calendar-day");
                    cell.EnableInClassList("fv-calendar-day--other", day.Month != month.Month);
                    cell.EnableInClassList("fv-calendar-day--today", day == today);
                    var number = Kit.Text(day.Day.ToString(), "fv-hint");
                    if (day.Month == month.Month) number.style.color = Theme.Text;
                    cell.Add(number);

                    var session = plan?.On(day).FirstOrDefault();
                    if (session != null)
                    {
                        var dot = new VisualElement { pickingMode = PickingMode.Ignore };
                        dot.AddToClassList("fv-calendar-dot");
                        dot.style.backgroundColor = session.Status == SessionStatus.Missed ? Theme.Faint : KindColor(session.Kind);
                        cell.Add(dot);
                    }

                    var dayRides = rides.Where(x => x.StartUtc.ToLocalTime().Date == day).ToList();
                    if (dayRides.Count > 0)
                    {
                        double tss = dayRides.Sum(x => x.tss);
                        var chip = new VisualElement { pickingMode = PickingMode.Ignore };
                        chip.AddToClassList("fv-calendar-tss");
                        chip.style.backgroundColor = Theme.Alpha(Theme.Accent, Mathf.Clamp01(0.3f + ((float)tss / 150f)));
                        chip.Add(Kit.Text(dayRides.Count > 1 ? $"{tss:0} · {dayRides.Count}×" : $"{tss:0}", "fv-text"));
                        cell.Add(chip);
                        var best = dayRides.OrderByDescending(x => x.tss).First();
                        cell.AddManipulator(new Clickable(() => OpenRideDetail(best)));
                    }

                    row.Add(cell);
                }

                card.Add(row);
            }

            return card;
        }

        // ------------------------------------------------------------------ ride detail

        private void BuildRideDetailPage(VisualElement page, Binder b)
        {
            var r = _detailRide;
            if (r == null)
            {
                Navigate(Page.Training);
                return;
            }

            var when = r.StartUtc.ToLocalTime();
            var back = Kit.Button(null, null, () => Navigate(Page.Training), () => ButtonKind.Secondary, Icon.ChevronLeft);
            string fit = Path.Combine(HistoryStore.RidesFolder, r.id);
            VisualElement actions = null;
            if (r.stravaId != 0)
            {
                // Imported from Strava: it is there already.
                long id = r.stravaId;
                actions = Kit.Button(null, null, () => StravaService.OpenActivity(id), () => ButtonKind.Secondary, Icon.Share);
            }
            else if (File.Exists(fit))
            {
                actions = FileActionsRow(b, fit, r.title, ButtonKind.Secondary);
            }

            var head = Kit.PageHeader(r.title, when.ToString("dddd, dd.MM.yyyy · HH:mm") + (r.groupRide ? " · " + L.Get("group") : "") + ClimbsText(r), actions);
            back.style.marginRight = 12;
            head.Insert(0, back);
            page.Add(head);

            // Tiles
            var tiles = Kit.Grid(150, 12);
            foreach (var (label, value) in new (string, string)[]
            {
                (L.Get("time"), Ui.Clock(r.durationS)),
                (L.Get("distance"), r.distanceM > 0 ? $"{r.distanceM / 1000:0.0} km" : "–"),
                (L.Get("avg_power"), $"{r.avgPowerW} W"),
                ("NP", $"{r.normalizedPowerW} W"),
                ("IF · TSS", $"{r.intensityFactor:0.00} · {r.tss:0}"),
                (L.Get("heart_rate"), r.avgHeartRate > 0 ? $"{r.avgHeartRate} / {r.maxHeartRate}" : "–"),
                (L.Get("cadence"), r.avgCadence > 0 ? $"{r.avgCadence} rpm" : "–"),
                ("kJ · " + L.Get("ascent"), $"{r.kj:0} · {r.ascentM:0} m"),
            })
            {
                var tile = Kit.Card(null);
                tile.AddToClassList("fv-stat-tile");
                tile.Add(Kit.Overline(label));
                tile.Add(Kit.Text(value, "fv-value fv-one-line"));
                tiles.Add(tile);
            }

            page.Add(tiles);

            // The FIT file is read in the background: the rest once it is there.
            page.Add(Kit.Dynamic(b, () => _detailTask == null ? "none" : _detailTask.IsCompleted ? "done" : "loading", (box, bb) =>
            {
                var detail = _detailTask != null && _detailTask.IsCompleted && !_detailTask.IsFaulted ? _detailTask.Result : null;
                var graph = Kit.Card(L.Get("power") + (detail != null && detail.HasHeartRate ? " · " + L.Get("heart_rate") : ""), Icon.Bolt);
                graph.AddToClassList("fv-gap-top");
                box.Add(graph);
                if (detail == null)
                {
                    bool missing = _detailTask != null && _detailTask.IsCompleted;
                    graph.Add(Kit.Text(missing ? L.Get("detail_no_file") : L.Get("loading"), "fv-body fv-muted"));
                    return;
                }

                double maxP = detail.Graph.Count > 0 ? Math.Max(100, detail.Graph.Max(p => p.PowerW)) : 100;
                graph.Add(Kit.Text($"{maxP:0} W", "fv-hint"));
                graph.Add(Kit.Canvas((p, rect) => DrawRideGraph(p, rect, detail), "fv-chart fv-chart--tall"));
                double total = detail.Graph.Count > 0 ? detail.Graph[detail.Graph.Count - 1].TimeS : 0;
                graph.Add(Kit.Columns(null, 5, k => Ui.Clock(total * k / 4)));

                // Time in zones (power | heart rate)
                var zones = Kit.Grid(300);
                var pz = Kit.Card(L.Get("time_in_zones"), Icon.Bolt);
                int sum = Math.Max(1, detail.TimeInPowerZones.Values.Sum());
                foreach (var z in AppSettings.Zones.Zones)
                {
                    detail.TimeInPowerZones.TryGetValue(z.Number, out int secs);
                    pz.Add(ZoneBar($"Z{z.Number}", secs, sum, z.ColorHex));
                }

                zones.Add(pz);
                var hz = Kit.Card(L.Get("hr_zones"), Icon.Heart);
                if (!detail.HasHeartRate)
                {
                    hz.Add(Kit.Text(L.Get("no_heart_rate"), "fv-body fv-muted"));
                }
                else
                {
                    int hrSum = Math.Max(1, detail.TimeInHeartRateZones.Values.Sum());
                    foreach (var z in AppSettings.HrZones.Zones)
                    {
                        detail.TimeInHeartRateZones.TryGetValue(z.Number, out int secs);
                        hz.Add(ZoneBar($"Z{z.Number}", secs, hrSum, z.ColorHex));
                    }
                }

                zones.Add(hz);
                zones.AddToClassList("fv-gap-top");
                box.Add(zones);

                // Laps (one per workout block)
                if (detail.Laps.Count > 0)
                {
                    var laps = Kit.Card(L.Get("laps"), Icon.List);
                    laps.AddToClassList("fv-gap-top");
                    laps.Add(TableRow(new[] { "#", L.Get("start"), L.Get("time"), L.Get("avg_power"), "Max", L.Get("heart_rate"), L.Get("cadence") }.Select(s => s.ToUpperInvariant()).ToArray(), "fv-overline", false));
                    foreach (var lap in detail.Laps)
                    {
                        laps.Add(TableRow(new[]
                        {
                            lap.Number.ToString(), Ui.Clock(lap.StartS), Ui.Clock(lap.DurationS), $"{lap.AvgPowerW} W", $"{lap.MaxPowerW} W",
                            lap.AvgHeartRate.HasValue ? $"{lap.AvgHeartRate} bpm" : "–", lap.AvgCadence.HasValue ? $"{lap.AvgCadence} rpm" : "–",
                        }, "fv-body", lap.Number % 2 == 0));
                    }

                    box.Add(laps);
                }
            }));
        }

        private static VisualElement TableRow(string[] cells, string classes, bool odd)
        {
            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.AddToClassList("fv-table-row");
            row.EnableInClassList("fv-table-row--odd", odd);
            for (int i = 0; i < cells.Length; i++)
            {
                var cell = Kit.Text(cells[i], classes);
                if (i == 0) cell.AddToClassList("fv-cell-first");
                row.Add(cell);
            }

            return row;
        }

        private static VisualElement ZoneBar(string label, int seconds, int total, string colorHex)
        {
            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.AddToClassList("fv-zonebar");
            row.Add(Kit.Text(label, "fv-body fv-strong fv-zone-number"));
            var track = new VisualElement { pickingMode = PickingMode.Ignore };
            track.AddToClassList("fv-zonebar-track");
            var fill = new VisualElement { pickingMode = PickingMode.Ignore };
            fill.AddToClassList("fv-zonebar-fill");
            fill.style.width = Length.Percent(100f * seconds / total);
            fill.style.backgroundColor = ColorUtility.TryParseHtmlString(colorHex, out var c) ? c : Color.gray;
            track.Add(fill);
            row.Add(track);
            row.Add(Kit.Text($"{Ui.Clock(seconds)} · {100.0 * seconds / total:0}%", "fv-hint"));
            return row;
        }

        /// <summary>Power as filled columns, heart rate as a line (own scale), elevation as a faint band at the bottom.</summary>
        private static void DrawRideGraph(Painter2D p, Rect r, RideDetail d)
        {
            var g = d.Graph;
            if (g.Count == 0) return;
            double maxP = Math.Max(100, g.Max(x => x.PowerW));
            var hrs = g.Where(x => x.HeartRate.HasValue).Select(x => x.HeartRate.Value).ToList();
            double minHr = hrs.Count > 0 ? hrs.Min() - 10 : 0, maxHr = hrs.Count > 0 ? hrs.Max() + 5 : 1;
            var alts = g.Where(x => x.AltitudeM.HasValue).Select(x => x.AltitudeM.Value).ToList();
            double minAlt = alts.Count > 0 ? alts.Min() : 0, altRange = alts.Count > 0 ? Math.Max(10, alts.Max() - minAlt) : 1;
            float h = r.height;
            float colW = r.width / g.Count;
            var hr = new List<Vector2>();
            for (int i = 0; i < g.Count; i++)
            {
                var pt = g[i];
                float x = r.x + (i * colW);
                if (pt.AltitudeM.HasValue)
                {
                    float ah = (float)((pt.AltitudeM.Value - minAlt) / altRange) * h * 0.25f;
                    Kit.FillRect(p, new Rect(x, r.y + h - ah, Mathf.Max(1, colW + 0.3f), ah), Theme.Alpha(Theme.Muted, 0.18f));
                }

                float ph = (float)(pt.PowerW / maxP) * h;
                Kit.FillRect(p, new Rect(x, r.y + h - ph, Mathf.Max(1, colW - 0.3f), ph), Theme.Alpha(Theme.Accent, 0.7f));
                if (pt.HeartRate.HasValue) hr.Add(new Vector2(x + (colW / 2), r.y + h - ((float)((pt.HeartRate.Value - minHr) / (maxHr - minHr)) * h)));
            }

            Kit.Polyline(p, hr, Theme.HeartRed, 2f);
        }
    }

    /// <summary>Small style helpers for building elements inline.</summary>
    internal static class ElementStyle
    {
        public static T WithColor<T>(this T e, Color color) where T : VisualElement
        {
            e.style.color = color;
            return e;
        }

        public static T WithMarginTop<T>(this T e, float margin) where T : VisualElement
        {
            e.style.marginTop = margin;
            return e;
        }

        public static T WithMarginLeft<T>(this T e, float margin) where T : VisualElement
        {
            e.style.marginLeft = margin;
            return e;
        }
    }
}
