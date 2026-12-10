using System;
using System.Collections.Generic;
using System.Linq;

namespace FanPilot.Lighting
{
    public enum EffectCategory { Basic, Animated, Nature, Party, Reactive, Audio, Screen }

    /// <summary>What drives a reactive effect or the reactive modifier.</summary>
    public enum ReactSource { None, HottestTemp, CpuTemp, GpuTemp, CpuLoad, GpuLoad, FanSpeed, AudioLevel, AudioBass }

    /// <summary>How the reactive modifier changes any effect.</summary>
    public enum ReactMode { Tint, Brightness, Speed, HueShift }

    public enum EffectDirection { Forward, Reverse, CenterOut, Inward }

    /// <summary>
    /// User settings for one effect on one target. Plain public fields so it serializes into settings.xml.
    /// Colors are hex strings ("#FF8800"); effects that use a palette take the whole list.
    /// </summary>
    public class EffectSettings
    {
        public string EffectId = "rainbow";
        public List<string> Colors = new List<string>();
        public int Speed = 50;          // 0..100
        public int Brightness = 100;    // 0..100
        public int Size = 50;           // 0..100: width of waves, tails, dots …
        public int Density = 50;        // 0..100: how many sparks/drops/comets
        public EffectDirection Direction = EffectDirection.Forward;

        // Reactive modifier: lets any effect respond to temperatures, load, fans or sound.
        public ReactSource React = ReactSource.None;
        public ReactMode ReactMode = ReactMode.Tint;
        public string ReactColor = "#FF2A2A";
        public int ReactFrom = 45;      // value (°C or %) where the reaction starts
        public int ReactTo = 85;        // value where it is at full strength
        public int ReactStrength = 80;  // 0..100

        public EffectSettings Clone()
        {
            var c = (EffectSettings)MemberwiseClone();
            c.Colors = new List<string>(Colors ?? new List<string>());
            return c;
        }

        public Rgb Color(int i, Rgb fallback)
        {
            if (Colors == null || Colors.Count == 0) return fallback;
            return Rgb.Parse(Colors[((i % Colors.Count) + Colors.Count) % Colors.Count], fallback);
        }

        public Rgb[] Palette(Rgb[] fallback)
        {
            var list = new List<Rgb>();
            if (Colors != null)
                foreach (string h in Colors) { Rgb c; if (Rgb.TryParse(h, out c)) list.Add(c); }
            return list.Count > 0 ? list.ToArray() : fallback;
        }
    }

    /// <summary>Per-frame inputs shared by all effects.</summary>
    public sealed class EffectFrame
    {
        public double Time;          // seconds since engine start (wall clock)
        public float Dt;             // seconds since previous frame
        public float CpuTemp, GpuTemp, HottestTemp;   // °C (0 when unknown)
        public float CpuLoad, GpuLoad;                // %
        public float FanRpm, FanDuty;                 // average of controlled fans
        public float AudioLevel, AudioBass;           // 0..1
        public float[] AudioBands = new float[16];    // 0..1, low → high
        public bool AudioBeat;
        public Rgb[] ScreenEdge = new Rgb[0];         // screen border colors, clockwise from top-left
    }

    /// <summary>
    /// Running state of one effect on one strip of LEDs (phase, particles, heat …).
    /// Effects are stateless definitions; everything that changes over time lives here.
    /// </summary>
    public sealed class EffectState
    {
        public double Phase;              // advances by dt × speed (× reactive speed boost)
        public float[] Buffer;            // scratch per-LED values (heat, trails …)
        public Rgb[] Trail;               // per-LED colors that fade out
        public readonly Random Rng;
        public readonly List<float[]> Particles = new List<float[]>();
        public float Smoothed;            // smoothed input value
        public double LastEvent;

        public EffectState(int seed) { Rng = new Random(seed); }

        public float[] Buf(int n) { if (Buffer == null || Buffer.Length != n) Buffer = new float[n]; return Buffer; }
        public Rgb[] Trails(int n) { if (Trail == null || Trail.Length != n) Trail = new Rgb[n]; return Trail; }
    }

    public delegate void EffectRender(EffectSettings s, EffectFrame f, EffectState st, Rgb[] leds);

    /// <summary>Definition of one effect: metadata for the UI plus its render function.</summary>
    public sealed class EffectInfo
    {
        public string Id, Name, Description;
        public EffectCategory Category;
        public string[] DefaultColors;
        public bool UsesColors = true, UsesSpeed = true, UsesSize, UsesDensity, UsesDirection;
        public bool NeedsAudio, NeedsScreen;
        public ReactSource DrivenBy = ReactSource.None;  // for effects that are themselves a meter
        public EffectRender Render;

        public EffectSettings CreateDefault()
        {
            return new EffectSettings { EffectId = Id, Colors = new List<string>(DefaultColors ?? new string[0]) };
        }
    }

