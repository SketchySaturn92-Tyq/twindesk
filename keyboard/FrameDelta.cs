using System;
using System.Drawing;
using System.IO;

namespace TwinDesk
{
    // Whole pictures are unmodified JPEGs. In v5 a patch identifies its
    // required acknowledged canvas and is independently range-checked.
    internal static class FrameDelta
    {
        const int Header=16, Limit=1048576;
        static void Put(byte[] b,int i,int value){b[i]=(byte)value;b[i+1]=(byte)(value>>8);}
        static int Get(byte[] b,int i){return b[i]|b[i+1]<<8;}
        internal static bool Fits(int w,int h)
        {
            return w>0&&h>0&&w<=ShareSource.MaxDimension&&h<=ShareSource.MaxDimension&&(long)w*h<=ShareSource.MaxPixels;
        }
        public static byte[] Pack(byte[] bytes,Point origin,Size size,int basis)
        {
            if(bytes.Length>Limit-Header||basis<1||!Fits(size.Width,size.Height)||
                origin.X<0||origin.Y<0||origin.X>=size.Width||origin.Y>=size.Height)return null;
            var data=new byte[Header+bytes.Length];
            data[0]=76;data[1]=80;data[2]=68;data[3]=5;
            Put(data,4,origin.X);Put(data,6,origin.Y);Put(data,8,size.Width);Put(data,10,size.Height);
            Put(data,12,basis);Put(data,14,basis>>16);
            Buffer.BlockCopy(bytes,0,data,Header,bytes.Length);
            return data;
        }
        public static Bitmap Decode(byte[] data,int seq,bool deltas,out Point origin,out Size canvas,out int basis)
        {
            origin=Point.Empty;canvas=Size.Empty;basis=0;
            if(data==null||data.Length<Header||data.Length>Limit||seq<1)throw new InvalidDataException();
            if(data[0]==255)return LiveImage.Decode(data);
            if(!deltas||data[0]!=76||data[1]!=80||data[2]!=68||data[3]!=5)throw new InvalidDataException();
            origin=new Point(Get(data,4),Get(data,6));canvas=new Size(Get(data,8),Get(data,10));
            basis=Get(data,12)|(Get(data,14)<<16);
            if(basis<1||seq<=basis||seq-basis>2||!Fits(canvas.Width,canvas.Height)||
                origin.X>=canvas.Width||origin.Y>=canvas.Height)throw new InvalidDataException();
            var jpeg=new byte[data.Length-Header];
            Buffer.BlockCopy(data,Header,jpeg,0,jpeg.Length);
            Bitmap image=LiveImage.Decode(jpeg);
            if(origin.X+image.Width>canvas.Width||origin.Y+image.Height>canvas.Height){
                image.Dispose();throw new InvalidDataException();
            }
            return image;
        }
        // At most two pictures are outstanding. When the penultimate picture
        // is skipped, the latest patch includes BOTH sets of changes.
        public static Rectangle Region(Rectangle next,Rectangle previous,Size size,int outstanding,int nativeRun)
        {
            var full=new Rectangle(Point.Empty,size);
            if(nativeRun<=outstanding||outstanding<0||outstanding>1||next.IsEmpty||
                (outstanding!=0&&previous.IsEmpty))return full;
            var area=outstanding==0?next:Rectangle.Union(next,previous);
            if(!full.Contains(area)||(long)area.Width*area.Height*4>=(long)size.Width*size.Height*3)return full;
            return area;
        }
    }
}
