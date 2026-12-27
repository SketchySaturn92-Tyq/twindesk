using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using TwinDesk;

// No real peer, hooks, input injection or desktop screenshots. --foreground
// also exercises the real foreground window, cursor and clip for a short time.
// The only button messages are calls into our own form's WndProc.
namespace TwinDesk
{
    internal sealed class Device { public static readonly string DataFolder=AppDomain.CurrentDomain.BaseDirectory; }
    internal static class Art { public static Color Blue=Color.Blue; public static Color Rgb(int n){return Color.Black;} }
#if !EDGE_SENSOR
    internal sealed class EdgeSensor:IDisposable {
        public EdgeSensor(Settings s,Func<bool> skip,Action cross){}
        public void Dispose(){}
        public void SetBlocked(bool b){}
        public string Guard{get{return null;}}
    }
#endif
    internal enum Op { Enter, Leave, Move, Button, Key, Wheel }
    internal sealed class Session {
        public const int Revision=5,InputRevision=4;
        public int PeerRevision=4;
        public Rectangle Remote=new Rectangle(-1600,0,1600,900);
        public bool Closed;
        public List<string> events=new List<string>();
        public Point destination;
        public int moves;
        public void Send(Op o,int a=0,int b=0,int c=0,int d=0){
            if(o==Op.Enter||o==Op.Move){destination=new Point(a,b);if(o==Op.Move){moves++;return;}}
            if(o==Op.Button&&(destination.X!=c||destination.Y!=d))throw new Exception("wrong coordinates");
            events.Add(o==Op.Button||o==Op.Wheel?o+" "+a+" "+b:o.ToString());
        }
        public void CheckPeer(){}
    }
}

