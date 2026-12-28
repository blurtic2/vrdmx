using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.XR.Management;

namespace VRDanceManiax
{
    /// <summary>
    /// Command line of the built app. "-desktop" starts it without VR even when a headset is connected (for watching
    /// recordings): SteamVR is not started and DesktopTester finds no headset.
    /// </summary>
    public static class LaunchOptions
    {
        public const string Desktop = "-desktop";

        /// <summary>A built app started for VR (without -desktop): finding no headset is then worth a word.</summary>
#if UNITY_EDITOR
        public static bool WantsVR => false;
#else
        public static bool WantsVR => !Asked;

        static bool Asked => Array.IndexOf(Environment.GetCommandLineArgs(), Desktop) >= 0;

        // XR Plug-in Management looks for the headset when the assemblies are loaded, and starts it before the splash
        // screen, unless InitManagerOnStart is off. A built app can only read that, so the saved field behind it is set. Its
        // settings are not there yet at SubsystemRegistration; which of the two comes first here is not fixed.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void KeepOff()
        {
            if (!Asked) return;
            var xr = XRGeneralSettings.Instance;
            var field = typeof(XRGeneralSettings).GetField("m_InitManagerOnStart", BindingFlags.NonPublic | BindingFlags.Instance);
            if (xr != null && field != null) field.SetValue(xr, false);
            bool found = xr != null && xr.Manager != null && xr.Manager.activeLoader != null;
            if (found) xr.Manager.DeinitializeLoader();
            Debug.Log($"LAUNCH desktop mode (settings {xr != null}, field {field != null}, headset was found already {found})");
        }

        // for the log file: why the app is or is not in VR
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Report()
        {
            var manager = XRGeneralSettings.Instance != null ? XRGeneralSettings.Instance.Manager : null;
            Debug.Log($"LAUNCH VR loaders {(manager != null ? manager.activeLoaders.Count : -1)}, running {(manager != null && manager.activeLoader != null ? manager.activeLoader.name : "none")}");
        }
#endif
    }
}
