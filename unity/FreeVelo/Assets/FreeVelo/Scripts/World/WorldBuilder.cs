using System.Collections.Generic;
using System.Linq;
using FreeVelo.Core.Physics;
using FreeVelo.Core.World.Gen;
using UnityEngine;
using UnityEngine.Rendering;
using CoreMesh = FreeVelo.Core.Avatar.MeshData;
using Num = System.Numerics;
using Terrain = FreeVelo.Core.World.Gen.Terrain;

namespace FreeVelo.World
{
    /// <summary>
    /// Builds the 3D world from the generated <see cref="WorldMap"/> (FreeVelo.Core): terrain in chunks with two levels
    /// of detail, the road network (asphalt and gravel, junctions, bridges with railings), lakes and the river, fields
    /// and the scenery. Far scenery is merged into static low-detail chunks; near the camera every tree, house and bush
    /// is drawn in full detail with GPU instancing.
    /// </summary>
    public sealed partial class WorldBuilder : MonoBehaviour
    {
        private const float ShoulderWidth = 0.9f;
        private const int TerrainChunkCells = 32;
        private const float SceneryChunk = 100f;
        /// <summary>Trees, houses and bushes are drawn in full detail up to this distance (instanced).</summary>
        private const float DetailRadius = 300f;
        /// <summary>Chunks closer than this (centre) are drawn item by item; must exceed DetailRadius + half a chunk diagonal.</summary>
        private const float NearChunkRadius = 380f;

        private readonly Dictionary<(Color, Texture, Texture, bool), Material> _materials = new Dictionary<(Color, Texture, Texture, bool), Material>();
        private Material _templateNormal, _templateWind, _templateWindNormal, _templateSimple, _templateSimpleNormal;
        private readonly Dictionary<(SceneryKind, int, int), (Mesh Mesh, Material[] Materials)> _models = new Dictionary<(SceneryKind, int, int), (Mesh, Material[])>();
        private readonly List<SceneryChunkData> _chunks = new List<SceneryChunkData>();
        private readonly Dictionary<(SceneryKind Kind, int Variant, int Lod, int Shadows), List<Matrix4x4>> _instances = new Dictionary<(SceneryKind, int, int, int), List<Matrix4x4>>();
        private readonly Matrix4x4[] _batch = new Matrix4x4[1023];
        private GameObject _root;
        private Material _template;
        private Terrain _terrain;
        private Vector3 _lastInstanceUpdate = new Vector3(float.MaxValue, 0, 0);

        public WorldMap Map { get; private set; }

        /// <summary>True once the world has been built (terrain and scenery are generated in the background first).</summary>
        public bool IsBuilt => _root != null;

        /// <summary>The world being shown (for tooling such as the render shots).</summary>
        public static WorldBuilder Current { get; private set; }

        /// <summary>Detailed ground tiles are still being computed around the camera.</summary>
        public bool IsStreaming => _tiles.Values.Any(t => t.Building != null || t.FineBuilding != null || t.Pending != null) || (_grass != null && _grass.Busy);

        private GrassField _grass;

        /// <summary>Set when generating the world failed (the app goes on without it instead of loading forever).</summary>
        public bool Failed { get; set; }

        /// <summary>Loading is over: built or failed.</summary>
        public bool IsLoaded => IsBuilt || Failed;

        /// <summary>
        /// Builds the scene. <paramref name="far"/>: the mountain's far tiles computed in the background
        /// (<see cref="ComputeFarTiles"/>); null computes them here.
        /// </summary>
        public void Build(WorldMap map, Terrain terrain, SceneryLayout layout, List<FarTileData> far = null)
        {
            Current = this;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var times = new System.Text.StringBuilder("World build (ms):");
            void Step(string name)
            {
                times.Append($" {name} {clock.ElapsedMilliseconds}");
                clock.Restart();
            }

            if (_root != null) Destroy(_root);
            _root = new GameObject("World");
            Map = map;
            _terrain = terrain;
            _rails = layout.GuardRails;

            BuildTerrain();
            Step("terrain");
            BuildRoads();
            Step("roads");
            BuildGuardRails();
            BuildKerbs(layout.Kerbs);
            Step("rails+kerbs");
            BuildBridges();
            BuildWater();
            Step("bridges+water");
            BuildFields(layout);
            Step("fields");
            BuildScenery(layout);
            _grass = GetComponent<GrassField>();
            if (_grass == null) _grass = gameObject.AddComponent<GrassField>();
            _grass.Init(terrain);
            var smoke = GetComponent<ChimneySmoke>();
            if (smoke == null) smoke = gameObject.AddComponent<ChimneySmoke>();
            smoke.Init(this, layout.Items);
            Step("scenery");
            BuildMountains();
            Step("backdrop");
            BuildMountain(far);
            Step("mountain");
            times.Append($" [{MountainTimes}]");
            times.Append($" (surface textures {SurfaceTextures.GenerateMs})");
            BuildTimes = times.ToString();
            Debug.Log(BuildTimes);
        }

        /// <summary>Time of each step of the last <see cref="Build"/> (for the log on the devices page).</summary>
        public string BuildTimes { get; private set; } = "";

        /// <summary>Ground height (same grid as the terrain mesh).</summary>
        public float GroundHeight(float x, float z) => _terrain != null ? (float)_terrain.Height(x, z) : 0f;

        // ------------------------------------------------------------------ materials

        /// <summary>Material based on the URP Lit material in Resources (keeps the shader in builds).</summary>
        public Material Mat(Color color) => Mat(color, null, 0.15f);

        public Material Mat(Color color, Texture texture, float smoothness) => Mat(color, texture, smoothness, null);

        /// <summary>
        /// With <paramref name="normal"/>: a normal-mapped material (the mesh needs UVs and tangents). Its template in
        /// Resources carries the _NORMALMAP keyword so the shader variant is kept in builds.
        /// </summary>
        public Material Mat(Color color, Texture texture, float smoothness, Texture normal, float bumpScale = 1f) => Mat(color, texture, smoothness, normal, bumpScale, false);

        /// <summary>
        /// With <paramref name="wind"/>: the FreeVelo/LitWind shader (foliage of scenery models sways; the vertex height
        /// above the model's foot sets how much, so only for models standing on their own origin).
        /// </summary>
        private Material Mat(Color color, Texture texture, float smoothness, Texture normal, float bumpScale, bool wind)
        {
            var key = (color, texture, normal, wind);
            if (_materials.TryGetValue(key, out var m)) return m;
            if (_template == null)
            {
                _template = Resources.Load<Material>("FreeVeloLit");
                if (_template == null) _template = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
                _templateNormal = Resources.Load<Material>("FreeVeloLitNormal") ?? _template;
                _templateWind = Resources.Load<Material>("FreeVeloLitWind") ?? _template;
                _templateWindNormal = Resources.Load<Material>("FreeVeloLitWindNormal") ?? _templateNormal;
                _templateSimple = Resources.Load<Material>("FreeVeloSimpleLit") ?? _template;
                _templateSimpleNormal = Resources.Load<Material>("FreeVeloSimpleLitNormal") ?? _templateNormal;
            }

            // Matte materials (everything but foliage, water and steel) use URP's cheaper Simple Lit shader: the
            // comparison renders of 25 Nov 2026 differed by 3–7/255 on average, the owner chose it.
            bool simple = !wind && smoothness < 0.5f;
#if UNITY_EDITOR
            // Comparison renders: an empty RenderShots/nosimplelit file keeps every material on Lit.
            if (System.IO.File.Exists(System.IO.Path.Combine(System.IO.Directory.GetParent(Application.dataPath).FullName, "RenderShots", "nosimplelit"))) simple = false;
#endif
            var template = wind ? (normal != null ? _templateWindNormal : _templateWind)
                : simple ? (normal != null ? _templateSimpleNormal : _templateSimple)
                : (normal != null ? _templateNormal : _template);
            m = new Material(template) { color = color, enableInstancing = true };
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", color);
            if (texture != null)
            {
                m.mainTexture = texture;
                if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", texture);
            }

            if (normal != null && m.HasProperty("_BumpMap"))
            {
                m.SetTexture("_BumpMap", normal);
                m.SetFloat("_BumpScale", bumpScale);
                m.EnableKeyword("_NORMALMAP");
            }

            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
            _materials[key] = m;
            return m;
        }

        /// <summary>
        /// A model that keeps its own (generated) texture: Resources/Surfaces/&lt;stem&gt;_diff and _nor, untinted. Falls
        /// back to plaster white if the texture is missing.
        /// </summary>
        private Material OwnTextureMat(string stem)
        {
            var albedo = Resources.Load<Texture2D>("Surfaces/" + stem + "_diff");
            var normal = Resources.Load<Texture2D>("Surfaces/" + stem + "_nor");
            if (albedo == null) return Mat(WorldMaterial.WallWhite);
            return Mat(Color.white, albedo, 0.08f, normal);
        }

        /// <summary>A model surface: its colour, tinted detail texture and normal map (<see cref="SurfaceTextures"/>).</summary>
        private Material Mat(WorldMaterial material, bool wind = false)
        {
            var (c, smoothness) = WorldMaterials.All[material];
            var set = SurfaceTextures.Get(SurfaceTextures.Of(material));
            var color = new Color(c.X, c.Y, c.Z);
            return set == null
                ? Mat(color, null, smoothness, null, 1f, wind)
                : Mat(set.Tint(color), set.Albedo, smoothness, set.Normal, set.BumpScale, wind);
        }

        /// <summary>Leaves and needles of scenery models: they sway in the wind.</summary>
        private static bool IsFoliage(WorldMaterial m) => SurfaceTextures.IsFoliage(m);

        // ------------------------------------------------------------------ terrain

        /// <summary>Terrain chunks of 128 m: full 4 m grid close by, every 4th point far away; skirts hide LOD cracks.</summary>
        private void BuildTerrain()
        {
            var grassTexture = TextureFactory.Grass();
            var grass = Mat(Color.white, grassTexture, 0f, TextureFactory.NormalOf(grassTexture, 6f));
            int cx =(_terrain.Nx - 1 + TerrainChunkCells - 1) / TerrainChunkCells;
            int cz = (_terrain.Nz - 1 + TerrainChunkCells - 1) / TerrainChunkCells;
            for (int j = 0; j < cz; j++)
            {
                for (int i = 0; i < cx; i++)
                {
                    int x0 = i * TerrainChunkCells, z0 = j * TerrainChunkCells;
                    int x1 = Mathf.Min(_terrain.Nx - 1, x0 + TerrainChunkCells), z1 = Mathf.Min(_terrain.Nz - 1, z0 + TerrainChunkCells);
                    var go = new GameObject($"Ground {i},{j}");
                    go.transform.SetParent(_root.transform, false);
                    var near = AddRenderer(go.transform, "LOD0", GroundMesh(x0, z0, x1, z1, 1), grass, false);
                    var far = AddRenderer(go.transform, "LOD1", GroundMesh(x0, z0, x1, z1, 4), grass, false);
                    var group = go.AddComponent<LODGroup>();
                    group.SetLODs(new[] { new LOD(0.18f, new Renderer[] { near }), new LOD(0.0005f, new Renderer[] { far }) });
                    group.RecalculateBounds();
                }
            }
        }

