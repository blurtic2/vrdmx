using UnityEngine;
using UnityEngine.InputSystem;

namespace VRDanceManiax
{
    /// <summary>
    /// A player's SELECT left / SELECT right / START buttons, sent to MAME through MameLink.
    /// In VR they are pressed on the cabinet itself: bring a hand to the button and pull the trigger
    /// (CabinetButtonTouch). Keyboard for testing (default Z, X, C). The old controller shortcuts (triggers and
    /// A as the buttons) are off by default (Controller Shortcuts).
    /// </summary>
    public class PlayerButtons : MonoBehaviour
    {
        public MameLink link;
        [Range(1, 2)] public int player = 1;

        public enum Which { SelectLeft, SelectRight, Start }

        [Header("Keyboard (testing)")]
        public Key selectLeftKey = Key.Z;
        public Key selectRightKey = Key.X;
        public Key startKey = Key.Digit1;

        [Header("VR controllers")]
        [Tooltip("Old shortcuts: the controller bindings below press the buttons from anywhere. Off: press them on " +
                 "the cabinet by hand (hand near the button + trigger).")]
        public bool controllerShortcuts = false;
        public InputActionProperty selectLeftAction =
            new InputActionProperty(new InputAction("Select Left", InputActionType.Button, "<XRController>{LeftHand}/triggerPressed"));
        public InputActionProperty selectRightAction =
            new InputActionProperty(new InputAction("Select Right", InputActionType.Button, "<XRController>{RightHand}/triggerPressed"));
        public InputActionProperty startAction =
            new InputActionProperty(new InputAction("Start", InputActionType.Button, "<XRController>{RightHand}/primaryButton"));

        [Header("Button lights on the cabinet")]
        [Tooltip("The cabinet model; its buttons are named Button_P1_SelectLeft, Button_P1_SelectRight, Button_P1_Start. " +
                 "Found by name (\"Cabinet\") when left empty.")]
        public Transform cabinet;
        public Color selectLight = new Color(1f, 0.82f, 0.15f);
        public Color startLight = new Color(1f, 0.12f, 0.08f);
        [Range(0f, 10f)] public float onIntensity = 4f;
        [Range(0f, 1f)] public float offIntensity = 0f;
        [Tooltip("Glow of a button a hand is near, so you can see which one the trigger will press.")]
        [Range(0f, 4f)] public float hoverIntensity = 1.2f;

        public bool SelectLeft { get; private set; }
        public bool SelectRight { get; private set; }
        public bool StartPressed { get; private set; }

        // pressed / hovered by hand on the cabinet (CabinetButtonTouch)
        readonly bool[] _touched = new bool[3], _hovered = new bool[3];

        /// <summary>Pressed by a hand on the cabinet (true until released).</summary>
        public void SetTouched(Which w, bool pressed) => _touched[(int)w] = pressed;

        /// <summary>A hand is on this button (grip held): it glows a little.</summary>
        public void SetHovered(Which w, bool on) => _hovered[(int)w] = on;

        /// <summary>The button's object on the cabinet model, or null.</summary>
        public Transform ButtonTransform(Which w)
        {
            if (cabinet == null) return null;
            string name = $"Button_P{player}_{w}";
            foreach (var r in cabinet.GetComponentsInChildren<Renderer>(true))
                if (r.name == name) return r.transform;
            return null;
        }

        // bit numbers in MameLink / the vrdmx plugin
        const int SelectLeftBit = 6, SelectRightBit = 7, StartBit = 8;

        static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        Material[] _leftMats, _rightMats, _startMats;
        Material[] _leftShared, _rightShared, _startShared;     // the materials the instances were made from
        bool _lastLeft, _lastRight, _lastStart, _lightsInit;

        void Awake()
        {
            // pressing the buttons by hand on the cabinet (one for both players)
            if (player == 1 && GetComponent<CabinetButtonTouch>() == null) gameObject.AddComponent<CabinetButtonTouch>();
            if (cabinet == null)
            {
                var go = GameObject.Find("Cabinet");
                if (go != null) cabinet = go.transform;
            }
            if (cabinet == null) return;
            _leftMats = LightMaterials($"Button_P{player}_SelectLeft", selectLight, out _leftShared);
            _rightMats = LightMaterials($"Button_P{player}_SelectRight", selectLight, out _rightShared);
            _startMats = LightMaterials($"Button_P{player}_Start", startLight, out _startShared);
        }

        /// <summary>Own material instances for the named button, tinted with its light color and glowing on demand.</summary>
        Material[] LightMaterials(string objectName, Color color, out Material[] shared)
        {
            foreach (var r in cabinet.GetComponentsInChildren<Renderer>(true))
            {
                if (r.name != objectName) continue;
                shared = r.sharedMaterials;
                var mats = r.materials;     // instances
                foreach (var m in mats) Tint(m, color);
                return mats;
            }
            Debug.LogWarning($"PlayerButtons: no {objectName} under {cabinet.name}");
            shared = System.Array.Empty<Material>();
            return System.Array.Empty<Material>();
        }

