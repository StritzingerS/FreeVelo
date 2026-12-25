using FreeVelo.Devices.CyclingPower;
using FreeVelo.Devices.Tacx;

namespace FreeVelo.Devices.Tests;

/// <summary>The parts of the Neo's virtual shifting one by one (the whole: <see cref="NeoRideTests"/>).</summary>
public class NeoShiftingTests
{
    // ------------------------------------------------------------------ gear from the counters

    [Fact]
    public void RatioComesFromTheWheelAndCrankCounters()
    {
        var calculator = new GearRatioCalculator();
        Assert.Null(calculator.Update(Cps(1000, 0, 500, 0)));
        Assert.Null(calculator.Update(Cps(1001, 1000, null, null))); // no crank data in this packet
        Assert.Null(calculator.Update(Cps(1002, 2000, 500, 0))); // no crank turn yet

        // 3 wheel turns in 1 s, 90 rpm: 28×14
        Assert.Equal(2.0, calculator.Update(Cps(1003, 2048, 501, 683))!.Value, 0.01);
        Assert.Equal(2.0, calculator.Update(Cps(1009, 6144, 504, 2731))!.Value, 0.01);
    }

    [Fact]
    public void CountersMayWrapAround()
    {
        var calculator = new GearRatioCalculator();
        calculator.Update(Cps(uint.MaxValue - 1, 65000, 65535, 65500));
        Assert.Equal(3.0, calculator.Update(Cps(1, 1512, 0, 988))!.Value, 0.01); // 3 wheel turns and 1 crank turn in the same second
    }

    [Fact]
    public void PausesAndReconnectsGiveNoRatio()
    {
        var calculator = new GearRatioCalculator();
        calculator.Update(Cps(1000, 0, 500, 0));
        Assert.Null(calculator.Update(Cps(1030, 20480, 501, 10240))); // 10 s without a crank turn
        calculator.Reset();
        Assert.Null(calculator.Update(Cps(5, 100, 5, 100)));
        Assert.Equal(2.0, calculator.Update(Cps(8, 2148, 6, 783))!.Value, 0.01);
    }

    private static CyclingPowerMeasurement Cps(uint wheel, int wheelTime, ushort? crank, int? crankTime)
    {
        var data = new List<byte> { (byte)(crank.HasValue ? 0x30 : 0x10), 0, 150, 0 };
        data.AddRange(BitConverter.GetBytes(wheel));
        data.AddRange(BitConverter.GetBytes((ushort)wheelTime));
        if (crank.HasValue)
        {
            data.AddRange(BitConverter.GetBytes(crank.Value));
            data.AddRange(BitConverter.GetBytes((ushort)crankTime!.Value));
        }

        Assert.True(CyclingPowerMeasurement.TryParse(data.ToArray(), out var m));
        return m!;
    }

    // ------------------------------------------------------------------ chain gear

    [Fact]
    public void ChainGearIsKnownAfterHalfAMinute()
    {
        var reader = new ChainGearReader();
        Assert.False(Feed(reader, 1.867, 24));
        Assert.Null(reader.Gear);
        Assert.True(Feed(reader, 1.867, 1));
        Assert.Equal(1.867, reader.Gear!.Value, 0.02);
        Assert.True(reader.IsMeasured);
    }

    [Theory]
    [InlineData(1.0 / 0.92, 38)] // Neo in the ride of 2026-11-18: a steady 8 % too few rpm for 38 s
    [InlineData(0.92, 32)] // and 8 % too many for 32 s, 2026-11-11
    [InlineData(2.0, 45)] // half the cadence for 45 s
    [InlineData(3.0, 45)] // a third
    [InlineData(1.12, 12)] // 2026-12-21, 18:59:08
    [InlineData(1.15, 5)] // 2026-11-18
    [InlineData(0.86, 7)] // 2026-11-11
    [InlineData(0.9, 8)] // and 8 minutes later
    public void SteadyMisreadsAreNoOtherCog(double factor, int seconds)
    {
        var reader = new ChainGearReader();
        Feed(reader, 1.867, 60);
        Assert.False(Feed(reader, 1.867 * factor, seconds));
        Assert.False(Feed(reader, 1.867, 100));
        Assert.Equal(1.867, reader.Gear!.Value, 0.02);
    }

