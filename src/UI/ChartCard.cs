using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace FanPilot.UI
{
    /// <summary>5-minute history: smooth area charts for CPU/GPU temperature and fan duty, with hover readout.</summary>
    internal sealed class ChartCard : CardControl
    {
        private const int Capacity = 300;
        private readonly List<float?[]> _samples = new List<float?[]>();
        private int _hoverX = -1;

        private readonly string[] Names = { "CPU", "GPU", L.T("Fans") };

        /// <summary>Legend names for the CPU / GPU lines (e.g. "CPU max" on multi-CPU systems).</summary>
        public void SetLabels(string cpu, string gpu)
        {
            if (Names[0] == cpu && Names[1] == gpu) return;
            Names[0] = cpu;
            Names[1] = gpu;
            Invalidate();
        }
        private static readonly Color[] Colors = { Theme.Cpu, Theme.Gpu, Theme.Fan };
        private static readonly string[] Units = { "°C", "°C", "%" };

        public void Add(float? cpuTemp, float? gpuTemp, float? fanDuty)
        {
            _samples.Add(new[] { cpuTemp, gpuTemp, fanDuty });
            if (_samples.Count > Capacity) _samples.RemoveAt(0);
            Invalidate();
        }

        private RectangleF Plot(Rectangle inner)
        {
            return new RectangleF(inner.X + Theme.Sf(28), inner.Y + Theme.Sf(34), inner.Width - Theme.Sf(30), inner.Height - Theme.Sf(54));
        }

        protected override void PaintCard(Graphics g, Rectangle inner)
        {
            Heading(g, L.T("Last 5 minutes"), Theme.Accent2, inner.X, inner.Y);

            // legend chips with live values (right aligned)
            float lx = inner.Right;
            for (int i = Names.Length - 1; i >= 0; i--)
            {
                float? v = Latest(i);
                string text = Names[i] + "  " + (v.HasValue ? v.Value.ToString("0") + Units[i] : "—");
                Size ts = Theme.Measure(text, Theme.Semi(8.5f));
                var chip = new RectangleF(lx - ts.Width - Theme.Sf(30), inner.Y - Theme.Sf(4), ts.Width + Theme.Sf(30), Theme.Sf(24));
                Theme.FillRound(g, Theme.Alpha(Colors[i], 28), chip, chip.Height / 2f);
                using (var b = new SolidBrush(Colors[i]))
                    g.FillEllipse(b, chip.X + Theme.Sf(10), chip.Y + chip.Height / 2f - Theme.Sf(4), Theme.Sf(8), Theme.Sf(8));
                Theme.Text(g, text, Theme.Semi(8.5f), Theme.Fore, new RectangleF(chip.X + Theme.Sf(23), chip.Y, ts.Width + 4, chip.Height), ContentAlignment.MiddleLeft);
                lx = chip.X - Theme.Sf(8);
            }

            RectangleF plot = Plot(inner);

            // grid
            using (var grid = new Pen(Theme.Alpha(Color.White, 14)) { DashStyle = DashStyle.Dot })
            {
                for (int v = 0; v <= 100; v += 25)
                {
                    float y = plot.Bottom - v / 100f * plot.Height;
                    g.DrawLine(grid, plot.Left, y, plot.Right, y);
                    Theme.Text(g, v.ToString(), Theme.Font(7.5f), Theme.ForeFaint,
                        new RectangleF(inner.X - Theme.Sf(4), y - Theme.Sf(8), Theme.Sf(26), Theme.Sf(16)), ContentAlignment.MiddleRight);
                }
            }
            for (int m = 5; m >= 0; m--)
            {
                float x = plot.Right - m / 5f * plot.Width;
                string label = m == 0 ? L.T("now") : L.F("−{0}m", m);
                Size ls = Theme.Measure(label, Theme.Font(7.5f));
                Theme.Text(g, label, Theme.Font(7.5f), Theme.ForeFaint, Math.Min(x - ls.Width / 2f, plot.Right - ls.Width), plot.Bottom + Theme.Sf(6));
            }

            if (_samples.Count < 2)
            {
                Theme.Text(g, L.T("Collecting data…"), Theme.Font(9f), Theme.ForeFaint, plot, ContentAlignment.MiddleCenter);
                return;
            }

            GraphicsState st = g.Save();
            g.SetClip(RectangleF.Inflate(plot, 0, Theme.Sf(3)));
            for (int s = 0; s < 3; s++) DrawSeries(g, plot, s);
            g.Restore(st);

            // hover readout
            if (_hoverX >= plot.Left && _hoverX <= plot.Right)
            {
                int idx = IndexAt(plot, _hoverX);
                if (idx >= 0 && idx < _samples.Count)
                {
                    float x = XOf(plot, idx);
                    using (var pen = new Pen(Theme.Alpha(Color.White, 60)))
                        g.DrawLine(pen, x, plot.Top, x, plot.Bottom);
                    var lines = new List<string>();
                    int secondsAgo = _samples.Count - 1 - idx;
                    lines.Add(secondsAgo == 0 ? L.T("now") : L.F("{0} ago", (secondsAgo / 60) + ":" + (secondsAgo % 60).ToString("00")));
                    for (int s = 0; s < 3; s++)
                    {
                        float? v = _samples[idx][s];
                        if (!v.HasValue) continue;
                        float y = YOf(plot, v.Value);
                        using (var b = new SolidBrush(Colors[s]))
                            g.FillEllipse(b, x - Theme.Sf(4), y - Theme.Sf(4), Theme.Sf(8), Theme.Sf(8));
                        using (var ring = new Pen(Theme.Card, Theme.Sf(2)))
                            g.DrawEllipse(ring, x - Theme.Sf(4), y - Theme.Sf(4), Theme.Sf(8), Theme.Sf(8));
                        lines.Add(Names[s] + "  " + v.Value.ToString("0") + Units[s]);
                    }
                    float tw = Theme.Sf(96), th = Theme.Sf(18) * lines.Count + Theme.Sf(12);
                    float tx = x + Theme.Sf(12) + tw > plot.Right ? x - Theme.Sf(12) - tw : x + Theme.Sf(12);
                    var tip = new RectangleF(tx, plot.Top + Theme.Sf(4), tw, th);
                    Theme.FillRound(g, Theme.Alpha(Theme.Bg, 235), tip, Theme.Sf(8));
                    Theme.StrokeRound(g, Theme.Border, tip, Theme.Sf(8), 1f);
                    for (int i = 0; i < lines.Count; i++)
                        Theme.Text(g, lines[i], i == 0 ? Theme.Font(8f) : Theme.Semi(8.5f), i == 0 ? Theme.ForeDim : Theme.Fore,
                            tip.X + Theme.Sf(10), tip.Y + Theme.Sf(6) + i * Theme.Sf(18));
                }
            }
        }

        private float? Latest(int s)
        {
            for (int i = _samples.Count - 1; i >= 0 && i >= _samples.Count - 3; i--)
                if (_samples[i][s].HasValue) return _samples[i][s];
            return null;
        }

        private static float XOf(RectangleF plot, int idx, int count)
        {
            return plot.Right - (count - 1 - idx) * (plot.Width / (Capacity - 1f));
        }
        private float XOf(RectangleF plot, int idx) { return XOf(plot, idx, _samples.Count); }
        private static float YOf(RectangleF plot, float v) { return plot.Bottom - Math.Max(0f, Math.Min(100f, v)) / 100f * plot.Height; }

        private int IndexAt(RectangleF plot, int x)
        {
            float step = plot.Width / (Capacity - 1f);
            int fromRight = (int)Math.Round((plot.Right - x) / step);
            return _samples.Count - 1 - fromRight;
        }

        private void DrawSeries(Graphics g, RectangleF plot, int s)
        {
            // build contiguous runs (gaps where a value is missing)
            var run = new List<PointF>();
            for (int i = 0; i <= _samples.Count; i++)
            {
                float? v = i < _samples.Count ? _samples[i][s] : null;
                if (v.HasValue) { run.Add(new PointF(XOf(plot, i), YOf(plot, v.Value))); continue; }
                if (run.Count >= 2) DrawRun(g, plot, run, Colors[s], s == 2);
                run.Clear();
            }
        }

        private static void DrawRun(Graphics g, RectangleF plot, List<PointF> pts, Color c, bool dashed)
        {
            PointF[] arr = pts.ToArray();
            using (var area = new GraphicsPath())
            {
                area.AddCurve(arr, 0.4f);
                area.AddLine(arr[arr.Length - 1].X, arr[arr.Length - 1].Y, arr[arr.Length - 1].X, plot.Bottom);
                area.AddLine(arr[arr.Length - 1].X, plot.Bottom, arr[0].X, plot.Bottom);
                area.CloseFigure();
                using (var lg = new LinearGradientBrush(new RectangleF(plot.X, plot.Y - 1, plot.Width, plot.Height + 2), Theme.Alpha(c, dashed ? 40 : 70), Theme.Alpha(c, 0), LinearGradientMode.Vertical))
                    g.FillPath(lg, area);
            }
            using (var pen = new Pen(c, Theme.Sf(2.2f)) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                if (dashed) pen.DashPattern = new[] { 3f, 2f };
                g.DrawCurve(pen, arr, 0.4f);
            }
            // live dot at the end
            PointF last = arr[arr.Length - 1];
            using (var glow = new SolidBrush(Theme.Alpha(c, 60)))
                g.FillEllipse(glow, last.X - Theme.Sf(6), last.Y - Theme.Sf(6), Theme.Sf(12), Theme.Sf(12));
            using (var b = new SolidBrush(c))
                g.FillEllipse(b, last.X - Theme.Sf(3), last.Y - Theme.Sf(3), Theme.Sf(6), Theme.Sf(6));
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); _hoverX = e.X; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hoverX = -1; Invalidate(); }
    }
}
