using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// Estimates both arms from the head and the two hands, so an arm passing through a sensor column blocks it
    /// like on the real machine (not only the hand).
    ///  - shoulders: below the neck and to each side, turned with the body's facing (yaw only). The neck is found
    ///    from the head's pose (a point below and behind the eyes that stays put when the head nods), so looking
    ///    down does not drop the shoulders with the eyes. The body follows the head's facing slowly and is drawn
    ///    toward where the hands are, so turning only the head does not swing the shoulders round
    ///  - elbows: two-bone IK from shoulder to hand with typical arm lengths, bending down and outward
    ///  - upper arm and forearm become capsule colliders marked as SensorBlocker
    /// All lengths are in meters and can be tuned in the inspector while playing (showArms helps).
    /// </summary>
    [DefaultExecutionOrder(50)]      // after the head and hands move, before SensorRig (100) judges the sensors
    public class ArmEstimator : MonoBehaviour
    {
        public Transform head;
        public Transform leftHand;
        public Transform rightHand;

        [Header("Body (meters)")]
        [Tooltip("Shoulder height below the eyes.")]
        [Range(0.10f, 0.40f)] public float shoulderDrop = 0.22f;
        [Tooltip("Distance from the body's center line to each shoulder.")]
        [Range(0.10f, 0.30f)] public float shoulderHalfWidth = 0.18f;
        [Tooltip("Shoulders sit this far behind the eyes.")]
        [Range(0f, 0.20f)] public float shoulderBack = 0.07f;
        [Tooltip("Where the head turns: this far below and behind the eyes, along the head's own axes. Nodding the " +
                 "head moves the eyes around this point, and the shoulders stay put. Measured from a recording of " +
                 "nodding while standing still.")]
        public Vector2 neckPivot = new Vector2(0.11f, 0.12f);
        [Range(0.15f, 0.45f)] public float upperArmLength = 0.30f;
        [Range(0.15f, 0.45f)] public float forearmLength = 0.28f;
        [Tooltip("Thickness of the arm that covers the sensors (capsule radius).")]
        [Range(0.01f, 0.08f)] public float armRadius = 0.035f;
        [Tooltip("Which way elbows bend: mostly down, a little outward and back.")]
        public Vector3 elbowHint = new Vector3(0.6f, -1f, -0.3f);
        [Tooltip("How far the head may turn away from the body before the body is pulled along (degrees). 0: the " +
                 "shoulders turn with the head.")]
        [Range(0f, 90f)] public float headTurn = 60f;
        [Tooltip("How quickly the body turns to face where the head and hands are (per second).")]
        [Range(0.05f, 5f)] public float bodyFollow = 0.6f;
        [Tooltip("A hand at least this far out from under the head (meters, level) tells whether the body turns: when " +
                 "the hands go round with the head, the whole body is turning and comes along at once; when they stay, " +
                 "only the head turned.")]
        [Range(0.05f, 0.3f)] public float handTurnRadius = 0.10f;

        [Header("Use")]
        [Tooltip("Only in VR. In desktop mode the hands do not move, so the arms would just hang there.")]
        public bool onlyInVR = true;
        [Tooltip("The arms cover the sensors too, as on the real machine. Off: only the hands do.")]
        public bool blockSensors = true;
        public bool showArms = true;
        [Tooltip("Show the arms as blue holograms that taper and fade toward the shoulder (like the hands). " +
                 "Off: plain capsules in Arm Material.")]
        public bool hologram = true;
        [Tooltip("Hologram look: visible thickness (radius) of the upper arm and the forearm. The sensors still use " +
                 "Arm Radius.")]
        [Range(0.01f, 0.06f)] public float upperArmLook = 0.032f;
        [Range(0.01f, 0.06f)] public float forearmLook = 0.025f;
        public Material armMaterial;

        /// <summary>Where each shoulder is this frame (world), for the arm model (HoloArms).</summary>
        public Vector3 LeftShoulder { get; private set; }
        public Vector3 RightShoulder { get; private set; }
        /// <summary>The body's facing this frame (level, world), behind the head's: the arm model bends its elbows by it
        /// too, so both arms line up.</summary>
        public Vector3 BodyForward { get; private set; } = Vector3.forward;
        /// <summary>Set by HoloArms: the arm model's wrists (the arms end there) and whether it draws the arms itself
        /// (then these capsules are not drawn; they still cover the sensors).</summary>
        [System.NonSerialized] public Transform leftWristOverride, rightWristOverride;
        /// <summary>Set by HoloArms: the upper arm's share of the whole arm in the arm model (0: Upper Arm Length and
        /// Forearm Length as they are). The whole length stays; the elbow then sits where the model's does.</summary>
        [System.NonSerialized] public float upperShareOverride;
        [System.NonSerialized] public bool armsDrawnElsewhere;
        /// <summary>Set by a replay showing the player's arms: drawn on the desktop too, and never covering the sensors
        /// (the lamps come from the recording). Kept apart from onlyInVR and blockSensors, so the player's own
        /// settings (saved from blockSensors) stay as they were.</summary>
        [System.NonSerialized] public bool replaying;
        /// <summary>Draw the capsules that cover the sensors, at their real size (the settings menu's
        /// advanced tab). Needs judgmentMaterial.</summary>
        [System.NonSerialized] public bool showJudgment;
        [System.NonSerialized] public Material judgmentMaterial;

        Segment _lUpper, _lFore, _rUpper, _rFore;
        Transform _lWrist, _rWrist;
        HoloHand _lHolo, _rHolo;
        float _nextWristSearch;
        bool _builtHologram;
        float _builtUpper = -1f, _builtFore = -1f;
        const float LookLength = 0.3f;          // length of the hologram meshes, stretched to fit

        class Segment
        {
            public GameObject go;
            public CapsuleCollider col;
            public Transform visual;
            public bool upper;
            public bool left;
            public bool holo;          // the visual is a hologram mesh (from z = 0 to LookLength)
            public JudgmentShape judgment;
        }

        void Awake()
        {
            _builtHologram = hologram; _builtUpper = upperArmLook; _builtFore = forearmLook;
            _lUpper = MakeSegment("LeftUpperArm", true, true);
            _lFore = MakeSegment("LeftForearm", false, true);
            _rUpper = MakeSegment("RightUpperArm", true);
            _rFore = MakeSegment("RightForearm", false);
        }

        Segment MakeSegment(string name, bool upper, bool left = false)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            go.AddComponent<SensorBlocker>();
            var col = go.AddComponent<CapsuleCollider>();
            col.isTrigger = true;
            col.direction = 2;                      // along local Z
            var s = new Segment { go = go, col = col, upper = upper, left = left };
            MakeVisual(s);
            return s;
        }

        void MakeVisual(Segment s)
        {
            if (s.visual != null) Destroy(s.visual.gameObject);
            if (hologram && HoloShapes.Material != null)
            {
                // runs from z = 0 (shoulder / elbow end) to LookLength; the upper arm fades out at the shoulder
                var mesh = s.upper
                    ? HoloShapes.Taper(upperArmLook * 1.1f, upperArmLook, LookLength, 0f, 1f)
                    : HoloShapes.Taper(forearmLook * 1.15f, forearmLook * 0.85f, LookLength);
                s.visual = HoloShapes.Part("Visual", s.go.transform, mesh).transform;
                s.holo = true;
            }
            else
            {
                var vis = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                vis.name = "Visual";
                Destroy(vis.GetComponent<Collider>());
                vis.transform.SetParent(s.go.transform, false);
                vis.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);   // capsule primitive runs along Y
                var r = vis.GetComponent<Renderer>();
                if (armMaterial != null) r.sharedMaterial = armMaterial;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                s.visual = vis.transform;
                s.holo = false;
            }
        }

        // a model hologram hand draws its own forearm piece, fading toward the elbow: then this side's arm is not
        // drawn (it still covers the sensors)
        static bool HandDrawsForearm(HoloHand holo) =>
            holo != null && holo.isActiveAndEnabled && holo.Forearm != null && holo.Forearm.gameObject.activeInHierarchy;

        // the hologram hand's wrist, when the hand has one: the arm ends there instead of in the palm
        Vector3 HandEnd(Transform hand, ref Transform wrist, ref HoloHand holo)
        {
            if (wrist == null && Time.unscaledTime >= _nextWristSearch)
            {
                var h = hand.GetComponentInChildren<HoloHand>();
                if (h != null && h.isActiveAndEnabled) { wrist = h.Wrist; holo = h; }
            }
            return wrist != null && wrist.gameObject.activeInHierarchy ? wrist.position : hand.position;
        }

        float _bodyYaw, _headYaw;
        float _lHandYaw, _rHandYaw;
        bool _lHandSeen, _rHandSeen;
        bool _hasBody;

        void Update() => Tick(Time.deltaTime);

        /// <summary>The body's facing (degrees around the vertical): follows the head slowly, drawn halfway toward
        /// the hands when they reach out in front, and never more than headTurn away from the head.</summary>
        float BodyYaw(float headYaw, float dt)
        {
            // a sudden turn of the whole view (standing in front of the cabinet) takes the body along at once
            float dHead = _hasBody ? Mathf.DeltaAngle(_headYaw, headYaw) : 0f;
            bool lSeen = HandYaw(leftHand, out float lYaw), rSeen = HandYaw(rightHand, out float rYaw);
            if (!_hasBody || headTurn <= 0f || Mathf.Abs(dHead) > 30f) _bodyYaw = headYaw;
            else if (dHead != 0f)
            {
                // the hands going round with the head: the whole body turns, as far as both turned
                float sum = 0f; int n = 0;
                if (lSeen && _lHandSeen) { sum += Mathf.DeltaAngle(_lHandYaw, lYaw); n++; }
                if (rSeen && _rHandSeen) { sum += Mathf.DeltaAngle(_rHandYaw, rYaw); n++; }
                float dHands = n > 0 ? sum / n : 0f;
                if (dHands * dHead > 0f) _bodyYaw += Mathf.Sign(dHead) * Mathf.Min(Mathf.Abs(dHands), Mathf.Abs(dHead));
            }
            _lHandYaw = lYaw; _rHandYaw = rYaw; _lHandSeen = lSeen; _rHandSeen = rSeen;
            _hasBody = true; _headYaw = headYaw;
            if (headTurn <= 0f) return headYaw;
            float target = headYaw;
            Vector3 toHands = Vector3.ProjectOnPlane((leftHand.position + rightHand.position) * 0.5f - head.position, Vector3.up);
            float reach = toHands.magnitude;
            if (reach > 0.15f)
            {
                float handsYaw = Mathf.Atan2(toHands.x, toHands.z) * Mathf.Rad2Deg;
                target += Mathf.DeltaAngle(headYaw, handsYaw) * 0.5f * Mathf.Clamp01((reach - 0.15f) / 0.2f);
            }
            _bodyYaw += Mathf.DeltaAngle(_bodyYaw, target) * Mathf.Clamp01(bodyFollow * dt);
            float off = Mathf.DeltaAngle(headYaw, _bodyYaw);
            if (Mathf.Abs(off) > headTurn) _bodyYaw = headYaw + Mathf.Sign(off) * headTurn;
            return _bodyYaw;
        }

        /// <summary>Which way a hand is from under the head (degrees, level); false when it is too close to tell.</summary>
        bool HandYaw(Transform hand, out float yaw)
        {
            Vector3 v = Vector3.ProjectOnPlane(hand.position - head.position, Vector3.up);
            yaw = Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg;
            return v.magnitude > handTurnRadius;
        }

        /// <summary>One step of the arms, dt seconds after the last (Update; tests step through recordings).</summary>
        public void Tick(float dt)
        {
            bool active = head != null && leftHand != null && rightHand != null && (!onlyInVR || replaying || XRState.Running);
            foreach (var s in new[] { _lUpper, _lFore, _rUpper, _rFore }) s.go.SetActive(active);
            if (!active) { _hasBody = false; return; }

            // the head's facing, turned only around the vertical axis
            Vector3 look = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (look.sqrMagnitude < 1e-4f) look = Vector3.ProjectOnPlane(head.up, Vector3.up);
            look.Normalize();
            // the body's frame: its own facing, behind the head's
            Vector3 fwd = Quaternion.Euler(0f, BodyYaw(Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg, dt), 0f) * Vector3.forward;
            BodyForward = fwd;
            Vector3 right = Vector3.Cross(Vector3.up, fwd);
            // the neck pivot, from the head's pose; Shoulder Drop and Shoulder Back are from the eyes looking ahead
            Vector3 pivot = head.position - head.up * neckPivot.x - head.forward * neckPivot.y;
            Vector3 neck = pivot - Vector3.up * (shoulderDrop - neckPivot.x) - fwd * (shoulderBack - neckPivot.y);

            if (hologram != _builtHologram || !Mathf.Approximately(upperArmLook, _builtUpper) ||
                !Mathf.Approximately(forearmLook, _builtFore))
            {
                _builtHologram = hologram; _builtUpper = upperArmLook; _builtFore = forearmLook;
                foreach (var s in new[] { _lUpper, _lFore, _rUpper, _rFore }) MakeVisual(s);
            }
            Vector3 lEnd = HandEnd(leftHand, ref _lWrist, ref _lHolo), rEnd = HandEnd(rightHand, ref _rWrist, ref _rHolo);
            if ((_lWrist == null || _rWrist == null) && Time.unscaledTime >= _nextWristSearch)
                _nextWristSearch = Time.unscaledTime + 1f;

            if (leftWristOverride != null && leftWristOverride.gameObject.activeInHierarchy) lEnd = leftWristOverride.position;
            if (rightWristOverride != null && rightWristOverride.gameObject.activeInHierarchy) rEnd = rightWristOverride.position;
            LeftShoulder = neck - right * shoulderHalfWidth;
            RightShoulder = neck + right * shoulderHalfWidth;
            Solve(LeftShoulder, lEnd, -right, fwd, _lUpper, _lFore, !armsDrawnElsewhere && !HandDrawsForearm(_lHolo));
            Solve(RightShoulder, rEnd, right, fwd, _rUpper, _rFore, !armsDrawnElsewhere && !HandDrawsForearm(_rHolo));
        }

        void Solve(Vector3 shoulder, Vector3 hand, Vector3 outward, Vector3 fwd, Segment upper, Segment fore, bool show)
        {
            float a = upperArmLength, b = forearmLength;
            if (upperShareOverride > 0.2f && upperShareOverride < 0.8f) { float whole = a + b; a = whole * upperShareOverride; b = whole - a; }
            Vector3 toHand = hand - shoulder;
            float d = Mathf.Clamp(toHand.magnitude, Mathf.Abs(a - b) + 1e-3f, a + b - 1e-3f);
            Vector3 dir = toHand.sqrMagnitude > 1e-6f ? toHand.normalized : -Vector3.up;

            // elbow bends toward the hint direction, perpendicular to shoulder->hand
            Vector3 hint = outward * elbowHint.x + Vector3.up * elbowHint.y + fwd * elbowHint.z;
            Vector3 bend = Vector3.ProjectOnPlane(hint, dir);
            if (bend.sqrMagnitude < 1e-6f) bend = Vector3.ProjectOnPlane(-Vector3.up, dir);
            bend.Normalize();

            float cosA = (a * a + d * d - b * b) / (2f * a * d);       // angle at the shoulder (law of cosines)
            float sinA = Mathf.Sqrt(Mathf.Max(0f, 1f - cosA * cosA));
            Vector3 elbow = shoulder + dir * (a * cosA) + bend * (a * sinA);

            Place(upper, shoulder, elbow, show);
            Place(fore, elbow, hand, show);
        }

        void Place(Segment s, Vector3 from, Vector3 to, bool show)
        {
            Vector3 v = to - from;
            float len = Mathf.Max(v.magnitude, 0.01f);
            s.go.transform.SetPositionAndRotation((from + to) * 0.5f,
                v.sqrMagnitude > 1e-8f ? Quaternion.LookRotation(v, Vector3.up) : Quaternion.identity);
            bool block = blockSensors && !replaying;
            s.col.enabled = block;
            s.col.radius = armRadius;
            s.col.height = len + armRadius * 2f;
            bool showShape = showJudgment && block && judgmentMaterial != null;
            if (showShape && s.judgment == null) s.judgment = new JudgmentShape(s.go.transform, judgmentMaterial);
            s.judgment?.Set(showShape, armRadius, len);
            s.visual.gameObject.SetActive(showArms && show);
            if (s.holo)
            {
                // the mesh runs from z = 0 to LookLength: start it at "from" and stretch it to the length
                s.visual.localPosition = new Vector3(0f, 0f, -len * 0.5f);
                s.visual.localRotation = Quaternion.identity;
                s.visual.localScale = new Vector3(1f, 1f, len / LookLength);
            }
            else
                // capsule primitive: 2 units tall, 1 unit wide
                s.visual.localScale = new Vector3(armRadius * 2f, (len + armRadius * 2f) * 0.5f, armRadius * 2f);
        }
    }
}
