using System;
using System.Collections.Generic;
using System.Linq;
using HidSharp;
using HidSharp.Reports;

namespace FanPilot.Lighting.Backends
{
    /// <summary>
    /// MSI Mystic Light motherboard RGB over plain USB HID (no driver), 185-byte protocol.
    ///
    /// Safety rules (malformed reports have bricked boards in the past):
    ///  • only boards on the allow-list, and only if the device's own report descriptor declares
    ///    feature report 0x52 = 185 bytes and 0x53 (per-LED) exactly as expected;
    ///  • every configuration write starts from a fresh GetFeature copy of the board's current settings
    ///    and changes only the documented mode/LED-count bytes;
    ///  • the "save to flash" byte is always 0: nothing is ever written to the board's flash;
    ///  • the original configuration is written back when FanPilot exits or lighting is turned off.
    /// </summary>
    public sealed class MysticLightBackend : ILightBackend
    {
        private const int Vid = 0x0DB0, Pid = 0x0076;
        private const byte CfgReport = 0x52, LedReport = 0x53, DirectMode = 0x25;
        private const int CfgLen = 185, LedPayload = 240;

        // Boards whose layout is verified for this protocol (board id = first 4 hex chars of the HID serial).
        private static readonly Dictionary<int, string> AllowedBoards = new Dictionary<int, string>
        {
            { 0x7E26, "MSI B650 (MS-7E26)" }
        };

        private readonly List<LightDevice> _devices = new List<LightDevice>();
        private MysticDevice _dev;
        private DateTime _nextScan = DateTime.MinValue;
        private string _status = L.N("Off");

        public string Name { get { return "MSI Mystic Light"; } }
        public string Status { get { return _status; } }
        public IReadOnlyList<LightDevice> Devices { get { return _devices; } }

        public void Poll(LightingSettings s)
        {
            if (!s.MsiEnabled || !s.Enabled)
            {
                if (_dev != null) { Close(); _status = s.MsiEnabled ? L.N("Paused") : L.N("Off"); }
                else _status = s.MsiEnabled ? L.N("Paused") : L.N("Off");
                return;
            }
            if (_dev != null)
            {
                if (!_dev.Connected) { Close(); _nextScan = DateTime.UtcNow.AddSeconds(5); }
                else { _dev.ApplyLedCounts(s); return; }
            }
            if (DateTime.UtcNow < _nextScan) return;
            _nextScan = DateTime.UtcNow.AddSeconds(10);
            Scan(s);
        }

        private void Scan(LightingSettings s)
        {
            HidDevice match = null;
            int boardId = 0;
            try
            {
                foreach (HidDevice d in DeviceList.Local.GetHidDevices(Vid, Pid))
                {
                    int id;
                    if (!TryBoardId(d, out id)) continue;
                    if (!HasExpectedReports(d)) continue;
                    if (!AllowedBoards.ContainsKey(id))
                    {
                        _status = "Board " + id.ToString("X4") + " isn't on the verified list. Use OpenRGB for it";
                        continue;
                    }
                    match = d; boardId = id;
                    break;
                }
            }
            catch (Exception ex)
            {
                _status = "Scan failed: " + ex.Message;
                return;
            }
            if (match == null)
            {
                if (_status == "Off" || _status.StartsWith("Scan") || _status == "Searching…") _status = L.N("No supported MSI RGB controller found");
                return;
            }
            try
            {
                _dev = new MysticDevice(match, boardId, AllowedBoards[boardId], s);
                _devices.Clear();
                _devices.Add(_dev);
                _status = "Connected: " + AllowedBoards[boardId];
                Log.Write("Mystic Light connected (board " + boardId.ToString("X4") + ")");
            }
            catch (Exception ex)
            {
                _dev = null;
                _status = "Couldn't take control: " + ex.Message;
                Log.Write("Mystic Light init failed: " + ex);
            }
        }

        private static bool TryBoardId(HidDevice d, out int id)
        {
            id = 0;
            string serial;
            try { serial = d.GetSerialNumber(); } catch { return false; }
            if (string.IsNullOrEmpty(serial) || serial.Length < 4) return false;
            return int.TryParse(serial.Substring(0, 4), System.Globalization.NumberStyles.HexNumber, null, out id);
        }

