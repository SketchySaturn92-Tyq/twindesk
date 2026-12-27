using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using System.Diagnostics;

namespace TwinDesk
{
    internal static class LoginShortcut
    {
        static string Shortcut{get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup),"邻屏 · 键鼠共享.lnk");}}
        public static bool Enabled {get{return File.Exists(Shortcut);}}
        public static int Status()
        {
            if(!Enabled)return 0;
            try
            {
                var flags=Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder",
                    Path.GetFileName(Shortcut),null) as byte[];
                if(flags!=null&&flags.Length>0&&(flags[0]==3||flags[0]==7))return 0;
                dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic item=shell.CreateShortcut(Shortcut);
                string target=item.TargetPath;
                return File.Exists(target)?1:0;
            }catch{return -1;}
        }
        public static void Set(bool enabled,bool host)
        {
            if(!enabled){File.Delete(Shortcut);return;}
            string exe=Application.ExecutablePath;
            if(!host)
            {
                string installed=Path.Combine(Device.DataFolder,"邻屏.exe");
                if(!string.Equals(exe,installed,StringComparison.OrdinalIgnoreCase))File.Copy(exe,installed,true);
                exe=installed;
            }
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic shortcut=shell.CreateShortcut(Shortcut);
            shortcut.TargetPath=exe;
            shortcut.WorkingDirectory=Path.GetDirectoryName(exe);
            shortcut.Description="邻屏 · 在当前用户登录后连接已核对的键鼠共享设备";
            shortcut.Save();
            if(!Enabled)throw new IOException("无法创建登录启动快捷方式。");
        }
    }
    internal sealed class Tray : Form
    {
        readonly NotifyIcon icon;
        readonly Icon logo;
        readonly ContextMenuStrip menu=new ContextMenuStrip();
        readonly RegisteredWaitHandle resumeWait;
        readonly Settings cfg=new Settings();
        readonly Join join;
        readonly EventWaitHandle reopen;
        readonly ToolStripMenuItem state,pause,login,forget,manual,link,status,gaming;
        readonly bool hot;
        Edge portal;
        LiveWindow liveWindow;
        readonly ToolStripMenuItem pull,desktop,stop;
        LayoutDialog panel;
        PointerMarker marker;
        PairDialog prompt;
        bool showing,closing,autostart,grantPair,gameLock,sessionLocked,suspended,disconnected;
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr window,int id,uint mods,uint key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr window,int id);

        public Tray(Device me,EventWaitHandle again,bool offer=false)
        {
            reopen=again;
            ShowInTaskbar=false;
            Text="邻屏 · 键鼠共享";
            var window=Handle;
            hot=RegisterHotKey(window,451,0x4003,123);
            join=new Join(me,Ask,Changed,Paired);
            join.OfferUpgrade=offer;join.Side=cfg.Side;
            if(!join.Host)
            {
                marker=DesktopInput.Marker=new PointerMarker{PreferSystem=true};
                Session.LocalStartup=LoginShortcut.Status();
            }
            logo=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            icon=new NotifyIcon{Icon=logo,Visible=true,Text="邻屏 · 左键面板，右键菜单",ContextMenuStrip=menu};
            menu.Font=new Font("Microsoft YaHei UI",9.5f);
            menu.Renderer=new TrayRenderer();
            menu.Padding=new Padding(3,5,3,5);
            var open=Item("打开面板",Adjust);open.Font=new Font(menu.Font,FontStyle.Bold);
            state=Item("邻屏",Adjust);
            status=Item("等待连接",Adjust);status.ForeColor=Art.Blue;
            menu.Items.Add(new ToolStripSeparator());
            manual=Item("切到副机",delegate{
                // Let the tray menu release its own capture first.
                Post(delegate{
                    if(portal==null||gameLock||join.Paused||join.Locked)return;
                    if(liveWindow!=null&&liveWindow.Busy)liveWindow.StopLocal();
                    portal.Manual();
                });
            });manual.Visible=join.Host;
            pull=Item("拉回副机应用     F10",delegate{Pull(0);});pull.Visible=join.Host;
            desktop=Item("查看副机桌面     Shift + F10",delegate{Pull(1);});desktop.Visible=join.Host;
            stop=Item("停止共享画面",delegate{if(liveWindow!=null)liveWindow.StopLocal();});
            if(!join.Host){
                Item("管理主机画面权限…",ChooseAccess);
                ToolStripMenuItem ring=null;
                ring=Item("始终显示指针定位环",delegate{
                    marker.PreferSystem=!marker.PreferSystem;ring.Checked=!marker.PreferSystem;
                });
            }
            gaming=Item("游戏锁定 · 禁止穿屏",delegate{LockGame(!gameLock);});
            gaming.Visible=join.Host;
            link=Item("副机下载地址…",Address);link.Visible=join.Host&&!join.Trusted;
            pause=Item("暂停连接",Toggle);
            login=Item("登录后启动",delegate{SetLogin(!LoginShortcut.Enabled);});
            forget=Item("解除配对…",Forget);
            menu.Items.Add(new ToolStripSeparator());
            Item("使用说明",Details);
            menu.Items.Add(new ToolStripSeparator());
            Item("退出",delegate{CloseTray();Application.ExitThread();});
            icon.MouseClick+=delegate(object o,MouseEventArgs e){
                if(e.Button==MouseButtons.Left)Adjust();
            };
            menu.Opening+=delegate{UpdateStatus();};
            resumeWait=ThreadPool.RegisterWaitForSingleObject(reopen,delegate(object ignored,bool timedOut){
                Post(delegate{
                    bool openPanel=!join.Paused&&!join.Locked;
                    join.Resume();
                    if(!join.Trusted&&join.Host&&(join.Page==null||!join.Page.Running))join.OpenPairing();
                    UpdateStatus();
                    if(openPanel&&(portal==null||!portal.Busy))Adjust();
                });
            },null,Timeout.Infinite,false);
            SystemEvents.SessionSwitch+=Switch;
            SystemEvents.PowerModeChanged+=Power;
            NetworkChange.NetworkAddressChanged+=Network;
            Application.ApplicationExit+=Exit;
            join.Notify=delegate{Post(UpdateStatus);};
            UpdateStatus();join.Start();
        }
        void LockGame(bool value)
        {
            gameLock=value;
            if(value&&liveWindow!=null)liveWindow.StopLocal();
            if(portal!=null)portal.Configure(value);
            UpdateStatus();
        }
        void Network(object sender,EventArgs e){Post(join.NetworkChanged);}
        void Switch(object sender,SessionSwitchEventArgs e)
        {
            Post(delegate{
                switch(e.Reason){
                    case SessionSwitchReason.SessionLock:
                    case SessionSwitchReason.SessionLogoff:sessionLocked=true;break;
                    case SessionSwitchReason.SessionUnlock:sessionLocked=false;break;
                    case SessionSwitchReason.ConsoleDisconnect:disconnected=true;break;
                    case SessionSwitchReason.ConsoleConnect:disconnected=false;break;
                    default:return;
                }
                UpdateLock();
            });
        }
        void Power(object sender,PowerModeChangedEventArgs e)
        {
            if(e.Mode==PowerModes.Suspend||e.Mode==PowerModes.Resume)
                Post(delegate{suspended=e.Mode==PowerModes.Suspend;UpdateLock();});
        }
        void UpdateLock()
        {
            bool locked=suspended||sessionLocked||disconnected;
            if(locked==join.Locked)return;
            join.Locked=locked;if(locked&&prompt!=null)prompt.Close();join.Restart();
            UpdateStatus();
        }
        ToolStripMenuItem Item(string title,Action handler)
        {
            var item=new ToolStripMenuItem(title){Padding=new Padding(3,5,8,5)};
            item.Click+=delegate{handler();};menu.Items.Add(item);return item;
        }
        void Post(Action a)
        {
            if(closing||IsDisposed)return;
            try{BeginInvoke(new Action(delegate{if(!closing)a();}));}catch(InvalidOperationException){}
        }
        bool Ask(string name,string code)
        {
            return (bool)Invoke(new Func<bool>(delegate{
                if(closing||join.Paused||join.Locked)return false;
                using(var d=new PairDialog(join.Host,name,code))
                {
                    prompt=d;
                    try{
                        bool ok=d.ShowDialog()==DialogResult.OK;
                        if(ok){autostart=d.Login.Checked;grantPair=!join.Host&&d.Share.Checked;}
                        return ok;
                    }finally{prompt=null;}
                }
            }));
        }
        void SetLogin(bool on)
        {
            try{
                LoginShortcut.Set(on,join.Host);
                Session.LocalStartup=LoginShortcut.Status();
                var s=join.Live;
                if(!join.Host&&s!=null)s.Send(Op.Pong,0,Session.Revision,Session.LocalStartup,1);
            }
            catch(Exception e){Note("未能更改登录启动设置。\n"+e.Message);}
        }
        void Paired()
        {
            Post(delegate{
                SetLogin(autostart);
                if(!join.Host)try{
                    Upgrade.Mark(join.Me);
                    if(grantPair)join.Me.SetViewAccess(join.Anchor,2);
                    grantPair=false;
                }catch(Exception){Note("未能保存画面权限。请从副机托盘重新设置。");}
                icon.ShowBalloonTip(3200,"邻屏已配对",join.Host?"把鼠标推向"+Settings.Sides[cfg.Side]+"，键盘会跟过去。":"用主机键鼠即可操作副机。点托盘图标可以暂停或退出。",ToolTipIcon.Info);
            });
        }
        void Changed(Session s)
        {
            Post(delegate{
                if(portal!=null){portal.Dispose();portal=null;}
                if(liveWindow!=null){liveWindow.Dispose();liveWindow=null;}
                if(s!=null&&!s.Closed&&join.Live==s)
                    liveWindow=new LiveWindow(s,Post,delegate(string message){
                        if(!closing)icon.ShowBalloonTip(4000,"邻屏",message,ToolTipIcon.Info);
                    },logo,join.Me);
                if(s!=null&&!s.Closed&&join.Host&&join.Live==s)
                {
                    if(MeasureNext){MeasureNext=false;LinkTest.Run(s);}
                    portal=new Edge(s,cfg,delegate{return showing||menu.Visible||join.Paused||join.Locked||
                        (liveWindow!=null&&liveWindow.OwnsPointer);},delegate{if(!closing)UpdateStatus();},Pull);
                    portal.Configure(gameLock);
                    liveWindow.BeforeViewerRelease=delegate{if(portal!=null&&portal.Busy)portal.ReturnHome();};
                }
                UpdateStatus();
            });
        }
        internal static bool MeasureNext;
        void Pull(int kind)
        {
            var s=join.Live;
            if(!join.Host||join.Paused||join.Locked||gameLock||s==null||s.Closed||liveWindow==null)return;
            if(s.PeerRevision<Session.InputRevision){Address();return;}
            if(portal!=null)portal.ReturnHome();
            liveWindow.Open(kind);
        }
        void UpdateStatus()
        {
            var s=join.Live;
            bool online=s!=null&&!s.Closed;
            string text=join.Paused?"已暂停":join.Locked?"等待解锁":online?(s.Active?"键鼠在副机":"已连接 · 键鼠在主机"):
                join.Status.StartsWith("已连接")?"正在重连":join.Status;
            if(online&&gameLock)text="已连接 · 游戏锁定";
            string line="邻屏 · "+(join.Host?"主机":"副机")+" · "+text+" · 左键面板，右键菜单";
            if(icon.Text!=line)icon.Text=line.Substring(0,Math.Min(line.Length,63));
            state.Text="邻屏  ·  "+(join.Host?"主机":"副机")+"    "+text;
            string sub=online?s.Label:join.Host?"副机在"+Settings.Sides[cfg.Side]:"主机  "+join.HostName;
            if(online&&join.Host&&s.Milliseconds>=0)sub+="    "+s.Milliseconds+" ms";
            var pg=join.Page;if(join.Host&&!online&&pg!=null&&pg.Running)sub=pg.Url;
            status.Text=sub;
            pause.Text=join.Paused?"恢复自动连接":"暂停连接"+(hot?"    Ctrl + Alt + F12":"");
            login.Checked=LoginShortcut.Enabled;login.Enabled=join.Trusted;
            manual.Enabled=online&&portal!=null&&!s.Remote.IsEmpty&&!gameLock;
            pull.Enabled=desktop.Enabled=manual.Enabled&&s.PeerRevision>=Session.InputRevision;
            stop.Visible=liveWindow!=null&&liveWindow.Busy;
            gaming.Checked=gameLock;
            link.Text=join.Trusted?"更新副机…":"副机下载地址…";
            link.Visible=join.Host;forget.Enabled=join.Trusted;
        }
        void Toggle()
        {
            if(join.Paused)join.Resume();
            else{if(prompt!=null)prompt.Close();if(portal!=null)portal.ReturnHome();join.Pause();}
            UpdateStatus();
        }
        void Note(string message)
        {
            showing=true;
            try{MessageBox.Show(message,"邻屏  ·  键鼠共享",MessageBoxButtons.OK,MessageBoxIcon.Information);}
            finally{showing=false;}
        }
        void Address()
        {
            if(!join.Host)return;
            try{ShowAddress();}
            catch(System.Net.Sockets.SocketException){Note("无法打开下载页。请确认网络可用，且 8787 端口未被其他程序占用。键鼠连接不受影响。");}
            catch(IOException e){Note("无法读取邻屏程序。\n"+e.Message);}
            catch(UnauthorizedAccessException){Note("无法读取邻屏程序。请检查本机文件访问权限。");}
        }
        void ShowAddress()
        {
            if(join.Trusted)
            {
                var addr=join.OpenUpgrade();
                Note(addr==null?"请先恢复连接并确认主机联网。":
                     "在副机的浏览器中打开以下地址，下载并运行新版。\n\n"+addr+"\n\n只需在副机确认更新。将保留现有配对，下载页最多开放 30 分钟。");
                return;
            }
            join.Resume();
            var pg=join.Page;
            if(pg==null||!pg.Running)join.OpenPairing();
            var net=join.Network;
            if(net==null){Note("请先连接家庭局域网。");return;}
            pg=join.Page;
            if(pg==null||!pg.Running){
                Note("下载页尚未开启，请稍后重试。若仍然失败，请检查 8787 端口是否被其他程序占用。");return;
            }
            string url=pg.Url;
            Note("在副机浏览器打开   "+url+"\n\n下载并运行邻屏。两台电脑核对一次配对码即可。\n下载页仅供本地网络使用，配对成功或开启 30 分钟后关闭。");
        }
        void ChooseAccess()
        {
            if(join.Host||!join.Trusted||join.Locked||closing)return;
            bool resume=!join.Paused;
            if(resume)join.Pause();
            showing=true;
            try{
                var pin=join.Anchor;
                var level=Upgrade.ChooseAccess(join.HostName,null,join.Me.ViewAccess(pin));
                if(level>=0&&join.Trusted&&!join.Locked&&!closing)join.Me.SetViewAccess(pin,level);
            }catch(Exception e){Note("无法更改画面权限。\n"+e.Message);}
            finally{
                showing=false;
                if(resume&&!closing)join.Resume();
                UpdateStatus();
            }
        }
        void Details()
        {
            if(!join.Trusted&&join.Host){Address();return;}
            Note("跨屏时副机直接处理键鼠。只有拉回应用或查看桌面才传输画面，可在副机托盘管理权限。\n\n"+
              (join.Host?"鼠标从主机"+Settings.Sides[cfg.Side]+"边缘移入副机，反向移回。点目标后即可输入，F12 返回主机。\n关闭面板后仍可穿屏。左键点托盘图标打开面板，右键打开菜单。":
              "主机开启后会自动连接。可在托盘里暂停、退出或关闭登录启动。")+"\n\n"+
              "在副机操作时，拖动标题栏回到主机或按 F10 拉回应用。Shift + F10 查看整个桌面。F12 关闭共享窗口。\n"+
              (hot?"Ctrl + Alt + F12 暂停连接。\n":"")+"登录并解锁后使用。管理员窗口和系统保留快捷键可能无法跨机使用。");
        }
        PanelState Snapshot()
        {
            var s=join.Live;var n=join.Network;
            bool host=join.Host,online=s!=null&&!s.Closed&&!join.Locked&&!join.Paused;
            string local=n==null?"":n.Address.ToString(),other=online?s.Link.Address:"";
            return new PanelState{
                Host=host,Paired=join.Trusted,Online=online,Active=online&&s.Active,Paused=join.Paused,Locked=join.Locked,
                Gaming=gameLock,Checking=online&&host&&s.Remote.IsEmpty,Status=join.Status,
                HostName=host?Environment.MachineName:online?s.Link.Name:join.HostName,
                GuestName=!host?Environment.MachineName:online?s.Link.Name:"",
                HostIP=host?local:other,GuestIP=host?other:local,
                Revision=online?s.PeerRevision:-1,Startup=!host?Session.LocalStartup:online?s.PeerStartup:-1,
                Latency=online?s.Milliseconds:-1,Side=host||!online?cfg.Side:s.Side
            };
        }
        public void Adjust()
        {
            if(closing)return;
            if(portal!=null&&portal.Busy)portal.ReturnHome();
            if(panel!=null&&!panel.IsDisposed){panel.Activate();return;}
            var s=join.Live;if(s!=null)s.CheckPeer();
            var d=panel=new LayoutDialog(!join.Host&&s!=null?s.Side:cfg.Side,cfg.Delay,cfg.Enabled,cfg.Speed,Snapshot,
                delegate(int side,int delay,bool enabled,int speed){
                    if(!join.Host)return;
                    bool moved=cfg.Side!=side;
                    cfg.Save(side,delay,speed,enabled);
                    join.Side=side;
                    if(portal!=null)portal.Configure(gameLock);
                    var now=join.Live;if(moved&&now!=null){now.Side=side;now.CheckPeer();}
                    UpdateStatus();
                },Toggle,LockGame,Address,delegate(bool all){Pull(all?1:0);});
            d.StartPosition=FormStartPosition.CenterScreen;
            d.ShowInTaskbar=false;d.Icon=logo;d.ShowIcon=true;
            d.FormClosed+=delegate{
                panel=null;
                // This window never owns the input path. Re-arm the independent
                // edge after Windows restores the previous foreground window.
                Post(delegate{if(portal!=null&&!portal.Busy)portal.Configure(gameLock);});
            };
            d.Show();d.Activate();
        }
        void Forget()
        {
            showing=true;
            try{
                if(MessageBox.Show("要解除与该电脑的配对吗？\n"+(join.Host?"主机将开放 30 分钟的新配对。":"将同时移除副机的登录启动快捷方式。"),
                    "邻屏",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                join.Forget();if(!join.Host)SetLogin(false);
            }
            catch(Exception e){Note(e.Message);}
            finally{showing=false;}
        }
        protected override void WndProc(ref Message m)
        {
            if(m.Msg==0x312&&m.WParam==new IntPtr(451)&&join!=null){if(!join.Paused)Toggle();return;}
            base.WndProc(ref m);
        }
        public void FinishUpdate()
        {
            if(join.Host||!join.Trusted)return;
            string installed=Path.Combine(Device.DataFolder,"邻屏.exe");
            ThreadPool.QueueUserWorkItem(delegate{
                // Allow the verified downloader to exit and release its file.
                Thread.Sleep(1400);
                int n=PackageCleanup.Finish(installed);
                Post(delegate{icon.ShowBalloonTip(4000,"邻屏已更新",n>0?"已清理 "+n+" 个旧版或重复安装包。":"配对和登录启动设置已保留。",ToolTipIcon.Info);});
            });
        }
        void Exit(object sender,EventArgs e){CloseTray();}
        public void CloseTray()
        {
            if(closing)return;closing=true;
            SystemEvents.SessionSwitch-=Switch;SystemEvents.PowerModeChanged-=Power;
            NetworkChange.NetworkAddressChanged-=Network;Application.ApplicationExit-=Exit;
            if(hot)UnregisterHotKey(Handle,451);
            if(prompt!=null)prompt.Close();
            if(panel!=null)panel.Close();
            if(portal!=null)portal.Dispose();
            if(liveWindow!=null)liveWindow.Dispose();
            join.Dispose();resumeWait.Unregister(null);
            if(marker!=null){DesktopInput.Marker=null;marker.Dispose();}
            icon.Visible=false;icon.Dispose();menu.Dispose();logo.Dispose();
        }
    }
    internal static class Program
    {
        [STAThread]static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Run(args);
            var installed=Upgrade.InstalledLaunch;
            if(installed!=null){
                try{
                    var digest=PackageCleanup.Digest(Application.ExecutablePath);
                    if(digest==null||digest!=PackageCleanup.Digest(installed))throw new IOException("未能核对已安装的邻屏。");
                    Process.Start(new ProcessStartInfo(installed,"--finish-local-update"){UseShellExecute=false,WorkingDirectory=Device.DataFolder});
                }catch(Exception e){MessageBox.Show("请从安装目录重新打开邻屏。\n"+e.Message,"邻屏更新");}
            }
        }
        static void Run(string[] args)
        {
            bool first;
            using(var mutex=new Mutex(true,@"Local\TwinDesk.Keyboard.Tray.V2",out first))
            using(var again=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\TwinDesk.Keyboard.Wake.V2"))
            {
                try
                {
                    using(var device=new Device(Device.DataFolder))
                    {
                        if(Upgrade.IsGuestUpgrade(device))
                        {
                            if(!Upgrade.Install(device,mutex,!first))return;
                            if(Upgrade.InstalledLaunch!=null)return;
                        }
                        else if(!first){again.Set();return;}
                        Tray.MeasureNext=Array.IndexOf(args,"--measure-link")>=0;
                        using(var tray=new Tray(device,again,Array.IndexOf(args,"--offer-update")>=0))
                        {
                            if(Array.IndexOf(args,"--finish-local-update")>=0)
                                tray.FinishUpdate();
                            if(Array.IndexOf(args,"--panel")>=0)tray.BeginInvoke(new Action(tray.Adjust));
                            try{Application.Run();}finally{tray.CloseTray();}
                        }
                    }
                }
                catch(Exception e){MessageBox.Show("邻屏未能启动。\n"+e.Message,"邻屏",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
            }
        }
    }
}
