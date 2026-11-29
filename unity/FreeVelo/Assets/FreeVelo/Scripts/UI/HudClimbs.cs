using System.Collections.Generic;
using System.Linq;
using FreeVelo.App;
using FreeVelo.Core.History;
using FreeVelo.Core.Ui;
using FreeVelo.Core.World.Gen;
using FreeVelo.Ride;
using UnityEngine;

namespace FreeVelo.UI
{
    /// <summary>
    /// The legendary climbs: start cards on the home page, the climb timer while riding (with the gap to the best
    /// time), best times in the history and the result in the ride summary.
    /// </summary>
    public sealed partial class Hud
    {
        private static readonly string[] ClimbIds = { ClimbData.Stelvio, ClimbData.AlpeDHuez };

        private static Dictionary<string, (double BestS, int Count)> ClimbRecords() => TrainingLoad.ClimbRecords(HistoryStore.Rides);

        // ------------------------------------------------------------------ riding

        /// <summary>Climb timer: time on the climb, distance to the summit and the gap to the best time.</summary>
        private void DrawClimbTimer()
        {
            var c = _ride.ActiveClimb;
            if (c == null) return;
            // In a group ride without a workout the right side is free (no junction card, no workout card) and the
            // left has the rider list; otherwise the timer takes the next place in the left column.
            var card = new Rect(_w - 344, _sideTop, 320, 204);
            bool right = _ride.IsGroupRide && _ride.Engine == null;
            if (!right && !TakeLeft(320, 204, out card)) return;
            Ui.Card(card, Theme.Alpha(Theme.Background, 0.88f));
            GUI.Label(new Rect(card.x + 22, card.y + 16, card.width - 44, 18), L.Get("climb").ToUpperInvariant(), Theme.With(Theme.Overline, Theme.Accent));
            GUI.Label(new Rect(card.x + 22, card.y + 34, card.width - 44, 28), c.Name, Clip(Theme.With(Theme.H3, size: 20)));

            double elapsed = _ride.ElapsedS - _ride.ActiveClimbStartS;
            GUI.Label(new Rect(card.x + 22, card.y + 62, card.width - 44, 56), Ui.Clock(elapsed), Theme.With(Theme.Display, size: 48, anchor: TextAnchor.MiddleLeft));

            float frac = c.LengthM > 0 ? Mathf.Clamp01((float)(_ride.ActiveClimbProgressM / c.LengthM)) : 0;
            var pb = new Rect(card.x + 22, card.y + 124, card.width - 44, 8);
            Ui.Rect(pb, Theme.Surface3, 4);
            Ui.Rect(new Rect(pb.x, pb.y, pb.width * frac, pb.height), Theme.Accent, 4);

            double toGo = System.Math.Max(0, c.LengthM - _ride.ActiveClimbProgressM);
            GUI.Label(new Rect(card.x + 22, card.y + 140, card.width - 44, 22), $"{toGo / 1000:0.0} km {L.Get("to_summit")}", Theme.Caption);

            // Elevation gained on the climb so far, of its total gain.
            double gained = System.Math.Max(0, _ride.Position.Y - _ride.Route.Sample(c.StartM).Y);
            Ui.DrawIcon(new Rect(card.x + 22, card.y + 170, 18, 18), Icon.Ascent, Theme.Success);
            GUI.Label(new Rect(card.x + 48, card.y + 168, 150, 22),
                $"<b>{System.Math.Min(gained, c.GainM):0} m</b> <color=#B3BECA>/ {c.GainM:0} m</color>", Theme.With(Theme.Body, size: 16));

            // Gap to the best time, assuming the best ascent went at an even pace over the distance.
            if (ClimbRecords().TryGetValue(c.Id, out var rec) && frac > 0.02f)
            {
                double gap = elapsed - (rec.BestS * frac);
                string text = (gap > 0 ? "+" : "−") + Ui.Clock(System.Math.Abs(gap));
                GUI.Label(new Rect(card.x + 22, card.y + 62, card.width - 44, 56), text, Theme.With(Theme.H3, gap > 0 ? Theme.Danger : Theme.Success, 20, TextAnchor.MiddleRight));
                GUI.Label(new Rect(card.x + 22, card.y + 168, card.width - 44, 22), $"{L.Get("best_time")} {Ui.Clock(rec.BestS)}", Theme.With(Theme.Caption, anchor: TextAnchor.MiddleRight));
            }
        }

        // ------------------------------------------------------------------ summary and history

        /// <summary>Height of the climb results in the ride summary.</summary>
        private static float SummaryClimbsH(RideSummary s) => s.Climbs != null && s.Climbs.Count > 0 ? (s.Climbs.Count * 60) + 12 : 0;

        private float DrawSummaryClimbs(RideSummary s, float x, float y, float w)
        {
            if (s.Climbs == null || s.Climbs.Count == 0) return y;
            var records = ClimbRecords();
            foreach (var c in s.Climbs)
            {
                var row = new Rect(x, y, w, 52);
                Ui.Rect(row, Theme.Alpha(Theme.Accent, 0.14f), Theme.RadiusSmall);
                Ui.DrawIcon(new Rect(row.x + 16, row.center.y - 13, 26, 26), Icon.Timer, Theme.Accent);
                GUI.Label(new Rect(row.x + 54, row.y, w - 300, row.height), $"{c.name}: <b>{Ui.Clock(c.timeS)}</b>", Theme.Body);
                // The ride may or may not be in the history already: the best is this time or a slower one.
                bool best = !records.TryGetValue(c.id, out var rec) || c.timeS <= rec.BestS + 0.05;
                if (best) GUI.Label(new Rect(row.xMax - 260, row.y, 244, row.height), L.Get("new_best"), Theme.With(Theme.H3, Theme.Success, 17, TextAnchor.MiddleRight));
                y += 60;
            }

            return y + 12;
        }

        /// <summary>Climbs of a stored ride, for the detail page's subtitle.</summary>
        private static string ClimbsText(RideRecord r) =>
            r.climbs == null || r.climbs.Length == 0 ? "" : " · " + string.Join(" · ", r.climbs.Select(c => $"{c.name} {Ui.Clock(c.timeS)}"));
    }
}
