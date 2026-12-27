using System;
using System.Drawing;
using System.Windows.Forms;

namespace TwinDesk
{
    internal struct PanelState
    {
        public bool Host,Paired,Online,Active,Paused,Locked,Gaming,Checking;
        public string HostName,HostIP,GuestName,GuestIP,Status;
        public int Revision,Startup,Latency,Side;
        public bool Legacy {get{return Online&&Host&&Revision>=0&&Revision<3;}}
        bool Verified {get{return Host&&Paired&&Online&&!Checking&&!Paused&&!Locked;}}
        public bool CanPull {get{return Verified&&!Gaming&&Revision>=4;}}
        public bool NeedsViewerUpdate {get{return Verified&&!Gaming&&Revision>=0&&Revision<4;}}
        public string PullHint {
            get{
                if(Locked)return "请先解锁 Windows，再查看副机。";
                if(Paused)return "请先恢复连接，再查看副机。";
                if(Gaming)return "游戏锁定已开启。关闭游戏锁定后即可查看副机。";
                if(!Paired)return "请先连接副机并在两台电脑上确认配对码。";
                if(!Online)return "副机上线后，可在主机窗口里查看和操作副机。";
                if(Checking||Revision<0)return "正在确认副机是否支持应用和桌面共享…";
                if(NeedsViewerUpdate)return "更新副机后，就能在主机上查看和操作副机应用或桌面。";
                if(Revision==4)return "更新副机，可启用原始分辨率和免重复确认的拖回操作。";
                return "拖动标题栏或按 F10 拉回应用，拖向副机边缘可送回。";
            }
        }
        public string Badge {
            get{
                if(Locked)return "等待解锁";
                if(Paused)return "已暂停";
                if(Checking)return "确认连接中";
                if(Online)return "已连接";
                if(!Paired)return "等待配对";
                if(string.IsNullOrEmpty(Host?HostIP:GuestIP))return "等待联网";
                return Host?"等待副机":"等待主机";
            }
        }
        public string Heading {
            get{
                if(Locked)return "设备已锁定";
                if(Paused)return "已暂停键鼠共享";
                if(Checking)return "正在确认屏幕信息";
                if(!Online){
                    if(!Paired)return Host?"连接你的第一台副机":"等待主机允许配对";
                    if(string.IsNullOrEmpty(Host?HostIP:GuestIP))return "尚未接入局域网";
                    if(Status!=null&&(Status.Contains("重试")||Status.Contains("未通过")))return Status;
                    return Host?"等待已配对的副机上线":"等待已配对的主机上线";
                }
                if(Gaming)return "游戏锁定已开启";
                return Active?"正在控制副机":"键鼠在主机";
            }
        }
        public string Detail {
            get{
                if(Locked)return "解锁 Windows 后会自动恢复连接。";
                if(Paused)return "点击右上角的「恢复连接」即可继续使用。";
                if(Checking)return "确认完成后，即可使用同一套键鼠。";
                if(!Online){
                    if(string.IsNullOrEmpty(Host?HostIP:GuestIP))return "请检查网线或 Wi-Fi 连接。";
                    if(!Paired)return Host?"在副机打开下载地址，再核对两台电脑上的配对码。":"请核对两台电脑上的配对码，只允许自己的主机。";
                    return Host?"副机登录 Windows、解锁并运行邻屏后会自动连接。":"两台电脑接入同一局域网后，在主机打开邻屏即可。";
                }
                if(Gaming)return "已阻止穿屏，关闭游戏锁定即可恢复。";
                if(Legacy)return "副机版本较旧，更新后可显示辅助指针和登录启动状态。";
                return (Host&&Latency>=0?"最近往返 "+Latency+" ms    ·    ":"")+
                    (Startup==1?"副机已开启登录启动":Startup==0?"副机未开启登录启动":"副机登录启动状态未知");
            }
        }
    }

