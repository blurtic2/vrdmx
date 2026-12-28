using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR;

namespace VRDanceManiax
{
    /// <summary>
    /// The settings menu: a panel floating in the room, opened with B on the right controller (or F1). Not the left menu button: under SteamVR that one opens the SteamVR dashboard.
    /// It shows up in front of the player, straight ahead (so "stand in front" from the menu looks the right way), and stays where it
    /// is until closed. Close to the cabinet it comes nearer (and smaller, so it looks the same), and it is drawn over the
    /// cabinet where they still overlap. Point at it with either controller and use the trigger; in desktop mode, use the mouse.
    ///
    /// Drawn with Unity UI (world-space canvas) but with its own pointer handling (a ray against the panel plane),
    /// so it needs no EventSystem and no XR Interaction Toolkit setup. Every control reads its value from
    /// PlaySettings each frame, so changes made in the inspector show up here too.
    /// </summary>
    public class PlayMenu : MonoBehaviour
    {
        public PlaySettings settings;
        [Tooltip("The player's camera. Found when left empty (DesktopTester's view camera, else the main camera).")]
        public Camera viewCamera;
        [Tooltip("The controllers the pointer rays start from. Found from the hand probes when left empty.")]
        public Transform leftController, rightController;

        [Header("Placement")]
        [Tooltip("Distance from the eyes to the panel when it opens (m). Desktop mode uses a little more.")]
        [Range(0.3f, 1.2f)] public float distance = 0.55f;
        [Tooltip("The closest the panel comes to the eyes when the cabinet is in the way (m).")]
        [Range(0.2f, 0.6f)] public float nearest = 0.3f;
        [Tooltip("How far to the left of straight ahead the panel opens (m).")]
        [Range(-0.6f, 0.6f)] public float sideOffset = 0f;
        [Tooltip("How far below eye height the panel opens (m).")]
        [Range(-0.5f, 0.3f)] public float heightOffset = -0.12f;

        [Header("Pointer")]
        [Tooltip("The ray follows the controller's aim pose (where the index finger points, as in the SteamVR menus). " +
                 "Without one, it starts from the grip pose tilted down (+) or up (-) by Ray Pitch (degrees).")]
        [Range(-60f, 60f)] public float rayPitch = 40f;
        [Range(0.5f, 5f)] public float rayLength = 3f;
        public Color rayColor = new Color(0.3f, 0.85f, 1f, 0.9f);

        [Header("Input")]
        public Key toggleKey = Key.F1;
        public InputActionProperty menuAction = new InputActionProperty(MakeAction("Menu",
            "<XRController>{RightHand}/secondaryButton", "<XRController>{RightHand}/{SecondaryButton}"));
        public InputActionProperty leftSelect = new InputActionProperty(MakeAction("Left Select",
            "<XRController>{LeftHand}/triggerPressed", "<XRController>{LeftHand}/{TriggerButton}", "<XRController>{LeftHand}/trigger"));
        public InputActionProperty rightSelect = new InputActionProperty(MakeAction("Right Select",
            "<XRController>{RightHand}/triggerPressed", "<XRController>{RightHand}/{TriggerButton}", "<XRController>{RightHand}/trigger"));

        // the controllers' aim poses (OpenXR "aim": the pointing direction), in tracking space
        readonly InputAction _leftAimPos = MakeValue("Left Aim Position", "<XRController>{LeftHand}/pointerPosition");
        readonly InputAction _leftAimRot = MakeValue("Left Aim Rotation", "<XRController>{LeftHand}/pointerRotation");
        readonly InputAction _rightAimPos = MakeValue("Right Aim Position", "<XRController>{RightHand}/pointerPosition");
        readonly InputAction _rightAimRot = MakeValue("Right Aim Rotation", "<XRController>{RightHand}/pointerRotation");

        static InputAction MakeValue(string name, string binding)
        {
            var a = new InputAction(name, InputActionType.Value);
            a.AddBinding(binding);
            return a;
        }

        public bool IsOpen { get; private set; }

        /// <summary>True while the mouse points at the open menu (desktop mode), so clicks there do not press sensors.</summary>
        public static bool MouseOverMenu { get; private set; }

        /// <summary>An optional feature's entry (watching recordings), shown in desktop mode where the VR-only button would be.</summary>
        public static (Func<string> label, Action click)? DesktopItem;

        // panel size in canvas units; Scale turns them into meters (900 x 1240 -> 0.45 m x 0.62 m)
        const float W = 900f, H = 1240f, Scale = 0.0005f;

        /// <summary>Drawn after everything else see-through, over whatever is in the way (MenuPanel.shader).</summary>
        const int PanelQueue = 3500;
        /// <summary>What belongs in front of the panel (hands, pointer lines): after it, hidden only where it is behind it.</summary>
        public const int OverQueue = 3600;

        static readonly Color PanelColor = new Color(0.04f, 0.06f, 0.09f, 0.94f);
        static readonly Color ItemColor = new Color(0.12f, 0.16f, 0.22f, 1f);
        static readonly Color HoverColor = new Color(0.18f, 0.27f, 0.36f, 1f);
        static readonly Color PressColor = new Color(0.10f, 0.45f, 0.60f, 1f);
        static readonly Color Accent = new Color(0.25f, 0.80f, 1f, 1f);
        static readonly Color TextColor = new Color(0.92f, 0.95f, 1f, 1f);
        static readonly Color DimText = new Color(0.60f, 0.66f, 0.74f, 1f);
        static readonly Color Disabled = new Color(0.08f, 0.10f, 0.13f, 1f);

        GameObject _root, _basicPage, _advancedPage, _measurePage, _promptPage;
        RectTransform _panel;
        readonly List<Widget> _widgets = new List<Widget>();
        readonly List<(Text text, Func<string> get)> _labels = new List<(Text, Func<string>)>();
        Pointer _mouse, _left, _right;
        MameLink _link;
        MameScreen _screen;
        bool _advanced;
        static Font _font, _fontJa;
        Loc.Language _fontFor = (Loc.Language)(-1);

        static InputAction MakeAction(string name, params string[] bindings)
        {
            var a = new InputAction(name, InputActionType.Button);
            foreach (var b in bindings) a.AddBinding(b);
            return a;
        }

