using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using TwinDesk;

// In-memory synthetic patches only. No capture, desktop input, window or display.
// The initial full JPEG, authentication and final ACK drain are outside the timer.
internal sealed class PatchLoopChecks : ILocalPointer
{
    const int Token = 753;
    static readonly Size Size = new Size(2560, 1440);
    static readonly long Frequency = Stopwatch.Frequency;
    readonly long[] starts = new long[512];
    readonly List<double> delay = new List<double>();
    readonly FramePacer pacer = new FramePacer();
    readonly Bitmap canvas = new Bitmap(Size.Width, Size.Height, PixelFormat.Format24bppRgb);
    Session host, guest;
    int merged, ack;
    long finish, bytes;
    public Rectangle Area { get { return new Rectangle(Point.Empty, Size); } }
    public void Move(int x, int y) { throw new InvalidOperationException(); }
    public void Key(int k, bool down) { throw new InvalidOperationException(); }
    public void Button(int b, bool down) { throw new InvalidOperationException(); }
    public void Wheel(int delta) { throw new InvalidOperationException(); }
    public void Release() {}
    public void Dispose() {}

    static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    static Rectangle Block(int seq)
    {
        return new Rectangle(16 + 8 * ((seq - 2) % 290), 640, 160, 96);
    }

    void Receive(Packet p)
    {
        Check(p.Type == Op.Frame && p.A == Token && p.B > merged, "Frame order");
        Point at;
        Size size;
        int basis;
        using (var decoded = FrameDelta.Decode(p.Image, p.B, true, out at, out size, out basis))
        {
            if (p.B == 1) Check(basis == 0 && decoded.Size == Size, "Missing initial canvas");
            else Check(size == Size && basis > 0 && basis <= merged && decoded.Width < Size.Width, "Wrong patch base");
            using (var g = Graphics.FromImage(canvas)) g.DrawImageUnscaled(decoded, at);
        }
        long now = Stopwatch.GetTimestamp();
        if (p.B > 1)
        {
            var block = Block(p.B);
            Check(canvas.GetPixel(block.X + 80, 688).R > 240 &&
                canvas.GetPixel(block.X - 4, 688).R < 15, "Wrong new pixel or stale trailing edge");
            if (now < Interlocked.Read(ref finish))
            {
                bytes += p.Image.Length;
                delay.Add((now - Interlocked.Read(ref starts[p.B])) * 1000.0 / Frequency);
            }
        }
        merged = p.B;
        // Exercise both credits, including a patch based on the earlier canvas.
        if (p.B != 2) host.Send(Op.Seen, Token, p.B);
    }

    void Confirm(Packet p)
    {
        Check(p.Type == Op.Seen && p.A == Token && p.B > ack, "Bad cumulative Seen");
        Volatile.Write(ref ack, p.B);
        pacer.Signal();
    }

    void Stream()
    {
        using (var source = new Bitmap(Size.Width, Size.Height, PixelFormat.Format24bppRgb))
        {
            var encoder = new LiveImage.Compressor();
            guest.OfferFrame(Token, 1, LiveImage.Encode(source, 88));
            Check(SpinWait.SpinUntil(() => Volatile.Read(ref ack) == 1, 3000), "No initial canvas");
            int seq = 1, peak = 0;
            Rectangle previous = Rectangle.Empty;
            long next = Stopwatch.GetTimestamp(), stop = next + 2 * Frequency;
            Interlocked.Exchange(ref finish, stop);
            while (Stopwatch.GetTimestamp() < stop)
            {
                int basis = Volatile.Read(ref ack);
                if (seq - basis >= 2) { pacer.Wait(100); continue; }
                long now = Stopwatch.GetTimestamp();
                if (now < next) { pacer.Until(Math.Min(next, stop)); continue; }
                next = now + FramePacer.Step;
                Interlocked.Exchange(ref starts[seq + 1], now);
                var block = Block(seq + 1);
                var changed = seq == 1 ? block : Rectangle.Union(block, Block(seq));
                using (var g = Graphics.FromImage(source))
                {
                    g.FillRectangle(Brushes.Black, changed);
                    g.FillRectangle(Brushes.White, block);
                    g.FillRectangle(Brushes.SteelBlue, block.X + 8, block.Y + 8, 144, 16);
                }
                Rectangle area = FrameDelta.Region(changed, previous, Size, seq - basis, Math.Min(seq, 2));
                previous = changed;
                byte[] data;
                using (var crop = source.Clone(area, source.PixelFormat))
                    data = FrameDelta.Pack(encoder.Encode(crop, 92), area.Location, Size, basis);
                Check(data != null, "Patch encoding failed");
                guest.OfferFrame(Token, ++seq, data);
                peak = Math.Max(peak, seq - basis);
            }
            Check(SpinWait.SpinUntil(() => Volatile.Read(ref ack) == seq, 3000), "Last patch not acknowledged");
            Check(peak == 2 && merged == seq && delay.Count > 0 && delay.Count < seq, "Credit or accounting error");
            delay.Sort();
            Console.WriteLine("PASS local synthetic 2560x1440 canvas, 160x96 moving block, max {0} in flight", peak);
            Console.WriteLine("{0} merged in 2 s ({1:F1} updates/s), {2:F1} KiB/s patch payload, " +
                "draw/encode -> TLS -> decode/merge p50 {3:F3} ms p95 {4:F3} ms. No screen capture or presentation.",
                delay.Count, delay.Count / 2.0, bytes / 2048.0, delay[(delay.Count - 1) / 2],
                delay[(delay.Count * 95 + 99) / 100 - 1]);
        }
    }

