using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading;
using TwinDesk;

// Only 127.0.0.1, isolated throwaway identities, no keyboard or mouse APIs.
internal static class PairChecks
{
    private static void Require(bool valid, string why)
    {
        if (!valid) throw new Exception(why);
    }

    private sealed class End : IDisposable
    {
        internal readonly ManualResetEvent Prompt = new ManualResetEvent(false);
        internal readonly ManualResetEvent Decide = new ManualResetEvent(false);
        internal readonly ManualResetEvent Answered = new ManualResetEvent(false);
        internal volatile bool Accept, Authenticated, Received, NewPair;
        internal volatile string Code, Remote;
        internal volatile Exception Error;
        internal int Calls;

        private bool Approve(string machine, string code)
        {
            Interlocked.Increment(ref Calls);
            Require(!String.IsNullOrEmpty(machine), "missing remote machine name");
            Code = code;
            Prompt.Set();
            Require(Decide.WaitOne(9000), "approval timeout");
            Answered.Set();
            return Accept;
        }

        internal Thread Start(TcpClient socket, Device device, string anchor, bool main, bool pairing)
        {
            var thread = new Thread(delegate()
            {
                try
                {
                    using (var peer = new Peer(socket, main, device, anchor, pairing))
                    {
                        peer.Authenticate(Approve);
                        Authenticated = true;
                        Require(peer.Tls.IsMutuallyAuthenticated && peer.Tls.IsEncrypted && peer.Tls.IsSigned,
                            "mutual TLS not active");
                        Remote = peer.Pin;
                        NewPair = peer.NewPair;
                        // Arbitrary test bytes, outside the KVM protocol. Only sent after Authenticate returns.
                        if (main)
                        {
                            peer.Tls.Write(new byte[] { 0xC7, 0x24 }, 0, 2);
                            Require(peer.Read(1)[0] == 0x49, "missing synthetic response");
                        }
                        else
                        {
                            var bytes = peer.Read(2);
                            Require(bytes[0] == 0xC7 && bytes[1] == 0x24, "unexpected synthetic request");
                            peer.Tls.Write(new byte[] { 0x49 }, 0, 1);
                        }
                        Received = true;
                    }
                }
                catch (Exception ex) { Error = ex; }
                finally { socket.Close(); }
            });
            thread.IsBackground = true;
            thread.Start();
            return thread;
        }

        public string State
        {
            get { return Error == null ? "ok" : Error.GetType().Name + " " + Error.Message; }
        }
        public void Dispose() { Prompt.Dispose(); Decide.Dispose(); Answered.Dispose(); }
    }

    private enum Case { First, Repeat, RefuseMain, RefuseOther, Third }

    private static void Exercise(Device main, Device other, Case test)
    {
        var watch = Stopwatch.StartNew();
        string beforeMain = main.Trust, beforeOther = other.Trust;
        bool first = test == Case.First || test == Case.RefuseMain || test == Case.RefuseOther;
        bool approved = test == Case.First || test == Case.Repeat;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        using (var a = new End())
        using (var b = new End())
        using (var client = new TcpClient(new IPEndPoint(IPAddress.Loopback, 0)))
        {
            try
            {
                listener.Start(1);
                client.Connect((IPEndPoint)listener.LocalEndpoint);
                using (var server = listener.AcceptTcpClient())
                {
                    a.Accept = test != Case.RefuseMain;
                    b.Accept = test != Case.RefuseOther;
                    if (!first) { a.Decide.Set(); b.Decide.Set(); }
                    Thread host = a.Start(server, main, main.Fingerprint, true, first);
                    Thread guest = b.Start(client, other, main.Fingerprint, false, test != Case.Repeat);
                    try
                    {
                        if (first)
                        {
                            Require(a.Prompt.WaitOne(6000) && b.Prompt.WaitOne(1200),
                                "approval prompts failed " + a.State + " / " + b.State);
                            Require(a.Code != null && a.Code.Length > 0 && a.Code == b.Code, "pair codes differ");
                            Require(!a.Authenticated && !b.Authenticated && !a.Received && !b.Received, "started before approval");
                            End earlier = test == Case.RefuseMain ? b : a;
                            End later = test == Case.RefuseMain ? a : b;
                            earlier.Decide.Set();
                            Require(earlier.Answered.WaitOne(1000), "approval not delivered");
                            Thread.Sleep(100);
                            Require(!a.Authenticated && !b.Authenticated && !a.Received && !b.Received &&
                                main.Trust == beforeMain && other.Trust == beforeOther, "only one side approved");
                            later.Decide.Set();
                        }
                        Require(host.Join(7000) && guest.Join(7000), "pairing did not terminate");
                    }
                    finally
                    {
                        a.Decide.Set(); b.Decide.Set();
                        server.Close(); client.Close();
                        host.Join(1000); guest.Join(1000);
                    }
                    string details = a.State + " / " + b.State;
                    Require(a.Calls == (first ? 1 : 0) && b.Calls == (first ? 1 : 0), "unexpected prompt " + details);
                    Require(a.Authenticated == approved && b.Authenticated == approved &&
                        a.Received == approved && b.Received == approved, "unexpected data channel " + details);
                    if (approved)
                    {
                        Require(a.Error == null && b.Error == null && a.NewPair == first && b.NewPair == first, details);
                        Require(a.Remote == other.Fingerprint && b.Remote == main.Fingerprint &&
                            main.Trust == other.Fingerprint && other.Trust == main.Fingerprint, "wrong pinned identity");
                    }
                    else
                    {
                        Require(main.Trust == beforeMain && other.Trust == beforeOther, "trust changed on rejection");
                        if (test == Case.Third)
                            Require(a.Error is AuthenticationException && b.Error != null, "expected host to reject third peer " + details);
                        else
                            Require(a.Error is OperationCanceledException && b.Error is OperationCanceledException,
                                "expected both ends to cancel " + details);
                    }
                }
            }
            finally { listener.Stop(); }
        }
        Console.WriteLine("PASS {0} ({1} ms)", test, watch.ElapsedMilliseconds);
    }

