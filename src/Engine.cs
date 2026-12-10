using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace FanPilot
{
    public sealed class FanStatus
    {
        public string Id;
        public string Name;          // display name (custom or sensor name)
        public string SensorName;
        public string HardwareName;
        public bool Controllable;
        public float? Rpm;
        public float? Duty;          // reported by the hardware
        public float? Commanded;     // what FanPilot asked for
        public FanRole ConfiguredRole;
        public FanRole EffectiveRole;
        public string SourceLabel;   // what it follows right now, e.g. "GPU 2", "hottest CPU"
        public string OwnerDeviceId; // GPU fans: the card they belong to
        public FanConfig Config;     // copy, for display
    }

    public sealed class SystemSnapshot
    {
        public DateTime Time;
        public List<DeviceReading> Cpus = new List<DeviceReading>();  // every CPU package
        public List<DeviceReading> Gpus = new List<DeviceReading>();  // every GPU (discrete first, then integrated)
        public DeviceReading Cpu;    // hottest CPU (summary for tray / chart)
        public DeviceReading Gpu;    // hottest discrete GPU, else the first GPU
        public List<FanStatus> Fans = new List<FanStatus>();
        public OperatingMode Mode;
        public int Preference;
        public bool CpuThrottling;
        public bool GpuThrottling;
        public bool Emergency;
        public bool HardwareReady;
        public string Calibration;   // null when not calibrating
        public string Error;
        public float? AverageCommandedDuty;
        public bool AiActive;
        public bool DriverActive;    // PawnIO in use: CPU sensors + motherboard fan headers available
    }

    public sealed class CalibrationResult
    {
        public string FanId;
        public float MinDuty;
        public float SaturationDuty;
        public float MaxRpm;
        public bool Unresponsive;
    }

    /// <summary>
    /// Owns the hardware on a dedicated background thread: reads sensors, runs the optimizer
    /// and writes fan duties. On stop, sleep, crash or error every fan is handed back to BIOS control.
    /// </summary>
    public sealed class Engine : IDisposable
    {
        public event Action<SystemSnapshot> SnapshotReady;
        public event Action<List<CalibrationResult>, string> CalibrationFinished;
        public event Action<string, string> Notify;

        private readonly object _settingsLock = new object();
        private AppSettings _settings;
        private Thread _thread;
        private volatile bool _stop;
        private volatile bool _paused;
        private volatile bool _reinitRequested;
        private volatile bool _calibrationRequested;
        private volatile bool _calibrationCancel;
        private readonly ManualResetEventSlim _wake = new ManualResetEventSlim(false);

        private HardwareMonitor _hw;
        private readonly Dictionary<string, FanControllerState> _states = new Dictionary<string, FanControllerState>();
        private readonly Dictionary<string, ThrottleDetector> _throttle = new Dictionary<string, ThrottleDetector>();
        private DateTime _lastThrottleNotice = DateTime.MinValue;
        private string _calibrationText;
        private string _lastError;
        private readonly Ai.ThermalLearner _learner;
        private readonly Dictionary<string, float> _deviceDuty = new Dictionary<string, float>(); // avg fan speed per heat source, last tick
        private DateTime _nextModelSave = DateTime.UtcNow.AddMinutes(5);

        public Engine(AppSettings settings, Ai.ThermalLearner learner)
        {
            _settings = settings.Clone();
            _learner = learner;
        }

        public void Start()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "FanPilot engine", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        /// <summary>Stops the loop and restores BIOS/driver fan control. Blocks up to a few seconds.</summary>
        public void Stop()
        {
            _stop = true;
            _calibrationCancel = true;
            _wake.Set();
            if (_thread != null && !_thread.Join(5000))
                Log.Write("Engine thread did not stop in time");
        }

        public void Dispose() { Stop(); }

        public void UpdateSettings(AppSettings s)
        {
            bool reopen;
            lock (_settingsLock)
            {
                reopen = _settings != null && _settings.UsePawnIo != s.UsePawnIo;
                _settings = s.Clone();
            }
            if (reopen) _reinitRequested = true;
            _wake.Set();
        }

        private AppSettings CurrentSettings()
        {
            lock (_settingsLock) return _settings;
        }

        public void Pause() { _paused = true; _calibrationCancel = true; _wake.Set(); }
        public void Resume() { _paused = false; _reinitRequested = true; _wake.Set(); }
        public void RequestReinit() { _reinitRequested = true; _wake.Set(); }
        public void StartCalibration() { _calibrationCancel = false; _calibrationRequested = true; _wake.Set(); }
        public void CancelCalibration() { _calibrationCancel = true; _wake.Set(); }
        public bool IsCalibrating { get { return _calibrationText != null; } }

        // ======================================================================

        private void Run()
        {
            var sw = Stopwatch.StartNew();
            double last = sw.Elapsed.TotalSeconds;
            bool released = true;

            while (!_stop)
            {
                try
                {
                    if (_hw == null || _reinitRequested)
                    {
                        _reinitRequested = false;
                        OpenHardware();
                    }

                    if (_paused)
                    {
                        if (!released) { ReleaseAll(); released = true; }
                        Wait(1000);
                        last = sw.Elapsed.TotalSeconds;
                        continue;
                    }

                    if (_calibrationRequested)
                    {
                        _calibrationRequested = false;
                        RunCalibration();
                        last = sw.Elapsed.TotalSeconds;
                        continue;
                    }

                    double now = sw.Elapsed.TotalSeconds;
                    float dt = (float)Math.Max(0.1, Math.Min(5.0, now - last));
                    last = now;

                    released = Tick(dt);
                    _lastError = null;
                }
                catch (Exception ex)
                {
                    _lastError = ex.Message;
                    Log.Write("Engine error: " + ex);
                    ReleaseAll();
                    released = true;
                    _reinitRequested = true;
                    Wait(3000);
                }

                Wait(CurrentSettings().UpdateIntervalMs);
            }

            ReleaseAll();
            if (_hw != null) _hw.Close();
            _hw = null;
            if (_learner != null) _learner.Save();
            Log.Write("Engine stopped, fans returned to default control");
        }

        private void Wait(int ms)
        {
            _wake.Wait(ms);
            _wake.Reset();
        }

        private void OpenHardware()
        {
            if (_hw != null)
            {
                ReleaseAll();
                _hw.Close();
            }
            _states.Clear();
            _hw = new HardwareMonitor();
            _hw.Open(CurrentSettings().UsePawnIo);
            if (_hw.Channels.Count == 0)
            {
                RaiseNotify(L.T("No controllable fans"),
                    _hw.DriverActive
                        ? L.T("No fan headers could be controlled. Check the log in %AppData%\\FanPilot.")
                        : L.T("Motherboard fan headers need the PawnIO driver (pawnio.eu), which isn't installed or is turned off in Settings. GPU fans and USB fan hubs can still be controlled, and lighting works as usual."));
            }
        }

        /// <summary>Reads every CPU and GPU and marks the ones that look thermally throttled.</summary>
        private void ReadDevices(AppSettings s, out List<DeviceReading> cpus, out List<DeviceReading> gpus)
        {
            cpus = _hw.ReadCpus();
            gpus = _hw.ReadGpus();
            var seen = new HashSet<string>();
            foreach (DeviceReading r in cpus.Concat(gpus))
            {
                seen.Add(r.Id);
                ThrottleDetector det;
                if (!_throttle.TryGetValue(r.Id, out det)) { det = new ThrottleDetector(); _throttle[r.Id] = det; }
                r.Throttling = !r.IsIntegrated && det.Update(r, Critical(r, s));
            }
            foreach (string gone in _throttle.Keys.Where(k => !seen.Contains(k)).ToList()) _throttle.Remove(gone);
        }

        private static float Critical(DeviceReading r, AppSettings s)
        {
            return r.Kind == DeviceKind.Cpu ? s.CpuCriticalTemp : s.GpuCriticalTemp;
        }

        /// <summary>Temperature the optimizer works with for one device.</summary>
        private static SourceInput InputFor(DeviceReading r)
        {
            float? t = r.Temp;
            // GPU hot spot normally runs 10-20 °C above the core; count it once it gets far ahead.
            if (r.Kind == DeviceKind.Gpu && r.HotSpot.HasValue) t = MaxN(t, r.HotSpot.Value - 15f);
            return new SourceInput { Temp = t, Load = r.Load, Throttling = r.Throttling };
        }

        /// <summary>
        /// The heat sources a fan follows:
        ///  • a GPU's own fans follow that GPU (multi-GPU: each card's fans react to their own card);
        ///  • CPU fans follow every CPU package (dual-socket: whichever needs more airflow), or one chosen CPU;
        ///  • "Follow GPU" fans follow every discrete GPU, or one chosen GPU;
        ///  • case fans follow every CPU and discrete GPU.
        /// Integrated GPUs share the CPU's cooler, so the CPU temperature already covers them.
        /// </summary>
        /// <summary>FanConfig.SourceId value meaning "hottest of all" (a GPU's own fans otherwise follow their card).</summary>
        public const string AllDevices = "*";

        public static List<DeviceReading> SourcesFor(FanChannel ch, FanConfig cfg, FanRole role,
                                                     List<DeviceReading> cpus, List<DeviceReading> gpus, out string label)
        {
            List<DeviceReading> heatGpus = gpus.Where(g => !g.IsIntegrated && g.Temp.HasValue).ToList();
            List<DeviceReading> heatCpus = cpus.Where(c => c.Temp.HasValue).ToList();
            DeviceReading chosen = string.IsNullOrEmpty(cfg.SourceId) ? null
                : cpus.Concat(gpus).FirstOrDefault(d => d.Id == cfg.SourceId && d.Temp.HasValue);

            var list = new List<DeviceReading>();
            label = null;
            switch (role)
            {
                case FanRole.Cpu:
                    if (chosen != null && chosen.Kind == DeviceKind.Cpu) { list.Add(chosen); label = chosen.Label; }
                    else { list.AddRange(heatCpus); label = heatCpus.Count > 1 ? L.N("hottest CPU") : "CPU"; }
                    if (list.Count == 0) { list.AddRange(heatGpus); label = "GPU (no CPU sensor)"; }
                    break;

                case FanRole.Gpu:
                    DeviceReading owner = ch.OwnerDeviceId == null ? null : heatGpus.FirstOrDefault(g => g.Id == ch.OwnerDeviceId);
                    if (chosen != null && chosen.Kind == DeviceKind.Gpu) { list.Add(chosen); label = chosen.Label; }
                    else if (owner != null && cfg.SourceId != AllDevices) { list.Add(owner); label = owner.Label; }
                    else { list.AddRange(heatGpus); label = heatGpus.Count > 1 ? L.N("hottest GPU") : "GPU"; }
                    if (list.Count == 0) { list.AddRange(heatCpus); label = "CPU (no GPU sensor)"; }
                    break;

                case FanRole.Curve:
                    if (chosen != null) { list.Add(chosen); label = chosen.Label; break; }
                    list.AddRange(heatCpus);
                    list.AddRange(heatGpus);
                    label = list.Count > 1 ? "hottest of " + string.Join(", ", list.Select(d => d.Label).ToArray()) : (list.Count == 1 ? list[0].Label : null);
                    break;

                default: // System / case fan
                    list.AddRange(heatCpus);
                    list.AddRange(heatGpus);
                    label = list.Count > 1 ? "hottest of " + string.Join(", ", list.Select(d => d.Label).ToArray()) : (list.Count == 1 ? list[0].Label : null);
                    break;
            }
            return list;
        }

        /// <returns>true when fans are under BIOS control after this tick.</returns>
        private bool Tick(float dt)
        {
            AppSettings s = CurrentSettings();
            _hw.Update();

            List<DeviceReading> cpus, gpus;
            ReadDevices(s, out cpus, out gpus);
            List<DeviceReading> throttled = cpus.Concat(gpus).Where(d => d.Throttling).ToList();

            if (throttled.Count > 0 && s.NotifyOnThrottle && s.Mode == OperatingMode.Automatic
                && (DateTime.Now - _lastThrottleNotice).TotalMinutes > 15)
            {
                _lastThrottleNotice = DateTime.Now;
                RaiseNotify(L.T("Possible thermal throttling"),
                    L.F("{0}: clocks are dropping at high temperature. Fans boosted.", string.Join(", ", throttled.Select(d => d.Label).ToArray())));
            }

            ProfileParams cpuP = ProfileParams.For(s.Preference, false, s.CpuCriticalTemp);
            ProfileParams gpuP = ProfileParams.For(s.Preference, true, s.GpuCriticalTemp);

            bool noSensors = !cpus.Any(c => c.Temp.HasValue) && !gpus.Any(g => !g.IsIntegrated && g.Temp.HasValue);
            bool overheating = cpus.Concat(gpus).Any(d => !d.IsIntegrated && Over(InputFor(d).Temp, Critical(d, s)));
            bool anyEmergency = false;
            bool allReleased = true;
            var commanded = new List<float>();
            var dutyThisTick = new Dictionary<string, List<float>>();
            if (_learner != null)
            {
                foreach (DeviceReading d in cpus.Concat(gpus))
                {
                    if (d.IsIntegrated || d.TempApproximate) continue;
                    float duty;
                    SourceInput inp = InputFor(d);
                    if (inp.Temp.HasValue && d.Load.HasValue && _deviceDuty.TryGetValue(d.Id, out duty))
                        _learner.Observe(d.Id, d.Label, inp.Temp.Value, d.Load.Value, duty, dt);
                }
                if (DateTime.UtcNow >= _nextModelSave) { _nextModelSave = DateTime.UtcNow.AddMinutes(5); _learner.Save(); }
            }
            bool useAi = _learner != null && s.AiThermal && s.Mode == OperatingMode.Automatic;
            var snap = new SystemSnapshot
            {
                Time = DateTime.Now,
                Cpus = cpus,
                Gpus = gpus,
                Cpu = HardwareMonitor.Hottest(cpus) ?? cpus.FirstOrDefault(),
                Gpu = HardwareMonitor.Hottest(gpus.Where(g => !g.IsIntegrated)) ?? gpus.FirstOrDefault(),
                Mode = s.Mode,
                Preference = s.Preference,
                CpuThrottling = cpus.Any(c => c.Throttling),
                GpuThrottling = gpus.Any(g => g.Throttling),
                HardwareReady = true,
                Error = _lastError
            };

            foreach (FanChannel ch in _hw.Channels)
            {
                FanConfig cfg = s.FindFan(ch.Id) ?? new FanConfig { Id = ch.Id };
                FanRole role = ResolveRole(ch, cfg);
                FanControllerState st;
                if (!_states.TryGetValue(ch.Id, out st)) { st = new FanControllerState(); _states[ch.Id] = st; }

                string sourceLabel;
                List<DeviceReading> sources = SourcesFor(ch, cfg, role, cpus, gpus, out sourceLabel);

                float? target = null; // null = hand back to BIOS
                bool aiDriven = false; // driven by the automatic optimizer, so the thermal model's advice reaches it
                if (s.Mode == OperatingMode.BiosDefault || role == FanRole.Bios || cfg.Unresponsive && role != FanRole.Fixed)
                {
                    target = null;
                }
                else if (s.Mode == OperatingMode.FullSpeed)
                {
                    target = 100f;
                }
                else if (noSensors)
                {
                    target = null; // no temperatures at all: safest is BIOS control
                }
                else if (role == FanRole.Fixed)
                {
                    target = cfg.FixedPercent;
                    // even a fixed fan helps when anything overheats
                    if (overheating) target = 100f;
                }
                else if (role == FanRole.Curve)
                {
                    // user-drawn curve on the hottest followed source; smoothed by the same ramp limits
                    float? desired = null;
                    bool emergency = false;
                    foreach (DeviceReading d in sources)
                    {
                        float? t = InputFor(d).Temp;
                        if (!t.HasValue) continue;
                        float duty = (cfg.Curve != null ? cfg : new FanConfig { Curve = FanConfig.DefaultCurve() }).CurveDuty(t.Value);
                        if (t.Value >= Critical(d, s)) { duty = 100f; emergency = true; }
                        if (!desired.HasValue || duty > desired.Value) desired = duty;
                    }
                    if (desired.HasValue)
                    {
                        target = st.Step(desired.Value, cpuP, dt, emergency, ch.LooksLikePump ? 50f : 0f, 100f, ch.HwMin, ch.HwMax);
                        anyEmergency |= emergency;
                    }
                }
                else
                {
                    aiDriven = true;
                    bool emergency = false;
                    float? desired = null;
                    ProfileParams rampP = role == FanRole.Gpu ? gpuP : cpuP;
                    foreach (DeviceReading d in sources)
                    {
                        ProfileParams p = d.Kind == DeviceKind.Cpu ? cpuP : gpuP;
                        bool e;
                        SourceInput inp = InputFor(d);
                        float? ai = null;
                        if (useAi && d.Load.HasValue && !d.TempApproximate)
                        {
                            ai = _learner.Recommend(d.Id, d.Load.Value, p.TargetTemp);
                            if (!ai.HasValue && inp.Temp.HasValue)
                            {
                                // calibration: occasionally try a different speed to learn what the fans do
                                float off = _learner.ExplorationOffset(d.Id, d.Load.Value, inp.Temp.Value, Critical(d, s));
                                if (off != 0f && st.Output.HasValue) ai = Math.Max(0f, Math.Min(100f, st.Output.Value + off));
                            }
                        }
                        float? duty = st.Source(d.Id).Compute(inp, p, dt, out e, ai);
                        emergency |= e;
                        if (duty.HasValue && (!desired.HasValue || duty.Value > desired.Value))
                        {
                            desired = duty;
                            rampP = p; // ramp at the pace of the device that needs the most airflow
                        }
                    }
                    st.Retain(sources.Select(d => d.Id).ToList());

                    if (desired.HasValue)
                    {
                        float minDuty = EffectiveMinDuty(ch, cfg, rampP);
                        target = st.Step(desired.Value, rampP, dt, emergency, minDuty,
                                         cfg.Calibrated ? cfg.SaturationDuty : 100f, ch.HwMin, ch.HwMax);
                        anyEmergency |= emergency;
                    }
                }

                if (target.HasValue)
                {
                    Apply(ch, target.Value);
                    commanded.Add(target.Value);
                    allReleased = false;
                }
                // what each heat source's fans are doing, for the thermal model: only the fans FanPilot drives itself in
                // automatic mode, the ones its advice and calibration can change. BIOS-controlled, fixed and curve fans
                // (in 1.3.0–1.4.0 counted too) only blurred it: a calibration step on one fan barely moved the average, so
                // the model never saw a second fan speed and stopped learning.
                if (target.HasValue && aiDriven)
                    foreach (DeviceReading d in sources)
                    {
                        List<float> l;
                        if (!dutyThisTick.TryGetValue(d.Id, out l)) dutyThisTick[d.Id] = l = new List<float>();
                        l.Add(target.Value);
                    }
                // no target: hand the fan back to the BIOS (1.3.0–1.4.0 skipped this when the fan's duty could be read,
                // so a fan switched to BIOS control could stay at its last speed)
                if (!target.HasValue)
                {
                    Release(ch);
                    st.Reset();
                }

                // identical cards have identical names: say which GPU a fan belongs to
                DeviceReading ownerGpu = ch.OwnerDeviceId == null || gpus.Count(g => !g.IsIntegrated) < 2 ? null
                                       : gpus.FirstOrDefault(g => g.Id == ch.OwnerDeviceId);
                snap.Fans.Add(new FanStatus
                {
                    Id = ch.Id,
                    Name = string.IsNullOrEmpty(cfg.CustomName) ? ch.SensorName : cfg.CustomName,
                    SensorName = ch.SensorName,
                    HardwareName = ownerGpu != null ? ownerGpu.Label + " · " + ch.HardwareName : ch.HardwareName,
                    Controllable = true,
                    Rpm = ch.Rpm,
                    Duty = ch.Duty,
                    Commanded = target,
                    ConfiguredRole = cfg.Role,
                    EffectiveRole = role,
                    SourceLabel = role == FanRole.Fixed || role == FanRole.Bios ? null : sourceLabel,
                    OwnerDeviceId = ch.OwnerDeviceId,
                    Config = cfg
                });
            }

            foreach (MonitoredFan f in _hw.ReadOnlyFans)
            {
                snap.Fans.Add(new FanStatus
                {
                    Id = f.Id,
                    Name = f.Name,
                    SensorName = f.Name,
                    HardwareName = f.HardwareName,
                    Controllable = false,
                    Rpm = f.RpmSensor.Value
                });
            }

            snap.Emergency = anyEmergency;
            _deviceDuty.Clear();
            foreach (KeyValuePair<string, List<float>> kv in dutyThisTick) _deviceDuty[kv.Key] = kv.Value.Average();
            snap.AiActive = useAi;
            snap.DriverActive = _hw != null && _hw.DriverActive;
            if (commanded.Count > 0) snap.AverageCommandedDuty = commanded.Average();
            Publish(snap);
            return allReleased;
        }

        private static bool Over(float? t, float limit) { return t.HasValue && t.Value >= limit; }

        public static FanRole ResolveRole(FanChannel ch, FanConfig cfg)
        {
            if (cfg.Role != FanRole.Auto) return cfg.Role;
            if (ch.Kind == FanSourceKind.Gpu) return FanRole.Gpu;
            string n = (ch.SensorName ?? "").ToLowerInvariant();
            if (n.Contains("cpu") || n.Contains("pump") || n.Contains("aio")) return FanRole.Cpu;
            return FanRole.System;
        }

        private static float EffectiveMinDuty(FanChannel ch, FanConfig cfg, ProfileParams p)
        {
            float learned = cfg.Calibrated && cfg.MinDuty >= 0 ? cfg.MinDuty : -1f;
            float floor = p.FloorDuty;
            if (ch.LooksLikePump) floor = Math.Max(floor, 50f);      // pumps must keep circulating
            if (learned >= 0)
                return Math.Max(learned, Math.Min(floor, learned + 15f)); // calibrated: allow going down to what the fan really needs
            return floor;
        }

        private void Apply(FanChannel ch, float duty)
        {
            duty = (float)Math.Round(duty, 1);
            bool changed = !ch.LastApplied.HasValue || Math.Abs(ch.LastApplied.Value - duty) >= 0.5f;
            // Re-assert periodically: some boards/drivers silently reclaim control.
            bool stale = (DateTime.UtcNow - ch.LastAppliedAt).TotalSeconds > 20;
            if (!changed && !stale && !ch.ReleasedToDefault) return;
            try
            {
                ch.Control.SetSoftware(duty);
                ch.LastApplied = duty;
                ch.LastAppliedAt = DateTime.UtcNow;
                ch.ReleasedToDefault = false;
            }
            catch (Exception ex)
            {
                Log.Write("SetSoftware failed on " + ch.SensorName + ": " + ex.Message);
            }
        }

        private static void Release(FanChannel ch)
        {
            if (ch.ReleasedToDefault) return;
            try { ch.Control.SetDefault(); }
            catch (Exception ex) { Log.Write("SetDefault failed on " + ch.SensorName + ": " + ex.Message); }
            ch.ReleasedToDefault = true;
            ch.LastApplied = null;
        }

        private void ReleaseAll()
        {
            if (_hw == null) return;
            foreach (FanChannel ch in _hw.Channels)
            {
                ch.ReleasedToDefault = false; // force the call
                Release(ch);
            }
        }

        private void Publish(SystemSnapshot snap)
        {
            snap.Calibration = _calibrationText;
            Action<SystemSnapshot> h = SnapshotReady;
            if (h != null)
            {
                try { h(snap); } catch (Exception ex) { Log.Write("Snapshot handler failed: " + ex.Message); }
            }
        }

        private void RaiseNotify(string title, string text)
        {
            Log.Write(title + ": " + text);
            Action<string, string> h = Notify;
            if (h != null) h(title, text);
        }

        private static float? MaxN(float? a, float? b)
        {
            if (!a.HasValue) return b;
            if (!b.HasValue) return a;
            return Math.Max(a.Value, b.Value);
        }

        // ======================================================================
        //  Calibration: measure each fan's RPM response to find
        //   - the lowest duty where it reliably spins (and restarts from standstill)
        //   - the duty above which extra speed is negligible (pure noise)
        // ======================================================================

        private void RunCalibration()
        {
            AppSettings s = CurrentSettings();
            List<FanChannel> fans = _hw.Channels
                .Where(c => c.RpmSensor != null && !c.LooksLikePump)
                .Where(c => { FanConfig f = s.FindFan(c.Id); return f == null || (f.Role != FanRole.Bios); })
                .ToList();

            if (fans.Count == 0)
            {
                Finish(new List<CalibrationResult>(), L.T("No fans with RPM sensors to calibrate."));
                return;
            }

            Log.Write("Calibration started for " + fans.Count + " fan(s)");
            var table = new Dictionary<FanChannel, SortedDictionary<int, float>>();
            foreach (FanChannel f in fans) table[f] = new SortedDictionary<int, float>();
            string abortReason = null;

            try
            {
                int[] down = { 100, 85, 70, 60, 50, 42, 35, 30, 25, 20, 15, 10, 5, 0 };
                int stepNo = 0;
                foreach (int d in down)
                {
                    stepNo++;
                    _calibrationText = L.F("Measuring fan response… step {0}/{1} ({2}%)", stepNo, down.Length, d);
                    foreach (FanChannel f in fans)
                        SetForCalibration(f, d == 0 && IsCpuFan(f, s) ? 10 : d);
                    abortReason = Hold(d == 100 ? 6000 : 3500, s);
                    if (abortReason != null) break;
                    foreach (FanChannel f in fans)
                        table[f][IsCpuFan(f, s) && d == 0 ? 10 : d] = f.Rpm ?? 0f;
                }

                // Restart test: from standstill, find the duty where each stopped fan starts again.
                var startDuty = new Dictionary<FanChannel, int>();
                if (abortReason == null)
                {
                    List<FanChannel> stopped = fans.Where(f => (f.Rpm ?? 0f) < 100f).ToList();
                    int[] up = { 10, 15, 20, 25, 30, 35, 40, 50, 60 };
                    foreach (int d in up)
                    {
                        if (stopped.Count == 0) break;
                        _calibrationText = L.F("Testing fan start-up at {0}%…", d);
                        foreach (FanChannel f in stopped) SetForCalibration(f, d);
                        abortReason = Hold(4000, s);
                        if (abortReason != null) break;
                        foreach (FanChannel f in stopped.ToList())
                        {
                            if ((f.Rpm ?? 0f) >= 100f)
                            {
                                startDuty[f] = d;
                                stopped.Remove(f);
                                SetForCalibration(f, 100); // park at full speed until the others are done
                            }
                        }
                    }
                    foreach (FanChannel f in stopped) startDuty[f] = 60;
                }

                if (abortReason != null)
                {
                    Finish(new List<CalibrationResult>(), L.F("Calibration stopped: {0}", abortReason));
                    return;
                }

                var results = new List<CalibrationResult>();
                foreach (FanChannel f in fans)
                {
                    SortedDictionary<int, float> t = table[f];
                    float maxRpm = t.Count > 0 ? t.Values.Max() : 0f;
                    var r = new CalibrationResult { FanId = f.Id, MaxRpm = maxRpm };
                    if (maxRpm < 200f)
                    {
                        r.Unresponsive = true; // no tach signal or not spinning at all
                        r.MinDuty = 30; r.SaturationDuty = 100;
                        results.Add(r);
                        continue;
                    }

                    float rpmAt35 = t.ContainsKey(35) ? t[35] : maxRpm;
                    r.Unresponsive = rpmAt35 > maxRpm * 0.93f && maxRpm > 0; // duty barely changes speed (DC/PWM mismatch?)

                    // lowest duty still spinning clearly (10% of max RPM, at least 150 RPM)
                    float spinThreshold = Math.Max(150f, maxRpm * 0.10f);
                    int lowestSpinning = 100;
                    foreach (KeyValuePair<int, float> kv in t)
                        if (kv.Value >= spinThreshold) { lowestSpinning = kv.Key; break; }

                    int start;
                    float min = lowestSpinning;
                    if (startDuty.TryGetValue(f, out start)) min = Math.Max(min, start);
                    r.MinDuty = Math.Min(60f, min + 5f); // safety margin

                    // saturation: lowest duty reaching 95% of max RPM
                    int sat = 100;
                    foreach (KeyValuePair<int, float> kv in t)
                        if (kv.Value >= maxRpm * 0.95f) { sat = kv.Key; break; }
                    r.SaturationDuty = Math.Max(sat, r.MinDuty + 10f);

                    results.Add(r);
                    Log.Write("Calibrated " + f.SensorName + ": min " + r.MinDuty + "%, saturation " + r.SaturationDuty + "%, max " + maxRpm + " rpm" + (r.Unresponsive ? " (unresponsive)" : ""));
                }

                Finish(results, null);
            }
            finally
            {
                _calibrationText = null;
                foreach (FanControllerState st in _states.Values) st.Reset();
                // the normal loop takes over from the next tick
            }
        }

        private static bool IsCpuFan(FanChannel f, AppSettings s)
        {
            FanConfig cfg = s.FindFan(f.Id) ?? new FanConfig { Id = f.Id };
            return ResolveRole(f, cfg) == FanRole.Cpu;
        }

        private void SetForCalibration(FanChannel f, int duty)
        {
            float d = Math.Max(f.HwMin, Math.Min(f.HwMax, duty));
            try
            {
                f.Control.SetSoftware(d);
                f.ReleasedToDefault = false;
                f.LastApplied = d;
                f.LastAppliedAt = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                Log.Write("Calibration SetSoftware failed: " + ex.Message);
            }
        }

        /// <summary>Waits while watching temperatures. Returns an abort reason or null.</summary>
        private string Hold(int ms, AppSettings s)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                if (_stop || _paused || _calibrationCancel) return L.T("cancelled");
                _wake.Wait(250);
                _wake.Reset();
                _hw.Update();
                List<DeviceReading> cpus, gpus;
                ReadDevices(s, out cpus, out gpus);
                foreach (DeviceReading d in cpus.Concat(gpus))
                {
                    if (d.IsIntegrated || !d.Temp.HasValue) continue;
                    if (d.Temp.Value >= Critical(d, s) - 8f)
                        return L.F("{0} got too warm ({1} °C)", d.Label, d.Temp.Value.ToString("0"));
                }

                // keep the UI alive while calibrating
                var snap = new SystemSnapshot
                {
                    Time = DateTime.Now, Cpus = cpus, Gpus = gpus,
                    Cpu = HardwareMonitor.Hottest(cpus) ?? cpus.FirstOrDefault(),
                    Gpu = HardwareMonitor.Hottest(gpus.Where(g => !g.IsIntegrated)) ?? gpus.FirstOrDefault(),
                    Mode = s.Mode, Preference = s.Preference, HardwareReady = true
                };
                foreach (FanChannel ch in _hw.Channels)
                {
                    FanConfig cfg = s.FindFan(ch.Id) ?? new FanConfig { Id = ch.Id };
                    snap.Fans.Add(new FanStatus { Id = ch.Id, Name = string.IsNullOrEmpty(cfg.CustomName) ? ch.SensorName : cfg.CustomName, SensorName = ch.SensorName, HardwareName = ch.HardwareName, Controllable = true, Rpm = ch.Rpm, Duty = ch.Duty, Commanded = ch.LastApplied, ConfiguredRole = cfg.Role, EffectiveRole = ResolveRole(ch, cfg), Config = cfg });
                }
                Publish(snap);
            }
            return null;
        }

        private void Finish(List<CalibrationResult> results, string error)
        {
            Log.Write("Calibration finished: " + (error ?? (results.Count + " fan(s)")));
            Action<List<CalibrationResult>, string> h = CalibrationFinished;
            if (h != null) h(results, error);
        }
    }

    /// <summary>
    /// Flags likely thermal throttling: high load and high temperature while the clock has fallen
    /// clearly below the peak clock seen recently under load.
    /// </summary>
    internal sealed class ThrottleDetector
    {
        private float _peak;
        private int _hits;

        public bool Update(DeviceReading r, float critical)
        {
            if (r == null || !r.Clock.HasValue || !r.Load.HasValue || !r.Temp.HasValue) { _hits = 0; return false; }
            float clock = r.Clock.Value;
            if (r.Load.Value >= 60f) _peak = Math.Max(clock, _peak * 0.9995f); // slow decay
            bool suspect = r.Load.Value >= 70f && r.Temp.Value >= critical - 6f && _peak > 0 && clock < _peak * 0.85f;
            _hits = suspect ? _hits + 1 : 0;
            return _hits >= 3;
        }
    }
}
