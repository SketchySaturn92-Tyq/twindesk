using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Windows.Forms;
using TwinDesk;

internal static class LiveImageChecks
{
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
    }
    private static void Reject(byte[] data)
    {
        try { using (var image = LiveImage.Decode(data)) {} }
        catch (InvalidDataException) { return; }
        throw new Exception("accepted invalid image");
    }
    private static void RejectEncode(Bitmap bmp)
    {
        try { LiveImage.Encode(bmp, 100); }
        catch (InvalidDataException) { return; }
        throw new Exception("accepted oversized encode");
    }
    private static void Equality()
    {
        Check(LiveImage.Same(null, null) && !LiveImage.Same(null, new byte[0]) &&
            !LiveImage.Same(new byte[2], new byte[3]), "null/length equality");
        var random = new Random(71);
        foreach (int n in new[] { 0, 1, 7, 8, 9, 15, 16, 17, 65001, 1048576 })
        {
            byte[] x = new byte[n];
            random.NextBytes(x);
            byte[] y = (byte[])x.Clone();
            Check(LiveImage.Same(x, y), "equal buffers");
            if (n == 0) continue;
            foreach (int i in new[] { 0, n / 2, n - 1 })
            {
                y[i] ^= 1;
                Check(!LiveImage.Same(x, y), "offset difference");
                y[i] ^= 1;
            }
        }
        Console.WriteLine("PASS exact byte equality, tail bytes and large buffers");
    }

    private static Bitmap Shapes(int width, int height)
    {
        Bitmap bmp = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.MidnightBlue);
            g.FillRectangle(Brushes.Orange, 0, 0, width / 3, height / 2);
            g.FillEllipse(Brushes.Turquoise, width / 2, height / 4, width / 3, height / 2);
            for (int i = 0; i < 12; i++)
                g.DrawLine(Pens.White, 0, height - 18 - 5 * i, width / 3, height - 5 * i - 3);
        }
        return bmp;
    }

    private static void InvalidSizesAndHeaders()
    {
        Reject(new byte[0]);
        Reject(new byte[1024 * 1024 + 1]);
        Reject(new byte[] { 255, 216, 255, 217 });
        Reject(new byte[] { 255, 216, 255, 224, 255, 255, 255, 217 });
        Reject(new byte[] { 255, 216, 255, 192, 0 });
        using (var bmp = new Bitmap(3841, 40)) RejectEncode(bmp);
        using (var bmp = new Bitmap(40, 3841)) RejectEncode(bmp);
        using (var bmp = new Bitmap(3000, 3000)) RejectEncode(bmp);
        using (var bmp = Shapes(348, 215))
        {
            byte[] jpeg = LiveImage.Encode(bmp, 76);
            int sof = -1, sos = -1;
            for (int i = 2; i < jpeg.Length - 1; ++i)
            {
                if (jpeg[i] != 255) continue;
                if (jpeg[i + 1] == 192) sof = i;
                if (jpeg[i + 1] == 218) { sos = i; break; }
            }
            Check(sof > 0 && sos > sof, "expected synthetic baseline frame");
            foreach (int offset in new[] { 5, 7 })
            {
                var copy = (byte[])jpeg.Clone();
                copy[sof + offset] = copy[sof + offset + 1] = 255;
                Reject(copy);
                copy[sof + offset] = copy[sof + offset + 1] = 0;
                Reject(copy);
            }
            var tooMany = (byte[])jpeg.Clone();
            tooMany[sof + 5] = 12; tooMany[sof + 7] = 12;
            Reject(tooMany);
            var shortFile = new byte[jpeg.Length - 1];
            Buffer.BlockCopy(jpeg, 0, shortFile, 0, shortFile.Length);
            Reject(shortFile);
            var doubleFrame = new byte[jpeg.Length + sos - sof];
            Buffer.BlockCopy(jpeg, 0, doubleFrame, 0, sos);
            Buffer.BlockCopy(jpeg, sof, doubleFrame, sos, jpeg.Length - sof);
            Reject(doubleFrame);
            var tail = new byte[jpeg.Length + 1];
            Buffer.BlockCopy(jpeg, 0, tail, 0, jpeg.Length);
            Reject(tail);
        }
        using (var noisy = new Bitmap(3840, 2160, PixelFormat.Format24bppRgb))
        {
            var data = noisy.LockBits(new Rectangle(0, 0, noisy.Width, noisy.Height),
                ImageLockMode.WriteOnly, noisy.PixelFormat);
            try
            {
                var row = new byte[noisy.Width * 3];
                var random = new Random(380);
                for (int y = 0; y < noisy.Height; ++y)
                {
                    random.NextBytes(row);
                    Marshal.Copy(row, 0, IntPtr.Add(data.Scan0, y * data.Stride), row.Length);
                }
            }
            finally { noisy.UnlockBits(data); }
            RejectEncode(noisy);
            var encoder = new LiveImage.Compressor();
            var elapsed = Stopwatch.StartNew();
            for (int i = 0; i < 3; i++)
            {
                elapsed.Restart();
                byte[] bytes = encoder.Encode(noisy, 88);
                Console.WriteLine("PASS noisy 4K frame {0}: {1}x{2} q{3}, {4} B, encode {5:F1} ms", i + 1,
                    encoder.Size.Width, encoder.Size.Height, encoder.Quality, bytes.Length, elapsed.Elapsed.TotalMilliseconds);
                Check(bytes.Length <= 1048576 && bytes.Length > 0, "adaptive JPEG limit");
                using (var frame = LiveImage.Decode(bytes)) Check(frame.Size == encoder.Size, "adaptive size");
            }
            using (var g = Graphics.FromImage(noisy)) g.Clear(Color.Navy);
            encoder.Encode(noisy, 88);
            encoder.Encode(noisy, 88);
            Check(encoder.Size == noisy.Size && encoder.Quality == 88, "quality recovery");
        }
        Console.WriteLine("PASS 1 MiB, 3840 long edge and 8.29 MP bounds, malformed and duplicate frame headers");
    }

    private static void RoundTrip(int w, int h)
    {
        using (var bmp = Shapes(w, h))
        {
            byte[] jpeg = LiveImage.Encode(bmp, 75);
            using (var image = LiveImage.Decode(jpeg))
            {
                Array.Clear(jpeg, 0, jpeg.Length);
                var pixel = image.GetPixel(20, 20);
                Check(image.Size == bmp.Size && pixel.R > 225 && pixel.G > 120 && pixel.B < 40, "image ownership or color");
                image.SetPixel(20, 20, Color.Red);
                Check(bmp.GetPixel(20, 20).G > 120, "source modified via decode");
            }
            int bytes = 0;
            var clock = Stopwatch.StartNew();
            var encoder = new LiveImage.Compressor();
            double encodeTime = 0, decodeTime = 0;
            const int frames = 12;
            for (int n = 0; n < frames; ++n)
            {
                clock.Restart();
                byte[] copy = encoder.Encode(bmp, 88);
                encodeTime += clock.Elapsed.TotalMilliseconds;
                clock.Restart();
                using (var image = LiveImage.Decode(copy)) Check(image.Size == bmp.Size, "round trip size");
                decodeTime += clock.Elapsed.TotalMilliseconds;
                if (n > 0) Check(LiveImage.Same(copy, jpeg), "unstable encoding");
                jpeg = copy;
                bytes = copy.Length;
            }
            Console.WriteLine("PASS {0} synthetic {1}x{2} q88 JPEG round trips, {3} B, encode {4:F2} ms, decode {5:F2} ms",
                frames, w, h, bytes, encodeTime / frames, decodeTime / frames);
        }
    }

    // Supply two ordinary memory surfaces with a synthetic DWM-style inset.
    // This never obtains a desktop DC or sends input to an application.
    private static void DirtyRegions()
    {
        var type = typeof(ShareSource).GetNestedType("Surface", BindingFlags.NonPublic);
        var diff = type.GetMethod("Difference");
        var crop = type.GetMethod("Region");
        var image = type.GetField("Image");
        var random = new Random(185);
        foreach (var view in new[] { new Rectangle(0,0,1,1), new Rectangle(2,3,15,17),
            new Rectangle(5,8,343,265), new Rectangle(0,0,2560,1440) })
        {
            var storage = new Size(view.Width + view.Left + 7, view.Height + view.Top + 4);
            using (var a = (IDisposable)Activator.CreateInstance(type, storage, view))
            using (var b = (IDisposable)Activator.CreateInstance(type, storage, view))
            {
                var first = (Bitmap)image.GetValue(a);
                var next = (Bitmap)image.GetValue(b);
                using (var g = Graphics.FromImage(first)) g.Clear(Color.MidnightBlue);
                using (var g = Graphics.FromImage(next)) g.Clear(Color.MidnightBlue);
                Check(((Rectangle)diff.Invoke(a, new object[] { b })).IsEmpty, "initial exact comparison");
                for (int i = 0; i < 45; i++)
                {
                    int w = view.Width, h = view.Height;
                    var pt = i == 0 ? Point.Empty : i == 1 ? new Point(w - 1, h - 1) :
                        new Point(random.Next(w), random.Next(h));
                    var other = i < 15 ? pt : new Point(random.Next(w), random.Next(h));
                    next.SetPixel(pt.X, pt.Y, Color.Turquoise);
                    next.SetPixel(other.X, other.Y, Color.Turquoise);
                    Rectangle dirty = (Rectangle)diff.Invoke(b, new object[] { a });
                    int x = Math.Min(pt.X, other.X) & ~15, y = Math.Min(pt.Y, other.Y) & ~15;
                    int right = Math.Min(w, (Math.Max(pt.X, other.X) & ~15) + 16);
                    int bottom = Math.Min(h, (Math.Max(pt.Y, other.Y) & ~15) + 16);
                    Check(dirty == Rectangle.FromLTRB(x, y, right, bottom), "dirty region lost pixels or alignment");
                    using (var patch = (Bitmap)crop.Invoke(b, new object[] { dirty }))
                    {
                        Check(patch.GetPixel(pt.X - x, pt.Y - y).ToArgb() == Color.Turquoise.ToArgb(), "patch origin");
                        Check(patch.GetPixel(other.X - x, other.Y - y).ToArgb() == Color.Turquoise.ToArgb(), "patch stride");
                    }
                    next.SetPixel(pt.X, pt.Y, Color.MidnightBlue);
                    next.SetPixel(other.X, other.Y, Color.MidnightBlue);
                }
            }
        }
        Console.WriteLine("PASS 180 synthetic region checks, including 1x1, odd stride, inset and opposite corners");
    }

    private static void NoSelfCapture()
    {
        // Never show this local fixture, move a window or sample any screen.
        using (var form = new Form { ShowInTaskbar = false })
        {
            foreach (var h in new[] { form.Handle, IntPtr.Zero })
            {
                var source = new ShareSource(false, h);
                Point p;
                Check(source.Bounds.IsEmpty && !source.CanType && !source.Map(32768, 32768, out p),
                    "own/empty window must not receive control");
                using (var frame = source.Capture()) Check(frame == null, "window mode fell back to desktop");
            }
        }
        Console.WriteLine("PASS hidden own window and missing window refused without fallback");
    }

    [STAThread] public static int Main()
    {
        try
        {
            Equality();
            InvalidSizesAndHeaders();
            DirtyRegions();
            RoundTrip(349, 215);
            RoundTrip(1440, 900);
            RoundTrip(2560, 1440);
            RoundTrip(3840, 2160);
            RoundTrip(1440, 2560);
            NoSelfCapture();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.GetType().Name + " " + ex.Message);
            return 1;
        }
    }
}
