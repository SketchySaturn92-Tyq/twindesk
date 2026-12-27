using System;
using System.IO;
using System.Threading;
using System.Collections.Generic;
using System.Windows.Forms;
namespace TwinDesk
{
    // Explicit command-line diagnostic only. No keys, mouse events, or capture.
    internal static class LinkTest
    {
        public static void Run(Session session)
        {
            string result=Path.Combine(Path.GetDirectoryName(Application.ExecutablePath),"邻屏连接测量.txt");
            ThreadPool.QueueUserWorkItem(delegate{
                var samples=new List<int>();
                session.Sample=delegate(int ms){lock(samples)samples.Add(ms);};
                try{
                    Thread.Sleep(200);
                    for(int i=0;i<40&&!session.Closed;i++){
                        session.CheckPeer();Thread.Sleep(40);
                    }
                    Thread.Sleep(1200);
                    lock(samples){
                        if(samples.Count==0)return;
                        var data=samples.ToArray();
                        Array.Sort(data);
                        string value="协议版本 "+session.PeerRevision+"，往返样本 "+data.Length+
                            "，中位 "+data[data.Length/2]+" ms，P95 "+data[(int)Math.Ceiling(data.Length*.95)-1]+
                            " ms，最高 "+data[data.Length-1]+" ms。"+Environment.NewLine+string.Join(", ",samples);
                        using(var f=new FileStream(result,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        using(var w=new StreamWriter(f))w.Write(value);
                    }
                }catch(IOException){}catch(UnauthorizedAccessException){}
                finally{session.Sample=null;}
            });
        }
    }
}
