using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Video;

namespace VRDanceManiax
{
    /// <summary>
    /// Replays a recording made by MotionRecorder: the avatar (posed from the recorded headset and controllers, see
    /// TrackerBody), the hand markers and the cabinet lamps follow the motion log, and the cabinet screen plays the
    /// video of that session (with its sound). ReplayRender steps it frame by frame for the final video.
    /// The desktop window shows the replay through ReplayCamera (preset angles 1-9, Tab free camera, 0 the
    /// normal view); the headset keeps its own view.
    ///
    /// While replaying, the live parts are switched off (recorder, MAME's picture, controller tracking) and nothing is sent to MAME; they come back when the replay ends.
    ///
    /// Keys: F7 replay on/off (opens the newest recording, or Recording Folder), Space play/pause,
    /// Left/Right 1 s back/forward (with Shift 5 s), comma/period 1 frame back/forward, Home to the start,
    /// Page Up / Page Down the previous (older) / next (newer) recording.
    ///
    /// Video and log are lined up by MAME's frame numbers, which are in both.
    /// </summary>
    [DefaultExecutionOrder(30)]          // lamps are set before CabinetLamps (150) reads them
    public class MotionPlayer : MonoBehaviour
    {
        public MameLink link;
        public Animator avatar;
        public Transform leftController;
        public Transform rightController;
        [Tooltip("The cabinet screen, for the recorded video.")]
        public Renderer screen;
        [Tooltip("Switched off while replaying (live input, capture and recording), back on afterwards.")]
        public Behaviour[] liveOnly = new Behaviour[0];

        [Header("Recording")]
        [Tooltip("Recording folder to replay. Empty: the newest one in the Recordings folder.")]
        public string recordingFolder = "";
        [Range(0f, 4f)] public float speed = 1f;
        [Tooltip("Shift of the video against the motion log (s), on top of the automatic sync. + plays the video later.")]
        public float videoOffset = 0f;
        public bool playVideo = true;
        [Tooltip("While the video plays, the motion follows the video's clock (no drift after seeking). Off: both " +
                 "run on their own clocks and the video is corrected when it drifts more than 0.5 s.")]
        public bool followVideoClock = true;
        [Tooltip("Volume of the recorded game sound.")]
        [Range(0f, 1f)] public float volume = 1f;
        public enum HandDisplay { Off, Hands, HandsAndArms }
        [Tooltip("Your real hands during a replay, in blue, where the controllers were (raised with the cabinet): " +
                 "Hands = the hands alone, HandsAndArms = the arms as you saw them while playing. For the session only, " +
                 "not kept per recording.")]
        public HandDisplay handDisplay = HandDisplay.Off;
        [Tooltip("Off: the avatar is hidden during the replay (e.g. to see only your own hands and arms). For the " +
                 "session only, not kept per recording.")]
        public bool showAvatar = true;
        [Tooltip("A name for the open recording (e.g. the song, or \"natural MR calibration\"), shown next to its " +
                 "folder name in the replay. Kept per recording in view.json; type it here while the replay is open.")]
        public string recordingAlias = "";

        [Tooltip("Moves the cabinet. The scene's CabinetLift (live Cabinet Height) when left empty.")]
        public CabinetLift lift;

        [Header("Head (replay only)")]
        [Tooltip("Raises the avatar's face by this many degrees (minus lowers it), for a recording where the headset sat " +
                 "tilted. Kept per recording in view.json.")]
        [Range(-30f, 30f)] public float headPitch = 0f;

        [Header("Body (replay only)")]
        [Tooltip("How the body is worked out from the recorded devices. Kept per recording in view.json.")]
        public TrackerBodySolver.Settings trackerBodySettings = new TrackerBodySolver.Settings();
        public readonly TrackerBody trackerBody = new TrackerBody();
        [Tooltip("Show the app's avatars even when there is one of your own, to see what others see.")]
        public bool useDefaultAvatar = false;
        [Tooltip("Show this .vrm from the Avatars folder (at the top of the repository) instead, e.g. MyAvatar.vrm. Empty: " +
                 "your own avatar in the scene, else the one that comes with the app. Kept per recording in view.json; a recording opened for the first time takes the one used last. " +
                 "Set it in the replay menu.")]
        public string avatarFile = "";

        [Header("Cabinet (replay only)")]
        [Tooltip("The lights the game turns on. Kept per recording in view.json, apart from the setting for playing.")]
        public bool cabinetLights = true;
        [Tooltip("Show the judgment columns, lit while the sensor was pressed. Kept per recording in view.json, apart from " +
                 "the setting for playing.")]
        public bool showZones = false;

        [Header("Keys")]
        public Key toggleKey = Key.F7;

        public bool Active { get; private set; }
        /// <summary>A recording is open. Active without one: nothing to replay, only the cabinet to look at.</summary>
        public bool HasRecording => Active && _log != null;
        /// <summary>Why the replay is open without a recording ("" with one).</summary>
        public string EmptyReason { get; private set; } = "";
        public bool Playing { get; private set; }
        public double Time01 => _log == null || _log.Duration <= 0 ? 0 : _t / _log.Duration;
        public double CurrentTime => _t;
        public MotionLog Log => _log;
        public int CurrentIndex => _index;
        /// <summary>True when this frame's replay set the avatar's pose.</summary>
        public bool HasAvatarPose { get; private set; }
        /// <summary>This replay works the whole body out from the headset and controllers alone.</summary>
        public bool Guessing { get; private set; }
        public string Status { get; private set; } = "";
        public string VideoStatus { get; private set; } = "";
        public bool VideoMissing { get; private set; }
        public string SyncStatus { get; private set; } = "";

        /// <summary>The body comes from the recorded devices.</summary>
        public bool OwnBody => true;

        MotionLog _log;
        double _t;
        int _index = -1;
        Info _info;
        VideoPlayer _video;
        AudioSource _audio;
        RenderTexture _videoTex;
        string _videoError;
        bool _seeking;
        int _resyncs;
        float _nextResyncCheck;

        /// <summary>What went wrong with the video, with the state of its playback ("" while there is no error).</summary>
        public string VideoDebug
        {
            get
            {
                if (_video == null || !_video.enabled || _videoError == null) return "";
                string a = _audio == null ? "no AudioSource"
                    : $"audio tracks {_video.audioTrackCount}, on {_video.IsAudioTrackEnabled(0)}, source playing {_audio.isPlaying}, vol {_audio.volume:F1}";
                return $"error: {_videoError}  (prepared {_video.isPrepared}, playing {_video.isPlaying}, video {_video.time:F2}s / want {VideoTime:F2}s, " +
                       $"{a}, resyncs {_resyncs})";
            }
        }
        readonly Dictionary<Behaviour, bool> _wasEnabled = new Dictionary<Behaviour, bool>();

        [Serializable] class Info
        {
            public string gameVideo; public int[] gameVideoFrames; public double[] gameVideoTimes;    // our own video (MotionRecorder)
            public bool HasGameTimes => gameVideoFrames != null && gameVideoTimes != null && gameVideoFrames.Length > 1 && gameVideoFrames.Length == gameVideoTimes.Length;
            public float cabinetHeight;          // the live Cabinet Height while recording (0 in older recordings)
            public float zoneThickness;          // the judgment columns while recording (0 in older recordings)
        }

        /// <summary>Video time = videoAnchor + (log time - logAnchor) * rate (+ videoOffset).</summary>
        [Serializable] class SyncInfo
        {
            public double logAnchor, videoAnchor, rate = 1;
        }

        SyncInfo _sync;

        /// <summary>Per-recording look of the replay (view.json in the recording folder).</summary>
        [Serializable] class ViewInfo
        {
            public string alias = "";
            public float headPitch;
            public TrackerBodySolver.Settings trackerBody = new TrackerBodySolver.Settings();
            public bool headsetOnly;             // trackerBody was tuned for a replay from the headset and controllers alone
            public bool hasAvatar;               // false: saved before recordings kept their avatar
            public string avatar = "";           // the chosen one (see AvatarFile), "" for the player's own
            public string bodyOf = "";           // the avatar trackerBody is for
            public List<OtherBody> otherBodies = new List<OtherBody>();       // the settings for the avatars shown before
            public bool cabinetLights = true, showZones;
        }

