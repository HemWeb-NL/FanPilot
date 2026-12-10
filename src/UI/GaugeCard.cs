using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace FanPilot.UI
{
    /// <summary>
    /// CPU / GPU card: animated temperature ring + clock, load and power.
    /// With several CPUs or GPUs, tabs at the top switch between them; each tab shows its device's live temperature.
    /// </summary>
    internal sealed class GaugeCard : CardControl
    {
        public string Title = "CPU";
        public Color Accent = Theme.Cpu;
        public float Critical = 90f;

        private List<DeviceReading> _devices = new List<DeviceReading>();
        private string _selectedId;
        private DeviceReading _r;
        private bool _throttling;
        private float _shownTemp, _shownLoad;
        private readonly List<KeyValuePair<RectangleF, string>> _tabs = new List<KeyValuePair<RectangleF, string>>();
        private string _hoverTab;

        /// <summary>Shows every device of this kind (several CPU packages or GPUs get tabs).</summary>
        public void SetDevices(List<DeviceReading> devices, float critical)
        {
            _devices = devices ?? new List<DeviceReading>();
            Critical = critical;
            DeviceReading sel = _devices.Find(d => d.Id == _selectedId);
            if (sel == null)
            {
                sel = _devices.Count > 0 ? _devices[0] : null;
                _selectedId = sel != null ? sel.Id : null;
            }
            bool switched = sel != _r && (_r == null || sel == null || _r.Id != sel.Id);
            _r = sel;
            _throttling = sel != null && sel.Throttling;
            if (switched && sel != null)
            {
                // jump straight to the new device's values instead of animating across
                _shownTemp = sel.Temp ?? 0f;
                _shownLoad = sel.Load ?? 0f;
            }
            Invalidate();
        }

        /// <summary>Single-device convenience (kept for previews/tests).</summary>
        public void SetReading(DeviceReading r, bool throttling, float critical)
        {
            if (r != null) r.Throttling = throttling;
            SetDevices(r != null ? new List<DeviceReading> { r } : new List<DeviceReading>(), critical);
        }

        /// <summary>Eases displayed values toward the latest reading. Returns true if still moving.</summary>
        public bool Animate(float dt)
        {
            float t = _r != null && _r.Temp.HasValue ? _r.Temp.Value : 0f;
            float l = _r != null && _r.Load.HasValue ? _r.Load.Value : 0f;
            float k = Math.Min(1f, dt * 6f);
            bool moving = Math.Abs(t - _shownTemp) > 0.05f || Math.Abs(l - _shownLoad) > 0.05f;
            _shownTemp += (t - _shownTemp) * k;
            _shownLoad += (l - _shownLoad) * k;
            if (moving) Invalidate();
            return moving;
        }

        protected override void PaintCard(Graphics g, Rectangle inner)
        {
            string title = _r != null ? _r.Label : Title;
            Heading(g, title, _throttling ? Theme.Danger : Accent, inner.X, inner.Y);
            Size hs = Theme.Measure(title.ToUpperInvariant(), Theme.Semi(8.5f));
            float nameX = inner.X + hs.Width + Theme.Sf(26);

            // tabs (right-aligned) when there is more than one device
            _tabs.Clear();
            float right = inner.Right;
            if (_devices.Count > 1)
            {
                for (int i = _devices.Count - 1; i >= 0; i--)
                {
                    DeviceReading d = _devices[i];
                    string t = TabText(d);
                    Size tsz = Theme.Measure(t, Theme.Semi(8f));
                    var tab = new RectangleF(right - tsz.Width - Theme.Sf(26), inner.Y - Theme.Sf(4), tsz.Width + Theme.Sf(26), Theme.Sf(22));
                    bool sel = _r != null && d.Id == _r.Id;
                    if (sel)
                        Theme.FillRound(g, Theme.Alpha(Accent, 70), tab, tab.Height / 2f);
                    else
                        Theme.FillRound(g, d.Id == _hoverTab ? Theme.Track : Theme.Alpha(Theme.Track, 140), tab, tab.Height / 2f);
                    Color dot = d.Throttling ? Theme.Danger : d.Temp.HasValue ? Theme.TempColor(d.Temp.Value, Critical) : Theme.ForeFaint;
                    using (var b = new SolidBrush(dot))
                        g.FillEllipse(b, tab.X + Theme.Sf(9), tab.Y + tab.Height / 2f - Theme.Sf(3), Theme.Sf(6), Theme.Sf(6));
                    Theme.Text(g, t, Theme.Semi(8f), sel ? Color.White : Theme.ForeDim,
                        new RectangleF(tab.X + Theme.Sf(19), tab.Y, tab.Width - Theme.Sf(19), tab.Height), System.Drawing.ContentAlignment.MiddleLeft);
                    _tabs.Add(new KeyValuePair<RectangleF, string>(tab, d.Id));
                    right = tab.X - Theme.Sf(5);
                }
                right -= Theme.Sf(6);
            }
            else if (_throttling)
            {
                var badge = new RectangleF(inner.Right - Theme.Sf(90), inner.Y - Theme.Sf(2), Theme.Sf(90), Theme.Sf(20));
                Theme.FillRound(g, Theme.Alpha(Theme.Danger, 50), badge, badge.Height / 2);
                Theme.Text(g, L.Upper(L.T("Throttling")), Theme.Semi(7.5f), Theme.Danger, badge, System.Drawing.ContentAlignment.MiddleCenter);
                right = badge.X - Theme.Sf(6);
            }

            string name = _r == null ? L.T("Not detected")
                        : (_devices.Count > 1 && _throttling ? L.T("throttling") + " · " : "") + _r.Name + (_r.IsIntegrated ? " " + L.T("(integrated)") : "") + (_r.TempApproximate ? " · " + L.T("temp ≈ board sensor") : "");
            Theme.Text(g, name, Theme.Font(8.5f), _devices.Count > 1 && _throttling ? Theme.Danger : Theme.ForeFaint,
                new RectangleF(nameX, inner.Y, Math.Max(0f, right - nameX), Theme.Sf(18)), Color2Align());

            // ---- ring gauge
            float top = inner.Y + Theme.Sf(28);
            float size = Math.Min(inner.Height - Theme.Sf(28), Theme.Sf(124));
            var ring = new RectangleF(inner.X + Theme.Sf(4), top + (inner.Bottom - top - size) / 2f, size, size);
            float stroke = Theme.Sf(10);
            RectangleF arc = RectangleF.Inflate(ring, -stroke / 2f, -stroke / 2f);
            const float start = 135f, sweep = 270f;

            using (var track = new Pen(Theme.Track, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(track, arc, start, sweep);

            bool has = _r != null && _r.Temp.HasValue;
            float frac = has ? Math.Max(0.02f, Math.Min(1f, (_shownTemp - 20f) / (Critical + 5f - 20f))) : 0f;
            Color tc = has ? Theme.TempColor(_shownTemp, Critical) : Theme.ForeFaint;
            if (frac > 0f)
            {
                // glow
                using (var glow = new Pen(Theme.Alpha(tc, 40), stroke * 1.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(glow, arc, start, sweep * frac);
                using (var lg = new LinearGradientBrush(ring, Theme.Blend(Accent, tc, 0.35f), tc, 45f))
                using (var pen = new Pen(lg, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(pen, arc, start, sweep * frac);
            }

            string tempText = has ? _shownTemp.ToString("0") : "––";
            Font big = Theme.Semi(26f);
            Size ts = Theme.Measure(tempText, big);
            float cx = ring.X + ring.Width / 2f, cy = ring.Y + ring.Height / 2f;
            Theme.Text(g, tempText, big, Theme.Fore, cx - ts.Width / 2f - Theme.Sf(4), cy - ts.Height / 2f - Theme.Sf(6));
            Theme.Text(g, "°C", Theme.Semi(10f), Theme.ForeDim, cx + ts.Width / 2f - Theme.Sf(4), cy - ts.Height / 2f);
            Theme.Text(g, L.Upper(L.T("Temp")), Theme.Semi(7.5f), Theme.ForeFaint,
                new RectangleF(ring.X, cy + ts.Height / 2f - Theme.Sf(8), ring.Width, Theme.Sf(16)), System.Drawing.ContentAlignment.TopCenter);

            // ---- stats
            float sx = ring.Right + Theme.Sf(22);
            float sw = inner.Right - sx;
            float rowH = Theme.Sf(38);
            float sy = top + Theme.Sf(4);

            Stat(g, L.Upper(L.T("Clock")), _r != null && _r.Clock.HasValue ? DashboardForm.FormatClock(_r.Clock.Value) : "—",
                _r != null && _r.MaxClock.HasValue && _r.Clock.HasValue && _r.MaxClock.Value > _r.Clock.Value + 50 ? L.F("peak {0}", DashboardForm.FormatClock(_r.MaxClock.Value)) : null,
                sx, sy, sw);
            sy += rowH;

            Stat(g, L.Upper(L.T("Load")), _r != null && _r.Load.HasValue ? _shownLoad.ToString("0") + "%" : "—", null, sx, sy, sw);
            var bar = new RectangleF(sx + Theme.Sf(76), sy + Theme.Sf(23), Math.Max(10f, sw - Theme.Sf(76)), Theme.Sf(6));
            Theme.FillRound(g, Theme.Track, bar, bar.Height / 2f);
            if (_r != null && _r.Load.HasValue && _shownLoad > 0.5f)
            {
                var fill = new RectangleF(bar.X, bar.Y, Math.Max(bar.Height, bar.Width * Math.Min(1f, _shownLoad / 100f)), bar.Height);
                using (var lg = new LinearGradientBrush(new RectangleF(bar.X - 1, bar.Y, bar.Width + 2, bar.Height), Theme.Alpha(Accent, 160), Accent, LinearGradientMode.Horizontal))
                    Theme.FillRound(g, lg, fill, bar.Height / 2f);
            }
            sy += rowH;

            string power = _r != null && _r.Power.HasValue ? _r.Power.Value.ToString("0") + " W" : "—";
            string extra = _r != null && _r.HotSpot.HasValue ? L.F("hot spot {0}°", _r.HotSpot.Value.ToString("0")) : null;
            Stat(g, L.Upper(L.T("Power")), power, extra, sx, sy, sw);
        }

        private static string TabText(DeviceReading d)
        {
            // "GPU 2 · 64°" → compact "2 · 64°" when every tab shares the prefix; iGPU keeps its name
            string label = d.Label;
            if (label.StartsWith("CPU ") || label.StartsWith("GPU ")) label = label.Substring(4);
            return label + (d.Temp.HasValue ? "  " + d.Temp.Value.ToString("0") + "°" : "");
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            string hit = TabAt(e.Location);
            if (hit != _hoverTab) { _hoverTab = hit; Invalidate(); }
            Cursor = hit != null ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverTab != null) { _hoverTab = null; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            string hit = TabAt(e.Location);
            if (hit == null || (_r != null && hit == _r.Id)) return;
            _selectedId = hit;
            SetDevices(_devices, Critical);
        }

        private string TabAt(Point p)
        {
            foreach (KeyValuePair<RectangleF, string> t in _tabs)
                if (t.Key.Contains(p)) return t.Value;
            return null;
        }

        private static System.Drawing.ContentAlignment Color2Align() { return System.Drawing.ContentAlignment.TopLeft; }

        private static void Stat(Graphics g, string label, string value, string sub, float x, float y, float w)
        {
            Theme.Text(g, label, Theme.Semi(7.5f), Theme.ForeFaint, new RectangleF(x, y + Theme.Sf(2), Math.Max(10f, w), Theme.Sf(14)), System.Drawing.ContentAlignment.TopLeft);
            Theme.Text(g, value, Theme.Semi(12.5f), Theme.Fore, x, y + Theme.Sf(14));
            if (sub != null)
            {
                Size vs = Theme.Measure(value, Theme.Semi(12.5f));
                Theme.Text(g, sub, Theme.Font(8.5f), Theme.ForeDim,
                    new RectangleF(x + vs.Width + Theme.Sf(8), y + Theme.Sf(18), Math.Max(0, w - vs.Width - Theme.Sf(8)), Theme.Sf(18)),
                    System.Drawing.ContentAlignment.TopLeft);
            }
        }
    }
}
