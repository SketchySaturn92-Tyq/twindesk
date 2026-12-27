using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using TwinDesk;

// Link only keyboard/Device.cs and keyboard/Session.cs. Both sockets use
// IPv4 loopback. The images are generated noise, and all input is synthetic.
// This exercises protocol dispatch, not the production consent or capture UI.
internal static class StreamChecks
{
    const int Token = 834, Burst = 10000, Rounds = 32;

    static void Check(bool value, string why)
    {
        if (!value) throw new InvalidOperationException(why);
    }

    static void Wait(Func<bool> condition, string why)
    {
        Check(SpinWait.SpinUntil(condition, 2800), why);
    }

    static byte[] Jpeg(int seed)
    {
        using (var image = new Bitmap(384, 216, PixelFormat.Format24bppRgb))
        using (var bytes = new MemoryStream())
        {
            var pixels = image.LockBits(new Rectangle(0, 0, image.Width, image.Height),
                ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                byte[] noise = new byte[pixels.Stride * image.Height];
                new Random(seed).NextBytes(noise);
                Marshal.Copy(noise, 0, pixels.Scan0, noise.Length);
            }
            finally { image.UnlockBits(pixels); }
            image.Save(bytes, ImageFormat.Jpeg);
            return bytes.ToArray();
        }
    }

    sealed class FakePointer : ILocalPointer
    {
        public volatile int X, Wheels, Releases;
        public volatile bool Disposed;
        int stage;
        public Rectangle Area { get { return new Rectangle(0, 0, 4096, 2160); } }
        public void Move(int x, int y)
        {
            Check(y == 410 && x > X, "Coordinates out of order");
            X = x;
        }
        public void Button(int id, bool down)
        {
            Check(id == 0 && stage == (down ? 0 : 1) && X == 1001 + Wheels * 2 + stage,
                "Click at wrong coordinates or out of order");
            ++stage;
        }
        public void Key(int key, bool down)
        {
            Check(key == 65 && stage == (down ? 2 : 3), "Key order");
            ++stage;
        }
        public void Wheel(int delta)
        {
            Check(delta == 120 && stage == 4, "Wheel out of order");
            stage = 0;
            Wheels++;
        }
        public void Release() { Releases++; }
        public void Dispose() { Disposed = true; }
    }

    sealed class Harness
    {
        readonly byte[][] images = { Jpeg(1), Jpeg(2) };
        readonly FakePointer fake = new FakePointer();
        readonly long[] receipts = new long[17];
        readonly ManualResetEventSlim resume = new ManualResetEventSlim(false);
        Session main, guest;
        volatile int pulled, seen, latest, frames, stopped, denied, motion;
        volatile bool idle, entered, firstReceived;
        int samples;

        void MainControl(Packet p)
        {
            if (p.Type == Op.EndView)
            {
                Check(p.A == Token + 1 && p.B == 1, "Wrong rejection");
                main.Watching = false;
                denied = p.A;
                return;
            }
            Check(p.Type == Op.Frame && p.D == 0 && p.A == Token && p.B > latest && p.C == p.Image.Length &&
                p.Image.SequenceEqual(images[p.B & 1]), "Unexpected frame ID, order, length or contents");
            if (p.B == 1)
            {
                // Hold only this mock's reader so movement acknowledgements cannot
                // arrive yet. Both TLS writers and the other reader remain live.
                firstReceived = true;
                Check(resume.Wait(3500), "Test reader was not released");
            }
            frames++;
            latest = p.B;
            // Only confirm the burst's final image after the stalled reader resumes.
            if (p.B > Burst && p.B != Burst + Rounds + 1) main.Send(Op.Seen, p.A, p.B);
        }

        void GuestControl(Packet p)
        {
            if (p.Type == Op.Pull && p.A == Token + 1)
            {
                guest.Send(Op.EndView, p.A, 1); // mock user denied the second request
                return;
            }
            Check(p.A == Token, "Wrong control token");
            switch (p.Type)
            {
                case Op.Pull:
                    Check(p.B == 1 && !guest.Active, "Unexpected Pull");
                    guest.Watching = true;
                    pulled = p.A;
                    break;
                case Op.Seen:
                    Check(p.B > seen && p.B <= latest, "Seen is out of order");
                    seen = p.B;
                    break;
                case Op.ViewIdle: idle = p.B != 0; break;
                case Op.EndView:
                    Check(!guest.Active && p.B == 0, "EndView did not release active input");
                    guest.Watching = false;
                    stopped = p.A;
                    break;
                default: throw new InvalidOperationException("Unexpected guest control packet");
            }
        }

