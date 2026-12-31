using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace PadLinkHost
{
    public class BleGattServer : IDisposable
    {
        private readonly HostConfig _config;
        private readonly NetworkDiscovery _discovery;
        private readonly InputInjector _injector;
        private readonly bool _persistTokens;
        private readonly Action<string> _onStatus;

        private GattServiceProvider _provider;
        private GattLocalCharacteristic _infoChar;
        private GattLocalCharacteristic _authChar;
        private GattLocalCharacteristic _inputChar;

        private readonly object _lock = new object();
        private readonly Dictionary<string, string> _nonces = new Dictionary<string, string>();
        private readonly Dictionary<string, string> _authResponses = new Dictionary<string, string>();
        private readonly Dictionary<string, SessionInputState> _authedSessions = new Dictionary<string, SessionInputState>();
        private readonly Dictionary<string, string> _sessionNames = new Dictionary<string, string>();
        private string _status = "未启动";

        public string Status { get { return _status; } }

        public int ActiveBleClientsCount
        {
            get
            {
                lock (_lock) { return _authedSessions.Count; }
            }
        }

        public BleGattServer(HostConfig config, NetworkDiscovery discovery, InputInjector injector, bool persistTokens, Action<string> onStatus)
        {
            _config = config;
            _discovery = discovery;
            _injector = injector;
            _persistTokens = persistTokens;
            _onStatus = onStatus;
        }

        private void SetStatus(string s)
        {
            _status = s;
            if (_onStatus != null) _onStatus(s);
        }

        private static byte[] ReadBufferBytes(IBuffer buffer)
        {
            if (buffer == null || buffer.Length == 0) return new byte[0];
            using (DataReader reader = DataReader.FromBuffer(buffer))
            {
                byte[] bytes = new byte[buffer.Length];
                reader.ReadBytes(bytes);
                return bytes;
            }
        }

        private static IBuffer ToIBuffer(byte[] bytes)
        {
            using (DataWriter writer = new DataWriter())
            {
                if (bytes != null && bytes.Length > 0)
                {
                    writer.WriteBytes(bytes);
                }
                return writer.DetachBuffer();
            }
        }

        private static T WaitOp<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            ManualResetEvent mre = new ManualResetEvent(false);
            op.Completed = delegate(Windows.Foundation.IAsyncOperation<T> info, Windows.Foundation.AsyncStatus status)
            {
                mre.Set();
            };
            if (op.Status == Windows.Foundation.AsyncStatus.Started)
            {
                mre.WaitOne(15000);
            }
            if (op.Status == Windows.Foundation.AsyncStatus.Completed)
            {
                return op.GetResults();
            }
            Exception err = op.ErrorCode;
            if (err != null) throw err;
            throw new TimeoutException("BLE WinRT operation status: " + op.Status);
        }

        public void StartAsync()
        {
            Task.Run(delegate() { StartInternal(); });
        }

        private void StartInternal()
        {
            if (!_config.BleEnabled)
            {
                SetStatus("已关闭");
                return;
            }
            try
            {
                SetStatus("正在初始化蓝牙广播...");
                BluetoothAdapter adapter = WaitOp(BluetoothAdapter.GetDefaultAsync());
                if (adapter == null)
                {
                    SetStatus("未检测到蓝牙适配器");
                    return;
                }
                if (!adapter.IsLowEnergySupported)
                {
                    SetStatus("当前蓝牙不支持低功耗 BLE");
                    return;
                }
                if (!adapter.IsPeripheralRoleSupported)
                {
                    SetStatus("当前蓝牙硬件不支持外设广播 (GATT Server)");
                    return;
                }

                Guid svcUuid = new Guid(ProtocolConstants.BleServiceUuid);
                GattServiceProviderResult res = WaitOp(GattServiceProvider.CreateAsync(svcUuid));
                if (res.Error != BluetoothError.Success)
                {
                    SetStatus("BLE 服务创建失败: " + res.Error);
                    return;
                }
                _provider = res.ServiceProvider;

                // 1. HostInfo characteristic (Read | Notify)
                GattLocalCharacteristicParameters infoParams = new GattLocalCharacteristicParameters();
                infoParams.CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Notify;
                infoParams.ReadProtectionLevel = GattProtectionLevel.Plain;
                infoParams.UserDescription = "PadLink Host Info";
                GattLocalCharacteristicResult infoRes = WaitOp(_provider.Service.CreateCharacteristicAsync(new Guid(ProtocolConstants.BleHostInfoCharUuid), infoParams));
                if (infoRes.Error != BluetoothError.Success)
                {
                    SetStatus("创建 HostInfo 特征失败: " + infoRes.Error);
                    return;
                }
                _infoChar = infoRes.Characteristic;
                _infoChar.ReadRequested += OnInfoReadRequested;

                // 2. Auth characteristic (Read | Write | Notify)
                GattLocalCharacteristicParameters authParams = new GattLocalCharacteristicParameters();
                authParams.CharacteristicProperties = GattCharacteristicProperties.Read | GattCharacteristicProperties.Write | GattCharacteristicProperties.Notify;
                authParams.ReadProtectionLevel = GattProtectionLevel.Plain;
                authParams.WriteProtectionLevel = GattProtectionLevel.Plain;
                authParams.UserDescription = "PadLink Auth";
                GattLocalCharacteristicResult authRes = WaitOp(_provider.Service.CreateCharacteristicAsync(new Guid(ProtocolConstants.BleAuthCharUuid), authParams));
                if (authRes.Error != BluetoothError.Success)
                {
                    SetStatus("创建 Auth 特征失败: " + authRes.Error);
                    return;
                }
                _authChar = authRes.Characteristic;
                _authChar.ReadRequested += OnAuthReadRequested;
                _authChar.WriteRequested += OnAuthWriteRequested;

                // 3. FastInput characteristic (WriteWithoutResponse | Write)
                GattLocalCharacteristicParameters inputParams = new GattLocalCharacteristicParameters();
                inputParams.CharacteristicProperties = GattCharacteristicProperties.WriteWithoutResponse | GattCharacteristicProperties.Write;
                inputParams.WriteProtectionLevel = GattProtectionLevel.Plain;
                inputParams.UserDescription = "PadLink Fast Input";
                GattLocalCharacteristicResult inputRes = WaitOp(_provider.Service.CreateCharacteristicAsync(new Guid(ProtocolConstants.BleFastInputCharUuid), inputParams));
                if (inputRes.Error != BluetoothError.Success)
                {
                    SetStatus("创建 FastInput 特征失败: " + inputRes.Error);
                    return;
                }
                _inputChar = inputRes.Characteristic;
                _inputChar.WriteRequested += OnInputWriteRequested;

                _provider.AdvertisementStatusChanged += delegate(GattServiceProvider sender, GattServiceProviderAdvertisementStatusChangedEventArgs e)
                {
                    if (e.Status == GattServiceProviderAdvertisementStatus.Started)
                        SetStatus("蓝牙广播中 (等待 iPad 近场连接)");
                    else if (e.Status == GattServiceProviderAdvertisementStatus.Stopped)
                        SetStatus("蓝牙广播已停止");
                    else if (e.Status == GattServiceProviderAdvertisementStatus.Aborted)
                        SetStatus("蓝牙广播中断: " + e.Error);
                };

                GattServiceProviderAdvertisingParameters adv = new GattServiceProviderAdvertisingParameters();
                adv.IsDiscoverable = true;
                adv.IsConnectable = true;
                _provider.StartAdvertising(adv);
                SetStatus("蓝牙广播中 (等待 iPad 近场连接)");
            }
            catch (Exception ex)
            {
                SetStatus("蓝牙不可用: " + ex.Message);
            }
        }

        private void OnInfoReadRequested(GattLocalCharacteristic sender, GattReadRequestedEventArgs args)
        {
            var deferral = args.GetDeferral();
            try
            {
                GattReadRequest req = WaitOp(args.GetRequestAsync());
                if (req == null) return;
                string json = _discovery.BuildHostInfoJson();
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                req.RespondWithValue(ToIBuffer(bytes));
            }
            catch { }
            finally
            {
                deferral.Complete();
            }
        }

        private void OnAuthReadRequested(GattLocalCharacteristic sender, GattReadRequestedEventArgs args)
        {
            var deferral = args.GetDeferral();
            try
            {
                GattReadRequest req = WaitOp(args.GetRequestAsync());
                if (req == null) return;
                string sid = args.Session.DeviceId.Id;
                string json;
                lock (_lock)
                {
                    if (_authResponses.TryGetValue(sid, out json) && !string.IsNullOrEmpty(json))
                    {
                        _authResponses.Remove(sid);
                    }
                    else
                    {
                        string nonce = HostConfig.RandomHex(16);
                        _nonces[sid] = nonce;
                        json = "{\"type\":\"hello\"" +
                            ",\"deviceId\":\"" + MiniJson.Escape(_config.DeviceId) + "\"" +
                            ",\"hostName\":\"" + MiniJson.Escape(_config.HostName) + "\"" +
                            ",\"nonce\":\"" + nonce + "\"" +
                            ",\"version\":" + ProtocolConstants.ProtocolVersion + "}";
                    }
                }
                req.RespondWithValue(ToIBuffer(Encoding.UTF8.GetBytes(json)));
            }
            catch { }
            finally
            {
                deferral.Complete();
            }
        }

        private void OnAuthWriteRequested(GattLocalCharacteristic sender, GattWriteRequestedEventArgs args)
        {
            var deferral = args.GetDeferral();
            try
            {
                GattWriteRequest req = WaitOp(args.GetRequestAsync());
                if (req == null) return;
                byte[] bytes = ReadBufferBytes(req.Value);
                string json = Encoding.UTF8.GetString(bytes);
                Dictionary<string, object> msg = MiniJson.ParseObject(json);
                string sid = args.Session.DeviceId.Id;

                string clientId = MiniJson.GetString(msg, "clientId", "").Trim();
                string clientName = MiniJson.GetString(msg, "clientName", "iPad").Trim();
                string mode = MiniJson.GetString(msg, "mode", "pin").Trim().ToLowerInvariant();
                string proof = MiniJson.GetString(msg, "proof", "").Trim();

                string nonce;
                lock (_lock)
                {
                    _nonces.TryGetValue(sid, out nonce);
                }

                bool ok = false;
                if (!string.IsNullOrEmpty(nonce))
                {
                    if (mode == "pin")
                        ok = BinaryProtocol.VerifyAuthProof(nonce, clientId, _config.PinCode, proof);
                    else if (mode == "token")
                    {
                        TrustedDevice td = _config.FindTrusted(clientId);
                        if (td != null) ok = BinaryProtocol.VerifyAuthProof(nonce, clientId, td.PairToken, proof);
                    }
                }

                string reply;
                if (ok)
                {
                    string token = _config.IssueOrRefreshToken(clientId, clientName, _persistTokens);
                    List<string> ips = NetworkDiscovery.GetAllIpStrings();
                    StringBuilder ipsArr = new StringBuilder("[");
                    for (int i = 0; i < ips.Count; i++)
                    {
                        if (i > 0) ipsArr.Append(",");
                        ipsArr.Append("\"").Append(MiniJson.Escape(ips[i])).Append("\"");
                    }
                    ipsArr.Append("]");

                    reply = "{\"type\":\"auth_ok\"" +
                        ",\"pairToken\":\"" + token + "\"" +
                        ",\"deviceId\":\"" + MiniJson.Escape(_config.DeviceId) + "\"" +
                        ",\"hostName\":\"" + MiniJson.Escape(_config.HostName) + "\"" +
                        ",\"port\":" + _config.TcpPort +
                        ",\"ips\":" + ipsArr.ToString() + "}";

                    lock (_lock)
                    {
                        _authedSessions[sid] = new SessionInputState();
                        _sessionNames[sid] = clientName;
                        _authResponses[sid] = reply;
                    }
                    SetStatus("蓝牙已连接: " + clientName);
                }
                else
                {
                    reply = "{\"type\":\"auth_err\",\"reason\":\"配对码错误或授权已失效\"}";
                    lock (_lock)
                    {
                        _authResponses[sid] = reply;
                    }
                }

                if (req.Option == GattWriteOption.WriteWithResponse)
                {
                    req.Respond();
                }

                try
                {
                    WaitOp(_authChar.NotifyValueAsync(ToIBuffer(Encoding.UTF8.GetBytes(reply))));
                }
                catch { }
            }
            catch { }
            finally
            {
                deferral.Complete();
            }
        }

        private void OnInputWriteRequested(GattLocalCharacteristic sender, GattWriteRequestedEventArgs args)
        {
            var deferral = args.GetDeferral();
            try
            {
                GattWriteRequest req = WaitOp(args.GetRequestAsync());
                if (req == null) return;

                string sid = args.Session.DeviceId.Id;
                SessionInputState st;
                lock (_lock)
                {
                    _authedSessions.TryGetValue(sid, out st);
                }

                if (st != null)
                {
                    byte[] data = ReadBufferBytes(req.Value);
                    DecodedInputPacket pkt = BinaryProtocol.Decode(data, 0, data.Length);
                    if (pkt != null)
                    {
                        _injector.Dispatch(pkt, st, 0);
                    }
                }

                if (req.Option == GattWriteOption.WriteWithResponse)
                {
                    req.Respond();
                }
            }
            catch { }
            finally
            {
                deferral.Complete();
            }
        }

        public void Dispose()
        {
            try
            {
                if (_provider != null)
                {
                    _provider.StopAdvertising();
                    _provider = null;
                }
            }
            catch { }

            lock (_lock)
            {
                foreach (SessionInputState st in _authedSessions.Values)
                {
                    _injector.ReleaseAll(st);
                }
                _authedSessions.Clear();
            }
        }
    }
}
