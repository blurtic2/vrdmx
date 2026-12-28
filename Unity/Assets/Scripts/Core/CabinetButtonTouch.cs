using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.UI;

namespace VRDanceManiax
{
    /// <summary>
    /// Press the cabinet's own buttons by hand, as on the real machine: bring the index finger to a button and pull the trigger
    /// to press it; it stays pressed while the trigger is held. The button a hand is on gets an outline (and glows a
    /// little), so it can be told apart even while the game lights it.
    ///
    /// Targets:
    ///  - both players' SELECT left / right and START buttons;
    ///  - between a player's SELECT left and right: both at once (some commands hold both while pressing START);
    ///  - a TEST button added on the coin door (MAME's service mode switch);
    ///  - the coin slot (Coin 1).
    /// TEST, the coin slot and the both-SELECT spot show a label while a hand is on them. Cabinet inputs go to MAME
    /// through the vrdmx plugin. Keyboard for testing: testKey holds TEST, coinKey inserts a coin.
    ///
    /// Added to the PlayerButtons object automatically.
    /// </summary>
    [DefaultExecutionOrder(150)]     // after the hands have moved, before PlayerButtons sends (it reads the presses next frame)
    public class CabinetButtonTouch : MonoBehaviour
    {
        public MameLink link;
        [Tooltip("The cabinet model. Found by name (\"Cabinet\") when left empty.")]
        public Transform cabinet;
        [Tooltip("The hand points (HandProbe under each controller). Found in the scene when left empty.")]
        public Transform leftHand, rightHand;

        [Header("Reach")]
        [Tooltip("How close the tip of the index finger must be to a button's surface to reach it (m).")]
        [Range(0.01f, 0.3f)] public float fingerReach = 0.05f;
        [Tooltip("The same from the middle of the hand, used when the arms (HoloArms) are not shown (m).")]
        [Range(0.01f, 0.3f)] public float reach = 0.08f;
        [Tooltip("Aim between a player's SELECT left and right buttons to press both at once. The middle band, as a " +
                 "share of the distance between the two buttons' centers (0 = off).")]
        [Range(0f, 0.8f)] public float bothBand = 0.4f;

        [Header("Input")]
        public InputActionProperty leftTrigger = new InputActionProperty(MakeAction("Left Trigger",
            "<XRController>{LeftHand}/triggerPressed", "<XRController>{LeftHand}/{TriggerButton}", "<XRController>{LeftHand}/trigger"));
        public InputActionProperty rightTrigger = new InputActionProperty(MakeAction("Right Trigger",
            "<XRController>{RightHand}/triggerPressed", "<XRController>{RightHand}/{TriggerButton}", "<XRController>{RightHand}/trigger"));
        [Tooltip("Keyboard key that holds TEST (for testing without the headset).")]
        public Key testKey = Key.Digit4;
        [Tooltip("Keyboard key that inserts a coin (Coin 1).")]
        public Key coinKey = Key.Digit3;

        [Header("Test button (on the coin door)")]
        public bool addTestButton = true;
        [Tooltip("Where the TEST button sits, from the coin door's reject button, in world " +
                 "meters (y up). Default: just above the coin mechanism plate.")]
        public Vector3 testButtonOffset = new Vector3(0f, 0.13f, 0f);
        [Range(0.5f, 3f)] public float testButtonScale = 1.4f;
        public Color testButtonColor = new Color(0.15f, 0.55f, 1f);
        [Range(0f, 10f)] public float testOnIntensity = 4f;

        [Header("Coin slot")]
        [Tooltip("Insert a coin (Coin 1) at the coin door: hand on the slot or its reject button, trigger.")]
        public bool coinSlots = true;
        [Tooltip("The coin slot's hit area: width, and how far it reaches above the slot and below the reject button (m).")]
        public float coinAreaWidth = 0.064f;
        public float coinAreaMargin = 0.01f;

