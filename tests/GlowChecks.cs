using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using TwinDesk;

internal static class GlowChecks
{
    private sealed class Hidden : Form
    {
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80000 | 0x08000000 | 0x80;
                cp.X = cp.Y = -24000;
                return cp;
            }
        }
        protected override bool ShowWithoutActivation { get { return true; } }
    }
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);

    private static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception(what);
    }

    private static void Geometry()
    {
        foreach (float factor in new[] { 0f, float.NaN, 0.5f, 1f, 1.25f, 1.5f, 2f, 4f })
        for (int side = 0; side < 4; side++)
        using (var bmp = Glow.Draw(side, factor))
        {
            Rectangle area = new Rectangle(-1350, -44, 1350, 900);
            foreach (var pt in new[] { new Point(-500, 370), new Point(int.MinValue, int.MinValue), new Point(int.MaxValue, int.MaxValue) })
            {
                Rectangle rect = Glow.Place(area, pt, side, factor);
                Check(area.Contains(rect) && rect.Size == bmp.Size, "displaced from monitor");
                Check(side == 0 ? rect.Left == area.Left : side == 1 ? rect.Right == area.Right :
                    side == 2 ? rect.Top == area.Top : rect.Bottom == area.Bottom, "wrong edge");
                Check(Glow.Place(new Rectangle(2, 3, 1, 1), pt, side, factor) == new Rectangle(2, 3, 1, 1), "tiny bounds");
            }
            int max = 0;
            for (int y = 0; y < bmp.Height; y++)
            for (int x = 0; x < bmp.Width; x++)
            {
                int a = bmp.GetPixel(x, y).A;
                if (x == 0 || y == 0 || x == bmp.Width - 1 || y == bmp.Height - 1)
                    Check(a == 0, "opaque outer boundary");
                max = Math.Max(max, a);
            }
            Check(max > 195, "weak highlight");
        }
        Check(Glow.Place(Rectangle.Empty, Point.Empty, 0, 1).IsEmpty, "empty bounds");
        Console.WriteLine("PASS 4 edges, 8 scales, negative positions, corners, tiny dimensions and alpha boundary");
    }

    private static void Layered()
    {
        using (var fixture = new Hidden())
        {
            var h = fixture.Handle;
            Check(!IsWindowVisible(h), "fixture should be hidden");
            for (int i = 0; i < 4; ++i)
            using (var image = Glow.Draw(i, 1.5f))
            {
                var rect = new Rectangle(new Point(-24000, -24000), image.Size);
                Check(!Glow.Apply(IntPtr.Zero, rect, image, 255), "invalid handle");
                Check(!Glow.Apply(h, Rectangle.Empty, image, 255), "empty bounds");
                Check(Glow.Apply(h, rect, image, 255), "layered update");
                Check(Glow.Apply(h, rect, image, 94), "faded update");
                Check(Glow.Apply(h, new Rectangle(-24000, -24000, 1, 1), image, 0), "tiny transparent update");
            }
            Check(!IsWindowVisible(h), "fixture became visible");
        }
        Console.WriteLine("PASS UpdateLayeredWindow with own hidden fixture");
    }

    private static void Preview()
    {
        using (var preview = new Bitmap(880, 360))
        using (var g = Graphics.FromImage(preview))
        {
            g.Clear(Color.FromArgb(222, 229, 237));
            for (int panel = 0; panel < 2; panel++)
            {
                Rectangle monitor = new Rectangle(24 + panel * 428, 24, 404, 312);
                using (var brush = new SolidBrush(panel == 0 ? Color.FromArgb(17, 25, 41) : Color.White))
                    g.FillRectangle(brush, monitor);
                Point center = new Point(monitor.Left + monitor.Width / 2, monitor.Top + monitor.Height / 2);
                for (int side = 0; side < 4; side++)
                using (var mark = Glow.Draw(side, 2))
                    g.DrawImageUnscaled(mark, Glow.Place(monitor, center, side, 2).Location);
            }
            string target = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "source");
            if (new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory).Name == "source")
                target = AppDomain.CurrentDomain.BaseDirectory;
            Directory.CreateDirectory(target);
            preview.Save(Path.Combine(target, "glow.png"), ImageFormat.Png);
        }
    }

    [STAThread] public static int Main()
    {
        try { Geometry(); Layered(); Preview(); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }
}
