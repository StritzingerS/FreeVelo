using System;
using System.Collections.Generic;
using System.Linq;
using FreeVelo.Devices.Ble;
using FreeVelo.Devices.CyclingPower;
using FreeVelo.Devices.Ftms;
using FreeVelo.Devices.HeartRate;
using FreeVelo.Devices.Tacx;
using FreeVelo.Devices.Zwift;

namespace FreeVelo.Devices.Session
{
    /// <summary>Writes a payload to a characteristic of a connected device (implemented by the BLE layer).</summary>
    public interface IBleWriter
    {
        bool Write(string address, Guid characteristic, byte[] data);
    }

    /// <summary>A write to send <see cref="OffsetMs"/> after the schedule starts.</summary>
    public readonly struct ScheduledWrite
    {
        public ScheduledWrite(long offsetMs, string address, Guid characteristic, byte[] data)
        {
            OffsetMs = offsetMs;
            Address = address;
            Characteristic = characteristic;
            Data = data;
        }

        public long OffsetMs { get; }

        public string Address { get; }

        public Guid Characteristic { get; }

        public byte[] Data { get; }
    }

    public enum TrainerProtocol
    {
        None,
        Ftms,
        TacxFec,
    }

    /// <summary>Which device delivers the power value.</summary>
    public enum PowerSource
    {
        /// <summary>Trainer power (falls back to the power meter if no trainer is connected).</summary>
        Trainer,

        /// <summary>External power meter, e.g. pedals (falls back to the trainer).</summary>
        PowerMeter,
    }

    /// <summary>Combined live values of all connected devices.</summary>
    public sealed class LiveData
    {
        public int? PowerW { get; internal set; }

        public double? CadenceRpm { get; internal set; }

        /// <summary>Speed reported by the trainer (not used for the virtual speed).</summary>
        public double? TrainerSpeedKmh { get; internal set; }

        public int? HeartRateBpm { get; internal set; }

        public int? TrainerPowerW { get; internal set; }

        public int? PowerMeterPowerW { get; internal set; }

        public IReadOnlyList<double> LatestRrIntervalsMs { get; internal set; } = Array.Empty<double>();
    }

    /// <summary>
    /// Device-independent session logic: assigns roles to connected devices, merges their data
    /// and controls the trainer (ERG / SIM) via FTMS or Tacx FE-C.
    /// Call <see cref="Tick"/> regularly (e.g. 4×/s); it is the only place where commands are sent.
    /// </summary>
    public sealed class DeviceHub
    {
        /// <summary>Values older than this are dropped.</summary>
        public const long StaleAfterMs = 3000;

        /// <summary>
        /// The trainer's power, cadence and speed are kept this long while it stays connected: trainers send all the
        /// time, also when standing still, so a pause means a congested link (seen on a Neo: 2–5 s between
        /// notifications for a minute and a half), not a rider who stopped. Dropping them after 3 s made power and
        /// cadence flicker between 0 and the real value, and the virtual bike slow down.
        /// </summary>
        public const long TrainerStaleAfterMs = 6000;

        /// <summary>Maximum ERG change per second when ramping to a new target.</summary>
        public const double ErgRampWattsPerSecond = 50;

        /// <summary>ERG targets are reduced while the cadence stays below this value.</summary>
        public const double LowCadenceRpm = 45;

        /// <summary>Bike weight for the simulated road.</summary>
        private const double BikeWeightKg = 8;

        private const long LowCadenceDelayMs = 3000;
        private const double LowCadenceFactor = 0.7;
        private const long SimMinIntervalMs = 1000;
        private const long FecUserConfigMinIntervalMs = 10_000;
        private const long FtmsControlRetryMs = 5000;

        /// <summary>
        /// The ERG target is sent again this often even when it did not change: a command lost on the radio (a write
        /// that timed out, a busy Bluetooth stack) would otherwise leave the trainer on an old target for the whole
        /// interval.
        /// </summary>
        public const long ErgRefreshMs = 5000;

        /// <summary>The same for the road in SIM mode.</summary>
        public const long SimRefreshMs = 10_000;

        /// <summary>
        /// A trainer's own protocol (FTMS / FE-C) is preferred for power and cadence; its Cycling Power service fills in
        /// when nothing came that way for this long. On a congested link the Neo's FE-C pages came seconds apart while
        /// its Cycling Power notifications still got through every second or two.
        /// </summary>
        private const long ProtocolPreferredMs = 2000;

        /// <summary>Steps of an ERG ramp go out at most this often (the final target right away).</summary>
        private const long ErgStepIntervalMs = 500;

        /// <summary>After a failed write to the trainer, everything is sent again after this pause.</summary>
        private const long WriteFailedRetryMs = 1000;

        // "Long ago" without overflowing in (now - NeverMs).
        private const long NeverMs = long.MinValue / 4;

        private static readonly Guid FtmsService = GattUuids.FromShort(GattUuids.FitnessMachineService);
        private static readonly Guid CyclingPowerService = GattUuids.FromShort(GattUuids.CyclingPowerService);
        private static readonly Guid HeartRateService = GattUuids.FromShort(GattUuids.HeartRateService);
        private static readonly Guid IndoorBikeDataChar = GattUuids.FromShort(GattUuids.IndoorBikeData);
        private static readonly Guid ControlPointChar = GattUuids.FromShort(GattUuids.FitnessMachineControlPoint);
        private static readonly Guid TrainingStatusChar = GattUuids.FromShort(GattUuids.TrainingStatus);
        private static readonly Guid CyclingPowerChar = GattUuids.FromShort(GattUuids.CyclingPowerMeasurement);
        private static readonly Guid HeartRateChar = GattUuids.FromShort(GattUuids.HeartRateMeasurement);

        private readonly IBleWriter _writer;
        private readonly Func<long> _clockMs;
        private readonly Dictionary<string, HashSet<Guid>> _services = new Dictionary<string, HashSet<Guid>>();
        private readonly Dictionary<string, CrankCadenceCalculator> _cadence = new Dictionary<string, CrankCadenceCalculator>();