        [Header("Aim marker")]
        [Tooltip("Outline around the button a hand is on.")]
        public Color outlineColor = new Color(0.35f, 1f, 1f);
        [Range(0.001f, 0.01f)] public float outlineWidth = 0.003f;
        [Tooltip("How far the outline sits outside the button's edge (m).")]
        [Range(0f, 0.03f)] public float outlineMargin = 0.006f;
        [Tooltip("Labels for TEST, the coin slot and the both-SELECT spot.")]
        public bool showLabels = true;

        /// <summary>True while the left hand is near a cabinet button (StandInFront checks this).</summary>
        public static bool LeftHandOnButton { get; private set; }

        public bool TestPressed => _bitOn[MameLink.TestBit - FirstCabinetBit];

        class Target
        {
            public Renderer[] renderers;
            public PlayerButtons buttons;                // the SELECT / START buttons it presses, or null
            public PlayerButtons.Which[] which = Array.Empty<PlayerButtons.Which>();
            public int bit = -1;                         // or a cabinet input (MameLink bit)
            public Func<string> label;                   // shown while a hand is on it, or null
            public Func<Bounds> area;                    // hit area instead of the renderers' bounds (outlined as a box)
            public bool middleOnly;                      // reached only through the middle band (both SELECTs)
            public Outline[] outlines;                   // made the first time a hand is on it

            public bool Presses(PlayerButtons b, PlayerButtons.Which w) => buttons == b && Array.IndexOf(which, w) >= 0;

            public Bounds Bounds
            {
                get
                {
                    if (area != null) return area();
                    var b = renderers[0].bounds;
                    for (int i = 1; i < renderers.Length; i++) b.Encapsulate(renderers[i].bounds);
                    return b;
                }
            }
        }

        // an outline loop, in the renderer's local space (follows the cabinet when it is raised)
        class Outline
        {
            public Transform owner;
            public Vector3[] local;
            public Vector3[] world;
            public LineRenderer line;
        }

        // a player's SELECT left and right, and the target that presses both
        struct Pair { public Target left, right, both; }

        class Hand
        {
            public Transform point;
            public InputActionProperty press;
            public Vector3 tip;                          // of the index finger, when the arms are shown
            public Target hover, held;
            public Label label;
        }

        class Label
        {
            public GameObject root;
            public Text text;
        }

        const int FirstCabinetBit = MameLink.TestBit, CabinetBits = 4;     // TEST, service, coin 1, coin 2
        readonly bool[] _bitOn = new bool[CabinetBits];

        readonly List<Target> _targets = new List<Target>();
        readonly List<Pair> _pairs = new List<Pair>();
        readonly HashSet<Target> _marked = new HashSet<Target>(), _wasMarked = new HashSet<Target>();
        readonly List<PlayerButtons> _players = new List<PlayerButtons>();
        Hand _left, _right;
        HoloArms _arms;
        Renderer _testRenderer;
        Material _testMat, _lineMat;
        Font _font;
        bool _built;
        static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly PlayerButtons.Which[] AllWhich =
            { PlayerButtons.Which.SelectLeft, PlayerButtons.Which.SelectRight, PlayerButtons.Which.Start };

        void OnEnable()
        {
            foreach (var a in new[] { leftTrigger, rightTrigger })
                if (a.reference == null) a.action?.Enable();
        }

        void OnDisable()
        {
            foreach (var a in new[] { leftTrigger, rightTrigger })
                if (a.reference == null) a.action?.Disable();
            foreach (var h in new[] { _left, _right }) if (h != null) { h.hover = h.held = null; }
            if (_built) Apply(false);
            LeftHandOnButton = false;
        }

        void OnDestroy()
        {
            if (_lineMat != null) Destroy(_lineMat);
        }