    /// <summary>The effect catalog. Every effect renders a strip of LEDs given a position 0..1 per LED.</summary>
    public static class Effects
    {
        public static readonly Rgb[] Rainbow = Hues(12);
        public static readonly Dictionary<string, string[]> Palettes = new Dictionary<string, string[]>
        {
            { L.N("Rainbow"),   new[] { "#FF0000", "#FF8000", "#FFFF00", "#00FF00", "#00FFFF", "#0040FF", "#8000FF", "#FF00C0" } },
            { L.N("Ocean"),     new[] { "#001A4D", "#0050C8", "#00A0E0", "#40E0D0", "#E0FFFF" } },
            { L.N("Forest"),    new[] { "#0B3D0B", "#1E7B1E", "#4CBB17", "#9ACD32", "#2E8B57" } },
            { L.N("Lava"),      new[] { "#200000", "#8B0000", "#FF2400", "#FF8C00", "#FFD700" } },
            { L.N("Aurora"),    new[] { "#00FF9C", "#00C2FF", "#7A00FF", "#00FF6A", "#003BFF" } },
            { L.N("Sunset"),    new[] { "#2D0A4E", "#B2266E", "#FF5E3A", "#FFB347", "#FFE29A" } },
            { L.N("Ice"),       new[] { "#FFFFFF", "#BDEBFF", "#5CC8FF", "#1E6BFF", "#0A1F66" } },
            { L.N("Neon"),      new[] { "#FF00FF", "#00FFFF", "#39FF14", "#FF3131", "#FFF01F" } },
            { L.N("Cyberpunk"), new[] { "#FF2A6D", "#05D9E8", "#D1F7FF", "#7A04EB", "#FF00A0" } },
            { L.N("Pastel"),    new[] { "#FFB3BA", "#FFDFBA", "#FFFFBA", "#BAFFC9", "#BAE1FF", "#E0BBFF" } },
            { L.N("Fire"),      new[] { "#000000", "#7F0000", "#FF3000", "#FF9A00", "#FFF2A0" } },
            { L.N("Galaxy"),    new[] { "#0B0033", "#370666", "#B21F66", "#FE346E", "#FFFFFF" } },
            { L.N("Mono White"),new[] { "#FFFFFF" } }
        };

        private static readonly List<EffectInfo> _all = new List<EffectInfo>();
        public static IReadOnlyList<EffectInfo> All { get { return _all; } }

        public static EffectInfo Get(string id)
        {
            foreach (EffectInfo e in _all) if (e.Id == id) return e;
            return _all[0];
        }

