using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace TwinDesk
{
    // Single JPEG pictures for the live view, without any image files or caches.
    internal static class LiveImage
    {
        const int MaxBytes = 1024 * 1024;
        static readonly ImageCodecInfo Jpeg = FindEncoder();

        static ImageCodecInfo FindEncoder()
        {
            foreach (var codec in ImageCodecInfo.GetImageEncoders())
                if (codec.FormatID == ImageFormat.Jpeg.Guid) return codec;
            throw new InvalidOperationException("未找到 Windows JPEG 编码器。");
        }

        static void ValidateSize(int width, int height)
        {
            if (width < 1 || height < 1 || width > ShareSource.MaxDimension || height > ShareSource.MaxDimension ||
                (long)width * height > ShareSource.MaxPixels)
                throw new InvalidDataException("邻屏画面尺寸超出范围。");
        }

        // A discarded large image must not grow the managed staging buffer to
        // several megabytes. Keep the encoded byte count for the next attempt.
        sealed class BufferStream : MemoryStream
        {
            public int Count;
            public BufferStream() : base(65536) {}
            public void Reset() { Position = 0; SetLength(0); Count = 0; }
            public override void Write(byte[] bytes, int offset, int count)
            {
                int end = checked((int)Position + count);
                Count = Math.Max(Count, end);
                if (Count <= MaxBytes) base.Write(bytes, offset, count);
                else Position = end;
            }
        }

        static int Compress(Bitmap bmp, int quality, BufferStream stream)
        {
            if (bmp == null) throw new ArgumentNullException("bmp");
            if (quality < 1 || quality > 100) throw new ArgumentOutOfRangeException("quality");
            ValidateSize(bmp.Width, bmp.Height);
            stream.Reset();
            using (var parameters = new EncoderParameters(1))
            {
                parameters.Param[0] = new EncoderParameter(Encoder.Quality, (long)quality);
                bmp.Save(stream, Jpeg, parameters);
            }
            int bytes = Math.Max(stream.Count, (int)stream.Length);
            if (bytes < 1) throw Invalid();
            return bytes;
        }

        public static byte[] Encode(Bitmap bmp, int quality)
        {
            using (var memory = new BufferStream())
            {
                if (Compress(bmp, quality, memory) > MaxBytes)
                    throw new InvalidDataException("画面超过 1 MiB，请降低画质。");
                return memory.ToArray();
            }
        }

        // One compressor per live view, with no retained screen images.
        // First keep native resolution and reduce JPEG quality. Only an unusually
        // dense scene falls back to fewer pixels, with limited retries and a
        // gradual return to native size as soon as the scene becomes simpler.
        internal sealed class Compressor
        {
            readonly BufferStream buffer = new BufferStream();
            int qualityCap = 100;
            double scale = 1.0;
            Size input;
            public int Quality { get; private set; }
            public Size Size { get; private set; }
            public byte[] Encode(Bitmap image, int quality)
            {
                if (image == null) throw new ArgumentNullException("image");
                if (quality < 1 || quality > 100) throw new ArgumentOutOfRangeException("quality");
                ValidateSize(image.Width, image.Height);
                if (input != image.Size)
                {
                    input = image.Size; qualityCap = 100; scale = 1;
                }
                int q = Math.Min(qualityCap, quality);
                for (int pass = 0; pass < 4; pass++)
                {
                    int bytes;
                    Size = new Size(Math.Max(1, (int)(input.Width * scale)), Math.Max(1, (int)(input.Height * scale)));
                    if (Size == input) bytes = Compress(image, q, buffer);
                    else using (var smaller = new Bitmap(Size.Width, Size.Height, PixelFormat.Format24bppRgb))
                    {
                        using (var g = Graphics.FromImage(smaller))
                        {
                            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                            g.DrawImage(image, new Rectangle(Point.Empty, Size), 0, 0, input.Width, input.Height, GraphicsUnit.Pixel);
                        }
                        bytes = Compress(smaller, q, buffer);
                    }
                    if (bytes <= MaxBytes)
                    {
                        Quality = q;
                        qualityCap = q;
                        if (bytes < MaxBytes / 3 && bytes < MaxBytes * .68 * scale * scale)
                        {
                            qualityCap = quality;
                            scale = 1;
                        }
                        else if (bytes < MaxBytes * 2 / 3)
                        {
                            if (scale < 1) scale = Math.Min(1, scale * 1.08);
                            else qualityCap = Math.Min(quality, q + 3);
                        }
                        return buffer.ToArray();
                    }
                    double ratio = (MaxBytes * .83) / bytes;
                    if (pass == 0 && q > 37 && ratio > .31)
                    {
                        q = Math.Max(36, Math.Min(q - 7, (int)(q * Math.Pow(ratio, .74))));
                    }
                    else
                    {
                        // Last attempt stays well below the cap even for random noise.
                        scale = pass >= 2 ? Math.Min(.27, scale * .6) : scale * Math.Pow(ratio, .39);
                        q = Math.Min(q, pass >= 2 ? 55 : 72);
                    }
                }
                throw new InvalidDataException("此画面超过传输上限。");
            }
        }

        static InvalidDataException Invalid()
        {
            return new InvalidDataException("JPEG 画面不完整或格式无效。");
        }

        static int Word(byte[] data, int index)
        {
            return (data[index] << 8) | data[index + 1];
        }

        // Check the outer JPEG marker stream before handing any pixels to GDI+.
        // Respect segment lengths (APP data can contain thumbnails), byte stuffing
        // and restart markers. Reject a second frame or a changed height (DNL).
        static Size Inspect(byte[] data)
        {
            if (data.Length < 4 || data.Length > MaxBytes || Word(data, 0) != 0xffd8)
                throw Invalid();
            int index = 2, components = 0;
            Size dimensions = Size.Empty;
            bool scan = false, pixels = false, sawScan = false;
            int headers = 0, scans = 0;
            while (index < data.Length)
            {
                if (scan)
                {
                    int marker = Array.IndexOf(data, (byte)0xff, index);
                    if (marker < 0) throw Invalid();
                    if (marker > index) pixels = true;
                    index = marker;
                }
                if (data[index++] != 0xff) throw Invalid();
                while (index < data.Length && data[index] == 0xff) ++index;
                if (index >= data.Length) throw Invalid();
                int tag = data[index++];
                if (scan && tag == 0) { pixels = true; continue; }
                if (scan && tag >= 0xd0 && tag <= 0xd7) continue;
                if (scan && !pixels) throw Invalid();
                scan = false;
                if (tag == 0xd9)
                {
                    if (sawScan && index == data.Length) return dimensions;
                    throw Invalid();
                }

                if (++headers > 512 || index + 2 > data.Length) throw Invalid();
                int length = Word(data, index);
                if (length < 2 || index + length > data.Length) throw Invalid();
                if (tag == 0xc0 || tag == 0xc1 || tag == 0xc2)
                {
                    // Baseline, extended sequential or progressive 8-bit JPEG.
                    if (components != 0 || length < 11 || data[index + 2] != 8) throw Invalid();
                    int height = Word(data, index + 3), width = Word(data, index + 5);
                    ValidateSize(width, height);
                    components = data[index + 7];
                    if ((components != 1 && components != 3) || length != 8 + 3 * components) throw Invalid();
                    dimensions = new Size(width, height);
                }
                else if (tag == 0xda)
                {
                    if (++scans > 32 || components == 0 || length < 8) throw Invalid();
                    int count = data[index + 2];
                    if (count == 0 || count > components || length != 6 + 2 * count) throw Invalid();
                    scan = sawScan = true;
                    pixels = false;
                }
                else if (!(tag >= 0xe0 && tag <= 0xef) && tag != 0xfe && tag != 0xdb &&
                    tag != 0xc4 && !(tag == 0xdd && length == 4))
                    throw Invalid();
                index += length;
            }
            throw Invalid();
        }

        // Ask GDI+ for BGR pixels directly in the destination bitmap. Wrapping
        // the decoded source with new Bitmap(image) otherwise converts it
        // through an extra 32-bit drawing surface, even for baseline JPEG.
        static Bitmap Detached(Bitmap source, Size size)
        {
            const PixelFormat format = PixelFormat.Format24bppRgb;
            var rect = new Rectangle(Point.Empty, size);
            var copy = new Bitmap(size.Width, size.Height, format);
            try
            {
                var dst = copy.LockBits(rect, ImageLockMode.WriteOnly, format);
                try
                {
                    var data = new BitmapData { Width = size.Width, Height = size.Height,
                        PixelFormat = format, Scan0 = dst.Scan0, Stride = dst.Stride };
                    var read = source.LockBits(rect, ImageLockMode.ReadOnly | ImageLockMode.UserInputBuffer, format, data);
                    try
                    {
                        if (read.Scan0 != dst.Scan0 || read.Stride != dst.Stride) throw Invalid();
                    }
                    finally { source.UnlockBits(read); }
                }
                finally { copy.UnlockBits(dst); }
                return copy;
            }
            catch { copy.Dispose(); throw; }
        }

        public static Bitmap Decode(byte[] jpeg)
        {
            if (jpeg == null) throw new ArgumentNullException("jpeg");
            Size size = Inspect(jpeg);
            try
            {
                using (var stream = new MemoryStream(jpeg, false))
                using (var image = Image.FromStream(stream, false, true))
                {
                    if (!(image is Bitmap) || image.RawFormat.Guid != ImageFormat.Jpeg.Guid || image.Size != size) throw Invalid();
                    // Force a detached bitmap while the decoder's backing stream is alive.
                    return Detached((Bitmap)image, size);
                }
            }
            catch (ArgumentException e) { throw new InvalidDataException("无法读取 JPEG 画面。", e); }
            catch (ExternalException e) { throw new InvalidDataException("无法解码 JPEG 画面。", e); }
        }

        internal static bool Same(byte[] a, byte[] b)
        {
            if (Object.ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            int i = 0;
            for (; i <= a.Length - 8; i += 8)
                if (BitConverter.ToInt64(a, i) != BitConverter.ToInt64(b, i)) return false;
            for (; i < a.Length; ++i)
                if (a[i] != b[i]) return false;
            return true;
        }
    }
}
