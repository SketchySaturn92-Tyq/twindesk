using System;
using System.Drawing;
using System.Windows.Forms;

namespace TwinDesk
{
    internal sealed class PairDialog : Sheet
    {
        public readonly ToggleSwitch Login;
        public readonly ToggleSwitch Share;
        readonly Timer timeout=new Timer{Interval=105000};
        readonly string peer,code;
        readonly bool host;
        public PairDialog(bool host,string peer,string code):base("邻屏 · 首次配对",500,host?400:456)
        {
            this.host=host;this.peer=peer;this.code=code;
            TopMost=true;Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            string title=host?"登录后自动启动主机端":"保存到本机并在登录后启动副机端";
            Login=Put(new ToggleSwitch(title,!host||LoginShortcut.Enabled),403,266,50,32);
            if(!host)Share=Put(new ToggleSwitch("允许此主机直接查看并操作应用和整个桌面",false),403,314,50,32);
            var reject=Put(new ActionButton("取消",ActionButton.Style.Light,delegate{DialogResult=DialogResult.Cancel;})
                {BackColor=Art.Sheet},26,host?332:388,124,42);
            Put(new ActionButton(host?"代码相同，配对副机":"代码相同，允许主机操作",ActionButton.Style.Primary,
                delegate{DialogResult=DialogResult.OK;}){BackColor=Art.Sheet},160,host?332:388,314,42);
            AccessibleDescription=(host?"副机":"主机")+" "+peer+"。配对码 "+code+"。双方确认后主机可操作副机。";
            CancelButton=reject;
            timeout.Tick+=delegate{DialogResult=DialogResult.Cancel;};
            Shown+=delegate{reject.Focus();timeout.Start();};
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g=Art.Canvas(e.Graphics,ScaleFactor);
            Art.Logo(g,Icon,28,24,44);
            Art.Text(g,host?"配对副机":"允许主机操作这台电脑？",84,14,380,38,21,Art.Ink,true);
            Art.Text(g,(host?"副机":"主机")+"    "+peer,84,46,380,27,14,Art.Muted);
            Art.Card(g,26,91,448,host?222:278);
            Art.Text(g,"请核对两台电脑上的配对码",41,104,418,32,14,Art.Muted,false,1);
            Art.Text(g,code,38,130,424,57,32,Art.Blue,true,1,true);
            Art.Text(g,"配对后，主机可在副机上点击、输入和操作程序。",46,191,410,28,14,Art.Ink);
            Art.Text(g,"两端将自动重连。仅在确认是自己的设备时允许。",46,217,410,28,14,Art.Ink);
            Art.Stroke(g,Art.Line,1,48,253,452,253);
            Art.Text(g,Login.AccessibleName,46,260,344,44,14,Art.Ink);
            if(!host){
                Art.Text(g,Share.AccessibleName,46,307,350,30,14,Art.Ink);
                Art.Text(g,"此选择在重连后保留，可从副机托盘撤销。",46,334,350,24,12,Art.Muted);
            }
        }
        protected override void Dispose(bool disposing){if(disposing)timeout.Dispose();base.Dispose(disposing);}
    }

    internal sealed class TrayRenderer : ToolStripProfessionalRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e){e.Graphics.Clear(Color.White);}
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e){}
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using(var pen=new Pen(Art.Rgb(0xd1d3da)))e.Graphics.DrawRectangle(pen,0,0,e.ToolStrip.Width-1,e.ToolStrip.Height-1);
        }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if(!e.Item.Selected||!e.Item.Enabled)return;
            var g=e.Graphics;var save=g.Save();
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Art.Box(g,Art.Rgb(0xe7f1ff),2,0,e.Item.Width-4,e.Item.Height,6);
            g.Restore(save);
        }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            Art.Stroke(e.Graphics,Art.Line,1,7,e.Item.Height/2,e.Item.Width-8,e.Item.Height/2);
        }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var rect=e.ImageRectangle;var g=e.Graphics;
            float x=rect.Left+rect.Width/2,y=e.Item.Height/2;
            var save=g.Save();g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Art.Stroke(g,Art.Blue,2,x-5,y,x-2,y+3);Art.Stroke(g,Art.Blue,2,x-2,y+3,x+5,y-4);g.Restore(save);
        }
    }
}
