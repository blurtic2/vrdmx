using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;

namespace VRDanceManiax
{
    /// <summary>
    /// Records a play session so it can be rendered again later (at 4K, from any camera): every frame it writes
    /// the rig, headset and controller poses, the avatar's pose, the inputs sent to MAME and the cabinet lamps
    /// that changed, together with MAME's frame number. The game's screen and sound go to game.mp4 next to it
    /// (GameVideoWriter); the frames carry MAME's frame numbers, so log and video match by themselves.
    ///
    /// Start / stop: hold the left stick pressed in, or press F9 (desktop).
    /// Output: Recordings/&lt;date_time&gt;/motion.vdmx (binary, format below), game.mp4 and info.json.
    ///
    /// motion.vdmx, little-endian (BinaryWriter):
    ///   header: "VDMX", int version (1), int boneCount, boneCount x int HumanBodyBones id
    ///   per frame: byte 'F', double seconds since start, int Unity frame, int MAME frame (-1 = unknown),
    ///     4 poses (XR origin, head, left controller, right controller): world position 3f + rotation 4f,
    ///     byte avatar (0/1); if 1: root world position 3f, rotation 4f, lossy scale 3f, hips local position 3f,
    ///       then each listed bone's local rotation 4f (identity if the avatar lacks it),
    ///     int input bits sent to MAME (see MameLink),
    ///     ushort changed lamp count, then per lamp: string name, int value (every lamp in the first frame),
    ///   version 2 adds, per frame (for recordings with a finished avatar pose, in that pose's own space; empty
    ///   otherwise):
    ///     byte raw root (0/1); if 1: the avatar's raw root: position 3f, rotation 4f, scale 3f
    ///       (its space -> scene: avatar root world pose * inverse of this),
    ///     ushort device count, then per device: byte kind (0 headset, 1 controller,
    ///       2 tracker, 3-5 the same as raw local poses), string serial, position 3f, rotation 4f.
    ///   version 3 adds, per frame: ushort expression clip count (0 = none heard), then per clip: string name
    ///     (blend shape name, e.g. "Blink"), float value.
    ///   version 4 adds, per frame: how far the grip and trigger are pressed (0 to 1), 4f: left grip, left trigger,
    ///     right grip, right trigger (the replay bends the hands' fingers with them).
    /// </summary>
    [DefaultExecutionOrder(1000)]       // after everything that moves the rig, the avatar and the lamps
    public class MotionRecorder : MonoBehaviour
    {
        public MameLink link;
        public Transform xrOrigin;
        public Transform head;
        public Transform leftController;
        public Transform rightController;
        [Tooltip("The avatar (optional).")]
        public Animator avatar;

        [Header("Start / stop")]
        public InputActionProperty toggleAction = new InputActionProperty(
            // left stick click, by usage: OpenXR's Touch controllers name the control thumbstickClicked, with
            // Primary2DAxisClick as its usage, not as a name
            new InputAction("Record", InputActionType.Button, "<XRController>{LeftHand}/{Primary2DAxisClick}"));
        [Range(0.5f, 3f)] public float holdSeconds = 1f;
        public Key toggleKey = Key.F9;

        [Header("Files")]
        [Tooltip("Where recordings go. Empty: a Recordings folder next to the Unity project folder.")]
        public string folder = "";
        [Tooltip("Record the game's screen and sound ourselves (game.mp4, 640x480, about 36 MB a minute). Nothing else is " +
                 "needed.")]
        public bool recordGame = true;
        [Tooltip("The cabinet screen's picture source, for Record Game. Found in the scene when left empty.")]
        public MameScreen gameScreen;
        public bool Recording { get; private set; }
        public float Seconds => Recording ? (float)(Time.realtimeSinceStartupAsDouble - _t0) : 0f;
        public string CurrentFolder { get; private set; }
        public float HoldProgress { get; private set; }
        public int FrameCount { get; private set; }

        BinaryWriter _w;
        double _t0;
        float _holdStart = -1f;
        bool _firedThisHold;
        readonly List<HumanBodyBones> _bones = new List<HumanBodyBones>();
        readonly Dictionary<string, int> _lastLamps = new Dictionary<string, int>();
        readonly List<(byte kind, string serial, Vector3 pos, Quaternion rot)> _devices =
            new List<(byte, string, Vector3, Quaternion)>();
        readonly List<(string name, float value)> _expression = new List<(string, float)>();
        int _firstMameFrame = -1;

        /// <summary>The game video, for the HUD: "" / "waiting" / "recording" / an error.</summary>
        public string GameVideoState => !recordGame || !Recording ? "" : _gameProblem ?? _gameVideo?.Error ??
            (_gameVideo != null && _gameVideo.Written > 0 ? "recording" : Seconds < 3f ? "waiting" : NoPicture);

