using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// Puts the avatar into the scene when play starts. The avatar is not in git (Assets/Avatars, its license forbids
    /// sharing it), so the scene must not refer to it: on a PC without it, opening the scene would show a missing
    /// prefab. When there is one, it goes under the Camera Offset (the rig's tracking space) and into the avatar
    /// field of every script that uses it. When there is none, this object is switched off; a replay then shows
    /// the default avatar.
    ///
    /// Which avatar: Avatar Prefab Name when set, else a toon copy (*.Toon.prefab), else the first
    /// humanoid prefab in the folder. Works in the editor only; a built app has no avatar.
    /// </summary>
    [DefaultExecutionOrder(-1000)]       // before the scripts that use the avatar wake up
    public class AvatarLoader : MonoBehaviour
    {
        public const string Folder = "Assets/Avatars";

        [Tooltip("The avatar becomes a child of this (the rig's Camera Offset).")]
        public Transform parent;
        [Tooltip("File name in Assets/Avatars without \".prefab\", e.g. MyAvatar.Toon. Empty: a *.Toon prefab if there " +
                 "is one, else the first humanoid prefab. Kept in the scene, so leave it empty in git.")]
        public string avatarPrefabName = "";

        void Awake()
        {
            var prefab = FindPrefab();
            if (prefab == null)
            {
                Debug.Log("AVATAR none in " + Folder + ": playing without one");
                gameObject.SetActive(false);
                return;
            }
            var go = Instantiate(prefab, parent != null ? parent : transform.parent, false);
            go.name = "Avatar";
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            var anim = go.GetComponent<Animator>();

            foreach (var s in FindObjectsByType<AvatarFirstPerson>(FindObjectsInactive.Include, FindObjectsSortMode.None)) s.avatar = anim;
            foreach (var s in FindObjectsByType<AvatarLight>(FindObjectsInactive.Include, FindObjectsSortMode.None)) s.avatar = anim;
            foreach (var s in FindObjectsByType<MotionRecorder>(FindObjectsInactive.Include, FindObjectsSortMode.None)) s.avatar = anim;
            foreach (var s in FindObjectsByType<MotionPlayer>(FindObjectsInactive.Include, FindObjectsSortMode.None)) s.avatar = anim;
            Debug.Log("AVATAR loaded " + prefab.name);
        }

        GameObject FindPrefab()
        {
#if UNITY_EDITOR
            if (!UnityEditor.AssetDatabase.IsValidFolder(Folder)) return null;
            GameObject first = null, toon = null;
            foreach (string guid in UnityEditor.AssetDatabase.FindAssets("t:Prefab", new[] { Folder }))
            {
                var p = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(UnityEditor.AssetDatabase.GUIDToAssetPath(guid));
                var anim = p != null ? p.GetComponent<Animator>() : null;
                if (anim == null || anim.avatar == null || !anim.avatar.isHuman) continue;
                if (avatarPrefabName != "" && p.name == avatarPrefabName) return p;
                if (first == null) first = p;
                if (toon == null && p.name.EndsWith(".Toon")) toon = p;
            }
            if (avatarPrefabName != "")
            {
                Debug.LogWarning("AVATAR no humanoid prefab " + avatarPrefabName + " in " + Folder);
                return null;
            }
            return toon != null ? toon : first;
#else
            return null;
#endif
        }
    }
}
