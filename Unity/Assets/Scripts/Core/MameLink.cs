using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace VRDanceManiax
{
    /// <summary>
    /// Sends the sensor states to MAME's vrdmx Lua plugin over 127.0.0.1 (TCP). MAME must be running with the
    /// plugin; it listens, this connects and keeps retrying until it gets through.
    /// Each message is one line: a decimal number whose bits are the pressed inputs, 9 bits per player
    /// (UL, UR, D0L, D0R, D1L, D1R, Select L, Select R, Start); see plugins/vrdmx/init.lua.
    /// Sent on every change and as a keep-alive every keepAliveSeconds.
    /// The plugin sends the machine's lamp outputs back on the same connection ("L name value" lines); they are
    /// read on the connect thread and exposed through Lamps / Lamp(name).
    /// </summary>
    public class MameLink : MonoBehaviour
    {
        public SensorRig rig;
        [Tooltip("Must match PORT in the vrdmx plugin.")]
        public int port = 25731;
        [Range(0.02f, 1f)] public float keepAliveSeconds = 0.1f;

        [Header("Lower sensor -> MAME inputs")]
        [Tooltip("MAME splits each lower sensor into D0 and D1 (the real sensor has two stacked beams). " +
                 "Tested: D0 alone registers lower notes, so D1 is off by default.")]
        public bool lowerPressesD0 = true;
        public bool lowerPressesD1 = false;

        public bool Connected => Replaying || (_client != null && _client.Connected);
        public int LastSentState { get; private set; }
        /// <summary>When the last change of state went out to MAME (Stopwatch ticks), for latency checks.</summary>
        public long StateSentTicks { get; private set; }

        TcpClient _client;
        NetworkStream _stream;
        Thread _connector;
        volatile bool _running;
        readonly object _lock = new object();
        float _nextKeepAlive;
        int _extraBits;                 // select/start, set by other components

        void OnEnable()
        {
            _running = true;
            _connector = new Thread(ConnectLoop) { IsBackground = true, Name = "MameLink connect" };
            _connector.Start();
        }

        void OnDisable()
        {
            _running = false;
            lock (_lock)
            {
                try { if (_client != null && _client.Connected) Write(0); } catch { }
                _stream?.Dispose();
                _client?.Close();
                _client = null;
                _stream = null;
            }
        }

        void ConnectLoop()
        {
            while (_running)
            {
                bool need;
                lock (_lock) need = _client == null || !_client.Connected;
                if (need)
                {
                    try
                    {
                        var c = new TcpClient { NoDelay = true };
                        c.Connect("127.0.0.1", port);
                        NetworkStream s = c.GetStream();
                        lock (_lock) { _client = c; _stream = s; }
                        _pluginVersion = null; _pluginFeatures = null; _mameVersion = null;
                        _connectedTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                        ReadLoop(s);        // returns when the connection ends
                        lock (_lock)
                        {
                            if (_stream == s) { _stream.Dispose(); _client.Close(); _stream = null; _client = null; }
                        }
                        _lamps.Clear();
                    }
                    catch (SocketException) { }
                }
                Thread.Sleep(1000);
            }
        }

        // ---- lamp outputs coming back from MAME: lines "L <name> <value>" ----

        readonly ConcurrentDictionary<string, int> _lamps = new ConcurrentDictionary<string, int>();

        /// <summary>Every lamp output MAME has reported, name -> value (0 = off). During a replay: the recorded lamps.</summary>
        public IReadOnlyDictionary<string, int> Lamps => Replaying ? (IReadOnlyDictionary<string, int>)ReplayLamps : _lamps;

        /// <summary>Value of one lamp output, 0 if MAME has not reported it.</summary>
        public int Lamp(string name)
        {
            if (name == null) return 0;
            if (Replaying) return ReplayLamps.TryGetValue(name, out int r) ? r : 0;
            return _lamps.TryGetValue(name, out int v) ? v : 0;
        }

        /// <summary>
        /// Set by MotionPlayer while it replays a recording: nothing is sent to MAME, and Lamps / Lamp / Connected
        /// answer from ReplayLamps (filled by the player) instead of the live MAME connection.
        /// </summary>
        public bool Replaying { get; set; }
        public readonly Dictionary<string, int> ReplayLamps = new Dictionary<string, int>();

        void ReadLoop(NetworkStream s)
        {
            var buf = new byte[4096];
            var line = new StringBuilder();
            try
            {
                while (_running)
                {
                    int n = s.Read(buf, 0, buf.Length);
                    if (n <= 0) return;
                    for (int i = 0; i < n; i++)
                    {
                        char ch = (char)buf[i];
                        if (ch != '\n') { line.Append(ch); continue; }
                        ParseLine(line.ToString());
                        line.Clear();
                    }
                }
            }
            catch (Exception) { }   // stream closed by Send's error path or OnDisable
        }

        // ---- frame numbers and MAME's own video recording (see the plugin's handle_command) ----

        volatile int _mameFrame = -1, _recStartFrame = -1, _recStopFrame = -1;
        volatile string _recName, _recError;

        /// <summary>MAME's frame number as last reported (frames since the machine started), -1 before any.</summary>
        public int MameFrame => _mameFrame;
        /// <summary>Frame after which MAME's AVI recording started (its first video frame), -1 if not recording.</summary>
        public int RecordingStartFrame => _recStartFrame;
        public int RecordingStopFrame => _recStopFrame;
        /// <summary>File name of the AVI MAME is writing (in MAME's snapshot folder).</summary>
        public string RecordingName => _recName;
        public string RecordingError => _recError;

        /// <summary>The plugin version this app was made with. An older plugin (or one that sends no version,
        /// before 0.2.0) still takes inputs, but may lack newer parts such as the screen pixels.</summary>
        public const string ExpectedPluginVersion = "0.4.0";
        volatile string _pluginVersion, _pluginFeatures, _mameVersion;
        long _connectedTicks;
        /// <summary>From the plugin's "V" line, sent every second; null until one arrived.</summary>
        public string PluginVersion => _pluginVersion;
        public string MameVersion => _mameVersion;
        /// <summary>True when the plugin says this part works here: "pixels", "mark", "record" or "sound".</summary>
        public bool PluginHas(string feature) =>
            _pluginFeatures != null && Array.IndexOf(_pluginFeatures.Split(','), feature) >= 0;
        public bool PluginOutdated => _pluginVersion == null || new Version(_pluginVersion) < new Version(ExpectedPluginVersion);

        /// <summary>One line about the plugin for status displays, or "" when everything is as expected.</summary>
        public string PluginNote
        {
            get
            {
                if (!Connected || Replaying) return "";
                if (_pluginVersion == null)
                    // the plugin says its version every second: give it a moment after connecting
                    return (System.Diagnostics.Stopwatch.GetTimestamp() - _connectedTicks) <
                           3 * System.Diagnostics.Stopwatch.Frequency ? "" : Loc.T($"old vrdmx plugin: copy plugins/vrdmx (version {ExpectedPluginVersion}) into MAME",
                                 $"예전 vrdmx 플러그인: plugins/vrdmx({ExpectedPluginVersion})를 MAME에 복사하세요",
                                 $"古いvrdmxプラグイン: plugins/vrdmx (バージョン {ExpectedPluginVersion}) をMAMEにコピーしてください");
                if (PluginOutdated)
                    return Loc.T($"vrdmx plugin {_pluginVersion} is older than {ExpectedPluginVersion}: update it",
                                 $"vrdmx 플러그인 {_pluginVersion}은 {ExpectedPluginVersion}보다 예전 버전: 새로 복사하세요",
                                 $"vrdmxプラグイン {_pluginVersion} は {ExpectedPluginVersion} より古いです: 更新してください");
                return "";
            }
        }

        /// <summary>Asks MAME to record its screen and sound to name (.avi, in MAME's snapshot folder).</summary>
        public void StartMameRecording(string name)
        {
            _recStartFrame = -1; _recStopFrame = -1; _recName = null; _recError = null;
            SendCommand("REC START " + name);
        }

        public void StopMameRecording() => SendCommand("REC STOP");

        // sound.wav for the app's own game video (see start_sound in the plugin)
        volatile int _soundStart = -1, _soundStop = -1;
        volatile string _soundPath;
        double _soundStartTime;
        /// <summary>MAME frame after which the sound file starts, -1 until MAME has answered StartSound.</summary>
        public int SoundStartFrame => _soundStart;
        /// <summary>Set once the sound file is complete (after StopSound), -1 before.</summary>
        public int SoundStopFrame => _soundStop;
        public string SoundPath => _soundPath;
        /// <summary>MAME's clock (s) at that frame.</summary>
        public double SoundStartTime => _soundStartTime;

        /// <summary>Asks MAME to write its sound to a WAV file; SoundStartFrame and SoundPath tell when and where. Problems
        /// end up in RecordingError.</summary>
        public void StartSound()
        {
            _soundStart = _soundStop = -1; _soundPath = null; _recError = null;
            SendCommand("SND START");
        }

        public void StopSound() => SendCommand("SND STOP");

        volatile int _markFrame = -1;
        /// <summary>MAME frame on which the last sync mark (coded grid, top-left) was first drawn; -1 = none yet.</summary>
        public int MarkFrame => _markFrame;

        /// <summary>Asks MAME to show a sync mark for a screen capture: a 4x4 grid in the screen's top-left corner
        /// for 8 frames, top row white-black-white-black, the other 12 cells each frame's MAME frame number (low 12
        /// bits) in binary. MarkFrame tells which frame it started on.</summary>
        public void SendMark()
        {
            _markFrame = -1;
            SendCommand("MARK");
        }

        /// <summary>Asks the plugin to send (or stop sending) the screen pixels on port + 1 (MamePixelFeed). Safe to
        /// call repeatedly; false when it did not ask: MAME is not connected, or the plugin has not told its version yet
        /// (it does every second), which decides the format to ask for.</summary>
        public bool RequestPixels(bool on)
        {
            if (on && _pluginVersion == null &&
                System.Diagnostics.Stopwatch.GetTimestamp() - _connectedTicks < 3 * System.Diagnostics.Stopwatch.Frequency) return false;
            lock (_lock)
            {
                if (_stream == null) return false;
                try
                {
                    byte[] bytes = Encoding.ASCII.GetBytes(!on ? "PIX OFF\n" : PluginHas("sound") ? "PIX ON 2\n" : "PIX ON\n");
                    _stream.Write(bytes, 0, bytes.Length);
                    return true;
                }
                catch { return false; }     // the send loop notices a broken connection
            }
        }

        void SendCommand(string line)
        {
            lock (_lock)
            {
                if (_stream == null) { _recError = "MAME not connected"; return; }
                try
                {
                    byte[] bytes = Encoding.ASCII.GetBytes(line + "\n");
                    _stream.Write(bytes, 0, bytes.Length);
                }
                catch (Exception e) { _recError = e.Message; }
            }
        }

        void ParseLine(string text)
        {
            if (text.Length > 2 && text[1] == ' ')
            {
                switch (text[0])
                {
                    case 'F':
                        if (int.TryParse(text.Substring(2), out int f)) _mameFrame = f;
                        return;
                    case 'R':           // "R <frame> <name>"
                    {
                        var parts = text.Split(' ');
                        if (parts.Length >= 3 && int.TryParse(parts[1], out int r)) { _recName = parts[2]; _recStartFrame = r; }
                        return;
                    }
                    case 'W':           // "W <frame> <MAME's clock> <path, may have spaces>"
                    {
                        var parts = text.Split(new[] { ' ' }, 4);
                        if (parts.Length == 4 && int.TryParse(parts[1], out int w) &&
                            double.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double at))
                        { _soundPath = parts[3].TrimEnd('\r'); _soundStartTime = at; _soundStart = w; }
                        return;
                    }
                    case 'X':
                        if (int.TryParse(text.Substring(2), out int x)) _soundStop = x;
                        return;
                    case 'S':
                        if (int.TryParse(text.Substring(2), out int s)) _recStopFrame = s;
                        return;
                    case 'M':
                        if (int.TryParse(text.Substring(2), out int m)) _markFrame = m;
                        return;
                    case 'E':
                        _recError = text.Substring(2);
                        return;
                    case 'V':           // "V <plugin version> <features> <MAME version, may have spaces>"
                    {
                        var parts = text.Split(new[] { ' ' }, 4);
                        if (parts.Length >= 3 && Version.TryParse(parts[1], out _))
                        {
                            _pluginFeatures = parts[2];
                            _mameVersion = parts.Length > 3 ? parts[3] : "?";
                            _pluginVersion = parts[1];
                        }
                        return;
                    }
                }
            }
            // "L name value": the name may itself contain spaces, so split at the first and last space
            if (text.Length < 4 || text[0] != 'L' || text[1] != ' ') return;
            int last = text.LastIndexOf(' ');
            if (last <= 2) return;
            string name = text.Substring(2, last - 2);
            if (int.TryParse(text.Substring(last + 1), out int v)) _lamps[name] = v;
            else if (float.TryParse(text.Substring(last + 1), System.Globalization.NumberStyles.Float,
                                    System.Globalization.CultureInfo.InvariantCulture, out float f)) _lamps[name] = (int)f;
        }

        /// <summary>Press or release select/start (bit 6 Select L, 7 Select R, 8 Start) for a player (1 or 2).</summary>
        public void SetButton(int player, int bit, bool pressed)
        {
            SetBit((player - 1) * 9 + bit, pressed);
        }

        /// <summary>Cabinet-wide inputs after the two players' 18 bits (see the vrdmx plugin).</summary>
        public const int TestBit = 18, ServiceBit = 19, Coin1Bit = 20, Coin2Bit = 21;

        /// <summary>Press or release one input bit (0-17 the players' inputs, TestBit, ServiceBit, Coin1Bit, Coin2Bit).</summary>
        public void SetBit(int bit, bool pressed)
        {
            int mask = 1 << bit;
            _extraBits = pressed ? _extraBits | mask : _extraBits & ~mask;
        }

        void Update()
        {
            if (Replaying) return;                      // a replay sends nothing to MAME
            int state = BuildState();
            if (state != LastSentState || Time.unscaledTime >= _nextKeepAlive) Send(state);
        }

        /// <summary>The bits a sensor can set in the state sent to MAME (a lower sensor has two).</summary>
        public static int SensorMask(SensorZone z)
        {
            int b = (z.player - 1) * 9 + (z.side == SensorSide.Left ? 0 : 1);
            return z.row == SensorRow.Upper ? 1 << b : 1 << (b + 2) | 1 << (b + 4);
        }

        int BuildState()
        {
            int s = _extraBits;
            if (rig == null) return s;
            foreach (var z in rig.Zones)
            {
                if (!z.IsPressed) continue;
                int b = (z.player - 1) * 9;
                bool left = z.side == SensorSide.Left;
                if (z.row == SensorRow.Upper) s |= 1 << (b + (left ? 0 : 1));
                else
                {
                    if (lowerPressesD0) s |= 1 << (b + (left ? 2 : 3));
                    if (lowerPressesD1) s |= 1 << (b + (left ? 4 : 5));
                }
            }
            return s;
        }

        void Send(int state)
        {
            _nextKeepAlive = Time.unscaledTime + keepAliveSeconds;
            lock (_lock)
            {
                if (_stream == null) return;
                try
                {
                    Write(state);
                    if (state != LastSentState) StateSentTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                    LastSentState = state;
                }
                catch (Exception)
                {
                    _stream.Dispose(); _client.Close();
                    _stream = null; _client = null;     // the connect loop retries
                }
            }
        }

        void Write(int state)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(state + "\n");
            _stream.Write(bytes, 0, bytes.Length);
        }
    }
}
