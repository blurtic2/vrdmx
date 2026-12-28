using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;
using Debug = UnityEngine.Debug;

namespace VRDanceManiax
{
    /// <summary>
    /// Measures the delay from sending a sensor press to MAME until the game's screen showing it reaches Unity. Use it on a screen that shows the sensor's state,
    /// such as the game's I/O check: press F6 and leave it alone for about a minute.
    ///
    /// It first learns which pixels change when the sensor turns on (screen with the sensor off
    /// vs on), then presses and releases the sensor at uneven intervals and times each edge: from the moment the
    /// new state went out to MAME (MameLink.StateSentTicks) until the first frame whose changed pixels show the
    /// new state, read back from the texture the screen shows. Results go to the console ("LATENCY ...") and
    /// to the desktop tester's text. The time to show the picture in the headset is not part of this.
    /// </summary>
    [DefaultExecutionOrder(90)]      // after DesktopTester (sets forcePressed from the keys), before SensorRig (100)
    public class LatencyProbe : MonoBehaviour, DesktopTester.IHudSource
    {
        public MameScreen screen;
        public MameLink link;
        public SensorRig rig;
        public Key startKey = Key.F6;
        [Tooltip("The sensor that is pressed and released.")]
        public int player = 1;
        public SensorRow row = SensorRow.Upper;
        public SensorSide side = SensorSide.Left;
        [Range(4, 60)] public int edgesPerRun = 20;
        [Tooltip("How many times to measure.")]
        [Range(1, 4)] public int rounds = 2;

        string _status = "";
        readonly List<string> _results = new List<string>();
        Coroutine _run;
        SensorZone _zone;
        bool _force;

        // the newest frame, as 32-bit pixels, and when Unity had it
        int[] _frame;
        long _frameTicks;
        int _frameSerial;

        static readonly double TickMs = 1000.0 / Stopwatch.Frequency;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AttachToScene()
        {
            if (!Application.isEditor) return;          // a development tool: not in the built app
            var s = FindAnyObjectByType<MameScreen>();
            if (s == null || s.GetComponent<LatencyProbe>() != null) return;
            s.gameObject.AddComponent<LatencyProbe>();
        }

        void Awake()
        {
            if (screen == null) screen = GetComponent<MameScreen>();
            if (screen == null) screen = FindAnyObjectByType<MameScreen>();
            if (link == null) link = FindAnyObjectByType<MameLink>();
            if (rig == null) rig = FindAnyObjectByType<SensorRig>();
        }

        void OnEnable()
        {
            DesktopTester.AddHudSource(this);
        }

        void OnDisable()
        {
            DesktopTester.RemoveHudSource(this);
            Stop();
        }

        public void AddHudLines(List<string> lines, bool desktopMode)
        {
            if (link != null && link.Replaying) return;
            if (_run != null) lines.Add($"<color=#ffd060>LATENCY</color> {_status}  ({startKey}: stop)");
            else if (desktopMode) lines.Add(Loc.T($"{startKey}: measure screen delay (on the I/O check screen)",
                                                  $"{startKey}: 화면 지연 측정 (I/O 체크 화면에서)",
                                                  $"{startKey}: 画面の遅延を測る (I/Oチェック画面で)"));
            foreach (var r in _results) lines.Add("  " + r);
        }

        void Update()
        {
            var kb = Typing.Shortcuts;
            if (kb != null && kb[startKey].wasPressedThisFrame)
            {
                if (_run != null) Stop();
                else _run = StartCoroutine(Run());
            }
            if (_run != null && _zone != null) _zone.forcePressed = _force;

            // read back the texture the screen shows, as it will be drawn this frame (MameScreen.Update, which uploads it,
            // runs before this). It is scaled down to ReadW x ReadH and read synchronously (a stall, but only while measuring).
            var tex = _run != null && screen.Capturing ? screen.ShownTexture : null;
            if (tex != null)
            {
                if (_rt == null)
                {
                    _rt = new RenderTexture(ReadW, ReadH, 0, RenderTextureFormat.ARGB32);
                    _read = new Texture2D(ReadW, ReadH, TextureFormat.RGBA32, false);
                }
                var prev = RenderTexture.active;
                Graphics.Blit(tex, _rt);
                RenderTexture.active = _rt;
                _read.ReadPixels(new Rect(0, 0, ReadW, ReadH), 0, 0, false);
                RenderTexture.active = prev;
                var ints = MemoryMarshal.Cast<byte, int>(_read.GetRawTextureData<byte>().AsReadOnlySpan());
                if (_frame == null || _frame.Length != ints.Length) _frame = new int[ints.Length];
                if (!ints.SequenceEqual(_frame))
                {
                    ints.CopyTo(_frame);
                    _frameTicks = Stopwatch.GetTimestamp();
                    _frameSerial++;
                }
            }
        }

