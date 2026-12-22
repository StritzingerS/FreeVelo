using FreeVelo.Devices.Ble;
using FreeVelo.Devices.Session;
using FreeVelo.Devices.Tacx;
using FreeVelo.Devices.Zwift;

namespace FreeVelo.Devices.Tests;

/// <summary>
/// Stand-in for a Tacx Neo 2: takes the app's commands (FE-C and Zwift protocol), turns the torque on the pedals into
/// speed and answers with the notifications of the real one. What it does was measured in recorded rides (11 Nov,
/// 18 Nov, 14 Dec and 21 Dec 2026) and is checked against them in <see cref="NeoReplayTests"/>:
/// <list type="bullet">
/// <item>The virtual gear is the ratio that was sent, as an absolute number – but at most 2.25 × the gear the chain is
/// in. It answers every ratio with "ok" and never says that it stopped there.</item>
/// <item>It knows its chain gear only from wheel speed ÷ its own cadence reading. While it misreads the cadence (half
/// or a third for some seconds) it takes the chain gear for bigger and shifts down: the resistance goes. It reads the
/// cadence through a median of about 5 s, so misreads under 2.5 s do nothing and longer ones act 4.5 s late.</item>
/// <item>A gear is followed within 1–3 s. The simulated momentum is that of 118 kg at the wheel at most.</item>
/// </list>
/// Not measured yet: gears lighter than the chain gear (assumed to work).
/// </summary>
internal sealed class VirtualNeo : IBleWriter
{
    public const double CutOff = 2.25;

    /// <summary>Distance per wheel turn in its own speed and counters.</summary>
    public const double WheelM = 2.128;

    private const double Gravity = 9.80665;
    private const double FlywheelKg = 118;
    private const double SlopeModeKg = 54;
    private const double CommandDelayS = 0.4;
    private const double PowerLagS = 0.9;
    private const double LegsKgM2 = 0.9;

    private readonly List<(double AtS, Action Apply)> _pending = new();
    private readonly List<(double T, double Share)> _readings = new();
    private double _readingTimer = 0.25;
    private double _k = 1;
    private double _omega;
    private double _smoothOmega;
    private double _ergForce;
    private double _powerLagged;
    private double _wheelTurns;
    private double _crankTurnsReported;
    private double _wheelEventS;
    private double _crankEventS;
    private int _packet;

    public VirtualNeo(double chainGear) => ChainGear = chainGear;

    /// <summary>Chainring ÷ cog of the real chain.</summary>
    public double ChainGear { get; set; }

    /// <summary>The hardest gear it can do ÷ chain gear; a test may ask what a trainer without that limit would do.</summary>
    public double Limit { get; set; } = CutOff;

    /// <summary>Share of the real cadence that it reports at a time (s), e.g. 0.5 during a misread.</summary>
    public Func<double, double> Misread { get; set; } = _ => 1;

    /// <summary>How it filters its cadence reading; the tests also try the other values that fit the logs.</summary>
    public double ReadingDelayS { get; set; } = 2.0;

    public double ReadingWindowS { get; set; } = 5.0;

    /// <summary>A plain average instead of the median (fits the logs less well).</summary>
    public bool AveragesReading { get; set; }

    public double FollowS { get; set; } = 1.5;

    public enum Modes
    {
        Slope,
        Erg,
        Shifting,
    }

    public Modes Mode { get; private set; } = Modes.Slope;

    public double TimeS { get; private set; }

    /// <summary>The ratio it was told last (NaN = none yet).</summary>
    public double SentRatio { get; private set; } = double.NaN;

    public double GradePercent { get; private set; }

    public double RollingResistance { get; private set; } = 0.004;

    public double WindResistance { get; private set; } = 0.51;

    public double MassKg { get; private set; } = 83;

    public double ErgTargetW { get; private set; }

    /// <summary>The gear the pedals feel, chainring ÷ cog.</summary>
    public double AppliedGear => _k * ChainGear;

    public double SpeedMps { get; private set; }

    /// <summary>The rider's real cadence.</summary>
    public double CadenceRpm => _smoothOmega * 60 / (2 * Math.PI);

    public double CrankAngle { get; private set; }

    public double CrankOmega => _omega;

    /// <summary>What the pedals really take at this moment (W).</summary>
    public double PedalPowerW { get; private set; }

    /// <summary>The power it reports (about a second late).</summary>
    public double ReportedPowerW => _powerLagged;

    public double ReportedCadenceRpm => Math.Round(CadenceRpm * Misread(TimeS));

