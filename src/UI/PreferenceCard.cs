using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace FanPilot.UI
{
    /// <summary>The Silence ↔ Performance slider with presets and a plain-language summary.</summary>
    internal sealed class PreferenceCard : CardControl
    {
        private static readonly string[] PresetNames = { L.N("Silent"), L.N("Balanced"), L.N("Performance") };
        private static readonly int[] PresetValues = { 10, 50, 90 };

        private int _value = 35;
        private float _shown = 35;
        private bool _dragging;
        private int _hoverPreset = -1;
        private bool _hoverThumb;
        private bool _active = true;

        public float CpuCritical = 90f, GpuCritical = 86f;

        /// <summary>Raised continuously while dragging.</summary>
        public event Action<int> ValueChanging;
        /// <summary>Raised when the user releases the slider or clicks a preset.</summary>
        public event Action<int> ValueCommitted;

        public PreferenceCard() { Cursor = Cursors.Default; }

        public int Value
        {
            get { return _value; }
            set { _value = Math.Max(0, Math.Min(100, value)); Invalidate(); }
        }

        /// <summary>False when not in automatic mode: slider is shown dimmed.</summary>
        public bool Active
        {
            get { return _active; }
            set { _active = value; Invalidate(); }
        }

        public bool Animate(float dt)
        {
            if (Math.Abs(_shown - _value) < 0.05f) { _shown = _value; return false; }
            _shown += (_value - _shown) * Math.Min(1f, dt * 16f);
            Invalidate();
            return true;
        }

        // ---------------- geometry
        private Rectangle Inner { get { return Rectangle.Inflate(ClientRectangle, -Pad, -Pad); } }
        private RectangleF Track
        {
            get
            {
                Rectangle i = Inner;
                return new RectangleF(i.X + Theme.Sf(10), i.Y + Theme.Sf(66), i.Width - Theme.Sf(20), Theme.Sf(10));
            }
        }
        private PointF Thumb(float v) { RectangleF t = Track; return new PointF(t.X + t.Width * v / 100f, t.Y + t.Height / 2f); }
        private RectangleF Preset(int i)
        {
            Rectangle inner = Inner;
            float gap = Theme.Sf(8);
            float w = (inner.Width - gap * 2) / 3f;
            return new RectangleF(inner.X + i * (w + gap), inner.Y + Theme.Sf(108), w, Theme.Sf(34));
        }

        // ---------------- painting
        protected override void PaintCard(Graphics g, Rectangle inner)
        {
            Heading(g, L.T("Fan optimization"), Theme.Accent, inner.X, inner.Y);

            string name = AppSettings.PresetName(_value);
            Theme.Text(g, name, Theme.Semi(15f), _active ? Theme.Fore : Theme.ForeDim, inner.X, inner.Y + Theme.Sf(20));
            Size ns = Theme.Measure(name, Theme.Semi(15f));
            Theme.Text(g, _active ? _value + " / 100" : L.T("paused — not in Automatic mode"), Theme.Font(9f), Theme.ForeFaint,
                inner.X + ns.Width + Theme.Sf(10), inner.Y + Theme.Sf(27));

            // slider
            RectangleF t = Track;
            float alpha = _active ? 1f : 0.35f;
            using (var lg = new LinearGradientBrush(new RectangleF(t.X - 1, t.Y, t.Width + 2, t.Height), Theme.Alpha(Theme.Silence, (int)(70 * alpha)), Theme.Alpha(Theme.Perf, (int)(70 * alpha)), LinearGradientMode.Horizontal))
                Theme.FillRound(g, lg, t, t.Height / 2f);
            PointF th = Thumb(_shown);
            var filled = new RectangleF(t.X, t.Y, Math.Max(t.Height, th.X - t.X), t.Height);
            using (var lg = new LinearGradientBrush(new RectangleF(t.X - 1, t.Y, t.Width + 2, t.Height), Theme.Alpha(Theme.Silence, (int)(255 * alpha)), Theme.Alpha(Theme.Perf, (int)(255 * alpha)), LinearGradientMode.Horizontal))
                Theme.FillRound(g, lg, filled, t.Height / 2f);

            // ticks at the presets
            foreach (int pv in PresetValues)
            {
                PointF p = Thumb(pv);
                using (var b = new SolidBrush(Theme.Alpha(Color.White, 90)))
                    g.FillEllipse(b, p.X - Theme.Sf(2), p.Y - Theme.Sf(2), Theme.Sf(4), Theme.Sf(4));
            }

            // thumb
            float tr = Theme.Sf(_dragging || _hoverThumb ? 13 : 11);
            Color thumbColor = Theme.Blend(Theme.Silence, Theme.Perf, _shown / 100f);
            using (var glow = new SolidBrush(Theme.Alpha(thumbColor, _active ? 60 : 20)))
                g.FillEllipse(glow, th.X - tr - Theme.Sf(5), th.Y - tr - Theme.Sf(5), (tr + Theme.Sf(5)) * 2, (tr + Theme.Sf(5)) * 2);
            using (var white = new SolidBrush(_active ? Color.White : Theme.ForeDim))
                g.FillEllipse(white, th.X - tr, th.Y - tr, tr * 2, tr * 2);
            using (var core = new SolidBrush(thumbColor))
                g.FillEllipse(core, th.X - tr * 0.45f, th.Y - tr * 0.45f, tr * 0.9f, tr * 0.9f);

            Theme.Text(g, L.Upper(L.T("Silence")), Theme.Semi(7.5f), Theme.Silence, t.X - Theme.Sf(2), t.Y + Theme.Sf(18));
            string perfText = L.Upper(L.T("Performance"));
            Size ps = Theme.Measure(perfText, Theme.Semi(7.5f));
            Theme.Text(g, perfText, Theme.Semi(7.5f), Theme.Perf, t.Right - ps.Width + Theme.Sf(2), t.Y + Theme.Sf(18));

            // presets
            for (int i = 0; i < 3; i++)
            {
                RectangleF r = Preset(i);
                bool sel = _value == PresetValues[i] && _active;
                if (sel)
                {
                    using (var lg = new LinearGradientBrush(r, Theme.Accent, Theme.Blend(Theme.Accent, Theme.Accent2, 0.6f), LinearGradientMode.Horizontal))
                        Theme.FillRound(g, lg, r, r.Height / 2f);
                }
                else
                {
                    Theme.FillRound(g, i == _hoverPreset ? Theme.Track : Theme.Alpha(Theme.Track, 150), r, r.Height / 2f);
                }
                Theme.Text(g, L.T(PresetNames[i]), Theme.Semi(9f), sel ? Color.White : Theme.Fore, r, ContentAlignment.MiddleCenter);
            }

            // summary
            ProfileParams c = ProfileParams.For(_value, false, CpuCritical);
            ProfileParams gp = ProfileParams.For(_value, true, GpuCritical);
            float y = inner.Y + Theme.Sf(156);
            float colW = inner.Width / 3f;
            Metric(g, L.Upper(L.T("CPU target")), c.TargetTemp.ToString("0") + "°C", inner.X, y, colW);
            Metric(g, L.Upper(L.T("GPU target")), gp.TargetTemp.ToString("0") + "°C", inner.X + colW, y, colW);
            Metric(g, L.Upper(L.T("Idle fans")), c.FloorDuty.ToString("0") + "%", inner.X + colW * 2, y, colW);

            string style = _value < 40 ? L.T("Slow, steady fan changes. Short load spikes are ignored; parts run warmer but stay well within limits.")
                         : _value > 60 ? L.T("Fans spin up as soon as load rises, before heat builds up, to keep boost clocks high.")
                         : L.T("A middle ground: reacts to sustained load, keeps noise moderate.");
            Theme.TextWrap(g, style, Theme.Font(8.5f), Theme.ForeDim,
                new RectangleF(inner.X, y + Theme.Sf(44), inner.Width, Math.Max(0, inner.Bottom - y - Theme.Sf(44))));
        }

        private static void Metric(Graphics g, string label, string value, float x, float y, float w)
        {
            // clipped with an ellipsis: translated labels can be longer than the English ones (10 Dec 2026)
            Theme.Text(g, label, Theme.Semi(7.5f), Theme.ForeFaint, new RectangleF(x, y, Math.Max(10f, w - Theme.Sf(8)), Theme.Sf(14)), ContentAlignment.TopLeft);
            Theme.Text(g, value, Theme.Semi(13f), Theme.Fore, x, y + Theme.Sf(13));
        }

        // ---------------- input
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            for (int i = 0; i < 3; i++)
            {
                if (Preset(i).Contains(e.Location))
                {
                    _value = PresetValues[i];
                    Invalidate();
                    Raise(ValueCommitted);
                    return;
                }
            }
            RectangleF hit = RectangleF.Inflate(Track, Theme.Sf(6), Theme.Sf(14));
            if (hit.Contains(e.Location))
            {
                _dragging = true;
                Capture = true;
                SetFromX(e.X);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging) { SetFromX(e.X); return; }
            int hp = -1;
            for (int i = 0; i < 3; i++) if (Preset(i).Contains(e.Location)) hp = i;
            PointF th = Thumb(_shown);
            bool ht = Math.Abs(e.X - th.X) < Theme.Sf(16) && Math.Abs(e.Y - th.Y) < Theme.Sf(16);
            if (hp != _hoverPreset || ht != _hoverThumb) { _hoverPreset = hp; _hoverThumb = ht; Invalidate(); }
            Cursor = hp >= 0 || RectangleF.Inflate(Track, Theme.Sf(6), Theme.Sf(14)).Contains(e.Location) ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_dragging) return;
            _dragging = false;
            Capture = false;
            Invalidate();
            Raise(ValueCommitted);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hoverPreset = -1; _hoverThumb = false; Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _value = Math.Max(0, Math.Min(100, _value + (e.Delta > 0 ? 5 : -5)));
            _shown = _value;
            Invalidate();
            Raise(ValueCommitted);
        }

        private void SetFromX(int x)
        {
            RectangleF t = Track;
            int v = (int)Math.Round((x - t.X) / t.Width * 100f);
            v = Math.Max(0, Math.Min(100, v));
            // snap to presets
            foreach (int pv in PresetValues) if (Math.Abs(v - pv) <= 2) v = pv;
            if (v == _value) return;
            _value = v;
            _shown = v;
            Invalidate();
            Raise(ValueChanging);
        }

        private void Raise(Action<int> a) { if (a != null) a(_value); }
    }
}
