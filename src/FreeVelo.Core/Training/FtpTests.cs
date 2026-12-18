using System;
using System.Collections.Generic;
using System.Linq;
using FreeVelo.Core.Workouts;

namespace FreeVelo.Core.Training
{
    public enum FtpTestKind
    {
        /// <summary>+20 W per minute from 100 W until failure; FTP = 75 % of best 1-min power.</summary>
        Ramp,

        /// <summary>20 min all-out; FTP = 95 % of the 20-min average.</summary>
        TwentyMinute,

        /// <summary>2 × 8 min all-out; FTP = 90 % of the average of both efforts.</summary>
        TwoByEight,

        /// <summary>
        /// Record Power Output 1–12 (Gotti et al., Int J Sports Med 2026): 1 min all-out, 20 min easy, 12 min all-out;
        /// FTP = P12 − 5 % × P1.
        /// </summary>
        RecordPowerOutput,
    }

    /// <summary>Something in a test ride that makes its FTP less trustworthy (shown with the result).</summary>
    public enum FtpTestWarning
    {
        /// <summary>RPO 1–12: the 1-minute effort was hardly harder than the 12 minutes, so probably not all-out.</summary>
        ShortEffortNotMaximal,

        /// <summary>RPO 1–12: the first 2 of the 12 minutes were much harder than the rest (started too fast).</summary>
        StartedTooFast,
    }

