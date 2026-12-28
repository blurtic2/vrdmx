using System.Collections.Generic;
using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// Moves the cabinet up or down. In live play this is the player's Cabinet Height setting (0 = the real
    /// machine's height), for players much taller or shorter than usual. A replay sets ReplayHeight instead,
    /// which wins while it is set.
    ///
    /// What stays on the floor: the player's mat and foot rings, and the front step (see stayOnFloor). Everything
    /// else (body, panel, monitor, sensors, frames) moves. Raised, a base block fills the gap under the body so the
    /// cabinet looks as if it were built that tall rather than floating; lowered, the bottom of the body sinks
    /// below the stage floor. The sensor zones follow the sensors (SensorRig).
    /// </summary>
    [DefaultExecutionOrder(40)]      // before SensorRig (100) moves the zones to the sensors
    public class CabinetLift : MonoBehaviour
    {
        public const float MinHeight = -0.3f, MaxHeight = 0.3f;
        /// <summary>A replay adds its own lift (up to 0.3) to the height that was played at.</summary>
        public const float MaxReplayHeight = 0.6f;

        [Tooltip("Live play: how far the cabinet is moved up (+) or down (-) from the real machine's height, in meters.")]
        [Range(MinHeight, MaxHeight)] public float height = 0f;

        /// <summary>Set by a replay: this height is used instead of the live one until it is set back to null.</summary>
        public float? ReplayHeight { get; set; }

        [Tooltip("The cabinet model. Found by name (\"Cabinet\") when left empty.")]
        public Transform cabinet;
        [Tooltip("Parts that stay on the floor when the cabinet goes up: children whose name starts with one of these.")]
        public string[] stayOnFloor = { "FloorMat", "FootRing", "FrontStep" };
        [Tooltip("The part whose underside the base block fills. Found by name.")]
        public string bodyName = "Body";
        [Tooltip("Material of the base block. Empty: the body's first material (its front).")]
        public Material baseMaterial;

        /// <summary>The cabinet model, or null.</summary>
        public Transform Cabinet => Find() ? cabinet : null;

        /// <summary>The lift currently applied (m).</summary>
        public float Current { get; private set; }

        Vector3 _cabinetPos;                              // world position of the cabinet at lift 0
        readonly List<(Transform t, Vector3 pos)> _floorParts = new List<(Transform, Vector3)>();
        Bounds _bodyBounds;                               // world bounds of the body at lift 0
        bool _captured;
        Transform _base;

        void Update()
        {
            float want = ReplayHeight ?? height;
            if (!Mathf.Approximately(want, Current)) Apply(want);
        }

        /// <summary>Moves the cabinet by lift meters, up (+) or down (-); 0 puts everything back as it was.</summary>
        void Apply(float lift)
        {
            if (!Find()) return;
            lift = Mathf.Clamp(lift, MinHeight, ReplayHeight != null ? MaxReplayHeight : MaxHeight);
            if (!_captured)
            {
                if (Mathf.Approximately(lift, 0f)) return;     // nothing moved yet, nothing to do
                Capture();
            }

            cabinet.position = _cabinetPos + Vector3.up * lift;
            foreach (var (t, pos) in _floorParts) if (t != null) t.position = pos;
            UpdateBase(lift);
            Current = lift;

            if (Mathf.Approximately(lift, 0f)) Release();
        }

        bool Find()
        {
            if (cabinet == null)
            {
                var go = GameObject.Find("Cabinet");
                if (go != null) cabinet = go.transform;
            }
            return cabinet != null;
        }

        void Capture()
        {
            _cabinetPos = cabinet.position;
            _floorParts.Clear();
            foreach (var t in cabinet.GetComponentsInChildren<Transform>(true))
            {
                if (t == cabinet) continue;
                foreach (var prefix in stayOnFloor)
                    if (!string.IsNullOrEmpty(prefix) && t.name.StartsWith(prefix))
                    {
                        // only the topmost match: its children follow it
                        bool parentListed = false;
                        foreach (var (p, _) in _floorParts) if (t.IsChildOf(p)) { parentListed = true; break; }
                        if (!parentListed) _floorParts.Add((t, t.position));
                        break;
                    }
            }

            _bodyBounds = default;
            var body = FindChild(cabinet, bodyName);
            var r = body != null ? body.GetComponent<Renderer>() : null;
            if (r != null)
            {
                _bodyBounds = r.bounds;
                if (baseMaterial == null && r.sharedMaterials.Length > 0) baseMaterial = r.sharedMaterials[0];
            }
            _captured = true;
        }

        /// <summary>Back to lift 0: forget the captured positions, so a cabinet moved later is captured again.</summary>
        void Release()
        {
            _captured = false;
            _floorParts.Clear();
            if (_base != null) _base.gameObject.SetActive(false);
        }

        void UpdateBase(float lift)
        {
            if (_bodyBounds.size == Vector3.zero) return;
            if (lift <= 0.001f) { if (_base != null) _base.gameObject.SetActive(false); return; }
            if (_base == null)
            {
                var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.name = "Cabinet Lift Base";
                var col = go.GetComponent<Collider>();
                if (col != null) Destroy(col);
                _base = go.transform;
                _base.SetParent(cabinet.parent, false);
            }
            var rend = _base.GetComponent<Renderer>();
            if (baseMaterial != null && rend.sharedMaterial != baseMaterial) rend.sharedMaterial = baseMaterial;
            _base.gameObject.SetActive(true);
            // from the floor up to the body's (raised) underside, under its whole footprint
            float floor = _bodyBounds.min.y;
            _base.rotation = Quaternion.identity;
            _base.position = new Vector3(_bodyBounds.center.x, floor + lift * 0.5f, _bodyBounds.center.z);
            Vector3 world = new Vector3(_bodyBounds.size.x, lift, _bodyBounds.size.z);
            Vector3 parent = _base.parent != null ? _base.parent.lossyScale : Vector3.one;
            _base.localScale = new Vector3(world.x / parent.x, world.y / parent.y, world.z / parent.z);
        }

        static Transform FindChild(Transform root, string name)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true)) if (t.name == name) return t;
            return null;
        }

        void OnDisable() { Apply(0f); Current = 0f; }
    }
}
