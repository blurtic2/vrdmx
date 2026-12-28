using System.Collections.Generic;
using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// Marks a hand (VR controller) for the sensor zones. A zone counts as covered while the hand's shape
    /// overlaps it. Put this on a child of each controller and move it to where the hand blocks the beam.
    ///
    /// The shape is a round disc with a rounded rim, lying in the plane of the palm: as thick as twice Radius and
    /// Width across, centered on the hand rather than on the controller's handle (Back Offset). With Width no
    /// larger than the thickness it is a ball.
    ///
    /// With sweep on, copies of it also cover the path the hand moved since the last frame, so a fast swipe that
    /// crosses a column between two frames still blocks it.
    /// </summary>
    [DefaultExecutionOrder(-50)]     // after the controllers' tracked pose update, before SensorRig (100)
    [RequireComponent(typeof(SphereCollider))]
    public class HandProbe : SensorBlocker
    {
        [Tooltip("Half the thickness of the hand, from palm to back (m).")]
        [Range(0.01f, 0.2f)] public float radius = 0.03f;
        [Tooltip("How far the hand reaches across, in the plane of the palm (diameter, m). Up to the thickness it is a ball.")]
        [Range(0.02f, 0.4f)] public float width = 0.13f;
        [Tooltip("Moves the shape from the controller's handle toward the back of the hand (m). 0.028 is the middle of " +
                 "the drawn hand; a little less also covers the curled fingers.")]
        [Range(-0.05f, 0.1f)] public float backOffset = 0.018f;
        [Tooltip("Also block along the path the hand moved since the last frame (catches fast swipes).")]
        public bool sweep = true;
        [Tooltip("Moves longer than this in one frame are treated as a jump (e.g. standing in front of the " +
                 "cabinet with the B button) and not swept.")]
        [Range(0.1f, 2f)] public float maxSweepPerFrame = 0.5f;

        /// <summary>Turns the disc's axis (local Z) to the palm's direction, the controller's X.</summary>
        static readonly Quaternion PalmTurn = Quaternion.Euler(0f, 90f, 0f);
        const int MaxSweepCopies = 12;

        SphereCollider _sphere;             // the hand itself while it is a ball
        MeshCollider _disc;                 // the hand itself while it is wider than thick
        Mesh _mesh;                         // the shape, shared by the disc and the copies along the path
        readonly List<MeshCollider> _path = new List<MeshCollider>();
        float _builtRadius = -1f, _builtWidth = -1f, _builtOffset;
        Vector3 _prev;
        Quaternion _prevTurn;
        bool _hasPrev;

        /// <summary>The middle of the shape in local space; the back of a right hand is toward +X, of a left one toward -X.</summary>
        Vector3 Center => new Vector3(_isLeft ? -backOffset : backOffset, 0f, 0f);
        bool _isLeft;

        bool IsBall => width <= radius * 2f + 0.0005f;

        void Awake() => Apply();

        void OnValidate() => Apply();

        void Apply()
        {
            if (_sphere == null) _sphere = GetComponent<SphereCollider>();
            if (_sphere == null) return;
            _sphere.isTrigger = true;
            _sphere.radius = radius;
            _isLeft = transform.parent != null && transform.parent.name.Contains("Left");
            _sphere.center = Center;
            if (Application.isPlaying) _builtRadius = -1f;      // the mesh follows at the next Update
        }

        /// <summary>Makes the shape again after its size changed.</summary>
        void Rebuild()
        {
            if (radius == _builtRadius && width == _builtWidth && backOffset == _builtOffset) return;
            _builtRadius = radius;
            _builtWidth = width;
            _builtOffset = backOffset;
            // new colliders with a new mesh: ones that get another mesh while they are off can stay out of the
            // physics queries after they are turned on again
            Discard(_disc);
            foreach (var c in _path) Discard(c);
            _path.Clear();
            if (_mesh != null) Destroy(_mesh);
            _mesh = new Mesh { name = "Hand Judgment" };
            FillMesh(_mesh, radius, Mathf.Max(0f, width * 0.5f - radius));
            _disc = NewCollider("Disc");
            _sphere.enabled = IsBall;
            _disc.enabled = !IsBall;
            DrawJudgment();
        }

        static void Discard(MeshCollider c)
        {
            if (c == null) return;
            c.enabled = false;
            Destroy(c.gameObject);
        }

        MeshCollider NewCollider(string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = Center;
            go.transform.localRotation = PalmTurn;
            var c = go.AddComponent<MeshCollider>();
            c.convex = true;                                    // before isTrigger: only convex ones can be triggers
            c.isTrigger = true;
            c.enabled = false;
            c.sharedMesh = _mesh;
            return c;
        }

        /// <summary>A disc around local Z with a rounded rim: half thickness r, flat part of radius flat.
        /// Few enough faces for a convex collider (255).</summary>
        static void FillMesh(Mesh mesh, float r, float flat)
        {
            const int around = 20, rings = 5;
            var v = new Vector3[around * rings + 2];
            for (int i = 0; i < rings; i++)
            {
                float a = (-85f + 42.5f * i) * Mathf.Deg2Rad;
                float z = Mathf.Sin(a) * r, d = flat + Mathf.Cos(a) * r;
                for (int j = 0; j < around; j++)
                {
                    float t = j * Mathf.PI * 2f / around;
                    v[i * around + j] = new Vector3(Mathf.Cos(t) * d, Mathf.Sin(t) * d, z);
                }
            }
            int back = around * rings, front = back + 1;
            v[back] = new Vector3(0f, 0f, -r);
            v[front] = new Vector3(0f, 0f, r);
            var tris = new int[(rings - 1) * around * 6 + around * 6];
            int k = 0;
            for (int j = 0; j < around; j++)
            {
                int n = (j + 1) % around;
                for (int i = 0; i < rings - 1; i++)
                {
                    int p = i * around + j, q = i * around + n;
                    tris[k++] = p; tris[k++] = q; tris[k++] = p + around;
                    tris[k++] = q; tris[k++] = q + around; tris[k++] = p + around;
                }
                int last = (rings - 1) * around;
                tris[k++] = back; tris[k++] = n; tris[k++] = j;
                tris[k++] = front; tris[k++] = last + j; tris[k++] = last + n;
            }
            mesh.vertices = v;
            mesh.triangles = tris;
            mesh.RecalculateBounds();
        }

        void Update()
        {
            Rebuild();
            Vector3 cur = transform.TransformPoint(Center);
            Quaternion turn = transform.rotation;
            int copies = 0;
            if (sweep && _hasPrev)
            {
                float len = Vector3.Distance(cur, _prev);
                if (len <= maxSweepPerFrame)
                {
                    // how far any point of the shape moved; copies closer together than its thickness leave no gap
                    float move = len + Quaternion.Angle(turn, _prevTurn) * Mathf.Deg2Rad * Mathf.Max(width * 0.5f, radius);
                    copies = Mathf.Min(Mathf.CeilToInt(move / (radius * 2f)) - 1, MaxSweepCopies);
                }
            }
            for (int i = 0; i < copies; i++)
            {
                if (i == _path.Count) _path.Add(NewCollider("Path"));
                float t = (i + 1f) / (copies + 1f);
                _path[i].transform.SetPositionAndRotation(Vector3.Lerp(_prev, cur, t), Quaternion.Slerp(_prevTurn, turn, t) * PalmTurn);
                _path[i].enabled = true;
            }
            for (int i = Mathf.Max(copies, 0); i < _path.Count; i++) _path[i].enabled = false;
            _prev = cur;
            _prevTurn = turn;
            _hasPrev = true;
        }

        JudgmentShape _judgment;
        bool _judgmentShown;

        /// <summary>Draws the shape that covers the sensors (the settings menu's advanced tab).</summary>
        public void ShowJudgment(bool show, Material material)
        {
            if (show && _judgment == null) _judgment = new JudgmentShape(transform, material);
            _judgmentShown = show;
            DrawJudgment();
        }

        void DrawJudgment()
        {
            if (_judgment == null) return;
            _judgment.Place(Center, PalmTurn);
            _judgment.SetDisc(_judgmentShown, radius, Mathf.Max(width * 0.5f, radius));
        }

        void OnDisable() => _hasPrev = false;

        void OnDestroy()
        {
            if (_mesh != null) Destroy(_mesh);
        }
    }
}
