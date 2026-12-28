using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// Hips and feet for a replay made with only a headset and two controllers. Worked out once for the whole
    /// recording, so it can look ahead: a foot is already on its way when the body gets there.
    ///
    /// Hips: from the head (height, lean, turn) and the hands. The numbers were fitted to recordings where a waist
    /// tracker told the truth. Feet: at this game they stand still most of the time and move every few seconds, so each
    /// foot gets the few standing places that fit the hips' path best, and steps from one to the next.
    /// </summary>
    public class BodyGuess
    {
        const float Rate = 60f;                       // samples per second of the tracks below
        const int Coarse = 6;                         // feet are planned on every 6th sample

        public struct Body
        {
            public Vector3 hips;                      // x and z in the scene; y: rise above the usual height
            public Quaternion hipsRot;
            public Vector3 left, right;               // ankles; y: lift above standing
            public Quaternion leftRot, rightRot;
            public float leftFree, rightFree;         // 0: the foot stands, 1: it is in the air
        }

        struct Plant { public int from, to; public Vector3 pos; public float yaw; public int time; }     // time: samples the step here takes (0: by its length)

        readonly int _n;
        readonly double _start;
        readonly Vector3[] _hips;
        readonly Vector3[] _turn;                     // pitch, yaw, roll (degrees)
        readonly List<Plant> _left, _right;

        public int Steps => _left.Count + _right.Count - 2;

        public BodyGuess(MotionLog log, float eye)
        {
            float size = eye / 1.58f;
            _start = log.Frames[0].time;
            _n = Mathf.Max(2, (int)((log.Duration - _start) * Rate) + 1);

            // the devices, evenly spaced
            float[] hx = new float[_n], hz = new float[_n], drop = new float[_n], pitch = new float[_n], yaw = new float[_n], roll = new float[_n];
            float[] handsX = new float[_n], handsZ = new float[_n], handsY = new float[_n], line = new float[_n];
            float last = 0f;
            for (int i = 0; i < _n; i++)
            {
                double t = _start + i / (double)Rate;
                int a = log.IndexAt(t), b = Mathf.Min(a + 1, log.Frames.Count - 1);
                var fa = log.Frames[a]; var fb = log.Frames[b];
                float k = fb.time <= fa.time ? 0f : Mathf.Clamp01((float)((t - fa.time) / (fb.time - fa.time)));
                Vector3 head = Vector3.Lerp(fa.head.pos, fb.head.pos, k);
                Quaternion rot = Quaternion.Slerp(fa.head.rot, fb.head.rot, k);
                Vector3 l = Vector3.Lerp(fa.left.pos, fb.left.pos, k), r = Vector3.Lerp(fa.right.pos, fb.right.pos, k);
                Vector3 fwd = rot * Vector3.forward, side = rot * Vector3.right;
                float y = Mathf.Atan2(fwd.x, fwd.z);
                while (y - last > Mathf.PI) y -= 2f * Mathf.PI;
                while (y - last < -Mathf.PI) y += 2f * Mathf.PI;
                yaw[i] = last = y;
                pitch[i] = -Mathf.Atan2(fwd.y, Mathf.Sqrt(fwd.x * fwd.x + fwd.z * fwd.z));
                roll[i] = Mathf.Atan2(side.y, Mathf.Sqrt(side.x * side.x + side.z * side.z));
                hx[i] = head.x; hz[i] = head.z;
                drop[i] = head.y - fa.origin.pos.y - eye;
                // hands as seen from the body: x to its right, z in front
                float c = Mathf.Cos(y), s = Mathf.Sin(y);
                Vector3 mid = (l + r) * 0.5f - head, across = r - l;
                handsX[i] = mid.x * c - mid.z * s; handsZ[i] = mid.x * s + mid.z * c; handsY[i] = mid.y;
                float ax = across.x * c - across.z * s, az = across.x * s + across.z * c;
                line[i] = Mathf.Atan2(-az, 0.5f + Mathf.Abs(ax));
            }
            foreach (var track in new[] { hx, hz, drop, pitch, roll }) Smooth(track, 0.1f);
            foreach (var track in new[] { yaw, handsX, handsZ, handsY, line }) Smooth(track, 0.2f);

            float usualDrop = Median(drop), usualPitch = Median(pitch);
            _hips = new Vector3[_n]; _turn = new Vector3[_n];
            for (int i = 0; i < _n; i++)
            {
                // behind the eyes: more when the head is low (bent forward)
                float back = size * 0.232f - 0.95f * drop[i] - size * 0.087f * pitch[i] + 0.1f * handsY[i];
                back = Mathf.Clamp(back, size * 0.08f, size * 0.5f);
                // the hands turn the hips with them (less once the whole body is turned: hands are measured from it)
                float turn = yaw[i] - 0.2f * Mathf.Clamp(yaw[i], -0.8f, 0.8f) + Mathf.Clamp(0.5f * handsX[i] / size + 0.4f * line[i], -0.6f, 0.6f);
                float lean = yaw[i] + 0.25f * line[i];
                // A tilted head carries the eyes sideways, around the neck; the hips stay behind. (Fitted up to some 20
                // degrees; a bigger tilt levels off at about how far the neck alone moves the eyes.)
                float behind = size * 0.15f * (float)Math.Tanh(0.43f * Mathf.Sin(roll[i]) / 0.15f);
                _hips[i] = new Vector3(hx[i] - Mathf.Sin(lean) * back + Mathf.Cos(yaw[i]) * behind,
                                       0.35f * (drop[i] - usualDrop) + size * 0.05f * (pitch[i] - usualPitch),
                                       hz[i] - Mathf.Cos(lean) * back - Mathf.Sin(yaw[i]) * behind);
                float forward = Mathf.Clamp(-1.7f * drop[i] / size - 0.45f * pitch[i], -0.15f, 0.6f);
                _turn[i] = new Vector3(forward, turn, 0.25f * roll[i]) * Mathf.Rad2Deg;
            }

            // where each foot would like to be: beside the hips, a little behind them
            float[] px = new float[_n], pz = new float[_n], facing = new float[_n];
            for (int i = 0; i < _n; i++) { px[i] = _hips[i].x; pz[i] = _hips[i].z; facing[i] = _turn[i].y; }
            Smooth(px, 0.2f); Smooth(pz, 0.3f); Smooth(facing, 0.5f);
            _left = Plan(px, pz, facing, -1f, size);
            _right = Plan(px, pz, facing, 1f, size);
            TakeTurns(_left, _right);
            SplitLongSteps(_left, _right, px, pz, size);
            LeaveInTime(_left, px, pz, size);
            LeaveInTime(_right, px, pz, size);
        }

        /// <summary>The standing places of one foot: cuts the whole path into stretches so that the distance from where the
        /// foot would like to be, plus a price per step, is least over the recording.</summary>
        static List<Plant> Plan(float[] px, float[] pz, float[] facing, float side, float size)
        {
            int m = (px.Length - 1) / Coarse + 1;
            float width = 0.2f * size, behind = 0.045f * size;
            var want = new Vector3[m + 1]; var way = new float[m];
            var sx = new double[m + 1]; var sz = new double[m + 1]; var sq = new double[m + 1]; var sy = new double[m + 1]; var syy = new double[m + 1];
            for (int i = 0; i < m; i++)
            {
                int k = i * Coarse;
                float y = facing[k] * Mathf.Deg2Rad;
                float x = px[k] + Mathf.Cos(y) * side * width - Mathf.Sin(y) * behind, z = pz[k] - Mathf.Sin(y) * side * width - Mathf.Cos(y) * behind;
                want[i] = new Vector3(x, 0f, z); way[i] = y;
                sx[i + 1] = sx[i] + x; sz[i + 1] = sz[i] + z; sq[i + 1] = sq[i] + x * x + z * z; sy[i + 1] = sy[i] + y; syy[i + 1] = syy[i] + y * y;
            }
            const double Price = 0.1, Turn = 0.04;        // m² (times coarse samples) for a step; weight of a radian²
            const int Short = 5;                            // stand at least half a second
            var best = new double[m + 1]; var from = new int[m + 1];
            for (int e = 1; e <= m; e++)
            {
                best[e] = double.MaxValue;
                for (int s = 0; s < e; s++)
                {
                    int len = e - s;
                    if (len < Short && s > 0 && e < m || best[s] == double.MaxValue) continue;
                    double x = sx[e] - sx[s], z = sz[e] - sz[s], y = sy[e] - sy[s];
                    double off = sq[e] - sq[s] - (x * x + z * z) / len + Turn * (syy[e] - syy[s] - y * y / len);
                    double cost = best[s] + off + Price;
                    if (cost < best[e]) { best[e] = cost; from[e] = s; }
                }
            }
            var plants = new List<Plant>();
            for (int e = m; e > 0; e = from[e])
            {
                int s = from[e], len = e - s;
                plants.Insert(0, new Plant
                {
                    from = s * Coarse, to = e * Coarse, yaw = (float)((sy[e] - sy[s]) / len) * Mathf.Rad2Deg + side * 18f,
                    pos = new Vector3((float)((sx[e] - sx[s]) / len), 0f, (float)((sz[e] - sz[s]) / len)),
                });
            }
            return plants;
        }

        /// <summary>Where the whole body crosses to the other side. Fast: one long step, the leading foot lands as the hips
        /// pass the middle and the other leaves the floor right then; later it would be out of reach and the hips would
        /// have to sink. With more time: two ordinary steps of each foot, in turns.</summary>
        static void SplitLongSteps(List<Plant> left, List<Plant> right, float[] px, float[] pz, float size)
        {
            float far = 0.38f * size;
            for (int i = 1; i < left.Count; i++)
                for (int j = 1; j < right.Count; j++)
                {
                    Plant l0 = left[i - 1], l1 = left[i], r0 = right[j - 1], r1 = right[j];
                    if (l1.time > 0 || r1.time > 0 || Mathf.Abs(l1.from - r1.from) > Rate) continue;
                    Vector3 gl = l1.pos - l0.pos, gr = r1.pos - r0.pos;
                    if (gl.magnitude < far || gr.magnitude < far || Vector3.Dot(gl.normalized, gr.normalized) < 0.7f) continue;

                    // when the hips are a fifth, half and four fifths of the way
                    Vector3 start = (l0.pos + r0.pos) * 0.5f, way = (gl + gr) * 0.5f;
                    int mid = (l1.from + r1.from) / 2, reach = (int)(0.8f * Rate), begin = -1, half = -1, end = -1;
                    for (int k = Mathf.Max(0, mid - reach); k < Mathf.Min(px.Length, mid + reach); k++)
                    {
                        float p = ((px[k] - start.x) * way.x + (pz[k] - start.z) * way.z) / way.sqrMagnitude;
                        if (p < 0.2f) begin = k;
                        if (p < 0.5f) half = k;
                        if (p < 0.8f) end = k;
                    }
                    if (half < 0) continue;
                    if (begin < 0) begin = half;
                    int gap = Mathf.Min((end - begin) / 3, (int)(0.36f * Rate)), time = (int)(gap * 1.15f);
                    bool rightLeads = Vector3.Dot(way, r0.pos - l0.pos) > 0f;
                    var lead = rightLeads ? right : left; var trail = rightLeads ? left : right;
                    int a = rightLeads ? j : i, b = rightLeads ? i : j;
                    if (gap < (int)(0.27f * Rate))
                    {
                        int swing = (int)(Rate * Mathf.Clamp(0.26f + 0.22f * way.magnitude, 0.3f, 0.42f)), pass = half + LongStepShift;
                        pass = Mathf.Max(pass, Mathf.Max(lead[a - 1].from + swing * 3 / 2, trail[b - 1].from + swing / 2) + 3);
                        pass = Mathf.Min(pass, Mathf.Min(lead[a].to - swing / 2, trail[b].to - swing * 3 / 2) - 3);
                        Retime(lead, a, pass - swing / 2 + 1, swing);
                        Retime(trail, b, pass + swing / 2 - 1, swing);
                        continue;
                    }
                    int first = half - gap * 3 / 2 + 3, stand = time + 4;
                    // room for it between the steps before and after
                    first = Mathf.Max(first, Mathf.Max(lead[a - 1].from + stand, trail[b - 1].from + stand - gap));
                    if (first + gap * 2 + stand > lead[a].to || first + gap * 3 + stand > trail[b].to) continue;
                    Insert(lead, a, first, first + gap * 2, 0.45f, time);
                    Insert(trail, b, first + gap, first + gap * 3, 0.6f, time);
                }
        }

        /// <summary>No foot stays on the floor while the hips go out of its reach.</summary>
        static void LeaveInTime(List<Plant> l, float[] px, float[] pz, float size)
        {
            for (int i = 1; i < l.Count; i++)
            {
                Plant a = l[i - 1], b = l[i];
                int lift = b.from - StepTime(a, b) / 2, early = 0;
                for (; early < (int)(0.3f * Rate); early++)
                {
                    int k = lift - early;
                    if (k <= a.from + 20) break;
                    float x = px[k] - a.pos.x, z = pz[k] - a.pos.z;
                    if (x * x + z * z < LeaveAt * LeaveAt * size * size) break;
                }
                a.to -= early; b.from -= early;
                l[i - 1] = a; l[i] = b;
            }
        }

        const float LeaveAt = 0.44f;
        const int LongStepShift = 0;                   // samples before the hips are half way

        static void Retime(List<Plant> l, int i, int at, int time)
        {
            Plant a = l[i - 1], b = l[i];
            a.to = at; b.from = at; b.time = time;
            l[i - 1] = a; l[i] = b;
        }

        static void Insert(List<Plant> l, int i, int at, int then, float part, int time)
        {
            Plant a = l[i - 1], b = l[i];
            var stop = new Plant { from = at, to = then, pos = Vector3.Lerp(a.pos, b.pos, part), yaw = Mathf.Lerp(a.yaw, b.yaw, part), time = time };
            a.to = at; b.from = then; b.time = time;
            l[i - 1] = a; l[i] = b;
            l.Insert(i, stop);
        }

        static int StepTime(Plant a, Plant b) => b.time > 0 ? b.time :
            (int)(Rate * Mathf.Clamp(0.3f + 0.35f * Vector3.Distance(a.pos, b.pos), 0.3f, 0.55f));

        /// <summary>Both feet follow the same hips, so they want to step at the same moment: the one in front (the way the
        /// body goes) goes first, the other follows when it is down.</summary>
        static void TakeTurns(List<Plant> left, List<Plant> right)
        {
            for (int i = 1; i < left.Count; i++)
                for (int j = 1; j < right.Count; j++)
                {
                    int tl = StepTime(left[i - 1], left[i]), tr = StepTime(right[j - 1], right[j]), need = (tl + tr) / 2;
                    int gap = right[j].from - left[i].from;
                    if (Mathf.Abs(gap) >= need) continue;
                    Vector3 going = left[i].pos - left[i - 1].pos + right[j].pos - right[j - 1].pos;
                    bool rightFirst = gap != 0 && Mathf.Abs(gap) > need / 2 ? gap < 0
                        : Vector3.Dot(going, right[j - 1].pos - left[i - 1].pos) > 0f;
                    int mid = (right[j].from + left[i].from) / 2;
                    Move(left, i, mid + (rightFirst ? need / 2 + 1 : -need / 2));
                    Move(right, j, mid + (rightFirst ? -need / 2 : need / 2 + 1));
                }
        }

        static void Move(List<Plant> l, int i, int at)
        {
            var a = l[i - 1]; var b = l[i];
            at = Mathf.Clamp(at, a.from + 20, b.to - 20);
            a.to = at; b.from = at;
            l[i - 1] = a; l[i] = b;
        }

        public Body At(double time)
        {
            float at = Mathf.Clamp((float)((time - _start) * Rate), 0f, _n - 1.001f);
            int i = (int)at;
            float k = at - i;
            Vector3 turn = Vector3.Lerp(_turn[i], _turn[i + 1], k);
            var b = new Body
            {
                hips = Vector3.Lerp(_hips[i], _hips[i + 1], k),
                hipsRot = Quaternion.AngleAxis(turn.y, Vector3.up) * Quaternion.AngleAxis(turn.x, Vector3.right) * Quaternion.AngleAxis(turn.z, Vector3.forward),
            };
            Foot(_left, at, out b.left, out b.leftRot, out b.leftFree);
            Foot(_right, at, out b.right, out b.rightRot, out b.rightFree);
            return b;
        }

        static void Foot(List<Plant> plants, float at, out Vector3 pos, out Quaternion rot, out float free)
        {
            free = 0f;
            int lo = 0, hi = plants.Count - 1;
            while (lo < hi) { int mid = (lo + hi + 1) / 2; if (plants[mid].from <= at) lo = mid; else hi = mid - 1; }
            // a step is centred on the moment one standing place ends and the next begins
            int a = lo, b = lo;
            if (lo + 1 < plants.Count && at > plants[lo + 1].from - StepTime(plants[lo], plants[lo + 1]) * 0.5f) b = lo + 1;
            else if (lo > 0 && at < plants[lo].from + StepTime(plants[lo - 1], plants[lo]) * 0.5f) a = lo - 1;
            pos = plants[a].pos;
            float yaw = plants[a].yaw, tip = 0f;
            if (a != b)
            {
                float time = StepTime(plants[a], plants[b]);
                float u = Mathf.Clamp01((at - plants[b].from) / time + 0.5f);
                float go = u * u * u * (u * (6f * u - 15f) + 10f);
                float far = Vector3.Distance(plants[a].pos, plants[b].pos);
                pos = Vector3.Lerp(plants[a].pos, plants[b].pos, go);
                pos.y = Mathf.Sin(Mathf.PI * u) * Mathf.Sin(Mathf.PI * u) * Mathf.Min(0.07f, 0.02f + 0.1f * far);
                yaw = Mathf.Lerp(yaw, plants[b].yaw, go);
                free = Mathf.Clamp01(Mathf.Min(u, 1f - u) * 2f); free *= free * (3f - 2f * free);
                tip = Mathf.Sin(2f * Mathf.PI * Mathf.Min(u * 1.2f, 1f)) * Mathf.Min(18f, 60f * far);      // heel first up, then toes
            }
            rot = Quaternion.AngleAxis(yaw, Vector3.up) * Quaternion.AngleAxis(tip, Vector3.right);
        }

        static void Smooth(float[] v, float seconds)
        {
            int n = (int)(3f * seconds * Rate);
            var w = new float[n + 1];
            for (int k = 0; k <= n; k++) w[k] = Mathf.Exp(-0.5f * k * k / (seconds * Rate * seconds * Rate));
            var from = (float[])v.Clone();
            for (int i = 0; i < v.Length; i++)
            {
                float sum = 0f, weight = 0f;
                for (int k = Mathf.Max(-n, -i); k <= n && i + k < v.Length; k++) { float c = w[Mathf.Abs(k)]; sum += from[i + k] * c; weight += c; }
                v[i] = sum / weight;
            }
        }

        static float Median(float[] v)
        {
            var s = (float[])v.Clone();
            Array.Sort(s);
            return s[s.Length / 2];
        }
    }
}
