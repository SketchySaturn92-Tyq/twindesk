using System;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using TwinDesk;

// Synthetic control events in an off-screen, non-activating form. No input
// injection, tray service, network access or pointer positioning.
internal static class MotionChecks
{
    sealed class OffScreen : Form
    {
        protected override bool ShowWithoutActivation {get{return true;}}
    }

    const BindingFlags Fields=BindingFlags.Instance|BindingFlags.NonPublic;
    static void Require(bool test,string message)
    {
        if(!test)throw new Exception(message);
    }
    static void Pointer(Control c,string method,int x,int y)
    {
        c.GetType().GetMethod(method,Fields).Invoke(c,new object[]{
            new MouseEventArgs(MouseButtons.Left,1,x,y,0)});
    }
    static RectangleF Bounds(ScreenMap map,string field)
    {
        object pose=typeof(ScreenMap).GetField(field,Fields).GetValue(map);
        return (RectangleF)pose.GetType().GetProperty("Bounds",Fields).GetValue(pose,null);
    }
    static void Wait(MapControl c)
    {
        var watch=Stopwatch.StartNew();
        while(c.Moving&&watch.ElapsedMilliseconds<1000){
            Application.DoEvents();Thread.Sleep(3);
        }
        Require(!c.Moving,"animation did not idle");
    }
    static void TestSpring()
    {
        var a=new MapSpring();var b=new MapSpring();
        a.Target=b.Target=210;
        for(int i=0;i<6;i++)a.Advance(.016f,36);
        b.Advance(.096f,36);
        Require(Math.Abs(a.Value-b.Value)<.01f,"variable frame rate changed motion");
        Require(a.Value>0&&a.Value<210,"spring skipped interpolation");
        a.Target=0;
        Require(!a.Advance(1,36)&&a.Value==0,"reduced motion did not settle");
    }
    [STAThread] public static int Main()
    {
        try { TestSpring();TestMap();return 0; }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
    static void TestMap()
    {
        using(var form=new OffScreen{StartPosition=FormStartPosition.Manual,Location=new Point(-30000,-30000),
            ShowInTaskbar=false,ClientSize=new Size(830,515)})
        using(var map=new ScreenMap{Size=new Size(408,206),Side=0})
        using(var pick=new DirectionPicker{Bounds=new Rectangle(0,425,320,38)})
        {
            int changes=0;
            map.Choose=pick.Choose=delegate(int side){map.Side=pick.Side=side;changes++;};
            form.Controls.Add(map);form.Controls.Add(pick);
            form.Show();Application.DoEvents();
            Pointer(map,"OnMouseDown",81,67);
            Pointer(map,"OnMouseUp",82,68);
            Require(changes==0,"click moved screen");
            Pointer(map,"OnMouseDown",81,67);
            var before=Bounds(map,"guest");
            for(int x=90;x<331;x+=3){
                Pointer(map,"OnMouseMove",x,88);
                var now=Bounds(map,"guest");
                float dx=now.Left+now.Width*(81-before.Left)/before.Width-x;
                float dy=now.Top+now.Height*(67-before.Top)/before.Height-88;
                Require(Math.Abs(dx)<.01f&&Math.Abs(dy)<.01f,"cursor drift across center");
                if(x%12==0){Application.DoEvents();Thread.Sleep(3);}
            }
            Require(changes==0,"committed during drag");
            Wait(map);
            Require(Bounds(map,"host").X<20,"host did not reflow while dragging");
            Pointer(map,"OnMouseUp",330,88);Wait(map);Wait(pick);
            Require(changes==1&&map.Side==1&&pick.Side==1,"right");
            Pointer(map,"OnMouseDown",309,92);
            Pointer(map,"OnMouseMove",180,35);
            Pointer(map,"OnMouseUp",180,35);Wait(map);
            Require(map.Side==2,"top");
            Pointer(map,"OnMouseDown",180,54);
            Pointer(map,"OnMouseMove",180,158);
            Pointer(map,"OnMouseUp",180,158);Wait(map);
            Require(map.Side==3,"bottom");
            Pointer(map,"OnMouseDown",180,151);
            Pointer(map,"OnMouseMove",80,95);
            Pointer(map,"OnMouseUp",-1,95);Wait(map);
            Require(changes==3&&map.Side==3,"outside drop changed placement");
            map.Size=new Size(612,309);
            Pointer(map,"OnMouseDown",270,226);
            Pointer(map,"OnMouseMove",120,143);
            Pointer(map,"OnMouseUp",120,143);Wait(map);
            Require(changes==4&&map.Side==0,"left at 150%");
            Pointer(map,"OnMouseDown",149,138);
            Pointer(map,"OnMouseMove",445,138);
            map.Capture=false;Wait(map);
            Require(changes==4&&map.Side==0,"capture loss committed");
            Pointer(pick,"OnMouseMove",90,18);Pointer(pick,"OnMouseMove",300,18);
            Pointer(pick,"OnMouseDown",300,18);Wait(pick);Wait(map);
            Require(changes==5&&map.Side==3,"picker did not change map");
            Require(Math.Abs(Bounds(map,"guest").Width-121)<.01f,"vertical pose size");
            Console.WriteLine("PASS click, grip, host reflow, four drops, cancellation, DPI, picker, spring and idle");
        }
    }
}
