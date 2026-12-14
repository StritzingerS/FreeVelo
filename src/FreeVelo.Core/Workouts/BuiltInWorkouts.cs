using System.Collections.Generic;
using System.Linq;

namespace FreeVelo.Core.Workouts
{
    /// <summary>Workouts shipped with FreeVelo, based on common training recommendations.</summary>
    public static class BuiltInWorkouts
    {
        public static IReadOnlyList<Workout> All { get; } = new[]
        {
            Recovery(),
            Endurance(45),
            Endurance(60),
            Endurance(90),
            Tempo2x15(),
            Tempo2x20(),
            SweetSpot3x8(),
            SweetSpot3x15(),
            Threshold3x8(),
            Threshold2x20(),
            OverUnders(),
            Vo2Max4x4(),
            Vo2Max5x5(),
            ThirtyFifteens(),
            ThirtyFifteensShort(),
            FortyTwenties(),
            Sprints(),
            SweetSpot2x20(),
            SweetSpotCrissCross(),
            MicroBursts(),
            Anaerobic6x2(),
            Openers(),
        };

        public static Workout? Find(string id) => All.FirstOrDefault(w => w.Id == id);

        // ------------------------------------------------------------------ helpers

        internal static SteadyBlock Steady(int seconds, double pct, string? cueEn = null, string? cueDe = null, CadenceRange? cadence = null)
        {
            var block = new SteadyBlock(seconds, PowerTarget.Percent(pct)) { Cadence = cadence };
            if (cueEn != null) block.Cues.Add(new TextCue(0, new LocalizedText(cueEn, cueDe)));
            return block;
        }

        internal static RampBlock Ramp(int seconds, double fromPct, double toPct) =>
            new RampBlock(seconds, PowerTarget.Percent(fromPct), PowerTarget.Percent(toPct));

        /// <summary>Intervals of the built-in workouts: the last repetition ends without its recovery (the cool-down or the next set follows).</summary>
        internal static RepeatBlock Repeat(int count, params WorkoutBlock[] blocks) => new RepeatBlock(count, blocks) { SkipLastBlock = true };

        /// <summary>Warm-up including the opener (1 min at 90 %, 2 min easy); built-in workouts use at most 12 minutes.</summary>
        internal static WorkoutBlock[] WarmUp(int minutes = 10) => new WorkoutBlock[]
        {
            Ramp((minutes - 3) * 60, 45, 70),
            Steady(60, 90, "Short activation", "Kurze Aktivierung"),
            Steady(120, 55),
        };

        internal static WorkoutBlock CoolDown(int minutes = 10) => Ramp(minutes * 60, 60, 40);

        private static Workout Create(string id, string en, string de, WorkoutCategory category, string descEn, string descDe, params WorkoutBlock[] blocks)
        {
            var w = new Workout(id, new LocalizedText(en, de))
            {
                Category = category,
                Description = new LocalizedText(descEn, descDe),
                Author = "FreeVelo",
            };
            w.Blocks.AddRange(blocks);
            return w;
        }

        private static WorkoutBlock[] Concat(params IEnumerable<WorkoutBlock>[] parts) => parts.SelectMany(p => p).ToArray();

        // ------------------------------------------------------------------ workouts

        /// <summary>
        /// 30 minutes since Dec 2026 (was 40). The id stays "recovery-40": saved plans, ride history and edited copies
        /// refer to it.
        /// </summary>
        public static Workout Recovery() => Create(
            "recovery-40", "Recovery 30", "Regeneration 30", WorkoutCategory.Recovery,
            "30 minutes very easy spinning to recover – longer adds little.", "30 Minuten sehr locker kurbeln zur Erholung – länger bringt kaum mehr.",
            Ramp(300, 40, 50),
            Steady(20 * 60, 50, "Easy spin, high cadence", "Locker, hohe Trittfrequenz", new CadenceRange(85, 100)),
            Ramp(300, 50, 40));