        private Mesh GroundMesh(int x0, int z0, int x1, int z1, int step)
        {
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            int nx = ((x1 - x0) / step) + 1, nz = ((z1 - z0) / step) + 1;
            for (int z = 0; z < nz; z++)
            {
                for (int x = 0; x < nx; x++) AddGroundVertex(x0 + (x * step), z0 + (z * step), 0, vertices, normals, uvs);
            }

            for (int z = 0; z < nz - 1; z++)
            {
                for (int x = 0; x < nx - 1; x++)
                {
                    int a = (z * nx) + x;
                    triangles.AddRange(new[] { a, a + nx, a + 1, a + 1, a + nx, a + nx + 1 });
                }
            }

            // Skirt: the border bent 4 m down, so neighbours at another level of detail show no gaps.
            var border = new List<int>();
            for (int x = 0; x < nx; x++) border.Add(x);
            for (int z = 1; z < nz; z++) border.Add((z * nx) + nx - 1);
            for (int x = nx - 2; x >= 0; x--) border.Add(((nz - 1) * nx) + x);
            for (int z = nz - 2; z > 0; z--) border.Add(z * nx);
            border.Add(0);
            int skirt = vertices.Count;
            foreach (int b in border)
            {
                vertices.Add(vertices[b] + (Vector3.down * 4f));
                normals.Add(normals[b]);
                uvs.Add(uvs[b]);
            }

            for (int k = 0; k < border.Count - 1; k++)
            {
                int a = border[k], b = border[k + 1], c = skirt + k, d = skirt + k + 1;
                triangles.AddRange(new[] { a, b, c, b, d, c, a, c, b, b, c, d });
            }

            var mesh = new Mesh { name = "Ground", indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        private void AddGroundVertex(int gx, int gz, float drop, List<Vector3> vertices, List<Vector3> normals, List<Vector2> uvs)
        {
            float x = (float)(_terrain.MinX + (gx * _terrain.Cell)), z = (float)(_terrain.MinZ + (gz * _terrain.Cell));
            vertices.Add(new Vector3(x, _terrain.At(gx, gz) - drop, z));
            float dx = _terrain.At(gx + 1, gz) - _terrain.At(gx - 1, gz), dz = _terrain.At(gx, gz + 1) - _terrain.At(gx, gz - 1);
            normals.Add(new Vector3(-dx, 2f * (float)_terrain.Cell, -dz).normalized);
            uvs.Add(new Vector2(x / 18f, z / 18f));
        }

        // ------------------------------------------------------------------ roads

        private void BuildRoads()
        {
            var asphaltTexture = TextureFactory.Asphalt();
            var gravelRoadTexture = TextureFactory.GravelRoad();
            var gravelTexture = TextureFactory.Gravel();
            var asphalt = Mat(Color.white, asphaltTexture, 0.12f, TextureFactory.NormalOf(asphaltTexture, 5f));
            var gravelRoad = Mat(Color.white, gravelRoadTexture, 0.05f, TextureFactory.NormalOf(gravelRoadTexture, 6f));
            var gravel = Mat(Color.white, gravelTexture, 0.05f, TextureFactory.NormalOf(gravelTexture, 6f));
            var paint = Mat(new Color(0.92f, 0.92f, 0.88f), null, 0.3f);
            var road = new Strips();
            var dirt = new Strips();
            var shoulders = new Strips();
            var lines = new Strips();
            var posts = new MeshBuilder();
            var postBands = new MeshBuilder();
            BuildJunctionCorners(road, dirt);

            foreach (var e in Map.Edges)
            {
                bool paved = e.Surface == RoadSurface.Asphalt;
                float half = (float)e.Width / 2;
                var surface = paved ? road : dirt;
                surface.Begin();
                shoulders.Begin();
                var leftLine = new Strips.Run(lines);
                var rightLine = new Strips.Run(lines);
                int n = e.X.Length;
                for (int i = 0; i < n; i++)
                {
                    var c = new Vector3((float)e.X[i], (float)e.E[i] + 0.05f, (float)e.Z[i]);
                    var right = Right(e, i);
                    float v = (float)e.D[i] / (float)e.Width;
                    surface.Add(c - (right * half), c + (right * half), v);

                    var drop = new Vector3(0, -0.32f, 0);
                    float sv = (float)e.D[i] / 2f;
                    // Where another road meets or splits off, this road's edge lies on the other road's asphalt:
                    // no gravel shoulder, edge line or posts there, so the two surfaces run into each other.
                    bool nearEnd = e.D[i] < MergeReach || e.D[i] > e.Length - MergeReach;
                    bool leftMerged = nearEnd && (InCorner(e, i, -1) || OnOtherRoad(e, c - (right * (half + 0.4f)), 0.6f));
                    bool rightMerged = nearEnd && (InCorner(e, i, 1) || OnOtherRoad(e, c + (right * (half + 0.4f)), 0.6f));
                    var edgeLeft = c - (right * half) + (Vector3.up * -0.01f);
                    var edgeRight = c + (right * half) + (Vector3.up * -0.01f);
                    shoulders.Add(leftMerged ? edgeLeft : c - (right * (half + ShoulderWidth)) + drop, edgeLeft, sv);
                    shoulders.AddSecond(edgeRight, rightMerged ? edgeRight : c + (right * (half + ShoulderWidth)) + drop, sv);

                    if (!paved) continue;
                    bool atJunction = e.D[i] < 9 || e.D[i] > e.Length - 9;
                    bool centreOnOther = nearEnd && OnOtherRoad(e, c, -0.5f);
                    var up = Vector3.up * 0.015f;
                    if (atJunction || leftMerged) leftLine.Break();
                    else leftLine.Add(c - (right * (half - 0.2f)) + up, c - (right * (half - 0.32f)) + up);
                    if (atJunction || rightMerged) rightLine.Break();
                    else rightLine.Add(c + (right * (half - 0.32f)) + up, c + (right * (half - 0.2f)) + up);
                    if (!atJunction && !centreOnOther)
                    {
                        if (i % 2 == 0 && i < n - 1 && e.D[i + 1] < e.Length - 9)
                        {
                            var cn = new Vector3((float)e.X[i + 1], (float)e.E[i + 1] + 0.065f, (float)e.Z[i + 1]);
                            var r = right * 0.07f;
                            lines.Quad(c + (Vector3.up * 0.015f) - r, c + (Vector3.up * 0.015f) + r, cn - r, cn + r);
                        }
                    }

                    // Delineator posts every 50 m, not at junctions or on bridges.
                    if (i % 10 == 0 && e.D[i] > 25 && e.D[i] < e.Length - 25 && !OnBridge(e, e.D[i]))
                    {
                        for (int s = -1; s <= 1; s += 2)
                        {
                            if (HasRail(e.Id, s, e.D[i])) continue; // the guard rail stands there instead
                            if (nearEnd &&(InCorner(e, i, s, 6) || OnOtherRoad(e, c + (right * (s * (half + ShoulderWidth + 0.4f))), 1.5f))) continue;
                            var foot = c + (right * (s * (half + ShoulderWidth + 0.4f))) + new Vector3(0, -0.35f, 0);
                            posts.EllipticTube(foot, foot + (Vector3.up * 1.35f), new Vector2(0.04f, 0.055f), new Vector2(0.035f, 0.048f), right, 6);
                            postBands.EllipticTube(foot + (Vector3.up * 1.08f), foot + (Vector3.up * 1.24f), new Vector2(0.038f, 0.052f), new Vector2(0.037f, 0.05f), right, 6);
                        }
                    }
                }
            }

            // Junctions: a pad between the road ends (their convex hull), so the edges run straight on round the
            // outside instead of bulging into the meadow.
            foreach (var node in Map.Nodes)
            {
                var c = new Vector3((float)node.X, (float)node.Elevation + 0.06f, (float)node.Z);
                var corners = new List<Vector3>();
                foreach (int id in node.Edges)
                {
                    var e = Map.Edges[id];
                    bool start = e.From == node.Id;
                    foreach (float s in new[] { 0f, 2f })
                    {
                        foreach (int side in new[] { -1, 1 }) corners.Add(EdgeSide(e, start, s, side));
                    }
                }

                var hull = ConvexHull(corners);
                for (int k = 0; k < hull.Length; k++) hull[k].y = c.y;
                if (hull.Length >= 3) road.Fan(c, hull);
            }

            CreateMesh("Roads", road.ToMesh("Roads"), asphalt, false);
            CreateMesh("GravelRoads", dirt.ToMesh("GravelRoads"), gravelRoad, false);
            CreateMesh("Shoulders", shoulders.ToMesh("Shoulders"), gravel, false);
            CreateMesh("Markings", lines.ToMesh("Markings"), paint, false);
            CreateMesh("Posts", posts.ToMesh("Posts"), Mat(new Color(0.93f, 0.93f, 0.9f), null, 0.4f), true);
            CreateMesh("PostBands", postBands.ToMesh("PostBands"), Mat(new Color(0.05f, 0.05f, 0.05f), null, 0.3f), false);
        }

        /// <summary>Per road end and side (−1 left, +1 right): how far from the junction its rounded corner reaches.</summary>
        private readonly Dictionary<(int Edge, bool Start, int Side), float> _cornerReach = new Dictionary<(int, bool, int), float>();

        private bool InCorner(RoadEdge e, int i, int side, float extra = 1f)
        {
            float fromStart = (float)e.D[i], fromEnd = (float)(e.Length - e.D[i]);
            return (_cornerReach.TryGetValue((e.Id, true, side), out float a) && fromStart < a + extra)
                || (_cornerReach.TryGetValue((e.Id, false, side), out float b) && fromEnd < b + extra);
        }

        /// <summary>
        /// Rounded asphalt corners between neighbouring roads at each junction, as real junctions are built: from where
        /// the two road edges cross, a curve joins them, wider the shallower the split. Lines, shoulders and posts keep
        /// off the corners (see <see cref="InCorner"/>).
        /// </summary>
        private void BuildJunctionCorners(Strips paved, Strips gravel)
        {
            // The shapes come from the core (the terrain is lowered under them there too).
            foreach (var corner in _terrain.Corners)
            {
                var rim = new Vector3[corner.X.Length];
                for (int j = 0; j < rim.Length; j++)
                {
                    float x = (float)corner.X[j], z = (float)corner.Z[j];
                    float y = Mathf.Max((float)corner.Y[j] + 0.05f, (float)_terrain.Height(x, z) + 0.06f) + 0.004f;
                    rim[j] = new Vector3(x, y, z);
                }

                var centre = new Vector3((float)corner.CX, (float)corner.CY + 0.054f, (float)corner.CZ);
                (corner.Asphalt ? paved : gravel).Fan(centre, rim);
                Remember(Map.Edges[corner.EdgeA], corner.StartA, corner.SideA, (float)corner.ReachA);
                Remember(Map.Edges[corner.EdgeB], corner.StartB, corner.SideB, (float)corner.ReachB);
            }
        }

        private void Remember(RoadEdge e, bool start, int side, float reach)
        {
            var key = (e.Id, start, side);
            _cornerReach[key] = _cornerReach.TryGetValue(key, out float old) ? Mathf.Max(old, reach) : reach;
        }

        /// <summary>Convex hull (x/z) of a few points, counter-clockwise (monotone chain).</summary>
        private static Vector3[] ConvexHull(List<Vector3> points)
        {
            var p = points.OrderBy(v => v.x).ThenBy(v => v.z).ToList();
            if (p.Count < 3) return p.ToArray();
            float Cross(Vector3 o, Vector3 a, Vector3 b) => ((a.x - o.x) * (b.z - o.z)) - ((a.z - o.z) * (b.x - o.x));
            var hull = new List<Vector3>();
            for (int pass = 0; pass < 2; pass++)
            {
                int start = hull.Count;
                foreach (var v in p)
                {
                    while (hull.Count >= start + 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], v) <= 0) hull.RemoveAt(hull.Count - 1);
                    hull.Add(v);
                }

                hull.RemoveAt(hull.Count - 1);
                p.Reverse();
            }

            return hull.ToArray();
        }

        /// <summary>A point on one edge of a road, <paramref name="s"/> metres from the junction end.</summary>
        private static Vector3 EdgeSide(RoadEdge e, bool start, float s, int side, float inset = 0)
        {
            var (c, forward) = OnEdge(e, start ? s : (float)e.Length - s);
            var right = new Vector3(forward.z, 0, -forward.x);
            return c + (right * (side * (((float)e.Width / 2) - inset)));
        }

