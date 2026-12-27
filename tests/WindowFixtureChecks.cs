using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using TwinDesk;

// Build with ShareSource.cs only. The child draws an offscreen test card.
// The parent never enumerates windows, uses the desktop source or sends input.
internal static class WindowFixtureChecks
{
    private static void Require(bool pass, string message)
    {
        if (!pass) throw new InvalidOperationException(message);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Position
    {
        public IntPtr Window, After;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint flags);

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint mode);
    [DllImport("user32.dll")] private static extern int GetGuiResources(IntPtr process, int flags);

    private sealed class Fixture : Form
    {
        private readonly string nonce;
        private readonly Point origin;
        private readonly System.Windows.Forms.Timer lifetime = new System.Windows.Forms.Timer { Interval = 10000 };
        private readonly bool pinned;
        private bool alternate;
        protected override bool ShowWithoutActivation { get { return true; } }

        public Fixture(string token)
        {
            nonce = token;
            var desktop = SystemInformation.VirtualScreen;
            origin = new Point(desktop.Left - 6000, desktop.Top - 6000);
            Require(origin.X > -30000 && origin.Y > -30000, "no safe offscreen location");
            pinned = true;
            StartPosition = FormStartPosition.Manual;
            Location = origin;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            ShowInTaskbar = false;
            ShowIcon = false;
            MaximizeBox = MinimizeBox = false;
            Text = "TwinDesk synthetic fixture";
            ClientSize = new Size(480, 320);
            lifetime.Tick += delegate { Close(); };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                if (pinned) { p.X = origin.X; p.Y = origin.Y; }
                return p;
            }
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (pinned && m.Msg == 0x46 && m.LParam != IntPtr.Zero) // WM_WINDOWPOSCHANGING
            {
                var p = (Position)Marshal.PtrToStructure(m.LParam, typeof(Position));
                p.X = origin.X;
                p.Y = origin.Y;
                p.Flags = (p.Flags & ~2u) | 0x10u; // force location, preserve no-activation
                Marshal.StructureToPtr(p, m.LParam, false);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Color.MidnightBlue);
            g.FillRectangle(alternate ? Brushes.LimeGreen : Brushes.Orange, 30, 60, ClientSize.Width * 2 / 5, ClientSize.Height - 95);
            g.FillEllipse(Brushes.Turquoise, ClientSize.Width / 2, 60, ClientSize.Width * 9 / 20, ClientSize.Height - 95);
            g.FillRectangle(Brushes.White, 0, 0, 480, 10);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Require(!SystemInformation.VirtualScreen.IntersectsWith(Bounds) && !ContainsFocus, "fixture was not isolated");
            Refresh();
            lifetime.Start();
            Console.WriteLine(nonce + " " + Handle.ToInt64().ToString(CultureInfo.InvariantCulture));
            Console.Out.Flush();
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    string command;
                    while ((command = Console.ReadLine()) != null && command != "stop")
                    {
                        string mode = command;
                        Invoke(new Action(delegate
                        {
                            if (mode == "change") alternate = true;
                            if (mode == "large") ClientSize = new Size(2500, 1360);
                            if (mode == "protect" && !SetWindowDisplayAffinity(Handle, 1))
                            {
                                Console.WriteLine("protection failed");
                                return;
                            }
                            Refresh();
                            Console.WriteLine("done");
                        }));
                    }
                    BeginInvoke(new Action(Close));
                }
                catch (InvalidOperationException) {}
                catch (IOException) {}
            });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) lifetime.Dispose();
            base.Dispose(disposing);
        }
    }

    private static void CheckChild(Process child, IntPtr handle)
    {
        uint pid = 0;
        Require(!child.HasExited && handle != IntPtr.Zero && GetWindowThreadProcessId(handle, out pid) != 0 &&
            pid == (uint)child.Id, "child HWND owner mismatch");
        NativeRect area;
        Require(GetWindowRect(handle, out area), "child HWND invalid");
        var real = Rectangle.FromLTRB(area.Left, area.Top, area.Right, area.Bottom);
        Require(real.Width > 400 && real.Height > 300 && !real.IntersectsWith(SystemInformation.VirtualScreen),
            "child geometry not safely offscreen");
    }

    private static void Command(Process child, string action)
    {
        child.StandardInput.WriteLine(action);
        var answer = child.StandardOutput.ReadLineAsync();
        Require(answer.Wait(2500) && answer.Result == "done", "fixture failed " + action);
    }

    private static void Stream(Process child, IntPtr hwnd, ShareSource source)
    {
        CheckChild(child, hwnd);
        using (var process = Process.GetCurrentProcess())
        using (var frames = source.OpenFrames())
        {
            bool changed;
            Bitmap first = frames.Next(out changed);
            Require(first != null && first.Size == source.Bounds.Size && changed &&
                frames.Dirty == new Rectangle(Point.Empty, first.Size), "first borrowed frame");
            Require(frames.Region(Rectangle.Empty) == null &&
                frames.Region(new Rectangle(-1, 0, 1, 1)) == null &&
                frames.Region(new Rectangle(first.Width - 1, first.Height - 1, 2, 1)) == null &&
                frames.Region(new Rectangle(Int32.MaxValue, 0, 2, 2)) == null, "invalid region accepted");
            using (var edge = frames.Region(new Rectangle(first.Width - 1, first.Height - 1, 1, 1)))
            using (var memory = new MemoryStream())
            {
                Require(edge != null && edge.GetPixel(0, 0) == first.GetPixel(first.Width - 1, first.Height - 1), "bottom pixel");
                edge.Save(memory, ImageFormat.Jpeg);
                Require(memory.Length > 0, "could not encode corner pixel");
            }
            var second = frames.Next(out changed);
            Require(second != null && !changed && frames.Dirty.IsEmpty, "static content was marked changed");
            Command(child, "change");
            var painted = frames.Next(out changed);
            Require(painted != null && changed && painted.GetPixel(90, 150).G > 175 && painted.GetPixel(90, 150).R < 100,
                "changed window not reported");
            Rectangle delta = frames.Dirty;
            Require(delta.Contains(90, 150) && delta.Width < painted.Width * 2 / 3 &&
                delta.Height < painted.Height && delta.Left % 16 == 0 && delta.Top % 16 == 0, "wrong dirty region " + delta);
            using (var patch = frames.Region(delta))
            using (var bytes = new MemoryStream())
            {
                Require(patch != null && patch.Size == delta.Size, "wrong region size");
                var sample = patch.GetPixel(90 - delta.Left, 150 - delta.Top);
                Require(sample.G > 175 && sample.R < 100, "offset patch mismatch");
                patch.Save(bytes, ImageFormat.Jpeg);
                bytes.Position = 0;
                using (var jpg = new Bitmap(bytes))
                    Require(jpg.Size == delta.Size && jpg.GetPixel(90 - delta.Left, 150 - delta.Top).G > 175,
                        "subsurface JPEG did not honor crop offset and stride");
                Console.WriteLine("PASS local update {0}, JPEG {1} bytes", delta, bytes.Length);
            }
            Command(child, "large");
            CheckChild(child, hwnd);
            Size actual = source.Bounds.Size;
            var large = frames.Next(out changed);
            Require(changed && large != null && large.Size == actual && frames.Dirty == new Rectangle(Point.Empty, actual) && large.Width >= 2400 && large.Height >= 1300,
                "window was not captured at native resolution");
            using (var encoded = new MemoryStream())
            {
                large.Save(encoded, ImageFormat.Jpeg);
                encoded.Position = 0;
                using (var verify = new Bitmap(encoded))
                    Require(verify.Size == actual && verify.GetPixel(actual.Width / 4, actual.Height / 2).G > 175,
                        "borrowed frame encoded incorrectly");
            }
            Require(frames.Next(out changed) != null, "allocate second large surface");
            int handles = GetGuiResources(process.Handle, 0);
            var clock = Stopwatch.StartNew();
            int repeats = 18;
            for (int n = 0; n < repeats; n++)
            {
                Require(frames.Next(out changed) != null && !changed, "missed repeated static frame");
            }
            Require(GetGuiResources(process.Handle, 0) <= handles, "GDI resources increased");
            Console.WriteLine("PASS {0}x{1} static offscreen window, {2} exact JPEG skips, capture+compare {3:F2} ms per frame",
                actual.Width, actual.Height, repeats, clock.Elapsed.TotalMilliseconds / repeats);
            Command(child, "protect");
            Require(source.Bounds.IsEmpty && frames.Next(out changed) == null && !changed && frames.Region(delta) == null && frames.Dirty.IsEmpty, "protected frame escaped");
            Console.WriteLine("PASS protected window instantly unavailable; no previous frame reused");
        }
    }

    private static void Run()
    {
        string token = Guid.NewGuid().ToString("N");
        var start = new ProcessStartInfo(Application.ExecutablePath, "--fixture " + token)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
        };
        using (var child = Process.Start(start))
        {
            ShareSource source = null;
            try
            {
                Task<string> ready = child.StandardOutput.ReadLineAsync();
                Require(ready.Wait(5000), "child did not respond");
                string line = ready.Result;
                Require(line != null && line.StartsWith(token + " ", StringComparison.Ordinal), "child token mismatch");
                IntPtr handle = new IntPtr(long.Parse(line.Substring(token.Length + 1), CultureInfo.InvariantCulture));
                CheckChild(child, handle);
                uint affinity;
                Require(GetWindowDisplayAffinity(handle, out affinity) && affinity == 0, "cross-process affinity query");
                Console.WriteLine("PASS self-spawned child HWND, offscreen, display affinity 0");
                source = new ShareSource(false, handle);
                var area = source.Bounds;
                Require(area.Width > 400 && area.Height > 300 && !area.IntersectsWith(SystemInformation.VirtualScreen),
                    "ShareSource did not accept the offscreen fixture");
                CheckChild(child, handle);
                using (var bmp = source.Capture())
                {
                    Require(bmp != null && bmp.Size == area.Size, "empty or mismatched PrintWindow result");
                    Color rect = bmp.GetPixel(bmp.Width / 4, bmp.Height * 3 / 5);
                    Color circle = bmp.GetPixel(bmp.Width * 3 / 4, bmp.Height * 3 / 5);
                    Require(rect.R > 220 && rect.G > 128 && rect.B < 55 && circle.R < 100 && circle.G > 185 && circle.B > 150,
                        "unexpected fixture colors " + rect + " / " + circle);
                    Console.WriteLine("PASS isolated PrintWindow {0}x{1}, orange rectangle and turquoise ellipse verified", bmp.Width, bmp.Height);
                }
                Stream(child, handle, source);
            }
            finally
            {
                if (!child.HasExited)
                {
                    child.StandardInput.WriteLine("stop");
                    child.StandardInput.Close();
                }
                Require(child.WaitForExit(11500), "child did not terminate");
                if (child.ExitCode != 0) throw new InvalidOperationException("fixture failed: " + child.StandardError.ReadToEnd());
            }
            Require(source.Bounds.IsEmpty && !source.CanType, "closed HWND still valid");
            Console.WriteLine("PASS clean child exit and invalidated source");
        }
    }

    [STAThread] public static int Main(string[] args)
    {
        try
        {
            if (args.Length == 2 && args[0] == "--fixture")
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                using (var form = new Fixture(args[1])) Application.Run(form);
            }
            else Run();
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.GetType().Name + " " + e.Message);
            return 1;
        }
    }
}