        static string NoPicture => Loc.T("no picture from MAME", "MAME에서 화면이 안 옴", "MAMEから画面が来ません");

        // extra paths for the same button, in case the usage binding the scene saved does not resolve
        static readonly string[] FallbackPaths =
        {
            "<XRController>{LeftHand}/thumbstickClicked",
            "<XRController>{LeftHand}/joystickClicked",
            "<XRController>{LeftHand}/primary2DAxisClick",
        };
        string _boundControls;

        void Awake()
        {
            // the recording state inside the headset (the desktop HUD is not seen there)
            if (GetComponent<RecordIndicator>() == null) gameObject.AddComponent<RecordIndicator>();
        }

        void OnEnable()
        {
            var a = toggleAction.action;
            if (toggleAction.reference == null && a != null)
            {
                a.Disable();
                foreach (var p in FallbackPaths)
                {
                    bool has = false;
                    foreach (var b in a.bindings) if (b.path == p) { has = true; break; }
                    if (!has) a.AddBinding(p);
                }
                a.Enable();
            }
        }

        /// <summary>Logs which controls the start/stop button is bound to whenever that changes (devices come
        /// and go), so a button that does nothing can be told apart from one that is not found.</summary>
        void LogBinding()
        {
            var a = toggleAction.action;
            if (a == null) return;
            var sb = new StringBuilder();
            foreach (var c in a.controls) sb.Append(c.path).Append(' ');
            string s = sb.Length == 0 ? "(none)" : sb.ToString().Trim();
            if (s == _boundControls) return;
            _boundControls = s;
            var devs = new StringBuilder();
            foreach (var d in InputSystem.devices)
                if (d is UnityEngine.InputSystem.XR.XRController) devs.Append(d.layout).Append(' ').Append(d.usages.Count > 0 ? d.usages[0].ToString() : "-").Append("; ");
            Debug.Log($"RECORD button bound to: {s} | XR controllers: {devs}");
        }
        void OnDisable()
        {
            if (toggleAction.reference == null) toggleAction.action?.Disable();
            if (Recording) StopRecording();
        }

        void Update()
        {
            if (Recording && recordGame) OpenGameVideo();
            var kb = Typing.Shortcuts;
            if (kb != null && kb[toggleKey].wasPressedThisFrame) Toggle();

            LogBinding();
            bool held = toggleAction.action != null && toggleAction.action.IsPressed();
            if (!held) { _holdStart = -1f; _firedThisHold = false; HoldProgress = 0f; return; }
            if (_holdStart < 0f)
            {
                _holdStart = Time.unscaledTime;
                Debug.Log("RECORD button pressed (" + toggleAction.action.activeControl?.path + "), hold " + holdSeconds + " s");
            }
            HoldProgress = _firedThisHold ? 0f : Mathf.Clamp01((Time.unscaledTime - _holdStart) / holdSeconds);
            if (!_firedThisHold && HoldProgress >= 1f) { _firedThisHold = true; Toggle(); }
        }

        public void Toggle()
        {
            if (Recording) StopRecording(); else StartRecording();
        }

        public void StartRecording()
        {
            if (Recording || SavingVideo) return;
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string root = string.IsNullOrEmpty(folder) ? MotionLog.Root : folder;
            CurrentFolder = Path.Combine(root, stamp);
            Directory.CreateDirectory(CurrentFolder);

            _bones.Clear();
            if (avatar != null && avatar.isHuman)
                foreach (HumanBodyBones b in Enum.GetValues(typeof(HumanBodyBones)))
                    if (b != HumanBodyBones.LastBone && avatar.GetBoneTransform(b) != null) _bones.Add(b);

            _w = new BinaryWriter(new BufferedStream(File.Create(Path.Combine(CurrentFolder, "motion.vdmx")), 1 << 16));
            _w.Write(Encoding.ASCII.GetBytes("VDMX"));
            _w.Write(4);
            _w.Write(_bones.Count);
            foreach (var b in _bones) _w.Write((int)b);

            _lastLamps.Clear();
            _firstMameFrame = -1;
            FrameCount = 0;
            if (recordGame) StartGameVideo();
            _t0 = Time.realtimeSinceStartupAsDouble;
            Recording = true;
            Debug.Log("RECORD start " + CurrentFolder);
        }