        /// <summary>How far from a junction roads can still overlap (shallow splits run side by side for a while).</summary>
        private const float MergeReach = 150f;

        /// <summary>
        /// Whether <paramref name="p"/> lies on another road that shares a junction with <paramref name="e"/>
        /// (within that road's half width plus <paramref name="margin"/>; negative = well inside).
        /// </summary>
        private bool OnOtherRoad(RoadEdge e, Vector3 p, float margin)
        {
            foreach (int node in new[] { e.From, e.To })
            {
                foreach (int id in Map.Nodes[node].Edges)
                {
                    if (id == e.Id) continue;
                    var o = Map.Edges[id];
                    float reach = ((float)o.Width / 2) + margin;
                    bool atStart = o.From == node;
                    for (int k = 0; k < o.X.Length - 1; k++)
                    {
                        double along = atStart ? o.D[k] : o.Length - o.D[k + 1];
                        if (along > MergeReach + 20) continue;
                        float ax = (float)o.X[k], az = (float)o.Z[k], bx = (float)o.X[k + 1], bz = (float)o.Z[k + 1];
                        float abx = bx - ax, abz = bz - az, len2 = (abx * abx) + (abz * abz);
                        float f = len2 > 0 ? Mathf.Clamp01((((p.x - ax) * abx) + ((p.z - az) * abz)) / len2) : 0;
                        float dx = ax + (abx * f) - p.x, dz = az + (abz * f) - p.z;
                        if ((dx * dx) + (dz * dz) < reach * reach) return true;
                    }
                }
            }

            return false;
        }

        private static Vector3 Right(RoadEdge e, int i)
        {
            int a = Mathf.Max(0, i - 1), b = Mathf.Min(e.X.Length - 1, i + 1);
            var forward = new Vector3((float)(e.X[b] - e.X[a]), 0, (float)(e.Z[b] - e.Z[a])).normalized;
            return new Vector3(forward.z, 0, -forward.x);
        }

        private bool OnBridge(RoadEdge e, double d)
        {
            float span = (float)Map.River.HalfWidth + 16;
            foreach (var b in Map.Bridges)
            {
                if (b.Edge == e.Id && System.Math.Abs(b.DistanceM - d) < span) return true;
            }

            return false;
        }

        // ------------------------------------------------------------------ bridges

        /// <summary>Concrete deck with side beams, piers and steel railings where roads cross the river.</summary>
        private void BuildBridges()
        {
            var concrete = new MeshBuilder();
            var railing = new MeshBuilder();
            float span = (float)Map.River.HalfWidth + 14;
            foreach (var b in Map.Bridges)
            {
                var e = Map.Edges[b.Edge];
                float half = (float)e.Width / 2;
                for (float d = (float)b.DistanceM - span; d <= (float)b.DistanceM + span; d += 2f)
                {
                    var (c, forward) = OnEdge(e, d);
                    var right = new Vector3(forward.z, 0, -forward.x);
                    var rot = Quaternion.LookRotation(forward, Vector3.up);
                    concrete.Box(c + (Vector3.down * 0.55f), new Vector3((half * 2) + 1.6f, 0.9f, 2.1f), rot);
                    for (int s = -1; s <= 1; s += 2)
                    {
                        var edge = c + (right * (s * (half + 0.55f)));
                        concrete.Box(edge + (Vector3.up * 0.12f), new Vector3(0.5f, 0.5f, 2.1f), rot);
                        railing.Box(edge + (Vector3.up * 0.85f), new Vector3(0.07f, 1.0f, 0.07f), rot);
                        var (cn, _) = OnEdge(e, d + 2f);
                        var nextEdge = cn + (right * (s * (half + 0.55f)));
                        railing.Tube(edge + (Vector3.up * 1.32f), nextEdge + (Vector3.up * 1.32f), 0.045f, 0.045f, 6, false);
                        railing.Tube(edge + (Vector3.up * 0.95f), nextEdge + (Vector3.up * 0.95f), 0.025f, 0.025f, 5, false);
                        railing.Tube(edge + (Vector3.up * 0.62f), nextEdge + (Vector3.up * 0.62f), 0.025f, 0.025f, 5, false);
                    }
                }

                // Two piers in the river.
                var (mid, dir) = OnEdge(e, (float)b.DistanceM);
                var side = new Vector3(dir.z, 0, -dir.x);
                for (int s = -1; s <= 1; s += 2)
                {
                    var top = mid + (side * (s * half * 0.6f)) + (Vector3.down * 0.9f);
                    concrete.Tube(top, new Vector3(top.x, (float)b.WaterLevel - 2.5f, top.z), 0.55f, 0.65f, 10);
                }
            }

            CreateMesh("Bridges", concrete.ToMesh("Bridges"), Mat(WorldMaterial.Concrete), true);
            CreateMesh("Railings", railing.ToMesh("Railings"), Galvanised(), true);
        }

        private static (Vector3 Position, Vector3 Forward) OnEdge(RoadEdge e, float d)
        {
            int i = 1;
            while (i < e.D.Length - 1 && e.D[i] < d) i++;
            float f = Mathf.Clamp01((float)((d - e.D[i - 1]) / (e.D[i] - e.D[i - 1])));
            var a = new Vector3((float)e.X[i - 1], (float)e.E[i - 1] + 0.05f, (float)e.Z[i - 1]);
            var b = new Vector3((float)e.X[i], (float)e.E[i] + 0.05f, (float)e.Z[i]);
            var forward = b - a;
            forward.y = 0;
            return (Vector3.Lerp(a, b, f), forward.normalized);
        }

        // ------------------------------------------------------------------ water

        private void BuildWater()
        {
            var water = new Strips();
            foreach (var lake in Map.Lakes)
            {
                const int n = 64;
                var center = new Vector3((float)lake.X, (float)lake.Level, (float)lake.Z);
                var rim = new Vector3[n];
                for (int i = 0; i < n; i++)
                {
                    float a = i * Mathf.PI * 2 / n;
                    float r = (float)lake.RadiusAt(a) * 1.06f;
                    rim[i] = center + new Vector3(Mathf.Cos(a) * r, 0, Mathf.Sin(a) * r);
                }

                water.Fan(center, rim);
            }

            var river = Map.River;
            if (river != null)
            {
                water.Begin();
                float half = (float)river.HalfWidth + 2.5f;
                for (int i = 0; i < river.X.Length; i++)
                {
                    float x = (float)river.X[i], z = (float)river.Z[i];
                    int a = Mathf.Max(0, i - 1), b = Mathf.Min(river.X.Length - 1, i + 1);
                    var forward = new Vector3((float)(river.X[b] - river.X[a]), 0, (float)(river.Z[b] - river.Z[a])).normalized;
                    var right = new Vector3(forward.z, 0, -forward.x);
                    var c = new Vector3(x, (float)river.Level[i], z);
                    water.Add(c - (right * half), c + (right * half), i * 0.1f);
                }
            }

            // Ripples: a wave normal map in world-scaled UVs (35 m a repeat), drifted by WorldAnimation.
            var animation = GetComponent<WorldAnimation>();
            if (animation == null) animation = gameObject.AddComponent<WorldAnimation>();
            var mesh = water.ToMesh("Water");
            if (mesh == null) return;
            var vertices = mesh.vertices;
            var uvs = new Vector2[vertices.Length];
            for (int i = 0; i < vertices.Length; i++) uvs[i] = new Vector2(vertices[i].x / 35f, vertices[i].z / 35f);
            mesh.uv = uvs;
            mesh.RecalculateTangents();
            var (waterColor, smoothness) = WorldMaterials.All[WorldMaterial.Water];
            var material = Mat(new Color(waterColor.X, waterColor.Y, waterColor.Z), null, smoothness, WorldAnimation.WaterNormalMap(), 0.12f);
            CreateMesh("Water", mesh, material, false);
            animation.Water = material;
        }

        // ------------------------------------------------------------------ fields

        /// <summary>
        /// Fields outside the home grid are drawn as patches only this close (at lodBias 1): their ground there is the
        /// detailed mountain tile, farther away it is a coarse far tile the patch would float over or sink into; the
        /// far ground carries the crop colour itself.
        /// </summary>
        private const float MountainFieldRange = 450f;

        private void BuildFields(SceneryLayout layout)
        {
            var textures = new Dictionary<WorldMaterial, Material>();
            // The home grid's fields (the layout), and the ones on the mountain tiles: before 28 Nov 2026 those were
            // only the ground cells' colour, a stepped patch (123 of 146 fields).
            var all = new List<(FieldPatch Field, bool Mountain)>();
            foreach (var field in layout.Fields) all.Add((field, false));
            if (_terrain.Landscape != null)
            {
                foreach (var field in _terrain.Landscape.Fields)
                {
                    if (!_terrain.InGrid(field.Cx, field.Cz)) all.Add((field, true));
                }
            }

            // The heights of every grid point on all cores (the mountain's ground is costly to ask; with the 123 mountain
            // fields this step went from about 20 to 130 ms of the start on a PC).
            const float cell = 6f;
            var heights = new float[all.Count][];
            var terrain = _terrain;
            System.Threading.Tasks.Parallel.For(0, all.Count, k =>
            {
                var f = all[k].Field;
                int nu = Mathf.CeilToInt((float)(f.HalfLength * 2) / cell), nv = Mathf.CeilToInt((float)(f.HalfWidth * 2) / cell);
                var h = new float[(nu + 1) * (nv + 1)];
                for (int j = 0; j <= nv; j++)
                {
                    for (int i = 0; i <= nu; i++)
                    {
                        double u = -f.HalfLength + (f.HalfLength * 2 * i / nu), v = -f.HalfWidth + (f.HalfWidth * 2 * j / nv);
                        var (x, z) = f.Point(u, v);
                        h[(j * (nu + 1)) + i] = (float)terrain.Height(x, z) + 0.07f;
                    }
                }

                heights[k] = h;
            });

            for (int k = 0; k < all.Count; k++)
            {
                var (field, mountain) = all[k];
                if (!textures.TryGetValue(field.Crop, out var material))
                {
                    var (c, _) = WorldMaterials.All[field.Crop];
                    material = Mat(Color.white, TextureFactory.Rows(new Color(c.X, c.Y, c.Z)), 0f);
                    textures[field.Crop] = material;
                }

                var vertices = new List<Vector3>();
                var uvs = new List<Vector2>();
                var triangles = new List<int>();
                int nu = Mathf.CeilToInt((float)(field.HalfLength * 2) / cell), nv = Mathf.CeilToInt((float)(field.HalfWidth * 2) / cell);
                for (int j = 0; j <= nv; j++)
                {
                    for (int i = 0; i <= nu; i++)
                    {
                        double u = -field.HalfLength + (field.HalfLength * 2 * i / nu), v = -field.HalfWidth + (field.HalfWidth * 2 * j / nv);
                        var (x, z) = field.Point(u, v);
                        vertices.Add(new Vector3((float)x, heights[k][(j * (nu + 1)) + i], (float)z));
                        uvs.Add(new Vector2((float)u / 40f, (float)v / 6f));
                    }
                }

                for (int j = 0; j < nv; j++)
                {
                    for (int i = 0; i < nu; i++)
                    {
                        int a = (j * (nu + 1)) + i, b = a + nu + 1;
                        // Winding chosen so the field faces up (checked below via the normal).
                        triangles.AddRange(new[] { a, b, a + 1, a + 1, b, b + 1 });
                    }
                }

                var mesh = new Mesh { name = "Field", indexFormat = IndexFormat.UInt32 };
                mesh.SetVertices(vertices);
                mesh.SetUVs(0, uvs);
                mesh.SetTriangles(triangles, 0);
                mesh.RecalculateNormals();
                if (mesh.normals.Length > 0 && mesh.normals[0].y < 0)
                {
                    for (int t = 0; t < triangles.Count; t += 3) (triangles[t + 1], triangles[t + 2]) = (triangles[t + 2], triangles[t + 1]);
                    mesh.SetTriangles(triangles, 0);
                    mesh.RecalculateNormals();
                }

                mesh.RecalculateBounds();
                var renderer = AddRenderer(_root.transform, "Field", mesh, material, false);
                if (mountain)
                {
                    var group = renderer.gameObject.AddComponent<LODGroup>();
                    float size = Mathf.Max(mesh.bounds.size.x, mesh.bounds.size.z);
                    group.SetLODs(new[] { new LOD(size / (2f * MountainFieldRange * Mathf.Tan(30f * Mathf.Deg2Rad)), new Renderer[] { renderer }) });
                    group.RecalculateBounds();
                }
            }
        }