        private (long Ms, int Value)? _trainerPowerValue;
        private (long Ms, int Value)? _meterPowerValue;
        private (long Ms, double Value)? _trainerCadence;
        private readonly CadenceGlitchFilter _trainerCadenceFilter = new CadenceGlitchFilter();
        private readonly TrainerCounters _counters = new TrainerCounters();
        private (long Ms, double Value)? _meterCadence;
        private (long Ms, double Value)? _trainerSpeed;
        private (long Ms, int Value)? _heartRate;
        private (long Ms, int Value)? _trainerHeartRate;
        private long _protocolPowerMs = NeverMs;
        private long _protocolCadenceMs = NeverMs;

        // Trainer control state
        private bool _ergMode;
        private int _ergTarget;
        private double _ergSent = double.NaN;
        private double _ergCurrent = double.NaN;
        private long _lastTickMs;
        private double _simGrade;
        private double _simCrr = 0.004;
        private double _simCw = 0.51;
        private double _simSentGrade = double.NaN;
        private long _simSentMs = NeverMs;
        private bool _resendNeeded;
        private bool _ftmsControlGranted;
        private bool _ftmsControlRequested;
        private long _ftmsControlRequestedMs;
        private long _lowCadenceSinceMs = -1;
        private bool _ergFromGears;
        private bool _simScale = true;

        // Virtual shifting in the trainer (Zwift protocol)
        private double? _gearRatio;
        private double _gearSent = double.NaN;
        private bool _shiftHandshakeSent;
        private bool _shiftGradeSent;
        private bool _shiftWasUsed;
        private bool _gearCorrected;

        /// <summary>What is known about the shifting of the connected trainer if it is a Tacx (null for others).</summary>
        private NeoShifting? _neo;

        private sealed class ControllerLink
        {
            public bool ClickV2;
            public long HandshakeMs = NeverMs;
            public ZwiftControllerState State = ZwiftControllerState.Connecting;
            public HashSet<ZwiftButton> Held = new HashSet<ZwiftButton>();
            public int? Battery;
            public readonly ClickLockStatus LockStatus = new ClickLockStatus();
        }

        private readonly Dictionary<string, ControllerLink> _controllers = new Dictionary<string, ControllerLink>();
        private byte? _ftmsTrainingStatus;
        private long _ergOverSinceMs = -1;
        private long _ergTooFastUntilMs = NeverMs;
        private bool _fecUserConfigRequested;
        private long _fecUserConfigSentMs = NeverMs;
        private long _ergSentMs = NeverMs;
        private bool _trainerReady;
        private long _writeRetryAtMs = NeverMs;

        public DeviceHub(IBleWriter writer, Func<long> clockMs)
        {
            _writer = writer;
            _clockMs = clockMs;
        }

        public string? TrainerAddress { get; private set; }

        public TrainerProtocol TrainerProtocol { get; private set; }

        public string? PowerMeterAddress { get; private set; }

        public string? HeartRateAddress { get; private set; }

        private string? _relayHeartRateAddress;

        /// <summary>
        /// Where the heart rate comes from: the heart rate sensor, or else a trainer / power meter that is passing on
        /// a heart rate right now (null when there is none).
        /// </summary>
        public string? HeartRateSource =>
            HeartRateAddress ?? (Fresh(_trainerHeartRate, _clockMs()) && _relayHeartRateAddress != null ? _relayHeartRateAddress : null);

        public PowerSource PowerSource { get; set; } = PowerSource.Trainer;

        /// <summary>Rider weight sent to Tacx FE-C trainers (SIM physics).</summary>
        public double RiderWeightKg { get; set; } = 75;

        /// <summary>Scales the grade sent to the trainer (0–1), e.g. 0.5 = climbs feel half as steep.</summary>
        public double TrainerDifficulty { get; set; } = 1.0;

        /// <summary>Reduce ERG targets at low cadence (turn off for ramp tests, where failing is the goal).</summary>
        public bool LowCadenceProtectionEnabled { get; set; } = true;

        /// <summary>True while the ERG target is reduced because of low cadence.</summary>
        public bool LowCadenceProtectionActive { get; private set; }

        public bool IsErgMode => _ergMode;

        /// <summary>
        /// FTMS training status "speed outside of control region – high": the wheel turns too fast for the trainer
        /// to get down to the ERG target even at minimum resistance (typical for rollers like the Elite Nero).
        /// </summary>
        public const byte FtmsStatusSpeedTooHigh = 0x0A;

        /// <summary>
        /// True while the trainer cannot hold the ERG target because the rider is too fast (gear too big): the
        /// trainer reports it, or the power stays clearly above the target.
        /// </summary>
        public bool ErgSpeedTooHigh { get; private set; }

        /// <summary>Estimated speed (km/h) at which the trainer could hold the current ERG target.</summary>
        public double? ErgMaxSpeedKmh { get; private set; }

        /// <summary>The ERG target currently sent to the trainer (after ramping/protection).</summary>
        public int? SentErgTargetW => double.IsNaN(_ergSent) ? (int?)null : (int)Math.Round(_ergSent);

        /// <summary>Raised for diagnostics (commands, roles, trainer responses).</summary>
        public event Action<string>? Log;

        /// <summary>A Zwift controller button went down (once per press).</summary>
        public event Action<ZwiftButton>? ControllerButton;

        /// <summary>Connected Zwift controllers and their state (Locked = Click V2 left unit not unlocked by Zwift).</summary>
        public IReadOnlyList<(string Address, ZwiftControllerState State, int? Battery)> Controllers =>
            _controllers.Select(c => (c.Key, c.Value.State, c.Value.Battery)).ToList();

        public bool IsController(string address) => _controllers.ContainsKey(address);

        // ------------------------------------------------------------------ connection events

