using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using TwinDesk;

// Compile into an isolated obj/JoinLoopback-<guid> directory. First build
// with /define:RECONNECT_SEED to create an ephemeral certificate and Anchor.txt.
// Then embed that text as TwinDesk.Anchor in the actual integration test.
// No real network adapter, pairing webpage, system settings or input are used.
#if !RECONNECT_SEED
namespace TwinDesk
{
    internal sealed class LocalNet
    {
        public static readonly int Port = ReservePort();
        public const int WebPort = 18787;
        public readonly IPAddress Address = IPAddress.Loopback;
        public readonly IPAddress Mask = IPAddress.Parse(ChangedMask ? "255.255.255.0" : "255.255.255.255");
        public static volatile bool Offline, ChangedMask, SuppressDiscovery;
        public static int FindCalls;
        private static int ReservePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(1);
            try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
            finally { listener.Stop(); }
        }
        public static LocalNet Current() { return Offline ? null : new LocalNet(); }
        public bool Local(IPAddress address) { return IPAddress.Loopback.Equals(address); }
        public void StopAnnounce() {}
        public void Announce(string anchor, Func<bool> running) {}
        public IPAddress Find(string anchor, Func<bool> running)
        {
            Interlocked.Increment(ref FindCalls);
            return !SuppressDiscovery && running() ? Address : null;
        }
    }

    internal sealed class Handoff : IDisposable
    {
        public static volatile bool Busy;
        public bool Upgrade;
        public volatile bool Running;
        public string Url { get { return "http://127.0.0.1:18787/"; } }
        public Handoff(IPAddress address, IPAddress mask, int port, string path)
        {
            if (!IPAddress.Loopback.Equals(address)) throw new InvalidOperationException("non-loopback handoff");
        }
        public void Start()
        {
            if (Busy) throw new SocketException((int)SocketError.AddressAlreadyInUse);
            Running = true;
        }
        public void Dispose() { Running = false; }
    }

    internal sealed class DesktopInput : ILocalPointer
    {
        public static volatile bool Held;
        public static int Disposals;
        public Rectangle Area { get { return new Rectangle(-320, -30, 1520, 960); } }
        public void Move(int x, int y) {}
        public void Button(int button, bool down) { Held = down; }
        public void Wheel(int delta) {}
        public void Key(int code, bool down) { Held = down; }
        public void Release() { Held = false; }
        public void Dispose() { Release(); Interlocked.Increment(ref Disposals); }
    }
}
#endif

internal static class ReconnectChecks
{
    private static readonly string Root = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
    private static readonly string A = Path.Combine(Root, "Host");
    private static readonly string B = Path.Combine(Root, "Guest");
    private static readonly string Anchor = Path.Combine(Root, "Anchor.txt");

    private static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception(what);
    }

#if RECONNECT_SEED
    public static void Main()
    {
        Check(new DirectoryInfo(Root).Name.StartsWith("JoinLoopback-", StringComparison.Ordinal) &&
            !Directory.Exists(A) && !Directory.Exists(B), "use a fresh obj/JoinLoopback-<guid> output folder");
        using (var temp = new Device(A))
            File.WriteAllLines(Anchor, new[] { temp.Fingerprint, "TestHost", "127.0.0.1" }, new UTF8Encoding(false));
    }
