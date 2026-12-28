using System.Collections.Generic;
using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// Hair and skirt (VRM spring bones) of the replayed avatar, moved by the replay's time instead of the clock: they stop
    /// with a pause and slow down with the playback speed. After a jump, the motion of the seconds before the new place is
    /// gone through without showing it (BeforePose), so they hang as if the replay had been played up to there.
    ///
    /// A render (ReplayRender) moves them once per video frame with Step.
    /// </summary>
    [DefaultExecutionOrder(2090)]        // after everything that moves the avatar, before ReplayRender (2100)
    public class ReplaySprings : MonoBehaviour
    {
        const float StepLength = 1f / 60f;
        const int Settling = 20;             // steps on the first pose, for the jump to it

        [Tooltip("How much of the motion before the new place is gone through after a jump (s). 1 s comes within a centimetre of the hair as played, in some 40 ms. 0: none.")]
        [Range(0f, 4f)] public float runUp = 1f;

        MotionPlayer _player;
        readonly List<(VRM.VRMSpringBone bone, VRM.VRMSpringBone.SpringBoneUpdateType type)> _bones =
            new List<(VRM.VRMSpringBone, VRM.VRMSpringBone.SpringBoneUpdateType)>();
        VrmFile _file;                       // an avatar read from a .vrm has its springs there
        Animator _avatar;
        int _seeks = -1;
        double _time;
        float _length;                       // of the run-up to do before the next pose (s), 0: none
        float _jumpedAt = -1f, _fullAt = -1f;

        /// <summary>How long the last run-up took (ms).</summary>
        public float LastRunUp { get; private set; }

        void Awake() => _player = GetComponent<MotionPlayer>();

        void OnDisable() => Release();

        void Take()
        {
            _avatar = _player.avatar;
            foreach (var s in _avatar.GetComponentsInChildren<VRM.VRMSpringBone>(true))
            {
                _bones.Add((s, s.m_updateType));
                s.m_updateType = VRM.VRMSpringBone.SpringBoneUpdateType.Manual;
            }
            _file = _avatar.GetComponent<VrmFile>();
            if (_file != null) { _file.SteppedSprings = true; _joints.AddRange(_file.SpringJoints()); }
            var found = new HashSet<Transform>();
            foreach (var (s, _) in _bones)
                foreach (var root in s.RootBones)
                    if (root != null) found.UnionWith(root.GetComponentsInChildren<Transform>(true));
            _joints.AddRange(found);
            _from = new Quaternion[_joints.Count];
            _to = new Quaternion[_joints.Count];
            Remember();
            _length = runUp;
        }

        void Release()
        {
            foreach (var (s, type) in _bones) if (s != null) s.m_updateType = type;
            _bones.Clear();
            _joints.Clear();
            if (_file != null) _file.SteppedSprings = false;
            _file = null;
            _avatar = null;
        }

        /// <summary>Moves them on by dt, once the pose of this frame is set.</summary>
        public void Step(float dt)
        {
            if (dt <= 0f) return;
            if (_file != null) _file.StepSprings(dt);
            foreach (var (s, _) in _bones)
                if (s != null && s.isActiveAndEnabled) s.ManualUpdate(dt);
        }

        /// <summary>The next frame goes through this much of the motion before it first (s).</summary>
        public void RunUp(float seconds) => _length = seconds;

        // ---- between two pictures of a video (motion blur) ----
        // The springs only move well in steps of about 1/60 s, so they go to the picture's time first; the moments before it
        // get rotations in between.

        /// <summary>The bones of hair and skirt.</summary>
        public IReadOnlyList<Transform> Joints => _joints;
        readonly List<Transform> _joints = new List<Transform>();
        Quaternion[] _from, _to;
        double _aheadTo, _aheadBy;
        System.Action _whenAhead;

        /// <summary>The next frame first takes the avatar on to log time t, the end of this length (s), calls done, and only then
        /// sets its own pose.</summary>
        public void Ahead(double t, double length, System.Action done)
        {
            _aheadTo = t;
            _aheadBy = length;
            _whenAhead = done;
        }

        void GoAhead()
        {
            if (_whenAhead == null) return;
            for (int i = 0; i < _joints.Count; i++) _joints[i].localRotation = _to[i];
            System.Array.Copy(_to, _from, _to.Length);
            int n = Mathf.Max(1, Mathf.RoundToInt((float)_aheadBy / StepLength));
            for (int i = n - 1; i >= 0; i--)
                if (_player.PoseAt(_aheadTo - i * _aheadBy / n)) StepNow((float)(_aheadBy / n));
            Remember();
            var done = _whenAhead;
            _whenAhead = null;
            done();
        }

        void Remember()
        {
            for (int i = 0; i < _joints.Count; i++) _to[i] = _joints[i].localRotation;
        }

        /// <summary>Hair and skirt between the last two pictures: 0 the one before, 1 the one gone ahead to.</summary>
        public void Between(float u)
        {
            for (int i = 0; i < _joints.Count; i++) _joints[i].localRotation = Quaternion.Slerp(_from[i], _to[i], u);
        }

        void StepNow(float dt)
        {
            if (_file != null) _file.StepNow(dt);
            foreach (var (s, _) in _bones)
                if (s != null && s.isActiveAndEnabled) s.ManualUpdate(dt);
        }

        /// <summary>MotionPlayer, before it sets the pose of this frame.</summary>
        public void BeforePose()
        {
            if (_player.avatar != _avatar)
            {
                Release();
                if (_player.avatar != null) Take();
            }
            if (_avatar == null) return;
            if (_seeks != _player.Seeks)
            {
                _seeks = _player.Seeks;
                // one frame on (the . key) is just the next step
                double on = _player.CurrentTime - _time;
                if (on < 0 || on > 0.05)
                {
                    // the time slider being dragged jumps again and again: only a glimpse each time, all of it once it rests
                    bool dragged = Time.unscaledTime - _jumpedAt < 0.1f;
                    _jumpedAt = Time.unscaledTime;
                    _length = Mathf.Max(_length, dragged ? Mathf.Min(runUp, 0.1f) : runUp);
                    _fullAt = dragged ? Time.unscaledTime + 0.15f : -1f;
                }
                else if (!_player.Playing && !_player.Offline) _single = (float)on;
            }
            _time = _player.CurrentTime;
            if (_fullAt > 0f && Time.unscaledTime > _fullAt)
            {
                _fullAt = -1f;
                if (!_player.Playing) _length = runUp;
            }
            if (_length > 0f) DoRunUp();
            GoAhead();
        }

        void DoRunUp()
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            int n = Mathf.RoundToInt(_length / StepLength);
            for (int i = _length < runUp ? -5 : -Settling; i < n; i++)
            {
                // from before the start of the recording: stands in its first pose
                double t = System.Math.Max(0, _time - (n - Mathf.Max(i, 0)) * (double)StepLength);
                if (!_player.PoseAt(t)) { _length = 0f; return; }
                StepNow(StepLength);
            }
            _length = 0f;
            Remember();
            LastRunUp = (float)watch.Elapsed.TotalMilliseconds;
            _single = StepLength;
        }

        float _single;                       // a step to make although the replay is paused

        void LateUpdate()
        {
            if (!_player.HasRecording) { if (_avatar != null) Release(); return; }
            if (_player.Offline) { _single = 0f; return; }
            Step(_player.Playing ? Time.deltaTime * _player.speed : _single);
            _single = 0f;
        }
    }
}
