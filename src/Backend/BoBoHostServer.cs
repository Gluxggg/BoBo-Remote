using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace DualRemote
{
    /// <summary>
    /// BoBo V6 全内置被控端服务（仅随 BoBo远程.exe 进程内运行）：
    /// - 绑定专属端口 49810（TLS 1.2），绝不复用外部 Sunshine/Moonlight/RustDesk；
    /// - 关闭 BoBo远程.exe 立即停服断口，物理杜绝软件未开仍被外部内核连控的漏洞；
    /// - 本机 4 位临时配对码全内存零毫秒生成，台式机/笔记本 100% 即点即出；
    /// - 严格双向鉴权：必须双方均打开 BoBo远程 且完成 BoBo 自身配对授权后方可建流；
    /// - 建流前同步触发防窥回调（&lt;5ms），并原生承载实时切屏、改码率/帧率、被控静音、锁屏、剪贴板与文件接收。
    /// </summary>
    internal sealed class BoBoHostServer : IDisposable
    {
        private readonly BoBoIdentityStore identity;
        private readonly int requestedPort;
        private readonly bool enableUdpDiscovery;
        private readonly object stateGate = new object();
        private readonly object pairGate = new object();
        private readonly object admissionGate = new object();
        private readonly Dictionary<string, int> preAuthByIp = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private int activeTotalConnectionCount;
        private int activePreAuthConnectionCount;
        private readonly object monitorCacheGate = new object();
        private List<BoBoMonitorDescriptor> cachedPreAuthMonitors;
        private long cachedPreAuthMonitorsTicks;
        internal bool AllowPortFallback = true;
        internal int MaxConcurrentConnections = 32;
        internal int MaxConcurrentPreAuthConnections = 24;
        internal int MaxPreAuthConnectionsPerIp = 12;
        internal int PreAuthTotalTimeoutMs = 20000;
        internal string ReceiveDirectoryOverride;
        private volatile bool lastSessionEndedUnexpectedly;
        internal bool LastSessionEndedUnexpectedly { get { return lastSessionEndedUnexpectedly; } }

        private const uint HandleFlagInherit = 0x00000001u;
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetHandleInformation(IntPtr hObject, uint dwMask, uint dwFlags);

        internal static void DisableSocketInheritance(Socket socket)
        {
            if (socket == null) return;
            try
            {
                IntPtr h = socket.Handle;
                if (h != IntPtr.Zero) SetHandleInformation(h, HandleFlagInherit, 0);
            }
            catch { }
        }

        private TcpListener listener;
        private UdpClient discoveryUdp;
        private UdpClient mediaUdp;
        private int boundUdpPort;
        private int actualUdpSendBufBytes;
        private int actualUdpRecvBufBytes;
        private CancellationTokenSource cts;
        private bool running;
        private int boundPort;
        private volatile bool allowIncomingControl = true;
        private volatile bool backgroundIncomingBlocked = false;
        private volatile bool allowRemoteFileRead = true;
        private volatile bool allowRemoteFileWrite = true;
        private volatile bool allowFullDriveBrowse = false;
        private volatile bool activeStreamRunning;
        private readonly object sharedRootsGate = new object();
        private List<string> customSharedRoots;
        private readonly ConcurrentDictionary<CancellationTokenSource, string> activeFileReadOps =
            new ConcurrentDictionary<CancellationTokenSource, string>();
        private readonly ConcurrentDictionary<CancellationTokenSource, byte> activeFileWriteOps =
            new ConcurrentDictionary<CancellationTokenSource, byte>();

        private const uint FileAccessReadAttributes = 0x80u;
        private const uint FileShareAll = 0x00000007u;
        private const uint OpenExisting = 3u;
        private const uint FileFlagBackupSemantics = 0x02000000u;
        private const uint VolumeNameDos = 0x0u;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(
            Microsoft.Win32.SafeHandles.SafeFileHandle hFile,
            StringBuilder lpszFilePath,
            uint cchFilePath,
            uint dwFlags);

        internal int ActualUdpSendBufferBytes { get { return Volatile.Read(ref actualUdpSendBufBytes); } }
        internal int ActualUdpRecvBufferBytes { get { return Volatile.Read(ref actualUdpRecvBufBytes); } }
        private string activePeerName = "";
        private BoBoLocalPairSession activePairSession;

        private sealed class EphemeralPeerGrant
        {
            internal readonly object Sync = new object();
            internal readonly CancellationTokenSource GrantCts = new CancellationTokenSource();
            internal string NodeId = "";
            internal string CertThumbprint = "";
            internal string DeviceName = "";
            internal bool AllowFileAccess;
            internal bool FilePromptDenied;
            internal bool StreamAttached;
            internal volatile bool Revoked;
            internal DateTime ExpiresUtc;

            internal bool IsActive()
            {
                lock (Sync)
                {
                    return !Revoked && (StreamAttached || DateTime.UtcNow < ExpiresUtc);
                }
            }

            internal bool IsFileAccessActive()
            {
                lock (Sync)
                {
                    return !Revoked && AllowFileAccess && (StreamAttached || DateTime.UtcNow < ExpiresUtc);
                }
            }

            internal void Revoke()
            {
                lock (Sync)
                {
                    if (Revoked) return;
                    Revoked = true;
                    AllowFileAccess = false;
                    StreamAttached = false;
                }
                try { GrantCts.Cancel(); } catch { }
            }
        }

        private readonly ConcurrentDictionary<string, EphemeralPeerGrant> ephemeralGrants =
            new ConcurrentDictionary<string, EphemeralPeerGrant>(StringComparer.OrdinalIgnoreCase);

        internal Func<string, string, Task<bool>> ConfirmTemporaryFileAccess;
        internal Func<string, string, CancellationToken, Task<bool>> ConfirmTemporaryFileAccessCancellable;

        private readonly ConcurrentDictionary<string, BoBoDiscoveredPeer> lanPeers =
            new ConcurrentDictionary<string, BoBoDiscoveredPeer>(StringComparer.OrdinalIgnoreCase);

        private readonly ConcurrentDictionary<uint, HostUdpSession> udpSessions =
            new ConcurrentDictionary<uint, HostUdpSession>();
        private readonly ConcurrentDictionary<string, FileTransferRecord> fileTransferRecords =
            new ConcurrentDictionary<string, FileTransferRecord>(StringComparer.Ordinal);
        private readonly BoBoNatTraversal.StunProbeSession hostStunSession =
            new BoBoNatTraversal.StunProbeSession();

        private sealed class FileTransferRecord
        {
            internal readonly object Sync = new object();
            internal string Key = "";
            internal string FileName = "";
            internal long TotalBytes;
            internal string ExpectedSha256 = "";
            internal string TempFilePath = "";
            internal bool Completed;
            internal string SavedPath = "";
            internal long UpdatedUtcTicks;
        }

        private void PruneExpiredFileTransferRecords()
        {
            long cutoffTicks = DateTime.UtcNow.Ticks - TimeSpan.FromMinutes(20).Ticks;
            foreach (KeyValuePair<string, FileTransferRecord> kv in fileTransferRecords)
            {
                FileTransferRecord rec = kv.Value;
                if (rec == null) continue;
                bool expired;
                string staleTmp = "";
                lock (rec.Sync)
                {
                    expired = rec.UpdatedUtcTicks < cutoffTicks;
                    if (expired)
                    {
                        staleTmp = rec.TempFilePath;
                        rec.TempFilePath = "";
                    }
                }
                if (expired)
                {
                    FileTransferRecord removed;
                    fileTransferRecords.TryRemove(kv.Key, out removed);
                    if (!string.IsNullOrEmpty(staleTmp) && File.Exists(staleTmp))
                    {
                        try { File.Delete(staleTmp); } catch { }
                    }
                }
            }
            while (fileTransferRecords.Count > 64)
            {
                string oldestKey = null;
                long oldestTicks = long.MaxValue;
                foreach (KeyValuePair<string, FileTransferRecord> kv in fileTransferRecords)
                {
                    if (kv.Value == null) continue;
                    long ticks;
                    lock (kv.Value.Sync) { ticks = kv.Value.UpdatedUtcTicks; }
                    if (ticks < oldestTicks)
                    {
                        oldestTicks = ticks;
                        oldestKey = kv.Key;
                    }
                }
                if (oldestKey == null) break;
                FileTransferRecord removed;
                if (fileTransferRecords.TryRemove(oldestKey, out removed) && removed != null)
                {
                    string tmp;
                    lock (removed.Sync) { tmp = removed.TempFilePath; removed.TempFilePath = ""; }
                    if (!string.IsNullOrEmpty(tmp) && File.Exists(tmp))
                    {
                        try { File.Delete(tmp); } catch { }
                    }
                }
            }
        }

        private readonly List<ActiveClientConnection> activeConnections = new List<ActiveClientConnection>();
        private readonly object streamOwnerGate = new object();
        private volatile ActiveClientConnection activeStreamConn;

        private sealed class V8SignalingRelayTarget
        {
            internal string Host = "";
            internal int Port = BoBoProtocol.DefaultTcpPort;
            internal string BaseUrl = "";
            internal int RelayTcpPort;
            internal int RelayUdpPort;
            internal long NextRegisterTicks;
            internal long UnsupportedUntilTicks;
            internal bool Registered;
        }
        private readonly object v8SignalingGate = new object();
        private readonly List<V8SignalingRelayTarget> v8SignalingRelays = new List<V8SignalingRelayTarget>();
        private readonly AutoResetEvent v8SignalingWake = new AutoResetEvent(false);
        private readonly HashSet<string> recentV8RoomTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<string> recentV8RoomTokenOrder = new Queue<string>();

        internal void SetV8SignalingRelays(IList<BoBoCustomRelay> relays)
        {
            var list = new List<Tuple<string, int, string>>();
            if (relays != null)
            {
                for (int i = 0; i < relays.Count; i++)
                {
                    BoBoCustomRelay r = relays[i];
                    if (r == null || string.IsNullOrWhiteSpace(r.Host)) continue;
                    string baseUrl = BoBoSignalingClient.DeriveBaseUrl(r);
                    if (string.IsNullOrEmpty(baseUrl)) continue;
                    list.Add(Tuple.Create(r.Host.Trim(), r.Port > 0 ? r.Port : BoBoProtocol.DefaultTcpPort, baseUrl));
                }
            }
            SetV8SignalingEndpoints(list);
        }

        internal void SetV8SignalingEndpoints(IList<Tuple<string, int, string>> endpoints)
        {
            lock (v8SignalingGate)
            {
                var prevByUrl = new Dictionary<string, V8SignalingRelayTarget>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < v8SignalingRelays.Count; i++)
                    prevByUrl[v8SignalingRelays[i].BaseUrl] = v8SignalingRelays[i];
                v8SignalingRelays.Clear();
                if (endpoints != null)
                {
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < endpoints.Count && v8SignalingRelays.Count < 8; i++)
                    {
                        var ep = endpoints[i];
                        if (ep == null || string.IsNullOrWhiteSpace(ep.Item1) || string.IsNullOrWhiteSpace(ep.Item3)) continue;
                        string bUrl = ep.Item3.Trim().TrimEnd('/');
                        if (!seen.Add(bUrl)) continue;
                        V8SignalingRelayTarget existing;
                        if (prevByUrl.TryGetValue(bUrl, out existing) && existing != null)
                        {
                            existing.Host = ep.Item1.Trim();
                            existing.Port = ep.Item2 > 0 ? ep.Item2 : BoBoProtocol.DefaultTcpPort;
                            v8SignalingRelays.Add(existing);
                        }
                        else
                        {
                            v8SignalingRelays.Add(new V8SignalingRelayTarget
                            {
                                Host = ep.Item1.Trim(),
                                Port = ep.Item2 > 0 ? ep.Item2 : BoBoProtocol.DefaultTcpPort,
                                BaseUrl = bUrl
                            });
                        }
                    }
                }
            }
            try { v8SignalingWake.Set(); } catch { }
        }

        internal event Action<bool, string, bool> SessionStateChanged;
        internal event Action LockWorkstationRequested;
        internal Func<bool, Task<bool>> PrivacyStateController;
        internal Func<bool> QueryPrivacyState;
        internal Func<bool> QueryAutoPrivacyEnabled;
        internal event Action<BoBoAuthorizedPeer> PeerPaired;
        internal event Action<string> ClipboardTextReceived;
        internal event Action<byte[]> ClipboardImageReceived;
        internal Func<Task<BoBoClipboardSnapshot>> QueryHostClipboardSnapshot;
        internal event Action<string, string> FileReceived;

        internal BoBoHostServer(BoBoIdentityStore identityStore, int port, bool enableDiscovery)
        {
            identity = identityStore ?? BoBoIdentityStore.Default;
            requestedPort = port;
            enableUdpDiscovery = enableDiscovery;
        }

        internal bool IsRunning { get { return running; } }
        internal int ListeningPort { get { return boundPort; } }
        internal int ListeningUdpPort { get { return boundUdpPort; } }
        internal bool IsUsingFallbackPort { get { return running && boundPort > 0 && requestedPort > 0 && boundPort != requestedPort; } }
        internal bool HasActiveRemoteSession { get { return activeStreamRunning; } }
        internal string ActivePeerName { get { return activePeerName; } }

        internal bool AllowIncomingControl
        {
            get { return allowIncomingControl; }
            set
            {
                allowIncomingControl = value;
                if (!value)
                {
                    CancelActiveFileReadOps();
                    CancelActiveFileTransferOps(activeFileWriteOps);
                    DisconnectAllActiveStreams("主机已关闭「允许本机被控」", "HOST_DISABLED");
                }
            }
        }

        internal bool BackgroundIncomingBlocked
        {
            get { return backgroundIncomingBlocked; }
            set { backgroundIncomingBlocked = value; }
        }

        internal bool AllowRemoteFileRead
        {
            get { return allowRemoteFileRead; }
            set
            {
                allowRemoteFileRead = value;
                if (!value) CancelActiveFileReadOps();
            }
        }

        internal bool AllowRemoteFileWrite
        {
            get { return allowRemoteFileWrite; }
            set
            {
                allowRemoteFileWrite = value;
                if (!value) CancelActiveFileTransferOps(activeFileWriteOps);
            }
        }

        internal bool AllowFullDriveBrowse
        {
            get { return allowFullDriveBrowse; }
            set
            {
                allowFullDriveBrowse = value;
                if (!value) CancelOutOfScopeFileReadOps();
            }
        }

        private void CancelActiveFileReadOps()
        {
            foreach (KeyValuePair<CancellationTokenSource, string> kv in activeFileReadOps)
            {
                try { kv.Key.Cancel(); } catch { }
            }
        }

        private void CancelOutOfScopeFileReadOps()
        {
            foreach (KeyValuePair<CancellationTokenSource, string> kv in activeFileReadOps)
            {
                string canonical = kv.Value;
                if (string.IsNullOrEmpty(canonical) || !IsPathWithinAllowedScope(canonical))
                {
                    try { kv.Key.Cancel(); } catch { }
                }
            }
        }

        private static void CancelActiveFileTransferOps(ConcurrentDictionary<CancellationTokenSource, byte> ops)
        {
            foreach (KeyValuePair<CancellationTokenSource, byte> kv in ops)
            {
                try { kv.Key.Cancel(); } catch { }
            }
        }

        internal void SetSharedFileRoots(IEnumerable<string> roots)
        {
            var list = new List<string>();
            if (roots != null)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string raw in roots)
                {
                    string norm = NormalizeSharedRootCandidate(raw);
                    if (!string.IsNullOrEmpty(norm) && seen.Add(norm))
                        list.Add(norm);
                }
            }
            lock (sharedRootsGate) { customSharedRoots = list; }
            CancelOutOfScopeFileReadOps();
        }

        internal void AddSharedFileRoot(string rootPath)
        {
            string norm = NormalizeSharedRootCandidate(rootPath);
            if (string.IsNullOrEmpty(norm)) return;
            lock (sharedRootsGate)
            {
                if (customSharedRoots == null)
                {
                    customSharedRoots = BuildDefaultSharedRoots();
                }
                for (int i = 0; i < customSharedRoots.Count; i++)
                {
                    if (string.Equals(customSharedRoots[i], norm, StringComparison.OrdinalIgnoreCase)) return;
                }
                customSharedRoots.Add(norm);
            }
        }

        internal List<string> GetSharedFileRoots()
        {
            lock (sharedRootsGate)
            {
                if (customSharedRoots != null) return new List<string>(customSharedRoots);
            }
            return BuildDefaultSharedRoots();
        }

        internal void NotifyPrivacyStateChanged(bool active)
        {
            ActiveClientConnection conn = activeStreamConn;
            if (conn == null) return;
            var msg = new Dictionary<string, object>();
            msg["type"] = "PRIVACY_STATE";
            msg["active"] = active;
            conn.SendJsonHighPriorityFireAndForget(msg);
        }

        private static bool TryBindTcpListener(int port, out TcpListener tcp, out Exception lastError)
        {
            tcp = null;
            lastError = null;
            try
            {
                var candidate = new TcpListener(IPAddress.IPv6Any, port);
                candidate.ExclusiveAddressUse = true;
                candidate.Server.DualMode = true;
                DisableSocketInheritance(candidate.Server);
                candidate.Start();
                tcp = candidate;
                return true;
            }
            catch (Exception ex6)
            {
                lastError = ex6;
                try
                {
                    var candidate4 = new TcpListener(IPAddress.Any, port);
                    candidate4.ExclusiveAddressUse = true;
                    DisableSocketInheritance(candidate4.Server);
                    candidate4.Start();
                    tcp = candidate4;
                    lastError = null;
                    return true;
                }
                catch (Exception ex4)
                {
                    lastError = ex4;
                    return false;
                }
            }
        }

        internal bool Start(out string error)
        {
            error = null;
            lock (stateGate)
            {
                if (running) return true;
                try
                {
                    identity.EnsureLoaded();
                    cts = new CancellationTokenSource();

                    TcpListener tcp;
                    Exception lastErr;
                    if (!TryBindTcpListener(requestedPort, out tcp, out lastErr) && AllowPortFallback && requestedPort > 0)
                    {
                        for (int candidate = 49820; candidate <= 49829; candidate++)
                        {
                            if (candidate == requestedPort) continue;
                            if (TryBindTcpListener(candidate, out tcp, out lastErr)) break;
                        }
                        if (tcp == null)
                        {
                            TryBindTcpListener(0, out tcp, out lastErr);
                        }
                    }

                    if (tcp == null)
                    {
                        throw lastErr ?? new SocketException((int)SocketError.AddressAlreadyInUse);
                    }

                    listener = tcp;
                    boundPort = ((IPEndPoint)tcp.LocalEndpoint).Port;
                    running = true;

                    StartMediaUdpLocked(cts.Token);
                    if (boundPort == BoBoProtocol.DefaultTcpPort || (boundPort >= 49820 && boundPort <= 49829))
                    {
                        BoBoNatTraversal.TryEnsureElevatedFirewallRules();
                    }
                    Task _accept = Task.Run(delegate { return AcceptLoopAsync(tcp, cts.Token); });
                    Task _v8Sig = Task.Run(delegate { return V8SignalingWorkerLoopAsync(cts.Token); });

                    if (enableUdpDiscovery)
                    {
                        StartDiscoveryLocked(cts.Token);
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    error = "启动 BoBo V6 内置被控服务失败：" + ex.Message;
                    StopInternalLocked();
                    return false;
                }
            }
        }

        internal void Stop()
        {
            lock (stateGate)
            {
                StopInternalLocked();
            }
        }

        internal bool TryPromoteToRequestedPort()
        {
            lock (stateGate)
            {
                if (!running || !IsUsingFallbackPort || requestedPort <= 0 || activeStreamRunning || cts == null)
                    return false;
                lock (activeConnections)
                {
                    if (activeConnections.Count > 0) return false;
                }
                if (!udpSessions.IsEmpty) return false;

                TcpListener promoted;
                Exception err;
                if (!TryBindTcpListener(requestedPort, out promoted, out err) || promoted == null)
                    return false;

                TcpListener oldListener = listener;
                listener = promoted;
                boundPort = ((IPEndPoint)promoted.LocalEndpoint).Port;
                if (oldListener != null)
                {
                    try { oldListener.Stop(); } catch { }
                }

                UdpClient oldUdp = mediaUdp;
                mediaUdp = null;
                boundUdpPort = 0;
                if (oldUdp != null)
                {
                    try { oldUdp.Close(); } catch { }
                }
                StartMediaUdpLocked(cts.Token);
                if (boundPort == BoBoProtocol.DefaultTcpPort)
                {
                    BoBoNatTraversal.TryEnsureElevatedFirewallRules();
                }
                Task _accept = Task.Run(delegate { return AcceptLoopAsync(promoted, cts.Token); });
                return true;
            }
        }

        private void StopInternalLocked()
        {
            running = false;
            CancelPairing();

            if (enableUdpDiscovery && discoveryUdp != null)
            {
                try { BroadcastUdpPacket("BOBO6_BYE"); } catch { }
            }

            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }
            try { v8SignalingWake.Set(); } catch { }

            if (listener != null)
            {
                try { listener.Stop(); } catch { }
                listener = null;
            }

            if (discoveryUdp != null)
            {
                try { discoveryUdp.Close(); } catch { }
                discoveryUdp = null;
            }

            if (mediaUdp != null)
            {
                try { mediaUdp.Close(); } catch { }
                mediaUdp = null;
                boundUdpPort = 0;
            }
            udpSessions.Clear();

            DisconnectAllActiveStreams("被控端已关闭 BoBo远程", "HOST_SHUTDOWN");
            lock (streamOwnerGate)
            {
                BoBoCoreInterop.RestoreSuperDisplay();
                BoBoCoreInterop.RestoreDisplayScale();
            }

            if (cts != null)
            {
                try { cts.Dispose(); } catch { }
                cts = null;
            }
        }

        internal void DisconnectAllActiveStreams(string reason, string code = "HOST_USER_DISCONNECT")
        {
            List<ActiveClientConnection> copy;
            lock (activeConnections)
            {
                copy = new List<ActiveClientConnection>(activeConnections);
            }
            if (string.Equals(code, "HOST_DISABLED", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(code, "AUTH_REVOKED", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(code, "HOST_USER_DISCONNECT", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(code, "HOST_SHUTDOWN", StringComparison.OrdinalIgnoreCase))
            {
                RevokeAllEphemeralGrants();
            }
            for (int i = 0; i < copy.Count; i++)
            {
                copy[i].SendSessionEndedAndClose(code, reason, false);
            }
        }

        internal int DisconnectPeer(string peerNodeId, string peerThumbprint = "", string reason = "您的远程控制授权已被主机撤销", string code = "AUTH_REVOKED")
        {
            string normNode = (peerNodeId ?? "").Trim();
            string normThumb = (peerThumbprint ?? "").Trim();
            if (string.IsNullOrEmpty(normNode) && string.IsNullOrEmpty(normThumb)) return 0;

            if (!string.IsNullOrEmpty(normNode))
            {
                EphemeralPeerGrant g;
                if (ephemeralGrants.TryGetValue(normNode, out g) && g != null)
                {
                    RevokeEphemeralGrantInstance(g);
                }
            }
            if (!string.IsNullOrEmpty(normThumb))
            {
                foreach (KeyValuePair<string, EphemeralPeerGrant> kv in ephemeralGrants)
                {
                    EphemeralPeerGrant g = kv.Value;
                    if (g != null && BoBoIdentityStore.FixedTimeEqualsHex(g.CertThumbprint, normThumb))
                    {
                        RevokeEphemeralGrantInstance(g);
                    }
                }
            }

            List<ActiveClientConnection> matching = new List<ActiveClientConnection>();
            lock (activeConnections)
            {
                for (int i = 0; i < activeConnections.Count; i++)
                {
                    ActiveClientConnection c = activeConnections[i];
                    if (c == null) continue;
                    bool nodeMatch = !string.IsNullOrEmpty(normNode) &&
                        !string.IsNullOrEmpty(c.PeerNodeId) &&
                        string.Equals(c.PeerNodeId, normNode, StringComparison.OrdinalIgnoreCase);
                    bool thumbMatch = !string.IsNullOrEmpty(normThumb) &&
                        !string.IsNullOrEmpty(c.PeerThumbprint) &&
                        BoBoIdentityStore.FixedTimeEqualsHex(c.PeerThumbprint, normThumb);
                    if (nodeMatch || thumbMatch) matching.Add(c);
                }
            }
            for (int i = 0; i < matching.Count; i++)
            {
                matching[i].SendSessionEndedAndClose(code, reason, false);
            }
            return matching.Count;
        }

        internal BoBoLocalPairSession BeginPairing(int lifetimeSeconds)
        {
            return BeginPairing(lifetimeSeconds, true, true);
        }

        internal BoBoLocalPairSession BeginPairing(int lifetimeSeconds, bool persistTrust, bool allowFileAccess)
        {
            identity.EnsureLoaded();
            int ttl = lifetimeSeconds >= 30 && lifetimeSeconds <= 600 ? lifetimeSeconds : 120;
            lock (pairGate)
            {
                DateTime now = DateTime.UtcNow;
                activePairSession = new BoBoLocalPairSession
                {
                    Pin = BoBoIdentityStore.GenerateFourDigitPin(),
                    CreatedUtc = now,
                    ExpiresUtc = now.AddSeconds(ttl),
                    PersistTrust = persistTrust,
                    AllowFileAccess = allowFileAccess
                };
                return activePairSession;
            }
        }

        internal void RevokeAllEphemeralGrants()
        {
            var grants = new List<EphemeralPeerGrant>(ephemeralGrants.Values);
            ephemeralGrants.Clear();
            for (int i = 0; i < grants.Count; i++)
            {
                if (grants[i] != null) grants[i].Revoke();
            }
        }

        private void RevokeEphemeralGrantInstance(EphemeralPeerGrant grant)
        {
            if (grant == null) return;
            grant.Revoke();
            EphemeralPeerGrant current;
            if (!string.IsNullOrEmpty(grant.NodeId) &&
                ephemeralGrants.TryGetValue(grant.NodeId, out current) &&
                object.ReferenceEquals(current, grant))
            {
                EphemeralPeerGrant removed;
                ephemeralGrants.TryRemove(grant.NodeId, out removed);
            }
        }

        internal bool HasActiveEphemeralGrant(string nodeId, string certThumbprint)
        {
            EphemeralPeerGrant g;
            return TryGetValidEphemeralGrant(nodeId, certThumbprint, out g);
        }

        private bool TryGetValidEphemeralGrant(string nodeId, string certThumbprint, out EphemeralPeerGrant grant)
        {
            grant = null;
            if (string.IsNullOrWhiteSpace(nodeId) || string.IsNullOrWhiteSpace(certThumbprint)) return false;
            EphemeralPeerGrant candidate;
            if (!ephemeralGrants.TryGetValue(nodeId, out candidate) || candidate == null) return false;
            bool expired = false;
            lock (candidate.Sync)
            {
                if (candidate.Revoked)
                {
                    expired = true;
                }
                else if (!BoBoIdentityStore.FixedTimeEqualsHex(candidate.CertThumbprint, certThumbprint))
                {
                    return false;
                }
                else if (!candidate.StreamAttached && DateTime.UtcNow >= candidate.ExpiresUtc)
                {
                    expired = true;
                }
                else
                {
                    grant = candidate;
                    return true;
                }
            }
            if (expired) RevokeEphemeralGrantInstance(candidate);
            return false;
        }

        private async Task<Tuple<bool, string>> CheckFileAccessAsync(
            bool isAuthorized,
            bool isPersistentPeer,
            string peerNodeId,
            string peerThumbprint,
            EphemeralPeerGrant ephemGrant,
            bool isWrite,
            string peerDisplayName,
            string actionDesc,
            CancellationToken ct,
            TcpClient watchPeerTcp = null)
        {
            if (!isAuthorized)
                return Tuple.Create(false, "未完成身份认证，拒绝访问文件。");
            if (!allowIncomingControl)
                return Tuple.Create(false, "对方当前已关闭「允许本机被控」，已拒绝文件操作。");

            if (isPersistentPeer)
            {
                if (!identity.IsPersistentlyAuthorized(peerNodeId, peerThumbprint))
                    return Tuple.Create(false, "您的远程控制授权已被主机撤销，文件访问已中止。");
                if (isWrite && !allowRemoteFileWrite)
                    return Tuple.Create(false, "对方当前未开启「允许接收远程文件」，请在被控端「设置 → 网络与服务」或右侧栏开启后重试。");
                if (!isWrite && !allowRemoteFileRead)
                    return Tuple.Create(false, "对方当前未开启「允许远程读取共享文件」，请在被控端「设置 → 网络与服务」或右侧栏开启后重试。");
                return Tuple.Create(true, "");
            }

            if (ephemGrant == null || !ephemGrant.IsActive())
                return Tuple.Create(false, "当前临时协助会话授权已失效，无法操作文件。");

            bool allowed;
            bool alreadyDenied;
            lock (ephemGrant.Sync)
            {
                if (ephemGrant.Revoked || (!ephemGrant.StreamAttached && DateTime.UtcNow >= ephemGrant.ExpiresUtc))
                    return Tuple.Create(false, "当前临时协助会话授权已失效，无法操作文件。");
                allowed = ephemGrant.AllowFileAccess;
                alreadyDenied = ephemGrant.FilePromptDenied;
            }
            if (allowed) return Tuple.Create(true, "");

            if (!alreadyDenied)
            {
                Func<string, string, CancellationToken, Task<bool>> confirmCancelCb = ConfirmTemporaryFileAccessCancellable;
                Func<string, string, Task<bool>> confirmCb = ConfirmTemporaryFileAccess;
                if (confirmCancelCb != null || confirmCb != null)
                {
                    bool approved = false;
                    bool peerAborted = false;
                    try
                    {
                        using (var promptCts = CancellationTokenSource.CreateLinkedTokenSource(ct, ephemGrant.GrantCts.Token))
                        {
                            promptCts.CancelAfter(30000);
                            Task<bool> askTask = confirmCancelCb != null
                                ? confirmCancelCb(peerDisplayName, actionDesc, promptCts.Token)
                                : confirmCb(peerDisplayName, actionDesc);
                            if (askTask != null)
                            {
                                Task peerAbortTask = null;
                                if (watchPeerTcp != null)
                                {
                                    peerAbortTask = Task.Run(async delegate
                                    {
                                        while (!promptCts.IsCancellationRequested && !askTask.IsCompleted)
                                        {
                                            try
                                            {
                                                Socket sock = watchPeerTcp.Client;
                                                if (sock == null || !sock.Connected) { peerAborted = true; promptCts.Cancel(); break; }
                                                if (sock.Poll(0, SelectMode.SelectRead))
                                                {
                                                    // Sender either sent FILE_CANCEL or closed TCP before FILE_ACCEPT
                                                    peerAborted = true;
                                                    promptCts.Cancel();
                                                    break;
                                                }
                                            }
                                            catch
                                            {
                                                peerAborted = true;
                                                try { promptCts.Cancel(); } catch { }
                                                break;
                                            }
                                            try { await Task.Delay(120, promptCts.Token).ConfigureAwait(false); }
                                            catch { break; }
                                        }
                                    });
                                }
                                Task waitTimeout = Task.Delay(30500, promptCts.Token);
                                Task done = peerAbortTask != null
                                    ? await Task.WhenAny(askTask, waitTimeout, peerAbortTask).ConfigureAwait(false)
                                    : await Task.WhenAny(askTask, waitTimeout).ConfigureAwait(false);
                                if (done == askTask)
                                {
                                    approved = await askTask.ConfigureAwait(false);
                                    try { promptCts.Cancel(); } catch { }
                                }
                                else
                                {
                                    try { promptCts.Cancel(); } catch { }
                                }
                            }
                        }
                    }
                    catch { approved = false; }

                    if (peerAborted)
                    {
                        // Sender cancelled while awaiting approval — do not permanently deny future requests!
                        return Tuple.Create(false, "发送端已取消本次文件请求，审批弹窗已自动关闭。");
                    }

                    lock (ephemGrant.Sync)
                    {
                        if (ephemGrant.Revoked || (!ephemGrant.StreamAttached && DateTime.UtcNow >= ephemGrant.ExpiresUtc))
                            return Tuple.Create(false, "当前临时协助会话授权已失效，文件权限请求已取消。");
                        if (approved) ephemGrant.AllowFileAccess = true;
                        else ephemGrant.FilePromptDenied = true;
                    }
                    if (approved) return Tuple.Create(true, "");
                    return Tuple.Create(false, "被控端拒绝了临时协助会话的文件权限请求。");
                }
            }

            return Tuple.Create(false, "当前为「仅允许本次」临时协助会话，默认已关闭文件传输权限；如需传文件，请在被控端勾选「允许本次传文件」或确认授权。");
        }

        internal BoBoLocalPairSession GetActivePairing()
        {
            lock (pairGate)
            {
                if (activePairSession != null && activePairSession.IsExpired)
                {
                    activePairSession = null;
                }
                return activePairSession;
            }
        }

        internal void CancelPairing()
        {
            lock (pairGate)
            {
                activePairSession = null;
            }
        }

        internal List<BoBoDiscoveredPeer> GetDiscoveredLanPeers()
        {
            DateTime cutoff = DateTime.UtcNow.AddSeconds(-18);
            var list = new List<BoBoDiscoveredPeer>();
            foreach (KeyValuePair<string, BoBoDiscoveredPeer> kv in lanPeers)
            {
                if (kv.Value.LastSeenUtc >= cutoff)
                {
                    list.Add(kv.Value);
                }
                else
                {
                    BoBoDiscoveredPeer ignored;
                    lanPeers.TryRemove(kv.Key, out ignored);
                }
            }
            return list;
        }

        internal void SendDiscoveryProbeNow()
        {
            if (!enableUdpDiscovery || !running) return;
            try { BroadcastUdpPacket("BOBO6_PROBE"); } catch { }
        }

        internal string ResolveTargetHost(string input)
        {
            string host;
            int unusedPort;
            ResolveTargetEndpoint(input, out host, out unusedPort);
            return host;
        }

        internal bool ResolveTargetEndpoint(string input, out string host, out int port)
        {
            host = "";
            port = BoBoProtocol.DefaultTcpPort;
            if (string.IsNullOrWhiteSpace(input)) return false;

            string code = BoBoIdentityStore.NormalizeDeviceCode(input);
            if (code.Length == 9)
            {
                // 1. Check live LAN discovery table first (preserves fallback port!)
                foreach (BoBoDiscoveredPeer p in GetDiscoveredLanPeers())
                {
                    if (string.Equals(BoBoIdentityStore.NormalizeDeviceCode(p.DeviceCode), code, StringComparison.Ordinal) &&
                        !string.IsNullOrWhiteSpace(p.Host))
                    {
                        host = p.Host.Trim();
                        port = (p.Port > 0 && p.Port <= 65535) ? p.Port : BoBoProtocol.DefaultTcpPort;
                        return true;
                    }
                }
                // 2. Check saved authorized peers last known IP + port
                BoBoAuthorizedPeer saved = identity.FindPeerByCodeOrHost(code);
                if (saved != null && !string.IsNullOrWhiteSpace(saved.LastHost))
                {
                    host = saved.LastHost.Trim();
                    port = (saved.LastPort > 0 && saved.LastPort <= 65535) ? saved.LastPort : BoBoProtocol.DefaultTcpPort;
                    return true;
                }
            }

            string parsedHost;
            int parsedPort;
            string unusedErr;
            if (Engines.TryNormalizeHostAndPort(input, BoBoProtocol.DefaultTcpPort, out parsedHost, out parsedPort, out unusedErr))
            {
                host = parsedHost;
                port = parsedPort;
                if (parsedPort == BoBoProtocol.DefaultTcpPort)
                {
                    foreach (BoBoDiscoveredPeer p in GetDiscoveredLanPeers())
                    {
                        if (string.Equals(p.Host, parsedHost, StringComparison.OrdinalIgnoreCase) && p.Port > 0 && p.Port <= 65535)
                        {
                            port = p.Port;
                            return true;
                        }
                    }
                }
                return true;
            }

            host = input.Trim();
            return false;
        }

        private void StartDiscoveryLocked(CancellationToken ct)
        {
            try
            {
                var udp = new UdpClient();
                DisableSocketInheritance(udp.Client);
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                udp.EnableBroadcast = true;
                try
                {
                    const int SIO_UDP_CONNRESET = -1744830452;
                    udp.Client.IOControl((IOControlCode)SIO_UDP_CONNRESET, new byte[] { 0 }, null);
                }
                catch { }
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, BoBoProtocol.DiscoveryUdpPort));
                discoveryUdp = udp;

                Task _rx = Task.Run(delegate { return UdpReceiveLoopAsync(udp, ct); });
                Task _tx = Task.Run(delegate { return UdpBeaconLoopAsync(ct); });
            }
            catch
            {
                // Non-fatal if another local instance already holds UDP discovery port
            }
        }

        private async Task UdpBeaconLoopAsync(CancellationToken ct)
        {
            try
            {
                BroadcastUdpPacket("BOBO6_PROBE");
                while (!ct.IsCancellationRequested)
                {
                    BroadcastUdpPacket("BOBO6_HELLO");
                    await Task.Delay(3500, ct).ConfigureAwait(false);
                }
            }
            catch { }
        }

        private async Task UdpReceiveLoopAsync(UdpClient udp, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                bool backoff = false;
                try
                {
                    UdpReceiveResult res = await udp.ReceiveAsync().ConfigureAwait(false);
                    if (res.Buffer == null || res.Buffer.Length == 0) continue;
                    string text = Encoding.UTF8.GetString(res.Buffer);
                    var ser = new JavaScriptSerializer();
                    var map = ser.DeserializeObject(text) as Dictionary<string, object>;
                    if (map == null) continue;
                    string kind = BoBoProtocol.GetStr(map, "kind", "");
                    string peerNodeId = BoBoProtocol.GetStr(map, "nodeId", "");
                    if (string.IsNullOrEmpty(peerNodeId) || string.Equals(peerNodeId, identity.NodeId, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string senderIp = res.RemoteEndPoint.Address.ToString();
                    if (senderIp.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase))
                        senderIp = senderIp.Substring(7);

                    if (kind == "BOBO6_BYE")
                    {
                        BoBoDiscoveredPeer existing;
                        if (lanPeers.TryGetValue(peerNodeId, out existing) && existing != null &&
                            string.Equals(existing.Host, senderIp, StringComparison.OrdinalIgnoreCase))
                        {
                            BoBoDiscoveredPeer removed;
                            lanPeers.TryRemove(peerNodeId, out removed);
                        }
                        continue;
                    }

                    if (kind == "BOBO6_HELLO" || kind == "BOBO6_PROBE")
                    {
                        if (lanPeers.Count >= 128 && !lanPeers.ContainsKey(peerNodeId))
                        {
                            // Prune stale LAN peers before capping memory usage
                            DateTime pruneCutoff = DateTime.UtcNow.AddSeconds(-18);
                            foreach (KeyValuePair<string, BoBoDiscoveredPeer> kv in lanPeers)
                            {
                                if (kv.Value == null || kv.Value.LastSeenUtc < pruneCutoff)
                                {
                                    BoBoDiscoveredPeer ignored;
                                    lanPeers.TryRemove(kv.Key, out ignored);
                                }
                            }
                        }
                        if (lanPeers.Count < 128 || lanPeers.ContainsKey(peerNodeId))
                        {
                            lanPeers[peerNodeId] = new BoBoDiscoveredPeer
                            {
                                NodeId = peerNodeId,
                                DeviceCode = BoBoProtocol.GetStr(map, "deviceCode", ""),
                                DeviceName = BoBoProtocol.GetStr(map, "deviceName", senderIp),
                                Host = senderIp,
                                Port = BoBoProtocol.GetInt(map, "port", BoBoProtocol.DefaultTcpPort),
                                Version = BoBoProtocol.GetStr(map, "version", "6.0.0"),
                                Platform = BoBoProtocol.GetStr(map, "platform", BoBoProtocol.PlatformWindows),
                                HostControlMode = BoBoProtocol.GetStr(map, "hostControlMode", BoBoProtocol.ControlModeFull),
                                AllowIncoming = BoBoProtocol.GetBool(map, "allowIncoming", true),
                                LastSeenUtc = DateTime.UtcNow
                            };
                        }
                        if (kind == "BOBO6_PROBE")
                        {
                            SendUdpPacketTo("BOBO6_HELLO", new IPEndPoint(res.RemoteEndPoint.Address, BoBoProtocol.DiscoveryUdpPort));
                        }
                    }
                }
                catch
                {
                    if (ct.IsCancellationRequested) break;
                    backoff = true;
                }
                if (backoff)
                {
                    try { await Task.Delay(200, ct).ConfigureAwait(false); } catch { break; }
                }
            }
        }

        private void StartMediaUdpLocked(CancellationToken ct)
        {
            boundUdpPort = 0;
            actualUdpSendBufBytes = 0;
            actualUdpRecvBufBytes = 0;
            int desiredUdp = boundPort <= 0
                ? 0
                : (boundPort == BoBoProtocol.DefaultTcpPort ? BoBoProtocol.DefaultUdpPort : Math.Min(65535, boundPort + 1));
            UdpClient udp = null;
            int actSend = 0, actRecv = 0;
            try
            {
                udp = new UdpClient(AddressFamily.InterNetworkV6);
                udp.ExclusiveAddressUse = true;
                udp.Client.DualMode = true;
                DisableSocketInheritance(udp.Client);
                BoBoUdpSocketUtil.ConfigureLowLatencySocket(udp.Client, 8 * 1024 * 1024, 8 * 1024 * 1024, out actSend, out actRecv);
                udp.Client.Bind(new IPEndPoint(IPAddress.IPv6Any, desiredUdp));
            }
            catch
            {
                if (udp != null) { try { udp.Close(); } catch { } udp = null; }
                try
                {
                    udp = new UdpClient(AddressFamily.InterNetwork);
                    udp.ExclusiveAddressUse = true;
                    DisableSocketInheritance(udp.Client);
                    BoBoUdpSocketUtil.ConfigureLowLatencySocket(udp.Client, 8 * 1024 * 1024, 8 * 1024 * 1024, out actSend, out actRecv);
                    udp.Client.Bind(new IPEndPoint(IPAddress.Any, desiredUdp));
                }
                catch
                {
                    if (udp != null) { try { udp.Close(); } catch { } udp = null; }
                    if (desiredUdp != 0)
                    {
                        try
                        {
                            udp = new UdpClient(AddressFamily.InterNetwork);
                            udp.ExclusiveAddressUse = true;
                            DisableSocketInheritance(udp.Client);
                            BoBoUdpSocketUtil.ConfigureLowLatencySocket(udp.Client, 8 * 1024 * 1024, 8 * 1024 * 1024, out actSend, out actRecv);
                            udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
                        }
                        catch
                        {
                            if (udp != null) { try { udp.Close(); } catch { } udp = null; }
                        }
                    }
                }
            }

            if (udp == null) return;
            mediaUdp = udp;
            actualUdpSendBufBytes = actSend;
            actualUdpRecvBufBytes = actRecv;
            boundUdpPort = ((IPEndPoint)udp.Client.LocalEndPoint).Port;
            var rxThread = new Thread(() => MediaUdpReceiveLoop(udp, ct))
            {
                IsBackground = true,
                Name = "BoBoHostUdpRx",
                Priority = ThreadPriority.AboveNormal
            };
            rxThread.Start();
        }

        private void MediaUdpReceiveLoop(UdpClient udp, CancellationToken ct)
        {
            Socket sock = udp.Client;
            byte[] buf = new byte[2048];
            EndPoint remoteEp = new IPEndPoint(
                sock.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
            while (!ct.IsCancellationRequested && running)
            {
                try
                {
                    int n = sock.ReceiveFrom(buf, 0, buf.Length, SocketFlags.None, ref remoteEp);
                    if (hostStunSession.TryHandlePacket(buf, n)) continue;
                    if (n < BoBoUdpCrypto.OverheadBytes) continue;
                    var sender = remoteEp as IPEndPoint;
                    if (sender == null) continue;
                    uint sid = BoBoUdpCrypto.ReadUInt32LE(buf, 0);
                    HostUdpSession sess;
                    if (udpSessions.TryGetValue(sid, out sess) && sess != null)
                    {
                        // Snapshot remoteEndPoint because Socket.ReceiveFrom mutates the ref variable
                        sess.HandleIncomingDatagram(buf, n, new IPEndPoint(sender.Address, sender.Port));
                    }
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch
                {
                    if (ct.IsCancellationRequested || !running || !object.ReferenceEquals(mediaUdp, udp)) break;
                }
            }
        }

        private void BroadcastUdpPacket(string kind)
        {
            List<IPAddress> targets = BoBoProtocol.GetDirectedBroadcastAddresses();
            for (int i = 0; i < targets.Count; i++)
            {
                SendUdpPacketTo(kind, new IPEndPoint(targets[i], BoBoProtocol.DiscoveryUdpPort));
            }
        }

        private void SendUdpPacketTo(string kind, IPEndPoint target)
        {
            UdpClient udp = discoveryUdp;
            if (udp == null) return;
            try
            {
                var map = new Dictionary<string, object>();
                map["kind"] = kind;
                map["protocol"] = BoBoProtocol.ProtocolMagic;
                map["protocolVersion"] = BoBoProtocol.ProtocolVersion;
                map["platform"] = BoBoProtocol.PlatformWindows;
                map["hostControlMode"] = BoBoProtocol.ControlModeFull;
                map["nodeId"] = identity.NodeId;
                map["deviceCode"] = identity.DeviceCode;
                map["deviceName"] = identity.DeviceName;
                map["port"] = boundPort;
                map["version"] = AppUpdater.CurrentVersion;
                map["allowIncoming"] = allowIncomingControl && !backgroundIncomingBlocked;
                byte[] bytes = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(map));
                udp.Send(bytes, bytes.Length, target);
            }
            catch { }
        }

        private static void ConfigureTcpKeepAlive(TcpClient client)
        {
            if (client == null || client.Client == null) return;
            try
            {
                // Windows SIO_KEEPALIVE_VALS: enable=1, idle=5000ms, interval=1000ms
                byte[] ka = new byte[12];
                BitConverter.GetBytes(1u).CopyTo(ka, 0);
                BitConverter.GetBytes(5000u).CopyTo(ka, 4);
                BitConverter.GetBytes(1000u).CopyTo(ka, 8);
                client.Client.IOControl(IOControlCode.KeepAliveValues, ka, null);
            }
            catch { }
        }

        internal int ActivePreAuthConnectionCount
        {
            get { lock (admissionGate) return activePreAuthConnectionCount; }
        }

        private static string ExtractRemoteIp(TcpClient tcp)
        {
            if (tcp == null || tcp.Client == null) return "";
            try
            {
                var ep = tcp.Client.RemoteEndPoint as IPEndPoint;
                if (ep != null)
                {
                    string ip = ep.Address.ToString();
                    if (ip.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase))
                        ip = ip.Substring(7);
                    return ip;
                }
            }
            catch { }
            return "";
        }

        private bool TryAcquirePreAuthSlot(string remoteIp)
        {
            string key = string.IsNullOrEmpty(remoteIp) ? "unknown" : remoteIp;
            lock (admissionGate)
            {
                if (!running) return false;
                if (activeTotalConnectionCount >= Math.Max(1, MaxConcurrentConnections)) return false;
                if (activePreAuthConnectionCount >= Math.Max(1, MaxConcurrentPreAuthConnections)) return false;
                int ipCount;
                preAuthByIp.TryGetValue(key, out ipCount);
                if (ipCount >= Math.Max(1, MaxPreAuthConnectionsPerIp)) return false;
                activeTotalConnectionCount++;
                activePreAuthConnectionCount++;
                preAuthByIp[key] = ipCount + 1;
                return true;
            }
        }

        private void ReleasePreAuthSlot(string remoteIp, ref bool holdsPreAuthSlot)
        {
            if (!holdsPreAuthSlot) return;
            holdsPreAuthSlot = false;
            string key = string.IsNullOrEmpty(remoteIp) ? "unknown" : remoteIp;
            lock (admissionGate)
            {
                if (activePreAuthConnectionCount > 0) activePreAuthConnectionCount--;
                int ipCount;
                if (preAuthByIp.TryGetValue(key, out ipCount))
                {
                    if (ipCount <= 1) preAuthByIp.Remove(key);
                    else preAuthByIp[key] = ipCount - 1;
                }
            }
        }

        private void ReleaseTotalSlot(ref bool holdsTotalSlot)
        {
            if (!holdsTotalSlot) return;
            holdsTotalSlot = false;
            lock (admissionGate)
            {
                if (activeTotalConnectionCount > 0) activeTotalConnectionCount--;
            }
        }

        private List<BoBoMonitorDescriptor> GetCachedPreAuthMonitors()
        {
            long now = Stopwatch.GetTimestamp();
            lock (monitorCacheGate)
            {
                if (cachedPreAuthMonitors != null && cachedPreAuthMonitors.Count > 0 &&
                    ((now - cachedPreAuthMonitorsTicks) * 1000.0 / Stopwatch.Frequency) < 3000.0)
                {
                    return new List<BoBoMonitorDescriptor>(cachedPreAuthMonitors);
                }
            }
            List<BoBoMonitorDescriptor> fresh = null;
            try { fresh = BoBoCoreInterop.EnumerateMonitors(); } catch { }
            if (fresh == null || fresh.Count == 0)
            {
                fresh = new List<BoBoMonitorDescriptor>
                {
                    new BoBoMonitorDescriptor { Index = 0, IsPrimary = true, Width = 1920, Height = 1080, Name = "DISPLAY1" }
                };
            }
            lock (monitorCacheGate)
            {
                cachedPreAuthMonitors = new List<BoBoMonitorDescriptor>(fresh);
                cachedPreAuthMonitorsTicks = now;
            }
            return fresh;
        }

        private async Task AcceptLoopAsync(TcpListener tcp, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && running)
            {
                TcpClient client = null;
                string remoteIp = "";
                bool acquiredPreAuth = false;
                bool acquiredTotal = false;
                try
                {
                    client = await tcp.AcceptTcpClientAsync().ConfigureAwait(false);
                    remoteIp = ExtractRemoteIp(client);
                    if (!TryAcquirePreAuthSlot(remoteIp))
                    {
                        try { client.Close(); } catch { }
                        client = null;
                        continue;
                    }
                    acquiredPreAuth = true;
                    acquiredTotal = true;
                    DisableSocketInheritance(client.Client);
                    client.NoDelay = true;
                    // Right-sized TCP buffers (512KB) prevent micro-stalls on 2K 90Hz TCP fallback without multi-second bloat
                    client.SendBufferSize = 524288;
                    client.ReceiveBufferSize = 524288;
                    BoBoUdpSocketUtil.TrySetTcpDscp(client.Client);
                    ConfigureTcpKeepAlive(client);
                    TcpClient accepted = client;
                    string acceptedIp = remoteIp;
                    client = null;
                    acquiredPreAuth = false;
                    acquiredTotal = false;
                    Task _h = Task.Run(delegate { return HandleClientAsync(accepted, acceptedIp, ct); });
                }
                catch
                {
                    if (acquiredPreAuth) ReleasePreAuthSlot(remoteIp, ref acquiredPreAuth);
                    if (acquiredTotal) ReleaseTotalSlot(ref acquiredTotal);
                    if (client != null) { try { client.Close(); } catch { } }
                    if (ct.IsCancellationRequested || !running || !object.ReferenceEquals(listener, tcp)) break;
                }
            }
        }

        private readonly object v8StunCacheGate = new object();
        private List<string> cachedV8HostStunEndpoints = new List<string>();
        private long cachedV8HostStunUntilTicks;
        private int v8StunRefreshInFlight;

        private List<string> GetCachedV8HostStunEndpointsAndTriggerRefresh(string relayHost, int stunPort, CancellationToken ct)
        {
            long now = Stopwatch.GetTimestamp();
            List<string> snapshot;
            bool needRefresh;
            lock (v8StunCacheGate)
            {
                snapshot = new List<string>(cachedV8HostStunEndpoints);
                needRefresh = now >= cachedV8HostStunUntilTicks;
            }
            if (needRefresh && Interlocked.CompareExchange(ref v8StunRefreshInFlight, 1, 0) == 0)
            {
                Task _bg = Task.Run(async delegate
                {
                    try
                    {
                        UdpClient curUdp = mediaUdp;
                        if (curUdp == null || curUdp.Client == null || boundUdpPort <= 0) return;
                        var servers = BoBoNatTraversal.BuildDefaultStunServers(relayHost, stunPort);
                        BoBoNatTraversal.StunDualProbeResult res = await hostStunSession.ProbeDualStackAsync(
                            curUdp.Client, servers, 650, ct).ConfigureAwait(false);
                        var outEps = new List<string>();
                        if (res != null)
                        {
                            List<IPEndPoint> mapped = res.AllEndpoints();
                            for (int i = 0; i < mapped.Count && outEps.Count < 4; i++)
                                outEps.Add(Engines.FormatHostPort(mapped[i].Address.ToString(), mapped[i].Port));
                        }
                        lock (v8StunCacheGate)
                        {
                            cachedV8HostStunEndpoints = outEps;
                            cachedV8HostStunUntilTicks = Stopwatch.GetTimestamp() + (long)(120.0 * Stopwatch.Frequency);
                        }
                    }
                    catch { }
                    finally { Interlocked.Exchange(ref v8StunRefreshInFlight, 0); }
                });
            }
            return snapshot;
        }

        private async Task V8SignalingWorkerLoopAsync(CancellationToken ct)
        {
            // Independent per-relay workers eliminate cross-relay head-of-line blocking:
            // even if relay #1 hangs or is offline, relays #2..#8 wake on incoming invites in <10ms.
            var workers = new Dictionary<string, CancellationTokenSource>(StringComparer.OrdinalIgnoreCase);
            try
            {
                while (!ct.IsCancellationRequested && running)
                {
                    List<V8SignalingRelayTarget> snapshot;
                    lock (v8SignalingGate)
                    {
                        snapshot = new List<V8SignalingRelayTarget>(v8SignalingRelays);
                    }

                    var desired = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < snapshot.Count; i++)
                    {
                        V8SignalingRelayTarget target = snapshot[i];
                        if (target == null || string.IsNullOrWhiteSpace(target.BaseUrl)) continue;
                        desired.Add(target.BaseUrl);
                        if (!workers.ContainsKey(target.BaseUrl))
                        {
                            CancellationTokenSource wCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            workers[target.BaseUrl] = wCts;
                            V8SignalingRelayTarget captured = target;
                            Task _w = Task.Run(delegate { return RunSingleV8RelayWorkerAsync(captured, wCts.Token); });
                        }
                    }

                    var toRemove = new List<string>();
                    foreach (KeyValuePair<string, CancellationTokenSource> kv in workers)
                    {
                        if (!desired.Contains(kv.Key)) toRemove.Add(kv.Key);
                    }
                    for (int i = 0; i < toRemove.Count; i++)
                    {
                        CancellationTokenSource oldCts = workers[toRemove[i]];
                        workers.Remove(toRemove[i]);
                        try { oldCts.Cancel(); } catch { }
                        try { oldCts.Dispose(); } catch { }
                    }

                    try { await Task.Run(delegate { v8SignalingWake.WaitOne(1500); }, ct).ConfigureAwait(false); }
                    catch { break; }
                }
            }
            finally
            {
                foreach (CancellationTokenSource wCts in workers.Values)
                {
                    try { wCts.Cancel(); } catch { }
                    try { wCts.Dispose(); } catch { }
                }
                workers.Clear();
            }
        }

        private async Task RunSingleV8RelayWorkerAsync(V8SignalingRelayTarget target, CancellationToken ct)
        {
            int failStreak = 0;
            while (!ct.IsCancellationRequested && running)
            {
                long nowTicks = Stopwatch.GetTimestamp();
                if (target.UnsupportedUntilTicks > nowTicks)
                {
                    try { await Task.Delay(2000, ct).ConfigureAwait(false); } catch { break; }
                    continue;
                }

                if (nowTicks >= target.NextRegisterTicks || !target.Registered)
                {
                    int portNow = boundPort > 0 ? boundPort : BoBoProtocol.DefaultTcpPort;
                    List<string> hostEps = new List<string>();
                    try
                    {
                        List<string> lanIps = BoBoProtocol.GetLocalLanIpv4Addresses();
                        for (int i = 0; i < lanIps.Count && hostEps.Count < 4; i++)
                            hostEps.Add(Engines.FormatHostPort(lanIps[i], portNow));
                        List<string> v6Ips = BoBoNatTraversal.GetLocalGlobalIpv6Addresses();
                        for (int i = 0; i < v6Ips.Count && hostEps.Count < 8; i++)
                            hostEps.Add(Engines.FormatHostPort(v6Ips[i], portNow));
                    }
                    catch { }

                    List<string> stunEps = GetCachedV8HostStunEndpointsAndTriggerRefresh(target.Host, 0, ct);
                    BoBoV8RegisterResult reg = await BoBoSignalingClient.RegisterHostExAsync(
                        target.BaseUrl, identity.DeviceCode, identity.NodeId, identity.CertThumbprint,
                        identity.DeviceName, hostEps, stunEps, portNow, ct).ConfigureAwait(false);
                    long afterTicks = Stopwatch.GetTimestamp();
                    if (reg.Ok)
                    {
                        failStreak = 0;
                        target.Registered = true;
                        target.RelayTcpPort = reg.RelayTcpPort > 0 ? reg.RelayTcpPort : target.Port;
                        target.RelayUdpPort = reg.RelayUdpPort;
                        target.NextRegisterTicks = afterTicks + (long)(35.0 * Stopwatch.Frequency);
                    }
                    else if (reg.HttpStatus == 404 || reg.HttpStatus == 405)
                    {
                        // Legacy single-target relay without /v8/* endpoints: back off quietly
                        target.Registered = false;
                        target.UnsupportedUntilTicks = afterTicks + (long)(120.0 * Stopwatch.Frequency);
                        continue;
                    }
                    else
                    {
                        failStreak = Math.Min(6, failStreak + 1);
                        int backoffSec = Math.Min(30, 3 * failStreak);
                        target.Registered = false;
                        target.NextRegisterTicks = afterTicks + (long)(backoffSec * Stopwatch.Frequency);
                        try { await Task.Delay(backoffSec * 1000, ct).ConfigureAwait(false); } catch { break; }
                        continue;
                    }
                }

                Tuple<int, List<BoBoV8PendingInvite>> pollRes = await BoBoSignalingClient.PollPendingSessionsExAsync(
                    target.BaseUrl, identity.DeviceCode, identity.NodeId, identity.CertThumbprint, 2000, ct).ConfigureAwait(false);
                int pollStatus = pollRes.Item1;
                List<BoBoV8PendingInvite> invites = pollRes.Item2;

                if (pollStatus == 404 || pollStatus == 403)
                {
                    // Relay rebooted or expired host record: re-register immediately!
                    target.Registered = false;
                    target.NextRegisterTicks = 0;
                    continue;
                }
                if (pollStatus == 0 || pollStatus >= 500 || pollStatus == 429)
                {
                    failStreak = Math.Min(6, failStreak + 1);
                    int backoffMs = Math.Min(15000, 1000 * failStreak);
                    try { await Task.Delay(backoffMs, ct).ConfigureAwait(false); } catch { break; }
                    continue;
                }
                failStreak = 0;

                for (int k = 0; k < invites.Count && !ct.IsCancellationRequested && running; k++)
                {
                    BoBoV8PendingInvite inv = invites[k];
                    if (inv == null || string.IsNullOrEmpty(inv.SessionToken)) continue;
                    bool isNewToken = false;
                    lock (v8SignalingGate)
                    {
                        if (recentV8RoomTokens.Add(inv.SessionToken))
                        {
                            isNewToken = true;
                            recentV8RoomTokenOrder.Enqueue(inv.SessionToken);
                            while (recentV8RoomTokenOrder.Count > 64)
                            {
                                string old = recentV8RoomTokenOrder.Dequeue();
                                recentV8RoomTokens.Remove(old);
                            }
                        }
                    }
                    if (!isNewToken) continue;

                    string rHost = target.Host;
                    int rTcpPort = target.RelayTcpPort > 0 ? target.RelayTcpPort : target.Port;
                    int rUdpPort = target.RelayUdpPort;
                    string tok = inv.SessionToken;
                    List<string> prePunchEps = inv.ControllerEndpoints;
                    Task _join = Task.Run(async delegate
                    {
                        try
                        {
                            TcpClient roomTcp = await BoBoSignalingClient.ConnectTcpRoomAsync(rHost, rTcpPort, tok, true, ct).ConfigureAwait(false);
                            await AcceptV8RoomClientAsync(roomTcp, rHost, rUdpPort, tok, ct, prePunchEps).ConfigureAwait(false);
                        }
                        catch { }
                    });
                }
            }
        }

        private async Task AcceptV8RoomClientAsync(
            TcpClient client,
            string relayHost,
            int relayUdpPort,
            string v8RoomToken,
            CancellationToken ct,
            List<string> prePunchClientEndpoints = null)
        {
            string remoteTag = "v8-relay:" + (relayHost ?? "");
            if (client == null) return;
            if (!TryAcquirePreAuthSlot(remoteTag))
            {
                try { client.Close(); } catch { }
                return;
            }
            try
            {
                DisableSocketInheritance(client.Client);
                client.NoDelay = true;
                client.SendBufferSize = 524288;
                client.ReceiveBufferSize = 524288;
                BoBoUdpSocketUtil.TrySetTcpDscp(client.Client);
                ConfigureTcpKeepAlive(client);
            }
            catch
            {
                bool a1 = true;
                bool a2 = true;
                ReleasePreAuthSlot(remoteTag, ref a1);
                ReleaseTotalSlot(ref a2);
                try { client.Close(); } catch { }
                return;
            }
            await HandleClientAsync(client, remoteTag, ct, relayHost, relayUdpPort, v8RoomToken, prePunchClientEndpoints).ConfigureAwait(false);
        }

        private async Task HandleClientAsync(
            TcpClient tcp,
            string remoteIp,
            CancellationToken serverCt,
            string v8RelayHost = null,
            int v8RelayUdpPort = 0,
            string v8RoomToken = null,
            List<string> v8PrePunchEndpoints = null)
        {
            bool holdsPreAuthSlot = true;
            bool holdsTotalSlot = true;
            long acceptedTicks = Stopwatch.GetTimestamp();
            int isAuthorizedFlag = 0;
            var conn = new ActiveClientConnection(tcp);
            lock (activeConnections) { activeConnections.Add(conn); }

            BoBoSystemService.BoBoSecureDesktopBridge nativeHost = null;
            bool hostStarted = false;
            int lastLockNoticeTick = 0;
            bool streamNotifiedStarted = false;
            bool clientRequestedDisconnectLock = false;
            bool restoreHostAudioOnDisconnect = true;
            int activeMonitorIndex = 0;
            int appliedMon = 0;
            int appliedW = 0;
            int appliedH = 0;
            int appliedFps = 0;
            int appliedWireBps = 0;
            int lastReportedCapKbps = -1;
            bool clientAcceptsHevc = false;
            bool clientAcceptsChroma444 = false;
            bool useChroma444 = false;
            object chroma444Gate = new object();
            int lossless444InFlight = 0;
            bool lossless444NeedReset = false;
            bool lossless444WaitFull = false;
            Action<byte[], bool, int, int, uint> sendLossless444 = null;
            bool useHevc = false;
            var display = new SessionDisplay();
            int lastRecoveryKeyTick = 0;
            string clientNodeId = "";
            string clientDeviceCode = "";
            string clientName = remoteIp;
            string clientThumb = "";
            string sessionNonce = BoBoIdentityStore.GenerateRandomNonceHex(16);
            string activeFileId = "";
            string activeFileName = "";
            string activeFileTmpPath = "";
            string activeFileExpectedSha = "";
            long activeFileTotalBytes = 0;
            FileStream activeFileStream = null;
            FileTransferRecord activeFileRecord = null;
            int videoQueueDepth = 0;
            int audioQueueDepth = 0;
            int waitingForRecoveryKeyframe = 0;
            HostUdpSession activeUdpSession = null;
            CancellationTokenSource cursorPollCts = null;
            CancellationTokenSource hostClipboardCts = null;
            int hostClipboardSyncEnabled = 0;
            bool hostMutedActual = false;
            var hostClipboardGuard = new BoBoClipboardLoopGuard();
            CancellationTokenSource activeWriteOpCts = null;
            CancellationTokenRegistration activeWriteOpReg = default(CancellationTokenRegistration);
            BoBoAdaptiveBitrateController abrController = null;
            long lastRxTicks = Stopwatch.GetTimestamp();
            long lastActivityTicks = lastRxTicks;
            conn.OnFrameSent = delegate { Interlocked.Exchange(ref lastActivityTicks, Stopwatch.GetTimestamp()); };
            bool inputPausedForReconfigure = false;
            long tcpSentMediaBytesTotal = 0;
            conn.OnFrameWritten = delegate(BoBoPacketType fType, int frameWireBytes)
            {
                if (frameWireBytes > 0 &&
                    (fType == BoBoPacketType.VideoH264 ||
                     fType == BoBoPacketType.VideoHevc ||
                     fType == BoBoPacketType.AudioAdpcm ||
                     fType == BoBoPacketType.AudioAac))
                {
                    Interlocked.Add(ref tcpSentMediaBytesTotal, frameWireBytes);
                }
            };
            long prevTelSendSampleTicks = Stopwatch.GetTimestamp();
            long prevTelTcpBytes = 0;
            int cachedTcpSendKbps = -1;
            long wanPixelBudget = long.MaxValue;
            bool persistentPaired = false;
            EphemeralPeerGrant ephemGrant = null;
            bool clientSentDisconnect = false;

            try
            {
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(serverCt, conn.Token))
                using (var ssl = new SslStream(tcp.GetStream(), false))
                {
                    CancellationToken ct = linked.Token;
                    BoBoFrame? firstFrame;
                    using (var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    using (handshakeCts.Token.Register(delegate { try { tcp.Close(); } catch { } }))
                    {
                        handshakeCts.CancelAfter(8000);
                        await ssl.AuthenticateAsServerAsync(identity.Certificate, false, SslProtocols.Tls12, false).ConfigureAwait(false);
                        conn.AttachSsl(ssl);

                        // 1. Expect HELLO within 8 seconds (strict 64 KiB pre-auth payload cap)
                        firstFrame = await BoBoProtocol.ReadOneFrameAsync(ssl, handshakeCts.Token, BoBoProtocol.MaxPreAuthPayloadBytes).ConfigureAwait(false);
                    }
                    long helloNowTicks = Stopwatch.GetTimestamp();
                    Interlocked.Exchange(ref lastRxTicks, helloNowTicks);
                    Interlocked.Exchange(ref lastActivityTicks, helloNowTicks);
                    if (!firstFrame.HasValue || firstFrame.Value.Type != BoBoPacketType.ControlJson) return;
                    var hello = BoBoProtocol.ParseJsonPayload(firstFrame.Value.Payload);
                    if (hello == null || BoBoProtocol.GetStr(hello, "type", "") != "HELLO" ||
                        BoBoProtocol.GetStr(hello, "protocol", "") != BoBoProtocol.ProtocolMagic)
                    {
                        return;
                    }

                    clientNodeId = BoBoProtocol.GetStr(hello, "nodeId", "");
                    clientDeviceCode = BoBoProtocol.GetStr(hello, "deviceCode", "");
                    clientName = BoBoProtocol.GetStr(hello, "deviceName", remoteIp);
                    clientThumb = BoBoProtocol.GetStr(hello, "certThumbprint", "");
                    string clientCertDer = BoBoProtocol.GetStr(hello, "clientCertDer", "");
                    conn.PeerNodeId = clientNodeId;
                    conn.PeerThumbprint = clientThumb;

                    persistentPaired = identity.IsPersistentlyAuthorized(clientNodeId, clientThumb);
                    ephemGrant = null;
                    if (!persistentPaired) TryGetValidEphemeralGrant(clientNodeId, clientThumb, out ephemGrant);
                    bool peerPaired = persistentPaired || ephemGrant != null;
                    clientSentDisconnect = false;
                    // Require cryptographic proof-of-possession (AUTH_PROOF or signed PAIR_REQUEST) before any privileged command!
                    bool authorized = false;
                    // Defer BoBoSecureDesktopBridge / SYSTEM helper pipe usage until after cryptographic authentication.
                    List<BoBoMonitorDescriptor> monitors = GetCachedPreAuthMonitors();

                    var ack = new Dictionary<string, object>();
                    ack["type"] = "HELLO_ACK";
                    ack["protocol"] = BoBoProtocol.ProtocolMagic;
                    ack["protocolVersion"] = BoBoProtocol.ProtocolVersion;
                    ack["platform"] = BoBoProtocol.PlatformWindows;
                    ack["hostControlMode"] = BoBoProtocol.ControlModeFull;
                    ack["superDisplayVersion"] = BoBoDisplayState.Version;
                    ack["screenOrientation"] = 0;
                    ack["nodeId"] = identity.NodeId;
                    ack["deviceCode"] = identity.DeviceCode;
                    ack["deviceName"] = identity.DeviceName;
                    ack["certThumbprint"] = identity.CertThumbprint;
                    ack["version"] = AppUpdater.CurrentVersion;
                    ack["allowIncoming"] = allowIncomingControl && !backgroundIncomingBlocked;
                    ack["allowIncomingReason"] = !allowIncomingControl
                        ? "HOST_DISABLED"
                        : (backgroundIncomingBlocked ? "HOST_CLIENT_CLOSED" : "");
                    ack["authorized"] = peerPaired;
                    ack["sessionOnly"] = (!persistentPaired && ephemGrant != null);
                    ack["authChallenge"] = true;
                    ack["nonce"] = sessionNonce;
                    ack["monitors"] = BoBoProtocol.SerializeMonitors(monitors);
                    ack["lanIps"] = BoBoProtocol.GetLocalLanIpv4Addresses().ToArray();
                    ack["publicIpv6s"] = BoBoNatTraversal.GetLocalGlobalIpv6Addresses().ToArray();
                    ack["tailnetIps"] = BoBoEmbeddedTailnet.Default.GetSelfTailnetAddresses().ToArray();
                    string localMac = BoBoWakeOnLan.GetPrimaryLocalMacAddress();
                    if (!string.IsNullOrEmpty(localMac)) ack["macAddress"] = localMac;
                    ack["tcpPort"] = boundPort;
                    ack["udpPort"] = boundUdpPort;
                    ack["udpSupported"] = (boundUdpPort > 0);
                    await conn.SendJsonSafeAsync(ack, ct).ConfigureAwait(false);

                    // App-level dead-peer idle watchdog (1s ticks) + live encoder/wire throughput telemetry
                    Task _idleWatchdog = Task.Run(async delegate
                    {
                        long prevSampleTicks = Stopwatch.GetTimestamp();
                        long prevTotalBytes = 0;
                        while (!ct.IsCancellationRequested)
                        {
                            bool authedPreDelay = Volatile.Read(ref isAuthorizedFlag) != 0;
                            int pollDelayMs = authedPreDelay ? 1000 : Math.Min(250, Math.Max(50, PreAuthTotalTimeoutMs / 4));
                            try { await Task.Delay(pollDelayMs, ct).ConfigureAwait(false); } catch { break; }
                            long nowTicks = Stopwatch.GetTimestamp();
                            bool authedNow = Volatile.Read(ref isAuthorizedFlag) != 0;
                            if (!authedNow)
                            {
                                double totalPreAuthMs = (nowTicks - acceptedTicks) * 1000.0 / Stopwatch.Frequency;
                                if (totalPreAuthMs >= Math.Max(200, PreAuthTotalTimeoutMs))
                                {
                                    conn.ForceClose("pre-auth total timeout");
                                    break;
                                }
                            }
                            long lastRx = Interlocked.Read(ref lastRxTicks);
                            long lastAct = Interlocked.Read(ref lastActivityTicks);
                            if (ShouldCloseIdleHostSession(streamNotifiedStarted, authedNow, lastRx, lastAct, nowTicks, Stopwatch.Frequency))
                            {
                                conn.ForceClose("idle timeout");
                                break;
                            }
                            if (authedNow && hostStarted && streamNotifiedStarted && nativeHost != null && object.ReferenceEquals(activeStreamConn, conn))
                            {
                                nativeHost.EnsureHelperIfSecureDesktopLocked();
                                HostUdpSession uSnap = activeUdpSession;
                                if (uSnap != null && uSnap.TryDeactivateIfStale(nowTicks))
                                {
                                    if (abrController != null) nativeHost.SetBitrate(abrController.CurrentBitrateKbps);
                                    nativeHost.RequestKeyframe();
                                }
                                long curBytes = Interlocked.Read(ref tcpSentMediaBytesTotal)
                                    + (uSnap != null ? uSnap.TotalSentWireBytes : 0L);
                                long deltaBytes = curBytes - prevTotalBytes;
                                if (deltaBytes < 0) deltaBytes = 0;
                                double elapsedSec = (nowTicks - prevSampleTicks) / (double)Stopwatch.Frequency;
                                int measuredSendKbps = elapsedSec >= 0.25
                                    ? (int)Math.Round((deltaBytes * 8.0) / (elapsedSec * 1000.0))
                                    : 0;
                                prevSampleTicks = nowTicks;
                                prevTotalBytes = curBytes;

                                int actualEnc = nativeHost.ActualBitrateKbps;
                                if (actualEnc <= 0)
                                {
                                    int fallbackEnc = Volatile.Read(ref lastReportedCapKbps);
                                    actualEnc = fallbackEnc > 0 ? fallbackEnc : Volatile.Read(ref appliedWireBps);
                                }
                                var brStat = new Dictionary<string, object>();
                                brStat["type"] = "BITRATE_STATS";
                                brStat["targetBitrateKbps"] = abrController != null ? abrController.TargetBitrateKbps : Volatile.Read(ref appliedWireBps);
                                brStat["encoderBitrateKbps"] = actualEnc;
                                brStat["actualSendKbps"] = measuredSendKbps;
                                brStat["udpSendBufBytes"] = actualUdpSendBufBytes;
                                brStat["udpRecvBufBytes"] = actualUdpRecvBufBytes;
                                brStat["bandwidthLimited"] = (abrController != null && abrController.IsBandwidthLimited);
                                conn.SendJsonHighPriorityFireAndForget(brStat);
                            }
                        }
                    });

                    // 2. Main command & input loop (64 KiB pre-auth frame cap until authenticated)
                    while (!ct.IsCancellationRequested)
                    {
                        BoBoFrame? frameOpt = await BoBoProtocol.ReadOneFrameAsync(
                            ssl, ct, authorized ? 0 : BoBoProtocol.MaxPreAuthPayloadBytes).ConfigureAwait(false);
                        if (!frameOpt.HasValue) break;
                        long rxNowTicks = Stopwatch.GetTimestamp();
                        Interlocked.Exchange(ref lastRxTicks, rxNowTicks);
                        Interlocked.Exchange(ref lastActivityTicks, rxNowTicks);
                        BoBoFrame frame = frameOpt.Value;

                        if (frame.Type == BoBoPacketType.InputEvent)
                        {
                            if (authorized && allowIncomingControl && hostStarted && object.ReferenceEquals(activeStreamConn, conn))
                            {
                                bool trustActive = persistentPaired
                                    ? identity.IsPersistentlyAuthorized(clientNodeId, clientThumb)
                                    : (ephemGrant != null && ephemGrant.IsActive());
                                if (!trustActive)
                                {
                                    conn.SendSessionEndedAndClose("AUTH_REVOKED", "您的远程控制授权已被主机撤销", false);
                                    break;
                                }
                                BoBoInputPacket inp;
                                if (BoBoProtocol.ParseInputPayload(frame.Payload, out inp))
                                {
                                    bool pausedForSwitch = Volatile.Read(ref inputPausedForReconfigure);
                                    bool allowedDuringSwitch = inp.Kind == 6 || (inp.Kind == 5 && (inp.Flags & 1) == 0);
                                    if (!pausedForSwitch || allowedDuringSwitch)
                                    {
                                        nativeHost.InjectInput(activeMonitorIndex, inp);
                                        if (nativeHost.IsSecureDesktopBlockedWithoutService())
                                        {
                                            SendLockedServiceNoticeIfNeeded(conn, nativeHost, ref lastLockNoticeTick,
                                                "LOCK_SERVICE_NEEDED",
                                                "主机当前处于锁屏或 UAC 安全桌面，请先在主机「网络与内核 → 安装/修复锁屏服务」中启用后即可远控并解锁。");
                                        }
                                    }
                                }
                            }
                            continue;
                        }

                        if (frame.Type == BoBoPacketType.FileChunk)
                        {
                            if (authorized && activeFileStream != null)
                            {
                                bool peerTrustValid = persistentPaired
                                    ? identity.IsPersistentlyAuthorized(clientNodeId, clientThumb)
                                    : (ephemGrant != null && ephemGrant.IsFileAccessActive());
                                bool writeStillAllowed = allowIncomingControl && peerTrustValid &&
                                    (!persistentPaired || allowRemoteFileWrite);
                                if (!writeStillAllowed ||
                                    (activeWriteOpCts != null && activeWriteOpCts.IsCancellationRequested))
                                {
                                    try { activeFileStream.Flush(); activeFileStream.Dispose(); } catch { }
                                    activeFileStream = null;
                                    if ((!persistentPaired || !peerTrustValid) && !string.IsNullOrEmpty(activeFileTmpPath))
                                    {
                                        try { File.Delete(activeFileTmpPath); } catch { }
                                        activeFileTmpPath = "";
                                        if (activeFileRecord != null)
                                        {
                                            FileTransferRecord rmRec;
                                            fileTransferRecords.TryRemove(activeFileRecord.Key, out rmRec);
                                            activeFileRecord = null;
                                        }
                                    }
                                    if (activeWriteOpCts != null)
                                    {
                                        byte rmWrite;
                                        activeFileWriteOps.TryRemove(activeWriteOpCts, out rmWrite);
                                        try { activeWriteOpReg.Dispose(); } catch { }
                                        activeWriteOpReg = default(CancellationTokenRegistration);
                                        try { activeWriteOpCts.Dispose(); } catch { }
                                        activeWriteOpCts = null;
                                    }
                                    if (!peerTrustValid && persistentPaired)
                                    {
                                        conn.SendSessionEndedAndClose("AUTH_REVOKED", "您的远程控制授权已被主机撤销，文件传输已中止", false);
                                        break;
                                    }
                                    await SendErrorAsync(conn, "FILE_WRITE_DISABLED",
                                        !persistentPaired ? "临时协助会话已结束或文件权限已撤销，传输已中止。" : "被控端已关闭接收远程文件权限，传输已中止。",
                                        ct).ConfigureAwait(false);
                                    continue;
                                }
                                string tid;
                                long offset;
                                byte[] chunk;
                                if (BoBoProtocol.ParseFileChunkPayload(frame.Payload, out tid, out offset, out chunk) &&
                                    string.Equals(tid, activeFileId, StringComparison.Ordinal) &&
                                    chunk != null && chunk.Length > 0 &&
                                    chunk.Length <= BoBoProtocol.MaxFileChunkPayloadBytes &&
                                    offset >= 0 &&
                                    offset <= activeFileTotalBytes &&
                                    chunk.Length <= (activeFileTotalBytes - offset))
                                {
                                    if (activeFileStream.Position != offset) activeFileStream.Seek(offset, SeekOrigin.Begin);
                                    activeFileStream.Write(chunk, 0, chunk.Length);
                                }
                            }
                            continue;
                        }

                        if (frame.Type != BoBoPacketType.ControlJson) continue;
                        var msg = BoBoProtocol.ParseJsonPayload(frame.Payload);
                        if (msg == null) continue;
                        string msgType = BoBoProtocol.GetStr(msg, "type", "");

                        if (msgType == "PING")
                        {
                            // CRITICAL: NEVER await PONG on the read loop! Enqueue to high-priority send queue so
                            // incoming mouse/keyboard InputEvents are NEVER blocked behind video frames!
                            var pong = new Dictionary<string, object>();
                            pong["type"] = "PONG";
                            pong["ts"] = BoBoProtocol.GetLong(msg, "ts", 0);
                            conn.SendJsonHighPriorityFireAndForget(pong);
                            continue;
                        }

                        if (msgType == "AUTH_PROOF")
                        {
                            var authResp = new Dictionary<string, object>();
                            authResp["type"] = "AUTH_RESULT";
                            if (!allowIncomingControl || backgroundIncomingBlocked)
                            {
                                authResp["ok"] = false;
                                authResp["code"] = !allowIncomingControl ? "HOST_DISABLED" : "HOST_CLIENT_CLOSED";
                                authResp["error"] = !allowIncomingControl
                                    ? "对方当前关闭了「允许本机被控」，请在被控端 BoBo远程 中开启。"
                                    : "被控端客户端未打开（当前处于托盘静默状态且未开启后台无人值守被控），请先在主机打开 BoBo远程 窗口。";
                                await conn.SendJsonSafeAsync(authResp, ct).ConfigureAwait(false);
                                break;
                            }
                            string sigB64 = BoBoProtocol.GetStr(msg, "signature", "");
                            string proofCertDer = BoBoProtocol.GetStr(msg, "clientCertDer", clientCertDer);
                            bool stillAuthorizedPeer = persistentPaired
                                ? identity.IsPersistentlyAuthorized(clientNodeId, clientThumb)
                                : TryGetValidEphemeralGrant(clientNodeId, clientThumb, out ephemGrant);
                            bool verified = peerPaired && stillAuthorizedPeer
                                && BoBoIdentityStore.VerifyAuthChallenge(
                                proofCertDer, clientThumb, sessionNonce, identity.CertThumbprint, sigB64);
                            authResp["ok"] = verified;
                            if (!verified)
                            {
                                authResp["error"] = "客户端身份签名校验失败，已拒绝连接。";
                                await conn.SendJsonSafeAsync(authResp, ct).ConfigureAwait(false);
                                break;
                            }
                            authorized = true;
                            Volatile.Write(ref isAuthorizedFlag, 1);
                            ReleasePreAuthSlot(remoteIp, ref holdsPreAuthSlot);
                            if (nativeHost == null) nativeHost = new BoBoSystemService.BoBoSecureDesktopBridge();
                            await conn.SendJsonSafeAsync(authResp, ct).ConfigureAwait(false);
                            continue;
                        }

                        if (msgType == "PAIR_REQUEST")
                        {
                            var pairResp = new Dictionary<string, object>();
                            pairResp["type"] = "PAIR_RESULT";
                            if (!allowIncomingControl || backgroundIncomingBlocked)
                            {
                                pairResp["ok"] = false;
                                pairResp["code"] = !allowIncomingControl ? "HOST_DISABLED" : "HOST_CLIENT_CLOSED";
                                pairResp["error"] = !allowIncomingControl
                                    ? "对方当前关闭了「允许本机被控」，请在被控端 BoBo远程 中开启。"
                                    : "被控端客户端未打开（当前处于托盘静默状态且未开启后台无人值守被控），请先在主机打开 BoBo远程 窗口。";
                                await conn.SendJsonSafeAsync(pairResp, ct).ConfigureAwait(false);
                                break;
                            }

                            string proof = BoBoProtocol.GetStr(msg, "proof", "");
                            string authSig = BoBoProtocol.GetStr(msg, "authSig", "");
                            string pairCertDer = BoBoProtocol.GetStr(msg, "clientCertDer", clientCertDer);
                            bool sigOk = !string.IsNullOrWhiteSpace(clientNodeId) && BoBoIdentityStore.VerifyAuthChallenge(
                                pairCertDer, clientThumb, sessionNonce, identity.CertThumbprint, authSig);
                            bool matched = false;
                            bool pinInvalidated = false;
                            bool pairPersistTrust = true;
                            bool pairAllowFiles = true;
                            lock (pairGate)
                            {
                                if (activePairSession != null && !activePairSession.IsExpired)
                                {
                                    string expected = BoBoIdentityStore.ComputePinProof(
                                        activePairSession.Pin, sessionNonce, clientThumb, identity.CertThumbprint);
                                    if (sigOk && BoBoIdentityStore.FixedTimeEqualsHex(proof, expected))
                                    {
                                        matched = true;
                                        pairPersistTrust = activePairSession.PersistTrust;
                                        pairAllowFiles = activePairSession.AllowFileAccess;
                                        activePairSession = null; // One-time PIN consumed immediately
                                    }
                                    else
                                    {
                                        activePairSession.FailedAttempts++;
                                        if (activePairSession.FailedAttempts >= BoBoLocalPairSession.MaxFailedAttempts)
                                        {
                                            activePairSession = null;
                                            pinInvalidated = true;
                                        }
                                    }
                                }
                            }

                            if (!matched)
                            {
                                try { await Task.Delay(500, ct).ConfigureAwait(false); } catch { }
                                pairResp["ok"] = false;
                                pairResp["error"] = pinInvalidated
                                    ? "配对码连续输错次数过多，当前 4 位配对码已自动作废，请在被控端重新生成。"
                                    : (!sigOk ? "客户端证书签名校验失败，请升级两端 BoBo远程 至最新版本。" : "4 位配对码不正确或已失效。请确认被控端 BoBo远程 已生成最新配对码。");
                                await conn.SendJsonSafeAsync(pairResp, ct).ConfigureAwait(false);
                                break; // Close connection immediately on failed PAIR_REQUEST to prevent pipelined brute-force
                            }

                            var newPeer = new BoBoAuthorizedPeer
                            {
                                NodeId = clientNodeId,
                                DeviceCode = clientDeviceCode,
                                DeviceName = clientName,
                                CertThumbprint = clientThumb,
                                LastHost = remoteIp,
                                IsSessionOnly = !pairPersistTrust
                            };
                            if (pairPersistTrust)
                            {
                                if (!identity.AuthorizeOrUpdatePeer(newPeer))
                                {
                                    pairResp["ok"] = false;
                                    pairResp["error"] = "客户端证书与已配对记录不一致。请在被控端核对并移除对应旧授权。";
                                    await conn.SendJsonSafeAsync(pairResp, ct).ConfigureAwait(false);
                                    break;
                                }
                                persistentPaired = true;
                                ephemGrant = null;
                            }
                            else
                            {
                                BoBoAuthorizedPeer existingPersistent = identity.FindPeerByNodeId(clientNodeId);
                                if (existingPersistent != null &&
                                    !BoBoIdentityStore.FixedTimeEqualsHex(existingPersistent.CertThumbprint, clientThumb))
                                {
                                    pairResp["ok"] = false;
                                    pairResp["error"] = "客户端证书与已配对记录不一致。请在被控端核对并移除对应旧授权。";
                                    await conn.SendJsonSafeAsync(pairResp, ct).ConfigureAwait(false);
                                    break;
                                }
                                EphemeralPeerGrant prevGrant;
                                if (ephemeralGrants.TryGetValue(clientNodeId, out prevGrant) && prevGrant != null)
                                {
                                    prevGrant.Revoke();
                                }
                                var grant = new EphemeralPeerGrant
                                {
                                    NodeId = clientNodeId,
                                    CertThumbprint = clientThumb,
                                    DeviceName = clientName,
                                    AllowFileAccess = pairAllowFiles,
                                    StreamAttached = false,
                                    ExpiresUtc = DateTime.UtcNow.AddSeconds(180)
                                };
                                ephemeralGrants[clientNodeId] = grant;
                                persistentPaired = false;
                                ephemGrant = grant;
                            }
                            peerPaired = true;
                            authorized = true;
                            Volatile.Write(ref isAuthorizedFlag, 1);
                            ReleasePreAuthSlot(remoteIp, ref holdsPreAuthSlot);
                            if (nativeHost == null) nativeHost = new BoBoSystemService.BoBoSecureDesktopBridge();

                            pairResp["ok"] = true;
                            pairResp["hostName"] = identity.DeviceName;
                            pairResp["hostDeviceCode"] = identity.DeviceCode;
                            pairResp["sessionOnly"] = !pairPersistTrust;
                            pairResp["fileAccessAllowed"] = pairPersistTrust
                                ? (allowRemoteFileRead || allowRemoteFileWrite)
                                : pairAllowFiles;
                            await conn.SendJsonSafeAsync(pairResp, ct).ConfigureAwait(false);

                            Action<BoBoAuthorizedPeer> pairedEv = PeerPaired;
                            if (pairedEv != null) { try { pairedEv(newPeer); } catch { } }
                            continue;
                        }

                        if (msgType == "START_STREAM")
                        {
                            if (!allowIncomingControl || backgroundIncomingBlocked)
                            {
                                await SendErrorAsync(conn,
                                    !allowIncomingControl ? "HOST_DISABLED" : "HOST_CLIENT_CLOSED",
                                    !allowIncomingControl
                                        ? "对方当前已关闭「允许本机被控」。"
                                        : "被控端客户端未打开（当前处于托盘静默状态且未开启后台无人值守被控），请先在主机打开 BoBo远程 窗口。",
                                    ct).ConfigureAwait(false);
                                continue;
                            }
                            if (!authorized)
                            {
                                await SendErrorAsync(conn, "PAIR_REQUIRED", "尚未完成 BoBo 双端配对授权，请先输入被控端 4 位临时配对码。", ct).ConfigureAwait(false);
                                continue;
                            }

                            // Re-verify live persistent authorization so a revoked peer cannot start a stream or re-insert itself
                            if (persistentPaired)
                            {
                                if (!identity.IsPersistentlyAuthorized(clientNodeId, clientThumb))
                                {
                                    await SendErrorAsync(conn, "AUTH_REVOKED", "您的远程控制授权已被主机撤销，请重新配对。", ct).ConfigureAwait(false);
                                    break;
                                }
                                if (!string.IsNullOrEmpty(clientNodeId) && !string.IsNullOrEmpty(clientThumb))
                                {
                                    identity.AuthorizeOrUpdatePeer(new BoBoAuthorizedPeer
                                    {
                                        NodeId = clientNodeId,
                                        DeviceCode = clientDeviceCode,
                                        DeviceName = clientName,
                                        CertThumbprint = clientThumb,
                                        LastHost = remoteIp
                                    });
                                }
                            }
                            else if (!persistentPaired && ephemGrant != null)
                            {
                                bool attached = false;
                                lock (ephemGrant.Sync)
                                {
                                    if (!ephemGrant.Revoked && (ephemGrant.StreamAttached || DateTime.UtcNow < ephemGrant.ExpiresUtc))
                                    {
                                        ephemGrant.StreamAttached = true;
                                        attached = true;
                                    }
                                }
                                if (!attached)
                                {
                                    await SendErrorAsync(conn, "AUTH_REVOKED", "临时协助授权已失效，请在被控端重新生成 4 位配对码。", ct).ConfigureAwait(false);
                                    break;
                                }
                            }

                            int reqMon = BoBoProtocol.GetInt(msg, "monitorIndex", 0);
                            int reqW = BoBoProtocol.GetInt(msg, "width", 1920);
                            int reqH = BoBoProtocol.GetInt(msg, "height", 1080);
                            int reqFps = BoBoProtocol.GetInt(msg, "fps", 60);
                            int reqBps = BoBoProtocol.GetInt(msg, "bitrateKbps", 10000);
                            bool muteHost = BoBoProtocol.GetBool(msg, "muteHost", false);
                            bool requestPrivacy = BoBoProtocol.GetBool(msg, "requestPrivacy", false);
                            // Temporary assist sessions default clipboard auto-sync OFF until explicitly enabled per-session
                            bool reqClipboardSync = msg.ContainsKey("clipboardSync")
                                ? BoBoProtocol.GetBool(msg, "clipboardSync", persistentPaired)
                                : persistentPaired;
                            bool initialClipboardSync = persistentPaired && reqClipboardSync;
                            Volatile.Write(ref hostClipboardSyncEnabled, initialClipboardSync ? 1 : 0);
                            hostMutedActual = muteHost;
                            if (msg.ContainsKey("lockOnDisconnect"))
                                clientRequestedDisconnectLock = BoBoProtocol.GetBool(msg, "lockOnDisconnect", false);
                            if (msg.ContainsKey("restoreHostAudio"))
                                restoreHostAudioOnDisconnect = BoBoProtocol.GetBool(msg, "restoreHostAudio", true);
                            bool reqUdp = BoBoProtocol.GetBool(msg, "udpTransport", false);
                            string reqUdpCipher = BoBoProtocol.GetStr(msg, "udpCipher", "");
                            List<string> reqUdpCiphers = BoBoProtocol.ParseStringList(msg, "udpCiphers");
                            BoBoUdpCipherMode udpCipherMode =
                                (string.Equals(reqUdpCipher, "aes-128-gcm", StringComparison.OrdinalIgnoreCase) ||
                                 reqUdpCiphers.Contains("aes-128-gcm"))
                                ? BoBoUdpCipherMode.Aes128Gcm
                                : BoBoUdpCipherMode.Aes128CtrHmac;
                            bool interleavedFec = BoBoProtocol.GetBool(msg, "udpInterleavedFec", false);
                            bool rsFecNegotiated = BoBoProtocol.GetBool(msg, "udpRsFec", false);
                            bool udpNack = BoBoProtocol.GetBool(msg, "udpNack", false);
                            bool udpAudioRed = BoBoProtocol.GetBool(msg, "udpAudioRed", false);
                            List<string> reqAudioCodecs = BoBoProtocol.ParseStringList(msg, "audioCodecs");
                            bool clientAcceptsAac = false;
                            for (int ac = 0; ac < reqAudioCodecs.Count; ac++)
                            {
                                if (string.Equals(reqAudioCodecs[ac], "aac", StringComparison.OrdinalIgnoreCase))
                                {
                                    clientAcceptsAac = true;
                                    break;
                                }
                            }
                            bool clientNativeCursor = BoBoProtocol.GetBool(msg, "nativeLocalCursor", false);
                            bool cursorMetrics = BoBoProtocol.GetBool(msg, "cursorMetrics", false);
                            bool clientFreeMouse = BoBoProtocol.GetBool(msg, "freeMouse", true);
                            bool reqAutoBitrate = BoBoProtocol.GetBool(msg, "autoBitrate", true);
                            bool reqPreferHevc = BoBoProtocol.GetBool(msg, "preferHevc", false);
                            bool reqChroma444 = BoBoProtocol.GetBool(msg, "chroma444", false);
                            clientAcceptsChroma444 = reqChroma444 || BoBoProtocol.GetBool(msg, "supportsChroma444", false);
                            useChroma444 = reqChroma444 && clientAcceptsChroma444;
                            List<string> reqVideoCodecs = BoBoProtocol.ParseStringList(msg, "videoCodecs");
                            clientAcceptsHevc = false;
                            for (int vc = 0; vc < reqVideoCodecs.Count; vc++)
                            {
                                if (string.Equals(reqVideoCodecs[vc], "hevc", StringComparison.OrdinalIgnoreCase))
                                {
                                    clientAcceptsHevc = true;
                                    break;
                                }
                            }
                            useHevc = reqPreferHevc && clientAcceptsHevc && BoBoCoreInterop.IsHevcEncodeSupported();
                            string customStunHost = BoBoProtocol.GetStr(msg, "stunHost", "");
                            int customStunPort = BoBoProtocol.GetInt(msg, "stunPort", 0);

                            double initRttMs = 0.0;
                            object initRttObj;
                            if (msg.TryGetValue("initialRttMs", out initRttObj) && initRttObj != null)
                            {
                                try { initRttMs = Convert.ToDouble(initRttObj, CultureInfo.InvariantCulture); } catch { }
                            }

                            IPAddress remoteIpAddr;
                            bool isIpParsed = IPAddress.TryParse(remoteIp ?? "", out remoteIpAddr);
                            if (isIpParsed && remoteIpAddr.IsIPv4MappedToIPv6) remoteIpAddr = remoteIpAddr.MapToIPv4();
                            bool isVirtualTailnet = isIpParsed && BoBoEmbeddedTailnet.Default.IsKnownTailnetVirtualIp(remoteIpAddr);
                            bool isLoopbackTailnetProxy = isIpParsed && IsLoopbackTailnetProxy(
                                remoteIpAddr, BoBoEmbeddedTailnet.Default.IsRunning, clientNodeId, identity.NodeId);
                            bool isTruePrivateLan = isIpParsed && !isVirtualTailnet && !isLoopbackTailnetProxy &&
                                BoBoProtocol.IsPrivateLanIp(remoteIpAddr.ToString());
                            // Only physical private LAN or same-host loopback (<=18ms) is treated as gigabit LAN;
                            // public IPv6, CGNAT, and Tailscale (including local BoBoTsNet loopback proxy) always use WAN pacing.
                            bool isLanClient = isTruePrivateLan && (initRttMs <= 0.0 || initRttMs <= 18.0);
                            wanPixelBudget = isLanClient ? long.MaxValue :
                                (initRttMs > 110.0 ? 1920L * 1200L : 2880L * 1800L);

                            ActiveClientConnection supersededConn = null;
                            lock (streamOwnerGate)
                            {
                                if (ct.IsCancellationRequested || !allowIncomingControl) break;
                                ActiveClientConnection previous = activeStreamConn;
                                activeStreamConn = conn;
                                if (previous != null && !object.ReferenceEquals(previous, conn))
                                {
                                    supersededConn = previous;
                                    nativeHost.InjectInput(0, new BoBoInputPacket { Kind = 6 });
                                }
                                activeStreamRunning = true;
                                activePeerName = clientName;
                                streamNotifiedStarted = true;
                            }
                            if (supersededConn != null)
                            {
                                if (!string.IsNullOrEmpty(clientNodeId) &&
                                    string.Equals(supersededConn.PeerNodeId, clientNodeId, StringComparison.OrdinalIgnoreCase))
                                {
                                    // Same controller reconnecting: immediately close stale half-open socket without 180ms teardown overlap.
                                    supersededConn.ForceClose("reconnected by same peer");
                                }
                                else
                                {
                                    supersededConn.SendSessionEndedAndClose("SESSION_SUPERSEDED", "会话已被另一台主控端接管", false);
                                }
                            }
                            bool hostAutoPrivacy = false;
                            if (QueryAutoPrivacyEnabled != null)
                            {
                                try { hostAutoPrivacy = QueryAutoPrivacyEnabled(); } catch { hostAutoPrivacy = false; }
                            }
                            bool hostLockedAtStart = BoBoCoreInterop.IsCurrentSessionConfirmedLocked()
                                || !BoBoCoreInterop.IsInputDesktopAccessible();
                            bool wantPrivacyOnStart = requestPrivacy || hostAutoPrivacy;
                            bool actualPrivacyActive = false;
                            if (!hostLockedAtStart && wantPrivacyOnStart && PrivacyStateController != null && !ct.IsCancellationRequested)
                            {
                                try
                                {
                                    Task<bool> ctrlTask = PrivacyStateController(true);
                                    if (ctrlTask != null)
                                    {
                                        Task done = await Task.WhenAny(ctrlTask, Task.Delay(2500, ct)).ConfigureAwait(false);
                                        if (done == ctrlTask)
                                        {
                                            actualPrivacyActive = await ctrlTask.ConfigureAwait(false);
                                        }
                                    }
                                }
                                catch { actualPrivacyActive = false; }
                            }
                            else if (!hostLockedAtStart && QueryPrivacyState != null)
                            {
                                try { actualPrivacyActive = QueryPrivacyState(); } catch { }
                            }
                            // Notify the host's UI before starting capture (MainForm handles it asynchronously so START_STREAM never stalls on Winlogon).
                            lastSessionEndedUnexpectedly = false;
                            Action<bool, string, bool> sessEv = SessionStateChanged;
                            if (!ct.IsCancellationRequested && sessEv != null)
                            {
                                try { sessEv(true, clientName, wantPrivacyOnStart); } catch { }
                            }
                            if (!hostLockedAtStart && !actualPrivacyActive && QueryPrivacyState != null)
                            {
                                try { actualPrivacyActive = QueryPrivacyState(); } catch { }
                            }

                            List<BoBoMonitorDescriptor> initialMonitors = null;
                            lock (streamOwnerGate)
                            {
                                if (ct.IsCancellationRequested || !object.ReferenceEquals(activeStreamConn, conn)) break;
                                // The outgoing connection cannot restore another session's display; skip mode changes while locked on Winlogon.
                                if (!hostLockedAtStart)
                                    nativeHost.RestoreSuperDisplay();
                                initialMonitors = nativeHost.EnumerateMonitors();
                                activeMonitorIndex = FindMonitorIndex(initialMonitors, reqMon);
                                display.ViewportProtocol = BoBoProtocol.GetInt(msg, "superDisplayVersion", 0) >= BoBoDisplayState.Version;
                                display.SetRequestedStream(reqW, reqH);
                                display.ReadRequest(msg, "superDisplay");
                                display.UpdateDesktop(activeMonitorIndex, initialMonitors, nativeHost, reqFps, !hostLockedAtStart);
                                display.GetStreamSize(reqAutoBitrate ? wanPixelBudget : long.MaxValue, out reqW, out reqH);
                            }
                            reqMon = activeMonitorIndex;

                            if (cursorPollCts != null) { try { cursorPollCts.Cancel(); cursorPollCts.Dispose(); } catch { } cursorPollCts = null; }
                            if (hostClipboardCts != null) { try { hostClipboardCts.Cancel(); hostClipboardCts.Dispose(); } catch { } hostClipboardCts = null; }
                            if (activeUdpSession != null)
                            {
                                HostUdpSession oldU;
                                udpSessions.TryRemove(activeUdpSession.SessionId, out oldU);
                                activeUdpSession.Dispose();
                                activeUdpSession = null;
                            }
                            hostStarted = false;
                            nativeHost.StopHostSession();

                            abrController = new BoBoAdaptiveBitrateController(reqAutoBitrate, reqBps, reqFps, initRttMs, isLanClient);
                            int startBps = abrController.CurrentBitrateKbps;
                            int startEncBps = startBps;
                            int startFps = abrController.CurrentFps;
                            appliedMon = reqMon;
                            appliedW = reqW;
                            appliedH = reqH;
                            appliedFps = startFps;
                            appliedWireBps = startBps;
                            lastReportedCapKbps = -1;
                            bool hostCompositeCursor = !clientNativeCursor || !clientFreeMouse;
                            Interlocked.Exchange(ref videoQueueDepth, 0);
                            Interlocked.Exchange(ref audioQueueDepth, 0);
                            Interlocked.Exchange(ref waitingForRecoveryKeyframe, 0);

                            // Set up optional encrypted UDP+FEC fast-path if both host and client support it
                            uint udpSid = 0;
                            byte[] udpKeyBytes = null;
                            if (reqUdp && mediaUdp != null && boundUdpPort > 0)
                            {
                                udpSid = BoBoUdpCrypto.GenerateRandomSessionId();
                                udpKeyBytes = BoBoUdpCrypto.GenerateRandomKey32();
                                var uSess = new HostUdpSession(
                                    udpSid,
                                    udpKeyBytes,
                                    udpCipherMode,
                                    mediaUdp,
                                    startBps,
                                    interleavedFec,
                                    udpNack,
                                    delegate
                                    {
                                        Interlocked.Exchange(ref lastRxTicks, Stopwatch.GetTimestamp());
                                    },
                                    delegate(BoBoInputPacket inp)
                                    {
                                        if (!ct.IsCancellationRequested && allowIncomingControl && object.ReferenceEquals(activeStreamConn, conn))
                                        {
                                            bool pausedForSwitch = Volatile.Read(ref inputPausedForReconfigure);
                                            bool allowedDuringSwitch = inp.Kind == 6 || (inp.Kind == 5 && (inp.Flags & 1) == 0);
                                            if (!pausedForSwitch || allowedDuringSwitch)
                                            {
                                                nativeHost.InjectInput(Volatile.Read(ref activeMonitorIndex), inp);
                                                if (nativeHost.IsSecureDesktopBlockedWithoutService())
                                                {
                                                    SendLockedServiceNoticeIfNeeded(conn, nativeHost, ref lastLockNoticeTick,
                                                        "LOCK_SERVICE_NEEDED",
                                                        "主机当前处于锁屏或 UAC 安全桌面，请先在主机「网络与内核 → 安装/修复锁屏服务」中启用后即可远控并解锁。");
                                                }
                                            }
                                        }
                                    },
                                    delegate
                                    {
                                        BoBoSystemService.BoBoSecureDesktopBridge h = nativeHost;
                                        if (h != null && hostStarted) { try { h.RequestKeyframe(); } catch { } }
                                    },
                                    delegate(double rttMs, double lossPct, double jitterMs, int recvKbps)
                                    {
                                        BoBoAdaptiveBitrateController abr = abrController;
                                        BoBoSystemService.BoBoSecureDesktopBridge h = nativeHost;
                                        HostUdpSession curU = activeUdpSession;
                                        if (abr == null || h == null || !hostStarted) return;
                                        long telNow = Stopwatch.GetTimestamp();
                                        int actualSendKbps = curU != null ? curU.GetRecentSendKbps(telNow) : -1;
                                        int nextBps, nextFps;
                                        int effEnc;
                                        bool changed;
                                        double owdQueueMs = 0.0, owdTrendMs = 0.0;
                                        int maxBurstLen = 0;
                                        bool hasOwdNow = curU != null && curU.TryGetLatestOwdFeedback(out owdQueueMs, out owdTrendMs, out maxBurstLen);
                                        if (curU != null && (hasOwdNow || curU.IsV9FeedbackPeer))
                                        {
                                            var bweTel = new BoBoBweTelemetry
                                            {
                                                RttMs = rttMs,
                                                LossPct = lossPct,
                                                JitterMs = jitterMs,
                                                MeasuredRecvKbps = recvKbps,
                                                ActualSendKbps = actualSendKbps,
                                                HasOwdMetrics = hasOwdNow,
                                                OwdQueueMs = owdQueueMs,
                                                OwdTrendMs = owdTrendMs,
                                                MaxLossBurstLen = maxBurstLen,
                                                NowTicks = telNow
                                            };
                                            BoBoMediaAllocation v9Alloc;
                                            changed = abr.OnTelemetryV9(bweTel, reqW, reqH, !reqAutoBitrate || useChroma444, rsFecNegotiated, out nextBps, out nextFps, out v9Alloc);
                                            effEnc = curU.ApplyV9Allocation(v9Alloc);
                                        }
                                        else
                                        {
                                            changed = abr.OnTelemetry(rttMs, lossPct, jitterMs, recvKbps, actualSendKbps, telNow, out nextBps, out nextFps);
                                            effEnc = nextBps;
                                            if (curU != null) curU.ApplyWireBudget(ResolveRequestedWireBudgetKbps(abr, curU, nextBps), abr.CurrentSignal, out effEnc);
                                        }
                                        if (changed)
                                        {
                                            Volatile.Write(ref appliedWireBps, nextBps);
                                            Volatile.Write(ref appliedFps, nextFps);
                                            Volatile.Write(ref lastReportedCapKbps, effEnc);
                                            h.SetBitrate(effEnc);
                                            h.SetFps(nextFps);
                                            SendBitrateUpdated(conn, h, abr.TargetBitrateKbps, nextBps, effEnc, nextFps);
                                        }
                                        else if (curU != null)
                                        {
                                            int prevCap = Volatile.Read(ref lastReportedCapKbps);
                                            if (prevCap <= 0 || Math.Abs(effEnc - prevCap) >= Math.Max(150, prevCap / 10))
                                            {
                                                Volatile.Write(ref lastReportedCapKbps, effEnc);
                                                h.SetBitrate(effEnc);
                                            }
                                        }
                                    },
                                    delegate
                                    {
                                        NotifyAbrBackpressure(abrController, nativeHost, activeUdpSession, conn);
                                    },
                                    delegate(int promotedRank)
                                    {
                                        BoBoAdaptiveBitrateController abr = abrController;
                                        BoBoSystemService.BoBoSecureDesktopBridge h = nativeHost;
                                        HostUdpSession curU = activeUdpSession;
                                        if (promotedRank < 0)
                                        {
                                            // Explicit path switch to another WAN/relay/tailnet candidate: re-anchor BWE v9 RTT/OWD cleanly
                                            bool switchedLan = (-promotedRank) >= 60;
                                            isLanClient = switchedLan;
                                            wanPixelBudget = isLanClient ? long.MaxValue : (2880L * 1800L);
                                            if (curU != null && !switchedLan) curU.ResetNonLanWarmup();
                                            if (abr != null && h != null && hostStarted)
                                            {
                                                int sBps, sFps;
                                                bool sChanged = abr.OnPathSwitched(switchedLan, out sBps, out sFps);
                                                int effEnc = sBps;
                                                if (curU != null) curU.ApplyWireBudget(ResolveRequestedWireBudgetKbps(abr, curU, sBps), abr.CurrentSignal, out effEnc);
                                                if (sChanged)
                                                {
                                                    Volatile.Write(ref appliedWireBps, sBps);
                                                    Volatile.Write(ref appliedFps, sFps);
                                                    Volatile.Write(ref lastReportedCapKbps, effEnc);
                                                    h.SetBitrate(effEnc);
                                                    h.SetFps(sFps);
                                                    SendBitrateUpdated(conn, h, abr.TargetBitrateKbps, sBps, effEnc, sFps);
                                                }
                                            }
                                            return;
                                        }
                                        if (promotedRank < 40) return;
                                        bool promotedLan = (promotedRank >= 60);
                                        if (promotedLan) isLanClient = true;
                                        wanPixelBudget = isLanClient ? long.MaxValue : (2880L * 1800L);
                                        if (abr != null && h != null && hostStarted)
                                        {
                                            int pBps, pFps;
                                            bool pChanged = abr.OnDirectPathPromoted(promotedLan, out pBps, out pFps);
                                            int effEnc = pBps;
                                            if (curU != null) curU.ApplyWireBudget(ResolveRequestedWireBudgetKbps(abr, curU, pBps), abr.CurrentSignal, out effEnc);
                                            if (pChanged)
                                            {
                                                Volatile.Write(ref appliedWireBps, pBps);
                                                Volatile.Write(ref appliedFps, pFps);
                                                Volatile.Write(ref lastReportedCapKbps, effEnc);
                                                h.SetBitrate(effEnc);
                                                h.SetFps(pFps);
                                                SendBitrateUpdated(conn, h, abr.TargetBitrateKbps, pBps, effEnc, pFps);
                                            }
                                        }
                                    },
                                    isLanClient,
                                    delegate(int backlogMs)
                                    {
                                        BoBoSystemService.BoBoSecureDesktopBridge h = nativeHost;
                                        if (h != null && hostStarted) h.SetTransportBacklogMs(backlogMs);
                                    },
                                    isLoopbackTailnetProxy);
                                uSess.ConfigureRsFec(rsFecNegotiated);
                                uSess.ConfigureAudioRed(udpAudioRed);
                                uSess.ApplyWireBudget(ResolveRequestedWireBudgetKbps(abrController, uSess, startBps), abrController.CurrentSignal, out startEncBps);
                                lastReportedCapKbps = startEncBps;
                                activeUdpSession = uSess;
                                udpSessions[udpSid] = uSess;
                                if (!string.IsNullOrEmpty(v8RoomToken) && v8RelayUdpPort > 0 && !string.IsNullOrEmpty(v8RelayHost))
                                {
                                    try
                                    {
                                        IPAddress rIp;
                                        if (!IPAddress.TryParse(v8RelayHost, out rIp))
                                        {
                                            IPAddress[] addrs = Dns.GetHostAddresses(v8RelayHost);
                                            if (addrs != null && addrs.Length > 0) rIp = addrs[0];
                                        }
                                        if (rIp != null) uSess.ConfigureV8UdpRoom(new IPEndPoint(rIp, v8RelayUdpPort), v8RoomToken);
                                    }
                                    catch { }
                                }
                                List<BoBoUdpCandidate> clientInitCands = BoBoNatTraversal.ParseCandidatesFromKey(msg, "udpCandidates");
                                if (v8PrePunchEndpoints != null && v8PrePunchEndpoints.Count > 0)
                                {
                                    for (int pi = 0; pi < v8PrePunchEndpoints.Count; pi++)
                                    {
                                        string ph;
                                        int pp;
                                        string perr;
                                        if (!Engines.TryNormalizeHostAndPort(v8PrePunchEndpoints[pi], BoBoProtocol.DefaultUdpPort, out ph, out pp, out perr))
                                            continue;
                                        IPAddress pip;
                                        if (!IPAddress.TryParse(ph, out pip) || !BoBoNatTraversal.IsAllowedRemoteCandidateIp(pip))
                                            continue;
                                        string pkind = BoBoNatTraversal.IsPrivateLanIPv4(pip)
                                            ? BoBoUdpCandidate.KindLan
                                            : (pip.AddressFamily == AddressFamily.InterNetworkV6
                                                ? BoBoUdpCandidate.KindDirectIPv6
                                                : BoBoUdpCandidate.KindDirectIPv4);
                                        clientInitCands.Add(new BoBoUdpCandidate { Host = pip.ToString(), Port = pp, Kind = pkind });
                                    }
                                }
                                if (clientInitCands.Count > 0)
                                {
                                    uSess.UpdateRemoteCandidates(clientInitCands, ct);
                                }
                            }

                            string hostErr;
                            hostStarted = nativeHost.StartHostSession(
                                reqMon, reqW, reqH, startFps, startEncBps, muteHost,
                                hostCompositeCursor, clientAcceptsAac, useHevc,
                                delegate(byte[] h264, bool isKey, int w, int h, uint tsMs)
                                {
                                    if (ct.IsCancellationRequested) return;

                                    BoBoSystemService.BoBoSecureDesktopBridge curNh = nativeHost;
                                    bool isHevcFrame = (curNh != null && curNh.VideoCodec == BoBoCoreInterop.VideoCodecHevc);

                                    // Fast-path: encrypted UDP + adaptive XOR FEC (zero TCP Head-of-Line blocking!)
                                    HostUdpSession uSess = activeUdpSession;
                                    if (uSess != null && uSess.IsActivated)
                                    {
                                        uSess.SendVideoFrame(h264, isKey, w, h, tsMs, isHevcFrame);
                                        return;
                                    }

                                    // Optimized TCP+TLS fallback: dynamic FPS-scaled depth + pre-encode backlog gating + IDR recovery
                                    int curTcpFps = abrController != null ? abrController.CurrentFps : startFps;
                                    int tcpLimit = BoBoAdaptiveBitrateController.ComputeTcpQueueLimit(curTcpFps) + 2;
                                    int depth = Interlocked.Increment(ref videoQueueDepth);
                                    if (isKey)
                                    {
                                        if (depth > Math.Max(tcpLimit + 4, 8))
                                        {
                                            Interlocked.Decrement(ref videoQueueDepth);
                                            Interlocked.Exchange(ref waitingForRecoveryKeyframe, 1);
                                            NotifyAbrBackpressure(abrController, nativeHost, activeUdpSession, conn);
                                            return;
                                        }
                                        Interlocked.Exchange(ref waitingForRecoveryKeyframe, 0);
                                    }
                                    else
                                    {
                                        if (Volatile.Read(ref waitingForRecoveryKeyframe) != 0)
                                        {
                                            Interlocked.Decrement(ref videoQueueDepth);
                                            if (depth <= tcpLimit)
                                            {
                                                TryRequestDebouncedRecoveryKeyframe(ref lastRecoveryKeyTick, nativeHost, 400);
                                            }
                                            return;
                                        }
                                        if (depth > tcpLimit + 2)
                                        {
                                            Interlocked.Decrement(ref videoQueueDepth);
                                            Interlocked.Exchange(ref waitingForRecoveryKeyframe, 1);
                                            NotifyAbrBackpressure(abrController, nativeHost, activeUdpSession, conn);
                                            return;
                                        }
                                    }

                                    byte[] payload = BoBoProtocol.BuildVideoPayload(w, h, isKey, h264);
                                    int framePeriodMs = Math.Max(16, 1000 / Math.Max(15, curTcpFps));
                                    if (curNh != null)
                                    {
                                        int tcpBacklogMs = depth <= 1 ? 0 : Math.Min(600, depth * framePeriodMs);
                                        curNh.SetTransportBacklogMs(tcpBacklogMs);
                                    }
                                    conn.SendFrameFireAndForget(
                                        isHevcFrame ? BoBoPacketType.VideoHevc : BoBoPacketType.VideoH264,
                                        tsMs, payload, false, delegate
                                    {
                                        int rem = Interlocked.Decrement(ref videoQueueDepth);
                                        if (curNh != null)
                                        {
                                            int remMs = rem <= 1 ? 0 : Math.Min(600, rem * framePeriodMs);
                                            curNh.SetTransportBacklogMs(remMs);
                                        }
                                        if (rem <= 1 && Volatile.Read(ref waitingForRecoveryKeyframe) != 0)
                                        {
                                            TryRequestDebouncedRecoveryKeyframe(ref lastRecoveryKeyTick, nativeHost, 400);
                                        }
                                    });
                                },
                                delegate(byte[] audioBytes, int sr, int ch, int samples)
                                {
                                    if (ct.IsCancellationRequested) return;
                                    BoBoSystemService.BoBoSecureDesktopBridge nh = nativeHost;
                                    bool isAac = (nh != null && nh.AudioCodec == BoBoCoreInterop.AudioCodecAac);
                                    HostUdpSession uSess = activeUdpSession;
                                    if (uSess != null && uSess.IsActivated)
                                    {
                                        uSess.SendAudioFrame(sr, ch, samples, audioBytes, isAac);
                                        return;
                                    }
                                    // Prioritize tiny TCP audio ahead of bulk video keyframes & allow 12-pkt burst absorption
                                    int aDepth = Interlocked.Increment(ref audioQueueDepth);
                                    if (aDepth > 12)
                                    {
                                        Interlocked.Decrement(ref audioQueueDepth);
                                        return;
                                    }
                                    byte[] payload = BoBoProtocol.BuildAudioPayload(sr, ch, samples, audioBytes);
                                    conn.SendFrameFireAndForget(
                                        isAac ? BoBoPacketType.AudioAac : BoBoPacketType.AudioAdpcm,
                                        0, payload, true, delegate
                                    {
                                        Interlocked.Decrement(ref audioQueueDepth);
                                    });
                                },
                                out hostErr);

                            if (!hostStarted)
                            {
                                if (activeUdpSession != null)
                                {
                                    HostUdpSession rmU;
                                    udpSessions.TryRemove(activeUdpSession.SessionId, out rmU);
                                    activeUdpSession.Dispose();
                                    activeUdpSession = null;
                                }
                                await SendErrorAsync(conn, "ENGINE_FAILED", hostErr ?? "主机采编引擎启动失败。", ct).ConfigureAwait(false);
                                break;
                            }
                            nativeHost.SetRestoreAudioOnStop(restoreHostAudioOnDisconnect);
                            sendLossless444 = delegate(byte[] b444, bool isFull444, int w444, int h444, uint ts444)
                            {
                                if (ct.IsCancellationRequested || b444 == null || b444.Length == 0) return;
                                lock (chroma444Gate)
                                {
                                    if (!useChroma444 || ct.IsCancellationRequested) return;
                                    if (!isFull444 && lossless444WaitFull) return;
                                    if (lossless444InFlight > 0)
                                    {
                                        // Dropping a stateful 4:4:4 packet desyncs encoder/decoder canvases; reset once in-flight TCP finishes.
                                        lossless444WaitFull = true;
                                        lossless444NeedReset = true;
                                        return;
                                    }
                                    if (isFull444) lossless444WaitFull = false;
                                    lossless444InFlight++;
                                }
                                byte[] p444 = BoBoProtocol.BuildVideoPayload(w444, h444, isFull444, b444);
                                conn.SendFrameFireAndForget(BoBoPacketType.VideoLossless444, ts444, p444, false, delegate
                                {
                                    bool triggerReset = false;
                                    lock (chroma444Gate)
                                    {
                                        if (lossless444InFlight > 0) lossless444InFlight--;
                                        if (lossless444InFlight == 0 && lossless444NeedReset && useChroma444 && !ct.IsCancellationRequested)
                                        {
                                            lossless444NeedReset = false;
                                            triggerReset = true;
                                        }
                                    }
                                    if (triggerReset)
                                    {
                                        Task.Run(delegate
                                        {
                                            lock (chroma444Gate)
                                            {
                                                if (useChroma444 && !ct.IsCancellationRequested && nativeHost != null && sendLossless444 != null)
                                                {
                                                    try { nativeHost.SetChroma444(true, sendLossless444); } catch { }
                                                }
                                            }
                                        });
                                    }
                                });
                            };
                            lock (chroma444Gate)
                            {
                                if (useChroma444)
                                {
                                    lossless444NeedReset = false;
                                    lossless444WaitFull = false;
                                    nativeHost.SetChroma444(true, sendLossless444);
                                }
                            }

                            // Bidirectional PC-to-PC clipboard watcher (Host -> Client): polls 1-microsecond sequence number
                            // every 350ms with zero clipboard locking until the host user actually presses Ctrl+C.
                            Func<Task<BoBoClipboardSnapshot>> cbSnapQuery = QueryHostClipboardSnapshot;
                            if (cbSnapQuery != null)
                            {
                                hostClipboardCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                CancellationToken hcCt = hostClipboardCts.Token;
                                uint initSeq = BoBoClipboardSyncHelper.QueryClipboardSequence();
                                Task _hcb = Task.Run(async delegate
                                {
                                    uint lastSeq = initSeq;
                                    while (!hcCt.IsCancellationRequested && hostStarted)
                                    {
                                        try
                                        {
                                            await Task.Delay(350, hcCt).ConfigureAwait(false);
                                            if (hcCt.IsCancellationRequested || !hostStarted || !allowIncomingControl ||
                                                !object.ReferenceEquals(activeStreamConn, conn)) break;
                                            uint seqNow = BoBoClipboardSyncHelper.QueryClipboardSequence();
                                            if (Volatile.Read(ref hostClipboardSyncEnabled) == 0)
                                            {
                                                // Keep sequence synced while paused so items copied during pause never leak on resume
                                                if (seqNow != 0u) lastSeq = seqNow;
                                                continue;
                                            }
                                            if (seqNow == 0u || seqNow == lastSeq) continue;
                                            lastSeq = seqNow;
                                            BoBoClipboardSnapshot snap = await cbSnapQuery().ConfigureAwait(false);
                                            if (snap == null || string.IsNullOrEmpty(snap.Digest)) continue;
                                            if (!hostClipboardGuard.ShouldForwardLocal(snap.Digest, Stopwatch.GetTimestamp())) continue;
                                            if (snap.IsImage)
                                            {
                                                if (snap.PngBytes != null && snap.PngBytes.Length > 0 &&
                                                    snap.PngBytes.Length <= BoBoClipboardSyncHelper.MaxClipboardPngBytes)
                                                {
                                                    var imgMsg = new Dictionary<string, object>();
                                                    imgMsg["type"] = "CLIPBOARD_IMAGE";
                                                    imgMsg["pngBase64"] = Convert.ToBase64String(snap.PngBytes);
                                                    conn.SendJsonHighPriorityFireAndForget(imgMsg);
                                                }
                                            }
                                            else if (!string.IsNullOrEmpty(snap.Text) &&
                                                     snap.Text.Length <= BoBoClipboardSyncHelper.MaxClipboardTextChars)
                                            {
                                                var txtMsg = new Dictionary<string, object>();
                                                txtMsg["type"] = "CLIPBOARD_TEXT";
                                                txtMsg["text"] = snap.Text;
                                                txtMsg["injectUnicode"] = false;
                                                conn.SendJsonHighPriorityFireAndForget(txtMsg);
                                            }
                                        }
                                        catch { break; }
                                    }
                                });
                            }

                            List<BoBoMonitorDescriptor> curMons = (!hostLockedAtStart && display.Active) || initialMonitors == null || initialMonitors.Count == 0
                                ? nativeHost.EnumerateMonitors()
                                : initialMonitors;
                            var started = new Dictionary<string, object>();
                            started["type"] = "STREAM_STARTED";
                            started["width"] = reqW;
                            started["height"] = reqH;
                            started["fps"] = startFps;
                            started["bitrateKbps"] = startBps;
                            started["targetBitrateKbps"] = abrController.TargetBitrateKbps;
                            int actualStartedEnc = nativeHost.ActualBitrateKbps;
                            started["encoderBitrateKbps"] = actualStartedEnc > 0 ? actualStartedEnc : startEncBps;
                            started["udpSendBufBytes"] = actualUdpSendBufBytes;
                            started["udpRecvBufBytes"] = actualUdpRecvBufBytes;
                            started["monitorIndex"] = reqMon;
                            started["superDisplayActive"] = display.Active;
                            started["superDisplayNativeMatch"] = display.NativeMatch;
                            if (display.NativeDesktopWidth > 0 && display.NativeDesktopHeight > 0)
                            {
                                started["nativeDesktopWidth"] = display.NativeDesktopWidth;
                                started["nativeDesktopHeight"] = display.NativeDesktopHeight;
                            }
                            display.WriteViewportState(started);
                            started["platform"] = BoBoProtocol.PlatformWindows;
                            started["hostControlMode"] = BoBoProtocol.ControlModeFull;
                            started["hostCursorComposited"] = hostCompositeCursor;
                            started["privacyActive"] = actualPrivacyActive;
                            started["clipboardSync"] = (Volatile.Read(ref hostClipboardSyncEnabled) != 0);
                            started["hostMuted"] = hostMutedActual;
                            started["sessionOnly"] = !persistentPaired;
                            started["videoCodec"] = useHevc ? "hevc" : "h264";
                            started["audioCodec"] = nativeHost.AudioCodec == BoBoCoreInterop.AudioCodecAac ? "aac" : "adpcm";
                            started["lockServiceActive"] = nativeHost.IsUsingSystemHelper;
                            started["monitors"] = BoBoProtocol.SerializeMonitors(curMons);
                            int curDispScale = nativeHost.GetDisplayScale(reqMon);
                            if (curDispScale > 0) started["displayScalePercent"] = curDispScale;
                            int curDispHz = nativeHost.GetMonitorRefreshHz(reqMon);
                            if (curDispHz > 0) started["hostDisplayHz"] = curDispHz;
                            if (activeUdpSession != null && udpKeyBytes != null)
                            {
                                started["udpPort"] = boundUdpPort;
                                if (BoBoEmbeddedTailnet.Default.IsRunning)
                                {
                                    started["tsnetUdpPort"] = BoBoProtocol.DefaultUdpPort;
                                }
                                started["udpSessionId"] = (long)udpSid;
                                started["udpKey"] = Convert.ToBase64String(udpKeyBytes);
                                started["udpCipher"] = udpCipherMode == BoBoUdpCipherMode.Aes128Gcm ? "aes-128-gcm" : "aes-128-ctr-hmac";
                                started["udpNack"] = udpNack;
                                started["udpQualityRouting"] = true;
                                Array.Clear(udpKeyBytes, 0, udpKeyBytes.Length);
                                if (boundUdpPort > 0)
                                {
                                    List<BoBoUdpCandidate> initHostCands = BoBoNatTraversal.GatherLocalCandidates(boundUdpPort, null, false);
                                    if (initHostCands.Count > 0)
                                    {
                                        started["udpCandidates"] = BoBoNatTraversal.ToProtocolObjects(initHostCands);
                                    }
                                }
                            }
                            await conn.SendJsonSafeAsync(started, ct).ConfigureAwait(false);
                            // Start cursor polling AFTER STREAM_STARTED so startup RPCs never contend on the helper pipe,
                            // and throttle Winlogon/locked polling to ~8Hz (120ms) instead of 30Hz.
                            if (clientNativeCursor && !ct.IsCancellationRequested)
                            {
                                cursorPollCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                CancellationToken cpCt = cursorPollCts.Token;
                                Task _cp = Task.Run(async delegate
                                {
                                    int lastShape = -1;
                                    int lastWidth = 0, lastHeight = 0;
                                    bool sentOverUdp = false;
                                    long lastSend = 0;
                                    uint seq = 0;
                                    while (!cpCt.IsCancellationRequested)
                                    {
                                        try
                                        {
                                            int width, height;
                                            bool desktopAccessible = BoBoCoreInterop.IsInputDesktopAccessible();
                                            bool sessionLocked = BoBoCoreInterop.IsCurrentSessionConfirmedLocked();
                                            int shape = nativeHost.GetHostCursorInfo(activeMonitorIndex, out width, out height);
                                            if (!cursorMetrics) width = height = 0;
                                            HostUdpSession uSess = activeUdpSession;
                                            bool useUdp = uSess != null && uSess.IsActivated;
                                            long now = Stopwatch.GetTimestamp();
                                            if (shape != lastShape || width != lastWidth || height != lastHeight || useUdp != sentOverUdp ||
                                                (useUdp && now - lastSend >= Stopwatch.Frequency))
                                            {
                                                lastShape = shape;
                                                lastWidth = width;
                                                lastHeight = height;
                                                sentOverUdp = useUdp;
                                                lastSend = now;
                                                byte[] payload = width > 0 && height > 0
                                                    ? new byte[] { (byte)shape, (byte)width, (byte)height }
                                                    : new byte[] { (byte)shape };
                                                if (useUdp) uSess.SendCursorShape(payload);
                                                else conn.SendFrameFireAndForget(BoBoPacketType.CursorShape, ++seq, payload, true, null);
                                            }
                                            await Task.Delay((desktopAccessible && !sessionLocked) ? 12 : 120, cpCt).ConfigureAwait(false);
                                        }
                                        catch { break; }
                                    }
                                });
                            }
                            if (nativeHost.IsSecureDesktopBlockedWithoutService())
                            {
                                SendLockedServiceNoticeIfNeeded(conn, nativeHost, ref lastLockNoticeTick,
                                    "LOCK_SERVICE_NEEDED",
                                    "主机当前处于锁屏或 UAC 安全桌面，请先在主机「网络与内核 → 安装/修复锁屏服务」中启用后即可远控并解锁。");
                            }
                            if (activeUdpSession != null && mediaUdp != null && boundUdpPort > 0)
                            {
                                HostUdpSession leaseOwner = activeUdpSession;
                                UdpClient curMediaUdp = mediaUdp;
                                int curUdpPort = boundUdpPort;
                                string sHost = customStunHost;
                                int sPort = customStunPort;
                                Task _candTask = Task.Run(async delegate
                                {
                                    try
                                    {
                                        Task<BoBoNatTraversal.StunDualProbeResult> stunTask = null;
                                        try
                                        {
                                            var stunServers = BoBoNatTraversal.BuildDefaultStunServers(sHost, sPort);
                                            stunTask = hostStunSession.ProbeDualStackAsync(curMediaUdp.Client, stunServers, 900, ct);
                                        }
                                        catch { }
                                        Task<BoBoNatTraversal.RouterPortMappingLease> mapTask = BoBoNatTraversal.TryAcquireRouterPortLeaseAsync(curUdpPort, 750, ct);
                                        BoBoNatTraversal.StunDualProbeResult stunRes = null;
                                        BoBoNatTraversal.RouterPortMappingLease routerLease = null;
                                        if (stunTask != null)
                                        {
                                            try { stunRes = await stunTask.ConfigureAwait(false); } catch { }
                                        }
                                        try { routerLease = await mapTask.ConfigureAwait(false); } catch { }
                                        if (routerLease != null) leaseOwner.AttachRouterLease(routerLease);
                                        if (ct.IsCancellationRequested || !object.ReferenceEquals(activeStreamConn, conn)) return;

                                        var mappedList = stunRes != null ? stunRes.AllEndpoints() : new List<IPEndPoint>();
                                        if (routerLease != null && routerLease.ExternalEndPoint != null) mappedList.Add(routerLease.ExternalEndPoint);
                                        bool symHint = stunRes != null && stunRes.IsSymmetricIPv4;
                                        int delta = stunRes != null ? stunRes.ObservedPortDelta : 0;
                                        List<BoBoUdpCandidate> cands = BoBoNatTraversal.GatherLocalCandidates(curUdpPort, mappedList, symHint, delta);
                                        if (cands.Count > 0)
                                        {
                                            var candMsg = new Dictionary<string, object>();
                                            candMsg["type"] = "UDP_CANDIDATES";
                                            candMsg["candidates"] = BoBoNatTraversal.ToProtocolObjects(cands);
                                            conn.SendJsonHighPriorityFireAndForget(candMsg);
                                        }
                                    }
                                    catch { }
                                });
                            }
                            continue;
                        }

                        if (!authorized)
                        {
                            await SendErrorAsync(conn, "PAIR_REQUIRED", "未授权会话，拒绝执行控制命令。", ct).ConfigureAwait(false);
                            continue;
                        }

                        if (msgType == "RECONFIGURE" && hostStarted && allowIncomingControl)
                        {
                            var ackCfg = new Dictionary<string, object>();
                            lock (streamOwnerGate)
                            {
                                if (!object.ReferenceEquals(activeStreamConn, conn) || ct.IsCancellationRequested) break;
                                int reqId = BoBoProtocol.GetInt(msg, "requestId", 0);
                                int prevMon = appliedMon;
                                int prevW = appliedW;
                                int prevH = appliedH;
                                int prevFps = appliedFps;
                                int prevWireBps = appliedWireBps;
                                bool prevAuto = abrController.AutoEnabled;
                                bool prevPreserveNative = display.PreserveNativeResolution;
                                bool prevPreserveTier = display.PreserveTierResolution;
                                bool prevSuperActive = display.Active;

                                int reqMon = BoBoProtocol.GetInt(msg, "monitorIndex", activeMonitorIndex);
                                int reqW = BoBoProtocol.GetInt(msg, "width", display.RequestedWidth);
                                int reqH = BoBoProtocol.GetInt(msg, "height", display.RequestedHeight);
                                int reqFps = BoBoProtocol.GetInt(msg, "fps", abrController.CurrentFps);
                                int reqBps = BoBoProtocol.GetInt(msg, "bitrateKbps", abrController.CurrentBitrateKbps);
                                bool reqAuto = BoBoProtocol.GetBool(msg, "autoBitrate", abrController.AutoEnabled);
                                if (msg.ContainsKey("superDisplay"))
                                {
                                    if (msg.ContainsKey("clientWidth") && msg.ContainsKey("clientHeight"))
                                        display.ReadRequest(msg, "superDisplay");
                                    else
                                        display.Active = BoBoProtocol.GetBool(msg, "superDisplay", display.Active)
                                            && display.ViewportWidth >= 320 && display.ViewportHeight >= 240;
                                }
                                if (msg.ContainsKey("preserveNativeResolution"))
                                {
                                    display.PreserveNativeResolution = BoBoProtocol.GetBool(msg, "preserveNativeResolution", false);
                                }
                                if (msg.ContainsKey("preserveTierResolution"))
                                {
                                    display.PreserveTierResolution = BoBoProtocol.GetBool(msg, "preserveTierResolution", false);
                                }
                                bool? targetHevc = null;
                                string noticeText = "";
                                if (msg.ContainsKey("preferHevc"))
                                {
                                    bool reqHevc = BoBoProtocol.GetBool(msg, "preferHevc", useHevc);
                                    if (reqHevc && (!clientAcceptsHevc || !BoBoCoreInterop.IsHevcEncodeSupported()))
                                    {
                                        targetHevc = false;
                                        noticeText = "当前设备或主控不支持硬件 HEVC 编码，已保持 H.264。";
                                    }
                                    else
                                    {
                                        targetHevc = reqHevc;
                                    }
                                }

                                abrController.UpdateTarget(reqAuto, reqBps, reqFps);
                                reqBps = abrController.CurrentBitrateKbps;
                                reqFps = abrController.CurrentFps;
                                display.SetRequestedStream(reqW, reqH);

                                List<BoBoMonitorDescriptor> currentMonitors = nativeHost.EnumerateMonitors();
                                reqMon = FindMonitorIndex(currentMonitors, reqMon);
                                bool switchingMonitor = (reqMon != activeMonitorIndex);
                                int hostHz = 0;
                                HostUdpSession curU = activeUdpSession;
                                bool reconfigOk = false;
                                if (switchingMonitor) Volatile.Write(ref inputPausedForReconfigure, true);
                                try
                                {
                                    if (switchingMonitor)
                                    {
                                        nativeHost.InjectInput(activeMonitorIndex, new BoBoInputPacket { Kind = 6 });
                                        nativeHost.RestoreSuperDisplay();
                                        currentMonitors = nativeHost.EnumerateMonitors();
                                        reqMon = FindMonitorIndex(currentMonitors, reqMon);
                                        display.UpdateDesktop(reqMon, currentMonitors, nativeHost, reqFps);
                                    }
                                    else if (display.PreserveNativeResolution != prevPreserveNative ||
                                             display.PreserveTierResolution != prevPreserveTier ||
                                             display.Active != prevSuperActive ||
                                             reqFps != appliedFps ||
                                             (display.Active && display.DesktopWidth <= 0))
                                    {
                                        display.UpdateDesktop(reqMon, currentMonitors, nativeHost, reqFps);
                                    }
                                    display.GetStreamSize(reqAuto ? wanPixelBudget : long.MaxValue, out reqW, out reqH);

                                    hostHz = nativeHost.GetMonitorRefreshHz(reqMon);
                                    int effFps = (hostHz >= 30 && reqFps > Math.Max(60, hostHz)) ? Math.Max(60, hostHz) : reqFps;
                                    if (effFps != reqFps)
                                    {
                                        string fpsMsg = "被控端显示器物理刷新率为 " + hostHz + "Hz，当前最高按 " + effFps + " 帧输出";
                                        noticeText = string.IsNullOrEmpty(noticeText) ? fpsMsg : (noticeText + " · " + fpsMsg);
                                        abrController.UpdateTarget(reqAuto, reqBps, effFps);
                                        reqBps = abrController.CurrentBitrateKbps;
                                        reqFps = abrController.CurrentFps;
                                    }

                                    int effEncBps = reqBps;
                                    if (curU != null)
                                    {
                                        if (reqBps > prevWireBps && reqBps > 20000) curU.ResetNonLanWarmup();
                                        curU.ApplyWireBudget(ResolveRequestedWireBudgetKbps(abrController, curU, reqBps), abrController.CurrentSignal, out effEncBps);
                                    }
                                    reconfigOk = nativeHost.Reconfigure(reqMon, reqW, reqH, reqFps, effEncBps, targetHevc);
                                    if (reconfigOk)
                                    {
                                        Volatile.Write(ref activeMonitorIndex, reqMon);
                                        appliedMon = reqMon;
                                        appliedW = reqW;
                                        appliedH = reqH;
                                        appliedFps = reqFps;
                                        appliedWireBps = reqBps;
                                        lastReportedCapKbps = effEncBps;
                                        if (targetHevc.HasValue) useHevc = targetHevc.Value;
                                        if (msg.ContainsKey("chroma444"))
                                        {
                                            bool want444 = BoBoProtocol.GetBool(msg, "chroma444", useChroma444);
                                            lock (chroma444Gate)
                                            {
                                                useChroma444 = want444 && clientAcceptsChroma444;
                                                lossless444NeedReset = false;
                                                lossless444WaitFull = false;
                                                nativeHost.SetChroma444(useChroma444, useChroma444 ? sendLossless444 : null);
                                            }
                                        }
                                        ackCfg["ok"] = true;
                                        if (!string.IsNullOrEmpty(noticeText)) ackCfg["notice"] = noticeText;
                                    }
                                    else
                                    {
                                        // Roll back logical target so client state stays honest when reconfigure times out or fails
                                        Volatile.Write(ref activeMonitorIndex, prevMon);
                                        abrController.UpdateTarget(prevAuto, prevWireBps, prevFps);
                                        display.Active = prevSuperActive;
                                        display.PreserveNativeResolution = prevPreserveNative;
                                        display.PreserveTierResolution = prevPreserveTier;
                                        display.SetRequestedStream(prevW, prevH);
                                        if (switchingMonitor || display.Active || display.PreserveNativeResolution != prevPreserveNative || display.PreserveTierResolution != prevPreserveTier)
                                        {
                                            display.UpdateDesktop(prevMon, nativeHost.EnumerateMonitors(), nativeHost, prevFps);
                                        }
                                        int revertEnc = prevWireBps;
                                        if (curU != null) curU.ApplyWireBudget(ResolveRequestedWireBudgetKbps(abrController, curU, prevWireBps), abrController.CurrentSignal, out revertEnc);
                                        reqMon = prevMon;
                                        reqW = prevW;
                                        reqH = prevH;
                                        reqFps = prevFps;
                                        reqBps = prevWireBps;
                                        hostHz = nativeHost.GetMonitorRefreshHz(prevMon);
                                        ackCfg["ok"] = false;
                                        ackCfg["error"] = "采编配置切换超时或失败，已保持当前参数";
                                    }
                                }
                                finally
                                {
                                    if (switchingMonitor) Volatile.Write(ref inputPausedForReconfigure, false);
                                }

                                ackCfg["type"] = "RECONFIGURED";
                                if (reqId > 0) ackCfg["requestId"] = reqId;
                                ackCfg["monitorIndex"] = reqMon;
                                ackCfg["width"] = reqW;
                                ackCfg["height"] = reqH;
                                ackCfg["fps"] = reqFps;
                                if (hostHz > 0) ackCfg["hostDisplayHz"] = hostHz;
                                int curScaleAfterCfg = nativeHost.GetDisplayScale(reqMon);
                                if (curScaleAfterCfg > 0) ackCfg["displayScalePercent"] = curScaleAfterCfg;
                                ackCfg["bitrateKbps"] = reqBps;
                                ackCfg["targetBitrateKbps"] = abrController.TargetBitrateKbps;
                                int actualEnc = nativeHost.ActualBitrateKbps;
                                ackCfg["encoderBitrateKbps"] = actualEnc > 0 ? actualEnc : lastReportedCapKbps;
                                ackCfg["videoCodec"] = (nativeHost.VideoCodec == BoBoCoreInterop.VideoCodecHevc) ? "hevc" : "h264";
                                ackCfg["chroma444"] = useChroma444;
                                ackCfg["superDisplayActive"] = display.Active;
                                ackCfg["superDisplayNativeMatch"] = display.NativeMatch;
                                if (display.NativeDesktopWidth > 0 && display.NativeDesktopHeight > 0)
                                {
                                    ackCfg["nativeDesktopWidth"] = display.NativeDesktopWidth;
                                    ackCfg["nativeDesktopHeight"] = display.NativeDesktopHeight;
                                }
                                display.WriteViewportState(ackCfg);
                            }
                            conn.SendJsonHighPriorityFireAndForget(ackCfg);
                            continue;
                        }

                        if (msgType == "SET_CURSOR_MODE" && hostStarted && allowIncomingControl)
                        {
                            bool composite = BoBoProtocol.GetBool(msg, "composite", true);
                            nativeHost.SetCompositeCursor(composite);
                            var ackCm = new Dictionary<string, object>();
                            ackCm["type"] = "CURSOR_MODE_STATE";
                            ackCm["hostCursorComposited"] = composite;
                            conn.SendJsonHighPriorityFireAndForget(ackCm);
                            continue;
                        }

                        if (msgType == "TELEMETRY" && hostStarted && allowIncomingControl)
                        {
                            double rttMs = 0.0;
                            double lossPct = 0.0;
                            int recvKbps = 0;
                            object rv;
                            if (msg.TryGetValue("rttMs", out rv) && rv != null)
                                try { rttMs = Convert.ToDouble(rv, CultureInfo.InvariantCulture); } catch { }
                            object lv;
                            if (msg.TryGetValue("lossPct", out lv) && lv != null)
                                try { lossPct = Convert.ToDouble(lv, CultureInfo.InvariantCulture); } catch { }
                            object rkv;
                            if (msg.TryGetValue("recvKbps", out rkv) && rkv != null)
                                try { recvKbps = Math.Max(0, Convert.ToInt32(rkv, CultureInfo.InvariantCulture)); } catch { }

                            if (abrController != null)
                            {
                                long telNow = Stopwatch.GetTimestamp();
                                long curTcpBytes = Interlocked.Read(ref tcpSentMediaBytesTotal);
                                double telElapsed = (telNow - prevTelSendSampleTicks) / (double)Stopwatch.Frequency;
                                if (telElapsed >= 0.20)
                                {
                                    long dBytes = curTcpBytes - prevTelTcpBytes;
                                    if (dBytes < 0) dBytes = 0;
                                    cachedTcpSendKbps = (int)Math.Round((dBytes * 8.0) / (telElapsed * 1000.0));
                                    prevTelSendSampleTicks = telNow;
                                    prevTelTcpBytes = curTcpBytes;
                                }
                                HostUdpSession curU = activeUdpSession;
                                // Prevent split-brain: when BoBo-BWE v9 is authoritative over active UDP Feedback,
                                // do not let legacy TCP NET_TELEMETRY run old v8.2 loss/RTT slashes over BWE v9!
                                if (curU != null && curU.IsActivated && (abrController.IsV9Active || curU.IsV9FeedbackPeer))
                                    continue;
                                int actualSendKbps = (curU != null && curU.IsActivated) ? curU.GetRecentSendKbps(telNow) : cachedTcpSendKbps;
                                int nextBps, nextFps;
                                bool changed = abrController.OnTelemetry(rttMs, lossPct, 0.0, recvKbps, actualSendKbps, telNow, out nextBps, out nextFps);
                                int effEnc = nextBps;
                                if (curU != null) curU.ApplyWireBudget(ResolveRequestedWireBudgetKbps(abrController, curU, nextBps), abrController.CurrentSignal, out effEnc);
                                if (changed)
                                {
                                    Volatile.Write(ref appliedWireBps, nextBps);
                                    Volatile.Write(ref appliedFps, nextFps);
                                    Volatile.Write(ref lastReportedCapKbps, effEnc);
                                    nativeHost.SetBitrate(effEnc);
                                    nativeHost.SetFps(nextFps);
                                    SendBitrateUpdated(conn, nativeHost, abrController.TargetBitrateKbps, nextBps, effEnc, nextFps);
                                }
                            }
                            continue;
                        }

                        if (msgType == "TRANSPORT_FALLBACK")
                        {
                            if (activeUdpSession != null) activeUdpSession.Deactivate(1500.0);
                            if (nativeHost != null)
                            {
                                if (abrController != null) nativeHost.SetBitrate(abrController.CurrentBitrateKbps);
                                nativeHost.RequestKeyframe();
                            }
                            continue;
                        }

                        if (msgType == "UDP_CANDIDATES")
                        {
                            HostUdpSession curUdp = activeUdpSession;
                            if (curUdp != null)
                            {
                                List<BoBoUdpCandidate> remoteCands = BoBoNatTraversal.ParseCandidatesFromMessage(msg);
                                if (remoteCands.Count > 0)
                                {
                                    curUdp.UpdateRemoteCandidates(remoteCands, ct);
                                }
                            }
                            continue;
                        }

                        if (msgType == "SET_SUPER_DISPLAY" && hostStarted)
                        {
                            var ackSd = new Dictionary<string, object>();
                            lock (streamOwnerGate)
                            {
                                if (!object.ReferenceEquals(activeStreamConn, conn) || ct.IsCancellationRequested) break;
                                display.ReadRequest(msg, "enable");
                                display.UpdateDesktop(activeMonitorIndex, nativeHost.EnumerateMonitors(), nativeHost, abrController.CurrentFps);
                                int streamW, streamH;
                                display.GetStreamSize(abrController.AutoEnabled ? wanPixelBudget : long.MaxValue, out streamW, out streamH);
                                int effEnc = abrController.CurrentBitrateKbps;
                                if (activeUdpSession != null) activeUdpSession.ApplyWireBudget(ResolveRequestedWireBudgetKbps(abrController, activeUdpSession, abrController.CurrentBitrateKbps), abrController.CurrentSignal, out effEnc);
                                bool sdReconfigOk = nativeHost.Reconfigure(activeMonitorIndex, streamW, streamH, abrController.CurrentFps, effEnc);
                                if (sdReconfigOk)
                                {
                                    appliedW = streamW;
                                    appliedH = streamH;
                                    appliedFps = abrController.CurrentFps;
                                    appliedWireBps = abrController.CurrentBitrateKbps;
                                    lastReportedCapKbps = effEnc;
                                }

                                ackSd["type"] = "SUPER_DISPLAY_STATE";
                                ackSd["ok"] = sdReconfigOk;
                                ackSd["active"] = display.Active;
                                ackSd["nativeMatch"] = display.NativeMatch;
                                ackSd["monitorIndex"] = activeMonitorIndex;
                                // Older clients read width/height as the physical desktop size.
                                ackSd["width"] = display.ViewportProtocol ? (sdReconfigOk ? streamW : appliedW) : display.DesktopWidth;
                                ackSd["height"] = display.ViewportProtocol ? (sdReconfigOk ? streamH : appliedH) : display.DesktopHeight;
                                display.WriteViewportState(ackSd);
                            }
                            await conn.SendJsonSafeAsync(ackSd, ct).ConfigureAwait(false);
                            continue;
                        }

                        if (msgType == "SET_DISPLAY_SCALE")
                        {
                            int reqMon = BoBoProtocol.GetInt(msg, "monitorIndex", activeMonitorIndex);
                            int reqScale = BoBoProtocol.GetInt(msg, "scalePercent", 100);
                            int reqId = BoBoProtocol.GetInt(msg, "requestId", 0);
                            int appliedScale = 0;
                            string scaleErr = "";
                            int currentScale = 0;
                            if (authorized && allowIncomingControl && hostStarted && object.ReferenceEquals(activeStreamConn, conn))
                            {
                                List<BoBoMonitorDescriptor> curMons = nativeHost.EnumerateMonitors();
                                reqMon = FindMonitorIndex(curMons, reqMon);
                                if (reqScale >= 100 && reqScale <= 500)
                                {
                                    appliedScale = nativeHost.SetDisplayScale(reqMon, reqScale);
                                }
                                currentScale = appliedScale > 0 ? appliedScale : nativeHost.GetDisplayScale(reqMon);
                                if (appliedScale <= 0)
                                {
                                    scaleErr = "被控端显示器不支持该缩放比例或系统设置未接受更改。";
                                }
                            }
                            else
                            {
                                scaleErr = !allowIncomingControl
                                    ? "被控端当前未允许远控操作。"
                                    : "当前远控会话尚未就绪，暂无法修改远端屏幕缩放。";
                            }
                            var ackDs = new Dictionary<string, object>();
                            ackDs["type"] = "DISPLAY_SCALE_STATE";
                            ackDs["ok"] = appliedScale > 0;
                            ackDs["monitorIndex"] = reqMon;
                            // Never echo back the rejected target scalePercent when apply failed and actual scale is unknown
                            ackDs["scalePercent"] = currentScale > 0 ? currentScale : 0;
                            ackDs["requestId"] = reqId;
                            if (!string.IsNullOrEmpty(scaleErr))
                            {
                                ackDs["error"] = scaleErr;
                            }
                            await conn.SendJsonSafeAsync(ackDs, ct).ConfigureAwait(false);
                            continue;
                        }

                        if (msgType == "REQUEST_KEYFRAME" && hostStarted)
                        {
                            nativeHost.RequestKeyframe();
                            continue;
                        }

                        if (msgType == "SET_MUTE_HOST")
                        {
                            bool reqMute = BoBoProtocol.GetBool(msg, "mute", false);
                            int reqId = BoBoProtocol.GetInt(msg, "requestId", 0);
                            bool muteOk = false;
                            string muteReason = "";
                            if (authorized && allowIncomingControl && hostStarted && object.ReferenceEquals(activeStreamConn, conn))
                            {
                                try
                                {
                                    nativeHost.SetMuteHost(reqMute);
                                    hostMutedActual = reqMute;
                                    muteOk = true;
                                }
                                catch (Exception exMute)
                                {
                                    muteOk = false;
                                    muteReason = "被控端音频通道切换失败：" + exMute.Message;
                                }
                            }
                            else
                            {
                                muteReason = !allowIncomingControl
                                    ? "被控端当前未允许远控操作。"
                                    : "当前远控音频会话尚未就绪。";
                            }
                            var ackM = new Dictionary<string, object>();
                            ackM["type"] = "MUTE_HOST_STATE";
                            ackM["ok"] = muteOk;
                            ackM["muted"] = hostMutedActual;
                            ackM["requested"] = reqMute;
                            ackM["requestId"] = reqId;
                            if (!string.IsNullOrEmpty(muteReason)) ackM["reason"] = muteReason;
                            await conn.SendJsonSafeAsync(ackM, ct).ConfigureAwait(false);
                            continue;
                        }

                        if (msgType == "SET_CLIPBOARD_SYNC")
                        {
                            bool reqCb = BoBoProtocol.GetBool(msg, "enabled", false);
                            int reqId = BoBoProtocol.GetInt(msg, "requestId", 0);
                            bool cbOk = false;
                            string cbReason = "";
                            if (authorized && allowIncomingControl && hostStarted && object.ReferenceEquals(activeStreamConn, conn))
                            {
                                Volatile.Write(ref hostClipboardSyncEnabled, reqCb ? 1 : 0);
                                cbOk = true;
                            }
                            else
                            {
                                cbReason = !allowIncomingControl
                                    ? "被控端当前未允许远控操作。"
                                    : "当前远控会话尚未就绪，无法修改剪贴板同步状态。";
                            }
                            var ackCb = new Dictionary<string, object>();
                            ackCb["type"] = "CLIPBOARD_SYNC_STATE";
                            ackCb["ok"] = cbOk;
                            ackCb["enabled"] = (Volatile.Read(ref hostClipboardSyncEnabled) != 0);
                            ackCb["requested"] = reqCb;
                            ackCb["requestId"] = reqId;
                            if (!string.IsNullOrEmpty(cbReason)) ackCb["reason"] = cbReason;
                            await conn.SendJsonSafeAsync(ackCb, ct).ConfigureAwait(false);
                            continue;
                        }

                        if (msgType == "SET_PRIVACY")
                        {
                            bool enable = BoBoProtocol.GetBool(msg, "enable", false);
                            int reqId = BoBoProtocol.GetInt(msg, "requestId", 0);
                            bool actualActive = false;
                            bool privOk = false;
                            string privReason = "";
                            if (authorized && allowIncomingControl && hostStarted && object.ReferenceEquals(activeStreamConn, conn))
                            {
                                if (enable && (BoBoCoreInterop.IsCurrentSessionConfirmedLocked() || !BoBoCoreInterop.IsInputDesktopAccessible()))
                                {
                                    actualActive = false;
                                    privOk = false;
                                    privReason = "被控端当前处于锁屏或安全桌面，解锁后将自动或可手动开启防窥遮罩。";
                                }
                                else
                                {
                                Func<bool, Task<bool>> privCtrl = PrivacyStateController;
                                if (privCtrl != null)
                                {
                                    try
                                    {
                                        Task<bool> ctrlTask = privCtrl(enable);
                                        if (ctrlTask != null)
                                        {
                                            Task done = await Task.WhenAny(ctrlTask, Task.Delay(2500, ct)).ConfigureAwait(false);
                                            if (done == ctrlTask)
                                            {
                                                actualActive = await ctrlTask.ConfigureAwait(false);
                                            }
                                            else
                                            {
                                                if (QueryPrivacyState != null) { try { actualActive = QueryPrivacyState(); } catch { } }
                                                privReason = "被控端防窥控制器响应超时（可能处于锁屏或 UAC 安全桌面）。";
                                            }
                                        }
                                    }
                                    catch (Exception exPriv)
                                    {
                                        if (QueryPrivacyState != null) { try { actualActive = QueryPrivacyState(); } catch { actualActive = false; } }
                                        else actualActive = false;
                                        privReason = "被控端防窥切换异常：" + exPriv.Message;
                                    }
                                }
                                else
                                {
                                    if (QueryPrivacyState != null) { try { actualActive = QueryPrivacyState(); } catch { } }
                                    privReason = "被控端当前未启用图形防窥遮罩模块。";
                                }
                                privOk = (actualActive == enable);
                                if (!privOk && string.IsNullOrEmpty(privReason))
                                {
                                    privReason = enable
                                        ? "被控端未能创建物理防窥遮罩（可能处于锁屏、UAC 或受限桌面）。"
                                        : "被控端防窥遮罩未能关闭，请稍后重试。";
                                }
                                }
                            }
                            else
                            {
                                if (QueryPrivacyState != null) { try { actualActive = QueryPrivacyState(); } catch { } }
                                privReason = !allowIncomingControl
                                    ? "被控端当前已关闭「允许本机被控」。"
                                    : "当前远控会话尚未就绪，无法切换防窥屏。";
                            }
                            var ackP = new Dictionary<string, object>();
                            ackP["type"] = "PRIVACY_STATE";
                            ackP["active"] = actualActive;
                            ackP["requested"] = enable;
                            ackP["ok"] = privOk;
                            ackP["requestId"] = reqId;
                            if (!string.IsNullOrEmpty(privReason)) ackP["reason"] = privReason;
                            await conn.SendJsonSafeAsync(ackP, ct).ConfigureAwait(false);
                            continue;
                        }

                        if (msgType == "SET_DISCONNECT_POLICY")
                        {
                            int reqId = BoBoProtocol.GetInt(msg, "requestId", 0);
                            bool polAllowed = authorized && allowIncomingControl && hostStarted && object.ReferenceEquals(activeStreamConn, conn);
                            if (polAllowed)
                            {
                                if (msg.ContainsKey("lockOnDisconnect"))
                                    clientRequestedDisconnectLock = BoBoProtocol.GetBool(msg, "lockOnDisconnect", clientRequestedDisconnectLock);
                                if (msg.ContainsKey("restoreHostAudio"))
                                    restoreHostAudioOnDisconnect = BoBoProtocol.GetBool(msg, "restoreHostAudio", restoreHostAudioOnDisconnect);
                                if (hostStarted)
                                    nativeHost.SetRestoreAudioOnStop(restoreHostAudioOnDisconnect);
                            }
                            var ackPol = new Dictionary<string, object>();
                            ackPol["type"] = "DISCONNECT_POLICY_STATE";
                            ackPol["lockOnDisconnect"] = clientRequestedDisconnectLock;
                            ackPol["restoreHostAudio"] = restoreHostAudioOnDisconnect;
                            ackPol["ok"] = polAllowed;
                            ackPol["requestId"] = reqId;
                            if (!polAllowed)
                            {
                                ackPol["reason"] = !allowIncomingControl
                                    ? "被控端当前未允许远控操作。"
                                    : "当前远控会话尚未就绪，暂无法保存断开策略。";
                            }
                            await conn.SendJsonSafeAsync(ackPol, ct).ConfigureAwait(false);
                            continue;
                        }

                        if (msgType == "LOCK_WORKSTATION")
                        {
                            bool lockAllowed = authorized && allowIncomingControl && hostStarted && object.ReferenceEquals(activeStreamConn, conn);
                            if (BoBoProtocol.GetBool(msg, "deferUntilDisconnect", false))
                            {
                                if (lockAllowed) clientRequestedDisconnectLock = true;
                                var ackPol = new Dictionary<string, object>();
                                ackPol["type"] = "DISCONNECT_POLICY_STATE";
                                ackPol["lockOnDisconnect"] = clientRequestedDisconnectLock;
                                ackPol["restoreHostAudio"] = restoreHostAudioOnDisconnect;
                                ackPol["ok"] = lockAllowed;
                                await conn.SendJsonSafeAsync(ackPol, ct).ConfigureAwait(false);
                            }
                            else if (BoBoProtocol.GetBool(msg, "clearDeferredLock", false))
                            {
                                if (lockAllowed) clientRequestedDisconnectLock = false;
                                var ackPol = new Dictionary<string, object>();
                                ackPol["type"] = "DISCONNECT_POLICY_STATE";
                                ackPol["lockOnDisconnect"] = clientRequestedDisconnectLock;
                                ackPol["restoreHostAudio"] = restoreHostAudioOnDisconnect;
                                ackPol["ok"] = lockAllowed;
                                await conn.SendJsonSafeAsync(ackPol, ct).ConfigureAwait(false);
                            }
                            else if (lockAllowed)
                            {
                                Action lockReq = LockWorkstationRequested;
                                if (lockReq != null) { try { lockReq(); } catch { } }
                                else WindowsSession.TryLockWorkstation();
                            }
                            continue;
                        }

                        if (msgType == "SYNC_LOCK_KEYS")
                        {
                            int mask = BoBoProtocol.GetInt(msg, "mask", -1);
                            if (mask >= 0 && authorized && allowIncomingControl && hostStarted && object.ReferenceEquals(activeStreamConn, conn))
                            {
                                nativeHost.InjectInput(activeMonitorIndex, new BoBoInputPacket { Kind = 9, Flags = (byte)(mask & 7), A = 0, B = 0 });
                            }
                            continue;
                        }

                        if (msgType == "SEND_SAS")
                        {
                            if (!(authorized && allowIncomingControl && hostStarted && object.ReferenceEquals(activeStreamConn, conn)))
                            {
                                continue;
                            }
                            bool sasOk = nativeHost.SendSAS();
                            if (!sasOk && !nativeHost.IsUsingSystemHelper)
                            {
                                SendLockedServiceNoticeIfNeeded(conn, nativeHost, ref lastLockNoticeTick,
                                    "LOCK_SERVICE_NEEDED",
                                    "主机尚未安装 BoBo 锁屏穿透服务，系统拦截了 Ctrl+Alt+Del；请在主机「网络与内核 → 安装/修复锁屏服务」启用。");
                            }
                            continue;
                        }

                        if (msgType == "CLIPBOARD_TEXT")
                        {
                            if (!(authorized && allowIncomingControl && hostStarted && object.ReferenceEquals(activeStreamConn, conn)))
                            {
                                continue;
                            }
                            string text = BoBoProtocol.GetStr(msg, "text", "");
                            bool typeText = BoBoProtocol.GetBool(msg, "injectUnicode", true);
                            bool manualPush = BoBoProtocol.GetBool(msg, "manual", false);
                            if (!typeText && !manualPush && Volatile.Read(ref hostClipboardSyncEnabled) == 0)
                            {
                                continue;
                            }
                            if (!string.IsNullOrEmpty(text) && text.Length <= BoBoClipboardSyncHelper.MaxClipboardTextChars)
                            {
                                hostClipboardGuard.RecordRemoteApplied(
                                    BoBoClipboardSyncHelper.ComputeTextDigest(text), Stopwatch.GetTimestamp());
                                Action<string> cbEv = ClipboardTextReceived;
                                if (cbEv != null) { try { cbEv(text); } catch { } }
                                if (typeText)
                                {
                                    nativeHost.InjectUnicodeText(text);
                                    if (nativeHost.IsSecureDesktopBlockedWithoutService())
                                    {
                                        SendLockedServiceNoticeIfNeeded(conn, nativeHost, ref lastLockNoticeTick,
                                            "LOCK_SERVICE_NEEDED",
                                            "主机当前处于锁屏或 UAC 安全桌面，请先在主机「网络与内核 → 安装/修复锁屏服务」中启用后即可远控并解锁。");
                                    }
                                }
                            }
                            continue;
                        }

                        if (msgType == "CLIPBOARD_IMAGE")
                        {
                            if (!(authorized && allowIncomingControl && hostStarted && object.ReferenceEquals(activeStreamConn, conn)))
                            {
                                continue;
                            }
                            bool manualImg = BoBoProtocol.GetBool(msg, "manual", false);
                            if (!manualImg && Volatile.Read(ref hostClipboardSyncEnabled) == 0)
                            {
                                continue;
                            }
                            string b64 = BoBoProtocol.GetStr(msg, "pngBase64", "");
                            if (!string.IsNullOrEmpty(b64) && b64.Length <= (BoBoClipboardSyncHelper.MaxClipboardPngBytes * 4 / 3) + 16)
                            {
                                try
                                {
                                    byte[] png = Convert.FromBase64String(b64);
                                    if (png != null && png.Length >= 8 && png.Length <= BoBoClipboardSyncHelper.MaxClipboardPngBytes)
                                    {
                                        hostClipboardGuard.RecordRemoteApplied(
                                            BoBoClipboardSyncHelper.ComputeImageDigest(png), Stopwatch.GetTimestamp());
                                        Action<byte[]> imgEv = ClipboardImageReceived;
                                        if (imgEv != null) { try { imgEv(png); } catch { } }
                                    }
                                }
                                catch { }
                            }
                            continue;
                        }

                        if (msgType == "FILE_OFFER")
                        {
                            if (activeFileStream != null)
                            {
                                try { activeFileStream.Flush(); activeFileStream.Dispose(); } catch { }
                                activeFileStream = null;
                            }
                            if (activeWriteOpCts != null)
                            {
                                byte rmW;
                                activeFileWriteOps.TryRemove(activeWriteOpCts, out rmW);
                                try { activeWriteOpReg.Dispose(); } catch { }
                                activeWriteOpReg = default(CancellationTokenRegistration);
                                try { activeWriteOpCts.Dispose(); } catch { }
                                activeWriteOpCts = null;
                            }
                            if (activeFileRecord == null && !string.IsNullOrEmpty(activeFileTmpPath) && File.Exists(activeFileTmpPath))
                            {
                                try { File.Delete(activeFileTmpPath); } catch { }
                            }
                            activeFileTmpPath = "";
                            activeFileRecord = null;

                            string offeredFileName = BoBoProtocol.SanitizeReceivedFileName(BoBoProtocol.GetStr(msg, "fileName", "received.bin"));
                            Tuple<bool, string> fileWriteGate = await CheckFileAccessAsync(
                                authorized, persistentPaired, clientNodeId, clientThumb, ephemGrant, true, clientName,
                                "向本机发送文件「" + offeredFileName + "」", ct, !hostStarted ? tcp : null).ConfigureAwait(false);
                            if (!fileWriteGate.Item1)
                            {
                                await SendErrorAsync(conn, "FILE_REJECTED", fileWriteGate.Item2, ct).ConfigureAwait(false);
                                continue;
                            }

                            string tid = BoBoProtocol.GetStr(msg, "transferId", "").Trim();
                            long offerTotalBytes = BoBoProtocol.GetLong(msg, "totalBytes", -1);
                            string offerSha = BoBoProtocol.GetStr(msg, "sha256", "").Trim();
                            if (string.IsNullOrEmpty(tid) || tid.Length > 16 ||
                                offerTotalBytes < 0 || offerTotalBytes > BoBoProtocol.MaxFileTransferBytes ||
                                !BoBoProtocol.IsValidHexSha256(offerSha))
                            {
                                await SendErrorAsync(conn, "FILE_REJECTED", "文件传输参数无效、体积超过 1 TiB 上限或缺少有效的 SHA-256 摘要。", ct).ConfigureAwait(false);
                                continue;
                            }

                            PruneExpiredFileTransferRecords();
                            string sanitizedName = BoBoProtocol.SanitizeReceivedFileName(BoBoProtocol.GetStr(msg, "fileName", "received.bin"));
                            string recordKey = (clientNodeId ?? "") + "|" + tid;
                            FileTransferRecord existingRec;
                            if (fileTransferRecords.TryGetValue(recordKey, out existingRec) && existingRec != null)
                            {
                                bool matchesOffer;
                                bool alreadyDone = false;
                                string doneSavedPath = "";
                                string doneSha = "";
                                string resumeTmpPath = "";
                                lock (existingRec.Sync)
                                {
                                    matchesOffer = existingRec.TotalBytes == offerTotalBytes &&
                                                   BoBoIdentityStore.FixedTimeEqualsHex(existingRec.ExpectedSha256, offerSha);
                                    if (matchesOffer)
                                    {
                                        existingRec.UpdatedUtcTicks = DateTime.UtcNow.Ticks;
                                        alreadyDone = existingRec.Completed;
                                        doneSavedPath = existingRec.SavedPath;
                                        doneSha = existingRec.ExpectedSha256;
                                        resumeTmpPath = existingRec.TempFilePath;
                                    }
                                }
                                if (matchesOffer && alreadyDone)
                                {
                                    var dupAccept = new Dictionary<string, object>();
                                    dupAccept["type"] = "FILE_ACCEPT";
                                    dupAccept["transferId"] = tid;
                                    dupAccept["alreadyCompleted"] = true;
                                    dupAccept["resumeOffset"] = offerTotalBytes;
                                    dupAccept["savedPath"] = doneSavedPath;
                                    dupAccept["sha256"] = doneSha;
                                    await conn.SendJsonSafeAsync(dupAccept, ct).ConfigureAwait(false);
                                    continue;
                                }
                                if (matchesOffer && !string.IsNullOrEmpty(resumeTmpPath) && File.Exists(resumeTmpPath))
                                {
                                    long existingLen = 0;
                                    try { existingLen = new FileInfo(resumeTmpPath).Length; } catch { existingLen = 0; }
                                    if (existingLen > 0 && existingLen <= offerTotalBytes)
                                    {
                                        try
                                        {
                                            activeFileId = tid;
                                            activeFileName = sanitizedName;
                                            activeFileTotalBytes = offerTotalBytes;
                                            activeFileExpectedSha = offerSha;
                                            activeFileTmpPath = resumeTmpPath;
                                            activeFileRecord = existingRec;
                                            activeFileStream = new FileStream(activeFileTmpPath, FileMode.Open, FileAccess.Write, FileShare.None);
                                            activeFileStream.Seek(existingLen, SeekOrigin.Begin);
                                            activeWriteOpCts = (!persistentPaired && ephemGrant != null)
                                                ? CancellationTokenSource.CreateLinkedTokenSource(ct, ephemGrant.GrantCts.Token)
                                                : CancellationTokenSource.CreateLinkedTokenSource(ct);
                                            activeFileWriteOps[activeWriteOpCts] = 0;
                                            CancellationTokenSource capturedResWriteCts = activeWriteOpCts;
                                            activeWriteOpReg = capturedResWriteCts.Token.Register(delegate
                                            {
                                                if (!hostStarted) conn.ForceClose("file write revoked");
                                            });
                                            if (!persistentPaired && (ephemGrant == null || !ephemGrant.IsFileAccessActive()))
                                            {
                                                try { activeFileStream.Dispose(); } catch { }
                                                activeFileStream = null;
                                                await SendErrorAsync(conn, "FILE_REJECTED", "临时协助会话已结束，文件传输已中止。", ct).ConfigureAwait(false);
                                                continue;
                                            }

                                            var resAccept = new Dictionary<string, object>();
                                            resAccept["type"] = "FILE_ACCEPT";
                                            resAccept["transferId"] = activeFileId;
                                            resAccept["resumeOffset"] = existingLen;
                                            await conn.SendJsonSafeAsync(resAccept, ct).ConfigureAwait(false);
                                            continue;
                                        }
                                        catch
                                        {
                                            if (activeFileStream != null) { try { activeFileStream.Dispose(); } catch { } activeFileStream = null; }
                                        }
                                    }
                                }
                            }

                            activeFileId = tid;
                            activeFileName = sanitizedName;
                            activeFileTotalBytes = offerTotalBytes;
                            activeFileExpectedSha = offerSha;

                            string recvDir = !string.IsNullOrWhiteSpace(ReceiveDirectoryOverride)
                                ? ReceiveDirectoryOverride
                                : Path.Combine(
                                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                                    "Downloads", "BoBoRemote");
                            Directory.CreateDirectory(recvDir);
                            string normRecvDir = Path.GetFullPath(recvDir).TrimEnd('\\') + "\\";
                            string checkTarget = Path.GetFullPath(Path.Combine(recvDir, activeFileName));
                            if (!checkTarget.StartsWith(normRecvDir, StringComparison.OrdinalIgnoreCase))
                            {
                                activeFileName = "received.bin";
                            }
                            activeFileTmpPath = Path.Combine(recvDir, ".bobo-" + Guid.NewGuid().ToString("N") + ".part");
                            activeFileStream = new FileStream(activeFileTmpPath, FileMode.Create, FileAccess.Write, FileShare.None);
                            activeWriteOpCts = (!persistentPaired && ephemGrant != null)
                                ? CancellationTokenSource.CreateLinkedTokenSource(ct, ephemGrant.GrantCts.Token)
                                : CancellationTokenSource.CreateLinkedTokenSource(ct);
                            activeFileWriteOps[activeWriteOpCts] = 0;
                            CancellationTokenSource capturedNewWriteCts = activeWriteOpCts;
                            activeWriteOpReg = capturedNewWriteCts.Token.Register(delegate
                            {
                                if (!hostStarted) conn.ForceClose("file write revoked");
                            });
                            if (!persistentPaired && (ephemGrant == null || !ephemGrant.IsFileAccessActive()))
                            {
                                try { activeFileStream.Dispose(); } catch { }
                                activeFileStream = null;
                                try { File.Delete(activeFileTmpPath); } catch { }
                                activeFileTmpPath = "";
                                await SendErrorAsync(conn, "FILE_REJECTED", "临时协助会话已结束，文件传输已中止。", ct).ConfigureAwait(false);
                                continue;
                            }
                            var newRec = new FileTransferRecord
                            {
                                Key = recordKey,
                                FileName = activeFileName,
                                TotalBytes = activeFileTotalBytes,
                                ExpectedSha256 = activeFileExpectedSha,
                                TempFilePath = activeFileTmpPath,
                                UpdatedUtcTicks = DateTime.UtcNow.Ticks
                            };
                            fileTransferRecords[recordKey] = newRec;
                            activeFileRecord = newRec;

                            var accept = new Dictionary<string, object>();
                            accept["type"] = "FILE_ACCEPT";
                            accept["transferId"] = activeFileId;
                            accept["resumeOffset"] = 0L;
                            await conn.SendJsonSafeAsync(accept, ct).ConfigureAwait(false);
                            continue;
                        }

                        if (msgType == "FILE_DONE")
                        {
                            string tid = BoBoProtocol.GetStr(msg, "transferId", "");
                            var fAck = new Dictionary<string, object>();
                            fAck["type"] = "FILE_ACK";
                            fAck["transferId"] = tid;
                            CancellationToken writeToken = activeWriteOpCts != null ? activeWriteOpCts.Token : ct;
                            Func<bool> isWritePermitted = delegate
                            {
                                return authorized && allowIncomingControl &&
                                    (persistentPaired
                                        ? (allowRemoteFileWrite && identity.IsPersistentlyAuthorized(clientNodeId, clientThumb))
                                        : (ephemGrant != null && ephemGrant.IsFileAccessActive()));
                            };
                            try
                            {
                                if (!isWritePermitted() ||
                                    writeToken.IsCancellationRequested)
                                {
                                    if (activeFileStream != null)
                                    {
                                        try { activeFileStream.Flush(); activeFileStream.Dispose(); } catch { }
                                        activeFileStream = null;
                                    }
                                    if (!persistentPaired && !string.IsNullOrEmpty(activeFileTmpPath))
                                    {
                                        try { File.Delete(activeFileTmpPath); } catch { }
                                        activeFileTmpPath = "";
                                        if (activeFileRecord != null)
                                        {
                                            FileTransferRecord rmRec;
                                            fileTransferRecords.TryRemove(activeFileRecord.Key, out rmRec);
                                            activeFileRecord = null;
                                        }
                                    }
                                    fAck["ok"] = false;
                                    fAck["error"] = !persistentPaired
                                        ? "临时协助会话已结束或文件权限已撤销，文件写入已中止。"
                                        : "被控端已关闭接收远程文件权限，文件写入已中止。";
                                }
                                else if (activeFileStream != null && string.Equals(tid, activeFileId, StringComparison.Ordinal))
                                {
                                    activeFileStream.Flush();
                                    activeFileStream.Dispose();
                                    activeFileStream = null;

                                    long actualLen = File.Exists(activeFileTmpPath) ? new FileInfo(activeFileTmpPath).Length : -1;
                                    string actualSha = "";
                                    bool revokedDuringVerify = false;
                                    if (actualLen == activeFileTotalBytes)
                                    {
                                        try
                                        {
                                            actualSha = await ComputeFileSha256HexAsync(activeFileTmpPath, writeToken, delegate
                                            {
                                                Action cb = conn.OnFrameSent;
                                                if (cb != null) cb();
                                                if (!isWritePermitted())
                                                    throw new OperationCanceledException();
                                            }).ConfigureAwait(false);
                                        }
                                        catch (OperationCanceledException)
                                        {
                                            revokedDuringVerify = true;
                                        }
                                    }
                                    if (revokedDuringVerify || !isWritePermitted() ||
                                        writeToken.IsCancellationRequested)
                                    {
                                        if (!persistentPaired && !string.IsNullOrEmpty(activeFileTmpPath))
                                        {
                                            try { File.Delete(activeFileTmpPath); } catch { }
                                            activeFileTmpPath = "";
                                            if (activeFileRecord != null)
                                            {
                                                FileTransferRecord rmRec;
                                                fileTransferRecords.TryRemove(activeFileRecord.Key, out rmRec);
                                                activeFileRecord = null;
                                            }
                                        }
                                        fAck["ok"] = false;
                                        fAck["error"] = !persistentPaired
                                            ? "临时协助会话已结束或文件权限已撤销，文件写入已中止。"
                                            : "被控端已关闭接收远程文件权限，文件写入已中止。";
                                    }
                                    else
                                    {
                                        bool valid = actualLen == activeFileTotalBytes &&
                                                     BoBoProtocol.IsValidHexSha256(activeFileExpectedSha) &&
                                                     BoBoIdentityStore.FixedTimeEqualsHex(actualSha, activeFileExpectedSha);
                                        if (valid)
                                        {
                                            string recvDir = Path.GetDirectoryName(activeFileTmpPath);
                                            string finalPath = AllocateUniqueFilePath(recvDir, activeFileName);
                                            File.Move(activeFileTmpPath, finalPath);
                                            activeFileTmpPath = "";
                                            if (activeFileRecord != null)
                                            {
                                                lock (activeFileRecord.Sync)
                                                {
                                                    activeFileRecord.Completed = true;
                                                    activeFileRecord.SavedPath = finalPath;
                                                    activeFileRecord.TempFilePath = "";
                                                    activeFileRecord.UpdatedUtcTicks = DateTime.UtcNow.Ticks;
                                                }
                                            }
                                            fAck["ok"] = true;
                                            fAck["savedPath"] = finalPath;
                                            fAck["sha256"] = actualSha;
                                            Action<string, string> fEv = FileReceived;
                                            if (fEv != null) { try { fEv(clientName, finalPath); } catch { } }
                                        }
                                        else
                                        {
                                            try { File.Delete(activeFileTmpPath); } catch { }
                                            activeFileTmpPath = "";
                                            if (activeFileRecord != null)
                                            {
                                                FileTransferRecord unused;
                                                fileTransferRecords.TryRemove(activeFileRecord.Key, out unused);
                                                activeFileRecord = null;
                                            }
                                            fAck["ok"] = false;
                                            fAck["error"] = actualLen != activeFileTotalBytes
                                                ? "文件接收字节数与声明不一致，已丢弃。"
                                                : "文件 SHA-256 校验不一致，已丢弃损坏文件。";
                                        }
                                    }
                                }
                                else
                                {
                                    fAck["ok"] = false;
                                    fAck["error"] = "未找到对应的文件接收上下文。";
                                }
                            }
                            finally
                            {
                                if (activeWriteOpCts != null)
                                {
                                    byte rmW;
                                    activeFileWriteOps.TryRemove(activeWriteOpCts, out rmW);
                                    try { activeWriteOpReg.Dispose(); } catch { }
                                    activeWriteOpReg = default(CancellationTokenRegistration);
                                    try { activeWriteOpCts.Dispose(); } catch { }
                                    activeWriteOpCts = null;
                                }
                            }
                            await conn.SendJsonSafeAsync(fAck, ct).ConfigureAwait(false);
                            continue;
                        }

                        if (msgType == "FILE_CANCEL")
                        {
                            string cancelTid = BoBoProtocol.GetStr(msg, "transferId", "").Trim();
                            bool discardPartial = BoBoProtocol.GetBool(msg, "discardPartial", !persistentPaired);
                            if (!persistentPaired) discardPartial = true;
                            bool alreadySaved = false;
                            bool resumableKept = false;
                            string savedPath = "";
                            if (activeFileStream != null && (string.IsNullOrEmpty(cancelTid) || string.Equals(cancelTid, activeFileId, StringComparison.Ordinal)))
                            {
                                try { activeFileStream.Flush(); activeFileStream.Dispose(); } catch { }
                                activeFileStream = null;
                            }
                            if (activeWriteOpCts != null)
                            {
                                byte rmW;
                                activeFileWriteOps.TryRemove(activeWriteOpCts, out rmW);
                                try { activeWriteOpReg.Dispose(); } catch { }
                                activeWriteOpReg = default(CancellationTokenRegistration);
                                try { activeWriteOpCts.Dispose(); } catch { }
                                activeWriteOpCts = null;
                            }
                            if (discardPartial && !string.IsNullOrEmpty(activeFileTmpPath) && (string.IsNullOrEmpty(cancelTid) || string.Equals(cancelTid, activeFileId, StringComparison.Ordinal)))
                            {
                                try { if (File.Exists(activeFileTmpPath)) File.Delete(activeFileTmpPath); } catch { }
                                activeFileTmpPath = "";
                            }
                            if (!string.IsNullOrEmpty(cancelTid))
                            {
                                string recKey = (clientNodeId ?? "") + "|" + cancelTid;
                                FileTransferRecord rec;
                                if (fileTransferRecords.TryGetValue(recKey, out rec) && rec != null)
                                {
                                    lock (rec.Sync)
                                    {
                                        alreadySaved = rec.Completed;
                                        savedPath = rec.SavedPath ?? "";
                                        if (!rec.Completed)
                                        {
                                            if (discardPartial)
                                            {
                                                if (!string.IsNullOrEmpty(rec.TempFilePath))
                                                {
                                                    try { if (File.Exists(rec.TempFilePath)) File.Delete(rec.TempFilePath); } catch { }
                                                    rec.TempFilePath = "";
                                                }
                                            }
                                            else if (!string.IsNullOrEmpty(rec.TempFilePath) && File.Exists(rec.TempFilePath))
                                            {
                                                resumableKept = true;
                                            }
                                        }
                                    }
                                    if (!alreadySaved && discardPartial)
                                    {
                                        FileTransferRecord rmRec;
                                        fileTransferRecords.TryRemove(recKey, out rmRec);
                                    }
                                }
                            }
                            if (activeFileRecord != null && !alreadySaved && discardPartial) activeFileRecord = null;
                            var cancelAck = new Dictionary<string, object>();
                            cancelAck["type"] = "FILE_CANCEL_ACK";
                            cancelAck["transferId"] = cancelTid;
                            cancelAck["ok"] = true;
                            cancelAck["alreadySaved"] = alreadySaved;
                            cancelAck["discarded"] = !alreadySaved && !resumableKept;
                            cancelAck["resumable"] = resumableKept;
                            if (!string.IsNullOrEmpty(savedPath)) cancelAck["savedPath"] = savedPath;
                            await conn.SendJsonSafeAsync(cancelAck, ct).ConfigureAwait(false);
                            continue;
                        }

                        if (msgType == "FILE_LIST_REQ")
                        {
                            string reqPath = BoBoProtocol.GetStr(msg, "path", "").Trim();
                            Tuple<bool, string> listGate = await CheckFileAccessAsync(
                                authorized, persistentPaired, clientNodeId, clientThumb, ephemGrant, false, clientName,
                                "浏览本机共享文件目录", ct, !hostStarted ? tcp : null).ConfigureAwait(false);
                            Dictionary<string, object> listResp;
                            if (!listGate.Item1)
                            {
                                listResp = new Dictionary<string, object>
                                {
                                    { "type", "FILE_LIST_RESP" },
                                    { "ok", false },
                                    { "error", listGate.Item2 }
                                };
                            }
                            else
                            {
                                listResp = BuildFileListResponse(reqPath, !persistentPaired ? ephemGrant : null);
                            }
                            await conn.SendJsonSafeAsync(listResp, ct).ConfigureAwait(false);
                            continue;
                        }

                        if (msgType == "FILE_PULL_REQ")
                        {
                            string tid = BoBoProtocol.GetStr(msg, "transferId", "").Trim();
                            string reqPath = BoBoProtocol.GetStr(msg, "path", "").Trim();
                            long reqResumeOffset = Math.Max(0L, BoBoProtocol.GetLong(msg, "resumeOffset", 0L));
                            string reqKnownSha = BoBoProtocol.GetStr(msg, "knownSha256", "").Trim();
                            bool supportsPreparing = BoBoProtocol.GetBool(msg, "supportsPreparing", false);
                            Tuple<bool, string> pullGate = await CheckFileAccessAsync(
                                authorized, persistentPaired, clientNodeId, clientThumb, ephemGrant, false, clientName,
                                "读取本机文件「" + Path.GetFileName(reqPath) + "」", ct, !hostStarted ? tcp : null).ConfigureAwait(false);
                            if (!pullGate.Item1)
                            {
                                var rejOffer = new Dictionary<string, object>
                                {
                                    { "type", "FILE_PULL_OFFER" },
                                    { "transferId", tid },
                                    { "ok", false },
                                    { "error", pullGate.Item2 }
                                };
                                await conn.SendJsonSafeAsync(rejOffer, ct).ConfigureAwait(false);
                                continue;
                            }
                            await HandleFilePullRequestAsync(conn, tid, reqPath, reqResumeOffset, reqKnownSha, supportsPreparing, ct, !persistentPaired ? ephemGrant : null).ConfigureAwait(false);
                            continue;
                        }

                        if (msgType == "DISCONNECT")
                        {
                            bool clientReconnecting = BoBoProtocol.GetBool(msg, "reconnecting", false);
                            if (!clientReconnecting)
                            {
                                clientSentDisconnect = true;
                                if (msg.ContainsKey("lockOnDisconnect"))
                                    clientRequestedDisconnectLock = BoBoProtocol.GetBool(msg, "lockOnDisconnect", clientRequestedDisconnectLock);
                            }
                            if (msg.ContainsKey("restoreHostAudio"))
                                restoreHostAudioOnDisconnect = BoBoProtocol.GetBool(msg, "restoreHostAudio", restoreHostAudioOnDisconnect);
                            if (hostStarted)
                                nativeHost.SetRestoreAudioOnStop(restoreHostAudioOnDisconnect);
                            break;
                        }
                    }
                }
            }
            catch
            {
                // Normal disconnect / TLS shutdown
            }
            finally
            {
                hostStarted = false;
                conn.ForceClose("session closed");
                if (cursorPollCts != null) { try { cursorPollCts.Cancel(); cursorPollCts.Dispose(); } catch { } }
                if (hostClipboardCts != null) { try { hostClipboardCts.Cancel(); hostClipboardCts.Dispose(); } catch { } }
                if (activeWriteOpCts != null)
                {
                    byte rmW;
                    activeFileWriteOps.TryRemove(activeWriteOpCts, out rmW);
                    try { activeWriteOpReg.Dispose(); } catch { }
                    try { activeWriteOpCts.Dispose(); } catch { }
                    activeWriteOpCts = null;
                }
                if (activeUdpSession != null)
                {
                    HostUdpSession rmU;
                    udpSessions.TryRemove(activeUdpSession.SessionId, out rmU);
                    activeUdpSession.Dispose();
                }
                if (activeFileStream != null) { try { activeFileStream.Flush(); activeFileStream.Dispose(); } catch { } }
                if (!string.IsNullOrEmpty(activeFileTmpPath) && File.Exists(activeFileTmpPath))
                {
                    bool keepForResume = false;
                    bool peerRevoked = persistentPaired
                        ? !identity.IsPersistentlyAuthorized(clientNodeId, clientThumb)
                        : (ephemGrant == null || !ephemGrant.IsFileAccessActive());
                    if (activeFileRecord != null && !peerRevoked)
                    {
                        lock (activeFileRecord.Sync)
                        {
                            long curLen = 0;
                            try { curLen = new FileInfo(activeFileTmpPath).Length; } catch { curLen = 0; }
                            if (!activeFileRecord.Completed && curLen > 0 && curLen <= activeFileTotalBytes)
                            {
                                activeFileRecord.TempFilePath = activeFileTmpPath;
                                activeFileRecord.UpdatedUtcTicks = DateTime.UtcNow.Ticks;
                                keepForResume = true;
                            }
                        }
                    }
                    if (!keepForResume)
                    {
                        try { File.Delete(activeFileTmpPath); } catch { }
                        if (peerRevoked && activeFileRecord != null)
                        {
                            FileTransferRecord rmRec;
                            fileTransferRecords.TryRemove(activeFileRecord.Key, out rmRec);
                        }
                    }
                }
                bool notifyStopped = false;
                lock (streamOwnerGate)
                {
                    if (object.ReferenceEquals(activeStreamConn, conn))
                    {
                        if (streamNotifiedStarted)
                        {
                            if (nativeHost != null)
                            {
                                nativeHost.InjectInput(activeMonitorIndex, new BoBoInputPacket { Kind = 6 });
                                nativeHost.SetRestoreAudioOnStop(restoreHostAudioOnDisconnect);
                                // Avoid display-mode / DPI RPCs while locked on Winlogon to prevent 3s teardown stalls & DXGI resets.
                                if (!BoBoCoreInterop.IsCurrentSessionConfirmedLocked() && BoBoCoreInterop.IsInputDesktopAccessible())
                                {
                                    nativeHost.RestoreSuperDisplay();
                                    nativeHost.RestoreDisplayScale();
                                }
                            }
                            activeStreamRunning = false;
                            activePeerName = "";
                            notifyStopped = true;
                        }
                        activeStreamConn = null;
                    }
                }
                if (!persistentPaired && ephemGrant != null && streamNotifiedStarted)
                {
                    if (clientSentDisconnect || !allowIncomingControl || conn.WasEndedByHost)
                    {
                        RevokeEphemeralGrantInstance(ephemGrant);
                    }
                    else
                    {
                        // Allow brief reconnect grace during unexpected hotspot switch within the same temporary session
                        lock (ephemGrant.Sync)
                        {
                            if (!ephemGrant.Revoked)
                            {
                                ephemGrant.StreamAttached = false;
                                ephemGrant.ExpiresUtc = DateTime.UtcNow.AddSeconds(60);
                            }
                        }
                    }
                }
                if (nativeHost != null) nativeHost.Dispose();
                if (notifyStopped)
                {
                    lastSessionEndedUnexpectedly = !clientSentDisconnect && allowIncomingControl && !conn.WasEndedByHost;
                }
                Action<bool, string, bool> stopped = SessionStateChanged;
                if (notifyStopped && stopped != null)
                {
                    try { stopped(false, clientName, clientRequestedDisconnectLock); } catch { }
                }
                lock (activeConnections) { activeConnections.Remove(conn); }
                ReleasePreAuthSlot(remoteIp, ref holdsPreAuthSlot);
                ReleaseTotalSlot(ref holdsTotalSlot);
                conn.Dispose();
            }
        }

        internal static bool ShouldAllowUdpHelloSwitch(
            bool currentlyActivated,
            bool explicitSwitch,
            bool forceSelect,
            bool sameEndpoint,
            int incomingRank,
            int activeRank,
            double activeSilenceMs,
            double sinceExplicitSelectMs)
        {
            if (!currentlyActivated || explicitSwitch || sameEndpoint || activeSilenceMs > 1800.0)
                return true;
            // After the client explicitly selected a path, ignore reordered non-explicit probes from other NICs/paths for 2.5s.
            if (sinceExplicitSelectMs >= 0.0 && sinceExplicitSelectMs < 2500.0 && !forceSelect)
                return false;
            return incomingRank > activeRank || (incomingRank == activeRank && forceSelect);
        }

        internal static bool ShouldCloseIdleHostSession(
            bool streamStarted,
            bool authed,
            long lastRxTicks,
            long lastActivityTicks,
            long nowTicks,
            long tickFrequency)
        {
            if (tickFrequency <= 0) return false;
            // Once streaming, ignore host-outbound BITRATE_STATS ticks so dead half-open clients are detected cleanly via lastRxTicks.
            long refTicks = streamStarted
                ? lastRxTicks
                : (lastActivityTicks > lastRxTicks ? lastActivityTicks : lastRxTicks);
            if (refTicks <= 0) return false;
            double idleSec = (nowTicks - refTicks) / (double)tickFrequency;
            double limitSec = streamStarted ? 24.0 : (authed ? 60.0 : 10.0);
            return idleSec >= limitSec;
        }

        internal static bool IsLoopbackTailnetProxy(
            IPAddress remoteAddr,
            bool embeddedTailnetRunning,
            string peerNodeId,
            string hostNodeId)
        {
            if (remoteAddr == null || !embeddedTailnetRunning) return false;
            if (remoteAddr.IsIPv4MappedToIPv6) remoteAddr = remoteAddr.MapToIPv4();
            if (!IPAddress.IsLoopback(remoteAddr)) return false;
            if (string.IsNullOrEmpty(peerNodeId)) return false;
            return !string.Equals(peerNodeId, hostNodeId ?? "", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool ShouldDeactivateStaleHostUdp(
            bool isActivated,
            long lastConfirmedRxTicks,
            long nowTicks,
            long tickFrequency,
            double staleTimeoutMs = 4500.0)
        {
            if (!isActivated || tickFrequency <= 0 || lastConfirmedRxTicks <= 0) return false;
            double silentMs = (nowTicks - lastConfirmedRxTicks) * 1000.0 / tickFrequency;
            return silentMs >= staleTimeoutMs;
        }

        internal static bool ShouldAllowUdpActivationAfterFallback(long nowTicks, long suppressUntilTicks)
        {
            return suppressUntilTicks <= 0 || nowTicks >= suppressUntilTicks;
        }

        internal static bool ShouldAcceptNonMatchingUdpSender(
            IPEndPoint sender,
            IPEndPoint activeEp,
            BoBoUdpPacketType ptype,
            double activeSilenceMs,
            out bool updateActiveEp)
        {
            updateActiveEp = false;
            if (sender == null) return false;
            if (activeEp == null || sender.Equals(activeEp))
            {
                updateActiveEp = true;
                return true;
            }
            if (!IPAddress.IsLoopback(sender.Address))
            {
                if (BoBoNatTraversal.IsAllowedRemoteCandidateIp(sender.Address))
                {
                    updateActiveEp = true;
                    return true;
                }
                return false;
            }
            // Authenticated loopback packets come from local BoBoTsNet UDP forwarder (127.0.0.1:<ephemeral>).
            if (IPAddress.IsLoopback(activeEp.Address) || activeSilenceMs > 1200.0)
            {
                updateActiveEp = true;
                return true;
            }
            // Keep direct path active while healthy, but never silently drop authenticated Input/Ping arriving via BoBoTsNet.
            return ptype == BoBoUdpPacketType.Input || ptype == BoBoUdpPacketType.Ping;
        }

        private static int ResolveRequestedWireBudgetKbps(BoBoAdaptiveBitrateController abr, HostUdpSession udpSess, int reqBps)
        {
            if (abr != null && !abr.AutoEnabled && !abr.IsCongestionThrottled && !abr.IsBandwidthLimited && abr.CurrentSignal == BoBoCongestionSignal.Normal)
            {
                if (udpSess != null) return udpSess.ResolveWireBudgetForEncoderTarget(reqBps);
                return BoBoUdpFec.ComputeWireBudgetForEncoderTarget(
                    reqBps, 0.0, false, 0.0, 0.0, 0, BoBoUdpCrypto.GcmOverheadBytes);
            }
            return reqBps;
        }

        private static Task SendErrorAsync(ActiveClientConnection conn, string code, string message, CancellationToken ct)
        {
            var err = new Dictionary<string, object>();
            err["type"] = "ERROR";
            err["code"] = code;
            err["message"] = message;
            return conn.SendJsonSafeAsync(err, ct);
        }

        internal static string ComputeFileSha256Hex(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                byte[] hash = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(64);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        internal static async Task<string> ComputeFileSha256HexAsync(string path, CancellationToken ct, Action onChunk)
        {
            using (SHA256 sha = SHA256.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 262144, true))
            {
                byte[] buf = new byte[262144];
                int n;
                while ((n = await fs.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    sha.TransformBlock(buf, 0, n, null, 0);
                    if (onChunk != null) onChunk();
                }
                ct.ThrowIfCancellationRequested();
                sha.TransformFinalBlock(new byte[0], 0, 0);
                byte[] hash = sha.Hash;
                StringBuilder sb = new StringBuilder(64);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        internal static string AllocateUniqueFilePath(string dir, string fileName)
        {
            string target = Path.Combine(dir, fileName);
            if (!File.Exists(target)) return target;
            string stem = Path.GetFileNameWithoutExtension(fileName);
            string ext = Path.GetExtension(fileName);
            for (int n = 1; n < 1000; n++)
            {
                string candidate = Path.Combine(dir, stem + " (" + n + ")" + ext);
                if (!File.Exists(candidate)) return candidate;
            }
            return Path.Combine(dir, stem + "_" + DateTime.Now.ToString("HHmmss", CultureInfo.InvariantCulture) + ext);
        }

        private bool IsProtectedBoBoStatePath(string candidatePath)
        {
            if (string.IsNullOrWhiteSpace(candidatePath)) return true;
            try
            {
                string fullCand = Path.GetFullPath(candidatePath).TrimEnd('\\', '/');
                string[] protectedRoots = new string[]
                {
                    identity != null ? identity.StoreDirectory : "",
                    RecentStore.DirPath,
                    BoBoSystemService.GetProtectedRootDirectory()
                };
                for (int i = 0; i < protectedRoots.Length; i++)
                {
                    if (string.IsNullOrWhiteSpace(protectedRoots[i])) continue;
                    string normRoot = Path.GetFullPath(protectedRoots[i]).TrimEnd('\\', '/');
                    if (string.Equals(fullCand, normRoot, StringComparison.OrdinalIgnoreCase) ||
                        fullCand.StartsWith(normRoot + "\\", StringComparison.OrdinalIgnoreCase) ||
                        fullCand.StartsWith(normRoot + "/", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                return false;
            }
            catch
            {
                return true;
            }
        }

        private static bool IsReparsePointPath(string fullPath)
        {
            try
            {
                FileAttributes attr = File.GetAttributes(fullPath);
                return (attr & FileAttributes.ReparsePoint) != 0;
            }
            catch
            {
                return true;
            }
        }

        private static string NormalizeComparablePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            string full = Path.GetFullPath(path.Trim());
            if (full.Length > 3) full = full.TrimEnd('\\', '/');
            return full;
        }

        private static string NormalizeSharedRootCandidate(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                string norm = NormalizeComparablePath(path);
                if (string.IsNullOrEmpty(norm)) return "";
                string finalPath;
                if (Directory.Exists(norm) && TryGetCanonicalFinalPath(norm, true, out finalPath))
                    return finalPath;
                return norm;
            }
            catch
            {
                return "";
            }
        }

        private static List<string> BuildDefaultSharedRoots()
        {
            var roots = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string downloadsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            string docsDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string[] defaults = new string[] { desktopDir, downloadsDir, docsDir };
            for (int i = 0; i < defaults.Length; i++)
            {
                string norm = NormalizeSharedRootCandidate(defaults[i]);
                if (!string.IsNullOrEmpty(norm) && Directory.Exists(norm) && seen.Add(norm))
                    roots.Add(norm);
            }
            return roots;
        }

        private static bool TryGetCanonicalFinalPath(SafeFileHandle handle, out string canonicalPath)
        {
            canonicalPath = "";
            if (handle == null || handle.IsInvalid || handle.IsClosed) return false;
            var sb = new StringBuilder(512);
            uint len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, VolumeNameDos);
            if (len == 0) return false;
            if (len >= (uint)sb.Capacity)
            {
                sb = new StringBuilder((int)len + 4);
                len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, VolumeNameDos);
                if (len == 0 || len >= (uint)sb.Capacity) return false;
            }
            string raw = sb.ToString();
            if (raw.StartsWith("\\\\?\\UNC\\", StringComparison.OrdinalIgnoreCase))
                raw = "\\\\" + raw.Substring(8);
            else if (raw.StartsWith("\\\\?\\", StringComparison.Ordinal))
                raw = raw.Substring(4);
            canonicalPath = NormalizeComparablePath(raw);
            return canonicalPath.Length > 0;
        }

        private static bool TryGetCanonicalFinalPath(string path, bool isDirectory, out string canonicalPath)
        {
            canonicalPath = "";
            if (string.IsNullOrWhiteSpace(path)) return false;
            uint flags = isDirectory ? FileFlagBackupSemantics : 0u;
            using (SafeFileHandle h = CreateFileW(path, FileAccessReadAttributes, FileShareAll, IntPtr.Zero, OpenExisting, flags, IntPtr.Zero))
            {
                if (h == null || h.IsInvalid) return false;
                return TryGetCanonicalFinalPath(h, out canonicalPath);
            }
        }

        private bool IsPathWithinAllowedScope(string canonicalPath)
        {
            if (string.IsNullOrWhiteSpace(canonicalPath)) return false;
            if (IsProtectedBoBoStatePath(canonicalPath)) return false;
            string normCand = NormalizeComparablePath(canonicalPath);
            if (allowFullDriveBrowse) return true;
            List<string> roots = GetSharedFileRoots();
            for (int i = 0; i < roots.Count; i++)
            {
                string root = NormalizeComparablePath(roots[i]);
                if (string.IsNullOrEmpty(root)) continue;
                if (string.Equals(normCand, root, StringComparison.OrdinalIgnoreCase)) return true;
                string prefix = root.EndsWith("\\", StringComparison.Ordinal) ? root : (root + "\\");
                if (normCand.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private Dictionary<string, object> BuildFileListResponse(string rawPath, EphemeralPeerGrant ephemGrant = null)
        {
            var resp = new Dictionary<string, object>();
            resp["type"] = "FILE_LIST_RESP";
            bool readAllowed = ephemGrant != null ? ephemGrant.IsFileAccessActive() : allowRemoteFileRead;
            if (!allowIncomingControl || !readAllowed)
            {
                resp["ok"] = false;
                resp["error"] = !allowIncomingControl
                    ? "对方当前已关闭「允许本机被控」，无法浏览文件。"
                    : (ephemGrant != null
                        ? "临时协助会话已结束或文件权限已撤销，无法浏览文件。"
                        : "对方当前已关闭「允许远程读取文件」，无法浏览文件。");
                return resp;
            }

            var entries = new List<Dictionary<string, object>>();
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                resp["ok"] = true;
                resp["currentPath"] = "";
                resp["parentPath"] = "";

                var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string desktopDir = NormalizeSharedRootCandidate(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
                string downloadsDir = NormalizeSharedRootCandidate(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
                string docsDir = NormalizeSharedRootCandidate(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));

                List<string> roots = GetSharedFileRoots();
                for (int i = 0; i < roots.Count; i++)
                {
                    string qp = roots[i];
                    if (string.IsNullOrWhiteSpace(qp) || !Directory.Exists(qp) || IsProtectedBoBoStatePath(qp)) continue;
                    string norm = NormalizeSharedRootCandidate(qp);
                    if (string.IsNullOrEmpty(norm) || !seenRoots.Add(norm)) continue;
                    string prefix = string.Equals(norm, desktopDir, StringComparison.OrdinalIgnoreCase) ? "桌面"
                        : string.Equals(norm, downloadsDir, StringComparison.OrdinalIgnoreCase) ? "下载"
                        : string.Equals(norm, docsDir, StringComparison.OrdinalIgnoreCase) ? "文档"
                        : (Path.GetFileName(norm) ?? "");
                    string label = string.IsNullOrEmpty(prefix) ? norm : (prefix + " (" + norm + ")");
                    entries.Add(new Dictionary<string, object>
                    {
                        { "name", label },
                        { "fullPath", norm },
                        { "isDirectory", true },
                        { "sizeBytes", 0L },
                        { "lastWriteUtcTicks", 0L }
                    });
                }

                if (allowFullDriveBrowse)
                {
                    try
                    {
                        DriveInfo[] drives = DriveInfo.GetDrives();
                        for (int i = 0; i < drives.Length; i++)
                        {
                            DriveInfo d = drives[i];
                            if (d == null || !d.IsReady) continue;
                            string dp = d.RootDirectory.FullName;
                            if (!seenRoots.Add(dp)) continue;
                            string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? dp : (dp + " (" + d.VolumeLabel + ")");
                            entries.Add(new Dictionary<string, object>
                            {
                                { "name", label },
                                { "fullPath", dp },
                                { "isDirectory", true },
                                { "sizeBytes", d.TotalSize },
                                { "lastWriteUtcTicks", 0L }
                            });
                        }
                    }
                    catch { }
                }
                resp["entries"] = entries.ToArray();
                return resp;
            }

            try
            {
                string fullDir = Path.GetFullPath(rawPath);
                if (IsProtectedBoBoStatePath(fullDir))
                {
                    resp["ok"] = false;
                    resp["error"] = "受保护的 BoBo 密钥或配置目录禁止远程读取。";
                    return resp;
                }
                if (!Directory.Exists(fullDir) || IsReparsePointPath(fullDir))
                {
                    resp["ok"] = false;
                    resp["error"] = "目标目录不存在或不可访问：" + rawPath;
                    return resp;
                }
                string canonicalDir;
                if (!TryGetCanonicalFinalPath(fullDir, true, out canonicalDir) || !IsPathWithinAllowedScope(canonicalDir))
                {
                    resp["ok"] = false;
                    resp["error"] = "该目录不在被控端允许远程共享读取的目录范围内。";
                    return resp;
                }

                var di = new DirectoryInfo(canonicalDir);
                DirectoryInfo parent = di.Parent;
                resp["ok"] = true;
                resp["currentPath"] = canonicalDir;
                resp["parentPath"] = (parent != null && IsPathWithinAllowedScope(parent.FullName)) ? parent.FullName : "";

                var subDirs = new List<DirectoryInfo>();
                try
                {
                    foreach (DirectoryInfo sub in di.EnumerateDirectories())
                    {
                        if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (IsProtectedBoBoStatePath(sub.FullName)) continue;
                        subDirs.Add(sub);
                        if (subDirs.Count >= 250) break;
                    }
                }
                catch { }
                subDirs.Sort(delegate(DirectoryInfo a, DirectoryInfo b)
                {
                    return StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
                });
                for (int i = 0; i < subDirs.Count; i++)
                {
                    DirectoryInfo sub = subDirs[i];
                    entries.Add(new Dictionary<string, object>
                    {
                        { "name", sub.Name },
                        { "fullPath", sub.FullName },
                        { "isDirectory", true },
                        { "sizeBytes", 0L },
                        { "lastWriteUtcTicks", sub.LastWriteTimeUtc.Ticks }
                    });
                }

                var files = new List<FileInfo>();
                try
                {
                    foreach (FileInfo f in di.EnumerateFiles())
                    {
                        if ((f.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (IsProtectedBoBoStatePath(f.FullName)) continue;
                        files.Add(f);
                        if (files.Count >= 350) break;
                    }
                }
                catch { }
                files.Sort(delegate(FileInfo a, FileInfo b)
                {
                    return StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
                });
                for (int i = 0; i < files.Count; i++)
                {
                    FileInfo f = files[i];
                    entries.Add(new Dictionary<string, object>
                    {
                        { "name", f.Name },
                        { "fullPath", f.FullName },
                        { "isDirectory", false },
                        { "sizeBytes", f.Length },
                        { "lastWriteUtcTicks", f.LastWriteTimeUtc.Ticks }
                    });
                }
                resp["entries"] = entries.ToArray();
            }
            catch (Exception ex)
            {
                resp["ok"] = false;
                resp["error"] = "读取目录失败：" + ex.Message;
            }
            return resp;
        }

        private async Task HandleFilePullRequestAsync(
            ActiveClientConnection conn,
            string tid,
            string rawPath,
            long reqResumeOffset,
            string reqKnownSha,
            bool supportsPreparing,
            CancellationToken ct,
            EphemeralPeerGrant ephemGrant = null)
        {
            var offer = new Dictionary<string, object>();
            offer["type"] = "FILE_PULL_OFFER";
            offer["transferId"] = tid;
            Func<bool> isReadAllowed = delegate
            {
                return allowIncomingControl && (ephemGrant != null ? ephemGrant.IsFileAccessActive() : allowRemoteFileRead);
            };
            if (!isReadAllowed())
            {
                offer["ok"] = false;
                offer["error"] = !allowIncomingControl
                    ? "对方当前已关闭「允许本机被控」，拒绝传出文件。"
                    : (ephemGrant != null
                        ? "临时协助会话已结束或文件权限已撤销，拒绝传出文件。"
                        : "对方当前已关闭「允许远程读取文件」，拒绝传出文件。");
                await conn.SendJsonSafeAsync(offer, ct).ConfigureAwait(false);
                return;
            }
            if (string.IsNullOrEmpty(tid) || tid.Length > 16 || string.IsNullOrWhiteSpace(rawPath))
            {
                offer["ok"] = false;
                offer["error"] = "取回文件参数无效。";
                await conn.SendJsonSafeAsync(offer, ct).ConfigureAwait(false);
                return;
            }

            string fullPath = "";
            bool badPath = false;
            try { fullPath = Path.GetFullPath(rawPath); }
            catch { badPath = true; }
            if (badPath || string.IsNullOrEmpty(fullPath))
            {
                offer["ok"] = false;
                offer["error"] = "文件路径无效。";
                await conn.SendJsonSafeAsync(offer, ct).ConfigureAwait(false);
                return;
            }

            if (IsProtectedBoBoStatePath(fullPath))
            {
                offer["ok"] = false;
                offer["error"] = "受保护的 BoBo 密钥或配置目录禁止远程读取。";
                await conn.SendJsonSafeAsync(offer, ct).ConfigureAwait(false);
                return;
            }
            if (!File.Exists(fullPath) || IsReparsePointPath(fullPath))
            {
                offer["ok"] = false;
                offer["error"] = "远端目标文件不存在或不可读取。";
                await conn.SendJsonSafeAsync(offer, ct).ConfigureAwait(false);
                return;
            }

            string preCanonical;
            if (!TryGetCanonicalFinalPath(fullPath, false, out preCanonical) || !IsPathWithinAllowedScope(preCanonical))
            {
                offer["ok"] = false;
                offer["error"] = "目标文件不在被控端允许共享的目录范围内。";
                await conn.SendJsonSafeAsync(offer, ct).ConfigureAwait(false);
                return;
            }

            bool offerSent = false;
            string pullErr = null;
            string activeCanonical = preCanonical;
            using (var readOpCts = ephemGrant != null
                ? CancellationTokenSource.CreateLinkedTokenSource(ct, ephemGrant.GrantCts.Token)
                : CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                activeFileReadOps[readOpCts] = preCanonical;
                CancellationToken readCt = readOpCts.Token;
                try
                {
                    using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 262144, true))
                    {
                        string openedCanonical;
                        if (!TryGetCanonicalFinalPath(fs.SafeFileHandle, out openedCanonical) ||
                            !IsPathWithinAllowedScope(openedCanonical))
                        {
                            offer["ok"] = false;
                            offer["error"] = "打开后的文件真实路径超出共享目录范围或属于受保护路径。";
                            await conn.SendJsonSafeAsync(offer, ct).ConfigureAwait(false);
                            return;
                        }
                        activeCanonical = openedCanonical;
                        activeFileReadOps[readOpCts] = openedCanonical;
                        if (!isReadAllowed() || !IsPathWithinAllowedScope(openedCanonical) || readCt.IsCancellationRequested)
                        {
                            throw new OperationCanceledException();
                        }

                        long totalBytes = fs.Length;
                        if (totalBytes < 0 || totalBytes > BoBoProtocol.MaxFileTransferBytes)
                        {
                            offer["ok"] = false;
                            offer["error"] = "单文件大小超出 1 TiB 上限。";
                            await conn.SendJsonSafeAsync(offer, ct).ConfigureAwait(false);
                            return;
                        }

                        string shaHex;
                        using (var sha = SHA256.Create())
                        {
                            byte[] hashBuf = new byte[262144];
                            long hashedBytes = 0;
                            long lastNotifyTicks = Stopwatch.GetTimestamp();
                            int hn;
                            while ((hn = await fs.ReadAsync(hashBuf, 0, hashBuf.Length, readCt).ConfigureAwait(false)) > 0)
                            {
                                if (!isReadAllowed() || !IsPathWithinAllowedScope(openedCanonical) || readCt.IsCancellationRequested)
                                {
                                    throw new OperationCanceledException();
                                }
                                sha.TransformBlock(hashBuf, 0, hn, null, 0);
                                hashedBytes += hn;
                                Action touchCb = conn.OnFrameSent;
                                if (touchCb != null) touchCb();
                                if (supportsPreparing &&
                                    ((Stopwatch.GetTimestamp() - lastNotifyTicks) * 1000.0 / Stopwatch.Frequency) >= 900.0)
                                {
                                    lastNotifyTicks = Stopwatch.GetTimestamp();
                                    var prepMsg = new Dictionary<string, object>();
                                    prepMsg["type"] = "FILE_PULL_PREPARING";
                                    prepMsg["transferId"] = tid;
                                    prepMsg["hashedBytes"] = hashedBytes;
                                    prepMsg["totalBytes"] = totalBytes;
                                    await conn.SendJsonSafeAsync(prepMsg, readCt).ConfigureAwait(false);
                                }
                            }
                            if (!isReadAllowed() || !IsPathWithinAllowedScope(openedCanonical) || readCt.IsCancellationRequested)
                            {
                                throw new OperationCanceledException();
                            }
                            sha.TransformFinalBlock(new byte[0], 0, 0);
                            byte[] hash = sha.Hash;
                            var sb = new StringBuilder(64);
                            for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                            shaHex = sb.ToString();
                        }
                        long effOffset = (reqResumeOffset > 0 && reqResumeOffset <= totalBytes &&
                            (string.IsNullOrEmpty(reqKnownSha) || BoBoIdentityStore.FixedTimeEqualsHex(reqKnownSha, shaHex)))
                            ? reqResumeOffset
                            : 0L;

                        if (!isReadAllowed() || !IsPathWithinAllowedScope(openedCanonical) || readCt.IsCancellationRequested)
                        {
                            throw new OperationCanceledException();
                        }

                        offer["ok"] = true;
                        offer["fileName"] = BoBoProtocol.SanitizeReceivedFileName(Path.GetFileName(openedCanonical));
                        offer["totalBytes"] = totalBytes;
                        offer["sha256"] = shaHex;
                        offer["resumeOffset"] = effOffset;
                        await conn.SendJsonSafeAsync(offer, readCt).ConfigureAwait(false);
                        offerSent = true;

                        if (effOffset < totalBytes)
                        {
                            fs.Seek(effOffset, SeekOrigin.Begin);
                            byte[] buf = new byte[65536];
                            long offset = effOffset;
                            int n;
                            while ((n = await fs.ReadAsync(buf, 0, buf.Length, readCt).ConfigureAwait(false)) > 0)
                            {
                                if (!isReadAllowed() || !IsPathWithinAllowedScope(openedCanonical) || readCt.IsCancellationRequested)
                                    throw new OperationCanceledException();
                                byte[] chunkPayload = BoBoProtocol.BuildFileChunkPayload(tid, offset, buf, n);
                                bool sent = await conn.SendFrameSafeAsync(BoBoPacketType.FileChunk, 0, chunkPayload, readCt).ConfigureAwait(false);
                                if (!sent) return;
                                offset += n;
                            }
                        }

                        if (!isReadAllowed() || !IsPathWithinAllowedScope(openedCanonical) || readCt.IsCancellationRequested)
                        {
                            throw new OperationCanceledException();
                        }
                        var done = new Dictionary<string, object>();
                        done["type"] = "FILE_PULL_DONE";
                        done["ok"] = true;
                        done["transferId"] = tid;
                        done["totalBytes"] = totalBytes;
                        done["sha256"] = shaHex;
                        await conn.SendJsonSafeAsync(done, ct).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    if (!ct.IsCancellationRequested)
                    {
                        if (!allowIncomingControl)
                            pullErr = "对方已关闭「允许本机被控」，文件传输已停止。";
                        else if (ephemGrant != null && !ephemGrant.IsFileAccessActive())
                            pullErr = "临时协助会话已结束或文件权限已撤销，文件传输已立即中止。";
                        else if (ephemGrant == null && !allowRemoteFileRead)
                            pullErr = "对方已关闭「允许远程读取文件」，文件传输已停止。";
                        else if (!IsPathWithinAllowedScope(activeCanonical))
                            pullErr = "被控端已调整共享目录范围，文件读取已停止。";
                        else
                            pullErr = "远端文件传输已被取消。";
                    }
                }
                catch (Exception ex)
                {
                    pullErr = "读取远端文件失败：" + ex.Message;
                }
                finally
                {
                    string rmR;
                    activeFileReadOps.TryRemove(readOpCts, out rmR);
                }
            }
            if (!string.IsNullOrEmpty(pullErr))
            {
                if (!offerSent)
                {
                    offer["ok"] = false;
                    offer["error"] = pullErr;
                    await conn.SendJsonSafeAsync(offer, ct).ConfigureAwait(false);
                }
                else
                {
                    var errDone = new Dictionary<string, object>();
                    errDone["type"] = "FILE_PULL_DONE";
                    errDone["ok"] = false;
                    errDone["transferId"] = tid;
                    errDone["error"] = pullErr;
                    await conn.SendJsonSafeAsync(errDone, ct).ConfigureAwait(false);
                }
            }
        }

        private static int FindMonitorIndex(List<BoBoMonitorDescriptor> monitors, int index)
        {
            return index >= 0 && index < monitors.Count ? index : 0;
        }

        internal sealed class SessionDisplay
        {
            internal bool ViewportProtocol;
            internal bool Active;
            internal bool NativeMatch;
            internal bool PreserveNativeResolution;
            internal bool PreserveTierResolution;
            internal int DesktopWidth;
            internal int DesktopHeight;
            internal int NativeDesktopWidth { get { return nativeDesktopWidth > 0 ? nativeDesktopWidth : DesktopWidth; } }
            internal int NativeDesktopHeight { get { return nativeDesktopHeight > 0 ? nativeDesktopHeight : DesktopHeight; } }
            internal int RequestedWidth = 1920;
            internal int RequestedHeight = 1080;
            internal int ViewportWidth { get { return viewportWidth; } }
            internal int ViewportHeight { get { return viewportHeight; } }
            private int viewportWidth;
            private int viewportHeight;
            private int requestId;
            private bool fullscreen;
            private int originalWidth;
            private int originalHeight;
            private int originalMonitor = -1;
            private int nativeDesktopWidth;
            private int nativeDesktopHeight;
            private int nativeMonitorIndex = -1;
            private bool hzOnlyPromoted;

            internal void SetRequestedStream(int width, int height)
            {
                if (width > 0) RequestedWidth = width;
                if (height > 0) RequestedHeight = height;
            }

            internal void ReadRequest(Dictionary<string, object> message, string enableField)
            {
                viewportWidth = BoBoProtocol.GetInt(message, "clientWidth", 0);
                viewportHeight = BoBoProtocol.GetInt(message, "clientHeight", 0);
                fullscreen = !ViewportProtocol || BoBoProtocol.GetBool(message, "fullscreen", false);
                requestId = BoBoProtocol.GetInt(message, "displayRequestId", 0);
                if (message.ContainsKey("preserveNativeResolution"))
                {
                    PreserveNativeResolution = BoBoProtocol.GetBool(message, "preserveNativeResolution", false);
                }
                if (message.ContainsKey("preserveTierResolution"))
                {
                    PreserveTierResolution = BoBoProtocol.GetBool(message, "preserveTierResolution", false);
                }
                Active = BoBoProtocol.GetBool(message, enableField, false) &&
                    viewportWidth >= 320 && viewportWidth <= 16384 && viewportHeight >= 240 && viewportHeight <= 16384;
            }

            internal void UpdateDesktop(int index, List<BoBoMonitorDescriptor> monitors, BoBoSystemService.BoBoSecureDesktopBridge bridge, int targetFps = 0, bool allowModeChange = true)
            {
                bool sessionLocked = !allowModeChange || BoBoCoreInterop.IsCurrentSessionConfirmedLocked();
                // 超级屏开启且目标为跟随主控/自定义匹配时，允许切换被控物理显示模式（锁屏 Winlogon 下跳过显示模式切换以防 DXGI 重置）
                bool allowDesktopShrink = !sessionLocked && Active && fullscreen && !PreserveNativeResolution
                    && viewportWidth >= 640 && viewportHeight >= 480;
                DesktopWidth = 0;
                DesktopHeight = 0;

                if (!allowDesktopShrink)
                {
                    bool needRestoreForResolution = !sessionLocked && ((originalMonitor >= 0) || (monitors == null || monitors.Count == 0));
                    if (needRestoreForResolution)
                    {
                        if (bridge != null) bridge.RestoreSuperDisplay();
                        else BoBoCoreInterop.RestoreSuperDisplay();
                        originalMonitor = -1;
                        originalWidth = 0;
                        originalHeight = 0;
                        hzOnlyPromoted = false;
                        monitors = bridge != null ? bridge.EnumerateMonitors() : BoBoCoreInterop.EnumerateMonitors();
                    }
                    if (monitors != null && index >= 0 && index < monitors.Count)
                    {
                        nativeMonitorIndex = index;
                        nativeDesktopWidth = monitors[index].Width;
                        nativeDesktopHeight = monitors[index].Height;
                        DesktopWidth = nativeDesktopWidth;
                        DesktopHeight = nativeDesktopHeight;
                    }
                    if (!sessionLocked && targetFps >= 90 && !hzOnlyPromoted && DesktopWidth >= 640 && DesktopHeight >= 480)
                    {
                        int actualHz;
                        if (bridge != null) bridge.ApplySuperDisplay(index, DesktopWidth, DesktopHeight, targetFps, out DesktopWidth, out DesktopHeight, out actualHz);
                        else BoBoCoreInterop.ApplySuperDisplayEx(index, DesktopWidth, DesktopHeight, targetFps, out DesktopWidth, out DesktopHeight, out actualHz);
                        hzOnlyPromoted = true;
                    }
                }
                else
                {
                    if (nativeMonitorIndex != index || nativeDesktopWidth <= 0)
                    {
                        if (originalMonitor == index && originalWidth > 0 && originalHeight > 0)
                        {
                            nativeMonitorIndex = index;
                            nativeDesktopWidth = originalWidth;
                            nativeDesktopHeight = originalHeight;
                        }
                        else if (monitors != null && index >= 0 && index < monitors.Count)
                        {
                            nativeMonitorIndex = index;
                            nativeDesktopWidth = monitors[index].Width;
                            nativeDesktopHeight = monitors[index].Height;
                        }
                    }
                    if (originalMonitor != index)
                    {
                        originalMonitor = index;
                        originalWidth = nativeDesktopWidth > 0 ? nativeDesktopWidth : (monitors.Count > index && index >= 0 ? monitors[index].Width : 0);
                        originalHeight = nativeDesktopHeight > 0 ? nativeDesktopHeight : (monitors.Count > index && index >= 0 ? monitors[index].Height : 0);
                    }
                    int actualHz;
                    if (bridge != null) bridge.ApplySuperDisplay(index, viewportWidth, viewportHeight, targetFps, out DesktopWidth, out DesktopHeight, out actualHz);
                    else BoBoCoreInterop.ApplySuperDisplayEx(index, viewportWidth, viewportHeight, targetFps, out DesktopWidth, out DesktopHeight, out actualHz);
                    hzOnlyPromoted = false;
                }

                if (DesktopWidth <= 0 || DesktopHeight <= 0)
                {
                    monitors = bridge != null ? bridge.EnumerateMonitors() : BoBoCoreInterop.EnumerateMonitors();
                    if (index >= 0 && index < monitors.Count)
                    {
                        DesktopWidth = monitors[index].Width;
                        DesktopHeight = monitors[index].Height;
                        if (nativeMonitorIndex != index || nativeDesktopWidth <= 0)
                        {
                            nativeMonitorIndex = index;
                            nativeDesktopWidth = DesktopWidth;
                            nativeDesktopHeight = DesktopHeight;
                        }
                    }
                }
                NativeMatch = Active && DesktopWidth == viewportWidth && DesktopHeight == viewportHeight;
            }

            internal void GetStreamSize(long wanBudget, out int width, out int height)
            {
                width = RequestedWidth;
                height = RequestedHeight;
                if (PreserveNativeResolution && DesktopWidth > 0 && DesktopHeight > 0)
                {
                    int natBoundsW = Math.Max(DesktopWidth, RequestedWidth);
                    int natBoundsH = Math.Max(DesktopHeight, RequestedHeight);
                    FitDesktopStream(DesktopWidth, DesktopHeight, natBoundsW, natBoundsH, wanBudget, out width, out height);
                    return;
                }
                if ((Active || ViewportProtocol) && DesktopWidth > 0 && DesktopHeight > 0)
                {
                    long profilePixels = (long)Math.Min(RequestedWidth, 3840) * Math.Min(RequestedHeight, 3840);
                    bool keepWindowHighRes = Active && !fullscreen && RequestedWidth >= 2200;
                    bool keepHighRes = PreserveTierResolution || keepWindowHighRes;
                    int boundsW = keepHighRes
                        ? (PreserveTierResolution ? RequestedWidth : Math.Max(viewportWidth, RequestedWidth))
                        : (Active ? viewportWidth : RequestedWidth);
                    int boundsH = keepHighRes
                        ? (PreserveTierResolution ? RequestedHeight : Math.Max(viewportHeight, RequestedHeight))
                        : (Active ? viewportHeight : RequestedHeight);
                    long pixelBudget = PreserveTierResolution
                        ? Math.Min(wanBudget, profilePixels)
                        : ((Active && fullscreen)
                            ? Math.Min(wanBudget, Math.Max(profilePixels, (long)viewportWidth * viewportHeight))
                            : ((Active && !keepWindowHighRes) ? Math.Min(wanBudget, profilePixels) : wanBudget));
                    FitDesktopStream(DesktopWidth, DesktopHeight, boundsW, boundsH, pixelBudget, out width, out height);
                }
                else CapVideoPixels(ref width, ref height, wanBudget);
            }

            internal void WriteViewportState(Dictionary<string, object> message)
            {
                if (NativeDesktopWidth > 0 && NativeDesktopHeight > 0)
                {
                    message["nativeDesktopWidth"] = NativeDesktopWidth;
                    message["nativeDesktopHeight"] = NativeDesktopHeight;
                }
                if (!ViewportProtocol) return;
                message["displayRequestId"] = requestId;
                message["clientWidth"] = viewportWidth;
                message["clientHeight"] = viewportHeight;
                message["desktopWidth"] = DesktopWidth;
                message["desktopHeight"] = DesktopHeight;
                message["desktopModeChanged"] = originalMonitor >= 0 && originalWidth > 0 && originalHeight > 0 &&
                    (DesktopWidth != originalWidth || DesktopHeight != originalHeight);
            }
        }

        internal static void FitDesktopStream(int desktopWidth, int desktopHeight, int boundsWidth, int boundsHeight,
            long pixelBudget, out int width, out int height)
        {
            int maxWidth = desktopWidth >= desktopHeight ? 3840 : 2160;
            int maxHeight = desktopWidth >= desktopHeight ? 2160 : 3840;
            double scale = Math.Min(1.0, Math.Min(
                (double)Math.Min(boundsWidth, maxWidth) / desktopWidth,
                (double)Math.Min(boundsHeight, maxHeight) / desktopHeight));
            scale = Math.Min(scale, Math.Sqrt((double)pixelBudget / ((long)desktopWidth * desktopHeight)));
            // The capture path requires even NV12 dimensions and has a 320 x 240 minimum.
            scale = Math.Max(scale, Math.Max(320.0 / desktopWidth, 240.0 / desktopHeight));
            // Align to 16x8 so hardware H.265/H.264 encoders never pad right/bottom edges with green chroma
            width = Math.Max(320, ((int)(desktopWidth * scale + 1e-7)) & ~15);
            height = Math.Max(240, ((int)(desktopHeight * scale + 1e-7)) & ~7);
        }

        private static void CapVideoPixels(ref int width, ref int height, long pixelBudget)
        {
            if (width <= 0 || height <= 0) return;
            long pixels = (long)width * height;
            if (pixels <= pixelBudget) return;
            double scale = Math.Sqrt((double)pixelBudget / pixels);
            width = Math.Max(320, ((int)(width * scale)) & ~15);
            height = Math.Max(240, ((int)(height * scale)) & ~7);
        }

        private static void TryRequestDebouncedRecoveryKeyframe(ref int lastTick, BoBoSystemService.BoBoSecureDesktopBridge host, int cooldownMs)
        {
            if (host == null) return;
            int nowTick = Environment.TickCount;
            int prevTick = Volatile.Read(ref lastTick);
            if (unchecked(nowTick - prevTick) >= cooldownMs &&
                Interlocked.CompareExchange(ref lastTick, nowTick, prevTick) == prevTick)
            {
                try { host.RequestKeyframe(); } catch { }
            }
        }

        private static void SendBitrateUpdated(
            ActiveClientConnection conn,
            BoBoSystemService.BoBoSecureDesktopBridge host,
            int userTargetBps,
            int runningWireBps,
            int effEncKbps,
            int fps)
        {
            if (conn == null) return;
            int actualEnc = host != null ? host.ActualBitrateKbps : 0;
            if (actualEnc <= 0) actualEnc = effEncKbps;
            var note = new Dictionary<string, object>();
            note["type"] = "BITRATE_UPDATED";
            note["bitrateKbps"] = runningWireBps;
            note["targetBitrateKbps"] = userTargetBps > 0 ? userTargetBps : runningWireBps;
            note["encoderBitrateKbps"] = actualEnc;
            note["fps"] = fps;
            conn.SendJsonHighPriorityFireAndForget(note);
        }

        private static void NotifyAbrBackpressure(
            BoBoAdaptiveBitrateController abr,
            BoBoSystemService.BoBoSecureDesktopBridge host,
            HostUdpSession udpSess,
            ActiveClientConnection conn)
        {
            if (abr == null || host == null) return;
            // When BoBo-BWE v9 owns active UDP media pacing & RS-FEC, avoid stomping it with legacy v8.2 backpressure slashes.
            if (udpSess != null && udpSess.IsActivated && (abr.IsV9Active || udpSess.IsV9FeedbackPeer)) return;
            int nextBps, nextFps;
            if (abr.OnCongestionBackpressure(out nextBps, out nextFps))
            {
                int effEnc = nextBps;
                if (udpSess != null) udpSess.ApplyWireBudget(ResolveRequestedWireBudgetKbps(abr, udpSess, nextBps), abr.CurrentSignal, out effEnc);
                host.SetBitrate(effEnc);
                host.SetFps(nextFps);
                SendBitrateUpdated(conn, host, abr.TargetBitrateKbps, nextBps, effEnc, nextFps);
            }
        }

        private static void SendLockedServiceNoticeIfNeeded(
            ActiveClientConnection conn,
            BoBoSystemService.BoBoSecureDesktopBridge bridge,
            ref int lastNoticeTick,
            string code,
            string message)
        {
            if (conn == null || bridge == null) return;
            if (bridge.IsUsingSystemHelper || BoBoSystemService.IsRunningAsSystem()) return;
            int now = Environment.TickCount;
            int prev = Volatile.Read(ref lastNoticeTick);
            if (prev != 0 && unchecked(now - prev) < 8000) return;
            if (Interlocked.CompareExchange(ref lastNoticeTick, now, prev) != prev) return;
            var note = new Dictionary<string, object>();
            note["type"] = "HOST_NOTICE";
            note["code"] = code ?? "LOCK_SERVICE_NEEDED";
            note["message"] = message;
            conn.SendJsonHighPriorityFireAndForget(note);
        }

        private sealed class HostUdpSession : IDisposable
        {
            [DllImport("winmm.dll")]
            private static extern uint timeBeginPeriod(uint uPeriod);

            [DllImport("winmm.dll")]
            private static extern uint timeEndPeriod(uint uPeriod);

            private sealed class QueuedVideoFrame
            {
                internal byte[] H264;
                internal bool IsKey;
                internal bool IsHevc;
                internal int Width;
                internal int Height;
                internal uint TimestampMs;
                internal long EnqueuedTicks;
            }

            private const int MaxRetransmitShardsPerWindow = 48;
            private const double RetransmitWindowMs = 50.0;
            private readonly BoBoUdpCrypto crypto;
            private readonly UdpClient udp;
            private readonly BoBoUdpInputCodec inputCodec = new BoBoUdpInputCodec();
            private readonly Action onActivity;
            private readonly Action<BoBoInputPacket> onInput;
            private readonly Action onRequestKeyframe;
            private readonly Action<double, double, double, int> onTelemetry;
            private readonly Action onPacerBackpressure;
            private readonly Action<int> onPathPromoted;
            private readonly Action<int> onBacklogChanged;
            private readonly bool initialIsLanClient;
            private readonly bool loopbackIsTailnetProxy;
            private long nonLanWarmupStartTicks;
            private readonly bool interleavedFec;
            private readonly bool nackEnabled;
            private readonly BoBoUdpRetransmitCache retransmitCache;
            private readonly object rtxBudgetGate = new object();
            private long rtxWindowStartTicks;
            private int rtxSentInWindow;
            private readonly object sendGate = new object();
            private readonly object candGate = new object();
            private readonly List<IPEndPoint> punchTargets = new List<IPEndPoint>(20);
            private long fastPunchUntilTicks;
            private bool punchLoopRunning;
            private readonly object videoQueueGate = new object();
            private readonly Queue<QueuedVideoFrame> videoQueue = new Queue<QueuedVideoFrame>(4);
            private long queuedVideoBytes;
            private long pacingInFlightBytes;
            private volatile bool pacingKeyframeActive;
            private int lastReportedBacklogMs;
            private long lastBacklogReportTicks;
            private readonly ManualResetEventSlim videoWake = new ManualResetEventSlim(false);
            private readonly Thread videoPacerThread;

            private IPEndPoint remoteEp;
            private volatile bool activated;
            private volatile bool disposed;
            private volatile int activePathRank;
            private long lastActiveEpRxTicks;
            private volatile int pacingBitrateKbps;
            private double pacingHeadroom = 1.12;
            private bool dropUntilKeyframe;
            private int nextFrameId;
            private int nextCursorSeq;
            private volatile bool audioRedEnabled;
            private readonly object audioRedGate = new object();
            private uint nextAudioSeq;
            private byte[] prevAudioData;
            private int prevAudioRate;
            private int prevAudioCh;
            private int prevAudioSamples;
            private bool prevAudioIsAac;
            private long prevAudioTicks;
            private long lastPliTicks;
            private long lastOverflowPliTicks;
            private long lastExplicitSelectTicks;
            private long lastConfirmedClientRxTicks;
            private long suppressActivationUntilTicks;
            private double recentLossPct;
            private double recentRttMs;
            private double recentJitterMs;
            private int burstLossStreak;
            private volatile bool rsFecEnabled;
            private volatile int activeRsStripeK;
            private volatile int activeRsParityM;
            private int hasOwdFeedback;
            private int v9FeedbackPeer;
            private double latestOwdQueueMs;
            private double latestOwdTrendMs;
            private int latestMaxBurstLen;
            private long sentWireBytesTotal;
            private long sendRateSampleTicks = Stopwatch.GetTimestamp();
            private long sendRateSampleBytes;
            private int recentSendKbps;

            internal HostUdpSession(
                uint sessionId,
                byte[] key32,
                BoBoUdpCipherMode cipherMode,
                UdpClient sharedUdp,
                int initialBitrateKbps,
                bool interleavedFec,
                bool nackEnabled,
                Action activityHandler,
                Action<BoBoInputPacket> inputHandler,
                Action keyframeHandler,
                Action<double, double, double, int> telemetryHandler,
                Action backpressureHandler,
                Action<int> pathPromotedHandler = null,
                bool isLanClientHint = false,
                Action<int> backlogChangedHandler = null,
                bool loopbackIsTailnetProxyHint = false)
            {
                crypto = new BoBoUdpCrypto(sessionId, key32, true, cipherMode);
                udp = sharedUdp;
                pacingBitrateKbps = Math.Max(600, initialBitrateKbps);
                initialIsLanClient = isLanClientHint;
                loopbackIsTailnetProxy = loopbackIsTailnetProxyHint;
                nonLanWarmupStartTicks = isLanClientHint ? 0 : Stopwatch.GetTimestamp();
                onActivity = activityHandler;
                onInput = inputHandler;
                onRequestKeyframe = keyframeHandler;
                onTelemetry = telemetryHandler;
                onPacerBackpressure = backpressureHandler;
                onPathPromoted = pathPromotedHandler;
                onBacklogChanged = backlogChangedHandler;
                this.interleavedFec = interleavedFec;
                this.nackEnabled = nackEnabled;
                if (nackEnabled) retransmitCache = new BoBoUdpRetransmitCache();

                videoPacerThread = new Thread(VideoPacerLoop)
                {
                    IsBackground = true,
                    Name = "BoBoHostUdpPacer",
                    Priority = ThreadPriority.AboveNormal
                };
                videoPacerThread.Start();
            }

            private BoBoNatTraversal.RouterPortMappingLease routerLease;
            private BoBoCongestionSignal lastCongestionSignal = BoBoCongestionSignal.Normal;
            private volatile IPEndPoint v8RelayUdpEp;
            private volatile byte[] v8UdpHeader21;

            internal void ConfigureV8UdpRoom(IPEndPoint relayUdpEp, string sessionTokenHex)
            {
                if (disposed || relayUdpEp == null || string.IsNullOrEmpty(sessionTokenHex)) return;
                byte[] hdr = BoBoSignalingClient.TryBuildBop8Header(sessionTokenHex, true);
                if (hdr == null) return;
                v8RelayUdpEp = relayUdpEp;
                v8UdpHeader21 = hdr;
                // Register host UDP NAT mapping on relay immediately so client's first Hello is forwarded without wait
                try
                {
                    BoBoNatTraversal.SendDualStack(udp.Client, hdr, hdr.Length, relayUdpEp);
                    BoBoNatTraversal.SendDualStack(udp.Client, hdr, hdr.Length, relayUdpEp);
                }
                catch { }
            }

            internal uint SessionId { get { return crypto.SessionId; } }
            internal bool IsActivated { get { return activated && !disposed && remoteEp != null; } }
            internal long TotalSentWireBytes { get { return Interlocked.Read(ref sentWireBytesTotal); } }

            internal int GetRecentSendKbps(long nowTicks)
            {
                long prevTicks = Interlocked.Read(ref sendRateSampleTicks);
                long curBytes = Interlocked.Read(ref sentWireBytesTotal);
                double sec = (nowTicks - prevTicks) / (double)Stopwatch.Frequency;
                if (sec >= 0.20 && Interlocked.CompareExchange(ref sendRateSampleTicks, nowTicks, prevTicks) == prevTicks)
                {
                    long prevBytes = Interlocked.Exchange(ref sendRateSampleBytes, curBytes);
                    long dBytes = curBytes - prevBytes;
                    if (dBytes < 0) dBytes = 0;
                    int kbps = (int)Math.Round((dBytes * 8.0) / (sec * 1000.0));
                    Volatile.Write(ref recentSendKbps, kbps);
                }
                return Volatile.Read(ref recentSendKbps);
            }

            internal void AttachRouterLease(BoBoNatTraversal.RouterPortMappingLease lease)
            {
                if (lease == null) return;
                BoBoNatTraversal.RouterPortMappingLease prev = Interlocked.Exchange(ref routerLease, lease);
                if (prev != null && !object.ReferenceEquals(prev, lease))
                {
                    try { prev.Dispose(); } catch { }
                }
                if (disposed)
                {
                    BoBoNatTraversal.RouterPortMappingLease cur = Interlocked.Exchange(ref routerLease, null);
                    if (cur != null) { try { cur.Dispose(); } catch { } }
                }
            }

            internal int ResolveWireBudgetForEncoderTarget(int desiredEncoderKbps)
            {
                return BoBoUdpFec.ComputeWireBudgetForEncoderTarget(
                    desiredEncoderKbps,
                    Volatile.Read(ref recentLossPct),
                    nackEnabled,
                    Volatile.Read(ref recentRttMs),
                    Volatile.Read(ref recentJitterMs),
                    Volatile.Read(ref burstLossStreak),
                    crypto.ActiveOverheadBytes);
            }

            internal void ResetNonLanWarmup()
            {
                if (activePathRank < 60 && !initialIsLanClient)
                {
                    Interlocked.Exchange(ref nonLanWarmupStartTicks, Stopwatch.GetTimestamp());
                }
            }

            internal void ConfigureRsFec(bool enabled)
            {
                rsFecEnabled = enabled;
            }

            internal bool IsV9FeedbackPeer { get { return Volatile.Read(ref v9FeedbackPeer) != 0; } }

            internal bool TryGetLatestOwdFeedback(out double owdQueueMs, out double owdTrendMs, out int maxBurstLen)
            {
                if (Volatile.Read(ref hasOwdFeedback) != 0)
                {
                    owdQueueMs = Volatile.Read(ref latestOwdQueueMs);
                    owdTrendMs = Volatile.Read(ref latestOwdTrendMs);
                    maxBurstLen = Volatile.Read(ref latestMaxBurstLen);
                    return true;
                }
                owdQueueMs = 0.0;
                owdTrendMs = 0.0;
                maxBurstLen = 0;
                return false;
            }

            internal int ApplyV9Allocation(BoBoMediaAllocation alloc)
            {
                lastCongestionSignal = alloc.Signal;
                pacingBitrateKbps = Math.Max(600, Math.Min(BoBoUdpFec.MaxWireBudgetKbps, alloc.PacerWireKbps));
                Volatile.Write(ref pacingHeadroom, Math.Max(0.75, Math.Min(1.30, alloc.PacingHeadroom)));
                activeRsStripeK = alloc.RsStripeDataShards;
                activeRsParityM = alloc.RsParityPerStripe;
                return Math.Max(450, Math.Min(BoBoUdpFec.MaxEncoderBitrateKbps, alloc.EncoderBitrateKbps));
            }

            internal int ApplyWireBudget(int totalWireBudgetKbps, BoBoCongestionSignal signal, out int effectiveEncoderKbps)
            {
                int boundedWire = totalWireBudgetKbps;
                if (activePathRank < 60 && !initialIsLanClient && boundedWire > 12000)
                {
                    long wTicks = Interlocked.Read(ref nonLanWarmupStartTicks);
                    if (wTicks != 0)
                    {
                        double elapsedMs = (Stopwatch.GetTimestamp() - wTicks) * 1000.0 / Stopwatch.Frequency;
                        if (elapsedMs < 400.0) boundedWire = Math.Min(boundedWire, 12000);
                        else if (elapsedMs < 800.0) boundedWire = Math.Min(boundedWire, 18000);
                        else if (elapsedMs < 1200.0) boundedWire = Math.Min(boundedWire, 24000);
                    }
                }
                int wireKbps;
                double drainMargin;
                int groupSize;
                BoBoUdpFec.ComputeWireBudgetAllocation(
                    boundedWire,
                    Volatile.Read(ref recentLossPct),
                    nackEnabled,
                    Volatile.Read(ref recentRttMs),
                    Volatile.Read(ref recentJitterMs),
                    Volatile.Read(ref burstLossStreak),
                    crypto.ActiveOverheadBytes,
                    signal,
                    out effectiveEncoderKbps,
                    out wireKbps,
                    out drainMargin,
                    out groupSize);
                lastCongestionSignal = signal;
                pacingBitrateKbps = wireKbps;
                Volatile.Write(ref pacingHeadroom, Math.Max(1.04, Math.Min(1.25, drainMargin)));
                return effectiveEncoderKbps;
            }

            internal void SetPacingBitrate(int kbps)
            {
                if (kbps >= 600 && kbps <= BoBoUdpFec.MaxWireBudgetKbps)
                {
                    int _;
                    ApplyWireBudget(kbps, lastCongestionSignal, out _);
                }
            }

            internal void SetPacingProfile(int kbps, double headroomFactor)
            {
                if (kbps >= 600 && kbps <= BoBoUdpFec.MaxWireBudgetKbps) pacingBitrateKbps = kbps;
                double clamped = Math.Max(1.05, Math.Min(1.50, headroomFactor));
                Volatile.Write(ref pacingHeadroom, clamped);
            }

            internal void Deactivate(double suppressActivationMs = 0.0)
            {
                activated = false;
                activePathRank = 0;
                Interlocked.Exchange(ref lastActiveEpRxTicks, 0);
                Interlocked.Exchange(ref lastExplicitSelectTicks, 0);
                Interlocked.Exchange(ref lastConfirmedClientRxTicks, 0);
                long suppressUntil = suppressActivationMs > 0.0
                    ? (Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * (suppressActivationMs / 1000.0)))
                    : 0L;
                Interlocked.Exchange(ref suppressActivationUntilTicks, suppressUntil);
                Volatile.Write(ref recentLossPct, 0.0);
                Volatile.Write(ref recentRttMs, 0.0);
                Volatile.Write(ref recentJitterMs, 0.0);
                Volatile.Write(ref burstLossStreak, 0);
                Volatile.Write(ref pacingHeadroom, 1.12);
                Interlocked.Exchange(ref lastPliTicks, 0);
                lock (videoQueueGate)
                {
                    videoQueue.Clear();
                    queuedVideoBytes = 0;
                    dropUntilKeyframe = false;
                }
                Interlocked.Exchange(ref pacingInFlightBytes, 0);
                pacingKeyframeActive = false;
                ReportTransportBacklog(Stopwatch.GetTimestamp(), true);
                if (retransmitCache != null) retransmitCache.Clear();
            }

            internal bool TryDeactivateIfStale(long nowTicks, double staleTimeoutMs = 4500.0)
            {
                if (!ShouldDeactivateStaleHostUdp(IsActivated, Interlocked.Read(ref lastConfirmedClientRxTicks), nowTicks, Stopwatch.Frequency, staleTimeoutMs))
                    return false;
                Deactivate(0.0);
                return true;
            }

            private void ReportTransportBacklog(long nowTicks, bool force = false)
            {
                Action<int> cb = onBacklogChanged;
                if (cb == null || disposed) return;
                long qBytes = Math.Max(0L, Interlocked.Read(ref queuedVideoBytes));
                long pBytes = Math.Max(0L, Interlocked.Read(ref pacingInFlightBytes));
                long totalBytes = qBytes + pBytes;
                int kbps = Math.Max(600, pacingBitrateKbps);
                int backlogMs = totalBytes <= 0L ? 0 : (int)Math.Min(2000.0, (totalBytes * 8.0) / kbps);
                int prev = Volatile.Read(ref lastReportedBacklogMs);
                long prevTicks = Interlocked.Read(ref lastBacklogReportTicks);
                double elapsedMs = prevTicks == 0 ? 1000.0 : ((nowTicks - prevTicks) * 1000.0 / Stopwatch.Frequency);
                if (force || (backlogMs == 0 && prev > 0) || Math.Abs(backlogMs - prev) >= 15 || elapsedMs >= 35.0)
                {
                    Volatile.Write(ref lastReportedBacklogMs, backlogMs);
                    Interlocked.Exchange(ref lastBacklogReportTicks, nowTicks);
                    try { cb(backlogMs); } catch { }
                }
            }

            private int CurrentRetransmitWindowCap()
            {
                // Cap NACK retransmissions to <= ~25% of current paced wire budget so lossy links never amplify queue bloat
                int scaled = (pacingBitrateKbps * (int)RetransmitWindowMs) / (8 * 1120 * 4);
                return Math.Max(2, Math.Min(MaxRetransmitShardsPerWindow, scaled));
            }

            private bool HasRetransmitBudget(long nowTicks)
            {
                lock (rtxBudgetGate)
                {
                    if (rtxWindowStartTicks == 0 ||
                        ((nowTicks - rtxWindowStartTicks) * 1000.0 / Stopwatch.Frequency) >= RetransmitWindowMs)
                    {
                        rtxWindowStartTicks = nowTicks;
                        rtxSentInWindow = 0;
                    }
                    return rtxSentInWindow < CurrentRetransmitWindowCap();
                }
            }

            private bool TryConsumeRetransmitBudget(long nowTicks)
            {
                lock (rtxBudgetGate)
                {
                    if (rtxWindowStartTicks == 0 ||
                        ((nowTicks - rtxWindowStartTicks) * 1000.0 / Stopwatch.Frequency) >= RetransmitWindowMs)
                    {
                        rtxWindowStartTicks = nowTicks;
                        rtxSentInWindow = 0;
                    }
                    if (rtxSentInWindow >= CurrentRetransmitWindowCap()) return false;
                    rtxSentInWindow++;
                    return true;
                }
            }

            internal void PunchRemoteCandidates(List<BoBoUdpCandidate> candidates, CancellationToken ct)
            {
                UpdateRemoteCandidates(candidates, ct);
            }

            internal void UpdateRemoteCandidates(List<BoBoUdpCandidate> candidates, CancellationToken ct)
            {
                if (disposed || candidates == null || candidates.Count == 0) return;
                List<IPEndPoint> expanded = BoBoNatTraversal.ExpandPunchEndpoints(candidates, 24);
                if (expanded.Count == 0) return;

                bool startLoop = false;
                lock (candGate)
                {
                    for (int i = 0; i < expanded.Count && punchTargets.Count < 24; i++)
                    {
                        IPEndPoint ep = expanded[i];
                        bool exists = false;
                        for (int j = 0; j < punchTargets.Count; j++)
                        {
                            if (punchTargets[j].Equals(ep)) { exists = true; break; }
                        }
                        if (!exists) punchTargets.Add(ep);
                    }
                    long until = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 4;
                    if (until > Interlocked.Read(ref fastPunchUntilTicks))
                    {
                        Interlocked.Exchange(ref fastPunchUntilTicks, until);
                    }
                    if (!punchLoopRunning && punchTargets.Count > 0)
                    {
                        punchLoopRunning = true;
                        startLoop = true;
                    }
                }
                if (startLoop)
                {
                    Task _punchLoop = Task.Run(delegate { return IcePunchLoopAsync(ct); });
                }
            }

            private async Task IcePunchLoopAsync(CancellationToken ct)
            {
                try
                {
                    while (!disposed && !ct.IsCancellationRequested)
                    {
                        if (!activated || activePathRank < 40)
                        {
                            IPEndPoint[] snapshot;
                            lock (candGate)
                            {
                                snapshot = punchTargets.ToArray();
                            }
                            byte[] punchProbe = snapshot.Length > 0 ? crypto.BuildStatelessPunchProbe() : null;
                            if (punchProbe != null)
                            {
                                for (int i = 0; i < snapshot.Length && !disposed && !ct.IsCancellationRequested; i++)
                                {
                                    SendRawDatagram(punchProbe, snapshot[i]);
                                }
                            }

                            long until = Interlocked.Read(ref fastPunchUntilTicks);
                            if (Stopwatch.GetTimestamp() < until)
                            {
                                await Task.Delay(45, ct).ConfigureAwait(false);
                            }
                            else
                            {
                                // Wait up to ~1.4s in short steps so newly arrived STUN candidates wake fast burst promptly.
                                for (int s = 0; s < 7 && !disposed && !ct.IsCancellationRequested; s++)
                                {
                                    if (activePathRank >= 40 || Stopwatch.GetTimestamp() < Interlocked.Read(ref fastPunchUntilTicks))
                                        break;
                                    await Task.Delay(200, ct).ConfigureAwait(false);
                                }
                            }
                        }
                        else
                        {
                            await Task.Delay(250, ct).ConfigureAwait(false);
                        }
                    }
                }
                catch { }
                finally
                {
                    lock (candGate) { punchLoopRunning = false; }
                }
            }

            internal void HandleIncomingDatagram(byte[] buf, int length, IPEndPoint sender)
            {
                if (disposed || sender == null) return;
                sender = BoBoNatTraversal.NormalizeRemoteEndPoint(sender) ?? sender;
                long nowTicks = Stopwatch.GetTimestamp();

                if (crypto.TryVerifyStatelessPunchProbe(buf, length))
                {
                    if (onActivity != null) { try { onActivity(); } catch { } }
                    if (!IPAddress.IsLoopback(sender.Address) && BoBoNatTraversal.IsAllowedRemoteCandidateIp(sender.Address))
                    {
                        lock (candGate)
                        {
                            bool exists = false;
                            for (int j = 0; j < punchTargets.Count; j++)
                            {
                                if (punchTargets[j].Equals(sender)) { exists = true; break; }
                            }
                            if (!exists && punchTargets.Count < 24) punchTargets.Add(sender);
                        }
                    }
                    return;
                }

                BoBoUdpPacketType ptype;
                uint seq;
                byte[] plain;
                if (!crypto.TryOpen(buf, length, out ptype, out seq, out plain)) return;
                if (onActivity != null) { try { onActivity(); } catch { } }

                if (ptype == BoBoUdpPacketType.Hello)
                {
                    int incRank = 30;
                    bool forceSel = false;
                    bool probeOnly = false;
                    bool explicitSwitch = false;
                    if (plain != null && plain.Length >= 14 &&
                        plain[0] == 0x42 && plain[1] == 0x4F && plain[2] == 0x37 && plain[3] == 0x34)
                    {
                        incRank = plain[8];
                        forceSel = (plain[9] & 1) != 0;
                        probeOnly = (plain[9] & 2) != 0;
                        explicitSwitch = (plain[9] & 4) != 0;
                    }

                    if (probeOnly)
                    {
                        // Non-disruptive RTT/loss probe for quality-based path comparison; never hijacks active remoteEp.
                        SendSealed(BoBoUdpPacketType.HelloAck, plain, 0, plain.Length, sender);
                        return;
                    }
                    if (!activated && !ShouldAllowUdpActivationAfterFallback(nowTicks, Interlocked.Read(ref suppressActivationUntilTicks)))
                    {
                        return;
                    }

                    IPEndPoint curEp = remoteEp;
                    long prevRx = Interlocked.Read(ref lastActiveEpRxTicks);
                    double silentMs = prevRx == 0 ? 10000.0 : ((nowTicks - prevRx) * 1000.0 / Stopwatch.Frequency);
                    bool sameEp = curEp != null && sender.Equals(curEp);
                    // Ignore stale lower-rank backup probes while higher-rank path is healthy unless client explicitly switches path
                    if (!explicitSwitch && activated && incRank < activePathRank && silentMs <= 1800.0)
                    {
                        return;
                    }

                    SendSealed(BoBoUdpPacketType.HelloAck, plain, 0, plain != null ? plain.Length : 0, sender);

                    long prevExplicitTicks = Interlocked.Read(ref lastExplicitSelectTicks);
                    double sinceExplicitMs = prevExplicitTicks == 0 ? -1.0 : ((nowTicks - prevExplicitTicks) * 1000.0 / Stopwatch.Frequency);
                    if (ShouldAllowUdpHelloSwitch(activated, explicitSwitch, forceSel, sameEp, incRank, activePathRank, silentMs, sinceExplicitMs))
                    {
                        int prevRank = activated ? activePathRank : 0;
                        bool epChanged = curEp == null || !sameEp;
                        remoteEp = sender;
                        activePathRank = incRank;
                        Interlocked.Exchange(ref lastActiveEpRxTicks, nowTicks);
                        if (forceSel || explicitSwitch)
                        {
                            Interlocked.Exchange(ref lastExplicitSelectTicks, nowTicks);
                        }
                        bool first = !activated;
                        activated = true;
                        if (first || forceSel || explicitSwitch)
                        {
                            Interlocked.Exchange(ref lastConfirmedClientRxTicks, nowTicks);
                        }
                        if ((first || (explicitSwitch && epChanged)) && onRequestKeyframe != null)
                        {
                            long prevPli = Interlocked.Read(ref lastPliTicks);
                            double sincePliMs = prevPli == 0 ? 1000.0 : ((nowTicks - prevPli) * 1000.0 / Stopwatch.Frequency);
                            if (first || sincePliMs >= 450.0)
                            {
                                Interlocked.Exchange(ref lastPliTicks, nowTicks);
                                try { onRequestKeyframe(); } catch { }
                            }
                        }
                        if (incRank >= 40 && (prevRank < 40 || (incRank >= 60 && prevRank < 60)) && onPathPromoted != null)
                        {
                            int promotedRank = incRank;
                            bool senderIsLoopbackProxy = IPAddress.IsLoopback(sender.Address) &&
                                (loopbackIsTailnetProxy || BoBoEmbeddedTailnet.Default.IsRunning);
                            bool senderIsLan = !senderIsLoopbackProxy &&
                                !BoBoEmbeddedTailnet.Default.IsKnownTailnetVirtualIp(sender.Address) &&
                                (IPAddress.IsLoopback(sender.Address) || BoBoProtocol.IsPrivateLanIp(sender.Address.ToString()));
                            if (promotedRank >= 60 && !senderIsLan) promotedRank = sender.AddressFamily == AddressFamily.InterNetworkV6 ? 50 : 45;
                            activePathRank = promotedRank;
                            Task _pr = Task.Run(delegate { try { onPathPromoted(promotedRank); } catch { } });
                        }
                        else if (explicitSwitch && epChanged && !first && onPathPromoted != null)
                        {
                            int switchRank = Math.Max(1, incRank);
                            Task _sw = Task.Run(delegate { try { onPathPromoted(-switchRank); } catch { } });
                        }
                    }
                    return;
                }

                IPEndPoint activeEp = remoteEp;
                if (ptype == BoBoUdpPacketType.Ping && plain != null && plain.Length == 4 &&
                    plain[0] == 0x50 && plain[1] == 0x55 && plain[2] == 0x4E && plain[3] == 0x43)
                {
                    SendSealed(BoBoUdpPacketType.Pong, plain, 0, plain.Length, sender);
                    return;
                }

                if (activeEp == null)
                {
                    remoteEp = sender;
                    activeEp = sender;
                }
                bool fromActiveEp = sender.Equals(activeEp);
                if (!fromActiveEp)
                {
                    long prevActRx = Interlocked.Read(ref lastActiveEpRxTicks);
                    double actSilenceMs = prevActRx == 0 ? 10000.0 : ((nowTicks - prevActRx) * 1000.0 / Stopwatch.Frequency);
                    bool updateActiveEp;
                    if (!ShouldAcceptNonMatchingUdpSender(sender, activeEp, ptype, actSilenceMs, out updateActiveEp))
                    {
                        return;
                    }
                    if (updateActiveEp)
                    {
                        remoteEp = sender;
                        activeEp = sender;
                        if (IPAddress.IsLoopback(sender.Address))
                        {
                            activePathRank = BoBoUdpCandidate.GetRankForKind(BoBoUdpCandidate.KindTsNet);
                        }
                        fromActiveEp = true;
                    }
                }
                if (fromActiveEp)
                {
                    Interlocked.Exchange(ref lastActiveEpRxTicks, nowTicks);
                    Interlocked.Exchange(ref lastConfirmedClientRxTicks, nowTicks);
                }

                if (ptype == BoBoUdpPacketType.Input)
                {
                    List<BoBoInputPacket> packets = inputCodec.ParseAndDeduplicate(plain);
                    if (onInput != null)
                    {
                        for (int i = 0; i < packets.Count; i++)
                        {
                            try { onInput(packets[i]); } catch { }
                        }
                    }
                    return;
                }

                if (ptype == BoBoUdpPacketType.Ping)
                {
                    SendSealed(BoBoUdpPacketType.Pong, plain, 0, plain.Length, sender);
                    return;
                }

                if (ptype == BoBoUdpPacketType.Nack && nackEnabled && retransmitCache != null && plain != null)
                {
                    // High-RTT / severe-loss circuit breaker aligned with client 450/550ms NACK window
                    if (Volatile.Read(ref recentRttMs) >= 550.0 || Volatile.Read(ref recentLossPct) >= 22.0) return;
                    List<BoBoUdpNackRequest> requests = BoBoUdpNackCodec.Decode(plain);
                    if (requests.Count > 0)
                    {
                        for (int i = 0; i < requests.Count && IsActivated; i++)
                        {
                            if (!HasRetransmitBudget(nowTicks)) break;
                            BoBoUdpNackRequest req = requests[i];
                            byte[] shard = retransmitCache.TryGetForRetransmit(req.FrameId, req.ShardIdx, nowTicks);
                            if (shard != null)
                            {
                                if (!TryConsumeRetransmitBudget(nowTicks)) break;
                                SendSealed(BoBoUdpPacketType.VideoShard, shard, 0, shard.Length, sender);
                            }
                        }
                    }
                    return;
                }

                if (ptype == BoBoUdpPacketType.Feedback && plain != null && plain.Length >= 11)
                {
                    double lossPct = BoBoUdpCrypto.ReadUInt16LE(plain, 0) / 100.0;
                    double rttMs = BoBoUdpCrypto.ReadUInt16LE(plain, 2) / 10.0;
                    double jitterMs = BoBoUdpCrypto.ReadUInt16LE(plain, 4) / 10.0;
                    byte flags = plain[10];
                    int recvKbps = (plain.Length >= 15) ? (int)Math.Min(int.MaxValue, BoBoUdpCrypto.ReadUInt32LE(plain, 11)) : 0;
                    if (plain.Length >= 21 && (plain[20] & 2) != 0)
                    {
                        Volatile.Write(ref v9FeedbackPeer, 1);
                    }
                    if (plain.Length >= 21 && (plain[20] & 1) != 0)
                    {
                        short owdTrendX10 = unchecked((short)BoBoUdpCrypto.ReadUInt16LE(plain, 15));
                        ushort owdQueueX10 = BoBoUdpCrypto.ReadUInt16LE(plain, 17);
                        int burstLen = plain[19];
                        Volatile.Write(ref latestOwdTrendMs, owdTrendX10 / 10.0);
                        Volatile.Write(ref latestOwdQueueMs, owdQueueX10 / 10.0);
                        Volatile.Write(ref latestMaxBurstLen, burstLen);
                        Volatile.Write(ref hasOwdFeedback, 1);
                    }
                    Volatile.Write(ref recentLossPct, lossPct);
                    Volatile.Write(ref recentRttMs, rttMs);
                    Volatile.Write(ref recentJitterMs, jitterMs);
                    int prevStreak = Volatile.Read(ref burstLossStreak);
                    Volatile.Write(ref burstLossStreak, (lossPct >= 1.5 || jitterMs >= 22.0) ? Math.Min(6, prevStreak + 1) : Math.Max(0, prevStreak - 1));
                    if (onTelemetry != null)
                    {
                        try { onTelemetry(rttMs, lossPct, jitterMs, recvKbps); } catch { }
                    }
                    if ((flags & 1) != 0 && onRequestKeyframe != null)
                    {
                        long now = Stopwatch.GetTimestamp();
                        long prev = Interlocked.Read(ref lastPliTicks);
                        double elapsedMs = prev == 0 ? 1000.0 : ((now - prev) * 1000.0 / Stopwatch.Frequency);
                        if (elapsedMs >= 450.0 && Interlocked.CompareExchange(ref lastPliTicks, now, prev) == prev)
                        {
                            try { onRequestKeyframe(); } catch { }
                        }
                    }
                }
            }

            internal void SendVideoFrame(byte[] h264, bool isKey, int w, int h, uint tsMs, bool isHevc = false)
            {
                if (!IsActivated || h264 == null || h264.Length == 0) return;

                long now = Stopwatch.GetTimestamp();
                bool overflow = false;
                bool deferredDropPli = false;
                lock (videoQueueGate)
                {
                    if (!IsActivated) return;
                    if (dropUntilKeyframe && !isKey)
                    {
                        deferredDropPli = true;
                    }
                    else
                    {
                        if (isKey)
                        {
                            videoQueue.Clear();
                            queuedVideoBytes = 0;
                            dropUntilKeyframe = false;
                        }

                        // Bitrate-aware queue age: allow an IDR to finish pacing on 2-6 Mbps cross-ISP links without killing following P-frames.
                        bool highRate = pacingBitrateKbps >= 30000;
                        int maxQueueFrames = highRate ? 16 : 12;
                        bool headIsKey = videoQueue.Count > 0 && videoQueue.Peek().IsKey;
                        bool pacingKeyNow = pacingKeyframeActive;
                        long keyBudgetMs = (long)((Math.Max(120000L, Interlocked.Read(ref pacingInFlightBytes)) * 8.0) / Math.Max(600, pacingBitrateKbps)) + 180L;
                        long maxQueueAgeMs = (headIsKey || pacingKeyNow)
                            ? Math.Max(450L, Math.Min(1200L, keyBudgetMs))
                            : Math.Max(140L, Math.Min(360L, highRate ? 140L : (pacingBitrateKbps < 6000 ? 320L : 180L)));
                        overflow = videoQueue.Count >= maxQueueFrames || (videoQueue.Count > 0 &&
                            now - videoQueue.Peek().EnqueuedTicks >= Stopwatch.Frequency * maxQueueAgeMs / 1000L);
                        if (overflow)
                        {
                            videoQueue.Clear();
                            queuedVideoBytes = 0;
                            dropUntilKeyframe = true;
                        }
                        else
                        {
                            videoQueue.Enqueue(new QueuedVideoFrame
                            {
                                H264 = h264,
                                IsKey = isKey,
                                IsHevc = isHevc,
                                Width = w,
                                Height = h,
                                TimestampMs = tsMs,
                                EnqueuedTicks = now
                            });
                            queuedVideoBytes += h264.Length;
                            try { videoWake.Set(); } catch (ObjectDisposedException) { }
                        }
                    }
                }
                if (deferredDropPli)
                {
                    // Ensure dropUntilKeyframe never stalls silently if the original overflow PLI was rate-limited.
                    double minDropPliMs = Math.Max(850.0, Volatile.Read(ref recentRttMs) * 1.6);
                    long prevOv = Interlocked.Read(ref lastOverflowPliTicks);
                    double elapsedOvMs = prevOv == 0 ? 10000.0 : ((now - prevOv) * 1000.0 / Stopwatch.Frequency);
                    if (elapsedOvMs >= minDropPliMs &&
                        Interlocked.CompareExchange(ref lastOverflowPliTicks, now, prevOv) == prevOv)
                    {
                        Interlocked.Exchange(ref lastPliTicks, now);
                        if (onRequestKeyframe != null) { try { onRequestKeyframe(); } catch { } }
                    }
                    return;
                }
                ReportTransportBacklog(now, isKey || overflow);

                if (overflow)
                {
                    if (onPacerBackpressure != null) { try { onPacerBackpressure(); } catch { } }
                    double minOverflowPliMs = Math.Max(850.0, Volatile.Read(ref recentRttMs) * 1.6);
                    long prevOv = Interlocked.Read(ref lastOverflowPliTicks);
                    double elapsedOvMs = prevOv == 0 ? 10000.0 : ((now - prevOv) * 1000.0 / Stopwatch.Frequency);
                    if (elapsedOvMs >= minOverflowPliMs &&
                        Interlocked.CompareExchange(ref lastOverflowPliTicks, now, prevOv) == prevOv)
                    {
                        Interlocked.Exchange(ref lastPliTicks, now);
                        if (onRequestKeyframe != null) { try { onRequestKeyframe(); } catch { } }
                    }
                }
            }

            private void VideoPacerLoop()
            {
                int packetHeadersBytes = crypto.ActiveOverheadBytes + 48; // UDP plus IPv6 header
                long ticksPerMs = Stopwatch.Frequency / 1000;
                long nextSendTick = 0;
                bool timer1ms = false;
                try { timer1ms = timeBeginPeriod(1) == 0; } catch { }
                try
                {
                    while (!disposed)
                    {
                        QueuedVideoFrame frame = null;
                        lock (videoQueueGate)
                        {
                            if (disposed) break;
                            if (videoQueue.Count > 0)
                            {
                                frame = videoQueue.Dequeue();
                                queuedVideoBytes = Math.Max(0L, queuedVideoBytes - frame.H264.Length);
                            }
                            else
                            {
                                queuedVideoBytes = 0;
                                try { videoWake.Reset(); } catch (ObjectDisposedException) { break; }
                            }
                        }

                        if (frame == null)
                        {
                            Interlocked.Exchange(ref pacingInFlightBytes, 0);
                            pacingKeyframeActive = false;
                            ReportTransportBacklog(Stopwatch.GetTimestamp());
                            try { videoWake.Wait(); } catch (ObjectDisposedException) { break; }
                            continue;
                        }

                        IPEndPoint ep = remoteEp;
                        if (!IsActivated || ep == null) continue;

                        uint fid = unchecked((uint)Interlocked.Increment(ref nextFrameId));
                        List<byte[]> shards = BoBoUdpFec.BuildVideoShards(
                            fid, frame.TimestampMs, frame.Width, frame.Height, frame.IsKey, frame.H264,
                            Volatile.Read(ref recentLossPct), interleavedFec, nackEnabled,
                            Volatile.Read(ref recentRttMs), Volatile.Read(ref recentJitterMs), Volatile.Read(ref burstLossStreak),
                            frame.IsHevc, rsFecEnabled, activeRsStripeK, activeRsParityM);
                        int dataShardCount = (frame.H264.Length + BoBoUdpFec.DefaultSendShardPayloadBytes - 1) / BoBoUdpFec.DefaultSendShardPayloadBytes;
                        if (retransmitCache != null) retransmitCache.BeginFrame(fid, dataShardCount);
                        double headroom = Volatile.Read(ref pacingHeadroom);
                        double bytesPerSec = Math.Max(600.0, pacingBitrateKbps * headroom) * 125.0;
                        double ticksPerByte = Stopwatch.Frequency / bytesPerSec;
                        bool cleanLanFastBurst = activePathRank >= 60
                            && !frame.IsKey
                            && frame.H264.Length <= 262144
                            && pacingBitrateKbps >= 16000
                            && Volatile.Read(ref recentRttMs) < 12.0
                            && Volatile.Read(ref recentLossPct) < 0.2
                            && lastCongestionSignal == BoBoCongestionSignal.Normal;
                        int maxBurstBytes = (activePathRank >= 60 && Volatile.Read(ref recentRttMs) < 40.0)
                            ? (pacingBitrateKbps > 80000 ? 262144 : 131072)
                            : 16384;
                        int burstAllowanceBytes = Math.Max(4600, Math.Min(maxBurstBytes, (int)(bytesPerSec * (activePathRank >= 60 ? 0.016 : 0.006))));
                        long burstTicks = (long)(burstAllowanceBytes * ticksPerByte);
                        long spinThreshold = ticksPerMs * 2L;
                        long totalFrameWireBytes = 0;
                        for (int s = 0; s < shards.Count; s++) totalFrameWireBytes += shards[s].Length + packetHeadersBytes;
                        pacingKeyframeActive = frame.IsKey;
                        Interlocked.Exchange(ref pacingInFlightBytes, totalFrameWireBytes);
                        ReportTransportBacklog(Stopwatch.GetTimestamp(), frame.IsKey);

                        long fastWireBytes = 0;
                        for (int i = 0; i < shards.Count && IsActivated; i++)
                        {
                            if (!cleanLanFastBurst)
                            {
                                long now = Stopwatch.GetTimestamp();
                                while (nextSendTick - now >= spinThreshold && IsActivated)
                                {
                                    Thread.Sleep(1);
                                    now = Stopwatch.GetTimestamp();
                                }
                                while (nextSendTick > now && IsActivated)
                                {
                                    Thread.SpinWait(64);
                                    now = Stopwatch.GetTimestamp();
                                }
                                if (!IsActivated) break;
                                byte[] pacedShard = shards[i];
                                SendSealed(BoBoUdpPacketType.VideoShard, pacedShard, 0, pacedShard.Length, ep);
                                if (retransmitCache != null) retransmitCache.StoreSentShard(fid, pacedShard);
                                Interlocked.Add(ref pacingInFlightBytes, -(long)(pacedShard.Length + packetHeadersBytes));
                                if ((i & 7) == 7) ReportTransportBacklog(now);
                                nextSendTick = Math.Max(nextSendTick, now - burstTicks) +
                                    (long)((pacedShard.Length + packetHeadersBytes) * ticksPerByte);
                                continue;
                            }
                            byte[] shard = shards[i];
                            SendSealed(BoBoUdpPacketType.VideoShard, shard, 0, shard.Length, ep);
                            if (retransmitCache != null) retransmitCache.StoreSentShard(fid, shard);
                            fastWireBytes += shard.Length + packetHeadersBytes;
                        }
                        Interlocked.Exchange(ref pacingInFlightBytes, 0);
                        pacingKeyframeActive = false;
                        ReportTransportBacklog(Stopwatch.GetTimestamp());
                        if (cleanLanFastBurst)
                        {
                            long nowEnd = Stopwatch.GetTimestamp();
                            long wireTicks = (long)(fastWireBytes * ticksPerByte);
                            nextSendTick = Math.Min(nowEnd + spinThreshold, Math.Max(nowEnd, nextSendTick) + wireTicks);
                        }
                    }
                }
                finally
                {
                    if (timer1ms) { try { timeEndPeriod(1); } catch { } }
                }
            }

            internal void ConfigureAudioRed(bool enable)
            {
                audioRedEnabled = enable;
            }

            internal void SendAudioFrame(int sr, int ch, int samples, byte[] audioData, bool isAac = false)
            {
                IPEndPoint ep = remoteEp;
                if (!activated || disposed || ep == null || audioData == null || audioData.Length == 0) return;
                if (audioRedEnabled)
                {
                    byte[] redPayload;
                    long nowTicks = Stopwatch.GetTimestamp();
                    lock (audioRedGate)
                    {
                        uint seq = ++nextAudioSeq;
                        bool canAttachPrev = prevAudioData != null &&
                            prevAudioRate == sr &&
                            prevAudioCh == ch &&
                            prevAudioIsAac == isAac &&
                            (nowTicks - prevAudioTicks) <= (Stopwatch.Frequency * 180L / 1000L);
                        redPayload = BoBoUdpAudioRedReceiver.BuildRedPayload(
                            seq, isAac, sr, ch, samples, audioData,
                            canAttachPrev, prevAudioSamples, prevAudioData);
                        prevAudioData = audioData;
                        prevAudioRate = sr;
                        prevAudioCh = ch;
                        prevAudioSamples = samples;
                        prevAudioIsAac = isAac;
                        prevAudioTicks = nowTicks;
                    }
                    if (redPayload != null)
                    {
                        SendSealed(BoBoUdpPacketType.AudioRed, redPayload, 0, redPayload.Length, ep);
                        return;
                    }
                }
                byte[] payload = BoBoProtocol.BuildAudioPayload(sr, ch, samples, audioData);
                SendSealed(isAac ? BoBoUdpPacketType.AudioAac : BoBoUdpPacketType.Audio, payload, 0, payload.Length, ep);
            }

            internal void SendCursorShape(byte[] payload)
            {
                IPEndPoint ep = remoteEp;
                if (!activated || disposed || ep == null) return;
                byte[] buf = new byte[4 + payload.Length];
                uint seq = unchecked((uint)Interlocked.Increment(ref nextCursorSeq));
                BoBoUdpCrypto.WriteUInt32LE(buf, 0, seq);
                Buffer.BlockCopy(payload, 0, buf, 4, payload.Length);
                SendSealed(BoBoUdpPacketType.CursorShape, buf, 0, buf.Length, ep);
                SendSealed(BoBoUdpPacketType.CursorShape, buf, 0, buf.Length, ep);
            }

            private void SendRawDatagram(byte[] packet, IPEndPoint ep)
            {
                if (disposed || ep == null || packet == null) return;
                byte[] v8Hdr = v8UdpHeader21;
                IPEndPoint v8Ep = v8RelayUdpEp;
                byte[] wire = (v8Hdr != null && v8Ep != null && BoBoSignalingClient.SameEndPoint(ep, v8Ep))
                    ? BoBoSignalingClient.PrependHeader(v8Hdr, packet, packet.Length)
                    : packet;
                try { BoBoNatTraversal.SendDualStack(udp.Client, wire, wire.Length, ep); } catch { }
            }

            private void SendSealed(BoBoUdpPacketType type, byte[] plain, int off, int len, IPEndPoint ep)
            {
                if (disposed || ep == null) return;
                lock (sendGate)
                {
                    if (disposed) return;
                    // Seal inside sendGate so UDP sequence numbers match exact wire transmission order (~0.005ms per packet)
                    byte[] sealedPkt = crypto.Seal(type, plain, off, len);
                    if (sealedPkt == null) return;
                    byte[] v8Hdr = v8UdpHeader21;
                    IPEndPoint v8Ep = v8RelayUdpEp;
                    byte[] wire = (v8Hdr != null && v8Ep != null && BoBoSignalingClient.SameEndPoint(ep, v8Ep))
                        ? BoBoSignalingClient.PrependHeader(v8Hdr, sealedPkt, sealedPkt.Length)
                        : sealedPkt;
                    try
                    {
                        int sent = BoBoNatTraversal.SendDualStack(udp.Client, wire, wire.Length, ep);
                        if (sent > 0) Interlocked.Add(ref sentWireBytesTotal, sent);
                    }
                    catch { }
                }
            }

            public void Dispose()
            {
                disposed = true;
                activated = false;
                BoBoNatTraversal.RouterPortMappingLease lease = Interlocked.Exchange(ref routerLease, null);
                if (lease != null) { try { lease.Dispose(); } catch { } }
                lock (videoQueueGate) { videoQueue.Clear(); queuedVideoBytes = 0; }
                Interlocked.Exchange(ref pacingInFlightBytes, 0);
                pacingKeyframeActive = false;
                if (retransmitCache != null) retransmitCache.Clear();
                try { videoWake.Set(); } catch { }
                bool pacerExited = (videoPacerThread == null || !videoPacerThread.IsAlive);
                try
                {
                    if (!pacerExited && Thread.CurrentThread != videoPacerThread)
                    {
                        pacerExited = videoPacerThread.Join(400);
                    }
                }
                catch { }
                if (pacerExited)
                {
                    try { videoWake.Dispose(); } catch { }
                }
                crypto.Dispose();
            }
        }

        public void Dispose()
        {
            Stop();
        }

        private sealed class ActiveClientConnection : IDisposable
        {
            private sealed class PendingWrite
            {
                internal BoBoPacketType Type;
                internal uint FlagsOrTs;
                internal byte[] Payload;
                internal Action OnDone;
                internal TaskCompletionSource<bool> Completion;
                internal CancellationTokenRegistration CancelReg;
            }

            private readonly TcpClient tcp;
            private readonly CancellationTokenSource connCts = new CancellationTokenSource();
            private readonly ConcurrentQueue<PendingWrite> highPriorityQueue = new ConcurrentQueue<PendingWrite>();
            private readonly ConcurrentQueue<PendingWrite> mediaQueue = new ConcurrentQueue<PendingWrite>();
            private readonly object sendLoopGate = new object();
            private bool sendLoopRunning;
            private volatile bool disposed;
            private int sessionEndedSent;
            private SslStream ssl;

            internal Action OnFrameSent;
            internal Action<BoBoPacketType, int> OnFrameWritten;
            internal volatile string PeerNodeId = "";
            internal volatile string PeerThumbprint = "";

            internal ActiveClientConnection(TcpClient client)
            {
                tcp = client;
            }

            internal CancellationToken Token { get { return connCts.Token; } }
            internal bool WasEndedByHost { get { return Volatile.Read(ref sessionEndedSent) != 0; } }

            internal void AttachSsl(SslStream stream)
            {
                ssl = stream;
            }

            internal Task SendJsonSafeAsync(Dictionary<string, object> obj, CancellationToken ct)
            {
                if (ssl == null || disposed || connCts.IsCancellationRequested)
                    return Task.FromResult(true);

                var ser = new JavaScriptSerializer();
                ser.MaxJsonLength = BoBoProtocol.MaxControlPayloadBytes;
                byte[] bytes = Encoding.UTF8.GetBytes(ser.Serialize(obj));
                var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var item = new PendingWrite
                {
                    Type = BoBoPacketType.ControlJson,
                    FlagsOrTs = 0,
                    Payload = bytes,
                    Completion = tcs
                };
                if (ct.CanBeCanceled)
                {
                    item.CancelReg = ct.Register(delegate { tcs.TrySetCanceled(); });
                }
                EnqueueWrite(item, true);
                return tcs.Task;
            }

            internal void SendJsonHighPriorityFireAndForget(Dictionary<string, object> obj)
            {
                if (ssl == null || disposed || connCts.IsCancellationRequested) return;
                var ser = new JavaScriptSerializer();
                ser.MaxJsonLength = BoBoProtocol.MaxControlPayloadBytes;
                byte[] bytes = Encoding.UTF8.GetBytes(ser.Serialize(obj));
                EnqueueWrite(new PendingWrite
                {
                    Type = BoBoPacketType.ControlJson,
                    FlagsOrTs = 0,
                    Payload = bytes
                }, true);
            }

            internal Task<bool> SendFrameSafeAsync(BoBoPacketType type, uint flagsOrTs, byte[] payload, CancellationToken ct)
            {
                if (ssl == null || disposed || connCts.IsCancellationRequested)
                    return Task.FromResult(false);

                var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var item = new PendingWrite
                {
                    Type = type,
                    FlagsOrTs = flagsOrTs,
                    Payload = payload ?? new byte[0],
                    Completion = tcs
                };
                if (ct.CanBeCanceled)
                {
                    item.CancelReg = ct.Register(delegate { tcs.TrySetCanceled(); });
                }
                EnqueueWrite(item, false);
                return tcs.Task;
            }

            internal void SendFrameFireAndForget(BoBoPacketType type, uint flagsOrTs, byte[] payload, bool highPriority, Action onDone)
            {
                if (ssl == null || disposed || connCts.IsCancellationRequested)
                {
                    if (onDone != null) { try { onDone(); } catch { } }
                    return;
                }
                EnqueueWrite(new PendingWrite
                {
                    Type = type,
                    FlagsOrTs = flagsOrTs,
                    Payload = payload ?? new byte[0],
                    OnDone = onDone
                }, highPriority);
            }

            private void EnqueueWrite(PendingWrite item, bool highPriority)
            {
                if (highPriority) highPriorityQueue.Enqueue(item);
                else mediaQueue.Enqueue(item);

                bool startLoop = false;
                lock (sendLoopGate)
                {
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
            }

            private async Task DrainSendQueueAsync()
            {
                while (true)
                {
                    PendingWrite item;
                    // Always drain control/PONG/cursor packets BEFORE video/audio frames!
                    if (!highPriorityQueue.TryDequeue(out item) && !mediaQueue.TryDequeue(out item))
                    {
                        lock (sendLoopGate)
                        {
                            if (highPriorityQueue.IsEmpty && mediaQueue.IsEmpty)
                            {
                                sendLoopRunning = false;
                                return;
                            }
                        }
                        continue;
                    }

                    SslStream s = ssl;
                    if (s == null || disposed || connCts.IsCancellationRequested)
                    {
                        CompleteDroppedItem(item);
                        continue;
                    }

                    try
                    {
                        await BoBoProtocol.WriteFrameAsync(s, item.Type, item.FlagsOrTs, item.Payload, 0, item.Payload.Length, connCts.Token).ConfigureAwait(false);
                        Action<BoBoPacketType, int> writtenCb = OnFrameWritten;
                        if (writtenCb != null)
                        {
                            int wireBytes = (item.Payload != null ? item.Payload.Length : 0) + BoBoProtocol.HeaderBytes;
                            try { writtenCb(item.Type, wireBytes); } catch { }
                        }
                        Action sentCb = OnFrameSent;
                        if (sentCb != null) { try { sentCb(); } catch { } }
                        if (item.Completion != null) item.Completion.TrySetResult(true);
                    }
                    catch (Exception ex)
                    {
                        if (item.Completion != null) item.Completion.TrySetException(ex);
                        ForceClose("send failed");
                    }
                    finally
                    {
                        try { item.CancelReg.Dispose(); } catch { }
                        if (item.OnDone != null) { try { item.OnDone(); } catch { } }
                    }
                }
            }

            private static void CompleteDroppedItem(PendingWrite item)
            {
                try { item.CancelReg.Dispose(); } catch { }
                if (item.Completion != null) item.Completion.TrySetResult(false);
                if (item.OnDone != null) { try { item.OnDone(); } catch { } }
            }

            private void DrainRemainingOnClose()
            {
                PendingWrite dropped;
                while (highPriorityQueue.TryDequeue(out dropped))
                {
                    CompleteDroppedItem(dropped);
                }
                while (mediaQueue.TryDequeue(out dropped))
                {
                    CompleteDroppedItem(dropped);
                }
            }

            internal void SendSessionEndedAndClose(string code, string reason, bool allowAutoReconnect)
            {
                if (disposed || connCts.IsCancellationRequested)
                {
                    Interlocked.Exchange(ref sessionEndedSent, 1);
                    ForceClose(reason);
                    return;
                }
                if (Interlocked.Exchange(ref sessionEndedSent, 1) != 0 || ssl == null)
                {
                    ForceClose(reason);
                    return;
                }
                var payload = new Dictionary<string, object>();
                payload["type"] = "SESSION_ENDED";
                payload["code"] = string.IsNullOrEmpty(code) ? "SESSION_ENDED" : code;
                payload["reason"] = reason ?? "对方已结束本次远控会话";
                payload["allowAutoReconnect"] = allowAutoReconnect;
                Task sendTask = SendJsonSafeAsync(payload, CancellationToken.None);
                Task.Run(async delegate
                {
                    try { await Task.WhenAny(sendTask, Task.Delay(180)).ConfigureAwait(false); } catch { }
                    ForceClose(reason);
                });
            }

            internal void ForceClose(string reason)
            {
                try { connCts.Cancel(); } catch { }
                try { tcp.Close(); } catch { }
            }

            public void Dispose()
            {
                disposed = true;
                try { connCts.Cancel(); } catch { }
                try { tcp.Close(); } catch { }
                DrainRemainingOnClose();
                try { connCts.Dispose(); } catch { }
            }
        }
    }
}
