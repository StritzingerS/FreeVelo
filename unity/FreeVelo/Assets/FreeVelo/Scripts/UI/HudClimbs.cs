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

        // ------------------------------------------------------------------ summary and history

        /// <summary>Climbs of a stored ride, for the detail page's subtitle.</summary>
        private static string ClimbsText(RideRecord r) =>
            r.climbs == null || r.climbs.Length == 0 ? "" : " · " + string.Join(" · ", r.climbs.Select(c => $"{c.name} {Ui.Clock(c.timeS)}"));
    }
}