        bool RouteInput(Packet p, ILocalPointer pointer)
        {
            Check(Object.ReferenceEquals(pointer, fake), "Wrong input target");
            if (p.Type == Op.Leave) { entered = false; return false; }
            if (p.Type == Op.Enter)
            {
                if (p.C == 0) return false; // after stop, use the ordinary KVM path
                Check(p.D == Token && guest.Watching, "View Enter did not match");
                entered = true;
                pointer.Move(p.A, p.B);
                return true;
            }
            if (!entered) return false;
            if (p.Type != Op.Move) return false; // ordinary mock handles ordered clicks/keys
            Check(p.D == motion + 1, "Unexpected transmitted motion sequence");
            if (p.D < receipts.Length) receipts[p.D] = Stopwatch.GetTimestamp();
            motion = p.D;
            pointer.Move(p.A, p.B);
            return true;
        }

        void MotionAndFrames()
        {
            main.Watching = true;
            main.Send(Op.Pull, Token, 1);
            Wait(() => pulled == Token && guest.Watching, "Pull");
            guest.OfferFrame(Token, 1, null);
            guest.OfferFrame(Token, 1, new byte[15]);
            guest.OfferFrame(Token, 1, new byte[1048577]);
            main.Send(Op.Enter, 1, 410, 1, Token);
            Wait(() => guest.Active && entered && fake.X == 1, "View Enter");
            guest.OfferFrame(Token, 1, images[1]);
            Wait(() => firstReceived, "Initial frame");
            for (int n = 2; n <= 11; ++n)
            {
                main.Send(Op.Move, n, 410);
                Wait(() => fake.X == n, "Motion stalled before 10 unacknowledged positions");
            }
            // Keep offering fresh samples even on PCs with a coarse timer tick.
            var stalled = Stopwatch.StartNew();
            int x = 12;
            while (stalled.ElapsedMilliseconds < 120 && x < 950 && motion < 16)
            {
                main.Send(Op.Move, x++, 410);
                long tick = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 1000;
                while (Stopwatch.GetTimestamp() < tick) Thread.SpinWait(16);
            }
            Check(motion == 16 && fake.X > 11 && fake.X < 950, "Fresh positions stalled with delayed ACKs");
            double span = (receipts[16] - receipts[11]) * 1000.0 / Stopwatch.Frequency;
            Check(span >= 24, "Extra motion window consumed as one burst");
            int capped = fake.X;
            for (; x <= 1000; ++x) main.Send(Op.Move, x, 410);
            main.CheckPeer(); // A ping must not force a held position through.
            for (int n = 2; n <= Burst; ++n) guest.OfferFrame(Token, n, images[n & 1]);
            Thread.Sleep(60);
            Check(fake.X == capped && motion == 16, "Motion window overflow while ACKs delayed");
            resume.Set();
            // No extra input or control barrier to unstick the final isolated move.
            Wait(() => fake.X == 1000 && motion == 17, "ACK failed to flush retained position");
            Wait(() => latest == Burst, "Latest burst frame missing");
            main.Send(Op.Seen, Token, latest);
            Wait(() => seen == Burst, "Seen missing");
            Check(frames >= 2 && frames < Burst / 4, "Burst not coalesced");
            Console.WriteLine("PASS 10 + 6 paced moves ({0:F1} ms), capped, newest resumed after ACK; {1}/{2} JPEGs delivered, newest confirmed", span, frames, Burst);

            int before = frames;
            for (int i = 0; i < Rounds; ++i)
            {
                int n = Burst + i + 1;
                guest.OfferFrame(Token, n, images[n & 1]);
                main.Send(Op.Move, 1001 + 2 * i, 410);
                main.Send(Op.Button, 0, 1);
                main.Send(Op.Move, 1002 + 2 * i, 410);
                main.Send(Op.Button, 0, 0);
                main.Send(Op.Key, 65, 1);
                main.Send(Op.Key, 65, 0);
                main.Send(Op.Wheel, 120);
                Wait(() => seen == n && fake.Wheels == i + 1, "Concurrent input or JPEG stalled");
            }
            Check(frames == before + Rounds && motion == 17 + 2 * Rounds, "Lost frame or barrier");
            Console.WriteLine("PASS {0} simultaneous JPEG/Seen and move/click/key/wheel sequences", Rounds);
            int first = Burst + Rounds + 1;
            guest.OfferFrame(Token, first, images[first & 1]);
            Wait(() => latest == first && seen == first - 1, "First frame in window");
            guest.OfferFrame(Token, first + 1, images[(first + 1) & 1]);
            Wait(() => latest == first + 1 && seen == first + 1, "Second frame blocked on first Seen");
            Console.WriteLine("PASS two in-flight frames with cumulative Seen");
        }

