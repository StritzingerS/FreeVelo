#if UNITY_EDITOR || FREEVELO_SHOTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FreeVelo.Ble;
using FreeVelo.Core.Training;
using FreeVelo.Core.Workouts;
using FreeVelo.Devices.Logging;
using FreeVelo.Devices.Zwift;
using FreeVelo.World;
using UnityEngine;

namespace FreeVelo.App
{
    /// <summary>
    /// Editor tooling, not part of builds: renders the camera views listed in RenderShots/request.json (next to the
    /// Assets folder) to PNG files in RenderShots/out and writes RenderShots/done.json. The editor script
    /// FreeVeloRenderShots enters play mode when a request appears and leaves it when the shots are done, so
    /// the scene can be checked without anyone looking at the Game view.
    /// </summary>
    public sealed class ShotRunner : MonoBehaviour
    {
        [Serializable]
        public class Shot
        {
            public string name = "shot";
            public float[] pos = new float[3];
            public float[] target = new float[3];
            public float fov = 60;

            /// <summary>Extra seconds to wait before the picture (e.g. for an animation to reach a pose).</summary>
            public float settle;

            /// <summary>Position and target in the own rider's frame (x right, y up, z forward) instead of the world.</summary>
            public bool rider;

            /// <summary>0–360: the rider rides with the cranks held at this angle (instead of standing in the menu).</summary>
            public float crank = -1;

            /// <summary>Head turn of the riders in degrees (positive = right); 0 = from the road.</summary>
            public float look;

            /// <summary>0 seated, 1 standing, 2 sprinting; -1 = as the ride decides.</summary>
            public int stance = -1;

            /// <summary>
            /// 0 or more: the rider stands this many metres along the Alm round (forest climb, plateau) instead of at
            /// the menu's spot; give a few seconds of <see cref="settle"/> so the mountain streams in.
            /// </summary>
            public float almM = -1;

            /// <summary>Hide renderers whose name or parent's name contains one of these (finding what draws something).</summary>
            public string[] hide;

            /// <summary>0 or more: power relative to FTP for the riders' seated rock; -1 = from the ride.</summary>
            public float effort = -1;

            /// <summary>More than 0: the trees' full-detail range in metres (impostors beyond) for this shot.</summary>
            public float treeDetail = -1;

            /// <summary>
            /// A scenery kind (e.g. "Farmhouse"): instead of the world, that model at each detail level side by side
            /// (close-up, middle, coded far, far scenery), high above the ground, framed automatically; with
            /// <see cref="variant"/>.
            /// </summary>
            public string lineup;

            public int variant;

            /// <summary>More than 1: a sequence of this many frames at <see cref="fps"/> (name_000.png, …) for a video.</summary>
            public int frames = 1;

            public float fps = 24;
        }

        /// <summary>
        /// A UI Toolkit screen (for now the settings) drawn into a texture of a phone's size and density, without
        /// the 3D view; the overflow check's findings go into the result's log.
        /// </summary>
        [Serializable]
        public class UiShot
        {
            public string name = "ui";

            /// <summary>Menu page: settings, devices, workouts, training, group, home, ridedetail; or summary, editor, ride.</summary>
            public string page = "settings";

            /// <summary>
            /// Settings category (0 profile … 4 app), or the tab of the workouts (0–2) and training (0 plan, 1 history)
            /// pages; "ride": 0 free ride, 1 workout, 2 climb, 3 junction ahead, 4 workout on a climb, 5 end-ride dialog,
            /// 6 group ride, 7 group ride with a workout (made-up riders, no server), 8 free ride in the hardest virtual
            /// gear, 9 a workout half a minute before an all-out effort, 10 in that effort in the hardest gear;
            /// "devices": 1 with the hint of a locked Click;
            /// "summary": 0 FTP test, 1 climbs, 2 short free ride; "editor": 0 a block selected, 1 inside the intervals, 2 none, 3 the intervals selected, 4 a ramp, 5 back pressed inside the intervals.
            /// </summary>
            public int category;

            public int width = 2400;
            public int height = 1080;

            /// <summary>The phone's density (2400 × 1080 at 400 dpi is about a 6.5" phone: 432 dp high).</summary>
            public float dpi = 400;

