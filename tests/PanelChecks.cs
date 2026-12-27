using System;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using TwinDesk;

internal static class PanelChecks
{
    static T Member<T>(object owner,string name)
    {
        return (T)owner.GetType().GetField(name,BindingFlags.NonPublic|BindingFlags.Instance).GetValue(owner);
    }
    static void Input(Control c,string method,object args)
    {
        c.GetType().GetMethod(method,BindingFlags.NonPublic|BindingFlags.Instance).Invoke(c,new[]{args});
    }
    static void Check(bool ok,string why){if(!ok)throw new Exception(why);}
    static void Render(Sheet d,string name,float ratio)
    {
        if(!d.Visible){
            int originalHeight=d.ClientSize.Height;
            d.StartPosition=FormStartPosition.Manual;d.Location=new Point(-30000,-30000);
            d.ShowInTaskbar=false;d.Opacity=0;d.Show();Application.DoEvents();
            if(d is LayoutDialog)Check(Math.Abs(d.ClientSize.Height-originalHeight*d.ScaleFactor)<2,"panel height");
        }
        d.Fit(ratio);
        for(int k=0;k<25;k++){Application.DoEvents();System.Threading.Thread.Sleep(14);}
        using(var bitmap=new Bitmap(d.Width,d.Height)){
            d.DrawToBitmap(bitmap,d.ClientRectangle);
            bitmap.Save("obj\\"+name+".png");
        }
        foreach(Control child in d.Controls){
            Check(d.ClientRectangle.Contains(child.Bounds),"out of bounds "+child.AccessibleName);
            if(!child.Visible)continue;
            foreach(Control other in d.Controls)
                if(other!=child&&other.Visible)
                    Check(!child.Bounds.IntersectsWith(other.Bounds),"overlap "+child.AccessibleName+" / "+other.AccessibleName);
        }
    }
    [STAThread]static void Main()
    {
        try{Run();}catch(Exception ex){
            for(;ex!=null;ex=ex.InnerException)Console.WriteLine(ex.GetType().Name+" "+ex.Message+" "+ex.StackTrace);
            Environment.ExitCode=1;
        }
    }
    static void Run()
    {
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        var state=new PanelState{Status="",Host=true,HostIP="192.168.1.54",Paired=true,HostName="HOME-001",Latency=-1,Startup=-1,Revision=-1};
        int side=0,delay=35,speed=100,count=0,update=0;
        bool enabled=true;
        Action<int,int,bool,int> apply=delegate(int s,int d,bool en,int p){count++;side=s;delay=d;enabled=en;speed=p;};
        Action pause=delegate{state.Paused=!state.Paused;};
        Action<bool> gaming=delegate(bool g){state.Gaming=g;};
        Action get=delegate{update++;};
        int apps=0,desktops=0;
        Action<bool> pull=delegate(bool desktop){if(desktop)desktops++;else apps++;};
        using(var icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath))
        using(var d=new LayoutDialog(0,35,true,100,()=>state,apply,pause,gaming,get,pull)){
            d.Icon=icon;
            Render(d,"Waiting",1);
            Check(count==0,"opening panel modified settings");
            var app=Member<ActionButton>(d,"pullApp");
            var desktop=Member<ActionButton>(d,"pullDesktop");
            var upgrade=Member<ActionButton>(d,"upgrade");
            Check(!app.Enabled&&!desktop.Enabled&&!upgrade.Visible,"offline actions");
            var map=Member<ScreenMap>(d,"map");
            var pick=Member<DirectionPicker>(d,"picker");
            var time=Member<RangeBar>(d,"dwell");
            var rate=Member<RangeBar>(d,"speed");
            var edge=Member<ToggleSwitch>(d,"crossing");
            var game=Member<ToggleSwitch>(d,"lockGame");
            var stop=Member<ActionButton>(d,"pause");
            Input(map,"OnMouseDown",new MouseEventArgs(MouseButtons.Left,1,100,95,0));
            Input(map,"OnMouseMove",new MouseEventArgs(MouseButtons.Left,1,300,100,0));
            Input(map,"OnMouseUp",new MouseEventArgs(MouseButtons.Left,1,300,100,0));
            Check(count==1&&side==1,"drag did not change side");
            Input(pick,"OnKeyDown",new KeyEventArgs(Keys.Up));
            Check(side==2,"keyboard placement");
            Render(d,"Vertical",1.25f);
            Input(pick,"OnMouseDown",new MouseEventArgs(MouseButtons.Left,1,5,5,0));
            Check(side==0,"click placement");
            Input(time,"OnKeyDown",new KeyEventArgs(Keys.End));
            Input(rate,"OnKeyDown",new KeyEventArgs(Keys.Home));
            Check(delay==600&&speed==50,"slider ends");
            foreach(Control c in d.Controls)if(c.Text=="恢复默认")((Button)c).PerformClick();
            Check(delay==35&&speed==100,"reset");
            edge.Checked=false;Check(!enabled&&!time.Enabled,"edge disable");
            edge.Checked=true;game.Checked=true;
            Check(!time.Enabled&&!edge.Enabled&&state.Gaming,"game lock");
            game.Checked=false;
            count=0;
            Input(rate,"OnMouseDown",new MouseEventArgs(MouseButtons.Left,1,55,12,0));
            Input(rate,"OnMouseMove",new MouseEventArgs(MouseButtons.Left,1,110,12,0));
            Check(count==0,"settings written while sliding");
            Input(rate,"OnMouseUp",new MouseEventArgs(MouseButtons.Left,1,200,12,0));
            Check(count==1&&speed>100,"slider did not commit on release");
            stop.PerformClick();Check(state.Paused&&stop.ResumeMode,"pause");
            Render(d,"Paused",1);
            stop.PerformClick();Check(!state.Paused,"resume");
            Member<ActionButton>(d,"download").PerformClick();Check(update==1,"download callback");
            state.Online=true;state.Revision=3;state.Startup=1;state.Latency=3;
            state.GuestIP="192.168.1.56";state.GuestName="STUDY-002";state.Active=true;
            d.RefreshState(false);Render(d,"Upgrade",1);
            Check(!app.Visible&&!desktop.Visible&&upgrade.Visible&&upgrade.Enabled,"revision 3 needs upgrade");
            Check(!Member<ActionButton>(d,"download").Visible,"duplicate upgrade action");
            upgrade.PerformClick();Check(update==2&&apps==0&&desktops==0,"upgrade must only open download");
            state.Revision=4;rate.Value=100;time.Value=10;state.Active=false;d.RefreshState(false);
            Check(app.Enabled&&desktop.Enabled&&state.PullHint.Contains("更新副机"),"v4 view supported pending upgrade");
            state.Revision=5;state.Latency=5;d.RefreshState(false);Render(d,"Active",1.5f);
            Check(app.Visible&&desktop.Visible&&app.Enabled&&desktop.Enabled&&!upgrade.Visible,"ready actions");
            Check(apps==0&&desktops==0,"refresh must not initiate viewing");
            app.PerformClick();Check(apps==1&&desktops==0,"app callback");
            desktop.PerformClick();Check(apps==1&&desktops==1,"desktop callback");
            state.Gaming=true;app.PerformClick();
            Check(!app.Enabled&&!desktop.Enabled&&apps==1&&state.PullHint.Contains("游戏锁定"),"stale click during game lock");
            Render(d,"GameLock",1);
            state.Gaming=false;state.Locked=true;d.RefreshState(false);
            Check(!app.Enabled&&!desktop.Enabled,"session locked");
            state.Locked=false;state.Checking=true;d.RefreshState(false);
            Check(!app.Enabled&&!desktop.Enabled,"pending handshake");
            state.Checking=false;state.Paired=false;d.RefreshState(false);
            Check(!app.Enabled&&!desktop.Enabled,"unpaired peer");
            state.Paired=true;state.Paused=true;d.RefreshState(false);
            Check(!app.Enabled&&!desktop.Enabled,"paused host");
            state.Paused=false;state.Revision=-1;d.RefreshState(false);
            Check(!app.Enabled&&!desktop.Enabled&&!upgrade.Visible,"unknown revision");
            state.Revision=5;d.RefreshState(false);
            Check(app.Enabled&&desktop.Enabled,"newer guest");
            var details=Member<ActionButton>(d,"details");
            details.PerformClick();Render(d,"Details",1);
            details.PerformClick();state.Revision=0;d.RefreshState(false);
            Check(state.Legacy&&upgrade.Visible,"legacy peer");
            Render(d,"Earlier",1);
            Console.WriteLine("PASS drag, click, keyboard, saved defaults, game lock, pause/resume, update callback and status changes");
        }
        state.Host=false;state.Side=3;state.Active=false;
        using(var icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath))
        using(var d=new LayoutDialog(0,35,true,100,()=>state,apply,pause,gaming,get,pull)){
            d.Icon=icon;
            Check(Member<DirectionPicker>(d,"picker")==null&&Member<ScreenMap>(d,"map").Side==3,"read-only guest");
            Check(Member<ActionButton>(d,"pullApp")==null&&Member<ActionButton>(d,"pullDesktop")==null&&
                Member<ActionButton>(d,"upgrade")==null,"guest must not create viewer actions");
            Render(d,"Guest",1);
            Check(apps==1&&desktops==1,"unexpected live view request");
        }
        using(var d=new PairDialog(false,"STUDY-001","1234  5678  9012"))Render(d,"Pairing",1);
        Lang.Set(true,false);
        try{
            state.Host=true;state.Side=0;state.Online=true;state.Revision=5;state.Startup=1;state.Latency=5;state.Active=false;state.Gaming=false;state.Paused=false;state.Locked=false;state.Paired=true;state.Checking=false;
            using(var icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath))
            using(var d=new LayoutDialog(0,10,true,100,()=>state,apply,pause,gaming,get,pull)){
                d.Icon=icon;
                Render(d,"Active_EN",1.5f);
                Check(d.Text.Contains("TwinDesk"),"english title");
                var langBtn=Member<ActionButton>(d,"langBtn");
                Check(langBtn.Text=="中文","english lang button");
                langBtn.PerformClick();
                Application.DoEvents();
                Check(!Lang.English&&langBtn.Text=="EN"&&d.Text.Contains("邻屏"),"live switch back to chinese");
            }
        }finally{Lang.Set(false,false);}
        Console.WriteLine("PASS host / guest / pairing / bilingual rendered at multiple scales");
    }
}
