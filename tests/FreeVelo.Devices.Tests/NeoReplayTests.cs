using FreeVelo.Devices.Ble;
using FreeVelo.Devices.CyclingPower;
using FreeVelo.Devices.Logging;
using FreeVelo.Devices.Session;
using FreeVelo.Devices.Tacx;
using FreeVelo.Devices.Zwift;
using Xunit.Abstractions;

namespace FreeVelo.Devices.Tests;

/// <summary>
/// Is the <see cref="VirtualNeo"/> a trustworthy stand-in? It gets what went into the real one in recorded rides (the
/// app's commands and the legs' cadence) and has to come up with the speed and power that the real one reported.
/// </summary>
public class NeoReplayTests
{
    private readonly ITestOutputHelper _output;

    public NeoReplayTests(ITestOutputHelper output) => _output = output;

    [Theory]
    // All-out minute, chain on 28×21: every gear sent (2.65–4.46) came out as 3.00, the power stuck at 400–490 W.
    [InlineData("tacx-neo2-all-out-minute-2026-12-21.csv", 28.0 / 21, 86, 104, 137)]
    // Easy ride, chain on 28×15: gears 2.89, 3.44 and 3.75 came out exactly as sent.
    [InlineData("tacx-neo2-free-ride-2026-11-18.csv", 28.0 / 15, 88, 122, 300)]
    // Half the cadence reported for 3 s in gear 4.09: power gone four seconds later.
    [InlineData("tacx-neo2-misread-2026-11-11.csv", 28.0 / 15, 88, 10, 139)]
    public void VirtualNeoRidesLikeTheRealOne(string file, double chainGear, double massKg, double fromS, double toS)
    {
        var ride = RecordedRide.Load(file);
        var neo = new VirtualNeo(chainGear) { Misread = ride.ShareReported };
        var errors = ride.Replay(neo, massKg, file.Contains("misread") ? 4.0899 : double.NaN, fromS, toS);
        double speed = Median(errors.Select(e => Math.Abs(e.Kmh - e.RealKmh))), power = Median(errors.Select(e => Math.Abs(e.PowerW - e.RealPowerW)));
        _output.WriteLine($"{file}: {errors.Count / 4.0:0} s, speed off by {speed:0.00} km/h, power by {power:0} W (real average {errors.Average(e => e.RealPowerW):0} W, virtual {errors.Average(e => e.PowerW):0} W)");
        foreach (var e in errors.Where((_, i) => i % 8 == 0)) _output.WriteLine($"  {e.T,6:0.0} rpm {e.Rpm,4:0} speed {e.RealKmh:0.0} / {e.Kmh:0.0}  power {e.RealPowerW,4:0} / {e.PowerW,4:0}");
        Assert.InRange(speed, 0, 0.5);
        Assert.InRange(power, 0, 30);
        Assert.InRange(errors.Average(e => e.PowerW) / errors.Average(e => e.RealPowerW), 0.9, 1.1);
    }

    [Fact]
    public void WithoutItsLimitItWouldNotFitTheRecordedRide()
    {
        // The replay can tell a right model from a wrong one: a Neo that did every gear would have taken far more than 452 W.
        var ride = RecordedRide.Load("tacx-neo2-all-out-minute-2026-12-21.csv");
        var neo = new VirtualNeo(28.0 / 21) { Misread = ride.ShareReported, Limit = 9 };
        var errors = ride.Replay(neo, 86, double.NaN, 104, 137);
        double power = Median(errors.Select(e => Math.Abs(e.PowerW - e.RealPowerW)));
        _output.WriteLine($"without the limit: power off by {power:0} W (real average {errors.Average(e => e.RealPowerW):0} W, virtual {errors.Average(e => e.PowerW):0} W)");
        Assert.True(power > 150); // the right model is within 30 W
    }