        void StopAndIdle()
        {
            main.Send(Op.ViewIdle, Token, 1);
            Wait(() => idle, "ViewIdle on");
            main.Send(Op.ViewIdle, Token, 0);
            Wait(() => !idle, "ViewIdle off");
            // Even if a Leave has not arrived yet, an EndView must release input.
            int atEnd = fake.Releases;
            main.Watching = false;
            main.Send(Op.EndView, Token);
            Wait(() => stopped == Token && fake.Releases > atEnd && !guest.Watching && !guest.Active, "EndView");
            main.Send(Op.Leave);
            Wait(() => !entered, "Leave after EndView");
            main.Watching = true;
            main.Send(Op.Pull, Token + 1, 0);
            Wait(() => denied == Token + 1 && !main.Watching, "EndView after rejected Pull");
            int releases = fake.Releases;
            main.Send(Op.Enter, 2000, 410);
            main.Send(Op.Move, 2001, 410);
            main.Send(Op.Leave);
            Wait(() => fake.X == 2001 && !guest.Active && fake.Releases == releases + 2, "KVM after EndView");

            // Flush responses to the last move, then wait past a heartbeat.
            int previous = Volatile.Read(ref samples);
            main.CheckPeer();
            Wait(() => Volatile.Read(ref samples) > previous, "No post-view control response");
            Thread.Sleep(80);
            long bytes = main.BytesSent + guest.BytesSent;
            int delivered = frames;
            guest.OfferFrame(Token, Burst + Rounds + 1, images[1]);
            Thread.Sleep(1250);
            Check(!main.Closed && !guest.Closed && !main.Active && !guest.Active &&
                !main.Watching && !guest.Watching && frames == delivered &&
                bytes == main.BytesSent + guest.BytesSent, "Unexpected idle traffic or disconnection");
            Console.WriteLine("PASS ViewIdle, EndView both directions, KVM retained, 0 protocol bytes in 1250 ms idle");
        }

        public void Run(Peer a, Peer b)
        {
            using (main = new Session(a, true))
            using (guest = new Session(b, false))
            using (resume)
            {
                main.Control = MainControl;
                guest.Control = GuestControl;
                guest.ViewInput = RouteInput;
                main.Sample = delegate { Interlocked.Increment(ref samples); };
                var reader = Task.Factory.StartNew(() => guest.Run(fake), TaskCreationOptions.LongRunning);
                var writer = Task.Factory.StartNew(() => main.Run(null), TaskCreationOptions.LongRunning);
                try
                {
                    Wait(() => main.PeerRevision == 5 && guest.PeerRevision == 5 &&
                        main.Remote == fake.Area && Volatile.Read(ref samples) > 0, "V5 negotiation");
                    guest.OfferFrame(Token, 1, images[1]);
                    main.OfferFrame(Token, 1, images[1]);
                    Thread.Sleep(50);
                    Check(!firstReceived && !main.Watching && !guest.Watching, "Frame before Pull");
                    Console.WriteLine("PASS mutual TLS, v5 negotiation, initial bounds and inactive frame gate");
                    MotionAndFrames();
                    StopAndIdle();
                }
                finally
                {
                    resume.Set();
                    main.Dispose();
                    guest.Dispose();
                    Check(Task.WaitAll(new[] { reader, writer }, 4500) && fake.Disposed, "Worker shutdown");
                }
            }
        }
    }

    static void Send(Peer peer, Packet packet)
    {
        byte[] b = packet.Bytes();
        peer.Tls.Write(b, 0, b.Length);
    }

