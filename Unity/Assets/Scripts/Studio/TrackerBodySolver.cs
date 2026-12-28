using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// Full-body IK of our own, for replays: poses a humanoid from the recorded headset and controllers, with hips and
    /// feet from trackers when the recording has them and they are calibrated (CalibrateTrackers), else worked out from
    /// the headset and controllers (BodyGuess). Only math here (no scene objects); TrackerBody feeds it and puts the
    /// result on the avatar.
    ///
    /// The player is shown at real size: the avatar is scaled so its eyes stand as high as the player's, and the
    /// head, hands and feet go where the devices really were.
    ///
    /// Every frame is solved on its own (no memory of the frame before), so seeking and offline renders give the
    /// same pose as playing. Needs an avatar whose bones have no rotation at rest (VRM 0.x).
    /// </summary>
    public class TrackerBodySolver
    {
        // ---- skeleton ----

        public const int Hips = 0, Spine = 1, Chest = 2, UpperChest = 3, Neck = 4, Head = 5,
            LShoulder = 6, LUpperArm = 7, LLowerArm = 8, LHand = 9, RShoulder = 10, RUpperArm = 11, RLowerArm = 12, RHand = 13,
            LUpperLeg = 14, LLowerLeg = 15, LFoot = 16, LToes = 17, RUpperLeg = 18, RLowerLeg = 19, RFoot = 20, RToes = 21,
            Count = 22;

        public static readonly HumanBodyBones[] Bones =
        {
            HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest, HumanBodyBones.Neck, HumanBodyBones.Head,
            HumanBodyBones.LeftShoulder, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand,
            HumanBodyBones.RightShoulder, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand,
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes,
            HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, HumanBodyBones.RightToes,
        };

        /// <summary>The torso's cross-section (an ellipse) at one height, at scale 1.</summary>
        public struct Slice
        {
            public float height;             // above the hips bone
            public float front;              // centre, forward of the line from hips to neck
            public float halfWidth, halfDepth;
            public Slice(float h, float f, float w, float d) { height = h; front = f; halfWidth = w; halfDepth = d; }
        }

        static readonly Slice[] DefaultTorso =
        {
            new Slice(-0.12f, 0.01f, 0.13f, 0.10f), new Slice(0f, 0.01f, 0.12f, 0.10f),
            new Slice(0.08f, 0.02f, 0.08f, 0.07f), new Slice(0.16f, 0.02f, 0.10f, 0.08f), new Slice(0.24f, 0.01f, 0.07f, 0.055f),
        };

        /// <summary>The avatar's proportions at scale 1.</summary>
        public class Skeleton
        {
            public readonly bool[] has = new bool[Count];
            public readonly int[] parent = new int[Count];           // nearest parent the avatar has (-1: hips)
            public readonly Vector3[] offset = new Vector3[Count];   // from that parent, at rest
            public Vector3 eyes;                                     // between the eyes, from the head bone
            public Vector3 palmLeft, palmRight;                      // palm center, from the hand bone
            public float ankle;                                      // ankle above the sole at rest (0: unknown)

            public Slice[] torso = DefaultTorso;                     // hips to neck, bottom up

            /// <summary>Why this skeleton cannot be used, or null.</summary>
            public string Problem()
            {
                foreach (int b in new[] { Hips, Spine, Head, LUpperArm, LLowerArm, LHand, RUpperArm, RLowerArm, RHand,
                                          LUpperLeg, LLowerLeg, LFoot, RUpperLeg, RLowerLeg, RFoot })
                    if (!has[b] || !has[Neck]) return "no " + TrackerBodySolver.Bones[b] + " bone";
                return null;
            }

            public Vector3 FromHips(int b)
            {
                Vector3 v = Vector3.zero;
                for (; b > 0; b = parent[b]) v += offset[b];
                return v;
            }
        }

        [Serializable] public class Settings
        {
            /// <summary>Set when saved. Recordings tuned before the arms were calmed (0) take the new arm defaults.</summary>
            public const int Version = 2;
            [HideInInspector] public int version;

            [Tooltip("Finds Cabinet Lift by itself: the height at which the avatar's hands are in the sensors that were " +
                     "pressed. Moving Cabinet Lift by hand switches this off.")]
            public bool autoLift;
            [Tooltip("Cabinet lift with this body (m).")]
            [Range(0f, 0.3f)] public float cabinetLift = 0f;
            [Tooltip("Avatar size against your own (1 = eyes as high as yours).")]
            [Range(0.8f, 1.25f)] public float height = 1.04f;
            [Tooltip("Averages the waist and foot trackers over this many seconds before and after.")]
            [Range(0f, 0.15f)] public float smoothing = 0.03f;
            [Tooltip("Where the head goes, forward of the hips. 1: the avatar's eyes exactly where the headset was; an " +
                     "avatar with a flat face and a short body then cranes its neck. 0: it leans at the angle you did.")]
            [Range(0f, 1f)] public float headReach = 0f;
            [Tooltip("The same for the arms: calms quick small movements. It looks both ways in time, so nothing comes late.")]
            [Range(0f, 0.2f)] public float handSmoothing = 0.06f;
            [Tooltip("Keeps arms and hands this far out of the body (m, about half the thickness of a forearm). 0 to 0.1.")]
            [Range(0f, 0.1f)] public float armThickness = 0.02f;
            [Tooltip("Keeps the whole arm out of the body, elbow and upper arm too, where Arm Thickness alone looks at " +
                     "the forearm and hand. Moves the elbow first and the hand only as far as needed.")]
            public bool clearArms;
            [Tooltip("With Clear Arms: how deep an arm may sink into the body's outline (clothes included) before it is " +
                     "moved out (m). Some overlap keeps relaxed arms where yours were, e.g. hands resting on a skirt.")]
            [Range(0f, 0.1f)] public float armOverlap = 0.05f;
            [Tooltip("An avatar's arms are often shorter than yours for its height. 1: the palms go exactly where the " +
                     "controllers were, so short arms are often straight. 0: the elbows bend as yours did and the " +
                     "hands fall short.")]
            [Range(0f, 1f)] public float handReach = 0.25f;
            [Tooltip("How much of your hands' distance sideways and forward is kept where Hand Reach shortens it. Higher " +
                     "keeps the hands further from the body.")]
            [Range(0f, 1f)] public float sideReach = 0.3f;
            [Tooltip("Elbow direction when nothing else decides (x out to the side, y up, z forward).")]
            public Vector3 elbowHint = new Vector3(0.45f, -1f, -0.35f);
            [Tooltip("How much the elbow moves to keep the wrist straight, against the elbow hint.")]
            [Range(0f, 3f)] public float wristComfort = 1f;
            [Tooltip("Share of the hand's twist the forearm takes (the rest twists the wrist).")]
            [Range(0f, 1f)] public float forearmTwist = 0.7f;
            [Tooltip("How far the collarbones follow a reaching hand.")]
            [Range(0f, 1f)] public float shoulderFollow = 0.25f;
            [Tooltip("Raises both shoulders (degrees, minus lowers them).")]
            [Range(-15f, 20f)] public float shoulderRaise = 10f;
            [Tooltip("How much the chest turns with the hands.")]
            [Range(0f, 1f)] public float chestTurn = 0.3f;
            [Tooltip("How far the knees are bent (degrees) at your usual stance in this recording. No tracker tells it, so it " +
                     "is set here; from there the hips rise and sink as the waist tracker did. Below about 20 the legs snap " +
                     "between straight and bent with every centimetre.")]
            [Range(5f, 60f)] public float kneeBend = 33f;
            [Tooltip("How much of your own up and down the hips make. 1: all of it; less keeps the knees calmer.")]
            [Range(0f, 1f)] public float hipsMotion = 0.7f;
            /// <summary>Raises the face by this many degrees (Motion Player's Head Pitch).</summary>
            [NonSerialized] public float headPitch;
            [Tooltip("0: the hips move as the waist tracker did. 1: the head keeps its exact height and pulls the hips along.")]
            [Range(0f, 1f)] public float hipsFollowHead = 0f;
            [Tooltip("Knee direction: 0 = where the hips face, 1 = where the foot points.")]
            [Range(0f, 1f)] public float kneeFollowsFoot = 0.6f;
        }

        // ---- result of the last Solve (world) ----

        public readonly Vector3[] Pos = new Vector3[Count];
        public readonly Quaternion[] Rot = new Quaternion[Count];
        public float Scale { get; private set; }

        // ---- calibration ----

        public string Problem { get; private set; }
        public bool Ready => Problem == null;
        /// <summary>How late the tracker poses are against the headset read in Unity (s).</summary>
        public float Delay { get; private set; }
        public float StandingEye { get; private set; }
        public string WaistSerial { get; private set; }
        public string LeftFootSerial { get; private set; }
        public string RightFootSerial { get; private set; }

        readonly Skeleton _sk;
        public Skeleton Sk => _sk;
        readonly MotionLog _log;
        float _size;                                  // avatar scale for the player's height
        float _ankleRest;                             // ankle above the sole, scale 1
        Quaternion _toScene = Quaternion.identity; Vector3 _toScenePos = Vector3.zero;     // tracking space -> scene
        Quaternion _waistRot, _leftFootRot, _rightFootRot, _headRot, _leftHandRot, _rightHandRot;   // device -> bone
        float _footSpread;                            // how far a foot usually is from under its hip joint
        float _waistHeight;                           // the waist tracker's usual height above the floor
        float _reach = 1f;                            // the player's arm length against the avatar's
        Vector3 _waistPos, _leftFootPos, _rightFootPos;                                             // bone from device, in the bone's axes

        const byte HeadsetRaw = 3, ControllerRaw = 4, TrackerRaw = 5;

        BodyGuess _guess;

        /// <summary>True when hips and feet are worked out from the headset and controllers alone (no trackers).</summary>
        public bool Guessing => _guess != null;

        /// <param name="guess">Use only the headset and controllers, even when the recording has trackers.</param>
        public TrackerBodySolver(Skeleton skeleton, MotionLog log, bool guess = false)
        {
            _sk = skeleton; _log = log;
            Problem = skeleton.Problem();
            if (Problem != null) return;
            if (!guess) Problem = "no tracker calibration";
            if (guess || Problem != null) Problem = CalibrateGuess();
        }

        /// <summary>Headset and controllers only. The headset sits level on the head, and the
        /// hands hold the controllers the way the arms in VR do (HoloArms).</summary>
        string CalibrateGuess()
        {
            var eye = new List<float>();
            foreach (var f in _log.Frames) eye.Add(f.head.pos.y - f.origin.pos.y);
            if (eye.Count < 100) return "recording too short";
            StandingEye = Percentile(eye, 0.98f);
            _ankleRest = _sk.ankle > 0f ? _sk.ankle : 0.07f * -_sk.FromHips(LFoot).y;
            float eyeRest = _ankleRest - _sk.FromHips(LFoot).y + _sk.FromHips(Head).y + _sk.eyes.y;
            if (StandingEye < 0.8f || eyeRest < 0.3f) return "cannot read the player's height";
            _size = StandingEye / eyeRest;
            _headRot = Quaternion.AngleAxis(-7f, Vector3.right);     // headsets are worn a little nose-down
            _leftHandRot = Quaternion.LookRotation(Vector3.down, Vector3.right) * Quaternion.Inverse(Quaternion.LookRotation(Vector3.left, Vector3.down));
            _rightHandRot = Quaternion.LookRotation(Vector3.down, Vector3.left) * Quaternion.Inverse(Quaternion.LookRotation(Vector3.right, Vector3.down));
            _guess = new BodyGuess(_log, StandingEye);
            MeasureReach();
            return null;
        }

        static bool Find(MotionLog.Frame f, byte kind, string serial, out MotionLog.Pose pose)
        {
            pose = default;
            if (f.devices == null) return false;
            foreach (var d in f.devices)
                if (d.kind == kind && (serial == null || d.serial == serial)) { pose = d.pose; return true; }
            return false;
        }

        /// <summary>How far the player's hands get from the shoulders, against the avatar's arm length, and how far apart the feet stand.</summary>
        void MeasureReach()
        {
            var set = new Settings { handReach = 1f, height = 1f, handSmoothing = 0f };
            var l = new List<float>(); var spread = new List<float>();
            int step = Mathf.Max(1, _log.Frames.Count / 400);
            for (int i = 0; i < _log.Frames.Count; i += step)
            {
                var f = _log.Frames[i];
                if (!Solve(f.time, f.origin.pos.y, set)) continue;
                foreach (int foot in new[] { LFoot, RFoot })
                {
                    Vector3 out_ = Pos[foot] - Pos[foot == LFoot ? LUpperLeg : RUpperLeg];
                    spread.Add(Mathf.Sqrt(out_.x * out_.x + out_.z * out_.z));
                }
                l.Add((f.left.pos - Rot[LHand] * (_sk.palmLeft * Scale) - Pos[LUpperArm]).magnitude);
                l.Add((f.right.pos - Rot[RHand] * (_sk.palmRight * Scale) - Pos[RUpperArm]).magnitude);
            }
            _footSpread = Percentile(spread, 0.5f);
            float arm = (_sk.offset[LLowerArm].magnitude + _sk.offset[LHand].magnitude) * _size;
            _reach = Mathf.Max(1f, Percentile(l, 0.98f) / arm);
        }

        // ---- devices ----

        bool RawDevice(double t, byte kind, string serial, out MotionLog.Pose pose)
        {
            pose = default;
            int i = _log.IndexAt(t), j = Mathf.Min(i + 1, _log.Frames.Count - 1);
            var a = _log.Frames[i]; var b = _log.Frames[j];
            if (!Find(a, kind, serial, out var pa)) return false;
            if (!Find(b, kind, serial, out var pb)) { pose = pa; return true; }
            float k = b.time <= a.time ? 0f : Mathf.Clamp01((float)((t - a.time) / (b.time - a.time)));
            pose = new MotionLog.Pose { pos = Vector3.Lerp(pa.pos, pb.pos, k), rot = Quaternion.Slerp(pa.rot, pb.rot, k) };
            return true;
        }

        /// <summary>A device at log time t, in the scene, without its delay, averaged over t ± half seconds.</summary>
        bool Device(double t, byte kind, string serial, float half, out MotionLog.Pose pose)
        {
            t += Delay;
            if (!RawDevice(t, kind, serial, out pose)) return false;
            if (half > 0.001f)
            {
                Vector3 sum = Vector3.zero; Vector4 turn = Vector4.zero; float weight = 0f;
                for (int n = -4; n <= 4; n++)
                {
                    if (!RawDevice(t + half * n / 4.0, kind, serial, out var p)) continue;
                    float w = 5 - Mathf.Abs(n);
                    sum += p.pos * w; weight += w;
                    turn += Same(p.rot, pose.rot) * w;
                }
                pose.pos = sum / weight; pose.rot = FromVector(turn);
            }
            pose.pos = _toScene * pose.pos + _toScenePos;
            pose.rot = _toScene * pose.rot;
            return true;
        }

        // ---- solving ----

        /// <summary>The headset (0) or a controller (1 left, 2 right) as Unity read it, averaged over t ± half.</summary>
        MotionLog.Pose InScene(double t, int which, float half)
        {
            MotionLog.Pose At(double time)
            {
                int i = _log.IndexAt(time), j = Mathf.Min(i + 1, _log.Frames.Count - 1);
                var a = _log.Frames[i]; var b = _log.Frames[j];
                float k = b.time <= a.time ? 0f : Mathf.Clamp01((float)((time - a.time) / (b.time - a.time)));
                var p = which == 0 ? a.head : which == 1 ? a.left : a.right;
                var q = which == 0 ? b.head : which == 1 ? b.left : b.right;
                return new MotionLog.Pose { pos = Vector3.Lerp(p.pos, q.pos, k), rot = Quaternion.Slerp(p.rot, q.rot, k) };
            }
            var pose = At(t);
            if (half <= 0.001f) return pose;
            Vector3 sum = Vector3.zero; Vector4 turn = Vector4.zero; float weight = 0f;
            for (int n = -6; n <= 6; n++)
            {
                var p = At(t + half * n / 6.0);
                float w = 7 - Mathf.Abs(n);
                sum += p.pos * w; weight += w; turn += Same(p.rot, pose.rot) * w;
            }
            return new MotionLog.Pose { pos = sum / weight, rot = FromVector(turn) };
        }

        /// <summary>Poses the body at log time t from the recorded devices; floor is the floor's height in the scene.
        /// False: a tracker is missing at this moment.</summary>
        public bool Solve(double t, float floor, Settings set)
        {
            if (set.handSmoothing <= 0.001f) return SolveOnce(t, floor, set);
            // The arms are solved at a few moments around t and averaged, seen from the chest. Averaging the solved
            // arms (not just the hands that go in) also calms the elbow and the way around the body.
            const int Side = 6;
            Vector3 lWrist = Vector3.zero, lElbow = Vector3.zero, rWrist = Vector3.zero, rElbow = Vector3.zero;
            Vector4 lTurn = Vector4.zero, rTurn = Vector4.zero;
            float weight = 0f;
            int chest = _sk.parent[Neck];
            for (int m = 1; m <= 2 * Side + 1; m++)
            {
                int n = m <= Side ? -m : m - Side;                  // the middle one last: its body stays in Pos and Rot
                if (m == 2 * Side + 1) n = 0;
                double at = t + set.handSmoothing * n / Side;
                if (!SolveOnce(Math.Max(0, Math.Min(_log.Duration, at)), floor, set)) { if (n == 0) return false; continue; }
                float w = Side + 1 - Mathf.Abs(n);
                Quaternion back = Quaternion.Inverse(Rot[chest]);
                lWrist += back * (Pos[LHand] - Pos[LUpperArm]) * w; lElbow += back * (Pos[LLowerArm] - Pos[LUpperArm]) * w;
                rWrist += back * (Pos[RHand] - Pos[RUpperArm]) * w; rElbow += back * (Pos[RLowerArm] - Pos[RUpperArm]) * w;
                lTurn += Same(back * Rot[LHand], weight > 0f ? FromVector(lTurn) : Quaternion.identity) * w;
                rTurn += Same(back * Rot[RHand], weight > 0f ? FromVector(rTurn) : Quaternion.identity) * w;
                weight += w;
            }
            PlaceArm(LUpperArm, LLowerArm, LHand, lWrist / weight, lElbow / weight, FromVector(lTurn), set);
            PlaceArm(RUpperArm, RLowerArm, RHand, rWrist / weight, rElbow / weight, FromVector(rTurn), set);
            return true;
        }

        void PlaceArm(int upper, int lower, int hand, Vector3 wrist, Vector3 elbow, Quaternion handRot, Settings set)
        {
            Quaternion chest = Rot[_sk.parent[Neck]];
            Limb(upper, lower, hand, Pos[upper] + chest * wrist, chest * (elbow - wrist * 0.5f), Vector3.back, Scale);
            PlaceHand(lower, hand, chest * handRot, Scale, set);
        }

        static readonly float[] UpperSpots = { 0.45f, 0.65f, 0.85f }, LowerSpots = { 0f, 0.2f, 0.4f, 0.6f, 0.8f, 1f };

        /// <summary>How far to move the wrist so that the whole arm comes out of the torso (a weighted mix of the
        /// pushes along the arm, so it changes smoothly).</summary>
        Vector3 ClearArm(int upper, int lower, int hand, float side, float s, Settings set)
        {
            Vector3 push = Vector3.zero;
            float sum = 0.002f;
            foreach (float k in UpperSpots)
            {
                // next to the armpit the arm always touches the body
                float part = Mathf.InverseLerp(0.2f, 0.8f, k);
                Vector3 p = OutOfTorso(Vector3.Lerp(Pos[upper], Pos[lower], k), set.armThickness * part, s, side) * part;
                push += p * p.magnitude; sum += p.magnitude;
            }
            foreach (float k in LowerSpots)
            {
                Vector3 p = OutOfTorso(Vector3.Lerp(Pos[lower], Pos[hand], k), set.armThickness, s, side);
                push += p * p.magnitude; sum += p.magnitude;
            }
            return push / sum;
        }

        /// <summary>Shares the hand's twist between forearm and wrist.</summary>
        void PlaceHand(int lower, int hand, Quaternion handRot, float s, Settings set)
        {
            Vector3 axis = _sk.offset[hand].normalized;
            Quaternion twist = Twist(Quaternion.Inverse(Rot[lower]) * handRot, axis);
            Place(lower, Rot[lower] * Quaternion.Slerp(Quaternion.identity, twist, set.forearmTwist), s);
            Place(hand, handRot, s);
        }

        float _overlap;     // Settings.armOverlap of the solve under way

        bool SolveOnce(double t, float floor, Settings set)
        {
            _overlap = set.armOverlap;
            MotionLog.Pose head = InScene(t, 0, set.smoothing), left = InScene(t, 1, 0.02f), right = InScene(t, 2, 0.02f);
            MotionLog.Pose waist = default, lf = default, rf = default;
            if (_guess == null && (!Device(t, TrackerRaw, WaistSerial, set.smoothing, out waist) ||
                                   !Device(t, TrackerRaw, LeftFootSerial, set.smoothing, out lf) ||
                                   !Device(t, TrackerRaw, RightFootSerial, set.smoothing, out rf))) return false;
            var body = _guess != null ? _guess.At(t) : default;
            float s = Scale = _size * set.height;

            // where the devices put the ends of the body
            Quaternion headRot = head.rot * _headRot * Quaternion.AngleAxis(-set.headPitch, Vector3.right);
            Vector3 headPos = head.pos + Vector3.up * (StandingEye * (set.height - 1f)) - headRot * (_sk.eyes * s);
            Quaternion hipsRot = _guess != null ? body.hipsRot : waist.rot * _waistRot;
            Vector3 hipsPos = _guess != null ? body.hips : waist.pos + Yaw(hipsRot) * _waistPos;
            // up and down as the waist tracker went, but easing off before the legs are straight
            float stance = StanceHeight(set.kneeBend, s), rise = (_guess != null ? body.hips.y : waist.pos.y - floor - _waistHeight) * set.hipsMotion;
            float room = Mathf.Max(0.005f, StanceHeight(Mathf.Min(8f, set.kneeBend), s) - stance);
            if (rise > 0f) rise = room * (1f - Mathf.Exp(-rise / room));
            hipsPos.y = floor + stance + rise;
            // Your eyes are some 8 cm in front of the joint your head turns on, an avatar's often only 3. And the same
            // lean carries the head less far forward on a shorter body.
            Vector3 headBack = headPos - headRot * Vector3.forward * Mathf.Max(0f, StandingEye * 0.05f - _sk.eyes.z * s);
            float shorter = Mathf.Min(1f, _sk.FromHips(Head).magnitude * s / (StandingEye * 0.39f));
            headBack = new Vector3(Mathf.Lerp(hipsPos.x, headBack.x, shorter), headBack.y, Mathf.Lerp(hipsPos.z, headBack.z, shorter));
            headPos = Vector3.Lerp(headBack, headPos, set.headReach);
            Quaternion lHandRot = left.rot * _leftHandRot, rHandRot = right.rot * _rightHandRot;
            Vector3 lWrist = left.pos - lHandRot * (_sk.palmLeft * s), rWrist = right.pos - rHandRot * (_sk.palmRight * s);
            Quaternion lFootRot, rFootRot;
            Vector3 lAnkle, rAnkle;
            if (_guess != null)
            {
                lFootRot = body.leftRot; rFootRot = body.rightRot;
                Vector3 sole = Vector3.up * (floor + _ankleRest * s);
                lAnkle = OnFloor(body.left + sole, lFootRot, LToes, floor, s);
                rAnkle = OnFloor(body.right + sole, rFootRot, RToes, floor, s);
                // a foot in the air comes along with the body; only a standing one holds the hips down
                lAnkle = Vector3.Lerp(lAnkle, InReach(hipsPos, hipsRot, LUpperLeg, lAnkle, s), body.leftFree);
                rAnkle = Vector3.Lerp(rAnkle, InReach(hipsPos, hipsRot, RUpperLeg, rAnkle, s), body.rightFree);
                hipsPos.y = Mathf.Min(hipsPos.y, Mathf.Min(WithinLegs(hipsPos, hipsRot, LUpperLeg, lAnkle, s), WithinLegs(hipsPos, hipsRot, RUpperLeg, rAnkle, s)));
            }
            else
            {
                lFootRot = lf.rot * _leftFootRot; rFootRot = rf.rot * _rightFootRot;
                lAnkle = OnFloor(lf.pos + Yaw(lFootRot) * _leftFootPos, lFootRot, LToes, floor, s);
                rAnkle = OnFloor(rf.pos + Yaw(rFootRot) * _rightFootPos, rFootRot, RToes, floor, s);
            }

            SolveSpine(hipsPos, hipsRot, headPos, headRot, lWrist, rWrist, s, set);
            SolveArm(LShoulder, LUpperArm, LLowerArm, LHand, lWrist, lHandRot, -1f, s, set);
            SolveArm(RShoulder, RUpperArm, RLowerArm, RHand, rWrist, rHandRot, 1f, s, set);
            SolveLeg(LUpperLeg, LLowerLeg, LFoot, LToes, lAnkle, lFootRot, s, set);
            SolveLeg(RUpperLeg, RLowerLeg, RFoot, RToes, rAnkle, rFootRot, s, set);
            return true;
        }

        /// <summary>The ankle, moved sideways toward the body until the leg can reach it.</summary>
        Vector3 InReach(Vector3 hips, Quaternion hipsRot, int upper, Vector3 ankle, float s)
        {
            Vector3 joint = hips + hipsRot * (_sk.offset[upper] * s), away = ankle - joint;
            float leg = (_sk.offset[LLowerLeg].magnitude + _sk.offset[LFoot].magnitude) * s * 0.97f;
            float far = Mathf.Sqrt(away.x * away.x + away.z * away.z), most = Mathf.Sqrt(Mathf.Max(0.0025f, leg * leg - away.y * away.y));
            if (far <= most) return ankle;
            return new Vector3(joint.x + away.x * most / far, ankle.y, joint.z + away.z * most / far);
        }

        /// <summary>How high the hips may be for a leg to reach its foot without being quite straight.</summary>
        float WithinLegs(Vector3 hips, Quaternion hipsRot, int upper, Vector3 ankle, float s)
        {
            Vector3 joint = hipsRot * (_sk.offset[upper] * s), to = hips + joint - ankle;
            float leg = (_sk.offset[LLowerLeg].magnitude + _sk.offset[LFoot].magnitude) * s * 0.985f;
            return ankle.y - joint.y + Mathf.Sqrt(Mathf.Max(0.04f, leg * leg - to.x * to.x - to.z * to.z));
        }

        /// <summary>Height of the hips bone above the floor with the feet where they usually are and both knees bent this much.</summary>
        float StanceHeight(float bend, float s)
        {
            float a = _sk.offset[LLowerLeg].magnitude, b = _sk.offset[LFoot].magnitude;
            float leg = Mathf.Sqrt(a * a + b * b + 2f * a * b * Mathf.Cos(bend * Mathf.PI / 180f));
            // the feet usually stand apart or a step ahead, not right under the hips
            return (_ankleRest - _sk.offset[LUpperLeg].y) * s + Mathf.Sqrt(Mathf.Max(0.01f, leg * leg * s * s - _footSpread * _footSpread));
        }

        /// <summary>Lifts an ankle whose foot would go through the floor.</summary>
        Vector3 OnFloor(Vector3 ankle, Quaternion foot, int toes, float floor, float s)
        {
            float low = Mathf.Min(0f, ankle.y - _ankleRest * s * 0.9f - floor);
            if (_sk.has[toes])
            {
                float toeRest = Mathf.Max(0f, _ankleRest + _sk.offset[toes].y) * s * 0.8f;
                low = Mathf.Min(low, (ankle + foot * (_sk.offset[toes] * s)).y - toeRest - floor);
            }
            return ankle - Vector3.up * low;
        }

        void Place(int b, Quaternion rot, float s)
        {
            Rot[b] = rot;
            if (b != Hips) Pos[b] = Pos[_sk.parent[b]] + Rot[_sk.parent[b]] * (_sk.offset[b] * s);
        }

        static readonly int[] Column = { Spine, Chest, UpperChest, Neck };

        void SolveSpine(Vector3 hipsPos, Quaternion hipsRot, Vector3 headPos, Quaternion headRot,
                        Vector3 lWrist, Vector3 rWrist, float s, Settings set)
        {
            // The spine hardly stretches or shortens. The hips stay where the waist tracker had them and the head gives
            // way: pulled along by every nod, the hips would bob and the knees pump.
            float length = (_sk.FromHips(Head) * s).magnitude;
            Vector3 up = headPos - hipsPos;
            float d = Mathf.Clamp(up.magnitude, length * 0.985f, length * 0.999f);
            headPos = Vector3.Lerp(hipsPos + up.normalized * d, headPos, set.hipsFollowHead);
            hipsPos = headPos - up.normalized * d;

            // turn and bend shared out between hips and head; the hands turn the chest a little too
            Quaternion rel = Quaternion.Inverse(hipsRot) * headRot;
            Quaternion turn = Twist(rel, Vector3.up), lean = rel * Quaternion.Inverse(turn);
            Vector3 across = Quaternion.Inverse(hipsRot) * (rWrist - lWrist);
            float reach = Mathf.Atan2(-across.z, 0.5f + Mathf.Abs(across.x)) * Mathf.Rad2Deg * set.chestTurn;
            Pos[Hips] = hipsPos; Rot[Hips] = hipsRot;
            foreach (int b in Column)
            {
                if (!_sk.has[b]) continue;
                float yaw = b == Spine ? 0.12f : b == Neck ? 0.65f : 0.3f, bend = b == Spine ? 0.05f : b == Neck ? 0.3f : 0.12f;
                float hands = b == Spine ? 0.4f : b == Neck ? 0.3f : 1f;
                Place(b, hipsRot * Quaternion.Slerp(Quaternion.identity, lean, bend) * Quaternion.Slerp(Quaternion.identity, turn, yaw)
                         * Quaternion.AngleAxis(reach * hands, Vector3.up), s);
            }
            Place(Head, headRot, s);

            // lean the column until the head is where the headset was
            for (int n = 0; n < 16; n++)
                foreach (int b in Column)
                {
                    if (!_sk.has[b]) continue;
                    Quaternion q = Quaternion.Slerp(Quaternion.identity,
                        Quaternion.FromToRotation(Pos[Head] - Pos[b], headPos - Pos[b]), b == Neck ? 0.1f : 0.45f);
                    for (int c = b; c <= Neck; c++) if (_sk.has[c]) Place(c, q * Rot[c], s);
                    Place(Head, headRot, s);
                }
            Vector3 miss = headPos - Pos[Head];
            for (int b = Hips; b <= Head; b++) Pos[b] += miss;
        }

        void SolveArm(int shoulder, int upper, int lower, int hand, Vector3 wrist, Quaternion handRot, float side, float s, Settings set)
        {
            int chest = _sk.parent[_sk.has[shoulder] ? shoulder : upper];
            Quaternion chestRot = Rot[chest];
            float a = _sk.offset[lower].magnitude * s, b = _sk.offset[hand].magnitude * s;
            if (_sk.has[shoulder])
            {
                // the collarbone follows the hand, more when it reaches far
                Place(shoulder, chestRot, s);
                Place(upper, chestRot, s);
                Vector3 to = Quaternion.Inverse(chestRot) * (wrist - Pos[shoulder]);
                if (to.y < 0f) to.y *= 0.15f;                       // a hanging arm does not pull its shoulder down
                to = chestRot * to;
                float far = Smooth(Mathf.InverseLerp(0.75f, 1.1f, (wrist - Pos[upper]).magnitude / (a + b)));
                Quaternion q = Quaternion.FromToRotation(Pos[upper] - Pos[shoulder], to);
                float angle = Quaternion.Angle(Quaternion.identity, q);
                float part = set.shoulderFollow * (0.25f + 0.75f * far) * Mathf.Min(1f, 60f / Mathf.Max(angle, 1f));
                Quaternion raise = Quaternion.AngleAxis(set.shoulderRaise * side, chestRot * Vector3.forward);
                Place(shoulder, raise * Quaternion.Slerp(Quaternion.identity, q, part) * chestRot, s);
            }
            Place(upper, Rot[_sk.parent[upper]], s);

            // A shorter arm: somewhere between your elbow's bend and your hand's place, never quite straight. Up and
            // down the hand's way is shortened most; sideways and forward less, so it stays as clear of the slim body as
            // yours was of you.
            Vector3 reach = wrist - Pos[upper];
            float down = Mathf.Lerp(1f / _reach, 1f, set.handReach), out_ = Mathf.Lerp(down, 1f, set.sideReach);
            reach = new Vector3(reach.x * out_, reach.y * down, reach.z * out_);
            float want = reach.magnitude, soft = (a + b) * 0.85f, rest = (a + b) * 0.145f;
            if (want > soft) want = soft + rest * (1f - Mathf.Exp(-(want - soft) / rest));
            wrist = Pos[upper] + reach.normalized * want;

            float thick = set.armThickness;
            wrist += OutOfTorso(wrist, thick, s, set.clearArms ? side : 0f);
            Vector3 pole = Elbow(upper, lower, hand, wrist, handRot, side, s, set);
            Limb(upper, lower, hand, wrist, pole, Vector3.back, s);
            // the forearm can still cut through the belly between a free elbow and a free hand: move the hand out
            // (a weighted mix over the forearm, always the same number of steps: picking the deepest point, or stopping
            // when it is good enough, makes the hand tremble)
            for (int n = 0; n < 6 && set.clearArms; n++)
            {
                wrist += ClearArm(upper, lower, hand, side, s, set);
                Limb(upper, lower, hand, wrist, Elbow(upper, lower, hand, wrist, handRot, side, s, set), Vector3.back, s);
            }
            for (int n = 0; n < 3 && thick > 0f && !set.clearArms; n++)
            {
                Vector3 push = Vector3.zero; float sum = 0.002f;
                for (int k = 4; k <= 10; k++)
                {
                    Vector3 p = OutOfTorso(Vector3.Lerp(Pos[lower], Pos[hand], k / 10f), thick, s);
                    float w = p.magnitude;
                    push += p * w; sum += w;
                }
                wrist += push / sum;
                pole = Elbow(upper, lower, hand, wrist, handRot, side, s, set);
                Limb(upper, lower, hand, wrist, pole, Vector3.back, s);
            }

            PlaceHand(lower, hand, handRot, s, set);
        }

        static float SoftOver(float x) => x <= 0f ? 0f : x < 0.2f ? x * x * 2.5f : x - 0.1f;

        /// <summary>How to move a point so it is outside the torso (zero when it is well clear). Starts gently a little
        /// off the skin, and prefers the front: hands play in front of the body. side: the arm's own side (-1 left,
        /// 1 right) when the whole arm is to stay out.</summary>
        Vector3 OutOfTorso(Vector3 point, float thick, float s, float side = 0f)
        {
            if (thick <= 0f) return Vector3.zero;
            int chest = _sk.parent[Neck] >= 0 ? _sk.parent[Neck] : Spine;
            Vector3 line = Pos[Neck] - Pos[Hips];
            float along = Vector3.Dot(point - Pos[Hips], line) / line.sqrMagnitude;
            float height = along * _sk.FromHips(Neck).magnitude;
            var t = _sk.torso;
            float edge = 0.05f, bottom = t[0].height, top = t[t.Length - 1].height;
            float fade = Mathf.Min(Mathf.Clamp01((height - bottom + edge) / edge), Mathf.Clamp01((top - height) / edge));
            if (fade <= 0f) return Vector3.zero;
            int i = 0;
            while (i < t.Length - 2 && t[i + 1].height < height) i++;
            float k = Mathf.InverseLerp(t[i].height, t[i + 1].height, height);
            float w = Mathf.Lerp(t[i].halfWidth, t[i + 1].halfWidth, k) * s + thick, d = Mathf.Lerp(t[i].halfDepth, t[i + 1].halfDepth, k) * s + thick;
            Quaternion rot = Quaternion.Slerp(Rot[Hips], Rot[chest], Mathf.Clamp01(along * 1.5f));
            Vector3 q = Quaternion.Inverse(rot) * (point - Pos[Hips] - line * along);
            float x = q.x / w, z = (q.z - Mathf.Lerp(t[i].front, t[i + 1].front, k) * s) / d;
            if (side != 0f)
            {
                // An arm leaves the body to the front, or to its own side when that is the shorter way. Never to the
                // nearest side: an arm that reaches across would jump from one to the other.
                // (the outline is a little boxier than the ellipse: its edges would be vertical)
                float ahead = SoftOver(1f - x * x * x * x - z) * d, aside = SoftOver(1f - z * z * z * z + x * side) * w;
                float a2 = ahead * ahead, b2 = aside * aside, both = a2 + b2 + 1e-8f;
                fade *= Smooth(Mathf.InverseLerp(-1.2f, -0.6f, z));     // behind the back: leave it
                float front = b2 / both;                             // the longer way counts less
                Vector3 v = new Vector3(side * aside * (1f - front), 0f, ahead * front) * fade;
                // a little overlap is let be: only what goes deeper is moved out
                float len = v.magnitude;
                if (_overlap > 0f && len > 1e-6f) v *= Mathf.Max(0f, len - _overlap) / len;
                return rot * v;
            }
            float r = Mathf.Sqrt(x * x + z * z);
            const float Near = 1.15f;                               // where it starts to give way
            if (r >= Near) return Vector3.zero;
            float u = r / Near, outTo = 1f + (Near - 1f) * u * u * u * u * u;
            float ez = z + (1f - Mathf.Min(1f, r)) * 0.6f, m = Mathf.Sqrt(x * x + ez * ez);
            float dx = m > 1e-4f ? x / m : 0f, dz = m > 1e-4f ? ez / m : 1f;
            return rot * new Vector3((dx * outTo - x) * w, 0f, (dz * outTo - z) * d) * fade;
        }

        Vector3 Elbow(int upper, int lower, int hand, Vector3 wrist, Quaternion handRot, float side, float s, Settings set)
        {
            Quaternion chestRot = Rot[_sk.parent[Neck]];
            float a = _sk.offset[lower].magnitude * s, b = _sk.offset[hand].magnitude * s;
            // elbow: try every direction around the arm, and average them by how well each keeps the wrist straight
            // and the elbow low (an average moves smoothly where picking the best would jump)
            Vector3 from = Pos[upper], dir = (wrist - from).normalized;
            float d = Reach(wrist - from, a, b);
            float cos = Mathf.Clamp((a * a + d * d - b * b) / (2f * a * d), -1f, 1f), off = a * Mathf.Sqrt(1f - cos * cos);
            Vector3 hint = chestRot * new Vector3(set.elbowHint.x * side, set.elbowHint.y, set.elbowHint.z).normalized;
            Vector3 u = Vector3.ProjectOnPlane(hint, dir);
            u = u.sqrMagnitude > 1e-6f ? u.normalized : Vector3.ProjectOnPlane(chestRot * Vector3.back, dir).normalized;
            Vector3 v = Vector3.Cross(dir, u), handAxis = handRot * _sk.offset[hand].normalized;
            if (set.clearArms)
            {
                // The same, but only from the hint outwards and up, and averaging the angle: with the whole circle the
                // elbow would flip between the two ways around the body.
                float turn = 0f, all = 0f;
                for (int n = -3; n <= 14; n++)
                {
                    float angle = n * Mathf.PI / 18f;
                    Vector3 way = u * Mathf.Cos(angle) + v * (Mathf.Sin(angle) * side);
                    Vector3 elbow = from + dir * (a * cos) + way * off, end = from + dir * d;
                    float wristBend = Vector3.Angle(end - elbow, handAxis) / 60f, fromHint = angle * Mathf.Rad2Deg / 70f;
                    float inside = (OutOfTorso(elbow, set.armThickness, s, side).magnitude
                                    + OutOfTorso(Vector3.Lerp(from, elbow, 0.7f), set.armThickness * 0.8f, s, side).magnitude
                                    + OutOfTorso(Vector3.Lerp(elbow, end, 0.33f), set.armThickness, s, side).magnitude) / 0.05f;
                    float w = Mathf.Exp(-3f * (set.wristComfort * wristBend * wristBend + fromHint * fromHint + inside)) + 1e-12f;
                    turn += angle * w; all += w;
                }
                turn /= all;
                return u * Mathf.Cos(turn) + v * (Mathf.Sin(turn) * side);
            }
            Vector3 pole = Vector3.zero;
            for (int n = 0; n < 24; n++)
            {
                float angle = n * Mathf.PI / 12f;
                Vector3 way = u * Mathf.Cos(angle) + v * Mathf.Sin(angle);
                Vector3 elbow = from + dir * (a * cos) + way * off;
                float wristBend = Vector3.Angle(from + dir * d - elbow, handAxis) / 60f;
                float fromHint = Vector3.Angle(way, hint) / 70f;
                float inside = (OutOfTorso(elbow, set.armThickness, s).magnitude
                                + OutOfTorso(Vector3.Lerp(elbow, from + dir * d, 0.5f), set.armThickness, s).magnitude) / 0.08f;
                pole += way * Mathf.Exp(-3f * (set.wristComfort * wristBend * wristBend + fromHint * fromHint + inside));
            }
            return pole.sqrMagnitude > 1e-12f ? pole.normalized : u;
        }

        void SolveLeg(int upper, int lower, int foot, int toes, Vector3 ankle, Quaternion footRot, float s, Settings set)
        {
            Place(upper, Rot[Hips], s);
            Vector3 hipsWay = Yaw(Rot[Hips]) * Vector3.forward, footWay = Yaw(footRot) * Vector3.forward;
            Vector3 pole = Vector3.Slerp(hipsWay, footWay, set.kneeFollowsFoot);
            Limb(upper, lower, foot, ankle, pole, Vector3.forward, s);
            Place(foot, footRot, s);
            if (_sk.has[toes]) Place(toes, footRot, s);
        }

        static float Reach(Vector3 to, float a, float b) => Mathf.Clamp(to.magnitude, Mathf.Abs(a - b) + 1e-3f, (a + b) * 0.9995f);

        /// <summary>Two-bone IK: the joint goes toward pole; restPole is where it points in the rest pose, so the
        /// bones also roll as that joint would.</summary>
        void Limb(int upper, int lower, int end, Vector3 target, Vector3 pole, Vector3 restPole, float s)
        {
            float a = _sk.offset[lower].magnitude * s, b = _sk.offset[end].magnitude * s;
            Vector3 from = Pos[upper], dir = (target - from).normalized;
            float d = Reach(target - from, a, b);
            float cos = Mathf.Clamp((a * a + d * d - b * b) / (2f * a * d), -1f, 1f);
            Vector3 bend = Vector3.ProjectOnPlane(pole, dir).normalized;
            Vector3 joint = from + dir * (a * cos) + bend * (a * Mathf.Sqrt(1f - cos * cos));
            Vector3 tip = from + dir * d;
            Place(upper, Quaternion.LookRotation(joint - from, bend) * Quaternion.Inverse(Quaternion.LookRotation(_sk.offset[lower], restPole)), s);
            Place(lower, Quaternion.LookRotation(tip - joint, bend) * Quaternion.Inverse(Quaternion.LookRotation(_sk.offset[end], restPole)), s);
            Pos[end] = tip;
        }

        // ---- math ----

        static float Smooth(float x) => x * x * (3f - 2f * x);

        /// <summary>Only the turn about the vertical.</summary>
        static Quaternion Yaw(Quaternion q)
        {
            Vector3 f = q * Vector3.forward; f.y = 0f;
            return f.sqrMagnitude < 1e-8f ? Quaternion.identity : Quaternion.LookRotation(f.normalized, Vector3.up);
        }

        /// <summary>The part of q that turns about axis, by the shorter way.</summary>
        static Quaternion Twist(Quaternion q, Vector3 axis)
        {
            float along = q.x * axis.x + q.y * axis.y + q.z * axis.z;
            float m = Mathf.Sqrt(along * along + q.w * q.w);
            if (m < 1e-6f) return Quaternion.identity;
            if (q.w < 0f) m = -m;
            return new Quaternion(axis.x * along / m, axis.y * along / m, axis.z * along / m, q.w / m);
        }

        static Vector4 Same(Quaternion q, Quaternion like)
        {
            float g = Quaternion.Dot(q, like) < 0f ? -1f : 1f;
            return new Vector4(q.x * g, q.y * g, q.z * g, q.w * g);
        }

        static Quaternion FromVector(Vector4 v)
        {
            float m = Mathf.Sqrt(v.x * v.x + v.y * v.y + v.z * v.z + v.w * v.w);
            return m < 1e-9f ? Quaternion.identity : new Quaternion(v.x / m, v.y / m, v.z / m, v.w / m);
        }

        static float Percentile(List<float> l, float p)
        {
            if (l.Count == 0) return 0f;
            var s = new List<float>(l);
            s.Sort();
            return s[Mathf.Clamp(Mathf.RoundToInt(p * (s.Count - 1)), 0, s.Count - 1)];
        }
    }
}
