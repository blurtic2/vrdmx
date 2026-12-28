using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using TrackedPoseDriver = UnityEngine.InputSystem.XR.TrackedPoseDriver;

namespace VRDanceManiax.EditorTools
{
    /// <summary>
    /// Adds the optional features to the play scene while PlaySceneBuilder builds it: the player's own
    /// avatar, recording, replay and the status lines for them (StudioHud).
    /// </summary>
    public static class StudioSceneSteps
    {
        [PlaySceneStep]
        static void AddStudio(PlaySceneParts p)
        {
            // the player's own avatar, for replays. It is not in the scene (it is kept out of git): AvatarLoader puts it
            // under the Camera Offset when play starts, if this PC has one, and fills in the avatar fields of the
            // scripts below. Without one it switches this object off.
            var avatarGo = new GameObject("Avatar Setup");
            avatarGo.transform.SetParent(p.origin.transform, false);
            avatarGo.AddComponent<AvatarLoader>().parent = p.cameraOffset;
            var avatarView = avatarGo.AddComponent<AvatarFirstPerson>();
            avatarView.playerCamera = p.camera;
            // a key light only the avatar receives (toon materials take light; the stage is dark)
            avatarGo.AddComponent<AvatarLight>();

            // recording for later rendering: hold the left stick pressed in, or press F9
            var recorder = p.origin.AddComponent<MotionRecorder>();
            recorder.link = p.link;
            recorder.xrOrigin = p.origin.transform;
            recorder.head = p.camera.transform;
            recorder.leftController = p.leftHandProbe.parent;
            recorder.rightController = p.rightHandProbe.parent;

            // replay of a recording (F7): avatar, hands and lamps from the log, the game video on the screen
            var player = p.origin.AddComponent<MotionPlayer>();
            player.link = p.link;
            player.leftController = p.leftHandProbe.parent;
            player.rightController = p.rightHandProbe.parent;
            player.screen = p.screenFeed.screen;
            var live = new List<Behaviour> { recorder, p.screenFeed };
            foreach (var probe in new[] { p.leftHandProbe, p.rightHandProbe })
            {
                var tpd = probe.parent.GetComponent<TrackedPoseDriver>();
                if (tpd != null) live.Add(tpd);
            }
            player.liveOnly = live.ToArray();

            // status lines in the desktop tester's text, and the eye / outside view switch for the avatar
            var hud = p.tester.gameObject.AddComponent<StudioHud>();
            hud.recorder = recorder;
            hud.player = player;
            hud.avatarView = avatarView;
        }
    }
}