        // ------------------------------------------------------------------ scenery

        /// <summary>
        /// How much scenery stands round a point (for the benchmark's stretches): the items of the known chunks within
        /// <paramref name="radius"/>, and where the mountain's are not streamed in yet its forest density (0–1 over
        /// nine points, as about 400 trees at full forest).
        /// </summary>
        internal float SceneryDensity(float x, float z, float radius)
        {
            int known = ItemsNear(x, z, radius);
            if (known >= 0 || _terrain?.Mountain == null || _terrain.InGrid(x, z)) return Mathf.Max(0, known);
            var m = _terrain.Mountain;
            int seed = Map.Seed + 7;
            double forest = 0;
            for (int i = -1; i <= 1; i++)
            {
                for (int j = -1; j <= 1; j++)
                {
                    double px = x + (i * radius * 0.6f), pz = z + (j * radius * 0.6f);
                    if (m.Contains(px, pz)) forest += MountainLook.Forest(m, px, pz, _terrain.Height(px, pz), seed);
                }
            }

            return (float)(forest / 9 * 400);
        }

        /// <summary>
        /// Scenery items (houses, trees, fences, …) within <paramref name="radius"/> of a point (for the benchmark); -1
        /// where no chunk is known yet (the mountain's are streamed in on the way, so it cannot tell there).
        /// </summary>
        internal int ItemsNear(float x, float z, float radius)
        {
            int count = 0;
            bool known = false;
            float r2 = radius * radius, reach = radius + (SceneryChunk * 0.75f);
            foreach (var chunk in _chunks)
            {
                float cx = chunk.Center.x - x, cz = chunk.Center.z - z;
                if ((cx * cx) + (cz * cz) > reach * reach) continue;
                known = true;
                foreach (var item in chunk.Items)
                {
                    float dx = item.X - x, dz = item.Z - z;
                    if ((dx * dx) + (dz * dz) < r2) count++;
                }
            }

            return known ? count : -1;
        }

        private sealed class SceneryChunkData
        {
            public Vector3 Center;
            public MeshRenderer FarRenderer;

            /// <summary>The 400 m block this chunk's far mesh is merged into (home grid only); null for streamed chunks.</summary>
            public SceneryBlock Block;
            public readonly List<SceneryItem> Items = new List<SceneryItem>();

            // Filled on first use: every item's matrix (computed once, not at every update) and the chunk's extent.
            public Matrix4x4[] Matrices;

            /// <summary>Each item's contact-shade quad (zero where it has none), made on first use.</summary>
            public Matrix4x4[] Shades;
            public Bounds Bounds;

            public void Prepare()
            {
                if (Matrices != null) return;
                Matrices = new Matrix4x4[Items.Count];
                float x0 = float.MaxValue, x1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue, z0 = float.MaxValue, z1 = float.MinValue;
                for (int i = 0; i < Items.Count; i++)
                {
                    var it = Items[i];
                    Matrices[i] = ItemMatrix(it);
                    x0 = Mathf.Min(x0, it.X); x1 = Mathf.Max(x1, it.X);
                    y0 = Mathf.Min(y0, it.Y); y1 = Mathf.Max(y1, it.Y);
                    z0 = Mathf.Min(z0, it.Z); z1 = Mathf.Max(z1, it.Z);
                }

                // Items reach out from their position (a church tower 33 m, trees up to 25 m, a house 8 m to the side).
                Bounds = new Bounds(new Vector3((x0 + x1) / 2, (y0 + y1) / 2 + 15, (z0 + z1) / 2), new Vector3(x1 - x0 + 30, y1 - y0 + 50, z1 - z0 + 30));
            }
        }

        /// <summary>Static low-detail chunks for everything (shown from afar); near chunks are drawn by <see cref="LateUpdate"/>.</summary>
        private void BuildScenery(SceneryLayout layout)
        {
            var byChunk = new Dictionary<(int, int), SceneryChunkData>();
            foreach (var item in layout.Items)
            {
                var key = (Mathf.FloorToInt(item.X / SceneryChunk), Mathf.FloorToInt(item.Z / SceneryChunk));
                if (!byChunk.TryGetValue(key, out var chunk))
                {
                    chunk = new SceneryChunkData { Center = new Vector3((key.Item1 + 0.5f) * SceneryChunk, item.Y, (key.Item2 + 0.5f) * SceneryChunk) };
                    byChunk[key] = chunk;
                }

                chunk.Items.Add(item);
            }

            foreach (var chunk in byChunk.Values)
            {
                chunk.FarRenderer = BuildSceneryChunkMesh(_root.transform, chunk.Items);
                if (chunk.FarRenderer != null) _chunks.Add(chunk);
            }

            BuildSceneryBlocks();
        }

        /// <summary>
        /// A far-away block of the home grid's scenery (villages, farms, trees): the far meshes of up to 4 × 4 chunks
        /// (400 m) merged into one, drawn instead of them once the whole block is beyond <see cref="BlockRadius"/> –
        /// one draw call instead of up to 16 (hierarchical LOD; the render breakdown showed about 170 chunk draws).
        /// </summary>
        private sealed class SceneryBlock
        {
            public Vector3 Center;
            public MeshRenderer Renderer;
            public bool Active;
        }

        private const float SceneryBlockSize = 400f;

        /// <summary>A block is drawn merged when its centre is this far away (its nearest chunk then beyond about 700 m).</summary>
        private const float BlockRadius = 1000f;

        private readonly List<SceneryBlock> _blocks = new List<SceneryBlock>();

