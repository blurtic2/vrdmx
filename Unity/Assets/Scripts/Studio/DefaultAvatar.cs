using System;
using UnityEngine;
using VRM;

namespace VRDanceManiax
{
    /// <summary>
    /// One of the two avatars that come with the app: the whole model whose arms are the player's arms in VR
    /// (Resources/VRDanceManiax/HoloArms). MotionPlayer makes it when it is chosen, or when no .vrm can be read. (The
    /// default one is a .vrm file: AvatarFile.BuiltIn.)
    /// </summary>
    public static class DefaultAvatar
    {
        const string Resource = "VRDanceManiax/HoloArms/HoloArms";

        /// <summary>Puts the avatar into the scene, or returns null (with a warning) when the model is missing.</summary>
        public static Animator Create()
        {
            // Two models have this name: the .vrm itself (imported as VRM 1.0, with the toon materials) and the VRM 0.x
            // prefab, which has the parts used here (first-person head, blink, spring bones) but plain materials.
            GameObject prefab = null, toon = null;
            foreach (var m in Resources.LoadAll<GameObject>(Resource))
                if (m.GetComponent<VRMFirstPerson>() != null) prefab = m; else toon = m;
            if (prefab == null) prefab = toon;
            var animator = prefab != null ? prefab.GetComponent<Animator>() : null;
            if (animator == null || animator.avatar == null || !animator.avatar.isHuman)
            {
                Debug.LogWarning("AVATAR no default avatar at Resources/" + Resource);
                return null;
            }
            var go = UnityEngine.Object.Instantiate(prefab);
            go.name = "Default Avatar";
            animator = go.GetComponent<Animator>();
            if (toon != null && toon != prefab) CopyMaterials(toon, go);
            Prepare(animator);

            // the headless copy for the replay's first-person view; everything else belongs to the outside view
            var fp = go.GetComponent<VRMFirstPerson>();
            if (fp != null)
            {
                fp.Setup();
                foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                    if (r.gameObject.layer != VRMFirstPerson.FIRSTPERSON_ONLY_LAYER) r.gameObject.layer = VRMFirstPerson.THIRDPERSON_ONLY_LAYER;
                HideFirstPersonCopy();
            }
            AddLight(animator);
            return animator;
        }

        static string _title;

        /// <summary>The model's name as written in it.</summary>
        public static string Title
        {
            get
            {
                if (_title != null) return _title;
                foreach (var m in Resources.LoadAll<GameObject>(Resource))
                {
                    var meta = m.GetComponent<VRMMeta>();
                    if (meta != null && meta.Meta != null && !string.IsNullOrWhiteSpace(meta.Meta.Title)) return _title = meta.Meta.Title.Trim();
                }
                return _title = Loc.T("Avatar", "아바타", "アバター");
            }
        }

        public static void Prepare(Animator avatar)
        {
            foreach (var r in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                r.updateWhenOffscreen = true;
                TuckSocks(r, avatar);
            }
        }

        public static void HideFirstPersonCopy()
        {
            var replay = UnityEngine.Object.FindAnyObjectByType<ReplayCamera>();      // it picks its layers itself
            foreach (var cam in Camera.allCameras) if (replay == null || cam != replay.Cam) cam.cullingMask &= ~(1 << VRMFirstPerson.FIRSTPERSON_ONLY_LAYER);
        }

        public static void AddLight(Animator animator)
        {
            // lit like the player's own avatar would be (the scene's AvatarLight is off when there is none)
            var light = new GameObject("Light") { hideFlags = HideFlags.DontSave };
            light.transform.SetParent(animator.transform, false);
            light.SetActive(false);
            var mine = light.AddComponent<AvatarLight>();
            foreach (var scene in UnityEngine.Object.FindObjectsByType<AvatarLight>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (scene != mine) { JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(scene), mine); break; }
            mine.avatar = animator;
            light.SetActive(true);
        }

