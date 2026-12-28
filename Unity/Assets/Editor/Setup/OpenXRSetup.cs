using System.Linq;
using UnityEditor;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;

namespace VRDanceManiax.EditorTools
{
    /// <summary>
    /// Turns on OpenXR for Windows (PC VR: Link / Air Link / Virtual Desktop) and the Quest controller profiles.
    /// Same as ticking OpenXR in Project Settings > XR Plug-in Management and adding the interaction profiles.
    /// </summary>
    public static class OpenXRSetup
    {
        static readonly string[] Profiles =
        {
            "OculusTouchControllerProfile",          // Quest 2 / Quest 3 controllers via the Oculus Touch profile
            "MetaQuestTouchPlusControllerProfile",   // Quest 3 Touch Plus controllers
        };

        [MenuItem("VRDanceManiax/Setup/Enable OpenXR (Windows)")]
        public static void Run()
        {
            const BuildTargetGroup group = BuildTargetGroup.Standalone;

            if (!EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.k_SettingsKey, out XRGeneralSettingsPerBuildTarget perTarget))
            {
                if (!AssetDatabase.IsValidFolder("Assets/XR")) AssetDatabase.CreateFolder("Assets", "XR");
                perTarget = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                AssetDatabase.CreateAsset(perTarget, "Assets/XR/XRGeneralSettingsPerBuildTarget.asset");
                EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, perTarget, true);
            }
            if (!perTarget.HasSettingsForBuildTarget(group)) perTarget.CreateDefaultSettingsForBuildTarget(group);
            if (!perTarget.HasManagerSettingsForBuildTarget(group)) perTarget.CreateDefaultManagerSettingsForBuildTarget(group);

            var general = perTarget.SettingsForBuildTarget(group);
            general.InitManagerOnStart = true;
            var manager = perTarget.ManagerSettingsForBuildTarget(group);
            bool ok = XRPackageMetadataStore.AssignLoader(manager, typeof(OpenXRLoader).FullName, group);
            Debug.Log($"OPENXR loader assigned: {ok}");

            // in batchmode the feature list is only filled in after a refresh (the settings window normally does this)
            UnityEditor.XR.OpenXR.Features.FeatureHelpers.RefreshFeatures(group);
            var settings = OpenXRSettings.GetSettingsForBuildTargetGroup(group);
            if (settings == null)
            {
                Debug.LogError("OPENXR no OpenXR settings for Standalone");
                return;
            }
            var all = settings.GetFeatures<OpenXRFeature>();
            Debug.Log($"OPENXR features available: {string.Join(", ", all.Select(f => f.GetType().Name))}");
            foreach (var f in all)
            {
                if (Profiles.Contains(f.GetType().Name))
                {
                    f.enabled = true;
                    Debug.Log($"OPENXR enabled {f.GetType().Name}");
                }
            }
            EditorUtility.SetDirty(settings);
            EditorUtility.SetDirty(manager);
            EditorUtility.SetDirty(general);
            AssetDatabase.SaveAssets();
            Debug.Log("OPENXR_OK");
        }
    }
}