    public static void Main()
    {
        var watch = Stopwatch.StartNew();
        string output = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
        if (!String.Equals(new DirectoryInfo(output).Name, "obj", StringComparison.OrdinalIgnoreCase))
            output = Path.Combine(output, "obj");
        string root = Path.Combine(output, "PairChecks-" + Guid.NewGuid().ToString("N"));
        string left = Path.Combine(root, "A"), right = Path.Combine(root, "B"), third = Path.Combine(root, "C");
        try
        {
            string savedMain, savedOther;
            using (var a = new Device(left))
            using (var b = new Device(right))
            {
                savedMain = a.Fingerprint; savedOther = b.Fingerprint;
                Require(savedMain != savedOther && a.Trust == "" && b.Trust == "", "new identities expected");
                Exercise(a, b, Case.RefuseMain);
                Exercise(a, b, Case.RefuseOther);
                Exercise(a, b, Case.First);
                Require(b.ViewAccess(savedMain)==0,"fresh sharing must require confirmation");
                b.SetViewAccess(savedMain,1);
            }
            using (var a = new Device(left))
            using (var b = new Device(right))
            using (var c = new Device(third))
            {
                Require(savedMain == a.Fingerprint && savedOther == b.Fingerprint &&
                    a.Trust == savedOther && b.Trust == savedMain, "persisted identity or trust mismatch");
                Exercise(a, b, Case.Repeat);
                Exercise(a, c, Case.Third);
                Exercise(a, b, Case.Repeat);
                Require(b.ViewAccess(savedMain)==1&&b.ViewAccess(c.Fingerprint)==0,"scope after restart");
                b.SetViewAccess(savedMain,2);
                Require(b.ViewAccess(savedMain)==2,"desktop preference");
                b.SetViewAccess(savedMain,0);
                Require(b.ViewAccess(savedMain)==0,"revoke");
                b.SetViewAccess(savedMain,2);b.Forget();b.Remember(savedMain);
                Require(b.ViewAccess(savedMain)==0,"re-pair must require new grant");
                Console.WriteLine("PASS local view permissions: opt-in, certificate scope, restart, revoke and unpair");
            }
            Console.WriteLine("PASS pairing suite ({0} ms)", watch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.GetType().Name + " " + ex.Message);
            Environment.ExitCode = 1;
        }
        finally
        {
            foreach (string dir in new[] { left, right, third })
            {
                if (!Directory.Exists(dir)) continue;
                File.Delete(Path.Combine(dir, "device.dat"));
                File.Delete(Path.Combine(dir, "peer.dat"));
                File.Delete(Path.Combine(dir, "view.dat"));
                Directory.Delete(dir);
            }
            if (Directory.Exists(root)) Directory.Delete(root);
        }
    }
}
