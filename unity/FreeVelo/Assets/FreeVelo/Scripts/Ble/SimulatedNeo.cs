using System;
using System.Collections.Generic;
using FreeVelo.Devices.Ble;
using FreeVelo.Devices.Tacx;
using FreeVelo.Devices.Zwift;

namespace FreeVelo.Ble
{
    /// <summary>
    /// A Tacx Neo 2 for trying virtual gears in the Unity editor. Like the real one it takes every gear, goes no further
    /// than 2.25 × the gear of the bike without a word, and only its wheel and crank counters show what it really does.
    /// </summary>
    public sealed class SimulatedNeo
    {
        public const string Address = "SIM:NEO";

        public static readonly string Services = string.Join(",", TacxFec.Service, GattUuids.FromShort(GattUuids.CyclingPowerService), ZwiftController.RideService);

        private static readonly Guid CyclingPower = GattUuids.FromShort(GattUuids.CyclingPowerMeasurement);

        private double _sent, _seconds, _power;
        private double _wheelTurns, _crankTurns, _wheelAt, _crankAt;
        private bool _shifting;
        private int _ergW = -1;
        private int _tick, _powerUpdates;
        private long _powerSum;

        /// <summary>The gear the bike is in, chainring ÷ cog.</summary>
        public static double BikeGear { get; set; } = 28.0 / 15;

        /// <summary>The gear the rider feels, chainring ÷ cog.</summary>
        public static double Gear { get; private set; } = BikeGear;

        public void Write(Guid characteristic, byte[] data)
        {
            if (characteristic == TacxFec.TxCharacteristic)
            {
                byte[] page = TacxFec.UnwrapPage(data);
                if (page[0] == 0x31) (_shifting, _ergW) = (false, (page[6] | (page[7] << 8)) / 4);
                else if (page[0] == 0x33) (_shifting, _ergW) = (false, -1);
            }
            else if (characteristic == ZwiftController.SyncRxChar && data.Length > 4 && data[0] == 0x04)
            {
                if (data[1] == 0x22) (_shifting, _ergW) = (true, -1); // the road
                else if (data[1] == 0x2a) _sent = Varint(data, 4) / 10000.0; // the gear (the message's first field)
            }
        }

        /// <summary>A quarter of a second later: moves on and reports, as the real one does.</summary>
        public void Update(double dt, int cadenceRpm, double riderPowerW, Action<Guid, byte[]> notify)
        {
            _seconds += dt;
            double gear = _shifting && _sent > 0 ? Math.Min(_sent, 2.25 * BikeGear) : BikeGear;
            Gear += (gear - Gear) * (1 - Math.Exp(-dt / 1.0));
            _power += ((cadenceRpm == 0 ? 0 : _ergW >= 0 ? _ergW : riderPowerW) - _power) * 0.35;
            Turn(ref _crankTurns, ref _crankAt, cadenceRpm / 60.0 * dt, dt);
            Turn(ref _wheelTurns, ref _wheelAt, cadenceRpm / 60.0 * dt * Gear, dt);

            int power = (int)Math.Round(_power), speed = (int)Math.Round(cadenceRpm / 60.0 * Gear * 2128);
            if (_tick++ % 5 < 3)
            {
                // Two and a half times a second, with the count and the sum of all values so far.
                _powerUpdates++;
                _powerSum += power;
                notify(TacxFec.RxCharacteristic, TacxFec.WrapPage(new byte[]
                {
                    0x19, (byte)_powerUpdates, (byte)cadenceRpm, (byte)_powerSum, (byte)(_powerSum >> 8), (byte)power, (byte)((power >> 8) & 0x0F), 0x30,
                }));
            }
            else notify(TacxFec.RxCharacteristic, TacxFec.WrapPage(new byte[] { 0x10, 25, 0, 0, (byte)speed, (byte)(speed >> 8), 0xFF, 0x24 }));

            var message = new List<byte> { 0x30, 0 };
            message.AddRange(BitConverter.GetBytes((short)power));
            message.AddRange(BitConverter.GetBytes((uint)_wheelTurns));
            message.AddRange(BitConverter.GetBytes((ushort)((long)(_wheelAt * 2048) & 0xFFFF)));
            message.AddRange(BitConverter.GetBytes((ushort)((long)_crankTurns & 0xFFFF)));
            message.AddRange(BitConverter.GetBytes((ushort)((long)(_crankAt * 1024) & 0xFFFF)));
            notify(CyclingPower, message.ToArray());
        }

        /// <summary>Counts on; <paramref name="at"/> = when the last whole turn was complete.</summary>
        private void Turn(ref double turns, ref double at, double add, double dt)
        {
            double before = Math.Floor(turns);
            turns += add;
            if (Math.Floor(turns) > before) at = _seconds - (dt * (turns - Math.Floor(turns)) / add);
        }

        private static double Varint(byte[] data, int from)
        {
            long value = 0;
            for (int i = from, shift = 0; i < data.Length; i++, shift += 7)
            {
                value |= (long)(data[i] & 0x7f) << shift;
                if (data[i] < 0x80) break;
            }

            return value;
        }
    }
}
