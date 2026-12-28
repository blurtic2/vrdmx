using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace VRDanceManiax.EditorTools
{
    /// <summary>
    /// The cabinet on a flat octagonal stage in an open, dark space: concentric glowing bands on the stage floor
    /// (the outermost one along its edge), a dark floor with a faint grid, a dim purple-blue sky with soft-edged
    /// colored panels floating far away, soft overhead light and bloom. Original, generic shapes.
    /// The cabinet's back is at z = 0 and its front faces -Z; the player stands around z = -1.25 on the top tier.
    /// </summary>
    public static class PolygonStageBuilder
    {
        const string ArtDir = "Assets/Art";
        const int Sides = 8;
        static readonly Vector3 Center = new Vector3(0f, 0f, -1.0f);
        // one flat stage at the player's floor height; glowing bands at these radii, the last one is the edge
        static readonly float[] BandRadii = { 4.2f, 5.0f, 5.8f };
        const float StageY = 0f;
        const float AudienceFloorY = -0.9f;
        static readonly Color Cyan = new Color(0.10f, 0.85f, 1.00f);
        static readonly Color Magenta = new Color(1.00f, 0.18f, 0.75f);
        // the horizon: the far floor fades into it and the sky starts from it
        static readonly Color Horizon = new Color(0.20f, 0.15f, 0.31f);
        const string PanelsName = "FloatingPanels", SkyName = "Sky", FloorName = "AudienceFloor";

        public static void Build(Transform parent, Camera playerCamera)
        {
            var root = new GameObject("PolygonStage").transform;
            root.SetParent(parent, false);

            var top = FloorMaterial("PolyStageFloor", new Vector2(16f, 16f), Cyan * 0.25f);
            var side = Lit("PolyStageSide", new Color(0.02f, 0.025f, 0.035f), 0.4f, 0.5f);
            var band = Emissive("PolyStageBand", Cyan, 3.2f);
            var stage = new GameObject("Stage").transform;
            stage.SetParent(root, false);
            stage.localPosition = Center;
            float edge = BandRadii[BandRadii.Length - 1];
            MeshObject(stage, "Block", PrismMesh("PolyStage", edge, AudienceFloorY, StageY), new[] { top, side });
            for (int i = 0; i < BandRadii.Length; i++)
            {
                float r = BandRadii[i];
                float inner = i == 0 ? r - 0.35f : r - 0.3f;
                MeshObject(stage, $"Band{i}", RingMesh($"PolyBand{i}", inner, r - 0.05f, StageY + 0.003f), new[] { band });
            }

            AudienceFloor(root);
            Sky(root);
            FloatingPanels(root);
            Lights(root);
            Atmosphere();
            PostProcess(parent, playerCamera);
        }

        /// <summary>Rebuilds only what is behind the stage (far floor, sky, panels, fog) in the open scene; the rest
        /// of the scene is left as it is. Brightness is tuned on the materials' Tint: PolySky, PolyPanelsNear and
        /// PolyPanelsFar; how the panels move, on the two panel materials. All kept when this runs again.</summary>
        [MenuItem("VRDanceManiax/Setup/Apply Stage Backdrop")]
        static void ApplyBackdrop()
        {
            var stage = GameObject.Find("PolygonStage");
            if (Application.isPlaying || stage == null)
            {
                Debug.LogWarning("Apply Stage Backdrop: open the play scene, outside play mode.");
                return;
            }
            var root = stage.transform;
            foreach (var name in new[] { FloorName, SkyName, PanelsName })
            {
                var old = root.Find(name);
                if (old != null) Object.DestroyImmediate(old.gameObject);
            }
            AudienceFloor(root);
            Sky(root);
            FloatingPanels(root);
            Fog();
            var cam = Camera.main;
            if (cam != null) cam.backgroundColor = RenderSettings.fogColor;
            AssetDatabase.SaveAssets();
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(stage.scene);
        }

        // ---------------------------------------------------------------- meshes

        /// <summary>Corner of the octagon, turned so a flat side faces the player (-Z).</summary>
        static Vector3 Corner(int i, float r, float y)
        {
            float a = (i + 0.5f) * Mathf.PI * 2f / Sides - Mathf.PI / 2f;
            return new Vector3(Mathf.Cos(a) * r, y, Mathf.Sin(a) * r);
        }

        /// <summary>Octagonal block: top face (submesh 0) and side walls (submesh 1).</summary>
        static Mesh PrismMesh(string name, float r, float y0, float y1)
        {
            var v = new List<Vector3>(); var uv = new List<Vector2>(); var top = new List<int>(); var sides = new List<int>();
            v.Add(new Vector3(0, y1, 0)); uv.Add(new Vector2(0.5f, 0.5f));
            for (int i = 0; i < Sides; i++) { var c = Corner(i, r, y1); v.Add(c); uv.Add(new Vector2(c.x / 12f + 0.5f, c.z / 12f + 0.5f)); }
            for (int i = 0; i < Sides; i++) top.AddRange(new[] { 0, 1 + (i + 1) % Sides, 1 + i });
            for (int i = 0; i < Sides; i++)
            {
                int b = v.Count;
                Vector3 a0 = Corner(i, r, y1), a1 = Corner((i + 1) % Sides, r, y1);
                v.Add(a0); v.Add(a1); v.Add(new Vector3(a1.x, y0, a1.z)); v.Add(new Vector3(a0.x, y0, a0.z));
                uv.Add(new Vector2(0, 1)); uv.Add(new Vector2(1, 1)); uv.Add(new Vector2(1, 0)); uv.Add(new Vector2(0, 0));
                sides.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
            }
            return SaveMesh(name, v, uv, new[] { top, sides });
        }

        /// <summary>Flat octagonal ring between r0 and r1 at height y (the glowing rim band).</summary>
        static Mesh RingMesh(string name, float r0, float r1, float y)
        {
            var v = new List<Vector3>(); var uv = new List<Vector2>(); var t = new List<int>();
            for (int i = 0; i < Sides; i++)
            {
                v.Add(Corner(i, r0, y)); v.Add(Corner(i, r1, y));
                uv.Add(new Vector2(0, 0)); uv.Add(new Vector2(1, 0));
            }
            for (int i = 0; i < Sides; i++)
            {
                int a = i * 2, b = a + 1, c = (a + 2) % (Sides * 2), d = c + 1;
                t.AddRange(new[] { a, c, b, b, c, d });
            }
            return SaveMesh(name, v, uv, new[] { t });
        }

        static Mesh SaveMesh(string name, List<Vector3> v, List<Vector2> uv, List<int>[] subs, List<Color> colors = null)
        {
            Directory.CreateDirectory($"{ArtDir}/Meshes");
            string path = $"{ArtDir}/Meshes/{name}.asset";
            if (AssetDatabase.LoadAssetAtPath<Mesh>(path) != null) AssetDatabase.DeleteAsset(path);
            var m = new Mesh { name = name };
            m.SetVertices(v); m.SetUVs(0, uv);
            if (colors != null) m.SetColors(colors);
            m.subMeshCount = subs.Length;
            for (int i = 0; i < subs.Length; i++) m.SetTriangles(subs[i], i);
            m.RecalculateNormals(); m.RecalculateBounds();
            AssetDatabase.CreateAsset(m, path);
            return m;
        }

        static void MeshObject(Transform parent, string name, Mesh mesh, Material[] mats)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterials = mats;
        }

        // ---------------------------------------------------------------- surroundings

        static void AudienceFloor(Transform root)
        {
            // matte and without reflections: a glossy one showed as a bright gray slab with a hard edge at the horizon
            var floor = Lit("PolyAudienceFloor", new Color(0.06f, 0.045f, 0.10f), 0f, 0.25f);
            floor.SetFloat("_EnvironmentReflections", 0f);
            floor.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
            var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = FloorName;
            Object.DestroyImmediate(go.GetComponent<Collider>());
            go.transform.SetParent(root, false);
            go.transform.localPosition = new Vector3(Center.x, AudienceFloorY, Center.z);
            go.transform.localRotation = Quaternion.Euler(90, 0, 0);
            go.transform.localScale = new Vector3(70f, 70f, 1f);
            go.GetComponent<Renderer>().sharedMaterial = floor;
        }

        /// <summary>A dome with a dim gradient: the horizon color below, blue and magenta patches above it, darker
        /// toward the top. Drawn after the solid objects and without fog.</summary>
        static void Sky(Transform root)
        {
            const int seg = 64, rows = 24;
            const float radius = 45f;
            var v = new List<Vector3>(); var uv = new List<Vector2>(); var col = new List<Color>(); var t = new List<int>();
            for (int j = 0; j <= rows; j++)
                for (int i = 0; i <= seg; i++)
                {
                    float el = Mathf.Lerp(SkyLow, 90f, (float)j / rows) * Mathf.Deg2Rad, a = i * Mathf.PI * 2f / seg;
                    v.Add(new Vector3(Mathf.Cos(a) * Mathf.Cos(el), Mathf.Sin(el), Mathf.Sin(a) * Mathf.Cos(el)) * radius);
                    uv.Add(new Vector2((float)i / seg, (float)j / rows));
                    col.Add(Color.white);
                }
            for (int j = 0; j < rows; j++)
                for (int i = 0; i < seg; i++)
                {
                    int b = j * (seg + 1) + i;
                    t.AddRange(new[] { b, b + 1, b + seg + 1, b + 1, b + seg + 2, b + seg + 1 });
                }
            BackdropObject(root, SkyName, SaveMesh("PolySky", v, uv, new[] { t }, col), Unlit("PolySky", SkyTexture(), 2450));
        }

        const float SkyLow = -10f;      // the dome's lowest elevation in degrees; the floor hides what is below

        /// <summary>u is the direction, v the elevation. Slight noise hides the steps of a dark gradient.</summary>
        static Texture2D SkyTexture()
        {
            const int w = 1024, h = 512;
            var top = new Color(0.10f, 0.085f, 0.19f);
            var blue = new Color(-0.02f, 0.13f, 0.20f);         // added to the gradient
            var magenta = new Color(0.17f, 0.03f, 0.15f);
            var px = new Color32[w * h];
            var rnd = new System.Random(5);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float el = Mathf.Lerp(SkyLow, 90f, (float)y / (h - 1)), a = x * Mathf.PI * 2f / w;
                    var c = Color.Lerp(Horizon, top, Mathf.Pow(Mathf.Clamp01(el / 70f), 0.8f));
                    float glow = Mathf.Exp(-Mathf.Pow((el - 14f) / 14f, 2f)) * Mathf.SmoothStep(0f, 1f, el / 10f);
                    float hue = 0.5f + 0.5f * Mathf.Sin(a * 2f + 0.7f + 0.5f * Mathf.Sin(a * 3f));
                    float patch = 0.7f + 0.3f * Mathf.Sin(a * 3f + 1.9f) * Mathf.Sin(a + el * 0.03f);
                    c += Color.Lerp(blue, magenta, hue) * glow * patch;
                    float d = ((float)rnd.NextDouble() - (float)rnd.NextDouble()) / 255f;
                    px[y * w + x] = new Color(c.r + d, c.g + d, c.b + d, 1f);
                }
            return SaveTexture("StageSky", w, h, px, TextureWrapMode.Repeat, TextureImporterCompression.Uncompressed);
        }

        /// <summary>Soft-edged colored panels: 46 clearer ones, and 120 larger, fainter and blurrier ones behind them.
        /// Each layer is one mesh, so they cost two draw calls; the shader moves each panel on its own.</summary>
        static void FloatingPanels(Transform root)
        {
            var parent = new GameObject(PanelsName).transform;
            parent.SetParent(root, false);
            var tex = PanelTexture();
            Color[] nearColors = { new Color(1f, 0.18f, 0.75f), new Color(0.10f, 0.85f, 1f), new Color(1f, 0.85f, 0.40f), new Color(0.35f, 0.55f, 0.95f) };
            Color[] farColors = { new Color(0.55f, 0.25f, 0.9f), new Color(0.25f, 0.42f, 1f), new Color(0.85f, 0.2f, 0.7f), new Color(0.12f, 0.62f, 0.85f) };
            var near = new PanelLayer();
            var far = new PanelLayer();
            var taken = new List<Vector3>();        // direction, height and size as seen from the stage (radians)

            var rnd = new System.Random(2000);
            for (int i = 0; i < 46; i++)
            {
                float a = (float)rnd.NextDouble() * Mathf.PI * 2f;
                float r = 22f + (float)rnd.NextDouble() * 4f;
                float y = 5f + (float)rnd.NextDouble() * 4.5f;
                float size = (1.1f + (float)rnd.NextDouble() * 0.9f) * 1.5f;
                var c = nearColors[rnd.Next(nearColors.Length)];
                c.a = 0.5f;
                near.Add(a, r, y, size, c, 0);
                taken.Add(new Vector3(a, y / r, size / r));
            }

            rnd = new System.Random(77);
            for (int tries = 0, made = 0; tries < 4000 && made < 120; tries++)
            {
                float a = (float)rnd.NextDouble() * Mathf.PI * 2f;
                float r = 29f + (float)rnd.NextDouble() * 6f;
                float up = Mathf.Pow((float)rnd.NextDouble(), 1.25f);
                float y = 3f + up * 17f;
                float size = 2.0f + (float)rnd.NextDouble() * 2.8f;
                if (taken.Exists(q => Mathf.Abs(Mathf.DeltaAngle(a * Mathf.Rad2Deg, q.x * Mathf.Rad2Deg)) * Mathf.Deg2Rad < (q.z + size / r) * 0.42f
                                      && Mathf.Abs(q.y - y / r) < (q.z + size / r) * 0.36f)) continue;
                var c = farColors[rnd.Next(farColors.Length)];
                c.a = (0.16f + 0.22f * (float)rnd.NextDouble()) * (1f - 0.5f * up);
                far.Add(a, r, y, size, c, 1 + rnd.Next(2));
                taken.Add(new Vector3(a, y / r, size / r));
                made++;
            }
            BackdropObject(parent, "Far", far.Save("PolyPanelsFar"), Unlit("PolyPanelsFar", tex, 3000, PanelShader));
            BackdropObject(parent, "Near", near.Save("PolyPanelsNear"), Unlit("PolyPanelsNear", tex, 3001, PanelShader));
        }

        const string PanelShader = "VRDanceManiax/Stage Panels";

        class PanelLayer
        {
            readonly List<Vector2> _own = new List<Vector2>();      // for the shader: a random number, the panel's height
            readonly System.Random _rnd = new System.Random(9);
            readonly List<Vector3> _v = new List<Vector3>(); readonly List<Vector2> _uv = new List<Vector2>();
            readonly List<Color> _col = new List<Color>(); readonly List<int> _t = new List<int>();

            /// <summary>A panel facing the middle of the stage. blur picks a cell of the panel picture.</summary>
            public void Add(float angle, float r, float y, float size, Color color, int blur)
            {
                var p = new Vector3(Mathf.Cos(angle) * r, y, Mathf.Sin(angle) * r);
                var x = Vector3.Cross(Vector3.up, new Vector3(-p.x, 0f, -p.z).normalized) * (size / 2f);
                var h = Vector3.up * (size * 0.4f);
                int b = _v.Count;
                _v.Add(p - x - h); _v.Add(p + x - h); _v.Add(p + x + h); _v.Add(p - x + h);
                float u0 = blur / 4f, u1 = (blur + 1) / 4f;
                _uv.Add(new Vector2(u0, 0f)); _uv.Add(new Vector2(u1, 0f)); _uv.Add(new Vector2(u1, 1f)); _uv.Add(new Vector2(u0, 1f));
                var own = new Vector2((float)_rnd.NextDouble(), size * 0.8f);
                for (int i = 0; i < 4; i++) { _col.Add(color); _own.Add(own); }
                _t.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
            }

            public Mesh Save(string name)
            {
                var m = SaveMesh(name, _v, _uv, new[] { _t }, _col);
                m.SetUVs(1, _own);
                var b = m.bounds;
                b.Expand(new Vector3(0f, 4f, 0f));      // room for the drift, so a layer is not culled early
                m.bounds = b;
                EditorUtility.SetDirty(m);
                return m;
            }
        }

        /// <summary>White rounded rectangles in the alpha, side by side from slightly to very blurred (the fourth cell is empty).</summary>
        static Texture2D PanelTexture()
        {
            const int n = 128;
            float[] soft = { 0.40f, 0.55f, 0.72f };
            var px = new Color32[n * 4 * n];
            for (int i = 0; i < px.Length; i++) px[i] = new Color32(255, 255, 255, 0);
            for (int k = 0; k < soft.Length; k++)
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        float body = 0.96f - soft[k];
                        float dx = Mathf.Max(0f, Mathf.Abs((x + 0.5f) / n * 2f - 1f) - body);
                        float dy = Mathf.Max(0f, Mathf.Abs((y + 0.5f) / n * 2f - 1f) - body);
                        float d = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy) / soft[k]);
                        px[y * n * 4 + k * n + x].a = (byte)Mathf.RoundToInt(255f * d * d * (3f - 2f * d));
                    }
            return SaveTexture("StagePanels", n * 4, n, px, TextureWrapMode.Clamp, TextureImporterCompression.CompressedHQ);
        }

        static void BackdropObject(Transform parent, string name, Mesh mesh, Material mat)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = Center;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
        }

        static void Lights(Transform root)
        {
            var lights = new GameObject("Lights").transform;
            lights.SetParent(root, false);
            // even light from above, like an arcade's fluorescent ceiling (a grid of glowing fixtures with soft
            // lights; tune on the CeilingLights object). It replaced a single spot from behind the player, whose
            // reflection off the sloped control panel glared into the player's eyes.
            var ceiling = new GameObject("CeilingLights").AddComponent<VRDanceManiax.CeilingLights>();
            ceiling.transform.SetParent(lights, false);
            // colored rims from the sides
            Point(lights, "RimCyan", new Vector3(-3.5f, 2.2f, -0.5f), Cyan, 1.3f, 6f);
            Point(lights, "RimMagenta", new Vector3(3.5f, 2.2f, -0.5f), Magenta, 1.3f, 6f);
        }

        static void Point(Transform parent, string name, Vector3 pos, Color color, float intensity, float range)
        {
            var l = new GameObject(name).AddComponent<Light>();
            l.transform.SetParent(parent, false);
            l.transform.localPosition = pos;
            l.type = LightType.Point;
            l.color = color;
            l.intensity = intensity;
            l.range = range;
            l.shadows = LightShadows.None;
        }

        static void Atmosphere()
        {
            RenderSettings.skybox = null;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.06f, 0.065f, 0.09f);
            Fog();
        }

        /// <summary>The far floor is all fog before its edge, so it runs into the sky without a line.</summary>
        static void Fog()
        {
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = Horizon;
            RenderSettings.fogStartDistance = 8f;
            RenderSettings.fogEndDistance = 33f;
        }

        static void PostProcess(Transform parent, Camera playerCamera)
        {
            var go = new GameObject("Global Volume");
            go.transform.SetParent(parent, false);
            var vol = go.AddComponent<Volume>();
            vol.isGlobal = true;
            Directory.CreateDirectory($"{ArtDir}/Settings");
            string path = $"{ArtDir}/Settings/PolygonStageVolume.asset";
            if (AssetDatabase.LoadAssetAtPath<VolumeProfile>(path) != null) AssetDatabase.DeleteAsset(path);
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, path);
            var bloom = profile.Add<Bloom>(true);
            bloom.threshold.Override(1.0f);
            bloom.intensity.Override(1.1f);
            bloom.scatter.Override(0.7f);
            profile.Add<Tonemapping>(true).mode.Override(TonemappingMode.ACES);
            profile.Add<Vignette>(true).intensity.Override(0.18f);
            foreach (var c in profile.components) AssetDatabase.AddObjectToAsset(c, profile);
            AssetDatabase.SaveAssets();
            vol.sharedProfile = profile;
            if (playerCamera != null)
            {
                playerCamera.GetUniversalAdditionalCameraData().renderPostProcessing = true;
                playerCamera.clearFlags = CameraClearFlags.SolidColor;
                playerCamera.backgroundColor = RenderSettings.fogColor;
                playerCamera.farClipPlane = 80f;
            }
        }

        // ---------------------------------------------------------------- materials

        static Material FloorMaterial(string name, Vector2 tiling, Color gridGlow)
        {
            var m = Lit(name, new Color(0.025f, 0.05f, 0.06f), 0.5f, 0.88f);
            m.SetTexture("_EmissionMap", GridTexture());
            m.EnableKeyword("_EMISSION");
            m.SetColor("_EmissionColor", gridGlow);
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;   // None: URP validation drops _EMISSION
            m.SetTextureScale("_BaseMap", tiling);
            m.SetTextureScale("_EmissionMap", tiling);
            EditorUtility.SetDirty(m);
            return m;
        }

        static Texture2D GridTexture()
        {
            string path = $"{ArtDir}/Textures/FloorGrid.png";
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (tex != null) return tex;
            Directory.CreateDirectory($"{ArtDir}/Textures");
            const int n = 256;
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false);
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    int dist = Mathf.Min(Mathf.Min(x, n - 1 - x), Mathf.Min(y, n - 1 - y));
                    byte v = (byte)(dist < 2 ? 255 : dist < 5 ? 70 : 0);
                    px[y * n + x] = new Color32(v, v, v, 255);
                }
            t.SetPixels32(px);
            File.WriteAllBytes(path, t.EncodeToPNG());
            Object.DestroyImmediate(t);
            AssetDatabase.ImportAsset(path);
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            imp.wrapMode = TextureWrapMode.Repeat;
            imp.anisoLevel = 8;
            imp.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        static Material Lit(string name, Color color, float metallic, float smoothness)
        {
            var m = LoadOrCreate(name, "Universal Render Pipeline/Lit");
            m.SetColor("_BaseColor", color);
            m.SetFloat("_Metallic", metallic);
            m.SetFloat("_Smoothness", smoothness);
            EditorUtility.SetDirty(m);
            return m;
        }

        static Material Emissive(string name, Color color, float intensity)
        {
            var m = LoadOrCreate(name, "Universal Render Pipeline/Lit");
            m.SetColor("_BaseColor", color * 0.2f);
            m.EnableKeyword("_EMISSION");
            m.SetColor("_EmissionColor", color * intensity);
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;   // None: URP validation drops _EMISSION
            EditorUtility.SetDirty(m);
            return m;
        }

        /// <summary>Vertex color times texture, blended, seen from both sides, no light or fog. The Tint is left to the user.</summary>
        static Material Unlit(string name, Texture2D tex, int queue, string shader = "Sprites/Default")
        {
            var m = LoadOrCreate(name, shader);
            if (m.shader.name != shader) m.shader = Shader.Find(shader);
            m.mainTexture = tex;
            m.renderQueue = queue;
            EditorUtility.SetDirty(m);
            return m;
        }

        static Texture2D SaveTexture(string name, int w, int h, Color32[] px, TextureWrapMode wrapU, TextureImporterCompression compression)
        {
            Directory.CreateDirectory($"{ArtDir}/Textures");
            string path = $"{ArtDir}/Textures/{name}.png";
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false);
            t.SetPixels32(px);
            File.WriteAllBytes(path, t.EncodeToPNG());
            Object.DestroyImmediate(t);
            AssetDatabase.ImportAsset(path);
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            imp.wrapModeU = wrapU;
            imp.wrapModeV = TextureWrapMode.Clamp;
            imp.textureCompression = compression;
            imp.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        static Material LoadOrCreate(string name, string shader)
        {
            Directory.CreateDirectory($"{ArtDir}/Materials");
            string path = $"{ArtDir}/Materials/{name}.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null)
            {
                m = new Material(Shader.Find(shader));
                AssetDatabase.CreateAsset(m, path);
            }
            return m;
        }
    }
}
