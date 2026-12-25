using System;
using System.Collections.Generic;
using System.Linq;

namespace FreeVelo.Devices.Tacx
{
    /// <summary>
    /// Finds the gear the chain is in from single readings of the trainer (wheel ÷ crank turns, about one a second). Most
    /// of them are within 2 %, but the Neo's cadence can be a steady 8 % off for 40 s, or half or a third of the real value.
    /// So a gear counts when most of the recent readings agree on it, and a known gear is only given up quickly for one
    /// that such an error cannot explain.
    /// </summary>
    public sealed class ChainGearReader
    {
        /// <summary>Readings that differ by less are the same gear (neighbouring cogs are 6 % or more apart).</summary>
        private const double SameGear = 0.04;

        /// <summary>This share of the recent readings has to agree.</summary>
        private const double Majority = 0.7;

        /// <summary>
        /// Gears easier or harder by at least this share (and less than the last one) are another cog, no misread: a few
        /// readings are enough. Steady errors were up to 9 % in both directions, for soft pedalling a bit more upwards.
        /// </summary>
        private const double EasierFrom = 0.1, HarderFrom = 0.13, ClearChangeTo = 0.5;

        private const int Few = 25, Many = 120;

        /// <summary>Readings of the known gear that are averaged at most.</summary>
        private const int MaxKept = 500;

        private readonly List<double> _recent = new List<double>();
        private readonly List<double> _ofThisGear = new List<double>();

        /// <summary>Chainring ÷ cog, null while not known.</summary>
        public double? Gear { get; private set; }

        /// <summary>The gear was read in this session (not only remembered from an earlier ride).</summary>
        public bool IsMeasured { get; private set; }

        /// <summary>Starts from the gear of an earlier ride, unless one was read already.</summary>
        public void Remember(double gear)
        {
            if (!IsMeasured && gear > 0) Gear = gear;
        }

        /// <summary>The trainer did something that fits the known gear: counts as a reading of it.</summary>
        public void Confirm()
        {
            if (Gear.HasValue) Keep(_recent, Gear.Value, Many);
        }

        /// <summary>
        /// Feeds a reading; returns true if the gear became known or changed. <paramref name="atLeast"/>: the reading is only a
        /// lower limit for the gear – if it is above the known one, that is certainly too low and given up quickly.
        /// </summary>
        public bool Add(double ratio, bool atLeast = false)
        {
            if (ratio < 0.4 || ratio > 8) return false;
            Keep(_recent, ratio, Many);
            double? few = Agreed(Few);
            if (!Gear.HasValue) return few.HasValue && Set(few.Value);

            double known = Gear.Value;
            if (IsSame(ratio, known))
            {
                Keep(_ofThisGear, ratio, MaxKept);
                if (_ofThisGear.Count < Few) return false;
                bool isNew = !IsMeasured;
                IsMeasured = true;
                Gear = Median(_ofThisGear);
                return isNew;
            }

            if (few.HasValue && !IsSame(few.Value, known))
            {
                double change = (few.Value / known) - 1;
                if (change < 0 ? change < -EasierFrom && change > -ClearChangeTo : atLeast || (change > HarderFrom && change < ClearChangeTo)) return Set(few.Value);
            }

            return Agreed(Many) is double sure && !IsSame(sure, known) && Set(sure);
        }

        private bool Set(double gear)
        {
            _ofThisGear.Clear();
            _ofThisGear.AddRange(_recent.Where(r => IsSame(r, gear)));
            Gear = gear;
            IsMeasured = true;
            return true;
        }

        private static bool IsSame(double a, double b) => Math.Abs((a / b) - 1) <= SameGear;

        private static void Keep(List<double> readings, double ratio, int max)
        {
            readings.Add(ratio);
            if (readings.Count > max) readings.RemoveAt(0);
        }

        /// <summary>The gear that most of the last readings agree on; null if there are not enough or they don't.</summary>
        private double? Agreed(int count)
        {
            if (_recent.Count < count) return null;
            var sorted = _recent.Skip(_recent.Count - count).OrderBy(r => r).ToArray();
            int most = 0, from = 0;
            for (int i = 0, j = 0; i < count; i++)
            {
                while (j < count && sorted[j] <= sorted[i] * (1 + SameGear)) j++;
                if (j - i <= most) continue;
                most = j - i;
                from = i;
            }

            return most >= Majority * count ? sorted[from + (most / 2)] : (double?)null;
        }

        private static double Median(List<double> values)
        {
            var sorted = values.OrderBy(v => v).ToArray();
            return sorted[sorted.Length / 2];
        }
    }
}