        void Awake()
        {
            if (settings == null) settings = GetComponent<PlaySettings>();
            if (settings == null) settings = FindAnyObjectByType<PlaySettings>();
            _link = FindAnyObjectByType<MameLink>();
            _screen = FindAnyObjectByType<MameScreen>();
            FindControllers();
            Build();
            _mouse = new Pointer { name = "Mouse" };
            _left = new Pointer { name = "Left", node = XRNode.LeftHand, line = MakeLine("Left Pointer") };
            _right = new Pointer { name = "Right", node = XRNode.RightHand, line = MakeLine("Right Pointer") };
        }

        void OnEnable()
        {
            foreach (var a in new[] { _leftAimPos, _leftAimRot, _rightAimPos, _rightAimRot }) a.Enable();
            foreach (var a in new[] { menuAction, leftSelect, rightSelect })
                if (a.reference == null) a.action?.Enable();
        }

        void OnDisable()
        {
            foreach (var a in new[] { _leftAimPos, _leftAimRot, _rightAimPos, _rightAimRot }) a.Disable();
            foreach (var a in new[] { menuAction, leftSelect, rightSelect })
                if (a.reference == null) a.action?.Disable();
            SetOpen(false);
        }

        void FindControllers()
        {
            if (leftController != null && rightController != null) return;
            foreach (var p in FindObjectsByType<HandProbe>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                var c = p.transform.parent;
                if (c == null) continue;
                if (leftController == null && c.name.Contains("Left")) leftController = c;
                else if (rightController == null && c.name.Contains("Right")) rightController = c;
            }
        }

        Camera ViewCamera()
        {
            if (viewCamera != null) return viewCamera;
            var tester = FindAnyObjectByType<DesktopTester>();
            viewCamera = tester != null && tester.viewCamera != null ? tester.viewCamera : Camera.main;
            return viewCamera;
        }

        // ---- opening and closing ----

        public void SetOpen(bool open)
        {
            if (_root == null) return;
            if (open && !IsOpen) Place();
            if (!open) { _measuring = false; _prompting = false; }      // closing cancels a measurement
            IsOpen = open;
            HoloShapes.OverMenu = open;
            _root.SetActive(open);
            foreach (var p in new[] { _mouse, _left, _right })
            {
                if (p == null) continue;
                if (p.held != null) p.held.Release(false);
                p.held = null; p.hover = null; p.wasDown = false;
                if (p.line != null) p.line.gameObject.SetActive(false);
            }
            if (!open) { MouseOverMenu = false; Preview(); }
        }

        /// <summary>In front of the eyes, a little below, facing the player.</summary>
        void Place()
        {
            var cam = ViewCamera();
            if (cam == null) return;
            Vector3 eye = cam.transform.position;
            Vector3 fwd = Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            fwd.Normalize();
            Vector3 left = Vector3.Cross(fwd, Vector3.up);
            float d = XRState.Running ? distance : distance * 1.3f;
            Vector3 to = fwd * d + left * sideOffset + Vector3.up * heightOffset;
            var turn = Quaternion.LookRotation(to, Vector3.up);
            // nearer and smaller by the same factor: it looks the same, but is not inside the cabinet
            float k = Mathf.Clamp(FreePart(eye, to, turn), Mathf.Min(1f, nearest / d), 1f);
            _root.transform.SetPositionAndRotation(eye + to * k, turn);
            _root.transform.localScale = Vector3.one * (Scale * k);
        }

        /// <summary>How far the panel can go from the eye toward its place (1 = all the way) before a part of it
        /// reaches the cabinet. The cabinet's parts count as boxes; its body, a box far larger than what is seen of it,
        /// is left to the parts on it.</summary>
        float FreePart(Vector3 eye, Vector3 to, Quaternion turn)
        {
            var cabinet = settings != null && settings.lift != null ? settings.lift.Cabinet : null;
            if (cabinet == null) return 1f;
            const int Nx = 6, Ny = 8;
            const float Gap = 0.04f;
            float free = 1f;
            foreach (var r in cabinet.GetComponentsInChildren<MeshRenderer>())
            {
                if (r.name == settings.lift.bodyName) continue;
                var box = r.bounds;
                box.Expand(Gap * 2f);
                for (int i = 0; i <= Nx; i++)
                    for (int j = 0; j <= Ny; j++)
                    {
                        var corner = new Vector3((i / (float)Nx - 0.5f) * W, (j / (float)Ny - 0.5f) * H, 0f) * Scale;
                        Vector3 way = to + turn * corner;
                        float length = way.magnitude;
                        if (box.IntersectRay(new Ray(eye, way / length), out float hit)) free = Mathf.Min(free, Mathf.Max(0f, hit) / length);
                    }
            }
            return free;
        }

        // ---- every frame ----

        // frames per second, counted over half a second, and the headset's refresh rate (0 outside VR)
        float _fps, _hz, _fpsTime;
        int _fpsFrames;
        static readonly List<XRDisplaySubsystem> Displays = new List<XRDisplaySubsystem>();

        void CountFrames()
        {
            _fpsFrames++;
            _fpsTime += Time.unscaledDeltaTime;
            if (_fpsTime < 0.5f) return;
            _fps = _fpsFrames / _fpsTime;
            _fpsFrames = 0;
            _fpsTime = 0f;
            _hz = 0f;
            SubsystemManager.GetSubsystems(Displays);
            foreach (var d in Displays)
                if (d.running && d.TryGetDisplayRefreshRate(out float hz) && hz > 0f) { _hz = hz; break; }
        }

        string FpsText()
        {
            if (_fps <= 0f) return "";
            // below 95% of the headset's rate: frames are being dropped
            string color = _hz > 0f && _fps < _hz * 0.95f ? "#ff9060" : "#9aa6b4";
            return _hz > 0f ? $"<color={color}>{_fps:0} fps / {_hz:0} Hz</color>" : $"<color={color}>{_fps:0} fps</color>";
        }