        private void BuildSceneryBlocks()
        {
            _blocks.Clear();
            var groups = new Dictionary<(int, int), List<SceneryChunkData>>();
            foreach (var chunk in _chunks)
            {
                if (chunk.FarRenderer == null) continue;
                var key = (Mathf.FloorToInt(chunk.Center.x / SceneryBlockSize), Mathf.FloorToInt(chunk.Center.z / SceneryBlockSize));
                if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<SceneryChunkData>();
                list.Add(chunk);
            }

            foreach (var pair in groups)
            {
                if (pair.Value.Count < 2) continue; // nothing to merge
                // Submesh by submesh (0: palette, 1: tree impostors), each merged into one, then the two side by side.
                var parts = new List<CombineInstance>();
                var partMaterials = new List<Material>();
                for (int sub = 0; sub < 2; sub++)
                {
                    var combine = new List<CombineInstance>();
                    foreach (var chunk in pair.Value)
                    {
                        var chunkMesh = chunk.FarRenderer.GetComponent<MeshFilter>().sharedMesh;
                        if (sub < chunkMesh.subMeshCount && chunkMesh.GetIndexCount(sub) > 0)
                            combine.Add(new CombineInstance { mesh = chunkMesh, subMeshIndex = sub, transform = chunk.FarRenderer.transform.localToWorldMatrix });
                    }

                    if (combine.Count == 0) continue;
                    var subMesh = new Mesh { indexFormat = IndexFormat.UInt32 };
                    subMesh.CombineMeshes(combine.ToArray(), mergeSubMeshes: true, useMatrices: true);
                    parts.Add(new CombineInstance { mesh = subMesh, transform = Matrix4x4.identity });
                    partMaterials.Add(sub == 0 ? SceneryPaletteMaterial() : TreeImpostors.FarMaterial);
                }

                if (parts.Count == 0) continue;
                var mesh = new Mesh { name = "SceneryBlock", indexFormat = IndexFormat.UInt32 };
                mesh.CombineMeshes(parts.ToArray(), mergeSubMeshes: false, useMatrices: true);
                foreach (var part in parts) Destroy(part.mesh);
                bool hasTrees = partMaterials.Contains(TreeImpostors.FarMaterial) && TreeImpostors.FarMaterial != null;
                if (hasTrees)
                {
                    var bounds = mesh.bounds;
                    bounds.Encapsulate(bounds.max + new Vector3(15f, 40f, 15f));
                    bounds.Encapsulate(bounds.min - new Vector3(15f, 0f, 15f));
                    mesh.bounds = bounds;
                }

                var go = new GameObject("SceneryBlock") { layer = FarSceneryLayer };
                go.transform.SetParent(_root.transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterials = partMaterials.ToArray();
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.enabled = false;
                var block = new SceneryBlock { Center = new Vector3((pair.Key.Item1 + 0.5f) * SceneryBlockSize, 0f, (pair.Key.Item2 + 0.5f) * SceneryBlockSize), Renderer = renderer };
                _blocks.Add(block);
                foreach (var chunk in pair.Value) chunk.Block = block;
            }
        }

        /// <summary>Far blocks on or off for this camera position (with the instance rebuild, every 5 m or 6°).</summary>
        private void UpdateSceneryBlocks(Vector3 eye)
        {
            foreach (var block in _blocks)
            {
                float dx = block.Center.x - eye.x, dz = block.Center.z - eye.z;
                block.Active = (dx * dx) + (dz * dz) > BlockRadius * BlockRadius;
                block.Renderer.enabled = block.Active;
            }
        }

        /// <summary>Scenery blocks drawn merged right now (for the render-shot breakdown).</summary>
        public int ActiveSceneryBlocks
        {
            get
            {
                int n = 0;
                foreach (var b in _blocks) if (b.Active) n++;
                return n;
            }
        }

        /// <summary>Layer of the far scenery chunks (the camera culls it beyond 4 km; an unnamed layer is enough).</summary>
        public const int FarSceneryLayer = 30;

        private static readonly int PaletteSize = System.Enum.GetValues(typeof(WorldMaterial)).Length;

        /// <summary>The far scenery's palette: 64 × 64 texels, first every WorldMaterial, then colours taken from models.</summary>
        private const int PaletteSide = 64;

        private Material _sceneryPalette;
        private Texture2D _paletteTexture;
        private bool _paletteDirty;
        private readonly Dictionary<int, int> _colourSlots = new Dictionary<int, int>();
        private int _nextSlot;

        /// <summary>
        /// One material for the far scenery: a palette texture holding every WorldMaterial's average colour and the
        /// colours sampled from the buildings' own (Tripo) textures (<see cref="ColourSlot"/>), so a far chunk stays one
        /// draw call.
        /// </summary>
        private Material SceneryPaletteMaterial()
        {
            if (_sceneryPalette != null) return _sceneryPalette;
            _paletteTexture = new Texture2D(PaletteSide, PaletteSide, TextureFormat.RGBA32, false) { name = "SceneryPalette", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            var fill = new Color32[PaletteSide * PaletteSide];
            for (int i = 0; i < fill.Length; i++) fill[i] = new Color32(128, 128, 128, 255);
            _paletteTexture.SetPixels32(fill);
            foreach (WorldMaterial material in System.Enum.GetValues(typeof(WorldMaterial)))
            {
                var c = Color.grey;
                if (WorldMaterials.All.TryGetValue(material, out var entry)) c = new Color(entry.Item1.X, entry.Item1.Y, entry.Item1.Z, 1f);
                _paletteTexture.SetPixel((int)material % PaletteSide, (int)material / PaletteSide, c);
            }

            _nextSlot = PaletteSize;
            _paletteTexture.Apply(false, false);
            _sceneryPalette = Mat(Color.white, _paletteTexture, 0f);
            return _sceneryPalette;
        }

        /// <summary>Where a palette slot is sampled (texel centre).</summary>
        private static Vector2 PaletteUV(int slot) => new Vector2(((slot % PaletteSide) + 0.5f) / PaletteSide, ((slot / PaletteSide) + 0.5f) / PaletteSide);

        /// <summary>The palette slot of a colour (5 bits a channel, so near colours share one); -1 when the palette is full.</summary>
        private int ColourSlot(Color32 c)
        {
            SceneryPaletteMaterial();
            int key = ((c.r >> 3) << 10) | ((c.g >> 3) << 5) | (c.b >> 3);
            if (_colourSlots.TryGetValue(key, out int slot)) return slot;
            if (_nextSlot >= PaletteSide * PaletteSide) return -1;
            slot = _nextSlot++;
            _colourSlots[key] = slot;
            _paletteTexture.SetPixel(slot % PaletteSide, slot / PaletteSide, new Color32((byte)(((c.r >> 3) << 3) | 4), (byte)(((c.g >> 3) << 3) | 4), (byte)(((c.b >> 3) << 3) | 4), 255));
            _paletteDirty = true;
            return slot;
        }

        /// <summary>New palette colours to the GPU (once after a batch of far meshes).</summary>
        private void ApplyPalette()
        {
            if (!_paletteDirty || _paletteTexture == null) return;
            _paletteDirty = false;
            _paletteTexture.Apply(false, false);
        }

        private readonly Dictionary<string, (Color32[] Pixels, int Size)> _readableTextures = new Dictionary<string, (Color32[], int)>();

        /// <summary>A Tripo texture's pixels at 256 × 256 (the textures are compressed and not readable themselves).</summary>
        private (Color32[] Pixels, int Size) TexturePixels(string stem)
        {
            if (_readableTextures.TryGetValue(stem, out var cached)) return cached;
            var texture = Resources.Load<Texture2D>("Surfaces/" + stem + "_diff");
            (Color32[], int) result = (null, 0);
            if (texture != null)
            {
                const int size = 256;
                var rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                Graphics.Blit(texture, rt);
                var previous = RenderTexture.active;
                RenderTexture.active = rt;
                var copy = new Texture2D(size, size, TextureFormat.RGBA32, false, false);
                copy.ReadPixels(new Rect(0, 0, size, size), 0, 0, false);
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(rt);
                result = (copy.GetPixels32(), size);
                Destroy(copy);
            }

            _readableTextures[stem] = result;
            return result;
        }

        private readonly Dictionary<(SceneryKind, int), (Vector3[] V, Vector3[] N, Vector2[] UV, int[] T)?> _farBuildings = new Dictionary<(SceneryKind, int), (Vector3[], Vector3[], Vector2[], int[])?>();

        /// <summary>
        /// A building's far version from its own (Blender/Tripo) model instead of the old coded one (owner, 29 Nov 2026:
        /// the coded far houses looked quite different): the middle-distance mesh, one flat colour per triangle taken
        /// from the model's texture at that triangle (or its material's colour), as palette texels. Model space; null
        /// for kinds without a baked model.
        /// </summary>
        private (Vector3[] V, Vector3[] N, Vector2[] UV, int[] T)? FarBuilding(SceneryKind kind, int variant)
        {
            if (_farBuildings.TryGetValue((kind, variant), out var cached)) return cached;
#if UNITY_EDITOR
            // Comparisons: an empty RenderShots/oldfar file keeps the coded far buildings.
            if (System.IO.File.Exists(System.IO.Path.Combine(System.IO.Directory.GetParent(Application.dataPath).FullName, "RenderShots", "oldfar"))) return null;
#endif
            (Vector3[], Vector3[], Vector2[], int[])? result = null;
            var parts = Landscape.IsBuilding(kind) ? BakedModels.Get(kind, variant, 1) ?? BakedModels.Get(kind, variant) : null;
            if (parts != null)
            {
                var v = new List<Vector3>();
                var n = new List<Vector3>();
                var uv = new List<Vector2>();
                foreach (var part in parts)
                {
                    var pixels = part.TextureStem != null && part.Uvs != null ? TexturePixels(part.TextureStem) : (null, 0);
                    int materialSlot = (int)part.Material;
                    for (int t = 0; t + 2 < part.Triangles.Length; t += 3)
                    {
                        int a = part.Triangles[t], b = part.Triangles[t + 1], c = part.Triangles[t + 2];
                        int slot = materialSlot;
                        if (pixels.Pixels != null)
                        {
                            var centre = (part.Uvs[a] + part.Uvs[b] + part.Uvs[c]) / 3f;
                            int px = Mathf.Clamp((int)((centre.x - Mathf.Floor(centre.x)) * pixels.Size), 0, pixels.Size - 1);
                            int py = Mathf.Clamp((int)((centre.y - Mathf.Floor(centre.y)) * pixels.Size), 0, pixels.Size - 1);
                            int s = ColourSlot(pixels.Pixels[(py * pixels.Size) + px]);
                            if (s >= 0) slot = s;
                        }

                        var normal = (part.Normals[a] + part.Normals[b] + part.Normals[c]).normalized;
                        var texel = PaletteUV(slot);
                        foreach (int i in new[] { a, b, c })
                        {
                            v.Add(part.Positions[i]);
                            n.Add(normal);
                            uv.Add(texel);
                        }
                    }
                }

                var tris = new int[v.Count];
                for (int i = 0; i < tris.Length; i++) tris[i] = i;
                result = (v.ToArray(), n.ToArray(), uv.ToArray(), tris);
            }

            ApplyPalette();
            _farBuildings[(kind, variant)] = result;
            return result;
        }

        private readonly Dictionary<(SceneryKind, int), (float Radius, float YMin, float YMax)?> _treeExtents = new Dictionary<(SceneryKind, int), (float, float, float)?>();

        /// <summary>The impostor picture's extent of a tree variant (from its full-detail model; null if it has none).</summary>
        private (float Radius, float YMin, float YMax)? TreeExtent(SceneryKind kind, int variant)
        {
            if (_treeExtents.TryGetValue((kind, variant), out var extent)) return extent;
            var mesh = Model(kind, variant, 0).Mesh;
            extent = mesh != null ? TreeImpostors.Extent(mesh) : ((float, float, float)?)null;
            _treeExtents[(kind, variant)] = extent;
            return extent;
        }

        /// <summary>
        /// Low-detail scenery of one chunk merged into one mesh: submesh 0 everything but the trees in one material (a
        /// colour palette), submesh 1 the trees as impostor quads (<see cref="TreeImpostors.FarMaterial"/>, when the
        /// device can; otherwise the trees join submesh 0 as before). Null if empty.
        /// </summary>
        private MeshRenderer BuildSceneryChunkMesh(Transform parent, List<SceneryItem> items)
        {
            // One mesh per chunk, one submesh per material.
            var parts = new Dictionary<WorldMaterial, (List<Vector3> V, List<Vector3> N, List<Vector2> UV, List<int> T)>();
            bool farTrees = TreeImpostors.FarAvailable;
            var quadFeet = new List<Vector3>();
            var quadCorners = new List<Vector2>();
            var quadData = new List<Vector2>();
            var quadUv = new List<Vector2>();
            var quadTris = new List<int>();
            var direct = (V: new List<Vector3>(), N: new List<Vector3>(), UV: new List<Vector2>(), T: new List<int>());
            float reach = 0f, height = 0f;
            foreach (var item in items)
            {
                if (farTrees && TreeImpostors.IsTree(item.Kind))
                {
                    int layer = TreeImpostors.FarLayer(item.Kind, item.Variant);
                    var extent = layer >= 0 ? TreeExtent(item.Kind, item.Variant) : null;
                    if (extent.HasValue)
                    {
                        if (!_impostorReady.Contains((item.Kind, item.Variant))) _impostorWanted.Add((item.Kind, item.Variant));
                        else TreeImpostors.FillFarLayer(item.Kind, item.Variant, _models.TryGetValue((item.Kind, item.Variant, 3), out var ready) && ready.Materials != null ? ready.Materials[0] : null);
                        var (radius, yMin, yMax) = extent.Value;
                        float s = item.Scale <= 0 ? 1f : item.Scale;
                        var foot = new Vector3(item.X, item.Y, item.Z);
                        var data = new Vector2(layer, item.RotationDeg * Mathf.Deg2Rad);
                        int o = quadFeet.Count;
                        for (int c = 0; c < 4; c++)
                        {
                            quadFeet.Add(foot);
                            quadData.Add(data);
                        }

                        quadCorners.Add(new Vector2(-radius * s, yMin * s));
                        quadCorners.Add(new Vector2(radius * s, yMin * s));
                        quadCorners.Add(new Vector2(radius * s, yMax * s));
                        quadCorners.Add(new Vector2(-radius * s, yMax * s));
                        quadUv.Add(new Vector2(0, 0));
                        quadUv.Add(new Vector2(1, 0));
                        quadUv.Add(new Vector2(1, 1));
                        quadUv.Add(new Vector2(0, 1));
                        quadTris.AddRange(new[] { o, o + 2, o + 1, o, o + 3, o + 2 });
                        reach = Mathf.Max(reach, radius * s);
                        height = Mathf.Max(height, yMax * s);
                        continue;
                    }
                }

                var m = ItemMatrix(item);
                // Buildings: their far version from their own model (flat colours from its texture).
                var farBuilding = FarBuilding(item.Kind, item.Variant);
                if (farBuilding.HasValue)
                {
                    var (fv, fn, fuv, ft) = farBuilding.Value;
                    int offset = direct.V.Count;
                    for (int i = 0; i < fv.Length; i++)
                    {
                        direct.V.Add(m.MultiplyPoint3x4(fv[i]));
                        direct.N.Add(m.MultiplyVector(fn[i]).normalized);
                    }

                    direct.UV.AddRange(fuv);
                    foreach (int t in ft) direct.T.Add(t + offset);
                    continue;
                }

                var model = SceneryModels.Get(item.Kind, item.Variant);
                foreach (var pair in model.Lod1)
                {
                    if (!parts.TryGetValue(pair.Key, out var p)) parts[pair.Key] = p = (new List<Vector3>(), new List<Vector3>(), new List<Vector2>(), new List<int>());
                    int offset = p.V.Count;
                    var normals = Normals(pair.Key, pair.Value);
                    float tile = SurfaceTextures.TileM(pair.Key);
                    for (int i = 0; i < pair.Value.Vertices.Count; i++)
                    {
                        var v = pair.Value.Vertices[i];
                        var local = new Vector3(v.X, v.Y, v.Z);
                        var normal = new Vector3(normals[i].X, normals[i].Y, normals[i].Z);
                        p.V.Add(m.MultiplyPoint3x4(local));
                        p.N.Add(m.MultiplyVector(normal).normalized);
                        p.UV.Add(SurfaceTextures.UV(local, normal, tile)); // in model space, as in the near models
                    }

                    foreach (int t in pair.Value.Triangles) p.T.Add(t + offset);
                }
            }

            if (parts.Count == 0 && quadFeet.Count == 0 && direct.V.Count == 0) return null;
            // These chunks are only seen beyond NearChunkRadius (380 m): one submesh, each material as its average
            // colour from a palette (one draw call per chunk instead of one per material; the phone drew ~800 here).
            var mesh = new Mesh { name = "Scenery", indexFormat = IndexFormat.UInt32 };
            var vertices = new List<Vector3>();
            var allNormals = new List<Vector3>();
            var allUvs = new List<Vector2>();
            var tris = new List<int>();
            foreach (var pair in parts)
            {
                int offset = vertices.Count;
                vertices.AddRange(pair.Value.V);
                allNormals.AddRange(pair.Value.N);
                var texel = PaletteUV((int)pair.Key);
                for (int i = 0; i < pair.Value.V.Count; i++) allUvs.Add(texel);
                foreach (int t in pair.Value.T) tris.Add(t + offset);
            }

            {
                int offset = vertices.Count;
                vertices.AddRange(direct.V);
                allNormals.AddRange(direct.N);
                allUvs.AddRange(direct.UV);
                foreach (int t in direct.T) tris.Add(t + offset);
            }

            // Every vertex carries the same channels (the block merge needs them): the palette part no impostor data.
            int paletteCount = vertices.Count;
            var data1 = new List<Vector2>(new Vector2[paletteCount]);
            var data2 = new List<Vector2>(new Vector2[paletteCount]);
            vertices.AddRange(quadFeet);
            for (int i = 0; i < quadFeet.Count; i++) allNormals.Add(Vector3.up);
            allUvs.AddRange(quadCorners);
            data1.AddRange(quadData);
            data2.AddRange(quadUv);
            for (int i = 0; i < quadTris.Count; i++) quadTris[i] += paletteCount;

            var materials = new List<Material> { SceneryPaletteMaterial() };
            mesh.SetVertices(vertices);
            mesh.SetNormals(allNormals);
            mesh.SetUVs(0, allUvs);
            mesh.SetUVs(1, data1);
            mesh.SetUVs(2, data2);
            mesh.subMeshCount = quadTris.Count > 0 ? 2 : 1;
            mesh.SetTriangles(tris, 0);
            if (quadTris.Count > 0)
            {
                mesh.SetTriangles(quadTris, 1);
                materials.Add(TreeImpostors.FarMaterial);
            }

            mesh.RecalculateBounds();
            if (quadTris.Count > 0)
            {
                // The quads rise and turn in the shader: room for them in the bounds.
                var bounds = mesh.bounds;
                bounds.Encapsulate(bounds.max + new Vector3(reach, height, reach));
                bounds.Encapsulate(bounds.min - new Vector3(reach, 0f, reach));
                mesh.bounds = bounds;
            }

            var go = new GameObject("Scenery") { layer = FarSceneryLayer };
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = materials.ToArray();
            // Only seen beyond 380 m, well past the shadow distance: no shadow.
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            return renderer;
        }

        // ------------------------------------------------------------------ render-shot line-up

        /// <summary>
        /// Render-shot tooling: one model at each of its detail levels side by side from <paramref name="origin"/> along
        /// +x – the close-up model (level 0: Blender/Tripo where there is one), the middle distance (level 2), the coded
        /// far model (level 1) and the merged far-scenery version (palette colours, beyond 380 m). Destroy when done.
        /// </summary>
        internal GameObject Lineup(SceneryKind kind, int variant, Vector3 origin)
        {
            var root = new GameObject($"Lineup {kind} {variant}");
            float x = 0f;
            foreach (int lod in new[] { 0, 2, 1 })
            {
                var (mesh, materials) = Model(kind, variant, lod);
                if (mesh == null) continue;
                float width = Mathf.Max(mesh.bounds.size.x, mesh.bounds.size.z);
                var go = new GameObject($"LOD{lod}");
                go.transform.SetParent(root.transform, false);
                // Along -x: seen from the front (+z) the levels then read from left to right.
                go.transform.position = origin + new Vector3(-(x + (width / 2)) - mesh.bounds.center.x, 0f, -mesh.bounds.center.z);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                go.AddComponent<MeshRenderer>().sharedMaterials = materials;
                x += width + 3f;
            }

            var model = SceneryModels.Get(kind, variant);
            float farWidth = 10f;
            foreach (var pair in model.Lod1)
            {
                foreach (var v in pair.Value.Vertices) farWidth = Mathf.Max(farWidth, Mathf.Abs(v.X) * 2f, Mathf.Abs(v.Z) * 2f);
            }

            var item = new SceneryItem { Kind = kind, Variant = variant, X = origin.x - x - (farWidth / 2), Y = origin.y, Z = origin.z, Scale = 1 };
            var far = BuildSceneryChunkMesh(root.transform, new List<SceneryItem> { item });
            if (far != null) far.gameObject.layer = 0; // the far-scenery layer is culled close to the camera
            return root;
        }

        // ------------------------------------------------------------------ contact shade

        /// <summary>
        /// Soft shade on the ground round the foot of houses (a little beyond their walls) and under trees, so they stand
        /// in the ground instead of sitting hard on the grass (overhaul, "polish": contact shadows, 28 Nov 2026). One
        /// flat quad each, multiplied onto the ground (<c>Shaders/FreeVeloGroundShade.shader</c>), drawn instanced
        /// within <see cref="ShadeRange"/>.
        /// </summary>
        private static float ShadeRange => FreeVelo.App.AppSettings.Lite ? 70f : 120f;

        private Mesh _shadeQuad;
        private Material _shadeHouse, _shadeTree;
        private bool _shadeTried;
        private readonly List<Matrix4x4> _shadeHouses = new List<Matrix4x4>(), _shadeTrees = new List<Matrix4x4>();

        private bool ShadeReady()
        {
            if (_shadeTried) return _shadeQuad != null;
            _shadeTried = true;
            var template = Resources.Load<Material>("FreeVeloGroundShade");
            if (template == null || !template.shader.isSupported) return false;
            _shadeQuad = new Mesh { name = "Shade" };
            _shadeQuad.SetVertices(new[] { new Vector3(-0.5f, 0, -0.5f), new Vector3(0.5f, 0, -0.5f), new Vector3(0.5f, 0, 0.5f), new Vector3(-0.5f, 0, 0.5f) });
            _shadeQuad.SetUVs(0, new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) });
            _shadeQuad.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
            _shadeQuad.RecalculateBounds();
            _shadeHouse = new Material(template) { name = "Shade houses", enableInstancing = true };
            _shadeHouse.SetTexture("_BaseMap", ShadeTexture(false));
            _shadeHouse.SetFloat("_Strength", 0.55f);
            _shadeTree = new Material(template) { name = "Shade trees", enableInstancing = true };
            _shadeTree.SetTexture("_BaseMap", ShadeTexture(true));
            _shadeTree.SetFloat("_Strength", 0.5f);
            return true;
        }

