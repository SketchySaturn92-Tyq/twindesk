using System;
using System.Drawing;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TwinDesk
{
    // Notifications come from a 1px window at the selected border. No mouse
    // polling, raw-input subscription, or keyboard hooks while the user works locally.
    internal sealed class EdgeSensor : Form
    {
        delegate void ForegroundEvent(IntPtr h,uint evt,IntPtr window,int id,int child,uint thread,uint time);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min,uint max,IntPtr module,ForegroundEvent f,uint pid,uint tid,uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr h);
        Rectangle desired;
        readonly ForegroundEvent foreground;
        IntPtr notification;
        readonly Settings cfg;
        readonly Func<bool> busy;
        readonly Action cross;
        readonly Timer dwell=new Timer();
        bool blocked;
        public string Guard {get;private set;}
        protected override bool ShowWithoutActivation {get{return true;}}
        protected override CreateParams CreateParams
        {
            get{var p=base.CreateParams;p.ExStyle|=0x08000000|0x80;return p;}
        }
        public EdgeSensor(Settings settings,Func<bool> occupied,Action enter)
        {
            cfg=settings;busy=occupied;cross=enter;
            AutoScaleMode=AutoScaleMode.None;
            FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;TopMost=true;
            StartPosition=FormStartPosition.Manual;BackColor=Color.Teal;Opacity=0.01;
            Text="邻屏 · 穿屏边缘";
            dwell.Tick+=delegate{dwell.Stop();if(Available()&&GameGuard.Reason(true)==null)cross();};
            MouseEnter+=delegate{Arm();};
            MouseMove+=delegate{Arm();};
            MouseUp+=delegate{Arm();};
            MouseLeave+=delegate{dwell.Stop();};
            foreground=delegate(IntPtr hook,uint evt,IntPtr w,int id,int child,uint tid,uint time)
            {
                if(!IsDisposed&&!Disposing)Recheck();
            };
            var handle=Handle;
            // EVENT_SYSTEM_FOREGROUND, WINEVENT_OUTOFCONTEXT. No input events.
            notification=SetWinEventHook(3,3,IntPtr.Zero,foreground,0,0,0);
            SystemEvents.DisplaySettingsChanged+=Changed;
            Recheck();
        }
        void Arm()
        {
            if(dwell.Enabled||!Available())return;
            dwell.Interval=Math.Max(1,cfg.Delay);
            if(cfg.Delay==0){if(GameGuard.Reason(true)==null)cross();}
            else dwell.Start();
        }
        void Changed(object sender,EventArgs e)
        {
            try{if(!IsDisposed&&IsHandleCreated)BeginInvoke(new Action(Recheck));}
            catch(InvalidOperationException){}
        }
        protected override void WndProc(ref Message m)
        {
            if(m.Msg==0x21){m.Result=new IntPtr(3);return;}
            base.WndProc(ref m);
        }
        bool Available()
        {
            return !blocked&&Visible&&cfg.Enabled&&!busy()&&MouseButtons==MouseButtons.None&&ModifierKeys==Keys.None&&
                Positions.AtEdge(cfg.Side,SystemInformation.VirtualScreen,Cursor.Position);
        }
        public void SetBlocked(bool off){blocked=off;Recheck();}
        public void Recheck()
        {
            if(IsDisposed||Disposing)return;
            dwell.Stop();
            Guard=blocked?"手动锁定":!cfg.Enabled?null:GameGuard.Reason(false);
            if(Guard!=null||!cfg.Enabled){if(Visible)Hide();return;}
            var area=SystemInformation.VirtualScreen;
            int side=cfg.Side;
            var rect=side<2?new Rectangle(side==0?area.Left:area.Right-1,area.Top+12,1,area.Height-24)
                  :new Rectangle(area.Left+12,side==2?area.Top:area.Bottom-1,area.Width-24,1);
            if(desired!=rect){
                // A layered HWND can have a minimum extent of two physical
                // pixels. Shape the actual hit region to the single outer row.
                Bounds=rect;
                desired=rect;
                Region=new Region(new Rectangle(rect.Left-Left,rect.Top-Top,rect.Width,rect.Height));
            }
            if(!Visible)Show();
            if(Visible)Arm();
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing)
            {
                if(notification!=IntPtr.Zero){UnhookWinEvent(notification);notification=IntPtr.Zero;}
                SystemEvents.DisplaySettingsChanged-=Changed;
                dwell.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
