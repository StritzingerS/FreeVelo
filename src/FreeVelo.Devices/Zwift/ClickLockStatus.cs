using System.Collections.Generic;

namespace FreeVelo.Devices.Zwift
{
    /// <summary>
    /// Reads from the messages of a Click V2 unit whether Zwift has locked it. The handshake does not show it: a locked
    /// unit answers "RideOn" too and even sends buttons at first. About 50 s later it reports the lock and goes silent.
    ///
    /// The report is FF 05 00, then protobuf field 93 (EA 05) with its length; in there field 2 is 1 if locked. Units
    /// that work send the same message with a 0, so the first bytes alone say nothing. It is longer than one
    /// notification (20 bytes) and arrives in pieces.
    ///
    /// From recordings of a left unit: locked on 21 and 24 December 2026 (no press in an hour), working on
    /// 24 November (presses still 17 minutes after connecting).
    /// </summary>
    internal sealed class ClickLockStatus
    {
        private const int LockedField = 2;

        private static readonly byte[] Header = { 0xFF, 0x05, 0x00, 0xEA, 0x05 };

        private readonly List<byte> _body = new List<byte>();

        /// <summary>Length of the report being received; 0 = none.</summary>
        private int _length;

        /// <summary>Takes every notification of the unit. True or false when it completes a report, else null.</summary>
        public bool? Add(byte[] data)
        {
            int start = 0;
            if (IsStart(data))
            {
                _body.Clear();
                _length = data[Header.Length];
                start = Header.Length + 1;
            }
            else if (_length == 0)
            {
                return null;
            }

            for (int i = start; i < data.Length; i++) _body.Add(data[i]);
            if (_body.Count < _length) return null;

            _length = 0;
            return ZwiftController.Varints(_body.ToArray(), 0).TryGetValue(LockedField, out ulong locked) ? locked != 0 : (bool?)null;
        }

        private static bool IsStart(byte[] data)
        {
            if (data.Length <= Header.Length) return false;
            for (int i = 0; i < Header.Length; i++)
            {
                if (data[i] != Header[i]) return false;
            }

            return true;
        }
    }
}