        public static Workout Endurance(int minutes) => Create(
            $"endurance-{minutes}", $"Endurance {minutes}", $"Grundlage {minutes}", WorkoutCategory.Endurance,
            $"{minutes} minutes in zone 2 to build aerobic base – alternating 15-min blocks of power steps (63–68 % FTP) and cadence drills keep it varied.",
            $"{minutes} Minuten in Zone 2 für die Grundlagenausdauer – abwechselnde 15-min-Blöcke mit Leistungsstufen (63–68 % FTP) und Trittfrequenz-Übungen sorgen für Abwechslung.",
            Concat(
                new WorkoutBlock[] { Ramp(600, 45, 65) },
                EnduranceMainSet((minutes - 15) / 15),
                new WorkoutBlock[] { Ramp(300, 60, 45) }));

        /// <summary>
        /// Zone 2 main set made of 15-minute blocks, alternating a power staircase and a cadence block
        /// (starting and ending with the staircase). Averages ≈ 66 % FTP. The peak stays at 68 % so recovery weeks
        /// (−10 %) remain below ~62 % FTP.
        /// </summary>
        private static IEnumerable<WorkoutBlock> EnduranceMainSet(int blocks)
        {
            for (int i = 0; i < blocks; i++)
            {
                if (i % 2 == 0)
                {
                    yield return Steady(3 * 60, 63, "Settle in – easy zone 2", "Einrollen – lockere Zone 2");
                    yield return Steady(4 * 60, 66, "Step up", "Eine Stufe höher");
                    yield return Steady(5 * 60, 68, "Top step – you can still talk easily", "Oberste Stufe – du kannst noch leicht sprechen");
                    yield return Steady(3 * 60, 65, "Ease off a little", "Etwas rausnehmen");
                }
                else
                {
                    yield return Steady(4 * 60, 66, "Spin it up: high cadence", "Hohe Trittfrequenz, rund treten", new CadenceRange(95, 105));
                    yield return Steady(3 * 60, 68, "Back to your normal cadence", "Zurück zur normalen Trittfrequenz");
                    yield return Steady(4 * 60, 65, "Low cadence, seated and smooth", "Niedrige Trittfrequenz, im Sitzen und kraftvoll", new CadenceRange(70, 80));
                    yield return Steady(4 * 60, 68, "Free cadence, relax the upper body", "Freie Trittfrequenz, Oberkörper locker");
                }
            }
        }

        public static Workout Tempo2x20() => Create(
            "tempo-2x20", "Tempo 2×20", "Tempo 2×20", WorkoutCategory.Tempo,
            "2 × 20 min at 85 % FTP (upper tempo).", "2 × 20 min bei 85 % FTP (oberes Tempo).",
            Concat(WarmUp(), new WorkoutBlock[]
            {
                Repeat(2, Steady(20 * 60, 85, "Tempo – steady and controlled", "Tempo – gleichmäßig und kontrolliert"), Steady(5 * 60, 55)),
                CoolDown(),
            }));

        // ---- short sessions (30–45 min) for days with little time: fewer, shorter intervals at the same intensities

        public static Workout Tempo2x15() => Create(
            "tempo-2x15", "Tempo 2×15", "Tempo 2×15", WorkoutCategory.Tempo,
            "45 min: 2 × 15 min at 85 % FTP – aerobic strength with little fatigue, fine the day before a hard session.",
            "45 min: 2 × 15 min bei 85 % FTP – aerobe Kraftausdauer mit wenig Ermüdung, passt auch am Tag vor einer harten Einheit.",
            Concat(WarmUp(7), new WorkoutBlock[]
            {
                Repeat(2, Steady(15 * 60, 85, "Tempo – steady, breathe deep but controlled", "Tempo – gleichmäßig, tief aber kontrolliert atmen"), Steady(3 * 60, 55)),
                CoolDown(5),
            }));

