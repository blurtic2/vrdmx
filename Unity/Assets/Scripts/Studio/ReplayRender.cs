using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Debug = UnityEngine.Debug;

namespace VRDanceManiax
{
    /// <summary>
    /// Renders a replay to a finished video file (picture and game sound), offline: one frame at a time at a fixed
    /// frame rate and any resolution (4K), with its own anti-aliasing and post-processing that only this render
    /// gets (the headset and the replay window keep theirs).
    ///
    /// Each step: ask the cabinet-screen video for the frame that belongs to the step and wait until it is there,
    /// move the replay to the step's time, render the camera into a texture, read it back from the GPU and pipe it
    /// to ffmpeg, which encodes it together with the matching part of the recorded video's sound. Nothing runs on
    /// a clock, so a slow frame (4K, heavy effects) only makes the render take longer.
    ///
    /// Use: start a replay (F7), pick the camera angle (1-9, Tab), press F11. Esc or F11 cancels (the file keeps
    /// what was rendered). Output: &lt;recording&gt;/renders/&lt;date_time&gt;.mp4 and a .json beside it.
    /// Needs ffmpeg; found next to the app, on PATH, in WinGet's folder, or at Ffmpeg Path.
    /// </summary>
    [DefaultExecutionOrder(2100)]        // after ReplayCamera (2000) has placed the view
    public partial class ReplayRender : MonoBehaviour
    {
        public enum Phase { Idle, Preparing, Rendering, Finishing }
        // the numbers are stored (inspector, replay.json); 1 was ProRes
        public enum Codec { H264 = 0, H264Nvenc = 2, HevcNvenc = 3 }

        public MotionPlayer player;
        public Key renderKey = Key.F11;

        [Header("Output")]
        [Tooltip("Picture size. 1920x1080 for tests, 3840x2160 for the final video.")]
        public Vector2Int resolution = new Vector2Int(1920, 1080);
        [Tooltip("Frames per second of the video (the game runs at about 60).")]
        [Range(24, 60)] public int frameRate = 60;
        [Tooltip("Where in the recording to start (s, recording time).")]
        public float startSeconds = 0f;
        [Tooltip("How long to render (s). 0: to the end of the recording.")]
        public float durationSeconds = 0f;
        [Tooltip("H.264 (.mp4): small, plays anywhere, encoded on the CPU. H264 Nvenc / Hevc Nvenc (.mp4): encoded " +
                 "on an NVIDIA GPU, much lighter on the CPU (HEVC: smaller files at the same quality). A PC that cannot " +
                 "do it gets H.264.")]
        public Codec codec = Codec.H264Nvenc;
        [Tooltip("Quality: lower is better and larger. x264 CRF: 14-18 looks clean. NVENC CQ: about 20 (the same " +
                 "number gives NVENC files about 3 times larger than x264's).")]
        [Range(0, 30)] public int h264Crf = 16;
        [Tooltip("x264 speed (CPU H.264 only): slower presets give a slightly smaller file at the same quality. " +
                 "medium is a good balance; slow was the old setting.")]
        public string x264Preset = "medium";
        [Tooltip("Add the recorded game sound.")]
        public bool includeSound = true;
        [Tooltip("ffmpeg.exe. Empty: looked up next to the app, on PATH and in WinGet's package folder.")]
        public string ffmpegPath = "";
        [Tooltip("Flip the picture upside down before encoding (if it comes out upside down).")]
        public bool flipVertical = true;

        [Header("Look (this render only)")]
        [Tooltip("Render this many times larger and scale down on the GPU: the cleanest edges, no smearing. " +
                 "2 is plenty; 1 for speed.")]
        [Range(1, 3)] public int supersample = 2;
        [Tooltip("SMAA: sharp, no ghosting. Temporal AA smears the cabinet screen and fast moving parts here, " +
                 "because the frames are rendered one by one with pauses between them.")]
        public AntialiasingMode antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
        public bool postProcessing = true;

        /// <summary>Taller than wide.</summary>
        public bool Upright => resolution.y > resolution.x;

        public Phase State { get; private set; }
        public double StartTime { get; private set; }
        public double EndTime { get; private set; }
        public string Status { get; private set; } = "";

