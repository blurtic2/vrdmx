using UnityEditor;
using UnityEngine;

namespace VRDanceManiax.EditorTools
{
    /// <summary>
    /// The arm model (HoloArms.vrm, also a default avatar) is used through the prefab UniVRM makes from it on import,
    /// which is not in git. The first time a project is opened, Unity may import the file before the shaders it needs;
    /// that fails and is not tried again. So when the prefab is missing once the project is open, import it again.
    /// </summary>
    [InitializeOnLoad]
    public static class ArmModelImport
    {
        const string Vrm = "Assets/Resources/VRDanceManiax/HoloArms/HoloArms.vrm";
        const string Prefab = "Assets/Resources/VRDanceManiax/HoloArms/HoloArms.prefab";
        const string Tried = "VRDanceManiax.ArmModelImport";

        /// <summary>The arm model is there and usable.</summary>
        public static bool Ready => AssetDatabase.LoadAssetAtPath<GameObject>(Prefab) != null
                                    && AssetDatabase.LoadAssetAtPath<GameObject>(Vrm) != null;

        static ArmModelImport() => EditorApplication.delayCall += Check;

        static void Check()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || Ready || SessionState.GetBool(Tried, false)) return;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) { EditorApplication.delayCall += Check; return; }
            SessionState.SetBool(Tried, true);              // once per session, whatever comes of it
            Debug.Log("Importing the arm model again: " + Vrm);
            AssetDatabase.ImportAsset(Vrm, ImportAssetOptions.ForceUpdate);
        }
    }
}
