using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace PadLinkHost
{
    [DataContract]
    public class TrustedDevice
    {
        [DataMember(Name = "clientId")]
        public string ClientId { get; set; }

        [DataMember(Name = "clientName")]
        public string ClientName { get; set; }

        [DataMember(Name = "pairToken")]
        public string PairToken { get; set; }

        [DataMember(Name = "lastSeenUtc")]
        public string LastSeenUtc { get; set; }
    }

    [DataContract]
    public class HostConfig
    {
        [DataMember(Name = "deviceId")]
        public string DeviceId { get; set; }

        [DataMember(Name = "hostName")]
        public string HostName { get; set; }

        [DataMember(Name = "pinCode")]
        public string PinCode { get; set; }

        [DataMember(Name = "tcpPort")]
        public int TcpPort { get; set; }

        [DataMember(Name = "udpPort")]
        public int UdpPort { get; set; }

        [DataMember(Name = "defaultFps")]
        public int DefaultFps { get; set; }

        [DataMember(Name = "defaultQuality")]
        public int DefaultQuality { get; set; }

        [DataMember(Name = "defaultMaxWidth")]
        public int DefaultMaxWidth { get; set; }

        [DataMember(Name = "relayUrl")]
        public string RelayUrl { get; set; }

        [DataMember(Name = "relayKey")]
        public string RelayKey { get; set; }

        [DataMember(Name = "relayEnabled")]
        public bool RelayEnabled { get; set; }

        [DataMember(Name = "bleEnabled")]
        public bool BleEnabled { get; set; }

        [DataMember(Name = "trustedDevices")]
        public List<TrustedDevice> TrustedDevices { get; set; }

        private static readonly object FileLock = new object();

        public HostConfig()
        {
            TcpPort = 9870;
            UdpPort = 9871;
            DefaultFps = 30;
            DefaultQuality = 65;
            DefaultMaxWidth = 1920;
            RelayUrl = "";
            RelayKey = "";
            RelayEnabled = false;
            BleEnabled = true;
            TrustedDevices = new List<TrustedDevice>();
        }

        public static string GetConfigPath()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string portablePath = Path.Combine(exeDir, "padlink_host_config.json");
            if (File.Exists(portablePath))
            {
                return portablePath;
            }
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string dir = Path.Combine(appData, "PadLink");
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            return Path.Combine(dir, "padlink_host_config.json");
        }

        public static HostConfig LoadOrCreate()
        {
            string path = GetConfigPath();
            lock (FileLock)
            {
                if (File.Exists(path))
                {
                    try
                    {
                        byte[] bytes = File.ReadAllBytes(path);
                        using (MemoryStream ms = new MemoryStream(bytes))
                        {
                            DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(HostConfig));
                            HostConfig cfg = ser.ReadObject(ms) as HostConfig;
                            if (cfg != null)
                            {
                                cfg.EnsureDefaults();
                                return cfg;
                            }
                        }
                    }
                    catch
                    {
                    }
                }
                HostConfig fresh = new HostConfig();
                fresh.EnsureDefaults();
                fresh.Save();
                return fresh;
            }
        }

        public void EnsureDefaults()
        {
            if (string.IsNullOrWhiteSpace(DeviceId))
            {
                DeviceId = "PL-" + RandomHex(3).ToUpperInvariant();
            }
            if (string.IsNullOrWhiteSpace(HostName))
            {
                HostName = Environment.MachineName;
            }
            if (string.IsNullOrWhiteSpace(PinCode) || PinCode.Length != 6)
            {
                PinCode = GeneratePin();
            }
            if (TcpPort <= 0 || TcpPort > 65535) TcpPort = 9870;
            if (UdpPort <= 0 || UdpPort > 65535) UdpPort = 9871;
            if (DefaultFps < 5 || DefaultFps > 60) DefaultFps = 30;
            if (DefaultQuality < 25 || DefaultQuality > 95) DefaultQuality = 65;
            if (DefaultMaxWidth < 640 || DefaultMaxWidth > 3840) DefaultMaxWidth = 1920;
            if (TrustedDevices == null) TrustedDevices = new List<TrustedDevice>();
            if (RelayUrl == null) RelayUrl = "";
            if (RelayKey == null) RelayKey = "";
        }

        public void Save()
        {
            string path = GetConfigPath();
            lock (FileLock)
            {
                try
                {
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }
                    using (MemoryStream ms = new MemoryStream())
                    {
                        DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(HostConfig));
                        ser.WriteObject(ms, this);
                        File.WriteAllBytes(path, ms.ToArray());
                    }
                }
                catch
                {
                }
            }
        }

        public static string GeneratePin()
        {
            byte[] buf = new byte[4];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(buf);
            }
            uint num = BitConverter.ToUInt32(buf, 0) % 1000000u;
            return num.ToString("D6");
        }

        public static string RandomHex(int byteCount)
        {
            byte[] buf = new byte[byteCount];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(buf);
            }
            StringBuilder sb = new StringBuilder(byteCount * 2);
            for (int i = 0; i < buf.Length; i++)
            {
                sb.Append(buf[i].ToString("x2"));
            }
            return sb.ToString();
        }

        public TrustedDevice FindTrusted(string clientId)
        {
            if (string.IsNullOrEmpty(clientId)) return null;
            lock (FileLock)
            {
                for (int i = 0; i < TrustedDevices.Count; i++)
                {
                    if (string.Equals(TrustedDevices[i].ClientId, clientId, StringComparison.OrdinalIgnoreCase))
                    {
                        return TrustedDevices[i];
                    }
                }
            }
            return null;
        }

        public string IssueOrRefreshToken(string clientId, string clientName, bool persist)
        {
            lock (FileLock)
            {
                TrustedDevice existing = null;
                for (int i = 0; i < TrustedDevices.Count; i++)
                {
                    if (string.Equals(TrustedDevices[i].ClientId, clientId, StringComparison.OrdinalIgnoreCase))
                    {
                        existing = TrustedDevices[i];
                        break;
                    }
                }
                if (existing == null)
                {
                    existing = new TrustedDevice();
                    existing.ClientId = clientId;
                    existing.PairToken = RandomHex(32);
                    TrustedDevices.Add(existing);
                }
                existing.ClientName = string.IsNullOrWhiteSpace(clientName) ? "iPad" : clientName;
                existing.LastSeenUtc = DateTime.UtcNow.ToString("o");
                if (persist)
                {
                    Save();
                }
                return existing.PairToken;
            }
        }

        public void RevokeTrusted(string clientId)
        {
            lock (FileLock)
            {
                for (int i = TrustedDevices.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(TrustedDevices[i].ClientId, clientId, StringComparison.OrdinalIgnoreCase))
                    {
                        TrustedDevices.RemoveAt(i);
                    }
                }
            }
            Save();
        }

        public string BuildPairingUri(List<string> ips)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("padlink://pair?id=").Append(Uri.EscapeDataString(DeviceId ?? ""));
            sb.Append("&name=").Append(Uri.EscapeDataString(HostName ?? ""));
            sb.Append("&port=").Append(TcpPort);
            sb.Append("&pin=").Append(Uri.EscapeDataString(PinCode ?? ""));
            if (ips != null && ips.Count > 0)
            {
                sb.Append("&ips=").Append(Uri.EscapeDataString(string.Join(",", ips.ToArray())));
            }
            if (!string.IsNullOrWhiteSpace(RelayUrl))
            {
                sb.Append("&relay=").Append(Uri.EscapeDataString(RelayUrl.Trim()));
                sb.Append("&room=").Append(Uri.EscapeDataString(DeviceId ?? ""));
            }
            return sb.ToString();
        }

        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "PadLinkHost";

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(RunValueName);
                    return val != null && !string.IsNullOrWhiteSpace(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SetAutoStart(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        string exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
                        key.SetValue(RunValueName, "\"" + exe + "\" --minimized");
                    }
                    else
                    {
                        key.DeleteValue(RunValueName, false);
                    }
                }
            }
            catch
            {
            }
        }
    }
}