        Camera _cam;
        RenderTexture _rt, _rt8, _rtMid;     // supersampled HDR, output size 8-bit, between the two when needed
        Volume _volume;
        Bloom _bloom;
        int _warmFrames;
        int _step, _steps;
        bool _waitingForVideo;
        float _waitStart;
        int _pending;                    // GPU readbacks not yet back
        float _startedAt;
        string _output, _ffmpegLog;
        Process _ffmpeg;
        Thread _writer;
        BlockingCollection<byte[]> _queue;
        readonly ConcurrentBag<byte[]> _pool = new ConcurrentBag<byte[]>();
        volatile string _writeError;
        double _maxDrift;
        int _stalls;

        void Awake()
        {
            if (player == null) player = GetComponent<MotionPlayer>();
            RenderPipelineManager.beginCameraRendering += OnBeginCamera;
        }

        void OnDestroy()
        {
            Shader.SetGlobalFloat(StageClock, 0f);
            RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
            if (State != Phase.Idle) CloseEncoder(true);
            if (_rt != null) _rt.Release();
            if (_rt8 != null) _rt8.Release();
            if (_rtMid != null) _rtMid.Release();
            ReleaseBlur();
            if (_cam != null) Destroy(_cam.gameObject);
            if (_volume != null) Destroy(_volume.gameObject);
        }

        // the recording-only volume counts for the render camera alone (volumes are evaluated per camera after this)
        void OnBeginCamera(ScriptableRenderContext ctx, Camera cam)
        {
            if (_volume != null) _volume.weight = cam == _cam && postProcessing ? 1f : 0f;
        }

        bool _asked;

        /// <summary>Starts a render, or cancels the one under way (like the render key).</summary>
        public void Toggle() => _asked = true;

        /// <summary>0 to 1 while rendering.</summary>
        public float Progress => State == Phase.Rendering && _steps > 0 ? _step / (float)_steps : State == Phase.Finishing ? 1f : 0f;

        /// <summary>Whether ffmpeg is there (looks through the folders: not for every frame).</summary>
        public bool FindsFfmpeg() => FindFfmpeg(ffmpegPath) != null;

        // ---- the step loop ----

        void Update()
        {
            if (player == null) return;
            player.OfflineDelta = 0f;
            var kb = Typing.Shortcuts;
            bool toggle = _asked || (kb != null && kb[renderKey].wasPressedThisFrame);
            _asked = false;
            if (State == Phase.Idle)
            {
                if (kb != null && kb[shotKey].wasPressedThisFrame) Shoot();
                if (toggle && player.HasRecording && !player.AvatarLoading) Begin();
                return;
            }
            if (State == Phase.Finishing) { CheckFinished(); return; }
            if (toggle || (kb != null && kb.escapeKey.wasPressedThisFrame) || !player.Active)
            {
                Status = Loc.T("render cancelled (the file keeps what was rendered)", "렌더링 취소 (렌더링한 부분까지는 파일에 남음)", "レンダリングを中止 (ここまでの分はファイルに残ります)");
                Debug.Log("RENDER cancelled");
                Finish();
                return;
            }
            if (_writeError != null) { Fail("ffmpeg stopped: " + _writeError); return; }

            if (State == Phase.Preparing)
            {
                if (!player.VideoReady || ++_warmFrames <= 10) return;     // let TAA settle too
                // start from where the video's seek landed, so picture and motion begin together
                player.AlignToVideo();
                double length = EndTime - StartTime;
                StartTime = player.CurrentTime;
                EndTime = Math.Min(player.Log.Duration, StartTime + length);
                _steps = Math.Max(1, (int)Math.Round((EndTime - StartTime) * frameRate));
                if (!OpenEncoder()) return;
                _springs.RunUp(2f);               // the hair as if it had been played up to here
                _step = 0;
                StartBlur();
                if (_lamps != null) _lamps.Stepped = true;       // the spotlights fade by the video's time
                _startedAt = Time.realtimeSinceStartup;
                State = Phase.Rendering;
                RequestStep();
                return;
            }

            // Rendering: one step per frame (with motion blur, one moment of a step), once the video frame is there and the encoder keeps up
            if (_step >= _steps) { if (_pending == 0) Finish(); return; }
            if (_moment == 0 && _pending + _queue.Count > 3) return;                  // the encoder is behind: wait
            if (_waitingForVideo && !player.VideoFrameReady)
            {
                if (Time.realtimeSinceStartup - _waitStart < 3f) return;
                _stalls++;                                              // render with what is there rather than hang
                Debug.LogWarning($"RENDER step {_step}: the video frame did not arrive in 3 s");
            }
            _waitingForVideo = false;
            if (GoesAhead && _moment == 0) StartPicture(); else SetMoment();
            if (_lamps != null && _moment == 0) _lamps.Step(1f / frameRate);
            _renderThisFrame = true;                                    // at the end of this frame (EndOfFrameLoop)
        }

