using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering.Universal;

namespace VRDanceManiax
{
    /// <summary>
    /// A camera for watching replays from other angles, shown in the Game view (desktop window) while a replay
    /// runs. It is a separate, non-XR camera drawn over the normal view, so it works with the headset connected
    /// too: the headset keeps its own view and the desktop window shows this one.
    ///
    /// Keys (replay only):
    ///   1-9   preset angles (orbit around the player); moves there smoothly
    ///   Shift+1-9 store the current view in that preset slot (kept in UserSettings/replay-cameras.json; a built app: in its
    ///         settings folder)
    ///   Tab   free camera on/off: hold the right mouse button to look, and while holding it W A S D move,
    ///         Q E down/up, Shift faster; the scroll wheel moves forward/back
    ///   F     first person: the avatar's eyes, turned like the recorded headset (F again: back)
    ///   0     back to the normal view (eye view, or the headset's view)
    /// In preset (orbit) mode: right-drag turns around the player, scroll zooms, Shift+scroll moves the
    /// target up/down.
    /// </summary>
    [DefaultExecutionOrder(2000)]       // after the avatar and everything else has moved this frame
    public class ReplayCamera : MonoBehaviour
    {
        [Serializable]
        public class Preset
        {
            public string name;
            [Tooltip("Around the target: 0 = behind the player (looking at the cabinet), 90 = from the player's right, 180 = from the cabinet side.")]
            public float yaw;
            [Tooltip("Up/down angle: + looks down from above.")]
            public float pitch;
            public float distance;
            [Tooltip("Height of the point the camera looks at (m above the floor).")]
            public float height;
            [Range(15f, 100f)] public float fov = 50f;
            [Tooltip("The point the camera looks at, sideways (x) and toward the cabinet (z) from the target (m).")]
            public float sideX, sideZ;

            public Preset() { }
            public Preset(string n, float y, float p, float d, float h, float f = 50f)
            { name = n; yaw = y; pitch = p; distance = d; height = h; fov = f; }
            public Preset Clone() => (Preset)MemberwiseClone();
        }

        [Serializable] class PresetFile { public List<Preset> presets = new List<Preset>(); }

        public MotionPlayer player;
        [Tooltip("The normal view camera (its look and layers are copied). Empty: Camera.main.")]
        public Camera viewCamera;
        [Tooltip("Optional: hides the avatar's head in the eye view; this camera always shows the whole avatar.")]
        public DesktopTester desktop;

        [Header("Target")]
        [Tooltip("Where the player stands (feet). The cabinet front faces -Z.")]
        public Vector3 standPosition = new Vector3(0f, 0f, -1.25f);
        [Tooltip("Follow the avatar's hips sideways (0 = fixed on the stand position, 1 = fully).")]
        [Range(0f, 1f)] public float followAvatar = 0f;
        [Tooltip("How quickly the camera catches up with the avatar and with a new preset (higher = quicker).")]
        [Range(1f, 20f)] public float smoothing = 6f;

        [Header("Presets (1-9)")]
        public List<Preset> presets = DefaultPresets();

        [Header("Look")]
        [Tooltip("Anti-aliasing of this camera only (the headset view is not affected). Set when the camera is " +
                 "created, at the first replay.")]
        public AntialiasingMode antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;

        [Header("First person (F)")]
        [Tooltip("The avatar's eyes, looking where the real headset looked (the avatar's own head is hidden, as in " +
                 "the headset).")]
        public Key firstPersonKey = Key.F;
        [Range(40f, 110f)] public float firstPersonFov = 80f;
        [Tooltip("Steadies the view against head shake (higher = follows the head more tightly; 30 = almost raw).")]
        [Range(2f, 30f)] public float firstPersonSmoothing = 12f;
        [Tooltip("Eye point shift in the look direction (m): forward a little keeps hair and the face's inside out of view.")]
        [Range(-0.05f, 0.15f)] public float firstPersonForward = 0.03f;

        /// <summary>The player's own shift for one avatar (m), on top of firstPersonForward.</summary>
        [System.Serializable] public class EyeShift { public string avatar; public float forward; }
        [HideInInspector] public List<EyeShift> eyeShifts = new List<EyeShift>();

        /// <summary>That shift for the avatar shown now; forward is positive.</summary>
        public float AvatarEyeShift
        {
            get
            {
                foreach (var e in eyeShifts) if (e.avatar == player.avatarFile) return e.forward;
                return 0f;
            }
            set
            {
                if (value == AvatarEyeShift) return;
                eyeShifts.RemoveAll(e => e.avatar == player.avatarFile);
                if (value != 0f) eyeShifts.Add(new EyeShift { avatar = player.avatarFile, forward = value });
            }
        }

