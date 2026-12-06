using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace DualRemote
{
    /// <summary>
    /// Native IEEE Wake-on-LAN (102-byte UDP Magic Packet) utility:
    /// - Automatically discovers the host's primary physical Ethernet/Wi-Fi MAC address;
    /// - Validates & normalizes MAC addresses (rejecting all-zero and broadcast MACs);
    /// - Broadcasts Magic Packets to 255.255.255.255:9/7 and every local IPv4 directed subnet broadcast.
    /// </summary>
    internal static class BoBoWakeOnLan
    {
        internal const int MagicPacketBytes = 102; // 6 x 0xFF + 16 x 6B MAC

        private static readonly object macCacheGate = new object();
        private static string cachedLocalMac = "";
        private static long cachedLocalMacUtcTicks;

        internal static string NormalizeMacAddress(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var hex = new StringBuilder(12);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if ((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))
                    hex.Append(char.ToUpperInvariant(c));
                else if (c == ':' || c == '-' || c == '.' || c == ' ')
                    continue;
                else
                    return "";
            }
            if (hex.Length != 12) return "";
            string h = hex.ToString();
            if (h == "000000000000" || h == "FFFFFFFFFFFF") return "";
            return h.Substring(0, 2) + ":" + h.Substring(2, 2) + ":" + h.Substring(4, 2) + ":"
                + h.Substring(6, 2) + ":" + h.Substring(8, 2) + ":" + h.Substring(10, 2);
        }

        internal static byte[] BuildMagicPacket(string macAddress)
        {
            string norm = NormalizeMacAddress(macAddress);
            if (string.IsNullOrEmpty(norm)) return null;
            byte[] mac = new byte[6];
            for (int i = 0; i < 6; i++)
                mac[i] = Convert.ToByte(norm.Substring(i * 3, 2), 16);

            byte[] pkt = new byte[MagicPacketBytes];
            for (int i = 0; i < 6; i++) pkt[i] = 0xFF;
            for (int rep = 0; rep < 16; rep++)
                Buffer.BlockCopy(mac, 0, pkt, 6 + rep * 6, 6);
            return pkt;
        }

        internal static bool TryParseMagicPacket(byte[] packet, out string macAddress)
        {
            macAddress = "";
            if (packet == null || packet.Length < MagicPacketBytes) return false;
            for (int i = 0; i < 6; i++)
            {
                if (packet[i] != 0xFF) return false;
            }
            for (int rep = 1; rep < 16; rep++)
            {
                for (int b = 0; b < 6; b++)
                {
                    if (packet[6 + rep * 6 + b] != packet[6 + b]) return false;
                }
            }
            var sb = new StringBuilder(17);
            for (int b = 0; b < 6; b++)
            {
                if (b > 0) sb.Append(':');
                sb.Append(packet[6 + b].ToString("X2"));
            }
            macAddress = NormalizeMacAddress(sb.ToString());
            return !string.IsNullOrEmpty(macAddress);
        }

        internal static string GetPrimaryLocalMacAddress()
        {
            long nowTicks = DateTime.UtcNow.Ticks;
            lock (macCacheGate)
            {
                if (cachedLocalMacUtcTicks != 0 && (nowTicks - cachedLocalMacUtcTicks) < TimeSpan.FromSeconds(60).Ticks)
                    return cachedLocalMac;
            }
            string computed = QueryPrimaryLocalMacAddressUncached();
            lock (macCacheGate)
            {
                cachedLocalMac = computed ?? "";
                cachedLocalMacUtcTicks = DateTime.UtcNow.Ticks;
                return cachedLocalMac;
            }
        }

        private static string QueryPrimaryLocalMacAddressUncached()
        {
            try
            {
                string fallback = "";
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface nic = nics[i];
                    if (nic == null || nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    string desc = (nic.Description ?? "") + " " + (nic.Name ?? "");
                    if (desc.IndexOf("Virtual", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        desc.IndexOf("Hyper-V", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        desc.IndexOf("Tailscale", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        desc.IndexOf("Loopback", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        desc.IndexOf("TAP-", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        desc.IndexOf("WireGuard", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                    PhysicalAddress pa = nic.GetPhysicalAddress();
                    if (pa == null) continue;
                    byte[] bytes = pa.GetAddressBytes();
                    if (bytes == null || bytes.Length != 6) continue;
                    string mac = NormalizeMacAddress(BitConverter.ToString(bytes));
                    if (string.IsNullOrEmpty(mac)) continue;

                    bool hasIpv4 = false;
                    bool hasGateway = false;
                    try
                    {
                        IPInterfaceProperties props = nic.GetIPProperties();
                        if (props != null)
                        {
                            for (int a = 0; a < props.UnicastAddresses.Count; a++)
                            {
                                IPAddress ip = props.UnicastAddresses[a].Address;
                                if (ip != null && ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
                                {
                                    hasIpv4 = true;
                                    break;
                                }
                            }
                            hasGateway = props.GatewayAddresses != null && props.GatewayAddresses.Count > 0;
                        }
                    }
                    catch { }

                    if (hasIpv4 && hasGateway && nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet)
                        return mac;
                    if (hasIpv4 && string.IsNullOrEmpty(fallback))
                        fallback = mac;
                }
                return fallback;
            }
            catch
            {
                return "";
            }
        }

        internal static Tuple<bool, int, string> SendMagicPacket(string macAddress, string directTargetIp = null, int directTargetPort = 0)
        {
            string normMac = NormalizeMacAddress(macAddress);
            byte[] pkt = BuildMagicPacket(normMac);
            if (pkt == null)
                return Tuple.Create(false, 0, "MAC 地址格式无效，无法发送远程唤醒包。");

            var targets = new List<IPEndPoint>();
            if (!string.IsNullOrWhiteSpace(directTargetIp) && directTargetPort > 0 && directTargetPort <= 65535)
            {
                IPAddress explicitIp;
                if (IPAddress.TryParse(directTargetIp.Trim(), out explicitIp) && explicitIp.AddressFamily == AddressFamily.InterNetwork)
                    targets.Add(new IPEndPoint(explicitIp, directTargetPort));
            }
            else
            {
                targets.Add(new IPEndPoint(IPAddress.Broadcast, 9));
                targets.Add(new IPEndPoint(IPAddress.Broadcast, 7));
                try
                {
                    NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                    for (int i = 0; i < nics.Length; i++)
                    {
                        NetworkInterface nic = nics[i];
                        if (nic == null || nic.OperationalStatus != OperationalStatus.Up) continue;
                        if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                        IPInterfaceProperties props = nic.GetIPProperties();
                        if (props == null) continue;
                        for (int a = 0; a < props.UnicastAddresses.Count; a++)
                        {
                            UnicastIPAddressInformation ua = props.UnicastAddresses[a];
                            if (ua.Address == null || ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                            byte[] ipB = ua.Address.GetAddressBytes();
                            byte[] maskB = ua.IPv4Mask.GetAddressBytes();
                            if (ipB.Length != 4 || maskB.Length != 4) continue;
                            byte[] bcast = new byte[4];
                            for (int k = 0; k < 4; k++) bcast[k] = (byte)(ipB[k] | (~maskB[k] & 0xFF));
                            var ep = new IPEndPoint(new IPAddress(bcast), 9);
                            bool dup = false;
                            for (int t = 0; t < targets.Count; t++)
                            {
                                if (targets[t].Address.Equals(ep.Address) && targets[t].Port == ep.Port) { dup = true; break; }
                            }
                            if (!dup) targets.Add(ep);
                        }
                    }
                }
                catch { }
            }

            int sent = 0;
            string lastErr = "";
            using (var udp = new UdpClient(AddressFamily.InterNetwork))
            {
                udp.EnableBroadcast = true;
                for (int i = 0; i < targets.Count; i++)
                {
                    try
                    {
                        udp.Send(pkt, pkt.Length, targets[i]);
                        sent++;
                    }
                    catch (Exception ex)
                    {
                        lastErr = ex.Message;
                    }
                }
            }
            if (sent <= 0)
                return Tuple.Create(false, 0, "Wake-on-LAN 广播失败：" + lastErr);
            return Tuple.Create(true, sent, "已向 " + normMac + " 发送 " + sent + " 路 Wake-on-LAN 唤醒包（UDP:9/7），等待设备启动上线。");
        }
    }
}
