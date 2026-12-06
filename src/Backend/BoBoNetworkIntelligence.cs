using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace DualRemote
{
    internal enum BoBoEndpointCategory
    {
        Lan = 0,
        DirectIPv6 = 1,
        DirectIPv4 = 2,
        Tailnet = 3,
        V8Relay = 4,
        CustomRelay = 5
    }

    internal sealed class BoBoEndpointCandidate
    {
        internal string Host = "";
        internal int Port = BoBoProtocol.DefaultTcpPort;
        internal BoBoEndpointCategory Category = BoBoEndpointCategory.DirectIPv4;
        internal int StaggerDelayMs;
        internal int ProbeTimeoutMs = 4000;
        internal string V8RelayBaseUrl = "";
        internal string V8TargetDeviceCode = "";
        internal BoBoCustomRelay Relay;
        internal BoBoRelayProbeSnapshot RelaySnapshot;
        internal bool AllowLegacyFallbackOnV8Miss;

        internal bool IsRelay
        {
            get { return Category == BoBoEndpointCategory.V8Relay || Category == BoBoEndpointCategory.CustomRelay; }
        }

        internal bool IsDirect
        {
            get
            {
                return Category == BoBoEndpointCategory.Lan
                    || Category == BoBoEndpointCategory.DirectIPv6
                    || Category == BoBoEndpointCategory.DirectIPv4;
            }
        }

        internal int PreferenceTier
        {
            get
            {
                switch (Category)
                {
                    case BoBoEndpointCategory.Lan: return 0;
                    case BoBoEndpointCategory.DirectIPv6: return 1;
                    case BoBoEndpointCategory.DirectIPv4: return 1;
                    case BoBoEndpointCategory.Tailnet: return 2;
                    default: return 3;
                }
            }
        }
    }

    internal sealed class BoBoEndpointRaceResult
    {
        internal BoBoEndpointCandidate Winner;
        internal BoBoHostProbeResult Probe;
        internal int TriedCount;
        internal double ElapsedMs;
        internal int IdentityConflictCount;
        internal bool AnyTransientFailure;
        internal BoBoHostProbeResult LastProbe;
        internal string LastError = "";
    }

    internal sealed class BoBoPeerPathHint
    {
        internal BoBoEndpointCategory LastWinningCategory = BoBoEndpointCategory.DirectIPv4;
        internal string LastWinningEndpoint = "";
        internal string LastWinningRelayId = "";
        internal bool LastObservedUdpBlocked;
        internal double LastRttMs;
        internal long UpdatedUtcTicks;
    }

    internal enum BoBoNetworkActionKind
    {
        Hold = 0,
        SwitchUdpCandidate = 1,
        FallbackToTcp = 2,
        MigrateRelay = 3,
        EscalateDirectToRelay = 4,
        ProbeUdpRecovery = 5
    }

    internal struct BoBoNetworkRuntimeInput
    {
        internal bool UdpActive { get; set; }
        internal bool UdpBlocked { get; set; }
        internal double UdpSilenceMs { get; set; }
        internal double RttMs { get; set; }
        internal double JitterMs { get; set; }
        internal double LossPct { get; set; }
        internal double OwdQueueMs { get; set; }
        internal BoBoBweState BweState { get; set; }
        internal BoBoLossClass BweLossClass { get; set; }
        internal bool IsRelayRoute { get; set; }
        internal bool HasHealthyBackupRelay { get; set; }
        internal BoBoRelayProbeSnapshot CurrentRelaySnap { get; set; }
        internal BoBoRelayProbeSnapshot BestAlternateRelaySnap { get; set; }
        internal BoBoRelaySelectionMode RelaySelectionMode { get; set; }
        internal BoBoUdpPathDecision UdpSelectorDecision { get; set; }
    }

    internal struct BoBoNetworkDecision
    {
        internal BoBoNetworkActionKind Action;
        internal uint TargetUdpProbeId;
        internal BoBoRelayProbeSnapshot TargetRelay;
        internal string Reason;
    }

    /// <summary>
    /// 统一网络智能调度层（Network Intelligence Layer）：
    /// 1. Happy Eyeballs 分级错峰竞速（LAN → 直连 IPv6/IPv4 → Tailnet → V8/自建中继），把多候选串行超时从 10~25s 压缩至亚秒级；
    /// 2. 对端历史路径记忆（线程安全有界缓存），二次连接直接加速最优路径；
    /// 3. 运行时统一决策引擎，联合 UDP Path Quality Selector、Relay Scheduler、BWE v9 与 TCP 回退统一输出切路/迁移/回退动作。
    /// </summary>
    internal static class BoBoNetworkIntelligence
    {
        private const int MaxPeerHints = 128;
        private const int PeerHintTtlMinutes = 20;
        private const int DirectPreferenceGraceMs = 140;

        private static readonly ConcurrentDictionary<string, BoBoPeerPathHint> peerHints =
            new ConcurrentDictionary<string, BoBoPeerPathHint>(StringComparer.OrdinalIgnoreCase);

        internal static void ResetPeerMemoryForTest()
        {
            peerHints.Clear();
        }

        internal static BoBoEndpointCategory ClassifyHost(string host, bool isCustomRelay, bool isV8Room)
        {
            if (isV8Room) return BoBoEndpointCategory.V8Relay;
            if (isCustomRelay) return BoBoEndpointCategory.CustomRelay;
            string h = (host ?? "").Trim();
            if (Tailscale.IsTailnetAddress(h)) return BoBoEndpointCategory.Tailnet;
            if (BoBoProtocol.IsPrivateLanIp(h)) return BoBoEndpointCategory.Lan;
            IPAddress ip;
            if (IPAddress.TryParse(h, out ip))
            {
                if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
                if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
                    return BoBoEndpointCategory.DirectIPv6;
                if (IPAddress.IsLoopback(ip) || BoBoNatTraversal.IsPrivateLanIPv4(ip))
                    return BoBoEndpointCategory.Lan;
            }
            return BoBoEndpointCategory.DirectIPv4;
        }

        internal static int DefaultStaggerMs(BoBoEndpointCategory category, BoBoPeerPathHint hint)
        {
            bool hintWasRelay = hint != null
                && (hint.LastWinningCategory == BoBoEndpointCategory.V8Relay
                    || hint.LastWinningCategory == BoBoEndpointCategory.CustomRelay);
            switch (category)
            {
                case BoBoEndpointCategory.Lan: return 0;
                case BoBoEndpointCategory.DirectIPv6: return 70;
                case BoBoEndpointCategory.DirectIPv4: return 90;
                case BoBoEndpointCategory.Tailnet: return hintWasRelay ? 120 : 180;
                case BoBoEndpointCategory.V8Relay: return hintWasRelay ? 40 : 300;
                case BoBoEndpointCategory.CustomRelay: return hintWasRelay ? 60 : 340;
                default: return 100;
            }
        }

        internal static void RecordPeerWin(
            string peerKey,
            BoBoEndpointCategory category,
            string endpoint,
            string relayId,
            double rttMs,
            bool udpBlocked = false)
        {
            string key = (peerKey ?? "").Trim();
            if (key.Length == 0) return;
            if (peerHints.Count >= MaxPeerHints && !peerHints.ContainsKey(key))
            {
                long oldestTicks = long.MaxValue;
                string oldestKey = null;
                foreach (KeyValuePair<string, BoBoPeerPathHint> kv in peerHints)
                {
                    if (kv.Value != null && kv.Value.UpdatedUtcTicks < oldestTicks)
                    {
                        oldestTicks = kv.Value.UpdatedUtcTicks;
                        oldestKey = kv.Key;
                    }
                }
                if (oldestKey != null)
                {
                    BoBoPeerPathHint removed;
                    peerHints.TryRemove(oldestKey, out removed);
                }
            }
            peerHints[key] = new BoBoPeerPathHint
            {
                LastWinningCategory = category,
                LastWinningEndpoint = endpoint ?? "",
                LastWinningRelayId = relayId ?? "",
                LastObservedUdpBlocked = udpBlocked,
                LastRttMs = rttMs,
                UpdatedUtcTicks = DateTime.UtcNow.Ticks
            };
        }

        internal static BoBoPeerPathHint TryGetPeerHint(string peerKey)
        {
            string key = (peerKey ?? "").Trim();
            if (key.Length == 0) return null;
            BoBoPeerPathHint hint;
            if (!peerHints.TryGetValue(key, out hint) || hint == null) return null;
            long ageTicks = DateTime.UtcNow.Ticks - hint.UpdatedUtcTicks;
            if (ageTicks < 0 || ageTicks > TimeSpan.FromMinutes(PeerHintTtlMinutes).Ticks)
            {
                BoBoPeerPathHint ignored;
                peerHints.TryRemove(key, out ignored);
                return null;
            }
            return hint;
        }

        /// <summary>
        /// Happy Eyeballs 分级错峰并行竞速：
        /// - 同级/高优直连先发，中继按错峰时延自动并跑，前序快失败立即无等待补位下一候选；
        /// - 若中继先返回但有直连仍在途，给予 140ms 直连优胜宽限期，兼顾秒连与最高 P2P 直连率；
        /// - 任一通过身份锁校验的候选胜出后，立即取消其余在途探测。
        /// </summary>
        internal static async Task<BoBoEndpointRaceResult> RaceEndpointsAsync(
            IList<BoBoEndpointCandidate> candidates,
            Func<BoBoEndpointCandidate, CancellationToken, Task<BoBoHostProbeResult>> probeFunc,
            CancellationToken ct)
        {
            var res = new BoBoEndpointRaceResult();
            if (candidates == null || candidates.Count == 0 || probeFunc == null) return res;

            var sw = Stopwatch.StartNew();
            var ordered = new List<BoBoEndpointCandidate>(candidates.Count);
            for (int i = 0; i < candidates.Count; i++)
            {
                if (candidates[i] != null && !string.IsNullOrWhiteSpace(candidates[i].Host))
                    ordered.Add(candidates[i]);
            }
            if (ordered.Count == 0) return res;

            ordered.Sort(delegate(BoBoEndpointCandidate a, BoBoEndpointCandidate b)
            {
                int sc = a.StaggerDelayMs.CompareTo(b.StaggerDelayMs);
                if (sc != 0) return sc;
                return a.PreferenceTier.CompareTo(b.PreferenceTier);
            });

            // Normalize stagger relative to earliest candidate so at least one candidate launches at t=0ms
            int minStagger = ordered[0].StaggerDelayMs;
            if (minStagger > 0)
            {
                for (int i = 0; i < ordered.Count; i++)
                    ordered[i].StaggerDelayMs = Math.Max(0, ordered[i].StaggerDelayMs - minStagger);
            }

            if (ordered.Count == 1)
            {
                res.TriedCount = 1;
                BoBoHostProbeResult singleProbe = null;
                try { singleProbe = await probeFunc(ordered[0], ct).ConfigureAwait(false); }
                catch (Exception ex) { singleProbe = new BoBoHostProbeResult { Error = ex.Message }; }
                sw.Stop();
                res.ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
                res.LastProbe = singleProbe;
                if (singleProbe != null && singleProbe.TransientFailure) res.AnyTransientFailure = true;
                if (singleProbe != null && singleProbe.IdentityConflict) res.IdentityConflictCount = 1;
                if (singleProbe != null && singleProbe.Reachable && singleProbe.IsBoBoHost && !singleProbe.IdentityConflict)
                {
                    res.Winner = ordered[0];
                    res.Probe = singleProbe;
                }
                else if (singleProbe != null)
                {
                    res.LastError = singleProbe.Error ?? "";
                }
                return res;
            }

            using (var raceCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var inFlight = new List<Tuple<BoBoEndpointCandidate, Task<BoBoHostProbeResult>>>();
                int nextIdx = 0;
                BoBoEndpointCandidate pendingRelayWinner = null;
                BoBoHostProbeResult pendingRelayProbe = null;
                long relayGraceDeadlineMs = -1;

                Action launchNext = delegate
                {
                    if (nextIdx >= ordered.Count || raceCts.IsCancellationRequested) return;
                    BoBoEndpointCandidate cand = ordered[nextIdx++];
                    res.TriedCount++;
                    Task<BoBoHostProbeResult> task = Task.Run(async delegate
                    {
                        try
                        {
                            return await probeFunc(cand, raceCts.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            return new BoBoHostProbeResult { Error = "canceled" };
                        }
                        catch (Exception ex)
                        {
                            return new BoBoHostProbeResult { Error = ex.Message };
                        }
                    });
                    inFlight.Add(Tuple.Create(cand, task));
                };

                // Launch all t=0 candidates immediately
                launchNext();
                while (nextIdx < ordered.Count && ordered[nextIdx].StaggerDelayMs <= 0 && inFlight.Count < 4)
                    launchNext();

                while (inFlight.Count > 0 || (nextIdx < ordered.Count && pendingRelayWinner == null))
                {
                    if (ct.IsCancellationRequested) break;

                    // If a relay already won, check whether any higher-priority direct candidate is still in-flight
                    if (pendingRelayWinner != null)
                    {
                        bool anyBetterInFlight = false;
                        for (int i = 0; i < inFlight.Count; i++)
                        {
                            if (inFlight[i].Item1.PreferenceTier < pendingRelayWinner.PreferenceTier)
                            {
                                anyBetterInFlight = true;
                                break;
                            }
                        }
                        long nowMs = sw.ElapsedMilliseconds;
                        if (!anyBetterInFlight || nowMs >= relayGraceDeadlineMs)
                        {
                            res.Winner = pendingRelayWinner;
                            res.Probe = pendingRelayProbe;
                            try { raceCts.Cancel(); } catch { }
                            break;
                        }
                    }

                    var waitTasks = new List<Task>(inFlight.Count + 2);
                    for (int i = 0; i < inFlight.Count; i++) waitTasks.Add(inFlight[i].Item2);

                    Task staggerTimer = null;
                    if (pendingRelayWinner == null && nextIdx < ordered.Count && inFlight.Count < 6)
                    {
                        int waitMs = Math.Max(0, ordered[nextIdx].StaggerDelayMs - (int)sw.ElapsedMilliseconds);
                        if (waitMs == 0)
                        {
                            launchNext();
                            continue;
                        }
                        staggerTimer = Task.Delay(waitMs, raceCts.Token);
                        waitTasks.Add(staggerTimer);
                    }

                    Task graceTimer = null;
                    if (pendingRelayWinner != null)
                    {
                        int remGrace = (int)Math.Max(1, relayGraceDeadlineMs - sw.ElapsedMilliseconds);
                        graceTimer = Task.Delay(remGrace, raceCts.Token);
                        waitTasks.Add(graceTimer);
                    }

                    Task done = await Task.WhenAny(waitTasks).ConfigureAwait(false);
                    if (done == graceTimer)
                    {
                        res.Winner = pendingRelayWinner;
                        res.Probe = pendingRelayProbe;
                        try { raceCts.Cancel(); } catch { }
                        break;
                    }
                    if (done == staggerTimer)
                    {
                        launchNext();
                        continue;
                    }

                    int doneIdx = -1;
                    for (int i = 0; i < inFlight.Count; i++)
                    {
                        if (inFlight[i].Item2 == done) { doneIdx = i; break; }
                    }
                    if (doneIdx < 0) continue;

                    BoBoEndpointCandidate doneCand = inFlight[doneIdx].Item1;
                    Task<BoBoHostProbeResult> doneTask = inFlight[doneIdx].Item2;
                    inFlight.RemoveAt(doneIdx);

                    BoBoHostProbeResult probeRes = null;
                    try { probeRes = await doneTask.ConfigureAwait(false); } catch { }
                    if (probeRes != null)
                    {
                        res.LastProbe = probeRes;
                        if (probeRes.TransientFailure) res.AnyTransientFailure = true;
                        if (!string.IsNullOrEmpty(probeRes.Error)) res.LastError = probeRes.Error;
                        if (probeRes.IdentityConflict)
                        {
                            res.IdentityConflictCount++;
                            continue;
                        }
                        if (probeRes.Reachable && probeRes.IsBoBoHost)
                        {
                            if (!doneCand.IsRelay)
                            {
                                // Direct / LAN / Tailnet always wins immediately over pending relay or other direct paths
                                res.Winner = doneCand;
                                res.Probe = probeRes;
                                try { raceCts.Cancel(); } catch { }
                                break;
                            }
                            if (pendingRelayWinner == null)
                            {
                                bool directStillRacing = false;
                                for (int k = 0; k < inFlight.Count; k++)
                                {
                                    if (inFlight[k].Item1.PreferenceTier < doneCand.PreferenceTier)
                                    {
                                        directStillRacing = true;
                                        break;
                                    }
                                }
                                if (!directStillRacing)
                                {
                                    res.Winner = doneCand;
                                    res.Probe = probeRes;
                                    try { raceCts.Cancel(); } catch { }
                                    break;
                                }
                                pendingRelayWinner = doneCand;
                                pendingRelayProbe = probeRes;
                                relayGraceDeadlineMs = sw.ElapsedMilliseconds + DirectPreferenceGraceMs;
                            }
                            continue;
                        }
                    }

                    // Fast failure: immediately promote next candidate without waiting full stagger delay
                    if (pendingRelayWinner == null && nextIdx < ordered.Count && inFlight.Count < 6)
                    {
                        launchNext();
                    }
                }

                if (res.Winner == null && pendingRelayWinner != null)
                {
                    res.Winner = pendingRelayWinner;
                    res.Probe = pendingRelayProbe;
                }
            }

            sw.Stop();
            res.ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
            return res;
        }

        /// <summary>
        /// 统一运行时网络决策引擎：把 UDP 路径选择器、中继调度器、BWE v9 状态与 TCP 回退整合成单一权威决策。
        /// </summary>
        internal static BoBoNetworkDecision EvaluateRuntimeDecision(BoBoNetworkRuntimeInput input)
        {
            var dec = new BoBoNetworkDecision { Action = BoBoNetworkActionKind.Hold, Reason = "healthy" };

            // 1. Honor UDP path quality selector first (intra-session zero-disconnect path switching is cheapest)
            if (input.UdpActive && input.UdpSelectorDecision.Kind == BoBoUdpPathDecisionKind.SwitchCandidate && input.UdpSelectorDecision.TargetProbeId != 0)
            {
                dec.Action = BoBoNetworkActionKind.SwitchUdpCandidate;
                dec.TargetUdpProbeId = input.UdpSelectorDecision.TargetProbeId;
                dec.Reason = string.IsNullOrEmpty(input.UdpSelectorDecision.Reason)
                    ? "udp-selector-better-candidate"
                    : input.UdpSelectorDecision.Reason;
                return dec;
            }

            // 2. Relay route hard/soft migration (server drain, overload, BOPQ UDP bad, or live cross-ISP degradation)
            if (input.IsRelayRoute && input.BestAlternateRelaySnap != null)
            {
                bool shouldMigrate = BoBoRelayScheduler.ShouldMigrateActiveRelay(
                    input.CurrentRelaySnap,
                    input.BestAlternateRelaySnap,
                    input.RelaySelectionMode,
                    input.LossPct,
                    input.JitterMs,
                    input.UdpBlocked);
                if (shouldMigrate)
                {
                    dec.Action = BoBoNetworkActionKind.MigrateRelay;
                    dec.TargetRelay = input.BestAlternateRelaySnap;
                    dec.Reason = (input.CurrentRelaySnap == null || !input.CurrentRelaySnap.Reachable)
                        ? "relay-unreachable-migrate"
                        : (!input.CurrentRelaySnap.Accepting ? "relay-draining-migrate"
                            : (input.UdpBlocked ? "relay-udp-blocked-migrate" : "relay-quality-degraded-migrate"));
                    return dec;
                }
            }

            // 3. Direct UDP path severely degraded with BWE stuck in congestion/blackout and a healthy backup relay available
            if (!input.IsRelayRoute && input.HasHealthyBackupRelay && input.BestAlternateRelaySnap != null &&
                input.BestAlternateRelaySnap.Reachable && input.BestAlternateRelaySnap.Accepting)
            {
                bool directChronicallyBad = (input.UdpSelectorDecision.Kind == BoBoUdpPathDecisionKind.FallbackToTcp)
                    || (input.BweLossClass == BoBoLossClass.Blackout)
                    || (input.LossPct >= 14.0 && input.JitterMs >= 70.0 && input.BweState == BoBoBweState.Recover);
                if (directChronicallyBad)
                {
                    dec.Action = BoBoNetworkActionKind.EscalateDirectToRelay;
                    dec.TargetRelay = input.BestAlternateRelaySnap;
                    dec.Reason = "direct-severe-loss-escalate-relay";
                    return dec;
                }
            }

            // 4. UDP blocked or severe sustained loss/stall -> graceful TCP+TLS fallback without disconnecting
            if (input.UdpActive && (input.UdpSilenceMs > 3200.0 || input.UdpSelectorDecision.Kind == BoBoUdpPathDecisionKind.FallbackToTcp))
            {
                dec.Action = BoBoNetworkActionKind.FallbackToTcp;
                dec.Reason = input.UdpSilenceMs > 3200.0
                    ? "udp-silence-fallback-tcp"
                    : (string.IsNullOrEmpty(input.UdpSelectorDecision.Reason) ? "udp-degraded-fallback-tcp" : input.UdpSelectorDecision.Reason);
                return dec;
            }

            // 5. Currently on TCP fallback: periodically probe UDP recovery unless explicitly blocked recently
            if (!input.UdpActive && !input.UdpBlocked)
            {
                dec.Action = BoBoNetworkActionKind.ProbeUdpRecovery;
                dec.Reason = "tcp-fallback-probe-udp";
                return dec;
            }

            return dec;
        }
    }
}
