using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;

namespace VRDanceManiax
{
    /// <summary>
    /// Lets you try the scene without a headset. Active only when no XR device is running:
    ///  - the camera stands at the player's eye height; hold the right mouse button and drag to look around
    ///  - keys press the sensors: P1 Q W (upper left, right), A S (lower left, right); P2 E R, D F
    ///  - START 1 and 2, SELECT Z X (P1) and C V (P2), coin 3, TEST 4 (PlayerButtons, CabinetButtonTouch)
    ///  - hold the left mouse button on a judgment box to press it
    /// Shows the sensor states in the top-left corner.
    /// Optional features (recording, replay, avatar) add their own status lines through AddHudSource and follow
    /// the eye / outside view switch through ViewChanged, so this class does not depend on them.
    /// </summary>
    public class DesktopTester : MonoBehaviour
    {
        /// <summary>Adds status lines to the top-left text, after the MAME and screen lines.</summary>
        public interface IHudSource
        {
            /// <param name="desktopMode">true when running without a headset.</param>
            void AddHudLines(List<string> lines, bool desktopMode);
        }

        static readonly List<IHudSource> HudSources = new List<IHudSource>();
        public static void AddHudSource(IHudSource s) { if (s != null && !HudSources.Contains(s)) HudSources.Add(s); }
        public static void RemoveHudSource(IHudSource s) => HudSources.Remove(s);

        /// <summary>Desktop mode: raised when the view switches. true = outside view, false = eye view.</summary>
        public static event System.Action<bool> ViewChanged;

        public SensorRig rig;
        public Camera viewCamera;
        [Tooltip("Optional: shows whether MAME is connected.")]
        public MameLink link;
        [Tooltip("Optional: shows player 1's SELECT / START buttons.")]
        public PlayerButtons buttons;
        [Tooltip("Optional: shows whether the MAME window is being captured.")]
        public MameScreen screenFeed;
        [Tooltip("Desktop mode: press this key to switch between the eye view and a view of the player from outside.")]
        public Key thirdPersonKey = Key.F2;
        [Tooltip("Hides or shows the top-left text, also in VR: for recording the window.")]
        public Key hideTextKey = Key.F3;
        [Tooltip("Where the player stands (feet), world space. The cabinet front faces -Z.")]
        public Vector3 standPosition = new Vector3(0f, 0f, -1.25f);
        [Range(1.2f, 2.1f)] public float eyeHeight = 1.60f;
        [Range(0.02f, 0.5f)] public float lookSensitivity = 0.15f;
        [Tooltip("Run as if no headset is connected, even when one is.")]
        public bool forceDesktop;
        [Tooltip("Desktop mode only: limit the frame rate (see the two below). In VR the headset sets the frame rate instead.")]
        public bool uncapFrameRate = true;
        [Tooltip("The highest frame rate. A monitor that is not faster than this sets the frame rate itself (vsync).")]
        public int viewFrameRate = 120;
        [Tooltip("Frame rate once nobody has touched the mouse or keyboard for idleSeconds, with MAME not connected or the replay paused.")]
        public int idleFrameRate = 30;
        public float idleSeconds = 10f;

        /// <summary>A replay sets this while its picture changes by itself (playing, seeking, loading): no idle rate then.</summary>
        public static bool ReplayMoving { get; set; }
        /// <summary>Set while something else decides the frame rate (rendering a video).</summary>
        public static bool FrameRateTaken { get; set; }

        static readonly Dictionary<Key, (int player, SensorRow row, SensorSide side)> KeyMap = new()
        {
            { Key.Q, (1, SensorRow.Upper, SensorSide.Left) }, { Key.W, (1, SensorRow.Upper, SensorSide.Right) },
            { Key.A, (1, SensorRow.Lower, SensorSide.Left) }, { Key.S, (1, SensorRow.Lower, SensorSide.Right) },
            { Key.E, (2, SensorRow.Upper, SensorSide.Left) }, { Key.R, (2, SensorRow.Upper, SensorSide.Right) },
            { Key.D, (2, SensorRow.Lower, SensorSide.Left) }, { Key.F, (2, SensorRow.Lower, SensorSide.Right) },
        };

        bool _desktop, _textHidden;
        float _yaw, _pitch = 12f;
        SensorZone _mouseHeld;
        GUIStyle _style;

        public bool IsDesktopMode => _desktop;

        static readonly List<XRDisplaySubsystem> Displays = new List<XRDisplaySubsystem>();

