using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.XR.Management;
using UnityEngine;
using UnityEngine.XR.Management;

namespace VRDanceManiax.EditorTools
{
    /// <summary>
    /// Builds the Windows app for playing: VRDMX.exe with the MAME plugin, the READMEs and the licenses next to it, in
    /// Builds/Windows at the top of the repository (not in git). Recording and replay are in it. Recordings made with a built app stay in its folder across builds.
    /// </summary>
    public static class AppBuilder
    {
        const string ScenePath = "Assets/Scenes/Play.unity";
        const string AppName = "VRDMX";

        static string RepoRoot => Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
        static readonly string[] Kept = { "Recordings", "Avatars" };      // made while using the app

        public static string OutputFolder => Path.Combine(RepoRoot, "Builds", "Windows");

        [MenuItem("VRDanceManiax/Build App (Windows)", priority = 20)]
        public static void Build()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Debug.LogError("APPBUILD stop playing first");
                return;
            }
            if (!ArmModelImport.Ready)
                throw new BuildFailedException("the arm model is not imported: right-click HoloArms.vrm in " +
                                               "Assets/Resources/VRDanceManiax/HoloArms and choose Reimport");
            // start from an empty folder, so nothing from an older build is left in the package (but never delete
            // recordings made with it)
            if (System.Diagnostics.Process.GetProcessesByName(AppName).Length > 0)      // its files cannot be replaced
                throw new BuildFailedException($"{AppName}.exe is running: close it first");
            Directory.CreateDirectory(OutputFolder);
            foreach (var dir in Directory.GetDirectories(OutputFolder))
                if (Array.IndexOf(Kept, Path.GetFileName(dir)) < 0) Directory.Delete(dir, true);
            foreach (var file in Directory.GetFiles(OutputFolder)) File.Delete(file);

