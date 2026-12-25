using FreeVelo.Core.Physics;

namespace FreeVelo.Core.Tests;

public class VirtualGearTests
{
    private const double Mass = 83, Crr = 0.004, Cw = 0.51; // ρ·CdA, as sent to the trainer

    [Fact]
    public void TwentyFourGearsAroundTheReference()
    {
        var gears = new VirtualGears();
        Assert.Equal(24, gears.Count);
        Assert.Equal(0.75, gears.RatioOf(0), 3);
        Assert.Equal(5.5, gears.RatioOf(23), 3);
        Assert.InRange(gears.Factor, 0.9, 1.1); // starts next to the real gear
        Assert.True(gears.Shift(+1));
        Assert.True(gears.Factor > 1);
        gears.Set(0);
        Assert.False(gears.Shift(-1));
    }

    [Fact]
    public void GearsSpreadUpToWhatTheTrainerCanDo()
    {
        // Tacx Neo with the chain on 28×15: nothing above 4.2 – instead of six dead gears, 24 closer ones.
        var gears = new VirtualGears();
        gears.Set(gears.NearestGear(2.4));
        double before = gears.Ratio;
        Assert.True(gears.Fit(4.2));
        Assert.Equal(24, gears.Count);
        Assert.Equal(0.75, gears.RatioOf(0), 3);
        Assert.Equal(4.2, gears.RatioOf(23), 3);
        Assert.InRange(gears.Ratio / before, 0.96, 1.04); // no jump in the resistance
        for (int g = 1; g < gears.Count; g++) Assert.Equal(1.078, gears.RatioOf(g) / gears.RatioOf(g - 1), 3);
        Assert.False(gears.IsHardest);
        gears.Set(99);
        Assert.True(gears.IsHardest);

        // The same again or hardly different: nothing changes.
        Assert.False(gears.Fit(4.2));
        Assert.False(gears.Fit(4.21));
        Assert.Equal(4.2, gears.Ratio, 3);

        // The chain went to a smaller cog: more to get, but the present gear stays.
        Assert.True(gears.Fit(4.85));
        Assert.InRange(gears.Ratio, 4.1, 4.35);
        Assert.Equal(4.85, gears.Highest, 3);

        // Noticed while riding in the hardest gear: the trainer goes that far already, so nothing may give way.
        gears.Set(23);
        Assert.True(gears.Fit(5.3, isRidden: true));
        Assert.Equal(5.3, gears.Ratio, 3);
        gears.Set(20);
        before = gears.Ratio;
        Assert.True(gears.Fit(5.5, isRidden: true)); // any other gear is ridden exactly as it is
        Assert.InRange(gears.Ratio / before, 0.96, 1.04);
    }

    [Theory]
    [InlineData(9.0, 5.5)] // 50×11: more than anybody needs
    [InlineData(1.0, 1.5)] // a wrong reading must not squeeze all gears into one
    public void GearRangeStaysReasonable(double limit, double highest)
    {
        var gears = new VirtualGears();
        gears.Fit(limit);
        Assert.Equal(highest, gears.Highest, 3);
        Assert.Equal(highest, gears.RatioOf(23), 3);
        Assert.InRange(gears.Gear, 0, 23);
    }

    [Fact]
    public void ReferenceGearSendsTheRealGrade()
    {
        var gears = new VirtualGears(referenceRatio: new VirtualGears().RatioOf(11));
        gears.Set(11);
        Assert.Equal(3.0, gears.EffectiveGrade(3, 8, Mass, Crr, Cw), 1);
    }

    [Fact]
    public void HarderGearMeansMoreResistanceAtTheSameTrainerSpeed()
    {
        var gears = new VirtualGears();
        double inReference = gears.EffectiveGrade(2, 8, Mass, Crr, Cw);
        gears.Shift(+4);
        double harder = gears.EffectiveGrade(2, 8, Mass, Crr, Cw);
        gears.Shift(-8);
        double easier = gears.EffectiveGrade(2, 8, Mass, Crr, Cw);
        Assert.True(harder > inReference + 1, $"{harder} vs {inReference}");
        Assert.True(easier < inReference - 1, $"{easier} vs {inReference}");

        // Power at the trainer = the road's power at the virtual speed
        gears.Set(16);
        double v = 8, k = gears.Factor;
        double trainerPower = VirtualGears.RoadForce(gears.EffectiveGrade(2, v, Mass, Crr, Cw), v, Mass, Crr, Cw) * v;
        double roadPower = VirtualGears.RoadForce(2, v * k, Mass, Crr, Cw) * v * k;
        Assert.InRange(trainerPower / roadPower, 0.97, 1.03);
    }

    [Fact]
    public void VirtualSpeedFollowsCadenceAndGear()
    {
        var gears = new VirtualGears();
        gears.Set(gears.NearestGear(50.0 / 17)); // ≈ 50×17
        Assert.InRange(gears.VirtualSpeed(90) * 3.6, 34, 36); // 90 rpm in 50×17 ≈ 35 km/h
        Assert.True(gears.VirtualSpeed(70) < gears.VirtualSpeed(90));
    }
}