            /// <summary>As a window on a PC instead of a phone (with "dpi": 96 for a Windows scaling of 100 %).</summary>
            public bool desktop;

            /// <summary>0–2 for this shot (the rider's setting is restored afterwards); -1 = as set.</summary>
            public int textSize = -1;

            /// <summary>"de" or "en" for this shot; empty = as set.</summary>
            public string lang = "";

            /// <summary>Every text about 40 % longer (where would a longer translation not fit?).</summary>
            public bool stretch;

            /// <summary>A camera cut-out on the left in pixels (safe area), as on a phone held sideways (about 100).</summary>
            public float safeLeft;

            /// <summary>Seconds to wait before the picture (the ride screen: a few, until power and speed have settled).</summary>
            public float wait = 0.5f;

            /// <summary>The trainer: "none", "sim" (gets a grade), "neo" (shifts itself, see <see cref="bikeGear"/>); empty = as connected.</summary>
            public string trainer = "";

            /// <summary>"neo": the gear of the bike (chainring ÷ cog).</summary>
            public float bikeGear;

            /// <summary>"neo": how the app knows that gear: 0 not at all, 1 from the last ride, 2 read from the trainer.</summary>
            public int bikeGearKnown = 2;

            /// <summary>Virtual gears for this shot: 0 off, 1 on; -1 = as set (the setting is restored afterwards).</summary>
            public int virtualGears = -1;

            /// <summary>Zwift Click units for this shot, "ready" or "locked", separated by a space (the simulator has none).</summary>
            public string clicks = "";

            /// <summary>The trainer can't be heard for this many seconds before the picture (what is beyond 10 s goes faster).</summary>
            public float silentS;
        }

        [Serializable]
        public class Request
        {
            public int width = 1280;
            public int height = 720;
            public List<Shot> shots = new List<Shot>();
            public List<UiShot> ui = new List<UiShot>();

            /// <summary>After the shots: run the benchmark (devices page) and return its lines in the result's log.</summary>
            public bool benchmark;

            /// <summary>
            /// After the shots: a ride of the real app on the simulated Neo (about a minute and a half): the gear of the bike is
            /// read in the warm-up, then some virtual gears from the easiest to the hardest; what arrives at the pedals and the
            /// app's own gear check go into the result's log.
            /// </summary>
            public bool gearCheck;

            /// <summary>
            /// After the shots: the real app rides on the simulated Neo, once in a workout and once with virtual gears, and can't hear
            /// it for half a minute: the ride has to go on, and the recording has to show what was ridden meanwhile.
            /// </summary>
            public bool dropoutCheck;
        }

        [Serializable]
        public class Result
        {
            public List<string> files = new List<string>();
            public List<string> errors = new List<string>();
            public List<string> log = new List<string>();
            public string unityVersion = "";
            public string graphicsDevice = "";
            public float seconds;
        }

        public static string Folder => Path.Combine(Directory.GetParent(Application.dataPath).FullName, "RenderShots");

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            // Only when the editor script started play mode for a request ("running" marks that).
            if (!File.Exists(Path.Combine(Folder, "request.json")) || !File.Exists(Path.Combine(Folder, "running"))) return;
            if (File.Exists(Path.Combine(Folder, "done.json"))) return;
            var go = new GameObject("ShotRunner");
            DontDestroyOnLoad(go);
            go.AddComponent<ShotRunner>();
        }

        /// <summary>The project's "Run in background" while a render run is going on (restored afterwards).</summary>
        private bool _runInBackground;

        /// <summary>An interrupted run (play mode stopped mid-shot) must not leave the camera pinned.</summary>
        private void OnDestroy()
        {
            Time.captureDeltaTime = 0f;
            FreeVeloApp.CameraOverride = null;
            SimulatedBleBackend.IsSilent = false;
            Time.timeScale = 1f;
            Application.runInBackground = _runInBackground;
        }

