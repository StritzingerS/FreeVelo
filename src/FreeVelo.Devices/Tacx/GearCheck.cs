using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace FreeVelo.Devices.Tacx
{
    /// <summary>
    /// What the trainer really did with each virtual gear in one free ride, from its own wheel and crank counters. It
    /// answers every gear with "ok", also one that it doesn't do, so only this shows whether the gears work.
    /// </summary>
    public sealed class GearCheck
    {
        /// <summary>More than this next to the gear asked for counts as "not done".</summary>
        public const double Tolerance = 0.045;

        /// <summary>Fewer readings (about one a second) say nothing.</summary>
        private const int MinReadings = 5;

        private readonly SortedDictionary<double, List<double>> _gears = new SortedDictionary<double, List<double>>();

        /// <summary>Feeds a reading while <paramref name="wanted"/> has been on for a few seconds.</summary>
        public void Add(double wanted, double applied)
        {
            double key = Math.Round(wanted, 3);
            if (!_gears.TryGetValue(key, out var readings)) _gears[key] = readings = new List<double>();
            readings.Add(applied);
        }

        /// <summary>The gears with enough readings, easiest first.</summary>
        public IReadOnlyList<GearResult> Results => _gears.Where(g => g.Value.Count >= MinReadings)
            .Select(g => new GearResult(g.Key, Median(g.Value), g.Value.Count)).ToList();

        /// <summary>One line for the log, e.g. "2.49→2.49 (25 s), 3.35→3.00 ✗ (31 s)"; null when no gear was on for long enough.</summary>
        public string? Summary()
        {
            var results = Results;
            if (results.Count == 0) return null;
            int wrong = results.Count(r => !r.IsDone);
            string gears = string.Join(", ", results.Select(r => string.Format(
                CultureInfo.InvariantCulture, "{0:0.00}→{1:0.00}{2} ({3} s)", r.Wanted, r.Applied, r.IsDone ? string.Empty : " ✗", r.Readings)));
            return (wrong == 0 ? "ok: " : $"{wrong} of {results.Count} not as sent: ") + gears;
        }

        private static double Median(List<double> values)
        {
            var sorted = values.OrderBy(v => v).ToArray();
            return sorted[sorted.Length / 2];
        }
    }

    /// <summary>A virtual gear as it was sent and as the trainer rode it (ratios).</summary>
    public readonly struct GearResult
    {
        public GearResult(double wanted, double applied, int readings)
        {
            Wanted = wanted;
            Applied = applied;
            Readings = readings;
        }

        public double Wanted { get; }

        public double Applied { get; }

        /// <summary>Number of readings, about one a second.</summary>
        public int Readings { get; }

        public bool IsDone => Math.Abs((Applied / Wanted) - 1) <= GearCheck.Tolerance;
    }
}