        bool _renderThisFrame;

        double StepTime(int i) => StartTime + i / (double)frameRate;

        void RequestStep()
        {
            player.RequestVideoFrame(StepTime(_step));
            _waitingForVideo = true;
            _waitStart = Time.realtimeSinceStartup;
        }

        /// <summary>The camera the replay window shows: ReplayCamera's, else the headset's (main) camera.</summary>
        Camera ViewCamera()
        {
            var src = player.GetComponent<ReplayCamera>();
            var view = src != null ? src.Cam : null;
            if (view == null && src != null) view = src.viewCamera;
            if (view == null) view = Camera.main;
            return view;
        }

        // ---- hair and skirt (VRM spring bones) ----
        // Here a step can take seconds and several Unity frames (while the video frame is fetched). They are moved exactly
        // once per video frame, by 1 / frame rate, after the pose of that frame is set.

        ReplaySprings _springs;
        CabinetLamps _lamps;

        void LateUpdate()
        {
            // after the replay pose, the hand fit and the camera (this runs last); skinning follows this frame
            if (State == Phase.Rendering && _renderThisFrame)
            {
                if (GoesAhead) _springs.Between(1f - (float)((StepTime(_step) - _shown) / FrameLength));
                else _springs.Step(1f / frameRate);
            }
            if (State == Phase.Idle || _cam == null) return;
            FollowView();
        }

        /// <summary>Films what the replay window shows.</summary>
        void FollowView()
        {
            var view = ViewCamera();
            if (view != null)
            {
                _cam.transform.SetPositionAndRotation(view.transform.position, view.transform.rotation);
                _cam.fieldOfView = view.fieldOfView;
                _cam.nearClipPlane = view.nearClipPlane;
                // the avatar layers too: in first person the replay window hides the head (UniVRM's first-person
                // copy); filming the whole avatar there puts the inside of the head in front of the lens
                _cam.cullingMask = view.cullingMask;
                _cam.clearFlags = view.clearFlags;
                _cam.backgroundColor = view.backgroundColor;
            }
        }

        // Rendering waits for the end of the frame: Unity skins the meshes and moves the spring bones (hair, skirt)
        // after LateUpdate, so a render from LateUpdate showed the costume one step behind the bones and tore it.
        System.Collections.IEnumerator EndOfFrameLoop()
        {
            var wait = new WaitForEndOfFrame();
            while (State != Phase.Idle)
            {
                yield return wait;
                if (_cam == null || State == Phase.Idle || State == Phase.Finishing) continue;
                if (State == Phase.Preparing)
                {
                    if (antialiasing == AntialiasingMode.TemporalAntiAliasing) _cam.Render();   // TAA history
                    continue;
                }
                if (!_renderThisFrame) continue;
                _renderThisFrame = false;
                RenderStep();
            }
        }

        // The stage's drifting panels follow this instead of game time while it is above 0 (StagePanels.shader)
        static readonly int StageClock = Shader.PropertyToID("_StageClock");

