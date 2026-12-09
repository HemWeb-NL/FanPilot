using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace FanPilot.Lighting
{
    /// <summary>
    /// Samples the colors along the edges of the primary screen (for the Ambilight-style effect).
    /// The screen is shrunk by the graphics hardware to 48×27 pixels, about 15 times a second;
    /// nothing is saved or sent anywhere. Only runs while an effect needs it.
    /// </summary>
    internal sealed class ScreenSampler
    {
        private const int W = 48, H = 27;
        private Thread _thread;
        private volatile bool _run;
        private Rgb[] _edge = new Rgb[0];
        private readonly object _gate = new object();

        public bool Running { get { return _run; } }

        public void Start()
        {
            if (_run) return;
            _run = true;
            _thread = new Thread(Loop) { IsBackground = true, Name = "FanPilot screen sampler", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }

        public void Stop()
        {
            _run = false;
            lock (_gate) _edge = new Rgb[0];
        }

        /// <summary>Edge colors clockwise from the top-left corner.</summary>
        public Rgb[] Edge() { lock (_gate) return _edge; }

        private void Loop()
        {
            while (_run)
            {
                try
                {
                    Rgb[] e = Sample();
                    if (e != null) lock (_gate) _edge = e;
                }
                catch (Exception ex)
                {
                    Log.Write("Screen sampling failed: " + ex.Message);
                    Thread.Sleep(2000);
                }
                Thread.Sleep(66);
            }
        }

        private static Rgb[] Sample()
        {
            int sw = GetSystemMetrics(0), sh = GetSystemMetrics(1); // primary screen
            IntPtr screen = GetDC(IntPtr.Zero);
            IntPtr mem = CreateCompatibleDC(screen);
            var bmi = new BITMAPINFO();
            bmi.biSize = Marshal.SizeOf(typeof(BITMAPINFO));
            bmi.biWidth = W; bmi.biHeight = -H; bmi.biPlanes = 1; bmi.biBitCount = 32;
            IntPtr bits;
            IntPtr dib = CreateDIBSection(mem, ref bmi, 0, out bits, IntPtr.Zero, 0);
            IntPtr old = SelectObject(mem, dib);
            try
            {
                SetStretchBltMode(mem, 4); // HALFTONE: proper averaging instead of picking single pixels
                SetBrushOrgEx(mem, 0, 0, IntPtr.Zero);
                if (!StretchBlt(mem, 0, 0, W, H, screen, 0, 0, sw, sh, 0x00CC0020)) return null;
                var px = new int[W * H];
                Marshal.Copy(bits, px, 0, px.Length);

                // walk the border clockwise; average the outer two rows/columns for stability
                var edge = new Rgb[2 * W + 2 * H];
                int k = 0;
                for (int x = 0; x < W; x++) edge[k++] = Avg(px, x, 0, x, 1);
                for (int y = 0; y < H; y++) edge[k++] = Avg(px, W - 1, y, W - 2, y);
                for (int x = W - 1; x >= 0; x--) edge[k++] = Avg(px, x, H - 1, x, H - 2);
                for (int y = H - 1; y >= 0; y--) edge[k++] = Avg(px, 0, y, 1, y);
                return edge;
            }
            finally
            {
                SelectObject(mem, old);
                DeleteObject(dib);
                DeleteDC(mem);
                ReleaseDC(IntPtr.Zero, screen);
            }
        }

        private static Rgb Avg(int[] px, int x1, int y1, int x2, int y2)
        {
            int a = px[y1 * W + x1], b = px[y2 * W + x2];
            return new Rgb((((a >> 16) & 255) + ((b >> 16) & 255)) / 2, (((a >> 8) & 255) + ((b >> 8) & 255)) / 2, ((a & 255) + (b & 255)) / 2);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
            public int bmiColors;
        }

        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr pt);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, uint rop);
    }
}
