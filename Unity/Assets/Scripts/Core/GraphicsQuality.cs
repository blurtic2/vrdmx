using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace VRDanceManiax
{
    /// <summary>
    /// Graphics quality in three steps, set in the settings menu (Advanced) and kept with the other settings:
    ///  - Low:    80% resolution, no anti-aliasing, no post-processing (no bloom or tonemapping)
    ///  - Medium: full resolution, 2x MSAA, post-processing
    ///  - High:   full resolution, 4x MSAA, post-processing
    /// The first run picks one from the graphics card's memory (Guess); after that it is the player's choice.
    ///
    /// It changes the active URP asset's render scale and MSAA, and post-processing on the main camera. In the
    /// editor the asset's values are put back when play mode ends, so the asset file is not changed.
    /// A video render of a replay does not depend on it (ReplayRender uses its own anti-aliasing and post-processing
    /// and renders into a texture at full scale), except for the render scale, which ReplayRender lifts while it runs.
    /// </summary>
    public static class GraphicsQuality
    {
        public enum Level { Low, Medium, High }

        public static Level Current { get; private set; } = Level.High;

        /// <summary>Whether cameras use post-processing at the current step (the replay's camera follows this too).</summary>
        public static bool PostProcessing => Current != Level.Low;

        static bool _suspended;
        static Camera _view;            // the main camera, also while a replay has it switched off (Camera.main is null then)

        /// <summary>The step for this PC on the first run: by the graphics card's memory. Under 6 GB (which also
        /// covers graphics built into the processor, as they report little memory of their own): Low; under
        /// 10 GB: Medium; otherwise High.</summary>
        public static Level Guess()
        {
            int mb = SystemInfo.graphicsMemorySize;
            if (mb <= 0) return Level.Medium;            // unknown
            if (mb < 6 * 1024) return Level.Low;
            if (mb < 10 * 1024) return Level.Medium;
            return Level.High;
        }

        public static void Apply(Level level)
        {
            Current = level;
            Refresh();
        }

        /// <summary>True while a video render runs: full resolution whatever the step (the render's own
        /// anti-aliasing and post-processing are set by ReplayRender).</summary>
        public static void Suspend(bool on)
        {
            _suspended = on;
            Refresh();
        }

        static void Refresh()
        {
            var asset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
#if UNITY_EDITOR
            if (asset != null && !Remember(asset)) asset = null;
#endif
            if (asset != null)
            {
                asset.renderScale = _suspended || Current != Level.Low ? 1f : 0.8f;
                asset.msaaSampleCount = Current == Level.High ? 4 : Current == Level.Medium ? 2 : 1;
            }
            var cam = Camera.main;
            if (cam != null) _view = cam;
            var data = _view != null ? _view.GetComponent<UniversalAdditionalCameraData>() : null;
            if (data != null) data.renderPostProcessing = PostProcessing;
        }

#if UNITY_EDITOR
        // The asset's own values, kept in SessionState: static fields are lost when scripts compile during play, and the
        // changed values would then be taken for the asset's own and end up in its file.
        const string Kept = "VRDanceManiax.GraphicsQuality.";

        /// <summary>Keeps the asset's own values before the first change. False when not playing: then nothing may change.</summary>
        static bool Remember(UniversalRenderPipelineAsset asset)
        {
            if (!Application.isPlaying) return false;
            string path = UnityEditor.AssetDatabase.GetAssetPath(asset);
            if (UnityEditor.SessionState.GetString(Kept + "asset", "") == path) return true;
            Restore();
            UnityEditor.SessionState.SetFloat(Kept + "scale", asset.renderScale);
            UnityEditor.SessionState.SetInt(Kept + "msaa", asset.msaaSampleCount);
            UnityEditor.SessionState.SetString(Kept + "asset", path);
            return true;
        }

        static void Restore()
        {
            string path = UnityEditor.SessionState.GetString(Kept + "asset", "");
            if (path == "") return;
            UnityEditor.SessionState.EraseString(Kept + "asset");
            var asset = UnityEditor.AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(path);
            if (asset == null) return;
            asset.renderScale = UnityEditor.SessionState.GetFloat(Kept + "scale", 1f);
            asset.msaaSampleCount = UnityEditor.SessionState.GetInt(Kept + "msaa", 1);
        }

        [UnityEditor.InitializeOnLoadMethod]
        static void RestoreAfterPlay() => UnityEditor.EditorApplication.playModeStateChanged += change =>
        {
            if (change == UnityEditor.PlayModeStateChange.EnteredEditMode) Restore();
        };
#endif

        public static string ToKey(Level l) => l == Level.Low ? "low" : l == Level.Medium ? "medium" : "high";

        public static bool TryParse(string key, out Level l)
        {
            l = key == "low" ? Level.Low : key == "medium" ? Level.Medium : Level.High;
            return key == "low" || key == "medium" || key == "high";
        }
    }
}
