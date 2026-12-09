using System.Linq;
using FreeVelo.App;
using FreeVelo.Core.Physics;
using FreeVelo.Core.Ui;
using FreeVelo.Core.World.Gen;
using FreeVelo.World;
using UnityEngine;

namespace FreeVelo.UI
{
    /// <summary>
    /// The road network in the interface: helpers for the elevation strip of the ride screen (HudRide.cs), which also
    /// has the junction card; the loading screen is in HudOverlays.cs.
    /// </summary>
    public sealed partial class Hud
    {
        private WorldBuilder _world;

        public void InitializeWorld(WorldBuilder world) => _world = world;

        // ------------------------------------------------------------------ route strip

        /// <summary>Name of a round shown over the elevation strip: the main loop or the round over a climb.</summary>
        private static string RouteLabel(FreeVelo.Core.World.Route route) =>
            route.Climbs != null && route.Climbs.Count > 0 ? string.Format(L.Get("climb_loop"), route.Climbs[0].Name)
            : route.Name == FreeVelo.Core.World.Gen.WorldMap.AlmRouteName ? L.Get("alm_loop") : L.Get("main_loop");

        private FreeVelo.Core.World.Route _aheadRoute;
        private long _aheadFirst;
        private double[] _aheadSamples;

        private FreeVelo.Core.World.Route _climbedRoute;
        private double[] _climbed;

        /// <summary>Metres climbed from the start of a round, every 10 m (worked out once per route).</summary>
        private double[] ClimbedAlong(FreeVelo.Core.World.Route route)
        {
            if (_climbedRoute == route) return _climbed;
            int n = (int)(route.LengthM / 10) + 1;
            var climbed = new double[n];
            double last = route.Sample(0).Y;
            for (int i = 1; i < n; i++)
            {
                double y = route.Sample(i * 10.0).Y;
                climbed[i] = climbed[i - 1] + System.Math.Max(0, y - last);
                last = y;
            }

            _climbedRoute = route;
            _climbed = climbed;
            return climbed;
        }

        /// <summary>Climb view window: a little behind, 500 m ahead.</summary>
        private const double ClimbBehindM = 50, ClimbAheadM = 500;

        /// <summary>Gradient colours as on Garmin's ClimbPro.</summary>
        private static Color ClimbColor(double gradePercent) =>
            gradePercent < 3 ? new Color(0.30f, 0.75f, 0.35f)
            : gradePercent < 6 ? new Color(0.98f, 0.82f, 0.18f)
            : gradePercent < 9 ? new Color(0.98f, 0.55f, 0.12f)
            : gradePercent < 12 ? new Color(0.90f, 0.20f, 0.18f)
            : new Color(0.55f, 0.08f, 0.10f);
    }
}
