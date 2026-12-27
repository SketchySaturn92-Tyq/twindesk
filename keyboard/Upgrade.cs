using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;

namespace TwinDesk
{
    internal static class Upgrade
    {
        static string Title { get { return Lang.T("邻屏  ·  副机更新","TwinDesk  ·  Guest Update"); } }
        const string V4 = "DBB4A7F45F6BB851AF6573F76D318070A7C70482AEE87B8776D5B5649560A598";
        const string V4Clean = "B2466D8AE98EDC15F319023C004E9FDA146812E30ABE8A6F5F582B92F13F809B";
        const string V4Pointer = "D077E97D2D12BF1199DC407024E870EB9B1E682F51DED92ED271187CD681F215";
        internal static string InstalledLaunch {get;private set;}
        const string V2 = "A04C788B0B398A33A354D0296347C9D24A43308DDF2E2B97744F93932B5EDDE3";
        const string V3A = "2151B1D5B39108831E4B37CE76DBAF3FCCC11A192EA939D4EF31E63DE538F5EF";
        const string V3B = "D5706333473F27CD3380FF4E2C2FC079EA444EAD5E974F7A3D82FBC032FCB9F5";

        // Only reached when the owner launches a downloaded copy on the paired
        // guest. A host, a fresh pairing, or a build from another host is excluded.
        internal static bool IsGuestUpgrade(Device device)
        {
            string pin = device.Trust;
            if (pin.Length != 64 || pin == device.Fingerprint ||
                File.Exists(Path.Combine(device.Folder, "v5-installed"))) return false;
            using (var r = new StreamReader(typeof(Upgrade).Assembly.GetManifestResourceStream("TwinDesk.Anchor")))
                return String.Equals(pin, r.ReadLine(), StringComparison.Ordinal);
        }

        internal static bool KnownDigest(string id){return id==V2||id==V3A||id==V3B||id==V4||id==V4Clean||id==V4Pointer;}
        static bool KnownCopy(string path){return KnownDigest(PackageCleanup.Digest(path));}

        // The tray has no remote stop command. Never select an executable by
        // name alone, and refuse ambiguous or inaccessible active copies.
        static Process EarlierCopy()
        {
            Process found = null;
            bool ambiguous = false;
            using (var self = Process.GetCurrentProcess())
            {
                foreach (string name in new[] { "邻屏", "TwinDesk" })
                foreach (var process in Process.GetProcessesByName(name))
                {
                    try
                    {
                        if (process.Id == self.Id || process.SessionId != self.SessionId || process.HasExited)
                            continue;
                        if (!KnownCopy(process.MainModule.FileName) || found != null)
                            ambiguous = true;
                        else
                            found = process;
                    }
                    catch (Win32Exception) { ambiguous = true; }
                    catch (InvalidOperationException) { ambiguous = true; }
                    catch (UnauthorizedAccessException) { ambiguous = true; }
                    catch (IOException) { ambiguous = true; }
                    finally { if (!Object.ReferenceEquals(found, process)) process.Dispose(); }
                }
            }
            if (!ambiguous) return found;
            if (found != null) found.Dispose();
            return null;
        }

        static bool Acquire(Mutex slot, int timeout)
        {
            try { return slot.WaitOne(timeout); }
            catch (AbandonedMutexException) { return true; }
        }