        [Serializable] class OtherBody { public string avatar; public TrackerBodySolver.Settings body; }

        /// <summary>Floor height under the replayed player (the recorded rig's floor), this frame.</summary>
        public float Floor { get; private set; }

        string _savedView;                       // view.json as last read or written
        float _viewChangedAt = -1f;
        VRM.VRMBlendShapeProxy _proxy;

        void Awake()
        {
            if (GetComponent<ReplayCamera>() == null) gameObject.AddComponent<ReplayCamera>();   // angles / free camera
            _springs = GetComponent<ReplaySprings>();
            if (_springs == null) _springs = gameObject.AddComponent<ReplaySprings>();           // hair and skirt
            if (GetComponent<ReplayRender>() == null) gameObject.AddComponent<ReplayRender>();   // offline video (F11)
            if (GetComponent<CabinetIsolate>() == null) gameObject.AddComponent<CabinetIsolate>(); // front shots (H)
            if (GetComponent<ReplayMenu>() == null) gameObject.AddComponent<ReplayMenu>();       // the menu (F1)
        }

        void Update()
        {
            var kb = Typing.Shortcuts;
            if (kb != null && kb[toggleKey].wasPressedThisFrame)
            {
                // the built app shows replays on the monitor only (VRDMX (desktop).bat starts it without the headset)
                if (Active) Exit(); else if (Application.isEditor || !XRState.Running) Enter();
            }
            DesktopTester.ReplayMoving = Active && (Playing || !VideoReady || AvatarLoading || LiftSearching);
            if (!Active) { HideIdleAvatar(); return; }

            if (_log == null)
            {
                if (kb != null && kb.pageUpKey.wasPressedThisFrame) SwitchRecording(-1);
                else if (kb != null && kb.pageDownKey.wasPressedThisFrame) SwitchRecording(1);
                return;
            }

            if (!Offline && kb != null)       // a render in progress owns the timeline
            {
                if (kb.spaceKey.wasPressedThisFrame) SetPlaying(!Playing);
                if (kb.homeKey.wasPressedThisFrame) Seek(0);
                if (kb.pageUpKey.wasPressedThisFrame) { SwitchRecording(-1); return; }
                if (kb.pageDownKey.wasPressedThisFrame) { SwitchRecording(1); return; }
                double jump = kb.shiftKey.isPressed ? 5 : 1;     // Shift: 5 s
                if (kb.leftArrowKey.wasPressedThisFrame) Seek(_t - jump);
                if (kb.rightArrowKey.wasPressedThisFrame) Seek(_t + jump);
                if (kb.commaKey.wasPressedThisFrame) StepFrame(-1);
                if (kb.periodKey.wasPressedThisFrame) StepFrame(1);
            }

            if (Playing)
            {
                // while the video plays, its clock leads: wherever a seek lands in the video, the motion follows it,
                // so the two cannot drift apart. Otherwise our own clock (deltaTime). An offline render is paused here and steps the time itself.
                if (followVideoClock && VideoRunning && VideoLanded()) _t = LogTimeOfVideo(_video.time - videoOffset);
                else _t += Time.deltaTime * speed;
                if (_t >= _log.Duration) { _t = _log.Duration; SetPlaying(false); }
            }
            UpdateLamps();
        }

        // After a seek the player can report its old time for a moment (seen when it had played to its end, which ended the
        // replay again at once): its clock counts again when it is near the motion, or after a second at the latest.
        float _landBy;

        bool VideoLanded()
        {
            if (_landBy > 0f && Time.unscaledTime < _landBy && Math.Abs(_video.time - VideoTime) > 0.7) return false;
            _landBy = 0f;
            return true;
        }

        bool VideoRunning => _video != null && _video.enabled && _video.isPrepared && _video.isPlaying && !_seeking;

        // log time <-> video time. Without sync data the two start together.
        double LogAnchor => _sync != null ? _sync.logAnchor : 0;
        double VideoAnchor => _sync != null ? _sync.videoAnchor : 0;
        double Rate => _sync != null && _sync.rate > 0 ? _sync.rate : 1;
        double VideoTimeOfLog(double logTime) => VideoAnchor + (logTime - LogAnchor) * Rate;
        double LogTimeOfVideo(double videoTime) => LogAnchor + (videoTime - VideoAnchor) / Rate;

        void LateUpdate()
        {
            if (!Active) return;
            SetHandMarkers(false);                          // the hands come with the arm model (SetPlayerArms)
            if (_lamps != null) _lamps.ReplayLights = cabinetLights;
            if (_rig != null) _rig.replayBoxes = showZones;
            if (_log == null) { HideIdleAvatar(); SetAvatarShown(false); return; }
            ApplyLift();
            _springs.BeforePose();
            ApplyPose();
            SetPlayerArms(handDisplay != HandDisplay.Off, handDisplay == HandDisplay.Hands);
            trackerBody.Applied = OwnBody && ApplyTrackerBody();
            ApplyAvatarFingers();
            SetAvatarShown(showAvatar);
            SyncVideo();
        }

        ReplaySprings _springs;

        /// <summary>Counts the jumps in time.</summary>
        public int Seeks { get; private set; }

        /// <summary>Poses the avatar as at log time t, within a frame whose own pose is set afterwards. Without the arms'
        /// smoothing, which takes most of the time (13 poses for one). False: no pose.</summary>
        public bool PoseAt(double t)
        {
            double now = _t;
            float smoothing = trackerBodySettings.handSmoothing;
            _t = t;
            trackerBodySettings.handSmoothing = 0f;
            trackerBody.exact = true;
            trackerBodySettings.headPitch = headPitch;
            trackerBody.guess = Guessing || _log.Raised > 0f;
            ApplyPose();
            bool own = OwnBody && avatar != null && (HasAvatarPose || Guessing) &&
                       trackerBody.Apply(_log, avatar, t, Floor, trackerBodySettings);
            trackerBodySettings.handSmoothing = smoothing;
            trackerBody.exact = false;
            _t = now;
            return own || HasAvatarPose;
        }

        // ---- cabinet lift (per recording) ----

        static string ViewPath(string folder) => Path.Combine(folder, "view.json");

        /// <summary>Reads the recording's view.json.</summary>
        void LoadView(string folder)
        {
            headPitch = 0f;
            recordingAlias = "";
            cabinetLights = true;
            showZones = false;
            _otherBodies.Clear();
            bool pinned = false;
            trackerBodySettings = DefaultBody();
            _liftKey = null;
            LiftFound = true;
            try
            {
                if (File.Exists(ViewPath(folder)))
                {
                    string json = File.ReadAllText(ViewPath(folder));
                    var v = JsonUtility.FromJson<ViewInfo>(json);
                    recordingAlias = v.alias ?? "";
                    cabinetLights = v.cabinetLights;
                    showZones = v.showZones;
                    pinned = v.hasAvatar;
                    _otherBodies.AddRange(v.otherBodies);
                    Rename(v);
                    if (v.hasAvatar && v.bodyOf != _shown)
                    {
                        // each avatar has its own body settings: these belong to another one
                        if (v.trackerBody != null) _otherBodies.Add(new OtherBody { avatar = v.bodyOf, body = v.trackerBody });
                        v.trackerBody = _otherBodies.Find(o => o.avatar == _shown)?.body;
                        _otherBodies.RemoveAll(o => o.avatar == _shown);
                    }
                    if (!json.Contains("\"trackerBody\"")) { }      // only a name was given
                    else if (Guessing && !v.headsetOnly) { }      // tuned for a body from trackers and another avatar
                    else if (v.trackerBody != null && v.trackerBody.version >= TrackerBodySolver.Settings.Version) trackerBodySettings = v.trackerBody;
                    else if (v.trackerBody != null) { trackerBodySettings.cabinetLift = v.trackerBody.cabinetLift; trackerBodySettings.autoLift = false; trackerBodySettings.smoothing = v.trackerBody.smoothing; }
                    // saved before Auto Lift existed, and the height was never touched
                    if (Guessing && !json.Contains("\"autoLift\"") && trackerBodySettings.cabinetLift == 0f) trackerBodySettings.autoLift = true;
                    headPitch = Mathf.Clamp(v.headPitch, -30f, 30f);
                }
            }
            catch (Exception e) { Debug.LogWarning("REPLAY view.json: " + e.Message); }
            trackerBodySettings.version = TrackerBodySolver.Settings.Version;
            _savedView = pinned ? CurrentViewJson() : null;          // opened for the first time: keeps its avatar from now on
            _viewChangedAt = -1f;
        }

