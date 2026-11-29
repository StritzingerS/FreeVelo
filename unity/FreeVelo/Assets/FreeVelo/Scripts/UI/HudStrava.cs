using FreeVelo.App;
using FreeVelo.Core.Ui;
using FreeVelo.Net;
using FreeVelo.Shared.Strava;
using UnityEngine;

namespace FreeVelo.UI
{
    /// <summary>Strava: upload status of the saved rides (connect / disconnect is in HudSettings.cs).</summary>
    public sealed partial class Hud
    {
        private StravaService _strava;
        private bool _confirmStravaDisconnect;

        public void InitializeStrava(StravaService strava) => _strava = strava;

        /// <summary>Short Strava status of a saved ride ("" if Strava is not connected and it was never uploaded).</summary>
        private string StravaStatusText(string fitPath)
        {
            var item = _strava?.Status(fitPath);
            if (item == null) return "";
            switch (item.Status)
            {
                case StravaItemStatus.Done: return "Strava ✓";
                case StravaItemStatus.Failed: return L.Get("strava_failed_short");
                default: return item.attempts > 0 ? L.Get("strava_waiting_short") : L.Get("strava_uploading");
            }
        }

        /// <summary>The Strava action on the ride summary (next to share / Downloads).</summary>
        private void DrawSummaryStravaButton(Rect r, string fitPath, string name)
        {
            if (_strava == null) return;
            var item = _strava.Status(fitPath);
            if (item != null && item.Status == StravaItemStatus.Done && item.activityId > 0)
            {
                if (Ui.Button(r, L.Get("strava_view"), ButtonKind.Secondary, Icon.Check)) StravaService.OpenActivity(item.activityId);
            }
            else if (item != null && item.Status != StravaItemStatus.Failed)
            {
                Ui.Button(r, L.Get("strava_uploading"), ButtonKind.Secondary, Icon.Import, enabled: false);
            }
            else if (_strava.Connected && Ui.Button(r, L.Get("strava_upload"), ButtonKind.Secondary, Icon.Import))
            {
                _strava.Upload(fitPath, name);
            }
        }
    }
}
