using System;
using System.Diagnostics;

namespace DualRemote
{
    internal enum BoBoBweState
    {
        Startup = 0,
        Drain = 1,
        Cruise = 2,
        ProbeBw = 3,
        ProbeRtt = 4,
        Recover = 5
    }

    internal enum BoBoLossClass
    {
        None = 0,
        WirelessRandom = 1,
        CongestionOverflow = 2,
        Blackout = 3
    }

    internal struct BoBoBweTelemetry
    {
        internal double RttMs;
        internal double LossPct;
        internal double JitterMs;
        internal int MeasuredRecvKbps;
        internal int ActualSendKbps;
        internal bool HasOwdMetrics;
        internal double OwdQueueMs;     // Pure forward one-way queuing delay above baseline (immune to reverse ACK jitter!)
        internal double OwdTrendMs;     // Forward OWD linear regression slope (+ = forward queue growing)
        internal int MaxLossBurstLen;   // Observed consecutive packet drop burst length (1 = isolated random drop)
        internal long NowTicks;
    }

    internal struct BoBoMediaAllocation
    {
        internal int WireBudgetKbps;
        internal int EncoderBitrateKbps;
        internal int PacerWireKbps;
        internal double PacingHeadroom;
        internal int RecommendedFps;
        internal double RecommendedScale; // 1.0 = native, 0.85/0.75 = smooth DRS in motion mode
        internal int RsParityPerStripe;   // 0 = disabled, 2..6 = RS(k, m) parity shards per stripe
        internal int RsStripeDataShards;  // K <= 24
        internal BoBoCongestionSignal Signal;
    }

    /// <summary>
    /// 接收端单向排队延迟（OWD）与连续丢包簇观测器（挂在 BoBoUdpVideoAssembler 中）：
    /// 利用视频分片自带的发送端单调时间戳 tsMs 与本机高精度接收时钟差值 (rxMs - senderTsMs)，
    /// 自动抵消双端绝对时钟偏差，精确测量正向队列延迟与线性回归趋势，彻底免疫反向 ACK 拥塞抖动。
    /// </summary>
    internal sealed class BoBoOwdObserver
    {
        private const int TrendWindow = 12;
        private const double BucketSec = 6.0;
        private readonly double[] ringOwd = new double[TrendWindow];
        private int ringCount;
        private int ringHead;
        private readonly long originTicks = Stopwatch.GetTimestamp();
        private bool hasBaseline;
        private double curBucketMinOwd;
        private double prevBucketMinOwd;
        private double minOwd;
        private long bucketStartTicks;
        private uint lastSenderTsMs;
        private double win0, win1, win2;
        private bool hasWin;

        internal double LatestOwdQueueMs { get; private set; }
        internal double LatestOwdTrendMs { get; private set; }
        internal bool HasSamples { get { return hasBaseline; } }

        internal void Reset(long nowTicks)
        {
            ringCount = 0;
            ringHead = 0;
            hasBaseline = false;
            hasWin = false;
            curBucketMinOwd = 0.0;
            prevBucketMinOwd = 0.0;
            minOwd = 0.0;
            bucketStartTicks = nowTicks;
            lastSenderTsMs = 0;
            LatestOwdQueueMs = 0.0;
            LatestOwdTrendMs = 0.0;
        }

        /// <summary>每帧首个有效数据分片到达时调用，更新正向 OWD 基线与回归斜率。</summary>
        internal void RecordFrameArrival(uint senderTsMs, long rxTicks)
        {
            if (senderTsMs == 0 || senderTsMs == lastSenderTsMs) return;
            lastSenderTsMs = senderTsMs;

            double rxMs = (rxTicks - originTicks) * 1000.0 / Stopwatch.Frequency;
            double rawOwd = rxMs - (double)senderTsMs;

            if (!hasBaseline)
            {
                hasBaseline = true;
                curBucketMinOwd = rawOwd;
                prevBucketMinOwd = rawOwd;
                minOwd = rawOwd;
                bucketStartTicks = rxTicks;
                win0 = win1 = win2 = rawOwd;
                hasWin = true;
                LatestOwdQueueMs = 0.0;
                LatestOwdTrendMs = 0.0;
                return;
            }

            // Guard against wraparound or sudden sender session restart (> 60s jump)
            if (Math.Abs(rawOwd - minOwd) > 60000.0)
            {
                Reset(rxTicks);
                RecordFrameArrival(senderTsMs, rxTicks);
                return;
            }

            double elapsedSec = (rxTicks - bucketStartTicks) / (double)Stopwatch.Frequency;
            if (elapsedSec >= BucketSec)
            {
                prevBucketMinOwd = elapsedSec >= BucketSec * 2.0 ? rawOwd : curBucketMinOwd;
                curBucketMinOwd = rawOwd;
                bucketStartTicks = rxTicks;
            }
            else if (rawOwd < curBucketMinOwd)
            {
                curBucketMinOwd = rawOwd;
            }
            minOwd = Math.Min(curBucketMinOwd, prevBucketMinOwd);

            if (!hasWin) { win0 = win1 = win2 = rawOwd; hasWin = true; }
            else { win2 = win1; win1 = win0; win0 = rawOwd; }
            double filtered = Median3(win0, win1, win2);
            double qMs = Math.Max(0.0, Math.Min(2500.0, filtered - minOwd));
            LatestOwdQueueMs = LatestOwdQueueMs * 0.35 + qMs * 0.65;

            ringOwd[ringHead] = LatestOwdQueueMs;
            ringHead = (ringHead + 1) % TrendWindow;
            if (ringCount < TrendWindow) ringCount++;

            if (ringCount >= 4)
            {
                // Ordinary least squares slope across ordered samples [0..ringCount-1]
                int n = ringCount;
                int start = (ringHead - n + TrendWindow) % TrendWindow;
                double meanX = (n - 1) * 0.5;
                double meanY = 0.0;
                for (int i = 0; i < n; i++) meanY += ringOwd[(start + i) % TrendWindow];
                meanY /= n;
                double num = 0.0, den = 0.0;
                for (int i = 0; i < n; i++)
                {
                    double dx = i - meanX;
                    double dy = ringOwd[(start + i) % TrendWindow] - meanY;
                    num += dx * dy;
                    den += dx * dx;
                }
                double slopePerFrame = den > 1e-6 ? (num / den) : 0.0;
                // Scale slope to comparable ms-per-window gradient (+6 => clearly rising queue)
                double scaled = Math.Max(-80.0, Math.Min(80.0, slopePerFrame * 4.5));
                LatestOwdTrendMs = LatestOwdTrendMs * 0.45 + scaled * 0.55;
            }
        }