        [Tooltip("Tilts the view down (degrees, against the head) so the hands come into the picture; negative tilts " +
                 "up. In first person the mouse wheel changes it too.")]
        [Range(-30f, 45f)] public float firstPersonPitch = 0f;
        [Tooltip("Turns the view left/right (degrees, against the head); positive is to the right.")]
        [Range(-30f, 30f)] public float firstPersonYaw = 0f;

        [Header("Free camera (Tab)")]
        [Range(0.2f, 5f)] public float moveSpeed = 1.2f;
        [Tooltip("Free camera: how many times faster it gets for every second the keys are held, up to 6 times. 1: always the same speed.")]
        [Range(1f, 4f)] public float moveAcceleration = 1.8f;
        [Range(0.02f, 0.5f)] public float lookSensitivity = 0.15f;

        public bool Showing => _cam != null && _cam.enabled;
        /// <summary>The replay view camera while it shows (ReplayRender films the same view).</summary>
        public Camera Cam => Showing ? _cam : null;
        public bool Free => _free;
        public bool FirstPersonOn => _firstPerson;
        /// <summary>For the HUD: which view is shown.</summary>
        public string ViewName => !Showing ? Loc.T("normal view", "기본 시점", "通常の視点")
            : _firstPerson ? Loc.T("first person", "1인칭", "一人称")
            : _free ? Loc.T("free camera", "자유 시점", "フリーカメラ")
            : $"{_presetIndex + 1}. {(_presetIndex >= 0 && _presetIndex < presets.Count ? presets[_presetIndex].name : "")}";

        Camera _cam;
        bool _wanted = true;          // user chose a replay view (not 0)
        bool _free;
        bool _firstPerson;
        Quaternion _fpRot;
        int _presetIndex;
        Preset _goal, _now;           // orbit: where we head, where we are
        Vector3 _target;              // smoothed look-at point (feet level)
        bool _snap = true;
        float _freeYaw, _freePitch;
        bool _viewCameraWasEnabled;
        bool _hidViewCamera;
        UnityEngine.XR.GameViewRenderMode _mirrorMode;
        bool _mirrorSaved;
        bool _loggedActive;

        static string FilePath => Application.isEditor
            ? Path.GetFullPath(Path.Combine(Application.dataPath, "..", "UserSettings", "replay-cameras.json"))
            : Path.Combine(Application.persistentDataPath, "replay-cameras.json");

        static List<Preset> DefaultPresets() => new List<Preset>
        {
            new Preset("Behind",           0f, 12f, 2.6f, 1.1f),
            new Preset("Back left",      -35f, 12f, 2.4f, 1.1f),
            new Preset("Back right",      35f, 12f, 2.4f, 1.1f),
            new Preset("Left side",      -90f,  6f, 2.1f, 1.0f),
            new Preset("Right side",      90f,  6f, 2.1f, 1.0f),
            new Preset("Front, above",   180f, 35f, 1.2f, 1.2f, 70f),
            new Preset("Top down",         0f, 70f, 3.0f, 0.9f),
            new Preset("Low wide",       -25f, -4f, 3.2f, 0.8f, 60f),
            new Preset("Close, hands",   -20f, 15f, 1.4f, 1.3f),
        };

        void Awake()
        {
            Load();
            if (player == null) player = GetComponent<MotionPlayer>();
            if (desktop == null) desktop = FindAnyObjectByType<DesktopTester>();
            if (desktop != null)
            {
                standPosition = desktop.standPosition;
                if (viewCamera == null) viewCamera = desktop.viewCamera;
            }
        }