        public static Workout SweetSpot3x8() => Create(
            "sweetspot-3x8", "Sweet Spot 3×8", "Sweet Spot 3×8", WorkoutCategory.SweetSpot,
            "43 min: 3 × 8 min at 92 % FTP with 3 min recovery – 24 minutes of sweet spot when time is short.",
            "43 min: 3 × 8 min bei 92 % FTP mit 3 min Erholung – 24 Minuten Sweet Spot, wenn die Zeit knapp ist.",
            Concat(WarmUp(8), new WorkoutBlock[]
            {
                Repeat(3, Steady(8 * 60, 92, "Upper sweet spot – hard but sustainable", "Oberer Sweet Spot – fordernd, aber haltbar"), Steady(3 * 60, 55, "Recover", "Erholen")),
                CoolDown(5),
            }));

        public static Workout Threshold3x8() => Create(
            "threshold-3x8", "Threshold 3×8", "Schwelle 3×8", WorkoutCategory.Threshold,
            "45 min: 3 × 8 min at 100 % FTP with 3 min recovery – raises the threshold with short, focused blocks.",
            "45 min: 3 × 8 min bei 100 % FTP mit 3 min Erholung – hebt die Schwelle mit kurzen, fokussierten Blöcken.",
            Concat(WarmUp(10), new WorkoutBlock[]
            {
                Repeat(3, Steady(8 * 60, 100, "Threshold – even pacing, no surges", "Schwelle – gleichmäßig, keine Spitzen"), Steady(3 * 60, 50, "Recover", "Erholen")),
                CoolDown(5),
            }));

        /// <summary>Short intervals after Rønnestad et al. (2015, 2020): 30 s on / 15 s off keeps the time near VO2max high.</summary>
        public static Workout ThirtyFifteens() => Create(
            "30-15s", "30/15s", "30/15s", WorkoutCategory.Vo2Max,
            "43 min: 3 sets of 10 × (30 s at 120 % / 15 s at 50 % FTP), 3 min between sets – short intervals after Rønnestad, lots of time near VO2max.",
            "43 min: 3 Sätze à 10 × (30 s bei 120 % / 15 s bei 50 % FTP), 3 min zwischen den Sätzen – kurze Intervalle nach Rønnestad, viel Zeit nahe VO2max.",
            Concat(WarmUp(10), new WorkoutBlock[]
            {
                Repeat(
                    3,
                    Repeat(10, Steady(30, 120, "30 on", "30 an", new CadenceRange(95, 110)), Steady(15, 50, "15 off", "15 aus")),
                    Steady(3 * 60, 50, "Recover", "Erholen")),
                CoolDown(5),
            }));

        /// <summary>
        /// The 30-minute VO2max session: short reps are easier to pace for recreational riders than 3–5 min at
        /// 110–120 %, and the 15 s breaks keep oxygen uptake high, so two sets already give ≈ 10 min near VO2max.
        /// </summary>
        public static Workout ThirtyFifteensShort() => Create(
            "30-15s-short", "30/15s Short", "30/15s kurz", WorkoutCategory.Vo2Max,
            "30 min: 2 sets of 11 × (30 s at 120 % / 15 s at 50 % FTP), 3 min between sets – the most VO2max stimulus in half an hour.",
            "30 min: 2 Sätze à 11 × (30 s bei 120 % / 15 s bei 50 % FTP), 3 min zwischen den Sätzen – der meiste VO2max-Reiz in einer halben Stunde.",
            Concat(WarmUp(7), new WorkoutBlock[]
            {
                Repeat(
                    2,
                    Repeat(11, Steady(30, 120, "30 on", "30 an", new CadenceRange(95, 110)), Steady(15, 50, "15 off", "15 aus")),
                    Steady(3 * 60, 50, "Recover", "Erholen")),
                CoolDown(4),
            }));

        public static Workout SweetSpot3x15() => Create(
            "sweetspot-3x15", "Sweet Spot 3×15", "Sweet Spot 3×15", WorkoutCategory.SweetSpot,
            "3 × 15 min at 90 % FTP – high training effect, manageable fatigue.",
            "3 × 15 min bei 90 % FTP – hoher Trainingseffekt bei moderater Ermüdung.",
            Concat(WarmUp(), new WorkoutBlock[]
            {
                Repeat(3, Steady(15 * 60, 90, "Sweet spot", "Sweet Spot"), Steady(5 * 60, 55)),
                CoolDown(),
            }));