    // Independent wire peer. Tiny socket buffers intentionally back up the
    // return direction while a mock input continues in the forward direction.
    static void GuestWire(Peer host, Peer client, int protocol)
    {
        var fake = new FakePointer();
        byte[] image = new byte[1048576];
        new Random(5).NextBytes(image);
        host.Client.ReceiveBufferSize = 65536;
        client.Client.SendBufferSize = 16384;
        using (var guest = new Session(client, false))
        {
            var worker = Task.Factory.StartNew(() => guest.Run(fake), TaskCreationOptions.LongRunning);
            try
            {
                Send(host, new Packet(Op.Pulse, 42, protocol));
                Check(Packet.Read(host).Type == Op.Bounds, "Initial geometry");
                var pong = Packet.Read(host);
                Check(pong.Type == Op.Pong && pong.B == 5 && guest.PeerRevision == protocol, "Wire negotiation");
                Send(host, new Packet(Op.Enter, 1, 410));
                Wait(() => guest.Active && fake.X == 1, "Wire Enter");
                guest.Watching = true;
                if (protocol == 4)
                {
                    for (int i = 1; i <= 18; ++i)
                    {
                        Send(host, new Packet(Op.Move, i + 1, 410, 0, i));
                        var ack = Packet.Read(host);
                        Check(ack.Type == Op.Moved && ack.A == i, "v4 cumulative move ACK");
                    }
                    guest.OfferFrame(Token, 1, image);
                    var legacy = Packet.Read(host);
                    Check(legacy.Type == Op.Frame && legacy.C == image.Length && legacy.D == 0 &&
                        host.Read(legacy.C).SequenceEqual(image) && fake.X == 19, "v4 unbroken 1 MiB frame");
                    Console.WriteLine("PASS v4 host to v5 guest: 18 motion ACKs and legacy 1 MiB frame");
                    return;
                }
                byte[] moves = new byte[12 * 17];
                for (int i = 1; i <= 12; ++i)
                    new Packet(Op.Move, i + 1, 410, 0, i).Write(moves, (i - 1) * 17, i);
                host.Tls.Write(moves, 0, moves.Length);
                int count = 0, confirmed = 0;
                while (confirmed < 12)
                {
                    var ack = Packet.Read(host);
                    Check(ack.Type == Op.Moved && ack.A > confirmed && ack.A <= 12, "Unordered ACK");
                    ++count; confirmed = ack.A;
                }
                Check(count < 12, "ACKs were not combined");
                guest.OfferFrame(Token, 1, image);
                var frame = Packet.Read(host);
                Check(frame.Type == Op.Frame && frame.D == 1, "No v5 slices");
                Send(host, new Packet(Op.Move, 14, 410, 0, 13));
                Wait(() => fake.X == 14, "Return image blocked forward input");
                guest.OfferFrame(Token, 2, new byte[100]);
                guest.OfferFrame(Token, 3, new byte[120]);
                int at = 0, ackAt = -1;
                byte[] bytes = new byte[image.Length];
                while (at < image.Length)
                {
                    if (frame.Type == Op.Moved)
                    {
                        Check(frame.A == 13 && ackAt == -1, "Wrong interleaved ACK");
                        ackAt = at;
                    }
                    else
                    {
                        Check(frame.Type == Op.Frame && frame.A == Token && frame.B == 1 &&
                            frame.C == image.Length && frame.D == at + 1, "Missing or reordered slice");
                        int n = Math.Min(16384 - 34, image.Length - at);
                        Packet.Fill(host, bytes, at, n);
                        at += n;
                    }
                    if (at < image.Length) frame = Packet.Read(host);
                }
                Check(ackAt > 0 && ackAt < image.Length && bytes.SequenceEqual(image), "ACK blocked by full frame");
                frame = Packet.Read(host);
                Check(frame.Type == Op.Frame && frame.B == 3 && frame.D == 0 && frame.C == 120 &&
                    host.Read(frame.C).Length == 120, "Stale queued frame or corrupt small frame");
                Console.WriteLine("PASS v5 cumulative ACKs {0}/12; new ACK after {1} of 1048576 bytes; latest frame retained", count, ackAt);
            }
            finally
            {
                guest.Dispose();
                Check(worker.Wait(4000), "Wire guest cleanup");
            }
        }
    }