        void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var f = JsonUtility.FromJson<PresetFile>(File.ReadAllText(FilePath));
                if (f != null && f.presets != null && f.presets.Count > 0) presets = f.presets;
            }
            catch (Exception e) { Debug.LogWarning("REPLAY camera presets: " + e.Message); }
        }

        void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, JsonUtility.ToJson(new PresetFile { presets = presets }, true));
            }
            catch (Exception e) { Debug.LogWarning("REPLAY camera presets: " + e.Message); }
        }

        void LateUpdate()
        {
            bool active = player != null && player.Active;
            if (!active) { Show(false); _snap = true; _loggedActive = false; return; }
            if (!_loggedActive)
            {
                _loggedActive = true;
                Debug.Log($"REPLAY camera sees the replay (wanted {_wanted}, presets {presets.Count}, view camera {(viewCamera != null ? viewCamera.name : "none")})");
            }

            Keys();
            Show(_wanted);
            if (!Showing) return;

            // during an offline render, the render's own steps, so camera moves come out the same in the video
            float k = 1f - Mathf.Exp(-smoothing * (player.Offline ? player.OfflineDelta : Time.unscaledDeltaTime));
            Vector3 want = standPosition;
            var hips = player.HasRecording && player.avatar != null ? player.avatar.GetBoneTransform(HumanBodyBones.Hips) : null;
            if (hips != null)
            {
                Vector3 h = hips.position; h.y = standPosition.y;
                want = Vector3.Lerp(standPosition, h, followAvatar);
            }
            _target = _snap ? want : Vector3.Lerp(_target, want, k);

            if (_firstPerson && !player.HasRecording) { _firstPerson = false; _now = null; }      // nobody's eyes to look through
            SetFirstPersonLayers(_firstPerson);
            if (_firstPerson) { FirstPerson(); _snap = false; return; }
            if (_free) { FreeMove(); _snap = false; return; }

            if (_goal == null) SelectPreset(Mathf.Clamp(_presetIndex, 0, presets.Count - 1));
            if (_goal == null) return;
            if (_now == null || _snap) _now = _goal.Clone();
            else
            {
                _now.yaw = Mathf.LerpAngle(_now.yaw, _goal.yaw, k);
                _now.pitch = Mathf.Lerp(_now.pitch, _goal.pitch, k);
                _now.distance = Mathf.Lerp(_now.distance, _goal.distance, k);
                _now.height = Mathf.Lerp(_now.height, _goal.height, k);
                _now.fov = Mathf.Lerp(_now.fov, _goal.fov, k);
                _now.sideX = Mathf.Lerp(_now.sideX, _goal.sideX, k);
                _now.sideZ = Mathf.Lerp(_now.sideZ, _goal.sideZ, k);
            }
            _snap = false;

            Vector3 look = _target + new Vector3(_now.sideX, _now.height, _now.sideZ);
            var rot = Quaternion.Euler(_now.pitch, _now.yaw, 0f);
            _cam.transform.SetPositionAndRotation(look + rot * new Vector3(0f, 0f, -_now.distance), rot);
            _cam.fieldOfView = _now.fov;
        }

        void Keys()
        {
            var kb = Typing.Shortcuts;
            var mouse = Mouse.current;
            if (kb == null) return;
            // Shift, not Ctrl: Ctrl+1-9 switch Unity editor windows (Ctrl+1 = Scene view) and take the focus away
            bool ctrl = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed;
            for (int i = 0; i < 9; i++)
            {
                var key = Key.Digit1 + i;
                var pad = Key.Numpad1 + i;
                if (!kb[key].wasPressedThisFrame && !kb[pad].wasPressedThisFrame) continue;
                if (ctrl) StorePreset(i);
                else ShowAngle(i);
                Debug.Log($"REPLAY camera key {i + 1}{(ctrl ? " (store)" : "")} -> {ViewName}");
            }
            if (kb.digit0Key.wasPressedThisFrame || kb.numpad0Key.wasPressedThisFrame) { _wanted = false; _firstPerson = false; }
            if (firstPersonKey != Key.None && kb[firstPersonKey].wasPressedThisFrame) ToggleFirstPerson();
            if (kb.tabKey.wasPressedThisFrame) ToggleFree();

            // orbit tweaks: right-drag turns, scroll zooms, Shift+scroll moves the target
            if (_free || _firstPerson || _goal == null || mouse == null || !Showing || ReplayMenu.MouseOver) return;
            if (mouse.rightButton.isPressed)
            {
                Vector2 d = mouse.delta.ReadValue() * lookSensitivity;
                _goal.yaw += d.x; _goal.pitch = Mathf.Clamp(_goal.pitch - d.y, Mathf.Min(_goal.pitch, -30f), Mathf.Max(_goal.pitch, 85f));
                if (_now != null) { _now.yaw = _goal.yaw; _now.pitch = _goal.pitch; }
            }
            float s = mouse.scroll.ReadValue().y;
            if (Mathf.Abs(s) > 0.01f)
            {
                float step = Mathf.Sign(s);
                if (kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed)
                    _goal.height = Mathf.Clamp(_goal.height + step * 0.05f, Mathf.Min(_goal.height, 0f), Mathf.Max(_goal.height, 2.5f));
                else
                    _goal.distance = Mathf.Clamp(_goal.distance * (step > 0 ? 0.9f : 1.1f), 0.4f, 8f);
            }
        }

        /// <summary>Shows preset angle i (0-8).</summary>
        public void ShowAngle(int i)
        {
            if (i < 0 || i >= presets.Count) return;
            _wanted = true; _free = false; _firstPerson = false;
            SelectPreset(i);
        }

        /// <summary>The angle shown (0-8), or -1 in another view.</summary>
        public int Angle => Showing && !_free && !_firstPerson ? _presetIndex : -1;

        public void ToggleFirstPerson()
        {
            if (!player.HasRecording) return;
            _wanted = true;
            _firstPerson = !_firstPerson;
            _snap = true;
            if (!_firstPerson) _now = null;     // back to the angle / free camera it came from
            Debug.Log("REPLAY camera F -> " + ViewName);
        }

        public void ToggleFree()
        {
            _wanted = true;
            _firstPerson = false;
            _free = !_free;
            _flying = Vector3.zero;
            _flyingFor = 0f;
            if (_free && _cam != null)
            {
                var e = _cam.transform.eulerAngles;
                _freeYaw = e.y; _freePitch = e.x > 180f ? e.x - 360f : e.x;
            }
            else if (!_free) _now = null;    // back to the orbit: jump to the preset
            Debug.Log("REPLAY camera Tab -> " + (_free ? "free" : "angles"));
        }

        void SelectPreset(int i)
        {
            if (i < 0 || i >= presets.Count) return;
            _presetIndex = i;
            _goal = presets[i].Clone();      // tweaking with the mouse does not change the stored preset
        }

        /// <summary>Shift+number: keeps the current view in that slot, exactly where the camera is. It is kept as an orbit, so the
        /// mouse still turns it: around the point ahead of the camera that is nearest to the player.</summary>
        void StorePreset(int i)
        {
            if (_cam == null || !Showing) return;
            Vector3 fwd = _cam.transform.forward;
            float pitch = -Mathf.Asin(Mathf.Clamp(fwd.y, -1f, 1f)) * Mathf.Rad2Deg;
            float yaw = Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg;
            // the look-at point: where the view line passes closest above the target, 0.5 to 8 m ahead
            Vector3 p = _cam.transform.position;
            Vector3 flat = new Vector3(_target.x - p.x, 0f, _target.z - p.z);
            Vector3 flatFwd = new Vector3(fwd.x, 0f, fwd.z);
            float along = flatFwd.sqrMagnitude > 1e-4f ? Vector3.Dot(flat, flatFwd.normalized) / flatFwd.magnitude : 0f;
            float dist = Mathf.Max(0.5f, along);
            if (flatFwd.sqrMagnitude <= 1e-4f) dist = Mathf.Max(0.5f, p.y - _target.y - 0.5f);   // straight down
            dist = Mathf.Min(dist, 8f);
            Vector3 look = p + fwd * dist - _target;
            var preset = new Preset(i < presets.Count ? presets[i].name : $"View {i + 1}", yaw, pitch, dist, look.y, _cam.fieldOfView)
                         { sideX = look.x, sideZ = look.z };
            while (presets.Count <= i) presets.Add(preset.Clone());
            presets[i] = preset;
            Save();
            _free = false;
            SelectPreset(i);
            _now = _goal.Clone();
            Debug.Log($"REPLAY camera: stored view {i + 1} ({FilePath})");
        }

        /// <summary>At the avatar's eyes, turned like the recorded headset (smoothed a little).</summary>
        void FirstPerson()
        {
            var log = player.Log;
            if (log == null || log.Frames.Count == 0) return;
            int i = log.IndexAt(player.CurrentTime);
            int j = Mathf.Min(i + 1, log.Frames.Count - 1);
            var a = log.Frames[i]; var b = log.Frames[j];
            float u = j == i || b.time <= a.time ? 0f : (float)((player.CurrentTime - a.time) / (b.time - a.time));
            Quaternion head = Quaternion.Slerp(a.head.rot, b.head.rot, u);
            Vector3 eyes = Vector3.Lerp(a.head.pos, b.head.pos, u);
            if (player.HasAvatarPose && EyePoint(out var avatarEyes)) eyes = avatarEyes;

            float dt = player.Offline ? player.OfflineDelta : Time.unscaledDeltaTime;
            float k = 1f - Mathf.Exp(-firstPersonSmoothing * dt);
            _fpRot = _snap ? head : Quaternion.Slerp(_fpRot, head, k);

            // the wheel tilts the view (not during a render: its frames step on their own)
            var mouse = Mouse.current;
            if (!player.Offline && mouse != null && !ReplayMenu.MouseOver)
            {
                float wheel = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(wheel) > 0.01f)
                    firstPersonPitch = Mathf.Clamp(firstPersonPitch - Mathf.Sign(wheel) * 2f, -30f, 45f);
            }
            // tilt against the head: yaw about the head's up, then pitch about its right (positive x looks down)
            Quaternion look = _fpRot * Quaternion.Euler(0f, firstPersonYaw, 0f) * Quaternion.Euler(firstPersonPitch, 0f, 0f);
            _cam.transform.SetPositionAndRotation(eyes + look * Vector3.forward * (firstPersonForward + AvatarEyeShift), look);
            _cam.fieldOfView = firstPersonFov;
        }

        bool EyePoint(out Vector3 eyes)
        {
            eyes = default;
            var av = player.avatar;
            if (av == null) return false;
            var l = av.GetBoneTransform(HumanBodyBones.LeftEye);
            var r = av.GetBoneTransform(HumanBodyBones.RightEye);
            var head = av.GetBoneTransform(HumanBodyBones.Head);
            if (head != null && VrmFile.Viewpoint(av, out var view)) { eyes = head.TransformPoint(view); return true; }
            if (l != null && r != null)
            {
                eyes = (l.position + r.position) * 0.5f;
                if (head != null) eyes = head.TransformPoint(TrackerBody.EyesFromHead(head.InverseTransformPoint(eyes)));
                return true;
            }
            if (head == null) return false;
            eyes = head.position + av.transform.rotation * new Vector3(0f, 0.07f, 0.08f) * av.transform.lossyScale.y;
            return true;
        }

        bool _fpLayers;

        /// <summary>First person: the VRM's headless first-person copy instead of the full avatar.</summary>
        void SetFirstPersonLayers(bool on)
        {
            if (_cam == null || on == _fpLayers) return;
            _fpLayers = on;
            int fpOnly = 1 << VRM.VRMFirstPerson.FIRSTPERSON_ONLY_LAYER;
            int tpOnly = 1 << VRM.VRMFirstPerson.THIRDPERSON_ONLY_LAYER;
            _cam.cullingMask = on ? (_cam.cullingMask | fpOnly) & ~tpOnly : (_cam.cullingMask | tpOnly) & ~fpOnly;
        }

        void FreeMove()
        {
            var kb = Typing.Shortcuts;
            var mouse = Mouse.current;
            float dt = player.Offline ? player.OfflineDelta : Time.unscaledDeltaTime;
            var t = _cam.transform;
            if (ReplayMenu.MouseOver) mouse = null;
            bool look = mouse != null && mouse.rightButton.isPressed;
            if (look)
            {
                Vector2 d = mouse.delta.ReadValue() * lookSensitivity;
                _freeYaw += d.x;
                _freePitch = Mathf.Clamp(_freePitch - d.y, -89f, 89f);
            }
            t.rotation = Quaternion.Euler(_freePitch, _freeYaw, 0f);
            Vector3 keys = Vector3.zero;             // x: right, y: up in the room, z: forward
            if (look && kb != null)
            {
                if (kb.wKey.isPressed) keys.z += 1f;
                if (kb.sKey.isPressed) keys.z -= 1f;
                if (kb.dKey.isPressed) keys.x += 1f;
                if (kb.aKey.isPressed) keys.x -= 1f;
                if (kb.eKey.isPressed) keys.y += 1f;
                if (kb.qKey.isPressed) keys.y -= 1f;
            }
            bool fast = kb != null && (kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed);
            Vector3 go = Fly(keys, moveSpeed * (fast ? 3f : 1f), dt);
            t.position += t.right * go.x + Vector3.up * go.y + t.forward * go.z;
            float wheel = mouse != null ? mouse.scroll.ReadValue().y : 0f;
            if (Mathf.Abs(wheel) > 0.01f) t.position += t.forward * (Mathf.Sign(wheel) * 4f * moveSpeed * (fast ? 3f : 1f) * dt);
        }

        Vector3 _flying;                             // the free camera's speed now (m/s), as in keys
        float _flyingFor;                            // how long keys have been held (s)

        /// <summary>How far to go in this frame. As in Unity's Scene view: it sets off and stops softly, and gets faster the
        /// longer the keys are held.</summary>
        Vector3 Fly(Vector3 keys, float speed, float dt)
        {
            bool held = keys != Vector3.zero;
            _flyingFor = held ? _flyingFor + dt : 0f;
            Vector3 want = keys.normalized * (speed * Mathf.Min(Mathf.Pow(moveAcceleration, _flyingFor), 6f));
            _flying = Vector3.Lerp(want, _flying, Mathf.Exp(-10f * dt));
            if (!held && _flying.sqrMagnitude < 1e-6f) _flying = Vector3.zero;
            return _flying * dt;
        }

        /// <summary>True while the free camera is steered with the keyboard (W A S D Q E would otherwise press
        /// sensors in desktop mode).</summary>
        public bool UsesKeys => Showing && _free && Mouse.current != null && Mouse.current.rightButton.isPressed;

        void Show(bool on)
        {
            if (on && _cam == null) Create();
            if (_cam == null) return;
            // the camera is kept between replays, and the graphics quality may have been changed since the last one
            if (on) _cam.GetUniversalAdditionalCameraData().renderPostProcessing = GraphicsQuality.PostProcessing;
            if (_cam.enabled != on)
            {
                if (on)
                {
                    // start where the normal view is, so the first preset glides in from there
                    var src = viewCamera != null ? viewCamera : Camera.main;
                    if (src != null) _cam.transform.SetPositionAndRotation(src.transform.position, src.transform.rotation);
                    _snap = true;
                }
                _cam.enabled = on;
                var listener = _cam.GetComponent<AudioListener>();
                if (listener != null) listener.enabled = false;
                // with a headset, Unity copies the headset's picture into the Game view after every camera has
                // drawn, which would cover this one: turn that mirror off while this camera shows
                if (on) { _mirrorMode = UnityEngine.XR.XRSettings.gameViewRenderMode; UnityEngine.XR.XRSettings.gameViewRenderMode = UnityEngine.XR.GameViewRenderMode.None; }
                else if (_mirrorSaved) UnityEngine.XR.XRSettings.gameViewRenderMode = _mirrorMode;
                _mirrorSaved = on;
                Debug.Log($"REPLAY camera {(on ? "on: " + ViewName : "off")} (desktop mode {(desktop != null && desktop.IsDesktopMode)}, mirror was {_mirrorMode})");
            }
            // desktop mode: the normal camera is not seen under this one, so do not render it twice.
            // With a headset it keeps rendering for the headset.
            bool hide = on && desktop != null && desktop.IsDesktopMode && viewCamera != null;
            if (hide != _hidViewCamera)
            {
                if (hide) { _viewCameraWasEnabled = viewCamera.enabled; viewCamera.enabled = false; }
                else if (viewCamera != null) viewCamera.enabled = _viewCameraWasEnabled;
                _hidViewCamera = hide;
            }
        }

        void Create()
        {
            if (viewCamera == null) viewCamera = Camera.main;
            var go = new GameObject("Replay View Camera");
            _cam = go.AddComponent<Camera>();
            if (viewCamera != null)
            {
                _cam.CopyFrom(viewCamera);
                var srcData = viewCamera.GetComponent<UniversalAdditionalCameraData>();
                var dstData = _cam.GetUniversalAdditionalCameraData();
                if (srcData != null && dstData != null)
                {
                    dstData.renderShadows = srcData.renderShadows;
                }
                if (dstData != null)
                {
                    // replay only (the headset keeps its own setting): smooths thin edges such as the frame tubes
                    dstData.antialiasing = antialiasing;
                    dstData.antialiasingQuality = AntialiasingQuality.High;
                }
                _cam.depth = viewCamera.depth + 10f;
            }
            _cam.stereoTargetEye = StereoTargetEyeMask.None;    // the desktop window only, never the headset
            _cam.nearClipPlane = 0.03f;
            _cam.targetTexture = null;
            // the whole avatar: the VRM's third-person layer on, its headless first-person copy off
            int fpOnly = 1 << VRM.VRMFirstPerson.FIRSTPERSON_ONLY_LAYER;
            int tpOnly = 1 << VRM.VRMFirstPerson.THIRDPERSON_ONLY_LAYER;
            _cam.cullingMask = (_cam.cullingMask | tpOnly) & ~fpOnly;
            _cam.enabled = false;
        }

        void OnDisable() => Show(false);

        void OnDestroy() { if (_cam != null) Destroy(_cam.gameObject); }
    }
}