        void Build()
        {
            _built = true;
            if (link == null) link = GetComponent<MameLink>();
            if (cabinet == null)
            {
                var go = GameObject.Find("Cabinet");
                if (go != null) cabinet = go.transform;
            }
            FindHands();
            _left = new Hand { point = leftHand, press = leftTrigger };
            _right = new Hand { point = rightHand, press = rightTrigger };

            _targets.Clear();
            _pairs.Clear();
            _players.Clear();
            foreach (var pb in FindObjectsByType<PlayerButtons>(FindObjectsSortMode.None))
            {
                _players.Add(pb);
                Target left = null, right = null;
                foreach (var w in AllWhich)
                {
                    var t = pb.ButtonTransform(w);
                    var r = t != null ? t.GetComponent<Renderer>() : null;
                    if (r == null) continue;
                    var target = new Target { renderers = new[] { r }, buttons = pb, which = new[] { w } };
                    _targets.Add(target);
                    if (w == PlayerButtons.Which.SelectLeft) left = target;
                    if (w == PlayerButtons.Which.SelectRight) right = target;
                }
                if (left != null && right != null)
                {
                    var both = new Target
                    {
                        renderers = new[] { left.renderers[0], right.renderers[0] }, buttons = pb,
                        which = new[] { PlayerButtons.Which.SelectLeft, PlayerButtons.Which.SelectRight },
                        middleOnly = true,
                        label = () => Loc.T("Left + Right", "왼쪽 + 오른쪽", "左 + 右"),
                    };
                    _targets.Add(both);
                    _pairs.Add(new Pair { left = left, right = right, both = both });
                }
            }
            if (addTestButton) MakeTestButton();
            if (_testRenderer != null)
                _targets.Add(new Target
                {
                    renderers = new[] { _testRenderer }, bit = MameLink.TestBit,
                    label = () => Loc.T("TEST button", "TEST 버튼", "TESTボタン"),
                });
            int coins = coinSlots ? AddCoinSlot() : 0;
            Debug.Log($"BUTTONS {_targets.Count} cabinet targets to press by hand" +
                      (_testRenderer != null ? " (with TEST)" : "") + $", {coins} coin slots" +
                      (leftHand == null || rightHand == null ? ", hands missing" : ""));
        }

        void FindHands()
        {
            if (leftHand != null && rightHand != null) return;
            foreach (var p in FindObjectsByType<HandProbe>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                string path = p.transform.parent != null ? p.transform.parent.name : p.name;
                if (leftHand == null && path.Contains("Left")) leftHand = p.transform;
                else if (rightHand == null && path.Contains("Right")) rightHand = p.transform;
            }
        }

        /// <summary>A round TEST button above the coin mechanism, made from the coin door's reject button (same
        /// shape and facing). An existing "Button_Test" on the cabinet is used instead, if the model has one.</summary>
        void MakeTestButton()
        {
            if (cabinet == null) return;
            var rejects = new List<Renderer>();
            foreach (var r in cabinet.GetComponentsInChildren<Renderer>(true))
            {
                if (r.name == "Button_Test") { _testRenderer = r; break; }
                if (r.name.StartsWith("CoinReject")) rejects.Add(r);
            }
            if (_testRenderer == null)
            {
                if (rejects.Count == 0) { Debug.LogWarning("BUTTONS no coin door on the cabinet: no TEST button"); return; }
                Vector3 mid = Vector3.zero;
                foreach (var r in rejects) mid += r.transform.position;
                mid /= rejects.Count;
                var src = rejects[0];
                var go = Instantiate(src.gameObject, src.transform.parent);
                go.name = "Button_Test";
                go.transform.position = mid + testButtonOffset;
                go.transform.localScale = src.transform.localScale * testButtonScale;
                foreach (var c in go.GetComponents<Collider>()) Destroy(c);
                _testRenderer = go.GetComponent<Renderer>();
            }
            _testMat = _testRenderer.material;            // own instance
            _testMat.EnableKeyword("_EMISSION");
            _testMat.SetColor(BaseColorId, Color.Lerp(Color.white, testButtonColor, 0.6f));
            SetTestGlow(0f);
        }