        public static Workout Threshold2x20() => Create(
            "threshold-2x20", "Threshold 2×20", "Schwelle 2×20", WorkoutCategory.Threshold,
            "The classic: 2 × 20 min at 95–100 % FTP, 10 min recovery.", "Der Klassiker: 2 × 20 min bei 95–100 % FTP, 10 min Erholung.",
            Concat(WarmUp(12), new WorkoutBlock[]
            {
                Repeat(2, Steady(20 * 60, 97, "Threshold – find your rhythm", "Schwelle – finde deinen Rhythmus"), Steady(10 * 60, 50)),
                CoolDown(),
            }));

        public static Workout OverUnders() => Create(
            "over-unders-3x10", "Over-Unders 3×10", "Over-Unders 3×10", WorkoutCategory.Threshold,
            "3 × 10 min alternating 2 min at 95 % and 1 min at 105 % FTP.",
            "3 × 10 min im Wechsel 2 min bei 95 % und 1 min bei 105 % FTP.",
            Concat(WarmUp(12), new WorkoutBlock[]
            {
                Repeat(
                    3,
                    Steady(120, 95, "Under", "Unter"),
                    Steady(60, 105, "Over!", "Über!"),
                    Steady(120, 95),
                    Steady(60, 105),
                    Steady(120, 95),
                    Steady(60, 105),
                    Steady(60, 95),
                    Steady(5 * 60, 50)),
                CoolDown(),
            }));

        public static Workout Vo2Max4x4() => Create(
            "vo2max-4x4", "4×4 VO2max", "4×4 VO2max", WorkoutCategory.Vo2Max,
            "4 × 4 min at 113 % FTP with 3 min recovery – the well-known 4×4 protocol.",
            "4 × 4 min bei 113 % FTP mit 3 min Erholung – das bekannte 4×4-Protokoll.",
            Concat(WarmUp(12), new WorkoutBlock[]
            {
                Repeat(4, Steady(240, 113, "Go hard!", "Jetzt hart!", new CadenceRange(90, 105)), Steady(180, 50, "Recover", "Erholen")),
                CoolDown(),
            }));

        public static Workout Vo2Max5x5() => Create(
            "vo2max-5x5", "VO2max 5×5", "VO2max 5×5", WorkoutCategory.Vo2Max,
            "5 × 5 min at 110 % FTP with 5 min recovery.", "5 × 5 min bei 110 % FTP mit 5 min Erholung.",
            Concat(WarmUp(12), new WorkoutBlock[]
            {
                Repeat(5, Steady(300, 110, "VO2max", "VO2max", new CadenceRange(90, 105)), Steady(300, 50)),
                CoolDown(),
            }));

        public static Workout SweetSpot2x20() => Create(
            "sweetspot-2x20", "Sweet Spot 2×20", "Sweet Spot 2×20", WorkoutCategory.SweetSpot,
            "2 × 20 min at 90 % FTP – the next step after 3 × 15.", "2 × 20 min bei 90 % FTP – der nächste Schritt nach 3 × 15.",
            Concat(WarmUp(12), new WorkoutBlock[]
            {
                Repeat(2, Steady(20 * 60, 90, "Sweet spot", "Sweet Spot"), Steady(10 * 60, 55)),
                CoolDown(),
            }));

        public static Workout SweetSpotCrissCross() => Create(
            "sweetspot-crisscross", "Sweet Spot Crisscross", "Sweet Spot Crisscross", WorkoutCategory.SweetSpot,
            "2 × 20 min at 88 % FTP with a 30 s surge to 120 % every 2 min – builds threshold, never boring.",
            "2 × 20 min bei 88 % FTP mit 30 s Antritt auf 120 % alle 2 min – baut die Schwelle auf, nie langweilig.",
            Concat(WarmUp(12), new WorkoutBlock[]
            {
                Repeat(2,
                    Repeat(8, Steady(120, 88, "Hold sweet spot", "Sweet Spot halten"), Steady(30, 120, "Surge!", "Antritt!")),
                    Steady(10 * 60, 55)),
                CoolDown(),
            }));

