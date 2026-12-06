using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace DualRemote
{
    internal sealed class BweSimStep
    {
        internal double AtSec;
        internal double CapacityKbps;
    }

    internal sealed class BweSimScenario
    {
        internal string Name = "";
        internal string Description = "";
        internal bool IsLan;
        internal int TargetBitrateKbps = 45000;
        internal int TargetFps = 120;
        internal double DurationSec = 16.0;
        internal double BaseFwdMs = 15.0;
        internal double BaseRevMs = 15.0;
        internal double RevJitterMs = 2.0;
        internal double InitialCapacityKbps = 35000.0;
        internal double QueueCapacityMs = 140.0;
        internal double RandomLossPct;
        internal double BurstLossPct;
        internal double BlackoutStartSec;
        internal double BlackoutDurationSec;
        internal bool AppLimitedDesktop;
        internal BweSimStep[] Steps;
    }

    internal sealed class BweSimResult
    {
        internal string ScenarioName = "";
        internal double AvgUtilPct;
        internal double QueueP95Ms;
        internal double BitrateCvPct;
        internal int AvgEffectiveEncoderKbps;
        internal int MinBitrateKbps;
        internal int MaxBitrateKbps;
        internal int FinalFps;
        internal double TotalCongestionLossPct;
        internal double CliffConvergeSec;
        internal double FalseThrottlePct;
        internal bool Healthy;
    }

    /// <summary>
    /// 12 场景确定性离线拥塞控制仿真验证台（零 IO、零时钟依赖、100% 可复现）：
    /// 复刻 tools/bobo-netem 的 12 组典型网络损伤 Trace，以 100ms 真实反馈周期驱动 BoBoAdaptiveBitrateController + BoBoUdpFec，
    /// 输出排队延迟 P95、带宽利用率、码率平稳度（CV%）、带宽悬崖收敛耗时与随机丢包/反向抖动误降码率，作为 v8.3 → v8.4(BoBo-BWE v9) 客观对比基线。
    /// </summary>
    internal static class BoBoBweSimulator
    {
        internal static List<BweSimScenario> BuildCanonicalScenarios()
        {
            return new List<BweSimScenario>
            {
                new BweSimScenario { Name = "lan-clean", Description = "千兆局域网干净链路", IsLan = true, TargetBitrateKbps = 60000, TargetFps = 144, BaseFwdMs = 0.6, BaseRevMs = 0.6, InitialCapacityKbps = 200000, QueueCapacityMs = 80 },
                new BweSimScenario { Name = "wifi-random-5pct", Description = "穿墙Wi-Fi 5%随机丢包(无拥塞)", TargetBitrateKbps = 35000, TargetFps = 90, BaseFwdMs = 8, BaseRevMs = 8, RevJitterMs = 4, InitialCapacityKbps = 45000, QueueCapacityMs = 120, RandomLossPct = 5.0 },
                new BweSimScenario { Name = "wifi-burst-loss", Description = "Wi-Fi 突发丢包(Gilbert-Elliott)", TargetBitrateKbps = 30000, TargetFps = 90, BaseFwdMs = 11, BaseRevMs = 11, RevJitterMs = 7, InitialCapacityKbps = 35000, QueueCapacityMs = 120, BurstLossPct = 4.2 },
                new BweSimScenario { Name = "metro-5g-handoff", Description = "地铁5G切站抖动+4M骤降恢复", TargetBitrateKbps = 24000, TargetFps = 60, BaseFwdMs = 26, BaseRevMs = 30, RevJitterMs = 22, InitialCapacityKbps = 24000, QueueCapacityMs = 140, BurstLossPct = 3.5, Steps = new[] { new BweSimStep { AtSec = 4, CapacityKbps = 4000 }, new BweSimStep { AtSec = 10, CapacityKbps = 18000 } } },
                new BweSimScenario { Name = "isp-peak-jitter", Description = "跨省电信↔联通晚高峰 90ms+抖动", TargetBitrateKbps = 20000, TargetFps = 60, BaseFwdMs = 45, BaseRevMs = 45, RevJitterMs = 16, InitialCapacityKbps = 12000, QueueCapacityMs = 160, RandomLossPct = 2.5 },
                new BweSimScenario { Name = "bufferbloat-800ms", Description = "深缓存膨胀路由器(800ms队列)", TargetBitrateKbps = 25000, TargetFps = 60, BaseFwdMs = 18, BaseRevMs = 18, RevJitterMs = 3, InitialCapacityKbps = 8000, QueueCapacityMs = 800 },
                new BweSimScenario { Name = "bandwidth-cliff-50to3", Description = "带宽悬崖 50M→3M→25M", TargetBitrateKbps = 45000, TargetFps = 120, BaseFwdMs = 16, BaseRevMs = 16, RevJitterMs = 3, InitialCapacityKbps = 50000, QueueCapacityMs = 120, Steps = new[] { new BweSimStep { AtSec = 3, CapacityKbps = 3000 }, new BweSimStep { AtSec = 10, CapacityKbps = 25000 } } },
                new BweSimScenario { Name = "asymmetric-uplink-spike", Description = "反向ACK拥塞抖动(正向视频干净)", TargetBitrateKbps = 35000, TargetFps = 90, BaseFwdMs = 14, BaseRevMs = 85, RevJitterMs = 60, InitialCapacityKbps = 40000, QueueCapacityMs = 120 },
                new BweSimScenario { Name = "cross-region-120ms", Description = "跨国长肥管道 120ms RTT + 1%丢包", TargetBitrateKbps = 22000, TargetFps = 60, BaseFwdMs = 60, BaseRevMs = 60, RevJitterMs = 8, InitialCapacityKbps = 22000, QueueCapacityMs = 180, RandomLossPct = 1.0 },
                new BweSimScenario { Name = "campus-8pct-loss", Description = "校园网高峰 8% 混合丢包", TargetBitrateKbps = 18000, TargetFps = 60, BaseFwdMs = 22, BaseRevMs = 22, RevJitterMs = 12, InitialCapacityKbps = 15000, QueueCapacityMs = 150, RandomLossPct = 4.5, BurstLossPct = 3.5 },
                new BweSimScenario { Name = "background-bt-surge", Description = "局域网突发下载抢占 35M→6M→30M", TargetBitrateKbps = 35000, TargetFps = 90, BaseFwdMs = 12, BaseRevMs = 12, RevJitterMs = 8, InitialCapacityKbps = 35000, QueueCapacityMs = 120, Steps = new[] { new BweSimStep { AtSec = 3, CapacityKbps = 6000 }, new BweSimStep { AtSec = 8, CapacityKbps = 14000 }, new BweSimStep { AtSec = 12, CapacityKbps = 30000 } } },
                new BweSimScenario { Name = "blackout-8s-reconnect", Description = "4s-12s 断流恢复(含静置桌面突发)", DurationSec = 20.0, TargetBitrateKbps = 30000, TargetFps = 90, BaseFwdMs = 15, BaseRevMs = 15, RevJitterMs = 4, InitialCapacityKbps = 30000, QueueCapacityMs = 140, BlackoutStartSec = 4.0, BlackoutDurationSec = 8.0, AppLimitedDesktop = true }
            };
        }

        internal static List<BweSimResult> RunAll12Scenarios()
        {
            List<BweSimScenario> list = BuildCanonicalScenarios();
            var results = new List<BweSimResult>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                results.Add(SimulateScenario(list[i], 1001 + i * 37));
            }
            return results;
        }

        internal static BweSimResult SimulateScenario(BweSimScenario sc, int seed)
        {
            const double dtSec = 0.1; // 100ms telemetry tick matching BoBoHostServer feedback loop
            int ticks = Math.Max(20, (int)Math.Round(sc.DurationSec / dtSec));
            var rng = new Random(seed);

            double initRtt = sc.BaseFwdMs + sc.BaseRevMs;
            var abr = new BoBoAdaptiveBitrateController(true, sc.TargetBitrateKbps, sc.TargetFps, initRtt, sc.IsLan);
            long t0 = Stopwatch.GetTimestamp();
            long tickStep = (long)Math.Round(Stopwatch.Frequency * dtSec);

            double queueBits = 0.0;
            var queueSamples = new List<double>(ticks);
            var bitrateSamples = new List<double>(ticks);
            double utilSum = 0.0;
            int utilCount = 0;
            double effEncSum = 0.0;
            int minBps = int.MaxValue;
            int maxBps = 0;
            double totalSentBits = 0.0;
            double totalCongDroppedBits = 0.0;

            double cliffStartSec = -1.0;
            double cliffTargetCap = 0.0;
            double cliffConvergeSec = -1.0;
            if (sc.Steps != null && sc.Steps.Length > 0 && sc.Steps[0].CapacityKbps < sc.InitialCapacityKbps)
            {
                cliffStartSec = sc.Steps[0].AtSec;
                cliffTargetCap = sc.Steps[0].CapacityKbps;
            }

            int activeNonCongestedTicks = 0;
            int falseThrottledTicks = 0;
            bool inBurst = false;

            for (int i = 0; i < ticks; i++)
            {
                double sec = i * dtSec;
                double capKbps = sc.InitialCapacityKbps;
                if (sc.Steps != null)
                {
                    for (int s = 0; s < sc.Steps.Length; s++)
                    {
                        if (sec >= sc.Steps[s].AtSec) capKbps = sc.Steps[s].CapacityKbps;
                    }
                }

                bool blackout = sc.BlackoutDurationSec > 0.0
                    && sec >= sc.BlackoutStartSec
                    && sec < (sc.BlackoutStartSec + sc.BlackoutDurationSec);

                // Compute effective encoder + FEC wire emission rate
                double wireTargetKbps = abr.CurrentBitrateKbps;
                double sendFactor = 1.0;
                if (sc.AppLimitedDesktop && (i % 20 >= 12))
                {
                    // Static desktop period (encoder emits low bitrate while user pauses mouse)
                    sendFactor = 0.22;
                }
                double sendKbps = wireTargetKbps * sendFactor;
                double sendBits = sendKbps * 1000.0 * dtSec;
                double capBits = capKbps * 1000.0 * dtSec;
                double maxQueueBits = capKbps * 1000.0 * (sc.QueueCapacityMs / 1000.0);

                double congLossPct = 0.0;
                double deliveredBits = 0.0;
                if (blackout)
                {
                    deliveredBits = 0.0;
                    congLossPct = 100.0;
                    queueBits = Math.Min(maxQueueBits, queueBits + sendBits);
                }
                else
                {
                    totalSentBits += sendBits;
                    queueBits += sendBits;
                    if (queueBits > maxQueueBits)
                    {
                        double dropped = queueBits - maxQueueBits;
                        queueBits = maxQueueBits;
                        totalCongDroppedBits += dropped;
                        congLossPct = sendBits > 1.0 ? Math.Min(100.0, (dropped / sendBits) * 100.0) : 0.0;
                    }
                    deliveredBits = Math.Min(queueBits, capBits);
                    queueBits -= deliveredBits;
                }

                // Random & burst wireless loss (independent of forward queue saturation)
                double wirelessLossPct = sc.RandomLossPct;
                if (sc.BurstLossPct > 0.0)
                {
                    if (inBurst)
                    {
                        if (rng.NextDouble() < 0.45) inBurst = false;
                    }
                    else if (rng.NextDouble() < 0.14)
                    {
                        inBurst = true;
                    }
                    if (inBurst) wirelessLossPct += sc.BurstLossPct * 2.4;
                }
                double totalLossPct = Math.Min(100.0, congLossPct + wirelessLossPct);
                double queueDelayMs = capKbps > 1.0 ? (queueBits / (capKbps * 1000.0)) * 1000.0 : 0.0;
                double revSpikeMs = sc.RevJitterMs > 0.0 ? Math.Abs(rng.NextDouble() - rng.NextDouble()) * sc.RevJitterMs * 2.0 : 0.0;
                double sampleRttMs = blackout ? 1200.0 : (sc.BaseFwdMs + queueDelayMs + sc.BaseRevMs + revSpikeMs);
                double measuredRecvKbps = blackout ? 0.0 : ((deliveredBits / dtSec) / 1000.0) * (1.0 - Math.Min(0.95, wirelessLossPct / 100.0));

                int newBps, newFps;
                abr.OnTelemetry(
                    sampleRttMs,
                    totalLossPct,
                    revSpikeMs * 0.6,
                    (int)Math.Round(measuredRecvKbps),
                    (int)Math.Round(sendKbps),
                    t0 + (long)i * tickStep,
                    out newBps,
                    out newFps);

                int effEncKbps, pacerWireKbps, fecGroup;
                double drainMargin;
                BoBoUdpFec.ComputeWireBudgetAllocation(
                    abr.CurrentBitrateKbps,
                    totalLossPct,
                    true,
                    sampleRttMs,
                    revSpikeMs * 0.6,
                    inBurst ? 2 : 0,
                    BoBoUdpCrypto.OverheadBytes,
                    abr.CurrentSignal,
                    out effEncKbps,
                    out pacerWireKbps,
                    out drainMargin,
                    out fecGroup);

                if (!blackout)
                {
                    queueSamples.Add(queueDelayMs);
                    bitrateSamples.Add(abr.CurrentBitrateKbps);
                    effEncSum += effEncKbps;
                    if (abr.CurrentBitrateKbps < minBps) minBps = abr.CurrentBitrateKbps;
                    if (abr.CurrentBitrateKbps > maxBps) maxBps = abr.CurrentBitrateKbps;

                    double usableCap = Math.Min(capKbps, sc.TargetBitrateKbps);
                    if (usableCap > 100.0 && sendFactor >= 0.9)
                    {
                        utilSum += Math.Min(100.0, (measuredRecvKbps / usableCap) * 100.0);
                        utilCount++;
                    }
                    if (cliffStartSec >= 0.0 && cliffConvergeSec < 0.0 && sec >= cliffStartSec && abr.CurrentBitrateKbps <= cliffTargetCap * 1.18)
                    {
                        cliffConvergeSec = sec - cliffStartSec;
                    }
                    // Track false throttle when link capacity comfortably exceeds target and forward queue is empty
                    if (capKbps >= sc.TargetBitrateKbps && queueDelayMs < 8.0 && sec >= 2.0)
                    {
                        activeNonCongestedTicks++;
                        if (abr.CurrentBitrateKbps < sc.TargetBitrateKbps * 0.65)
                            falseThrottledTicks++;
                    }
                }
            }

            queueSamples.Sort();
            double p95Queue = queueSamples.Count > 0 ? queueSamples[(int)Math.Min(queueSamples.Count - 1, Math.Floor(queueSamples.Count * 0.95))] : 0.0;
            double avgBps = 0.0;
            for (int i = 0; i < bitrateSamples.Count; i++) avgBps += bitrateSamples[i];
            if (bitrateSamples.Count > 0) avgBps /= bitrateSamples.Count;
            double varSum = 0.0;
            for (int i = 0; i < bitrateSamples.Count; i++)
            {
                double d = bitrateSamples[i] - avgBps;
                varSum += d * d;
            }
            double cvPct = (bitrateSamples.Count > 1 && avgBps > 1.0)
                ? (Math.Sqrt(varSum / bitrateSamples.Count) / avgBps) * 100.0
                : 0.0;

            return new BweSimResult
            {
                ScenarioName = sc.Name,
                AvgUtilPct = utilCount > 0 ? Math.Round(utilSum / utilCount, 1) : 0.0,
                QueueP95Ms = Math.Round(p95Queue, 1),
                BitrateCvPct = Math.Round(cvPct, 1),
                AvgEffectiveEncoderKbps = bitrateSamples.Count > 0 ? (int)Math.Round(effEncSum / bitrateSamples.Count) : 0,
                MinBitrateKbps = minBps == int.MaxValue ? 0 : minBps,
                MaxBitrateKbps = maxBps,
                FinalFps = abr.CurrentFps,
                TotalCongestionLossPct = totalSentBits > 1.0 ? Math.Round((totalCongDroppedBits / totalSentBits) * 100.0, 2) : 0.0,
                CliffConvergeSec = cliffConvergeSec >= 0.0 ? Math.Round(cliffConvergeSec, 2) : -1.0,
                FalseThrottlePct = activeNonCongestedTicks > 0 ? Math.Round((falseThrottledTicks * 100.0) / activeNonCongestedTicks, 1) : 0.0,
                Healthy = bitrateSamples.Count > 0 && maxBps >= 600 && !double.IsNaN(p95Queue) && !double.IsInfinity(p95Queue)
            };
        }

        internal static List<BweSimResult> RunAll12ScenariosV9()
        {
            List<BweSimScenario> list = BuildCanonicalScenarios();
            var results = new List<BweSimResult>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                results.Add(SimulateScenarioV9(list[i], 1001 + i * 37));
            }
            return results;
        }

        internal static BweSimResult SimulateScenarioV9(BweSimScenario sc, int seed)
        {
            const double dtSec = 0.1;
            int ticks = Math.Max(20, (int)Math.Round(sc.DurationSec / dtSec));
            var rng = new Random(seed);

            double initRtt = sc.BaseFwdMs + sc.BaseRevMs;
            var bwe = new BoBoBweV9Controller(true, sc.TargetBitrateKbps, sc.TargetFps, initRtt, sc.IsLan);
            long t0 = Stopwatch.GetTimestamp();
            long tickStep = (long)Math.Round(Stopwatch.Frequency * dtSec);

            double queueBits = 0.0;
            double prevQueueDelayMs = 0.0;
            double owdTrend = 0.0;
            var queueSamples = new List<double>(ticks);
            var bitrateSamples = new List<double>(ticks);
            double utilSum = 0.0;
            int utilCount = 0;
            double effEncSum = 0.0;
            int minBps = int.MaxValue;
            int maxBps = 0;
            double totalSentBits = 0.0;
            double totalCongDroppedBits = 0.0;

            double cliffStartSec = -1.0;
            double cliffTargetCap = 0.0;
            double cliffConvergeSec = -1.0;
            if (sc.Steps != null && sc.Steps.Length > 0 && sc.Steps[0].CapacityKbps < sc.InitialCapacityKbps)
            {
                cliffStartSec = sc.Steps[0].AtSec;
                cliffTargetCap = sc.Steps[0].CapacityKbps;
            }

            int activeNonCongestedTicks = 0;
            int falseThrottledTicks = 0;
            bool inBurst = false;

            for (int i = 0; i < ticks; i++)
            {
                double sec = i * dtSec;
                double capKbps = sc.InitialCapacityKbps;
                if (sc.Steps != null)
                {
                    for (int s = 0; s < sc.Steps.Length; s++)
                    {
                        if (sec >= sc.Steps[s].AtSec) capKbps = sc.Steps[s].CapacityKbps;
                    }
                }

                bool blackout = sc.BlackoutDurationSec > 0.0
                    && sec >= sc.BlackoutStartSec
                    && sec < (sc.BlackoutStartSec + sc.BlackoutDurationSec);

                double wireTargetKbps = bwe.CurrentWireKbps;
                double sendFactor = (sc.AppLimitedDesktop && (i % 20 >= 12)) ? 0.22 : 1.0;
                // Reflect ProbeRtt drain gain in actual pacing emission
                double pacingFactor = bwe.State == BoBoBweState.ProbeRtt ? 0.74 : 1.0;
                double sendKbps = wireTargetKbps * sendFactor * pacingFactor;
                double sendBits = sendKbps * 1000.0 * dtSec;
                double capBits = capKbps * 1000.0 * dtSec;
                double maxQueueBits = capKbps * 1000.0 * (sc.QueueCapacityMs / 1000.0);

                double congLossPct = 0.0;
                double deliveredBits = 0.0;
                if (blackout)
                {
                    deliveredBits = 0.0;
                    congLossPct = 100.0;
                    queueBits = Math.Min(maxQueueBits, queueBits + sendBits);
                }
                else
                {
                    totalSentBits += sendBits;
                    queueBits += sendBits;
                    if (queueBits > maxQueueBits)
                    {
                        double dropped = queueBits - maxQueueBits;
                        queueBits = maxQueueBits;
                        totalCongDroppedBits += dropped;
                        congLossPct = sendBits > 1.0 ? Math.Min(100.0, (dropped / sendBits) * 100.0) : 0.0;
                    }
                    deliveredBits = Math.Min(queueBits, capBits);
                    queueBits -= deliveredBits;
                }

                double wirelessLossPct = sc.RandomLossPct;
                if (sc.BurstLossPct > 0.0)
                {
                    if (inBurst) { if (rng.NextDouble() < 0.45) inBurst = false; }
                    else if (rng.NextDouble() < 0.14) { inBurst = true; }
                    if (inBurst) wirelessLossPct += sc.BurstLossPct * 2.4;
                }
                double totalLossPct = Math.Min(100.0, congLossPct + wirelessLossPct);
                double queueDelayMs = capKbps > 1.0 ? (queueBits / (capKbps * 1000.0)) * 1000.0 : 0.0;
                double deltaQ = queueDelayMs - prevQueueDelayMs;
                prevQueueDelayMs = queueDelayMs;
                owdTrend = owdTrend * 0.55 + Math.Max(-80.0, Math.Min(80.0, deltaQ * 1.4)) * 0.45;

                double revSpikeMs = sc.RevJitterMs > 0.0 ? Math.Abs(rng.NextDouble() - rng.NextDouble()) * sc.RevJitterMs * 2.0 : 0.0;
                double sampleRttMs = blackout ? 1200.0 : (sc.BaseFwdMs + queueDelayMs + sc.BaseRevMs + revSpikeMs);
                double measuredRecvKbps = blackout ? 0.0 : ((deliveredBits / dtSec) / 1000.0) * (1.0 - Math.Min(0.95, wirelessLossPct / 100.0));

                var tel = new BoBoBweTelemetry
                {
                    RttMs = sampleRttMs,
                    LossPct = totalLossPct,
                    JitterMs = revSpikeMs * 0.6,
                    MeasuredRecvKbps = (int)Math.Round(measuredRecvKbps),
                    ActualSendKbps = (int)Math.Round(sendKbps),
                    HasOwdMetrics = true,
                    OwdQueueMs = queueDelayMs,
                    OwdTrendMs = owdTrend,
                    MaxLossBurstLen = inBurst ? 3 : (wirelessLossPct >= 0.5 ? 1 : 0),
                    NowTicks = t0 + (long)i * tickStep
                };
                bool changed;
                BoBoMediaAllocation alloc = bwe.OnTelemetry(tel, 1920, 1080, true, true, out changed);

                if (!blackout)
                {
                    queueSamples.Add(queueDelayMs);
                    bitrateSamples.Add(alloc.WireBudgetKbps);
                    effEncSum += alloc.EncoderBitrateKbps;
                    if (alloc.WireBudgetKbps < minBps) minBps = alloc.WireBudgetKbps;
                    if (alloc.WireBudgetKbps > maxBps) maxBps = alloc.WireBudgetKbps;

                    double usableCap = Math.Min(capKbps, sc.TargetBitrateKbps);
                    if (usableCap > 100.0 && sendFactor >= 0.9)
                    {
                        utilSum += Math.Min(100.0, (measuredRecvKbps / usableCap) * 100.0);
                        utilCount++;
                    }
                    if (cliffStartSec >= 0.0 && cliffConvergeSec < 0.0 && sec >= cliffStartSec && alloc.WireBudgetKbps <= cliffTargetCap * 1.18)
                    {
                        cliffConvergeSec = sec - cliffStartSec;
                    }
                    if (capKbps >= sc.TargetBitrateKbps && queueDelayMs < 8.0 && sec >= 2.0)
                    {
                        activeNonCongestedTicks++;
                        if (alloc.WireBudgetKbps < sc.TargetBitrateKbps * 0.65)
                            falseThrottledTicks++;
                    }
                }
            }

            queueSamples.Sort();
            double p95Queue = queueSamples.Count > 0 ? queueSamples[(int)Math.Min(queueSamples.Count - 1, Math.Floor(queueSamples.Count * 0.95))] : 0.0;
            double avgBps = 0.0;
            for (int i = 0; i < bitrateSamples.Count; i++) avgBps += bitrateSamples[i];
            if (bitrateSamples.Count > 0) avgBps /= bitrateSamples.Count;
            double varSum = 0.0;
            for (int i = 0; i < bitrateSamples.Count; i++)
            {
                double d = bitrateSamples[i] - avgBps;
                varSum += d * d;
            }
            double cvPct = (bitrateSamples.Count > 1 && avgBps > 1.0)
                ? (Math.Sqrt(varSum / bitrateSamples.Count) / avgBps) * 100.0
                : 0.0;

            return new BweSimResult
            {
                ScenarioName = sc.Name,
                AvgUtilPct = utilCount > 0 ? Math.Round(utilSum / utilCount, 1) : 0.0,
                QueueP95Ms = Math.Round(p95Queue, 1),
                BitrateCvPct = Math.Round(cvPct, 1),
                AvgEffectiveEncoderKbps = bitrateSamples.Count > 0 ? (int)Math.Round(effEncSum / bitrateSamples.Count) : 0,
                MinBitrateKbps = minBps == int.MaxValue ? 0 : minBps,
                MaxBitrateKbps = maxBps,
                FinalFps = bwe.CurrentFps,
                TotalCongestionLossPct = totalSentBits > 1.0 ? Math.Round((totalCongDroppedBits / totalSentBits) * 100.0, 2) : 0.0,
                CliffConvergeSec = cliffConvergeSec >= 0.0 ? Math.Round(cliffConvergeSec, 2) : -1.0,
                FalseThrottlePct = activeNonCongestedTicks > 0 ? Math.Round((falseThrottledTicks * 100.0) / activeNonCongestedTicks, 1) : 0.0,
                Healthy = bitrateSamples.Count > 0 && maxBps >= 600 && !double.IsNaN(p95Queue) && !double.IsInfinity(p95Queue)
            };
        }

        internal static string FormatComparisonScorecard(IList<BweSimResult> legacy, IList<BweSimResult> v9)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Scenario                 | Util(v8->v9)   | Q-P95(v8->v9) | AvgEncKbps(v8->v9) | FalseThrot | FPS(v8->v9)");
            sb.AppendLine("-------------------------+----------------+---------------+--------------------+------------+------------");
            int n = Math.Min(legacy != null ? legacy.Count : 0, v9 != null ? v9.Count : 0);
            for (int i = 0; i < n; i++)
            {
                BweSimResult a = legacy[i];
                BweSimResult b = v9[i];
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "{0,-24} | {1,5:F1}->{2,5:F1}% | {3,5:F1}->{4,5:F1}ms | {5,7} -> {6,7} | {7,4:F0}->{8,4:F0}% | {9,3} -> {10,3}\r\n",
                    b.ScenarioName, a.AvgUtilPct, b.AvgUtilPct, a.QueueP95Ms, b.QueueP95Ms,
                    a.AvgEffectiveEncoderKbps, b.AvgEffectiveEncoderKbps,
                    a.FalseThrottlePct, b.FalseThrottlePct, a.FinalFps, b.FinalFps);
            }
            return sb.ToString();
        }

        internal static string FormatScorecard(IList<BweSimResult> results)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Scenario                 | Util% | Q-P95ms | RateCV% | AvgEncKbps | CongLoss% | CliffSec | FalseThrot% | FPS");
            sb.AppendLine("-------------------------+-------+---------+---------+------------+-----------+----------+-------------+----");
            if (results == null) return sb.ToString();
            for (int i = 0; i < results.Count; i++)
            {
                BweSimResult r = results[i];
                string cliff = r.CliffConvergeSec >= 0.0 ? r.CliffConvergeSec.ToString("F2", CultureInfo.InvariantCulture) : "  - ";
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "{0,-24} | {1,5:F1} | {2,7:F1} | {3,7:F1} | {4,10} | {5,9:F2} | {6,8} | {7,11:F1} | {8,3}\r\n",
                    r.ScenarioName, r.AvgUtilPct, r.QueueP95Ms, r.BitrateCvPct, r.AvgEffectiveEncoderKbps,
                    r.TotalCongestionLossPct, cliff, r.FalseThrottlePct, r.FinalFps);
            }
            return sb.ToString();
        }
    }
}
