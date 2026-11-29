using System;
using System.Collections.Generic;
using System.Linq;
using FreeVelo.App;
using FreeVelo.Core.Training;
using FreeVelo.Core.Ui;
using FreeVelo.Core.Workouts;
using UnityEngine;

namespace FreeVelo.UI
{
    /// <summary>
    /// Quick start on the home page: first the training plan's next session or, without a plan, a workout that suits
    /// the rider's form; then the workout ridden last (filled up with a classic while there is none).
    /// </summary>
    public sealed partial class Hud
    {
        private sealed class QuickCard
        {
            public Workout Workout;
            public string Overline;
            public bool Highlight;
            public double Intensity = 1.0;
            public string Note = "";
        }

        /// <summary>Filled up with these while fewer workouts have been ridden.</summary>
        private static readonly string[] ClassicWorkouts = { "sweetspot-3x15", "endurance-60", "vo2max-4x4", "tempo-2x20" };

        private List<QuickCard> _quickCards;
        private float _quickCardsAt = -10;

        private const int QuickCardCount = 2;

        /// <summary>The <see cref="QuickCardCount"/> cards (worked out at most once a second: the form looks at the whole history).</summary>
        private List<QuickCard> QuickStartCards()
        {
            if (_quickCards != null && Time.unscaledTime - _quickCardsAt < 1f) return _quickCards;
            _quickCardsAt = Time.unscaledTime;
            var cards = new List<QuickCard>();
            var today = DateTime.Now.Date;
            var templates = WorkoutStore.Library.Templates;

            var planNext = PlanStore.Active ? PlanStore.Plan.Next(today) : null;
            var planWorkout = PlanStore.WorkoutOf(planNext);
            if (planWorkout != null)
            {
                cards.Add(new QuickCard
                {
                    Workout = planWorkout,
                    Overline = L.Get("plan") + " · " + (planNext.Date == today ? L.Get("today") : DayLabel(planNext.Date)),
                    Highlight = true,
                    Intensity = planNext.Intensity,
                    Note = planNext.adjustPercent != 0 ? $" · {planNext.adjustPercent:+0;-0} %" : "",
                });
            }
            else if (templates.Count > 0)
            {
                var suggestion = QuickStart.Suggest(HistoryStore.Rides, today, templates);
                cards.Add(new QuickCard
                {
                    Workout = suggestion.Workout,
                    Overline = L.Get("suggestion") + " · " + L.Get("reason_" + suggestion.Reason.ToString().ToLowerInvariant()),
                    Highlight = true,
                });
            }

            Workout Resolve(string id) => templates.FirstOrDefault(w => w.Id == id) ?? WorkoutStore.Library.Find(id);
            var shown = cards.Select(k => k.Workout.Id).ToList();
            foreach (var (workout, lastUtc) in QuickStart.Recent(HistoryStore.Rides, Resolve, QuickCardCount - cards.Count, shown))
            {
                cards.Add(new QuickCard { Workout = workout, Overline = L.Get("last_ridden") + " · " + DaysAgo(lastUtc.ToLocalTime().Date, today) });
                shown.Add(workout.Id);
            }

            foreach (string id in ClassicWorkouts)
            {
                if (cards.Count >= QuickCardCount) break;
                var w = Resolve(id);
                if (w == null || shown.Contains(id)) continue;
                cards.Add(new QuickCard { Workout = w, Overline = L.Get("classic") });
                shown.Add(id);
            }

            _quickCards = cards;
            return cards;
        }

        private static string DaysAgo(DateTime day, DateTime today)
        {
            int days = (int)(today - day).TotalDays;
            return days <= 0 ? L.Get("today") : days == 1 ? L.Get("yesterday") : string.Format(L.Get("days_ago"), days);
        }

    }
}
