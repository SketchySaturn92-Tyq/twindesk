using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using TwinDesk;

// Only arbitrary bytes in a newly created temporary file. Nothing is executed.
internal static class HandOffChecks
{
    private static readonly IPAddress Local = IPAddress.Loopback;
    private static readonly IPAddress Mask = IPAddress.Parse("255.255.255.255");
    private static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception(description);
    }

    private static byte[] Request(Uri uri, string method, string path, int status, out string headers, string host = null)
    {
        using (var c = new TcpClient(new IPEndPoint(Local, 0)))
        using (var data = new MemoryStream())
        {
            c.ReceiveTimeout = 5000;
            c.SendTimeout = 5000;
            c.Connect(Local, uri.Port);
            var stream = c.GetStream();
            byte[] request = Encoding.ASCII.GetBytes(method + " " + path + " HTTP/1.1\r\nHost: " + (host ?? uri.Authority) +
                "\r\nAccept: */*\r\nConnection: close\r\n\r\n");
            stream.Write(request, 0, request.Length - 2);
            stream.Write(request, request.Length - 2, 2);
            stream.CopyTo(data);
            byte[] response = data.ToArray();
            int end = Encoding.ASCII.GetString(response, 0, Math.Min(response.Length, 8192)).IndexOf("\r\n\r\n", StringComparison.Ordinal);
            Check(end >= 0, "incomplete response headers");
            headers = Encoding.ASCII.GetString(response, 0, end);
            Check(headers.StartsWith("HTTP/1.1 " + status + " ", StringComparison.Ordinal), method + " " + path + " returned " + headers);
            int size = response.Length - end - 4;
            byte[] body = new byte[size];
            Buffer.BlockCopy(response, end + 4, body, 0, size);
            if (method != "HEAD") Check(headers.Contains("Content-Length: " + size), "length mismatch");
            return body;
        }
    }

    private static void Verify(string file, byte[] original)
    {
        Uri uri;
        using (var app = new Handoff(Local, Mask, 0, file))
        {
            Check(!app.Running, "unexpected automatic startup");
            app.Start();
            uri = new Uri(app.Url);
            Check(app.Running && uri.Host == "127.0.0.1" && uri.Port > 0, "bad endpoint");
            bool busy = false;
            using (var other = new Handoff(Local, Mask, uri.Port, file))
            {
                try { other.Start(); }
                catch (SocketException) { busy = true; }
            }
            Check(busy, "failed to report address collision");
            File.WriteAllBytes(file, new byte[] { 1, 2, 3 }); // Snapshot should still match original.
            string headers, sha;
            using (var hash = SHA256.Create()) sha = BitConverter.ToString(hash.ComputeHash(original)).Replace("-", "");
            byte[] root = Request(uri, "GET", "/", 200, out headers);
            string html = Encoding.UTF8.GetString(root);
            Check(headers.Contains("text/html") && html.Contains("邻屏") && html.Contains(sha) && html.Contains("href='/download'"),
                "page or SHA-256 mismatch");
            Check(!html.Contains("<script") && !html.Contains("http://") && !html.Contains("https://") && !html.Contains(file),
                "unexpected scripts, links or local file path");
            Check(Request(uri, "HEAD", "/", 200, out headers).Length == 0 && headers.Contains("Content-Length: " + root.Length), "HEAD /");
            Check(Request(uri, "HEAD", "/download", 200, out headers).Length == 0 &&
                headers.Contains("Content-Length: " + original.Length) && headers.Contains("filename*=UTF-8''%E9%82%BB%E5%B1%8F.exe"), "HEAD /download");
            Check(app.Downloads == 0, "HEAD was incorrectly counted");
            Console.WriteLine("PASS isolated endpoint, address conflict, static page, SHA-256 and HEAD");
            byte[] result = Request(uri, "GET", "/download", 200, out headers);
            Check(headers.Contains("application/octet-stream") && headers.Contains("attachment;") && result.SequenceEqual(original),
                "download differs from snapshot");
            Check(app.Downloads == 1, "download count");
            Console.WriteLine("PASS byte-for-byte 2 MiB attachment and download counter");
            foreach (var path in new[] { "/other", "/download?file=test", "/../test", "/%2e%2e/", "/download/", "/Download" })
                Check(Request(uri, "GET", path, 404, out headers).Length == 0, "unexpected body");
            Request(uri, "POST", "/download", 405, out headers);
            Request(uri, "GET", "/download", 403, out headers, "example.invalid");
            Check(app.Downloads == 1, "rejected request counted");
            Console.WriteLine("PASS unlisted paths, methods and foreign Host rejected");
            using (var pending = new TcpClient(new IPEndPoint(Local, 0)))
            {
                pending.Connect(Local, uri.Port);
                app.Dispose();
                Check(!app.Running, "did not stop");
            }
        }
        using (var rebound = new Handoff(Local, Mask, uri.Port, file)) rebound.Start();
        Console.WriteLine("PASS shutdown and rebind");
    }

    public static void Main()
    {
        string path = Path.Combine(Path.GetTempPath(), "TwinDeskCheck-" + Guid.NewGuid().ToString("N") + ".exe");
        try
        {
            byte[] data = new byte[2 * 1024 * 1024];
            new Random(1001).NextBytes(data);
            File.WriteAllBytes(path, data);
            Verify(path, data);
            using (var longFile = File.OpenWrite(path)) longFile.SetLength(data.Length + 1);
            bool limited = false;
            try { using (var unused = new Handoff(Local, Mask, 0, path)) {} }
            catch (IOException) { limited = true; }
            Check(limited, "oversized file accepted");
            Console.WriteLine("PASS 2 MiB + 1 rejected");
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); Environment.ExitCode = 1; }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
