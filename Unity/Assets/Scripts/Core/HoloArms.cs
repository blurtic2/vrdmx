using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace VRDanceManiax
{
    /// <summary>
    /// The player's arms in VR, taken from a VRM model (Resources/VRDanceManiax/HoloArms): only the two arms are
    /// drawn, from the shoulders to the fingertips in one piece, in a flat, anime-style blue, fading out toward the
    /// shoulders. The hands sit on the controllers, the elbows come from a two-bone IK toward the shoulders that
    /// ArmEstimator estimates, and the fingers curl with the controller (index with the trigger, the rest with
    /// grip). Replaces the separate hologram hands while VR is running.
    ///
    /// The model's arms are scaled to ArmEstimator's arm length. Everything else of the model (head, body, hair)
    /// is cut away when it loads.
    /// </summary>
    [DefaultExecutionOrder(60)]      // after ArmEstimator (50); the pose itself is set in LateUpdate
    public class HoloArms : MonoBehaviour
    {
        [Tooltip("The VRM's prefab under a Resources folder.")]
        public string modelResource = "VRDanceManiax/HoloArms/HoloArms";
        public ArmEstimator estimator;

        [Header("Hand on the controller")]
        [Tooltip("Moves the hands in the controller's space (m, x away from the palm of the right hand).")]
        public Vector3 handOffset = Vector3.zero;
        [Tooltip("Turns the hands in the controller's space (degrees).")]
        public Vector3 handRotation = Vector3.zero;

        [Header("Look")]
        [Tooltip("Along the upper arm from the shoulder (0) to the elbow (1): where the fade starts and where the " +
                 "arm is fully shown. Worked out for each pixel, so the fade is smooth whatever the model's mesh.")]
        [Range(0f, 1f)] public float fadeFrom = 0.3f;      // with the clothes left out (Hide Clothes)
        [Tooltip("Leave out the model's clothes (materials named CLOTH), so the bare arm under the sleeve shows and " +
                 "fades out without the sleeve's edge. Takes effect when the model is built (start).")]
        public bool hideClothes = true;
        [Range(0f, 1.5f)] public float fadeTo = 0.8f;
        [Tooltip("How much the forearm turns with the hand (0 = not at all, 1 = fully).")]
        [Range(0f, 1f)] public float forearmTwist = 0.5f;

        [Header("Fingers")]
        public bool curlWithController = true;
        [Tooltip("Finger bend at rest, degrees per joint.")]
        [Range(-20f, 60f)] public float restCurl = 10f;
        [Tooltip("Finger bend with grip or trigger fully pressed, degrees per joint.")]
        [Range(30f, 110f)] public float fullCurl = 80f;
        [Range(2f, 40f)] public float followSpeed = 18f;

        // the hand's place in the grip pose (right hand; x mirrored for the left): the point halfway between the
        // wrist and the middle knuckle sits beside the handle on the back-of-hand side
        static readonly Vector3 HandAnchor = new Vector3(0.028f, 0.015f, 0f);

        class Arm
        {
            public bool left;
            public Transform upper, lower, hand;
            public Quaternion upperRest, lowerRest, handRest;     // world rotations in the rest pose
            public Vector3 upperDir0, lowerDir0, hinge0;           // rest directions (world)
            public Quaternion handFrame0;                          // LookRotation(fingers, palm) at rest
            public Vector3 handToAnchor0;                          // hand bone -> anchor point at rest (world)
            public Vector3 handToIndexTip0;                        // hand bone -> tip of the relaxed index finger, same
            public float a, b;                                     // upper arm and forearm length
            public FingerCurl curl = new FingerCurl();
        }

        /// <summary>Set by a replay: the fingers bend with these (grip, trigger) instead of the controllers.</summary>
        [System.NonSerialized] public bool fingersFromReplay;
        [System.NonSerialized] public Vector2 replayLeftFingers, replayRightFingers;

        GameObject _model;
        Arm _left, _right;
        Vector3 _rootToMid0;            // model root -> middle of the two shoulders, rest pose (world, unrotated)
        Quaternion _modelFacing0;       // the model's facing at rest
        float _builtReach;              // the arm length (ArmEstimator's) the model is sized for
        bool _ready, _shown;
        Material _material;             // this model's own copy of the fade material (its fade range is set every frame)
        float _wristAlong = 2f;         // the wrists' place along the upper arm (same measure as the fade), rest pose

        /// <summary>Only the hands are shown: the arm fades out just above the wrist (the replay's "Hands" choice).
        /// </summary>
        [System.NonSerialized] public bool handsOnly;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Attach()
        {
            var est = FindAnyObjectByType<ArmEstimator>();
            if (est == null || est.GetComponent<HoloArms>() != null) return;
            est.gameObject.AddComponent<HoloArms>().estimator = est;
        }

        void Start()
        {
            if (estimator == null) estimator = GetComponent<ArmEstimator>();
            var prefab = Resources.Load<GameObject>(modelResource);
            if (estimator == null || prefab == null)
            {
                Debug.LogWarning($"HoloArms: {(prefab == null ? "model " + modelResource + " not found" : "no ArmEstimator")}; " +
                                 "keeping the hologram hands");
                enabled = false;
                return;
            }
            _ready = Build(prefab);
            if (!_ready) { enabled = false; return; }
            SetShown(false);
        }

        bool Build(GameObject prefab)
        {
            _model = Instantiate(prefab, Vector3.zero, Quaternion.identity);
            _model.name = "HoloArms Model";
            var animator = _model.GetComponentInChildren<Animator>();
            if (animator == null || !animator.isHuman)
            {
                Debug.LogWarning("HoloArms: the model has no humanoid rig");
                Destroy(_model);
                return false;
            }
            Transform B(HumanBodyBones b) => animator.GetBoneTransform(b);

            // stop everything on the model that would move or draw it (VRM scripts, the animator, spring bones)
            var arms = new[]
            {
                (B(HumanBodyBones.LeftUpperArm), B(HumanBodyBones.LeftLowerArm), B(HumanBodyBones.LeftHand)),
                (B(HumanBodyBones.RightUpperArm), B(HumanBodyBones.RightLowerArm), B(HumanBodyBones.RightHand)),
            };
            foreach (var (u, l, h) in arms)
                if (u == null || l == null || h == null)
                {
                    Debug.LogWarning("HoloArms: the model's arm bones are missing");
                    Destroy(_model);
                    return false;
                }
            var bones = new Dictionary<HumanBodyBones, Transform>();
            foreach (HumanBodyBones hb in System.Enum.GetValues(typeof(HumanBodyBones)))
                if (hb != HumanBodyBones.LastBone && B(hb) != null) bones[hb] = B(hb);
            foreach (var beh in _model.GetComponentsInChildren<Behaviour>(true)) beh.enabled = false;

            // size: the whole arm as long as ArmEstimator's
            float modelReach = Vector3.Distance(arms[1].Item1.position, arms[1].Item2.position) +
                               Vector3.Distance(arms[1].Item2.position, arms[1].Item3.position);
            float want = estimator.upperArmLength + estimator.forearmLength;
            if (modelReach > 1e-4f) _model.transform.localScale *= want / modelReach;
            _builtReach = want;

            Vector3 lUp = arms[0].Item1.position, rUp = arms[1].Item1.position;
            Vector3 facing = Vector3.Cross(rUp - lUp, Vector3.up).normalized;
            if (facing.sqrMagnitude < 0.5f) facing = Vector3.forward;
            _modelFacing0 = Quaternion.LookRotation(facing, Vector3.up);
            _rootToMid0 = (lUp + rUp) * 0.5f - _model.transform.position;

            _left = MakeArm(true, arms[0], bones, facing);
            _right = MakeArm(false, arms[1], bones, facing);
            // the arms that cover the sensors bend where these do (the same whole length, split as in the model)
            if (_left.a + _left.b > 1e-4f) estimator.upperShareOverride = _left.a / (_left.a + _left.b);

            CutToArms(arms, facing);
            return true;
        }

        Arm MakeArm(bool left, (Transform u, Transform l, Transform h) t, Dictionary<HumanBodyBones, Transform> bones, Vector3 facing)
        {
            var arm = new Arm { left = left, upper = t.u, lower = t.l, hand = t.h };
            arm.upperRest = t.u.rotation; arm.lowerRest = t.l.rotation; arm.handRest = t.h.rotation;
            arm.upperDir0 = (t.l.position - t.u.position).normalized;
            arm.lowerDir0 = (t.h.position - t.l.position).normalized;
            // the elbow bends the forearm toward the model's front
            arm.hinge0 = Vector3.Cross(arm.upperDir0, facing).normalized;
            arm.a = Vector3.Distance(t.u.position, t.l.position);
            arm.b = Vector3.Distance(t.l.position, t.h.position);

            Transform F(string name) =>
                bones.TryGetValue((HumanBodyBones)System.Enum.Parse(typeof(HumanBodyBones), (left ? "Left" : "Right") + name), out var x) ? x : null;
            Transform midProx = F("MiddleProximal");
            FingerCurl.HandAxes(F, t.h, arm.lowerDir0, facing, left, out var fingersDir, out var thumbward, out var palm);
            arm.handFrame0 = Quaternion.LookRotation(fingersDir, palm);
            Vector3 anchor = midProx != null ? (t.h.position + midProx.position) * 0.5f : t.h.position + fingersDir * 0.04f;
            arm.handToAnchor0 = anchor - t.h.position;

            // finger joints: each turns about the axis that swings its bone toward the palm
            arm.curl = FingerCurl.Build(F, palm, thumbward);
            arm.handToIndexTip0 = IndexTip(arm, F("IndexIntermediate"), F("IndexDistal")) - t.h.position;

            return arm;
        }

        /// <summary>The tip of the index finger in the rest pose, bent as it is with the trigger released.</summary>
        Vector3 IndexTip(Arm arm, Transform mid, Transform last)
        {
            if (mid == null || last == null) return arm.hand.position + arm.handToAnchor0 * 4f;
            foreach (var (joint, rest, axis, digit) in arm.curl.Joints)
                if (digit == FingerCurl.Digit.Index) joint.localRotation = rest * Quaternion.AngleAxis(restCurl, axis);
            // the model has no bone at the very tip: the last part is a little shorter than the one before it
            Vector3 tip = last.position + last.rotation * (Quaternion.Inverse(mid.rotation) * (last.position - mid.position)) * 0.9f;
            foreach (var (joint, rest, _, digit) in arm.curl.Joints)
                if (digit == FingerCurl.Digit.Index) joint.localRotation = rest;
            return tip;
        }

        /// <summary>Replaces the model's meshes with arm-only copies: triangles that belong to the arms (by skin
        /// weight) stay, with vertex alpha fading toward the shoulders; the rest of the model is not drawn.</summary>
        void CutToArms((Transform u, Transform l, Transform h)[] arms, Vector3 facing)
        {
            var armBones = new HashSet<Transform>();
            foreach (var (u, _, _) in arms)
                foreach (var t in u.GetComponentsInChildren<Transform>(true)) armBones.Add(t);
            // the hands' own vertices (skinned mostly to a hand or finger bone) tell where the wrists are on the
            // fade's measure: the lowest of them
            var handBones = new HashSet<Transform>();
            foreach (var (_, _, h) in arms)
                foreach (var t in h.GetComponentsInChildren<Transform>(true)) handBones.Add(t);
            float wrist = float.MaxValue;

            int kept = 0;
            foreach (var r in _model.GetComponentsInChildren<Renderer>(true))
            {
                var smr = r as SkinnedMeshRenderer;
                if (smr == null || smr.sharedMesh == null) { r.enabled = false; continue; }
                var src = smr.sharedMesh;
                if (!src.isReadable)
                {
                    Debug.LogWarning($"HoloArms: mesh {src.name} is not readable; turn on Read/Write in its import settings");
                    r.enabled = false;
                    continue;
                }
                var isArm = new bool[smr.bones.Length];
                for (int i = 0; i < isArm.Length; i++) isArm[i] = smr.bones[i] != null && armBones.Contains(smr.bones[i]);

                var weights = src.boneWeights;
                var baked = new Mesh();
                smr.BakeMesh(baked, true);
                var pos = baked.vertices;
                Destroy(baked);
                var m = smr.transform;

                int n = src.vertexCount;
                var alpha = new float[n];
                var shown = new float[n];
                var alongs = new List<Vector2>(new Vector2[n]);
                for (int i = 0; i < n; i++)
                {
                    var w = weights.Length == n ? weights[i] : default;
                    float armW = (isArm[w.boneIndex0] ? w.weight0 : 0f) + (isArm[w.boneIndex1] ? w.weight1 : 0f) +
                                 (isArm[w.boneIndex2] ? w.weight2 : 0f) + (isArm[w.boneIndex3] ? w.weight3 : 0f);
                    if (armW <= 0.01f) continue;
                    Vector3 p = m.position + m.rotation * pos[i];
                    // along the nearer arm's upper arm: 0 at the shoulder joint, 1 at the elbow
                    float best = float.MaxValue, along = 1f;
                    foreach (var (u, l, _) in arms)
                    {
                        Vector3 axis = l.position - u.position;
                        float t = Vector3.Dot(p - u.position, axis) / axis.sqrMagnitude;
                        float d = Vector3.Distance(p, u.position + axis * Mathf.Clamp01(t));
                        if (d < best) { best = d; along = t; }
                    }
                    // vertex alpha keeps only how much the vertex belongs to the arm; where it is along the arm goes
                    // to uv3, and the shader fades by it for each pixel. Both together decide which triangles can go.
                    alpha[i] = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.3f, 0.9f, armW));
                    alongs[i] = new Vector2(along, 0f);
                    if (weights.Length == n && smr.bones[w.boneIndex0] != null && handBones.Contains(smr.bones[w.boneIndex0]))
                        wrist = Mathf.Min(wrist, along);
                    shown[i] = alpha[i] * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(fadeFrom, fadeTo, along));
                }

                var tris = new List<int>();
                var mats = smr.sharedMaterials;
                for (int s = 0; s < src.subMeshCount; s++)
                {
                    if (hideClothes && s < mats.Length && mats[s] != null && mats[s].name.Contains("CLOTH")) continue;
                    var t = src.GetTriangles(s);
                    for (int i = 0; i < t.Length; i += 3)
                        if (shown[t[i]] > 0.004f || shown[t[i + 1]] > 0.004f || shown[t[i + 2]] > 0.004f)
                        { tris.Add(t[i]); tris.Add(t[i + 1]); tris.Add(t[i + 2]); }
                }
                if (tris.Count == 0) { r.enabled = false; continue; }

                var colors = new Color[n];
                for (int i = 0; i < n; i++) colors[i] = new Color(1f, 1f, 1f, alpha[i]);
                var mesh = new Mesh { name = src.name + " (arms)" };
                if (n > 65535) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                mesh.vertices = src.vertices;
                mesh.normals = src.normals;
                mesh.colors = colors;
                mesh.SetUVs(3, alongs);
                mesh.boneWeights = weights;
                mesh.bindposes = src.bindposes;
                mesh.SetTriangles(tris, 0);
                mesh.RecalculateBounds();
                smr.sharedMesh = mesh;
                if (_material == null)
                {
                    _material = new Material(HoloShapes.FadeMaterial) { name = "Hologram Arms" };
                    _material.SetFloat("_ArmFade", 1f);
                    _material.renderQueue = PlayMenu.OverQueue;       // see-through anyway: always after the menu
                }
                smr.sharedMaterials = new[] { _material };
                smr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                smr.receiveShadows = false;
                smr.updateWhenOffscreen = true;
                kept += tris.Count / 3;
            }
            if (wrist < float.MaxValue) _wristAlong = wrist;
            Debug.Log($"HoloArms: {kept} arm triangles from the model, wrists at {_wristAlong:0.00} along the fade");
        }

        void SetShown(bool show)
        {
            _shown = show;
            if (_model != null) _model.SetActive(show);
            estimator.armsDrawnElsewhere = show;
            estimator.leftWristOverride = show ? _left.hand : null;
            estimator.rightWristOverride = show ? _right.hand : null;
            // the separate hologram hands (and the old balls under them) step aside while the arms are shown; only
            // the ones hidden here come back (something else may have hidden them on purpose)
            if (show)
            {
                foreach (var h in FindObjectsByType<HoloHand>(FindObjectsSortMode.None))
                {
                    h.gameObject.SetActive(false);              // its OnDisable shows the old ball again...
                    _hiddenHands.Add(h.gameObject);
                    var old = h.transform.parent != null ? h.transform.parent.Find("HandVisual") : null;
                    if (old != null) old.gameObject.SetActive(false);   // ...so hide that too
                }
            }
            else
            {
                foreach (var go in _hiddenHands) if (go != null) go.SetActive(true);
                _hiddenHands.Clear();
            }
        }

        readonly List<GameObject> _hiddenHands = new List<GameObject>();

        void LateUpdate()
        {
            if (!_ready) return;
            bool want = estimator.isActiveAndEnabled && estimator.head != null && estimator.leftHand != null &&
                        estimator.rightHand != null && (!estimator.onlyInVR || estimator.replaying || XRState.Running);
            if (want != _shown) SetShown(want);
            if (!want) return;

            // the arm length changed (the settings menu): resize the model to it
            float reach = estimator.upperArmLength + estimator.forearmLength;
            if (reach > 0.05f && Mathf.Abs(reach - _builtReach) > 1e-4f) Resize(reach / _builtReach);

            // body frame, the one ArmEstimator has (it turns behind the head)
            Vector3 fwd = estimator.BodyForward;
            Vector3 right = Vector3.Cross(Vector3.up, fwd);

            // the model's body follows the shoulders, so the parts of the shoulders that stay with it line up
            var facing = Quaternion.LookRotation(fwd, Vector3.up) * Quaternion.Inverse(_modelFacing0);
            Vector3 mid = (estimator.LeftShoulder + estimator.RightShoulder) * 0.5f;
            _model.transform.SetPositionAndRotation(mid - facing * _rootToMid0, facing);

            float k = 1f - Mathf.Exp(-followSpeed * Time.deltaTime);
            Pose(_left, estimator.leftHand, estimator.LeftShoulder, -right, fwd, k);
            Pose(_right, estimator.rightHand, estimator.RightShoulder, right, fwd, k);

            // the shader fades each pixel by where it is along the upper arm (fade settings changed in the inspector
            // move the fade, but which triangles exist was decided when the model loaded)
            // (hands only: the forearm gone a few centimetres above the wrist)
            if (_material != null)
                _material.SetVector("_ArmFadeRange", handsOnly
                    ? new Vector4(_wristAlong - 0.25f, _wristAlong - 0.05f, 0f, 0f)
                    : new Vector4(fadeFrom, Mathf.Max(fadeTo, fadeFrom + 0.01f), 0f, 0f));
        }

        void Resize(float ratio)
        {
            _model.transform.localScale *= ratio;
            _rootToMid0 *= ratio;
            foreach (var arm in new[] { _left, _right })
            {
                arm.a *= ratio;
                arm.b *= ratio;
                arm.handToAnchor0 *= ratio;
                arm.handToIndexTip0 *= ratio;
            }
            _builtReach *= ratio;
        }

        /// <summary>Where the hand's wrist is for the controller's grip pose, and how the hand is turned.</summary>
        Vector3 WristFor(Arm arm, Transform grip, out Quaternion handRot, out Quaternion handDelta)
        {
            float side = arm.left ? -1f : 1f;
            // the hand: its frame (fingers, palm) placed in the controller's grip pose
            var offsetRot = Quaternion.Euler(handRotation.x, handRotation.y * side, handRotation.z * side);
            var gripFrame = grip.rotation * offsetRot * Quaternion.LookRotation(Vector3.down, new Vector3(-side, 0f, 0f));
            handRot = gripFrame * Quaternion.Inverse(arm.handFrame0) * arm.handRest;
            handDelta = handRot * Quaternion.Inverse(arm.handRest);
            Vector3 anchorLocal = new Vector3((HandAnchor.x + handOffset.x) * side, HandAnchor.y + handOffset.y, HandAnchor.z + handOffset.z);
            return grip.TransformPoint(anchorLocal) - handDelta * arm.handToAnchor0;
        }

        /// <summary>The wrist position the arm is drawn to for a hand's controller (false when the arms are not
        /// shown). Used to measure the player's arm length.</summary>
        public bool TryGetWrist(bool left, out Vector3 wrist)
        {
            wrist = default;
            if (!_ready || !_shown || !isActiveAndEnabled) return false;
            var grip = left ? estimator.leftHand : estimator.rightHand;
            if (grip == null) return false;
            wrist = WristFor(left ? _left : _right, grip, out _, out _);
            return true;
        }

        /// <summary>Where the tip of the drawn hand's index finger is with the trigger released. It stays there while
        /// the trigger bends the finger, so pulling it does not move what the finger is on. False when the arms are
        /// not shown.</summary>
        public bool TryGetIndexTip(bool left, out Vector3 tip)
        {
            tip = default;
            if (!_ready || !_shown || !isActiveAndEnabled) return false;
            var grip = left ? estimator.leftHand : estimator.rightHand;
            if (grip == null) return false;
            var arm = left ? _left : _right;
            Vector3 wrist = WristFor(arm, grip, out _, out Quaternion handDelta);
            tip = wrist + handDelta * arm.handToIndexTip0;
            return true;
        }

        void Pose(Arm arm, Transform grip, Vector3 shoulder, Vector3 outward, Vector3 fwd, float k)
        {
            Vector3 wrist = WristFor(arm, grip, out Quaternion handRot, out Quaternion handDelta);

            // the elbow: two-bone IK from the shoulder; out of reach, the shoulder comes along instead of stretching
            float a = arm.a, b = arm.b;
            Vector3 toWrist = wrist - shoulder;
            float d = toWrist.magnitude;
            Vector3 dir = d > 1e-5f ? toWrist / d : Vector3.down;
            if (d > a + b - 0.002f) { shoulder = wrist - dir * (a + b - 0.002f); d = a + b - 0.002f; }
            d = Mathf.Max(d, Mathf.Abs(a - b) + 0.002f);
            var hintV = estimator.elbowHint;
            Vector3 hint = outward * hintV.x + Vector3.up * hintV.y + fwd * hintV.z;
            Vector3 bend = Vector3.ProjectOnPlane(hint, dir);
            if (bend.sqrMagnitude < 1e-6f) bend = Vector3.ProjectOnPlane(Vector3.down, dir);
            bend.Normalize();
            float cosA = Mathf.Clamp((a * a + d * d - b * b) / (2f * a * d), -1f, 1f);
            Vector3 elbow = shoulder + dir * (a * cosA) + bend * (a * Mathf.Sqrt(1f - cosA * cosA));

            Vector3 upperDir = (elbow - shoulder).normalized, foreDir = (wrist - elbow).normalized;
            Vector3 hinge = Vector3.Cross(upperDir, foreDir);
            if (hinge.sqrMagnitude < 1e-8f) hinge = Vector3.Cross(upperDir, bend);
            hinge.Normalize();

            arm.upper.position = shoulder;
            arm.upper.rotation = Quaternion.LookRotation(upperDir, hinge) *
                                 Quaternion.Inverse(Quaternion.LookRotation(arm.upperDir0, arm.hinge0)) * arm.upperRest;
            // the forearm turns part of the way with the hand, so the wrist does not twist alone
            Vector3 handUp = Vector3.ProjectOnPlane(handDelta * arm.hinge0, foreDir);
            Vector3 foreUp = Vector3.ProjectOnPlane(hinge, foreDir);
            if (handUp.sqrMagnitude > 1e-8f && foreUp.sqrMagnitude > 1e-8f)
                foreUp = Vector3.Slerp(foreUp.normalized, handUp.normalized, forearmTwist);
            arm.lower.rotation = Quaternion.LookRotation(foreDir, foreUp) *
                                 Quaternion.Inverse(Quaternion.LookRotation(arm.lowerDir0, arm.hinge0)) * arm.lowerRest;
            arm.hand.rotation = handRot;

            // fingers
            float g = 0f, tr = 0f;
            if (fingersFromReplay) { var v = arm.left ? replayLeftFingers : replayRightFingers; g = v.x; tr = v.y; }
            else if (curlWithController) FingerCurl.ReadController(arm.left, out g, out tr);
            arm.curl.Follow(g, tr, k);
            arm.curl.Apply(restCurl, fullCurl);
        }

        void OnDisable()
        {
            if (_ready && _shown) SetShown(false);
        }

        void OnDestroy()
        {
            if (_model != null) Destroy(_model);
        }
    }
}
