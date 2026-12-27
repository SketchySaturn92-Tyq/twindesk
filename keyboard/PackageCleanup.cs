using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TwinDesk
{
    internal static class PackageCleanup
    {
        // Guest-only, on the installed copy's first successful launch after
        // explicit update consent. No recursive search and no remote command.
        static readonly Regex Filename = new Regex(
            @"^(?:邻屏|TwinDesk)(?: ?\([0-9]{1,4}\)| ?（[0-9]{1,4}）| - 副本)?\.exe$",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(
            ref Guid folder, uint flags, IntPtr token, out IntPtr path);
        static string Downloads()
        {
            Guid id=new Guid("374DE290-123F-4565-9164-39C4925E467B");
            IntPtr p;
            if(SHGetKnownFolderPath(ref id,0,IntPtr.Zero,out p)!=0)return null;
            try{return Marshal.PtrToStringUni(p);}finally{Marshal.FreeCoTaskMem(p);}
        }
        internal static string Digest(string path)
        {
            if(string.IsNullOrEmpty(path)||!File.Exists(path)||path.StartsWith(@"\\",StringComparison.Ordinal)||
                (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return null;
            using(var stream=File.OpenRead(path))
            using(var sha=SHA256.Create()){
                if(stream.Length==0||stream.Length>2*1024*1024)return null;
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
            }
        }
        internal static int Clean(string folder,string installed,string running)
        {
            if(string.IsNullOrEmpty(folder)||!Directory.Exists(folder)||folder.StartsWith(@"\\",StringComparison.Ordinal))return 0;
            var dir=new DirectoryInfo(folder);
            if(dir.Parent==null||(dir.Attributes&FileAttributes.ReparsePoint)!=0||
                new DriveInfo(dir.Root.FullName).DriveType!=DriveType.Fixed)return 0;
            var current=Digest(installed);
            if(current==null||!string.Equals(Path.GetFullPath(installed),Path.GetFullPath(running),StringComparison.OrdinalIgnoreCase))return 0;
            int count=0;
            foreach(var f in dir.EnumerateFiles("*.exe",SearchOption.TopDirectoryOnly)){
                if(!Filename.IsMatch(f.Name)||string.Equals(f.FullName,installed,StringComparison.OrdinalIgnoreCase))continue;
                try{
                    if((f.Attributes&(FileAttributes.ReparsePoint|FileAttributes.System|FileAttributes.Hidden|FileAttributes.ReadOnly))!=0)continue;
                    var id=Digest(f.FullName);
                    if(id==null||(id!=current&&!Upgrade.KnownDigest(id)))continue;
                    // Only verified redundant installers, never names alone.
                    if(Digest(installed)!=current||Digest(f.FullName)!=id)continue;
                    File.Delete(f.FullName);count++;
                }catch(IOException){}catch(UnauthorizedAccessException){}
            }
            return count;
        }
        internal static int Finish(string installed)
        {
            try{return Clean(Downloads(),installed,Application.ExecutablePath);}
            catch(IOException){}catch(UnauthorizedAccessException){}catch(ArgumentException){}
            catch(NotSupportedException){}catch(System.Security.SecurityException){}
            return 0;
        }
    }
}