        static Effects()
        {
            // ---------------------------------------------------------------- basic
            Add("off", L.N("Off"), EffectCategory.Basic, L.N("All LEDs dark."), new string[0], (s, f, st, l) => Fill(l, Rgb.Black), colors: false, speed: false);
            Add("static", L.N("Static"), EffectCategory.Basic, L.N("One solid color."), new[] { "#5B8CFF" }, (s, f, st, l) => Fill(l, s.Color(0, Rgb.White)), speed: false);
            Add("gradient", L.N("Gradient"), EffectCategory.Basic, L.N("A fixed blend of your colors along the strip."), new[] { "#5B8CFF", "#8B5CF6", "#FF5C7A" },
                (s, f, st, l) => { Rgb[] p = s.Palette(Rainbow); for (int i = 0; i < l.Length; i++) l[i] = Sample(p, Pos(i, l.Length, s), false); }, speed: false, direction: true);
            Add("breathing", L.N("Breathing"), EffectCategory.Basic, L.N("Slowly fades in and out, stepping through your colors."), new[] { "#5B8CFF", "#8B5CF6" },
                (s, f, st, l) =>
                {
                    double cyc = st.Phase * 0.5;
                    int idx = (int)Math.Floor(cyc);
                    float k = (float)(0.5 - 0.5 * Math.Cos((cyc - idx) * 2 * Math.PI));
                    Fill(l, s.Color(idx, Rgb.White).Scale(0.04f + 0.96f * k * k));
                });
            Add("pulse", L.N("Pulse"), EffectCategory.Basic, L.N("Quick flash that fades out, like a heartbeat monitor."), new[] { "#FF2A6D" },
                (s, f, st, l) =>
                {
                    double c = st.Phase * 0.8; int idx = (int)Math.Floor(c);
                    float t = (float)(c - idx);
                    Fill(l, s.Color(idx, Rgb.White).Scale((float)Math.Exp(-t * 6)));
                });
            Add("heartbeat", L.N("Heartbeat"), EffectCategory.Basic, L.N("Lub-dub double pulse."), new[] { "#FF1744" },
                (s, f, st, l) =>
                {
                    float t = (float)((st.Phase * 0.6) % 1.0);
                    float a = (float)(Math.Exp(-Math.Pow((t - 0.10) * 22, 2)) + 0.7 * Math.Exp(-Math.Pow((t - 0.28) * 22, 2)));
                    Fill(l, s.Color(0, Rgb.White).Scale(0.05f + 0.95f * Math.Min(1f, a)));
                });
            Add("strobe", L.N("Strobe"), EffectCategory.Basic, L.N("Hard flashing through your colors."), new[] { "#FFFFFF" },
                (s, f, st, l) =>
                {
                    double c = st.Phase * 3; int idx = (int)Math.Floor(c);
                    Fill(l, (c - idx) < 0.25 ? s.Color(idx, Rgb.White) : Rgb.Black);
                });
            Add("colorcycle", L.N("Color Cycle"), EffectCategory.Basic, L.N("Every LED slowly cycles through all colors together."), new string[0],
                (s, f, st, l) => Fill(l, Rgb.FromHsv((float)(st.Phase * 40), 1f, 1f)), colors: false);

            // ---------------------------------------------------------------- animated
            Add("rainbow", L.N("Rainbow Wave"), EffectCategory.Animated, L.N("A flowing rainbow along every strip."), new string[0],
                (s, f, st, l) =>
                {
                    float width = 0.25f + 1.75f * s.Size / 100f;
                    for (int i = 0; i < l.Length; i++) l[i] = Rgb.FromHsv((float)((Pos(i, l.Length, s) / width - st.Phase * 0.35) * 360), 1f, 1f);
                }, colors: false, size: true, direction: true);
            Add("gradientshift", L.N("Gradient Flow"), EffectCategory.Animated, L.N("Your colors blend and flow along the strip."), new[] { "#FF2A6D", "#05D9E8", "#7A04EB" },
                (s, f, st, l) =>
                {
                    Rgb[] p = s.Palette(Rainbow); float width = 0.3f + 1.7f * s.Size / 100f;
                    for (int i = 0; i < l.Length; i++) l[i] = Sample(p, (float)(Pos(i, l.Length, s) / width - st.Phase * 0.2), true);
                }, size: true, direction: true);
            Add("wave", L.N("Wave"), EffectCategory.Animated, L.N("A bright band of color rolls over a darker background."), new[] { "#00C2FF", "#001133" },
                (s, f, st, l) =>
                {
                    Rgb a = s.Color(0, Rgb.White), b = s.Color(1, Rgb.Black); float width = 0.15f + 0.85f * s.Size / 100f;
                    for (int i = 0; i < l.Length; i++)
                    {
                        float k = (float)(0.5 + 0.5 * Math.Sin((Pos(i, l.Length, s) / width - st.Phase * 0.5) * 2 * Math.PI));
                        l[i] = Rgb.Lerp(b, a, k * k);
                    }
                }, size: true, direction: true);
            Add("comet", L.N("Comet"), EffectCategory.Animated, L.N("A bright head with a fading tail races along."), new[] { "#FFFFFF", "#000000" },
                (s, f, st, l) =>
                {
                    Rgb head = s.Color(0, Rgb.White), bg = s.Color(1, Rgb.Black);
                    float tail = 0.05f + 0.6f * s.Size / 100f, x = (float)Frac(st.Phase * 0.4);
                    for (int i = 0; i < l.Length; i++)
                    {
                        float d = (float)Frac(x - Pos(i, l.Length, s) + 1.0);
                        float k = d < tail ? 1f - d / tail : 0f;
                        l[i] = Rgb.Lerp(bg, head, k * k);
                    }
                }, size: true, direction: true);
            Add("meteors", L.N("Meteor Shower"), EffectCategory.Animated, L.N("Several shooting stars with glowing trails."), new[] { "#9AD8FF", "#FFFFFF" },
                (s, f, st, l) =>
                {
                    Rgb[] trail = st.Trails(l.Length);
                    for (int i = 0; i < trail.Length; i++) trail[i] = trail[i].Scale((float)Math.Pow(0.06 + 0.5 * s.Size / 100f, f.Dt * 4));
                    float rate = 0.4f + 3f * s.Density / 100f;
                    if (st.Rng.NextDouble() < rate * f.Dt) st.Particles.Add(new float[] { 0f, 0.4f + (float)st.Rng.NextDouble() * 0.8f, st.Rng.Next(8) });
                    StepParticles(st, f, s, l.Length, (p, idx) => trail[idx] = Rgb.Max(trail[idx], s.Color((int)p[2], Rgb.White)));
                    Array.Copy(trail, l, l.Length);
                }, size: true, density: true, direction: true);
            Add("chase", L.N("Marquee"), EffectCategory.Animated, L.N("Theater-style dashes chase each other."), new[] { "#FFB300", "#200A00" },
                (s, f, st, l) =>
                {
                    Rgb a = s.Color(0, Rgb.White), b = s.Color(1, Rgb.Black); int period = 2 + (int)(s.Size / 12f);
                    int offset = (int)Math.Floor(st.Phase * 6);
                    for (int i = 0; i < l.Length; i++) l[i] = ((Idx(i, l.Length, s) + offset) % period) < Math.Max(1, period / 2) ? a : b;
                }, size: true, direction: true);
            Add("scanner", L.N("Scanner"), EffectCategory.Animated, L.N("A light sweeps back and forth, sci-fi style."), new[] { "#FF0000", "#000000" },
                (s, f, st, l) =>
                {
                    Rgb a = s.Color(0, Rgb.White), b = s.Color(1, Rgb.Black); float w = 0.04f + 0.3f * s.Size / 100f;
                    float x = (float)(0.5 - 0.5 * Math.Cos(st.Phase * 1.2));
                    for (int i = 0; i < l.Length; i++)
                    {
                        float d = Math.Abs(Pos(i, l.Length, s) - x);
                        l[i] = Rgb.Lerp(b, a, Math.Max(0f, 1f - d / w));
                    }
                }, size: true);
            Add("wipe", L.N("Color Wipe"), EffectCategory.Animated, L.N("Each color wipes over the previous one."), new[] { "#FF2A6D", "#05D9E8", "#FFE29A" },
                (s, f, st, l) =>
                {
                    double c = st.Phase * 0.4; int idx = (int)Math.Floor(c); float x = (float)(c - idx);
                    Rgb cur = s.Color(idx, Rgb.White), prev = s.Color(idx - 1, Rgb.Black);
                    for (int i = 0; i < l.Length; i++) l[i] = Pos(i, l.Length, s) <= x ? cur : prev;
                }, direction: true);
            Add("dualwave", L.N("Dual Wave"), EffectCategory.Animated, L.N("Two colors flow in opposite directions and mix."), new[] { "#00FFFF", "#FF00FF" },
                (s, f, st, l) =>
                {
                    Rgb a = s.Color(0, Rgb.White), b = s.Color(1, Rgb.White); float w = 0.2f + 0.8f * s.Size / 100f;
                    for (int i = 0; i < l.Length; i++)
                    {
                        float x = Pos(i, l.Length, s);
                        float ka = (float)(0.5 + 0.5 * Math.Sin((x / w - st.Phase * 0.4) * 2 * Math.PI));
                        float kb = (float)(0.5 + 0.5 * Math.Sin((x / w + st.Phase * 0.33) * 2 * Math.PI));
                        l[i] = Rgb.Add(a.Scale(ka * ka), b.Scale(kb * kb));
                    }
                }, size: true);
            Add("plasma", L.N("Plasma"), EffectCategory.Animated, L.N("Liquid, ever-changing color blobs."), new[] { "#FF00FF", "#00FFFF", "#FFFF00", "#7A00FF" },
                (s, f, st, l) =>
                {
                    Rgb[] p = s.Palette(Rainbow); float w = 0.5f + 3f * s.Size / 100f;
                    for (int i = 0; i < l.Length; i++)
                    {
                        float x = Pos(i, l.Length, s) * 6.2832f / w; double t = st.Phase * 0.6;
                        double v = Math.Sin(x + t) + Math.Sin(x * 2.3 - t * 1.3) + Math.Sin(x * 0.7 + t * 0.7);
                        l[i] = Sample(p, (float)(v / 6 + 0.5 + t * 0.05), true);
                    }
                }, size: true);

            // ---------------------------------------------------------------- nature
            Add("fire", L.N("Fire"), EffectCategory.Nature, L.N("Flickering flames rising from the start of the strip."), new string[0],
                (s, f, st, l) => Fire(s, f, st, l, s.Palette(Hex(Palettes["Fire"]))), size: true, density: true, direction: true);
            Add("candle", L.N("Candle"), EffectCategory.Nature, L.N("A warm, gently flickering candle glow."), new[] { "#FF8C1A" },
                (s, f, st, l) =>
                {
                    Rgb c = s.Color(0, new Rgb(255, 140, 26));
                    for (int i = 0; i < l.Length; i++)
                    {
                        double n = Noise(i * 0.7 + st.Phase * 3.1) * 0.6 + Noise(i * 1.3 + st.Phase * 7.7) * 0.4;
                        l[i] = c.Scale((float)(0.45 + 0.55 * n));
                    }
                });
            Add("lava", L.N("Lava Lamp"), EffectCategory.Nature, L.N("Slow, glowing blobs drifting through warm colors."), Palettes["Lava"],
                (s, f, st, l) =>
                {
                    Rgb[] p = s.Palette(Hex(Palettes["Lava"])); float w = 0.5f + 2.5f * s.Size / 100f;
                    for (int i = 0; i < l.Length; i++)
                    {
                        double n = Noise(Pos(i, l.Length, s) * 4 / w + st.Phase * 0.25) * 0.65 + Noise(Pos(i, l.Length, s) * 9 / w - st.Phase * 0.18 + 40) * 0.35;
                        l[i] = Sample(p, (float)n, false);
                    }
                }, size: true);
            Add("ocean", L.N("Ocean"), EffectCategory.Nature, L.N("Rolling waves in deep blues and turquoise."), Palettes["Ocean"],
                (s, f, st, l) =>
                {
                    Rgb[] p = s.Palette(Hex(Palettes["Ocean"])); float w = 0.4f + 2f * s.Size / 100f;
                    for (int i = 0; i < l.Length; i++)
                    {
                        float x = Pos(i, l.Length, s) / w;
                        double v = 0.5 + 0.3 * Math.Sin((x - st.Phase * 0.18) * 6.28) + 0.2 * Math.Sin((x * 2.7 + st.Phase * 0.11) * 6.28);
                        double foam = Math.Pow(Math.Max(0, Noise(x * 5 + st.Phase * 0.9) - 0.72) / 0.28, 2);
                        l[i] = Rgb.Lerp(Sample(p, (float)(v * 0.8), false), Rgb.White, (float)foam * 0.7f);
                    }
                }, size: true, direction: true);
            Add("aurora", L.N("Aurora"), EffectCategory.Nature, L.N("Northern lights: shimmering green, teal and violet curtains."), Palettes["Aurora"],
                (s, f, st, l) =>
                {
                    Rgb[] p = s.Palette(Hex(Palettes["Aurora"])); float w = 0.5f + 2f * s.Size / 100f;
                    for (int i = 0; i < l.Length; i++)
                    {
                        float x = Pos(i, l.Length, s) / w;
                        double hue = Noise(x * 2 + st.Phase * 0.15), bright = Noise(x * 6 - st.Phase * 0.5 + 100);
                        l[i] = Sample(p, (float)hue, true).Scale((float)(0.15 + 0.85 * Math.Pow(bright, 1.6)));
                    }
                }, size: true);
            Add("rain", L.N("Rain"), EffectCategory.Nature, L.N("Drops fall along the strip and fade away."), new[] { "#4FC3F7", "#000814" },
                (s, f, st, l) => Drops(s, f, st, l, false), size: true, density: true, direction: true);
            Add("storm", L.N("Thunderstorm"), EffectCategory.Nature, L.N("Dark sky with sudden lightning flashes."), new[] { "#FFFFFF", "#05051A" },
                (s, f, st, l) =>
                {
                    Rgb flash = s.Color(0, Rgb.White), sky = s.Color(1, new Rgb(5, 5, 26));
                    float rate = 0.05f + 0.6f * s.Density / 100f;
                    if (f.Time - st.LastEvent > 0.15 && st.Rng.NextDouble() < rate * f.Dt) { st.LastEvent = f.Time; st.Smoothed = 1f; }
                    st.Smoothed *= (float)Math.Pow(0.002, f.Dt);
                    float flick = st.Smoothed * (float)(0.6 + 0.4 * st.Rng.NextDouble());
                    for (int i = 0; i < l.Length; i++) l[i] = Rgb.Lerp(sky, flash, flick);
                }, density: true);
            Add("twinkle", L.N("Starry Night"), EffectCategory.Nature, L.N("Stars softly twinkle on a night sky."), new[] { "#FFFFFF", "#9AD8FF", "#000010" },
                (s, f, st, l) =>
                {
                    Rgb bg = s.Color(2, Rgb.Black); float[] b = st.Buf(l.Length);
                    float rate = 0.2f + 6f * s.Density / 100f;
                    for (int i = 0; i < l.Length; i++)
                    {
                        if (b[i] <= 0f && st.Rng.NextDouble() < rate * f.Dt / Math.Max(1, l.Length) * 8) b[i] = 0.001f;
                        if (b[i] > 0f) { b[i] += f.Dt * 0.8f; if (b[i] >= 2f) b[i] = 0f; }
                        float k = b[i] > 0f ? (float)Math.Sin(b[i] * Math.PI / 2) : 0f;
                        l[i] = Rgb.Lerp(bg, s.Color(i, Rgb.White), k);
                    }
                }, density: true);
            Add("sunset", L.N("Sunset"), EffectCategory.Nature, L.N("A slowly drifting warm sky gradient."), Palettes["Sunset"],
                (s, f, st, l) =>
                {
                    Rgb[] p = s.Palette(Hex(Palettes["Sunset"]));
                    for (int i = 0; i < l.Length; i++) l[i] = Sample(p, Pos(i, l.Length, s) * 0.8f + (float)(0.1 * Math.Sin(st.Phase * 0.15)), false);
                }, direction: true);

            // ---------------------------------------------------------------- party
            Add("sparkle", L.N("Sparkle"), EffectCategory.Party, L.N("Random white sparks over your base color."), new[] { "#7A04EB", "#FFFFFF" },
                (s, f, st, l) =>
                {
                    Rgb bg = s.Color(0, Rgb.Black), spark = s.Color(1, Rgb.White); float[] b = st.Buf(l.Length);
                    float rate = 1f + 30f * s.Density / 100f;
                    for (int i = 0; i < l.Length; i++)
                    {
                        b[i] *= (float)Math.Pow(0.0005, f.Dt);
                        if (st.Rng.NextDouble() < rate * f.Dt / Math.Max(1, l.Length) * 4) b[i] = 1f;
                        l[i] = Rgb.Lerp(bg, spark, b[i]);
                    }
                }, density: true);
            Add("confetti", L.N("Confetti"), EffectCategory.Party, L.N("Random colorful dots pop up and fade."), Palettes["Neon"],
                (s, f, st, l) =>
                {
                    Rgb[] trail = st.Trails(l.Length); Rgb[] p = s.Palette(Rainbow);
                    float rate = 2f + 40f * s.Density / 100f;
                    for (int i = 0; i < l.Length; i++)
                    {
                        trail[i] = trail[i].Scale((float)Math.Pow(0.02, f.Dt));
                        if (st.Rng.NextDouble() < rate * f.Dt / Math.Max(1, l.Length) * 3) trail[i] = p[st.Rng.Next(p.Length)];
                    }
                    Array.Copy(trail, l, l.Length);
                }, density: true);
            Add("police", L.N("Police Lights"), EffectCategory.Party, L.N("Alternating red and blue emergency flashes."), new[] { "#FF0000", "#0033FF" },
                (s, f, st, l) =>
                {
                    double c = st.Phase * 2; int phase = (int)Math.Floor(c) % 2; float t = (float)Frac(c);
                    bool on = t < 0.12 || (t > 0.24 && t < 0.36);
                    for (int i = 0; i < l.Length; i++)
                    {
                        bool firstHalf = Pos(i, l.Length, s) < 0.5f;
                        l[i] = on && (firstHalf == (phase == 0)) ? s.Color(phase, Rgb.White) : Rgb.Black;
                    }
                });
            Add("matrix", L.N("Digital Rain"), EffectCategory.Party, L.N("Green code rain, like a certain movie."), new[] { "#39FF14", "#000000" },
                (s, f, st, l) => Drops(s, f, st, l, true), size: true, density: true, direction: true);
            Add("galaxy", L.N("Galaxy"), EffectCategory.Party, L.N("Swirling nebula colors with twinkling stars."), Palettes["Galaxy"],
                (s, f, st, l) =>
                {
                    Rgb[] p = s.Palette(Hex(Palettes["Galaxy"])); float[] b = st.Buf(l.Length);
                    for (int i = 0; i < l.Length; i++)
                    {
                        double n = Noise(Pos(i, l.Length, s) * 3 + st.Phase * 0.12);
                        Rgb c = Sample(p, (float)(n * 0.85), false);
                        b[i] *= (float)Math.Pow(0.01, f.Dt);
                        if (st.Rng.NextDouble() < f.Dt * 0.6) b[i] = 1f;
                        l[i] = Rgb.Lerp(c, Rgb.White, b[i] * 0.8f);
                    }
                });

            // ---------------------------------------------------------------- reactive (driven by the PC itself)
            Add("temperature", L.N("Temperature"), EffectCategory.Reactive, L.N("Color shows the hottest CPU/GPU temperature: cool blue → green → red."), new[] { "#0050FF", "#00FF60", "#FFC000", "#FF0000" },
                (s, f, st, l) =>
                {
                    st.Smoothed += (Norm(f.HottestTemp, s.ReactFrom, s.ReactTo) - st.Smoothed) * Math.Min(1f, f.Dt * 2);
                    Fill(l, Sample(s.Palette(Hex(new[] { "#0050FF", "#00FF60", "#FFC000", "#FF0000" })), st.Smoothed, false));
                }, speed: false, drivenBy: ReactSource.HottestTemp);
            Add("cpumeter", L.N("CPU Load Meter"), EffectCategory.Reactive, L.N("The strip fills up with CPU load."), new[] { "#00FF60", "#FFC000", "#FF0000", "#101010" },
                (s, f, st, l) => Meter(s, f, st, l, f.CpuLoad / 100f), speed: false, direction: true, drivenBy: ReactSource.CpuLoad);
            Add("gpumeter", L.N("GPU Load Meter"), EffectCategory.Reactive, L.N("The strip fills up with GPU load."), new[] { "#00C2FF", "#B000FF", "#FF0040", "#101010" },
                (s, f, st, l) => Meter(s, f, st, l, f.GpuLoad / 100f), speed: false, direction: true, drivenBy: ReactSource.GpuLoad);
            Add("fanspin", L.N("Fan Spin"), EffectCategory.Reactive, L.N("A spinning pattern whose speed follows your real fan speed."), new[] { "#5B8CFF", "#000000" },
                (s, f, st, l) =>
                {
                    Rgb a = s.Color(0, Rgb.White), b = s.Color(1, Rgb.Black); int blades = 2 + (int)(s.Density / 25f);
                    for (int i = 0; i < l.Length; i++)
                    {
                        float k = (float)(0.5 + 0.5 * Math.Cos((Pos(i, l.Length, s) * blades - st.Phase) * 2 * Math.PI));
                        l[i] = Rgb.Lerp(b, a, (float)Math.Pow(k, 3));
                    }
                }, speed: false, density: true, direction: true, drivenBy: ReactSource.FanSpeed);

            // ---------------------------------------------------------------- audio
            Add("audiospectrum", L.N("Audio Spectrum"), EffectCategory.Audio, L.N("A live spectrum analyzer of whatever is playing."), new[] { "#00FF9C", "#00C2FF", "#B000FF", "#FF0040" },
                (s, f, st, l) =>
                {
                    Rgb[] p = s.Palette(Rainbow); float[] sm = st.Buf(l.Length);
                    for (int i = 0; i < l.Length; i++)
                    {
                        float x = Pos(i, l.Length, s), bandF = x * (f.AudioBands.Length - 1);
                        int b0 = (int)bandF; int b1 = Math.Min(f.AudioBands.Length - 1, b0 + 1);
                        float v = f.AudioBands[b0] + (f.AudioBands[b1] - f.AudioBands[b0]) * (bandF - b0);
                        sm[i] = v > sm[i] ? v : sm[i] + (v - sm[i]) * Math.Min(1f, f.Dt * 6);
                        l[i] = Sample(p, x, false).Scale(Math.Min(1f, sm[i] * 1.2f));
                    }
                }, speed: false, direction: true, audio: true);
            Add("audiopulse", L.N("Beat Pulse"), EffectCategory.Audio, L.N("Flashes on the beat; color follows the bass."), new[] { "#FF2A6D", "#05D9E8", "#7A04EB" },
                (s, f, st, l) =>
                {
                    if (f.AudioBeat) { st.Smoothed = 1f; st.LastEvent = f.Time; st.Phase += 1; }
                    st.Smoothed = Math.Max(f.AudioLevel * 0.6f, st.Smoothed * (float)Math.Pow(0.02, f.Dt));
                    Fill(l, s.Color((int)st.Phase, Rgb.White).Scale(0.05f + 0.95f * st.Smoothed));
                }, speed: false, audio: true);
            Add("audiovu", L.N("VU Meter"), EffectCategory.Audio, L.N("Classic level meter from the center outward."), new[] { "#00FF60", "#FFE000", "#FF0000", "#050505" },
                (s, f, st, l) =>
                {
                    st.Smoothed = f.AudioLevel > st.Smoothed ? f.AudioLevel : st.Smoothed + (f.AudioLevel - st.Smoothed) * Math.Min(1f, f.Dt * 5);
                    var copy = s.Clone(); copy.Direction = EffectDirection.CenterOut;
                    Meter(copy, f, st, l, Math.Min(1f, st.Smoothed * 1.3f));
                }, speed: false, audio: true);

            // ---------------------------------------------------------------- screen
            Add("ambient", L.N("Screen Ambient"), EffectCategory.Screen, L.N("Mirrors the colors at the edges of your screen, like Ambilight."), new string[0],
                (s, f, st, l) =>
                {
                    if (f.ScreenEdge.Length == 0) { Fill(l, Rgb.Black); return; }
                    Rgb[] prev = st.Trails(l.Length);
                    for (int i = 0; i < l.Length; i++)
                    {
                        Rgb target = f.ScreenEdge[Math.Min(f.ScreenEdge.Length - 1, (int)(Pos(i, l.Length, s) * f.ScreenEdge.Length))];
                        prev[i] = Rgb.Lerp(prev[i], target, Math.Min(1f, f.Dt * 8));
                        l[i] = prev[i];
                    }
                }, colors: false, speed: false, direction: true, screen: true);
        }

