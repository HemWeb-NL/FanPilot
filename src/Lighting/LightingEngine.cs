using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace FanPilot.Lighting
{
    /// <summary>
    /// Runs all lighting on its own thread: gathers inputs (temperatures, load, fans, audio, screen),
    /// renders every effect, applies reactive modifiers, schedules and dimming, and pushes frames to devices.
    /// </summary>
    public sealed class LightingEngine : IDisposable
    {
        private readonly object _gate = new object();
        private LightingSettings _settings;
        private int _fanPreference = 50;
        private SystemSnapshot _snapshot;
        private volatile bool _locked;
        private Thread _thread;
        private volatile bool _stop;
        private readonly List<ILightBackend> _backends = new List<ILightBackend>();
        private readonly Dictionary<string, EffectState> _states = new Dictionary<string, EffectState>();
        private readonly Dictionary<string, Rgb[]> _latest = new Dictionary<string, Rgb[]>();
        private readonly Dictionary<LightDevice, long> _lastPush = new Dictionary<LightDevice, long>();
        private readonly AudioAnalyzer _audio = new AudioAnalyzer();
        private readonly ScreenSampler _screen = new ScreenSampler();
        private EffectFrame _frame = new EffectFrame();
        private float _masterScale = 1f;

        public LightingEngine(LightingSettings settings)
        {
            _settings = Clone(settings);
        }

        public void AddBackend(ILightBackend b) { lock (_gate) _backends.Add(b); }

        public void Start()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "FanPilot lighting", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        public void UpdateSettings(LightingSettings s, int fanPreference)
        {
            lock (_gate) { _settings = Clone(s); _fanPreference = fanPreference; }
        }

        public void UpdateSnapshot(SystemSnapshot s) { lock (_gate) _snapshot = s; }
        public void SetLocked(bool locked) { _locked = locked; }

        // ------------------------------------------------------------ data for the UI (thread-safe copies)

        public sealed class DeviceInfo
        {
            public string Key, Name, Backend, Note;
            public bool Connected;
            public List<LightZone> Zones;
        }

        public List<DeviceInfo> Devices()
        {
            var list = new List<DeviceInfo>();
            lock (_gate)
                foreach (ILightBackend b in _backends)
                    foreach (LightDevice d in b.Devices)
                        list.Add(new DeviceInfo
                        {
                            Key = d.Key, Name = d.Name, Backend = d.Backend, Note = d.Note, Connected = d.Connected,
                            Zones = d.Zones.Select(z => new LightZone { Name = z.Name, LedCount = z.LedCount, Kind = z.Kind, MaxLeds = z.MaxLeds, Resizable = z.Resizable }).ToList()
                        });
            return list;
        }

        public List<KeyValuePair<string, string>> BackendStatus()
        {
            lock (_gate) return _backends.Select(b => new KeyValuePair<string, string>(b.Name, b.Status)).ToList();
        }

        public Rgb[] ZoneColors(string zoneKey)
        {
            lock (_gate)
            {
                Rgb[] c;
                return _latest.TryGetValue(zoneKey, out c) ? (Rgb[])c.Clone() : null;
            }
        }

        public EffectFrame Frame { get { lock (_gate) return _frame; } }
        public float MasterScale { get { return _masterScale; } }
        public bool AudioActive { get { return _audio.Running; } }
        public bool ScreenActive { get { return _screen.Running; } }

        // ------------------------------------------------------------ loop

        private void Run()
        {
            var sw = Stopwatch.StartNew();
            double last = 0;
            while (!_stop)
            {
                LightingSettings s;
                lock (_gate) s = _settings;
                double now = sw.Elapsed.TotalSeconds;
                float dt = (float)Math.Max(0.001, Math.Min(0.25, now - last));
                last = now;
                try
                {
                    RenderFrame(s, now, dt, sw.ElapsedMilliseconds);
                }
                catch (Exception ex)
                {
                    Log.Write("Lighting frame failed: " + ex.Message);
                    Thread.Sleep(500);
                }
                int interval = 1000 / Math.Max(10, Math.Min(60, s.Fps));
                int spent = (int)((sw.Elapsed.TotalSeconds - now) * 1000);
                Thread.Sleep(Math.Max(1, interval - spent));
            }
            Shutdown();
        }

        private void RenderFrame(LightingSettings s, double now, float dt, long ms)
        {
            List<ILightBackend> backends;
            SystemSnapshot snap;
            int fanPref;
            lock (_gate) { backends = _backends.ToList(); snap = _snapshot; fanPref = _fanPreference; }

            foreach (ILightBackend b in backends)
            {
                try { b.Poll(s); }
                catch (Exception ex) { Log.Write(b.Name + " poll failed: " + ex.Message); }
            }

            List<LightDevice> devices = backends.SelectMany(b => b.Devices).Where(d => d.Connected).ToList();

            // which inputs are needed this frame?
            var used = new List<EffectSettings>();
            if (s.SyncAll) used.Add(s.Global);
            else foreach (LightDevice d in devices)
                    for (int z = 0; z < d.Zones.Count; z++) used.Add(EffectFor(s, d.ZoneKey(z)));
            bool needAudio = s.Enabled && used.Any(e => Effects.Get(e.EffectId).NeedsAudio || e.React == ReactSource.AudioLevel || e.React == ReactSource.AudioBass);
            bool needScreen = s.Enabled && used.Any(e => Effects.Get(e.EffectId).NeedsScreen);
            if (needAudio) _audio.Start(); else _audio.Stop();
            if (needScreen) _screen.Start(); else _screen.Stop();

            EffectFrame f = BuildFrame(snap, now, dt);
            _masterScale = ComputeMasterScale(s, fanPref);
            lock (_gate) _frame = f;

            if (devices.Count == 0) return;

            if (s.SyncAll)
            {
                // one virtual strip through every enabled zone, so waves flow from device to device
                var slots = new List<KeyValuePair<LightDevice, int>>();
                int total = 0;
                foreach (LightDevice d in devices)
                    for (int z = 0; z < d.Zones.Count; z++)
                    {
                        ZoneAssignment za = s.FindZone(d.ZoneKey(z));
                        if (za != null && !za.Enabled) continue;
                        slots.Add(new KeyValuePair<LightDevice, int>(d, z));
                        total += Math.Max(1, d.Zones[z].LedCount);
                    }
                var strip = new Rgb[Math.Max(1, total)];
                Render(s.Global, f, State("global", strip.Length), strip, _masterScale);
                var frames = new Dictionary<LightDevice, Rgb[][]>();
                int pos = 0;
                foreach (LightDevice d in devices) frames[d] = BlankFrame(d);
                foreach (KeyValuePair<LightDevice, int> slot in slots)
                {
                    LightZone zone = slot.Key.Zones[slot.Value];
                    Rgb[] dst = frames[slot.Key][slot.Value];
                    int n = Math.Max(1, zone.LedCount);
                    if (zone.LedCount <= 1)
                    {
                        // single-LED zones take the average of their slice
                        if (dst.Length > 0) dst[0] = strip[Math.Min(strip.Length - 1, pos)];
                    }
                    else Array.Copy(strip, pos, dst, 0, Math.Min(dst.Length, strip.Length - pos));
                    pos += n;
                }
                foreach (KeyValuePair<LightDevice, Rgb[][]> kv in frames) Send(kv.Key, kv.Value, ms);
            }
            else
            {
                foreach (LightDevice d in devices)
                {
                    Rgb[][] fr = BlankFrame(d);
                    for (int z = 0; z < d.Zones.Count; z++)
                    {
                        string key = d.ZoneKey(z);
                        ZoneAssignment za = s.FindZone(key);
                        if (za != null && !za.Enabled) continue;
                        EffectSettings e = EffectFor(s, key);
                        Render(e, f, State(key + "|" + e.EffectId, fr[z].Length), fr[z], _masterScale);
                    }
                    Send(d, fr, ms);
                }
            }
        }

        private static Rgb[][] BlankFrame(LightDevice d)
        {
            var fr = new Rgb[d.Zones.Count][];
            for (int z = 0; z < d.Zones.Count; z++) fr[z] = new Rgb[Math.Max(0, d.Zones[z].LedCount)];
            return fr;
        }

        private static EffectSettings EffectFor(LightingSettings s, string zoneKey)
        {
            ZoneAssignment za = s.FindZone(zoneKey);
            return za == null || za.UseGlobal ? s.Global : za.Effect;
        }

        private void Send(LightDevice d, Rgb[][] fr, long ms)
        {
            lock (_gate)
                for (int z = 0; z < fr.Length; z++) _latest[d.ZoneKey(z)] = fr[z];
            long lastMs;
            if (_lastPush.TryGetValue(d, out lastMs) && ms - lastMs < 1000 / Math.Max(1, d.MaxFps)) return;
            _lastPush[d] = ms;
            try { d.Push(fr); }
            catch (Exception ex)
            {
                d.Connected = false;
                Log.Write("Lighting push to " + d.Name + " failed: " + ex.Message);
            }
        }

        private EffectState State(string key, int n)
        {
            EffectState st;
            if (!_states.TryGetValue(key, out st))
            {
                st = new EffectState(key.GetHashCode());
                _states[key] = st;
            }
            return st;
        }

        /// <summary>Render one effect into leds, including reactive modifier and brightness.</summary>
        public static void Render(EffectSettings e, EffectFrame f, EffectState st, Rgb[] leds, float master)
        {
            EffectInfo info = Effects.Get(e.EffectId);
            float react = ReactValue(e, f);

            // phase: speed setting, sped up or slowed by the reactive modifier or a driving input
            double speed = 0.08 * Math.Pow(25, e.Speed / 100.0);
            if (info.DrivenBy == ReactSource.FanSpeed) speed = Math.Max(0.02, f.FanRpm / 900.0) * (0.3 + 1.4 * e.Speed / 100.0) + 0.02;
            if (e.React != ReactSource.None && e.ReactMode == ReactMode.Speed) speed *= 1.0 + 3.0 * react * e.ReactStrength / 100.0;
            st.Phase += f.Dt * speed;

            info.Render(e, f, st, leds);

            if (e.React != ReactSource.None && react > 0f)
            {
                float k = react * e.ReactStrength / 100f;
                switch (e.ReactMode)
                {
                    case ReactMode.Tint:
                        Rgb tint = Rgb.Parse(e.ReactColor, new Rgb(255, 42, 42));
                        for (int i = 0; i < leds.Length; i++) leds[i] = Rgb.Lerp(leds[i], tint, k);
                        break;
                    case ReactMode.HueShift:
                        for (int i = 0; i < leds.Length; i++)
                        {
                            float h, s, v; leds[i].ToHsv(out h, out s, out v);
                            leds[i] = Rgb.FromHsv(h - 180f * k, s, v);
                        }
                        break;
                }
            }
            float bright = e.Brightness / 100f * master;
            if (e.React != ReactSource.None && e.ReactMode == ReactMode.Brightness)
                bright *= (1f - e.ReactStrength / 100f) + e.ReactStrength / 100f * react;
            if (bright < 0.999f) for (int i = 0; i < leds.Length; i++) leds[i] = leds[i].Scale(bright);
        }

        public static float ReactValue(EffectSettings e, EffectFrame f)
        {
            float v;
            switch (e.React)
            {
                case ReactSource.HottestTemp: v = f.HottestTemp; break;
                case ReactSource.CpuTemp: v = f.CpuTemp; break;
                case ReactSource.GpuTemp: v = f.GpuTemp; break;
                case ReactSource.CpuLoad: v = f.CpuLoad; break;
                case ReactSource.GpuLoad: v = f.GpuLoad; break;
                case ReactSource.FanSpeed: v = f.FanDuty; break;
                case ReactSource.AudioLevel: v = f.AudioLevel * 100f; break;
                case ReactSource.AudioBass: v = f.AudioBass * 100f; break;
                default: return 0f;
            }
            return Effects.Norm(v, e.ReactFrom, e.ReactTo);
        }

        private EffectFrame BuildFrame(SystemSnapshot s, double now, float dt)
        {
            var f = new EffectFrame { Time = now, Dt = dt };
            if (s != null)
            {
                if (s.Cpu != null) { f.CpuTemp = s.Cpu.Temp ?? 0f; f.CpuLoad = s.Cpu.Load ?? 0f; }
                if (s.Gpu != null) { f.GpuTemp = s.Gpu.Temp ?? 0f; f.GpuLoad = s.Gpu.Load ?? 0f; }
                f.HottestTemp = Math.Max(f.CpuTemp, f.GpuTemp);
                var rpms = s.Fans.Where(x => x.Rpm.HasValue && x.Rpm.Value > 0).Select(x => x.Rpm.Value).ToList();
                f.FanRpm = rpms.Count > 0 ? rpms.Average() : 0f;
                f.FanDuty = s.AverageCommandedDuty ?? 0f;
            }
            _audio.Fill(f);
            f.ScreenEdge = _screen.Edge();
            return f;
        }

        /// <summary>Master brightness after night schedule, lock / idle and fan-preset link.</summary>
        private float ComputeMasterScale(LightingSettings s, int fanPref)
        {
            if (!s.Enabled) return 0f;
            if (s.OffWhenLocked && _locked) return 0f;
            if (s.IdleOffMinutes > 0 && IdleSeconds() > s.IdleOffMinutes * 60) return 0f;
            float k = s.Brightness / 100f;
            if (s.NightEnabled && InNight(s)) k *= s.NightBrightness / 100f;
            if (s.FollowFanPreset) k *= 0.35f + 0.65f * fanPref / 100f;
            return k;
        }

        private static bool InNight(LightingSettings s)
        {
            int m = DateTime.Now.Hour * 60 + DateTime.Now.Minute;
            return s.NightStartMinutes <= s.NightEndMinutes
                ? m >= s.NightStartMinutes && m < s.NightEndMinutes
                : m >= s.NightStartMinutes || m < s.NightEndMinutes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        private static double IdleSeconds()
        {
            var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
            if (!GetLastInputInfo(ref info)) return 0;
            return unchecked((uint)Environment.TickCount - info.dwTime) / 1000.0;
        }

        private static LightingSettings Clone(LightingSettings s)
        {
            var x = new System.Xml.Serialization.XmlSerializer(typeof(LightingSettings));
            using (var ms = new System.IO.MemoryStream())
            {
                x.Serialize(ms, s);
                ms.Position = 0;
                return (LightingSettings)x.Deserialize(ms);
            }
        }

        private void Shutdown()
        {
            _audio.Stop();
            _screen.Stop();
            List<ILightBackend> backends;
            lock (_gate) backends = _backends.ToList();
            foreach (ILightBackend b in backends)
            {
                try { b.Dispose(); } catch (Exception ex) { Log.Write(b.Name + " shutdown failed: " + ex.Message); }
            }
        }

        /// <summary>Stops the thread; backends restore the devices' own lighting.</summary>
        public void Dispose()
        {
            _stop = true;
            if (_thread != null && !_thread.Join(3000)) Log.Write("Lighting thread did not stop in time");
        }
    }
}
