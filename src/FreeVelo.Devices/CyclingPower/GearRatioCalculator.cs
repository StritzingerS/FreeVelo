namespace FreeVelo.Devices.CyclingPower
{
    /// <summary>
    /// The gear a trainer is riding in: wheel turns ÷ crank turns, from the counters in its Cycling Power data. They come
    /// with the time of the last turn, so the ratio is exact where speed ÷ cadence suffers from rounding and delays. On a
    /// Tacx Neo this is the gear the chain is in, or the virtual gear while the trainer itself shifts virtually.
    /// </summary>
    public sealed class GearRatioCalculator
    {
        /// <summary>A gap longer than this (s) means a pause or a lost connection, not a gear.</summary>
        private const double MaxGapS = 4;

        private (uint Revolutions, ushort Time)? _wheel;
        private (ushort Revolutions, ushort Time)? _crank;

        /// <summary>
        /// Feeds a measurement; returns the ratio since the last crank turn, null while there is no new one (the Neo sends
        /// crank data about once a second) or nobody pedals.
        /// </summary>
        public double? Update(CyclingPowerMeasurement m)
        {
            if (!m.CumulativeWheelRevolutions.HasValue || !m.LastWheelEventTime.HasValue
                || !m.CumulativeCrankRevolutions.HasValue || !m.LastCrankEventTime.HasValue)
            {
                return null;
            }

            var wheel = (m.CumulativeWheelRevolutions.Value, m.LastWheelEventTime.Value);
            var crank = (m.CumulativeCrankRevolutions.Value, m.LastCrankEventTime.Value);
            if (_wheel is { } w && _crank is { } c)
            {
                int turns = (ushort)(crank.Item1 - c.Revolutions);
                if (turns == 0) return null; // counted from the last turn on
                uint wheelTurns = wheel.Item1 - w.Revolutions;
                double crankS = (ushort)(crank.Item2 - c.Time) / 1024.0, wheelS = (ushort)(wheel.Item2 - w.Time) / 2048.0;
                Remember();
                if (crankS <= 0 || wheelS <= 0 || crankS > MaxGapS || wheelS > MaxGapS || wheelTurns == 0 || wheelTurns > 100 || turns > 20) return null;
                return wheelTurns / wheelS / (turns / crankS);
            }

            Remember();
            return null;

            void Remember()
            {
                _wheel = wheel;
                _crank = crank;
            }
        }

        /// <summary>Forgets the counters, e.g. after a reconnect.</summary>
        public void Reset()
        {
            _wheel = null;
            _crank = null;
        }
    }
}
