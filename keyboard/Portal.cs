using System;
using System.Drawing;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.IO;
using System.Diagnostics;

namespace TwinDesk
{
    internal sealed class Settings
    {
        public int Side=0,Delay=35,Speed=100;
        public bool Enabled=true;
        public static readonly string[] Sides={"左侧","右侧","上方","下方"};
        readonly string file=Path.Combine(Device.DataFolder,"placement.txt");
        public Settings()
        {
            try{
                var p=File.ReadAllLines(file);
                if(p.Length!=4)return;
                Side=Positions.Limit(int.Parse(p[0]),0,3);Delay=Positions.Limit(int.Parse(p[1]),0,600);
                Speed=Positions.Limit(int.Parse(p[2]),50,200);Enabled=p[3]=="1";
            }catch{}
        }
        public void Save(int side,int delay,int speed,bool enabled)
        {
            string tmp=file+".tmp";
            File.WriteAllLines(tmp,new[]{side.ToString(),delay.ToString(),speed.ToString(),enabled?"1":"0"});
            if(File.Exists(file))File.Replace(tmp,file,null);
            else File.Move(tmp,file);
            Side=side;Delay=delay;Speed=speed;Enabled=enabled;
        }
    }
    internal sealed class Notice : Form
    {
        public readonly Label Info;
        protected override bool ShowWithoutActivation{get{return true;}}
        protected override CreateParams CreateParams
        {
            get
            {
                var cp=base.CreateParams;
                cp.ExStyle|=0x08000000|0x80; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
                return cp;
            }
        }
        protected override void WndProc(ref Message m)
        {
            if(m.Msg==0x21){m.Result=(IntPtr)3;return;} // MA_NOACTIVATE, still process the click
            base.WndProc(ref m);
        }
        public Notice(string text,bool sharing,Action stop)
        {
            SuspendLayout();
            AutoScaleDimensions=new SizeF(96,96); AutoScaleMode=AutoScaleMode.Dpi;
            Font=new Font("Microsoft YaHei UI",9f);
            StartPosition=FormStartPosition.Manual;FormBorderStyle=FormBorderStyle.None;
            TopMost=true; ShowInTaskbar=false;
            ClientSize=new Size(214,28);
            BackColor=sharing?Art.Rgb(0x963040):Art.Rgb(0x1d2536);
            Info=new Label{Text=text,Dock=DockStyle.Fill,ForeColor=Color.White};Controls.Add(Info);
            Info.TextAlign=ContentAlignment.MiddleCenter;Info.Cursor=Cursors.Hand;
            Info.Click+=delegate{stop();};
            ResumeLayout(true);
            var area=Screen.PrimaryScreen.WorkingArea;
            Location=new Point(area.Left+(area.Width-Width)/2,area.Top+4);
        }
    }

    // The edge feature is active only in a paired controller. Keyboard messages
    // come exclusively from our focused WinForms windows, never a global hook.
    internal sealed class Edge : Form,IMessageFilter
    {
        readonly Session session;
        readonly Settings settings;