        /// <summary>Round (trees) or rounded-square (houses: full under the house, fading over the outer 30 %).</summary>
        private static Texture2D ShadeTexture(bool round)
        {
            const int size = 64;
            var t = new Texture2D(size, size, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, name = round ? "ShadeRound" : "ShadeSquare" };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float u = (((x + 0.5f) / size) * 2f) - 1f, v = (((y + 0.5f) / size) * 2f) - 1f;
                    // GLSL-style smoothstep (Unity's Mathf.SmoothStep interpolates between two values instead).
                    static float Edge(float e0, float e1, float t)
                    {
                        t = Mathf.Clamp01((t - e0) / (e1 - e0));
                        return t * t * (3f - (2f * t));
                    }

                    float a = round
                        ? Mathf.Pow(1f - Edge(0.05f, 1f, Mathf.Sqrt((u * u) + (v * v))), 1.4f)
                        : (1f - Edge(0.6f, 1f, Mathf.Abs(u))) * (1f - Edge(0.6f, 1f, Mathf.Abs(v)));
                    pixels[(y * size) + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Clamp01(a) * 255f));
                }
            }

            t.SetPixels32(pixels);
            t.Apply(true, true);
            return t;
        }

        /// <summary>The shade quad of each item of a chunk (zero for items without one), made once.</summary>
        private Matrix4x4[] ChunkShades(SceneryChunkData chunk)
        {
            var shades = new Matrix4x4[chunk.Items.Count];
            for (int i = 0; i < chunk.Items.Count; i++)
            {
                var item = chunk.Items[i];
                if (Landscape.IsBuilding(item.Kind))
                {
                    var mesh = Model(item.Kind, item.Variant, 0).Mesh;
                    if (mesh == null) continue;
                    var b = mesh.bounds;
                    // The walls' outline plus 1.8 m all round, just above the drawn ground at the house (its pad).
                    var m = ItemMatrix(item) * Matrix4x4.Translate(new Vector3(b.center.x, 0f, b.center.z));
                    var at = m.MultiplyPoint3x4(Vector3.zero);
                    at.y = (float)_terrain.SurfaceHeight(at.x, at.z) + 0.08f;
                    m.SetColumn(3, new Vector4(at.x, at.y, at.z, 1f));
                    shades[i] = m * Matrix4x4.Scale(new Vector3(b.size.x + 3.6f, 1f, b.size.z + 3.6f));
                }
                else if (TreeImpostors.IsTree(item.Kind))
                {
                    var extent = TreeExtent(item.Kind, item.Variant);
                    if (!extent.HasValue) continue;
                    float s = item.Scale <= 0 ? 1f : item.Scale;
                    float r = Mathf.Clamp(extent.Value.Radius * 0.6f, 1.5f, 4.5f) * s;
                    // Along the slope: the ground's normal from its heights a metre round the foot.
                    float hx = (float)(_terrain.Height(item.X + 1, item.Z) - _terrain.Height(item.X - 1, item.Z));
                    float hz = (float)(_terrain.Height(item.X, item.Z + 1) - _terrain.Height(item.X, item.Z - 1));
                    var normal = new Vector3(-hx, 2f, -hz).normalized;
                    float y = (float)_terrain.SurfaceHeight(item.X, item.Z) + 0.08f; // the ground as drawn
                    shades[i] = Matrix4x4.TRS(new Vector3(item.X, y, item.Z), Quaternion.FromToRotation(Vector3.up, normal), new Vector3(2f * r, 1f, 2f * r));
                }
            }

            return shades;
        }

        private void DrawShades()
        {
            if (!ShadeReady()) return;
            void Draw(List<Matrix4x4> list, Material material)
            {
                for (int start = 0; start < list.Count; start += _batch.Length)
                {
                    int count = Mathf.Min(_batch.Length, list.Count - start);
                    list.CopyTo(start, _batch, 0, count);
                    Graphics.DrawMeshInstanced(_shadeQuad, 0, material, _batch, count, null, ShadowCastingMode.Off, false);
                }
            }

            Draw(_shadeHouses, _shadeHouse);
            Draw(_shadeTrees, _shadeTree);
            ShadesDrawn = _shadeHouses.Count + _shadeTrees.Count;
        }

        /// <summary>Contact-shade quads drawn in the last frame (render-shot breakdown).</summary>
        public static int ShadesDrawn;

        /// <summary>
        /// Close to the camera, the static chunks are hidden and their items drawn one by one: full detail within
        /// <see cref="DetailRadius"/>, low detail beyond (GPU instancing, a few draw calls per model).
        /// </summary>
        private void LateUpdate()
        {
            using (FreeVelo.App.PerfTimes.Measure("scenery")) Tick();
        }

        private void Tick()
        {
            if (_root == null) return;
            var cam = Camera.main;
            if (cam == null) return;
            var eye = cam.transform.position;
            using (FreeVelo.App.PerfTimes.Measure("streaming")) StreamMountain(eye);

            // The instance lists are rebuilt when the camera has moved 5 m or turned 6°: only chunks in view (a frustum
            // a little wider than the camera's, so turning does not show gaps before the next rebuild) are drawn, plus,
            // shadow only, those within the shadow distance behind or beside the view. Everything else is skipped
            // (before: every chunk within 380 m all round, and every model cast shadows to 300 m).
            // One tree impostor baked per frame when wanted (a few ms each); the trees use their middle model until then.
            if (_impostorWanted.Count > 0)
            {
                using (FreeVelo.App.PerfTimes.Measure("impostors")) BakeOneImpostor();
                _lastInstanceUpdate = new Vector3(float.MaxValue, 0, 0);
            }

            if (ShotTreeDetail != _lastTreeDetail)
            {
                _lastTreeDetail = ShotTreeDetail;
                _lastInstanceUpdate = new Vector3(float.MaxValue, 0, 0);
            }

            var forward = cam.transform.forward;
            float yaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
            if ((eye - _lastInstanceUpdate).sqrMagnitude > 25f || Mathf.Abs(Mathf.DeltaAngle(yaw, _lastInstanceYaw)) > 6f)
            {
                _lastInstanceUpdate = eye;
                _lastInstanceYaw = yaw;
                RebuildInstances(cam, eye);
            }

            int drawn = 0, calls = 0;
            long triangles = 0;
            foreach (var pair in _instances)
            {
                if (pair.Value.Count == 0) continue;
                var (mesh, materials) = Model(pair.Key.Kind, pair.Key.Variant, pair.Key.Lod);
                if (mesh == null) continue;
                var shadows = (ShadowCastingMode)pair.Key.Shadows;
                for (int start = 0; start < pair.Value.Count; start += _batch.Length)
                {
                    int count = Mathf.Min(_batch.Length, pair.Value.Count - start);
                    pair.Value.CopyTo(start, _batch, 0, count);
                    for (int s = 0; s < materials.Length; s++) Graphics.DrawMeshInstanced(mesh, s, materials[s], _batch, count, null, shadows, shadows != ShadowCastingMode.ShadowsOnly);
                    calls += materials.Length;
                }

                drawn += pair.Value.Count;
                if (pair.Key.Shadows != (int)ShadowCastingMode.ShadowsOnly) triangles += pair.Value.Count * TriangleCount(mesh);
            }

            DrawShades();
            InstancesDrawn = drawn;
            InstanceDrawCalls = calls;
            InstanceTriangles = triangles;
        }

        /// <summary>Scenery instances drawn and their draw calls in the last frame (for the performance log).</summary>
        public static int InstancesDrawn, InstanceDrawCalls;

        /// <summary>Triangles of the visible scenery instances in the last frame (shadow passes not counted).</summary>
        public static long InstanceTriangles;

        private readonly Dictionary<Mesh, long> _triangleCounts = new Dictionary<Mesh, long>();

        private long TriangleCount(Mesh mesh)
        {
            if (_triangleCounts.TryGetValue(mesh, out var n)) return n;
            for (int s = 0; s < mesh.subMeshCount; s++) n += mesh.GetIndexCount(s) / 3;
            _triangleCounts[mesh] = n;
            return n;
        }

        private readonly HashSet<(SceneryKind, int)> _impostorReady = new HashSet<(SceneryKind, int)>();
        private readonly HashSet<(SceneryKind, int)> _impostorWanted = new HashSet<(SceneryKind, int)>();

        /// <summary>Total time spent baking impostors (for the render-shot breakdown).</summary>
        public static double ImpostorBakeMs;

        private void BakeOneImpostor()
        {
            (SceneryKind Kind, int Variant) key = default;
            foreach (var k in _impostorWanted)
            {
                key = k;
                break;
            }

            _impostorWanted.Remove(key);
            if (_impostorReady.Contains(key)) return;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var (mesh, materials) = Model(key.Kind, key.Variant, 0);
            if (mesh != null)
            {
                var (quad, material) = TreeImpostors.Bake(mesh, materials, $"{key.Kind} {key.Variant}");
                _models[(key.Kind, key.Variant, 3)] = (quad, new[] { material });
                TreeImpostors.FillFarLayer(key.Kind, key.Variant, material); // the far trees of this variant appear
            }
            else
            {
                _models[(key.Kind, key.Variant, 3)] = (null, null);
            }

            _impostorReady.Add(key);
            ImpostorBakeMs += clock.Elapsed.TotalMilliseconds;
        }

        private float _lastInstanceYaw;
        private readonly Plane[] _frustum = new Plane[6];
        private readonly Dictionary<(SceneryKind, int), (bool Baked, float Range)> _bakedInfo = new Dictionary<(SceneryKind, int), (bool, float)>();

        private void RebuildInstances(Camera cam, Vector3 eye)
        {
            foreach (var list in _instances.Values) list.Clear();
            var projection = Matrix4x4.Perspective(Mathf.Min(170f, cam.fieldOfView + 25f), cam.aspect, cam.nearClipPlane, NearChunkRadius + 100f);
            GeometryUtility.CalculateFrustumPlanes(projection * cam.worldToCameraMatrix, _frustum);
            float shadowRange = ShadowDistance() + 15f, shadow2 = shadowRange * shadowRange;
            const float halfDiagonal = SceneryChunk * 0.75f;
            // Low quality: every switch to a simpler model comes sooner (see LiteDistance).
            float reach = FreeVelo.App.AppSettings.Lite ? LiteDistance : 1f;
            float detail2 = DetailRadius * reach * DetailRadius * reach;
            bool impostors = TreeImpostors.Available;
            float treeFull = ShotTreeDetail ?? (FreeVelo.App.AppSettings.Lite ? LiteTreeDetailRadius : TreeDetailRadius); // full detail up to here, impostors beyond
            _shadeHouses.Clear();
            _shadeTrees.Clear();
            float shade2 = ShadeRange * ShadeRange;
            UpdateSceneryBlocks(eye);
            foreach (var chunk in _chunks)
            {
                var flat = new Vector2(chunk.Center.x - eye.x, chunk.Center.z - eye.z);
                bool near = flat.magnitude < NearChunkRadius;
                // far: its own mesh, unless its block is drawn merged
                if (chunk.FarRenderer != null) chunk.FarRenderer.enabled = !near && (chunk.Block == null || !chunk.Block.Active);
                if (!near) continue;
                chunk.Prepare();
                bool inView = GeometryUtility.TestPlanesAABB(_frustum, chunk.Bounds);
                if (!inView && flat.magnitude > shadowRange + halfDiagonal) continue;
                for (int i = 0; i < chunk.Items.Count; i++)
                {
                    var item = chunk.Items[i];
                    float dx = item.X - eye.x, dz = item.Z - eye.z, d2 = (dx * dx) + (dz * dz);
                    bool shadow = d2 < shadow2;
                    if (!inView && !shadow) continue;
                    if (inView && d2 < shade2)
                    {
                        chunk.Shades ??= ChunkShades(chunk);
                        var shade = chunk.Shades[i];
                        if (shade.m33 != 0f) (Landscape.IsBuilding(item.Kind) ? _shadeHouses : _shadeTrees).Add(shade);
                    }

                    // Close: the Blender model where there is one. With a baked middle-distance version (trees) the
                    // switch is at TreeDetailRadius; small props are shown all the way to DetailRadius; big ones like
                    // houses switch to the coded model at BakedRadius. Beyond DetailRadius, low detail.
                    var (baked, bakedRange) = BakedInfo(item.Kind, item.Variant);
                    // Trees keep their full-detail range on low too (owner, 25 Nov 2026: the switch at 78 m looked bad).
                    float bakedReach = bakedRange >= TreeDetailRadius ? (impostors && TreeImpostors.IsTree(item.Kind) ? treeFull : bakedRange) : bakedRange * reach;
                    int lod = d2 >= detail2 ? 1
                        : baked && d2 < bakedReach * bakedReach ? 0
                        : 2;
                    // Trees beyond their full-detail range: the impostor (level 3) once it is baked; no shadow there.
                    if (impostors && d2 >= treeFull * treeFull && TreeImpostors.IsTree(item.Kind))
                    {
                        if (_impostorReady.Contains((item.Kind, item.Variant)))
                        {
                            if (!inView) continue;
                            lod = 3;
                        }
                        else
                        {
                            _impostorWanted.Add((item.Kind, item.Variant));
                        }
                    }

                    var mode = !inView ? ShadowCastingMode.ShadowsOnly : shadow && lod != 1 && lod != 3 ? ShadowCastingMode.On : ShadowCastingMode.Off;
                    var key = (item.Kind, item.Variant, lod, (int)mode);
                    if (!_instances.TryGetValue(key, out var list)) _instances[key] = list = new List<Matrix4x4>();
                    list.Add(chunk.Matrices[i]);
                }
            }
        }

        private (bool Baked, float Range) BakedInfo(SceneryKind kind, int variant)
        {
            if (_bakedInfo.TryGetValue((kind, variant), out var info)) return info;
            var baked = BakedModels.Get(kind, variant);
            bool bakedMiddle = BakedModels.Get(kind, variant, 1) != null;
            float range = bakedMiddle ? TreeDetailRadius : BakedModels.Triangles(baked) <= SmallBakedTriangles ? DetailRadius : BakedRadius;
            info = (baked != null, range);
            _bakedInfo[(kind, variant)] = info;
            return info;
        }

        /// <summary>The render pipeline's shadow distance (scenery farther away casts no shadow).</summary>
        private static float ShadowDistance() =>
            GraphicsSettings.currentRenderPipeline is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset urp ? urp.shadowDistance : QualitySettings.shadowDistance;

        /// <summary>The close-up mesh of a scenery model, in its local space (for <see cref="ChimneySmoke"/>).</summary>
        internal Mesh SceneryMesh(SceneryKind kind, int variant) => Model(kind, variant, 0).Mesh;

        /// <summary>Where an item stands (local to world).</summary>
        internal static Matrix4x4 PlacementMatrix(SceneryItem item) => ItemMatrix(item);

        private static Matrix4x4 ItemMatrix(SceneryItem item)
        {
            var m = Matrix4x4.TRS(new Vector3(item.X, item.Y, item.Z), Quaternion.Euler(0, item.RotationDeg, 0), Vector3.one * item.Scale);
            if (item.Slope == 0) return m;

            // Pieces that follow the ground (fences): sheared along their length, y += slope * x, posts stay upright.
            var shear = Matrix4x4.identity;
            shear.m10 = item.Slope;
            return m * shear;
        }

        /// <summary>
        /// Low quality shortens the detail distances to this share (houses 42 m instead of 70, low detail from 180 m
        /// instead of 300; trees keep their 130 m, the owner found 78 m too visible; the LODGroups of mountain, ground and rails get the same through
        /// QualitySettings.lodBias). The OnePlus Nord 2 drew 1.9 million triangles on low, almost as many as high.
        /// </summary>
        internal const float LiteDistance = 0.6f;

        /// <summary>Close range of the Blender-built models (<see cref="BakedModels"/>); the coded model takes over beyond.</summary>
        private const float BakedRadius = 70f;

        /// <summary>
        /// Models with a baked middle-distance version (trees) stay in full detail up to here (owner's request, 18 November
        /// 2026: the switch at 70 m was too visible). Measured: the larches at the worst forest point cost about
        /// 220,000 triangles all round at 130 m (135,000 at 70 m), before culling what is out of view.
        /// </summary>
        private const float TreeDetailRadius = 130f;

        /// <summary>
        /// Low quality: trees in full detail only to here, impostors beyond (owner, 28 Nov 2026: the forest at km 1.1 of the
        /// Alm round needed 33–36 ms of GPU time on the OnePlus; at 90 m the scenery has half the triangles and looks the
        /// same). High keeps <see cref="TreeDetailRadius"/>.
        /// </summary>
        private const float LiteTreeDetailRadius = 90f;

        /// <summary>Render-shot tooling: the trees' full-detail range instead of <see cref="TreeDetailRadius"/>.</summary>
        public static float? ShotTreeDetail;

        private float? _lastTreeDetail;

        /// <summary>
        /// Baked models up to this size are cheap enough to be shown all the way to <see cref="DetailRadius"/> (no jump to
        /// a differently shaped coded model at <see cref="BakedRadius"/>).
        /// </summary>
        private const int SmallBakedTriangles = 4000;

        /// <summary>
        /// The instanced mesh of a model: <paramref name="lod"/> 0 = the Blender-built model, 2 = the middle distance
        /// (baked "_lod1" version where there is one, else the coded near model), 1 = the coded far model.
        /// </summary>
        private (Mesh Mesh, Material[] Materials) Model(SceneryKind kind, int variant, int lod)
        {
            var key = (kind, variant, lod);
            if (_models.TryGetValue(key, out var cached)) return cached;

            // The far level of a building: its own model's far version in the palette (as in the far scenery chunks).
            if (lod == 1 && FarBuilding(kind, variant) is { } far)
            {
                var farMesh = new Mesh { name = $"{kind} {variant} far", indexFormat = far.V.Length > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
                farMesh.SetVertices(far.V);
                farMesh.SetNormals(far.N);
                farMesh.SetUVs(0, far.UV);
                farMesh.SetTriangles(far.T, 0);
                farMesh.RecalculateBounds();
                var farResult = (farMesh, new[] { SceneryPaletteMaterial() });
                _models[key] = farResult;
                return farResult;
            }

            // Collect (material, positions, normals, triangles) from the baked or the coded model.
            var source = new List<(WorldMaterial Material, Vector3[] Positions, Vector3[] Normals, int[] Triangles, Vector2[] Uvs, string Texture)>();
            // lod 0: the close-up baked model; lod 2: a baked middle-distance version if there is one, else coded.
            var baked = lod == 0 ? BakedModels.Get(kind, variant) : lod == 2 ? BakedModels.Get(kind, variant, 1) : null;
            if (baked != null)
            {
                foreach (var part in baked) source.Add((part.Material, part.Positions, part.Normals, part.Triangles, part.Uvs, part.TextureStem));
            }
            else
            {
                var model = SceneryModels.Get(kind, variant);
                foreach (var pair in lod == 1 ? model.Lod1 : model.Lod0)
                {
                    var n = Normals(pair.Key, pair.Value);
                    var positions = new Vector3[pair.Value.Vertices.Count];
                    var normalsOut = new Vector3[positions.Length];
                    for (int i = 0; i < positions.Length; i++)
                    {
                        var v = pair.Value.Vertices[i];
                        positions[i] = new Vector3(v.X, v.Y, v.Z);
                        normalsOut[i] = new Vector3(n[i].X, n[i].Y, n[i].Z);
                    }

                    source.Add((pair.Key, positions, normalsOut, pair.Value.Triangles.ToArray(), null, null));
                }
            }

            if (source.Count == 0)
            {
                _models[key] = (null, null);
                return (null, null);
            }

            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var materials = new List<Material>();
            var submeshes = new List<List<int>>();
            foreach (var part in source)
            {
                int offset = vertices.Count;
                float tile = SurfaceTextures.TileM(part.Material);
                for (int i = 0; i < part.Positions.Length; i++)
                {
                    vertices.Add(part.Positions[i]);
                    normals.Add(part.Normals[i]);
                    uvs.Add(part.Uvs != null ? part.Uvs[i] : SurfaceTextures.UV(part.Positions[i], part.Normals[i], tile));
                }

                var tris = new List<int>(part.Triangles.Length);
                foreach (int t in part.Triangles) tris.Add(t + offset);
                submeshes.Add(tris);
                materials.Add(part.Texture != null ? OwnTextureMat(part.Texture) : Mat(part.Material, IsFoliage(part.Material)));
            }

            var mesh = new Mesh { name = $"{kind} {variant} LOD{lod}", indexFormat = vertices.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.subMeshCount = submeshes.Count;
            for (int s = 0; s < submeshes.Count; s++) mesh.SetTriangles(submeshes[s], s);
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            var result = (mesh, materials.ToArray());
            _models[key] = result;
            return result;
        }

        private readonly Dictionary<CoreMesh, Num.Vector3[]> _normals = new Dictionary<CoreMesh, Num.Vector3[]>();

        /// <summary>Soft normals for foliage and stones, crisper ones for trunks and buildings (cached per mesh).</summary>
        private Num.Vector3[] Normals(WorldMaterial material, CoreMesh mesh)
        {
            if (_normals.TryGetValue(mesh, out var n)) return n;
            bool soft = material is WorldMaterial.SpruceNeedles or WorldMaterial.SpruceNeedlesDark or WorldMaterial.PineNeedles
                or WorldMaterial.LeavesDark or WorldMaterial.LeavesMid or WorldMaterial.LeavesLight or WorldMaterial.BirchLeaves
                or WorldMaterial.PoplarLeaves or WorldMaterial.Bush or WorldMaterial.BushFlowering or WorldMaterial.Rock;
            n = mesh.ComputeNormals(soft ? 85f : 35f);
            _normals[mesh] = n;
            return n;
        }

        // ------------------------------------------------------------------ horizon

        private void BuildMountains()
        {
            const int segments = 120;
            var center = new Vector2((float)(_terrain.MinX + _terrain.MaxX) / 2, (float)(_terrain.MinZ + _terrain.MaxZ) / 2);
            float inner = (float)System.Math.Max(_terrain.MaxX - _terrain.MinX, _terrain.MaxZ - _terrain.MinZ) * 0.72f;
            float outer = inner + 900f;
            float baseY = (float)_terrain.Height(center.x, center.y) - 25f;
            var mesh = new Strips();
            mesh.Begin();

            // No ring where the real mountain stands (its own terrain is there)
            var mountain = _terrain.Mountain;
            bool Hidden(int i)
            {
                if (mountain == null) return false;
                float a = i * Mathf.PI * 2f / segments;
                for (float r = inner; r <= outer; r += 150f)
                {
                    float x = center.x + (Mathf.Cos(a) * r), z = center.y + (Mathf.Sin(a) * r);
                    if (mountain.Contains(x, z) && mountain.RoadDistance(x, z) < 2400) return true;
                }

                return false;
            }

            for (int i = 0; i <= segments; i++)
            {
                float a = i * Mathf.PI * 2f / segments;
                var dir = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
                float ridge = 90f + (Mathf.PerlinNoise(i * 0.18f, 3.3f) * 260f) + (Mathf.PerlinNoise(i * 0.7f, 9.1f) * 60f);
                var c = new Vector3(center.x, baseY, center.y);
                bool connect = i < segments && !Hidden(i) && !Hidden(i + 1);
                mesh.Ring(c + (dir * inner), c + (dir * (inner + 450f)) + (Vector3.up * ridge), c + (dir * outer) + (Vector3.up * (ridge * 0.4f)), connect);
            }

            CreateMesh("Mountains", mesh.ToMesh("Mountains"), Mat(new Color(0.42f, 0.5f, 0.45f), null, 0f), false);
        }

        // ------------------------------------------------------------------ helpers

        public static GameObject Primitive(PrimitiveType type, Transform parent, Vector3 localPos, Vector3 scale, Material material)
        {
            var go = GameObject.CreatePrimitive(type);
            Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = scale;
            go.GetComponent<MeshRenderer>().sharedMaterial = material;
            return go;
        }

        private void CreateMesh(string name, Mesh mesh, Material material, bool shadows)
        {
            if (mesh == null || mesh.vertexCount == 0) return;
            AddRenderer(_root.transform, name, mesh, material, shadows);
        }

        private static MeshRenderer AddRenderer(Transform parent, string name, Mesh mesh, Material material, bool shadows)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            renderer.receiveShadows = true;
            return renderer;
        }

        /// <summary>Strip meshes (roads, shoulders, water, markings), fans and the mountain ring.</summary>
        private sealed class Strips
        {
            private readonly List<Vector3> _v = new List<Vector3>();
            private readonly List<Vector2> _uv = new List<Vector2>();
            private readonly List<int> _t = new List<int>();
            private int _last = -1;
            private int _lastSecond = -1;

            /// <summary>Starts a new strip (no connection to the previous vertices).</summary>
            public void Begin()
            {
                _last = -1;
                _lastSecond = -1;
            }

            /// <summary>Adds a left/right pair, connected to the previous pair of this strip.</summary>
            public void Add(Vector3 left, Vector3 right, float v) => _last = Pair(left, right, v, _last);

            /// <summary>A second, parallel strip (e.g. the right shoulder) in the same pass.</summary>
            public void AddSecond(Vector3 left, Vector3 right, float v) => _lastSecond = Pair(left, right, v, _lastSecond);

            private int Pair(Vector3 left, Vector3 right, float v, int previous)
            {
                int a = _v.Count;
                _v.Add(left);
                _v.Add(right);
                _uv.Add(new Vector2(0, v));
                _uv.Add(new Vector2(1, v));
                if (previous >= 0) QuadIndices(previous, previous + 1, a, a + 1);
                return a;
            }

            public void Quad(Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1)
            {
                int a = _v.Count;
                _v.Add(a0);
                _v.Add(a1);
                _v.Add(b0);
                _v.Add(b1);
                for (int i = 0; i < 4; i++) _uv.Add(Vector2.zero);
                QuadIndices(a, a + 1, a + 2, a + 3);
            }

            /// <summary>Flat polygon around a centre (lakes, junction pads); faces up.</summary>
            public void Fan(Vector3 center, Vector3[] rim)
            {
                int c = _v.Count;
                _v.Add(center);
                _uv.Add(new Vector2(center.x / 6.5f, center.z / 6.5f));
                foreach (var p in rim)
                {
                    _v.Add(p);
                    _uv.Add(new Vector2(p.x / 6.5f, p.z / 6.5f));
                }

                for (int i = 0; i < rim.Length; i++)
                {
                    int a = c + 1 + i, b = c + 1 + ((i + 1) % rim.Length);
                    // Up-facing whatever the rim direction: the same winding as the road strips (front face when
                    // Cross(v1 − v0, v2 − v0) points up). The other way round, pads and lakes were culled as back faces.
                    var n = Vector3.Cross(_v[a] - _v[c], _v[b] - _v[c]);
                    if (n.y > 0) _t.AddRange(new[] { c, a, b });
                    else _t.AddRange(new[] { c, b, a });
                }
            }

            public void Disc(Vector3 center, float radius, int segments)
            {
                var rim = new Vector3[segments];
                for (int i = 0; i < segments; i++)
                {
                    float a = i * Mathf.PI * 2 / segments;
                    rim[i] = center + new Vector3(Mathf.Cos(a) * radius, 0, Mathf.Sin(a) * radius);
                }

                Fan(center, rim);
            }

            /// <summary>Mountain ring: foot, ridge and back per angle, facing the inside.</summary>
            public void Ring(Vector3 foot, Vector3 ridge, Vector3 back, bool connect)
            {
                int a = _v.Count;
                _v.Add(foot);
                _v.Add(ridge);
                _v.Add(back);
                for (int i = 0; i < 3; i++) _uv.Add(Vector2.zero);
                if (!connect) return;
                for (int k = 0; k < 2; k++)
                {
                    int p0 = a + k, p1 = a + k + 1, q0 = a + 3 + k, q1 = a + 4 + k;
                    _t.AddRange(new[] { p0, q0, p1, q0, q1, p1 });
                }
            }

            public Mesh ToMesh(string name)
            {
                if (_v.Count == 0) return null;
                var mesh = new Mesh { name = name, indexFormat = _v.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
                mesh.SetVertices(_v);
                mesh.SetUVs(0, _uv);
                mesh.SetTriangles(_t, 0);
                mesh.RecalculateNormals();
                mesh.RecalculateTangents();
                mesh.RecalculateBounds();
                return mesh;
            }

            // Pair (left a, right b) followed by pair (left c, right d): clockwise from above.
            private void QuadIndices(int a, int b, int c, int d)
            {
                _t.Add(a);
                _t.Add(c);
                _t.Add(b);
                _t.Add(b);
                _t.Add(c);
                _t.Add(d);
            }

            /// <summary>A strip that can be interrupted (edge lines stop at junctions).</summary>
            public sealed class Run
            {
                private readonly Strips _owner;
                private int _last = -1;

                public Run(Strips owner) => _owner = owner;

                public void Add(Vector3 left, Vector3 right) => _last = _owner.Pair(left, right, 0, _last);

                public void Break() => _last = -1;
            }
        }
    }
}