        // ================================================================ helpers

        private static void Add(string id, string name, EffectCategory cat, string desc, string[] defaults, EffectRender render,
                                bool colors = true, bool speed = true, bool size = false, bool density = false,
                                bool direction = false, bool audio = false, bool screen = false, ReactSource drivenBy = ReactSource.None)
        {
            _all.Add(new EffectInfo
            {
                Id = id, Name = name, Category = cat, Description = desc, DefaultColors = defaults, Render = render,
                UsesColors = colors, UsesSpeed = speed, UsesSize = size, UsesDensity = density,
                UsesDirection = direction, NeedsAudio = audio, NeedsScreen = screen, DrivenBy = drivenBy
            });
        }

        /// <summary>LED position 0..1 along the strip, honoring the direction setting.</summary>
        public static float Pos(int i, int n, EffectSettings s)
        {
            float x = n <= 1 ? 0.5f : i / (float)(n - 1);
            switch (s.Direction)
            {
                case EffectDirection.Reverse: return 1f - x;
                case EffectDirection.CenterOut: return Math.Abs(x - 0.5f) * 2f;
                case EffectDirection.Inward: return 1f - Math.Abs(x - 0.5f) * 2f;
                default: return x;
            }
        }

        private static int Idx(int i, int n, EffectSettings s)
        {
            return s.Direction == EffectDirection.Reverse ? n - 1 - i : i;
        }

