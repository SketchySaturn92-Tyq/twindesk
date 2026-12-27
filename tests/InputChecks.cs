using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using TwinDesk;

// Build with keyboard/Device.cs and keyboard/Session.cs only. No real pointer
// implementation is linked, and every socket is on the IPv4 loopback adapter.
internal static class InputChecks
{
    private sealed class FakePointer : ILocalPointer
    {
        public volatile int Revision, X, Y, ButtonId, KeyCode, WheelDelta;
        public volatile bool KeyHeld, ButtonHeld, Disposed;
        public int Moves, Buttons, Keys, Wheels, Released;
        public Rectangle Area { get { return new Rectangle(-640, -12, 1720 + Revision, 1050); } }
        public void Move(int x, int y) { X = x; Y = y; Interlocked.Increment(ref Moves); }
        public void Button(int id, bool down) { ButtonId = id; ButtonHeld = down; Interlocked.Increment(ref Buttons); }
        public void Key(int code, bool down) { KeyCode = code; KeyHeld = down; Interlocked.Increment(ref Keys); }
        public void Wheel(int delta) { WheelDelta = delta; Interlocked.Increment(ref Wheels); }
        public void Release() { KeyHeld = ButtonHeld = false; Interlocked.Increment(ref Released); }
        public void Dispose() { Release(); Disposed = true; }
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }
    private static void Await(Func<bool> condition, string test)
    {
        var start = Stopwatch.StartNew();
        while (!condition() && start.ElapsedMilliseconds < 3500) Thread.Sleep(4);
        Check(condition(), test);
    }
    private static void SendPayload(Session main)
    {
        main.Send(Op.Move, -350, 200);
        main.Send(Op.Button, 1, 1);
        main.Send(Op.Key, 65, 1);
        main.Send(Op.Wheel, -120);
    }

    private static void Idle(Session main, Session other, int milliseconds)
    {
        Thread.Sleep(80); // let queued Enter/Leave responses settle
        long a = main.BytesSent, b = other.BytesSent;
        double cpu;
        using (Process process = Process.GetCurrentProcess())
        {
            TimeSpan prior = process.TotalProcessorTime;
            Thread.Sleep(milliseconds);
            process.Refresh();
            cpu = (process.TotalProcessorTime - prior).TotalMilliseconds;
        }
        long diff = (main.BytesSent - a) + (other.BytesSent - b);
        Check(!main.Active && !other.Active && !main.Closed && !other.Closed, "idle session timed out or active");
        Check(diff == 0, "idle traffic detected");
        Console.WriteLine("PASS idle {0} ms, {1} protocol bytes across both ends, test process CPU {2:0.##} ms",
            milliseconds, diff, cpu);
    }

    private static void SilentPeer(Peer a, Peer b)
    {
        // The authenticated peer enters and holds a key, then deliberately
        // goes silent without closing the socket or replying to the receiver.
        var fake = new FakePointer();
        using (var other = new Session(b, false))
        {
            var worker = Task.Factory.StartNew(() => other.Run(fake), TaskCreationOptions.LongRunning);
            foreach (var p in new[] { new Packet(Op.Enter, 100, 100), new Packet(Op.Key, 65, 1), new Packet(Op.Button, 0, 1) })
            {
                var bytes = p.Bytes();
                a.Tls.Write(bytes, 0, bytes.Length);
            }
            Await(() => fake.KeyHeld && fake.ButtonHeld, "missing test input from silent peer");
            Stopwatch elapsed = Stopwatch.StartNew();
            Check(worker.Wait(6500), "active receive timeout did not fire");
            Check(elapsed.ElapsedMilliseconds >= 3900 && !other.Active && other.Closed && fake.Disposed &&
                !fake.ButtonHeld && !fake.KeyHeld, "silent disconnect did not release held input");
            Console.WriteLine("PASS active peer silence released inputs in {0} ms", elapsed.ElapsedMilliseconds);
        }
    }

