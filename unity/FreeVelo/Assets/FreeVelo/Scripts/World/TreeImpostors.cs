using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace FreeVelo.World
{
    /// <summary>
    /// Impostors for trees beyond <c>WorldBuilder.TreeDetailRadius</c>: the full-detail tree is rendered once (at
    /// run time, when a variant is first needed) from <see cref="Frames"/> sides into a small atlas – albedo and
    /// object-space normals – and drawn as one upright quad that turns towards the camera
    /// (<c>Shaders/FreeVeloImpostor.shader</c>). Two triangles instead of the middle model's hundreds to thousands.
    /// </summary>
    internal static class TreeImpostors
    {
        public const int Frames = 8;
        private const int CellW = 128, CellH = 256;

        private static Material _template, _bakeTemplate;
        private static bool _loaded;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _template = _bakeTemplate = null;
            _loaded = false;
            FarLayers.Clear();
            for (int i = 0; i < FarReady.Length; i++) FarReady[i] = Vector4.zero;
            _farAlbedo = _farNormals = null;
            _farMaterial = null;
            _farFailed = false;
            _farCopy = false;
            _lastPixels = default;
            _farTemplate = null;
            _farTemplateLoaded = false;
        }

        /// <summary>Whether impostors can be made (the shader templates are in Resources).</summary>
        public static bool Available
        {
            get
            {
#if UNITY_EDITOR
                // Comparison renders: an empty RenderShots/noimpostors file keeps the middle models.
                if (System.IO.File.Exists(System.IO.Path.Combine(System.IO.Directory.GetParent(Application.dataPath).FullName, "RenderShots", "noimpostors"))) return false;
#endif
                if (!_loaded)
                {
                    _loaded = true;
                    _template = Resources.Load<Material>("FreeVeloImpostor");
                    _bakeTemplate = Resources.Load<Material>("FreeVeloImpostorBake");
                }

                return _template != null && _bakeTemplate != null && _template.shader.isSupported && _bakeTemplate.shader.isSupported;
            }
        }

        /// <summary>Trees get impostors; bushes, dwarf pines and everything else keep their models.</summary>
        public static bool IsTree(FreeVelo.Core.World.Gen.SceneryKind kind) => kind switch
        {
            FreeVelo.Core.World.Gen.SceneryKind.Spruce or FreeVelo.Core.World.Gen.SceneryKind.Pine or FreeVelo.Core.World.Gen.SceneryKind.Oak
                or FreeVelo.Core.World.Gen.SceneryKind.Birch or FreeVelo.Core.World.Gen.SceneryKind.Poplar or FreeVelo.Core.World.Gen.SceneryKind.Larch
                or FreeVelo.Core.World.Gen.SceneryKind.Fir or FreeVelo.Core.World.Gen.SceneryKind.Beech or FreeVelo.Core.World.Gen.SceneryKind.Maple
                or FreeVelo.Core.World.Gen.SceneryKind.Linden or FreeVelo.Core.World.Gen.SceneryKind.Alder or FreeVelo.Core.World.Gen.SceneryKind.Willow
                or FreeVelo.Core.World.Gen.SceneryKind.Apple or FreeVelo.Core.World.Gen.SceneryKind.StonePine => true,
            _ => false,
        };

        /// <summary>
        /// The picture's extent: as wide as the tree's widest reach from its axis, from its lowest to its highest point
        /// (a little margin), in the model's own units.
        /// </summary>
        public static (float Radius, float YMin, float YMax) Extent(Mesh mesh)
        {
            var vertices = mesh.vertices;
            float radius = 0.1f, yMin = float.MaxValue, yMax = float.MinValue;
            foreach (var v in vertices)
            {
                radius = Mathf.Max(radius, Mathf.Sqrt((v.x * v.x) + (v.z * v.z)));
                yMin = Mathf.Min(yMin, v.y);
                yMax = Mathf.Max(yMax, v.y);
            }

            float pad = (yMax - yMin) * 0.015f;
            return (radius * 1.03f, yMin - pad, yMax + pad);
        }

        // ------------------------------------------------------------------ far trees

        /// <summary>
        /// Far trees (beyond the instanced range) are quads inside the far scenery meshes, all tree variants in one
        /// texture array at half resolution (they are small out there), so a chunk or block stays one draw call.
        /// </summary>
        public const int MaxFarLayers = 32;

        private static readonly Dictionary<(FreeVelo.Core.World.Gen.SceneryKind, int), int> FarLayers = new Dictionary<(FreeVelo.Core.World.Gen.SceneryKind, int), int>();
        private static readonly Vector4[] FarReady = new Vector4[MaxFarLayers / 4];
        private static Texture2DArray _farAlbedo, _farNormals;
        private static Material _farMaterial;
        private static bool _farFailed;

        /// <summary>Whether far trees can be impostors on this device (texture arrays and GPU texture copies).</summary>
        public static bool FarAvailable =>
            !_farFailed && Available && SystemInfo.supports2DArrayTextures
            && (SystemInfo.copyTextureSupport & CopyTextureSupport.Basic) != 0 && FarTemplate() != null;

        private static Material _farTemplate;
        private static bool _farTemplateLoaded;

        private static Material FarTemplate()
        {
            if (!_farTemplateLoaded)
            {
                _farTemplateLoaded = true;
                _farTemplate = Resources.Load<Material>("FreeVeloImpostorFar");
                if (_farTemplate != null && !_farTemplate.shader.isSupported) _farTemplate = null;
            }

            return _farTemplate;
        }

        /// <summary>The far trees' material (one for all; arrays filled as variants are baked).</summary>
        public static Material FarMaterial
        {
            get
            {
                if (_farMaterial == null && FarTemplate() != null)
                {
                    _farMaterial = new Material(FarTemplate()) { name = "Far tree impostors" };
                    _farMaterial.SetFloat("_Frames", Frames);
                    _farMaterial.SetFloat("_Cutoff", 0.5f);
                    _farMaterial.SetVectorArray("_Ready", FarReady);
                }

                return _farMaterial;
            }
        }

        /// <summary>The array layer of a tree variant (assigned on first use); -1 when the array is full.</summary>
        public static int FarLayer(FreeVelo.Core.World.Gen.SceneryKind kind, int variant)
        {
            if (FarLayers.TryGetValue((kind, variant), out int layer)) return layer;
            if (FarLayers.Count >= MaxFarLayers) return -1;
            layer = FarLayers.Count;
            FarLayers[(kind, variant)] = layer;
            return layer;
        }

        /// <summary>After a variant is baked: its pictures (from the second mipmap on) into its layer, then shown.</summary>
        public static void FillFarLayer(FreeVelo.Core.World.Gen.SceneryKind kind, int variant, Material baked)
        {
            if (_farFailed || !FarLayers.TryGetValue((kind, variant), out int layer) || baked == null) return;
            if (FarReady[layer / 4][layer % 4] > 0.5f) return; // done once per variant (was redone for every far tree)
            var albedo = baked.GetTexture("_BaseMap") as Texture2D;
            var normals = baked.GetTexture("_NormalMap") as Texture2D;
            if (albedo == null || normals == null) return;
            try
            {
                if (_farAlbedo == null)
                {
                    // The baked pictures are compressed to the platform's format; where the GPU cannot use that format
                    // itself (ETC2 in an editor set to Android: CopyTexture failed there), the array is uncompressed
                    // and filled from the pixels instead.
                    _farCopy = SystemInfo.IsFormatSupported(albedo.graphicsFormat, UnityEngine.Experimental.Rendering.GraphicsFormatUsage.Sample)
                        && SystemInfo.IsFormatSupported(normals.graphicsFormat, UnityEngine.Experimental.Rendering.GraphicsFormatUsage.Sample);
                    int w = albedo.width / 2, h = albedo.height / 2;
                    _farAlbedo = _farCopy
                        ? new Texture2DArray(w, h, MaxFarLayers, albedo.format, albedo.mipmapCount - 1, false)
                        : new Texture2DArray(w, h, MaxFarLayers, TextureFormat.RGBA32, true, false);
                    _farNormals = _farCopy
                        ? new Texture2DArray(w, h, MaxFarLayers, normals.format, normals.mipmapCount - 1, true)
                        : new Texture2DArray(w, h, MaxFarLayers, TextureFormat.RGBA32, true, true);
                    _farAlbedo.name = "Far tree albedo";
                    _farNormals.name = "Far tree normals";
                    _farAlbedo.wrapMode = _farNormals.wrapMode = TextureWrapMode.Clamp;
                    FarMaterial.SetTexture("_Albedo", _farAlbedo);
                    FarMaterial.SetTexture("_Normals", _farNormals);
                }

                if (_farCopy)
                {
                    for (int mip = 1; mip < albedo.mipmapCount && mip - 1 < _farAlbedo.mipmapCount; mip++) Graphics.CopyTexture(albedo, 0, mip, _farAlbedo, layer, mip - 1);
                    for (int mip = 1; mip < normals.mipmapCount && mip - 1 < _farNormals.mipmapCount; mip++) Graphics.CopyTexture(normals, 0, mip, _farNormals, layer, mip - 1);
                }
                else
                {
                    if (_lastPixels.Albedo == null || _lastPixels.Name != baked.name) return; // only right after its own bake
                    _farAlbedo.SetPixels32(Half(_lastPixels.Albedo, _lastPixels.Width, _lastPixels.Height), layer, 0);
                    _farNormals.SetPixels32(Half(_lastPixels.Normals, _lastPixels.Width, _lastPixels.Height), layer, 0);
                    _farAlbedo.Apply(true, false);
                    _farNormals.Apply(true, false);
                }

                var flags = FarReady[layer / 4];
                flags[layer % 4] = 1f;
                FarReady[layer / 4] = flags;
                FarMaterial.SetVectorArray("_Ready", FarReady);
            }
            catch (System.Exception e)
            {
                // Without the copies the far trees cannot be shown: say so once; they stay hidden (an editor check).
                _farFailed = true;
                Debug.LogWarning("Far tree impostors off: " + e.Message);
            }
        }

        private static bool _farCopy;

        /// <summary>The last baked variant's pixels (for the uncompressed far array where copies are not possible).</summary>
        private static (Color32[] Albedo, Color32[] Normals, int Width, int Height, string Name) _lastPixels;

        /// <summary>Half size by averaging 2 × 2 pixels.</summary>
        private static Color32[] Half(Color32[] source, int width, int height)
        {
            int w = width / 2, h = height / 2;
            var result = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int i = (2 * y * width) + (2 * x);
                    Color32 a = source[i], b = source[i + 1], c = source[i + width], d = source[i + width + 1];
                    result[(y * w) + x] = new Color32((byte)((a.r + b.r + c.r + d.r) / 4), (byte)((a.g + b.g + c.g + d.g) / 4), (byte)((a.b + b.b + c.b + d.b) / 4), (byte)Mathf.Min(255, (a.a + b.a + c.a + d.a) * 3 / 8));
                }
            }

            return result;
        }

        /// <summary>Renders the tree (mesh in its own space, foot at the origin) and returns the quad and its material.</summary>
        public static (Mesh Quad, Material Material) Bake(Mesh mesh, Material[] materials, string name)
        {
            var (radius, yMin, yMax) = Extent(mesh);

            var bake = new Material[materials.Length];
            for (int s = 0; s < materials.Length; s++)
            {
                var source = materials[s];
                var m = new Material(_bakeTemplate);
                if (source.HasProperty("_BaseMap"))
                {
                    m.SetTexture("_BaseMap", source.GetTexture("_BaseMap"));
                    m.SetTextureScale("_BaseMap", source.GetTextureScale("_BaseMap"));
                    m.SetTextureOffset("_BaseMap", source.GetTextureOffset("_BaseMap"));
                }

                var color = source.HasProperty("_BaseColor") ? source.GetColor("_BaseColor") : source.color;
                m.SetColor("_BaseColor", color);
                m.SetFloat("_Cutoff", source.IsKeywordEnabled("_ALPHATEST_ON") && source.HasProperty("_Cutoff") ? source.GetFloat("_Cutoff") : -1f);
                bake[s] = m;
            }

            int width = CellW * Frames;
            var albedoRt = RenderTexture.GetTemporary(new RenderTextureDescriptor(width, CellH, RenderTextureFormat.ARGB32, 24) { sRGB = true });
            var normalRt = RenderTexture.GetTemporary(new RenderTextureDescriptor(width, CellH, RenderTextureFormat.ARGB32, 24) { sRGB = false });
            var cmd = new CommandBuffer { name = "Bake impostor " + name };
            Draw(cmd, albedoRt, 0, new Color(0, 0, 0, 0), mesh, bake, radius, yMin, yMax);
            Draw(cmd, normalRt, 1, new Color(0.5f, 1f, 0.5f, 0f), mesh, bake, radius, yMin, yMax);
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();

            var albedoPixels = Read(albedoRt);
            var normalPixels = Read(normalRt);
            Dilate(albedoPixels, normalPixels, width, CellH);
            _lastPixels = (albedoPixels, normalPixels, width, CellH, "Impostor " + name);
            var albedo = ToTexture(albedoPixels, width, CellH, false, name + "_albedo");
            var normals = ToTexture(normalPixels, width, CellH, true, name + "_normal");
            RenderTexture.ReleaseTemporary(albedoRt);
            RenderTexture.ReleaseTemporary(normalRt);
            foreach (var m in bake) Object.Destroy(m);

            var material = new Material(_template) { name = "Impostor " + name, enableInstancing = true };
            material.SetTexture("_BaseMap", albedo);
            material.SetTexture("_NormalMap", normals);
            material.SetFloat("_Frames", Frames);
            material.SetFloat("_Cutoff", 0.5f);

            var quad = new Mesh { name = "Impostor " + name };
            quad.SetVertices(new[] { new Vector3(-radius, yMin, 0), new Vector3(radius, yMin, 0), new Vector3(radius, yMax, 0), new Vector3(-radius, yMax, 0) });
            quad.SetUVs(0, new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) });
            quad.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
            // The quad turns in the shader: bounds for every turn.
            quad.bounds = new Bounds(new Vector3(0, (yMin + yMax) / 2, 0), new Vector3(2 * radius, yMax - yMin, 2 * radius));
            return (quad, material);
        }

        /// <summary>
        /// One orthographic view per frame: frame k from azimuth k · 360° / Frames (0 = from +Z, the model's front),
        /// level, the picture's x along the camera's right.
        /// </summary>
        private static void Draw(CommandBuffer cmd, RenderTexture target, int pass, Color clear, Mesh mesh, Material[] materials, float radius, float yMin, float yMax)
        {
            cmd.SetRenderTarget(target);
            cmd.ClearRenderTarget(true, true, clear);
            float distance = radius + 5f;
            // SetViewProjectionMatrices already flips for render textures where the platform needs it (a second flip
            // here turned the pictures upside down on Direct3D).
            var projection = GL.GetGPUProjectionMatrix(Matrix4x4.Ortho(-radius, radius, yMin, yMax, 0.1f, (2 * distance) + 1f), false);
            for (int k = 0; k < Frames; k++)
            {
                float a = k * 2f * Mathf.PI / Frames;
                var toCamera = new Vector3(Mathf.Sin(a), 0, Mathf.Cos(a));
                var right = new Vector3(-toCamera.z, 0, toCamera.x);
                // Camera to world: right, up, back (= toCamera, Unity cameras look down -Z), position level with the foot.
                var cameraToWorld = new Matrix4x4(right, Vector3.up, toCamera, new Vector4(toCamera.x * distance, 0, toCamera.z * distance, 1));
                cmd.SetViewport(new Rect(k * CellW, 0, CellW, CellH));
                cmd.SetViewProjectionMatrices(cameraToWorld.inverse, projection);
                for (int s = 0; s < materials.Length && s < mesh.subMeshCount; s++) cmd.DrawMesh(mesh, Matrix4x4.identity, materials[s], s, pass);
            }
        }

        private static Color32[] Read(RenderTexture rt)
        {
            var previous = RenderTexture.active;
            RenderTexture.active = rt;
            var texture = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false, !rt.sRGB);
            texture.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0, false);
            RenderTexture.active = previous;
            var pixels = texture.GetPixels32();
            Object.Destroy(texture);
            return pixels;
        }

        /// <summary>
        /// Grows the tree's own edge colours and normals outward into the empty pixels (which keep alpha 0), so the
        /// mipmaps – whose alpha is raised – blend the edge with tree colours, not with the background (that showed
        /// as a light rim round every impostor on the phone, 28 Nov 2026). Whatever stays empty takes the averages.
        /// </summary>
        private static void Dilate(Color32[] albedo, Color32[] normal, int width, int height)
        {
            var filled = new bool[albedo.Length];
            long r = 0, g = 0, b = 0, nr = 0, ng = 0, nb = 0, count = 0;
            for (int i = 0; i < albedo.Length; i++)
            {
                if (albedo[i].a == 0) continue;
                filled[i] = true;
                r += albedo[i].r; g += albedo[i].g; b += albedo[i].b;
                nr += normal[i].r; ng += normal[i].g; nb += normal[i].b;
                count++;
            }

            // Ring by ring: only the empty pixels next to the last ring are looked at (a full scan per ring cost
            // about a quarter of a second per tree variant in the editor).
            var stamp = new int[albedo.Length];
            var ring = new List<int>();
            void Queue(int j, int pass)
            {
                if (filled[j] || stamp[j] == pass) return;
                stamp[j] = pass;
                ring.Add(j);
            }

            void Neighbours(int i, int pass)
            {
                int x = i % width, y = i / width;
                if (x > 0) Queue(i - 1, pass);
                if (x < width - 1) Queue(i + 1, pass);
                if (y > 0) Queue(i - width, pass);
                if (y < height - 1) Queue(i + width, pass);
            }

            for (int i = 0; i < albedo.Length; i++)
            {
                if (filled[i]) Neighbours(i, 1);
            }

            var current = new List<int>();
            for (int pass = 1; pass <= 12 && ring.Count > 0; pass++)
            {
                current.Clear();
                current.AddRange(ring);
                ring.Clear();
                foreach (int i in current)
                {
                    int x = i % width, y = i / width;
                    int n = 0, sr = 0, sg = 0, sb = 0, snr = 0, sng = 0, snb = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        int j = k == 0 ? (x > 0 ? i - 1 : -1) : k == 1 ? (x < width - 1 ? i + 1 : -1) : k == 2 ? (y > 0 ? i - width : -1) : (y < height - 1 ? i + width : -1);
                        if (j < 0 || !filled[j]) continue;
                        sr += albedo[j].r; sg += albedo[j].g; sb += albedo[j].b;
                        snr += normal[j].r; sng += normal[j].g; snb += normal[j].b;
                        n++;
                    }

                    if (n == 0) continue;
                    albedo[i] = new Color32((byte)(sr / n), (byte)(sg / n), (byte)(sb / n), 0);
                    normal[i] = new Color32((byte)(snr / n), (byte)(sng / n), (byte)(snb / n), 255);
                }

                foreach (int i in current) filled[i] = true;
                foreach (int i in current) Neighbours(i, pass + 1);
            }

            if (count == 0) return;
            var restAlbedo = new Color32((byte)(r / count), (byte)(g / count), (byte)(b / count), 0);
            var restNormal = new Color32((byte)(nr / count), (byte)(ng / count), (byte)(nb / count), 255);
            for (int i = 0; i < albedo.Length; i++)
            {
                if (filled[i]) continue;
                albedo[i] = restAlbedo;
                normal[i] = restNormal;
            }
        }

        /// <summary>
        /// A compressed, mipmapped texture from the pixels; the albedo's smaller mipmaps get more alpha (alpha-tested
        /// pictures thin out as they shrink). Normals need no alpha: RGB, half the size compressed (DXT1 / ETC).
        /// </summary>
        private static Texture2D ToTexture(Color32[] pixels, int width, int height, bool linear, string name)
        {
            var texture = new Texture2D(width, height, linear ? TextureFormat.RGB24 : TextureFormat.RGBA32, true, linear) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            texture.SetPixels32(pixels, 0);
            texture.Apply(true, false);
#if UNITY_EDITOR
            // Render-shot tooling: an empty RenderShots/impostors file writes every baked atlas to RenderShots/out.
            string folder = System.IO.Path.Combine(System.IO.Directory.GetParent(Application.dataPath).FullName, "RenderShots");
            if (System.IO.File.Exists(System.IO.Path.Combine(folder, "impostors")))
            {
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder, "out", "impostor_" + name.Replace(' ', '_') + ".png"), texture.EncodeToPNG());
            }
#endif
            for (int level = 1; level < texture.mipmapCount && !linear; level++)
            {
                var mip = texture.GetPixels32(level);
                float boost = 1f + (0.35f * level);
                for (int k = 0; k < mip.Length; k++) mip[k].a = (byte)Mathf.Min(255, Mathf.RoundToInt(mip[k].a * boost));
                texture.SetPixels32(mip, level);
            }

            texture.Apply(false, false);
            texture.Compress(false); // DXT5 / ETC2 (albedo), DXT1 / ETC (normals)
            texture.Apply(false, true);
            return texture;
        }
    }
}