        /// <summary>A device finished connecting; <paramref name="services"/> are its GATT services.</summary>
        public void OnReady(string address, IEnumerable<Guid> services)
        {
            var set = new HashSet<Guid>(services);
            _services[address] = set;

            if (ZwiftController.IsController(set) && !ZwiftTrainer.SupportsShifting(set, FtmsService, TacxFec.Service))
            {
                // Zwift Click / Click V2 / Play: buttons only, never trainer or power meter.
                _controllers[address] = new ControllerLink { ClickV2 = set.Contains(ZwiftController.RideService) };
                Log?.Invoke($"{address}: Zwift controller");
                return;
            }

            if (set.Contains(FtmsService) && TrainerProtocol != TrainerProtocol.Ftms)
            {
                SetTrainer(address, TrainerProtocol.Ftms);
            }
            else if (set.Contains(TacxFec.Service) && TrainerProtocol == TrainerProtocol.None)
            {
                SetTrainer(address, TrainerProtocol.TacxFec);
            }
            else if (set.Contains(CyclingPowerService) && address != TrainerAddress && PowerMeterAddress == null)
            {
                PowerMeterAddress = address;
                Log?.Invoke($"{address}: power meter");
            }

            // Heart rate role only for a real heart rate sensor. Trainers and power meters that offer the heart rate
            // service (e.g. a KICKR passing on a strap paired with it) only count while they actually send values.
            bool combined = set.Contains(FtmsService) || set.Contains(TacxFec.Service) || set.Contains(CyclingPowerService);
            if (set.Contains(HeartRateService) && !combined && (HeartRateAddress == null || HeartRateAddress == _relayHeartRateAddress))
            {
                HeartRateAddress = address;
                Log?.Invoke($"{address}: heart rate");
            }

            if (address == TrainerAddress)
            {
                // (Re)connected: the trainer may have lost its target.
                _trainerReady = true;
                _resendNeeded = true;
                _writeRetryAtMs = NeverMs;
                _ftmsControlGranted = false;
                _ftmsControlRequested = false;
                _shiftHandshakeSent = false;
                _shiftGradeSent = false;
                _gearSent = double.NaN;
                if (TrainerSupportsShifting)
                {
                    Log?.Invoke($"{address}: trainer supports virtual shifting");
                    if (set.Contains(TacxFec.Service)) _neo ??= new NeoShifting();
                }
            }
        }

        /// <summary>The trainer has virtual shifting built in (Zwift protocol, see <see cref="ZwiftTrainer"/>).</summary>
        public bool TrainerSupportsShifting =>
            TrainerAddress != null && _services.TryGetValue(TrainerAddress, out var s) && ZwiftTrainer.SupportsShifting(s, FtmsService, TacxFec.Service);

        /// <summary>Virtual gears are being done by the trainer itself right now (SIM mode with a gear set).</summary>
        public bool UsesTrainerShifting => TrainerSupportsShifting && _gearRatio.HasValue && !_ergMode;

        /// <summary>
        /// Virtual gear for trainers with built-in shifting, chainring ÷ cog (null = no virtual gears). With such a
        /// trainer, SIM mode then sends the plain road and this gear, and the trainer works out the resistance; other
        /// trainers ignore it (the app adjusts the grade instead).
        /// </summary>
        public void SetVirtualGear(double? ratio) => _gearRatio = ratio;

        /// <summary>
        /// The gear the chain is in (chainring ÷ cog) as read from the trainer, or remembered from an earlier ride; null
        /// while not known or if the trainer doesn't show it.
        /// </summary>
        public double? ChainGear => _neo?.ChainGear;

        /// <summary>How far the trainer's virtual gears go depends on the gear of the bike (Tacx).</summary>
        public bool HasVirtualGearLimit => _neo != null;

        /// <summary><see cref="ChainGear"/> was read from the trainer since it was connected.</summary>
        public bool IsChainGearMeasured => _neo != null && _neo.IsChainGearMeasured;

        /// <summary>The hardest virtual gear the trainer can do with the chain where it is; null = no limit known.</summary>
        public double? HardestVirtualGear => _neo?.HardestGear;

        /// <summary>Starts from the chain gear of an earlier ride until the trainer shows the present one.</summary>
        public void RememberChainGear(double chainGear) => _neo?.Remember(chainGear);

        /// <summary>The chain gear was read for the first time or changed (address of the trainer, chainring ÷ cog).</summary>
        public event Action<string, double>? ChainGearChanged;

        /// <summary>A device disconnected (it may reconnect automatically and call <see cref="OnReady"/> again).</summary>
        public void OnDisconnected(string address)
        {
            _cadence.Remove(address);
            if (_controllers.TryGetValue(address, out var controller))
            {
                controller.State = ZwiftControllerState.Connecting;
                controller.HandshakeMs = NeverMs;
                controller.Held.Clear();
            }

            if (address == TrainerAddress)
            {
                // Kept longer than other values while connected (TrainerStaleAfterMs), so dropped right away here.
                _trainerPowerValue = null;
                _trainerCadence = null;
                _trainerSpeed = null;
                _trainerReady = false;
                _ftmsControlGranted = false;
                _ftmsControlRequested = false;
                _ftmsTrainingStatus = null;
                _trainerCadenceFilter.Reset();
                _neo?.OnDisconnected();
            }
        }

        /// <summary>The user removed a device: forget its role.</summary>
        public void Forget(string address)
        {
            OnDisconnected(address);
            _services.Remove(address);
            _controllers.Remove(address);
            if (TrainerAddress == address)
            {
                TrainerAddress = null;
                TrainerProtocol = TrainerProtocol.None;
                _trainerReady = false;
                _neo = null;
                _counters.Reset();
            }

            if (PowerMeterAddress == address) PowerMeterAddress = null;
            if (HeartRateAddress == address) HeartRateAddress = null;
        }