    private static void VerifySessions(Peer a, Peer b, bool first)
    {
        var fake = new FakePointer();
        using (var main = new Session(a, true))
        using (var other = new Session(b, false))
        {
            var consumer = Task.Factory.StartNew(() => other.Run(fake), TaskCreationOptions.LongRunning);
            var producer = Task.Factory.StartNew(() => main.Run(null), TaskCreationOptions.LongRunning);
            try
            {
                Await(() => main.Remote == fake.Area && main.Milliseconds >= 0, "initial heartbeat");
                Check(!other.Active && !main.Closed && a.Client.ReceiveTimeout == 0 && b.Client.ReceiveTimeout == 0,
                    "unexpected initial state or read timeout");
                Check((int)a.Client.Client.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive) != 0 &&
                    (int)b.Client.Client.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive) != 0, "missing TCP keepalive");
                if (first)
                {
                    fake.Revision = 10;
                    Idle(main, other, 1250);
                    Check(main.BytesSent == 17 && other.BytesSent == 34, "unexpected geometry traffic");
                    Check(main.Remote != fake.Area, "unexpected polling of parked desktop");
                    Console.WriteLine("PASS geometry exchange {0} + {1} protocol bytes", main.BytesSent, other.BytesSent);
                }

                main.Send(Op.Enter, -1000, 0); // outside the simulated desktop
                SendPayload(main);
                // A second Enter provides a stream-order barrier for all earlier packets.
                main.Send(Op.Enter, -100, 45);
                Await(() => main.Active && other.Active && main.Remote == fake.Area, "enter or changed geometry");
                Check(fake.Moves == 1 && fake.X == -100 && fake.Y == 45 && fake.Buttons == 0 &&
                    fake.Keys == 0 && fake.Wheels == 0, "input routed before valid enter");

                main.Send(Op.Move, -1100, 300);
                main.Send(Op.Button, 5, 1);
                SendPayload(main);
                Await(() => Thread.VolatileRead(ref fake.Wheels) == 1, "active packets");
                Check(fake.Moves == 2 && fake.X == -350 && fake.Y == 200 && fake.WheelDelta == -120 &&
                    fake.Keys == 1 && fake.KeyHeld && fake.KeyCode == 65 &&
                    fake.Buttons == 1 && fake.ButtonHeld && fake.ButtonId == 1, "active routing mismatch");
                if (first)
                {
                    long hostBytes = main.BytesSent, peerBytes = other.BytesSent;
                    fake.Revision = 20;
                    Await(() => main.Remote == fake.Area && other.BytesSent >= peerBytes + 34, "active heartbeat");
                    Check(main.BytesSent >= hostBytes + 17, "missing heartbeat packet");
                    Console.WriteLine("PASS active heartbeat and remote geometry update");
                }

                int before = fake.Released;
                if (first) main.Active = false; // existing UI also writes Active directly
                main.Send(Op.Leave);
                SendPayload(main);
                Await(() => !main.Active && !other.Active && Thread.VolatileRead(ref fake.Released) > before, "leave release");
                Check(!fake.ButtonHeld && !fake.KeyHeld, "key or button remained pressed after leave");
                if (first)
                {
                    Idle(main, other, 5100); // exceed the active timeout with a read outstanding
                    main.Active = true;
                }
                main.Send(Op.Enter, -14, 170);
                Await(() => other.Active, "second enter");
                Check(fake.Moves == 3 && fake.X == -14 && fake.Y == 170 && fake.Buttons == 1 &&
                    fake.Keys == 1 && fake.Wheels == 1, "input routed after leave");
                Console.WriteLine("PASS input gated to Enter/Leave, held-state reset");

                SendPayload(main);
                Await(() => Thread.VolatileRead(ref fake.Wheels) == 2 && fake.KeyHeld && fake.ButtonHeld,
                    "held state before disconnect");
                int releases = fake.Released;
                main.Dispose(); // no Leave packet
                Check(Task.WaitAll(new Task[] { producer, consumer }, 5000), "disconnect timeout");
                Check(other.Closed && !other.Active && fake.Disposed && fake.Released > releases &&
                    !fake.KeyHeld && !fake.ButtonHeld, "input remained pressed on disconnect");
                Console.WriteLine("PASS disconnect while held disposes pointer and releases inputs");
            }
            finally { main.Dispose(); other.Dispose(); }
        }
    }

    private static void Exercise(string left, string right, bool first, bool silence = false)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            listener.Start(1);
            using (var local = new Device(left))
            using (var remote = new Device(right))
            using (var s = new TcpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                s.Connect((IPEndPoint)listener.LocalEndpoint);
                using (var accepted = listener.AcceptTcpClient())
                using (var a = new Peer(accepted, true, local, local.Fingerprint, first))
                using (var b = new Peer(s, false, remote, local.Fingerprint, first))
                {
                    int prompts = 0;
                    string ca = null, cb = null;
                    Task auth = Task.Factory.StartNew(() => a.Authenticate((name, code) =>
                        { Interlocked.Increment(ref prompts); ca = code; return first; }));
                    b.Authenticate((name, code) => { Interlocked.Increment(ref prompts); cb = code; return first; });
                    Check(auth.Wait(8000) && prompts == (first ? 2 : 0) && ca == cb && a.NewPair == first && b.NewPair == first,
                        "unexpected initial or reconnect prompts");
                    Console.WriteLine(first ? "PASS first consent on both devices" : "PASS reloaded identities reconnect without prompts");
                    if (silence) SilentPeer(a, b);
                    else VerifySessions(a, b, first);
                }
            }
        }
        finally { listener.Stop(); }
    }

    public static void Main()
    {
        var clock = Stopwatch.StartNew();
        var output = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        string folder = output.Name.Equals("obj", StringComparison.OrdinalIgnoreCase) ?
            output.FullName : Path.Combine(output.FullName, "obj");
        string root = Path.Combine(folder, "InputChecks-" + Guid.NewGuid().ToString("N"));
        string left = Path.Combine(root, "main"), right = Path.Combine(root, "other");
        try
        {
            Exercise(left, right, true);
            Exercise(left, right, false);
            Exercise(left, right, false, true);
            Console.WriteLine("PASS input suite ({0} ms)", clock.ElapsedMilliseconds);
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.GetBaseException().Message); Environment.ExitCode = 1; }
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