    internal sealed class LayoutDialog : Sheet
    {
        readonly Func<PanelState> inspect;
        readonly Action<int,int,bool,int> apply;
        readonly Timer refresh=new Timer{Interval=900};
        readonly ScreenMap map;
        readonly DirectionPicker picker;
        readonly RangeBar dwell,speed;
        readonly ToggleSwitch crossing,lockGame;
        readonly ActionButton pause,details,download;
        readonly ActionButton pullApp,pullDesktop,upgrade;
        const int ViewerRow=92;
        readonly int extra;
        readonly ToolTip tips=new ToolTip{InitialDelay=450,ReshowDelay=100,AutoPopDelay=8000};
        PanelState view;
        bool syncing,expanded;
        int savedSide,savedDelay,savedSpeed;
        bool savedEnabled;
        public LayoutDialog(int side,int delay,bool enabled,int sensitivity,Func<PanelState> status,
            Action<int,int,bool,int> set,Action togglePause,Action<bool> game,Action update,Action<bool> pull=null)
            :this(side,delay,enabled,sensitivity,status,set,togglePause,game,update,pull,status()) {}
        LayoutDialog(int side,int delay,bool enabled,int sensitivity,Func<PanelState> status,
            Action<int,int,bool,int> set,Action togglePause,Action<bool> game,Action update,Action<bool> pull,PanelState initial)
            :base("邻屏 · 双机面板",820,552+(initial.Host&&pull!=null?ViewerRow:0))
        {
            inspect=status;apply=set;view=initial;
            extra=initial.Host&&pull!=null?ViewerRow:0;
            savedSide=side;savedDelay=delay;savedSpeed=sensitivity;savedEnabled=enabled;
            bool host=view.Host;
            pause=Put(new ActionButton("暂停连接",ActionButton.Style.Transport,delegate{togglePause();RefreshState(true);})
                {BackColor=Art.Sheet},634,20,101,36);
            var close=Put(new ActionButton("收起面板",ActionButton.Style.Close,Close){BackColor=Art.Sheet},761,20,36,36);
            close.TabStop=false;tips.SetToolTip(close,"收起到系统托盘，保持当前连接  (Esc)");
            map=Put(new ScreenMap{Side=side,Guest=!host},44,124,408,206);
            if(host){
                picker=Put(new DirectionPicker(),132,349,320,38);
                picker.Choose=map.Choose=delegate(int next){
                    if(next<0||next>3||map.Side==next)return;
                    SetSide(next);Save();
                };
                tips.SetToolTip(picker,"选择副机相对主机的位置，或使用键盘方向键");
                var reset=Put(new ActionButton("恢复默认",ActionButton.Style.Plain,delegate{
                    dwell.Value=35;speed.Value=100;Save();
                }),706,90,75,30);
                tips.SetToolTip(reset,"停留时间恢复为 35 毫秒，指针速度恢复为 100%");
                crossing=Put(new ToggleSwitch("边缘穿屏",enabled),728,137,50,32);
                tips.SetToolTip(crossing,"关闭后仍可从托盘菜单手动切到副机");
                lockGame=Put(new ToggleSwitch("游戏锁定",view.Gaming),728,186,50,32);
                tips.SetToolTip(lockGame,"阻止自动和手动穿屏，直到关闭锁定或退出邻屏");
                dwell=Put(new RangeBar("边缘停留时间（毫秒）",0,600,5,delay),499,272,286,30);
                speed=Put(new RangeBar("副机指针速度（百分比）",50,200,1,sensitivity),499,352,286,30);
                tips.SetToolTip(dwell,"从立即穿屏到停留 600 毫秒，时间越长越不易误触");
                tips.SetToolTip(speed,"在 50% 到 200% 之间调整副机指针速度");
                dwell.Preview=speed.Preview=delegate{Invalidate();};
                dwell.Commit=speed.Commit=Save;
                crossing.CheckedChanged+=delegate{EnabledState();Save();};
                lockGame.CheckedChanged+=delegate{
                    if(!syncing){game(lockGame.Checked);RefreshState(true);}
                };
                if(pull!=null){
                    pullApp=Put(new PullButton("拉回应用",true,delegate{Request(pull,false);}),530,442,119,40);
                    pullDesktop=Put(new PullButton("查看桌面",false,delegate{Request(pull,true);}),658,442,120,40);
                    tips.SetToolTip(pullApp,"应用继续在副机运行。可切到 1:1 查看细节，按 F12 送回。");
                    tips.SetToolTip(pullDesktop,"查看和操作副机桌面。按 F12 或关闭窗口即可结束。");
                    upgrade=Put(new ActionButton("更新副机",ActionButton.Style.Primary,update),646,442,132,40);
                    tips.SetToolTip(upgrade,"打开下载地址，在副机上运行新版，保留当前配对。");
                }
                download=Put(new ActionButton("更新副机",ActionButton.Style.Light,update),572,449+extra,100,36);
            }
            details=Put(new ActionButton("连接详情",ActionButton.Style.Details,delegate{
                expanded=!expanded;RefreshState(true);
            }),680,449+extra,98,36);
            SetSide(side);RefreshState(true);
            refresh.Tick+=delegate{RefreshState(false);};
            Shown+=delegate{refresh.Start();};
            FormClosed+=delegate{refresh.Stop();};
        }
        // Recheck trust and lock state at the click, independently of the panel timer.
        void Request(Action<bool> pull,bool desktop)
        {
            RefreshState(true);
            if(view.CanPull)pull(desktop);
        }
        sealed class PullButton : ActionButton
        {
            public PullButton(string label,bool primary,Action action)
                :base(label,primary?Style.Primary:Style.Light,action) {}
            protected override void OnPaint(PaintEventArgs e)
            {
                if(Enabled){base.OnPaint(e);return;}
                float f=((Sheet)Parent).ScaleFactor;
                var g=Art.Canvas(e.Graphics,f);
                float w=Width/f,h=Height/f;
                g.Clear(Color.White);
                Art.Box(g,Art.Field,1,1,w-2,h-2,10);
                Art.Text(g,Text,0,0,w,h,14,Art.Muted,false,1);
            }
        }
        void SetSide(int next)
        {
            map.Side=next;map.AccessibleName="副机位于主机"+Settings.Sides[next];map.Invalidate();
            if(picker!=null){
                picker.Side=next;picker.AccessibleName=map.AccessibleName+"，按方向键调整位置";picker.Invalidate();
            }
            Invalidate();
        }
        void EnabledState()
        {
            if(!view.Host)return;
            crossing.Enabled=!view.Gaming;dwell.Enabled=crossing.Checked&&!view.Gaming;
            Invalidate();
        }
        void Save()
        {
            if(!view.Host||syncing||Disposing||IsDisposed)return;
            if(savedSide==map.Side&&savedDelay==dwell.Value&&savedSpeed==speed.Value&&savedEnabled==crossing.Checked)return;
            try{
                apply(map.Side,dwell.Value,crossing.Checked,speed.Value);
                savedSide=map.Side;savedDelay=dwell.Value;savedSpeed=speed.Value;savedEnabled=crossing.Checked;
            }catch(Exception ex){
                syncing=true;
                try{SetSide(savedSide);dwell.Value=savedDelay;speed.Value=savedSpeed;crossing.Checked=savedEnabled;}
                finally{syncing=false;}
                MessageBox.Show(this,"未保存本次调整。\n"+ex.Message,"邻屏",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }
        }
        internal void RefreshState(bool force)
        {
            if(IsDisposed||Disposing)return;
            var current=inspect();
            if(!force&&current.Equals(view))return;
            view=current;
            syncing=true;
            try{
                map.Online=view.Online&&!view.Checking;map.OnGuest=view.Active;
                if(!view.Host&&view.Online)SetSide(view.Side);
                if(view.Host){
                    lockGame.Checked=view.Gaming;
                    EnabledState();
                    download.Text=download.AccessibleName=view.Paired?"更新副机":"连接副机";
                    bool needsUpdate=upgrade!=null&&view.NeedsViewerUpdate;
                    if(pullApp!=null){
                        pullApp.Visible=pullDesktop.Visible=!needsUpdate;
                        pullApp.Enabled=pullDesktop.Enabled=view.CanPull;
                        upgrade.Visible=needsUpdate;
                        pullApp.AccessibleDescription=pullDesktop.AccessibleDescription=view.PullHint;
                    }
                    download.Visible=!expanded&&!needsUpdate;
                    download.Enabled=!view.Paused&&!view.Locked;
                }
                pause.Text=pause.AccessibleName=view.Paused?"恢复连接":"暂停连接";
                pause.ResumeMode=view.Paused;
                details.Text=details.AccessibleName=expanded?"收起详情":"连接详情";
                details.ResumeMode=expanded;
                AccessibleDescription=view.Badge+"，"+view.Heading+"。"+view.Detail+(extra>0?" "+view.PullHint:"");
                Invalidate(true);
            }finally{syncing=false;}
        }
        void Header(Graphics g)
        {
            Art.Logo(g,Icon,26,20,36);
            Art.Text(g,"邻屏",70,14,62,46,22,Art.Ink,true);
            bool ok=view.Online&&!view.Checking;
            var c=ok?Art.Rgb(0x087944):view.Paused?Art.Muted:Art.Rgb(0x995607);
            float w=39+13*view.Badge.Length;
            Art.Box(g,ok?Art.Rgb(0xe0f4e8):view.Paused?Art.Field:Art.Rgb(0xffefd7),135,24,w,28,14);
            Art.Box(g,ok?Art.Rgb(0x23b45e):view.Paused?Art.Muted:Art.Rgb(0xee950f),147,34,8,8,4);
            Art.Text(g,view.Badge,160,24,w-26,28,13,c);
            Art.Stroke(g,Art.Rgb(0xd8d8de),1,748,29,748,47);
        }
        void ControlsCard(Graphics g)
        {
            Art.Card(g,488,76,308,332);
            Art.Text(g,view.Host?"键鼠控制":"这台副机",508,88,175,35,17,Art.Ink,true);
            if(!view.Host){
                string[] labels={"登录后启动","指针辅助","屏幕排列"};
                string[] values={view.Startup==1?"已开启":view.Startup==0?"未开启":"未知","已开启","跟随主机"};
                for(int i=0;i<3;i++){
                    int y=133+i*57;
                    Art.Text(g,labels[i],508,y,164,46,15,Art.Ink);
                    Art.Text(g,values[i],654,y,122,46,14,Art.Muted,false,2);
                    Art.Stroke(g,Art.Line,1,510,y+52,774,y+52);
                }
                Art.Text(g,"可在托盘菜单更改登录启动设置，",508,321,274,25,13,Art.Muted);
                Art.Text(g,"也可以随时暂停连接。",508,346,274,25,13,Art.Muted);
                return;
            }
            Art.Text(g,"边缘穿屏",508,132,192,40,15,view.Gaming?Art.Muted:Art.Ink);
            Art.Text(g,"游戏锁定",508,182,192,40,15,Art.Ink);
            Art.Stroke(g,Art.Line,1,510,177,774,177);
            Art.Stroke(g,Art.Line,1,510,231,774,231);
            Art.Text(g,"边缘停留时间",508,242,158,30,14,dwell.Enabled?Art.Ink:Art.Muted);
            Art.Text(g,dwell.Value==0?"立即":dwell.Value+" 毫秒",653,242,123,30,14,dwell.Enabled?Art.Blue:Art.Muted,false,2);
            Art.Text(g,"副机指针速度",508,322,170,30,14,Art.Ink);
            Art.Text(g,speed.Value+"%",658,322,118,30,15,Art.Blue,true,2,true);
        }
        void ViewerCard(Graphics g)
        {
            Art.Card(g,24,424,772,76);
            Art.Box(g,Art.Rgb(0xecf4ff),46,440,44,44,13);
            Art.Outline(g,Art.Blue,1.7f,56,453,18,13,3);
            Art.Box(g,Art.Rgb(0xecf4ff),62,457,20,16,4);
            Art.Outline(g,Art.Blue,1.7f,63,459,17,12,3);
            Art.Text(g,"在主机上操作副机",104,434,410,29,15,Art.Ink,true);
            Art.Text(g,view.PullHint,104,461,416,27,13,view.NeedsViewerUpdate?Art.Blue:Art.Muted);
        }
        void ConnectionCard(Graphics g)
        {
            Art.Card(g,24,424,772,86);
            if(expanded){
                for(int i=0;i<2;i++){
                    int x=44+310*i;
                    string name=i==0?view.HostName:view.GuestName,ip=i==0?view.HostIP:view.GuestIP;
                    Art.Text(g,(i==0?"主机":"副机")+"    "+(string.IsNullOrEmpty(name)?"等待连接":name),x,437,293,30,14,Art.Ink,true);
                    Art.Text(g,string.IsNullOrEmpty(ip)?"尚无可用地址":ip,x,465,281,27,14,Art.Muted);
                }
                return;
            }
            Color c=view.Online?Art.Rgb(0x0a9656):Art.Blue;
            Art.Box(g,view.Online?Art.Rgb(0xe5f7ec):Art.Rgb(0xecf4ff),46,445,44,44,22);
            Art.Link(g,68,467,c,view.Online);
            Art.Text(g,view.Heading,104,438,456,30,15,Art.Ink,true);
            Art.Text(g,view.Detail,104,466,459,26,13,Art.Muted);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g=Art.Canvas(e.Graphics,ScaleFactor);
            Header(g);
            Art.Card(g,24,76,448,332);
            Art.Text(g,"屏幕排列",44,88,172,35,17,Art.Ink,true);
            Art.Text(g,view.Host?"拖动副机调整位置":view.Online?"已与主机同步":"示意图，等待主机同步",233,89,219,34,13,Art.Muted,false,2);
            if(view.Host)Art.Text(g,"副机位置",44,349,82,38,14,Art.Ink);
            else Art.Text(g,"在主机面板中调整副机位置",44,349,408,38,14,Art.Muted,false,1);
            ControlsCard(g);
            if(extra>0)ViewerCard(g);
            var saved=g.Save();
            g.TranslateTransform(0,extra);
            ConnectionCard(g);
            string[] edge={"左","右","上","下"};
            string note=view.Host?view.Gaming?"游戏锁定期间，键鼠只在主机上使用":
                !crossing.Checked?"边缘穿屏已关闭，可从托盘菜单手动切换":
                "从主机"+edge[map.Side]+"边缘移入副机，从副机"+edge[map.Side^1]+"边缘返回":
                "主机可在窗口中查看副机应用或桌面，暂停连接即可停止共享";
            Art.Text(g,note,27,514,560,32,12.5f,Art.Muted);
            Art.Box(g,Color.White,684,520,38,21,5);
            Art.Outline(g,Art.Rgb(0xd9dbe0),1,684,520,38,21,5);
            Art.Text(g,"F12",684,520,38,21,12,Art.Muted,true,1,true);
            Art.Text(g,"返回主机",726,514,66,32,12.5f,Art.Muted,false,2);
            g.Restore(saved);
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing){refresh.Dispose();tips.Dispose();}
            base.Dispose(disposing);
        }
    }
}
