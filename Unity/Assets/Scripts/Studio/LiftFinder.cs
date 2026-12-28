using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// Finds how far to raise the cabinet in a replay so that the avatar's hands meet the sensors the way the player's
    /// did. The avatar's arms are not as long as the player's for its height, so its hands end up nearer the shoulders:
    /// a hand that reached well under a lower sensor can look as if it stayed above it.
    ///
    /// The recording tells when each sensor was pressed. For those moments, with the player's hand really in that
    /// sensor's column (not an arm, not a button), it looks where the avatar's palm is, and takes the lift with which
    /// the palms are in the right columns: between the lower and the upper sensor for an upper press, under the lower
    /// sensor for a lower one. What counts is how far they are outside, squared, both rows alike.
    /// </summary>
    public class LiftFinder
    {
        const float Near = 0.13f;             // real hand to the middle of the column, sideways (m)
        const float Below = 0.55f;            // hands further than this under a lower sensor are left out (the column itself reaches the floor)
        const float Margin = 0.04f;           // the palm should be this far inside the column: about half a hand
        const float Max = 0.3f;               // MotionPlayer's and the settings' range
        const int Fewest = 10, Most = 60;    // frames looked at per row

        struct Hit { public int frame; public bool left, upper; public float low, span; }

        /// <summary>The lift (m) once Search is through, or null when the recording has too few presses to tell.</summary>
        public float? Lift { get; private set; }

        readonly IEnumerator _work;

        /// <summary>recordedHeight: the live Cabinet Height while recording.</summary>
        public LiftFinder(MotionLog log, TrackerBodySolver solver, float floor, TrackerBodySolver.Settings set,
                          SensorRig rig, float currentLift, float recordedHeight)
        {
            _work = Work(log, solver, floor, set, rig, currentLift, recordedHeight);
        }

        /// <summary>Searches on for about this long (ms); true when it is through. It takes a good part of a second in all, so
        /// it is spread over frames. The solver's pose afterwards is not that of the current frame.</summary>
        public bool Search(float ms)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            do { if (!_work.MoveNext()) return true; }
            while (watch.Elapsed.TotalMilliseconds < ms);
            return false;
        }

        IEnumerator Work(MotionLog log, TrackerBodySolver solver, float floor, TrackerBodySolver.Settings set,
                         SensorRig rig, float currentLift, float recordedHeight)
        {
            if (rig == null || !solver.Ready) yield break;
            var upper = new List<Hit>(); var lower = new List<Hit>();
            foreach (var z in rig.Zones)
            {
                var below = rig.Find(z.player, SensorRow.Lower, z.side);
                if (below == null) continue;
                // where the sensors were while recording
                float shift = recordedHeight - currentLift;
                Vector3 at = rig.SensorPoint(z);
                float y = at.y + shift, low = rig.SensorPoint(below).y + shift;
                int mask = MameLink.SensorMask(z);
                for (int i = 0; i < log.Frames.Count; i++)
                {
                    var f = log.Frames[i];
                    if ((f.input & mask) == 0) continue;
                    float l = Sideways(f.left.pos, at), r = Sideways(f.right.pos, at);
                    if (Mathf.Min(l, r) > Near) continue;
                    float hand = (l < r ? f.left : f.right).pos.y;
                    bool up = z.row == SensorRow.Upper;
                    if (up ? hand < low || hand > y : hand > low || hand < low - Below) continue;
                    (up ? upper : lower).Add(new Hit { frame = i, left = l < r, upper = up, low = low, span = y - low });
                }
            }
            if (upper.Count < Fewest || lower.Count < Fewest) yield break;
            yield return null;

            // the avatar's palm above the lower sensor at each of them
            var ups = new List<(float palm, float span)>(); var lows = new List<(float palm, float span)>();
            foreach (var hits in new[] { upper, lower })
            {
                int step = Mathf.Max(1, hits.Count / Most);
                for (int i = 0; i < hits.Count; i += step)
                {
                    var h = hits[i];
                    if (solver.Solve(log.Frames[h.frame].time, floor, set))
                    {
                        int b = h.left ? TrackerBodySolver.LHand : TrackerBodySolver.RHand;
                        Vector3 palm = solver.Pos[b] + solver.Rot[b] * ((h.left ? solver.Sk.palmLeft : solver.Sk.palmRight) * solver.Scale);
                        (h.upper ? ups : lows).Add((palm.y - h.low, h.span));
                    }
                    yield return null;
                }
            }
            if (ups.Count < Fewest || lows.Count < Fewest) yield break;
            float best = 0f, least = float.MaxValue;
            for (float lift = 0f; lift <= Max + 1e-4f; lift += 0.005f)
            {
                float u = 0f, l = 0f;
                foreach (var (palm, span) in ups) u += Square(lift + Margin - palm) + Square(palm - (lift + span - Margin));
                foreach (var (palm, _) in lows) l += Square(palm - (lift - Margin));
                float sum = u / ups.Count + l / lows.Count;
                if (sum < least - 1e-7f) { least = sum; best = lift; }
            }
            Lift = best;
        }

        static float Sideways(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        static float Square(float outside) => outside > 0f ? outside * outside : 0f;

        /// <summary>Changes when a setting that moves the hands does.</summary>
        public static int Key(TrackerBodySolver.Settings s) => HashCode.Combine(
            HashCode.Combine(s.height, s.handReach, s.sideReach, s.handSmoothing, s.headReach, s.headPitch, s.smoothing),
            HashCode.Combine(s.armThickness, s.clearArms, s.shoulderFollow, s.shoulderRaise, s.chestTurn),
            HashCode.Combine(s.kneeBend, s.hipsMotion, s.hipsFollowHead));
    }
}