        private void SetTrainer(string address, TrainerProtocol protocol)
        {
            if (PowerMeterAddress == address) PowerMeterAddress = null;
            if (TrainerAddress != address)
            {
                _neo = null;
                _counters.Reset();
            }

            TrainerAddress = address;
            TrainerProtocol = protocol;
            Log?.Invoke($"{address}: trainer ({protocol})");
        }

        /// <summary>
        /// A write could not be delivered (the BLE layer reports it). For the trainer, all commands go out again
        /// shortly after: without this, a lost ERG target stayed lost until the next interval.
        /// </summary>
        public void OnWriteFailed(string address, Guid characteristic)
        {
            if (address != TrainerAddress || !_trainerReady) return;
            if (characteristic == ZwiftController.SyncRxChar)
            {
                // Virtual shifting: start its session again (handshake, then road and gear).
                _shiftHandshakeSent = false;
                _shiftGradeSent = false;
                _gearSent = double.NaN;
            }

            if (_writeRetryAtMs == NeverMs) _writeRetryAtMs = _clockMs() + WriteFailedRetryMs;
        }

        // ------------------------------------------------------------------ data

        /// <summary>Notification or read value from a device.</summary>
        public void OnData(string address, Guid characteristic, byte[] data)
        {
            long now = _clockMs();
            bool isTrainer = address == TrainerAddress;

            if (_controllers.TryGetValue(address, out var controller))
            {
                OnControllerData(address, controller, characteristic, data, now);
                return;
            }

            if (characteristic == TrainingStatusChar && data.Length >= 2)
            {
                if (_ftmsTrainingStatus != data[1]) Log?.Invoke($"FTMS training status 0x{data[1]:X2}");
                _ftmsTrainingStatus = data[1];
            }
            else if (characteristic == IndoorBikeDataChar && IndoorBikeData.TryParse(data, out var ibd) && ibd != null)
            {
                if (ibd.PowerW.HasValue) _trainerPowerValue = (_protocolPowerMs = now, ibd.PowerW.Value);
                if (ibd.CadenceRpm.HasValue) OnTrainerCadence(_protocolCadenceMs = now, ibd.CadenceRpm.Value, ibd.PowerW);
                if (ibd.SpeedKmh.HasValue) _trainerSpeed = (now, ibd.SpeedKmh.Value);
                if (ibd.HeartRateBpm.HasValue && ibd.HeartRateBpm > 0) _trainerHeartRate = (now, ibd.HeartRateBpm.Value);
            }
            else if (characteristic == TacxFec.RxCharacteristic && FecData.TryParse(data, out var fec) && fec != null)
            {
                if (fec.PowerW.HasValue) _trainerPowerValue = (_protocolPowerMs = now, fec.PowerW.Value);
                if (fec.CadenceRpm.HasValue) OnTrainerCadence(_protocolCadenceMs = now, fec.CadenceRpm.Value, Value(_trainerPowerValue, now, TrainerStaleAfterMs));
                if (fec.PowerUpdates.HasValue && fec.PowerSum.HasValue) _counters.OnPower(now, fec.PowerUpdates.Value, fec.PowerSum.Value);
                if (fec.SpeedKmh.HasValue) _trainerSpeed = (now, fec.SpeedKmh.Value);
                if (fec.HeartRateBpm.HasValue) _trainerHeartRate = (now, fec.HeartRateBpm.Value);
                if (fec.Page == 0x19 && fec.TrainerStatus.HasFlag(FecTrainerStatus.UserConfigurationRequired))
                {
                    _fecUserConfigRequested = true;
                }

                if (fec.CommandResult.HasValue && fec.CommandResult != FecCommandResult.Pass && fec.CommandResult != FecCommandResult.Pending)
                {
                    Log?.Invoke($"FE-C command 0x{fec.LastCommandPage:X2}: {fec.CommandResult}");
                }
            }
            else if (characteristic == ControlPointChar && FtmsControlPointResponse.TryParse(data, out var response) && response != null)
            {
                if (response.RequestOpCode == FtmsOpCode.RequestControl)
                {
                    _ftmsControlGranted = response.IsSuccess;
                }
                else if (response.Result == FtmsResultCode.ControlNotPermitted)
                {
                    _ftmsControlGranted = false;
                    _ftmsControlRequested = false;
                    _resendNeeded = true;
                }

                if (!response.IsSuccess) Log?.Invoke($"FTMS {response}");
            }
            else if (characteristic == CyclingPowerChar && CyclingPowerMeasurement.TryParse(data, out var cps) && cps != null)
            {
                if (!_cadence.TryGetValue(address, out var calc))
                {
                    calc = new CrankCadenceCalculator();
                    _cadence[address] = calc;
                }

                double? cadence = cps.CumulativeCrankRevolutions.HasValue && cps.LastCrankEventTime.HasValue
                    ? calc.Update(cps.CumulativeCrankRevolutions.Value, cps.LastCrankEventTime.Value, now)
                    : calc.CadenceRpm;

                if (isTrainer)
                {
                    if (cps.CumulativeCrankRevolutions.HasValue && cps.LastCrankEventTime.HasValue)
                    {
                        _counters.OnTurns(now, cps.CumulativeCrankRevolutions.Value, cps.LastCrankEventTime.Value, cps.CumulativeWheelRevolutions);
                    }

                    // Trainers with a dedicated protocol report power there; CPS fills in while that is silent.
                    if (TrainerProtocol == TrainerProtocol.None || now - _protocolPowerMs > ProtocolPreferredMs) _trainerPowerValue = (now, cps.PowerW);
                    if (cadence.HasValue && now - _protocolCadenceMs > ProtocolPreferredMs)
                    {
                        OnTrainerCadence(now, cadence.Value, Value(_trainerPowerValue, now, TrainerStaleAfterMs));
                    }

                    if (_neo != null && _neo.OnCyclingPower(now, cps, Value(_trainerCadence, now)))
                    {
                        Log?.Invoke(FormattableString.Invariant($"Chain gear {_neo.ChainGear:0.00}: virtual gears up to {_neo.HardestGear:0.00} possible"));
                        ChainGearChanged?.Invoke(address, _neo.ChainGear!.Value);
                    }
                }
                else
                {
                    _meterPowerValue = (now, cps.PowerW);
                    if (cadence.HasValue) _meterCadence = (now, cadence.Value);
                }
            }
            else if (characteristic == HeartRateChar && HeartRateMeasurement.TryParse(data, out var hr) && hr != null)
            {
                if (address == HeartRateAddress)
                {
                    _heartRate = (now, hr.Bpm);
                    Live.LatestRrIntervalsMs = hr.RrIntervalsMs;
                }
                else if (hr.Bpm > 0)
                {
                    // Passed on by a trainer / power meter: used only without a heart rate sensor of its own.
                    _trainerHeartRate = (now, hr.Bpm);
                    _relayHeartRateAddress = address;
                }
            }

            UpdateLive(now);
            if (isTrainer) TellMissedRiding(now);
        }

