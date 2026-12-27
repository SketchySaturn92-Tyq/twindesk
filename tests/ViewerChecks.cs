using System;
using System.Drawing;
using System.Windows.Forms;
using System.Reflection;
using TwinDesk;

// Synthetic geometry and disposal checks only. No windows shown or real input.
internal static class ViewerChecks
{
    static void Check(bool value, string label)
    {
        if (!value) throw new Exception(label);
    }

    static bool Disposed(Bitmap image)
    {
        try { return image.Width <= 0; }
        catch (ArgumentException) { return true; }
        catch (ObjectDisposedException) { return true; }
    }

    static void Geometry()
    {
        Rectangle area = new Rectangle(0, 44, 800, 600);
        Rectangle box = Viewer.Fit(area, new Size(1920, 1080));
        Check(box == new Rectangle(0, 119, 800, 450), "wide letterbox");
        Check(Viewer.Fit(area, new Size(600, 1200)) == new Rectangle(250, 44, 300, 600), "portrait bars");
        Check(Viewer.Fit(area, Size.Empty).IsEmpty && Viewer.Fit(Rectangle.Empty, box.Size).IsEmpty, "empty area");
        Point q;
        Check(!Viewer.Map(box, new Point(10, 20), out q), "toolbar included");
        Check(!Viewer.Map(box, new Point(10, 118), out q), "upper bar included");
        Check(!Viewer.Map(box, new Point(10, 569), out q), "lower bar included");
        Check(!Viewer.Map(box, new Point(800, 250), out q), "outside right");
        Check(Viewer.Map(box, new Point(0, 119), out q) && q == Point.Empty, "first pixel");
        Check(Viewer.Map(box, new Point(799, 568), out q) && q == new Point(65535, 65535), "last pixel");
        Check(Viewer.Map(new Rectangle(1, 3, 101, 101), new Point(51, 53), out q) &&
            q == new Point(32768, 32768), "center rounding");
        Check(Viewer.Map(new Rectangle(0, 0, 1, 1), Point.Empty, out q) && q == Point.Empty, "tiny viewport");
        int prev = -1;
        for (int i = 0; i < box.Width; ++i)
        {
            Check(Viewer.Map(box, new Point(i, 125), out q) && q.X > prev, "coordinate progression");
            prev = q.X;
        }
        Console.WriteLine("PASS viewer zoom, bars, coordinates and endpoints");
    }

    static void NativeView()
    {
        var area = new Rectangle(0,48,600,320);
        var large = new Size(1920,1080);
        var crop = Viewer.Native(area, large, new Point(660,380));
        Check(crop == new Rectangle(-660,-332,1920,1080),"native pixel crop");
        Check(Viewer.Native(area, large, new Point(-5,-4)).Location==area.Location, "near pan bounds");
        var end = Viewer.Native(area, large, new Point(9999,9999));
        Check(end.Right==area.Right && end.Bottom==area.Bottom, "far pan bounds");
        Check(Viewer.Native(area,new Size(120,80),Point.Empty)==new Rectangle(240,168,120,80),"small source centered");
        Point q;
        Check(Viewer.Map(end,new Point(599,367),out q)&&q==new Point(65535,65535),"last source pixel");
        var desktop = new Rectangle(-1280,-90,3200,1170);
        var middle = new Point(400,500);
        Check(Viewer.NearReturnEdge(0,desktop,middle,new Point(-1276,506),1),"left edge");
        Check(Viewer.NearReturnEdge(1,desktop,middle,new Point(1918,516),1),"right edge");
        Check(Viewer.NearReturnEdge(2,desktop,middle,new Point(402,-67),1.25f),"top deliberate return band");
        Check(Viewer.NearReturnEdge(3,desktop,middle,new Point(405,1078),1),"bottom edge");
        Check(!Viewer.NearReturnEdge(2,desktop,middle,new Point(402,-90),1),"maximize band");
        Check(!Viewer.NearReturnEdge(1,desktop,middle,new Point(1918,-89),1),"snap corner");
        Check(!Viewer.NearReturnEdge(1,desktop,new Point(1914,501),new Point(1918,501),1),"accidental nudge");
        Check(!Viewer.NearReturnEdge(-1,desktop,middle,new Point(1918,506),1),"side not set");
        Console.WriteLine("PASS native pan, source endpoints, return sides, maximize and corner guards");
    }