        void Update()
        {
            CountFrames();
            var kb = Typing.Shortcuts;
            if (_link != null && _link.Replaying) { if (IsOpen) SetOpen(false); return; }    // a replay has its own menu
            AskAboutArmsOnce();
            bool toggle = (menuAction.action != null && menuAction.action.WasPressedThisFrame())
                          || (kb != null && toggleKey != Key.None && kb[toggleKey].wasPressedThisFrame);
            if (toggle) { if (_measuring) _measuring = false; else SetOpen(!IsOpen); }   // B cancels a measurement first
            if (!IsOpen)
            {
                if (_left.line != null) _left.line.gameObject.SetActive(false);
                if (_right.line != null) _right.line.gameObject.SetActive(false);
                return;
            }

            if (_measuring) UpdateMeasure();

            if (XRState.Running)
            {
                MouseOverMenu = false;
                _mouse.hover = _mouse.held = null;
                if (_measuring)
                {
                    // both triggers measure: no pointing at the panel meanwhile
                    if (_left.line != null) _left.line.gameObject.SetActive(false);
                    if (_right.line != null) _right.line.gameObject.SetActive(false);
                    _left.held = _right.held = null;
                    _left.hover = _right.hover = null;
                    // the triggers are still down when it ends: a new press is needed to click
                    _left.wasDown = _right.wasDown = true;
                }
                else
                {
                    Track(_left, leftController, leftSelect.action, _leftAimPos, _leftAimRot);
                    Track(_right, rightController, rightSelect.action, _rightAimPos, _rightAimRot);
                }
            }
            else
            {
                _left.hover = _left.held = _right.hover = _right.held = null;
                var mouse = Mouse.current;
                var cam = ViewCamera();
                if (mouse != null && cam != null)
                    Process(_mouse, cam.ScreenPointToRay(mouse.position.ReadValue()), mouse.leftButton.isPressed);
                MouseOverMenu = _mouse.onPanel || _mouse.held != null;
                if (_left.line != null) _left.line.gameObject.SetActive(false);
                if (_right.line != null) _right.line.gameObject.SetActive(false);
            }

            _basicPage.SetActive(!_advanced && !_measuring && !_prompting);
            _advancedPage.SetActive(_advanced && !_measuring && !_prompting);
            _measurePage.SetActive(_measuring);
            _promptPage.SetActive(_prompting && !_measuring);
            // Japanese text in a Japanese font (the Korean one draws kanji the Korean way)
            if (Loc.Current != _fontFor)
            {
                _fontFor = Loc.Current;
                var font = _fontFor == Loc.Language.Japanese ? _fontJa : _font;
                foreach (var t in _root.GetComponentsInChildren<Text>(true)) t.font = font;
            }
            foreach (var (text, get) in _labels) text.text = get();
            foreach (var w in _widgets)
            {
                if (w is ResetW r) r.rt.gameObject.SetActive(r.shown());
                if (!w.Visible) continue;
                bool hover = _mouse.hover == w || _left.hover == w || _right.hover == w;
                bool held = _mouse.held == w || _left.held == w || _right.held == w;
                w.Refresh(hover, held);
            }
            Preview();
        }

        /// <summary>While the menu is open, show in the room what it sets: the judgment zones, and on the advanced
        /// tab also what covers the sensors (hands and arms).</summary>
        void Preview()
        {
            if (settings == null) return;
            settings.PreviewZones(IsOpen && (_basicPage.activeSelf || _advancedPage.activeSelf));
            settings.PreviewArms(IsOpen && _advancedPage.activeSelf);
        }

        void Track(Pointer p, Transform controller, InputAction select, InputAction aimPos, InputAction aimRot)
        {
            if (controller == null || !controller.gameObject.activeInHierarchy)
            {
                if (p.line != null) p.line.gameObject.SetActive(false);
                p.hover = p.held = null;
                return;
            }
            var ray = AimRay(controller, aimPos, aimRot);
            Process(p, ray, select != null && select.IsPressed());

            bool show = IsOpen && (p.onPanel || p.held != null);   // (the press may just have closed the menu)
            p.line.gameObject.SetActive(show);
            if (show)
            {
                p.line.SetPosition(0, ray.origin);
                p.line.SetPosition(1, p.hitPoint);
            }
        }

        /// <summary>Where a controller points: its aim pose when it has one (put into the world through the XR
        /// origin the controller is tracked in), else its grip pose tilted by Ray Pitch.</summary>
        Ray AimRay(Transform controller, InputAction aimPos, InputAction aimRot)
        {
            if (aimRot.activeControl != null && aimPos.activeControl != null)
            {
                var q = aimRot.ReadValue<Quaternion>();
                if (Mathf.Abs(q.x) + Mathf.Abs(q.y) + Mathf.Abs(q.z) + Mathf.Abs(q.w) > 0.5f)
                {
                    var space = controller.parent;
                    Vector3 pos = aimPos.ReadValue<Vector3>();
                    Vector3 fwd = q * Vector3.forward;
                    return space != null
                        ? new Ray(space.TransformPoint(pos), space.TransformDirection(fwd))
                        : new Ray(pos, fwd);
                }
            }
            return new Ray(controller.position, controller.rotation * Quaternion.Euler(rayPitch, 0f, 0f) * Vector3.forward);
        }

        /// <summary>One pointer: what it points at, and press / drag / release on the controls.</summary>
        void Process(Pointer p, Ray ray, bool down)
        {
            bool hitPlane = PlaneHit(ray, out Vector3 hit);
            p.hitPoint = hitPlane ? hit : ray.GetPoint(rayLength);
            p.onPanel = hitPlane && Inside(_panel, hit, out _);
            Widget hover = null;
            Vector2 local = default;
            if (p.onPanel)
                foreach (var w in _widgets)
                    if (w.Visible && Inside(w.rt, hit, out local)) { hover = w; break; }
            p.hover = hover;

            if (down && !p.wasDown)
            {
                if (hover != null && hover.Enabled)
                {
                    p.held = hover;
                    hover.Press(local);
                    Haptic(p.node, 0.25f, 0.02f);
                }
            }
            else if (down && p.held != null && hitPlane)
            {
                Inside(p.held.rt, hit, out Vector2 heldLocal);
                p.held.Drag(heldLocal);
            }
            if (!down && p.wasDown && p.held != null)
            {
                p.held.Release(hover == p.held);
                p.held = null;
            }
            p.wasDown = down;
        }

        bool PlaneHit(Ray ray, out Vector3 hit)
        {
            hit = default;
            var t = _root.transform;
            var plane = new Plane(t.forward, t.position);
            if (!plane.Raycast(ray, out float enter) || enter <= 0f || enter > rayLength) return false;
            hit = ray.GetPoint(enter);
            return true;
        }