        private static double Median3(double a, double b, double c)
        {
            if (a > b) { if (b > c) return b; return a > c ? c : a; }
            if (a > c) return a;
            return b > c ? c : b;
        }
    }

    /// <summary>
    /// BoBo-BWE v9 三层正交解耦拥塞控制引擎：
    /// - Layer 1 (观测与丢包分类)：优先使用接收端单向排队延迟 OWD + 10 秒 Max-Filtered BBR 交付速率 + 显式 App-Limited 保护 + Gilbert-Elliott 随机/拥塞丢包分离；
    /// - Layer 2 (单一权威总带宽状态机)：Startup → Drain → Cruise ⇄ ProbeBw / ProbeRtt(主动排空防 Bufferbloat) / Recover，彻底消除多分支叠加误降码；
    /// - Layer 3 (媒体效用分配器)：统一求解 RS-FEC 保护比例 + 编码净码率 + 基于 BPP 的帧率/分辨率动态平衡。
    /// </summary>
    internal sealed class BoBoBweV9Controller
    {
        private const int MinWireKbps = 600;
        private const int MaxWireKbps = 200000;
        private const int DeliveryWindowSlots = 10; // 10 buckets x 1s = 10s BBR max-filter

        private readonly object gate = new object();
        private bool autoEnabled;
        private bool isLan;
        private int targetWireKbps;
        private int targetFps;
        private int currentWireKbps;
        private int currentFps;
        private double currentScale = 1.0;

        // Layer 1 state
        private double minRttMs = -1.0;
        private double smoothedRttMs = -1.0;
        private double smoothedOwdQueueMs;
        private double smoothedOwdTrendMs;
        private double smoothedLossPct;
        private double smoothedWirelessLossPct;
        private double smoothedRecvKbps;
        private double smoothedSendKbps;
        private int recentBurstLen;
        private readonly double[] deliveryBuckets = new double[DeliveryWindowSlots];
        private readonly long[] deliveryBucketSec = new long[DeliveryWindowSlots];
        private double estBtlBwKbps;

        // Layer 2 single FSM state
        private BoBoBweState state = BoBoBweState.Startup;
        private BoBoLossClass lastLossClass = BoBoLossClass.None;
        private BoBoCongestionSignal signal = BoBoCongestionSignal.Normal;
        private long stateEnteredTicks;
        private long lastActionTicks;
        private long lastProbeRttTicks;
        private long lastProbeBwTicks;
        private long lowBppSinceTicks;
        private long healthySinceTicks;
        private int consecutiveOveruseTicks;
        private int consecutiveCleanTicks;
        private bool wasInBlackout;
        private double pacingGain = 1.12;

        internal BoBoBweV9Controller(bool autoEnabled, int targetBitrateKbps, int targetFps, double initialRttMs, bool isLan)
        {
            this.autoEnabled = autoEnabled;
            this.isLan = isLan && (initialRttMs <= 0.0 || initialRttMs <= 25.0);
            this.targetWireKbps = ClampWire(targetBitrateKbps);
            this.targetFps = ClampFps(targetFps);
            this.currentFps = this.targetFps;

            if (this.isLan || !autoEnabled)
            {
                currentWireKbps = this.targetWireKbps;
                state = BoBoBweState.Cruise;
            }
            else
            {
                // Start briskly on WAN so Startup converges in <1.0s without blasting Frame 0
                currentWireKbps = Math.Min(this.targetWireKbps, initialRttMs > 100.0 ? 6000 : 12000);
                state = BoBoBweState.Startup;
            }

            if (initialRttMs > 0.1)
            {
                minRttMs = initialRttMs;
                smoothedRttMs = initialRttMs;
            }
            long now = Stopwatch.GetTimestamp();
            stateEnteredTicks = now;
            lastActionTicks = now;
            lastProbeRttTicks = now;
            lastProbeBwTicks = now;
        }

