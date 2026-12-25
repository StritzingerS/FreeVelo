using System;
using System.Collections.Generic;
using System.Linq;

namespace FreeVelo.Devices.Tacx
{
    /// <summary>
    /// Finds the Neo's cadence misreads (suddenly half or a third for some seconds) and says when to make up for them. The
    /// Neo works out its chain gear from wheel speed ÷ cadence, so during a misread it shifts down and the resistance goes –
    /// but not at once: in the recorded rides misreads of up to 1.3 s did nothing, one of 3.5 s and one of 11.5 s took the
    /// resistance away about 4.5 s after they began, for as long as they had lasted (it seems to use the median of about
    /// 5 s). A gear made bigger right at the start of the misread would first be a kick and then still a hole, so
    /// it is held back just as long.
    /// <para>
    /// That time also shows whether it is a misread at all: the resistance is still there, so while the legs go on the power
    /// stays (at least 80 % of it in the recorded misreads, except while setting off). A rider who slows down that suddenly
    /// has let go.
    /// </para>
    /// </summary>
    public sealed class MisreadCorrection
    {
        /// <summary>Misreads up to this long are ignored, by the Neo and here.</summary>
        public const long IgnoredMs = 2800;

        /// <summary>The Neo reacts this long after the start of a misread, and stops this long after its end.</summary>
        public const long ReactsAfterMs = 4500;

        /// <summary>A new gear needs this long to be felt, so it is sent that much earlier.</summary>
        private const long GearDelayMs = 400;

        /// <summary>For how long after a misread its effect can still be there.</summary>
        private const long OverMs = 9000;

        /// <summary>A misread that lasts longer is none, and without any cadence for the shorter time it counts as over.</summary>
        private const long LongestMs = 45_000, LostMs = 6000;

        /// <summary>
        /// A misread begins with this drop within two values (one from just when it began can lie in between) and this time. No
        /// legs slow down a flywheel that quickly, but over a longer gap in the data they might.
        /// </summary>
        private const double Drop = 0.7;

        private const long SuddenMs = 1000;

        /// <summary>What was usual before: cadence, power and gear of this long.</summary>
        private const long BeforeMs = 3000;

        /// <summary>Slower or softer pedalling has nothing to lose: no resistance to speak of.</summary>
        private const double MinRpm = 60, MinPowerW = 50;

        /// <summary>The power stays above this share while the resistance is still there.</summary>
        private const double PowerKept = 0.6;

        /// <summary>A change by more than this from one value to the next is the sensor's, less is the legs'.</summary>
        private const double Jump = 0.2;

        /// <summary>From this factor down the cadence counts as read correctly again; more than the largest was never seen.</summary>
        private const double SmallestFactor = 1.3, LargestFactor = 3.5;

        /// <summary>The factor of a misread is the median of its readings this long before and after the moment in question.</summary>
        private const long FactorWindowMs = 2500;

        private readonly List<Misread> _misreads = new List<Misread>();
        private readonly Queue<(long Ms, double Rpm, double PowerW, double Gear)> _before = new Queue<(long, double, double, double)>();
        private double _lastRpm;

        /// <summary>A misread is going on or its effect may still be there: readings of the gear mean nothing.</summary>
        public bool Disturbs => _misreads.Count > 0;

        /// <summary>Feeds every cadence value as reported, with the power and the chosen gear of that moment.</summary>
        public void Add(long nowMs, double rpm, double powerW, double gear)
        {
            while (_before.Count > 0 && nowMs - _before.Peek().Ms > BeforeMs) _before.Dequeue();
            var current = _misreads.LastOrDefault(m => !m.IsOver(nowMs));
            if (current != null) Follow(current, nowMs, rpm, powerW);
            else current = Begin(nowMs, rpm, powerW, gear);

            if (current == null || current.Ended) _before.Enqueue((nowMs, rpm, powerW, gear));
            _lastRpm = rpm;
            _misreads.RemoveAll(m => m.IsOver(nowMs) && nowMs - m.ToMs > OverMs);
        }

