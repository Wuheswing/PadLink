using System;
using System.Collections.Generic;
using System.Threading;

namespace PadLinkHost
{
    public class HostController : IDisposable
    {
        public readonly HostConfig Config;
        public readonly InputInjector Injector;
        public readonly NetworkDiscovery Discovery;
        public readonly WebSocketServer WsServer;
        public readonly RelayConnector Relay;
        public readonly BleGattServer BleServer;

        private readonly object _sessionsLock = new object();
        private readonly List<WebSocketSession> _sessions = new List<WebSocketSession>();
        private readonly bool _enableBle;
        public event Action StateChanged;

        public HostController(HostConfig config, bool dryRunInput, bool persistTokens, bool enableBle)
        {
            Config = config;
            _enableBle = enableBle;
            Injector = new InputInjector(dryRunInput, CycleAllSessionMonitors);
            Discovery = new NetworkDiscovery(config);
            WsServer = new WebSocketServer(config, Discovery, Injector, persistTokens, OnSessionAuthenticated, OnSessionClosed);
            Relay = new RelayConnector(config, Injector, persistTokens, OnSessionAuthenticated, OnSessionClosed, delegate(string s) { RaiseStateChanged(); });
            BleServer = new BleGattServer(config, Discovery, Injector, persistTokens, delegate(string s) { RaiseStateChanged(); });
        }

        public void Start()
        {
            Discovery.Start();
            WsServer.Start();
            if (Config.RelayEnabled && !string.IsNullOrWhiteSpace(Config.RelayUrl))
            {
                Relay.Start();
            }
            if (_enableBle && Config.BleEnabled)
            {
                BleServer.StartAsync();
            }
            RaiseStateChanged();
        }

        public void RefreshPin()
        {
            Config.PinCode = HostConfig.GeneratePin();
            Config.Save();
            RaiseStateChanged();
        }

        public void ApplyRelaySettings(bool enabled, string url, string key)
        {
            Config.RelayEnabled = enabled;
            Config.RelayUrl = (url ?? "").Trim();
            Config.RelayKey = (key ?? "").Trim();
            Config.Save();
            if (enabled && !string.IsNullOrWhiteSpace(Config.RelayUrl))
            {
                Relay.Start();
            }
            else
            {
                Relay.Stop();
            }
            RaiseStateChanged();
        }

        public void RevokeDevice(string clientId)
        {
            Config.RevokeTrusted(clientId);
            List<WebSocketSession> toClose = new List<WebSocketSession>();
            lock (_sessionsLock)
            {
                for (int i = 0; i < _sessions.Count; i++)
                {
                    if (string.Equals(_sessions[i].ClientId, clientId, StringComparison.OrdinalIgnoreCase))
                    {
                        toClose.Add(_sessions[i]);
                    }
                }
            }
            for (int i = 0; i < toClose.Count; i++)
            {
                toClose[i].Close();
            }
            RaiseStateChanged();
        }

        public List<ActiveSessionInfo> GetActiveSessions()
        {
            List<ActiveSessionInfo> list = new List<ActiveSessionInfo>();
            lock (_sessionsLock)
            {
                for (int i = 0; i < _sessions.Count; i++)
                {
                    if (_sessions[i].IsAuthenticated)
                    {
                        list.Add(_sessions[i].ToInfo());
                    }
                }
            }
            return list;
        }

        public string BuildCurrentPairingUri()
        {
            return Config.BuildPairingUri(NetworkDiscovery.GetAllIpStrings());
        }

        private void CycleAllSessionMonitors()
        {
            List<WebSocketSession> copy;
            lock (_sessionsLock)
            {
                copy = new List<WebSocketSession>(_sessions);
            }
            for (int i = 0; i < copy.Count; i++)
            {
                copy[i].CycleMonitor();
            }
        }

        private void OnSessionAuthenticated(WebSocketSession session)
        {
            lock (_sessionsLock)
            {
                if (!_sessions.Contains(session)) _sessions.Add(session);
            }
            RaiseStateChanged();
        }

        private void OnSessionClosed(WebSocketSession session)
        {
            lock (_sessionsLock)
            {
                _sessions.Remove(session);
            }
            RaiseStateChanged();
        }

        private void RaiseStateChanged()
        {
            Action handler = StateChanged;
            if (handler != null)
            {
                try { handler(); } catch { }
            }
        }

        public void Dispose()
        {
            List<WebSocketSession> copy;
            lock (_sessionsLock)
            {
                copy = new List<WebSocketSession>(_sessions);
                _sessions.Clear();
            }
            for (int i = 0; i < copy.Count; i++)
            {
                copy[i].Close();
            }
            BleServer.Dispose();
            Relay.Dispose();
            WsServer.Dispose();
            Discovery.Dispose();
            Injector.Dispose();
        }
    }
}
