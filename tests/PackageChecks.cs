using System;
using System.IO;
using TwinDesk;
internal static class PackageChecks
{
    static void Expect(bool pass,string what){if(!pass)throw new Exception(what);}
    static void Main()
    {
        var root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"PackageTest-"+Guid.NewGuid().ToString("N"));
        string folder=Path.Combine(root,"Downloads"),sub=Path.Combine(folder,"sub"),installed=Path.Combine(root,"邻屏.exe");
        Directory.CreateDirectory(sub);
        string[] names={"邻屏.exe","邻屏 (1).exe","TwinDesk(23).exe","邻屏（2）.exe","邻屏 (9).exe","其他软件.exe","邻屏使用说明.txt","保留-邻屏.exe"};
        try{
            File.WriteAllText(installed,"This is a synthetic test fixture. Not a real application.");
            foreach(string n in names)File.Copy(installed,Path.Combine(folder,n));
            File.AppendAllText(Path.Combine(folder,names[4]),"different");
            File.Copy(installed,Path.Combine(sub,names[0]));
            Expect(PackageCleanup.Clean(folder,installed,Path.Combine(folder,names[0]))==0,"portable");
            Expect(PackageCleanup.Clean(folder,installed,installed)==4,"duplicates");
            for(int i=0;i<names.Length;i++)Expect(File.Exists(Path.Combine(folder,names[i]))==(i>=4),"name "+i);
            Expect(File.Exists(installed)&&File.Exists(Path.Combine(sub,names[0])),"installed or nested missing");
            Expect(PackageCleanup.Clean(folder,installed,installed)==0,"idempotent");
            Console.WriteLine("PASS confirmed package duplicates only; unrelated, modified, nested, portable and installed files kept");
        }finally{
            foreach(string n in names)File.Delete(Path.Combine(folder,n));
            File.Delete(Path.Combine(sub,names[0]));File.Delete(installed);
            Directory.Delete(sub);Directory.Delete(folder);Directory.Delete(root);
        }
    }
}
