using System;
using System.Collections.Generic;
using System.Linq;

namespace FreeVelo.Devices.Tacx
{
    /// <summary>
    /// Finds the gear the chain is in from single readings of the trainer (wheel ÷ crank turns, about one a second). Most
    /// of them are within 2 %, but the Neo's cadence can be a steady 8 % off for 40 s, 12 % for 12 s, or half or a third of
    /// the real value. So a gear counts when most of the recent readings agree on it, and a known gear is given up the
    /// quicker the less such an error can explain the change.
    /// </summary>
    public sealed class ChainGearReader
    {
        /// <summary>Readings that differ by less are the same gear (neighbouring cogs are 6 % or more apart).</summary>
        private const double SameGear = 0.04;

        /// <summary>This share of the recent readings has to agree.</summary>
        private const double Majority = 0.7;

        /// <summary>
        /// Gears easier or harder by at least this share (and less than the last one) are another cog, no misread, when
        /// <see cref="Few"/> readings show it. Steady errors were up to 9 % in both directions, for soft pedalling a bit more
        /// upwards.
        /// </summary>
        private const double EasierFrom = 0.1, HarderFrom = 0.13, ClearChangeTo = 0.5;

        /// <summary>
        /// From here on <see cref="Quick"/> readings are enough: the steady errors that were bigger lasted 7 s at most. The
        /// cogs of a mountain bike cassette are nearly all that far apart.
        /// </summary>
        private const double ClearlyEasierFrom = 0.12, ClearlyHarderFrom = 0.14;

        private const int Quick = 13, Few = 25, Many = 120;

        /// <summary>Readings of the known gear that are averaged at most.</summary>
        private const int MaxKept = 500;

        private readonly List<double> _recent = new List<double>();
        private readonly List<double> _ofThisGear = new List<double>();
        private bool _mayBeHarder;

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
        /// Feeds a reading; returns true if the gear became known or changed. <paramref name="atLeast"/>: the trainer did all it
        /// was told, so the gear may be harder still – the next readings that say so are believed quickly.
        /// </summary>
        public bool Add(double ratio, bool atLeast = false)
        {
            if (ratio < 0.4 || ratio > 8) return false;
            Keep(_recent, ratio, Many);
            if (!Gear.HasValue) return Agreed(Few) is double first && Set(first, atLeast);

            double known = Gear.Value;
            if (IsSame(ratio, known))
            {
                Keep(_ofThisGear, ratio, MaxKept);
                if (_ofThisGear.Count < Few) return false;
                bool isNew = !IsMeasured;
                IsMeasured = true;
                _mayBeHarder = atLeast;
                Gear = Median(_ofThisGear);
                return isNew;
            }

            double? other = AnotherCog(Quick, ClearlyEasierFrom, _mayBeHarder ? SameGear : ClearlyHarderFrom) ?? AnotherCog(Few, EasierFrom, HarderFrom);
            if (other.HasValue) return Set(other.Value, atLeast);
            return Agreed(Many) is double sure && !IsSame(sure, known) && Set(sure, atLeast);
        }

        /// <summary>The gear that the last readings agree on, if it is this much easier or harder than the known one.</summary>
        private double? AnotherCog(int readings, double easierFrom, double harderFrom)
        {
            if (!(Agreed(readings) is double gear)) return null;
            double change = (gear / Gear!.Value) - 1;
            bool isClear = change < 0 ? change < -easierFrom && change > -ClearChangeTo : change > harderFrom && change < ClearChangeTo;
            return isClear ? gear : (double?)null;
        }

        private bool Set(double gear, bool atLeast)
        {
            // Readings of the former gear say nothing any more; the next odd one would bring it back.
            _recent.RemoveAll(r => !IsSame(r, gear));
            _ofThisGear.Clear();
            _ofThisGear.AddRange(_recent);
            _mayBeHarder = atLeast;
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
