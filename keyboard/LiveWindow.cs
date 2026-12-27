using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Threading;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TwinDesk
{
    // Each instance belongs to one authenticated link. A persistent grant is
    // explicitly selected on the guest and checked against both device pins.
    internal sealed class LiveWindow : IDisposable
    {
        readonly Session link;
        readonly Device device;
        readonly Action<Action> post;
        readonly Action<string> hint;
        readonly Icon logo;
        readonly object sync=new object();
        volatile int id;
        volatile bool disposed,idle,pending;
        volatile ShareSource source;
        int serial,ack;
        int displayed,highestOffered;
        volatile FramePacer flow;
        volatile bool resting;
        int restore;
        bool viewInput,remember,validPoint;
        int inputId;
        Point normalized;
        IntPtr drag;
        Viewer viewer;
        Form question;
        Notice badge;
        Packet latest;
        bool decoding;
        readonly System.Windows.Forms.Timer limit=new System.Windows.Forms.Timer{Interval=48000};
        readonly Stopwatch clock=Stopwatch.StartNew();
        long lastMotion;
        public bool Busy {get{return id!=0;}}
        // A pending permission dialog intentionally accepts no remote input.
        // Never arm the ordinary edge until the viewer has yielded its pointer.
        public bool OwnsPointer {get{return Busy&&(limit.Enabled||link.Active);}}
        public Action BeforeViewerRelease;
        public LiveWindow(Session session,Action<Action> enqueue,Action<string> note,Icon icon,Device local)
        {
            link=session;post=enqueue;hint=note;logo=icon;device=local;
            limit.Tick+=delegate{End(5,true);};
            if(!link.Host)link.ViewInput=Input;
            link.Control=Receive;
        }
        // 0 foreground app, 1 entire desktop, 2 title-bar drag.
        public void Open(int kind)
        {
            if(disposed||link.Closed||!link.Host||link.PeerRevision<Session.InputRevision)return;
            if(id!=0)End(0,true);
            displayed=0;
            int token=id=++serial;
            link.Watching=true;
            var v=viewer=new Viewer(kind==1,delegate(Op op,int a,int b,int c,int d){
                if(id==token&&!disposed)link.Send(op,a,b,c,op==Op.Enter?token:d);
            },delegate{if(id==token){viewer=null;End(0,true);}});
            v.Icon=logo;v.ReturnSide=link.Side;
            v.Resize+=delegate{
                if(id==token)link.Send(Op.ViewIdle,token,v.WindowState==FormWindowState.Minimized?1:0);
            };
            v.Show();v.Activate();
            link.Send(Op.Pull,token,kind);
            limit.Start();
        }
        void Receive(Packet p)
        {
            if(disposed||link.Closed)return;
            if(!link.Host&&p.Type==Op.Pull){
                if(p.B<0||p.B>2||link.PeerRevision<Session.InputRevision||link.Active||id!=0){
                    link.Send(Op.EndView,p.A,4);return;
                }
                IntPtr h=p.B==2?drag:p.B==0?ShareSource.Foreground():IntPtr.Zero;
                drag=IntPtr.Zero;
                if(p.B!=1&&h==IntPtr.Zero){link.Send(Op.EndView,p.A,p.B==2?0:2);return;}
                var approvedTarget=new ShareSource(p.B==1,h);
                if(approvedTarget.Bounds.IsEmpty){link.Send(Op.EndView,p.A,2);return;}
                pending=true;idle=false;id=p.A;link.Watching=true;
                post(delegate{Ask(p.A,p.B==1,approvedTarget);});
                return;
            }
            if(id==0||id!=p.A)return;
            if(p.Type==Op.EndView){
                if(!link.Host){
                    // Clear eligibility on the reader thread before the next command.
                    source=null;pending=false;link.Watching=false;id=0;Wake();
                    post(delegate{ClearGuest();});
                }else post(delegate{if(id==p.A)End(p.B,false);});
            }else if(link.Host&&p.Type==Op.Frame){
                lock(sync){
                    if(id!=p.A||disposed)return;
                    latest=p;
                    if(!decoding){decoding=true;ThreadPool.QueueUserWorkItem(delegate{Decode();});}
                }
            }else if(!link.Host&&p.Type==Op.Seen){
                if(p.B>Volatile.Read(ref ack)&&p.B<=Volatile.Read(ref highestOffered)){
                    Interlocked.Exchange(ref ack,p.B);Wake();
                }
            }else if(!link.Host&&p.Type==Op.ViewIdle){
                idle=p.B!=0;Interlocked.Increment(ref restore);Wake();
            }
        }
        void Wake(){var signal=flow;if(signal!=null)signal.Signal();}
        void Decode()
        {
            Packet pkt;
            lock(sync){pkt=latest;latest=null;if(pkt==null){decoding=false;return;}}
            Bitmap image=null;
            Point point=Point.Empty;Size canvas=Size.Empty;int basis=0;
            try{image=FrameDelta.Decode(pkt.Image,pkt.B,link.PeerRevision>=Session.Revision,out point,out canvas,out basis);}catch(Exception){}
            if(disposed){if(image!=null)image.Dispose();return;}
            // The decoder owns a single slot until the UI presents this image.
            // Let the peer prepare the next one without waiting for the UI queue.
            if(image!=null&&id==pkt.A)link.Send(Op.Seen,pkt.A,pkt.B);
            post(delegate{
                if(id==pkt.A&&viewer!=null&&!disposed){
                    limit.Stop();
                    if(image==null)End(3,true);
                    else if(basis!=0){
                        bool ok;
                        using(image)ok=displayed>=basis&&displayed<pkt.B&&viewer.Patch(image,point,canvas);
                        if(!ok)End(3,true);
                        else displayed=pkt.B;
                    }else{displayed=pkt.B;viewer.Present(image);}
                }else if(image!=null)image.Dispose();
                lock(sync){
                    if(latest!=null&&!disposed)ThreadPool.QueueUserWorkItem(delegate{Decode();});
                    else decoding=false;
                }
            });
        }
        void Ask(int token,bool desktop,ShareSource requested)
        {
            if(disposed||id!=token||link.Closed)return;
            int grant=device==null?0:device.ViewAccess(link.Link.Pin);
            if(grant<(desktop?2:1)&&(desktop||!remember)){
                using(var d=new Form{Text=Lang.T("邻屏 · 确认共享","TwinDesk · Confirm Share"),TopMost=true,Icon=logo,
                    FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,
                    AutoScaleDimensions=new SizeF(96,96),AutoScaleMode=AutoScaleMode.Dpi,
                    StartPosition=FormStartPosition.CenterScreen,ClientSize=new Size(444,224),
                    BackColor=Art.Sheet,Font=new Font("Microsoft YaHei UI",10f)})
                using(var timeout=new System.Windows.Forms.Timer{Interval=40000}){
                    var title=new Label{Text=desktop?Lang.T("允许共享整个桌面？","Share entire desktop?"):Lang.T("允许共享这个应用？","Share this app?"),Bounds=new Rectangle(20,16,402,36),
                        Font=new Font("Microsoft YaHei UI",15,FontStyle.Bold),ForeColor=Art.Ink};
                    var info=new Label{Text=Lang.T(
                        link.Link.Name+" 将能查看并操作"+(desktop?"所有屏幕，包括通知。":"刚才选中的应用窗口。")+"\n共享期间，点击屏幕顶部的红色提示即可停止。",
                        link.Link.Name+" will be able to view and control "+(desktop?"all screens, including notifications.":"the selected app window.")+"\nClick the red bar at the top of the screen to stop anytime."),
                        Bounds=new Rectangle(22,59,400,62),ForeColor=Art.Muted};
                    var accept=new CheckBox{Text=Lang.T("本次连接内允许继续拉回其他应用","Allow pulling other apps during this session"),Visible=!desktop,Bounds=new Rectangle(22,119,400,28)};
                    var no=new Button{Text=Lang.T("取消","Cancel"),DialogResult=DialogResult.Cancel,Bounds=new Rectangle(153,166,108,38)};
                    var yes=new Button{Text=desktop?Lang.T("共享整个桌面","Share Desktop"):Lang.T("共享此应用","Share App"),DialogResult=DialogResult.OK,
                        Bounds=new Rectangle(273,166,148,38),FlatStyle=FlatStyle.Flat,BackColor=Art.Blue,ForeColor=Color.White};
                    d.Controls.AddRange(new Control[]{title,info,accept,no,yes});d.CancelButton=no;
                    d.Shown+=delegate{no.Focus();timeout.Start();};
                    timeout.Tick+=delegate{d.DialogResult=DialogResult.Cancel;};
                    question=d;DialogResult answer;
                    try{answer=d.ShowDialog();}finally{question=null;}
                    if(id!=token||disposed||link.Closed)return;
                    if(answer!=DialogResult.OK){End(1,true);return;}
                    if(!desktop)remember=accept.Checked;
                }
            }
            if(id!=token||link.Closed)return;
            requested.Restore();
            if(requested.Bounds.IsEmpty){End(2,true);return;}
            badge=new Notice(desktop?Lang.T("正在共享桌面   ·   点击停止","Sharing Desktop · Click to Stop"):Lang.T("正在共享应用   ·   点击停止","Sharing App · Click to Stop"),true,StopLocal);
            badge.Show();
            if(!badge.Visible||id!=token){End(3,true);return;}
            Interlocked.Exchange(ref ack,0);Interlocked.Exchange(ref highestOffered,0);
            Interlocked.Exchange(ref lastMotion,clock.ElapsedMilliseconds);
            source=requested;pending=false;
            new Thread(delegate(){Stream(token,requested);}){IsBackground=true,Name="邻屏 · 共享画面"}.Start();
        }
        // Two credits overlap capture and decode, with a single replaceable
        // unsent image. A frame can depend only on the acknowledged canvas.
        void Stream(int token,ShareSource approved)
        {
            int seq=0,fail=0,native=0,epoch=Volatile.Read(ref restore);
            long next=0,sentAt=0,calm=0;
            Size prior=Size.Empty;
            Rectangle dirty=Rectangle.Empty;
            bool modern=link.PeerRevision>=Session.Revision;
            var compressor=new LiveImage.Compressor();
            var partial=new LiveImage.Compressor();
            using(var pacer=new FramePacer())
            using(var frames=approved.OpenFrames()){
            try{
                if(id!=token||disposed||source!=approved)return;
                flow=pacer;
                while(!disposed&&!link.Closed&&id==token&&source==approved){
                    if(idle){pacer.Wait(1000);continue;}
                    if(epoch!=Volatile.Read(ref restore)){
                        native=0;prior=Size.Empty;epoch=Volatile.Read(ref restore);
                        sentAt=clock.ElapsedMilliseconds;next=0;
                    }
                    int basis=Volatile.Read(ref ack);
                    if(seq-basis>=(modern?2:1)){
                        if(clock.ElapsedMilliseconds-sentAt>5500)break;
                        pacer.Wait(500);continue;
                    }
                    long now=Stopwatch.GetTimestamp();
                    if(resting&&clock.ElapsedMilliseconds-Interlocked.Read(ref lastMotion)<180){next=0;resting=false;}
                    if(now<next){pacer.Until(next);continue;}
                    next=now+FramePacer.Step;
                    bool changed;
                    var image=frames.Next(out changed);
                    if(image==null){
                        if(++fail>4)break;
                        prior=Size.Empty;native=0;pacer.Wait(64);continue;
                    }
                    fail=0;
                    if(idle||disposed||id!=token||source!=approved||epoch!=Volatile.Read(ref restore))continue;
                    if(image.Size==prior&&!changed){
                        if(++calm>3){
                            long age=clock.ElapsedMilliseconds-Interlocked.Read(ref lastMotion);
                            if(age>180){
                                resting=true;
                                next=Stopwatch.GetTimestamp()+Stopwatch.Frequency/(age>2500?5:age>700?12:36);
                            }
                        }
                        continue;
                    }
                    calm=0;resting=false;
                    if(image.Size!=prior)native=0;
                    var full=new Rectangle(Point.Empty,image.Size);
                    var delta=frames.Dirty;
                    var rect=modern?FrameDelta.Region(delta,dirty,image.Size,seq-basis,native):full;
                    byte[] data=null;
                    if(rect!=full&&basis>0){
                        using(var crop=frames.Region(rect)){
                            if(crop!=null){
                                byte[] body=partial.Encode(crop,92);
                                if(partial.Size==rect.Size)data=FrameDelta.Pack(body,rect.Location,image.Size,basis);
                            }
                        }
                    }
                    if(data==null){
                        if(!modern&&(image.Width>1440||image.Height>900)){
                            double ratio=Math.Min(1440.0/image.Width,900.0/image.Height);
                            using(var small=new Bitmap(image,Math.Max(1,(int)(image.Width*ratio)),Math.Max(1,(int)(image.Height*ratio))))
                                data=compressor.Encode(small,79);
                        }else data=compressor.Encode(image,88);
                        if(compressor.Size!=image.Size)native=-1;
                    }
                    if(idle||disposed||id!=token||source!=approved||epoch!=Volatile.Read(ref restore))continue;
                    native=Math.Min(2,native+1);dirty=delta;prior=image.Size;
                    sentAt=clock.ElapsedMilliseconds;
                    Volatile.Write(ref highestOffered,++seq);
                    link.OfferFrame(token,seq,data);
                }
            }catch(Exception){}
            finally{if(flow==pacer)flow=null;}
            }
            post(delegate{if(id==token&&!disposed)End(3,true);});
        }
        // The input thread cannot approve a request. While the guest dialog
        // is present it discards input, including queued button & key packets.
        bool Input(Packet p,ILocalPointer pointer)
        {
            if(p.Type==Op.Leave){viewInput=false;validPoint=false;inputId=0;return false;}
            if(p.Type==Op.Enter){
                viewInput=p.C!=0||pending;drag=IntPtr.Zero;validPoint=false;
                inputId=viewInput&&!pending&&p.C==1&&p.D==id&&source!=null?id:0;
                if(viewInput&&inputId==0)return true;
            }
            if(pending)return true;
            if(source!=null){
                Interlocked.Exchange(ref lastMotion,clock.ElapsedMilliseconds);
                if(resting)Wake();
            }
            if(!viewInput){
                if(p.Type==Op.Button&&p.A==0){
                    drag=IntPtr.Zero;
                    if(p.B==1&&link.PeerRevision>=Session.InputRevision){
                        // Send the actual click before querying any third-party
                        // window's caption handler. Never hold input for that query.
                        pointer.Button(0,true);
                        drag=ShareSource.WindowAt(new Point(p.C,p.D),true);
                        return true;
                    }
                }
                return false;
            }
            var s=source;
            if(s==null||disposed||idle||inputId==0||inputId!=id){pointer.Release();return true;}
            if(p.Type==Op.Enter||p.Type==Op.Move){
                normalized=new Point(p.A,p.B);
                Point xy;validPoint=s.Map(p.A,p.B,out xy);
                if(validPoint)pointer.Move(xy.X,xy.Y);else pointer.Release();
                return true;
            }
            if(p.Type==Op.Key){
                if(validPoint&&s.CanType)pointer.Key(p.A,p.B!=0);else pointer.Release();
                return true;
            }
            if(p.Type==Op.Button||p.Type==Op.Wheel){
                Point xy;
                if(!validPoint||!s.Map(normalized.X,normalized.Y,out xy)){pointer.Release();return true;}
                pointer.Move(xy.X,xy.Y);
                if(p.Type==Op.Wheel)pointer.Wheel(p.A);
                else if(p.A>=0&&p.A<3)pointer.Button(p.A,p.B!=0);
            }
            return true;
        }
        public void StopLocal()
        {
            if(!Busy)return;
            remember=false;
            End(0,true);
            // Release any held input immediately even if the controller stalls.
            if(!link.Host&&link.Active)link.Dispose();
        }
        void ClearGuest()
        {
            if(question!=null&&!question.IsDisposed)question.DialogResult=DialogResult.Cancel;
            if(badge!=null){badge.Dispose();badge=null;}
        }
        void End(int reason,bool tell)
        {
            int old=id;
            if(old==0)return;
            id=0;pending=false;source=null;limit.Stop();link.Watching=false;Wake();
            lock(sync){latest=null;}
            if(link.Host){
                if(BeforeViewerRelease!=null)BeforeViewerRelease();
                if(link.Active)link.Send(Op.Leave);
                var v=viewer;viewer=null;
                if(v!=null&&!v.IsDisposed&&!v.Disposing)v.Dispose();
            }else ClearGuest();
            if(tell&&!link.Closed)link.Send(Op.EndView,old,reason);
            if(link.Host&&reason!=0&&!disposed&&!link.Closed)hint(reason==1?Lang.T("副机未同意本次共享。","Guest declined the share request."):
                reason==2?Lang.T("请在副机打开普通应用窗口，再按 F10。","Focus a regular app window on the guest, then press F10."):
                reason==3?Lang.T("无法获取此应用画面，可能已关闭、最小化或受保护。","Unable to capture app; it may be closed, minimized, or protected."):
                reason==5?Lang.T("共享请求超时，请在副机确认。","Share request timed out; please confirm on the guest."):Lang.T("副机暂时无法共享，请稍后重试。","Guest cannot share right now; please try again."));
        }
        public void Dispose()
        {
            if(disposed)return;
            disposed=true;link.Control=null;link.ViewInput=null;
            End(0,false);ClearGuest();limit.Dispose();
        }
    }
}
