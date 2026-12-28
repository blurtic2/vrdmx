using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// Lights the cabinet model from the game's own lamp outputs, which MAME's vrdmx plugin sends back through
    /// MameLink. While lamps arrive, the game decides what glows (as on the real cabinet: attract-mode patterns,
    /// LAMP CHECK, sensor flashes). A lamp that is off has no glow at all. Without MAME every light stays off,
    /// except that the buttons glow while pressed.
    ///
    /// Output names come from MAME's ksys573 driver:
    ///   "red io N" / "blue io N" (N 0-11)  sensor lights; red + blue together look purple
    ///   "yellow spot light", "blue spot light", "pink spot light"  the three spotlights on top
    ///   "left 1p", "right 1p", "lamp0"  player 1 select left / right / start ("left 2p", "right 2p", "lamp1" for 2P)
    /// The sensor and spotlight mapping below was checked with the game's LAMP CHECK; it can be changed in the
    /// inspector.
    /// </summary>
    [DefaultExecutionOrder(150)]       // after SensorRig and PlayerButtons have set their own glow
    public class CabinetLamps : MonoBehaviour
    {
        public enum Band { Both, Lower, Upper }

        [Serializable]
        public class IoLamp
        {
            [Tooltip("Number in the output names \"red io N\" / \"blue io N\".")]
            public int io;
            [Tooltip("Sensor pod in the model, e.g. P1_UpperLeft (as in the Sensor_P1_UpperLeft marker).")]
            public string sensor;
            [Tooltip("Which light ring of the pod: Lower = band1, Upper = band2.")]
            public Band band;
            public IoLamp(int io, string sensor, Band band) { this.io = io; this.sensor = sensor; this.band = band; }
        }

        [Serializable]
        public class Spot
        {
            [Tooltip("Lamp output name in MAME.")]
            public string output;
            [Tooltip("Which spotlights of the model this lamp lights, counted from the player's left (0-4).")]
            public int[] slots;
            public Color color;
            public Spot(string output, Color color, params int[] slots) { this.output = output; this.color = color; this.slots = slots; }
        }

        public MameLink link;
        [Tooltip("The cabinet model. Found by name (\"Cabinet\") when left empty.")]
        public Transform cabinet;
        public PlayerButtons player1Buttons;
        public PlayerButtons player2Buttons;
        public SensorRig rig;
        [Tooltip("Off: no light the game turns on is shown (sensor rings, spotlights, buttons), as without MAME.")]
        public bool lightsOn = true;
        /// <summary>Set by a replay: used instead of lightsOn until it is set back to null.</summary>
        public bool? ReplayLights { get; set; }

        [Header("Sensor lights")]
        // colors and brightness tuned by the user in the play scene (2026-12-04)
        public Color red = new Color(1f, 0.11175196f, 0.09748411f);
        public Color blue = new Color(0.086274505f, 0.20652723f, 1f);
        [Range(0f, 10f)] public float onIntensity = 4f;
        public List<IoLamp> ioLamps = new List<IoLamp>
        {
            new IoLamp(0, "P1_UpperLeft", Band.Both), new IoLamp(1, "P1_UpperRight", Band.Both),
            new IoLamp(2, "P2_UpperLeft", Band.Both), new IoLamp(3, "P2_UpperRight", Band.Both),
            new IoLamp(4, "P1_LowerLeft", Band.Lower), new IoLamp(5, "P1_LowerLeft", Band.Upper),
            new IoLamp(6, "P1_LowerRight", Band.Lower), new IoLamp(7, "P1_LowerRight", Band.Upper),
            new IoLamp(8, "P2_LowerLeft", Band.Lower), new IoLamp(9, "P2_LowerLeft", Band.Upper),
            new IoLamp(10, "P2_LowerRight", Band.Lower), new IoLamp(11, "P2_LowerRight", Band.Upper),
        };

        [Header("Spotlights on top")]
        public List<Spot> spots = new List<Spot>
        {
            // the model has five, left to right: blue, pink, yellow, pink, blue (one lamp drives each pair)
            new Spot("blue spot light", new Color(0.3f, 0.5f, 1f), 0, 4),
            new Spot("pink spot light", new Color(1f, 0.34901965f, 0.45354858f), 1, 3),
            new Spot("yellow spot light", new Color(1f, 0.85f, 0.25f), 2),
        };
        [Range(0f, 10f)] public float spotLensIntensity = 4f;
        [Tooltip("Also cast real colored light from each spotlight toward the player.")]
        public bool castSpotLight = true;
        [Range(0f, 20f)] public float spotLightIntensity = 1.5f;
        [Range(1f, 10f)] public float spotLightRange = 5f;
        [Range(10f, 90f)] public float spotLightAngle = 45f;
        [Tooltip("Where the spotlights point, world space (around the player's chest).")]
        public Vector3 spotTarget = new Vector3(0f, 1.0f, -1.25f);

        [Header("Spotlight fade")]
        [Tooltip("Seconds from off to full brightness when the game turns a spotlight on (0 = instant).")]
        [Range(0f, 1f)] public float spotOnSeconds = 0.08f;
        [Tooltip("Seconds from full brightness to off when the game turns it off (0 = instant).")]
        [Range(0f, 1f)] public float spotOffSeconds = 0.13f;
        [Tooltip("Brightness over the fade (x: 0 = off, 1 = on); turning off runs it backward. The default (tuned by " +
                 "the user) rises steeply and settles gently at full, like a shutter snapping open; a straight line " +
                 "fades evenly.")]
        public AnimationCurve spotFadeCurve = new AnimationCurve(new Keyframe(0f, 0f, 2f, 2f), new Keyframe(1f, 1f, 0f, 0f));

        [Header("Buttons")]
        public bool driveButtons = true;

        /// <summary>True while the lights follow lamp values from MAME.</summary>
        public bool Live { get; private set; }

        static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        class Ring { public Material material; public string redName, blueName; }
        readonly List<Ring> _rings = new List<Ring>();
        readonly List<(Spot spot, Material lens, Light light)> _spots = new List<(Spot, Material, Light)>();
        readonly List<float> _spotLevel = new List<float>();     // 0 = off .. 1 = on, per entry in _spots
        bool _bound;

        void Start()
        {
            if (cabinet == null)
            {
                var go = GameObject.Find("Cabinet");
                if (go != null) cabinet = go.transform;
            }
            if (link == null) link = FindAnyObjectByType<MameLink>();
            if (rig == null) rig = FindAnyObjectByType<SensorRig>();
            Bind();
        }

        void Bind()
        {
            if (cabinet == null) return;
            _bound = true;
            var byName = new Dictionary<string, Renderer>();
            var lenses = new List<Renderer>();
            foreach (var r in cabinet.GetComponentsInChildren<Renderer>(true))
            {
                byName[r.name] = r;
                if (r.name.StartsWith("SpotLens_")) lenses.Add(r);
            }

            foreach (var lamp in ioLamps)
            {
                foreach (string suffix in lamp.band == Band.Both ? new[] { "_band1", "_band2" }
                                        : lamp.band == Band.Lower ? new[] { "_band1" } : new[] { "_band2" })
                {
                    if (!byName.TryGetValue(lamp.sensor + suffix, out var r))
                    {
                        Debug.LogWarning($"CabinetLamps: no {lamp.sensor}{suffix} in the cabinet");
                        continue;
                    }
                    var m = r.material;          // the same instance SensorZone glows when pressed
                    m.EnableKeyword("_EMISSION");
                    _rings.Add(new Ring { material = m, redName = $"red io {lamp.io}", blueName = $"blue io {lamp.io}" });
                }
            }

            // spotlights from the player's left (-x) to right
            lenses.Sort((a, b) => a.bounds.center.x.CompareTo(b.bounds.center.x));
            foreach (var spot in spots)
            foreach (int slot in spot.slots ?? Array.Empty<int>())
            {
                if (slot < 0 || slot >= lenses.Count) continue;
                var r = lenses[slot];
                var m = r.material;
                m.EnableKeyword("_EMISSION");
                var disc = spot.color;
                disc.a = m.GetColor("_BaseColor").a;              // see-through acrylic stays see-through
                m.SetColor("_BaseColor", disc);
                Light light = null;
                if (castSpotLight)
                {
                    var go = new GameObject($"SpotLight_{spot.output}");
                    go.transform.SetParent(r.transform, false);
                    go.transform.position = r.bounds.center;
                    go.transform.rotation = Quaternion.LookRotation(spotTarget - r.bounds.center);
                    light = go.AddComponent<Light>();
                    light.type = LightType.Spot;
                    light.color = spot.color;
                    light.shadows = LightShadows.None;
                    light.enabled = false;
                }
                _spots.Add((spot, m, light));
                _spotLevel.Add(0f);
            }
        }

        /// <summary>Moves a spotlight's level toward on or off at the fade speeds and returns its brightness (0-1).</summary>
        float FadeSpot(int i, bool on, float dt)
        {
            float level = _spotLevel[i];
            float seconds = on ? spotOnSeconds : spotOffSeconds;
            float step = seconds <= 0f ? 1f : dt / seconds;
            level = on ? Mathf.Min(1f, level + step) : Mathf.Max(0f, level - step);
            _spotLevel[i] = level;
            return Mathf.Clamp01(spotFadeCurve != null && spotFadeCurve.length > 0 ? spotFadeCurve.Evaluate(level) : level);
        }

        /// <summary>True during a video render: the lights move only by Step, not by the time its frames take.</summary>
        public bool Stepped { get; set; }

        void Update() { if (!Stepped) Step(Time.deltaTime); }

        /// <summary>Shows the lamps as they are now, the spotlights faded on by dt.</summary>
        public void Step(float dt)
        {
            if (!_bound) return;
            bool live = (ReplayLights ?? lightsOn) && link != null && link.Connected && link.Lamps.Count > 0;
            if (live != Live || !_offApplied)
            {
                Live = live;
                if (!live) AllOff();
            }
            if (!live) return;

            foreach (var ring in _rings)
            {
                bool r = link.Lamp(ring.redName) != 0, b = link.Lamp(ring.blueName) != 0;
                Color c = (r ? red : Color.black) + (b ? blue : Color.black);
                ring.material.SetColor(EmissionColorId, c * onIntensity);        // off: black, no glow
            }
            for (int i = 0; i < _spots.Count; i++)
            {
                var (spot, lens, light) = _spots[i];
                float b = FadeSpot(i, link.Lamp(spot.output) != 0, dt);         // 0 = off, 1 = full, eased in between
                lens.SetColor(EmissionColorId, spot.color * (spotLensIntensity * b));
                if (light != null)
                {
                    light.enabled = b > 0f && castSpotLight;
                    light.intensity = spotLightIntensity * b;
                    light.range = spotLightRange;
                    light.spotAngle = spotLightAngle;
                }
            }
            if (driveButtons)
            {
                // tested with LAMP CHECK: start is lamp0 for 1P, lamp1 for 2P
                SetButtons(player1Buttons, "left 1p", "right 1p", "lamp0");
                SetButtons(player2Buttons, "left 2p", "right 2p", "lamp1");
            }
        }

        void SetButtons(PlayerButtons b, string left, string right, string start)
        {
            if (b == null) return;
            b.LampLeft = link.Lamp(left) != 0;
            b.LampRight = link.Lamp(right) != 0;
            b.LampStart = link.Lamp(start) != 0;
        }

        bool _offApplied;

        /// <summary>No game lamps (MAME not connected, or the lights are off): every light off. The buttons go back to glowing while pressed.</summary>
        void AllOff()
        {
            _offApplied = true;
            foreach (var ring in _rings) ring.material.SetColor(EmissionColorId, Color.black);
            for (int i = 0; i < _spots.Count; i++)
            {
                var (_, lens, light) = _spots[i];
                lens.SetColor(EmissionColorId, Color.black);
                if (light != null) light.enabled = false;
                _spotLevel[i] = 0f;
            }
            foreach (var b in new[] { player1Buttons, player2Buttons })
                if (b != null) b.LampLeft = b.LampRight = b.LampStart = null;
        }
    }
}
