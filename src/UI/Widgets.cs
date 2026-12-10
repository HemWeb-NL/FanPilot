using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace FanPilot.UI
{
    /// <summary>Double-buffered, owner-drawn control that paints a rounded card.</summary>
    internal abstract class CardControl : Control
    {
        protected CardControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Theme.Bg;
            ForeColor = Theme.Fore;
        }

        protected float Radius { get { return Theme.Sf(16); } }
        protected int Pad { get { return Theme.S(18); } }

        protected RectangleF CardRect { get { return new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Theme.Bg);
            RectangleF r = CardRect;
            using (var lg = new LinearGradientBrush(r, Theme.CardHi, Theme.Card, LinearGradientMode.Vertical))
                Theme.FillRound(g, lg, r, Radius);
            Theme.StrokeRound(g, Theme.Border, r, Radius, 1f);
            PaintCard(g, Rectangle.Inflate(ClientRectangle, -Pad, -Pad));
        }

        protected abstract void PaintCard(Graphics g, Rectangle inner);

        /// <summary>Small uppercase heading with a colored dot.</summary>
        protected static void Heading(Graphics g, string text, Color dot, int x, int y)
        {
            float d = Theme.Sf(8);
            using (var b = new SolidBrush(dot))
                g.FillEllipse(b, x, y + Theme.Sf(5), d, d);
            Theme.Text(g, L.Upper(text), Theme.Semi(8.5f), Theme.ForeDim, x + d + Theme.Sf(8), y);
        }
    }

    /// <summary>Rounded "pill" button with hover / press states.</summary>
    internal sealed class PillButton : Control
    {
        private bool _hover, _down;
        public bool Primary { get; set; }
        public Color AccentColor { get; set; }

        public PillButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
            Cursor = Cursors.Hand;
            AccentColor = Theme.Accent;
            Font = Theme.Semi(9.5f);
        }

        public void SizeToText()
        {
            Size t = Theme.Measure(Text, Font);
            Size = new Size(t.Width + Theme.S(36), Theme.S(38));
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            var r = new RectangleF(1, 1, Width - 3, Height - 3);
            float radius = r.Height / 2f;
            if (Primary)
            {
                Color a = _down ? Theme.Blend(AccentColor, Color.Black, 0.2f) : _hover ? Theme.Blend(AccentColor, Color.White, 0.12f) : AccentColor;
                using (var lg = new LinearGradientBrush(r, a, Theme.Blend(a, Theme.Accent2, 0.55f), LinearGradientMode.Horizontal))
                    Theme.FillRound(g, lg, r, radius);
                Theme.Text(g, Text, Font, Color.White, r, ContentAlignment.MiddleCenter);
            }
            else
            {
                Color fill = _down ? Theme.Track : _hover ? Theme.CardHi : Theme.Card;
                Theme.FillRound(g, fill, r, radius);
                Theme.StrokeRound(g, _hover ? Theme.Alpha(Theme.Accent, 140) : Theme.Border, r, radius, 1f);
                Theme.Text(g, Text, Font, Theme.Fore, r, ContentAlignment.MiddleCenter);
            }
        }
    }

    /// <summary>iOS/Fluent-style segmented control.</summary>
    internal sealed class SegmentedControl : Control
    {
        private readonly List<string> _items = new List<string>();
        private int _selected;
        private int _hover = -1;
        private float _anim; // animated x of the highlight (segment index)

        public event EventHandler SelectedIndexChanged;

        public SegmentedControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
            Font = Theme.Semi(9f);
            Cursor = Cursors.Hand;
        }

        public void SetItems(params string[] items) { _items.Clear(); _items.AddRange(items); Invalidate(); }

        public int SelectedIndex
        {
            get { return _selected; }
            set { if (value == _selected) return; _selected = value; Invalidate(); }
        }

        /// <summary>Advance highlight animation; returns true while moving.</summary>
        public bool Animate(float dt)
        {
            float diff = _selected - _anim;
            if (Math.Abs(diff) < 0.001f) { _anim = _selected; return false; }
            _anim += diff * Math.Min(1f, dt * 14f);
            Invalidate();
            return true;
        }

        private RectangleF Segment(float i)
        {
            float w = (Width - Theme.Sf(8)) / Math.Max(1, _items.Count);
            return new RectangleF(Theme.Sf(4) + i * w, Theme.Sf(4), w, Height - Theme.Sf(8) - 1);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = HitTest(e.X);
            if (h != _hover) { _hover = h; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            int h = HitTest(e.X);
            if (h < 0 || h == _selected || !Enabled) return;
            _selected = h;
            Invalidate();
            EventHandler handler = SelectedIndexChanged;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        private int HitTest(int x)
        {
            for (int i = 0; i < _items.Count; i++)
                if (Segment(i).Contains(x, Height / 2f)) return i;
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Theme.FillRound(g, Theme.Card, r, r.Height / 2f);
            Theme.StrokeRound(g, Theme.Border, r, r.Height / 2f, 1f);
            if (_items.Count == 0) return;

            RectangleF hl = Segment(_anim);
            using (var lg = new LinearGradientBrush(hl, Theme.Accent, Theme.Blend(Theme.Accent, Theme.Accent2, 0.6f), LinearGradientMode.Horizontal))
                Theme.FillRound(g, lg, hl, hl.Height / 2f);

            for (int i = 0; i < _items.Count; i++)
            {
                RectangleF s = Segment(i);
                bool sel = i == _selected;
                if (!sel && i == _hover)
                    Theme.FillRound(g, Theme.Alpha(Color.White, 12), s, s.Height / 2f);
                Theme.Text(g, _items[i], Font, sel ? Color.White : (i == _hover ? Theme.Fore : Theme.ForeDim), s, ContentAlignment.MiddleCenter);
            }
        }
    }

    /// <summary>Dark, rounded renderer for context menus (tray menu, role picker).</summary>
    internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColors()) { RoundedEdges = true; }

        public static void Apply(ContextMenuStrip m)
        {
            m.Renderer = new DarkMenuRenderer();
            m.BackColor = Theme.Card;
            m.ForeColor = Theme.Fore;
            m.Font = Theme.Font(9.5f);
            m.Padding = new Padding(Theme.S(4), Theme.S(6), Theme.S(4), Theme.S(6));
            m.ShowImageMargin = false;
            m.ShowCheckMargin = true;
            // menus are standard ToolStrips, so they can mirror for Arabic (10 Dec 2026)
            m.RightToLeft = L.IsRtl ? RightToLeft.Yes : RightToLeft.No;
        }

        public static void StyleItems(ToolStripItemCollection items)
        {
            foreach (ToolStripItem i in items)
            {
                i.ForeColor = Theme.Fore;
                if (!(i is ToolStripSeparator)) i.Padding = new Padding(0, Theme.S(3), 0, Theme.S(3));
                var mi = i as ToolStripMenuItem;
                if (mi != null && mi.DropDown != null)
                {
                    mi.DropDown.BackColor = Theme.Card;
                    StyleItems(mi.DropDownItems);
                }
            }
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            e.Graphics.Clear(Theme.Card);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using (var pen = new Pen(Theme.Border))
                e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            Graphics g = e.Graphics;
            Theme.Prepare(g);
            var r = new RectangleF(Theme.Sf(4), 1, e.Item.Width - Theme.Sf(8), e.Item.Height - 2);
            Theme.FillRound(g, Theme.Alpha(Theme.Accent, 46), r, Theme.Sf(6));
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = !e.Item.Enabled ? Theme.ForeDim : (e.Item.Selected ? Color.White : Theme.Fore);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.Prepare(g);
            Rectangle r = e.ImageRectangle;
            float d = Theme.Sf(8);
            using (var b = new SolidBrush(Theme.Accent))
                g.FillEllipse(b, r.X + r.Width / 2f - d / 2f, r.Y + r.Height / 2f - d / 2f, d, d);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (var pen = new Pen(Theme.Border))
                e.Graphics.DrawLine(pen, Theme.S(10), y, e.Item.Width - Theme.S(10), y);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Theme.ForeDim;
            base.OnRenderArrow(e);
        }

        private sealed class DarkColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Theme.Card; } }
            public override Color MenuBorder { get { return Theme.Border; } }
            public override Color MenuItemBorder { get { return Color.Transparent; } }
            public override Color MenuItemSelected { get { return Theme.Alpha(Theme.Accent, 46); } }
            public override Color ImageMarginGradientBegin { get { return Theme.Card; } }
            public override Color ImageMarginGradientMiddle { get { return Theme.Card; } }
            public override Color ImageMarginGradientEnd { get { return Theme.Card; } }
            public override Color SeparatorDark { get { return Theme.Border; } }
            public override Color SeparatorLight { get { return Theme.Border; } }
            public override Color CheckBackground { get { return Color.Transparent; } }
            public override Color CheckSelectedBackground { get { return Color.Transparent; } }
            public override Color CheckPressedBackground { get { return Color.Transparent; } }
        }
    }

    /// <summary>Dark dialog with pill buttons, replacing the classic MessageBox.</summary>
    internal sealed class ModernDialog : Form
    {
        public int Result = -1;

        private ModernDialog(string title, string body, string[] buttons, int primary, Icon icon)
        {
            Text = title;
            Icon = icon;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = icon != null;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Bg;
            ForeColor = Theme.Fore;
            AutoScaleMode = AutoScaleMode.None;
            TopMost = true;
            DoubleBuffered = true;

            int w = Theme.S(500), pad = Theme.S(28);
            Font titleFont = Theme.Semi(15f), bodyFont = Theme.Font(10f);
            Size bodySize = TextRenderer.MeasureText(body, bodyFont, new Size(w - pad * 2, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | (L.IsRtl ? TextFormatFlags.RightToLeft : TextFormatFlags.Default));
            int top = pad + Theme.S(36) + Theme.S(12);
            int buttonsY = top + bodySize.Height + Theme.S(24);
            ClientSize = new Size(w, buttonsY + Theme.S(38) + pad);

            Paint += delegate(object s, PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Theme.Prepare(g);
                var badge = new RectangleF(pad, pad, Theme.Sf(36), Theme.Sf(36));
                using (var lg = new LinearGradientBrush(badge, Theme.Accent, Theme.Accent2, LinearGradientMode.ForwardDiagonal))
                    Theme.FillRound(g, lg, badge, Theme.Sf(10));
                Theme.DrawFan(g, RectangleF.Inflate(badge, -Theme.Sf(7), -Theme.Sf(7)), 15f, Color.White, 4);
                Theme.Text(g, title, titleFont, Theme.Fore, new RectangleF(pad + Theme.Sf(48), pad, w - pad * 2 - Theme.Sf(48), Theme.Sf(36)), ContentAlignment.MiddleLeft);
                Theme.TextWrap(g, body, bodyFont, Theme.ForeDim, new RectangleF(pad, top, w - pad * 2, bodySize.Height + 4));
            };

            int x = w - pad;
            for (int i = buttons.Length - 1; i >= 0; i--)
            {
                var b = new PillButton { Text = buttons[i], Primary = i == primary };
                b.SizeToText();
                x -= b.Width;
                b.Location = new Point(x, buttonsY);
                x -= Theme.S(10);
                int index = i;
                b.Click += delegate { Result = index; Close(); };
                Controls.Add(b);
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyDarkTitleBar(Handle);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Result = -1; Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        /// <summary>Shows the dialog; returns the index of the clicked button, or -1 if closed.</summary>
        public static int Show(string title, string body, string[] buttons, int primary, Icon icon = null)
        {
            using (var d = new ModernDialog(title, body, buttons, primary, icon))
            {
                d.ShowDialog();
                return d.Result;
            }
        }
    }
}
