using System;

namespace FreeVelo.Core.Physics
{
    /// <summary>
    /// 24 virtual gears (ratio chainring ÷ cog), evenly spaced from <see cref="LowestRatio"/> to <see cref="Highest"/>.
    /// The chain stays in one real gear. A trainer that shifts itself gets the ratio as it is and may have a limit
    /// (<see cref="Fit"/>); for other trainers the bike is assumed to be in a middle gear (about 50×23, ratio ≈ 2.2 =
    /// <see cref="ReferenceRatio"/>) and the app works out a matching grade.
    /// </summary>
    public sealed class VirtualGears
    {
        public const int DefaultCount = 24;
        public const double LowestRatio = 0.75;
        public const double HighestRatio = 5.5;

        /// <summary>First gear of a ride on a trainer that shifts itself: 27 km/h at 90 rpm (Zwift starts in it, too).</summary>
        public const double StartRatio = 2.4;

        /// <summary>
        /// A hardest gear below this is too easy to go all out on the flat: at 110 rpm it takes 56 km/h, about 900 W.
        /// </summary>
        public const double SprintRatio = 4.0;

        public const double WheelCircumferenceM = 2.105; // 700×25c
        public const double MinGrade = -10;
        public const double MaxGrade = 20;

        private readonly double[] _ratios;

        public VirtualGears(int count = DefaultCount, double referenceRatio = 2.2)
        {
            _ratios = new double[Math.Max(2, count)];
            Spread(HighestRatio);
            ReferenceRatio = referenceRatio;
            Gear = NearestGear(referenceRatio);
        }

        public int Count => _ratios.Length;

        /// <summary>Ratio of the hardest gear.</summary>
        public double Highest { get; private set; }

        /// <summary>Ratio of the real gear the bike stays in, for trainers that cannot shift themselves.</summary>
        public double ReferenceRatio { get; }

        /// <summary>Current gear, 0 = easiest.</summary>
        public int Gear { get; private set; }

        public double Ratio => _ratios[Gear];

        /// <summary>The hardest gear is on.</summary>
        public bool IsHardest => Gear == Count - 1;

        /// <summary>Virtual speed / trainer speed (trainers that cannot shift themselves).</summary>
        public double Factor => Ratio / ReferenceRatio;

        public double RatioOf(int gear) => _ratios[Math.Max(0, Math.Min(Count - 1, gear))];

        /// <summary>
        /// Spreads the gears up to a new hardest ratio, so that every one of them can be felt on a trainer that goes no
        /// further. The resistance stays: the gear closest to the present ratio is on afterwards (with another number).
        /// Differences of up to 1 % are ignored, nobody feels them.
        /// </summary>
        /// <param name="highest">The hardest ratio that the trainer can do.</param>
        /// <param name="isRidden">
        /// The trainer is doing the present gear. If it turns out to go further than thought, it already does so in the
        /// hardest gear, so that one stays on.
        /// </param>
        /// <returns>True if the gears changed.</returns>
        public bool Fit(double highest, bool isRidden = false)
        {
            highest = Math.Max(2 * LowestRatio, Math.Min(HighestRatio, highest));
            if (Math.Abs((highest / Highest) - 1) < 0.01) return false;
            double ratio = isRidden && IsHardest && highest > Highest ? highest : Ratio;
            Spread(highest);
            Gear = NearestGear(ratio);
            return true;
        }

        private void Spread(double highest)
        {
            Highest = highest;
            for (int i = 0; i < Count; i++) _ratios[i] = LowestRatio * Math.Pow(highest / LowestRatio, i / (double)(Count - 1));
        }

        /// <summary>Shifts by <paramref name="steps"/> (positive = harder); returns true if the gear changed.</summary>
        public bool Shift(int steps)
        {
            int g = Math.Max(0, Math.Min(Count - 1, Gear + steps));
            if (g == Gear) return false;
            Gear = g;
            return true;
        }

        public void Set(int gear) => Gear = Math.Max(0, Math.Min(Count - 1, gear));

        public int NearestGear(double ratio)
        {
            int best = 0;
            for (int i = 1; i < Count; i++)
            {
                if (Math.Abs(_ratios[i] - ratio) < Math.Abs(_ratios[best] - ratio)) best = i;
            }

            return best;
        }

        /// <summary>
        /// Road resistance force (N) at a speed: slope + rolling + air, as the trainer computes it.
        /// <paramref name="cw"/> = ρ·CdA (kg/m, the trainer protocols' wind resistance coefficient): air = ½·cw·v².
        /// </summary>
        public static double RoadForce(double gradePercent, double speedMps, double massKg, double crr, double cw)
        {
            double theta = Math.Atan(gradePercent / 100.0);
            return (massKg * RiderPhysics.Gravity * (Math.Sin(theta) + (crr * Math.Cos(theta)))) + (0.5 * cw * speedMps * speedMps);
        }

        /// <summary>
        /// For trainers without built-in virtual shifting: the grade to send so that the trainer, which itself computes slope + rolling
        /// + air at its own speed, brakes like the road at the virtual speed (force × factor, since the virtual gear moves
        /// the bike factor times as far per pedal turn).
        /// </summary>
        public double EffectiveGrade(double gradePercent, double trainerSpeedMps, double massKg, double crr, double cw)
        {
            double k = Factor;
            double v = Math.Max(0, trainerSpeedMps);
            double wanted = k * RoadForce(gradePercent, v * k, massKg, crr, cw);
            double slopeAndRolling = (wanted - (0.5 * cw * v * v)) / (massKg * RiderPhysics.Gravity);
            double grade = (slopeAndRolling - crr) * 100.0; // small-angle: sin θ ≈ tan θ
            return Math.Max(MinGrade, Math.Min(MaxGrade, Math.Round(grade, 1)));
        }

        /// <summary>Virtual speed for a cadence in the current gear.</summary>
        public double VirtualSpeed(double cadenceRpm) => Math.Max(0, cadenceRpm) / 60.0 * Ratio * WheelCircumferenceM;
    }
}