        /// <summary>True while a headset is actually rendering (the XR display subsystem is running).</summary>
        static bool XRRunning()
        {
            SubsystemManager.GetSubsystems(Displays);
            foreach (var d in Displays) if (d.running) return true;
            return false;
        }

        void Start() => SetMode(forceDesktop || !XRRunning());

        /// <summary>
        /// Desktop: mouse look from the stand position, head tracking off. VR: head tracking drives the camera.
        /// Checked every frame, because the headset (e.g. through SteamVR) can come up a moment after Play starts.
        /// </summary>
        void SetMode(bool desktop)
        {
            _desktop = desktop;
            foreach (var tpd in viewCamera.GetComponents<UnityEngine.InputSystem.XR.TrackedPoseDriver>()) tpd.enabled = !desktop;
            if (desktop)
            {
                _touchedAt = Time.unscaledTime;
                PlaceCamera();
            }
            else
            {
                if (rig != null) foreach (var z in rig.Zones) z.forcePressed = false;   // release keys held in desktop mode
                _mouseHeld = null;
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = -1;        // the headset sets the frame rate
                viewCamera.transform.localPosition = Vector3.zero;
                viewCamera.transform.localRotation = Quaternion.identity;
            }
        }

        void Update()
        {
            bool desktop = forceDesktop || !XRRunning();
            if (desktop != _desktop) SetMode(desktop);
            if (_desktop && uncapFrameRate) SetFrameRate();
            var typed = Typing.Shortcuts;
            if (typed != null && hideTextKey != Key.None && typed[hideTextKey].wasPressedThisFrame) _textHidden = !_textHidden;
            if (!_desktop || rig == null) return;
            var mouse = Mouse.current;
            var kb = Typing.Shortcuts;

            if (kb != null && thirdPersonKey != Key.None && kb[thirdPersonKey].wasPressedThisFrame)
            {
                _thirdPerson = !_thirdPerson;
                ViewChanged?.Invoke(_thirdPerson);
            }
            if (mouse != null && mouse.rightButton.isPressed)
            {
                Vector2 d = mouse.delta.ReadValue() * lookSensitivity;
                _yaw += d.x;
                _pitch = Mathf.Clamp(_pitch - d.y, -80f, 80f);
            }
            PlaceCamera();

            // mouse: the button at the top right, or hold the left button on a box
            if (mouse != null)
            {
                Vector2 at = mouse.position.ReadValue();
                var item = mouse.leftButton.wasPressedThisFrame ? DesktopButton : null;
                if (item != null && ButtonRect.Contains(new Vector2(at.x, Screen.height - at.y))) item.Value.click();
                else if (mouse.leftButton.wasPressedThisFrame && !PlayMenu.MouseOverMenu && !(link != null && link.Replaying))   // clicks on a menu are the menu's
                {
                    Ray ray = viewCamera.ScreenPointToRay(mouse.position.ReadValue());
                    if (Physics.Raycast(ray, out var hit, 10f, ~0, QueryTriggerInteraction.Collide))
                        _mouseHeld = hit.collider.GetComponent<SensorZone>();
                }
                if (!mouse.leftButton.isPressed) _mouseHeld = null;
            }

            foreach (var z in rig.Zones) z.forcePressed = z == _mouseHeld;
            // during a replay the keys steer the replay camera (W A S D Q E), not the sensors
            if (kb != null && !(link != null && link.Replaying))
            {
                foreach (var kv in KeyMap)
                {
                    if (!kb[kv.Key].isPressed) continue;
                    var z = rig.Find(kv.Value.player, kv.Value.row, kv.Value.side);
                    if (z != null) z.forcePressed = true;
                }
            }
        }

        float _touchedAt;
        double _mouseAt, _keysAt;

        /// <summary>Every frame draws the whole picture anew, even when nothing changed, so the frame rate decides the GPU load.</summary>
        void SetFrameRate()
        {
            if (FrameRateTaken) { VSync(0); return; }        // a video renders faster than the monitor
            bool replaying = link != null && link.Replaying;
            bool moving = replaying ? ReplayMoving : link != null && link.Connected;
            if (Touched() || moving) _touchedAt = Time.unscaledTime;
            bool idle = Time.unscaledTime - _touchedAt >= idleSeconds;
            if (Time.unscaledTime >= _monitorCheckAt)        // the window may have moved to another monitor
            {
                _monitorCheckAt = Time.unscaledTime + 1f;
                double hz = Screen.mainWindowDisplayInfo.refreshRate.value;
                _slowMonitor = hz > 1.0 && hz < viewFrameRate + 1;
            }
            VSync(_slowMonitor && !idle ? 1 : 0);            // with vsync on, targetFrameRate does nothing
            int rate = idle ? idleFrameRate : viewFrameRate;
            if (Application.targetFrameRate != rate) Application.targetFrameRate = rate;
        }

