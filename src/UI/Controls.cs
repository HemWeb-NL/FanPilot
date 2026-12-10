using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using FanPilot.Lighting;

namespace FanPilot.UI
{
    /// <summary>Base for small owner-drawn controls on dark cards.</summary>
    internal abstract class DarkControl : Control
    {
        protected DarkControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Theme.Card;
            ForeColor = Theme.Fore;
        }

        protected Color Surface { get { return Parent != null ? Parent.BackColor : Theme.Card; } }

        protected override void OnPaint(PaintEventArgs e)
        {
            Theme.Prepare(e.Graphics);
            e.Graphics.Clear(Surface);
            Draw(e.Graphics);
        }

        protected abstract void Draw(Graphics g);
    }

    /// <summary>On/off switch with an optional label to its left.</summary>
    internal sealed class Toggle : DarkControl
    {
        private bool _checked;
        public string Label = "";
        public string Hint = "";
        public event EventHandler CheckedChanged;

        public Toggle() { Cursor = Cursors.Hand; Height = Theme.S(44); }

        public bool Checked
        {
            get { return _checked; }
            set { if (_checked == value) return; _checked = value; Invalidate(); }
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (!Enabled) return;
            _checked = !_checked;
            Invalidate();
            EventHandler h = CheckedChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        protected override void Draw(Graphics g)
        {
            float w = Theme.Sf(40), h = Theme.Sf(22);
            var track = new RectangleF(Width - w - 1, (Height - h) / 2f, w, h);
            Color on = Enabled ? Theme.Accent : Theme.ForeFaint;
            Theme.FillRound(g, _checked ? on : Theme.Track, track, h / 2f);
            float d = h - Theme.Sf(6);
            float x = _checked ? track.Right - d - Theme.Sf(3) : track.X + Theme.Sf(3);
            using (var b = new SolidBrush(Enabled ? Color.White : Theme.ForeDim))
                g.FillEllipse(b, x, track.Y + Theme.Sf(3), d, d);
            float textW = track.X - Theme.Sf(12);
            if (string.IsNullOrEmpty(Hint))
                Theme.Text(g, Label, Theme.Font(9.5f), Enabled ? Theme.Fore : Theme.ForeDim, new RectangleF(0, 0, textW, Height), ContentAlignment.MiddleLeft);
            else
            {
                Theme.Text(g, Label, Theme.Font(9.5f), Enabled ? Theme.Fore : Theme.ForeDim, new RectangleF(0, Theme.Sf(3), textW, Theme.Sf(20)), ContentAlignment.TopLeft);
                Theme.Text(g, Hint, Theme.Font(8f), Theme.ForeFaint, new RectangleF(0, Theme.Sf(23), textW, Theme.Sf(18)), ContentAlignment.TopLeft);
            }
        }
    }

    /// <summary>Labeled slider with a live value readout.</summary>
    internal sealed class Slider : DarkControl
    {
        private int _value, _min, _max = 100;
        private bool _drag;
        public string Label = "";
        public Func<int, string> Format = v => v.ToString();
        public Color Fill = Theme.Accent;
        public event EventHandler ValueChanged;     // while dragging
        public event EventHandler ValueCommitted;   // on release / click / wheel

        public Slider() { Height = Theme.S(52); Cursor = Cursors.Hand; }

        public int Minimum { get { return _min; } set { _min = value; Value = _value; } }
        public int Maximum { get { return _max; } set { _max = value; Value = _value; } }
        public int Value
        {
            get { return _value; }
            set { int v = Math.Max(_min, Math.Min(_max, value)); if (v == _value) return; _value = v; Invalidate(); }
        }

        private RectangleF Track { get { return new RectangleF(Theme.Sf(8), Theme.Sf(32), Width - Theme.Sf(16), Theme.Sf(6)); } }

        protected override void Draw(Graphics g)
        {
            Theme.Text(g, Label, Theme.Font(9f), Enabled ? Theme.ForeDim : Theme.ForeFaint, new RectangleF(0, 0, Width * 0.7f, Theme.Sf(22)), ContentAlignment.MiddleLeft);
            Theme.Text(g, Format(_value), Theme.Semi(9f), Enabled ? Theme.Fore : Theme.ForeFaint, new RectangleF(Width * 0.5f, 0, Width * 0.5f, Theme.Sf(22)), ContentAlignment.MiddleRight);
            RectangleF t = Track;
            Theme.FillRound(g, Theme.Track, t, t.Height / 2);
            float k = _max == _min ? 0f : (_value - _min) / (float)(_max - _min);
            var fill = new RectangleF(t.X, t.Y, Math.Max(t.Height, t.Width * k), t.Height);
            Theme.FillRound(g, Enabled ? Fill : Theme.ForeFaint, fill, t.Height / 2);
            float r = Theme.Sf(_drag ? 9 : 8), cx = t.X + t.Width * k, cy = t.Y + t.Height / 2;
            using (var glow = new SolidBrush(Theme.Alpha(Fill, Enabled ? 60 : 0))) g.FillEllipse(glow, cx - r - 3, cy - r - 3, (r + 3) * 2, (r + 3) * 2);
            using (var b = new SolidBrush(Enabled ? Color.White : Theme.ForeDim)) g.FillEllipse(b, cx - r, cy - r, r * 2, r * 2);
        }

        private void SetFromX(int x)
        {
            RectangleF t = Track;
            int v = _min + (int)Math.Round((x - t.X) / Math.Max(1f, t.Width) * (_max - _min));
            v = Math.Max(_min, Math.Min(_max, v));
            if (v == _value) return;
            _value = v;
            Invalidate();
            EventHandler h = ValueChanged; if (h != null) h(this, EventArgs.Empty);
        }

        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (!Enabled || e.Button != MouseButtons.Left) return; _drag = true; Capture = true; SetFromX(e.X); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (_drag) SetFromX(e.X); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_drag) return;
            _drag = false; Capture = false; Invalidate();
            EventHandler h = ValueCommitted; if (h != null) h(this, EventArgs.Empty);
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!Enabled) return;
            Value = _value + Math.Sign(e.Delta) * Math.Max(1, (_max - _min) / 20);
            EventHandler h = ValueChanged; if (h != null) h(this, EventArgs.Empty);
            h = ValueCommitted; if (h != null) h(this, EventArgs.Empty);
        }
    }

    /// <summary>A dropdown: shows the selection, opens a dark menu with the options.</summary>
    internal sealed class Choice : DarkControl
    {
        private string[] _items = new string[0];
        private int _index;
        private bool _hover;
        public string Label = "";
        public event EventHandler SelectedIndexChanged;

        public Choice() { Height = Theme.S(58); Cursor = Cursors.Hand; }

        public string[] Items { get { return _items; } set { _items = value ?? new string[0]; Invalidate(); } }
        public int SelectedIndex { get { return _index; } set { _index = Math.Max(0, Math.Min(Math.Max(0, _items.Length - 1), value)); Invalidate(); } }

        private RectangleF Box { get { float top = string.IsNullOrEmpty(Label) ? 0 : Theme.Sf(22); return new RectangleF(0.5f, top, Width - 1.5f, Height - top - 1.5f); } }

        protected override void Draw(Graphics g)
        {
            if (!string.IsNullOrEmpty(Label)) Theme.Text(g, Label, Theme.Font(9f), Theme.ForeDim, new RectangleF(0, 0, Width, Theme.Sf(20)), ContentAlignment.MiddleLeft);
            RectangleF b = Box;
            Theme.FillRound(g, _hover && Enabled ? Theme.Track : Theme.Alpha(Theme.Track, 170), b, Theme.Sf(9));
            string text = _items.Length > 0 ? _items[_index] : "";
            Theme.Text(g, text, Theme.Semi(9f), Enabled ? Theme.Fore : Theme.ForeFaint, new RectangleF(b.X + Theme.Sf(12), b.Y, b.Width - Theme.Sf(40), b.Height), ContentAlignment.MiddleLeft);
            float cx = b.Right - Theme.Sf(18), cy = b.Y + b.Height / 2;
            using (var pen = new Pen(Theme.ForeDim, Theme.Sf(1.6f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(pen, cx - Theme.Sf(4), cy - Theme.Sf(2), cx, cy + Theme.Sf(2));
                g.DrawLine(pen, cx, cy + Theme.Sf(2), cx + Theme.Sf(4), cy - Theme.Sf(2));
            }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (!Enabled || _items.Length == 0) return;
            var menu = new ContextMenuStrip();
            DarkMenuRenderer.Apply(menu);
            for (int i = 0; i < _items.Length; i++)
            {
                int idx = i;
                var item = new ToolStripMenuItem(_items[i]) { Checked = i == _index };
                item.Click += delegate
                {
                    if (idx == _index) return;
                    _index = idx; Invalidate();
                    EventHandler h = SelectedIndexChanged; if (h != null) h(this, EventArgs.Empty);
                };
                menu.Items.Add(item);
            }
            DarkMenuRenderer.StyleItems(menu.Items);
            menu.Closed += delegate { BeginInvoke(new Action(menu.Dispose)); };
            RectangleF b = Box;
            menu.Show(this, new Point((int)b.X, (int)b.Bottom + Theme.S(4)));
        }
    }

    /// <summary>Editable list of color swatches: click to change, right-click to remove, + to add, palette menu.</summary>
    internal sealed class ColorStrip : DarkControl
    {
        private List<string> _colors = new List<string>();
        private int _hover = -1;
        public string Label = L.T("Colors");
        public event EventHandler ColorsChanged;

        public ColorStrip() { Height = Theme.S(70); Cursor = Cursors.Hand; }

        public List<string> Colors
        {
            get { return new List<string>(_colors); }
            set { _colors = new List<string>(value ?? new List<string>()); Invalidate(); }
        }

        private float Sw { get { return Theme.Sf(30); } }
        private RectangleF Swatch(int i) { return new RectangleF(i * (Sw + Theme.Sf(7)), Theme.Sf(26), Sw, Sw); }
        private RectangleF PaletteBtn { get { return new RectangleF(Width - Theme.Sf(76), 0, Theme.Sf(76), Theme.Sf(20)); } }

        protected override void Draw(Graphics g)
        {
            Theme.Text(g, Label, Theme.Font(9f), Theme.ForeDim, new RectangleF(0, 0, Width, Theme.Sf(20)), ContentAlignment.MiddleLeft);
            RectangleF pb = PaletteBtn;
            Theme.Text(g, L.T("Palettes") + " ▾", Theme.Semi(8.5f), Theme.Accent, pb, ContentAlignment.MiddleRight);
            int n = _colors.Count;
            for (int i = 0; i <= n && i < 12; i++)
            {
                RectangleF r = Swatch(i);
                if (r.Right > Width) break;
                if (i == n)
                {
                    Theme.StrokeRound(g, _hover == i ? Theme.Accent : Theme.Border, RectangleF.Inflate(r, -1, -1), Theme.Sf(8), 1.5f);
                    Theme.Text(g, "+", Theme.Semi(13f), Theme.ForeDim, r, ContentAlignment.MiddleCenter);
                }
                else
                {
                    Rgb c = Rgb.Parse(_colors[i], Rgb.White);
                    Theme.FillRound(g, c.ToColor(), r, Theme.Sf(8));
                    Theme.StrokeRound(g, _hover == i ? Color.White : Theme.Alpha(Color.White, 40), r, Theme.Sf(8), _hover == i ? 2f : 1f);
                }
            }
        }

        private int HitSwatch(Point p)
        {
            for (int i = 0; i <= _colors.Count && i < 12; i++) if (Swatch(i).Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int h = HitSwatch(e.Location); if (h != _hover) { _hover = h; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = -1; Invalidate(); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (PaletteBtn.Contains(e.Location)) { ShowPalettes(); return; }
            int i = HitSwatch(e.Location);
            if (i < 0) return;
            if (e.Button == MouseButtons.Right && i < _colors.Count)
            {
                _colors.RemoveAt(i); Changed(); return;
            }
            using (var dlg = new ColorDialog { FullOpen = true, AnyColor = true })
            {
                if (i < _colors.Count) dlg.Color = Rgb.Parse(_colors[i], Rgb.White).ToColor();
                if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
                string hex = Rgb.FromColor(dlg.Color).ToHex();
                if (i < _colors.Count) _colors[i] = hex; else _colors.Add(hex);
                Changed();
            }
        }

        private void ShowPalettes()
        {
            var menu = new ContextMenuStrip();
            DarkMenuRenderer.Apply(menu);
            foreach (KeyValuePair<string, string[]> kv in Effects.Palettes)
            {
                string[] cols = kv.Value;
                var item = new ToolStripMenuItem(L.T(kv.Key));
                item.Click += delegate { _colors = new List<string>(cols); Changed(); };
                menu.Items.Add(item);
            }
            DarkMenuRenderer.StyleItems(menu.Items);
            menu.Closed += delegate { BeginInvoke(new Action(menu.Dispose)); };
            menu.Show(this, new Point((int)PaletteBtn.X, (int)PaletteBtn.Bottom + 4));
        }

        private void Changed()
        {
            Invalidate();
            EventHandler h = ColorsChanged; if (h != null) h(this, EventArgs.Empty);
        }
    }

    /// <summary>Single-line dark text box with a rounded frame and placeholder.</summary>
    internal sealed class TextField : Panel
    {
        public readonly TextBox Box = new TextBox();
        public string Placeholder = "";

        public TextField()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Theme.Card;
            Height = Theme.S(42);
            Box.BorderStyle = BorderStyle.None;
            Box.BackColor = Theme.Track;
            Box.ForeColor = Theme.Fore;
            Box.Font = Theme.Font(10f);
            if (L.IsRtl) Box.RightToLeft = RightToLeft.Yes; // typing Arabic
            Controls.Add(Box);
            Box.TextChanged += delegate { Invalidate(); };
            Box.GotFocus += delegate { Invalidate(); };
            Box.LostFocus += delegate { Invalidate(); };
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int pad = Theme.S(14);
            Box.SetBounds(pad, (Height - Box.PreferredHeight) / 2, Width - pad * 2, Box.PreferredHeight);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Theme.FillRound(g, Theme.Track, r, Theme.Sf(10));
            Theme.StrokeRound(g, Box.Focused ? Theme.Accent : Theme.Border, r, Theme.Sf(10), 1.2f);
            if (Box.TextLength == 0 && !Box.Focused)
                Theme.Text(g, Placeholder, Theme.Font(10f), Theme.ForeFaint, new RectangleF(Theme.Sf(14), 0, Width - Theme.Sf(28), Height), ContentAlignment.MiddleLeft);
        }

        protected override void OnClick(EventArgs e) { base.OnClick(e); Box.Focus(); }
    }

    /// <summary>Heading + optional explanatory text inside a form.</summary>
    internal sealed class SectionLabel : DarkControl
    {
        public string Title = "", Text2 = "";

        public SectionLabel() { Height = Theme.S(36); }

        protected override void Draw(Graphics g)
        {
            Theme.Text(g, L.Upper(Title), Theme.Semi(8.5f), Theme.ForeDim, new RectangleF(0, Theme.Sf(10), Width, Theme.Sf(20)), ContentAlignment.TopLeft);
            if (!string.IsNullOrEmpty(Text2))
                Theme.TextWrap(g, Text2, Theme.Font(8.5f), Theme.ForeFaint, new RectangleF(0, Theme.Sf(32), Width, Height - Theme.Sf(32)));
        }
    }

    /// <summary>Multi-line informational text.</summary>
    internal sealed class InfoText : DarkControl
    {
        public Color Tint = Theme.ForeDim;
        public string Body = "";
        public InfoText() { Height = Theme.S(40); }
        protected override void Draw(Graphics g) { Theme.TextWrap(g, Body, Theme.Font(8.5f), Tint, new RectangleF(0, 0, Width, Height)); }

        /// <summary>Height needed to show all the text at the current width.</summary>
        public int Measure(int width)
        {
            Size s = TextRenderer.MeasureText(Body ?? "", Theme.Font(8.5f), new Size(Math.Max(10, width), int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | (L.IsRtl ? TextFormatFlags.RightToLeft : TextFormatFlags.Default));
            return s.Height + Theme.S(6);
        }
    }

    /// <summary>
    /// A card that stacks rows vertically and scrolls. Rows keep their own height; width follows the card.
    /// </summary>
    internal sealed class FormCard : Panel
    {
        private readonly List<Control> _rows = new List<Control>();
        public string Title = "";
        public Color Dot = Theme.Accent;
        private int _scroll;
        private int _content;

        public FormCard()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Theme.Card;
        }

        private int Pad { get { return Theme.S(18); } }
        private int Top0 { get { return string.IsNullOrEmpty(Title) ? Pad : Pad + Theme.S(30); } }

        public T Add<T>(T c) where T : Control
        {
            c.BackColor = Theme.Card;
            _rows.Add(c);
            Controls.Add(c);
            c.Resize += delegate { if (!_relayout) PerformLayout(); };
            PerformLayout();
            return c;
        }

        public void Clear()
        {
            foreach (Control c in _rows) { Controls.Remove(c); c.Dispose(); }
            _rows.Clear();
            _scroll = 0;
            PerformLayout();
        }

        private bool _relayout;

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (_relayout) return;
            _relayout = true;
            try
            {
                int y = Top0 - _scroll, w = Width - Pad * 2 - Theme.S(6);
                foreach (Control c in _rows)
                {
                    if (!c.Visible) continue;
                    InfoText it = c as InfoText;
                    int h = it != null ? it.Measure(w) : c.Height;
                    c.SetBounds(Pad, y, w, h);
                    y += h + Theme.S(4);
                }
                _content = y + _scroll - Top0 + Pad;
                int max = Math.Max(0, _content - (Height - Top0));
                if (_scroll > max) { _scroll = max; _relayout = false; PerformLayout(); return; }
            }
            finally { _relayout = false; }
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int max = Math.Max(0, _content - (Height - Top0));
            _scroll = Math.Max(0, Math.Min(max, _scroll - e.Delta / 120 * Theme.S(60)));
            PerformLayout();
        }

        protected override void OnControlAdded(ControlEventArgs e)
        {
            base.OnControlAdded(e);
            e.Control.MouseWheel += (s, a) => OnMouseWheel(a); // scroll even when the pointer is over a row
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var lg = new LinearGradientBrush(r, Theme.CardHi, Theme.Card, LinearGradientMode.Vertical))
                Theme.FillRound(g, lg, r, Theme.Sf(16));
            Theme.StrokeRound(g, Theme.Border, r, Theme.Sf(16), 1f);
            if (!string.IsNullOrEmpty(Title))
            {
                float d = Theme.Sf(8);
                using (var b = new SolidBrush(Dot)) g.FillEllipse(b, Pad, Pad + Theme.Sf(5), d, d);
                Theme.Text(g, L.Upper(Title), Theme.Semi(8.5f), Theme.ForeDim, Pad + d + Theme.Sf(8), Pad);
            }
            int max = _content - (Height - Top0);
            if (max > 0)
            {
                float trackH = Height - Top0 - Pad, barH = Math.Max(Theme.Sf(30), trackH * (Height - Top0) / _content);
                float y = Top0 + (trackH - barH) * _scroll / max;
                Theme.FillRound(g, Theme.Alpha(Color.White, 35), new RectangleF(Width - Theme.Sf(10), y, Theme.Sf(4), barH), Theme.Sf(2));
            }
        }
    }

    /// <summary>Left navigation bar with the logo and page buttons.</summary>
    internal sealed class Sidebar : Control
    {
        public readonly List<string> Items = new List<string>();
        private int _selected, _hover = -1;
        public float LogoAngle;
        public string Subtitle = "";
        public event EventHandler SelectedIndexChanged;

        public Sidebar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
            Cursor = Cursors.Hand;
        }

        public int SelectedIndex { get { return _selected; } set { _selected = value; Invalidate(); } }

        private RectangleF ItemRect(int i)
        {
            return new RectangleF(Theme.Sf(12), Theme.Sf(96) + i * Theme.Sf(48), Width - Theme.Sf(24), Theme.Sf(42));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Theme.Bg);
            using (var lg = new LinearGradientBrush(ClientRectangle, Theme.Hex(0x10131A), Theme.Bg, LinearGradientMode.Vertical))
                g.FillRectangle(lg, ClientRectangle);
            using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, Width - 1, 0, Width - 1, Height);

            var logo = new RectangleF(Theme.Sf(18), Theme.Sf(22), Theme.Sf(42), Theme.Sf(42));
            using (var lg = new LinearGradientBrush(logo, Theme.Accent, Theme.Accent2, LinearGradientMode.ForwardDiagonal))
                Theme.FillRound(g, lg, logo, Theme.Sf(12));
            Theme.DrawFan(g, RectangleF.Inflate(logo, -Theme.Sf(9), -Theme.Sf(9)), LogoAngle, Color.White, 4);
            Theme.Text(g, "FanPilot", Theme.Semi(14f), Theme.Fore, logo.Right + Theme.Sf(12), logo.Y + Theme.Sf(1));
            Theme.Text(g, Subtitle, Theme.Font(8f), Theme.ForeDim, new RectangleF(logo.Right + Theme.Sf(12), logo.Y + Theme.Sf(24), Width - logo.Right - Theme.Sf(16), Theme.Sf(18)), ContentAlignment.TopLeft);

            for (int i = 0; i < Items.Count; i++)
            {
                RectangleF r = ItemRect(i);
                bool sel = i == _selected;
                if (sel)
                {
                    using (var lg = new LinearGradientBrush(r, Theme.Alpha(Theme.Accent, 70), Theme.Alpha(Theme.Accent2, 25), LinearGradientMode.Horizontal))
                        Theme.FillRound(g, lg, r, Theme.Sf(11));
                    Theme.FillRound(g, Theme.Accent, new RectangleF(r.X, r.Y + Theme.Sf(10), Theme.Sf(3), r.Height - Theme.Sf(20)), Theme.Sf(2));
                }
                else if (i == _hover) Theme.FillRound(g, Theme.Alpha(Color.White, 10), r, Theme.Sf(11));
                var icon = new RectangleF(r.X + Theme.Sf(14), r.Y + (r.Height - Theme.Sf(20)) / 2, Theme.Sf(20), Theme.Sf(20));
                DrawIcon(g, i, icon, sel ? Color.White : Theme.ForeDim);
                Theme.Text(g, Items[i], sel ? Theme.Semi(10f) : Theme.Font(10f), sel ? Color.White : Theme.ForeDim,
                    new RectangleF(icon.Right + Theme.Sf(12), r.Y, r.Width - Theme.Sf(60), r.Height), ContentAlignment.MiddleLeft);
            }
        }

        private void DrawIcon(Graphics g, int i, RectangleF r, Color c)
        {
            using (var pen = new Pen(c, Theme.Sf(1.7f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                float x = r.X, y = r.Y, w = r.Width, h = r.Height;
                switch (i)
                {
                    case 0: // overview: gauge
                        g.DrawArc(pen, x + 1, y + 2, w - 2, h - 2, 150, 240);
                        g.DrawLine(pen, x + w / 2, y + h / 2 + 1, x + w * 0.78f, y + h * 0.3f);
                        break;
                    case 1: // lighting: bulb with rays
                        g.DrawEllipse(pen, x + w * 0.28f, y + h * 0.2f, w * 0.44f, h * 0.44f);
                        g.DrawLine(pen, x + w * 0.4f, y + h * 0.82f, x + w * 0.6f, y + h * 0.82f);
                        g.DrawLine(pen, x + w * 0.5f, y, x + w * 0.5f, y + h * 0.08f);
                        g.DrawLine(pen, x + w * 0.08f, y + h * 0.42f, x + w * 0.16f, y + h * 0.42f);
                        g.DrawLine(pen, x + w * 0.84f, y + h * 0.42f, x + w * 0.92f, y + h * 0.42f);
                        break;
                    case 2: // fans
                        Theme.DrawFan(g, r, 15f, c, 4);
                        break;
                    case 3: // AI: sparkle
                        using (var p = new GraphicsPath())
                        {
                            float cx = x + w * 0.45f, cy = y + h * 0.55f, s = w * 0.42f;
                            p.AddBezier(cx, cy - s, cx + s * 0.15f, cy - s * 0.15f, cx + s * 0.15f, cy - s * 0.15f, cx + s, cy);
                            p.AddBezier(cx + s, cy, cx + s * 0.15f, cy + s * 0.15f, cx + s * 0.15f, cy + s * 0.15f, cx, cy + s);
                            p.AddBezier(cx, cy + s, cx - s * 0.15f, cy + s * 0.15f, cx - s * 0.15f, cy + s * 0.15f, cx - s, cy);
                            p.AddBezier(cx - s, cy, cx - s * 0.15f, cy - s * 0.15f, cx - s * 0.15f, cy - s * 0.15f, cx, cy - s);
                            g.DrawPath(pen, p);
                        }
                        g.DrawLine(pen, x + w * 0.86f, y + h * 0.05f, x + w * 0.86f, y + h * 0.3f);
                        g.DrawLine(pen, x + w * 0.74f, y + h * 0.17f, x + w * 0.98f, y + h * 0.17f);
                        break;
                    default: // settings: sliders
                        for (int k = 0; k < 3; k++)
                        {
                            float yy = y + h * (0.2f + 0.3f * k), kx = x + w * (k == 1 ? 0.65f : 0.32f);
                            g.DrawLine(pen, x + 1, yy, x + w - 1, yy);
                            using (var b = new SolidBrush(Theme.Bg)) g.FillEllipse(b, kx - 3.5f, yy - 3.5f, 7, 7);
                            g.DrawEllipse(pen, kx - 3.5f, yy - 3.5f, 7, 7);
                        }
                        break;
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = -1;
            for (int i = 0; i < Items.Count; i++) if (ItemRect(i).Contains(e.Location)) h = i;
            if (h != _hover) { _hover = h; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = -1; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            for (int i = 0; i < Items.Count; i++)
                if (ItemRect(i).Contains(e.Location) && i != _selected)
                {
                    _selected = i; Invalidate();
                    EventHandler h = SelectedIndexChanged; if (h != null) h(this, EventArgs.Empty);
                }
        }
    }

    /// <summary>Draws a row of LEDs with glow (used for live previews of effects and devices).</summary>
    internal static class LedPainter
    {
        public static void Strip(Graphics g, RectangleF r, Rgb[] leds, bool glow)
        {
            if (leds == null || leds.Length == 0)
            {
                Theme.FillRound(g, Theme.Track, r, r.Height / 2);
                return;
            }
            Theme.FillRound(g, Theme.Hex(0x07080B), r, r.Height / 2);
            int n = leds.Length;
            float step = r.Width / n, d = Math.Min(r.Height * 0.62f, step * 0.86f);
            for (int i = 0; i < n; i++)
            {
                Color c = leds[i].ToColor();
                float cx = r.X + step * (i + 0.5f), cy = r.Y + r.Height / 2;
                if (glow && leds[i].Luma > 0.03f)
                {
                    float gr = d * 1.9f;
                    using (var path = new GraphicsPath())
                    {
                        path.AddEllipse(cx - gr, cy - gr, gr * 2, gr * 2);
                        using (var pg = new PathGradientBrush(path) { CenterColor = Theme.Alpha(c, 110), SurroundColors = new[] { Theme.Alpha(c, 0) } })
                            g.FillEllipse(pg, cx - gr, cy - gr, gr * 2, gr * 2);
                    }
                }
                using (var b = new SolidBrush(c)) g.FillEllipse(b, cx - d / 2, cy - d / 2, d, d);
            }
        }
    }
}