    /// <summary>FTP test workouts and their evaluation.</summary>
    public static class FtpTests
    {
        /// <summary>Workout id of each test (plans and the ride refer to the tests by it).</summary>
        public static string IdOf(FtpTestKind kind) => kind switch
        {
            FtpTestKind.Ramp => "ftp-ramp",
            FtpTestKind.TwentyMinute => "ftp-20min",
            FtpTestKind.TwoByEight => "ftp-2x8",
            FtpTestKind.RecordPowerOutput => "ftp-rpo",
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        /// <summary>The test with this workout id, or null if it is no FTP test.</summary>
        public static FtpTestKind? KindOf(string? workoutId)
        {
            foreach (FtpTestKind kind in Enum.GetValues(typeof(FtpTestKind)))
            {
                if (IdOf(kind) == workoutId) return kind;
            }

            return null;
        }

        /// <summary>
        /// The test workout. <paramref name="ftpW"/> (the rider's current FTP, 0 = unknown) adapts the RPO 1–12 test:
        /// recovery at most half the FTP, and the pacing cues name watts.
        /// </summary>
        public static Workout Create(FtpTestKind kind, int ftpW = 0) => kind switch
        {
            FtpTestKind.Ramp => RampTest(),
            FtpTestKind.TwentyMinute => TwentyMinuteTest(),
            FtpTestKind.TwoByEight => TwoByEightTest(),
            FtpTestKind.RecordPowerOutput => RecordPowerOutputTest(ftpW),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        /// <summary>
        /// RPO 1–12 recovery between the efforts: 100 W as in the protocol, but at most 50 % of the FTP (rounded to 5 W),
        /// so it stays recovery (zone 1, below 55 %) for riders with a low FTP. 100 W when the FTP is unknown.
        /// </summary>
        public static int RpoRecoveryW(int ftpW) => ftpW > 0 ? (int)Math.Min(100, Math.Round(ftpW * 0.5 / 5) * 5) : 100;

        /// <summary>
        /// Estimates FTP from 1-second power samples recorded during the test workout.
        /// Returns null if the test was not completed far enough.
        /// </summary>
        public static int? EstimateFtp(FtpTestKind kind, IReadOnlyList<double> watts, Workout testWorkout)
        {
            switch (kind)
            {
                case FtpTestKind.Ramp:
                {
                    double? best = PowerMetrics.MeanMax(watts, 60);
                    return best.HasValue ? (int?)Math.Round(best.Value * 0.75) : null;
                }

                case FtpTestKind.TwentyMinute:
                case FtpTestKind.TwoByEight:
                {
                    var efforts = testWorkout.Flatten()
                        .Where(s => s.Block is FreeRideBlock f && f.IsMaxEffort)
                        .ToList();
                    // 20-minute test: only the 20 minutes count (the 5-min blow-out before is all-out too).
                    if (kind == FtpTestKind.TwentyMinute && efforts.Count > 0) efforts = new List<WorkoutSegment> { efforts.Last() };
                    if (efforts.Count == 0 || watts.Count < efforts.Last().EndS) return null;

                    double avg = efforts.Average(s => Enumerable.Range(s.StartS, s.DurationS).Average(i => watts[i]));
                    double factor = kind == FtpTestKind.TwentyMinute ? 0.95 : 0.90;
                    return (int)Math.Round(avg * factor);
                }

                case FtpTestKind.RecordPowerOutput:
                {
                    var p = RpoPowers(watts, testWorkout);
                    return p.HasValue ? (int?)RpoFtp(p.Value.P1, p.Value.P12) : null;
                }

                default:
                    return null;
            }
        }

        /// <summary>RPO 1–12 formula: FTP = P12 − 5 % × P1 (rounded).</summary>
        public static int RpoFtp(double p1W, double p12W) => (int)Math.Round(p12W - (0.05 * p1W));

        /// <summary>RPO 1–12: average power of the 1-minute and the 12-minute effort; null if the 12 minutes are not complete.</summary>
        public static (double P1, double P12)? RpoPowers(IReadOnlyList<double> watts, Workout testWorkout)
        {
            var efforts = MaxEfforts(testWorkout);
            if (efforts.Count != 2 || watts.Count < efforts[1].EndS) return null;
            return (Average(watts, efforts[0].StartS, efforts[0].EndS), Average(watts, efforts[1].StartS, efforts[1].EndS));
        }

        /// <summary>
        /// What makes the test's FTP less trustworthy (empty when nothing, or when the test was not completed).
        /// RPO 1–12: P1 below 1.3 × P12 (the minute was not all-out); the first 2 of the 12 minutes over 15 % harder than
        /// the remaining 10 (started too fast, the FTP is probably too low).
        /// </summary>
        public static IReadOnlyList<FtpTestWarning> Check(FtpTestKind kind, IReadOnlyList<double> watts, Workout testWorkout)
        {
            var warnings = new List<FtpTestWarning>();
            if (kind != FtpTestKind.RecordPowerOutput) return warnings;
            var p = RpoPowers(watts, testWorkout);
            if (!p.HasValue) return warnings;

            if (p.Value.P1 < 1.3 * p.Value.P12) warnings.Add(FtpTestWarning.ShortEffortNotMaximal);
            var twelve = MaxEfforts(testWorkout)[1];
            double start = Average(watts, twelve.StartS, twelve.StartS + 120);
            double rest = Average(watts, twelve.StartS + 120, twelve.EndS);
            if (start > 1.15 * rest) warnings.Add(FtpTestWarning.StartedTooFast);
            return warnings;
        }

        /// <summary>
        /// During an all-out effort of the RPO 1–12 test: the effort's average so far and, in the 12 minutes, the FTP it
        /// would give (average − 5 % of the 1-minute power). <paramref name="watts"/>: the seconds ridden so far, from the
        /// start of the workout. Null outside the efforts and for the other tests.
        /// </summary>
        public static (int AvgW, int? FtpW)? Live(FtpTestKind kind, IReadOnlyList<double> watts, Workout testWorkout)
        {
            if (kind != FtpTestKind.RecordPowerOutput) return null;
            var efforts = MaxEfforts(testWorkout);
            int n = watts.Count;
            for (int i = 0; i < efforts.Count; i++)
            {
                var e = efforts[i];
                if (n <= e.StartS || n > e.EndS) continue;
                double avg = Average(watts, e.StartS, n);
                int? ftp = i == 1 ? RpoFtp(Average(watts, efforts[0].StartS, efforts[0].EndS), avg) : (int?)null;
                return ((int)Math.Round(avg), ftp);
            }

            return null;
        }

        private static List<WorkoutSegment> MaxEfforts(Workout workout) =>
            workout.Flatten().Where(s => s.Block is FreeRideBlock f && f.IsMaxEffort).ToList();

        private static double Average(IReadOnlyList<double> watts, int fromS, int toS)
        {
            double sum = 0;
            for (int i = fromS; i < toS; i++) sum += watts[i];
            return toS > fromS ? sum / (toS - fromS) : 0;
        }

        private static Workout RecordPowerOutputTest(int ftpW)
        {
            // Watts for a pacing cue when the FTP is known: " (~305 W)".
            string W(double percent) => ftpW > 0 ? $" (~{Math.Round(ftpW * percent / 100 / 5) * 5:0} W)" : string.Empty;
            int recoveryW = RpoRecoveryW(ftpW);

            var w = new Workout("ftp-rpo", new LocalizedText("FTP RPO 1-12 Test", "FTP-RPO-1-12-Test"))
            {
                Category = WorkoutCategory.FtpTest,
                Author = "FreeVelo",
                Description = new LocalizedText(
                    "Record Power Output 1-12 (Gotti et al., Int J Sports Med 2026): 10 min warm-up, 1 min all-out, 20 min easy, " +
                    "then 12 min all-out. FTP = 12-min power − 5 % of the 1-min power, so a strong sprint lowers the estimate instead of raising it. " +
                    "Validated with trained cyclists: reliable for following your progress; the value itself can be a few watts off your lab threshold. " +
                    "Test rested (no hard sessions for 48 h), with a fan, and repeat every 6–8 weeks under the same conditions.",
                    "Record Power Output 1-12 (Gotti et al., Int J Sports Med 2026): 10 min aufwärmen, 1 min maximal, 20 min locker, " +
                    "dann 12 min maximal. FTP = 12-min-Leistung − 5 % der 1-min-Leistung, ein starker Sprint senkt die Schätzung also, statt sie zu erhöhen. " +
                    "Mit trainierten Radfahrern überprüft: zuverlässig, um deine Entwicklung zu verfolgen; der Wert selbst kann einige Watt von deiner Laborschwelle abweichen. " +
                    "Ausgeruht testen (48 h keine harten Einheiten), mit Ventilator, und alle 6–8 Wochen unter gleichen Bedingungen wiederholen."),
            };

            // 10 min warm-up as in the protocol: build up, 3 × 15 s fast and hard (activates without emptying the anaerobic reserve), 2 min easy.
            var build = BuiltInWorkouts.Ramp(345, 50, 70);
            build.Cues.Add(new TextCue(0, new LocalizedText("Warm-up – ride it the same way every time", "Aufwärmen – jedes Mal gleich fahren")));
            w.Blocks.Add(build);
            w.Blocks.Add(new RepeatBlock(3, new WorkoutBlock[]
            {
                BuiltInWorkouts.Steady(15, 140, "15 s fast and hard – 110+ rpm, but no sprint", "15 s schnell und hart – 110+ U/min, aber kein Sprint", new CadenceRange(110, 130)),
                BuiltInWorkouts.Steady(45, 50),
            }) { SkipLastBlock = true });
            w.Blocks.Add(BuiltInWorkouts.Steady(120, 50, "Easy – next: 60 seconds full gas", "Locker – gleich: 60 Sekunden Vollgas"));

            // RPO1: all-out from a flying start; for 1 minute a fast start gives the highest average.
            w.Blocks.Add(new FreeRideBlock(60, isMaxEffort: true)
            {
                Cues =
                {
                    new TextCue(0, new LocalizedText("Now go full gas for 60 seconds", "Jetzt 60 Sekunden Vollgas geben")),
                    new TextCue(15, new LocalizedText("Stay seated, keep your cadence up", "Sitzen bleiben, Trittfrequenz halten")),
                    new TextCue(30, new LocalizedText("Halfway – don't ease off!", "Halbzeit – nicht nachlassen!")),
                    new TextCue(45, new LocalizedText("Last 15 seconds – everything!", "Letzte 15 Sekunden – alles!")),
                },
            });

            // 20 min active recovery: refills the anaerobic reserve before the 12 minutes.
            w.Blocks.Add(new SteadyBlock(1200, PowerTarget.Watts(recoveryW))
            {
                Cues =
                {
                    new TextCue(0, new LocalizedText("Roll easy, drink, calm your breathing", "Locker rollen, trinken, Atmung beruhigen")),
                    new TextCue(1080, new LocalizedText("Starting soon – slowly raise your cadence", "Gleich geht's los – Trittfrequenz langsam erhöhen")),
                    new TextCue(1170, new LocalizedText("Get ready – 12 minutes all-out", "Fertig machen – 12 Minuten maximal")),
                },
            });

            // RPO12: the result rests almost entirely on these 12 minutes, so they are paced: controlled start, hold, build.
            w.Blocks.Add(new FreeRideBlock(720, isMaxEffort: true)
            {
                Cues =
                {
                    new TextCue(0, new LocalizedText($"12 min – start controlled, about 105 % FTP{W(105)}", $"12 min – kontrolliert anfangen, etwa 105 % FTP{W(105)}")),
                    new TextCue(120, new LocalizedText($"Find your rhythm – hold about 107 % FTP{W(107)}", $"Jetzt Rhythmus finden – etwa 107 % FTP{W(107)} halten")),
                    new TextCue(360, new LocalizedText("Halfway – hold on!", "Halbzeit – dranbleiben!")),
                    new TextCue(540, new LocalizedText("3 minutes to go – build if you can", "Noch 3 Minuten – jetzt steigern, wenn's geht")),
                    new TextCue(660, new LocalizedText("Last minute – give everything!", "Letzte Minute – alles geben!")),
                },
            });
            w.Blocks.Add(BuiltInWorkouts.Ramp(720, 55, 40));
            return w;
        }

        private static Workout RampTest()
        {
            var w = new Workout("ftp-ramp", new LocalizedText("FTP Ramp Test", "FTP-Rampentest"))
            {
                Category = WorkoutCategory.FtpTest,
                Author = "FreeVelo",
                Description = new LocalizedText(
                    "Warm-up, then +20 W every minute starting at 100 W. Ride until you cannot hold the power any more – then stop. FTP = 75 % of your best minute.",
                    "Aufwärmen, dann jede Minute +20 W ab 100 W. Fahre, bis du die Leistung nicht mehr halten kannst – dann aufhören. FTP = 75 % deiner besten Minute."),
            };
            w.Blocks.Add(new RampBlock(300, PowerTarget.Watts(80), PowerTarget.Watts(120)));
            w.Blocks.Add(new SteadyBlock(180, PowerTarget.Watts(90)));
            for (int watts = 100; watts <= 700; watts += 20)
            {
                var step = new SteadyBlock(60, PowerTarget.Watts(watts));
                if (watts == 100) step.Cues.Add(new TextCue(0, new LocalizedText("Ramp starts – +20 W every minute", "Rampe startet – jede Minute +20 W")));
                w.Blocks.Add(step);
            }

            return w;
        }

        private static Workout TwentyMinuteTest()
        {
            var w = new Workout("ftp-20min", new LocalizedText("FTP 20-Minute Test", "FTP-20-Minuten-Test"))
            {
                Category = WorkoutCategory.FtpTest,
                Author = "FreeVelo",
                Description = new LocalizedText(
                    "The protocol of Allen & Coggan: warm-up with fast pedalling, 5 min all-out, " +
                    "10 min easy, then 20 minutes as hard as you can sustain. FTP = 95 % of the 20-min average. Repeat every 6–8 weeks under the same conditions.",
                    "Das Protokoll von Allen & Coggan: Aufwärmen mit schnellem Treten, 5 min maximal, " +
                    "10 min locker, dann 20 Minuten so hart, wie du durchhalten kannst. FTP = 95 % des 20-min-Schnitts. Alle 6–8 Wochen unter gleichen Bedingungen wiederholen."),
            };

            // 15 min warm-up at endurance pace (~65 %), always the same so tests compare
            w.Blocks.Add(BuiltInWorkouts.Ramp(300, 50, 65));
            w.Blocks.Add(BuiltInWorkouts.Steady(600, 65, "Warm-up at endurance pace", "Aufwärmen im Grundlagentempo"));

            // 3 × 1 min fast pedalling (100 rpm), 1 min easy in between, then 3 min easy
            w.Blocks.Add(new RepeatBlock(3, new WorkoutBlock[]
            {
                BuiltInWorkouts.Steady(60, 75, "Fast pedalling – 100 rpm", "Schnell treten – 100 U/min", new CadenceRange(100, 110)),
                BuiltInWorkouts.Steady(60, 60),
            }) { SkipLastBlock = true });
            w.Blocks.Add(BuiltInWorkouts.Steady(180, 60, "Easy", "Locker"));

            // 5 min all-out: opens the legs, measures 5-min power, uses up the anaerobic reserve before the 20 minutes
            w.Blocks.Add(new FreeRideBlock(300, isMaxEffort: true)
            {
                Cues =
                {
                    new TextCue(0, new LocalizedText("5 min all-out – start hard, but keep something for the last minute",
                        "5 min maximal – hart anfangen, aber etwas für die letzte Minute übrig lassen")),
                    new TextCue(240, new LocalizedText("Last minute – kick to the finish!", "Letzte Minute – zum Schluss alles!")),
                },
            });
            w.Blocks.Add(BuiltInWorkouts.Steady(600, 60, "10 min easy – recover for the 20 minutes", "10 min locker – erholen für die 20 Minuten"));
            w.Blocks.Add(new FreeRideBlock(1200, isMaxEffort: true)
            {
                Cues =
                {
                    new TextCue(0, new LocalizedText("20 min all-out – pace evenly!", "20 min maximal – gleichmäßig einteilen!")),
                    new TextCue(600, new LocalizedText("Halfway – hold on!", "Halbzeit – dranbleiben!")),
                    new TextCue(1140, new LocalizedText("Last minute – give everything!", "Letzte Minute – alles geben!")),
                },
            });
            w.Blocks.Add(BuiltInWorkouts.CoolDown());
            return w;
        }

        private static Workout TwoByEightTest()
        {
            var w = new Workout("ftp-2x8", new LocalizedText("FTP 2×8-Minute Test", "FTP-2×8-Minuten-Test"))
            {
                Category = WorkoutCategory.FtpTest,
                Author = "FreeVelo",
                Description = new LocalizedText(
                    "Two 8-minute all-out efforts with 10 min recovery. FTP = 90 % of the average of both efforts.",
                    "Zwei maximale 8-Minuten-Blöcke mit 10 min Erholung. FTP = 90 % des Schnitts beider Blöcke."),
            };
            w.Blocks.AddRange(BuiltInWorkouts.WarmUp(15));
            w.Blocks.Add(new FreeRideBlock(480, isMaxEffort: true) { Cues = { new TextCue(0, new LocalizedText("8 min all-out #1", "8 min maximal #1")) } });
            w.Blocks.Add(BuiltInWorkouts.Steady(600, 50, "Recover", "Erholen"));
            w.Blocks.Add(new FreeRideBlock(480, isMaxEffort: true) { Cues = { new TextCue(0, new LocalizedText("8 min all-out #2", "8 min maximal #2")) } });
            w.Blocks.Add(BuiltInWorkouts.CoolDown());
            return w;
        }
    }
}
