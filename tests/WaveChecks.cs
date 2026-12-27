using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using TwinDesk;

internal static class WaveChecks
{
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr handle, int index);
    [DllImport("user32.dll")] static extern int GetGuiResources(IntPtr process, int flag);
    static void Check(bool condition, string name) { if (!condition) throw new Exception(name); }
    static object Read(BorderWave w, string key)
    {
        return typeof(BorderWave).GetField(key, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(w);
    }
    static void Geometry()
    {
        foreach (var size in new[] { new Size(32,32), new Size(512,300), new Size(2560,1440), new Size(2160,3840) })
        foreach (float scale in new[] { 1f, 1.25f, 2f, 4f })
        {
            var m = new Rectangle(new Point(-500, -100), size);
            var pat = new BorderWave.Pattern(m, BorderWave.Pattern.Thickness(m, scale));
            pat.Draw(0);
            for (int i = 0; i < 4; i++)
            {
                var edge = pat.Edges[i];
                Check(m.Contains(edge) && !edge.Contains(m.X + m.Width / 2, m.Y + m.Height / 2), "edge extent");
                for (int j = 0; j < i; j++) Check(!edge.IntersectsWith(pat.Edges[j]), "overlap");
                int visible = 0;
                foreach (int c in pat.Pixels[i])
                {
                    int a = (int)((uint)c >> 24);
                    if (a > 180) visible++;
                    Check((c & 255) <= a && ((c >> 8) & 255) <= a && ((c >> 16) & 255) <= a, "not premultiplied");
                }
                Check(visible > 0, "no blue core");
                var copy = (int[])pat.Pixels[i].Clone();
                pat.Draw(pat.Period);
                for (int k = 0; k < copy.Length; k++) Check(copy[k] == pat.Pixels[i][k], "nonlooping seam");
            }
            Check(pat.Pixels[2][0] == 0 && pat.Pixels[2][size.Width - 1] == 0 &&
                pat.Pixels[3][pat.Pixels[3].Length - 1] == 0, "solid corner block");
        }
        Console.WriteLine("PASS 4 edges, 4 sizes, 4 scales, loop seams, alpha, corners and center");
    }
    static void Preview()
    {
        using (var output = new Bitmap(1160, 400))
        using (var g = Graphics.FromImage(output))
        {
            g.Clear(Color.FromArgb(214,222,233));
            for (int j = 0; j < 2; j++)
            {
                var m = new Rectangle(20 + j * 570, 20, 550, 360);
                using (var brush = new SolidBrush(j == 0 ? Color.FromArgb(11,18,32) : Color.FromArgb(252,253,255)))
                    g.FillRectangle(brush, m);
                var pat = new BorderWave.Pattern(m, 12);
                pat.Draw(-206 - j * 177);
                for (int i = 0; i < 4; ++i)
                {
                    var e = pat.Edges[i];
                    using (var image = new Bitmap(e.Width, e.Height, PixelFormat.Format32bppPArgb))
                    {
                        var data = image.LockBits(new Rectangle(Point.Empty, e.Size), ImageLockMode.WriteOnly, image.PixelFormat);
                        try { Marshal.Copy(pat.Pixels[i], 0, data.Scan0, pat.Pixels[i].Length); }
                        finally { image.UnlockBits(data); }
                        g.DrawImageUnscaled(image, e.Location);
                    }
                }
            }
            var dest = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            string dir = dest.Name == "source" ? dest.FullName : Path.Combine(dest.FullName, "source");
            Directory.CreateDirectory(dir);
            output.Save(Path.Combine(dir, "wave.png"), ImageFormat.Png);
        }
    }
    static void CheckHidden(BorderWave wave)
    {
        foreach (NativeWindow strip in (Array)Read(wave, "strips"))
        {
            Check(!IsWindowVisible(strip.Handle), "test overlay became visible");
            int flags = GetWindowLong(strip.Handle, -20);
            Check((flags & 0x080800a8) == 0x080800a8, "activation, hit test or layer style");
        }
    }
    static void Hidden()
    {
        using (var process = Process.GetCurrentProcess())
        {
            using (var w = new BorderWave())
            {
                w.Prepare(new Rectangle(-29000,-26000,420,252), 2, Point.Empty, 1);
                Check(w.Paint(0), "short edge upload");
                CheckHidden(w);
                w.Stop();
            }
            int handles = GetGuiResources(process.Handle, 0);
            using (var w = new BorderWave())
            {
                // Prepare+Paint only. Never reveal a test strip.
                Rectangle m = new Rectangle(-26500,-22600,2560,1440);
                w.Prepare(m, 0, new Point(m.Left, m.Top + 600), 1);
                Check(w.Paint(0), "large edge upload");
                CheckHidden(w);
                w.Stop();
                object pattern = Read(w, "pattern");
                w.Prepare(m, 1, Point.Empty, 1);
                Check(pattern == Read(w, "pattern"), "lost cached texture");
                int before = GetGuiResources(process.Handle, 0);
                var cpu = process.TotalProcessorTime;
                Stopwatch clock = Stopwatch.StartNew();
                const int n = 900;
                for (int i = 0; i < n; i++) Check(w.Paint(2 * i), "paint failed");
                clock.Stop();
                process.Refresh();
                double ms = (process.TotalProcessorTime - cpu).TotalMilliseconds;
                Console.WriteLine("PASS {0} hidden 2560x1440 perimeter updates, {1:F3} ms/frame wall, {2:F3} ms/frame process CPU",
                    n, clock.Elapsed.TotalMilliseconds / n, ms / n);
                Check(GetGuiResources(process.Handle,0) == before, "per-frame GDI leak");
                w.Stop(); w.Stop();
                CheckHidden(w);
                Check(!((Timer)Read(w,"timer")).Enabled, "stopped timer");
                w.Dispose();
                Check(!w.Paint(10), "disposed cache reused");
            }
            Check(GetGuiResources(process.Handle, 0) <= handles, "GDI objects leaked at disposal");
            Console.WriteLine("PASS no visible windows, no GDI leaks, cache reuse, Stop and Dispose");
        }
    }
    [STAThread] public static int Main()
    {
        try { Geometry(); Preview(); Hidden(); return 0; }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
    }
}