        public void StopRecording()
        {
            if (!Recording) return;
            Recording = false;
            if (_soundAsked && link != null) link.StopSound();
            _w.Flush();
            _w.Dispose();
            _w = null;
            Debug.Log($"RECORD stop {CurrentFolder} ({FrameCount} frames)");
            if (isActiveAndEnabled) StartCoroutine(Finish(CurrentFolder, FrameCount));
            else { CloseGameVideo(); WriteInfo(CurrentFolder, FrameCount); }
        }

        // ---- the game's screen and sound (game.mp4) ----

        public const string GameVideoName = "game.mp4";
        GameVideoWriter _gameVideo;
        string _gameProblem;
        bool _soundAsked;

        /// <summary>True while the game video of the recording that just ended is being finished.</summary>
        public bool SavingVideo { get; private set; }

        void StartGameVideo()
        {
            _gameVideo = null; _gameProblem = null; _soundAsked = false;
            if (gameScreen == null) gameScreen = FindAnyObjectByType<MameScreen>();
            if (link == null || !link.Connected)
                _gameProblem = Loc.T("MAME not connected", "MAME 연결 안 됨", "MAME未接続");
            else if (!link.PluginHas("sound") || !link.PluginHas("pixels") || gameScreen == null)
                _gameProblem = Loc.T("needs the vrdmx plugin ", "vrdmx 플러그인 필요: ", "vrdmxプラグインが必要: ") + MameLink.ExpectedPluginVersion;
            else
            {
                _soundAsked = true;
                link.StartSound();
            }
            if (_gameProblem != null) Debug.LogWarning("RECORD no game video: " + _gameProblem);
        }

        /// <summary>Starts the video once MAME has told from which frame on the sound runs.</summary>
        void OpenGameVideo()
        {
            if (_gameVideo != null || _gameProblem != null || !_soundAsked) return;
            if (link.SoundStartFrame < 0)
            {
                _gameProblem = link.RecordingError ?? (Seconds > 3f ? Loc.T("MAME did not answer", "MAME이 응답하지 않음", "MAMEが応答しません") : null);
                return;
            }
            _gameVideo = new GameVideoWriter(Path.Combine(CurrentFolder, GameVideoName), link.SoundStartTime, link.SoundPath);
            gameScreen.FrameTap = _gameVideo.Add;
        }

        /// <summary>Ends the video and waits for its file.</summary>
        void CloseGameVideo()
        {
            if (gameScreen != null && _gameVideo != null) gameScreen.FrameTap = null;
            if (_gameVideo != null) _gameVideo.Dispose();
            ReportGameVideo();
        }

        void ReportGameVideo()
        {
            if (_gameVideo != null)
            {
                string text = $"RECORD game video: {_gameVideo.Written} frames, {_gameVideo.Dropped} dropped, {_gameVideo.FrameMs:F2} ms each";
                if (_gameVideo.Error == null && _gameVideo.Written == 0) _gameProblem = NoPicture;
                if (_gameProblem != null) Debug.LogError(text + ", " + _gameProblem);
                else if (_gameVideo.Error != null) Debug.LogError(text + ", " + _gameVideo.Error); else Debug.Log(text);
            }
            // the plugin's own file, now inside the video (only ever the one name it writes)
            string wav = _soundAsked && link != null ? link.SoundPath : null;
            try { if (wav != null && Path.GetFileName(wav) == "sound.wav") File.Delete(wav); } catch { }
            _soundAsked = false;
        }

        IEnumerator Finish(string dir, int frames)
        {
            if (_gameVideo != null)
            {
                SavingVideo = true;
                // the sound file is complete once MAME has answered the stop
                float until = Time.realtimeSinceStartup + 1f;
                while (link != null && link.Connected && link.SoundStopFrame < 0 && Time.realtimeSinceStartup < until) yield return null;
                gameScreen.FrameTap = null;
                _gameVideo.Stop();
                until = Time.realtimeSinceStartup + 10f;
                while (!_gameVideo.Done && Time.realtimeSinceStartup < until) yield return null;
                ReportGameVideo();
                WriteInfo(dir, frames);
                SavingVideo = false;
            }
            else
            {
                // MAME answers the stop on its next frame: give it a moment
                yield return new WaitForSecondsRealtime(1f);
                WriteInfo(dir, frames);
            }
        }

