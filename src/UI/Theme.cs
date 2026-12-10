using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FanPilot.UI
{
    /// <summary>Colors, fonts and drawing helpers for FanPilot's dark, custom-drawn UI.</summary>
    internal static class Theme
    {
        public static readonly Color Bg = Hex(0x0C0E13);
        public static readonly Color Card = Hex(0x151922);
        public static readonly Color CardHi = Hex(0x1B202B);
        public static readonly Color Border = Hex(0x232937);
        public static readonly Color Track = Hex(0x252C3A);
        public static readonly Color Fore = Hex(0xEEF1F6);
        public static readonly Color ForeDim = Hex(0x8C95A8);
        public static readonly Color ForeFaint = Hex(0x596276);

        public static readonly Color Accent = Hex(0x5B8CFF);
        public static readonly Color Accent2 = Hex(0x8B5CF6);
        public static readonly Color Cpu = Hex(0xFF8A4C);
        public static readonly Color Gpu = Hex(0x34D399);
        public static readonly Color Fan = Hex(0x5B8CFF);
        public static readonly Color Silence = Hex(0x22D3EE);
        public static readonly Color Perf = Hex(0xFF5C7A);
        public static readonly Color Good = Hex(0x34D399);
        public static readonly Color Warn = Hex(0xFBBF24);
        public static readonly Color Danger = Hex(0xF43F5E);

        /// <summary>UI scale factor (1.0 at 96 DPI).</summary>
        public static float Scale = 1f;

        public static void Init()
        {
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                    Scale = Math.Max(1f, g.DpiX / 96f);
            }
            catch { Scale = 1f; }
        }

        public static int S(float v) { return (int)Math.Round(v * Scale); }
        public static float Sf(float v) { return v * Scale; }

        // ------------------------------------------------------------ fonts

        private static readonly Dictionary<string, Font> Fonts = new Dictionary<string, Font>();
        private static string _family;
        private static string _familySemibold;

        private static void ResolveFamilies()
        {
            if (_family != null) return;
            var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var ifc = new InstalledFontCollection())
                    foreach (FontFamily f in ifc.Families) installed.Add(f.Name);
            }
            catch { }
            _family = installed.Contains("Segoe UI Variable Text") ? "Segoe UI Variable Text"
                    : installed.Contains("Segoe UI") ? "Segoe UI"
                    : installed.Contains("Inter") ? "Inter" : FontFamily.GenericSansSerif.Name;
            _familySemibold = installed.Contains("Segoe UI Variable Display Semib") ? "Segoe UI Variable Display Semib"
                    : installed.Contains("Segoe UI Semibold") ? "Segoe UI Semibold"
                    : installed.Contains("Inter SemiBold") ? "Inter SemiBold" : _family;

            // Scripts Segoe UI doesn't cover get the matching Windows UI font, so custom-drawn text never shows
            // empty boxes (10 Dec 2026). Without a semibold face, Semi() falls back to the bold style.
            string[] script = ScriptFonts(L.Code);
            if (script != null)
                foreach (string candidate in script)
                {
                    string[] pair = candidate.Split('|');
                    if (!installed.Contains(pair[0])) continue;
                    _family = pair[0];
                    _familySemibold = pair.Length > 1 && installed.Contains(pair[1]) ? pair[1] : pair[0];
                    break;
                }
        }

        /// <summary>Preferred "regular|semibold" font families for a UI language, best first; null = Segoe UI is fine.</summary>
        private static string[] ScriptFonts(string code)
        {
            switch (code)
            {
                case "ja": return new[] { "Yu Gothic UI|Yu Gothic UI Semibold", "Meiryo UI", "MS UI Gothic" };
                case "ko": return new[] { "Malgun Gothic", "Gulim" };
                case "zh-Hans": return new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimSun" };
                case "zh-Hant": return new[] { "Microsoft JhengHei UI", "Microsoft JhengHei", "PMingLiU" };
                case "th": return new[] { "Leelawadee UI|Leelawadee UI Semilight", "Leelawadee", "Tahoma" };
                case "hi": return new[] { "Nirmala UI", "Mangal" };
                // Segoe UI has Arabic; the Variable version doesn't
                case "ar": return new[] { "Segoe UI|Segoe UI Semibold", "Tahoma" };
                default: return null;
            }
        }

        /// <summary>Called after the UI language changed: the next Font()/Semi() call picks the fonts again.
        /// Fonts already handed out stay alive, because controls may still hold them.</summary>
        public static void ResetFonts()
        {
            Fonts.Clear();
            _family = null;
            _familySemibold = null;
        }

        /// <summary>Right-to-left reading order for Arabic text drawn by the custom controls.</summary>
        private static TextFormatFlags Rtl { get { return L.IsRtl ? TextFormatFlags.RightToLeft : TextFormatFlags.Default; } }

        /// <summary>Regular font, size in points.</summary>
        public static Font Font(float pt) { return Get(false, pt, FontStyle.Regular); }
        /// <summary>Semibold font, size in points.</summary>
        public static Font Semi(float pt) { return Get(true, pt, _familySemibold == _family ? FontStyle.Bold : FontStyle.Regular); }
        public static Font Bold(float pt) { return Get(false, pt, FontStyle.Bold); }

        private static Font Get(bool semibold, float pt, FontStyle style)
        {
            ResolveFamilies();
            string fam = semibold ? _familySemibold : _family;
            string key = fam + "|" + pt + "|" + style;
            Font f;
            if (!Fonts.TryGetValue(key, out f))
            {
                f = new Font(fam, pt, style, GraphicsUnit.Point);
                Fonts[key] = f;
            }
            return f;
        }

        // ------------------------------------------------------------ colors

        public static Color Hex(int rgb) { return Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF); }
        public static Color Alpha(Color c, int a) { return Color.FromArgb(Math.Max(0, Math.Min(255, a)), c.R, c.G, c.B); }

        public static Color Blend(Color a, Color b, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb(
                (int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        /// <summary>Green → amber → red as a temperature approaches its critical point.</summary>
        public static Color TempColor(float temp, float critical)
        {
            float warmFrom = critical - 25f, hotFrom = critical - 8f;
            if (temp <= warmFrom) return Good;
            if (temp <= hotFrom) return Blend(Good, Warn, (temp - warmFrom) / (hotFrom - warmFrom));
            return Blend(Warn, Danger, (temp - hotFrom) / 8f);
        }

        // ------------------------------------------------------------ drawing helpers

        public static void Prepare(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void FillRound(Graphics g, Color c, RectangleF r, float radius)
        {
            using (var b = new SolidBrush(c))
            using (GraphicsPath p = Round(r, radius))
                g.FillPath(b, p);
        }

        public static void FillRound(Graphics g, Brush b, RectangleF r, float radius)
        {
            using (GraphicsPath p = Round(r, radius))
                g.FillPath(b, p);
        }

        public static void StrokeRound(Graphics g, Color c, RectangleF r, float radius, float width)
        {
            using (var pen = new Pen(c, width))
            using (GraphicsPath p = Round(r, radius))
                g.DrawPath(pen, p);
        }

        public static void Text(Graphics g, string s, Font f, Color c, float x, float y)
        {
            TextRenderer.DrawText(g, s ?? "", f, new Point((int)x, (int)y), c, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | Rtl);
        }

        public static void Text(Graphics g, string s, Font f, Color c, RectangleF r, ContentAlignment align, bool ellipsis = true)
        {
            TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | Rtl;
            if (ellipsis) flags |= TextFormatFlags.EndEllipsis;
            switch (align)
            {
                case ContentAlignment.MiddleLeft: flags |= TextFormatFlags.VerticalCenter | TextFormatFlags.Left; break;
                case ContentAlignment.MiddleCenter: flags |= TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter; break;
                case ContentAlignment.MiddleRight: flags |= TextFormatFlags.VerticalCenter | TextFormatFlags.Right; break;
                case ContentAlignment.TopRight: flags |= TextFormatFlags.Top | TextFormatFlags.Right; break;
                case ContentAlignment.TopCenter: flags |= TextFormatFlags.Top | TextFormatFlags.HorizontalCenter; break;
                case ContentAlignment.BottomLeft: flags |= TextFormatFlags.Bottom | TextFormatFlags.Left; break;
                case ContentAlignment.BottomRight: flags |= TextFormatFlags.Bottom | TextFormatFlags.Right; break;
                default: flags |= TextFormatFlags.Top | TextFormatFlags.Left; break;
            }
            TextRenderer.DrawText(g, s ?? "", f, Rectangle.Round(r), c, flags);
        }

        public static void TextWrap(Graphics g, string s, Font f, Color c, RectangleF r)
        {
            TextRenderer.DrawText(g, s ?? "", f, Rectangle.Round(r), c,
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.Left | TextFormatFlags.Top | Rtl);
        }

        public static Size Measure(string s, Font f)
        {
            return TextRenderer.MeasureText(s ?? "", f, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | Rtl);
        }

        /// <summary>Soft drop shadow under a rounded rectangle.</summary>
        public static void Shadow(Graphics g, RectangleF r, float radius, int strength)
        {
            for (int i = 1; i <= 4; i++)
            {
                RectangleF rr = RectangleF.Inflate(r, i * Scale, i * Scale);
                rr.Offset(0, i * 0.8f * Scale);
                using (var pen = new Pen(Color.FromArgb(Math.Max(0, strength - i * (strength / 4)), 0, 0, 0), 1.6f * Scale))
                using (GraphicsPath p = Round(rr, radius + i * Scale))
                    g.DrawPath(pen, p);
            }
        }

        /// <summary>Stylized fan: hub + rounded blades, rotated by <paramref name="angle"/> degrees.</summary>
        public static void DrawFan(Graphics g, RectangleF r, float angle, Color color, int blades = 5)
        {
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, rad = Math.Min(r.Width, r.Height) / 2f;
            GraphicsState st = g.Save();
            g.TranslateTransform(cx, cy);
            g.RotateTransform(angle);
            using (var b = new SolidBrush(color))
            {
                for (int i = 0; i < blades; i++)
                {
                    using (var p = new GraphicsPath())
                    {
                        // curved blade
                        p.AddBezier(0, -rad * 0.22f, rad * 0.55f, -rad * 0.55f, rad * 0.62f, -rad * 0.95f, rad * 0.08f, -rad * 0.98f);
                        p.AddBezier(rad * 0.08f, -rad * 0.98f, -rad * 0.25f, -rad * 0.8f, -rad * 0.2f, -rad * 0.4f, 0, -rad * 0.22f);
                        p.CloseFigure();
                        g.FillPath(b, p);
                    }
                    g.RotateTransform(360f / blades);
                }
            }
            g.Restore(st);
            using (var hub = new SolidBrush(Blend(color, Color.White, 0.25f)))
                g.FillEllipse(hub, cx - rad * 0.24f, cy - rad * 0.24f, rad * 0.48f, rad * 0.48f);
            using (var dot = new SolidBrush(Card))
                g.FillEllipse(dot, cx - rad * 0.09f, cy - rad * 0.09f, rad * 0.18f, rad * 0.18f);
        }

        // ------------------------------------------------------------ window chrome

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// <summary>Dark title bar + rounded corners on Windows 10 (20H1+) / 11. No-op elsewhere.</summary>
        public static void ApplyDarkTitleBar(IntPtr hwnd)
        {
            try
            {
                int on = 1;
                if (DwmSetWindowAttribute(hwnd, 20, ref on, 4) != 0) DwmSetWindowAttribute(hwnd, 19, ref on, 4);
                int round = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(hwnd, 33, ref round, 4);
                int caption = 0x00130E0C; // COLORREF (BGR) of Theme.Bg, Windows 11 only
                DwmSetWindowAttribute(hwnd, 35, ref caption, 4);
            }
            catch { /* not on Windows / older build */ }
        }
    }
}