        /// <summary>The interface must declare exactly the reports this protocol uses.</summary>
        private static bool HasExpectedReports(HidDevice d)
        {
            try
            {
                ReportDescriptor desc = d.GetReportDescriptor();
                Report cfg = desc.FeatureReports.FirstOrDefault(r => r.ReportID == CfgReport);
                Report led = desc.FeatureReports.FirstOrDefault(r => r.ReportID == LedReport);
                if (cfg == null || led == null) return false;
                // Length includes the report-id byte in HidSharp
                return (cfg.Length == CfgLen || cfg.Length == CfgLen - 1) && led.Length >= 5 + LedPayload * 3 - 1;
            }
            catch
            {
                return false;
            }
        }

        private void Close()
        {
            if (_dev != null)
            {
                try { _dev.Dispose(); } catch (Exception ex) { Log.Write("Mystic Light restore failed: " + ex.Message); }
                _dev = null;
            }
            _devices.Clear();
        }

        public void Dispose() { Close(); }

        // ============================================================== device

        private sealed class MysticDevice : LightDevice
        {
            // zone offsets in the 185-byte config (10-byte blocks; ARGB blocks have an LED count at +10)
            private const int JRgb1 = 1, JRainbow1 = 31, JRainbow2 = 42, Onboard = 74, JRgb2Mixed = 134, SaveFlag = 184;
            private const int SyncMax = 40; // per-LED "sync" stream supports up to 40 LEDs per ARGB header

            private readonly HidDevice _hid;
            private HidStream _stream;
            private readonly int _featureLen;
            private readonly byte[] _original;
            private byte[] _lastLeds;
            private int _count1, _count2;

            public MysticDevice(HidDevice hid, int boardId, string boardName, LightingSettings s)
            {
                _hid = hid;
                Key = "msi:" + boardId.ToString("X4");
                Name = boardName;
                Backend = "MSI Mystic Light";
                Note = L.N("Motherboard RGB headers. Set your strip lengths in Settings › Lighting");
                MaxFps = 30;
                _featureLen = Math.Max(CfgLen, hid.GetMaxFeatureReportLength());
                if (!hid.TryOpen(out _stream)) throw new InvalidOperationException(L.N("the device is in use by another program (close MSI Center / OpenRGB)"));
                _stream.ReadTimeout = 1000;
                _stream.WriteTimeout = 1000;

                byte[] cfg = ReadConfig();
                _original = (byte[])cfg.Clone();
                _original[SaveFlag] = 0;

                _count1 = Clamp(s.LedCount(ZoneKey(2), cfg[JRainbow1 + 10] > 0 && cfg[JRainbow1 + 10] <= SyncMax ? cfg[JRainbow1 + 10] : 30));
                _count2 = Clamp(s.LedCount(ZoneKey(3), cfg[JRainbow2 + 10] > 0 && cfg[JRainbow2 + 10] <= SyncMax ? cfg[JRainbow2 + 10] : 30));
                Zones.Add(new LightZone { Name = "JRGB1 (12V RGB)", LedCount = 1, Kind = ZoneKind.Single });
                Zones.Add(new LightZone { Name = "JRGB2 (12V RGB)", LedCount = 1, Kind = ZoneKind.Single });
                Zones.Add(new LightZone { Name = "JRAINBOW1 (5V ARGB)", LedCount = _count1, Kind = ZoneKind.Linear, MaxLeds = SyncMax, Resizable = true });
                Zones.Add(new LightZone { Name = "JRAINBOW2 (5V ARGB)", LedCount = _count2, Kind = ZoneKind.Linear, MaxLeds = SyncMax, Resizable = true });
                EnterDirectMode();
            }

            private static int Clamp(int n) { return Math.Max(1, Math.Min(SyncMax, n)); }

