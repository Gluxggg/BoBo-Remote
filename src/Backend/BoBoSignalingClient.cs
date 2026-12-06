using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace DualRemote
{
    internal sealed class BoBoV8RegisterResult
    {
        internal bool Ok;
        internal int HttpStatus;
        internal string ObservedIp = "";
        internal int RelayTcpPort;
        internal int RelayUdpPort;
        internal int StunPort;
        internal string Error = "";
    }

    internal sealed class BoBoV8ResolvedPeer
    {
        internal bool Ok;
        internal int HttpStatus;
        internal string DeviceCode = "";
        internal string NodeId = "";
        internal string CertThumbprint = "";
        internal string DeviceName = "";
        internal string Platform = BoBoProtocol.PlatformWindows;
        internal List<string> Endpoints = new List<string>();
        internal List<string> StunEndpoints = new List<string>();
        internal string ObservedIp = "";
        internal int HostPort = BoBoProtocol.DefaultTcpPort;
        internal int RelayTcpPort;
        internal int RelayUdpPort;
        internal int StunPort;
        internal string Error = "";
    }

    internal sealed class BoBoV8PairTicket
    {
        internal bool Ok;
        internal int HttpStatus;
        internal string SessionToken = "";
        internal int RelayTcpPort;
        internal int RelayUdpPort;
        internal int StunPort;
        internal string Error = "";
    }

    internal sealed class BoBoV8PendingInvite
    {
        internal string SessionToken = "";
        internal string ControllerNodeId = "";
        internal List<string> ControllerEndpoints = new List<string>();
        internal long CreatedUnix;
    }

    /// <summary>
    /// BoBo V8 无账号多租户信令与动态中转房间客户端：
    /// - 仅用 9 位 BoBo 设备码与本地 RSA 证书指纹即可通过任意 V8 中转节点完成发现、STUN 候选交换与零配置双端 TCP/UDP 房间配对；
    /// - 完整保留端到端 TLS 1.2 + AES-128-GCM 加密，中转节点始终零明文访问。
    /// </summary>
    internal static class BoBoSignalingClient
    {
        private static readonly byte[] TcpRoomMagic = Encoding.ASCII.GetBytes("BOBOR8\r\n");
        private static readonly byte[] UdpRoomMagic = Encoding.ASCII.GetBytes("BOP8");

        private sealed class CircuitEntry
        {
            internal int ConsecutiveFailures;
            internal long OpenUntilUtcTicks;
        }

        private static readonly ConcurrentDictionary<string, CircuitEntry> circuitStates =
            new ConcurrentDictionary<string, CircuitEntry>(StringComparer.OrdinalIgnoreCase);

        static BoBoSignalingClient()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                if (ServicePointManager.DefaultConnectionLimit < 16)
                    ServicePointManager.DefaultConnectionLimit = 16;
            }
            catch { }
        }

        internal static void ResetCircuitBreakerForTest()
        {
            circuitStates.Clear();
        }

        internal static bool IsCircuitOpen(string baseUrl)
        {
            string key = NormalizeBaseUrl(baseUrl);
            if (string.IsNullOrEmpty(key)) return false;
            CircuitEntry ce;
            if (!circuitStates.TryGetValue(key, out ce) || ce == null) return false;
            return DateTime.UtcNow.Ticks < ce.OpenUntilUtcTicks;
        }

        private static void RecordOutcome(string baseUrl, int httpStatus, bool ok, int retryAfterSec = 0)
        {
            string key = NormalizeBaseUrl(baseUrl);
            if (string.IsNullOrEmpty(key)) return;
            if (ok)
            {
                CircuitEntry ignored;
                circuitStates.TryRemove(key, out ignored);
                return;
            }
            // Only trip circuit on transport/timeout (0), 429 rate-limit, or 5xx server failure; 404 means host is simply offline on this node
            bool hardFail = httpStatus == 0 || httpStatus == 429 || httpStatus >= 500;
            if (!hardFail) return;
            CircuitEntry ce = circuitStates.GetOrAdd(key, delegate { return new CircuitEntry(); });
            int fails = Interlocked.Increment(ref ce.ConsecutiveFailures);
            if (httpStatus == 429 || httpStatus == 503 || fails >= 2)
            {
                int cooldownSec = retryAfterSec > 0
                    ? Math.Min(120, retryAfterSec)
                    : Math.Min(60, 10 * Math.Min(6, fails));
                Interlocked.Exchange(ref ce.OpenUntilUtcTicks, DateTime.UtcNow.AddSeconds(cooldownSec).Ticks);
            }
        }

        internal static string DeriveBaseUrl(BoBoCustomRelay relay)
        {
            if (relay == null || string.IsNullOrWhiteSpace(relay.Host)) return "";
            if (!string.IsNullOrWhiteSpace(relay.HealthUrl))
            {
                Uri u;
                if (Uri.TryCreate(relay.HealthUrl.Trim(), UriKind.Absolute, out u) &&
                    (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
                {
                    return u.GetLeftPart(UriPartial.Authority);
                }
            }
            string host = relay.Host.Trim();
            if (host.IndexOf(':') >= 0 && !host.StartsWith("[", StringComparison.Ordinal))
                host = "[" + host + "]";
            if (relay.Port == 443)
                return "https://" + host;
            int port = relay.Port > 0 && relay.Port < 65535 ? (relay.Port + 1) : 49811;
            return "http://" + host + ":" + port;
        }

        /// <summary>
        /// Multi-node V8 resolve with staggered Happy Eyeballs parallel race + circuit-breaker failover:
        /// launches top healthy nodes with a tiny 120ms stagger (or immediately on fast 404/error) so one dead/slow
        /// primary relay never blocks resolution for 4 seconds; first verified match cancels remaining probes.
        /// </summary>
        internal static async Task<Tuple<BoBoCustomRelay, string, BoBoV8ResolvedPeer>> ResolveByCodeWithFailoverAsync(
            IList<BoBoCustomRelay> relays, string deviceCode, CancellationToken ct)
        {
            if (relays == null || relays.Count == 0)
                return Tuple.Create((BoBoCustomRelay)null, "", new BoBoV8ResolvedPeer { Ok = false, Error = "no relay configured" });

            var healthy = new List<Tuple<BoBoCustomRelay, string>>();
            var tripped = new List<Tuple<BoBoCustomRelay, string>>();
            var sorted = new List<BoBoCustomRelay>(relays);
            sorted.Sort(delegate(BoBoCustomRelay a, BoBoCustomRelay b)
            {
                double sa = (a != null && !double.IsInfinity(a.LastScore)) ? a.LastScore : (a != null && a.LastRttMs > 0 ? a.LastRttMs : 5000.0);
                double sb = (b != null && !double.IsInfinity(b.LastScore)) ? b.LastScore : (b != null && b.LastRttMs > 0 ? b.LastRttMs : 5000.0);
                return sa.CompareTo(sb);
            });
            for (int i = 0; i < sorted.Count; i++)
            {
                BoBoCustomRelay r = sorted[i];
                string bUrl = DeriveBaseUrl(r);
                if (string.IsNullOrEmpty(bUrl)) continue;
                if (IsCircuitOpen(bUrl)) tripped.Add(Tuple.Create(r, bUrl));
                else healthy.Add(Tuple.Create(r, bUrl));
            }
            // Try healthy nodes first; if all are tripped, give tripped nodes one fallback attempt
            List<Tuple<BoBoCustomRelay, string>> order = healthy.Count > 0 ? healthy : tripped;
            if (order.Count == 0)
                return Tuple.Create((BoBoCustomRelay)null, "", new BoBoV8ResolvedPeer { Ok = false, Error = "no valid relay url" });

            if (order.Count == 1)
            {
                BoBoV8ResolvedPeer single = await ResolveByCodeAsync(order[0].Item2, deviceCode, ct).ConfigureAwait(false);
                if (single != null && single.Ok && !string.IsNullOrEmpty(single.NodeId))
                {
                    order[0].Item1.ConsecutiveFailures = 0;
                    return Tuple.Create(order[0].Item1, order[0].Item2, single);
                }
                return Tuple.Create((BoBoCustomRelay)null, "", single ?? new BoBoV8ResolvedPeer { Ok = false, Error = "host offline" });
            }

            BoBoV8ResolvedPeer lastErr = new BoBoV8ResolvedPeer { Ok = false, Error = "host offline" };
            using (var raceCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var inFlight = new List<Task<Tuple<BoBoCustomRelay, string, BoBoV8ResolvedPeer>>>();
                int nextIdx = 0;

                Func<int, Task<Tuple<BoBoCustomRelay, string, BoBoV8ResolvedPeer>>> launchNode = delegate(int idx)
                {
                    BoBoCustomRelay cand = order[idx].Item1;
                    string url = order[idx].Item2;
                    return Task.Run(async delegate
                    {
                        BoBoV8ResolvedPeer p = await ResolveByCodeAsync(url, deviceCode, raceCts.Token).ConfigureAwait(false);
                        return Tuple.Create(cand, url, p);
                    });
                };

                inFlight.Add(launchNode(nextIdx++));
                while (inFlight.Count > 0 || nextIdx < order.Count)
                {
                    if (ct.IsCancellationRequested) break;

                    Task staggerDelay = (nextIdx < order.Count) ? Task.Delay(120, raceCts.Token) : null;
                    var waitList = new List<Task>(inFlight.Count + 1);
                    for (int i = 0; i < inFlight.Count; i++) waitList.Add(inFlight[i]);
                    if (staggerDelay != null) waitList.Add(staggerDelay);

                    Task done = await Task.WhenAny(waitList).ConfigureAwait(false);
                    if (done == staggerDelay)
                    {
                        if (nextIdx < order.Count && !ct.IsCancellationRequested)
                            inFlight.Add(launchNode(nextIdx++));
                        continue;
                    }

                    var typed = done as Task<Tuple<BoBoCustomRelay, string, BoBoV8ResolvedPeer>>;
                    if (typed != null)
                    {
                        inFlight.Remove(typed);
                        Tuple<BoBoCustomRelay, string, BoBoV8ResolvedPeer> outcome = null;
                        try { outcome = await typed.ConfigureAwait(false); } catch { }
                        if (outcome != null && outcome.Item3 != null && outcome.Item3.Ok && !string.IsNullOrEmpty(outcome.Item3.NodeId))
                        {
                            outcome.Item1.ConsecutiveFailures = 0;
                            try { raceCts.Cancel(); } catch { }
                            return outcome;
                        }
                        if (outcome != null && outcome.Item3 != null) lastErr = outcome.Item3;
                        // Immediate launch of next node if current finished fast with miss/error
                        if (nextIdx < order.Count && inFlight.Count < 4 && !ct.IsCancellationRequested)
                            inFlight.Add(launchNode(nextIdx++));
                    }
                }
            }
            return Tuple.Create((BoBoCustomRelay)null, "", lastErr);
        }

        internal static async Task<Tuple<string, BoBoV8PairTicket>> RequestPairSessionWithFailoverAsync(
            IList<string> baseUrls,
            string deviceCode,
            string controllerNodeId,
            List<string> controllerEndpoints,
            CancellationToken ct)
        {
            if (baseUrls == null || baseUrls.Count == 0)
                return Tuple.Create("", new BoBoV8PairTicket { Ok = false, Error = "no relay url" });
            var healthy = new List<string>();
            var tripped = new List<string>();
            for (int i = 0; i < baseUrls.Count; i++)
            {
                string u = NormalizeBaseUrl(baseUrls[i]);
                if (string.IsNullOrEmpty(u)) continue;
                if (IsCircuitOpen(u)) tripped.Add(u);
                else healthy.Add(u);
            }
            List<string> order = healthy.Count > 0 ? healthy : tripped;
            BoBoV8PairTicket last = new BoBoV8PairTicket { Ok = false, Error = "pair failed" };
            for (int i = 0; i < order.Count; i++)
            {
                if (ct.IsCancellationRequested) break;
                BoBoV8PairTicket t = await RequestPairSessionAsync(order[i], deviceCode, controllerNodeId, controllerEndpoints, ct).ConfigureAwait(false);
                if (t != null && t.Ok && !string.IsNullOrEmpty(t.SessionToken))
                    return Tuple.Create(order[i], t);
                if (t != null) last = t;
            }
            return Tuple.Create("", last);
        }

        internal static async Task<Tuple<bool, string, string>> RegisterHostAsync(
            string baseUrl,
            string deviceCode,
            string nodeId,
            string certThumbprint,
            string deviceName,
            List<string> endpoints,
            List<string> stunEndpoints,
            int hostPort,
            CancellationToken ct)
        {
            BoBoV8RegisterResult r = await RegisterHostExAsync(
                baseUrl, deviceCode, nodeId, certThumbprint, deviceName, endpoints, stunEndpoints, hostPort, ct).ConfigureAwait(false);
            return Tuple.Create(r.Ok, r.ObservedIp, r.Error);
        }

        internal static async Task<BoBoV8RegisterResult> RegisterHostExAsync(
            string baseUrl,
            string deviceCode,
            string nodeId,
            string certThumbprint,
            string deviceName,
            List<string> endpoints,
            List<string> stunEndpoints,
            int hostPort,
            CancellationToken ct)
        {
            var rr = new BoBoV8RegisterResult();
            string url = NormalizeBaseUrl(baseUrl) + "/v8/register";
            var payload = new Dictionary<string, object>();
            payload["deviceCode"] = (deviceCode ?? "").Replace(" ", "");
            payload["nodeId"] = nodeId ?? "";
            payload["certThumbprint"] = (certThumbprint ?? "").ToUpperInvariant();
            payload["deviceName"] = deviceName ?? "";
            payload["platform"] = BoBoProtocol.PlatformWindows;
            payload["endpoints"] = endpoints ?? new List<string>();
            payload["stunEndpoints"] = stunEndpoints ?? new List<string>();
            payload["hostPort"] = hostPort > 0 ? hostPort : BoBoProtocol.DefaultTcpPort;

            Tuple<int, Dictionary<string, object>, string> res = await PostJsonAsync(url, payload, 4000, ct).ConfigureAwait(false);
            rr.HttpStatus = res.Item1;
            if (res.Item1 == 200 && res.Item2 != null && BoBoProtocol.GetBool(res.Item2, "ok", false))
            {
                rr.Ok = true;
                rr.ObservedIp = BoBoProtocol.GetStr(res.Item2, "observedIp", "");
                rr.RelayTcpPort = BoBoProtocol.GetInt(res.Item2, "relayTcpPort", 0);
                rr.RelayUdpPort = BoBoProtocol.GetInt(res.Item2, "relayUdpPort", 0);
                rr.StunPort = BoBoProtocol.GetInt(res.Item2, "stunPort", 0);
                return rr;
            }
            string err = res.Item2 != null ? BoBoProtocol.GetStr(res.Item2, "error", res.Item3) : res.Item3;
            rr.Error = string.IsNullOrEmpty(err) ? ("HTTP " + res.Item1) : err;
            return rr;
        }

        internal static async Task<BoBoV8ResolvedPeer> ResolveByCodeAsync(string baseUrl, string deviceCode, CancellationToken ct)
        {
            var result = new BoBoV8ResolvedPeer();
            string cleanCode = (deviceCode ?? "").Replace(" ", "").Trim();
            string url = NormalizeBaseUrl(baseUrl) + "/v8/resolve?code=" + Uri.EscapeDataString(cleanCode);
            Tuple<int, Dictionary<string, object>, string> res = await GetJsonAsync(url, 4000, ct).ConfigureAwait(false);
            result.HttpStatus = res.Item1;
            if (res.Item1 == 200 && res.Item2 != null && BoBoProtocol.GetBool(res.Item2, "ok", false))
            {
                RecordOutcome(baseUrl, 200, true);
                result.Ok = true;
                result.DeviceCode = BoBoProtocol.GetStr(res.Item2, "deviceCode", cleanCode);
                result.NodeId = BoBoProtocol.GetStr(res.Item2, "nodeId", "");
                result.CertThumbprint = BoBoProtocol.GetStr(res.Item2, "certThumbprint", "").ToUpperInvariant();
                result.DeviceName = BoBoProtocol.GetStr(res.Item2, "deviceName", "");
                result.Platform = BoBoProtocol.GetStr(res.Item2, "platform", BoBoProtocol.PlatformWindows);
                result.Endpoints = BoBoProtocol.ParseStringList(res.Item2, "endpoints");
                result.StunEndpoints = BoBoProtocol.ParseStringList(res.Item2, "stunEndpoints");
                result.ObservedIp = BoBoProtocol.GetStr(res.Item2, "observedIp", "");
                result.HostPort = BoBoProtocol.GetInt(res.Item2, "hostPort", BoBoProtocol.DefaultTcpPort);
                result.RelayTcpPort = BoBoProtocol.GetInt(res.Item2, "relayTcpPort", 0);
                result.RelayUdpPort = BoBoProtocol.GetInt(res.Item2, "relayUdpPort", 0);
                result.StunPort = BoBoProtocol.GetInt(res.Item2, "stunPort", 0);
                return result;
            }
            int retrySec = res.Item2 != null ? BoBoProtocol.GetInt(res.Item2, "retryAfterS", 0) : 0;
            RecordOutcome(baseUrl, res.Item1, false, retrySec);
            result.Error = res.Item2 != null ? BoBoProtocol.GetStr(res.Item2, "error", res.Item3) : res.Item3;
            return result;
        }

        internal static async Task<BoBoV8PairTicket> RequestPairSessionAsync(
            string baseUrl,
            string deviceCode,
            string controllerNodeId,
            List<string> controllerEndpoints,
            CancellationToken ct)
        {
            var ticket = new BoBoV8PairTicket();
            string url = NormalizeBaseUrl(baseUrl) + "/v8/pair-session";
            var payload = new Dictionary<string, object>();
            payload["deviceCode"] = (deviceCode ?? "").Replace(" ", "").Trim();
            payload["controllerNodeId"] = controllerNodeId ?? "";
            payload["controllerEndpoints"] = controllerEndpoints ?? new List<string>();
            Tuple<int, Dictionary<string, object>, string> res = await PostJsonAsync(url, payload, 4000, ct).ConfigureAwait(false);
            ticket.HttpStatus = res.Item1;
            if (res.Item1 == 200 && res.Item2 != null && BoBoProtocol.GetBool(res.Item2, "ok", false))
            {
                RecordOutcome(baseUrl, 200, true);
                ticket.Ok = true;
                ticket.SessionToken = BoBoProtocol.GetStr(res.Item2, "sessionToken", "");
                ticket.RelayTcpPort = BoBoProtocol.GetInt(res.Item2, "relayTcpPort", 0);
                ticket.RelayUdpPort = BoBoProtocol.GetInt(res.Item2, "relayUdpPort", 0);
                ticket.StunPort = BoBoProtocol.GetInt(res.Item2, "stunPort", 0);
                return ticket;
            }
            int retrySec = res.Item2 != null ? BoBoProtocol.GetInt(res.Item2, "retryAfterS", 0) : 0;
            RecordOutcome(baseUrl, res.Item1, false, retrySec);
            ticket.Error = res.Item2 != null ? BoBoProtocol.GetStr(res.Item2, "error", res.Item3) : res.Item3;
            return ticket;
        }

        internal static async Task<Tuple<int, List<BoBoV8PendingInvite>>> PollPendingSessionsExAsync(
            string baseUrl,
            string deviceCode,
            string nodeId,
            string certThumbprint,
            int waitMs,
            CancellationToken ct)
        {
            var list = new List<BoBoV8PendingInvite>();
            int clampedWait = Math.Max(0, Math.Min(2500, waitMs));
            string url = NormalizeBaseUrl(baseUrl)
                + "/v8/poll?code=" + Uri.EscapeDataString((deviceCode ?? "").Replace(" ", "").Trim())
                + "&nodeId=" + Uri.EscapeDataString(nodeId ?? "")
                + "&thumbprint=" + Uri.EscapeDataString((certThumbprint ?? "").ToUpperInvariant())
                + "&waitMs=" + clampedWait;
            Tuple<int, Dictionary<string, object>, string> res = await GetJsonAsync(url, clampedWait + 3000, ct).ConfigureAwait(false);
            if (res.Item1 == 200 && res.Item2 != null && BoBoProtocol.GetBool(res.Item2, "ok", false))
            {
                object arrObj;
                if (res.Item2.TryGetValue("pendingSessions", out arrObj))
                {
                    var items = arrObj as System.Collections.IEnumerable;
                    if (items != null)
                    {
                        foreach (object item in items)
                        {
                            var d = item as Dictionary<string, object>;
                            if (d == null) continue;
                            string tok = BoBoProtocol.GetStr(d, "sessionToken", "");
                            if (string.IsNullOrEmpty(tok)) continue;
                            list.Add(new BoBoV8PendingInvite
                            {
                                SessionToken = tok,
                                ControllerNodeId = BoBoProtocol.GetStr(d, "controllerNodeId", ""),
                                ControllerEndpoints = BoBoProtocol.ParseStringList(d, "controllerEndpoints"),
                                CreatedUnix = BoBoProtocol.GetInt(d, "createdUnix", 0)
                            });
                        }
                    }
                }
            }
            return Tuple.Create(res.Item1, list);
        }

        internal static async Task<List<BoBoV8PendingInvite>> PollPendingSessionsAsync(
            string baseUrl,
            string deviceCode,
            string nodeId,
            string certThumbprint,
            int waitMs,
            CancellationToken ct)
        {
            Tuple<int, List<BoBoV8PendingInvite>> r = await PollPendingSessionsExAsync(
                baseUrl, deviceCode, nodeId, certThumbprint, waitMs, ct).ConfigureAwait(false);
            return r.Item2;
        }

        internal static async Task<TcpClient> ConnectTcpRoomAsync(
            string relayHost, int relayTcpPort, string sessionToken, bool isHost, CancellationToken ct)
        {
            var tcp = new TcpClient();
            try
            {
                await ConnectTcpRoomOnClientAsync(tcp, relayHost, relayTcpPort, sessionToken, isHost, ct).ConfigureAwait(false);
                return tcp;
            }
            catch
            {
                try { tcp.Close(); } catch { }
                throw;
            }
        }

        internal static async Task ConnectTcpRoomOnClientAsync(
            TcpClient tcp, string relayHost, int relayTcpPort, string sessionToken, bool isHost, CancellationToken ct)
        {
            tcp.NoDelay = true;
            using (ct.Register(delegate { try { tcp.Close(); } catch { } }))
            {
                await tcp.ConnectAsync(relayHost, relayTcpPort).ConfigureAwait(false);
                NetworkStream ns = tcp.GetStream();
                string line = "{\"token\":\"" + sessionToken + "\",\"role\":\"" + (isHost ? "host" : "client") + "\"}\n";
                byte[] lineBytes = Encoding.UTF8.GetBytes(line);
                await ns.WriteAsync(TcpRoomMagic, 0, TcpRoomMagic.Length, ct).ConfigureAwait(false);
                await ns.WriteAsync(lineBytes, 0, lineBytes.Length, ct).ConfigureAwait(false);
                await ns.FlushAsync(ct).ConfigureAwait(false);

                byte[] ack = new byte[3];
                int got = 0;
                while (got < 3)
                {
                    int n = await ns.ReadAsync(ack, got, 3 - got, ct).ConfigureAwait(false);
                    if (n <= 0) throw new IOException("V8 relay room closed before pairing ack");
                    got += n;
                }
                if (ack[0] != (byte)'O' || ack[1] != (byte)'K' || ack[2] != (byte)'\n')
                {
                    throw new IOException("V8 relay room rejected token or timed out");
                }
            }
        }

        internal static byte[] TryBuildBop8Header(string sessionTokenHex, bool isHost)
        {
            if (string.IsNullOrEmpty(sessionTokenHex) || sessionTokenHex.Length != 32) return null;
            try
            {
                byte[] hdr = new byte[21];
                Buffer.BlockCopy(UdpRoomMagic, 0, hdr, 0, 4);
                for (int i = 0; i < 16; i++)
                    hdr[4 + i] = Convert.ToByte(sessionTokenHex.Substring(i * 2, 2), 16);
                hdr[20] = (byte)(isHost ? 1 : 2);
                return hdr;
            }
            catch { return null; }
        }

        internal static byte[] PrependHeader(byte[] header, byte[] payload, int length)
        {
            int bodyLen = (payload != null && length > 0) ? Math.Min(length, payload.Length) : 0;
            byte[] outBuf = new byte[header.Length + bodyLen];
            Buffer.BlockCopy(header, 0, outBuf, 0, header.Length);
            if (bodyLen > 0) Buffer.BlockCopy(payload, 0, outBuf, header.Length, bodyLen);
            return outBuf;
        }

        internal static bool SameEndPoint(IPEndPoint a, IPEndPoint b)
        {
            if (a == null || b == null || a.Port != b.Port) return false;
            IPAddress ia = a.Address != null && a.Address.IsIPv4MappedToIPv6 ? a.Address.MapToIPv4() : a.Address;
            IPAddress ib = b.Address != null && b.Address.IsIPv4MappedToIPv6 ? b.Address.MapToIPv4() : b.Address;
            return ia != null && ib != null && ia.Equals(ib);
        }

        internal static byte[] BuildBop8UdpPacket(string sessionTokenHex, bool isHost, byte[] payload)
        {
            if (string.IsNullOrEmpty(sessionTokenHex) || sessionTokenHex.Length != 32)
                throw new ArgumentException("sessionTokenHex must be 32 hex chars", "sessionTokenHex");
            int bodyLen = payload != null ? payload.Length : 0;
            byte[] pkt = new byte[21 + bodyLen];
            Buffer.BlockCopy(UdpRoomMagic, 0, pkt, 0, 4);
            for (int i = 0; i < 16; i++)
            {
                pkt[4 + i] = Convert.ToByte(sessionTokenHex.Substring(i * 2, 2), 16);
            }
            pkt[20] = (byte)(isHost ? 1 : 2);
            if (bodyLen > 0) Buffer.BlockCopy(payload, 0, pkt, 21, bodyLen);
            return pkt;
        }

        private static string NormalizeBaseUrl(string baseUrl)
        {
            string u = (baseUrl ?? "").Trim();
            while (u.EndsWith("/", StringComparison.Ordinal)) u = u.Substring(0, u.Length - 1);
            return u;
        }

        private static async Task<Tuple<int, Dictionary<string, object>, string>> GetJsonAsync(string url, int timeoutMs, CancellationToken ct)
        {
            return await SendHttpJsonAsync("GET", url, null, timeoutMs, ct).ConfigureAwait(false);
        }

        private static async Task<Tuple<int, Dictionary<string, object>, string>> PostJsonAsync(string url, Dictionary<string, object> body, int timeoutMs, CancellationToken ct)
        {
            return await SendHttpJsonAsync("POST", url, body, timeoutMs, ct).ConfigureAwait(false);
        }

        private static async Task<Tuple<int, Dictionary<string, object>, string>> SendHttpJsonAsync(
            string method, string url, Dictionary<string, object> body, int timeoutMs, CancellationToken ct)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = method;
                req.Timeout = Math.Max(1000, timeoutMs);
                req.ReadWriteTimeout = Math.Max(1000, timeoutMs);
                req.Proxy = null;
                req.KeepAlive = true;
                req.ServicePoint.Expect100Continue = false;
                req.ServicePoint.ConnectionLeaseTimeout = 60000;
                string authTok = Environment.GetEnvironmentVariable("BOBO_RELAY_AUTH_TOKEN");
                if (!string.IsNullOrWhiteSpace(authTok))
                    req.Headers["X-BoBo-Relay-Token"] = authTok.Trim();
                using (ct.Register(delegate { try { req.Abort(); } catch { } }))
                {
                    if (body != null)
                    {
                        var ser = new JavaScriptSerializer();
                        byte[] raw = Encoding.UTF8.GetBytes(ser.Serialize(body));
                        req.ContentType = "application/json; charset=utf-8";
                        req.ContentLength = raw.Length;
                        using (Stream rs = await req.GetRequestStreamAsync().ConfigureAwait(false))
                        {
                            await rs.WriteAsync(raw, 0, raw.Length, ct).ConfigureAwait(false);
                        }
                    }
                    HttpWebResponse resp = null;
                    int statusCode = 0;
                    try
                    {
                        resp = (HttpWebResponse)await req.GetResponseAsync().ConfigureAwait(false);
                        statusCode = (int)resp.StatusCode;
                    }
                    catch (WebException wex)
                    {
                        resp = wex.Response as HttpWebResponse;
                        if (resp == null) return Tuple.Create(0, (Dictionary<string, object>)null, wex.Message);
                        statusCode = (int)resp.StatusCode;
                    }
                    using (resp)
                    using (Stream st = resp.GetResponseStream())
                    using (var sr = new StreamReader(st, Encoding.UTF8))
                    {
                        string text = await sr.ReadToEndAsync().ConfigureAwait(false);
                        Dictionary<string, object> parsed = null;
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            try
                            {
                                var ser = new JavaScriptSerializer();
                                parsed = ser.Deserialize<Dictionary<string, object>>(text);
                            }
                            catch { }
                        }
                        return Tuple.Create(statusCode, parsed, text);
                    }
                }
            }
            catch (Exception ex)
            {
                return Tuple.Create(0, (Dictionary<string, object>)null, ex.Message);
            }
        }
    }
}
