using System;
using System.IO;
using System.Drawing;
using System.Net.Sockets;
using System.Diagnostics;
using System.Threading;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TwinDesk
{
    // Only exists during an approved sharing session. All input goes through
    // normal Windows desktop APIs at the interactive user's integrity level.
    internal sealed class DesktopInput : ILocalPointer
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Mouse { public int x,y,data,flags,time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct Keyboard { public ushort vk,scan; public int flags,time; public IntPtr extra; }
        [StructLayout(LayoutKind.Explicit)]
        struct Data { [FieldOffset(0)] public Mouse mouse; [FieldOffset(0)] public Keyboard key; }
        [StructLayout(LayoutKind.Sequential)]
        struct Input { public int type; public Data data; }
        [DllImport("user32.dll")] static extern uint SendInput(uint n, Input[] data, int size);
        readonly HashSet<int> held=new HashSet<int>();
        readonly bool[] mouse=new bool[3];
        readonly Input[] one=new Input[1];
        public static PointerMarker Marker;
        readonly int size=Marshal.SizeOf(typeof(Input));
        public Rectangle Area {get{return SystemInformation.VirtualScreen;}}
        public void Move(int x,int y)
        {
            Rectangle area=Area;
            if(!area.Contains(x,y))return;
            // Use a normal pointer movement event so Windows can restore a
            // hidden cursor.  Map the centre of the pixel across all monitors.
            int nx=(int)(((long)(x-area.Left)*65536+32768)/area.Width);
            int ny=(int)(((long)(y-area.Top)*65536+32768)/area.Height);
            one[0]=new Input{data=new Data{mouse=new Mouse{x=nx,y=ny,flags=0xC001}}};
            if(SendInput(1,one,size)!=1)Cursor.Position=new Point(x,y);
            var mark=Marker;if(mark!=null)mark.Move(x,y);
        }
        void SendMouse(int flags,int delta)
        {
            one[0]=new Input{data=new Data { mouse=new Mouse{flags=flags,data=delta} }};
            SendInput(1,one,size);
        }
        public void Wheel(int delta) { SendMouse(2048, Math.Max(-14400,Math.Min(delta,14400))); }
        public void Button(int button,bool down)
        {
            if(button<0||button>2||mouse[button]==down)return;
            mouse[button]=down;
            SendMouse((down?2:4)<<(button*2),0);
        }
        public void Key(int code,bool down)
        {
            int vk=code&255;
            if(code<0||code>511 || vk<8 || vk==91 || vk==92 || vk==231) return;
            if(down)held.Add(code);else if(!held.Remove(code))return;
            one[0]=new Input{type=1,data=new Data{key=new Keyboard{vk=(ushort)vk,flags=(code>>8)|(down?0:2)}}};
            SendInput(1,one,size);
        }
        public void Release()
        {
            var mark=Marker;if(mark!=null)mark.Hide();
            for(int i=0;i<3;i++)if(mouse[i])Button(i,false);
            foreach(int k in new List<int>(held))Key(k,false);
            
        }
        public void Dispose(){Release();}
    }

}