        static bool Inside(RectTransform rt, Vector3 world, out Vector2 local)
        {
            local = rt.InverseTransformPoint(world);
            return rt.rect.Contains(local);
        }

        static void Haptic(XRNode node, float amplitude, float seconds)
        {
            if (node != XRNode.LeftHand && node != XRNode.RightHand) return;
            var device = InputDevices.GetDeviceAtXRNode(node);
            if (device.isValid) device.SendHapticImpulse(0, amplitude, seconds);
        }

        LineRenderer MakeLine(string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var line = go.AddComponent<LineRenderer>();
            line.positionCount = 2;
            line.useWorldSpace = true;
            line.startWidth = 0.004f;
            line.endWidth = 0.002f;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.material = new Material(Shader.Find("Sprites/Default")) { renderQueue = OverQueue };
            line.startColor = rayColor;
            line.endColor = new Color(rayColor.r, rayColor.g, rayColor.b, rayColor.a * 0.6f);
            go.SetActive(false);
            return line;
        }

        // ---- the panel ----

        void Build()
        {
            _font ??= Font.CreateDynamicFontFromOSFont(new[] { "Malgun Gothic", "Segoe UI", "Arial" }, 40);
            _fontJa ??= Font.CreateDynamicFontFromOSFont(new[] { "Yu Gothic UI", "Meiryo UI", "Meiryo", "MS Gothic", "Malgun Gothic", "Segoe UI", "Arial" }, 40);

            _root = new GameObject("Settings Menu", typeof(RectTransform));
            _root.transform.SetParent(transform, false);
            var canvas = _root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            var scaler = _root.AddComponent<CanvasScaler>();
            scaler.dynamicPixelsPerUnit = 3f;                   // sharper text up close
            _panel = (RectTransform)_root.transform;
            _panel.sizeDelta = new Vector2(W, H);
            _root.transform.localScale = Vector3.one * Scale;
            var background = Img(_panel, "Background", 0, 0, W, H, PanelColor);
            Img(_panel, "Top Line", 0, 0, W, 6, Accent);

            Label(_panel, 40, 34, 700, 60, 46, TextAnchor.MiddleLeft, TextColor, () => Loc.T("Settings", "설정", "設定"));
            Label(_panel, 300, 34, 480, 60, 30, TextAnchor.MiddleRight, DimText, FpsText);
            Add(new ButtonW(Area(_panel, 800, 30, 70, 70), "×", () => SetOpen(false)));
            Add(new ButtonW(Area(_panel, 40, 120, 250, 64), () => Loc.T("Basic", "기본", "基本"), () => { _advanced = false; _prompting = false; })
                { selected = () => !_advanced });
            Add(new ButtonW(Area(_panel, 300, 120, 250, 64), () => Loc.T("Advanced", "고급", "詳細"), () => { _advanced = true; _prompting = false; })
                { selected = () => _advanced });

            _basicPage = Page("Basic");
            _advancedPage = Page("Advanced");
            BuildBasic(_basicPage.transform);
            BuildAdvanced(_advancedPage.transform);
            _measurePage = Page("Measure");
            BuildMeasure(_measurePage.transform);
            _promptPage = Page("Arm Prompt");
            BuildPrompt(_promptPage.transform);

            Label(_panel, 40, H - 62, 820, 40, 26, TextAnchor.MiddleLeft, DimText,
                () => _measuring ? "" : Loc.T($"Saved automatically.   {toggleKey} / B: close",
                            $"자동으로 저장됩니다.   {toggleKey} / B: 닫기",
                            $"自動で保存されます。   {toggleKey} / B: 閉じる"));
            // seen even inside the cabinet
            var shader = Resources.Load<Shader>("VRDanceManiax/MenuPanel");
            if (shader != null)
            {
                var over = new Material(shader) { name = "Menu", renderQueue = PanelQueue };
                var back = new Material(over) { name = "Menu Background" };
                back.SetFloat("_DepthWrite", 1f);
                foreach (var g in _root.GetComponentsInChildren<Graphic>(true)) g.material = g == background ? back : over;
            }
            else Debug.LogWarning("PlayMenu: MenuPanel shader not found");
            _root.SetActive(false);
        }

