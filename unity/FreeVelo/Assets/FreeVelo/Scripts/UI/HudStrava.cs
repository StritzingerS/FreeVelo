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
    }
}
