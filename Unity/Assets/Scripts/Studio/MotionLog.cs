using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// A motion log written by MotionRecorder (motion.vdmx), read into memory for replay. See MotionRecorder for
    /// the file format. Lamp values are stored as changes; LampsAt rebuilds the full set for any frame.
    /// </summary>
    public class MotionLog
    {
        public struct Pose { public Vector3 pos; public Quaternion rot; }

        public class Frame
        {
            public double time;                 // seconds since the recording started
            public int unityFrame, mameFrame;
            public Pose origin, head, left, right;
            public bool hasAvatar;
            public Pose avatarRoot;
            public Vector3 avatarScale, hipsLocal;
            public Quaternion[] bones;          // local rotations, in Bones order
            public int input;
            public List<KeyValuePair<string, int>> lampChanges;
            // version 2: the recorded avatar's raw root and the device poses, in their own space (see MotionRecorder)
            public bool hasRawRoot;
            public Pose rawRoot;
            public Vector3 rawRootScale;
            public List<Device> devices;
            // version 3: the avatar's expression (null = none in this frame)
            public List<(string name, float value)> expression;
            // version 4: grip and trigger, 0 to 1 (x = grip, y = trigger)
            public Vector2 leftFingers, rightFingers;
        }

        /// <summary>A headset / controller / tracker pose of version 2 (kind: see MotionRecorder).</summary>
        public struct Device { public byte kind; public string serial; public Pose pose; }

        /// <summary>Where recordings go: Recordings at the top of the repository, or next to the built app.</summary>
        public static string Root => Path.GetFullPath(Application.isEditor
            ? Path.Combine(Application.dataPath, "..", "..", "Recordings") : Path.Combine(Application.dataPath, "..", "Recordings"));

        public int Version { get; private set; }

        /// <summary>A finished avatar pose is in the log. False: only headset and controllers were recorded (an
        /// avatar that just stood in the scene does not count).</summary>
        public bool HasRecordedPose { get; private set; }

        public HumanBodyBones[] Bones { get; private set; }
        public readonly List<Frame> Frames = new List<Frame>();
        public double Duration => Frames.Count > 0 ? Frames[Frames.Count - 1].time : 0;
        public string Folder { get; private set; }

        /// <summary>How far head and hands are up from where they were recorded (m).</summary>
        public float Raised { get; private set; }

        /// <summary>Moves head and hands up by this much from where they were recorded, in memory only (floor, trackers and
        /// a recorded avatar pose stay). True when that changed something.</summary>
        public bool Raise(float up)
        {
            float more = up - Raised;
            if (Mathf.Abs(more) < 1e-5f) return false;
            foreach (var f in Frames) { f.head.pos.y += more; f.left.pos.y += more; f.right.pos.y += more; }
            Raised = up;
            return true;
        }

        /// <summary>Reads folder/motion.vdmx. Throws on a broken file; a file cut short (e.g. Unity stopped
        /// mid-write) keeps the frames read so far.</summary>
        public static MotionLog Load(string folder)
        {
            var log = new MotionLog { Folder = folder };
            using (var r = new BinaryReader(new BufferedStream(File.OpenRead(Path.Combine(folder, "motion.vdmx")), 1 << 16)))
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "VDMX") throw new InvalidDataException("not a motion log");
                int version = r.ReadInt32();
                if (version < 1 || version > 4) throw new InvalidDataException("unknown motion log version " + version);
                log.Version = version;
                int n = r.ReadInt32();
                log.Bones = new HumanBodyBones[n];
                for (int i = 0; i < n; i++) log.Bones[i] = (HumanBodyBones)r.ReadInt32();

                try
                {
                    while (r.BaseStream.Position < r.BaseStream.Length)
                    {
                        if (r.ReadByte() != (byte)'F') break;
                        var f = new Frame
                        {
                            time = r.ReadDouble(), unityFrame = r.ReadInt32(), mameFrame = r.ReadInt32(),
                            origin = ReadPose(r), head = ReadPose(r), left = ReadPose(r), right = ReadPose(r),
                        };
                        f.hasAvatar = r.ReadByte() != 0;
                        if (f.hasAvatar)
                        {
                            f.avatarRoot = ReadPose(r);
                            f.avatarScale = ReadVec(r);
                            f.hipsLocal = ReadVec(r);
                            f.bones = new Quaternion[n];
                            for (int i = 0; i < n; i++) f.bones[i] = ReadQuat(r);
                        }
                        f.input = r.ReadInt32();
                        int lamps = r.ReadUInt16();
                        if (lamps > 0)
                        {
                            f.lampChanges = new List<KeyValuePair<string, int>>(lamps);
                            for (int i = 0; i < lamps; i++) f.lampChanges.Add(new KeyValuePair<string, int>(r.ReadString(), r.ReadInt32()));
                        }
                        if (version >= 2)
                        {
                            f.hasRawRoot = r.ReadByte() != 0;
                            if (f.hasRawRoot) { f.rawRoot = ReadPose(r); f.rawRootScale = ReadVec(r); }
                            int devices = r.ReadUInt16();
                            if (devices > 0)
                            {
                                f.devices = new List<Device>(devices);
                                for (int i = 0; i < devices; i++)
                                    f.devices.Add(new Device { kind = r.ReadByte(), serial = r.ReadString(), pose = ReadPose(r) });
                            }
                        }
                        if (version >= 3)
                        {
                            int clips = r.ReadUInt16();
                            if (clips > 0)
                            {
                                f.expression = new List<(string, float)>(clips);
                                for (int i = 0; i < clips; i++) f.expression.Add((r.ReadString(), r.ReadSingle()));
                            }
                        }
                        if (version >= 4)
                        {
                            f.leftFingers = new Vector2(r.ReadSingle(), r.ReadSingle());
                            f.rightFingers = new Vector2(r.ReadSingle(), r.ReadSingle());
                        }
                        log.Frames.Add(f);
                    }
                }
                catch (EndOfStreamException) { }        // last frame cut short: keep what was read
            }
            foreach (var f in log.Frames) if (f.hasAvatar && (log.Version < 2 || f.hasRawRoot)) { log.HasRecordedPose = true; break; }
            return log;
        }

        /// <summary>Index of the last frame at or before time t (0 if t is before the first).</summary>
        public int IndexAt(double t)
        {
            int lo = 0, hi = Frames.Count - 1;
            if (hi < 0) return -1;
            if (t <= Frames[0].time) return 0;
            if (t >= Frames[hi].time) return hi;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (Frames[mid].time <= t) lo = mid; else hi = mid - 1;
            }
            return lo;
        }

        /// <summary>All lamp values as they were at frame index i (changes applied from the start).</summary>
        public void LampsAt(int i, Dictionary<string, int> into)
        {
            into.Clear();
            for (int k = 0; k <= i && k < Frames.Count; k++)
            {
                var ch = Frames[k].lampChanges;
                if (ch == null) continue;
                foreach (var kv in ch) into[kv.Key] = kv.Value;
            }
        }

        /// <summary>The newest recording folder under root (folders are named by date and time), or null.</summary>
        public static string Latest(string root)
        {
            if (!Directory.Exists(root)) return null;
            string best = null;
            foreach (var d in Directory.GetDirectories(root))
                if (File.Exists(Path.Combine(d, "motion.vdmx")) &&
                    (best == null || string.CompareOrdinal(Path.GetFileName(d), Path.GetFileName(best)) > 0))
                    best = d;
            return best;
        }

        static Pose ReadPose(BinaryReader r) => new Pose { pos = ReadVec(r), rot = ReadQuat(r) };
        static Vector3 ReadVec(BinaryReader r) => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        static Quaternion ReadQuat(BinaryReader r) => new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
    }
}