        void RenderStep()
        {
            Shader.SetGlobalFloat(StageClock, 1f + (float)_shown);      // video time: a step takes longer than its frame
            DrawMoment();
            if (!AddMoment()) return;
            ScaleDown(flipVertical);
            _maxDrift = Math.Max(_maxDrift, Math.Abs(player.VideoDrift));
            _pending++;
            AsyncGPUReadback.Request(_rt8, 0, TextureFormat.RGBA32, OnReadback);

            _step++;
            float elapsed = Time.realtimeSinceStartup - _startedAt;
            float perFrame = elapsed / _step;
            Status = Loc.T($"rendering frame {_step} / {_steps} ({perFrame * 1000f:F0} ms/frame, about {(_steps - _step) * perFrame / 60f:F1} min left)",
                           $"렌더링 {_step} / {_steps} 프레임 (프레임당 {perFrame * 1000f:F0}ms, 약 {(_steps - _step) * perFrame / 60f:F1}분 남음)",
                           $"レンダリング {_step} / {_steps} フレーム (1フレーム {perFrame * 1000f:F0} ms, 残り約 {(_steps - _step) * perFrame / 60f:F1} 分)") + _note;
            if (_step % frameRate == 0)
                Debug.Log($"RENDER {_step}/{_steps} frames, {perFrame * 1000f:F0} ms/frame, video drift {player.VideoDrift * 1000:F0} ms");
            if (_step < _steps) RequestStep();
        }

        /// <summary>From the render's texture to the one of the output size.</summary>
        void ScaleDown(bool flip)
        {
            // down to the output size, HDR to 8-bit (the picture is already tonemapped), and upside down on request
            // (the GPU's rows come bottom first), all on the GPU
            var src = (Texture)_rt;
            if (_rtMid != null) { Graphics.Blit(_rt, _rtMid); src = _rtMid; }
            if (flip) Graphics.Blit(src, _rt8, new Vector2(1f, -1f), new Vector2(0f, 1f));
            else Graphics.Blit(src, _rt8);
        }

        void OnReadback(AsyncGPUReadbackRequest req)
        {
            _pending--;
            if (_queue == null || _queue.IsAddingCompleted) return;
            if (req.hasError) { _writeError = "GPU readback failed"; return; }
            var data = req.GetData<byte>();
            if (!_pool.TryTake(out var buf) || buf.Length != data.Length) buf = new byte[data.Length];
            data.CopyTo(buf);
            _queue.Add(buf);
        }

        // ---- start and end ----

        void Begin()
        {
            var log = player.Log;
            if (log == null) return;
            string exe = FindFfmpeg(ffmpegPath);
            if (exe == null)
            {
                Status = Loc.T("ffmpeg not found. The replay menu shows how to get it.",
                               "ffmpeg가 없습니다. 받는 방법은 리플레이 메뉴에 나옵니다.",
                               "ffmpegが見つかりません。入手方法はリプレイのメニューに表示されます。");
                return;
            }
            _ffmpegExe = exe;
            if (CanEncode(codec) == null) Tried[codec].Wait(11000);
            if (CanEncode(codec) != true)
            {
                Debug.LogWarning($"RENDER {codec} does not work on this PC: using H.264");
                codec = Codec.H264;
            }
            _note = Loc.T("\nCodec: ", "\n코덱: ", "\nコーデック: ") + (codec == Codec.HevcNvenc ? "HEVC (NVENC)" : codec == Codec.H264Nvenc ? "H.264 (NVENC)" : "H.264 (CPU)");
            StartTime = Mathf.Clamp(startSeconds, 0f, (float)log.Duration);
            EndTime = durationSeconds > 0f ? Math.Min(log.Duration, StartTime + durationSeconds) : log.Duration;
            if (EndTime - StartTime < 0.1) { Status = Loc.T("nothing to render", "렌더링할 구간이 없습니다", "レンダリングする範囲がありません"); return; }

            Setup(Blurs);
            string dir = Path.Combine(player.Folder, "renders");
            Directory.CreateDirectory(dir);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            _output = Path.Combine(dir, stamp + ".mp4");
            _ffmpegLog = Path.Combine(dir, stamp + "_ffmpeg.log");
            _warmFrames = 0;
            _maxDrift = 0;
            _stalls = 0;
            _pending = 0;
            _writeError = null;
            player.PrepareOffline(StartTime);
            _springs = player.GetComponent<ReplaySprings>();
            _lamps = FindAnyObjectByType<CabinetLamps>();
            GraphicsQuality.Suspend(true);              // full resolution whatever the quality setting
            State = Phase.Preparing;
            // keep going while another program has the focus (Unity pauses the player loop otherwise)
            _hadRunInBackground = Application.runInBackground;
            Application.runInBackground = true;
            _frameRateWas = Application.targetFrameRate;
            DesktopTester.FrameRateTaken = true;
            Application.targetFrameRate = -1;           // each moment takes a Unity frame: as fast as it goes
            StartCoroutine(EndOfFrameLoop());
            Status = Loc.T("preparing (seeking the video)...", "준비 중 (영상 위치 맞추는 중)...", "準備中 (動画の位置合わせ中)...");
            Debug.Log($"RENDER prepare {player.Folder} {StartTime:F2}-{EndTime:F2} s -> {_output}");
        }

