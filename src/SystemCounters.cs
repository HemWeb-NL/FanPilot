using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace FanPilot
{
    /// <summary>
    /// Driver-free CPU readings from Windows performance counters, used when LibreHardwareMonitor
    /// can't read the CPU directly (no kernel driver):
    ///  • effective CPU clock = base frequency × "% Processor Performance"
    ///  • temperature from the ACPI thermal zone(s). This is a motherboard sensor near the CPU,
    ///    not the CPU die itself, so the UI marks it as approximate.
    /// Every counter is optional; anything Windows doesn't expose simply stays null.
    /// </summary>
    internal sealed class SystemCounters : IDisposable
    {
        private PerformanceCounter _freq, _perf;

        /// <summary>One processor package (socket) as Windows reports it.</summary>
        public sealed class Package
        {
            public string Instance;                  // "0,_Total"
            public PerformanceCounter Load, Freq, Perf;
        }

        public readonly List<Package> Packages = new List<Package>();
        public string CpuName = "CPU";
        private readonly List<PerformanceCounter> _zones = new List<PerformanceCounter>();
        private readonly Queue<float> _zoneHistory = new Queue<float>();

        public SystemCounters()
        {
            try
            {
                _freq = new PerformanceCounter("Processor Information", "Processor Frequency", "_Total", true);
                _perf = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total", true);
                _perf.NextValue(); // first sample of a rate counter is always 0
            }
            catch (Exception ex)
            {
                Log.Write("CPU frequency counters unavailable: " + ex.Message);
                DisposeCounter(ref _freq);
                DisposeCounter(ref _perf);
            }

            // per-socket counters: "Processor Information" has an "N,_Total" instance per package
            try
            {
                // "N,_Total" instances are per NUMA node, which equals the socket count on normal
                // multi-socket boards; when they differ (e.g. EPYC/Threadripper NPS modes) use one system-wide package.
                var pi = new PerformanceCounterCategory("Processor Information");
                List<string> nodes = pi.GetInstanceNames().Where(i => System.Text.RegularExpressions.Regex.IsMatch(i, @"^\d+,_Total$")).OrderBy(i => i).ToList();
                int sockets = SocketCount();
                if (nodes.Count == 0 || sockets <= 1 || nodes.Count != sockets) nodes = new List<string> { "_Total" };
                foreach (string inst in nodes)
                {
                    var pk = new Package { Instance = inst };
                    try { pk.Load = new PerformanceCounter("Processor Information", "% Processor Utility", inst, true); pk.Load.NextValue(); }
                    catch { pk.Load = new PerformanceCounter("Processor Information", "% Processor Time", inst, true); pk.Load.NextValue(); }
                    try
                    {
                        pk.Freq = new PerformanceCounter("Processor Information", "Processor Frequency", inst, true);
                        pk.Perf = new PerformanceCounter("Processor Information", "% Processor Performance", inst, true);
                        pk.Perf.NextValue();
                    }
                    catch { pk.Freq = null; pk.Perf = null; }
                    Packages.Add(pk);
                }
            }
            catch (Exception ex)
            {
                Log.Write("Per-socket CPU counters unavailable: " + ex.Message);
            }
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    string n = k == null ? null : k.GetValue("ProcessorNameString") as string;
                    if (!string.IsNullOrWhiteSpace(n)) CpuName = n.Trim();
                }
            }
            catch { }

            try
            {
                var cat = new PerformanceCounterCategory("Thermal Zone Information");
                foreach (string inst in cat.GetInstanceNames())
                    _zones.Add(new PerformanceCounter("Thermal Zone Information", "Temperature", inst, true));
            }
            catch (Exception ex)
            {
                Log.Write("Thermal zone counters unavailable: " + ex.Message);
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetLogicalProcessorInformationEx(int relationship, IntPtr buffer, ref int length);

        /// <summary>Number of physical processor packages (sockets), or 1 if unknown.</summary>
        private static int SocketCount()
        {
            const int RelationProcessorPackage = 3;
            int len = 0;
            GetLogicalProcessorInformationEx(RelationProcessorPackage, IntPtr.Zero, ref len);
            if (len <= 0) return 1;
            IntPtr buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(len);
            try
            {
                if (!GetLogicalProcessorInformationEx(RelationProcessorPackage, buf, ref len)) return 1;
                int count = 0, off = 0;
                while (off + 8 <= len)
                {
                    int rel = System.Runtime.InteropServices.Marshal.ReadInt32(buf, off);
                    int size = System.Runtime.InteropServices.Marshal.ReadInt32(buf, off + 4);
                    if (size <= 0) break;
                    if (rel == RelationProcessorPackage) count++;
                    off += size;
                }
                return Math.Max(1, count);
            }
            catch { return 1; }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
        }

        public static float? Read(PerformanceCounter c)
        {
            if (c == null) return null;
            try { float v = c.NextValue(); return float.IsNaN(v) ? (float?)null : v; }
            catch { return null; }
        }

        /// <summary>Effective clock of one package in MHz (base frequency × % performance), or null.</summary>
        public static float? PackageClock(Package p)
        {
            float? f = Read(p.Freq), perf = Read(p.Perf);
            if (!f.HasValue || !perf.HasValue || f.Value <= 0 || perf.Value <= 0) return null;
            return f.Value * perf.Value / 100f;
        }

        /// <summary>Average effective clock of all cores in MHz, or null.</summary>
        public float? CpuClockMhz()
        {
            if (_freq == null || _perf == null) return null;
            try
            {
                float baseMhz = _freq.NextValue();
                float perf = _perf.NextValue();
                if (baseMhz <= 0 || perf <= 0) return null;
                return baseMhz * perf / 100f;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Hottest ACPI thermal zone in °C, or null if there is none or it looks fake
        /// (many boards report a fixed placeholder that never changes).
        /// </summary>
        public float? ThermalZoneC()
        {
            float? max = null;
            foreach (PerformanceCounter z in _zones)
            {
                try
                {
                    float c = z.NextValue() - 273.15f; // counter is in Kelvin
                    if (c > 15f && c < 110f && (!max.HasValue || c > max.Value)) max = c;
                }
                catch { }
            }
            if (!max.HasValue) return null;

            // ignore a zone that has reported exactly the same value for the last few minutes
            _zoneHistory.Enqueue(max.Value);
            while (_zoneHistory.Count > 180) _zoneHistory.Dequeue();
            if (_zoneHistory.Count >= 180)
            {
                float lo = float.MaxValue, hi = float.MinValue;
                foreach (float v in _zoneHistory) { lo = Math.Min(lo, v); hi = Math.Max(hi, v); }
                if (hi - lo < 0.01f) return null;
            }
            return max;
        }

        private static void DisposeCounter(ref PerformanceCounter c)
        {
            if (c == null) return;
            try { c.Dispose(); } catch { }
            c = null;
        }

        public void Dispose()
        {
            DisposeCounter(ref _freq);
            DisposeCounter(ref _perf);
            foreach (PerformanceCounter z in _zones) { try { z.Dispose(); } catch { } }
            foreach (Package p in Packages)
                foreach (PerformanceCounter c in new[] { p.Load, p.Freq, p.Perf }) { try { if (c != null) c.Dispose(); } catch { } }
            Packages.Clear();
            _zones.Clear();
        }
    }
}
