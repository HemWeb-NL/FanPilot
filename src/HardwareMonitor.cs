using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using LibreHardwareMonitor.Hardware;

namespace FanPilot
{
    public enum FanSourceKind { Motherboard, Gpu, Controller }

    /// <summary>A controllable fan header: duty control + (optionally) its RPM sensor.</summary>
    public sealed class FanChannel
    {
        public string Id;
        public string SensorName;
        public string HardwareName;
        public FanSourceKind Kind;
        /// <summary>For GPU fans: identifier of the GPU the fan cools (its fans follow that GPU).</summary>
        public string OwnerDeviceId;
        public ISensor ControlSensor;
        public IControl Control;
        public ISensor RpmSensor;

        public float? LastApplied;
        public DateTime LastAppliedAt;
        public bool ReleasedToDefault = true;

        public float? Rpm { get { return RpmSensor != null ? RpmSensor.Value : null; } }
        public float? Duty { get { return ControlSensor != null ? ControlSensor.Value : null; } }

        public float HwMin { get { return Safe(() => Control.MinSoftwareValue, 0f); } }
        public float HwMax { get { float v = Safe(() => Control.MaxSoftwareValue, 100f); return v <= 0f ? 100f : v; } }

        public bool LooksLikePump
        {
            get
            {
                string n = (SensorName ?? "").ToLowerInvariant();
                return n.Contains("pump") || n.Contains("aio");
            }
        }

        private static float Safe(Func<float> f, float fallback)
        {
            try { return f(); } catch { return fallback; }
        }
    }

    /// <summary>A fan we can see but not control (RPM only).</summary>
    public sealed class MonitoredFan
    {
        public string Id;
        public string Name;
        public string HardwareName;
        public ISensor RpmSensor;
    }

    public enum DeviceKind { Cpu, Gpu }

    /// <summary>One CPU package or one GPU.</summary>
    public sealed class DeviceReading
    {
        public string Id;          // LibreHardwareMonitor identifier, e.g. /gpu-nvidia/1 (stable across restarts)
        public DeviceKind Kind;
        public string Label;       // "CPU", "CPU 2", "GPU 1", "iGPU"
        public bool IsIntegrated;  // GPU sharing the CPU's cooler: shown, but not a separate heat source
        public bool Throttling;    // filled in by the engine
        public string Name;
        public float? Temp;
        public float? HotSpot;
        public float? Load;
        public float? Clock;     // MHz, average across cores for CPUs
        public float? MaxClock;  // MHz, fastest core
        public float? Power;     // W
    }

    /// <summary>
    /// Thin wrapper around LibreHardwareMonitor: opens the hardware, finds fan channels and
    /// reads the CPU/GPU values the optimizer needs. All calls must come from one thread.
    /// </summary>
    public sealed class HardwareMonitor : IDisposable
    {
        private Computer _computer;

        public List<FanChannel> Channels { get; private set; }
        public List<MonitoredFan> ReadOnlyFans { get; private set; }

        public HardwareMonitor()
        {
            Channels = new List<FanChannel>();
            ReadOnlyFans = new List<MonitoredFan>();
        }

        public void Open()
        {
            _computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsMotherboardEnabled = true,
                IsControllerEnabled = true
            };
            _computer.Open();
            Update();
            Discover();
            Log.Write("Hardware opened: " + string.Join(", ", AllHardware().Select(h => h.HardwareType + " '" + h.Name + "'").ToArray()));
            Log.Write("Controllable fans: " + Channels.Count + (Channels.Count > 0 ? " (" + string.Join(", ", Channels.Select(c => c.HardwareName + "/" + c.SensorName).ToArray()) + ")" : ""));
        }

        public void Close()
        {
            if (_computer == null) return;
            try { _computer.Close(); } catch (Exception ex) { Log.Write("Close failed: " + ex.Message); }
            _computer = null;
            Channels.Clear();
            ReadOnlyFans.Clear();
        }

        public void Dispose() { Close(); }

        public void Update()
        {
            if (_computer == null) return;
            foreach (IHardware hw in _computer.Hardware)
                UpdateRecursive(hw);
        }

        private static void UpdateRecursive(IHardware hw)
        {
            try { hw.Update(); }
            catch (Exception ex) { Log.Write("Update of " + hw.Name + " failed: " + ex.Message); }
            foreach (IHardware sub in hw.SubHardware)
                UpdateRecursive(sub);
        }

        public IEnumerable<IHardware> AllHardware()
        {
            if (_computer == null) yield break;
            var stack = new Stack<IHardware>(_computer.Hardware.Reverse());
            while (stack.Count > 0)
            {
                IHardware h = stack.Pop();
                yield return h;
                foreach (IHardware s in h.SubHardware.Reverse())
                    stack.Push(s);
            }
        }