        void WriteInfo(string dir, int frames)
        {
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append($"  \"version\": 1,\n");
            sb.Append($"  \"frames\": {frames},\n");
            sb.Append($"  \"firstMameFrame\": {_firstMameFrame},\n");
            // our own video: MAME frame gameVideoFrames[i] is shown at gameVideoTimes[i] seconds (about one a second)
            bool game = _gameVideo != null && _gameVideo.Written > 0 && _gameVideo.Error == null;
            sb.Append($"  \"gameVideo\": {Json(game ? GameVideoName : null)},\n");
            var times = game ? _gameVideo.Times : new List<(int frame, double time)>();
            sb.Append($"  \"gameVideoFrames\": [{string.Join(", ", times.ConvertAll(x => x.frame.ToString()))}],\n");
            sb.Append($"  \"gameVideoTimes\": [{string.Join(", ", times.ConvertAll(x => x.time.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)))}],\n");
            sb.Append($"  \"gameVideoError\": {Json(_gameProblem ?? _gameVideo?.Error)},\n");
            // the live Cabinet Height while playing; a replay starts from it (MotionPlayer)
            var lift = FindAnyObjectByType<CabinetLift>();
            float cabinetHeight = lift != null ? lift.height : 0f;
            sb.Append($"  \"cabinetHeight\": {cabinetHeight.ToString(System.Globalization.CultureInfo.InvariantCulture)},\n");
            // the judgment columns as played with, for showing them in a replay
            var rig = FindAnyObjectByType<SensorRig>();
            if (rig != null) sb.Append($"  \"zoneThickness\": {rig.columnThickness.ToString(System.Globalization.CultureInfo.InvariantCulture)},\n");
            sb.Append($"  \"bones\": {_bones.Count}\n");
            sb.Append("}\n");
            File.WriteAllText(Path.Combine(dir, "info.json"), sb.ToString());
        }

        void LateUpdate()
        {
            if (!Recording) return;
            int mame = link != null ? link.MameFrame : -1;
            if (_firstMameFrame < 0) _firstMameFrame = mame;

            _w.Write((byte)'F');
            _w.Write(Time.realtimeSinceStartupAsDouble - _t0);
            _w.Write(Time.frameCount);
            _w.Write(mame);
            WritePose(xrOrigin); WritePose(head); WritePose(leftController); WritePose(rightController);

            bool hasAvatar = avatar != null && avatar.gameObject.activeInHierarchy;
            _w.Write((byte)(hasAvatar ? 1 : 0));
            if (hasAvatar)
            {
                var root = avatar.transform;
                WriteVec(root.position); WriteQuat(root.rotation); WriteVec(root.lossyScale);
                var hips = avatar.GetBoneTransform(HumanBodyBones.Hips);
                WriteVec(hips != null ? hips.localPosition : Vector3.zero);
                foreach (var b in _bones)
                {
                    var t = avatar.GetBoneTransform(b);
                    var q = t != null ? t.localRotation : Quaternion.identity;
                    WriteQuat(q);
                }
            }

            _w.Write(link != null ? link.LastSentState : 0);

            // lamps: only the ones that changed (all of them in the first frame)
            var changed = new List<KeyValuePair<string, int>>();
            if (link != null)
                foreach (var kv in link.Lamps)
                    if (!_lastLamps.TryGetValue(kv.Key, out int old) || old != kv.Value) changed.Add(kv);
            _w.Write((ushort)changed.Count);
            foreach (var kv in changed) { _w.Write(kv.Key); _w.Write(kv.Value); _lastLamps[kv.Key] = kv.Value; }

            // version 2: the avatar's raw root and the device poses
            _devices.Clear(); _expression.Clear();
            bool hasRoot = false;
            Vector3 rp = Vector3.zero, rs = Vector3.one;
            var rr = Quaternion.identity;
            if (hasRoot)
            {
                _w.Write((byte)1); WriteVec(rp); WriteQuat(rr); WriteVec(rs);
            }
            else _w.Write((byte)0);
            _w.Write((ushort)_devices.Count);
            foreach (var d in _devices) { _w.Write(d.kind); _w.Write(d.serial); WriteVec(d.pos); WriteQuat(d.rot); }

            // version 3: the avatar's expression (blink, mouth, emotions)
            _w.Write((ushort)_expression.Count);
            foreach (var (name, value) in _expression) { _w.Write(name); _w.Write(value); }

            // version 4: grip and trigger
            FingerCurl.ReadController(true, out float lg, out float lt);
            FingerCurl.ReadController(false, out float rg, out float rt);
            _w.Write(lg); _w.Write(lt); _w.Write(rg); _w.Write(rt);

            FrameCount++;
        }

        static string Json(string s) =>
            s == null ? "null" : "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        void WritePose(Transform t)
        {
            WriteVec(t != null ? t.position : Vector3.zero);
            WriteQuat(t != null ? t.rotation : Quaternion.identity);
        }

        void WriteVec(Vector3 v) { _w.Write(v.x); _w.Write(v.y); _w.Write(v.z); }
        void WriteQuat(Quaternion q) { _w.Write(q.x); _w.Write(q.y); _w.Write(q.z); _w.Write(q.w); }
    }
}
