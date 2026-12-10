using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Serialization;

namespace FanPilot
{
    /// <summary>What the app does with the fans overall.</summary>
    public enum OperatingMode
    {
        /// <summary>Automatic optimization driven by the Silence/Performance preference.</summary>
        Automatic,
        /// <summary>Every controllable fan at 100%.</summary>
        FullSpeed,
        /// <summary>Hand all fans back to BIOS / GPU driver control.</summary>
        BiosDefault
    }

    /// <summary>Which heat source a fan follows.</summary>
    public enum FanRole
    {
        Auto,    // decided from the fan's name / hardware
        Cpu,     // follows CPU temperature (CPU cooler, AIO pump/radiator)
        Gpu,     // follows GPU temperature (graphics card fans)
        System,  // case fan: follows whichever of CPU/GPU needs more airflow
        Fixed,   // constant speed
        Bios,    // never touched by FanPilot
        Curve    // user-drawn temperature → speed curve
    }

    public class CurvePoint
    {
        public int Temp;   // °C
        public int Duty;   // %
    }

    public class FanConfig
    {
        public string Id;
        public string CustomName = "";
        public FanRole Role = FanRole.Auto;
        /// <summary>For CPU / GPU roles on multi-CPU or multi-GPU systems: follow only this device
        /// (LibreHardwareMonitor identifier, e.g. "/gpu-nvidia/1"). Empty = the fan's own GPU, or the hottest one.</summary>
        public string SourceId = "";
        public int FixedPercent = 50;

        /// <summary>Custom curve (role Curve), sorted by temperature.</summary>
        // (no initializer: XmlSerializer would append saved points to a pre-filled list)
        public List<CurvePoint> Curve;

        public static List<CurvePoint> DefaultCurve()
        {
            return new List<CurvePoint>
            {
                new CurvePoint { Temp = 30, Duty = 25 }, new CurvePoint { Temp = 50, Duty = 35 },
                new CurvePoint { Temp = 65, Duty = 55 }, new CurvePoint { Temp = 75, Duty = 75 },
                new CurvePoint { Temp = 85, Duty = 100 }
            };
        }

        public float CurveDuty(float temp)
        {
            if (Curve == null || Curve.Count == 0) return 100f;
            if (temp <= Curve[0].Temp) return Curve[0].Duty;
            for (int i = 1; i < Curve.Count; i++)
                if (temp <= Curve[i].Temp)
                {
                    CurvePoint a = Curve[i - 1], b = Curve[i];
                    return a.Duty + (b.Duty - a.Duty) * (temp - a.Temp) / Math.Max(1f, b.Temp - a.Temp);
                }
            return Curve[Curve.Count - 1].Duty;
        }

        // Learned by calibration (-1 = unknown)
        public bool Calibrated;
        public float MinDuty = -1;        // lowest duty that keeps the fan reliably spinning
        public float SaturationDuty = 100; // above this the fan barely gets faster
        public float MaxRpm;
        public bool Unresponsive;          // duty changes did not change RPM
    }

    public class AppSettings
    {
        public OperatingMode Mode = OperatingMode.Automatic;

        /// <summary>0 = maximum silence, 100 = maximum performance (coolest temperatures).</summary>
        public int Preference = 35;

        public int UpdateIntervalMs = 1000;
        public float CpuCriticalTemp = 90f;
        public float GpuCriticalTemp = 86f;
        public bool ShowTempInTray = true;
        public bool NotifyOnThrottle = true;
        public bool FirstRunDone;
        public List<FanConfig> Fans = new List<FanConfig>();

        /// <summary>Self-learning thermal model drives automatic mode (Settings › AI).</summary>
        public bool AiThermal = true;
        /// <summary>Use the PawnIO driver for CPU sensors and motherboard fan headers when the user has it installed.
        /// FanPilot never installs a driver itself.</summary>
        public bool UsePawnIo = true;
        public bool AutoCheckUpdates = true;    // look for a new GitHub release at startup and every 6 hours
        public bool AutoInstallUpdates = true;  // install it silently (otherwise: notify and wait for a click)
        /// <summary>UI language code (e.g. "de", "zh-Hans"); empty = the Windows display language (10 Dec 2026).</summary>
        public string Language = "";

