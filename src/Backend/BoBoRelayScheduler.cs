using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace DualRemote
{
    internal sealed class BoBoRelayProbeSnapshot
    {
        internal BoBoCustomRelay Relay;
        internal bool Reachable;
        internal double RttMs;
        internal bool HasServerLoad;
        internal double ServerLoad;
        internal double CpuPct;
        internal int ActiveSessions;
        internal int MaxSessions;
        internal int ActiveUdpSessions;
        internal int MaxUdpSessions;
        internal double BandwidthMbps;
        internal double UdpBandwidthMbps;
        internal double MaxBandwidthMbps;
        internal long UdpDroppedPackets;
        internal long RecentUdpDropDelta;
        internal bool Accepting = true;
        internal string Region = "";
        internal string Isp = "";
        internal int UdpPort;
        internal int StunPort;
        internal bool UdpProbeSupported;
        internal bool UdpProbed;
        internal bool UdpReachable;
        internal double UdpRttMs;
        internal double UdpJitterMs;
        internal double UdpLossPct;
        internal bool V8SignalingEnabled;
        internal double Score = double.PositiveInfinity;
        internal string Summary = "";
    }

    /// <summary>
    /// 多中转节点延迟与服务器负载动态调度器：
    /// 1. 并发探测全部自建中转节点的 TCP 往返延迟（RTT）；
    /// 2. 并发拉取各节点负载健康接口（支持自定义 HealthUrl 或默认 端口+1 /bobo-relay/health）；
    /// 3. 按调度模式（动态负载+延迟 / 最低延迟 / 手动固定）、熔断退避与权重综合打分排序；
    /// 4. 支持会话期间过载或高延迟无感迁移决策（带滞后防抖）。
    /// </summary>
    internal static class BoBoRelayScheduler
    {
        internal static string ResolveHealthUrl(BoBoCustomRelay relay)
        {
            if (relay == null) return "";
            string explicitUrl = (relay.HealthUrl ?? "").Trim();
            if (explicitUrl.Length > 0) return explicitUrl;
            if (relay.Port > 0 && relay.Port < 65535 && !string.IsNullOrWhiteSpace(relay.Host))
            {
                return "http://" + BoBoRelayStore.FormatHostForUrl(relay.Host)
                    + ":" + (relay.Port + 1).ToString(CultureInfo.InvariantCulture)
                    + "/bobo-relay/health";
            }
            return "";
        }

        internal static bool ParseHealthJson(
            string json,
            out bool ok,
            out bool accepting,
            out double load,
            out double cpuPct,
            out int activeSessions,
            out int maxSessions,
            out double bwMbps,
            out double maxBwMbps,
            out string region)
        {
            int udpPort, stunPort;
            return ParseHealthJson(
                json, out ok, out accepting, out load, out cpuPct,
                out activeSessions, out maxSessions, out bwMbps, out maxBwMbps,
                out region, out udpPort, out stunPort);
        }

        internal static bool ParseHealthJson(
            string json,
            out bool ok,
            out bool accepting,
            out double load,
            out double cpuPct,
            out int activeSessions,
            out int maxSessions,
            out double bwMbps,
            out double maxBwMbps,
            out string region,
            out int udpPort,
            out int stunPort)
        {
            int activeUdpSessions, maxUdpSessions;
            double udpBwMbps;
            long udpDroppedPackets;
            return ParseHealthJson(
                json, out ok, out accepting, out load, out cpuPct,
                out activeSessions, out maxSessions, out bwMbps, out maxBwMbps,
                out region, out udpPort, out stunPort,
                out activeUdpSessions, out maxUdpSessions, out udpBwMbps, out udpDroppedPackets);
        }

        internal static bool ParseHealthJson(
            string json,
            out bool ok,
            out bool accepting,
            out double load,
            out double cpuPct,
            out int activeSessions,
            out int maxSessions,
            out double bwMbps,
            out double maxBwMbps,
            out string region,
            out int udpPort,
            out int stunPort,
            out int activeUdpSessions,
            out int maxUdpSessions,
            out double udpBwMbps,
            out long udpDroppedPackets)
        {
            ok = false;
            accepting = true;
            load = 0.0;
            cpuPct = 0.0;
            activeSessions = 0;
            maxSessions = 0;
            bwMbps = 0.0;
            maxBwMbps = 0.0;
            region = "";
            udpPort = 0;
            stunPort = 0;
            activeUdpSessions = 0;
            maxUdpSessions = 0;
            udpBwMbps = 0.0;
            udpDroppedPackets = 0;

            if (string.IsNullOrWhiteSpace(json)) return false;
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 };
                var dict = serializer.DeserializeObject(json) as IDictionary<string, object>;
                if (dict == null) return false;

                ok = ReadBool(dict, "ok", true);
                accepting = ReadBool(dict, "accepting", ok) && ok;
                cpuPct = Math.Max(0.0, ReadDouble(dict, "cpuPct", 0.0));
                activeSessions = Math.Max(0, ReadInt(dict, "activeSessions", 0));
                maxSessions = Math.Max(0, ReadInt(dict, "maxSessions", 0));
                bwMbps = Math.Max(0.0, ReadDouble(dict, "bandwidthMbps", 0.0));
                maxBwMbps = Math.Max(0.0, ReadDouble(dict, "maxBandwidthMbps", 0.0));
                region = ReadString(dict, "region", "");
                udpPort = Math.Max(0, Math.Min(65535, ReadInt(dict, "udpPort", 0)));
                stunPort = Math.Max(0, Math.Min(65535, ReadInt(dict, "stunPort", 0)));
                activeUdpSessions = Math.Max(0, ReadInt(dict, "activeUdpSessions", 0));
                maxUdpSessions = Math.Max(0, ReadInt(dict, "maxUdpSessions", 0));
                udpBwMbps = Math.Max(0.0, ReadDouble(dict, "udpBandwidthMbps", 0.0));
                udpDroppedPackets = Math.Max(0L, ReadLong(dict, "udpDroppedPackets", 0L));

                double rawLoad;
                if (TryReadDouble(dict, "load", out rawLoad))
                {
                    if (rawLoad > 1.0 && rawLoad <= 100.0) rawLoad /= 100.0;
                    load = Clamp01(rawLoad);
                }
                else
                {
                    double derived = 0.0;
                    if (cpuPct > 0.0)
                        derived = Math.Max(derived, cpuPct / 100.0);
                    if (maxSessions > 0)
                        derived = Math.Max(derived, (double)activeSessions / (double)maxSessions);
                    if (maxUdpSessions > 0)
                        derived = Math.Max(derived, (double)activeUdpSessions / (double)maxUdpSessions);
                    if (maxBwMbps > 0.0)
                        derived = Math.Max(derived, bwMbps / maxBwMbps);
                    load = Clamp01(derived);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static bool ParseV8SignalingFlag(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return false;
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 };
                var dict = serializer.DeserializeObject(json) as IDictionary<string, object>;
                return dict != null && (ReadBool(dict, "v8Rendezvous", false) || ReadBool(dict, "v8SignalingEnabled", false));
            }
            catch { return false; }
        }

        internal static void ParseExtendedHealthMetadata(string json, out string isp, out bool udpProbeSupported)
        {
            isp = "";
            udpProbeSupported = false;
            if (string.IsNullOrWhiteSpace(json)) return;
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 };
                var dict = serializer.DeserializeObject(json) as IDictionary<string, object>;
                if (dict == null) return;
                isp = ReadString(dict, "isp", "");
                udpProbeSupported = ReadBool(dict, "udpProbeSupported", false);
            }
            catch { }
        }

        internal sealed class UdpRelayProbeResult
        {
            internal bool Probed;
            internal bool Reachable;
            internal double RttMs;
            internal double JitterMs;
            internal double LossPct;
            internal bool HasServerHint;
            internal double ServerLoadHint;
            internal bool ServerAcceptingHint = true;
        }

        /// <summary>
        /// 无状态 BOPQ UDP 质量探测：向中继 UDP 端口发送多发微型回声包，实测 UDP 可达性、往返延迟、抖动与丢包率，
        /// 提前识破“TCP 可连但 UDP 被校园网/企业防火墙阻断或限速”的陷阱节点。
        /// </summary>
        internal static async Task<UdpRelayProbeResult> ProbeRelayUdpQualityAsync(
            string host,
            int udpPort,
            int burstCount,
            int timeoutMs,
            CancellationToken ct)
        {
            var res = new UdpRelayProbeResult();
            if (string.IsNullOrWhiteSpace(host) || udpPort <= 0 || udpPort > 65535) return res;
            int sends = Math.Max(1, Math.Min(5, burstCount));
            int waitMs = Math.Max(150, Math.Min(1500, timeoutMs));
            res.Probed = true;

            try
            {
                return await Task.Run(delegate
                {
                    IPAddress targetIp;
                    if (!IPAddress.TryParse(host.Trim(), out targetIp))
                    {
                        IPAddress[] addrs = Dns.GetHostAddresses(host.Trim());
                        if (addrs == null || addrs.Length == 0) return res;
                        targetIp = addrs[0];
                        for (int i = 0; i < addrs.Length; i++)
                        {
                            if (addrs[i].AddressFamily == AddressFamily.InterNetwork) { targetIp = addrs[i]; break; }
                        }
                    }

                    using (var uc = new UdpClient(targetIp.AddressFamily))
                    {
                        uc.Client.ReceiveTimeout = waitMs;
                        var remoteEp = new IPEndPoint(targetIp, udpPort);
                        var sentTicks = new long[sends];
                        var acked = new bool[sends];
                        var rtts = new List<double>(sends);

                        uint baseSeq = unchecked((uint)(Stopwatch.GetTimestamp() & 0x7FFFFFFFL));
                        byte[] pkt = new byte[16];
                        pkt[0] = (byte)'B'; pkt[1] = (byte)'O'; pkt[2] = (byte)'P'; pkt[3] = (byte)'Q';
                        byte[] rxBuf = new byte[64];
                        EndPoint anyEp = new IPEndPoint(
                            targetIp.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);

                        for (int i = 0; i < sends && !ct.IsCancellationRequested; i++)
                        {
                            uint seq = unchecked(baseSeq + (uint)i);
                            long now = Stopwatch.GetTimestamp();
                            sentTicks[i] = now;
                            BoBoUdpCrypto.WriteUInt32LE(pkt, 4, seq);
                            BoBoUdpCrypto.WriteInt64LE(pkt, 8, now);
                            try { uc.Client.SendTo(pkt, 0, pkt.Length, SocketFlags.None, remoteEp); } catch { }
                            if (i + 1 < sends)
                            {
                                // Drain any immediate echo between burst spacing (~18ms)
                                long paceUntil = Stopwatch.GetTimestamp() + (Stopwatch.Frequency * 18L / 1000L);
                                while (Stopwatch.GetTimestamp() < paceUntil && !ct.IsCancellationRequested)
                                {
                                    if (uc.Client.Poll(4000, SelectMode.SelectRead))
                                    {
                                        try
                                        {
                                            int n = uc.Client.ReceiveFrom(rxBuf, 0, rxBuf.Length, SocketFlags.None, ref anyEp);
                                            TryConsumeBopQResponse(rxBuf, n, baseSeq, sends, sentTicks, acked, rtts, res);
                                        }
                                        catch { break; }
                                    }
                                }
                            }
                        }

                        long deadline = Stopwatch.GetTimestamp() + (Stopwatch.Frequency * waitMs / 1000L);
                        while (rtts.Count < sends && Stopwatch.GetTimestamp() < deadline && !ct.IsCancellationRequested)
                        {
                            int remUs = (int)Math.Max(2000L, Math.Min(40000L, (deadline - Stopwatch.GetTimestamp()) * 1000000L / Stopwatch.Frequency));
                            if (!uc.Client.Poll(remUs, SelectMode.SelectRead)) continue;
                            try
                            {
                                int n = uc.Client.ReceiveFrom(rxBuf, 0, rxBuf.Length, SocketFlags.None, ref anyEp);
                                TryConsumeBopQResponse(rxBuf, n, baseSeq, sends, sentTicks, acked, rtts, res);
                            }
                            catch { break; }
                        }

                        if (rtts.Count > 0)
                        {
                            res.Reachable = true;
                            double sum = 0.0;
                            double jitSum = 0.0;
                            for (int i = 0; i < rtts.Count; i++)
                            {
                                sum += rtts[i];
                                if (i > 0) jitSum += Math.Abs(rtts[i] - rtts[i - 1]);
                            }
                            res.RttMs = Math.Max(0.5, sum / rtts.Count);
                            res.JitterMs = rtts.Count >= 2 ? (jitSum / (rtts.Count - 1)) : 0.0;
                            res.LossPct = Math.Max(0.0, Math.Min(100.0, ((sends - rtts.Count) * 100.0) / sends));
                        }
                        else
                        {
                            res.Reachable = false;
                            res.LossPct = 100.0;
                        }
                    }
                    return res;
                }, ct).ConfigureAwait(false);
            }
            catch
            {
                res.Reachable = false;
                res.LossPct = 100.0;
                return res;
            }
        }

        private static void TryConsumeBopQResponse(
            byte[] buf,
            int len,
            uint baseSeq,
            int sends,
            long[] sentTicks,
            bool[] acked,
            List<double> rtts,
            UdpRelayProbeResult res)
        {
            if (buf == null || len < 20) return;
            if (buf[0] != (byte)'B' || buf[1] != (byte)'O' || buf[2] != (byte)'P' || buf[3] != (byte)'Q') return;
            uint seq = BoBoUdpCrypto.ReadUInt32LE(buf, 4);
            int idx = unchecked((int)(seq - baseSeq));
            if (idx < 0 || idx >= sends || acked[idx]) return;
            acked[idx] = true;
            double rttMs = Math.Max(0.5, (Stopwatch.GetTimestamp() - sentTicks[idx]) * 1000.0 / Stopwatch.Frequency);
            if (rttMs < 8000.0) rtts.Add(rttMs);
            res.HasServerHint = true;
            res.ServerLoadHint = Clamp01(buf[16] / 100.0);
            res.ServerAcceptingHint = buf[17] != 0;
        }

        /// <summary>从种子中继节点或目录服务拉取 /v8/nodes 集群节点列表。</summary>
        internal static async Task<List<BoBoCustomRelay>> FetchDirectoryNodesAsync(
            string seedOrDirectoryUrl,
            int timeoutMs,
            CancellationToken ct)
        {
            var list = new List<BoBoCustomRelay>();
            string raw = (seedOrDirectoryUrl ?? "").Trim();
            if (raw.Length == 0) return list;
            string url = raw;
            if (!url.EndsWith("/v8/nodes", StringComparison.OrdinalIgnoreCase) && url.IndexOf("/v8/nodes?", StringComparison.OrdinalIgnoreCase) < 0)
            {
                Uri u;
                if (Uri.TryCreate(url, UriKind.Absolute, out u) &&
                    (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
                {
                    url = u.GetLeftPart(UriPartial.Authority) + "/v8/nodes";
                }
                else
                {
                    return list;
                }
            }

            string json = await TryFetchHealthJsonAsync(url, Math.Max(500, Math.Min(4000, timeoutMs)), ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json)) return list;

            try
            {
                var ser = new JavaScriptSerializer { MaxJsonLength = 128 * 1024 };
                var root = ser.DeserializeObject(json) as IDictionary<string, object>;
                if (root == null || !ReadBool(root, "ok", true)) return list;
                object nodesObj;
                if (!root.TryGetValue("nodes", out nodesObj) || nodesObj == null) return list;
                var items = nodesObj as System.Collections.IEnumerable;
                if (items == null) return list;

                foreach (object item in items)
                {
                    var d = item as IDictionary<string, object>;
                    if (d == null) continue;
                    string h = ReadString(d, "host", "").Trim();
                    int p = ReadInt(d, "port", BoBoProtocol.DefaultTcpPort);
                    if (h.Length == 0 || p < 1 || p > 65535) continue;
                    string nm = ReadString(d, "name", h);
                    string hUrl = ReadString(d, "healthUrl", "");
                    string reg = ReadString(d, "region", "");
                    string isp = ReadString(d, "isp", "");
                    int w = Math.Max(1, Math.Min(100, ReadInt(d, "weight", 100)));
                    int uPort = Math.Max(0, Math.Min(65535, ReadInt(d, "udpPort", 0)));
                    int sPort = Math.Max(0, Math.Min(65535, ReadInt(d, "stunPort", 0)));
                    string id = ReadString(d, "id", "");
                    list.Add(new BoBoCustomRelay
                    {
                        Id = id,
                        Name = nm,
                        Host = h,
                        Port = p,
                        HealthUrl = hUrl,
                        Weight = w,
                        LastRegion = reg,
                        LastIsp = isp,
                        LastUdpPort = uPort,
                        LastStunPort = sPort,
                        IsDirectoryManaged = true
                    });
                }
            }
            catch { }
            return list;
        }

        internal static async Task<int> SyncDirectoryNodesAsync(
            BoBoRelayStore store,
            string seedOrDirectoryUrl,
            int timeoutMs,
            CancellationToken ct)
        {
            if (store == null) return 0;
            string effectiveUrl = (seedOrDirectoryUrl ?? "").Trim();
            if (effectiveUrl.Length == 0)
                effectiveUrl = (Environment.GetEnvironmentVariable("BOBO_RELAY_DIRECTORY_URL") ?? "").Trim();
            if (effectiveUrl.Length == 0) return 0;
            List<BoBoCustomRelay> nodes = await FetchDirectoryNodesAsync(effectiveUrl, timeoutMs, ct).ConfigureAwait(false);
            return store.MergeDirectoryNodes(nodes);
        }

        private sealed class RelayDropSample
        {
            internal long LastDrops;
            internal long LastSampleUtcTicks;
            internal long RecentDeltaDrops;
        }

        private static readonly ConcurrentDictionary<string, RelayDropSample> dropHistory =
            new ConcurrentDictionary<string, RelayDropSample>(StringComparer.OrdinalIgnoreCase);

        internal static void ResetDropHistoryForTest()
        {
            dropHistory.Clear();
        }

        private static long ComputeRecentDropDelta(BoBoCustomRelay relay, BoBoRelayProbeSnapshot snap, long nowUtcTicks)
        {
            string key = (relay != null && !string.IsNullOrEmpty(relay.Id))
                ? relay.Id
                : (relay != null ? relay.EndpointText : "");
            if (string.IsNullOrEmpty(key)) return 0L;

            long curDrops = Math.Max(0L, snap.UdpDroppedPackets);
            RelayDropSample prev;
            if (!dropHistory.TryGetValue(key, out prev) || prev == null)
            {
                dropHistory[key] = new RelayDropSample
                {
                    LastDrops = curDrops,
                    LastSampleUtcTicks = nowUtcTicks,
                    RecentDeltaDrops = 0L
                };
                return 0L;
            }

            long elapsedTicks = nowUtcTicks - prev.LastSampleUtcTicks;
            if (elapsedTicks < 0 || elapsedTicks > TimeSpan.FromSeconds(180).Ticks || curDrops < prev.LastDrops)
            {
                dropHistory[key] = new RelayDropSample
                {
                    LastDrops = curDrops,
                    LastSampleUtcTicks = nowUtcTicks,
                    RecentDeltaDrops = 0L
                };
                return 0L;
            }

            long delta = curDrops - prev.LastDrops;
            if (delta > 0)
            {
                dropHistory[key] = new RelayDropSample
                {
                    LastDrops = curDrops,
                    LastSampleUtcTicks = nowUtcTicks,
                    RecentDeltaDrops = delta
                };
                return delta;
            }

            if (elapsedTicks < TimeSpan.FromSeconds(10).Ticks)
            {
                return prev.RecentDeltaDrops;
            }

            dropHistory[key] = new RelayDropSample
            {
                LastDrops = curDrops,
                LastSampleUtcTicks = nowUtcTicks,
                RecentDeltaDrops = 0L
            };
            return 0L;
        }

        internal static double ComputeScore(
            BoBoCustomRelay relay,
            BoBoRelayProbeSnapshot snap,
            BoBoRelaySelectionMode mode,
            long nowUtcTicks)
        {
            if (snap == null || !snap.Reachable)
                return double.PositiveInfinity;

            double rtt = Math.Max(0.5, snap.RttMs);
            double effectiveRtt = (snap.UdpProbed && snap.UdpReachable && snap.UdpRttMs > 0.1)
                ? snap.UdpRttMs
                : rtt;
            double drainPenalty = snap.Accepting ? 0.0 : 2000.0;
            double backoff = 0.0;
            if (relay != null && relay.ConsecutiveFailures > 0)
            {
                long elapsedTicks = nowUtcTicks - relay.LastFailureUtcTicks;
                if (elapsedTicks >= 0 && elapsedTicks < TimeSpan.FromSeconds(60).Ticks)
                    backoff = 120.0 * Math.Min(5, relay.ConsecutiveFailures);
            }

            if (mode == BoBoRelaySelectionMode.Manual)
                return rtt + drainPenalty;

            double udpQualityPenalty = 0.0;
            if (snap.UdpProbed)
            {
                if (!snap.UdpReachable)
                    udpQualityPenalty = 450.0;
                else
                    udpQualityPenalty = Math.Max(0.0, snap.UdpJitterMs) * 2.0 + Math.Max(0.0, snap.UdpLossPct) * 18.0;
            }

            if (mode == BoBoRelaySelectionMode.LowestLatency)
                return effectiveRtt + udpQualityPenalty + drainPenalty + backoff;

            double udpRatio = snap.MaxUdpSessions > 0
                ? Clamp01((double)snap.ActiveUdpSessions / (double)snap.MaxUdpSessions)
                : 0.0;
            double l = snap.HasServerLoad ? Math.Max(Clamp01(snap.ServerLoad), udpRatio) : 0.25;
            double loadPenalty = (l * 60.0) + (l > 0.70 ? (l - 0.70) * 400.0 : 0.0);
            long recentDropDelta = ComputeRecentDropDelta(relay, snap, nowUtcTicks);
            snap.RecentUdpDropDelta = recentDropDelta;
            double udpDropPenalty = recentDropDelta > 0
                ? Math.Min(600.0, 40.0 + recentDropDelta * 5.0)
                : 0.0;
            bool saturated = !snap.Accepting
                || (snap.HasServerLoad && l >= 0.98)
                || (snap.MaxSessions > 0 && snap.ActiveSessions >= snap.MaxSessions)
                || (snap.MaxUdpSessions > 0 && snap.ActiveUdpSessions >= snap.MaxUdpSessions);
            double saturationPenalty = saturated ? 2000.0 : 0.0;
            int w = relay != null ? Math.Max(1, Math.Min(100, relay.Weight)) : 100;
            double weightPenalty = (100 - w) * 0.5;

            return effectiveRtt + udpQualityPenalty + loadPenalty + saturationPenalty + udpDropPenalty + backoff + weightPenalty;
        }

        internal static async Task<BoBoRelayProbeSnapshot> ProbeRelayWithTelemetryAsync(
            BoBoCustomRelay relay,
            int tcpTimeoutMs,
            int healthTimeoutMs,
            BoBoRelaySelectionMode mode,
            CancellationToken ct)
        {
            var snap = new BoBoRelayProbeSnapshot { Relay = relay };
            if (relay == null) return snap;

            int effectiveTcpMs = Math.Max(400, Math.Min(10000, tcpTimeoutMs));
            int effectiveHealthMs = Math.Max(400, Math.Min(900, healthTimeoutMs));
            string healthUrl = ResolveHealthUrl(relay);

            Task<Tuple<bool, double, string>> tcpTask = BoBoRelayStore.ProbeRelayAsync(
                relay.Host, relay.Port, effectiveTcpMs, ct);
            Task<string> healthTask = string.IsNullOrEmpty(healthUrl)
                ? Task.FromResult("")
                : TryFetchHealthJsonAsync(healthUrl, effectiveHealthMs, ct);

            await Task.WhenAll(tcpTask, healthTask).ConfigureAwait(false);

            Tuple<bool, double, string> tcpRes = await tcpTask.ConfigureAwait(false);
            string healthJson = await healthTask.ConfigureAwait(false);

            snap.Reachable = tcpRes.Item1;
            snap.RttMs = tcpRes.Item2;

            bool ok, accepting;
            double load, cpuPct, bwMbps, maxBwMbps, udpBwMbps;
            int activeSessions, maxSessions, udpPort, stunPort, activeUdpSessions, maxUdpSessions;
            long udpDroppedPackets;
            string region;
            if (ParseHealthJson(healthJson, out ok, out accepting, out load, out cpuPct, out activeSessions, out maxSessions, out bwMbps, out maxBwMbps, out region, out udpPort, out stunPort, out activeUdpSessions, out maxUdpSessions, out udpBwMbps, out udpDroppedPackets))
            {
                snap.HasServerLoad = true;
                snap.ServerLoad = load;
                snap.CpuPct = cpuPct;
                snap.ActiveSessions = activeSessions;
                snap.MaxSessions = maxSessions;
                snap.ActiveUdpSessions = activeUdpSessions;
                snap.MaxUdpSessions = maxUdpSessions;
                snap.BandwidthMbps = bwMbps;
                snap.UdpBandwidthMbps = udpBwMbps;
                snap.MaxBandwidthMbps = maxBwMbps;
                snap.UdpDroppedPackets = udpDroppedPackets;
                snap.Accepting = accepting;
                snap.Region = region;
                snap.UdpPort = udpPort;
                snap.StunPort = stunPort;
                snap.V8SignalingEnabled = ParseV8SignalingFlag(healthJson);
                string parsedIsp;
                bool parsedUdpProbe;
                ParseExtendedHealthMetadata(healthJson, out parsedIsp, out parsedUdpProbe);
                snap.Isp = parsedIsp;
                snap.UdpProbeSupported = parsedUdpProbe;
            }
            else
            {
                snap.HasServerLoad = false;
                snap.Accepting = true;
            }

            if (snap.Reachable && snap.UdpProbeSupported && snap.UdpPort > 0 && !ct.IsCancellationRequested)
            {
                int udpTimeoutMs = Math.Min(350, Math.Max(180, effectiveHealthMs / 2));
                UdpRelayProbeResult udpRes = await ProbeRelayUdpQualityAsync(
                    relay.Host, snap.UdpPort, 3, udpTimeoutMs, ct).ConfigureAwait(false);
                snap.UdpProbed = udpRes.Probed;
                snap.UdpReachable = udpRes.Reachable;
                snap.UdpRttMs = udpRes.RttMs;
                snap.UdpJitterMs = udpRes.JitterMs;
                snap.UdpLossPct = udpRes.LossPct;
                if (udpRes.HasServerHint && !snap.HasServerLoad)
                {
                    snap.HasServerLoad = true;
                    snap.ServerLoad = udpRes.ServerLoadHint;
                    snap.Accepting = udpRes.ServerAcceptingHint;
                }
            }

            long nowTicks = DateTime.UtcNow.Ticks;
            snap.Score = ComputeScore(relay, snap, mode, nowTicks);

            relay.LastProbeUtcTicks = nowTicks;
            relay.LastReachable = snap.Reachable;
            relay.LastRttMs = snap.RttMs;
            relay.HasServerLoad = snap.HasServerLoad;
            relay.LastServerLoad = snap.ServerLoad;
            relay.LastCpuPct = snap.CpuPct;
            relay.LastActiveSessions = snap.ActiveSessions;
            relay.LastMaxSessions = snap.MaxSessions;
            relay.LastBandwidthMbps = snap.BandwidthMbps;
            relay.LastMaxBandwidthMbps = snap.MaxBandwidthMbps;
            relay.LastAccepting = snap.Accepting;
            relay.LastRegion = snap.Region;
            relay.LastIsp = snap.Isp;
            if (snap.UdpPort > 0) relay.LastUdpPort = snap.UdpPort;
            if (snap.StunPort > 0) relay.LastStunPort = snap.StunPort;
            relay.LastUdpProbed = snap.UdpProbed;
            relay.LastUdpReachable = snap.UdpReachable;
            relay.LastUdpRttMs = snap.UdpRttMs;
            relay.LastUdpJitterMs = snap.UdpJitterMs;
            relay.LastUdpLossPct = snap.UdpLossPct;
            relay.LastScore = snap.Score;
            if (snap.Reachable && snap.Accepting)
            {
                relay.ConsecutiveFailures = 0;
                relay.LastFailureUtcTicks = 0;
            }

            if (!snap.Reachable)
            {
                snap.Summary = tcpRes.Item3;
            }
            else
            {
                var sb = new StringBuilder();
                sb.Append(relay.DisplayLabel);
                sb.Append(" · 延迟 ");
                sb.Append(Math.Max(1, (int)Math.Round(snap.RttMs)).ToString(CultureInfo.InvariantCulture));
                sb.Append(" ms");
                if (snap.HasServerLoad)
                {
                    int pct = (int)Math.Round(snap.ServerLoad * 100.0);
                    if (!snap.Accepting)
                        sb.Append(" · 节点维护/拒收中");
                    else
                        sb.Append(" · 负载 ").Append(pct.ToString(CultureInfo.InvariantCulture)).Append('%');

                    if (snap.MaxSessions > 0 || snap.MaxUdpSessions > 0 || snap.UdpDroppedPackets > 0 || snap.CpuPct > 0.5)
                    {
                        sb.Append(" (");
                        bool needComma = false;
                        if (snap.CpuPct > 0.5)
                        {
                            sb.Append("CPU ").Append(Math.Round(snap.CpuPct).ToString(CultureInfo.InvariantCulture)).Append('%');
                            needComma = true;
                        }
                        if (snap.MaxSessions > 0)
                        {
                            if (needComma) sb.Append(", ");
                            sb.Append(snap.ActiveSessions.ToString(CultureInfo.InvariantCulture))
                              .Append('/')
                              .Append(snap.MaxSessions.ToString(CultureInfo.InvariantCulture))
                              .Append(" TCP");
                            needComma = true;
                        }
                        if (snap.MaxUdpSessions > 0)
                        {
                            if (needComma) sb.Append(", ");
                            sb.Append(snap.ActiveUdpSessions.ToString(CultureInfo.InvariantCulture))
                              .Append('/')
                              .Append(snap.MaxUdpSessions.ToString(CultureInfo.InvariantCulture))
                              .Append(" UDP");
                            needComma = true;
                        }
                        if (snap.UdpDroppedPackets > 0)
                        {
                            if (needComma) sb.Append(", ");
                            sb.Append("丢弃 ").Append(snap.UdpDroppedPackets.ToString(CultureInfo.InvariantCulture));
                        }
                        sb.Append(')');
                    }
                }
                else
                {
                    sb.Append(" · 仅 TCP 测速（未部署负载接口）");
                }
                if (snap.UdpProbed)
                {
                    if (!snap.UdpReachable)
                        sb.Append(" · UDP 受限");
                    else
                        sb.Append(" · UDP ").Append(Math.Max(1, (int)Math.Round(snap.UdpRttMs)).ToString(CultureInfo.InvariantCulture))
                          .Append("ms (丢包 ").Append(Math.Round(snap.UdpLossPct, 1).ToString(CultureInfo.InvariantCulture)).Append("%)");
                }
                snap.Summary = sb.ToString();
            }

            return snap;
        }

        internal static async Task<List<BoBoRelayProbeSnapshot>> ProbeAndRankAllAsync(
            BoBoRelayStore store,
            int tcpTimeoutMs,
            CancellationToken ct)
        {
            var results = new List<BoBoRelayProbeSnapshot>();
            if (store == null || store.Relays == null || store.Relays.Count == 0)
                return results;

            var tasks = new List<Task<BoBoRelayProbeSnapshot>>(store.Relays.Count);
            int healthTimeoutMs = Math.Min(900, Math.Max(450, tcpTimeoutMs / 2));
            for (int i = 0; i < store.Relays.Count; i++)
            {
                tasks.Add(ProbeRelayWithTelemetryAsync(
                    store.Relays[i], tcpTimeoutMs, healthTimeoutMs, store.SelectionMode, ct));
            }

            BoBoRelayProbeSnapshot[] snaps = await Task.WhenAll(tasks).ConfigureAwait(false);
            for (int i = 0; i < snaps.Length; i++)
                results.Add(snaps[i]);

            string activeId = store.ActiveRelayId ?? "";
            BoBoRelaySelectionMode mode = store.SelectionMode;
            results.Sort(delegate(BoBoRelayProbeSnapshot a, BoBoRelayProbeSnapshot b)
            {
                if (a.Reachable != b.Reachable)
                    return a.Reachable ? -1 : 1;

                if (mode == BoBoRelaySelectionMode.Manual && a.Reachable && b.Reachable)
                {
                    bool aActive = a.Relay != null && string.Equals(a.Relay.Id, activeId, StringComparison.OrdinalIgnoreCase);
                    bool bActive = b.Relay != null && string.Equals(b.Relay.Id, activeId, StringComparison.OrdinalIgnoreCase);
                    if (aActive != bActive) return aActive ? -1 : 1;
                }

                if (a.Accepting != b.Accepting)
                    return a.Accepting ? -1 : 1;

                int sc = a.Score.CompareTo(b.Score);
                if (sc != 0) return sc;
                return a.RttMs.CompareTo(b.RttMs);
            });

            return results;
        }

        internal static bool ShouldMigrateActiveRelay(
            BoBoRelayProbeSnapshot current,
            BoBoRelayProbeSnapshot candidate,
            BoBoRelaySelectionMode mode)
        {
            return ShouldMigrateActiveRelay(current, candidate, mode, 0.0, 0.0, false);
        }

        internal static bool ShouldMigrateActiveRelay(
            BoBoRelayProbeSnapshot current,
            BoBoRelayProbeSnapshot candidate,
            BoBoRelaySelectionMode mode,
            double liveMediaLossPct,
            double liveMediaJitterMs,
            bool liveUdpBlocked)
        {
            if (mode == BoBoRelaySelectionMode.Manual) return false;
            if (candidate == null || !candidate.Reachable || !candidate.Accepting) return false;
            if (current == null || !current.Reachable || !current.Accepting) return true;

            bool highLoad = current.HasServerLoad && (current.ServerLoad >= 0.85
                || (current.MaxUdpSessions > 0 && current.ActiveUdpSessions >= current.MaxUdpSessions)
                || current.RecentUdpDropDelta > 0);
            double effRtt = (current.UdpProbed && current.UdpReachable && current.UdpRttMs > 0.1)
                ? current.UdpRttMs
                : current.RttMs;
            bool highRtt = effRtt >= 130.0;
            bool probeUdpBad = current.UdpProbed && (!current.UdpReachable || current.UdpLossPct >= 5.0 || current.UdpJitterMs >= 45.0);
            bool liveMediaBad = liveUdpBlocked || liveMediaLossPct >= 6.0 || liveMediaJitterMs >= 55.0;
            if (!highLoad && !highRtt && !probeUdpBad && !liveMediaBad) return false;

            // If live client media is severely degraded on current relay (e.g. cross-ISP path issue) and candidate is clean,
            // allow migration with a smaller score margin so cross-ISP congestion can escape cleanly.
            double requiredMargin = (liveMediaBad && (!candidate.UdpProbed || (candidate.UdpReachable && candidate.UdpLossPct < 2.0)))
                ? 15.0
                : 35.0;
            return candidate.Score + requiredMargin < current.Score;
        }

        private static async Task<string> TryFetchHealthJsonAsync(string url, int timeoutMs, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(url)) return "";
            try
            {
                return await Task.Run(delegate
                {
                    if (ct.IsCancellationRequested) return "";
                    var req = (HttpWebRequest)WebRequest.Create(url);
                    req.Method = "GET";
                    req.Proxy = null;
                    req.KeepAlive = false;
                    req.Timeout = timeoutMs;
                    req.ReadWriteTimeout = timeoutMs;
                    req.AllowAutoRedirect = false;
                    string authTok = Environment.GetEnvironmentVariable("BOBO_RELAY_AUTH_TOKEN");
                    if (!string.IsNullOrWhiteSpace(authTok))
                        req.Headers["X-BoBo-Relay-Token"] = authTok.Trim();
                    using (ct.Register(delegate { try { req.Abort(); } catch { } }))
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    {
                        if (resp.StatusCode != HttpStatusCode.OK) return "";
                        using (Stream s = resp.GetResponseStream())
                        using (var sr = new StreamReader(s, Encoding.UTF8))
                        {
                            char[] buf = new char[16 * 1024];
                            int n = sr.Read(buf, 0, buf.Length);
                            return n > 0 ? new string(buf, 0, n) : "";
                        }
                    }
                }, ct).ConfigureAwait(false);
            }
            catch
            {
                return "";
            }
        }

        private static double Clamp01(double v)
        {
            if (double.IsNaN(v) || v <= 0.0) return 0.0;
            if (v >= 1.0) return 1.0;
            return v;
        }

        private static bool ReadBool(IDictionary<string, object> d, string key, bool fallback)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return fallback;
            try { return Convert.ToBoolean(d[key], CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        private static int ReadInt(IDictionary<string, object> d, string key, int fallback)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return fallback;
            try { return Convert.ToInt32(d[key], CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        private static long ReadLong(IDictionary<string, object> d, string key, long fallback)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return fallback;
            try { return Convert.ToInt64(d[key], CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        private static double ReadDouble(IDictionary<string, object> d, string key, double fallback)
        {
            double v;
            return TryReadDouble(d, key, out v) ? v : fallback;
        }

        private static bool TryReadDouble(IDictionary<string, object> d, string key, out double val)
        {
            val = 0.0;
            if (d == null || !d.ContainsKey(key) || d[key] == null) return false;
            try
            {
                val = Convert.ToDouble(d[key], CultureInfo.InvariantCulture);
                return !double.IsNaN(val) && !double.IsInfinity(val);
            }
            catch
            {
                return false;
            }
        }

        private static string ReadString(IDictionary<string, object> d, string key, string fallback)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return fallback;
            return Convert.ToString(d[key], CultureInfo.InvariantCulture) ?? fallback;
        }
    }
}