        string _ffmpegExe, _note = "";

        bool OpenEncoder()
        {
            var inv = CultureInfo.InvariantCulture;
            var a = new StringBuilder();
            a.Append($"-y -loglevel warning -f rawvideo -pix_fmt rgba -s {_rt8.width}x{_rt8.height} -r {frameRate} -i - ");
            string video = includeSound ? player.VideoPath : null;
            double soundStart = player.VideoTimeAt(StartTime);
            double rate = player.SyncRate > 0 ? player.SyncRate : 1;
            if (video != null)
                a.Append($"-ss {soundStart.ToString("0.000", inv)} -i \"{video}\" ");
            // (scaling and flipping are done on the GPU: the frames arrive at the output size, right way up)
            a.Append("-map 0:v:0 ");
            switch (codec)
            {
                case Codec.H264Nvenc:
                case Codec.HevcNvenc:
                    a.Append(NvencArgs(codec, h264Crf));
                    break;
                default:
                    string preset = string.IsNullOrWhiteSpace(x264Preset) ? "medium" : x264Preset.Trim();
                    a.Append($"-c:v libx264 -preset {preset} -crf {h264Crf} -pix_fmt yuv420p -movflags +faststart ");
                    break;
            }
            if (video != null)
            {
                // the recorded part plays "rate" times faster to last exactly as long as the render
                a.Append($"-map 1:a:0? -af atempo={rate.ToString("0.000000", inv)} ");
                a.Append("-c:a aac -b:a 320k ");
                a.Append("-shortest ");
            }
            a.Append($"\"{_output}\"");

            try
            {
                var psi = new ProcessStartInfo(_ffmpegExe, a.ToString())
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardError = true,
                };
                _ffmpeg = Process.Start(psi);
                var logWriter = new StreamWriter(_ffmpegLog, false, new UTF8Encoding(false)) { AutoFlush = true };
                logWriter.WriteLine("ffmpeg " + psi.Arguments);
                _ffmpeg.ErrorDataReceived += (s, e) =>
                {
                    lock (logWriter)
                    {
                        // null: the stream has ended (ffmpeg exited); close the log then
                        try { if (e.Data != null) logWriter.WriteLine(e.Data); else logWriter.Dispose(); }
                        catch (ObjectDisposedException) { }
                    }
                };
                _ffmpeg.BeginErrorReadLine();
            }
            catch (Exception e)
            {
                Fail("cannot start ffmpeg: " + e.Message);
                return false;
            }
            Debug.Log("RENDER ffmpeg " + a);

            _queue = new BlockingCollection<byte[]>(8);
            var stdin = _ffmpeg.StandardInput.BaseStream;
            var queue = _queue;
            _writer = new Thread(() =>
            {
                try
                {
                    foreach (var buf in queue.GetConsumingEnumerable())
                    {
                        stdin.Write(buf, 0, buf.Length);
                        _pool.Add(buf);
                    }
                }
                catch (Exception e) { _writeError = e.Message; }
                finally { try { stdin.Close(); } catch { } }
            }) { IsBackground = true, Name = "Replay render encoder" };
            _writer.Start();
            return true;
        }

        void Finish()
        {
            if (State == Phase.Preparing) { Stop(); return; }
            CloseEncoder(false);
            State = Phase.Finishing;
            Status = Loc.T("finishing the file...", "파일 마무리 중...", "ファイルを仕上げ中...");
        }

        void CloseEncoder(bool kill)
        {
            _queue?.CompleteAdding();
            if (kill && _ffmpeg != null && !_ffmpeg.HasExited) { try { _ffmpeg.Kill(); } catch { } }
        }