        private void OnTrainerCadence(long now, double rpm, int? powerW)
        {
            _trainerCadence = (now, _trainerCadenceFilter.Next(now, rpm, powerW));
            _neo?.OnCadence(now, rpm, powerW ?? 0);
        }

        /// <summary>
        /// The trainer is back after some time without any data (radio disturbed, connection set up again): what was ridden
        /// meanwhile, from its own counters. Only from trainers that count, i.e. at least crank turns.
        /// </summary>
        public event Action<MissedRiding>? MissedRidingCounted;

        private void TellMissedRiding(long now)
        {
            if (!(_counters.Back(now) is { } missed)) return;
            Log?.Invoke(FormattableString.Invariant($"Trainer silent for {missed.Seconds:0} s: {missed.PowerW} W, {missed.CadenceRpm} rpm meanwhile by its counters"));
            MissedRidingCounted?.Invoke(missed);
        }

        /// <summary>Combined live values (updated by <see cref="OnData"/> and <see cref="Tick"/>).</summary>
        public LiveData Live { get; } = new LiveData();

        private void UpdateLive(long now)
        {
            int? trainer = Value(_trainerPowerValue, now, TrainerStaleAfterMs);
            if (!trainer.HasValue && Live.TrainerPowerW.HasValue)
            {
                bool erg = _ergMode && !double.IsNaN(_ergSent);
                _counters.Lost(erg ? _ergSent : RecentPower(), Live.CadenceRpm ?? 0, erg ? null : SimulatedRoad());
            }

            int? meter = Value(_meterPowerValue, now);
            Live.TrainerPowerW = trainer;
            Live.PowerMeterPowerW = meter;
            Live.PowerW = PowerSource == PowerSource.PowerMeter ? meter ?? trainer : trainer ?? meter;

            double? trainerCad = Value(_trainerCadence, now, TrainerStaleAfterMs);
            double? meterCad = Value(_meterCadence, now);
            Live.CadenceRpm = PowerSource == PowerSource.PowerMeter ? meterCad ?? trainerCad : trainerCad ?? meterCad;

            Live.TrainerSpeedKmh = Value(_trainerSpeed, now, TrainerStaleAfterMs);
            Live.HeartRateBpm = Value(_heartRate, now) ?? Value(_trainerHeartRate, now);
        }

        private static bool Fresh<T>((long Ms, T Value)? sample, long now, long staleAfterMs = StaleAfterMs) where T : struct =>
            sample.HasValue && now - sample.Value.Ms <= staleAfterMs;

        private static T? Value<T>((long Ms, T Value)? sample, long now, long staleAfterMs = StaleAfterMs) where T : struct =>
            Fresh(sample, now, staleAfterMs) ? sample!.Value.Value : (T?)null;

        // ------------------------------------------------------------------ trainer control

        /// <summary>ERG mode: the trainer holds <paramref name="watts"/>. Large jumps are ramped.</summary>
        public void SetErgTarget(int watts) => SetErgTarget(watts, virtualGears: false);

        /// <summary>
        /// ERG target; <paramref name="virtualGears"/>: it comes from virtual gears ("SIM via ERG") – no low-cadence
        /// protection and no "too fast" hint, since the target already follows the cadence.
        /// </summary>
        public void SetErgTarget(int watts, bool virtualGears)
        {
            if (!_ergMode)
            {
                _ergMode = true;
                _ergCurrent = double.NaN; // start immediately at the first target
            }

            _ergFromGears = virtualGears;
            _ergTarget = Math.Max(0, watts);
        }

        /// <summary>SIM mode: the trainer simulates a road with this grade (before <see cref="TrainerDifficulty"/>).</summary>
        public void SetSimulation(double gradePercent, double rollingResistance = 0.004, double windResistanceKgPerM = 0.51) =>
            SetSimulation(gradePercent, rollingResistance, windResistanceKgPerM, scaleByDifficulty: true);

        /// <summary>
        /// SIM mode; <paramref name="scaleByDifficulty"/> = false when the grade was already prepared (virtual gears are
        /// computed from the grade after <see cref="TrainerDifficulty"/>).
        /// </summary>
        public void SetSimulation(double gradePercent, double rollingResistance, double windResistanceKgPerM, bool scaleByDifficulty)
        {
            _simScale = scaleByDifficulty;
            if (_ergMode)
            {
                _ergMode = false;
                _simSentGrade = double.NaN;
            }

            _simGrade = gradePercent;
            _simCrr = rollingResistance;
            _simCw = windResistanceKgPerM;
        }

