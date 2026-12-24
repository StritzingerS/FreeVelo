using FreeVelo.Devices.Ble;
using FreeVelo.Devices.Session;
using FreeVelo.Devices.Zwift;

namespace FreeVelo.Devices.Tests;

public class ZwiftControllerTests
{
    private sealed class FakeWriter : IBleWriter
    {
        public List<(string Address, Guid Characteristic, byte[] Data)> Writes { get; } = new();

        public bool Write(string address, Guid characteristic, byte[] data)
        {
            Writes.Add((address, characteristic, data));
            return true;
        }
    }

    // 0x23 + field 1 (ButtonMap) as varint. All bits set = nothing pressed; a cleared bit = pressed.
    private static byte[] Buttons(uint map)
    {
        var bytes = new List<byte> { 0x23, 0x08 };
        do
        {
            byte b = (byte)(map & 0x7F);
            map >>= 7;
            bytes.Add(map != 0 ? (byte)(b | 0x80) : b);
        }
        while (map != 0);
        return bytes.ToArray();
    }

    private const uint Released = 0xFFFF;

    [Fact]
    public void DecodesClickV2Buttons()
    {
        Assert.Empty(ZwiftController.PressedButtons(Buttons(Released))!);
        Assert.Equal(new[] { ZwiftButton.ShiftUpRight }, ZwiftController.PressedButtons(Buttons(Released & ~0x1000u))!);
        Assert.Equal(new[] { ZwiftButton.ShiftUpLeft }, ZwiftController.PressedButtons(Buttons(Released & ~0x100u))!);
        Assert.Equal(new[] { ZwiftButton.Z }, ZwiftController.PressedButtons(Buttons(Released & ~0x80u))!);
        Assert.Equal(new[] { ZwiftButton.OnOffRight }, ZwiftController.PressedButtons(Buttons(Released & ~0x8000u))!);
        Assert.Equal(new[] { ZwiftButton.A, ZwiftButton.B }.OrderBy(b => b), ZwiftController.PressedButtons(Buttons(Released & ~0x30u))!.OrderBy(b => b));
        Assert.Null(ZwiftController.PressedButtons(new byte[] { 0x15, 0x00 })); // "empty" message
    }

    [Fact]
    public void DecodesClickFirstGenAndBattery()
    {
        Assert.Equal(new[] { ZwiftButton.ClickPlus }, ZwiftController.PressedButtons(new byte[] { 0x37, 0x08, 0x00, 0x10, 0x01 })!);
        Assert.Equal(new[] { ZwiftButton.ClickMinus }, ZwiftController.PressedButtons(new byte[] { 0x37, 0x08, 0x01, 0x10, 0x00 })!);
        Assert.Equal(87, ZwiftController.Battery(new byte[] { 0x19, 0x08, 0x00, 0x10, 87 }));
    }

    [Fact]
    public void HandshakeKeepAliveAndPressesThroughTheHub()
    {
        long now = 1_000_000;
        var writer = new FakeWriter();
        var hub = new DeviceHub(writer, () => now);
        var pressed = new List<ZwiftButton>();
        hub.ControllerButton += pressed.Add;

        hub.OnReady("RIGHT", new[] { ZwiftController.RideService, GattUuids.FromShort(GattUuids.BatteryService) });
        Assert.True(hub.IsController("RIGHT"));
        Assert.Null(hub.TrainerAddress);

        hub.Tick();
        var handshake = Assert.Single(writer.Writes);
        Assert.Equal(ZwiftController.SyncRxChar, handshake.Characteristic);
        Assert.Equal("RideOn"u8.ToArray().Concat(new byte[] { 0x02, 0x03 }), handshake.Data);

        // Unanswered: retried every 3 s
        now += 1000; hub.Tick();
        Assert.Single(writer.Writes);
        now += 2000; hub.Tick();
        Assert.Equal(2, writer.Writes.Count);

        // Answered: FF 04 00 once, then no more handshakes
        hub.OnData("RIGHT", ZwiftController.SyncTxChar, "RideOn"u8.ToArray().Concat(new byte[] { 0x02, 0x03 }).ToArray());
        Assert.Equal(ZwiftControllerState.Ready, hub.Controllers.Single().State);
        Assert.Equal(new byte[] { 0xFF, 0x04, 0x00 }, writer.Writes.Last().Data);
        Assert.Equal(ZwiftController.SyncRxChar, writer.Writes.Last().Characteristic);
        now += 60_000; hub.Tick();
        Assert.Equal(3, writer.Writes.Count);

        // Reconnect: handshake again
        hub.OnDisconnected("RIGHT");
        hub.OnReady("RIGHT", new[] { ZwiftController.RideService });
        hub.Tick();
        Assert.Equal(4, writer.Writes.Count);
        Assert.Equal(ZwiftController.StartCommand(true), writer.Writes.Last().Data);

        // One event per press, not per notification
        hub.OnData("RIGHT", ZwiftController.AsyncChar, Buttons(Released & ~0x1000u));
        hub.OnData("RIGHT", ZwiftController.AsyncChar, Buttons(Released & ~0x1000u));
        hub.OnData("RIGHT", ZwiftController.AsyncChar, Buttons(Released));
        hub.OnData("RIGHT", ZwiftController.AsyncChar, Buttons(Released & ~0x1000u));
        Assert.Equal(new[] { ZwiftButton.ShiftUpRight, ZwiftButton.ShiftUpRight }, pressed);
    }