        readonly EdgeSensor sensor;
        readonly Action changed;
        readonly Action<int> pull;
        bool leftHeld;
        readonly Timer timer=new Timer{Interval=80};
        readonly Stopwatch watch=Stopwatch.StartNew();
        Rectangle monitor;
        Bitmap light;
        readonly BorderWave wave=new BorderWave();
        int lightSide=-1;
        float lightScale;
        long illuminated;
        byte opacity;
        protected override CreateParams CreateParams
        {
            get{var p=base.CreateParams;p.ExStyle|=0x80000|0x80;return p;}
        }
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point p,uint flags);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr m,int mode,out uint x,out uint y);

        bool active,waiting,leaving,entering,abortEntry;
        // Mouse capture alone is not enough: the stationary host pointer must
        // also be over this foreground window, never above somebody else's UI.
        readonly MousePad pad=new MousePad();
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr SetCursor(IntPtr cursor);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h,int id,uint mods,uint key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h,int id);
        IntPtr priorFocus,homeWindow;
        int focusAttempts;
        bool pointerOnly,escapeKey,pullKey,desktopKey;
        long tryFocusAfter;
        bool movedIn;
        long enteredAt;
        bool Foreground {get{return IsHandleCreated && GetForegroundWindow()==Handle && ContainsFocus;}}
        bool OwnsInput {get{
            if(session.Closed||!IsHandleCreated)return false;
            if(!pointerOnly)return Foreground&&Capture;
            IntPtr f=GetForegroundWindow();
            if(f==Handle){
                if(!ContainsFocus)Focus();
                if(!Foreground)return false;
                Capture=true;
                if(!Capture)return false;
                DropShortcuts();
                pointerOnly=false;
                return true;
            }
            return priorFocus!=IntPtr.Zero&&f==priorFocus&&pad.Hidden;
        }}
        void DropShortcuts(){
            if(escapeKey)UnregisterHotKey(Handle,501);
            if(pullKey)UnregisterHotKey(Handle,502);
            if(desktopKey)UnregisterHotKey(Handle,503);
            escapeKey=pullKey=desktopKey=false;
        }
        long ignore;
        public string Guard {get{return sensor.Guard;}}
        public void Configure(bool locked){if(locked)ReturnHome();sensor.SetBlocked(locked);}
        Point previous,start,remote;
        Rectangle local,other;
        double rx,ry;
        public Edge(Session s,Settings cfg,Func<bool> skip,Action onActivity,Action<int> open)
        {
            session=s;settings=cfg;changed=onActivity;pull=open;
            FormBorderStyle=FormBorderStyle.None;StartPosition=FormStartPosition.Manual;
            Text="邻屏 · 跨屏控制";ShowInTaskbar=false; TopMost=true;BackColor=Art.Blue;
            ImeMode=ImeMode.Disable;
            AutoScaleMode=AutoScaleMode.None;
            AccessibleName="邻屏 · 跨屏控制，F12 返回主机";
            timer.Tick+=delegate{Poll();};
            sensor=new EdgeSensor(cfg,delegate{return Busy||skip()||watch.ElapsedMilliseconds<ignore||s.Closed||s.Remote.IsEmpty;},TryEnter);
        }
        public bool Busy{get{return active||waiting||entering||leaving;}}
        public void Manual()
        {
            if(!Busy&&!session.Closed&&!session.Remote.IsEmpty) TryEnter();
            else if(active)ReturnHome();
        }
        void Poll()
        {
            if(session.Closed){ReturnHome();return;}
            if(waiting&&opacity<255&&light!=null){
                double f=Math.Min(1,(watch.ElapsedMilliseconds-illuminated)/145.0);
                opacity=(byte)(255-165*Math.Pow(1-f,3));
                Glow.Apply(Handle,Bounds,light,opacity);
            }
            if(active)
            {
                if(!OwnsInput||other!=session.Remote||local!=SystemInformation.VirtualScreen||!pad.StillOurs(Handle))
                    ReturnHome();
                else if(!pointerOnly)TrackPointer();
                return;
            }
            if(waiting&&MouseButtons==MouseButtons.None&&GetForegroundWindow()!=IntPtr.Zero){Begin();return;}
            if(waiting&&(!Bounds.Contains(Cursor.Position)||watch.ElapsedMilliseconds-illuminated>4000))ReturnHome();
        }
        void TryEnter()
        {
            start=Cursor.Position;
            local=SystemInformation.VirtualScreen;
            other=session.Remote;
            if(other.Width<16||other.Height<16)return;
            homeWindow=GetForegroundWindow();
            session.CheckPeer();
            monitor=Screen.FromPoint(start).Bounds;
            uint dpi,ignored;
            if(GetDpiForMonitor(MonitorFromPoint(start,2),0,out dpi,out ignored)!=0)dpi=96;
            float scale=Math.Min(4,Math.Max(1,dpi/96f));
            if(light==null||lightSide!=settings.Side||lightScale!=scale){
                if(light!=null)light.Dispose();
                light=Glow.Draw(settings.Side,scale);lightSide=settings.Side;lightScale=scale;
                // Preserve a one-pixel hit target right on the edge when
                // Windows requires a local click to grant foreground focus.
                using(var g=Graphics.FromImage(light)){
                    using(var b=new SolidBrush(Color.FromArgb(5,16,100,255)))
                        g.FillRectangle(b,0,0,light.Width,light.Height);
                }
            }
            Bounds=Glow.Place(monitor,start,settings.Side,scale);
            illuminated=watch.ElapsedMilliseconds;
            opacity=SystemInformation.IsMenuAnimationEnabled?(byte)90:(byte)255;
            if(!Glow.Apply(Handle,Bounds,light,opacity))return;
            waiting=true;timer.Interval=16;timer.Start();
            Show();Activate();
            if(GetForegroundWindow()==Handle)Focus();
            if(GetForegroundWindow()!=IntPtr.Zero)Begin();
        }
        void Begin()
        {
            if(active||entering||leaving||!waiting||MouseButtons!=MouseButtons.None||session.Closed)return;
            entering=true;abortEntry=false;
            bool committed=false;
            try{
                priorFocus=GetForegroundWindow();
                if(priorFocus==IntPtr.Zero)return;
                pointerOnly=priorFocus!=Handle;
                if(pointerOnly){
                    // Only these explicit local commands can be used before
                    // the first normal click. No global typing interception.
                    escapeKey=RegisterHotKey(Handle,501,0x4000,123);
                    pullKey=RegisterHotKey(Handle,502,0x4000,121);
                    desktopKey=RegisterHotKey(Handle,503,0x4004,121);
                    tryFocusAfter=0;focusAttempts=0;
                }else{
                    if(!ContainsFocus)Focus();
                    Capture=true;
                    if(!Foreground||!Capture)return;
                }
                if(abortEntry||!pad.Acquire(this,monitor,start,settings.Side,local,priorFocus))return;
                // UpdateLayeredWindow can move the HWND without updating the
                // WinForms bounds cache used for the next edge transition.
                UpdateBounds();
                if(abortEntry||!OwnsInput||!pad.StillOurs(Handle))return;
                previous=Cursor.Position;
                enteredAt=watch.ElapsedMilliseconds;movedIn=false;
                remote=Positions.Enter(settings.Side,local,start,other);rx=remote.X;ry=remote.Y;
                Application.AddMessageFilter(this);
                waiting=false;active=true;timer.Interval=80;
                session.Send(Op.Enter,remote.X,remote.Y);
                committed=true;
            }finally{
                entering=false;
                if(!committed)ReturnHome();
            }
            // Enter is already on its way before the perimeter is drawn.
            if(active){
                wave.Start(monitor,settings.Side,start,lightScale);
                changed();
            }
        }
        public void ReturnHome()
        {
            if(entering){abortEntry=true;return;}
            if((!active&&!waiting)||leaving)return;
            leaving=true;
            bool was=active;
            active=waiting=leftHeld=false;timer.Stop();ignore=watch.ElapsedMilliseconds+240;
            try{
                if(was){
                    Application.RemoveMessageFilter(this);
                    session.Send(Op.Leave);
                }
            }finally{
                DropShortcuts();
                pointerOnly=false;priorFocus=IntPtr.Zero;
                pad.Release(was?Positions.Enter(settings.Side^1,other,remote,local):start);
                if(Capture)Capture=false;
                wave.Stop();
                Hide();leaving=false;
            }
            changed();
        }
        void BackToWork()
        {
            var target=homeWindow;
            bool restore=active&&Foreground&&target!=IntPtr.Zero&&target!=Handle;
            ReturnHome();
            if(restore&&(GetForegroundWindow()==IntPtr.Zero||GetForegroundWindow()==Handle))
                SetForegroundWindow(target);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            TrackPointer();
        }
        void TrackPointer()
        {
            if(!active)return;
            if(!OwnsInput){ReturnHome();return;}
            var p=Cursor.Position;
            if(!pad.Inside(p)){ReturnHome();return;}
            int dx=p.X-previous.X,dy=p.Y-previous.Y;
            if(dx==0 && dy==0)return;
            if(pointerOnly&&focusAttempts<2&&watch.ElapsedMilliseconds>=tryFocusAfter){
                // A real move onto our window can grant normal Windows
                // foreground eligibility. A denied request never eats a click.
                focusAttempts++;tryFocusAfter=watch.ElapsedMilliseconds+160;
                if(SetForegroundWindow(Handle)&&GetForegroundWindow()==Handle&&active){
                    if(!ContainsFocus)Focus();
                }
                if(!active||!OwnsInput){ReturnHome();return;}
            }
            wave.Wake();
            previous=p;
            rx+=dx*settings.Speed/100.0;ry+=dy*settings.Speed/100.0;
            if(!movedIn){
                double depth=settings.Side==0?other.Right-rx:settings.Side==1?rx-other.Left:
                    settings.Side==2?other.Bottom-ry:ry-other.Top;
                if(depth>=16)movedIn=true;
            }
            if(Positions.Back(settings.Side,other,rx,ry)){
                // A synthetic move left over from the transfer can arrive
                // behind the warp. Suppress only an immediate bounce. Moving
                // inward, dragging and F12 all bypass this guard.
                if(!movedIn&&!leftHeld&&watch.ElapsedMilliseconds-enteredAt<65){
                    rx=remote.X;ry=remote.Y;previous=pad.Center;Cursor.Position=previous;return;
                }
                bool dragging=leftHeld;
                bool whole=(ModifierKeys&Keys.Shift)!=0;
                if(dragging)ReturnHome();else BackToWork();
                if(dragging&&session.PeerRevision>=Session.InputRevision)pull(whole?1:2);
                return;
            }
            rx=Math.Max(other.Left-(settings.Side==1?2:0),Math.Min(other.Right-1+(settings.Side==0?3:0),rx));
            ry=Math.Max(other.Top-(settings.Side==3?2:0),Math.Min(other.Bottom-1+(settings.Side==2?3:0),ry));
            var next=new Point(Positions.Limit((int)rx,other.Left,other.Right-1),Positions.Limit((int)ry,other.Top,other.Bottom-1));
            if(remote!=next){remote=next;session.Send(Op.Move,remote.X,remote.Y);}
            if(pad.NearLimit(p)){previous=pad.Center;Cursor.Position=previous;}
        }
        public static int Which(MouseButtons b)
        {
            return b==MouseButtons.Left?0:b==MouseButtons.Right?1:b==MouseButtons.Middle?2:-1;
        }
        protected override void WndProc(ref Message m)
        {
            if((active||entering)&&!leaving){
                if(m.Msg==0x20 && pad.Hidden){SetCursor(IntPtr.Zero);m.Result=(IntPtr)1;return;}
                if(active&&m.Msg==0x21&&pointerOnly){m.Result=(IntPtr)1;return;}
                if(active&&m.Msg==0x312&&pointerOnly){
                    int command=m.WParam.ToInt32();
                    if(command>=501&&command<=503){
                        ReturnHome();
                        if(command!=501)pull(command==503?1:0);
                        return;
                    }
                }
                if(m.Msg==0x215||m.Msg==0x1f||m.Msg==0x8||m.Msg==0x7e||
                   (m.Msg==0x6&&(m.WParam.ToInt64()&65535)==0)||(m.Msg==0x1c&&m.WParam==IntPtr.Zero)){
                    ReturnHome();
                }
            }
            // WinForms normally releases capture on WM_*BUTTONUP. Retain it
            // for the whole foreground interaction, including subsequent clicks.
            if(active&&m.Msg>=0x201&&m.Msg<=0x209){
                int button=(m.Msg-0x201)/3;
                bool down=(m.Msg-0x201)%3!=1;
                TrackPointer();
                if(active&&OwnsInput&&pad.StillOurs(Handle)){
                    if(button==0)leftHeld=down;
                    session.Send(Op.Button,button,down?1:0,remote.X,remote.Y);
                }else if(active)ReturnHome();
                return;
            }
            if(active&&m.Msg==0x200){TrackPointer();return;}
            if(active&&m.Msg==0x20a){
                TrackPointer();
                if(active)session.Send(Op.Wheel,unchecked((short)(m.WParam.ToInt64()>>16)));
                return;
            }
            if(active&&m.Msg>=0x20b&&m.Msg<=0x20d){m.Result=(IntPtr)1;return;}
            if(m.Msg==0x203&&waiting)return;
            if(m.Msg==0x202&&waiting){base.WndProc(ref m);Begin();return;}
            base.WndProc(ref m);
        }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if(e.CloseReason==CloseReason.UserClosing){e.Cancel=true;ReturnHome();}
            base.OnFormClosing(e);
        }
        public bool PreFilterMessage(ref Message m)
        {
            bool down=m.Msg==0x100||m.Msg==0x104;
            if(!down&&m.Msg!=0x101&&m.Msg!=0x105)return false;
            if(!active||!Foreground||!OwnsInput||pointerOnly||m.HWnd!=Handle)return false;
            int vk=(int)m.WParam&255;
            if(vk==91||vk==92||vk==229)return false;
            if(vk==(int)Keys.F10){
                if(down){bool all=(ModifierKeys&Keys.Shift)!=0;ReturnHome();pull(all?1:0);}
                return true;
            }
            if(vk==(int)Keys.F12)
            {
                if(down)BackToWork();
                return true;
            }
            if(vk==(int)Keys.F4&&(ModifierKeys&Keys.Alt)!=0)return false;
            session.Send(Op.Key,vk|((int)(m.LParam.ToInt64()>>24)&1)*256,down?1:0);
            return true;
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing)
            {
                ReturnHome();timer.Dispose();sensor.Dispose();wave.Dispose();pad.Dispose();
                if(light!=null){light.Dispose();light=null;}
            }
            base.Dispose(disposing);
        }
    }
}
