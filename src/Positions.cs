using System;
using System.Drawing;
namespace TwinDesk
{
    internal static class Positions
    {
        public static int Limit(int x,int min,int max){return Math.Max(min,Math.Min(max,x));}
        public static int Map(int x,int from,int length,int to,int target)
        {
            double v=(double)Limit(x-from,0,length-1)/Math.Max(length-1,1);
            return to+(int)Math.Round(v*(target-1));
        }
        public static Point Enter(int side,Rectangle a,Point p, Rectangle b)
        {
            int x=Map(p.X,a.Left,a.Width,b.Left,b.Width),y=Map(p.Y,a.Top,a.Height,b.Top,b.Height);
            switch(side){
                case 0:x=b.Right-8;break;
                case 1:x=b.Left+7;break;
                case 2:y=b.Bottom-8;break;
                default:y=b.Top+7;break;
            }
            return new Point(x,y);
        }
        public static bool AtEdge(int side,Rectangle r,Point p)
        {
            if(!r.Contains(p))return false;
            if(side<2 && (p.Y<r.Top+12||p.Y>=r.Bottom-12))return false;
            if(side>=2 && (p.X<r.Left+12||p.X>=r.Right-12))return false;
            switch(side){
                case 0:return p.X==r.Left;
                case 1:return p.X==r.Right-1;
                case 2:return p.Y==r.Top;
                default:return p.Y==r.Bottom-1;
            }
        }
        public static bool Back(int side, Rectangle area,double x,double y)
        {
            switch(side){
                case 0:return x>=area.Right+2;
                case 1:return x<area.Left-2;
                case 2:return y>=area.Bottom+2;
                default:return y<area.Top-2;
            }
        }
    }
}
