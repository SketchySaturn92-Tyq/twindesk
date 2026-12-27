using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Linq;
using System.Collections.Generic;

namespace TwinDesk
{
    internal sealed class Device : IDisposable
    {
        public readonly string Folder;
        public readonly X509Certificate2 Certificate;
        public readonly string Fingerprint;
        public static readonly string DataFolder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TwinDesk","Keyboard");
        static readonly byte[] Entropy=Encoding.UTF8.GetBytes("TwinDesk/Keyboard/Device/1");
        public static string Finger(X509Certificate cert)
        {
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(cert.GetRawCertData())).Replace("-","");
        }
        public Device(string folder)
        {
            Folder=folder;Directory.CreateDirectory(folder);
            string filename=Path.Combine(folder,"device.dat");
            if(!File.Exists(filename))
            {
                using(var key=new RSACryptoServiceProvider(2048))
                {
                    key.PersistKeyInCsp=false;
                    var request=new CertificateRequest("CN=TwinDesk-Input",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                    request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
                    request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature|X509KeyUsageFlags.KeyEncipherment,true));
                    using(var c=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddYears(5)))
                        Save("device.dat",c.Export(X509ContentType.Pfx));
                }
            }
            byte[] plain=Load("device.dat");
            try{Certificate=new X509Certificate2(plain);}finally{Array.Clear(plain,0,plain.Length);}
            Fingerprint=Finger(Certificate);
        }
        byte[] Load(string name)
        {
            return ProtectedData.Unprotect(File.ReadAllBytes(Path.Combine(Folder,name)),Entropy,DataProtectionScope.CurrentUser);
        }
        void Save(string name,byte[] data)
        {
            string path=Path.Combine(Folder,name),temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            File.WriteAllBytes(temp,ProtectedData.Protect(data,Entropy,DataProtectionScope.CurrentUser));
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        }
        public string Trust
        {
            get
            {
                if(!File.Exists(Path.Combine(Folder,"peer.dat")))return "";
                var x=Encoding.ASCII.GetString(Load("peer.dat"));
                if(x.Length!=64||!x.All(c=>Uri.IsHexDigit(c)))throw new InvalidDataException(Lang.T("配对记录异常。","Invalid pairing record."));
                return x;
            }
        }
        public void Remember(string pin)
        {
            if(pin==null || pin.Length!=64 || !pin.All(c=>Uri.IsHexDigit(c)) || pin==Fingerprint)throw new InvalidDataException();
            File.Delete(Path.Combine(Folder,"view.dat"));
            Save("peer.dat",Encoding.ASCII.GetBytes(pin));
        }
        // Local grant scoped to both certificate identities and Windows user.
        // 0 ask, 1 individual apps, 2 apps and desktop. No wire setter.
        public int ViewAccess(string pin)
        {
            try{
                if(string.IsNullOrEmpty(pin)||pin!=Trust||!File.Exists(Path.Combine(Folder,"view.dat")))return 0;
                var value=Encoding.ASCII.GetString(Load("view.dat"));
                var key=Fingerprint+"/"+pin+"/";
                return value==key+"2"?2:value==key+"1"?1:0;
            }catch(CryptographicException){}catch(IOException){}catch(UnauthorizedAccessException){}
            return 0;
        }
        public void SetViewAccess(string pin,int level)
        {
            if(string.IsNullOrEmpty(pin)||pin!=Trust||pin==Fingerprint||level<0||level>2)
                throw new InvalidDataException(Lang.T("配对已改变，未保存画面权限。","Pairing changed; screen access not saved."));
            if(level==0)File.Delete(Path.Combine(Folder,"view.dat"));
            else Save("view.dat",Encoding.ASCII.GetBytes(Fingerprint+"/"+pin+"/"+level));
        }
        public void Forget(){File.Delete(Path.Combine(Folder,"peer.dat"));File.Delete(Path.Combine(Folder,"view.dat"));}
        public void Dispose(){Certificate.Dispose();}
    }

    internal sealed class Peer : IDisposable
    {
        public readonly TcpClient Client;
        public readonly SslStream Tls;
        public readonly string Address;
        public string Name {get;private set;}
        public string Pin {get;private set;}
        public bool NewPair {get;private set;}
        readonly bool host;
        readonly Device device;
        readonly string expected;
        readonly bool enrolling;
        public Peer(TcpClient socket,bool main,Device identity,string anchor,bool canPair)
        {
            Client=socket;host=main;device=identity;enrolling=canPair;
            var trusted=identity.Trust;
            if(main!=(anchor==identity.Fingerprint))throw new AuthenticationException(Lang.T("设备身份不匹配。","Device identity mismatch."));
            if(!main&&trusted.Length!=0&&anchor!=trusted)throw new AuthenticationException(Lang.T("请先在副机解除之前的配对。","Please unpair the previous host on the guest first."));
            expected=main?trusted:anchor;
            if(expected.Length==0&&!enrolling)throw new AuthenticationException(Lang.T("主机没有开放新配对。","Host is not accepting new pairings."));
            Address=((IPEndPoint)socket.Client.RemoteEndPoint).Address.ToString();
            socket.NoDelay=true;socket.SendTimeout=3500;socket.ReceiveTimeout=5000;
            Tls=new SslStream(socket.GetStream(),false,Verify,Select);
        }
        X509Certificate Select(object s,string target,X509CertificateCollection local,X509Certificate remote,string[] names)
        {
            return device.Certificate;
        }
        bool Verify(object s,X509Certificate cert,X509Chain chain,SslPolicyErrors error)
        {
            if(cert==null)return false;
            using(var x=new X509Certificate2(cert))
            {
                if(x.Subject!="CN=TwinDesk-Input"||x.NotAfter<DateTime.Now||x.NotBefore>DateTime.Now)return false;
                Pin=Device.Finger(x);
                if(Pin==device.Fingerprint)return false;
                if(expected.Length>0)return Pin==expected;
                return host&&enrolling;
            }
        }
        public byte[] Read(int n)
        {
            byte[] data=new byte[n];
            for(int i=0;i<n;)
            {
                int k=Tls.Read(data,i,n-i);if(k<=0)throw new EndOfStreamException();i+=k;
            }
            return data;
        }
        void SendByte(byte value){Tls.Write(new byte[]{value},0,1);}
        public void Authenticate(Func<string,string,bool> consent)
        {
            // Provisioned host pin and mutually authenticated client certificate.
            // Never start the KVM input channel until both ends have matched or approved.
            if(host)Tls.AuthenticateAsServer(device.Certificate,true,SslProtocols.Tls12,false);
            else Tls.AuthenticateAsClient("TwinDesk-Input",new X509CertificateCollection(new X509Certificate[]{device.Certificate}),SslProtocols.Tls12,false);
            if(!Tls.IsMutuallyAuthenticated||!Tls.IsEncrypted||!Tls.IsSigned||String.IsNullOrEmpty(Pin)||
              Pin!=Device.Finger(Tls.RemoteCertificate)||(expected.Length!=0&&expected!=Pin))
                throw new AuthenticationException(Lang.T("认证失败。","Authentication failed."));
            byte[] name=Encoding.UTF8.GetBytes(Environment.MachineName);
            if(name.Length>120)throw new InvalidDataException();
            byte[] hello=new byte[]{84,68,75,2,(byte)(device.Trust==Pin?1:0),(byte)name.Length}.Concat(name).ToArray();
            Tls.Write(hello,0,hello.Length);
            var msg=Read(6);
            if(msg[0]!=84||msg[1]!=68||msg[2]!=75||msg[3]!=2||msg[4]>1||msg[5]>120||msg[5]==0)throw new InvalidDataException();
            Name=new string(Encoding.UTF8.GetString(Read(msg[5])).Where(c=>char.IsLetterOrDigit(c)||c=='-'||c=='_').ToArray());
            if(Name.Length==0)Name=Address;
            NewPair=msg[4]!=1||device.Trust!=Pin;
            Client.ReceiveTimeout=125000;
            if(NewPair)
            {
                if(!enrolling && device.Trust!=Pin)throw new AuthenticationException(Lang.T("未开放配对。","Pairing is not open."));
                var code=host?Pin:device.Fingerprint;
                bool accept=consent(Name,code.Substring(0,4)+"  "+code.Substring(4,4)+"  "+code.Substring(8,4));
                SendByte((byte)(accept?1:0));
                if(!accept||Read(1)[0]!=1)throw new OperationCanceledException(Lang.T("本次配对已取消。","Pairing cancelled."));
                device.Remember(Pin);
            }
            SendByte(42);
            if(Read(1)[0]!=42)throw new AuthenticationException();
            Client.ReceiveTimeout=4500;
        }
        public void Dispose()
        {
            try{Client.Close();}catch{}
            try{Tls.Dispose();}catch{}
        }
    }
}
