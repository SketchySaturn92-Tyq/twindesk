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
                if(Locked)return Lang.T("请先解锁 Windows，再查看副机。","Unlock Windows first to view the guest PC.");
                if(Paused)return Lang.T("请先恢复连接，再查看副机。","Resume connection first to view the guest PC.");
                if(Gaming)return Lang.T("游戏锁定已开启。关闭游戏锁定后即可查看副机。","Game Lock is on. Turn it off to view the guest PC.");
                if(!Paired)return Lang.T("请先连接副机并在两台电脑上确认配对码。","Connect a guest PC and confirm the pairing code on both sides.");
                if(!Online)return Lang.T("副机上线后，可在主机窗口里查看和操作副机。","Once the guest is online, you can view and control it here.");
                if(Checking||Revision<0)return Lang.T("正在确认副机是否支持应用和桌面共享…","Checking if the guest supports app and desktop sharing…");
                if(NeedsViewerUpdate)return Lang.T("更新副机后，就能在主机上查看和操作副机应用或桌面。","Update the guest to view and control guest apps or desktop here.");
                if(Revision==4)return Lang.T("更新副机，可启用原始分辨率和免重复确认的拖回操作。","Update the guest for native resolution and one-time pull permissions.");
                return Lang.T("拖动标题栏或按 F10 拉回应用，拖向副机边缘可送回。","Drag a title bar or press F10 to pull an app; drag back to return.");
            }
        }
        public string Badge {
            get{
                if(Locked)return Lang.T("等待解锁","Locked");
                if(Paused)return Lang.T("已暂停","Paused");
                if(Checking)return Lang.T("确认连接中","Verifying");
                if(Online)return Lang.T("已连接","Connected");
                if(!Paired)return Lang.T("等待配对","Pairing");
                if(string.IsNullOrEmpty(Host?HostIP:GuestIP))return Lang.T("等待联网","No Network");
                return Host?Lang.T("等待副机","Waiting Guest"):Lang.T("等待主机","Waiting Host");
            }
        }
        public string Heading {
            get{
                if(Locked)return Lang.T("设备已锁定","Device Locked");
                if(Paused)return Lang.T("已暂停键鼠共享","Sharing Paused");
                if(Checking)return Lang.T("正在确认屏幕信息","Syncing Display Info");
                if(!Online){
                    if(!Paired)return Host?Lang.T("连接你的第一台副机","Connect Your First Guest PC"):Lang.T("等待主机允许配对","Waiting for Host Pairing");
                    if(string.IsNullOrEmpty(Host?HostIP:GuestIP))return Lang.T("尚未接入局域网","Not Connected to LAN");
                    if(Status!=null&&(Status.Contains("重试")||Status.Contains("未通过")||Status.Contains("retrying")||Status.Contains("failed")))return Status;
                    return Host?Lang.T("等待已配对的副机上线","Waiting for Paired Guest"):Lang.T("等待已配对的主机上线","Waiting for Paired Host");
                }
                if(Gaming)return Lang.T("游戏锁定已开启","Game Lock Enabled");
                return Active?Lang.T("正在控制副机","Controlling Guest"):Lang.T("键鼠在主机","Control on Host");
            }
        }
        public string Detail {
            get{
                if(Locked)return Lang.T("解锁 Windows 后会自动恢复连接。","Connection will resume automatically after unlocking Windows.");
                if(Paused)return Lang.T("点击右上角的「恢复连接」即可继续使用。","Click \"Resume\" in the top-right corner to continue.");
                if(Checking)return Lang.T("确认完成后，即可使用同一套键鼠。","Ready to share keyboard and mouse once synced.");
                if(!Online){
                    if(string.IsNullOrEmpty(Host?HostIP:GuestIP))return Lang.T("请检查网线或 Wi-Fi 连接。","Please check your Ethernet or Wi-Fi connection.");
                    if(!Paired)return Host?Lang.T("在副机打开下载地址，再核对两台电脑上的配对码。","Open the download URL on the guest, then verify codes on both PCs."):Lang.T("请核对两台电脑上的配对码，只允许自己的主机。","Verify the pairing code on both PCs and only allow your own host.");
                    return Host?Lang.T("副机登录 Windows、解锁并运行邻屏后会自动连接。","Auto-connects when the guest is unlocked and running TwinDesk."):Lang.T("两台电脑接入同一局域网后，在主机打开邻屏即可。","Connect both PCs to the same LAN and open TwinDesk on the host.");
                }
                if(Gaming)return Lang.T("已阻止穿屏，关闭游戏锁定即可恢复。","Edge crossing is blocked; turn off Game Lock to resume.");
                if(Legacy)return Lang.T("副机版本较旧，更新后可显示辅助指针和登录启动状态。","Guest is outdated; update for pointer marker and startup status.");
                return (Host&&Latency>=0?Lang.T("最近往返 ","RTT ")+Latency+" ms    ·    ":"")+
                    (Startup==1?Lang.T("副机已开启登录启动","Guest auto-starts at sign-in"):Startup==0?Lang.T("副机未开启登录启动","Guest auto-start off"):Lang.T("副机登录启动状态未知","Guest startup status unknown"));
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
        readonly ActionButton pause,details,download,langBtn,closeBtn,resetBtn;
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
            :base(Lang.T("邻屏 · 双机面板","TwinDesk · Control Panel"),820,552+(initial.Host&&pull!=null?ViewerRow:0))
        {
            inspect=status;apply=set;view=initial;
            extra=initial.Host&&pull!=null?ViewerRow:0;
            savedSide=side;savedDelay=delay;savedSpeed=sensitivity;savedEnabled=enabled;
            bool host=view.Host;
            langBtn=Put(new ActionButton(Lang.T("EN","中文"),ActionButton.Style.Light,delegate{Lang.Set(!Lang.English);})
                {BackColor=Art.Sheet},568,20,56,36);
            pause=Put(new ActionButton(Lang.T("暂停连接","Pause"),ActionButton.Style.Transport,delegate{togglePause();RefreshState(true);})
                {BackColor=Art.Sheet},634,20,101,36);
            closeBtn=Put(new ActionButton(Lang.T("收起面板","Hide Panel"),ActionButton.Style.Close,Close){BackColor=Art.Sheet},761,20,36,36);
            closeBtn.TabStop=false;
            map=Put(new ScreenMap{Side=side,Guest=!host},44,124,408,206);
            if(host){
                picker=Put(new DirectionPicker(),132,349,320,38);
                picker.Choose=map.Choose=delegate(int next){
                    if(next<0||next>3||map.Side==next)return;
                    SetSide(next);Save();
                };
                resetBtn=Put(new ActionButton(Lang.T("恢复默认","Reset"),ActionButton.Style.Plain,delegate{
                    dwell.Value=35;speed.Value=100;Save();
                }),706,90,75,30);
                crossing=Put(new ToggleSwitch(Lang.T("边缘穿屏","Edge Crossing"),enabled),728,137,50,32);
                lockGame=Put(new ToggleSwitch(Lang.T("游戏锁定","Game Lock"),view.Gaming),728,186,50,32);
                dwell=Put(new RangeBar(Lang.T("边缘停留时间（毫秒）","Edge Dwell Time (ms)"),0,600,5,delay),499,272,286,30);
                speed=Put(new RangeBar(Lang.T("副机指针速度（百分比）","Guest Pointer Speed (%)"),50,200,1,sensitivity),499,352,286,30);
                dwell.Preview=speed.Preview=delegate{Invalidate();};
                dwell.Commit=speed.Commit=Save;
                crossing.CheckedChanged+=delegate{EnabledState();Save();};
                lockGame.CheckedChanged+=delegate{
                    if(!syncing){game(lockGame.Checked);RefreshState(true);}
                };
                if(pull!=null){
                    pullApp=Put(new PullButton(Lang.T("拉回应用","Pull App"),true,delegate{Request(pull,false);}),530,442,119,40);
                    pullDesktop=Put(new PullButton(Lang.T("查看桌面","View Desktop"),false,delegate{Request(pull,true);}),658,442,120,40);
                    upgrade=Put(new ActionButton(Lang.T("更新副机","Update Guest"),ActionButton.Style.Primary,update),646,442,132,40);
                }
                download=Put(new ActionButton(Lang.T("更新副机","Update"),ActionButton.Style.Light,update),572,449+extra,100,36);
            }
            details=Put(new ActionButton(Lang.T("连接详情","Details"),ActionButton.Style.Details,delegate{
                expanded=!expanded;RefreshState(true);
            }),680,449+extra,98,36);
            ApplyLanguage();
            SetSide(side);RefreshState(true);
            Lang.Changed+=OnLanguageChanged;
            refresh.Tick+=delegate{RefreshState(false);};
            Shown+=delegate{refresh.Start();};
            FormClosed+=delegate{refresh.Stop();Lang.Changed-=OnLanguageChanged;};
        }
        void OnLanguageChanged()
        {
            if(IsDisposed||Disposing)return;
            if(InvokeRequired){try{BeginInvoke(new Action(OnLanguageChanged));}catch{}return;}
            ApplyLanguage();
            SetSide(map.Side);
            RefreshState(true);
        }
        void ApplyLanguage()
        {
            Text=Lang.T("邻屏 · 双机面板","TwinDesk · Control Panel");
            langBtn.Text=langBtn.AccessibleName=Lang.T("EN","中文");
            tips.SetToolTip(langBtn,Lang.T("Switch interface to English","切换界面为中文"));
            closeBtn.Text=closeBtn.AccessibleName=Lang.T("收起面板","Hide Panel");
            tips.SetToolTip(closeBtn,Lang.T("收起到系统托盘，保持当前连接  (Esc)","Hide to system tray and keep connection  (Esc)"));
            if(view.Host){
                tips.SetToolTip(picker,Lang.T("选择副机相对主机的位置，或使用键盘方向键","Choose guest position relative to host, or use arrow keys"));
                resetBtn.Text=resetBtn.AccessibleName=Lang.T("恢复默认","Reset");
                tips.SetToolTip(resetBtn,Lang.T("停留时间恢复为 35 毫秒，指针速度恢复为 100%","Reset dwell time to 35 ms and pointer speed to 100%"));
                crossing.AccessibleName=Lang.T("边缘穿屏","Edge Crossing");
                tips.SetToolTip(crossing,Lang.T("关闭后仍可从托盘菜单手动切到副机","When off, you can still switch manually from the tray menu"));
                lockGame.AccessibleName=Lang.T("游戏锁定","Game Lock");
                tips.SetToolTip(lockGame,Lang.T("阻止自动和手动穿屏，直到关闭锁定或退出邻屏","Blocks automatic and manual crossing until turned off"));
                dwell.AccessibleName=Lang.T("边缘停留时间（毫秒）","Edge Dwell Time (ms)");
                speed.AccessibleName=Lang.T("副机指针速度（百分比）","Guest Pointer Speed (%)");
                tips.SetToolTip(dwell,Lang.T("从立即穿屏到停留 600 毫秒，时间越长越不易误触","From instant to 600 ms dwell; longer reduces accidental crossing"));
                tips.SetToolTip(speed,Lang.T("在 50% 到 200% 之间调整副机指针速度","Adjust guest pointer speed between 50% and 200%"));
                if(pullApp!=null){
                    pullApp.Text=pullApp.AccessibleName=Lang.T("拉回应用","Pull App");
                    pullDesktop.Text=pullDesktop.AccessibleName=Lang.T("查看桌面","View Desktop");
                    upgrade.Text=upgrade.AccessibleName=Lang.T("更新副机","Update Guest");
                    tips.SetToolTip(pullApp,Lang.T("应用继续在副机运行。可切到 1:1 查看细节，按 F12 送回。","App keeps running on guest. Use 1:1 for native pixels; press F12 to return."));
                    tips.SetToolTip(pullDesktop,Lang.T("查看和操作副机桌面。按 F12 或关闭窗口即可结束。","View and control guest desktop. Press F12 or close window to stop."));
                    tips.SetToolTip(upgrade,Lang.T("打开下载地址，在副机上运行新版，保留当前配对。","Open download URL to update guest while keeping current pairing."));
                }
            }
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
            map.Side=next;map.AccessibleName=Lang.T("副机位于主机"+Settings.Sides[next],"Guest on "+Settings.Sides[next]+" of host");map.Invalidate();
            if(picker!=null){
                picker.Side=next;picker.AccessibleName=map.AccessibleName+Lang.T("，按方向键调整位置",", use arrow keys to move");picker.Invalidate();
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
                MessageBox.Show(this,Lang.T("未保存本次调整。\n","Could not save changes.\n")+ex.Message,Lang.T("邻屏","TwinDesk"),MessageBoxButtons.OK,MessageBoxIcon.Warning);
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
                    download.Text=download.AccessibleName=view.Paired?Lang.T("更新副机","Update"):Lang.T("连接副机","Connect");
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
                pause.Text=pause.AccessibleName=view.Paused?Lang.T("恢复连接","Resume"):Lang.T("暂停连接","Pause");
                pause.ResumeMode=view.Paused;
                details.Text=details.AccessibleName=expanded?Lang.T("收起详情","Hide"):Lang.T("连接详情","Details");
                details.ResumeMode=expanded;
                AccessibleDescription=view.Badge+", "+view.Heading+". "+view.Detail+(extra>0?" "+view.PullHint:"");
                Invalidate(true);
            }finally{syncing=false;}
        }
        void Header(Graphics g)
        {
            Art.Logo(g,Icon,26,20,36);
            Art.Text(g,Lang.T("邻屏","TwinDesk"),70,14,Lang.English?118:62,46,22,Art.Ink,true);
            bool ok=view.Online&&!view.Checking;
            var c=ok?Art.Rgb(0x087944):view.Paused?Art.Muted:Art.Rgb(0x995607);
            float bx=Lang.English?192:135;
            float w=Lang.English?36+7.5f*view.Badge.Length:39+13*view.Badge.Length;
            Art.Box(g,ok?Art.Rgb(0xe0f4e8):view.Paused?Art.Field:Art.Rgb(0xffefd7),bx,24,w,28,14);
            Art.Box(g,ok?Art.Rgb(0x23b45e):view.Paused?Art.Muted:Art.Rgb(0xee950f),bx+12,34,8,8,4);
            Art.Text(g,view.Badge,bx+25,24,w-26,28,13,c);
            Art.Stroke(g,Art.Rgb(0xd8d8de),1,748,29,748,47);
        }
        void ControlsCard(Graphics g)
        {
            Art.Card(g,488,76,308,332);
            Art.Text(g,view.Host?Lang.T("键鼠控制","Input Control"):Lang.T("这台副机","This Guest"),508,88,175,35,17,Art.Ink,true);
            if(!view.Host){
                string[] labels={Lang.T("登录后启动","Start at Sign-in"),Lang.T("指针辅助","Pointer Marker"),Lang.T("屏幕排列","Screen Layout")};
                string[] values={view.Startup==1?Lang.T("已开启","On"):view.Startup==0?Lang.T("未开启","Off"):Lang.T("未知","Unknown"),Lang.T("已开启","On"),Lang.T("跟随主机","Follows Host")};
                for(int i=0;i<3;i++){
                    int y=133+i*57;
                    Art.Text(g,labels[i],508,y,164,46,15,Art.Ink);
                    Art.Text(g,values[i],654,y,122,46,14,Art.Muted,false,2);
                    Art.Stroke(g,Art.Line,1,510,y+52,774,y+52);
                }
                Art.Text(g,Lang.T("可在托盘菜单更改登录启动设置，","Change sign-in startup in the tray menu,"),508,321,274,25,13,Art.Muted);
                Art.Text(g,Lang.T("也可以随时暂停连接。","or pause the connection anytime."),508,346,274,25,13,Art.Muted);
                return;
            }
            Art.Text(g,Lang.T("边缘穿屏","Edge Crossing"),508,132,192,40,15,view.Gaming?Art.Muted:Art.Ink);
            Art.Text(g,Lang.T("游戏锁定","Game Lock"),508,182,192,40,15,Art.Ink);
            Art.Stroke(g,Art.Line,1,510,177,774,177);
            Art.Stroke(g,Art.Line,1,510,231,774,231);
            Art.Text(g,Lang.T("边缘停留时间","Edge Dwell"),508,242,158,30,14,dwell.Enabled?Art.Ink:Art.Muted);
            Art.Text(g,dwell.Value==0?Lang.T("立即","Instant"):dwell.Value+Lang.T(" 毫秒"," ms"),653,242,123,30,14,dwell.Enabled?Art.Blue:Art.Muted,false,2);
            Art.Text(g,Lang.T("副机指针速度","Guest Speed"),508,322,170,30,14,Art.Ink);
            Art.Text(g,speed.Value+"%",658,322,118,30,15,Art.Blue,true,2,true);
        }
        void ViewerCard(Graphics g)
        {
            Art.Card(g,24,424,772,76);
            Art.Box(g,Art.Rgb(0xecf4ff),46,440,44,44,13);
            Art.Outline(g,Art.Blue,1.7f,56,453,18,13,3);
            Art.Box(g,Art.Rgb(0xecf4ff),62,457,20,16,4);
            Art.Outline(g,Art.Blue,1.7f,63,459,17,12,3);
            Art.Text(g,Lang.T("在主机上操作副机","Control Guest on Host"),104,434,410,29,15,Art.Ink,true);
            Art.Text(g,view.PullHint,104,461,416,27,13,view.NeedsViewerUpdate?Art.Blue:Art.Muted);
        }
        void ConnectionCard(Graphics g)
        {
            Art.Card(g,24,424,772,86);
            if(expanded){
                for(int i=0;i<2;i++){
                    int x=44+310*i;
                    string name=i==0?view.HostName:view.GuestName,ip=i==0?view.HostIP:view.GuestIP;
                    Art.Text(g,(i==0?Lang.T("主机","Host"):Lang.T("副机","Guest"))+"    "+(string.IsNullOrEmpty(name)?Lang.T("等待连接","Waiting"):name),x,437,293,30,14,Art.Ink,true);
                    Art.Text(g,string.IsNullOrEmpty(ip)?Lang.T("尚无可用地址","No address available"):ip,x,465,281,27,14,Art.Muted);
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
            Art.Text(g,Lang.T("屏幕排列","Screen Layout"),44,88,172,35,17,Art.Ink,true);
            Art.Text(g,view.Host?Lang.T("拖动副机调整位置","Drag guest to arrange"):view.Online?Lang.T("已与主机同步","Synced with host"):Lang.T("示意图，等待主机同步","Preview · awaiting host"),233,89,219,34,13,Art.Muted,false,2);
            if(view.Host)Art.Text(g,Lang.T("副机位置","Position"),44,349,82,38,14,Art.Ink);
            else Art.Text(g,Lang.T("在主机面板中调整副机位置","Arrange guest position on the host panel"),44,349,408,38,14,Art.Muted,false,1);
            ControlsCard(g);
            if(extra>0)ViewerCard(g);
            var saved=g.Save();
            g.TranslateTransform(0,extra);
            ConnectionCard(g);
            string[] edge=Lang.Edges;
            string note=view.Host?view.Gaming?Lang.T("游戏锁定期间，键鼠只在主机上使用","Game Lock active: keyboard & mouse stay on host"):
                !crossing.Checked?Lang.T("边缘穿屏已关闭，可从托盘菜单手动切换","Edge crossing off; switch manually from the tray menu"):
                Lang.T("从主机"+edge[map.Side]+"边缘移入副机，从副机"+edge[map.Side^1]+"边缘返回",
                       "Cross from host "+edge[map.Side]+" edge to guest, return from guest "+edge[map.Side^1]+" edge"):
                Lang.T("主机可在窗口中查看副机应用或桌面，暂停连接即可停止共享","Host can view guest apps or desktop; pause to stop sharing");
            Art.Text(g,note,27,514,560,32,12.5f,Art.Muted);
            Art.Box(g,Color.White,684,520,38,21,5);
            Art.Outline(g,Art.Rgb(0xd9dbe0),1,684,520,38,21,5);
            Art.Text(g,"F12",684,520,38,21,12,Art.Muted,true,1,true);
            Art.Text(g,Lang.T("返回主机","Back"),726,514,66,32,12.5f,Art.Muted,false,2);
            g.Restore(saved);
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing){refresh.Dispose();tips.Dispose();}
            base.Dispose(disposing);
        }
    }
}