    [Theory]
    // In an ERG block, 18 s after the start of the excerpt from 28×15 to 28×11 (the app of that day: after 24 s).
    [InlineData("tacx-neo2-dropout-2026-12-25.csv", 28.0 / 15, 28.0 / 11, 18, 14)]
    // For a sprint back to 28×15. The hardest gear was on from 37.6 s; it was never noticed, so four gears felt the same.
    [InlineData("tacx-neo2-chain-moved-2026-12-25.csv", 28.0 / 11, 28.0 / 15, 37.6, 15)]
    // In the all-out minute nobody touched the chain: 28×21, whatever the trainer misread.
    [InlineData("tacx-neo2-all-out-minute-2026-12-21.csv", 28.0 / 21, 28.0 / 21, 0, 0)]
    [InlineData("tacx-neo2-free-ride-2026-11-18.csv", 28.0 / 15, 28.0 / 15, 0, 0)]
    [InlineData("tacx-neo2-misread-2026-11-11.csv", 28.0 / 15, 28.0 / 15, 0, 0)]
    public void ChainMovedInARealRideIsNoticedWithinSeconds(string file, double before, double after, double movedS, double withinS)
    {
        var ride = RecordedRide.Load(file);
        long nowMs = ride.StartMs;
        var found = new List<(double T, double Gear)>();
        var hub = new DeviceHub(new VirtualNeo(before), () => nowMs);
        hub.ChainGearChanged += (_, gear) => found.Add(((nowMs - ride.StartMs) / 1000.0, gear));
        hub.OnReady(VirtualRide.Address, VirtualRide.NeoServices);
        hub.RememberChainGear(before);
        if (file.Contains("misread")) hub.SetVirtualGear(4.0899); // sent before the excerpt
        foreach (var e in ride.Entries)
        {
            for (; nowMs + 250 <= e.TimestampMs; nowMs += 250) hub.Tick();
            byte[] data = e.Payload;
            if (e.Direction == BleLogDirection.Notify) hub.OnData(VirtualRide.Address, e.Characteristic, data);
            else if (data[0] == 0xA4 && data[4] == 0x31) hub.SetErgTarget((data[10] | (data[11] << 8)) / 4);
            else if (data[0] == 0x04 && data[1] == 0x2A && VirtualNeo.Fields(data, 3).TryGetValue(2, out ulong ratio))
            {
                hub.SetSimulation(0);
                hub.SetVirtualGear(ratio / 10000.0);
            }
        }

        foreach (var (t, gear) in found) _output.WriteLine($"{t:0.0} s: {gear:0.00}");
        found.RemoveAll(f => Math.Abs((f.Gear / before) - 1) < 0.04 && f.T < Math.Max(movedS, 1000 * withinS)); // only confirmed
        if (withinS == 0) Assert.All(found, f => Assert.Equal(before, f.Gear, 0.06));
        else
        {
            Assert.NotEmpty(found);
            Assert.InRange(found[0].T, movedS, movedS + withinS);
            Assert.Equal(after, found[0].Gear, 0.04);
        }

        Assert.Equal(after, hub.ChainGear!.Value, 0.04);
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        return sorted[sorted.Count / 2];
    }
}

/// <summary>An excerpt of a real ride on the Neo (byte log of the app).</summary>
internal sealed class RecordedRide
{
    private static readonly Guid CyclingPowerChar = GattUuids.FromShort(GattUuids.CyclingPowerMeasurement);

    public List<BleLogEntry> Entries { get; private init; } = new();

    public long StartMs => Entries[0].TimestampMs;

    /// <summary>Cadence as reported (s, rpm).</summary>
    public List<(double T, double Rpm)> Cadence { get; } = new();

    /// <summary>Power (W) and speed (from the wheel counter) as reported.</summary>
    public List<(double T, double PowerW, double Kmh)> Wheel { get; } = new();

    /// <summary>Misreads: the reported cadence fell by more than 28 % from one value to the next and came back.</summary>
    public List<(double From, double To, double RealRpm)> Misreads { get; } = new();