        float _monitorCheckAt;
        bool _slowMonitor;

        static void VSync(int count) { if (QualitySettings.vSyncCount != count) QualitySettings.vSyncCount = count; }

        /// <summary>True when the mouse or keyboard did something since the last frame, or something on them is
        /// held down. Not while another window is in front: the mouse is busy there.</summary>
        bool Touched()
        {
            bool touched = false;
            var mouse = Mouse.current;
            if (mouse != null)
            {
                touched |= mouse.lastUpdateTime != _mouseAt || mouse.leftButton.isPressed || mouse.rightButton.isPressed || mouse.middleButton.isPressed;
                _mouseAt = mouse.lastUpdateTime;
            }
            var keys = Keyboard.current;
            if (keys != null)
            {
                touched |= keys.lastUpdateTime != _keysAt || keys.anyKey.isPressed;
                _keysAt = keys.lastUpdateTime;
            }
            return touched && Application.isFocused;
        }

        bool _thirdPerson;
        CabinetButtonTouch _touch;
        PlayerButtons[] _players;

        /// <summary>Both players' buttons, player 1 first (they sit on the same object).</summary>
        PlayerButtons[] Players()
        {
            if (_players == null)
            {
                _players = buttons != null ? buttons.GetComponents<PlayerButtons>() : new PlayerButtons[0];
                System.Array.Sort(_players, (a, b) => a.player.CompareTo(b.player));
            }
            return _players;
        }

        /// <summary>The key as printed on the keyboard: 1, not Digit1.</summary>
        static string Name(Key key) => key.ToString().Replace("Digit", "");

        void PlaceCamera()
        {
            if (_thirdPerson)
            {
                // orbit around the player at chest height; right-drag turns around them
                Vector3 target = standPosition + Vector3.up * 1.1f;
                Vector3 offset = Quaternion.Euler(15f, _yaw + 215f, 0f) * new Vector3(0f, 0f, -2.4f);
                viewCamera.transform.position = target - offset;
                viewCamera.transform.LookAt(target);
                return;
            }
            viewCamera.transform.SetPositionAndRotation(standPosition + Vector3.up * eyeHeight,
                                                        Quaternion.Euler(_pitch, _yaw, 0f));
        }

