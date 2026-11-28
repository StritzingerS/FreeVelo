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

        /// <summary>Renders the tree (mesh in its own space, foot at the origin) and returns the quad and its material.</summary>
        public static (Mesh Quad, Material Material) Bake(Mesh mesh, Material[] materials, string name)
        {
            // The picture: as wide as the tree's widest reach from its axis, from its lowest to its highest point.
            var vertices = mesh.vertices;
            float radius = 0.1f, yMin = float.MaxValue, yMax = float.MinValue;
            foreach (var v in vertices)
            {
                radius = Mathf.Max(radius, Mathf.Sqrt((v.x * v.x) + (v.z * v.z)));
                yMin = Mathf.Min(yMin, v.y);
                yMax = Mathf.Max(yMax, v.y);
            }

            radius *= 1.03f;
            float pad = (yMax - yMin) * 0.015f;
            yMin -= pad;
            yMax += pad;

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

            var next = new List<int>();
            for (int pass = 0; pass < 12; pass++)
            {
                next.Clear();
                for (int y = 0; y < height; y++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        int i = (y * width) + x;
                        if (filled[i]) continue;
                        int n = 0, sr = 0, sg = 0, sb = 0, snr = 0, sng = 0, snb = 0;
                        void Add(int j)
                        {
                            if (!filled[j]) return;
                            sr += albedo[j].r; sg += albedo[j].g; sb += albedo[j].b;
                            snr += normal[j].r; sng += normal[j].g; snb += normal[j].b;
                            n++;
                        }

                        if (x > 0) Add(i - 1);
                        if (x < width - 1) Add(i + 1);
                        if (y > 0) Add(i - width);
                        if (y < height - 1) Add(i + width);
                        if (n == 0) continue;
                        albedo[i] = new Color32((byte)(sr / n), (byte)(sg / n), (byte)(sb / n), 0);
                        normal[i] = new Color32((byte)(snr / n), (byte)(sng / n), (byte)(snb / n), 255);
                        next.Add(i);
                    }
                }

                if (next.Count == 0) break;
                foreach (int i in next) filled[i] = true;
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