internal static class CaptureChecks
{
    [StructLayout(LayoutKind.Sequential)] struct Info {public int cbSize,flags;public IntPtr cursor;public Point p;}
    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref Info info);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    static readonly BindingFlags scope=BindingFlags.Instance|BindingFlags.NonPublic;
    static int Shown(){
        var c=new Info{cbSize=Marshal.SizeOf(typeof(Info))};
        Check(GetCursorInfo(ref c),"cursor info");return c.flags&1;
    }
    static void Check(bool b,string error){if(!b)throw new Exception(error);}
    static void Call(Edge e,string name,params object[] args){
        typeof(Edge).GetMethod(name,scope).Invoke(e,args);
    }
    static void Local(Edge e,int msg,int code=0){
        Check(WindowFromPoint(Cursor.Position)==e.Handle,"click would go to the wrong window");
        Call(e,"WndProc",Message.Create(e.Handle,msg,(IntPtr)code,IntPtr.Zero));
    }
    static void Layout(){
        int count=0;
        foreach(var r in new[]{new Rectangle(-1920,-300,1920,1080),new Rectangle(0,0,3840,2160),
                                new Rectangle(-640,100,640,480),new Rectangle(10,-500,128,256)}){
            for(int side=0;side<4;side++)for(int f=0;f<=20;f++){
                Point p=new Point(r.Left+(r.Width-1)*f/20,r.Top+(r.Height-1)*f/20);
                Rectangle box=MousePad.Place(r,p,side);
                Check(!box.IsEmpty&&r.Contains(box)&&box.Width<=512&&box.Height<=512,"pad outside display");
                Check(box.Left>=r.Left+16&&box.Right<=r.Right-16&&box.Top>=r.Top+16&&box.Bottom<=r.Bottom-16,"sensor overlap");
                count++;
            }
        }
        Check(MousePad.Place(new Rectangle(0,0,64,64),Point.Empty,0).IsEmpty,"tiny display");
        Console.WriteLine("PASS {0} confined pointer placements, DPI-independent, 4 sides and negative coordinates",count);
    }
    static void Active(){
        var pos=Cursor.Position;var savedClip=Cursor.Clip;
        Check(Control.MouseButtons==MouseButtons.None&&Control.ModifierKeys==Keys.None&&savedClip.Contains(SystemInformation.VirtualScreen),"desktop busy, no test");
        using(var local=new Form{Text="邻屏 · 测试",Size=new Size(224,68),StartPosition=FormStartPosition.Manual,
            FormBorderStyle=FormBorderStyle.None,Location=new Point(pos.X-112,pos.Y-34),ShowInTaskbar=false}){
        local.Controls.Add(new Label{Text="邻屏 · 正在测试鼠标切换",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleCenter});
        local.Show();local.Activate();Application.DoEvents();
        int before=Shown();
        Console.WriteLine("Own test form. Foreground={0} cursor={1}",GetForegroundWindow()==local.Handle,before);
        try{
            for(int n=0;n<8;n++){
                Cursor.Position=pos;
                local.Activate();Application.DoEvents();
                var fake=new Session();
                var cfg=new Settings{Side=n%4,Delay=0};
                bool early=true;
                using(var edge=new Edge(fake,cfg,delegate{return false;},delegate{
                    if(early&&fake.events.Count>1)Console.WriteLine("Early release "+new StackTrace());
                },delegate(int k){throw new Exception("unexpected pull");})){
                    edge.Manual();
                    if(fake.events.Count==0)Console.WriteLine("Entry pending. Foreground={0} focus={1} capture={2} visible={3} bounds={4}",GetForegroundWindow()==edge.Handle,edge.ContainsFocus,edge.Capture,edge.Visible,edge.Bounds);
                    Application.DoEvents();
                    Call(edge,"Poll");
                    if(fake.events.Count==0)Console.WriteLine("After poll. Foreground={0} focus={1} capture={2} visible={3} bounds={4}",GetForegroundWindow()==edge.Handle,edge.ContainsFocus,edge.Capture,edge.Visible,edge.Bounds);
                    Check(GetForegroundWindow()==edge.Handle&&edge.Capture&&fake.events.Count==1&&fake.events[0]=="Enter","foreground/enter unavailable: "+(GetForegroundWindow()==edge.Handle)+"/"+edge.Capture+"/"+String.Join(",",fake.events));
                    Check(Shown()==0,"visible cursor");
                    var clip=Cursor.Clip;
                    Check(edge.Bounds.Contains(clip)&&clip.Width>32&&clip.Width<savedClip.Width,"clip bounds "+clip+" pad "+edge.Bounds);
                    var t=(Timer)typeof(Edge).GetField("timer",scope).GetValue(edge);
                    t.Stop(); // No timer fallback; the first motion must reach the mock.
                    var w=Stopwatch.StartNew();
                    var p=Cursor.Position;
                    var delta=new[]{new Point(-30,0),new Point(30,0),new Point(0,-30),new Point(0,30)}[cfg.Side];
                    if(n==0){
                        typeof(Edge).GetField("enteredAt",scope).SetValue(edge,
                           ((Stopwatch)typeof(Edge).GetField("watch",scope).GetValue(edge)).ElapsedMilliseconds);
                        Cursor.Position=new Point(p.X+12,p.Y);Call(edge,"TrackPointer");
                        Check(edge.Busy&&fake.events.Count==1,"reflected seam move caused immediate return");
                        w.Restart();
                    }
                    Cursor.Position=new Point(p.X+delta.X,p.Y+delta.Y);
                    do{Application.DoEvents();}while(fake.moves==0&&w.ElapsedMilliseconds<80);
                    double ms=w.Elapsed.TotalMilliseconds;
                    Check(fake.moves>0,"event-driven movement failed");
                    Local(edge,0x201);Local(edge,0x202);Local(edge,0x203);Local(edge,0x202);
                    Local(edge,0x204);Local(edge,0x205);Local(edge,0x207);Local(edge,0x208);Local(edge,0x20a,120<<16);
                    Check(String.Join(",",fake.events)=="Enter,Button 0 1,Button 0 0,Button 0 1,Button 0 0,Button 1 1,Button 1 0,Button 2 1,Button 2 0,Wheel 120 0","click sequence "+String.Join(",",fake.events));
                    Check(Shown()==0&&edge.Capture&&WindowFromPoint(Cursor.Position)==edge.Handle,"lost capture");
                    early=false;
                    if(n==0){
                        var f=Message.Create(edge.Handle,0x100,(IntPtr)Keys.F12,IntPtr.Zero);
                        Check(edge.PreFilterMessage(ref f),"F12 missed");
                    }else if(n==1)edge.Capture=false;
                    else if(n==2){fake.Closed=true;Call(edge,"Poll");}
                    else if(n==3)Local(edge,0x1F);
                    else {
                        // Cross back through the physical seam, without a button held.
                        var deadline=Stopwatch.StartNew();
                        for(int k=0;k<40&&edge.Busy&&deadline.ElapsedMilliseconds<200;k++){
                            var at=Cursor.Position;
                            Cursor.Position=new Point(at.X-3*delta.X,at.Y-3*delta.Y);
                            Call(edge,"TrackPointer");
                            if(edge.Busy){Application.DoEvents();System.Threading.Thread.Sleep(3);}
                        }
                    }
                    Check(!edge.Busy&&!edge.Visible&&!edge.Capture&&Shown()==1&&Cursor.Clip==savedClip,"cursor not restored: cursor="+Shown()+" clip="+Cursor.Clip);
                    Check(fake.events.Count==11&&fake.events[10]=="Leave","not released exactly once");
                    Cursor.Position=pos;
                    if(n==0){
                        local.Activate();Application.DoEvents();
                        fake.events.Clear();fake.moves=0;
                        edge.Manual();Application.DoEvents();Call(edge,"Poll");
                        Check((edge.Capture||GetForegroundWindow()!=edge.Handle)&&Shown()==0&&fake.events.Count==1&&fake.events[0]=="Enter","second entry on same window: "+edge.Capture+"/"+(GetForegroundWindow()==edge.Handle)+"/"+edge.Visible+"/"+Shown()+"/"+String.Join(",",fake.events));
                        Local(edge,0x201);
                        local.Activate();Application.DoEvents();
                        Check(!edge.Busy&&!edge.Capture&&Cursor.Clip==savedClip&&Shown()==1,"focus loss release");
                        Check(String.Join(",",fake.events)=="Enter,Button 0 1,Leave","missing focus-loss Leave");
                        Cursor.Position=pos;
                        Console.WriteLine("PASS same handle re-entry and foreground loss while left held");
                    }
                    Console.WriteLine("PASS foreground {0}, hit test, hidden cursor, first motion in {1:F3} ms without timer, buttons, double-click, wheel, release",n,ms);
                }
            }
        }finally{
            if(Cursor.Clip==savedClip)Cursor.Position=pos;
        }
        }
    }
    static void Background(){
        var pos=Cursor.Position;var saved=Cursor.Clip;
        Check(Control.MouseButtons==MouseButtons.None&&Control.ModifierKeys==Keys.None&&saved.Contains(SystemInformation.VirtualScreen),"desktop busy; unrestricted="+saved.Contains(SystemInformation.VirtualScreen));
        var simulated=new Session();
        using(var edge=new Edge(simulated,new Settings{Side=0,Delay=10},delegate{return false;},delegate{},delegate(int k){})){
            try{
#if EDGE_SENSOR
                Check(edge.Guard==null,"game lock in effect; skip live test");
                Rectangle display=SystemInformation.VirtualScreen;
                var guard=(EdgeSensor)typeof(Edge).GetField("sensor",scope).GetValue(edge);
                Point point=new Point(display.Left,display.Top+display.Height/2);
                Check(guard.Visible&&WindowFromPoint(point)==guard.Handle&&WindowFromPoint(new Point(point.X+1,point.Y))!=guard.Handle,"wrong edge hit area "+guard.Bounds+" visible "+guard.Visible+" desktop "+display);
                Cursor.Position=new Point(display.Left,display.Top+display.Height/2);
                var dwell=Stopwatch.StartNew();
                do{Application.DoEvents();System.Threading.Thread.Sleep(2);}while(simulated.events.Count==0&&dwell.ElapsedMilliseconds<450);
                Console.WriteLine("Sensor entry in {0}ms, panel closed",dwell.ElapsedMilliseconds);
#else
                edge.Manual();
#endif
                Application.DoEvents();
                Call(edge,"Poll");
                bool tray=GetForegroundWindow()!=edge.Handle;
                Console.WriteLine("No panel, background={0} visible={1} capture={2} shown={3} events={4}",tray,edge.Visible,edge.Capture,Shown(),String.Join(",",simulated.events));
                Check(edge.Busy&&Shown()==0&&simulated.events.Count==1&&simulated.events[0]=="Enter","tray did not enter");
                if(tray){
                    var key=Message.Create(edge.Handle,0x100,(IntPtr)Keys.A,IntPtr.Zero);
                    Check(!edge.PreFilterMessage(ref key),"keyboard must wait for foreground");
                }
                var center=Cursor.Position;
                Cursor.Position=new Point(center.X-44,center.Y+5);
                var t=Stopwatch.StartNew();
                do{Application.DoEvents();}while(simulated.moves==0&&t.ElapsedMilliseconds<90);
                Check(simulated.moves>0,"tray: missing first move");
                Local(edge,0x201);Local(edge,0x202);
                Check(String.Join(",",simulated.events)=="Enter,Button 0 1,Button 0 0","tray: lost first click");
                Console.WriteLine("PASS tray movement, hit-test, first click, focused after movement={0}",GetForegroundWindow()==edge.Handle);
                edge.ReturnHome();
                Check(!edge.Visible&&Cursor.Clip==saved&&simulated.events[3]=="Leave","tray release");
            }finally{edge.ReturnHome();if(Cursor.Clip==saved)Cursor.Position=pos;}
        }
    }
    [STAThread]public static int Main(string[] args){
        try{Layout();if(args.Length==1&&args[0]=="--foreground")Active();if(args.Length==1&&args[0]=="--tray")Background();return 0;}
        catch(Exception e){Console.WriteLine(e);return 1;}
    }
}