        internal int TargetBitrateKbps { get { lock (gate) { return targetWireKbps; } } }
        internal int CurrentWireKbps { get { lock (gate) { return currentWireKbps; } } }
        internal int CurrentFps { get { lock (gate) { return currentFps; } } }
        internal double CurrentScale { get { lock (gate) { return currentScale; } } }
        internal double EstimatedBtlBwKbps { get { lock (gate) { return estBtlBwKbps; } } }
        internal double PacingGain { get { lock (gate) { return pacingGain; } } }
        internal double SmoothedWirelessLossPct { get { lock (gate) { return smoothedWirelessLossPct; } } }
        internal BoBoBweState State { get { lock (gate) { return state; } } }
        internal BoBoLossClass LastLossClass { get { lock (gate) { return lastLossClass; } } }
        internal BoBoCongestionSignal Signal { get { lock (gate) { return signal; } } }
        internal bool IsBandwidthLimited { get { lock (gate) { return estBtlBwKbps > 0.0 && currentWireKbps < targetWireKbps * 0.92; } } }

        internal void UpdateTarget(bool autoEnabled, int newTargetBitrateKbps, int newTargetFps)
        {
            lock (gate)
            {
                this.autoEnabled = autoEnabled;
                targetWireKbps = ClampWire(newTargetBitrateKbps);
                targetFps = ClampFps(newTargetFps);
                if (!autoEnabled)
                {
                    currentWireKbps = targetWireKbps;
                    currentFps = targetFps;
                    currentScale = 1.0;
                    state = BoBoBweState.Cruise;
                    signal = BoBoCongestionSignal.Normal;
                }
                else
                {
                    if (currentWireKbps > targetWireKbps) currentWireKbps = targetWireKbps;
                    if (currentFps > targetFps) currentFps = targetFps;
                    if (state == BoBoBweState.Cruise && currentWireKbps < targetWireKbps && estBtlBwKbps <= 0.0)
                        state = BoBoBweState.Startup;
                }
            }
        }

        internal void OnDirectPathPromoted(bool promotedLan, long nowTicks)
        {
            lock (gate)
            {
                if (promotedLan) isLan = true;
                minRttMs = -1.0;
                smoothedRttMs = -1.0;
                smoothedOwdQueueMs = 0.0;
                smoothedOwdTrendMs = 0.0;
                smoothedLossPct = 0.0;
                smoothedWirelessLossPct = 0.0;
                estBtlBwKbps = 0.0;
                Array.Clear(deliveryBuckets, 0, deliveryBuckets.Length);
                Array.Clear(deliveryBucketSec, 0, deliveryBucketSec.Length);
                state = isLan ? BoBoBweState.Cruise : BoBoBweState.Startup;
                signal = BoBoCongestionSignal.Normal;
                currentWireKbps = isLan ? targetWireKbps : Math.Min(targetWireKbps, Math.Max(currentWireKbps, 14000));
                currentFps = targetFps;
                currentScale = 1.0;
                stateEnteredTicks = nowTicks;
                lastActionTicks = nowTicks;
                lastProbeRttTicks = nowTicks;
                lastProbeBwTicks = nowTicks;
            }
        }

        /// <summary>
        /// 对称跨路径切换重锚定（直连↔中继、中继A↔中继B、直连↔Tailnet）：
        /// 清除旧路径的 minRTT / OWD / 交付率历史，防止新路径基础 RTT 高于旧路径时被误判为持续排队拥塞。
        /// </summary>
        internal void OnPathSwitched(bool newIsLan, long nowTicks)
        {
            lock (gate)
            {
                isLan = newIsLan;
                minRttMs = -1.0;
                smoothedRttMs = -1.0;
                smoothedOwdQueueMs = 0.0;
                smoothedOwdTrendMs = 0.0;
                smoothedLossPct = 0.0;
                smoothedWirelessLossPct = 0.0;
                estBtlBwKbps = 0.0;
                Array.Clear(deliveryBuckets, 0, deliveryBuckets.Length);
                Array.Clear(deliveryBucketSec, 0, deliveryBucketSec.Length);
                state = newIsLan ? BoBoBweState.Cruise : BoBoBweState.Startup;
                signal = BoBoCongestionSignal.Normal;
                if (autoEnabled)
                {
                    int safeStart = newIsLan ? targetWireKbps : Math.Min(targetWireKbps, Math.Min(currentWireKbps, 16000));
                    currentWireKbps = Math.Max(MinWireKbps, Math.Max(4000, safeStart));
                }
                else
                {
                    currentWireKbps = targetWireKbps;
                }
                currentScale = 1.0;
                stateEnteredTicks = nowTicks;
                lastActionTicks = nowTicks;
                lastProbeRttTicks = nowTicks;
                lastProbeBwTicks = nowTicks;
            }
        }