        void CheckFinished()
        {
            if (_writer != null && _writer.IsAlive) return;
            if (_ffmpeg != null && !_ffmpeg.HasExited) return;
            int code = _ffmpeg != null ? _ffmpeg.ExitCode : -1;
            double end = StepTime(_step);
            WriteInfo(end, code);
            float took = Time.realtimeSinceStartup - _startedAt;
            if (code == 0)
            {
                Status = Loc.T($"done: {Path.GetFileName(_output)} ({_step} frames in {took / 60f:F1} min, max drift {_maxDrift * 1000:F0} ms{(_stalls > 0 ? $", {_stalls} late video frames" : "")})",
                               $"완료: {Path.GetFileName(_output)} ({_step}프레임, {took / 60f:F1}분, 최대 어긋남 {_maxDrift * 1000:F0}ms{(_stalls > 0 ? $", 늦은 영상 프레임 {_stalls}개" : "")})",
                               $"完了: {Path.GetFileName(_output)} ({_step}フレーム, {took / 60f:F1}分, 最大ずれ {_maxDrift * 1000:F0} ms{(_stalls > 0 ? $", 遅れた動画フレーム {_stalls}個" : "")})") + _note;
                Debug.Log($"RENDER done {_output} ({_step} frames, {took:F0} s, max drift {_maxDrift * 1000:F0} ms, stalls {_stalls})");
            }
            else
            {
                Status = Loc.T($"ffmpeg failed ({code}): see {Path.GetFileName(_ffmpegLog)}", $"ffmpeg 실패 ({code}): {Path.GetFileName(_ffmpegLog)} 참고", $"ffmpegが失敗しました ({code}): {Path.GetFileName(_ffmpegLog)} を参照");
                Debug.LogWarning($"RENDER ffmpeg exit {code}, log: {_ffmpegLog}");
            }
            Stop();
        }

        void Fail(string message)
        {
            Status = "RENDER: " + message;
            Debug.LogWarning("RENDER " + message);
            CloseEncoder(true);
            Stop();
        }

        void Stop()
        {
            if (player != null) { player.EndOffline(); player.trackerBody.StartGrid(0, 0); }
            if (_lamps != null) _lamps.Stepped = false;
            _queue = null;
            _ffmpeg = null;
            _writer = null;
            _renderThisFrame = false;
            Shader.SetGlobalFloat(StageClock, 0f);
            if (State != Phase.Idle) { Application.runInBackground = _hadRunInBackground; Application.targetFrameRate = _frameRateWas; DesktopTester.FrameRateTaken = false; }
            GraphicsQuality.Suspend(false);
            State = Phase.Idle;
        }

        bool _hadRunInBackground;
        int _frameRateWas = -1;

        // ---- camera, texture and the render-only look ----