        /// <summary>The coin door's slot (Coin 1). Its hit area is a box around the slot and the reject button below
        /// it. Returns the number of slots found (0 or 1).</summary>
        int AddCoinSlot()
        {
            if (cabinet == null) return 0;
            Renderer slot = null, reject = null;
            foreach (var r in cabinet.GetComponentsInChildren<Renderer>(true))
            {
                if (r.name == "CoinSlot") slot = r;
                else if (r.name == "CoinReject") reject = r;
            }
            if (slot == null) { Debug.LogWarning("BUTTONS no coin slot on the cabinet"); return 0; }

            _targets.Add(new Target
            {
                renderers = reject != null ? new[] { slot, reject } : new[] { slot },
                bit = MameLink.Coin1Bit,
                label = () => "Coin 1",
                area = () =>
                {
                    var b = slot.bounds;
                    if (reject != null) b.Encapsulate(reject.bounds);
                    var size = b.size;
                    size.x = Mathf.Max(size.x, coinAreaWidth);
                    size.y += 2f * coinAreaMargin;
                    size.z = Mathf.Max(size.z, 0.01f);
                    return new Bounds(b.center, size);
                },
            });
            return 1;
        }

        void Update()
        {
            if (!_built) Build();
            bool live = link == null || !link.Replaying;       // a replay drives the buttons itself
            foreach (var h in new[] { _left, _right })
            {
                if (live) UpdateHand(h);
                else if (h != null) h.hover = h.held = null;
            }
            LeftHandOnButton = live && _left != null && _left.hover != null;
            Apply(live);
        }

        void UpdateHand(Hand h)
        {
            if (h == null || h.point == null) return;
            if (_arms == null) _arms = FindAnyObjectByType<HoloArms>();
            bool finger = _arms != null && _arms.TryGetIndexTip(h == _left, out h.tip);
            Target near = finger ? Nearest(h.tip, fingerReach) : Nearest(h.point.position, reach);
            if (h.held == null) h.hover = near;

            bool press = IsPressed(h.press);
            if (h.held != null && !press) h.held = null;
            else if (h.held == null && press && WasPressed(h.press) && near != null)
            {
                h.held = near;
                Haptic(h.press, 0.5f, 0.05f);
            }
        }

        /// <summary>The target a point reaches: the nearest one, or both SELECTs when it is in the middle band
        /// between a player's SELECT left and right.</summary>
        Target Nearest(Vector3 p, float reach)
        {
            Target best = null;
            float bestD = reach;
            foreach (var t in _targets)
            {
                if (t.middleOnly || t.renderers[0] == null) continue;
                float d = Distance(t, p);
                if (d <= bestD) { bestD = d; best = t; }
            }
            if (best == null || bothBand <= 0f) return best;
            foreach (var pair in _pairs)
            {
                if (best != pair.left && best != pair.right) continue;
                Vector3 a = pair.left.Bounds.center, b = pair.right.Bounds.center, ab = b - a;
                if (ab.sqrMagnitude < 1e-6f) break;
                float s = Vector3.Dot(p - a, ab) / ab.sqrMagnitude;       // 0 at the left button, 1 at the right
                if (Mathf.Abs(s - 0.5f) <= bothBand * 0.5f && Distance(pair.left, p) <= reach && Distance(pair.right, p) <= reach)
                    return pair.both;
                break;
            }
            return best;
        }

        static float Distance(Target t, Vector3 p) => Vector3.Distance(p, t.Bounds.ClosestPoint(p));

        /// <summary>Sends what the hands press, lights what they are on, and moves the outlines and labels.</summary>
        void Apply(bool live)
        {
            // SELECT / START: pressed while a hand holds a target that presses it
            foreach (var pb in _players)
            {
                if (pb == null) continue;
                foreach (var w in AllWhich)
                {
                    pb.SetTouched(w, Holds(_left, pb, w) || Holds(_right, pb, w));
                    pb.SetHovered(w, On(_left, pb, w) || On(_right, pb, w));
                }
            }

            // TEST and the coins
            for (int i = 0; i < CabinetBits; i++)
            {
                int bit = FirstCabinetBit + i;
                bool on = live && (HoldsBit(_left, bit) || HoldsBit(_right, bit));
                if (bit == MameLink.TestBit) on |= live && KeyDown(testKey);
                if (bit == MameLink.Coin1Bit) on |= live && KeyDown(coinKey);
                if (on == _bitOn[i]) continue;
                _bitOn[i] = on;
                if (link != null) link.SetBit(bit, on);
            }
            bool testHovered = OnBit(_left, MameLink.TestBit) || OnBit(_right, MameLink.TestBit);
            SetTestGlow(TestPressed ? testOnIntensity : testHovered ? 1.2f : 0f);

            // outlines on what a hand is on
            _marked.Clear();
            foreach (var h in new[] { _left, _right })
            {
                var t = h?.held ?? h?.hover;
                if (t != null) _marked.Add(t);
            }
            foreach (var t in _wasMarked)
                if (!_marked.Contains(t)) ShowOutline(t, false);
            foreach (var t in _marked) ShowOutline(t, true);
            _wasMarked.Clear();
            _wasMarked.UnionWith(_marked);

            UpdateLabel(_left);
            UpdateLabel(_right);
        }