        private void Discover()
        {
            Channels.Clear();
            ReadOnlyFans.Clear();
            var usedRpm = new HashSet<ISensor>();

            foreach (IHardware hw in AllHardware())
            {
                FanSourceKind kind;
                switch (hw.HardwareType)
                {
                    case HardwareType.GpuNvidia:
                    case HardwareType.GpuAmd:
                    case HardwareType.GpuIntel:
                        kind = FanSourceKind.Gpu; break;
                    case HardwareType.Cooler:
                    case HardwareType.EmbeddedController:
                        kind = FanSourceKind.Controller; break;
                    default:
                        kind = FanSourceKind.Motherboard; break;
                }

                List<ISensor> rpm = hw.Sensors.Where(s => s.SensorType == SensorType.Fan).OrderBy(s => s.Index).ToList();
                List<ISensor> controls = hw.Sensors.Where(s => s.SensorType == SensorType.Control && s.Control != null).OrderBy(s => s.Index).ToList();

                for (int i = 0; i < controls.Count; i++)
                {
                    ISensor c = controls[i];
                    // LHM gives a header's control and RPM sensor the same index; fall back to position.
                    ISensor match = rpm.FirstOrDefault(r => r.Index == c.Index && !usedRpm.Contains(r));
                    if (match == null && controls.Count == rpm.Count) match = rpm[i];
                    if (match != null) usedRpm.Add(match);

                    Channels.Add(new FanChannel
                    {
                        Id = c.Identifier.ToString(),
                        SensorName = match != null ? match.Name : c.Name,
                        HardwareName = hw.Name,
                        Kind = kind,
                        OwnerDeviceId = kind == FanSourceKind.Gpu ? hw.Identifier.ToString() : null,
                        ControlSensor = c,
                        Control = c.Control,
                        RpmSensor = match
                    });
                }

                foreach (ISensor r in rpm)
                {
                    if (usedRpm.Contains(r)) continue;
                    ReadOnlyFans.Add(new MonitoredFan
                    {
                        Id = r.Identifier.ToString(),
                        Name = r.Name,
                        HardwareName = hw.Name,
                        RpmSensor = r
                    });
                }
            }
        }

        // ---------------- CPU / GPU readings ----------------

        private static readonly string[] CpuTempPreference =
        {
            "Core (Tctl/Tdie)", "CPU Package", "Core (Tdie)", "Core (Tctl)", "CCDs Max (Tdie)", "Core Max", "CPU Core Max", "Package"
        };

        /// <summary>All CPU packages (one per socket), in stable identifier order.</summary>
        public List<DeviceReading> ReadCpus()
        {
            List<IHardware> cpus = AllHardware().Where(h => h.HardwareType == HardwareType.Cpu)
                                                .OrderBy(h => h.Identifier.ToString(), StringComparer.Ordinal).ToList();
            var list = new List<DeviceReading>();
            for (int i = 0; i < cpus.Count; i++)
            {
                IHardware cpu = cpus[i];
                var r = new DeviceReading
                {
                    Id = cpu.Identifier.ToString(),
                    Kind = DeviceKind.Cpu,
                    Label = cpus.Count == 1 ? "CPU" : "CPU " + (i + 1),
                    Name = cpu.Name,
                    Temp = PickTemperature(cpu, CpuTempPreference),
                    Load = Value(cpu, SensorType.Load, "CPU Total"),
                    Power = Value(cpu, SensorType.Power, "CPU Package") ?? Value(cpu, SensorType.Power, "Package")
                };
                List<float> coreClocks = cpu.Sensors
                    .Where(s => s.SensorType == SensorType.Clock && s.Value.HasValue && s.Value.Value > 1f
                                && s.Name.Contains("Core #") && !s.Name.Contains("Effective"))
                    .Select(s => s.Value.Value).ToList();
                r.Clock = Value(cpu, SensorType.Clock, "Cores (Average)");
                if (!r.Clock.HasValue && coreClocks.Count > 0) r.Clock = coreClocks.Average();
                if (coreClocks.Count > 0) r.MaxClock = coreClocks.Max();
                list.Add(r);
            }
            return list;
        }

