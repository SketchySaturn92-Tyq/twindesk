using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace TwinDesk
{
    internal static class Glow
    {
        static Size Dimensions(int side, float scale)
        {
            if (side < 0 || side > 3) throw new ArgumentOutOfRangeException("side");
            if (float.IsNaN(scale) || float.IsInfinity(scale) || scale <= 0) scale = 1;
            double dpi = Math.Max(0.5, Math.Min(6.0, scale));
            int width = (int)Math.Round(12 * dpi), length = (int)Math.Round(100 * dpi);
            return side < 2 ? new Size(width, length) : new Size(length, width);
        }

        static int Clamp(long value, long upper)
        {
            return (int)Math.Max(0L, Math.Min(value, upper));
        }

        public static Rectangle Place(Rectangle screen, Point crossing, int side, float scale)
        {
            if (screen.Width <= 0 || screen.Height <= 0) return Rectangle.Empty;
            Size size = Dimensions(side, scale);
            int w = Math.Min(size.Width, screen.Width);
            int h = Math.Min(size.Height, screen.Height);
            int x = side < 2 ? (side == 0 ? 0 : screen.Width - w)
                : Clamp((long)crossing.X - screen.Left - w / 2, screen.Width - w);
            int y = side >= 2 ? (side == 2 ? 0 : screen.Height - h)
                : Clamp((long)crossing.Y - screen.Top - h / 2, screen.Height - h);
            return new Rectangle(screen.Left + x, screen.Top + y, w, h);
        }

        static double Smooth(double t)
        {
            if (t <= 0) return 0;
            if (t >= 1) return 1;
            return t * t * (3 - 2 * t);
        }

        // Evaluate the signed distance to a 68 x 2.8 logical-pixel capsule.
        // The narrow cyan core sits on a blue shoulder, with two softer outer
        // lobes. Only the orientation changes between edges.
        public static Bitmap Draw(int side, float scale)
        {
            Size size = Dimensions(side, scale);
            var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            int shortSide = Math.Min(size.Width, size.Height), longSide = Math.Max(size.Width, size.Height);
            double step = 12.0 / shortSide;
            for (int j = 1; j < longSide - 1; j++)
            {
                double along = Math.Abs((j + 0.5) * 100.0 / longSide - 50.0);
                double cap = Math.Max(0, along - 32.6);
                double strength = 1 - 0.22 * Smooth(along / 34.0);
                for (int i = 1; i < shortSide - 1; i++)
                {
                    double across = (i + 0.5) * step;
                    double normal = across - 3.5;
                    double radius2 = normal * normal + cap * cap;
                    double radius = Math.Sqrt(radius2);
                    double core = Smooth(0.5 + (1.4 - radius) / step);
                    double light = Math.Exp(-radius2 * 1.65) * strength;
                    double halo = 0.48 * Math.Exp(-radius2 / 12) + 0.24 * Math.Exp(-radius2 / 40);
                    double taper = Smooth(across / 1.9) * Smooth((12 - across) / 4) * Smooth((50 - along) / 8);
                    double alpha = (core + (1 - core) * halo * strength) * taper;
                    if (alpha < 0.002) continue;
                    int r = (int)Math.Round(10 * core + 94 * light);
                    int g = (int)Math.Round(94 + 39 * core + 98 * light);
                    int b = (int)Math.Round(252 + 3 * core);
                    int u = (side & 1) == 0 ? i : shortSide - i - 1;
                    bmp.SetPixel(side < 2 ? u : j, side < 2 ? j : u,
                        Color.FromArgb((int)Math.Round(255 * alpha), r, g, b));
                }
            }
            return bmp;
        }

        // Update only our explicitly supplied layered form. No desktop DC,
        // focus changes or extra windows are required.
        public static bool Apply(IntPtr hwnd, Rectangle bounds, Bitmap image, byte opacity)
        {
            uint pid;
            if (hwnd == IntPtr.Zero || image == null || bounds.Width < 1 || bounds.Height < 1 ||
                bounds.Width > 600 || bounds.Height > 600 ||
                GetWindowThreadProcessId(hwnd, out pid) == 0 || pid != GetCurrentProcessId() ||
                (GetWindowLong(hwnd, -20) & 0x80000) == 0) return false;
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return false;
            IntPtr surface = IntPtr.Zero, previous = IntPtr.Zero;
            try
            {
                var info = new Header {
                    Length = (uint)Marshal.SizeOf(typeof(Header)), Width = bounds.Width,
                    Height = -bounds.Height, Planes = 1, Bits = 32
                };
                IntPtr pixels;
                surface = CreateDIBSection(dc, ref info, 0, out pixels, IntPtr.Zero, 0);
                if (surface == IntPtr.Zero || pixels == IntPtr.Zero) return false;
                using (var dib = new Bitmap(bounds.Width, bounds.Height, 4 * bounds.Width, PixelFormat.Format32bppPArgb, pixels))
                using (var graphics = Graphics.FromImage(dib))
                {
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    if (image.Size == bounds.Size) graphics.DrawImageUnscaled(image, 0, 0);
                    else graphics.DrawImage(image, new Rectangle(Point.Empty, bounds.Size),
                        0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
                }
                previous = SelectObject(dc, surface);
                if (previous == IntPtr.Zero) return false;
                Point dst = bounds.Location, src = Point.Empty;
                Size size = bounds.Size;
                Blend blend = new Blend { Alpha = opacity, Format = 1 };
                return UpdateLayeredWindow(hwnd, IntPtr.Zero, ref dst, ref size, dc, ref src, 0, ref blend, 2);
            }
            catch (ArgumentException) { return false; }
            catch (ExternalException) { return false; }
            finally
            {
                if (previous != IntPtr.Zero) SelectObject(dc, previous);
                if (surface != IntPtr.Zero) DeleteObject(surface);
                DeleteDC(dc);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Header
        {
            public uint Length;
            public int Width, Height;
            public ushort Planes, Bits;
            public uint Compression, ImageSize;
            public int XResolution, YResolution;
            public uint Colors, Important;
        }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct Blend { public byte Operation, Flags, Alpha, Format; }

        [DllImport("kernel32.dll")] static extern uint GetCurrentProcessId();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowLong(IntPtr h, int index);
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