    [Theory]
    [InlineData(28.0 / 18, 13)] // 28×15 → 28×18: 17 % less
    [InlineData(28.0 / 13, 13)]
    [InlineData(28.0 / 11, 13)]
    [InlineData(28.0 / 21, 13)]
    [InlineData(28.0 / 17, 30)] // 12 % less, as from the 21 to the 24 in the all-out minute of 2026-12-21
    [InlineData(28.0 / 16, 125)] // only one tooth: could be a misread, so it takes two minutes
    [InlineData(28.0 / 14, 125)]
    public void AnotherCogIsNoticed(double gear, int within)
    {
        var reader = new ChainGearReader();
        Feed(reader, 1.867, 200);
        Assert.True(Feed(reader, gear, within));
        Assert.Equal(gear, reader.Gear!.Value, 0.03);
    }

    [Fact]
    public void TheFormerGearDoesNotComeBackWithTheNextOddReading()
    {
        var reader = new ChainGearReader();
        Feed(reader, 1.867, 200);
        Assert.True(Feed(reader, 2.545, 13));
        foreach (double odd in new[] { 2.3, 5.1, 1.867, 3.2 }) Assert.False(reader.Add(odd));
        Assert.Equal(2.545, reader.Gear!.Value, 0.03);
    }

    [Fact]
    public void ARememberedGearHoldsUntilThereIsEvidence()
    {
        var reader = new ChainGearReader();
        reader.Remember(1.867);
        Assert.Equal(1.867, reader.Gear);
        Assert.False(reader.IsMeasured);
        Assert.True(Feed(reader, 1.85, 30)); // the same cog: from now on measured
        Assert.True(reader.IsMeasured);
        reader.Remember(1.2); // too late
        Assert.Equal(1.85, reader.Gear!.Value, 0.03);
    }

    /// <summary>Readings scatter by ±1.5 %, every tenth is nonsense; true if the reader reported a gear.</summary>
    private static bool Feed(ChainGearReader reader, double ratio, int readings)
    {
        var random = new Random(3);
        bool reported = false;
        for (int i = 0; i < readings; i++) reported |= reader.Add(i % 10 == 9 ? ratio * (1.2 + random.NextDouble()) : ratio * (1 + ((random.NextDouble() - 0.5) * 0.03)));
        return reported;
    }

    // ------------------------------------------------------------------ misreads

    [Fact]
    public void MisreadIsCorrectedWhenTheNeoReactsToIt()
    {
        var misreads = new MisreadCorrection();
        // Real cadence 90, reported 45 from second 10 to second 16.
        var corrected = Correct(misreads, t => t is >= 10 and < 16 ? 45 : 90, false).Where(c => c.Factor > 1).ToList();
        Assert.All(corrected, c => Assert.Equal(2, c.Factor, 0.051));
        Assert.InRange(corrected[0].T, 13.9, 14.6); // felt 0.4 s later: 4.5 s after it began
        Assert.InRange(corrected[^1].T, 19.6, 20.4);
        Assert.False(misreads.Disturbs);
    }

    [Fact]
    public void ShortMisreadIsIgnored()
    {
        var misreads = new MisreadCorrection();
        Assert.All(Correct(misreads, t => t is >= 10 and < 12.5 ? 45 : 90, false), c => Assert.Equal(1, c.Factor));
    }

    [Fact]
    public void AtTheLimitItIsCorrectedAtOnceAndForLonger()
    {
        var corrected = Correct(new MisreadCorrection(), t => t is >= 10 and < 12.5 ? 45 : 90, true).Where(c => c.Factor > 1).ToList();
        Assert.InRange(corrected[0].T, 10, 10.3);
        Assert.InRange(corrected[^1].T, 21, 22);
    }

