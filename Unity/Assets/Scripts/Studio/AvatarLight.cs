using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace VRDanceManiax
{
    /// <summary>
    /// Lighting for the avatar only, so its toon (MToon10) materials read well on the dark stage without changing
    /// how the stage looks.
    ///
    /// Key light: one directional light that reaches only the avatar (URP rendering layer Avatar Layer, added to the
    /// avatar's renderers; the stage keeps the default layer). It is pinned as the scene's sun, so it stays URP's
    /// main light, which MToon takes its light/shade split from. Default direction: from the cabinet toward the
    /// player, a little from above, like the glow of the screen.
    ///
    /// Fill: not a second light. MToon10 in this URP's Forward+ path does not handle extra lights properly (a bright
    /// extra light made the front go dark), so the fill is ambient light given to the avatar's renderers only
    /// (custom light probe data): the scene's ambient plus a soft light from behind. MToon adds it as global
    /// illumination; with a high GI Equalization on the materials it spreads evenly over the avatar.
    /// Stage lights still reach the avatar.
    /// </summary>
    public class AvatarLight : MonoBehaviour
    {
        public Animator avatar;
        [Tooltip("URP rendering layer (0-31) used only by the avatar and the key light. 0 is everything's default.")]
        [Range(1, 31)] public int avatarLayer = 1;

        [Header("Key light")]
        [Range(0f, 4f)] public float intensity = 0.5f;
        public Color color = new Color(1f, 0.96f, 0.92f);
        [Tooltip("Direction the light travels, around the vertical (0 = toward the cabinet, 180 = from the cabinet " +
                 "toward the player).")]
        [Range(0f, 360f)] public float yaw = 180f;
        [Tooltip("How steeply it comes down (degrees).")]
        [Range(0f, 89f)] public float pitch = 25f;

        [Header("Fill (ambient for the avatar only)")]
        [Tooltip("Soft light coming from behind the avatar.")]
        [Range(0f, 4f)] public float fillIntensity = 0.1f;
        public Color fillColor = new Color(0.8f, 0.86f, 1f);
        [Tooltip("Where the fill comes from, relative to the key light's direction (180 = from straight behind).")]
        [Range(0f, 360f)] public float fillYawOffset = 180f;
        [Range(0f, 89f)] public float fillPitch = 35f;
        [Tooltip("Even light from all around, on top of the scene's own (dark) ambient.")]
        [Range(0f, 2f)] public float ambient = 0.15f;

        Light _light;
        float _nextScan;
        Renderer[] _renderers = new Renderer[0];
        MaterialPropertyBlock _block;
        readonly SphericalHarmonicsL2[] _sh = new SphericalHarmonicsL2[1];

        void OnEnable()
        {
            if (_light == null)
            {
                var go = new GameObject("Avatar Key Light");
                go.transform.SetParent(transform, false);
                _light = go.AddComponent<Light>();
                _light.type = LightType.Directional;
                _light.shadows = LightShadows.None;     // no shadow pass for the whole stage, cheaper in VR
            }
            _light.enabled = true;
            _block ??= new MaterialPropertyBlock();
            _nextScan = 0f;
        }

        void OnDisable()
        {
            if (_light != null) _light.enabled = false;
            foreach (var r in _renderers)
                if (r != null) { r.lightProbeUsage = LightProbeUsage.BlendProbes; r.SetPropertyBlock(null); }
        }

        void Update()
        {
            if (_light == null) return;
            // URP takes the brightest directional light as the main light unless a sun is set: pin the key light
            if (RenderSettings.sun != _light) RenderSettings.sun = _light;
            uint bit = 1u << avatarLayer;
            // URP takes the light's layers from its additional data (Light.renderingLayerMask alone is overwritten
            // from there and left the light on the Default layer: it lit the floor and the cabinet too)
            var urp = _light.GetUniversalAdditionalLightData();
            if ((uint)urp.renderingLayers != bit) urp.renderingLayers = (RenderingLayerMask)bit;
            _light.intensity = intensity;
            _light.color = color;
            _light.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);

            if (avatar == null) return;
            // the VRM first-person setup adds mesh copies at runtime: pick up new renderers now and then
            if (Time.unscaledTime >= _nextScan)
            {
                _nextScan = Time.unscaledTime + 1f;
                _renderers = avatar.GetComponentsInChildren<Renderer>(true);
                foreach (var r in _renderers)
                {
                    r.renderingLayerMask |= bit;
                    r.lightProbeUsage = LightProbeUsage.CustomProvided;
                }
            }

            // ambient for the avatar: scene ambient + even fill + a soft light from behind
            var sh = new SphericalHarmonicsL2();
            sh.AddAmbientLight(RenderSettings.ambientLight + Color.white * ambient);
            Vector3 fillTravel = Quaternion.Euler(fillPitch, yaw + fillYawOffset, 0f) * Vector3.forward;
            sh.AddDirectionalLight(-fillTravel, fillColor, fillIntensity);   // the direction the light comes from
            _sh[0] = sh;
            foreach (var r in _renderers)
            {
                if (r == null) continue;
                r.GetPropertyBlock(_block);
                _block.CopySHCoefficientArraysFrom(_sh);
                r.SetPropertyBlock(_block);
            }
        }
    }
}
