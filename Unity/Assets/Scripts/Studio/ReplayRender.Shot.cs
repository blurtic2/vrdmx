using System;
using System.Collections;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

namespace VRDanceManiax
{
    /// <summary>
    /// A picture of the replay as it is on the monitor now, without the menu: made the way a video frame is, with the
    /// same size and look. Output: &lt;recording&gt;/screenshots/&lt;date_time&gt;.png (Recordings/screenshots without a recording)
    /// </summary>
    public partial class ReplayRender
    {
        [Header("Screenshot")]
        public Key shotKey = Key.F10;

        /// <summary>What came of the last screenshot; empty after a few seconds.</summary>
        public string ShotStatus => Time.unscaledTime < _shotUntil ? _shotStatus : "";

        public static string ShotFolder(string recording) => Path.Combine(recording != "" ? recording : MotionLog.Root, "screenshots");

        string _shotStatus = "";
        float _shotUntil;
        bool _shooting;

        /// <summary>Takes one at the end of this frame. Not during a render.</summary>
        public void Shoot()
        {
            if (_shooting || State != Phase.Idle || player == null || !player.Active || player.AvatarLoading) return;
            _shooting = true;
            StartCoroutine(Shot(player.Folder));
        }

        IEnumerator Shot(string recording)
        {
            yield return new WaitForEndOfFrame();            // hair and skirt have moved, the meshes are skinned
            if (State != Phase.Idle || !player.Active) { _shooting = false; yield break; }
            AsyncGPUReadbackRequest read;
            GraphicsQuality.Suspend(true);
            try
            {
                Setup(false);
                FollowView();
                _cam.Render();
                ScaleDown(false);
                read = AsyncGPUReadback.Request(_rt8, 0, TextureFormat.RGBA32);
            }
            catch (Exception e) { Shown(null, e.Message); yield break; }
            finally { GraphicsQuality.Suspend(false); }

            while (!read.done) yield return null;
            if (read.hasError) { Shown(null, "GPU readback failed"); yield break; }
            var pixels = read.GetData<byte>().ToArray();
            int w = read.width, h = read.height;
            if (State == Phase.Idle)                         // some 300 MB at 4K: not kept for the next one
            {
                _rt.Release();
                if (_rtMid != null) _rtMid.Release();
            }
            var saving = Task.Run(() =>
            {
                for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;      // the camera's alpha is no part of the picture
                var png = ImageConversion.EncodeArrayToPNG(pixels, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_SRGB, (uint)w, (uint)h);
                string dir = ShotFolder(recording), name = DateTime.Now.ToString("yyyyMMdd_HHmmss"), path = Path.Combine(dir, name + ".png");
                Directory.CreateDirectory(dir);
                for (int n = 2; File.Exists(path); n++) path = Path.Combine(dir, $"{name}_{n}.png");
                File.WriteAllBytes(path, png);
                return path;
            });
            while (!saving.IsCompleted) yield return null;
            if (saving.IsFaulted) Shown(null, saving.Exception.GetBaseException().Message); else Shown(saving.Result, null);
        }

        void Shown(string path, string problem)
        {
            _shooting = false;
            _shotUntil = Time.unscaledTime + (problem == null ? 3f : 8f);
            _shotStatus = problem == null
                ? Loc.T("Screenshot saved: ", "스크린샷 저장: ", "スクリーンショットを保存: ") + Path.GetFileName(path)
                : Loc.T("No screenshot: ", "스크린샷 실패: ", "スクリーンショット失敗: ") + problem;
            if (problem == null) Debug.Log("SCREENSHOT " + path); else Debug.LogWarning("SCREENSHOT " + problem);
        }
    }
}