        static bool KeyDown(Key key) => key != Key.None && Typing.Shortcuts != null && Typing.Shortcuts[key].isPressed;

        static Target Current(Hand h) => h?.held ?? h?.hover;
        static bool Holds(Hand h, PlayerButtons b, PlayerButtons.Which w) => h?.held != null && h.held.Presses(b, w);
        static bool On(Hand h, PlayerButtons b, PlayerButtons.Which w) => Current(h) != null && Current(h).Presses(b, w);
        static bool HoldsBit(Hand h, int bit) => h?.held != null && h.held.bit == bit;
        static bool OnBit(Hand h, int bit) => Current(h) != null && Current(h).bit == bit;

        float _testGlow = -1f;
        void SetTestGlow(float k)
        {
            if (_testMat == null || Mathf.Approximately(k, _testGlow)) return;
            _testGlow = k;
            _testMat.SetColor(EmissionColorId, testButtonColor * k);
        }

        // ---- outline ----

        void ShowOutline(Target t, bool show)
        {
            if (show && t.outlines == null) t.outlines = t.area != null ? new[] { MakeBoxOutline(t) } : MakeOutlines(t);
            if (t.outlines == null) return;
            foreach (var o in t.outlines)
            {
                if (o.line == null || o.owner == null) continue;
                if (show)
                {
                    for (int i = 0; i < o.local.Length; i++) o.world[i] = o.owner.TransformPoint(o.local[i]);
                    o.line.SetPositions(o.world);
                    o.line.startColor = o.line.endColor = outlineColor;
                    o.line.widthMultiplier = outlineWidth;
                }
                if (o.line.enabled != show) o.line.enabled = show;
            }
        }

        /// <summary>A rectangle around a target's hit area, on the side of the box that faces the player.</summary>
        Outline MakeBoxOutline(Target t)
        {
            var b = t.area();
            var owner = t.renderers[0].transform;
            var cam = Camera.main;
            Vector3 viewer = cam != null ? cam.transform.position : b.center - Vector3.forward;
            float z = viewer.z < b.center.z ? b.min.z - 0.002f : b.max.z + 0.002f;
            var world = new[]
            {
                new Vector3(b.min.x, b.min.y, z), new Vector3(b.max.x, b.min.y, z),
                new Vector3(b.max.x, b.max.y, z), new Vector3(b.min.x, b.max.y, z),
            };
            var local = new Vector3[world.Length];
            for (int i = 0; i < world.Length; i++) local[i] = owner.InverseTransformPoint(world[i]);
            var line = MakeLine();
            line.positionCount = local.Length;
            return new Outline { owner = owner, local = local, world = new Vector3[local.Length], line = line };
        }

        LineRenderer MakeLine()
        {
            var go = new GameObject("AimOutline");
            go.transform.SetParent(transform, false);
            var line = go.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.loop = true;
            line.numCornerVertices = 2;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            if (_lineMat == null) _lineMat = new Material(Shader.Find("Sprites/Default"));
            line.sharedMaterial = _lineMat;
            line.enabled = false;
            return line;
        }

        Outline[] MakeOutlines(Target t)
        {
            var list = new List<Outline>();
            foreach (var r in t.renderers)
            {
                var o = MakeOutline(r);
                if (o != null) list.Add(o);
            }
            return list.ToArray();
        }

