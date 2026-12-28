using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;

namespace VRDanceManiax
{
    /// <summary>
    /// Puts the player at the play position in front of the cabinet, facing it, from wherever they are standing
    /// and whichever way they are looking: the XR Origin is turned and moved so the head ends up over
    /// standPosition looking toward the cabinet (+Z). Runs while a button is held for holdSeconds (so a stray
    /// press does nothing), and once automatically when VR starts.
    /// </summary>
    [RequireComponent(typeof(XROrigin))]
    public class StandInFront : MonoBehaviour
    {
        [Tooltip("Where the player stands (feet), world space. The cabinet front faces -Z, so the player looks +Z.")]
        public Vector3 standPosition = new Vector3(0f, 0f, -1.25f);
        [Range(0.3f, 4f)] public float holdSeconds = 1f;
        public bool recenterWhenVRStarts = true;

        [Header("Input")]
        public InputActionProperty holdAction =
            new InputActionProperty(new InputAction("Stand In Front", InputActionType.Button, "<XRController>{LeftHand}/primaryButton"));   // X
        [Tooltip("Keyboard key for testing.")]
        public Key holdKey = Key.R;

        XROrigin _origin;
        float _held;
        bool _firedThisHold;
        bool _didStartRecenter;

        /// <summary>0..1 while the button is held, for UI.</summary>
        public float HoldProgress => holdSeconds > 0f ? Mathf.Clamp01(_held / holdSeconds) : 0f;

        void Awake() => _origin = GetComponent<XROrigin>();

        void OnEnable()
        {
            if (holdAction.reference == null) holdAction.action?.Enable();
        }

        void OnDisable()
        {
            if (holdAction.reference == null) holdAction.action?.Disable();
        }

        void Update()
        {
            if (!XRState.Running) { _held = 0f; return; }

            // once at the start of a VR session, after the head pose has arrived
            if (recenterWhenVRStarts && !_didStartRecenter && _origin.Camera.transform.localPosition.sqrMagnitude > 0.01f)
            {
                _didStartRecenter = true;
                Recenter();
            }

            // X with the left hand on a cabinet button (grip held) presses that button instead (CabinetButtonTouch)
            bool padDown = holdAction.action != null && holdAction.action.IsPressed() && !CabinetButtonTouch.LeftHandOnButton;
            bool down = padDown || (holdKey != Key.None && Typing.Shortcuts != null && Typing.Shortcuts[holdKey].isPressed);
            if (!down)
            {
                _held = 0f;
                _firedThisHold = false;
                return;
            }
            if (_firedThisHold) return;
            if (_held == 0f) Haptic(0.15f, 0.03f);        // a tick when the hold starts
            _held += Time.unscaledDeltaTime;
            if (_held >= holdSeconds)
            {
                _firedThisHold = true;
                Recenter();
                Haptic(0.6f, 0.12f);
            }
        }

        /// <summary>Turn and move the rig so the head is over standPosition, looking at the cabinet.</summary>
        public void Recenter()
        {
            var cam = _origin.Camera.transform;
            Vector3 look = Vector3.ProjectOnPlane(cam.forward, Vector3.up);
            if (look.sqrMagnitude > 1e-4f)
            {
                float yaw = Vector3.SignedAngle(look, Vector3.forward, Vector3.up);
                _origin.RotateAroundCameraUsingOriginUp(yaw);
            }
            Vector3 target = new Vector3(standPosition.x, cam.position.y, standPosition.z);
            _origin.MoveCameraToWorldLocation(target);
        }

        static void Haptic(float amplitude, float seconds)
        {
            var device = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            if (device.isValid) device.SendHapticImpulse(0, amplitude, seconds);
        }
    }
}
