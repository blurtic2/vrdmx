using System;
using System.Threading.Tasks;
using UniGLTF;
using UniGLTF.Extensions.VRMC_vrm;
using UniGLTF.SpringBoneJobs.Blittables;
using UniVRM10;
using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// An avatar read from a .vrm file while the app runs. Both VRM 1.0 and VRM 0.x files: UniVRM turns the old ones into
    /// 1.0, with the toon look that is written in the file.
    ///
    /// Its Animator moves a "control rig": helper bones without any rotation at rest, which is what the replay's body
    /// needs. The real bones, the face and the hair follow after LateUpdate (Vrm10Instance, order 11000).
    ///
    /// An assembly of its own because UniGLTF.Utils, which this needs, is not open to scripts without one.
    /// </summary>
    public class VrmFile : MonoBehaviour
    {
        Vrm10Instance _vrm;
        Springs _springs;

        /// <summary>Reads the file (a few seconds, mostly in the background). Its meshes are switched off until ShowMeshes.
        /// Throws when it is not a usable VRM.</summary>
        public static async Task<VrmFile> Load(string path)
        {
            var springs = new Springs();
            var vrm = await Vrm10.LoadPathAsync(path, showMeshes: false, springboneRuntime: springs);
            if (vrm == null) throw new Exception("not a VRM file");
            var animator = vrm.GetComponent<Animator>();
            if (animator == null || vrm.Runtime.ControlRig == null || !animator.isHuman)
            {
                Destroy(vrm.gameObject);
                throw new Exception("no humanoid body");
            }
            var file = vrm.gameObject.AddComponent<VrmFile>();
            file._vrm = vrm;
            file._springs = springs;
            // the replay sizes the avatar to the player
            springs.SetModelLevel(vrm.transform, new BlittableModelLevel(supportsScalingAtRuntime: true));
            return file;
        }

        /// <summary>Switches its meshes on, when all is ready: until a replay moves it, it stands inside the cabinet with its arms out.</summary>
        public void ShowMeshes() => GetComponent<RuntimeGltfInstance>().ShowMeshes();

        /// <summary>Makes the copy without a head for the first-person view, on layers of their own.</summary>
        public async Task MakeFirstPersonCopy(int firstPersonLayer, int thirdPersonLayer)
        {
            if (_vrm.Vrm == null || _vrm.Vrm.FirstPerson == null) return;
            // "both" keeps a mesh whole in first person. Some avatars say that of their hair or headset, which then
            // fills the view: "auto" cuts off only what hangs on the head bone and keeps the rest.
            var meshes = _vrm.Vrm.FirstPerson.Renderers;
            for (int i = 0; i < meshes.Count; i++)
                if (meshes[i].FirstPersonFlag == FirstPersonType.both)
                {
                    var mesh = meshes[i];
                    mesh.FirstPersonFlag = FirstPersonType.auto;
                    meshes[i] = mesh;
                }
            await _vrm.Vrm.FirstPerson.SetupAsync(gameObject, new RuntimeOnlyAwaitCaller(), true, firstPersonLayer, thirdPersonLayer);
            foreach (var r in GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (r.gameObject.layer == firstPersonLayer)
                {
                    r.enabled = true;                       // UniVRM makes the copies switched off
                    r.updateWhenOffscreen = true;
                }
        }

        /// <summary>Where the avatar's maker put the first-person view, from the head bone (VRM: lookAt.offsetFromHeadBone,
        /// in 0.x firstPersonBoneOffset). False when it was left alone: UniVRM then writes a point straight above the
        /// head bone, inside the head.</summary>
        public static bool Viewpoint(Animator avatar, out Vector3 fromHead)
        {
            var file = avatar.GetComponent<VrmFile>();
            fromHead = file != null && file._vrm.Vrm != null && file._vrm.Vrm.LookAt != null ? file._vrm.Vrm.LookAt.OffsetFromHead : Vector3.zero;
            return fromHead.z > 0.01f;
        }

        public void Blink(float weight) => _vrm.Runtime.Expression.SetWeight(ExpressionKey.Blink, weight);

        /// <summary>The bone that moves the mesh: for an avatar from a file not the Animator's (that one is the control rig's).</summary>
        public static Transform MeshBone(Animator avatar, HumanBodyBones bone)
        {
            var file = avatar.GetComponent<VrmFile>();
            return file != null && file._vrm.TryGetBoneTransform(bone, out var t) ? t : avatar.GetBoneTransform(bone);
        }

        // ---- hair and skirt ----

        /// <summary>During a replay: they move only by what StepSprings says, not by Unity's frame time.</summary>
        public bool SteppedSprings { set => _springs.Step = value ? 0f : (float?)null; }

        /// <summary>Moves them on by dt in this frame's LateUpdate.</summary>
        public void StepSprings(float dt) => _springs.Step = dt;

        /// <summary>Takes over the pose the control rig has now and moves them on by dt, without waiting for LateUpdate.</summary>
        public void StepNow(float dt)
        {
            _springs.Step = dt;
            _vrm.Runtime.Process();
        }

        /// <summary>The bones they are made of.</summary>
        public System.Collections.Generic.IEnumerable<Transform> SpringJoints()
        {
            var found = new System.Collections.Generic.HashSet<Transform>();
            foreach (var spring in _vrm.SpringBone.Springs)
                foreach (var joint in spring.Joints)
                    if (joint != null) found.Add(joint.transform);
            return found;
        }

        class Springs : IVrm10SpringBoneRuntime
        {
            readonly Vrm10FastSpringboneRuntimeStandalone _inner = new Vrm10FastSpringboneRuntimeStandalone();
            public float? Step;

            public void Process(float deltaTime)
            {
                if (Step.HasValue) { deltaTime = Step.Value; Step = 0f; }
                if (deltaTime > 0f) _inner.Process(deltaTime);
            }

            public Task InitializeAsync(Vrm10Instance instance, IAwaitCaller awaitCaller) => _inner.InitializeAsync(instance, awaitCaller);
            public bool ReconstructSpringBone() => _inner.ReconstructSpringBone();
            public void RestoreInitialTransform() => _inner.RestoreInitialTransform();
            public void SetJointLevel(Transform joint, BlittableJointMutable settings) => _inner.SetJointLevel(joint, settings);
            public void SetModelLevel(Transform root, BlittableModelLevel settings) => _inner.SetModelLevel(root, settings);
            public void DrawGizmos() => _inner.DrawGizmos();
            public void Dispose() => _inner.Dispose();
        }
    }
}
