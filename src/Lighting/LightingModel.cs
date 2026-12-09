using System;
using System.Collections.Generic;

namespace FanPilot.Lighting
{
    public enum ZoneKind { Single, Linear }

    /// <summary>One addressable group of LEDs on a device (a header, a strip, a whole keyboard …).</summary>
    public sealed class LightZone
    {
        public string Name;
        public int LedCount;
        public ZoneKind Kind;
        public int MaxLeds;          // for headers whose LED count the user sets
        public bool Resizable;
    }

    /// <summary>A controllable RGB device. Push is always called from the lighting thread.</summary>
    public abstract class LightDevice : IDisposable
    {
        public string Key;           // stable id used in settings, e.g. "msi:7E26"
        public string Name;
        public string Backend;       // "MSI Mystic Light", "OpenRGB", "Dynamic Lighting"
        public string Note;          // shown under the device in the UI
        public int MaxFps = 30;
        public readonly List<LightZone> Zones = new List<LightZone>();
        public volatile bool Connected = true;

        public string ZoneKey(int zone) { return Key + "#" + zone; }

        /// <summary>colors[zone][led]; lengths match Zones[zone].LedCount.</summary>
        public abstract void Push(Rgb[][] colors);

        public virtual void Dispose() { }
    }

    /// <summary>A source of devices (a protocol or SDK).</summary>
    public interface ILightBackend : IDisposable
    {
        string Name { get; }
        string Status { get; }                  // one line for the UI
        IReadOnlyList<LightDevice> Devices { get; }
        /// <summary>Called on the lighting thread every frame; lets the backend (re)connect.</summary>
        void Poll(LightingSettings settings);
    }

    public class ZoneAssignment
    {
        public string ZoneKey;
        public bool Enabled = true;
        public bool UseGlobal = true;           // follow the global effect
        public EffectSettings Effect = new EffectSettings();
    }

    public class LedCountOverride
    {
        public string ZoneKey;
        public int Count;
    }

    public class LightingProfile
    {
        public string Name = "Profile";
        public bool SyncAll = true;
        public EffectSettings Global = new EffectSettings();
        public List<ZoneAssignment> Zones = new List<ZoneAssignment>();
    }

    /// <summary>All lighting settings (part of settings.xml).</summary>
    public class LightingSettings
    {
        public bool Enabled = true;
        public int Brightness = 100;                    // master brightness 0..100
        public bool SyncAll = true;                     // one effect flowing across every device
        public EffectSettings Global = new EffectSettings { EffectId = "rainbow", Speed = 35 };
        public List<ZoneAssignment> Zones = new List<ZoneAssignment>();
        public List<LightingProfile> Profiles = new List<LightingProfile>();
        public int Fps = 30;

        // backends
        public bool MsiEnabled = false;                 // off until the user opts in (writes to the board's RGB controller)
        public bool OpenRgbEnabled = true;
        public string OpenRgbHost = "127.0.0.1";
        public int OpenRgbPort = 6742;
        public bool DynamicLightingEnabled = true;
        public List<LedCountOverride> LedCounts = new List<LedCountOverride>();

        // automation
        public bool NightEnabled = false;
        public int NightStartMinutes = 23 * 60;
        public int NightEndMinutes = 7 * 60;
        public int NightBrightness = 15;
        public bool OffWhenLocked = true;
        public int IdleOffMinutes = 0;                  // 0 = never
        public bool FollowFanPreset = false;            // Silent dims the lights, Performance brightens them

        public ZoneAssignment FindZone(string key)
        {
            foreach (ZoneAssignment z in Zones) if (z.ZoneKey == key) return z;
            return null;
        }

        public ZoneAssignment GetOrCreateZone(string key)
        {
            ZoneAssignment z = FindZone(key);
            if (z == null) { z = new ZoneAssignment { ZoneKey = key, Effect = Global.Clone() }; Zones.Add(z); }
            return z;
        }

        public int LedCount(string zoneKey, int fallback)
        {
            foreach (LedCountOverride o in LedCounts) if (o.ZoneKey == zoneKey && o.Count > 0) return o.Count;
            return fallback;
        }

        public void SetLedCount(string zoneKey, int count)
        {
            foreach (LedCountOverride o in LedCounts) if (o.ZoneKey == zoneKey) { o.Count = count; return; }
            LedCounts.Add(new LedCountOverride { ZoneKey = zoneKey, Count = count });
        }

        public void Sanitize()
        {
            Brightness = Clamp(Brightness, 0, 100);
            Fps = Clamp(Fps, 10, 60);
            NightBrightness = Clamp(NightBrightness, 0, 100);
            NightStartMinutes = Clamp(NightStartMinutes, 0, 1439);
            NightEndMinutes = Clamp(NightEndMinutes, 0, 1439);
            IdleOffMinutes = Clamp(IdleOffMinutes, 0, 240);
            OpenRgbPort = Clamp(OpenRgbPort, 1024, 65535);
            if (string.IsNullOrWhiteSpace(OpenRgbHost)) OpenRgbHost = "127.0.0.1";
            if (Global == null) Global = new EffectSettings();
            if (Zones == null) Zones = new List<ZoneAssignment>();
            if (Profiles == null) Profiles = new List<LightingProfile>();
            if (LedCounts == null) LedCounts = new List<LedCountOverride>();
            Zones.RemoveAll(z => z == null || string.IsNullOrEmpty(z.ZoneKey));
            foreach (ZoneAssignment z in Zones) if (z.Effect == null) z.Effect = Global.Clone();
            SanitizeEffect(Global);
            foreach (ZoneAssignment z in Zones) SanitizeEffect(z.Effect);
        }

        public static void SanitizeEffect(EffectSettings e)
        {
            if (e.Colors == null) e.Colors = new List<string>();
            e.Colors.RemoveAll(c => { Rgb tmp; return !Rgb.TryParse(c, out tmp); });
            if (e.Colors.Count > 12) e.Colors.RemoveRange(12, e.Colors.Count - 12);
            e.Speed = Clamp(e.Speed, 0, 100);
            e.Brightness = Clamp(e.Brightness, 0, 100);
            e.Size = Clamp(e.Size, 0, 100);
            e.Density = Clamp(e.Density, 0, 100);
            e.ReactStrength = Clamp(e.ReactStrength, 0, 100);
            e.ReactFrom = Clamp(e.ReactFrom, 0, 120);
            e.ReactTo = Clamp(e.ReactTo, 0, 120);
            Rgb rc;
            if (!Rgb.TryParse(e.ReactColor, out rc)) e.ReactColor = "#FF2A2A";
            if (string.IsNullOrEmpty(e.EffectId)) e.EffectId = "rainbow";
        }

        private static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }
    }
}