        private static void Fill(Rgb[] l, Rgb c) { for (int i = 0; i < l.Length; i++) l[i] = c; }
        private static double Frac(double v) { return v - Math.Floor(v); }

        public static float Norm(float v, float from, float to)
        {
            if (to <= from) to = from + 1;
            return Math.Max(0f, Math.Min(1f, (v - from) / (to - from)));
        }

        /// <summary>Sample a palette at t (0..1); wrap = cyclic.</summary>
        public static Rgb Sample(Rgb[] p, float t, bool wrap)
        {
            if (p == null || p.Length == 0) return Rgb.Black;
            if (p.Length == 1) return p[0];
            if (wrap)
            {
                t = (float)Frac(t);
                float x = t * p.Length; int a = (int)x % p.Length, b = (a + 1) % p.Length;
                return Rgb.Lerp(p[a], p[b], x - (int)x);
            }
            t = Math.Max(0f, Math.Min(1f, t));
            float y = t * (p.Length - 1); int i0 = Math.Min(p.Length - 2, (int)y);
            return Rgb.Lerp(p[i0], p[i0 + 1], y - i0);
        }

        public static Rgb[] Hex(string[] hex)
        {
            var r = new Rgb[hex.Length];
            for (int i = 0; i < hex.Length; i++) r[i] = Rgb.Parse(hex[i], Rgb.White);
            return r;
        }

