using System;
using UnityEngine;

namespace VRDanceManiax
{
    public enum SensorRow { Upper, Lower }
    public enum SensorSide { Left, Right }

    /// <summary>
    /// One IR sensor's judgment box. Pressed while a HandProbe overlaps the box (or while forcePressed is set,
    /// e.g. by the desktop tester). The sensor's light rings on the model are lit by the game (CabinetLamps),
    /// not by the press; only the box (SensorRig.showBoxes, previewBoxes) shows the pressed state.
    /// Created and sized by SensorRig; tune the sizes there.
    /// </summary>
    [RequireComponent(typeof(BoxCollider))]
    public class SensorZone : MonoBehaviour
    {
        public int player = 1;
        public SensorRow row;
        public SensorSide side;

        [Tooltip("Pressed regardless of hands (desktop tester, scripted tests).")]
        public bool forcePressed;

        public bool IsPressed { get; private set; }
        public string Id => $"P{player}_{row}{side}";

        /// <summary>Raised when the pressed state changes (zone, pressed).</summary>
        public event Action<SensorZone, bool> Changed;

        BoxCollider _box;
        Transform _visual;
        MeshRenderer _visualRenderer;
        MaterialPropertyBlock _block;
        static readonly Color PressedBoxColor = new Color(1f, 0.85f, 0.45f, 0.45f);
        readonly Collider[] _hits = new Collider[16];

        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        public BoxCollider Box => _box != null ? _box : (_box = GetComponent<BoxCollider>());

        void Awake()
        {
            Box.isTrigger = true;
        }

        /// <summary>Box size and center, in this object's local space (meters).</summary>
        public void Configure(Vector3 size, Vector3 center)
        {
            Box.size = size;
            Box.center = center;
            if (_visual != null)
            {
                _visual.localPosition = center;
                _visual.localScale = size;
            }
        }

        public void CreateVisual(Material material)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "ZoneVisual";
            var col = go.GetComponent<Collider>();
            if (Application.isPlaying) Destroy(col); else DestroyImmediate(col);
            go.transform.SetParent(transform, false);
            _visual = go.transform;
            _visualRenderer = go.GetComponent<MeshRenderer>();
            _visualRenderer.sharedMaterial = material;
            _visualRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _block = new MaterialPropertyBlock();
            Configure(Box.size, Box.center);
            UpdateVisuals();
        }

        public void SetVisualVisible(bool visible)
        {
            if (_visualRenderer != null) _visualRenderer.enabled = visible;
        }

        float _pressedSince;

        /// <summary>Checks once with no minimum press time (tests).</summary>
        public void Evaluate() => Evaluate(Time.time, 0f);

        /// <summary>
        /// Checks for blockers in the column and updates the pressed state. Called every frame by SensorRig,
        /// after the hands and arms have moved and physics positions are synced. A press stays on for at least
        /// minPressSeconds, so a quick swipe still reaches the game for a few frames.
        /// </summary>
        public void Evaluate(float now, float minPressSeconds)
        {
            bool raw = forcePressed || BlockerInside();
            if (raw)
            {
                if (!IsPressed) _pressedSince = now;
                SetPressed(true);
            }
            else if (IsPressed && now - _pressedSince >= minPressSeconds)
            {
                SetPressed(false);
            }
        }

        /// <summary>A replay: pressed or not, as recorded.</summary>
        public void ShowRecorded(bool pressed) => SetPressed(pressed);

        bool BlockerInside()
        {
            bool hand = false;
            Vector3 center = transform.TransformPoint(Box.center);
            Vector3 half = Vector3.Scale(Box.size, transform.lossyScale) * 0.5f;
            int n = Physics.OverlapBoxNonAlloc(center, half, _hits, transform.rotation, ~0, QueryTriggerInteraction.Collide);
            for (int i = 0; i < n; i++)
            {
                var blocker = _hits[i].GetComponentInParent<SensorBlocker>();
                if (blocker != null && blocker.isActiveAndEnabled) { hand = true; break; }
            }
            return hand;
        }

        void SetPressed(bool pressed)
        {
            if (pressed == IsPressed) return;
            IsPressed = pressed;
            UpdateVisuals();
            Changed?.Invoke(this, pressed);
        }

        void UpdateVisuals()
        {
            if (_visualRenderer == null) return;
            var c = IsPressed ? PressedBoxColor : new Color(1f, 1f, 1f, 0.12f);
            _visualRenderer.GetPropertyBlock(_block);
            _block.SetColor(BaseColorId, c);
            _visualRenderer.SetPropertyBlock(_block);
        }
    }
}
