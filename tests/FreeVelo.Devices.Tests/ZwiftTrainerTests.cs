using FreeVelo.Devices.Ble;
using FreeVelo.Devices.Logging;
using FreeVelo.Devices.Session;
using FreeVelo.Devices.Tacx;
using FreeVelo.Devices.Zwift;

namespace FreeVelo.Devices.Tests;

public class ZwiftTrainerTests
{
    private sealed class FakeWriter : IBleWriter
    {
        public List<(string Address, Guid Characteristic, byte[] Data)> Writes { get; } = new();

        public bool Write(string address, Guid characteristic, byte[] data)
        {
            Writes.Add((address, characteristic, data));
            return true;
        }

        public List<byte[]> To(Guid characteristic) => Writes.Where(w => w.Characteristic == characteristic).Select(w => w.Data).ToList();
    }

    private static readonly Guid Ftms = GattUuids.FromShort(GattUuids.FitnessMachineService);
    private static readonly Guid Cps = GattUuids.FromShort(GattUuids.CyclingPowerService);

    // Tacx Neo 2 with current firmware (services as in Logs/tacx-neo2-fec-erg-sim-2026-11-04.csv): FE-C + Zwift FC82.
    private static readonly Guid[] Neo2 = { Cps, GattUuids.FromShort(GattUuids.CyclingSpeedCadenceService), TacxFec.Service, ZwiftController.RideService };

    private long _now = 1_000_000;
    private readonly FakeWriter _writer = new();
    private readonly DeviceHub _hub;

    public ZwiftTrainerTests() => _hub = new DeviceHub(_writer, () => _now);

    private void Advance(int ms)
    {
        for (int t = 0; t < ms; t += 250)
        {
            _now += 250;
            _hub.Tick();
        }
    }

    [Fact]
    public void MessagesMatchWhatZwiftSends()
    {
        // Captured from Zwift (published by the qdomyos-zwift project): road 1.73 %, CdA 0.51, Crr 0.004 …
        Assert.Equal(new byte[] { 0x04, 0x22, 0x0b, 0x08, 0x00, 0x10, 0xda, 0x02, 0x18, 0xec, 0x27, 0x20, 0x90, 0x03 }, ZwiftTrainer.Simulation(1.73, 0.004, 0.51));
        // … gear ratio 2.4 with bike 8.31 kg and rider 85 kg, and the gear alone.
        Assert.Equal(new byte[] { 0x04, 0x2a, 0x0a, 0x10, 0xc0, 0xbb, 0x01, 0x20, 0xbf, 0x06, 0x28, 0xb4, 0x42 }, ZwiftTrainer.Physical(24000, 8.31, 85));
        Assert.Equal(new byte[] { 0x04, 0x2a, 0x04, 0x10, 0xc0, 0xbb, 0x01 }, ZwiftTrainer.Physical(24000, null, null));
        Assert.Equal(new byte[] { 0x52, 0x69, 0x64, 0x65, 0x4f, 0x6e, 0x02, 0x01 }, ZwiftTrainer.Handshake);
        // Downhill: negative grades are zig-zag encoded (−5 % → −500 → 999).
        Assert.Equal(new byte[] { 0x10, 0xe7, 0x07 }, ZwiftTrainer.Simulation(-5, 0.004, 0.51)[5..8]);
        // Gear factor 1 = the bike's own gear = 42×14 for the trainer.
        Assert.Equal(ZwiftTrainer.Physical(30000, null, null), ZwiftTrainer.Gear(1.0));
    }

    [Fact]
    public void TrainerWithTheZwiftServiceIsATrainerNotAController()
    {
        _hub.OnReady("NEO", Neo2);
        Assert.Equal("NEO", _hub.TrainerAddress);
        Assert.False(_hub.IsController("NEO"));
        Assert.True(_hub.TrainerSupportsShifting);

        // A Click V2 (Zwift service only) is still a controller.
        _hub.OnReady("CLICK", new[] { ZwiftController.RideService });
        Assert.True(_hub.IsController("CLICK"));

        // A plain trainer has no built-in shifting.
        var other = new DeviceHub(new FakeWriter(), () => _now);
        other.OnReady("KICKR", new[] { Ftms, Cps });
        Assert.False(other.TrainerSupportsShifting);
    }

