using System.Collections.Generic;
using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// Status lines for the optional features (recording, replay, render) in DesktopTester's top-left
    /// text, and the eye / outside view switch for the avatar. Added at runtime next to the DesktopTester, so a
    /// scene needs no wiring, and the play code (Core) does not depend on these features.
    /// </summary>
    public class StudioHud : MonoBehaviour, DesktopTester.IHudSource
    {
        public MotionRecorder recorder;
        public MotionPlayer player;
        public AvatarFirstPerson avatarView;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AttachToTester()
        {
            var tester = FindFirstObjectByType<DesktopTester>(FindObjectsInactive.Include);
            if (tester == null || tester.GetComponent<StudioHud>() != null) return;
            if (FindFirstObjectByType<MotionRecorder>(FindObjectsInactive.Include) == null) return;
            var hud = tester.gameObject.AddComponent<StudioHud>();
            hud.recorder = FindFirstObjectByType<MotionRecorder>(FindObjectsInactive.Include);
            hud.player = FindFirstObjectByType<MotionPlayer>(FindObjectsInactive.Include);
            hud.avatarView = FindFirstObjectByType<AvatarFirstPerson>(FindObjectsInactive.Include);
        }

        void OnEnable()
        {
            DesktopTester.AddHudSource(this);
            DesktopTester.ViewChanged += OnViewChanged;
        }

        void OnDisable()
        {
            DesktopTester.RemoveHudSource(this);
            DesktopTester.ViewChanged -= OnViewChanged;
        }

        void OnViewChanged(bool outside)
        {
            if (avatarView != null) avatarView.SetView(!outside);
        }

        public void AddHudLines(List<string> lines, bool desktopMode)
        {
            bool replaying = player != null && player.Active;
            if (replaying)
            {
                // its menu shows the rest: here only what went wrong, and what is needed while the menu is hidden
                if (player.VideoMissing) lines.Add(Loc.T("Game video: ", "게임 영상: ", "ゲーム動画: ") + $"<color=#ff8080>{player.VideoStatus}</color>");
                if (player.VideoDebug != "") lines.Add($"<color=#ff8080>{player.VideoDebug}</color>");
                string problem = player.HasRecording && player.OwnBody ? player.trackerBody.Problem : null;
                if (player.Guessing && problem != null) lines.Add(Loc.T("Avatar: ", "아바타: ", "アバター: ") + $"<color=#ff8080>{problem}</color>");
                var menu = player.GetComponent<ReplayMenu>();
                if (menu != null && !menu.open)
                {
                    if (!player.HasRecording) lines.Add(player.EmptyReason);
                    var rr = player.GetComponent<ReplayRender>();
                    if (rr != null && rr.Status != "")
                        lines.Add($"<color=#ff9040><b>RENDER</b></color> {rr.Status}" + (rr.State != ReplayRender.Phase.Idle ? Loc.T("  (Esc cancel)", "  (Esc 취소)", "  (Esc キャンセル)") : ""));
                    if (rr != null && rr.ShotStatus != "") lines.Add(rr.ShotStatus);
                    lines.Add(Loc.T($"{menu.toggleKey}: menu", $"{menu.toggleKey}: 메뉴", $"{menu.toggleKey}: メニュー"));
                }
            }
            else if (player != null && player.Status != "")
                lines.Add(Loc.T("Replay: ", "재생: ", "再生: ") + player.Status);
            else if (player != null && desktopMode)
                lines.Add(Loc.T($"{player.toggleKey}: replay the latest recording", $"{player.toggleKey}: 최근 녹화 재생", $"{player.toggleKey}: 最新の録画を再生"));

            if (recorder != null && !(player != null && player.Active))
            {
                if (recorder.Recording)
                {
                    int s = (int)recorder.Seconds;
                    string gameState = recorder.GameVideoState;
                    string game = gameState == "" ? ""
                        : gameState == "recording" ? Loc.T("  game video: recording", "  게임 영상: 녹화 중", "  ゲーム動画: 録画中")
                        : gameState == "waiting" ? Loc.T("  game video: waiting", "  게임 영상: 대기 중", "  ゲーム動画: 待機中")
                        : Loc.T("  game video: ", "  게임 영상: ", "  ゲーム動画: ") + $"<color=#ff8080>{gameState}</color>";
                    lines.Add($"<color=#ff5050><b>● REC {s / 60:00}:{s % 60:00}</b></color>  ({recorder.FrameCount}){game}");
                }
                else if (recorder.SavingVideo)
                    lines.Add(Loc.T("Saving the recording...", "녹화를 저장하는 중...", "録画を保存中..."));
                else if (recorder.HoldProgress > 0f)
                    lines.Add(Loc.T($"Starting recording... {recorder.HoldProgress * 100f:F0}%", $"녹화 시작... {recorder.HoldProgress * 100f:F0}%", $"録画を開始... {recorder.HoldProgress * 100f:F0}%"));
                else
                    lines.Add(Loc.T($"Record: hold the left stick pressed or press {recorder.toggleKey}",
                                    $"녹화: 왼쪽 스틱 길게 누르기 또는 {recorder.toggleKey}",
                                    $"録画: 左スティックを押し続けるか {recorder.toggleKey}"));
            }
            if (!desktopMode && !replaying)
            {
                string hint = recorder != null ? Loc.T("Hold left stick in: record", "왼쪽 스틱 길게 누르기: 녹화", "左スティック押し込み長押し: 録画") : "";
                if (hint != "") lines.Add(hint);
            }
        }
    }
}