    public static RecordedRide Load(string file)
    {
        var ride = new RecordedRide { Entries = BleLogEntry.ReadAll(new StringReader(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Logs", file)))).ToList() };
        (uint Revs, ushort Time)? wheel = null;
        foreach (var e in ride.Entries.Where(e => e.Direction == BleLogDirection.Notify))
        {
            double t = (e.TimestampMs - ride.StartMs) / 1000.0;
            if (e.Characteristic == TacxFec.RxCharacteristic && FecData.TryParse(e.Payload, out var fec) && fec!.CadenceRpm > 0) ride.Cadence.Add((t, fec.CadenceRpm.Value));
            if (e.Characteristic != CyclingPowerChar || !CyclingPowerMeasurement.TryParse(e.Payload, out var cps) || cps!.CumulativeWheelRevolutions == null) continue;
            var now = (cps.CumulativeWheelRevolutions.Value, cps.LastWheelEventTime!.Value);
            if (wheel is { } w && now.Item1 > w.Revs) ride.Wheel.Add((t, cps.PowerW, (now.Item1 - w.Revs) / ((ushort)(now.Item2 - w.Time) / 2048.0) * VirtualNeo.WheelM * 3.6));
            wheel = now;
        }

        for (int i = 1; i < ride.Cadence.Count; i++)
        {
            double before = ride.Cadence[i - 1].Rpm;
            if (before < 60 || ride.Cadence[i].Rpm > 0.72 * before) continue;
            int back = ride.Cadence.FindIndex(i, c => c.Rpm > 0.72 * before);
            if (back < 0) break;
            ride.Misreads.Add((ride.Cadence[i].T, ride.Cadence[back].T, (before + ride.Cadence[back].Rpm) / 2));
            i = back;
        }

        return ride;
    }

    /// <summary>Reported ÷ real cadence at a time.</summary>
    public double ShareReported(double t)
    {
        foreach (var m in Misreads) if (t >= m.From && t < m.To) return Cadence.Last(c => c.T <= t).Rpm / m.RealRpm;
        return 1;
    }

    public double RealCadence(double t)
    {
        foreach (var m in Misreads) if (t >= m.From && t < m.To) return m.RealRpm;
        int i = Cadence.FindIndex(c => c.T > t);
        if (i <= 0) return Cadence[i < 0 ? Cadence.Count - 1 : 0].Rpm;
        var (a, b) = (Cadence[i - 1], Cadence[i]);
        return b.T - a.T > 3 || Misreads.Any(m => b.T >= m.From && b.T < m.To) ? a.Rpm : a.Rpm + ((b.Rpm - a.Rpm) * (t - a.T) / (b.T - a.T));
    }

    /// <summary>Replays commands and cadence on a virtual Neo; what it did next to what the real one reported.</summary>
    public List<(double T, double Rpm, double Kmh, double RealKmh, double PowerW, double RealPowerW)> Replay(VirtualNeo neo, double massKg, double gearBefore, double fromS, double toS)
    {
        const double dt = 0.01;
        var result = new List<(double, double, double, double, double, double)>();
        var writes = Entries.Where(e => e.Direction == BleLogDirection.Write).ToList();
        if (!double.IsNaN(gearBefore))
        {
            // The excerpt starts in the middle of a free ride: road and gear were sent before it.
            neo.Write(string.Empty, ZwiftController.SyncRxChar, ZwiftTrainer.Simulation(0, 0.004, 0.196));
            neo.Write(string.Empty, ZwiftController.SyncRxChar, ZwiftTrainer.Physical(gearBefore, 8, massKg - 8));
        }

        double rpm = RealCadence(0);
        neo.StartAt(rpm, double.IsNaN(gearBefore) ? neo.ChainGear : Math.Min(gearBefore, VirtualNeo.CutOff * neo.ChainGear), Wheel[0].PowerW);
        int next = 0, shown = 0;
        while (neo.TimeS < toS)
        {
            while (next < writes.Count && writes[next].TimestampMs - StartMs <= neo.TimeS * 1000) neo.Write(string.Empty, writes[next].Characteristic, writes[next++].Payload);
            rpm += (RealCadence(neo.TimeS) - rpm) * (1 - Math.Exp(-dt / 0.6));
            neo.StepAtCadence(dt, rpm);
            while (shown < Wheel.Count && Wheel[shown].T <= neo.TimeS)
            {
                var real = Wheel[shown++];
                if (real.T >= fromS) result.Add((real.T, rpm, neo.SpeedMps * 3.6, real.Kmh, neo.ReportedPowerW, real.PowerW));
            }
        }

        return result;
    }
}