    [Fact]
    public void VirtualGearsGoToTheTrainerWhenItCanShift()
    {
        _hub.OnReady("NEO", Neo2);
        _hub.SetSimulation(4.0);
        _hub.SetVirtualGear(1.0);
        Advance(500);

        var zwift = _writer.To(ZwiftController.SyncRxChar);
        Assert.Equal(ZwiftTrainer.Handshake, zwift[0]);
        Assert.Contains(zwift, m => m.SequenceEqual(ZwiftTrainer.Simulation(4.0, 0.004, 0.51)));
        Assert.Contains(zwift, m => m.SequenceEqual(ZwiftTrainer.Gear(1.0)));
        Assert.True(_hub.UsesTrainerShifting);
        // The road is not sent over FE-C at the same time (the trainer would get two conflicting commands).
        Assert.DoesNotContain(_writer.To(TacxFec.TxCharacteristic), m => m.SequenceEqual(TacxFec.SetTrackResistance(4.0, 0.004)));

        // A shift goes out right away, followed by the confirmation request.
        int before = _writer.Writes.Count;
        _hub.SetVirtualGear(1.25);
        Advance(250);
        var sent = _writer.Writes.Skip(before).Select(w => w.Data).ToList();
        Assert.Equal(ZwiftTrainer.Gear(1.25), sent[0]);
        Assert.Equal(ZwiftTrainer.ConfirmGear, sent[1]);
    }

    [Fact]
    public void WithoutVirtualGearsTheRoadGoesOverTheTrainerProtocol()
    {
        _hub.OnReady("NEO", Neo2);
        _hub.SetSimulation(4.0);
        _hub.SetVirtualGear(null);
        Advance(500);
        Assert.Empty(_writer.To(ZwiftController.SyncRxChar));
        Assert.Contains(_writer.To(TacxFec.TxCharacteristic), m => m.SequenceEqual(TacxFec.SetTrackResistance(4.0, 0.004)));

        // Gears on, then off again: the trainer's gear is set back to neutral.
        _hub.SetVirtualGear(1.4);
        Advance(1500);
        _hub.SetVirtualGear(null);
        Advance(1500);
        Assert.Equal(ZwiftTrainer.Gear(1.0), _writer.To(ZwiftController.SyncRxChar).Last());
    }

    [Fact]
    public void ErgStillUsesTheTrainerProtocol()
    {
        _hub.OnReady("NEO", Neo2);
        _hub.SetVirtualGear(1.0);
        _hub.SetErgTarget(200);
        Advance(500);
        Assert.False(_hub.UsesTrainerShifting);
        Assert.Contains(_writer.To(TacxFec.TxCharacteristic), m => m.SequenceEqual(TacxFec.SetTargetPower(200)));
    }

    [Fact]
    public void ErgAfterVirtualShiftingSetsTheTrainerGearBackToNeutral()
    {
        _hub.OnReady("NEO", Neo2);
        _hub.SetSimulation(2.0);
        _hub.SetVirtualGear(1.4);
        Advance(1000);
        _hub.SetErgTarget(150);
        Advance(500);
        Assert.Equal(ZwiftTrainer.Gear(1.0), _writer.To(ZwiftController.SyncRxChar).Last());
        Assert.Contains(_writer.To(TacxFec.TxCharacteristic), m => m.SequenceEqual(TacxFec.SetTargetPower(150)));
    }

    [Fact]
    public void FailedZwiftWriteStartsTheShiftingSessionAgain()
    {
        _hub.OnReady("NEO", Neo2);
        _hub.SetSimulation(2.0);
        _hub.SetVirtualGear(1.0);
        Advance(500);
        int handshakes = _writer.To(ZwiftController.SyncRxChar).Count(m => m.SequenceEqual(ZwiftTrainer.Handshake));
        _hub.OnWriteFailed("NEO", ZwiftController.SyncRxChar);
        Advance(1500);
        Assert.Equal(handshakes + 1, _writer.To(ZwiftController.SyncRxChar).Count(m => m.SequenceEqual(ZwiftTrainer.Handshake)));
        Assert.Equal(ZwiftTrainer.ConfirmGear, _writer.To(ZwiftController.SyncRxChar).Last());
    }

    [Fact]
    public void GearMakesUpForTheNeoReportingHalfTheCadence()
    {
        // Log of 2026-12-14: in free ride the Neo suddenly reported 42 instead of 86 rpm. It works out the speed from
        // its cadence and the gear, took the rider for freewheeling and dropped the resistance to ~12 W.
        _hub.OnReady("NEO", Neo2);
        _hub.SetSimulation(0);
        _hub.SetVirtualGear(0.8);
        for (int i = 0; i < 12; i++)
        {
            _hub.OnData("NEO", TacxFec.RxCharacteristic, DeviceHubTests.Fec19(120, 86));
            Advance(250);
        }

        Assert.Equal(ZwiftTrainer.Gear(0.8), LastGear());

        // The glitch: the gear goes up by 86 / 42 at once, not on the next tick.
        _hub.OnData("NEO", TacxFec.RxCharacteristic, DeviceHubTests.Fec19(118, 42));
        Assert.Equal(ZwiftTrainer.Gear(0.8 * 2.05), LastGear());
        Assert.Equal(ZwiftTrainer.ConfirmGear, _writer.To(ZwiftController.SyncRxChar).Last());
        for (int i = 0; i < 8; i++)
        {
            Advance(250);
            _hub.OnData("NEO", TacxFec.RxCharacteristic, DeviceHubTests.Fec19(121, 42));
        }

        Assert.Equal(ZwiftTrainer.Gear(0.8 * 2.05), LastGear());

        // A shift during the glitch is corrected as well.
        _hub.SetVirtualGear(1.0);
        Advance(250);
        Assert.Equal(ZwiftTrainer.Gear(2.05), LastGear());

        // Cadence back: the chosen gear, right away.
        _hub.OnData("NEO", TacxFec.RxCharacteristic, DeviceHubTests.Fec19(120, 85));
        Assert.Equal(ZwiftTrainer.Gear(1.0), LastGear());
    }