        /// <summary>
        /// 推进三层解耦 BWE 状态机一次（完全确定性，接受显式 tel.NowTicks），并返回统一的媒体预算分配结果。
        /// </summary>
        internal BoBoMediaAllocation OnTelemetry(
            BoBoBweTelemetry tel,
            int streamWidth,
            int streamHeight,
            bool textPriorityMode,
            bool rsFecNegotiated,
            out bool changed)
        {
            lock (gate)
            {
                long now = tel.NowTicks > 0 ? tel.NowTicks : Stopwatch.GetTimestamp();
                int prevWire = currentWireKbps;
                int prevFps = currentFps;

                // ---------------- LAYER 1: Pure Physical Observation ----------------
                if (tel.RttMs > 0.1 && tel.RttMs < 10000.0)
                {
                    if (minRttMs < 0.0 || tel.RttMs < minRttMs) minRttMs = tel.RttMs;
                    smoothedRttMs = smoothedRttMs < 0.0 ? tel.RttMs : (smoothedRttMs * 0.65 + tel.RttMs * 0.35);
                }

                double fwdQueueMs;
                double fwdTrendMs;
                if (tel.HasOwdMetrics)
                {
                    // Pure forward OWD: completely ignores reverse ACK uplink congestion!
                    fwdQueueMs = Math.Max(0.0, tel.OwdQueueMs);
                    fwdTrendMs = tel.OwdTrendMs;
                }
                else
                {
                    double rttQ = (minRttMs > 0.1 && smoothedRttMs > minRttMs) ? (smoothedRttMs - minRttMs) : 0.0;
                    fwdQueueMs = rttQ;
                    fwdTrendMs = (tel.RttMs - smoothedRttMs) * 0.5;
                }
                smoothedOwdQueueMs = smoothedOwdQueueMs * 0.35 + fwdQueueMs * 0.65;
                smoothedOwdTrendMs = smoothedOwdTrendMs * 0.45 + fwdTrendMs * 0.55;

                double rawLoss = Math.Max(0.0, Math.Min(100.0, tel.LossPct));
                smoothedLossPct = smoothedLossPct * 0.40 + rawLoss * 0.60;
                recentBurstLen = Math.Max(0, tel.MaxLossBurstLen);

                bool hasSend = tel.ActualSendKbps >= 0 && tel.ActualSendKbps <= MaxWireKbps;
                if (hasSend)
                {
                    smoothedSendKbps = smoothedSendKbps <= 1.0 ? tel.ActualSendKbps : (smoothedSendKbps * 0.40 + tel.ActualSendKbps * 0.60);
                }
                bool hasRecv = tel.MeasuredRecvKbps >= 200 && tel.MeasuredRecvKbps <= MaxWireKbps;
                if (hasRecv)
                {
                    smoothedRecvKbps = smoothedRecvKbps <= 1.0 ? tel.MeasuredRecvKbps : (smoothedRecvKbps * 0.40 + tel.MeasuredRecvKbps * 0.60);
                }

                // Explicit App-Limited detection (cold-start before send-rate window OR static desktop / low-motion frames)
                bool appLimited = !hasSend || tel.ActualSendKbps < 300 || (tel.ActualSendKbps < currentWireKbps * 0.72);

                // Effective physical link delivery capacity estimate (compensating for wireless random loss so BtlBw tracks true wire cap!)
                double grossDeliveredKbps = 0.0;
                if (hasRecv)
                {
                    double wirelessLossFrac = (smoothedOwdQueueMs < 14.0 && rawLoss > 0.0 && rawLoss < 25.0)
                        ? Math.Min(0.22, rawLoss / 100.0)
                        : 0.0;
                    grossDeliveredKbps = tel.MeasuredRecvKbps / Math.Max(0.75, 1.0 - wirelessLossFrac);
                }

                // True blackout means receiver stopped getting packets (<200kbps); high loss with active recv throughput is a bandwidth cliff!
                bool isBlackout = (!hasRecv && rawLoss >= 60.0) || (tel.RttMs >= 950.0 && !hasRecv);
                if (!isBlackout && hasRecv && (!appLimited || grossDeliveredKbps > estBtlBwKbps))
                {
                    RecordMaxDeliverySampleLocked(now, grossDeliveredKbps);
                }

                // Gilbert-Elliott Loss Classification: Separate random wireless loss from real forward queue congestion!
                bool forwardQueueBuilding = (fwdQueueMs >= 22.0) || (smoothedOwdQueueMs >= 18.0 && smoothedOwdTrendMs >= 4.0);
                bool forwardQueueSevere = (fwdQueueMs >= 45.0) || (smoothedOwdQueueMs >= 38.0);
                bool deliveryDeficit = !appLimited && hasSend && hasRecv
                    && tel.ActualSendKbps >= 1200
                    && grossDeliveredKbps < tel.ActualSendKbps * 0.84;

                if (isBlackout)
                {
                    lastLossClass = BoBoLossClass.Blackout;
                }
                else if (forwardQueueSevere || (forwardQueueBuilding && (rawLoss >= 1.5 || deliveryDeficit)) || (rawLoss >= 16.0 && (fwdQueueMs >= 12.0 || deliveryDeficit)))
                {
                    lastLossClass = BoBoLossClass.CongestionOverflow;
                }
                else if (rawLoss >= 0.25)
                {
                    // Queue is empty/flat (fwdQueueMs < 22ms) -> pure wireless random/interference loss!
                    lastLossClass = BoBoLossClass.WirelessRandom;
                }
                else
                {
                    lastLossClass = BoBoLossClass.None;
                }

                // Track pure wireless loss independently for Layer 3 RS-FEC sizing (decays smoothly when clean)
                double wirelessSample = (lastLossClass == BoBoLossClass.WirelessRandom)
                    ? rawLoss
                    : (lastLossClass == BoBoLossClass.CongestionOverflow ? Math.Min(rawLoss * 0.25, 2.0) : 0.0);
                smoothedWirelessLossPct = smoothedWirelessLossPct * 0.55 + wirelessSample * 0.45;
                if (smoothedWirelessLossPct < 0.08) smoothedWirelessLossPct = 0.0;

                // ---------------- LAYER 2: Single Authoritative FSM ----------------
                bool realCongestion = (lastLossClass == BoBoLossClass.CongestionOverflow)
                    || forwardQueueBuilding
                    || (deliveryDeficit && (fwdQueueMs >= 10.0 || smoothedOwdTrendMs >= 2.5));

                if (realCongestion)
                {
                    consecutiveOveruseTicks++;
                    consecutiveCleanTicks = 0;
                }
                else
                {
                    consecutiveOveruseTicks = 0;
                    if (!isBlackout && fwdQueueMs < 10.0) consecutiveCleanTicks++;
                }

                if (!autoEnabled)
                {
                    // Manual mode: honor user target strictly unless severe blackout/queue collapse persists
                    if (forwardQueueSevere && ElapsedMs(lastActionTicks, now) >= 800.0)
                    {
                        currentWireKbps = Math.Max(1500, (int)Math.Round(currentWireKbps * 0.84));
                        lastActionTicks = now;
                        signal = BoBoCongestionSignal.Overuse;
                    }
                    else if (!realCongestion && currentWireKbps < targetWireKbps && ElapsedMs(lastActionTicks, now) >= 600.0)
                    {
                        currentWireKbps = Math.Min(targetWireKbps, currentWireKbps + Math.Max(2000, currentWireKbps / 4));
                        lastActionTicks = now;
                        signal = BoBoCongestionSignal.Normal;
                    }
                    else
                    {
                        signal = realCongestion ? BoBoCongestionSignal.Hold : BoBoCongestionSignal.Normal;
                    }
                    pacingGain = signal == BoBoCongestionSignal.Overuse ? 1.02 : 1.12;
                }
                else if (isBlackout)
                {
                    // During temporary Wi-Fi/5G blackout: hold gentle floor and remember blackout for rapid Startup rebound
                    wasInBlackout = true;
                    state = BoBoBweState.Recover;
                    signal = BoBoCongestionSignal.Overuse;
                    pacingGain = 0.90;
                    if (ElapsedMs(lastActionTicks, now) >= 400.0)
                    {
                        currentWireKbps = Math.Max(2000, (int)Math.Round(currentWireKbps * 0.68));
                        lastActionTicks = now;
                    }
                }
                else
                {
                    if (wasInBlackout && hasRecv && fwdQueueMs < 12.0)
                    {
                        // Link just came back from blackout -> re-enter Startup so bandwidth rebounds to full speed in ~1.2s!
                        wasInBlackout = false;
                        state = BoBoBweState.Startup;
                        stateEnteredTicks = now;
                        lastActionTicks = now;
                        currentWireKbps = Math.Min(targetWireKbps, Math.Max(currentWireKbps, 8000));
                    }
                    StepAutoFsmLocked(now, fwdQueueMs, realCongestion, forwardQueueSevere, deliveryDeficit, grossDeliveredKbps, appLimited);
                }

                // ---------------- LAYER 3: Media Budget Allocator (RS-FEC + BPP FPS/Scale) ----------------
                BoBoMediaAllocation alloc = ComputeMediaAllocationLocked(
                    now, streamWidth, streamHeight, textPriorityMode, rsFecNegotiated, isBlackout);

                changed = (currentWireKbps != prevWire) || (currentFps != prevFps);
                return alloc;
            }
        }

