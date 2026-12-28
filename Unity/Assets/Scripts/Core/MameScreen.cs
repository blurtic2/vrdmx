using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// Shows the MAME screen on the cabinet's Screen. The vrdmx plugin sends the screen's pixels itself
    /// (MamePixelFeed), every frame and with its frame number, so the MAME window may be covered or minimized.
    /// </summary>
    public class MameScreen : MonoBehaviour
    {
        [Tooltip("The cabinet's Screen renderer. Found by name (\"Screen\") when left empty.")]
        public Renderer screen;
        [Tooltip("The input link, which asks the plugin for the pixels. Found when left empty.")]
        public MameLink link;
        [Header("Picture")]
        public bool flipX;
        public bool flipY;
        [Range(0.2f, 3f)] public float brightness = 1f;
        public Color noSignalColor = new Color(0.05f, 0.07f, 0.12f);

        /// <summary>MAME's picture is coming in.</summary>
        public bool Capturing => _feed != null && _feed.Connected && Time.unscaledTime - _lastFrameAt < 1f;

        /// <summary>One line for status displays: where the picture comes from and how it is doing.</summary>
        public string Status
        {
            get
            {
                if (link != null && link.Replaying) return Loc.T("recorded video", "녹화한 영상", "録画した動画");
                if (Capturing)
                    return Loc.T($"MAME direct {_tex.width}x{_tex.height}, {_fps:0} fps, upload {_uploadMs:0.00} ms, skipped {_feed.FramesSkipped}",
                                 $"MAME 직접 {_tex.width}x{_tex.height}, {_fps:0} fps, 업로드 {_uploadMs:0.00} ms, 건너뜀 {_feed.FramesSkipped}",
                                 $"MAME直接 {_tex.width}x{_tex.height}, {_fps:0} fps, アップロード {_uploadMs:0.00} ms, スキップ {_feed.FramesSkipped}");
                string why = link == null || !link.Connected
                    ? Loc.T("MAME not connected", "MAME 연결 안 됨", "MAME未接続")
                    : link.PluginVersion == null || !link.PluginHas("pixels")
                        ? (link.PluginVersion == null
                            ? Loc.T("the vrdmx plugin is too old for this (needs " + MameLink.ExpectedPluginVersion + ")",
                                    "vrdmx 플러그인이 예전 버전이라 안 됨 (" + MameLink.ExpectedPluginVersion + " 필요)",
                                    "vrdmxプラグインが古くて使えません (" + MameLink.ExpectedPluginVersion + " が必要)")
                            : Loc.T("this MAME cannot send its screen (use another version of MAME)",
                                    "이 MAME은 화면을 보낼 수 없음 (다른 버전의 MAME을 쓰세요)",
                                    "このMAMEは画面を送れません (別のバージョンのMAMEを使ってください)"))
                    : _feed != null && _feed.LastError != "" ? _feed.LastError
                    : Loc.T("waiting for pixels (is the plugin updated?)", "픽셀 기다리는 중 (플러그인이 최신인가요?)", "ピクセル待ち (プラグインは最新ですか?)");
                return Loc.T("MAME direct: ", "MAME 직접: ", "MAME直接: ") + why;
            }
        }

        /// <summary>Gets every frame MAME draws, for a recording (MamePixelFeed.FrameTap: called on another thread).</summary>
        public MamePixelFeed.FrameHandler FrameTap
        {
            get => _tap;
            set { _tap = value; if (_feed != null) _feed.FrameTap = value; }
        }
        MamePixelFeed.FrameHandler _tap;

        /// <summary>The texture the screen shows now (null while there is no picture).</summary>
        public Texture ShownTexture => _mat != null ? _mat.mainTexture : null;

        Material _mat;
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        MamePixelFeed _feed;
        Texture2D _tex;
        byte[] _pixels;
        float _nextRequest, _lastFrameAt, _fpsWindowStart, _fps, _uploadMs;
        int _fpsCount;
        readonly System.Diagnostics.Stopwatch _watch = new System.Diagnostics.Stopwatch();

        void Start()
        {
            if (link == null) link = FindAnyObjectByType<MameLink>();
            if (screen == null)
            {
                var go = GameObject.Find("Screen");
                if (go != null) screen = go.GetComponent<Renderer>();
            }
            if (screen == null) { Debug.LogWarning("MameScreen: no Screen renderer"); enabled = false; return; }
            _mat = screen.material;                       // own instance
            ShowNoSignal();
        }

        void OnDisable() => StopFeed();

        void OnDestroy()
        {
            StopFeed();
            if (_tex != null) Destroy(_tex);
        }

        void Update()
        {
            if (_mat != null) UpdatePicture();
        }

        /// <summary>Keeps the pixels coming; true when _pixels has a new frame.</summary>
        bool Receive(out int w, out int h, out int length)
        {
            if (_feed == null)
            {
                int port = (link != null ? link.port : 25731) + 1;
                _feed = new MamePixelFeed(port) { FrameTap = _tap };
                _feed.Start();
                _nextRequest = 0f;
            }
            // ask while no frames come in: the plugin forgets when MAME restarts or the link reconnects (for
            // example after Unity was paused), and each ask opens a fresh listening socket (one that took a
            // connection stops listening once it closes) and drops a stale connection, which then reconnects
            bool stalled = !_feed.Connected || Time.unscaledTime - _lastFrameAt > 1.5f ||
                           // or in the format without MAME's clock although the plugin knows it
                           !_feed.HasClock && link != null && link.PluginHas("sound");
            if (stalled && Time.unscaledTime >= _nextRequest && link != null)
            {
                _nextRequest = Time.unscaledTime + (link.RequestPixels(true) ? 2f : 0.2f);
            }

            if (!_feed.TakeLatest(ref _pixels, out w, out h, out _, out length)) return false;
            _lastFrameAt = Time.unscaledTime;
            return true;
        }

        void UpdatePicture()
        {
            if (Receive(out int w, out int h, out int length))
            {
                _watch.Restart();
                if (_tex == null || _tex.width != w || _tex.height != h)
                {
                    if (_tex != null) Destroy(_tex);
                    // B, G, R, A in memory, which is MAME's 32-bit pixel as a little-endian ARGB word
                    _tex = new Texture2D(w, h, TextureFormat.BGRA32, false) { name = "MAME Direct", wrapMode = TextureWrapMode.Clamp };
                }
                var data = _tex.GetPixelData<byte>(0);
                Unity.Collections.NativeArray<byte>.Copy(_pixels, 0, data, 0, Mathf.Min(length, data.Length));
                _tex.Apply(false);
                _watch.Stop();
                _uploadMs = Mathf.Lerp(_uploadMs, (float)_watch.Elapsed.TotalMilliseconds, 0.1f);
                _fpsCount++;
            }
            if (Time.unscaledTime - _fpsWindowStart >= 1f)
            {
                _fps = _fpsCount / (Time.unscaledTime - _fpsWindowStart);
                _fpsCount = 0;
                _fpsWindowStart = Time.unscaledTime;
            }

            if (_tex == null || !Capturing) { ShowNoSignal(); return; }
            _mat.mainTexture = _tex;
            _mat.SetColor(BaseColorId, Color.white * brightness);
            // rows arrive top row first, while the screen's UV v runs bottom to top
            float su = 1f, ou = 0f, sv = -1f, ov = 1f;
            if (flipX) { ou += su; su = -su; }
            if (flipY) { ov += sv; sv = -sv; }
            _mat.mainTextureScale = new Vector2(su, sv);
            _mat.mainTextureOffset = new Vector2(ou, ov);
        }

        void StopFeed()
        {
            if (_feed == null) return;
            if (link != null) link.RequestPixels(false);
            _feed.Dispose();
            _feed = null;
        }

        void ShowNoSignal()
        {
            if (_mat == null) return;
            _mat.mainTexture = null;
            _mat.mainTextureScale = Vector2.one;
            _mat.mainTextureOffset = Vector2.zero;
            _mat.SetColor(BaseColorId, noSignalColor);
        }
    }
}
