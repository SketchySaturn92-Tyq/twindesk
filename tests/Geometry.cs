using System;
using System.Drawing;
using TwinDesk;
internal static class Geometry
{
    static void Assert(bool ok,string scenario)
    {
        if(!ok)throw new Exception("Position error in "+scenario);
    }
    public static void Main()
    {
        int count=0;
        var monitors=new[]{new Rectangle(0,0,2560,1440),new Rectangle(-1920,0,4480,1440),new Rectangle(0,-1080,1920,2160),new Rectangle(0,0,1366,768)};
        foreach(var a in monitors)foreach(var b in monitors)for(int side=0;side<4;side++)for(int n=1;n<10;n++)
        {
            var start=new Point(side==0?a.Left:side==1?a.Right-1:a.Left+a.Width*n/10,
                side==2?a.Top:side==3?a.Bottom-1:a.Top+a.Height*n/10);
            Assert(Positions.AtEdge(side,a,start),"edge");
            var p=Positions.Enter(side,a,start,b);
            Assert(b.Contains(p),"entry");
            Assert(!Positions.Back(side,b,p.X,p.Y),"no bounce");
            Assert(Positions.Back(side,b,p.X+(side==0?12:side==1?-12:0),p.Y+(side==2?12:side==3?-12:0)),"return");
            var back=Positions.Enter(side^1,b,p,a);
            Assert(a.Contains(back)&&Math.Abs(back.X-start.X)<=8&&Math.Abs(back.Y-start.Y)<=8,"different resolutions");
            count++;
        }
        Assert(Positions.Map(52,52,100,-40,500)==-40,"left");
        Assert(Positions.Map(151,52,100,-40,500)==459,"right");
        Assert(Positions.Map(192,52,100,-40,500)==459,"clamp");
        Assert(!Positions.AtEdge(0,monitors[0],new Point(0,1)),"corners");
        Console.WriteLine("PASS "+count+" four-way crossings with mixed display sizes, origin offsets, edge and crop mapping");
    }
}