        private void StepAutoFsmLocked(
            long now,
            double fwdQueueMs,
            bool realCongestion,
            bool forwardQueueSevere,
            bool deliveryDeficit,
            double grossDeliveredKbps,
            bool appLimited)
        {
            double sinceStateMs = ElapsedMs(stateEnteredTicks, now);
            double sinceActionMs = ElapsedMs(lastActionTicks, now);

            // 1. Immediate congestion guard from ANY state (single unified Recover path!)
            if (realCongestion && (forwardQueueSevere || consecutiveOveruseTicks >= 2 || (deliveryDeficit && fwdQueueMs >= 12.0) || (state == BoBoBweState.ProbeBw && fwdQueueMs >= 10.0)))
            {
                if (state != BoBoBweState.Recover)
                {
                    state = BoBoBweState.Recover;
                    stateEnteredTicks = now;
                }
                signal = BoBoCongestionSignal.Overuse;
                pacingGain = 0.85;

                if (sinceActionMs >= 200.0)
                {
                    // Anchor directly to observed physical delivery rate when congested so cliffs & bufferbloat drain in 1-2 ticks!
                    int next = (int)Math.Round(currentWireKbps * (forwardQueueSevere ? 0.65 : 0.78));
                    if (grossDeliveredKbps >= 500.0 && !appLimited)
                    {
                        double drainRatio = fwdQueueMs >= 22.0 ? 0.80 : 0.90;
                        int deliveryAnchor = (int)Math.Round(grossDeliveredKbps * drainRatio);
                        if (deliveryAnchor < next) next = deliveryAnchor;
                        if (grossDeliveredKbps < estBtlBwKbps * 0.82)
                        {
                            ResetDeliveryFilterLocked(now, grossDeliveredKbps);
                        }
                    }
                    currentWireKbps = ClampWire(next);
                    lastActionTicks = now;
                }
                return;
            }

            // 2. Periodic anti-Bufferbloat ProbeRtt (every 6.5s when standing queue stays >= 12ms!)
            if (state == BoBoBweState.Cruise && !isLan &&
                ElapsedMs(lastProbeRttTicks, now) >= 6500.0 &&
                (smoothedOwdQueueMs >= 12.0 || (estBtlBwKbps > 0.0 && smoothedOwdQueueMs >= 8.0)))
            {
                state = BoBoBweState.ProbeRtt;
                stateEnteredTicks = now;
                lastProbeRttTicks = now;
                signal = BoBoCongestionSignal.Hold;
                pacingGain = 0.74;
                if (estBtlBwKbps > 500.0)
                {
                    currentWireKbps = ClampWire((int)Math.Round(Math.Min(currentWireKbps, estBtlBwKbps * 0.78)));
                    lastActionTicks = now;
                }
                return;
            }

            // 3. Per-state transitions
            switch (state)
            {
                case BoBoBweState.Startup:
                    signal = BoBoCongestionSignal.Normal;
                    pacingGain = 1.18;
                    if (currentWireKbps >= targetWireKbps)
                    {
                        currentWireKbps = targetWireKbps;
                        state = BoBoBweState.Cruise;
                        stateEnteredTicks = now;
                        lastProbeBwTicks = now;
                    }
                    else if (sinceActionMs >= 250.0)
                    {
                        int step = Math.Max(1800, (int)Math.Round(currentWireKbps * (isLan ? 0.35 : 0.28)));
                        int next = Math.Min(targetWireKbps, currentWireKbps + step);
                        // Do not blindly overshoot an already-known bottleneck ceiling
                        if (estBtlBwKbps > 800.0 && !appLimited && currentWireKbps >= estBtlBwKbps * 1.05 && fwdQueueMs >= 6.0)
                        {
                            state = BoBoBweState.Drain;
                            stateEnteredTicks = now;
                        }
                        else
                        {
                            currentWireKbps = ClampWire(next);
                            lastActionTicks = now;
                        }
                    }
                    break;

                case BoBoBweState.Drain:
                    signal = BoBoCongestionSignal.Hold;
                    pacingGain = 0.84;
                    if (fwdQueueMs < 8.0 || sinceStateMs >= 500.0)
                    {
                        if (estBtlBwKbps > 600.0)
                            currentWireKbps = ClampWire(Math.Min(targetWireKbps, (int)Math.Round(estBtlBwKbps * 0.94)));
                        state = BoBoBweState.Cruise;
                        stateEnteredTicks = now;
                        lastProbeBwTicks = now;
                        lastActionTicks = now;
                    }
                    break;

                case BoBoBweState.Recover:
                    signal = fwdQueueMs >= 12.0 ? BoBoCongestionSignal.Hold : BoBoCongestionSignal.Normal;
                    pacingGain = fwdQueueMs >= 12.0 ? 0.92 : 1.04;
                    if (consecutiveCleanTicks >= 2 && fwdQueueMs < 10.0)
                    {
                        state = BoBoBweState.Cruise;
                        stateEnteredTicks = now;
                        lastProbeBwTicks = now;
                    }
                    break;

                case BoBoBweState.ProbeRtt:
                    signal = BoBoCongestionSignal.Hold;
                    pacingGain = 0.74;
                    if (fwdQueueMs < 4.0 || sinceStateMs >= 320.0)
                    {
                        state = BoBoBweState.Cruise;
                        stateEnteredTicks = now;
                        lastProbeBwTicks = now;
                        if (estBtlBwKbps > 600.0)
                            currentWireKbps = ClampWire(Math.Min(targetWireKbps, (int)Math.Round(estBtlBwKbps * 0.93)));
                        lastActionTicks = now;
                    }
                    break;

                case BoBoBweState.ProbeBw:
                    signal = BoBoCongestionSignal.Normal;
                    pacingGain = 1.12;
                    if (fwdQueueMs >= 10.0)
                    {
                        // Probing hit the real bottleneck -> immediately step back to clean Cruise without bloating router queue!
                        if (estBtlBwKbps > 600.0)
                            currentWireKbps = ClampWire(Math.Min(targetWireKbps, (int)Math.Round(estBtlBwKbps * 0.91)));
                        else
                            currentWireKbps = ClampWire((int)Math.Round(currentWireKbps * 0.90));
                        state = BoBoBweState.Drain;
                        stateEnteredTicks = now;
                        lastActionTicks = now;
                        lastProbeBwTicks = now;
                    }
                    else if (sinceStateMs >= 350.0)
                    {
                        // Probing stayed queue-free! Keep the gained headroom and return to Cruise
                        state = BoBoBweState.Cruise;
                        stateEnteredTicks = now;
                        lastProbeBwTicks = now;
                    }
                    break;

                case BoBoBweState.Cruise:
                default:
                    signal = (fwdQueueMs >= 12.0) ? BoBoCongestionSignal.Hold : BoBoCongestionSignal.Normal;
                    pacingGain = (fwdQueueMs >= 12.0) ? 1.00 : 1.10;

                    // Gently shed minor standing queue (11..21ms) without triggering harsh Recover
                    if (fwdQueueMs >= 11.0 && sinceActionMs >= 300.0)
                    {
                        int shed = (int)Math.Round(currentWireKbps * 0.92);
                        if (estBtlBwKbps > 600.0) shed = Math.Min(shed, (int)Math.Round(estBtlBwKbps * 0.91));
                        currentWireKbps = ClampWire(shed);
                        lastActionTicks = now;
                    }
                    // Periodic gentle bandwidth probing when below target & forward queue is clean!
                    else if (currentWireKbps < targetWireKbps && fwdQueueMs < 6.0)
                    {
                        bool nearKnownCap = estBtlBwKbps > 600.0 && currentWireKbps >= estBtlBwKbps * 0.88;
                        double probeWaitMs = nearKnownCap ? 1700.0 : 950.0;
                        if (ElapsedMs(lastProbeBwTicks, now) >= probeWaitMs)
                        {
                            state = BoBoBweState.ProbeBw;
                            stateEnteredTicks = now;
                            lastProbeBwTicks = now;
                            double frac = nearKnownCap ? 0.10 : (currentWireKbps < 12000 ? 0.24 : 0.16);
                            int step = Math.Max(700, (int)Math.Round(currentWireKbps * frac));
                            currentWireKbps = ClampWire(Math.Min(targetWireKbps, currentWireKbps + step));
                            lastActionTicks = now;
                        }
                    }
                    break;
            }
        }

