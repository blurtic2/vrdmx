using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>The player's .vrm files for replays: in the Avatars folder next to the built app, or at the top of the
    /// repository.</summary>
    public static class AvatarFile
    {
        public static string Root => Path.GetFullPath(Application.isEditor
            ? Path.Combine(Application.dataPath, "..", "..", "Avatars") : Path.Combine(Application.dataPath, "..", "Avatars"));

        /// <summary>Names for the avatars that come with the app, where else a file's name stands: the default one
        /// (Darkness_Shibu.vrm in StreamingAssets) and the one whose arms are the player's arms in VR (DefaultAvatar). The
        /// other .vrm files in StreamingAssets/Avatars are "*" and their file name. No file of the Avatars folder can be
        /// called that.</summary>
        public const string BuiltIn = "*default", ArmModel = "*arms";

        const string DefaultFile = "Darkness_Shibu.vrm";       // what "*default" stands for
        static string BuiltInFolder => Path.Combine(Application.streamingAssetsPath, "Avatars");

        /// <summary>One that comes with the app and is a .vrm file (not the arm model).</summary>
        public static bool IsBuiltInFile(string name) => name != null && name.StartsWith("*") && name != ArmModel;

        static string PathOf(string name) => name == BuiltIn ? Path.Combine(BuiltInFolder, DefaultFile)
            : IsBuiltInFile(name) ? Path.Combine(BuiltInFolder, name.Substring(1)) : Path.Combine(Root, name);

        /// <summary>The file name to show for an avatar.</summary>
        public static string FileName(string name) => name == BuiltIn ? DefaultFile : IsBuiltInFile(name) ? name.Substring(1) : name;

        /// <summary>The .vrm files that come with the app: the default one first, then the others by name.</summary>
        public static List<string> BuiltIns()
        {
            var list = new List<string>();
            if (!Directory.Exists(BuiltInFolder)) return list;
            foreach (var f in Directory.GetFiles(BuiltInFolder, "*.vrm"))
            {
                string file = Path.GetFileName(f);
                if (!string.Equals(file, DefaultFile, StringComparison.OrdinalIgnoreCase)) list.Add("*" + file);
            }
            list.Sort(StringComparer.CurrentCultureIgnoreCase);
            list.Insert(0, BuiltIn);
            return list;
        }

        /// <summary>The names of the files in the folder, with ".vrm".</summary>
        public static List<string> All()
        {
            var list = new List<string>();
            if (!Directory.Exists(Root)) return list;
            foreach (var f in Directory.GetFiles(Root, "*.vrm")) list.Add(Path.GetFileName(f));
            list.Sort(StringComparer.CurrentCultureIgnoreCase);
            return list;
        }

        public static bool Exists(string fileName) => fileName == ArmModel || !string.IsNullOrEmpty(fileName) && File.Exists(PathOf(fileName));

        /// <summary>The name to show for an avatar: its title, with a note on those that come with the app.</summary>
        public static string Label(string name)
        {
            string note = Loc.T(" (default)", "(기본)", "(標準)");
            return name == ArmModel ? DefaultAvatar.Title + note : Title(name) + (IsBuiltInFile(name) ? note : "");
        }

        static readonly Dictionary<string, string> Titles = new Dictionary<string, string>();

        // only the parts of the file's JSON that are needed (VRM 0.x: VRM, 1.0: VRMC_vrm)
        [Serializable] class Head { public Extensions extensions; }
        [Serializable] class Extensions { public Vrm VRM; public Vrm VRMC_vrm; }
        [Serializable] class Vrm { public Meta meta; }
        [Serializable] class Meta { public string title; public string name; }

        /// <summary>The model's name as written in the file, else the file's name.</summary>
        public static string Title(string fileName)
        {
            if (Titles.TryGetValue(fileName, out var title)) return title;
            title = Path.GetFileNameWithoutExtension(fileName);
            try
            {
                using (var r = new BinaryReader(File.OpenRead(PathOf(fileName))))
                {
                    // GLB: "glTF", version, length, then the JSON chunk: its length, "JSON", the text
                    if (r.ReadUInt32() == 0x46546C67u)
                    {
                        r.ReadUInt64();
                        int n = r.ReadInt32();
                        if (r.ReadUInt32() == 0x4E4F534Au && n > 0 && n < 64 << 20)
                        {
                            var x = JsonUtility.FromJson<Head>(System.Text.Encoding.UTF8.GetString(r.ReadBytes(n)))?.extensions;
                            string found = !string.IsNullOrWhiteSpace(x?.VRMC_vrm?.meta?.name) ? x.VRMC_vrm.meta.name : x?.VRM?.meta?.title;
                            if (!string.IsNullOrWhiteSpace(found)) title = found.Trim();
                        }
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning($"AVATAR cannot read the name in {fileName}: {e.Message}"); }
            return Titles[fileName] = title;
        }

        /// <summary>Reads a file of the folder and makes it ready for a replay, switched off. Throws when it cannot be used.</summary>
        public static async Task<Animator> Load(string fileName)
        {
            var file = await VrmFile.Load(PathOf(fileName));
            try
            {
                file.name = "Avatar " + Title(fileName);
                var animator = file.GetComponent<Animator>();
                DefaultAvatar.Prepare(animator);
                await file.MakeFirstPersonCopy(VRM.VRMFirstPerson.FIRSTPERSON_ONLY_LAYER, VRM.VRMFirstPerson.THIRDPERSON_ONLY_LAYER);
                DefaultAvatar.HideFirstPersonCopy();
                DefaultAvatar.AddLight(animator);
                file.gameObject.SetActive(false);        // seen only once the replay moves it
                file.ShowMeshes();
                return animator;
            }
            catch
            {
                if (file != null) UnityEngine.Object.Destroy(file.gameObject);
                throw;
            }
        }
    }
}
