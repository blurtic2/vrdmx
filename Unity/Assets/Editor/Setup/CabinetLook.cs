using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace VRDanceManiax.EditorTools
{
    /// <summary>
    /// Makes the cabinet look less flat without changing the model:
    ///  - tuned PBR materials for each material the Blender model uses (glossy paint, brushed stainless with a
    ///    hairline normal map, matte plastic, acrylic light bands, glassy monitor panel), swapped in through the
    ///    FBX importer's material remap so a rebuilt model keeps them
    ///  - SSAO on the URP renderers, for contact shadows in gaps and corners
    /// The reflection probe that gives the metal something to reflect is added by PlaySceneBuilder.
    /// All values come from the settings asset (CabinetLookSettings, Assets/Art/CabinetLookSettings.asset):
    /// tune them there in the inspector; edits reach the materials right away and survive scene rebuilds.
    /// </summary>
    public static class CabinetLook
    {
        const string Dir = "Assets/Art/CabinetMaterials";
        public const string SettingsPath = "Assets/Art/CabinetLookSettings.asset";
        const string MarqueePicturePath = "Assets/Art/Marquee/Marquee.png";
        /// <summary>Marquee art panel size in the model (m): width x height.</summary>
        static readonly Vector2 MarqueePanel = new Vector2(0.638f, 0.212f);
        /// <summary>Grille texture: holes per tile edge (see PerforatedTexture).</summary>
        const int GrilleHolesPerTile = 16;

        /// <summary>Fraction of the picture's height shown when its width fills the panel.</summary>
        internal static float MarqueeCropV(Texture2D t) =>
            Mathf.Min(1f, (t.width / (float)t.height) / (MarqueePanel.x / MarqueePanel.y));

        /// <summary>The settings asset, created with the default values the first time.</summary>
        public static CabinetLookSettings Settings()
        {
            var s = AssetDatabase.LoadAssetAtPath<CabinetLookSettings>(SettingsPath);
            if (s != null) return s;
            s = ScriptableObject.CreateInstance<CabinetLookSettings>();
            s.marqueePicture = AssetDatabase.LoadAssetAtPath<Texture2D>(MarqueePicturePath);
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
            AssetDatabase.CreateAsset(s, SettingsPath);
            AssetDatabase.SaveAssets();
            return s;
        }

        [MenuItem("VRDanceManiax/Setup/Cabinet Look Settings")]
        static void SelectSettings()
        {
            Selection.activeObject = Settings();
            EditorGUIUtility.PingObject(Selection.activeObject);
        }

        /// <summary>
        /// Full setup: makes a material for every entry in the settings, hooks them into the cabinet FBX's material
        /// remap (so a rebuilt model keeps them), and sets up SSAO. Run by PlaySceneBuilder.
        /// </summary>
        [MenuItem("VRDanceManiax/Setup/Apply Cabinet Look")]
        public static void Apply()
        {
            var s = Settings();
            var importer = (ModelImporter)AssetImporter.GetAtPath(CabinetImportCheck.ModelPath);
            ApplyMaterials(s);
            foreach (var look in s.materials)
            {
                var m = AssetDatabase.LoadAssetAtPath<Material>($"{Dir}/{look.name}.mat");
                if (m != null) importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), look.name), m);
            }
            importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), "MarqueeShade"), MarqueeShade());
            importer.SaveAndReimport();
            AssetDatabase.SaveAssets();
            Debug.Log("CABINETLOOK applied");
        }

        /// <summary>Writes the settings into the material assets and the SSAO feature. Cheap; no reimport.</summary>
        public static void ApplyMaterials(CabinetLookSettings s)
        {
            Directory.CreateDirectory(Dir);
            foreach (var look in s.materials)
            {
                if (string.IsNullOrEmpty(look.name)) continue;
                var m = MaterialFor(look.name);
                m.SetColor("_BaseColor", look.color);
                m.SetFloat("_Metallic", look.metallic);
                m.SetFloat("_Smoothness", look.smoothness);
                SetEmission(m, look.emission, null);
                m.SetTexture("_BaseMap", null);
                m.SetTexture("_BumpMap", null);
                m.DisableKeyword("_NORMALMAP");
                // Lit uses _BaseMap's tiling and offset for all its maps
                m.SetTextureScale("_BaseMap", Vector2.one);
                m.SetTextureOffset("_BaseMap", Vector2.zero);

                switch (look.name)
                {
                    case "Stainless":                   // hairline brushed finish
                        m.SetTexture("_BumpMap", BrushedNormalMap());
                        m.SetFloat("_BumpScale", s.brushedStrength);
                        m.EnableKeyword("_NORMALMAP");
                        m.SetTextureScale("_BaseMap", Vector2.one * s.brushedTiling);
                        break;
                    case "SpeakerGrille":               // speaker faces have planar UVs, 1 unit per meter
                        m.SetTexture("_BaseMap", PerforatedTexture());
                        m.SetTextureScale("_BaseMap", Vector2.one * (1000f / (s.holeSpacingMm * GrilleHolesPerTile)));
                        break;
                    case "Chrome":                      // also the reflector seen through the discs
                        NoLightDots(m);
                        break;
                    case "SpotPink":
                    case "SpotYellow":
                    case "SpotBlue":                    // colored acrylic disc: the lamp behind it shows through
                        SetAcrylic(m, s.spotDiscOpacity);
                        NoLightDots(m);
                        SetEmission(m, look.emission, SpotGlowMap());
                        break;
                    case "FrontArt":                    // printed surfaces: picture on 0..1 UVs, glowing a little
                    case "SideArt":                     // so it still reads on the dark stage
                    case "MarqueeSideArt":
                    case "MonitorPanel":
                    case "SpeakerCone":
                    case "FloorMatArt":
                        var art = PrintedPicture(look.name);
                        m.SetTexture("_BaseMap", art);
                        SetEmission(m, look.emission, art);
                        break;
                    case "MarqueeArt":
                        // picture fills the panel's width; a little is cropped off its top and bottom
                        var pic = s.marqueePicture;
                        if (pic != null)
                        {
                            m.SetTexture("_BaseMap", pic);
                            m.SetTexture("_MainTex", pic);      // the old name of the same slot: keeps no other picture
                            SetEmission(m, Color.white * s.marqueeGlow, pic);
                            float v = MarqueeCropV(pic);
                            m.SetTextureScale("_BaseMap", new Vector2(1f, v));
                            m.SetTextureOffset("_BaseMap", new Vector2(0f, (1f - v) / 2f));
                        }
                        else SetEmission(m, s.marqueeGlowWithoutPicture, null);
                        break;
                }
                EditorUtility.SetDirty(m);
            }
            ApplySsao(s);
        }

        /// <summary>Backlight falloff in front of the marquee's picture: black with alpha, unlit. Its Tint's alpha sets how
        /// strong it is (kept when this runs again).</summary>
        static Material MarqueeShade()
        {
            string path = $"{Dir}/MarqueeShade.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null)
            {
                m = new Material(Shader.Find("Sprites/Default"));
                AssetDatabase.CreateAsset(m, path);
            }
            m.mainTexture = PrintedPicture("MarqueeShade");
            EditorUtility.SetDirty(m);
            return m;
        }

        /// <summary>Turns off the highlight each light in the scene makes (small bright dots on something this glossy);
        /// the surroundings still reflect.</summary>
        static void NoLightDots(Material m)
        {
            m.SetFloat("_SpecularHighlights", 0f);
            m.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
        }

        /// <summary>See-through Lit material that keeps its full highlights and glow.</summary>
        static void SetAcrylic(Material m, float opacity)
        {
            var c = m.GetColor("_BaseColor");
            c.a = opacity;
            m.SetColor("_BaseColor", c);
            m.SetFloat("_Surface", 1f);
            m.SetFloat("_Blend", 0f);
            m.SetFloat("_BlendModePreserveSpecular", 1f);
            m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.One);
            m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
            m.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZWrite", 0f);
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.EnableKeyword("_ALPHAPREMULTIPLY_ON");
            m.SetOverrideTag("RenderType", "Transparent");
            m.SetShaderPassEnabled("DepthOnly", false);
            m.SetShaderPassEnabled("ShadowCaster", false);
            m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
        }

        /// <summary>
        /// Picture for a printed surface of the cabinet. Drawn by a script outside Unity (original patterns); the size
        /// and shape of each one belong to the model's sheet, so they are picked by material name, not in the settings.
        /// </summary>
        static Texture2D PrintedPicture(string material)
        {
            string file = material == "FrontArt" ? "CabinetFront"
                : material == "SideArt" ? "CabinetSide"
                : material == "MarqueeSideArt" ? "CabinetMarqueeSide"
                : material == "MarqueeShade" ? "CabinetMarqueeShade"
                : material == "MonitorPanel" ? "CabinetMonitor"
                : material == "FloorMatArt" ? "CabinetMat"
                : "CabinetSpeaker";
            string path = $"Assets/Art/Textures/{file}.png";
            var imp = AssetImporter.GetAtPath(path) as TextureImporter;
            if (imp == null)
            {
                Debug.LogWarning("CABINETLOOK no picture at " + path);
                return null;
            }
            // sharp when seen at a slant, compressed without visible blocks in the fine lines
            if (imp.wrapMode != TextureWrapMode.Clamp ||
                imp.anisoLevel != 8 || imp.textureCompression != TextureImporterCompression.CompressedHQ)
            {
                imp.wrapMode = TextureWrapMode.Clamp;
                imp.mipmapEnabled = true;
                imp.filterMode = FilterMode.Trilinear;
                imp.anisoLevel = 8;
                imp.textureCompression = TextureImporterCompression.CompressedHQ;
                imp.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        /// <summary>Glow of a lit spotlight disc: a hot spot where the lamp is, fading toward the rim.</summary>
        static Texture2D SpotGlowMap()
        {
            string path = "Assets/Art/Textures/SpotGlow.png";
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (tex != null) return tex;
            Directory.CreateDirectory("Assets/Art/Textures");
            const int n = 128;
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false);
            var px = new Color[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = (x + 0.5f) / n * 2f - 1f, dy = (y + 0.5f) / n * 2f - 1f;
                    float d2 = dx * dx + dy * dy;                                          // 1 at the rim
                    float v = 0.28f + 0.20f * Mathf.Exp(-d2 * 2.5f) + 0.52f * Mathf.Exp(-d2 * 18f);
                    px[y * n + x] = new Color(v, v, v, 1f);
                }
            t.SetPixels(px);
            File.WriteAllBytes(path, t.EncodeToPNG());
            Object.DestroyImmediate(t);
            AssetDatabase.ImportAsset(path);
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            imp.wrapMode = TextureWrapMode.Clamp;
            imp.mipmapEnabled = true;
            imp.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        static Material MaterialFor(string name)
        {
            string path = $"{Dir}/{name}.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m != null) return m;
            m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            AssetDatabase.CreateAsset(m, path);
            return m;
        }

        static void SetEmission(Material m, Color emission, Texture2D map)
        {
            m.SetTexture("_EmissionMap", map);
            if (emission.maxColorComponent > 0f)
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", emission);
                // not None: URP's material validation turns _EMISSION off unless a GI flag says the material emits
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            }
            else
            {
                m.DisableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", Color.black);
            }
        }

        /// <summary>Hairline brushed-metal normal map: fine lines along one direction, made from a height map.</summary>
        static Texture2D BrushedNormalMap()
        {
            string path = "Assets/Art/Textures/BrushedMetal.png";
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (tex != null)
            {
                SetBrushedImport(path);
                return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            }
            Directory.CreateDirectory("Assets/Art/Textures");
            const int n = 512;
            var rnd = new System.Random(316);
            var row = new float[n];
            for (int y = 0; y < n; y++) row[y] = (float)rnd.NextDouble();
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false);
            var px = new Color[n * n];
            for (int y = 0; y < n; y++)
            {
                // each row gets its own height, softly blended with neighbours, plus a little grain along x
                float h = (row[y] * 0.6f + row[(y + 1) % n] * 0.2f + row[(y + n - 1) % n] * 0.2f);
                for (int x = 0; x < n; x++)
                {
                    float grain = Mathf.PerlinNoise(x * 0.02f, y * 0.9f) * 0.25f;
                    float v = Mathf.Clamp01(h * 0.75f + grain);
                    px[y * n + x] = new Color(v, v, v, 1f);
                }
            }
            t.SetPixels(px);
            File.WriteAllBytes(path, t.EncodeToPNG());
            Object.DestroyImmediate(t);
            AssetDatabase.ImportAsset(path);
            SetBrushedImport(path);
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        /// <summary>
        /// Import settings for the hairline map: gentle slopes (real hairline finish only shows its grain up close)
        /// and anisotropic, trilinear filtering, so the fine lines fade into a soft sheen at a distance instead of
        /// shimmering. Reapplied if they differ, so older imports get them too.
        /// </summary>
        static void SetBrushedImport(string path)
        {
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            if (imp.textureType == TextureImporterType.NormalMap && imp.convertToNormalmap &&
                Mathf.Approximately(imp.heightmapScale, 0.01f) && imp.anisoLevel == 8 &&
                imp.filterMode == FilterMode.Trilinear && imp.mipmapEnabled)
                return;
            imp.textureType = TextureImporterType.NormalMap;
            imp.convertToNormalmap = true;
            imp.heightmapScale = 0.01f;
            imp.wrapMode = TextureWrapMode.Repeat;
            imp.mipmapEnabled = true;
            imp.filterMode = FilterMode.Trilinear;
            imp.anisoLevel = 8;
            imp.SaveAndReimport();
        }

        /// <summary>Speaker grille: light metal with a square grid of round holes (dark), 16 x 16 per tile.</summary>
        static Texture2D PerforatedTexture()
        {
            string path = "Assets/Art/Textures/PerforatedGrille.png";
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (tex != null) return tex;
            Directory.CreateDirectory("Assets/Art/Textures");
            const int n = 256, holes = GrilleHolesPerTile;
            const float cell = n / (float)holes, radius = cell * 0.34f;
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false);
            var px = new Color[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float cx = (x % cell) - cell / 2 + 0.5f, cy = (y % cell) - cell / 2 + 0.5f;
                    float d = Mathf.Sqrt(cx * cx + cy * cy);
                    float hole = Mathf.Clamp01((radius - d) / 1.2f + 0.5f);   // soft edge, 1 = inside the hole
                    float v = Mathf.Lerp(1f, 0.08f, hole);
                    px[y * n + x] = new Color(v, v, v, 1f);
                }
            t.SetPixels(px);
            File.WriteAllBytes(path, t.EncodeToPNG());
            Object.DestroyImmediate(t);
            AssetDatabase.ImportAsset(path);
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            imp.wrapMode = TextureWrapMode.Repeat;
            imp.mipmapEnabled = true;
            imp.anisoLevel = 4;
            imp.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        /// <summary>Adds URP's SSAO to every URP renderer in the project (once) and sets its values from the settings.</summary>
        static void ApplySsao(CabinetLookSettings s)
        {
            foreach (string guid in AssetDatabase.FindAssets("t:UniversalRendererData"))
            {
                var data = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(AssetDatabase.GUIDToAssetPath(guid));
                if (data == null) continue;
                var ssao = (ScreenSpaceAmbientOcclusion)data.rendererFeatures.Find(f => f is ScreenSpaceAmbientOcclusion);
                if (ssao == null)
                {
                    ssao = ScriptableObject.CreateInstance<ScreenSpaceAmbientOcclusion>();
                    ssao.name = "SSAO";
                    AssetDatabase.AddObjectToAsset(ssao, data);
                    data.rendererFeatures.Add(ssao);
                    var so = new SerializedObject(data);
                    var map = so.FindProperty("m_RendererFeatureMap");
                    AssetDatabase.TryGetGUIDAndLocalFileIdentifier(ssao, out _, out long id);
                    map.arraySize++;
                    map.GetArrayElementAtIndex(map.arraySize - 1).longValue = id;
                    so.ApplyModifiedProperties();
                    Debug.Log("CABINETLOOK SSAO added to " + data.name);
                }
                // Quality: blue-noise sampling leaves a fixed dither pattern on screen ("a smudge that follows the
                // view"), so use interleaved-gradient sampling with the bilateral (High) blur, full resolution and
                // the best normal reconstruction.
                var fs = new SerializedObject(ssao);
                fs.FindProperty("m_Settings.Intensity").floatValue = s.ssaoIntensity;
                fs.FindProperty("m_Settings.Radius").floatValue = s.ssaoRadius;
                fs.FindProperty("m_Settings.DirectLightingStrength").floatValue = s.ssaoDirectLighting;
                // enum orders in URP 17: AOMethod BlueNoise 0, InterleavedGradient 1; Samples High 0, Medium 1,
                // Low 2; BlurQuality High 0 (bilateral); NormalSamples Low 0, Medium 1, High 2
                fs.FindProperty("m_Settings.AOMethod").intValue = 1;
                fs.FindProperty("m_Settings.Samples").intValue = 2 - (int)s.ssaoSamples;
                fs.FindProperty("m_Settings.BlurQuality").intValue = 0;
                fs.FindProperty("m_Settings.NormalSamples").intValue = 2;
                fs.FindProperty("m_Settings.Downsample").boolValue = false;
                bool changed = fs.ApplyModifiedProperties();
                if (ssao.isActive != s.ssaoEnabled) { ssao.SetActive(s.ssaoEnabled); changed = true; }
                if (changed) EditorUtility.SetDirty(data);
            }
        }
    }
}
