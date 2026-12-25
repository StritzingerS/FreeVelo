using FreeVelo.Core.Recording;
using FreeVelo.Core.Workouts;
using FreeVelo.Devices.Ble;
using FreeVelo.Devices.CyclingPower;
using FreeVelo.Devices.Logging;
using FreeVelo.Devices.Session;
using FreeVelo.Devices.Tacx;
using Xunit.Abstractions;

namespace FreeVelo.Devices.Tests;

/// <summary>
/// The radio link to the trainer fails while the rider pedals on: the workout must go on, and the recording must end up with
/// what was really ridden.
/// </summary>
public class TrainerDropoutTests
{
    private const string Neo = VirtualRide.Address;
    private static readonly Guid CyclingPowerChar = GattUuids.FromShort(GattUuids.CyclingPowerMeasurement);

    private readonly ITestOutputHelper _output;

    public TrainerDropoutTests(ITestOutputHelper output) => _output = output;

    private sealed class Nowhere : IBleWriter
    {
        public bool Write(string address, Guid characteristic, byte[] data) => true;
    }

    /// <summary>
    /// 25 Dec 2026: from 13:08:09 on hardly anything arrived, the link was set up again until 13:08:53. The app took it for a
    /// rider who had stopped, so the 60 s at 100 W became 86 s.
    /// </summary>
    [Fact]
    public void TheWorkoutGoesOnThroughARealDropout()
    {
        var log = RecordedRide.Load("tacx-neo2-dropout-2026-12-25.csv").Entries;
        static long At(int minute, double second) => new DateTimeOffset(2026, 12, 25, 13, minute, 0, TimeSpan.FromHours(1)).ToUnixTimeMilliseconds() + (long)(second * 1000);
        long nowMs = log[0].TimestampMs, block = At(7, 34.25), given = At(8, 23.4), back = At(8, 52.8);

        var workout = new Workout("test", new LocalizedText("test"));
        foreach (int watts in new[] { 100, 150 }) workout.Blocks.Add(new SteadyBlock(60, PowerTarget.Watts(watts)));
        var (engine, rider) = (new WorkoutEngine(workout, 250), new RiderInput());
        var recording = new RideRecording(DateTimeOffset.FromUnixTimeMilliseconds(block).UtcDateTime, "test");
        var hub = new DeviceHub(new Nowhere(), () => nowMs);
        hub.Log += message => _output.WriteLine($"{DateTimeOffset.FromUnixTimeMilliseconds(nowMs).ToOffset(TimeSpan.FromHours(1)):HH:mm:ss.f} {message}");
        hub.MissedRidingCounted += missed =>
        {
            var end = DateTimeOffset.FromUnixTimeMilliseconds(nowMs).UtcDateTime.AddSeconds(-missed.EndedAgoS);
            recording.Fill(end.AddSeconds(-missed.Seconds), end, missed.PowerW, missed.CadenceRpm);
        };
        hub.OnReady(Neo, VirtualRide.NeoServices);

        // The app's ride, four steps a second.
        int next = 0, waited = 0;
        double sample = 0, blockEndedS = 0, guessedS = 0;
        for (long step = nowMs; step < At(9, 9); step += 250)
        {
            for (; next < log.Count && log[next].TimestampMs <= step; next++)
            {
                nowMs = log[next].TimestampMs;
                hub.OnData(Neo, log[next].Characteristic, log[next].Payload);
            }

            nowMs = step;
            if (step - given is >= 0 and < 250) hub.OnDisconnected(Neo);
            if (step - back is >= 0 and < 250) hub.OnReady(Neo, VirtualRide.NeoServices);
            if (step < block) hub.SetErgTarget(100);
            else if (engine.Current.TargetW is int target) hub.SetErgTarget(target);
            hub.Tick();
            rider.Step(0.25, hub.Live.PowerW, hub.Live.CadenceRpm, engine.Current.TargetW, hub.TrainerAddress != null);
            if (step < block) continue;
            if (rider.IsWaiting) waited++;
            else
            {
                engine.Update(0.25);
                if (rider.IsEstimated) guessedS += 0.25;
                if ((sample += 0.25) >= 1)
                {
                    sample -= 1;
                    recording.Add(new RideSample(DateTimeOffset.FromUnixTimeMilliseconds(step).UtcDateTime, rider.ToRecord.PowerW, null, rider.ToRecord.CadenceRpm, 0, 0, 0,
                        engine.Current.TargetW, isEstimated: rider.IsEstimated));
                }
            }

            if (blockEndedS == 0 && engine.CurrentIndex == 1) blockEndedS = (step - block) / 1000.0;
        }

        _output.WriteLine($"100 W block took {blockEndedS:0.0} s, waited {waited / 4.0:0.0} s, without data {guessedS:0.0} s");
        Assert.Equal(0, waited);
        Assert.InRange(guessedS, 25, 35); // it was a real gap
        Assert.InRange(blockEndedS, 59, 61); // it was 85.9 s in the app of that day
        Assert.InRange(recording.Samples.Count, 93, 96); // and every second of it is in the recording

        // What the trainer counted meanwhile: 88 power values with 8994 W in total, 57 turns of the cranks in 42.3 s.
        var gap = recording.Samples.Where(s => s.TimeUtc > DateTimeOffset.FromUnixTimeMilliseconds(At(8, 24)).UtcDateTime && s.TimeUtc < DateTimeOffset.FromUnixTimeMilliseconds(At(8, 52.8)).UtcDateTime).ToList();
        Assert.InRange(gap.Count, 27, 30);
        Assert.All(gap, s => Assert.Equal((102, 81, false), (s.PowerW, s.CadenceRpm, s.IsEstimated)));
        Assert.DoesNotContain(recording.Samples, s => s.IsEstimated);
    }