    [Fact]
    public void MisreadsInTwoStepsAndRightAfterAnotherOneAreFound()
    {
        // 93 → 68 → 50 as on the Neo; one correct value in between; then a third of the cadence.
        var corrected = Correct(new MisreadCorrection(), t => t switch { < 10 => 93, < 10.25 => 68, < 15 => 50, < 15.25 => 92, < 20 => 31, _ => 93 }, false);
        Assert.Equal(1.85, corrected.Single(c => c.T == 16).Factor, 0.051);
        Assert.Equal(3, corrected.Single(c => c.T == 21).Factor, 0.051);
        Assert.Equal(1, corrected.Single(c => c.T == 25).Factor);
    }

    [Theory]
    [InlineData(1, 1.95)] // the start of a sprint, when the Neo misreads most: 90 → 83 rpm is the gear, → 43 is not
    [InlineData(6, 1)] // six gears at once: the legs may well be that much slower
    public void AHarderGearIsAllowedToSlowTheLegsDown(int gears, double expected)
    {
        double sent = 2.5 * Math.Pow(1.078, gears);
        double reported = gears == 1 ? 43 : 58;
        var corrected = Correct(new MisreadCorrection(), t => t is >= 10 and < 16 ? reported : 90, false, gear: t => t < 9.5 ? 2.5 : sent);
        Assert.Equal(expected, corrected.Max(c => c.Factor), 0.051);
    }

    [Fact]
    public void NothingToCorrectWhenTheRiderReallySlowsDown()
    {
        NoCorrection(t => t < 10 ? 90 : 70);
        NoCorrection(t => t < 10 ? 90 : 0);
        NoCorrection(t => t < 10 ? 90 : 50, t => t < 10.5 ? 200 : 100); // the power goes too, a moment later
        NoCorrection(t => t < 10 ? 95 : Math.Max(60, 95 - ((t - 10) * 32))); // standing up: over a second, with the same power
        NoCorrection(t => t < 10 ? 115 : 77, _ => 20); // spinning without resistance (2026-12-21, 18:31:02)
        NoCorrection(t => t == 10 ? 130 : 88); // one value too high

        static void NoCorrection(Func<double, double> rpm, Func<double, double>? power = null)
        {
            var misreads = new MisreadCorrection();
            Assert.All(Correct(misreads, rpm, false, power), c => Assert.Equal(1, c.Factor));
            Assert.False(misreads.Disturbs);
        }
    }

    [Fact]
    public void AGapInTheDataIsNoMisread()
    {
        var misreads = new MisreadCorrection();
        for (int i = 0; i < 40; i++) misreads.Add(i * 250, 90, 200, 2.5);
        for (int i = 46; i < 90; i++)
        {
            misreads.Add(i * 250, 50, 200, 2.5); // 1.75 s later
            Assert.Equal(1, misreads.At(i * 250, false));
        }
    }

    /// <summary>40 s with the reported cadence; unless given, the power stays, as the resistance does, and so does the gear.</summary>
    private static List<(double T, double Factor)> Correct(
        MisreadCorrection misreads, Func<double, double> reportedRpm, bool atTheLimit, Func<double, double>? power = null, Func<double, double>? gear = null)
    {
        var result = new List<(double, double)>();
        for (int i = 0; i < 160; i++)
        {
            double t = i / 4.0, rpm = reportedRpm(t);
            misreads.Add(i * 250, rpm, power?.Invoke(t) ?? (rpm > 0 ? 200 : 0), gear?.Invoke(t) ?? 2.5);
            result.Add((t, misreads.At(i * 250, atTheLimit)));
        }

        return result;
    }

    // ------------------------------------------------------------------ gear check

    [Fact]
    public void GearCheckNamesTheGearsThatWereNotDone()
    {
        var check = new GearCheck();
        Assert.Null(check.Summary());
        for (int i = 0; i < 30; i++) check.Add(3.9, 3.0 + (0.01 * (i % 3)));
        for (int i = 0; i < 20; i++) check.Add(2.49, 2.51);
        for (int i = 0; i < 4; i++) check.Add(3.1, 2.0); // too short to say anything
        Assert.Equal("1 of 2 not as sent: 2.49→2.51 (20 s), 3.90→3.01 ✗ (30 s)", check.Summary());
        Assert.Equal(new[] { true, false }, check.Results.Select(r => r.IsDone));
    }
}