        /// <summary>All GPUs: discrete first (stable identifier order), then integrated.</summary>
        public List<DeviceReading> ReadGpus()
        {
            var raw = new List<KeyValuePair<IHardware, bool>>();
            foreach (IHardware h in AllHardware())
            {
                if (h.HardwareType != HardwareType.GpuNvidia && h.HardwareType != HardwareType.GpuAmd && h.HardwareType != HardwareType.GpuIntel)
                    continue;
                raw.Add(new KeyValuePair<IHardware, bool>(h, IsIntegratedGpu(h)));
            }
            List<KeyValuePair<IHardware, bool>> ordered = raw
                .OrderBy(kv => kv.Value)                                  // discrete first
                .ThenBy(kv => kv.Key.Identifier.ToString(), StringComparer.Ordinal)
                .ToList();
            int discreteCount = ordered.Count(kv => !kv.Value), integratedCount = ordered.Count - discreteCount;
            int d = 0, ig = 0;

            var list = new List<DeviceReading>();
            foreach (KeyValuePair<IHardware, bool> kv in ordered)
            {
                IHardware gpu = kv.Key;
                bool integrated = kv.Value;
                string label = integrated
                    ? (integratedCount == 1 ? "iGPU" : "iGPU " + (++ig))
                    : (discreteCount == 1 ? "GPU" : "GPU " + (++d));
                var r = new DeviceReading
                {
                    Id = gpu.Identifier.ToString(),
                    Kind = DeviceKind.Gpu,
                    Label = label,
                    IsIntegrated = integrated,
                    Name = gpu.Name,
                    Temp = Value(gpu, SensorType.Temperature, "GPU Core") ?? PickTemperature(gpu, new string[0]),
                    HotSpot = Value(gpu, SensorType.Temperature, "GPU Hot Spot"),
                    Load = Value(gpu, SensorType.Load, "GPU Core") ?? Value(gpu, SensorType.Load, "D3D 3D"),
                    Clock = Value(gpu, SensorType.Clock, "GPU Core"),
                    Power = Value(gpu, SensorType.Power, "GPU Package") ?? Value(gpu, SensorType.Power, "GPU Power")
                };
                r.MaxClock = r.Clock;
                list.Add(r);
            }
            return list;
        }

        /// <summary>
        /// Integrated graphics live on the CPU die and share its cooler, so the CPU's temperature already covers them.
        /// Intel's iGPU has its own class in LibreHardwareMonitor; an AMD APU's graphics has no fan or fan control of its own.
        /// </summary>
        private static bool IsIntegratedGpu(IHardware gpu)
        {
            if (gpu.GetType().Name.IndexOf("Integrated", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (gpu.HardwareType == HardwareType.GpuAmd)
            {
                bool hasFan = gpu.Sensors.Any(s => s.SensorType == SensorType.Fan || (s.SensorType == SensorType.Control && s.Control != null));
                string n = gpu.Name ?? "";
                bool apuName = System.Text.RegularExpressions.Regex.IsMatch(n,
                    @"Radeon(\(TM\))?\s+(Graphics|Vega|\d{3}M)\b|Vega\s+\d+\s+Graphics", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                return !hasFan && apuName;
            }
            return false;
        }

        /// <summary>Hottest device of a list (null if none has a temperature).</summary>
        public static DeviceReading Hottest(IEnumerable<DeviceReading> devices)
        {
            DeviceReading best = null;
            if (devices == null) return null;
            foreach (DeviceReading r in devices)
                if (r.Temp.HasValue && (best == null || r.Temp.Value > best.Temp.Value)) best = r;
            return best;
        }

        private static float? PickTemperature(IHardware hw, string[] preference)
        {
            foreach (string name in preference)
            {
                float? v = Value(hw, SensorType.Temperature, name);
                if (v.HasValue && v.Value > 0f && v.Value < 125f) return v;
            }
            float? max = null;
            foreach (ISensor s in hw.Sensors)
                if (s.SensorType == SensorType.Temperature && s.Value.HasValue && s.Value.Value > 0f && s.Value.Value < 125f
                    && !s.Name.Contains("Distance"))
                    max = Max(max, s.Value);
            return max;
        }

        private static float? Value(IHardware hw, SensorType type, string name)
        {
            foreach (ISensor s in hw.Sensors)
                if (s.SensorType == type && s.Name == name && s.Value.HasValue && !float.IsNaN(s.Value.Value))
                    return s.Value;
            return null;
        }

        private static float? Max(float? a, float? b)
        {
            if (!a.HasValue) return b;
            if (!b.HasValue) return a;
            return Math.Max(a.Value, b.Value);
        }

        /// <summary>
        /// Recent LibreHardwareMonitor versions use the PawnIO driver for motherboard (Super I/O) access.
        /// Checked by reflection so the app builds against library versions with or without it.
        /// Returns null when the library doesn't expose the check.
        /// </summary>
        public static bool? IsPawnIoInstalled()
        {
            try
            {
                Type t = typeof(Computer).Assembly.GetType("LibreHardwareMonitor.PawnIo.PawnIo");
                if (t == null) return null;
                PropertyInfo p = t.GetProperty("IsInstalled", BindingFlags.Public | BindingFlags.Static);
                if (p == null) return null;
                return (bool)p.GetValue(null, null);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Installed PawnIO version, or null if missing/unknown.</summary>
        public static Version PawnIoVersion()
        {
            try
            {
                Type t = typeof(Computer).Assembly.GetType("LibreHardwareMonitor.PawnIo.PawnIo");
                PropertyInfo p = t == null ? null : t.GetProperty("Version", BindingFlags.Public | BindingFlags.Static);
                return p == null ? null : p.GetValue(null, null) as Version;
            }
            catch
            {
                return null;
            }
        }

        public const string PawnIoDownloadUrl = "https://pawnio.eu/";
        public const string PawnIoSetupUrl = "https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe";
    }
}