        /// <summary>A loop around the renderer's shape as seen from the front, just above its face: the mesh is
        /// flattened along its thinnest axis, and the outline is the convex hull of its points, pushed out a little.
        /// Drawn above the face so the rim around a button does not hide it.</summary>
        Outline MakeOutline(Renderer r)
        {
            var mf = r.GetComponent<MeshFilter>();
            var mesh = mf != null ? mf.sharedMesh : null;
            if (mesh == null) return null;
            var tr = r.transform;
            var lb = mesh.bounds;

            Vector3 c = r.bounds.center;
            var cam = Camera.main;
            Vector3 viewer = cam != null ? cam.transform.position : c + Vector3.up - (cabinet != null ? cabinet.forward : Vector3.forward);

            // points: the mesh's vertices (the cabinet model is imported with Read/Write on), or its bounds' corners
            var pts = new List<Vector3>();
            Vector3 n = Vector3.zero;
            if (mesh.isReadable)
            {
                var verts = mesh.vertices;
                foreach (var v in verts) pts.Add(tr.TransformPoint(v));
                // the face: the largest triangle facing the player (a button's top, a slot's front)
                var tris = mesh.triangles;
                float bestArea = 0f;
                for (int i = 0; i + 2 < tris.Length; i += 3)
                {
                    Vector3 a = pts[tris[i]], b = pts[tris[i + 1]], d = pts[tris[i + 2]];
                    Vector3 cr = Vector3.Cross(b - a, d - a);
                    float area = cr.magnitude;
                    if (area <= bestArea) continue;
                    Vector3 fn = cr / area;
                    if (Vector3.Dot(fn, viewer - c) < 0f) fn = -fn;
                    bestArea = area;
                    n = fn;
                }
            }
            else
                for (int i = 0; i < 8; i++)
                    pts.Add(tr.TransformPoint(lb.center + Vector3.Scale(lb.extents,
                        new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1))));
            if (n == Vector3.zero)
            {
                // no mesh data: the thinnest axis, turned toward the player
                Vector3 size = Vector3.Scale(lb.size, tr.lossyScale);
                int axis = Mathf.Abs(size.x) <= Mathf.Abs(size.y) && Mathf.Abs(size.x) <= Mathf.Abs(size.z) ? 0
                         : Mathf.Abs(size.y) <= Mathf.Abs(size.z) ? 1 : 2;
                n = tr.TransformDirection(axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward).normalized;
                if (Vector3.Dot(n, viewer - c) < 0f) n = -n;
            }
            Vector3 u = Vector3.Cross(n, Mathf.Abs(Vector3.Dot(n, Vector3.up)) < 0.9f ? Vector3.up : Vector3.forward).normalized;
            Vector3 v2 = Vector3.Cross(n, u);

            float top = float.MinValue;
            var flat = new List<Vector2>(pts.Count);
            foreach (var p in pts)
            {
                Vector3 d = p - c;
                top = Mathf.Max(top, Vector3.Dot(d, n));
                flat.Add(new Vector2(Vector3.Dot(d, u), Vector3.Dot(d, v2)));
            }
            var hull = ConvexHull(flat);
            if (hull.Count < 3) return null;

            Vector2 mid = Vector2.zero;
            foreach (var h in hull) mid += h;
            mid /= hull.Count;
            float lift = top + 0.002f;
            var local = new Vector3[hull.Count];
            for (int i = 0; i < hull.Count; i++)
            {
                Vector2 h = hull[i];
                Vector2 out2 = (h - mid).sqrMagnitude > 1e-10f ? (h - mid).normalized * outlineMargin : Vector2.zero;
                h += out2;
                local[i] = tr.InverseTransformPoint(c + u * h.x + v2 * h.y + n * lift);
            }