        private static Rgb[] Hues(int n)
        {
            var r = new Rgb[n];
            for (int i = 0; i < n; i++) r[i] = Rgb.FromHsv(i * 360f / n, 1f, 1f);
            return r;
        }

        /// <summary>Smooth 1D value noise in 0..1.</summary>
        public static double Noise(double x)
        {
            double i = Math.Floor(x), fr = x - i;
            double a = Hash(i), b = Hash(i + 1);
            double u = fr * fr * (3 - 2 * fr);
            return a + (b - a) * u;
        }

        private static double Hash(double n)
        {
            double v = Math.Sin(n * 127.1 + 311.7) * 43758.5453;
            return v - Math.Floor(v);
        }

        private static void Meter(EffectSettings s, EffectFrame f, EffectState st, Rgb[] l, float target)
        {
            st.Smoothed += (Math.Max(0f, Math.Min(1f, target)) - st.Smoothed) * Math.Min(1f, f.Dt * 4);
            Rgb[] p = s.Palette(Hex(new[] { "#00FF60", "#FFC000", "#FF0000", "#101010" }));
            Rgb bg = p.Length >= 4 ? p[p.Length - 1] : Rgb.Black;
            Rgb[] grad = p.Length >= 4 ? p.Take(p.Length - 1).ToArray() : p;
            for (int i = 0; i < l.Length; i++)
            {
                float x = Pos(i, l.Length, s);
                float fill = Math.Max(0f, Math.Min(1f, (st.Smoothed - x) * l.Length));
                l[i] = Rgb.Lerp(bg, Sample(grad, x, false), fill);
            }
        }

