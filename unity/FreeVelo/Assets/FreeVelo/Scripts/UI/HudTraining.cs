using System;
using System.Collections.Generic;
using System.Linq;
using FreeVelo.App;
using FreeVelo.Core.History;
using FreeVelo.Core.Plans;
using FreeVelo.Core.Ui;
using UnityEngine;

namespace FreeVelo.UI
{
    /// <summary>Training: the training plan (choose, follow, adapt) and the history (fitness, volume, power curve, FTP, rides).</summary>
    public sealed partial class Hud
    {
        private int _trainingTab; // 0 = plan, 1 = history
        private string _planTemplate = "ftp-build";
        private int _planWeeks = 8;

        /// <summary>FTP test at the end of the plan: 20 min (recommended, most accurate), ramp, 2 × 8 min, RPO 1-12.</summary>
        private static readonly string[] PlanTests = { "ftp-20min", "ftp-ramp", "ftp-2x8", "ftp-rpo" };
        private int _planTest;
        private readonly HashSet<DayOfWeek> _planDays = new HashSet<DayOfWeek> { DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Saturday };

        /// <summary>The training days were set for a template yet (they follow its recommendation until the rider picks).</summary>
        private bool _planDaysSet;

        private void UseRecommendedDays(PlanTemplate t)
        {
            _planDays.Clear();
            foreach (var d in PlanTemplates.SuggestedDays(t.RecommendedDays)) _planDays.Add(d);
            _planDaysSet = true;
        }
        private bool _editingDays;
        private bool _confirmStopPlan;

        private static readonly Color CtlColor = Theme.Info;
        private static readonly Color AtlColor = new Color32(0xE8, 0x5D, 0x9A, 0xFF);

        private static readonly DayOfWeek[] MondayFirst =
        {
            DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday,
        };

        private static string DayShort(DayOfWeek d) => AppSettings.Language == "de"
            ? new[] { "So", "Mo", "Di", "Mi", "Do", "Fr", "Sa" }[(int)d]
            : new[] { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" }[(int)d];

        private static Color KindColor(SessionKind kind) => kind switch
        {
            SessionKind.Key => Theme.Accent,
            SessionKind.Endurance => Theme.Info,
            SessionKind.Test => Theme.Danger,
            _ => Theme.Success,
        };

        private static string KindName(SessionKind kind) => L.Get("kind_" + kind.ToString().ToLowerInvariant());

        private static string DayLabel(DateTime day) => $"{DayShort(day.DayOfWeek)} {day:dd.MM.}";

    }
}
