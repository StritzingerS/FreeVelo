using System.Linq;
using FreeVelo.App;
using FreeVelo.Core.Ui;
using FreeVelo.Devices.Zwift;
using UnityEngine;

namespace FreeVelo.UI
{
    /// <summary>Virtual gears on the ride screen, Zwift controller status (the settings are in HudSettings.cs).</summary>
    public sealed partial class Hud
    {
        private const float GearPillW = 232;

        /// <summary>Width of the bottom graph (elevation strip / workout): it leaves room for the gear pill next to it.</summary>
        private float BottomRowWidth => _ride.GearsActive ? _w - 48 - GearPillW - 12 : _w - 48;

        /// <summary>
        /// Ride screen: easier (−) / gear / harder (+) as a pill at the bottom right, in one row with the graph
        /// (same height, <paramref name="rowHeight"/>).
        /// </summary>
        private void DrawGearControl(float rowHeight)
        {
            var gears = _ride.Gears;
            var card = new Rect(_w - 24 - GearPillW, _h - 24 - rowHeight, GearPillW, rowHeight);
            Ui.Card(card, Theme.Alpha(Theme.Background, 0.85f));
            float by = card.center.y - 28;
            if (Ui.IconButton(new Rect(card.x + 12, by, 56, 56), Icon.Minus, ButtonKind.Secondary, gears.Gear > 0)) _ride.Shift(-1);
            GUI.Label(new Rect(card.x + 68, by - 2, GearPillW - 136, 18), L.Get("gear").ToUpperInvariant(), Theme.With(Theme.Overline, anchor: TextAnchor.MiddleCenter));
            GUI.Label(new Rect(card.x + 68, by + 16, GearPillW - 136, 40), $"{gears.Gear + 1}", Theme.With(Theme.H1, size: 30, anchor: TextAnchor.MiddleCenter));
            if (Ui.IconButton(new Rect(card.xMax - 68, by, 56, 56), Icon.Plus, ButtonKind.Secondary, gears.Gear < gears.Count - 1)) _ride.Shift(+1);
        }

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
