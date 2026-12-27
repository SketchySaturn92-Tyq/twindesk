using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Reflection;
using System.Threading;
using TwinDesk;

// Separate process, no desktop input, isolated identity, no LAN adapter, no Win32 input automation.
namespace TwinDesk {
    internal sealed class LocalNet
    {
        public const int Port=0,WebPort=0;
        public IPAddress Address=IPAddress.Loopback,Mask=IPAddress.Parse("255.0.0.0");
        public static LocalNet Current(){return new LocalNet();}
        public bool Local(IPAddress address){return false;}
        public IPAddress Find(string anchor,Func<bool> f){return null;}
        public void StopAnnounce(){}
        public void Announce(string anchor,Func<bool> f){}
    }
    internal sealed class DesktopInput:ILocalPointer
    {
        public static PointerMarker Marker;
        public Rectangle Area {get{throw new InvalidOperationException();}}
        public void Move(int x,int y){throw new InvalidOperationException();}
        public void Key(int k,bool b){throw new InvalidOperationException();}
        public void Button(int k,bool b){throw new InvalidOperationException();}
        public void Wheel(int n){throw new InvalidOperationException();}
        public void Release(){}
        public void Dispose(){}
    }
}
internal static class TrayChecks
{
    [STAThread] public static int Main(string[] args)
    {
        var dir=args[0];
        if(args.Length==2)
        {
            using(var test=new Device(dir))
                File.WriteAllLines(args[1],new[]{test.Fingerprint,"Loopback","127.0.0.1"});
            return 0;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var c=Stopwatch.StartNew();
        var proc=Process.GetCurrentProcess();
        string fail="";
        using(var dev=new Device(dir))
        using(var wake=new EventWaitHandle(false,EventResetMode.AutoReset))
        using(var tray=new Tray(dev,wake))
        using(var timeout=new System.Windows.Forms.Timer{Interval=1000})
        {
            var flags=BindingFlags.NonPublic|BindingFlags.Instance;
            var join=(Join)typeof(Tray).GetField("join",flags).GetValue(tray);
            var icon=(NotifyIcon)typeof(Tray).GetField("icon",flags).GetValue(tray);
            Stopwatch exit=new Stopwatch();
            timeout.Tick+=delegate {
                timeout.Stop();
                try{
                    if(!join.Host||join.Page==null||!join.Page.Running||!icon.Visible)throw new Exception("Tray startup");
                    Console.WriteLine("PASS startup and isolated handoff");
                    // Exercise the managed right-click handler in this test instance.
                    var click=typeof(NotifyIcon).GetMethod("OnMouseClick",flags);
                    if(click==null)throw new Exception("No OnMouseClick");
                    exit.Start();
                    click.Invoke(icon,new object[]{new MouseEventArgs(MouseButtons.Right,1,0,0,0)});
                    if(!icon.Visible||join.Page==null||icon.ContextMenuStrip==null)throw new Exception("Right-click caused exit");
                    var cmds=icon.ContextMenuStrip.Items;
                    if(cmds[0].Text!="打开面板"||cmds[cmds.Count-1].Text!="退出")throw new Exception("Tray menu labels");
                    Console.WriteLine("PASS right-click keeps app alive, Open Panel and Exit menu items");
                    if(tray.ShowInTaskbar||tray.Visible)throw new Exception("tray host shown");
                    // The settings window is a child of the tray lifecycle, not vice versa.
                    for(int n=0;n<2;n++){
                        cmds[0].PerformClick();Application.DoEvents();
                        var panel=(LayoutDialog)typeof(Tray).GetField("panel",flags).GetValue(tray);
                        if(panel==null||panel.ShowInTaskbar||!panel.Visible)throw new Exception("panel taskbar visibility");
                        panel.Close();Application.DoEvents();
                        if(!icon.Visible||join.Page==null||!join.Page.Running||join.Paused||join.Locked||tray.IsDisposed)
                            throw new Exception("closing panel stopped shared service");
                    }
                    Console.WriteLine("PASS twice closing/reopening utility panel keeps tray session alive without taskbar button");
                    var changeSession=typeof(Tray).GetMethod("Switch",flags);
                    var power=typeof(Tray).GetMethod("Power",flags);
                    changeSession.Invoke(tray,new object[]{null,new Microsoft.Win32.SessionSwitchEventArgs(Microsoft.Win32.SessionSwitchReason.SessionLock)});
                    power.Invoke(tray,new object[]{null,new Microsoft.Win32.PowerModeChangedEventArgs(Microsoft.Win32.PowerModes.Suspend)});
                    power.Invoke(tray,new object[]{null,new Microsoft.Win32.PowerModeChangedEventArgs(Microsoft.Win32.PowerModes.Resume)});
                    Application.DoEvents();
                    if(!join.Locked)throw new Exception("Resume cleared session lock");
                    changeSession.Invoke(tray,new object[]{null,new Microsoft.Win32.SessionSwitchEventArgs(Microsoft.Win32.SessionSwitchReason.SessionUnlock)});
                    Application.DoEvents();
                    if(join.Locked)throw new Exception("Session lock stuck");
                    Console.WriteLine("PASS sleep and resume preserve existing session lock until unlock");
                    exit.Restart();
                    cmds[cmds.Count-1].PerformClick();
                    if(icon.Visible||join.Page!=null)throw new Exception("Resources not released");
                }catch(Exception e){fail=e.ToString();Application.ExitThread();}
            };
            timeout.Start();
            Application.Run();
            tray.CloseTray();
            if(fail.Length!=0){Console.WriteLine(fail);return 1;}
            Console.WriteLine("PASS Exit menu path; released tray and handoff; returned from message loop in "+exit.ElapsedMilliseconds+" ms");
        }
        return 0;
    }
}