    public double RoadForce(double speedMps)
    {
        double theta = Math.Atan(GradePercent / 100);
        return (MassKg * Gravity * (Math.Sin(theta) + RollingResistance)) + (0.5 * WindResistance * speedMps * speedMps);
    }

    // ------------------------------------------------------------------ commands from the app

    public List<(double T, double Ratio)> RatiosSent { get; } = new();

    public bool Write(string address, Guid characteristic, byte[] data)
    {
        if (characteristic == TacxFec.TxCharacteristic) Fec(TacxFec.UnwrapPage(data));
        else if (characteristic == ZwiftController.SyncRxChar && data.Length > 2 && data[0] == 0x04) Zwift(data);
        return true;
    }

    private void Later(Action apply) => _pending.Add((TimeS + CommandDelayS, apply));

    private void Fec(byte[] page)
    {
        switch (page[0])
        {
            case 0x31:
                double watts = (page[6] | page[7] << 8) / 4.0;
                Later(() => (Mode, ErgTargetW) = (Modes.Erg, watts));
                break;
            case 0x32:
                Later(() => WindResistance = page[5] * 0.01);
                break;
            case 0x33:
                double grade = (page[5] | page[6] << 8) * 0.01 - 200;
                Later(() => (Mode, GradePercent, RollingResistance) = (Modes.Slope, grade, page[7] * 0.00005));
                break;
            case 0x37:
                Later(() => MassKg = ((page[1] | page[2] << 8) * 0.01) + ((page[4] >> 4 | page[5] << 4) * 0.05));
                break;
        }
    }

    private void Zwift(byte[] data)
    {
        int kind = data[1] >> 3;
        var fields = Fields(data, 3);
        if (kind == 4)
        {
            long zigzag = (long)fields[2];
            double grade = ((zigzag >> 1) ^ -(zigzag & 1)) / 100.0;
            Later(() => (Mode, GradePercent, WindResistance, RollingResistance) = (Modes.Shifting, grade, fields[3] / 10000.0, fields[4] / 100000.0));
        }
        else if (kind == 5)
        {
            double ratio = fields[2] / 10000.0;
            RatiosSent.Add((TimeS, ratio));
            Later(() => SentRatio = ratio);
            if (fields.ContainsKey(5)) Later(() => MassKg = (fields[4] + fields[5]) / 100.0);
        }
    }

    internal static Dictionary<int, ulong> Fields(byte[] data, int start)
    {
        var fields = new Dictionary<int, ulong>();
        int i = start;
        while (i < data.Length)
        {
            int field = data[i++] >> 3;
            ulong value = 0;
            for (int shift = 0; i < data.Length; shift += 7)
            {
                byte b = data[i++];
                value |= (ulong)(b & 0x7f) << shift;
                if (b < 0x80) break;
            }

            fields[field] = value;
        }

        return fields;
    }

    // ------------------------------------------------------------------ physics

    /// <summary>The rider presses on the pedals with <paramref name="torqueNm"/> for <paramref name="dt"/> seconds.</summary>
    public void Step(double dt, double torqueNm)
    {
        var (g, m, road) = Prepare(dt);
        // Force through the chain so that legs and wheel move together; none while the wheel runs ahead (freewheel).
        double push = ((_omega * g) - SpeedMps + (dt * ((g * torqueNm / LegsKgM2) + (road / m)))) / (dt * ((g * g / LegsKgM2) + (1 / m)));
        push = Math.Max(0, push);
        _omega = Math.Max(0, _omega + (dt * (torqueNm - (push * g)) / LegsKgM2));
        Finish(dt, push, m, road);
    }

    /// <summary>The same with the legs' cadence given (to replay a recorded ride): the power follows from it.</summary>
    public void StepAtCadence(double dt, double cadenceRpm)
    {
        var (g, m, road) = Prepare(dt);
        _omega = cadenceRpm * 2 * Math.PI / 60;
        Finish(dt, Math.Max(0, (m * ((_omega * g) - SpeedMps) / dt) + road), m, road);
    }

    /// <summary>A replay starts at the speed that the recorded ride had there.</summary>
    public void StartAt(double cadenceRpm, double appliedGear, double powerW)
    {
        _omega = _smoothOmega = cadenceRpm * 2 * Math.PI / 60;
        _k = appliedGear / ChainGear;
        SpeedMps = cadenceRpm / 60 * appliedGear * WheelM;
        _powerLagged = powerW;
    }

