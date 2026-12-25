using FreeVelo.Core.Physics;
using FreeVelo.Devices.Ble;
using FreeVelo.Devices.Session;
using FreeVelo.Devices.Tacx;
using FreeVelo.Devices.Zwift;

namespace FreeVelo.Devices.Tests;

/// <summary>
/// A rider with a real pedal stroke: strong when pushing down, weak at the dead spots, one leg stronger than the other,
/// no two strokes alike. The cadence is not given: it comes out of effort and resistance, as on the road.
/// </summary>
internal sealed class VirtualRider
{
    private readonly Random _random = new(7);
    private double _strokeWobble;
    private int _stroke = -1;

    /// <summary>Power of a free effort at <see cref="AtRpm"/>; at a higher cadence the legs get less onto the pedals.</summary>
    public double EffortW { get; set; } = 200;

    public double AtRpm { get; set; } = 88;

    /// <summary>The legs cannot follow any faster than this.</summary>
    public double LegsMaxRpm { get; set; } = 150;

    /// <summary>In ERG blocks: presses as hard as it takes to keep the cadence.</summary>
    public double? HoldsRpmAtW { get; set; }

    /// <summary>How uneven a stroke is: 0 = perfectly round, 0.8 = normal, 1 = nothing at all in the dead spots.</summary>
    public double Uneven { get; set; } = 0.8;

    /// <summary>How much stronger one leg is.</summary>
    public double Limp { get; set; } = 0.08;

    public double Torque(double crankAngle, double omega)
    {
        double preferred = AtRpm * 2 * Math.PI / 60, max = LegsMaxRpm * 2 * Math.PI / 60;
        double uneven = Uneven * Math.Min(1, omega / (preferred / 2)); // almost standing still, everybody gets over the dead spots
        double mean = HoldsRpmAtW.HasValue
            ? Math.Max(0, (HoldsRpmAtW.Value / preferred) + (8 * (preferred - omega)))
            : EffortW / preferred * Math.Max(0, Math.Min(1.5, (max - omega) / (max - preferred)));
        int stroke = (int)Math.Floor(crankAngle / Math.PI);
        if (stroke != _stroke) (_stroke, _strokeWobble) = (stroke, (_random.NextDouble() - 0.5) * 0.12);
        double scale = Uneven == 0 ? 0 : 1;
        return mean * (1 - (uneven * Math.Cos(2 * crankAngle))) * (1 + (scale * Limp * (stroke % 2 == 0 ? 1 : -1))) * (1 + (scale * _strokeWobble));
    }
}

/// <summary>The app's real <see cref="DeviceHub"/> with a <see cref="VirtualNeo"/> and a <see cref="VirtualRider"/>.</summary>
internal sealed class VirtualRide
{
    public const string Address = "00:00:00:00:00:01";

    public static readonly Guid[] NeoServices =
    {
        GattUuids.FromShort(GattUuids.CyclingPowerService), GattUuids.FromShort(GattUuids.CyclingSpeedCadenceService), TacxFec.Service, ZwiftController.RideService,
    };

    private const double Dt = 0.005;
    private const double Crr = 0.005, Cw = 0.441;
    private long _nowMs = 1_000_000;
    private double _untilTick;

    public VirtualRide(double chainGear, int gears = VirtualGears.DefaultCount)
    {
        Neo = new VirtualNeo(chainGear);
        Hub = new DeviceHub(Neo, () => _nowMs) { RiderWeightKg = 78 };
        Hub.Log += message => Log.Add($"{Neo.TimeS:0.0} {message}");
        Hub.OnReady(Address, NeoServices);
        Gears = new VirtualGears(gears);
    }

    public VirtualNeo Neo { get; }

    public VirtualRider Rider { get; } = new();

    /// <summary>Instead of the <see cref="Rider"/>: legs with a recorded cadence (s → rpm).</summary>
    public Func<double, double>? RecordedLegs { get; set; }

    public DeviceHub Hub { get; }

    public VirtualGears Gears { get; }

    public List<string> Log { get; } = new();

    /// <summary>Four times a second: what the rider wants, does and feels.</summary>
    public List<(double T, double Meant, double Applied, double Rpm, double PowerW, double SpeedMps)> Samples { get; } = new();