        void BuildBasic(Transform page)
        {
            var s = settings;
            // first in the list, so they win over the row they sit on
            Reset(page, 316, 44, () => s.CabinetHeight, v => s.CabinetHeight = v, () => s.Defaults.cabinetHeight);
            Reset(page, 480, 70, () => s.ShowZones, v => s.ShowZones = v, () => s.Defaults.showZones);
            Reset(page, 564, 44, () => s.ZoneThickness, v => s.ZoneThickness = v, () => s.Defaults.zoneThickness);
            Reset(page, 694, 70, () => s.CabinetLights, v => s.CabinetLights = v, () => s.Defaults.cabinetLights);
            Add(new ButtonW(Area(page, 40, 220, 820, 80),
                () => s.CanRecenter ? Loc.T("Stand in front of the cabinet (or hold X)", "기기 앞으로 이동 (X 길게 눌러도 됨)", "筐体の前へ移動 (X長押しでも可)")
                    : DesktopItem != null ? DesktopItem.Value.label()
                                    : Loc.T("Stand in front of the cabinet (VR only)", "기기 앞으로 이동 (VR에서만)", "筐体の前へ移動 (VRのみ)"),
                () =>
                {
                    if (s.CanRecenter) { s.Recenter(); Place(); }
                    else if (DesktopItem != null) { SetOpen(false); DesktopItem.Value.click(); }
                }) { enabled = () => s.CanRecenter || (DesktopItem != null && !XRState.Running) });

            Label(page, 40, 316, 820, 44, 32, TextAnchor.MiddleLeft, TextColor, () =>
                Loc.T($"Cabinet height: {Cm(s.CabinetHeight, true)}", $"기기 높이: {Cm(s.CabinetHeight, true)}", $"筐体の高さ: {Cm(s.CabinetHeight, true)}"));
            Label(page, 40, 358, 820, 34, 24, TextAnchor.MiddleLeft, DimText, () =>
                Loc.T("0 = the real machine. Moves the sensors too.", "0 = 실제 기기 높이. 센서도 같이 움직입니다.", "0 = 実機の高さ。センサーも一緒に動きます。"));
            Add(new SliderW(Area(page, 40, 396, 820, 60), CabinetLift.MinHeight, CabinetLift.MaxHeight, 0.01f,
                () => s.CabinetHeight, v => s.CabinetHeight = v));

            Add(new ToggleW(Area(page, 40, 480, 820, 70), () => Loc.T("Show sensor ranges while playing", "플레이 중에도 센서 인식 범위 보이기", "プレイ中もセンサーの認識範囲を表示"),
                () => s.ShowZones, v => s.ShowZones = v));

            Label(page, 40, 564, 820, 44, 32, TextAnchor.MiddleLeft, TextColor, () =>
                Loc.T($"Sensor range width: {Cm(s.ZoneThickness, false)}", $"센서 인식 범위 폭: {Cm(s.ZoneThickness, false)}", $"センサーの認識範囲の幅: {Cm(s.ZoneThickness, false)}"));
            Add(new SliderW(Area(page, 40, 610, 820, 60), 0.02f, 0.30f, 0.005f,
                () => s.ZoneThickness, v => s.ZoneThickness = v));

            Add(new ToggleW(Area(page, 40, 694, 820, 70), () => Loc.T("Cabinet lights", "기기 조명", "筐体の照明"),
                () => s.CabinetLights, v => s.CabinetLights = v));

            Label(page, 40, 784, 820, 90, 28, TextAnchor.UpperLeft, DimText, StatusText);

            Add(new ButtonW(Area(page, 40, 912, 400, 84), () => Loc.T("Restore defaults", "기본값 복원", "初期設定に戻す"),
                () => Loc.T("Press again to restore", "한 번 더 누르면 복원", "もう一度押すと戻します"), () => s.ResetToDefaults()));
            Add(new ButtonW(Area(page, 460, 912, 400, 84), () => Loc.T("Quit", "게임 종료", "ゲーム終了"),
                () => Loc.T("Press again to quit", "한 번 더 누르면 종료", "もう一度押すと終了"), Quit));
        }

        void BuildAdvanced(Transform page)
        {
            var s = settings;
            // (not the arm length: that is the player's own, and "From my height" is beside it)
            Reset(page, 220, 70, () => s.ArmsBlock, v => s.ArmsBlock = v, () => s.Defaults.armsBlock);
            Reset(page, 548, 44, () => s.HandWidth, v => s.HandWidth = v, () => s.Defaults.handWidth);
            Reset(page, 666, 44, () => s.ArmThickness, v => s.ArmThickness = v, () => s.Defaults.armThickness);
            Reset(page, 786, 44, () => s.ArmLook, v => s.ArmLook = v, () => s.DefaultArmLook);
            Reset(page, 1042, 44, () => s.Graphics, v => s.Graphics = v, () => s.DefaultGraphics);
            Add(new ToggleW(Area(page, 40, 220, 820, 70), () => Loc.T("Arms cover the sensors too", "팔로도 센서 가리기", "腕でもセンサーを遮る"),
                () => s.ArmsBlock, v => s.ArmsBlock = v));

            Label(page, 40, 304, 820, 44, 32, TextAnchor.MiddleLeft, TextColor, () =>
                Loc.T($"Arm length (shoulder to wrist): {Cm(s.ArmLength, false)}", $"팔 길이 (어깨~손목): {Cm(s.ArmLength, false)}", $"腕の長さ (肩~手首): {Cm(s.ArmLength, false)}"));
            Label(page, 40, 346, 820, 34, 24, TextAnchor.MiddleLeft, DimText, () =>
                Time.unscaledTime < _measuredUntil ? Loc.T("<color=#80ff80>Measured</color>", "<color=#80ff80>측정됨</color>", "<color=#80ff80>測定済み</color>")
                : !s.ArmLengthSet ? Loc.T("Estimated from your height until you set it.", "직접 정하기 전까지 키로 추정합니다.", "自分で決めるまでは身長から推定します。")
                : Loc.T("Set by you.", "직접 정한 길이입니다.", "自分で決めた長さです。"));
            Add(new SliderW(Area(page, 40, 390, 820, 60), PlaySettings.MinArmLength, PlaySettings.MaxArmLength, 0.01f,
                () => s.ArmLength, v => s.SetArmLengthByPlayer(v)));
            Add(new ButtonW(Area(page, 40, 464, 400, 70),
                () => s.CanMeasureArms ? Loc.T("Measure by stretching", "팔 뻗어서 재기", "腕を伸ばして測る") : Loc.T("Measure (VR only)", "재기 (VR에서만)", "測る (VRのみ)"),
                StartMeasure) { enabled = () => s.CanMeasureArms });
            Add(new ButtonW(Area(page, 460, 464, 400, 70), () => Loc.T("From my height", "키로 정하기", "身長から決める"),
                () => { float v = s.ArmLengthFromHeight(); if (v > 0f) s.SetArmLengthByPlayer(v); })
                { enabled = () => s.CanMeasureArms });

            Label(page, 40, 548, 820, 44, 32, TextAnchor.MiddleLeft, TextColor, () =>
                Loc.T($"Hand judgment width: {Cm(s.HandWidth, false)}", $"손 판정 넓이: {Cm(s.HandWidth, false)}", $"手の判定の広さ: {Cm(s.HandWidth, false)}"));
            Add(new SliderW(Area(page, 40, 594, 820, 60), PlaySettings.MinHandWidth, PlaySettings.MaxHandWidth, 0.005f,
                () => s.HandWidth, v => s.HandWidth = v));

            Label(page, 40, 666, 820, 44, 32, TextAnchor.MiddleLeft, TextColor, () =>
                Loc.T($"Arm judgment thickness: {Cm(s.ArmThickness, false)}", $"팔 판정 두께: {Cm(s.ArmThickness, false)}", $"腕の判定の太さ: {Cm(s.ArmThickness, false)}"));
            Add(new SliderW(Area(page, 40, 712, 820, 60), PlaySettings.MinArmThickness, PlaySettings.MaxArmThickness, 0.005f,
                () => s.ArmThickness, v => s.ArmThickness = v) { enabled = () => s.ArmsBlock });

            Label(page, 40, 786, 820, 44, 32, TextAnchor.MiddleLeft, TextColor, () => Loc.T("Arm look", "팔 모양", "腕の見た目"));
            var looks = new[]
            {
                (HoloShapes.Look.Flat, (Func<string>)(() => Loc.T("Flat blue", "단색 파랑", "単色の青"))),
                (HoloShapes.Look.Glow, (Func<string>)(() => Loc.T("Glowing blue", "빛나는 파랑", "光る青"))),
            };
            for (int i = 0; i < looks.Length; i++)
            {
                var (look, name) = looks[i];
                Add(new ButtonW(Area(page, 40 + i * 420, 832, 400, 70), name, () => s.ArmLook = look)
                    { selected = () => s.ArmLook == look });
            }

            Label(page, 40, 914, 820, 44, 32, TextAnchor.MiddleLeft, TextColor, () => Loc.T("Language", "언어", "言語"));
            var langs = new[]
            {
                (Loc.Language.System, (Func<string>)(() => Loc.T("System", "시스템", "システム"))),
                (Loc.Language.English, (Func<string>)(() => "English")),
                (Loc.Language.Korean, (Func<string>)(() => "한국어")),
                (Loc.Language.Japanese, (Func<string>)(() => "日本語")),
            };
            for (int i = 0; i < langs.Length; i++)
            {
                var (lang, name) = langs[i];
                Add(new ButtonW(Area(page, 40 + i * 210, 960, 190, 70), name, () => s.Language = lang)
                    { selected = () => s.Language == lang });
            }

            Label(page, 40, 1042, 820, 44, 32, TextAnchor.MiddleLeft, TextColor, () => XRState.Running
                ? Loc.T("Graphics quality (VR)", "그래픽 품질 (VR)", "グラフィック品質 (VR)")
                : Loc.T("Graphics quality (desktop mode)", "그래픽 품질 (데스크톱 모드)", "グラフィック品質 (デスクトップモード)"));
            var levels = new[]
            {
                (GraphicsQuality.Level.Low, (Func<string>)(() => Loc.T("Low", "낮음", "低"))),
                (GraphicsQuality.Level.Medium, (Func<string>)(() => Loc.T("Medium", "중간", "中"))),
                (GraphicsQuality.Level.High, (Func<string>)(() => Loc.T("High", "높음", "高"))),
            };
            for (int i = 0; i < levels.Length; i++)
            {
                var (level, name) = levels[i];
                Add(new ButtonW(Area(page, 40 + i * 280, 1088, 260, 70), name, () => s.Graphics = level)
                    { selected = () => s.Graphics == level });
            }
        }

