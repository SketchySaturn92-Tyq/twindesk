using System;
using System.Net;
using System.Net.Sockets;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using System.Security.Authentication;
using System.Diagnostics;

namespace TwinDesk
{
    // The publisher's public certificate fingerprint is the only identity
    // embedded in the portable program. The other computer initiates the
    // connection, and never opens a remote input listener.
    internal sealed class Join : IDisposable
    {
        public readonly Device Me;
        public readonly bool Host;
        public readonly string Anchor,HostName;
        readonly string hint;
        readonly Func<string,string,bool> approve;
        readonly Action<Session> change;
        readonly Action joined;
        public volatile bool Paused,Locked;
        public Action Notify;
        volatile string status=Lang.T("正在查找局域网","Searching LAN");
        public string Status {get{return status;}private set{
            if(value==status)return;status=value;var callback=Notify;if(callback!=null)callback();
        }}
        public volatile Session Live;
        public volatile Handoff Page;
        public volatile LocalNet Network;
        public volatile bool Trusted;
        public volatile bool Opening;
        public bool OfferUpgrade;
        public int Side;
        volatile bool exit;
        int generation;
        volatile TcpClient current;
        volatile TcpListener listen;
        readonly string lastAddress;
        readonly object sync=new object();
        readonly Stopwatch time=Stopwatch.StartNew();
        long pairingUntil;
        long nextDiscovery;
        int failures;
        string cachedAddress;
        readonly AutoResetEvent wake=new AutoResetEvent(false);
        Thread worker;
        public Join(Device device,Func<string,string,bool> prompt,Action<Session> onChange,Action after)
        {
            Me=device;approve=prompt;change=onChange;joined=after;
            using(var r=new StreamReader(typeof(Join).Assembly.GetManifestResourceStream("TwinDesk.Anchor")))
            {
                Anchor=r.ReadLine();HostName=r.ReadLine();hint=r.ReadLine();
            }
            Host=Me.Fingerprint==Anchor;
            lastAddress=Path.Combine(Me.Folder,"host-ip.txt");
            cachedAddress=hint;
            if(!Host && File.Exists(lastAddress))try{cachedAddress=File.ReadAllText(lastAddress).Trim();}catch{}
            Trusted=Me.Trust.Length==64;
            if(!Host && Trusted && Me.Trust!=Anchor)throw new InvalidOperationException(Lang.T("副机已配对另一台主机，请先在原邻屏托盘中解除配对。","Guest is already paired with another host. Unpair it first from the tray."));
            if(!Trusted)OpenPairing();
        }
        public void Start()
        {
            worker=new Thread(Loop){IsBackground=true,Name="TwinDesk LAN"};worker.Start();
        }
        public void OpenPairing()
        {
            Interlocked.Exchange(ref pairingUntil,time.ElapsedMilliseconds+1800000);
            Opening=true;
            // If only the optional web port was busy, a retry must not have
            // to wait for the next TCP connection or restart the listener.
            var n=Network;
            if(Host&&!Trusted&&n!=null&&listen!=null&&current==null)
            {
                int turn=Volatile.Read(ref generation);
                OpenInitialPage(n,turn);
                if(Available(turn)&&!Trusted&&current==null)Status=AwaitingPeer;
            }
            wake.Set();
        }
        public bool Pairing {get{return !Trusted && time.ElapsedMilliseconds<Interlocked.Read(ref pairingUntil);}}
        string AwaitingPeer {get{return Trusted?Lang.T("等待已配对的副机","Waiting for paired guest"):Page==null?Lang.T("等待首次配对 · 下载页不可用","Waiting for pairing · page unavailable"):Lang.T("等待首次配对","Waiting for pairing");}}
        void EndPairing()
        {
            Interlocked.Exchange(ref pairingUntil,0);
            StopPage();
        }
        public void StopPage()
        {
            lock(sync){var p=Page;Page=null;if(p!=null)p.Dispose();}
        }
        void StartPage(LocalNet net,bool upgrade)
        {
            StopPage();
            var p=new Handoff(net.Address,net.Mask,LocalNet.WebPort,Application.ExecutablePath);
            try{p.Upgrade=upgrade;p.Start();Page=p;}
            catch{p.Dispose();throw;}
        }
        void OpenInitialPage(LocalNet net,int turn)
        {
            lock(sync)
            {
                if(!Opening||!Available(turn)||!Pairing||Network!=net)return;
                Opening=false;
                if(Page!=null&&Page.Running)return;
                // The executable may already have been copied manually. A web
                // port conflict must not shut down the independent TLS listener.
                try{StartPage(net,false);}
                catch(SocketException){}
                catch(IOException){}
                catch(UnauthorizedAccessException){}
                catch(ArgumentException){}
            }
        }
        public string OpenUpgrade()
        {
            lock(sync)
            {
                var net=Network;
                if(!Host||!Trusted||net==null||exit||Locked||Paused)return null;
                if(Page!=null&&Page.Running)return Page.Url;
                StartPage(net,true);return Page.Url;
            }
        }
        public void NetworkChanged()
        {
            if(exit||Paused||Locked)return;
            var previous=Network;
            var now=LocalNet.Current();
            var session=Live;
            // Ignore unrelated adapter notifications while the selected route
            // is still usable. A changed address or mask invalidates even an
            // idle socket which has not yet failed a TCP keepalive.
            if(previous!=null&&now!=null&&previous.Address.Equals(now.Address)&&previous.Mask.Equals(now.Mask))
            {
                if((session!=null&&!session.Closed)||(Host&&listen!=null))return;
                var socket=current;
                try{if(socket!=null&&socket.Connected)return;}catch(ObjectDisposedException){}
            }
            Restart();
        }
        public void Restart()
        {
            Interlocked.Increment(ref generation);
            var s=Live;if(s!=null)s.Dispose();
            var sock=current;if(sock!=null)try{sock.Close();}catch{}
            var l=listen;if(l!=null)try{l.Stop();}catch{}
            var n=Network;if(n!=null)n.StopAnnounce();
            StopPage();wake.Set();
        }
        public void Resume()
        {
            Paused=false;
            if(!Trusted&&!Pairing)OpenPairing();
            wake.Set();
        }
        public void Pause(){Paused=true;Restart();}
        public void Forget()
        {
            Pause();EndPairing(); Me.Forget();Trusted=false;
            if(Host){OpenPairing();Resume();}
        }
        public void Dispose()
        {
            exit=true;Restart();
        }
        bool Available(int turn){return !exit&&!Paused&&!Locked&&Volatile.Read(ref generation)==turn;}
        void Loop()
        {
            int lastTurn=-1;
            while(!exit)
            {
                if(Paused||Locked){Status=Paused?Lang.T("已暂停","Paused"):Lang.T("等待解锁","Locked");wake.WaitOne();continue;}
                if(!Trusted&&!Pairing){Status=Lang.T("配对已到期，点托盘重新开启","Pairing expired; reopen from tray");wake.WaitOne();continue;}
                var turn=Volatile.Read(ref generation);
                if(turn!=lastTurn)
                {
                    // Only this worker ever modifies discovery/backoff state.
                    // A restart must not inherit a previous LAN's 45 s backoff.
                    failures=0;nextDiscovery=0;lastTurn=turn;
                }
                try
                {
                    LocalNet net=Network=LocalNet.Current();
                    if(net==null){Status=Lang.T("等待网线或 Wi-Fi 连接","Waiting for Ethernet or Wi-Fi");wake.WaitOne(15000);continue;}
                    if(Host)Serve(net,turn);
                    else Find(net,turn);
                }
                catch(Exception e)
                {
                    if(Available(turn))Status=e is AuthenticationException?Lang.T("身份验证未通过","Authentication failed"):e is SocketException?Lang.T("网络暂不可用，正在重试","Network unavailable, retrying"):Lang.T("连接中断，正在重试","Connection lost, retrying");
                }
                if(!exit)wake.WaitOne(Host?400:failures<4?800:failures<15?1800:3000);
            }
        }
        void Serve(LocalNet n,int turn)
        {
            var listener=new TcpListener(n.Address,LocalNet.Port);listen=listener;
            try
            {
                listener.ExclusiveAddressUse=true;listener.Start(4);
                if(!Available(turn))return;
                while(Available(turn))
                {
                    if(!Trusted&&!Pairing){EndPairing();break;}
                    if(Opening&&!Trusted)OpenInitialPage(n,turn);
                    Status=AwaitingPeer;
                    bool responding=true;
                    var announce=new Thread(delegate(){try{n.Announce(Anchor,delegate{return Volatile.Read(ref responding)&&Available(turn);});}catch{}});
                    announce.IsBackground=true;announce.Start();
                    TcpClient accepted=null;
                    try
                    {
                        var pending=listener.BeginAcceptTcpClient(null,null);
                        using(var signal=pending.AsyncWaitHandle)
                        {
                            int wait=Trusted?Timeout.Infinite:(int)Math.Max(0,Interlocked.Read(ref pairingUntil)-time.ElapsedMilliseconds);
                            if(!signal.WaitOne(wait))break;
                            accepted=listener.EndAcceptTcpClient(pending);
                        }
                    }
                    finally{Volatile.Write(ref responding,false);n.StopAnnounce();}
                    using(var incoming=accepted)
                    {
                        if(!n.Local(((IPEndPoint)incoming.Client.RemoteEndPoint).Address))continue;
                        try{Connect(incoming,turn);}
                        catch(OperationCanceledException){if(Available(turn))Status=Lang.T("已取消本次配对","Pairing cancelled");}
                        catch(Exception){if(Available(turn))Status=Lang.T("等待可信设备重试","Waiting for trusted device");}
                    }
                }
            }
            finally
            {
                n.StopAnnounce();
                try{listener.Stop();}catch{}
                listen=null;
                StopPage();if(Pairing)Opening=true;
            }
        }
        void Find(LocalNet n,int turn)
        {
            Status=Lang.T("正在寻找主机 ","Searching for host ")+HostName;
            failures=Math.Min(50,failures+1);
            IPAddress addr;
            if(IPAddress.TryParse(cachedAddress,out addr)&&n.Local(addr)&&TryAddress(n,addr,turn))return;
            if(!Available(turn)||time.ElapsedMilliseconds<nextDiscovery)return;
            nextDiscovery=time.ElapsedMilliseconds+(failures<4?4000:45000);
            var found=n.Find(Anchor,delegate{return Available(turn);});
            if(found!=null && n.Local(found) && Available(turn))TryAddress(n,found,turn);
        }
        bool TryAddress(LocalNet n,IPAddress ip,int turn)
        {
            try
            {
                using(var socket=new TcpClient(new IPEndPoint(n.Address,0)))
                {
                    current=socket;
                    var ar=socket.BeginConnect(ip,LocalNet.Port,null,null);
                    using(ar.AsyncWaitHandle)
                    {
                        if(!ar.AsyncWaitHandle.WaitOne(1100)||!Available(turn))return false;
                        socket.EndConnect(ar);
                    }
                    Connect(socket,turn);
                    return true;
                }
            }
            catch(OperationCanceledException){if(Available(turn))Pause();return true;}
            catch(Exception){return false;}
            finally{current=null;}
        }
        void Connect(TcpClient socket,int turn)
        {
            if(!Available(turn))return;
            current=socket;
            try
            {
                using(var peer=new Peer(socket,Host,Me,Anchor,Pairing))
                {
                    peer.Authenticate(delegate(string name,string code)
                    {
                        if(!Available(turn))return false;
                        Status=Lang.T("请核对两台电脑上的配对码","Verify pairing code on both PCs");
                        bool ok=approve(name,code);
                        if(ok)Status=Lang.T("等待另一端确认","Waiting for peer confirmation");
                        return ok&&Available(turn);
                    });
                    if(!Available(turn))return;
                    if(!Trusted||peer.NewPair)EndPairing();
                    Trusted=true;failures=0;nextDiscovery=0;
                    if(!Host && (cachedAddress!=peer.Address||peer.NewPair))
                    {
                        cachedAddress=peer.Address;
                        try{File.WriteAllText(lastAddress,peer.Address);}catch{}
                    }
                    using(var session=new Session(peer,Host))
                    {
                        try
                        {
                            Live=session;
                            session.Side=Side;
                            int lastRevision=-1;
                            session.OnCapabilities=delegate{
                                if(Host&&session.PeerRevision<Session.Revision&&OfferUpgrade)
                                {
                                    OfferUpgrade=false;
                                    try{OpenUpgrade();}
                                    catch(IOException){}catch(SocketException){}
                                    catch(UnauthorizedAccessException){}catch(ArgumentException){}
                                }
                                if(Host&&session.PeerRevision>=Session.Revision&&lastRevision<Session.Revision)StopPage();
                                lastRevision=session.PeerRevision;
                                if(Notify!=null)Notify();
                            };
                            if(!Available(turn))return;
                            Status=Lang.T("已连接 ","Connected ")+peer.Name;
                            if(peer.NewPair)joined();
                            change(session);
                            session.Run(Host?null:(ILocalPointer)new DesktopInput());
                        }
                        finally
                        {
                            Live=null;
                            Status=exit?Lang.T("已退出","Exited"):Paused?Lang.T("已暂停","Paused"):Locked?Lang.T("等待解锁","Locked"):Trusted?Lang.T("正在重连","Reconnecting"):Lang.T("等待首次配对","Waiting for pairing");
                            change(null);
                        }
                    }
                }
            }
            finally{current=null;}
        }
    }
}