        /// <summary>Saved when the arm model was the only avatar of the app: it had no name then.</summary>
        static void Rename(ViewInfo v)
        {
            if (v.bodyOf == "") v.bodyOf = AvatarFile.ArmModel;
            foreach (var o in v.otherBodies) if (o.avatar == "") o.avatar = AvatarFile.ArmModel;
        }

        /// <summary>The body settings a recording without view.json gets.</summary>
        public TrackerBodySolver.Settings DefaultBody()
        {
            var s = Guessing ? DefaultAvatar.BodySettings() : new TrackerBodySolver.Settings { autoLift = true };
            s.version = TrackerBodySolver.Settings.Version;
            return s;
        }

        /// <summary>Puts the body settings and the head's tilt back to their defaults.</summary>
        public void ResetBody()
        {
            trackerBodySettings = DefaultBody();
            headPitch = 0f;
            _liftKey = null;
        }

        /// <summary>Gives the open recording a name ("" takes it away), saved at once.</summary>
        public void Rename(string name)
        {
            if (!HasRecording || name == recordingAlias) return;
            recordingAlias = name;
            if (!(_log.HasRecordedPose && Guessing)) { SaveView(); return; }
            // The rest of this recording's view.json belongs to a pose this app does not show: only the name changes.
            try
            {
                string path = ViewPath(_folder), entry = JsonUtility.ToJson(new NameOnly { alias = name });     // {"alias":"..."}
                entry = entry.Substring(1, entry.Length - 2);
                string json = File.Exists(path) ? File.ReadAllText(path) : "{}";
                var old = new System.Text.RegularExpressions.Regex("\"alias\"\\s*:\\s*\"(?:[^\"\\\\]|\\\\.)*\"");
                if (old.IsMatch(json)) json = old.Replace(json, _ => entry, 1);
                else
                {
                    int at = json.IndexOf('{') + 1;
                    json = json.Substring(0, at) + entry + (json.Substring(at).Trim() == "}" ? "" : ",") + json.Substring(at);
                }
                File.WriteAllText(path, json);
            }
            catch (Exception e) { Debug.LogWarning("REPLAY view.json: " + e.Message); }
        }

        [Serializable] class NameOnly { public string alias; }

        /// <summary>The name given to a recording (view.json), "" without one.</summary>
        public static string AliasOf(string folder)
        {
            try { return File.Exists(ViewPath(folder)) ? JsonUtility.FromJson<ViewInfo>(File.ReadAllText(ViewPath(folder))).alias ?? "" : ""; }
            catch { return ""; }
        }

        string CurrentViewJson()
        {
            var v = new ViewInfo
            {
                alias = recordingAlias ?? "", headPitch = headPitch, trackerBody = trackerBodySettings, headsetOnly = Guessing,
                hasAvatar = true, avatar = avatarFile ?? "", bodyOf = _shown, otherBodies = _otherBodies,
                cabinetLights = cabinetLights, showZones = showZones,
            };
            return JsonUtility.ToJson(v, true);
        }

        void SaveView()
        {
            if (_folder == null || _log == null || _log.HasRecordedPose && Guessing) return;   // the default avatar over a recording with a pose: just looking
            string json = CurrentViewJson();
            if (json == _savedView) return;
            try
            {
                File.WriteAllText(ViewPath(_folder), json);
                _savedView = json;
            }
            catch (Exception e) { Debug.LogWarning("REPLAY view.json: " + e.Message); }
        }

        void ApplyLift()
        {
            // the one CabinetLift in the scene also holds the live Cabinet Height setting
            if (lift == null) lift = FindAnyObjectByType<CabinetLift>();     // (no ??: Unity objects fake null)
            if (lift == null) lift = gameObject.AddComponent<CabinetLift>();
            // the height the session was played at, plus this recording's replay tuning
            float up = trackerBodySettings.cabinetLift;
            lift.ReplayHeight = PlayedHeight + up;
            // the hand markers are where the hands really were; they go up with the cabinet, so they meet the
            // sensors as they did while playing (the lift is there for the avatar's shorter reach, not for them)
            _markerLift = up;
            // save once the values have rested for a moment (dragging a slider writes only at the end)
            if (Time.unscaledTime < _nextViewCheck) return;
            _nextViewCheck = Time.unscaledTime + 0.25f;
            if (CurrentViewJson() != _savedView)
            {
                if (_viewChangedAt < 0f) _viewChangedAt = Time.unscaledTime;
                else if (Time.unscaledTime - _viewChangedAt > 0.75f) { SaveView(); _viewChangedAt = -1f; }
            }
            else _viewChangedAt = -1f;
        }

        float _nextViewCheck;

        // ---- entering and leaving ----

        static string RecordingsRoot => MotionLog.Root;

        /// <summary>Every recording folder (with a motion log), oldest first: folders are named by date and time.</summary>
        public static List<string> AllRecordings()
        {
            var list = new List<string>();
            if (!Directory.Exists(RecordingsRoot)) return list;
            foreach (var d in Directory.GetDirectories(RecordingsRoot))
                if (File.Exists(Path.Combine(d, "motion.vdmx"))) list.Add(d);
            list.Sort((a, b) => string.CompareOrdinal(Path.GetFileName(a), Path.GetFileName(b)));
            return list;
        }

        /// <summary>Opens the previous (-1, older) or next (+1, newer) recording.</summary>
        public void SwitchRecording(int d)
        {
            var all = AllRecordings();
            if (all.Count == 0) return;
            int i = _folder != null ? all.FindIndex(f => string.Equals(Path.GetFullPath(f), Path.GetFullPath(_folder),
                                                                      StringComparison.OrdinalIgnoreCase)) : -1;
            int next = i < 0 ? all.Count - 1 : Mathf.Clamp(i + d, 0, all.Count - 1);
            if (next == i) return;
            Open(all[next]);
        }

        /// <summary>Opens this recording instead of the open one.</summary>
        public void Open(string folder)
        {
            DeleteProblem = "";
            Exit();
            Enter(folder);
        }

        /// <summary>Only what the recorder made: a folder of the recordings' own.</summary>
        public bool CanDelete => HasRecording && !Offline && Directory.Exists(_folder) && AllRecordings().Exists(f => Same(f, _folder));

        /// <summary>What came of the last delete, when it went wrong ("" otherwise).</summary>
        public string DeleteProblem { get; private set; } = "";

        /// <summary>Sends the open recording's whole folder to the recycle bin and opens the one before it (or after it;
        /// only the cabinet stays when it was the last).</summary>
        public void DeleteRecording()
        {
            if (!CanDelete) return;
            string gone = _folder;
            var all = AllRecordings();
            int i = all.FindIndex(f => Same(f, gone));
            DeleteProblem = "";
            Exit();                                 // writes its settings a last time and lets go of the video
            if (all.Count > 1) Enter(all[i > 0 ? i - 1 : 1]);
            else EnterEmpty(null, Loc.T("There are no recordings yet.", "아직 녹화가 없습니다.", "録画はまだありません。"));
            StartCoroutine(Bin(gone));
        }

