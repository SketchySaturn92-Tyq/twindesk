using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Collections.Generic;
using System.Windows.Forms;
using System.Runtime.InteropServices;

namespace TwinDesk
{
    // Vector controls are drawn in logical pixels. The panel keeps no render
    // thread, cached textures, or animation timer alive after it is closed.
    internal static class Art
    {
        public static readonly Color Ink=Rgb(0x1c1d21), Muted=Rgb(0x666b76), Blue=Rgb(0x0068da),
            Accent=Rgb(0x087bff), Line=Rgb(0xe7e8ec), Sheet=Rgb(0xf5f5f7), Field=Rgb(0xeeeef1);
        public static Color Rgb(int value){return Color.FromArgb(value>>16,(value>>8)&255,value&255);}
        public static Graphics Canvas(Graphics g,float scale)
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            g.ScaleTransform(scale,scale);
            return g;
        }
        public static GraphicsPath Round(float x,float y,float w,float h,float r)
        {
            var p=new GraphicsPath();
            float d=Math.Min(Math.Min(w,h),r*2);
            p.AddArc(x,y,d,d,180,90);p.AddArc(x+w-d,y,d,d,270,90);
            p.AddArc(x+w-d,y+h-d,d,d,0,90);p.AddArc(x,y+h-d,d,d,90,90);
            p.CloseFigure();return p;
        }
        public static void Box(Graphics g, Color color,float x,float y,float w,float h,float r)
        {
            using(var b=new SolidBrush(color))
            using(var p=Round(x,y,w,h,r))g.FillPath(b,p);
        }
        public static void Outline(Graphics g,Color color,float width,float x,float y,float w,float h,float r)
        {
            using(var pen=new Pen(color,width))
            using(var p=Round(x,y,w,h,r))g.DrawPath(pen,p);
        }
        public static void Card(Graphics g,float x,float y,float w,float h)
        {
            Box(g,Color.FromArgb(6,26,40,68),x-1,y+1,w+2,h+2,18);
            Box(g,Color.FromArgb(9,26,40,68),x,y+1,w,h,17);
            Box(g,Color.White,x,y,w,h,17);
            Outline(g,Color.FromArgb(12,30,41,70),.9f,x,y,w,h,17);
        }
        public static void Logo(Graphics g,Icon icon,int x,int y,int size)
        {
            if(icon==null)return;
            using(var bmp=icon.ToBitmap()){
                var old=g.InterpolationMode;
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                g.DrawImage(bmp,new Rectangle(x,y,size,size));
                g.InterpolationMode=old;
            }
        }
        public static void Text(Graphics g,string text,float x,float y,float w,float h,float size,Color c,
            bool bold=false,int align=0,bool number=false)
        {
            if(string.IsNullOrEmpty(text))return;
            using(var font=new Font(number?(bold?"Segoe UI Semibold":"Segoe UI"):"Microsoft YaHei UI",size,
                bold&&!number?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
            using(var b=new SolidBrush(c))
            using(var f=new StringFormat(StringFormatFlags.NoWrap)){
                f.Alignment=(StringAlignment)align;f.LineAlignment=StringAlignment.Center;
                f.Trimming=StringTrimming.EllipsisCharacter;
                g.DrawString(text,font,b,new RectangleF(x,y,w,h),f);
            }
        }
        public static Pen Pen(Color c,float width)
        {
            return new Pen(c,width){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round};
        }
        public static void Stroke(Graphics g,Color c,float width,float x,float y,float xx,float yy)
        {
            using(var p=Pen(c,width))g.DrawLine(p,x,y,xx,yy);
        }
        public static void Arrow(Graphics g,float x,float y,int side,Color color,float factor)
        {
            var save=g.Save();g.TranslateTransform(x,y);g.RotateTransform(new[]{180,0,-90,90}[side]);
            g.ScaleTransform(factor,factor);
            using(var p=Pen(color,1.65f)){
                g.DrawLine(p,-6,0,6,0);
                g.DrawLines(p,new[]{new Point(1,-5),new Point(6,0),new Point(1,5)});
            }
            g.Restore(save);
        }
        public static void Link(Graphics g,float x,float y,Color color,bool connected)
        {
            var save=g.Save();g.TranslateTransform(x,y);g.RotateTransform(-42);
            using(var pen=Pen(color,2.05f)){
                g.DrawArc(pen,-12,-5,10,10,90,180);
                g.DrawArc(pen,2,-5,10,10,-90,180);
                foreach(int i in new[]{-1,1}){
                    g.DrawLine(pen,-7,5*i,-2,5*i);
                    g.DrawLine(pen,2,5*i,7,5*i);
                }
                if(connected)g.DrawLine(pen,-6,0,6,0);
                else {g.DrawLine(pen,-6,0,-4,0);g.DrawLine(pen,4,0,6,0);}
            }
            g.Restore(save);
        }
    }

    internal class Sheet : Form
    {
        readonly Dictionary<Control,Rectangle> places=new Dictionary<Control,Rectangle>();
        readonly int designWidth,designHeight;
        internal float ScaleFactor=1;
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h,int key,ref int value,int size);
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h,ref Padding inset);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr window);

        protected Sheet(string title,int w,int h)
        {
            Text=title;designWidth=w;designHeight=h;
            Font=new Font("Microsoft YaHei UI",10f);
            FormBorderStyle=FormBorderStyle.None;
            BackColor=Art.Sheet;DoubleBuffered=true;AutoScaleMode=AutoScaleMode.None;
            MinimizeBox=MaximizeBox=ShowInTaskbar=false;
            StartPosition=FormStartPosition.CenterScreen;ClientSize=new Size(w,h);
            SetStyle(ControlStyles.ResizeRedraw,true);
        }
        protected T Put<T>(T child,int x,int y,int w,int h) where T:Control
        {
            places.Add(child,new Rectangle(x,y,w,h));
            child.Bounds=places[child];child.TabIndex=places.Count;
            Controls.Add(child);return child;
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int round=2;var inset=new Padding(1);
            DwmSetWindowAttribute(Handle,33,ref round,sizeof(int));
            DwmExtendFrameIntoClientArea(Handle,ref inset);
            try{Fit(GetDpiForWindow(Handle)/96f);}
            catch(EntryPointNotFoundException){using(var g=CreateGraphics())Fit(g.DpiX/96f);}
        }
        protected override void OnShown(EventArgs e)
        {
            // The first native ShowWindow can reapply a caption-sized height.
            // Refit the borderless frame once the window manager has shown it.
            Fit(ScaleFactor);
            base.OnShown(e);
        }
        internal void Fit(float requested)
        {
            var area=Screen.FromControl(this).WorkingArea;
            ScaleFactor=Math.Min(requested,Math.Min((area.Width-16f)/designWidth,(area.Height-16f)/designHeight));
            float f=ScaleFactor;
            SuspendLayout();
            ClientSize=new Size((int)Math.Round(f*designWidth),(int)Math.Round(f*designHeight));
            foreach(var kv in places){
                var r=kv.Value;
                kv.Key.Bounds=new Rectangle((int)Math.Round(f*r.X),(int)Math.Round(f*r.Y),
                    (int)Math.Round(f*r.Width),(int)Math.Round(f*r.Height));
            }
            ResumeLayout();Invalidate(true);
        }
        protected override void WndProc(ref Message m)
        {
            if(m.Msg==0x02E0 && m.LParam!=IntPtr.Zero){
                var location=new Point(Marshal.ReadInt32(m.LParam),Marshal.ReadInt32(m.LParam,4));
                Location=location;Fit((m.WParam.ToInt32()&65535)/96f);m.Result=IntPtr.Zero;return;
            }
            base.WndProc(ref m);
            if(m.Msg==0x84 && m.Result==(IntPtr)1){
                Point point=PointToClient(new Point(m.LParam.ToInt32()));
                if(point.Y<66*ScaleFactor&&GetChildAtPoint(point)==null)m.Result=(IntPtr)2;
            }
        }
        protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
        {
            if(keyData==Keys.Escape){Close();return true;}
            return base.ProcessCmdKey(ref msg,keyData);
        }
    }

    // Only allocate a timer during an actual interaction, and always continue
    // a reversed animation at the currently displayed position.
    internal sealed class Tween
    {
        readonly Control owner;
        readonly System.Diagnostics.Stopwatch time=new System.Diagnostics.Stopwatch();
        Timer timer;
        float start,end;
        int duration;
        internal float Value {get;private set;}
        [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action,uint param,out int value,uint flags);
        internal Tween(Control control,float initial)
        {
            owner=control;Value=end=initial;
            owner.Disposed+=delegate{Stop();};
            owner.VisibleChanged+=delegate{if(!owner.Visible){Value=end;Stop();}};
        }
        void Stop(){if(timer!=null){timer.Stop();timer.Dispose();timer=null;}time.Reset();}
        internal void Go(float target,int ms)
        {
            if(owner.IsDisposed||owner.Disposing)return;
            if(target==end&&ms>0)return;
            start=Value;end=target;duration=ms;
            int allow;
            if(ms<1||!owner.IsHandleCreated||!owner.Visible||SystemInformation.HighContrast||
                (SystemParametersInfo(0x1042,0,out allow,0)&&allow==0)){
                Stop();Value=target;owner.Invalidate();return;
            }
            time.Restart();
            if(timer==null){
                timer=new Timer{Interval=15};
                timer.Tick+=Tick;timer.Start();
            }
        }
        void Tick(object sender,EventArgs e)
        {
            if(owner.IsDisposed||owner.Disposing){Stop();return;}
            float f=Math.Min(1,time.ElapsedMilliseconds/(float)duration);
            Value=end+(start-end)*(1-f)*(1-f)*(1-f);
            if(f>=1){Value=end;Stop();}
            owner.Invalidate();
        }
        internal static Color Mix(Color a,Color b,float f)
        {
            return Color.FromArgb((int)(a.R+(b.R-a.R)*f),(int)(a.G+(b.G-a.G)*f),(int)(a.B+(b.B-a.B)*f));
        }
    }

    internal class ActionButton : Button
    {
        public enum Style { Plain, Light, Primary, Close, Transport, Details }
        public readonly Style Appearance;
        public bool ResumeMode;
        readonly Tween hover,press;
        public ActionButton(string name,Style style,Action action)
        {
            hover=new Tween(this,0);press=new Tween(this,0);
            Appearance=style;Text=AccessibleName=name;
            Cursor=Cursors.Hand;FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
            DoubleBuffered=true;UseVisualStyleBackColor=false;BackColor=Color.White;
            Click+=delegate{action();};
        }
        protected override void OnMouseEnter(EventArgs e){hover.Go(1,145);base.OnMouseEnter(e);}
        protected override void OnMouseLeave(EventArgs e){hover.Go(0,175);press.Go(0,120);base.OnMouseLeave(e);}
        protected override void OnMouseDown(MouseEventArgs e){if(e.Button==MouseButtons.Left)press.Go(1,68);base.OnMouseDown(e);}
        protected override void OnMouseUp(MouseEventArgs e){press.Go(0,160);base.OnMouseUp(e);}
        protected override void OnPaint(PaintEventArgs e)
        {
            var s=Parent as Sheet;
            float scale=s==null?1:s.ScaleFactor;
            var g=Art.Canvas(e.Graphics,scale);
            float w=Width/scale,h=Height/scale,cy=h/2;
            bool primary=Appearance==Style.Primary,close=Appearance==Style.Close;
            Color fg=!Enabled?Art.Muted:primary?Color.White:close?Art.Muted:Art.Blue;
            g.Clear(BackColor);
            if(primary||hover.Value>0||press.Value>0||Appearance==Style.Light){
                float f=press.Value;
                g.TranslateTransform(w/2,h/2);
                g.ScaleTransform(1-.036f*f,1-.036f*f);
                g.TranslateTransform(-w/2,-h/2);
                var normal=primary?Art.Rgb(0x0071ea):Appearance==Style.Light?Art.Rgb(0xeef5ff):BackColor;
                var over=primary?Art.Rgb(0x0065da):close?Art.Rgb(0xe4e4e9):Art.Rgb(0xe3efff);
                var selected=primary?Art.Rgb(0x0252b0):close?Art.Rgb(0xd7d7e0):Art.Rgb(0xd0e4ff);
                Color fill=Tween.Mix(Tween.Mix(normal,over,hover.Value),selected,press.Value);
                Art.Box(g,fill,1,1,w-2,h-2,close?18:10);
            }
            if(close){
                Art.Stroke(g,fg,1.7f,w/2-4.7f,cy-4.7f,w/2+4.7f,cy+4.7f);
                Art.Stroke(g,fg,1.7f,w/2-4.7f,cy+4.7f,w/2+4.7f,cy-4.7f);
            }else if(Appearance==Style.Transport){
                using(var p=Art.Pen(fg,1.45f))g.DrawEllipse(p,10,cy-8,16,16);
                if(ResumeMode){
                    using(var b=new SolidBrush(fg))g.FillPolygon(b,new[]{new PointF(16,cy-4),new PointF(22,cy),new PointF(16,cy+4)});
                }else foreach(int i in new[]{16,20})Art.Stroke(g,fg,1.7f,i,cy-2.6f,i,cy+2.6f);
                Art.Text(g,Text,30,0,w-33,h,14,fg);
            }else if(Appearance==Style.Details){
                Art.Text(g,Text,0,0,w-12,h,13,fg,false,1);
                float dx=w-14,u=ResumeMode?-1:1;
                Art.Stroke(g,fg,1.5f,dx-4,cy-1*u,dx,cy+2*u);
                Art.Stroke(g,fg,1.5f,dx,cy+2*u,dx+4,cy-1*u);
            }else Art.Text(g,Text,0,0,w,h,primary?14:13,fg,primary,1);
            if(Focused&&ShowFocusCues)Art.Outline(g,Art.Accent,1.7f,1,1,w-2,h-2,10);
        }
    }

    internal sealed class ToggleSwitch : CheckBox
    {
        readonly Tween thumb,pressure;
        public ToggleSwitch(string name,bool value)
        {
            thumb=new Tween(this,value?1:0);pressure=new Tween(this,0);
            Checked=value;AccessibleName=name;BackColor=Color.White;
            Cursor=Cursors.Hand;DoubleBuffered=true;
            CheckedChanged+=delegate{thumb.Go(Checked?1:0,205);};
            MouseDown+=delegate{pressure.Go(1,85);};
            MouseUp+=delegate{pressure.Go(0,170);};
            MouseLeave+=delegate{pressure.Go(0,170);};
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=Art.Canvas(e.Graphics,Width/50f);
            g.Clear(BackColor);
            float p=thumb.Value;
            Art.Box(g,Tween.Mix(Art.Rgb(0xc6c8cf),Enabled?Art.Accent:Art.Rgb(0x9cc9fa),p),3,3,44,26,13);
            float extra=3*pressure.Value+8*p*(1-p),x=5+(18-extra)*p;
            Art.Box(g,Color.FromArgb(28,36,49,80),x-1,5,24+extra,24,12);
            Art.Box(g,Color.White,x,5,22+extra,22,11);
            if(Focused&&ShowFocusCues)Art.Outline(g,Art.Accent,1.6f,1,1,48,30,15);
        }
    }

    internal sealed class RangeBar : Control
    {
        readonly int min,max,step;
        readonly Tween knob,grow;
        int value;
        bool sliding;
        public Action Preview,Commit;
        public int Value{
            get{return value;}
            set{
                int bounded=Math.Max(min,Math.Min(max,value));
                if(this.value==bounded)return;
                this.value=bounded;
                knob.Go(bounded,sliding?0:165);
                AccessibleDescription=bounded.ToString();
                Invalidate();if(Preview!=null)Preview();
            }
        }
        public RangeBar(string name,int lo,int hi,int increment,int start)
        {
            AccessibleRole=AccessibleRole.Slider;AccessibleName=name;
            min=lo;max=hi;step=increment;
            knob=new Tween(this,start);grow=new Tween(this,0);Value=start;
            BackColor=Color.White;Cursor=Cursors.Hand;DoubleBuffered=true;TabStop=true;
        }
        protected override bool IsInputKey(Keys key)
        {
            return (key>=Keys.Left&&key<=Keys.Down)||key==Keys.Home||key==Keys.End||base.IsInputKey(key);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            int old=Value;
            switch(e.KeyCode){
                case Keys.Home:Value=min;break;
                case Keys.End:Value=max;break;
                case Keys.Up:case Keys.Right:Value+=step;break;
                case Keys.Down:case Keys.Left:Value-=step;break;
                default:base.OnKeyDown(e);return;
            }
            e.Handled=true;if(Value!=old&&Commit!=null)Commit();
        }
        void SetAt(int x)
        {
            double ratio=(x-Height*.45)/(Width-Height*.9);
            Value=min+step*(int)Math.Round((max-min)*ratio/step);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if(e.Button!=MouseButtons.Left)return;
            Focus();sliding=true;Capture=true;grow.Go(1,100);SetAt(e.X);
        }
        protected override void OnMouseEnter(EventArgs e){if(!sliding)grow.Go(.46f,140);base.OnMouseEnter(e);}
        protected override void OnMouseLeave(EventArgs e){if(!sliding)grow.Go(0,170);base.OnMouseLeave(e);}
        protected override void OnMouseMove(MouseEventArgs e){if(sliding)SetAt(e.X);}
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if(!sliding||e.Button!=MouseButtons.Left)return;
            SetAt(e.X);Capture=false;
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if(!Capture&&sliding){sliding=false;grow.Go(0,160);if(Commit!=null)Commit();}
            base.OnMouseCaptureChanged(e);
        }
        protected override void OnGotFocus(EventArgs e){Invalidate();base.OnGotFocus(e);}
        protected override void OnLostFocus(EventArgs e){Invalidate();base.OnLostFocus(e);}
        protected override void OnPaint(PaintEventArgs e)
        {
            float scale=Height/30f;
            var g=Art.Canvas(e.Graphics,scale);
            float w=Width/scale,x=13.5f+(w-27)*(knob.Value-min)/(max-min);
            Art.Stroke(g,Art.Rgb(0xe0e1e6),4,13,15,w-13,15);
            Art.Stroke(g,Enabled?Art.Accent:Art.Rgb(0xb3bbc6),4,13,15,x,15);
            float k=grow.Value;
            g.TranslateTransform(x,15);g.ScaleTransform(1+k*.105f,1+k*.105f);g.TranslateTransform(-x,-15);
            Art.Box(g,Color.FromArgb(15+(int)(k*24),20,25,38),x-12,4.5f,24,24,12);
            Art.Box(g,Color.FromArgb(28,20,25,38),x-11,5,22,22,11);
            Art.Box(g,Color.White,x-10,5,20,20,10);
            bool focused=Focused&&ShowFocusCues;
            Art.Outline(g,focused?Art.Accent:Art.Rgb(0xd6d8df),focused?2:.75f,x-10,5,20,20,10);
        }
    }
}