            BuildReport report;
            // Unity writes these while building, with the build's temporary contents, and leaves them like that
            var kept = new[] { "ProjectSettings/ProjectSettings.asset", "ProjectSettings/QualitySettings.asset" };
            var before = Array.ConvertAll(kept, File.ReadAllBytes);
            string xrPath = AssetDatabase.GetAssetPath(XRManager);
            var xrBefore = File.ReadAllBytes(xrPath);
            bool xrWasOff = SwitchXROn();
            try
            {
                report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { ScenePath },
                    locationPathName = Path.Combine(OutputFolder, AppName + ".exe"),
                    target = BuildTarget.StandaloneWindows64,
                    targetGroup = BuildTargetGroup.Standalone,
                    options = BuildOptions.None,
                });
            }
            finally
            {
                if (xrWasOff) { File.WriteAllBytes(xrPath, xrBefore); Import(xrPath); ResetXRPage(); }
                for (int i = 0; i < kept.Length; i++) File.WriteAllBytes(kept[i], before[i]);
            }
            var s = report.summary;
            if (s.result != BuildResult.Succeeded)
            {
                Debug.LogError($"APPBUILD {s.result}: {s.totalErrors} errors");
                return;
            }

            if (!HasXR()) throw new BuildFailedException("the built app has no VR loader");
            // debug information that Unity itself marks as not for shipping
            foreach (var dir in Directory.GetDirectories(OutputFolder))
                if (dir.EndsWith("_DoNotShip", StringComparison.Ordinal)) Directory.Delete(dir, true);

            foreach (var name in new[] { "init.lua", "plugin.json" })
            {
                string to = Path.Combine(OutputFolder, "plugins", "vrdmx", name);
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                File.Copy(Path.Combine(RepoRoot, "tools", "mame", "plugins", "vrdmx", name), to, true);
            }
            foreach (var name in new[] { "README.md", "README.ko.md", "README.ja.md", "LICENSE", "THIRD-PARTY-NOTICES.txt" })
                File.Copy(Path.Combine(RepoRoot, name), Path.Combine(OutputFolder, name), true);
            Directory.CreateDirectory(Path.Combine(OutputFolder, "docs", "images"));                 // the pictures in them
            foreach (var picture in Directory.GetFiles(Path.Combine(RepoRoot, "docs", "images")))
                File.Copy(picture, Path.Combine(OutputFolder, "docs", "images", Path.GetFileName(picture)), true);

            // watching recordings with a headset connected: start without VR (LaunchOptions). Unity asks for the OpenXR
            // runtime before any script runs, which could start SteamVR or wait for it, so it gets none to ask.
            File.WriteAllText(Path.Combine(OutputFolder, AppName + " (desktop).bat"),
                              $"@set XR_RUNTIME_JSON=none\r\n@start \"\" \"%~dp0{AppName}.exe\" {LaunchOptions.Desktop}\r\n");

            Debug.Log($"APPBUILD_OK {OutputFolder} ({s.totalTime.TotalSeconds:F0} s, {s.totalWarnings} warnings)");
        }

        // OpenXR may be switched off in the project (XR Plug-in Management) to work without the headset. A build made
        // then would have no VR and say nothing about it, so it is switched on for the build.

        const string LoaderPath = "Assets/XR/Loaders/OpenXRLoader.asset";

        static XRManagerSettings XRManager =>
            XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(BuildTargetGroup.Standalone)?.Manager;

        /// <summary>True when it was off.</summary>
        static bool SwitchXROn()
        {
            var manager = XRManager;
            if (manager == null) throw new BuildFailedException("no XR settings for Windows");
            if (manager.activeLoaders.Count > 0) return false;
            var loader = AssetDatabase.LoadAssetAtPath<XRLoader>(LoaderPath);
            if (loader == null || !manager.TryAddLoader(loader)) throw new BuildFailedException("cannot switch OpenXR on: " + LoaderPath);
            EditorUtility.SetDirty(manager);
            AssetDatabase.SaveAssetIfDirty(manager);
            // the build takes the imported copy, not what is in memory: without this it still had the old list
            Import(AssetDatabase.GetAssetPath(manager));
            ResetXRPage();
            return true;
        }

        /// <summary>An open XR Plug-in Management page keeps its own copy of the OpenXR check box and would put the old
        /// choice back (even while the app is being built): make it read the settings anew. The package has this only for itself.</summary>
        static void ResetXRPage() =>
            typeof(UnityEditor.XR.Management.Metadata.XRPackageMetadataStore)
                .GetMethod("ResetManagerUiIfAvailable", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                ?.Invoke(null, null);

        static void Import(string path) =>
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);

        /// <summary>Whether the built app has a VR loader in its settings (an app without one starts in desktop mode and
        /// says nothing). Reads the object "Standalone Providers" (XRManagerSettings): its name, three flags, then the
        /// number of loaders, each 4 bytes.</summary>
        static bool HasXR()
        {
            var data = File.ReadAllBytes(Path.Combine(OutputFolder, AppName + "_Data", "globalgamemanagers.assets"));
            var name = System.Text.Encoding.ASCII.GetBytes(XRManager.name);
            for (int i = 4; i + name.Length + 20 < data.Length; i++)
            {
                if (data[i] != name[0] || BitConverter.ToInt32(data, i - 4) != name.Length) continue;
                int k = 0;
                while (k < name.Length && data[i + k] == name[k]) k++;
                if (k == name.Length) return BitConverter.ToInt32(data, i + (name.Length + 3) / 4 * 4 + 12) > 0;
            }
            return false;
        }

        static void SaveXR(XRManagerSettings manager)
        {
            EditorUtility.SetDirty(manager);
            AssetDatabase.SaveAssetIfDirty(manager);
            // the build takes the imported copy, not what is in memory: without this it still had the old list
            AssetDatabase.ImportAsset(AssetDatabase.GetAssetPath(manager), ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
        }
    }
}