            private byte[] ReadConfig()
            {
                var buf = new byte[_featureLen];
                buf[0] = CfgReport;
                _stream.GetFeature(buf);
                if (buf[0] != CfgReport) throw new InvalidOperationException(L.N("unexpected reply from the RGB controller"));
                // sanity: every zone's effect byte must be a known value
                foreach (int off in new[] { JRgb1, JRainbow1, JRainbow2, Onboard })
                    if (buf[off] > 0x40) throw new InvalidOperationException(L.N("the controller's settings look unfamiliar; not touching it"));
                var cfg = new byte[CfgLen];
                Array.Copy(buf, cfg, CfgLen);
                return cfg;
            }

            private void WriteConfig(byte[] cfg)
            {
                if (cfg.Length != CfgLen || cfg[0] != CfgReport) throw new ArgumentException("bad config report");
                cfg[SaveFlag] = 0; // never write to flash
                var buf = new byte[_featureLen];
                Array.Copy(cfg, buf, CfgLen);
                _stream.SetFeature(buf);
            }

            /// <summary>Switch the headers to per-LED streaming, starting from the board's current settings.</summary>
            private void EnterDirectMode()
            {
                byte[] current = ReadConfig();
                byte[] next = (byte[])current.Clone();
                next[JRgb1] = 1;                          // static (colors come from the LED stream)
                next[JRgb2Mixed] = 1;
                next[JRainbow1] = 1; next[JRainbow1 + 10] = (byte)_count1;
                next[JRainbow2] = 1; next[JRainbow2 + 10] = (byte)_count2;
                next[Onboard] = DirectMode;               // per-LED mode for the whole board
                next[Onboard + 4] = 0xA9;                 // brightness 10/10, JRGB synced to the stream
                next[Onboard + 8] = 0xBF;                 // custom color + all headers synced to the stream
                // Mystic Light itself sends the current state back once before the new one
                WriteConfig(current);
                WriteConfig(next);
                _lastLeds = null;
            }

            public void ApplyLedCounts(LightingSettings s)
            {
                int c1 = Clamp(s.LedCount(ZoneKey(2), _count1)), c2 = Clamp(s.LedCount(ZoneKey(3), _count2));
                if (c1 == _count1 && c2 == _count2) return;
                _count1 = c1; _count2 = c2;
                Zones[2].LedCount = c1; Zones[3].LedCount = c2;
                try { EnterDirectMode(); }
                catch (Exception ex) { Connected = false; Log.Write("Mystic Light LED count change failed: " + ex.Message); }
            }

            public override void Push(Rgb[][] colors)
            {
                // report 0x53: 53 25 06 00 00, then 240 × RGB: [0] JRGB1, [1] JRGB2, [2..41] JRAINBOW1, [42..81] JRAINBOW2
                var payload = new byte[5 + LedPayload * 3];
                payload[0] = LedReport; payload[1] = DirectMode; payload[2] = 0x06;
                Put(payload, 0, colors.Length > 0 && colors[0].Length > 0 ? colors[0][0] : Rgb.Black);
                Put(payload, 1, colors.Length > 1 && colors[1].Length > 0 ? colors[1][0] : Rgb.Black);
                for (int i = 0; i < SyncMax; i++)
                {
                    Put(payload, 2 + i, colors.Length > 2 && i < colors[2].Length ? colors[2][i] : Rgb.Black);
                    Put(payload, 2 + SyncMax + i, colors.Length > 3 && i < colors[3].Length ? colors[3][i] : Rgb.Black);
                }
                if (_lastLeds != null && payload.SequenceEqual(_lastLeds)) return; // only send changes
                var buf = new byte[Math.Max(_featureLen, payload.Length)];
                Array.Copy(payload, buf, payload.Length);
                _stream.SetFeature(buf);
                _lastLeds = payload;
            }

            private static void Put(byte[] p, int led, Rgb c)
            {
                int o = 5 + led * 3;
                p[o] = c.R; p[o + 1] = c.G; p[o + 2] = c.B;
            }

            /// <summary>Give the board back its own lighting exactly as it was.</summary>
            public override void Dispose()
            {
                try { if (_stream != null) WriteConfig((byte[])_original.Clone()); }
                finally
                {
                    if (_stream != null) { _stream.Dispose(); _stream = null; }
                }
            }
        }
    }
}
