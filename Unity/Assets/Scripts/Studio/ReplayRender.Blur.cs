using System.Collections.Generic;
using UnityEngine;

namespace VRDanceManiax
{
    // Motion blur of a video: each picture is the mean of several moments just before it (as long as a film camera's shutter
    // would be open), so what moves blurs as far as it moves and the rest stays sharp. (URP's own motion blur smeared the
    // still cabinet and left the avatar as it was.) The faster the picture moves, the more moments it gets.
    public partial class ReplayRender
    {
        // the numbers are stored (replay.json)
        public enum Blur { Off = 0, Light = 1, Strong = 2 }

        [Header("Motion blur")]
        [Tooltip("How long each picture is exposed: Light 1/120 s, Strong 1/60 s, whatever the frame rate. Makes a render take several times longer.")]
        public Blur motionBlur = Blur.Off;
        [Tooltip("The moments of a picture are at most this far apart (pixels of a 1080 high video). Smaller: smoother, slower.")]
        [Range(1f, 10f)] public float blurSpacing = 3f;

        const int FewestMoments = 4, MostMoments = 32;

        // Detail (supersample) for free: the picture is drawn several times anyway, so each moment is drawn at the output size but
        // shifted by a part of a pixel, and the mean has the clean edges of a larger picture. The moments go through all
        // the shifts equally often, so what stands still comes out the same in every picture. (TAA shifts by itself.)
        static readonly Vector2[][] Shifts =
        {
            new[] { Vector2.zero },
            new[] { new Vector2(-0.375f, -0.125f), new Vector2(0.375f, 0.125f), new Vector2(-0.125f, 0.375f), new Vector2(0.125f, -0.375f) },
            NineShifts(),
        };

        static Vector2[] NineShifts()
        {
            var s = new Vector2[9];
            for (int i = 0; i < 9; i++) s[i] = new Vector2(i * 5 % 9 - 4, i * 2 % 9 - 4) / 9f;
            return s;
        }

        bool ShiftsPixels => Blurs && antialiasing != UnityEngine.Rendering.Universal.AntialiasingMode.TemporalAntiAliasing;
        Vector2[] PixelShifts => Shifts[ShiftsPixels ? Mathf.Clamp(supersample, 1, 3) - 1 : 0];

        void DrawMoment()
        {
            var shifts = PixelShifts;
            if (shifts.Length > 1)
            {
                var s = shifts[_moment % shifts.Length];
                _cam.ResetProjectionMatrix();
                _cam.projectionMatrix = Matrix4x4.Translate(new Vector3(2f * s.x / _rt.width, 2f * s.y / _rt.height, 0f)) * _cam.projectionMatrix;
            }
            _cam.Render();
            if (shifts.Length > 1) _cam.ResetProjectionMatrix();
        }

        int _moment, _moments = 1;           // which moment of the picture is next, of how many
        RenderTexture _sum;
        Material _add;
        double _shown;                       // the time of the moment being drawn
        /// <summary>How many moments the pictures of this render had in all.</summary>
        public int MomentsDrawn { get; private set; }

        bool Blurs => motionBlur != Blur.Off;
        // below 60 frames/s without blur too: hair and skirt need more than one step per picture to move as they do in the replay
        bool GoesAhead => Blurs || frameRate < 60;
        double FrameLength => 1.0 / frameRate;
        double Exposure => System.Math.Min(FrameLength, motionBlur == Blur.Light ? 1.0 / 120 : 1.0 / 60);

        /// <summary>Sets the replay to the moment that is drawn in this Unity frame.</summary>
        void SetMoment()
        {
            double before = Blurs ? Exposure * (_moments - 1 - _moment) / _moments : 0;
            _shown = StepTime(_step) - before;
            player.SetOfflineTime(_shown);
            // the camera's own smoothing goes on by the time since the moment drawn last
            player.OfflineDelta = (float)(!Blurs ? FrameLength : _moment > 0 ? Exposure / _moments : FrameLength - before);
        }

        /// <summary>The first moment of a picture: the avatar goes ahead to the picture's own time, which shows how far things move.</summary>
        void StartPicture()
        {
            _shown = StepTime(_step);        // stays, as a single moment, without an avatar
            _moments = 1;
            player.SetOfflineTime(_shown);
            player.OfflineDelta = (float)FrameLength;
            _springs.Ahead(StepTime(_step), FrameLength, () => { if (Blurs) _moments = CountMoments(); SetMoment(); });
        }