    private (double Metres, double Kg, double Force) Prepare(double dt)
    {
        TimeS += dt;
        for (int i = 0; i < _pending.Count;)
        {
            if (_pending[i].AtS > TimeS)
            {
                i++;
                continue;
            }

            _pending[i].Apply();
            _pending.RemoveAt(i);
        }

        _readingTimer += dt;
        if (_readingTimer >= 0.25)
        {
            _readingTimer -= 0.25;
            _readings.Add((TimeS, Misread(TimeS)));
            _readings.RemoveAll(r => r.T < TimeS - 12);
        }

        double target = Mode == Modes.Shifting && !double.IsNaN(SentRatio) ? Math.Min(SentRatio * CadenceShareAsSeen() / ChainGear, Limit) : 1;
        _k += (target - _k) * (1 - Math.Exp(-dt / FollowS));
        double kg = Mode == Modes.Shifting ? Math.Min(MassKg, FlywheelKg / (_k * _k)) : SlopeModeKg;
        if (Mode == Modes.Erg) _ergForce += ((ErgTargetW / Math.Max(1, SpeedMps)) - _ergForce) * (1 - Math.Exp(-dt / 0.6));
        else _ergForce = RoadForce(SpeedMps);
        return (AppliedGear * WheelM / (2 * Math.PI), kg, _ergForce);
    }

    private void Finish(double dt, double push, double kg, double road)
    {
        SpeedMps = Math.Max(0, SpeedMps + (dt * (push - road) / kg));
        PedalPowerW = push * SpeedMps;
        _powerLagged += (PedalPowerW - _powerLagged) * (1 - Math.Exp(-dt / PowerLagS));
        _smoothOmega += (_omega - _smoothOmega) * (1 - Math.Exp(-dt / 0.35));
        CrankAngle += _omega * dt;
        Count(ref _wheelTurns, ref _wheelEventS, SpeedMps / WheelM * dt, dt);
        Count(ref _crankTurnsReported, ref _crankEventS, CadenceRpm * Misread(TimeS) / 60 * dt, dt);
    }

    private void Count(ref double turns, ref double eventS, double add, double dt)
    {
        double before = Math.Floor(turns);
        turns += add;
        if (Math.Floor(turns) > before) eventS = TimeS - (dt * (turns - Math.Floor(turns)) / add);
    }

    /// <summary>Its own view of cadence ÷ real cadence (it takes the chain gear for this much smaller or bigger).</summary>
    private double CadenceShareAsSeen()
    {
        var seen = _readings.Where(r => r.T >= TimeS - ReadingDelayS - ReadingWindowS && r.T <= TimeS - ReadingDelayS).Select(r => r.Share).OrderBy(s => s).ToList();
        if (seen.Count == 0) return 1;
        return AveragesReading ? seen.Average() : seen[seen.Count / 2];
    }

    // ------------------------------------------------------------------ notifications to the app (call 4 times a second)

    public IEnumerable<(Guid Characteristic, byte[] Data)> Notifications()
    {
        _packet++;
        yield return (TacxFec.RxCharacteristic, _packet % 4 == 0 ? Fec10() : DeviceHubTests.Fec19((int)Math.Round(ReportedPowerW), (int)ReportedCadenceRpm));
        yield return (GattUuids.FromShort(GattUuids.CyclingPowerMeasurement), CyclingPower(withCranks: _packet % 7 is 0 or 3));
    }

    private byte[] Fec10()
    {
        int mmps = (int)Math.Round(SpeedMps * 1000);
        var msg = new byte[] { 0xA4, 0x09, 0x4E, 0x05, 0x10, 0x19, 0x00, 0x00, (byte)mmps, (byte)(mmps >> 8), 0xFF, 0x24, 0x00 };
        msg[12] = msg.Take(12).Aggregate((byte)0, (a, b) => (byte)(a ^ b));
        return msg;
    }

    private byte[] CyclingPower(bool withCranks)
    {
        var data = new List<byte>();
        void U16(int v) => data.AddRange(new[] { (byte)v, (byte)(v >> 8) });
        U16(withCranks ? 0x30 : 0x10);
        U16((int)Math.Round(ReportedPowerW));
        uint wheel = (uint)Math.Floor(_wheelTurns);
        U16((int)(wheel & 0xFFFF));
        U16((int)(wheel >> 16));
        U16((int)((long)(_wheelEventS * 2048) & 0xFFFF));
        if (!withCranks) return data.ToArray();
        U16((int)Math.Floor(_crankTurnsReported) & 0xFFFF);
        U16((int)((long)(_crankEventS * 1024) & 0xFFFF));
        return data.ToArray();
    }
}