    [Theory]
    [InlineData("tacx-neo2-free-ride-2026-11-18.csv")]
    [InlineData("tacx-neo2-misread-2026-11-11.csv")]
    [InlineData("tacx-neo2-all-out-minute-2026-12-21.csv")]
    public void AfterADropoutAnywhereInAFreeRideThePowerIsKnown(string file)
    {
        var ride = RecordedRide.Load(file);
        var log = ride.Entries.Where(e => e.Direction == BleLogDirection.Notify).ToList();
        var roads = Roads(ride.Entries);
        int tried = 0;
        foreach (int seconds in new[] { 10, 20, 45, 90 })
        {
            for (long from = ride.StartMs + 10_000; from + (seconds * 1000) + 5000 < log[^1].TimestampMs; from += 3000)
            {
                long to = from + (seconds * 1000), nowMs = ride.StartMs;
                var road = roads.LastOrDefault(r => r.Ms <= from);
                if (road == default || roads.Any(r => r.Ms > from && r.Ms < to && r != (r.Ms, road.Grade, road.Crr, road.Cw))) continue; // a silent trainer gets no new road
                var hub = new DeviceHub(new Nowhere(), () => nowMs) { RiderWeightKg = 78 };
                MissedRiding? found = null;
                hub.MissedRidingCounted += m => found = m;
                hub.OnReady(Neo, VirtualRide.NeoServices);
                hub.SetSimulation(road.Grade, road.Crr, road.Cw);
                long sum = 0, updates = 0;
                FecData? last = null;
                bool stopped = false;
                long tick = nowMs;
                foreach (var e in log.TakeWhile(e => e.TimestampMs < to + 5000 && found == null))
                {
                    for (; tick <= e.TimestampMs; tick += 250)
                    {
                        nowMs = tick;
                        hub.Tick();
                        if (tick > from && tick <= from + 250) stopped = !(hub.Live.CadenceRpm > 0);
                    }

                    nowMs = e.TimestampMs;
                    bool silent = nowMs > from && nowMs < to;
                    if (e.Characteristic == TacxFec.RxCharacteristic && FecData.TryParse(e.Payload, out var fec) && fec!.PowerSum.HasValue)
                    {
                        // The truth: every step of the counters, also those that the hub does not get.
                        if (silent || (nowMs >= to && last != null))
                        {
                            sum += (ushort)(fec.PowerSum.Value - last!.PowerSum!.Value);
                            updates += (byte)(fec.PowerUpdates!.Value - last.PowerUpdates!.Value);
                        }

                        last = silent || nowMs < to ? fec : null;
                    }

                    if (!silent) hub.OnData(Neo, e.Characteristic, e.Payload);
                }

                if (stopped) continue;
                tried++;
                Assert.True(found.HasValue, $"{seconds} s from {(from - ride.StartMs) / 1000} s: nothing");
                Assert.True(Math.Abs(found!.Value.PowerW - (sum / (double)updates)) < 1.5, $"{seconds} s from {(from - ride.StartMs) / 1000} s: {found.Value.PowerW} W, really {sum / (double)updates:0} W");
            }
        }

        _output.WriteLine($"{file}: {tried} dropouts");
        Assert.True(tried > 20);
    }

