using System;
using System.Net.Sockets;
using System.Threading;

namespace VRDanceManiax
{
    /// <summary>
    /// Receives MAME's screen pixels from the vrdmx plugin ("PIX ON"; see init.lua): connects to 127.0.0.1:port on
    /// a background thread and keeps reading, so MAME never waits on Unity, and keeps only the newest frame.
    /// Each frame is a 20-byte header ("VDPX", frame number, width, height, byte count; little-endian uint32)
    /// ("VDP2": and MAME's clock in seconds as a double) followed by the pixels, 32 bits each (B, G, R, A), top row first.
    /// </summary>
    public sealed class MamePixelFeed : IDisposable
    {
        readonly int _port;
        readonly object _lock = new object();
        Thread _thread;
        volatile bool _running;
        TcpClient _client;

        byte[] _latest;                 // newest complete frame (swapped with _spare by the reader)
        int _latestW, _latestH, _latestFrame, _latestLength;
        bool _fresh;                    // _latest not taken yet

        public bool Connected { get; private set; }
        /// <summary>Frames received since the start.</summary>
        public long FramesReceived;
        /// <summary>Frames that arrived after a newer one replaced them before Unity took them.</summary>
        public long FramesSkipped;
        public string LastError { get; private set; } = "";
        /// <summary>The frames carry MAME's clock ("VDP2"), which a recording needs.</summary>
        public volatile bool HasClock;
        /// <summary>Gets every frame as it arrives, on the reader thread.</summary>
        public volatile FrameHandler FrameTap;
        /// <summary>time: MAME's clock (s), -1 from a plugin before 0.4.0. The buffer is only valid during the call.</summary>
        public delegate void FrameHandler(byte[] pixels, int width, int height, int frame, double time);

        public MamePixelFeed(int port) => _port = port;

        public void Start()
        {
            if (_running) return;
            _running = true;
            _thread = new Thread(Run) { IsBackground = true, Name = "MAME pixel feed" };
            _thread.Start();
        }

        public void Dispose()
        {
            _running = false;
            try { _client?.Close(); } catch { }
            _thread = null;
        }

        /// <summary>The newest frame if there is one Unity has not taken yet. The buffer stays valid until the next
        /// call (the reader writes into a different one).</summary>
        public bool TakeLatest(ref byte[] buffer, out int width, out int height, out int frame, out int length)
        {
            lock (_lock)
            {
                width = _latestW; height = _latestH; frame = _latestFrame; length = _latestLength;
                if (!_fresh) return false;
                // hand the newest buffer out and give the reader the caller's old one to fill next
                var newest = _latest;
                _latest = buffer;
                buffer = newest;
                _fresh = false;
                return true;
            }
        }

        void Run()
        {
            var header = new byte[20]; var clock = new byte[8];
            byte[] work = null;
            while (_running)
            {
                try
                {
                    using (var client = new TcpClient())
                    {
                        client.NoDelay = true;
                        client.ReceiveBufferSize = 4 << 20;
                        client.Connect("127.0.0.1", _port);
                        _client = client;
                        Connected = true;
                        LastError = "";
                        var s = client.GetStream();
                        while (_running)
                        {
                            ReadExactly(s, header, 20);
                            if (header[0] != (byte)'V' || header[1] != (byte)'D' || header[2] != (byte)'P' || header[3] != (byte)'X' && header[3] != (byte)'2')
                                throw new Exception("bad frame header");
                            int frame = BitConverter.ToInt32(header, 4);
                            int w = BitConverter.ToInt32(header, 8);
                            int h = BitConverter.ToInt32(header, 12);
                            int len = BitConverter.ToInt32(header, 16);
                            if (w <= 0 || h <= 0 || len != w * h * 4 || len > 64 << 20)
                                throw new Exception($"bad frame size {w}x{h} ({len} bytes)");
                            double time = -1;
                            HasClock = header[3] == (byte)'2';
                            if (header[3] == (byte)'2') { ReadExactly(s, clock, 8); time = BitConverter.ToDouble(clock, 0); }
                            if (work == null || work.Length < len) work = new byte[len];
                            ReadExactly(s, work, len);
                            FrameTap?.Invoke(work, w, h, frame, time);
                            lock (_lock)
                            {
                                if (_fresh) FramesSkipped++;
                                var old = _latest;
                                _latest = work;
                                work = old != null && old.Length >= len ? old : null;
                                _latestW = w; _latestH = h; _latestFrame = frame; _latestLength = len;
                                _fresh = true;
                            }
                            FramesReceived++;
                        }
                    }
                }
                catch (Exception e)
                {
                    if (_running) LastError = e.Message;
                }
                Connected = false;
                _client = null;
                if (_running) Thread.Sleep(500);     // MAME not up yet, or the plugin is not sending: try again
            }
        }

        static void ReadExactly(NetworkStream s, byte[] buffer, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = s.Read(buffer, got, count - got);
                if (n <= 0) throw new Exception("connection closed");
                got += n;
            }
        }
    }
}