        static void Tint(Material m, Color color)
        {
            m.EnableKeyword("_EMISSION");
            m.SetColor(BaseColorId, Color.Lerp(Color.white, color, 0.5f));
        }

#if UNITY_EDITOR
        // The instances are copies: edits to the button materials (e.g. through CabinetLookSettings) would not show
        // while playing. Copy them over again whenever a source material changes.
        readonly System.Collections.Generic.Dictionary<Material, int> _sharedHash =
            new System.Collections.Generic.Dictionary<Material, int>();

        void FollowSharedMaterials()
        {
            bool changed = Follow(_leftMats, _leftShared, selectLight) | Follow(_rightMats, _rightShared, selectLight)
                           | Follow(_startMats, _startShared, startLight);
            if (changed) _lightsInit = false;          // glow set again below
        }

        bool Follow(Material[] inst, Material[] shared, Color color)
        {
            bool changed = false;
            for (int i = 0; i < inst.Length && i < shared.Length; i++)
            {
                var s = shared[i];
                if (s == null) continue;
                int h = UnityEditor.EditorUtility.GetDirtyCount(s);
                if (_sharedHash.TryGetValue(s, out int old) && old == h) continue;
                bool first = !_sharedHash.ContainsKey(s);
                _sharedHash[s] = h;
                if (first) continue;                    // instances were just made from it
                inst[i].CopyPropertiesFromMaterial(s);
                Tint(inst[i], color);
                changed = true;
            }
            return changed;
        }
#endif

        /// <summary>
        /// Set by CabinetLamps while MAME reports the button lamps: the game decides when they glow.
        /// Null = no game lamps, the buttons glow while pressed.
        /// </summary>
        public bool? LampLeft, LampRight, LampStart;

        void UpdateLights()
        {
            if (_leftMats == null) return;
            bool l = LampLeft ?? SelectLeft, r = LampRight ?? SelectRight, s = LampStart ?? StartPressed;
            int hover = (_hovered[0] ? 1 : 0) | (_hovered[1] ? 2 : 0) | (_hovered[2] ? 4 : 0);
            if (_lightsInit && l == _lastLeft && r == _lastRight && s == _lastStart && hover == _lastHover) return;
            _lightsInit = true;
            _lastLeft = l; _lastRight = r; _lastStart = s; _lastHover = hover;
            SetGlow(_leftMats, selectLight, l, _hovered[0]);
            SetGlow(_rightMats, selectLight, r, _hovered[1]);
            SetGlow(_startMats, startLight, s, _hovered[2]);
        }

        int _lastHover;

        void SetGlow(Material[] mats, Color color, bool on, bool hovered)
        {
            float k = on ? onIntensity : hovered ? Mathf.Max(offIntensity, hoverIntensity) : offIntensity;
            foreach (var m in mats) m.SetColor(EmissionColorId, color * k);
        }

        void OnEnable()
        {
            foreach (var a in new[] { selectLeftAction, selectRightAction, startAction })
                if (a.reference == null) a.action?.Enable();
        }

        void OnDisable()
        {
            foreach (var a in new[] { selectLeftAction, selectRightAction, startAction })
                if (a.reference == null) a.action?.Disable();
            SelectLeft = SelectRight = StartPressed = false;
            Send();
        }

        void Update()
        {
            bool pads = controllerShortcuts;
            SelectLeft = _touched[0] || (pads && Pressed(selectLeftAction)) || KeyDown(selectLeftKey);
            SelectRight = _touched[1] || (pads && Pressed(selectRightAction)) || KeyDown(selectRightKey);
            StartPressed = _touched[2] || (pads && Pressed(startAction)) || KeyDown(startKey);
            Send();
#if UNITY_EDITOR
            if (_leftMats != null) FollowSharedMaterials();
#endif
            UpdateLights();
        }

        void Send()
        {
            if (link == null) return;
            link.SetButton(player, SelectLeftBit, SelectLeft);
            link.SetButton(player, SelectRightBit, SelectRight);
            link.SetButton(player, StartBit, StartPressed);
        }

        static bool Pressed(InputActionProperty p) => p.action != null && p.action.bindings.Count > 0 && p.action.IsPressed();

        // not during a replay: there the number and letter keys choose and steer the camera
        bool KeyDown(Key key) => key != Key.None && Typing.Shortcuts != null && Typing.Shortcuts[key].isPressed &&
                                 !(link != null && link.Replaying);

        /// <summary>No keys or controller bindings: the buttons keep their look and light only when pressed from code.</summary>
        public void ClearInputs()
        {
            selectLeftKey = selectRightKey = startKey = Key.None;
            selectLeftAction = selectRightAction = startAction = default;
        }
    }
}
