using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Devices.Enumeration;
using Windows.Devices.Lights;
using WinColor = Windows.UI.Color;

namespace FanPilot.Lighting.Backends
{
    /// <summary>
    /// Windows 11 Dynamic Lighting devices (HID LampArray: many newer keyboards, mice, headsets, light bars).
    /// Windows only lets apps without a Store package identity light these while the app's window has focus,
    /// so FanPilot drives them while its dashboard is the active window.
    /// </summary>
    public sealed class DynamicLightingBackend : ILightBackend
    {
        private readonly object _gate = new object();
        private DeviceWatcher _watcher;
        private List<LightDevice> _devices = new List<LightDevice>();
        private string _status = L.N("Off");

        public string Name { get { return "Windows Dynamic Lighting"; } }
        public string Status { get { return _status; } }
        public IReadOnlyList<LightDevice> Devices { get { lock (_gate) return _devices; } }

        public void Poll(LightingSettings s)
        {
            if (!s.DynamicLightingEnabled || !s.Enabled) { StopWatcher(s.DynamicLightingEnabled ? L.N("Paused") : L.N("Off")); return; }
            if (_watcher != null) return;
            try
            {
                _watcher = DeviceInformation.CreateWatcher(LampArray.GetDeviceSelector());
                _watcher.Added += OnAdded;
                _watcher.Removed += OnRemoved;
                _watcher.EnumerationCompleted += (w, o) => UpdateStatus();
                _watcher.Start();
                _status = L.N("Looking for devices…");
            }
            catch (Exception ex)
            {
                _watcher = null;
                _status = L.N("Not available on this Windows version");
                Log.Write("Dynamic Lighting unavailable: " + ex.Message);
            }
        }

        private async void OnAdded(DeviceWatcher w, DeviceInformation info)
        {
            try
            {
                LampArray lamps = await LampArray.FromIdAsync(info.Id);
                if (lamps == null || lamps.LampCount == 0) return;
                var dev = new LampDevice(info.Id, info.Name, lamps);
                lock (_gate) _devices = _devices.Where(d => d.Key != dev.Key).Concat(new[] { dev }).ToList();
                UpdateStatus();
            }
            catch (Exception ex)
            {
                Log.Write("Dynamic Lighting device failed: " + ex.Message);
            }
        }

        private void OnRemoved(DeviceWatcher w, DeviceInformationUpdate update)
        {
            lock (_gate) _devices = _devices.Where(d => d.Key != "lamp:" + update.Id).ToList();
            UpdateStatus();
        }

        private void UpdateStatus()
        {
            int n;
            lock (_gate) n = _devices.Count;
            _status = n == 0 ? L.N("No Dynamic Lighting devices found") : n + " device" + (n == 1 ? "" : "s") + " (lit while FanPilot's window is active)";
        }

        private void StopWatcher(string status)
        {
            if (_watcher != null)
            {
                try { _watcher.Added -= OnAdded; _watcher.Removed -= OnRemoved; _watcher.Stop(); } catch { }
                _watcher = null;
            }
            lock (_gate) _devices = new List<LightDevice>();
            _status = status;
        }

        public void Dispose() { StopWatcher(L.N("Off")); }

        private sealed class LampDevice : LightDevice
        {
            private readonly LampArray _lamps;
            private readonly int[] _order;   // lamp indices sorted left→right, top→bottom
            private WinColor[] _last;

            public LampDevice(string id, string name, LampArray lamps)
            {
                _lamps = lamps;
                Key = "lamp:" + id;
                Name = string.IsNullOrWhiteSpace(name) ? lamps.LampArrayKind + " lights" : name;
                Backend = "Dynamic Lighting";
                Note = lamps.LampArrayKind + " · lit while FanPilot's window is active (Windows rule for non-Store apps)";
                int ms = (int)Math.Max(16, lamps.MinUpdateInterval.TotalMilliseconds);
                MaxFps = Math.Max(5, Math.Min(60, 1000 / ms));
                _order = Enumerable.Range(0, lamps.LampCount)
                    .OrderBy(i => Math.Round(lamps.GetLampInfo(i).Position.X, 3))
                    .ThenBy(i => Math.Round(lamps.GetLampInfo(i).Position.Y, 3))
                    .ToArray();
                Zones.Add(new LightZone { Name = lamps.LampArrayKind.ToString(), LedCount = lamps.LampCount, Kind = lamps.LampCount == 1 ? ZoneKind.Single : ZoneKind.Linear });
            }

            public override void Push(Rgb[][] colors)
            {
                if (colors.Length == 0) return;
                Rgb[] src = colors[0];
                var cols = new WinColor[_order.Length];
                for (int i = 0; i < cols.Length; i++)
                {
                    Rgb c = i < src.Length ? src[i] : Rgb.Black;
                    cols[i] = WinColor.FromArgb(255, c.R, c.G, c.B);
                }
                if (_last != null && cols.SequenceEqual(_last)) return;
                _lamps.SetColorsForIndices(cols, _order);
                _last = cols;
            }
        }
    }
}
