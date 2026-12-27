using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace TwinDesk
{
    // The caller controls consent and lifetime. A window source never changes
    // to a desktop source, including when the target disappears or stops painting.
    internal sealed class ShareSource
    {
        const int Root = 2, Parent = 1, ExStyle = -20;
        const int ToolWindow = 0x80, NoActivate = 0x08000000;
        const int ExtendedBounds = 9, Cloaked = 14;
        const uint RenderFullContent = 2, IncludeLayers = 0x40000000, Copy = 0x00CC0020;
        static readonly uint OurProcess = GetCurrentProcessId();
        readonly bool desktop;
        readonly IntPtr window;
        readonly uint process, thread;
        readonly string className;

        public ShareSource(bool desktop, IntPtr window)
        {
            this.desktop = desktop;
            if (desktop) return;
            uint pid, tid;
            string name;
            if (!Eligible(window, true, out pid, out tid, out name)) return;
            this.window = window;
            process = pid;
            thread = tid;
            className = name;
        }

        static bool Eligible(IntPtr h, bool allowMinimized, out uint pid, out uint tid, out string name)
        {
            pid = tid = 0;
            name = null;
            if (h == IntPtr.Zero || GetAncestor(h, Root) != h ||
                h == GetDesktopWindow() || h == GetShellWindow()) return false;
            tid = GetWindowThreadProcessId(h, out pid);
            if (tid == 0 || pid == 0 || pid == OurProcess || !IsWindowVisible(h) ||
                (!allowMinimized && IsIconic(h)) || (GetWindowLong(h, ExStyle) & (ToolWindow | NoActivate)) != 0)
                return false;
            int cloaked;
            uint protection;
            if (DwmGetWindowAttribute(h, Cloaked, out cloaked, 4) != 0 || cloaked != 0 ||
                !GetWindowDisplayAffinity(h, out protection) || protection != 0) return false;
            var text = new StringBuilder(256);
            if (GetClassName(h, text, text.Capacity) == 0) return false;
            name = text.ToString();
            switch (name)
            {
                case "Progman": case "WorkerW": case "Shell_TrayWnd": case "Shell_SecondaryTrayWnd":
                case "NotifyIconOverflowWindow": case "TopLevelWindowForOverflowXamlIslandWindow":
                case "XamlExplorerHostIslandWindow": case "MultitaskingViewFrame": case "TaskListThumbnailWnd":
                case "tooltips_class32": case "#32768": case "#32769": return false;
            }
            return true;
        }

        bool Matches(bool allowMinimized)
        {
            uint pid, tid;
            string name;
            return Eligible(window, allowMinimized, out pid, out tid, out name) &&
                pid == process && tid == thread && name == className;
        }

        public static IntPtr Foreground()
        {
            IntPtr h = GetForegroundWindow();
            uint pid, tid;
            string name;
            return Eligible(h, false, out pid, out tid, out name) ? h : IntPtr.Zero;
        }

        public static IntPtr WindowAt(Point screen, bool requireTitle)
        {
            IntPtr hit = WindowFromPoint(screen), root = GetAncestor(hit, Root);
            uint pid, tid;
            string name;
            if (!Eligible(root, false, out pid, out tid, out name)) return IntPtr.Zero;
            if (!requireTitle) return root;
            if (screen.X < short.MinValue || screen.X > short.MaxValue ||
                screen.Y < short.MinValue || screen.Y > short.MaxValue) return IntPtr.Zero;

            // Ask the application about the actual drag area. Modern title bars
            // can delegate it to a child. Do not mistake browser tabs, toolbar
            // controls or a guessed strip of client pixels for a caption.
            var xy = new IntPtr((screen.X & 65535) | (screen.Y << 16));
            IntPtr part;
            if (!Query(root, 0x84, xy, 6, out part)) return IntPtr.Zero;
            if (part.ToInt64() == 2) return root; // HTCAPTION
            if (part.ToInt64() != 1 && part.ToInt64() != -1) return IntPtr.Zero;
            for (int level = 0; level < 4 && hit != root && hit != IntPtr.Zero; ++level)
            {
                uint childPid;
                if (GetWindowThreadProcessId(hit, out childPid) == 0 || childPid != pid) break;
                if (Query(hit, 0x84, xy, 2, out part) && part.ToInt64() == 2) return root;
                hit = GetAncestor(hit, Parent);
            }
            return IntPtr.Zero;
        }

        static bool Query(IntPtr h, uint message, IntPtr value, uint milliseconds, out IntPtr result)
        {
            // SMTO_BLOCK | SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT
            return SendMessageTimeout(h, message, IntPtr.Zero, value, 0x23, milliseconds, out result) != IntPtr.Zero;
        }

        bool Geometry(out Rectangle raw, out Rectangle frame)
        {
            raw = frame = Rectangle.Empty;
            if (desktop)
            {
                raw = frame = SystemInformation.VirtualScreen;
                return frame.Width > 0 && frame.Height > 0;
            }
            NativeRect n;
            if (!Matches(false) || !GetWindowRect(window, out n) || !n.Valid) return false;
            raw = frame = n.Rectangle;
            if (DwmGetWindowAttribute(window, ExtendedBounds, out n, 16) == 0 && n.Valid)
                frame = Rectangle.Intersect(raw, n.Rectangle);
            return frame.Width > 0 && frame.Height > 0;
        }

        public Rectangle Bounds
        {
            get
            {
                Rectangle raw, frame;
                return Geometry(out raw, out frame) ? frame : Rectangle.Empty;
            }
        }

        public bool CanType
        {
            get
            {
                return desktop || (window != IntPtr.Zero && GetForegroundWindow() == window &&
                    IsWindowEnabled(window) && Matches(false));
            }
        }

        static int Coordinate(int origin, int size, int normalized)
        {
            return origin + (int)(((long)(size - 1) * normalized + 32767) / 65535);
        }

        public bool Map(int normX, int normY, out Point screen)
        {
            screen = Point.Empty;
            if (normX < 0 || normX > 65535 || normY < 0 || normY > 65535) return false;
            Rectangle area = Bounds;
            if (area.IsEmpty) return false;
            var pt = new Point(Coordinate(area.X, area.Width, normX), Coordinate(area.Y, area.Height, normY));
            if (MonitorFromPoint(pt, 0) == IntPtr.Zero) return false;
            // A separately owned popup has its own root and is not present in
            // PrintWindow's image, even when it belongs to the same process.
            if (!desktop && (!IsWindowEnabled(window) || GetAncestor(WindowFromPoint(pt), Root) != window))
                return false;
            screen = pt;
            return true;
        }

        internal const int MaxDimension = 3840, MaxPixels = 3840 * 2160;
        internal static Size OutputSize(Rectangle area)
        {
            if (area.Width <= 0 || area.Height <= 0) return Size.Empty;
            double scale = Math.Min(1.0, Math.Min((double)MaxDimension / Math.Max(area.Width, area.Height),
                Math.Sqrt((double)MaxPixels / ((long)area.Width * area.Height))));
            return new Size(Math.Max(1, (int)(area.Width * scale)), Math.Max(1, (int)(area.Height * scale)));
        }

        // A single encoder thread owns a Frames instance. The borrowed image
        // remains valid up to Next or Dispose. No per-frame surfaces or copies
        // are needed for a window or desktop within the negotiated pixel cap.
        public Frames OpenFrames() { return new Frames(this); }

        public Bitmap Capture()
        {
            using (var frames = OpenFrames())
            {
                bool changed;
                Bitmap image = frames.Next(out changed);
                return image == null ? null : new Bitmap(image);
            }
        }

        internal sealed class Frames : IDisposable
        {
            readonly ShareSource owner;
            Surface previous, target, scratch;
            Size priorSize;
            bool disposed;
            public Rectangle Dirty { get; private set; }
            // Caller must dispose the region before the next Next() or Dispose().
            // It borrows only pixels inside this frame's authorized view.
            public Bitmap Region(Rectangle area)
            {
                return disposed || previous == null ? null : previous.Region(area);
            }
            internal Frames(ShareSource source) { owner = source; }

            public Bitmap Next(out bool changed)
            {
                changed = false;
                Dirty = Rectangle.Empty;
                if (disposed) throw new ObjectDisposedException("Frames");
                Rectangle raw, frame;
                if (!owner.Geometry(out raw, out frame)) return Unavailable();
                Size output = OutputSize(frame);
                bool direct = !owner.desktop && output == frame.Size;
                var crop = new Rectangle(frame.Left - raw.Left, frame.Top - raw.Top, frame.Width, frame.Height);
                Size storage = direct ? raw.Size : output;
                Rectangle view = direct ? crop : new Rectangle(Point.Empty, output);
                if (!owner.desktop)
                {
                    // PrintWindow needs the full original window, including its
                    // DWM resize borders. Never substitute a desktop crop.
                    IntPtr ignored;
                    if (raw.Width > 16384 || raw.Height > 16384 ||
                        (long)raw.Width * raw.Height > 16 * 1024 * 1024 ||
                        !Query(owner.window, 0, IntPtr.Zero, 80, out ignored)) return Unavailable();
                }
                if (previous != null && !previous.Fits(storage, view)) Reset();
                if (target == null) target = new Surface(storage, view);
                if (owner.desktop)
                {
                    IntPtr screen = GetDC(IntPtr.Zero);
                    if (screen == IntPtr.Zero) return Unavailable();
                    bool ok;
                    try { ok = target.CopyFrom(screen, frame, Copy | IncludeLayers); }
                    finally { ReleaseDC(IntPtr.Zero, screen); }
                    if (!ok) return Unavailable();
                }
                else
                {
                    if (!direct && (scratch == null || scratch.Size != raw.Size))
                    {
                        if (scratch != null) scratch.Dispose();
                        scratch = new Surface(raw.Size, Rectangle.Empty);
                    }
                    Surface print = direct ? target : scratch;
                    if (!print.Clear() || !owner.Matches(false) ||
                        !PrintWindow(owner.window, print.DC, RenderFullContent)) return Unavailable();
                    if (!direct && !target.CopyFrom(print.DC, crop, Copy)) return Unavailable();
                }
                Rectangle newRaw, newFrame;
                if (!GdiFlush() || !owner.Geometry(out newRaw, out newFrame) ||
                    newRaw != raw || newFrame != frame) return Unavailable();
                // Exact comparison runs before JPEG. A static desktop therefore
                // needs no transmission, compression or repeated allocation.
                // Two different source sizes can both shrink to the same cap.
                Dirty = target.Difference(priorSize == frame.Size ? previous : null);
                priorSize = frame.Size;
                changed = !Dirty.IsEmpty;
                Surface reusable = previous;
                previous = target;
                target = reusable;
                return previous.Image;
            }

            Bitmap Unavailable() { Reset(); return null; }
            void Reset()
            {
                if (target != null) target.Dispose();
                if (previous != null) previous.Dispose();
                if (scratch != null) scratch.Dispose();
                target = previous = scratch = null;
                priorSize = Size.Empty;
                Dirty = Rectangle.Empty;
            }
            public void Dispose() { disposed = true; Reset(); }
        }

        sealed class Surface : IDisposable
        {
            public readonly Size Size;
            public readonly Rectangle View;
            public readonly Bitmap Image;
            public IntPtr DC;
            IntPtr dib, old, data;

            public Surface(Size size, Rectangle view)
            {
                Size = size;
                View = view;
                int stride = checked(4 * size.Width);
                try
                {
                    DC = CreateCompatibleDC(IntPtr.Zero);
                    if (DC == IntPtr.Zero) throw new ExternalException("无法创建绘图环境。");
                    var header = new Header { Bytes = 40, Width = size.Width, Height = -size.Height, Planes = 1, Bits = 32 };
                    dib = CreateDIBSection(DC, ref header, 0, out data, IntPtr.Zero, 0);
                    if (dib == IntPtr.Zero || data == IntPtr.Zero) throw new ExternalException("无法创建画面缓冲。");
                    old = SelectObject(DC, dib);
                    if (old == IntPtr.Zero) throw new ExternalException("无法选择画面缓冲。");
                    if (!view.IsEmpty)
                    {
                        IntPtr first = IntPtr.Add(data, checked(view.Top * stride + 4 * view.Left));
                        Image = new Bitmap(view.Width, view.Height, stride, PixelFormat.Format32bppRgb, first);
                    }
                }
                catch { Dispose(); throw; }
            }

            public bool Fits(Size size, Rectangle view) { return Size == size && View == view; }
            public bool Clear() { return PatBlt(DC, 0, 0, Size.Width, Size.Height, 0x42); }
            public bool CopyFrom(IntPtr source, Rectangle area, uint mode)
            {
                if (Size == area.Size)
                    return BitBlt(DC, 0, 0, Size.Width, Size.Height, source, area.X, area.Y, mode);
                SetStretchBltMode(DC, 4);
                SetBrushOrgEx(DC, 0, 0, IntPtr.Zero);
                return StretchBlt(DC, 0, 0, Size.Width, Size.Height, source, area.X, area.Y,
                    area.Width, area.Height, mode);
            }
            IntPtr Start(int y)
            {
                return IntPtr.Add(data, checked(4 * ((View.Top + y) * Size.Width + View.Left)));
            }
            public Bitmap Region(Rectangle r)
            {
                if (data == IntPtr.Zero || r.X < 0 || r.Y < 0 || r.Width <= 0 || r.Height <= 0 ||
                    r.Width > View.Width - r.Left || r.Height > View.Height - r.Top) return null;
                return new Bitmap(r.Width, r.Height, 4 * Size.Width, PixelFormat.Format32bppRgb,
                    IntPtr.Add(Start(r.Y), 4 * r.X));
            }

            // Compare in 16-line bands. Padding between successive cropped rows
            // can cause a conservative hit here, never an omitted pixel. Actual
            // horizontal comparisons below only inspect visible columns.
            bool SameBand(Surface oldFrame, int y)
            {
                int rows = Math.Min(16, View.Height - y);
                int length = 4 * ((rows - 1) * Size.Width + View.Width);
                return Compare(Start(y), oldFrame.Start(y), (UIntPtr)(uint)length) == 0;
            }

            static bool SameColumns(IntPtr a, IntPtr b, int width, int begin, int end)
            {
                int offset = begin * 64;
                uint bytes = (uint)(Math.Min(width * 4, end * 64) - offset);
                return Compare(IntPtr.Add(a, offset), IntPtr.Add(b, offset), (UIntPtr)bytes) == 0;
            }

            public Rectangle Difference(Surface prior)
            {
                int width = View.Width, height = View.Height;
                if (prior == null || !prior.Fits(Size, View)) return new Rectangle(0, 0, width, height);
                int first = 0, last = (height - 1) & ~15;
                while (first <= last && SameBand(prior, first)) first += 16;
                if (first > last) return Rectangle.Empty;
                while (last > first && SameBand(prior, last)) last -= 16;
                int bottom = Math.Min(last + 16, height);
                int columns = (width + 15) / 16, left = columns, right = 0;
                // Stop immediately when both outermost columns have changed.
                // Alternate ends for fast full-screen transitions.
                for (int row = 0; row < bottom - first && (left != 0 || right != columns); ++row)
                {
                    int y = (row & 1) == 0 ? first + row / 2 : bottom - 1 - row / 2;
                    IntPtr a = Start(y), b = prior.Start(y);
                    if (left > 0 && !SameColumns(a, b, width, 0, left))
                    {
                        int lo = 0, hi = left;
                        while (hi - lo > 1)
                        {
                            int mid = (lo + hi) / 2;
                            if (SameColumns(a, b, width, lo, mid)) lo = mid; else hi = mid;
                        }
                        left = lo;
                    }
                    if (right < columns && !SameColumns(a, b, width, right, columns))
                    {
                        int lo = right, hi = columns;
                        while (hi - lo > 1)
                        {
                            int mid = (lo + hi) / 2;
                            if (SameColumns(a, b, width, mid, hi)) hi = mid; else lo = mid;
                        }
                        right = hi;
                    }
                }
                if (left >= right) return Rectangle.Empty;
                return Rectangle.FromLTRB(left * 16, first, Math.Min(width, right * 16), bottom);
            }
            public void Dispose()
            {
                if (Image != null) Image.Dispose();
                if (old != IntPtr.Zero) SelectObject(DC, old);
                if (DC != IntPtr.Zero) DeleteDC(DC);
                if (dib != IntPtr.Zero) DeleteObject(dib);
                DC = old = dib = data = IntPtr.Zero;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Header
        {
            public uint Bytes;
            public int Width, Height;
            public ushort Planes, Bits;
            public uint Compression, ImageSize, X, Y, Colors, Important;
        }
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr source);
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref Header info, uint usage,
            out IntPtr pixels, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr item);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool PatBlt(IntPtr dc, int x, int y, int w, int h, uint mode);
        [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint mode);
        [DllImport("gdi32.dll")] static extern bool GdiFlush();
        [DllImport("msvcrt.dll", EntryPoint = "memcmp", CallingConvention = CallingConvention.Cdecl)]
        static extern int Compare(IntPtr a, IntPtr b, UIntPtr bytes);

        static bool OnScreen(Rectangle frame)
        {
            long covered = 0;
            foreach (var display in Screen.AllScreens)
            {
                var visible = Rectangle.Intersect(display.Bounds, frame);
                covered += (long)visible.Width * visible.Height;
            }
            return covered >= (long)frame.Width * frame.Height;
        }

        static Rectangle Fit(Rectangle frame, Rectangle work)
        {
            int width = Math.Min(frame.Width, work.Width), height = Math.Min(frame.Height, work.Height);
            int left = Math.Max(work.Left, Math.Min(work.Right - width, frame.Left));
            int top = Math.Max(work.Top, Math.Min(work.Bottom - height, frame.Top));
            return new Rectangle(left, top, width, height);
        }

        public void Restore()
        {
            if (desktop || !Matches(true)) return;
            if (IsIconic(window)) ShowWindowAsync(window, 9); // SW_RESTORE
            Rectangle raw, frame;
            if (Geometry(out raw, out frame) && !IsZoomed(window) && !OnScreen(frame))
            {
                Rectangle goal = Fit(frame, Screen.FromRectangle(frame).WorkingArea);
                // GetWindowRect includes the invisible DWM resize border.
                uint flags = 0x0004 | 0x0010 | 0x4000; // no z-order, no activate, async
                if (goal.Size == frame.Size) flags |= 1;
                SetWindowPos(window, IntPtr.Zero, raw.Left + goal.Left - frame.Left,
                    raw.Top + goal.Top - frame.Top, raw.Width + goal.Width - frame.Width,
                    raw.Height + goal.Height - frame.Height, flags);
            }
            if (Matches(true)) SetForegroundWindow(window);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct NativeRect
        {
            public int Left, Top, Right, Bottom;
            public bool Valid { get { return Right > Left && Bottom > Top; } }
            public Rectangle Rectangle { get { return Rectangle.FromLTRB(Left, Top, Right, Bottom); } }
        }

        [DllImport("kernel32.dll")] static extern uint GetCurrentProcessId();
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, int mode);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder text, int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(IntPtr h, out uint affinity);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out NativeRect r);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point p, uint flags);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h, int command);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(
            IntPtr h, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out int value, int size);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out NativeRect value, int size);
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr previous);
        [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr dst, int left, int top, int width, int height,
            IntPtr src, int x, int y, int srcWidth, int srcHeight, uint flags);
    }
}