        static void CopyMaterials(GameObject from, GameObject to)
        {
            foreach (var src in from.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                foreach (var dst in to.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    if (dst.name == src.name && dst.sharedMaterials.Length == src.sharedMaterials.Length)
                        dst.sharedMaterials = src.sharedMaterials;
        }

        /// <summary>The body settings for a replay from the headset and controllers only.</summary>
        public static TrackerBodySolver.Settings BodySettings() => new TrackerBodySolver.Settings
        {
            height = 1f, shoulderFollow = 0.15f, chestTurn = 0.15f, handReach = 0.5f, sideReach = 0.6f,
            autoLift = true, clearArms = true, armThickness = 0.05f, armOverlap = 0.05f, hipsMotion = 0.3f, kneeBend = 25f,
        };

        static readonly HumanBodyBones[][] Fingers =
        {
            new[] { HumanBodyBones.LeftIndexProximal, HumanBodyBones.LeftIndexIntermediate, HumanBodyBones.LeftIndexDistal,
                    HumanBodyBones.RightIndexProximal, HumanBodyBones.RightIndexIntermediate, HumanBodyBones.RightIndexDistal },
            new[] { HumanBodyBones.LeftMiddleProximal, HumanBodyBones.LeftMiddleIntermediate, HumanBodyBones.LeftMiddleDistal,
                    HumanBodyBones.RightMiddleProximal, HumanBodyBones.RightMiddleIntermediate, HumanBodyBones.RightMiddleDistal },
            new[] { HumanBodyBones.LeftRingProximal, HumanBodyBones.LeftRingIntermediate, HumanBodyBones.LeftRingDistal,
                    HumanBodyBones.RightRingProximal, HumanBodyBones.RightRingIntermediate, HumanBodyBones.RightRingDistal },
            new[] { HumanBodyBones.LeftLittleProximal, HumanBodyBones.LeftLittleIntermediate, HumanBodyBones.LeftLittleDistal,
                    HumanBodyBones.RightLittleProximal, HumanBodyBones.RightLittleIntermediate, HumanBodyBones.RightLittleDistal },
        };
        static readonly float[] Curl = { 13f, 19f, 24f, 24f };

        /// <summary>Loosely bent fingers: nothing in such a recording tells them.</summary>
        public static void RelaxFingers(Animator avatar)
        {
            for (int f = 0; f < Fingers.Length; f++)
                for (int i = 0; i < 6; i++)
                {
                    var t = avatar.GetBoneTransform(Fingers[f][i]);
                    if (t != null) t.localRotation = Quaternion.AngleAxis(i < 3 ? Curl[f] : -Curl[f], Vector3.forward);
                }
        }

        static readonly BlendShapeKey BlinkKey = BlendShapeKey.CreateFromPreset(BlendShapePreset.Blink);

        /// <summary>A blink every few seconds, by the recording's time, so a render gives the same as the preview.</summary>
        public static void Blink(VRMBlendShapeProxy proxy, VrmFile file, double time)
        {
            float t = (float)(time % 3.7), weight = t < 0.16f ? Mathf.Sin(t / 0.16f * Mathf.PI) : 0f;
            if (proxy != null) proxy.ImmediatelySetValue(BlinkKey, weight);
            if (file != null) file.Blink(weight);
        }

        /// <summary>This model's socks poke through its shoes when an ankle bends: inside the shoes they follow the foot
        /// only, a little slimmer. Other models (no such materials) stay as they are.</summary>
        static void TuckSocks(SkinnedMeshRenderer smr, Animator avatar)
        {
            var mats = smr.sharedMaterials;
            bool Named(int i, string part) => mats[i] != null && mats[i].name.Contains(part);
            if (smr.sharedMesh == null || !smr.sharedMesh.isReadable || smr.sharedMesh.subMeshCount > mats.Length) return;
            int shoes = -1;
            for (int i = 0; i < mats.Length; i++) if (Named(i, "Shoes")) shoes = i;
            if (shoes < 0) return;
            int lf = Array.IndexOf(smr.bones, VrmFile.MeshBone(avatar, HumanBodyBones.LeftFoot)), rf = Array.IndexOf(smr.bones, VrmFile.MeshBone(avatar, HumanBodyBones.RightFoot));
            if (lf < 0 || rf < 0) return;

            var mesh = UnityEngine.Object.Instantiate(smr.sharedMesh);
            var v = mesh.vertices; var w = mesh.boneWeights;
            var isShoe = new bool[v.Length]; var isSkin = new bool[v.Length];
            foreach (int i in mesh.GetTriangles(shoes)) isShoe[i] = true;
            for (int s = 0; s < mesh.subMeshCount; s++)
                if (Named(s, "Body_00_SKIN")) foreach (int i in mesh.GetTriangles(s)) isSkin[i] = !isShoe[i];
            float rim = 0f;
            for (int i = 0; i < v.Length; i++) if (isShoe[i]) rim = Mathf.Max(rim, v[i].y);
            foreach (int foot in new[] { lf, rf })
            {
                float side = mesh.bindposes[foot].inverse.GetColumn(3).x;
                Bounds shoe = default;
                bool any = false;
                for (int i = 0; i < v.Length; i++)
                {
                    if (!isShoe[i] || v[i].x * side <= 0f) continue;
                    if (any) shoe.Encapsulate(v[i]); else { shoe = new Bounds(v[i], Vector3.zero); any = true; }
                }
                for (int i = 0; i < v.Length; i++)
                {
                    if (!isSkin[i] || v[i].x * side <= 0f || v[i].y > rim + 0.005f) continue;
                    float k = Mathf.InverseLerp(rim + 0.005f, rim - 0.02f, v[i].y);
                    v[i].x = Mathf.Lerp(v[i].x, shoe.center.x + (v[i].x - shoe.center.x) * 0.78f, k);
                    v[i].z = Mathf.Lerp(v[i].z, shoe.center.z + (v[i].z - shoe.center.z) * 0.86f, k);
                    w[i] = new BoneWeight { boneIndex0 = foot, weight0 = 1f };
                }
            }
            mesh.vertices = v; mesh.boneWeights = w;
            smr.sharedMesh = mesh;
        }
    }
}
