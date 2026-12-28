using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace VRDanceManiax.EditorTools
{
    /// <summary>
    /// Every value CabinetLook uses, in one asset (Assets/Art/CabinetLookSettings.asset) to tune in the inspector.
    /// Changes go to the cabinet materials right away, also in play mode, and stay when the play scene is rebuilt.
    /// Colors are sRGB (what the color picker shows).
    /// </summary>
    [CreateAssetMenu(menuName = "VRDanceManiax/Cabinet Look Settings", fileName = "CabinetLookSettings")]
    public class CabinetLookSettings : ScriptableObject
    {
        [Serializable]
        public class MaterialLook
        {
            [Tooltip("Material name in the Blender model.")]
            public string name;
            public Color color = Color.white;
            [Range(0f, 1f)] public float metallic;
            [Range(0f, 1f)] public float smoothness = 0.5f;
            [Tooltip("Glow color (black = no glow). HDR: above 1 glows brighter and blooms.")]
            [ColorUsage(false, true)] public Color emission = Color.black;

            public MaterialLook(string name, Color color, float metallic, float smoothness, Color? emission = null)
            {
                this.name = name; this.color = color; this.metallic = metallic; this.smoothness = smoothness;
                this.emission = emission ?? Color.black;
            }
        }

        [Tooltip("One entry per material of the cabinet model.")]
        public List<MaterialLook> materials = Defaults();

        [Header("Brushed stainless (material Stainless)")]
        [Tooltip("How many times the hairline pattern repeats per meter (higher = finer lines).")]
        [Range(1f, 40f)] public float brushedTiling = 10f;
        [Tooltip("Depth of the hairline grain. Keep it low: real brushed steel only shows it up close.")]
        [Range(0f, 1f)] public float brushedStrength = 0.2f;

        [Header("Speaker grille (material SpeakerGrille)")]
        [Tooltip("Distance between the grille holes, in millimeters.")]
        [Range(2f, 15f)] public float holeSpacingMm = 5f;

        [Header("Marquee (material MarqueeArt)")]
        [Tooltip("Picture on the marquee (in git, so only artwork that may be shared).")]
        public Texture2D marqueePicture;
        [Tooltip("Backlight strength of the picture.")]
        [Range(0f, 4f)] public float marqueeGlow = 1.5f;
        [Tooltip("Glow color when there is no picture.")]
        [ColorUsage(false, true)] public Color marqueeGlowWithoutPicture = new Color(0.98f, 0.85f, 0.65f);

        [Header("Spotlight discs (materials SpotPink, SpotYellow, SpotBlue)")]
        [Tooltip("How much the colored acrylic hides the lamp behind it (0 = clear, 1 = solid).")]
        [Range(0.1f, 1f)] public float spotDiscOpacity = 0.72f;

        [Header("SSAO (contact shadows in gaps and corners)")]
        [Tooltip("Off removes the effect entirely (no cost).")]
        public bool ssaoEnabled = true;
        [Range(0f, 4f)] public float ssaoIntensity = 1.2f;
        [Tooltip("How far it looks for nearby surfaces (m). Small values give tight contact shadows with little " +
                 "noise; large values spread the samples and show a screen-fixed noise pattern.")]
        [Range(0.01f, 0.5f)] public float ssaoRadius = 0.05f;
        [Range(0f, 1f)] public float ssaoDirectLighting = 0.3f;
        [Tooltip("More samples = smoother, a little more GPU time. Low 4, Medium 8, High 12.")]
        public SsaoSamples ssaoSamples = SsaoSamples.High;

        public enum SsaoSamples { Low, Medium, High }

        static List<MaterialLook> Defaults() => new List<MaterialLook>
        {
            new MaterialLook("CabinetFront", new Color(0.05f, 0.05f, 0.06f), 0.15f, 0.62f),
            new MaterialLook("CabinetSide", new Color(0.88f, 0.89f, 0.91f), 0.0f, 0.42f),
            new MaterialLook("FramePaint", new Color(0.62f, 0.42f, 0.90f), 0.45f, 0.5f, new Color(0.050f, 0.026f, 0.105f)),
            new MaterialLook("Stainless", new Color(0.72f, 0.73f, 0.75f), 1.0f, 0.7f),
            new MaterialLook("SilverRim", new Color(0.92f, 0.92f, 0.94f), 1.0f, 0.5f),
            new MaterialLook("Chrome", new Color(0.84f, 0.85f, 0.87f), 1.0f, 0.93f),      // polished spotlight tubes
            new MaterialLook("BlackPlastic", new Color(0.04f, 0.04f, 0.045f), 0.0f, 0.35f),
            new MaterialLook("PodShell", new Color(0.74f, 0.75f, 0.75f), 0.0f, 0.5f),
            new MaterialLook("PodDark", new Color(0.03f, 0.03f, 0.035f), 0.0f, 0.75f),
            new MaterialLook("PodLight", new Color(0.95f, 0.96f, 1.0f), 0.0f, 0.92f, new Color(0.9f, 0.92f, 1f) * 0.15f),
            new MaterialLook("SensorLens", new Color(0.01f, 0.01f, 0.012f), 0.0f, 0.95f),
            new MaterialLook("MonitorPanel", Color.white, 0.0f, 0.92f, new Color(0.4f, 0.4f, 0.4f)),
            new MaterialLook("MarqueePanel", new Color(0.98f, 0.88f, 0.70f), 0.0f, 0.6f, new Color(0.98f, 0.85f, 0.65f) * 1.4f),
            new MaterialLook("MarqueeArt", Color.white, 0.0f, 0.75f),
            new MaterialLook("SpeakerGrille", new Color(0.10f, 0.10f, 0.11f), 0.6f, 0.35f),
            new MaterialLook("FloorMat", new Color(0.26f, 0.22f, 0.34f), 0.0f, 0.22f),
            // printed surfaces (pictures: CabinetLook.PrintedPicture) and the parts around them; faint glow for the dark stage
            new MaterialLook("FrontArt", new Color(1f, 1f, 1f), 0f, 0.55f, new Color(0.3f, 0.3f, 0.3f)),
            new MaterialLook("SideArt", new Color(1f, 1f, 1f), 0f, 0.42f, new Color(0.22f, 0.22f, 0.22f)),
            new MaterialLook("MarqueeSideArt", new Color(1f, 1f, 1f), 0f, 0.5f, new Color(0.7f, 0.7f, 0.7f)),
            new MaterialLook("SpeakerCone", new Color(1f, 1f, 1f), 0f, 0.3f, new Color(0.35f, 0.35f, 0.35f)),
            new MaterialLook("FloorMatArt", new Color(1f, 1f, 1f), 0f, 0.38f, new Color(0.18f, 0.18f, 0.18f)),
            new MaterialLook("SpeakerShell", new Color(0.13f, 0.13f, 0.14f), 0f, 0.55f, new Color(0.004f, 0.004f, 0.005f)),
            new MaterialLook("BracketPaint", new Color(0.17f, 0.18f, 0.2f), 0.2f, 0.45f, new Color(0.006f, 0.006f, 0.008f)),
            new MaterialLook("DecalPurple", new Color(0.408f, 0.275f, 0.698f), 0f, 0.55f, new Color(0.042f, 0.018f, 0.134f)),
            new MaterialLook("DecalWhite", new Color(0.925f, 0.925f, 0.95f), 0f, 0.55f, new Color(0.251f, 0.251f, 0.267f)),
            new MaterialLook("DecalBlack", new Color(0.035f, 0.035f, 0.05f), 0f, 0.55f),
            new MaterialLook("DecalGray", new Color(0.62f, 0.62f, 0.68f), 0f, 0.55f, new Color(0.103f, 0.103f, 0.126f)),
            new MaterialLook("PerforatedMesh", new Color(0.12f, 0.12f, 0.13f), 0.7f, 0.4f),
            new MaterialLook("ButtonSelect", new Color(1.0f, 0.93f, 0.6f), 0.0f, 0.5f),   // 0.85 glared in the headset
            new MaterialLook("ButtonStart", new Color(0.97f, 0.97f, 0.97f), 0.0f, 0.5f),
            new MaterialLook("SpotPink", new Color(0.95f, 0.45f, 0.75f), 0.0f, 0.8f, new Color(0.95f, 0.45f, 0.75f) * 0.9f),
            new MaterialLook("SpotYellow", new Color(0.98f, 0.86f, 0.35f), 0.0f, 0.8f, new Color(0.98f, 0.86f, 0.35f) * 0.9f),
            new MaterialLook("SpotBlue", new Color(0.45f, 0.62f, 0.98f), 0.0f, 0.8f, new Color(0.45f, 0.62f, 0.98f) * 0.9f),
        };

        // apply edits to the materials as they happen (after the inspector finishes this change)
        void OnValidate()
        {
            EditorApplication.delayCall -= ApplyLater;
            EditorApplication.delayCall += ApplyLater;
        }

        void ApplyLater()
        {
            if (this != null) CabinetLook.ApplyMaterials(this);
        }
    }
}