        // ---- the first-run question: measure the arms? ----

        bool _prompting;
        float _vrTime;

        /// <summary>The first time in VR, before the arm length was ever set: after a moment, open the menu
        /// once with a question about measuring the arms. Not answering is fine: the length is estimated meanwhile.</summary>
        void AskAboutArmsOnce()
        {
            if (settings == null || settings.ArmPromptShown || settings.ArmLengthSet || !settings.CanMeasureArms) return;
            _vrTime += Time.unscaledDeltaTime;
            if (_vrTime < 1.5f) return;
            settings.ArmPromptShown = true;
            SetOpen(true);
            _prompting = true;
        }

        void BuildPrompt(Transform page)
        {
            Label(page, 40, 220, 820, 420, 34, TextAnchor.UpperLeft, TextColor, () => Loc.T(
                "Arm length\n\nYour arms are drawn at your arm length, and they can cover the sensors. Measure it now? " +
                "It takes a few seconds.\n\nUntil then it is estimated from your height. You can measure any time under " +
                "Settings > Advanced.",
                "팔 길이\n\n팔은 사용자의 팔 길이에 맞춰 그려지고, 센서를 가릴 수도 있습니다. 지금 재 볼까요? " +
                "몇 초면 됩니다.\n\n재기 전까지는 키로 추정합니다. 언제든 설정 > 고급에서 잴 수 있습니다.",
                "腕の長さ\n\n腕はあなたの腕の長さに合わせて描かれ、センサーを遮ることもあります。今測りますか? " +
                "数秒で終わります。\n\n測るまでは身長から推定します。いつでも 設定 > 詳細 で測れます。"));
            Add(new ButtonW(Area(page, 40, 700, 400, 84), () => Loc.T("Measure now", "지금 재기", "今測る"),
                () => { _prompting = false; _advanced = true; StartMeasure(); }));
            Add(new ButtonW(Area(page, 460, 700, 400, 84), () => Loc.T("Later", "나중에", "あとで"),
                () => SetOpen(false)));
        }

        // ---- measuring the arm length ----

        bool _measuring;
        float _holdTime, _bestReach, _liveReach, _measuredUntil = -1f;
        bool _liveForward;
        const float MeasureHold = 1.0f;

        void BuildMeasure(Transform page)
        {
            Label(page, 40, 220, 820, 300, 36, TextAnchor.UpperLeft, TextColor, () => Loc.T(
                "Measuring arm length\n\nStretch both arms straight <b><color=#ffd060>FORWARD</color></b> at shoulder height and hold both triggers for a second.",
                "팔 길이 재기\n\n양팔을 어깨 높이에서 <b><color=#ffd060>앞으로</color></b> 쭉 뻗고, 양쪽 트리거를 1초 동안 누르고 계세요.",
                "腕の長さを測定\n\n両腕を肩の高さでまっすぐ<b><color=#ffd060>前に</color></b>伸ばし、両方のトリガーを1秒間押し続けてください。"));
            Label(page, 40, 560, 820, 200, 34, TextAnchor.UpperLeft, TextColor, () =>
            {
                string now = _liveReach > 0f ? Cm(_liveReach, false) : "-";
                string state = _holdTime > 0f
                    ? Loc.T($"Hold... {Mathf.RoundToInt(_holdTime / MeasureHold * 100f)}%", $"유지하세요... {Mathf.RoundToInt(_holdTime / MeasureHold * 100f)}%", $"そのまま... {Mathf.RoundToInt(_holdTime / MeasureHold * 100f)}%")
                    : _liveForward ? Loc.T("Arms forward: pull both triggers", "앞으로 뻗었습니다: 양쪽 트리거를 누르세요", "前に伸ばしました: 両方のトリガーを押してください")
                                   : Loc.T("<color=#ffd060>Point both arms forward</color>", "<color=#ffd060>양팔을 앞으로 뻗어 주세요</color>", "<color=#ffd060>両腕を前に伸ばしてください</color>");
                return Loc.T($"Now: {now}\n{state}", $"지금: {now}\n{state}", $"現在: {now}\n{state}");
            });
            Label(page, 40, 820, 820, 60, 28, TextAnchor.MiddleLeft, DimText, () =>
                Loc.T($"{toggleKey} / B: cancel", $"{toggleKey} / B: 취소", $"{toggleKey} / B: キャンセル"));
        }