        System.Collections.IEnumerator Bin(string folder)
        {
            // the video player lets go of its file a moment later
            float until = Time.unscaledTime + 5f;
            do yield return new WaitForSecondsRealtime(0.2f);
            while (RecycleBin.InUse(folder) && Time.unscaledTime < until);
            if (!RecycleBin.InUse(folder) && RecycleBin.Send(folder)) Debug.Log("REPLAY sent to the recycle bin: " + folder);
            else
            {
                DeleteProblem = Loc.T($"Could not delete {Path.GetFileName(folder)}. One of its files may be open in another program.",
                                      $"{Path.GetFileName(folder)} 녹화를 지우지 못했습니다. 다른 프로그램에서 파일이 열려 있을 수 있습니다.",
                                      $"{Path.GetFileName(folder)} を削除できませんでした。ほかのプログラムでファイルが開かれている可能性があります。");
                Debug.LogWarning("REPLAY not deleted: " + folder);
            }
            if (HasRecording) ShowPosition();
        }

        static bool Same(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

        void ShowPosition()
        {
            var all = AllRecordings();
            int pos = all.FindIndex(f => Same(f, _folder));
            Status = Path.GetFileName(_folder) + (pos >= 0 ? $" ({pos + 1}/{all.Count})" : "");
        }

        string _folder;

        public void Enter() => Enter(null);

        public void Enter(string folderOverride)
        {
            string folder = folderOverride
                ?? (string.IsNullOrEmpty(recordingFolder) ? MotionLog.Latest(RecordingsRoot) : recordingFolder);
            _log = null;
            if (folder == null) { EnterEmpty(null, Loc.T("There are no recordings yet.", "아직 녹화가 없습니다.", "録画はまだありません。")); return; }
            MotionLog log;
            try { log = MotionLog.Load(folder); }
            catch (Exception e) { EnterEmpty(folder, Loc.T("Cannot read the recording: ", "녹화를 읽을 수 없습니다: ", "録画を読めません: ") + e.Message); return; }
            if (log.Frames.Count == 0) { EnterEmpty(folder, Loc.T("The recording is empty.", "빈 녹화입니다.", "空の録画です。")); return; }
            _log = log;
            EmptyReason = "";

            _info = ReadInfo(folder);
            _sync = GameVideoSync();
            PickAvatarFile(folder);
            ChooseAvatar();
            LoadView(folder);
            if (_rig == null) _rig = FindAnyObjectByType<SensorRig>();
            if (_lamps == null) _lamps = FindAnyObjectByType<CabinetLamps>();
            if (_rig != null) _rig.replayThickness = _info.zoneThickness > 0f ? _info.zoneThickness : (float?)null;
            SyncStatus = _sync == null ? "" : Loc.T("by MAME's frame numbers", "MAME 프레임 번호로 맞춤", "MAMEのフレーム番号で同期");
            StopLive();

            Active = true;
            _index = -1;
            _t = 0;
            _folder = folder;
            ShowPosition();
            SetupVideo(folder);
            UpdateLamps();
            SetPlaying(true);                        // (once the avatar is there)
            if (GetComponent<ReplayCamera>() == null) gameObject.AddComponent<ReplayCamera>();   // angles / free camera
            Debug.Log($"REPLAY enter {folder} (camera {(GetComponent<ReplayCamera>() != null ? "attached" : "missing")})");
        }

        /// <summary>From here on nothing comes from the controllers or MAME.</summary>
        void StopLive()
        {
            _wasEnabled.Clear();
            foreach (var b in liveOnly)
                if (b != null) { _wasEnabled[b] = b.enabled; b.enabled = false; }
            if (link != null) { link.ReplayLamps.Clear(); link.Replaying = true; }
        }

        /// <summary>The replay without a recording: the cabinet alone, at its normal height and with some lights on, for the
        /// camera and the cabinet's settings. folder: the one that could not be opened, or null when there is none.</summary>
        void EnterEmpty(string folder, string reason)
        {
            _log = null;
            _info = new Info();
            _sync = null;
            _folder = folder;
            _index = -1;
            _t = 0;
            EmptyReason = Status = reason;
            VideoStatus = "";
            VideoMissing = false;
            headPitch = 0f;
            recordingAlias = "";
            cabinetLights = true;
            showZones = false;
            if (_rig == null) _rig = FindAnyObjectByType<SensorRig>();
            if (_lamps == null) _lamps = FindAnyObjectByType<CabinetLamps>();
            if (lift == null) lift = FindAnyObjectByType<CabinetLift>();
            if (lift != null) lift.ReplayHeight = 0f;
            if (_rig != null) _rig.ShowRecorded(0);
            StopLive();
            if (link != null && _lamps != null)
            {
                foreach (var spot in _lamps.spots) link.ReplayLamps[spot.output] = 1;
                foreach (var lamp in _lamps.ioLamps)
                    link.ReplayLamps[(lamp.band == CabinetLamps.Band.Upper ? "blue io " : "red io ") + lamp.io] = 1;
            }
            if (screen != null)
            {
                var game = FindAnyObjectByType<MameScreen>(FindObjectsInactive.Include);
                var mat = screen.material;                  // no picture: the last one of the game would stay
                mat.mainTexture = null;
                mat.SetColor("_BaseColor", game != null ? game.noSignalColor : Color.black);
            }
            Active = true;
            Debug.Log("REPLAY enter without a recording: " + reason);
        }

        public void Exit()
        {
            if (!Active) return;
            EndOffline();
            SaveView();
            if (lift != null) lift.ReplayHeight = null;    // live play: the cabinet at the live setting
            if (_lamps != null) _lamps.ReplayLights = null;
            if (_rig != null) _rig.EndReplay();
            _playWhenReady = false;
            Active = false;
            Playing = false;
            SyncStatus = "";
            if (_video != null) { _video.Stop(); _video.enabled = false; }
            if (link != null) { link.Replaying = false; link.ReplayLamps.Clear(); }
            foreach (var kv in _wasEnabled) if (kv.Key != null) kv.Key.enabled = kv.Value;
            _wasEnabled.Clear();
            RestoreAvatar();
            RestoreHandMarkers();
            SetPlayerArms(false, false);
            SetAvatarShown(true);
            Status = "";
            VideoStatus = "";
        }

        void OnDisable() => Exit();

        // ---- the avatar to show ----

        Animator _defaultAvatar;                 // the arm model: made when first needed, kept for the next replay
        Animator _fileAvatar;                    // read from _fileName, kept too
        string _fileName = "";
        Animator _standIn;                       // the one of these two shown now
        Animator _ownAvatar;                     // the player's own, put back on Exit, when another one stands in for it
        bool _replaced;                          // another one stands in for it, or none while a file is read
        bool _fileLoading, _fileFailed;          // _fileFailed: avatarFile cannot be used
        bool _builtInFailed;                     // nor the default avatar's
        string _problem = "";
        string _shown = "";                      // whose body settings are in use: see AvatarFile, or OwnName
        readonly List<OtherBody> _otherBodies = new List<OtherBody>();
        bool _playWhenReady;
        CabinetLamps _lamps;

        const string OwnName = "*own";

        /// <summary>What is going on with the chosen .vrm ("" when all is well).</summary>
        public string AvatarStatus { get; private set; } = "";

        /// <summary>The player's own avatar in the scene, or null.</summary>
        public Animator OwnAvatar
        {
            get
            {
                var own = _replaced ? _ownAvatar : avatar;
                return own != null && !useDefaultAvatar ? own : null;
            }
        }

        /// <summary>What to show when nothing else was chosen or can be used.</summary>
        string Usual => OwnAvatar != null ? "" : _builtInFailed ? AvatarFile.ArmModel : AvatarFile.BuiltIn;

        /// <summary>What to show: the chosen avatar, or the usual one when that cannot be used.</summary>
        string Target => _fileFailed || string.IsNullOrEmpty(avatarFile) || avatarFile == AvatarFile.BuiltIn && _builtInFailed
            ? Usual : avatarFile;

        static bool IsFile(string name) => name != "" && name != AvatarFile.ArmModel;
        bool FileReady => _fileAvatar != null && _fileName == Target;
        bool Waiting => IsFile(Target) && !FileReady;

        /// <summary>The chosen .vrm is still being read.</summary>
        public bool AvatarLoading => HasRecording && Waiting;

        /// <summary>Shows a .vrm from the Avatars folder (or AvatarFile's names; "": the usual avatar), in the open replay too.</summary>
        public void UseAvatarFile(string fileName)
        {
            avatarFile = string.IsNullOrEmpty(fileName) ? Usual : fileName;
            _fileFailed = false;
            AvatarStatus = _problem = "";
            if (HasRecording) ShowChosen();
        }

        /// <summary>Opening a recording: its own avatar, or the one used last when it has none yet.</summary>
        void PickAvatarFile(string folder)
        {
            ViewInfo v = null;
            try { if (File.Exists(ViewPath(folder))) v = JsonUtility.FromJson<ViewInfo>(File.ReadAllText(ViewPath(folder))); }
            catch { }                                // LoadView tells
            bool failed = _fileFailed;
            _fileFailed = false;
            if (v != null && v.hasAvatar)
            {
                avatarFile = v.avatar ?? "";
                if (avatarFile == "" && OwnAvatar == null) avatarFile = AvatarFile.ArmModel;      // see Rename
            }
            else if (failed || !AvatarFile.Exists(avatarFile)) avatarFile = Usual;
            AvatarStatus = _problem = "";
            StartReading();
        }

        /// <summary>Changes the open replay to the chosen avatar; the one shown stays until the file is read.</summary>
        void ShowChosen()
        {
            StartReading();
            if (Waiting) return;
            SaveView();
            RestoreAvatar();
            ChooseAvatar();
            LoadView(_folder);
            if (_playWhenReady) { _playWhenReady = false; SetPlaying(true); }
        }

        void StartReading()
        {
            if (!Waiting || _fileLoading) return;    // (a file being read: ReadAvatarFile looks again when it is done)
            string name = Target;
            if (AvatarFile.Exists(name)) { ReadAvatarFile(name); return; }
            string shown = AvatarFile.FileName(name);
            Failed(name, Loc.T($"{shown} is not in the Avatars folder.", $"{shown} 파일이 Avatars 폴더에 없습니다.", $"{shown} がAvatarsフォルダーにありません。"));
            StartReading();                          // the usual one instead
        }

        void Failed(string name, string problem)
        {
            if (name == AvatarFile.BuiltIn) _builtInFailed = true; else _fileFailed = true;
            AvatarStatus = _problem = problem;
        }

        async void ReadAvatarFile(string name)
        {
            string title = AvatarFile.Label(name);
            _fileLoading = true;
            if (_problem == "") AvatarStatus = Loc.T($"Reading {title}...", $"{title} 읽는 중...", $"{title} を読み込み中...");
            Animator got = null;
            string problem = "";
            try { got = await AvatarFile.Load(name); }
            catch (Exception e)
            {
                Debug.LogWarning($"AVATAR cannot read {name}: {e}");
                problem = Loc.T($"Cannot use {title}: ", $"{title} 파일을 쓸 수 없습니다: ", $"{title} は使えません: ") + e.Message;
            }
            _fileLoading = false;
            if (this == null) { if (got != null) Destroy(got.gameObject); return; }      // play ended meanwhile
            if (got != null) got.gameObject.SetActive(false);
            if (name != Target)
            {
                if (got != null) Destroy(got.gameObject);                                // another one was picked meanwhile
                AvatarStatus = _problem;
                if (Waiting && HasRecording) ShowChosen();
                return;
            }
            if (got == null) Failed(name, problem); else AvatarStatus = _problem;
            var old = _fileAvatar;
            if (got != null)
            {
                Debug.Log("AVATAR read " + name);
                _fileAvatar = got;
                _fileName = name;
            }
            if (HasRecording) ShowChosen();
            if (got != null && old != null) Destroy(old.gameObject);
        }

        /// <summary>The player's own avatar, the chosen .vrm, or the arm model. None while the .vrm is still being read.</summary>
        void ChooseAvatar()
        {
            PickBody();
            StandUp(Guessing);
        }

        /// <summary>The cabinet's height the replay goes by: as recorded, less what StandUp made up for.</summary>
        float PlayedHeight => _info.cabinetHeight + _log.Raised;

        /// <summary>
        /// Played with the cabinet lowered, sitting for example: shown as if played standing at a cabinet of normal height.
        /// Head and hands go up by as much as the cabinet was down, so they meet the sensors as they did. Without this the
        /// avatar, which always stands when its legs are guessed, shrinks to the seated eye height and its arms get too
        /// short. Only for a guessed body: with trackers the feet are where they really were, and the body can sit.
        /// A raised cabinet stays (bringing a tall player down would shrink the avatar). True when something moved.
        /// </summary>
        bool StandUp(bool guessed)
        {
            if (_log == null || !_log.Raise(guessed ? Mathf.Max(0f, -_info.cabinetHeight) : 0f)) return false;
            _liftKey = null;                         // look for the cabinet lift again
            return true;
        }

        void PickBody()
        {
            _proxy = null;
            Guessing = true;
            bool wait = Waiting;
            _standIn = FileReady ? _fileAvatar : null;
            _shown = Target;
            if (_standIn == null && !wait)
            {
                if (_shown == "") { _shown = OwnName; avatar.gameObject.SetActive(true); return; }
                if (_defaultAvatar == null) _defaultAvatar = DefaultAvatar.Create();
                _standIn = _defaultAvatar;
                if (_standIn == null) return;
            }
            _ownAvatar = avatar;
            if (_ownAvatar != null) _ownAvatar.gameObject.SetActive(false);
            _replaced = true;
            avatar = _standIn;
            Guessing = true;
            if (avatar != null) avatar.gameObject.SetActive(true);
        }

        void RestoreAvatar()
        {
            if (_replaced)
            {
                if (_standIn != null) _standIn.gameObject.SetActive(false);
                avatar = _ownAvatar;
                if (_ownAvatar != null) _ownAvatar.gameObject.SetActive(true);
            }
            _replaced = false;
            _ownAvatar = null;
            _standIn = null;
            _proxy = null;
        }

        /// <summary>Outside a replay nothing moves the player's own avatar: it would stand there with its arms out. (From
        /// the first Update on, so the scripts that prepare it in Start have seen it.)</summary>
        void HideIdleAvatar()
        {
            if (avatar == null || !avatar.gameObject.activeSelf) return;
            avatar.gameObject.SetActive(false);
        }

        static Info ReadInfo(string folder)
        {
            try
            {
                string p = Path.Combine(folder, "info.json");
                return File.Exists(p) ? JsonUtility.FromJson<Info>(File.ReadAllText(p)) : new Info();
            }
            catch { return new Info(); }
        }

        // ---- timeline ----

        public void SetPlaying(bool play)
        {
            if (AvatarLoading && avatar == null) { _playWhenReady = play; return; }     // nobody there yet: starts when the avatar is read
            if (play && !Playing && _log != null && _t >= _log.Duration - 0.05) Seek(0);      // at the end: from the start again
            Playing = play && _log != null;
            if (_video != null && _video.isPrepared) { if (Playing) _video.Play(); else _video.Pause(); }
        }

        public void Seek(double t)
        {
            if (_log == null) return;
            _t = Math.Max(0, Math.Min(_log.Duration, t));
            Seeks++;
            _index = -1;                            // lamps rebuilt from the start
            UpdateLamps();
            SeekVideo();
        }

        /// <summary>One game frame back or forward: to the next log frame with a different MAME frame number (the
        /// log itself is written at Unity's frame rate, often far above the game's 60). Without MAME frame numbers:
        /// 1/60 s.</summary>
        public void StepFrame(int d)
        {
            if (_log == null) return;
            SetPlaying(false);
            var frames = _log.Frames;
            int i = _log.IndexAt(_t);
            int mame = frames[i].mameFrame;
            if (mame < 0) { Seek(_t + d / 60.0); return; }
            int j = i;
            if (d > 0)
            {
                while (j < frames.Count - 1 && frames[j].mameFrame == mame) j++;
            }
            else
            {
                while (j > 0 && frames[j].mameFrame == mame) j--;            // last frame of the previous game frame
                int prev = frames[j].mameFrame;
                while (j > 0 && frames[j - 1].mameFrame == prev) j--;        // ... and its first
            }
            Seek(frames[j].time);
        }

        void UpdateLamps()
        {
            if (!HasRecording || link == null) return;
            int i = _log.IndexAt(_t);
            if (i == _index) return;
            if (i > _index && _index >= 0)
            {
                // forward: apply just the changes in between (a render step can pass several log frames)
                for (int k = _index + 1; k <= i; k++)
                {
                    var ch = _log.Frames[k].lampChanges;
                    if (ch != null) foreach (var kv in ch) link.ReplayLamps[kv.Key] = kv.Value;
                }
            }
            else _log.LampsAt(i, link.ReplayLamps);
            _index = i;
            if (_rig != null) _rig.ShowRecorded(_log.Frames[i].input);
        }

        // ---- pose ----

        void ApplyPose() => ApplyPose(_t);

        /// <summary>The hand markers as recorded at log time logTime (and the avatar, when its pose was recorded).</summary>
        void ApplyPose(double logTime)
        {
            int i = _log.IndexAt(logTime);
            int j = Mathf.Min(i + 1, _log.Frames.Count - 1);
            var a = _log.Frames[i];
            var b = _log.Frames[j];
            float k = j == i || b.time <= a.time ? 0f : (float)((logTime - a.time) / (b.time - a.time));

            SetPose(leftController, a.left, b.left, k, _markerLift);
            SetPose(rightController, a.right, b.right, k, _markerLift);
            if (_replayHead != null) SetPose(_replayHead, a.head, b.head, k, _markerLift);

            _leftFingers = Vector2.Lerp(a.leftFingers, b.leftFingers, k);   // zero before version 4
            _rightFingers = Vector2.Lerp(a.rightFingers, b.rightFingers, k);
            Floor = Mathf.Lerp(a.origin.pos.y, b.origin.pos.y, k);         // the rig stood on the floor
            HasAvatarPose = false;
        }

        /// <summary>The body from the recorded devices. False: not possible here.</summary>
        bool ApplyTrackerBody()
        {
            if (!HasAvatarPose && !(Guessing && avatar != null)) return false;
            trackerBodySettings.headPitch = headPitch;
            trackerBody.guess = Guessing || _log.Raised > 0f;
            if (!trackerBody.Apply(_log, avatar, _t, Floor, trackerBodySettings)) return false;
            // trackers that could not be calibrated: the solver guesses after all
            if (trackerBody.Solver.Guessing && StandUp(true))
            {
                trackerBody.guess = true;
                if (!trackerBody.Apply(_log, avatar, _t, Floor, trackerBodySettings)) return false;
            }
            if (FindLift()) trackerBody.Apply(_log, avatar, _t, Floor, trackerBodySettings);     // the search left another pose
            if (Guessing)
            {
                DefaultAvatar.RelaxFingers(avatar);
                if (_proxy == null) _proxy = AvatarExpression.ProxyOf(avatar);
                DefaultAvatar.Blink(_proxy, avatar == _fileAvatar ? avatar.GetComponent<VrmFile>() : null, _t);
                HasAvatarPose = true;
            }
            return true;
        }

        // ---- automatic cabinet lift ----

        int? _liftKey;                  // the settings the lift was found with
        int _liftPending;
        float _liftPendingSince, _autoLift;
        SensorRig _rig;
        LiftFinder _search;             // under way, with the settings of _liftPending

        /// <summary>False: Auto Lift is on, but the recording has too few presses to tell the height.</summary>
        public bool LiftFound { get; private set; } = true;
        /// <summary>A setting has changed and the height is being worked out again.</summary>
        public bool LiftSearching => trackerBodySettings.autoLift && _liftKey != null && _liftPending != _liftKey;

        /// <summary>Sets Cabinet Lift from the presses in the recording, again whenever a setting that moves the hands has
        /// changed and rested for a moment. True when it searched.</summary>
        bool FindLift()
        {
            var set = trackerBodySettings;
            if (!set.autoLift) { _liftKey = null; _search = null; return false; }
            if (_liftKey != null && !Mathf.Approximately(set.cabinetLift, _autoLift))      // moved by hand
            {
                set.autoLift = false;
                _liftKey = null;
                _search = null;
                return false;
            }
            int key = LiftFinder.Key(set);
            if (_liftKey == key) { _liftPending = key; _search = null; return false; }
            if (_liftPending != key) _search = null;
            if (_liftKey != null)
            {
                if (_liftPending != key) { _liftPending = key; _liftPendingSince = Time.unscaledTime; return false; }
                if (Time.unscaledTime - _liftPendingSince < 0.4f) return false;
            }
            if (_rig == null) _rig = FindAnyObjectByType<SensorRig>();
            if (_search == null || _liftKey == null)
                _search = new LiftFinder(_log, trackerBody.Solver, Floor, set, _rig, lift != null ? lift.Current : 0f, PlayedHeight);
            // at once when a recording opens and in a video; else a little per frame, so the picture does not stop
            if (!_search.Search(_liftKey == null || Offline ? float.MaxValue : 6f)) return true;
            float? found = _search.Lift;
            _search = null;
            LiftFound = found != null;
            if (found != null) set.cabinetLift = found.Value;
            _autoLift = set.cabinetLift;
            _liftKey = _liftPending = key;
            return true;
        }

        // ---- hand markers (the hologram hand under each controller's HandProbe, without its piece of forearm) ----

        readonly Dictionary<Renderer, bool> _markerWasOn = new Dictionary<Renderer, bool>();

        void SetHandMarkers(bool show)
        {
            foreach (var c in new[] { leftController, rightController })
            {
                if (c == null) continue;
                foreach (var probe in c.GetComponentsInChildren<HandProbe>(true))
                {
                    var holo = probe.GetComponentInChildren<HoloHand>(true);
                    foreach (var r in probe.GetComponentsInChildren<Renderer>(true))
                    {
                        if (!_markerWasOn.ContainsKey(r)) _markerWasOn[r] = r.enabled;
                        r.enabled = show && _markerWasOn[r] && (holo == null || r != holo.Forearm);
                    }
                }
            }
        }

        void RestoreHandMarkers()
        {
            foreach (var kv in _markerWasOn) if (kv.Key != null) kv.Key.enabled = kv.Value;
            _markerWasOn.Clear();
        }

        float _markerLift;              // Cabinet Lift as the hand markers take it (m)

        // ---- the player's arms (the blue VR arms, from the recorded headset and controllers as they were) ----

        ArmEstimator _estimator;
        Transform _replayHead;          // the recorded headset, for the arms' shoulders
        Transform _liveHead;
        bool _armsOn;

        HoloArms _holoArms;

        // ---- the fingers, from the recorded grip and trigger (recordings from version 4) ----

        Vector2 _leftFingers, _rightFingers;     // x = grip, y = trigger, at the replay's time
        FingerCurl _avatarLeft, _avatarRight;
        Animator _fingersOf;
        double _fingersTime;

        /// <summary>Bends the avatar's fingers with the recorded grip and trigger, the same way as the player's blue
        /// hands, on top of the avatar's own hand pose. Older recordings have no grip and trigger: left as they are.</summary>
        void ApplyAvatarFingers()
        {
            if (_log == null || _log.Version < 4 || avatar == null) return;
            if (_fingersOf != avatar)
            {
                _fingersOf = avatar;
                _avatarLeft = FingerCurl.Build(avatar, true);
                _avatarRight = FingerCurl.Build(avatar, false);
            }
            if (_holoArms == null) _holoArms = FindAnyObjectByType<HoloArms>();
            float rest = _holoArms != null ? _holoArms.restCurl : 10f, full = _holoArms != null ? _holoArms.fullCurl : 80f;
            float speed = _holoArms != null ? _holoArms.followSpeed : 18f;
            // eased by the replay's own time, so a render (stepping its own time) bends them as the preview does
            float dt = Mathf.Min((float)System.Math.Abs(_t - _fingersTime), 1f);
            _fingersTime = _t;
            float k = dt <= 0f ? 1f : 1f - Mathf.Exp(-speed * dt);       // paused: as recorded
            if (_avatarLeft != null) { _avatarLeft.Follow(_leftFingers.x, _leftFingers.y, k); _avatarLeft.ApplyOnTop(rest, full); }
            if (_avatarRight != null) { _avatarRight.Follow(_rightFingers.x, _rightFingers.y, k); _avatarRight.ApplyOnTop(rest, full); }
        }

        void SetPlayerArms(bool on, bool handsOnly)
        {
            if (_holoArms == null) _holoArms = FindAnyObjectByType<HoloArms>();
            if (_holoArms != null)
            {
                _holoArms.handsOnly = on && handsOnly;
                // the fingers bend with the recorded grip and trigger, not with the controllers in hand now
                _holoArms.fingersFromReplay = on;
                _holoArms.replayLeftFingers = _leftFingers;
                _holoArms.replayRightFingers = _rightFingers;
            }
            if (on == _armsOn) return;
            if (_estimator == null) _estimator = FindAnyObjectByType<ArmEstimator>();
            if (_estimator == null) return;
            _armsOn = on;
            if (on)
            {
                if (_replayHead == null) _replayHead = new GameObject("Replay Head").transform;
                _replayHead.SetParent(transform, false);
                ApplyPose();                                // the head in place before the arms are first drawn
                _liveHead = _estimator.head;
                _estimator.head = _replayHead;
                // drawn on the desktop too, and not covering the sensors (the lamps come from the recording); not
                // through onlyInVR or blockSensors, which the settings file saves
                _estimator.replaying = true;
            }
            else
            {
                _estimator.head = _liveHead;
                _estimator.replaying = false;
            }
        }

        // ---- hiding the avatar ----

        readonly Dictionary<Behaviour, bool> _avatarPartWasOn = new Dictionary<Behaviour, bool>();
        readonly Dictionary<Renderer, bool> _avatarRendererWasOn = new Dictionary<Renderer, bool>();

        /// <summary>Hides or shows the avatar's renderers and lights. Their own on/off state is kept, so parts that
        /// were off (and copies made later, as for the first-person view) come back as they were.</summary>
        void SetAvatarShown(bool show)
        {
            if (show)
            {
                foreach (var kv in _avatarRendererWasOn) if (kv.Key != null) kv.Key.enabled = kv.Value;
                foreach (var kv in _avatarPartWasOn) if (kv.Key != null) kv.Key.enabled = kv.Value;
                _avatarRendererWasOn.Clear();
                _avatarPartWasOn.Clear();
                return;
            }
            if (avatar == null) return;
            foreach (var r in avatar.GetComponentsInChildren<Renderer>(true))
            {
                if (!_avatarRendererWasOn.ContainsKey(r)) _avatarRendererWasOn[r] = r.enabled;
                r.enabled = false;
            }
            foreach (var l in avatar.GetComponentsInChildren<Light>(true))
            {
                if (!_avatarPartWasOn.ContainsKey(l)) _avatarPartWasOn[l] = l.enabled;
                l.enabled = false;
            }
        }

        static void SetPose(Transform t, MotionLog.Pose a, MotionLog.Pose b, float k, float up = 0f)
        {
            if (t == null) return;
            t.SetPositionAndRotation(Vector3.Lerp(a.pos, b.pos, k) + Vector3.up * up, Quaternion.Slerp(a.rot, b.rot, k));
        }

        // ---- video on the cabinet screen ----

        void SetupVideo(string folder)
        {
            VideoStatus = "";
            VideoMissing = false;
            if (!playVideo || screen == null) return;
            string path = FindVideo(folder);
            if (path == null)
            {
                string note = Loc.T("no video", "영상 없음", "動画なし");
                VideoStatus = note;
                VideoMissing = true;
                return;
            }
            if (_video == null)
            {
                _video = gameObject.AddComponent<VideoPlayer>();
                _video.playOnAwake = false;
                _video.renderMode = VideoRenderMode.RenderTexture;
                _video.skipOnDrop = true;
                _video.prepareCompleted += OnVideoPrepared;
                // sound through a Unity AudioSource (not Direct), so it can be switched off for an offline render
                _audio = gameObject.AddComponent<AudioSource>();
                _audio.playOnAwake = false;
                _audio.spatialBlend = 0f;                   // plain stereo, not placed in the room
                _video.audioOutputMode = VideoAudioOutputMode.AudioSource;
                _video.errorReceived += (vp, msg) => { _videoError = msg; Debug.LogWarning("REPLAY video: " + msg); };
                _video.seekCompleted += OnSeekCompleted;
                _video.frameReady += OnFrameReady;          // only sent while an offline render steps the video
                // the video's clock runs on game time (an offline render pauses it and steps frames itself)
                _video.timeUpdateMode = VideoTimeUpdateMode.GameTime;
            }
            _seeking = false;
            _seekAgain = false;
            _videoError = null;
            _resyncs = 0;
            _video.enabled = true;
            _video.source = VideoSource.Url;
            _video.url = path;
            // a URL source does not know its tracks before Prepare: the audio track must be enabled up front,
            // otherwise the video plays silently
            _video.controlledAudioTrackCount = 1;
            _video.EnableAudioTrack(0, true);
            _video.SetTargetAudioSource(0, _audio);
            _audio.volume = volume;
            _video.Prepare();
            VideoStatus = Loc.T("loading ", "불러오는 중 ", "読み込み中 ") + Path.GetFileName(path);
        }

        string FindVideo(string folder)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(_info.gameVideo)) candidates.Add(Path.Combine(folder, _info.gameVideo));
            foreach (var f in Directory.GetFiles(folder, "*.mp4")) candidates.Add(f);
            foreach (var c in candidates)
                if (File.Exists(c) && !c.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase)) return c;
            return null;
        }

        void OnVideoPrepared(VideoPlayer vp)
        {
            int w = (int)vp.width, h = (int)vp.height;
            if (_videoTex == null || _videoTex.width != w || _videoTex.height != h)
            {
                if (_videoTex != null) _videoTex.Release();
                _videoTex = new RenderTexture(w, h, 0) { name = "ReplayVideo" };
            }
            vp.targetTexture = _videoTex;
            var mat = screen.material;                      // the same instance MameScreen uses (off while replaying)
            mat.mainTexture = _videoTex;
            mat.mainTextureScale = Vector2.one;
            mat.mainTextureOffset = Vector2.zero;
            mat.SetColor("_BaseColor", Color.white);
            VideoStatus = Path.GetFileName(vp.url);
            SeekVideo();
            if (Playing) vp.Play(); else vp.Pause();
        }

        double VideoTime => VideoTimeOfLog(_t) + videoOffset;

        // ---- automatic sync ----

        /// <summary>Our own video: it is known when which MAME frame is shown, and the log holds MAME's frame number all along,
        /// so a line through all of them gives the sync without any mark. Null for other videos.</summary>
        SyncInfo GameVideoSync()
        {
            if (!_info.HasGameTimes) return null;
            var at = _info.gameVideoFrames; var times = _info.gameVideoTimes;
            int k = 0;
            double n = 0, sx = 0, sy = 0, sxx = 0, sxy = 0;
            int last = -1;
            foreach (var f in _log.Frames)
            {
                if (f.mameFrame <= last) continue;                     // only where a new game frame arrived
                last = f.mameFrame;
                if (f.mameFrame < at[0] || f.mameFrame > at[at.Length - 1]) continue;
                while (k < at.Length - 2 && f.mameFrame > at[k + 1]) k++;
                double x = f.time, y = times[k] + (times[k + 1] - times[k]) * (f.mameFrame - at[k]) / (at[k + 1] - at[k]);
                n++; sx += x; sy += y; sxx += x * x; sxy += x * y;
            }
            if (n < 60) return null;
            double rate = (n * sxy - sx * sy) / (n * sxx - sx * sx);
            return new SyncInfo { logAnchor = sx / n, videoAnchor = sy / n, rate = rate > 0.9 && rate < 1.1 ? rate : 1 };
        }

        void SeekVideo()
        {
            if (_video == null || !_video.isPrepared) return;
            if (_seeking && !Offline)
            {
                // a seek is still under way (Left pressed again quickly): don't stack a second one on the player,
                // whose first seekCompleted would hand the clock back to the video at the first target and lose
                // this jump. Seek once more, to wherever the motion is by then, when the first one lands.
                _seekAgain = true;
                return;
            }
            _seeking = true;                       // until seekCompleted: keep our own clock meanwhile
            _seekAgain = false;
            _landBy = Time.unscaledTime + 1f;
            _video.time = Math.Max(0, VideoTime);
        }

        bool _seekAgain;

        void OnSeekCompleted(VideoPlayer vp)
        {
            _seeking = false;
            if (_seekAgain) SeekVideo();
        }

        // ---- offline render (ReplayRender) ----
        // ReplayRender steps the replay itself, one video frame at a time: it asks for the cabinet-screen video
        // frame that goes with the next step (RequestVideoFrame), waits until the video player has it
        // (VideoFrameReady), then sets the motion to that step (SetOfflineTime) and renders. Nothing runs on a
        // clock, so however slowly a frame renders, picture, motion and screen stay together. (Letting the video
        // follow game time under Unity Recorder stalled about 1 s per frame after the first 2 s.) The sound is
        // not played: ReplayRender takes it from the video file.

        /// <summary>True while an offline render drives the replay.</summary>
        public bool Offline { get; private set; }
        /// <summary>The recording folder being replayed.</summary>
        public string Folder => _folder ?? "";
        /// <summary>The video file on the cabinet screen, or null.</summary>
        public string VideoPath => _video != null && _video.enabled ? _video.url : null;
        /// <summary>Video ready to start (prepared and not seeking), or no video at all.</summary>
        public bool VideoReady => _video == null || !_video.enabled || (_video.isPrepared && !_seeking);
        /// <summary>Time in the video file that goes with the given log time.</summary>
        public double VideoTimeAt(double logTime) => VideoTimeOfLog(logTime) + videoOffset;
        /// <summary>Video time minus where it should be (s), for checking the sync during a render.</summary>
        public double VideoDrift => _video != null && _video.isPrepared ? _video.time - VideoTime : 0;
        /// <summary>Video time per log second (1 without sync data).</summary>
        public double SyncRate => Rate;

        /// <summary>Step length (s) of this frame's render step, 0 on frames that only wait. The replay camera
        /// moves by this, so its glides come out the same in the video however long frames take.</summary>
        public float OfflineDelta { get; set; }

        /// <summary>Stops and seeks to t, with the video paused and without its sound track (reloaded), ready
        /// to be stepped frame by frame. Wait for VideoReady.</summary>
        public void PrepareOffline(double t)
        {
            if (!Active) return;
            SetPlaying(false);
            Offline = true;
            OfflineDelta = 0f;
            Seek(t);
            _wantFrame = -1;
            _frameIsReady = true;
            if (_video != null && _video.enabled)
            {
                // no sound track while rendering (it would wait on the real-time audio output); a new Prepare,
                // after which OnVideoPrepared seeks to _t again and stays paused
                _video.Stop();
                _video.EnableAudioTrack(0, false);
                _video.controlledAudioTrackCount = 0;
                _video.sendFrameReadyEvents = true;
                _seeking = false;                          // the seek above is dropped with the old preparation
                _seekAgain = false;
                _video.Prepare();
                _audioOff = true;
            }
        }

        /// <summary>Moves the motion to where the video's seek really landed (seeks can land a few frames off),
        /// so picture and motion start together.</summary>
        public void AlignToVideo()
        {
            if (_video == null || !_video.enabled || !_video.isPrepared || _log == null) return;
            _shownFrame = _video.frame;
            double vt = _video.frameRate > 0 ? _shownFrame / (double)_video.frameRate : _video.time;
            SetOfflineTime(LogTimeOfVideo(vt - videoOffset));
        }

        /// <summary>Sets the replay to log time t for this frame's render step.</summary>
        public void SetOfflineTime(double t)
        {
            if (_log == null) return;
            _t = Math.Max(0, Math.Min(_log.Duration, t));
            UpdateLamps();
        }

        long _shownFrame = -1, _wantFrame = -1;
        bool _frameIsReady = true;

        /// <summary>Asks the paused video for the frame that goes with log time t: the next frame (cheap step),
        /// or a seek. VideoFrameReady turns true once that frame is on the screen texture.</summary>
        public void RequestVideoFrame(double t)
        {
            if (_video == null || !_video.enabled || !_video.isPrepared || _video.frameRate <= 0) { _frameIsReady = true; return; }
            long f = (long)Math.Round(VideoTimeAt(t) * _video.frameRate);
            f = Math.Max(0, Math.Min((long)_video.frameCount - 1, f));
            if (f == _shownFrame) { _frameIsReady = true; return; }
            _wantFrame = f;
            _frameIsReady = false;
            _steppedFrom = -1;
            if (!StepOn()) _video.frame = f;
        }

        long _steppedFrom = -1;

        /// <summary>One frame on toward the frame asked for, when it is close. A seek over a frame or two (24 frames/s) can stop
        /// short of it and never report it.</summary>
        bool StepOn()
        {
            if (_frameIsReady || _shownFrame < 0 || _shownFrame >= _wantFrame || _wantFrame - _shownFrame > 8) return false;
            if (_steppedFrom != _shownFrame) { _steppedFrom = _shownFrame; _video.StepForward(); }     // once for each frame shown
            return true;
        }

        /// <summary>The frame asked for by RequestVideoFrame is shown (always true without a video).</summary>
        public bool VideoFrameReady => _frameIsReady;

        void OnFrameReady(VideoPlayer vp, long frame)
        {
            _shownFrame = frame;
            if (!_frameIsReady && frame >= _wantFrame) _frameIsReady = true;
        }

        public void EndOffline()
        {
            if (!Offline) return;
            Offline = false;
            OfflineDelta = 0f;
            SetPlaying(false);
            if (_audioOff && _video != null && _video.enabled)
            {
                _video.Stop();
                _video.sendFrameReadyEvents = false;
                _video.controlledAudioTrackCount = 1;
                _video.EnableAudioTrack(0, true);
                _video.SetTargetAudioSource(0, _audio);
                _video.Prepare();                          // OnVideoPrepared seeks back to _t
            }
            _audioOff = false;
        }

        bool _audioOff;

        void SyncVideo()
        {
            if (_video == null || !_video.isPrepared) return;
            _video.playbackSpeed = Offline ? 1f : speed;
            if (_audio != null) _audio.volume = volume;
            if (Offline) StepOn();
            if (followVideoClock || Offline) return;   // the motion follows the video (or both game time)
            // own clock: correct only clear drift, and at most every 2 s: every seek makes the sound skip
            if (Playing && _video.isPlaying && Time.unscaledTime >= _nextResyncCheck)
            {
                _nextResyncCheck = Time.unscaledTime + 2f;
                if (Math.Abs(_video.time - VideoTime) > 0.5) { _video.time = Math.Max(0, VideoTime); _resyncs++; }
            }
        }
    }
}