        const int ReadW = 320, ReadH = 240;
        RenderTexture _rt;
        Texture2D _read;

        void OnDestroy()
        {
            if (_rt != null) _rt.Release();
            if (_rt != null) Destroy(_rt);
            if (_read != null) Destroy(_read);
        }

        void Stop()
        {
            if (_run != null) StopCoroutine(_run);
            _run = null;
            if (_zone != null) _zone.forcePressed = false;
            _force = false;
        }

        IEnumerator Run()
        {
            _results.Clear();
            _zone = rig != null ? rig.Find(player, row, side) : null;
            if (_zone == null || screen == null || link == null) { _status = "no sensor, screen or link"; _run = null; yield break; }
            var log = new StringBuilder();
            for (int round = 0; round < rounds; round++)
            {
                var samples = new List<double>();
                yield return Measure(samples);
                string line = samples.Count == 0 ? _status : Summary(samples);
                _results.Add(line);
                log.AppendLine("LATENCY " + line);
                Debug.Log("LATENCY " + line);
            }
            _force = false;
            _zone.forcePressed = false;
            _status = "done";
            Debug.Log("LATENCY done\n" + log);
            _run = null;
        }

        IEnumerator Measure(List<double> samples)
        {
            _frame = null;
            _force = false;
            _status = "waiting for the picture";
            float until = Time.unscaledTime + 5f;
            while (!(screen.Capturing && _frame != null) && Time.unscaledTime < until) yield return null;
            if (_frame == null) { _status = "no picture"; yield break; }

            // learn which pixels change with the sensor
            _status = "learning";
            yield return new WaitForSecondsRealtime(1.0f);
            var off = (int[])_frame.Clone();
            _force = true;
            yield return new WaitForSecondsRealtime(1.0f);
            var on = (int[])_frame.Clone();
            _force = false;
            yield return new WaitForSecondsRealtime(1.0f);
            if (on.Length != off.Length) { _status = "the screen size changed while learning"; yield break; }
            var mask = new List<int>();
            for (int i = 0; i < on.Length; i++) if (on[i] != off[i]) mask.Add(i);
            if (mask.Count == 0) { _status = "nothing on screen changed with the sensor (I/O check screen?)"; yield break; }

            var rnd = new System.Random(1234);
            for (int e = 0; e < edgesPerRun; e++)
            {
                bool press = e % 2 == 0;
                _status = $"edge {e + 1}/{edgesPerRun} ({mask.Count} pixels change)";
                long before = link.StateSentTicks;
                _force = press;
                // wait for the new state to go out
                float timeout = Time.unscaledTime + 1f;
                while (link.StateSentTicks == before && Time.unscaledTime < timeout) yield return null;
                if (link.StateSentTicks == before) { _status = "MAME not connected?"; yield break; }
                long sent = link.StateSentTicks;
                int serial = _frameSerial;
                var target = press ? on : off;
                bool seen = false;
                timeout = Time.unscaledTime + 1f;
                while (Time.unscaledTime < timeout)
                {
                    if (_frameSerial != serial)
                    {
                        serial = _frameSerial;
                        if (_frame.Length == target.Length && _frameTicks > sent && Matches(_frame, target, mask))
                        {
                            samples.Add((_frameTicks - sent) * TickMs);
                            seen = true;
                            break;
                        }
                    }
                    yield return null;
                }
                if (!seen) Debug.LogWarning($"LATENCY edge {e + 1} not seen within 1 s");
                // uneven gaps, so the edges do not lock to MAME's frame timing
                yield return new WaitForSecondsRealtime(0.25f + (float)rnd.NextDouble() * 0.25f);
            }
        }

        static bool Matches(int[] frame, int[] target, List<int> mask)
        {
            int same = 0;
            foreach (int i in mask) if (frame[i] == target[i]) same++;
            return same >= mask.Count * 0.9f;
        }

        static string Summary(List<double> s)
        {
            s.Sort();
            double sum = 0;
            foreach (var v in s) sum += v;
            double mean = sum / s.Count, median = s[s.Count / 2];
            return $"mean {mean:0.0} ms, median {median:0.0} ms, min {s[0]:0.0}, max {s[s.Count - 1]:0.0} " +
                   $"({mean / 16.667:0.0} MAME frames, {s.Count} edges)";
        }
    }
}