    /// <summary>The roads that the app sent in a recorded ride.</summary>
    private static List<(long Ms, double Grade, double Crr, double Cw)> Roads(List<BleLogEntry> entries)
    {
        var roads = new List<(long, double, double, double)>();
        foreach (var e in entries.Where(e => e.Direction == BleLogDirection.Write && e.Payload.Length > 3 && e.Payload[0] == 0x04 && e.Payload[1] == 0x22))
        {
            var f = VirtualNeo.Fields(e.Payload, 3);
            long zigzag = (long)f[2];
            roads.Add((e.TimestampMs, ((zigzag >> 1) ^ -(zigzag & 1)) / 100.0, f[4] / 100000.0, f[3] / 10000.0));
        }

        return roads;
    }

    // ------------------------------------------------------------------ the counters on their own

    /// <summary>A trainer that counts: rides for some seconds at a power and cadence, heard by the app or not.</summary>
    private sealed class Counting
    {
        private double _updates = 250, _sum = 65_000, _turns = 65_530, _seconds = 60, _wheel = 5000, _toPower, _toTurns;

        public TrainerCounters Counters { get; } = new();

        public long NowMs { get; private set; } = 1_000_000;

        public bool HasSum { get; init; } = true;

        public void Ride(double seconds, double watts, double rpm, bool heard = true, double speedMps = 9)
        {
            for (double t = 0; t < seconds; t += 0.05)
            {
                NowMs += 50;
                _seconds += 0.05;
                _turns += rpm / 60 * 0.05;
                _wheel += speedMps / 2.128 * 0.05;
                if ((_toPower += 0.05) >= 0.4)
                {
                    _toPower -= 0.4;
                    _updates++;
                    _sum += watts;
                    if (heard && HasSum) Counters.OnPower(NowMs, (byte)((long)_updates & 0xFF), (ushort)((long)_sum & 0xFFFF));
                }

                if ((_toTurns += 0.05) < 1) continue;
                _toTurns -= 1;
                double since = rpm > 0 ? (_turns - Math.Floor(_turns)) / (rpm / 60) : 0;
                if (rpm > 0) _lastTurnS = _seconds - since;
                if (heard) Counters.OnTurns(NowMs, (ushort)((long)_turns & 0xFFFF), (ushort)((long)(_lastTurnS * 1024) & 0xFFFF), (uint)_wheel);
            }
        }

        private double _lastTurnS;

        public void SwitchOffAndOn() => (_updates, _sum, _turns, _wheel, _seconds) = (0, 0, 0, 0, 0);
    }