    static void RefreshRate()
    {
        var count = new Viewer.PaintMeter();
        count.Draw(1,100); count.Draw(1,300); count.Draw(4,480);
        Check(count.Count(550)==2, "toolbar repaint or skipped frame counted");
        Check(count.Count(1100)==1 && count.Count(1480)==0,"frozen content must show zero");
        count.Draw(4,1490);
        Check(count.Count(1500)==0,"old image repaint counted");
        count.Draw(8,1600);count.Clear();
        Check(count.Count(1600)==0,"hidden window retained rate");
        Console.WriteLine("PASS real paint rate, duplicate redraw and idle decay");
    }

    static void Render()
    {
        int sent=0;
        var flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var tool=typeof(Viewer).GetMethod("UseTool",flags);
        var paint=typeof(Viewer).GetMethod("OnPaint",flags);
        var timer=typeof(Viewer).GetField("stats",flags);
        using(var v=new Viewer(false,delegate{sent++;},null))
        {
            v.ReturnSide=0;
            v.ClientSize=new Size(700,448);
            var image=new Bitmap(1200,800);
            using(var g=Graphics.FromImage(image))g.Clear(Color.FromArgb(42,112,180));
            image.SetPixel(250,200,Color.Fuchsia);
            image.SetPixel(949,599,Color.Cyan);
            v.Present(image);
            tool.Invoke(v,new object[]{2});
            using(var result=new Bitmap(v.ClientSize.Width,v.ClientSize.Height))
            using(var g=Graphics.FromImage(result))
            using(var args=new PaintEventArgs(g,v.ClientRectangle))
            {
                paint.Invoke(v,new object[]{args});
                Check(result.GetPixel(0,48).ToArgb()==Color.Fuchsia.ToArgb(),"native first visible pixel");
                Check(result.GetPixel(699,447).ToArgb()==Color.Cyan.ToArgb(),"native last visible pixel");
                Check(result.GetPixel(1,3).ToArgb()==Color.White.ToArgb(),"image covered local toolbar");
                tool.Invoke(v,new object[]{3});
                paint.Invoke(v,new object[]{args});
                tool.Invoke(v,new object[]{1});
                paint.Invoke(v,new object[]{args});
                Check(result.GetPixel(0,48).ToArgb()==v.BackColor.ToArgb(),"fit did not restore letterbox");
            }
            Check(!v.IsHandleCreated && !v.Visible && sent==0,"hidden paint generated input");
            Check(!((Timer)timer.GetValue(v)).Enabled,"hidden paint must not start rate timer");
        }
        Console.WriteLine("PASS hidden render, 1:1, toolbar clipping and fit switch");
    }

