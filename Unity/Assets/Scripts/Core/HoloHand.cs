using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace VRDanceManiax
{
    /// <summary>
    /// Builds tapered capsule meshes along +Z (from z = 0 to z = length, with round ends) and holds the shared
    /// hologram material. Used for the hologram hands and the estimated arms.
    /// </summary>
    public static class HoloShapes
    {
        static Material _material;
        static readonly Dictionary<string, Mesh> Meshes = new Dictionary<string, Mesh>();

        /// <summary>The look of the hands and arms.</summary>
        public enum Look { Flat = 0, Glow = 1 }

        static Look _style = Look.Glow;

        /// <summary>The look of every hand and arm at once (a global shader value). Kept in the settings file.</summary>
        public static Look Style
        {
            get => _style;
            set { _style = value; Shader.SetGlobalFloat("_HoloStyle", (float)value); }
        }

        // the global value does not outlive a domain reload or a fresh start: put it back
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void ResetStyle() { Style = _style; OverMenu = false; }

        /// <summary>The shared hologram material (Resources/VRDanceManiax/Hologram.shader).</summary>
        public static Material Material
        {
            get
            {
                if (_material == null)
                {
                    var shader = Resources.Load<Shader>("VRDanceManiax/Hologram");
                    if (shader == null) { Debug.LogWarning("HoloShapes: Hologram shader not found"); return null; }
                    _material = new Material(shader) { name = "Hologram" };
                    if (_overMenu) _material.renderQueue = PlayMenu.OverQueue;
                }
                return _material;
            }
        }

        static bool _overMenu;

        /// <summary>While the settings menu is open the hands are drawn after it: the menu is drawn over whatever is in
        /// the way (PlayMenu), and would otherwise cover a hand in front of it.</summary>
        public static bool OverMenu
        {
            get => _overMenu;
            set
            {
                if (_overMenu == value) return;
                _overMenu = value;
                if (_material != null) _material.renderQueue = value ? PlayMenu.OverQueue : -1;
            }
        }

        static Material _fadeMaterial;

        /// <summary>The hologram material that fades by vertex alpha with real transparency (drawn in the
        /// transparent queue): for parts that fade out, like the arms toward the shoulder.</summary>
        public static Material FadeMaterial
        {
            get
            {
                if (_fadeMaterial == null && Material != null)
                {
                    _fadeMaterial = new Material(Material) { name = "Hologram Fade" };
                    _fadeMaterial.SetFloat("_SmoothFade", 1f);
                    _fadeMaterial.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                    _fadeMaterial.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                    _fadeMaterial.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
                }
                return _fadeMaterial;
            }
        }

        /// <summary>A capsule from radius r0 at z = 0 to radius r1 at z = length, with vertex color alpha going from
        /// alpha0 to alpha1 along it (the hologram shader fades by it). Cached by its parameters.</summary>
        public static Mesh Taper(float r0, float r1, float length, float alpha0 = 1f, float alpha1 = 1f, int sides = 14, int capRings = 4)
            => Limb(new Vector2(r0, r0), new Vector2(r1, r1), length, alpha0, alpha1, sides, capRings);

        /// <summary>Like Taper, but each end is an ellipse: radii x and y at z = 0 (r0) and at z = length (r1).
        /// The round end caps reach as far as the smaller radius.</summary>
        public static Mesh Limb(Vector2 r0, Vector2 r1, float length, float alpha0 = 1f, float alpha1 = 1f, int sides = 16, int capRings = 4)
        {
            string key = $"{r0.x:0.0000}|{r0.y:0.0000}|{r1.x:0.0000}|{r1.y:0.0000}|{length:0.0000}|{alpha0:0.00}|{alpha1:0.00}|{sides}|{capRings}";
            if (Meshes.TryGetValue(key, out var cached) && cached != null) return cached;

            // rings from the back pole over the back cap, along the side, over the front cap to the front pole
            float c0 = Mathf.Min(r0.x, r0.y), c1 = Mathf.Min(r1.x, r1.y);
            var rings = new List<(float z, Vector2 r)>();
            for (int k = 0; k <= capRings; k++)
            {
                float t = k / (float)capRings * Mathf.PI * 0.5f;
                rings.Add((-c0 * Mathf.Cos(t), r0 * Mathf.Sin(t)));
            }
            for (int k = 0; k <= capRings; k++)
            {
                float t = k / (float)capRings * Mathf.PI * 0.5f;
                rings.Add((length + c1 * Mathf.Sin(t), r1 * Mathf.Cos(t)));
            }

            var verts = new List<Vector3>();
            var colors = new List<Color>();
            float zMin = -c0, zMax = length + c1;
            foreach (var (z, r) in rings)
            {
                float a = Mathf.Lerp(alpha0, alpha1, Mathf.InverseLerp(zMin, zMax, z));
                for (int s = 0; s < sides; s++)
                {
                    float ang = s / (float)sides * Mathf.PI * 2f;
                    verts.Add(new Vector3(Mathf.Cos(ang) * r.x, Mathf.Sin(ang) * r.y, z));
                    colors.Add(new Color(1f, 1f, 1f, a));
                }
            }
            var tris = new List<int>();
            for (int i = 0; i < rings.Count - 1; i++)
                for (int s = 0; s < sides; s++)
                {
                    int a = i * sides + s, b = i * sides + (s + 1) % sides;
                    int c = a + sides, d = b + sides;
                    tris.Add(a); tris.Add(c); tris.Add(b);
                    tris.Add(b); tris.Add(c); tris.Add(d);
                }

            var mesh = new Mesh { name = "Limb " + key };
            mesh.SetVertices(verts);
            mesh.SetColors(colors);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            Meshes[key] = mesh;
            return mesh;
        }

        /// <summary>A child object showing the mesh with the hologram material.</summary>
        public static MeshRenderer Part(string name, Transform parent, Mesh mesh)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = Material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            return r;
        }
    }

    /// <summary>
    /// A blue hologram hand on a controller, in place of the old ball: a simple hand built from tapered capsules (no
    /// model file). In VR the player's arms (HoloArms) take its place; it stays as the hand when they cannot be
    /// shown. The fingers curl with the controller: middle, ring and little finger and the thumb with grip, the
    /// index finger with the trigger.
    ///
    /// The hand sits in the controller's grip pose (OpenXR): the controller handle runs through the fist along
    /// the pose's forward axis. If it sits wrong in the headset, adjust Position / Rotation Offset while playing.
    /// Added to every HandProbe automatically.
    /// </summary>
    public class HoloHand : MonoBehaviour
    {
        [Tooltip("Left hand: the model is mirrored. Taken from the controller's name when the hand is added.")]
        public bool isLeft;
        [Tooltip("Moves the hand in the controller's space (m, x to the right of a right hand's back).")]
        public Vector3 positionOffset = Vector3.zero;
        [Tooltip("Turns the hand in the controller's space (degrees).")]
        public Vector3 rotationOffset = Vector3.zero;
        [Range(0.6f, 1.4f)] public float size = 1f;

        [Header("Fingers")]
        [Tooltip("Curl the fingers with grip (middle, ring, little) and trigger (index).")]
        public bool curlWithController = true;
        [Tooltip("Finger bend at rest, degrees per joint (below 0 opens the hand).")]
        [Range(-30f, 60f)] public float restCurl = -6f;
        [Tooltip("Finger bend with grip or trigger fully pressed, degrees per joint.")]
        [Range(30f, 110f)] public float fullCurl = 85f;
        [Tooltip("How fast the fingers follow (higher = snappier).")]
        [Range(2f, 40f)] public float followSpeed = 18f;

        [Tooltip("Hide the old ball on the controller.")]
        public bool hideOldVisual = true;

        /// <summary>Where the forearm meets the hand (ArmEstimator ends the arm here).</summary>
        public Transform Wrist { get; private set; }


        InputAction _grip, _trigger;
        Transform _root;
        readonly List<(Transform joint, Quaternion rest, bool index)> _fingerJoints = new List<(Transform, Quaternion, bool)>();
        readonly List<(Transform joint, Quaternion rest)> _thumbJoints = new List<(Transform, Quaternion)>();
        float _gripCurl, _triggerCurl;
        bool _hidden;
        Vector3 _builtPos, _builtRot; float _builtSize; bool _builtLeft;

        // the hand is built as a right hand: wrist to fingertips along +Z, palm facing -X, thumb toward +Y. Turned so the
        // knuckle line runs along the grip pose's forward axis (little finger to thumb) and the fingers point away
        // from the forearm.
        static readonly Quaternion ModelToGrip = Quaternion.Euler(90f, 0f, 0f);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AttachToHands()
        {
            foreach (var p in FindObjectsByType<HandProbe>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (p.GetComponentInChildren<HoloHand>(true) != null) continue;
                var go = new GameObject("HoloHand");
                go.transform.SetParent(p.transform, false);
                var h = go.AddComponent<HoloHand>();
                string n = (p.transform.parent != null ? p.transform.parent.name : p.name).ToLowerInvariant();
                h.isLeft = n.Contains("left");
            }
        }

        // made in Start, not Awake: AttachToHands sets isLeft right after AddComponent, which already ran Awake
        void MakeActions()
        {
            string side = isLeft ? "LeftHand" : "RightHand";
            _grip = new InputAction(side + " Grip", InputActionType.Value);
            _grip.AddBinding($"<XRController>{{{side}}}/grip");
            _grip.AddBinding($"<XRController>{{{side}}}/{{Grip}}");
            _trigger = new InputAction(side + " Trigger", InputActionType.Value);
            _trigger.AddBinding($"<XRController>{{{side}}}/trigger");
            _trigger.AddBinding($"<XRController>{{{side}}}/{{Trigger}}");
            _grip.Enable();
            _trigger.Enable();
        }

        void OnEnable()
        {
            _grip?.Enable();
            _trigger?.Enable();
            if (hideOldVisual && transform.parent != null)
            {
                var old = transform.parent.Find("HandVisual");
                if (old != null) old.gameObject.SetActive(false);
            }
        }

        void OnDisable()
        {
            _grip?.Disable();
            _trigger?.Disable();
            if (transform.parent != null)
            {
                var old = transform.parent.Find("HandVisual");
                if (old != null) old.gameObject.SetActive(true);
            }
        }

        void OnDestroy()
        {
            _grip?.Dispose();
            _trigger?.Dispose();
        }

        void Start()
        {
            MakeActions();
            Build();
            Hide(!XRState.Running);
        }

        // without a headset the controllers are nowhere, and the hands would lie on the floor (forceRenderingOff:
        // a replay switches the renderers themselves on and off)
        void Hide(bool hide)
        {
            _hidden = hide;
            foreach (var r in _root.GetComponentsInChildren<Renderer>(true)) r.forceRenderingOff = hide;
        }

        void Build()
        {
            if (_root != null) Destroy(_root.gameObject);
            _fingerJoints.Clear();
            _thumbJoints.Clear();
            _root = new GameObject("Model").transform;
            _root.SetParent(transform, false);
            _builtPos = positionOffset; _builtRot = rotationOffset; _builtSize = size; _builtLeft = isLeft;
            ApplyRootPose();

            // palm: a flattened capsule from the wrist to the knuckles
            var palm = HoloShapes.Part("Palm", _root, HoloShapes.Taper(0.036f, 0.042f, 0.065f));
            palm.transform.localPosition = new Vector3(0.024f, 0f, -0.035f);
            palm.transform.localScale = new Vector3(0.5f, 1f, 1f);
            var wrist = new GameObject("Wrist").transform;
            wrist.SetParent(_root, false);
            wrist.localPosition = new Vector3(0.024f, 0f, -0.06f);
            Wrist = wrist;
            // a short wrist piece so the forearm joins smoothly
            var wristPart = HoloShapes.Part("WristPart", _root, HoloShapes.Taper(0.026f, 0.03f, 0.03f));
            wristPart.transform.localPosition = new Vector3(0.024f, 0f, -0.075f);
            wristPart.transform.localScale = new Vector3(0.75f, 1f, 1f);

            // fingers: base (x, y, z), spread (degrees), segment lengths, base radius, index finger?
            Finger("Index", new Vector3(0.024f, 0.026f, 0.03f), 5f, new[] { 0.042f, 0.025f, 0.021f }, 0.0085f, true);
            Finger("Middle", new Vector3(0.024f, 0.009f, 0.033f), 0f, new[] { 0.046f, 0.028f, 0.022f }, 0.0088f, false);
            Finger("Ring", new Vector3(0.024f, -0.009f, 0.03f), -4f, new[] { 0.043f, 0.026f, 0.021f }, 0.0083f, false);
            Finger("Little", new Vector3(0.022f, -0.026f, 0.024f), -9f, new[] { 0.034f, 0.02f, 0.018f }, 0.0072f, false);
            Thumb(new Vector3(0.012f, 0.028f, -0.03f), new Vector3(-0.35f, 0.55f, 0.75f), new[] { 0.036f, 0.03f, 0.026f });
        }

        void Finger(string name, Vector3 basePos, float spread, float[] lengths, float radius, bool index)
        {
            Transform parent = _root;
            Vector3 pos = basePos;
            Quaternion rot = Quaternion.Euler(-spread, 0f, 0f);       // spread toward the thumb (+Y) or away
            float r = radius;
            for (int i = 0; i < lengths.Length; i++)
            {
                var joint = new GameObject(name + (i + 1)).transform;
                joint.SetParent(parent, false);
                joint.localPosition = pos;
                joint.localRotation = rot;
                float r1 = r * 0.88f;
                HoloShapes.Part("Bone", joint, HoloShapes.Taper(r, r1, lengths[i]));
                _fingerJoints.Add((joint, rot, index));
                parent = joint;
                pos = new Vector3(0f, 0f, lengths[i]);
                rot = Quaternion.identity;
                r = r1;
            }
        }

        void Thumb(Vector3 basePos, Vector3 direction, float[] lengths)
        {
            Transform parent = _root;
            Vector3 pos = basePos;
            Quaternion rot = Quaternion.LookRotation(direction.normalized, Vector3.right);
            float r = 0.0115f;
            for (int i = 0; i < lengths.Length; i++)
            {
                var joint = new GameObject("Thumb" + (i + 1)).transform;
                joint.SetParent(parent, false);
                joint.localPosition = pos;
                joint.localRotation = rot;
                float r1 = r * 0.85f;
                HoloShapes.Part("Bone", joint, HoloShapes.Taper(r, r1, lengths[i]));
                _thumbJoints.Add((joint, rot));
                parent = joint;
                pos = new Vector3(0f, 0f, lengths[i]);
                rot = Quaternion.identity;
                r = r1;
            }
        }

        /// <summary>A forearm piece drawn with the hand: none with this hand (kept for the code that asks).</summary>
        public Renderer Forearm => null;

        void ApplyRootPose()
        {
            var mirror = isLeft ? new Vector3(-1f, 1f, 1f) : Vector3.one;
            _root.localPosition = Vector3.Scale(positionOffset, mirror);
            var euler = isLeft ? new Vector3(rotationOffset.x, -rotationOffset.y, -rotationOffset.z) : rotationOffset;
            // mirror the right-hand model across the grip pose's X axis for the left hand
            _root.localRotation = Quaternion.Euler(euler) * ModelToGrip;
            _root.localScale = (isLeft ? new Vector3(-1f, 1f, 1f) : Vector3.one) * size;
        }

        void Update()
        {
            if (_root == null) return;
            if (_hidden == XRState.Running) Hide(!_hidden);
            if (isLeft != _builtLeft)
            {
                _grip?.Dispose();
                _trigger?.Dispose();
                MakeActions();
                Build();
                Hide(_hidden);
            }
            else if (positionOffset != _builtPos || rotationOffset != _builtRot || !Mathf.Approximately(size, _builtSize))
            {
                _builtPos = positionOffset; _builtRot = rotationOffset; _builtSize = size;
                ApplyRootPose();
            }

            float grip = curlWithController && _grip != null ? Read(_grip) : 0f;
            float trig = curlWithController && _trigger != null ? Read(_trigger) : 0f;
            float k = 1f - Mathf.Exp(-followSpeed * Time.deltaTime);
            _gripCurl = Mathf.Lerp(_gripCurl, grip, k);
            _triggerCurl = Mathf.Lerp(_triggerCurl, trig, k);

            foreach (var (joint, rest, index) in _fingerJoints)
            {
                float t = index ? _triggerCurl : _gripCurl;
                float angle = Mathf.Lerp(restCurl, fullCurl, t);
                // bend toward the palm (-X): a turn around the joint's Y axis
                joint.localRotation = rest * Quaternion.Euler(0f, -angle, 0f);
            }
            float thumbAngle = Mathf.Lerp(restCurl * 0.5f, fullCurl * 0.35f, _gripCurl);
            // the thumb's frame is turned the other way round: a positive turn bends it in toward the palm
            foreach (var (joint, rest) in _thumbJoints)
                joint.localRotation = rest * Quaternion.Euler(0f, thumbAngle, 0f);
        }

        static float Read(InputAction a)
        {
            try { return Mathf.Clamp01(a.ReadValue<float>()); }
            catch { return a.IsPressed() ? 1f : 0f; }
        }
    }
}
