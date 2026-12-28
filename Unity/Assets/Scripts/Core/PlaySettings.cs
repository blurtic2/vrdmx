using System;
using System.IO;
using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// The player's settings (cabinet height and lights, judgment zones, arm length and look, language, graphics
    /// quality), kept in a file between runs.
    /// It holds no values of its own: the properties read and write the components' fields directly, so the
    /// settings menu, the inspector and this file always agree. When anything changes (from the menu or the
    /// inspector) the file is written a moment later.
    ///
    /// File: Application.persistentDataPath/settings.json. Loaded once at start; values missing from the file keep
    /// the scene's values. Reset To Defaults goes back to the scene's values as they were at start.
    ///
    /// Added at runtime when the scene has a SensorRig and no PlaySettings, together with the menu (PlayMenu).
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class PlaySettings : MonoBehaviour
    {
        public SensorRig rig;
        public ArmEstimator arms;
        public CabinetLift lift;
        public StandInFront stand;
        public CabinetLamps lamps;

        [Serializable]
        public class Data
        {
            public int version = 4;             // 2: judgment zones default to 3 cm (were 8); 3: arms 7 cm (were 9); 4: zones 5 cm (were 3)
            public float cabinetHeight;
            public bool showZones;
            public float zoneThickness;
            public bool cabinetLights = true;
            public bool armsBlock = true;
            public float armThickness, handWidth;
            public float armLength;
            public bool armLengthSet;           // the player set it (slider, measuring, height button)
            public float eyeHeightMax;          // until then: the highest steady eye height seen, for the estimate
            public bool armPromptShown;         // the first-run "measure your arms?" question was asked
            public string armLook = "glow";
            public string language = "system";
            public string graphics = "";        // desktop mode: low / medium / high; missing: picked for this PC on the first run
            public string graphicsVR = "";      // the same in VR
        }

        Data _defaults;
        string _saved;
        float _changedAt = -1f, _nextCheck;

        public static string FilePath => Path.Combine(Application.persistentDataPath, "settings.json");

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AttachToScene()
        {
            if (FindAnyObjectByType<PlaySettings>(FindObjectsInactive.Include) != null) return;
            if (FindAnyObjectByType<SensorRig>() == null) return;          // not the play scene
            var go = new GameObject("Play Settings");
            go.AddComponent<PlaySettings>();
            go.AddComponent<PlayMenu>();
        }

        void Awake()
        {
            if (rig == null) rig = FindAnyObjectByType<SensorRig>();
            if (arms == null) arms = FindAnyObjectByType<ArmEstimator>();
            if (stand == null) stand = FindAnyObjectByType<StandInFront>();
            if (lamps == null) lamps = FindAnyObjectByType<CabinetLamps>();
            if (lift == null) lift = FindAnyObjectByType<CabinetLift>();
            if (lift == null) lift = gameObject.AddComponent<CabinetLift>();

            (_hadRig, _hadArms, _hadLift, _hadLamps) = (rig != null, arms != null, lift != null, lamps != null);
            _graphics = _graphicsVR = GraphicsQuality.Guess();      // the first run's choice (and Restore defaults')
            GraphicsQuality.Apply(Graphics);
            _defaults = Read();
            Load();
            _saved = JsonUtility.ToJson(Read(), true);
        }

        // ---- the settings (each one reads and writes the component directly) ----

        public float CabinetHeight
        {
            get => lift != null ? lift.height : 0f;
            set { if (lift != null) lift.height = Mathf.Clamp(value, CabinetLift.MinHeight, CabinetLift.MaxHeight); }
        }

        public bool ShowZones
        {
            get => rig != null && rig.showBoxes;
            set { if (rig != null) rig.showBoxes = value; }
        }

        /// <summary>Width and depth of every judgment column (m).</summary>
        public float ZoneThickness
        {
            get => rig != null ? rig.columnThickness : 0.05f;
            set { if (rig != null) rig.columnThickness = Mathf.Clamp(value, 0.02f, 0.30f); }
        }

        /// <summary>The lights the game turns on: sensor rings, spotlights and buttons.</summary>
        public bool CabinetLights
        {
            get => lamps == null || lamps.lightsOn;
            set { if (lamps != null) lamps.lightsOn = value; }
        }

        public bool ArmsBlock
        {
            get => arms == null || arms.blockSensors;
            set { if (arms != null) arms.blockSensors = value; }
        }

        public const float MinArmThickness = 0.02f, MaxArmThickness = 0.16f;

        /// <summary>Thickness (diameter, m) of the arms that cover the sensors; the drawn arms do not change.</summary>
        public float ArmThickness
        {
            get => arms != null ? arms.armRadius * 2f : 0.07f;
            set { if (arms != null) arms.armRadius = Mathf.Clamp(value, MinArmThickness, MaxArmThickness) * 0.5f; }
        }

        /// <summary>Show the judgment zones for now, even when they are turned off (while the menu is open).</summary>
        public void PreviewZones(bool show) { if (rig != null) rig.previewBoxes = show; }

        public const float MinHandWidth = 0.06f, MaxHandWidth = 0.24f;

        /// <summary>How far the disc at each hand that covers the sensors reaches across, along the palm (diameter,
        /// m). Its thickness is fixed (HandProbe).</summary>
        public float HandWidth
        {
            get => Hands.Length > 0 && Hands[0] != null ? Hands[0].width : 0.13f;
            set
            {
                float w = Mathf.Clamp(value, MinHandWidth, MaxHandWidth);
                foreach (var h in Hands) if (h != null) h.width = w;
            }
        }

        HandProbe[] _hands;
        HandProbe[] Hands => _hands ??= FindObjectsByType<HandProbe>(FindObjectsInactive.Include, FindObjectsSortMode.None);

        /// <summary>Show what covers the sensors, at its real size: the arms and the disc at each hand (the
        /// menu's advanced tab).</summary>
        public void PreviewArms(bool show)
        {
            if (arms == null || rig == null || show == arms.showJudgment) return;
            arms.judgmentMaterial = rig.zoneMaterial;
            arms.showJudgment = show;
            foreach (var h in Hands) if (h != null) h.ShowJudgment(show, rig.zoneMaterial);
        }

        public const float MinArmLength = 0.40f, MaxArmLength = 0.80f;
        // the upper arm's share of shoulder-to-wrist (about 0.186 and 0.146 of body height)
        const float UpperArmShare = 0.56f;

        /// <summary>Shoulder to wrist, m: the drawn arms and the arms that cover the sensors.</summary>
        public float ArmLength
        {
            get => arms != null ? arms.upperArmLength + arms.forearmLength : 0.58f;
            set
            {
                if (arms == null) return;
                float v = Mathf.Clamp(value, MinArmLength, MaxArmLength);
                // unchanged: keep the scene's own split between upper arm and forearm
                if (Mathf.Abs(v - (arms.upperArmLength + arms.forearmLength)) < 0.0005f) return;
                arms.upperArmLength = v * UpperArmShare;
                arms.forearmLength = v - arms.upperArmLength;
            }
        }

        public bool CanMeasureArms => arms != null && arms.head != null && arms.leftHand != null &&
                                      arms.rightHand != null && XRState.Running;

        /// <summary>True once the player set the arm length (slider, measuring, height button). Until then it is
        /// estimated from the highest steady eye height seen, so starting seated does not leave it short.</summary>
        public bool ArmLengthSet { get; private set; }

        /// <summary>Whether the first-run question about measuring the arms was asked already.</summary>
        public bool ArmPromptShown { get; set; }

        float _eyeMax, _eyeSmooth = -1f;

        /// <summary>The arm length the player chose: kept, and no longer estimated.</summary>
        public void SetArmLengthByPlayer(float meters)
        {
            ArmLength = meters;
            ArmLengthSet = true;
        }

        /// <summary>The eye height above the floor (the XR origin the head is tracked in), or -1.</summary>
        float EyeHeight()
        {
            if (!CanMeasureArms) return -1f;
            var origin = arms.head.parent != null && arms.head.parent.parent != null ? arms.head.parent.parent : arms.head.root;
            float eye = arms.head.position.y - origin.position.y;
            return eye >= 1.0f && eye <= 2.2f ? eye : -1f;
        }

        // shoulder to wrist is about a third of body height; the eyes are at about 0.936 of it
        static float ArmLengthForEye(float eye) => Mathf.Clamp(eye / 0.936f * 0.332f, MinArmLength, MaxArmLength);

        /// <summary>Arm length from the eye height now, or -1.</summary>
        public float ArmLengthFromHeight()
        {
            float eye = EyeHeight();
            return eye > 0f ? ArmLengthForEye(eye) : -1f;
        }

        /// <summary>Until the player sets the arm length: follow the highest steady eye height (smoothed over a
        /// second or so, and only with the head about level, so lifting the headset on does not count).</summary>
        void EstimateArmLength()
        {
            if (ArmLengthSet) return;
            float eye = EyeHeight();
            if (eye < 0f) { _eyeSmooth = -1f; return; }
            float pitch = Vector3.Angle(arms.head.forward, Vector3.ProjectOnPlane(arms.head.forward, Vector3.up));
            if (pitch > 35f) return;
            _eyeSmooth = _eyeSmooth < 0f ? eye : Mathf.Lerp(_eyeSmooth, eye, 1f - Mathf.Exp(-Time.unscaledDeltaTime / 1.2f));
            if (_eyeSmooth < 1.2f || _eyeSmooth <= _eyeMax + 0.005f) return;
            _eyeMax = Mathf.Min(_eyeSmooth, 2.1f);
            ArmLength = ArmLengthForEye(_eyeMax);
        }

        /// <summary>For measuring: each hand's distance from its shoulder to its wrist now, and whether both arms
        /// point forward (ahead of the shoulders, not to the sides or down).</summary>
        public bool ArmReach(out float left, out float right, out bool forward)
        {
            left = right = 0f;
            forward = false;
            if (!CanMeasureArms) return false;
            var holo = arms.GetComponent<HoloArms>();
            Vector3 Wrist(bool l, Transform grip)
            {
                if (holo != null && holo.TryGetWrist(l, out var w)) return w;
                return grip.position - grip.forward * 0.07f;       // the wrist sits a little behind the grip
            }
            Vector3 lw = Wrist(true, arms.leftHand), rw = Wrist(false, arms.rightHand);
            left = Vector3.Distance(arms.LeftShoulder, lw);
            right = Vector3.Distance(arms.RightShoulder, rw);
            Vector3 fwd = Vector3.ProjectOnPlane(arms.head.forward, Vector3.up).normalized;
            forward = Vector3.Dot((lw - arms.LeftShoulder).normalized, fwd) > 0.75f &&
                      Vector3.Dot((rw - arms.RightShoulder).normalized, fwd) > 0.75f;
            return true;
        }

        /// <summary>How the hands and arms look: flat anime-style blue or a glowing blue.</summary>
        public HoloShapes.Look ArmLook
        {
            get => HoloShapes.Style;
            set => HoloShapes.Style = value;
        }

        GraphicsQuality.Level _graphics, _graphicsVR;

        /// <summary>The graphics quality of the mode the app is in: VR and desktop mode each keep their own.</summary>
        public GraphicsQuality.Level Graphics
        {
            get => XRState.Running ? _graphicsVR : _graphics;
            set
            {
                if (XRState.Running) _graphicsVR = value; else _graphics = value;
                ApplyGraphics();
            }
        }

        /// <summary>Also every frame: the headset can start or stop while the app runs.</summary>
        void ApplyGraphics() { if (Graphics != GraphicsQuality.Current) GraphicsQuality.Apply(Graphics); }

        public Loc.Language Language
        {
            get => Loc.Choice;
            set => Loc.Choice = value;
        }

        public bool CanRecenter => stand != null && XRState.Running;

        public void Recenter() { if (stand != null) stand.Recenter(); }

        /// <summary>What each setting goes back to: the scene's values, and the graphics quality picked for this PC.</summary>
        public Data Defaults => _defaults;
        public HoloShapes.Look DefaultArmLook => ToLook(_defaults.armLook);
        public GraphicsQuality.Level DefaultGraphics => GraphicsQuality.TryParse(_defaults.graphics, out var g) ? g : Graphics;

        static HoloShapes.Look ToLook(string s) => s == "glow" ? HoloShapes.Look.Glow : HoloShapes.Look.Flat;

        public void ResetToDefaults()
        {
            bool asked = ArmPromptShown;          // the first-run question stays answered
            Apply(_defaults);
            ArmPromptShown = asked;
        }

        // ---- reading, writing, saving ----

        Data Read() => new Data
        {
            cabinetHeight = CabinetHeight, showZones = ShowZones, zoneThickness = ZoneThickness,
            cabinetLights = CabinetLights,
            armsBlock = ArmsBlock, armThickness = ArmThickness, handWidth = HandWidth,
            armLength = ArmLength,
            armLengthSet = ArmLengthSet, eyeHeightMax = _eyeMax, armPromptShown = ArmPromptShown,
            armLook = ArmLook == HoloShapes.Look.Glow ? "glow" : "flat",
            language = Language == Loc.Language.English ? "en" : Language == Loc.Language.Korean ? "ko"
                     : Language == Loc.Language.Japanese ? "ja" : "system",
            graphics = GraphicsQuality.ToKey(_graphics), graphicsVR = GraphicsQuality.ToKey(_graphicsVR),
        };

        void Apply(Data d)
        {
            CabinetHeight = d.cabinetHeight;
            ShowZones = d.showZones;
            ZoneThickness = d.zoneThickness;
            CabinetLights = d.cabinetLights;
            ArmsBlock = d.armsBlock;
            if (d.armThickness > 0f) ArmThickness = d.armThickness;
            if (d.handWidth > 0f) HandWidth = d.handWidth;
            if (d.armLength > 0f) ArmLength = d.armLength;
            ArmLengthSet = d.armLengthSet;
            _eyeMax = d.eyeHeightMax;
            _eyeSmooth = -1f;
            ArmPromptShown = d.armPromptShown;
            ArmLook = ToLook(d.armLook);
            Language = d.language == "en" ? Loc.Language.English : d.language == "ko" ? Loc.Language.Korean
                     : d.language == "ja" ? Loc.Language.Japanese : Loc.Language.System;
            if (GraphicsQuality.TryParse(d.graphics, out var g)) _graphics = g;
            if (GraphicsQuality.TryParse(d.graphicsVR, out var v)) _graphicsVR = v;
            ApplyGraphics();
        }

        void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                // start from the scene's values, so a field the file lacks keeps them
                string json = File.ReadAllText(FilePath);
                var d = Read();
                JsonUtility.FromJsonOverwrite(json, d);
                // a file from before "armLengthSet" existed: a length other than the scene's was set by the player
                if (!json.Contains("\"armLengthSet\"") && json.Contains("\"armLength\"") &&
                    Mathf.Abs(d.armLength - _defaults.armLength) > 0.002f)
                    d.armLengthSet = true;
                // a file from before VR had its own graphics quality: the one it has was used for both
                if (!json.Contains("\"graphicsVR\"")) d.graphicsVR = d.graphics;
                // values saved as they were by default back then: take the new defaults
                if (d.version < 2 && Mathf.Abs(d.zoneThickness - 0.08f) < 0.0005f) d.zoneThickness = _defaults.zoneThickness;
                if (d.version < 3 && Mathf.Abs(d.armThickness - 0.09f) < 0.0005f) d.armThickness = _defaults.armThickness;
                if (d.version < 4 && Mathf.Abs(d.zoneThickness - 0.03f) < 0.0005f) d.zoneThickness = _defaults.zoneThickness;
                Apply(d);
                Debug.Log("SETTINGS loaded " + FilePath);
            }
            catch (Exception e) { Debug.LogWarning("SETTINGS could not read " + FilePath + ": " + e.Message); }
        }

        /// <summary>False while the scene is being taken down: once the hands, arms or sensors are gone, the
        /// properties only answer with stand-in values, which must not replace the player's in the file.</summary>
        bool PartsAlive()
        {
            if (_hadRig && rig == null || _hadArms && arms == null || _hadLift && lift == null || _hadLamps && lamps == null)
                return false;
            foreach (var h in Hands) if (h == null) return false;
            return true;
        }

        bool _hadRig, _hadArms, _hadLift, _hadLamps;

        void Save()
        {
            if (!PartsAlive()) return;
            string json = JsonUtility.ToJson(Read(), true);
            if (json == _saved) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, json);
                _saved = json;
            }
            catch (Exception e) { Debug.LogWarning("SETTINGS could not write " + FilePath + ": " + e.Message); }
        }

        void Update()
        {
            EstimateArmLength();
            ApplyGraphics();

            // save once the values have rested for a moment (a slider being dragged writes only at the end)
            if (Time.unscaledTime < _nextCheck) return;
            _nextCheck = Time.unscaledTime + 0.25f;
            if (PartsAlive() && JsonUtility.ToJson(Read(), true) != _saved)
            {
                if (_changedAt < 0f) _changedAt = Time.unscaledTime;
                else if (Time.unscaledTime - _changedAt > 0.75f) { Save(); _changedAt = -1f; }
            }
            else _changedAt = -1f;
        }

        void OnApplicationQuit() => Save();
        void OnDestroy() => Save();
    }
}