        void OnGUI()
        {
            if (rig == null) return;
            _style ??= new GUIStyle(GUI.skin.label) { richText = true, wordWrap = true };
            float scale = Mathf.Clamp(Screen.height / 1080f, 1f, 2.5f);      // larger with the window, like the replay menu
            _style.fontSize = Mathf.RoundToInt(13f * scale);
            if (link != null && link.Replaying)
            {
                // a replay: only its own lines, nothing about playing
                var replay = new List<string>();
                foreach (var src in HudSources) src.AddHudLines(replay, _desktop);
                Show(replay, scale, Mathf.Min(390f * scale, Screen.width * 0.5f + 20f * scale));     // its menu is on the right
                return;
            }
            // the settings menu fills the window: no text over it
            if (_desktop && MenuOpen) return;
            var lines = new List<string>
            {
                _desktop ? Loc.T("<b>Desktop mode</b> (no headset)", "<b>데스크톱 모드</b> (헤드셋 없음)", "<b>デスクトップモード</b> (ヘッドセットなし)")
                         : Loc.T("<b>VR mode</b>", "<b>VR 모드</b>", "<b>VRモード</b>"),
            };
            if (_desktop && !forceDesktop && LaunchOptions.WantsVR)
                lines.Add(Loc.T(
                    "<color=#ffd060>No headset was found, so the app started in desktop mode.</color> Check which OpenXR runtime Windows uses:\n" +
                    "  SteamVR: SteamVR > Settings > OpenXR > Set SteamVR as OpenXR Runtime\n" +
                    "  Meta Horizon Link: Meta Horizon Link app > Settings > General > OpenXR Runtime > Set Meta Horizon Link as active\n" +
                    "  Then start the app again.",
                    "<color=#ffd060>헤드셋을 찾지 못해 데스크톱 모드로 실행했습니다.</color> Windows의 OpenXR 런타임 설정을 확인하세요:\n" +
                    "  SteamVR: SteamVR > 설정 > OpenXR > SteamVR을 OpenXR 런타임으로 설정\n" +
                    "  Meta Horizon Link: Meta Horizon Link 앱 > 설정 > 일반 > OpenXR 런타임 > Meta Horizon Link를 활성으로 설정\n" +
                    "  바꾼 뒤 앱을 다시 실행하세요.",
                    "<color=#ffd060>ヘッドセットが見つからないため、デスクトップモードで起動しました。</color> WindowsのOpenXRランタイムの設定を確認してください:\n" +
                    "  SteamVR: SteamVR > 設定 > OpenXR > SteamVRをOpenXRランタイムとして設定\n" +
                    "  Meta Horizon Link: Meta Horizon Linkアプリ > 設定 > 一般 > OpenXRランタイム > Meta Horizon Linkをアクティブに設定\n" +
                    "  変更したら、アプリを起動し直してください。"));
            if (link != null)
            {
                string versions = link.PluginVersion != null ? $"  MAME {link.MameVersion}, vrdmx {link.PluginVersion}" : "";
                lines.Add(link.Connected
                    ? Loc.T($"MAME: <color=#80ff80>connected</color>  (sent {link.LastSentState}){versions}",
                            $"MAME: <color=#80ff80>연결됨</color>  (보낸 값 {link.LastSentState}){versions}",
                            $"MAME: <color=#80ff80>接続中</color> (送信 {link.LastSentState}){versions}")
                    : Loc.T("MAME: <color=#ff8080>not connected</color> (start MAME with the vrdmx plugin)",
                            "MAME: <color=#ff8080>연결 안 됨</color> (vrdmx 플러그인으로 MAME 실행)",
                            "MAME: <color=#ff8080>未接続</color> (vrdmxプラグインでMAMEを起動)"));
                if (link.PluginNote != "") lines.Add("<color=#ffd060>" + link.PluginNote + "</color>");
            }
            if (screenFeed != null)
                lines.Add(Loc.T("Screen: ", "화면: ", "画面: ") + (screenFeed.Capturing ? "<color=#80ff80>" : "<color=#ff8080>") +
                          screenFeed.Status + "</color>");
            foreach (var src in HudSources) src.AddHudLines(lines, _desktop);
            if (_desktop)
            {
                lines.Add(Loc.T($"{thirdPersonKey}: eye view / outside view", $"{thirdPersonKey}: 눈높이 / 바깥 시점 전환", $"{thirdPersonKey}: 目線 / 外からの視点"));
                lines.Add(Loc.T("F1: settings menu (click with the mouse)", "F1: 설정 메뉴 (마우스로 클릭)", "F1: 設定メニュー (マウスでクリック)"));
                lines.Add(Loc.T("Right-drag: look   Left-hold on a box: press", "오른쪽 드래그: 둘러보기   상자 위 왼쪽 누르기: 센서 누름", "右ドラッグ: 見回す   箱の上で左長押し: センサーを押す"));
                lines.Add(Loc.T("P1  Q W upper  A S lower    P2  E R upper  D F lower",
                                "P1  Q W 위  A S 아래    P2  E R 위  D F 아래",
                                "P1  Q W 上  A S 下    P2  E R 上  D F 下"));
                foreach (var b in Players())
                    lines.Add(Loc.T($"P{b.player}  {Name(b.selectLeftKey)} select left  {Name(b.selectRightKey)} select right  {Name(b.startKey)} start",
                                    $"P{b.player}  {Name(b.selectLeftKey)} 선택 왼쪽  {Name(b.selectRightKey)} 선택 오른쪽  {Name(b.startKey)} 시작",
                                    $"P{b.player}  {Name(b.selectLeftKey)} 左選択  {Name(b.selectRightKey)} 右選択  {Name(b.startKey)} スタート"));
                if (_touch == null) _touch = FindAnyObjectByType<CabinetButtonTouch>();
                if (_touch != null)
                    lines.Add(Loc.T($"{Name(_touch.coinKey)} coin  {Name(_touch.testKey)} test",
                                    $"{Name(_touch.coinKey)} 코인  {Name(_touch.testKey)} 테스트",
                                    $"{Name(_touch.coinKey)} コイン  {Name(_touch.testKey)} テスト"));
            }
            else if (buttons != null)
            {
                lines.Add(Loc.T("Cabinet buttons (1P, 2P, TEST): bring a hand to the button, pull the trigger",
                                "기기 버튼(1P, 2P, TEST): 버튼 근처에 손을 대고 트리거",
                                "筐体ボタン (1P, 2P, TEST): ボタンに手を近づけてトリガー"));
                lines.Add(Loc.T("Hold X: stand in front of the cabinet   B: settings (point, trigger to click)",
                                "X 길게: 기기 앞으로 이동   B: 설정 (가리키고 트리거로 누르기)",
                                "X長押し: 筐体の前へ移動   B: 設定 (指してトリガーで押す)"));
            }
            foreach (var b in Players())
            {
                string B(bool on, string label) => on ? $"<color=#ffd060><b>[{label}]</b></color>" : $" {label} ";
                lines.Add($"P{b.player}  {B(b.SelectLeft, "◀")} {B(b.SelectRight, "▶")} {B(b.StartPressed, "START")}");
            }
            foreach (int p in new[] { 1, 2 })
            {
                string row = $"P{p}  ";
                foreach (var r in new[] { SensorRow.Upper, SensorRow.Lower })
                    foreach (var s in new[] { SensorSide.Left, SensorSide.Right })
                    {
                        var z = rig.Find(p, r, s);
                        bool on = z != null && z.IsPressed;
                        string label = (r == SensorRow.Upper ? "U" : "L") + (s == SensorSide.Left ? "L" : "R");
                        row += on ? $"<color=#ffd060><b>[{label}]</b></color> " : $" {label}  ";
                    }
                lines.Add(row);
            }
            var item = DesktopButton;
            if (item == null) { Show(lines, scale, 0f); return; }
            // drawn like the replay's menu (ReplayMenu): its panel, and its blue button
            var button = ButtonRect;
            var panel = new Rect(button.x - 14f * scale, button.y - 10f * scale, button.width + 28f * scale, button.height + 20f * scale);
            Show(lines, scale, Screen.width - panel.x);
            _buttonStyle ??= new GUIStyle { font = GUI.skin.font, alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.black } };
            _buttonStyle.fontSize = _style.fontSize;
            GUI.DrawTexture(panel, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, new Color(0.04f, 0.06f, 0.09f, 0.92f), 0f, 0f);
            GUI.DrawTexture(button, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, new Color(0.25f, 0.80f, 1f, 1f), 0f, 0f);
            GUI.Label(button, item.Value.label(), _buttonStyle);
        }

