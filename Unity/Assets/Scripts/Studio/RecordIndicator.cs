using UnityEngine;
using UnityEngine.UI;

namespace VRDanceManiax
{
    /// <summary>
    /// Shows the recording state inside the headset: a sign on the silver lamp cover above the monitor, where
    /// the player is looking anyway (or, with Follow Head, low in the view).
    ///   holding the left stick:  "REC start 60%" / "REC stop 60%" (yellow)
    ///   recording:               "● REC 01:23" (red), plus why the game video is missing
    ///   ending (end sync mark):  "REC ending..." (grey)
    /// Nothing is shown otherwise, in desktop mode (the HUD there says the same) or during a replay, so it never
    /// ends up in a replay or in the cameras that render one.
    /// Added to MotionRecorder's object automatically.
    /// </summary>
    [DefaultExecutionOrder(1100)]        // after MotionRecorder has updated its state
    public class RecordIndicator : MonoBehaviour
    {
        public MotionRecorder recorder;
        [Tooltip("Off: on the lamp cover above the monitor. On: low in the view, moving with the head.")]
        public bool followHead = false;
        [Tooltip("Show it without a headset too, to adjust the place in desktop mode.")]
        public bool showInDesktop = false;

        [Header("On the cabinet")]
        [Tooltip("The part the sign is attached to. Empty: the cabinet's LampHood, found at start.")]
        public Transform panel;
        [Tooltip("Middle of the sign, in the part's own space (m): the middle of the cover's sloped front.")]
        public Vector3 panelPosition = new Vector3(0f, 1.561f, -0.328f);
        [Tooltip("Lean of the sign (degrees), the same as the cover's front.")]
        [Range(0f, 90f)] public float panelTilt = 20f;
        [Tooltip("Width and height of the sign (m). The cover's front is 0.50 x 0.09.")]
        public Vector2 panelSize = new Vector2(0.46f, 0.072f);

        [Header("Follow head")]
        [Tooltip("The headset camera. Empty: the recorder's Head.")]
        public Transform head;
        [Tooltip("Where the text sits relative to the eyes (m): x right, y up, z ahead.")]
        public Vector3 offset = new Vector3(0f, -0.17f, 0.6f);
        [Tooltip("Height of the sign (m) at that distance.")]
        [Range(0.01f, 0.08f)] public float headSignHeight = 0.03f;

        [Header("Look")]
        [Range(0.1f, 1f)] public float opacity = 1f;
        [Tooltip("Darkness of the plate behind the text; the bare metal is too bright to read on.")]
        [Range(0f, 1f)] public float plateOpacity = 1f;

        RectTransform _sign;
        Image _plate;
        Text _text;
        const float PixelsPerMetre = 2000f;

        void Awake()
        {
            if (recorder == null) recorder = GetComponent<MotionRecorder>();
            if (panel == null)
            {
                var hood = GameObject.Find("LampHood");
                if (hood != null) panel = hood.transform;
            }
        }

        void Build()
        {
            var go = new GameObject("Record Indicator", typeof(Canvas));
            go.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            _sign = (RectTransform)go.transform;

            _plate = new GameObject("Plate").AddComponent<Image>();
            Fill(_plate.rectTransform, 0f);
            _text = new GameObject("Text").AddComponent<Text>();
            Fill(_text.rectTransform, 0.08f);
            _text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            _text.alignment = TextAnchor.MiddleCenter;
            _text.horizontalOverflow = HorizontalWrapMode.Wrap;
            _text.resizeTextForBestFit = true;       // a long message (why there is no video) gets smaller
            _text.resizeTextMinSize = 20;
            _text.resizeTextMaxSize = 110;
        }

        /// <summary>Stretches over the sign, leaving a margin (part of the sign's height).</summary>
        void Fill(RectTransform rect, float margin)
        {
            rect.SetParent(_sign, false);
            rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one;
            Vector2 inset = Vector2.one * (margin * panelSize.y * PixelsPerMetre);
            rect.offsetMin = inset; rect.offsetMax = -inset;
        }

        void LateUpdate()
        {
            if (head == null && recorder != null) head = recorder.head;
            string line = Line(out Color color);
            Transform parent = followHead ? head : panel;
            bool show = line != null && parent != null && (XRState.Running || showInDesktop);
            if (!show) { if (_sign != null) _sign.gameObject.SetActive(false); return; }
            if (_sign == null) Build();

            if (_sign.parent != parent) _sign.SetParent(parent, false);
            _sign.sizeDelta = panelSize * PixelsPerMetre;
            _sign.localPosition = followHead ? offset : panelPosition;
            _sign.localRotation = followHead ? Quaternion.identity : Quaternion.Euler(panelTilt, 0f, 0f);
            _sign.localScale = Vector3.one * ((followHead ? headSignHeight / panelSize.y : 1f) / PixelsPerMetre);
            color.a = opacity;
            _text.color = color;
            _text.text = line;
            _plate.color = new Color(0.02f, 0.02f, 0.03f, plateOpacity);
            _sign.gameObject.SetActive(true);
        }

        string Line(out Color color)
        {
            color = Color.white;
            if (recorder == null || !recorder.isActiveAndEnabled) return null;     // off during a replay
            if (recorder.HoldProgress > 0f)
            {
                color = new Color(1f, 0.85f, 0.3f);
                int p = Mathf.RoundToInt(recorder.HoldProgress * 100f);
                return recorder.Recording ? Loc.T($"REC stop {p}%", $"REC 끝 {p}%", $"REC 終了 {p}%")
                                          : Loc.T($"REC start {p}%", $"REC 시작 {p}%", $"REC 開始 {p}%");
            }
            if (!recorder.Recording) return null;
            color = new Color(1f, 0.3f, 0.3f);
            int s = (int)recorder.Seconds;
            string line = $"● REC {s / 60:00}:{s % 60:00}";
            string game = recorder.GameVideoState;
            if (game != "" && game != "recording" && game != "waiting") line += Loc.T("\nno video: ", "\n영상 없음: ", "\n動画なし: ") + game;
            return line;
        }

        void OnDisable() { if (_sign != null) _sign.gameObject.SetActive(false); }

        void OnDestroy() { if (_sign != null) Destroy(_sign.gameObject); }
    }
}