    static Packet ReadHostInput(Peer peer)
    {
        var p = Packet.Read(peer);
        while (p.Type == Op.Pulse)
        {
            Send(peer, new Packet(Op.Pong, p.A, 4));
            p = Packet.Read(peer);
        }
        return p;
    }

    static void LegacyGuest(Peer host, Peer client)
    {
        var image = Jpeg(8);
        using (var main = new Session(host, true))
        using (var received = new ManualResetEventSlim(false))
        {
            main.Control = p => {
                if (p.Type == Op.Frame && p.A == Token && p.B == 1 && image.SequenceEqual(p.Image)) received.Set();
            };
            var worker = Task.Factory.StartNew(() => main.Run(null), TaskCreationOptions.LongRunning);
            try
            {
                var pulse = Packet.Read(client);
                Check(pulse.Type == Op.Pulse && pulse.B == 5, "Host negotiation");
                Send(client, new Packet(Op.Pong, pulse.A, 4));
                Wait(() => main.PeerRevision == 4, "Legacy guest negotiation");
                main.Watching = true;
                main.Send(Op.Pull, Token, 1);
                Check(ReadHostInput(client).Type == Op.Pull, "Legacy guest Pull");
                Send(client, new Packet(Op.Frame, Token, 1, image.Length));
                client.Tls.Write(image, 0, image.Length);
                Check(received.Wait(2200), "Legacy frame missing");
                main.Send(Op.Enter, 1, 410, 1, Token);
                Check(ReadHostInput(client).Type == Op.Enter, "Legacy guest Enter");
                for (int i = 1; i <= 18; ++i)
                {
                    main.Send(Op.Move, i + 1, 410);
                    var p = ReadHostInput(client);
                    Check(p.Type == Op.Move && p.D == i && p.A == i + 1, "Legacy move sequence missing");
                    Send(client, new Packet(Op.Moved, i));
                }
                main.Send(Op.Leave);
                Check(ReadHostInput(client).Type == Op.Leave, "Legacy guest Leave");
                Console.WriteLine("PASS v5 host to v4 guest: intact JPEG and 18 numbered moves");
            }
            finally
            {
                main.Dispose();
                Check(worker.Wait(4000), "Wire host cleanup");
            }
        }
    }

    static void Exercise(string left, string right, Action<Peer, Peer> run)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            using (var a = new Device(left))
            using (var b = new Device(right))
            using (var s = new TcpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                a.Remember(b.Fingerprint);
                b.Remember(a.Fingerprint);
                listener.Start(1);
                s.Connect((IPEndPoint)listener.LocalEndpoint);
                using (var accepted = listener.AcceptTcpClient())
                using (var host = new Peer(accepted, true, a, a.Fingerprint, false))
                using (var client = new Peer(s, false, b, a.Fingerprint, false))
                {
                    var auth = Task.Factory.StartNew(() => host.Authenticate((name, code) => false));
                    client.Authenticate((name, code) => false);
                    Check(auth.Wait(6000) && host.Tls.IsMutuallyAuthenticated && client.Tls.IsMutuallyAuthenticated &&
                        !host.NewPair && !client.NewPair, "Pre-paired authentication failed");
                    run(host, client);
                }
            }
        }
        finally { listener.Stop(); }
    }

    public static void Main()
    {
        var root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Stream-" + Guid.NewGuid().ToString("N"));
        string left = Path.Combine(root, "a"), right = Path.Combine(root, "b");
        try
        {
            Exercise(left, right, new Harness().Run);
            Exercise(left, right, (host, client) => GuestWire(host, client, 5));
            Exercise(left, right, (host, client) => GuestWire(host, client, 4));
            Exercise(left, right, LegacyGuest);
        }
        catch (Exception e) { Console.Error.WriteLine(e.GetBaseException().Message); Environment.ExitCode = 1; }
        finally
        {
            foreach (string dir in new[] { left, right })
            {
                if (!Directory.Exists(dir)) continue;
                File.Delete(Path.Combine(dir, "device.dat"));
                File.Delete(Path.Combine(dir, "peer.dat"));
                Directory.Delete(dir);
            }
            if (Directory.Exists(root)) Directory.Delete(root);
        }
    }
}


