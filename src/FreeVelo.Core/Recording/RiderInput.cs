using System;

namespace FreeVelo.Core.Recording
{
    /// <summary>
    /// What the rider does at the moment, and whether the ride waits for them. No power and no cadence mean that they have
    /// stopped. No data at all means something else: the radio link to the trainer is disturbed while they pedal on (45 s on
    /// 25 Dec 2026, the trainer went on holding its target by itself). Then the ride goes on with what they did last.
    /// </summary>
    public sealed class RiderInput
    {
        /// <summary>The ride pauses when the rider has not pedalled for this long.</summary>
        public const double PauseAfterS = 3;

        /// <summary>
        /// Without data the ride goes on for this long. A stuck link is noticed and set up again in under a minute; a trainer
        /// that stays away is switched off or broken.
        /// </summary>
        public const double RideOnS = 120;

        private const double RecentS = 3;

        private double _stoppedS;
        private double _missingS;
        private double _recentW;
        private double _lastW;
        private bool _pedalled;
        private bool _holdsTarget;

        /// <summary>Power to ride with: as reported, or estimated (<see cref="IsEstimated"/>).</summary>
        public double PowerW { get; private set; }

        public double CadenceRpm { get; private set; }

        /// <summary>
        /// Power and cadence for the recording: as reported, and while the trainer is silent the ERG target that it goes on
        /// holding. Without a target nobody knows (null): a guess could become a best value or an FTP that was never ridden.
        /// </summary>
        public (int? PowerW, int? CadenceRpm) ToRecord { get; private set; }

        /// <summary>The trainer is silent although the rider was pedalling: power and cadence are not known.</summary>
        public bool IsEstimated { get; private set; }

        /// <summary>The ride waits: the rider has stopped, or the trainer has been silent for too long.</summary>
        public bool IsWaiting { get; private set; }

        /// <summary>One step of the ride.</summary>
        /// <param name="dt">Seconds since the last one.</param>
        /// <param name="powerW">Reported power, null when no device sends any.</param>
        /// <param name="cadenceRpm">Reported cadence, null when no device sends any.</param>
        /// <param name="ergTargetW">What the trainer was told to hold, null outside of ERG blocks.</param>
        /// <param name="hasTrainer">
        /// A trainer is in use. It sends all the time, also when nobody pedals, so its silence means nothing about the rider. (A
        /// power meter may just stop sending when the cranks stand still.)
        /// </param>
        public void Step(double dt, int? powerW, double? cadenceRpm, int? ergTargetW, bool hasTrainer)
        {
            bool missing = hasTrainer && !powerW.HasValue && !cadenceRpm.HasValue && _pedalled;
            if (missing)
            {
                // The trainer gets no new target now, so what it held at first stays the best guess.
                if (!IsEstimated) (_lastW, _holdsTarget) = (ergTargetW ?? _recentW, ergTargetW.HasValue);
                _missingS += dt;
                bool tooLong = _missingS > RideOnS;
                PowerW = tooLong ? 0 : _lastW;
                if (tooLong) CadenceRpm = 0;
            }
            else
            {
                _missingS = 0;
                PowerW = powerW ?? 0;
                CadenceRpm = cadenceRpm ?? 0;
                _pedalled = PowerW > 0 || CadenceRpm > 0;
                _recentW += (PowerW - _recentW) * Math.Min(1, dt / RecentS);
            }

            ToRecord = !missing ? (powerW, Rounded(cadenceRpm)) : _holdsTarget ? (Rounded(PowerW), Rounded(CadenceRpm)) : ((int?)null, (int?)null);
            IsEstimated = missing;
            _stoppedS = _pedalled ? 0 : _stoppedS + dt;
            IsWaiting = _stoppedS >= PauseAfterS || _missingS > RideOnS;
        }

        /// <summary>A new ride starts.</summary>
        public void Reset()
        {
            _stoppedS = _missingS = _recentW = _lastW = 0;
            _pedalled = IsEstimated = IsWaiting = false;
            PowerW = CadenceRpm = 0;
            ToRecord = default;
        }

        private static int? Rounded(double? value) => value.HasValue ? (int?)Math.Round(value.Value) : null;
    }
}
