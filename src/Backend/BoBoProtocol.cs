using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace DualRemote
{
    internal enum BoBoPacketType : byte
    {
        ControlJson = 0x01,
        VideoH264 = 0x02,
        AudioAdpcm = 0x03,
        InputEvent = 0x04,
        FileChunk = 0x05,
        CursorShape = 0x06,
        AudioAac = 0x07,
        VideoHevc = 0x08,
        VideoLossless444 = 0x09
    }

    internal sealed class BoBoMonitorDescriptor
    {
        internal int Index;
        internal string Name = "DISPLAY1";
        internal int Width = 1920;
        internal int Height = 1080;
        internal bool IsPrimary = true;
    }

    internal sealed class BoBoDiscoveredPeer
    {
        internal string NodeId = "";
        internal string DeviceCode = "";
        internal string DeviceName = "";
        internal string Host = "";
        internal int Port = BoBoProtocol.DefaultTcpPort;
        internal string Version = AppUpdater.FallbackVersion;
        internal string Platform = BoBoProtocol.PlatformWindows;
        internal string HostControlMode = BoBoProtocol.ControlModeFull;
        internal bool AllowIncoming = true;
        internal DateTime LastSeenUtc = DateTime.UtcNow;
    }

    internal sealed class BoBoLocalPairSession
    {
        internal const int MaxFailedAttempts = 5;
        internal string Pin = "";
        internal DateTime CreatedUtc;
        internal DateTime ExpiresUtc;
        internal int FailedAttempts;
        internal bool PersistTrust = true;
        internal bool AllowFileAccess = true;

        internal int RemainingSeconds
        {
            get
            {
                int rem = (int)Math.Ceiling((ExpiresUtc - DateTime.UtcNow).TotalSeconds);
                return rem > 0 ? rem : 0;
            }
        }

        internal bool IsExpired
        {
            get { return DateTime.UtcNow >= ExpiresUtc || FailedAttempts >= MaxFailedAttempts; }
        }
    }

    internal enum BoBoFileTransferStage
    {
        Connecting = 0,
        WaitingApproval = 1,
        Sending = 2,
        Verifying = 3,
        Saved = 4,
        Stopping = 5,
        CancelledNotSaved = 6,
        CancelledAlreadySaved = 7,
        Failed = 8
    }

    internal sealed class BoBoFileTransferProgress
    {
        internal string TransferId = "";
        internal string FileName = "";
        internal long BytesTransferred;
        internal long TotalBytes;
        internal bool Preparing;
        internal long PreparedBytes;
        internal bool Completed;
        internal bool IdentityConflict;
        internal bool Resumed;
        internal BoBoFileTransferStage Stage = BoBoFileTransferStage.Connecting;
        internal bool Cancelled;
        internal bool RemoteCancelConfirmed;
        internal bool RemoteSavedOnCancel;
        internal string RemoteNodeId = "";
        internal string RemoteThumbprint = "";
        internal string SavedPath = "";
        internal string Error = "";
    }

    internal sealed class BoBoRemoteDirEntry
    {
        internal string Name = "";
        internal string FullPath = "";
        internal bool IsDirectory;
        internal long SizeBytes;
        internal long LastWriteUtcTicks;
    }

    internal sealed class BoBoRemoteDirListing
    {
        internal bool Ok;
        internal bool IdentityConflict;
        internal string RemoteNodeId = "";
        internal string RemoteThumbprint = "";
        internal string CurrentPath = "";
        internal string ParentPath = "";
        internal string Error = "";
        internal List<BoBoRemoteDirEntry> Entries = new List<BoBoRemoteDirEntry>();
    }

    internal struct BoBoFrame
    {
        internal BoBoPacketType Type;
        internal uint FlagsOrTimestamp;
        internal byte[] Payload;
    }

    /// <summary>
    /// BoBo V6 专属二进制帧协议与序列化工具（TCP+TLS 1.2 端口 49810，LAN UDP 发现端口 49812）。
    /// 彻底与第三方 Sunshine 47989 / Moonlight / RustDesk 端口隔离，仅 BoBo远程 双端可互通。
    /// </summary>
    internal static class BoBoProtocol
    {
        internal const string ProtocolMagic = "BOBO6";
        internal const string ProtocolVersion = "6.2";
        internal const string PlatformWindows = "windows";
        internal const string PlatformMacOS = "macos";
        internal const string PlatformAndroid = "android";
        internal const string PlatformIOS = "ios";
        internal const string ControlModeFull = "full";
        internal const string ControlModeViewOnly = "view_only";

        internal const byte InputKindTouch = 7;
        internal const byte InputKindMobileNav = 8;

        internal const int MobileNavBack = 1;
        internal const int MobileNavHome = 2;
        internal const int MobileNavRecents = 3;
        internal const int MobileNavNotifications = 4;
        internal const int MobileNavLock = 5;
        internal const int MobileNavVolumeUp = 6;
        internal const int MobileNavVolumeDown = 7;
        internal const int MobileNavPowerDialog = 8;

        internal const int DefaultTcpPort = 49810;
        internal const int DefaultUdpPort = 49811;
        internal const int DiscoveryUdpPort = 49812;
        internal const int HeaderBytes = 9;
        internal const int MaxPreAuthPayloadBytes = 64 * 1024;
        internal const int MaxControlPayloadBytes = 2 * 1024 * 1024;
        internal const int MaxVideoPayloadBytes = 16 * 1024 * 1024;
        internal const int MaxFileChunkPayloadBytes = 512 * 1024;
        internal const long MaxFileTransferBytes = 1024L * 1024L * 1024L * 1024L; // 1 TiB 64-bit streaming cap

        private static readonly HashSet<string> WindowsReservedFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        internal static string SanitizeReceivedFileName(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName)) return "received.bin";
            string s = rawName.Replace('\\', '/');
            int slash = s.LastIndexOf('/');
            if (slash >= 0) s = s.Substring(slash + 1);

            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c < 0x20 || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|')
                    continue;
                sb.Append(c);
            }
            string cleaned = sb.ToString().Trim().TrimEnd('.');
            if (cleaned.Length > 180) cleaned = cleaned.Substring(0, 180).Trim().TrimEnd('.');
            if (string.IsNullOrEmpty(cleaned) || cleaned == "." || cleaned == "..") return "received.bin";

            string stem = Path.GetFileNameWithoutExtension(cleaned);
            if (!string.IsNullOrEmpty(stem) && WindowsReservedFileNames.Contains(stem))
            {
                cleaned = "_" + cleaned;
            }
            return cleaned;
        }

        internal static bool IsValidHexSha256(string hex)
        {
            if (string.IsNullOrEmpty(hex) || hex.Length != 64) return false;
            for (int i = 0; i < 64; i++)
            {
                char c = hex[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!ok) return false;
            }
            return true;
        }

        internal static async Task WriteFrameAsync(
            Stream stream,
            BoBoPacketType type,
            uint flagsOrTs,
            byte[] payload,
            int offset,
            int count,
            CancellationToken ct)
        {
            int actualCount = (payload != null && count > 0) ? count : 0;
            if (actualCount == 0)
            {
                byte[] header = new byte[HeaderBytes];
                header[0] = (byte)type;
                WriteInt32LE(header, 1, 0);
                WriteUInt32LE(header, 5, flagsOrTs);
                await stream.WriteAsync(header, 0, HeaderBytes, ct).ConfigureAwait(false);
                return;
            }
            if (actualCount <= 262144)
            {
                // Combine header + payload into ONE contiguous TLS write (eliminates 9-byte split TLS record overhead!)
                byte[] packet = new byte[HeaderBytes + actualCount];
                packet[0] = (byte)type;
                WriteInt32LE(packet, 1, actualCount);
                WriteUInt32LE(packet, 5, flagsOrTs);
                Buffer.BlockCopy(payload, offset, packet, HeaderBytes, actualCount);
                await stream.WriteAsync(packet, 0, packet.Length, ct).ConfigureAwait(false);
                return;
            }
            byte[] hdr = new byte[HeaderBytes];
            hdr[0] = (byte)type;
            WriteInt32LE(hdr, 1, actualCount);
            WriteUInt32LE(hdr, 5, flagsOrTs);
            await stream.WriteAsync(hdr, 0, HeaderBytes, ct).ConfigureAwait(false);
            await stream.WriteAsync(payload, offset, actualCount, ct).ConfigureAwait(false);
        }

        internal static Task WriteJsonAsync(Stream stream, Dictionary<string, object> obj, CancellationToken ct)
        {
            var ser = new JavaScriptSerializer();
            ser.MaxJsonLength = MaxControlPayloadBytes;
            byte[] bytes = Encoding.UTF8.GetBytes(ser.Serialize(obj));
            return WriteFrameAsync(stream, BoBoPacketType.ControlJson, 0, bytes, 0, bytes.Length, ct);
        }

        internal static async Task<bool> ReadFrameAsync(Stream stream, CancellationToken ct, Action<BoBoFrame> onFrame, int maxPayloadOverride = 0)
        {
            byte[] header = new byte[HeaderBytes];
            if (!await ReadExactAsync(stream, header, 0, HeaderBytes, ct).ConfigureAwait(false))
            {
                return false;
            }

            BoBoPacketType type = (BoBoPacketType)header[0];
            int length = ReadInt32LE(header, 1);
            uint flags = ReadUInt32LE(header, 5);

            int maxAllowed = (type == BoBoPacketType.VideoH264 ||
                              type == BoBoPacketType.VideoHevc ||
                              type == BoBoPacketType.VideoLossless444)
                ? MaxVideoPayloadBytes
                : MaxControlPayloadBytes;
            if (maxPayloadOverride > 0 && maxPayloadOverride < maxAllowed)
            {
                maxAllowed = maxPayloadOverride;
            }
            if (length < 0 || length > maxAllowed)
            {
                throw new InvalidDataException("BoBo6 frame payload length out of bounds: " + length);
            }

            byte[] payload = length > 0 ? new byte[length] : new byte[0];
            if (length > 0 && !await ReadExactAsync(stream, payload, 0, length, ct).ConfigureAwait(false))
            {
                return false;
            }

            if (onFrame != null)
            {
                onFrame(new BoBoFrame
                {
                    Type = type,
                    FlagsOrTimestamp = flags,
                    Payload = payload
                });
            }
            return true;
        }

        internal static async Task<BoBoFrame?> ReadOneFrameAsync(Stream stream, CancellationToken ct, int maxPayloadOverride = 0)
        {
            BoBoFrame? result = null;
            bool ok = await ReadFrameAsync(stream, ct, delegate(BoBoFrame f) { result = f; }, maxPayloadOverride).ConfigureAwait(false);
            return ok ? result : null;
        }

        private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, int offset, int count, CancellationToken ct)
        {
            int readTotal = 0;
            while (readTotal < count)
            {
                int n = await stream.ReadAsync(buffer, offset + readTotal, count - readTotal, ct).ConfigureAwait(false);
                if (n <= 0) return false;
                readTotal += n;
            }
            return true;
        }

        internal static byte[] BuildVideoPayload(int width, int height, bool isKeyframe, byte[] h264Data)
        {
            int h264Len = h264Data != null ? h264Data.Length : 0;
            byte[] buf = new byte[5 + h264Len];
            WriteUInt16LE(buf, 0, (ushort)(width & 0xFFFF));
            WriteUInt16LE(buf, 2, (ushort)(height & 0xFFFF));
            buf[4] = isKeyframe ? (byte)1 : (byte)0;
            if (h264Len > 0) Buffer.BlockCopy(h264Data, 0, buf, 5, h264Len);
            return buf;
        }

        internal static bool ParseVideoPayload(byte[] payload, out int width, out int height, out bool isKeyframe, out byte[] h264Data)
        {
            width = 0;
            height = 0;
            isKeyframe = false;
            h264Data = null;
            if (payload == null || payload.Length <= 5) return false;
            width = ReadUInt16LE(payload, 0);
            height = ReadUInt16LE(payload, 2);
            isKeyframe = (payload[4] & 1) != 0;
            int len = payload.Length - 5;
            h264Data = new byte[len];
            Buffer.BlockCopy(payload, 5, h264Data, 0, len);
            return true;
        }

        internal static byte[] BuildAudioPayload(int sampleRate, int channels, int sampleCount, byte[] adpcmData)
        {
            int len = adpcmData != null ? adpcmData.Length : 0;
            byte[] buf = new byte[7 + len];
            WriteInt32LE(buf, 0, sampleRate);
            buf[4] = (byte)(channels & 0xFF);
            WriteUInt16LE(buf, 5, (ushort)(sampleCount & 0xFFFF));
            if (len > 0) Buffer.BlockCopy(adpcmData, 0, buf, 7, len);
            return buf;
        }

        internal static bool ParseAudioPayload(byte[] payload, out int sampleRate, out int channels, out int sampleCount, out byte[] adpcmData)
        {
            sampleRate = 48000;
            channels = 2;
            sampleCount = 0;
            adpcmData = null;
            if (payload == null || payload.Length <= 7) return false;
            sampleRate = ReadInt32LE(payload, 0);
            channels = payload[4];
            sampleCount = ReadUInt16LE(payload, 5);
            int len = payload.Length - 7;
            adpcmData = new byte[len];
            Buffer.BlockCopy(payload, 7, adpcmData, 0, len);
            return true;
        }

        internal static byte[] BuildInputPayload(BoBoInputPacket pkt)
        {
            byte[] buf = new byte[6];
            buf[0] = pkt.Kind;
            buf[1] = pkt.Flags;
            WriteInt16LE(buf, 2, pkt.A);
            WriteInt16LE(buf, 4, pkt.B);
            return buf;
        }

        internal static bool ParseInputPayload(byte[] payload, out BoBoInputPacket pkt)
        {
            pkt = new BoBoInputPacket();
            if (payload == null || payload.Length < 6) return false;
            pkt.Kind = payload[0];
            pkt.Flags = payload[1];
            pkt.A = ReadInt16LE(payload, 2);
            pkt.B = ReadInt16LE(payload, 4);
            return true;
        }

        internal static BoBoInputPacket BuildTouchInput(int pointerId, int action, ushort nx, ushort ny)
        {
            byte flags = (byte)(((pointerId & 0x0F) << 4) | (action & 0x0F));
            return new BoBoInputPacket
            {
                Kind = InputKindTouch,
                Flags = flags,
                A = unchecked((short)nx),
                B = unchecked((short)ny)
            };
        }

        internal static BoBoInputPacket BuildMobileNavInput(int navAction)
        {
            return new BoBoInputPacket
            {
                Kind = InputKindMobileNav,
                Flags = 0,
                A = (short)navAction,
                B = 0
            };
        }

        internal static byte[] BuildFileChunkPayload(string transferId16, long offset, byte[] data, int count)
        {
            byte[] idBytes = new byte[16];
            byte[] rawId = Encoding.ASCII.GetBytes(transferId16 ?? "");
            Buffer.BlockCopy(rawId, 0, idBytes, 0, Math.Min(16, rawId.Length));
            byte[] buf = new byte[24 + count];
            Buffer.BlockCopy(idBytes, 0, buf, 0, 16);
            WriteInt64LE(buf, 16, offset);
            if (count > 0 && data != null) Buffer.BlockCopy(data, 0, buf, 24, count);
            return buf;
        }

        internal static bool ParseFileChunkPayload(byte[] payload, out string transferId16, out long offset, out byte[] chunkData)
        {
            transferId16 = "";
            offset = 0;
            chunkData = null;
            if (payload == null || payload.Length < 24) return false;
            int idLen = 0;
            while (idLen < 16 && payload[idLen] != 0) idLen++;
            transferId16 = Encoding.ASCII.GetString(payload, 0, idLen);
            offset = ReadInt64LE(payload, 16);
            int len = payload.Length - 24;
            chunkData = new byte[len];
            if (len > 0) Buffer.BlockCopy(payload, 24, chunkData, 0, len);
            return true;
        }

        internal static Dictionary<string, object> ParseJsonPayload(byte[] payload)
        {
            if (payload == null || payload.Length == 0) return null;
            try
            {
                string json = Encoding.UTF8.GetString(payload);
                var ser = new JavaScriptSerializer();
                ser.MaxJsonLength = MaxControlPayloadBytes;
                return ser.DeserializeObject(json) as Dictionary<string, object>;
            }
            catch
            {
                return null;
            }
        }

        internal static string GetStr(Dictionary<string, object> map, string key, string fallback)
        {
            object val;
            if (map != null && map.TryGetValue(key, out val) && val != null) return val.ToString();
            return fallback;
        }

        internal static int GetInt(Dictionary<string, object> map, string key, int fallback)
        {
            object val;
            if (map == null || !map.TryGetValue(key, out val) || val == null) return fallback;
            try { return Convert.ToInt32(val); } catch { return fallback; }
        }

        internal static long GetLong(Dictionary<string, object> map, string key, long fallback)
        {
            object val;
            if (map == null || !map.TryGetValue(key, out val) || val == null) return fallback;
            try { return Convert.ToInt64(val); } catch { return fallback; }
        }

        internal static bool GetBool(Dictionary<string, object> map, string key, bool fallback)
        {
            object val;
            if (map == null || !map.TryGetValue(key, out val) || val == null) return fallback;
            try { return Convert.ToBoolean(val); } catch { return fallback; }
        }

        internal static List<Dictionary<string, object>> SerializeMonitors(List<BoBoMonitorDescriptor> monitors)
        {
            var list = new List<Dictionary<string, object>>();
            if (monitors == null) return list;
            for (int i = 0; i < monitors.Count; i++)
            {
                var d = new Dictionary<string, object>();
                d["index"] = monitors[i].Index;
                d["name"] = monitors[i].Name ?? ("DISPLAY" + (i + 1));
                d["width"] = monitors[i].Width;
                d["height"] = monitors[i].Height;
                d["primary"] = monitors[i].IsPrimary;
                list.Add(d);
            }
            return list;
        }

        internal static List<BoBoMonitorDescriptor> ParseMonitors(Dictionary<string, object> map, string key)
        {
            var list = new List<BoBoMonitorDescriptor>();
            object val;
            if (map == null || !map.TryGetValue(key, out val)) return list;
            object[] arr = val as object[];
            if (arr == null) return list;
            for (int i = 0; i < arr.Length; i++)
            {
                var item = arr[i] as Dictionary<string, object>;
                if (item == null) continue;
                list.Add(new BoBoMonitorDescriptor
                {
                    Index = GetInt(item, "index", i),
                    Name = GetStr(item, "name", "DISPLAY" + (i + 1)),
                    Width = GetInt(item, "width", 1920),
                    Height = GetInt(item, "height", 1080),
                    IsPrimary = GetBool(item, "primary", i == 0)
                });
            }
            return list;
        }

        internal static bool IsVirtualOrTunnelNic(NetworkInterface nic)
        {
            if (nic == null ||
                nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
            {
                return true;
            }
            string name = nic.Name ?? "";
            string description = nic.Description ?? "";
            return name.IndexOf("WSL", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Tailscale", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("vEthernet", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Clash", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Mihomo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("FlClash", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Meta", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Sing-box", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("singbox", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("aTrust", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Sangfor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Nekoray", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("V2ray", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("utun", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("Hyper-V", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("vEthernet", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("VirtualBox", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("VMware", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("Tailscale", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("Wintun", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("ZeroTier", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("WireGuard", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("TAP-Windows", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("Clash", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("Mihomo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("FlClash", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("Meta", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("Sing-box", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("singbox", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("aTrust", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("Sangfor", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("Nekoray", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("V2ray", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("utun", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   description.IndexOf("Loopback", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static bool IsLanInterface(NetworkInterface nic)
        {
            if (nic == null || nic.OperationalStatus != OperationalStatus.Up) return false;
            return !IsVirtualOrTunnelNic(nic);
        }

        internal static List<string> GetLocalLanIpv4Addresses()
        {
            var rfc1918 = new List<string>();
            var cgnatPhysical = new List<string>();
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic == null || nic.OperationalStatus != OperationalStatus.Up) continue;
                    bool isVirtual = IsVirtualOrTunnelNic(nic);
                    if (isVirtual) continue;
                    IPInterfaceProperties props = nic.GetIPProperties();
                    if (props == null) continue;
                    foreach (UnicastIPAddressInformation uni in props.UnicastAddresses)
                    {
                        if (uni.Address == null || uni.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        byte[] b = uni.Address.GetAddressBytes();
                        if (b.Length != 4) continue;
                        if (b[0] == 127) continue;
                        if (b[0] == 169 && b[1] == 254) continue;
                        if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) continue;
                        string ipStr = uni.Address.ToString();
                        if (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
                        {
                            // Keep physical Ethernet/Wi-Fi campus CGNAT 100.64.0.0/10 addresses after RFC 1918 LAN IPs
                            if (!cgnatPhysical.Contains(ipStr)) cgnatPhysical.Add(ipStr);
                            continue;
                        }
                        if (!rfc1918.Contains(ipStr)) rfc1918.Add(ipStr);
                    }
                }
            }
            catch { }
            for (int i = 0; i < cgnatPhysical.Count; i++)
            {
                if (!rfc1918.Contains(cgnatPhysical[i])) rfc1918.Add(cgnatPhysical[i]);
            }
            return rfc1918;
        }

        internal static List<IPAddress> GetDirectedBroadcastAddresses()
        {
            var list = new List<IPAddress>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    string name = nic.Name ?? "";
                    string desc = nic.Description ?? "";
                    if (name.IndexOf("WSL", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        desc.IndexOf("Hyper-V", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        desc.IndexOf("Tailscale", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    IPInterfaceProperties props = nic.GetIPProperties();
                    if (props == null) continue;
                    foreach (UnicastIPAddressInformation uni in props.UnicastAddresses)
                    {
                        if (uni.Address == null || uni.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        if (uni.IPv4Mask == null) continue;
                        byte[] ip = uni.Address.GetAddressBytes();
                        byte[] mask = uni.IPv4Mask.GetAddressBytes();
                        if (ip.Length != 4 || mask.Length != 4) continue;
                        if (ip[0] == 127 || (ip[0] == 169 && ip[1] == 254) || (ip[0] == 100 && ip[1] >= 64 && ip[1] <= 127)) continue;
                        byte[] bcast = new byte[4];
                        for (int i = 0; i < 4; i++) bcast[i] = (byte)(ip[i] | (~mask[i]));
                        var addr = new IPAddress(bcast);
                        if (seen.Add(addr.ToString())) list.Add(addr);
                    }
                }
            }
            catch { }
            if (seen.Add("255.255.255.255")) list.Add(IPAddress.Broadcast);
            return list;
        }

        internal static bool IsTailscaleCgnatIp(string host)
        {
            IPAddress ip;
            if (!IPAddress.TryParse(host ?? "", out ip) || ip.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] b = ip.GetAddressBytes();
            return b.Length == 4 && b[0] == 100 && b[1] >= 64 && b[1] <= 127;
        }

        internal static bool IsPrivateLanIp(string host)
        {
            IPAddress ip;
            if (!IPAddress.TryParse(host ?? "", out ip)) return false;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (IPAddress.IsLoopback(ip)) return true;
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (ip.IsIPv6LinkLocal) return true;
                byte[] b6 = ip.GetAddressBytes();
                if (b6.Length != 16 || (b6[0] & 0xFE) != 0xFC) return false;
                // Exclude Tailscale virtual IPv6 ULA prefix fd7a:115c:a1e0::/48 so Tailnet routes never impersonate physical LAN.
                if (b6[0] == 0xfd && b6[1] == 0x7a && b6[2] == 0x11 && b6[3] == 0x5c && b6[4] == 0xa1 && b6[5] == 0xe0)
                    return false;
                return true;
            }
            if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] b = ip.GetAddressBytes();
            if (b.Length != 4) return false;
            if (b[0] == 10) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            return false;
        }

        internal static List<string> ParseStringList(Dictionary<string, object> map, string key)
        {
            var list = new List<string>();
            object val;
            if (map == null || !map.TryGetValue(key, out val) || val == null) return list;
            var enumerable = val as System.Collections.IEnumerable;
            if (enumerable == null || val is string) return list;
            foreach (object item in enumerable)
            {
                if (item != null)
                {
                    string s = item.ToString().Trim();
                    if (s.Length > 0 && !list.Contains(s)) list.Add(s);
                }
            }
            return list;
        }

        private static void WriteInt16LE(byte[] b, int o, short v)
        {
            b[o] = (byte)(v & 0xFF);
            b[o + 1] = (byte)((v >> 8) & 0xFF);
        }

        private static short ReadInt16LE(byte[] b, int o)
        {
            return (short)(b[o] | (b[o + 1] << 8));
        }

        internal static string FormatShortFingerprint(string hex64)
        {
            string clean = (hex64 ?? "").Trim().ToUpperInvariant();
            if (clean.Length < 16) return clean;
            return clean.Substring(0, 4) + "-" + clean.Substring(4, 4) + " … " +
                clean.Substring(clean.Length - 8, 4) + "-" + clean.Substring(clean.Length - 4, 4);
        }

        internal static bool TryParseShareInvite(
            string rawInput,
            out string primaryEndpoint,
            out List<string> backupEndpoints,
            out string pin,
            out string deviceCode)
        {
            string ignoredFp;
            return TryParseShareInvite(rawInput, out primaryEndpoint, out backupEndpoints, out pin, out deviceCode, out ignoredFp);
        }

        internal static bool TryParseShareInvite(
            string rawInput,
            out string primaryEndpoint,
            out List<string> backupEndpoints,
            out string pin,
            out string deviceCode,
            out string fingerprint)
        {
            primaryEndpoint = "";
            backupEndpoints = new List<string>();
            pin = "";
            deviceCode = "";
            fingerprint = "";
            if (string.IsNullOrWhiteSpace(rawInput)) return false;

            string text = rawInput.Trim();
            if (text.StartsWith("bobo://", StringComparison.OrdinalIgnoreCase))
            {
                string body = text.Substring(7).Trim();
                int qIdx = body.IndexOf('?');
                string hostPart = qIdx >= 0 ? body.Substring(0, qIdx).Trim('/') : body.Trim('/');
                if (!string.IsNullOrEmpty(hostPart)) primaryEndpoint = hostPart;
                if (qIdx >= 0 && qIdx + 1 < body.Length)
                {
                    string[] pairs = body.Substring(qIdx + 1).Split('&');
                    for (int i = 0; i < pairs.Length; i++)
                    {
                        int eq = pairs[i].IndexOf('=');
                        if (eq <= 0) continue;
                        string k = pairs[i].Substring(0, eq).Trim().ToLowerInvariant();
                        string v = Uri.UnescapeDataString(pairs[i].Substring(eq + 1).Trim());
                        if (k == "pin" && v.Length == 4) pin = v;
                        else if (k == "code") deviceCode = v;
                        else if ((k == "fp" || k == "thumb" || k == "thumbprint") && IsValidHexSha256(v))
                            fingerprint = v.Trim().ToLowerInvariant();
                        else if (k == "alt" && !string.IsNullOrEmpty(v))
                        {
                            string[] alts = v.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                            for (int j = 0; j < alts.Length; j++) backupEndpoints.Add(alts[j].Trim());
                        }
                    }
                }
                return !string.IsNullOrEmpty(primaryEndpoint);
            }

            bool hasInviteLabels =
                text.IndexOf("连接地址", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("备用地址", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("配对码", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("设备码", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("证书指纹", StringComparison.Ordinal) >= 0;

            if (hasInviteLabels)
            {
                var addrMatch = System.Text.RegularExpressions.Regex.Match(text, @"连接地址\s*[:：]\s*([^\s,，;；]+)");
                if (addrMatch.Success) primaryEndpoint = addrMatch.Groups[1].Value.Trim();

                var altMatches = System.Text.RegularExpressions.Regex.Matches(text, @"备用地址\s*[:：]\s*([^\s,，;；]+(?:\s*[,，]\s*[^\s,，;；]+)*)");
                for (int i = 0; i < altMatches.Count; i++)
                {
                    string[] parts = altMatches[i].Groups[1].Value.Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int j = 0; j < parts.Length; j++)
                    {
                        string ep = parts[j].Trim();
                        if (ep.Length > 0 && !string.Equals(ep, primaryEndpoint, StringComparison.OrdinalIgnoreCase))
                            backupEndpoints.Add(ep);
                    }
                }

                var pinMatch = System.Text.RegularExpressions.Regex.Match(text, @"(?:4位)?配对码\s*[:：]\s*(\d{4})");
                if (pinMatch.Success) pin = pinMatch.Groups[1].Value;

                var codeMatch = System.Text.RegularExpressions.Regex.Match(text, @"设备码\s*[:：]\s*(\d{3}[\s\-]?\d{3}[\s\-]?\d{3})");
                if (codeMatch.Success) deviceCode = codeMatch.Groups[1].Value.Trim();

                var fpMatch = System.Text.RegularExpressions.Regex.Match(text, @"(?:证书)?指纹\s*[:：]\s*([0-9a-fA-F]{64})");
                if (fpMatch.Success && IsValidHexSha256(fpMatch.Groups[1].Value))
                    fingerprint = fpMatch.Groups[1].Value.Trim().ToLowerInvariant();

                if (string.IsNullOrEmpty(primaryEndpoint) && backupEndpoints.Count > 0)
                {
                    primaryEndpoint = backupEndpoints[0];
                    backupEndpoints.RemoveAt(0);
                }
                if (string.IsNullOrEmpty(primaryEndpoint) && !string.IsNullOrEmpty(deviceCode))
                {
                    primaryEndpoint = deviceCode;
                }
                return !string.IsNullOrEmpty(primaryEndpoint);
            }

            // Compact "<host[:port]> <4-digit-pin>" shorthand (e.g. "100.83.253.84 5829")
            string[] tokens = text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 2 && tokens[1].Length == 4)
            {
                bool allDigits = true;
                for (int i = 0; i < 4; i++)
                {
                    if (tokens[1][i] < '0' || tokens[1][i] > '9') { allDigits = false; break; }
                }
                if (allDigits && (tokens[0].IndexOf('.') >= 0 || tokens[0].IndexOf(':') >= 0))
                {
                    primaryEndpoint = tokens[0].Trim();
                    pin = tokens[1];
                    return true;
                }
            }

            return false;
        }

        private static void WriteUInt16LE(byte[] b, int o, ushort v)
        {
            b[o] = (byte)(v & 0xFF);
            b[o + 1] = (byte)((v >> 8) & 0xFF);
        }

        private static ushort ReadUInt16LE(byte[] b, int o)
        {
            return (ushort)(b[o] | (b[o + 1] << 8));
        }

        private static void WriteInt32LE(byte[] b, int o, int v)
        {
            b[o] = (byte)(v & 0xFF);
            b[o + 1] = (byte)((v >> 8) & 0xFF);
            b[o + 2] = (byte)((v >> 16) & 0xFF);
            b[o + 3] = (byte)((v >> 24) & 0xFF);
        }

        private static int ReadInt32LE(byte[] b, int o)
        {
            return b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24);
        }

        private static void WriteUInt32LE(byte[] b, int o, uint v)
        {
            b[o] = (byte)(v & 0xFF);
            b[o + 1] = (byte)((v >> 8) & 0xFF);
            b[o + 2] = (byte)((v >> 16) & 0xFF);
            b[o + 3] = (byte)((v >> 24) & 0xFF);
        }

        private static uint ReadUInt32LE(byte[] b, int o)
        {
            return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
        }

        private static void WriteInt64LE(byte[] b, int o, long v)
        {
            for (int i = 0; i < 8; i++) b[o + i] = (byte)((v >> (i * 8)) & 0xFF);
        }

        private static long ReadInt64LE(byte[] b, int o)
        {
            long v = 0;
            for (int i = 0; i < 8; i++) v |= ((long)b[o + i]) << (i * 8);
            return v;
        }
    }

    internal sealed class BoBoClipboardSnapshot
    {
        internal bool IsImage;
        internal string Text = "";
        internal byte[] PngBytes;
        internal string Digest = "";
    }

    internal sealed class BoBoClipboardLoopGuard
    {
        private readonly object gate = new object();
        private string lastDigest = "";
        private long suppressUntilTicks;

        internal void RecordRemoteApplied(string digest, long nowTicks)
        {
            if (string.IsNullOrEmpty(digest)) return;
            lock (gate)
            {
                lastDigest = digest;
                suppressUntilTicks = nowTicks + (long)(System.Diagnostics.Stopwatch.Frequency * 1.5);
            }
        }

        internal bool ShouldForwardLocal(string digest, long nowTicks)
        {
            if (string.IsNullOrEmpty(digest)) return false;
            lock (gate)
            {
                if (nowTicks < suppressUntilTicks) return false;
                if (string.Equals(lastDigest, digest, StringComparison.Ordinal)) return false;
                lastDigest = digest;
                return true;
            }
        }

        internal void SeedLocal(string digest)
        {
            if (string.IsNullOrEmpty(digest)) return;
            lock (gate) { lastDigest = digest; }
        }
    }

    internal static class BoBoClipboardSyncHelper
    {
        internal const int MaxClipboardTextChars = 262144;       // 256K chars
        internal const int MaxClipboardPngBytes = 1400 * 1024;   // ~1.37 MiB raw -> <1.9 MiB Base64 JSON (fits 2 MiB ControlJson limit)

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetClipboardSequenceNumber();

        internal static uint QueryClipboardSequence()
        {
            try { return GetClipboardSequenceNumber(); }
            catch { return 0u; }
        }

        internal static string ComputeTextDigest(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            byte[] utf8 = Encoding.UTF8.GetBytes("T:" + text);
            return Sha256Hex(utf8);
        }

        internal static string ComputeImageDigest(byte[] pngBytes)
        {
            if (pngBytes == null || pngBytes.Length == 0) return "";
            byte[] buf = new byte[pngBytes.Length + 2];
            buf[0] = (byte)'I';
            buf[1] = (byte)':';
            Buffer.BlockCopy(pngBytes, 0, buf, 2, pngBytes.Length);
            return Sha256Hex(buf);
        }

        internal static byte[] EncodeImageToPng(System.Drawing.Image img)
        {
            if (img == null) return null;
            try
            {
                using (var ms = new MemoryStream())
                {
                    img.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    if (ms.Length > 0 && ms.Length <= MaxClipboardPngBytes) return ms.ToArray();
                }
                // Oversized 4K full-screen capture: gracefully fall back to high-quality JPEG (Q90) so it fits the 2 MiB control frame
                using (var msJpg = new MemoryStream())
                {
                    System.Drawing.Imaging.ImageCodecInfo jpgCodec = null;
                    var codecs = System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders();
                    for (int i = 0; i < codecs.Length; i++)
                    {
                        if (codecs[i].FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid)
                        {
                            jpgCodec = codecs[i];
                            break;
                        }
                    }
                    if (jpgCodec != null)
                    {
                        using (var ep = new System.Drawing.Imaging.EncoderParameters(1))
                        {
                            ep.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
                            img.Save(msJpg, jpgCodec, ep);
                        }
                    }
                    else
                    {
                        img.Save(msJpg, System.Drawing.Imaging.ImageFormat.Jpeg);
                    }
                    if (msJpg.Length > 0 && msJpg.Length <= MaxClipboardPngBytes) return msJpg.ToArray();
                }
                return null;
            }
            catch { return null; }
        }

        internal static System.Drawing.Bitmap DecodePngToBitmap(byte[] pngBytes)
        {
            if (pngBytes == null || pngBytes.Length < 8 || pngBytes.Length > MaxClipboardPngBytes) return null;
            try
            {
                using (var ms = new MemoryStream(pngBytes, false))
                using (var decoded = new System.Drawing.Bitmap(ms))
                {
                    return new System.Drawing.Bitmap(decoded);
                }
            }
            catch { return null; }
        }

        private static string Sha256Hex(byte[] data)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
