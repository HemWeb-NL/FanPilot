using System;
using System.Globalization;

namespace FanPilot.Lighting
{
    /// <summary>8-bit RGB color with the helpers the effects need.</summary>
    public struct Rgb : IEquatable<Rgb>
    {
        public byte R, G, B;

        public Rgb(byte r, byte g, byte b) { R = r; G = g; B = b; }
        public Rgb(int r, int g, int b) { R = Clamp(r); G = Clamp(g); B = Clamp(b); }

        public static readonly Rgb Black = new Rgb(0, 0, 0);
        public static readonly Rgb White = new Rgb(255, 255, 255);

        public static byte Clamp(int v) { return (byte)(v < 0 ? 0 : (v > 255 ? 255 : v)); }
        public static byte Clamp(float v) { return (byte)(v < 0f ? 0 : (v > 255f ? 255 : (int)(v + 0.5f))); }

        /// <summary>h in degrees (any value, wraps), s and v in 0..1.</summary>
        public static Rgb FromHsv(float h, float s, float v)
        {
            h = ((h % 360f) + 360f) % 360f;
            s = Math.Max(0f, Math.Min(1f, s));
            v = Math.Max(0f, Math.Min(1f, v));
            float c = v * s, x = c * (1f - Math.Abs((h / 60f) % 2f - 1f)), m = v - c;
            float r, g, b;
            if (h < 60) { r = c; g = x; b = 0; }
            else if (h < 120) { r = x; g = c; b = 0; }
            else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; }
            else if (h < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            return new Rgb(Clamp((r + m) * 255f), Clamp((g + m) * 255f), Clamp((b + m) * 255f));
        }

        public void ToHsv(out float h, out float s, out float v)
        {
            float r = R / 255f, g = G / 255f, b = B / 255f;
            float max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            h = 0f;
            if (d > 1e-5f)
            {
                if (max == r) h = 60f * (((g - b) / d) % 6f);
                else if (max == g) h = 60f * ((b - r) / d + 2f);
                else h = 60f * ((r - g) / d + 4f);
            }
            if (h < 0) h += 360f;
            s = max <= 0f ? 0f : d / max;
            v = max;
        }

        public static Rgb Lerp(Rgb a, Rgb b, float t)
        {
            t = t < 0f ? 0f : (t > 1f ? 1f : t);
            return new Rgb(Clamp(a.R + (b.R - a.R) * t), Clamp(a.G + (b.G - a.G) * t), Clamp(a.B + (b.B - a.B) * t));
        }

        public Rgb Scale(float k)
        {
            if (k >= 0.999f && k <= 1.001f) return this;
            if (k <= 0f) return Black;
            return new Rgb(Clamp(R * k), Clamp(G * k), Clamp(B * k));
        }

        /// <summary>Additive mix, saturating at white.</summary>
        public static Rgb Add(Rgb a, Rgb b) { return new Rgb(a.R + b.R, a.G + b.G, a.B + b.B); }

        public static Rgb Max(Rgb a, Rgb b) { return new Rgb(Math.Max(a.R, b.R), Math.Max(a.G, b.G), Math.Max(a.B, b.B)); }

        public float Luma { get { return (0.2126f * R + 0.7152f * G + 0.0722f * B) / 255f; } }

        public string ToHex() { return "#" + R.ToString("X2") + G.ToString("X2") + B.ToString("X2"); }

        public static Rgb Parse(string hex, Rgb fallback)
        {
            Rgb c;
            return TryParse(hex, out c) ? c : fallback;
        }

        public static bool TryParse(string hex, out Rgb c)
        {
            c = Black;
            if (string.IsNullOrWhiteSpace(hex)) return false;
            string h = hex.Trim().TrimStart('#');
            if (h.Length == 3) h = new string(new[] { h[0], h[0], h[1], h[1], h[2], h[2] });
            int v;
            if (h.Length != 6 || !int.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return false;
            c = new Rgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
            return true;
        }

        public System.Drawing.Color ToColor() { return System.Drawing.Color.FromArgb(R, G, B); }
        public static Rgb FromColor(System.Drawing.Color c) { return new Rgb(c.R, c.G, c.B); }

        public bool Equals(Rgb o) { return R == o.R && G == o.G && B == o.B; }
        public override bool Equals(object obj) { return obj is Rgb && Equals((Rgb)obj); }
        public override int GetHashCode() { return (R << 16) | (G << 8) | B; }
        public override string ToString() { return ToHex(); }
    }
}