        /// <summary>
        /// Trainer commands for a list of ERG targets (offset in seconds, watts), e.g. from
        /// WorkoutEngine.TargetsAhead: what the platform sends on its own while the app is in the background.
        /// Free-ride entries (null) keep the last target. Empty if no trainer is in ERG mode and ready.
        /// </summary>
        public IReadOnlyList<ScheduledWrite> BuildErgSchedule(IEnumerable<(double OffsetS, int? TargetW)> targets)
        {
            var result = new List<ScheduledWrite>();
            string? trainer = TrainerAddress;
            if (trainer == null || !_ergMode) return result;
            if (TrainerProtocol == TrainerProtocol.Ftms && !_ftmsControlGranted) return result;
            foreach (var (offset, watts) in targets)
            {
                if (!watts.HasValue) continue;
                byte[] command = TrainerProtocol == TrainerProtocol.Ftms
                    ? FtmsControlPoint.SetTargetPower(watts.Value)
                    : TacxFec.SetTargetPower(watts.Value);
                result.Add(new ScheduledWrite((long)Math.Round(offset * 1000), trainer, CommandCharacteristic, command));
            }

            return result;
        }

        /// <summary>Sends the current target again on the next tick (after the platform controlled the trainer).</summary>
        public void ResendOnNextTick() => _resendNeeded = true;

        /// <summary>Sends pending commands. Call regularly (e.g. every 250 ms).</summary>
        public void Tick()
        {
            long now = _clockMs();
            double dt = _lastTickMs == 0 ? 0 : Math.Min(2.0, (now - _lastTickMs) / 1000.0);
            _lastTickMs = now;
            UpdateLive(now);
            RecordPower(now);
            TickControllers(now);

            string? trainer = TrainerAddress;
            // Nothing to send while the trainer is not connected: OnReady sends everything again.
            if (trainer == null || !_trainerReady) return;

            if (_writeRetryAtMs != NeverMs && now >= _writeRetryAtMs)
            {
                _writeRetryAtMs = NeverMs;
                _resendNeeded = true;
            }

            if (TrainerProtocol == TrainerProtocol.Ftms && !_ftmsControlGranted)
            {
                if (!_ftmsControlRequested || now - _ftmsControlRequestedMs >= FtmsControlRetryMs)
                {
                    _ftmsControlRequested = Send(trainer, ControlPointChar, FtmsControlPoint.RequestControl(), "FTMS request control")
                        && Send(trainer, ControlPointChar, FtmsControlPoint.StartOrResume(), "FTMS start");
                    _ftmsControlRequestedMs = now;
                }

                return; // wait for the response
            }

            if (TrainerProtocol == TrainerProtocol.TacxFec && (_resendNeeded || _fecUserConfigRequested)
                && now - _fecUserConfigSentMs >= FecUserConfigMinIntervalMs)
            {
                SendFecUserConfig(trainer, now);
            }

            if (_ergMode) TickErg(trainer, now, dt);
            else TickSim(trainer, now);
            UpdateErgRange(now);

            _resendNeeded = false;
        }

        private void TickErg(string trainer, long now, double dt)
        {
            // From the trainer's own virtual shifting to ERG: back to the neutral gear first, so no gear lingers.
            ResetTrainerGear(trainer, now);

            // Low-cadence protection against the "ERG death spiral".
            double? cadence = Live.CadenceRpm;
            if (LowCadenceProtectionEnabled && !_ergFromGears && cadence.HasValue && cadence.Value > 0 && cadence.Value < LowCadenceRpm)
            {
                if (_lowCadenceSinceMs < 0) _lowCadenceSinceMs = now;
            }
            else
            {
                _lowCadenceSinceMs = -1;
            }

            // A trainer sometimes reports half or a third of the real cadence for a while (seen on KICKR and Neo
            // logs) while the power stays exactly on target. A rider really pedalling at 30–40 rpm in ERG makes the
            // power pulse with every stroke or fall below the target – only then is the cadence believed.
            bool powerShowsIt = PowerPulsing(now) || (_ergSent > 0 && Live.PowerW.HasValue && Live.PowerW.Value < _ergSent * LowCadencePowerFactor);
            bool protect = _lowCadenceSinceMs >= 0 && now - _lowCadenceSinceMs >= LowCadenceDelayMs && (LowCadenceProtectionActive || powerShowsIt);
            if (protect != LowCadenceProtectionActive)
            {
                LowCadenceProtectionActive = protect;
                Log?.Invoke(protect ? "Low cadence – ERG target reduced" : "Cadence ok – ERG target restored");
            }

            double goal = protect ? _ergTarget * LowCadenceFactor : _ergTarget;

            if (double.IsNaN(_ergCurrent))
            {
                _ergCurrent = goal;
            }
            else
            {
                double maxStep = ErgRampWattsPerSecond * dt;
                _ergCurrent += Math.Max(-maxStep, Math.Min(maxStep, goal - _ergCurrent));
            }

            int rounded = (int)Math.Round(_ergCurrent);
            bool changed = double.IsNaN(_ergSent) || rounded != (int)Math.Round(_ergSent);
            bool settled = rounded == (int)Math.Round(goal); // a ramp's last step goes out at once
            if (_resendNeeded
                || (changed && (settled || now - _ergSentMs >= ErgStepIntervalMs))
                || now - _ergSentMs >= ErgRefreshMs)
            {
                byte[] command = TrainerProtocol == TrainerProtocol.Ftms
                    ? FtmsControlPoint.SetTargetPower(rounded)
                    : TacxFec.SetTargetPower(rounded);
                if (Send(trainer, CommandCharacteristic, command, null))
                {
                    _ergSent = rounded;
                    _ergSentMs = now;
                }
            }
        }

        /// <summary>Power below this share of the ERG target counts as "really struggling" (with low cadence).</summary>
        private const double LowCadencePowerFactor = 0.85;

        /// <summary>Power swinging by more than this share within <see cref="PowerWindowMs"/> counts as pulsing.</summary>
        private const double PulsingSpread = 0.15;
        private const long PowerWindowMs = 4000;
        private readonly Queue<(long Ms, int W)> _powerWindow = new Queue<(long, int)>();

