using UnityEngine;
using VRM;

namespace VRDanceManiax
{
    /// <summary>
    /// First-person view of the player's own avatar, from the VRM's first-person settings (UniVRM):
    /// the head (and anything the model marks third-person only) is hidden from the player camera, while other
    /// cameras (an outside view, a recording camera) still see the whole avatar.
    /// UniVRM puts the headless copy on the "first person only" layer and the full meshes on the
    /// "third person only" layer; this sets which of the two each camera draws.
    /// With the avatar shown, the white hand balls and the estimated-arm capsules are hidden.
    /// Hide Avatar In Eye View hides the whole avatar from the eye view instead (for when it does not line up with
    /// your real body, e.g. arms shorter than yours); the hand balls stay visible there so you still see your hands.
    /// </summary>
    public class AvatarFirstPerson : MonoBehaviour
    {
        public Animator avatar;
        [Tooltip("The player's eye camera (the XR head camera).")]
        public Camera playerCamera;
        [Tooltip("Other cameras that should see the whole avatar, e.g. a recording camera.")]
        public Camera[] outsideCameras = new Camera[0];
        [Tooltip("Eye view shows none of the avatar (outside views and recording cameras still do). Use when the " +
                 "avatar's body does not line up with yours.")]
        public bool hideAvatarInEyeView = true;
        [Tooltip("Hide the white hand balls and estimated arms while the avatar is visible in the eye view.")]
        public bool hideHandMarkers = true;

        public bool FirstPersonView { get; private set; } = true;

        void Start()
        {
            if (avatar == null) return;
            var fp = avatar.GetComponent<VRMFirstPerson>();
            if (fp == null)
            {
                Debug.LogWarning("AvatarFirstPerson: the avatar has no VRMFirstPerson (not a VRM 0.x avatar?)");
                return;
            }
            fp.Setup();                       // builds the headless meshes and assigns the two layers
            if (hideAvatarInEyeView)
            {
                // parts the VRM marks "both" stay on their own layer: move them to third-person only, so the eye
                // view can drop every avatar mesh by culling the two VRM layers
                int fpLayer = VRMFirstPerson.FIRSTPERSON_ONLY_LAYER, tpLayer = VRMFirstPerson.THIRDPERSON_ONLY_LAYER;
                foreach (var r in avatar.GetComponentsInChildren<Renderer>(true))
                    if (r.gameObject.layer != fpLayer && r.gameObject.layer != tpLayer) r.gameObject.layer = tpLayer;
            }
            foreach (var c in outsideCameras) if (c != null) SetMask(c, false);
            SetView(true);

            if (hideHandMarkers && !hideAvatarInEyeView)
            {
                foreach (var probe in FindObjectsByType<HandProbe>(FindObjectsSortMode.None))
                    foreach (var r in probe.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
                // the avatar's own arms are seen in this view: no hologram arms on top (first, since switching them
                // off brings back the hologram hands they had hidden)
                foreach (var holoArms in FindObjectsByType<HoloArms>(FindObjectsSortMode.None)) holoArms.enabled = false;
                // the hologram hands build their parts later (Start), so switch them off as a whole
                foreach (var holo in FindObjectsByType<HoloHand>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    holo.gameObject.SetActive(false);
                foreach (var arms in FindObjectsByType<ArmEstimator>(FindObjectsSortMode.None)) arms.showArms = false;
            }
        }

        /// <summary>true: the player camera hides the head (eye view). false: it shows the whole avatar (outside view).</summary>
        public void SetView(bool firstPerson)
        {
            FirstPersonView = firstPerson;
            if (playerCamera != null) SetMask(playerCamera, firstPerson);
        }

        void SetMask(Camera cam, bool firstPerson)
        {
            int fpOnly = 1 << VRMFirstPerson.FIRSTPERSON_ONLY_LAYER;
            int tpOnly = 1 << VRMFirstPerson.THIRDPERSON_ONLY_LAYER;
            if (firstPerson && hideAvatarInEyeView) cam.cullingMask &= ~(fpOnly | tpOnly);
            else cam.cullingMask = firstPerson ? (cam.cullingMask | fpOnly) & ~tpOnly
                                               : (cam.cullingMask | tpOnly) & ~fpOnly;
        }
    }
}
