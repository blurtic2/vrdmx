using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace VRDanceManiax
{
    /// <summary>
    /// Writes the game's screen and sound to an MP4 (H.264 and AAC) while it is played, with the encoders that come with
    /// Windows (Media Foundation), so nothing has to be installed. Dance Maniax switches between 320x240 and 640x480; the
    /// video is always 640x480 (the small screen exactly doubled).
    ///
    /// Screen: frames as MAME sent them, each with MAME's clock, which alone sets its time in the video, so a lost frame
    /// shifts nothing. The game's refresh rate (59.8 to 59.9) changes with the screen mode; the video has 60 even frames
    /// a second, so a picture is shown twice every few seconds. Sound: the WAV file MAME is writing, read along as it grows.
    /// All work is done on a thread of its own; Add only copies the picture.
    /// </summary>
    public sealed class GameVideoWriter : IDisposable
    {
        public const int Width = 640, Height = 480;
        const int MaxWaiting = 30;                        // frames in memory before new ones are dropped (half a second)

        public const int FrameRate = 60;

        sealed class Picture { public byte[] data; public int w, h, frame; public double time; }

        readonly string _path, _wav;
        readonly double _startTime;                       // MAME's clock at time 0 of the video
        readonly int _bitrate;
        readonly Queue<Picture> _waiting = new Queue<Picture>();
        readonly Stack<Picture> _free = new Stack<Picture>();
        readonly Thread _thread;
        bool _stop;

        /// <summary>About every second, a MAME frame number and its time in the video (read it once Done).</summary>
        public readonly List<(int frame, double time)> Times = new List<(int, double)>();
        public int LastFrame { get; private set; } = -1;
        public int Written { get; private set; }
        public int Dropped { get; private set; }
        /// <summary>Average time one frame takes to convert and encode (ms).</summary>
        public double FrameMs { get; private set; }
        public string Error { get; private set; }
        public bool Done { get; private set; }

        /// <summary>startTime: MAME's clock when the sound starts. wav: the sound file MAME writes (null: no sound).</summary>
        public GameVideoWriter(string path, double startTime, string wav, int bitrate = 5000000)
        {
            _path = path; _startTime = startTime; _wav = wav; _bitrate = bitrate;
            _thread = new Thread(Run) { IsBackground = true, Name = "Game video", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }

        /// <summary>Takes a copy of one frame (B, G, R, A, top row first). From any thread; never waits for the encoder.</summary>
        public void Add(byte[] pixels, int w, int h, int frame, double time)
        {
            Picture p = null;
            lock (_waiting)
            {
                if (_stop || Error != null) return;
                if (_waiting.Count >= MaxWaiting) { Dropped++; return; }
                if (_free.Count > 0) p = _free.Pop();
            }
            if (p == null) p = new Picture();
            int size = w * h * 4;
            if (p.data == null || p.data.Length < size) p.data = new byte[size];
            Buffer.BlockCopy(pixels, 0, p.data, 0, size);
            p.w = w; p.h = h; p.frame = frame; p.time = time - _startTime;
            lock (_waiting) { _waiting.Enqueue(p); Monitor.Pulse(_waiting); }
        }

        /// <summary>Ends the video. The file is complete once Done is true (call after MAME has closed the WAV).</summary>
        public void Stop() { lock (_waiting) { _stop = true; Monitor.Pulse(_waiting); } }

        public void Dispose() { Stop(); _thread.Join(5000); }

        // ---- the writing thread ----

        IntPtr _writer;
        int _video, _audio = -1;
        FileStream _sound;
        int _soundRate, _soundChannels;
        long _soundWritten;                               // sample frames
        byte[] _soundBuffer;

        void Run()
        {
            bool started = false;
            long shown = 0;                               // video frames written
            double lastTime = 0;
            var watch = new System.Diagnostics.Stopwatch();
            var nv12 = new byte[Width * Height * 3 / 2];
            try
            {
                Check(MFStartup(0x00020070, 0), "MFStartup");
                started = true;
                while (true)
                {
                    Picture p = null;
                    lock (_waiting)
                    {
                        while (_waiting.Count == 0 && !_stop) Monitor.Wait(_waiting);
                        if (_waiting.Count > 0) p = _waiting.Dequeue();
                    }
                    if (p == null) break;                 // stopped, and everything is written
                    if (p.time < 0) { lock (_waiting) _free.Push(p); continue; }      // from before the sound started
                    if (_writer == IntPtr.Zero) Open();
                    // (a jump: MAME was restarted or a state was loaded)
                    if (p.frame > LastFrame && (LastFrame < 0 || p.time - shown / (double)FrameRate < 30))
                    {
                        watch.Restart();
                        long slot = (long)Math.Round(p.time * FrameRate);
                        if (LastFrame < 0) ToNv12(p.data, p.w, p.h, nv12);          // also fills the time before it
                        while (shown < slot) WriteFrame(nv12, shown++);             // the picture before this one, until now
                        if (LastFrame >= 0) ToNv12(p.data, p.w, p.h, nv12);
                        if (Times.Count == 0 || p.time - Times[Times.Count - 1].time >= 1) Times.Add((p.frame, p.time));
                        LastFrame = p.frame;
                        lastTime = p.time;
                        Written++;
                        CopySound(false);
                        FrameMs += (watch.Elapsed.TotalMilliseconds - FrameMs) / Math.Min(Written, 200);
                    }
                    lock (_waiting) _free.Push(p);
                }
                if (_writer != IntPtr.Zero)
                {
                    if (LastFrame >= 0)
                    {
                        WriteFrame(nv12, shown);
                        if (LastFrame > Times[Times.Count - 1].frame) Times.Add((LastFrame, lastTime));
                    }
                    CopySound(true);
                    Check(Call<Plain>(_writer, 11)(_writer), "Finalize");
                }
            }
            catch (Exception e) { Error = e.Message; }
            finally
            {
                _sound?.Dispose();
                if (_writer != IntPtr.Zero) Marshal.Release(_writer);
                if (started) MFShutdown();
                Done = true;
            }
        }

        void WriteFrame(byte[] nv12, long n)
        {
            long at = n * 10000000 / FrameRate;
            Write(_video, nv12, nv12.Length, at, (n + 1) * 10000000 / FrameRate - at);
        }

        void Open()
        {
            Check(MFCreateAttributes(out var options, 1), "attributes");
            SetInt(options, DisableThrottling, 1);
            Check(MFCreateSinkWriterFromURL(_path, IntPtr.Zero, options, out _writer), "create " + _path);
            Marshal.Release(options);

            ulong size = (ulong)Width << 32 | Height, rate = (ulong)FrameRate << 32 | 1;
            IntPtr type = NewType(MajorVideo, H264);
            SetInt(type, AvgBitrate, _bitrate); SetInt(type, Interlace, 2); SetInt(type, Profile, 66);
            SetLong(type, FrameSize, size); SetLong(type, RateKey, rate); SetLong(type, PixelAspect, 1ul << 32 | 1);
            SetInt(type, YuvMatrix, 2); SetInt(type, NominalRange, 2); SetInt(type, Primaries, 2); SetInt(type, Transfer, 5);
            Check(Call<AddStream>(_writer, 3)(_writer, type, out _video), "video stream");
            Marshal.Release(type);
            type = NewType(MajorVideo, Nv12);
            SetInt(type, Interlace, 2);
            SetLong(type, FrameSize, size); SetLong(type, RateKey, rate); SetLong(type, PixelAspect, 1ul << 32 | 1);
            SetInt(type, YuvMatrix, 2); SetInt(type, NominalRange, 2); SetInt(type, Primaries, 2); SetInt(type, Transfer, 5);
            Check(Call<SetInput>(_writer, 4)(_writer, _video, type, IntPtr.Zero), "video input");
            Marshal.Release(type);

            if (OpenSound())
            {
                type = NewType(MajorAudio, Aac);
                SetInt(type, SamplesPerSecond, _soundRate); SetInt(type, Channels, _soundChannels); SetInt(type, BitsPerSample, 16);
                SetInt(type, BytesPerSecond, 24000);       // 192 kbit/s
                Check(Call<AddStream>(_writer, 3)(_writer, type, out _audio), "sound stream");
                Marshal.Release(type);
                type = NewType(MajorAudio, Pcm);
                SetInt(type, SamplesPerSecond, _soundRate); SetInt(type, Channels, _soundChannels); SetInt(type, BitsPerSample, 16);
                SetInt(type, BlockAlign, _soundChannels * 2); SetInt(type, BytesPerSecond, _soundRate * _soundChannels * 2);
                Check(Call<SetInput>(_writer, 4)(_writer, _audio, type, IntPtr.Zero), "sound input");
                Marshal.Release(type);
            }
            Check(Call<Plain>(_writer, 5)(_writer), "BeginWriting");
        }

        // ---- sound ----

        /// <summary>The WAV's header; it may take a moment until MAME has written it.</summary>
        bool OpenSound()
        {
            if (_wav == null) return false;
            for (int n = 0; n < 40 && _sound == null; n++)
            {
                try
                {
                    var f = new FileStream(_wav, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (f.Length >= 44) _sound = f; else f.Dispose();
                }
                catch (IOException) { }
                if (_sound == null) Thread.Sleep(25);
            }
            if (_sound == null) return false;
            var h = new byte[44];
            _sound.Read(h, 0, 44);
            _soundChannels = BitConverter.ToInt16(h, 22);
            _soundRate = BitConverter.ToInt32(h, 24);
            if (h[0] == 'R' && h[8] == 'W' && BitConverter.ToInt16(h, 34) == 16 && (_soundChannels == 1 || _soundChannels == 2)
                && (_soundRate == 44100 || _soundRate == 48000)) return true;
            Dispose(ref _sound);
            return false;
        }

        static void Dispose(ref FileStream f) { f.Dispose(); f = null; }

        void CopySound(bool all)
        {
            if (_audio < 0) return;
            int block = _soundChannels * 2;
            if (_soundBuffer == null) _soundBuffer = new byte[_soundRate / 10 * block];
            while (true)
            {
                int have = (int)Math.Min(_sound.Length - _sound.Position, _soundBuffer.Length) / block * block;
                if (have <= 0 || !all && have < _soundBuffer.Length / 4) return;
                int got = 0;
                while (got < have) { int n = _sound.Read(_soundBuffer, got, have - got); if (n <= 0) break; got += n; }
                got = got / block * block;
                if (got == 0) return;
                long at = _soundWritten * 10000000 / _soundRate;
                _soundWritten += got / block;
                Write(_audio, _soundBuffer, got, at, _soundWritten * 10000000 / _soundRate - at);
            }
        }

        // ---- picture ----

        int _mapW, _mapH;
        readonly int[] _mapX = new int[Width], _mapY = new int[Height];

        /// <summary>Scales to 640x480 (nearest pixel) and converts to the encoder's format (NV12, BT.601).</summary>
        void ToNv12(byte[] from, int w, int h, byte[] to)
        {
            if (w != _mapW || h != _mapH)
            {
                _mapW = w; _mapH = h;
                for (int x = 0; x < Width; x++) _mapX[x] = x * w / Width * 4;
                for (int y = 0; y < Height; y++) _mapY[y] = y * h / Height * w * 4;
            }
            int uv = Width * Height;
            for (int y = 0; y < Height; y += 2)
            {
                int a = _mapY[y], b = _mapY[y + 1], ya = y * Width, yb = ya + Width;
                for (int x = 0; x < Width; x += 2)
                {
                    int x0 = _mapX[x], x1 = _mapX[x + 1], bl = 0, gr = 0, re = 0;
                    to[ya + x] = Luma(from, a + x0, ref bl, ref gr, ref re);
                    to[ya + x + 1] = Luma(from, a + x1, ref bl, ref gr, ref re);
                    to[yb + x] = Luma(from, b + x0, ref bl, ref gr, ref re);
                    to[yb + x + 1] = Luma(from, b + x1, ref bl, ref gr, ref re);
                    to[uv++] = (byte)(((-38 * re - 74 * gr + 112 * bl + 512) >> 10) + 128);
                    to[uv++] = (byte)(((112 * re - 94 * gr - 18 * bl + 512) >> 10) + 128);
                }
            }
        }

        /// <summary>One pixel's brightness; adds its colour to the sums.</summary>
        static byte Luma(byte[] p, int i, ref int bl, ref int gr, ref int re)
        {
            int b = p[i], g = p[i + 1], r = p[i + 2];
            bl += b; gr += g; re += r;
            return (byte)(((66 * r + 129 * g + 25 * b + 128) >> 8) + 16);
        }

        // ---- Media Foundation (called through the interfaces' function tables) ----

        void Write(int stream, byte[] data, int length, long time, long duration)
        {
            Check(MFCreateMemoryBuffer(length, out var buffer), "buffer");
            Check(MFCreateSample(out var sample), "sample");
            try
            {
                Check(Call<Lock>(buffer, 3)(buffer, out var at, IntPtr.Zero, IntPtr.Zero), "lock");
                Marshal.Copy(data, 0, at, length);
                Call<Plain>(buffer, 4)(buffer);
                Call<TakeInt>(buffer, 6)(buffer, length);
                Call<TakePointer>(sample, 42)(sample, buffer);
                Call<TakeLong>(sample, 36)(sample, time);
                Call<TakeLong>(sample, 38)(sample, duration);
                Check(Call<WriteSample>(_writer, 6)(_writer, stream, sample), "write");
            }
            finally { Marshal.Release(sample); Marshal.Release(buffer); }
        }

        static IntPtr NewType(Guid major, Guid sub)
        {
            Check(MFCreateMediaType(out var t), "type");
            SetGuid(t, MajorType, major); SetGuid(t, SubType, sub);
            return t;
        }

        static void SetInt(IntPtr a, Guid key, int v) => Check(Call<SetIntItem>(a, 21)(a, ref key, v), "set");
        static void SetLong(IntPtr a, Guid key, ulong v) => Check(Call<SetLongItem>(a, 22)(a, ref key, v), "set");
        static void SetGuid(IntPtr a, Guid key, Guid v) => Check(Call<SetGuidItem>(a, 24)(a, ref key, ref v), "set");

        static void Check(int hr, string what) { if (hr < 0) throw new Exception($"{what}: 0x{hr:X8}"); }

        static readonly Dictionary<IntPtr, Delegate> Calls = new Dictionary<IntPtr, Delegate>();

        static T Call<T>(IntPtr o, int slot) where T : Delegate
        {
            IntPtr f = Marshal.ReadIntPtr(Marshal.ReadIntPtr(o), slot * IntPtr.Size);
            lock (Calls)
            {
                if (Calls.TryGetValue(f, out var d) && d is T known) return known;
                var made = Marshal.GetDelegateForFunctionPointer<T>(f);
                Calls[f] = made;
                return made;
            }
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Plain(IntPtr o);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int TakeInt(IntPtr o, int v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int TakeLong(IntPtr o, long v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int TakePointer(IntPtr o, IntPtr v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetIntItem(IntPtr o, ref Guid key, int v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetLongItem(IntPtr o, ref Guid key, ulong v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetGuidItem(IntPtr o, ref Guid key, ref Guid v);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Lock(IntPtr o, out IntPtr data, IntPtr max, IntPtr length);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int AddStream(IntPtr o, IntPtr type, out int index);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetInput(IntPtr o, int index, IntPtr type, IntPtr options);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int WriteSample(IntPtr o, int index, IntPtr sample);

        [DllImport("mfplat.dll")] static extern int MFStartup(int version, int flags);
        [DllImport("mfplat.dll")] static extern int MFShutdown();
        [DllImport("mfplat.dll")] static extern int MFCreateAttributes(out IntPtr attributes, int size);
        [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IntPtr type);
        [DllImport("mfplat.dll")] static extern int MFCreateSample(out IntPtr sample);
        [DllImport("mfplat.dll")] static extern int MFCreateMemoryBuffer(int size, out IntPtr buffer);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
        static extern int MFCreateSinkWriterFromURL(string url, IntPtr stream, IntPtr attributes, out IntPtr writer);

        static Guid Fcc(int code) => new Guid(code, 0, 0x10, 0x80, 0, 0, 0xaa, 0, 0x38, 0x9b, 0x71);
        static readonly Guid MajorVideo = Fcc(0x73646976), MajorAudio = Fcc(0x73647561), H264 = Fcc(0x34363248), Nv12 = Fcc(0x3231564e),
            Aac = Fcc(0x1610), Pcm = Fcc(1),
            MajorType = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), SubType = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
            AvgBitrate = new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e"), Interlace = new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"),
            Profile = new Guid("ad76a80b-2d5c-4e0b-b375-64e520137036"), FrameSize = new Guid("1652c33d-d6b2-4012-b834-72030849a37d"),
            RateKey = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"), PixelAspect = new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"),
            YuvMatrix = new Guid("3e23d450-2c75-4d25-a00e-b91670d12327"), NominalRange = new Guid("c21b8ee5-b956-4071-8daf-325edf5cab11"),
            Primaries = new Guid("dbfbe4d7-0740-4ee0-8192-850ab0e21935"), Transfer = new Guid("5fb0fce9-be5c-4935-a811-ec838f8eed93"),
            SamplesPerSecond = new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba"), Channels = new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a"),
            BitsPerSample = new Guid("f2deb57f-40fa-4764-aa33-ed4f2d1ff669"), BytesPerSecond = new Guid("1aab75c8-cfef-451c-ab95-ac034b8e1731"),
            BlockAlign = new Guid("322de230-9eeb-43bd-ab7a-ff412251541d"), DisableThrottling = new Guid("08b845d8-2b74-4afe-9d53-be16d2d5ae4f");
    }
}
