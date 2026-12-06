using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace DualRemote
{
    internal sealed class BoBoUdpCandidate
    {
        internal const string KindLan = "lan";
        internal const string KindDirectIPv4 = "direct4";
        internal const string KindDirectIPv6 = "ipv6";
        internal const string KindStunSrflx = "srflx";
        internal const string KindTailscale = "tailscale";
        internal const string KindRelay = "relay";
        internal const string KindTsNet = "tsnet";

        internal string Kind = KindDirectIPv4;
        internal string Host = "";
        internal int Port;
        internal int Priority;
        internal bool SymmetricHint;
        internal int PortDelta;

        internal bool TryGetIPEndPoint(out IPEndPoint ep)
        {
            ep = null;
            if (Port <= 0 || Port > 65535 || string.IsNullOrWhiteSpace(Host)) return false;
            IPAddress ip;
            if (!IPAddress.TryParse(Host.Trim().Trim('[', ']'), out ip)) return false;
            ep = new IPEndPoint(ip, Port);
            return true;
        }

        internal static int GetRankForKind(string kind)
        {
            if (string.Equals(kind, KindLan, StringComparison.OrdinalIgnoreCase)) return 60;
            if (string.Equals(kind, KindDirectIPv6, StringComparison.OrdinalIgnoreCase)) return 50;
            if (string.Equals(kind, KindDirectIPv4, StringComparison.OrdinalIgnoreCase)) return 45;
            if (string.Equals(kind, KindStunSrflx, StringComparison.OrdinalIgnoreCase)) return 40;
            if (string.Equals(kind, KindTailscale, StringComparison.OrdinalIgnoreCase)) return 30;
            if (string.Equals(kind, KindRelay, StringComparison.OrdinalIgnoreCase)) return 20;
            if (string.Equals(kind, KindTsNet, StringComparison.OrdinalIgnoreCase)) return 10;
            return 0;
        }

        internal static string FormatDisplayLabel(string kind)
        {
            if (string.Equals(kind, KindLan, StringComparison.OrdinalIgnoreCase)) return "局域网 UDP";
            if (string.Equals(kind, KindDirectIPv6, StringComparison.OrdinalIgnoreCase)) return "直连 IPv6";
            if (string.Equals(kind, KindDirectIPv4, StringComparison.OrdinalIgnoreCase)) return "直连 IPv4";
            if (string.Equals(kind, KindStunSrflx, StringComparison.OrdinalIgnoreCase)) return "STUN 打洞直连";
            if (string.Equals(kind, KindTailscale, StringComparison.OrdinalIgnoreCase)) return "Tailscale UDP";
            if (string.Equals(kind, KindRelay, StringComparison.OrdinalIgnoreCase)) return "VPS UDP 中转";
            if (string.Equals(kind, KindTsNet, StringComparison.OrdinalIgnoreCase)) return "内置跨网 UDP";
            return "UDP";
        }
    }

    internal static class BoBoNatTraversal
    {
        private const uint StunMagicCookie = 0x2112A442u;
        private const ushort StunBindingRequest = 0x0001;
        private const ushort StunBindingResponse = 0x0101;
        private const ushort AttrMappedAddress = 0x0001;
        private const ushort AttrXorMappedAddress = 0x0020;

        internal static bool IsCgnatIPv4(IPAddress ip)
        {
            if (ip == null) return false;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] b = ip.GetAddressBytes();
            return b.Length == 4 && b[0] == 100 && b[1] >= 64 && b[1] <= 127;
        }

        internal static bool IsOnAnyLocalPhysicalNicSubnet(IPAddress ip)
        {
            if (ip == null) return false;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] target = ip.GetAddressBytes();
            if (target.Length != 4) return false;
            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface nic = nics[i];
                    if (!BoBoProtocol.IsLanInterface(nic)) continue;
                    IPInterfaceProperties props = nic.GetIPProperties();
                    if (props == null || props.UnicastAddresses == null) continue;
                    foreach (UnicastIPAddressInformation uni in props.UnicastAddresses)
                    {
                        if (uni == null || uni.Address == null || uni.Address.AddressFamily != AddressFamily.InterNetwork || uni.IPv4Mask == null)
                            continue;
                        byte[] addrB = uni.Address.GetAddressBytes();
                        byte[] maskB = uni.IPv4Mask.GetAddressBytes();
                        if (addrB.Length != 4 || maskB.Length != 4) continue;
                        if ((target[0] & maskB[0]) == (addrB[0] & maskB[0]) &&
                            (target[1] & maskB[1]) == (addrB[1] & maskB[1]) &&
                            (target[2] & maskB[2]) == (addrB[2] & maskB[2]) &&
                            (target[3] & maskB[3]) == (addrB[3] & maskB[3]))
                        {
                            return true;
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        internal static bool IsTailnetIp(IPAddress ip)
        {
            if (ip == null) return false;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                return IsCgnatIPv4(ip);
            }
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                byte[] b = ip.GetAddressBytes();
                // Tailscale ULA fd7a:115c:a1e0::/48
                return b[0] == 0xfd && b[1] == 0x7a && b[2] == 0x11 && b[3] == 0x5c && b[4] == 0xa1 && b[5] == 0xe0;
            }
            return false;
        }

        internal static bool IsPrivateLanIPv4(IPAddress ip)
        {
            if (ip == null) return false;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] b = ip.GetAddressBytes();
            if (b[0] == 10) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            return false;
        }

        internal static bool IsUsableGlobalIPv6(IPAddress ip)
        {
            if (ip == null || ip.AddressFamily != AddressFamily.InterNetworkV6) return false;
            if (ip.IsIPv4MappedToIPv6 || IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6Multicast || ip.IsIPv6SiteLocal || ip.IsIPv6Teredo)
                return false;
            byte[] b = ip.GetAddressBytes();
            // Require 2000::/3 Global Unicast, exclude 2001:db8::/32 doc & 2002::/16 6to4/relay noise if needed
            if ((b[0] & 0xE0) != 0x20) return false;
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0d && b[3] == 0xb8) return false;
            return true;
        }

        internal static bool IsAllowedRemoteCandidateIp(IPAddress ip)
        {
            if (ip == null) return false;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (IPAddress.IsLoopback(ip) || BoBoEmbeddedTailnet.Default.IsKnownTailnetVirtualIp(ip)) return false;

            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                byte[] b = ip.GetAddressBytes();
                if (b[0] == 0) return false;                  // 0.0.0.0/8
                if (b[0] == 169 && b[1] == 254) return false; // Link-local APIPA
                if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) return false; // Proxy Fake-IP (RFC 2544 / Clash)
                if (b[0] >= 224) return false;                // Multicast / reserved
                return true;
            }
            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.IPv6None) || ip.IsIPv6LinkLocal || ip.IsIPv6Multicast || ip.IsIPv6SiteLocal || ip.IsIPv6Teredo)
                    return false;
                byte[] b = ip.GetAddressBytes();
                // Reject ULA fc00::/7 & doc 2001:db8::/32
                if ((b[0] & 0xFE) == 0xFC) return false;
                if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0d && b[3] == 0xb8) return false;
                return (b[0] & 0xE0) == 0x20;
            }
            return false;
        }

        internal static Socket CreateDualStackUdpSocket(int port)
        {
            Socket sock;
            try
            {
                sock = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp);
                sock.DualMode = true;
                sock.Bind(new IPEndPoint(IPAddress.IPv6Any, port));
            }
            catch
            {
                sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                sock.Bind(new IPEndPoint(IPAddress.Any, port));
            }
            ConfigureLowLatencyUdpSocket(sock);
            return sock;
        }

        internal static void ConfigureLowLatencyUdpSocket(Socket sock)
        {
            BoBoUdpSocketUtil.ConfigureLowLatencySocket(sock, 8 * 1024 * 1024, 8 * 1024 * 1024);
        }

        internal static int SendDualStack(Socket sock, byte[] data, int length, IPEndPoint target)
        {
            if (sock == null || data == null || length <= 0 || target == null) return 0;
            IPEndPoint dest = target;
            if (sock.AddressFamily == AddressFamily.InterNetworkV6 && target.AddressFamily == AddressFamily.InterNetwork)
            {
                dest = new IPEndPoint(target.Address.MapToIPv6(), target.Port);
            }
            return sock.SendTo(data, 0, length, SocketFlags.None, dest);
        }

        internal static IPEndPoint NormalizeRemoteEndPoint(EndPoint ep)
        {
            var ipep = ep as IPEndPoint;
            if (ipep == null) return null;
            IPAddress addr = ipep.Address;
            if (addr != null && addr.IsIPv4MappedToIPv6)
            {
                return new IPEndPoint(addr.MapToIPv4(), ipep.Port);
            }
            return ipep;
        }

        internal static IPAddress TryGetKernelRoutedLocalAddress(AddressFamily family)
        {
            Socket probe = null;
            try
            {
                probe = new Socket(family, SocketType.Dgram, ProtocolType.Udp);
                // Connect on a UDP socket performs a pure kernel routing table lookup without transmitting any packet.
                IPAddress remoteProbeIp = (family == AddressFamily.InterNetworkV6)
                    ? IPAddress.Parse("2400:3200::1")
                    : IPAddress.Parse("223.5.5.5");
                probe.Connect(new IPEndPoint(remoteProbeIp, 53));
                var localEp = probe.LocalEndPoint as IPEndPoint;
                if (localEp == null || localEp.Address == null) return null;
                IPAddress addr = localEp.Address;
                if (addr.IsIPv4MappedToIPv6) addr = addr.MapToIPv4();
                if (family == AddressFamily.InterNetworkV6)
                {
                    if (!IsUsableGlobalIPv6(addr)) return null;
                    string s = addr.ToString();
                    int pct = s.IndexOf('%');
                    if (pct > 0)
                    {
                        IPAddress clean;
                        if (IPAddress.TryParse(s.Substring(0, pct), out clean)) return clean;
                    }
                    return addr;
                }
                return (IsPrivateLanIPv4(addr) ||
                    (IsCgnatIPv4(addr) && !BoBoEmbeddedTailnet.Default.IsKnownTailnetVirtualIp(addr))) ? addr : null;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (probe != null) { try { probe.Close(); } catch { } }
            }
        }

        private static bool IsPreferredUnicastAddress(UnicastIPAddressInformation uni)
        {
            if (uni == null) return true;
            try
            {
                return uni.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred;
            }
            catch
            {
                return true;
            }
        }

        internal static List<string> GetLocalGlobalIpv6Addresses()
        {
            var result = new List<string>(4);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            IPAddress routedV6 = TryGetKernelRoutedLocalAddress(AddressFamily.InterNetworkV6);
            if (routedV6 != null)
            {
                string s = routedV6.ToString();
                if (seen.Add(s)) result.Add(s);
            }
            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length && result.Count < 4; i++)
                {
                    NetworkInterface nic = nics[i];
                    if (nic == null || nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback || nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    IPInterfaceProperties props = null;
                    try { props = nic.GetIPProperties(); } catch { continue; }
                    if (props == null || props.UnicastAddresses == null) continue;
                    foreach (UnicastIPAddressInformation uni in props.UnicastAddresses)
                    {
                        if (!IsPreferredUnicastAddress(uni)) continue;
                        IPAddress addr = uni != null ? uni.Address : null;
                        if (addr == null) continue;
                        if (addr.IsIPv4MappedToIPv6) addr = addr.MapToIPv4();
                        if (!IsUsableGlobalIPv6(addr)) continue;
                        string str = addr.ToString();
                        int pct = str.IndexOf('%');
                        if (pct > 0) str = str.Substring(0, pct);
                        if (seen.Add(str))
                        {
                            result.Add(str);
                            if (result.Count >= 4) break;
                        }
                    }
                }
            }
            catch { }
            return result;
        }

        internal static List<BoBoUdpCandidate> GatherLocalCandidates(int mediaPort, IPEndPoint stunMapped)
        {
            IList<IPEndPoint> list = stunMapped != null ? new IPEndPoint[] { stunMapped } : null;
            return GatherLocalCandidates(mediaPort, list, false, 0);
        }

        internal static List<BoBoUdpCandidate> GatherLocalCandidates(
            int mediaPort,
            IList<IPEndPoint> stunMappedEndpoints,
            bool symmetricIPv4Hint)
        {
            return GatherLocalCandidates(mediaPort, stunMappedEndpoints, symmetricIPv4Hint, 0);
        }

        internal static List<BoBoUdpCandidate> GatherLocalCandidates(
            int mediaPort,
            IList<IPEndPoint> stunMappedEndpoints,
            bool symmetricIPv4Hint,
            int portDelta)
        {
            var list = new List<BoBoUdpCandidate>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Add STUN-verified external/mapped IPv6 FIRST so exact outbound socket tuple matches host/client firewalls.
            var ipv4Stun = new List<IPEndPoint>();
            if (stunMappedEndpoints != null)
            {
                for (int i = 0; i < stunMappedEndpoints.Count; i++)
                {
                    IPEndPoint ep = stunMappedEndpoints[i];
                    if (ep == null || ep.Port <= 0 || ep.Port > 65535 || !IsAllowedRemoteCandidateIp(ep.Address)) continue;
                    IPAddress mappedIp = ep.Address.IsIPv4MappedToIPv6 ? ep.Address.MapToIPv4() : ep.Address;
                    if (mappedIp.AddressFamily == AddressFamily.InterNetworkV6)
                    {
                        string key6 = mappedIp.ToString() + ":" + ep.Port.ToString(CultureInfo.InvariantCulture);
                        if (seen.Add(key6))
                        {
                            list.Add(new BoBoUdpCandidate
                            {
                                Kind = (ep.Port == mediaPort) ? BoBoUdpCandidate.KindDirectIPv6 : BoBoUdpCandidate.KindStunSrflx,
                                Host = mappedIp.ToString(),
                                Port = ep.Port,
                                Priority = (ep.Port == mediaPort) ? 118 : 116
                            });
                        }
                    }
                    else
                    {
                        ipv4Stun.Add(new IPEndPoint(mappedIp, ep.Port));
                    }
                }
            }

            if (mediaPort > 0 && mediaPort <= 65535)
            {
                // 2. Kernel-routed default Global IPv6 and default LAN IPv4 (exact OS outbound interface selection).
                IPAddress routedV6 = TryGetKernelRoutedLocalAddress(AddressFamily.InterNetworkV6);
                if (routedV6 != null)
                {
                    string key = routedV6.ToString() + ":" + mediaPort.ToString(CultureInfo.InvariantCulture);
                    if (seen.Add(key))
                    {
                        list.Add(new BoBoUdpCandidate
                        {
                            Kind = BoBoUdpCandidate.KindDirectIPv6,
                            Host = routedV6.ToString(),
                            Port = mediaPort,
                            Priority = 115
                        });
                    }
                }

                IPAddress routedLan4 = TryGetKernelRoutedLocalAddress(AddressFamily.InterNetwork);
                if (routedLan4 != null)
                {
                    string key = routedLan4.ToString() + ":" + mediaPort.ToString(CultureInfo.InvariantCulture);
                    if (seen.Add(key))
                    {
                        list.Add(new BoBoUdpCandidate
                        {
                            Kind = BoBoUdpCandidate.KindLan,
                            Host = routedLan4.ToString(),
                            Port = mediaPort,
                            Priority = 125
                        });
                    }
                }
            }

            // 3. IPv4 STUN Server-Reflexive endpoints (carry Symmetric NAT hint when observed).
            for (int i = 0; i < ipv4Stun.Count; i++)
            {
                IPEndPoint ep4 = ipv4Stun[i];
                string key4 = ep4.Address.ToString() + ":" + ep4.Port.ToString(CultureInfo.InvariantCulture);
                if (seen.Add(key4))
                {
                    list.Add(new BoBoUdpCandidate
                    {
                        Kind = BoBoUdpCandidate.KindStunSrflx,
                        Host = ep4.Address.ToString(),
                        Port = ep4.Port,
                        Priority = Math.Max(90, 102 - i),
                        SymmetricHint = symmetricIPv4Hint,
                        PortDelta = symmetricIPv4Hint ? portDelta : 0
                    });
                }
            }

            if (mediaPort <= 0 || mediaPort > 65535) return list;

            var ipv6List = new List<string>();
            var lanList = new List<string>();
            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface nic = nics[i];
                    if (nic == null || nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback || nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    bool isVirtual = BoBoProtocol.IsVirtualOrTunnelNic(nic);
                    if (isVirtual) continue;

                    IPInterfaceProperties props = null;
                    try { props = nic.GetIPProperties(); } catch { continue; }
                    if (props == null || props.UnicastAddresses == null) continue;
                    foreach (UnicastIPAddressInformation uni in props.UnicastAddresses)
                    {
                        if (!IsPreferredUnicastAddress(uni)) continue;
                        IPAddress addr = uni != null ? uni.Address : null;
                        if (addr == null) continue;
                        if (addr.IsIPv4MappedToIPv6) addr = addr.MapToIPv4();
                        if (IsUsableGlobalIPv6(addr))
                        {
                            string s = addr.ToString();
                            int pctIdx = s.IndexOf('%');
                            if (pctIdx > 0) s = s.Substring(0, pctIdx);
                            if (ipv6List.Count < 4) ipv6List.Add(s);
                        }
                        else if ((IsPrivateLanIPv4(addr) ||
                            (IsCgnatIPv4(addr) && !BoBoEmbeddedTailnet.Default.IsKnownTailnetVirtualIp(addr))) && lanList.Count < 4)
                        {
                            lanList.Add(addr.ToString());
                        }
                    }
                }
            }
            catch { }

            for (int i = 0; i < ipv6List.Count; i++)
            {
                string key = ipv6List[i] + ":" + mediaPort.ToString(CultureInfo.InvariantCulture);
                if (seen.Add(key))
                {
                    list.Add(new BoBoUdpCandidate
                    {
                        Kind = BoBoUdpCandidate.KindDirectIPv6,
                        Host = ipv6List[i],
                        Port = mediaPort,
                        Priority = 110 - i
                    });
                }
            }
            for (int i = 0; i < lanList.Count; i++)
            {
                string key = lanList[i] + ":" + mediaPort.ToString(CultureInfo.InvariantCulture);
                if (seen.Add(key))
                {
                    list.Add(new BoBoUdpCandidate
                    {
                        Kind = BoBoUdpCandidate.KindLan,
                        Host = lanList[i],
                        Port = mediaPort,
                        Priority = 120 - i
                    });
                }
            }

            return list;
        }

        private static readonly int[] SymNeighborhoodDeltas = new int[]
        {
            1, -1, 2, -2, 3, -3, 4, -4, 5, 6, 7, 8, -5, -6, 10, 12
        };

        /// <summary>主被控共用的对称 NAT 候选与端口步长预测生成器，避免双端展开规则分叉。</summary>
        internal static List<BoBoUdpCandidate> ExpandCandidatesWithPortPrediction(IList<BoBoUdpCandidate> candidates, int maxTotal)
        {
            var result = new List<BoBoUdpCandidate>();
            if (candidates == null || candidates.Count == 0 || maxTotal <= 0) return result;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // First pass: exact candidates in priority/rank order
            for (int i = 0; i < candidates.Count && result.Count < maxTotal; i++)
            {
                BoBoUdpCandidate c = candidates[i];
                IPEndPoint ep;
                if (c == null || !c.TryGetIPEndPoint(out ep)) continue;
                IPAddress normAddr = ep.Address.IsIPv4MappedToIPv6 ? ep.Address.MapToIPv4() : ep.Address;
                string host = normAddr.ToString();
                string key = host + ":" + ep.Port.ToString(CultureInfo.InvariantCulture);
                if (seen.Add(key))
                {
                    result.Add(new BoBoUdpCandidate
                    {
                        Kind = c.Kind,
                        Host = host,
                        Port = ep.Port,
                        Priority = c.Priority,
                        SymmetricHint = c.SymmetricHint,
                        PortDelta = c.PortDelta
                    });
                }
            }

            // Second pass: observed PortDelta strides then neighborhood deltas for symmetric IPv4 NAT
            for (int i = 0; i < candidates.Count && result.Count < maxTotal; i++)
            {
                BoBoUdpCandidate c = candidates[i];
                IPEndPoint ep;
                if (c == null || (!c.SymmetricHint && c.PortDelta == 0) || !c.TryGetIPEndPoint(out ep)) continue;
                IPAddress addr = ep.Address.IsIPv4MappedToIPv6 ? ep.Address.MapToIPv4() : ep.Address;
                if (addr.AddressFamily != AddressFamily.InterNetwork) continue;
                string host = addr.ToString();

                if (c.PortDelta != 0 && Math.Abs(c.PortDelta) <= 64)
                {
                    for (int k = 1; k <= 4 && result.Count < maxTotal; k++)
                    {
                        int sp = ep.Port + k * c.PortDelta;
                        if (sp < 1024 || sp > 65535) continue;
                        string key = host + ":" + sp.ToString(CultureInfo.InvariantCulture);
                        if (seen.Add(key))
                        {
                            result.Add(new BoBoUdpCandidate
                            {
                                Kind = c.Kind,
                                Host = host,
                                Port = sp,
                                Priority = Math.Max(1, c.Priority - k)
                            });
                        }
                    }
                }

                for (int d = 0; d < SymNeighborhoodDeltas.Length && result.Count < maxTotal; d++)
                {
                    int np = ep.Port + SymNeighborhoodDeltas[d];
                    if (np < 1024 || np > 65535) continue;
                    string key = host + ":" + np.ToString(CultureInfo.InvariantCulture);
                    if (seen.Add(key))
                    {
                        result.Add(new BoBoUdpCandidate
                        {
                            Kind = c.Kind,
                            Host = host,
                            Port = np,
                            Priority = Math.Max(1, c.Priority - 5 - d)
                        });
                    }
                }
            }

            return result;
        }

        internal static List<IPEndPoint> ExpandPunchEndpoints(IList<BoBoUdpCandidate> candidates, int maxTotal)
        {
            List<BoBoUdpCandidate> expanded = ExpandCandidatesWithPortPrediction(candidates, maxTotal);
            var result = new List<IPEndPoint>(expanded.Count);
            for (int i = 0; i < expanded.Count; i++)
            {
                IPEndPoint ep;
                if (expanded[i].TryGetIPEndPoint(out ep)) result.Add(ep);
            }
            return result;
        }

        internal static List<object> ToProtocolObjects(IList<BoBoUdpCandidate> candidates)
        {
            var items = new List<object>();
            if (candidates == null) return items;
            int cap = Math.Min(12, candidates.Count);
            for (int i = 0; i < cap; i++)
            {
                BoBoUdpCandidate c = candidates[i];
                if (c == null || string.IsNullOrWhiteSpace(c.Host) || c.Port <= 0 || c.Port > 65535) continue;
                var obj = new Dictionary<string, object>
                {
                    { "kind", c.Kind ?? BoBoUdpCandidate.KindDirectIPv4 },
                    { "host", c.Host.Trim() },
                    { "port", c.Port },
                    { "priority", c.Priority }
                };
                if (c.SymmetricHint) obj["sym"] = true;
                if (c.PortDelta != 0) obj["delta"] = c.PortDelta;
                items.Add(obj);
            }
            return items;
        }

        internal static List<BoBoUdpCandidate> ParseCandidatesFromMessage(Dictionary<string, object> msg)
        {
            return ParseCandidatesFromKey(msg, "candidates");
        }

        internal static List<BoBoUdpCandidate> ParseCandidatesFromKey(Dictionary<string, object> msg, string keyName)
        {
            var result = new List<BoBoUdpCandidate>();
            if (msg == null || string.IsNullOrEmpty(keyName) || !msg.ContainsKey(keyName)) return result;
            object rawObj = msg[keyName];
            var list = rawObj as System.Collections.IEnumerable;
            if (list == null) return result;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (object item in list)
            {
                var d = item as Dictionary<string, object>;
                if (d == null)
                {
                    var idict = item as IDictionary<string, object>;
                    if (idict != null) d = new Dictionary<string, object>(idict);
                }
                if (d == null) continue;
                string kind = BoBoProtocol.GetStr(d, "kind", BoBoUdpCandidate.KindDirectIPv4);
                string host = BoBoProtocol.GetStr(d, "host", "").Trim().Trim('[', ']');
                int port = BoBoProtocol.GetInt(d, "port", 0);
                int prio = BoBoProtocol.GetInt(d, "priority", 50);
                bool symHint = BoBoProtocol.GetBool(d, "sym", false);
                int portDelta = BoBoProtocol.GetInt(d, "delta", 0);
                if (port <= 0 || port > 65535 || string.IsNullOrEmpty(host)) continue;

                IPAddress ip;
                if (!IPAddress.TryParse(host, out ip)) continue;
                if (!IsAllowedRemoteCandidateIp(ip)) continue;
                if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();

                string normHost = ip.ToString();
                string key = normHost + ":" + port.ToString(CultureInfo.InvariantCulture);
                if (!seen.Add(key)) continue;
                result.Add(new BoBoUdpCandidate
                {
                    Kind = kind,
                    Host = normHost,
                    Port = port,
                    Priority = prio,
                    SymmetricHint = symHint,
                    PortDelta = Math.Max(-64, Math.Min(64, portDelta))
                });
                if (result.Count >= 12) break;
            }
            return result;
        }

        internal static List<Tuple<string, int>> BuildDefaultStunServers(string customHost, int customPort)
        {
            var servers = new List<Tuple<string, int>>();
            if (!string.IsNullOrWhiteSpace(customHost) && customPort > 0 && customPort <= 65535)
            {
                servers.Add(Tuple.Create(customHost.Trim(), customPort));
            }
            servers.Add(Tuple.Create("stun.miwifi.com", 3478));
            servers.Add(Tuple.Create("stun.chat.bilibili.com", 3478));
            servers.Add(Tuple.Create("stun.qq.com", 3478));
            servers.Add(Tuple.Create("stun.cloudflare.com", 3478));
            servers.Add(Tuple.Create("stun.syncthing.net", 3478));
            return servers;
        }

        internal sealed class StunDualProbeResult
        {
            internal IPEndPoint PrimaryIPv4;
            internal IPEndPoint SecondaryIPv4;
            internal IPEndPoint MappedIPv6;

            internal bool IsSymmetricIPv4
            {
                get
                {
                    return PrimaryIPv4 != null && SecondaryIPv4 != null && PrimaryIPv4.Port != SecondaryIPv4.Port;
                }
            }

            internal int ObservedPortDelta
            {
                get
                {
                    if (PrimaryIPv4 != null && SecondaryIPv4 != null && PrimaryIPv4.Address.Equals(SecondaryIPv4.Address))
                    {
                        int d = SecondaryIPv4.Port - PrimaryIPv4.Port;
                        if (d != 0 && Math.Abs(d) <= 64) return d;
                    }
                    return 0;
                }
            }

            internal List<IPEndPoint> AllEndpoints()
            {
                var list = new List<IPEndPoint>(3);
                if (MappedIPv6 != null) list.Add(MappedIPv6);
                if (PrimaryIPv4 != null) list.Add(PrimaryIPv4);
                if (SecondaryIPv4 != null &&
                    (PrimaryIPv4 == null || !SecondaryIPv4.Equals(PrimaryIPv4)))
                {
                    list.Add(SecondaryIPv4);
                }
                return list;
            }
        }

        internal static byte[] BuildStunBindingRequest(byte[] txId12)
        {
            byte[] req = new byte[20];
            req[0] = (byte)(StunBindingRequest >> 8);
            req[1] = (byte)(StunBindingRequest & 0xFF);
            req[2] = 0;
            req[3] = 0;
            req[4] = (byte)(StunMagicCookie >> 24);
            req[5] = (byte)((StunMagicCookie >> 16) & 0xFF);
            req[6] = (byte)((StunMagicCookie >> 8) & 0xFF);
            req[7] = (byte)(StunMagicCookie & 0xFF);
            if (txId12 != null && txId12.Length >= 12)
            {
                Buffer.BlockCopy(txId12, 0, req, 8, 12);
            }
            return req;
        }

        internal static bool IsPossibleStunResponse(byte[] data, int len)
        {
            if (data == null || len < 20 || len > 512) return false;
            return data[0] == 0x01 && data[1] == 0x01 &&
                   data[4] == 0x21 && data[5] == 0x12 && data[6] == 0xA4 && data[7] == 0x42;
        }

        internal static bool TryParseStunBindingResponse(
            byte[] data,
            int len,
            byte[] expectedTxId12,
            out byte[] txIdOut,
            out IPEndPoint mappedEp)
        {
            txIdOut = null;
            mappedEp = null;
            if (!IsPossibleStunResponse(data, len)) return false;

            int msgLen = (data[2] << 8) | data[3];
            if (20 + msgLen > len) return false;

            if (expectedTxId12 != null)
            {
                if (expectedTxId12.Length < 12) return false;
                for (int i = 0; i < 12; i++)
                {
                    if (data[8 + i] != expectedTxId12[i]) return false;
                }
            }

            txIdOut = new byte[12];
            Buffer.BlockCopy(data, 8, txIdOut, 0, 12);

            IPEndPoint xorEp = null;
            IPEndPoint plainEp = null;
            int offset = 20;
            int end = 20 + msgLen;
            while (offset + 4 <= end)
            {
                int attrType = (data[offset] << 8) | data[offset + 1];
                int attrLen = (data[offset + 2] << 8) | data[offset + 3];
                offset += 4;
                if (attrLen < 0 || offset + attrLen > end) break;

                if (attrType == AttrXorMappedAddress && attrLen >= 8)
                {
                    byte family = data[offset + 1];
                    int port = ((data[offset + 2] << 8) | data[offset + 3]) ^ (int)(StunMagicCookie >> 16);
                    if (family == 0x01 && attrLen >= 8 && port > 0 && port <= 65535)
                    {
                        byte[] ipBytes = new byte[4];
                        for (int i = 0; i < 4; i++) ipBytes[i] = (byte)(data[offset + 4 + i] ^ data[4 + i]);
                        xorEp = new IPEndPoint(new IPAddress(ipBytes), port);
                    }
                    else if (family == 0x02 && attrLen >= 20 && port > 0 && port <= 65535)
                    {
                        byte[] ipBytes = new byte[16];
                        for (int i = 0; i < 16; i++) ipBytes[i] = (byte)(data[offset + 4 + i] ^ data[4 + i]);
                        xorEp = new IPEndPoint(new IPAddress(ipBytes), port);
                    }
                }
                else if (attrType == AttrMappedAddress && attrLen >= 8)
                {
                    byte family = data[offset + 1];
                    int port = (data[offset + 2] << 8) | data[offset + 3];
                    if (family == 0x01 && attrLen >= 8 && port > 0 && port <= 65535)
                    {
                        byte[] ipBytes = new byte[4];
                        Buffer.BlockCopy(data, offset + 4, ipBytes, 0, 4);
                        plainEp = new IPEndPoint(new IPAddress(ipBytes), port);
                    }
                    else if (family == 0x02 && attrLen >= 20 && port > 0 && port <= 65535)
                    {
                        byte[] ipBytes = new byte[16];
                        Buffer.BlockCopy(data, offset + 4, ipBytes, 0, 16);
                        plainEp = new IPEndPoint(new IPAddress(ipBytes), port);
                    }
                }

                int padded = (attrLen + 3) & ~3;
                offset += padded;
            }

            mappedEp = xorEp ?? plainEp;
            return mappedEp != null;
        }

        internal sealed class StunProbeSession
        {
            private readonly ConcurrentDictionary<string, TaskCompletionSource<IPEndPoint>> pending =
                new ConcurrentDictionary<string, TaskCompletionSource<IPEndPoint>>(StringComparer.Ordinal);
            private readonly object rngGate = new object();
            private readonly RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider();

            internal bool TryHandlePacket(byte[] data, int len)
            {
                if (!IsPossibleStunResponse(data, len)) return false;
                byte[] txId;
                IPEndPoint mapped;
                if (!TryParseStunBindingResponse(data, len, null, out txId, out mapped) || txId == null)
                    return false;
                string key = Convert.ToBase64String(txId);
                TaskCompletionSource<IPEndPoint> tcs;
                if (pending.TryRemove(key, out tcs))
                {
                    tcs.TrySetResult(mapped);
                    return true;
                }
                return false;
            }

            internal async Task<IPEndPoint> ProbeServerAsync(
                Socket sock,
                string host,
                int port,
                int timeoutMs,
                CancellationToken ct)
            {
                if (sock == null || string.IsNullOrWhiteSpace(host) || port <= 0 || port > 65535)
                    return null;
                try
                {
                    IPAddress[] addrs = null;
                    IPAddress parsed;
                    if (IPAddress.TryParse(host.Trim().Trim('[', ']'), out parsed))
                    {
                        addrs = new IPAddress[] { parsed };
                    }
                    else
                    {
                        Task<IPAddress[]> dnsTask = Dns.GetHostAddressesAsync(host.Trim());
                        Task done = await Task.WhenAny(dnsTask, Task.Delay(Math.Min(600, timeoutMs), ct)).ConfigureAwait(false);
                        if (done != dnsTask) return null;
                        addrs = await dnsTask.ConfigureAwait(false);
                    }
                    if (addrs == null || addrs.Length == 0) return null;

                    IPAddress chosen = null;
                    for (int i = 0; i < addrs.Length; i++)
                    {
                        if (addrs[i].AddressFamily == AddressFamily.InterNetwork)
                        {
                            chosen = addrs[i];
                            break;
                        }
                    }
                    if (chosen == null && sock.AddressFamily == AddressFamily.InterNetworkV6)
                        chosen = addrs[0];
                    if (chosen == null) return null;

                    byte[] txId = new byte[12];
                    lock (rngGate) { rng.GetBytes(txId); }
                    string key = Convert.ToBase64String(txId);
                    var tcs = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
                    pending[key] = tcs;

                    byte[] pkt = BuildStunBindingRequest(txId);
                    var ep = new IPEndPoint(chosen, port);
                    SendDualStack(sock, pkt, pkt.Length, ep);

                    using (ct.Register(delegate { tcs.TrySetCanceled(); }))
                    {
                        Task timeoutTask = Task.Delay(Math.Max(150, timeoutMs), ct);
                        Task finished = await Task.WhenAny(tcs.Task, timeoutTask).ConfigureAwait(false);
                        if (finished == tcs.Task && !tcs.Task.IsFaulted && !tcs.Task.IsCanceled)
                        {
                            return await tcs.Task.ConfigureAwait(false);
                        }
                    }
                    TaskCompletionSource<IPEndPoint> removedTcs;
                    pending.TryRemove(key, out removedTcs);
                    return null;
                }
                catch
                {
                    return null;
                }
            }

            private async Task<IPEndPoint> ProbeResolvedEndPointAsync(
                Socket sock,
                IPEndPoint ep,
                int timeoutMs,
                CancellationToken ct)
            {
                if (sock == null || ep == null || ep.Port <= 0 || ep.Port > 65535) return null;
                byte[] txId = new byte[12];
                lock (rngGate) { rng.GetBytes(txId); }
                string key = Convert.ToBase64String(txId);
                var tcs = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
                pending[key] = tcs;
                try
                {
                    byte[] pkt = BuildStunBindingRequest(txId);
                    SendDualStack(sock, pkt, pkt.Length, ep);
                    using (ct.Register(delegate { tcs.TrySetCanceled(); }))
                    {
                        Task timeoutTask = Task.Delay(Math.Max(150, timeoutMs), ct);
                        Task finished = await Task.WhenAny(tcs.Task, timeoutTask).ConfigureAwait(false);
                        if (finished == tcs.Task && !tcs.Task.IsFaulted && !tcs.Task.IsCanceled)
                        {
                            return await tcs.Task.ConfigureAwait(false);
                        }
                    }
                    return null;
                }
                catch
                {
                    return null;
                }
                finally
                {
                    TaskCompletionSource<IPEndPoint> removedTcs;
                    pending.TryRemove(key, out removedTcs);
                }
            }

            private async Task ProbeHostTargetsAsync(
                Socket sock,
                string host,
                int port,
                bool canProbeV6,
                int timeoutMs,
                StunDualProbeResult result,
                object resultGate,
                CancellationToken ct)
            {
                if (sock == null || string.IsNullOrWhiteSpace(host) || port <= 0 || port > 65535) return;
                IPAddress[] addrs = null;
                try
                {
                    IPAddress parsed;
                    if (IPAddress.TryParse(host.Trim().Trim('[', ']'), out parsed))
                    {
                        addrs = new IPAddress[] { parsed };
                    }
                    else
                    {
                        Task<IPAddress[]> dnsTask = Dns.GetHostAddressesAsync(host.Trim());
                        Task done = await Task.WhenAny(dnsTask, Task.Delay(Math.Min(550, timeoutMs), ct)).ConfigureAwait(false);
                        if (done != dnsTask) return;
                        addrs = await dnsTask.ConfigureAwait(false);
                    }
                }
                catch { return; }
                if (addrs == null || addrs.Length == 0 || ct.IsCancellationRequested) return;

                IPAddress addr4 = null;
                IPAddress addr6 = null;
                for (int i = 0; i < addrs.Length; i++)
                {
                    if (addrs[i].AddressFamily == AddressFamily.InterNetwork && addr4 == null) addr4 = addrs[i];
                    else if (canProbeV6 && addrs[i].AddressFamily == AddressFamily.InterNetworkV6 && addr6 == null) addr6 = addrs[i];
                }

                var subTasks = new List<Task>(2);
                if (addr4 != null)
                {
                    IPAddress cap4 = addr4;
                    subTasks.Add(Task.Run(async delegate
                    {
                        IPEndPoint mapped = await ProbeResolvedEndPointAsync(sock, new IPEndPoint(cap4, port), timeoutMs, ct).ConfigureAwait(false);
                        if (mapped != null && IsAllowedRemoteCandidateIp(mapped.Address))
                        {
                            IPAddress norm = mapped.Address.IsIPv4MappedToIPv6 ? mapped.Address.MapToIPv4() : mapped.Address;
                            var cleanEp = new IPEndPoint(norm, mapped.Port);
                            lock (resultGate)
                            {
                                if (norm.AddressFamily == AddressFamily.InterNetwork)
                                {
                                    if (result.PrimaryIPv4 == null) result.PrimaryIPv4 = cleanEp;
                                    else if (result.SecondaryIPv4 == null && !cleanEp.Equals(result.PrimaryIPv4))
                                        result.SecondaryIPv4 = cleanEp;
                                }
                                else if (result.MappedIPv6 == null)
                                {
                                    result.MappedIPv6 = cleanEp;
                                }
                            }
                        }
                    }));
                }
                if (addr6 != null)
                {
                    IPAddress cap6 = addr6;
                    subTasks.Add(Task.Run(async delegate
                    {
                        IPEndPoint mapped = await ProbeResolvedEndPointAsync(sock, new IPEndPoint(cap6, port), timeoutMs, ct).ConfigureAwait(false);
                        if (mapped != null && IsAllowedRemoteCandidateIp(mapped.Address))
                        {
                            IPAddress norm = mapped.Address.IsIPv4MappedToIPv6 ? mapped.Address.MapToIPv4() : mapped.Address;
                            var cleanEp = new IPEndPoint(norm, mapped.Port);
                            lock (resultGate)
                            {
                                if (norm.AddressFamily == AddressFamily.InterNetworkV6 && result.MappedIPv6 == null)
                                    result.MappedIPv6 = cleanEp;
                            }
                        }
                    }));
                }
                if (subTasks.Count > 0)
                {
                    try { await Task.WhenAll(subTasks).ConfigureAwait(false); } catch { }
                }
            }

            internal async Task<StunDualProbeResult> ProbeDualStackAsync(
                Socket sock,
                IList<Tuple<string, int>> servers,
                int timeoutMs,
                CancellationToken ct)
            {
                var result = new StunDualProbeResult();
                if (sock == null || servers == null || servers.Count == 0) return result;
                bool canProbeV6 = (sock.AddressFamily == AddressFamily.InterNetworkV6);
                var resultGate = new object();

                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    var hostTasks = new List<Task>(servers.Count);
                    for (int i = 0; i < servers.Count; i++)
                    {
                        Tuple<string, int> srv = servers[i];
                        if (srv == null) continue;
                        hostTasks.Add(ProbeHostTargetsAsync(sock, srv.Item1, srv.Item2, canProbeV6, timeoutMs, result, resultGate, linked.Token));
                    }
                    if (hostTasks.Count == 0) return result;

                    Task allTask = Task.WhenAll(hostTasks);
                    Task hardTimeout = Task.Delay(Math.Max(200, timeoutMs), linked.Token);
                    long firstV4Ticks = 0;
                    while (!allTask.IsCompleted && !hardTimeout.IsCompleted)
                    {
                        bool haveBoth;
                        bool haveOneV4;
                        lock (resultGate)
                        {
                            haveOneV4 = result.PrimaryIPv4 != null;
                            haveBoth = result.PrimaryIPv4 != null && result.SecondaryIPv4 != null &&
                                (!canProbeV6 || result.MappedIPv6 != null);
                        }
                        if (haveBoth) break;
                        if (haveOneV4 && firstV4Ticks == 0)
                        {
                            firstV4Ticks = Stopwatch.GetTimestamp();
                        }
                        if (firstV4Ticks != 0 &&
                            ((Stopwatch.GetTimestamp() - firstV4Ticks) * 1000.0 / Stopwatch.Frequency) >= 240.0)
                        {
                            break;
                        }
                        await Task.WhenAny(allTask, hardTimeout, Task.Delay(40, linked.Token)).ConfigureAwait(false);
                    }
                    try { linked.Cancel(); } catch { }
                }
                return result;
            }

            internal async Task<IPEndPoint> ProbeFirstValidAsync(
                Socket sock,
                IList<Tuple<string, int>> servers,
                int timeoutMs,
                CancellationToken ct)
            {
                if (sock == null || servers == null || servers.Count == 0) return null;
                var tasks = new List<Task<IPEndPoint>>(servers.Count);
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    for (int i = 0; i < servers.Count; i++)
                    {
                        Tuple<string, int> srv = servers[i];
                        if (srv == null) continue;
                        tasks.Add(ProbeServerAsync(sock, srv.Item1, srv.Item2, timeoutMs, linked.Token));
                    }
                    while (tasks.Count > 0)
                    {
                        Task<IPEndPoint> done = await Task.WhenAny(tasks).ConfigureAwait(false);
                        tasks.Remove(done);
                        IPEndPoint res = null;
                        try { res = await done.ConfigureAwait(false); } catch { }
                        if (res != null && IsAllowedRemoteCandidateIp(res.Address))
                        {
                            try { linked.Cancel(); } catch { }
                            return res;
                        }
                    }
                }
                return null;
            }
        }

        private static IPAddress GetDefaultIPv4Gateway()
        {
            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface nic = nics[i];
                    if (nic == null || nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback || nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    IPInterfaceProperties props = null;
                    try { props = nic.GetIPProperties(); } catch { continue; }
                    if (props == null || props.GatewayAddresses == null) continue;
                    foreach (GatewayIPAddressInformation gw in props.GatewayAddresses)
                    {
                        if (gw == null || gw.Address == null) continue;
                        IPAddress addr = gw.Address.IsIPv4MappedToIPv6 ? gw.Address.MapToIPv4() : gw.Address;
                        if (addr.AddressFamily == AddressFamily.InterNetwork && IsPrivateLanIPv4(addr)) return addr;
                    }
                }
            }
            catch { }
            return null;
        }

        private static string ExtractXmlTag(string xml, string tagName)
        {
            if (string.IsNullOrEmpty(xml) || string.IsNullOrEmpty(tagName)) return "";
            string open = "<" + tagName + ">";
            string close = "</" + tagName + ">";
            int idx = xml.IndexOf(open, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return "";
            int start = idx + open.Length;
            int end = xml.IndexOf(close, start, StringComparison.OrdinalIgnoreCase);
            if (end <= start) return "";
            return xml.Substring(start, end - start).Trim();
        }

        internal sealed class RouterPortMappingLease : IDisposable
        {
            private readonly CancellationTokenSource renewCts = new CancellationTokenSource();
            private readonly bool isNatPmp;
            private readonly IPAddress gatewayIp;
            private readonly Uri upnpControlUri;
            private readonly string upnpServiceType;
            private readonly IPAddress localLanIp;
            private readonly int internalPort;
            private readonly int externalPort;
            private readonly int leaseSeconds;
            private int disposed;

            internal IPEndPoint ExternalEndPoint { get; private set; }
            internal string ProtocolName { get { return isNatPmp ? "NAT-PMP" : "UPnP"; } }
            internal int InternalPort { get { return internalPort; } }
            internal int ExternalPort { get { return externalPort; } }

            internal RouterPortMappingLease(
                IPEndPoint externalEndPoint,
                int internalPort,
                IPAddress natPmpGateway,
                int leaseSeconds)
            {
                ExternalEndPoint = externalEndPoint;
                isNatPmp = true;
                gatewayIp = natPmpGateway;
                this.internalPort = internalPort;
                externalPort = externalEndPoint.Port;
                this.leaseSeconds = Math.Max(600, leaseSeconds);
                StartRenewalLoop();
            }

            internal RouterPortMappingLease(
                IPEndPoint externalEndPoint,
                int internalPort,
                Uri controlUri,
                string serviceType,
                IPAddress localLanIp,
                int leaseSeconds)
            {
                ExternalEndPoint = externalEndPoint;
                isNatPmp = false;
                upnpControlUri = controlUri;
                upnpServiceType = serviceType;
                this.localLanIp = localLanIp;
                this.internalPort = internalPort;
                externalPort = externalEndPoint.Port;
                this.leaseSeconds = Math.Max(600, leaseSeconds);
                StartRenewalLoop();
            }

            private void StartRenewalLoop()
            {
                CancellationToken ct = renewCts.Token;
                int renewIntervalMs = Math.Max(300000, (leaseSeconds * 1000) / 2);
                Task.Run(async delegate
                {
                    try
                    {
                        while (!ct.IsCancellationRequested && Volatile.Read(ref disposed) == 0)
                        {
                            await Task.Delay(renewIntervalMs, ct).ConfigureAwait(false);
                            if (ct.IsCancellationRequested || Volatile.Read(ref disposed) != 0) break;
                            await RenewOnceAsync(ct).ConfigureAwait(false);
                        }
                    }
                    catch { }
                });
            }

            private async Task RenewOnceAsync(CancellationToken ct)
            {
                try
                {
                    if (isNatPmp)
                    {
                        await SendNatPmpMappingPacketAsync(gatewayIp, internalPort, externalPort, (uint)leaseSeconds, 750, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        await SendUpnpAddPortMappingAsync(upnpControlUri, upnpServiceType, localLanIp, internalPort, externalPort, leaseSeconds, 900, ct).ConfigureAwait(false);
                    }
                }
                catch { }
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref disposed, 1) != 0) return;
                try { renewCts.Cancel(); } catch { }
                try { renewCts.Dispose(); } catch { }

                if (isNatPmp && gatewayIp != null)
                {
                    Task _rel = Task.Run(async delegate
                    {
                        try
                        {
                            using (var cts = new CancellationTokenSource(500))
                            {
                                await SendNatPmpMappingPacketAsync(gatewayIp, internalPort, 0, 0u, 450, cts.Token).ConfigureAwait(false);
                            }
                        }
                        catch { }
                    });
                }
                else if (!isNatPmp && upnpControlUri != null && !string.IsNullOrEmpty(upnpServiceType))
                {
                    Task _rel = Task.Run(async delegate
                    {
                        try
                        {
                            using (var cts = new CancellationTokenSource(650))
                            {
                                string delBody = "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" " +
                                    "s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body>" +
                                    "<u:DeletePortMapping xmlns:u=\"" + upnpServiceType + "\">" +
                                    "<NewRemoteHost></NewRemoteHost><NewExternalPort>" + externalPort + "</NewExternalPort>" +
                                    "<NewProtocol>UDP</NewProtocol>" +
                                    "</u:DeletePortMapping></s:Body></s:Envelope>";
                                await UpnpHttpRequestAsync("POST", upnpControlUri, upnpServiceType + "#DeletePortMapping", delBody, 600, cts.Token).ConfigureAwait(false);
                            }
                        }
                        catch { }
                    });
                }
            }
        }

        private static async Task<int> SendNatPmpMappingPacketAsync(
            IPAddress gatewayIp,
            int internalPort,
            int externalPort,
            uint lifetimeSec,
            int timeoutMs,
            CancellationToken ct)
        {
            if (gatewayIp == null || !IsPrivateLanIPv4(gatewayIp) || internalPort <= 0 || internalPort > 65535) return 0;
            using (var udp = new UdpClient(AddressFamily.InterNetwork))
            {
                try
                {
                    udp.Connect(new IPEndPoint(gatewayIp, 5351));
                    byte[] mapReq = new byte[12];
                    mapReq[0] = 0; mapReq[1] = 1; // UDP
                    mapReq[4] = (byte)(internalPort >> 8); mapReq[5] = (byte)(internalPort & 0xFF);
                    mapReq[6] = (byte)(externalPort >> 8); mapReq[7] = (byte)(externalPort & 0xFF);
                    mapReq[8] = (byte)((lifetimeSec >> 24) & 0xFF);
                    mapReq[9] = (byte)((lifetimeSec >> 16) & 0xFF);
                    mapReq[10] = (byte)((lifetimeSec >> 8) & 0xFF);
                    mapReq[11] = (byte)(lifetimeSec & 0xFF);
                    await udp.SendAsync(mapReq, mapReq.Length).ConfigureAwait(false);
                    if (lifetimeSec == 0) return 0;

                    Task<UdpReceiveResult> rxTask = udp.ReceiveAsync();
                    if (await Task.WhenAny(rxTask, Task.Delay(Math.Min(400, timeoutMs), ct)).ConfigureAwait(false) != rxTask) return 0;
                    byte[] r = (await rxTask.ConfigureAwait(false)).Buffer;
                    if (r == null || r.Length < 16 || r[0] != 0 || r[1] != 129 || ((r[2] << 8) | r[3]) != 0) return 0;
                    int mappedPort = (r[10] << 8) | r[11];
                    return (mappedPort > 0 && mappedPort <= 65535) ? mappedPort : 0;
                }
                catch
                {
                    return 0;
                }
            }
        }

        private static async Task<RouterPortMappingLease> TryNatPmpLeaseAsync(IPAddress gatewayIp, int localUdpPort, int timeoutMs, CancellationToken ct)
        {
            if (gatewayIp == null || !IsPrivateLanIPv4(gatewayIp) || localUdpPort <= 0 || localUdpPort > 65535) return null;
            using (var udp = new UdpClient(AddressFamily.InterNetwork))
            {
                try
                {
                    IPEndPoint gwEp = new IPEndPoint(gatewayIp, 5351);
                    udp.Connect(gwEp);
                    byte[] extReq = new byte[] { 0, 0 };
                    await udp.SendAsync(extReq, extReq.Length).ConfigureAwait(false);

                    Task<UdpReceiveResult> rx1Task = udp.ReceiveAsync();
                    if (await Task.WhenAny(rx1Task, Task.Delay(Math.Min(400, timeoutMs), ct)).ConfigureAwait(false) != rx1Task) return null;
                    byte[] r1 = (await rx1Task.ConfigureAwait(false)).Buffer;
                    if (r1 == null || r1.Length < 12 || r1[0] != 0 || r1[1] != 128 || ((r1[2] << 8) | r1[3]) != 0) return null;
                    IPAddress extIp = new IPAddress(new byte[] { r1[8], r1[9], r1[10], r1[11] });
                    if (!IsAllowedRemoteCandidateIp(extIp) || IsPrivateLanIPv4(extIp)) return null;

                    const int leaseSec = 3600;
                    int mappedPort = await SendNatPmpMappingPacketAsync(gatewayIp, localUdpPort, localUdpPort, (uint)leaseSec, timeoutMs, ct).ConfigureAwait(false);
                    if (mappedPort <= 0 || mappedPort > 65535) return null;
                    return new RouterPortMappingLease(new IPEndPoint(extIp, mappedPort), localUdpPort, gatewayIp, leaseSec);
                }
                catch
                {
                    return null;
                }
            }
        }

        private static Task<string> SendUpnpAddPortMappingAsync(
            Uri ctrlUri,
            string chosenType,
            IPAddress localLan,
            int internalPort,
            int externalPort,
            int leaseSeconds,
            int timeoutMs,
            CancellationToken ct)
        {
            string addBody = "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" " +
                "s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body>" +
                "<u:AddPortMapping xmlns:u=\"" + chosenType + "\">" +
                "<NewRemoteHost></NewRemoteHost><NewExternalPort>" + externalPort + "</NewExternalPort>" +
                "<NewProtocol>UDP</NewProtocol><NewInternalPort>" + internalPort + "</NewInternalPort>" +
                "<NewInternalClient>" + localLan + "</NewInternalClient><NewEnabled>1</NewEnabled>" +
                "<NewPortMappingDescription>BoBoRemoteUDP</NewPortMappingDescription><NewLeaseDuration>" + leaseSeconds + "</NewLeaseDuration>" +
                "</u:AddPortMapping></s:Body></s:Envelope>";
            return UpnpHttpRequestAsync("POST", ctrlUri, chosenType + "#AddPortMapping", addBody, timeoutMs, ct);
        }

        private static async Task<RouterPortMappingLease> TryUpnpIgdLeaseAsync(int localUdpPort, int timeoutMs, CancellationToken ct)
        {
            if (localUdpPort <= 0 || localUdpPort > 65535) return null;
            IPAddress localLan = TryGetKernelRoutedLocalAddress(AddressFamily.InterNetwork);
            if (localLan == null) return null;

            string locationUrl = "";
            using (var udp = new UdpClient(AddressFamily.InterNetwork))
            {
                try
                {
                    udp.Client.Bind(new IPEndPoint(localLan, 0));
                    string ssdp =
                        "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\n" +
                        "ST: urn:schemas-upnp-org:device:InternetGatewayDevice:1\r\n\r\n";
                    byte[] sBytes = Encoding.ASCII.GetBytes(ssdp);
                    IPEndPoint mcast = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
                    await udp.SendAsync(sBytes, sBytes.Length, mcast).ConfigureAwait(false);

                    long deadline = Stopwatch.GetTimestamp() + (Stopwatch.Frequency * Math.Min(450, timeoutMs)) / 1000L;
                    while (Stopwatch.GetTimestamp() < deadline && !ct.IsCancellationRequested)
                    {
                        int remMs = (int)Math.Max(30, (deadline - Stopwatch.GetTimestamp()) * 1000L / Stopwatch.Frequency);
                        Task<UdpReceiveResult> rx = udp.ReceiveAsync();
                        if (await Task.WhenAny(rx, Task.Delay(remMs, ct)).ConfigureAwait(false) != rx) break;
                        string resp = Encoding.UTF8.GetString((await rx.ConfigureAwait(false)).Buffer ?? new byte[0]);
                        string[] lines = resp.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                        for (int i = 0; i < lines.Length; i++)
                        {
                            if (lines[i].StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase))
                            {
                                string candUrl = lines[i].Substring(9).Trim();
                                Uri u;
                                IPAddress locIp;
                                if (Uri.TryCreate(candUrl, UriKind.Absolute, out u) &&
                                    (u.Scheme == "http" || u.Scheme == "https") &&
                                    IPAddress.TryParse(u.Host, out locIp) && IsPrivateLanIPv4(locIp))
                                {
                                    locationUrl = candUrl;
                                    break;
                                }
                            }
                        }
                        if (!string.IsNullOrEmpty(locationUrl)) break;
                    }
                }
                catch { }
            }
            if (string.IsNullOrEmpty(locationUrl)) return null;

            try
            {
                Uri descUri = new Uri(locationUrl);
                string descXml = await UpnpHttpRequestAsync("GET", descUri, null, null, timeoutMs, ct).ConfigureAwait(false);
                if (string.IsNullOrEmpty(descXml)) return null;
                string[] stCandidates = new string[]
                {
                    "urn:schemas-upnp-org:service:WANIPConnection:1",
                    "urn:schemas-upnp-org:service:WANIPConnection:2",
                    "urn:schemas-upnp-org:service:WANPPPConnection:1"
                };
                string chosenType = "";
                string controlRel = "";
                for (int i = 0; i < stCandidates.Length; i++)
                {
                    int idx = descXml.IndexOf(stCandidates[i], StringComparison.OrdinalIgnoreCase);
                    if (idx < 0) continue;
                    int sliceLen = Math.Min(1200, descXml.Length - idx);
                    string rel = ExtractXmlTag(descXml.Substring(idx, sliceLen), "controlURL");
                    if (!string.IsNullOrEmpty(rel))
                    {
                        chosenType = stCandidates[i];
                        controlRel = rel;
                        break;
                    }
                }
                if (string.IsNullOrEmpty(chosenType) || string.IsNullOrEmpty(controlRel)) return null;
                Uri ctrlUri = new Uri(descUri, controlRel);
                IPAddress ctrlIp;
                if (!IPAddress.TryParse(ctrlUri.Host, out ctrlIp) || !IsPrivateLanIPv4(ctrlIp)) return null;

                const int leaseSec = 3600;
                string addResp = await SendUpnpAddPortMappingAsync(ctrlUri, chosenType, localLan, localUdpPort, localUdpPort, leaseSec, timeoutMs, ct).ConfigureAwait(false);
                if (addResp == null) return null;

                string extBody = "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" " +
                    "s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body>" +
                    "<u:GetExternalIPAddress xmlns:u=\"" + chosenType + "\"></u:GetExternalIPAddress></s:Body></s:Envelope>";
                string extXml = await UpnpHttpRequestAsync("POST", ctrlUri, chosenType + "#GetExternalIPAddress", extBody, timeoutMs, ct).ConfigureAwait(false);
                if (string.IsNullOrEmpty(extXml)) return null;
                string extIpStr = ExtractXmlTag(extXml, "NewExternalIPAddress");
                IPAddress extIp;
                if (IPAddress.TryParse(extIpStr, out extIp) && IsAllowedRemoteCandidateIp(extIp) && !IsPrivateLanIPv4(extIp))
                {
                    return new RouterPortMappingLease(new IPEndPoint(extIp, localUdpPort), localUdpPort, ctrlUri, chosenType, localLan, leaseSec);
                }
            }
            catch { }
            return null;
        }

        private static Task<string> UpnpHttpRequestAsync(string method, Uri uri, string soapAction, string body, int timeoutMs, CancellationToken ct)
        {
            return Task.Run(delegate
            {
                if (ct.IsCancellationRequested || uri == null) return null;
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(uri);
                    req.Method = method;
                    req.Proxy = null;
                    req.KeepAlive = false;
                    int effectiveTimeout = Math.Max(200, Math.Min(650, timeoutMs));
                    req.Timeout = effectiveTimeout;
                    req.ReadWriteTimeout = effectiveTimeout;
                    if (!string.IsNullOrEmpty(soapAction))
                    {
                        req.Headers["SOAPACTION"] = "\"" + soapAction + "\"";
                    }
                    using (CancellationTokenRegistration reg = ct.Register(delegate { try { req.Abort(); } catch { } }))
                    {
                        if (body != null)
                        {
                            req.ContentType = "text/xml; charset=\"utf-8\"";
                            byte[] bytes = Encoding.UTF8.GetBytes(body);
                            req.ContentLength = bytes.Length;
                            using (System.IO.Stream reqStream = req.GetRequestStream())
                            {
                                reqStream.Write(bytes, 0, bytes.Length);
                            }
                        }
                        using (var resp = (HttpWebResponse)req.GetResponse())
                        {
                            int code = (int)resp.StatusCode;
                            if (code < 200 || code >= 300) return null;
                            using (System.IO.Stream s = resp.GetResponseStream())
                            {
                                if (s == null) return "";
                                using (var sr = new System.IO.StreamReader(s, Encoding.UTF8))
                                {
                                    return sr.ReadToEnd();
                                }
                            }
                        }
                    }
                }
                catch
                {
                    return null;
                }
            });
        }

        /// <summary>独立超时并行探测 NAT-PMP 与 UPnP IGD，返回带自动续租与会话结束清理能力的映射租约。</summary>
        internal static async Task<RouterPortMappingLease> TryAcquireRouterPortLeaseAsync(int localUdpPort, int timeoutMs, CancellationToken ct)
        {
            if (localUdpPort <= 0 || localUdpPort > 65535) return null;
            int budgetMs = Math.Max(300, timeoutMs);
            IPAddress gw = GetDefaultIPv4Gateway();

            using (var pmpCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            using (var upnpCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                pmpCts.CancelAfter(budgetMs);
                upnpCts.CancelAfter(budgetMs);

                var pending = new List<Task<RouterPortMappingLease>>(2);
                if (gw != null)
                {
                    pending.Add(TryNatPmpLeaseAsync(gw, localUdpPort, budgetMs, pmpCts.Token));
                }
                pending.Add(TryUpnpIgdLeaseAsync(localUdpPort, budgetMs, upnpCts.Token));

                RouterPortMappingLease winner = null;
                while (pending.Count > 0)
                {
                    Task<RouterPortMappingLease> done = await Task.WhenAny(pending).ConfigureAwait(false);
                    pending.Remove(done);
                    RouterPortMappingLease candidate = null;
                    try { candidate = await done.ConfigureAwait(false); } catch { }
                    if (candidate != null && winner == null)
                    {
                        winner = candidate;
                        try { pmpCts.Cancel(); } catch { }
                        try { upnpCts.Cancel(); } catch { }
                        break;
                    }
                }

                // Clean up any secondary mapping if it already completed concurrently on a different port/protocol
                for (int i = 0; i < pending.Count; i++)
                {
                    Task<RouterPortMappingLease> rem = pending[i];
                    Task _cleanup = rem.ContinueWith(delegate(Task<RouterPortMappingLease> t)
                    {
                        if (!t.IsFaulted && !t.IsCanceled && t.Result != null)
                        {
                            RouterPortMappingLease extra = t.Result;
                            if (winner == null || !string.Equals(extra.ProtocolName, winner.ProtocolName, StringComparison.Ordinal) ||
                                extra.ExternalPort != winner.ExternalPort)
                            {
                                extra.Dispose();
                            }
                        }
                    }, TaskScheduler.Default);
                }

                return winner;
            }
        }

        internal static async Task<IPEndPoint> TryMapRouterPortAsync(int localUdpPort, int timeoutMs, CancellationToken ct)
        {
            RouterPortMappingLease lease = await TryAcquireRouterPortLeaseAsync(localUdpPort, timeoutMs, ct).ConfigureAwait(false);
            return lease != null ? lease.ExternalEndPoint : null;
        }

        private static int elevatedFirewallConfigured;

        internal static void TryEnsureElevatedFirewallRules()
        {
            if (Interlocked.Exchange(ref elevatedFirewallConfigured, 1) != 0) return;
            Task.Run(delegate
            {
                try
                {
                    string mainExe = Process.GetCurrentProcess().MainModule.FileName;
                    string tsnetExe = BoBoEmbeddedTailnet.GetExpectedBinaryPath();
                    ConfigureFirewallRulesForPaths(mainExe, tsnetExe, true);
                }
                catch { }
            });
        }

        internal static void ConfigureFirewallRulesForPaths(string mainExePath, string tsnetExePath, bool add)
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    if (id == null) return;
                    var principal = new WindowsPrincipal(id);
                    if (!principal.IsInRole(WindowsBuiltInRole.Administrator)) return;
                }
                RunHiddenNetsh("advfirewall firewall delete rule name=\"BoBo Remote (UDP-In)\"");
                RunHiddenNetsh("advfirewall firewall delete rule name=\"BoBo Remote (TCP-In)\"");
                RunHiddenNetsh("advfirewall firewall delete rule name=\"BoBo Remote TsNet (UDP-In)\"");
                RunHiddenNetsh("advfirewall firewall delete rule name=\"BoBo Remote TsNet (TCP-In)\"");
                if (add && !string.IsNullOrWhiteSpace(mainExePath))
                {
                    string quotedMain = "\"" + mainExePath + "\"";
                    RunHiddenNetsh("advfirewall firewall add rule name=\"BoBo Remote (UDP-In)\" dir=in action=allow program=" + quotedMain + " enable=yes profile=any protocol=UDP");
                    RunHiddenNetsh("advfirewall firewall add rule name=\"BoBo Remote (TCP-In)\" dir=in action=allow program=" + quotedMain + " enable=yes profile=any protocol=TCP localport=49810,49820-49829");
                    if (!string.IsNullOrWhiteSpace(tsnetExePath) && File.Exists(tsnetExePath))
                    {
                        string quotedTs = "\"" + tsnetExePath + "\"";
                        RunHiddenNetsh("advfirewall firewall add rule name=\"BoBo Remote TsNet (UDP-In)\" dir=in action=allow program=" + quotedTs + " enable=yes profile=any protocol=UDP");
                        RunHiddenNetsh("advfirewall firewall add rule name=\"BoBo Remote TsNet (TCP-In)\" dir=in action=allow program=" + quotedTs + " enable=yes profile=any protocol=TCP");
                    }
                }
            }
            catch { }
        }

        private static void RunHiddenNetsh(string args)
        {
            try
            {
                var psi = new ProcessStartInfo("netsh", args)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (Process p = Process.Start(psi))
                {
                    if (p != null) p.WaitForExit(2000);
                }
            }
            catch { }
        }
    }
}