        private BoBoMediaAllocation ComputeMediaAllocationLocked(
            long now,
            int streamWidth,
            int streamHeight,
            bool textPriorityMode,
            bool rsFecNegotiated,
            bool isBlackout)
        {
            double wLoss = smoothedWirelessLossPct;
            double rtt = smoothedRttMs > 0.1 ? smoothedRttMs : 20.0;
            int burst = recentBurstLen;

            // 1. Smart FEC/NACK split strictly driven by wireless loss + RTT (bounded <= 33%, zero death spiral!)
            int rsK = BoBoRsFec.MaxStripeDataShards; // 24
            int rsM = 0;
            if (rsFecNegotiated)
            {
                if (wLoss >= 7.0 || burst >= 4) { rsK = 12; rsM = 4; }
                else if (wLoss >= 3.2 || burst >= 3) { rsK = 14; rsM = 3; }
                else if (wLoss >= 0.8 || burst >= 2 || (rtt >= 80.0 && wLoss >= 0.3)) { rsK = 16; rsM = 2; }
                else if (rtt >= 45.0) { rsK = 20; rsM = 1; }
                else { rsK = 20; rsM = 0; } // Clean LAN/low-RTT: let 0-overhead NACK handle rare drops!
            }
            else
            {
                // Legacy peer fallback
                if (wLoss >= 3.0) { rsK = 4; rsM = 1; }
                else if (wLoss >= 0.8 || rtt >= 60.0) { rsK = 6; rsM = 1; }
                else { rsK = 8; rsM = 0; }
            }

            double fecFactor = rsM > 0 ? ((double)(rsK + rsM) / rsK) : 1.0;
            double headerAndRtx = 1.055 + Math.Min(0.06, wLoss * 0.008);
            int encKbps = Math.Max(450, Math.Min(MaxWireKbps, (int)Math.Floor(currentWireKbps / (fecFactor * headerAndRtx))));

            // 2. BPP-normalized FPS & Dynamic Resolution Scaling solver
            int w = streamWidth > 0 ? streamWidth : 1920;
            int h = streamHeight > 0 ? streamHeight : 1080;
            double pixels = Math.Max(640.0 * 360.0, (double)w * h);
            double curBpp = (encKbps * 1000.0) / (pixels * Math.Max(15, currentFps));

            if (autoEnabled && !isLan && !isBlackout)
            {
                if (textPriorityMode)
                {
                    currentScale = 1.0;
                    double minSharpBpp = 0.038;
                    if (curBpp < minSharpBpp && currentFps > 30)
                    {
                        if (lowBppSinceTicks == 0) lowBppSinceTicks = now;
                        healthySinceTicks = 0;
                        if (ElapsedMs(lowBppSinceTicks, now) >= 1200.0)
                        {
                            currentFps = StepDownFps(currentFps);
                            lowBppSinceTicks = now;
                        }
                    }
                    else
                    {
                        lowBppSinceTicks = 0;
                        int nextUp = StepUpFps(currentFps, targetFps);
                        double upBpp = (encKbps * 1000.0) / (pixels * nextUp);
                        if (nextUp > currentFps && upBpp >= minSharpBpp * 1.30 && signal == BoBoCongestionSignal.Normal)
                        {
                            if (healthySinceTicks == 0) healthySinceTicks = now;
                            if (ElapsedMs(healthySinceTicks, now) >= 1500.0)
                            {
                                currentFps = nextUp;
                                healthySinceTicks = now;
                            }
                        }
                        else
                        {
                            healthySinceTicks = 0;
                        }
                    }
                }
                else
                {
                    // Motion/Game mode: keep >= 60fps whenever possible, apply smooth DRS before dropping below 60Hz
                    int minFluentFps = Math.Min(targetFps, 60);
                    if (curBpp < 0.026 && currentScale > 0.76)
                    {
                        currentScale = currentScale > 0.90 ? 0.85 : 0.75;
                    }
                    else if (curBpp >= 0.055 && currentScale < 1.0 && signal == BoBoCongestionSignal.Normal)
                    {
                        currentScale = currentScale < 0.82 ? 0.85 : 1.0;
                    }
                    double scaledPixels = pixels * currentScale * currentScale;
                    double scaledBpp = (encKbps * 1000.0) / (scaledPixels * Math.Max(15, currentFps));
                    if (scaledBpp < 0.024 && currentFps > 30)
                    {
                        if (lowBppSinceTicks == 0) lowBppSinceTicks = now;
                        if (ElapsedMs(lowBppSinceTicks, now) >= 1200.0)
                        {
                            currentFps = currentFps > minFluentFps ? minFluentFps : 30;
                            lowBppSinceTicks = now;
                        }
                    }
                    else if (currentFps < targetFps && signal == BoBoCongestionSignal.Normal)
                    {
                        lowBppSinceTicks = 0;
                        int nextUp = StepUpFps(currentFps, targetFps);
                        if ((encKbps * 1000.0) / (scaledPixels * nextUp) >= 0.042)
                        {
                            if (healthySinceTicks == 0) healthySinceTicks = now;
                            if (ElapsedMs(healthySinceTicks, now) >= 1400.0)
                            {
                                currentFps = nextUp;
                                healthySinceTicks = now;
                            }
                        }
                    }
                }
            }
            else if (isLan)
            {
                currentFps = targetFps;
                currentScale = 1.0;
            }

            return new BoBoMediaAllocation
            {
                WireBudgetKbps = currentWireKbps,
                EncoderBitrateKbps = encKbps,
                PacerWireKbps = currentWireKbps,
                PacingHeadroom = pacingGain,
                RecommendedFps = currentFps,
                RecommendedScale = currentScale,
                RsParityPerStripe = rsM,
                RsStripeDataShards = rsK,
                Signal = signal
            };
        }