    static void Patches()
    {
        var viewport = new Rectangle(0,48,700,400);
        var canvas = new Size(1200,800);
        var box = Viewer.Native(viewport,canvas,new Point(250,200));
        var tile = new Rectangle(248,198,8,6);
        Check(Viewer.Damaged(box,viewport,tile,canvas)==new Rectangle(0,48,6,4),"native partial clip");
        var hidden = Viewer.Damaged(box,viewport,new Rectangle(0,0,5,5),canvas);
        Check(hidden.Width==0 || hidden.Height==0,"invisible tile repaint");
        var fit = Viewer.Fit(viewport,canvas);
        Check(Viewer.Damaged(fit,viewport,tile,canvas)==new Rectangle(173,146,6,5),"scaled halo");
        var zoom = new Rectangle(20,48,600,400);
        Check(Viewer.Damaged(zoom,viewport,new Rectangle(10,12,4,5),new Size(300,200))==
            new Rectangle(38,70,12,14),"zoomed halo");

        int sent=0;
        var flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var gen=typeof(Viewer).GetField("generation",flags);
        var tool=typeof(Viewer).GetMethod("UseTool",flags);
        var paint=typeof(Viewer).GetMethod("OnPaint",flags);
        var v=new Viewer(true,delegate{sent++;},null);
        using(var patch=new Bitmap(tile.Width,tile.Height))
        {
            using (v)
            {
                v.ClientSize=new Size(700,448);
                using(var g=Graphics.FromImage(patch))g.Clear(Color.Orange);
                patch.SetResolution(144f,144f);
                Check(!v.Patch(patch,tile.Location,canvas),"missing canvas");
                var image = new Bitmap(canvas.Width,canvas.Height);
                using(var g=Graphics.FromImage(image))g.Clear(Color.Blue);
                v.Present(image);
                tool.Invoke(v,new object[]{2});
                long epoch=(long)gen.GetValue(v);
                Check(!v.Patch(null,tile.Location,canvas),"missing tile");
                Check(!v.Patch(patch,tile.Location,new Size(1199,800)),"stale canvas");
                Check(!v.Patch(patch,new Point(-1,0),canvas),"negative x");
                Check(!v.Patch(patch,new Point(0,-1),canvas),"negative y");
                Check(!v.Patch(patch,new Point(1193,10),canvas),"right overrun");
                Check(!v.Patch(patch,new Point(1,795),canvas),"bottom overrun");
                Check(!v.Patch(patch,new Point(int.MaxValue,0),canvas),"overflow");
                Check(!Disposed(patch)&&image.GetPixel(248,198).ToArgb()==Color.Blue.ToArgb(),"invalid patch ownership");
                Check(v.Patch(patch,new Point(1192,794),canvas),"valid end tile");
                Check(image.GetPixel(1199,799).ToArgb()==Color.Orange.ToArgb(),"off-screen tile must merge");
                Check((long)gen.GetValue(v)==epoch,"off-screen tile counted");
                Check(v.Patch(patch,tile.Location,canvas),"valid visible tile");
                Check((long)gen.GetValue(v)==epoch+1,"visible patch uncounted");
                Check(image.GetPixel(255,203).ToArgb()==Color.Orange.ToArgb(),"tile placement");
                Check(image.GetPixel(256,203).ToArgb()==Color.Blue.ToArgb(),"tile overwrote neighbour");
                Check(!Disposed(patch),"accepted patch released by viewer");
                using(var result=new Bitmap(v.ClientSize.Width,v.ClientSize.Height))
                using(var g=Graphics.FromImage(result))
                using(var args=new PaintEventArgs(g,Viewer.Damaged(box,viewport,tile,canvas)))
                {
                    g.Clear(Color.Navy);
                    paint.Invoke(v,new object[]{args});
                    Check(result.GetPixel(5,51).ToArgb()==Color.Orange.ToArgb(),"partial native paint");
                    Check(result.GetPixel(6,51).ToArgb()==Color.Navy.ToArgb(),"partial paint escaped clip");
                    Check(result.GetPixel(5,47).ToArgb()==Color.Navy.ToArgb(),"partial paint covered toolbar");
                }
                tool.Invoke(v,new object[]{1});
                Check(v.Patch(patch,Point.Empty,canvas),"fit corner patch");
                Check((long)gen.GetValue(v)==epoch+2,"fit patch generation");
                Check(!v.Visible && sent==0 && !v.IsHandleCreated,"patch generated input");
            }
            Check(!v.Patch(patch,tile.Location,canvas)&&!Disposed(patch),"closed viewer patch ownership");
        }
        Console.WriteLine("PASS patch merge, ownership, invalid bounds, viewport clipping, filter halo and update counting");
    }

    static void Lifetime(bool desktop)
    {
        int sent = 0, stopped = 0;
        var viewer = new Viewer(desktop, delegate { sent++; }, delegate { stopped++; });
        var a = new Bitmap(20, 10);
        var b = new Bitmap(20, 10);
        var c = new Bitmap(12, 12);
        var d = new Bitmap(4, 4);
        using (viewer)
        {
            Check(viewer.Text.Contains(desktop ? "桌面" : "应用"), "window label");
            Check(viewer.FormBorderStyle == FormBorderStyle.Sizable && viewer.MaximizeBox, "resizable window");
            viewer.Present(a);
            viewer.Present(a);
            Check(!Disposed(a), "current frame disposed");
            viewer.Present(b);
            Check(Disposed(a) && !Disposed(b), "stale frame retained");
            viewer.Present(c);
            Check(Disposed(b) && !Disposed(c), "resized frame ownership");
            var track = typeof(Viewer).GetMethod("Track", BindingFlags.Instance | BindingFlags.NonPublic);
            Check(!(bool)track.Invoke(viewer, new object[] { new Point(viewer.ClientSize.Width / 2,
                viewer.ClientSize.Height / 2) }), "unfocused pointer accepted");
            Check(sent == 0 && stopped == 0 && !viewer.Visible && !viewer.IsHandleCreated, "hidden viewer activity");
        }
        viewer.Present(d);
        viewer.Dispose();
        Check(Disposed(c) && Disposed(d), "closed viewer retained frame");
        Check(stopped == 1 && sent == 0, "stop must occur exactly once");
        Console.WriteLine("PASS " + (desktop ? "desktop" : "app") + " inactive viewer, ownership, late frames, stop");
    }

    [STAThread] public static int Main()
    {
        try { Geometry(); NativeView(); RefreshRate(); Render(); Patches(); Lifetime(false); Lifetime(true); return 0; }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
