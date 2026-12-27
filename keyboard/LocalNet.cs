using System;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace TwinDesk
{
    internal sealed class LocalNet
    {
        public const int Port = 45838, WebPort = 8787;
        public readonly IPAddress Address, Mask;
        readonly uint self, network, broadcast;

        static uint Number(IPAddress address)
        {
            byte[] octets = address.GetAddressBytes();
            return ((uint)octets[0] << 24) | ((uint)octets[1] << 16) |
                   ((uint)octets[2] << 8) | octets[3];
        }

        static bool Private(uint ip)
        {
            return (ip >> 24) == 10 || (ip >> 20) == 0xac1 || (ip >> 16) == 0xc0a8;
        }

        LocalNet(IPAddress address, IPAddress mask)
        {
            Address = address;
            Mask = mask;
            self = Number(address);
            uint bits = Number(mask);
            network = self & bits;
            broadcast = network | ~bits;
        }

        public bool Local(IPAddress ip)
        {
            if (ip == null || ip.AddressFamily != AddressFamily.InterNetwork) return false;
            uint n = Number(ip);
            return n != self && n > network && n < broadcast && Private(n);
        }

        static bool IsLan(NetworkInterface nic)
        {
            if (nic.OperationalStatus != OperationalStatus.Up || !nic.Supports(NetworkInterfaceComponent.IPv4))
                return false;
            switch (nic.NetworkInterfaceType)
            {
                case NetworkInterfaceType.Ethernet:
                case NetworkInterfaceType.GigabitEthernet:
                case NetworkInterfaceType.FastEthernetFx:
                case NetworkInterfaceType.FastEthernetT:
                case NetworkInterfaceType.Wireless80211:
                    break;
                default:
                    return false;
            }
            // Some software adapters report Ethernet even for an overlay network.
            string name = nic.Description + " " + nic.Name;
            foreach (string marker in new[] { "Virtual", "VMware", "vEthernet", "Hyper-V", "TAP-",
                "VPN", "WireGuard", "Wintun", "Tailscale", "ZeroTier", "Hamachi", "Docker", "虚拟" })
                if (name.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0) return false;
            return true;
        }

        public static LocalNet Current()
        {
            LocalNet best = null;
            int highest = -1;
            NetworkInterface[] adapters;
            try { adapters = NetworkInterface.GetAllNetworkInterfaces(); }
            catch (NetworkInformationException) { return null; }
            foreach (NetworkInterface nic in adapters)
            {
                try
                {
                    if (!IsLan(nic)) continue;
                    IPInterfaceProperties info = nic.GetIPProperties();
                    foreach (UnicastIPAddressInformation addr in info.UnicastAddresses)
                    {
                        if (addr.Address.AddressFamily != AddressFamily.InterNetwork ||
                            addr.DuplicateAddressDetectionState != DuplicateAddressDetectionState.Preferred ||
                            addr.IPv4Mask == null || !Private(Number(addr.Address))) continue;
                        uint hosts = ~Number(addr.IPv4Mask);
                        if (hosts < 3 || hosts > 0xffffff || (hosts & (hosts + 1)) != 0) continue;
                        var candidate = new LocalNet(addr.Address, addr.IPv4Mask);
                        // Never derive a discovery destination outside the RFC 1918 range.
                        if (!Private(candidate.network) || !Private(candidate.broadcast) ||
                            candidate.self == candidate.network || candidate.self == candidate.broadcast) continue;
                        int score = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 0 : 1;
                        foreach (GatewayIPAddressInformation gateway in info.GatewayAddresses)
                            if (candidate.Local(gateway.Address)) { score += 2; break; }
                        if (score > highest) { best = candidate; highest = score; }
                    }
                }
                catch (NetworkInformationException) { } // adapter removed during enumeration
                catch (SocketException) { }
            }
            return best;
        }

        // Discovery identifies a candidate only. Peer.Authenticate must verify
        // both certificates before enabling input. No keys or host names are sent.
        const int NonceSize = 16;
        static byte[] Header(string anchor)
        {
            if (anchor == null || anchor.Length != 64) return null;
            foreach (char ch in anchor) if (!Uri.IsHexDigit(ch)) return null;
            return Encoding.ASCII.GetBytes("?TwinDesk/Keyboard/1/" + anchor.ToUpperInvariant() + "/");
        }

        static bool Match(byte[] message, byte[] pattern)
        {
            for (int i = 0; i < pattern.Length; ++i)
                if (message[i] != pattern[i]) return false;
            return true;
        }

        static void Configure(Socket socket, IPAddress addr, int port)
        {
            socket.ExclusiveAddressUse = true;
            socket.Ttl = 1;
            socket.ReceiveTimeout = 80;
            socket.SendTimeout = 60;
            socket.Bind(new IPEndPoint(addr, port));
        }

        IPEndPoint Receive(Socket socket, byte[] buffer, int waitMs)
        {
            if (waitMs>0 && !socket.Poll(waitMs * 1000, SelectMode.SelectRead)) return null;
            EndPoint sender = new IPEndPoint(IPAddress.Any, 0);
            try
            {
                if (socket.ReceiveFrom(buffer, ref sender) != buffer.Length - 1) return null;
                var source = (IPEndPoint)sender;
                return source.Port > 0 && Local(source.Address) ? source : null;
            }
            catch (SocketException ex)
            {
                if (ex.SocketErrorCode == SocketError.MessageSize ||
                    ex.SocketErrorCode == SocketError.TimedOut ||
                    ex.SocketErrorCode == SocketError.ConnectionReset) return null;
                throw;
            }
        }

        // Run on the listener's worker thread. Wildcard binding is needed to
        // receive subnet broadcasts on Windows. Reply only to a matching query.
        volatile Socket responder;
        public void StopAnnounce()
        {
            var udp=responder;
            if(udp!=null)try{udp.Close();}catch{}
        }
        public void Announce(string anchor, Func<bool> running)
        {
            byte[] header = Header(anchor);
            if (header == null || !running()) return;
            byte[] buffer = new byte[header.Length + NonceSize + 1];
            while (running())
            {
                try
                {
                    using (var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                    {
                        Configure(udp, IPAddress.Any, Port);
                        udp.ReceiveTimeout=0;
                        responder=udp;
                        while (running())
                        {
                            IPEndPoint sender = Receive(udp, buffer, 0);
                            if (sender == null || !Match(buffer, header) || !running()) continue;
                            buffer[0] = (byte)'!';
                            udp.SendTo(buffer, 0, buffer.Length - 1, SocketFlags.None, sender);
                        }
                    }
                }
                catch (SocketException)
                {
                    // A temporary adapter or socket failure must not disable rediscovery.
                    for (int i = 0; i < 10 && running(); i++) System.Threading.Thread.Sleep(80);
                }
            }
        }

        public IPAddress Find(string anchor, Func<bool> running)
        {
            var timer = Stopwatch.StartNew();
            byte[] header = Header(anchor);
            if (header == null || !running()) return null;
            byte[] request = new byte[header.Length + NonceSize];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(request);
            Buffer.BlockCopy(header, 0, request, 0, header.Length);
            byte[] expected = (byte[])request.Clone();
            expected[0] = (byte)'!';
            byte[] buffer = new byte[request.Length + 1];
            byte[] dest = Address.GetAddressBytes(), mask = Mask.GetAddressBytes();
            for (int i = 0; i < 4; i++) dest[i] |= (byte)(mask[i] ^ 255);
            var endpoint = new IPEndPoint(new IPAddress(dest), Port);
            try
            {
                using (var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    Configure(udp, Address, 0);
                    udp.EnableBroadcast = true;
                    long next = 0;
                    while (timer.ElapsedMilliseconds < 1170 && running())
                    {
                        if (timer.ElapsedMilliseconds >= next)
                        {
                            udp.SendTo(request, endpoint);
                            next = timer.ElapsedMilliseconds + 400;
                        }
                        IPEndPoint sender = Receive(udp, buffer, 65);
                        if (sender != null && sender.Port == Port && Match(buffer, expected) && running())
                            return sender.Address;
                    }
                }
            }
            catch (SocketException) { }
            return null;
        }
    }
}