            var go = new GameObject("AimOutline");
            go.transform.SetParent(transform, false);
            var line = go.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.loop = true;
            line.positionCount = local.Length;
            line.numCornerVertices = 2;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            if (_lineMat == null) _lineMat = new Material(Shader.Find("Sprites/Default"));
            line.sharedMaterial = _lineMat;
            line.enabled = false;
            return new Outline { owner = tr, local = local, world = new Vector3[local.Length], line = line };
        }

        /// <summary>Convex hull of 2D points (monotone chain), counterclockwise.</summary>
        static List<Vector2> ConvexHull(List<Vector2> points)
        {
            var p = new List<Vector2>(points);
            p.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
            var hull = new List<Vector2>();
            if (p.Count < 3) return hull;
            for (int pass = 0; pass < 2; pass++)
            {
                int start = hull.Count;
                for (int i = 0; i < p.Count; i++)
                {
                    var q = pass == 0 ? p[i] : p[p.Count - 1 - i];
                    while (hull.Count >= start + 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], q) <= 1e-9f)
                        hull.RemoveAt(hull.Count - 1);
                    hull.Add(q);
                }
                hull.RemoveAt(hull.Count - 1);
            }
            return hull;
        }

        static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);

        // ---- labels ----

        void UpdateLabel(Hand h)
        {
            if (h == null) return;
            var t = Current(h);
            bool show = showLabels && t != null && t.label != null;
            if (!show)
            {
                if (h.label != null && h.label.root.activeSelf) h.label.root.SetActive(false);
                return;
            }
            if (h.label == null) h.label = MakeLabel();
            h.label.text.text = t.label();

            // just above the target, turned to face the player
            var b = t.Bounds;
            var cam = Camera.main;
            Vector3 eye = cam != null ? cam.transform.position : b.center + new Vector3(0f, 0.5f, -1f);
            Vector3 toEye = eye - b.center;
            Vector3 pos = b.center + Vector3.up * (b.extents.y + 0.035f) + toEye.normalized * 0.03f;
            var root = h.label.root.transform;
            root.position = pos;
            root.rotation = Quaternion.LookRotation(pos - eye, Vector3.up);
            if (!h.label.root.activeSelf) h.label.root.SetActive(true);
        }

        Label MakeLabel()
        {
            if (_font == null)
                _font = Font.CreateDynamicFontFromOSFont(new[] { "Malgun Gothic", "Yu Gothic UI", "Meiryo", "Segoe UI", "Arial" }, 40);
            var root = new GameObject("ButtonLabel", typeof(RectTransform));
            root.transform.SetParent(transform, false);
            var canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            var rt = (RectTransform)root.transform;
            rt.sizeDelta = new Vector2(360f, 72f);
            rt.localScale = Vector3.one * 0.0004f;          // 14 cm wide

            var bg = new GameObject("Background", typeof(RectTransform), typeof(Image));
            bg.transform.SetParent(root.transform, false);
            Stretch((RectTransform)bg.transform);
            bg.GetComponent<Image>().color = new Color(0.04f, 0.06f, 0.09f, 0.85f);

            var go = new GameObject("Text", typeof(RectTransform), typeof(Text));
            go.transform.SetParent(root.transform, false);
            Stretch((RectTransform)go.transform);
            var text = go.GetComponent<Text>();
            text.font = _font;
            text.fontSize = 40;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = outlineColor;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            root.SetActive(false);
            return new Label { root = root, text = text };
        }

        static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
        }

        // several bindings: under SteamVR the Quest controllers come in as a generic layout where some usages
        // ({TriggerButton}) may not resolve, so the control names are listed too
        static InputAction MakeAction(string name, params string[] bindings)
        {
            var a = new InputAction(name, InputActionType.Button);
            foreach (var b in bindings) a.AddBinding(b);
            return a;
        }

        static bool IsPressed(InputActionProperty p) => p.action != null && p.action.IsPressed();
        static bool WasPressed(InputActionProperty p) => p.action != null && p.action.WasPressedThisFrame();

        static void Haptic(InputActionProperty p, float amplitude, float seconds)
        {
            if (p.action?.activeControl?.device is XRControllerWithRumble pad) pad.SendImpulse(amplitude, seconds);
        }
    }
}
