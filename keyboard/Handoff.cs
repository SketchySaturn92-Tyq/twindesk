using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace TwinDesk
{
    // A short-lived, read-only handoff of the same executable. Request paths
    // never enter the filesystem. Both routes serve immutable memory buffers.
    internal sealed class Handoff : IDisposable
    {
        private const int Limit = 2 * 1024 * 1024;
        private readonly object gate = new object();
        private readonly HashSet<TcpClient> clients = new HashSet<TcpClient>();
        private readonly TcpListener listener;
        private readonly IPAddress address;
        private readonly byte[] network, mask, executable;
        private readonly string digest;
        private byte[] page;
        private Timer timer;
        private volatile bool running;
        private bool disposed;
        private int downloads;
        private string host;
        public bool Running { get { return running; } }
        public bool Upgrade {get;set;}
        public int Downloads { get { return Thread.VolatileRead(ref downloads); } }
        public string Url { get { return "http://" + host + "/"; } }

        public Handoff(IPAddress bind, IPAddress mask, int port, string filePath)
        {
            if (!PrivateAddress(bind)) throw new ArgumentException("请选择局域网中的 IPv4 地址。", "bind");
            if (mask == null || mask.AddressFamily != AddressFamily.InterNetwork)
                throw new ArgumentException("请选择 IPv4 子网掩码。", "mask");
            this.mask = mask.GetAddressBytes();
            bool zero = false;
            int prefix = 0;
            foreach (byte b in this.mask)
            {
                for (int bit = 128; bit != 0; bit >>= 1)
                {
                    if ((b & bit) == 0) zero = true;
                    else if (zero) throw new ArgumentException("子网掩码无效。", "mask");
                    else prefix++;
                }
            }
            address = bind;
            network = bind.GetAddressBytes();
            int minimum = network[0] == 192 ? 16 : network[0] == 172 ? 12 : 8;
            if (prefix < minimum) throw new ArgumentException("子网超出本地网络范围。", "mask");
            listener = new TcpListener(bind, port);
            listener.ExclusiveAddressUse = true;
            host = bind + ":" + port.ToString(CultureInfo.InvariantCulture);
            string path = Path.GetFullPath(filePath);
            if (path.StartsWith(@"\\", StringComparison.Ordinal) ||
                !String.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("只能传送本机的邻屏程序。", "filePath");
            using (FileStream source = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (source.Length < 1 || source.Length > Limit)
                    throw new IOException("邻屏程序大小须在 1 字节到 2 MB 之间。");
                executable = new byte[(int)source.Length];
                int pos = 0;
                while (pos < executable.Length)
                {
                    int n = source.Read(executable, pos, executable.Length - pos);
                    if (n == 0) throw new EndOfStreamException();
                    pos += n;
                }
            }
            using (var hash = SHA256.Create())
                digest = BitConverter.ToString(hash.ComputeHash(executable)).Replace("-", "");
        }

        private static bool PrivateAddress(IPAddress ip)
        {
            if (ip == null || ip.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] b = ip.GetAddressBytes();
            return ip.Equals(IPAddress.Loopback) || b[0] == 10 ||
                (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
        }

        private bool Allowed(IPAddress peer)
        {
            if (!PrivateAddress(peer)) return false;
            byte[] bytes = peer.GetAddressBytes();
            for (int i = 0; i != 4; i++)
                if ((network[i] & mask[i]) != (bytes[i] & mask[i])) return false;
            return true;
        }

        public void Start()
        {
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("Handoff");
                if (running) return;
                try
                {
                    listener.Start(8);
                    host = address + ":" + ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
                    string html = (Lang.English ? LandingEn : Landing)
                        .Replace("{HEADING}", Lang.English
                            ? (Upgrade ? "Update TwinDesk on Guest" : "Two PCs, One Keyboard & Mouse")
                            : (Upgrade ? "更新副机上的邻屏" : "两台电脑，共用一套键鼠"))
                        .Replace("{INTRO}", Lang.English
                            ? (Upgrade
                                ? "Version 5 adds native pixel viewing and drag-back handoff. You can choose whether to grant this host persistent app or desktop access during update. Pairing and startup settings are preserved."
                                : "Download and open TwinDesk on your guest PC. Push the mouse past the host screen edge to seamlessly switch keyboard and mouse across PCs.")
                            : (Upgrade
                                ? "第 5 版支持按原始像素显示和双向拖放。你可以在更新时决定是否允许这台主机直接查看与操作应用或桌面。配对和登录启动设置会保留。"
                                : "在副机下载并打开邻屏。把鼠标推过主机屏幕边缘，键盘就会跟着切到副机。两台电脑仍各自运行自己的程序。"))
                        .Replace("{DOWNLOAD}", Lang.English
                            ? (Upgrade ? "Download Updated TwinDesk.exe" : "Download TwinDesk.exe")
                            : (Upgrade ? "下载新版邻屏.exe" : "下载邻屏.exe"))
                        .Replace("{STEPS}", Lang.English
                            ? (Upgrade ? UpdateStepsEn : PairStepsEn)
                            : (Upgrade ? UpdateSteps : PairSteps));
                    page = Encoding.UTF8.GetBytes(html.Replace("{SHA}", digest)
                        .Replace("{KB}", ((executable.Length + 1023) / 1024).ToString(CultureInfo.InvariantCulture))
                        .Replace("{EXPIRES}", DateTime.Now.AddMinutes(30).ToString("HH:mm", CultureInfo.InvariantCulture)));
                    running = true;
                    timer = new Timer(delegate { Dispose(); }, null, 30 * 60 * 1000, Timeout.Infinite);
                    new Thread(Accept) { IsBackground = true, Name = "TwinDesk Handoff" }.Start();
                }
                catch { Dispose(); throw; }
            }
        }

        private void Accept()
        {
            try
            {
                while (running)
                {
                    TcpClient client = listener.AcceptTcpClient();
                    bool handedOff = false;
                    try
                    {
                        if (!Allowed(((IPEndPoint)client.Client.RemoteEndPoint).Address)) continue;
                        lock (gate)
                        {
                            if (!running || clients.Count >= 6) continue;
                            clients.Add(client);
                            handedOff = ThreadPool.QueueUserWorkItem(Serve, client);
                            if (!handedOff) clients.Remove(client);
                        }
                    }
                    finally { if (!handedOff) client.Close(); }
                }
            }
            catch (SocketException) {}
            catch (ObjectDisposedException) {}
            catch (InvalidOperationException) {}
            finally { Dispose(); }
        }

        private void Serve(object state)
        {
            TcpClient client = (TcpClient)state;
            try
            {
                client.SendTimeout = 12000;
                client.ReceiveTimeout = 3500;
                NetworkStream stream = client.GetStream();
                string[] lines = Headers(stream);
                if (lines == null) { Error(stream, "400 Bad Request"); return; }
                string[] request = lines[0].Split(' ');
                if (request.Length != 3 || (request[2] != "HTTP/1.1" && request[2] != "HTTP/1.0"))
                { Error(stream, "400 Bad Request"); return; }
                bool head = request[0] == "HEAD";
                if (!head && request[0] != "GET") { Error(stream, "405 Method Not Allowed"); return; }
                bool found = false;
                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon < 1) { Error(stream, "400 Bad Request"); return; }
                    string name = lines[i].Substring(0, colon).Trim().ToLowerInvariant();
                    string value = lines[i].Substring(colon + 1).Trim();
                    if (name == "host")
                    {
                        if (found || (value != host && !(host.EndsWith(":80", StringComparison.Ordinal) && value == address.ToString())))
                        { Error(stream, "403 Forbidden"); return; }
                        found = true;
                    }
                    if (name == "transfer-encoding" || (name == "content-length" && value != "0"))
                    { Error(stream, "400 Bad Request"); return; }
                }
                if (!found && request[2] == "HTTP/1.1") { Error(stream, "400 Bad Request"); return; }
                bool file = request[1] == "/download";
                if (!file && request[1] != "/") { Error(stream, "404 Not Found"); return; }
                byte[] bytes = file ? executable : page;
                string content = file ?
                    "application/octet-stream\r\nContent-Disposition: attachment; filename=\"TwinDesk.exe\"; filename*=UTF-8''%E9%82%BB%E5%B1%8F.exe" :
                    "text/html; charset=utf-8";
                Write(stream, "HTTP/1.1 200 OK\r\nContent-Type: " + content +
                    "\r\nContent-Length: " + bytes.Length.ToString(CultureInfo.InvariantCulture) +
                    "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY" +
                    "\r\nContent-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; frame-ancestors 'none'; form-action 'none'" +
                    "\r\nReferrer-Policy: no-referrer\r\nCross-Origin-Resource-Policy: same-origin\r\nConnection: close\r\n\r\n");
                if (!head)
                {
                    stream.Write(bytes, 0, bytes.Length);
                    if (file) Interlocked.Increment(ref downloads);
                }
            }
            catch (IOException) {}
            catch (SocketException) {}
            catch (InvalidOperationException) {}
            finally
            {
                client.Close();
                lock (gate) clients.Remove(client);
            }
        }

        private static string[] Headers(NetworkStream stream)
        {
            byte[] buffer = new byte[8192];
            int used = 0;
            Stopwatch watch = Stopwatch.StartNew();
            while (used < buffer.Length && watch.ElapsedMilliseconds < 5000)
            {
                int n = stream.Read(buffer, used, buffer.Length - used);
                if (n == 0) return null;
                for (int i = used; i < used + n; i++)
                {
                    if (buffer[i] == 0) return null;
                    if (i >= 3 && buffer[i - 3] == 13 && buffer[i - 2] == 10 && buffer[i - 1] == 13 && buffer[i] == 10)
                        return Encoding.ASCII.GetString(buffer, 0, i - 3).Split(new[] { "\r\n" }, StringSplitOptions.None);
                }
                used += n;
            }
            return null;
        }

        private static void Write(NetworkStream stream, string value)
        {
            byte[] data = Encoding.ASCII.GetBytes(value);
            stream.Write(data, 0, data.Length);
        }
        private static void Error(NetworkStream stream, string status)
        {
            Write(stream, "HTTP/1.1 " + status + "\r\nAllow: GET, HEAD\r\nCache-Control: no-store\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                running = false;
                if (timer != null) timer.Dispose();
                listener.Stop();
                foreach (var client in clients) client.Close();
                clients.Clear();
            }
        }

        private const string PairSteps = @"
<li>在副机上打开刚下载的文件，等待两台电脑显示配对码。</li>
<li>确认两边的代码相同，再分别点击同意。请只连接你自己的电脑。</li>
<li>移动鼠标试试跨屏。按 <kbd>F12</kbd> 可回到主机，点托盘图标可调整屏幕位置。</li>";

        private const string UpdateSteps = @"
<li>在副机打开刚下载的文件，确认更新。已安装版会清理「下载」文件夹里核实为邻屏的旧版和重复安装包。</li>
<li>等待副机重新连接。在主机点击邻屏托盘图标，查看连接状态。</li>
<li>选「更新并允许应用和整个桌面」后，这台主机即可直接拉回窗口和桌面。也可只授权应用，或保持逐次确认。</li>";

        private const string PairStepsEn = @"
<li>Open the downloaded file on the guest PC and wait for the pairing code to appear on both computers.</li>
<li>Verify that both codes match, then confirm on each PC. Only connect your own computers.</li>
<li>Move your mouse across the screen edge to test. Press <kbd>F12</kbd> to return to host, or click the tray icon to adjust layout.</li>";

        private const string UpdateStepsEn = @"
<li>Open the downloaded file on the guest PC and confirm the update. Installed copies clean verified old/duplicate installers in Downloads.</li>
<li>Wait for the guest to reconnect. Click the TwinDesk tray icon on the host to check status.</li>
<li>Choose ""Update & Allow Apps + Desktop"" to pull windows without repeated prompts, or choose apps-only / ask-each-time.</li>";

        private const string LandingEn = @"<!doctype html>
<html lang='en'><head><meta charset='utf-8'>
<meta name='viewport' content='width=device-width,initial-scale=1'>
<title>TwinDesk · {HEADING}</title>
<style>
*{box-sizing:border-box}
body{margin:0;color:#1c1d21;background:#f5f5f7;font:16px/1.7 'Segoe UI',system-ui,sans-serif}
main{max-width:690px;margin:auto;padding:clamp(20px,6vw,70px) 16px 28px}
header,.brand,.line{display:flex;align-items:center;gap:12px}
header{justify-content:space-between;margin:0 4px 22px;flex-wrap:wrap}
.brand{font-size:22px;font-weight:700}
.icon{width:44px;height:44px;position:relative;border-radius:13px;background:linear-gradient(145deg,#39bdff,#1965fa 53%,#4538cd)}
.icon:before,.icon:after{content:'';position:absolute;width:18px;height:12px;top:9px;left:6px;
border:2px solid #d8f3ff;border-radius:4px;background:linear-gradient(150deg,#65ceff,#204edb)}
.icon:after{top:18px;left:16px;border-color:#fff}
small,footer{color:#606673;font-size:13px}
article{background:white;padding:clamp(22px,5vw,42px);border:1px solid #e7e8ec;border-radius:22px;box-shadow:0 8px 28px #17295608}
h1{margin:0;font-size:clamp(24px,5vw,34px);line-height:1.35}
p{color:#515968;margin:12px 0 24px}
.line{flex-wrap:wrap;gap:10px 18px}
a{display:inline-flex;align-items:center;justify-content:center;gap:10px;padding:11px 23px;
border-radius:11px;background:#0068da;color:white;text-decoration:none;font-weight:700}
a:hover{background:#0056b8}a:focus-visible{outline:3px solid #087bff;outline-offset:4px}
a:before{content:'↓';font:22px/1 'Segoe UI',sans-serif}
ol{list-style:none;padding:24px 0 0;margin:28px 0 24px;border-top:1px solid #e7e8ec;counter-reset:steps}
li{counter-increment:steps;position:relative;padding-left:40px;margin-bottom:16px}
li:before{content:counter(steps);position:absolute;left:0;top:0;font:bold 14px/28px Arial;text-align:center;
width:28px;border-radius:50%;color:#005ebf;background:#e8f2ff}
li:last-child{margin-bottom:0}
kbd{padding:1px 5px;font:14px Consolas,monospace;border:1px solid #dfe1e7;border-radius:5px;background:#f5f5f7}
aside{font-size:14px;line-height:1.7;padding:14px 16px;border-radius:12px;background:#eff6ff;color:#1c426f}
aside strong{display:block;margin:0 0 3px;color:#0055b0}
footer{margin:18px 4px 0}
code{display:block;margin-top:4px;overflow-wrap:anywhere;font:13px/1.6 Consolas,monospace}
@media(max-width:460px){a{width:100%}.line{justify-content:center}}
</style></head><body><main>
<header><div class='brand'><span class='icon' aria-hidden='true'></span>TwinDesk</div>
<small>LAN Handoff · Closes by {EXPIRES}</small></header>
<article><h1>{HEADING}</h1>
<p>{INTRO}</p>
<div class='line'><a href='/download' download='TwinDesk.exe'>{DOWNLOAD}</a>
<small>Windows 10 / 11 · {KB} KB</small></div>
<ol>{STEPS}</ol>
<aside><strong>You control screen access</strong>Edge crossing only forwards keyboard and mouse. Persistent screen access applies only to this paired host and can be revoked anytime from the guest tray. A stop bar stays visible while sharing.</aside>
</article><footer>Use only on a trusted LAN and verify the address matches your host panel. This page stays open up to 30 minutes.
<br>SHA-256 Checksum<code>{SHA}</code></footer></main></body></html>";

        private const string Landing = @"<!doctype html>
<html lang='zh-CN'><head><meta charset='utf-8'>
<meta name='viewport' content='width=device-width,initial-scale=1'>
<title>邻屏 4 · {HEADING}</title>
<style>
*{box-sizing:border-box}
body{margin:0;color:#1c1d21;background:#f5f5f7;font:16px/1.7 'Microsoft YaHei UI','PingFang SC',sans-serif}
main{max-width:690px;margin:auto;padding:clamp(20px,6vw,70px) 16px 28px}
header,.brand,.line{display:flex;align-items:center;gap:12px}
header{justify-content:space-between;margin:0 4px 22px;flex-wrap:wrap}
.brand{font-size:22px;font-weight:700}
.icon{width:44px;height:44px;position:relative;border-radius:13px;background:linear-gradient(145deg,#39bdff,#1965fa 53%,#4538cd)}
.icon:before,.icon:after{content:'';position:absolute;width:18px;height:12px;top:9px;left:6px;
border:2px solid #d8f3ff;border-radius:4px;background:linear-gradient(150deg,#65ceff,#204edb)}
.icon:after{top:18px;left:16px;border-color:#fff}
small,footer{color:#606673;font-size:13px}
article{background:white;padding:clamp(22px,5vw,42px);border:1px solid #e7e8ec;border-radius:22px;box-shadow:0 8px 28px #17295608}
h1{margin:0;font-size:clamp(24px,5vw,34px);line-height:1.35}
p{color:#515968;margin:12px 0 24px}
.line{flex-wrap:wrap;gap:10px 18px}
a{display:inline-flex;align-items:center;justify-content:center;gap:10px;padding:11px 23px;
border-radius:11px;background:#0068da;color:white;text-decoration:none;font-weight:700}
a:hover{background:#0056b8}a:focus-visible{outline:3px solid #087bff;outline-offset:4px}
a:before{content:'↓';font:22px/1 'Segoe UI',sans-serif}
ol{list-style:none;padding:24px 0 0;margin:28px 0 24px;border-top:1px solid #e7e8ec;counter-reset:steps}
li{counter-increment:steps;position:relative;padding-left:40px;margin-bottom:16px}
li:before{content:counter(steps);position:absolute;left:0;top:0;font:bold 14px/28px Arial;text-align:center;
width:28px;border-radius:50%;color:#005ebf;background:#e8f2ff}
li:last-child{margin-bottom:0}
kbd{padding:1px 5px;font:14px Consolas,monospace;border:1px solid #dfe1e7;border-radius:5px;background:#f5f5f7}
aside{font-size:14px;line-height:1.7;padding:14px 16px;border-radius:12px;background:#eff6ff;color:#1c426f}
aside strong{display:block;margin:0 0 3px;color:#0055b0}
footer{margin:18px 4px 0}
code{display:block;margin-top:4px;overflow-wrap:anywhere;font:13px/1.6 Consolas,monospace}
@media(max-width:460px){a{width:100%}.line{justify-content:center}}
</style></head><body><main>
<header><div class='brand'><span class='icon' aria-hidden='true'></span>邻屏 4</div>
<small>局域网传送 · 最晚 {EXPIRES} 关闭</small></header>
<article><h1>{HEADING}</h1>
<p>{INTRO}</p>
<div class='line'><a href='/download' download='邻屏.exe'>{DOWNLOAD}</a>
<small>Windows 10 / 11　·　{KB} KB</small></div>
<ol>{STEPS}</ol>
<aside><strong>由你决定画面权限</strong>日常跨屏只传键鼠。长期授权只对已核对的主机生效，重启后保留，可在副机托盘撤销。画面传输期间副机顶部会显示停止按钮。</aside>
</article><footer>请只在可信的局域网内使用，并确认地址与主机面板一致。下载页最多开放 30 分钟。
<br>文件校验值（SHA-256）<code>{SHA}</code></footer></main></body></html>";
    }
}