    [Fact]
    public void SlowingDownIsNotCorrected()
    {
        _hub.OnReady("NEO", Neo2);
        _hub.SetSimulation(4);
        _hub.SetVirtualGear(1.0);
        foreach (int rpm in new[] { 95, 95, 95, 95, 95, 95, 95, 95, 88, 80, 72, 64, 60, 60, 60, 60 })
        {
            _hub.OnData("NEO", TacxFec.RxCharacteristic, DeviceHubTests.Fec19(250, rpm));
            Advance(250);
        }

        Assert.All(_writer.To(ZwiftController.SyncRxChar).Where(IsGear), m => Assert.Equal(ZwiftTrainer.Gear(1.0), m));
    }

    // The gear alone (the first message after the handshake also carries the weights).
    private static bool IsGear(byte[] m) => m.Length > 4 && m[0] == 0x04 && m[1] == 0x2a && m[2] == m.Length - 3 && m[3] == 0x10 && m[2] <= 4;

    private byte[] LastGear() => _writer.To(ZwiftController.SyncRxChar).Last(IsGear);

    [Fact]
    public void ReplayedNeoFreeRideKeepsResistanceAndValues()
    {
        // Neo 2 in free ride with virtual shifting (2026-12-14). At 19:54:55 the trainer reported 42 instead of 86 rpm
        // and the resistance went; from 19:55:20 its notifications came seconds apart for a minute and a half.
        var log = BleLogEntry.ReadAll(new StringReader(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Logs", "tacx-neo2-zwift-shifting-2026-12-14.csv")))).ToList();
        string neo = log[0].DeviceAddress;
        _hub.OnReady(neo, Neo2);
        _hub.SetSimulation(0, 0.005, 0.441);
        _hub.SetVirtualGear(2.4321 / ZwiftTrainer.ReferenceRatio); // shifted to at 19:54:24, before the excerpt

        long start = log[0].TimestampMs, tick = start;
        var gearsSent = new List<(long Ms, double Ratio)>();
        int dropouts = 0;
        foreach (var e in log)
        {
            while (tick + 250 <= e.TimestampMs)
            {
                _now = tick += 250;
                int writes = _writer.Writes.Count;
                _hub.Tick();
                gearsSent.AddRange(_writer.Writes.Skip(writes).Where(w => IsGear(w.Data)).Select(w => (_now - start, Ratio(w.Data))));
                if (_now - start > 10_000 && (_hub.Live.PowerW == null || _hub.Live.CadenceRpm == null)) dropouts++;
            }

            _now = e.TimestampMs;
            if (e.Direction == BleLogDirection.Notify)
            {
                int writes = _writer.Writes.Count;
                _hub.OnData(e.DeviceAddress, e.Characteristic, e.Payload);
                gearsSent.AddRange(_writer.Writes.Skip(writes).Where(w => IsGear(w.Data)).Select(w => (_now - start, Ratio(w.Data))));
            }
            else if (e.Characteristic == ZwiftController.SyncRxChar && IsGear(e.Payload))
            {
                _hub.SetVirtualGear(Ratio(e.Payload) / ZwiftTrainer.ReferenceRatio); // the rider's shifts
            }
        }

        Assert.Equal(0, dropouts);

        // In gear 2.43 at 19:54:55 (15 s into the log): the trainer gets about twice that until its cadence is back.
        var glitch = gearsSent.Where(g => g.Ms > 15_000 && g.Ms < 17_000).ToList();
        Assert.NotEmpty(glitch);
        Assert.All(glitch, g => Assert.InRange(g.Ratio, 4.3, 5.2));
    }

    private static double Ratio(byte[] gear)
    {
        ulong v = 0;
        for (int i = 4, shift = 0; i < gear.Length; i++, shift += 7)
        {
            v |= (ulong)(gear[i] & 0x7f) << shift;
            if (gear[i] < 0x80) break;
        }

        return v / 10000.0;
    }
}
