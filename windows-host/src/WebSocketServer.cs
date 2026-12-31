using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace PadLinkHost
{
    public class ActiveSessionInfo
    {
        public string SessionId;
        public string ClientId;
        public string ClientName;
        public string Channel; // "局域网/Wi-Fi", "中继 Relay", "蓝牙 BLE"
        public string RemoteEndpoint;
        public int Fps;
        public DateTime ConnectedAt;
    }

    public class WebSocketSession
    {
        private readonly Stream _stream;
        private readonly Action _closeAction;
        private readonly HostConfig _config;
        private readonly InputInjector _injector;
        private readonly Action<WebSocketSession> _onAuthenticated;
        private readonly Action<WebSocketSession> _onClosed;
        private readonly bool _persistTokens;

        private readonly object _writeLock = new object();
        private volatile bool _closed;
        private volatile bool _authenticated;
        private readonly string _nonce;
        private readonly string _sessionId;
        private readonly string _channel;
        private readonly string _remoteEndpoint;
        private string _clientId = "";
        private string _clientName = "iPad";
        private readonly SessionInputState _inputState = new SessionInputState();

        // Streaming config
        private readonly object _cfgLock = new object();
        private bool _streamEnabled;
        private int _monitorIdx;
        private int _targetFps = 30;
        private int _quality = 65;
        private int _maxWidth = 1920;
        private uint _lastAckSeq;
        private uint _lastSentSeq;
        private int _currentFps;
        private Thread _streamThread;

        public string SessionId { get { return _sessionId; } }
        public string ClientId { get { return _clientId; } }
        public string ClientName { get { return _clientName; } }
        public string Channel { get { return _channel; } }
        public string RemoteEndpoint { get { return _remoteEndpoint; } }
        public int CurrentFps { get { return _currentFps; } }
        public bool IsAuthenticated { get { return _authenticated; } }
        public DateTime ConnectedAt { get; private set; }

        public WebSocketSession(
            Stream stream,
            Action closeAction,
            HostConfig config,
            InputInjector injector,
            string channel,
            string remoteEndpoint,
            bool persistTokens,
            Action<WebSocketSession> onAuthenticated,
            Action<WebSocketSession> onClosed)
        {
            _stream = stream;
            _closeAction = closeAction;
            _config = config;
            _injector = injector;
            _channel = channel;
            _remoteEndpoint = remoteEndpoint;
            _persistTokens = persistTokens;
            _onAuthenticated = onAuthenticated;
            _onClosed = onClosed;
            _sessionId = HostConfig.RandomHex(6);
            _nonce = HostConfig.RandomHex(16);
            ConnectedAt = DateTime.UtcNow;
            _targetFps = config.DefaultFps;
            _quality = config.DefaultQuality;
            _maxWidth = config.DefaultMaxWidth;
        }

        public ActiveSessionInfo ToInfo()
        {
            ActiveSessionInfo info = new ActiveSessionInfo();
            info.SessionId = _sessionId;
            info.ClientId = _clientId;
            info.ClientName = _clientName;
            info.Channel = _channel;
            info.RemoteEndpoint = _remoteEndpoint;
            info.Fps = _currentFps;
            info.ConnectedAt = ConnectedAt;
            return info;
        }

        public void CycleMonitor()
        {
            int count = Math.Max(1, ScreenStreamer.GetMonitors().Count);
            int nextIdx;
            lock (_cfgLock)
            {
                _monitorIdx = (_monitorIdx + 1) % count;
                nextIdx = _monitorIdx;
            }
            SendMonitorsUpdate(nextIdx);
        }

        public void Run(bool isServerSide)
        {
            try
            {
                // Send hello challenge immediately
                string hello = "{\"type\":\"hello\"" +
                    ",\"deviceId\":\"" + MiniJson.Escape(_config.DeviceId) + "\"" +
                    ",\"hostName\":\"" + MiniJson.Escape(_config.HostName) + "\"" +
                    ",\"nonce\":\"" + _nonce + "\"" +
                    ",\"version\":" + ProtocolConstants.ProtocolVersion +
                    ",\"monitors\":" + ScreenStreamer.BuildMonitorsJson(_monitorIdx) +
                    "}";
                SendFrame(0x1, Encoding.UTF8.GetBytes(hello), !isServerSide);

                while (!_closed)
                {
                    byte opcode;
                    byte[] payload;
                    if (!ReadMessage(_stream, out opcode, out payload))
                    {
                        break;
                    }
                    if (opcode == 0x8) // Close
                    {
                        SendFrame(0x8, new byte[0], !isServerSide);
                        break;
                    }
                    if (opcode == 0x9) // Ping
                    {
                        SendFrame(0xA, payload, !isServerSide);
                        continue;
                    }
                    if (opcode == 0xA) // Pong
                    {
                        continue;
                    }
                    if (opcode == 0x1)
                    {
                        string text = Encoding.UTF8.GetString(payload);
                        HandleText(text, !isServerSide);
                    }
                    else if (opcode == 0x2)
                    {
                        HandleBinary(payload, !isServerSide);
                    }
                }
            }
            catch { }
            finally
            {
                Close();
            }
        }

        private void HandleText(string json, bool maskOutgoing)
        {
            Dictionary<string, object> msg = MiniJson.ParseObject(json);
            string type = MiniJson.GetString(msg, "type", "");

            if (type == "auth")
            {
                string clientId = MiniJson.GetString(msg, "clientId", "").Trim();
                string clientName = MiniJson.GetString(msg, "clientName", "iPad").Trim();
                string mode = MiniJson.GetString(msg, "mode", "pin").Trim().ToLowerInvariant();
                string proof = MiniJson.GetString(msg, "proof", "").Trim();

                bool ok = false;
                if (mode == "pin")
                {
                    ok = BinaryProtocol.VerifyAuthProof(_nonce, clientId, _config.PinCode, proof);
                }
                else if (mode == "token")
                {
                    TrustedDevice td = _config.FindTrusted(clientId);
                    if (td != null && !string.IsNullOrEmpty(td.PairToken))
                    {
                        ok = BinaryProtocol.VerifyAuthProof(_nonce, clientId, td.PairToken, proof);
                    }
                }

                if (!ok)
                {
                    string err = "{\"type\":\"auth_err\",\"reason\":\"配对码错误或授权已失效\"}";
                    SendFrame(0x1, Encoding.UTF8.GetBytes(err), maskOutgoing);
                    return;
                }

                _clientId = clientId;
                _clientName = string.IsNullOrWhiteSpace(clientName) ? "iPad" : clientName;
                string pairToken = _config.IssueOrRefreshToken(_clientId, _clientName, _persistTokens);
                _authenticated = true;

                List<string> ips = NetworkDiscovery.GetAllIpStrings();
                StringBuilder ipsArr = new StringBuilder("[");
                for (int i = 0; i < ips.Count; i++)
                {
                    if (i > 0) ipsArr.Append(",");
                    ipsArr.Append("\"").Append(MiniJson.Escape(ips[i])).Append("\"");
                }
                ipsArr.Append("]");

                string okMsg = "{\"type\":\"auth_ok\"" +
                    ",\"pairToken\":\"" + pairToken + "\"" +
                    ",\"deviceId\":\"" + MiniJson.Escape(_config.DeviceId) + "\"" +
                    ",\"hostName\":\"" + MiniJson.Escape(_config.HostName) + "\"" +
                    ",\"port\":" + _config.TcpPort +
                    ",\"ips\":" + ipsArr.ToString() +
                    ",\"monitors\":" + ScreenStreamer.BuildMonitorsJson(_monitorIdx) +
                    "}";
                SendFrame(0x1, Encoding.UTF8.GetBytes(okMsg), maskOutgoing);

                if (_onAuthenticated != null) _onAuthenticated(this);
                return;
            }

            if (!_authenticated) return;

            if (type == "stream_cfg")
            {
                bool enabled = MiniJson.GetBool(msg, "enabled", false);
                int monitor = MiniJson.GetInt(msg, "monitor", 0);
                int fps = MiniJson.GetInt(msg, "fps", _config.DefaultFps);
                int quality = MiniJson.GetInt(msg, "quality", _config.DefaultQuality);
                int maxW = MiniJson.GetInt(msg, "maxWidth", _config.DefaultMaxWidth);

                if (fps < 5) fps = 5;
                if (fps > 60) fps = 60;
                if (quality < 25) quality = 25;
                if (quality > 95) quality = 95;
                if (maxW < 480) maxW = 480;
                if (maxW > 3840) maxW = 3840;

                bool startThread = false;
                lock (_cfgLock)
                {
                    _streamEnabled = enabled;
                    _monitorIdx = monitor;
                    _targetFps = fps;
                    _quality = quality;
                    _maxWidth = maxW;
                    if (enabled && (_streamThread == null || !_streamThread.IsAlive))
                    {
                        startThread = true;
                        _streamThread = new Thread(delegate() { StreamLoop(maskOutgoing); });
                        _streamThread.IsBackground = true;
                    }
                }
                if (startThread)
                {
                    _streamThread.Start();
                }
                SendMonitorsUpdate(monitor);
            }
        }

        private void SendMonitorsUpdate(int activeMon)
        {
            string msg = "{\"type\":\"monitors\",\"activeMonitor\":" + activeMon +
                ",\"monitors\":" + ScreenStreamer.BuildMonitorsJson(activeMon) + "}";
            SendFrame(0x1, Encoding.UTF8.GetBytes(msg), _channel == "中继 Relay");
        }

        private void HandleBinary(byte[] payload, bool maskOutgoing)
        {
            if (payload == null || payload.Length == 0) return;
            DecodedInputPacket pkt = BinaryProtocol.Decode(payload, 0, payload.Length);
            if (pkt == null) return;

            if (pkt.Opcode == ProtocolConstants.OpPing)
            {
                SendFrame(0x2, BinaryProtocol.EncodePong(pkt.ClientTsMs), maskOutgoing);
                return;
            }

            if (!_authenticated) return;

            if (pkt.Opcode == ProtocolConstants.OpFrameAck)
            {
                lock (_cfgLock)
                {
                    if (pkt.FrameSeq > _lastAckSeq) _lastAckSeq = pkt.FrameSeq;
                }
                return;
            }

            int monIdx;
            lock (_cfgLock) { monIdx = _monitorIdx; }
            _injector.Dispatch(pkt, _inputState, monIdx);
        }

        private void StreamLoop(bool maskOutgoing)
        {
            using (ScreenStreamer streamer = new ScreenStreamer())
            {
                int framesInWindow = 0;
                long windowStart = Environment.TickCount & 0x7FFFFFFF;
                long lastAckWaitLog = 0;

                while (!_closed)
                {
                    bool enabled;
                    int monIdx, fps, quality, maxW;
                    uint sentSeq, ackSeq;
                    lock (_cfgLock)
                    {
                        enabled = _streamEnabled;
                        monIdx = _monitorIdx;
                        fps = _targetFps;
                        quality = _quality;
                        maxW = _maxWidth;
                        sentSeq = _lastSentSeq;
                        ackSeq = _lastAckSeq;
                    }

                    if (!enabled)
                    {
                        _currentFps = 0;
                        break;
                    }

                    // 2-frame in-flight backpressure window (with 450ms safety escape if client drops ACK)
                    long nowMs = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
                    if (sentSeq >= ackSeq + 2 && (nowMs - lastAckWaitLog) < 450)
                    {
                        Thread.Sleep(6);
                        continue;
                    }

                    long frameStart = nowMs;
                    uint outSeq;
                    int w, h;
                    bool skipped;
                    byte[] frame = null;
                    try
                    {
                        frame = streamer.CaptureFramePacket(monIdx, maxW, quality, out outSeq, out w, out h, out skipped);
                    }
                    catch
                    {
                        Thread.Sleep(60);
                        continue;
                    }

                    if (!skipped && frame != null)
                    {
                        if (!SendFrame(0x2, frame, maskOutgoing))
                        {
                            break;
                        }
                        lock (_cfgLock)
                        {
                            _lastSentSeq = outSeq;
                        }
                        lastAckWaitLog = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
                        framesInWindow++;
                    }

                    int tick = Environment.TickCount & 0x7FFFFFFF;
                    if (tick - windowStart >= 1000)
                    {
                        _currentFps = framesInWindow;
                        framesInWindow = 0;
                        windowStart = tick;
                    }

                    int intervalMs = Math.Max(14, 1000 / Math.Max(5, fps));
                    long elapsed = (DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond) - frameStart;
                    int wait = intervalMs - (int)elapsed;
                    if (wait > 2) Thread.Sleep(wait);
                }
            }
        }

        private bool SendFrame(byte opcode, byte[] payload, bool masked)
        {
            if (_closed) return false;
            lock (_writeLock)
            {
                if (_closed) return false;
                try
                {
                    WriteWsFrame(_stream, opcode, payload, masked);
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        public static void WriteWsFrame(Stream stream, byte opcode, byte[] payload, bool masked)
        {
            if (payload == null) payload = new byte[0];
            int len = payload.Length;
            byte[] header;
            int headerLen;
            if (len < 126)
            {
                headerLen = 2;
                header = new byte[headerLen + (masked ? 4 : 0)];
                header[1] = (byte)(len | (masked ? 0x80 : 0));
            }
            else if (len <= 65535)
            {
                headerLen = 4;
                header = new byte[headerLen + (masked ? 4 : 0)];
                header[1] = (byte)(126 | (masked ? 0x80 : 0));
                header[2] = (byte)((len >> 8) & 0xFF);
                header[3] = (byte)(len & 0xFF);
            }
            else
            {
                headerLen = 10;
                header = new byte[headerLen + (masked ? 4 : 0)];
                header[1] = (byte)(127 | (masked ? 0x80 : 0));
                ulong ulen = (ulong)len;
                for (int i = 0; i < 8; i++)
                {
                    header[2 + i] = (byte)((ulen >> (56 - i * 8)) & 0xFF);
                }
            }
            header[0] = (byte)(0x80 | opcode);

            if (masked)
            {
                byte[] maskKey = new byte[4];
                using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
                {
                    rng.GetBytes(maskKey);
                }
                Buffer.BlockCopy(maskKey, 0, header, headerLen, 4);
                stream.Write(header, 0, header.Length);
                if (len > 0)
                {
                    byte[] copy = new byte[len];
                    for (int i = 0; i < len; i++)
                    {
                        copy[i] = (byte)(payload[i] ^ maskKey[i & 3]);
                    }
                    stream.Write(copy, 0, len);
                }
            }
            else
            {
                stream.Write(header, 0, header.Length);
                if (len > 0)
                {
                    stream.Write(payload, 0, len);
                }
            }
            stream.Flush();
        }

        public static bool ReadMessage(Stream stream, out byte opcodeOut, out byte[] payloadOut)
        {
            opcodeOut = 0;
            payloadOut = null;
            byte msgOp = 0;
            MemoryStream frag = null;
            const long maxMsgBytes = 16L * 1024L * 1024L;

            while (true)
            {
                byte[] hdr = ReadExact(stream, 2);
                if (hdr == null) return false;
                bool fin = (hdr[0] & 0x80) != 0;
                byte op = (byte)(hdr[0] & 0x0F);
                bool masked = (hdr[1] & 0x80) != 0;
                long len = hdr[1] & 0x7F;

                if (len == 126)
                {
                    byte[] ext = ReadExact(stream, 2);
                    if (ext == null) return false;
                    len = (ext[0] << 8) | ext[1];
                }
                else if (len == 127)
                {
                    byte[] ext = ReadExact(stream, 8);
                    if (ext == null) return false;
                    ulong ulen = 0;
                    for (int i = 0; i < 8; i++)
                    {
                        ulen = (ulen << 8) | ext[i];
                    }
                    if (ulen > (ulong)maxMsgBytes) return false;
                    len = (long)ulen;
                }
                if (len < 0 || len > maxMsgBytes) return false;

                byte[] maskKey = null;
                if (masked)
                {
                    maskKey = ReadExact(stream, 4);
                    if (maskKey == null) return false;
                }

                byte[] data = len > 0 ? ReadExact(stream, (int)len) : new byte[0];
                if (data == null) return false;
                if (masked && len > 0)
                {
                    for (int i = 0; i < data.Length; i++)
                    {
                        data[i] = (byte)(data[i] ^ maskKey[i & 3]);
                    }
                }

                // Control frames can appear in between fragmented frames
                if (op == 0x8 || op == 0x9 || op == 0xA)
                {
                    opcodeOut = op;
                    payloadOut = data;
                    return true;
                }

                if (op != 0x0)
                {
                    msgOp = op;
                    if (fin)
                    {
                        opcodeOut = msgOp;
                        payloadOut = data;
                        return true;
                    }
                    frag = new MemoryStream(data.Length * 2);
                    if (data.Length > 0) frag.Write(data, 0, data.Length);
                }
                else
                {
                    if (frag == null) return false;
                    if (frag.Length + data.Length > maxMsgBytes) return false;
                    if (data.Length > 0) frag.Write(data, 0, data.Length);
                    if (fin)
                    {
                        opcodeOut = msgOp;
                        payloadOut = frag.ToArray();
                        return true;
                    }
                }
            }
        }

        private static byte[] ReadExact(Stream stream, int count)
        {
            byte[] buf = new byte[count];
            int off = 0;
            while (off < count)
            {
                int n = stream.Read(buf, off, count - off);
                if (n <= 0) return null;
                off += n;
            }
            return buf;
        }

        public void Close()
        {
            if (_closed) return;
            _closed = true;
            _injector.ReleaseAll(_inputState);
            try { if (_closeAction != null) _closeAction(); } catch { }
            try { _stream.Close(); } catch { }
            if (_onClosed != null) _onClosed(this);
        }
    }

    public class WebSocketServer : IDisposable
    {
        private readonly HostConfig _config;
        private readonly NetworkDiscovery _discovery;
        private readonly InputInjector _injector;
        private readonly bool _persistTokens;
        private readonly Action<WebSocketSession> _onAuth;
        private readonly Action<WebSocketSession> _onClose;

        private TcpListener _listener;
        private volatile bool _running;
        private Thread _acceptThread;

        public WebSocketServer(HostConfig config, NetworkDiscovery discovery, InputInjector injector, bool persistTokens, Action<WebSocketSession> onAuth, Action<WebSocketSession> onClose)
        {
            _config = config;
            _discovery = discovery;
            _injector = injector;
            _persistTokens = persistTokens;
            _onAuth = onAuth;
            _onClose = onClose;
        }

        public void Start()
        {
            if (_running) return;
            _running = true;
            _listener = new TcpListener(IPAddress.Any, _config.TcpPort);
            _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _listener.Start(32);

            _acceptThread = new Thread(AcceptLoop);
            _acceptThread.IsBackground = true;
            _acceptThread.Start();
        }

        private void AcceptLoop()
        {
            while (_running && _listener != null)
            {
                try
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    client.NoDelay = true;
                    Thread t = new Thread(delegate() { HandleClient(client); });
                    t.IsBackground = true;
                    t.Start();
                }
                catch
                {
                    if (!_running) break;
                    Thread.Sleep(50);
                }
            }
        }

        private void HandleClient(TcpClient client)
        {
            try
            {
                NetworkStream stream = client.GetStream();
                stream.ReadTimeout = 10000;

                string requestLine;
                Dictionary<string, string> headers = ReadHttpHeaders(stream, out requestLine);
                if (string.IsNullOrEmpty(requestLine))
                {
                    client.Close();
                    return;
                }

                string[] parts = requestLine.Split(' ');
                string rawPath = parts.Length >= 2 ? parts[1] : "/";
                int qIdx = rawPath.IndexOf('?');
                string path = qIdx >= 0 ? rawPath.Substring(0, qIdx) : rawPath;

                if (path == "/api/info")
                {
                    WriteHttpJson(stream, "200 OK", _discovery.BuildHostInfoJson());
                    client.Close();
                    return;
                }

                if (path == "/api/test-stats" && _injector.DryRun)
                {
                    WriteHttpJson(stream, "200 OK", _injector.GetStatsSnapshot().ToJson());
                    client.Close();
                    return;
                }

                if (path == "/ws")
                {
                    string upgrade;
                    string wsKey;
                    headers.TryGetValue("upgrade", out upgrade);
                    headers.TryGetValue("sec-websocket-key", out wsKey);
                    if (string.IsNullOrEmpty(wsKey) || upgrade == null || !upgrade.Equals("websocket", StringComparison.OrdinalIgnoreCase))
                    {
                        WriteHttpJson(stream, "426 Upgrade Required", "{\"error\":\"websocket required\"}");
                        client.Close();
                        return;
                    }

                    string accept = ComputeWsAccept(wsKey.Trim());
                    string resp = "HTTP/1.1 101 Switching Protocols\r\n" +
                        "Upgrade: websocket\r\n" +
                        "Connection: Upgrade\r\n" +
                        "Sec-WebSocket-Accept: " + accept + "\r\n\r\n";
                    byte[] respBytes = Encoding.ASCII.GetBytes(resp);
                    stream.Write(respBytes, 0, respBytes.Length);
                    stream.Flush();

                    stream.ReadTimeout = Timeout.Infinite;
                    string remoteIp = client.Client.RemoteEndPoint != null ? client.Client.RemoteEndPoint.ToString() : "unknown";
                    string channel = ClassifyRemoteChannel(remoteIp);

                    WebSocketSession session = new WebSocketSession(
                        stream,
                        delegate() { try { client.Close(); } catch { } },
                        _config,
                        _injector,
                        channel,
                        remoteIp,
                        _persistTokens,
                        _onAuth,
                        _onClose);
                    session.Run(true);
                    return;
                }

                WriteHttpJson(stream, "200 OK", "{\"service\":\"PadLink Host\",\"version\":1,\"ws\":\"/ws\",\"info\":\"/api/info\"}");
                client.Close();
            }
            catch
            {
                try { client.Close(); } catch { }
            }
        }

        private static string ClassifyRemoteChannel(string remoteEndpoint)
        {
            if (remoteEndpoint.StartsWith("172.20.10.") || remoteEndpoint.StartsWith("192.168.137."))
                return "USB / 热点直连";
            if (remoteEndpoint.StartsWith("100."))
                return "Tailscale / 虚拟网";
            if (remoteEndpoint.StartsWith("127."))
                return "本机回环";
            return "同一 Wi-Fi / 局域网";
        }

        private static Dictionary<string, string> ReadHttpHeaders(Stream stream, out string requestLine)
        {
            requestLine = null;
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            MemoryStream ms = new MemoryStream();
            int state = 0;
            while (ms.Length < 16384)
            {
                int b = stream.ReadByte();
                if (b < 0) break;
                ms.WriteByte((byte)b);
                if (b == '\r' && (state == 0 || state == 2)) state++;
                else if (b == '\n' && (state == 1 || state == 3))
                {
                    state++;
                    if (state == 4) break;
                }
                else state = 0;
            }
            string raw = Encoding.ASCII.GetString(ms.ToArray());
            string[] lines = raw.Split(new string[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return headers;
            requestLine = lines[0];
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0)
                {
                    string k = lines[i].Substring(0, colon).Trim();
                    string v = lines[i].Substring(colon + 1).Trim();
                    headers[k] = v;
                }
            }
            return headers;
        }

        private static void WriteHttpJson(Stream stream, string status, string json)
        {
            byte[] body = Encoding.UTF8.GetBytes(json);
            string head = "HTTP/1.1 " + status + "\r\n" +
                "Content-Type: application/json; charset=utf-8\r\n" +
                "Content-Length: " + body.Length + "\r\n" +
                "Connection: close\r\n\r\n";
            byte[] headBytes = Encoding.ASCII.GetBytes(head);
            stream.Write(headBytes, 0, headBytes.Length);
            stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        public static string ComputeWsAccept(string secKey)
        {
            using (SHA1 sha1 = SHA1.Create())
            {
                byte[] hash = sha1.ComputeHash(Encoding.ASCII.GetBytes(secKey + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"));
                return Convert.ToBase64String(hash);
            }
        }

        public void Dispose()
        {
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch { }
            _listener = null;
        }
    }
}
