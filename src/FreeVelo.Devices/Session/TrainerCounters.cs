using System;

namespace FreeVelo.Devices.Session
{
    /// <summary>What was ridden while nothing came from the trainer (averages, from its own counters).</summary>
    public readonly struct MissedRiding
    {
        public MissedRiding(double seconds, double endedAgoS, int powerW, int cadenceRpm)
        {
            Seconds = seconds;
            EndedAgoS = endedAgoS;
            PowerW = powerW;
            CadenceRpm = cadenceRpm;
        }

        /// <summary>From the last message before the silence to the first one after it.</summary>
        public double Seconds { get; }

        /// <summary>How long ago the silence ended.</summary>
        public double EndedAgoS { get; }

        public int PowerW { get; }

        public int CadenceRpm { get; }
    }

    /// <summary>
    /// A trainer counts on while the radio link is disturbed: crank and wheel turns (Cycling Power) and, with FE-C, the sum of
    /// all the power values it ever sent and how many they were. So the first messages after a silence tell exactly how much was
    /// ridden meanwhile. The sum starts again at 0 every now and then (after 42 s at 600 W), so what the trainer was told before
    /// has to help: it holds an ERG target by itself, and a simulated road takes a certain power at the speed ridden.
    /// </summary>
    public sealed class TrainerCounters
    {
        /// <summary>
        /// A Neo 2 adds up its power this often: 2.58 times a second on average in eight recorded rides, 2.2 to 2.8 within any
        /// minute. Used until enough was seen of the trainer itself.
        /// </summary>
        private const double UsualUpdatesPerS = 2.58;

        private const double EnoughSeenS = 60;

        /// <summary>In a disturbance, messages arrive up to this much late.</summary>
        private const double LateS = 10;

        /// <summary>Two messages further apart than this say nothing about how often the trainer usually sends.</summary>
        private const long SteadyMs = 3000;

        /// <summary>After a silence all the counters are back within this time (while the radio is still bad), or one of them stays away.</summary>
        private const long AllBackMs = 15_000;

        /// <summary>Nobody turns the cranks faster on average: the trainer was switched off and counts from 0 again.</summary>
        private const double MaxRpm = 160;

        private const double CrankClockS = 64;

        /// <summary>Distance per wheel turn in a Neo's own speed and counters.</summary>
        private const double WheelM = 2.128;

        private (long Ms, byte Updates, ushort Sum)? _power;
        private (long Ms, ushort Turns, ushort Time, uint? Wheel)? _cranks;
        private double _steadyS;
        private int _steadyUpdates;
        private Silence? _silence;

        private sealed class Silence
        {
            public (long Ms, byte Updates, ushort Sum)? Power, PowerAfter;
            public (long Ms, ushort Turns, ushort Time, uint? Wheel) Cranks;
            public (long Ms, ushort Turns, ushort Time, uint? Wheel)? CranksAfter;
            public double PowerW, CadenceRpm;
            public Func<double, double>? RoadPower;
        }

        /// <summary>FE-C page 0x19: number of power values so far (starts again at 256) and their sum (65536).</summary>
        public void OnPower(long nowMs, byte updates, ushort sum)
        {
            if (_power is { } last && nowMs - last.Ms <= SteadyMs)
            {
                _steadyS += (nowMs - last.Ms) / 1000.0;
                _steadyUpdates += (byte)(updates - last.Updates);
            }

            _power = (nowMs, updates, sum);
            if (_silence != null) _silence.PowerAfter ??= _power;
        }

        /// <summary>
        /// Cycling Power: crank turns so far (starts again at 65536) and the time of the last one (1/1024 s, 64 s), wheel turns.
        /// </summary>
        public void OnTurns(long nowMs, ushort crankTurns, ushort crankTime, uint? wheelTurns)
        {
            _cranks = (nowMs, crankTurns, crankTime, wheelTurns);
            if (_silence != null) _silence.CranksAfter ??= _cranks;
        }

        /// <summary>Nothing comes from the trainer any more.</summary>
        /// <param name="powerW">The ERG target that it holds, or what was ridden last.</param>
        /// <param name="cadenceRpm">Cadence before.</param>
        /// <param name="roadPower">
        /// The road that it simulates: power (W) that it takes to keep a speed (m/s). Null while it holds an ERG target.
        /// </param>
        public void Lost(double powerW, double cadenceRpm, Func<double, double>? roadPower)
        {
            if (_silence != null)
            {
                // Hardly back and gone again: one long silence.
                _silence.PowerAfter = null;
                _silence.CranksAfter = null;
            }
            else if (_cranks.HasValue && cadenceRpm > 0)
            {
                _silence = new Silence { Power = _power, Cranks = _cranks.Value, PowerW = powerW, CadenceRpm = cadenceRpm, RoadPower = roadPower };
            }
        }

        /// <summary>Once after a silence, as soon as the counters are back: what was ridden meanwhile. Null if they don't tell.</summary>
        public MissedRiding? Back(long nowMs)
        {
            if (!(_silence is { } s)) return null;
            if (s.CranksAfter is { } cranks && (s.PowerAfter.HasValue || !s.Power.HasValue))
            {
                _silence = null;
                return Count(nowMs, s, cranks);
            }

            long? first = s.PowerAfter?.Ms ?? s.CranksAfter?.Ms;
            if (first.HasValue && nowMs - first.Value > AllBackMs) _silence = null;
            return null;
        }

        /// <summary>Another trainer.</summary>
        public void Reset()
        {
            _power = null;
            _cranks = null;
            _silence = null;
            _steadyS = _steadyUpdates = 0;
        }

        private MissedRiding? Count(long nowMs, Silence s, (long Ms, ushort Turns, ushort Time, uint? Wheel) cranks)
        {
            // The time of the last turn is exact, but its clock starts again every 64 s; and if the rider stopped at some
            // point, it is older than the message.
            double arrivedS = (cranks.Ms - s.Cranks.Ms) / 1000.0, turnedS = (ushort)(cranks.Time - s.Cranks.Time) / 1024.0;
            while (turnedS + CrankClockS <= arrivedS + LateS) turnedS += CrankClockS;
            double seconds = Math.Max(1, Math.Max(turnedS, arrivedS - (SteadyMs / 1000.0)));
            double rpm = (ushort)(cranks.Turns - s.Cranks.Turns) * 60 / seconds;
            if (rpm > MaxRpm) return null;

            double watts = s.PowerW * Math.Min(1, rpm / s.CadenceRpm);
            long from = s.Cranks.Ms, to = cranks.Ms;
            if (s.Power is { } before && s.PowerAfter is { } after)
            {
                (from, to) = (before.Ms, after.Ms);
                double perS = _steadyS >= EnoughSeenS ? _steadyUpdates / _steadyS : UsualUpdatesPerS;
                double updates = Unwrap((byte)(after.Updates - before.Updates), 256, perS * (to - from) / 1000);
                if (updates > 0)
                {
                    if (s.RoadPower != null && cranks.Wheel - s.Cranks.Wheel is { } turns) watts = s.RoadPower(turns * WheelM / seconds);
                    watts = Unwrap((ushort)(after.Sum - before.Sum), 65536, watts * updates) / updates;
                }
            }

            return new MissedRiding((to - from) / 1000.0, (nowMs - to) / 1000.0, (int)Math.Round(watts), (int)Math.Round(rpm));
        }

        /// <summary>A counter that starts again at <paramref name="size"/>: its value closest to the expected one.</summary>
        private static double Unwrap(int counted, int size, double expected) =>
            counted + (size * Math.Max(0, Math.Round((expected - counted) / size)));
    }
}