    [Theory]
    [InlineData(20, 200)]
    [InlineData(100, 200)] // more than 256 values
    [InlineData(100, 400)] // and the sum starts again after 66 s
    [InlineData(170, 330)]
    public void CountersThatStartAgainAreFollowed(double seconds, int watts)
    {
        var trainer = new Counting();
        trainer.Ride(90, watts, 88);
        trainer.Counters.Lost(watts, 88, null);
        trainer.Ride(seconds, watts, 86, heard: false);
        Assert.Null(trainer.Counters.Back(trainer.NowMs));
        trainer.Ride(1.2, watts, 86);

        var missed = trainer.Counters.Back(trainer.NowMs);
        Assert.NotNull(missed);
        Assert.Equal(watts, missed!.Value.PowerW);
        Assert.InRange(missed.Value.CadenceRpm, 85, 87);
        Assert.InRange(missed.Value.Seconds, seconds - 1, seconds + 1);
        Assert.InRange(missed.Value.EndedAgoS, 0, 1.2);
        Assert.Null(trainer.Counters.Back(trainer.NowMs)); // told once
    }

    [Fact]
    public void ARiderWhoStoppedMeanwhileIsNotCreditedWithTheTarget()
    {
        var trainer = new Counting();
        trainer.Ride(90, 200, 90);
        trainer.Counters.Lost(200, 90, null);
        trainer.Ride(100, 0, 0, heard: false);
        trainer.Ride(1.2, 0, 0);
        var missed = trainer.Counters.Back(trainer.NowMs)!.Value;
        Assert.InRange(missed.PowerW, 0, 2);
        Assert.InRange(missed.CadenceRpm, 0, 2);
    }

    [Fact]
    public void ASprintThatEndsMeanwhileIsRecognizedByTheSpeed()
    {
        // On the flat, 9 m/s take about 190 W and 12.5 m/s 470 W; the sum alone would allow 200 W as well as 780 W.
        static double Road(double v) => ((86 * 9.81 * 0.005) + (0.22 * v * v)) * v;
        var trainer = new Counting();
        trainer.Ride(90, 200, 88);
        trainer.Ride(5, 800, 110, speedMps: 12.5);
        trainer.Counters.Lost(800, 110, Road);
        trainer.Ride(45, 200, 86, heard: false, speedMps: 9);
        trainer.Ride(1.2, 200, 86);
        Assert.InRange(trainer.Counters.Back(trainer.NowMs)!.Value.PowerW, 198, 206);
    }

    [Fact]
    public void ATrainerThatWasSwitchedOffSaysNothing()
    {
        var trainer = new Counting();
        trainer.Ride(90, 200, 90);
        trainer.Counters.Lost(200, 90, null);
        trainer.SwitchOffAndOn();
        trainer.Ride(30, 0, 0, heard: false);
        trainer.Ride(10, 100, 60);
        Assert.Null(trainer.Counters.Back(trainer.NowMs));
    }

    [Fact]
    public void HardlyBackAndGoneAgainCountsAsOneSilence()
    {
        var trainer = new Counting();
        trainer.Ride(90, 200, 90);
        trainer.Counters.Lost(200, 90, null);
        trainer.Ride(20, 180, 90, heard: false);
        trainer.Ride(0.45, 220, 90); // a single message, without crank turns
        Assert.Null(trainer.Counters.Back(trainer.NowMs));
        trainer.Counters.Lost(220, 90, null);
        trainer.Ride(20, 220, 90, heard: false);
        trainer.Ride(1.2, 220, 90);
        var missed = trainer.Counters.Back(trainer.NowMs)!.Value;
        Assert.InRange(missed.Seconds, 39, 42);
        Assert.InRange(missed.PowerW, 197, 203);
    }

    [Fact]
    public void ATrainerThatOnlyCountsTurnsShowsWhetherTheRiderWentOn()
    {
        var trainer = new Counting { HasSum = false };
        trainer.Ride(90, 200, 90);
        trainer.Counters.Lost(200, 90, null);
        trainer.Ride(20, 200, 90, heard: false);
        trainer.Ride(20, 0, 0, heard: false);
        trainer.Ride(1.2, 0, 0);
        var missed = trainer.Counters.Back(trainer.NowMs)!.Value;
        Assert.InRange(missed.CadenceRpm, 42, 50); // half the time
        Assert.InRange(missed.PowerW, 90, 112);
    }
}