        private void RecordMaxDeliverySampleLocked(long nowTicks, double deliveryKbps)
        {
            long sec = nowTicks / Stopwatch.Frequency;
            int idx = (int)(Math.Abs(sec) % DeliveryWindowSlots);
            if (deliveryBucketSec[idx] != sec)
            {
                deliveryBucketSec[idx] = sec;
                deliveryBuckets[idx] = deliveryKbps;
            }
            else if (deliveryKbps > deliveryBuckets[idx])
            {
                deliveryBuckets[idx] = deliveryKbps;
            }
            double maxVal = 0.0;
            for (int i = 0; i < DeliveryWindowSlots; i++)
            {
                if (sec - deliveryBucketSec[i] <= DeliveryWindowSlots && deliveryBuckets[i] > maxVal)
                    maxVal = deliveryBuckets[i];
            }
            estBtlBwKbps = maxVal;
        }

        private void ResetDeliveryFilterLocked(long nowTicks, double newCapKbps)
        {
            long sec = nowTicks / Stopwatch.Frequency;
            for (int i = 0; i < DeliveryWindowSlots; i++)
            {
                deliveryBucketSec[i] = sec;
                deliveryBuckets[i] = newCapKbps;
            }
            estBtlBwKbps = newCapKbps;
        }

        private static int StepDownFps(int fps)
        {
            if (fps > 120) return 120;
            if (fps > 90) return 90;
            if (fps > 60) return 60;
            if (fps > 45) return 45;
            return 30;
        }

        private static int StepUpFps(int fps, int target)
        {
            int next;
            if (fps < 45) next = 45;
            else if (fps < 60) next = 60;
            else if (fps < 90) next = 90;
            else if (fps < 120) next = 120;
            else next = target;
            return Math.Min(target, next);
        }

        private static int ClampWire(int kbps) { return Math.Max(MinWireKbps, Math.Min(MaxWireKbps, kbps)); }
        private static int ClampFps(int fps) { return Math.Max(15, Math.Min(240, fps)); }
        private static double ElapsedMs(long from, long to) { return (to - from) * 1000.0 / Stopwatch.Frequency; }
    }
}