        // ---- the button at the top right: watch the recordings, what desktop mode is mostly started for ----

        GUIStyle _buttonStyle;
        PlayMenu _menu;

        /// <summary>What the button does, or null while it is not shown (in VR, in a replay, with the settings menu open).</summary>
        (System.Func<string> label, System.Action click)? DesktopButton
        {
            get
            {
                if (!_desktop || (link != null && link.Replaying)) return null;
                return MenuOpen ? null : PlayMenu.DesktopItem;
            }
        }

        bool MenuOpen
        {
            get
            {
                if (_menu == null) _menu = FindAnyObjectByType<PlayMenu>();
                return _menu != null && _menu.IsOpen;
            }
        }

        /// <summary>Where the button is, in GUI pixels (y down): where the replay's menu comes up.</summary>
        static Rect ButtonRect
        {
            get
            {
                float s = Mathf.Clamp(Screen.height / 1080f, 1f, 2.5f);
                float w = Mathf.Min(370f * s, Screen.width * 0.5f);           // as wide as the replay's menu
                return new Rect(Screen.width - w + 4f * s, 20f * s, w - 28f * s, 34f * s);
            }
        }

        void Show(List<string> lines, float s, float right)
        {
            if (lines.Count == 0 || _textHidden) return;
            var text = new GUIContent(string.Join("\n", lines));
            float pad = 8f * s, max = Screen.width - right - 2f * pad - 20f * s;
            _style.wordWrap = false;
            float w = Mathf.Min(_style.CalcSize(text).x + 2f, max);
            _style.wordWrap = true;
            var r = new Rect(10f * s, 10f * s, w + 2f * pad, _style.CalcHeight(text, w) + 2f * pad);
            GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, new Color(0.02f, 0.03f, 0.05f, 0.55f), 0f, 0f);
            GUI.Label(new Rect(r.x + pad, r.y + pad, w, r.height - 2f * pad), text, _style);
        }
    }
}
