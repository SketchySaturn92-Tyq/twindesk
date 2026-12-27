using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TwinDesk
{
    // Analytical critically damped spring. Keep velocity on retargeting, and
    // integrate elapsed time rather than assuming the timer has a fixed rate.
    internal struct MapSpring
    {
        internal float Value,Target;
        float velocity;
        internal void Set(float x) { Value=Target=x;velocity=0; }
        internal bool Advance(float elapsed,float rate)
        {
            if(Value==Target&&velocity==0)return false;
            if(elapsed<.25f){
                float delta=Value-Target,k=velocity+rate*delta;
                float scale=(float)Math.Exp(-rate*elapsed);
                Value=Target+(delta+k*elapsed)*scale;
                velocity=(velocity-k*rate*elapsed)*scale;
                if(Math.Abs(Value-Target)>.003f||Math.Abs(velocity)>.15f)return true;
            }
            Set(Target);return false;
        }
    }

    internal abstract class MapControl : Control
    {
        [DllImport("user32.dll")]
        static extern bool SystemParametersInfo(uint action,uint param,out int result,uint flags);
        readonly Timer frames=new Timer{Interval=12};
        long previous;
        protected MapControl()
        {
            DoubleBuffered=true;ResizeRedraw=true;BackColor=Color.White;
            frames.Tick+=delegate{
                long now=Stopwatch.GetTimestamp();
                float dt=(float)(now-previous)/Stopwatch.Frequency;
                previous=now;
                if(!Advance(dt))frames.Stop();
                Invalidate();
            };
        }
        protected abstract bool Advance(float dt);
        internal bool Moving { get {return frames.Enabled;} }
        protected void Animate()
        {
            if(Disposing||IsDisposed)return;
            if(!frames.Enabled){
                int enabled;
                var window=FindForm();
                bool drawable=IsHandleCreated&&Visible&&(window==null||
                    (window.Opacity>0&&window.WindowState!=FormWindowState.Minimized));
                if(drawable&&SystemParametersInfo(0x1042,0,out enabled,0)&&enabled!=0){
                    previous=Stopwatch.GetTimestamp();
                    frames.Start();
                }else Advance(1); // SPI_GETCLIENTAREAANIMATION: honour reduced motion
            }
            Invalidate();
        }
        protected override void OnVisibleChanged(EventArgs e)
        {
            if(!Visible&&frames!=null){frames.Stop();Advance(1);}
            base.OnVisibleChanged(e);
        }
        protected override void OnHandleDestroyed(EventArgs e)
        {
            frames.Stop();base.OnHandleDestroyed(e);
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing)frames.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class ScreenMap : MapControl
    {
        public bool Online,OnGuest,Guest;
        public Action<int> Choose;
        int side,preview=-1;
        bool pressed,dragging;
        PointF start,grip,point;
        float initialSize;
        MapSpring lift;
        readonly Pose host=new Pose(),guest=new Pose();

        sealed class Pose
        {
            MapSpring x,y,size;
            internal float X {get{return x.Value;}}
            internal float Y {get{return y.Value;}}
            internal float Size {get{return size.Value;}}
            internal RectangleF Bounds {get{return new RectangleF(X-Size/2,Y-Size*.35f,Size,Size*.7f);}}
            internal void Place(float cx,float cy,float width){x.Set(cx);y.Set(cy);size.Set(width);}
            internal void Aim(RectangleF box)
            {
                x.Target=box.X+box.Width/2;y.Target=box.Y+box.Height/2;size.Target=box.Width;
            }
            internal bool Step(float dt)
            {
                return x.Advance(dt,36)|y.Advance(dt,36)|size.Advance(dt,36);
            }
            internal float Distance
            {
                get{return Math.Abs(X-x.Target)+Math.Abs(Y-y.Target)+Math.Abs(Size-size.Target);}
            }
        }
        public int Side
        {
            get{return side;}
            set{
                if(value==side||value<0||value>3)return;
                side=value;
                if(pressed)Finish(false);else Settle();
            }
        }
        public ScreenMap()
        {
            TabStop=false;AccessibleRole=AccessibleRole.Graphic;
            host.Aim(Monitor(0,false));guest.Aim(Monitor(0,true));
            Advance(1);
        }
        // The illustrations are procedural. No screenshots or remote images.
        static void Ribbon(Graphics g,int a,int b,float angle,params PointF[] curve)
        {
            using(var path=new GraphicsPath())
            using(var ink=new LinearGradientBrush(new RectangleF(-1,-1,182,104),Art.Rgb(a),Art.Rgb(b),angle)){
                path.AddBeziers(curve);path.AddLine(curve[curve.Length-1].X,112,-10,112);
                path.CloseFigure();g.FillPath(ink,path);
            }
        }
        static void Wallpaper(Graphics g,bool warm)
        {
            var save=g.Save();
            using(var path=Art.Round(4,4,172,94,3))
            using(var wash=new LinearGradientBrush(new Rectangle(0,0,180,102),
                Art.Rgb(warm?0xff7c84:0x5278f9),Art.Rgb(warm?0xffe4af:0x91f2fe),24)){
                g.SetClip(path,CombineMode.Intersect);g.FillRectangle(wash,0,0,180,102);
            }
            if(warm){g.TranslateTransform(180,0);g.ScaleTransform(-1,1);}
            Ribbon(g,warm?0xff387d:0x4e62ed,warm?0xffcf62:0x38ddff,18,
                new PointF(-10,28),new PointF(50,60),new PointF(122,2),new PointF(195,17));
            Ribbon(g,warm?0xff2859:0x2545bb,warm?0xffab32:0x108bfe,6,
                new PointF(-10,40),new PointF(60,39),new PointF(137,-21),new PointF(195,32));
            Ribbon(g,warm?0xd62e84:0x3c35ba,warm?0xff7870:0x58bafd,145,
                new PointF(-10,27),new PointF(83,5),new PointF(108,119),new PointF(195,24));
            Ribbon(g,warm?0x7d2fb2:0x143ecf,warm?0xff81aa:0x53e8ff,25,
                new PointF(-10,30),new PointF(33,23),new PointF(68,68),new PointF(103,74),
                new PointF(145,82),new PointF(184,43),new PointF(195,35));
            Ribbon(g,warm?0xfc628f:0x568bfd,warm?0x732195:0x2217a8,130,
                new PointF(-10,17),new PointF(35,18),new PointF(71,82),new PointF(118,83),
                new PointF(147,85),new PointF(154,75),new PointF(195,47));
            Ribbon(g,warm?0x5c37cc:0x1b16a4,warm?0xfe668d:0x4eaefe,165,
                new PointF(-10,52),new PointF(65,104),new PointF(87,57),new PointF(195,90));
            Ribbon(g,warm?0x8a43ee:0x1833c4,warm?0xf8478d:0x4289ff,25,
                new PointF(-10,94),new PointF(79,80),new PointF(140,59),new PointF(195,98));
            g.Restore(save);
        }
        static void Display(Graphics g,float cx,float cy,float size,bool guest,bool pointer)
        {
            var save=g.Save();g.TranslateTransform(cx-size/2,cy-size*.35f);
            g.ScaleTransform(size/180,size/180);
            for(int i=0;i<9;i++){
                using(var b=new SolidBrush(Color.FromArgb(3+i,54,47,81)))
                    g.FillEllipse(b,22+i*5,119+i*.65f,136-i*10,13-i*1.3f);
            }
            using(var metal=new LinearGradientBrush(new Rectangle(0,100,1,24),Color.White,Color.LightGray,90f)){
                metal.InterpolationColors=new ColorBlend{
                    Colors=new[]{Art.Rgb(0x737580),Art.Rgb(0xa5a6ae),Art.Rgb(0xd8d9de),Art.Rgb(0xbdbec5),Art.Rgb(0xf3f3f7)},
                    Positions=new[]{0f,.34f,.72f,.87f,1f}};
                g.FillPolygon(metal,new[]{new Point(75,100),new Point(105,100),new Point(107,119),
                    new Point(117,123),new Point(63,123),new Point(73,119)});
            }
            Art.Box(g,Art.Rgb(0x85858e),62,122,56,3,1.5f);
            Art.Box(g,Art.Rgb(0xe1e2e7),62,122,56,2,1);
            Art.Box(g,Art.Rgb(0xa9a9b1),-.65f,-.65f,181.3f,103.5f,7);
            Art.Box(g,Art.Rgb(0x17171a),0,0,180,102,6.5f);
            Wallpaper(g,guest);
            if(pointer){
                PointF[] pts={new PointF(86,39),new PointF(86,60),new PointF(91,55),new PointF(95,64),
                    new PointF(99,62),new PointF(95,54),new PointF(102,54)};
                using(var p=Art.Pen(Color.FromArgb(60,0,0,0),4))g.DrawPolygon(p,pts);
                g.FillPolygon(Brushes.Black,pts);
                using(var p=Art.Pen(Color.White,1.7f))g.DrawPolygon(p,pts);
            }
            g.Restore(save);
        }
        static RectangleF Monitor(int side,bool other)
        {
            bool vertical=side>=2,first=(side%2==0)==other;
            float size=vertical?121:other?165:178;
            float cx=vertical?180:first?99:309;
            float cy=vertical?(first?54:151):92;
            return new RectangleF(cx-size/2,cy-size*.35f,size,size*.7f);
        }
        float Factor {get{return Math.Max(1,Width)/408f;}}
        PointF Local(Point p) {return new PointF(p.X/Factor,p.Y/Factor);}
        bool Hit(Point p){return !Guest&&guest.Bounds.Contains(Local(p));}

        void Settle()
        {
            host.Aim(Monitor(side,false));guest.Aim(Monitor(side,true));
            lift.Target=0;
            Animate();
        }
        void Follow()
        {
            // Lift around the original grab point. Position is never filtered.
            float width=initialSize*(1+.045f*lift.Value);
            guest.Place(point.X-width*grip.X,point.Y-width*grip.Y,width);
        }
        protected override bool Advance(float dt)
        {
            bool more=host.Step(dt)|lift.Advance(dt,39);
            if(dragging)Follow();
            else if(!pressed)more|=guest.Step(dt);
            return more;
        }
        int Pick()
        {
            // Use the projected center, then bias towards the pointer near an
            // edge. The narrow dead band prevents side chatter in the middle.
            float x=point.X-grip.X*initialSize*.55f-204;
            float y=point.Y-grip.Y*initialSize*.55f-103;
            int previous=preview>=0?preview:side;
            if(Math.Abs(x)<16&&Math.Abs(y)<12)return previous;
            if(point.Y<25&&Math.Abs(point.X-204)<156)return 2;
            if(point.Y>181&&Math.Abs(point.X-204)<156)return 3;
            float score=Math.Abs(y)-Math.Abs(x)*.44f;
            bool vertical=Math.Abs(score)<6?previous>=2:score>0;
            return vertical?(y<0?2:3):(x<0?0:1);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if(pressed||e.Button!=MouseButtons.Left||!Hit(e.Location))return;
            start=point=Local(e.Location);
            initialSize=guest.Size;
            grip=new PointF((point.X-guest.X)/initialSize,(point.Y-guest.Y)/initialSize);
            guest.Place(guest.X,guest.Y,initialSize);
            pressed=true;Capture=true;Cursor=Cursors.SizeAll;
        }
        void DragTo(Point location)
        {
            point=Local(location);
            float dx=point.X-start.X,dy=point.Y-start.Y;
            float distance=dx*dx+dy*dy;
            if(!dragging){
                if(distance<16)return;
                dragging=true;lift.Set(0);lift.Target=1;
                Animate();
            }
            Follow();
            int next=!ClientRectangle.Contains(location)?-1:distance<144?side:Pick();
            if(next!=preview){
                preview=next;
                host.Aim(Monitor(next<0?side:next,false));
                Animate();
            }
            Invalidate();
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if(pressed)DragTo(e.Location);
            else Cursor=Hit(e.Location)?Cursors.Hand:Cursors.Default;
        }
        void Finish(bool commit)
        {
            int next=preview;
            pressed=dragging=false;preview=-1;
            Capture=false;Cursor=Cursors.Default;
            if(commit&&next>=0&&next!=side&&Choose!=null)Choose(next);
            if(!IsDisposed&&!Disposing)Settle();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if(!pressed||e.Button!=MouseButtons.Left)return;
            DragTo(e.Location);
            Finish(dragging&&ClientRectangle.Contains(e.Location));
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if(pressed&&!Capture)Finish(false);
            base.OnMouseCaptureChanged(e);
        }

        static void Target(Graphics g,int next,float amount)
        {
            var box=Monitor(next,true);
            float w=box.Width+10,h=box.Height+10;
            Art.Box(g,Color.FromArgb((int)(19*amount),Art.Accent),box.X-5,box.Y-5,w,h,12);
            using(var p=Art.Pen(Color.FromArgb((int)(155*amount),Art.Blue),1.5f))
            using(var outline=Art.Round(box.X-5,box.Y-5,w,h,12)){
                p.DashPattern=new float[]{3,3};
                g.DrawPath(p,outline);
            }
        }
        static void TargetHint(Graphics g,int next,float amount)
        {
            // Keep the destination readable even when the lifted stand overlaps it.
            var box=Monitor(next,true);
            float x=next>=2?326:box.X+box.Width/2;
            float y=next>=2?box.Y+box.Height/2:184;
            var color=Color.FromArgb((int)(255*amount),Art.Blue);
            Art.Box(g,Color.FromArgb((int)(255*amount),Art.Rgb(0xeaf3ff)),x-44,y-13,88,26,13);
            Art.Arrow(g,x-27,y,next,color,.82f);
            Art.Text(g,Lang.T("放在"+Settings.Sides[next],Settings.Sides[next]),x-19,y-12,58,24,13,color,false,1);
        }
        static void Elevation(Graphics g,Pose pose,float amount)
        {
            var rect=pose.Bounds;
            float height=rect.Width*.57f;
            for(int i=1;i<=8;i++){
                float r=i*1.5f;
                var shadow=Color.FromArgb((int)(amount*(14-i)),20,38,76);
                Art.Box(g,shadow,rect.X-r,rect.Y+7-r,rect.Width+2*r,height+2*r,7+r);
            }
        }
        void Caption(Graphics g,Pose pose,bool other,float opacity)
        {
            if(opacity<.01f)return;
            bool vertical=side>=2;
            string label=(other?Lang.T("副机","Guest"):Lang.T("主机","Host"))+(Guest==other?Lang.T(" · 本机"," · This PC"):"");
            Art.Text(g,label,vertical?255:pose.X-86,vertical?pose.Y-18:161,vertical?144:172,28,14,
                Color.FromArgb((int)(255*opacity),Art.Ink),true,vertical?0:1);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=Art.Canvas(e.Graphics,Factor);
            float fade=dragging?0:Math.Max(0,1-(guest.Distance+host.Distance)/50)*(1-lift.Value);
            if(side<2&&fade>.01f){
                Color dot=Color.FromArgb((int)(255*fade),Online?Art.Accent:Art.Rgb(0xb8bfcc));
                float middle=side==0?199:205;
                for(int i=-1;i<=1;i++)Art.Box(g,dot,middle+i*7,79,4,4,2);
            }
            if(preview>=0)Target(g,preview,lift.Value);
            Display(g,host.X,host.Y,host.Size,false,Online&&!OnGuest);
            Caption(g,host,false,fade);
            if(lift.Value>.01f)Elevation(g,guest,lift.Value);
            Display(g,guest.X,guest.Y,guest.Size,true,Online&&OnGuest);
            Caption(g,guest,true,fade);
            if(preview>=0)TargetHint(g,preview,lift.Value);
        }
    }

    internal sealed class DirectionPicker : MapControl
    {
        public Action<int> Choose;
        int side,hover=-1;
        MapSpring selected,highlight,opacity;
        public int Side
        {
            get{return side;}
            set{
                if(side==value||value<0||value>3)return;
                side=value;
                selected.Target=side*79;
                Animate();
            }
        }
        public DirectionPicker()
        {
            Cursor=Cursors.Hand;AccessibleRole=AccessibleRole.List;TabStop=true;
        }
        protected override bool Advance(float dt)
        {
            return selected.Advance(dt,40)|highlight.Advance(dt,46)|opacity.Advance(dt,42);
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            hover=-1;opacity.Target=0;Animate();base.OnMouseLeave(e);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if(!ClientRectangle.Contains(e.Location))return;
            int i=e.X*4/Width;
            if(i==hover)return;
            if(opacity.Value==0)highlight.Set(i*79);
            hover=i;highlight.Target=i*79;opacity.Target=1;
            Animate();
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if(e.Button!=MouseButtons.Left||!ClientRectangle.Contains(e.Location))return;
            Focus();
            if(Choose!=null)Choose(e.X*4/Width);
        }
        protected override bool IsInputKey(Keys key)
        {
            return (key>=Keys.Left&&key<=Keys.Down)||base.IsInputKey(key);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            int next=Array.IndexOf(new[]{Keys.Left,Keys.Right,Keys.Up,Keys.Down},e.KeyCode);
            if(next>=0&&Choose!=null){Choose(next);e.Handled=true;}
            else base.OnKeyDown(e);
        }
        protected override void OnGotFocus(EventArgs e){Invalidate();base.OnGotFocus(e);}
        protected override void OnLostFocus(EventArgs e){Invalidate();base.OnLostFocus(e);}
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=Art.Canvas(e.Graphics,Math.Max(1,Width)/320f);
            Art.Box(g,Art.Field,1,1,318,36,10);
            if(opacity.Value>.01f)
                Art.Box(g,Color.FromArgb((int)(255*opacity.Value),Art.Rgb(0xdde3ed)),highlight.Value+3,4,77,30,7);
            float offset=selected.Value+2;
            Art.Box(g,Color.FromArgb(15,32,35,46),offset+.5f,3.5f,78,32,8);
            Art.Box(g,Color.White,offset+1.5f,4,76,30,7);
            if(Focused&&ShowFocusCues)Art.Outline(g,Art.Accent,1.5f,offset+1,3,77,32,7);
            for(int i=0;i<4;i++){
                float x=i*79+2;
                bool on=side==i;
                Color c=on?Art.Blue:Art.Rgb(0x50535b);
                Art.Arrow(g,Lang.English?x+14:x+18,19,i,c,.9f);
                Art.Text(g,Settings.Sides[i],Lang.English?x+22:x+27,0,Lang.English?54:46,38,Lang.English?12.5f:13f,c,on,1);
            }
        }
    }
}
