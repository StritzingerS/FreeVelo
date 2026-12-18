using System.Collections.Generic;
using System.Linq;
using FreeVelo.App;
using FreeVelo.Core.Ui;
using FreeVelo.Net;
using FreeVelo.Ride;
using UnityEngine;
using UnityEngine.UIElements;

namespace FreeVelo.UI
{
    /// <summary>
    /// Ride summary (UI Toolkit): a card over the dimmed world with the result (and an FTP test's new value), the
    /// stats and the climbs in the middle (it scrolls only on a low phone with large text), and what to do with the
    /// file and "Done" at the bottom.
    /// </summary>
    public sealed partial class Hud
    {
        /// <summary>Garmin Connect's page for uploading activity files (manual import).</summary>
        private const string GarminImportPage = "https://connect.garmin.com/app/import-data";

        private void BuildSummary(VisualElement screen, Binder b, RideSummary s)
        {
            screen.AddToClassList("fv-fullscreen--dim");
            var card = new VisualElement();
            card.AddToClassList("fv-summary");
            screen.Add(card);

            // Header: done badge and title; an FTP test's result beside it (under it when narrow).
            var head = new VisualElement();
            head.AddToClassList("fv-summary-head");
            var title = Kit.Row("fv-summary-title");
            title.Add(Kit.IconBadge(Icon.Check, Theme.Success, true));
            var texts = new VisualElement();
            texts.AddToClassList("fv-texts");
            texts.AddToClassList("fv-gap-left");
            texts.Add(Kit.Text(L.Get("ride_complete"), "fv-title"));
            texts.Add(Kit.Text(s.Title, "fv-body fv-muted"));
            title.Add(texts);
            head.Add(title);
            if (s.EstimatedFtpW.HasValue) head.Add(Kit.Dynamic(b, () => AppSettings.FtpW.ToString(), (box, _) => box.Add(FtpResult(s.EstimatedFtpW.Value)), "fv-summary-ftp-slot"));
            card.Add(head);

            // Middle: scrolls when the screen is too low for it.
            var scroll = NewScroll("fv-summary-body");
            // A visible bar when it still has to scroll (small phone with large text, several climbs).
            scroll.verticalScrollerVisibility = ScrollerVisibility.Auto;
            var body = scroll.contentContainer;
            card.Add(scroll);

            // RPO 1–12 test: how the FTP came about, and what makes it less trustworthy.
            if (s.EstimatedFtpW.HasValue && s.RpoPowers.HasValue)
            {
                var (p1, p12) = s.RpoPowers.Value;
                body.Add(Kit.Text($"1 min {p1:0} W · 12 min {p12:0} W → FTP = {p12:0} − 5 % × {p1:0} = {s.EstimatedFtpW} W", "fv-hint"));
            }

            foreach (var warning in s.FtpWarnings ?? new List<FreeVelo.Core.Training.FtpTestWarning>())
            {
                string key = warning == FreeVelo.Core.Training.FtpTestWarning.StartedTooFast ? "ftp_warn_fast" : "ftp_warn_short";
                body.Add(Kit.Text(L.Get(key), "fv-hint fv-warning fv-gap-top-small"));
            }

            // Stat tiles: the ride (time, distance, elevation), then the effort (power, calories, heart rate).
            var tiles = Kit.Grid(150, 10, 3);
            foreach (var (label, value) in new[]
            {
                (L.Get("time"), Ui.Clock(s.DurationS)),
                (L.Get("distance"), $"{s.DistanceM / 1000:0.00} km"),
                (L.Get("ascent"), $"{s.AscentM:0} m"),
                (L.Get("avg_power"), $"{s.AvgPowerW:0} W"),
                (L.Get("calories"), $"{s.Kcal:0} kcal"),
                s.AvgHeartRate.HasValue ? (L.Get("avg_hr"), $"{s.AvgHeartRate:0} bpm") : (L.Get("max_power"), $"{s.MaxPowerW ?? 0} W"),
            })
            {
                var tile = new VisualElement { pickingMode = PickingMode.Ignore };
                tile.AddToClassList("fv-summary-tile");
                tile.Add(Kit.Overline(label));
                tile.Add(Kit.Text(value, "fv-value fv-one-line"));
                tiles.Add(tile);
            }

            body.Add(tiles);

            // No power curve here (taken out for the spacing, owner 29 Nov 2026): the ride's detail page has the charts.

            // Climbs ridden to the top, with "new best time".
            if (s.Climbs != null && s.Climbs.Count > 0)
            {
                body.Add(Section(L.Get("climb")));
                var records = ClimbRecords();
                // Side by side (two per row): the summary fits without scrolling on a desktop window.
                var climbs = Kit.Grid(300, 10, 2);
                body.Add(climbs);
                foreach (var c in s.Climbs)
                {
                    var row = Kit.Row("fv-summary-climb");
                    var icon = Kit.IconImage(Icon.Timer);
                    icon.style.unityBackgroundImageTintColor = Theme.Accent;
                    row.Add(icon);
                    row.Add(Kit.Text($"{c.name}: <b>{Ui.Clock(c.timeS)}</b>", "fv-body fv-grow fv-gap-left"));
                    // The ride may or may not be in the history already: the best is this time or a slower one.
                    bool best = !records.TryGetValue(c.id, out var rec) || c.timeS <= rec.BestS + 0.05;
                    if (best) row.Add(Kit.Text(L.Get("new_best"), "fv-body fv-strong fv-success fv-gap-left"));
                    climbs.Add(row);
                }
            }

            // Bottom, always in view: what to do with the file (smaller buttons), "Done" at the right. The row wraps
            // when there is no room (Strava connected, small phone); "Done" then stays at the right of the last line.
            var footer = new VisualElement();
            footer.AddToClassList("fv-summary-actions");
            if (!string.IsNullOrEmpty(s.FitPath))
            {
                string fit = s.FitPath;
                footer.Add(Compact(Kit.Button(L.Get("share"), () => Ui.Toast(FileActions.Share(fit, L.Get("share"))), ButtonKind.Secondary, Icon.Share)));
                footer.Add(Compact(Kit.Button(L.Get("save_downloads"), () => Ui.Toast(FileActions.SaveToDownloads(fit)), ButtonKind.Secondary, Icon.Download)));
                footer.Add(Kit.Dynamic(b, () => StravaKey(fit), (box, _) =>
                {
                    var strava = StravaSummaryButton(fit, s.Title);
                    if (strava != null) box.Add(Compact(strava));
                }, "fv-summary-slot"));

                // Garmin has no upload for individuals: save the FIT file to Downloads and open Garmin Connect's import page.
                footer.Add(Compact(Kit.Button(L.Get("garmin_open_import"), () =>
                {
                    string saved = FileActions.SaveToDownloads(fit);
                    if (saved.StartsWith("✗")) Ui.Toast(saved);
                    else
                    {
                        Ui.Toast(string.Format(L.Get("garmin_import_hint"), System.IO.Path.GetFileName(fit)));
                        Application.OpenURL(GarminImportPage);
                    }
                }, ButtonKind.Secondary, Icon.Share)));
            }

            var done = Kit.Button(L.Get("done"), CloseSummary, ButtonKind.Primary, Icon.Check);
            done.AddToClassList("fv-summary-done");
            footer.Add(done);
            card.Add(footer);
        }