        static bool Unavailable(string text)
        {
            MessageBox.Show(text, Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        internal static int ChooseAccess(string name,string summary,int current)
        {
            bool update=summary!=null;
            using(var font=new Font("Microsoft YaHei UI",10))
            using(var title=new Font(font.FontFamily,15,FontStyle.Bold))
            using(var icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath))
            using(var f=new Form{Text=update?Title:Lang.T("邻屏  ·  画面权限","TwinDesk  ·  Screen Access"),Icon=icon,Font=font,
                    BackColor=Color.FromArgb(248,248,251),AutoScaleDimensions=new SizeF(96,96),AutoScaleMode=AutoScaleMode.Dpi,
                    StartPosition=FormStartPosition.CenterScreen,ClientSize=new Size(496,update?408:344),
                    FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,TopMost=true}){
                f.Controls.Add(new Label{Text=update?Lang.T("更新邻屏并选择互通范围","Update TwinDesk & Choose Access"):Lang.T("已配对主机的画面权限","Screen Access for Paired Host"),
                    Font=title,Bounds=new Rectangle(22,17,452,36)});
                f.Controls.Add(new Label{Text=Lang.T("主机   ","Host   ")+name,AutoEllipsis=true,Bounds=new Rectangle(24,60,448,26),
                    ForeColor=Color.FromArgb(54,81,139)});
                var note=new Label{Text=Lang.T("允许后，这台主机可以随时查看并操作所选内容，重连后仍有效。共享时顶部会有停止按钮，权限可在副机托盘撤销。",
                    "Once allowed, this host can view and control selected content across reconnects. A stop bar appears during sharing; revoke anytime from the guest tray."),
                    Bounds=new Rectangle(24,90,448,54)};
                f.Controls.Add(note);
                if(update)f.Controls.Add(new Label{Text=summary,Bounds=new Rectangle(24,145,448,64),
                    ForeColor=Color.FromArgb(92,94,108),Font=font});
                int y=update?218:154;
                var cancel=new Button{Text=Lang.T("取消","Cancel"),DialogResult=DialogResult.Cancel,Bounds=new Rectangle(342,y+105,128,37)};
                var all=new Button{Text=update?Lang.T("更新并允许应用和整个桌面","Update & Allow Apps + Desktop"):Lang.T("允许应用和整个桌面","Allow Apps & Full Desktop"),
                    DialogResult=DialogResult.Yes,Bounds=new Rectangle(24,y,446,45),BackColor=Color.FromArgb(0,111,235),
                    ForeColor=Color.White,FlatStyle=FlatStyle.Flat};
                all.FlatAppearance.BorderSize=0;
                var apps=new Button{Text=update?Lang.T("更新并仅允许应用","Update · Apps Only"):Lang.T("仅允许应用","Apps Only"),DialogResult=DialogResult.No,Bounds=new Rectangle(24,y+55,216,39)};
                var ask=new Button{Text=update?Lang.T("仅更新，逐次确认","Update · Ask Each Time"):Lang.T("撤销授权，逐次确认","Revoke · Ask Each Time"),DialogResult=DialogResult.Retry,Bounds=new Rectangle(250,y+55,220,39)};
                if(!update)(current==2?all:current==1?apps:ask).Text+="  ✓";
                f.Controls.AddRange(new Control[]{cancel,all,apps,ask});f.CancelButton=cancel;
                f.Shown+=delegate{cancel.Focus();};
                var result=f.ShowDialog();
                return result==DialogResult.Yes?2:result==DialogResult.No?1:result==DialogResult.Retry?0:-1;
            }
        }
        internal static bool Install(Device device, Mutex slot, bool running)
        {
            if (!IsGuestUpgrade(device)) return false;
            string source = Application.ExecutablePath;
            string installed = Path.Combine(device.Folder, "邻屏.exe");
            bool replace = !String.Equals(source, installed, StringComparison.OrdinalIgnoreCase) && File.Exists(installed);
            if (replace && !KnownCopy(installed))
                return Unavailable(Lang.T("无法核对副机上已安装的邻屏版本。已保留原文件，请先检查安装目录。","Cannot verify the installed TwinDesk copy. Original file kept; please check the install folder."));

            using (Process old = running ? EarlierCopy() : null)
            {
                if (running && old == null)
                    return Unavailable(Lang.T("无法确认正在运行的旧版。请在副机的托盘菜单中退出邻屏，再打开刚下载的新版。","Cannot verify the running older version. Exit TwinDesk from the guest tray menu and reopen the downloaded file."));
                string pin=device.Trust,name;
                using(var r=new StreamReader(typeof(Upgrade).Assembly.GetManifestResourceStream("TwinDesk.Anchor"))){
                    r.ReadLine();name=r.ReadLine();
                }
                string summary=Lang.T(
                    (running?"本次更新会退出旧版，":"本次更新将")+"保留配对和登录启动设置。"+(replace?"将替换已安装版本，清理「下载」中已核实的邻屏旧包及重复安装包。":"将继续使用便携版。"),
                    (running?"This update will close the older version and ":"This update will ")+"keep your pairing and startup settings. "+(replace?"It will replace the installed copy and clean verified duplicate installers in Downloads.":"Portable mode will be kept."));
                int level=ChooseAccess(name,summary,0);
                if(level<0||!IsGuestUpgrade(device)||pin!=device.Trust)return false;

                // Stage first so a copy failure does not interrupt the running tray.
                // The existing login shortcut (including its Windows disabled flag)
                // is left untouched. A portable installation stays portable.
                string stage = null;
                try
                {
                    if (replace)
                    {
                        stage = Path.Combine(device.Folder, "update-" + Guid.NewGuid().ToString("N") + ".tmp");
                        File.Copy(source, stage, false);
                        if(PackageCleanup.Digest(source)!=PackageCleanup.Digest(stage))throw new IOException("更新文件校验失败。");
                    }
                    if (running && !Acquire(slot, 0))
                    {
                        if (!old.HasExited)
                        {
                            // Retain the original process handle and recheck its
                            // image after consent. Never act on a replacement PID.
                            if (old.Handle == IntPtr.Zero || !KnownCopy(old.MainModule.FileName))
                                return Unavailable("旧版已经变化，本次更新已取消。请重新打开新版。");
                            if (!old.HasExited) old.Kill();
                        }
                        if (!old.WaitForExit(3500) || !Acquire(slot, 2000))
                            return Unavailable("旧版还未完全退出，请稍后重新打开新版。");
                    }
                    if (!IsGuestUpgrade(device)) return false;
                    if (replace)
                    {
                        if (!KnownCopy(installed))
                            return Unavailable("已安装的文件发生了变化，本次更新已取消。");
                        File.Replace(stage, installed, null);
                        stage = null;
                    }
                    device.SetViewAccess(pin,level);
                    Mark(device);
                    if(replace)InstalledLaunch=installed;
                    return true;
                }
                finally
                {
                    if (stage != null && File.Exists(stage)) File.Delete(stage);
                }
            }
        }

        internal static void Mark(Device device)
        {
            // Keep v3 from offering to downgrade this guest if opened again.
            string previous = Path.Combine(device.Folder, "v3-installed");
            if (!File.Exists(previous)) File.WriteAllText(previous, "3");
            File.WriteAllText(Path.Combine(device.Folder, "v4-installed"), "4");
            File.WriteAllText(Path.Combine(device.Folder, "v4-clean-installed"), "1");
            File.WriteAllText(Path.Combine(device.Folder, "v5-installed"), "5");
        }
    }
}
