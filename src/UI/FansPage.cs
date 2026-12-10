using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace FanPilot.UI
{
    /// <summary>Fans: pick a fan, choose how it's controlled, and draw a custom temperature → speed curve.</summary>
    internal sealed class FansPage : Control
    {
        private readonly AppSettings _settings;
        private readonly Action _save;
        private readonly FanPickerCard _picker = new FanPickerCard();
        private readonly CurveEditor _curve = new CurveEditor();
        private readonly FormCard _options = new FormCard { Title = L.T("Control"), Dot = Theme.Fan };
        private readonly Choice _mode = new Choice { Label = L.T("This fan"), Items = new[] { L.T("Automatic (optimizer)"), L.T("Custom curve"), L.T("Fixed speed"), L.T("Leave to BIOS") } };
        private readonly Choice _source = new Choice { Label = L.T("Curve follows") };
        private readonly Slider _fixed = new Slider { Label = L.T("Fixed speed"), Format = v => v + "%" };
        private readonly InfoText _help = new InfoText();
        private readonly PillButton _reset = new PillButton { Text = L.T("Reset curve") };
        private List<FanStatus> _fans = new List<FanStatus>();
        private List<DeviceReading> _devices = new List<DeviceReading>();
        private string _selected;
        private bool _loading;

        public FansPage(AppSettings settings, Action save)
        {
            _settings = settings;
            _save = save;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            BackColor = Theme.Bg;

            _picker.FanSelected += id => { _selected = id; LoadFan(); };
            _curve.CurveChanged += () => { _save(); };
            _options.Add(_mode);
            _options.Add(_source);
            _options.Add(_fixed);
            _options.Add(_help);
            _mode.SelectedIndexChanged += delegate
            {
                if (_loading || _selected == null) return;
                FanConfig cfg = _settings.GetOrCreateFan(_selected);
                cfg.Role = _mode.SelectedIndex == 0 ? FanRole.Auto : _mode.SelectedIndex == 1 ? FanRole.Curve : _mode.SelectedIndex == 2 ? FanRole.Fixed : FanRole.Bios;
                if (cfg.Curve == null || cfg.Curve.Count < 2) cfg.Curve = FanConfig.DefaultCurve();
                _save();
                LoadFan();
            };
            _source.SelectedIndexChanged += delegate
            {
                if (_loading || _selected == null) return;
                FanConfig cfg = _settings.GetOrCreateFan(_selected);
                cfg.SourceId = _source.SelectedIndex == 0 ? "" : _devices[_source.SelectedIndex - 1].Id;
                _save();
            };
            _fixed.ValueCommitted += delegate
            {
                if (_loading || _selected == null) return;
                _settings.GetOrCreateFan(_selected).FixedPercent = _fixed.Value;
                _save();
            };
            _reset.Click += delegate
            {
                if (_selected == null) return;
                _settings.GetOrCreateFan(_selected).Curve = FanConfig.DefaultCurve();
                _save();
                LoadFan();
            };
            _curve.Controls.Add(_reset);
            Controls.AddRange(new Control[] { _picker, _curve, _options });
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int g = Theme.S(14);
            int left = Math.Min(Theme.S(320), Width / 4 + Theme.S(40)), right = Math.Min(Theme.S(320), Width / 4 + Theme.S(30));
            _picker.SetBounds(0, 0, left, Height);
            _curve.SetBounds(left + g, 0, Math.Max(Theme.S(300), Width - left - right - 2 * g), Height);
            _options.SetBounds(_curve.Right + g, 0, Math.Max(Theme.S(220), Width - _curve.Right - g), Height);
            _reset.SizeToText();
            _reset.Location = new Point(_curve.Width - _reset.Width - Theme.S(18), Theme.S(12));
        }

        protected override void OnPaint(PaintEventArgs e) { e.Graphics.Clear(Theme.Bg); }

        public void OnSnapshot(SystemSnapshot s)
        {
            _fans = s.Fans.Where(f => f.Controllable).ToList();
            _devices = s.Cpus.Concat(s.Gpus).Where(d => !d.IsIntegrated).ToList();
            _picker.DriverActive = s.DriverActive;
            _picker.SetFans(_fans);
            if (_selected == null && _fans.Count > 0) { _selected = _fans[0].Id; LoadFan(); }
            _picker.Selected = _selected;
            FanStatus cur = _fans.FirstOrDefault(f => f.Id == _selected);
            FanConfig cfg = _selected == null ? null : _settings.FindFan(_selected);
            DeviceReading src = null;
            if (cfg != null && !string.IsNullOrEmpty(cfg.SourceId)) src = _devices.FirstOrDefault(d => d.Id == cfg.SourceId);
            if (src == null) src = HardwareMonitor.Hottest(_devices);
            _curve.LiveTemp = src != null ? src.Temp : null;
            _curve.LiveDuty = cur != null ? (cur.Commanded ?? cur.Duty) : null;
            _curve.Invalidate();
            string[] names = new[] { L.T("Hottest CPU / GPU") }.Concat(_devices.Select(d => d.Label + " · " + d.Name)).ToArray();
            if (!names.SequenceEqual(_source.Items)) { _loading = true; _source.Items = names; SelectSource(); _loading = false; }
        }

        private void SelectSource()
        {
            FanConfig cfg = _selected == null ? null : _settings.FindFan(_selected);
            int idx = cfg == null || string.IsNullOrEmpty(cfg.SourceId) ? 0 : _devices.FindIndex(d => d.Id == cfg.SourceId) + 1;
            _source.SelectedIndex = Math.Max(0, idx);
        }

        private void LoadFan()
        {
            _loading = true;
            try
            {
                if (_selected == null) { _curve.Config = null; return; }
                FanConfig cfg = _settings.GetOrCreateFan(_selected);
                if (cfg.Curve == null || cfg.Curve.Count < 2) cfg.Curve = FanConfig.DefaultCurve();
                FanStatus f = _fans.FirstOrDefault(x => x.Id == _selected);
                _curve.Config = cfg;
                _curve.FanName = f != null ? f.Name : L.T("Fan");
                _curve.Editable = cfg.Role == FanRole.Curve;
                _mode.SelectedIndex = cfg.Role == FanRole.Curve ? 1 : cfg.Role == FanRole.Fixed ? 2 : cfg.Role == FanRole.Bios ? 3 : 0;
                _source.Visible = cfg.Role == FanRole.Curve;
                _fixed.Visible = cfg.Role == FanRole.Fixed;
                _fixed.Value = cfg.FixedPercent;
                _reset.Visible = cfg.Role == FanRole.Curve;
                SelectSource();
                _help.Body = cfg.Role == FanRole.Curve
                    ? L.T("Drag the points to shape the curve. Double-click empty space to add a point; right-click a point to remove it. FanPilot still smooths changes and goes to 100% if anything reaches its critical temperature.")
                    : cfg.Role == FanRole.Fixed ? L.T("The fan runs at a constant speed, but still goes to 100% if anything overheats.")
                    : cfg.Role == FanRole.Bios ? L.T("FanPilot leaves this fan alone; your BIOS or graphics driver controls it.")
                    : L.T("The optimizer and the learned thermal model choose the speed from your Silence ↔ Performance setting on the Overview page. The grey curve shows roughly what it does. Pick \"Custom curve\" to draw your own.");
                _options.PerformLayout();
                _curve.Invalidate();
                _options.Invalidate(true);
            }
            finally { _loading = false; }
        }
    }

    /// <summary>Simple selectable list of controllable fans.</summary>
    internal sealed class FanPickerCard : CardControl
    {
        public event Action<string> FanSelected;
        public string Selected;
        public bool DriverActive;
        private List<FanStatus> _fans = new List<FanStatus>();
        private readonly List<KeyValuePair<RectangleF, string>> _hits = new List<KeyValuePair<RectangleF, string>>();

        public void SetFans(List<FanStatus> fans) { _fans = fans; Invalidate(); }

        protected override void PaintCard(Graphics g, Rectangle inner)
        {
            Heading(g, L.T("Fans"), Theme.Fan, inner.X, inner.Y);
            _hits.Clear();
            float y = inner.Y + Theme.Sf(32);
            if (_fans.Count == 0)
            {
                Theme.TextWrap(g, DriverActive ? L.T("No controllable fans found.") : L.T("No controllable fans found.") + " " + L.T("Motherboard fan headers need the PawnIO driver (pawnio.eu); without it they follow your BIOS fan curve."), Theme.Font(8.5f), Theme.ForeDim, new RectangleF(inner.X, y, inner.Width, Theme.Sf(120)));
                return;
            }
            foreach (FanStatus f in _fans)
            {
                var r = new RectangleF(inner.X - Theme.Sf(6), y, inner.Width + Theme.Sf(12), Theme.Sf(56));
                bool sel = f.Id == Selected;
                Theme.FillRound(g, sel ? Theme.Alpha(Theme.Accent, 45) : Theme.Alpha(Theme.Track, 100), r, Theme.Sf(11));
                Theme.DrawFan(g, new RectangleF(r.X + Theme.Sf(12), r.Y + Theme.Sf(14), Theme.Sf(28), Theme.Sf(28)), 0, sel ? Theme.Accent : Theme.ForeDim, 5);
                Theme.Text(g, f.Name, Theme.Semi(9.5f), Theme.Fore, new RectangleF(r.X + Theme.Sf(52), r.Y + Theme.Sf(9), r.Width - Theme.Sf(60), Theme.Sf(20)), ContentAlignment.TopLeft);
                string role = f.ConfiguredRole == FanRole.Curve ? L.T("Custom curve") : f.ConfiguredRole == FanRole.Fixed ? L.T("Fixed") : f.ConfiguredRole == FanRole.Bios ? "BIOS" : L.T("Automatic");
                string rpm = f.Rpm.HasValue ? f.Rpm.Value.ToString("0") + " rpm" : "";
                string duty = f.Commanded.HasValue ? f.Commanded.Value.ToString("0") + "%" : "";
                Theme.Text(g, role + (rpm.Length > 0 ? "  ·  " + rpm : "") + (duty.Length > 0 ? "  ·  " + duty : ""), Theme.Font(8f), Theme.ForeFaint,
                    new RectangleF(r.X + Theme.Sf(52), r.Y + Theme.Sf(30), r.Width - Theme.Sf(60), Theme.Sf(18)), ContentAlignment.TopLeft);
                _hits.Add(new KeyValuePair<RectangleF, string>(r, f.Id));
                y += Theme.Sf(62);
            }
            if (!DriverActive && y + Theme.Sf(40) < inner.Bottom)
                Theme.TextWrap(g, L.T("CPU and case fans on motherboard headers aren't listed: they need the PawnIO driver (pawnio.eu), which isn't installed or is turned off in Settings. Until then they follow your BIOS fan curve."),
                    Theme.Font(8f), Theme.ForeFaint, new RectangleF(inner.X, y + Theme.Sf(6), inner.Width, inner.Bottom - y - Theme.Sf(6)));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            foreach (KeyValuePair<RectangleF, string> h in _hits)
                if (h.Key.Contains(e.Location)) { Selected = h.Value; Invalidate(); Action<string> a = FanSelected; if (a != null) a(h.Value); return; }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Cursor = _hits.Any(h => h.Key.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
        }
    }

    /// <summary>Interactive temperature → fan speed curve with draggable points and a live operating point.</summary>
    internal sealed class CurveEditor : CardControl
    {
        public FanConfig Config;
        public string FanName = "";
        public bool Editable;
        public float? LiveTemp, LiveDuty;
        public event Action CurveChanged;
        private int _drag = -1, _hover = -1;
        private const int TMin = 20, TMax = 100;

        private RectangleF Plot()
        {
            Rectangle inner = Rectangle.Inflate(ClientRectangle, -Pad, -Pad);
            return new RectangleF(inner.X + Theme.Sf(34), inner.Y + Theme.Sf(48), inner.Width - Theme.Sf(40), inner.Height - Theme.Sf(78));
        }

        private PointF ToScreen(RectangleF p, float temp, float duty)
        {
            return new PointF(p.X + (temp - TMin) / (TMax - TMin) * p.Width, p.Bottom - duty / 100f * p.Height);
        }

        private void FromScreen(RectangleF p, PointF s, out int temp, out int duty)
        {
            temp = (int)Math.Round(TMin + (s.X - p.X) / p.Width * (TMax - TMin));
            duty = (int)Math.Round((p.Bottom - s.Y) / p.Height * 100f);
            temp = Math.Max(TMin, Math.Min(TMax, temp));
            duty = Math.Max(0, Math.Min(100, duty));
        }

        protected override void PaintCard(Graphics g, Rectangle inner)
        {
            Heading(g, L.T("Fan curve"), Theme.Accent2, inner.X, inner.Y);
            Theme.Text(g, FanName + (Editable ? "" : "  ·  " + L.T("read-only (choose \"Custom curve\" to edit)")), Theme.Font(8.5f), Theme.ForeFaint,
                new RectangleF(inner.X + Theme.Sf(110), inner.Y, inner.Width - Theme.Sf(240), Theme.Sf(18)), ContentAlignment.TopLeft);
            if (Config == null) return;
            RectangleF p = Plot();

            using (var grid = new Pen(Theme.Alpha(Color.White, 16)) { DashStyle = DashStyle.Dot })
            {
                for (int d = 0; d <= 100; d += 20)
                {
                    float y = p.Bottom - d / 100f * p.Height;
                    g.DrawLine(grid, p.Left, y, p.Right, y);
                    Theme.Text(g, d + "%", Theme.Font(7.5f), Theme.ForeFaint, new RectangleF(p.X - Theme.Sf(38), y - Theme.Sf(8), Theme.Sf(34), Theme.Sf(16)), ContentAlignment.MiddleRight);
                }
                for (int t = TMin; t <= TMax; t += 10)
                {
                    float x = p.X + (t - TMin) / (float)(TMax - TMin) * p.Width;
                    g.DrawLine(grid, x, p.Top, x, p.Bottom);
                    Theme.Text(g, t + "°", Theme.Font(7.5f), Theme.ForeFaint, new RectangleF(x - Theme.Sf(16), p.Bottom + Theme.Sf(6), Theme.Sf(32), Theme.Sf(16)), ContentAlignment.TopCenter);
                }
            }

            List<CurvePoint> pts = Config.Curve ?? FanConfig.DefaultCurve();
            var screen = pts.Select(c => ToScreen(p, c.Temp, c.Duty)).ToList();
            var full = new List<PointF> { new PointF(p.Left, screen[0].Y) };
            full.AddRange(screen);
            full.Add(new PointF(p.Right, screen[screen.Count - 1].Y));
            Color lineColor = Editable ? Theme.Accent : Theme.ForeFaint;
            using (var area = new GraphicsPath())
            {
                area.AddLines(full.ToArray());
                area.AddLine(p.Right, full[full.Count - 1].Y, p.Right, p.Bottom);
                area.AddLine(p.Right, p.Bottom, p.Left, p.Bottom);
                area.CloseFigure();
                using (var lg = new LinearGradientBrush(new RectangleF(p.X, p.Y - 1, p.Width, p.Height + 2), Theme.Alpha(lineColor, 70), Theme.Alpha(lineColor, 5), LinearGradientMode.Vertical))
                    g.FillPath(lg, area);
            }
            using (var pen = new Pen(lineColor, Theme.Sf(2.4f)) { LineJoin = LineJoin.Round })
                g.DrawLines(pen, full.ToArray());

            for (int i = 0; i < screen.Count; i++)
            {
                float r = Theme.Sf(i == _drag || i == _hover ? 8 : 6);
                using (var b = new SolidBrush(Editable ? Color.White : Theme.ForeDim)) g.FillEllipse(b, screen[i].X - r, screen[i].Y - r, r * 2, r * 2);
                using (var pen = new Pen(lineColor, Theme.Sf(2))) g.DrawEllipse(pen, screen[i].X - r, screen[i].Y - r, r * 2, r * 2);
                if (i == _drag || i == _hover)
                    Theme.Text(g, pts[i].Temp + "° → " + pts[i].Duty + "%", Theme.Semi(8.5f), Theme.Fore, screen[i].X + Theme.Sf(10), screen[i].Y - Theme.Sf(24));
            }

            if (LiveTemp.HasValue)
            {
                float x = p.X + (Math.Max(TMin, Math.Min(TMax, LiveTemp.Value)) - TMin) / (TMax - TMin) * p.Width;
                using (var pen = new Pen(Theme.Alpha(Theme.Cpu, 150), Theme.Sf(1.4f)) { DashStyle = DashStyle.Dash }) g.DrawLine(pen, x, p.Top, x, p.Bottom);
                if (LiveDuty.HasValue)
                {
                    float y = p.Bottom - LiveDuty.Value / 100f * p.Height;
                    using (var b = new SolidBrush(Theme.Cpu)) g.FillEllipse(b, x - Theme.Sf(5), y - Theme.Sf(5), Theme.Sf(10), Theme.Sf(10));
                    Theme.Text(g, L.F("now {0}° · {1}%", LiveTemp.Value.ToString("0"), LiveDuty.Value.ToString("0")), Theme.Semi(8f), Theme.Cpu, x + Theme.Sf(8), p.Top + Theme.Sf(4));
                }
            }
        }

        private int HitPoint(Point m)
        {
            if (Config == null || Config.Curve == null) return -1;
            RectangleF p = Plot();
            for (int i = 0; i < Config.Curve.Count; i++)
            {
                PointF s = ToScreen(p, Config.Curve[i].Temp, Config.Curve[i].Duty);
                if (Math.Abs(s.X - m.X) < Theme.Sf(12) && Math.Abs(s.Y - m.Y) < Theme.Sf(12)) return i;
            }
            return -1;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!Editable || Config == null) return;
            int i = HitPoint(e.Location);
            if (e.Button == MouseButtons.Right && i >= 0 && Config.Curve.Count > 2)
            {
                Config.Curve.RemoveAt(i); Invalidate(); Changed(); return;
            }
            if (e.Button == MouseButtons.Left && i >= 0) { _drag = i; Capture = true; }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (!Editable || Config == null || HitPoint(e.Location) >= 0 || Config.Curve.Count >= 10) return;
            RectangleF p = Plot();
            if (!p.Contains(e.Location)) return;
            int t, d;
            FromScreen(p, e.Location, out t, out d);
            if (Config.Curve.Any(c => c.Temp == t)) return;
            Config.Curve.Add(new CurvePoint { Temp = t, Duty = d });
            Config.Curve.Sort((a, b) => a.Temp.CompareTo(b.Temp));
            Invalidate();
            Changed();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_drag >= 0 && Config != null)
            {
                int t, d;
                FromScreen(Plot(), e.Location, out t, out d);
                // keep points in temperature order, at least 2 °C apart
                int lo = _drag > 0 ? Config.Curve[_drag - 1].Temp + 2 : TMin;
                int hi = _drag < Config.Curve.Count - 1 ? Config.Curve[_drag + 1].Temp - 2 : TMax;
                Config.Curve[_drag].Temp = Math.Max(lo, Math.Min(hi, t));
                Config.Curve[_drag].Duty = d;
                Invalidate();
                return;
            }
            int h = Editable ? HitPoint(e.Location) : -1;
            Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
            if (h != _hover) { _hover = h; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_drag < 0) return;
            _drag = -1; Capture = false; Invalidate();
            Changed();
        }

        private void Changed() { Action h = CurveChanged; if (h != null) h(); }
    }
}
