using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Drawing;

namespace TwinDesk
{
    internal enum Op : byte { Enter=1, Move, Button, Wheel, Key, Leave, Pulse, Bounds, Pong,
        Pull, Frame, EndView, Seen, ViewIdle, Moved }
    internal sealed class Packet
    {
        public readonly Op Type;
        public readonly int A,B,C,D;
        public byte[] Image {get;set;}
        public Packet(Op type,int a=0,int b=0,int c=0,int d=0)
        {
            Type=type;A=a;B=b;C=c;D=d;
        }
        public byte[] Bytes()
        {
            var b=new byte[17];
            Write(b);
            return b;
        }
        static void Put(byte[] dest,int i,int n)
        {
            dest[i]=(byte)n;dest[i+1]=(byte)(n>>8);dest[i+2]=(byte)(n>>16);dest[i+3]=(byte)(n>>24);
        }
        public void Write(byte[] b)
        {
            Write(b,0,D);
        }
        internal void Write(byte[] b,int offset,int d)
        {
            b[offset]=(byte)Type;Put(b,offset+1,A);Put(b,offset+5,B);Put(b,offset+9,C);Put(b,offset+13,d);
        }
        internal static void Fill(Peer p,byte[] bytes,int start,int count)
        {
            while(count>0){
                int n=p.Tls.Read(bytes,start,count);
                if(n<=0)throw new EndOfStreamException();
                start+=n;count-=n;
            }
        }
        public static Packet Read(Peer p){return Read(p,new byte[17]);}
        internal static Packet Read(Peer p,byte[] b)
        {
            Fill(p,b,0,17);
            return new Packet((Op)b[0],BitConverter.ToInt32(b,1),BitConverter.ToInt32(b,5),
                BitConverter.ToInt32(b,9),BitConverter.ToInt32(b,13));
        }
    }
    internal interface ILocalPointer : IDisposable
    {
        Rectangle Area {get;}
        void Move(int x,int y);
        void Button(int id,bool down);
        void Wheel(int delta);
        void Key(int code,bool down);
        void Release();
    }
    internal sealed class Session : IDisposable
    {
        public const int InputRevision=4, Revision=5;
        public Action<Packet> Control {get;set;}
        public Func<Packet,ILocalPointer,bool> ViewInput {get;set;}
        public Action<int> Sample {get;set;}
        int transmit,confirmed;
        const int NormalWindow=10, MaxWindow=16, HeaderSize=17, BatchSize=8;
        // One TLS record, allowing a cumulative motion ACK before the frame.
        const int RecordSize=16384, SliceSize=RecordSize-2*HeaderSize, ImageLimit=1048576;
        static readonly long MotionSpacing=(Stopwatch.Frequency*6+999)/1000;
        static readonly long AckSpacing=(Stopwatch.Frequency*12+999)/1000;
        int pendingAck,ackCount,viewGeneration;
        long nextAck;
        long nextMotion;
        bool timedMotionWait;
        Packet frame;
        bool watching;
        public bool Watching
        {
            get{lock(gate)return watching;}
            set{lock(gate){
                if(Closed||watching==value)return;
                watching=value;frame=null;viewGeneration++;
                if(value){lastHeard=clock.ElapsedMilliseconds;nextPulse=lastHeard;}
                ready.Set();
            }}
        }
        public void OfferFrame(int id,int number,byte[] jpeg)
        {
            if(Host||jpeg==null||jpeg.Length<16||jpeg.Length>ImageLimit)return;
            lock(gate){
                if(Closed||!watching)return;
                bool wake=frame==null;
                frame=new Packet(Op.Frame,id,number,jpeg.Length){Image=jpeg};
                if(wake)ready.Set();
            }
        }
        public readonly bool Host;
        public readonly Peer Link;
        public readonly string Label;
        readonly object gate=new object();
        readonly LinkedList<Packet> queue=new LinkedList<Packet>();
        readonly AutoResetEvent ready=new AutoResetEvent(false);
        const int PulseInterval=1000, ActiveTimeout=4500;
        int ended;
        volatile bool active;
        long nextPulse,lastHeard,sent;
        public long BytesSent {get{return Interlocked.Read(ref sent);}}
        public bool Active
        {
            get{return active;}
            set
            {
                lock(gate)
                {
                    if(Closed||active==value)return;
                    active=value;
                    lastHeard=clock.ElapsedMilliseconds;
                    nextPulse=lastHeard+PulseInterval;
                    ready.Set();
                }
            }
        }
        public volatile int Milliseconds=-1;
        public volatile int PeerRevision=-1, PeerStartup=-1, Side;
        public static volatile int LocalStartup=0;
        public Action OnCapabilities {get;set;}
        public void CheckPeer()
        {
            if(Host&&!Closed)Send(Op.Pulse,unchecked((int)clock.ElapsedMilliseconds),Revision,Side);
        }
        public bool Closed {get{return Thread.VolatileRead(ref ended)!=0;}}
        Rectangle desk;
        public Rectangle Remote {get{lock(gate)return desk;}}
        readonly Stopwatch clock=Stopwatch.StartNew();
        public Session(Peer peer,bool host)
        {
            Link=peer;Host=host;Label=peer.Name+"  ·  "+peer.Address;
            // A pending synchronous TLS read must remain valid across transitions
            // to idle. Only the writer enforces the short active-session deadline.
            peer.Client.ReceiveTimeout=0;
            var keepAlive=new byte[12];
            Buffer.BlockCopy(new uint[]{1,120000,1000},0,keepAlive,0,12);
            peer.Client.Client.IOControl(IOControlCode.KeepAliveValues,keepAlive,null);
        }
        public void Dispose()
        {
            if(Interlocked.Exchange(ref ended,1)!=0)return;
            lock(gate){active=false;watching=false;frame=null;queue.Clear();ready.Set();}
            try{Link.Client.Close();}catch{}
        }
        public void Send(Op type,int a=0,int b=0,int c=0,int d=0)
        {
            if(Closed)return;
            lock(gate)
            {
                if(Closed)return;
                if(Host)
                {
                    if(type==Op.Enter)Active=true;
                    else if(type==Op.Leave)Active=false;
                    else if(!active&&(type==Op.Key||type==Op.Move||type==Op.Button||type==Op.Wheel))return;
                }
                var p=new Packet(type,a,b,c,d);
                if((type==Op.Move||type==Op.Moved)&&queue.Last!=null&&queue.Last.Value.Type==type){
                    queue.Last.Value=p;
                    // A timed wait can round up to a Windows scheduler tick.
                    // A fresh sample may wake it as soon as the spacing expires.
                    if(timedMotionWait&&Stopwatch.GetTimestamp()>=nextMotion){
                        timedMotionWait=false;
                        ready.Set();
                    }
                    return;
                }
                if(type==Op.Seen&&queue.Last!=null&&queue.Last.Value.Type==type&&queue.Last.Value.A==a){
                    if(b>queue.Last.Value.B)queue.Last.Value=p;
                    return;
                }
                if(queue.Count>=256){Dispose();return;}
                // A video acknowledgement or ping is not an input barrier. Let
                // it pass a held tail point without breaking move coalescing.
                if(Host&&(type==Op.Seen||type==Op.Pulse)&&queue.Last!=null&&queue.Last.Value.Type==Op.Move)
                    queue.AddBefore(queue.Last,p);
                else queue.AddLast(p);
                ready.Set();
            }
        }
        // v4 expects a prompt ACK for every move. v5 uses a cumulative ACK
        // at most three samples apart, also flushed by any outgoing image.
        void Acknowledge(int sequence)
        {
            if(PeerRevision<Revision){Send(Op.Moved,sequence);return;}
            lock(gate){
                if(Closed)return;
                pendingAck=sequence;
                ++ackCount;
                if(ackCount==1||ackCount==3||Stopwatch.GetTimestamp()>=nextAck)ready.Set();
            }
        }
        static void Due(ref int wait,long ticks)
        {
            int ms=(int)((ticks*1000+Stopwatch.Frequency-1)/Stopwatch.Frequency);
            if(wait<0||ms<wait)wait=ms;
        }
        void WriteLoop()
        {
            var data=new byte[Host?HeaderSize*BatchSize:RecordSize];
            Packet current=null;
            int offset=0,generation=0;
            bool sliced=false;
            try{
                while(!Closed)
                {
                    Packet p=null;
                    bool image=false;
                    int used=0;
                    int wait=Timeout.Infinite;
                    lock(gate)
                    {
                        if(Closed)break;
                        timedMotionWait=false;
                        if(active||watching)
                        {
                            long now=clock.ElapsedMilliseconds;
                            long remaining=ActiveTimeout-(now-lastHeard);
                            if(remaining<=0){Dispose();return;}
                            wait=(int)remaining;
                            if(Host)
                            {
                                if(now>=nextPulse)
                                {
                                    p=new Packet(Op.Pulse,unchecked((int)now),Revision,Side);
                                    nextPulse=now+PulseInterval;
                                }
                                wait=Math.Min(wait,(int)(nextPulse-now));
                            }
                        }
                        if(p==null&&queue.First!=null){
                            // Only records already present are combined. The peer
                            // continues to read exactly 17 bytes per input event.
                            while(queue.First!=null&&used<HeaderSize*BatchSize){
                                var first=queue.First.Value;
                                if(!Host||first.Type<Op.Enter||(first.Type>Op.Leave&&first.Type!=Op.Seen)){
                                    if(used==0){p=first;queue.RemoveFirst();}
                                    break;
                                }
                                int d=first.D;
                                if(first.Type==Op.Move&&PeerRevision>=InputRevision){
                                    uint outstanding=unchecked((uint)(transmit-confirmed));
                                    long now=Stopwatch.GetTimestamp();
                                    // Real input barriers always flush their point.
                                    // During a delayed ACK keep sampling new motion
                                    // for six more slots, at most once per 6 ms.
                                    if(queue.Count==1&&outstanding>=NormalWindow){
                                        if(outstanding>=MaxWindow)break;
                                        if(now<nextMotion){
                                            Due(ref wait,nextMotion-now);
                                            timedMotionWait=true;
                                            break;
                                        }
                                    }
                                    d=unchecked(++transmit);
                                    nextMotion=now+MotionSpacing;
                                }
                                first.Write(data,used,d);
                                used+=HeaderSize;
                                queue.RemoveFirst();
                            }
                        }
                        // Each v5 slice is independently framed. Recheck control,
                        // input ACK and stop state before handing more bytes to TLS.
                        if(generation!=viewGeneration)current=null;
                        if(used==0&&p==null){
                            if(current==null&&frame!=null){
                                current=frame;frame=null;offset=0;generation=viewGeneration;
                                sliced=PeerRevision>=Revision&&current.C>SliceSize;
                            }
                            image=current!=null;
                        }
                        if(ackCount!=0){
                            long delay=nextAck-Stopwatch.GetTimestamp();
                            if(delay<=0||ackCount>=3||image||p!=null||!active){
                                new Packet(Op.Moved,pendingAck).Write(data);
                                used=HeaderSize;ackCount=0;
                                nextAck=Stopwatch.GetTimestamp()+AckSpacing;
                            }else Due(ref wait,delay);
                        }
                    }
                    if(p!=null){p.Write(data,used,p.D);used+=HeaderSize;}
                    if(image){
                        // D=0 is the original intact v4 frame. v5 uses one-based
                        // byte offsets and a fixed body length except at the end.
                        current.Write(data,used,sliced?offset+1:0);used+=HeaderSize;
                        int n=Math.Min(SliceSize,current.C-offset);
                        Buffer.BlockCopy(current.Image,offset,data,used,n);
                        used+=n;offset+=n;
                    }
                    if(used==0){ready.WaitOne(wait);continue;}
                    Link.Tls.Write(data,0,used);
                    Interlocked.Add(ref sent,used);
                    if(image){
                        if(!sliced&&offset<current.C){
                            Link.Tls.Write(current.Image,offset,current.C-offset);
                            Interlocked.Add(ref sent,current.C-offset);
                        }
                        if(!sliced||offset==current.C)current=null;
                    }
                }
            }
            catch{Dispose();}
        }
        Packet ReadFrame(Packet p,ref Packet partial,ref int received)
        {
            if(!Host||p.C<16||p.C>ImageLimit)throw new InvalidDataException();
            if(partial!=null&&p.A!=partial.A)partial=null; // a stopped view may leave a prefix
            if(p.D==0){
                if(partial!=null)throw new InvalidDataException();
                p.Image=Link.Read(p.C);return p;
            }
            if(PeerRevision<Revision||p.C<=SliceSize)throw new InvalidDataException();
            if(p.D==1&&partial==null){
                partial=new Packet(Op.Frame,p.A,p.B,p.C){Image=new byte[p.C]};
                received=0;
            }
            if(partial==null||p.B!=partial.B||p.C!=partial.C||p.D!=received+1)
                throw new InvalidDataException();
            int n=Math.Min(SliceSize,p.C-received);
            Packet.Fill(Link,partial.Image,received,n);
            received+=n;
            if(received!=p.C)return null;
            p=partial;partial=null;
            return p;
        }
        public void Run(ILocalPointer pointer)
        {
            if(Host!=(pointer==null))throw new InvalidOperationException();
            // One geometry exchange at connection time. No polling while parked.
            if(Host)CheckPeer();
            var write=new Thread(WriteLoop){IsBackground=true};
            write.Start();
            var header=new byte[HeaderSize];
            Packet partial=null;
            int received=0;
            try{
                while(!Closed)
                {
                    var p=Packet.Read(Link,header);
                    if(Closed)break;
                    lock(gate)if(active||watching)lastHeard=clock.ElapsedMilliseconds;
                    if(p.Type==Op.Moved&&Host){
                        lock(gate){
                            if(unchecked((uint)(p.A-confirmed))<=unchecked((uint)(transmit-confirmed))){
                                confirmed=p.A;if(queue.Count>0)ready.Set();
                            }
                        }
                        continue;
                    }
                    if(p.Type>=Op.Pull&&p.Type<=Op.ViewIdle){
                        if(!Host&&p.Type==Op.EndView&&Active){pointer.Release();Active=false;}
                        if(p.Type==Op.Frame){
                            p=ReadFrame(p,ref partial,ref received);
                            if(p==null)continue;
                        }
                        else if((Host&&p.Type!=Op.EndView)||p.A<=0)throw new InvalidDataException();
                        else if(p.Type==Op.EndView&&partial!=null&&partial.A==p.A)partial=null;
                        var handler=Control;
                        if(handler!=null)handler(p);
                        continue;
                    }
                    if(Host)
                    {
                        if(p.Type==Op.Pong)
                        {
                            if(p.D==0){
                                Milliseconds=unchecked((int)clock.ElapsedMilliseconds-p.A);
                                var sample=Sample;if(sample!=null)sample(Milliseconds);
                            }
                            bool changed=PeerRevision!=p.B||PeerStartup!=p.C;
                            PeerStartup=p.C;PeerRevision=p.B;
                            var notify=OnCapabilities;
                            if(changed&&notify!=null)notify();
                        }
                        else if(p.Type==Op.Bounds)
                        {
                            if(p.C<16 || p.D<16 || p.C>65536 || p.D>65536 || Math.Abs((long)p.A)>65536 || Math.Abs((long)p.B)>65536)
                                throw new InvalidDataException();
                            lock(gate)desk=new Rectangle(p.A,p.B,p.C,p.D);
                        }
                        else throw new InvalidDataException();
                    }
                    else
                    {
                        if(p.Type==Op.Pulse||p.Type==Op.Enter)
                        {
                            // A display may have changed while both ends were idle.
                            var r=pointer.Area;
                            if(r!=desk){lock(gate)desk=r;Send(Op.Bounds,r.X,r.Y,r.Width,r.Height);}
                            if(p.Type==Op.Pulse)
                            {
                                if(p.B>=3&&p.C>=0&&p.C<=3)Side=p.C;
                                PeerRevision=p.B;
                                Send(Op.Pong,p.A,Revision,LocalStartup);
                                continue;
                            }
                            pointer.Release();
                            var onEnter=ViewInput;
                            if(onEnter!=null&&onEnter(p,pointer)){Active=true;continue;}
                            if(p.C!=0){Active=false;continue;}
                            if(!desk.Contains(p.A,p.B)){Active=false;continue;}
                            pointer.Move(p.A,p.B);Active=true;continue;
                        }
                        if(p.Type==Op.Move&&p.D!=0&&PeerRevision>=InputRevision)Acknowledge(p.D);
                        var handlerInput=ViewInput;
                        if(p.Type==Op.Leave){pointer.Release();Active=false;if(handlerInput!=null)handlerInput(p,pointer);continue;}
                        if(!Active)continue;
                        if(handlerInput!=null&&handlerInput(p,pointer))continue;
                        switch(p.Type)
                        {
                            case Op.Move:if(desk.Contains(p.A,p.B))pointer.Move(p.A,p.B);break;
                            case Op.Button:if(p.A>=0&&p.A<=2)pointer.Button(p.A,p.B==1);break;
                            case Op.Wheel:pointer.Wheel(p.A);break;
                            case Op.Key:pointer.Key(p.A,p.B==1);break;
                            default:throw new InvalidDataException();
                        }
                    }
                }
            }
            catch(IOException){}
            catch(ObjectDisposedException){}
            finally
            {
                Active=false;Dispose();
                if(pointer!=null)pointer.Dispose();
                if(write.Join(1000))ready.Dispose();
            }
        }
    }
}