    public double GradePercent { get; set; }

    public double RollingResistance { get; set; } = Crr;

    public double WindResistance { get; set; } = Cw;

    /// <summary>An ERG block (warm-up): the rider keeps the cadence.</summary>
    public void Erg(double seconds, int watts, double rpm = 90)
    {
        Rider.HoldsRpmAtW = watts;
        double before = Rider.AtRpm;
        Rider.AtRpm = rpm;
        Run(seconds, () => Hub.SetErgTarget(watts));
        Rider.AtRpm = before;
        Rider.HoldsRpmAtW = null;
    }

    /// <summary>Free riding with virtual gears, as the app's ride controller does it.</summary>
    public void Free(double seconds, Action? each = null) => Run(seconds, () =>
    {
        each?.Invoke();
        Gear();
        Hub.SetSimulation(GradePercent, RollingResistance, WindResistance);
    });

    private void Gear()
    {
        if (Hub.HardestVirtualGear is double hardest) Gears.Fit(hardest, Hub.UsesTrainerShifting);
        Hub.SetVirtualGear(Gears.Ratio);
    }

    /// <summary>The rider presses as hard as it takes to turn the present gear at this cadence on the road.</summary>
    public void PressFor(double rpm)
    {
        double speed = rpm / 60 * Gears.Ratio * VirtualNeo.WheelM;
        Rider.AtRpm = rpm;
        Rider.EffortW = VirtualGears.RoadForce(GradePercent, speed, 86, Crr, Cw) * speed;
    }

    private void Run(double seconds, Action app)
    {
        double end = Neo.TimeS + seconds, rpm = Neo.CadenceRpm;
        while (Neo.TimeS < end - (Dt / 2))
        {
            if (RecordedLegs == null)
            {
                Neo.Step(Dt, Rider.Torque(Neo.CrankAngle, Neo.CrankOmega));
            }
            else
            {
                rpm += (RecordedLegs(Neo.TimeS) - rpm) * (1 - Math.Exp(-Dt / 0.6));
                Neo.StepAtCadence(Dt, rpm);
            }

            _nowMs = 1_000_000 + (long)Math.Round(Neo.TimeS * 1000);
            _untilTick -= Dt;
            if (_untilTick > 0) continue;
            _untilTick += 0.25;
            foreach (var (characteristic, data) in Neo.Notifications()) Hub.OnData(Address, characteristic, data);
            app();
            Hub.Tick();
            Samples.Add((Neo.TimeS, Gears.Ratio, Neo.AppliedGear, Neo.CadenceRpm, Neo.ReportedPowerW, Neo.SpeedMps));
        }
    }

    /// <summary>Averages over the last seconds.</summary>
    public (double Applied, double Rpm, double PowerW, double SpeedMps) Last(double seconds)
    {
        var last = Samples.Where(s => s.T > Neo.TimeS - seconds).ToList();
        return (last.Average(s => s.Applied), last.Average(s => s.Rpm), last.Average(s => s.PowerW), last.Average(s => s.SpeedMps));
    }

    /// <summary>
    /// The same rider on a real bike in one gear on the same road (the target): cadence, power and speed once it runs steadily.
    /// </summary>
    public static (double Rpm, double PowerW, double SpeedMps) OnTheRoad(VirtualRider rider, double ratio, double gradePercent, double massKg = 86)
    {
        double g = ratio * VirtualNeo.WheelM / (2 * Math.PI), v = 5, angle = 0, energy = 0;
        const double settle = 150, measure = 20;
        double turned = 0;
        for (double t = 0; t < settle + measure; t += Dt)
        {
            double omega = v / g, torque = rider.Torque(angle, omega);
            v = Math.Max(0.3, v + (Dt * ((torque / g) - VirtualGears.RoadForce(gradePercent, v, massKg, Crr, Cw)) / massKg));
            angle += omega * Dt;
            if (t < settle) continue;
            energy += torque * omega * Dt;
            turned += omega * Dt;
        }

        double rpm = turned / measure * 60 / (2 * Math.PI);
        return (rpm, energy / measure, rpm / 60 * ratio * VirtualNeo.WheelM);
    }
}