        void Setup(bool blurred)
        {
            int ss = blurred && ShiftsPixels ? 1 : Mathf.Clamp(supersample, 1, 3);        // see Shifts
            float larger = Mathf.Min(ss, 8192f / Mathf.Max(resolution.x, resolution.y));       // the same for both, or the picture is stretched
            int w = Mathf.RoundToInt(resolution.x * larger), h = Mathf.RoundToInt(resolution.y * larger);
            if (_rt == null || _rt.width != w || _rt.height != h)
            {
                if (_rt != null) _rt.Release();
                // HDR (half float): with an 8-bit target URP renders the scene clamped at 1, and the bloom (threshold
                // 1) that makes the lamps glow disappears. The readback converts to 8-bit RGBA after tonemapping.
                _rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGBHalf) { name = "ReplayRender", antiAliasing = 1 };
                _rt.Create();
            }
            // the picture is made smaller on the GPU (ffmpeg used to get the supersampled picture, about 130 MB a
            // frame at 4K x 2, and scale it on the CPU): a bilinear halving averages 2x2 pixels exactly, so a 2x
            // render goes down in one step; other ratios first go to 2x the output size
            if (_rt8 == null || _rt8.width != resolution.x || _rt8.height != resolution.y)
            {
                if (_rt8 != null) _rt8.Release();
                _rt8 = new RenderTexture(resolution.x, resolution.y, 0, RenderTextureFormat.ARGB32) { name = "ReplayRender 8-bit" };
                _rt8.Create();
            }
            bool direct = w <= resolution.x * 2 && h <= resolution.y * 2;
            int mw = resolution.x * 2, mh = resolution.y * 2;
            if (direct || mw > 8192 || mh > 8192)
            {
                if (_rtMid != null) { _rtMid.Release(); _rtMid = null; }
            }
            else if (_rtMid == null || _rtMid.width != mw || _rtMid.height != mh)
            {
                if (_rtMid != null) _rtMid.Release();
                _rtMid = new RenderTexture(mw, mh, 0, RenderTextureFormat.ARGBHalf) { name = "ReplayRender 2x" };
                _rtMid.Create();
            }
            _rt.filterMode = FilterMode.Bilinear;
            if (_rtMid != null) _rtMid.filterMode = FilterMode.Bilinear;
            if (_cam == null)
            {
                var go = new GameObject("Replay Render Camera");
                _cam = go.AddComponent<Camera>();
                var audio = go.GetComponent<AudioListener>();
                if (audio != null) Destroy(audio);
            }
            // the same camera settings as the replay window (background, layers, shadows), so the render looks
            // like the Game view; only anti-aliasing and the effects below differ
            var view = ViewCamera();
            if (view != null)
            {
                _cam.CopyFrom(view);
                var srcData = view.GetComponent<UniversalAdditionalCameraData>();
                if (srcData != null) _cam.GetUniversalAdditionalCameraData().renderShadows = srcData.renderShadows;
            }
            _cam.stereoTargetEye = StereoTargetEyeMask.None;
            // the whole avatar (UniVRM's third-person layer on, its headless first-person copy off); while
            // rendering, LateUpdate follows the replay window's layers instead (first person hides the head)
            int fpOnly = 1 << VRM.VRMFirstPerson.FIRSTPERSON_ONLY_LAYER;
            int tpOnly = 1 << VRM.VRMFirstPerson.THIRDPERSON_ONLY_LAYER;
            _cam.cullingMask = (_cam.cullingMask | tpOnly) & ~fpOnly;
            _cam.enabled = false;                        // rendered by hand, once per step
            _cam.targetTexture = _rt;
            _cam.ResetAspect();
            _cam.allowMSAA = false;
            _cam.allowHDR = true;                        // the bloom needs values above 1
            var data = _cam.GetUniversalAdditionalCameraData();
            data.renderPostProcessing = true;            // the scene's own look (tonemapping, bloom) as usual
            data.antialiasing = antialiasing;
            data.antialiasingQuality = AntialiasingQuality.High;