    [Fact]
    public void LockedLeftUnitIsReportedAndLeftAlone()
    {
        long now = 1_000_000;
        var writer = new FakeWriter();
        var hub = new DeviceHub(writer, () => now);
        hub.OnReady("LEFT", new[] { ZwiftController.RideService });
        hub.Tick();
        hub.OnData("LEFT", ZwiftController.SyncTxChar, new byte[] { 0xFF, 0x05, 0x00, 0xEA, 0x05 });
        Assert.Equal(ZwiftControllerState.Locked, hub.Controllers.Single().State);
        now += 10_000; hub.Tick();
        Assert.Single(writer.Writes); // no more handshakes to a locked unit
    }

    // Recorded from a real left unit (its address replaced by zeros). The report comes in two notifications.
    private const string ReportStart24 = "ff0500ea05180a0c303030303030303030303030";
    private const string ReportStart25 = "ff0500ea05190a0c303030303030303030303030";
    private const string Batteries = "ff0500fa05180a0c303030303030303030303030";
    private const string RightUnitsPlus = "2308ffdfffff0f";

    private static (DeviceHub Hub, List<ZwiftButton> Pressed, List<string> Log) ConnectedLeftUnit()
    {
        var hub = new DeviceHub(new FakeWriter(), () => 1_000_000);
        var pressed = new List<ZwiftButton>();
        var log = new List<string>();
        hub.ControllerButton += pressed.Add;
        hub.Log += log.Add;
        hub.OnReady("LEFT", new[] { ZwiftController.RideService });
        hub.Tick();
        hub.OnData("LEFT", ZwiftController.SyncTxChar, "RideOn"u8.ToArray().Concat(new byte[] { 0x02, 0x03 }).ToArray());
        return (hub, pressed, log);
    }

    private static void Send(DeviceHub hub, params string[] messages)
    {
        foreach (string hex in messages) hub.OnData("LEFT", ZwiftController.AsyncChar, Convert.FromHexString(hex));
    }

    [Fact]
    public void UnitThatReportsItsLockIsShownAsLocked()
    {
        // 24 December 2026: "RideOn" at 09:39:23, the lock 51 s later, no press for the next 18 minutes.
        var (hub, pressed, log) = ConnectedLeftUnit();
        Send(hub, "2a0803121312110818100018d8042205fffc7ff2", "1f28fb01", Batteries, "20642864308d17388d17");
        Send(hub, ReportStart24, "1000180f200828083000");
        Assert.Equal(ZwiftControllerState.Ready, hub.Controllers.Single().State); // not locked yet

        Send(hub, "191064", ReportStart25, "1001188407200828083000");
        Assert.Equal(ZwiftControllerState.Locked, hub.Controllers.Single().State);
        Assert.Equal(100, hub.Controllers.Single().Battery);
        Assert.Single(log, l => l.Contains("locked"));

        // Repeated every 17 minutes: said once in the log. Nothing but a press takes it back.
        Send(hub, "191064", ReportStart25, "1001188407200828083000", "2308ffffffff0f", "3701");
        Assert.Equal(ZwiftControllerState.Locked, hub.Controllers.Single().State);
        Assert.Single(log, l => l.Contains("locked"));
        Assert.Empty(pressed);

        Send(hub, RightUnitsPlus);
        Assert.Equal(ZwiftControllerState.Ready, hub.Controllers.Single().State);
        Assert.Equal(new[] { ZwiftButton.ShiftUpRight }, pressed);
    }

    [Fact]
    public void UnlockedUnitSendsTheSameReportAndStaysReady()
    {
        // 24 November 2026, unlocked by Zwift: same messages, but not locked, and presses kept coming.
        var (hub, pressed, log) = ConnectedLeftUnit();
        Send(hub, Batteries, "206428ff01308d173800", ReportStart25, "100018df03200128033000", "2308fffdffff0f", "2308ffffffff0f");
        Send(hub, ReportStart25, "1000188407200228033000", Batteries, "2064286430f61638a417", ReportStart25, "1000188407200328033000");
        Assert.Equal(ZwiftControllerState.Ready, hub.Controllers.Single().State);
        Assert.Equal(new[] { ZwiftButton.ShiftUpLeft }, pressed);
        Assert.DoesNotContain(log, l => l.Contains("locked"));
    }

    [Fact]
    public void LockReportInOnePieceOrCutOffByAReconnect()
    {
        var (hub, _, _) = ConnectedLeftUnit();
        Send(hub, ReportStart25);
        hub.OnDisconnected("LEFT");
        hub.OnReady("LEFT", new[] { ZwiftController.RideService });
        Send(hub, "1001188407200828083000"); // the rest of a report that began on the old connection
        Assert.NotEqual(ZwiftControllerState.Locked, hub.Controllers.Single().State);

        Send(hub, ReportStart25 + "1001188407200828083000"); // phones that agreed on longer messages
        Assert.Equal(ZwiftControllerState.Locked, hub.Controllers.Single().State);
    }
}