        public static Workout MicroBursts() => Create(
            "micro-bursts", "Micro-Bursts", "Micro-Bursts", WorkoutCategory.Anaerobic,
            "2 × 10 min of 15 s at 150 % / 15 s at 50 % FTP – explosive power, ideal on the trainer.",
            "2 × 10 min mit 15 s bei 150 % / 15 s bei 50 % FTP – Explosivkraft, ideal auf dem Rollentrainer.",
            Concat(WarmUp(12), new WorkoutBlock[]
            {
                Repeat(2,
                    Repeat(20, Steady(15, 150, "Burst", "Burst", new CadenceRange(100, 120)), Steady(15, 50)),
                    Steady(10 * 60, 55)),
                CoolDown(),
            }));

        public static Workout Anaerobic6x2() => Create(
            "anaerobic-6x2", "Anaerobic 6×2", "Anaerob 6×2", WorkoutCategory.Anaerobic,
            "6 × 2 min at 135 % FTP with 4 min recovery – anaerobic capacity.",
            "6 × 2 min bei 135 % FTP mit 4 min Erholung – anaerobe Kapazität.",
            Concat(WarmUp(12), new WorkoutBlock[]
            {
                Repeat(6, Steady(120, 135, "All in", "Alles geben"), Steady(240, 50, "Recover", "Erholen")),
                CoolDown(),
            }));

        /// <summary>Taper / last days before a test or event: short, a few hard minutes to keep the legs sharp.</summary>
        public static Workout Openers() => Create(
            "openers-45", "Openers 45", "Aktivierung 45", WorkoutCategory.Endurance,
            "45 min easy with 3 × 1 min at 115 % and 2 short sprints – fresh legs that stay sharp (taper).",
            "45 min locker mit 3 × 1 min bei 115 % und 2 kurzen Sprints – frische Beine, die spritzig bleiben (Tapering).",
            Concat(WarmUp(10), new WorkoutBlock[]
            {
                Repeat(3, Steady(60, 115, "Open up", "Öffnen"), Steady(180, 60)),
                Steady(300, 65),
                Repeat(2, Steady(20, 150, "Sprint", "Sprint"), Steady(160, 55)),
                Steady(240, 65),
                CoolDown(5),
            }));

        public static Workout FortyTwenties() => Create(
            "40-20s", "40/20s", "40/20s", WorkoutCategory.Vo2Max,
            "3 sets of 10 × (40 s at 120 % / 20 s at 50 % FTP), 5 min between sets.",
            "3 Sätze à 10 × (40 s bei 120 % / 20 s bei 50 % FTP), 5 min zwischen den Sätzen.",
            Concat(WarmUp(12), new WorkoutBlock[]
            {
                Repeat(
                    3,
                    Repeat(10, Steady(40, 120, "40 on", "40 an"), Steady(20, 50, "20 off", "20 aus")),
                    Steady(5 * 60, 50)),
                CoolDown(),
            }));

        public static Workout Sprints() => Create(
            "sprints-8x15", "Sprints 8×15 s", "Sprints 8×15 s", WorkoutCategory.Sprint,
            "8 all-out sprints of 15 s with long recovery (free ride: sprint as hard as you can).",
            "8 maximale Sprints à 15 s mit langer Erholung (freie Fahrt: so hart du kannst).",
            Concat(WarmUp(12), new WorkoutBlock[]
            {
                Repeat(8, SprintBlock(), Steady(285, 50)),
                CoolDown(),
            }));

        private static FreeRideBlock SprintBlock()
        {
            var block = new FreeRideBlock(15, isMaxEffort: true);
            block.Cues.Add(new TextCue(0, new LocalizedText("SPRINT – all out!", "SPRINT – alles geben!")));
            return block;
        }
    }
}
