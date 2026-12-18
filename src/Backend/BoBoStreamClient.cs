using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DualRemote
{
    internal sealed class BoBoHostProbeResult
    {
        internal bool Reachable;
        internal bool IsBoBoHost;
        internal bool AllowIncoming;
        internal string AllowIncomingReason = "";
        internal bool Authorized;
        internal bool SessionOnly;
        internal string Host = "";
        internal int Port = BoBoProtocol.DefaultTcpPort;
        internal string HostNodeId = "";
        internal string HostDeviceCode = "";
        internal string HostName = "";
        internal string HostThumbprint = "";
        internal string Platform = BoBoProtocol.PlatformWindows;
        internal string HostControlMode = BoBoProtocol.ControlModeFull;
        internal int ScreenOrientation = 0;
        internal string Nonce = "";
        internal List<BoBoMonitorDescriptor> Monitors = new List<BoBoMonitorDescriptor>();
        internal List<string> LanIps = new List<string>();
        internal List<string> PublicIpv6s = new List<string>();
        internal List<string> TailnetIps = new List<string>();
        internal int HostListeningTcpPort;
        internal bool UdpSupported;
        internal double HandshakeRttMs;
        internal IPAddress ConnectedAddress;
        internal IPAddress LocalAddress;
        internal bool TransientFailure;
        internal bool ConnectionRefused;
        internal bool IdentityConflict;
        internal string Error = "";
    }

    internal sealed class BoBoStreamStartOptions
    {
        internal string Host = "";
        internal int Port = BoBoProtocol.DefaultTcpPort;
        internal int MonitorIndex = 0;
        internal int Width = 1920;
        internal int Height = 1080;
        internal int Fps = 60;
        internal int BitrateKbps = 10000;
        internal bool AutoBitrate = true;
        internal bool FreeMouse = true;
        internal bool MuteHostAudio = false;
        internal bool PreferCompressedAudio = true;
        internal bool PreferHevc = true;
        internal bool Chroma444 = false;
        internal bool RequestPrivacy = false;
        internal bool LockOnDisconnect = false;
        internal bool RestoreHostAudio = true;
        internal bool SuperDisplay = true;
        internal int ClientWidth = 0;
        internal int ClientHeight = 0;
        internal bool ClientFullscreen;
        internal bool IsCustomRelay = false;
        internal int RelayUdpPort = 0;
        internal bool StrictUdpProxyOnly = false;
        internal string V8RelayBaseUrl = "";
        internal string V8TargetDeviceCode = "";
        internal string CustomStunHost = "";
        internal int CustomStunPort = 0;
        internal string ExpectedHostNodeId = "";
        internal string ExpectedHostThumbprint = "";
        internal bool PreserveNativeResolution = false;
        internal bool PreserveTierResolution = false;
        internal bool ClipboardSync = true;
        internal int ConnectTimeoutMs = 0;
    }

    internal sealed class BoBoReconfigureResult
    {
        internal bool Ok;
        internal int RequestId;
        internal int MonitorIndex;
        internal int Width;
        internal int Height;
        internal int NativeDesktopWidth;
        internal int NativeDesktopHeight;
        internal int Fps;
        internal int BitrateKbps;
        internal int TargetBitrateKbps;
        internal int HostDisplayHz;
        internal int DisplayScalePercent;
        internal string VideoCodec;
        internal bool Chroma444;
        internal string Error;
        internal string Notice;
    }

    internal sealed class BoBoDisplayState
    {
        internal const int Version = 2;
        internal int RequestId;
        internal int MonitorIndex;
        internal int StreamWidth;
        internal int StreamHeight;
        internal int DesktopWidth;
        internal int DesktopHeight;
        internal int NativeDesktopWidth;
        internal int NativeDesktopHeight;
        internal int ViewportWidth;
        internal int ViewportHeight;
        internal bool Active;
        internal bool NativeMatch;
        internal bool DesktopModeChanged;

        internal static BoBoDisplayState Parse(Dictionary<string, object> message, bool isDisplayReply, bool supportsViewport)
        {
            return new BoBoDisplayState
            {
                RequestId = BoBoProtocol.GetInt(message, "displayRequestId", 0),
                MonitorIndex = BoBoProtocol.GetInt(message, "monitorIndex", -1),
                // Legacy SET_SUPER_DISPLAY replies describe the desktop, so they cannot update video geometry.
                StreamWidth = isDisplayReply && !supportsViewport ? 0 : BoBoProtocol.GetInt(message, "width", 0),
                StreamHeight = isDisplayReply && !supportsViewport ? 0 : BoBoProtocol.GetInt(message, "height", 0),
                DesktopWidth = BoBoProtocol.GetInt(message, "desktopWidth", 0),
                DesktopHeight = BoBoProtocol.GetInt(message, "desktopHeight", 0),
                NativeDesktopWidth = BoBoProtocol.GetInt(message, "nativeDesktopWidth", 0),
                NativeDesktopHeight = BoBoProtocol.GetInt(message, "nativeDesktopHeight", 0),
                ViewportWidth = BoBoProtocol.GetInt(message, "clientWidth", 0),
                ViewportHeight = BoBoProtocol.GetInt(message, "clientHeight", 0),
                Active = BoBoProtocol.GetBool(message, isDisplayReply ? "active" : "superDisplayActive", false),
                NativeMatch = supportsViewport && BoBoProtocol.GetBool(message, isDisplayReply ? "nativeMatch" : "superDisplayNativeMatch", false),
                DesktopModeChanged = supportsViewport && BoBoProtocol.GetBool(message, "desktopModeChanged", false)
            };
        }
    }

    /// <summary>
    /// BoBo V6 全内置主控端客户端（TLS 1.2 + 进程内 BoBoCore.dll 硬件解码渲染与文件传输）：
    /// - 仅连接运行 BoBo远程 的目标端口 49810，彻底杜绝误连外部 Sunshine / Moonlight / RustDesk；
    /// - 支持毫秒级探测、4 位临时配对码 HMAC 认证、实时推流/切屏/画质热切换、直接防窥控制与 SHA-256 文件传输。
    /// </summary>
    internal sealed class BoBoStreamClient : IDisposable
    {
        private readonly BoBoIdentityStore identity;
        private readonly ConcurrentQueue<PendingSend> sendQueue = new ConcurrentQueue<PendingSend>();
        private readonly object sendLoopGate = new object();
        private bool sendLoopRunning;
        private int pendingMoveKind; // 0=none, 1=MouseAbs, 2=MouseRel
        private BoBoInputPacket pendingMoveAbs;
        private int pendingMoveDx;
        private int pendingMoveDy;

        private sealed class PendingSend
        {
            internal BoBoPacketType Type;
            internal uint Flags;
            internal byte[] Payload;
            internal TaskCompletionSource<bool> Completion;
            internal CancellationTokenRegistration CancelReg;
            internal bool BypassCancellation;
        }

        private TcpClient tcp;
        private SslStream ssl;
        private CancellationTokenSource cts;
        private BoBoCoreInterop.BoBoClientNativeHandle nativeClient;
        private volatile bool connected;
        private volatile bool sessionEstablished;
        private int disconnectSent;
        private volatile string forcedDisconnectReason;
        private long lastRxTicks;
        private double latestRttMs;
        private double latestPacketLossPct;
        private int activeBitrateKbps;
        private int targetBitrateKbps;
        private int encoderBitrateKbps;
        private int hostMeasuredSendKbps;
        private int hostUdpSendBufBytes;
        private int hostUdpRecvBufBytes;
        private int clientUdpSendBufBytes;
        private int clientUdpRecvBufBytes;
        private long clientMediaBytesAccum;
        private long lastRecvSampleTicks;
        private long lastRecvSampleBytes;
        private int clientMeasuredRecvKbps;
        private volatile bool lastRestoreHostAudio = true;
        private string connectedHostNodeId = "";
        private string connectedHostThumbprint = "";
        private long videoFramesReceived;
        private volatile bool hostBandwidthLimited;
        private volatile bool remotePrivacyActive;
        private volatile string lastDisconnectCode = "";
        private volatile bool lastDisconnectAllowsAutoReconnect = true;
        private List<BoBoMonitorDescriptor> remoteMonitors = new List<BoBoMonitorDescriptor>();

        private sealed class UdpProbeCandidate
        {
            internal uint ProbeId;
            internal IPEndPoint EndPoint;
            internal string Kind;
            internal int Rank;
            internal long LastRxTicks;
            internal byte[] HelloPayload;
            internal byte[] ForceHelloPayload;
        }

        internal static bool ShouldRefreshActiveUdpSilenceTimer(bool isUdpActive, uint currentActiveProbeId, uint replyProbeId, bool isLegacyReply)
        {
            if (!isUdpActive) return true;
            if (isLegacyReply) return currentActiveProbeId == 0;
            return replyProbeId != 0 && replyProbeId == currentActiveProbeId;
        }

        internal static bool ShouldTriggerUdpZeroVideoFallback(
            bool isUdpActive,
            long activatedAtTicks,
            long lastVideoFrameTicks,
            long nowTicks,
            long tickFrequency,
            out bool shouldNudgePli)
        {
            shouldNudgePli = false;
            if (!isUdpActive || tickFrequency <= 0 || activatedAtTicks <= 0) return false;
            if (lastVideoFrameTicks <= 0)
            {
                double waitMs = (nowTicks - activatedAtTicks) * 1000.0 / tickFrequency;
                shouldNudgePli = waitMs >= 1000.0 && waitMs < 2800.0;
                return waitMs >= 2800.0;
            }
            double silentVideoMs = (nowTicks - lastVideoFrameTicks) * 1000.0 / tickFrequency;
            shouldNudgePli = silentVideoMs >= 2500.0 && silentVideoMs < 5000.0;
            return silentVideoMs >= 5000.0;
        }

        internal static bool ShouldSendTcpPingTick(bool isUdpActive, int tickIndex)
        {
            if (!isUdpActive) return true;
            return tickIndex >= 0 && (tickIndex % 4) == 0;
        }

        internal static bool ShouldSendUdpHelloProbe(
            bool isUdpActive,
            long nowTicks,
            long suppressUntilTicks,
            bool hostQualityRouting,
            out byte helloFlags)
        {
            helloFlags = 0x00;
            if (!isUdpActive)
            {
                if (nowTicks < suppressUntilTicks) return false;
                helloFlags = hostQualityRouting ? (byte)0x02 : (byte)0x00;
                return true;
            }
            if (hostQualityRouting)
            {
                helloFlags = 0x02;
                return true;
            }
            return true;
        }

        // Optional V6.3 Encrypted UDP+FEC low-latency transport channel (auto-upgrades from TCP+TLS when reachable)
        private readonly object udpGate = new object();
        private UdpClient udpClient;
        private IPEndPoint udpRemoteEp;
        private BoBoUdpCrypto udpCrypto;
        private BoBoUdpVideoAssembler udpAssembler;
        private BoBoUdpInputCodec udpInputCodec;
        private volatile bool udpActive;
        private volatile bool udpBlocked;
        private int udpEverActivated;
        private int transportFallbackCount;
        private readonly object rttSampleGate = new object();
        private readonly double[] rttSampleRing = new double[256];
        private int rttSampleHead;
        private int rttSampleCount;
        private volatile bool udpNackNegotiated;
        private volatile bool routedViaEmbeddedTailnet;
        private BoBoStreamStartOptions lastStartOptions;
        private volatile int activeVideoCodecId = BoBoCoreInterop.VideoCodecH264;
        private volatile IPEndPoint v8UdpRelayEp;
        private volatile byte[] v8UdpHeader21;
        private volatile BoBoV8PairTicket activeV8Ticket;
        private volatile string activeUdpPathKind = "";
        private volatile int activeUdpPathRank;
        private volatile uint activeUdpProbeId;
        private volatile bool hostSupportsQualityRouting;
        private readonly BoBoUdpPathQualitySelector udpPathSelector = new BoBoUdpPathQualitySelector();
        private int embeddedUdpBridgePort;
        private UdpClient preBoundUdp;
        private readonly BoBoNatTraversal.StunProbeSession clientStunSession = new BoBoNatTraversal.StunProbeSession();
        private readonly ConcurrentDictionary<uint, UdpProbeCandidate> udpProbeTable =
            new ConcurrentDictionary<uint, UdpProbeCandidate>();
        private int nextUdpProbeId;
        private volatile bool udpCandidatesUpdated;
        private long lastUdpRxTicks;
        private long udpActivatedAtTicks;
        private long lastUdpVideoFrameRxTicks;
        private long lastUdpVideoPliTicks;
        private long lastRecoveryPollTicks;
        private long udpFallbackSuppressUntilTicks;
        private long lastUdpMoveSentTicks;
        private bool hasDeferredUdpAbsMove;
        private BoBoInputPacket deferredUdpAbsMove;
        private int deferredUdpRelDx;
        private int deferredUdpRelDy;
        private int udpMoveFlushScheduled;
        private bool hasRedundantAbsMove;
        private BoBoInputPacket redundantAbsMove;
        private int udpDiscreteRedundantScheduled;
        private long udpDiscreteRedundantDueTicks;
        private double latestJitterMs;
        private double prevUdpRttMs;
        private double latestTlsRttMs;
        private BoBoNatTraversal.RouterPortMappingLease activeRouterLease;
        private int lastCursorSeq;
        private long lastDecodeQueueIdrReqTicks;
        private long decodeQueueIdrRequests;
        private int nextControlRequestId;

        internal event Action<List<BoBoMonitorDescriptor>, int, int, int> StreamStarted;
        internal event Action<bool, bool, int, int> SuperDisplayStateChanged;
        internal event Action<BoBoDisplayState> DisplayStateChanged;
        internal event Action<string, string> StreamError;
        internal event Action<string, string> HostNoticeReceived;
        internal event Action<string> Disconnected;
        internal event Action<bool> RemotePrivacyStateChanged;
        internal event Action<bool, bool, bool, int, string> PrivacyAckReceived;
        internal event Action<bool, bool, bool, int, string> HostMuteStateChanged;
        internal event Action<bool, bool, bool, int, string> ClipboardSyncStateChanged;
        internal event Action<bool, bool> DisconnectPolicyConfirmed;
        internal event Action<bool, bool, bool, int, string> DisconnectPolicyStateChanged;
        internal event Action<double> RttUpdated;
        internal event Action<int, int> LiveBitrateUpdated;
        internal event Action<BoBoReconfigureResult> ReconfigureCompleted;
        internal event Action<bool, int, string> DisplayScaleStateChanged;
        internal event Action<bool, int, int, string> DisplayScaleAckReceived;
        internal event Action<byte[], bool, int, int> RawVideoFrameReceived;
        internal event Action<byte[], bool, int, int> Lossless444FrameReceived;
        internal event Action<string> RemoteClipboardTextReceived;
        internal event Action<byte[]> RemoteClipboardImageReceived;

        internal bool SuperDisplayActive { get; private set; }
        internal bool SuperDisplayNativeMatch { get; private set; }
        internal bool SupportsSuperDisplayViewport { get; private set; }
        internal bool HostCursorComposited { get; private set; }
        internal bool InitialClipboardSyncActive { get; private set; }
        internal bool InitialHostMuted { get; private set; }
        internal int InitialDisplayScalePercent { get; private set; }
        internal int InitialHostDisplayHz { get; private set; }
        internal int InitialNativeDesktopWidth { get; private set; }
        internal int InitialNativeDesktopHeight { get; private set; }
        internal string RemotePlatform { get; private set; }
        internal string RemoteHostControlMode { get; private set; }
        internal bool RemotePrivacyActive { get { return remotePrivacyActive; } }
        internal string LastDisconnectCode { get { return lastDisconnectCode ?? ""; } }
        internal bool LastDisconnectAllowsAutoReconnect { get { return lastDisconnectAllowsAutoReconnect; } }
        internal bool IsSessionOnly { get; private set; }

        internal BoBoStreamClient(BoBoIdentityStore identityStore)
        {
            identity = identityStore ?? BoBoIdentityStore.Default;
        }

        internal bool IsConnected { get { return connected; } }
        internal bool IsUdpActive { get { return udpActive; } }
        internal bool IsUdpBlocked { get { return udpBlocked; } }
        internal int TransportFallbackCount { get { return Volatile.Read(ref transportFallbackCount); } }
        internal bool IsDirectUdpPromoted { get { return udpActive && activeUdpPathRank >= 40; } }

        private void RecordRttSample(double rttMs)
        {
            if (rttMs <= 0.0 || rttMs >= 10000.0) return;
            lock (rttSampleGate)
            {
                rttSampleRing[rttSampleHead] = rttMs;
                rttSampleHead = (rttSampleHead + 1) % rttSampleRing.Length;
                if (rttSampleCount < rttSampleRing.Length) rttSampleCount++;
            }
        }

        internal void GetRttPercentiles(out double p50, out double p95, out double p99)
        {
            p50 = p95 = p99 = 0.0;
            double[] snap;
            lock (rttSampleGate)
            {
                if (rttSampleCount == 0)
                {
                    if (latestRttMs > 0.0) p50 = p95 = p99 = Math.Round(latestRttMs, 1);
                    return;
                }
                snap = new double[rttSampleCount];
                int start = (rttSampleHead - rttSampleCount + rttSampleRing.Length) % rttSampleRing.Length;
                for (int i = 0; i < rttSampleCount; i++)
                    snap[i] = rttSampleRing[(start + i) % rttSampleRing.Length];
            }
            Array.Sort(snap);
            p50 = Math.Round(snap[Math.Max(0, Math.Min(snap.Length - 1, (int)Math.Ceiling(0.50 * snap.Length) - 1))], 1);
            p95 = Math.Round(snap[Math.Max(0, Math.Min(snap.Length - 1, (int)Math.Ceiling(0.95 * snap.Length) - 1))], 1);
            p99 = Math.Round(snap[Math.Max(0, Math.Min(snap.Length - 1, (int)Math.Ceiling(0.99 * snap.Length) - 1))], 1);
        }
        internal bool IsUdpNackActive { get { return udpActive && udpNackNegotiated; } }
        internal string ConnectedHostNodeId { get { return connectedHostNodeId ?? ""; } }
        internal string ConnectedHostThumbprint { get { return connectedHostThumbprint ?? ""; } }
        internal string ActiveVideoCodecLabel
        {
            get { return activeVideoCodecId == BoBoCoreInterop.VideoCodecHevc ? "H.265" : "H.264"; }
        }
        internal string ActiveUdpPathLabel
        {
            get
            {
                if (!udpActive || string.IsNullOrEmpty(activeUdpPathKind)) return "";
                return BoBoUdpCandidate.FormatDisplayLabel(activeUdpPathKind);
            }
        }
        internal string ActiveTransportLabel
        {
            get
            {
                if (routedViaEmbeddedTailnet)
                {
                    if (udpActive)
                    {
                        string prefix = activeUdpPathRank >= 40
                            ? BoBoUdpCandidate.FormatDisplayLabel(activeUdpPathKind)
                            : "内置跨网";
                        return prefix + " · " + (udpNackNegotiated ? "UDP+FEC/NACK" : "UDP+FEC");
                    }
                    return "内置跨网 · WireGuard";
                }
                return udpActive ? (udpNackNegotiated ? "UDP+FEC/NACK" : "UDP+FEC") : "TCP+TLS";
            }
        }
        internal double LatestRttMs { get { return latestRttMs; } }
        internal double LatestJitterMs { get { return latestJitterMs; } }
        internal double LatestPacketLossPct { get { return latestPacketLossPct; } }
        internal int UdpFecRecoveredPackets { get { BoBoUdpVideoAssembler a = udpAssembler; return a != null ? a.FecRecoveredPackets : 0; } }
        internal int UdpNackRecoveredPackets { get { BoBoUdpVideoAssembler a = udpAssembler; return a != null ? a.NackRecoveredPackets : 0; } }
        internal int UdpDroppedFrames { get { BoBoUdpVideoAssembler a = udpAssembler; return a != null ? a.DroppedIncompleteFrames : 0; } }
        internal int ActiveBitrateKbps { get { return activeBitrateKbps; } }
        internal int TargetBitrateKbps { get { return targetBitrateKbps > 0 ? targetBitrateKbps : activeBitrateKbps; } }
        internal int EncoderBitrateKbps { get { return encoderBitrateKbps > 0 ? encoderBitrateKbps : ActiveBitrateKbps; } }
        internal int HostMeasuredSendKbps { get { return Volatile.Read(ref hostMeasuredSendKbps); } }
        internal bool HostBandwidthLimited { get { return hostBandwidthLimited; } }
        internal int HostUdpSendBufBytes { get { return Volatile.Read(ref hostUdpSendBufBytes); } }
        internal int HostUdpRecvBufBytes { get { return Volatile.Read(ref hostUdpRecvBufBytes); } }
        internal int ClientUdpSendBufBytes { get { return Volatile.Read(ref clientUdpSendBufBytes); } }
        internal int ClientUdpRecvBufBytes { get { return Volatile.Read(ref clientUdpRecvBufBytes); } }
        internal int ClientMeasuredRecvKbps
        {
            get
            {
                long now = Stopwatch.GetTimestamp();
                long prev = Interlocked.Read(ref lastRecvSampleTicks);
                long curBytes = Interlocked.Read(ref clientMediaBytesAccum);
                if (prev == 0)
                {
                    Interlocked.CompareExchange(ref lastRecvSampleTicks, now, 0);
                    Interlocked.Exchange(ref lastRecvSampleBytes, curBytes);
                    return Volatile.Read(ref clientMeasuredRecvKbps);
                }
                double sec = (now - prev) / (double)Stopwatch.Frequency;
                if (sec >= 0.20 && Interlocked.CompareExchange(ref lastRecvSampleTicks, now, prev) == prev)
                {
                    long prevBytes = Interlocked.Exchange(ref lastRecvSampleBytes, curBytes);
                    long dBytes = curBytes - prevBytes;
                    if (dBytes < 0) dBytes = 0;
                    int kbps = (int)Math.Round((dBytes * 8.0) / (sec * 1000.0));
                    Volatile.Write(ref clientMeasuredRecvKbps, kbps);
                }
                return Volatile.Read(ref clientMeasuredRecvKbps);
            }
        }
        internal long VideoFramesReceived { get { return Interlocked.Read(ref videoFramesReceived); } }
        internal long DecodeQueueIdrRequests { get { return Interlocked.Read(ref decodeQueueIdrRequests); } }
        internal List<BoBoMonitorDescriptor> RemoteMonitors { get { return remoteMonitors; } }

        private const string PinMismatchMessage = "目标设备的 TLS 证书指纹与本地配对记录不一致。请核对设备后移除旧授权并重新配对。";

        internal static void ClassifyHandshakeException(
            Exception ex,
            CancellationToken timeoutCt,
            CancellationToken callerCt,
            int port,
            string targetLabel,
            out bool isCallerCanceled,
            out bool isTransient,
            out string friendlyError)
        {
            var agg = ex as AggregateException;
            if (agg != null)
            {
                AggregateException flat = agg.Flatten();
                if (flat.InnerExceptions.Count > 0) ex = flat.InnerExceptions[0];
            }

            bool hasCanceled = false;
            bool hasDisposed = false;
            bool hasEof = false;
            bool hasAuth = false;
            bool hasIo = false;
            SocketException sockEx = null;
            for (Exception cur = ex; cur != null; cur = cur.InnerException)
            {
                if (cur is OperationCanceledException || cur is TimeoutException) hasCanceled = true;
                if (cur is ObjectDisposedException) hasDisposed = true;
                if (cur is EndOfStreamException) hasEof = true;
                if (cur is AuthenticationException) hasAuth = true;
                if (cur is IOException) hasIo = true;
                if (sockEx == null) sockEx = cur as SocketException;
            }

            bool callerCancelled = false;
            try { callerCancelled = callerCt.CanBeCanceled && callerCt.IsCancellationRequested; } catch { }
            if (callerCancelled)
            {
                isCallerCanceled = true;
                isTransient = false;
                friendlyError = "已取消连接。";
                return;
            }

            bool timedOut = false;
            try { timedOut = timeoutCt.CanBeCanceled && timeoutCt.IsCancellationRequested; } catch { }
            if (timedOut || hasCanceled)
            {
                isCallerCanceled = false;
                isTransient = true;
                friendlyError = "连接" + targetLabel + "超时。若为首次跨网唤醒，请稍候或重试。";
                return;
            }

            if (sockEx != null)
            {
                SocketError se = sockEx.SocketErrorCode;
                isCallerCanceled = false;
                isTransient = (se == SocketError.TimedOut ||
                               se == SocketError.ConnectionReset ||
                               se == SocketError.ConnectionAborted ||
                               se == SocketError.Interrupted ||
                               se == SocketError.OperationAborted ||
                               se == SocketError.TryAgain ||
                               se == SocketError.HostUnreachable ||
                               se == SocketError.NetworkUnreachable);
                friendlyError = se == SocketError.ConnectionRefused
                    ? ("未检测到对方打开 BoBo远程（端口 " + port + " 未开放）。请先在被控端启动 BoBo远程。")
                    : ("无法连接" + targetLabel + "（网络或端口 " + port + " 暂未响应），请确认对方已打开 BoBo远程 且网络互通。");
                return;
            }

            if (hasDisposed)
            {
                isCallerCanceled = false;
                isTransient = true;
                friendlyError = "连接通道在握手中已重置，请重试连接。";
                return;
            }

            if (hasEof || (hasAuth && hasIo))
            {
                isCallerCanceled = false;
                isTransient = true;
                friendlyError = "对方网络在线，但被控服务尚未完成握手（端口 " + port + " 连接中断），请确认被控端已打开最新 BoBo远程。";
                return;
            }

            isCallerCanceled = false;
            isTransient = false;
            friendlyError = "连接" + targetLabel + "失败：" + (ex != null ? ex.Message : "未知异常");
        }

        internal static bool IsConnectionRefusedException(Exception ex)
        {
            var agg = ex as AggregateException;
            if (agg != null)
            {
                AggregateException flat = agg.Flatten();
                for (int i = 0; i < flat.InnerExceptions.Count; i++)
                {
                    if (IsConnectionRefusedException(flat.InnerExceptions[i])) return true;
                }
            }
            for (Exception cur = ex; cur != null; cur = cur.InnerException)
            {
                var se = cur as SocketException;
                if (se != null && se.SocketErrorCode == SocketError.ConnectionRefused) return true;
            }
            return false;
        }

        private static bool HasPinMismatch(BoBoIdentityStore store, string nodeId, string serverThumb)
        {
            BoBoAuthorizedPeer peer = store.FindPeerByNodeId(nodeId);
            return peer != null && !BoBoIdentityStore.FixedTimeEqualsHex(peer.CertThumbprint, serverThumb);
        }

        internal static Task<BoBoHostProbeResult> ProbeHostAsync(
            string host,
            int port,
            BoBoIdentityStore identityStore,
            int timeoutMs,
            CancellationToken ct)
        {
            return ProbeHostAsync(host, port, identityStore, timeoutMs, ct, null, null);
        }

        internal static async Task<BoBoHostProbeResult> ProbeHostAsync(
            string host,
            int port,
            BoBoIdentityStore identityStore,
            int timeoutMs,
            CancellationToken ct,
            string expectedNodeId,
            string expectedThumbprint,
            string v8RelayBaseUrl = null,
            string v8TargetDeviceCode = null)
        {
            var res = new BoBoHostProbeResult { Host = host ?? "", Port = port > 0 ? port : BoBoProtocol.DefaultTcpPort };
            BoBoIdentityStore id = identityStore ?? BoBoIdentityStore.Default;
            id.EnsureLoaded();

            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeoutCts.CancelAfter(timeoutMs > 0 ? timeoutMs : 5000);
                using (var client = new TcpClient())
                using (timeoutCts.Token.Register(delegate { try { client.Close(); } catch { } }))
                {
                    try
                    {
                        BoBoHostServer.DisableSocketInheritance(client.Client);
                        client.NoDelay = true;
                        bool viaEmbedded = await ConnectWithCancelAsync(
                            client, res.Host, res.Port, timeoutCts.Token, v8RelayBaseUrl, v8TargetDeviceCode, id.NodeId).ConfigureAwait(false);
                        res.Reachable = true;
                        if (viaEmbedded)
                        {
                            IPAddress targetIp;
                            if (IPAddress.TryParse(res.Host, out targetIp))
                                res.ConnectedAddress = targetIp;
                            res.LocalAddress = null;
                        }
                        else
                        {
                            res.ConnectedAddress = ((IPEndPoint)client.Client.RemoteEndPoint).Address;
                            res.LocalAddress = ((IPEndPoint)client.Client.LocalEndPoint).Address;
                        }

                        string serverThumb = "";
                        using (var sslStream = new SslStream(client.GetStream(), false,
                            delegate(object sender, X509Certificate cert, X509Chain chain, SslPolicyErrors errs)
                            {
                                if (cert != null) serverThumb = BoBoIdentityStore.ComputeCertSha256Hex(cert.GetRawCertData());
                                return cert != null;
                            }))
                        {
                            await sslStream.AuthenticateAsClientAsync("BoBoRemote-V6-Node", null, SslProtocols.Tls12, false).ConfigureAwait(false);
                            long helloStart = Stopwatch.GetTimestamp();
                            await SendHelloAsync(sslStream, id, timeoutCts.Token).ConfigureAwait(false);
                            BoBoFrame? reply = await BoBoProtocol.ReadOneFrameAsync(sslStream, timeoutCts.Token, BoBoProtocol.MaxPreAuthPayloadBytes).ConfigureAwait(false);
                            res.HandshakeRttMs = (Stopwatch.GetTimestamp() - helloStart) * 1000.0 / Stopwatch.Frequency;
                            if (!reply.HasValue || reply.Value.Type != BoBoPacketType.ControlJson)
                            {
                                res.Error = "目标主机未返回有效的 BoBo V6 握手响应。";
                                return res;
                            }

                            var ack = BoBoProtocol.ParseJsonPayload(reply.Value.Payload);
                            if (ack == null || BoBoProtocol.GetStr(ack, "protocol", "") != BoBoProtocol.ProtocolMagic)
                            {
                                res.Error = "目标地址并非 BoBo远程 V6 客户端。";
                                return res;
                            }

                            if (string.IsNullOrEmpty(serverThumb))
                            {
                                res.Error = "未能从 TLS 握手提取目标主机证书指纹。";
                                return res;
                            }
                            res.HostNodeId = BoBoProtocol.GetStr(ack, "nodeId", "");
                            if ((!string.IsNullOrEmpty(expectedNodeId) &&
                                 !string.Equals(res.HostNodeId, expectedNodeId, StringComparison.OrdinalIgnoreCase)) ||
                                (!string.IsNullOrEmpty(expectedThumbprint) &&
                                 !BoBoIdentityStore.FixedTimeEqualsHex(serverThumb, expectedThumbprint)))
                            {
                                res.IsBoBoHost = false;
                                res.IdentityConflict = true;
                                res.Error = "目标地址当前响应的设备身份与所选设备不符，已跳过该地址。";
                                return res;
                            }
                            if (HasPinMismatch(id, res.HostNodeId, serverThumb))
                            {
                                res.Error = PinMismatchMessage;
                                return res;
                            }
                            res.IsBoBoHost = true;
                            res.HostDeviceCode = BoBoProtocol.GetStr(ack, "deviceCode", "");
                            res.HostName = BoBoProtocol.GetStr(ack, "deviceName", res.Host);
                            res.HostThumbprint = serverThumb;
                            res.AllowIncoming = BoBoProtocol.GetBool(ack, "allowIncoming", true);
                            res.AllowIncomingReason = BoBoProtocol.GetStr(ack, "allowIncomingReason", "");
                            res.SessionOnly = BoBoProtocol.GetBool(ack, "sessionOnly", false);
                            res.Authorized = BoBoProtocol.GetBool(ack, "authorized", false)
                                && id.IsPeerAuthorized(res.HostNodeId, serverThumb);
                            res.Platform = BoBoProtocol.GetStr(ack, "platform", BoBoProtocol.PlatformWindows);
                            res.HostControlMode = BoBoProtocol.GetStr(ack, "hostControlMode", BoBoProtocol.ControlModeFull);
                            res.ScreenOrientation = BoBoProtocol.GetInt(ack, "screenOrientation", 0);
                            res.Nonce = BoBoProtocol.GetStr(ack, "nonce", "");
                            res.Monitors = BoBoProtocol.ParseMonitors(ack, "monitors");
                            res.LanIps = BoBoProtocol.ParseStringList(ack, "lanIps");
                            res.PublicIpv6s = BoBoProtocol.ParseStringList(ack, "publicIpv6s");
                            res.TailnetIps = BoBoProtocol.ParseStringList(ack, "tailnetIps");
                            int advTcpPort = BoBoProtocol.GetInt(ack, "tcpPort", 0);
                            res.HostListeningTcpPort = (advTcpPort > 0 && advTcpPort <= 65535) ? advTcpPort : res.Port;
                            res.UdpSupported = BoBoProtocol.GetBool(ack, "udpSupported", false);
                            return res;
                        }
                    }
                    catch (Exception ex)
                    {
                        bool callerCanceled;
                        bool transient;
                        string msg;
                        ClassifyHandshakeException(ex, timeoutCts.Token, ct, res.Port, "对方 BoBo远程", out callerCanceled, out transient, out msg);
                        res.TransientFailure = transient;
                        res.ConnectionRefused = IsConnectionRefusedException(ex);
                        res.Error = msg;
                        return res;
                    }
                }
            }
        }

        internal static List<string> BuildKnownEndpointsFromHelloAck(Dictionary<string, object> ack, int fallbackTcpPort)
        {
            var eps = new List<string>();
            if (ack == null) return eps;
            int advPort = BoBoProtocol.GetInt(ack, "tcpPort", 0);
            int directPort = (advPort > 0 && advPort <= 65535)
                ? advPort
                : ((fallbackTcpPort > 0 && fallbackTcpPort <= 65535) ? fallbackTcpPort : BoBoProtocol.DefaultTcpPort);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Preserve Tailnet IPs first (BoBoTsNet always listens on DefaultTcpPort 49810 inside tailnet)
            List<string> tailnetIps = BoBoProtocol.ParseStringList(ack, "tailnetIps");
            for (int i = 0; i < tailnetIps.Count && eps.Count < 2; i++)
            {
                string tip = (tailnetIps[i] ?? "").Trim();
                if (!Tailscale.IsTailnetAddress(tip)) continue;
                string ep = Engines.FormatHostPort(tip, BoBoProtocol.DefaultTcpPort);
                if (!string.IsNullOrEmpty(ep) && seen.Add(ep)) eps.Add(ep);
            }
            List<string> lanIps = BoBoProtocol.ParseStringList(ack, "lanIps");
            for (int i = 0; i < lanIps.Count && eps.Count < 5; i++)
            {
                string lip = (lanIps[i] ?? "").Trim();
                if (!BoBoProtocol.IsPrivateLanIp(lip)) continue;
                string ep = Engines.FormatHostPort(lip, directPort);
                if (!string.IsNullOrEmpty(ep) && seen.Add(ep)) eps.Add(ep);
            }
            List<string> v6Ips = BoBoProtocol.ParseStringList(ack, "publicIpv6s");
            for (int i = 0; i < v6Ips.Count && eps.Count < 7; i++)
            {
                IPAddress ip6;
                string s6 = (v6Ips[i] ?? "").Trim();
                if (!IPAddress.TryParse(s6, out ip6) || ip6.AddressFamily != AddressFamily.InterNetworkV6) continue;
                string ep = Engines.FormatHostPort(ip6.ToString(), directPort);
                if (!string.IsNullOrEmpty(ep) && seen.Add(ep)) eps.Add(ep);
            }
            return eps;
        }

        internal static List<IPAddress> BuildOrderedDirectProbeTargets(
            IPAddress connectedAddress,
            IEnumerable<string> lanIps,
            IEnumerable<string> publicIpv6s,
            IList<IPAddress> tsDirectIps,
            Func<IPAddress, bool> isOnLocalSubnetFn = null,
            Func<IPAddress, bool> isKnownTailnetVirtualFn = null)
        {
            Func<IPAddress, bool> localSubnetCheck = isOnLocalSubnetFn ?? delegate(IPAddress ip)
            {
                return BoBoConnectionRoute.IsOnLocalSubnet(ip, null);
            };
            Func<IPAddress, bool> tailnetVirtualCheck = isKnownTailnetVirtualFn ?? delegate(IPAddress ip)
            {
                return BoBoEmbeddedTailnet.Default.IsKnownTailnetVirtualIp(ip);
            };

            var seen = new HashSet<IPAddress>();
            var orderedTargets = new List<IPAddress>(10);
            var crossVlanCampusTargets = new List<IPAddress>(6);

            if (lanIps != null)
            {
                foreach (string value in lanIps)
                {
                    IPAddress candidate;
                    if (!IPAddress.TryParse(value, out candidate)) continue;
                    if (candidate.IsIPv4MappedToIPv6) candidate = candidate.MapToIPv4();
                    if (IPAddress.IsLoopback(candidate) || (connectedAddress != null && candidate.Equals(connectedAddress))) continue;
                    if (tailnetVirtualCheck(candidate)) continue;
                    if (!seen.Add(candidate)) continue;
                    if (localSubnetCheck(candidate))
                    {
                        orderedTargets.Add(candidate);
                    }
                    else if (BoBoNatTraversal.IsPrivateLanIPv4(candidate) || BoBoNatTraversal.IsCgnatIPv4(candidate))
                    {
                        // Campus networks routinely isolate dorms/Wi-Fi/Ethernet into separate routable VLANs or CGNAT 100.64/10
                        crossVlanCampusTargets.Add(candidate);
                    }
                }
            }

            if (publicIpv6s != null)
            {
                foreach (string value6 in publicIpv6s)
                {
                    IPAddress cand6;
                    if (IPAddress.TryParse(value6, out cand6) &&
                        BoBoNatTraversal.IsUsableGlobalIPv6(cand6) &&
                        (connectedAddress == null || !cand6.Equals(connectedAddress)) &&
                        seen.Add(cand6))
                    {
                        orderedTargets.Add(cand6);
                    }
                }
            }

            for (int i = 0; i < crossVlanCampusTargets.Count; i++)
            {
                orderedTargets.Add(crossVlanCampusTargets[i]);
            }

            if (tsDirectIps != null)
            {
                for (int i = 0; i < tsDirectIps.Count; i++)
                {
                    IPAddress tip = tsDirectIps[i];
                    if (tip == null || IPAddress.IsLoopback(tip)) continue;
                    if (tip.IsIPv4MappedToIPv6) tip = tip.MapToIPv4();
                    if ((connectedAddress != null && tip.Equals(connectedAddress)) || tailnetVirtualCheck(tip)) continue;
                    if (seen.Add(tip)) orderedTargets.Add(tip);
                }
            }

            return orderedTargets;
        }

        // Probe same-subnet LAN, global IPv6, and cross-VLAN campus addresses announced by an already-reached BoBo peer.
        // Changing transport still requires matching the node and its TLS certificate.
        internal static async Task<BoBoHostProbeResult> TryResolveDirectLanHostAsync(
            BoBoHostProbeResult initialProbe, BoBoIdentityStore identityStore, int timeoutMs, CancellationToken ct)
        {
            if (initialProbe == null || !initialProbe.IsBoBoHost || initialProbe.ConnectedAddress == null ||
                !Tailscale.IsTailnetAddress(initialProbe.ConnectedAddress.ToString()) ||
                string.IsNullOrEmpty(initialProbe.HostNodeId) || string.IsNullOrEmpty(initialProbe.HostThumbprint)) return null;

            using (var directCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                List<IPAddress> tsDirect = BoBoEmbeddedTailnet.Default.GetPeerDirectCandidateIps(
                    initialProbe.ConnectedAddress.ToString());
                List<IPAddress> orderedTargets = BuildOrderedDirectProbeTargets(
                    initialProbe.ConnectedAddress,
                    initialProbe.LanIps,
                    initialProbe.PublicIpv6s,
                    tsDirect);
                if (orderedTargets.Count == 0) return null;

                var tasks = new List<Task<BoBoHostProbeResult>>(Math.Min(8, orderedTargets.Count));
                int directPort = initialProbe.HostListeningTcpPort > 0 ? initialProbe.HostListeningTcpPort : initialProbe.Port;
                for (int i = 0; i < orderedTargets.Count && tasks.Count < 8; i++)
                {
                    tasks.Add(ProbeHostAsync(orderedTargets[i].ToString(), directPort, identityStore, timeoutMs, directCts.Token));
                }

                while (tasks.Count > 0)
                {
                    Task<BoBoHostProbeResult> finished = await Task.WhenAny(tasks).ConfigureAwait(false);
                    tasks.Remove(finished);
                    BoBoHostProbeResult probe = await finished.ConfigureAwait(false);
                    if (probe == null || !probe.IsBoBoHost || !probe.AllowIncoming || probe.ConnectedAddress == null ||
                        probe.ConnectedAddress.Equals(initialProbe.ConnectedAddress) ||
                        BoBoEmbeddedTailnet.Default.IsKnownTailnetVirtualIp(probe.ConnectedAddress) ||
                        !string.Equals(probe.HostNodeId, initialProbe.HostNodeId, StringComparison.OrdinalIgnoreCase) ||
                        !BoBoIdentityStore.FixedTimeEqualsHex(probe.HostThumbprint, initialProbe.HostThumbprint)) continue;
                    directCts.Cancel();
                    return probe;
                }
                return null;
            }
        }

        internal static Task<Tuple<bool, string, string>> PairWithPinAsync(
            string host,
            int port,
            string fourDigitPin,
            BoBoIdentityStore identityStore,
            CancellationToken ct)
        {
            return PairWithPinAsync(host, port, fourDigitPin, identityStore, ct, null, null);
        }

        internal static async Task<Tuple<bool, string, string>> PairWithPinAsync(
            string host,
            int port,
            string fourDigitPin,
            BoBoIdentityStore identityStore,
            CancellationToken ct,
            string expectedNodeId,
            string expectedThumbprint,
            string v8RelayBaseUrl = null,
            string v8TargetDeviceCode = null)
        {
            BoBoIdentityStore id = identityStore ?? BoBoIdentityStore.Default;
            id.EnsureLoaded();
            int targetPort = port > 0 ? port : BoBoProtocol.DefaultTcpPort;

            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeoutCts.CancelAfter(12000);
                using (var client = new TcpClient())
                using (timeoutCts.Token.Register(delegate { try { client.Close(); } catch { } }))
                {
                    try
                    {
                        BoBoHostServer.DisableSocketInheritance(client.Client);
                        client.NoDelay = true;
                        await ConnectWithCancelAsync(client, host, targetPort, timeoutCts.Token, v8RelayBaseUrl, v8TargetDeviceCode, id.NodeId).ConfigureAwait(false);
                        string serverThumb = "";
                        using (var sslStream = new SslStream(client.GetStream(), false,
                            delegate(object sender, X509Certificate cert, X509Chain chain, SslPolicyErrors errs)
                            {
                                if (cert != null) serverThumb = BoBoIdentityStore.ComputeCertSha256Hex(cert.GetRawCertData());
                                return cert != null;
                            }))
                        {
                            await sslStream.AuthenticateAsClientAsync("BoBoRemote-V6-Node", null, SslProtocols.Tls12, false).ConfigureAwait(false);
                            await SendHelloAsync(sslStream, id, timeoutCts.Token).ConfigureAwait(false);
                            BoBoFrame? ackFrame = await BoBoProtocol.ReadOneFrameAsync(sslStream, timeoutCts.Token, BoBoProtocol.MaxPreAuthPayloadBytes).ConfigureAwait(false);
                            if (!ackFrame.HasValue || ackFrame.Value.Type != BoBoPacketType.ControlJson)
                                return Tuple.Create(false, "", "被控端未返回 BoBo 握手信息。");

                            var ack = BoBoProtocol.ParseJsonPayload(ackFrame.Value.Payload);
                            if (ack == null || BoBoProtocol.GetStr(ack, "protocol", "") != BoBoProtocol.ProtocolMagic)
                                return Tuple.Create(false, "", "目标不是 BoBo远程 V6 客户端。");

                            if (!BoBoProtocol.GetBool(ack, "allowIncoming", true))
                                return Tuple.Create(false, "", "对方已关闭「允许本机被控」，请在被控端 BoBo远程 中开启。");

                            string hostNodeId = BoBoProtocol.GetStr(ack, "nodeId", "");
                            string hostCode = BoBoProtocol.GetStr(ack, "deviceCode", "");
                            string hostName = BoBoProtocol.GetStr(ack, "deviceName", host);
                            if (string.IsNullOrEmpty(serverThumb))
                                return Tuple.Create(false, hostName, "未能从 TLS 握手提取对方真实证书指纹。");
                            if ((!string.IsNullOrEmpty(expectedNodeId) &&
                                 !string.Equals(hostNodeId, expectedNodeId, StringComparison.OrdinalIgnoreCase)) ||
                                (!string.IsNullOrEmpty(expectedThumbprint) &&
                                 !BoBoIdentityStore.FixedTimeEqualsHex(serverThumb, expectedThumbprint)))
                            {
                                return Tuple.Create(false, hostName, "目标地址响应的设备身份与所选配对设备不一致，已拒绝配对。");
                            }
                            if (HasPinMismatch(id, hostNodeId, serverThumb))
                                return Tuple.Create(false, hostName, PinMismatchMessage);
                            string hostThumb = serverThumb;
                            string nonce = BoBoProtocol.GetStr(ack, "nonce", "");
                            if (string.IsNullOrWhiteSpace(hostNodeId) || string.IsNullOrWhiteSpace(nonce))
                                return Tuple.Create(false, hostName, "对方的配对身份或会话挑战无效。");

                            string proof = BoBoIdentityStore.ComputePinProof(fourDigitPin, nonce, id.CertThumbprint, hostThumb);
                            var req = new Dictionary<string, object>();
                            req["type"] = "PAIR_REQUEST";
                            req["proof"] = proof;
                            req["authSig"] = id.SignAuthChallenge(nonce, hostThumb);
                            req["clientCertDer"] = id.CertDerBase64;
                            await BoBoProtocol.WriteJsonAsync(sslStream, req, timeoutCts.Token).ConfigureAwait(false);

                            BoBoFrame? resFrame = await BoBoProtocol.ReadOneFrameAsync(sslStream, timeoutCts.Token, BoBoProtocol.MaxPreAuthPayloadBytes).ConfigureAwait(false);
                            if (!resFrame.HasValue || resFrame.Value.Type != BoBoPacketType.ControlJson)
                                return Tuple.Create(false, "", "被控端未返回配对结果。");

                            var result = BoBoProtocol.ParseJsonPayload(resFrame.Value.Payload);
                            bool ok = BoBoProtocol.GetStr(result, "type", "") == "PAIR_RESULT"
                                && BoBoProtocol.GetBool(result, "ok", false);
                            if (!ok)
                            {
                                string err = BoBoProtocol.GetStr(result, "error", "4 位配对码校验失败，请重试。");
                                return Tuple.Create(false, hostName, err);
                            }

                            bool sessionOnly = BoBoProtocol.GetBool(result, "sessionOnly", false);
                            var pairedPeer = new BoBoAuthorizedPeer
                            {
                                NodeId = hostNodeId,
                                DeviceCode = hostCode,
                                DeviceName = hostName,
                                CertThumbprint = hostThumb,
                                LastHost = host,
                                LastPort = targetPort,
                                MacAddress = BoBoWakeOnLan.NormalizeMacAddress(BoBoProtocol.GetStr(ack, "macAddress", "")),
                                KnownEndpoints = BuildKnownEndpointsFromHelloAck(ack, targetPort),
                                IsSessionOnly = sessionOnly
                            };
                            bool savedOk = sessionOnly
                                ? id.AuthorizeSessionPeer(pairedPeer)
                                : id.AuthorizeOrUpdatePeer(pairedPeer);
                            if (!savedOk) return Tuple.Create(false, hostName, PinMismatchMessage);
                            return Tuple.Create(true, hostName, sessionOnly ? "SESSION_ONLY" : "");
                        }
                    }
                    catch (Exception ex)
                    {
                        bool callerCanceled;
                        bool transient;
                        string msg;
                        ClassifyHandshakeException(ex, timeoutCts.Token, ct, targetPort, "对方 BoBo远程", out callerCanceled, out transient, out msg);
                        if (callerCanceled) throw new OperationCanceledException(ct);
                        return Tuple.Create(false, "", msg);
                    }
                }
            }
        }

        internal static Task<BoBoFileTransferProgress> SendFileAsync(
            string host,
            int port,
            string localFilePath,
            BoBoIdentityStore identityStore,
            Action<BoBoFileTransferProgress> onProgress,
            CancellationToken ct)
        {
            return SendFileAsync(host, port, localFilePath, identityStore, onProgress, ct, null, null, null);
        }

        internal static async Task<BoBoFileTransferProgress> SendFileAsync(
            string host,
            int port,
            string localFilePath,
            BoBoIdentityStore identityStore,
            Action<BoBoFileTransferProgress> onProgress,
            CancellationToken ct,
            string expectedNodeId,
            string expectedThumbprint,
            string transferId,
            string v8RelayBaseUrl = null,
            string v8TargetDeviceCode = null)
        {
            string effectiveTid = !string.IsNullOrWhiteSpace(transferId)
                ? transferId.Trim()
                : Guid.NewGuid().ToString("N").Substring(0, 16);
            if (effectiveTid.Length > 16) effectiveTid = effectiveTid.Substring(0, 16);
            var prog = new BoBoFileTransferProgress
            {
                TransferId = effectiveTid,
                FileName = Path.GetFileName(localFilePath ?? "")
            };
            if (string.IsNullOrEmpty(localFilePath) || !File.Exists(localFilePath))
            {
                prog.Error = "待发送文件不存在。";
                return prog;
            }

            BoBoIdentityStore id = identityStore ?? BoBoIdentityStore.Default;
            id.EnsureLoaded();
            int targetPort = port > 0 ? port : BoBoProtocol.DefaultTcpPort;

            try
            {
                var fi = new FileInfo(localFilePath);
                prog.TotalBytes = fi.Length;
                if (prog.TotalBytes > BoBoProtocol.MaxFileTransferBytes)
                {
                    prog.Error = "单文件大小超出 1 TiB 上限。";
                    return prog;
                }
                string shaHex = ComputeFileSha256(localFilePath);

                using (var client = new TcpClient())
                {
                    BoBoHostServer.DisableSocketInheritance(client.Client);
                    client.NoDelay = true;
                    bool offerSent = false;
                    using (var ioCloseCts = new CancellationTokenSource())
                    using (ioCloseCts.Token.Register(delegate { try { client.Close(); } catch { } }))
                    using (var preOfferReg = ct.Register(delegate { if (!offerSent) { try { ioCloseCts.Cancel(); } catch { } } }))
                    {
                        try
                        {
                        ioCloseCts.CancelAfter(15000);
                        prog.Stage = BoBoFileTransferStage.Connecting;
                        await ConnectWithCancelAsync(client, host, targetPort, ioCloseCts.Token, v8RelayBaseUrl, v8TargetDeviceCode, id.NodeId).ConfigureAwait(false);
                        string serverThumb = "";
                        using (var sslStream = new SslStream(client.GetStream(), false,
                            delegate(object sender, X509Certificate cert, X509Chain chain, SslPolicyErrors errs)
                            {
                                if (cert != null) serverThumb = BoBoIdentityStore.ComputeCertSha256Hex(cert.GetRawCertData());
                                return cert != null;
                            }))
                        {
                            await sslStream.AuthenticateAsClientAsync("BoBoRemote-V6-Node", null, SslProtocols.Tls12, false).ConfigureAwait(false);
                            await SendHelloAsync(sslStream, id, ioCloseCts.Token).ConfigureAwait(false);
                            BoBoFrame? ackFrame = await BoBoProtocol.ReadOneFrameAsync(sslStream, ioCloseCts.Token, BoBoProtocol.MaxPreAuthPayloadBytes).ConfigureAwait(false);
                            if (!ackFrame.HasValue || ackFrame.Value.Type != BoBoPacketType.ControlJson) { prog.Stage = BoBoFileTransferStage.Failed; prog.Error = "握手失败。"; return prog; }
                            var ack = BoBoProtocol.ParseJsonPayload(ackFrame.Value.Payload);
                            if (BoBoProtocol.GetStr(ack, "type", "") != "HELLO_ACK" ||
                                BoBoProtocol.GetStr(ack, "protocol", "") != BoBoProtocol.ProtocolMagic)
                            {
                                prog.Stage = BoBoFileTransferStage.Failed;
                                prog.Error = "目标主机未返回有效的 BoBo V6 握手响应。";
                                return prog;
                            }
                            string hostNodeId = BoBoProtocol.GetStr(ack, "nodeId", "");
                            prog.RemoteNodeId = hostNodeId;
                            prog.RemoteThumbprint = serverThumb;
                            if ((!string.IsNullOrEmpty(expectedNodeId) &&
                                 !string.Equals(hostNodeId, expectedNodeId, StringComparison.OrdinalIgnoreCase)) ||
                                (!string.IsNullOrEmpty(expectedThumbprint) &&
                                 !BoBoIdentityStore.FixedTimeEqualsHex(serverThumb, expectedThumbprint)))
                            {
                                prog.IdentityConflict = true;
                                prog.Stage = BoBoFileTransferStage.Failed;
                                prog.Error = "目标地址当前的设备证书指纹与所选接收设备不一致，已中止发送。";
                                return prog;
                            }
                            if (!BoBoProtocol.GetBool(ack, "authorized", false))
                            {
                                prog.Stage = BoBoFileTransferStage.Failed;
                                prog.Error = "尚未与该设备完成 BoBo 配对授权，请先配对后再传文件。";
                                return prog;
                            }
                            if (string.IsNullOrEmpty(serverThumb) || !id.IsPeerAuthorized(hostNodeId, serverThumb))
                            {
                                prog.Stage = BoBoFileTransferStage.Failed;
                                prog.Error = "目标主机 TLS 证书指纹未通过本地信任钉扎校验，已中止文件发送。";
                                return prog;
                            }
                            if (BoBoProtocol.GetBool(ack, "authChallenge", false))
                            {
                                string nonce = BoBoProtocol.GetStr(ack, "nonce", "");
                                var proofMsg = new Dictionary<string, object>();
                                proofMsg["type"] = "AUTH_PROOF";
                                proofMsg["signature"] = id.SignAuthChallenge(nonce, serverThumb);
                                proofMsg["clientCertDer"] = id.CertDerBase64;
                                await BoBoProtocol.WriteJsonAsync(sslStream, proofMsg, ioCloseCts.Token).ConfigureAwait(false);
                                BoBoFrame? authFrame = await BoBoProtocol.ReadOneFrameAsync(sslStream, ioCloseCts.Token, BoBoProtocol.MaxPreAuthPayloadBytes).ConfigureAwait(false);
                                var authRes = authFrame.HasValue && authFrame.Value.Type == BoBoPacketType.ControlJson
                                    ? BoBoProtocol.ParseJsonPayload(authFrame.Value.Payload) : null;
                                if (BoBoProtocol.GetStr(authRes, "type", "") != "AUTH_RESULT" || !BoBoProtocol.GetBool(authRes, "ok", false))
                                {
                                    prog.Stage = BoBoFileTransferStage.Failed;
                                    prog.Error = BoBoProtocol.GetStr(authRes, "error", "双向密钥身份校验失败。");
                                    return prog;
                                }
                            }

                            if (ct.IsCancellationRequested)
                            {
                                prog.Cancelled = true;
                                prog.RemoteCancelConfirmed = true;
                                prog.RemoteSavedOnCancel = false;
                                prog.Stage = BoBoFileTransferStage.CancelledNotSaved;
                                prog.Error = "已取消文件传输（远端尚未接收，未落盘）。";
                                return prog;
                            }

                            // Host may prompt for 30s on temporary-session file confirmation; wait 40s for FILE_ACCEPT
                            offerSent = true;
                            ioCloseCts.CancelAfter(40000);
                            var offer = new Dictionary<string, object>();
                            offer["type"] = "FILE_OFFER";
                            offer["transferId"] = prog.TransferId;
                            offer["fileName"] = prog.FileName;
                            offer["totalBytes"] = prog.TotalBytes;
                            offer["sha256"] = shaHex;
                            await BoBoProtocol.WriteJsonAsync(sslStream, offer, ioCloseCts.Token).ConfigureAwait(false);

                            prog.Stage = BoBoFileTransferStage.WaitingApproval;
                            if (onProgress != null) { try { onProgress(prog); } catch { } }

                            var acceptCancelSignal = new TaskCompletionSource<bool>();
                            Task<BoBoFrame?> acceptTask = BoBoProtocol.ReadOneFrameAsync(sslStream, ioCloseCts.Token, BoBoProtocol.MaxPreAuthPayloadBytes);
                            BoBoFrame? accFrame = null;
                            using (ct.Register(delegate { acceptCancelSignal.TrySetResult(true); }))
                            {
                                Task winner = await Task.WhenAny(acceptTask, acceptCancelSignal.Task).ConfigureAwait(false);
                                if (winner == acceptCancelSignal.Task && !acceptTask.IsCompleted)
                                {
                                    await HandleGracefulFileCancelAsync(sslStream, ioCloseCts, prog, onProgress, acceptTask).ConfigureAwait(false);
                                    return prog;
                                }
                                accFrame = await acceptTask.ConfigureAwait(false);
                            }

                            if (ct.IsCancellationRequested)
                            {
                                await HandleGracefulFileCancelAsync(sslStream, ioCloseCts, prog, onProgress, null).ConfigureAwait(false);
                                return prog;
                            }

                            if (!accFrame.HasValue) { prog.Stage = BoBoFileTransferStage.Failed; prog.Error = "对方未接受文件传输。"; return prog; }
                            var acc = BoBoProtocol.ParseJsonPayload(accFrame.Value.Payload);
                            if (accFrame.Value.Type != BoBoPacketType.ControlJson ||
                                BoBoProtocol.GetStr(acc, "type", "") != "FILE_ACCEPT" ||
                                BoBoProtocol.GetStr(acc, "transferId", "") != prog.TransferId)
                            {
                                prog.Stage = BoBoFileTransferStage.Failed;
                                prog.Error = BoBoProtocol.GetStr(acc, "error", BoBoProtocol.GetStr(acc, "message", "对方拒绝了文件传输。"));
                                return prog;
                            }

                            if (BoBoProtocol.GetBool(acc, "alreadyCompleted", false))
                            {
                                prog.Resumed = true;
                                prog.BytesTransferred = prog.TotalBytes;
                                prog.Completed = true;
                                prog.Stage = BoBoFileTransferStage.Saved;
                                prog.SavedPath = BoBoProtocol.GetStr(acc, "savedPath", "");
                                if (onProgress != null) { try { onProgress(prog); } catch { } }
                                return prog;
                            }

                            // Disable handshake timer once FILE_ACCEPT succeeded; stream chunks cleanly while polling ct
                            ioCloseCts.CancelAfter(Timeout.Infinite);

                            long resumeOffset = Math.Max(0L, Math.Min(prog.TotalBytes, BoBoProtocol.GetLong(acc, "resumeOffset", 0L)));
                            long offset = resumeOffset;
                            prog.Stage = BoBoFileTransferStage.Sending;
                            if (resumeOffset > 0)
                            {
                                prog.Resumed = true;
                                prog.BytesTransferred = resumeOffset;
                            }
                            if (onProgress != null) { try { onProgress(prog); } catch { } }

                            byte[] chunkBuf = new byte[65536];
                            bool cancelledDuringSend = false;
                            using (var fs = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                            {
                                if (resumeOffset > 0) fs.Seek(resumeOffset, SeekOrigin.Begin);
                                int n;
                                while ((n = await fs.ReadAsync(chunkBuf, 0, chunkBuf.Length).ConfigureAwait(false)) > 0)
                                {
                                    if (ct.IsCancellationRequested)
                                    {
                                        cancelledDuringSend = true;
                                        break;
                                    }
                                    byte[] framePayload = BoBoProtocol.BuildFileChunkPayload(prog.TransferId, offset, chunkBuf, n);
                                    await BoBoProtocol.WriteFrameAsync(sslStream, BoBoPacketType.FileChunk, 0, framePayload, 0, framePayload.Length, ioCloseCts.Token).ConfigureAwait(false);
                                    offset += n;
                                    prog.BytesTransferred = offset;
                                    prog.Stage = BoBoFileTransferStage.Sending;
                                    if (onProgress != null) { try { onProgress(prog); } catch { } }
                                }
                            }

                            if (cancelledDuringSend || ct.IsCancellationRequested)
                            {
                                await HandleGracefulFileCancelAsync(sslStream, ioCloseCts, prog, onProgress, null).ConfigureAwait(false);
                                return prog;
                            }

                            prog.Stage = BoBoFileTransferStage.Verifying;
                            if (onProgress != null) { try { onProgress(prog); } catch { } }

                            var done = new Dictionary<string, object>();
                            done["type"] = "FILE_DONE";
                            done["transferId"] = prog.TransferId;
                            ioCloseCts.CancelAfter(30000);
                            await BoBoProtocol.WriteJsonAsync(sslStream, done, ioCloseCts.Token).ConfigureAwait(false);

                            var verifyCancelSignal = new TaskCompletionSource<bool>();
                            Task<BoBoFrame?> finalTask = BoBoProtocol.ReadOneFrameAsync(sslStream, ioCloseCts.Token, BoBoProtocol.MaxPreAuthPayloadBytes);
                            BoBoFrame? finalFrame = null;
                            using (ct.Register(delegate { verifyCancelSignal.TrySetResult(true); }))
                            {
                                Task winner = await Task.WhenAny(finalTask, verifyCancelSignal.Task).ConfigureAwait(false);
                                if (winner == verifyCancelSignal.Task && !finalTask.IsCompleted)
                                {
                                    await HandleGracefulFileCancelAsync(sslStream, ioCloseCts, prog, onProgress, finalTask).ConfigureAwait(false);
                                    return prog;
                                }
                                finalFrame = await finalTask.ConfigureAwait(false);
                            }

                            if (!finalFrame.HasValue) { prog.Stage = BoBoFileTransferStage.Failed; prog.Error = "等待对方文件校验回执超时。"; return prog; }
                            var finalObj = BoBoProtocol.ParseJsonPayload(finalFrame.Value.Payload);
                            if (BoBoProtocol.GetBool(finalObj, "ok", false))
                            {
                                prog.Completed = true;
                                prog.Stage = BoBoFileTransferStage.Saved;
                                prog.SavedPath = BoBoProtocol.GetStr(finalObj, "savedPath", "");
                                if (onProgress != null) { try { onProgress(prog); } catch { } }
                            }
                            else
                            {
                                prog.Stage = BoBoFileTransferStage.Failed;
                                prog.Error = BoBoProtocol.GetStr(finalObj, "error", "对方保存文件失败。");
                            }
                        }
                        }
                        catch (Exception ex)
                        {
                            bool callerCanceled;
                            bool transient;
                            string msg;
                            ClassifyHandshakeException(ex, ioCloseCts.Token, ct, targetPort, "对方 BoBo远程", out callerCanceled, out transient, out msg);
                            if (callerCanceled)
                            {
                                prog.Cancelled = true;
                                prog.RemoteCancelConfirmed = !offerSent;
                                prog.RemoteSavedOnCancel = false;
                                prog.Stage = BoBoFileTransferStage.CancelledNotSaved;
                                prog.Error = !offerSent
                                    ? "已取消文件传输（远端尚未接收，未落盘）。"
                                    : "已停止传输，但连接已中断，无法确认远端是否落盘（请核对对方目录）。";
                            }
                            else
                            {
                                prog.Stage = BoBoFileTransferStage.Failed;
                                prog.Error = msg;
                            }
                            return prog;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                prog.Stage = BoBoFileTransferStage.Failed;
                prog.Error = "文件传输失败：" + ex.Message;
            }
            return prog;
        }

        private static async Task HandleGracefulFileCancelAsync(
            SslStream sslStream,
            CancellationTokenSource ioCloseCts,
            BoBoFileTransferProgress prog,
            Action<BoBoFileTransferProgress> onProgress,
            Task<BoBoFrame?> inflightReadTask)
        {
            prog.Cancelled = true;
            prog.Stage = BoBoFileTransferStage.Stopping;
            if (onProgress != null) { try { onProgress(prog); } catch { } }

            bool confirmed = false;
            bool alreadySaved = false;
            bool resumableKept = false;
            string savedPath = "";
            try
            {
                ioCloseCts.CancelAfter(2000);
                var cancelMsg = new Dictionary<string, object>();
                cancelMsg["type"] = "FILE_CANCEL";
                cancelMsg["transferId"] = prog.TransferId;
                await BoBoProtocol.WriteJsonAsync(sslStream, cancelMsg, ioCloseCts.Token).ConfigureAwait(false);

                for (int attempt = 0; attempt < 2; attempt++)
                {
                    Task<BoBoFrame?> readTask = (attempt == 0 && inflightReadTask != null)
                        ? inflightReadTask
                        : BoBoProtocol.ReadOneFrameAsync(sslStream, ioCloseCts.Token, BoBoProtocol.MaxPreAuthPayloadBytes);
                    Task waitRes = await Task.WhenAny(readTask, Task.Delay(1800, ioCloseCts.Token)).ConfigureAwait(false);
                    if (waitRes != readTask) break;
                    BoBoFrame? f = await readTask.ConfigureAwait(false);
                    if (!f.HasValue || f.Value.Type != BoBoPacketType.ControlJson) break;
                    var obj = BoBoProtocol.ParseJsonPayload(f.Value.Payload);
                    string rType = BoBoProtocol.GetStr(obj, "type", "");
                    if (rType == "FILE_CANCEL_ACK")
                    {
                        confirmed = true;
                        alreadySaved = BoBoProtocol.GetBool(obj, "alreadySaved", false);
                        resumableKept = BoBoProtocol.GetBool(obj, "resumable", false);
                        savedPath = BoBoProtocol.GetStr(obj, "savedPath", "");
                        break;
                    }
                    if (rType == "FILE_ACK")
                    {
                        confirmed = true;
                        alreadySaved = BoBoProtocol.GetBool(obj, "ok", false);
                        savedPath = BoBoProtocol.GetStr(obj, "savedPath", "");
                        break;
                    }
                    if (rType == "ERROR")
                    {
                        // Host rejected FILE_OFFER (e.g., dialog cancelled on peer abort) -> confirmed not saved
                        confirmed = true;
                        alreadySaved = false;
                        break;
                    }
                }
            }
            catch { }
            finally
            {
                try { ioCloseCts.Cancel(); } catch { }
            }

            prog.RemoteCancelConfirmed = confirmed;
            prog.RemoteSavedOnCancel = alreadySaved;
            if (alreadySaved)
            {
                prog.Completed = true;
                prog.SavedPath = savedPath;
                prog.Stage = BoBoFileTransferStage.CancelledAlreadySaved;
                prog.Error = "取消请求到达前，文件已通过校验并落盘保存至对方设备。";
            }
            else if (confirmed)
            {
                prog.Stage = BoBoFileTransferStage.CancelledNotSaved;
                prog.Error = resumableKept
                    ? "已取消传输，目标文件未落盘（已保留断点缓存，点「重试失败」可续传）。"
                    : "已取消传输，对方已确认未落盘并清理临时数据。";
            }
            else
            {
                prog.Stage = BoBoFileTransferStage.CancelledNotSaved;
                prog.Error = "传输已停止，但未收到对方取消回执（请核对对方下载目录）。";
            }
            if (onProgress != null) { try { onProgress(prog); } catch { } }
        }

        private sealed class ClientPullRecord
        {
            internal readonly object Sync = new object();
            internal string TempFilePath = "";
            internal long TotalBytes;
            internal string ExpectedSha256 = "";
            internal long UpdatedUtcTicks;
        }

        private static readonly ConcurrentDictionary<string, ClientPullRecord> pullTransferRecords =
            new ConcurrentDictionary<string, ClientPullRecord>(StringComparer.Ordinal);

        private static void PruneExpiredPullTransferRecords()
        {
            long cutoff = DateTime.UtcNow.Ticks - TimeSpan.FromMinutes(20).Ticks;
            foreach (KeyValuePair<string, ClientPullRecord> kv in pullTransferRecords)
            {
                ClientPullRecord rec = kv.Value;
                if (rec == null) continue;
                bool expired;
                string tmp = "";
                lock (rec.Sync)
                {
                    expired = rec.UpdatedUtcTicks < cutoff;
                    if (expired) { tmp = rec.TempFilePath; rec.TempFilePath = ""; }
                }
                if (expired)
                {
                    ClientPullRecord removed;
                    pullTransferRecords.TryRemove(kv.Key, out removed);
                    if (!string.IsNullOrEmpty(tmp) && File.Exists(tmp)) { try { File.Delete(tmp); } catch { } }
                }
            }
        }

        internal static string GetDefaultReceiveDirectory()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads", "BoBoRemote");
        }

        internal static string ComputeDeterministicTransferId(string scope, string pathOrName, long totalBytes, long lastWriteUtcTicks)
        {
            string raw = (scope ?? "") + "|" + (pathOrName ?? "") + "|" +
                totalBytes.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" +
                lastWriteUtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture);
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
                var sb = new StringBuilder(16);
                for (int i = 0; i < 8; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        internal static string GetPullMetaFilePath(string saveDir, string transferId)
        {
            return Path.Combine(saveDir, ".bobo-pull-" + transferId + ".meta");
        }

        internal static bool TryLoadPullMeta(
            string saveDir,
            string transferId,
            string remotePath,
            out string partPath,
            out long totalBytes,
            out string knownSha)
        {
            partPath = "";
            totalBytes = 0;
            knownSha = "";
            try
            {
                if (string.IsNullOrWhiteSpace(saveDir) || string.IsNullOrWhiteSpace(transferId)) return false;
                string metaPath = GetPullMetaFilePath(saveDir, transferId);
                if (!File.Exists(metaPath)) return false;
                string[] lines = File.ReadAllLines(metaPath, Encoding.UTF8);
                if (lines == null || lines.Length < 4) return false;
                if (!string.Equals(lines[0], remotePath ?? "", StringComparison.Ordinal)) return false;
                long parsedTotal;
                if (!long.TryParse(lines[1], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out parsedTotal) || parsedTotal < 0)
                    return false;
                string candSha = (lines[2] ?? "").Trim();
                string candPart = (lines[3] ?? "").Trim();
                if (string.IsNullOrEmpty(candPart) || !File.Exists(candPart)) return false;
                long len = new FileInfo(candPart).Length;
                if (len <= 0 || (parsedTotal > 0 && len > parsedTotal)) return false;
                partPath = candPart;
                totalBytes = parsedTotal;
                knownSha = candSha;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void SavePullMeta(string saveDir, string transferId, string remotePath, long totalBytes, string shaHex, string partPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(saveDir) || string.IsNullOrWhiteSpace(transferId)) return;
                File.WriteAllLines(GetPullMetaFilePath(saveDir, transferId), new string[]
                {
                    remotePath ?? "",
                    totalBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    shaHex ?? "",
                    partPath ?? ""
                }, Encoding.UTF8);
            }
            catch { }
        }

        private static void DeletePullMeta(string saveDir, string transferId)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(saveDir) || string.IsNullOrWhiteSpace(transferId)) return;
                string metaPath = GetPullMetaFilePath(saveDir, transferId);
                if (File.Exists(metaPath)) File.Delete(metaPath);
            }
            catch { }
        }

        internal static bool HasIncompletePullForEntry(string saveDir, string scope, string remotePath, long totalBytes, long lastWriteUtcTicks)
        {
            if (string.IsNullOrWhiteSpace(saveDir) || string.IsNullOrWhiteSpace(remotePath)) return false;
            string tid = ComputeDeterministicTransferId(scope, remotePath, totalBytes, lastWriteUtcTicks);
            string partPath;
            long metaTotal;
            string sha;
            return TryLoadPullMeta(saveDir, tid, remotePath, out partPath, out metaTotal, out sha);
        }

        internal static async Task<BoBoFileTransferProgress> SendFileWithFailoverAsync(
            string primaryHost,
            int primaryPort,
            List<string> alternateEndpoints,
            string localFilePath,
            BoBoIdentityStore identityStore,
            Action<BoBoFileTransferProgress> onProgress,
            CancellationToken ct,
            string expectedNodeId,
            string expectedThumbprint,
            string transferId,
            string v8RelayBaseUrl = null,
            string v8TargetDeviceCode = null)
        {
            string effectiveTid = !string.IsNullOrWhiteSpace(transferId)
                ? transferId.Trim()
                : Guid.NewGuid().ToString("N").Substring(0, 16);
            if (effectiveTid.Length > 16) effectiveTid = effectiveTid.Substring(0, 16);
            string curNodeId = expectedNodeId;
            string curThumb = expectedThumbprint;

            BoBoFileTransferProgress res = await SendFileAsync(
                primaryHost, primaryPort, localFilePath, identityStore, onProgress, ct,
                curNodeId, curThumb, effectiveTid, v8RelayBaseUrl, v8TargetDeviceCode).ConfigureAwait(false);
            if (res.Completed) return res;
            if (!res.IdentityConflict)
            {
                if (string.IsNullOrEmpty(curNodeId) && !string.IsNullOrEmpty(res.RemoteNodeId))
                    curNodeId = res.RemoteNodeId;
                if (string.IsNullOrEmpty(curThumb) && !string.IsNullOrEmpty(res.RemoteThumbprint))
                    curThumb = res.RemoteThumbprint;
            }
            if (alternateEndpoints != null && alternateEndpoints.Count > 0)
            {
                for (int i = 0; i < alternateEndpoints.Count; i++)
                {
                    if (ct.IsCancellationRequested) break;
                    string altHost;
                    int altPort;
                    string altErr;
                    if (!Engines.TryNormalizeHostAndPort(alternateEndpoints[i], BoBoProtocol.DefaultTcpPort, out altHost, out altPort, out altErr))
                        continue;
                    BoBoFileTransferProgress altRes = await SendFileAsync(
                        altHost, altPort, localFilePath, identityStore, onProgress, ct,
                        curNodeId, curThumb, effectiveTid).ConfigureAwait(false);
                    if (!altRes.IdentityConflict)
                    {
                        if (string.IsNullOrEmpty(curNodeId) && !string.IsNullOrEmpty(altRes.RemoteNodeId))
                            curNodeId = altRes.RemoteNodeId;
                        if (string.IsNullOrEmpty(curThumb) && !string.IsNullOrEmpty(altRes.RemoteThumbprint))
                            curThumb = altRes.RemoteThumbprint;
                    }
                    if (altRes.IdentityConflict)
                    {
                        res = altRes;
                        continue;
                    }
                    if (altRes.Completed) return altRes;
                    res = altRes;
                }
            }
            return res;
        }

        internal static async Task<BoBoRemoteDirListing> ListRemoteDirectoryAsync(
            string host,
            int port,
            string remotePath,
            BoBoIdentityStore identityStore,
            CancellationToken ct,
            string expectedNodeId,
            string expectedThumbprint,
            string v8RelayBaseUrl = null,
            string v8TargetDeviceCode = null)
        {
            var listing = new BoBoRemoteDirListing();
            BoBoIdentityStore id = identityStore ?? BoBoIdentityStore.Default;
            id.EnsureLoaded();
            int targetPort = port > 0 ? port : BoBoProtocol.DefaultTcpPort;

            try
            {
                using (var client = new TcpClient())
                {
                    BoBoHostServer.DisableSocketInheritance(client.Client);
                    client.NoDelay = true;
                    using (var hsCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    using (hsCts.Token.Register(delegate { try { client.Close(); } catch { } }))
                    {
                        try
                        {
                            hsCts.CancelAfter(12000);
                            await ConnectWithCancelAsync(client, host, targetPort, hsCts.Token, v8RelayBaseUrl, v8TargetDeviceCode, id.NodeId).ConfigureAwait(false);
                            string serverThumb = "";
                            using (var sslStream = new SslStream(client.GetStream(), false,
                                delegate(object sender, X509Certificate cert, X509Chain chain, SslPolicyErrors errs)
                                {
                                    if (cert != null) serverThumb = BoBoIdentityStore.ComputeCertSha256Hex(cert.GetRawCertData());
                                    return cert != null;
                                }))
                            {
                                await sslStream.AuthenticateAsClientAsync("BoBoRemote-V6-Node", null, SslProtocols.Tls12, false).ConfigureAwait(false);
                                await SendHelloAsync(sslStream, id, hsCts.Token).ConfigureAwait(false);
                                BoBoFrame? ackFrame = await BoBoProtocol.ReadOneFrameAsync(sslStream, hsCts.Token, BoBoProtocol.MaxPreAuthPayloadBytes).ConfigureAwait(false);
                                if (!ackFrame.HasValue || ackFrame.Value.Type != BoBoPacketType.ControlJson)
                                {
                                    listing.Error = "握手失败。";
                                    return listing;
                                }
                                var ack = BoBoProtocol.ParseJsonPayload(ackFrame.Value.Payload);
                                if (BoBoProtocol.GetStr(ack, "type", "") != "HELLO_ACK" ||
                                    BoBoProtocol.GetStr(ack, "protocol", "") != BoBoProtocol.ProtocolMagic)
                                {
                                    listing.Error = "目标主机未返回有效的 BoBo V6 握手响应。";
                                    return listing;
                                }
                                string hostNodeId = BoBoProtocol.GetStr(ack, "nodeId", "");
                                listing.RemoteNodeId = hostNodeId;
                                listing.RemoteThumbprint = serverThumb;
                                if ((!string.IsNullOrEmpty(expectedNodeId) &&
                                     !string.Equals(hostNodeId, expectedNodeId, StringComparison.OrdinalIgnoreCase)) ||
                                    (!string.IsNullOrEmpty(expectedThumbprint) &&
                                     !BoBoIdentityStore.FixedTimeEqualsHex(serverThumb, expectedThumbprint)))
                                {
                                    listing.IdentityConflict = true;
                                    listing.Error = "目标地址当前的设备证书指纹与所选设备不一致，已拒绝浏览目录。";
                                    return listing;
                                }
                                if (!BoBoProtocol.GetBool(ack, "authorized", false) ||
                                    string.IsNullOrEmpty(serverThumb) ||
                                    !id.IsPeerAuthorized(hostNodeId, serverThumb))
                                {
                                    listing.Error = "尚未与该设备完成 BoBo 配对授权，无法浏览远端目录。";
                                    return listing;
                                }
                                if (BoBoProtocol.GetBool(ack, "authChallenge", false))
                                {
                                    string nonce = BoBoProtocol.GetStr(ack, "nonce", "");
                                    var proofMsg = new Dictionary<string, object>();
                                    proofMsg["type"] = "AUTH_PROOF";
                                    proofMsg["signature"] = id.SignAuthChallenge(nonce, serverThumb);
                                    proofMsg["clientCertDer"] = id.CertDerBase64;
                                    await BoBoProtocol.WriteJsonAsync(sslStream, proofMsg, hsCts.Token).ConfigureAwait(false);
                                    BoBoFrame? authFrame = await BoBoProtocol.ReadOneFrameAsync(sslStream, hsCts.Token, BoBoProtocol.MaxPreAuthPayloadBytes).ConfigureAwait(false);
                                    var authRes = authFrame.HasValue && authFrame.Value.Type == BoBoPacketType.ControlJson
                                        ? BoBoProtocol.ParseJsonPayload(authFrame.Value.Payload) : null;
                                    if (BoBoProtocol.GetStr(authRes, "type", "") != "AUTH_RESULT" || !BoBoProtocol.GetBool(authRes, "ok", false))
                                    {
                                        listing.Error = BoBoProtocol.GetStr(authRes, "error", "双向密钥身份校验失败。");
                                        return listing;
                                    }
                                }

                                // Host may prompt for 30s on temporary-session directory access confirmation; wait 40s
                                hsCts.CancelAfter(40000);
                                var req = new Dictionary<string, object>();
                                req["type"] = "FILE_LIST_REQ";
                                req["path"] = remotePath ?? "";
                                await BoBoProtocol.WriteJsonAsync(sslStream, req, hsCts.Token).ConfigureAwait(false);

                                BoBoFrame? respFrame = await BoBoProtocol.ReadOneFrameAsync(sslStream, hsCts.Token, BoBoProtocol.MaxControlPayloadBytes).ConfigureAwait(false);
                                if (!respFrame.HasValue || respFrame.Value.Type != BoBoPacketType.ControlJson)
                                {
                                    listing.Error = "未收到远端目录响应。";
                                    return listing;
                                }
                                var resp = BoBoProtocol.ParseJsonPayload(respFrame.Value.Payload);
                                if (BoBoProtocol.GetStr(resp, "type", "") != "FILE_LIST_RESP")
                                {
                                    listing.Error = BoBoProtocol.GetStr(resp, "error", BoBoProtocol.GetStr(resp, "message", "读取远端目录失败。"));
                                    return listing;
                                }
                                listing.Ok = BoBoProtocol.GetBool(resp, "ok", false);
                                listing.CurrentPath = BoBoProtocol.GetStr(resp, "currentPath", "");
                                listing.ParentPath = BoBoProtocol.GetStr(resp, "parentPath", "");
                                listing.Error = BoBoProtocol.GetStr(resp, "error", "");
                                object rawEntries;
                                if (resp != null && resp.TryGetValue("entries", out rawEntries) && rawEntries is System.Collections.IEnumerable && !(rawEntries is string))
                                {
                                    foreach (object item in (System.Collections.IEnumerable)rawEntries)
                                    {
                                        var d = item as Dictionary<string, object>;
                                        if (d == null) continue;
                                        listing.Entries.Add(new BoBoRemoteDirEntry
                                        {
                                            Name = BoBoProtocol.GetStr(d, "name", ""),
                                            FullPath = BoBoProtocol.GetStr(d, "fullPath", ""),
                                            IsDirectory = BoBoProtocol.GetBool(d, "isDirectory", false),
                                            SizeBytes = BoBoProtocol.GetLong(d, "sizeBytes", 0L),
                                            LastWriteUtcTicks = BoBoProtocol.GetLong(d, "lastWriteUtcTicks", 0L)
                                        });
                                    }
                                }
                                return listing;
                            }
                        }
                        catch (Exception ex)
                        {
                            bool callerCanceled;
                            bool transient;
                            string msg;
                            ClassifyHandshakeException(ex, hsCts.Token, ct, targetPort, "对方 BoBo远程", out callerCanceled, out transient, out msg);
                            listing.Error = callerCanceled ? "已取消浏览远端目录。" : msg;
                            return listing;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                listing.Error = "读取远端目录失败：" + ex.Message;
                return listing;
            }
        }

        internal static async Task<BoBoRemoteDirListing> ListRemoteDirectoryWithFailoverAsync(
            string primaryHost,
            int primaryPort,
            List<string> alternateEndpoints,
            string remotePath,
            BoBoIdentityStore identityStore,
            CancellationToken ct,
            string expectedNodeId,
            string expectedThumbprint,
            string v8RelayBaseUrl = null,
            string v8TargetDeviceCode = null)
        {
            string curNodeId = expectedNodeId;
            string curThumb = expectedThumbprint;
            BoBoRemoteDirListing res = await ListRemoteDirectoryAsync(
                primaryHost, primaryPort, remotePath, identityStore, ct, curNodeId, curThumb, v8RelayBaseUrl, v8TargetDeviceCode).ConfigureAwait(false);
            if (res.Ok) return res;
            if (!res.IdentityConflict)
            {
                if (string.IsNullOrEmpty(curNodeId) && !string.IsNullOrEmpty(res.RemoteNodeId))
                    curNodeId = res.RemoteNodeId;
                if (string.IsNullOrEmpty(curThumb) && !string.IsNullOrEmpty(res.RemoteThumbprint))
                    curThumb = res.RemoteThumbprint;
            }
            if (alternateEndpoints != null && alternateEndpoints.Count > 0)
            {
                for (int i = 0; i < alternateEndpoints.Count; i++)
                {
                    if (ct.IsCancellationRequested) break;
                    string altHost;
                    int altPort;
                    string altErr;
                    if (!Engines.TryNormalizeHostAndPort(alternateEndpoints[i], BoBoProtocol.DefaultTcpPort, out altHost, out altPort, out altErr))
                        continue;
                    BoBoRemoteDirListing altRes = await ListRemoteDirectoryAsync(
                        altHost, altPort, remotePath, identityStore, ct, curNodeId, curThumb).ConfigureAwait(false);
                    if (!altRes.IdentityConflict)
                    {
                        if (string.IsNullOrEmpty(curNodeId) && !string.IsNullOrEmpty(altRes.RemoteNodeId))
                            curNodeId = altRes.RemoteNodeId;
                        if (string.IsNullOrEmpty(curThumb) && !string.IsNullOrEmpty(altRes.RemoteThumbprint))
                            curThumb = altRes.RemoteThumbprint;
                    }
                    if (altRes.IdentityConflict)
                    {
                        res = altRes;
                        continue;
                    }
                    if (altRes.Ok) return altRes;
                    res = altRes;
                }
            }
            return res;
        }

        internal static async Task<BoBoFileTransferProgress> PullFileAsync(
            string host,
            int port,
            string remoteFilePath,
            string localSaveDir,
            BoBoIdentityStore identityStore,
            Action<BoBoFileTransferProgress> onProgress,
            CancellationToken ct,
            string expectedNodeId,
            string expectedThumbprint,
            string transferId,
            string v8RelayBaseUrl = null,
            string v8TargetDeviceCode = null)
        {
            string effectiveTid = !string.IsNullOrWhiteSpace(transferId)
                ? transferId.Trim()
                : Guid.NewGuid().ToString("N").Substring(0, 16);
            if (effectiveTid.Length > 16) effectiveTid = effectiveTid.Substring(0, 16);
            var prog = new BoBoFileTransferProgress
            {
                TransferId = effectiveTid,
                FileName = BoBoProtocol.SanitizeReceivedFileName(Path.GetFileName(remoteFilePath ?? ""))
            };
            if (string.IsNullOrWhiteSpace(remoteFilePath))
            {
                prog.Error = "未指定远端文件路径。";
                return prog;
            }

            string saveDir = string.IsNullOrWhiteSpace(localSaveDir) ? GetDefaultReceiveDirectory() : localSaveDir;
            Directory.CreateDirectory(saveDir);
            BoBoIdentityStore id = identityStore ?? BoBoIdentityStore.Default;
            id.EnsureLoaded();
            int targetPort = port > 0 ? port : BoBoProtocol.DefaultTcpPort;
            PruneExpiredPullTransferRecords();

            FileStream outStream = null;
            string tmpPartPath = "";
            string pullKey = (expectedNodeId ?? host ?? "") + "|" + effectiveTid + "|" + remoteFilePath;
            ClientPullRecord pullRec = null;
            bool completedCleanly = false;
            try
            {
                long existingResumeOffset = 0;
                string knownSha = "";
                if (pullTransferRecords.TryGetValue(pullKey, out pullRec) && pullRec != null)
                {
                    lock (pullRec.Sync)
                    {
                        if (!string.IsNullOrEmpty(pullRec.TempFilePath) && File.Exists(pullRec.TempFilePath))
                        {
                            long len = new FileInfo(pullRec.TempFilePath).Length;
                            if (len > 0 && (pullRec.TotalBytes <= 0 || len <= pullRec.TotalBytes))
                            {
                                tmpPartPath = pullRec.TempFilePath;
                                existingResumeOffset = len;
                                knownSha = pullRec.ExpectedSha256 ?? "";
                                pullRec.UpdatedUtcTicks = DateTime.UtcNow.Ticks;
                            }
                        }
                    }
                }
                if (existingResumeOffset == 0)
                {
                    string diskPart;
                    long diskTotal;
                    string diskSha;
                    if (TryLoadPullMeta(saveDir, effectiveTid, remoteFilePath, out diskPart, out diskTotal, out diskSha))
                    {
                        tmpPartPath = diskPart;
                        existingResumeOffset = new FileInfo(diskPart).Length;
                        knownSha = diskSha;
                    }
                }

                using (var client = new TcpClient())
                {
                    BoBoHostServer.DisableSocketInheritance(client.Client);
                    client.NoDelay = true;
                    using (var hsCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    using (hsCts.Token.Register(delegate { try { client.Close(); } catch { } }))
                    {
                        try
                        {
                            hsCts.CancelAfter(15000);
                            await ConnectWithCancelAsync(client, host, targetPort, hsCts.Token, v8RelayBaseUrl, v8TargetDeviceCode, id.NodeId).ConfigureAwait(false);
                            string serverThumb = "";
                            using (var sslStream = new SslStream(client.GetStream(), false,
                                delegate(object sender, X509Certificate cert, X509Chain chain, SslPolicyErrors errs)
                                {
                                    if (cert != null) serverThumb = BoBoIdentityStore.ComputeCertSha256Hex(cert.GetRawCertData());
                                    return cert != null;
                                }))
                            {
                                await sslStream.AuthenticateAsClientAsync("BoBoRemote-V6-Node", null, SslProtocols.Tls12, false).ConfigureAwait(false);
                                await SendHelloAsync(sslStream, id, hsCts.Token).ConfigureAwait(false);
                                BoBoFrame? ackFrame = await BoBoProtocol.ReadOneFrameAsync(sslStream, hsCts.Token, BoBoProtocol.MaxPreAuthPayloadBytes).ConfigureAwait(false);
                                if (!ackFrame.HasValue || ackFrame.Value.Type != BoBoPacketType.ControlJson) { prog.Error = "握手失败。"; return prog; }
                                var ack = BoBoProtocol.ParseJsonPayload(ackFrame.Value.Payload);
                                if (BoBoProtocol.GetStr(ack, "type", "") != "HELLO_ACK" ||
                                    BoBoProtocol.GetStr(ack, "protocol", "") != BoBoProtocol.ProtocolMagic)
                                {
                                    prog.Error = "目标主机未返回有效的 BoBo V6 握手响应。";
                                    return prog;
                                }
                                string hostNodeId = BoBoProtocol.GetStr(ack, "nodeId", "");
                                prog.RemoteNodeId = hostNodeId;
                                prog.RemoteThumbprint = serverThumb;
                                if ((!string.IsNullOrEmpty(expectedNodeId) &&
                                     !string.Equals(hostNodeId, expectedNodeId, StringComparison.OrdinalIgnoreCase)) ||
                                    (!string.IsNullOrEmpty(expectedThumbprint) &&
                                     !BoBoIdentityStore.FixedTimeEqualsHex(serverThumb, expectedThumbprint)))
                                {
                                    prog.IdentityConflict = true;
                                    prog.Error = "目标地址当前的设备证书指纹与所选设备不一致，已中止取回。";
                                    return prog;
                                }
                                if (!BoBoProtocol.GetBool(ack, "authorized", false) ||
                                    string.IsNullOrEmpty(serverThumb) ||
                                    !id.IsPeerAuthorized(hostNodeId, serverThumb))
                                {
                                    prog.Error = "尚未与该设备完成 BoBo 配对授权，无法取回文件。";
                                    return prog;
                                }
                                if (BoBoProtocol.GetBool(ack, "authChallenge", false))
                                {
                                    string nonce = BoBoProtocol.GetStr(ack, "nonce", "");
                                    var proofMsg = new Dictionary<string, object>();
                                    proofMsg["type"] = "AUTH_PROOF";
                                    proofMsg["signature"] = id.SignAuthChallenge(nonce, serverThumb);
                                    proofMsg["clientCertDer"] = id.CertDerBase64;
                                    await BoBoProtocol.WriteJsonAsync(sslStream, proofMsg, hsCts.Token).ConfigureAwait(false);
                                    BoBoFrame? authFrame = await BoBoProtocol.ReadOneFrameAsync(sslStream, hsCts.Token, BoBoProtocol.MaxPreAuthPayloadBytes).ConfigureAwait(false);
                                    var authRes = authFrame.HasValue && authFrame.Value.Type == BoBoPacketType.ControlJson
                                        ? BoBoProtocol.ParseJsonPayload(authFrame.Value.Payload) : null;
                                    if (BoBoProtocol.GetStr(authRes, "type", "") != "AUTH_RESULT" || !BoBoProtocol.GetBool(authRes, "ok", false))
                                    {
                                        prog.Error = BoBoProtocol.GetStr(authRes, "error", "双向密钥身份校验失败。");
                                        return prog;
                                    }
                                }

                                string canonicalPullKey = (hostNodeId ?? "") + "|" + effectiveTid + "|" + remoteFilePath;
                                if (!string.Equals(canonicalPullKey, pullKey, StringComparison.Ordinal))
                                {
                                    pullKey = canonicalPullKey;
                                    ClientPullRecord canonRec;
                                    if (existingResumeOffset == 0 && pullTransferRecords.TryGetValue(pullKey, out canonRec) && canonRec != null)
                                    {
                                        lock (canonRec.Sync)
                                        {
                                            if (!string.IsNullOrEmpty(canonRec.TempFilePath) && File.Exists(canonRec.TempFilePath))
                                            {
                                                long len = new FileInfo(canonRec.TempFilePath).Length;
                                                if (len > 0 && (canonRec.TotalBytes <= 0 || len <= canonRec.TotalBytes))
                                                {
                                                    tmpPartPath = canonRec.TempFilePath;
                                                    existingResumeOffset = len;
                                                    knownSha = canonRec.ExpectedSha256 ?? "";
                                                    pullRec = canonRec;
                                                }
                                            }
                                        }
                                    }
                                    if (existingResumeOffset == 0)
                                    {
                                        string diskPart2;
                                        long diskTotal2;
                                        string diskSha2;
                                        if (TryLoadPullMeta(saveDir, effectiveTid, remoteFilePath, out diskPart2, out diskTotal2, out diskSha2))
                                        {
                                            tmpPartPath = diskPart2;
                                            existingResumeOffset = new FileInfo(diskPart2).Length;
                                            knownSha = diskSha2;
                                        }
                                    }
                                }

                                hsCts.CancelAfter(Timeout.Infinite);

                                var pullReq = new Dictionary<string, object>();
                                pullReq["type"] = "FILE_PULL_REQ";
                                pullReq["transferId"] = effectiveTid;
                                pullReq["path"] = remoteFilePath;
                                pullReq["supportsPreparing"] = true;
                                if (existingResumeOffset > 0)
                                {
                                    pullReq["resumeOffset"] = existingResumeOffset;
                                    if (!string.IsNullOrEmpty(knownSha)) pullReq["knownSha256"] = knownSha;
                                }

                                Dictionary<string, object> offerObj = null;
                                using (var prepCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                                using (prepCts.Token.Register(delegate { try { client.Close(); } catch { } }))
                                {
                                    prepCts.CancelAfter(120000);
                                    await BoBoProtocol.WriteJsonAsync(sslStream, pullReq, prepCts.Token).ConfigureAwait(false);
                                    while (true)
                                    {
                                        BoBoFrame? prepOrOffer = await BoBoProtocol.ReadOneFrameAsync(sslStream, prepCts.Token, BoBoProtocol.MaxControlPayloadBytes).ConfigureAwait(false);
                                        if (!prepOrOffer.HasValue || prepOrOffer.Value.Type != BoBoPacketType.ControlJson)
                                        {
                                            prog.Error = "远端未响应文件取回请求。";
                                            return prog;
                                        }
                                        var obj = BoBoProtocol.ParseJsonPayload(prepOrOffer.Value.Payload);
                                        string msgT = BoBoProtocol.GetStr(obj, "type", "");
                                        if (msgT == "FILE_PULL_PREPARING")
                                        {
                                            prepCts.CancelAfter(45000);
                                            prog.Preparing = true;
                                            prog.PreparedBytes = BoBoProtocol.GetLong(obj, "hashedBytes", 0);
                                            long prepTotal = BoBoProtocol.GetLong(obj, "totalBytes", prog.TotalBytes);
                                            if (prepTotal > 0) prog.TotalBytes = prepTotal;
                                            if (onProgress != null) { try { onProgress(prog); } catch { } }
                                            continue;
                                        }
                                        if (msgT == "FILE_PULL_OFFER")
                                        {
                                            prog.Preparing = false;
                                            prepCts.CancelAfter(Timeout.Infinite);
                                            offerObj = obj;
                                            break;
                                        }
                                        prog.Error = "远端未返回有效的文件准备响应。";
                                        return prog;
                                    }
                                }
                                if (offerObj == null || !BoBoProtocol.GetBool(offerObj, "ok", false))
                                {
                                    prog.Error = BoBoProtocol.GetStr(offerObj, "error", "远端拒绝传出该文件。");
                                    return prog;
                                }

                                string sanitizedName = BoBoProtocol.SanitizeReceivedFileName(BoBoProtocol.GetStr(offerObj, "fileName", prog.FileName));
                                long totalBytes = BoBoProtocol.GetLong(offerObj, "totalBytes", -1);
                                string offerSha = BoBoProtocol.GetStr(offerObj, "sha256", "").Trim();
                                long acceptedResume = Math.Max(0L, Math.Min(totalBytes, BoBoProtocol.GetLong(offerObj, "resumeOffset", 0L)));
                                if (totalBytes < 0 || totalBytes > BoBoProtocol.MaxFileTransferBytes || !BoBoProtocol.IsValidHexSha256(offerSha))
                                {
                                    prog.Error = "远端返回的文件元数据无效。";
                                    return prog;
                                }
                                prog.FileName = sanitizedName;
                                prog.TotalBytes = totalBytes;

                                if (acceptedResume > 0 && !string.IsNullOrEmpty(tmpPartPath) && File.Exists(tmpPartPath))
                                {
                                    outStream = new FileStream(tmpPartPath, FileMode.Open, FileAccess.Write, FileShare.None);
                                    outStream.Seek(acceptedResume, SeekOrigin.Begin);
                                    prog.Resumed = true;
                                    prog.BytesTransferred = acceptedResume;
                                    if (onProgress != null) { try { onProgress(prog); } catch { } }
                                }
                                else
                                {
                                    if (!string.IsNullOrEmpty(tmpPartPath) && File.Exists(tmpPartPath))
                                    {
                                        try { File.Delete(tmpPartPath); } catch { }
                                    }
                                    tmpPartPath = Path.Combine(saveDir, ".bobo-pull-" + Guid.NewGuid().ToString("N") + ".part");
                                    outStream = new FileStream(tmpPartPath, FileMode.Create, FileAccess.Write, FileShare.None);
                                }

                                pullRec = new ClientPullRecord
                                {
                                    TempFilePath = tmpPartPath,
                                    TotalBytes = totalBytes,
                                    ExpectedSha256 = offerSha,
                                    UpdatedUtcTicks = DateTime.UtcNow.Ticks
                                };
                                pullTransferRecords[pullKey] = pullRec;
                                SavePullMeta(saveDir, effectiveTid, remoteFilePath, totalBytes, offerSha, tmpPartPath);

                                long currentOffset = acceptedResume;
                                using (ct.Register(delegate { try { client.Close(); } catch { } }))
                                {
                                    while (true)
                                    {
                                        BoBoFrame? f = await BoBoProtocol.ReadOneFrameAsync(sslStream, ct, BoBoProtocol.MaxControlPayloadBytes).ConfigureAwait(false);
                                        if (!f.HasValue)
                                        {
                                            prog.Error = "接收远端文件过程中连接中断。";
                                            return prog;
                                        }
                                        if (f.Value.Type == BoBoPacketType.FileChunk)
                                        {
                                            string chunkTid;
                                            long chunkOffset;
                                            byte[] chunkData;
                                            if (!BoBoProtocol.ParseFileChunkPayload(f.Value.Payload, out chunkTid, out chunkOffset, out chunkData) ||
                                                !string.Equals(chunkTid, effectiveTid, StringComparison.Ordinal) ||
                                                chunkOffset != currentOffset ||
                                                chunkOffset + chunkData.Length > totalBytes)
                                            {
                                                prog.Error = "接收到的文件分片校验异常。";
                                                return prog;
                                            }
                                            if (chunkData.Length > 0)
                                            {
                                                await outStream.WriteAsync(chunkData, 0, chunkData.Length, ct).ConfigureAwait(false);
                                                currentOffset += chunkData.Length;
                                                prog.BytesTransferred = currentOffset;
                                                if (pullRec != null) { lock (pullRec.Sync) { pullRec.UpdatedUtcTicks = DateTime.UtcNow.Ticks; } }
                                                if (onProgress != null) { try { onProgress(prog); } catch { } }
                                            }
                                            continue;
                                        }
                                        if (f.Value.Type == BoBoPacketType.ControlJson)
                                        {
                                            var fin = BoBoProtocol.ParseJsonPayload(f.Value.Payload);
                                            if (BoBoProtocol.GetStr(fin, "type", "") == "FILE_PULL_DONE")
                                            {
                                                if (!BoBoProtocol.GetBool(fin, "ok", false))
                                                {
                                                    prog.Error = BoBoProtocol.GetStr(fin, "error", "远端发送文件中止。");
                                                    return prog;
                                                }
                                                break;
                                            }
                                        }
                                    }
                                }

                                outStream.Flush();
                                outStream.Dispose();
                                outStream = null;

                                long finalLen = File.Exists(tmpPartPath) ? new FileInfo(tmpPartPath).Length : -1;
                                string actualSha = finalLen == totalBytes ? BoBoHostServer.ComputeFileSha256Hex(tmpPartPath) : "";
                                if (finalLen != totalBytes || !BoBoIdentityStore.FixedTimeEqualsHex(actualSha, offerSha))
                                {
                                    try { if (File.Exists(tmpPartPath)) File.Delete(tmpPartPath); } catch { }
                                    tmpPartPath = "";
                                    ClientPullRecord badRec;
                                    pullTransferRecords.TryRemove(pullKey, out badRec);
                                    DeletePullMeta(saveDir, effectiveTid);
                                    prog.Error = finalLen != totalBytes
                                        ? "取回文件字节数与远端声明不一致，已丢弃。"
                                        : "取回文件 SHA-256 校验失败，已丢弃。";
                                    return prog;
                                }

                                string finalPath = BoBoHostServer.AllocateUniqueFilePath(saveDir, sanitizedName);
                                File.Move(tmpPartPath, finalPath);
                                tmpPartPath = "";
                                ClientPullRecord doneRec;
                                pullTransferRecords.TryRemove(pullKey, out doneRec);
                                DeletePullMeta(saveDir, effectiveTid);
                                completedCleanly = true;
                                prog.Completed = true;
                                prog.SavedPath = finalPath;
                                if (onProgress != null) { try { onProgress(prog); } catch { } }
                                return prog;
                            }
                        }
                        catch (Exception ex)
                        {
                            bool callerCanceled;
                            bool transient;
                            string msg;
                            ClassifyHandshakeException(ex, hsCts.Token, ct, targetPort, "对方 BoBo远程", out callerCanceled, out transient, out msg);
                            prog.Error = callerCanceled ? "已取消取回文件。" : msg;
                            return prog;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                prog.Error = "取回文件失败：" + ex.Message;
                return prog;
            }
            finally
            {
                if (outStream != null)
                {
                    try { outStream.Flush(); outStream.Dispose(); } catch { }
                    outStream = null;
                }
                if (!completedCleanly && !string.IsNullOrEmpty(tmpPartPath) && File.Exists(tmpPartPath))
                {
                    try
                    {
                        long partialLen = new FileInfo(tmpPartPath).Length;
                        if (partialLen <= 0 || (prog.TotalBytes > 0 && partialLen > prog.TotalBytes))
                        {
                            File.Delete(tmpPartPath);
                            ClientPullRecord stale;
                            pullTransferRecords.TryRemove(pullKey, out stale);
                            DeletePullMeta(saveDir, effectiveTid);
                        }
                        else if (pullRec != null)
                        {
                            lock (pullRec.Sync) { pullRec.UpdatedUtcTicks = DateTime.UtcNow.Ticks; }
                        }
                    }
                    catch { }
                }
            }
        }

        internal static async Task<BoBoFileTransferProgress> PullFileWithFailoverAsync(
            string primaryHost,
            int primaryPort,
            List<string> alternateEndpoints,
            string remoteFilePath,
            string localSaveDir,
            BoBoIdentityStore identityStore,
            Action<BoBoFileTransferProgress> onProgress,
            CancellationToken ct,
            string expectedNodeId,
            string expectedThumbprint,
            string transferId,
            string v8RelayBaseUrl = null,
            string v8TargetDeviceCode = null)
        {
            string effectiveTid = !string.IsNullOrWhiteSpace(transferId)
                ? transferId.Trim()
                : Guid.NewGuid().ToString("N").Substring(0, 16);
            if (effectiveTid.Length > 16) effectiveTid = effectiveTid.Substring(0, 16);
            string curNodeId = expectedNodeId;
            string curThumb = expectedThumbprint;

            BoBoFileTransferProgress res = await PullFileAsync(
                primaryHost, primaryPort, remoteFilePath, localSaveDir, identityStore, onProgress, ct,
                curNodeId, curThumb, effectiveTid, v8RelayBaseUrl, v8TargetDeviceCode).ConfigureAwait(false);
            if (res.Completed) return res;
            if (!res.IdentityConflict)
            {
                if (string.IsNullOrEmpty(curNodeId) && !string.IsNullOrEmpty(res.RemoteNodeId))
                    curNodeId = res.RemoteNodeId;
                if (string.IsNullOrEmpty(curThumb) && !string.IsNullOrEmpty(res.RemoteThumbprint))
                    curThumb = res.RemoteThumbprint;
            }
            if (alternateEndpoints != null && alternateEndpoints.Count > 0)
            {
                for (int i = 0; i < alternateEndpoints.Count; i++)
                {
                    if (ct.IsCancellationRequested) break;
                    string altHost;
                    int altPort;
                    string altErr;
                    if (!Engines.TryNormalizeHostAndPort(alternateEndpoints[i], BoBoProtocol.DefaultTcpPort, out altHost, out altPort, out altErr))
                        continue;
                    BoBoFileTransferProgress altRes = await PullFileAsync(
                        altHost, altPort, remoteFilePath, localSaveDir, identityStore, onProgress, ct,
                        curNodeId, curThumb, effectiveTid).ConfigureAwait(false);
                    if (!altRes.IdentityConflict)
                    {
                        if (string.IsNullOrEmpty(curNodeId) && !string.IsNullOrEmpty(altRes.RemoteNodeId))
                            curNodeId = altRes.RemoteNodeId;
                        if (string.IsNullOrEmpty(curThumb) && !string.IsNullOrEmpty(altRes.RemoteThumbprint))
                            curThumb = altRes.RemoteThumbprint;
                    }
                    if (altRes.IdentityConflict)
                    {
                        res = altRes;
                        continue;
                    }
                    if (altRes.Completed) return altRes;
                    res = altRes;
                }
            }
            return res;
        }

        internal async Task<Tuple<bool, string, string>> ConnectAndStartStreamAsync(
            BoBoStreamStartOptions options,
            BoBoCoreInterop.BoBoClientNativeHandle nativeHandle,
            CancellationToken externalCt)
        {
            int targetPort = options.Port > 0 ? options.Port : BoBoProtocol.DefaultTcpPort;
            long deadlineTicks = options.ConnectTimeoutMs > 0
                ? (Stopwatch.GetTimestamp() + (long)(Math.Max(1500, options.ConnectTimeoutMs) * Stopwatch.Frequency / 1000.0))
                : 0L;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                Disconnect();
                sessionEstablished = false;
                remotePrivacyActive = false;
                lastDisconnectCode = "";
                lastDisconnectAllowsAutoReconnect = true;
                Interlocked.Exchange(ref disconnectSent, 0);
                identity.EnsureLoaded();
                nativeClient = nativeHandle;
                forcedDisconnectReason = null;
                cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
                CancellationToken ct = cts.Token;
                CancellationToken activeTimeoutTok = CancellationToken.None;

                try
                {
                    tcp = new TcpClient();
                    BoBoHostServer.DisableSocketInheritance(tcp.Client);
                    tcp.NoDelay = true;
                    // Balanced TCP buffers prevent micro-stalls on 2K 90Hz TCP fallback without multi-second bloat
                    tcp.ReceiveBufferSize = 524288;
                    tcp.SendBufferSize = 131072;
                    BoBoUdpSocketUtil.TrySetTcpDscp(tcp.Client);
                    ConfigureTcpKeepAlive(tcp);

                    string serverThumb = "";
                    BoBoFrame? ackFrame;
                    double handshakeRttMs;
                    using (var hsCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    using (hsCts.Token.Register(delegate { try { if (tcp != null) tcp.Close(); } catch { } }))
                    {
                        int hsBudgetMs = 12000;
                        if (deadlineTicks > 0)
                        {
                            int remainMs = (int)((deadlineTicks - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency);
                            if (remainMs <= 0)
                            {
                                Disconnect();
                                return Tuple.Create(false, "TIMEOUT", "重连总时限已到。");
                            }
                            hsBudgetMs = Math.Min(12000, Math.Max(1200, remainMs));
                        }
                        activeTimeoutTok = hsCts.Token;
                        hsCts.CancelAfter(hsBudgetMs);
                        activeV8Ticket = null;
                        routedViaEmbeddedTailnet = await ConnectWithCancelAsync(
                            tcp, options.Host, targetPort, hsCts.Token,
                            options.V8RelayBaseUrl, options.V8TargetDeviceCode, identity.NodeId,
                            delegate(BoBoV8PairTicket tk) { activeV8Ticket = tk; }).ConfigureAwait(false);

                        ssl = new SslStream(tcp.GetStream(), false,
                            delegate(object sender, X509Certificate cert, X509Chain chain, SslPolicyErrors errs)
                            {
                                if (cert != null) serverThumb = BoBoIdentityStore.ComputeCertSha256Hex(cert.GetRawCertData());
                                return cert != null;
                            });
                        await ssl.AuthenticateAsClientAsync("BoBoRemote-V6-Node", null, SslProtocols.Tls12, false).ConfigureAwait(false);
                        long helloStartTicks = Stopwatch.GetTimestamp();
                        await SendHelloAsync(ssl, identity, hsCts.Token).ConfigureAwait(false);

                        ackFrame = await BoBoProtocol.ReadOneFrameAsync(ssl, hsCts.Token, BoBoProtocol.MaxPreAuthPayloadBytes).ConfigureAwait(false);
                        handshakeRttMs = (Stopwatch.GetTimestamp() - helloStartTicks) * 1000.0 / Stopwatch.Frequency;
                    }
                    activeTimeoutTok = CancellationToken.None;
                    if (handshakeRttMs > 0 && handshakeRttMs < 5000) latestRttMs = handshakeRttMs;
                    if (!ackFrame.HasValue || ackFrame.Value.Type != BoBoPacketType.ControlJson)
                    {
                        Disconnect();
                        return Tuple.Create(false, "HANDSHAKE_FAILED", "目标主机未返回有效 BoBo V6 握手。");
                    }

                    var ack = BoBoProtocol.ParseJsonPayload(ackFrame.Value.Payload);
                    if (ack == null || BoBoProtocol.GetStr(ack, "protocol", "") != BoBoProtocol.ProtocolMagic)
                    {
                        Disconnect();
                        return Tuple.Create(false, "NOT_BOBO", "目标主机未运行 BoBo远程 V6。");
                    }

                    if (!BoBoProtocol.GetBool(ack, "allowIncoming", true))
                    {
                        Disconnect();
                        return Tuple.Create(false, "HOST_DISABLED", "对方已关闭「允许本机被控」，请在被控端 BoBo远程 中开启。");
                    }

                    remoteMonitors = BoBoProtocol.ParseMonitors(ack, "monitors");
                    RemotePlatform = BoBoProtocol.GetStr(ack, "platform", BoBoProtocol.PlatformWindows);
                    SupportsSuperDisplayViewport = string.Equals(RemotePlatform, BoBoProtocol.PlatformWindows, StringComparison.OrdinalIgnoreCase) &&
                        BoBoProtocol.GetInt(ack, "superDisplayVersion", 0) >= BoBoDisplayState.Version;
                    RemoteHostControlMode = BoBoProtocol.GetStr(ack, "hostControlMode", BoBoProtocol.ControlModeFull);
                    string hostNodeId = BoBoProtocol.GetStr(ack, "nodeId", "");
                    string hostCode = BoBoProtocol.GetStr(ack, "deviceCode", "");
                    string hostName = BoBoProtocol.GetStr(ack, "deviceName", options.Host);
                    string nonce = BoBoProtocol.GetStr(ack, "nonce", "");

                    // Strict Client TOFU Certificate Pinning + Session Reconnect Identity Lock
                    if (string.IsNullOrEmpty(serverThumb))
                    {
                        Disconnect();
                        return Tuple.Create(false, "CERT_MISSING", "未能从 TLS 握手获取目标主机证书指纹，已拒绝连接。");
                    }
                    if (!string.IsNullOrEmpty(options.ExpectedHostNodeId) &&
                        !string.Equals(hostNodeId, options.ExpectedHostNodeId, StringComparison.OrdinalIgnoreCase))
                    {
                        Disconnect();
                        return Tuple.Create(false, "PEER_IDENTITY_CHANGED", "重连目标的设备身份与原会话不一致，已中止自动重连。");
                    }
                    if (!string.IsNullOrEmpty(options.ExpectedHostThumbprint) &&
                        !BoBoIdentityStore.FixedTimeEqualsHex(serverThumb, options.ExpectedHostThumbprint))
                    {
                        Disconnect();
                        return Tuple.Create(false, "CERT_MISMATCH", PinMismatchMessage);
                    }
                    if (HasPinMismatch(identity, hostNodeId, serverThumb))
                    {
                        Disconnect();
                        return Tuple.Create(false, "CERT_MISMATCH", PinMismatchMessage);
                    }
                    if (!BoBoProtocol.GetBool(ack, "authorized", false) || !identity.IsPeerAuthorized(hostNodeId, serverThumb))
                    {
                        Disconnect();
                        return Tuple.Create(false, "PAIR_REQUIRED", "请先输入被控端 BoBo远程 生成的 4 位临时配对码。");
                    }

                    // Prove private-key possession over host's fresh sessionNonce before issuing START_STREAM
                    if (BoBoProtocol.GetBool(ack, "authChallenge", false))
                    {
                        var proofMsg = new Dictionary<string, object>();
                        proofMsg["type"] = "AUTH_PROOF";
                        proofMsg["signature"] = identity.SignAuthChallenge(nonce, serverThumb);
                        proofMsg["clientCertDer"] = identity.CertDerBase64;
                        BoBoFrame? authResFrame;
                        using (var authCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        using (authCts.Token.Register(delegate { try { if (tcp != null) tcp.Close(); } catch { } }))
                        {
                            int authBudgetMs = 8000;
                            if (deadlineTicks > 0)
                            {
                                int remainAuthMs = (int)((deadlineTicks - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency);
                                if (remainAuthMs <= 0)
                                {
                                    Disconnect();
                                    return Tuple.Create(false, "TIMEOUT", "重连总时限已到。");
                                }
                                authBudgetMs = Math.Min(8000, Math.Max(1000, remainAuthMs));
                            }
                            activeTimeoutTok = authCts.Token;
                            authCts.CancelAfter(authBudgetMs);
                            long authStartTicks = Stopwatch.GetTimestamp();
                            await BoBoProtocol.WriteJsonAsync(ssl, proofMsg, authCts.Token).ConfigureAwait(false);
                            authResFrame = await BoBoProtocol.ReadOneFrameAsync(ssl, authCts.Token, BoBoProtocol.MaxPreAuthPayloadBytes).ConfigureAwait(false);
                            double authRttMs = (Stopwatch.GetTimestamp() - authStartTicks) * 1000.0 / Stopwatch.Frequency;
                            // AUTH_RESULT avoids cold monitor enumeration on HELLO, giving a truer baseline RTT.
                            if (authRttMs > 0.1 && authRttMs < 5000.0 && (handshakeRttMs <= 0.1 || authRttMs < handshakeRttMs))
                            {
                                handshakeRttMs = authRttMs;
                                latestRttMs = authRttMs;
                            }
                        }
                        activeTimeoutTok = CancellationToken.None;
                        var authRes = authResFrame.HasValue && authResFrame.Value.Type == BoBoPacketType.ControlJson
                            ? BoBoProtocol.ParseJsonPayload(authResFrame.Value.Payload) : null;
                        if (BoBoProtocol.GetStr(authRes, "type", "") != "AUTH_RESULT" || !BoBoProtocol.GetBool(authRes, "ok", false))
                        {
                            string authCode = BoBoProtocol.GetStr(authRes, "code", "AUTH_FAILED");
                            if (string.IsNullOrEmpty(authCode)) authCode = "AUTH_FAILED";
                            Disconnect();
                            return Tuple.Create(false, authCode, BoBoProtocol.GetStr(authRes, "error", "双向密钥身份校验未通过。"));
                        }
                    }

                    connectedHostNodeId = hostNodeId;
                    connectedHostThumbprint = serverThumb;
                    bool ackSessionOnly = BoBoProtocol.GetBool(ack, "sessionOnly", false);
                    IsSessionOnly = ackSessionOnly;
                    if (!string.IsNullOrEmpty(hostNodeId))
                    {
                        string hostMac = BoBoWakeOnLan.NormalizeMacAddress(BoBoProtocol.GetStr(ack, "macAddress", ""));
                        var peerRec = new BoBoAuthorizedPeer
                        {
                            NodeId = hostNodeId,
                            DeviceCode = hostCode,
                            DeviceName = hostName,
                            CertThumbprint = serverThumb,
                            LastHost = options.Host,
                            LastPort = targetPort,
                            MacAddress = hostMac,
                            KnownEndpoints = BuildKnownEndpointsFromHelloAck(ack, targetPort),
                            IsSessionOnly = ackSessionOnly
                        };
                        if (ackSessionOnly)
                            identity.AuthorizeSessionPeer(peerRec);
                        else
                            identity.AuthorizeOrUpdatePeer(peerRec);
                    }

                    lastStartOptions = options;
                    activeVideoCodecId = BoBoCoreInterop.VideoCodecH264;
                    activeBitrateKbps = options.BitrateKbps;
                    targetBitrateKbps = options.BitrateKbps;
                    encoderBitrateKbps = 0;
                    hostBandwidthLimited = false;
                    Volatile.Write(ref hostMeasuredSendKbps, 0);
                    lastRestoreHostAudio = options.RestoreHostAudio;
                    var startReq = new Dictionary<string, object>();
                    startReq["type"] = "START_STREAM";
                    startReq["monitorIndex"] = options.MonitorIndex;
                    startReq["width"] = options.Width;
                    startReq["height"] = options.Height;
                    startReq["fps"] = options.Fps;
                    startReq["bitrateKbps"] = options.BitrateKbps;
                    startReq["autoBitrate"] = options.AutoBitrate;
                    startReq["freeMouse"] = options.FreeMouse;
                    startReq["muteHost"] = options.MuteHostAudio;
                    startReq["lockOnDisconnect"] = options.LockOnDisconnect;
                    startReq["restoreHostAudio"] = options.RestoreHostAudio;
                    startReq["requestPrivacy"] = options.RequestPrivacy;
                    startReq["clipboardSync"] = !ackSessionOnly && options.ClipboardSync;
                    startReq["superDisplay"] = options.SuperDisplay && SupportsSuperDisplayViewport;
                    startReq["preserveNativeResolution"] = options.PreserveNativeResolution;
                    startReq["preserveTierResolution"] = options.PreserveTierResolution;
                    startReq["clientWidth"] = options.ClientWidth;
                    startReq["clientHeight"] = options.ClientHeight;
                    if (SupportsSuperDisplayViewport)
                    {
                        startReq["superDisplayVersion"] = BoBoDisplayState.Version;
                        startReq["fullscreen"] = options.ClientFullscreen;
                    }
                    bool canHevcDec = options.PreferHevc && BoBoCoreInterop.IsHevcDecodeSupported();
                    startReq["preferHevc"] = canHevcDec;
                    startReq["videoCodecs"] = canHevcDec ? new string[] { "hevc", "h264" } : new string[] { "h264" };
                    startReq["supportsChroma444"] = true;
                    startReq["chroma444"] = options.Chroma444;
                    if (!string.IsNullOrWhiteSpace(options.CustomStunHost) && options.CustomStunPort > 0 && options.CustomStunPort <= 65535)
                    {
                        startReq["stunHost"] = options.CustomStunHost.Trim();
                        startReq["stunPort"] = options.CustomStunPort;
                    }
                    startReq["udpTransport"] = true;
                    startReq["udpCipher"] = "aes-128-gcm";
                    startReq["udpCiphers"] = new string[] { "aes-128-gcm", "aes-128-ctr-hmac" };
                    startReq["udpInterleavedFec"] = true;
                    startReq["udpRsFec"] = true;
                    startReq["udpNack"] = true;
                    startReq["udpAudioRed"] = true;
                    startReq["audioCodecs"] = options.PreferCompressedAudio
                        ? new string[] { "aac", "adpcm" }
                        : new string[] { "adpcm" };
                    startReq["nativeLocalCursor"] = true;
                    startReq["cursorMetrics"] = true;
                    startReq["initialRttMs"] = Math.Round(handshakeRttMs, 1);
                    try
                    {
                        int preSendBuf, preRecvBuf;
                        UdpClient preUc = CreateDualStackMediaUdp(out preSendBuf, out preRecvBuf);
                        if (preUc != null)
                        {
                            Volatile.Write(ref clientUdpSendBufBytes, preSendBuf);
                            Volatile.Write(ref clientUdpRecvBufBytes, preRecvBuf);
                            int prePort = ((IPEndPoint)preUc.Client.LocalEndPoint).Port;
                            lock (udpGate)
                            {
                                if (preBoundUdp != null) { try { preBoundUdp.Close(); } catch { } }
                                preBoundUdp = preUc;
                            }
                            List<BoBoUdpCandidate> initClientCands = BoBoNatTraversal.GatherLocalCandidates(prePort, null, false);
                            if (initClientCands.Count > 0)
                            {
                                startReq["udpCandidates"] = BoBoNatTraversal.ToProtocolObjects(initClientCands);
                            }
                        }
                    }
                    catch { }
                    await SendJsonInternalAsync(startReq, ct).ConfigureAwait(false);

                    Interlocked.Exchange(ref lastRxTicks, Stopwatch.GetTimestamp());
                    connected = true;
                    sessionEstablished = true;
                    Task _rx = Task.Run(delegate { return ReceiveLoopAsync(ct); });
                    Task _ping = Task.Run(delegate { return PingLoopAsync(ct); });
                    return Tuple.Create(true, "OK", hostName);
                }
                catch (Exception ex)
                {
                    bool callerCanceled;
                    bool transient;
                    string msg;
                    ClassifyHandshakeException(ex, activeTimeoutTok, externalCt, targetPort, "被控端", out callerCanceled, out transient, out msg);
                    Disconnect();
                    if (callerCanceled)
                    {
                        throw new OperationCanceledException(externalCt);
                    }
                    bool hasDeadlineLeft = deadlineTicks == 0 ||
                        ((deadlineTicks - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency) > 800.0;
                    if (!(attempt == 0 && transient && hasDeadlineLeft && !externalCt.IsCancellationRequested))
                    {
                        bool wasTimeout = false;
                        try { wasTimeout = activeTimeoutTok.CanBeCanceled && activeTimeoutTok.IsCancellationRequested; } catch { }
                        if (wasTimeout || ex is OperationCanceledException)
                        {
                            return Tuple.Create(false, "TIMEOUT", msg);
                        }
                        var sock = ex as SocketException;
                        if (sock == null && ex.InnerException != null) sock = ex.InnerException as SocketException;
                        if (sock != null)
                        {
                            return Tuple.Create(false, "OFFLINE", msg);
                        }
                        return Tuple.Create(false, "CONNECT_FAILED", msg);
                    }
                }
                await Task.Delay(350, externalCt).ConfigureAwait(false);
            }
            return Tuple.Create(false, "CONNECT_FAILED", "连接被控端失败。");
        }

        private async Task ReceiveLoopAsync(CancellationToken ct)
        {
            string disconnectReason = "连接已断开";
            try
            {
                while (!ct.IsCancellationRequested && connected && ssl != null)
                {
                    BoBoFrame? frameOpt = await BoBoProtocol.ReadOneFrameAsync(ssl, ct).ConfigureAwait(false);
                    if (!frameOpt.HasValue) break;
                    Interlocked.Exchange(ref lastRxTicks, Stopwatch.GetTimestamp());
                    BoBoFrame frame = frameOpt.Value;

                    if (frame.Type == BoBoPacketType.VideoLossless444)
                    {
                        Interlocked.Add(ref clientMediaBytesAccum, (frame.Payload != null ? frame.Payload.Length : 0) + BoBoProtocol.HeaderBytes);
                        int w444, h444;
                        bool isFull444;
                        byte[] b444;
                        if (BoBoProtocol.ParseVideoPayload(frame.Payload, out w444, out h444, out isFull444, out b444))
                        {
                            Interlocked.Increment(ref videoFramesReceived);
                            BoBoCoreInterop.BoBoClientNativeHandle nc = nativeClient;
                            if (nc != null) nc.PushLossless444(b444, b444.Length, w444, h444, frame.FlagsOrTimestamp);
                            Action<byte[], bool, int, int> ev444 = Lossless444FrameReceived;
                            if (ev444 != null) { try { ev444(b444, isFull444, w444, h444); } catch { } }
                        }
                        continue;
                    }

                    if (frame.Type == BoBoPacketType.VideoH264 || frame.Type == BoBoPacketType.VideoHevc)
                    {
                        if (ShouldIgnoreTcpVideoDuringUdp(udpActive, Interlocked.Read(ref lastUdpVideoFrameRxTicks))) continue; // Ignore straggling pre-switchover TCP video once UDP+FEC delivers real video frames
                        Interlocked.Add(ref clientMediaBytesAccum, (frame.Payload != null ? frame.Payload.Length : 0) + BoBoProtocol.HeaderBytes);
                        int w, h;
                        bool isKey;
                        byte[] h264;
                        if (BoBoProtocol.ParseVideoPayload(frame.Payload, out w, out h, out isKey, out h264))
                        {
                            int vCodec = (frame.Type == BoBoPacketType.VideoHevc)
                                ? BoBoCoreInterop.VideoCodecHevc
                                : BoBoCoreInterop.VideoCodecH264;
                            activeVideoCodecId = vCodec;
                            Interlocked.Increment(ref videoFramesReceived);
                            BoBoCoreInterop.BoBoClientNativeHandle nc = nativeClient;
                            if (nc != null)
                            {
                                int pushRc = nc.PushVideoEx(h264, h264.Length, isKey, w, h, vCodec, frame.FlagsOrTimestamp);
                                if (pushRc == BoBoCoreInterop.PushVideoNeedKeyframe && ShouldEmitDecodeQueueIdrRequest())
                                {
                                    SendRequestKeyframe();
                                }
                            }
                            Action<byte[], bool, int, int> rawEv = RawVideoFrameReceived;
                            if (rawEv != null) { try { rawEv(h264, isKey, w, h); } catch { } }
                        }
                        continue;
                    }

                    if (frame.Type == BoBoPacketType.AudioAdpcm || frame.Type == BoBoPacketType.AudioAac)
                    {
                        if (udpActive) continue;
                        Interlocked.Add(ref clientMediaBytesAccum, (frame.Payload != null ? frame.Payload.Length : 0) + BoBoProtocol.HeaderBytes);
                        int sr, ch, samples;
                        byte[] audioBytes;
                        if (BoBoProtocol.ParseAudioPayload(frame.Payload, out sr, out ch, out samples, out audioBytes))
                        {
                            int codecId = (frame.Type == BoBoPacketType.AudioAac)
                                ? BoBoCoreInterop.AudioCodecAac
                                : BoBoCoreInterop.AudioCodecAdpcm;
                            BoBoCoreInterop.BoBoClientNativeHandle nc = nativeClient;
                            if (nc != null) nc.PushAudioEx(audioBytes, audioBytes.Length, sr, ch, samples, codecId);
                        }
                        continue;
                    }

                    if (frame.Type == BoBoPacketType.CursorShape)
                    {
                        if (!udpActive) ApplyRemoteCursorShape(frame.Payload, 0);
                        continue;
                    }

                    if (frame.Type == BoBoPacketType.ControlJson)
                    {
                        var msg = BoBoProtocol.ParseJsonPayload(frame.Payload);
                        if (msg == null) continue;
                        string t = BoBoProtocol.GetStr(msg, "type", "");
                        if (t == "STREAM_STARTED")
                        {
                            List<BoBoMonitorDescriptor> mons = BoBoProtocol.ParseMonitors(msg, "monitors");
                            if (mons.Count > 0) remoteMonitors = mons;
                            int w = BoBoProtocol.GetInt(msg, "width", 1920);
                            int h = BoBoProtocol.GetInt(msg, "height", 1080);
                            int fps = BoBoProtocol.GetInt(msg, "fps", 60);
                            int actualBps = BoBoProtocol.GetInt(msg, "bitrateKbps", activeBitrateKbps);
                            if (actualBps > 0) activeBitrateKbps = actualBps;
                            int tgtBps = BoBoProtocol.GetInt(msg, "targetBitrateKbps", actualBps);
                            if (tgtBps > 0) targetBitrateKbps = tgtBps;
                            int encBps = BoBoProtocol.GetInt(msg, "encoderBitrateKbps", 0);
                            if (encBps > 0) encoderBitrateKbps = encBps;
                            int hSndBuf = BoBoProtocol.GetInt(msg, "udpSendBufBytes", 0);
                            int hRcvBuf = BoBoProtocol.GetInt(msg, "udpRecvBufBytes", 0);
                            if (hSndBuf > 0) Volatile.Write(ref hostUdpSendBufBytes, hSndBuf);
                            if (hRcvBuf > 0) Volatile.Write(ref hostUdpRecvBufBytes, hRcvBuf);
                            string startedPlat = BoBoProtocol.GetStr(msg, "platform", "");
                            if (!string.IsNullOrEmpty(startedPlat)) RemotePlatform = startedPlat;
                            string startedMode = BoBoProtocol.GetStr(msg, "hostControlMode", "");
                            if (!string.IsNullOrEmpty(startedMode)) RemoteHostControlMode = startedMode;
                            HostCursorComposited = BoBoProtocol.GetBool(msg, "hostCursorComposited", false);
                            remotePrivacyActive = BoBoProtocol.GetBool(msg, "privacyActive", false);
                            InitialClipboardSyncActive = msg.ContainsKey("clipboardSync")
                                ? BoBoProtocol.GetBool(msg, "clipboardSync", !IsSessionOnly)
                                : !IsSessionOnly;
                            InitialHostMuted = msg.ContainsKey("hostMuted")
                                ? BoBoProtocol.GetBool(msg, "hostMuted", lastStartOptions != null && lastStartOptions.MuteHostAudio)
                                : (lastStartOptions != null && lastStartOptions.MuteHostAudio);
                            string startedVideoCodec = BoBoProtocol.GetStr(msg, "videoCodec", "h264");
                            activeVideoCodecId = string.Equals(startedVideoCodec, "hevc", StringComparison.OrdinalIgnoreCase)
                                ? BoBoCoreInterop.VideoCodecHevc
                                : BoBoCoreInterop.VideoCodecH264;
                            int initDispScale = BoBoProtocol.GetInt(msg, "displayScalePercent", 0);
                            if (initDispScale > 0) InitialDisplayScalePercent = initDispScale;
                            int initHostHz = BoBoProtocol.GetInt(msg, "hostDisplayHz", 0);
                            if (initHostHz > 0) InitialHostDisplayHz = initHostHz;
                            int initNatW = BoBoProtocol.GetInt(msg, "nativeDesktopWidth", 0);
                            int initNatH = BoBoProtocol.GetInt(msg, "nativeDesktopHeight", 0);
                            if (initNatW > 0 && initNatH > 0)
                            {
                                InitialNativeDesktopWidth = initNatW;
                                InitialNativeDesktopHeight = initNatH;
                            }
                            BoBoCoreInterop.BoBoClientNativeHandle curNc = nativeClient;
                            if (curNc != null) curNc.SetHostCursorComposited(HostCursorComposited);

                            // Auto-activate encrypted UDP+FEC/NACK channel (preserving tsnet 49811 bridge vs direct host media port)
                            int udpPort = BoBoProtocol.GetInt(msg, "udpPort", 0);
                            int tsnetUdpPort = BoBoProtocol.GetInt(msg, "tsnetUdpPort", 0);
                            long udpSidLong = BoBoProtocol.GetLong(msg, "udpSessionId", 0);
                            string udpKeyB64 = BoBoProtocol.GetStr(msg, "udpKey", "");
                            string udpCipherStr = BoBoProtocol.GetStr(msg, "udpCipher", "aes-128-ctr-hmac");
                            BoBoUdpCipherMode udpCipherMode = string.Equals(udpCipherStr, "aes-128-gcm", StringComparison.OrdinalIgnoreCase)
                                ? BoBoUdpCipherMode.Aes128Gcm
                                : BoBoUdpCipherMode.Aes128CtrHmac;
                            bool hostUdpNack = BoBoProtocol.GetBool(msg, "udpNack", false);
                            bool hostQualityRouting = BoBoProtocol.GetBool(msg, "udpQualityRouting", false);
                            List<BoBoUdpCandidate> hostInitCands = BoBoNatTraversal.ParseCandidatesFromKey(msg, "udpCandidates");
                            if (udpPort > 0 && udpSidLong != 0 && !string.IsNullOrEmpty(udpKeyB64))
                            {
                                TryStartUdpChannel(udpPort, tsnetUdpPort, unchecked((uint)udpSidLong), udpKeyB64, hostUdpNack, hostQualityRouting, udpCipherMode, hostInitCands, ct);
                            }

                            Action<List<BoBoMonitorDescriptor>, int, int, int> ev = StreamStarted;
                            if (ev != null) { try { ev(remoteMonitors, w, h, fps); } catch { } }
                            PublishDisplayState(msg, false, true);
                        }
                        else if (t == "RECONFIGURED")
                        {
                            bool ok = BoBoProtocol.GetBool(msg, "ok", true);
                            int reqId = BoBoProtocol.GetInt(msg, "requestId", 0);
                            int actualBps = BoBoProtocol.GetInt(msg, "bitrateKbps", activeBitrateKbps);
                            if (actualBps > 0) activeBitrateKbps = actualBps;
                            int tgtBps = BoBoProtocol.GetInt(msg, "targetBitrateKbps", actualBps);
                            if (tgtBps > 0) targetBitrateKbps = tgtBps;
                            int encBps = BoBoProtocol.GetInt(msg, "encoderBitrateKbps", 0);
                            if (encBps > 0) encoderBitrateKbps = encBps;
                            string vCodecStr = BoBoProtocol.GetStr(msg, "videoCodec", "");
                            if (ok && !string.IsNullOrEmpty(vCodecStr))
                            {
                                activeVideoCodecId = string.Equals(vCodecStr, "hevc", StringComparison.OrdinalIgnoreCase)
                                    ? BoBoCoreInterop.VideoCodecHevc
                                    : BoBoCoreInterop.VideoCodecH264;
                            }
                            if (ok) PublishDisplayState(msg, false, false);
                            Action<BoBoReconfigureResult> recEv = ReconfigureCompleted;
                            if (recEv != null)
                            {
                                var recRes = new BoBoReconfigureResult
                                {
                                    Ok = ok,
                                    RequestId = reqId,
                                    MonitorIndex = BoBoProtocol.GetInt(msg, "monitorIndex", 0),
                                    Width = BoBoProtocol.GetInt(msg, "width", 0),
                                    Height = BoBoProtocol.GetInt(msg, "height", 0),
                                    NativeDesktopWidth = BoBoProtocol.GetInt(msg, "nativeDesktopWidth", 0),
                                    NativeDesktopHeight = BoBoProtocol.GetInt(msg, "nativeDesktopHeight", 0),
                                    Fps = BoBoProtocol.GetInt(msg, "fps", 0),
                                    BitrateKbps = actualBps > 0 ? actualBps : tgtBps,
                                    TargetBitrateKbps = tgtBps > 0 ? tgtBps : actualBps,
                                    HostDisplayHz = BoBoProtocol.GetInt(msg, "hostDisplayHz", 0),
                                    DisplayScalePercent = BoBoProtocol.GetInt(msg, "displayScalePercent", 0),
                                    VideoCodec = vCodecStr,
                                    Chroma444 = BoBoProtocol.GetBool(msg, "chroma444", false),
                                    Error = BoBoProtocol.GetStr(msg, "error", ""),
                                    Notice = BoBoProtocol.GetStr(msg, "notice", "")
                                };
                                try { recEv(recRes); } catch { }
                            }
                        }
                        else if (t == "UDP_CANDIDATES")
                        {
                            List<BoBoUdpCandidate> remoteCands = BoBoNatTraversal.ParseCandidatesFromMessage(msg);
                            if (remoteCands.Count > 0)
                            {
                                AddUdpCandidatesAndProbe(remoteCands);
                            }
                        }
                        else if (t == "CURSOR_MODE_STATE")
                        {
                            HostCursorComposited = BoBoProtocol.GetBool(msg, "hostCursorComposited", true);
                            BoBoCoreInterop.BoBoClientNativeHandle curNc = nativeClient;
                            if (curNc != null) curNc.SetHostCursorComposited(HostCursorComposited);
                        }
                        else if (t == "BITRATE_UPDATED")
                        {
                            int newBps = BoBoProtocol.GetInt(msg, "bitrateKbps", activeBitrateKbps);
                            int newFps = BoBoProtocol.GetInt(msg, "fps", 60);
                            if (newBps > 0) activeBitrateKbps = newBps;
                            int tgtBps = BoBoProtocol.GetInt(msg, "targetBitrateKbps", newBps);
                            if (tgtBps > 0) targetBitrateKbps = tgtBps;
                            int encBps = BoBoProtocol.GetInt(msg, "encoderBitrateKbps", 0);
                            if (encBps > 0) encoderBitrateKbps = encBps;
                            Action<int, int> brEv = LiveBitrateUpdated;
                            if (brEv != null) { try { brEv(newBps, newFps); } catch { } }
                        }
                        else if (t == "BITRATE_STATS")
                        {
                            int tgtBps = BoBoProtocol.GetInt(msg, "targetBitrateKbps", 0);
                            int encBps = BoBoProtocol.GetInt(msg, "encoderBitrateKbps", 0);
                            int sndKbps = BoBoProtocol.GetInt(msg, "actualSendKbps", -1);
                            int hSndBuf = BoBoProtocol.GetInt(msg, "udpSendBufBytes", 0);
                            int hRcvBuf = BoBoProtocol.GetInt(msg, "udpRecvBufBytes", 0);
                            hostBandwidthLimited = BoBoProtocol.GetBool(msg, "bandwidthLimited", false);
                            if (tgtBps > 0) targetBitrateKbps = tgtBps;
                            if (encBps > 0) encoderBitrateKbps = encBps;
                            if (sndKbps >= 0) Volatile.Write(ref hostMeasuredSendKbps, sndKbps);
                            if (hSndBuf > 0) Volatile.Write(ref hostUdpSendBufBytes, hSndBuf);
                            if (hRcvBuf > 0) Volatile.Write(ref hostUdpRecvBufBytes, hRcvBuf);
                        }
                        else if (t == "DISCONNECT_POLICY_STATE")
                        {
                            bool ok = msg.ContainsKey("ok") ? BoBoProtocol.GetBool(msg, "ok", true) : true;
                            bool lockPol = BoBoProtocol.GetBool(msg, "lockOnDisconnect", false);
                            bool audPol = BoBoProtocol.GetBool(msg, "restoreHostAudio", true);
                            int reqId = BoBoProtocol.GetInt(msg, "requestId", 0);
                            string reason = BoBoProtocol.GetStr(msg, "reason", "");
                            lastRestoreHostAudio = audPol;
                            Action<bool, bool> polEv = DisconnectPolicyConfirmed;
                            if (polEv != null) { try { polEv(lockPol, audPol); } catch { } }
                            Action<bool, bool, bool, int, string> polAckEv = DisconnectPolicyStateChanged;
                            if (polAckEv != null) { try { polAckEv(ok, lockPol, audPol, reqId, reason); } catch { } }
                        }
                        else if (t == "SUPER_DISPLAY_STATE")
                        {
                            PublishDisplayState(msg, true, true);
                        }
                        else if (t == "CLIPBOARD_TEXT")
                        {
                            string cbTxt = BoBoProtocol.GetStr(msg, "text", "");
                            if (!string.IsNullOrEmpty(cbTxt) && cbTxt.Length <= BoBoClipboardSyncHelper.MaxClipboardTextChars)
                            {
                                Action<string> cbEv = RemoteClipboardTextReceived;
                                if (cbEv != null) { try { cbEv(cbTxt); } catch { } }
                            }
                        }
                        else if (t == "CLIPBOARD_IMAGE")
                        {
                            string b64 = BoBoProtocol.GetStr(msg, "pngBase64", "");
                            if (!string.IsNullOrEmpty(b64) && b64.Length <= (BoBoClipboardSyncHelper.MaxClipboardPngBytes * 4 / 3) + 16)
                            {
                                try
                                {
                                    byte[] png = Convert.FromBase64String(b64);
                                    if (png != null && png.Length >= 8 && png.Length <= BoBoClipboardSyncHelper.MaxClipboardPngBytes)
                                    {
                                        Action<byte[]> imgEv = RemoteClipboardImageReceived;
                                        if (imgEv != null) { try { imgEv(png); } catch { } }
                                    }
                                }
                                catch { }
                            }
                        }
                        else if (t == "DISPLAY_SCALE_STATE")
                        {
                            bool ok = BoBoProtocol.GetBool(msg, "ok", false);
                            int scalePct = BoBoProtocol.GetInt(msg, "scalePercent", 0);
                            int reqId = BoBoProtocol.GetInt(msg, "requestId", 0);
                            string err = BoBoProtocol.GetStr(msg, "error", "");
                            Action<bool, int, string> dsEv = DisplayScaleStateChanged;
                            if (dsEv != null) { try { dsEv(ok, scalePct, err); } catch { } }
                            Action<bool, int, int, string> dsAckEv = DisplayScaleAckReceived;
                            if (dsAckEv != null) { try { dsAckEv(ok, scalePct, reqId, err); } catch { } }
                        }
                        else if (t == "PONG")
                        {
                            long sentTicks = BoBoProtocol.GetLong(msg, "ts", 0);
                            if (sentTicks > 0)
                            {
                                double rtt = (Stopwatch.GetTimestamp() - sentTicks) * 1000.0 / Stopwatch.Frequency;
                                if (rtt >= 0 && rtt < 10000)
                                {
                                    latestTlsRttMs = rtt;
                                    // P1-4: Never overwrite active UDP RTT with TLS control RTT
                                    if (!udpActive)
                                    {
                                        latestRttMs = rtt;
                                        RecordRttSample(rtt);
                                        Action<double> rttEv = RttUpdated;
                                        if (rttEv != null) { try { rttEv(rtt); } catch { } }
                                    }
                                }
                            }
                        }
                        else if (t == "PRIVACY_STATE")
                        {
                            bool act = BoBoProtocol.GetBool(msg, "active", false);
                            bool req = msg.ContainsKey("requested") ? BoBoProtocol.GetBool(msg, "requested", act) : act;
                            bool ok = msg.ContainsKey("ok") ? BoBoProtocol.GetBool(msg, "ok", act == req) : (act == req);
                            int reqId = BoBoProtocol.GetInt(msg, "requestId", 0);
                            string reason = BoBoProtocol.GetStr(msg, "reason", "");
                            remotePrivacyActive = act;
                            Action<bool> privEv = RemotePrivacyStateChanged;
                            if (privEv != null) { try { privEv(act); } catch { } }
                            Action<bool, bool, bool, int, string> ackEv = PrivacyAckReceived;
                            if (ackEv != null) { try { ackEv(ok, act, req, reqId, reason); } catch { } }
                        }
                        else if (t == "MUTE_HOST_STATE")
                        {
                            bool ok = BoBoProtocol.GetBool(msg, "ok", false);
                            bool muted = BoBoProtocol.GetBool(msg, "muted", false);
                            bool req = msg.ContainsKey("requested") ? BoBoProtocol.GetBool(msg, "requested", muted) : muted;
                            int reqId = BoBoProtocol.GetInt(msg, "requestId", 0);
                            string reason = BoBoProtocol.GetStr(msg, "reason", "");
                            Action<bool, bool, bool, int, string> muteEv = HostMuteStateChanged;
                            if (muteEv != null) { try { muteEv(ok, muted, req, reqId, reason); } catch { } }
                        }
                        else if (t == "CLIPBOARD_SYNC_STATE")
                        {
                            bool ok = BoBoProtocol.GetBool(msg, "ok", false);
                            bool enabled = BoBoProtocol.GetBool(msg, "enabled", false);
                            bool req = msg.ContainsKey("requested") ? BoBoProtocol.GetBool(msg, "requested", enabled) : enabled;
                            int reqId = BoBoProtocol.GetInt(msg, "requestId", 0);
                            string reason = BoBoProtocol.GetStr(msg, "reason", "");
                            Action<bool, bool, bool, int, string> cbSyncEv = ClipboardSyncStateChanged;
                            if (cbSyncEv != null) { try { cbSyncEv(ok, enabled, req, reqId, reason); } catch { } }
                        }
                        else if (t == "SESSION_ENDED")
                        {
                            lastDisconnectCode = BoBoProtocol.GetStr(msg, "code", "SESSION_ENDED");
                            lastDisconnectAllowsAutoReconnect = BoBoProtocol.GetBool(msg, "allowAutoReconnect", false);
                            disconnectReason = BoBoProtocol.GetStr(msg, "reason", "对方已结束本次远控会话。");
                            break;
                        }
                        else if (t == "HOST_NOTICE")
                        {
                            string ncode = BoBoProtocol.GetStr(msg, "code", "");
                            string nmsg = BoBoProtocol.GetStr(msg, "message", "");
                            Action<string, string> noticeEv = HostNoticeReceived;
                            if (noticeEv != null && !string.IsNullOrEmpty(nmsg))
                            {
                                try { noticeEv(ncode, nmsg); } catch { }
                            }
                        }
                        else if (t == "ERROR")
                        {
                            string code = BoBoProtocol.GetStr(msg, "code", "ERROR");
                            string emsg = BoBoProtocol.GetStr(msg, "message", "远端返回错误。");
                            lastDisconnectCode = code;
                            disconnectReason = emsg;
                            Action<string, string> errEv = StreamError;
                            if (errEv != null) { try { errEv(code, emsg); } catch { } }
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) disconnectReason = ex.Message;
            }
            finally
            {
                bool wasConnected = connected;
                connected = false;
                string reason = !string.IsNullOrEmpty(forcedDisconnectReason) ? forcedDisconnectReason : disconnectReason;
                if (wasConnected)
                {
                    ConnectionTelemetry.RecordFlightEvent("client_disconnected",
                        (string.IsNullOrEmpty(lastDisconnectCode) ? "" : (lastDisconnectCode + " ")) + (reason ?? ""));
                    Action<string> discEv = Disconnected;
                    if (discEv != null) { try { discEv(reason); } catch { } }
                }
            }
        }

        private void PublishDisplayState(Dictionary<string, object> message, bool isDisplayReply, bool publishLegacyEvent)
        {
            BoBoDisplayState state = BoBoDisplayState.Parse(message, isDisplayReply, SupportsSuperDisplayViewport);
            if (publishLegacyEvent || SupportsSuperDisplayViewport)
            {
                SuperDisplayActive = state.Active;
                SuperDisplayNativeMatch = state.NativeMatch;
            }
            Action<BoBoDisplayState> displayChanged = DisplayStateChanged;
            if (displayChanged != null) { try { displayChanged(state); } catch { } }
            Action<bool, bool, int, int> legacyChanged = SuperDisplayStateChanged;
            if (publishLegacyEvent && legacyChanged != null)
            {
                try
                {
                    legacyChanged(state.Active, state.NativeMatch,
                        BoBoProtocol.GetInt(message, "width", 0), BoBoProtocol.GetInt(message, "height", 0));
                }
                catch { }
            }
        }

        private async Task PingLoopAsync(CancellationToken ct)
        {
            int pingTick = 0;
            while (!ct.IsCancellationRequested && connected)
            {
                try
                {
                    long lastRx = Interlocked.Read(ref lastRxTicks);
                    if (lastRx != 0 && ((Stopwatch.GetTimestamp() - lastRx) / (double)Stopwatch.Frequency) >= 15.0)
                    {
                        forcedDisconnectReason = "连接超时（长时间未收到被控端响应）";
                        try { if (tcp != null) tcp.Close(); } catch { }
                        break;
                    }
                    bool usingUdp = udpActive;
                    if (ShouldSendTcpPingTick(usingUdp, pingTick))
                    {
                        // Keep TCP control channel bidirectionally warm across NAT/firewall/Tailscale even while UDP carries media.
                        var ping = new Dictionary<string, object>();
                        ping["type"] = "PING";
                        ping["ts"] = Stopwatch.GetTimestamp();
                        await SendJsonInternalAsync(ping, ct).ConfigureAwait(false);
                    }
                    if (!usingUdp && latestRttMs > 0.1)
                    {
                        var tel = new Dictionary<string, object>();
                        tel["type"] = "TELEMETRY";
                        tel["rttMs"] = Math.Round(latestRttMs, 1);
                        tel["lossPct"] = 0.0;
                        tel["recvKbps"] = Math.Max(0, ClientMeasuredRecvKbps);
                        SendJsonFireAndForget(tel);
                    }
                    pingTick++;
                    await Task.Delay(750, ct).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }
            }
        }

        private static uint CurrentMonotonicStampMs()
        {
            return unchecked((uint)(Stopwatch.GetTimestamp() * 1000L / Stopwatch.Frequency));
        }

        private static byte[] BuildBo74HelloPayload(uint probeId, byte rank, byte flags, uint stampMs = 0u)
        {
            byte[] p = new byte[14];
            p[0] = 0x42; // B
            p[1] = 0x4F; // O
            p[2] = 0x37; // 7
            p[3] = 0x34; // 4
            BoBoUdpCrypto.WriteUInt32LE(p, 4, probeId);
            p[8] = rank;
            p[9] = flags;
            BoBoUdpCrypto.WriteUInt32LE(p, 10, stampMs);
            return p;
        }

        private void SendUdpHelloProbe(UdpClient uc, BoBoUdpCrypto crypto, UdpProbeCandidate cand, byte flags)
        {
            if (uc == null || crypto == null || cand == null || cand.EndPoint == null) return;
            long nowTicks = Stopwatch.GetTimestamp();
            uint stampMs = CurrentMonotonicStampMs();
            byte rankByte = (byte)Math.Max(0, Math.Min(255, cand.Rank));
            byte[] payload = BuildBo74HelloPayload(cand.ProbeId, rankByte, flags, stampMs);
            udpPathSelector.RecordProbeSent(cand.ProbeId, cand.Kind, cand.Rank, stampMs, nowTicks);
            SendUdpRaw(uc, crypto, BoBoUdpPacketType.Hello, payload, cand.EndPoint);
        }

        private void ActivateOrSwitchUdpCandidate(
            UdpClient uc,
            BoBoUdpCrypto crypto,
            BoBoUdpVideoAssembler assembler,
            UdpProbeCandidate cand,
            IPEndPoint effectiveEp,
            long nowTicks,
            bool useExplicitSwitch)
        {
            bool wasUdpActive = udpActive;
            bool switchedEp = !udpActive || udpRemoteEp == null || !effectiveEp.Equals(udpRemoteEp) || activeUdpProbeId != cand.ProbeId;
            udpRemoteEp = effectiveEp;
            activeUdpProbeId = cand.ProbeId;
            activeUdpPathKind = cand.Kind;
            activeUdpPathRank = cand.Rank;
            Interlocked.Exchange(ref lastUdpRxTicks, nowTicks);
            if (switchedEp)
            {
                Interlocked.Exchange(ref udpActivatedAtTicks, nowTicks);
                Interlocked.Exchange(ref lastUdpVideoFrameRxTicks, 0);
                Interlocked.Exchange(ref lastUdpVideoPliTicks, 0);
            }
            udpBlocked = false;
            Interlocked.Exchange(ref udpEverActivated, 1);
            udpActive = true;
            if (switchedEp)
            {
                udpPathSelector.SetActivePath(cand.ProbeId, cand.Kind, cand.Rank, nowTicks,
                    Interlocked.Read(ref videoFramesReceived),
                    assembler != null ? assembler.DroppedIncompleteFrames : 0);
                latestRttMs = 0.0;
                prevUdpRttMs = 0.0;
                latestJitterMs = 0.0;
                if (!wasUdpActive)
                {
                    assembler.ResetForRecovery(nowTicks);
                    Interlocked.Exchange(ref lastRecoveryPollTicks, nowTicks);
                }
                else
                {
                    assembler.ResetLossBaseline(nowTicks);
                }
                byte selFlags = (byte)(useExplicitSwitch ? 0x05 : 0x01); // ForceSelect | ExplicitSwitch
                SendUdpHelloProbe(uc, crypto, cand, selFlags);
                SendUdpHelloProbe(uc, crypto, cand, selFlags);
                byte[] immediatePing = new byte[8];
                BoBoUdpCrypto.WriteInt64LE(immediatePing, 0, Stopwatch.GetTimestamp());
                SendUdpRaw(uc, crypto, BoBoUdpPacketType.Ping, immediatePing, effectiveEp);
            }
        }

        private UdpProbeCandidate RegisterUdpCandidate(string kind, IPEndPoint ep)
        {
            if (ep == null) return null;
            IPEndPoint normEp = BoBoNatTraversal.NormalizeRemoteEndPoint(ep) ?? ep;
            foreach (UdpProbeCandidate existing in udpProbeTable.Values)
            {
                if (existing != null && existing.EndPoint != null &&
                    existing.EndPoint.Equals(normEp) &&
                    string.Equals(existing.Kind, kind, StringComparison.OrdinalIgnoreCase))
                {
                    return existing;
                }
            }
            uint pid = unchecked((uint)Interlocked.Increment(ref nextUdpProbeId));
            int rankInt = BoBoUdpCandidate.GetRankForKind(kind);
            byte rankByte = (byte)Math.Max(0, Math.Min(255, rankInt));
            var cand = new UdpProbeCandidate
            {
                ProbeId = pid,
                EndPoint = normEp,
                Kind = kind ?? BoBoUdpCandidate.KindDirectIPv4,
                Rank = rankInt,
                HelloPayload = BuildBo74HelloPayload(pid, rankByte, 0x00),
                ForceHelloPayload = BuildBo74HelloPayload(pid, rankByte, 0x01)
            };
            udpProbeTable[pid] = cand;
            udpPathSelector.RegisterCandidate(pid, cand.Kind, cand.Rank);
            udpCandidatesUpdated = true;
            return cand;
        }

        private static UdpClient CreateDualStackMediaUdp(out int actualSendBytes, out int actualRecvBytes)
        {
            actualSendBytes = 0;
            actualRecvBytes = 0;
            UdpClient uc = null;
            try
            {
                uc = new UdpClient(AddressFamily.InterNetworkV6);
                uc.Client.DualMode = true;
                BoBoUdpSocketUtil.ConfigureLowLatencySocket(uc.Client, 8 * 1024 * 1024, 8 * 1024 * 1024, out actualSendBytes, out actualRecvBytes);
                uc.Client.Bind(new IPEndPoint(IPAddress.IPv6Any, 0));
                BoBoHostServer.DisableSocketInheritance(uc.Client);
                return uc;
            }
            catch
            {
                if (uc != null) { try { uc.Close(); } catch { } }
                uc = new UdpClient(AddressFamily.InterNetwork);
                BoBoUdpSocketUtil.ConfigureLowLatencySocket(uc.Client, 8 * 1024 * 1024, 8 * 1024 * 1024, out actualSendBytes, out actualRecvBytes);
                uc.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
                BoBoHostServer.DisableSocketInheritance(uc.Client);
                return uc;
            }
        }

        private List<UdpProbeCandidate> RegisterCandidateList(List<BoBoUdpCandidate> candidates)
        {
            var newlyAdded = new List<UdpProbeCandidate>();
            if (lastStartOptions != null && lastStartOptions.StrictUdpProxyOnly) return newlyAdded;
            if (candidates == null || candidates.Count == 0) return newlyAdded;
            List<BoBoUdpCandidate> expanded = BoBoNatTraversal.ExpandCandidatesWithPortPrediction(candidates, 48);
            for (int i = 0; i < expanded.Count; i++)
            {
                BoBoUdpCandidate c = expanded[i];
                IPEndPoint ep;
                if (c == null || !c.TryGetIPEndPoint(out ep)) continue;
                UdpProbeCandidate reg = RegisterUdpCandidate(c.Kind, ep);
                if (reg != null) newlyAdded.Add(reg);
            }
            return newlyAdded;
        }

        private void AddUdpCandidatesAndProbe(List<BoBoUdpCandidate> candidates)
        {
            if (candidates == null || candidates.Count == 0) return;
            UdpClient uc;
            BoBoUdpCrypto cr;
            lock (udpGate)
            {
                uc = udpClient;
                cr = udpCrypto;
            }
            if (uc == null || cr == null) return;

            List<UdpProbeCandidate> newlyAdded = RegisterCandidateList(candidates);
            long nowTicks = Stopwatch.GetTimestamp();
            byte probeFlags;
            if (!ShouldSendUdpHelloProbe(udpActive, nowTicks, Interlocked.Read(ref udpFallbackSuppressUntilTicks), hostSupportsQualityRouting, out probeFlags))
                return;
            for (int i = 0; i < newlyAdded.Count; i++)
            {
                UdpProbeCandidate p = newlyAdded[i];
                if (p != null && !udpPathSelector.IsCandidateDemoted(p.ProbeId, nowTicks))
                    SendUdpHelloProbe(uc, cr, p, probeFlags);
            }
        }

        private void TryStartUdpChannel(
            int udpPort,
            int tsnetUdpPort,
            uint udpSessionId,
            string udpKeyB64,
            bool hostUdpNack,
            bool hostQualityRouting,
            BoBoUdpCipherMode cipherMode,
            List<BoBoUdpCandidate> hostInitCands,
            CancellationToken ct)
        {
            try
            {
                byte[] key = Convert.FromBase64String(udpKeyB64);
                if (key == null || key.Length < 32) return;
                TcpClient curTcp = tcp;
                if (curTcp == null || curTcp.Client == null) return;
                var tcpEp = curTcp.Client.RemoteEndPoint as IPEndPoint;
                if (tcpEp == null) return;

                IPAddress targetIp = tcpEp.Address;
                if (targetIp.IsIPv4MappedToIPv6) targetIp = targetIp.MapToIPv4();

                UdpClient uc = null;
                lock (udpGate)
                {
                    uc = preBoundUdp;
                    preBoundUdp = null;
                    DisposeUdpLocked();
                }
                if (uc == null)
                {
                    int actSend, actRecv;
                    uc = CreateDualStackMediaUdp(out actSend, out actRecv);
                    Volatile.Write(ref clientUdpSendBufBytes, actSend);
                    Volatile.Write(ref clientUdpRecvBufBytes, actRecv);
                }

                int localUdpPort = ((IPEndPoint)uc.Client.LocalEndPoint).Port;
                var crypto = new BoBoUdpCrypto(udpSessionId, key, false, cipherMode);
                Array.Clear(key, 0, key.Length);
                var assembler = new BoBoUdpVideoAssembler { NackEnabled = hostUdpNack };
                var inCodec = new BoBoUdpInputCodec();

                lock (udpGate)
                {
                    udpClient = uc;
                    udpRemoteEp = null;
                    udpCrypto = crypto;
                    udpAssembler = assembler;
                    udpInputCodec = inCodec;
                    udpActive = false;
                    udpNackNegotiated = hostUdpNack;
                    hostSupportsQualityRouting = hostQualityRouting;
                    latestJitterMs = 0.0;
                    prevUdpRttMs = 0.0;
                    lastUdpRxTicks = 0;
                    Interlocked.Exchange(ref udpActivatedAtTicks, 0);
                    Interlocked.Exchange(ref lastUdpVideoFrameRxTicks, 0);
                    Interlocked.Exchange(ref lastUdpVideoPliTicks, 0);
                    Interlocked.Exchange(ref lastRecoveryPollTicks, 0);
                    Interlocked.Exchange(ref udpFallbackSuppressUntilTicks, 0);
                    lastCursorSeq = 0;
                }

                if (hostInitCands != null && hostInitCands.Count > 0)
                {
                    RegisterCandidateList(hostInitCands);
                }

                IPEndPoint fallbackEp = null;
                bool useTsNet = routedViaEmbeddedTailnet;
                if (!useTsNet)
                {
                    BoBoV8PairTicket v8Tk = activeV8Ticket;
                    int v8RelayUdp = (v8Tk != null && v8Tk.RelayUdpPort > 0)
                        ? v8Tk.RelayUdpPort
                        : (lastStartOptions != null ? lastStartOptions.RelayUdpPort : 0);
                    bool useV8UdpRoom = (v8Tk != null && !string.IsNullOrEmpty(v8Tk.SessionToken) && v8RelayUdp > 0);
                    bool useRelay = useV8UdpRoom || (lastStartOptions != null && lastStartOptions.IsCustomRelay && lastStartOptions.RelayUdpPort > 0);
                    string initKind;
                    int initPort;
                    if (useRelay)
                    {
                        initKind = BoBoUdpCandidate.KindRelay;
                        initPort = useV8UdpRoom ? v8RelayUdp : lastStartOptions.RelayUdpPort;
                        if (useV8UdpRoom)
                        {
                            v8UdpHeader21 = BoBoSignalingClient.TryBuildBop8Header(v8Tk.SessionToken, false);
                            v8UdpRelayEp = new IPEndPoint(targetIp, initPort);
                        }
                    }
                    else
                    {
                        string ipStr = targetIp.ToString();
                        bool isTailnetIp = Tailscale.IsTailnetAddress(ipStr);
                        bool isTrueLan = !isTailnetIp && BoBoProtocol.IsPrivateLanIp(ipStr);
                        initKind = isTrueLan
                            ? BoBoUdpCandidate.KindLan
                            : (isTailnetIp
                                ? BoBoUdpCandidate.KindTailscale
                                : (targetIp.AddressFamily == AddressFamily.InterNetworkV6
                                    ? BoBoUdpCandidate.KindDirectIPv6
                                    : BoBoUdpCandidate.KindDirectIPv4));
                        initPort = udpPort;
                    }
                    UdpProbeCandidate initCand = RegisterUdpCandidate(initKind, new IPEndPoint(targetIp, initPort));
                    if (initCand != null)
                    {
                        fallbackEp = initCand.EndPoint;
                        udpRemoteEp = fallbackEp;
                    }
                    if (!useRelay && Tailscale.IsTailnetAddress(targetIp.ToString()))
                    {
                        int tsPort = (tsnetUdpPort > 0 && tsnetUdpPort <= 65535) ? tsnetUdpPort : BoBoProtocol.DefaultUdpPort;
                        if (tsPort != initPort)
                        {
                            UdpProbeCandidate tsCand = RegisterUdpCandidate(BoBoUdpCandidate.KindTailscale, new IPEndPoint(targetIp, tsPort));
                            if (tsCand != null && fallbackEp == null) fallbackEp = tsCand.EndPoint;
                        }
                    }
                }
                else
                {
                    BoBoStreamStartOptions optsSnap = lastStartOptions;
                    string peerHost = optsSnap != null ? optsSnap.Host : "";
                    List<IPAddress> tailnetDirectIps = BoBoEmbeddedTailnet.Default.GetPeerDirectCandidateIps(peerHost);
                    for (int ti = 0; ti < tailnetDirectIps.Count; ti++)
                    {
                        IPAddress tip = tailnetDirectIps[ti];
                        string tipStr = tip.ToString();
                        string directKind = (!Tailscale.IsTailnetAddress(tipStr) && BoBoProtocol.IsPrivateLanIp(tipStr))
                            ? BoBoUdpCandidate.KindLan
                            : (tip.AddressFamily == AddressFamily.InterNetworkV6
                                ? BoBoUdpCandidate.KindDirectIPv6
                                : BoBoUdpCandidate.KindDirectIPv4);
                        RegisterUdpCandidate(directKind, new IPEndPoint(tip, udpPort));
                    }

                    int tsnetRemoteUdpPort = (tsnetUdpPort > 0 && tsnetUdpPort <= 65535) ? tsnetUdpPort : BoBoProtocol.DefaultUdpPort;
                    Task _bridgeTask = Task.Run(async delegate
                    {
                        int bPort = 0;
                        try
                        {
                            bPort = await BoBoEmbeddedTailnet.Default.OpenUdpBridgeAsync(
                                peerHost, tsnetRemoteUdpPort, localUdpPort, 4000, ct).ConfigureAwait(false);
                        }
                        catch { }
                        if (bPort <= 0) return;

                        bool attached = false;
                        lock (udpGate)
                        {
                            if (!ct.IsCancellationRequested && connected && udpClient == uc)
                            {
                                embeddedUdpBridgePort = bPort;
                                attached = true;
                            }
                        }
                        if (!attached)
                        {
                            Task _cl = BoBoEmbeddedTailnet.Default.CloseUdpBridgeAsync(bPort);
                            return;
                        }
                        UdpProbeCandidate bridgeCand = RegisterUdpCandidate(
                            BoBoUdpCandidate.KindTsNet, new IPEndPoint(IPAddress.Loopback, bPort));
                        if (bridgeCand != null)
                        {
                            if (udpRemoteEp == null) udpRemoteEp = bridgeCand.EndPoint;
                            byte bridgeFlags;
                            if (ShouldSendUdpHelloProbe(udpActive, Stopwatch.GetTimestamp(), Interlocked.Read(ref udpFallbackSuppressUntilTicks), hostSupportsQualityRouting, out bridgeFlags))
                            {
                                SendUdpHelloProbe(uc, crypto, bridgeCand, bridgeFlags);
                            }
                        }
                    });
                }

                // Concurrent Dual-Stack RFC 5389 STUN + UPnP/NAT-PMP router mapping on the SAME bound socket
                BoBoStreamStartOptions stunOpts = lastStartOptions;
                string stunHost = stunOpts != null ? stunOpts.CustomStunHost : "";
                int stunPort = stunOpts != null ? stunOpts.CustomStunPort : 0;
                Task _stunTask = Task.Run(async delegate
                {
                    try
                    {
                        Task<BoBoNatTraversal.StunDualProbeResult> stunTask = null;
                        try
                        {
                            var servers = BoBoNatTraversal.BuildDefaultStunServers(stunHost, stunPort);
                            stunTask = clientStunSession.ProbeDualStackAsync(uc.Client, servers, 900, ct);
                        }
                        catch { }
                        Task<BoBoNatTraversal.RouterPortMappingLease> mapTask = BoBoNatTraversal.TryAcquireRouterPortLeaseAsync(localUdpPort, 750, ct);
                        BoBoNatTraversal.StunDualProbeResult stunRes = null;
                        BoBoNatTraversal.RouterPortMappingLease routerLease = null;
                        if (stunTask != null)
                        {
                            try { stunRes = await stunTask.ConfigureAwait(false); } catch { }
                        }
                        try { routerLease = await mapTask.ConfigureAwait(false); } catch { }
                        bool keepLease = false;
                        if (routerLease != null)
                        {
                            lock (udpGate)
                            {
                                if (!ct.IsCancellationRequested && connected && udpClient == uc)
                                {
                                    if (activeRouterLease != null)
                                    {
                                        try { activeRouterLease.Dispose(); } catch { }
                                    }
                                    activeRouterLease = routerLease;
                                    keepLease = true;
                                }
                            }
                            if (!keepLease)
                            {
                                try { routerLease.Dispose(); } catch { }
                            }
                        }
                        if (ct.IsCancellationRequested || !connected || udpClient != uc) return;

                        var mappedList = stunRes != null ? stunRes.AllEndpoints() : new List<IPEndPoint>();
                        if (routerLease != null && routerLease.ExternalEndPoint != null) mappedList.Add(routerLease.ExternalEndPoint);
                        bool symHint = stunRes != null && stunRes.IsSymmetricIPv4;
                        int delta = stunRes != null ? stunRes.ObservedPortDelta : 0;
                        List<BoBoUdpCandidate> localCands = BoBoNatTraversal.GatherLocalCandidates(localUdpPort, mappedList, symHint, delta);
                        if (localCands.Count > 0 && !(lastStartOptions != null && lastStartOptions.StrictUdpProxyOnly))
                        {
                            var candMsg = new Dictionary<string, object>();
                            candMsg["type"] = "UDP_CANDIDATES";
                            candMsg["candidates"] = BoBoNatTraversal.ToProtocolObjects(localCands);
                            SendJsonFireAndForget(candMsg);
                        }
                    }
                    catch { }
                });

                var rxThread = new Thread(() => UdpReceiveLoopThread(uc, crypto, assembler, ct))
                {
                    IsBackground = true,
                    Name = "BoBoClientUdpRx",
                    Priority = ThreadPriority.AboveNormal
                };
                rxThread.Start();
                Task _hb = Task.Run(delegate { return UdpHeartbeatAndFeedbackLoopAsync(uc, crypto, assembler, fallbackEp, ct); });
            }
            catch { }
        }

        private void UdpReceiveLoopThread(UdpClient uc, BoBoUdpCrypto crypto, BoBoUdpVideoAssembler assembler, CancellationToken ct)
        {
            Socket sock = uc.Client;
            byte[] buf = new byte[2048];
            EndPoint remoteEp = new IPEndPoint(
                sock.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
            var readyFrames = new List<BoBoReassembledVideoFrame>(4);
            var nackRequests = new List<BoBoUdpNackRequest>(16);
            var audioRedRx = new BoBoUdpAudioRedReceiver();
            Interlocked.Exchange(ref lastRecoveryPollTicks, 0);

            try
            {
                if (!sock.IsBound)
                {
                    sock.Bind(new IPEndPoint(
                        sock.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0));
                }
            }
            catch { }

            while (!ct.IsCancellationRequested && connected)
            {
                try
                {
                    int pollUs = (udpActive && (assembler.HasPendingBuckets || assembler.IsAwaitingKeyframe)) ? 2000 : 80000;
                    if (!sock.Poll(pollUs, SelectMode.SelectRead))
                    {
                        if (udpActive && (assembler.HasPendingBuckets || assembler.IsAwaitingKeyframe))
                        {
                            long pollNow = Stopwatch.GetTimestamp();
                            lastRecoveryPollTicks = pollNow;
                            bool pollPli;
                            assembler.PollRecovery(pollNow, latestRttMs, nackRequests, out pollPli);
                            if (nackRequests.Count > 0) SendUdpNacks(uc, crypto, nackRequests);
                            if (pollPli) SendUdpFeedback(uc, crypto, assembler, true);
                        }
                        continue;
                    }

                    for (int rxBatch = 0; rxBatch < 64 && !ct.IsCancellationRequested && connected; rxBatch++)
                    {
                    if (rxBatch > 0 && sock.Available <= 0) break;

                    int n = sock.ReceiveFrom(buf, 0, buf.Length, SocketFlags.None, ref remoteEp);
                    if (clientStunSession.TryHandlePacket(buf, n)) continue;
                    if (n < crypto.ActiveOverheadBytes) continue;

                    long rxNow = Stopwatch.GetTimestamp();
                    IPEndPoint pktSender = BoBoNatTraversal.NormalizeRemoteEndPoint(remoteEp);
                    if (crypto.TryVerifyStatelessPunchProbe(buf, n))
                    {
                        if (!(lastStartOptions != null && lastStartOptions.StrictUdpProxyOnly) &&
                            pktSender != null && !IPAddress.IsLoopback(pktSender.Address) &&
                            BoBoNatTraversal.IsAllowedRemoteCandidateIp(pktSender.Address))
                        {
                            string dynKind = pktSender.AddressFamily == AddressFamily.InterNetworkV6
                                ? BoBoUdpCandidate.KindDirectIPv6
                                : BoBoUdpCandidate.KindDirectIPv4;
                            UdpProbeCandidate dynCand = RegisterUdpCandidate(dynKind, pktSender);
                            if (dynCand != null)
                            {
                                byte dynFlags;
                                if (ShouldSendUdpHelloProbe(udpActive, rxNow, Interlocked.Read(ref udpFallbackSuppressUntilTicks), hostSupportsQualityRouting, out dynFlags))
                                {
                                    SendUdpHelloProbe(uc, crypto, dynCand, dynFlags);
                                }
                            }
                        }
                        continue;
                    }

                    BoBoUdpPacketType ptype;
                    uint seq;
                    byte[] plain;
                    if (!crypto.TryOpen(buf, n, out ptype, out seq, out plain)) continue;

                    Interlocked.Add(ref clientMediaBytesAccum, n);
                    Interlocked.Exchange(ref lastRxTicks, rxNow);

                    if (ptype == BoBoUdpPacketType.Ping)
                    {
                        if (!(lastStartOptions != null && lastStartOptions.StrictUdpProxyOnly) &&
                            pktSender != null && !IPAddress.IsLoopback(pktSender.Address) &&
                            BoBoNatTraversal.IsAllowedRemoteCandidateIp(pktSender.Address))
                        {
                            string dynKind = pktSender.AddressFamily == AddressFamily.InterNetworkV6
                                ? BoBoUdpCandidate.KindDirectIPv6
                                : BoBoUdpCandidate.KindDirectIPv4;
                            UdpProbeCandidate dynCand = RegisterUdpCandidate(dynKind, pktSender);
                            if (dynCand != null)
                            {
                                byte dynFlags;
                                if (ShouldSendUdpHelloProbe(udpActive, rxNow, Interlocked.Read(ref udpFallbackSuppressUntilTicks), hostSupportsQualityRouting, out dynFlags))
                                {
                                    SendUdpHelloProbe(uc, crypto, dynCand, dynFlags);
                                }
                            }
                        }
                        if (plain != null && plain.Length >= 8)
                        {
                            IPEndPoint pongEp = pktSender ?? (remoteEp as IPEndPoint);
                            if (pongEp != null) SendUdpRaw(uc, crypto, BoBoUdpPacketType.Pong, plain, pongEp);
                        }
                        continue;
                    }

                    if (ptype == BoBoUdpPacketType.HelloAck)
                    {
                        if (rxNow >= Interlocked.Read(ref udpFallbackSuppressUntilTicks))
                        {
                            UdpProbeCandidate matchedCand = null;
                            if (plain != null && plain.Length >= 14 &&
                                plain[0] == 0x42 && plain[1] == 0x4F && plain[2] == 0x37 && plain[3] == 0x34)
                            {
                                uint pid = BoBoUdpCrypto.ReadUInt32LE(plain, 4);
                                udpProbeTable.TryGetValue(pid, out matchedCand);
                            }

                            if (matchedCand != null)
                            {
                                Interlocked.Exchange(ref matchedCand.LastRxTicks, rxNow);
                                if (ShouldRefreshActiveUdpSilenceTimer(udpActive, activeUdpProbeId, matchedCand.ProbeId, false))
                                {
                                    Interlocked.Exchange(ref lastUdpRxTicks, rxNow);
                                }
                                uint echoStampMs = BoBoUdpCrypto.ReadUInt32LE(plain, 10);
                                double probeRttMs = 0.0;
                                if (echoStampMs != 0u)
                                {
                                    uint diffMs = unchecked(CurrentMonotonicStampMs() - echoStampMs);
                                    if (diffMs < 8000u) probeRttMs = diffMs;
                                }
                                IPEndPoint effectiveEp = matchedCand.EndPoint;
                                if (!string.Equals(matchedCand.Kind, BoBoUdpCandidate.KindTsNet, StringComparison.OrdinalIgnoreCase) &&
                                    pktSender != null && !IPAddress.IsLoopback(pktSender.Address) &&
                                    BoBoNatTraversal.IsAllowedRemoteCandidateIp(pktSender.Address))
                                {
                                    effectiveEp = pktSender;
                                    matchedCand.EndPoint = pktSender;
                                }
                                udpPathSelector.RecordProbeAck(matchedCand.ProbeId, matchedCand.Kind, matchedCand.Rank, echoStampMs, probeRttMs, rxNow);

                                if (!udpActive)
                                {
                                    if (!udpPathSelector.IsCandidateDemoted(matchedCand.ProbeId, rxNow))
                                    {
                                        ActivateOrSwitchUdpCandidate(uc, crypto, assembler, matchedCand, effectiveEp, rxNow, hostSupportsQualityRouting);
                                    }
                                }
                                else if (!hostSupportsQualityRouting)
                                {
                                    // Legacy host fallback: avoid single-packet takeover if active path is clearly lower-RTT than challenger
                                    bool challengerClearlyWorse = latestRttMs > 0.1 && probeRttMs > 0.1 && probeRttMs > (latestRttMs + 25.0);
                                    bool shouldPromote = !challengerClearlyWorse &&
                                        (matchedCand.Rank > activeUdpPathRank ||
                                         (matchedCand.Rank == activeUdpPathRank && udpRemoteEp != null && effectiveEp.Equals(udpRemoteEp)));
                                    if (shouldPromote)
                                    {
                                        ActivateOrSwitchUdpCandidate(uc, crypto, assembler, matchedCand, effectiveEp, rxNow, false);
                                    }
                                }
                                // Quality-routing hosts never hijack on a single HelloAck; sustained comparison runs in UdpHeartbeatAndFeedbackLoopAsync.
                            }
                            else
                            {
                                bool legacyFromActive = !udpActive || IsPacketFromActiveUdpPath(activeUdpPathKind, udpRemoteEp, pktSender);
                                if (legacyFromActive && ShouldRefreshActiveUdpSilenceTimer(udpActive, activeUdpProbeId, 0, true))
                                {
                                    Interlocked.Exchange(ref lastUdpRxTicks, rxNow);
                                }
                                if (!udpActive)
                                {
                                    Interlocked.Exchange(ref udpActivatedAtTicks, rxNow);
                                    Interlocked.Exchange(ref lastUdpVideoFrameRxTicks, 0);
                                    Interlocked.Exchange(ref lastUdpVideoPliTicks, 0);
                                    assembler.ResetForRecovery(rxNow);
                                    lastRecoveryPollTicks = rxNow;
                                }
                                udpActive = true;
                            }
                        }
                        continue;
                    }

                    // Do not let straggling VideoShard / Pong packets silently re-activate UDP after TRANSPORT_FALLBACK!
                    if (!udpActive) continue;

                    IPEndPoint curActiveEp = udpRemoteEp;
                    bool fromActivePath = IsPacketFromActiveUdpPath(activeUdpPathKind, curActiveEp, pktSender);
                    if (!fromActivePath)
                    {
                        // Self-heal host/client UDP endpoint split-brain: if authenticated VideoShard arrives from another registered
                        // non-demoted candidate while current activeEp has delivered no video for >=900ms, re-align instead of blackholing.
                        if (ptype == BoBoUdpPacketType.VideoShard && pktSender != null &&
                            !(lastStartOptions != null && lastStartOptions.StrictUdpProxyOnly))
                        {
                            long refTicks = Interlocked.Read(ref lastUdpVideoFrameRxTicks);
                            if (refTicks <= 0) refTicks = Interlocked.Read(ref udpActivatedAtTicks);
                            double noVidMs = refTicks <= 0 ? 1000.0 : ((rxNow - refTicks) * 1000.0 / Stopwatch.Frequency);
                            if (noVidMs >= 900.0)
                            {
                                bool senderLoopback = IPAddress.IsLoopback(pktSender.Address);
                                UdpProbeCandidate alignCand = null;
                                foreach (UdpProbeCandidate c in udpProbeTable.Values)
                                {
                                    if (c == null || c.EndPoint == null || udpPathSelector.IsCandidateDemoted(c.ProbeId, rxNow)) continue;
                                    bool matched = senderLoopback
                                        ? string.Equals(c.Kind, BoBoUdpCandidate.KindTsNet, StringComparison.OrdinalIgnoreCase)
                                        : c.EndPoint.Equals(pktSender);
                                    if (matched)
                                    {
                                        alignCand = c;
                                        break;
                                    }
                                }
                                if (alignCand != null)
                                {
                                    IPEndPoint alignEp = senderLoopback ? alignCand.EndPoint : pktSender;
                                    udpRemoteEp = alignEp;
                                    activeUdpProbeId = alignCand.ProbeId;
                                    activeUdpPathKind = alignCand.Kind;
                                    activeUdpPathRank = alignCand.Rank;
                                    udpPathSelector.SetActivePath(alignCand.ProbeId, alignCand.Kind, alignCand.Rank, rxNow,
                                        Interlocked.Read(ref videoFramesReceived),
                                        assembler != null ? assembler.DroppedIncompleteFrames : 0);
                                    fromActivePath = true;
                                }
                            }
                        }
                        if (!fromActivePath) continue;
                    }

                    Interlocked.Exchange(ref lastUdpRxTicks, rxNow);
                    assembler.RecordReceivedUdpSeq(seq);

                    if (ptype == BoBoUdpPacketType.VideoShard)
                    {
                        readyFrames.Clear();
                        bool needPli;
                        assembler.ProcessShardBatch(plain, latestRttMs, readyFrames, out needPli);
                        bool decodeQueueNeedPli = false;
                        for (int i = 0; i < readyFrames.Count; i++)
                        {
                            Interlocked.Exchange(ref lastUdpVideoFrameRxTicks, rxNow);
                            BoBoReassembledVideoFrame doneFrame = readyFrames[i];
                            int vCodec = doneFrame.IsHevc ? BoBoCoreInterop.VideoCodecHevc : BoBoCoreInterop.VideoCodecH264;
                            activeVideoCodecId = vCodec;
                            Interlocked.Increment(ref videoFramesReceived);
                            BoBoCoreInterop.BoBoClientNativeHandle nc = nativeClient;
                            if (nc != null)
                            {
                                int pushRc = nc.PushVideoEx(doneFrame.H264Data, doneFrame.H264Data.Length, doneFrame.IsKeyframe, doneFrame.Width, doneFrame.Height, vCodec, doneFrame.TimestampMs);
                                if (pushRc == BoBoCoreInterop.PushVideoNeedKeyframe)
                                {
                                    decodeQueueNeedPli = true;
                                }
                            }
                            Action<byte[], bool, int, int> rawEv = RawVideoFrameReceived;
                            if (rawEv != null) { try { rawEv(doneFrame.H264Data, doneFrame.IsKeyframe, doneFrame.Width, doneFrame.Height); } catch { } }
                        }
                        if (decodeQueueNeedPli && ShouldEmitDecodeQueueIdrRequest())
                        {
                            needPli = true;
                            SendRequestKeyframe();
                        }
                        bool pollPli = false;
                        if (assembler.HasPendingBuckets)
                        {
                            bool isParityShard = plain != null && plain.Length > 12 && (plain[12] & BoBoUdpFec.FlagParity) != 0;
                            double sincePollMs = lastRecoveryPollTicks == 0
                                ? 100.0
                                : ((rxNow - lastRecoveryPollTicks) * 1000.0 / Stopwatch.Frequency);
                            if (isParityShard || sincePollMs >= 3.0)
                            {
                                lastRecoveryPollTicks = rxNow;
                                assembler.PollRecovery(rxNow, latestRttMs, nackRequests, out pollPli);
                                if (nackRequests.Count > 0) SendUdpNacks(uc, crypto, nackRequests);
                            }
                        }
                        if (needPli || pollPli)
                        {
                            SendUdpFeedback(uc, crypto, assembler, true);
                        }
                        continue;
                    }

                    if (ptype == BoBoUdpPacketType.AudioRed)
                    {
                        audioRedRx.ProcessPacket(plain, delegate(byte[] audioBytes, int sr, int ch, int samples, int codecId)
                        {
                            BoBoCoreInterop.BoBoClientNativeHandle nc = nativeClient;
                            if (nc != null) nc.PushAudioEx(audioBytes, audioBytes.Length, sr, ch, samples, codecId);
                        });
                        continue;
                    }

                    if (ptype == BoBoUdpPacketType.Audio || ptype == BoBoUdpPacketType.AudioAac)
                    {
                        int sr, ch, samples;
                        byte[] audioBytes;
                        if (BoBoProtocol.ParseAudioPayload(plain, out sr, out ch, out samples, out audioBytes))
                        {
                            int codecId = (ptype == BoBoUdpPacketType.AudioAac)
                                ? BoBoCoreInterop.AudioCodecAac
                                : BoBoCoreInterop.AudioCodecAdpcm;
                            BoBoCoreInterop.BoBoClientNativeHandle nc = nativeClient;
                            if (nc != null) nc.PushAudioEx(audioBytes, audioBytes.Length, sr, ch, samples, codecId);
                        }
                        continue;
                    }

                    if (ptype == BoBoUdpPacketType.Pong && plain != null && plain.Length >= 8)
                    {
                        long sentTicks = BoBoUdpCrypto.ReadInt64LE(plain, 0);
                        if (sentTicks > 0)
                        {
                            double rtt = (Stopwatch.GetTimestamp() - sentTicks) * 1000.0 / Stopwatch.Frequency;
                            if (rtt >= 0 && rtt < 10000)
                            {
                                if (prevUdpRttMs > 0.1)
                                {
                                    double delta = Math.Abs(rtt - prevUdpRttMs);
                                    latestJitterMs = latestJitterMs * 0.75 + delta * 0.25;
                                }
                                prevUdpRttMs = rtt;
                                latestRttMs = rtt;
                                RecordRttSample(rtt);
                                Action<double> rttEv = RttUpdated;
                                if (rttEv != null) { try { rttEv(rtt); } catch { } }
                            }
                        }
                        continue;
                    }

                    if (ptype == BoBoUdpPacketType.CursorShape && plain != null && plain.Length >= 5)
                    {
                        int cSeq = unchecked((int)BoBoUdpCrypto.ReadUInt32LE(plain, 0));
                        int prev = Volatile.Read(ref lastCursorSeq);
                        if (unchecked(cSeq - prev) > 0)
                        {
                            Volatile.Write(ref lastCursorSeq, cSeq);
                            ApplyRemoteCursorShape(plain, 4);
                        }
                        continue;
                    }
                    } // end rxBatch
                }
                catch
                {
                    if (ct.IsCancellationRequested || !connected) break;
                }
            }
        }

        private async Task UdpHeartbeatAndFeedbackLoopAsync(
            UdpClient uc,
            BoBoUdpCrypto crypto,
            BoBoUdpVideoAssembler assembler,
            IPEndPoint fallbackEp,
            CancellationToken ct)
        {
            byte[] legacyHello = new byte[] { 0x42, 0x4F, 0x36, 0x33 };
            // 1. Rapid initial ICE discovery (~2.0s) to activate first reachable path and gather baseline probe samples
            for (int attempt = 0; attempt < 45 && !ct.IsCancellationRequested && connected; attempt++)
            {
                if (udpActive && attempt >= 16 && !udpCandidatesUpdated) break;
                udpCandidatesUpdated = false;
                long loopNow = Stopwatch.GetTimestamp();
                bool sentAny = false;
                bool qualityMode = hostSupportsQualityRouting;
                byte initFlags;
                bool canProbe = ShouldSendUdpHelloProbe(udpActive, loopNow, Interlocked.Read(ref udpFallbackSuppressUntilTicks), qualityMode, out initFlags);
                int minRank = (!qualityMode && udpActive) ? activeUdpPathRank + 1 : 0;
                if (canProbe)
                {
                    foreach (UdpProbeCandidate cand in udpProbeTable.Values)
                    {
                        if (cand == null || cand.EndPoint == null) continue;
                        if (udpActive && cand.ProbeId == activeUdpProbeId) continue;
                        if (udpPathSelector.IsCandidateDemoted(cand.ProbeId, loopNow)) continue;
                        if (!qualityMode && cand.Rank < minRank) continue;
                        if (udpActive && qualityMode && (attempt % 4) != 0) continue;
                        SendUdpHelloProbe(uc, crypto, cand, initFlags);
                        sentAny = true;
                    }
                    if (!udpActive && !sentAny && udpProbeTable.IsEmpty && fallbackEp != null)
                    {
                        SendUdpRaw(uc, crypto, BoBoUdpPacketType.Hello, legacyHello, fallbackEp);
                    }
                }
                if (udpActive && (attempt % 4) == 0)
                {
                    IPEndPoint activeEp = udpRemoteEp ?? fallbackEp;
                    if (activeEp != null)
                    {
                        byte[] pingBuf = new byte[8];
                        BoBoUdpCrypto.WriteInt64LE(pingBuf, 0, Stopwatch.GetTimestamp());
                        SendUdpRaw(uc, crypto, BoBoUdpPacketType.Ping, pingBuf, activeEp);
                        assembler.RefreshLossWindow(Stopwatch.GetTimestamp());
                        latestPacketLossPct = assembler.LatestLossPct;
                        SendUdpFeedback(uc, crypto, assembler, false);
                    }
                }
                try { await Task.Delay(45, ct).ConfigureAwait(false); } catch { return; }
            }

            // Fast UDP-blocked detection: if zero UDP packets arrived after ~2.0s of active ICE probing while TCP is alive,
            // mark udpBlocked so telemetry & Network Intelligence can optimize TCP+TLS or migrate to a UDP-friendly relay.
            if (!udpActive && Volatile.Read(ref udpEverActivated) == 0 && connected && !ct.IsCancellationRequested)
            {
                udpBlocked = true;
                Interlocked.Increment(ref transportFallbackCount);
                ConnectionTelemetry.RecordFlightEvent("udp_blocked", "no-udp-reply-initial-2s");
                if (!hostSupportsQualityRouting || Interlocked.Read(ref videoFramesReceived) == 0)
                {
                    var fbInit = new Dictionary<string, object>();
                    fbInit["type"] = "TRANSPORT_FALLBACK";
                    SendJsonFireAndForget(fbInit);
                    SendRequestKeyframe();
                }
            }

            // 2. Steady-state 200ms RTT ping + loss/ABR feedback + quality-based path switching & degraded-UDP fallback
            int tick = 0;
            int burstRemaining = 0;
            while (!ct.IsCancellationRequested && connected)
            {
                try
                {
                    if (udpCandidatesUpdated)
                    {
                        udpCandidatesUpdated = false;
                        burstRemaining = 12;
                    }
                    if (udpActive)
                    {
                        long nowTicks = Stopwatch.GetTimestamp();
                        long rxTicks = Interlocked.Read(ref lastUdpRxTicks);
                        double silenceMs = rxTicks == 0 ? 0.0 : ((nowTicks - rxTicks) * 1000.0 / Stopwatch.Frequency);
                        bool nudgeZeroVideoPli = false;
                        bool zeroVideoFallback = ShouldTriggerUdpZeroVideoFallback(
                            true,
                            Interlocked.Read(ref udpActivatedAtTicks),
                            Interlocked.Read(ref lastUdpVideoFrameRxTicks),
                            nowTicks,
                            Stopwatch.Frequency,
                            out nudgeZeroVideoPli);
                        if (nudgeZeroVideoPli)
                        {
                            long prevPli = Interlocked.Read(ref lastUdpVideoPliTicks);
                            if (prevPli == 0 || ((nowTicks - prevPli) * 1000.0 / Stopwatch.Frequency) >= 900.0)
                            {
                                Interlocked.Exchange(ref lastUdpVideoPliTicks, nowTicks);
                                if (Interlocked.Read(ref lastUdpVideoFrameRxTicks) == 0)
                                {
                                    uint actId = activeUdpProbeId;
                                    UdpProbeCandidate activeCand;
                                    if (actId != 0 && udpProbeTable.TryGetValue(actId, out activeCand) &&
                                        activeCand != null && activeCand.EndPoint != null)
                                    {
                                        SendUdpHelloProbe(uc, crypto, activeCand, (byte)(hostSupportsQualityRouting ? 0x05 : 0x01));
                                    }
                                }
                                SendUdpFeedback(uc, crypto, assembler, true);
                                SendRequestKeyframe();
                            }
                        }
                        if (silenceMs > 3200.0 || zeroVideoFallback)
                        {
                            // UDP path dropped or blackholed large video shards while Pong kept flowing: gracefully fall back to TCP+TLS!
                            udpPathSelector.DemotePath(activeUdpProbeId, nowTicks);
                            Interlocked.Exchange(ref udpFallbackSuppressUntilTicks,
                                nowTicks + (long)(Stopwatch.Frequency * (zeroVideoFallback ? 8.0 : 2.5)));
                            udpActive = false;
                            if (silenceMs > 3200.0) udpBlocked = true;
                            Interlocked.Increment(ref transportFallbackCount);
                            ConnectionTelemetry.RecordFlightEvent("transport_fallback", zeroVideoFallback ? "udp-zero-video-fallback" : "udp-silence-3.2s");
                            activeUdpProbeId = 0;
                            activeUdpPathKind = "";
                            activeUdpPathRank = 0;
                            latestPacketLossPct = 0.0;
                            latestJitterMs = 0.0;
                            prevUdpRttMs = 0.0;
                            if (latestTlsRttMs > 0.1) latestRttMs = latestTlsRttMs;
                            tick = 1;
                            var fb = new Dictionary<string, object>();
                            fb["type"] = "TRANSPORT_FALLBACK";
                            SendJsonFireAndForget(fb);
                            SendRequestKeyframe();
                        }
                        else
                        {
                            bool pingTurn = (burstRemaining == 0) || ((tick % 4) == 0);
                            if (pingTurn)
                            {
                                IPEndPoint activeEp = udpRemoteEp ?? fallbackEp;
                                if (activeEp != null)
                                {
                                    byte[] pingBuf = new byte[8];
                                    BoBoUdpCrypto.WriteInt64LE(pingBuf, 0, Stopwatch.GetTimestamp());
                                    SendUdpRaw(uc, crypto, BoBoUdpPacketType.Ping, pingBuf, activeEp);

                                    assembler.RefreshLossWindow(nowTicks);
                                    latestPacketLossPct = assembler.LatestLossPct;
                                    SendUdpFeedback(uc, crypto, assembler, false);

                                    BoBoUdpPathDecision decision = udpPathSelector.EvaluateActivePath(
                                        latestRttMs,
                                        latestJitterMs,
                                        latestPacketLossPct,
                                        Interlocked.Read(ref videoFramesReceived),
                                        assembler.DroppedIncompleteFrames,
                                        nowTicks);

                                    if (decision.Kind == BoBoUdpPathDecisionKind.SwitchCandidate && decision.TargetProbeId != 0)
                                    {
                                        UdpProbeCandidate nextCand;
                                        if (udpProbeTable.TryGetValue(decision.TargetProbeId, out nextCand) &&
                                            nextCand != null && nextCand.EndPoint != null)
                                        {
                                            ConnectionTelemetry.RecordFlightEvent("udp_path_switch", nextCand.Kind + " (" + decision.Reason + ")");
                                            ActivateOrSwitchUdpCandidate(uc, crypto, assembler, nextCand, nextCand.EndPoint, nowTicks, hostSupportsQualityRouting);
                                        }
                                    }
                                    else if (decision.Kind == BoBoUdpPathDecisionKind.FallbackToTcp)
                                    {
                                        // Sustained jitter/loss/frame-stall while shards still trickle in: fall back to reliable TCP+TLS
                                        Interlocked.Exchange(ref udpFallbackSuppressUntilTicks,
                                            nowTicks + (long)(Stopwatch.Frequency * 8.0));
                                        udpActive = false;
                                        Interlocked.Increment(ref transportFallbackCount);
                                        ConnectionTelemetry.RecordFlightEvent("transport_fallback", decision.Reason ?? "degraded-udp");
                                        activeUdpProbeId = 0;
                                        activeUdpPathKind = "";
                                        activeUdpPathRank = 0;
                                        latestPacketLossPct = 0.0;
                                        latestJitterMs = 0.0;
                                        prevUdpRttMs = 0.0;
                                        if (latestTlsRttMs > 0.1) latestRttMs = latestTlsRttMs;
                                        tick = 1;
                                        var fb = new Dictionary<string, object>();
                                        fb["type"] = "TRANSPORT_FALLBACK";
                                        SendJsonFireAndForget(fb);
                                        SendRequestKeyframe();
                                    }
                                }
                            }

                            // Non-disruptive ProbeOnly measurement of alternate paths (both higher and lower rank) so switching compares real RTT/loss
                            if (udpActive)
                            {
                                bool activeHealthyLowRtt = latestRttMs > 0.1 && latestRttMs < 45.0 && latestPacketLossPct < 1.5 && latestJitterMs < 20.0;
                                int probeModulo = activeHealthyLowRtt ? 10 : 3; // every ~2.0s when smooth, ~600ms when elevated RTT/loss
                                if (hostSupportsQualityRouting && (burstRemaining > 0 || (tick % probeModulo) == 0))
                                {
                                    int probedCount = 0;
                                    foreach (UdpProbeCandidate cand in udpProbeTable.Values)
                                    {
                                        if (cand == null || cand.EndPoint == null || cand.ProbeId == activeUdpProbeId) continue;
                                        if (udpPathSelector.IsCandidateDemoted(cand.ProbeId, nowTicks)) continue;
                                        SendUdpHelloProbe(uc, crypto, cand, 0x02); // ProbeOnly
                                        probedCount++;
                                        if (probedCount >= 6) break;
                                    }
                                }
                                else if (!hostSupportsQualityRouting && activeUdpPathRank < 40 && (burstRemaining > 0 || (tick % 7) == 0))
                                {
                                    foreach (UdpProbeCandidate cand in udpProbeTable.Values)
                                    {
                                        if (cand != null && cand.Rank > activeUdpPathRank && cand.EndPoint != null)
                                        {
                                            SendUdpHelloProbe(uc, crypto, cand, 0x00);
                                        }
                                    }
                                }
                            }
                        }
                    }
                    else if (burstRemaining > 0 || (tick % (udpBlocked ? 25 : 10)) == 0)
                    {
                        long nowTicks = Stopwatch.GetTimestamp();
                        byte probeFlags;
                        if (ShouldSendUdpHelloProbe(false, nowTicks, Interlocked.Read(ref udpFallbackSuppressUntilTicks), hostSupportsQualityRouting, out probeFlags))
                        {
                            bool sentAny = false;
                            foreach (UdpProbeCandidate cand in udpProbeTable.Values)
                            {
                                if (cand != null && cand.EndPoint != null && !udpPathSelector.IsCandidateDemoted(cand.ProbeId, nowTicks))
                                {
                                    SendUdpHelloProbe(uc, crypto, cand, probeFlags);
                                    sentAny = true;
                                }
                            }
                            if (!sentAny && udpProbeTable.IsEmpty && fallbackEp != null)
                            {
                                SendUdpRaw(uc, crypto, BoBoUdpPacketType.Hello, legacyHello, fallbackEp);
                            }
                        }
                    }
                    tick++;
                    int delayMs = burstRemaining > 0 ? 50 : 200;
                    if (burstRemaining > 0) burstRemaining--;
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);
                }
                catch { break; }
            }
        }

        internal static bool ShouldIgnoreTcpVideoDuringUdp(bool isUdpActive, long lastUdpVideoRxTicks)
        {
            return isUdpActive && lastUdpVideoRxTicks != 0;
        }

        internal static bool IsPacketFromActiveUdpPath(string activePathKind, IPEndPoint activeEp, IPEndPoint pktSender)
        {
            bool isLocalBridgePath = string.Equals(activePathKind, BoBoUdpCandidate.KindTsNet, StringComparison.OrdinalIgnoreCase)
                && (activeEp == null || IPAddress.IsLoopback(activeEp.Address));
            return isLocalBridgePath
                ? (pktSender != null && IPAddress.IsLoopback(pktSender.Address))
                : (activeEp == null || (pktSender != null && pktSender.Equals(activeEp)));
        }

        private void SendUdpNacks(UdpClient uc, BoBoUdpCrypto crypto, List<BoBoUdpNackRequest> requests)
        {
            IPEndPoint ep = udpRemoteEp;
            if (uc == null || crypto == null || ep == null || requests == null || requests.Count == 0) return;
            byte[] payload = BoBoUdpNackCodec.Encode(requests);
            if (payload != null) SendUdpRaw(uc, crypto, BoBoUdpPacketType.Nack, payload, ep);
        }

        private void SendUdpFeedback(UdpClient uc, BoBoUdpCrypto crypto, BoBoUdpVideoAssembler assembler, bool requestPli)
        {
            IPEndPoint ep = udpRemoteEp;
            if (uc == null || crypto == null || ep == null) return;
            double loss = assembler != null ? assembler.LatestLossPct : 0.0;
            latestPacketLossPct = loss;
            int recvKbps = Math.Max(0, ClientMeasuredRecvKbps);
            byte[] fb = new byte[23];
            ushort lossX100 = (ushort)Math.Max(0, Math.Min(10000, (int)Math.Round(loss * 100.0)));
            ushort rttX10 = (ushort)Math.Max(0, Math.Min(65000, (int)Math.Round(latestRttMs * 10.0)));
            ushort jitterX10 = (ushort)Math.Max(0, Math.Min(65535, (int)Math.Round(latestJitterMs * 10.0)));
            BoBoUdpCrypto.WriteUInt16LE(fb, 0, lossX100);
            BoBoUdpCrypto.WriteUInt16LE(fb, 2, rttX10);
            BoBoUdpCrypto.WriteUInt16LE(fb, 4, jitterX10);
            BoBoUdpCrypto.WriteUInt32LE(fb, 6, assembler != null ? assembler.LastDeliveredFrameId : 0u);
            fb[10] = (byte)(requestPli ? 1 : 0);
            BoBoUdpCrypto.WriteUInt32LE(fb, 11, (uint)recvKbps);
            // v8.4 backward-compatible OWD + burst-loss tail (bytes 15..22, safely ignored by <= v8.3 hosts)
            bool hasOwd = assembler != null && assembler.HasOwdMetrics;
            short owdTrendX10 = (short)Math.Max(-32000, Math.Min(32000, (int)Math.Round((hasOwd ? assembler.LatestOwdTrendMs : 0.0) * 10.0)));
            ushort owdQueueX10 = (ushort)Math.Max(0, Math.Min(65000, (int)Math.Round((hasOwd ? assembler.LatestOwdQueueMs : 0.0) * 10.0)));
            byte maxBurst = (byte)Math.Max(0, Math.Min(255, assembler != null ? assembler.LatestMaxBurstLen : 0));
            BoBoUdpCrypto.WriteUInt16LE(fb, 15, unchecked((ushort)owdTrendX10));
            BoBoUdpCrypto.WriteUInt16LE(fb, 17, owdQueueX10);
            fb[19] = maxBurst;
            fb[20] = (byte)((hasOwd ? 1 : 0) | 2);
            fb[21] = 0;
            fb[22] = 0;
            SendUdpRaw(uc, crypto, BoBoUdpPacketType.Feedback, fb, ep);
        }

        private void SendUdpRaw(UdpClient uc, BoBoUdpCrypto crypto, BoBoUdpPacketType type, byte[] plain, IPEndPoint ep)
        {
            if (uc == null || crypto == null || ep == null) return;
            lock (udpGate)
            {
                if (udpClient != uc) return;
                // Seal inside udpGate so UDP sequence numbers match exact wire transmission order
                byte[] sealedPkt = crypto.Seal(type, plain, 0, plain != null ? plain.Length : 0);
                if (sealedPkt == null) return;
                byte[] v8Hdr = v8UdpHeader21;
                IPEndPoint v8Ep = v8UdpRelayEp;
                byte[] wire = (v8Hdr != null && v8Ep != null && BoBoSignalingClient.SameEndPoint(ep, v8Ep))
                    ? BoBoSignalingClient.PrependHeader(v8Hdr, sealedPkt, sealedPkt.Length)
                    : sealedPkt;
                try { BoBoNatTraversal.SendDualStack(uc.Client, wire, wire.Length, ep); } catch { }
            }
        }

        private void DisposeUdpLocked()
        {
            v8UdpRelayEp = null;
            v8UdpHeader21 = null;
            udpActive = false;
            udpBlocked = false;
            Interlocked.Exchange(ref udpEverActivated, 0);
            udpNackNegotiated = false;
            activeUdpPathKind = "";
            activeUdpPathRank = 0;
            activeUdpProbeId = 0;
            Interlocked.Exchange(ref udpActivatedAtTicks, 0);
            Interlocked.Exchange(ref lastUdpVideoFrameRxTicks, 0);
            Interlocked.Exchange(ref lastUdpVideoPliTicks, 0);
            hostSupportsQualityRouting = false;
            udpPathSelector.Reset();
            udpCandidatesUpdated = false;
            udpProbeTable.Clear();
            int oldBridge = Interlocked.Exchange(ref embeddedUdpBridgePort, 0);
            if (oldBridge > 0)
            {
                Task _cl = BoBoEmbeddedTailnet.Default.CloseUdpBridgeAsync(oldBridge);
            }
            hasDeferredUdpAbsMove = false;
            deferredUdpRelDx = 0;
            deferredUdpRelDy = 0;
            hasRedundantAbsMove = false;
            udpDiscreteRedundantDueTicks = 0;
            latestJitterMs = 0.0;
            prevUdpRttMs = 0.0;
            latestTlsRttMs = 0.0;
            latestPacketLossPct = 0.0;
            Interlocked.Exchange(ref lastDecodeQueueIdrReqTicks, 0);
            if (activeRouterLease != null) { try { activeRouterLease.Dispose(); } catch { } activeRouterLease = null; }
            if (preBoundUdp != null) { try { preBoundUdp.Close(); } catch { } preBoundUdp = null; }
            if (udpClient != null) { try { udpClient.Close(); } catch { } udpClient = null; }
            if (udpCrypto != null) { try { udpCrypto.Dispose(); } catch { } udpCrypto = null; }
            udpRemoteEp = null;
            udpAssembler = null;
            udpInputCodec = null;
        }

        private void ScheduleUdpMoveTailFlush(UdpClient expectedUc)
        {
            if (expectedUc == null || Interlocked.CompareExchange(ref udpMoveFlushScheduled, 1, 0) != 0) return;
            Task.Run(async delegate
            {
                try
                {
                    try { await Task.Delay(2).ConfigureAwait(false); } catch { }
                    if (!connected || !udpActive) return;

                    bool sendAbs = false;
                    BoBoInputPacket absPkt = new BoBoInputPacket();
                    int relDx = 0;
                    int relDy = 0;
                    UdpClient uc;
                    BoBoUdpCrypto cr;
                    BoBoUdpInputCodec codec;
                    IPEndPoint ep;
                    lock (udpGate)
                    {
                        if (udpClient != expectedUc) return;
                        uc = udpClient;
                        cr = udpCrypto;
                        codec = udpInputCodec;
                        ep = udpRemoteEp;
                        if (hasDeferredUdpAbsMove)
                        {
                            sendAbs = true;
                            absPkt = deferredUdpAbsMove;
                            absPkt.Flags = 0;
                            hasDeferredUdpAbsMove = false;
                        }
                        if (deferredUdpRelDx != 0 || deferredUdpRelDy != 0)
                        {
                            relDx = deferredUdpRelDx;
                            relDy = deferredUdpRelDy;
                            deferredUdpRelDx = 0;
                            deferredUdpRelDy = 0;
                        }
                    }
                    if ((sendAbs || relDx != 0 || relDy != 0) && uc != null && cr != null && codec != null && ep != null)
                    {
                        short cdx = (short)Math.Max(-32767, Math.Min(32767, relDx));
                        short cdy = (short)Math.Max(-32767, Math.Min(32767, relDy));
                        Interlocked.Exchange(ref lastUdpMoveSentTicks, Stopwatch.GetTimestamp());
                        byte[] p = codec.BuildPacket(sendAbs, absPkt, cdx != 0 || cdy != 0, cdx, cdy, null);
                        SendUdpRaw(uc, cr, BoBoUdpPacketType.Input, p, ep);
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref udpMoveFlushScheduled, 0);
                }
            });
        }

        private void ScheduleUdpDiscreteRedundantSend(UdpClient expectedUc)
        {
            if (expectedUc == null || Interlocked.CompareExchange(ref udpDiscreteRedundantScheduled, 1, 0) != 0) return;
            Task.Run(async delegate
            {
                try
                {
                    while (connected && udpActive)
                    {
                        long due;
                        lock (udpGate)
                        {
                            if (udpClient != expectedUc) return;
                            due = udpDiscreteRedundantDueTicks;
                        }
                        if (due == 0) return;

                        double remMs = (due - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency;
                        if (remMs >= 1.0)
                        {
                            int delayMs = Math.Max(1, Math.Min(15, (int)Math.Ceiling(remMs)));
                            await Task.Delay(delayMs).ConfigureAwait(false);
                            continue;
                        }

                        bool sendAbs = false;
                        BoBoInputPacket absPkt = new BoBoInputPacket();
                        UdpClient uc;
                        BoBoUdpCrypto cr;
                        BoBoUdpInputCodec codec;
                        IPEndPoint ep;
                        bool readyToSend;
                        lock (udpGate)
                        {
                            if (udpClient != expectedUc) return;
                            if (udpDiscreteRedundantDueTicks > due) continue;

                            uc = udpClient;
                            cr = udpCrypto;
                            codec = udpInputCodec;
                            ep = udpRemoteEp;
                            if (hasRedundantAbsMove)
                            {
                                sendAbs = true;
                                absPkt = redundantAbsMove;
                                hasRedundantAbsMove = false;
                            }
                            udpDiscreteRedundantDueTicks = 0;
                            readyToSend = (uc != null && cr != null && codec != null && ep != null);
                        }

                        if (readyToSend && connected && udpActive)
                        {
                            byte[] redPkt = codec.BuildPacket(sendAbs, absPkt, false, 0, 0, null);
                            SendUdpRaw(uc, cr, BoBoUdpPacketType.Input, redPkt, ep);
                        }
                        return;
                    }
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref udpDiscreteRedundantScheduled, 0);
                    long pendingDue = 0;
                    UdpClient curUc = null;
                    lock (udpGate)
                    {
                        curUc = udpClient;
                        pendingDue = udpDiscreteRedundantDueTicks;
                    }
                    if (pendingDue != 0 && curUc == expectedUc && connected && udpActive)
                    {
                        ScheduleUdpDiscreteRedundantSend(expectedUc);
                    }
                }
            });
        }

        internal static double ComputeUdpMouseMoveMinIntervalMs(double rttMs)
        {
            if (rttMs > 0.1 && rttMs < 10.0) return 1.5; // ~667Hz on LAN for 144-240Hz esports pointer precision
            if (rttMs > 0.1 && rttMs < 35.0) return 2.0; // 500Hz on fast fiber/WAN
            return 3.2; // ~312Hz on wider WAN
        }

        internal static bool ShouldUseUdpForDiscreteInput(bool isUdpActive, long lastRxTicks, long nowTicks, long tickFrequency)
        {
            if (!isUdpActive) return false;
            if (lastRxTicks == 0 || tickFrequency <= 0) return true;
            double silenceMs = (nowTicks - lastRxTicks) * 1000.0 / tickFrequency;
            return silenceMs < 900.0;
        }

        internal void SendInputPacket(BoBoInputPacket pkt)
        {
            if (!connected || ssl == null) return;

            bool isMovePkt = (pkt.Kind == 1 || pkt.Kind == 2);
            // Zero-HoL encrypted UDP fast-path for mouse & keyboard input; fall back to TCP for discrete clicks/keys if UDP is silent >= 900ms!
            if (udpActive && (isMovePkt || ShouldUseUdpForDiscreteInput(true, Interlocked.Read(ref lastUdpRxTicks), Stopwatch.GetTimestamp(), Stopwatch.Frequency)))
            {
                UdpClient uc;
                BoBoUdpCrypto cr;
                BoBoUdpInputCodec codec;
                IPEndPoint ep;
                lock (udpGate)
                {
                    uc = udpClient;
                    cr = udpCrypto;
                    codec = udpInputCodec;
                    ep = udpRemoteEp;
                }
                if (uc != null && cr != null && codec != null && ep != null)
                {
                    double moveMinMs = ComputeUdpMouseMoveMinIntervalMs(latestRttMs);
                    if (pkt.Kind == 1)
                    {
                        bool preClickStage = (pkt.Flags & 1) != 0;
                        long now = Stopwatch.GetTimestamp();
                        long prev = Interlocked.Read(ref lastUdpMoveSentTicks);
                        if (preClickStage || (prev != 0 && ((now - prev) * 1000.0 / Stopwatch.Frequency) < moveMinMs))
                        {
                            lock (udpGate)
                            {
                                hasRedundantAbsMove = false;
                                hasDeferredUdpAbsMove = true;
                                deferredUdpAbsMove = pkt;
                            }
                            ScheduleUdpMoveTailFlush(uc);
                            return;
                        }
                        lock (udpGate) { hasRedundantAbsMove = false; hasDeferredUdpAbsMove = false; }
                        Interlocked.Exchange(ref lastUdpMoveSentTicks, now);
                        byte[] p = codec.BuildPacket(true, pkt, false, 0, 0, null);
                        SendUdpRaw(uc, cr, BoBoUdpPacketType.Input, p, ep);
                        return;
                    }
                    if (pkt.Kind == 2)
                    {
                        if (pkt.A == 0 && pkt.B == 0) return;
                        long now = Stopwatch.GetTimestamp();
                        long prev = Interlocked.Read(ref lastUdpMoveSentTicks);
                        if (prev != 0 && ((now - prev) * 1000.0 / Stopwatch.Frequency) < moveMinMs)
                        {
                            lock (udpGate)
                            {
                                hasRedundantAbsMove = false;
                                deferredUdpRelDx += pkt.A;
                                deferredUdpRelDy += pkt.B;
                            }
                            ScheduleUdpMoveTailFlush(uc);
                            return;
                        }
                        int totDx, totDy;
                        lock (udpGate)
                        {
                            hasRedundantAbsMove = false;
                            totDx = deferredUdpRelDx + pkt.A;
                            totDy = deferredUdpRelDy + pkt.B;
                            deferredUdpRelDx = 0;
                            deferredUdpRelDy = 0;
                        }
                        short cdx = (short)Math.Max(-32767, Math.Min(32767, totDx));
                        short cdy = (short)Math.Max(-32767, Math.Min(32767, totDy));
                        Interlocked.Exchange(ref lastUdpMoveSentTicks, now);
                        byte[] p = codec.BuildPacket(false, new BoBoInputPacket(), true, cdx, cdy, null);
                        SendUdpRaw(uc, cr, BoBoUdpPacketType.Input, p, ep);
                        return;
                    }
                    // Discrete input (clicks, keys, wheel, touch, releaseAll): flush any deferred move atomically
                    // in the exact same UDP packet so clicks NEVER land off-target!
                    bool flushAbs = false;
                    BoBoInputPacket absToFlush = new BoBoInputPacket();
                    int flushRelDx = 0, flushRelDy = 0;
                    lock (udpGate)
                    {
                        if (hasDeferredUdpAbsMove)
                        {
                            flushAbs = true;
                            absToFlush = deferredUdpAbsMove;
                            hasDeferredUdpAbsMove = false;
                        }
                        if (deferredUdpRelDx != 0 || deferredUdpRelDy != 0)
                        {
                            flushRelDx = deferredUdpRelDx;
                            flushRelDy = deferredUdpRelDy;
                            deferredUdpRelDx = 0;
                            deferredUdpRelDy = 0;
                        }
                    }
                    short fdx = (short)Math.Max(-32767, Math.Min(32767, flushRelDx));
                    short fdy = (short)Math.Max(-32767, Math.Min(32767, flushRelDy));
                    byte[] discPkt = codec.BuildPacket(flushAbs, absToFlush, fdx != 0 || fdy != 0, fdx, fdy, pkt);
                    SendUdpRaw(uc, cr, BoBoUdpPacketType.Input, discPkt, ep);
                    bool mustRedundantlyFlush = (pkt.Kind == 3 || pkt.Kind == 5 || pkt.Kind == 6);
                    if (mustRedundantlyFlush || latestPacketLossPct >= 0.3 || latestRttMs >= 25.0)
                    {
                        // Spaced 10ms redundant copy for burst loss on Wi-Fi / WAN links:
                        // carries seq-deduplicated discrete events and only replays abs if no newer move intervened.
                        long dueTicks = Stopwatch.GetTimestamp() + (Stopwatch.Frequency * 10L / 1000L);
                        lock (udpGate)
                        {
                            if (flushAbs)
                            {
                                hasRedundantAbsMove = true;
                                redundantAbsMove = absToFlush;
                            }
                            else
                            {
                                hasRedundantAbsMove = false;
                            }
                            if (dueTicks > udpDiscreteRedundantDueTicks)
                                udpDiscreteRedundantDueTicks = dueTicks;
                        }
                        ScheduleUdpDiscreteRedundantSend(uc);
                    }
                    return;
                }
            }

            // TCP fallback: Coalesce high-frequency mouse moves while an earlier TLS write is in flight so 1000Hz mice
            // never accumulate multi-second lag over WAN/Tailscale, while preserving strict ordering before
            // clicks, keys, wheel events, or control commands.
            if (pkt.Kind == 1)
            {
                bool startLoop = false;
                lock (sendLoopGate)
                {
                    if (ssl == null) return;
                    if (pendingMoveKind == 2)
                    {
                        FlushPendingMoveLocked();
                    }
                    pendingMoveKind = 1;
                    pendingMoveAbs = pkt;
                    if (!sendLoopRunning)
                    {
                        sendLoopRunning = true;
                        startLoop = true;
                    }
                }
                if (startLoop)
                {
                    Task.Run(delegate { return DrainSendQueueAsync(); });
                }
                return;
            }
            if (pkt.Kind == 2)
            {
                if (pkt.A == 0 && pkt.B == 0) return;
                bool startLoop = false;
                lock (sendLoopGate)
                {
                    if (ssl == null) return;
                    if (pendingMoveKind == 1)
                    {
                        FlushPendingMoveLocked();
                    }
                    if (pendingMoveKind == 2)
                    {
                        pendingMoveDx += pkt.A;
                        pendingMoveDy += pkt.B;
                    }
                    else
                    {
                        pendingMoveKind = 2;
                        pendingMoveDx = pkt.A;
                        pendingMoveDy = pkt.B;
                    }
                    if (!sendLoopRunning)
                    {
                        sendLoopRunning = true;
                        startLoop = true;
                    }
                }
                if (startLoop)
                {
                    Task.Run(delegate { return DrainSendQueueAsync(); });
                }
                return;
            }
            byte[] payload = BoBoProtocol.BuildInputPayload(pkt);
            SendFrameFireAndForget(BoBoPacketType.InputEvent, 0, payload);
        }

        internal void SendTouch(int pointerId, int action, ushort nx, ushort ny)
        {
            SendInputPacket(BoBoProtocol.BuildTouchInput(pointerId, action, nx, ny));
        }

        internal void SendMobileNav(int navAction)
        {
            SendInputPacket(BoBoProtocol.BuildMobileNavInput(navAction));
        }

        internal void SendReconfigure(
            int monitorIndex,
            int width,
            int height,
            int fps,
            int bitrateKbps,
            bool autoBitrate = true,
            bool? preferHevc = null,
            bool preserveNativeResolution = false,
            int requestId = 0,
            bool preserveTierResolution = false,
            bool? superDisplayOverride = null,
            bool? chroma444 = null)
        {
            activeBitrateKbps = bitrateKbps;
            var cmd = new Dictionary<string, object>();
            cmd["type"] = "RECONFIGURE";
            if (requestId > 0) cmd["requestId"] = requestId;
            cmd["monitorIndex"] = monitorIndex;
            cmd["width"] = width;
            cmd["height"] = height;
            cmd["fps"] = fps;
            cmd["bitrateKbps"] = bitrateKbps;
            cmd["autoBitrate"] = autoBitrate;
            cmd["preserveNativeResolution"] = preserveNativeResolution;
            cmd["preserveTierResolution"] = preserveTierResolution;
            if (superDisplayOverride.HasValue) cmd["superDisplay"] = superDisplayOverride.Value;
            if (preferHevc.HasValue)
            {
                cmd["preferHevc"] = preferHevc.Value && BoBoCoreInterop.IsHevcDecodeSupported();
            }
            if (chroma444.HasValue)
            {
                cmd["chroma444"] = chroma444.Value;
            }
            SendJsonFireAndForget(cmd);
        }

        private void ApplyRemoteCursorShape(byte[] payload, int offset)
        {
            BoBoCoreInterop.BoBoClientNativeHandle nc = nativeClient;
            if (nc == null || payload == null || offset >= payload.Length) return;
            bool hasSize = payload.Length - offset >= 3;
            nc.SetRemoteCursorInfo(payload[offset], hasSize ? payload[offset + 1] : 0, hasSize ? payload[offset + 2] : 0);
        }

        internal void SendSetCursorMode(bool hostComposite)
        {
            var cmd = new Dictionary<string, object>();
            cmd["type"] = "SET_CURSOR_MODE";
            cmd["composite"] = hostComposite;
            SendJsonFireAndForget(cmd);
        }

        private bool ShouldEmitDecodeQueueIdrRequest()
        {
            long now = Stopwatch.GetTimestamp();
            long prev = Interlocked.Read(ref lastDecodeQueueIdrReqTicks);
            long minInterval = Stopwatch.Frequency / 4; // 250ms guard to avoid IDR floods
            if (prev != 0 && (now - prev) < minInterval) return false;
            if (Interlocked.CompareExchange(ref lastDecodeQueueIdrReqTicks, now, prev) != prev) return false;
            Interlocked.Increment(ref decodeQueueIdrRequests);
            return true;
        }

        internal void SendRequestKeyframe()
        {
            var cmd = new Dictionary<string, object>();
            cmd["type"] = "REQUEST_KEYFRAME";
            SendJsonFireAndForget(cmd);
        }

        internal bool ForceFallbackToTcpForStall()
        {
            if (!connected || !udpActive) return false;
            long nowTicks = Stopwatch.GetTimestamp();
            uint prevId = activeUdpProbeId;
            if (prevId != 0) udpPathSelector.DemotePath(prevId, nowTicks);
            Interlocked.Exchange(ref udpFallbackSuppressUntilTicks,
                nowTicks + (long)(Stopwatch.Frequency * 15.0));
            udpActive = false;
            Interlocked.Increment(ref transportFallbackCount);
            ConnectionTelemetry.RecordFlightEvent("transport_fallback", "stall-forced-tcp-fallback");
            activeUdpProbeId = 0;
            activeUdpPathKind = "";
            activeUdpPathRank = 0;
            latestPacketLossPct = 0.0;
            latestJitterMs = 0.0;
            prevUdpRttMs = 0.0;
            if (latestTlsRttMs > 0.1) latestRttMs = latestTlsRttMs;
            var fb = new Dictionary<string, object>();
            fb["type"] = "TRANSPORT_FALLBACK";
            SendJsonFireAndForget(fb);
            SendRequestKeyframe();
            return true;
        }

        internal int SendSetMuteHost(bool mute)
        {
            int reqId = Interlocked.Increment(ref nextControlRequestId);
            var cmd = new Dictionary<string, object>();
            cmd["type"] = "SET_MUTE_HOST";
            cmd["mute"] = mute;
            cmd["requestId"] = reqId;
            SendJsonFireAndForget(cmd);
            return reqId;
        }

        internal int SendSetClipboardSync(bool enabled)
        {
            int reqId = Interlocked.Increment(ref nextControlRequestId);
            var cmd = new Dictionary<string, object>();
            cmd["type"] = "SET_CLIPBOARD_SYNC";
            cmd["enabled"] = enabled;
            cmd["requestId"] = reqId;
            SendJsonFireAndForget(cmd);
            return reqId;
        }

        internal int SendSetPrivacy(bool enable)
        {
            int reqId = Interlocked.Increment(ref nextControlRequestId);
            var cmd = new Dictionary<string, object>();
            cmd["type"] = "SET_PRIVACY";
            cmd["enable"] = enable;
            cmd["requestId"] = reqId;
            SendJsonFireAndForget(cmd);
            return reqId;
        }

        internal void SendSetSuperDisplay(bool enable, int clientWidth, int clientHeight, bool fullscreen = false, int requestId = 0, bool? preserveNative = null, bool? preserveTier = null)
        {
            var cmd = new Dictionary<string, object>();
            cmd["type"] = "SET_SUPER_DISPLAY";
            cmd["enable"] = enable;
            cmd["clientWidth"] = clientWidth;
            cmd["clientHeight"] = clientHeight;
            if (SupportsSuperDisplayViewport)
            {
                cmd["fullscreen"] = fullscreen;
                cmd["displayRequestId"] = requestId;
                if (preserveNative.HasValue) cmd["preserveNativeResolution"] = preserveNative.Value;
                if (preserveTier.HasValue) cmd["preserveTierResolution"] = preserveTier.Value;
            }
            SendJsonFireAndForget(cmd);
        }

        internal int SendSetDisplayScale(int monitorIndex, int scalePercent)
        {
            int reqId = Interlocked.Increment(ref nextControlRequestId);
            var cmd = new Dictionary<string, object>();
            cmd["type"] = "SET_DISPLAY_SCALE";
            cmd["monitorIndex"] = monitorIndex;
            cmd["scalePercent"] = scalePercent;
            cmd["requestId"] = reqId;
            SendJsonFireAndForget(cmd);
            return reqId;
        }

        internal void SendLockWorkstation()
        {
            var cmd = new Dictionary<string, object>();
            cmd["type"] = "LOCK_WORKSTATION";
            SendJsonFireAndForget(cmd);
        }

        internal void SendDisconnectLockPreference(bool lockOnDisconnect)
        {
            SendDisconnectPolicy(lockOnDisconnect, lastRestoreHostAudio);
        }

        internal int SendDisconnectPolicy(bool lockOnDisconnect, bool restoreHostAudio)
        {
            int reqId = Interlocked.Increment(ref nextControlRequestId);
            lastRestoreHostAudio = restoreHostAudio;
            var cmd = new Dictionary<string, object>();
            cmd["type"] = "SET_DISCONNECT_POLICY";
            cmd["lockOnDisconnect"] = lockOnDisconnect;
            cmd["restoreHostAudio"] = restoreHostAudio;
            cmd["requestId"] = reqId;
            SendJsonFireAndForget(cmd);
            return reqId;
        }

        internal void SendSyncLockKeys(int lockMask)
        {
            if (!connected) return;
            var cmd = new Dictionary<string, object>();
            cmd["type"] = "SYNC_LOCK_KEYS";
            cmd["mask"] = lockMask & 7;
            SendJsonFireAndForget(cmd);
        }

        internal void SendClipboardText(string text, bool injectUnicode = true, bool manual = false)
        {
            if (string.IsNullOrEmpty(text) || text.Length > BoBoClipboardSyncHelper.MaxClipboardTextChars) return;
            var cmd = new Dictionary<string, object>();
            cmd["type"] = "CLIPBOARD_TEXT";
            cmd["text"] = text;
            cmd["injectUnicode"] = injectUnicode;
            if (manual) cmd["manual"] = true;
            SendJsonFireAndForget(cmd);
        }

        internal void SendClipboardImage(byte[] pngBytes, bool manual = false)
        {
            if (pngBytes == null || pngBytes.Length < 8 || pngBytes.Length > BoBoClipboardSyncHelper.MaxClipboardPngBytes) return;
            var cmd = new Dictionary<string, object>();
            cmd["type"] = "CLIPBOARD_IMAGE";
            cmd["pngBase64"] = Convert.ToBase64String(pngBytes);
            if (manual) cmd["manual"] = true;
            SendJsonFireAndForget(cmd);
        }

        internal void SendKeyCombo(int[] vks)
        {
            if (vks == null || vks.Length == 0 || !connected) return;
            for (int i = 0; i < vks.Length; i++)
            {
                byte f = (byte)(1 | (IsExtendedVirtualKey(vks[i]) ? 2 : 0));
                SendInputPacket(new BoBoInputPacket { Kind = 5, Flags = f, A = (short)vks[i], B = 0 });
            }
            for (int i = vks.Length - 1; i >= 0; i--)
            {
                byte f = (byte)(IsExtendedVirtualKey(vks[i]) ? 2 : 0);
                SendInputPacket(new BoBoInputPacket { Kind = 5, Flags = f, A = (short)vks[i], B = 0 });
            }
        }

        internal static bool IsExtendedVirtualKey(int vk)
        {
            int code = vk & 0xFF;
            if (code >= 0x21 && code <= 0x28) return true; // PageUp..Down
            return code == 0x5B || code == 0x5C || code == 0x5D // LWin, RWin, Apps
                || code == 0x2C // PrintScreen
                || code == 0x2D || code == 0x2E // Insert, Delete
                || code == 0xA3 || code == 0xA5 // RControl, RMenu
                || code == 0x90 || code == 0x6F; // NumLock, Divide
        }

        internal void SendSas()
        {
            if (!connected) return;
            var cmd = new Dictionary<string, object>();
            cmd["type"] = "SEND_SAS";
            SendJsonFireAndForget(cmd);
        }

        private void SendJsonFireAndForget(Dictionary<string, object> obj)
        {
            if (!connected || ssl == null) return;
            EnqueueSend(BoBoPacketType.ControlJson, 0, SerializeJsonPayload(obj), null);
        }

        private void SendFrameFireAndForget(BoBoPacketType type, uint flags, byte[] payload)
        {
            if (!connected || ssl == null) return;
            EnqueueSend(type, flags, payload ?? new byte[0], null);
        }

        private Task SendJsonInternalAsync(Dictionary<string, object> obj, CancellationToken ct)
        {
            if (ssl == null) return Task.FromResult(true);
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationTokenRegistration reg = default(CancellationTokenRegistration);
            if (ct.CanBeCanceled)
            {
                reg = ct.Register(delegate { tcs.TrySetCanceled(); });
            }
            EnqueueSend(BoBoPacketType.ControlJson, 0, SerializeJsonPayload(obj), tcs, reg);
            return tcs.Task;
        }

        private static byte[] SerializeJsonPayload(Dictionary<string, object> obj)
        {
            var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
            ser.MaxJsonLength = BoBoProtocol.MaxControlPayloadBytes;
            return Encoding.UTF8.GetBytes(ser.Serialize(obj));
        }

        private void FlushPendingMoveLocked()
        {
            while (pendingMoveKind != 0)
            {
                PendingSend moveItem = TakePendingMoveLocked();
                if (moveItem != null)
                {
                    sendQueue.Enqueue(moveItem);
                }
            }
        }

        private PendingSend TakePendingMoveLocked()
        {
            if (pendingMoveKind == 1)
            {
                BoBoInputPacket absPkt = pendingMoveAbs;
                pendingMoveKind = 0;
                return new PendingSend
                {
                    Type = BoBoPacketType.InputEvent,
                    Flags = 0,
                    Payload = BoBoProtocol.BuildInputPayload(absPkt),
                    Completion = null
                };
            }
            if (pendingMoveKind == 2)
            {
                int dx = pendingMoveDx;
                int dy = pendingMoveDy;
                if (dx == 0 && dy == 0)
                {
                    pendingMoveKind = 0;
                    return null;
                }
                int emitX = dx > 32767 ? 32767 : (dx < -32767 ? -32767 : dx);
                int emitY = dy > 32767 ? 32767 : (dy < -32767 ? -32767 : dy);
                pendingMoveDx -= emitX;
                pendingMoveDy -= emitY;
                if (pendingMoveDx == 0 && pendingMoveDy == 0)
                {
                    pendingMoveKind = 0;
                }
                var relPkt = new BoBoInputPacket { Kind = 2, Flags = 0, A = (short)emitX, B = (short)emitY };
                return new PendingSend
                {
                    Type = BoBoPacketType.InputEvent,
                    Flags = 0,
                    Payload = BoBoProtocol.BuildInputPayload(relPkt),
                    Completion = null
                };
            }
            return null;
        }

        private void EnqueueSend(
            BoBoPacketType type,
            uint flags,
            byte[] payload,
            TaskCompletionSource<bool> tcs,
            CancellationTokenRegistration cancelReg = default(CancellationTokenRegistration),
            bool bypassCancellation = false)
        {
            bool rejected = false;
            bool startLoop = false;
            lock (sendLoopGate)
            {
                if (ssl == null)
                {
                    rejected = true;
                }
                else
                {
                    FlushPendingMoveLocked();
                    sendQueue.Enqueue(new PendingSend
                    {
                        Type = type,
                        Flags = flags,
                        Payload = payload ?? new byte[0],
                        Completion = tcs,
                        CancelReg = cancelReg,
                        BypassCancellation = bypassCancellation
                    });
                    if (!sendLoopRunning)
                    {
                        sendLoopRunning = true;
                        startLoop = true;
                    }
                }
            }
            if (rejected)
            {
                try { cancelReg.Dispose(); } catch { }
                if (tcs != null) tcs.TrySetResult(false);
                return;
            }
            if (startLoop)
            {
                Task.Run(delegate { return DrainSendQueueAsync(); });
            }
        }

        private async Task DrainSendQueueAsync()
        {
            bool cleanExit = false;
            try
            {
                while (true)
                {
                    PendingSend item = null;
                    lock (sendLoopGate)
                    {
                        if (!sendQueue.TryDequeue(out item))
                        {
                            while (item == null && pendingMoveKind != 0)
                            {
                                item = TakePendingMoveLocked();
                            }
                            if (item == null)
                            {
                                sendLoopRunning = false;
                                cleanExit = true;
                                return;
                            }
                        }
                    }

                    SslStream s = ssl;
                    CancellationTokenSource curCts = cts;
                    CancellationToken ct = CancellationToken.None;
                    if (!item.BypassCancellation && curCts != null)
                    {
                        try { ct = curCts.Token; }
                        catch (ObjectDisposedException) { ct = new CancellationToken(true); }
                    }
                    if (s == null || (!item.BypassCancellation && ct.IsCancellationRequested))
                    {
                        try { item.CancelReg.Dispose(); } catch { }
                        if (item.Completion != null) item.Completion.TrySetResult(false);
                        continue;
                    }

                    try
                    {
                        await BoBoProtocol.WriteFrameAsync(s, item.Type, item.Flags, item.Payload, 0, item.Payload.Length, ct).ConfigureAwait(false);
                        if (item.Completion != null) item.Completion.TrySetResult(true);
                    }
                    catch (Exception ex)
                    {
                        if (item.Completion != null) item.Completion.TrySetException(ex);
                        if (!item.BypassCancellation && !ct.IsCancellationRequested && connected)
                        {
                            if (string.IsNullOrEmpty(forcedDisconnectReason))
                            {
                                forcedDisconnectReason = "控制通道写入中断：" + ex.Message;
                            }
                            try { if (tcp != null) tcp.Close(); } catch { }
                            break;
                        }
                    }
                    finally
                    {
                        try { item.CancelReg.Dispose(); } catch { }
                    }
                }
            }
            finally
            {
                if (!cleanExit)
                {
                    lock (sendLoopGate) { sendLoopRunning = false; }
                }
            }
        }

        private void DrainPendingSendQueueOnClose()
        {
            lock (sendLoopGate)
            {
                pendingMoveKind = 0;
                pendingMoveDx = 0;
                pendingMoveDy = 0;
            }
            PendingSend dropped;
            while (sendQueue.TryDequeue(out dropped))
            {
                try { dropped.CancelReg.Dispose(); } catch { }
                if (dropped.Completion != null) dropped.Completion.TrySetResult(false);
            }
        }

        private static void ConfigureTcpKeepAlive(TcpClient client)
        {
            if (client == null || client.Client == null) return;
            try
            {
                byte[] ka = new byte[12];
                BitConverter.GetBytes(1u).CopyTo(ka, 0);
                BitConverter.GetBytes(5000u).CopyTo(ka, 4);
                BitConverter.GetBytes(1000u).CopyTo(ka, 8);
                client.Client.IOControl(IOControlCode.KeepAliveValues, ka, null);
            }
            catch { }
        }

        internal void Disconnect()
        {
            Disconnect(false, true);
        }

        internal void Disconnect(bool lockOnDisconnect, bool restoreHostAudio, bool reconnecting = false)
        {
            bool wasConnected = connected;
            bool shouldSendDisconnect = (wasConnected || sessionEstablished) && Interlocked.Exchange(ref disconnectSent, 1) == 0;
            connected = false;
            sessionEstablished = false;
            routedViaEmbeddedTailnet = false;
            HostCursorComposited = false;
            Interlocked.Exchange(ref lastDecodeQueueIdrReqTicks, 0);
            try
            {
                if (shouldSendDisconnect && ssl != null)
                {
                    var disc = new Dictionary<string, object>();
                    disc["type"] = "DISCONNECT";
                    disc["lockOnDisconnect"] = reconnecting ? false : lockOnDisconnect;
                    disc["restoreHostAudio"] = restoreHostAudio;
                    if (reconnecting) disc["reconnecting"] = true;
                    var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    EnqueueSend(BoBoPacketType.ControlJson, 0, SerializeJsonPayload(disc), tcs, default(CancellationTokenRegistration), true);
                    try { tcs.Task.Wait(300); } catch { }
                    try { if (tcp != null && tcp.Client != null && tcp.Client.Connected) tcp.Client.Shutdown(SocketShutdown.Send); } catch { }
                    try { Thread.Sleep(25); } catch { }
                }
            }
            catch { }
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
                cts = null;
            }
            DrainPendingSendQueueOnClose();
            lock (udpGate)
            {
                DisposeUdpLocked();
            }
            if (ssl != null)
            {
                try { ssl.Dispose(); } catch { }
                ssl = null;
            }
            if (tcp != null)
            {
                try { tcp.Close(); } catch { }
                tcp = null;
            }
            nativeClient = null;
        }

        public void Dispose()
        {
            Disconnect();
        }

        private static Task SendHelloAsync(SslStream sslStream, BoBoIdentityStore id, CancellationToken ct)
        {
            var hello = new Dictionary<string, object>();
            hello["type"] = "HELLO";
            hello["protocol"] = BoBoProtocol.ProtocolMagic;
            hello["protocolVersion"] = BoBoProtocol.ProtocolVersion;
            hello["platform"] = BoBoProtocol.PlatformWindows;
            hello["nodeId"] = id.NodeId;
            hello["deviceCode"] = id.DeviceCode;
            hello["deviceName"] = id.DeviceName;
            hello["certThumbprint"] = id.CertThumbprint;
            hello["clientCertDer"] = id.CertDerBase64;
            hello["version"] = AppUpdater.CurrentVersion;
            return BoBoProtocol.WriteJsonAsync(sslStream, hello, ct);
        }

        private static async Task<bool> ConnectWithCancelAsync(
            TcpClient client,
            string host,
            int port,
            CancellationToken ct,
            string v8RelayBaseUrl = null,
            string v8TargetDeviceCode = null,
            string controllerNodeId = null,
            Action<BoBoV8PairTicket> onV8Ticket = null)
        {
            BoBoHostServer.DisableSocketInheritance(client.Client);
            if (!string.IsNullOrWhiteSpace(v8RelayBaseUrl) && !string.IsNullOrWhiteSpace(v8TargetDeviceCode))
            {
                string ctrlId = !string.IsNullOrWhiteSpace(controllerNodeId)
                    ? controllerNodeId
                    : BoBoIdentityStore.Default.NodeId;
                var ctrlEps = new List<string>();
                try
                {
                    List<string> v6 = BoBoNatTraversal.GetLocalGlobalIpv6Addresses();
                    for (int i = 0; i < v6.Count && ctrlEps.Count < 4; i++)
                        ctrlEps.Add(Engines.FormatHostPort(v6[i], BoBoProtocol.DefaultUdpPort));
                    List<string> lan = BoBoProtocol.GetLocalLanIpv4Addresses();
                    for (int i = 0; i < lan.Count && ctrlEps.Count < 6; i++)
                        ctrlEps.Add(Engines.FormatHostPort(lan[i], BoBoProtocol.DefaultUdpPort));
                }
                catch { }
                BoBoV8PairTicket ticket = await BoBoSignalingClient.RequestPairSessionAsync(
                    v8RelayBaseUrl, v8TargetDeviceCode, ctrlId, ctrlEps, ct).ConfigureAwait(false);
                if (!ticket.Ok || string.IsNullOrEmpty(ticket.SessionToken))
                {
                    throw new IOException(string.IsNullOrEmpty(ticket.Error) ? "V8 中转房间配对失败。" : ticket.Error);
                }
                int roomPort = ticket.RelayTcpPort > 0 ? ticket.RelayTcpPort : port;
                await BoBoSignalingClient.ConnectTcpRoomOnClientAsync(client, host, roomPort, ticket.SessionToken, false, ct).ConfigureAwait(false);
                BoBoHostServer.DisableSocketInheritance(client.Client);
                if (onV8Ticket != null) { try { onV8Ticket(ticket); } catch { } }
                return false;
            }
            await BoBoEmbeddedTailnet.Default.EnsureReadyForTailnetHostAsync(host, 3500, ct).ConfigureAwait(false);
            if (BoBoEmbeddedTailnet.Default.ShouldRouteHost(host))
            {
                await BoBoEmbeddedTailnet.Default.ConnectTargetOverSocks5Async(client, host, port, ct).ConfigureAwait(false);
                BoBoHostServer.DisableSocketInheritance(client.Client);
                return true;
            }
            Task connectTask = client.ConnectAsync(host, port);
            using (ct.Register(delegate { try { client.Close(); } catch { } }))
            {
                await connectTask.ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            BoBoHostServer.DisableSocketInheritance(client.Client);
            return false;
        }

        private static string ComputeFileSha256(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] hash = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(64);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