        public FanPilot.Lighting.LightingSettings Lighting = new FanPilot.Lighting.LightingSettings();

        public FanConfig GetOrCreateFan(string id)
        {
            foreach (FanConfig f in Fans)
                if (f.Id == id) return f;
            var created = new FanConfig { Id = id, Curve = FanConfig.DefaultCurve() };
            Fans.Add(created);
            return created;
        }

        public FanConfig FindFan(string id)
        {
            foreach (FanConfig f in Fans)
                if (f.Id == id) return f;
            return null;
        }

        /// <summary>Name of the fan preference, translated for display.</summary>
        public static string PresetName(int preference)
        {
            if (preference <= 20) return L.T("Silent");
            if (preference >= 80) return L.T("Performance");
            if (preference >= 40 && preference <= 60) return L.T("Balanced");
            return preference < 50 ? L.T("Quiet-leaning") : L.T("Cool-leaning");
        }

        // ---------- persistence ----------

        private static readonly XmlSerializer Serializer = new XmlSerializer(typeof(AppSettings));

        public static string Folder
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FanPilot");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        private static string FilePath { get { return Path.Combine(Folder, "settings.xml"); } }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    using (FileStream fs = File.OpenRead(FilePath))
                    {
                        var s = (AppSettings)Serializer.Deserialize(fs);
                        s.Sanitize();
                        return s;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("Settings could not be read, using defaults: " + ex.Message);
            }
            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                string tmp = FilePath + ".tmp";
                using (FileStream fs = File.Create(tmp))
                    Serializer.Serialize(fs, this);
                if (File.Exists(FilePath)) File.Delete(FilePath);
                File.Move(tmp, FilePath);
            }
            catch (Exception ex)
            {
                Log.Write("Settings could not be saved: " + ex.Message);
            }
        }

        public AppSettings Clone()
        {
            using (var ms = new MemoryStream())
            {
                Serializer.Serialize(ms, this);
                ms.Position = 0;
                return (AppSettings)Serializer.Deserialize(ms);
            }
        }

        private void Sanitize()
        {
            Preference = Math.Max(0, Math.Min(100, Preference));
            UpdateIntervalMs = Math.Max(500, Math.Min(5000, UpdateIntervalMs));
            CpuCriticalTemp = Math.Max(70, Math.Min(100, CpuCriticalTemp));
            GpuCriticalTemp = Math.Max(65, Math.Min(95, GpuCriticalTemp));
            if (Fans == null) Fans = new List<FanConfig>();
            if (Language == null) Language = "";
            Fans.RemoveAll(f => f == null || string.IsNullOrEmpty(f.Id));
            foreach (FanConfig f in Fans)
            {
                f.FixedPercent = Math.Max(0, Math.Min(100, f.FixedPercent));
                if (f.SourceId == null) f.SourceId = "";
                if (f.Curve == null || f.Curve.Count < 2) f.Curve = FanConfig.DefaultCurve();
                foreach (CurvePoint pt in f.Curve)
                {
                    pt.Temp = Math.Max(0, Math.Min(110, pt.Temp));
                    pt.Duty = Math.Max(0, Math.Min(100, pt.Duty));
                }
                f.Curve.Sort((a, b) => a.Temp.CompareTo(b.Temp));
            }
            if (Lighting == null) Lighting = new FanPilot.Lighting.LightingSettings();
            Lighting.Sanitize();
        }
    }

    internal static class Log
    {
        private static readonly object Gate = new object();

        public static void Write(string message)
        {
            try
            {
                lock (Gate)
                {
                    string path = Path.Combine(AppSettings.Folder, "FanPilot.log");
                    var fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > 512 * 1024)
                    {
                        string old = path + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(path, old);
                    }
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + Environment.NewLine);
                }
            }
            catch
            {
                // logging must never take the app down
            }
        }
    }
}
