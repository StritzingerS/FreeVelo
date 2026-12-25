using FreeVelo.Core.Recording;

namespace FreeVelo.Core.Tests;

/// <summary>Has the rider stopped, or is only the radio link to the trainer disturbed?</summary>
public class RiderInputTests
{
    private const double Dt = 0.25;

    private readonly RiderInput _rider = new();

    private void For(double seconds, int? power, double? cadence, int? target = null, bool trainer = true)
    {
        for (int i = 0; i < seconds / Dt; i++) _rider.Step(Dt, power, cadence, target, trainer);
    }

    [Fact]
    public void TheRideWaitsForARiderWhoHasStopped()
    {
        Assert.False(_rider.IsWaiting);
        For(10, 200, 90);
        For(2.75, 0, 0);
        Assert.False(_rider.IsWaiting);
        For(0.25, 0, 0);
        Assert.True(_rider.IsWaiting);
        Assert.False(_rider.IsEstimated);
        For(0.25, 80, 40);
        Assert.False(_rider.IsWaiting);
    }

    [Fact]
    public void WithoutAnyDataTheRideGoesOnWithWhatWasRiddenLast()
    {
        For(30, 220, 88);
        For(60, null, null);
        Assert.False(_rider.IsWaiting);
        Assert.True(_rider.IsEstimated);
        Assert.Equal(220, _rider.PowerW, 0.5);
        Assert.Equal(88, _rider.CadenceRpm);
        Assert.Equal((null, null), _rider.ToRecord); // good enough for the speed, but it must not become a best minute
        For(1, 210, 87.4);
        Assert.False(_rider.IsEstimated);
        Assert.Equal(210, _rider.PowerW);
        Assert.Equal((210, 87), _rider.ToRecord);
    }

    [Fact]
    public void ATrainerThatCannotBeReachedGoesOnHoldingItsLastTarget()
    {
        For(30, 104, 82, target: 100);
        For(20, null, null, target: 100);
        For(20, null, null, target: 250); // the next block: the trainer never hears of it
        Assert.Equal(100, _rider.PowerW);
        Assert.Equal((100, 82), _rider.ToRecord);
        Assert.False(_rider.IsWaiting);
    }

    [Fact]
    public void AfterTwoMinutesWithoutDataTheRideWaits()
    {
        For(30, 220, 88);
        For(RiderInput.RideOnS, null, null);
        Assert.False(_rider.IsWaiting);
        For(1, null, null);
        Assert.True(_rider.IsWaiting);
        Assert.True(_rider.IsEstimated); // so the display can say why
        Assert.Equal(0, _rider.PowerW);
        Assert.Equal(0, _rider.CadenceRpm);
        For(0.25, 200, 85);
        Assert.False(_rider.IsWaiting);
    }

    [Fact]
    public void WhoHadStoppedBeforeTheSilenceHasStopped()
    {
        For(10, 200, 90);
        For(1, 0, 0);
        For(2, null, null);
        Assert.True(_rider.IsWaiting);
        Assert.False(_rider.IsEstimated);
        For(300, null, null);
        Assert.True(_rider.IsWaiting);
    }

    [Fact]
    public void WithoutATrainerNoDataMeansStopped()
    {
        // Some power meters stop sending together with the cranks; and a trainer that was removed is not disturbed.
        For(10, 200, 90, trainer: false);
        For(3, null, null, trainer: false);
        Assert.True(_rider.IsWaiting);
    }

    [Fact]
    public void ANewRideStartsFromScratch()
    {
        For(30, 220, 88);
        For(10, null, null);
        _rider.Reset();
        Assert.False(_rider.IsEstimated);
        For(3, null, null);
        Assert.True(_rider.IsWaiting); // nobody has pedalled yet
    }

    private static RideRecording Ride(DateTime start, Func<int, bool> estimated)
    {
        var ride = new RideRecording(start, "test");
        for (int i = 1; i <= 100; i++) ride.Add(new RideSample(start.AddSeconds(i), 200, 130 + (i / 10), 90, 8.5, i * 8.5, 500 + i, 210, i, -i, estimated(i)));
        return ride;
    }

    [Fact]
    public void SecondsWithoutDataAreFilledWithWhatWasReallyRidden()
    {
        var start = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
        var ride = Ride(start, i => i is > 46 and < 60); // the last value was held for 6 s first

        Assert.Equal(19, ride.Fill(start.AddSeconds(40), start.AddSeconds(60), 150, 70));

        Assert.Equal(200, ride.Samples[39].PowerW); // second 40: the last one with data
        Assert.All(ride.Samples.Skip(40).Take(19), s => Assert.Equal((150, 70, false), (s.PowerW, s.CadenceRpm, s.IsEstimated)));
        Assert.Equal(200, ride.Samples[59].PowerW);
        var filled = ride.Samples[49]; // everything else stays
        Assert.Equal((start.AddSeconds(50), 135, 8.5, 425, 550, 210, 50.0, -50.0),
            (filled.TimeUtc, filled.HeartRateBpm, filled.SpeedMps, filled.DistanceM, filled.AltitudeM, filled.TargetW, filled.WorldX, filled.WorldZ));
        Assert.Equal(100, ride.Samples.Count);
    }

    [Fact]
    public void NothingIsReplacedWhileAnotherDeviceWentOnSending()
    {
        var start = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
        var ride = Ride(start, _ => false); // power pedals took over
        Assert.Equal(0, ride.Fill(start.AddSeconds(40), start.AddSeconds(60), 150, 70));
        Assert.All(ride.Samples, s => Assert.Equal(200, s.PowerW));
    }
}
