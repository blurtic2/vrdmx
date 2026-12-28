using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// Puts a judgment column (SensorZone) under each of the cabinet's 8 sensors and keeps their sizes in sync with
    /// the values below, so they can be tuned in the inspector while playing.
    /// Every sensor detects what is below it:
    ///  - upper sensor: the column from under the upper sensor down to the top of the lower sensor below it
    ///  - lower sensor: the column from under the lower sensor down to the floor, wherever the cabinet's height is set
    /// Later, the input sender listens to SensorChanged.
    /// </summary>
    [DefaultExecutionOrder(100)]     // after the hands (HandProbe -50) and arms (ArmEstimator 50) have moved
    public class SensorRig : MonoBehaviour
    {
        [Tooltip("The imported cabinet model. Sensor points are its children named Sensor_P1_UpperLeft etc.")]
        public Transform cabinet;

        [Header("Judgment columns (meters)")]
        [Tooltip("Thickness of every judgment column (its width and depth). Thinner columns release sooner when " +
                 "the hand or arm pulls out, which helps with notes in quick succession.")]
        [Range(0.02f, 0.30f)] public float columnThickness = 0.05f;
        [Tooltip("Gap between a sensor and the start (and, for upper columns, the end) of a column.")]
        [Range(0f, 0.2f)] public float gapFromSensor = 0.005f;
        [Tooltip("A detected press stays on at least this long, so a quick swipe still reaches the game for a few " +
                 "frames (MAME runs at 60 frames per second, 16.7 ms each: 0.035 s is always read at least twice).")]
        [Range(0f, 0.2f)] public float minPressSeconds = 0.035f;
        [Tooltip("Shift every box forward (toward the player, +) or back (-), e.g. to match where hands really go.")]
        [Range(-0.2f, 0.2f)] public float forwardShift = 0f;

        [Header("Look")]
        public bool showBoxes = false;
        /// <summary>Show the boxes for now, whatever showBoxes says (while the settings menu is open).</summary>
        [NonSerialized] public bool previewBoxes;
        public Material zoneMaterial;

        // set by a replay, which wins over the player's settings above until EndReplay
        [NonSerialized] public bool replayBoxes;
        /// <summary>Column thickness the recording was played with (null: not known, the setting above).</summary>
        [NonSerialized] public float? replayThickness;
        int? _recorded;

        /// <summary>The state sent to MAME at this moment of a recording: the columns show these presses. Checking the hands
        /// again would show others, as the cabinet stands elsewhere in a replay and the arms are not recorded.</summary>
        public void ShowRecorded(int input)
        {
            _recorded = input;
            foreach (var z in Zones) z.ShowRecorded((input & MameLink.SensorMask(z)) != 0);
        }

        public void EndReplay()
        {
            if (_recorded != null) ShowRecorded(0);
            _recorded = null;
            replayBoxes = false;
            replayThickness = null;
        }

        /// <summary>Half the sensor drum height (the model's pod_half_h): the box starts this far from the sensor point.</summary>
        const float SensorHalfHeight = 0.048f;
        /// <summary>World height of the floor the player stands on. CabinetLift moves the cabinet, never the floor.</summary>
        const float FloorY = 0f;

        public readonly List<SensorZone> Zones = new List<SensorZone>();

        /// <summary>Raised when any sensor is covered or uncovered (zone, pressed).</summary>
        public event Action<SensorZone, bool> SensorChanged;

        void Awake() => Build();

        /// <summary>Creates the zones. Safe to call again; old zones are removed.</summary>
        public void Build()
        {
            foreach (var z in Zones) if (z != null) DestroySafe(z.gameObject);
            Zones.Clear();
            _sensorPoints.Clear();
            if (cabinet == null) { Debug.LogWarning("SensorRig: no cabinet assigned"); return; }

            var all = cabinet.GetComponentsInChildren<Transform>(true);
            foreach (var t in all)
            {
                if (!t.name.StartsWith("Sensor_")) continue;
                string id = t.name.Substring("Sensor_".Length);      // P1_UpperLeft
                var go = new GameObject($"Zone_{id}");
                go.transform.SetParent(transform, false);
                go.transform.SetPositionAndRotation(t.position, Quaternion.identity);
                var zone = go.AddComponent<SensorZone>();
                zone.player = id.StartsWith("P2") ? 2 : 1;
                zone.row = id.Contains("Upper") ? SensorRow.Upper : SensorRow.Lower;
                zone.side = id.EndsWith("Left") ? SensorSide.Left : SensorSide.Right;
                if (zoneMaterial != null) zone.CreateVisual(zoneMaterial);

                zone.Changed += (z, pressed) => SensorChanged?.Invoke(z, pressed);
                Zones.Add(zone);
                _sensorPoints.Add(t);
            }
            ApplySizes();
        }

        /// <summary>The sensor point on the cabinet for each zone (same order as Zones).</summary>
        readonly List<Transform> _sensorPoints = new List<Transform>();

        /// <summary>Where a zone's sensor is right now (the zone itself follows once per frame).</summary>
        public Vector3 SensorPoint(SensorZone zone)
        {
            int i = Zones.IndexOf(zone);
            return i >= 0 && i < _sensorPoints.Count && _sensorPoints[i] != null ? _sensorPoints[i].position : zone.transform.position;
        }

        void Update()
        {
            // the zones follow their sensors, so moving the cabinet (CabinetLift) moves the judgment too
            for (int i = 0; i < Zones.Count && i < _sensorPoints.Count; i++)
                if (Zones[i] != null && _sensorPoints[i] != null && Zones[i].transform.position != _sensorPoints[i].position)
                    Zones[i].transform.position = _sensorPoints[i].position;
            ApplySizes();
            if (_recorded != null) return;
            // collider positions normally reach the physics engine only at the next fixed step; sync them now so the
            // checks below see where the hands and arms are this frame
            Physics.SyncTransforms();
            float now = Time.time;
            foreach (var z in Zones) z.Evaluate(now, minPressSeconds);
        }

        void ApplySizes()
        {
            foreach (var z in Zones)
            {
                float top = SensorHalfHeight + gapFromSensor;     // distance below the sensor point where the column starts
                float length;
                Vector2 xz = Vector2.one * (_recorded != null && replayThickness != null ? replayThickness.Value : columnThickness);
                if (z.row == SensorRow.Upper)
                {
                    // down to the top of the lower sensor on the same side
                    var below = Find(z.player, SensorRow.Lower, z.side);
                    float lowerTop = below != null ? below.transform.position.y + SensorHalfHeight + gapFromSensor : 0f;
                    length = Mathf.Max(0.02f, z.transform.position.y - top - lowerTop);
                }
                else
                {
                    length = Mathf.Max(0.02f, z.transform.position.y - top - FloorY);
                }
                // the cabinet faces -Z in Unity, so "toward the player" is -Z
                z.Configure(new Vector3(xz.x, length, xz.y), new Vector3(0f, -(top + length * 0.5f), -forwardShift));
                z.SetVisualVisible(_recorded != null ? replayBoxes : showBoxes || previewBoxes);
            }
        }

        public SensorZone Find(int player, SensorRow row, SensorSide side) =>
            Zones.Find(z => z.player == player && z.row == row && z.side == side);

        static void DestroySafe(GameObject go)
        {
            if (Application.isPlaying) Destroy(go); else DestroyImmediate(go);
        }
    }
}
