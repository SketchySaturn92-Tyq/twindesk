using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace TwinDesk
{
    // This form is the only input target. All toolbar actions are local, and
    // the guest never receives a close command for the app being viewed.
    internal sealed class Viewer : Form
    {
        readonly Action<Op,int,int,int,int> send;
        readonly Action stop;
        readonly string title;
        readonly bool desktop;
        readonly Font heading = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
        readonly Font body = new Font("Microsoft YaHei UI", 13f, FontStyle.Regular, GraphicsUnit.Pixel);
        readonly Timer stats = new Timer { Interval = 250 };
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly PaintMeter meter = new PaintMeter();
        Bitmap frame;
        bool entered, ended, resizing, actual, pan, dragging, first = true;
        int buttons, refresh, pressed, hover;
        long generation;
        Point last, offset, grab, startOffset;
        float dpi = 1;
        int barHeight = 48;
        bool caption, moved, returning;
        Point origin;
        Rectangle initialBounds;
        int side = -1;
        public int ReturnSide
        {
            get { return side; }
            set { side = value >= 0 && value < 4 ? value : -1; RedrawBar(); }
        }

        // A paint may be caused by focus, a resize or a toolbar update. It
        // contributes only if a new bitmap was actually drawn to the viewport.
        internal sealed class PaintMeter
        {
            readonly Queue<long> painted = new Queue<long>();
            long previous;
            public bool Draw(long id, long now)
            {
                if (id == previous) return false;
                previous = id;
                Count(now);
                painted.Enqueue(now);
                return true;
            }
            public int Count(long now)
            {
                while (painted.Count > 0 && now - painted.Peek() >= 1000) painted.Dequeue();
                return painted.Count;
            }
            public void Clear() { painted.Clear(); }
        }

        public Viewer(bool desktop, Action<Op,int,int,int,int> send, Action stop)
        {
            if (send == null) throw new ArgumentNullException("send");
            this.send = send;
            this.stop = stop;
            this.desktop = desktop;
            title = desktop ? Lang.T("副机桌面","Guest Desktop") : Lang.T("副机应用","Guest App");
            Text = Lang.T("邻屏  ·  ","TwinDesk  ·  ") + title;
            FormBorderStyle = FormBorderStyle.Sizable;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            ImeMode = ImeMode.Disable;
            BackColor = Color.FromArgb(20, 23, 31);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
            stats.Tick += delegate
            {
                int value = meter.Count(clock.ElapsedMilliseconds);
                if (refresh != value) { refresh = value; RedrawBar(); }
                if (value == 0) stats.Stop();
            };
            var work = Screen.FromPoint(Cursor.Position).WorkingArea;
            int width = Math.Min(work.Width * 4 / 5, Math.Max(540, (work.Height * 4 / 5 - 72) * 16 / 9));
            MinimumSize = new Size(540, 260);
            ClientSize = new Size(width, width * 9 / 16 + barHeight);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            using (var g = CreateGraphics()) ScaleBar(g.DpiX);
        }
        int Px(int n) { return (int)Math.Round(n*dpi); }
        void ScaleBar(float resolution)
        {
            dpi = resolution / 96f;
            barHeight = Px(48);
            MinimumSize = new Size(Px(540), Px(260));
            Invalidate();
        }

        internal static bool NearReturnEdge(int direction, Rectangle desk, Point start, Point cursor, float scale)
        {
            if (direction < 0 || direction > 3 || !desk.Contains(cursor)) return false;
            bool horizontal = direction < 2;
            int travel = horizontal ? cursor.X - start.X : cursor.Y - start.Y;
            int toward = direction % 2 == 0 ? -travel : travel;
            if (toward < Math.Max(52, 60*scale)) return false;
            int cross = horizontal ? cursor.Y - desk.Top : cursor.X - desk.Left;
            int length = horizontal ? desk.Height : desk.Width;
            if (cross < 24*scale || cross >= length - 24*scale) return false;
            // Leave the topmost snap/maximize band for Windows itself.
            if (direction == 2) return cursor.Y >= desk.Top + 6*scale && cursor.Y <= desk.Top + 30*scale;
            if (direction == 3) return desk.Bottom - 1 - cursor.Y <= 16*scale;
            return (direction == 0 ? cursor.X - desk.Left : desk.Right - 1 - cursor.X) <= 16*scale;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x02E0) ScaleBar((int)(m.WParam.ToInt64() & 65535));
            if ((m.Msg == 0x101 || m.Msg == 0x105) && ForwardKey(ref m, false)) return;
            // An explicit click should both activate and reach the image. An
            // inactive hover never focuses the window or sends any input.
            if (m.Msg == 0x21 && ((int)m.LParam.ToInt64() & 65535) == 1)
            {
                m.Result = (IntPtr)1; // MA_ACTIVATE
                return;
            }
            if (m.Msg == 0xA1 && m.WParam == (IntPtr)2) // title-bar press only
            {
                origin = Cursor.Position;
                initialBounds = Bounds;
                caption = WindowState == FormWindowState.Normal && frame != null && side >= 0;
                moved = returning = false;
                try { base.WndProc(ref m); }
                finally { caption = false; }
                return;
            }
            if (m.Msg == 0x216 && caption && resizing)
            {
                moved = true;
                bool near = NearReturnEdge(side, SystemInformation.VirtualScreen, origin, Cursor.Position, dpi);
                if (near != returning) { returning = near; RedrawBar(); }
            }
            if (m.Msg == 0x214 || m.Msg == 0x1F) caption = returning = false;
            base.WndProc(ref m);
            if (m.Msg == 0x84 && m.Result == (IntPtr)1 && !Capture)
            {
                var point = PointToClient(new Point(unchecked((int)m.LParam.ToInt64())));
                if (point.Y >= 0 && point.Y < barHeight && ToolAt(point) == 0) m.Result = (IntPtr)2;
            }
        }

        // Drawing and hit testing must use exactly the same rounded rectangle.
        internal static Rectangle Fit(Rectangle space, Size source)
        {
            if (space.Width <= 0 || space.Height <= 0 || source.Width <= 0 || source.Height <= 0)
                return Rectangle.Empty;
            double scale = Math.Min((double)space.Width / source.Width, (double)space.Height / source.Height);
            int w = Math.Max(1, (int)Math.Round(source.Width * scale));
            int h = Math.Max(1, (int)Math.Round(source.Height * scale));
            return new Rectangle(space.X + (space.Width - w) / 2, space.Y + (space.Height - h) / 2, w, h);
        }

        static int Normalize(int offset, int extent)
        {
            return extent < 2 ? 0 : (int)((65535L * offset + (extent - 1) / 2) / (extent - 1));
        }

        internal static bool Map(Rectangle box, Point client, out Point normalized)
        {
            normalized = Point.Empty;
            if (!box.Contains(client)) return false;
            normalized = new Point(Normalize(client.X - box.Left, box.Width), Normalize(client.Y - box.Top, box.Height));
            return true;
        }

        internal static Rectangle Native(Rectangle space, Size source, Point scroll)
        {
            if (space.Width <= 0 || space.Height <= 0 || source.Width <= 0 || source.Height <= 0)
                return Rectangle.Empty;
            int dx = source.Width - space.Width, dy = source.Height - space.Height;
            return new Rectangle(space.X - (dx < 0 ? dx / 2 : Math.Min(dx, Math.Max(0, scroll.X))),
                space.Y - (dy < 0 ? dy / 2 : Math.Min(dy, Math.Max(0, scroll.Y))), source.Width, source.Height);
        }
        Rectangle Viewport
        {
            get { return new Rectangle(0, barHeight, ClientSize.Width, Math.Max(0, ClientSize.Height-barHeight)); }
        }
        Rectangle PictureArea
        {
            get { return frame == null ? Rectangle.Empty :
                actual ? Native(Viewport, frame.Size, offset) : Fit(Viewport, frame.Size); }
        }
        bool CanPan
        {
            get { return actual && frame != null && (frame.Width > Viewport.Width || frame.Height > Viewport.Height); }
        }
        void ScrollTo(Point wanted)
        {
            if (frame == null) return;
            var dest = Native(Viewport, frame.Size, wanted);
            offset = new Point(Math.Max(0, -dest.X), Math.Max(0, barHeight-dest.Y));
            Invalidate(Viewport);
        }
        void CenterFrame()
        {
            if (frame != null)
                ScrollTo(new Point((frame.Width-Viewport.Width)/2, (frame.Height-Viewport.Height)/2));
        }

        // Takes ownership immediately, even for frames queued as the form closed.
        public void Present(Bitmap image)
        {
            if (ended || IsDisposed || Disposing)
            {
                if (image != null) image.Dispose();
                return;
            }
            var old = frame;
            bool changed = old == null || image == null || old.Size != image.Size;
            frame = image;
            if (old != image) generation++;
            if (old != null && old != image) old.Dispose();
            if (!changed) { Invalidate(Rectangle.Intersect(PictureArea, Viewport)); return; }
            if (image == null) { ReleaseInput(); ResetRate(); }
            else
            {
                if (first && !desktop && Visible && !resizing && WindowState == FormWindowState.Normal)
                {
                    var work = Screen.FromControl(this).WorkingArea;
                    var fit = Fit(new Rectangle(0,0, Math.Min(frame.Width, work.Width*9/10),
                        Math.Min(frame.Height, work.Height*9/10-barHeight-(Height-ClientSize.Height))),frame.Size);
                    ClientSize = new Size(fit.Width, fit.Height+barHeight);
                    Location = new Point(work.Left+(work.Width-Width)/2, work.Top+(work.Height-Height)/2);
                }
                first = false;
                if (actual) CenterFrame();
                if (!CanPan) pan = dragging = false;
                CheckPointer();
            }
            Invalidate();
        }

        // Bound the repaint to changed pixels. Bilinear filtering also samples
        // neighbouring texels, so include a one-texel halo only when scaled.
        internal static Rectangle Damaged(Rectangle box, Rectangle viewport, Rectangle source, Size canvas)
        {
            if (box.Width <= 0 || box.Height <= 0 || canvas.Width <= 0 || canvas.Height <= 0) return Rectangle.Empty;
            if (box.Size == canvas)
            {
                source.Offset(box.Location);
                return Rectangle.Intersect(source, viewport);
            }
            double x = (double)box.Width / canvas.Width, y = (double)box.Height / canvas.Height;
            var dirty = Rectangle.FromLTRB(
                box.Left + (int)Math.Floor(Math.Max(0,source.Left-1)*x),
                box.Top + (int)Math.Floor(Math.Max(0,source.Top-1)*y),
                box.Left + (int)Math.Ceiling(Math.Min(canvas.Width,source.Right+1)*x),
                box.Top + (int)Math.Ceiling(Math.Min(canvas.Height,source.Bottom+1)*y));
            return Rectangle.Intersect(dirty, viewport);
        }

        // Called on the UI thread. The caller always owns the patch.
        public bool Patch(Bitmap patch, Point origin, Size canvas)
        {
            if (ended || IsDisposed || Disposing || patch == null || frame == null || frame == patch ||
                origin.X < 0 || origin.Y < 0 || canvas != frame.Size) return false;
            Rectangle source;
            try
            {
                Size size = patch.Size;
                if (size.Width <= 0 || size.Height <= 0 || origin.X > canvas.Width-size.Width ||
                    origin.Y > canvas.Height-size.Height) return false;
                source = new Rectangle(origin, size);
                using (Graphics g = Graphics.FromImage(frame))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.DrawImage(patch, source, 0, 0, size.Width, size.Height, GraphicsUnit.Pixel);
                }
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (System.Runtime.InteropServices.ExternalException) { return false; }
            Rectangle dirty = Damaged(PictureArea, Viewport, source, canvas);
            if (dirty.Width > 0 && dirty.Height > 0)
            {
                generation++;
                Invalidate(dirty);
            }
            return true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            var box = PictureArea;
            var dirty = Rectangle.Intersect(e.ClipRectangle, Viewport);
            if (dirty.Width > 0 && dirty.Height > 0)
            {
                if (frame == null || !box.Contains(dirty))
                    using (var b = new SolidBrush(BackColor)) g.FillRectangle(b, dirty);
                if (frame == null)
                    TextRenderer.DrawText(g, Lang.T("正在等待" + title + "画面…","Waiting for " + title + "…"), Font, Viewport,
                        Color.FromArgb(203,212,226), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                else if (box.IntersectsWith(dirty))
                {
                    var saved = g.Save();
                    g.SetClip(dirty,CombineMode.Intersect);
                    if (box.Size != frame.Size)
                    {
                        g.InterpolationMode = InterpolationMode.Bilinear;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                    }
                    g.DrawImage(frame, box, 0, 0, frame.Width, frame.Height, GraphicsUnit.Pixel);
                    g.Restore(saved);
                    if (Visible && WindowState != FormWindowState.Minimized)
                    {
                        if (meter.Draw(generation, clock.ElapsedMilliseconds) && !stats.Enabled) stats.Start();
                    }
                }
            }
            if (e.ClipRectangle.Top < barHeight) PaintBar(g);
            base.OnPaint(e);
        }

        void ResetRate()
        {
            if (ended || stats == null) return;
            stats.Stop();meter.Clear();refresh=0;
        }
        Rectangle Tool(int index)
        {
            int x=index==1?271:index==2?194:index==3?137:83;
            int w=index==1?76:index==2?46:index==3?50:71;
            return new Rectangle(ClientSize.Width-Px(x),Px(8),Px(w),Px(32));
        }
        int ToolAt(Point p)
        {
            if (p.Y >= barHeight || p.Y < 0) return 0;
            for (int i=1;i<=4;i++)
                if ((i!=3 || CanPan) && Tool(i).Contains(p)) return i;
            return 0;
        }
        static void Pill(Graphics g, Color fill, RectangleF r, float radius)
        {
            using(var p=new GraphicsPath())
            using(var brush=new SolidBrush(fill))
            {
                float d=radius*2;
                p.AddArc(r.Left,r.Top,d,d,180,90);p.AddArc(r.Right-d,r.Top,d,d,270,90);
                p.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);p.AddArc(r.Left,r.Bottom-d,d,d,90,90);
                p.CloseFigure();g.FillPath(brush,p);
            }
        }
        static void Label(Graphics g,string text,Font font,Color color,float x,float width,bool center)
        {
            using(var b=new SolidBrush(color))
            using(var f=new StringFormat(StringFormatFlags.NoWrap))
            {
                f.Alignment=center?StringAlignment.Center:StringAlignment.Near;
                f.LineAlignment=StringAlignment.Center;f.Trimming=StringTrimming.EllipsisCharacter;
                g.DrawString(text,font,b,new RectangleF(x,0,width,48),f);
            }
        }
        void PaintBar(Graphics g)
        {
            var saved=g.Save();
            g.FillRectangle(Brushes.White,0,0,ClientSize.Width,barHeight);
            g.ScaleTransform(dpi,dpi);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            float w=ClientSize.Width/dpi;
            var ink=Color.FromArgb(26,33,46);
            var blue=Color.FromArgb(0,99,208);
            var grey=Color.FromArgb(83,96,117);
            Pill(g,frame==null?Color.Silver:entered?Color.FromArgb(0,165,113):blue,new RectangleF(14,20,8,8),4);
            Label(g,title,heading,ink,28,Lang.English?110:70,false);
            string metric = frame == null ? Lang.T("等待画面","Waiting") : w < 577
                ? frame.Width + "×" + frame.Height + " · " + refresh + Lang.T("帧/秒"," fps")
                : frame.Width + " × " + frame.Height + "   ·   " + refresh + Lang.T(" 帧/秒"," fps");
            float metricX = Lang.English ? 140 : (w < 577 ? 91 : 104);
            Label(g,returning?Lang.T("松手送回副机","Release to return"):metric,body,returning?blue:grey,metricX,Math.Min(197,w-277-metricX),false);
            if(w>795){
                string tip=pan?Lang.T("拖动画面，点「平移」恢复控制","Drag to pan; click Pan to resume control"):!Focused?Lang.T("点击画面即可操作","Click inside to control"):
                    side<0?Lang.T("移入画面即可操作","Move pointer inside to control"):Lang.T("拖动标题栏到"+Lang.Sides[side]+"可送回副机","Drag title bar to "+Lang.Edges[side]+" edge to return");
                Label(g,tip,body,grey,300,w-579,true);
            }
            Pill(g,Color.FromArgb(239,242,247),new RectangleF(w-273,6,127,36),10);
            for(int i=1;i<=4;i++){
                if(i==3&&!CanPan)continue;
                var r=Tool(i);
                float x=r.Left/dpi,bw=r.Width/dpi;
                bool on=i==1?!actual:i==2?actual:i==3&&pan;
                if(on||hover==i||i==4||i==3)
                    Pill(g,on?(i==3?blue:Color.White):hover==i?Color.FromArgb(214,230,255):Color.FromArgb(235,243,255),
                        new RectangleF(x,8,bw,32),8);
                Label(g,i==1?Lang.T("适应窗口","Fit"):i==2?"1:1":i==3?Lang.T("平移","Pan"):Lang.T("退出 F12","Exit F12"),body,
                    i==3&&on?Color.White:on||i>2||hover==i?blue:grey,x,bw,true);
            }
            g.Restore(saved);
        }

        bool Ready
        {
            get { return !ended && !resizing && Visible && Focused && ActiveForm == this &&
                WindowState != FormWindowState.Minimized && !Disposing && !IsDisposed; }
        }

        void RedrawBar()
        {
            if (!ended && IsHandleCreated) Invalidate(new Rectangle(0, 0, ClientSize.Width, barHeight));
        }

        bool Track(Point client)
        {
            Point p;
            if (!Ready || pan || pressed != 0 || !Viewport.Contains(client) || !Map(PictureArea, client, out p))
            {
                ReleaseInput();
                return false;
            }
            if (!entered)
            {
                entered = true;
                last = p;
                send(Op.Enter, p.X, p.Y, 1, 0);
                RedrawBar();
            }
            else if (p != last)
            {
                last = p;
                send(Op.Move, p.X, p.Y, 0, 0);
            }
            return entered;
        }

        void CheckPointer()
        {
            if (Ready) Track(PointToClient(Cursor.Position));
            else ReleaseInput();
        }

        void ReleaseInput()
        {
            if (!entered) return;
            entered = false;
            buttons = 0;
            send(Op.Leave, 0, 0, 0, 0);
            RedrawBar();
        }

        protected override void OnActivated(EventArgs e) { base.OnActivated(e); CheckPointer(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); CheckPointer(); RedrawBar(); }
        protected override void OnLostFocus(EventArgs e) { ReleaseInput(); base.OnLostFocus(e); RedrawBar(); }
        protected override void OnDeactivate(EventArgs e)
        {
            caption=returning=dragging=false;pressed=0;
            ReleaseInput();base.OnDeactivate(e);
        }
        protected override void OnResizeBegin(EventArgs e)
        {
            resizing=true;first=false;ReleaseInput();base.OnResizeBegin(e);
        }
        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            bool sendBack=caption&&moved&&returning&&WindowState==FormWindowState.Normal&&Bounds.Location!=initialBounds.Location
                &&NearReturnEdge(side,SystemInformation.VirtualScreen,origin,Cursor.Position,dpi);
            resizing=returning=false;RedrawBar();
            if(sendBack && IsHandleCreated)
            {
                // Let the system complete Aero Snap before deciding. A maximize,
                // double click, plain resize or cancelled move never ends viewing.
                BeginInvoke(new Action(delegate{
                    if(!ended&&Ready&&WindowState==FormWindowState.Normal&&
                        !Bounds.Contains(Screen.FromControl(this).WorkingArea))Close();
                }));
            }
            else CheckPointer();
        }
        protected override void OnResize(EventArgs e)
        {
            ReleaseInput();
            if(WindowState==FormWindowState.Minimized)ResetRate();
            if(!CanPan)pan=dragging=false;
            if(actual&&frame!=null)ScrollTo(offset);
            base.OnResize(e);
        }
        protected override void OnVisibleChanged(EventArgs e)
        {
            if(!Visible){ReleaseInput();ResetRate();}
            base.OnVisibleChanged(e);
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e);CheckPointer(); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging)
            {
                ScrollTo(new Point(startOffset.X+grab.X-e.X,startOffset.Y+grab.Y-e.Y));
                return;
            }
            int tool=ToolAt(e.Location);
            if(tool!=hover){hover=tool;RedrawBar();}
            Cursor=tool!=0?Cursors.Hand:pan?Cursors.SizeAll:Cursors.Default;
            if(pressed==0)Track(e.Location);
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            hover=0;ReleaseInput();RedrawBar();base.OnMouseLeave(e);
        }

        static int Which(MouseButtons button)
        {
            return button==MouseButtons.Left?0:button==MouseButtons.Right?1:
                button==MouseButtons.Middle?2:-1;
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (ActiveForm==this && !Focused && Visible) Focus();
            if (!Ready) return;
            if (e.Y<barHeight)
            {
                ReleaseInput();
                if(e.Button==MouseButtons.Left)pressed=ToolAt(e.Location);
                return;
            }
            if (pan)
            {
                if(e.Button==MouseButtons.Left&&CanPan){dragging=true;grab=e.Location;startOffset=offset;}
                return;
            }
            int id=Which(e.Button);
            if (id<0||!Track(e.Location))return;
            buttons|=1<<id;
            send(Op.Button,id,1,0,0);
        }
        void UseTool(int action)
        {
            ReleaseInput();
            if(action==4){Close();return;}
            if(action==3){pan=CanPan&&!pan;}
            else{
                bool native=action==2;
                if(native&&!actual)CenterFrame();
                actual=native;pan=false;
            }
            Invalidate();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if(e.Button==MouseButtons.Left)
            {
                dragging=false;
                int action=pressed;pressed=0;
                if(action!=0&&Ready&&action==ToolAt(e.Location)){UseTool(action);return;}
            }
            int id=Which(e.Button);
            if(id>=0&&(buttons&(1<<id))!=0&&Track(e.Location))
            {
                buttons&=~(1<<id);
                send(Op.Button,id,0,0,0);
            }
            base.OnMouseUp(e);
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if(!Capture){pressed=0;dragging=false;if(buttons!=0)ReleaseInput();}
            base.OnMouseCaptureChanged(e);
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (pan && Ready && Viewport.Contains(e.Location))
            {
                int d=Px(48)*e.Delta/120;
                ScrollTo((ModifierKeys&Keys.Shift)!=0?new Point(offset.X-d,offset.Y):new Point(offset.X,offset.Y-d));
            }
            else if(Track(e.Location))send(Op.Wheel,e.Delta,0,0,0);
            else base.OnMouseWheel(e);
        }
        // Handle key-down before WinForms converts Tab and navigation keys to
        // dialog commands. Consumed messages are never dispatched a second time.
        public override bool PreProcessMessage(ref Message m)
        {
            bool down = m.Msg == 0x100 || m.Msg == 0x104;
            if ((down || m.Msg == 0x101 || m.Msg == 0x105) && ForwardKey(ref m, down)) return true;
            return base.PreProcessMessage(ref m);
        }

        bool ForwardKey(ref Message m, bool down)
        {
            if (!Ready || m.HWnd != Handle) return false;
            int vk = (int)(m.WParam.ToInt64() & 255);
            if (vk == (int)Keys.F12)
            {
                if (down) Close();
                return true;
            }
            if (!entered || vk == 91 || vk == 92 || vk == 229 ||
                (vk == (int)Keys.F4 && (ModifierKeys & Keys.Alt) != 0)) return false;
            CheckPointer();
            if (!entered) return false;
            int key = vk | (int)((m.LParam.ToInt64() >> 24) & 1) * 256;
            send(Op.Key, key, down ? 1 : 0, 0, 0);
            return true;
        }

        void Finish()
        {
            if (ended) return;
            ended = true;
            ReleaseInput();
            if (frame != null) { frame.Dispose(); frame = null; }
            if (stop != null) stop();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            Finish();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Finish();
                heading.Dispose();
                body.Dispose();
                stats.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