            if (_volume == null)
            {
                var vgo = new GameObject("Replay Render Volume");
                _volume = vgo.AddComponent<Volume>();
                _volume.isGlobal = true;
                _volume.priority = 100f;
                _volume.weight = 0f;
                var profile = ScriptableObject.CreateInstance<VolumeProfile>();
                // only the bloom's starting size changes; everything else stays the scene's (not overridden)
                _bloom = profile.Add<Bloom>(false);
                _volume.sharedProfile = profile;
            }
            // The bloom works over a fixed number of halvings (the scene's Max Iterations, 6), so on a taller picture
            // its glow would be narrower than in the Game view (about 1080 high). Start smaller and halve more often
            // so the glow keeps the same width on the picture at any render size (1080p, 4K, supersampled).
            bool quarter = _rt.height >= 1600;
            _bloom.downscale.Override(quarter ? BloomDownscaleMode.Quarter : BloomDownscaleMode.Half);
            float start = _rt.height / (quarter ? 4f : 2f);
            int extra = Mathf.Max(0, Mathf.RoundToInt(Mathf.Log(start / 540f, 2f)));
            _bloom.maxIterations.Override(Mathf.Clamp(6 + extra, 2, 8));
        }

        // ---- NVENC ----
        // Whether the NVIDIA encoder works depends on the card, its driver and the ffmpeg build, so it is tried: ffmpeg
        // encodes a few black frames and throws them away (once per format, in the background).

        static readonly Dictionary<Codec, Task<bool>> Tried = new Dictionary<Codec, Task<bool>>();

        // constant quality on the GPU encoder, highest quality preset
        static string NvencArgs(Codec c, int quality) =>
            (c == Codec.HevcNvenc ? "-c:v hevc_nvenc -tag:v hvc1 " : "-c:v h264_nvenc ") +
            $"-preset p7 -tune hq -rc vbr -cq {quality} -b:v 0 -pix_fmt yuv420p -movflags +faststart ";

        /// <summary>Whether this PC can make the format; null while that is being tried (or without ffmpeg).</summary>
        public bool? CanEncode(Codec c)
        {
            if (c == Codec.H264) return true;
            if (!Tried.TryGetValue(c, out var task))
            {
                string exe = FindFfmpeg(ffmpegPath);
                if (exe == null) return null;
                Tried[c] = task = Task.Run(() => TryEncoder(exe, c));
            }
            return task.IsCompleted ? task.Result : (bool?)null;
        }

        static bool TryEncoder(string exe, Codec c)
        {
            try
            {
                // the mp4 options do not apply to the null output
                string args = NvencArgs(c, 20).Replace("-movflags +faststart ", "");
                var psi = new ProcessStartInfo(exe, "-hide_banner -loglevel error -f lavfi -i color=black:s=640x480:r=60 -frames:v 5 " + args + "-f null -")
                    { UseShellExecute = false, CreateNoWindow = true };
                using var p = Process.Start(psi);
                if (!p.WaitForExit(10000)) { try { p.Kill(); } catch { } return false; }
                return p.ExitCode == 0;
            }
            catch (Exception) { return false; }
        }

        // ---- ffmpeg ----

        /// <summary>The folder VRDMX.exe is in (in the editor: the Unity project's).</summary>
        public static string AppFolder => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

        /// <summary>ffmpeg.exe: the given path, then next to the app (also in the folder its zip unpacks to), then PATH (also the user's and machine's current PATH, so a fresh
        /// install is found without restarting Unity), then WinGet's package folder.</summary>
        static string FindFfmpeg(string configured)
        {
            if (!string.IsNullOrEmpty(configured)) return File.Exists(configured) ? configured : null;
            string own = Path.Combine(AppFolder, "ffmpeg.exe");
            if (File.Exists(own)) return own;
            foreach (var unpacked in Directory.GetDirectories(AppFolder, "ffmpeg*"))
                foreach (var f in Directory.GetFiles(unpacked, "ffmpeg.exe", SearchOption.AllDirectories))
                    return f;
            var dirs = new List<string>();
            foreach (var scope in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
            {
                string path = Environment.GetEnvironmentVariable("PATH", scope);
                if (!string.IsNullOrEmpty(path)) dirs.AddRange(path.Split(';'));
            }
            foreach (var d in dirs)
            {
                try
                {
                    string p = Path.Combine(d.Trim().Trim('"'), "ffmpeg.exe");
                    if (File.Exists(p)) return p;
                }
                catch (ArgumentException) { }
            }
            string winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(winget))
                foreach (var pkg in Directory.GetDirectories(winget, "*FFmpeg*"))
                    foreach (var f in Directory.GetFiles(pkg, "ffmpeg.exe", SearchOption.AllDirectories))
                        return f;
            return null;
        }

        [Serializable] class RenderInfo
        {
            public string recording, output, video, ffmpegLog;
            public int width, height, frameRate, frames, ffmpegExit;
            public double startLogTime, endLogTime, videoStart, videoEnd, rate, maxDriftMs;
            public int lateVideoFrames;
        }

        void WriteInfo(double end, int exitCode)
        {
            var info = new RenderInfo
            {
                recording = player.Folder, output = _output, video = player.VideoPath, ffmpegLog = _ffmpegLog,
                width = resolution.x, height = resolution.y, frameRate = frameRate, frames = _step, ffmpegExit = exitCode,
                startLogTime = StartTime, endLogTime = end,
                videoStart = player.VideoTimeAt(StartTime), videoEnd = player.VideoTimeAt(end),
                rate = player.SyncRate, maxDriftMs = _maxDrift * 1000, lateVideoFrames = _stalls,
            };
            try { File.WriteAllText(Path.ChangeExtension(_output, ".json"), JsonUtility.ToJson(info, true)); }
            catch (Exception e) { Debug.LogWarning("RENDER info: " + e.Message); }
        }
    }
}