        private static VisualElement Compact(VisualElement button)
        {
            button.AddToClassList("fv-btn--compact");
            return button;
        }

        private void CloseSummary()
        {
#if UNITY_EDITOR || FREEVELO_SHOTS
            if (_shotSummary != null)
            {
                _shotSummary = null;
                return;
            }
#endif
            _ride.Close();
            Navigate(Page.Home);
        }

        /// <summary>The FTP test's result; "apply" while it differs from the current FTP.</summary>
        private static VisualElement FtpResult(int ftpW)
        {
            bool changed = ftpW != AppSettings.FtpW;
            var box = Kit.Row("fv-summary-ftp");
            var icon = Kit.IconImage(Icon.Target);
            icon.style.unityBackgroundImageTintColor = Theme.Accent;
            box.Add(icon);
            var texts = new VisualElement();
            texts.AddToClassList("fv-texts");
            texts.AddToClassList("fv-gap-left");
            texts.Add(Kit.Overline(L.Get("new_ftp")));
            string note = changed ? $"({L.Get("ftp_before")} {AppSettings.FtpW} W)" : $"= {L.Get("ftp_current")}";
            texts.Add(Kit.Text($"{ftpW} W", "fv-value"));
            texts.Add(Kit.Text(note, "fv-hint"));
            box.Add(texts);
            if (changed)
            {
                var apply = Kit.Button(L.Get("apply_short"), () =>
                {
                    AppSettings.FtpW = ftpW;
                    HistoryStore.RecordFtp(ftpW, "test");
                    Ui.Toast("✓ FTP " + AppSettings.FtpW + " W");
                }, ButtonKind.Primary, Icon.Check);
                apply.AddToClassList("fv-gap-left");
                box.Add(apply);
            }

            return box;
        }

        /// <summary>The Strava action on the summary, written out: view, uploading (disabled) or upload; null without Strava.</summary>
        private VisualElement StravaSummaryButton(string fitPath, string name)
        {
            if (_strava == null) return null;
            var item = _strava.Status(fitPath);
            if (item != null && item.Status == FreeVelo.Shared.Strava.StravaItemStatus.Done && item.activityId > 0)
            {
                long id = item.activityId;
                return Kit.Button(L.Get("strava_view"), () => StravaService.OpenActivity(id), ButtonKind.Secondary, Icon.Check);
            }

            if (item != null && item.Status != FreeVelo.Shared.Strava.StravaItemStatus.Failed)
            {
                return Kit.Button(null, () => L.Get("strava_uploading"), null, null, Icon.Import, () => false);
            }

            if (!_strava.Connected) return null;
            return Kit.Button(L.Get("strava_upload"), () => _strava.Upload(fitPath, name), ButtonKind.Secondary, Icon.Import);
        }
    }
}