        void StartMeasure()
        {
            if (!settings.CanMeasureArms) return;
            _measuring = true;
            _holdTime = _bestReach = _liveReach = 0f;
        }

        void UpdateMeasure()
        {
            if (!settings.ArmReach(out float l, out float r, out bool forward)) { _measuring = false; return; }
            _liveReach = (l + r) * 0.5f;
            _liveForward = forward;
            bool both = leftSelect.action != null && leftSelect.action.IsPressed() &&
                        rightSelect.action != null && rightSelect.action.IsPressed();
            if (!both || !forward) { _holdTime = 0f; _bestReach = 0f; return; }
            _holdTime += Time.unscaledDeltaTime;
            _bestReach = Mathf.Max(_bestReach, _liveReach);        // the straightest moment of the hold
            if (_holdTime < MeasureHold) return;
            settings.SetArmLengthByPlayer(_bestReach);
            _measuring = false;
            _measuredUntil = Time.unscaledTime + 6f;
            _advanced = true;
            Haptic(XRNode.LeftHand, 0.5f, 0.1f);
            Haptic(XRNode.RightHand, 0.5f, 0.1f);
        }

        string StatusText()
        {
            string mame = _link == null ? "-"
                : _link.Connected ? Loc.T("<color=#80ff80>connected</color>", "<color=#80ff80>연결됨</color>", "<color=#80ff80>接続中</color>")
                : Loc.T("<color=#ff8080>not connected</color> (start MAME with the vrdmx plugin)", "<color=#ff8080>연결 안 됨</color> (vrdmx 플러그인으로 MAME 실행)", "<color=#ff8080>未接続</color> (vrdmxプラグインでMAMEを起動)");
            if (_link != null && _link.PluginNote != "") mame += "\n<color=#ffd060>" + _link.PluginNote + "</color>";
            string screen = _screen == null ? "-"
                : (_screen.Capturing ? "<color=#80ff80>" : "<color=#ff8080>") + _screen.Status + "</color>";
            return Loc.T($"MAME: {mame}\nScreen: {screen}", $"MAME: {mame}\n화면: {screen}", $"MAME: {mame}\n画面: {screen}");
        }

        static string Cm(float meters, bool signed)
        {
            float cm = meters * 100f;
            string n = Mathf.Abs(cm - Mathf.Round(cm)) < 0.05f ? Mathf.Round(cm).ToString("0") : cm.ToString("0.0");
            return (signed && cm > 0.04f ? "+" : "") + n + " cm";
        }

        static void Quit()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        // ---- building blocks ----

        GameObject Page(string name)
        {
            var rt = Area(_panel, 0, 0, W, H);
            rt.name = name + " Page";
            return rt.gameObject;
        }

        void Add(Widget w) => _widgets.Add(w);

        /// <summary>The ↺ at the right end of a setting's line, there only while the setting is not at its default.</summary>
        void Reset<T>(Transform page, float y, float h, Func<T> get, Action<T> set, Func<T> standard)
        {
            bool Changed() => get() is float a && standard() is float b ? Mathf.Abs(a - b) > 0.001f : !Equals(get(), standard());
            Add(new ResetW(Area(page, 780, y, 80, h), () => set(standard())) { shown = Changed });
        }

        /// <summary>A rectangle from its top-left corner (x right, y down), in canvas units.</summary>
        static RectTransform Area(Transform parent, float x, float y, float w, float h)
        {
            var go = new GameObject("Item", typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, -y);
            rt.sizeDelta = new Vector2(w, h);
            return rt;
        }

