using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TwinDesk
{
    // The only place that owns a cursor clip and a ShowCursor decrement.
    // The four decorative strips remain separate, non-activating windows.
    internal sealed class MousePad : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Rect {
            internal int Left,Top,Right,Bottom;
            internal Rectangle Value{get{return Rectangle.FromLTRB(Left,Top,Right,Bottom);}}
        }
        [DllImport("user32.dll")] static extern bool GetClipCursor(out Rect clip);
        [DllImport("user32.dll")] static extern bool ClipCursor(ref Rect clip);
        [DllImport("user32.dll", EntryPoint="ClipCursor")] static extern bool Unclip(IntPtr none);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] static extern IntPtr SetCursor(IntPtr cursor);
        Bitmap tile;
        Rect limit;
        Rectangle middle;
        bool clipped;
        IntPtr window;
        public bool Hidden{get;private set;}
        public Point Center{get;private set;}

        internal static Rectangle Place(Rectangle monitor,Point origin,int side)
        {
            // Keep the tiny movement surface adjacent to the crossing edge.
            int w=Math.Min(512,monitor.Width-32), h=Math.Min(512,monitor.Height-32);
            if(w<64||h<64)return Rectangle.Empty;
            var r=Rectangle.Inflate(monitor,-16,-16);
            int x=Positions.Limit(origin.X-w/2,r.Left,r.Right-w);
            int y=Positions.Limit(origin.Y-h/2,r.Top,r.Bottom-h);
            if(side==0)x=r.Left;
            if(side==1)x=r.Right-w;
            if(side==2)y=r.Top;
            if(side==3)y=r.Bottom-h;
            return new Rectangle(x,y,w,h);
        }
        public bool Acquire(Form owner,Rectangle monitor,Point origin,int side,Rectangle desktop,IntPtr expectedFocus)
        {
            Rect prior;
            var bounds=Place(monitor,origin,side);
            if(bounds.IsEmpty||clipped||Hidden||!GetClipCursor(out prior)||!prior.Value.Contains(desktop))return false;
            if(tile==null||tile.Size!=bounds.Size){
                if(tile!=null)tile.Dispose();
                tile=new Bitmap(bounds.Width,bounds.Height,PixelFormat.Format32bppPArgb);
                // 1/255 uniform alpha: hit-testable even on the outermost pixel.
                using(var g=Graphics.FromImage(tile))g.Clear(Color.FromArgb(1,0,0,0));
            }
            window=owner.Handle;
            // The foreground may still belong to the program the user left.
            // While waiting for natural mouse activation, handle only events
            // delivered to the hit-tested pad. Never hook another app's input.
            if(expectedFocus==IntPtr.Zero||GetForegroundWindow()!=expectedFocus)return false;
            if(!Glow.Apply(window,bounds,tile,255))return false;
            Center=new Point(bounds.Left+bounds.Width/2,bounds.Top+bounds.Height/2);
            limit=new Rect{Left=bounds.Left+8,Top=bounds.Top+8,Right=bounds.Right-8,Bottom=bounds.Bottom-8};
            middle=Rectangle.Inflate(bounds,-bounds.Width/4,-bounds.Height/4);
            if(WindowFromPoint(Center)!=window||GetForegroundWindow()!=expectedFocus)return false;
            if(!GetClipCursor(out prior)||!prior.Value.Contains(desktop))return false;
            Cursor.Hide();Hidden=true;SetCursor(IntPtr.Zero);
            if(!ClipCursor(ref limit))return false;
            clipped=true;
            Cursor.Position=Center;
            SetCursor(IntPtr.Zero);
            return StillOurs(window);
        }
        public bool Inside(Point point){return clipped&&limit.Value.Contains(point);}
        public bool NearLimit(Point point){return !middle.Contains(point);}
        public bool StillOurs(IntPtr hwnd)
        {
            Rect r;
            if(!clipped||!Hidden||window!=hwnd||!GetClipCursor(out r)||r.Value!=limit.Value)return false;
            Point p=Cursor.Position;
            return Inside(p)&&WindowFromPoint(p)==hwnd;
        }
        public void Release(Point destination)
        {
            Rect r;
            if(clipped){
                // Do not erase a new foreground application's own confinement.
                if(!GetClipCursor(out r)||r.Value==limit.Value)Unclip(IntPtr.Zero);
                clipped=false;
            }
            if(Hidden){
                Hidden=false;
                try{
                    if(GetForegroundWindow()==window||WindowFromPoint(Cursor.Position)==window)SetCursor(Cursors.Default.Handle);
                    Cursor.Position=destination;
                }finally{Cursor.Show();}
            }
            window=IntPtr.Zero;
        }
        public void Dispose()
        {
            if(clipped||Hidden)Release(Cursor.Position);
            if(tile!=null){tile.Dispose();tile=null;}
        }
    }
}
