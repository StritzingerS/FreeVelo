using System.Linq;
using FreeVelo.App;
using FreeVelo.Core.Ui;
using FreeVelo.Devices.Zwift;
using UnityEngine;

namespace FreeVelo.UI
{
    /// <summary>Zwift controller buttons (the gear pill of the ride screen is in HudRide.cs, the settings in HudSettings.cs).</summary>
    public sealed partial class Hud
    {
        private static string ButtonLabel(ZwiftButton b) => b switch
        {
            ZwiftButton.ShiftUpRight => "+",
            ZwiftButton.ShiftUpLeft => "−",
            ZwiftButton.Up => "↑",
            ZwiftButton.Down => "↓",
            ZwiftButton.Left => "←",
            ZwiftButton.Right => "→",
            _ => b.ToString(),
        };
    }
}
