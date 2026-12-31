using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace PadLinkHost
{
    public class RelayConnector : IDisposable
    {
        private readonly HostConfig _config;
        private readonly InputInjector _injector;
        private readonly bool _persistTokens;
        private readonly Action<WebSocketSession> _onAuth;
        private readonly Action<WebSocketSession> _onClose;
        private readonly Action<string> _onStatus;

        private volatile bool _running;
        private Thread _ctrlThread;
        private TcpClient _ctrlClient;
        private string _status = "未启用";

        public string Status { get { return _status; } }

        public RelayConnector(HostConfig config, InputInjector injector, bool persistTokens, Action<WebSocketSession> onAuth, Action<WebSocketSession> onClose, Action<string> onStatus)
        {
            _config = config;
            _injector = injector;
            _persistTokens = persistTokens;
            _onAuth = onAuth;
            _onClose = onClose;
            _onStatus = onStatus;
        }

        private void SetStatus(string s)
        {
            _status = s;
            if (_onStatus != null) _onStatus(s);
        }

        public void Start()
        {
            Stop();
            if (!_config.RelayEnabled || string.IsNullOrWhiteSpace(_config.RelayUrl))
            {
                SetStatus("未启用");
                return;
            }
            _running = true;
            _ctrlThread = new Thread(ControlLoop);
            _ctrlThread.IsBackground = true;
            _ctrlThread.Start();
        }

        public void Stop()
        {
            _running = false;
            try { if (_ctrlClient != null) _ctrlClient.Close(); } catch { }
            _ctrlClient = null;
            if (!_config.RelayEnabled) SetStatus("未启用");
            else SetStatus("已断开");
        }

        private void ControlLoop()
        {
            while (_running)
            {
                string baseUrl = (_config.RelayUrl ?? "").Trim();
                if (string.IsNullOrEmpty(baseUrl))
                {
                    SetStatus("未配置地址");
                    return;
                }

                try
                {
                    SetStatus("正在连接中继...");
                    string wsUrl = BuildRoleUrl(baseUrl, "host_ctrl", _config.DeviceId, _config.RelayKey, null);
                    TcpClient tcp;
                    Stream stream = ConnectClientWebSocket(wsUrl, out tcp);
                    _ctrlClient = tcp;
                    SetStatus("中继已在线 (" + _config.DeviceId + ")");

                    while (_running)
                    {
                        byte opcode;
                        byte[] payload;
                        if (!WebSocketSession.ReadMessage(stream, out opcode, out payload))
                        {
                            break;
                        }
                        if (opcode == 0x8) break;
                        if (opcode == 0x9)
                        {
                            WebSocketSession.WriteWsFrame(stream, 0xA, payload, true);
                            continue;
                        }
                        if (opcode == 0x1)
                        {
                            string text = Encoding.UTF8.GetString(payload);
                            Dictionary<string, object> msg = MiniJson.ParseObject(text);
                            string type = MiniJson.GetString(msg, "type", "");
                            if (type == "incoming_client")
                            {
                                string sid = MiniJson.GetString(msg, "sessionId", "");
                                if (!string.IsNullOrEmpty(sid))
                                {
                                    Thread wt = new Thread(delegate() { SpawnWorker(baseUrl, sid); });
                                    wt.IsBackground = true;
                                    wt.Start();
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (_running) SetStatus("中继重连中: " + ex.Message);
                }
                finally
                {
                    try { if (_ctrlClient != null) _ctrlClient.Close(); } catch { }
                    _ctrlClient = null;
                }

                for (int i = 0; i < 30 && _running; i++)
                {
                    Thread.Sleep(100);
                }
            }
        }

        private void SpawnWorker(string baseUrl, string sessionId)
        {
            TcpClient tcp = null;
            try
            {
                string wsUrl = BuildRoleUrl(baseUrl, "host_worker", _config.DeviceId, _config.RelayKey, sessionId);
                Stream stream = ConnectClientWebSocket(wsUrl, out tcp);
                WebSocketSession session = new WebSocketSession(
                    stream,
                    delegate() { try { if (tcp != null) tcp.Close(); } catch { } },
                    _config,
                    _injector,
                    "中继 Relay",
                    baseUrl,
                    _persistTokens,
                    _onAuth,
                    _onClose);
                // Relay forwards messages transparently; host acts as server-side logical peer (unmasked frames when talking over worker? NO: RFC6455 client-to-relay must be masked!)
                session.Run(false);
            }
            catch
            {
                try { if (tcp != null) tcp.Close(); } catch { }
            }
        }

        public static string BuildRoleUrl(string baseUrl, string role, string room, string key, string sessionId)
        {
            string u = baseUrl.Trim();
            if (u.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                u = "ws://" + u.Substring(7);
            else if (u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                u = "wss://" + u.Substring(8);
            else if (!u.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) && !u.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
                u = "ws://" + u;

            u = u.TrimEnd('/');
            if (!u.EndsWith("/ws", StringComparison.OrdinalIgnoreCase))
                u += "/ws";

            StringBuilder sb = new StringBuilder(u);
            sb.Append("?role=").Append(Uri.EscapeDataString(role));
            sb.Append("&room=").Append(Uri.EscapeDataString(room ?? ""));
            if (!string.IsNullOrWhiteSpace(key))
                sb.Append("&key=").Append(Uri.EscapeDataString(key.Trim()));
            if (!string.IsNullOrWhiteSpace(sessionId))
                sb.Append("&sessionId=").Append(Uri.EscapeDataString(sessionId));
            return sb.ToString();
        }

        private static Stream ConnectClientWebSocket(string wsUrl, out TcpClient tcp)
        {
            Uri uri = new Uri(wsUrl);
            bool tls = uri.Scheme.Equals("wss", StringComparison.OrdinalIgnoreCase);
            int port = uri.IsDefaultPort ? (tls ? 443 : 80) : uri.Port;

            tcp = new TcpClient();
            tcp.NoDelay = true;
            tcp.Connect(uri.Host, port);

            Stream stream = tcp.GetStream();
            if (tls)
            {
                SslStream ssl = new SslStream(stream, false);
                ssl.AuthenticateAsClient(uri.Host);
                stream = ssl;
            }

            byte[] keyBytes = new byte[16];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(keyBytes);
            }
            string secKey = Convert.ToBase64String(keyBytes);

            string req = "GET " + uri.PathAndQuery + " HTTP/1.1\r\n" +
                "Host: " + uri.Authority + "\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                "Sec-WebSocket-Key: " + secKey + "\r\n" +
                "Sec-WebSocket-Version: 13\r\n\r\n";
            byte[] reqBytes = Encoding.ASCII.GetBytes(req);
            stream.Write(reqBytes, 0, reqBytes.Length);
            stream.Flush();

            MemoryStream ms = new MemoryStream();
            int state = 0;
            while (ms.Length < 16384)
            {
                int b = stream.ReadByte();
                if (b < 0) throw new IOException("Handshake closed");
                ms.WriteByte((byte)b);
                if (b == '\r' && (state == 0 || state == 2)) state++;
                else if (b == '\n' && (state == 1 || state == 3))
                {
                    state++;
                    if (state == 4) break;
                }
                else state = 0;
            }
            string resp = Encoding.ASCII.GetString(ms.ToArray());
            if (!resp.StartsWith("HTTP/1.1 101", StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("HTTP upgrade rejected");
            }
            return stream;
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