    void Run(Peer a, Peer b)
    {
        using (pacer)
        using (canvas)
        using (host = new Session(a, true))
        using (guest = new Session(b, false))
        {
            host.Control = Receive;
            guest.Control = Confirm;
            var left = Task.Factory.StartNew(() => host.Run(null), TaskCreationOptions.LongRunning);
            var right = Task.Factory.StartNew(() => guest.Run(this), TaskCreationOptions.LongRunning);
            try
            {
                Check(SpinWait.SpinUntil(() => host.PeerRevision >= 5 && guest.PeerRevision >= 5 &&
                    host.Remote == Area, 3000), "Session negotiation");
                host.Watching = guest.Watching = true;
                Stream();
            }
            finally
            {
                host.Dispose();
                guest.Dispose();
                Check(Task.WaitAll(new[] { left, right }, 4500), "Reader shutdown");
            }
        }
    }

    static void Exercise(string left, string right)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            using (var a = new Device(left))
            using (var b = new Device(right))
            using (var socket = new TcpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                a.Remember(b.Fingerprint);
                b.Remember(a.Fingerprint);
                listener.Start(1);
                socket.Connect((IPEndPoint)listener.LocalEndpoint);
                using (var accepted = listener.AcceptTcpClient())
                using (var h = new Peer(accepted, true, a, a.Fingerprint, false))
                using (var g = new Peer(socket, false, b, a.Fingerprint, false))
                {
                    var auth = Task.Factory.StartNew(() => h.Authenticate((name, code) => false));
                    g.Authenticate((name, code) => false);
                    Check(auth.Wait(6000) && h.Tls.IsMutuallyAuthenticated && g.Tls.IsMutuallyAuthenticated &&
                        !h.NewPair && !g.NewPair, "Mutual authentication");
                    new PatchLoopChecks().Run(h, g);
                }
            }
        }
        finally { listener.Stop(); }
    }

    public static void Main()
    {
        var area=new Size(2560,1440);
        var first=new Rectangle(16,64,80,48);
        var next=new Rectangle(80,48,64,80);
        var full=new Rectangle(Point.Empty,area);
        Check(FrameDelta.Region(next,first,area,1,2)==Rectangle.Union(first,next),"skipped patch must include both changes");
        Check(FrameDelta.Region(next,first,area,0,1)==next,"confirmed patch too large");
        Check(FrameDelta.Region(next,first,area,1,1)==full,"unconfirmed new canvas");
        using(var crop=new Bitmap(64,80)){
            byte[] encoded=LiveImage.Encode(crop,90);
            var data=FrameDelta.Pack(encoded,next.Location,area,1);
            int rejected=0;
            for(int i=0;i<4;++i){
                byte[] bad=(byte[])data.Clone();
                if(i==0){bad[4]=255;bad[5]=9;}
                if(i==1){bad[9]=255;}
                if(i==2)bad[12]=0;
                try{Point origin;Size bounds;int basis;
                    using(var invalidImage=FrameDelta.Decode(bad,2,i!=3,out origin,out bounds,out basis)){}
                }catch(InvalidDataException){rejected++;}
            }
            Check(rejected==4,"invalid patch accepted");
        }
        Console.WriteLine("PASS skipped, resized, invalid bounds, invalid base and legacy patch gates");
        var output = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        string folder = output.Name == "transport" ? output.FullName : Path.Combine(output.FullName, "transport");
        string root = Path.Combine(folder, "Patch-" + Guid.NewGuid().ToString("N"));
        string a = Path.Combine(root, "a"), b = Path.Combine(root, "b");
        try { Exercise(a, b); }
        catch (Exception e) { Console.Error.WriteLine(e.GetBaseException().Message); Environment.ExitCode = 1; }
        finally
        {
            foreach (string dir in new[] { a, b })
            {
                if (!Directory.Exists(dir)) continue;
                File.Delete(Path.Combine(dir, "peer.dat"));
                File.Delete(Path.Combine(dir, "device.dat"));
                Directory.Delete(dir);
            }
            if (Directory.Exists(root)) Directory.Delete(root);
        }
    }
}
