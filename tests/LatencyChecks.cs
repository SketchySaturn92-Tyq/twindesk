using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using TwinDesk;

// Build with Device.cs and Session.cs only, /optimize+, under obj/transport.
// Measures Session.Send -> mock Move via authenticated IPv4 loopback, excluding
// capture, physical network, input injection, desktop composition and display.
// One synthetic position ID per x coordinate. A missing ID is a coalesced move,
// never a zero-latency sample. A click and a final wheel delimit each stream.
internal static class LatencyChecks
{
    static void Check(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }

    sealed class Series : IDisposable
    {
        public readonly int Tag, Count;
        public readonly long[] Sent, Received;
        public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false);
        public int Last, Moves, Buttons;
        public string Error;

        public Series(int tag, int count)
        {
            Tag = tag;
            Count = count;
            Sent = new long[count + 1];
            Received = new long[count + 1];
        }

        public void Dispose() { Done.Dispose(); }
    }

    sealed class FakePointer : ILocalPointer
    {
        public volatile Series Current;
        public Rectangle Area { get { return new Rectangle(0, 0, 32768, 1080); } }

        public void Move(int x, int y)
        {
            long now = Stopwatch.GetTimestamp();
            if (x == 0 && y == 0) return; // Op.Enter
            var series = Current;
            if (series == null) return;
            if (y != series.Tag || x <= series.Last || x > series.Count)
            {
                series.Error = "Out-of-order or incorrect motion coordinates";
                return;
            }
            series.Received[x] = now;
            series.Last = x;
            series.Moves++;
        }

        public void Button(int id, bool down)
        {
            var s = Current;
            if (id != 0 || s.Buttons >= 2 || down != (s.Buttons == 0) ||
                s.Last != (down ? s.Count / 2 : s.Count))
                s.Error = "Button order or click position not preserved";
            s.Buttons++;
        }

        public void Wheel(int delta)
        {
            var s = Current;
            if (delta != 120 || s.Buttons != 2 || s.Last != s.Count)
                s.Error = "Missing last coordinate or click event";
            s.Done.Set();
        }

        public void Key(int key, bool down) { Current.Error = "Unexpected keyboard input"; }
        public void Release() {}
        public void Dispose() {}
    }

    static double Percentile(long[] durations, int percent)
    {
        int index = (durations.Length * percent + 99) / 100 - 1;
        return durations[index] * 1000.0 / Stopwatch.Frequency;
    }

    static void Measure(Session sender, FakePointer pointer, int tag, int hz, int count, bool warmup)
    {
        using (var s = new Series(tag, count))
        {
            pointer.Current = s;
            long frequency = Stopwatch.Frequency;
            long period = hz > 0 ? frequency / hz : 0;
            long deadline = Stopwatch.GetTimestamp();
            int stalls = 0;
            for (int x = 1; x <= count; ++x)
            {
                // Short, finite synthetic load. No process priority, timer resolution
                // or system power policy changes. Avoid catch-up floods after stalls.
                while (Stopwatch.GetTimestamp() < deadline) Thread.SpinWait(16);
                long now = Stopwatch.GetTimestamp();
                if (hz > 0 && now - deadline >= period) { stalls++; deadline = now; }
                deadline += period;
                Interlocked.Exchange(ref s.Sent[x], now);
                sender.Send(Op.Move, x, tag);
                if (x == count / 2) sender.Send(Op.Button, 0, 1);
            }
            sender.Send(Op.Button, 0, 0);
            sender.Send(Op.Wheel, 120);
            Check(s.Done.Wait(4500), "Timed out waiting for stream barrier");
            Check(s.Error == null, s.Error);
            Check(s.Moves > 1 && s.Last == count && s.Buttons == 2, "Bad final coordinate or button count");
            if (warmup) return;
            var durations = new long[s.Moves];
            int written = 0;
            for (int i = 1; i <= count; ++i)
            {
                if (s.Received[i] == 0) continue;
                Check(s.Sent[i] > 0 && s.Received[i] >= s.Sent[i], "Invalid timestamp");
                durations[written++] = s.Received[i] - s.Sent[i];
            }
            Check(written == s.Moves, "Sample count mismatch");
            Array.Sort(durations);
            if (hz == 0) Check(s.Moves < count, "Burst was not coalesced");
            double actualHz = (count - 1.0) * frequency / Math.Max(1L, s.Sent[count] - s.Sent[1]);
            Console.WriteLine(String.Format(CultureInfo.InvariantCulture,
                "PASS {0} | {1}/{2} delivered, {3} coalesced | p50 {4:F3} ms p95 {5:F3} ms p99 {6:F3} ms | final and buttons OK{7}",
                hz == 0 ? "burst" : hz + " Hz", written, count, count - written,
                Percentile(durations, 50), Percentile(durations, 95), Percentile(durations, 99),
                hz == 0 ? "" : String.Format(CultureInfo.InvariantCulture, " | actual {0:F1} Hz, {1} missed deadlines", actualHz, stalls)));
        }
    }

    static void Run(Peer host, Peer client)
    {
        var pointer = new FakePointer();
        using (var sender = new Session(host, true))
        using (var receiver = new Session(client, false))
        {
            var consumer = Task.Factory.StartNew(() => receiver.Run(pointer), TaskCreationOptions.LongRunning);
            var producer = Task.Factory.StartNew(() => sender.Run(null), TaskCreationOptions.LongRunning);
            try
            {
                Check(SpinWait.SpinUntil(() => sender.Remote == pointer.Area && sender.Milliseconds >= 0,
                    4000), "No loopback geometry exchange");
                sender.Send(Op.Enter, 0, 0);
                Check(SpinWait.SpinUntil(() => receiver.Active, 3000), "No Enter");
                Measure(sender, pointer, 1, 1000, 150, true);
                Measure(sender, pointer, 6, 120, 240, false);
                Measure(sender, pointer, 2, 125, 250, false);
                Measure(sender, pointer, 3, 500, 1000, false);
                Measure(sender, pointer, 4, 1000, 2000, false);
                Measure(sender, pointer, 5, 0, 20000, false);
                sender.Send(Op.Leave);
                Check(SpinWait.SpinUntil(() => !receiver.Active, 3000) && !receiver.Closed, "No Leave");
            }
            finally
            {
                sender.Dispose();
                receiver.Dispose();
                Check(Task.WaitAll(new[] { consumer, producer }, 4000), "Worker shutdown timed out");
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
                using (var host = new Peer(accepted, true, a, a.Fingerprint, false))
                using (var client = new Peer(socket, false, b, a.Fingerprint, false))
                {
                    var auth = Task.Factory.StartNew(() => host.Authenticate((name, code) => false));
                    client.Authenticate((name, code) => false);
                    Check(auth.Wait(6000) && !host.NewPair && !client.NewPair &&
                        host.Tls.IsMutuallyAuthenticated && client.Tls.IsMutuallyAuthenticated,
                        "Pre-paired loopback authentication failed");
                    Run(host, client);
                }
            }
        }
        finally { listener.Stop(); }
    }

    public static void Main()
    {
        string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Latency-" + Guid.NewGuid().ToString("N"));
        string main = Path.Combine(root, "a"), guest = Path.Combine(root, "b");
        try
        {
            Console.WriteLine("Authenticated loopback: Session.Send to mock Move, delivered samples only");
            Exercise(main, guest);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.GetBaseException().Message);
            Environment.ExitCode = 1;
        }
        finally
        {
            foreach (string dir in new[] { main, guest })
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

