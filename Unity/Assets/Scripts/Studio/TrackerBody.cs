using System.Collections.Generic;
using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// Puts TrackerBodySolver's pose on the avatar during a replay (MotionPlayer calls it after the recorded pose,
    /// so fingers and expression stay as recorded). Nothing to restore: MotionPlayer sets the whole recorded
    /// pose again every frame.
    /// </summary>
    public class TrackerBody
    {
        TrackerBodySolver _solver;
        MotionLog _log;
        Animator _avatar;
        float _raised;
        bool _missing;

        /// <summary>Use the headset and controllers only, even when the recording has trackers.</summary>
        public bool guess;

        /// <summary>True when the avatar's pose in this frame came from the trackers.</summary>
        public bool Applied { get; set; }

        /// <summary>Why it cannot pose the avatar, or null.</summary>
        public string Problem => _solver == null ? null : _solver.Problem ?? (_missing ? "tracker missing in this frame" : null);

        public TrackerBodySolver Solver => _solver;

        public bool Apply(MotionLog log, Animator avatar, double time, float floor, TrackerBodySolver.Settings settings)
        {
            if (_solver == null || log != _log || avatar != _avatar || log.Raised != _raised)
            {
                _log = log; _avatar = avatar; _raised = log.Raised;
                _solver = new TrackerBodySolver(ReadSkeleton(avatar), log, guess);
                if (_solver.Ready)
                    Debug.Log($"REPLAY tracker body: waist {_solver.WaistSerial}, feet {_solver.LeftFootSerial} / {_solver.RightFootSerial}, " +
                              $"your standing eye height {_solver.StandingEye:F3} m, device delay {_solver.Delay * 1000f:F0} ms");
                else Debug.LogWarning("REPLAY tracker body: " + _solver.Problem);
            }
            if (!_solver.Ready) return false;
            if (gridStep > 0 && !exact) return ApplyBetween(avatar, time, floor, settings);
            _missing = !_solver.Solve(time, floor, settings);
            if (_missing) return false;
            Put(avatar, _solver.Pos[TrackerBodySolver.Hips], _solver.Rot);
            return true;
        }

        // ---- between two poses (motion blur) ----
        // A pose with smoothed arms takes 13 solutions. The moments of a blurred picture are a few ms apart, so only poses at
        // steps of gridStep are worked out and the moments get the poses in between.

        /// <summary>Above 0: poses are worked out at gridFrom + n * gridStep only (s). Set with StartGrid.</summary>
        double gridStep, gridFrom;
        /// <summary>Works this pose out whatever the grid.</summary>
        public bool exact;

        class Key { public long at = long.MinValue; public Vector3 hips; public readonly Quaternion[] rot = new Quaternion[TrackerBodySolver.Count]; }
        Key _a = new Key(), _b = new Key();
        readonly Quaternion[] _between = new Quaternion[TrackerBodySolver.Count];

        /// <summary>From here on, poses only at steps of this length (s) from this time. 0: every pose is worked out.</summary>
        public void StartGrid(double from, double step)
        {
            gridFrom = from; gridStep = step;
            _a.at = _b.at = long.MinValue;
        }

        bool ApplyBetween(Animator avatar, double time, float floor, TrackerBodySolver.Settings settings)
        {
            double n = (time - gridFrom) / gridStep;
            long low = (long)System.Math.Floor(n + 1e-6);
            float k = Mathf.Clamp01((float)(n - low));
            if (_a.at != low && _b.at == low) (_a, _b) = (_b, _a);
            if (!Fill(_a, low, floor, settings)) return false;
            if (k < 1e-4f) { Put(avatar, _a.hips, _a.rot); return true; }
            if (!Fill(_b, low + 1, floor, settings)) return false;
            for (int b = 0; b < _between.Length; b++) _between[b] = Quaternion.Slerp(_a.rot[b], _b.rot[b], k);
            Put(avatar, Vector3.Lerp(_a.hips, _b.hips, k), _between);
            return true;
        }

        bool Fill(Key key, long at, float floor, TrackerBodySolver.Settings settings)
        {
            if (key.at == at) return true;
            double t = System.Math.Max(0, System.Math.Min(_log.Duration, gridFrom + at * gridStep));
            _missing = !_solver.Solve(t, floor, settings);
            if (_missing) { key.at = long.MinValue; return false; }
            key.at = at;
            key.hips = _solver.Pos[TrackerBodySolver.Hips];
            System.Array.Copy(_solver.Rot, key.rot, key.rot.Length);
            return true;
        }

        void Put(Animator avatar, Vector3 hips, Quaternion[] rot)
        {
            var root = avatar.transform;
            Vector3 parent = root.parent != null ? root.parent.lossyScale : Vector3.one;
            root.localScale = new Vector3(_solver.Scale / parent.x, _solver.Scale / parent.y, _solver.Scale / parent.z);
            for (int b = 0; b < TrackerBodySolver.Count; b++)        // parents first
            {
                var t = avatar.GetBoneTransform(TrackerBodySolver.Bones[b]);
                if (t == null) continue;
                if (b == TrackerBodySolver.Hips) t.position = hips;
                t.rotation = rot[b];
            }
        }

        /// <summary>The foot bone's height in the rest pose the mesh was bound in (a VRM stands on y = 0). 0: not found.</summary>
        static float AnkleHeight(Animator avatar, Transform foot)
        {
            foreach (var r in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                int i = r.sharedMesh != null ? System.Array.IndexOf(r.bones, foot) : -1;
                var bind = i >= 0 ? r.sharedMesh.bindposes : null;
                if (bind == null || i >= bind.Length) continue;
                float y = bind[i].inverse.GetColumn(3).y;
                if (y > 0.03f && y < 0.3f) return y;
            }
            return 0f;
        }

        static TrackerBodySolver.Skeleton ReadSkeleton(Animator avatar)
        {
            var s = new TrackerBodySolver.Skeleton();
            var bones = new Transform[TrackerBodySolver.Count];
            for (int b = 0; b < bones.Length; b++) bones[b] = avatar.GetBoneTransform(TrackerBodySolver.Bones[b]);
            for (int b = 0; b < bones.Length; b++)
            {
                s.parent[b] = -1;
                s.has[b] = bones[b] != null;
                if (b == TrackerBodySolver.Hips || bones[b] == null) continue;
                // up to the nearest bone in the list (bones have no rotation at rest, so offsets just add up)
                var t = bones[b];
                Vector3 sum = Vector3.zero;
                int p = -1;
                while (t != null && p < 0) { sum += t.localPosition; t = t.parent; p = t != null ? System.Array.IndexOf(bones, t) : -1; }
                s.has[b] = p >= 0;
                s.parent[b] = p;
                s.offset[b] = sum;
            }

            var head = bones[TrackerBodySolver.Head];
            Transform le = avatar.GetBoneTransform(HumanBodyBones.LeftEye), re = avatar.GetBoneTransform(HumanBodyBones.RightEye);
            s.eyes = le != null && re != null && le.parent == head && re.parent == head
                ? EyesFromHead((le.localPosition + re.localPosition) * 0.5f) : new Vector3(0f, 0.06f, 0.06f);
            Transform lm = avatar.GetBoneTransform(HumanBodyBones.LeftMiddleProximal), rm = avatar.GetBoneTransform(HumanBodyBones.RightMiddleProximal);
            s.palmLeft = lm != null ? lm.localPosition * 0.5f : new Vector3(-0.04f, 0f, 0f);
            s.palmRight = rm != null ? rm.localPosition * 0.5f : new Vector3(0.04f, 0f, 0f);
            s.ankle = AnkleHeight(avatar, VrmFile.MeshBone(avatar, HumanBodyBones.LeftFoot));
            for (int b = 0; b < bones.Length; b++) bones[b] = VrmFile.MeshBone(avatar, TrackerBodySolver.Bones[b]);      // the mesh's from here on
            var torso = ReadTorso(avatar, s, bones);
            if (torso != null) s.torso = torso;
            return s;
        }

        /// <summary>Where the eyes are, from the head bone. Some avatars have their eye bones behind the head bone, so
        /// that the eyes turn less: only the height of those is used.</summary>
        public static Vector3 EyesFromHead(Vector3 bones) => bones.z >= 0f ? bones : new Vector3(bones.x, bones.y, 0.06f);

        /// <summary>The torso's outline from the mesh (clothes included), in 4 cm steps, so the arms can stay out of it.
        /// Null when the mesh cannot be read.</summary>
        static TrackerBodySolver.Slice[] ReadTorso(Animator avatar, TrackerBodySolver.Skeleton s, Transform[] bones)
        {
            const float Step = 0.04f;
            float neck = s.FromHips(TrackerBodySolver.Neck).y, neckZ = s.FromHips(TrackerBodySolver.Neck).z;
            int n = Mathf.CeilToInt((neck + 0.12f) / Step);
            var xs = new List<float>[n]; var zs = new List<float>[n];
            for (int i = 0; i < n; i++) { xs[i] = new List<float>(); zs[i] = new List<float>(); }
            foreach (var r in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mesh = r.sharedMesh;
                if (mesh == null || !mesh.isReadable) continue;
                var rb = r.bones;
                int hips = System.Array.IndexOf(rb, bones[TrackerBodySolver.Hips]);
                var body = new bool[rb.Length];
                for (int b = TrackerBodySolver.Hips; b <= TrackerBodySolver.UpperChest; b++)
                {
                    int i = bones[b] != null ? System.Array.IndexOf(rb, bones[b]) : -1;
                    if (i >= 0) body[i] = true;
                }
                if (hips < 0) continue;
                Vector3 hipsAt = mesh.bindposes[hips].inverse.GetColumn(3);
                var v = mesh.vertices; var w = mesh.boneWeights;
                for (int i = 0; i < v.Length && i < w.Length; i++)
                {
                    if (w[i].weight0 < 0.5f || !body[w[i].boneIndex0]) continue;
                    Vector3 p = v[i] - hipsAt;
                    int k = Mathf.FloorToInt((p.y + 0.12f) / Step);
                    if (k >= 0 && k < n) { xs[k].Add(Mathf.Abs(p.x)); zs[k].Add(p.z - neckZ * p.y / neck); }
                }
            }
            var slices = new List<TrackerBodySolver.Slice>();
            for (int k = 0; k < n; k++)
            {
                if (xs[k].Count < 30) continue;
                xs[k].Sort(); zs[k].Sort();
                // without the outermost few percent: ribbons and buckles may be touched
                float At(List<float> l, float p) => l[Mathf.Clamp((int)(p * l.Count), 0, l.Count - 1)];
                float back = At(zs[k], 0.04f), front = At(zs[k], 0.96f);
                slices.Add(new TrackerBodySolver.Slice(-0.12f + (k + 0.5f) * Step, (front + back) * 0.5f, At(xs[k], 0.96f), (front - back) * 0.5f));
            }
            return slices.Count >= 3 ? slices.ToArray() : null;
        }
    }
}
