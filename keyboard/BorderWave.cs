using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TwinDesk
{
    // Four non-overlapping strips. Only the top and bottom strips own corners.
    internal sealed class BorderWave : IDisposable
    {
        readonly Timer timer = new Timer { Interval = 34 };
        readonly Stopwatch clock = new Stopwatch();
        readonly Strip[] strips = new Strip[4];
        Pattern pattern;
        int anchor, last;
        bool disposed;
        long lastMove;
        public void Wake()
        {
            if(!clock.IsRunning||disposed)return;
            lastMove=clock.ElapsedMilliseconds;
            if(!timer.Enabled)timer.Start();
        }

        public BorderWave() { timer.Tick += Tick; }
        public void Start(Rectangle monitor, int side, Point crossing, float scale)
        {
            Stop();
            if (disposed || monitor.Width < 32 || monitor.Height < 32 ||
                monitor.Width > 16384 || monitor.Height > 16384 || side < 0 || side > 3) return;
            try
            {
                Prepare(monitor, side, crossing, scale);
                if (!Paint(0)) return;
                foreach (Strip strip in strips) strip.Reveal();
                bool motion;
                if (!SystemInformation.HighContrast &&
                    (SystemParametersInfo(0x1042, 0, out motion, 0) ? motion : SystemInformation.IsMenuAnimationEnabled))
                {
                    lastMove=0;clock.Restart();
                    timer.Start();
                }
            }
            catch (System.ComponentModel.Win32Exception) { Release(); }
            catch (ExternalException) { Release(); }
            catch (InvalidOperationException) { Release(); }
        }

        // Prepare and paint before ever showing a window. Cache one layout only.
        internal void Prepare(Rectangle monitor, int side, Point crossing, float scale)
        {
            int t = Pattern.Thickness(monitor, scale);
            if (pattern == null || pattern.Area != monitor || pattern.T != t)
            {
                Release();
                pattern = new Pattern(monitor, t);
                for (int i = 0; i < 4; i++) strips[i] = new Strip(pattern.Edges[i]);
            }
            anchor = pattern.Crossing(side, crossing);
            last = -1;
        }
        internal bool Paint(int offset)
        {
            if (pattern == null || disposed) return false;
            if (offset == last) return true;
            pattern.Draw(-anchor - offset);
            for (int i = 0; i < 4; ++i)
                if (!strips[i].Apply(pattern.Pixels[i])) { Release(); return false; }
            last = offset;
            return true;
        }
        void Tick(object sender, EventArgs args)
        {
            if (!timer.Enabled || pattern == null) return;
            if(clock.ElapsedMilliseconds-lastMove>900){timer.Stop();return;}
            // Phase depends on elapsed time, never on the number of missed ticks.
            int offset = (int)((clock.ElapsedMilliseconds * 7L * pattern.T / 1000L) % pattern.Period);
            Paint(offset);
        }

        public void Stop()
        {
            if (disposed) return;
            timer.Stop();
            clock.Reset();
            foreach (Strip strip in strips) if (strip != null) strip.Hide();
        }
        void Release()
        {
            Stop();
            for (int i = 0; i < 4; ++i)
            {
                if (strips[i] != null) strips[i].Dispose();
                strips[i] = null;
            }
            pattern = null;
        }
        public void Dispose()
        {
            if (disposed) return;
            Release();
            timer.Dispose();
            disposed = true;
        }

        // One tiny seamless texture, laid out in four directions for bulk
        // copies. Per frame only the rounded corners need individual samples.
        internal sealed class Pattern
        {
            internal readonly Rectangle Area;
            internal readonly Rectangle[] Edges;
            internal readonly int[][] Pixels = new int[4][];
            internal readonly int T, Period;
            readonly int w, h, perimeter;
            readonly int[] top, bottom, left, right;
            readonly int[] azimuth, depth, weight;

            internal static int Thickness(Rectangle m, float scale)
            {
                if (float.IsNaN(scale) || float.IsInfinity(scale) || scale <= 0) scale = 1;
                return Math.Min(Math.Min(m.Width, m.Height) / 4, (int)Math.Round(10 * Math.Max(.6, Math.Min(4, scale))));
            }
            internal Pattern(Rectangle area, int thickness)
            {
                Area = area;
                T = thickness;
                w = area.Width;
                h = area.Height;
                perimeter = 2 * (w + h);
                int repeats = Math.Max(1, (int)Math.Round(perimeter / (102.0 * T)));
                Period = (int)Math.Round((double)perimeter / repeats);
                Edges = new[] {
                    new Rectangle(area.Left, area.Top + T, T, h - 2 * T),
                    new Rectangle(area.Right - T, area.Top + T, T, h - 2 * T),
                    new Rectangle(area.Left, area.Top, w, T),
                    new Rectangle(area.Left, area.Bottom - T, w, T)
                };
                for (int i = 0; i < 4; i++) Pixels[i] = new int[Edges[i].Width * Edges[i].Height];
                top = new int[Period * T]; bottom = new int[top.Length];
                left = new int[top.Length]; right = new int[top.Length];
                for (int u = 0; u < Period; u++)
                {
                    double a = 2 * Math.PI * u / Period;
                    double blue = .5 + .5 * Math.Cos(a - .26);
                    double cyan = blue * blue;
                    double glint = Math.Pow(.5 + .5 * Math.Cos(a), 26);
                    double violet = .5 + .5 * Math.Sin(2 * a - 1.8);
                    double center = 2.76 + .56 * Math.Sin(3 * a + .32) + .24 * Math.Sin(5 * a - .8);
                    for (int d = 0; d < T; d++)
                    {
                        double x = (d + .5) * 10.0 / T;
                        double dist = Math.Abs(x - center);
                        double core = Smooth(.5 + (1.32 - dist) * T / 10.0);
                        double halo = .43 * Math.Exp(-.14 * dist * dist) + .14 * Math.Exp(-.043 * dist * dist);
                        double ridge = Math.Exp(-1.75 * dist * dist);
                        double alpha = (.93 * core + (1 - core) * halo) * Smooth((T - 1 - d) * 4.0 / T);
                        double ice = glint * ridge;
                        int c = Premultiply(alpha, 10 + 27 * violet + 10 * cyan + 130 * ice,
                            73 + 108 * cyan + 33 * ridge + 35 * ice, 232 + 20 * core + 3 * ridge);
                        top[d * Period + u] = c;
                        bottom[(T - 1 - d) * Period + Period - 1 - u] = c;
                        right[u * T + T - 1 - d] = c;
                        left[(Period - 1 - u) * T + d] = c;
                    }
                }
                azimuth = new int[T * T]; depth = new int[T * T]; weight = new int[T * T];
                for (int y = 0; y < T; y++)
                for (int x = 0; x < T; x++)
                {
                    int index = y * T + x;
                    double dx = T - x - .5, dy = T - y - .5;
                    double z = T - Math.Sqrt(dx * dx + dy * dy) - .5;
                    azimuth[index] = (int)Math.Round((4 * Math.Atan2(dy, dx) / Math.PI - 1) * T);
                    depth[index] = (int)Math.Floor(z);
                    weight[index] = (int)Math.Round((z - depth[index]) * 256);
                }
            }
            static double Smooth(double v) { return v <= 0 ? 0 : v >= 1 ? 1 : v * v * (3 - 2 * v); }
            static int Premultiply(double a, double r, double g, double b)
            {
                return ((int)(255 * a + .5) << 24) | ((int)(r * a + .5) << 16) |
                    ((int)(g * a + .5) << 8) | (int)(b * a + .5);
            }
            static int Mix(int first, int second, int t)
            {
                unchecked
                {
                    uint a = (uint)first, b = (uint)second, k = (uint)t;
                    const uint m = 0x00ff00ff;
                    uint rb = ((a & m) * (256 - k) + (b & m) * k) >> 8;
                    uint ag = ((a >> 8) & m) * (256 - k) + ((b >> 8) & m) * k;
                    return (int)((rb & m) | (ag & ~m));
                }
            }
            int Wrap(int n) { int r = n % Period; return r < 0 ? r + Period : r; }
            internal int Crossing(int side, Point point)
            {
                int x = (int)Math.Max(0L, Math.Min((long)point.X - Area.Left, w - 1));
                int y = (int)Math.Max(0L, Math.Min((long)point.Y - Area.Top, h - 1));
                return side == 0 ? perimeter - 1 - y : side == 1 ? w + y : side == 2 ? x : 2 * w + h - 1 - x;
            }
            static void Tile(int[] source, int start, int period, int index, int[] output, int offset, int count)
            {
                while (count > 0)
                {
                    int length = Math.Min(count, period - index);
                    Buffer.BlockCopy(source, 4 * (start + index), output, offset * 4, length * 4);
                    count -= length;
                    offset += length;
                    index = 0;
                }
            }
            int Corner(int distance, int i)
            {
                int d = depth[i];
                if (d < -1 || d >= T - 1) return 0;
                int index = d * Period + Wrap(distance);
                return Mix(d < 0 ? 0 : top[index], top[index + Period], weight[i]);
            }
            internal void Draw(int shift)
            {
                Tile(left, 0, left.Length, T * Wrap(T - perimeter - shift), Pixels[0], 0, Pixels[0].Length);
                Tile(right, 0, right.Length, T * Wrap(w + T + shift), Pixels[1], 0, Pixels[1].Length);
                int upper = Wrap(shift + T), lower = Wrap(T - 2 * w - h - shift);
                for (int y = 0; y < T; y++)
                {
                    Tile(top, y * Period, Period, upper, Pixels[2], y * w + T, w - 2 * T);
                    Tile(bottom, y * Period, Period, lower, Pixels[3], y * w + T, w - 2 * T);
                    for (int x = 0; x < T; x++)
                    {
                        int i = y * T + x, a = azimuth[i], row = y * w, inverse = (T - 1 - y) * w;
                        Pixels[2][row + x] = Corner(shift + a, i);
                        Pixels[2][row + w - 1 - x] = Corner(shift + w - a, i);
                        Pixels[3][inverse + w - 1 - x] = Corner(shift + w + h + a, i);
                        Pixels[3][inverse + x] = Corner(shift + 2 * w + h - a, i);
                    }
                }
            }
        }

        sealed class Strip : NativeWindow, IDisposable
        {
            readonly Rectangle bounds;
            IntPtr dc, surface, previous, pixels;
            Bitmap small;
            bool shown;
            public Strip(Rectangle rect)
            {
                bounds = rect;
                try
                {
                    CreateHandle(new CreateParams {
                        X = rect.Left, Y = rect.Top, Width = rect.Width, Height = rect.Height,
                        Style = unchecked((int)0x80000000), // WS_POPUP
                        ExStyle = 0x08000000 | 0x80000 | 0x80 | 0x20 | 8 // no activate, layered, tool, transparent, topmost
                    });
                    dc = CreateCompatibleDC(IntPtr.Zero);
                    if (dc == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
                    var header = new Header { Size = 40, Width = rect.Width, Height = -rect.Height, Planes = 1, Bits = 32 };
                    surface = CreateDIBSection(dc, ref header, 0, out pixels, IntPtr.Zero, 0);
                    if (surface == IntPtr.Zero || pixels == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
                    if (rect.Width <= 600 && rect.Height <= 600)
                        small = new Bitmap(rect.Width, rect.Height, rect.Width * 4, PixelFormat.Format32bppPArgb, pixels);
                    else
                    {
                        previous = SelectObject(dc, surface);
                        if (previous == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
                    }
                }
                catch { Dispose(); throw; }
            }
            public bool Apply(int[] buffer)
            {
                if (Handle == IntPtr.Zero || buffer.Length != bounds.Width * bounds.Height) return false;
                Marshal.Copy(buffer, 0, pixels, buffer.Length);
                if (small != null) return Glow.Apply(Handle, bounds, small, 255);
                Point dest = bounds.Location, source = Point.Empty;
                Size size = bounds.Size;
                Blend blend = new Blend { Opacity = 255, Alpha = 1 };
                return UpdateLayeredWindow(Handle, IntPtr.Zero, ref dest, ref size, dc, ref source, 0, ref blend, 2);
            }
            public void Reveal()
            {
                if (!SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x53))
                    throw new System.ComponentModel.Win32Exception();
                shown = true;
            }
            public void Hide()
            {
                if (shown && Handle != IntPtr.Zero) ShowWindow(Handle, 0);
                shown = false;
            }
            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x84) { m.Result = new IntPtr(-1); return; }
                if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; }
                base.WndProc(ref m);
            }
            public void Dispose()
            {
                Hide();
                if (Handle != IntPtr.Zero) DestroyHandle();
                if (small != null) { small.Dispose(); small = null; }
                if (previous != IntPtr.Zero) SelectObject(dc, previous);
                if (surface != IntPtr.Zero) DeleteObject(surface);
                if (dc != IntPtr.Zero) DeleteDC(dc);
                previous = surface = dc = pixels = IntPtr.Zero;
            }
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Header
        {
            public uint Size;
            public int Width, Height;
            public ushort Planes, Bits;
            public uint Compression, ImageSize, X, Y, Colors, Important;
        }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct Blend { public byte Op, Flags, Opacity, Alpha; }
        [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint param, out bool result, uint flags);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int state);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dstDC, ref Point dst,
            ref Size size, IntPtr srcDC, ref Point src, uint key, ref Blend blend, uint flags);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr source);
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref Header info, uint usage,
            out IntPtr pixels, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr item);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    }
}