        private void RecordPower(long now)
        {
            int? w = Live.TrainerPowerW ?? Live.PowerW;
            if (w.HasValue) _powerWindow.Enqueue((now, w.Value));
            while (_powerWindow.Count > 0 && now - _powerWindow.Peek().Ms > PowerWindowMs) _powerWindow.Dequeue();
        }

        /// <summary>The road that the trainer simulates at the moment: speed (m/s) → power (W) that it takes; null if there is none.</summary>
        private Func<double, double>? SimulatedRoad()
        {
            if (_ergMode || double.IsNaN(_simSentGrade)) return null;
            double constant = (RiderWeightKg + BikeWeightKg) * 9.81 * ((_simSentGrade / 100) + _simCrr), air = 0.5 * _simCw;
            return speed => Math.Max(0, (constant + (air * speed * speed)) * speed);
        }

        private double RecentPower()
        {
            double sum = 0;
            foreach (var (_, w) in _powerWindow) sum += w;
            return _powerWindow.Count > 0 ? sum / _powerWindow.Count : Live.PowerW ?? 0;
        }

        /// <summary>The power swings a lot (real low cadence under high torque) rather than staying steady.</summary>
        private bool PowerPulsing(long now)
        {
            if (_powerWindow.Count < 6) return false;
            int min = int.MaxValue, max = 0;
            long sum = 0;
            foreach (var (_, w) in _powerWindow)
            {
                min = Math.Min(min, w);
                max = Math.Max(max, w);
                sum += w;
            }

            double mean = sum / (double)_powerWindow.Count;
            return mean > 0 && (max - min) / mean > PulsingSpread;
        }

        /// <summary>Over the target by this much (W, or fraction of the target if larger) counts as "too fast".</summary>
        private const int ErgOverWatts = 15;
        private const double ErgOverFraction = 0.12;
        private const long ErgOverDelayMs = 8000;
        private const long ErgTooFastHoldMs = 3000;

        private void UpdateErgRange(long now)
        {
            int target = double.IsNaN(_ergSent) ? 0 : (int)Math.Round(_ergSent);
            int? power = Live.TrainerPowerW ?? Live.PowerW;
            double? speed = Live.TrainerSpeedKmh;
            // Only at a normal cadence and a settled target (not while ramping or reduced for low cadence)
            bool pedaling = _ergMode && !_ergFromGears && target > 0 && power.HasValue && Live.CadenceRpm >= LowCadenceRpm
                && Math.Abs(_ergCurrent - _ergTarget) < 1;

            bool over = pedaling && power!.Value > target + Math.Max(ErgOverWatts, target * ErgOverFraction);
            if (over) { if (_ergOverSinceMs < 0) _ergOverSinceMs = now; }
            else _ergOverSinceMs = -1;

            bool reported = _ftmsTrainingStatus == FtmsStatusSpeedTooHigh && pedaling && power!.Value > target + 5;
            bool tooFast = reported || (_ergOverSinceMs >= 0 && now - _ergOverSinceMs >= ErgOverDelayMs);
            if (tooFast) _ergTooFastUntilMs = now + ErgTooFastHoldMs;

            bool show = _ergMode && (tooFast || now < _ergTooFastUntilMs);
            if (show && tooFast && speed > 0 && power > 0)
            {
                // Rollers and most wheel-speed trainers: power at minimum resistance grows roughly with speed.
                ErgMaxSpeedKmh = Math.Floor(speed!.Value * target / power!.Value);
            }

            if (!show) ErgMaxSpeedKmh = null;
            if (show != ErgSpeedTooHigh)
            {
                ErgSpeedTooHigh = show;
                Log?.Invoke(show ? $"ERG: too fast for {target} W – trainer at minimum resistance" : "ERG: back in control range");
            }
        }

        private void TickSim(string trainer, long now)
        {
            if (UsesTrainerShifting)
            {
                TickTrainerShifting(trainer, now);
                return;
            }

            // Virtual gears switched off: back to the neutral ratio, so the trainer's own gear doesn't linger.
            ResetTrainerGear(trainer, now);

            double grade = Math.Round(_simScale ? _simGrade * Math.Max(0, Math.Min(1, TrainerDifficulty)) : _simGrade, 1);
            bool changed = double.IsNaN(_simSentGrade) || Math.Abs(grade - _simSentGrade) >= 0.1;
            bool refresh = now - _simSentMs >= SimRefreshMs;
            if (!_resendNeeded && !refresh && (!changed || now - _simSentMs < SimMinIntervalMs)) return;

            byte[] command = TrainerProtocol == TrainerProtocol.Ftms
                ? FtmsControlPoint.SetIndoorBikeSimulation(grade, 0, _simCrr, _simCw)
                : TacxFec.SetTrackResistance(grade, _simCrr);
            if (Send(trainer, CommandCharacteristic, command, null))
            {
                _simSentGrade = grade;
                _simSentMs = now;
                _ergSent = double.NaN;

                if (TrainerProtocol == TrainerProtocol.TacxFec)
                {
                    // Page 51 carries no air drag: without page 50 the trainer keeps its default 0.51.
                    Send(trainer, TacxFec.TxCharacteristic, TacxFec.SetWindResistance(_simCw), null);

                    // The Neo 2 asks for the user configuration again after grade changes: send it right away.
                    SendFecUserConfig(trainer, now);
                }
            }
        }

