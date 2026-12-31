using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace PadLinkHost
{
    public static class ProtocolConstants
    {
        public const string UdpDiscoveryProbe = "PADLINK_DISCOVER_V1";
        public const string BleServiceUuid = "D8F10001-4A7C-4E9B-9C12-8F3A2B1C0001";
        public const string BleHostInfoCharUuid = "D8F10002-4A7C-4E9B-9C12-8F3A2B1C0001";
        public const string BleAuthCharUuid = "D8F10003-4A7C-4E9B-9C12-8F3A2B1C0001";
        public const string BleFastInputCharUuid = "D8F10004-4A7C-4E9B-9C12-8F3A2B1C0001";
        public const int ProtocolVersion = 1;

        public const byte OpMouseMoveRel = 0x01;
        public const byte OpMouseButton = 0x02;
        public const byte OpScroll = 0x03;
        public const byte OpKeyVk = 0x04;
        public const byte OpUnicodeText = 0x05;
        public const byte OpStylusAbs = 0x06;
        public const byte OpSystemAction = 0x07;
        public const byte OpPing = 0x08;
        public const byte OpPong = 0x09;
        public const byte OpFrameAck = 0x0A;
        public const byte OpVideoFrame = 0x10;
    }

    public class DecodedInputPacket
    {
        public byte Opcode;
        public short Dx;
        public short Dy;
        public byte ButtonsMask;
        public byte Button;
        public byte Action;
        public byte Modifiers;
        public short WheelY;
        public short WheelX;
        public byte Flags;
        public ushort VkCode;
        public string Text;
        public ushort NormX;
        public ushort NormY;
        public ushort Pressure;
        public sbyte TiltX;
        public sbyte TiltY;
        public byte ActionId;
        public ulong ClientTsMs;
        public uint FrameSeq;
    }

    public static class BinaryProtocol
    {
        public static string ComputeHmacSha256Hex(string key, string message)
        {
            byte[] keyBytes = Encoding.UTF8.GetBytes(key ?? "");
            byte[] msgBytes = Encoding.UTF8.GetBytes(message ?? "");
            using (HMACSHA256 hmac = new HMACSHA256(keyBytes))
            {
                byte[] hash = hmac.ComputeHash(msgBytes);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                return sb.ToString();
            }
        }

        public static bool FixedTimeEqualsAscii(string a, string b)
        {
            if (a == null || b == null) return false;
            if (a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++)
            {
                diff |= a[i] ^ b[i];
            }
            return diff == 0;
        }

        public static bool VerifyAuthProof(string nonce, string clientId, string secret, string providedProof)
        {
            if (string.IsNullOrEmpty(nonce) || string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(providedProof))
            {
                return false;
            }
            string expected = ComputeHmacSha256Hex(secret, nonce + ":" + clientId);
            return FixedTimeEqualsAscii(expected, providedProof.Trim().ToLowerInvariant());
        }

        public static DecodedInputPacket Decode(byte[] data, int offset, int length)
        {
            if (data == null || length < 1 || offset < 0 || offset + length > data.Length)
            {
                return null;
            }
            byte op = data[offset];
            DecodedInputPacket pkt = new DecodedInputPacket();
            pkt.Opcode = op;

            switch (op)
            {
                case ProtocolConstants.OpMouseMoveRel:
                    if (length < 6) return null;
                    pkt.Dx = ReadInt16LE(data, offset + 1);
                    pkt.Dy = ReadInt16LE(data, offset + 3);
                    pkt.ButtonsMask = data[offset + 5];
                    return pkt;

                case ProtocolConstants.OpMouseButton:
                    if (length < 4) return null;
                    pkt.Button = data[offset + 1];
                    pkt.Action = data[offset + 2];
                    pkt.Modifiers = data[offset + 3];
                    return pkt;

                case ProtocolConstants.OpScroll:
                    if (length < 6) return null;
                    pkt.WheelY = ReadInt16LE(data, offset + 1);
                    pkt.WheelX = ReadInt16LE(data, offset + 3);
                    pkt.Flags = data[offset + 5];
                    return pkt;

                case ProtocolConstants.OpKeyVk:
                    if (length < 5) return null;
                    pkt.VkCode = ReadUInt16LE(data, offset + 1);
                    pkt.Action = data[offset + 3];
                    pkt.Modifiers = data[offset + 4];
                    return pkt;

                case ProtocolConstants.OpUnicodeText:
                    if (length < 3) return null;
                    int byteLen = ReadUInt16LE(data, offset + 1);
                    if (length < 3 + byteLen) return null;
                    pkt.Text = Encoding.UTF8.GetString(data, offset + 3, byteLen);
                    return pkt;

                case ProtocolConstants.OpStylusAbs:
                    if (length < 11) return null;
                    pkt.NormX = ReadUInt16LE(data, offset + 1);
                    pkt.NormY = ReadUInt16LE(data, offset + 3);
                    pkt.Pressure = ReadUInt16LE(data, offset + 5);
                    if (pkt.Pressure > 1024) pkt.Pressure = 1024;
                    pkt.TiltX = unchecked((sbyte)data[offset + 7]);
                    pkt.TiltY = unchecked((sbyte)data[offset + 8]);
                    pkt.Flags = data[offset + 9];
                    // byte [offset + 10] reserved
                    return pkt;

                case ProtocolConstants.OpSystemAction:
                    if (length < 2) return null;
                    pkt.ActionId = data[offset + 1];
                    return pkt;

                case ProtocolConstants.OpPing:
                    if (length < 9) return null;
                    pkt.ClientTsMs = ReadUInt64LE(data, offset + 1);
                    return pkt;

                case ProtocolConstants.OpFrameAck:
                    if (length < 5) return null;
                    pkt.FrameSeq = ReadUInt32LE(data, offset + 1);
                    return pkt;

                default:
                    return null;
            }
        }

        public static byte[] EncodePong(ulong clientTsMs)
        {
            byte[] buf = new byte[9];
            buf[0] = ProtocolConstants.OpPong;
            WriteUInt64LE(buf, 1, clientTsMs);
            return buf;
        }

        public static byte[] EncodeVideoFrame(uint frameSeq, byte monitorIdx, ushort cursorNormX, ushort cursorNormY, ushort width, ushort height, bool cursorVisible, byte[] jpegBytes, int jpegLen)
        {
            byte[] buf = new byte[16 + jpegLen];
            buf[0] = ProtocolConstants.OpVideoFrame;
            WriteUInt32LE(buf, 1, frameSeq);
            buf[5] = monitorIdx;
            WriteUInt16LE(buf, 6, cursorNormX);
            WriteUInt16LE(buf, 8, cursorNormY);
            WriteUInt16LE(buf, 10, width);
            WriteUInt16LE(buf, 12, height);
            buf[14] = cursorVisible ? (byte)1 : (byte)0;
            buf[15] = 0;
            Buffer.BlockCopy(jpegBytes, 0, buf, 16, jpegLen);
            return buf;
        }

        public static short ReadInt16LE(byte[] b, int o)
        {
            return (short)(b[o] | (b[o + 1] << 8));
        }

        public static ushort ReadUInt16LE(byte[] b, int o)
        {
            return (ushort)(b[o] | (b[o + 1] << 8));
        }

        public static uint ReadUInt32LE(byte[] b, int o)
        {
            return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
        }

        public static ulong ReadUInt64LE(byte[] b, int o)
        {
            uint lo = ReadUInt32LE(b, o);
            uint hi = ReadUInt32LE(b, o + 4);
            return ((ulong)hi << 32) | lo;
        }

        public static void WriteUInt16LE(byte[] b, int o, ushort v)
        {
            b[o] = (byte)(v & 0xFF);
            b[o + 1] = (byte)((v >> 8) & 0xFF);
        }

        public static void WriteUInt32LE(byte[] b, int o, uint v)
        {
            b[o] = (byte)(v & 0xFF);
            b[o + 1] = (byte)((v >> 8) & 0xFF);
            b[o + 2] = (byte)((v >> 16) & 0xFF);
            b[o + 3] = (byte)((v >> 24) & 0xFF);
        }

        public static void WriteUInt64LE(byte[] b, int o, ulong v)
        {
            WriteUInt32LE(b, o, (uint)(v & 0xFFFFFFFFu));
            WriteUInt32LE(b, o + 4, (uint)((v >> 32) & 0xFFFFFFFFu));
        }
    }

    public static class MiniJson
    {
        public static string Escape(string s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder(s.Length + 8);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4"));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            return sb.ToString();
        }

        public static Dictionary<string, object> ParseObject(string json)
        {
            if (string.IsNullOrEmpty(json)) return new Dictionary<string, object>();
            int idx = 0;
            object val = ParseValue(json, ref idx);
            Dictionary<string, object> dict = val as Dictionary<string, object>;
            if (dict == null) return new Dictionary<string, object>();
            return dict;
        }

        public static string GetString(Dictionary<string, object> dict, string key, string def)
        {
            object v;
            if (dict != null && dict.TryGetValue(key, out v) && v != null)
            {
                return v.ToString();
            }
            return def;
        }

        public static int GetInt(Dictionary<string, object> dict, string key, int def)
        {
            object v;
            if (dict != null && dict.TryGetValue(key, out v) && v != null)
            {
                int res;
                if (int.TryParse(v.ToString(), out res)) return res;
                double d;
                if (double.TryParse(v.ToString(), out d)) return (int)Math.Round(d);
            }
            return def;
        }

        public static bool GetBool(Dictionary<string, object> dict, string key, bool def)
        {
            object v;
            if (dict != null && dict.TryGetValue(key, out v) && v != null)
            {
                if (v is bool) return (bool)v;
                bool b;
                if (bool.TryParse(v.ToString(), out b)) return b;
            }
            return def;
        }

        private static void SkipWs(string s, ref int idx)
        {
            while (idx < s.Length)
            {
                char c = s[idx];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') idx++;
                else break;
            }
        }

        private static object ParseValue(string s, ref int idx)
        {
            SkipWs(s, ref idx);
            if (idx >= s.Length) return null;
            char c = s[idx];
            if (c == '{') return ParseObj(s, ref idx);
            if (c == '[') return ParseArr(s, ref idx);
            if (c == '"') return ParseStr(s, ref idx);
            if (c == 't' && MatchLit(s, ref idx, "true")) return true;
            if (c == 'f' && MatchLit(s, ref idx, "false")) return false;
            if (c == 'n' && MatchLit(s, ref idx, "null")) return null;
            return ParseNum(s, ref idx);
        }

        private static bool MatchLit(string s, ref int idx, string lit)
        {
            if (idx + lit.Length <= s.Length && string.CompareOrdinal(s, idx, lit, 0, lit.Length) == 0)
            {
                idx += lit.Length;
                return true;
            }
            return false;
        }

        private static Dictionary<string, object> ParseObj(string s, ref int idx)
        {
            Dictionary<string, object> map = new Dictionary<string, object>(StringComparer.Ordinal);
            idx++; // '{'
            while (idx < s.Length)
            {
                SkipWs(s, ref idx);
                if (idx >= s.Length) break;
                if (s[idx] == '}') { idx++; break; }
                string key = ParseStr(s, ref idx);
                SkipWs(s, ref idx);
                if (idx < s.Length && s[idx] == ':') idx++;
                object val = ParseValue(s, ref idx);
                map[key] = val;
                SkipWs(s, ref idx);
                if (idx < s.Length && s[idx] == ',') idx++;
                else if (idx < s.Length && s[idx] == '}') { idx++; break; }
            }
            return map;
        }

        private static List<object> ParseArr(string s, ref int idx)
        {
            List<object> list = new List<object>();
            idx++; // '['
            while (idx < s.Length)
            {
                SkipWs(s, ref idx);
                if (idx >= s.Length) break;
                if (s[idx] == ']') { idx++; break; }
                list.Add(ParseValue(s, ref idx));
                SkipWs(s, ref idx);
                if (idx < s.Length && s[idx] == ',') idx++;
                else if (idx < s.Length && s[idx] == ']') { idx++; break; }
            }
            return list;
        }

        private static string ParseStr(string s, ref int idx)
        {
            SkipWs(s, ref idx);
            if (idx >= s.Length || s[idx] != '"') return "";
            idx++;
            StringBuilder sb = new StringBuilder();
            while (idx < s.Length)
            {
                char c = s[idx++];
                if (c == '"') break;
                if (c == '\\' && idx < s.Length)
                {
                    char e = s[idx++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (idx + 4 <= s.Length)
                            {
                                int code;
                                if (int.TryParse(s.Substring(idx, 4), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out code))
                                {
                                    sb.Append((char)code);
                                }
                                idx += 4;
                            }
                            break;
                        default: sb.Append(e); break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static string ParseNum(string s, ref int idx)
        {
            int start = idx;
            while (idx < s.Length)
            {
                char c = s[idx];
                if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E') idx++;
                else break;
            }
            if (idx == start) idx++;
            return s.Substring(start, Math.Min(idx, s.Length) - start);
        }
    }
}
