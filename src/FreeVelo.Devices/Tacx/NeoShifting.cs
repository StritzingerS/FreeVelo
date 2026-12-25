using System;
using FreeVelo.Devices.CyclingPower;

namespace FreeVelo.Devices.Tacx
{
    /// <summary>
    /// Virtual shifting of a Tacx Neo as measured in recorded rides (Neo 2, Nov/Dec 2026), which differs from what it answers:
    /// it takes the ratio as an absolute number and rides it exactly, but goes no further than <see cref="CutOff"/> × the
    /// gear the chain is in, and never says so. This class reads the chain gear and the gear really ridden from the
    /// trainer's own counters, keeps the resistance through cadence misreads (<see cref="MisreadCorrection"/>) and checks
    /// every gear (<see cref="GearCheck"/>).
    /// </summary>
    public sealed class NeoShifting
    {
        /// <summary>Hardest virtual gear ÷ chain gear: 28×21 gave 3.00, 28×18 3.50, 28×15 4.20, however much more was sent.</summary>
        public const double CutOff = 2.25;

        /// <summary>The largest ratio that was ever sent to a Neo (and accepted).</summary>
        private const double LargestRatio = 9;

        /// <summary>
        /// The hardest gear is sent this much bigger. With the chain gear read correctly nobody feels it (the Neo stops at its
        /// limit, also when nearly twice as much was sent); if the chain was moved to the next smaller cog (14 to 20 %
        /// harder), the readings show it at once.
        /// </summary>
        private const double Reserve = 1.25;

        /// <summary>
        /// No bike is in a gear so easy that the limit would be below this (28×42). A lighter virtual gear that arrives even
        /// lighter has another reason – and must not cost the rider the hard gears.
        /// </summary>
        private const double LowestLimit = 1.5;

        /// <summary>From this share of the limit on, a misread is corrected from its first moment (a bigger ratio can't be felt).</summary>
        private const double NearLimit = 0.9;

        /// <summary>A new gear is fully there after this.</summary>
        private const long GearSettledMs = 4000;

        /// <summary>After virtual shifting, the counters need up to a minute to show the chain gear again.</summary>
        private const long AfterShiftingMs = 60_000;

        // Slow or soft pedalling reads up to 25 % too high.
        private const double MinCadenceRpm = 50;
        private const int MinPowerW = 30;

        private readonly GearRatioCalculator _ratio = new GearRatioCalculator();
        private readonly ChainGearReader _chain = new ChainGearReader();
        private readonly MisreadCorrection _misreads = new MisreadCorrection();
        private GearCheck _check = new GearCheck();
        private double? _wanted;
        private double _sent;
        private long _gearSinceMs;
        private long _shiftedUntilMs = long.MinValue / 4;

        /// <summary>Gear the chain is in (chainring ÷ cog), null while not known.</summary>
        public double? ChainGear => _chain.Gear;

        /// <summary>The chain gear was read since the app started, not only remembered.</summary>
        public bool IsChainGearMeasured => _chain.IsMeasured;

        /// <summary>The hardest virtual gear that can be felt with the chain where it is, null while not known.</summary>
        public double? HardestGear => ChainGear * CutOff;

        /// <summary>By how much the gear is made bigger at the moment because the trainer misreads the cadence (1 = not at all).</summary>
        public double Correction { get; private set; } = 1;

        /// <summary>Starts from the chain gear of an earlier ride.</summary>
        public void Remember(double chainGear) => _chain.Remember(chainGear);

        /// <summary>Every cadence value of the trainer as reported, with the power of that moment.</summary>
        public void OnCadence(long nowMs, double reportedRpm, double powerW) => _misreads.Add(nowMs, reportedRpm, powerW, _wanted ?? ChainGear ?? 1);

        /// <summary>Every Cycling Power measurement of the trainer; returns true if the chain gear became known or changed.</summary>
        public bool OnCyclingPower(long nowMs, CyclingPowerMeasurement measurement, double? cadenceRpm)
        {
            double? ratio = _ratio.Update(measurement);
            if (!ratio.HasValue || !(cadenceRpm >= MinCadenceRpm) || measurement.PowerW < MinPowerW || _misreads.Disturbs) return false;
            if (!_wanted.HasValue) return nowMs - _shiftedUntilMs >= AfterShiftingMs && _chain.Add(ratio.Value);

            if (nowMs - _gearSinceMs < GearSettledMs) return false;
            _check.Add(_wanted.Value, ratio.Value);

            // A virtual gear shows the chain gear only at the limit: less than sent arrives.
            if (ratio.Value < _sent * (1 - GearCheck.Tolerance)) return ratio.Value >= LowestLimit && _chain.Add(ratio.Value / CutOff);

            // The hardest gear is sent bigger than the supposed limit: if the trainer does even that, the limit is higher.
            if (_sent > HardestGear * (1 + GearCheck.Tolerance)) return _chain.Add(ratio.Value / CutOff, atLeast: true);

            _chain.Confirm();
            return false;
        }

        /// <summary>Virtual gears are on: the ratio to send now for the gear <paramref name="wanted"/>.</summary>
        public double Shift(long nowMs, double wanted)
        {
            if (!_wanted.HasValue) _check = new GearCheck();
            if (_wanted != wanted) _gearSinceMs = nowMs;
            _wanted = wanted;
            _sent = wanted >= HardestGear * 0.985 ? wanted * Reserve : wanted;
            Correction = _misreads.At(nowMs, wanted >= HardestGear * NearLimit);
            return Math.Min(LargestRatio, Math.Round(_sent * Correction, 3));
        }

        /// <summary>
        /// Virtual gears are off again (ERG, plain slope or the ride is over); returns what the trainer made of them, for the log
        /// (null if there was nothing to check).
        /// </summary>
        public string? Stop(long nowMs)
        {
            if (!_wanted.HasValue) return null;
            _wanted = null;
            _shiftedUntilMs = nowMs;
            Correction = 1;
            return _check.Summary();
        }

        /// <summary>The connection was lost.</summary>
        public void OnDisconnected()
        {
            _ratio.Reset();
            _misreads.Reset();
        }
    }
}