        /// <summary>By how much to multiply the gear now, so that the resistance stays (1 = nothing to correct).</summary>
        /// <param name="nowMs">Present time.</param>
        /// <param name="atTheLimit">
        /// The gear is the hardest one possible, so a bigger ratio cannot be felt: then it is corrected from the first moment
        /// until the misread is certainly over.
        /// </param>
        public double At(long nowMs, bool atTheLimit)
        {
            double factor = 1;
            long felt = nowMs + GearDelayMs - ReactsAfterMs; // the moment whose cadence the Neo will be reacting to
            foreach (var m in _misreads)
            {
                bool over = m.IsOver(nowMs);
                long to = over ? m.ToMs : nowMs;
                if (atTheLimit)
                {
                    if (!over || nowMs - to <= OverMs) factor = Math.Max(factor, m.Factors.Max(f => f.Factor));
                }
                else if (to - m.FromMs >= IgnoredMs && felt >= m.FromMs && felt < to)
                {
                    factor = Math.Max(factor, m.FactorAround(felt));
                }
            }

            return Math.Round(factor * 20) / 20; // steps of 5 %, so that not every little change is sent
        }

        public void Reset()
        {
            _misreads.Clear();
            _before.Clear();
        }

        private Misread? Begin(long nowMs, double rpm, double powerW, double gear)
        {
            var justNow = _before.Where(b => nowMs - b.Ms <= SuddenMs).Select(b => b.Rpm).ToArray();
            if (rpm <= 0 || justNow.Length == 0) return null;

            // Compared with what was usual, as a single value can be too high; and a harder gear does slow the legs down.
            double real = Math.Min(Median(_before.Select(b => b.Rpm)), justNow.Skip(justNow.Length - 2).Max());
            real *= Math.Min(1, _before.Min(b => b.Gear) / gear);
            double power = Median(_before.Select(b => b.PowerW));
            if (real < MinRpm || rpm > real * Drop || power < MinPowerW || powerW < power * PowerKept) return null;

            var misread = new Misread { FromMs = nowMs, ToMs = nowMs, RealRpm = real, PowerW = power, Factor = real / rpm };
            misread.Remember(nowMs);
            _misreads.Add(misread);
            return misread;
        }

        private void Follow(Misread misread, long nowMs, double rpm, double powerW)
        {
            misread.ToMs = nowMs;
            misread.Ended = rpm <= 0 || nowMs - misread.FromMs > LongestMs;
            if (misread.Ended) return;

            if (nowMs - misread.FromMs < ReactsAfterMs - GearDelayMs && powerW < misread.PowerW * PowerKept)
            {
                // The resistance is still there but not the power: the rider has slowed down.
                misread.Ended = true;
                _misreads.Remove(misread);
                return;
            }

            // A jump: the sensor reads another share of the cadence, or all of it again. Otherwise it is the legs.
            if (Math.Abs((rpm / _lastRpm) - 1) > Jump) misread.Factor = misread.RealRpm / rpm;
            else misread.RealRpm = rpm * misread.Factor;
            misread.Ended = misread.Factor < SmallestFactor;
            if (!misread.Ended) misread.Remember(nowMs);
        }

        private static double Median(IEnumerable<double> values)
        {
            var sorted = values.OrderBy(v => v).ToArray();
            return sorted[sorted.Length / 2];
        }

        private sealed class Misread
        {
            public readonly List<(long Ms, double Factor)> Factors = new List<(long, double)>();
            public long FromMs;
            public long ToMs;
            public double RealRpm;
            public double PowerW;
            public double Factor;
            public bool Ended;

            public bool IsOver(long nowMs) => Ended || nowMs - ToMs > LostMs;

            public void Remember(long nowMs) => Factors.Add((nowMs, Math.Min(LargestFactor, Factor)));

            public double FactorAround(long ms)
            {
                var near = Factors.Where(f => Math.Abs(f.Ms - ms) <= FactorWindowMs).Select(f => f.Factor).ToArray();
                return near.Length > 0 ? Median(near) : Factors[Factors.Count - 1].Factor;
            }
        }
    }
}
