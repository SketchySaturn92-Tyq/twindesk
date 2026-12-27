using System;
using System.IO;
using System.Text;
using TwinDesk;
internal static class Personalize
{
    public static int Main(string[] args)
    {
        using(var device=new Device(Device.DataFolder))
        {
            LocalNet net=LocalNet.Current();
            if(net==null){Console.Error.WriteLine("No active private IPv4 LAN was found.");return 2;}
            File.WriteAllLines(args[0],new[]{device.Fingerprint,Environment.MachineName,net.Address.ToString()},new UTF8Encoding(false));
            Console.WriteLine("Host network: "+net.Address+" / "+net.Mask);
            return 0;
        }
    }
}
