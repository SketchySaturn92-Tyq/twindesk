using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TwinDesk
{
    // Construct and dispose on the tray thread. The receiver only updates a
    // single pending position. A later Hide supersedes any queued movement.
    internal sealed class PointerMarker : NativeWindow, IDisposable
    {
        const int RefreshMessage = 0x8000 + 93; // WM_APP
        const uint NoSize = 1, NoActivate = 16, Show = 64;
        static readonly IntPtr Topmost = new IntPtr(-1);
        static readonly Color Teal = Color.FromArgb(0, 174, 150);
        static readonly Color Ink = Color.FromArgb(12, 35, 45);
        readonly object gate = new object();
        bool pending, requested, disposed;
        Point newest;

        // Only the UI thread accesses the window's presentation state.
        bool shown, arrow, painted;
        volatile bool hardware;
        long checkAfter;
        public bool PreferSystem {get;set;}
        int hot;
        IntPtr monitor;

        public PointerMarker()
        {
            CreateHandle(new CreateParams {
                Caption = "邻屏 · 副机指针",
                Style = unchecked((int)0x88000000), // WS_POPUP | WS_DISABLED
                // LAYERED | TRANSPARENT | NOACTIVATE | TOOLWINDOW | TOPMOST
                ExStyle = 0x80000 | 0x20 | 0x08000000 | 0x80 | 0x08,
                Width = 1, Height = 1
            });
        }

        public void Move(int x, int y) {
            if(hardware&&PreferSystem){
                long now=System.Diagnostics.Stopwatch.GetTimestamp();
                if(now<checkAfter)return;
                checkAfter=now+System.Diagnostics.Stopwatch.Frequency/25;
            }
            Queue(new Point(x, y), true);
        }
        public void Hide() { hardware=false;checkAfter=0;Queue(Point.Empty, false); }

        void Queue(Point point, bool visible)
        {
            lock (gate)
            {
                if (disposed) return;
                newest = point;
                requested = visible;
                if (!pending) pending = PostMessage(Handle, RefreshMessage, IntPtr.Zero, IntPtr.Zero);
            }
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case RefreshMessage:
                    bool visible;
                    Point point;
                    lock (gate)
                    {
                        if (disposed || !pending) return;
                        pending = false;
                        point = newest;
                        visible = requested;
                    }
                    if (visible) Present(point);
                    else Conceal();
                    return;
                case 0x84: m.Result = new IntPtr(-1); return; // HTTRANSPARENT
                case 0x21: m.Result = new IntPtr(3); return;  // MA_NOACTIVATE
                case 0x7e: // WM_DISPLAYCHANGE
                case 0x2e0: // WM_DPICHANGED
                    painted = false;
                    break;
            }
            base.WndProc(ref m);
        }

        void Conceal()
        {
            if (shown) ShowWindow(Handle, 0);
            shown = false;
        }

        void Present(Point point)
        {
            CursorInfo ci = new CursorInfo { Size = Marshal.SizeOf(typeof(CursorInfo)) };
            // Windows can report a cursor on machines with only a virtual mouse.
            // The ring has its own exact center mark even in that case.
            bool needArrow = !GetCursorInfo(ref ci) || (ci.Flags & 1) == 0 ||
                             ci.Cursor == IntPtr.Zero || !SystemInformation.MousePresent;
            // With a visible hardware cursor avoid the extra composited cursor
            // trail. Keep the fallback arrow on touch-only desktops.
            hardware=PreferSystem&&!needArrow;
            if(hardware){Conceal();return;}
            IntPtr display = MonitorFromPoint(point, 2);
            if (!painted || arrow != needArrow || display != monitor)
            {
                uint dpi, ignored;
                if (display == IntPtr.Zero || GetDpiForMonitor(display, 0, out dpi, out ignored) != 0)
                    dpi = 96;
                float scale = Math.Max(1f, Math.Min(5f, dpi / 96f));
                hot = (int)Math.Round(11 * scale);
                painted = Upload(point, scale, needArrow);
                if (!painted) { Conceal(); return; }
                arrow = needArrow;
                monitor = display;
            }
            // A move reuses the compositor's existing sprite, without repainting.
            if (SetWindowPos(Handle, Topmost, point.X - hot, point.Y - hot, 0, 0,
                NoSize | NoActivate | (shown ? 0u : Show))) shown = true;
            else Conceal();
        }

        bool Upload(Point point, float scale, bool drawArrow)
        {
            int width = (int)Math.Ceiling(36 * scale);
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return false;
            IntPtr image = IntPtr.Zero, previous = IntPtr.Zero;
            try
            {
                using (var bitmap = new Bitmap(width, width, PixelFormat.Format32bppPArgb))
                {
                    using (Graphics g = Graphics.FromImage(bitmap))
                    {
                        g.Clear(Color.Transparent);
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.TranslateTransform(hot, hot);
                        g.ScaleTransform(scale, scale);
                        PaintMarker(g, drawArrow);
                    }
                    image = bitmap.GetHbitmap(Color.FromArgb(0));
                }
                previous = SelectObject(dc, image);
                if (previous == IntPtr.Zero || previous == new IntPtr(-1)) return false;
                Point dest = new Point(point.X - hot, point.Y - hot), source = Point.Empty;
                Size size = new Size(width, width);
                var blend = new Blend { Opacity = 255, AlphaFormat = 1 }; // AC_SRC_ALPHA
                return UpdateLayeredWindow(Handle, IntPtr.Zero, ref dest, ref size, dc,
                    ref source, 0, ref blend, 2);
            }
            catch (ExternalException) { return false; }
            finally
            {
                if (previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(dc, previous);
                if (image != IntPtr.Zero) DeleteObject(image);
                DeleteDC(dc);
            }
        }

        static void PaintMarker(Graphics g, bool drawArrow)
        {
            using (var outside = new Pen(Color.FromArgb(210, Ink), 4f))
            using (var white = new Pen(Color.White, 2.6f))
            using (var accent = new Pen(Teal, 1.5f))
            using (var dark = new SolidBrush(Ink))
            using (var center = new SolidBrush(Teal))
            {
                g.DrawEllipse(outside, -7f, -7f, 14f, 14f);
                g.DrawEllipse(white, -7f, -7f, 14f, 14f);
                g.DrawEllipse(accent, -7f, -7f, 14f, 14f);
                if (drawArrow)
                {
                    PointF[] points = {
                        new PointF(0, 0), new PointF(0, 16.5f), new PointF(4.4f, 12.5f),
                        new PointF(7.7f, 20), new PointF(11.3f, 18.4f),
                        new PointF(8f, 11), new PointF(14f, 11)
                    };
                    using (var outline = new Pen(Ink, 1.6f) { LineJoin = LineJoin.Round })
                    {
                        g.FillPolygon(Brushes.White, points);
                        g.DrawPolygon(outline, points);
                    }
                }
                else
                {
                    g.FillEllipse(dark, -2.6f, -2.6f, 5.2f, 5.2f);
                    g.FillEllipse(Brushes.White, -1.8f, -1.8f, 3.6f, 3.6f);
                    g.FillEllipse(center, -1f, -1f, 2f, 2f);
                }
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                pending = false;
            }
            if (Handle != IntPtr.Zero) DestroyHandle();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct CursorInfo { public int Size, Flags; public IntPtr Cursor; public Point Position; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct Blend { public byte Operation, Flags, Opacity, AlphaFormat; }
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CursorInfo info);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point p, int flags);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr display, int mode, out uint x, out uint y);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr z, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr destDC, ref Point dest,
            ref Size size, IntPtr srcDC, ref Point source, uint key, ref Blend blend, int options);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr src);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    }
}
