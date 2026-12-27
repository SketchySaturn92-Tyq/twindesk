using System;
using System.Drawing;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using TwinDesk;
internal static class MarkerChecks
{
    [StructLayout(LayoutKind.Sequential)]struct Rect{public int L,T,R,B;}
    [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr w,out Rect r);
    [DllImport("user32.dll")]static extern bool IsWindowVisible(IntPtr w);
    [DllImport("user32.dll")]static extern int GetWindowLong(IntPtr w,int n);
    [STAThread]public static int Main()
    {
        Application.EnableVisualStyles();
        using(var mark=new PointerMarker())
        {
            // Exercise only our own overlay. No actual mouse or keyboard actions.
            var rect=SystemInformation.VirtualScreen;
            int x=rect.Left+rect.Width-92, y=rect.Top+rect.Height-68;
            for(int i=0;i<400;i++)mark.Move(x-i%2,y);
            mark.Move(x,y);
            Application.DoEvents();
            Rect r;
            if(!IsWindowVisible(mark.Handle)||!GetWindowRect(mark.Handle,out r)||x<=r.L||x>=r.R||y<=r.T||y>=r.B)return 1;
            int style=GetWindowLong(mark.Handle,-20);
            if((style&0x08080020)!=0x08080020)return 2;
            Console.WriteLine("PASS visible pointer marker, coalescing, top-layer nonactivating click-through, size {0}x{1}",r.R-r.L,r.B-r.T);
            mark.Hide();Application.DoEvents();
            if(IsWindowVisible(mark.Handle))return 3;
            Console.WriteLine("PASS marker hidden after release");
        }
        return 0;
    }
}
