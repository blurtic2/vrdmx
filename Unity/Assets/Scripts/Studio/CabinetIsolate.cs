using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace VRDanceManiax
{
    /// <summary>
    /// Replay only: hides the cabinet except the parts a front camera needs (the button panels, the sensors and the
    /// frames that hold them), so a shot from in front of the cabinet looks at the avatar instead of the cabinet's
    /// back. Toggled with a key during a replay; the offline render films whatever is shown, so it applies there too.
    /// Leaving the replay shows everything again. Live play is never touched.
    /// </summary>
    public class CabinetIsolate : MonoBehaviour
    {
        [Tooltip("Hide the rest of the cabinet now (replay only).")]
        public bool isolate;
        [Tooltip("Key that toggles it during a replay.")]
        public Key toggleKey = Key.H;
        [Tooltip("The cabinet model. Found by name (\"Cabinet\") when left empty.")]
        public Transform cabinet;
        [Tooltip("Cabinet parts that stay visible: objects whose name starts with one of these (their children too).")]
        public string[] keep =
        {
            "Button", "ControlDeck",                                    // the button panels and the deck under them
            "Sensor_", "P1_", "P2_",                                    // the sensors
            "LowerFrame", "LowerArmMount", "LowerSide",                 // the arms holding the lower sensors
            "UpperCrossTop", "UpperRing", "Brace",                      // the frame holding the upper sensors
        };
        [Tooltip("Other scene objects to hide with it (by name), e.g. the game screen in front of the monitor.")]
        public string[] alsoHide = { "MAME Screen", "Cabinet Lift Base" };

        MotionPlayer _player;
        readonly List<(Renderer r, bool wasOn)> _hidden = new List<(Renderer, bool)>();
        bool _applied;

        /// <summary>Whether the cabinet is isolated right now.</summary>
        public bool Applied => _applied;

        void Awake() => _player = GetComponent<MotionPlayer>();

        void Update()
        {
            bool active = _player != null && _player.Active;
            var kb = Typing.Shortcuts;
            if (active && kb != null && toggleKey != Key.None && kb[toggleKey].wasPressedThisFrame) isolate = !isolate;
            bool want = active && isolate;
            if (want != _applied) { if (want) Hide(); else Show(); }
        }

        void OnDisable() => Show();

        void Hide()
        {
            Show();
            if (cabinet == null)
            {
                var go = GameObject.Find("Cabinet");
                if (go != null) cabinet = go.transform;
            }
            if (cabinet != null)
                foreach (var r in cabinet.GetComponentsInChildren<Renderer>(true))
                    if (!Kept(r.transform)) Off(r);
            foreach (var name in alsoHide)
            {
                if (string.IsNullOrEmpty(name)) continue;
                var go = GameObject.Find(name);
                if (go != null) foreach (var r in go.GetComponentsInChildren<Renderer>(true)) Off(r);
            }
            _applied = true;
            Debug.Log($"REPLAY cabinet isolated: {_hidden.Count} parts hidden");
        }

        void Off(Renderer r)
        {
            _hidden.Add((r, r.enabled));
            r.enabled = false;
        }

        void Show()
        {
            foreach (var (r, wasOn) in _hidden) if (r != null) r.enabled = wasOn;
            _hidden.Clear();
            _applied = false;
        }

        /// <summary>A part to keep: it or one of its parents below the cabinet matches a keep prefix.</summary>
        bool Kept(Transform t)
        {
            for (; t != null && t != cabinet; t = t.parent)
                foreach (var prefix in keep)
                    if (!string.IsNullOrEmpty(prefix) && t.name.StartsWith(prefix, StringComparison.Ordinal)) return true;
            return false;
        }
    }
}
