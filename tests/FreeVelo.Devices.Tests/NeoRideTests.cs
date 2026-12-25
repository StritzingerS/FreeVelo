using Xunit.Abstractions;

namespace FreeVelo.Devices.Tests;

/// <summary>
/// Free rides with virtual gears on the <see cref="VirtualNeo"/>: does the rider get at the pedals what the app promises,
/// and what a bike on the road would give? With an uneven stroke, in every chain gear, and through cadence misreads.
/// </summary>
public class NeoRideTests
{
    private readonly ITestOutputHelper _output;

    public NeoRideTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData(28.0 / 15, 0.8, 0.08)]
    [InlineData(28.0 / 15, 0.0, 0.0)] // a perfectly round stroke
    [InlineData(28.0 / 15, 1.0, 0.3)] // stamping, one leg far stronger
    [InlineData(28.0 / 18, 0.8, 0.08)]
    [InlineData(28.0 / 21, 0.8, 0.08)]
    [InlineData(50.0 / 23, 0.8, 0.08)]
    public void EveryGearFeelsLikeTheSameGearOnTheRoad(double chainGear, double uneven, double limp)
    {
        var ride = new VirtualRide(chainGear) { Rider = { Uneven = uneven, Limp = limp } };
        ride.Erg(150, 110);
        double before = 0;
        for (int g = 0; g < ride.Gears.Count; g++)
        {
            ride.Gears.Set(g);
            ride.GradePercent = ride.Gears.Ratio < 1.6 ? 7 : 0;
            ride.PressFor(80);
            ride.Free(120);
            var (applied, rpm, power, speed) = ride.Last(15);
            var road = VirtualRide.OnTheRoad(ride.Rider, ride.Gears.Ratio, ride.GradePercent);
            _output.WriteLine($"gear {g + 1,2}: {ride.Gears.Ratio:0.00} -> {applied:0.00}   {rpm:0} rpm {power:0} W {speed * 3.6:0.0} km/h   road {road.Rpm:0} rpm {road.PowerW:0} W {road.SpeedMps * 3.6:0.0} km/h");
            Assert.InRange(applied / ride.Gears.Ratio, 0.985, 1.015);
            Assert.InRange(rpm / road.Rpm, 0.97, 1.03);
            Assert.InRange(power / road.PowerW, 0.95, 1.05);
            Assert.True(applied > before * 1.04, $"gear {g + 1} feels like gear {g}");
            before = applied;
        }

        // The hardest gear is the hardest one that the Neo can do in this chain gear.
        Assert.Equal(Math.Min(5.5, VirtualNeo.CutOff * chainGear), ride.Gears.Ratio, 0.06);
    }

    [Fact]
    public void SameLegsPushAsHardAsInTheRideWithTheEdge()
    {
        // The reference for how it should feel: a ride on the same Neo with a Garmin Edge and the real cogs. The legs of
        // that ride, on the road of that ride (0 %, 5 % on the climb), in the virtual gear closest to the real one.
        var edge = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Logs", "garmin-edge-real-gears-2026-12-22.csv")).Where(l => !l.StartsWith('#')).Select(l => l.Split(','))
            .Select(p => (Power: double.Parse(p[1]), Rpm: double.Parse(p[2]), Speed: double.Parse(p[3], System.Globalization.CultureInfo.InvariantCulture))).ToList();
        var cogs = new[] { 11, 13, 15, 18, 21, 24, 28, 32 };
        const double edgeWheelM = 2.1;
        const int start = 60; // before that, the climb out of the warm-up
        var ride = new VirtualRide(28.0 / 15) { RollingResistance = 5.55 / (86 * 9.80665), WindResistance = 0.4784 };
        ride.Hub.RememberChainGear(28.0 / 15);
        ride.RecordedLegs = t =>
        {
            int i = Math.Min(edge.Count - 2, start + (int)t);
            return edge[i].Rpm + ((edge[i + 1].Rpm - edge[i].Rpm) * (t - Math.Floor(t)));
        };

        double cog = 21;
        ride.Free(edge.Count - start - 2, () =>
        {
            var now = edge[start + (int)ride.Neo.TimeS];
            double gear = now.Rpm > 50 ? now.Speed / (now.Rpm / 60 * edgeWheelM) : 0;
            foreach (int c in cogs) if (Math.Abs((28.0 / c / gear) - 1) < 0.05) cog = c;
            ride.Gears.Set(ride.Gears.NearestGear(28.0 / cog));
            ride.GradePercent = start + ride.Neo.TimeS is > 302 and < 457 ? 5 : 0;
        });

        var tens = new List<(int From, double Edge, double Virtual)>();
        for (int from = 10; from + 10 < edge.Count - start - 2; from += 10)
        {
            var part = edge.Skip(start + from).Take(10).ToList();
            if (part.All(e => e.Rpm > 60 && e.Power > 30)) tens.Add((from + start, part.Average(e => e.Power), ride.Samples.Where(s => s.T >= from && s.T < from + 10).Average(s => s.PowerW)));
        }

        foreach (var t in tens) _output.WriteLine($"{t.From,4} s: Edge {t.Edge:0} W, virtual gears {t.Virtual:0} W ({t.Virtual / t.Edge - 1:+0%;-0%})");
        var off = tens.Select(t => Math.Abs((t.Virtual / t.Edge) - 1)).OrderBy(o => o).ToList();
        _output.WriteLine($"{tens.Count} × 10 s: typically {off[off.Count / 2]:0%} off, 9 of 10 within {off[off.Count * 9 / 10]:0%}, average {tens.Average(t => t.Virtual):0} W against {tens.Average(t => t.Edge):0} W");
        Assert.True(tens.Count > 60);
        Assert.InRange(tens.Average(t => t.Virtual) / tens.Average(t => t.Edge), 0.94, 1.06);
        Assert.InRange(off[off.Count / 2], 0, 0.08);
        Assert.InRange(off[off.Count * 9 / 10], 0, 0.2);
    }

    [Theory]
    [InlineData(28.0 / 15, 4.2)]
    [InlineData(28.0 / 21, 3.0)]
    public void AllOutMinuteKeepsThePower(double chainGear, double hardest)
    {
        // As in the RPO test: easy in ERG, then everything for a minute, shifting up whenever the legs get too fast.
        var ride = new VirtualRide(chainGear);
        ride.Erg(150, 100);
        Assert.Equal(hardest, ride.Hub.HardestVirtualGear!.Value, 0.04); // known before it matters, so the app can warn

        ride.Gears.Set(ride.Gears.NearestGear(2.4));
        (ride.Rider.EffortW, ride.Rider.AtRpm, ride.Rider.LegsMaxRpm) = (850, 110, 170);
        double lastShift = ride.Neo.TimeS + 3;
        ride.Free(60, () =>
        {
            if (ride.Neo.CadenceRpm < 108 || ride.Neo.TimeS - lastShift < 1.5 || !ride.Gears.Shift(1)) return;
            lastShift = ride.Neo.TimeS;
        });

        var (applied, rpm, power, _) = ride.Last(20);
        var road = VirtualRide.OnTheRoad(ride.Rider, ride.Gears.Ratio, 0);
        double weakest = Enumerable.Range(0, 40).Min(i => ride.Samples.Where(s => s.T >= ride.Neo.TimeS - 45 + i && s.T < ride.Neo.TimeS - 40 + i).Average(s => s.PowerW));
        _output.WriteLine($"gear {ride.Gears.Gear + 1} ({ride.Gears.Ratio:0.00} -> {applied:0.00}): {rpm:0} rpm {power:0} W, weakest 5 s {weakest:0} W   road {road.Rpm:0} rpm {road.PowerW:0} W");
        Assert.InRange(applied / ride.Gears.Ratio, 0.985, 1.015);
        Assert.InRange(power / road.PowerW, 0.95, 1.05);
        Assert.True(weakest > 0.85 * power);
        if (hardest > 4) Assert.InRange(power, 750, 900); // 28×21 cannot do better than 600 W: only another cog helps
    }

    public static TheoryData<double, double, bool, double> NeoFiltersThatFitTheLogs => new()
    {
        { 2.0, 5, false, 1.5 }, // fits best
        { 1.5, 6, false, 1.5 },
        { 3.0, 3, false, 1.5 },
        { 1.5, 5, false, 1.0 },
        { 4.0, 0.3, true, 1.5 }, // an average instead of the median
        { 3.5, 2, true, 1.5 },
        { 2.5, 4, true, 1.0 },
    };

    [Theory]
    [MemberData(nameof(NeoFiltersThatFitTheLogs))]
    public void CadenceMisreadsAreHardlyFelt(double delayS, double windowS, bool averages, double followS)
    {
        foreach (double gear in new[] { 2.4, 3.3, 4.2 })
        {
            var calm = Ride(gear, 0);
            foreach (double seconds in new[] { 1, 3.2, 5, 11.4 })
            {
                // Share of the calm ride's power, 1 s averages, from the misread on.
                var share = Ride(gear, seconds).Zip(calm, (a, b) => a / b).ToList();
                double off = share.Count(s => Math.Abs(s - 1) > 0.25) * 0.25;
                _output.WriteLine($"gear {gear} misread {seconds} s: power {share.Min() - 1:0%} to {share.Max() - 1:+0%}, more than 25 % off for {off} s");
                Assert.InRange(share.Min(), 0.65, 1);
                Assert.InRange(share.Max(), 1, 1.35);
                Assert.InRange(off, 0, 0.75);
            }
        }

        List<double> Ride(double gear, double misreadS)
        {
            var ride = new VirtualRide(28.0 / 15) { Neo = { ReadingDelayS = delayS, ReadingWindowS = windowS, AveragesReading = averages, FollowS = followS } };
            ride.Hub.RememberChainGear(28.0 / 15);
            ride.Free(1);
            ride.Gears.Set(ride.Gears.NearestGear(gear));
            ride.PressFor(85);
            ride.Neo.Misread = t => t >= 90 && t < 90 + misreadS ? 0.5 : 1;
            ride.Free(119);
            var power = ride.Samples.Where(s => s.T > 89).Select(s => s.PowerW).ToList();
            return power.Skip(3).Select((_, i) => power.Skip(i).Take(4).Average()).ToList();
        }
    }

    [Theory]
    [InlineData(28.0 / 15, 28.0 / 18)] // moved to a bigger cog since the last ride: the hardest gears would be dead
    [InlineData(28.0 / 18, 28.0 / 15)] // to a smaller one: there is more to get
    [InlineData(null, 28.0 / 18)] // the very first ride with this trainer, without any ERG block
    public void FindsTheLimitWhileRidingWithVirtualGears(double? remembered, double chainGear)
    {
        var ride = new VirtualRide(chainGear);
        if (remembered.HasValue) ride.Hub.RememberChainGear(remembered.Value);
        for (int i = 0; i < 12; i++)
        {
            ride.Gears.Set(ride.Gears.Count - 1);
            ride.PressFor(85);
            ride.Free(15);
        }

        Assert.Equal(chainGear, ride.Hub.ChainGear!.Value, 0.03);
        Assert.Equal(VirtualNeo.CutOff * chainGear, ride.Gears.Ratio, 0.06);
        Assert.Equal(ride.Gears.Ratio, ride.Last(5).Applied, 0.06);
    }

    [Theory]
    [InlineData(28.0 / 11, 28.0 / 15)] // as on 2026-12-25: without noticing it, the four hardest gears are all the same
    [InlineData(28.0 / 15, 28.0 / 18)]
    [InlineData(28.0 / 15, 28.0 / 13)]
    [InlineData(28.0 / 15, 28.0 / 11)] // two cogs at once
    public void ChainMovedInAFreeRideIsNoticedInTheHardestGear(double before, double after)
    {
        var ride = new VirtualRide(before);
        ride.Erg(60, 130);
        ride.Gears.Set(ride.Gears.Count - 1);
        ride.PressFor(85);
        ride.Free(20);
        double moved = ride.Neo.TimeS, noticed = 0;
        ride.Neo.ChainGear = after;
        ride.Free(45, () =>
        {
            if (noticed == 0 && Math.Abs((ride.Hub.ChainGear!.Value / after) - 1) < 0.02) noticed = ride.Neo.TimeS - moved;
        });

        foreach (string line in ride.Log.Where(l => l.Contains("Chain gear"))) _output.WriteLine(line);
        _output.WriteLine($"noticed after {noticed:0} s");
        Assert.InRange(noticed, 1, after > before * 1.3 ? 30 : 15);
        Assert.Equal(Math.Min(5.5, VirtualNeo.CutOff * after), ride.Gears.Ratio, 0.06);
        Assert.Equal(ride.Gears.Ratio, ride.Last(5).Applied, 0.06);

        // The resistance never gives way because of it.
        var gears = ride.Samples.Where(s => s.T > moved + 6).Select(s => s.Applied).ToList();
        for (int i = 1; i < gears.Count; i++) Assert.True(gears[i] > gears[i - 1] * 0.97 && gears[i] > gears[0] * 0.95, $"{gears[i - 1]:0.00} -> {gears[i]:0.00}");
    }

    [Fact]
    public void GearCheckGoesIntoTheLogAfterTheFreeRide()
    {
        var ride = new VirtualRide(28.0 / 15);
        ride.Erg(150, 110);
        ride.Gears.Set(ride.Gears.NearestGear(2.5));
        ride.PressFor(85);
        ride.Free(30);
        ride.Gears.Shift(2);
        ride.PressFor(85);
        ride.Free(30);
        ride.Erg(5, 110);
        string line = Assert.Single(ride.Log, l => l.Contains("Gear check"));
        _output.WriteLine(line);
        Assert.EndsWith("Gear check ok: 2.49→2.49 (30 s), 2.89→2.89 (30 s)", line);
    }

    [Fact]
    public void GearCheckShowsDeadGears()
    {
        // As on 2026-12-21: remembered 28×15, but the chain is on the 21 – the log has to say that a gear did nothing.
        var ride = new VirtualRide(28.0 / 21);
        ride.Hub.RememberChainGear(28.0 / 15);
        foreach (double gear in new[] { 2.5, 3.35, 3.9 })
        {
            ride.Gears.Set(ride.Gears.NearestGear(gear));
            ride.PressFor(85);
            ride.Free(15);
        }

        ride.Erg(5, 110);
        string line = Assert.Single(ride.Log, l => l.Contains("Gear check"));
        _output.WriteLine(line);
        Assert.Contains("Gear check 1 of 3 not as sent: 2.49→2.", line);
        Assert.Matches("3\\.3[56]→3\\.0[01] ✗", line);
        Assert.DoesNotContain("3.9", line); // by then the chain was noticed: the hardest gear is 3.0 and not dead
        Assert.Equal(3.0, ride.Gears.Ratio, 0.03);
    }

    [Fact]
    public void TrainerWithoutTheLimitGetsAllGears()
    {
        // A Tacx that goes further than 2.25 × the chain gear: the hardest gear grows until 5.5 is reached.
        var ride = new VirtualRide(28.0 / 15) { Neo = { Limit = 9 } };
        ride.Erg(120, 110);
        Assert.Equal(4.2, ride.Hub.HardestVirtualGear!.Value, 0.05);
        for (int i = 0; i < 16; i++)
        {
            ride.Gears.Set(ride.Gears.Count - 1);
            ride.PressFor(75);
            ride.Free(15);
        }

        Assert.InRange(ride.Gears.Ratio, 5.4, 5.5);
        Assert.InRange(ride.Last(5).Applied / ride.Gears.Ratio, 0.98, 1.12);
    }

    [Fact]
    public void ChainMovedDuringAnErgBlockIsNoticed()
    {
        var ride = new VirtualRide(28.0 / 15);
        ride.Erg(90, 130);
        Assert.Equal(28.0 / 15, ride.Hub.ChainGear!.Value, 0.03);
        ride.Neo.ChainGear = 28.0 / 18;
        ride.Erg(60, 130);
        Assert.Equal(28.0 / 18, ride.Hub.ChainGear!.Value, 0.03);
        Assert.Equal(2, ride.Log.Count(l => l.Contains("Chain gear")));
    }
}
