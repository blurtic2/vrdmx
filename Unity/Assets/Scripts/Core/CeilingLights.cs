using System.Collections.Generic;
using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// Indoor fluorescent ceiling: a grid of soft point lights over the play area (optionally with the glowing
    /// fixture panels themselves shown), and an optional brighter flat ambient. Light comes evenly from above
    /// instead of from one spot.
    ///
    /// The fixtures and lights are made by this component (not saved in the scene) and follow the inspector values
    /// right away, also in edit mode and while playing.
    /// </summary>
    [ExecuteAlways]
    public class CeilingLights : MonoBehaviour
    {
        [Header("Layout (relative to this object)")]
        [Tooltip("Fixtures across (x) and front to back (z).")]
        [Range(1, 6)] public int columns = 3;
        [Range(1, 6)] public int rows = 2;
        [Tooltip("Distance between fixtures across (x) and front to back (z), m.")]
        public Vector2 spacing = new Vector2(1.2f, 1.4f);
        [Tooltip("Center of the grid on the floor (x, z). The play area is around z -1; the cabinet front around z -0.6.")]
        public Vector2 center = new Vector2(0f, -0.3f);
        [Tooltip("Ceiling height, m.")]
        [Range(2.4f, 6f)] public float height = 3.2f;
        [Tooltip("Fixture size: length (along x), width, m.")]
        public Vector2 fixtureSize = new Vector2(1.2f, 0.14f);

        [Header("Light")]
        public Color color = new Color(0.94f, 0.97f, 1f);
        [Tooltip("Light of each fixture.")]
        [Range(0f, 5f)] public float intensity = 0.5f;
        [Range(1f, 15f)] public float range = 7f;
        [Tooltip("Show the glowing fixture panels themselves. Off: only their light (the ceiling stays dark).")]
        public bool showFixtures = false;
        [Tooltip("Brightness of the fixtures themselves (HDR, blooms above 1).")]
        [Range(0f, 8f)] public float glow = 2.5f;

        [Header("Ambient (the whole room)")]
        [Tooltip("Set the scene's flat ambient light: the soft light a bright room bounces everywhere. " +
                 "Off: the scene's own value.")]
        public bool setAmbient = true;
        public Color ambient = new Color(0.12f, 0.125f, 0.14f);

        readonly List<Light> _lights = new List<Light>();
        readonly List<Transform> _fixtures = new List<Transform>();
        Material _glowMat;
        Color _sceneAmbient;
        bool _ambientSaved;
        int _builtHash;

        void OnEnable()
        {
            _sceneAmbient = RenderSettings.ambientLight;
            _ambientSaved = true;
            _builtHash = 0;
            Apply();
        }

        void OnDisable()
        {
            Clear();
            if (_ambientSaved) RenderSettings.ambientLight = _sceneAmbient;
            if (_glowMat != null) DestroyImmediate(_glowMat);
        }

        void OnValidate() { if (isActiveAndEnabled) _builtHash = 0; }

        void Update() => Apply();

        void Apply()
        {
            int hash = columns * 31 + rows;
            if (hash != _builtHash || _lights.Count != columns * rows || _lights.Exists(l => l == null)) Build();
            _builtHash = hash;

            if (_glowMat == null) _glowMat = MakeGlowMaterial();
            _glowMat.color = color * glow;

            int i = 0;
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < columns; c++, i++)
                {
                    float x = center.x + (c - (columns - 1) * 0.5f) * spacing.x;
                    float z = center.y + (r - (rows - 1) * 0.5f) * spacing.y;
                    var f = _fixtures[i];
                    f.localPosition = new Vector3(x, height, z);
                    f.localScale = new Vector3(fixtureSize.x, 0.03f, fixtureSize.y);
                    var mr = f.GetComponent<MeshRenderer>();
                    if (mr.enabled != showFixtures) mr.enabled = showFixtures;
                    var l = _lights[i];
                    l.transform.localPosition = new Vector3(x, height - 0.1f, z);
                    l.color = color;
                    l.intensity = intensity;
                    l.range = range;
                }
            if (setAmbient) RenderSettings.ambientLight = ambient;
            else if (_ambientSaved) RenderSettings.ambientLight = _sceneAmbient;
        }

        void Build()
        {
            Clear();
            if (_glowMat == null) _glowMat = MakeGlowMaterial();
            for (int n = 0; n < columns * rows; n++)
            {
                var f = GameObject.CreatePrimitive(PrimitiveType.Cube);
                f.name = "Fixture_" + n;
                f.hideFlags = HideFlags.DontSave;
                DestroyImmediate(f.GetComponent<Collider>());
                f.transform.SetParent(transform, false);
                var mr = f.GetComponent<MeshRenderer>();
                mr.sharedMaterial = _glowMat;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                _fixtures.Add(f.transform);

                var l = new GameObject("FixtureLight_" + n).AddComponent<Light>();
                l.gameObject.hideFlags = HideFlags.DontSave;
                l.transform.SetParent(transform, false);
                l.type = LightType.Point;
                l.shadows = LightShadows.None;
                _lights.Add(l);
            }
            // the reflection probe captured the room before the fixtures existed
            if (Application.isPlaying)
                foreach (var p in FindObjectsByType<ReflectionProbe>(FindObjectsSortMode.None))
                    if (p.mode == UnityEngine.Rendering.ReflectionProbeMode.Realtime) p.RenderProbe();
        }

        void Clear()
        {
            foreach (var f in _fixtures) if (f != null) DestroyImmediate(f.gameObject);
            foreach (var l in _lights) if (l != null) DestroyImmediate(l.gameObject);
            _fixtures.Clear();
            _lights.Clear();
            // leftovers (e.g. after a script reload)
            for (int i = transform.childCount - 1; i >= 0; i--)
            {
                var c = transform.GetChild(i);
                if (c.name.StartsWith("Fixture")) DestroyImmediate(c.gameObject);
            }
        }

        static Material MakeGlowMaterial()
        {
            var shader = Shader.Find("Universal Render Pipeline/Unlit");
            return new Material(shader) { name = "CeilingFixtureGlow", hideFlags = HideFlags.DontSave };
        }
    }
}
