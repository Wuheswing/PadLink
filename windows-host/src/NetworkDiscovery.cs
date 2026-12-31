using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace PadLinkHost
{
    public class EndpointInfo
    {
        public string Ip;
        public string Category; // "usbOrHotspot", "tailscaleOrWan", "lanWiFi"
        public string Label;
        public string AdapterName;
    }

    public class NetworkDiscovery : IDisposable
    {
        private readonly HostConfig _config;
        private UdpClient _udpServer;
        private UdpClient _mdnsSocket;
        private volatile bool _running;
        private Thread _udpThread;
        private Thread _mdnsThread;
        private Thread _announceThread;

        public NetworkDiscovery(HostConfig config)
        {
            _config = config;
        }

        public static List<EndpointInfo> EnumerateEndpoints()
        {
            List<EndpointInfo> list = new List<EndpointInfo>();
            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface nic = nics[i];
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                    string desc = ((nic.Name ?? "") + " " + (nic.Description ?? "")).ToLowerInvariant();
                    IPInterfaceProperties props = nic.GetIPProperties();
                    foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string ip = ua.Address.ToString();
                        if (ip.StartsWith("127.") || ip.StartsWith("169.254.")) continue;

                        EndpointInfo info = new EndpointInfo();
                        info.Ip = ip;
                        info.AdapterName = nic.Name;

                        byte[] b = ua.Address.GetAddressBytes();
                        bool isTailscaleRange = (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
                        bool isAppleOrRndis = desc.Contains("apple mobile device") || desc.Contains("rndis") || desc.Contains("usb") || ip.StartsWith("172.20.10.") || ip.StartsWith("192.168.137.");
                        bool isVpn = desc.Contains("tailscale") || desc.Contains("zerotier") || desc.Contains("wireguard") || isTailscaleRange;

                        if (isAppleOrRndis)
                        {
                            info.Category = "usbOrHotspot";
                            info.Label = ip.StartsWith("172.20.10.") ? "iPhone/iPad USB·热点" :
                                         ip.StartsWith("192.168.137.") ? "Windows 移动热点" : "USB 有线直连";
                        }
                        else if (isVpn)
                        {
                            info.Category = "tailscaleOrWan";
                            info.Label = desc.Contains("zerotier") ? "ZeroTier 虚拟网" : "Tailscale / 虚拟组网";
                        }
                        else
                        {
                            info.Category = "lanWiFi";
                            info.Label = "同一 Wi-Fi / 局域网";
                        }
                        list.Add(info);
                    }
                }
            }
            catch { }

            list.Sort(delegate(EndpointInfo a, EndpointInfo b)
            {
                int ra = RankCategory(a.Category);
                int rb = RankCategory(b.Category);
                if (ra != rb) return ra.CompareTo(rb);
                return string.CompareOrdinal(a.Ip, b.Ip);
            });
            return list;
        }

        private static int RankCategory(string cat)
        {
            if (cat == "usbOrHotspot") return 0;
            if (cat == "lanWiFi") return 1;
            return 2;
        }

        public static List<string> GetAllIpStrings()
        {
            List<EndpointInfo> eps = EnumerateEndpoints();
            List<string> ips = new List<string>(eps.Count);
            for (int i = 0; i < eps.Count; i++) ips.Add(eps[i].Ip);
            return ips;
        }

        public static string BuildEndpointsJsonArray(List<EndpointInfo> eps)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("[");
            for (int i = 0; i < eps.Count; i++)
            {
                if (i > 0) sb.Append(",");
                sb.Append("{\"ip\":\"").Append(MiniJson.Escape(eps[i].Ip)).Append("\"");
                sb.Append(",\"category\":\"").Append(MiniJson.Escape(eps[i].Category)).Append("\"");
                sb.Append(",\"label\":\"").Append(MiniJson.Escape(eps[i].Label)).Append("\"}");
            }
            sb.Append("]");
            return sb.ToString();
        }

        public string BuildHostInfoJson()
        {
            List<EndpointInfo> eps = EnumerateEndpoints();
            StringBuilder ipsArr = new StringBuilder("[");
            for (int i = 0; i < eps.Count; i++)
            {
                if (i > 0) ipsArr.Append(",");
                ipsArr.Append("\"").Append(MiniJson.Escape(eps[i].Ip)).Append("\"");
            }
            ipsArr.Append("]");

            StringBuilder sb = new StringBuilder();
            sb.Append("{\"deviceId\":\"").Append(MiniJson.Escape(_config.DeviceId)).Append("\"");
            sb.Append(",\"hostName\":\"").Append(MiniJson.Escape(_config.HostName)).Append("\"");
            sb.Append(",\"port\":").Append(_config.TcpPort);
            sb.Append(",\"udpPort\":").Append(_config.UdpPort);
            sb.Append(",\"version\":").Append(ProtocolConstants.ProtocolVersion);
            sb.Append(",\"bleUuid\":\"").Append(ProtocolConstants.BleServiceUuid).Append("\"");
            sb.Append(",\"ips\":").Append(ipsArr.ToString());
            sb.Append(",\"endpoints\":").Append(BuildEndpointsJsonArray(eps));
            sb.Append(",\"relayEnabled\":").Append(_config.RelayEnabled && !string.IsNullOrWhiteSpace(_config.RelayUrl) ? "true" : "false");
            sb.Append(",\"relayRoom\":\"").Append(MiniJson.Escape(_config.DeviceId)).Append("\"");
            sb.Append("}");
            return sb.ToString();
        }

        public void Start()
        {
            if (_running) return;
            _running = true;

            // 1. UDP Discovery Responder (port 9871)
            try
            {
                _udpServer = new UdpClient();
                _udpServer.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _udpServer.EnableBroadcast = true;
                _udpServer.Client.Bind(new IPEndPoint(IPAddress.Any, _config.UdpPort));

                _udpThread = new Thread(UdpLoop);
                _udpThread.IsBackground = true;
                _udpThread.Start();

                _announceThread = new Thread(AnnounceLoop);
                _announceThread.IsBackground = true;
                _announceThread.Start();
            }
            catch { }

            // 2. Lightweight mDNS Responder for _padlink._tcp.local. (224.0.0.251:5353)
            try
            {
                _mdnsSocket = new UdpClient();
                _mdnsSocket.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _mdnsSocket.Client.Bind(new IPEndPoint(IPAddress.Any, 5353));
                _mdnsSocket.JoinMulticastGroup(IPAddress.Parse("224.0.0.251"));
                _mdnsSocket.MulticastLoopback = false;

                _mdnsThread = new Thread(MdnsLoop);
                _mdnsThread.IsBackground = true;
                _mdnsThread.Start();
            }
            catch { }
        }

        private void UdpLoop()
        {
            while (_running && _udpServer != null)
            {
                try
                {
                    IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                    byte[] data = _udpServer.Receive(ref remote);
                    if (data == null || data.Length == 0) continue;
                    string msg = Encoding.UTF8.GetString(data).Trim();
                    if (msg.StartsWith(ProtocolConstants.UdpDiscoveryProbe, StringComparison.Ordinal))
                    {
                        byte[] reply = Encoding.UTF8.GetBytes(BuildHostInfoJson());
                        _udpServer.Send(reply, reply.Length, remote);
                    }
                }
                catch
                {
                    if (!_running) break;
                    Thread.Sleep(100);
                }
            }
        }

        private void AnnounceLoop()
        {
            while (_running)
            {
                try
                {
                    byte[] packet = Encoding.UTF8.GetBytes(BuildHostInfoJson());
                    if (_udpServer != null)
                    {
                        _udpServer.Send(packet, packet.Length, new IPEndPoint(IPAddress.Broadcast, _config.UdpPort));
                    }
                }
                catch { }

                for (int i = 0; i < 40 && _running; i++)
                {
                    Thread.Sleep(100);
                }
            }
        }

        private void MdnsLoop()
        {
            byte[] probePattern = Encoding.ASCII.GetBytes("_padlink");
            while (_running && _mdnsSocket != null)
            {
                try
                {
                    IPEndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                    byte[] data = _mdnsSocket.Receive(ref remote);
                    if (data == null || data.Length < 12) continue;
                    // Only respond to queries (QR bit == 0)
                    if ((data[2] & 0x80) != 0) continue;
                    if (IndexOfBytes(data, probePattern) < 0) continue;

                    byte[] resp = BuildMdnsResponse();
                    if (resp != null && resp.Length > 0)
                    {
                        _mdnsSocket.Send(resp, resp.Length, new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353));
                    }
                }
                catch
                {
                    if (!_running) break;
                    Thread.Sleep(150);
                }
            }
        }

        private byte[] BuildMdnsResponse()
        {
            List<EndpointInfo> eps = EnumerateEndpoints();
            if (eps.Count == 0) return null;

            string safeId = SanitizeDnsLabel(_config.DeviceId);
            string instanceLabel = "PadLink-" + safeId;
            string hostLabel = "padlink-" + safeId.ToLowerInvariant();
            string serviceName = "_padlink._tcp.local";
            string instanceFqdn = instanceLabel + "._padlink._tcp.local";
            string hostFqdn = hostLabel + ".local";

            using (MemoryStream ms = new MemoryStream())
            {
                // Header: ID=0, Flags=0x8400 (Response, Authoritative), QDCOUNT=0, ANCOUNT=3+len(eps)
                ushort anCount = (ushort)(3 + eps.Count);
                ms.Write(new byte[] { 0, 0, 0x84, 0x00, 0, 0, (byte)(anCount >> 8), (byte)(anCount & 0xFF), 0, 0, 0, 0 }, 0, 12);

                // 1. PTR _padlink._tcp.local -> instanceFqdn
                WriteDnsName(ms, serviceName);
                WriteRecordHeader(ms, 12, 0x0001, 120);
                byte[] ptrRdata = EncodeDnsNameBytes(instanceFqdn);
                WriteU16BE(ms, (ushort)ptrRdata.Length);
                ms.Write(ptrRdata, 0, ptrRdata.Length);

                // 2. SRV instanceFqdn -> port + hostFqdn
                WriteDnsName(ms, instanceFqdn);
                WriteRecordHeader(ms, 33, 0x8001, 120);
                byte[] hostBytes = EncodeDnsNameBytes(hostFqdn);
                WriteU16BE(ms, (ushort)(6 + hostBytes.Length));
                WriteU16BE(ms, 0); // priority
                WriteU16BE(ms, 0); // weight
                WriteU16BE(ms, (ushort)_config.TcpPort);
                ms.Write(hostBytes, 0, hostBytes.Length);

                // 3. TXT instanceFqdn
                WriteDnsName(ms, instanceFqdn);
                WriteRecordHeader(ms, 16, 0x8001, 120);
                byte[] txt1 = Encoding.UTF8.GetBytes("id=" + _config.DeviceId);
                byte[] txt2 = Encoding.UTF8.GetBytes("name=" + (_config.HostName ?? "PC"));
                byte[] txt3 = Encoding.UTF8.GetBytes("v=1");
                int txtLen = (1 + txt1.Length) + (1 + txt2.Length) + (1 + txt3.Length);
                WriteU16BE(ms, (ushort)txtLen);
                ms.WriteByte((byte)Math.Min(255, txt1.Length)); ms.Write(txt1, 0, Math.Min(255, txt1.Length));
                ms.WriteByte((byte)Math.Min(255, txt2.Length)); ms.Write(txt2, 0, Math.Min(255, txt2.Length));
                ms.WriteByte((byte)Math.Min(255, txt3.Length)); ms.Write(txt3, 0, Math.Min(255, txt3.Length));

                // 4. A records for all active IPv4 endpoints
                for (int i = 0; i < eps.Count; i++)
                {
                    IPAddress addr;
                    if (!IPAddress.TryParse(eps[i].Ip, out addr)) continue;
                    byte[] ipBytes = addr.GetAddressBytes();
                    if (ipBytes.Length != 4) continue;
                    WriteDnsName(ms, hostFqdn);
                    WriteRecordHeader(ms, 1, 0x8001, 120);
                    WriteU16BE(ms, 4);
                    ms.Write(ipBytes, 0, 4);
                }
                return ms.ToArray();
            }
        }

        private static string SanitizeDnsLabel(string s)
        {
            if (string.IsNullOrEmpty(s)) return "host";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-')
                    sb.Append(c);
            }
            return sb.Length > 0 ? sb.ToString() : "host";
        }

        private static byte[] EncodeDnsNameBytes(string fqdn)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                WriteDnsName(ms, fqdn);
                return ms.ToArray();
            }
        }

        private static void WriteDnsName(MemoryStream ms, string fqdn)
        {
            string[] parts = fqdn.Split('.');
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Length == 0) continue;
                byte[] lb = Encoding.UTF8.GetBytes(parts[i]);
                int len = Math.Min(63, lb.Length);
                ms.WriteByte((byte)len);
                ms.Write(lb, 0, len);
            }
            ms.WriteByte(0);
        }

        private static void WriteRecordHeader(MemoryStream ms, ushort type, ushort cls, uint ttl)
        {
            WriteU16BE(ms, type);
            WriteU16BE(ms, cls);
            ms.WriteByte((byte)((ttl >> 24) & 0xFF));
            ms.WriteByte((byte)((ttl >> 16) & 0xFF));
            ms.WriteByte((byte)((ttl >> 8) & 0xFF));
            ms.WriteByte((byte)(ttl & 0xFF));
        }

        private static void WriteU16BE(MemoryStream ms, ushort v)
        {
            ms.WriteByte((byte)((v >> 8) & 0xFF));
            ms.WriteByte((byte)(v & 0xFF));
        }

        private static int IndexOfBytes(byte[] hay, byte[] needle)
        {
            for (int i = 0; i <= hay.Length - needle.Length; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    byte a = hay[i + j];
                    byte b = needle[j];
                    if (a >= 'A' && a <= 'Z') a = (byte)(a + 32);
                    if (b >= 'A' && b <= 'Z') b = (byte)(b + 32);
                    if (a != b) { match = false; break; }
                }
                if (match) return i;
            }
            return -1;
        }

        public void Dispose()
        {
            _running = false;
            try { if (_udpServer != null) _udpServer.Close(); } catch { }
            try { if (_mdnsSocket != null) _mdnsSocket.Close(); } catch { }
            _udpServer = null;
            _mdnsSocket = null;
        }
    }
}