        private static void StepParticles(EffectState st, EffectFrame f, EffectSettings s, int n, Action<float[], int> paint)
        {
            for (int k = st.Particles.Count - 1; k >= 0; k--)
            {
                float[] p = st.Particles[k];
                p[0] += p[1] * f.Dt * (float)(0.3 + 1.7 * s.Speed / 100.0);
                if (p[0] > 1.05f) { st.Particles.RemoveAt(k); continue; }
                float x = s.Direction == EffectDirection.Reverse ? 1f - p[0] : p[0];
                int idx = (int)Math.Round(x * (n - 1));
                if (idx >= 0 && idx < n) paint(p, idx);
            }
            if (st.Particles.Count > 64) st.Particles.RemoveRange(0, st.Particles.Count - 64);
        }

        private static void Drops(EffectSettings s, EffectFrame f, EffectState st, Rgb[] l, bool matrix)
        {
            Rgb drop = s.Color(0, Rgb.White), bg = s.Color(1, Rgb.Black);
            Rgb[] trail = st.Trails(l.Length);
            float fade = (float)Math.Pow(matrix ? 0.08 + 0.4 * s.Size / 100f : 0.01 + 0.2 * s.Size / 100f, f.Dt * 4);
            for (int i = 0; i < trail.Length; i++) trail[i] = trail[i].Scale(fade);
            float rate = 0.5f + 6f * s.Density / 100f;
            if (st.Rng.NextDouble() < rate * f.Dt) st.Particles.Add(new float[] { 0f, 0.6f + (float)st.Rng.NextDouble() * 0.9f, 0 });
            StepParticles(st, f, s, l.Length, (p, idx) => trail[idx] = matrix ? Rgb.White : drop);
            for (int i = 0; i < l.Length; i++)
            {
                Rgb t = trail[i];
                Rgb tinted = matrix && t.Luma > 0.9f ? Rgb.Lerp(drop, Rgb.White, 0.6f) : (matrix ? drop.Scale(t.Luma) : t);
                l[i] = Rgb.Max(bg, tinted);
            }
        }