        /// <summary>SIM with the trainer's built-in virtual shifting: the plain road and the gear, over the Zwift service.</summary>
        private void TickTrainerShifting(string trainer, long now)
        {
            _shiftWasUsed = true;
            double ratio = _neo?.Shift(now, _gearRatio!.Value) ?? _gearRatio!.Value;
            if (!_shiftHandshakeSent)
            {
                _shiftHandshakeSent = Send(trainer, ZwiftController.SyncRxChar, ZwiftTrainer.Handshake, "Zwift trainer handshake")
                    && Send(trainer, ZwiftController.SyncRxChar, ZwiftTrainer.Physical(ratio, BikeWeightKg, RiderWeightKg), null);
                if (!_shiftHandshakeSent) return;
                _resendNeeded = true;
            }

            double grade = Math.Round(_simScale ? _simGrade * Math.Max(0, Math.Min(1, TrainerDifficulty)) : _simGrade, 1);
            bool changed = double.IsNaN(_simSentGrade) || Math.Abs(grade - _simSentGrade) >= 0.1;
            if (_resendNeeded || (changed && now - _simSentMs >= SimMinIntervalMs) || now - _simSentMs >= SimRefreshMs)
            {
                if (Send(trainer, ZwiftController.SyncRxChar, ZwiftTrainer.Simulation(grade, _simCrr, _simCw), null))
                {
                    _simSentGrade = grade;
                    _simSentMs = now;
                    _ergSent = double.NaN;
                    _shiftGradeSent = true;
                }
            }

            double correction = _neo?.Correction ?? 1;
            if ((correction > 1) != _gearCorrected)
            {
                _gearCorrected = correction > 1;
                Log?.Invoke(_gearCorrected
                    ? FormattableString.Invariant($"Trainer misread the cadence: gear ×{correction:0.00} so the resistance stays")
                    : "Gear as chosen again");
            }

            // Gears only take effect once a grade has been sent; a shift goes out right away (no rate limit).
            if (_shiftGradeSent && (_resendNeeded || double.IsNaN(_gearSent) || Math.Abs(ratio - _gearSent) > 1e-4))
            {
                if (Send(trainer, ZwiftController.SyncRxChar, ZwiftTrainer.Gear(ratio), null)
                    && Send(trainer, ZwiftController.SyncRxChar, ZwiftTrainer.ConfirmGear, null))
                {
                    _gearSent = ratio;
                }
            }
        }

        /// <summary>
        /// After the trainer's own virtual shifting was used (once): its gear back to neutral, and into the log what it
        /// really did in each gear.
        /// </summary>
        private void ResetTrainerGear(string trainer, long now)
        {
            if (_neo?.Stop(now) is string check) Log?.Invoke("Gear check " + check);
            if (!_shiftWasUsed || !TrainerSupportsShifting || !_shiftHandshakeSent) return;
            if (Send(trainer, ZwiftController.SyncRxChar, ZwiftTrainer.Gear(ChainGear ?? ZwiftTrainer.NeutralRatio), "Zwift gear neutral"))
            {
                _shiftWasUsed = false;
                _gearSent = double.NaN;
            }
        }

        private void SendFecUserConfig(string trainer, long now)
        {
            if (Send(trainer, TacxFec.TxCharacteristic, TacxFec.SetUserConfiguration(RiderWeightKg, BikeWeightKg), null))
            {
                _fecUserConfigSentMs = now;
                _fecUserConfigRequested = false;
            }
        }

        private void TickControllers(long now)
        {
            foreach (var entry in _controllers)
            {
                var c = entry.Value;
                // Handshake until answered; a locked unit only answers with challenges, a ready one is left alone.
                if (c.State != ZwiftControllerState.Connecting) continue;
                if (now - c.HandshakeMs >= ZwiftController.HandshakeRetryMs)
                {
                    c.HandshakeMs = now;
                    Send(entry.Key, ZwiftController.SyncRxChar, ZwiftController.StartCommand(c.ClickV2), null);
                }
            }
        }

        private void OnControllerData(string address, ControllerLink c, Guid characteristic, byte[] data, long now)
        {
            if (characteristic == ZwiftController.SyncTxChar)
            {
                var answer = ZwiftController.HandshakeAnswer(data);
                if (answer.HasValue && answer.Value != c.State)
                {
                    c.State = answer.Value;
                    if (c.State == ZwiftControllerState.Ready)
                    {
                        Send(address, ZwiftController.SyncRxChar, ZwiftController.AfterHandshake, null);
                    }

                    LogControllerState(address, c);
                }

                return;
            }

            if (characteristic != ZwiftController.AsyncChar) return;
            if (c.LockStatus.Add(data) == true && c.State != ZwiftControllerState.Locked)
            {
                c.State = ZwiftControllerState.Locked;
                LogControllerState(address, c);
            }

            if (ZwiftController.Battery(data) is int battery) c.Battery = battery;
            var pressed = ZwiftController.PressedButtons(data);
            if (pressed == null) return;
            // Button data means it works, whatever the handshake said. After a reported lock only a real press does.
            if (c.State == ZwiftControllerState.Connecting || pressed.Count > 0) c.State = ZwiftControllerState.Ready;

            foreach (var button in pressed)
            {
                if (!c.Held.Contains(button)) ControllerButton?.Invoke(button);
            }

            c.Held = pressed;
        }

        private void LogControllerState(string address, ControllerLink c) =>
            Log?.Invoke(c.State == ZwiftControllerState.Locked
                ? $"{address}: Zwift controller locked (unlock it in the Zwift app, or use the right unit)"
                : $"{address}: Zwift controller ready");

        private Guid CommandCharacteristic => TrainerProtocol == TrainerProtocol.Ftms ? ControlPointChar : TacxFec.TxCharacteristic;

        private bool Send(string address, Guid characteristic, byte[] data, string? label)
        {
            bool ok = _writer.Write(address, characteristic, data);
            if (label != null) Log?.Invoke(ok ? $"→ {label}" : $"✗ {label}");
            return ok;
        }

        /// <summary>Known services of a connected device (empty if unknown).</summary>
        public IReadOnlyCollection<Guid> ServicesOf(string address) =>
            _services.TryGetValue(address, out var s) ? (IReadOnlyCollection<Guid>)s : Array.Empty<Guid>();

        /// <summary>Addresses of all devices that reported their services.</summary>
        public IReadOnlyCollection<string> KnownDevices => _services.Keys.ToList();
    }
}