        private IEnumerator Start()
        {
            // The project has "Run in background" off (right for the phone): in the editor that pauses or slows play
            // mode whenever the window is not focused. Render runs happen without anyone at the editor, so keep
            // running for the duration of the run only.
            _runInBackground = Application.runInBackground;
            Application.runInBackground = true;
            var result = new Result { unityVersion = Application.unityVersion, graphicsDevice = SystemInfo.graphicsDeviceName + " / " + SystemInfo.graphicsDeviceType };
            float started = Time.realtimeSinceStartup;
            Request request = null;
            try
            {
                request = JsonUtility.FromJson<Request>(File.ReadAllText(Path.Combine(Folder, "request.json")));
            }
            catch (Exception e)
            {
                result.errors.Add("request.json: " + e.Message);
            }

            if (request != null)
            {
                // The world is built in the background at start-up.
                while ((WorldBuilder.Current == null || !WorldBuilder.Current.IsBuilt) && Time.realtimeSinceStartup - started < 180) yield return null;
                if (WorldBuilder.Current == null || !WorldBuilder.Current.IsBuilt) result.errors.Add("the world was not built within 180 s");
                else
                {
                    yield return Shoot(request, result);
                    if (request.ui != null && request.ui.Count > 0) yield return ShootUi(request, result);
                    if (request.benchmark) yield return RunBenchmark(result);
                    if (request.gearCheck) yield return RunGearCheck(result);
                    if (request.dropoutCheck) yield return RunDropoutCheck(result);
                }
            }

            FreeVeloApp.CameraOverride = null;
            FreeVeloApp.ShotRouteM = null;
            RiderAvatar.ShotCrank = null;
            RiderAvatar.ShotLook = null;
            RiderAvatar.ShotStance = null;
            RiderAvatar.ShotEffort = null;
            WorldBuilder.ShotTreeDetail = null;
            result.seconds = Time.realtimeSinceStartup - started;
            try
            {
                File.WriteAllText(Path.Combine(Folder, "done.json"), JsonUtility.ToJson(result, true));
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        private static IEnumerator RunBenchmark(Result result)
        {
            FreeVeloApp.CameraOverride = null;
            FreeVeloApp.ShotRouteM = null;
            float waited = Time.realtimeSinceStartup;
            while (Benchmark.Instance == null && Time.realtimeSinceStartup - waited < 30) yield return null;
            if (Benchmark.Instance == null)
            {
                result.errors.Add("no benchmark");
                yield break;
            }

            void Collect(string line) => result.log.Add(line);
            PerfMonitor.Line += Collect;
            Benchmark.Instance.Run();
            float started = Time.realtimeSinceStartup;
            while (Benchmark.Running && Time.realtimeSinceStartup - started < 600) yield return null;
            PerfMonitor.Line -= Collect;
            if (Benchmark.Running)
            {
                Benchmark.Instance.Cancel();
                result.errors.Add("benchmark did not finish within 600 s");
            }

            result.log.Add($"benchmark took {Time.realtimeSinceStartup - started:0} s");
        }

        /// <summary>Connects the trainer a shot asks for ("neo": waits until its gear of the bike is known as wished).</summary>
        private static IEnumerator UseTrainer(string trainer, double bikeGear, int known, Result result)
        {
            var ble = FindAnyObjectByType<BleService>();
            foreach (string address in new[] { SimulatedBleBackend.TrainerAddress, SimulatedNeo.Address })
                if (ble.Devices.Any(d => d.Address == address && d.IsConnected)) ble.Disconnect(address);
            yield return null;

            float power = SimulatedBleBackend.RiderPowerW, started = Time.realtimeSinceStartup;
            string wanted = trainer == "neo" ? SimulatedNeo.Address : trainer == "sim" ? SimulatedBleBackend.TrainerAddress : null;
            if (trainer == "neo")
            {
                SimulatedNeo.BikeGear = bikeGear;
                AppSettings.SetChainGear(SimulatedNeo.Address, known == 1 ? bikeGear : 0);
                if (known < 2) SimulatedBleBackend.RiderPowerW = 0; // nobody pedals: nothing to read
            }

            if (wanted != null) ble.Connect(wanted);
            for (int f = 0; f < 5; f++) yield return null; // set up completely (disconnected before that, it would come back)
            if (ble.Hub.TrainerAddress != wanted) result.errors.Add($"trainer \"{trainer}\": {ble.Hub.TrainerAddress ?? "none"} is connected instead");
            if (trainer != "neo") yield break;

            while (known == 2 && !ble.Hub.IsChainGearMeasured && Time.realtimeSinceStartup - started < 60) yield return null;
            if (known == 2 && !ble.Hub.IsChainGearMeasured) result.errors.Add("the gear of the bike was not read within 60 s");
            SimulatedBleBackend.RiderPowerW = power;
        }

        /// <summary>Connects made-up Zwift Click units; a locked one sends what a real one did (without its address).</summary>
        private static void UseClicks(string clicks)
        {
            var hub = FindAnyObjectByType<BleService>().Hub;
            foreach (var c in hub.Controllers.Where(c => c.Address.StartsWith("SIM:CLICK")).ToList()) hub.Forget(c.Address);
            string[] units = clicks.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < units.Length; i++)
            {
                string address = "SIM:CLICK" + i;
                hub.OnReady(address, new[] { ZwiftController.RideService });
                var messages = new List<string> { "191064", "2308ffffffff0f" }; // battery 100 %, no button pressed
                if (units[i] == "locked") messages.AddRange(new[] { "ff0500ea05190a0c303030303030303030303030", "1001188407200828083000" });
                foreach (string hex in messages) hub.OnData(address, ZwiftController.AsyncChar, BleLogEntry.FromHex(hex));
            }
        }

        private static IEnumerator RunGearCheck(Result result)
        {
            var ble = FindAnyObjectByType<BleService>();
            var ride = FindAnyObjectByType<FreeVelo.Ride.RideController>();
            bool gearsOn = AppSettings.VirtualGears;
            AppSettings.VirtualGears = true;
            yield return UseTrainer("neo", 28.0 / 15, 0, result);
            string before = ble.Log.FirstOrDefault(); // newest first

            // The gear of the bike is read during the warm-up, as in a real ride.
            float started = Time.realtimeSinceStartup;
            ride.StartRide(FtpTests.Create(FtpTestKind.RecordPowerOutput, AppSettings.FtpW));
            while (!ble.Hub.IsChainGearMeasured && Time.realtimeSinceStartup - started < 60) yield return null;
            result.log.Add(FormattableString.Invariant($"gear of the bike after {Time.realtimeSinceStartup - started:0} s: {ble.Hub.ChainGear:0.00} (is {SimulatedNeo.BikeGear:0.00}), in ERG: {ride.InErgBlock}"));
            if (!ble.Hub.IsChainGearMeasured) result.errors.Add("gear check: the gear of the bike was not read within 60 s");

            ride.Engine.SeekTo(ride.Engine.Segments.First(s => s.Block is FreeRideBlock).StartS);
            ride.Engine.ExtendCurrentSegment(60);
            yield return null;
            yield return null;
            result.log.Add(FormattableString.Invariant($"first gear {ride.Gears.Gear + 1} ({ride.Gears.Ratio:0.00}) of {ride.Gears.Count}, hardest {ride.Gears.Highest:0.00}"));
            foreach (int gear in new[] { 0, 7, 15, 19, 23 })
            {
                ride.Gears.Set(gear);
                yield return new WaitForSecondsRealtime(12);
                string line = FormattableString.Invariant($"gear {gear + 1}: {ride.Gears.Ratio:0.00} -> {SimulatedNeo.Gear:0.00} at the pedals");
                result.log.Add(line);
                if (Math.Abs((SimulatedNeo.Gear / ride.Gears.Ratio) - 1) > 0.02) result.errors.Add("gear check: " + line);
            }

            ride.ShotDrop();
            yield return new WaitForSecondsRealtime(1.5f);
            var lines = ble.Log.TakeWhile(l => !ReferenceEquals(l, before)).Where(l => l.Contains("Gear check") || l.Contains("Chain gear")).Reverse().ToList();
            result.log.AddRange(lines);
            if (!lines.Any(l => l.Contains("Gear check ok"))) result.errors.Add("gear check: the app's own check is missing or found something");
            AppSettings.VirtualGears = gearsOn;
            yield return UseTrainer("sim", 0, 0, result);
        }

        /// <summary>The trainer is heard for some seconds, then no more; the time beyond 10 s runs faster.</summary>
        private static IEnumerator Silence(float seconds)
        {
            yield return new WaitForSecondsRealtime(4);
            SimulatedBleBackend.IsSilent = true;
            yield return new WaitForSecondsRealtime(Mathf.Min(seconds, 10));
            if (seconds <= 10) yield break;
            Time.timeScale = 7f;
            yield return new WaitForSeconds(seconds - 10);
            Time.timeScale = 1f;
        }

        private static IEnumerator RunDropoutCheck(Result result)
        {
            var ble = FindAnyObjectByType<BleService>();
            var ride = FindAnyObjectByType<FreeVelo.Ride.RideController>();
            bool gearsOn = AppSettings.VirtualGears;
            float riderW = SimulatedBleBackend.RiderPowerW;
            AppSettings.VirtualGears = true;
            yield return UseTrainer("neo", 28.0 / 15, 1, result);
            foreach (bool workout in new[] { true, false })
            {
                string name = workout ? "workout" : "free ride", before = ble.Log.FirstOrDefault(); // newest first
                SimulatedBleBackend.RiderPowerW = 180;
                ride.StartRide(workout ? WorkoutStore.Library.Templates.First(t => t.Id == "sweetspot-3x15") : null);
                yield return new WaitForSecondsRealtime(12);

                double from = ride.ElapsedS, started = Time.realtimeSinceStartup;
                int samples = ride.ShotSamples.Count;
                SimulatedBleBackend.IsSilent = true;
                SimulatedBleBackend.RiderPowerW = 260; // free ride: harder than the app can know
                yield return new WaitForSecondsRealtime(30);
                bool told = ride.IsTrainerSilent;
                SimulatedBleBackend.IsSilent = false;
                yield return new WaitForSecondsRealtime(6);

                double rode = ride.ElapsedS - from, passed = Time.realtimeSinceStartup - started;
                var gap = ride.ShotSamples.Skip(samples + 3).Take(24).ToList();
                double watts = gap.Average(s => s.PowerW ?? 0), wanted = workout ? ride.ShotSamples[samples - 1].TargetW ?? 0 : 260;
                result.log.Add(FormattableString.Invariant($"dropout, {name}: rode {rode:0.0} of {passed:0.0} s, recorded {ride.ShotSamples.Count - samples} s, in the gap {watts:0} W (really {wanted:0}), {gap.Average(s => s.CadenceRpm ?? 0):0} rpm, {gap.Count(s => s.IsEstimated)} s guessed"));
                result.log.AddRange(ble.Log.TakeWhile(l => !ReferenceEquals(l, before)).Where(l => l.Contains("silent")).Reverse());
                if (!told) result.errors.Add($"dropout, {name}: the app did not notice that the trainer is silent");
                if (Math.Abs(rode - passed) > 1 || Math.Abs(ride.ShotSamples.Count - samples - passed) > 2) result.errors.Add($"dropout, {name}: the ride did not go on");
                if (Math.Abs(watts - wanted) > 8 || gap.Any(s => s.IsEstimated)) result.errors.Add($"dropout, {name}: wrong power recorded");
                ride.ShotDrop();
                yield return null;
            }

            SimulatedBleBackend.RiderPowerW = riderW;
            AppSettings.VirtualGears = gearsOn;
            yield return UseTrainer("sim", 0, 0, result);
        }

        private static IEnumerator ShootUi(Request request, Result result)
        {
            var hud = FindAnyObjectByType<FreeVelo.UI.Hud>();
            if (hud == null)
            {
                result.errors.Add("ui: no HUD");
                yield break;
            }

            string outDir = Path.Combine(Folder, "out");
            Directory.CreateDirectory(outDir);
            string oldLang = AppSettings.Language;
            int oldTextSize = AppSettings.TextSize;
            bool oldGears = AppSettings.VirtualGears;
            string trainer = "";
            var panel = hud.ShotPanel;
            foreach (var shot in request.ui)
            {
                int w = Mathf.Clamp(shot.width, 320, 4096), h = Mathf.Clamp(shot.height, 240, 4096);
                if (!string.IsNullOrEmpty(shot.lang) && shot.lang != AppSettings.Language) AppSettings.Language = shot.lang;
                int textSize = shot.textSize >= 0 ? shot.textSize : oldTextSize;
                if (textSize != AppSettings.TextSize) AppSettings.TextSize = textSize;
                L.Stretch = shot.stretch;
                bool gears = shot.virtualGears < 0 ? oldGears : shot.virtualGears == 1;
                if (gears != AppSettings.VirtualGears) AppSettings.VirtualGears = gears;
                string wanted = $"{shot.trainer} {shot.bikeGear} {shot.bikeGearKnown}";
                if (!string.IsNullOrEmpty(shot.trainer) && wanted != trainer) yield return UseTrainer(shot.trainer, shot.bikeGear, shot.bikeGearKnown, result);
                if (!string.IsNullOrEmpty(shot.trainer)) trainer = wanted;
                UseClicks(shot.clicks);
                int known = FreeVelo.UI.UiCheck.Problems.Count;

                var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
                panel.BeginShot(rt, Mathf.Max(80f, shot.dpi), shot.safeLeft, shot.desktop);
                hud.ShotPage(shot.page, shot.category);
                if (shot.silentS > 0) yield return Silence(shot.silentS);
                if (shot.page == "devices" && shot.category == 1) FreeVelo.UI.Ui.Toast(L.Get("zwift_locked_hint"), 8f);
                for (int f = 0; f < 5; f++) yield return null; // layout, drawing
                yield return new WaitForSecondsRealtime(Mathf.Clamp(shot.wait, 0.5f, 20f)); // the overflow check runs once the layout has settled
                yield return new WaitForEndOfFrame();
                try
                {
                    var old = RenderTexture.active;
                    RenderTexture.active = rt;
                    tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                    tex.Apply();
                    RenderTexture.active = old;
                    string file = Path.Combine(outDir, Safe(shot.name) + ".png");
                    File.WriteAllBytes(file, tex.EncodeToPNG());
                    result.files.Add(Path.GetFileName(file));
                }
                catch (Exception e)
                {
                    result.errors.Add(shot.name + ": " + e.Message);
                }

                for (int i = known; i < FreeVelo.UI.UiCheck.Problems.Count; i++) result.log.Add(shot.name + ": " + FreeVelo.UI.UiCheck.Problems[i]);
                SimulatedBleBackend.IsSilent = false;
                panel.EndShot();
                Destroy(rt);
                Destroy(tex);
            }

            L.Stretch = false;
            UseClicks("");
            hud.ShotDone();
            if (AppSettings.VirtualGears != oldGears) AppSettings.VirtualGears = oldGears;
            if (trainer.Length > 0) yield return UseTrainer("sim", 0, 0, result);
            if (AppSettings.Language != oldLang) AppSettings.Language = oldLang;
            if (AppSettings.TextSize != oldTextSize) AppSettings.TextSize = oldTextSize;
        }

        private static IEnumerator Shoot(Request request, Result result)
        {
            string outDir = Path.Combine(Folder, "out");
            Directory.CreateDirectory(outDir);
            int w = Mathf.Clamp(request.width, 64, 4096), h = Mathf.Clamp(request.height, 64, 4096);
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            foreach (var shot in request.shots)
            {
                var cam = Camera.main;
                if (cam == null || shot.pos == null || shot.pos.Length < 3 || shot.target == null || shot.target.Length < 3)
                {
                    result.errors.Add(shot.name + ": no camera or bad position");
                    continue;
                }

                RiderAvatar.ShotCrank = shot.crank >= 0 ? shot.crank : (float?)null;
                RiderAvatar.ShotLook = shot.look != 0 ? shot.look : (float?)null;
                RiderAvatar.ShotStance = shot.stance >= 0 ? shot.stance : (int?)null;
                RiderAvatar.ShotEffort = shot.effort >= 0 ? shot.effort : (float?)null;
                WorldBuilder.ShotTreeDetail = shot.treeDetail > 0 ? shot.treeDetail : (float?)null;
                if (shot.almM >= 0)
                {
                    FreeVeloApp.ShotRouteM = shot.almM;
                    for (int f = 0; f < 3; f++) yield return null; // the rider moves there first
                }
                else
                {
                    FreeVeloApp.ShotRouteM = null;
                }

                var shotPos = new Vector3(shot.pos[0], shot.pos[1], shot.pos[2]);
                var shotTarget = new Vector3(shot.target[0], shot.target[1], shot.target[2]);
                if (shot.rider)
                {
                    if (shot.crank >= 0) yield return null; // let the rider take the pose first
                    var riderGo = GameObject.Find("Rider");
                    if (riderGo == null)
                    {
                        result.errors.Add(shot.name + ": no rider");
                        continue;
                    }

                    shotPos = riderGo.transform.TransformPoint(shotPos);
                    shotTarget = riderGo.transform.TransformPoint(shotTarget);
                }

                // A line-up of one model's detail levels, high above the world, framed from the front (+z) and a little
                // from the side and above.
                GameObject lineup = null;
                if (!string.IsNullOrEmpty(shot.lineup) && WorldBuilder.Current != null && Enum.TryParse<FreeVelo.Core.World.Gen.SceneryKind>(shot.lineup, out var lineupKind))
                {
                    var riderGo = GameObject.Find("Rider");
                    var origin = (riderGo != null ? riderGo.transform.position : Vector3.zero) + new Vector3(0f, 400f, 0f);
                    lineup = WorldBuilder.Current.Lineup(lineupKind, shot.variant, origin);
                    var bounds = new Bounds(origin, Vector3.zero);
                    foreach (var r in lineup.GetComponentsInChildren<Renderer>()) bounds.Encapsulate(r.bounds);
                    float size = bounds.size.magnitude;
                    shotTarget = bounds.center;
                    shotPos = bounds.center + new Vector3(-0.12f * size, 0.18f * size, 0.95f * size);
                }

                FreeVeloApp.CameraOverride = (shotPos, shotTarget);
                float oldFov = cam.fieldOfView;
                cam.fieldOfView = shot.fov > 1 ? shot.fov : 60;

                // Let the detailed ground and scenery load round the new place: at least 1.5 s, then until the
                // streaming has been quiet for half a second (at most 30 s).
                float begin = Time.realtimeSinceStartup, quietSince = -1;
                while (Time.realtimeSinceStartup - begin < 30)
                {
                    yield return null;
                    bool busy = WorldBuilder.Current != null && WorldBuilder.Current.IsStreaming;
                    if (busy) quietSince = -1;
                    else if (quietSince < 0) quietSince = Time.realtimeSinceStartup;
                    if (Time.realtimeSinceStartup - begin > 1.5f && quietSince >= 0 && Time.realtimeSinceStartup - quietSince > 0.5f) break;
                }

                if (shot.settle > 0) yield return new WaitForSecondsRealtime(shot.settle);

                // Finding what draws something: renderers whose object or parent name contains one of these are hidden
                // for this shot (and shown again after it).
                var hidden = new List<Renderer>();
                if (shot.hide != null && shot.hide.Length > 0)
                {
                    foreach (var r in FindObjectsByType<Renderer>(FindObjectsInactive.Exclude))
                    {
                        if (!r.enabled) continue;
                        string names = r.name + "/" + (r.transform.parent != null ? r.transform.parent.name : "");
                        foreach (string part in shot.hide)
                        {
                            if (string.IsNullOrEmpty(part) || names.IndexOf(part, StringComparison.OrdinalIgnoreCase) < 0) continue;
                            r.enabled = false;
                            hidden.Add(r);
                            break;
                        }
                    }
                }

                // This frame is rendered into the texture (the HUD is drawn to the screen, so it stays out). A sequence
                // runs the game clock at a fixed step, so the video plays at real speed however long a frame takes.
                cam.targetTexture = rt;
                int frames = Mathf.Clamp(shot.frames, 1, 600);
                if (frames > 1) Time.captureDeltaTime = 1f / Mathf.Clamp(shot.fps, 1f, 60f);
                string error = null;
                for (int frame = 0; frame < frames && error == null; frame++)
                {
                    yield return new WaitForEndOfFrame();
                    try
                    {
                        var old = RenderTexture.active;
                        RenderTexture.active = rt;
                        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                        tex.Apply();
                        RenderTexture.active = old;
                        string file = Path.Combine(outDir, Safe(shot.name) + (frames > 1 ? "_" + frame.ToString("000") : "") + ".png");
                        File.WriteAllBytes(file, tex.EncodeToPNG());
                        result.files.Add(Path.GetFileName(file));
                        if (frame == 0) File.WriteAllText(Path.Combine(outDir, Safe(shot.name) + ".txt"), RenderBreakdown(cam));
                    }
                    catch (Exception e)
                    {
                        error = shot.name + ": " + e.Message;
                    }
                }

                Time.captureDeltaTime = 0f;
                cam.targetTexture = null;
                cam.fieldOfView = oldFov;
                if (lineup != null) Destroy(lineup);
                foreach (var r in hidden)
                {
                    if (r != null) r.enabled = true;
                }

                if (error != null) result.errors.Add(error);
            }

            Destroy(rt);
            Destroy(tex);
        }

        /// <summary>
        /// What the camera draws, by renderer name (digits stripped) and distance: renderers, submeshes (about one draw
        /// call each, more with shadows) and triangles; plus the instanced scenery. For the phone performance work.
        /// </summary>
        private static string RenderBreakdown(Camera cam)
        {
            var planes = GeometryUtility.CalculateFrustumPlanes(cam);
            var eye = cam.transform.position;
            var rows = new Dictionary<string, (int R, int S, long T)>();
            int totalR = 0, totalS = 0;
            long totalT = 0;
            foreach (var r in UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (!r.enabled || !r.gameObject.activeInHierarchy || !GeometryUtility.TestPlanesAABB(planes, r.bounds)) continue;
                var lod = r.GetComponentInParent<LODGroup>();
                if (lod != null)
                {
                    // only the LOD level the camera picks: Unity's relative height = group size / (2 d tan(fov/2))
                    float d0 = Vector3.Distance(eye, lod.transform.TransformPoint(lod.localReferencePoint));
                    float relative = lod.size / (2f * Mathf.Max(1f, d0) * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad)) * QualitySettings.lodBias;
                    var lods = lod.GetLODs();
                    int level = -1;
                    for (int i = 0; i < lods.Length; i++) if (relative >= lods[i].screenRelativeTransitionHeight) { level = i; break; }
                    if (level < 0) continue;
                    if (Array.IndexOf(lods[level].renderers, r) < 0) continue;
                }

                var mesh = r is MeshRenderer && r.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
                if (mesh == null) continue;
                long tris = 0;
                for (int s = 0; s < mesh.subMeshCount; s++) tris += mesh.GetIndexCount(s) / 3;
                float d = Vector3.Distance(new Vector3(eye.x, 0, eye.z), new Vector3(r.bounds.center.x, 0, r.bounds.center.z));
                string band = d < 400 ? "<400" : d < 1500 ? "<1500" : d < 4000 ? "<4000" : ">4000";
                string name = new string(r.gameObject.name.Where(c => !char.IsDigit(c) && c != ',').ToArray()).Trim() + (r.transform.parent != null ? " in " + new string(r.transform.parent.name.Where(c => !char.IsDigit(c) && c != ',').ToArray()).Trim() : "");
                string key = $"{name} [{band}]";
                rows.TryGetValue(key, out var row);
                rows[key] = (row.R + 1, row.S + mesh.subMeshCount, row.T + tris);
                totalR++;
                totalS += mesh.subMeshCount;
                totalT += tris;
            }

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"renderers {totalR}, submeshes {totalS}, triangles {totalT / 1000}k; instanced scenery {WorldBuilder.InstancesDrawn} in {WorldBuilder.InstanceDrawCalls} calls, {WorldBuilder.InstanceTriangles / 1000}k tris; grass tufts {GrassField.Drawn} drawn ({GrassField.DrawnTriangles / 1000}k tris) of {GrassField.Computed} (cells turned down: {string.Join("/", GrassField.Reject)}); smoke puffs {ChimneySmoke.Alive} from {ChimneySmoke.Sources} chimneys; contact shades {WorldBuilder.ShadesDrawn}; far clip {cam.farClipPlane:0} m");
            foreach (var p in rows.OrderByDescending(p => p.Value.S)) sb.AppendLine($"{p.Value.S,6} submeshes {p.Value.R,5} renderers {p.Value.T / 1000,6}k tris  {p.Key}");
            return sb.ToString();
        }

        private static string Safe(string name)
        {
            var chars = (string.IsNullOrEmpty(name) ? "shot" : name).ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (!char.IsLetterOrDigit(chars[i]) && chars[i] != '-' && chars[i] != '_') chars[i] = '_';
            }

            return new string(chars);
        }
    }
}
#endif
