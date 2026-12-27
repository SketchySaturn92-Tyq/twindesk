using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace TwinDesk
{
    // An event wakes this stream on credit, input or shutdown. A high resolution
    // one-shot timer exists only while a view is open. No process-wide tick change.
    internal sealed class FramePacer : IDisposable
    {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr attr,string name,uint flags,uint access);
        [DllImport("kernel32.dll")]
        static extern bool SetWaitableTimer(SafeWaitHandle timer,ref long due,int period,IntPtr callback,IntPtr arg,bool resume);
        sealed class TimerHandle : WaitHandle {public TimerHandle(SafeWaitHandle h){SafeWaitHandle=h;}}
        readonly AutoResetEvent wake=new AutoResetEvent(false);
        readonly TimerHandle precise;
        readonly WaitHandle[] both;
        int closed;
        internal static readonly long Step=(Stopwatch.Frequency+143)/144;
        public FramePacer(){
            try{
                var h=CreateWaitableTimerExW(IntPtr.Zero,null,2,0x100002);
                if(h!=null&&!h.IsInvalid){precise=new TimerHandle(h);both=new WaitHandle[]{wake,precise};}
                else if(h!=null)h.Dispose();
            }catch(EntryPointNotFoundException){}
        }
        public void Signal(){
            if(Volatile.Read(ref closed)==0)try{wake.Set();}catch(ObjectDisposedException){}
        }
        public void Wait(int timeout){wake.WaitOne(timeout);}
        public void Until(long target){
            long left=target-Stopwatch.GetTimestamp();
            if(left<=0)return;
            if(precise!=null&&left<=Stopwatch.Frequency/30){
                long due=-Math.Max(1,left*10000000L/Stopwatch.Frequency);
                if(SetWaitableTimer(precise.SafeWaitHandle,ref due,0,IntPtr.Zero,IntPtr.Zero,false)){
                    WaitHandle.WaitAny(both,70);return;
                }
            }
            wake.WaitOne((int)Math.Max(1,Math.Min(1000,(left*1000+Stopwatch.Frequency-1)/Stopwatch.Frequency)));
        }
        public void Dispose(){Interlocked.Exchange(ref closed,1);if(precise!=null)precise.Dispose();wake.Dispose();}
    }
}
