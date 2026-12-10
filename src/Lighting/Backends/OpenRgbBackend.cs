using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OpenRGB.NET;
using OrgbColor = OpenRGB.NET.Color;

namespace FanPilot.Lighting.Backends
{
    /// <summary>
    /// Everything OpenRGB supports (RAM, GPUs, coolers, fans hubs, peripherals, other motherboards …) through
    /// the OpenRGB SDK server (OpenRGB → SDK Server → Start, default port 6742).
    /// Every call is guarded by a timeout because the client library can block forever if OpenRGB quits mid-call;
    /// after any failure the client is thrown away and a new one is created a few seconds later.
    /// </summary>
    public sealed class OpenRgbBackend : ILightBackend
    {
        private OpenRgbClient _client;
        private readonly List<LightDevice> _devices = new List<LightDevice>();
        private DateTime _nextTry = DateTime.MinValue, _nextCountCheck = DateTime.MinValue;
        private int _knownCount = -1;
        private string _status = L.N("Waiting for OpenRGB");

        public string Name { get { return "OpenRGB"; } }
        public string Status { get { return _status; } }
        public IReadOnlyList<LightDevice> Devices { get { return _devices; } }

        public void Poll(LightingSettings s)
        {
            if (!s.OpenRgbEnabled || !s.Enabled)
            {
                Drop(s.OpenRgbEnabled ? L.N("Paused") : L.N("Off"));
                return;
            }
            if (_client != null && _devices.Any(d => !d.Connected)) Drop(L.N("Connection lost, retrying…"));

            if (_client == null)
            {
                if (DateTime.UtcNow < _nextTry) return;
                _nextTry = DateTime.UtcNow.AddSeconds(5);
                Connect(s);
                return;
            }

            // devices plugged in / removed in OpenRGB: re-enumerate
            if (DateTime.UtcNow >= _nextCountCheck)
            {
                _nextCountCheck = DateTime.UtcNow.AddSeconds(5);
                int count;
                if (!Guard(() => _client.GetControllerCount(), 1500, out count)) { Drop(L.N("OpenRGB stopped responding, retrying…")); return; }
                if (count != _knownCount) Enumerate(s);
            }
        }

        private void Connect(LightingSettings s)
        {
            try
            {
                var c = new OpenRgbClient(s.OpenRgbHost, s.OpenRgbPort, "FanPilot", false, 800);
                bool ok;
                if (!Guard(() => { c.Connect(); return true; }, 2000, out ok) || !c.Connected)
                {
                    try { c.Dispose(); } catch { }
                    _status = L.N("Not running. Start OpenRGB with its SDK server on");
                    return;
                }
                _client = c;
                Enumerate(s);
            }
            catch (Exception)
            {
                _status = L.N("Not running. Start OpenRGB with its SDK server on");
                _client = null;
            }
        }

        private void Enumerate(LightingSettings s)
        {
            Device[] list;
            if (!Guard(() => _client.GetAllControllerData(), 4000, out list)) { Drop(L.N("OpenRGB stopped responding, retrying…")); return; }
            foreach (LightDevice d in _devices) d.Dispose();
            _devices.Clear();
            _knownCount = list.Length;
            for (int i = 0; i < list.Length; i++)
            {
                Device dev = list[i];
                // FanPilot drives MSI boards itself when that backend is on; don't let two programs fight
                if (s.MsiEnabled && dev.Type == DeviceType.Motherboard && (dev.Name ?? "").IndexOf("MSI", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (dev.Leds == null || dev.Leds.Length == 0) continue;
                int index = i;
                bool ok;
                Guard(() => { _client.SetCustomMode(index); return true; }, 1500, out ok);
                _devices.Add(new OrgbDevice(this, index, dev));
            }
            _status = _devices.Count == 0 ? L.N("Connected, no RGB devices found") : "Connected: " + _devices.Count + " device" + (_devices.Count == 1 ? "" : "s");
        }

        internal bool Send(int index, OrgbColor[] colors)
        {
            OpenRgbClient c = _client;
            if (c == null) return false;
            bool ok;
            return Guard(() => { c.UpdateLeds(index, colors); return true; }, 500, out ok);
        }

        private void Drop(string status)
        {
            foreach (LightDevice d in _devices) d.Dispose();
            _devices.Clear();
            if (_client != null) { try { _client.Dispose(); } catch { } _client = null; }
            _knownCount = -1;
            _status = status;
        }

        private static bool Guard<T>(Func<T> call, int timeoutMs, out T result)
        {
            result = default(T);
            try
            {
                Task<T> t = Task.Run(call);
                if (!t.Wait(timeoutMs)) return false;
                result = t.Result;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public void Dispose() { Drop(L.N("Off")); }

        private sealed class OrgbDevice : LightDevice
        {
            private readonly OpenRgbBackend _owner;
            private readonly int _index;
            private readonly int _ledCount;
            private OrgbColor[] _last;

            public OrgbDevice(OpenRgbBackend owner, int index, Device d)
            {
                _owner = owner;
                _index = index;
                _ledCount = d.Leds.Length;
                Key = "openrgb:" + (d.Name ?? "Device") + "|" + (d.Location ?? index.ToString());
                Name = d.Name ?? L.N("OpenRGB device");
                Backend = "OpenRGB";
                Note = d.Type.ToString();
                MaxFps = 30;
                int used = 0;
                if (d.Zones != null)
                    foreach (Zone z in d.Zones)
                    {
                        int n = (int)z.LedCount;
                        if (n <= 0) continue;
                        Zones.Add(new LightZone { Name = z.Name, LedCount = n, Kind = n == 1 ? ZoneKind.Single : ZoneKind.Linear });
                        used += n;
                    }
                if (Zones.Count == 0 || used != _ledCount)
                {
                    Zones.Clear();
                    Zones.Add(new LightZone { Name = L.N("All LEDs"), LedCount = _ledCount, Kind = _ledCount == 1 ? ZoneKind.Single : ZoneKind.Linear });
                }
            }

            public override void Push(Rgb[][] colors)
            {
                var all = new OrgbColor[_ledCount];
                int k = 0;
                foreach (Rgb[] zone in colors)
                    foreach (Rgb c in zone)
                        if (k < all.Length) all[k++] = new OrgbColor(c.R, c.G, c.B);
                if (_last != null && all.SequenceEqual(_last)) return;
                if (!_owner.Send(_index, all)) { Connected = false; return; }
                _last = all;
            }
        }
    }
}
