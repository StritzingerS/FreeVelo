#if UNITY_EDITOR || FREEVELO_SHOTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
            /// 6 group ride, 7 group ride with a workout (made-up riders, no server);
            /// "summary": 0 FTP test, 1 climbs, 2 short free ride; "editor": 0 a block selected, 1 inside the intervals, 2 none, 3 the intervals selected, 4 a ramp, 5 back pressed inside the intervals.
            /// </summary>
            public int category;

            public int width = 2400;
            public int height = 1080;

            /// <summary>The phone's density (2400 × 1080 at 400 dpi is about a 6.5" phone: 432 dp high).</summary>
            public float dpi = 400;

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
            var panel = hud.ShotPanel;
            foreach (var shot in request.ui)
            {
                int w = Mathf.Clamp(shot.width, 320, 4096), h = Mathf.Clamp(shot.height, 240, 4096);
                if (!string.IsNullOrEmpty(shot.lang) && shot.lang != AppSettings.Language) AppSettings.Language = shot.lang;
                int textSize = shot.textSize >= 0 ? shot.textSize : oldTextSize;
                if (textSize != AppSettings.TextSize) AppSettings.TextSize = textSize;
                L.Stretch = shot.stretch;
                int known = FreeVelo.UI.UiCheck.Problems.Count;

                var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
                panel.BeginShot(rt, Mathf.Max(80f, shot.dpi), shot.safeLeft);
                hud.ShotPage(shot.page, shot.category);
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
                panel.EndShot();
                Destroy(rt);
                Destroy(tex);
            }

            L.Stretch = false;
            hud.ShotDone();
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