#else
    private static Join host, guest;
    private static int prompts, pairs, staleDisconnects;

    private static void Wait(Func<bool> ok, string what, int limit = 8500)
    {
        var timer = Stopwatch.StartNew();
        while (!ok() && timer.ElapsedMilliseconds < limit) Thread.Sleep(8);
        Check(ok(), what + " timed out " + host.Status + " / " + guest.Status);
        Console.WriteLine("PASS {0} ({1} ms)", what, timer.ElapsedMilliseconds);
    }

    private static bool Approve(string name, string code)
    {
        Interlocked.Increment(ref prompts);
        return !String.IsNullOrEmpty(name) && !String.IsNullOrEmpty(code);
    }

    private static void Changed(Join owner, Session s)
    {
        if (s == null && owner.Status.StartsWith("已连接", StringComparison.Ordinal))
            Interlocked.Increment(ref staleDisconnects);
    }

    private static bool Ready()
    {
        Session a = host.Live, b = guest.Live;
        return a != null && b != null && !a.Closed && !b.Closed && !a.Remote.IsEmpty &&
            a.PeerRevision >= 3 && a.PeerStartup == 1 && b.Side == host.Side;
    }
    private static bool Offline() { return host.Live == null && guest.Live == null; }

    private static void Verify(bool busy, bool retry)
    {
        host.Side = 1;
        host.Notify = guest.Notify = delegate {};
        Session.LocalStartup = 1;
        Handoff.Busy = busy || retry;
        host.Start();
        if (retry)
        {
            Wait(() => host.Status.Contains("下载页不可用"), "optional web port unavailable");
            Handoff.Busy = false;
            host.OpenPairing();
            Wait(() => !host.Status.Contains("下载页不可用"), "manual page retry updates status");
        }
        else if (busy) Wait(() => host.Status.Contains("下载页不可用"), "optional web port unavailable");
        if (!busy) Wait(() => host.Page != null && host.Page.Running, "pairing page available");
        guest.Start();
        Wait(Ready, "approved handshake and capability exchange", busy ? 4000 : 8500);
        Handoff.Busy = false;
        Check(host.Host && !guest.Host, "role inference");
        Check(host.Page == null && host.Trusted && guest.Trusted && host.Me.Trust == guest.Me.Fingerprint &&
            guest.Me.Trust == host.Me.Fingerprint && prompts == 2 && pairs == 2, "trust or callback mismatch");
        Session retained = host.Live;
        host.NetworkChanged();
        guest.NetworkChanged();
        long quiet = host.Live.BytesSent + guest.Live.BytesSent;
        Thread.Sleep(1250);
        Check(Ready() && host.Live == retained && host.Live.BytesSent + guest.Live.BytesSent == quiet, "unnecessary restart or traffic");
        Console.WriteLine("PASS same adapter retained, idle 1250 ms, 0 protocol bytes");

        host.OfferUpgrade = true;
        guest.Live.Send(Op.Pong, 0, 0, 0, 1);
        Wait(() => host.Page != null && host.Page.Upgrade && host.Page.Running, "offer update to old peer");
        host.Live.CheckPeer();
        Wait(() => Ready() && host.Page == null, "updated peer closes offer");
        Check(host.OpenUpgrade() != null, "manual offer unavailable");
        guest.Live.Send(Op.Pong, 0, Session.Revision, 0, 1);
        Wait(() => host.Live.PeerStartup == 0, "guest startup change");
        host.Live.CheckPeer();
        Wait(Ready, "guest startup refresh");
        Check(host.Page != null && host.Page.Upgrade && host.Page.Running, "startup notification closed manual offer");
        host.StopPage();

        host.Live.Send(Op.Enter, 100, 100);
        host.Live.Send(Op.Button, 0, 1);
        Wait(() => guest.Live.Active && DesktopInput.Held, "mock held button");
        int released = DesktopInput.Disposals;
        host.Pause();
        Wait(() => Offline() && DesktopInput.Disposals > released && !DesktopInput.Held, "pause releases input");
        LocalNet.SuppressDiscovery = true;
        int searches = LocalNet.FindCalls;
        guest.Restart();
        Wait(() => LocalNet.FindCalls > searches, "initial discovery attempt");
        searches = LocalNet.FindCalls;
        guest.NetworkChanged();
        Wait(() => LocalNet.FindCalls > searches, "network change resets discovery backoff", 2600);
        LocalNet.SuppressDiscovery = false;
        host.Resume();
        Wait(Ready, "automatic resume");

        guest.Locked = true;
        guest.Restart();
        Wait(Offline, "guest lock disconnect");
        host.Locked = true;
        host.Restart();
        host.Locked = false;
        host.Restart();
        guest.Locked = false;
        guest.Restart();
        Wait(Ready, "wake both peers");

        retained = host.Live;
        LocalNet.ChangedMask = true;
        host.NetworkChanged();
        guest.NetworkChanged();
        Wait(() => Ready() && host.Live != retained, "subnet changed, fresh connection");
        LocalNet.Offline = true;
        host.NetworkChanged();
        guest.NetworkChanged();
        Wait(() => Offline() && host.Network == null && guest.Network == null, "adapter down");
        LocalNet.Offline = false;
        host.NetworkChanged();
        guest.NetworkChanged();
        Wait(Ready, "adapter restored");

        var old = host.Live;
        old.Dispose();
        Wait(() => Ready() && host.Live != old, "automatic reconnect on lost socket");
        Check(prompts == 2 && pairs == 2, "reconnect prompted again");
        Check(staleDisconnects == 0, "stale online status at disconnect");
        Console.WriteLine("PASS no repeat prompts and no stale online status at disconnect");
    }

    private static void StopWorkers()
    {
        if (guest != null) guest.Dispose();
        if (host != null) host.Dispose();
        var worker = typeof(Join).GetField("worker", BindingFlags.Instance | BindingFlags.NonPublic);
        foreach (var j in new[] { guest, host })
        {
            if (j == null || worker == null) continue;
            var thread = (Thread)worker.GetValue(j);
            if (thread != null) Check(thread.Join(4000), "worker still running after disposal");
        }
    }

    public static void Main(string[] args)
    {
        Check(new DirectoryInfo(Root).Name.StartsWith("JoinLoopback-", StringComparison.Ordinal) &&
            File.Exists(Anchor) && File.Exists(Path.Combine(A, "device.dat")) && !Directory.Exists(B),
            "run the isolated seed stage first");
        try
        {
            using (var left = new Device(A))
            using (var right = new Device(B))
            {
                try
                {
                    Action joined = delegate { Interlocked.Increment(ref pairs); };
                    host = new Join(left, Approve, session => Changed(host, session), joined);
                    guest = new Join(right, Approve, session => Changed(guest, session), joined);
                    Verify(Array.IndexOf(args, "--web-busy") >= 0, Array.IndexOf(args, "--web-retry") >= 0);
                }
                finally { StopWorkers(); }
            }
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); Environment.ExitCode = 1; }
        finally
        {
            foreach (var dir in new[] { A, B })
            {
                foreach (var file in new[] { "host-ip.txt", "peer.dat", "device.dat" })
                    File.Delete(Path.Combine(dir, file));
                if (Directory.Exists(dir)) Directory.Delete(dir);
            }
            File.Delete(Anchor);
        }
    }
#endif
}