        private static void Fire(EffectSettings s, EffectFrame f, EffectState st, Rgb[] l, Rgb[] pal)
        {
            int n = l.Length; float[] heat = st.Buf(n);
            float cooling = 0.15f + 0.6f * (1f - s.Size / 100f), sparking = 0.3f + 0.6f * s.Density / 100f;
            float steps = Math.Max(1f, f.Dt * 30f * (float)(0.3 + 1.7 * s.Speed / 100.0));
            for (int step = 0; step < (int)steps; step++)
            {
                for (int i = 0; i < n; i++) heat[i] = Math.Max(0f, heat[i] - (float)st.Rng.NextDouble() * cooling * 0.25f);
                for (int i = n - 1; i >= 2; i--) heat[i] = (heat[i - 1] + heat[i - 2] * 2f) / 3f;
                if (n > 1 && st.Rng.NextDouble() < sparking)
                {
                    int y = st.Rng.Next(Math.Max(1, Math.Min(4, n)));
                    heat[y] = Math.Min(1f, heat[y] + 0.4f + (float)st.Rng.NextDouble() * 0.6f);
                }
                if (n == 1) heat[0] = (float)(0.55 + 0.45 * Noise(f.Time * 6));
            }
            for (int i = 0; i < n; i++) l[s.Direction == EffectDirection.Reverse ? n - 1 - i : i] = Sample(pal, heat[i], false);
        }
    }
}