        // ---- how many moments ----

        static readonly HumanBodyBones[] Followed =
        {
            HumanBodyBones.LeftMiddleDistal, HumanBodyBones.RightMiddleDistal, HumanBodyBones.LeftHand, HumanBodyBones.RightHand,
            HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm, HumanBodyBones.Head, HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot,
        };
        readonly List<Vector3> _were = new List<Vector3>(), _are = new List<Vector3>();
        Matrix4x4 _viewWas;

        int CountMoments()
        {
            _are.Clear();
            foreach (var bone in Followed)
            {
                var t = VrmFile.MeshBone(player.avatar, bone);
                _are.Add(t != null ? t.position : Vector3.zero);
            }
            foreach (var t in _springs.Joints) _are.Add(t.position);

            var view = _cam.projectionMatrix * _cam.worldToCameraMatrix;
            float most = 0f;                 // of the picture's height
            if (_were.Count == _are.Count)
                for (int i = 0; i < _are.Count; i++)
                {
                    most = Mathf.Max(most, Moved(view, _were[i], view, _are[i]));            // the avatar
                    most = Mathf.Max(most, Moved(_viewWas, _are[i], view, _are[i]));         // the camera
                }
            else most = 1f;                  // the first picture: unknown
            _were.Clear();
            _were.AddRange(_are);
            _viewWas = view;
            float pixels = most * 1080f * _rt.height / Mathf.Min(_rt.width, _rt.height) * (float)(Exposure / FrameLength);
            int n = Mathf.Clamp(Mathf.CeilToInt(pixels / blurSpacing), FewestMoments, MostMoments);
            int each = PixelShifts.Length;
            return (n + each - 1) / each * each;
        }

        float Moved(Matrix4x4 viewA, Vector3 a, Matrix4x4 viewB, Vector3 b)
        {
            Vector4 p = viewA * new Vector4(a.x, a.y, a.z, 1f), q = viewB * new Vector4(b.x, b.y, b.z, 1f);
            if (p.w < 0.05f || q.w < 0.05f) return 0f;                                       // behind the lens
            Vector2 from = new Vector2(p.x, p.y) / p.w, to = new Vector2(q.x, q.y) / q.w;    // -1 to 1 is the picture
            if (Outside(from) && Outside(to)) return 0f;
            var d = (to - from) * 0.5f;
            d.x *= _cam.aspect;
            return d.magnitude;
        }

        static bool Outside(Vector2 v) => Mathf.Abs(v.x) > 1f || Mathf.Abs(v.y) > 1f;

        // ---- the mean ----

        void StartBlur()
        {
            _moment = 0;
            _moments = 1;
            MomentsDrawn = 0;
            _were.Clear();
            // poses 1/60 s apart, on the pictures' own times (at 30 frames/s every other one)
            player.trackerBody.StartGrid(StartTime, Blurs ? FrameLength / System.Math.Max(1.0, System.Math.Round(FrameLength * 60)) : 0);
            if (!Blurs) { ReleaseBlur(); return; }
            if (_add == null) _add = new Material(Resources.Load<Shader>("VRDanceManiax/BlurAdd"));
            if (_sum != null && _sum.width == _rt.width && _sum.height == _rt.height) return;
            if (_sum != null) _sum.Release();
            _sum = new RenderTexture(_rt.width, _rt.height, 0, RenderTextureFormat.ARGBHalf) { name = "ReplayRender blur" };
            _sum.Create();
        }

        void ReleaseBlur()
        {
            if (_sum != null) { _sum.Release(); _sum = null; }
        }

        /// <summary>Adds the moment just drawn. True once the picture is complete (in _rt).</summary>
        bool AddMoment()
        {
            MomentsDrawn++;
            if (!Blurs) return true;
            if (_moment == 0)
            {
                var was = RenderTexture.active;
                RenderTexture.active = _sum;
                GL.Clear(false, true, Color.clear);
                RenderTexture.active = was;
            }
            _add.SetFloat("_Weight", 1f / _moments);
            Graphics.Blit(_rt, _sum, _add);
            if (++_moment < _moments) return false;
            _moment = 0;
            Graphics.Blit(_sum, _rt);
            return true;
        }
    }
}