        static Image Img(Transform parent, string name, float x, float y, float w, float h, Color color)
        {
            var rt = Area(parent, x, y, w, h);
            rt.name = name;
            var img = rt.gameObject.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        static Text MakeText(Transform parent, float x, float y, float w, float h, int size, TextAnchor anchor, Color color)
        {
            // these fonts sit low in their line: up a little, so the letters are in the middle and clear of what is below
            bool middle = anchor == TextAnchor.MiddleLeft || anchor == TextAnchor.MiddleCenter || anchor == TextAnchor.MiddleRight;
            var rt = Area(parent, x, middle ? y - size * 0.16f : y, w, h);
            rt.name = "Text";
            var t = rt.gameObject.AddComponent<Text>();
            t.font = _font;
            t.fontSize = size;
            t.alignment = anchor;
            t.color = color;
            t.supportRichText = true;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            return t;
        }

        void Label(Transform parent, float x, float y, float w, float h, int size, TextAnchor anchor, Color color, Func<string> get)
        {
            var t = MakeText(parent, x, y, w, h, size, anchor, color);
            t.text = get();
            _labels.Add((t, get));
        }

        class Pointer
        {
            public string name;
            public XRNode node = (XRNode)(-1);
            public LineRenderer line;
            public Widget hover, held;
            public bool wasDown, onPanel;
            public Vector3 hitPoint;
        }

        abstract class Widget
        {
            public RectTransform rt;
            public Func<bool> enabled;
            public bool Enabled => enabled == null || enabled();
            public bool Visible => rt != null && rt.gameObject.activeInHierarchy;
            public virtual void Press(Vector2 local) { }
            public virtual void Drag(Vector2 local) { }
            public virtual void Release(bool inside) { }
            public abstract void Refresh(bool hover, bool held);
        }

        class ButtonW : Widget
        {
            readonly Image _bg;
            protected readonly Text _text;
            readonly Func<string> _label;
            readonly Action _click;
            readonly Func<string> _confirm;             // non-null: needs a second press within a few seconds
            float _armedUntil = -1f;
            bool _pressed;
            public Func<bool> selected;

            public ButtonW(RectTransform rt, string label, Action click) : this(rt, () => label, click) { }

            public ButtonW(RectTransform rt, Func<string> label, Func<string> confirm, Action click) : this(rt, label, click)
            {
                _confirm = confirm;
            }

            public ButtonW(RectTransform rt, Func<string> label, Action click)
            {
                this.rt = rt;
                _label = label;
                _click = click;
                _bg = rt.gameObject.AddComponent<Image>();
                _bg.raycastTarget = false;
                _text = MakeText(rt, 0, 0, rt.sizeDelta.x, rt.sizeDelta.y, 32, TextAnchor.MiddleCenter, TextColor);
            }

            public override void Press(Vector2 local) => _pressed = true;

            public override void Release(bool inside)
            {
                bool fire = _pressed && inside && Enabled;
                _pressed = false;
                if (!fire) return;
                if (_confirm != null && Time.unscaledTime > _armedUntil) { _armedUntil = Time.unscaledTime + 3f; return; }
                _armedUntil = -1f;
                _click?.Invoke();
            }

            public override void Refresh(bool hover, bool held)
            {
                bool armed = _confirm != null && Time.unscaledTime <= _armedUntil;
                bool on = selected != null && selected();
                _text.text = armed ? _confirm() : _label();
                _text.color = Enabled ? (on ? Color.black : TextColor) : DimText;
                _bg.color = !Enabled ? Disabled
                    : held ? PressColor
                    : armed ? new Color(0.55f, 0.25f, 0.10f, 1f)
                    : on ? Accent
                    : hover ? HoverColor : ItemColor;
            }
        }

        class ResetW : ButtonW
        {
            public Func<bool> shown;
            static Font _signs;
            public ResetW(RectTransform rt, Action click) : base(rt, "↺", click)
            {
                _signs ??= Font.CreateDynamicFontFromOSFont(new[] { "Segoe UI Symbol", "Segoe UI", "Arial" }, 40);
                _text.fontSize = 40;
                _text.rectTransform.anchoredPosition = Vector2.zero;
                _text.alignByGeometry = true;       // the sign itself in the middle, not its line of text
                _text.horizontalOverflow = HorizontalWrapMode.Overflow;
            }

            /// <summary>Above the row it was made before.</summary>
            public override void Refresh(bool hover, bool held)
            {
                rt.SetAsLastSibling();
                _text.font = _signs;                // the same sign in every language
                base.Refresh(hover, held);
            }
        }

        class ToggleW : Widget
        {
            readonly Image _bg, _box, _check;
            readonly Text _text;
            readonly Func<string> _label;
            readonly Func<bool> _get;
            readonly Action<bool> _set;
            bool _pressed;

            public ToggleW(RectTransform rt, Func<string> label, Func<bool> get, Action<bool> set)
            {
                this.rt = rt;
                _label = label; _get = get; _set = set;
                _bg = rt.gameObject.AddComponent<Image>();
                _bg.raycastTarget = false;
                float h = rt.sizeDelta.y;
                _box = Img(rt, "Box", 14, (h - 46) * 0.5f, 46, 46, new Color(0.05f, 0.07f, 0.1f, 1f));
                _check = Img(_box.transform, "Check", 9, 9, 28, 28, Accent);
                _text = MakeText(rt, 80, 0, rt.sizeDelta.x - 90, h, 32, TextAnchor.MiddleLeft, TextColor);
            }

            public override void Press(Vector2 local) => _pressed = true;

            public override void Release(bool inside)
            {
                if (_pressed && inside && Enabled) _set(!_get());
                _pressed = false;
            }

            public override void Refresh(bool hover, bool held)
            {
                _text.text = _label();
                _check.enabled = _get();
                _bg.color = held ? PressColor : hover ? HoverColor : ItemColor;
            }
        }

        class SliderW : Widget
        {
            readonly Image _bg, _track, _fill, _knob;
            readonly float _min, _max, _step;
            readonly Func<float> _get;
            readonly Action<float> _set;
            const float Pad = 30f;

            public SliderW(RectTransform rt, float min, float max, float step, Func<float> get, Action<float> set)
            {
                this.rt = rt;
                _min = min; _max = max; _step = step; _get = get; _set = set;
                _bg = rt.gameObject.AddComponent<Image>();
                _bg.raycastTarget = false;
                float w = rt.sizeDelta.x, h = rt.sizeDelta.y;
                _track = Img(rt, "Track", Pad, h * 0.5f - 6, w - Pad * 2, 12, new Color(0.05f, 0.07f, 0.1f, 1f));
                _fill = Img(rt, "Fill", Pad, h * 0.5f - 6, 0, 12, Accent);
                _knob = Img(rt, "Knob", 0, 6, 26, h - 12, TextColor);
                // a mark at 0 when the range spans both signs (the real machine's height, no shift)
                if (min < 0f && max > 0f)
                    Img(rt, "Zero", Pad + (w - Pad * 2) * Mathf.InverseLerp(min, max, 0f) - 2, 8, 4, h - 16, DimText);
            }

            float ValueAt(Vector2 local)
            {
                var r = rt.rect;
                float t = Mathf.InverseLerp(r.xMin + Pad, r.xMax - Pad, local.x);
                float v = Mathf.Lerp(_min, _max, t);
                if (_step > 0f) v = Mathf.Round(v / _step) * _step;
                return Mathf.Clamp(v, _min, _max);
            }

            public override void Press(Vector2 local) => _set(ValueAt(local));
            public override void Drag(Vector2 local) => _set(ValueAt(local));

            public override void Refresh(bool hover, bool held)
            {
                float w = rt.sizeDelta.x;
                float t = Mathf.InverseLerp(_min, _max, _get());
                float x = Pad + (w - Pad * 2) * t;
                _fill.rectTransform.sizeDelta = new Vector2(x - Pad, 12);
                _knob.rectTransform.anchoredPosition = new Vector2(x - 13, -6);
                _knob.color = !Enabled ? DimText : held ? Accent : TextColor;
                _fill.color = Enabled ? Accent : DimText;
                _bg.color = !Enabled ? Disabled : hover || held ? HoverColor : ItemColor;
            }
        }
    }
}
