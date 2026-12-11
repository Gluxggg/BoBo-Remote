using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Theme = DualRemote.RemoteTheme;

namespace DualRemote
{
    internal enum EndpointSwitchOutcome
    {
        Switched,
        RolledBackToPrevious,
        ReconnectingFallback
    }

    /// <summary>
    /// BoBo Remote 原生一体化远程控制窗口：
    /// - 窗口模式配备简约浅色顶栏（静音按钮 +「控制中心」级联菜单按钮 + 醒目红色「退出远控」）；
    /// - 全屏模式自动交由可移动四边贴边隐藏方形悬浮球（StreamToolbarOverlay）承载同一套「控制中心」；
    /// - 锁鼠游戏模式下随时轻按 Ctrl+Alt 即可瞬间释放鼠标并唤出浮窗，支持 Ctrl+Alt+F/U/G/M/→ 等全套快捷键；
    /// - 宽敞 DPI 自适应连接中提醒卡片（含 BoBo 徽标、丝滑进度条、快捷键提示区与取消按钮）+ 顶部状态轻提示条；
    /// - 原生支持 1:1 实际大小、置顶小窗与透明度调节、实时 WASAPI 音量滑块、系统快捷键透传、仅查看模式、
    ///   截屏保存、连接瞬间立即开启被控端防窥以及断开自动锁屏。
    /// </summary>
    internal sealed class NativeStreamForm : Form
    {
        private string host;
        private readonly string hostDisplayName;
        private int targetPort = BoBoProtocol.DefaultTcpPort;
        private bool hostAudio;
        private bool preferHevc;
        private bool isCustomRelayRoute;
        private int relayUdpPort;
        private string v8RelayBaseUrl = "";
        private string v8TargetDeviceCode = "";
        private string customStunHost = "";
        private int customStunPort;
        private int qoeRelaySwitchCount;
        private double qoeRelaySwitchTotalMs;
        private bool preferCompressedAudio = true;
        private int currentWidth;
        private int currentHeight;
        private int currentFps;
        private int currentBitrateKbps;
        private int activeMonitorIndex;
        private List<BoBoMonitorDescriptor> remoteMonitors = new List<BoBoMonitorDescriptor>();
        private string currentModeTag;
        private bool windowedMode;
        private bool freeMouseMode;
        private bool hudVisible;

        // Stream Control Center live session state
        private int hostNativeWidth;
        private int hostNativeHeight;
        private int hostDisplayHz;
        private double lastPresentedFps;
        private int displayScalePercent = 100;
        private ControlResolutionMode resolutionMode = ControlResolutionMode.FollowHost;
        private bool autoBitrate = true;
        private ControlQualityTier qualityTier = ControlQualityTier.Auto;
        private bool trueColor;
        private bool hdrEnabled;
        private bool preserveNativeResolution;
        private bool preserveTierResolution;
        private int scaleMode = 1;
        private bool superDisplayMode;
        private bool lastSuperDisplayRequestEnabled;
        private int displayRequestId;
        private Size lastRequestedViewport;
        private bool lastRequestedFullscreen;
        private bool lastRequestedPreserveNative;
        private bool lastRequestedPreserveTier;
        private Size actualStreamSize;
        private BoBoDisplayState displayState;
        private readonly System.Windows.Forms.Timer superDisplayResizeTimer;
        private bool showDisplayResult;
        private bool miniWindowMode;
        private int miniWindowOpacity = 100;
        private int volumePercent = 100;
        private int lastNonZeroVolume = 100;
        private bool audioMuted;
        private bool lockHostOnDisconnect;
        private bool restoreHostAudioOnDisconnect = true;
        private bool remotePrivacyActive;
        private bool autoRemotePrivacyOnConnect;
        private bool sendSystemShortcuts = true;
        private int customBitrateKbps = 50000;
        private ControlMouseMode mouseMode = ControlMouseMode.Free;
        private bool micEnabled;
        private bool hideFloatBallInFullscreen;
        private bool showFloatBallInWindowed;
        private bool hasSavedPreMiniBounds;
        private bool wasFullscreenBeforeMini;
        private Rectangle savedPreMiniBounds;
        private static readonly Font CachedTopBarTitleFont = new Font("Microsoft YaHei UI", 9.2f, FontStyle.Bold);
        private static readonly Font CachedTopBarBtnFont = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Bold);
        private FlowLayoutPanel topBarActionsPanel;
        private bool uiResourcesCleanedUp;
        private double lastRttMs;
        private bool autoClipboardSync = true;
        private int sharpnessOverridePct = -1;
        private bool clipboardListenerRegistered;
        private readonly BoBoClipboardLoopGuard localClipboardGuard = new BoBoClipboardLoopGuard();

        // UI components
        private readonly Panel nativeTopBar;
        private readonly Panel mobileNavBar;
        private readonly PictureBox topBarLogo;
        private readonly Label topBarTitleLabel;
        private readonly TopBarTelemetryPill topBarTelemetryPill;
        private readonly Button topBarMousePillBtn;
        private readonly Button topBarMuteBtn;
        private readonly Button topBarFullscreenBtn;
        private readonly Button topBarControlCenterBtn;
        private readonly Button topBarExitBtn;
        private readonly Panel topBarWinSep;
        private readonly Button topBarWinMinBtn;
        private readonly Button topBarWinMaxBtn;
        private readonly Button topBarWinCloseBtn;
        private readonly Panel videoHost;
        private readonly ConnectingOverlayCard statusOverlay;
        private readonly NativeHudOverlay hudOverlay;
        private readonly StreamHintToast hintToast;
        private readonly WeakNetworkBanner weakNetBanner;
        private readonly FileTransferOverlayCard fileTransferCard;
        private readonly WeakNetworkAdvisoryEvaluator weakNetEval = new WeakNetworkAdvisoryEvaluator();
        private StreamControlCenterSession topBarMenuSession;
        private readonly SmoothWindowDragger windowDragger;
        private bool pendingMaxCaptionDrag;
        private Point maxCaptionDragStart;

        private readonly object procGate = new object();
        private BoBoStreamClient streamClient;
        private BoBoCoreInterop.BoBoClientNativeHandle nativeClient;
        private System.Windows.Forms.Timer statsTimer;
        private Rectangle lastMoveScreenBounds;
        private int sessionGeneration;
        private CancellationTokenSource launchCts;
        private bool closingIntentionally;
        private bool switchingQuality;
        private volatile bool remoteSessionConnected;
        private volatile bool firstFramePresented;
        private volatile bool hasEverPresentedFrame;
        private long streamStartedUtcTicks;
        private long lastPresentedFrameCount;
        private long lastPresentedAdvanceTicks;
        private bool stallIdrRequested;
        private bool secondStallIdrRequested;
        private bool stallTcpFallbackTriggered;
        private bool wasMinimizedDuringStream;
        private bool stallWarnShown;
        private bool reconnecting;
        private CancellationTokenSource reconnectCts;
        private string lastStalledEndpoint = "";
        private readonly System.Windows.Forms.Timer reconfigureAckTimer;
        private readonly System.Windows.Forms.Timer privacyAckTimer;
        private readonly System.Windows.Forms.Timer muteHostAckTimer;
        private readonly System.Windows.Forms.Timer clipboardSyncAckTimer;
        private readonly System.Windows.Forms.Timer disconnectPolicyAckTimer;
        private readonly System.Windows.Forms.Timer displayScaleAckTimer;
        private bool privacyPending;
        private bool privacyPendingTarget;
        private int privacyPendingReqId;
        private bool muteHostPending;
        private bool muteHostPendingTarget;
        private int muteHostPendingReqId;
        private bool clipboardSyncPending;
        private bool clipboardSyncPendingTarget;
        private int clipboardSyncPendingReqId;
        private bool disconnectPolicyPending;
        private bool disconnectPolicyPendingLock;
        private bool disconnectPolicyPendingRestore;
        private int disconnectPolicyPendingReqId;
        private bool lastConfirmedLockHostOnDisconnect;
        private bool lastConfirmedRestoreHostAudioOnDisconnect = true;
        private bool displayScalePending;
        private int displayScalePendingTarget;
        private int displayScalePendingReqId;
        private int lastConfirmedDisplayScalePercent = 100;
        private bool chroma444Pending;
        private bool chroma444PendingTarget;
        private bool reconfigurePending;
        private int latestReconfigureRequestId;
        private bool inFocusViewport;
        private bool inResizeViewport;
        private int lastConfirmedMonitorIndex;
        private int lastConfirmedWidth;
        private int lastConfirmedHeight;
        private int lastConfirmedFps;
        private int lastConfirmedBitrateKbps;
        private bool lastConfirmedAutoBitrate;
        private ControlQualityTier lastConfirmedQualityTier;
        private bool lastConfirmedTrueColor;
        private bool lastConfirmedPreferHevc;
        private bool lastConfirmedPreserveNative;
        private bool lastConfirmedPreserveTier;
        private bool lastConfirmedChroma444;
        private bool lastConfirmedHdrEnabled;
        private ControlResolutionMode lastConfirmedResolutionMode;
        private bool lastConfirmedSuperDisplay;
        private int lastConfirmedQualityScenario;
        private int lastConfirmedPacingMode;
        private int lastConfirmedSharpnessOverride = -1;
        private bool showReconfigureResultToast;
        private string lastConfirmedModeTag = "";
        private bool pendingPolicyAckToast;
        private string pinnedHostNodeId = "";
        private string pinnedHostThumbprint = "";
        private List<string> alternateEndpoints = new List<string>();
        private int lastTargetBitrateKbps;
        private int lastEncoderBitrateKbps;
        private int lastMeasuredSendKbps;
        private int lastMeasuredRecvKbps;
        private int localDisplayHz = 60;
        private int pacingMode = 0; // 0=低延迟直出, 1=平滑出画
        private int qualityScenario = 0; // 0=自动/自定义, 1=文字清晰, 2=动作流畅
        private bool chroma444Enabled = true; // V8 默认开启静帧真 RGB 4:4:4 无损文字精修（高刷动态期间零开销）
        private bool lastChroma444Active;
        private double lastDisplayedFps;
        private bool lastHasDxgiDisplayStats;
        private double lastFrameIntervalP50Ms;
        private double lastFrameIntervalP95Ms;
        private double lastFrameIntervalP99Ms;
        private double lastFrameIntervalMaxMs;
        private long lastDecodeDroppedFrames;
        private long lastNetIncompleteDrops;
        private long lastPacingSkippedFrames;
        private long lastDwmReplacedFrames;
        private long lastStutterOver50Ms;
        private readonly string qoeSessionId = Guid.NewGuid().ToString("N");
        private readonly long qoeSessionStartTicks = Stopwatch.GetTimestamp();
        private double qoeFirstFrameMs;
        private double qoeRttSum;
        private double qoeLossSum;
        private int qoeSampleCount;
        private int qoeFreezeOver250Count;
        private bool qoeSummaryRecorded;
        private int pendingReconfigRequestedFps;
        private bool waitingNewFrameAfterReconfig;
        private long presentedFramesAtReconfigAck;
        private long reconfigAckTicks;
        private string pendingReconfigConfirmedToast = "";
        private bool compactWeakNetActive;
        private string compactWeakNetReason = "";
        private int lastAppliedSharpnessPct = -1;
        private int runawayRttStrikes;
        private long lastRunawayGuardTicks;
        private bool hasSavedWindowedBounds;
        private Rectangle savedWindowedBounds;
        private string lastErrorMessage = "";
        private bool sessionFileTransferBusy;
        private bool sessionFileTransferStopping;
        private CancellationTokenSource sessionFileTransferCts;
        private List<string> lastFailedFilePaths = new List<string>();
        private RemoteFileBrowserDialog remoteFileBrowser;

        internal event Action<int> PlayerProcessStarted;
        internal event Action<bool> MouseModeChanged;
        internal event Action ToolbarHotkeyPressed;
        internal event Action BoundsMoved;
        internal event Action RestoreMainRequested;
        internal event Action ToggleWindowedRequested;
        internal event Action ToggleHudRequested;
        internal event Action ToggleLocalPrivacyRequested;
        internal event Action<bool> HostAudioPreferenceChanged;
        internal event Action<bool> AutoRemotePrivacyPreferenceChanged;
        internal event Action<ControlResolutionMode> ResolutionModePreferenceChanged;
        internal event Action<bool> LockHostOnDisconnectPreferenceChanged;
        internal event Action<bool> HideFloatBallPreferenceChanged;
        internal event Action<bool> ShowFloatBallWindowedPreferenceChanged;
        internal event Action<bool> SendSysKeysPreferenceChanged;
        internal event Action<int> CustomBitratePreferenceChanged;
        internal event Action<int> MiniOpacityPreferenceChanged;
        internal event Action<int> SharpnessPreferenceChanged;
        internal event Action<bool> AutoClipboardSyncPreferenceChanged;
        internal event Action<int> VolumePreferenceChanged;
        internal event Action StreamConnected;
        internal event Action<string> StatusUpdated;
        internal event Action<string> PairRequired;
        internal event Action SessionEnded;

        internal Func<bool> LocalPrivacyActiveProvider;
        internal Func<string> ConnectionRouteLabelProvider { get; set; }
        internal Func<Rectangle> FloatBallBoundsProvider;
        internal Func<StreamControlCenterSession> ExternalControlCenterProvider;
        internal Action CloseExternalControlCenterRequested;
        private double lastPacketLossPct;
        private double lastJitterMs;
        private long lastControlCenterStatsRefreshTicks;

        internal string Host { get { return host; } }
        internal int TargetPort { get { return targetPort; } }
        internal string HostDisplayName { get { return hostDisplayName; } }
        internal string PinnedHostNodeId { get { return pinnedHostNodeId ?? ""; } }
        internal string PinnedHostThumbprint { get { return pinnedHostThumbprint ?? ""; } }
        internal bool IsRemoteSessionConnected { get { return remoteSessionConnected; } }
        internal bool IsSessionOnlyHost { get { BoBoStreamClient sc = streamClient; return sc != null && sc.IsSessionOnly; } }
        internal string ConnectedRemotePlatform { get { BoBoStreamClient sc = streamClient; return sc != null ? (sc.RemotePlatform ?? BoBoProtocol.PlatformWindows) : BoBoProtocol.PlatformWindows; } }
        internal string ConnectedHostDeviceCode
        {
            get
            {
                BoBoStreamClient sc = streamClient;
                string nid = sc != null && !string.IsNullOrEmpty(sc.ConnectedHostNodeId) ? sc.ConnectedHostNodeId : pinnedHostNodeId;
                BoBoAuthorizedPeer peer = !string.IsNullOrEmpty(nid) ? BoBoIdentityStore.Default.FindPeerByNodeId(nid) : null;
                return peer != null ? (peer.DeviceCode ?? "") : "";
            }
        }
        internal bool IsWindowedMode { get { return windowedMode; } }
        internal bool IsFreeMouseMode { get { return freeMouseMode; } }
        internal bool IsHudVisible { get { return hudVisible; } }
        internal bool ShouldShowFloatingSquare
        {
            get
            {
                if (miniWindowMode) return false;
                if (!windowedMode) return !hideFloatBallInFullscreen;
                return showFloatBallInWindowed;
            }
        }
        internal int PlayerPid
        {
            get
            {
                return remoteSessionConnected ? Process.GetCurrentProcess().Id : 0;
            }
        }

        internal NativeStreamForm(
            string host,
            string hostDisplayName,
            int width,
            int height,
            int fps,
            int bitrateKbps,
            string modeTag,
            bool windowed,
            bool freeMouse,
            bool showHud,
            bool hostAudio,
            bool preferHevc,
            Icon appIcon,
            bool autoRemotePrivacy = false,
            bool lockHostOnDisconnect = false,
            bool hideFloatBallInFullscreen = false,
            bool showFloatBallInWindowed = false,
            bool sendSystemShortcuts = true,
            int miniOpacity = 100,
            bool superDisplay = true,
            int port = BoBoProtocol.DefaultTcpPort,
            bool preferCompressedAudio = true,
            int customBitrateKbps = 50000,
            bool forceAutoBitrate = false,
            bool forcePreserveNative = false,
            ControlResolutionMode initialResolutionMode = ControlResolutionMode.FollowHost,
            int initialSharpnessPreset = -1,
            bool initialAutoClipboardSync = true,
            int initialVolumePercent = 100)
        {
            this.host = host ?? "";
            this.targetPort = port > 0 && port <= 65535 ? port : BoBoProtocol.DefaultTcpPort;
            this.hostDisplayName = string.IsNullOrEmpty(hostDisplayName) ? this.host : hostDisplayName;
            this.currentWidth = width > 0 ? width : 1920;
            this.currentHeight = height > 0 ? height : 1080;
            this.hostNativeWidth = this.currentWidth;
            this.hostNativeHeight = this.currentHeight;
            this.currentFps = fps > 0 ? fps : 60;
            this.currentBitrateKbps = bitrateKbps > 0 ? bitrateKbps : 14000;
            this.autoBitrate = forceAutoBitrate || (this.currentBitrateKbps <= 12000 && this.currentBitrateKbps != 8000);
            this.qualityTier = StreamControlCenterModel.InferQualityTier(this.autoBitrate, this.currentBitrateKbps, this.currentWidth, this.currentHeight, this.currentFps);
            this.currentModeTag = string.IsNullOrEmpty(modeTag) ? (this.currentWidth + "x" + this.currentHeight + "@" + this.currentFps) : modeTag;
            this.windowedMode = windowed;
            this.freeMouseMode = freeMouse;
            this.mouseMode = freeMouse ? ControlMouseMode.Free : ControlMouseMode.Locked;
            this.hudVisible = showHud;
            this.hostAudio = hostAudio;
            this.preferHevc = preferHevc;
            this.trueColor = preferHevc && BoBoCoreInterop.IsHevcDecodeSupported();
            this.preserveNativeResolution = (initialResolutionMode != ControlResolutionMode.FollowLocal)
                && (forcePreserveNative || (this.qualityTier == ControlQualityTier.Original));
            this.preserveTierResolution = (initialResolutionMode != ControlResolutionMode.FollowLocal)
                && !this.autoBitrate &&
                (this.qualityTier == ControlQualityTier.StandardHd ||
                 this.qualityTier == ControlQualityTier.UltraHd ||
                 this.qualityTier == ControlQualityTier.Original);
            this.resolutionMode = initialResolutionMode;
            this.preferCompressedAudio = preferCompressedAudio;
            this.autoRemotePrivacyOnConnect = autoRemotePrivacy;
            this.lockHostOnDisconnect = lockHostOnDisconnect;
            this.hideFloatBallInFullscreen = hideFloatBallInFullscreen;
            this.showFloatBallInWindowed = showFloatBallInWindowed;
            this.sendSystemShortcuts = sendSystemShortcuts;
            this.customBitrateKbps = Math.Max(1000, Math.Min(BoBoUdpFec.MaxEncoderBitrateKbps, customBitrateKbps));
            this.miniWindowOpacity = Math.Max(50, Math.Min(100, miniOpacity));
            this.sharpnessOverridePct = initialSharpnessPreset < 0 ? -1 : Math.Max(0, Math.Min(100, initialSharpnessPreset));
            this.autoClipboardSync = initialAutoClipboardSync;
            this.volumePercent = Math.Max(0, Math.Min(100, initialVolumePercent));
            this.audioMuted = this.volumePercent <= 0;
            this.lastNonZeroVolume = this.volumePercent > 0 ? this.volumePercent : 100;
            reconfigureAckTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            reconfigureAckTimer.Tick += delegate
            {
                reconfigureAckTimer.Stop();
                if (!reconfigurePending || IsDisposed || closingIntentionally) return;
                reconfigurePending = false;
                RestoreConfirmedReconfigureSnapshot();
                ShowToastHint("远端未确认画质或屏幕切换，已恢复原档位");
            };
            privacyAckTimer = new System.Windows.Forms.Timer { Interval = 4000 };
            privacyAckTimer.Tick += delegate
            {
                privacyAckTimer.Stop();
                if (!privacyPending || IsDisposed || closingIntentionally) return;
                privacyPending = false;
                RefreshOpenControlCenter();
                ShowToastHint("未收到被控端防窥确认回执，当前保持" + (remotePrivacyActive ? "防窥开启" : "未防窥"));
            };
            muteHostAckTimer = new System.Windows.Forms.Timer { Interval = 4000 };
            muteHostAckTimer.Tick += delegate
            {
                muteHostAckTimer.Stop();
                if (!muteHostPending || IsDisposed || closingIntentionally) return;
                muteHostPending = false;
                RefreshOpenControlCenter();
                ShowToastHint("未收到被控端静音确认回执，当前保持" + (!hostAudio ? "被控端静音" : "被控端同步发声"));
            };
            clipboardSyncAckTimer = new System.Windows.Forms.Timer { Interval = 4000 };
            clipboardSyncAckTimer.Tick += delegate
            {
                clipboardSyncAckTimer.Stop();
                if (!clipboardSyncPending || IsDisposed || closingIntentionally) return;
                clipboardSyncPending = false;
                RefreshOpenControlCenter();
                ShowToastHint("未收到被控端剪贴板同步确认回执，当前保持" + (autoClipboardSync ? "双向开启" : "已暂停"));
            };
            lastConfirmedLockHostOnDisconnect = this.lockHostOnDisconnect;
            lastConfirmedRestoreHostAudioOnDisconnect = this.restoreHostAudioOnDisconnect;
            lastConfirmedDisplayScalePercent = this.displayScalePercent;
            disconnectPolicyAckTimer = new System.Windows.Forms.Timer { Interval = 4000 };
            disconnectPolicyAckTimer.Tick += delegate
            {
                disconnectPolicyAckTimer.Stop();
                if (!disconnectPolicyPending || IsDisposed || closingIntentionally) return;
                disconnectPolicyPending = false;
                pendingPolicyAckToast = false;
                lockHostOnDisconnect = lastConfirmedLockHostOnDisconnect;
                restoreHostAudioOnDisconnect = lastConfirmedRestoreHostAudioOnDisconnect;
                RefreshOpenControlCenter();
                ShowToastHint("未收到被控端断开策略确认回执，已恢复原设置");
            };
            displayScaleAckTimer = new System.Windows.Forms.Timer { Interval = 4000 };
            displayScaleAckTimer.Tick += delegate
            {
                displayScaleAckTimer.Stop();
                if (!displayScalePending || IsDisposed || closingIntentionally) return;
                displayScalePending = false;
                displayScalePercent = lastConfirmedDisplayScalePercent;
                RefreshOpenControlCenter();
                ShowToastHint("未收到被控端屏幕缩放确认回执，当前保持 " + displayScalePercent + "%");
            };
            SaveConfirmedReconfigureSnapshot();
            superDisplayMode = superDisplay && (initialResolutionMode == ControlResolutionMode.FollowLocal);
            superDisplayResizeTimer = new System.Windows.Forms.Timer { Interval = 350 };
            superDisplayResizeTimer.Tick += delegate
            {
                superDisplayResizeTimer.Stop();
                SendViewportIfChanged();
            };

            Text = BuildWindowTitle();
            if (appIcon != null) Icon = appIcon;
            BackColor = Theme.VideoBackdrop;
            KeyPreview = true;
            DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual;
            windowDragger = new SmoothWindowDragger(this, delegate(bool active) { if (!active) NotifyPostDragBoundsChanged(); });

            float dpi = Theme.GetDpiScale(this);
            int barH = Math.Max(36, (int)Math.Round(40 * dpi));

            videoHost = new Panel();
            videoHost.Dock = DockStyle.Fill;
            videoHost.BackColor = Theme.VideoBackdrop;
            videoHost.SizeChanged += delegate { SyncChildViewportSize(); };
            Controls.Add(videoHost);
            WireFileDropTarget(this);
            WireFileDropTarget(videoHost);

            // 窗口模式的远控顶栏
            nativeTopBar = new Panel();
            nativeTopBar.Dock = DockStyle.Top;
            nativeTopBar.Height = barH;
            nativeTopBar.BackColor = Theme.ChromeBg;
            nativeTopBar.Padding = new Padding((int)Math.Round(12 * dpi), (int)Math.Round(5 * dpi), (int)Math.Round(10 * dpi), (int)Math.Round(5 * dpi));
            nativeTopBar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var pen = new Pen(Theme.Divider, 1f))
                    e.Graphics.DrawLine(pen, 0, nativeTopBar.Height - 1, nativeTopBar.Width, nativeTopBar.Height - 1);
            };

            var leftFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Left,
                AutoSize = true,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                BackColor = Color.Transparent,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };

            topBarLogo = new PictureBox
            {
                Size = new Size((int)Math.Round(22 * dpi), (int)Math.Round(22 * dpi)),
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.Transparent,
                Margin = new Padding(0, (int)Math.Round(4 * dpi), (int)Math.Round(8 * dpi), 0)
            };
            Bitmap brandBmp = Theme.GetBrandCatCutoutBitmap() ?? Theme.GetBrandLogoBitmap();
            if (brandBmp != null) topBarLogo.Image = brandBmp;
            leftFlow.Controls.Add(topBarLogo);

            topBarTitleLabel = new Label
            {
                AutoSize = true,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = CachedTopBarTitleFont,
                ForeColor = Theme.Ink,
                BackColor = Color.Transparent,
                Margin = new Padding(0, (int)Math.Round(6 * dpi), (int)Math.Round(10 * dpi), 0)
            };
            leftFlow.Controls.Add(topBarTitleLabel);

            topBarTelemetryPill = new TopBarTelemetryPill(dpi);
            topBarTelemetryPill.Click += delegate
            {
                if (compactWeakNetActive)
                {
                    var _ = TriggerWeakNetDowngradeAsync();
                    FocusChildViewport();
                    return;
                }
                if (ToggleHudRequested != null) ToggleHudRequested();
                else SetHudVisible(!hudVisible);
                FocusChildViewport();
            };
            leftFlow.Controls.Add(topBarTelemetryPill);

            topBarMousePillBtn = CreateTopBarButton("锁鼠 · 按 Ctrl+Alt 释放", Theme.ButtonStyle.WarningSoft, Theme.Glyph.Lock, dpi);
            topBarMousePillBtn.Visible = false;
            topBarMousePillBtn.Click += delegate { ApplyMouseModeSelection(ControlMouseMode.Free, true); FocusChildViewport(); };
            leftFlow.Controls.Add(topBarMousePillBtn);

            var topBarActions = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                BackColor = Color.Transparent,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            topBarActionsPanel = topBarActions;

            topBarMuteBtn = CreateTopBarButton("", Theme.ButtonStyle.IconGhost, Theme.Glyph.Volume, dpi);
            topBarMuteBtn.Width = (int)Math.Round(34 * dpi);
            topBarMuteBtn.Click += delegate
            {
                if (audioMuted || volumePercent <= 0)
                {
                    audioMuted = false;
                    volumePercent = Math.Max(20, lastNonZeroVolume);
                }
                else
                {
                    lastNonZeroVolume = volumePercent;
                    audioMuted = true;
                    volumePercent = 0;
                }
                ApplyVolumeToNative();
                RefreshTopBarVisuals();
                if (VolumePreferenceChanged != null)
                    try { VolumePreferenceChanged(audioMuted ? 0 : volumePercent); } catch { }
                FocusChildViewport();
            };

            topBarFullscreenBtn = CreateTopBarButton("", Theme.ButtonStyle.IconGhost, Theme.Glyph.Expand, dpi);
            topBarFullscreenBtn.Width = (int)Math.Round(34 * dpi);
            topBarFullscreenBtn.AccessibleName = "进入全屏 (Ctrl+Alt+F)";
            topBarFullscreenBtn.Click += delegate { HandleToggleFullscreenRequest(); };

            topBarControlCenterBtn = CreateTopBarButton("控制中心", Theme.ButtonStyle.Chip, Theme.Glyph.Sliders, dpi);
            topBarControlCenterBtn.Click += delegate { ToggleTopBarControlCenter(); };

            topBarExitBtn = CreateTopBarButton("退出远控", Theme.ButtonStyle.DangerSoft, Theme.Glyph.Exit, dpi);
            topBarExitBtn.Click += delegate { DisconnectAndClose(true); };

            // Unified window caption buttons merged directly into the single stream header bar (eliminating redundant OS titlebar)
            topBarWinSep = new Panel
            {
                Width = 1,
                Height = Math.Max(14, (int)Math.Round(16 * dpi)),
                BackColor = Theme.StrokeStrong,
                Margin = new Padding((int)Math.Round(6 * dpi), (int)Math.Round(7 * dpi), (int)Math.Round(6 * dpi), 0)
            };
            int capBtnW = Math.Max(32, (int)Math.Round(34 * dpi));
            int capBtnH = Math.Max(26, (int)Math.Round(28 * dpi));
            topBarWinMinBtn = CreateTopBarButton("", Theme.ButtonStyle.Caption, Theme.Glyph.Minus, dpi);
            topBarWinMinBtn.Width = capBtnW;
            topBarWinMinBtn.Height = capBtnH;
            topBarWinMinBtn.Margin = new Padding(0, (int)Math.Round(1 * dpi), 0, 0);
            topBarWinMinBtn.AccessibleName = "最小化窗口";
            topBarWinMinBtn.Click += delegate { WindowState = FormWindowState.Minimized; };

            topBarWinMaxBtn = CreateTopBarButton("", Theme.ButtonStyle.Caption, Theme.Glyph.Maximize, dpi);
            topBarWinMaxBtn.Width = capBtnW;
            topBarWinMaxBtn.Height = capBtnH;
            topBarWinMaxBtn.Margin = new Padding(0, (int)Math.Round(1 * dpi), 0, 0);
            topBarWinMaxBtn.AccessibleName = "最大化窗口";
            topBarWinMaxBtn.Click += delegate
            {
                WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
            };

            topBarWinCloseBtn = CreateTopBarButton("", Theme.ButtonStyle.Close, Theme.Glyph.Close, dpi);
            topBarWinCloseBtn.Width = capBtnW;
            topBarWinCloseBtn.Height = capBtnH;
            topBarWinCloseBtn.Margin = new Padding(0, (int)Math.Round(1 * dpi), 0, 0);
            topBarWinCloseBtn.AccessibleName = "关闭并退出远控";
            topBarWinCloseBtn.Click += delegate { DisconnectAndClose(true); };

            topBarActions.Controls.Add(topBarMuteBtn);
            topBarActions.Controls.Add(topBarFullscreenBtn);
            topBarActions.Controls.Add(topBarControlCenterBtn);
            topBarActions.Controls.Add(topBarExitBtn);
            topBarActions.Controls.Add(topBarWinSep);
            topBarActions.Controls.Add(topBarWinMinBtn);
            topBarActions.Controls.Add(topBarWinMaxBtn);
            topBarActions.Controls.Add(topBarWinCloseBtn);

            nativeTopBar.Controls.Add(topBarActions);
            nativeTopBar.Controls.Add(leftFlow);

            // V6.2 手机被控快捷导航条（连接 Android 被控端时自动显现）
            mobileNavBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = Math.Max(32, (int)Math.Round(34 * dpi)),
                BackColor = Theme.ChromeBg,
                Padding = new Padding((int)Math.Round(10 * dpi), (int)Math.Round(3 * dpi), (int)Math.Round(10 * dpi), (int)Math.Round(3 * dpi)),
                Visible = false
            };
            var mobileNavFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                BackColor = Color.Transparent,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            Action<string, Theme.Glyph, int> addMobBtn = delegate(string label, Theme.Glyph glyph, int navAct)
            {
                Button mb = CreateTopBarButton(label, Theme.ButtonStyle.IconGhost, glyph, dpi);
                mb.Height = Math.Max(24, (int)Math.Round(26 * dpi));
                mb.MinimumSize = new Size(0, mb.Height);
                mb.Click += delegate
                {
                    BoBoStreamClient sc = streamClient;
                    if (sc != null && sc.IsConnected) sc.SendMobileNav(navAct);
                    FocusChildViewport();
                };
                mobileNavFlow.Controls.Add(mb);
            };
            addMobBtn("返回", Theme.Glyph.None, BoBoProtocol.MobileNavBack);
            addMobBtn("主页", Theme.Glyph.None, BoBoProtocol.MobileNavHome);
            addMobBtn("多任务", Theme.Glyph.Restore, BoBoProtocol.MobileNavRecents);
            addMobBtn("通知栏", Theme.Glyph.Bell, BoBoProtocol.MobileNavNotifications);
            addMobBtn("音量+", Theme.Glyph.Plus, BoBoProtocol.MobileNavVolumeUp);
            addMobBtn("音量-", Theme.Glyph.Minus, BoBoProtocol.MobileNavVolumeDown);
            addMobBtn("锁屏", Theme.Glyph.Lock, BoBoProtocol.MobileNavLock);
            mobileNavBar.Controls.Add(mobileNavFlow);
            Controls.Add(mobileNavBar);

            Controls.Add(nativeTopBar);
            AttachTopBarDrag(nativeTopBar);
            AttachTopBarDrag(leftFlow);
            AttachTopBarDrag(topBarLogo);
            AttachTopBarDrag(topBarTitleLabel);
            AttachTopBarDrag(mobileNavBar);
            WireFileDropTarget(nativeTopBar);
            WireFileDropTarget(topBarTitleLabel);
            WireFileDropTarget(topBarTelemetryPill);
            RefreshTopBarVisuals();

            // 宽敞精美的进入/连接提醒卡片（彻底解决旧版字块太挤、高 DPI 挤压的问题）
            statusOverlay = new ConnectingOverlayCard(
                this.hostDisplayName,
                this.currentModeTag,
                delegate { DisconnectAndClose(true); },
                delegate { RetryReconnectFromOverlay(); });
            Controls.Add(statusOverlay);
            statusOverlay.BringToFront();

            hudOverlay = new NativeHudOverlay();
            hintToast = new StreamHintToast();
            weakNetBanner = new WeakNetworkBanner(
                delegate
                {
                    weakNetEval.MarkDismissed(Stopwatch.GetTimestamp());
                    Task _dw = TriggerWeakNetDowngradeAsync();
                },
                delegate
                {
                    weakNetEval.MarkDismissed(Stopwatch.GetTimestamp());
                    SyncWeakNetworkBanner(false, "");
                });
            fileTransferCard = new FileTransferOverlayCard(
                delegate { CancelActiveFileTransfer(); },
                delegate { RetryFailedFileTransfer(); },
                delegate { FocusChildViewport(); });

            ApplyWindowStyle(windowedMode, true);
            CenterStatusOverlay();

            Shown += async delegate
            {
                RefreshLocalDisplayHz();
                CenterStatusOverlay();
                UpdateHudPosition();
                await StartOrRestartStreamInternalAsync();
            };

            Resize += delegate
            {
                CenterStatusOverlay();
                SyncChildViewportSize();
                SyncCompactOverlayModes();
                SyncTopBarResponsiveVisibility();
                UpdateHudPosition();
                if (BoundsMoved != null) { try { BoundsMoved(); } catch { } }
            };

            Move += delegate
            {
                if ((hudVisible && hudOverlay != null && hudOverlay.Visible) ||
                    (weakNetBanner != null && weakNetBanner.Visible) ||
                    (fileTransferCard != null && fileTransferCard.Visible) ||
                    (hintToast != null && hintToast.Visible))
                    UpdateHudPosition();
                if (windowDragger != null && windowDragger.IsDragging)
                    return;
                Screen scr = Screen.FromControl(this);
                Rectangle sb = scr != null ? scr.Bounds : Rectangle.Empty;
                if (sb != lastMoveScreenBounds)
                {
                    lastMoveScreenBounds = sb;
                    RefreshLocalDisplayHz();
                    if (BoundsMoved != null) { try { BoundsMoved(); } catch { } }
                }
            };

            Activated += delegate
            {
                FocusChildViewport();
                SyncLocalLockKeysToRemote();
                TryAutoForwardLocalClipboardToRemote();
            };

            KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Control && e.Alt && e.Shift && e.KeyCode == Keys.Q)
                {
                    e.Handled = true;
                    DisconnectAndClose(true);
                }
                else if (e.Control && e.Alt && e.Shift && e.KeyCode == Keys.B)
                {
                    e.Handled = true;
                    ApplyMouseModeSelection(ControlMouseMode.Free, false);
                    RaiseToolbarHotkey();
                }
                else if (e.Control && e.Alt && e.Shift && e.KeyCode == Keys.S)
                {
                    e.Handled = true;
                    if (ToggleHudRequested != null) ToggleHudRequested();
                    else SetHudVisible(!hudVisible);
                }
                else if (e.Control && e.Alt && !e.Shift && e.KeyCode == Keys.F)
                {
                    e.Handled = true;
                    HandleToggleFullscreenRequest();
                }
                else if (e.Control && e.Alt && !e.Shift && e.KeyCode == Keys.U)
                {
                    e.Handled = true;
                    ToggleMiniWindowMode();
                }
                else if (e.Control && e.Alt && !e.Shift && e.KeyCode == Keys.G)
                {
                    e.Handled = true;
                    ToggleHideFloatBallInFullscreen();
                }
                else if (e.Control && e.Alt && !e.Shift && e.KeyCode == Keys.M)
                {
                    e.Handled = true;
                    ApplyMouseModeSelection(freeMouseMode ? ControlMouseMode.Locked : ControlMouseMode.Free, true);
                }
                else if (e.Control && e.Alt && !e.Shift && e.KeyCode == Keys.Right)
                {
                    e.Handled = true;
                    SwitchNextRemoteDisplay();
                }
                else if (e.Control && e.Alt && !e.Shift && e.KeyCode == Keys.S)
                {
                    e.Handled = true;
                    CaptureScreenshotToPictures();
                }
                else if (e.Control && e.Alt && e.Shift && e.KeyCode == Keys.R)
                {
                    e.Handled = true;
                    CycleSharpnessPreset();
                }
                else if (e.Control && e.Alt && e.Shift && e.KeyCode == Keys.D)
                {
                    e.Handled = true;
                    ExportFramePacingBenchmarkReport();
                }
                else
                {
                    FocusChildViewport();
                }
            };

            FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                CloseTopBarControlCenter();
                CancelReconnectLoop();
                CancellationTokenSource ftCts = sessionFileTransferCts;
                sessionFileTransferCts = null;
                if (ftCts != null)
                {
                    try { ftCts.Cancel(); } catch { }
                    try { ftCts.Dispose(); } catch { }
                }
                if (remoteFileBrowser != null && !remoteFileBrowser.IsDisposed)
                {
                    try { remoteFileBrowser.Close(); } catch { }
                }
                if (!closingIntentionally)
                {
                    closingIntentionally = true;
                    RecordSessionQoESummaryOnce(hasEverPresentedFrame ? "USER_EXIT" : "ABORTED_BEFORE_FIRST_FRAME");
                    bool shouldLockRemote = lockHostOnDisconnect && (remoteSessionConnected || hasEverPresentedFrame);
                    CleanupSessionResources(true, shouldLockRemote, restoreHostAudioOnDisconnect);
                }
                try { if (hudOverlay != null && !hudOverlay.IsDisposed) hudOverlay.Close(); } catch { }
                try { if (hintToast != null && !hintToast.IsDisposed) hintToast.Close(); } catch { }
                try { if (weakNetBanner != null && !weakNetBanner.IsDisposed) weakNetBanner.Close(); } catch { }
                try { if (fileTransferCard != null && !fileTransferCard.IsDisposed) fileTransferCard.Close(); } catch { }
            };

            FormClosed += delegate
            {
                CleanupFormUiResources();
                if (SessionEnded != null)
                {
                    try { SessionEnded(); } catch { }
                }
            };
        }

        private void CleanupFormUiResources()
        {
            if (uiResourcesCleanedUp) return;
            uiResourcesCleanedUp = true;
            try { CloseTopBarControlCenter(); } catch { }
            try { reconfigureAckTimer.Stop(); reconfigureAckTimer.Dispose(); } catch { }
            try { privacyAckTimer.Stop(); privacyAckTimer.Dispose(); } catch { }
            try { muteHostAckTimer.Stop(); muteHostAckTimer.Dispose(); } catch { }
            try { clipboardSyncAckTimer.Stop(); clipboardSyncAckTimer.Dispose(); } catch { }
            try { disconnectPolicyAckTimer.Stop(); disconnectPolicyAckTimer.Dispose(); } catch { }
            try { displayScaleAckTimer.Stop(); displayScaleAckTimer.Dispose(); } catch { }
            try { superDisplayResizeTimer.Stop(); superDisplayResizeTimer.Dispose(); } catch { }
            if (windowDragger != null) { try { windowDragger.Dispose(); } catch { } }
            CancellationTokenSource ftCts = sessionFileTransferCts;
            sessionFileTransferCts = null;
            if (ftCts != null) { try { ftCts.Cancel(); ftCts.Dispose(); } catch { } }
            try { if (hudOverlay != null && !hudOverlay.IsDisposed) { hudOverlay.Close(); hudOverlay.Dispose(); } } catch { }
            try { if (hintToast != null && !hintToast.IsDisposed) { hintToast.Close(); hintToast.Dispose(); } } catch { }
            try { if (weakNetBanner != null && !weakNetBanner.IsDisposed) { weakNetBanner.Close(); weakNetBanner.Dispose(); } } catch { }
            try { if (fileTransferCard != null && !fileTransferCard.IsDisposed) { fileTransferCard.Close(); fileTransferCard.Dispose(); } } catch { }
            Engines.ReleaseCursorClip();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) CleanupFormUiResources();
            base.Dispose(disposing);
        }

        private static Button CreateTopBarButton(string text, Theme.ButtonStyle style, Theme.Glyph glyph, float dpi)
        {
            var btn = Theme.Action(text, style, glyph);
            int height = Math.Max(26, (int)Math.Round(28 * dpi));
            // The native Button measurement sees the caption, so include room for the painted glyph in its padding.
            int horizontalPadding = (int)Math.Round((glyph == Theme.Glyph.None ? 8 : 17) * dpi);
            btn.Dock = DockStyle.None;
            btn.Font = CachedTopBarBtnFont;
            btn.AutoSize = !string.IsNullOrEmpty(text);
            btn.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            btn.Size = new Size(btn.Width, height);
            btn.MinimumSize = new Size(0, height);
            btn.Padding = new Padding(horizontalPadding, 0, horizontalPadding, 0);
            btn.Margin = new Padding((int)Math.Round(6 * dpi), (int)Math.Round(dpi), 0, 0);
            btn.TabStop = false;
            return btn;
        }

        internal StreamControlCenterModel BuildControlCenterModel()
        {
            Size viewport = GetPhysicalVideoViewport();

            string displayLabel = "显示屏 1 (" + hostDisplayName + ")";
            if (remoteMonitors != null && remoteMonitors.Count > 0)
            {
                int idx = Math.Max(0, Math.Min(activeMonitorIndex, remoteMonitors.Count - 1));
                BoBoMonitorDescriptor m = remoteMonitors[idx];
                displayLabel = "显示屏 " + (idx + 1) + " / " + remoteMonitors.Count + " (" + m.Name + ")";
            }

            // Always expose the active selected target so Control Center highlight follows clicks immediately;
            // if Host rejects or clamps, RestoreConfirmedReconfigureSnapshot / ACK cleanly syncs the panel back.
            ControlQualityTier shownTier = qualityTier;
            bool shownAutoBitrate = autoBitrate;
            int shownBitrateKbps = currentBitrateKbps;
            int shownFps = currentFps;
            bool shownTrueColor = trueColor;

            return new StreamControlCenterModel
            {
                HostDisplayName = hostDisplayName,
                DisplayDeviceName = displayLabel,
                RemoteMonitors = remoteMonitors,
                SelectedMonitorIndex = activeMonitorIndex,
                OnSelectMonitor = SwitchRemoteDisplay,
                LocalDisplayWidth = GetLocalMonitorResolution().Width,
                LocalDisplayHeight = GetLocalMonitorResolution().Height,
                HostNativeWidth = hostNativeWidth > 0 ? hostNativeWidth : currentWidth,
                HostNativeHeight = hostNativeHeight > 0 ? hostNativeHeight : currentHeight,
                HostDisplayHz = hostDisplayHz,
                LocalDisplayHz = localDisplayHz,
                MeasuredFps = lastPresentedFps,
                DisplayedFps = lastDisplayedFps,
                HasDxgiDisplayStats = lastHasDxgiDisplayStats,
                FrameIntervalP99Ms = lastFrameIntervalP99Ms,
                LiveRttMs = lastRttMs,
                ChromaFormat = lastChroma444Active ? "RGB 4:4:4 无损" : "NV12 4:2:0",
                Chroma444Enabled = chroma444Enabled,
                Chroma444Active = lastChroma444Active,
                Chroma444Pending = chroma444Pending,
                Chroma444PendingTarget = chroma444PendingTarget,
                PacingMode = pacingMode,
                QualityScenario = qualityScenario,
                CurrentWidth = actualStreamSize.Width > 0 ? actualStreamSize.Width : currentWidth,
                CurrentHeight = actualStreamSize.Height > 0 ? actualStreamSize.Height : currentHeight,
                DisplayScalePercent = displayScalePercent,
                DisplayScalePending = displayScalePending,
                DisplayScalePendingTarget = displayScalePendingTarget,
                ResolutionMode = resolutionMode,
                BitrateKbps = shownBitrateKbps,
                TargetBitrateKbps = lastTargetBitrateKbps > 0 ? lastTargetBitrateKbps : shownBitrateKbps,
                EncoderBitrateKbps = lastEncoderBitrateKbps,
                MeasuredSendKbps = lastMeasuredSendKbps,
                MeasuredRecvKbps = lastMeasuredRecvKbps,
                CustomBitrateKbps = customBitrateKbps,
                AutoBitrate = shownAutoBitrate,
                QualityTier = shownTier,
                Fps = shownFps,
                ConfirmedFps = lastConfirmedFps > 0 ? lastConfirmedFps : shownFps,
                TrueColor = shownTrueColor,
                HdrEnabled = hdrEnabled,
                SharpnessPreset = sharpnessOverridePct,
                ReconfigurePending = reconfigurePending,
                PendingQualityTier = qualityTier,
                PendingAutoBitrate = autoBitrate,
                PendingBitrateKbps = currentBitrateKbps,
                PendingFps = currentFps,
                PendingTrueColor = trueColor,
                AutoClipboardSync = autoClipboardSync,
                ClipboardSyncPending = clipboardSyncPending,
                ClipboardSyncPendingTarget = clipboardSyncPendingTarget,
                IsSessionOnly = streamClient != null && streamClient.IsSessionOnly,
                AspectFit = scaleMode != 0,
                ScaleMode = scaleMode,
                SuperDisplayActive = superDisplayMode,
                SuperDisplayStatus = GetSuperDisplayStatus(),
                ConnectionRoute = GetConnectionPath(streamClient),
                MiniWindowMode = miniWindowMode,
                MiniWindowOpacity = miniWindowOpacity,
                IsFullscreen = !windowedMode && !miniWindowMode,
                VolumePercent = volumePercent,
                AudioMuted = audioMuted,
                LockHostOnDisconnect = lockHostOnDisconnect,
                DisconnectPolicyPending = disconnectPolicyPending,
                DisconnectPolicyPendingLock = disconnectPolicyPendingLock,
                DisconnectPolicyPendingRestore = disconnectPolicyPendingRestore,
                MuteHostAudio = !hostAudio,
                MuteHostPending = muteHostPending,
                MuteHostPendingTarget = muteHostPendingTarget,
                RestoreHostAudioOnDisconnect = restoreHostAudioOnDisconnect,
                RemotePrivacyActive = remotePrivacyActive,
                PrivacyPending = privacyPending,
                PrivacyPendingTarget = privacyPendingTarget,
                AutoRemotePrivacyOnConnect = autoRemotePrivacyOnConnect,
                LocalPrivacyActive = LocalPrivacyActiveProvider != null && LocalPrivacyActiveProvider(),
                SendSystemShortcuts = sendSystemShortcuts,
                MouseMode = mouseMode,
                MicEnabled = micEnabled,
                ShowNetworkStats = hudVisible,
                HideFloatBallInFullscreen = hideFloatBallInFullscreen,
                ShowFloatBallInWindowed = showFloatBallInWindowed,

                OnSelectResolution = async delegate(int w, int h, ControlResolutionMode mode)
                {
                    if (remoteSessionConnected && streamClient != null && streamClient.IsConnected && !reconfigurePending)
                    {
                        SaveConfirmedReconfigureSnapshot();
                    }
                    resolutionMode = mode;
                    if (mode == ControlResolutionMode.FollowLocal)
                    {
                        Size monSz = GetLocalMonitorResolution();
                        w = monSz.Width;
                        h = monSz.Height;
                        superDisplayMode = true;
                        preserveNativeResolution = false;
                        preserveTierResolution = false;
                        scaleMode = 1;
                        if (nativeClient != null) nativeClient.SetScaleMode(scaleMode);
                        showDisplayResult = true;
                        if (ResolutionModePreferenceChanged != null)
                            try { ResolutionModePreferenceChanged(ControlResolutionMode.FollowLocal); } catch { }
                        SendViewportIfChanged(true);
                        int nextBps = qualityTier == ControlQualityTier.Custom
                            ? currentBitrateKbps
                            : StreamControlCenterModel.ComputeTierBitrateKbps(qualityTier, w, h, currentFps);
                        string tag = h + "p" + currentFps + " · 跟随主控";
                        ShowToastHint("已切换为「跟随主控端」· 超级屏匹配 " + w + " × " + h + "（断开自动还原被控原屏）");
                        await SwitchQualityAsync(w, h, currentFps, nextBps, tag, true);
                    }
                    else if (mode == ControlResolutionMode.FollowHost)
                    {
                        int hw = hostNativeWidth > 0 ? hostNativeWidth : (w > 0 ? w : currentWidth);
                        int hh = hostNativeHeight > 0 ? hostNativeHeight : (h > 0 ? h : currentHeight);
                        superDisplayMode = false;
                        preserveNativeResolution = (qualityTier == ControlQualityTier.Original);
                        preserveTierResolution = !autoBitrate;
                        if (ResolutionModePreferenceChanged != null)
                            try { ResolutionModePreferenceChanged(ControlResolutionMode.FollowHost); } catch { }
                        SendViewportIfChanged(true);
                        int nextBps = qualityTier == ControlQualityTier.Custom
                            ? currentBitrateKbps
                            : StreamControlCenterModel.ComputeTierBitrateKbps(qualityTier, hw, hh, currentFps);
                        string tag = hh + "p" + currentFps + " · " + (nextBps / 1000) + "M";
                        ShowToastHint("已切换为「跟随被控端」· 保留主机原分辨率 " + hw + " × " + hh);
                        await SwitchQualityAsync(hw, hh, currentFps, nextBps, tag, false);
                    }
                    else
                    {
                        preserveNativeResolution = false;
                        preserveTierResolution = true;
                        SendViewportIfChanged(true);
                        int nextBps = qualityTier == ControlQualityTier.Custom
                            ? currentBitrateKbps
                            : StreamControlCenterModel.ComputeTierBitrateKbps(qualityTier, w, h, currentFps);
                        string tag = h + "p" + currentFps + " · " + (nextBps / 1000) + "M";
                        ShowToastHint("正在切换分辨率至 " + w + " × " + h + "（" + (nextBps / 1000) + " Mbps）…");
                        await SwitchQualityAsync(w, h, currentFps, nextBps, tag, superDisplayMode);
                    }
                },
                OnSelectDisplayScale = delegate(int pct)
                {
                    BoBoStreamClient scScale = streamClient;
                    if (scScale == null || !scScale.IsConnected || !remoteSessionConnected)
                    {
                        displayScalePending = false;
                        RefreshOpenControlCenter();
                        ShowToastHint("远控连接尚未建立，暂无法切换远端屏幕缩放");
                        return;
                    }
                    lastConfirmedDisplayScalePercent = displayScalePercent;
                    displayScalePending = true;
                    displayScalePendingTarget = pct;
                    displayScalePendingReqId = scScale.SendSetDisplayScale(activeMonitorIndex, pct);
                    displayScaleAckTimer.Stop();
                    displayScaleAckTimer.Start();
                    RefreshOpenControlCenter();
                    ShowToastHint("正在将远端屏幕缩放切换为 " + pct + "%（等待被控端确认）…");
                },
                OnToggleSuperDisplay = delegate
                {
                    ToggleSuperDisplayMode();
                },
                OnSwitchNextDisplay = delegate { SwitchNextRemoteDisplay(); },

                OnSelectBitrate = async delegate(int kbps, bool isAuto)
                {
                    qualityScenario = 0;
                    autoBitrate = isAuto;
                    qualityTier = StreamControlCenterModel.InferQualityTier(isAuto, kbps,
                        actualStreamSize.Width > 0 ? actualStreamSize.Width : currentWidth,
                        actualStreamSize.Height > 0 ? actualStreamSize.Height : currentHeight,
                        currentFps);
                    string label = isAuto ? "自动超清" : ((kbps / 1000) + " Mbps");
                    ShowToastHint("正在切换画质码率至 " + label + "…");
                    await SwitchQualityAsync(currentWidth, currentHeight, currentFps, kbps, currentHeight + "p" + currentFps + " · " + label);
                },
                OnSelectQualityTier = async delegate(ControlQualityTier tier, int kbps)
                {
                    if (remoteSessionConnected && streamClient != null && streamClient.IsConnected && !reconfigurePending)
                    {
                        SaveConfirmedReconfigureSnapshot();
                    }
                    qualityScenario = 0;
                    qualityTier = tier;
                    autoBitrate = (tier == ControlQualityTier.Auto);
                    bool keepFollowLocal = (resolutionMode == ControlResolutionMode.FollowLocal && superDisplayMode);
                    Size followLocalSz = keepFollowLocal ? GetLocalMonitorResolution() : Size.Empty;
                    int baseW = keepFollowLocal
                        ? followLocalSz.Width
                        : (hostNativeWidth > 0 ? hostNativeWidth : (actualStreamSize.Width > 0 ? actualStreamSize.Width : currentWidth));
                    int baseH = keepFollowLocal
                        ? followLocalSz.Height
                        : (hostNativeHeight > 0 ? hostNativeHeight : (actualStreamSize.Height > 0 ? actualStreamSize.Height : currentHeight));
                    int targetW = currentWidth;
                    int targetH = currentHeight;
                    if (tier == ControlQualityTier.Original)
                    {
                        Size origSize = StreamControlCenterModel.ResolveQualityTierSize(ControlQualityTier.Original, baseW, baseH);
                        targetW = origSize.Width;
                        targetH = origSize.Height;
                        preserveNativeResolution = !keepFollowLocal;
                        preserveTierResolution = !keepFollowLocal;
                        if (BoBoCoreInterop.IsHevcDecodeSupported())
                        {
                            preferHevc = true;
                            trueColor = true;
                        }
                    }
                    else if (tier == ControlQualityTier.StandardHd)
                    {
                        Size hdSize = StreamControlCenterModel.ResolveQualityTierSize(ControlQualityTier.StandardHd, baseW, baseH);
                        targetW = hdSize.Width;
                        targetH = hdSize.Height;
                        preserveNativeResolution = false;
                        preserveTierResolution = true;
                        if (BoBoCoreInterop.IsHevcDecodeSupported())
                        {
                            preferHevc = true;
                            trueColor = true;
                        }
                    }
                    else if (tier == ControlQualityTier.UltraHd || tier == ControlQualityTier.Auto)
                    {
                        Size ultraSize = StreamControlCenterModel.ResolveQualityTierSize(tier, baseW, baseH);
                        targetW = ultraSize.Width;
                        targetH = ultraSize.Height;
                        preserveNativeResolution = false;
                        preserveTierResolution = !keepFollowLocal && (tier == ControlQualityTier.UltraHd);
                        if (BoBoCoreInterop.IsHevcDecodeSupported())
                        {
                            preferHevc = true;
                            trueColor = true;
                        }
                    }
                    else
                    {
                        preserveNativeResolution = false;
                        preserveTierResolution = !keepFollowLocal;
                    }
                    lastRequestedPreserveNative = preserveNativeResolution;
                    lastRequestedPreserveTier = preserveTierResolution;
                    int clampedCustom = Math.Max(1000, Math.Min(BoBoUdpFec.MaxEncoderBitrateKbps, kbps));
                    int targetBps = tier == ControlQualityTier.Custom
                        ? clampedCustom
                        : StreamControlCenterModel.ComputeTierBitrateKbps(tier, targetW, targetH, currentFps);
                    if (tier == ControlQualityTier.Custom)
                    {
                        customBitrateKbps = targetBps;
                        if (CustomBitratePreferenceChanged != null)
                            try { CustomBitratePreferenceChanged(customBitrateKbps); } catch { }
                    }
                    string label = FormatQualityTierBadge(tier, targetBps);
                    SyncRendererSharpness(targetBps);
                    ShowToastHint("正在切换画质至 " + label + "…");
                    await SwitchQualityAsync(targetW, targetH, currentFps, targetBps, targetH + "p" + currentFps + " · " + label);
                },
                OnSelectFps = async delegate(int fps)
                {
                    if (remoteSessionConnected && streamClient != null && streamClient.IsConnected && !reconfigurePending)
                    {
                        SaveConfirmedReconfigureSnapshot();
                    }
                    bool keepFollowLocal = (resolutionMode == ControlResolutionMode.FollowLocal && superDisplayMode);
                    Size followLocalSz = keepFollowLocal ? GetLocalMonitorResolution() : Size.Empty;
                    int baseW = keepFollowLocal
                        ? followLocalSz.Width
                        : (hostNativeWidth > 0 ? hostNativeWidth : (actualStreamSize.Width > 0 ? actualStreamSize.Width : currentWidth));
                    int baseH = keepFollowLocal
                        ? followLocalSz.Height
                        : (hostNativeHeight > 0 ? hostNativeHeight : (actualStreamSize.Height > 0 ? actualStreamSize.Height : currentHeight));
                    int reqW = currentWidth;
                    int reqH = currentHeight;
                    if (qualityTier == ControlQualityTier.StandardHd ||
                        qualityTier == ControlQualityTier.UltraHd ||
                        qualityTier == ControlQualityTier.Original)
                    {
                        Size tierSize = StreamControlCenterModel.ResolveQualityTierSize(qualityTier, baseW, baseH);
                        reqW = tierSize.Width;
                        reqH = tierSize.Height;
                        preserveTierResolution = !keepFollowLocal;
                        preserveNativeResolution = !keepFollowLocal && (qualityTier == ControlQualityTier.Original);
                        lastRequestedPreserveNative = preserveNativeResolution;
                        lastRequestedPreserveTier = preserveTierResolution;
                    }
                    int effW = (reqW > 0 && (qualityTier == ControlQualityTier.StandardHd || qualityTier == ControlQualityTier.UltraHd || qualityTier == ControlQualityTier.Original))
                        ? reqW
                        : (actualStreamSize.Width > 0 ? actualStreamSize.Width : currentWidth);
                    int effH = (reqH > 0 && (qualityTier == ControlQualityTier.StandardHd || qualityTier == ControlQualityTier.UltraHd || qualityTier == ControlQualityTier.Original))
                        ? reqH
                        : (actualStreamSize.Height > 0 ? actualStreamSize.Height : currentHeight);
                    int targetBps = qualityTier == ControlQualityTier.Custom
                        ? currentBitrateKbps
                        : StreamControlCenterModel.ComputeTierBitrateKbps(qualityTier, effW, effH, fps);
                    SyncRendererSharpness(targetBps);
                    ShowToastHint("正在切换帧率至 " + fps + " 帧（" + effW + "×" + effH + " · 码率 " + (targetBps / 1000) + " Mbps）…");
                    await SwitchQualityAsync(reqW, reqH, fps, targetBps, effH + "p" + fps + " · " + (targetBps / 1000) + "M");
                },
                OnSelectTrueColor = async delegate(bool tc)
                {
                    if (tc && !BoBoCoreInterop.IsHevcDecodeSupported())
                    {
                        trueColor = false;
                        preferHevc = false;
                        RefreshOpenControlCenter();
                        ShowToastHint("本机不支持 HEVC (H.265) 硬件解码，已保持标准兼容 (H.264)");
                        return;
                    }
                    if (remoteSessionConnected && streamClient != null && streamClient.IsConnected && !reconfigurePending)
                    {
                        SaveConfirmedReconfigureSnapshot();
                    }
                    trueColor = tc;
                    preferHevc = tc;
                    ShowToastHint(tc ? "正在切换至高效画质（HEVC H.265 · NV12 4:2:0）…" : "正在切换至标准兼容（AVC H.264 · NV12 4:2:0）…");
                    await SwitchQualityAsync(currentWidth, currentHeight, currentFps, currentBitrateKbps, currentModeTag);
                },
                OnToggleHdr = async delegate(bool on)
                {
                    if (remoteSessionConnected && streamClient != null && streamClient.IsConnected && !reconfigurePending)
                    {
                        SaveConfirmedReconfigureSnapshot();
                    }
                    hdrEnabled = on;
                    preferHevc = on || trueColor;
                    RefreshOpenControlCenter();
                    ShowToastHint(on
                        ? "当前硬件管线为 8-bit HEVC NV12，已优先切换 HEVC 编码（真 10-bit HDR 暂未开放）"
                        : "已恢复标准编码选择（8-bit NV12）");
                    await SwitchQualityAsync(currentWidth, currentHeight, currentFps, currentBitrateKbps, currentModeTag);
                },
                OnSelectSharpnessPreset = delegate(int pct)
                {
                    qualityScenario = 0;
                    sharpnessOverridePct = pct < 0 ? -1 : Math.Max(0, Math.Min(100, pct));
                    int effBps = lastEncoderBitrateKbps > 0 ? lastEncoderBitrateKbps : currentBitrateKbps;
                    SyncRendererSharpness(effBps);
                    if (SharpnessPreferenceChanged != null)
                        try { SharpnessPreferenceChanged(sharpnessOverridePct); } catch { }
                    string desc = sharpnessOverridePct < 0
                        ? "画面锐化已设为「自动匹配」（随档位与码率智能调整）"
                        : (sharpnessOverridePct == 0
                            ? "已关闭 RCAS 画面锐化（纯 GPU Lanczos-2 采样）"
                            : ("RCAS 画面锐化已实时切换为 " + sharpnessOverridePct + "%"));
                    RefreshOpenControlCenter();
                    ShowToastHint(desc);
                },
                OnSelectQualityScenario = async delegate(int scen)
                {
                    if (remoteSessionConnected && streamClient != null && streamClient.IsConnected && !reconfigurePending)
                    {
                        SaveConfirmedReconfigureSnapshot();
                    }
                    qualityScenario = (scen == 1 || scen == 2) ? scen : 0;
                    bool keepFollowLocal = (resolutionMode == ControlResolutionMode.FollowLocal && superDisplayMode);
                    Size followLocalSz = keepFollowLocal ? GetLocalMonitorResolution() : Size.Empty;
                    int baseW = keepFollowLocal
                        ? followLocalSz.Width
                        : (hostNativeWidth > 0 ? hostNativeWidth : (actualStreamSize.Width > 0 ? actualStreamSize.Width : currentWidth));
                    int baseH = keepFollowLocal
                        ? followLocalSz.Height
                        : (hostNativeHeight > 0 ? hostNativeHeight : (actualStreamSize.Height > 0 ? actualStreamSize.Height : currentHeight));
                    if (qualityScenario == 1)
                    {
                        // 文字清晰（办公 / 代码 / CAD）：真 RGB 4:4:4 无损文字精修 + 低延迟直出 + RCAS 46% + 原画细节优先
                        chroma444Enabled = true;
                        pacingMode = 0;
                        if (nativeClient != null) nativeClient.SetPacingMode(0);
                        sharpnessOverridePct = 46;
                        if (SharpnessPreferenceChanged != null)
                            try { SharpnessPreferenceChanged(sharpnessOverridePct); } catch { }
                        qualityTier = ControlQualityTier.Original;
                        autoBitrate = false;
                        preserveNativeResolution = !keepFollowLocal;
                        preserveTierResolution = !keepFollowLocal;
                        if (BoBoCoreInterop.IsHevcDecodeSupported()) { preferHevc = true; trueColor = true; }
                        Size origSz = StreamControlCenterModel.ResolveQualityTierSize(ControlQualityTier.Original, baseW, baseH);
                        int reqFps = Math.Max(60, Math.Min(120, currentFps > 0 ? currentFps : 60));
                        int targetBps = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.Original, origSz.Width, origSz.Height, reqFps);
                        SyncRendererSharpness(targetBps);
                        ShowToastHint("正在应用「文字清晰」：真 RGB 4:4:4 无损精修 · 低延迟直出 · RCAS 46%…");
                        await SwitchQualityAsync(origSz.Width, origSz.Height, reqFps, targetBps, origSz.Height + "p" + reqFps + " · 文字清晰");
                    }
                    else if (qualityScenario == 2)
                    {
                        // 动作流畅（游戏 / 滚动 / 拖窗）：纯高刷运动流 + 平滑出画 + 零锐化 + 优先高刷新率
                        chroma444Enabled = false;
                        pacingMode = 1;
                        if (nativeClient != null) nativeClient.SetPacingMode(1);
                        sharpnessOverridePct = 0;
                        if (SharpnessPreferenceChanged != null)
                            try { SharpnessPreferenceChanged(sharpnessOverridePct); } catch { }
                        qualityTier = ControlQualityTier.UltraHd;
                        autoBitrate = false;
                        preserveNativeResolution = false;
                        preserveTierResolution = !keepFollowLocal;
                        if (BoBoCoreInterop.IsHevcDecodeSupported()) { preferHevc = true; trueColor = true; }
                        Size ultraSz = StreamControlCenterModel.ResolveQualityTierSize(ControlQualityTier.UltraHd, baseW, baseH);
                        int capHz = hostDisplayHz >= 60
                            ? (localDisplayHz >= 60 ? Math.Min(hostDisplayHz, localDisplayHz) : hostDisplayHz)
                            : (localDisplayHz >= 90 ? Math.Min(144, localDisplayHz) : 120);
                        int reqFps = capHz >= 144 ? 144 : (capHz >= 120 ? 120 : (capHz >= 90 ? 90 : 60));
                        int targetBps = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.UltraHd, ultraSz.Width, ultraSz.Height, reqFps);
                        SyncRendererSharpness(targetBps);
                        ShowToastHint("正在应用「动作流畅」：平滑出画 · 零锐化 · 请求 " + reqFps + "Hz…");
                        await SwitchQualityAsync(ultraSz.Width, ultraSz.Height, reqFps, targetBps, ultraSz.Height + "p" + reqFps + " · 动作流畅");
                    }
                },
                OnSelectPacingMode = delegate(int mode)
                {
                    pacingMode = mode == 1 ? 1 : 0;
                    if (nativeClient != null) nativeClient.SetPacingMode(pacingMode);
                    RefreshOpenControlCenter();
                    ShowToastHint(pacingMode == 1
                        ? "出画节拍已设为「平滑出画」（对齐 Waitable SwapChain 稳帧，压低高刷帧间隔抖动）"
                        : "出画节拍已设为「低延迟直出」（最新帧优先，鼠标与输入响应更跟手）");
                },
                OnToggleChroma444 = delegate(bool on)
                {
                    BoBoStreamClient sc444 = streamClient;
                    if (remoteSessionConnected && sc444 != null && sc444.IsConnected)
                    {
                        if (!reconfigurePending) SaveConfirmedReconfigureSnapshot();
                        chroma444Enabled = on;
                        chroma444Pending = true;
                        chroma444PendingTarget = on;
                        int reqId = ++latestReconfigureRequestId;
                        showReconfigureResultToast = false;
                        BeginReconfigureAckWait();
                        sc444.SendReconfigure(activeMonitorIndex, currentWidth, currentHeight, currentFps, currentBitrateKbps,
                            autoBitrate, preferHevc, preserveNativeResolution, reqId, preserveTierResolution, null, chroma444Enabled);
                        ShowToastHint(on
                            ? "正在请求开启「真 RGB 4:4:4 无损精修」（等待被控端确认）…"
                            : "正在请求关闭真 RGB 4:4:4 无损精修（等待被控端确认）…");
                        return;
                    }
                    chroma444Enabled = on;
                    chroma444Pending = false;
                    RefreshOpenControlCenter();
                    ShowToastHint(on
                        ? "已开启「真 RGB 4:4:4 无损精修」：静止 85ms 自动以字节级无损 RGB 消除红蓝细字串色"
                        : "已关闭真 RGB 4:4:4 无损精修（全程 NV12 4:2:0 硬件视频流）");
                },
                OnExportPacingBenchmark = delegate
                {
                    ExportFramePacingBenchmarkReport();
                },
                OnToggleAutoClipboardSync = delegate(bool on)
                {
                    BoBoStreamClient sc = streamClient;
                    if (sc == null || !sc.IsConnected)
                    {
                        clipboardSyncPending = false;
                        RefreshOpenControlCenter();
                        ShowToastHint("远控连接尚未建立，暂无法切换双向剪贴板同步");
                        return;
                    }
                    clipboardSyncPending = true;
                    clipboardSyncPendingTarget = on;
                    clipboardSyncPendingReqId = sc.SendSetClipboardSync(on);
                    clipboardSyncAckTimer.Stop();
                    clipboardSyncAckTimer.Start();
                    RefreshOpenControlCenter();
                    ShowToastHint(on ? "正在请求双端开启剪贴板自动同步（等待被控端确认）…" : "正在请求双端暂停剪贴板自动同步（等待被控端确认）…");
                },
                OnSelectWeakNetwork = async delegate
                {
                    autoBitrate = true;
                    qualityTier = ControlQualityTier.Auto;
                    ShowToastHint("已选择弱网抗丢包画质 · 720p / 30 帧");
                    await SwitchQualityAsync(1280, 720, 30, 3500, "弱网抗丢包 · 720p30");
                },

                OnSelectAspectFit = delegate(bool fit)
                {
                    ApplyScaleModeSelection(fit ? 1 : 0);
                },
                OnSelectScaleMode = delegate(int mode)
                {
                    ApplyScaleModeSelection(mode);
                },
                OnToggleMiniWindow = delegate { ToggleMiniWindowMode(); },
                OnSelectMiniOpacity = delegate(int pct)
                {
                    miniWindowOpacity = Math.Max(50, Math.Min(100, pct));
                    if (miniWindowMode) Opacity = miniWindowOpacity / 100.0;
                    if (MiniOpacityPreferenceChanged != null)
                        try { MiniOpacityPreferenceChanged(miniWindowOpacity); } catch { }
                    RefreshOpenControlCenter();
                    ShowToastHint("小窗不透明度已设为 " + miniWindowOpacity + "%");
                },

                OnVolumeChanged = delegate(int vol, bool muted)
                {
                    volumePercent = Math.Max(0, Math.Min(100, vol));
                    audioMuted = muted || volumePercent == 0;
                    if (volumePercent > 0) lastNonZeroVolume = volumePercent;
                    ApplyVolumeToNative();
                    RefreshTopBarVisuals();
                    RefreshOpenControlCenter();
                    if (VolumePreferenceChanged != null)
                        try { VolumePreferenceChanged(audioMuted ? 0 : volumePercent); } catch { }
                },

                OnToggleLockHostOnDisconnect = delegate(bool on)
                {
                    BoBoStreamClient sc = streamClient;
                    if (sc != null && sc.IsConnected)
                    {
                        if (!disconnectPolicyPending)
                        {
                            lastConfirmedLockHostOnDisconnect = lockHostOnDisconnect;
                            lastConfirmedRestoreHostAudioOnDisconnect = restoreHostAudioOnDisconnect;
                        }
                        disconnectPolicyPending = true;
                        disconnectPolicyPendingLock = on;
                        disconnectPolicyPendingRestore = restoreHostAudioOnDisconnect;
                        pendingPolicyAckToast = true;
                        disconnectPolicyPendingReqId = sc.SendDisconnectPolicy(on, restoreHostAudioOnDisconnect);
                        disconnectPolicyAckTimer.Stop();
                        disconnectPolicyAckTimer.Start();
                        RefreshOpenControlCenter();
                        ShowToastHint(on ? "正在请求：断开远控后被控端自动锁屏（等待被控端确认）…" : "正在请求：断开远控后不自动锁屏（等待被控端确认）…");
                    }
                    else
                    {
                        lockHostOnDisconnect = on;
                        lastConfirmedLockHostOnDisconnect = on;
                        disconnectPolicyPending = false;
                        if (LockHostOnDisconnectPreferenceChanged != null)
                            try { LockHostOnDisconnectPreferenceChanged(on); } catch { }
                        RefreshOpenControlCenter();
                        ShowToastHint(on ? "已保存本机偏好：断开远控后自动锁屏（建立连接后生效）" : "已关闭断开自动锁屏偏好");
                    }
                },
                OnToggleMuteHostAudio = delegate(bool muteHost)
                {
                    BoBoStreamClient sc = streamClient;
                    if (sc == null || !sc.IsConnected)
                    {
                        muteHostPending = false;
                        RefreshOpenControlCenter();
                        ShowToastHint("远控连接尚未建立，暂无法切换被控端静音状态");
                        return;
                    }
                    muteHostPending = true;
                    muteHostPendingTarget = muteHost;
                    muteHostPendingReqId = sc.SendSetMuteHost(muteHost);
                    muteHostAckTimer.Stop();
                    muteHostAckTimer.Start();
                    RefreshOpenControlCenter();
                    ShowToastHint(muteHost ? "正在请求被控端静音扬声器（等待被控端确认）…" : "正在请求被控端恢复同步发声（等待被控端确认）…");
                },
                OnToggleRestoreHostAudio = delegate(bool on)
                {
                    BoBoStreamClient sc = streamClient;
                    if (sc != null && sc.IsConnected)
                    {
                        if (!disconnectPolicyPending)
                        {
                            lastConfirmedLockHostOnDisconnect = lockHostOnDisconnect;
                            lastConfirmedRestoreHostAudioOnDisconnect = restoreHostAudioOnDisconnect;
                        }
                        disconnectPolicyPending = true;
                        disconnectPolicyPendingLock = lockHostOnDisconnect;
                        disconnectPolicyPendingRestore = on;
                        pendingPolicyAckToast = true;
                        disconnectPolicyPendingReqId = sc.SendDisconnectPolicy(lockHostOnDisconnect, on);
                        disconnectPolicyAckTimer.Stop();
                        disconnectPolicyAckTimer.Start();
                        RefreshOpenControlCenter();
                        ShowToastHint(on ? "正在请求：远程结束后恢复被控端音频状态（等待被控端确认）…" : "正在请求：远程结束时不自动恢复被控端静音状态（等待被控端确认）…");
                    }
                    else
                    {
                        restoreHostAudioOnDisconnect = on;
                        lastConfirmedRestoreHostAudioOnDisconnect = on;
                        disconnectPolicyPending = false;
                        RefreshOpenControlCenter();
                        ShowToastHint(on ? "已保存偏好：远程结束后恢复被控端音频状态" : "已关闭：远程结束时不自动恢复被控端静音状态");
                    }
                },
                OnSetRemotePrivacyNow = delegate(bool enable)
                {
                    BoBoStreamClient sc = streamClient;
                    if (sc == null || !sc.IsConnected)
                    {
                        privacyPending = false;
                        RefreshOpenControlCenter();
                        ShowToastHint("远控连接尚未建立，暂无法切换被控端防窥屏");
                        return;
                    }
                    privacyPending = true;
                    privacyPendingTarget = enable;
                    privacyPendingReqId = sc.SendSetPrivacy(enable);
                    privacyAckTimer.Stop();
                    privacyAckTimer.Start();
                    RefreshOpenControlCenter();
                    ShowToastHint(enable ? "正在开启物理防窥屏（等待被控端确认遮罩）…" : "正在关闭防窥屏（等待被控端确认）…");
                },
                OnToggleAutoRemotePrivacy = delegate(bool on)
                {
                    autoRemotePrivacyOnConnect = on;
                    if (AutoRemotePrivacyPreferenceChanged != null)
                        try { AutoRemotePrivacyPreferenceChanged(on); } catch { }
                    if (on && remoteSessionConnected && !remotePrivacyActive)
                    {
                        BoBoStreamClient sc = streamClient;
                        if (sc != null && sc.IsConnected)
                        {
                            privacyPending = true;
                            privacyPendingTarget = true;
                            privacyPendingReqId = sc.SendSetPrivacy(true);
                            privacyAckTimer.Stop();
                            privacyAckTimer.Start();
                            RefreshOpenControlCenter();
                            ShowToastHint("已开启连接自动防窥，正在等待被控端确认遮罩…");
                            return;
                        }
                    }
                    RefreshOpenControlCenter();
                    ShowToastHint(on ? "已开启：连接瞬间由 BoBo 协议直连同步拉起被控端防窥" : "已关闭连接自动防窥");
                },
                OnToggleLocalPrivacy = delegate
                {
                    if (ToggleLocalPrivacyRequested != null) ToggleLocalPrivacyRequested();
                    RefreshOpenControlCenter();
                },

                OnToggleSendSystemShortcuts = delegate(bool on)
                {
                    sendSystemShortcuts = on;
                    BoBoCoreInterop.BoBoClientNativeHandle nc = nativeClient;
                    if (nc != null) nc.SetSysKeys(on);
                    if (SendSysKeysPreferenceChanged != null)
                        try { SendSysKeysPreferenceChanged(on); } catch { }
                    RefreshOpenControlCenter();
                    ShowToastHint(on ? "已开启：Alt+Tab / Win 键将直接发送到被控端" : "已关闭：系统快捷键保留在本机生效");
                },
                OnSelectMouseMode = delegate(ControlMouseMode m) { ApplyMouseModeSelection(m, true); },
                OnToggleMic = delegate
                {
                    micEnabled = !micEnabled;
                    RefreshOpenControlCenter();
                    ShowToastHint(micEnabled ? "提示：当前版本默认传输被控端系统音频（48kHz 立体声）" : "已关闭麦克风提示状态");
                },

                OnSendRemoteKeys = delegate(int[] vks) { SendRemoteKeys(vks); },
                OnSendClipboardText = delegate { SyncLocalClipboardToRemote(); },
                OnCaptureScreenshot = delegate { CaptureScreenshotToPictures(); },
                OnRemoteRegionScreenshot = delegate
                {
                    SendRemoteKeys(new[] { 0x5B, 0xA0, 0x53 });
                    ShowToastHint("已向被控端发送区域截图快捷键 (Win+Shift+S)");
                },
                OnLockRemoteScreen = delegate
                {
                    BoBoStreamClient scLock = streamClient;
                    if (scLock != null && scLock.IsConnected) scLock.SendLockWorkstation();
                    ShowToastHint("已通知被控端立即锁定屏幕");
                },
                OnRestoreMainWindow = delegate
                {
                    Engines.ReleaseCursorClip();
                    if (RestoreMainRequested != null) RestoreMainRequested();
                },
                OnSendFilesToRemote = delegate { PickAndSendFilesInSession(); },
                OnPullFilesFromRemote = delegate { OpenRemoteFileBrowser(); },
                OnOpenReceivedFilesFolder = delegate { OpenLocalReceivedFilesFolder(); },

                OnToggleNetworkStats = delegate(bool on)
                {
                    if (hudVisible != on)
                    {
                        if (ToggleHudRequested != null) ToggleHudRequested();
                        else SetHudVisible(on);
                    }
                },
                OnToggleHideFloatBallInFullscreen = delegate(bool hide)
                {
                    hideFloatBallInFullscreen = hide;
                    if (HideFloatBallPreferenceChanged != null)
                        try { HideFloatBallPreferenceChanged(hide); } catch { }
                    RefreshOpenControlCenter();
                    ShowToastHint(hide ? "全屏状态已隐藏悬浮球 · 按 Ctrl+Alt+G 随时恢复" : "全屏状态已恢复显示悬浮球");
                },
                OnToggleShowFloatBallInWindowed = delegate(bool show)
                {
                    showFloatBallInWindowed = show;
                    if (ShowFloatBallWindowedPreferenceChanged != null)
                        try { ShowFloatBallWindowedPreferenceChanged(show); } catch { }
                    RefreshOpenControlCenter();
                },

                OnToggleFullscreen = delegate { HandleToggleFullscreenRequest(); },
                OnDisconnect = delegate { DisconnectAndClose(true); }
            };
        }

        private StreamControlCenterSession GetExternalControlCenterSession()
        {
            Func<StreamControlCenterSession> provider = ExternalControlCenterProvider;
            if (provider == null) return null;
            try
            {
                StreamControlCenterSession ext = provider();
                return (ext != null && ext.IsOpen) ? ext : null;
            }
            catch { return null; }
        }

        private bool IsAnyControlCenterOpen
        {
            get
            {
                if (topBarMenuSession != null && topBarMenuSession.IsOpen) return true;
                return GetExternalControlCenterSession() != null;
            }
        }

        private Rectangle GetActiveControlCenterBounds()
        {
            if (topBarMenuSession != null && topBarMenuSession.IsOpen)
                return topBarMenuSession.ActiveScreenBounds;
            StreamControlCenterSession ext = GetExternalControlCenterSession();
            return ext != null ? ext.ActiveScreenBounds : Rectangle.Empty;
        }

        private void ToggleTopBarControlCenter()
        {
            if (topBarMenuSession != null && topBarMenuSession.IsOpen)
            {
                CloseTopBarControlCenter();
                return;
            }
            if (CloseExternalControlCenterRequested != null)
            {
                try { CloseExternalControlCenterRequested(); } catch { }
            }
            Engines.ReleaseCursorClip();
            StreamControlCenterModel model = BuildControlCenterModel();
            topBarMenuSession = new StreamControlCenterSession(model, delegate
            {
                SafeUiInvoke(delegate
                {
                    if (topBarControlCenterBtn != null && !topBarControlCenterBtn.IsDisposed)
                        Theme.Highlight(topBarControlCenterBtn, false);
                    UpdateHudPosition();
                    FocusChildViewport();
                });
            });
            Rectangle btnScreen = topBarControlCenterBtn.RectangleToScreen(topBarControlCenterBtn.ClientRectangle);
            topBarMenuSession.ShowAt(new Point(btnScreen.Left - 140, btnScreen.Bottom + 6), btnScreen, this);
            Theme.Highlight(topBarControlCenterBtn, topBarMenuSession.IsOpen);
            UpdateHudPosition();
        }

        internal void CloseTopBarControlCenter()
        {
            if (topBarMenuSession != null)
            {
                StreamControlCenterSession s = topBarMenuSession;
                topBarMenuSession = null;
                s.CloseAll();
            }
        }

        private void RefreshOpenControlCenter()
        {
            if (IsDisposed) return;
            StreamControlCenterSession topSess = (topBarMenuSession != null && topBarMenuSession.IsOpen) ? topBarMenuSession : null;
            StreamControlCenterSession extSess = GetExternalControlCenterSession();
            if (topSess == null && extSess == null) return;
            StreamControlCenterModel live = BuildControlCenterModel();
            if (topSess != null)
            {
                try { topSess.RefreshLiveModel(live); } catch { }
            }
            if (extSess != null && !object.ReferenceEquals(extSess, topSess))
            {
                try { extSess.RefreshLiveModel(live); } catch { }
            }
        }

        private void ToggleSuperDisplayMode()
        {
            SetSuperDisplayMode(!superDisplayMode, true);
        }

        private Size GetLocalMonitorResolution()
        {
            Rectangle monBounds, workArea;
            GetPhysicalMonitorBounds(out monBounds, out workArea);
            if (monBounds.Width >= 640 && monBounds.Height >= 480)
                return new Size(monBounds.Width, monBounds.Height);
            Size vp = GetPhysicalVideoViewport();
            if (vp.Width >= 640 && vp.Height >= 480) return vp;
            return new Size(1920, 1080);
        }

        private void SetSuperDisplayMode(bool enabled, bool showHint)
        {
            if (superDisplayMode == enabled) return;
            superDisplayMode = enabled;
            if (enabled)
            {
                if (resolutionMode == ControlResolutionMode.FollowHost)
                    resolutionMode = ControlResolutionMode.FollowLocal;
                preserveNativeResolution = false;
                preserveTierResolution = (resolutionMode == ControlResolutionMode.Custom);
                scaleMode = 1;
                if (nativeClient != null) nativeClient.SetScaleMode(scaleMode);
                if (ResolutionModePreferenceChanged != null && resolutionMode == ControlResolutionMode.FollowLocal)
                    try { ResolutionModePreferenceChanged(ControlResolutionMode.FollowLocal); } catch { }
            }
            else
            {
                resolutionMode = ControlResolutionMode.FollowHost;
                preserveNativeResolution = (qualityTier == ControlQualityTier.Original);
                preserveTierResolution = !autoBitrate;
                if (ResolutionModePreferenceChanged != null)
                    try { ResolutionModePreferenceChanged(ControlResolutionMode.FollowHost); } catch { }
            }
            showDisplayResult = showHint && enabled;
            SendViewportIfChanged(true);
            RefreshOpenControlCenter();
            if (showHint)
            {
                Size monSz = GetLocalMonitorResolution();
                ShowToastHint(enabled
                    ? ("已开启超级屏 · 跟随主控端 " + monSz.Width + " × " + monSz.Height + "（断开自动还原被控原屏）")
                    : "已关闭超级屏，恢复被控端原分辨率");
            }
        }

        private string GetSuperDisplayStatus()
        {
            if (!superDisplayMode) return "当前跟随被控端原分辨率 · 开启后自动匹配主控屏（断开还原）";
            BoBoStreamClient client = streamClient;
            if (!remoteSessionConnected || client == null) return "连接后自动匹配主控端分辨率";
            if (!client.SupportsSuperDisplayViewport) return "对方暂不支持超级屏分辨率协商，当前使用等比显示";
            if (displayState == null || displayState.RequestId != displayRequestId || !displayState.Active)
                return "正在匹配主控端屏幕分辨率…";

            string desktop = displayState.DesktopWidth > 0 && displayState.DesktopHeight > 0
                ? displayState.DesktopWidth + " × " + displayState.DesktopHeight : "原分辨率";
            string stream = actualStreamSize.IsEmpty ? "" : " · 串流 " + actualStreamSize.Width + " × " + actualStreamSize.Height;
            if (displayState.NativeMatch) return "已跟随主控端点对点匹配 " + desktop + stream;
            if (displayState.DesktopModeChanged) return "已切换被控端至 " + desktop + "，等比适配" + stream;
            return "被控端保留 " + desktop + "，按比例适配" + stream;
        }

        private void ApplyScaleModeSelection(int mode)
        {
            if (mode < 0 || mode > 2) mode = 1;
            scaleMode = mode;
            BoBoCoreInterop.BoBoClientNativeHandle nc = nativeClient;
            if (nc != null) nc.SetScaleMode(mode);
            RefreshOpenControlCenter();
            if (mode == 2) ShowToastHint("窗口画面：拉伸铺满");
            else if (mode == 1) ShowToastHint("窗口画面：等比居中缩放");
            else ShowToastHint("窗口画面：视频像素 1:1 显示");
        }

        private void HandleToggleFullscreenRequest()
        {
            if (miniWindowMode)
            {
                ToggleMiniWindowMode();
                return;
            }
            if (ToggleWindowedRequested != null) ToggleWindowedRequested();
            else SetWindowedMode(!windowedMode);
        }

        internal void ToggleMiniWindowMode()
        {
            if (IsDisposed) return;
            CloseTopBarControlCenter();
            miniWindowMode = !miniWindowMode;
            if (miniWindowMode)
            {
                wasFullscreenBeforeMini = !windowedMode;
                if (!windowedMode)
                {
                    windowedMode = true;
                }
                if (FormBorderStyle == FormBorderStyle.Sizable && WindowState == FormWindowState.Normal)
                {
                    savedPreMiniBounds = Bounds;
                    hasSavedPreMiniBounds = true;
                }
                Screen scr = Screen.FromControl(this) ?? Screen.PrimaryScreen;
                Rectangle wa = scr.WorkingArea;
                float dpi = Theme.GetDpiScale(this);
                int mw = Math.Min(wa.Width - 32, (int)Math.Round(520 * dpi));
                int mh = Math.Min(wa.Height - 32, (int)Math.Round(330 * dpi));
                WindowState = FormWindowState.Normal;
                FormBorderStyle = FormBorderStyle.Sizable;
                TopMost = true;
                Opacity = miniWindowOpacity / 100.0;
                Bounds = new Rectangle(wa.Right - mw - 18, wa.Bottom - mh - 18, mw, mh);
                ShowToastHint("已进入置顶小窗模式（透明度 " + miniWindowOpacity + "%） · 按 Ctrl+Alt+U 恢复");
            }
            else
            {
                Opacity = 1.0;
                TopMost = false;
                if (wasFullscreenBeforeMini)
                {
                    wasFullscreenBeforeMini = false;
                    windowedMode = false;
                    ApplyWindowStyle(false, false);
                }
                else
                {
                    FormBorderStyle = windowedMode ? FormBorderStyle.Sizable : FormBorderStyle.None;
                    if (hasSavedPreMiniBounds && savedPreMiniBounds.Width >= 640 && savedPreMiniBounds.Height >= 400)
                        Bounds = savedPreMiniBounds;
                    else
                        ApplyWindowStyle(windowedMode, false);
                }
                ShowToastHint("已退出小窗模式");
            }
            SyncUnifiedWindowChrome();
            RefreshTopBarVisuals();
            SyncChildViewportSize();
            UpdateHudPosition();
            if (BoundsMoved != null) { try { BoundsMoved(); } catch { } }
        }

        private void ToggleHideFloatBallInFullscreen()
        {
            hideFloatBallInFullscreen = !hideFloatBallInFullscreen;
            if (HideFloatBallPreferenceChanged != null)
                try { HideFloatBallPreferenceChanged(hideFloatBallInFullscreen); } catch { }
            ShowToastHint(hideFloatBallInFullscreen
                ? "已隐藏全屏悬浮球 · 按 Ctrl+Alt+G 恢复或 Ctrl+Alt+Shift+B 唤出控制中心"
                : "已恢复显示全屏贴边悬浮球");
        }

        private void SwitchNextRemoteDisplay()
        {
            BoBoStreamClient sc = streamClient;
            if (sc == null || !sc.IsConnected)
            {
                ShowToastHint("远控连接尚未建立，暂无法切换屏幕");
                return;
            }
            if (remoteMonitors == null || remoteMonitors.Count <= 1)
            {
                ShowToastHint("被控端当前仅有 1 块活跃显示器");
                return;
            }
            SwitchRemoteDisplay((activeMonitorIndex + 1) % remoteMonitors.Count);
        }

        private void SwitchRemoteDisplay(int index)
        {
            BoBoStreamClient sc = streamClient;
            if (sc == null || !sc.IsConnected || remoteMonitors == null || index < 0 || index >= remoteMonitors.Count || index == activeMonitorIndex) return;
            if (!reconfigurePending) SaveConfirmedReconfigureSnapshot();
            BoBoMonitorDescriptor m = remoteMonitors[index];
            int reqId = ++latestReconfigureRequestId;
            BeginReconfigureAckWait();
            sc.SendReconfigure(index, currentWidth, currentHeight, currentFps, currentBitrateKbps, autoBitrate, preferHevc, preserveNativeResolution, reqId, preserveTierResolution);
            ShowToastHint("正在切换至显示屏 " + (index + 1) + "（" + m.Name + "）…");
        }

        private void SaveConfirmedReconfigureSnapshot()
        {
            lastConfirmedMonitorIndex = activeMonitorIndex;
            lastConfirmedWidth = currentWidth;
            lastConfirmedHeight = currentHeight;
            lastConfirmedFps = currentFps;
            lastConfirmedBitrateKbps = currentBitrateKbps;
            lastConfirmedAutoBitrate = autoBitrate;
            lastConfirmedQualityTier = qualityTier;
            lastConfirmedTrueColor = trueColor;
            lastConfirmedPreferHevc = preferHevc;
            lastConfirmedPreserveNative = preserveNativeResolution;
            lastConfirmedPreserveTier = preserveTierResolution;
            lastConfirmedChroma444 = chroma444Enabled;
            lastConfirmedHdrEnabled = hdrEnabled;
            lastConfirmedResolutionMode = resolutionMode;
            lastConfirmedSuperDisplay = superDisplayMode;
            lastConfirmedQualityScenario = qualityScenario;
            lastConfirmedPacingMode = pacingMode;
            lastConfirmedSharpnessOverride = sharpnessOverridePct;
            lastConfirmedModeTag = currentModeTag ?? "";
        }

        private void RestoreConfirmedReconfigureSnapshot()
        {
            activeMonitorIndex = lastConfirmedMonitorIndex;
            if (remoteMonitors != null && activeMonitorIndex >= 0 && activeMonitorIndex < remoteMonitors.Count)
            {
                BoBoMonitorDescriptor m = remoteMonitors[activeMonitorIndex];
                if (m.Width > 0 && m.Height > 0)
                {
                    hostNativeWidth = m.Width;
                    hostNativeHeight = m.Height;
                }
            }
            currentWidth = lastConfirmedWidth;
            currentHeight = lastConfirmedHeight;
            currentFps = lastConfirmedFps;
            currentBitrateKbps = lastConfirmedBitrateKbps;
            autoBitrate = lastConfirmedAutoBitrate;
            qualityTier = lastConfirmedQualityTier;
            trueColor = lastConfirmedTrueColor;
            preferHevc = lastConfirmedPreferHevc;
            preserveNativeResolution = lastConfirmedPreserveNative;
            preserveTierResolution = lastConfirmedPreserveTier;
            chroma444Enabled = lastConfirmedChroma444;
            chroma444Pending = false;
            hdrEnabled = lastConfirmedHdrEnabled;
            resolutionMode = lastConfirmedResolutionMode;
            superDisplayMode = lastConfirmedSuperDisplay;
            qualityScenario = lastConfirmedQualityScenario;
            pacingMode = lastConfirmedPacingMode;
            if (nativeClient != null) nativeClient.SetPacingMode(pacingMode);
            sharpnessOverridePct = lastConfirmedSharpnessOverride;
            SyncRendererSharpness(lastEncoderBitrateKbps > 0 ? lastEncoderBitrateKbps : currentBitrateKbps);
            currentModeTag = string.IsNullOrEmpty(lastConfirmedModeTag)
                ? (currentWidth + "x" + currentHeight + "@" + currentFps)
                : lastConfirmedModeTag;
            Text = BuildWindowTitle();
            RefreshTopBarVisuals();
            RefreshOpenControlCenter();
        }

        private void BeginReconfigureAckWait()
        {
            reconfigurePending = true;
            waitingNewFrameAfterReconfig = false;
            pendingReconfigConfirmedToast = "";
            reconfigureAckTimer.Stop();
            reconfigureAckTimer.Start();
            Text = BuildWindowTitle();
            RefreshTopBarVisuals();
            RefreshOpenControlCenter();
        }

        private void StopReconfigureAckWait()
        {
            reconfigurePending = false;
            chroma444Pending = false;
            reconfigureAckTimer.Stop();
        }

        private static Size FitResolutionBox(int srcW, int srcH, int maxW, int maxH)
        {
            int w = srcW > 0 ? srcW : 1920;
            int h = srcH > 0 ? srcH : 1080;
            if (w <= maxW && h <= maxH)
            {
                return new Size(Math.Max(320, w & ~1), Math.Max(240, h & ~1));
            }
            double scale = Math.Min((double)maxW / w, (double)maxH / h);
            int fitW = Math.Max(320, ((int)Math.Round(w * scale)) & ~1);
            int fitH = Math.Max(240, ((int)Math.Round(h * scale)) & ~1);
            return new Size(fitW, fitH);
        }

        private static string FormatQualityTierBadge(ControlQualityTier tier, int bitrateKbps)
        {
            string tierName = tier == ControlQualityTier.Auto ? "自动超清"
                : (tier == ControlQualityTier.Original ? "原画"
                : (tier == ControlQualityTier.UltraHd ? "超清"
                : (tier == ControlQualityTier.StandardHd ? "高清" : "自定义")));
            return tier == ControlQualityTier.Auto ? "自动超清" : (tierName + " " + (bitrateKbps / 1000) + "M");
        }

        private void ApplyMouseModeSelection(ControlMouseMode mode, bool showHint)
        {
            mouseMode = mode;
            BoBoCoreInterop.BoBoClientNativeHandle nc = nativeClient;
            if (mode == ControlMouseMode.ViewOnly)
            {
                freeMouseMode = true;
                Engines.ReleaseCursorClip();
                if (nc != null) { nc.SetMouseMode(true); nc.SetViewOnly(true); }
                BoBoStreamClient scVo = streamClient;
                if (scVo != null && scVo.IsConnected) scVo.SendSetCursorMode(false);
                if (showHint) ShowToastHint("已切换至「仅查看模式」· 远端键鼠输入已锁定防误触");
            }
            else if (mode == ControlMouseMode.Locked)
            {
                freeMouseMode = false;
                if (nc != null) { nc.SetViewOnly(false); nc.SetMouseMode(false); }
                BoBoStreamClient scLk = streamClient;
                if (scLk != null && scLk.IsConnected) scLk.SendSetCursorMode(true);
                if (showHint) ShowToastHint("已进入「锁鼠游戏模式」· 随时轻按 Ctrl+Alt 立即释放鼠标并点浮窗");
            }
            else
            {
                freeMouseMode = true;
                Engines.ReleaseCursorClip();
                if (nc != null) { nc.SetViewOnly(false); nc.SetMouseMode(true); }
                BoBoStreamClient scFr = streamClient;
                if (scFr != null && scFr.IsConnected) scFr.SendSetCursorMode(false);
                if (showHint) ShowToastHint("已切回「自由指针模式」· 光标零延迟跟随并可自由移出窗口");
            }

            RefreshTopBarVisuals();
            RefreshOpenControlCenter();
            if (MouseModeChanged != null)
            {
                try { MouseModeChanged(freeMouseMode); } catch { }
            }
        }

        private void ApplyVolumeToNative()
        {
            int effective = audioMuted ? 0 : Math.Max(0, Math.Min(100, volumePercent));
            BoBoCoreInterop.BoBoClientNativeHandle nc = nativeClient;
            if (nc != null) nc.SetVolume(effective);
        }

        private void SyncLocalClipboardToRemote()
        {
            try
            {
                BoBoStreamClient sc = streamClient;
                if (sc == null || !sc.IsConnected)
                {
                    ShowToastHint("当前未连接远端，暂无法同步剪贴板");
                    return;
                }
                if (Clipboard.ContainsText())
                {
                    string text = Clipboard.GetText();
                    if (string.IsNullOrEmpty(text)) return;
                    if (text.Length > BoBoClipboardSyncHelper.MaxClipboardTextChars)
                        text = text.Substring(0, BoBoClipboardSyncHelper.MaxClipboardTextChars);
                    string digest = BoBoClipboardSyncHelper.ComputeTextDigest(text);
                    localClipboardGuard.SeedLocal(digest);
                    if (text.Length <= 4000)
                    {
                        sc.SendClipboardText(text, true, true);
                        ShowToastHint("已将本机剪贴板文本同步到远端（" + text.Length + " 字）");
                    }
                    else
                    {
                        sc.SendClipboardText(text, false, true);
                        ShowToastHint("已将长文本写入远端剪贴板（" + text.Length + " 字，请直接 Ctrl+V）");
                    }
                    return;
                }
                if (Clipboard.ContainsImage())
                {
                    using (Image img = Clipboard.GetImage())
                    {
                        byte[] png = BoBoClipboardSyncHelper.EncodeImageToPng(img);
                        if (png == null || png.Length == 0)
                        {
                            ShowToastHint("本机剪贴板图片过大，建议使用拖放文件传输");
                            return;
                        }
                        string digest = BoBoClipboardSyncHelper.ComputeImageDigest(png);
                        localClipboardGuard.SeedLocal(digest);
                        sc.SendClipboardImage(png, true);
                        ShowToastHint("已将本机剪贴板图片同步到远端（" + Math.Max(1, png.Length / 1024) + " KB，可直接 Ctrl+V）");
                        return;
                    }
                }
                ShowToastHint("本机剪贴板暂无文本或图片可同步");
            }
            catch
            {
                ShowToastHint("读取本机剪贴板失败");
            }
        }

        private void TryAutoForwardLocalClipboardToRemote()
        {
            if (!autoClipboardSync || !remoteSessionConnected || closingIntentionally || IsDisposed) return;
            if (mouseMode == ControlMouseMode.ViewOnly) return;
            BoBoStreamClient sc = streamClient;
            if (sc == null || !sc.IsConnected) return;
            try
            {
                long nowTicks = Stopwatch.GetTimestamp();
                if (Clipboard.ContainsText())
                {
                    string txt = Clipboard.GetText();
                    if (string.IsNullOrEmpty(txt) || txt.Length > BoBoClipboardSyncHelper.MaxClipboardTextChars) return;
                    string digest = BoBoClipboardSyncHelper.ComputeTextDigest(txt);
                    if (localClipboardGuard.ShouldForwardLocal(digest, nowTicks))
                    {
                        sc.SendClipboardText(txt, false);
                    }
                    return;
                }
                if (Clipboard.ContainsImage())
                {
                    using (Image img = Clipboard.GetImage())
                    {
                        byte[] png = BoBoClipboardSyncHelper.EncodeImageToPng(img);
                        if (png == null || png.Length == 0) return;
                        string digest = BoBoClipboardSyncHelper.ComputeImageDigest(png);
                        if (localClipboardGuard.ShouldForwardLocal(digest, nowTicks))
                        {
                            sc.SendClipboardImage(png);
                        }
                    }
                }
            }
            catch { }
        }

        private void CaptureScreenshotToPictures()
        {
            try
            {
                BoBoCoreInterop.BoBoClientNativeHandle nc = nativeClient;
                if (nc == null)
                {
                    ShowToastHint("当前尚未建立远端渲染画面，请稍后重试");
                    return;
                }
                using (Bitmap bmp = nc.TryCaptureDecodedFrameBitmap())
                {
                    if (bmp == null || bmp.Width < 16 || bmp.Height < 16)
                    {
                        ShowToastHint("当前尚未收到可保存的已解码远端帧，请稍后重试");
                        return;
                    }
                    string picRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "BoBoRemote");
                    Directory.CreateDirectory(picRoot);
                    string fileName = "BoBo_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".png";
                    string fullPath = Path.Combine(picRoot, fileName);
                    bmp.Save(fullPath, ImageFormat.Png);
                    ShowToastHint("远端原画截屏已保存：图片\\BoBoRemote\\" + fileName);
                }
            }
            catch
            {
                ShowToastHint("截屏保存失败，请重试");
            }
        }

        internal void ShowToastHint(string text)
        {
            if (string.IsNullOrEmpty(text) || IsDisposed) return;
            SafeUiInvoke(delegate
            {
                if (IsDisposed || hintToast == null || hintToast.IsDisposed) return;
                Rectangle hostRect = videoHost != null && videoHost.IsHandleCreated
                    ? videoHost.RectangleToScreen(videoHost.ClientRectangle)
                    : Bounds;
                Screen curScr = Screen.FromControl(this);
                Rectangle clampedHost = curScr != null ? Rectangle.Intersect(hostRect, curScr.Bounds) : hostRect;
                if (clampedHost.Width < 120 || clampedHost.Height < 80) clampedHost = hostRect;
                hintToast.ShowHint(text, clampedHost, this, Theme.GetDpiScale(this));
                UpdateHudPosition();
            });
        }

        internal void SetWindowedMode(bool windowed)
        {
            if (IsDisposed) return;
            CloseTopBarControlCenter();
            if (miniWindowMode)
            {
                miniWindowMode = false;
                Opacity = 1.0;
            }
            if (windowedMode == windowed) return;
            windowedMode = windowed;
            ApplyWindowStyle(windowedMode, false);
            RefreshTopBarVisuals();
            CenterStatusOverlay();
            SyncChildViewportSize();
            UpdateHudPosition();
            FocusChildViewport();
            if (BoundsMoved != null) { try { BoundsMoved(); } catch { } }
        }

        internal void SetFreeMouse(bool free)
        {
            ApplyMouseModeSelection(free ? ControlMouseMode.Free : ControlMouseMode.Locked, false);
        }

        internal void SetHudVisible(bool visible)
        {
            hudVisible = visible;
            RefreshTopBarVisuals();
            RefreshOpenControlCenter();
            if (hudOverlay != null && !hudOverlay.IsDisposed)
            {
                if (visible && remoteSessionConnected)
                {
                    UpdateHudPosition();
                    if (!hudOverlay.Visible) hudOverlay.Show(this);
                }
                else if (hudOverlay.Visible)
                {
                    hudOverlay.Hide();
                }
            }
        }

        internal void SendRemoteKeys(int[] vks)
        {
            if (vks == null || vks.Length == 0) return;
            BoBoStreamClient sc = streamClient;
            if (sc == null || !sc.IsConnected) return;
            if (vks.Length == 3 && vks[0] == 0x11 && vks[1] == 0x12 && vks[2] == 0x2E)
            {
                sc.SendSas();
            }
            sc.SendKeyCombo(vks);
        }

        internal void SendRemoteText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            BoBoStreamClient sc = streamClient;
            if (sc != null && sc.IsConnected) sc.SendClipboardText(text);
        }

        internal void SetPinnedPeerIdentity(string nodeId, string thumbprint, List<string> alternates)
        {
            pinnedHostNodeId = nodeId ?? "";
            pinnedHostThumbprint = thumbprint ?? "";
            alternateEndpoints = alternates != null ? new List<string>(alternates) : new List<string>();
        }

        internal async Task SwitchQualityAsync(int width, int height, int fps, int bitrateKbps, string modeTag, bool? superDisplayOverride = null)
        {
            if (IsDisposed || closingIntentionally) return;
            BoBoStreamClient scLive = streamClient;
            bool isLive = remoteSessionConnected && scLive != null && scLive.IsConnected;
            if (isLive && !reconfigurePending)
            {
                SaveConfirmedReconfigureSnapshot();
            }
            currentWidth = width > 0 ? width : currentWidth;
            currentHeight = height > 0 ? height : currentHeight;
            currentFps = fps > 0 ? fps : currentFps;
            currentBitrateKbps = bitrateKbps > 0 ? bitrateKbps : currentBitrateKbps;
            currentModeTag = string.IsNullOrEmpty(modeTag)
                ? (currentWidth + "x" + currentHeight + "@" + currentFps)
                : modeTag;
            pendingReconfigRequestedFps = currentFps;
            weakNetEval.MarkReconfigured(Stopwatch.GetTimestamp());
            SyncWeakNetworkBanner(false, "");

            BoBoStreamClient sc = streamClient;
            if (remoteSessionConnected && sc != null && sc.IsConnected)
            {
                // V6 热切换：原连接无缝调整分辨率/帧率/码率，零黑屏不断连；确认前保留上次已生效标题与选中态
                int reqId = ++latestReconfigureRequestId;
                showReconfigureResultToast = true;
                BeginReconfigureAckWait();
                sc.SendReconfigure(
                    activeMonitorIndex, currentWidth, currentHeight, currentFps, currentBitrateKbps,
                    autoBitrate, preferHevc, preserveNativeResolution, reqId,
                    preserveTierResolution, superDisplayOverride, chroma444Enabled);
                return;
            }
            Text = BuildWindowTitle();
            RefreshTopBarVisuals();

            switchingQuality = true;
            try
            {
                await StartOrRestartStreamInternalAsync();
            }
            finally
            {
                switchingQuality = false;
            }
        }

        internal void DisconnectAndClose(bool cancelRemoteHost)
        {
            CloseTopBarControlCenter();
            CancelReconnectLoop();
            if (closingIntentionally)
            {
                if (!IsDisposed)
                {
                    try { Close(); } catch { }
                }
                return;
            }
            closingIntentionally = true;

            bool shouldLockRemote = cancelRemoteHost && lockHostOnDisconnect && (remoteSessionConnected || hasEverPresentedFrame);
            BoBoStreamClient closingSc = streamClient;
            if (closingSc != null && closingSc.IsSessionOnly && !string.IsNullOrEmpty(closingSc.ConnectedHostNodeId))
            {
                BoBoIdentityStore.Default.RevokeSessionPeer(closingSc.ConnectedHostNodeId);
            }
            CleanupSessionResources(cancelRemoteHost, shouldLockRemote, restoreHostAudioOnDisconnect);
            if (!IsDisposed)
            {
                try
                {
                    if (InvokeRequired) BeginInvoke(new Action(delegate { if (!IsDisposed) Close(); }));
                    else Close();
                }
                catch { }
            }
        }

        internal static bool ShouldAbortReconnectOnDisconnect(bool reconnecting, bool allowAutoReconnect, string disconnectCode)
        {
            return !allowAutoReconnect;
        }

        internal void GetLiveMediaQuality(out double lossPct, out double jitterMs, out bool udpBlocked)
        {
            BoBoStreamClient sc = streamClient;
            if (sc == null || !sc.IsConnected)
            {
                lossPct = 0.0;
                jitterMs = 0.0;
                udpBlocked = false;
                return;
            }
            lossPct = sc.LatestPacketLossPct;
            jitterMs = sc.LatestJitterMs;
            udpBlocked = sc.IsUdpBlocked;
        }

        internal bool IsLiveStreamHealthyForRelayHold()
        {
            BoBoStreamClient sc = streamClient;
            return !IsDisposed
                && !closingIntentionally
                && remoteSessionConnected
                && firstFramePresented
                && !reconnecting
                && !stallWarnShown
                && sc != null
                && sc.IsConnected
                && !sc.IsUdpBlocked
                && sc.LatestPacketLossPct < 5.0
                && sc.LatestJitterMs < 50.0
                && lastRttMs < 250.0;
        }

        internal Task<EndpointSwitchOutcome> SwitchEndpointAsync(string newHost, int newPort, string reasonText)
        {
            return SwitchEndpointAsync(newHost, newPort, 0, "", 0, reasonText, "", "", false);
        }

        internal async Task<EndpointSwitchOutcome> SwitchEndpointAsync(
            string newHost,
            int newPort,
            int newUdpPort,
            string newStunHost,
            int newStunPort,
            string reasonText,
            string newV8RelayBaseUrl = "",
            string newV8TargetDeviceCode = "",
            bool preVerified = false)
        {
            if (IsDisposed || closingIntentionally || string.IsNullOrWhiteSpace(newHost))
                return EndpointSwitchOutcome.RolledBackToPrevious;

            string candHost = newHost.Trim();
            int candPort = (newPort > 0 && newPort <= 65535) ? newPort : BoBoProtocol.DefaultTcpPort;
            string candV8Base = (newV8RelayBaseUrl ?? "").Trim();
            string candV8Code = !string.IsNullOrWhiteSpace(newV8TargetDeviceCode)
                ? newV8TargetDeviceCode.Trim()
                : (string.IsNullOrEmpty(candV8Base) ? "" : (v8TargetDeviceCode ?? "").Trim());

            // Make-Before-Break pre-validation: probe candidate relay (including V8 room) while live video keeps playing!
            if (!preVerified)
            {
                BoBoHostProbeResult pre = null;
                try
                {
                    pre = await BoBoStreamClient.ProbeHostAsync(
                        candHost, candPort, BoBoIdentityStore.Default, 3500, CancellationToken.None,
                        pinnedHostNodeId, pinnedHostThumbprint, candV8Base, candV8Code);
                }
                catch { }
                if (IsDisposed || closingIntentionally) return EndpointSwitchOutcome.RolledBackToPrevious;
                if (pre == null || !pre.Reachable || !pre.IsBoBoHost || !pre.AllowIncoming || pre.IdentityConflict)
                    return EndpointSwitchOutcome.RolledBackToPrevious;
            }

            CancelReconnectLoop();
            var switchSw = Stopwatch.StartNew();

            string prevHost = host;
            int prevPort = targetPort;
            bool prevIsCustomRelay = isCustomRelayRoute;
            int prevUdpPort = relayUdpPort;
            string prevStunHost = customStunHost;
            int prevStunPort = customStunPort;
            string prevV8Base = v8RelayBaseUrl;
            string prevV8Code = v8TargetDeviceCode;

            host = candHost;
            targetPort = candPort;
            isCustomRelayRoute = true;
            relayUdpPort = (newUdpPort > 0 && newUdpPort <= 65535) ? newUdpPort : 0;
            customStunHost = (newStunHost ?? "").Trim();
            customStunPort = (newStunPort > 0 && newStunPort <= 65535) ? newStunPort : 0;
            v8RelayBaseUrl = candV8Base;
            v8TargetDeviceCode = candV8Code;

            ShowStatusOverlay(
                "正在切换新中转节点",
                string.IsNullOrEmpty(reasonText)
                    ? ("正在切换至节点 " + host + ":" + targetPort + "…")
                    : reasonText,
                false);

            Tuple<bool, string, string> res = await StartOrRestartStreamInternalAsync(true, 9000);
            if (res.Item1 && launchCts != null && !IsDisposed && !closingIntentionally)
            {
                bool presented = await WaitForFirstFramePresentedAsync(sessionGeneration, 6000, launchCts.Token);
                if (presented)
                {
                    switchSw.Stop();
                    qoeRelaySwitchCount++;
                    qoeRelaySwitchTotalMs += Math.Round(switchSw.Elapsed.TotalMilliseconds, 1);
                    ConnectionTelemetry.RecordFlightEvent("relay_migrated",
                        "switched in " + Math.Round(switchSw.Elapsed.TotalMilliseconds) + "ms v8=" + (!string.IsNullOrEmpty(v8RelayBaseUrl) ? "1" : "0"));
                    return EndpointSwitchOutcome.Switched;
                }
            }
            if (IsDisposed || closingIntentionally) return EndpointSwitchOutcome.RolledBackToPrevious;

            host = prevHost;
            targetPort = prevPort;
            isCustomRelayRoute = prevIsCustomRelay;
            relayUdpPort = prevUdpPort;
            customStunHost = prevStunHost;
            customStunPort = prevStunPort;
            v8RelayBaseUrl = prevV8Base;
            v8TargetDeviceCode = prevV8Code;

            Tuple<bool, string, string> rollbackRes = await StartOrRestartStreamInternalAsync(true, 10000);
            if (rollbackRes.Item1 && launchCts != null && !IsDisposed && !closingIntentionally)
            {
                bool rollbackPresented = await WaitForFirstFramePresentedAsync(sessionGeneration, 6000, launchCts.Token);
                if (rollbackPresented) return EndpointSwitchOutcome.RolledBackToPrevious;
            }
            if (!IsDisposed && !closingIntentionally)
            {
                BeginAutoReconnectAsync("备用中转节点未出画且原线路暂未恢复，正在自动重连原线路");
            }
            return EndpointSwitchOutcome.ReconnectingFallback;
        }

        private async Task<Tuple<bool, string, string>> StartOrRestartStreamInternalAsync(bool preserveReconnectLoop = false, int connectTimeoutMs = 0)
        {
            if (!preserveReconnectLoop) CancelReconnectLoop();
            int gen = Interlocked.Increment(ref sessionGeneration);
            remoteSessionConnected = false;
            firstFramePresented = false;
            streamStartedUtcTicks = 0;
            lastPresentedFrameCount = 0;
            lastPresentedAdvanceTicks = 0;
            stallIdrRequested = false;
            secondStallIdrRequested = false;
            stallTcpFallbackTriggered = false;
            wasMinimizedDuringStream = false;
            stallWarnShown = false;
            pendingPolicyAckToast = false;
            lastErrorMessage = "";

            StopCurrentPlayerAndCancelCts(true, false, restoreHostAudioOnDisconnect, true);

            if (IsDisposed || closingIntentionally)
                return Tuple.Create(false, "CLOSED", "会话窗口已关闭");
            if (!preserveReconnectLoop)
                ShowStatusOverlay("正在连接 " + hostDisplayName, "正在与对方 BoBo远程 建立 TLS 1.2 双端加密通道（" + currentModeTag + "）…", false);

            string coreErr;
            if (!BoBoCoreInterop.EnsureLoaded(out coreErr))
            {
                if (!preserveReconnectLoop)
                    ShowFatalError(coreErr ?? "内置 BoBoCore 原生内核加载失败。", false);
                return Tuple.Create(false, "CORE_LOAD", coreErr ?? "内置 BoBoCore 原生内核加载失败。");
            }

            CancellationTokenSource cts = new CancellationTokenSource();
            launchCts = cts;

            var client = new BoBoStreamClient(BoBoIdentityStore.Default);
            string nativeErr;
            BoBoCoreInterop.BoBoClientNativeHandle nc = BoBoCoreInterop.CreateClientSession(
                videoHost.Handle,
                currentWidth,
                currentHeight,
                freeMouseMode,
                delegate(BoBoInputPacket pkt)
                {
                    if (client.IsConnected) client.SendInputPacket(pkt);
                },
                delegate(int hotkeyCode, int param)
                {
                    HandleNativeHotkey(hotkeyCode, gen);
                },
                out nativeErr);

            if (nc == null)
            {
                client.Dispose();
                if (!preserveReconnectLoop)
                    ShowFatalError(nativeErr ?? "初始化进程内 D3D11VA 渲染视口失败。", false);
                return Tuple.Create(false, "RENDER_INIT", nativeErr ?? "初始化进程内 D3D11VA 渲染视口失败。");
            }

            lock (procGate)
            {
                streamClient = client;
                nativeClient = nc;
            }

            SyncChildViewportSize();
            nc.SetScaleMode(scaleMode);
            SyncRendererSharpness(currentBitrateKbps);
            nc.SetViewOnly(mouseMode == ControlMouseMode.ViewOnly);
            nc.SetSysKeys(sendSystemShortcuts);
            ApplyVolumeToNative();

            client.StreamStarted += delegate(List<BoBoMonitorDescriptor> mons, int w, int h, int fps)
            {
                if (gen != sessionGeneration) return;
                if (!string.IsNullOrEmpty(client.ConnectedHostNodeId)) pinnedHostNodeId = client.ConnectedHostNodeId;
                if (!string.IsNullOrEmpty(client.ConnectedHostThumbprint)) pinnedHostThumbprint = client.ConnectedHostThumbprint;
                string remotePlat = client.RemotePlatform ?? BoBoProtocol.PlatformWindows;
                string remoteCtrlMode = client.RemoteHostControlMode ?? BoBoProtocol.ControlModeFull;
                bool isViewOnlyRemote = string.Equals(remoteCtrlMode, BoBoProtocol.ControlModeViewOnly, StringComparison.OrdinalIgnoreCase);

                SafeUiInvoke(delegate
                {
                    if (gen != sessionGeneration || IsDisposed) return;
                    if (mons != null && mons.Count > 0)
                    {
                        remoteMonitors = mons;
                        int idx = Math.Max(0, Math.Min(activeMonitorIndex, mons.Count - 1));
                        hostNativeWidth = mons[idx].Width;
                        hostNativeHeight = mons[idx].Height;
                    }
                    if (client.InitialNativeDesktopWidth > 0 && client.InitialNativeDesktopHeight > 0)
                    {
                        hostNativeWidth = client.InitialNativeDesktopWidth;
                        hostNativeHeight = client.InitialNativeDesktopHeight;
                    }
                    if (client.InitialDisplayScalePercent > 0)
                        displayScalePercent = client.InitialDisplayScalePercent;
                    if (client.InitialHostDisplayHz > 0)
                        hostDisplayHz = client.InitialHostDisplayHz;
                    actualStreamSize = new Size(w, h);
                    SaveConfirmedReconfigureSnapshot();
                    MaybeUpgradeBitrateForActualResolution(w, h, fps);
                    if (mobileNavBar != null && !mobileNavBar.IsDisposed)
                    {
                        mobileNavBar.Visible = string.Equals(remotePlat, BoBoProtocol.PlatformAndroid, StringComparison.OrdinalIgnoreCase);
                    }
                    if (isViewOnlyRemote)
                    {
                        ApplyMouseModeSelection(ControlMouseMode.ViewOnly, false);
                    }
                    remoteSessionConnected = true;
                    firstFramePresented = false;
                    streamStartedUtcTicks = Stopwatch.GetTimestamp();
                    lastPresentedFrameCount = 0;
                    lastPresentedAdvanceTicks = streamStartedUtcTicks;
                    stallIdrRequested = false;
                    secondStallIdrRequested = false;
                    stallTcpFallbackTriggered = false;
                    wasMinimizedDuringStream = false;
                    stallWarnShown = false;
                    client.SendDisconnectPolicy(lockHostOnDisconnect, restoreHostAudioOnDisconnect);
                    SyncChildViewportSize();
                    SendViewportIfChanged();
                    remotePrivacyActive = client.RemotePrivacyActive;
                    autoClipboardSync = client.InitialClipboardSyncActive;
                    hostAudio = !client.InitialHostMuted;
                    privacyPending = false;
                    muteHostPending = false;
                    clipboardSyncPending = false;
                    privacyAckTimer.Stop();
                    muteHostAckTimer.Stop();
                    clipboardSyncAckTimer.Stop();
                    RefreshOpenControlCenter();
                    if (autoRemotePrivacyOnConnect && !remotePrivacyActive)
                    {
                        BoBoStreamClient retryClient = client;
                        int retryGen = gen;
                        Task.Run(async delegate
                        {
                            try
                            {
                                await Task.Delay(450).ConfigureAwait(false);
                                if (retryGen != sessionGeneration || IsDisposed || closingIntentionally || remotePrivacyActive) return;
                                if (retryClient != null && retryClient.IsConnected)
                                    retryClient.SendSetPrivacy(true);
                                await Task.Delay(900).ConfigureAwait(false);
                                if (retryGen != sessionGeneration || IsDisposed || closingIntentionally || remotePrivacyActive) return;
                                SafeUiInvoke(delegate
                                {
                                    if (retryGen == sessionGeneration && !IsDisposed && !remotePrivacyActive)
                                        ShowToastHint("被控端未能开启防窥黑屏（可能处于锁屏、UAC 或受限状态），当前未防窥");
                                });
                            }
                            catch { }
                        });
                    }
                    ShowStatusOverlay("通道已就绪，正在等待首帧画面",
                        "控制与安全通道已连通，正在等待首个有效桌面画面渲染上屏（" + currentModeTag + "）…", false);
                    StartStatsPollingTimer(150);

                    BoBoCoreInterop.BoBoClientNativeHandle ncCheck = nativeClient;
                    if (ncCheck != null)
                    {
                        int liveBps = client.ActiveBitrateKbps > 0 ? client.ActiveBitrateKbps : currentBitrateKbps;
                        NativeStreamStats preStats = ncCheck.GetStats(client.LatestRttMs, liveBps);
                        if (preStats.HasPresentedFrame || preStats.TotalPresentedFrames > 0)
                        {
                            lastPresentedFrameCount = preStats.TotalPresentedFrames;
                            MarkFirstFramePresented(gen);
                        }
                    }
                });
            };

            client.DisconnectPolicyStateChanged += delegate(bool ok, bool lockConfirmed, bool restoreConfirmed, int reqId, string reason)
            {
                if (gen != sessionGeneration || IsDisposed) return;
                SafeUiInvoke(delegate
                {
                    if (gen != sessionGeneration || IsDisposed) return;
                    if (disconnectPolicyPending && reqId > 0 && reqId < disconnectPolicyPendingReqId) return;
                    bool hadPending = disconnectPolicyPending;
                    disconnectPolicyPending = false;
                    disconnectPolicyAckTimer.Stop();
                    lockHostOnDisconnect = lockConfirmed;
                    restoreHostAudioOnDisconnect = restoreConfirmed;
                    lastConfirmedLockHostOnDisconnect = lockConfirmed;
                    lastConfirmedRestoreHostAudioOnDisconnect = restoreConfirmed;
                    if (ok && LockHostOnDisconnectPreferenceChanged != null)
                        try { LockHostOnDisconnectPreferenceChanged(lockConfirmed); } catch { }
                    RefreshOpenControlCenter();
                    if (pendingPolicyAckToast || hadPending)
                    {
                        pendingPolicyAckToast = false;
                        if (ok)
                        {
                            ShowToastHint("被控端已确认保存："
                                + (lockConfirmed ? "断开后自动锁屏" : "断开后不锁屏")
                                + " · "
                                + (restoreConfirmed ? "断开后恢复声音" : "断开后不恢复声音"));
                        }
                        else
                        {
                            string detail = string.IsNullOrEmpty(reason) ? "被控端未接受断开策略更改" : reason;
                            ShowToastHint("断开策略保存失败：" + detail + "（已恢复确认态）");
                        }
                    }
                });
            };

            client.RttUpdated += delegate(double rtt)
            {
                lastRttMs = rtt;
            };

            client.RemotePrivacyStateChanged += delegate(bool active)
            {
                if (gen != sessionGeneration || IsDisposed) return;
                SafeUiInvoke(delegate
                {
                    if (gen != sessionGeneration || IsDisposed) return;
                    remotePrivacyActive = active;
                    RefreshOpenControlCenter();
                });
            };

            client.PrivacyAckReceived += delegate(bool ok, bool active, bool requested, int reqId, string reason)
            {
                if (gen != sessionGeneration || IsDisposed) return;
                SafeUiInvoke(delegate
                {
                    if (gen != sessionGeneration || IsDisposed) return;
                    if (privacyPending && reqId > 0 && reqId < privacyPendingReqId) return;
                    bool hadPending = privacyPending;
                    privacyPending = false;
                    privacyAckTimer.Stop();
                    remotePrivacyActive = active;
                    RefreshOpenControlCenter();
                    if (!hadPending && ok && active == requested) return;
                    if (ok && active == requested)
                    {
                        ShowToastHint(active ? "被控端已确认开启物理防窥遮罩" : "被控端已确认关闭防窥屏");
                    }
                    else
                    {
                        string detail = string.IsNullOrEmpty(reason) ? "被控端未能完成屏幕遮罩" : reason;
                        ShowToastHint((requested ? "防窥未开启：" : "防窥关闭失败：") + detail + "（当前：" + (active ? "防窥开启" : "未防窥") + "）");
                    }
                });
            };

            client.HostMuteStateChanged += delegate(bool ok, bool muted, bool requested, int reqId, string reason)
            {
                if (gen != sessionGeneration || IsDisposed) return;
                SafeUiInvoke(delegate
                {
                    if (gen != sessionGeneration || IsDisposed) return;
                    if (muteHostPending && reqId > 0 && reqId < muteHostPendingReqId) return;
                    muteHostPending = false;
                    muteHostAckTimer.Stop();
                    hostAudio = !muted;
                    if (ok && HostAudioPreferenceChanged != null)
                        try { HostAudioPreferenceChanged(hostAudio); } catch { }
                    RefreshOpenControlCenter();
                    if (ok && muted == requested)
                    {
                        ShowToastHint(muted ? "被控端已确认静音扬声器（仅控制端播放声音）" : "被控端已确认恢复同步发声");
                    }
                    else
                    {
                        string detail = string.IsNullOrEmpty(reason) ? "被控端音频通道未能应用更改" : reason;
                        ShowToastHint("远端静音切换失败：" + detail + "（当前：" + (muted ? "被控端静音" : "同步发声") + "）");
                    }
                });
            };

            client.ClipboardSyncStateChanged += delegate(bool ok, bool enabled, bool requested, int reqId, string reason)
            {
                if (gen != sessionGeneration || IsDisposed) return;
                SafeUiInvoke(delegate
                {
                    if (gen != sessionGeneration || IsDisposed) return;
                    if (clipboardSyncPending && reqId > 0 && reqId < clipboardSyncPendingReqId) return;
                    clipboardSyncPending = false;
                    clipboardSyncAckTimer.Stop();
                    autoClipboardSync = enabled;
                    if (ok && !client.IsSessionOnly && AutoClipboardSyncPreferenceChanged != null)
                        try { AutoClipboardSyncPreferenceChanged(autoClipboardSync); } catch { }
                    RefreshOpenControlCenter();
                    if (ok && enabled == requested)
                    {
                        if (enabled)
                        {
                            TryAutoForwardLocalClipboardToRemote();
                            ShowToastHint("双向剪贴板自动同步已开启（主控与被控端均已确认生效）");
                        }
                        else
                        {
                            ShowToastHint("双向剪贴板自动同步已暂停（主控与被控端均已停止发送）");
                        }
                    }
                    else
                    {
                        string detail = string.IsNullOrEmpty(reason) ? "被控端未能修改剪贴板同步状态" : reason;
                        ShowToastHint("剪贴板同步切换失败：" + detail + "（当前：" + (enabled ? "双向开启" : "已暂停") + "）");
                    }
                });
            };

            client.DisplayScaleAckReceived += delegate(bool ok, int scalePct, int reqId, string scaleErr)
            {
                if (gen != sessionGeneration || IsDisposed) return;
                SafeUiInvoke(delegate
                {
                    if (gen != sessionGeneration || IsDisposed) return;
                    if (displayScalePending && reqId > 0 && reqId < displayScalePendingReqId) return;
                    displayScalePending = false;
                    displayScaleAckTimer.Stop();
                    if (ok && scalePct > 0)
                    {
                        displayScalePercent = scalePct;
                        lastConfirmedDisplayScalePercent = scalePct;
                    }
                    else if (!ok)
                    {
                        displayScalePercent = scalePct > 0 ? scalePct : lastConfirmedDisplayScalePercent;
                        lastConfirmedDisplayScalePercent = displayScalePercent;
                    }
                    RefreshOpenControlCenter();
                    if (ok)
                        ShowToastHint("远端屏幕缩放已生效：" + displayScalePercent + "%（断开远控后自动恢复）");
                    else
                        ShowToastHint((string.IsNullOrEmpty(scaleErr) ? "远端屏幕缩放切换未成功" : scaleErr) + "（当前保持 " + displayScalePercent + "%）");
                });
            };

            client.DisplayStateChanged += delegate(BoBoDisplayState state)
            {
                SafeUiInvoke(delegate
                {
                    if (gen != sessionGeneration || IsDisposed) return;
                    if (state.RequestId != displayRequestId || (state.MonitorIndex >= 0 && state.MonitorIndex != activeMonitorIndex)) return;
                    if (state.NativeDesktopWidth > 0 && state.NativeDesktopHeight > 0)
                    {
                        hostNativeWidth = state.NativeDesktopWidth;
                        hostNativeHeight = state.NativeDesktopHeight;
                    }
                    if (state.StreamWidth > 0 && state.StreamHeight > 0)
                    {
                        actualStreamSize = new Size(state.StreamWidth, state.StreamHeight);
                        MaybeUpgradeBitrateForActualResolution(state.StreamWidth, state.StreamHeight, currentFps);
                    }
                    displayState = state;
                    RefreshTopBarVisuals();
                    RefreshOpenControlCenter();
                    if (showDisplayResult && superDisplayMode && state.Active)
                    {
                        showDisplayResult = false;
                        ShowToastHint(GetSuperDisplayStatus());
                    }
                });
            };

            client.ReconfigureCompleted += delegate(BoBoReconfigureResult res)
            {
                if (gen != sessionGeneration || IsDisposed || res == null) return;
                SafeUiInvoke(delegate
                {
                    if (gen != sessionGeneration || IsDisposed) return;
                    if (res.RequestId > 0 && res.RequestId < latestReconfigureRequestId) return;
                    bool wasChromaPending = chroma444Pending;
                    StopReconfigureAckWait();
                    if (!res.Ok)
                    {
                        showReconfigureResultToast = false;
                        RestoreConfirmedReconfigureSnapshot();
                        string errText = string.IsNullOrEmpty(res.Error) ? "画质或屏幕切换失败，已保持原档位" : res.Error;
                        ShowToastHint(errText);
                        return;
                    }
                    if (res.MonitorIndex >= 0 && remoteMonitors != null && res.MonitorIndex < remoteMonitors.Count)
                    {
                        activeMonitorIndex = res.MonitorIndex;
                        BoBoMonitorDescriptor m = remoteMonitors[res.MonitorIndex];
                        if (m.Width > 0 && m.Height > 0)
                        {
                            hostNativeWidth = m.Width;
                            hostNativeHeight = m.Height;
                        }
                    }
                    if (res.NativeDesktopWidth > 0 && res.NativeDesktopHeight > 0)
                    {
                        hostNativeWidth = res.NativeDesktopWidth;
                        hostNativeHeight = res.NativeDesktopHeight;
                    }
                    if (res.Width > 0 && res.Height > 0)
                    {
                        actualStreamSize = new Size(res.Width, res.Height);
                    }
                    if (res.Fps > 0) currentFps = res.Fps;
                    if (res.HostDisplayHz > 0) hostDisplayHz = res.HostDisplayHz;
                    if (res.DisplayScalePercent > 0)
                    {
                        displayScalePercent = res.DisplayScalePercent;
                        lastConfirmedDisplayScalePercent = res.DisplayScalePercent;
                    }
                    int effectiveRate = res.BitrateKbps > 0 ? res.BitrateKbps : currentBitrateKbps;
                    if (autoBitrate || res.TargetBitrateKbps <= 0)
                    {
                        if (res.BitrateKbps > 0) currentBitrateKbps = res.BitrateKbps;
                    }
                    else
                    {
                        currentBitrateKbps = res.TargetBitrateKbps;
                    }
                    SyncRendererSharpness(effectiveRate);
                    if (!string.IsNullOrEmpty(res.VideoCodec))
                    {
                        bool hevcActive = string.Equals(res.VideoCodec, "hevc", StringComparison.OrdinalIgnoreCase);
                        preferHevc = hevcActive;
                        trueColor = hevcActive;
                    }
                    int tagH = res.Height > 0 ? res.Height : (actualStreamSize.Height > 0 ? actualStreamSize.Height : currentHeight);
                    currentModeTag = tagH + "p" + currentFps + " · " + FormatQualityTierBadge(qualityTier, currentBitrateKbps);
                    bool fpsClamped = pendingReconfigRequestedFps > 0 && res.Fps > 0 && res.Fps < pendingReconfigRequestedFps;
                    pendingReconfigRequestedFps = 0;
                    SaveConfirmedReconfigureSnapshot();
                    Text = BuildWindowTitle();
                    RefreshTopBarVisuals();
                    RefreshOpenControlCenter();
                    string confirmMsg = "";
                    if (!string.IsNullOrEmpty(res.Notice))
                    {
                        showReconfigureResultToast = false;
                        confirmMsg = res.Notice;
                    }
                    else if (showReconfigureResultToast)
                    {
                        showReconfigureResultToast = false;
                        int effShowW = res.Width > 0 ? res.Width : actualStreamSize.Width;
                        int effShowH = res.Height > 0 ? res.Height : actualStreamSize.Height;
                        string clampNote = fpsClamped
                            ? ("（受被控显示器 " + (hostDisplayHz > 0 ? (hostDisplayHz + "Hz") : (currentFps + "Hz")) + " 限制已降档）")
                            : "";
                        confirmMsg = "已生效" + clampNote + "：" + effShowW + "×" + effShowH + " · " + currentFps + " 帧 · " +
                            (preferHevc ? "H.265" : "H.264") + " · " + (currentBitrateKbps / 1000) + " Mbps";
                    }
                    else if (wasChromaPending)
                    {
                        confirmMsg = chroma444Enabled
                            ? "被控端已确认开启「真 RGB 4:4:4 无损精修」（静止 85ms 无损精修）"
                            : "被控端已确认关闭真 RGB 4:4:4 无损精修";
                    }
                    if (!string.IsNullOrEmpty(confirmMsg))
                    {
                        if (firstFramePresented)
                        {
                            // Wait until the next rendered frame arrives (or 450ms on a static desktop) before concluding the switch notice
                            waitingNewFrameAfterReconfig = true;
                            presentedFramesAtReconfigAck = lastPresentedFrameCount;
                            reconfigAckTicks = Stopwatch.GetTimestamp();
                            pendingReconfigConfirmedToast = confirmMsg;
                        }
                        else
                        {
                            ShowToastHint(confirmMsg);
                        }
                    }
                });
            };

            client.StreamError += delegate(string code, string emsg)
            {
                if (gen != sessionGeneration) return;
                lastErrorMessage = emsg;
            };

            client.HostNoticeReceived += delegate(string code, string nmsg)
            {
                if (gen != sessionGeneration || IsDisposed) return;
                SafeUiInvoke(delegate
                {
                    if (gen != sessionGeneration || IsDisposed || string.IsNullOrEmpty(nmsg)) return;
                    ShowToastHint(nmsg);
                });
            };

            client.RemoteClipboardTextReceived += delegate(string remoteText)
            {
                if (gen != sessionGeneration || IsDisposed || !autoClipboardSync) return;
                if (string.IsNullOrEmpty(remoteText) || remoteText.Length > BoBoClipboardSyncHelper.MaxClipboardTextChars) return;
                string digest = BoBoClipboardSyncHelper.ComputeTextDigest(remoteText);
                localClipboardGuard.RecordRemoteApplied(digest, Stopwatch.GetTimestamp());
                SafeUiInvoke(delegate
                {
                    if (gen != sessionGeneration || IsDisposed || !autoClipboardSync) return;
                    try { Clipboard.SetText(remoteText); } catch { }
                });
            };

            client.RemoteClipboardImageReceived += delegate(byte[] remotePng)
            {
                if (gen != sessionGeneration || IsDisposed || !autoClipboardSync) return;
                if (remotePng == null || remotePng.Length == 0 || remotePng.Length > BoBoClipboardSyncHelper.MaxClipboardPngBytes) return;
                Bitmap bmp = BoBoClipboardSyncHelper.DecodePngToBitmap(remotePng);
                if (bmp == null) return;
                string digest = BoBoClipboardSyncHelper.ComputeImageDigest(remotePng);
                localClipboardGuard.RecordRemoteApplied(digest, Stopwatch.GetTimestamp());
                SafeUiInvoke(delegate
                {
                    using (bmp)
                    {
                        if (gen != sessionGeneration || IsDisposed || !autoClipboardSync) return;
                        try { Clipboard.SetImage(bmp); } catch { }
                    }
                });
            };

            client.Disconnected += delegate(string reason)
            {
                if (gen != sessionGeneration || closingIntentionally || switchingQuality || IsDisposed) return;
                SafeUiInvoke(delegate
                {
                    if (gen != sessionGeneration || closingIntentionally || switchingQuality || IsDisposed) return;
                    string discCode = client.LastDisconnectCode;
                    bool allowAuto = client.LastDisconnectAllowsAutoReconnect;
                    if (ShouldAbortReconnectOnDisconnect(reconnecting, allowAuto, discCode))
                    {
                        CancelReconnectLoop();
                        NotifyStatus("远程桌面会话已结束：" + (string.IsNullOrEmpty(reason) ? "对方已断开" : reason));
                        DisconnectAndClose(false);
                        return;
                    }
                    if (reconnecting) return;
                    string effectiveErr = string.IsNullOrEmpty(lastErrorMessage) ? (reason ?? "") : lastErrorMessage;
                    if (allowAuto && (remoteSessionConnected || hasEverPresentedFrame) && IsRetriableReconnectError(discCode, effectiveErr))
                    {
                        BeginAutoReconnectAsync(string.IsNullOrEmpty(effectiveErr) ? "连接意外中断" : effectiveErr);
                    }
                    else if (remoteSessionConnected || !allowAuto)
                    {
                        NotifyStatus("远程桌面会话已结束：" + (string.IsNullOrEmpty(reason) ? "对方已断开" : reason));
                        DisconnectAndClose(false);
                    }
                    else
                    {
                        ShowFatalError(string.IsNullOrEmpty(effectiveErr) ? "连接未能完成" : effectiveErr, IsRetriableReconnectError(discCode, effectiveErr));
                    }
                });
            };

            Size initSuperTarget = superDisplayMode
                ? (resolutionMode == ControlResolutionMode.Custom
                    ? new Size(currentWidth, currentHeight)
                    : GetLocalMonitorResolution())
                : GetPhysicalVideoViewport();
            lastRequestedViewport = initSuperTarget;
            lastRequestedFullscreen = superDisplayMode || (!windowedMode && !miniWindowMode);
            lastRequestedPreserveNative = preserveNativeResolution;
            lastRequestedPreserveTier = preserveTierResolution;
            lastSuperDisplayRequestEnabled = superDisplayMode && CanAdaptViewport(lastRequestedViewport);
            displayRequestId = 0;
            displayState = null;
            actualStreamSize = Size.Empty;
            var startOpts = new BoBoStreamStartOptions
            {
                Host = host,
                Port = targetPort,
                MonitorIndex = activeMonitorIndex,
                Width = currentWidth,
                Height = currentHeight,
                Fps = currentFps,
                BitrateKbps = currentBitrateKbps,
                AutoBitrate = autoBitrate,
                FreeMouse = freeMouseMode,
                MuteHostAudio = !hostAudio,
                LockOnDisconnect = lockHostOnDisconnect,
                RestoreHostAudio = restoreHostAudioOnDisconnect,
                PreferCompressedAudio = preferCompressedAudio,
                PreferHevc = preferHevc,
                Chroma444 = chroma444Enabled,
                RequestPrivacy = autoRemotePrivacyOnConnect,
                ClipboardSync = autoClipboardSync,
                PreserveNativeResolution = preserveNativeResolution,
                PreserveTierResolution = preserveTierResolution,
                ExpectedHostNodeId = pinnedHostNodeId,
                ExpectedHostThumbprint = pinnedHostThumbprint,
                SuperDisplay = lastSuperDisplayRequestEnabled,
                ClientWidth = lastRequestedViewport.Width,
                ClientHeight = lastRequestedViewport.Height,
                ClientFullscreen = lastRequestedFullscreen,
                IsCustomRelay = isCustomRelayRoute,
                RelayUdpPort = relayUdpPort,
                V8RelayBaseUrl = v8RelayBaseUrl,
                V8TargetDeviceCode = v8TargetDeviceCode,
                CustomStunHost = customStunHost,
                CustomStunPort = customStunPort,
                ConnectTimeoutMs = connectTimeoutMs
            };

            Tuple<bool, string, string> connRes;
            try
            {
                connRes = await client.ConnectAndStartStreamAsync(startOpts, nc, cts.Token);
            }
            catch (OperationCanceledException)
            {
                return Tuple.Create(false, "CANCELED", "连接已取消");
            }
            catch (Exception ex)
            {
                if (!preserveReconnectLoop && gen == sessionGeneration && !closingIntentionally && !IsDisposed)
                    ShowFatalError("发起 BoBo V6 加密串流失败：" + ex.Message, true);
                return Tuple.Create(false, "EXCEPTION", ex.Message);
            }

            if (gen != sessionGeneration || closingIntentionally || IsDisposed)
                return Tuple.Create(false, "SUPERSEDED", "连接已被新请求替代");

            if (!connRes.Item1)
            {
                if (preserveReconnectLoop) return connRes;
                if (string.Equals(connRes.Item2, "PAIR_REQUIRED", StringComparison.Ordinal))
                {
                    NotifyStatus("目标主机尚未授权本机 BoBo 客户端，请输入对方生成的 4 位临时配对码。");
                    if (PairRequired != null)
                    {
                        try { PairRequired(host); } catch { }
                    }
                    DisconnectAndClose(false);
                    return connRes;
                }
                bool retriable = IsRetriableReconnectError(connRes.Item2, connRes.Item3);
                if (!retriable)
                {
                    ShowFatalError(string.IsNullOrEmpty(connRes.Item3) ? "无法连接目标 BoBo远程 主机。" : connRes.Item3, false);
                    return connRes;
                }
                if (hasEverPresentedFrame || alternateEndpoints.Count > 0)
                {
                    BeginAutoReconnectAsync(connRes.Item3);
                    return connRes;
                }
                ShowFatalError(string.IsNullOrEmpty(connRes.Item3) ? "无法连接目标 BoBo远程 主机。" : connRes.Item3, true);
                return connRes;
            }

            if (!firstFramePresented)
            {
                ShowStatusOverlay("正在加载实时画面", "已完成双端 TLS 身份校验，正在接收并渲染首帧视频画面…", false);
            }
            return Tuple.Create(true, "OK", "");
        }

        internal void SetRouteTransportHints(BoBoConnectionRoute route)
        {
            if (route == null) return;
            isCustomRelayRoute = (route.Kind == BoBoRouteKind.CustomRelay);
            relayUdpPort = route.CustomRelayUdpPort;
            v8RelayBaseUrl = route.V8RelayBaseUrl ?? "";
            v8TargetDeviceCode = route.V8TargetDeviceCode ?? "";
            customStunHost = route.RemoteAddress != null ? route.RemoteAddress.ToString() : "";
            customStunPort = route.CustomRelayStunPort;
        }

        private string GetConnectionPath(BoBoStreamClient client)
        {
            if (client == null || !remoteSessionConnected) return "";
            string route = ConnectionRouteLabelProvider != null ? ConnectionRouteLabelProvider() : "";
            string tr = client.ActiveTransportLabel;
            string pathLabel = client.ActiveUdpPathLabel;
            if (!string.IsNullOrEmpty(pathLabel) && tr.IndexOf(pathLabel, StringComparison.Ordinal) < 0)
            {
                tr = pathLabel + " · " + tr;
            }
            if (client.IsDirectUdpPromoted &&
                (route.StartsWith("Tailscale", StringComparison.Ordinal)
                    || route.StartsWith("自建兜底中转", StringComparison.Ordinal)
                    || route.StartsWith("V8 动态房间", StringComparison.Ordinal)))
            {
                return tr;
            }
            return string.IsNullOrEmpty(route) ? tr : route + " · " + tr;
        }

        private void StartStatsPollingTimer(int intervalMs = 500)
        {
            if (statsTimer != null)
            {
                statsTimer.Interval = Math.Max(100, intervalMs);
                return;
            }
            statsTimer = new System.Windows.Forms.Timer { Interval = Math.Max(100, intervalMs) };
            statsTimer.Tick += delegate
            {
                if (IsDisposed || !remoteSessionConnected) return;
                BoBoCoreInterop.BoBoClientNativeHandle nc = nativeClient;
                BoBoStreamClient sc = streamClient;
                if (nc == null || sc == null) return;
                int liveBps = sc.ActiveBitrateKbps > 0 ? sc.ActiveBitrateKbps : currentBitrateKbps;
                NativeStreamStats stats = nc.GetStats(sc.LatestRttMs, liveBps);
                stats.Codec = sc.ActiveVideoCodecLabel;
                stats.PacketLossPct = sc.LatestPacketLossPct;
                stats.JitterMs = sc.LatestJitterMs;
                stats.FecRecoveredPackets = sc.UdpFecRecoveredPackets;
                stats.NackRecoveredPackets = sc.UdpNackRecoveredPackets;
                stats.DroppedIncompleteFrames = sc.UdpDroppedFrames;
                stats.Transport = GetConnectionPath(sc);
                stats.TargetBitrateKbps = sc.TargetBitrateKbps > 0 ? sc.TargetBitrateKbps : currentBitrateKbps;
                stats.EncoderBitrateKbps = sc.EncoderBitrateKbps;
                stats.MeasuredSendKbps = sc.HostMeasuredSendKbps;
                stats.MeasuredRecvKbps = sc.ClientMeasuredRecvKbps;
                stats.UdpSendBufBytes = sc.ClientUdpSendBufBytes > 0 ? sc.ClientUdpSendBufBytes : sc.HostUdpSendBufBytes;
                stats.UdpRecvBufBytes = sc.ClientUdpRecvBufBytes > 0 ? sc.ClientUdpRecvBufBytes : sc.HostUdpRecvBufBytes;
                stats.BandwidthLimited = sc.HostBandwidthLimited;
                stats.TargetFps = currentFps;
                stats.ConfirmedHostFps = lastConfirmedFps > 0 ? lastConfirmedFps : currentFps;
                stats.LocalDisplayHz = localDisplayHz;
                if (string.IsNullOrEmpty(stats.ChromaFormat)) stats.ChromaFormat = stats.Chroma444Active ? "RGB 4:4:4 无损" : "NV12 4:2:0";
                lastTargetBitrateKbps = stats.TargetBitrateKbps;
                lastEncoderBitrateKbps = stats.EncoderBitrateKbps;
                lastMeasuredSendKbps = stats.MeasuredSendKbps;
                lastMeasuredRecvKbps = stats.MeasuredRecvKbps;
                lastRttMs = stats.RttMs;
                lastPacketLossPct = stats.PacketLossPct;
                lastJitterMs = stats.JitterMs;
                lastPresentedFps = stats.Fps;
                lastDisplayedFps = stats.DisplayedFps;
                lastHasDxgiDisplayStats = stats.HasDxgiDisplayStats;
                lastChroma444Active = stats.Chroma444Active;
                lastFrameIntervalP50Ms = stats.FrameIntervalP50Ms;
                lastFrameIntervalP95Ms = stats.FrameIntervalP95Ms;
                lastFrameIntervalP99Ms = stats.FrameIntervalP99Ms;
                lastFrameIntervalMaxMs = stats.FrameIntervalMaxMs;
                lastDecodeDroppedFrames = stats.DecodeDroppedFrames;
                lastNetIncompleteDrops = stats.DroppedIncompleteFrames;
                lastPacingSkippedFrames = stats.PacingSkippedFrames;
                lastDwmReplacedFrames = stats.DwmReplacedFrames;
                lastStutterOver50Ms = stats.StutterOver50Ms;
                if (stats.RttMs > 0.1)
                {
                    qoeRttSum += stats.RttMs;
                    qoeLossSum += Math.Max(0.0, stats.PacketLossPct);
                    qoeSampleCount++;
                }
                if (stats.FrameIntervalMaxMs >= 250.0)
                {
                    qoeFreezeOver250Count++;
                }
                SyncRendererSharpness(liveBps);

                long nowTicks = Stopwatch.GetTimestamp();
                // Emergency-only guard for un-updated pre-v7.6.22 hosts whose GCC does not self-throttle;
                // never fire during normal 100-350ms cross-ISP sessions so we do not trigger periodic IDR resets.
                if (!autoBitrate && firstFramePresented && !reconfigurePending && !reconnecting && sc.IsConnected && liveBps > 4000)
                {
                    if (stats.RttMs >= 650.0)
                    {
                        runawayRttStrikes++;
                        double sinceGuardSec = lastRunawayGuardTicks == 0
                            ? 999.0
                            : ((nowTicks - lastRunawayGuardTicks) / (double)Stopwatch.Frequency);
                        if (runawayRttStrikes >= 24 && sinceGuardSec >= 15.0)
                        {
                            runawayRttStrikes = 0;
                            lastRunawayGuardTicks = nowTicks;
                            int safeCap = stats.MeasuredRecvKbps >= 2500
                                ? Math.Max(3000, Math.Min(liveBps - 2000, (int)(stats.MeasuredRecvKbps * 0.80)))
                                : Math.Max(3000, liveBps / 2);
                            if (safeCap < liveBps)
                            {
                                currentBitrateKbps = safeCap;
                                int reqId = ++latestReconfigureRequestId;
                                sc.SendReconfigure(
                                    activeMonitorIndex, currentWidth, currentHeight, currentFps, safeCap,
                                    false, preferHevc, preserveNativeResolution, reqId, preserveTierResolution);
                                ShowToastHint("检测到持续高延迟 (" + Math.Round(stats.RttMs, 0) + "ms)，已降速至 " + Math.Max(1, safeCap / 1000) + " Mbps 稳态流控");
                            }
                        }
                    }
                    else if (stats.RttMs > 0.1 && stats.RttMs < 240.0)
                    {
                        runawayRttStrikes = 0;
                    }
                }
                else
                {
                    runawayRttStrikes = 0;
                }

                if (firstFramePresented && !reconnecting && sc.IsConnected)
                {
                    string advisoryReason;
                    bool showAdvisory = weakNetEval.EvaluateSample(stats, nowTicks, out advisoryReason);
                    SyncWeakNetworkBanner(showAdvisory, advisoryReason);
                }
                else
                {
                    SyncWeakNetworkBanner(false, "");
                }
                if (!firstFramePresented)
                {
                    if (stats.HasPresentedFrame || stats.TotalPresentedFrames > 0)
                    {
                        lastPresentedFrameCount = stats.TotalPresentedFrames;
                        lastPresentedAdvanceTicks = nowTicks;
                        MarkFirstFramePresented(sessionGeneration);
                    }
                    else if (streamStartedUtcTicks > 0)
                    {
                        double waitSec = (nowTicks - streamStartedUtcTicks) / (double)Stopwatch.Frequency;
                        if (waitSec >= 4.0 && !stallIdrRequested)
                        {
                            stallIdrRequested = true;
                            sc.SendRequestKeyframe();
                            statusOverlay.UpdateDetail("通道已连通，正在向远端请求关键帧以尽快出画…");
                        }
                        else if (waitSec >= 15.0 && !reconnecting)
                        {
                            lastStalledEndpoint = Engines.FormatHostPort(host, targetPort);
                            BeginAutoReconnectAsync("控制通道已建立但等待首帧上屏超时");
                            return;
                        }
                    }
                }
                else
                {
                    if (WindowState == FormWindowState.Minimized)
                    {
                        wasMinimizedDuringStream = true;
                        lastPresentedAdvanceTicks = nowTicks;
                        stats.VideoStalled = false;
                    }
                    else if (wasMinimizedDuringStream)
                    {
                        wasMinimizedDuringStream = false;
                        lastPresentedAdvanceTicks = nowTicks;
                        stallIdrRequested = false;
                        secondStallIdrRequested = false;
                        stallTcpFallbackTriggered = false;
                        stallWarnShown = false;
                        stats.VideoStalled = false;
                        sc.SendRequestKeyframe();
                    }
                    else if (stats.TotalPresentedFrames > lastPresentedFrameCount)
                    {
                        lastPresentedFrameCount = stats.TotalPresentedFrames;
                        lastPresentedAdvanceTicks = nowTicks;
                        stallIdrRequested = false;
                        secondStallIdrRequested = false;
                        stallTcpFallbackTriggered = false;
                        stallWarnShown = false;
                        stats.VideoStalled = false;
                    }
                    else if (lastPresentedAdvanceTicks > 0 && !reconnecting)
                    {
                        double stalledSec = (nowTicks - lastPresentedAdvanceTicks) / (double)Stopwatch.Frequency;
                        if (stalledSec >= 4.0 && !stallIdrRequested)
                        {
                            stallIdrRequested = true;
                            sc.SendRequestKeyframe();
                        }
                        if (stalledSec >= 6.5)
                        {
                            stats.VideoStalled = true;
                            if (!stallWarnShown)
                            {
                                stallWarnShown = true;
                                ShowToastHint("检测到远端画面长时间未刷新，正在请求关键帧恢复…");
                            }
                        }
                        if (stalledSec >= 8.5 && !secondStallIdrRequested)
                        {
                            secondStallIdrRequested = true;
                            if (sc.IsUdpActive && sc.ForceFallbackToTcpForStall())
                            {
                                stallTcpFallbackTriggered = true;
                                ShowToastHint("UDP 画面持续停滞，已自动回退 TCP+TLS 并请求关键帧恢复…");
                            }
                            else
                            {
                                sc.SendRequestKeyframe();
                            }
                        }
                        double stallReconnectSec = stallTcpFallbackTriggered ? 16.0 : 12.5;
                        if (stalledSec >= stallReconnectSec && sc.IsConnected)
                        {
                            ConnectionTelemetry.RecordFlightEvent("stall_reconnect",
                                "stalled=" + Math.Round(stalledSec, 1).ToString(CultureInfo.InvariantCulture) + "s tcpFallback=" + (stallTcpFallbackTriggered ? "1" : "0"));
                            lastStalledEndpoint = Engines.FormatHostPort(host, targetPort);
                            BeginAutoReconnectAsync("控制链路在线但画面长时间未刷新");
                            return;
                        }
                    }
                }

                if (waitingNewFrameAfterReconfig)
                {
                    bool frameArrived = stats.TotalPresentedFrames > presentedFramesAtReconfigAck;
                    double waitedSec = (nowTicks - reconfigAckTicks) / (double)Stopwatch.Frequency;
                    if (frameArrived || waitedSec >= 0.45)
                    {
                        waitingNewFrameAfterReconfig = false;
                        string doneMsg = pendingReconfigConfirmedToast;
                        pendingReconfigConfirmedToast = "";
                        if (!string.IsNullOrEmpty(doneMsg)) ShowToastHint(doneMsg);
                    }
                }

                if (hudVisible && hudOverlay != null && !hudOverlay.IsDisposed)
                {
                    hudOverlay.UpdateStats(stats, currentModeTag);
                    if (firstFramePresented && !hudOverlay.Visible)
                    {
                        UpdateHudPosition();
                        hudOverlay.Show(this);
                    }
                }
                RefreshTopBarVisuals();
                if (IsAnyControlCenterOpen && (lastControlCenterStatsRefreshTicks == 0 || (nowTicks - lastControlCenterStatsRefreshTicks) >= Stopwatch.Frequency))
                {
                    lastControlCenterStatsRefreshTicks = nowTicks;
                    RefreshOpenControlCenter();
                }
            };
            statsTimer.Start();
        }

        private void MarkFirstFramePresented(int gen)
        {
            if (gen != sessionGeneration || IsDisposed || closingIntentionally || firstFramePresented) return;
            firstFramePresented = true;
            hasEverPresentedFrame = true;
            if (qoeFirstFrameMs <= 0.0)
            {
                qoeFirstFrameMs = (Stopwatch.GetTimestamp() - qoeSessionStartTicks) * 1000.0 / Stopwatch.Frequency;
                ConnectionTelemetry.RecordFlightEvent("first_frame",
                    "ms=" + qoeFirstFrameMs.ToString("F0", CultureInfo.InvariantCulture)
                    + " path=" + GetConnectionPath(streamClient)
                    + " " + currentWidth + "x" + currentHeight + "@" + currentFps);
            }
            lastStalledEndpoint = "";
            reconnecting = false;
            CancelReconnectLoop();
            lastPresentedAdvanceTicks = Stopwatch.GetTimestamp();
            weakNetEval.MarkStreamStarted(lastPresentedAdvanceTicks);
            stallIdrRequested = false;
            secondStallIdrRequested = false;
            stallTcpFallbackTriggered = false;
            wasMinimizedDuringStream = false;
            stallWarnShown = false;
            if (statsTimer != null) statsTimer.Interval = 500;
            statusOverlay.SetOverlayVisible(false);

            BoBoStreamClient sc = streamClient;
            string remotePlat = sc != null ? (sc.RemotePlatform ?? BoBoProtocol.PlatformWindows) : BoBoProtocol.PlatformWindows;
            string remoteCtrlMode = sc != null ? (sc.RemoteHostControlMode ?? BoBoProtocol.ControlModeFull) : BoBoProtocol.ControlModeFull;
            bool isViewOnlyRemote = string.Equals(remoteCtrlMode, BoBoProtocol.ControlModeViewOnly, StringComparison.OrdinalIgnoreCase);

            FocusChildViewport();
            SyncLocalLockKeysToRemote();
            if (hudVisible && hudOverlay != null && !hudOverlay.IsDisposed)
            {
                UpdateHudPosition();
                if (!hudOverlay.Visible) hudOverlay.Show(this);
            }
            if (StreamConnected != null)
            {
                try { StreamConnected(); } catch { }
            }
            if (PlayerProcessStarted != null)
            {
                try { PlayerProcessStarted(Process.GetCurrentProcess().Id); } catch { }
            }
            if (isViewOnlyRemote)
            {
                ShowToastHint("已进入仅查看协助模式（对方端仅支持屏幕共享，无法远程注入输入）");
            }
            else if (string.Equals(remotePlat, BoBoProtocol.PlatformAndroid, StringComparison.OrdinalIgnoreCase))
            {
                ShowToastHint("已连接 Android 手机被控端 · 可直接点击拖动画面或使用顶部手机导航栏");
            }
            else if (!freeMouseMode)
            {
                ShowToastHint("已进入锁鼠模式 · 随时轻按 Ctrl+Alt 释放鼠标并点浮窗 · Ctrl+Alt+Shift+Q 退出");
            }
            NotifyStatus("已通过 BoBo V6.2 全内置内核出画 " + hostDisplayName + "（" + currentModeTag + "）。");
        }

        private static bool IsRetriableReconnectError(string code, string message)
        {
            if (!string.IsNullOrEmpty(code))
            {
                if (string.Equals(code, "PEER_IDENTITY_CHANGED", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(code, "CERT_MISMATCH", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(code, "CERT_MISSING", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(code, "PAIR_REQUIRED", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(code, "REJECTED", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(code, "ALLOW_INCOMING_OFF", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(code, "HOST_DISABLED", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(code, "HOST_CLIENT_CLOSED", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(code, "HOST_USER_DISCONNECT", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(code, "AUTH_REVOKED", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(code, "AUTH_FAILED", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(code, "SESSION_SUPERSEDED", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(code, "HOST_SHUTDOWN", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(code, "HOST_DISCONNECTED", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(code, "SESSION_ENDED", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(code, "CORE_LOAD", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(code, "RENDER_INIT", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            if (!string.IsNullOrEmpty(message))
            {
                if (message.IndexOf("指纹", StringComparison.Ordinal) >= 0 ||
                    message.IndexOf("配对", StringComparison.Ordinal) >= 0 ||
                    message.IndexOf("设备身份", StringComparison.Ordinal) >= 0 ||
                    message.IndexOf("不允许被控", StringComparison.Ordinal) >= 0 ||
                    message.IndexOf("关闭了「允许", StringComparison.Ordinal) >= 0 ||
                    message.IndexOf("主动断开", StringComparison.Ordinal) >= 0 ||
                    message.IndexOf("授权已被", StringComparison.Ordinal) >= 0 ||
                    message.IndexOf("另一台主控", StringComparison.Ordinal) >= 0)
                {
                    return false;
                }
            }
            return true;
        }

        private sealed class ReconnectTarget
        {
            internal string Host = "";
            internal int Port = BoBoProtocol.DefaultTcpPort;
            internal bool IsCustomRelay;
            internal int RelayUdpPort;
            internal string StunHost = "";
            internal int StunPort;
            internal string V8RelayBaseUrl = "";
            internal string V8TargetDeviceCode = "";
        }

        private List<ReconnectTarget> BuildReconnectCandidates()
        {
            var list = new List<ReconnectTarget>();
            string curHost = (host ?? "").Trim();
            int curPort = (targetPort > 0 && targetPort <= 65535) ? targetPort : BoBoProtocol.DefaultTcpPort;
            if (!string.IsNullOrEmpty(curHost))
            {
                list.Add(new ReconnectTarget
                {
                    Host = curHost,
                    Port = curPort,
                    IsCustomRelay = isCustomRelayRoute,
                    RelayUdpPort = relayUdpPort,
                    StunHost = customStunHost ?? "",
                    StunPort = customStunPort,
                    V8RelayBaseUrl = v8RelayBaseUrl ?? "",
                    V8TargetDeviceCode = v8TargetDeviceCode ?? ""
                });
            }
            if (alternateEndpoints != null)
            {
                for (int i = 0; i < alternateEndpoints.Count; i++)
                {
                    string h;
                    int p;
                    string err;
                    if (!Engines.TryNormalizeHostAndPort(alternateEndpoints[i], BoBoProtocol.DefaultTcpPort, out h, out p, out err))
                        continue;
                    bool dup = false;
                    for (int k = 0; k < list.Count; k++)
                    {
                        if (string.Equals(list[k].Host, h, StringComparison.OrdinalIgnoreCase) && list[k].Port == p)
                        {
                            dup = true;
                            break;
                        }
                    }
                    if (!dup)
                    {
                        list.Add(new ReconnectTarget { Host = h, Port = p });
                    }
                }
            }

            // Multi-relay failover on disconnect: if current session used a V8 dynamic room or custom relay,
            // include all other configured relays so a crashed relay immediately fails over to healthy peers!
            if (isCustomRelayRoute || !string.IsNullOrEmpty(v8TargetDeviceCode))
            {
                try
                {
                    BoBoRelayStore store = BoBoRelayStore.Load();
                    if (store != null && store.Relays != null)
                    {
                        for (int i = 0; i < store.Relays.Count; i++)
                        {
                            BoBoCustomRelay r = store.Relays[i];
                            if (r == null || string.IsNullOrWhiteSpace(r.Host)) continue;
                            int rp = (r.Port > 0 && r.Port <= 65535) ? r.Port : BoBoProtocol.DefaultTcpPort;
                            bool dup = false;
                            for (int k = 0; k < list.Count; k++)
                            {
                                if (string.Equals(list[k].Host, r.Host, StringComparison.OrdinalIgnoreCase) && list[k].Port == rp)
                                {
                                    dup = true;
                                    break;
                                }
                            }
                            if (dup) continue;
                            string derivedV8 = !string.IsNullOrEmpty(v8TargetDeviceCode) ? BoBoSignalingClient.DeriveBaseUrl(r) : "";
                            list.Add(new ReconnectTarget
                            {
                                Host = r.Host.Trim(),
                                Port = rp,
                                IsCustomRelay = true,
                                RelayUdpPort = r.LastUdpPort,
                                StunHost = r.Host.Trim(),
                                StunPort = r.LastStunPort,
                                V8RelayBaseUrl = derivedV8,
                                V8TargetDeviceCode = !string.IsNullOrEmpty(derivedV8) ? v8TargetDeviceCode : ""
                            });
                        }
                    }
                }
                catch { }
            }

            if (!string.IsNullOrEmpty(lastStalledEndpoint) && list.Count > 1)
            {
                for (int i = 0; i < list.Count - 1; i++)
                {
                    string ep = Engines.FormatHostPort(list[i].Host, list[i].Port);
                    if (string.Equals(ep, lastStalledEndpoint, StringComparison.OrdinalIgnoreCase))
                    {
                        ReconnectTarget stalledCand = list[i];
                        list.RemoveAt(i);
                        list.Add(stalledCand);
                        break;
                    }
                }
            }
            return list;
        }

        internal static int ComputeReconnectFirstFrameWaitBudgetMs(int remainingTotalMs)
        {
            return Math.Min(10000, Math.Max(1500, remainingTotalMs));
        }

        internal static int ComputeReconnectCandidateConnectTimeoutMs(
            int remainingTotalMs,
            int candidateCount,
            bool isTailnetOrRelay)
        {
            int capMs = candidateCount <= 1 ? 12000 : (isTailnetOrRelay ? 9000 : 4000);
            return Math.Min(capMs, Math.Max(1500, remainingTotalMs));
        }

        private async Task<bool> WaitForFirstFramePresentedAsync(int expectedGen, int timeoutMs, CancellationToken ct)
        {
            long startTicks = Stopwatch.GetTimestamp();
            long streamReadyTicks = 0;
            bool idrNudged = false;
            bool secondIdrNudged = false;
            while (!IsDisposed && !closingIntentionally && expectedGen == sessionGeneration)
            {
                if (firstFramePresented) return true;
                BoBoCoreInterop.BoBoClientNativeHandle nc = nativeClient;
                BoBoStreamClient sc = streamClient;
                if (nc != null)
                {
                    NativeStreamStats st = nc.GetStats(sc != null ? sc.LatestRttMs : 0.0, currentBitrateKbps);
                    if (st.HasPresentedFrame || st.TotalPresentedFrames > 0)
                    {
                        MarkFirstFramePresented(expectedGen);
                        return true;
                    }
                }
                long nowTicks = Stopwatch.GetTimestamp();
                double elapsedMs = (nowTicks - startTicks) * 1000.0 / Stopwatch.Frequency;
                if (elapsedMs >= timeoutMs) return false;
                if (sc != null && !sc.IsConnected && elapsedMs >= 250.0) return false;
                if (remoteSessionConnected && streamReadyTicks == 0) streamReadyTicks = nowTicks;
                double readyElapsedMs = streamReadyTicks > 0
                    ? ((nowTicks - streamReadyTicks) * 1000.0 / Stopwatch.Frequency)
                    : 0.0;
                if (!idrNudged && streamReadyTicks > 0 && readyElapsedMs >= 1800.0 && sc != null && sc.IsConnected)
                {
                    idrNudged = true;
                    sc.SendRequestKeyframe();
                }
                else if (!secondIdrNudged && streamReadyTicks > 0 && readyElapsedMs >= 4500.0 && sc != null && sc.IsConnected)
                {
                    secondIdrNudged = true;
                    sc.SendRequestKeyframe();
                }
                if (ct.IsCancellationRequested) return firstFramePresented && expectedGen == sessionGeneration;
                try { await Task.Delay(120, ct); }
                catch (OperationCanceledException)
                {
                    return firstFramePresented && expectedGen == sessionGeneration;
                }
            }
            return false;
        }

        private void CancelReconnectLoop()
        {
            CancellationTokenSource old = reconnectCts;
            reconnectCts = null;
            reconnecting = false;
            if (old != null)
            {
                try { old.Cancel(); } catch { }
                try { old.Dispose(); } catch { }
            }
        }

        private void RetryReconnectFromOverlay()
        {
            if (IsDisposed || closingIntentionally) return;
            BeginAutoReconnectAsync("正在重新建立加密连接…", true);
        }

        private async void BeginAutoReconnectAsync(string reason, bool forceRestart = false)
        {
            if (IsDisposed || closingIntentionally) return;
            if (reconnecting && !forceRestart) return;
            CancelReconnectLoop();

            var cts = new CancellationTokenSource();
            reconnectCts = cts;
            reconnecting = true;
            const double TotalReconnectTimeoutMs = 45000.0;
            long reconnectStartTicks = Stopwatch.GetTimestamp();
            try
            {
                int[] backoffsMs = new[] { 1000, 2000, 3000, 5000, 5000, 8000, 10000, 12000 };
                List<ReconnectTarget> candidates = BuildReconnectCandidates();
                var conflictSkippedEndpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string lastErr = string.IsNullOrEmpty(reason) ? "网络波动导致连接中断" : reason;

                for (int round = 0; round < backoffsMs.Length; round++)
                {
                    if (IsDisposed || closingIntentionally || cts.IsCancellationRequested) return;
                    double totalElapsedMs = (Stopwatch.GetTimestamp() - reconnectStartTicks) * 1000.0 / Stopwatch.Frequency;
                    if (totalElapsedMs >= TotalReconnectTimeoutMs) break;

                    if (round > 0)
                    {
                        int remainBudgetMs = Math.Max(0, (int)(TotalReconnectTimeoutMs - totalElapsedMs));
                        int delayMs = Math.Min(backoffsMs[round], remainBudgetMs);
                        if (delayMs > 0)
                        {
                            ShowStatusOverlay("网络波动，等待自动重连",
                                lastErr + "\r\n将在 " + Math.Max(1, delayMs / 1000) + " 秒后进行第 " + (round + 1) + "/" + backoffsMs.Length + " 次重连（已保留画质与输入设置）…",
                                false);
                            try { await Task.Delay(delayMs, cts.Token); }
                            catch (OperationCanceledException) { return; }
                            if (IsDisposed || closingIntentionally || cts.IsCancellationRequested) return;
                        }
                    }

                    int validCandidatesThisRound = 0;
                    for (int ci = 0; ci < candidates.Count; ci++)
                    {
                        if (IsDisposed || closingIntentionally || cts.IsCancellationRequested) return;
                        double candElapsedMs = (Stopwatch.GetTimestamp() - reconnectStartTicks) * 1000.0 / Stopwatch.Frequency;
                        if (candElapsedMs >= TotalReconnectTimeoutMs)
                        {
                            lastErr = "自动重连已超过 45 秒总时限，请检查网络后手动重试（" + lastErr + "）。";
                            break;
                        }

                        ReconnectTarget cand = candidates[ci];
                        string epKey = Engines.FormatHostPort(cand.Host, cand.Port);
                        if (conflictSkippedEndpoints.Contains(epKey)) continue;
                        validCandidatesThisRound++;

                        bool switchedRelay = !string.Equals(host, cand.Host, StringComparison.OrdinalIgnoreCase) || targetPort != cand.Port;
                        host = cand.Host;
                        targetPort = cand.Port;
                        isCustomRelayRoute = cand.IsCustomRelay;
                        relayUdpPort = cand.RelayUdpPort;
                        customStunHost = cand.StunHost;
                        customStunPort = cand.StunPort;
                        v8RelayBaseUrl = cand.V8RelayBaseUrl;
                        v8TargetDeviceCode = cand.V8TargetDeviceCode;
                        ShowStatusOverlay("正在自动重连 " + hostDisplayName,
                            "尝试通道 " + epKey + (!string.IsNullOrEmpty(v8RelayBaseUrl) ? " [V8 备用中转]" : "") + "（第 " + (round + 1) + "/" + backoffsMs.Length + " 轮 · 已锁定原设备身份）…",
                            false);

                        int remTotalMs = Math.Max(1500, (int)Math.Ceiling(TotalReconnectTimeoutMs - candElapsedMs));
                        bool candIsTailnetOrRelay = cand.IsCustomRelay
                            || !string.IsNullOrEmpty(cand.V8RelayBaseUrl)
                            || Tailscale.IsTailnetAddress(cand.Host);
                        int candConnectTimeoutMs = ComputeReconnectCandidateConnectTimeoutMs(remTotalMs, candidates.Count, candIsTailnetOrRelay);
                        Tuple<bool, string, string> res = await StartOrRestartStreamInternalAsync(true, candConnectTimeoutMs);
                        if (IsDisposed || closingIntentionally || cts.IsCancellationRequested) return;
                        if (res.Item1)
                        {
                            int waitBudgetMs = ComputeReconnectFirstFrameWaitBudgetMs(
                                (int)(TotalReconnectTimeoutMs - ((Stopwatch.GetTimestamp() - reconnectStartTicks) * 1000.0 / Stopwatch.Frequency)));
                            ShowStatusOverlay("正在验证画面恢复 " + hostDisplayName,
                                "通道 " + epKey + " 控制已连通，等待真实桌面首帧上屏…",
                                false);
                            bool frameShown = await WaitForFirstFramePresentedAsync(sessionGeneration, waitBudgetMs, cts.Token);
                            if (frameShown)
                            {
                                if (switchedRelay && isCustomRelayRoute)
                                {
                                    qoeRelaySwitchCount++;
                                    ConnectionTelemetry.RecordFlightEvent("reconnect_relay_failover", "recovered on " + epKey);
                                }
                                if (reconnectCts == cts)
                                {
                                    reconnecting = false;
                                    reconnectCts = null;
                                    try { cts.Dispose(); } catch { }
                                }
                                return;
                            }
                            if (IsDisposed || closingIntentionally || cts.IsCancellationRequested) return;
                            BoBoStreamClient curSc = streamClient;
                            if (curSc != null && !curSc.LastDisconnectAllowsAutoReconnect)
                            {
                                CancelReconnectLoop();
                                NotifyStatus("对方已主动结束远控会话，已停止自动重连。");
                                DisconnectAndClose(false);
                                return;
                            }
                            lastErr = "通道 " + epKey + " 控制已连通但首帧上屏超时";
                            StopCurrentPlayerAndCancelCts(true, false, restoreHostAudioOnDisconnect, true);
                            continue;
                        }

                        if (!string.IsNullOrEmpty(res.Item3)) lastErr = res.Item3;
                        if (string.Equals(res.Item2, "PAIR_REQUIRED", StringComparison.Ordinal))
                        {
                            NotifyStatus("目标主机需要重新配对授权，已退出自动重连。");
                            if (PairRequired != null)
                            {
                                try { PairRequired(host); } catch { }
                            }
                            DisconnectAndClose(false);
                            return;
                        }
                        if (string.Equals(res.Item2, "PEER_IDENTITY_CHANGED", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(res.Item2, "CERT_MISMATCH", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(res.Item2, "CERT_MISSING", StringComparison.OrdinalIgnoreCase))
                        {
                            conflictSkippedEndpoints.Add(epKey);
                            continue;
                        }
                        if (!IsRetriableReconnectError(res.Item2, res.Item3))
                        {
                            ShowFatalError(lastErr, false);
                            return;
                        }
                    }

                    if (validCandidatesThisRound == 0 ||
                        ((Stopwatch.GetTimestamp() - reconnectStartTicks) * 1000.0 / Stopwatch.Frequency) >= TotalReconnectTimeoutMs)
                    {
                        break;
                    }
                }

                if (!IsDisposed && !closingIntentionally && !cts.IsCancellationRequested)
                {
                    StopCurrentPlayerAndCancelCts(true, false, restoreHostAudioOnDisconnect, true);
                    ShowFatalError("已保留当前会话窗口与画质设定，并尝试多轮自动重连，仍未能恢复真实画面：\r\n" + lastErr, true);
                }
            }
            finally
            {
                if (reconnectCts == cts)
                {
                    reconnectCts = null;
                    reconnecting = false;
                    try { cts.Dispose(); } catch { }
                }
            }
        }

        private void HandleNativeHotkey(int hotkeyCode, int gen)
        {
            if (gen != sessionGeneration || IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    if (gen != sessionGeneration || IsDisposed) return;
                    switch (hotkeyCode)
                    {
                        case 1: // ReleaseMouse (Ctrl+Alt solo tap)
                            freeMouseMode = true;
                            mouseMode = ControlMouseMode.Free;
                            Engines.ReleaseCursorClip();
                            BoBoStreamClient scRel = streamClient;
                            if (scRel != null && scRel.IsConnected) scRel.SendSetCursorMode(false);
                            RefreshTopBarVisuals();
                            if (MouseModeChanged != null) { try { MouseModeChanged(true); } catch { } }
                            RaiseToolbarHotkey();
                            ShowToastHint("已释放鼠标 · 现在可直接点击悬浮球、控制中心或本机窗口");
                            break;
                        case 2: // Toolbar (Ctrl+Alt+Shift+B)
                        case 8: // EdgeTop
                            RaiseToolbarHotkey();
                            break;
                        case 3: // ToggleFullscreen (Ctrl+Alt+F)
                            HandleToggleFullscreenRequest();
                            break;
                        case 4: // ToggleFloatBall (Ctrl+Alt+G)
                            ToggleHideFloatBallInFullscreen();
                            break;
                        case 5: // ToggleMini (Ctrl+Alt+U)
                            ToggleMiniWindowMode();
                            break;
                        case 6: // NextDisplay (Ctrl+Alt+Right)
                            SwitchNextRemoteDisplay();
                            break;
                        case 7: // Disconnect (Ctrl+Alt+Shift+Q)
                            DisconnectAndClose(true);
                            break;
                        case 9: // Win+L -> Remote LockWorkstation RPC
                            {
                                BoBoStreamClient scLock = streamClient;
                                if (scLock != null && scLock.IsConnected)
                                {
                                    scLock.SendLockWorkstation();
                                    ShowToastHint("已向被控端发送锁屏指令 (Win+L)");
                                }
                            }
                            break;
                        case 10: // Ctrl+Alt+Shift+S -> Toggle HUD
                            if (ToggleHudRequested != null) ToggleHudRequested();
                            else SetHudVisible(!hudVisible);
                            break;
                        case 11: // Ctrl+Alt+End -> Remote Ctrl+Alt+Del (SAS)
                            SendRemoteKeys(new[] { 0x11, 0x12, 0x2E });
                            ShowToastHint("已向被控端发送安全注意序列 (Ctrl+Alt+Del)");
                            break;
                        case 12: // First valid desktop frame presented on swapchain
                            MarkFirstFramePresented(gen);
                            break;
                        case 13: // Renderer / decoder recovered after device reset
                            {
                                BoBoStreamClient scIdr = streamClient;
                                if (scIdr != null && scIdr.IsConnected) scIdr.SendRequestKeyframe();
                            }
                            break;
                        case 14: // Ctrl+Alt+S -> Instant lossless remote screenshot
                            CaptureScreenshotToPictures();
                            break;
                        case 15: // Ctrl+Alt+Shift+R -> Cycle live RCAS sharpness preset
                            CycleSharpnessPreset();
                            break;
                    }
                }));
            }
            catch { }
        }

        private void CleanupSessionResources(bool cancelRemoteHost, bool lockOnDisconnect = false, bool restoreHostAudio = true)
        {
            Engines.ReleaseCursorClip();
            StopCurrentPlayerAndCancelCts(cancelRemoteHost, lockOnDisconnect, restoreHostAudio);
        }

        private void StopCurrentPlayerAndCancelCts(bool cancelRemoteHost, bool lockOnDisconnect = false, bool restoreHostAudio = true, bool reconnecting = false)
        {
            StopReconfigureAckWait();
            privacyPending = false;
            muteHostPending = false;
            clipboardSyncPending = false;
            disconnectPolicyPending = false;
            displayScalePending = false;
            pendingPolicyAckToast = false;
            privacyAckTimer.Stop();
            muteHostAckTimer.Stop();
            clipboardSyncAckTimer.Stop();
            disconnectPolicyAckTimer.Stop();
            displayScaleAckTimer.Stop();
            superDisplayResizeTimer.Stop();
            if (statsTimer != null)
            {
                try { statsTimer.Stop(); statsTimer.Dispose(); } catch { }
                statsTimer = null;
            }
            weakNetEval.Reset();
            SyncWeakNetworkBanner(false, "");

            BoBoStreamClient scToClose;
            BoBoCoreInterop.BoBoClientNativeHandle ncToClose;
            lock (procGate)
            {
                scToClose = streamClient;
                ncToClose = nativeClient;
                streamClient = null;
                nativeClient = null;
            }

            // Send DISCONNECT (carrying lock/audio/reconnecting policy with BypassCancellation) BEFORE canceling launchCts
            if (scToClose != null)
            {
                try { scToClose.Disconnect(lockOnDisconnect, restoreHostAudio, reconnecting); } catch { }
            }

            CancellationTokenSource oldCts = launchCts;
            launchCts = null;
            if (oldCts != null)
            {
                try { oldCts.Cancel(); } catch { }
                try { oldCts.Dispose(); } catch { }
            }

            if (ncToClose != null)
            {
                try { ncToClose.Dispose(); } catch { }
            }
        }

        protected override void CreateHandle()
        {
            IntPtr oldCtx = IntPtr.Zero;
            try
            {
                oldCtx = SetThreadDpiAwarenessContext(new IntPtr(-4));
                if (oldCtx == IntPtr.Zero) oldCtx = SetThreadDpiAwarenessContext(new IntPtr(-3));
            }
            catch (EntryPointNotFoundException) { }
            try
            {
                base.CreateHandle();
            }
            finally
            {
                if (oldCtx != IntPtr.Zero)
                {
                    try { SetThreadDpiAwarenessContext(oldCtx); } catch { }
                }
            }
        }

        private bool UseUnifiedWindowChrome
        {
            get { return (windowedMode || miniWindowMode) && FormBorderStyle == FormBorderStyle.Sizable; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DwmMargins { public int Left, Right, Top, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct NcCalcSizeParams
        {
            public NativeRect Rgrc0;
            public NativeRect Rgrc1;
            public NativeRect Rgrc2;
            public IntPtr Lppos;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref DwmMargins margins);
        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);
        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hWnd);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private void SyncUnifiedWindowChrome()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                bool unified = UseUnifiedWindowChrome;
                int cornerPref = unified ? 2 : 1; // DWMWCP_ROUND in windowed, DWMWCP_DONOTROUND in fullscreen
                DwmSetWindowAttribute(Handle, 33, ref cornerPref, sizeof(int));
                var m = new DwmMargins { Left = 0, Right = 0, Top = unified ? 1 : 0, Bottom = 0 };
                DwmExtendFrameIntoClientArea(Handle, ref m);
                const uint SwpFrameChanged = 0x0020;
                const uint SwpNoMove = 0x0002;
                const uint SwpNoSize = 0x0001;
                const uint SwpNoZOrder = 0x0004;
                const uint SwpNoActivate = 0x0010;
                SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, SwpFrameChanged | SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate);
            }
            catch { }
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (topBarWinMaxBtn != null && !topBarWinMaxBtn.IsDisposed)
            {
                bool maxed = WindowState == FormWindowState.Maximized;
                Theme.ChangeGlyph(topBarWinMaxBtn, maxed ? Theme.Glyph.Restore : Theme.Glyph.Maximize);
                topBarWinMaxBtn.AccessibleName = maxed ? "还原窗口" : "最大化窗口";
            }
        }

        private void ApplyWindowStyle(bool windowed, bool initial)
        {
            Rectangle monBounds, wa;
            GetPhysicalMonitorBounds(out monBounds, out wa);

            if (windowed)
            {
                FormBorderStyle = FormBorderStyle.Sizable;
                TopMost = false;
                if (hasSavedWindowedBounds && savedWindowedBounds.Width >= 640 && savedWindowedBounds.Height >= 400)
                {
                    Bounds = savedWindowedBounds;
                }
                else
                {
                    int w = Math.Max(960, (int)(wa.Width * 0.86));
                    int h = Math.Max(580, (int)(wa.Height * 0.86));
                    Bounds = new Rectangle(wa.Left + (wa.Width - w) / 2, wa.Top + (wa.Height - h) / 2, w, h);
                }
            }
            else
            {
                if (!initial && FormBorderStyle == FormBorderStyle.Sizable && WindowState == FormWindowState.Normal)
                {
                    savedWindowedBounds = Bounds;
                    hasSavedWindowedBounds = true;
                }
                WindowState = FormWindowState.Normal;
                FormBorderStyle = FormBorderStyle.None;
                TopMost = false;
                Bounds = monBounds;
            }
            SyncUnifiedWindowChrome();
        }

        private void SyncChildViewportSize()
        {
            if (inResizeViewport || IsDisposed || videoHost == null) return;
            inResizeViewport = true;
            try
            {
                int w = Math.Max(16, videoHost.ClientSize.Width);
                int h = Math.Max(16, videoHost.ClientSize.Height);
                BoBoCoreInterop.BoBoClientNativeHandle nc = nativeClient;
                if (nc != null) nc.Resize(w, h);
                QueueViewportUpdate();
            }
            finally
            {
                inResizeViewport = false;
            }
        }

        private void QueueViewportUpdate()
        {
            if (!remoteSessionConnected || !superDisplayMode || streamClient == null || !streamClient.SupportsSuperDisplayViewport)
                return;
            superDisplayResizeTimer.Stop();
            superDisplayResizeTimer.Start();
        }

        private void SendViewportIfChanged(bool force = false)
        {
            BoBoStreamClient client = streamClient;
            if (!remoteSessionConnected || client == null || !client.IsConnected || !client.SupportsSuperDisplayViewport)
                return;
            // 跟随主控端开启超级屏时统一以主控物理显示器分辨率为目标（窗口化与全屏一致、拖拽窗口不抖动）
            Size viewport = superDisplayMode
                ? (resolutionMode == ControlResolutionMode.Custom
                    ? new Size(currentWidth, currentHeight)
                    : GetLocalMonitorResolution())
                : GetPhysicalVideoViewport();
            bool fullscreen = superDisplayMode || (!windowedMode && !miniWindowMode);
            bool enable = superDisplayMode && CanAdaptViewport(viewport);
            if (superDisplayMode && !enable && (fullscreen || !lastRequestedFullscreen)) return;
            if (!force && lastSuperDisplayRequestEnabled == enable &&
                (!enable || (viewport == lastRequestedViewport && fullscreen == lastRequestedFullscreen &&
                             lastRequestedPreserveNative == preserveNativeResolution &&
                             lastRequestedPreserveTier == preserveTierResolution))) return;
            lastSuperDisplayRequestEnabled = enable;
            lastRequestedViewport = viewport;
            lastRequestedFullscreen = fullscreen;
            lastRequestedPreserveNative = preserveNativeResolution;
            lastRequestedPreserveTier = preserveTierResolution;
            client.SendSetSuperDisplay(enable, viewport.Width, viewport.Height, fullscreen, ++displayRequestId, preserveNativeResolution, preserveTierResolution);
        }

        private static bool CanAdaptViewport(Size viewport)
        {
            return viewport.Width >= 320 && viewport.Width <= 16384 && viewport.Height >= 240 && viewport.Height <= 16384;
        }

        private Size GetPhysicalVideoViewport()
        {
            if (!videoHost.IsHandleCreated || WindowState == FormWindowState.Minimized) return Size.Empty;
            // Ask for physical screen coordinates even if the app is system-DPI aware and the window is on a secondary monitor.
            IntPtr oldContext = IntPtr.Zero;
            try { oldContext = SetThreadDpiAwarenessContext(new IntPtr(-3)); }
            catch (EntryPointNotFoundException) { }
            try
            {
                NativeRect rect;
                if (oldContext != IntPtr.Zero && GetWindowRect(videoHost.Handle, out rect))
                    return new Size(rect.Right - rect.Left, rect.Bottom - rect.Top);
                return videoHost.ClientSize;
            }
            finally
            {
                if (oldContext != IntPtr.Zero) SetThreadDpiAwarenessContext(oldContext);
            }
        }

        private void GetPhysicalMonitorBounds(out Rectangle monitorBounds, out Rectangle workArea)
        {
            IntPtr oldContext = IntPtr.Zero;
            try
            {
                oldContext = SetThreadDpiAwarenessContext(new IntPtr(-4));
                if (oldContext == IntPtr.Zero) oldContext = SetThreadDpiAwarenessContext(new IntPtr(-3));
            }
            catch (EntryPointNotFoundException) { }
            try
            {
                IntPtr hMon = IntPtr.Zero;
                if (IsHandleCreated)
                {
                    hMon = MonitorFromWindow(Handle, 2u);
                }
                else
                {
                    var pt = new NativePoint();
                    GetPhysicalCursorPos(out pt);
                    hMon = MonitorFromPoint(pt, 2u);
                }
                if (hMon != IntPtr.Zero)
                {
                    var mi = new NativeMonitorInfo { cbSize = Marshal.SizeOf(typeof(NativeMonitorInfo)) };
                    if (GetMonitorInfoW(hMon, ref mi))
                    {
                        monitorBounds = Rectangle.FromLTRB(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom);
                        workArea = Rectangle.FromLTRB(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom);
                        return;
                    }
                }
            }
            catch { }
            finally
            {
                if (oldContext != IntPtr.Zero)
                {
                    try { SetThreadDpiAwarenessContext(oldContext); } catch { }
                }
            }
            Screen scr = (IsHandleCreated ? Screen.FromControl(this) : Screen.FromPoint(Cursor.Position)) ?? Screen.PrimaryScreen;
            monitorBounds = scr != null ? scr.Bounds : new Rectangle(0, 0, 1920, 1080);
            workArea = scr != null ? scr.WorkingArea : monitorBounds;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            internal int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            internal int X, Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeMonitorInfo
        {
            internal int cbSize;
            internal NativeRect rcMonitor;
            internal NativeRect rcWork;
            internal uint dwFlags;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NativeDevMode
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettingsW(string lpszDeviceName, int iModeNum, ref NativeDevMode lpDevMode);

        private void RefreshLocalDisplayHz()
        {
            try
            {
                Screen scr = Screen.FromControl(this);
                string dev = scr != null ? scr.DeviceName : null;
                var dm = new NativeDevMode();
                dm.dmSize = (short)Marshal.SizeOf(typeof(NativeDevMode));
                if (EnumDisplaySettingsW(dev, -1, ref dm) && dm.dmDisplayFrequency >= 24 && dm.dmDisplayFrequency <= 500)
                {
                    localDisplayHz = dm.dmDisplayFrequency;
                    return;
                }
            }
            catch { }
            if (localDisplayHz < 24) localDisplayHz = 60;
        }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(NativePoint pt, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref NativeMonitorInfo lpmi);

        [DllImport("user32.dll")]
        private static extern bool GetPhysicalCursorPos(out NativePoint pt);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool AddClipboardFormatListener(IntPtr hwnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint DragQueryFileW(IntPtr hDrop, uint iFile, StringBuilder lpszFile, uint cch);

        [DllImport("shell32.dll")]
        private static extern void DragFinish(IntPtr hDrop);

        private void NotifyPostDragBoundsChanged()
        {
            if (IsDisposed) return;
            if (hudVisible && hudOverlay != null && hudOverlay.Visible)
                UpdateHudPosition();
            if (!IsHandleCreated) return;
            Screen scr = Screen.FromControl(this);
            Rectangle sb = scr != null ? scr.Bounds : Rectangle.Empty;
            if (sb != Rectangle.Empty && sb != lastMoveScreenBounds)
            {
                lastMoveScreenBounds = sb;
                if (BoundsMoved != null) { try { BoundsMoved(); } catch { } }
            }
        }

        private void RestoreFromMaximizedAndBeginDrag(Point cur)
        {
            double ratioX = Width > 0 ? Math.Max(0.15, Math.Min(0.85, (double)(cur.X - Left) / Width)) : 0.5;
            WindowState = FormWindowState.Normal;
            int nx = cur.X - (int)Math.Round(Width * ratioX);
            int ny = Math.Max(Screen.FromPoint(cur).WorkingArea.Top, cur.Y - 20);
            Location = new Point(nx, ny);
            ReleaseCapture();
            if (windowDragger != null) windowDragger.BeginDrag(cur);
        }

        private void AttachTopBarDrag(Control ctl)
        {
            if (ctl == null) return;
            ctl.MouseDown += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                if (e.Clicks == 2 && windowedMode && !miniWindowMode)
                {
                    WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
                    return;
                }
                if (!windowedMode && !miniWindowMode) return;
                try
                {
                    Point cur = Control.MousePosition;
                    if (WindowState == FormWindowState.Maximized && windowedMode && !miniWindowMode)
                    {
                        RestoreFromMaximizedAndBeginDrag(cur);
                        return;
                    }
                    ReleaseCapture();
                    windowDragger.BeginDrag(cur);
                }
                catch { }
            };
        }

        private void FocusChildViewport()
        {
            if (inFocusViewport || IsDisposed) return;
            inFocusViewport = true;
            try
            {
                BoBoCoreInterop.BoBoClientNativeHandle nc = nativeClient;
                if (nc != null) nc.Focus();
            }
            finally
            {
                inFocusViewport = false;
            }
        }

        private void SyncLocalLockKeysToRemote()
        {
            if (!remoteSessionConnected || closingIntentionally || mouseMode == ControlMouseMode.ViewOnly) return;
            BoBoStreamClient sc = streamClient;
            if (sc == null || !sc.IsConnected) return;
            int mask = 0;
            try
            {
                if (Control.IsKeyLocked(Keys.CapsLock)) mask |= 1;
                if (Control.IsKeyLocked(Keys.NumLock)) mask |= 2;
                if (Control.IsKeyLocked(Keys.Scroll)) mask |= 4;
            }
            catch { return; }
            sc.SendSyncLockKeys(mask);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys code = keyData & Keys.KeyCode;
            bool ctrl = (keyData & Keys.Control) != 0;
            bool alt = (keyData & Keys.Alt) != 0;
            bool shift = (keyData & Keys.Shift) != 0;

            bool isLocalHotkey =
                (ctrl && alt && shift && (code == Keys.Q || code == Keys.B || code == Keys.S || code == Keys.Z || code == Keys.R)) ||
                (ctrl && alt && !shift && (code == Keys.F || code == Keys.U || code == Keys.G || code == Keys.M || code == Keys.Right || code == Keys.S || code == Keys.X));

            if (ctrl && alt && !shift && code == Keys.X && fileTransferCard != null && !fileTransferCard.IsDisposed && fileTransferCard.Visible)
            {
                if (sessionFileTransferBusy) CancelActiveFileTransfer();
                else fileTransferCard.DismissByKeyboard();
                return true;
            }
            if (fileTransferCard != null && !fileTransferCard.IsDisposed && fileTransferCard.Visible && fileTransferCard.HasKeyboardFocus)
            {
                if (fileTransferCard.HandleKeyDown(code, shift)) return true;
            }

            if (!isLocalHotkey && remoteSessionConnected && !closingIntentionally &&
                mouseMode != ControlMouseMode.ViewOnly && !IsAnyControlCenterOpen)
            {
                BoBoStreamClient sc = streamClient;
                if (sc != null && sc.IsConnected)
                {
                    FocusChildViewport();
                    int vk = (int)code;
                    long lp = msg.LParam.ToInt64();
                    uint scancode = (uint)((lp >> 16) & 0xFFL);
                    bool isExt = (lp & (1L << 24)) != 0;
                    if (vk == (int)Keys.ProcessKey)
                    {
                        uint mapped = MapVirtualKey(scancode, 3u);
                        if (mapped == 0u || mapped == (uint)Keys.ProcessKey) return true;
                        vk = (int)mapped;
                    }
                    if (vk == 0x10)
                    {
                        uint mappedShift = MapVirtualKey(scancode, 3u);
                        vk = (mappedShift == 0xA1u) ? 0xA1 : 0xA0;
                    }
                    else if (vk == 0x11)
                    {
                        vk = isExt ? 0xA3 : 0xA2;
                    }
                    else if (vk == 0x12)
                    {
                        vk = isExt ? 0xA5 : 0xA4;
                    }
                    byte flags = (byte)(1 | ((isExt || BoBoStreamClient.IsExtendedVirtualKey(vk)) ? 2 : 0));
                    sc.SendInputPacket(new BoBoInputPacket { Kind = 5, Flags = flags, A = (short)vk, B = 0 });
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { clipboardListenerRegistered = AddClipboardFormatListener(Handle); } catch { }
            SyncUnifiedWindowChrome();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (clipboardListenerRegistered)
            {
                clipboardListenerRegistered = false;
                try { RemoveClipboardFormatListener(Handle); } catch { }
            }
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            const int WmNcCalcSize = 0x0083;
            const int WmNcHitTest = 0x0084;
            const int WmNcLButtonDown = 0x00A1;
            const int WmNcLButtonDblClk = 0x00A3;
            const int WmDpiChanged = 0x02E0;
            const int WmDropFiles = 0x0233;
            const int WmClipboardUpdate = 0x031D;
            const int WmMouseMoveMsg = 0x0200;
            const int WmLButtonUpMsg = 0x0202;
            const int WmCaptureChangedMsg = 0x0215;
            const int HtClient = 1;
            const int HtCaption = 2;
            const int HtTop = 12;
            const int HtTopLeft = 13;
            const int HtTopRight = 14;

            // Merge native OS caption bar into single unified nativeTopBar while preserving native Win11 shadows, rounded corners & side/bottom resize!
            if (m.Msg == WmNcCalcSize && m.WParam != IntPtr.Zero && UseUnifiedWindowChrome)
            {
                try
                {
                    var ncp = (NcCalcSizeParams)Marshal.PtrToStructure(m.LParam, typeof(NcCalcSizeParams));
                    int pad = GetSystemMetrics(92); // SM_CXPADDEDBORDER
                    int frameX = GetSystemMetrics(32) + pad; // SM_CXSIZEFRAME
                    int frameY = GetSystemMetrics(33) + pad; // SM_CYSIZEFRAME
                    ncp.Rgrc0.Left += frameX;
                    ncp.Rgrc0.Right -= frameX;
                    ncp.Rgrc0.Bottom -= frameY;
                    if (IsZoomed(Handle))
                        ncp.Rgrc0.Top += frameY;
                    Marshal.StructureToPtr(ncp, m.LParam, false);
                    m.Result = IntPtr.Zero;
                    return;
                }
                catch { }
            }
            if (m.Msg == WmNcHitTest && UseUnifiedWindowChrome && WindowState == FormWindowState.Normal)
            {
                base.WndProc(ref m);
                if (m.Result.ToInt32() == HtClient)
                {
                    Point screenPt = new Point((short)((long)m.LParam & 0xFFFF), (short)(((long)m.LParam >> 16) & 0xFFFF));
                    Point pt = PointToClient(screenPt);
                    int topGrip = Math.Max(4, (int)Math.Round(5f * Theme.GetDpiScale(this)));
                    if (pt.Y >= 0 && pt.Y < topGrip)
                    {
                        int corner = topGrip * 2;
                        if (pt.X < corner) m.Result = new IntPtr(HtTopLeft);
                        else if (pt.X >= ClientSize.Width - corner) m.Result = new IntPtr(HtTopRight);
                        else m.Result = new IntPtr(HtTop);
                    }
                }
                return;
            }

            if (m.Msg == WmClipboardUpdate)
            {
                TryAutoForwardLocalClipboardToRemote();
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WmDropFiles && m.WParam != IntPtr.Zero)
            {
                IntPtr hDrop = m.WParam;
                var dropped = new List<string>();
                try
                {
                    uint count = DragQueryFileW(hDrop, 0xFFFFFFFFu, null, 0);
                    for (uint i = 0; i < count && i < 256; i++)
                    {
                        uint len = DragQueryFileW(hDrop, i, null, 0);
                        if (len == 0 || len > 32767) continue;
                        var sb = new StringBuilder((int)len + 2);
                        if (DragQueryFileW(hDrop, i, sb, (uint)sb.Capacity) > 0)
                            dropped.Add(sb.ToString());
                    }
                }
                catch { }
                finally
                {
                    try { DragFinish(hDrop); } catch { }
                }
                HandleDroppedFilePaths(dropped.ToArray());
                m.Result = IntPtr.Zero;
                return;
            }

            if (m.Msg == WmDpiChanged)
            {
                int newDpiRaw = (int)(m.WParam.ToInt64() & 0xFFFF);
                float nextDpi = newDpiRaw >= 96 && newDpiRaw <= 480 ? (newDpiRaw / 96f) : Theme.GetDpiScale(this);
                if (windowedMode && !miniWindowMode && m.LParam != IntPtr.Zero)
                {
                    NativeRect suggested = (NativeRect)Marshal.PtrToStructure(m.LParam, typeof(NativeRect));
                    if (suggested.Right - suggested.Left >= 320 && suggested.Bottom - suggested.Top >= 240)
                    {
                        Bounds = Rectangle.FromLTRB(suggested.Left, suggested.Top, suggested.Right, suggested.Bottom);
                    }
                }
                if (nativeTopBar != null && !nativeTopBar.IsDisposed)
                    nativeTopBar.Height = Math.Max(36, (int)Math.Round(38f * nextDpi));
                if (topBarTelemetryPill != null && !topBarTelemetryPill.IsDisposed)
                    topBarTelemetryPill.UpdateDpiScale(nextDpi);
                CenterStatusOverlay();
                RefreshTopBarVisuals();
                UpdateHudPosition();
                SyncChildViewportSize();
                m.Result = IntPtr.Zero;
                return;
            }

            if (windowDragger != null && windowDragger.HandleWndProc(ref m))
            {
                return;
            }
            if (pendingMaxCaptionDrag)
            {
                if (m.Msg == WmMouseMoveMsg)
                {
                    if ((Control.MouseButtons & MouseButtons.Left) == 0)
                    {
                        pendingMaxCaptionDrag = false;
                        if (Capture) Capture = false;
                    }
                    else
                    {
                        Point cur = Control.MousePosition;
                        if (Math.Abs(cur.X - maxCaptionDragStart.X) >= 5 || Math.Abs(cur.Y - maxCaptionDragStart.Y) >= 5)
                        {
                            pendingMaxCaptionDrag = false;
                            if (Capture) Capture = false;
                            RestoreFromMaximizedAndBeginDrag(cur);
                        }
                    }
                    m.Result = IntPtr.Zero;
                    return;
                }
                if (m.Msg == WmLButtonUpMsg || m.Msg == WmCaptureChangedMsg)
                {
                    pendingMaxCaptionDrag = false;
                    if (Capture) Capture = false;
                    m.Result = IntPtr.Zero;
                    return;
                }
            }
            if (m.Msg == WmNcLButtonDblClk && m.WParam.ToInt32() == HtCaption && windowedMode && !miniWindowMode)
            {
                WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WmNcLButtonDown && m.WParam.ToInt32() == HtCaption && (windowedMode || miniWindowMode))
            {
                Point screenPt = new Point((short)((long)m.LParam & 0xFFFF), (short)(((long)m.LParam >> 16) & 0xFFFF));
                if (WindowState == FormWindowState.Maximized && windowedMode && !miniWindowMode)
                {
                    pendingMaxCaptionDrag = true;
                    maxCaptionDragStart = screenPt;
                    Capture = true;
                }
                else if (windowDragger != null)
                {
                    windowDragger.BeginDrag(screenPt);
                }
                m.Result = IntPtr.Zero;
                return;
            }
            const int WmMouseWheel = 0x020A;
            const int WmMouseHWheel = 0x020E;
            if ((m.Msg == WmMouseWheel || m.Msg == WmMouseHWheel) &&
                remoteSessionConnected && !closingIntentionally && mouseMode != ControlMouseMode.ViewOnly &&
                !IsAnyControlCenterOpen)
            {
                BoBoStreamClient sc = streamClient;
                if (sc != null && sc.IsConnected && videoHost != null && videoHost.IsHandleCreated &&
                    videoHost.RectangleToScreen(videoHost.ClientRectangle).Contains(Control.MousePosition))
                {
                    short delta = (short)((long)m.WParam >> 16);
                    sc.SendInputPacket(new BoBoInputPacket
                    {
                        Kind = 4,
                        Flags = (byte)(m.Msg == WmMouseHWheel ? 1 : 0),
                        A = delta,
                        B = 0
                    });
                    m.Result = IntPtr.Zero;
                    return;
                }
            }
            base.WndProc(ref m);
        }

        private void ShowStatusOverlay(string title, string detail, bool isError)
        {
            SafeUiInvoke(delegate
            {
                if (IsDisposed) return;
                statusOverlay.SetState(title, detail, currentModeTag, isError, false);
                statusOverlay.SetOverlayVisible(true);
                CenterStatusOverlay();
                statusOverlay.BringToFront();
            });
        }

        private void ShowFatalError(string message, bool allowRetry = false)
        {
            SafeUiInvoke(delegate
            {
                if (IsDisposed) return;
                statusOverlay.SetState("连接未能完成", message ?? "未知错误", currentModeTag, true, allowRetry);
                statusOverlay.SetOverlayVisible(true);
                CenterStatusOverlay();
                statusOverlay.BringToFront();
                NotifyStatus(message ?? "内置串流连接失败。");
            });
        }

        private void CenterStatusOverlay()
        {
            if (statusOverlay == null || IsDisposed) return;
            statusOverlay.UpdateDpiLayout(Theme.GetDpiScale(this), ClientSize);
            int x = Math.Max(0, (ClientSize.Width - statusOverlay.Width) / 2);
            int topOffset = (nativeTopBar != null && nativeTopBar.Visible) ? nativeTopBar.Height : 0;
            int availH = Math.Max(100, ClientSize.Height - topOffset);
            int y = topOffset + Math.Max(0, (availH - statusOverlay.Height) / 2);
            statusOverlay.Location = new Point(x, y);
        }

        internal static string FormatHudHeaderLine(NativeStreamStats s)
        {
            return NativeHudOverlay.FormatHudHeaderLine(s);
        }

        internal static string FormatHudMetricsLine(NativeStreamStats s)
        {
            return NativeHudOverlay.FormatHudMetricsLine(s);
        }

        internal static string FormatHudPipelineLine(NativeStreamStats s)
        {
            return NativeHudOverlay.FormatHudPipelineLine(s);
        }

        /// <summary>计算水平切线锁定的 3 次贝塞尔连接曲线在参数 t ∈ [0, 1] 处的坐标（用于弹性节点光流与自检）。</summary>
        internal static PointF EvaluateElasticBezierPoint(PointF p0, PointF p1, float t)
        {
            float clamped = Math.Max(0f, Math.Min(1f, t));
            float span = Math.Max(1f, Math.Abs(p1.X - p0.X) * 0.46f);
            PointF c1 = new PointF(p0.X + span, p0.Y);
            PointF c2 = new PointF(p1.X - span, p1.Y);
            float u = 1f - clamped;
            float u2 = u * u;
            float u3 = u2 * u;
            float tt = clamped * clamped;
            float t3 = tt * clamped;
            float x = u3 * p0.X + 3f * u2 * clamped * c1.X + 3f * u * tt * c2.X + t3 * p1.X;
            float y = u3 * p0.Y + 3f * u2 * clamped * c1.Y + 3f * u * tt * c2.Y + t3 * p1.Y;
            return new PointF(x, y);
        }

        internal static bool IsCompactViewportSize(int width, int height, bool miniWindowMode)
        {
            return miniWindowMode || width < 680 || height < 360;
        }

        internal static void ComputeNonOverlappingOverlayPositions(
            Rectangle hostScreenRect,
            Rectangle monitorBounds,
            float dpiScale,
            Size hudSize, int hudPad, bool hudVisible,
            Size weakSize, int weakPad, bool weakVisible,
            Size fileSize, int filePad, bool fileVisible,
            Size toastSize, int toastPad, bool toastVisible,
            out Point hudLoc,
            out Point weakLoc,
            out Point fileLoc,
            out Point toastLoc)
        {
            ComputeNonOverlappingOverlayPositions(
                hostScreenRect, monitorBounds, dpiScale,
                hudSize, hudPad, hudVisible,
                weakSize, weakPad, weakVisible,
                fileSize, filePad, fileVisible,
                toastSize, toastPad, toastVisible,
                Rectangle.Empty, Rectangle.Empty,
                out hudLoc, out weakLoc, out fileLoc, out toastLoc);
        }

        internal static void ComputeNonOverlappingOverlayPositions(
            Rectangle hostScreenRect,
            Rectangle monitorBounds,
            float dpiScale,
            Size hudSize, int hudPad, bool hudVisible,
            Size weakSize, int weakPad, bool weakVisible,
            Size fileSize, int filePad, bool fileVisible,
            Size toastSize, int toastPad, bool toastVisible,
            Rectangle controlCenterBounds,
            Rectangle floatBallBounds,
            out Point hudLoc,
            out Point weakLoc,
            out Point fileLoc,
            out Point toastLoc)
        {
            float s = Math.Max(1f, Math.Min(3f, dpiScale));
            Rectangle area = !monitorBounds.IsEmpty ? Rectangle.Intersect(hostScreenRect, monitorBounds) : hostScreenRect;
            if (area.Width < 160 || area.Height < 120) area = hostScreenRect;
            bool compact = area.Width < 680 || area.Height < 360;
            int margin = (int)Math.Round((compact ? 6 : 12) * s);
            int topOff = (int)Math.Round((compact ? 6 : 10) * s);
            int gap = (int)Math.Round((compact ? 6 : 8) * s);

            var obstacles = new List<Rectangle>(2);
            if (!controlCenterBounds.IsEmpty && controlCenterBounds.Width > 0 && controlCenterBounds.Height > 0)
                obstacles.Add(controlCenterBounds);
            if (!floatBallBounds.IsEmpty && floatBallBounds.Width > 0 && floatBallBounds.Height > 0)
                obstacles.Add(floatBallBounds);

            Func<Rectangle, List<Rectangle>, bool> hitsAny = delegate(Rectangle cand, List<Rectangle> placed)
            {
                for (int i = 0; i < placed.Count; i++)
                {
                    if (!placed[i].IsEmpty && cand.IntersectsWith(Rectangle.Inflate(placed[i], gap / 2, gap / 2)))
                        return true;
                }
                for (int i = 0; i < obstacles.Count; i++)
                {
                    if (cand.IntersectsWith(Rectangle.Inflate(obstacles[i], gap / 2, gap / 2)))
                        return true;
                }
                return false;
            };

            hudLoc = Point.Empty;
            weakLoc = Point.Empty;
            fileLoc = Point.Empty;
            toastLoc = Point.Empty;
            var placedRects = new List<Rectangle>(4);

            Rectangle hudVisual = Rectangle.Empty;
            if (hudVisible && hudSize.Width > 0 && hudSize.Height > 0)
            {
                int hVisW = Math.Max(1, hudSize.Width - hudPad * 2);
                int hVisH = Math.Max(1, hudSize.Height - hudPad * 2);
                int hxVis = area.Left + margin;
                int hyVis = area.Top + topOff;
                var hCand = new Rectangle(hxVis, hyVis, hVisW, hVisH);
                if (hitsAny(hCand, placedRects))
                {
                    // Try shifting right of left-side control center or below top obstacle
                    for (int i = 0; i < obstacles.Count; i++)
                    {
                        if (hCand.IntersectsWith(obstacles[i]))
                        {
                            int rx = obstacles[i].Right + gap;
                            if (rx + hVisW <= area.Right - margin)
                                hCand = new Rectangle(rx, hyVis, hVisW, hVisH);
                            else if (obstacles[i].Bottom + gap + hVisH <= area.Bottom - margin)
                                hCand = new Rectangle(hxVis, obstacles[i].Bottom + gap, hVisW, hVisH);
                        }
                    }
                }
                hudLoc = new Point(hCand.X - hudPad, hCand.Y - hudPad);
                hudVisual = hCand;
                placedRects.Add(hudVisual);
            }

            Rectangle weakVisual = Rectangle.Empty;
            if (weakVisible && weakSize.Width > 0 && weakSize.Height > 0)
            {
                int wVisW = Math.Max(1, weakSize.Width - weakPad * 2);
                int wVisH = Math.Max(1, weakSize.Height - weakPad * 2);
                int wxRight = Math.Max(area.Left + margin, area.Right - margin - wVisW);
                int wyTop = area.Top + topOff;
                var candidates = new List<Rectangle>
                {
                    new Rectangle(wxRight, wyTop, wVisW, wVisH)
                };
                if (!hudVisual.IsEmpty)
                    candidates.Add(new Rectangle(wxRight, hudVisual.Bottom + gap, wVisW, wVisH));
                for (int i = 0; i < obstacles.Count; i++)
                {
                    candidates.Add(new Rectangle(Math.Max(area.Left + margin, obstacles[i].Left - gap - wVisW), wyTop, wVisW, wVisH));
                    candidates.Add(new Rectangle(wxRight, obstacles[i].Bottom + gap, wVisW, wVisH));
                }
                Rectangle chosen = candidates[0];
                for (int i = 0; i < candidates.Count; i++)
                {
                    Rectangle c = candidates[i];
                    if (c.Left >= area.Left && c.Right <= area.Right && c.Top >= area.Top && c.Bottom <= area.Bottom && !hitsAny(c, placedRects))
                    {
                        chosen = c;
                        break;
                    }
                }
                if (hitsAny(chosen, placedRects) && !hudVisual.IsEmpty && chosen.IntersectsWith(Rectangle.Inflate(hudVisual, gap / 2, gap / 2)))
                {
                    chosen = new Rectangle(wxRight, hudVisual.Bottom + gap, wVisW, wVisH);
                }
                weakLoc = new Point(chosen.X - weakPad, chosen.Y - weakPad);
                weakVisual = chosen;
                placedRects.Add(weakVisual);
            }

            Rectangle fileVisual = Rectangle.Empty;
            if (fileVisible && fileSize.Width > 0 && fileSize.Height > 0)
            {
                int fVisW = Math.Max(1, fileSize.Width - filePad * 2);
                int fVisH = Math.Max(1, fileSize.Height - filePad * 2);
                int fxRight = Math.Max(area.Left + margin, area.Right - margin - fVisW);
                int fyBot = Math.Max(area.Top + topOff, area.Bottom - margin - fVisH);
                var fCandidates = new List<Rectangle>
                {
                    new Rectangle(fxRight, fyBot, fVisW, fVisH),
                    new Rectangle(area.Left + margin, fyBot, fVisW, fVisH)
                };
                if (!weakVisual.IsEmpty)
                {
                    fCandidates.Add(new Rectangle(Math.Max(area.Left + margin, weakVisual.Left - gap - fVisW), fyBot, fVisW, fVisH));
                    fCandidates.Add(new Rectangle(fxRight, weakVisual.Bottom + gap, fVisW, fVisH));
                }
                for (int i = 0; i < obstacles.Count; i++)
                {
                    fCandidates.Add(new Rectangle(Math.Max(area.Left + margin, obstacles[i].Left - gap - fVisW), fyBot, fVisW, fVisH));
                    fCandidates.Add(new Rectangle(fxRight, Math.Max(area.Top + topOff, obstacles[i].Top - gap - fVisH), fVisW, fVisH));
                }
                Rectangle fChosen = fCandidates[0];
                bool fClean = false;
                for (int i = 0; i < fCandidates.Count; i++)
                {
                    Rectangle c = fCandidates[i];
                    if (c.Left >= area.Left && c.Right <= area.Right && c.Top >= area.Top && c.Bottom <= area.Bottom && !hitsAny(c, placedRects))
                    {
                        fChosen = c;
                        fClean = true;
                        break;
                    }
                }
                if (!fClean && !weakVisual.IsEmpty && fChosen.IntersectsWith(Rectangle.Inflate(weakVisual, gap / 2, gap / 2)))
                {
                    int pushedY = weakVisual.Bottom + gap;
                    if (pushedY + fVisH <= area.Bottom - 2) fChosen = new Rectangle(fxRight, pushedY, fVisW, fVisH);
                    else if (area.Left + margin + fVisW + gap <= weakVisual.Left) fChosen = new Rectangle(area.Left + margin, fyBot, fVisW, fVisH);
                }
                fileLoc = new Point(fChosen.X - filePad, fChosen.Y - filePad);
                fileVisual = fChosen;
                placedRects.Add(fileVisual);
            }

            if (toastVisible && toastSize.Width > 0 && toastSize.Height > 0)
            {
                int tVisW = Math.Max(1, toastSize.Width - toastPad * 2);
                int tVisH = Math.Max(1, toastSize.Height - toastPad * 2);
                int txCenter = area.Left + Math.Max(margin, (area.Width - tVisW) / 2);
                if (txCenter + tVisW > area.Right - margin) txCenter = Math.Max(area.Left + 4, area.Right - margin - tVisW);
                int tyTop = area.Top + topOff;
                int tyBot = Math.Max(area.Top + topOff, area.Bottom - margin - tVisH);

                // First try standard push-down from top-center, then bottom-center / bottom-left fallback
                int tyWalk = tyTop;
                for (int pass = 0; pass < 3; pass++)
                {
                    var cand = new Rectangle(txCenter, tyWalk, tVisW, tVisH);
                    bool hitH = !hudVisual.IsEmpty && cand.IntersectsWith(Rectangle.Inflate(hudVisual, gap / 2, gap / 2));
                    bool hitW = !weakVisual.IsEmpty && cand.IntersectsWith(Rectangle.Inflate(weakVisual, gap / 2, gap / 2));
                    if (!hitH && !hitW) break;
                    int nextY = tyWalk;
                    if (hitH) nextY = Math.Max(nextY, hudVisual.Bottom + gap);
                    if (hitW) nextY = Math.Max(nextY, weakVisual.Bottom + gap);
                    tyWalk = nextY;
                }

                var tCandidates = new List<Rectangle>
                {
                    new Rectangle(txCenter, tyWalk, tVisW, tVisH),
                    new Rectangle(txCenter, tyBot, tVisW, tVisH),
                    new Rectangle(area.Left + margin, tyBot, tVisW, tVisH)
                };
                if (!fileVisual.IsEmpty)
                {
                    tCandidates.Add(new Rectangle(Math.Max(area.Left + margin, fileVisual.Left - gap - tVisW), tyBot, tVisW, tVisH));
                    tCandidates.Add(new Rectangle(txCenter, Math.Max(area.Top + topOff, fileVisual.Top - gap - tVisH), tVisW, tVisH));
                }
                Rectangle tChosen = tCandidates[0];
                for (int i = 0; i < tCandidates.Count; i++)
                {
                    Rectangle c = tCandidates[i];
                    if (c.Left >= area.Left && c.Right <= area.Right && c.Top >= area.Top && c.Bottom <= area.Bottom && !hitsAny(c, placedRects))
                    {
                        tChosen = c;
                        break;
                    }
                }
                toastLoc = new Point(tChosen.X - toastPad, tChosen.Y - toastPad);
            }
        }

        private void SyncCompactOverlayModes()
        {
            if (IsDisposed || videoHost == null || videoHost.IsDisposed) return;
            bool compact = IsCompactViewportSize(videoHost.Width, videoHost.Height, miniWindowMode);
            if (fileTransferCard != null && !fileTransferCard.IsDisposed)
                fileTransferCard.SetCompactMode(compact);
            if (compact && weakNetBanner != null && !weakNetBanner.IsDisposed && weakNetBanner.Visible)
            {
                compactWeakNetActive = true;
                weakNetBanner.HideAnimated();
                RefreshTopBarVisuals();
            }
        }

        private void UpdateHudPosition()
        {
            if (IsDisposed || videoHost == null || videoHost.IsDisposed || !videoHost.IsHandleCreated) return;
            Rectangle hostRect = videoHost.RectangleToScreen(videoHost.ClientRectangle);
            Screen curScr = Screen.FromControl(this);
            Rectangle monBounds = curScr != null ? curScr.Bounds : Rectangle.Empty;
            float dpi = Theme.GetDpiScale(this);
            bool compact = IsCompactViewportSize(videoHost.Width, videoHost.Height, miniWindowMode);
            if (fileTransferCard != null && !fileTransferCard.IsDisposed)
                fileTransferCard.SetCompactMode(compact);

            bool hudOn = hudVisible && hudOverlay != null && !hudOverlay.IsDisposed && hudOverlay.Visible;
            bool weakOn = weakNetBanner != null && !weakNetBanner.IsDisposed && weakNetBanner.Visible;
            bool fileOn = fileTransferCard != null && !fileTransferCard.IsDisposed && fileTransferCard.Visible;
            bool toastOn = hintToast != null && !hintToast.IsDisposed && hintToast.Visible;

            Rectangle ccBounds = GetActiveControlCenterBounds();
            Rectangle ballBounds = Rectangle.Empty;
            if (FloatBallBoundsProvider != null)
            {
                try { ballBounds = FloatBallBoundsProvider(); } catch { }
            }

            Point hudLoc, weakLoc, fileLoc, toastLoc;
            ComputeNonOverlappingOverlayPositions(
                hostRect, monBounds, dpi,
                hudOn ? hudOverlay.Size : Size.Empty, hudOn ? hudOverlay.ShadowPaddingPx : 0, hudOn,
                weakOn ? weakNetBanner.Size : Size.Empty, weakOn ? weakNetBanner.ShadowPaddingPx : 0, weakOn,
                fileOn ? fileTransferCard.Size : Size.Empty, fileOn ? fileTransferCard.ShadowPaddingPx : 0, fileOn,
                toastOn ? hintToast.Size : Size.Empty, toastOn ? hintToast.ShadowPaddingPx : 0, toastOn,
                ccBounds, ballBounds,
                out hudLoc, out weakLoc, out fileLoc, out toastLoc);

            if (hudOn && hudOverlay.Location != hudLoc) hudOverlay.Location = hudLoc;
            if (weakOn && weakNetBanner.Location != weakLoc) weakNetBanner.Location = weakLoc;
            if (fileOn && fileTransferCard.Location != fileLoc) fileTransferCard.Location = fileLoc;
            if (toastOn && hintToast.Location != toastLoc) hintToast.Location = toastLoc;
        }

        private void SyncWeakNetworkBanner(bool show, string reason)
        {
            if (IsDisposed || weakNetBanner == null || weakNetBanner.IsDisposed) return;
            if (!show || closingIntentionally || !firstFramePresented || !remoteSessionConnected)
            {
                if (compactWeakNetActive)
                {
                    compactWeakNetActive = false;
                    compactWeakNetReason = "";
                    RefreshTopBarVisuals();
                }
                if (weakNetBanner.Visible) weakNetBanner.HideAnimated();
                return;
            }
            bool compact = videoHost != null && !videoHost.IsDisposed && IsCompactViewportSize(videoHost.Width, videoHost.Height, miniWindowMode);
            if (compact)
            {
                if (weakNetBanner.Visible) weakNetBanner.HideAnimated();
                string nextReason = reason ?? "";
                if (!compactWeakNetActive || !string.Equals(compactWeakNetReason, nextReason, StringComparison.Ordinal))
                {
                    compactWeakNetActive = true;
                    compactWeakNetReason = nextReason;
                    RefreshTopBarVisuals();
                }
                return;
            }
            if (compactWeakNetActive)
            {
                compactWeakNetActive = false;
                compactWeakNetReason = "";
                RefreshTopBarVisuals();
            }
            WeakNetworkSmartMatch match = WeakNetworkAdvisoryEvaluator.ComputeSmartMatchProfile(
                lastMeasuredRecvKbps, lastEncoderBitrateKbps, lastRttMs, lastPacketLossPct, lastJitterMs,
                hostNativeWidth, hostNativeHeight,
                actualStreamSize.Width > 0 ? actualStreamSize.Width : currentWidth,
                actualStreamSize.Height > 0 ? actualStreamSize.Height : currentHeight,
                currentFps, qualityTier);
            Size prevSize = weakNetBanner.Size;
            weakNetBanner.UpdateAdvisory(reason, match != null ? match.ShortTag : null);
            bool wasVisible = weakNetBanner.Visible;
            weakNetBanner.ShowAnimated(this);
            if (!wasVisible || weakNetBanner.Size != prevSize) UpdateHudPosition();
        }

        private async Task TriggerWeakNetDowngradeAsync()
        {
            if (IsDisposed || closingIntentionally) return;
            SyncWeakNetworkBanner(false, "");
            if (remoteSessionConnected && streamClient != null && streamClient.IsConnected && !reconfigurePending)
            {
                SaveConfirmedReconfigureSnapshot();
            }
            WeakNetworkSmartMatch match = WeakNetworkAdvisoryEvaluator.ComputeSmartMatchProfile(
                lastMeasuredRecvKbps, lastEncoderBitrateKbps, lastRttMs, lastPacketLossPct, lastJitterMs,
                hostNativeWidth, hostNativeHeight,
                actualStreamSize.Width > 0 ? actualStreamSize.Width : currentWidth,
                actualStreamSize.Height > 0 ? actualStreamSize.Height : currentHeight,
                currentFps, qualityTier);

            qualityScenario = 0;
            chroma444Enabled = false;
            pacingMode = 0;
            if (nativeClient != null) nativeClient.SetPacingMode(0);
            qualityTier = match.Tier;
            autoBitrate = match.AutoBitrate;
            preserveNativeResolution = false;
            preserveTierResolution = !match.AutoBitrate;
            lastRequestedPreserveNative = false;
            lastRequestedPreserveTier = preserveTierResolution;
            if (BoBoCoreInterop.IsHevcDecodeSupported())
            {
                preferHevc = true;
                trueColor = true;
            }
            SyncRendererSharpness(match.BitrateKbps);
            RefreshOpenControlCenter();
            ShowToastHint("正在智能匹配当前网络 · " + match.ToastDetail + "…");
            await SwitchQualityAsync(match.Width, match.Height, match.Fps, match.BitrateKbps, match.ShortTag + " · 智能适配");
        }

        internal void SyncThemeMode()
        {
            SafeUiInvoke(delegate
            {
                if (IsDisposed) return;
                BackColor = Theme.VideoBackdrop;
                if (videoHost != null && !videoHost.IsDisposed) videoHost.BackColor = Theme.VideoBackdrop;
                if (nativeTopBar != null && !nativeTopBar.IsDisposed)
                {
                    nativeTopBar.BackColor = Theme.ChromeBg;
                    nativeTopBar.Invalidate(true);
                }
                if (topBarTitleLabel != null && !topBarTitleLabel.IsDisposed) topBarTitleLabel.ForeColor = Theme.Ink;
                if (topBarTelemetryPill != null && !topBarTelemetryPill.IsDisposed) topBarTelemetryPill.Invalidate();
                if (mobileNavBar != null && !mobileNavBar.IsDisposed)
                {
                    mobileNavBar.BackColor = Theme.ChromeBg;
                    mobileNavBar.Invalidate(true);
                }
                if (statusOverlay != null && !statusOverlay.IsDisposed) statusOverlay.Invalidate();
                if (weakNetBanner != null && !weakNetBanner.IsDisposed) weakNetBanner.SyncTheme();
                if (fileTransferCard != null && !fileTransferCard.IsDisposed) fileTransferCard.SyncTheme();
                if (hintToast != null && !hintToast.IsDisposed) hintToast.SyncTheme();
                if (hudOverlay != null && !hudOverlay.IsDisposed) hudOverlay.SyncTheme();
            });
        }

        private void RefreshTopBarVisuals()
        {
            SafeUiInvoke(delegate
            {
                if (IsDisposed || nativeTopBar == null) return;
                nativeTopBar.Visible = windowedMode || miniWindowMode;
                if (topBarTitleLabel != null)
                {
                    topBarTitleLabel.Text = hostDisplayName;
                }
                if (topBarTelemetryPill != null && !topBarTelemetryPill.IsDisposed)
                {
                    bool showHevc = preferHevc;
                    ControlQualityTier showTier = qualityTier;
                    int showBps = currentBitrateKbps;
                    int showConfFps = lastConfirmedFps > 0 ? lastConfirmedFps : currentFps;
                    string codecTag = showHevc ? "H.265" : "H.264";
                    string tierTag = FormatQualityTierBadge(showTier, showBps);
                    string pillText;
                    int dotState; // 0=connecting, 1=good, 2=warn
                    if (compactWeakNetActive && remoteSessionConnected && firstFramePresented)
                    {
                        pillText = "弱网 · 点此降质";
                        dotState = 2;
                    }
                    else if (remoteSessionConnected && firstFramePresented)
                    {
                        double liveFps = (lastHasDxgiDisplayStats && lastDisplayedFps >= 1.5) ? lastDisplayedFps : lastPresentedFps;
                        string fpsPart;
                        if (liveFps >= 1.5)
                        {
                            fpsPart = (lastHasDxgiDisplayStats && lastDisplayedFps >= 1.5 ? "出画 " : "提交 ")
                                + Math.Round(liveFps).ToString(CultureInfo.InvariantCulture) + " FPS";
                        }
                        else
                        {
                            fpsPart = "静止省流(确认" + showConfFps + "Hz)";
                        }
                        string rttPart = lastRttMs > 0.1
                            ? (" · " + Math.Round(lastRttMs).ToString(CultureInfo.InvariantCulture) + "ms")
                            : "";
                        string chromaBadge = lastChroma444Active ? " · 4:4:4无损" : "";
                        string switchTail = reconfigurePending ? " · 切换中…" : "";
                        pillText = fpsPart + rttPart + " · " + tierTag + " · " + codecTag + chromaBadge + switchTail;
                        dotState = (reconfigurePending || lastRttMs >= 160.0) ? 2 : 1;
                    }
                    else
                    {
                        string shownTag = (reconfigurePending && !string.IsNullOrEmpty(lastConfirmedModeTag)) ? lastConfirmedModeTag : currentModeTag;
                        pillText = shownTag + " · " + codecTag;
                        dotState = 0;
                    }
                    topBarTelemetryPill.UpdateTelemetry(pillText, dotState, hudVisible || compactWeakNetActive);
                }
                if (topBarFullscreenBtn != null && !topBarFullscreenBtn.IsDisposed)
                {
                    topBarFullscreenBtn.Visible = windowedMode && !miniWindowMode;
                }
                bool showUnifiedWinBtns = windowedMode && !miniWindowMode;
                if (topBarWinSep != null && !topBarWinSep.IsDisposed) topBarWinSep.Visible = showUnifiedWinBtns;
                if (topBarWinMinBtn != null && !topBarWinMinBtn.IsDisposed) topBarWinMinBtn.Visible = showUnifiedWinBtns;
                if (topBarWinMaxBtn != null && !topBarWinMaxBtn.IsDisposed)
                {
                    topBarWinMaxBtn.Visible = showUnifiedWinBtns;
                    bool maxed = WindowState == FormWindowState.Maximized;
                    Theme.ChangeGlyph(topBarWinMaxBtn, maxed ? Theme.Glyph.Restore : Theme.Glyph.Maximize);
                }
                if (topBarWinCloseBtn != null && !topBarWinCloseBtn.IsDisposed) topBarWinCloseBtn.Visible = showUnifiedWinBtns;
                if (topBarMuteBtn != null)
                {
                    bool muted = audioMuted || volumePercent <= 0;
                    Theme.ChangeGlyph(topBarMuteBtn, muted ? Theme.Glyph.VolumeOff : Theme.Glyph.Volume);
                    Theme.Highlight(topBarMuteBtn, muted);
                    topBarMuteBtn.AccessibleName = muted ? "取消静音" : "静音";
                }
                if (topBarMousePillBtn != null)
                {
                    if (mouseMode == ControlMouseMode.Locked)
                    {
                        topBarMousePillBtn.Text = "锁鼠 · 按 Ctrl+Alt 释放";
                        topBarMousePillBtn.AccessibleName = topBarMousePillBtn.Text;
                        Theme.ChangeGlyph(topBarMousePillBtn, Theme.Glyph.Lock);
                        Theme.ChangeStyle(topBarMousePillBtn, Theme.ButtonStyle.WarningSoft);
                        topBarMousePillBtn.Visible = true;
                    }
                    else if (mouseMode == ControlMouseMode.ViewOnly)
                    {
                        topBarMousePillBtn.Text = "仅查看模式 · 点击恢复操控";
                        topBarMousePillBtn.AccessibleName = topBarMousePillBtn.Text;
                        Theme.ChangeGlyph(topBarMousePillBtn, Theme.Glyph.Eye);
                        Theme.ChangeStyle(topBarMousePillBtn, Theme.ButtonStyle.AccentSoft);
                        topBarMousePillBtn.Visible = true;
                    }
                    else
                    {
                        topBarMousePillBtn.Visible = false;
                    }
                }
                SyncTopBarResponsiveVisibility();
            });
        }

        private void SyncTopBarResponsiveVisibility()
        {
            if (IsDisposed || nativeTopBar == null || !nativeTopBar.Visible) return;
            int barW = nativeTopBar.ClientSize.Width;
            if (barW <= 0) return;
            int rightW = topBarActionsPanel != null ? topBarActionsPanel.Width : 240;
            int logoW = topBarLogo != null ? (topBarLogo.Width + topBarLogo.Margin.Horizontal) : 28;
            int mouseW = (topBarMousePillBtn != null && topBarMousePillBtn.Visible) ? (topBarMousePillBtn.Width + 8) : 0;
            int availLeft = barW - rightW - logoW - mouseW - 24;
            int titleW = topBarTitleLabel != null ? (topBarTitleLabel.PreferredWidth + 10) : 80;
            int pillW = topBarTelemetryPill != null ? (topBarTelemetryPill.Width + 10) : 140;

            if (topBarTelemetryPill != null && !topBarTelemetryPill.IsDisposed)
            {
                bool showPill = compactWeakNetActive
                    ? availLeft >= pillW
                    : availLeft >= (titleW + pillW);
                if (topBarTelemetryPill.Visible != showPill)
                    topBarTelemetryPill.Visible = showPill;
            }
            if (topBarTitleLabel != null && !topBarTitleLabel.IsDisposed)
            {
                bool showTitle = !compactWeakNetActive || availLeft >= (titleW + pillW);
                if (availLeft < 70) showTitle = false;
                if (topBarTitleLabel.Visible != showTitle)
                    topBarTitleLabel.Visible = showTitle;
            }
        }

        private void MaybeUpgradeBitrateForActualResolution(int actualW, int actualH, int fps)
        {
            if (lastRunawayGuardTicks != 0) return;
            if (actualW <= 0 || actualH <= 0 || autoBitrate || qualityTier == ControlQualityTier.Custom) return;
            int scaledBps = StreamControlCenterModel.ComputeTierBitrateKbps(qualityTier, actualW, actualH, fps > 0 ? fps : currentFps);
            if (scaledBps > currentBitrateKbps + Math.Max(2000, currentBitrateKbps / 7))
            {
                currentBitrateKbps = scaledBps;
                SaveConfirmedReconfigureSnapshot();
                BoBoStreamClient sc = streamClient;
                if (sc != null && sc.IsConnected)
                {
                    int reqId = ++latestReconfigureRequestId;
                    sc.SendReconfigure(activeMonitorIndex, currentWidth, currentHeight, currentFps, currentBitrateKbps, autoBitrate, preferHevc, preserveNativeResolution, reqId, preserveTierResolution);
                }
            }
        }

        private void SyncRendererSharpness(int effectiveBitrateKbps)
        {
            BoBoCoreInterop.BoBoClientNativeHandle nc = nativeClient;
            if (nc == null) return;
            int targetPct;
            if (sharpnessOverridePct >= 0)
            {
                targetPct = Math.Max(0, Math.Min(100, sharpnessOverridePct));
            }
            else
            {
                if (qualityTier == ControlQualityTier.StandardHd)
                {
                    targetPct = 22;
                }
                else if (qualityTier == ControlQualityTier.Original)
                {
                    targetPct = 50;
                }
                else if (qualityTier == ControlQualityTier.Custom)
                {
                    targetPct = currentBitrateKbps >= 32000 ? 50 : (currentBitrateKbps >= 14000 ? 38 : (currentBitrateKbps >= 5000 ? 22 : 0));
                }
                else
                {
                    targetPct = 38;
                }
                // Avoid sharpening compression blocks if active congestion throttles below 3.5 Mbps
                if (effectiveBitrateKbps > 0 && effectiveBitrateKbps < 3500)
                {
                    targetPct = 0;
                }
            }
            if (targetPct != lastAppliedSharpnessPct)
            {
                lastAppliedSharpnessPct = targetPct;
                nc.SetSharpness(targetPct);
            }
        }

        private void CycleSharpnessPreset()
        {
            int[] cycle = new[] { -1, 24, 46, 70, 0 };
            int idx = Array.IndexOf(cycle, sharpnessOverridePct);
            sharpnessOverridePct = cycle[(idx + 1) % cycle.Length];
            int effBps = lastEncoderBitrateKbps > 0 ? lastEncoderBitrateKbps : currentBitrateKbps;
            SyncRendererSharpness(effBps);
            if (SharpnessPreferenceChanged != null)
                try { SharpnessPreferenceChanged(sharpnessOverridePct); } catch { }
            string label = sharpnessOverridePct < 0 ? "自动匹配"
                : (sharpnessOverridePct == 0 ? "关闭 (0%)"
                : (sharpnessOverridePct <= 24 ? "柔和 (24%)"
                : (sharpnessOverridePct <= 46 ? "清晰 (46%)" : "极锐 (70%)")));
            ShowToastHint("RCAS 画面锐化：" + label + "（Ctrl+Alt+Shift+R 切换）");
        }

        internal static string FormatPacingBenchmarkCsvRow(
            DateTime utcNow, string hostName, string route, int width, int height,
            int targetFps, int confirmedFps, int localHz, double displayedFps, double submittedFps,
            double p50Ms, double p95Ms, double p99Ms, double maxMs,
            long stutter50, long netDrops, long decDrops, long paceSkips, long dwmReplaced,
            double rttMs, bool chroma444Active, int pacingMode,
            bool ccOpen, bool fileCardOpen, bool weakNetOpen)
        {
            return string.Format(CultureInfo.InvariantCulture,
                "{0:yyyy-MM-ddTHH:mm:ssZ},{1},{2},{3}x{4},{5},{6},{7},{8:F1},{9:F1},{10:F2},{11:F2},{12:F2},{13:F2},{14},{15},{16},{17},{18},{19:F1},{20},{21},{22},{23},{24}",
                utcNow,
                (hostName ?? "").Replace(',', ' '),
                (route ?? "").Replace(',', ' '),
                width, height, targetFps, confirmedFps, localHz,
                displayedFps, submittedFps, p50Ms, p95Ms, p99Ms, maxMs,
                stutter50, netDrops, decDrops, paceSkips, dwmReplaced, rttMs,
                chroma444Active ? "RGB444_LOSSLESS" : "NV12_420",
                pacingMode == 1 ? "SmoothPacing" : "LowLatencyDirect",
                ccOpen ? 1 : 0, fileCardOpen ? 1 : 0, weakNetOpen ? 1 : 0);
        }

        private void RecordSessionQoESummaryOnce(string reason)
        {
            if (qoeSummaryRecorded) return;
            qoeSummaryRecorded = true;
            try
            {
                BoBoStreamClient sc = streamClient;
                double durSec = Math.Max(0.0, (Stopwatch.GetTimestamp() - qoeSessionStartTicks) / (double)Stopwatch.Frequency);
                double rttP50 = 0.0, rttP95 = 0.0, rttP99 = 0.0;
                if (sc != null) sc.GetRttPercentiles(out rttP50, out rttP95, out rttP99);
                var sum = new SessionQoESummary
                {
                    SessionId = qoeSessionId,
                    HostTarget = host ?? "",
                    WinningPath = GetConnectionPath(sc),
                    Codec = sc != null ? (sc.ActiveVideoCodecLabel ?? "") : "",
                    TerminationReason = string.IsNullOrEmpty(lastErrorMessage) ? (reason ?? "USER_EXIT") : ("ERROR:" + reason),
                    FirstFrameMs = qoeFirstFrameMs,
                    DurationSec = durSec,
                    Width = actualStreamSize.Width > 0 ? actualStreamSize.Width : currentWidth,
                    Height = actualStreamSize.Height > 0 ? actualStreamSize.Height : currentHeight,
                    TargetFps = currentFps,
                    DisplayedFps = lastDisplayedFps > 0.1 ? lastDisplayedFps : lastPresentedFps,
                    FrameP50Ms = lastFrameIntervalP50Ms,
                    FrameP95Ms = lastFrameIntervalP95Ms,
                    FrameP99Ms = lastFrameIntervalP99Ms,
                    FrameMaxMs = lastFrameIntervalMaxMs,
                    StutterOver50Ms = (int)Math.Min(int.MaxValue, lastStutterOver50Ms),
                    FreezeOver250Ms = qoeFreezeOver250Count,
                    FecRecovered = sc != null ? sc.UdpFecRecoveredPackets : 0,
                    NackRecovered = sc != null ? sc.UdpNackRecoveredPackets : 0,
                    NetDroppedFrames = (int)Math.Min(int.MaxValue, lastNetIncompleteDrops),
                    DecodeDroppedFrames = (int)Math.Min(int.MaxValue, lastDecodeDroppedFrames),
                    AvgRttMs = qoeSampleCount > 0 ? (qoeRttSum / qoeSampleCount) : lastRttMs,
                    RttP50Ms = rttP50,
                    RttP95Ms = rttP95,
                    RttP99Ms = rttP99,
                    AvgLossPct = qoeSampleCount > 0 ? (qoeLossSum / qoeSampleCount) : 0.0,
                    P2pDirect = sc != null ? (sc.IsDirectUdpPromoted || (!isCustomRelayRoute && string.IsNullOrEmpty(v8RelayBaseUrl))) : !isCustomRelayRoute,
                    RelaySwitchCount = qoeRelaySwitchCount,
                    RelaySwitchTotalMs = qoeRelaySwitchTotalMs,
                    TransportFallbackCount = sc != null ? sc.TransportFallbackCount : 0,
                    Chroma444Active = lastChroma444Active,
                    AutoBitrate = autoBitrate
                };
                ConnectionTelemetry.RecordSessionSummary(sum);
            }
            catch { }
        }

        internal string ExportFramePacingBenchmarkReport(string overrideDir = null)
        {
            try
            {
                string dir = !string.IsNullOrWhiteSpace(overrideDir)
                    ? overrideDir
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "BoBoRemote", "benchmarks");
                Directory.CreateDirectory(dir);
                DateTime nowUtc = DateTime.UtcNow;
                string csvPath = Path.Combine(dir, "bobo-v8-pacing-benchmark.csv");
                bool needHeader = !File.Exists(csvPath);
                bool ccOpen = IsAnyControlCenterOpen;
                bool fileOpen = fileTransferCard != null && !fileTransferCard.IsDisposed && fileTransferCard.Visible;
                bool weakOpen = (weakNetBanner != null && !weakNetBanner.IsDisposed && weakNetBanner.Visible) || compactWeakNetActive;
                int w = actualStreamSize.Width > 0 ? actualStreamSize.Width : currentWidth;
                int h = actualStreamSize.Height > 0 ? actualStreamSize.Height : currentHeight;
                string route = GetConnectionPath(streamClient);
                string row = FormatPacingBenchmarkCsvRow(
                    nowUtc, hostDisplayName, route, w, h,
                    currentFps, lastConfirmedFps > 0 ? lastConfirmedFps : currentFps, localDisplayHz,
                    lastDisplayedFps, lastPresentedFps,
                    lastFrameIntervalP50Ms, lastFrameIntervalP95Ms, lastFrameIntervalP99Ms, lastFrameIntervalMaxMs,
                    lastStutterOver50Ms, lastNetIncompleteDrops, lastDecodeDroppedFrames, lastPacingSkippedFrames, lastDwmReplacedFrames,
                    lastRttMs, lastChroma444Active, pacingMode, ccOpen, fileOpen, weakOpen);
                var sb = new StringBuilder();
                if (needHeader)
                {
                    sb.AppendLine("timestamp_utc,host,route,resolution,target_hz,confirmed_hz,local_hz,dxgi_displayed_fps,submitted_fps,p50_ms,p95_ms,p99_ms,max_ms,stutter_over_50ms,net_drops,dec_drops,pacing_skips,dwm_replaced,rtt_ms,chroma,pacing_mode,control_center_open,file_card_open,weak_banner_open");
                }
                sb.AppendLine(row);
                File.AppendAllText(csvPath, sb.ToString(), new UTF8Encoding(false));
                if (string.IsNullOrWhiteSpace(overrideDir))
                {
                    ShowToastHint("已记录 V8 帧间隔体检（P99 " + lastFrameIntervalP99Ms.ToString("F1", CultureInfo.InvariantCulture)
                        + "ms · " + (lastChroma444Active ? "RGB 4:4:4 无损" : "NV12 4:2:0") + "）→ " + Path.GetFileName(csvPath));
                }
                return csvPath;
            }
            catch (Exception ex)
            {
                if (string.IsNullOrWhiteSpace(overrideDir))
                    ShowToastHint("导出帧间隔体检报告失败：" + ex.Message);
                return "";
            }
        }

        private void CancelActiveFileTransfer()
        {
            if (!sessionFileTransferBusy || sessionFileTransferStopping) return;
            sessionFileTransferStopping = true;
            CancellationTokenSource cts = sessionFileTransferCts;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }
            if (fileTransferCard != null && !fileTransferCard.IsDisposed)
                fileTransferCard.ShowStopping(this, "正在停止传输…", "正在通知被控端中止并确认是否已落盘…", UpdateHudPosition);
            NotifyStatus("正在停止文件传输并确认远端落盘状态…");
        }

        private void RetryFailedFileTransfer()
        {
            if (sessionFileTransferBusy || lastFailedFilePaths == null || lastFailedFilePaths.Count == 0) return;
            string[] retryList = lastFailedFilePaths.ToArray();
            var _ = SendFilesInSessionAsync(retryList);
        }

        private string BuildWindowTitle()
        {
            if (reconfigurePending)
            {
                string confirmed = !string.IsNullOrEmpty(lastConfirmedModeTag) ? lastConfirmedModeTag : currentModeTag;
                return "BoBo远程 — " + hostDisplayName + "（" + confirmed + " · 切换中…）";
            }
            return "BoBo远程 — " + hostDisplayName + "（" + currentModeTag + "）";
        }

        private void RaiseToolbarHotkey()
        {
            if (ToolbarHotkeyPressed != null)
            {
                try { ToolbarHotkeyPressed(); } catch { }
            }
        }

        private void NotifyStatus(string text)
        {
            if (StatusUpdated != null && !string.IsNullOrEmpty(text))
            {
                try { StatusUpdated(text); } catch { }
            }
        }

        private void SafeUiInvoke(Action action)
        {
            if (action == null || IsDisposed) return;
            try
            {
                if (InvokeRequired) BeginInvoke(action);
                else action();
            }
            catch { }
        }

        private void WireFileDropTarget(Control control)
        {
            if (control == null) return;
            control.AllowDrop = true;
            control.DragEnter += delegate(object s, DragEventArgs e)
            {
                if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
                    e.Effect = DragDropEffects.Copy;
                else
                    e.Effect = DragDropEffects.None;
            };
            control.DragDrop += delegate(object s, DragEventArgs e)
            {
                if (e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                HandleDroppedFilePaths(e.Data.GetData(DataFormats.FileDrop) as string[]);
            };
        }

        private void HandleDroppedFilePaths(string[] dropped)
        {
            if (dropped == null || dropped.Length == 0) return;
            var files = new List<string>();
            int skippedDirs = 0;
            for (int i = 0; i < dropped.Length; i++)
            {
                string p = dropped[i];
                if (string.IsNullOrEmpty(p)) continue;
                if (File.Exists(p)) files.Add(p);
                else if (Directory.Exists(p)) skippedDirs++;
            }
            if (files.Count == 0)
            {
                if (skippedDirs > 0) ShowToastHint("暂仅支持直接拖拽发送文件（不支持直接拖拽整个文件夹）");
                return;
            }
            var _ = SendFilesInSessionAsync(files.ToArray());
        }

        private void PickAndSendFilesInSession()
        {
            if (sessionFileTransferBusy)
            {
                ShowToastHint("当前已有文件正在传输，请等待本批发送完成…");
                return;
            }
            if (!freeMouseMode) ApplyMouseModeSelection(ControlMouseMode.Free, false);
            else Engines.ReleaseCursorClip();

            string[] picked = null;
            using (var ofd = new OpenFileDialog())
            {
                ofd.Title = "选择要发送到 " + hostDisplayName + " 的文件（支持多选）";
                ofd.CheckFileExists = true;
                ofd.Multiselect = true;
                if (ofd.ShowDialog(this) != DialogResult.OK || ofd.FileNames == null || ofd.FileNames.Length == 0)
                    return;
                picked = ofd.FileNames;
            }
            var _ = SendFilesInSessionAsync(picked);
        }

        private async Task SendFilesInSessionAsync(string[] filePaths)
        {
            if (filePaths == null || filePaths.Length == 0) return;
            if (sessionFileTransferBusy)
            {
                ShowToastHint("当前已有文件正在传输，请稍候后再试…");
                return;
            }
            if (string.IsNullOrWhiteSpace(host))
            {
                ShowToastHint("目标主机地址无效，无法发起文件传输");
                return;
            }

            sessionFileTransferBusy = true;
            sessionFileTransferStopping = false;
            lastFailedFilePaths = new List<string>();
            CancellationTokenSource oldCts = sessionFileTransferCts;
            var cts = new CancellationTokenSource();
            sessionFileTransferCts = cts;
            if (oldCts != null)
            {
                try { oldCts.Cancel(); } catch { }
                try { oldCts.Dispose(); } catch { }
            }

            string initName = filePaths.Length == 1
                ? Path.GetFileName(filePaths[0])
                : ("批量发送 " + filePaths.Length + " 个文件");
            if (fileTransferCard != null && !fileTransferCard.IsDisposed)
            {
                fileTransferCard.UpdateProgress(this, "正在连接 · " + initName, "正在建立加密文件通道…", 0f, BoBoFileTransferStage.Connecting, UpdateHudPosition);
            }

            int okCount = 0;
            int savedOnCancelCount = 0;
            int cancelledNotSavedCount = 0;
            int unconfirmedCancelCount = 0;
            string lastErr = "";
            string lastSaved = "";
            var outcomes = new List<FileTransferItemOutcome>(filePaths.Length);
            try
            {
                for (int i = 0; i < filePaths.Length; i++)
                {
                    string path = filePaths[i];
                    string fname = string.IsNullOrEmpty(path) ? "未知文件" : Path.GetFileName(path);
                    if (IsDisposed || cts.IsCancellationRequested)
                    {
                        cancelledNotSavedCount++;
                        lastFailedFilePaths.Add(path);
                        outcomes.Add(new FileTransferItemOutcome { FilePath = path, FileName = fname, Ok = false, StatusText = "已取消 · 未发送未落盘" });
                        continue;
                    }
                    if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    {
                        lastErr = "本地文件不存在：" + (path ?? "");
                        outcomes.Add(new FileTransferItemOutcome { FilePath = path, FileName = fname, Ok = false, StatusText = "失败 · 本地文件不存在" });
                        continue;
                    }
                    int idxShown = i + 1;
                    int totalShown = filePaths.Length;
                    string prefix = totalShown > 1 ? ("(" + idxShown + "/" + totalShown + ") ") : "";
                    var fiUp = new FileInfo(path);
                    string tid = BoBoStreamClient.ComputeDeterministicTransferId(pinnedHostNodeId, path, fiUp.Length, fiUp.LastWriteTimeUtc.Ticks);
                    var transferSw = Stopwatch.StartNew();
                    long lastUiTick = 0;
                    long lastSpeedBytes = 0;
                    double smoothBps = 0.0;
                    BoBoFileTransferStage lastReportedStage = BoBoFileTransferStage.Connecting;

                    BoBoFileTransferProgress res = await BoBoStreamClient.SendFileWithFailoverAsync(
                        host,
                        targetPort,
                        alternateEndpoints,
                        path,
                        BoBoIdentityStore.Default,
                        delegate(BoBoFileTransferProgress p)
                        {
                            long nowT = Stopwatch.GetTimestamp();
                            double elapsedMs = lastUiTick > 0 ? ((nowT - lastUiTick) * 1000.0 / Stopwatch.Frequency) : 999.0;
                            bool stageChanged = p.Stage != lastReportedStage;
                            if (!stageChanged && p.Stage == BoBoFileTransferStage.Sending && elapsedMs < 75.0 && p.BytesTransferred < p.TotalBytes) return;
                            lastReportedStage = p.Stage;

                            string titleLine;
                            string subLine;
                            float ratio;
                            if (p.Stage == BoBoFileTransferStage.WaitingApproval)
                            {
                                titleLine = "等待对方批准 · " + prefix + p.FileName;
                                subLine = "已发送传输请求，等待被控端确认权限（最多 30 秒）…";
                                ratio = 0f;
                            }
                            else if (p.Stage == BoBoFileTransferStage.Verifying)
                            {
                                titleLine = "对方正在校验 · " + prefix + p.FileName;
                                subLine = "数据已发完，正在等待被控端完成 SHA-256 校验并落盘…";
                                ratio = 0.99f;
                            }
                            else if (p.Stage == BoBoFileTransferStage.Stopping)
                            {
                                titleLine = "正在停止 · " + prefix + p.FileName;
                                subLine = "正在通知被控端中止并核对文件是否已落盘…";
                                ratio = p.TotalBytes > 0 ? Math.Min(0.99f, (float)p.BytesTransferred / p.TotalBytes) : 0f;
                            }
                            else if (p.Stage == BoBoFileTransferStage.Saved)
                            {
                                titleLine = "已校验落盘 · " + prefix + p.FileName;
                                subLine = "被控端已校验 SHA-256 并写入磁盘";
                                ratio = 1f;
                            }
                            else
                            {
                                long deltaB = Math.Max(0L, p.BytesTransferred - lastSpeedBytes);
                                double instBps = elapsedMs > 5.0 && lastUiTick > 0
                                    ? (deltaB * 1000.0 / elapsedMs)
                                    : (transferSw.Elapsed.TotalSeconds > 0.05 ? (p.BytesTransferred / transferSw.Elapsed.TotalSeconds) : 0.0);
                                smoothBps = smoothBps <= 1.0 ? instBps : (smoothBps * 0.72 + instBps * 0.28);
                                lastUiTick = nowT;
                                lastSpeedBytes = p.BytesTransferred;

                                // Clamp visual send ratio strictly to 99% until Host confirms SHA-256 commit!
                                float rawRatio = p.TotalBytes > 0 ? Math.Max(0f, Math.Min(1f, (float)p.BytesTransferred / p.TotalBytes)) : 0.99f;
                                ratio = Math.Min(0.99f, rawRatio);
                                titleLine = (p.Resumed ? "续传中 · " : "发送中 · ") + prefix + p.FileName;
                                string speedStr = FormatTransferSpeed(smoothBps);
                                string sizeStr = FormatByteSize(p.BytesTransferred) + " / " + FormatByteSize(p.TotalBytes);
                                string etaStr = (smoothBps >= 4096.0 && p.TotalBytes > p.BytesTransferred)
                                    ? (" · 剩余 " + FormatEtaSeconds((p.TotalBytes - p.BytesTransferred) / smoothBps))
                                    : "";
                                subLine = speedStr + " · " + sizeStr + etaStr;
                            }

                            BoBoFileTransferStage snapStage = p.Stage;
                            SafeUiInvoke(delegate
                            {
                                NotifyStatus(titleLine + " — " + subLine);
                                if (fileTransferCard != null && !fileTransferCard.IsDisposed)
                                    fileTransferCard.UpdateProgress(this, titleLine, subLine, ratio, snapStage, UpdateHudPosition);
                            });
                        },
                        cts.Token,
                        pinnedHostNodeId,
                        pinnedHostThumbprint,
                        tid,
                        v8RelayBaseUrl,
                        v8TargetDeviceCode);

                    if (!res.IdentityConflict)
                    {
                        if (string.IsNullOrEmpty(pinnedHostNodeId) && !string.IsNullOrEmpty(res.RemoteNodeId))
                            pinnedHostNodeId = res.RemoteNodeId;
                        if (string.IsNullOrEmpty(pinnedHostThumbprint) && !string.IsNullOrEmpty(res.RemoteThumbprint))
                            pinnedHostThumbprint = res.RemoteThumbprint;
                    }

                    if (res.Cancelled)
                    {
                        if (res.RemoteSavedOnCancel)
                        {
                            okCount++;
                            savedOnCancelCount++;
                            lastSaved = res.FileName;
                            outcomes.Add(new FileTransferItemOutcome { FilePath = path, FileName = fname, Ok = true, StatusText = "取消前已校验落盘" });
                        }
                        else if (res.RemoteCancelConfirmed)
                        {
                            cancelledNotSavedCount++;
                            lastFailedFilePaths.Add(path);
                            outcomes.Add(new FileTransferItemOutcome { FilePath = path, FileName = fname, Ok = false, StatusText = "已取消 · 远端未落盘" });
                        }
                        else
                        {
                            unconfirmedCancelCount++;
                            lastFailedFilePaths.Add(path);
                            outcomes.Add(new FileTransferItemOutcome { FilePath = path, FileName = fname, Ok = false, StatusText = "已停止 · 远端落盘状态待核对" });
                        }
                    }
                    else if (res.Completed)
                    {
                        okCount++;
                        lastSaved = res.FileName;
                        outcomes.Add(new FileTransferItemOutcome { FilePath = path, FileName = fname, Ok = true, StatusText = "已校验落盘" });
                    }
                    else
                    {
                        lastErr = string.IsNullOrEmpty(res.Error) ? ("发送 " + fname + " 失败") : res.Error;
                        lastFailedFilePaths.Add(path);
                        outcomes.Add(new FileTransferItemOutcome { FilePath = path, FileName = fname, Ok = false, StatusText = "失败 · " + lastErr });
                        if (res.IdentityConflict) break;
                    }
                }

                if (!IsDisposed)
                {
                    bool wasCancelled = cts.IsCancellationRequested || sessionFileTransferStopping;
                    string finalTitle;
                    string finalSummary;
                    bool allCleanSuccess = !wasCancelled && okCount == filePaths.Length && lastFailedFilePaths.Count == 0;
                    if (allCleanSuccess)
                    {
                        finalTitle = okCount == 1 ? "已校验落盘" : ("全部 " + okCount + " 个文件已落盘");
                        finalSummary = okCount == 1
                            ? (lastSaved + " -> 对方 下载\\BoBoRemote（SHA-256 校验通过）")
                            : ("全部 " + okCount + " 个文件已通过校验并写入对方 下载\\BoBoRemote");
                    }
                    else if (wasCancelled)
                    {
                        if (savedOnCancelCount > 0 && cancelledNotSavedCount == 0 && unconfirmedCancelCount == 0)
                        {
                            finalTitle = "已停止 · 文件取消前已落盘";
                            finalSummary = "取消请求到达前，" + savedOnCancelCount + " 个文件已通过 SHA-256 校验并保存到对方目录";
                        }
                        else if (unconfirmedCancelCount > 0)
                        {
                            finalTitle = "已停止 · 远端状态待核对";
                            finalSummary = "已落盘 " + okCount + " 个；" + unconfirmedCancelCount + " 个因连接中断未能确认远端是否落盘";
                        }
                        else
                        {
                            finalTitle = "已取消 · 远端未落盘";
                            finalSummary = okCount > 0
                                ? ("已落盘 " + okCount + " 个；其余 " + cancelledNotSavedCount + " 个已取消且确认远端未落盘")
                                : ("对方已确认取消并清理临时数据，文件未写入对方磁盘");
                        }
                    }
                    else if (okCount > 0)
                    {
                        finalTitle = "部分完成（" + okCount + "/" + filePaths.Length + "）";
                        finalSummary = "失败 " + lastFailedFilePaths.Count + " 项：" + lastErr;
                    }
                    else
                    {
                        finalTitle = "文件发送失败";
                        finalSummary = string.IsNullOrEmpty(lastErr) ? "传输未完成，远端未落盘" : lastErr;
                    }

                    if (fileTransferCard != null && !fileTransferCard.IsDisposed)
                        fileTransferCard.ShowFinished(this, allCleanSuccess, finalTitle, finalSummary, outcomes, lastFailedFilePaths.Count, UpdateHudPosition);
                    else
                        ShowToastHint(finalTitle + "：" + finalSummary);
                    NotifyStatus(finalTitle + "：" + finalSummary);
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    if (fileTransferCard != null && !fileTransferCard.IsDisposed)
                        fileTransferCard.ShowFinished(this, false, "文件发送异常", ex.Message, outcomes, lastFailedFilePaths.Count, UpdateHudPosition);
                    else
                        ShowToastHint("文件发送异常：" + ex.Message);
                }
            }
            finally
            {
                if (ReferenceEquals(sessionFileTransferCts, cts)) sessionFileTransferCts = null;
                try { cts.Dispose(); } catch { }
                sessionFileTransferStopping = false;
                sessionFileTransferBusy = false;
            }
        }

        private void OpenRemoteFileBrowser()
        {
            if (string.IsNullOrWhiteSpace(host))
            {
                ShowToastHint("目标主机地址无效，无法浏览远端文件");
                return;
            }
            if (!freeMouseMode) ApplyMouseModeSelection(ControlMouseMode.Free, false);
            else Engines.ReleaseCursorClip();

            if (remoteFileBrowser != null && !remoteFileBrowser.IsDisposed)
            {
                if (remoteFileBrowser.WindowState == FormWindowState.Minimized)
                    remoteFileBrowser.WindowState = FormWindowState.Normal;
                remoteFileBrowser.BringToFront();
                remoteFileBrowser.Activate();
                return;
            }

            var dlg = new RemoteFileBrowserDialog(
                hostDisplayName,
                host,
                targetPort,
                alternateEndpoints,
                pinnedHostNodeId,
                pinnedHostThumbprint,
                BoBoIdentityStore.Default,
                Icon,
                v8RelayBaseUrl,
                v8TargetDeviceCode);
            dlg.OnNotifyStreamHost = delegate(string msg)
            {
                SafeUiInvoke(delegate
                {
                    ShowToastHint(msg);
                    NotifyStatus(msg);
                });
            };
            dlg.FormClosed += delegate
            {
                if (ReferenceEquals(remoteFileBrowser, dlg)) remoteFileBrowser = null;
                try { dlg.Dispose(); } catch { }
                FocusChildViewport();
            };
            remoteFileBrowser = dlg;
            dlg.Show(this);
        }

        private void OpenLocalReceivedFilesFolder()
        {
            try
            {
                string dir = BoBoStreamClient.GetDefaultReceiveDirectory();
                Directory.CreateDirectory(dir);
                Process.Start("explorer.exe", dir);
                ShowToastHint("已打开本机接收文件夹：「下载\\BoBoRemote」");
            }
            catch (Exception ex)
            {
                ShowToastHint("无法打开接收文件夹：" + ex.Message);
            }
        }

        /// <summary>
        /// 宽敞 DPI 自适应「进入远控/连接中」光学链路提醒卡片：
        /// 融合弹性 3 次贝塞尔节点光流与底层磁力微点向量场，直观呈现本机到远端的握手与重连状态；
        /// 首帧上屏隐藏后立即停止动画计时器，确保串流期间零开销。
        /// </summary>
        private sealed class ConnectingOverlayCard : Control
        {
            private static readonly Font CachedBtnFont = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            private static readonly Font CachedFootFont = new Font("Consolas", 7.2f, FontStyle.Regular);
            private static readonly Font CachedMicroFont = new Font("Consolas", 7.0f, FontStyle.Bold);
            private static readonly Font CachedNodeNameFont = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Bold);
            private static readonly Font CachedTitleFont = new Font("Microsoft YaHei UI", 13.0f, FontStyle.Bold);
            private static readonly Font CachedTagFont = new Font("Microsoft YaHei UI", 8.6f, FontStyle.Regular);
            private static readonly Font CachedDetailFont = new Font("Microsoft YaHei UI", 9.4f, FontStyle.Regular);
            private static readonly Font CachedTipTitleFont = new Font("Microsoft YaHei UI", 8.3f, FontStyle.Bold);
            private static readonly Font CachedTipKeyFont = new Font("Consolas", 8.4f, FontStyle.Bold);
            private static readonly Font CachedTipDescFont = new Font("Microsoft YaHei UI", 8.4f, FontStyle.Regular);
            private static readonly StringFormat CachedLeftFmt = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            private static readonly StringFormat CachedCenterFmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            private readonly Button retryBtn;
            private readonly Button cancelBtn;
            private readonly System.Windows.Forms.Timer animTimer;
            private readonly string hostNodeLabel;
            private string titleText;
            private string detailText;
            private string modeTag;
            private bool errorState;
            private bool canRetry;
            private float pulsePhase;
            private bool pointerInStage;
            private PointF pointerPos;
            private readonly Stopwatch animClock = Stopwatch.StartNew();
            private bool highResAcquired;
            private float animSec;
            private PointF attractorPos;
            private bool attractorReady;
            private RectangleF lastStageRect;
            private float scale = 1f;

            internal ConnectingOverlayCard(string hostName, string modeTag, Action onCancel, Action onRetry = null)
            {
                this.hostNodeLabel = string.IsNullOrWhiteSpace(hostName) ? "远端设备" : hostName.Trim();
                this.titleText = "正在连接 " + this.hostNodeLabel;
                this.detailText = "正在通过内置加密通道握手…";
                this.modeTag = modeTag ?? "";

                DoubleBuffered = true;
                BackColor = Theme.Paper;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

                retryBtn = Theme.Action("立即重试", Theme.ButtonStyle.Primary);
                retryBtn.Dock = DockStyle.None;
                retryBtn.Font = CachedBtnFont;
                retryBtn.TabStop = false;
                retryBtn.Visible = false;
                retryBtn.Click += delegate { if (onRetry != null) onRetry(); };
                Controls.Add(retryBtn);

                cancelBtn = Theme.Action("取消并退出", Theme.ButtonStyle.Secondary);
                cancelBtn.Dock = DockStyle.None;
                cancelBtn.Font = CachedBtnFont;
                cancelBtn.TabStop = false;
                cancelBtn.Click += delegate { if (onCancel != null) onCancel(); };
                Controls.Add(cancelBtn);

                animTimer = new System.Windows.Forms.Timer { Interval = 16 };
                animTimer.Tick += delegate
                {
                    if (IsDisposed || !Visible || errorState || !UiTransition.AreAnimationsEnabled())
                    {
                        StopAnimTimer();
                        return;
                    }
                    animSec = (float)animClock.Elapsed.TotalSeconds;
                    pulsePhase = (animSec / 2.25f) % 1f;
                    Invalidate();
                };
                if (UiTransition.AreAnimationsEnabled())
                    StartAnimTimer();
            }

            private void StartAnimTimer()
            {
                if (IsDisposed || !UiTransition.AreAnimationsEnabled()) return;
                if (!highResAcquired)
                {
                    UiTransition.AcquireGlobalHighRes();
                    highResAcquired = true;
                }
                if (!animTimer.Enabled) animTimer.Start();
            }

            private void StopAnimTimer()
            {
                if (animTimer != null && animTimer.Enabled) animTimer.Stop();
                if (highResAcquired)
                {
                    highResAcquired = false;
                    UiTransition.ReleaseGlobalHighRes();
                }
            }

            protected override void OnVisibleChanged(EventArgs e)
            {
                base.OnVisibleChanged(e);
                if (!Visible) StopAnimTimer();
                else if (!errorState) StartAnimTimer();
            }

            protected override void OnHandleDestroyed(EventArgs e)
            {
                StopAnimTimer();
                base.OnHandleDestroyed(e);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                pointerPos = new PointF(e.X, e.Y);
                bool inside = lastStageRect.Width > 8f && lastStageRect.Contains(pointerPos);
                if (inside != pointerInStage || inside)
                {
                    pointerInStage = inside;
                    if (errorState) Invalidate();
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (pointerInStage)
                {
                    pointerInStage = false;
                    if (errorState) Invalidate();
                }
            }

            internal void SetState(string title, string detail, string tag, bool isError, bool allowRetry = false)
            {
                titleText = title ?? "";
                detailText = detail ?? "";
                if (!string.IsNullOrEmpty(tag)) modeTag = tag;
                errorState = isError;
                canRetry = isError && allowRetry;
                retryBtn.Visible = canRetry;
                cancelBtn.Text = isError ? "关闭窗口" : "取消并退出";
                cancelBtn.AccessibleName = cancelBtn.Text;
                if (isError) StopAnimTimer();
                else if (Visible) StartAnimTimer();
                Invalidate();
            }

            internal void UpdateDetail(string detail)
            {
                detailText = detail ?? "";
                Invalidate();
            }

            internal void SetOverlayVisible(bool visible)
            {
                Visible = visible;
                if (visible && !errorState) StartAnimTimer();
                else StopAnimTimer();
            }

            internal void UpdateDpiLayout(float dpiScale, Size parentClient)
            {
                scale = Math.Max(1f, Math.Min(2.4f, dpiScale));
                int w = Math.Min(Math.Max(360, parentClient.Width - 40), (int)Math.Round(544 * scale));
                int targetH = (int)Math.Round(360 * scale);
                int h = (parentClient.Height >= 320)
                    ? Math.Min(targetH, Math.Max((int)Math.Round(316 * scale), parentClient.Height - 24))
                    : targetH;
                Size = new Size(w, h);

                int btnW = (int)Math.Round(132 * scale);
                int btnH = (int)Math.Round(36 * scale);
                int btnY = h - (int)Math.Round(20 * scale) - btnH;
                int cancelX = w - (int)Math.Round(28 * scale) - btnW;
                cancelBtn.SetBounds(cancelX, btnY, btnW, btnH);
                retryBtn.SetBounds(cancelX - (int)Math.Round(12 * scale) - btnW, btnY, btnW, btnH);

                try
                {
                    using (var p = Theme.Round(new Rectangle(0, 0, Width, Height), (int)Math.Round(16 * scale)))
                    {
                        Region old = Region;
                        Region = new Region(p);
                        if (old != null) old.Dispose();
                    }
                }
                catch { }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    try { StopAnimTimer(); animTimer.Dispose(); } catch { }
                    Region old = Region;
                    Region = null;
                    if (old != null) try { old.Dispose(); } catch { }
                }
                base.Dispose(disposing);
            }

            private bool IsFallbackOrReconnectTone()
            {
                string combined = (titleText ?? "") + " " + (detailText ?? "") + " " + (modeTag ?? "");
                return combined.IndexOf("重连", StringComparison.Ordinal) >= 0
                    || combined.IndexOf("中继", StringComparison.Ordinal) >= 0
                    || combined.IndexOf("回退", StringComparison.Ordinal) >= 0
                    || combined.IndexOf("弱网", StringComparison.Ordinal) >= 0;
            }

            private void DrawOpticalLinkStage(Graphics g, RectangleF stageRect)
            {
                lastStageRect = stageRect;
                bool warnTone = !errorState && IsFallbackOrReconnectTone();
                Color inkColor = Theme.Ink;
                Color statusDotColor = errorState
                    ? Theme.AlertDot
                    : (warnTone ? Theme.WarningDot : Theme.Ink);
                Color stageFill = Theme.SurfaceSubtle;
                Color stageBorder = Theme.Stroke;

                float stageR = 11f * scale;
                using (var stagePath = Theme.Round(stageRect, stageR))
                {
                    using (var bgBrush = new SolidBrush(stageFill))
                        g.FillPath(bgBrush, stagePath);

                    var clipSave = g.Save();
                    g.SetClip(stagePath);

                    // Grounded, rock-steady minimalist white node cards (no wobbling/bobbing)
                    float padIn = 14f * scale;
                    float nodeW = Math.Max(98f * scale, Math.Min(142f * scale, stageRect.Width * 0.28f));
                    float nodeH = 42f * scale;
                    float midY = stageRect.Y + stageRect.Height * 0.50f;

                    var leftNode = new RectangleF(stageRect.X + padIn, midY - nodeH * 0.5f, nodeW, nodeH);
                    var rightNode = new RectangleF(stageRect.Right - padIn - nodeW, midY - nodeH * 0.5f, nodeW, nodeH);

                    PointF p0 = new PointF(leftNode.Right, leftNode.Y + leftNode.Height * 0.5f);
                    PointF p1 = new PointF(rightNode.Left, rightNode.Y + rightNode.Height * 0.5f);
                    float span = Math.Max(26f * scale, (p1.X - p0.X) * 0.46f);
                    PointF c1 = new PointF(p0.X + span, p0.Y);
                    PointF c2 = new PointF(p1.X - span, p1.Y);
                    // Smooth ease-in-out progress so signal glides calmly from LOCAL -> HOST
                    float easedT = pulsePhase < 0.5f
                        ? (2f * pulsePhase * pulsePhase)
                        : (1f - 2f * (1f - pulsePhase) * (1f - pulsePhase));
                    PointF pulsePt = EvaluateElasticBezierPoint(p0, p1, easedT);

                    PointF targetAttractor = pointerInStage
                        ? pointerPos
                        : (errorState ? new PointF(stageRect.X + stageRect.Width * 0.5f, midY) : pulsePt);
                    if (!attractorReady)
                    {
                        attractorPos = targetAttractor;
                        attractorReady = true;
                    }
                    else
                    {
                        float lerp = pointerInStage ? 0.30f : 0.24f;
                        attractorPos = new PointF(
                            attractorPos.X + (targetAttractor.X - attractorPos.X) * lerp,
                            attractorPos.Y + (targetAttractor.Y - attractorPos.Y) * lerp);
                    }

                    // 1. Minimalist Monochrome Micro-Dot Field (subtle warm-gray dots gently darkening to charcoal)
                    const int cols = 17;
                    const int rows = 5;
                    float gridPadX = 12f * scale;
                    float gridPadY = 10f * scale;
                    float stepX = (stageRect.Width - gridPadX * 2f) / (cols - 1);
                    float stepY = (stageRect.Height - gridPadY * 2f) / (rows - 1);
                    float sigma = Math.Max(32f * scale, stageRect.Width * 0.12f);
                    float pushMax = 3.8f * scale;
                    float baseDotR = 0.95f * scale;

                    using (var dotBrush = new SolidBrush(Color.White))
                    {
                        for (int r = 0; r < rows; r++)
                        {
                            float gy = stageRect.Y + gridPadY + r * stepY;
                            for (int c = 0; c < cols; c++)
                            {
                                float gx = stageRect.X + gridPadX + c * stepX;
                                float ox, oy, weight;
                                PrivacyWallpaper.ComputeMagneticDotDisplacement(
                                    gx, gy, attractorPos.X, attractorPos.Y, sigma, pushMax,
                                    out ox, out oy, out weight);
                                if (errorState && !pointerInStage) weight *= 0.25f;

                                float radius = baseDotR * (1f + 0.95f * weight);
                                int dr = (int)Math.Round(198f - 172f * weight);
                                int dg = (int)Math.Round(190f - 164f * weight);
                                int db = (int)Math.Round(172f - 146f * weight);
                                int alpha = (int)Math.Round(110f + 115f * weight);
                                dotBrush.Color = Color.FromArgb(Math.Max(0, Math.Min(255, alpha)), dr, dg, db);
                                g.FillEllipse(dotBrush, ox - radius, oy - radius, radius * 2f, radius * 2f);
                            }
                        }
                    }

                    // 2. Crisp Monochrome Link Track
                    using (var bezPath = new GraphicsPath())
                    {
                        bezPath.AddBezier(p0, c1, c2, p1);
                        using (var wirePen = new Pen(errorState ? Color.FromArgb(145, Theme.AlertDot) : Theme.StrokeStrong, 1.35f * scale))
                        {
                            wirePen.DashStyle = errorState ? DashStyle.Dash : DashStyle.Dot;
                            g.DrawPath(wirePen, bezPath);
                        }
                    }

                    // 3. 60fps 3D 骨骼奶牛猫从本机奔跑跃向远端主机（四拍驰骋脊柱伸展 + 爪印尘埃 + 到达涟漪）
                    if (!errorState)
                    {
                        DrawRunningCowCat(g, p0, p1, easedT, pulsePhase, inkColor);
                    }
                    else
                    {
                        PointF midPt = EvaluateElasticBezierPoint(p0, p1, 0.5f);
                        CowCat3DAnimator.DrawSittingIdleCowCat(g, new PointF(midPt.X, midPt.Y + 8f * scale), 22f * scale, animSec, false, -5f, 0.88f);
                    }

                    // 4. Clean Pure-White Minimalist Node Cards (LOCAL -> HOST)
                    DrawLinkNodeCard(g, leftNode, "LOCAL", "本机主控", true, inkColor);
                    DrawLinkNodeCard(g, rightNode, warnTone ? "RECONNECT" : "HOST", hostNodeLabel, false, statusDotColor);

                    float portGlow0 = errorState ? 0.15f : Math.Max(0.2f, 1f - Math.Abs(easedT) * 4.5f);
                    float portGlow1 = errorState ? 0.15f : Math.Max(0.2f, 1f - Math.Abs(1f - easedT) * 4.5f);
                    DrawLinkPort(g, p0, inkColor, portGlow0);
                    DrawLinkPort(g, p1, statusDotColor, portGlow1);
                    if (!errorState && easedT > 0.80f)
                    {
                        // Adapted from https://github.com/guanmo-ai/ui-moments (MIT License) — gallery/originals/visual.html (Ripple Pad arrival ring)
                        float arrT = (easedT - 0.80f) / 0.20f;
                        float ringR = (5f + 12f * arrT) * scale;
                        int ringAlpha = (int)Math.Round(120f * (1f - arrT));
                        if (ringAlpha > 2)
                        {
                            using (var rp = new Pen(Color.FromArgb(ringAlpha, statusDotColor), 1.4f * scale))
                                g.DrawEllipse(rp, p1.X - ringR, p1.Y - ringR, ringR * 2f, ringR * 2f);
                        }
                    }

                    // 5. Minimalist monochrome encrypted link caption
                    string footLabel = errorState
                        ? "LINK INTERRUPTED  ·  点击重试或返回设备列表"
                        : (warnTone ? "ADAPTIVE ROUTE  ·  多路探测与加密重连" : "BOBO 6.2  ·  AES-128-GCM ENCRYPTED");
                    using (var footBr = new SolidBrush(Theme.Muted))
                    {
                        g.DrawString(footLabel, CachedFootFont, footBr,
                            new RectangleF(stageRect.X + 8f * scale, stageRect.Bottom - 16f * scale, stageRect.Width - 16f * scale, 13f * scale), CachedCenterFmt);
                    }

                    g.Restore(clipSave);

                    using (var borderPen = new Pen(stageBorder, 1f))
                        g.DrawPath(borderPen, stagePath);
                }
            }

            private void DrawRunningCowCat(Graphics g, PointF p0, PointF p1, float t, float rawPhase, Color inkColor)
            {
                float tSec = UiTransition.AreAnimationsEnabled() ? (float)animClock.Elapsed.TotalSeconds : (rawPhase * 2.25f);
                CowCat3DAnimator.DrawGallopingCowCat(g, p0, p1, t, tSec, scale, inkColor, 1f);
            }

            private void DrawLinkNodeCard(Graphics g, RectangleF rect, string microLabel, string nameLabel, bool isLeft, Color dotColor)
            {
                float r = 9f * scale;
                // Subtle soft drop line under white minimalist card
                var shadowRect = new RectangleF(rect.X, rect.Y + 1.5f * scale, rect.Width, rect.Height);
                using (var sp = Theme.Round(shadowRect, r))
                using (var sbr = new SolidBrush(Color.FromArgb(14, 26, 24, 21)))
                    g.FillPath(sbr, sp);

                using (var p = Theme.Round(rect, r))
                using (var fill = new SolidBrush(Theme.Paper))
                using (var bd = new Pen(Theme.StrokeStrong, 1f))
                {
                    g.FillPath(fill, p);
                    g.DrawPath(bd, p);
                }

                float pad = 10f * scale;
                using (var microBr = new SolidBrush(Theme.Muted))
                using (var nameBr = new SolidBrush(Theme.Ink))
                {
                    float dotR = 2.3f * scale;
                    float dotX = rect.X + pad;
                    float dotY = rect.Y + 10.5f * scale;
                    using (var dotBr = new SolidBrush(isLeft ? Theme.Ink : dotColor))
                        g.FillEllipse(dotBr, dotX, dotY - dotR, dotR * 2f, dotR * 2f);

                    g.DrawString(microLabel, CachedMicroFont, microBr,
                        new RectangleF(dotX + dotR * 2f + 5f * scale, rect.Y + 5.5f * scale, rect.Width - pad * 2f - 10f * scale, 13f * scale), CachedLeftFmt);
                    g.DrawString(nameLabel, CachedNodeNameFont, nameBr,
                        new RectangleF(rect.X + pad, rect.Y + 19.5f * scale, rect.Width - pad * 2f, 20f * scale), CachedLeftFmt);
                }
            }

            private void DrawLinkPort(Graphics g, PointF pt, Color accent, float glow)
            {
                float outerR = 3.8f * scale;
                float innerR = 1.9f * scale;
                using (var halo = new SolidBrush(Color.FromArgb((int)Math.Round(34f * glow), accent)))
                using (var ring = new SolidBrush(Theme.Paper))
                using (var ringBd = new Pen(Theme.StrokeStrong, 1f))
                using (var core = new SolidBrush(Color.FromArgb((int)Math.Round(165f + 90f * glow), accent)))
                {
                    float hr = outerR + 2.5f * scale * glow;
                    g.FillEllipse(halo, pt.X - hr, pt.Y - hr, hr * 2f, hr * 2f);
                    g.FillEllipse(ring, pt.X - outerR, pt.Y - outerR, outerR * 2f, outerR * 2f);
                    g.DrawEllipse(ringBd, pt.X - outerR, pt.Y - outerR, outerR * 2f, outerR * 2f);
                    g.FillEllipse(core, pt.X - innerR, pt.Y - innerR, innerR * 2f, innerR * 2f);
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                g.Clear(Theme.Paper);
                Theme.Surface(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f),
                    16f * scale, Theme.Paper, Theme.StrokeStrong);

                int padX = (int)Math.Round(28 * scale);
                int topY = (int)Math.Round(22 * scale);
                int logoSize = (int)Math.Round(40 * scale);

                // 1. Header Row: 透明抠图奶牛猫站立标识 + Title + Mode Pill
                Theme.DrawBrandCatCutout(g, new RectangleF(padX, topY, logoSize, logoSize), false, true);

                int textX = padX + logoSize + (int)Math.Round(14 * scale);
                int textW = Width - textX - padX;
                {
                    using (var tb = new SolidBrush(Theme.Ink))
                        g.DrawString(titleText, CachedTitleFont, tb, new RectangleF(textX, topY, textW, 25f * scale), CachedLeftFmt);

                    string subtitlePill = string.IsNullOrEmpty(modeTag) ? "BoBo 6.2 原生 D3D11VA 硬解" : ("原生 D3D11VA 硬解  ·  " + modeTag);
                    using (var mb = new SolidBrush(Theme.Muted))
                        g.DrawString(subtitlePill, CachedTagFont, mb, new RectangleF(textX, topY + 24f * scale, textW, 18f * scale), CachedLeftFmt);

                    // 2. Optical Elastic Bezier Node Flow + Magnetic Micro-Dot Vector Stage
                    int progW = Width - padX * 2;
                    int stageY = topY + logoSize + (int)Math.Round(12 * scale);
                    int stageH = (int)Math.Round(106 * scale);
                    var stageRect = new RectangleF(padX, stageY, progW, stageH);
                    DrawOpticalLinkStage(g, stageRect);

                    int detailY = stageY + stageH + (int)Math.Round(10 * scale);
                    using (var db = new SolidBrush(errorState ? Theme.Alert : Theme.BodyInk))
                        g.DrawString(detailText, CachedDetailFont, db, new RectangleF(padX, detailY, progW, 36f * scale));

                    // 3. Clean Shortcuts Quick-Tips Box
                    int tipY = detailY + (int)Math.Round(38 * scale);
                    int tipH = (int)Math.Round(46 * scale);
                    var tipBox = new RectangleF(padX, tipY, progW, tipH);
                    using (var boxP = Theme.Round(tipBox, 10f * scale))
                    using (var boxBg = new SolidBrush(Theme.SurfaceSubtle))
                    using (var boxBd = new Pen(Theme.Stroke, 1f))
                    {
                        g.FillPath(boxBg, boxP);
                        g.DrawPath(boxBd, boxP);
                    }

                    string[,] tips = new string[,]
                    {
                        { "Ctrl+Alt", "释放鼠标" },
                        { "Ctrl+Alt+F", "全屏切换" },
                        { "Ctrl+Alt+Shift+Q", "立即断开" }
                    };
                    float colW = tipBox.Width / 3f;
                    using (var keyBg = new SolidBrush(Theme.Paper))
                    using (var keyBd = new Pen(Theme.StrokeStrong, 1f))
                    using (var keyBr = new SolidBrush(Theme.Accent))
                    using (var descBr = new SolidBrush(Theme.BodyInk))
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            float cx = tipBox.X + colW * i + colW * 0.5f;
                            var kRect = new RectangleF(cx - colW * 0.42f, tipBox.Y + 6f * scale, colW * 0.84f, 18f * scale);
                            using (var kp = Theme.Round(kRect, 5f * scale))
                            {
                                g.FillPath(keyBg, kp);
                                g.DrawPath(keyBd, kp);
                            }
                            g.DrawString(tips[i, 0], CachedTipKeyFont, keyBr, kRect, CachedCenterFmt);
                            g.DrawString(tips[i, 1], CachedTipDescFont, descBr,
                                new RectangleF(tipBox.X + colW * i, tipBox.Y + 25f * scale, colW, 18f * scale), CachedCenterFmt);
                        }
                    }

                    // Bottom left hint
                    using (var hb = new SolidBrush(Theme.Muted))
                        g.DrawString("全屏模式支持拖动四边贴边悬浮球打开控制中心", CachedTipTitleFont, hb,
                            new RectangleF(padX, Height - 42f * scale, progW - 150f * scale, 22f * scale), CachedLeftFmt);
                }
            }
        }

        internal static string FormatByteSize(long bytes)
        {
            if (bytes < 0) bytes = 0;
            if (bytes < 1024L) return bytes + " B";
            if (bytes < 1024L * 1024L) return (bytes / 1024.0).ToString("F1", CultureInfo.InvariantCulture) + " KB";
            if (bytes < 1024L * 1024L * 1024L) return (bytes / (1024.0 * 1024.0)).ToString("F1", CultureInfo.InvariantCulture) + " MB";
            return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("F2", CultureInfo.InvariantCulture) + " GB";
        }

        internal static string FormatTransferSpeed(double bytesPerSec)
        {
            if (bytesPerSec < 1024.0) return "准备中";
            if (bytesPerSec < 1024.0 * 1024.0) return (bytesPerSec / 1024.0).ToString("F0", CultureInfo.InvariantCulture) + " KB/s";
            return (bytesPerSec / (1024.0 * 1024.0)).ToString("F1", CultureInfo.InvariantCulture) + " MB/s";
        }

        internal static string FormatEtaSeconds(double sec)
        {
            if (double.IsNaN(sec) || double.IsInfinity(sec) || sec <= 0.5) return "<1s";
            int total = (int)Math.Ceiling(sec);
            if (total < 60) return total + "s";
            int mins = total / 60;
            int rem = total % 60;
            return mins + "m" + (rem > 0 ? (rem + "s") : "");
        }

        internal static bool TestFrostedOverlaysSmoke()
        {
            using (var toast = new StreamHintToast())
            using (var hud = new NativeHudOverlay())
            using (var weak = new WeakNetworkBanner(null, null))
            using (var xfer = new FileTransferOverlayCard(null))
            {
                var sample = new NativeStreamStats
                {
                    Width = 2560,
                    Height = 1440,
                    Fps = 144.0,
                    DecodedFps = 144.0,
                    Codec = "H.265",
                    Transport = "UDP",
                    Decoder = "D3D11VA",
                    RttMs = 12.0,
                    JitterMs = 1.5,
                    TargetBitrateKbps = 45000,
                    EncoderBitrateKbps = 45000,
                    MeasuredRecvKbps = 38500,
                    QueueWaitMs = 0.4,
                    DecodeMs = 0.9,
                    RenderMs = 0.6,
                    FrameTotalMs = 1.9,
                    QueueDepth = 1
                };
                hud.UpdateStats(sample, "1440p144");
                hud.SyncTheme();
                toast.SyncTheme();
                weak.UpdateAdvisory("网络丢包 8.5% · 建议降质保流畅");
                weak.SyncTheme();
                xfer.PrepareLayoutForTest("发送 demo.zip", "54.2 MB/s · 256.0 MB / 512.0 MB · 剩余 5s", 0.5f);
                xfer.SyncTheme();
                return hud.Width >= 320 && hud.Height >= 60 && weak.Width >= 240 && weak.Height >= 40
                    && xfer.Width >= 260 && xfer.Height >= 64;
            }
        }

        internal static bool TestV781PopOverlaysAndZeroIdleRepaint(out string detail)
        {
            // 1. Multi-line long error toast (zero ellipsis truncation) + deduplication + zero idle repaint
            bool toastMultiOk = false;
            bool toastZeroIdleOk = false;
            bool toastDedupOk = false;
            bool prevAnim = UiTransition.AreAnimationsEnabled();
            try
            {
                // Test static hold path directly (animations off => instant phase 2, fadeTimer STOPPED!)
                using (var toast = new StreamHintToast())
                {
                    var hostRect = new Rectangle(0, 0, 960, 640);
                    string longErr = "防窥未开启：被控端未能创建物理防窥遮罩（可能处于锁屏、UAC 安全桌面或受限权限状态，请先安装并启动 BoBo 锁屏系统服务后重试）。";
                    toast.ShowHint(longErr, hostRect, null, 1.0f);
                    toastMultiOk = toast.IsMultiLine && toast.Height >= 56 && toast.Width <= 580;
                    // Force hold verification even if animations were on by stepping fadeTimer if needed
                    int guard = 0;
                    while (!toast.IsHoldingStatic && guard++ < 20)
                    {
                        var tickM = typeof(StreamHintToast).GetMethod("TickFade", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                        if (tickM != null) tickM.Invoke(toast, null);
                    }
                    int countAtHold = toast.LayeredPresentCount;
                    toastZeroIdleOk = toast.IsHoldingStatic;
                    // Duplicate message during static hold must NOT trigger redundant layered re-present!
                    toast.ShowHint(longErr, hostRect, null, 1.0f);
                    toastDedupOk = toast.LayeredPresentCount == countAtHold && toast.IsHoldingStatic;
                    toast.Hide();
                }

                // 2. File transfer card 6-stage + per-file batch outcome + keyboard Retry/Dismiss + zero idle anim timer
                bool cardStagesOk = false;
                bool cardKeyboardRetryOk = false;
                bool cardZeroIdleOk = false;
                int retryClicks = 0;
                int dismissClicks = 0;
                using (var card = new FileTransferOverlayCard(null, delegate { retryClicks++; }, delegate { dismissClicks++; }))
                {
                    card.UpdateProgress(null, "等待对方批准 · report.pdf", "已发送传输请求，等待被控端确认…", 0f, BoBoFileTransferStage.WaitingApproval, null);
                    bool waitTitleOk = card.CurrentTitle.Contains("等待对方批准");
                    card.UpdateProgress(null, "对方正在校验 · report.pdf", "SHA-256 校验落盘中…", 0.99f, BoBoFileTransferStage.Verifying, null);
                    bool verTitleOk = card.CurrentTitle.Contains("对方正在校验");
                    var outcomes = new List<FileTransferItemOutcome>
                    {
                        new FileTransferItemOutcome { FileName = "a.pdf", Ok = true, StatusText = "已校验落盘" },
                        new FileTransferItemOutcome { FileName = "b.zip", Ok = false, StatusText = "已取消 · 远端未落盘" }
                    };
                    card.ShowFinished(null, false, "部分完成（1/2）", "失败 1 项", outcomes, 1, null);
                    cardStagesOk = waitTitleOk && verTitleOk && card.RetryableFailedCount == 1 && card.Height >= 110;
                    // Keyboard Enter on focused Retry button fires retryClicks; Escape dismisses and restores focus!
                    card.HandleKeyDown(Keys.Enter, false);
                    card.HandleKeyDown(Keys.Escape, false);
                    cardKeyboardRetryOk = retryClicks == 1 && dismissClicks == 1 && !card.Visible;
                    cardZeroIdleOk = !card.IsAnimTimerRunning;
                }

                // 3. Unified overlay coordinator: narrow 800x600 window + mixed-DPI 1.25x must produce ZERO overlap!
                Point hudP, weakP, fileP, toastP;
                var host800 = new Rectangle(1920, 0, 800, 600); // secondary monitor coordinates!
                var mon800 = new Rectangle(1920, 0, 1280, 720);
                ComputeNonOverlappingOverlayPositions(
                    host800, mon800, 1.25f,
                    new Size(420, 86), 8, true,
                    new Size(380, 54), 8, true,
                    new Size(380, 120), 8, true,
                    new Size(440, 74), 8, true,
                    out hudP, out weakP, out fileP, out toastP);
                var rHud = new Rectangle(hudP.X + 8, hudP.Y + 8, 404, 70);
                var rWeak = new Rectangle(weakP.X + 8, weakP.Y + 8, 364, 38);
                var rFile = new Rectangle(fileP.X + 8, fileP.Y + 8, 364, 104);
                var rToast = new Rectangle(toastP.X + 8, toastP.Y + 8, 424, 58);
                bool noOverlapOk = !rHud.IntersectsWith(rWeak) && !rHud.IntersectsWith(rToast)
                    && !rWeak.IntersectsWith(rToast) && !rWeak.IntersectsWith(rFile)
                    && !rFile.IntersectsWith(rToast)
                    && rHud.Left >= host800.Left && rWeak.Right <= host800.Right && rFile.Bottom <= host800.Bottom;

                detail = "multi=" + toastMultiOk + " zeroIdle=" + toastZeroIdleOk + " dedup=" + toastDedupOk
                    + " card=" + cardStagesOk + " kbRetry=" + cardKeyboardRetryOk + " cardIdle=" + cardZeroIdleOk
                    + " noOverlap=" + noOverlapOk;
                return toastMultiOk && toastZeroIdleOk && toastDedupOk && cardStagesOk && cardKeyboardRetryOk && cardZeroIdleOk && noOverlapOk;
            }
            catch (Exception ex)
            {
                detail = "ex=" + ex.Message;
                return false;
            }
        }

        internal static bool TestV782PacingWeakBannerAndMiniLayout(out string detail)
        {
            try
            {
                // 1. WeakNetworkBanner.ShowAnimated steady-state repeated calls MUST cause 0 redundant layered draws
                bool weakZeroRedrawOk = false;
                int beforeSteady = 0;
                int afterSteady = 0;
                using (var wb = new WeakNetworkBanner(null, null))
                {
                    wb.CreateControl();
                    wb.Location = new Point(-26000, -26000);
                    wb.UpdateAdvisory("网络延迟偏高 · 260ms");
                    wb.ShowAnimated(null);
                    if (!wb.IsFadeTimerRunning)
                    {
                        beforeSteady = wb.LayeredPresentCount;
                        for (int i = 0; i < 10; i++) wb.ShowAnimated(null);
                        afterSteady = wb.LayeredPresentCount;
                        weakZeroRedrawOk = (beforeSteady == 1 && afterSteady == 1);
                    }
                    else
                    {
                        wb.ForceSteadyVisibleForTest();
                        beforeSteady = wb.LayeredPresentCount;
                        for (int i = 0; i < 10; i++) wb.ShowAnimated(null);
                        afterSteady = wb.LayeredPresentCount;
                        weakZeroRedrawOk = (afterSteady == beforeSteady);
                    }
                }

                // 2. Compact 520x240 mini-window layout: compact single-line file card + folded weak-net + exclusion zones => 0 overlap!
                bool compactCardOk = false;
                Size compactFileSz;
                using (var fc = new FileTransferOverlayCard(null, null, null))
                {
                    fc.SetCompactMode(true);
                    fc.PrepareLayoutForTest("正在发送 report.pdf", "4.2 MB / 12.0 MB", 0.35f);
                    compactFileSz = fc.Size;
                    compactCardOk = fc.Height <= 60 && fc.Width <= 320;
                }
                Point h520, w520, f520, t520;
                var host520 = new Rectangle(100, 100, 520, 240);
                var mon1920 = new Rectangle(0, 0, 1920, 1080);
                var ccExcl = new Rectangle(108, 108, 140, 100);
                var ballExcl = new Rectangle(586, 150, 34, 34);
                ComputeNonOverlappingOverlayPositions(
                    host520, mon1920, 1.0f,
                    Size.Empty, 0, false,
                    new Size(220, 44), 6, true,
                    compactFileSz, 8, true,
                    new Size(220, 40), 6, true,
                    ccExcl, ballExcl,
                    out h520, out w520, out f520, out t520);
                var rw520 = new Rectangle(w520.X + 6, w520.Y + 6, 208, 32);
                var rf520 = new Rectangle(f520.X + 8, f520.Y + 8, compactFileSz.Width - 16, compactFileSz.Height - 16);
                var rt520 = new Rectangle(t520.X + 6, t520.Y + 6, 208, 28);
                bool mini520NoOverlapOk = !rw520.IntersectsWith(rf520) && !rw520.IntersectsWith(rt520) && !rf520.IntersectsWith(rt520)
                    && !rw520.IntersectsWith(ccExcl) && !rf520.IntersectsWith(ccExcl)
                    && !rw520.IntersectsWith(ballExcl) && !rf520.IntersectsWith(ballExcl)
                    && IsCompactViewportSize(520, 240, false);

                // 3. Truthful HUD formatting: static desktop power-save, DXGI displayed FPS + target/confirmed/local Hz + NV12 4:2:0 + P99 + 3-way drops
                var staticStats = new NativeStreamStats
                {
                    Fps = 0.0, DisplayedFps = 0.0, HasDxgiDisplayStats = true,
                    TargetFps = 240, ConfirmedHostFps = 144, LocalDisplayHz = 165,
                    Width = 2560, Height = 1440, Codec = "H.265", ChromaFormat = "NV12 4:2:0",
                    Transport = "UDP", Decoder = "D3D11VA"
                };
                string staticHdr = NativeHudOverlay.FormatHudHeaderLine(staticStats);
                bool staticHdrOk = staticHdr.Contains("静止省流") && staticHdr.Contains("目标240/确认144/本机165Hz")
                    && staticHdr.Contains("NV12 4:2:0") && !staticHdr.Contains("240.0 FPS");

                var activeStats = new NativeStreamStats
                {
                    Fps = 143.8, DisplayedFps = 141.2, HasDxgiDisplayStats = true,
                    TargetFps = 144, ConfirmedHostFps = 144, LocalDisplayHz = 144,
                    Width = 2560, Height = 1440, Codec = "H.265", ChromaFormat = "NV12 4:2:0",
                    FrameIntervalP99Ms = 11.4, DroppedIncompleteFrames = 2, DecodeDroppedFrames = 1,
                    PacingSkippedFrames = 3, DwmReplacedFrames = 4, StutterOver50Ms = 1
                };
                string activeHdr = NativeHudOverlay.FormatHudHeaderLine(activeStats);
                string activePipe = NativeHudOverlay.FormatHudPipelineLine(activeStats);
                bool activeHudOk = activeHdr.Contains("出画 141.2/提交 143.8 FPS") && activeHdr.Contains("NV12 4:2:0")
                    && activePipe.Contains("P99 11.4ms") && activePipe.Contains("丢帧 1/重置 0")
                    && activePipe.Contains("归因(网2/跳3/替4)") && activePipe.Contains(">50ms:1");

                detail = "weakRedraw=" + weakZeroRedrawOk + "(" + beforeSteady + "->" + afterSteady + ")"
                    + " compactCard=" + compactCardOk + "(" + compactFileSz.Width + "x" + compactFileSz.Height + ")"
                    + " mini520=" + mini520NoOverlapOk + " staticHud=" + staticHdrOk + " activeHud=" + activeHudOk;
                return weakZeroRedrawOk && compactCardOk && mini520NoOverlapOk && staticHdrOk && activeHudOk;
            }
            catch (Exception ex)
            {
                detail = "ex=" + ex.Message;
                return false;
            }
        }

        internal sealed class FileTransferItemOutcome
        {
            internal string FilePath = "";
            internal string FileName = "";
            internal bool Ok;
            internal string StatusText = "";
        }

        /// <summary>右下角 32 位抗锯齿磨砂玻璃实时文件传输进度卡（支持等待批准/发送/校验/停止确认六态、逐文件批量结果、重试失败、键盘焦点无障碍与静止零重绘）。</summary>
        private sealed class FileTransferOverlayCard : Form
        {
            private const int WsExToolWindow = 0x00000080;
            private const int WsExNoActivate = 0x08000000;
            private const int WsExTopMost = 0x00000008;
            private const int WsExLayered = 0x00080000;
            private const int WmMouseActivate = 0x0021;
            private const int MaNoActivate = 3;

            private readonly Action onCancel;
            private readonly Action onRetryFailed;
            private readonly Action onDismissed;
            private readonly System.Windows.Forms.Timer animTimer = new System.Windows.Forms.Timer { Interval = 16 };
            private readonly System.Windows.Forms.Timer holdTimer = new System.Windows.Forms.Timer { Interval = 3200 };
            private string titleText = "";
            private string subText = "";
            private float progress;
            private BoBoFileTransferStage stage = BoBoFileTransferStage.Connecting;
            private int finishState; // 0=active, 1=clean success, -1=failed/canceled/partial
            private bool stopping;
            private int retryableCount;
            private List<FileTransferItemOutcome> batchOutcomes = new List<FileTransferItemOutcome>();
            private float alpha;
            private bool fadingOut;
            private int hoverBtn;  // 0=none, 1=cancel/close, 2=retry
            private int pressBtn;  // 0=none, 1=cancel/close, 2=retry
            private int focusBtn;  // 0=none, 1=cancel/close, 2=retry
            private RectangleF cardRect;
            private RectangleF primaryBtnRect; // Cancel (active) or Close (finished)
            private RectangleF retryBtnRect;   // Retry Failed (finished with failures)
            private int shadowPadPx = 8;
            private bool compactMode;
            private bool compactExpanded;

            internal int ShadowPaddingPx { get { return shadowPadPx; } }
            internal void SetCompactMode(bool compact)
            {
                if (compactMode == compact) return;
                compactMode = compact;
                if (!compact) compactExpanded = false;
                RecalcSize();
                if (Visible && IsHandleCreated) RenderLayered();
            }
            internal bool HasKeyboardFocus { get { return Visible && focusBtn != 0; } }
            internal int LayeredPresentCount { get; private set; }
            internal bool IsAnimTimerRunning { get { return animTimer.Enabled; } }
            internal string CurrentTitle { get { return titleText; } }
            internal int RetryableFailedCount { get { return retryableCount; } }

            internal FileTransferOverlayCard(Action onCancel, Action onRetryFailed = null, Action onDismissed = null)
            {
                this.onCancel = onCancel;
                this.onRetryFailed = onRetryFailed;
                this.onDismissed = onDismissed;
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                DoubleBuffered = true;
                AccessibleName = "文件传输状态卡片";
                AccessibleRole = AccessibleRole.Alert;
                animTimer.Tick += delegate { TickAnim(); };
                holdTimer.Tick += delegate
                {
                    holdTimer.Stop();
                    if (IsDisposed || !Visible || finishState != 1 || retryableCount > 0) return;
                    if (!UiTransition.AreAnimationsEnabled())
                    {
                        HideAndNotify();
                        return;
                    }
                    fadingOut = true;
                    animTimer.Start();
                };
                RecalcSize();
            }

            protected override AccessibleObject CreateAccessibilityInstance()
            {
                return new FileCardAccessibleObject(this);
            }

            private sealed class FileCardAccessibleObject : ControlAccessibleObject
            {
                private readonly FileTransferOverlayCard owner;
                internal FileCardAccessibleObject(FileTransferOverlayCard owner) : base(owner) { this.owner = owner; }
                public override string Name { get { return string.IsNullOrEmpty(owner.titleText) ? "文件传输卡片" : owner.titleText; } }
                public override string Description { get { return owner.subText ?? ""; } }
                public override AccessibleRole Role { get { return AccessibleRole.Alert; } }
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= WsExToolWindow | WsExNoActivate | WsExTopMost | WsExLayered;
                    return cp;
                }
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WmMouseActivate)
                {
                    m.Result = new IntPtr(MaNoActivate);
                    return;
                }
                base.WndProc(ref m);
            }

            internal void PrepareLayoutForTest(string title, string sub, float ratio)
            {
                titleText = title ?? "";
                subText = sub ?? "";
                progress = Math.Max(0f, Math.Min(1f, ratio));
                stage = BoBoFileTransferStage.Sending;
                finishState = 0;
                stopping = false;
                retryableCount = 0;
                batchOutcomes = new List<FileTransferItemOutcome>();
                alpha = 1f;
                RecalcSize();
            }

            internal void UpdateProgress(Form owner, string title, string sub, float ratio, BoBoFileTransferStage curStage, Action reposition)
            {
                if (IsDisposed) return;
                holdTimer.Stop();
                titleText = title ?? "";
                subText = sub ?? "";
                progress = Math.Max(0f, Math.Min(1f, ratio));
                stage = curStage;
                stopping = (curStage == BoBoFileTransferStage.Stopping);
                finishState = 0;
                retryableCount = 0;
                batchOutcomes = new List<FileTransferItemOutcome>();
                fadingOut = false;
                AccessibleDescription = titleText + " " + subText;
                RecalcSize();
                EnsureShown(owner, reposition);
                RenderLayered();
            }

            internal void ShowStopping(Form owner, string title, string sub, Action reposition)
            {
                UpdateProgress(owner, title, sub, progress, BoBoFileTransferStage.Stopping, reposition);
            }

            internal void ShowFinished(Form owner, bool ok, string title, string summary, List<FileTransferItemOutcome> outcomes, int failedRetryCount, Action reposition)
            {
                if (IsDisposed) return;
                holdTimer.Stop();
                titleText = string.IsNullOrEmpty(title) ? (ok ? "已校验落盘" : "传输已结束") : title;
                subText = summary ?? "";
                progress = ok ? 1f : progress;
                stage = ok ? BoBoFileTransferStage.Saved : BoBoFileTransferStage.Failed;
                finishState = ok ? 1 : -1;
                stopping = false;
                retryableCount = Math.Max(0, failedRetryCount);
                batchOutcomes = outcomes != null ? new List<FileTransferItemOutcome>(outcomes) : new List<FileTransferItemOutcome>();
                fadingOut = false;
                hoverBtn = 0;
                pressBtn = 0;
                focusBtn = retryableCount > 0 ? 2 : 1;
                AccessibleDescription = titleText + " " + subText;
                RecalcSize();
                EnsureShown(owner, reposition);
                RenderLayered();
                // Zero idle repaint: clean single/batch success uses a single one-shot hold timer; failures stay pinned until dismissed or retried!
                if (ok && retryableCount == 0 && batchOutcomes.Count <= 1)
                {
                    holdTimer.Interval = 3200;
                    holdTimer.Start();
                }
            }

            internal void DismissByKeyboard()
            {
                if (IsDisposed || !Visible) return;
                holdTimer.Stop();
                animTimer.Stop();
                HideAndNotify();
            }

            internal bool HandleKeyDown(Keys code, bool shift)
            {
                if (IsDisposed || !Visible) return false;
                if (code == Keys.Escape)
                {
                    if (finishState == 0)
                    {
                        if (!stopping && onCancel != null) onCancel();
                    }
                    else
                    {
                        DismissByKeyboard();
                    }
                    return true;
                }
                if (code == Keys.Tab || code == Keys.Left || code == Keys.Right)
                {
                    if (finishState != 0 && retryableCount > 0)
                    {
                        focusBtn = (focusBtn == 2) ? 1 : 2;
                    }
                    else
                    {
                        focusBtn = 1;
                    }
                    if (IsHandleCreated) RenderLayered();
                    return true;
                }
                if (code == Keys.Enter || code == Keys.Space)
                {
                    InvokeButton(focusBtn == 0 ? (finishState != 0 && retryableCount > 0 ? 2 : 1) : focusBtn);
                    return true;
                }
                return false;
            }

            private void InvokeButton(int which)
            {
                if (which == 1)
                {
                    if (finishState == 0)
                    {
                        if (!stopping && onCancel != null) onCancel();
                    }
                    else
                    {
                        DismissByKeyboard();
                    }
                }
                else if (which == 2 && finishState != 0 && retryableCount > 0)
                {
                    if (onRetryFailed != null) onRetryFailed();
                }
            }

            private void HideAndNotify()
            {
                fadingOut = false;
                focusBtn = 0;
                hoverBtn = 0;
                pressBtn = 0;
                Hide();
                if (onDismissed != null) { try { onDismissed(); } catch { } }
            }

            internal void SyncTheme()
            {
                if (IsDisposed) return;
                RecalcSize();
                if (Visible && IsHandleCreated) RenderLayered();
            }

            private void EnsureShown(Form owner, Action reposition)
            {
                bool anim = UiTransition.AreAnimationsEnabled();
                if (!Visible)
                {
                    alpha = anim ? 0.12f : 1f;
                    if (owner != null && !owner.IsDisposed && owner.IsHandleCreated) Show(owner);
                    else Show();
                    if (reposition != null) reposition();
                    if (anim) animTimer.Start();
                }
                else
                {
                    if (alpha < 1f && !fadingOut) animTimer.Start();
                    if (reposition != null) reposition();
                }
            }

            private void RecalcSize()
            {
                float s = Theme.GetDpiScale(this);
                shadowPadPx = Math.Max(6, (int)Math.Round(8 * s));
                bool singleLine = compactMode && !compactExpanded && retryableCount == 0;
                if (singleLine)
                {
                    int cW = (int)Math.Round(268 * s);
                    int cH = (int)Math.Round(36 * s);
                    int tW = cW + shadowPadPx * 2;
                    int tH = cH + shadowPadPx * 2;
                    cardRect = new RectangleF(shadowPadPx, shadowPadPx, cW, cH);
                    float bH = 22f * s;
                    float cBtnW = (finishState == 0 && stopping) ? 54f * s : 44f * s;
                    primaryBtnRect = new RectangleF(cardRect.Right - 8f * s - cBtnW, cardRect.Y + (cardRect.Height - bH) * 0.5f, cBtnW, bH);
                    retryBtnRect = RectangleF.Empty;
                    if (Width != tW || Height != tH) Size = new Size(tW, tH);
                    return;
                }
                int cardW = (int)Math.Round(364 * s);
                int visibleRows = (finishState != 0 && batchOutcomes != null && (batchOutcomes.Count > 1 || retryableCount > 0))
                    ? Math.Min(3, batchOutcomes.Count) + (batchOutcomes.Count > 3 ? 1 : 0)
                    : 0;
                int extraRowH = visibleRows > 0 ? (int)Math.Round((visibleRows * 18f + 10f) * s) : 0;
                int cardH = (int)Math.Round(78 * s) + extraRowH;
                int totalW = cardW + shadowPadPx * 2;
                int totalH = cardH + shadowPadPx * 2;
                cardRect = new RectangleF(shadowPadPx, shadowPadPx, cardW, cardH);

                float btnH = 22f * s;
                float closeW = (finishState == 0 && stopping) ? 58f * s : 48f * s;
                primaryBtnRect = new RectangleF(cardRect.Right - 12f * s - closeW, cardRect.Y + 11f * s, closeW, btnH);
                if (finishState != 0 && retryableCount > 0)
                {
                    float retryW = 76f * s;
                    retryBtnRect = new RectangleF(primaryBtnRect.Left - 6f * s - retryW, cardRect.Y + 11f * s, retryW, btnH);
                }
                else
                {
                    retryBtnRect = RectangleF.Empty;
                }
                if (Width != totalW || Height != totalH) Size = new Size(totalW, totalH);
            }

            private void TickAnim()
            {
                if (IsDisposed) { animTimer.Stop(); return; }
                if (fadingOut)
                {
                    alpha = Math.Max(0f, alpha - 0.14f);
                    if (alpha <= 0.01f)
                    {
                        animTimer.Stop();
                        HideAndNotify();
                        return;
                    }
                    if (IsHandleCreated) RenderLayered();
                }
                else if (alpha < 1f)
                {
                    alpha = Math.Min(1f, alpha + 0.22f);
                    if (IsHandleCreated) RenderLayered();
                    if (alpha >= 0.999f) animTimer.Stop();
                }
                else
                {
                    animTimer.Stop();
                }
            }

            private int HitButton(Point pt)
            {
                if (finishState == 0)
                    return (!stopping && primaryBtnRect.Contains(pt)) ? 1 : 0;
                if (retryableCount > 0 && retryBtnRect.Contains(pt)) return 2;
                if (primaryBtnRect.Contains(pt)) return 1;
                return 0;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                int h = HitButton(e.Location);
                if (h != hoverBtn)
                {
                    hoverBtn = h;
                    Cursor = h != 0 ? Cursors.Hand : Cursors.Default;
                    if (Visible && IsHandleCreated) RenderLayered();
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (hoverBtn != 0 || pressBtn != 0)
                {
                    hoverBtn = 0;
                    pressBtn = 0;
                    Cursor = Cursors.Default;
                    if (Visible && IsHandleCreated) RenderLayered();
                }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                int h = HitButton(e.Location);
                if (h != 0)
                {
                    pressBtn = h;
                    focusBtn = h;
                    Capture = true;
                    if (Visible && IsHandleCreated) RenderLayered();
                }
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (e.Button != MouseButtons.Left) return;
                int armed = pressBtn;
                pressBtn = 0;
                Capture = false;
                int hit = HitButton(e.Location);
                if (Visible && IsHandleCreated) RenderLayered();
                if (armed != 0 && armed == hit)
                {
                    InvokeButton(armed);
                }
                else if (armed == 0 && hit == 0 && compactMode && cardRect.Contains(e.Location))
                {
                    // Compact single-line strip: click card body to expand/collapse detailed status on demand
                    compactExpanded = !compactExpanded;
                    RecalcSize();
                    if (Visible && IsHandleCreated) RenderLayered();
                }
            }

            private void RenderLayered()
            {
                if (IsDisposed || !IsHandleCreated || Width <= 0 || Height <= 0) return;
                float s = Theme.GetDpiScale(this);
                using (var bmp = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);

                    LayeredGlassHost.PaintFrostedPanel(g, cardRect, 12f * s, s);

                    bool singleLine = compactMode && !compactExpanded && retryableCount == 0;
                    float padX = singleLine ? 10f * s : 13f * s;
                    float dotD = 7.5f * s;
                    float dotY = singleLine ? (cardRect.Y + (cardRect.Height - dotD) * 0.5f) : (cardRect.Y + 18f * s);
                    Color dotCol = finishState > 0
                        ? Theme.SuccessDot
                        : (finishState < 0 || stage == BoBoFileTransferStage.Stopping || stage == BoBoFileTransferStage.WaitingApproval
                            ? Theme.WarningDot
                            : Theme.Accent);
                    using (var halo = new SolidBrush(Color.FromArgb(46, dotCol)))
                        g.FillEllipse(halo, cardRect.X + padX - 2.5f * s, dotY - 2.5f * s, dotD + 5f * s, dotD + 5f * s);
                    using (var dotB = new SolidBrush(dotCol))
                        g.FillEllipse(dotB, cardRect.X + padX, dotY, dotD, dotD);

                    float titleX = cardRect.X + padX + dotD + 8f * s;
                    float rightLim = (!retryBtnRect.IsEmpty ? retryBtnRect.Left : primaryBtnRect.Left) - 8f * s;
                    string pctLabel = (finishState == 0 && stage == BoBoFileTransferStage.Sending)
                        ? (" · " + Math.Min(99, (int)Math.Round(progress * 100f)) + "%")
                        : (stage == BoBoFileTransferStage.Verifying ? " · 99%" : "");
                    var titleRect = singleLine
                        ? new RectangleF(titleX, cardRect.Y + 4f * s, Math.Max(40f, rightLim - titleX), 21f * s)
                        : new RectangleF(titleX, cardRect.Y + 11f * s, Math.Max(40f, rightLim - titleX), 20f * s);
                    using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center })
                    using (var titleBrush = new SolidBrush(Theme.Ink))
                    using (var subBrush = new SolidBrush(Theme.Muted))
                    using (var okBrush = new SolidBrush(Theme.Success))
                    using (var warnBrush = new SolidBrush(Theme.Warning))
                    {
                        g.DrawString(titleText + pctLabel, singleLine ? Theme.GetFont(Theme.TextSize.Small) : Theme.GetFont(Theme.TextSize.LabelBold), titleBrush, titleRect, sf);

                        float barY = singleLine ? (cardRect.Bottom - 6.5f * s) : (cardRect.Y + 37f * s);
                        float barH = singleLine ? Math.Max(2.5f, 3f * s) : Math.Max(4f, 4.5f * s);
                        var trackRect = singleLine
                            ? new RectangleF(titleX, barY, Math.Max(30f, rightLim - titleX), barH)
                            : new RectangleF(cardRect.X + padX, barY, cardRect.Width - padX * 2f, barH);
                        Theme.Surface(g, trackRect, barH * 0.5f, Theme.SwitchOffTrack, Color.Transparent);
                        float fillRatio = (stage == BoBoFileTransferStage.WaitingApproval || stage == BoBoFileTransferStage.Connecting)
                            ? 0.12f
                            : Math.Max(0f, Math.Min(1f, progress));
                        float fillW = trackRect.Width * fillRatio;
                        if (fillW > 1f)
                        {
                            var fillRect = new RectangleF(trackRect.X, trackRect.Y, Math.Max(barH, fillW), barH);
                            Theme.Surface(g, fillRect, barH * 0.5f, dotCol, Color.Transparent);
                        }

                        if (!singleLine)
                        {
                            var subRect = new RectangleF(cardRect.X + padX, cardRect.Y + 47f * s, cardRect.Width - padX * 2f, 20f * s);
                            g.DrawString(subText, Theme.GetFont(Theme.TextSize.Small), subBrush, subRect, sf);

                            // Per-file outcome summary list for multi-file or partial/failed transfers
                            if (finishState != 0 && batchOutcomes != null && (batchOutcomes.Count > 1 || retryableCount > 0))
                            {
                                float rowY = cardRect.Y + 72f * s;
                                int maxShow = Math.Min(3, batchOutcomes.Count);
                                Font rowFont = Theme.GetFont(Theme.TextSize.Small);
                                for (int i = 0; i < maxShow; i++)
                                {
                                    FileTransferItemOutcome item = batchOutcomes[i];
                                    string mark = item.Ok ? "✓ " : "✕ ";
                                    string line = mark + item.FileName + " · " + item.StatusText;
                                    var rr = new RectangleF(cardRect.X + padX, rowY + i * 18f * s, cardRect.Width - padX * 2f, 17f * s);
                                    g.DrawString(line, rowFont, item.Ok ? okBrush : warnBrush, rr, sf);
                                }
                                if (batchOutcomes.Count > 3)
                                {
                                    var moreR = new RectangleF(cardRect.X + padX, rowY + 3 * 18f * s, cardRect.Width - padX * 2f, 17f * s);
                                    g.DrawString("…其余 " + (batchOutcomes.Count - 3) + " 项已记录（可点「重试失败」重发未落盘项）", rowFont, subBrush, moreR, sf);
                                }
                            }
                        }
                    }

                    // Primary button: Cancel / Stopping (active) or Close (finished)
                    string pLabel = finishState == 0 ? (stopping ? "停止中" : "取消") : "关闭";
                    bool pEnabled = !(finishState == 0 && stopping);
                    Color pBg = !pEnabled
                        ? Theme.SurfaceSubtle
                        : (pressBtn == 1 ? Theme.AlertLight : (hoverBtn == 1 ? Theme.NavHover : Theme.SurfaceSubtle));
                    Color pBorder = focusBtn == 1 ? Theme.Accent : (hoverBtn == 1 && pEnabled ? Theme.AlertBorder : Theme.Stroke);
                    Color pFg = !pEnabled ? Theme.Muted : (hoverBtn == 1 && finishState == 0 ? Theme.Alert : Theme.BodyInk);
                    Theme.Surface(g, primaryBtnRect, primaryBtnRect.Height * 0.5f, pBg, pBorder, focusBtn == 1 ? 1.6f : 1f);
                    using (var cf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                    using (var cb = new SolidBrush(pFg))
                        g.DrawString(pLabel, Theme.GetFont(Theme.TextSize.Small), cb, primaryBtnRect, cf);

                    // Retry Failed button when finished with failed/cancelled items
                    if (!retryBtnRect.IsEmpty && finishState != 0 && retryableCount > 0)
                    {
                        Color rBg = pressBtn == 2 ? Theme.AccentPressed : (hoverBtn == 2 ? Theme.AccentHover : Theme.Accent);
                        Color rBorder = focusBtn == 2 ? Theme.Ink : Color.Transparent;
                        Theme.Surface(g, retryBtnRect, retryBtnRect.Height * 0.5f, rBg, rBorder, focusBtn == 2 ? 1.6f : 0f);
                        using (var cf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                        using (var rb = new SolidBrush(Theme.Paper))
                            g.DrawString("重试失败(" + retryableCount + ")", Theme.GetFont(Theme.TextSize.Small), rb, retryBtnRect, cf);
                    }

                    byte a = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(alpha * 255f)));
                    LayeredGlassHost.Present(Handle, bmp, a);
                    LayeredPresentCount++;
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    try { animTimer.Stop(); animTimer.Dispose(); } catch { }
                    try { holdTimer.Stop(); holdTimer.Dispose(); } catch { }
                }
                base.Dispose(disposing);
            }
        }

        private sealed class TopBarTelemetryPill : Control
        {
            private const TextFormatFlags SingleText = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter;
            private float dpi;
            private string text = "";
            private int dotState;
            private bool hudActive;
            private bool hovered;

            internal TopBarTelemetryPill(float dpiScale)
            {
                dpi = Math.Max(1f, dpiScale);
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                DoubleBuffered = true;
                Cursor = Cursors.Hand;
                TabStop = false;
                Height = Math.Max(26, (int)Math.Round(27 * dpi));
                Width = (int)Math.Round(140 * dpi);
                Margin = new Padding(0, (int)Math.Round(2 * dpi), (int)Math.Round(8 * dpi), 0);
                AccessibleName = "实时遥测（点击切换性能监测浮层）";
            }

            internal void UpdateDpiScale(float nextDpi)
            {
                float clamped = Math.Max(1f, Math.Min(3f, nextDpi));
                if (Math.Abs(clamped - dpi) < 0.02f) return;
                dpi = clamped;
                Height = Math.Max(26, (int)Math.Round(27 * dpi));
                Margin = new Padding(0, (int)Math.Round(2 * dpi), (int)Math.Round(8 * dpi), 0);
                Font f = Theme.GetFont(Theme.TextSize.Small);
                Size sz = TextRenderer.MeasureText(text, f, new Size(520, Height), SingleText);
                Width = Math.Max((int)Math.Round(102 * dpi), Math.Min((int)Math.Round(390 * dpi), sz.Width + (int)Math.Round(34 * dpi)));
                Invalidate();
            }

            internal void UpdateTelemetry(string label, int state, bool hudOn)
            {
                string next = label ?? "";
                if (string.Equals(text, next, StringComparison.Ordinal) && dotState == state && hudActive == hudOn) return;
                text = next;
                dotState = state;
                hudActive = hudOn;
                Font f = Theme.GetFont(Theme.TextSize.Small);
                Size sz = TextRenderer.MeasureText(text, f, new Size(520, Height), SingleText);
                int wantW = Math.Max((int)Math.Round(102 * dpi), Math.Min((int)Math.Round(390 * dpi), sz.Width + (int)Math.Round(34 * dpi)));
                if (Width != wantW) Width = wantW;
                Invalidate();
            }

            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                // Resolve opaque parent chrome color (NEVER clear to Color.Transparent which paints pitch-black corners!)
                Color hostChrome = Theme.ResolveSurface(this, Theme.ChromeBg);
                g.Clear(hostChrome);

                var pillRect = new RectangleF(1.0f, 1.0f, Math.Max(8f, Width - 2.2f), Math.Max(8f, Height - 2.6f));
                float r = pillRect.Height * 0.5f;

                // Subtle warm ambient lift shadow on the unified chrome bar
                var shRect = new RectangleF(pillRect.X + 0.4f, pillRect.Y + 1.1f * dpi, pillRect.Width - 0.8f, pillRect.Height);
                using (var shPath = Theme.Round(shRect, r))
                using (var shBr = new SolidBrush(Color.FromArgb(hovered ? 26 : 16, 36, 32, 26)))
                    g.FillPath(shBr, shPath);

                // Frosted sandblasted quartz glass body gradient
                Color topTone = hudActive
                    ? Color.FromArgb(250, 246, 236)
                    : (hovered ? Color.FromArgb(253, 251, 246) : Color.FromArgb(249, 246, 238));
                Color botTone = hudActive
                    ? Color.FromArgb(236, 229, 214)
                    : (hovered ? Color.FromArgb(242, 237, 226) : Color.FromArgb(236, 231, 219));

                using (var pillPath = Theme.Round(pillRect, r))
                {
                    using (var glassGrad = new LinearGradientBrush(pillRect, topTone, botTone, LinearGradientMode.Vertical))
                        g.FillPath(glassGrad, pillPath);

                    // Clipped sandblasted glass micro-grain + delicate top translucent quartz sheen
                    GraphicsState clipSave = g.Save();
                    g.SetClip(pillPath);
                    Bitmap noise = Theme.GetFrostedNoiseBitmap();
                    if (noise != null)
                    {
                        using (var tb = new TextureBrush(noise, WrapMode.Tile))
                            g.FillRectangle(tb, pillRect);
                    }
                    var sheenRect = new RectangleF(pillRect.X, pillRect.Y, pillRect.Width, pillRect.Height * 0.46f);
                    using (var sheenGrad = new LinearGradientBrush(sheenRect, Color.FromArgb(148, 255, 254, 250), Color.FromArgb(0, 255, 254, 250), LinearGradientMode.Vertical))
                        g.FillRectangle(sheenGrad, sheenRect);
                    g.Restore(clipSave);

                    // Dual Fresnel sand-glass rim (luminous warm-white upper edge + soft stone lower bevel, zero black edge)
                    using (var rimBrush = new LinearGradientBrush(pillRect, Color.White, Color.White, 125f))
                    {
                        var cb = new ColorBlend(3);
                        cb.Positions = new[] { 0f, 0.52f, 1f };
                        cb.Colors = new[]
                        {
                            Color.FromArgb(228, 255, 254, 250),
                            Color.FromArgb(135, 214, 206, 192),
                            Color.FromArgb(175, hudActive ? 148 : 186, hudActive ? 142 : 178, hudActive ? 130 : 164)
                        };
                        rimBrush.InterpolationColors = cb;
                        using (var rimPen = new Pen(rimBrush, 1.15f))
                            g.DrawPath(rimPen, pillPath);
                    }
                }

                float dotD = (float)Math.Round(6.5f * dpi);
                float dotX = (float)Math.Round(11 * dpi);
                float dotY = pillRect.Y + (pillRect.Height - dotD) * 0.5f;
                Color dotCol = dotState == 1 ? Theme.SuccessDot : (dotState == 2 ? Theme.WarningDot : Theme.Muted);
                using (var haloBr = new SolidBrush(Color.FromArgb(46, dotCol)))
                using (var dotBrush = new SolidBrush(dotCol))
                {
                    g.FillEllipse(haloBr, dotX - 2.2f * dpi, dotY - 2.2f * dpi, dotD + 4.4f * dpi, dotD + 4.4f * dpi);
                    g.FillEllipse(dotBrush, dotX, dotY, dotD, dotD);
                }

                int textLeft = (int)Math.Round(dotX + dotD + 7 * dpi);
                Rectangle textRect = new Rectangle(textLeft, (int)Math.Round(pillRect.Y), Math.Max(8, Width - textLeft - (int)Math.Round(11 * dpi)), (int)Math.Round(pillRect.Height));
                TextRenderer.DrawText(g, text, Theme.GetFont(Theme.TextSize.Small), textRect,
                    hudActive ? Theme.Ink : Theme.BodyInk, Color.Transparent, SingleText | TextFormatFlags.EndEllipsis);
            }
        }

        private static class LayeredGlassHost
        {
            private const byte AcSrcOver = 0x00;
            private const byte AcSrcAlpha = 0x01;
            private const int UlwAlpha = 0x02;

            [StructLayout(LayoutKind.Sequential)]
            private struct Pt { public int X; public int Y; }

            [StructLayout(LayoutKind.Sequential)]
            private struct Sz { public int Cx; public int Cy; }

            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            private struct Blend
            {
                public byte BlendOp;
                public byte BlendFlags;
                public byte SourceConstantAlpha;
                public byte AlphaFormat;
            }

            [DllImport("user32.dll", SetLastError = true)]
            private static extern bool UpdateLayeredWindow(
                IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, ref Sz psize,
                IntPtr hdcSrc, ref Pt pptSrc, int crKey, ref Blend pblend, int dwFlags);
            [DllImport("user32.dll", SetLastError = true)]
            private static extern IntPtr GetDC(IntPtr hWnd);
            [DllImport("user32.dll")]
            private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
            [DllImport("gdi32.dll", SetLastError = true)]
            private static extern IntPtr CreateCompatibleDC(IntPtr hDC);
            [DllImport("gdi32.dll", SetLastError = true)]
            private static extern bool DeleteDC(IntPtr hdc);
            [DllImport("gdi32.dll", SetLastError = true)]
            private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
            [DllImport("gdi32.dll", SetLastError = true)]
            private static extern bool DeleteObject(IntPtr hObject);

            internal static void Present(IntPtr hwnd, Bitmap bmp, byte sourceAlpha)
            {
                if (hwnd == IntPtr.Zero || bmp == null) return;
                IntPtr screenDc = GetDC(IntPtr.Zero);
                IntPtr memDc = CreateCompatibleDC(screenDc);
                IntPtr hBmp = IntPtr.Zero;
                IntPtr oldBmp = IntPtr.Zero;
                try
                {
                    hBmp = bmp.GetHbitmap(Color.FromArgb(0));
                    oldBmp = SelectObject(memDc, hBmp);
                    var size = new Sz { Cx = bmp.Width, Cy = bmp.Height };
                    var srcPt = new Pt { X = 0, Y = 0 };
                    var blend = new Blend
                    {
                        BlendOp = AcSrcOver,
                        BlendFlags = 0,
                        SourceConstantAlpha = sourceAlpha,
                        AlphaFormat = AcSrcAlpha
                    };
                    UpdateLayeredWindow(hwnd, screenDc, IntPtr.Zero, ref size, memDc, ref srcPt, 0, ref blend, UlwAlpha);
                }
                catch { }
                finally
                {
                    if (oldBmp != IntPtr.Zero) SelectObject(memDc, oldBmp);
                    if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
                    if (memDc != IntPtr.Zero) DeleteDC(memDc);
                    if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
                }
            }

            internal static void PaintFrostedPanel(Graphics g, RectangleF rect, float radius, float s)
            {
                Theme.DrawLiquidGlassCapsule(g, rect, radius, s, false, 0f);
            }
        }

        /// <summary>顶部/底部瞬时状态轻提示条（32 位分层抗锯齿磨砂玻璃，支持长错误自动多行换行不截断、去重合并、静止期严格零重绘）。</summary>
        private sealed class StreamHintToast : Form
        {
            private const int WsExTransparent = 0x00000020;
            private const int WsExToolWindow = 0x00000080;
            private const int WsExNoActivate = 0x08000000;
            private const int WsExTopMost = 0x00000008;
            private const int WsExLayered = 0x00080000;

            private readonly System.Windows.Forms.Timer fadeTimer = new System.Windows.Forms.Timer { Interval = 16 };
            private readonly System.Windows.Forms.Timer holdTimer = new System.Windows.Forms.Timer { Interval = 2600 };
            private int phase; // 0=idle, 1=fadingIn, 2=holdingStatic(0 repaints!), 3=fadingOut
            private float curAlpha;
            private float currentDpi = 1f;
            private string text = "";
            private bool multiLine;
            private RectangleF pillRect;
            private int shadowPadPx = 8;

            internal int ShadowPaddingPx { get { return shadowPadPx; } }
            internal int LayeredPresentCount { get; private set; }
            internal bool IsHoldingStatic { get { return phase == 2 && !fadeTimer.Enabled && holdTimer.Enabled; } }
            internal bool IsMultiLine { get { return multiLine; } }

            internal StreamHintToast()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                DoubleBuffered = true;
                AccessibleName = "状态提示条";
                AccessibleRole = AccessibleRole.Alert;
                fadeTimer.Tick += delegate { TickFade(); };
                holdTimer.Tick += delegate
                {
                    holdTimer.Stop();
                    if (IsDisposed || !Visible) return;
                    if (!UiTransition.AreAnimationsEnabled())
                    {
                        phase = 0;
                        Hide();
                        return;
                    }
                    phase = 3;
                    fadeTimer.Start();
                };
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= WsExTransparent | WsExToolWindow | WsExNoActivate | WsExTopMost | WsExLayered;
                    return cp;
                }
            }

            internal void SyncTheme()
            {
                if (IsDisposed || !Visible || !IsHandleCreated) return;
                RenderLayered(curAlpha > 0.01f ? curAlpha : 1f);
            }

            internal void ShowHint(string msg, Rectangle hostScreenRect, Form owner, float explicitDpi = 0f)
            {
                string next = (msg ?? "").Trim();
                if (next.Length == 0 || IsDisposed) return;

                // Scale hold time cleanly for longer error diagnostics so users can read every word
                int holdMs = next.Length > 48 ? 5000 : (next.Length > 28 ? 3800 : 2700);

                // Deduplicate identical live message without flicker or redundant layered re-present
                if (Visible && phase == 2 && string.Equals(text, next, StringComparison.Ordinal))
                {
                    holdTimer.Stop();
                    holdTimer.Interval = holdMs;
                    holdTimer.Start();
                    return;
                }

                text = next;
                AccessibleDescription = text;
                float s = explicitDpi > 0.5f ? Math.Max(1f, Math.Min(3f, explicitDpi)) : Theme.GetDpiScale(owner ?? (Control)this);
                currentDpi = s;
                shadowPadPx = Math.Max(6, (int)Math.Round(8 * s));
                int pillW, pillH;
                int maxBoxW = Math.Max((int)Math.Round(240 * s), Math.Min((int)Math.Round(540 * s), hostScreenRect.Width - (int)Math.Round(36 * s)));
                int maxTextW = Math.Max((int)Math.Round(180 * s), maxBoxW - (int)Math.Round(32 * s));
                using (var bmp = new Bitmap(4, 4, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                {
                    bmp.SetResolution(96f * s, 96f * s);
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        Font f = Theme.GetFont(Theme.TextSize.LabelBold);
                        SizeF oneLine = g.MeasureString(text, f, 4000, StringFormat.GenericTypographic);
                        if (oneLine.Width <= maxTextW && text.IndexOf('\n') < 0)
                        {
                            multiLine = false;
                            pillW = Math.Min(maxBoxW, Math.Max((int)Math.Round(132 * s), (int)Math.Ceiling(oneLine.Width + 34 * s)));
                            pillH = Math.Max(32, (int)Math.Round(36 * s));
                        }
                        else
                        {
                            multiLine = true;
                            using (var wrapFmt = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = 0 })
                            {
                                SizeF wrapped = g.MeasureString(text, f, new SizeF(maxTextW, 200f * s), wrapFmt);
                                pillW = Math.Min(maxBoxW, Math.Max((int)Math.Round(200 * s), (int)Math.Ceiling(wrapped.Width + 34 * s)));
                                int minH = (int)Math.Round(42 * s);
                                int maxH = (int)Math.Round(124 * s);
                                pillH = Math.Max(minH, Math.Min(maxH, (int)Math.Ceiling(wrapped.Height + 18 * s)));
                            }
                        }
                    }
                }

                int totalW = pillW + shadowPadPx * 2;
                int totalH = pillH + shadowPadPx * 2;
                pillRect = new RectangleF(shadowPadPx, shadowPadPx, pillW, pillH);
                Size = new Size(totalW, totalH);
                Location = new Point(
                    hostScreenRect.Left + (hostScreenRect.Width - totalW) / 2,
                    hostScreenRect.Top + Math.Max(0, (int)Math.Round(10 * s) - shadowPadPx));

                holdTimer.Stop();
                fadeTimer.Stop();
                holdTimer.Interval = holdMs;
                if (!Visible)
                {
                    if (owner != null && !owner.IsDisposed && owner.IsHandleCreated) Show(owner);
                    else Show();
                }

                if (UiTransition.AreAnimationsEnabled())
                {
                    curAlpha = 0.20f;
                    phase = 1;
                    RenderLayered(curAlpha);
                    fadeTimer.Start();
                }
                else
                {
                    curAlpha = 1.0f;
                    phase = 2;
                    RenderLayered(1.0f);
                    holdTimer.Start();
                }
            }

            private void TickFade()
            {
                if (IsDisposed) { fadeTimer.Stop(); return; }
                if (phase == 1)
                {
                    curAlpha = Math.Min(1.0f, curAlpha + 0.22f);
                    RenderLayered(curAlpha);
                    if (curAlpha >= 0.999f)
                    {
                        // Stop 16ms repaint loop completely during static display window!
                        fadeTimer.Stop();
                        curAlpha = 1.0f;
                        phase = 2;
                        holdTimer.Start();
                    }
                }
                else if (phase == 3)
                {
                    curAlpha = Math.Max(0.0f, curAlpha - 0.10f);
                    if (curAlpha <= 0.01f)
                    {
                        fadeTimer.Stop();
                        phase = 0;
                        Hide();
                        return;
                    }
                    RenderLayered(curAlpha);
                }
                else
                {
                    fadeTimer.Stop();
                }
            }

            private void RenderLayered(float alpha)
            {
                if (IsDisposed || !IsHandleCreated || Width <= 0 || Height <= 0) return;
                float s = currentDpi > 0.5f ? currentDpi : Theme.GetDpiScale(this);
                using (var bmp = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                {
                    bmp.SetResolution(96f * s, 96f * s);
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        g.Clear(Color.Transparent);

                        float radius = multiLine ? Math.Min(14f * s, pillRect.Height * 0.32f) : pillRect.Height * 0.5f;
                        LayeredGlassHost.PaintFrostedPanel(g, pillRect, radius, s);

                        RectangleF textBounds = new RectangleF(
                            pillRect.X + 14f * s,
                            pillRect.Y + (multiLine ? 6f * s : 0f),
                            Math.Max(20f, pillRect.Width - 28f * s),
                            Math.Max(18f, pillRect.Height - (multiLine ? 12f * s : 0f)));
                        Font f = Theme.GetFont(Theme.TextSize.LabelBold);
                        using (var b = new SolidBrush(Theme.Ink))
                        using (var sf = new StringFormat
                        {
                            Alignment = StringAlignment.Center,
                            LineAlignment = StringAlignment.Center,
                            Trimming = multiLine ? StringTrimming.Word : StringTrimming.EllipsisCharacter,
                            FormatFlags = multiLine ? (StringFormatFlags)0 : StringFormatFlags.NoWrap
                        })
                        {
                            g.DrawString(text, f, b, textBounds, sf);
                        }
                    }
                    byte byteAlpha = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(alpha * 255f)));
                    LayeredGlassHost.Present(Handle, bmp, byteAlpha);
                    LayeredPresentCount++;
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    try { fadeTimer.Stop(); fadeTimer.Dispose(); } catch { }
                    try { holdTimer.Stop(); holdTimer.Dispose(); } catch { }
                }
                base.Dispose(disposing);
            }
        }

        /// <summary>轻量化、抗锯齿浅色磨砂玻璃性能监控浮层（覆盖于 D3D11 视口左上角，不抢焦点、点击穿透）。</summary>
        private sealed class NativeHudOverlay : Form
        {
            private static readonly Font CachedHeaderFont = new Font("Consolas", 9.0f, FontStyle.Bold);
            private static readonly StringFormat CachedLeftFmt = new StringFormat
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap
            };
            private const int WsExTransparent = 0x00000020;
            private const int WsExToolWindow = 0x00000080;
            private const int WsExNoActivate = 0x08000000;
            private const int WsExTopMost = 0x00000008;
            private const int WsExLayered = 0x00080000;

            private string line1 = "BoBo V6 · 全内置 D3D11VA 硬解";
            private string line2 = "等待网络指标…";
            private string line3 = "帧管线等待首帧…";
            private bool line3Warn;
            private RectangleF cardRect;
            private int shadowPadPx = 8;
            private int layeredRenderCount;

            internal int ShadowPaddingPx { get { return shadowPadPx; } }
            internal int LayeredRenderCountForTest { get { return layeredRenderCount; } }

            internal NativeHudOverlay()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                DoubleBuffered = true;
                ApplyHudSize();
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= WsExTransparent | WsExToolWindow | WsExNoActivate | WsExTopMost | WsExLayered;
                    return cp;
                }
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                ApplyHudSize();
                RenderLayered();
            }

            protected override void OnVisibleChanged(EventArgs e)
            {
                base.OnVisibleChanged(e);
                if (Visible && IsHandleCreated)
                {
                    ApplyHudSize();
                    RenderLayered();
                }
            }

            internal void SyncTheme()
            {
                if (IsDisposed) return;
                ApplyHudSize();
                if (Visible && IsHandleCreated) RenderLayered();
            }

            private void ApplyHudSize()
            {
                float s = Theme.GetDpiScale(this);
                shadowPadPx = Math.Max(6, (int)Math.Round(8 * s));
                int cardW = (int)Math.Round(480 * s);
                using (var bmp = new Bitmap(4, 4, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                {
                    bmp.SetResolution(96f * s, 96f * s);
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        Font f2 = Theme.GetFont(Theme.TextSize.Small);
                        float w1 = g.MeasureString(line1 ?? "", CachedHeaderFont, 1600, StringFormat.GenericTypographic).Width + 18f * s;
                        float w2 = g.MeasureString(line2 ?? "", f2, 1600, StringFormat.GenericTypographic).Width;
                        float w3 = g.MeasureString(line3 ?? "", f2, 1600, StringFormat.GenericTypographic).Width;
                        float maxW = Math.Max(w1, Math.Max(w2, w3));
                        int desired = (int)Math.Ceiling(maxW + 28f * s);
                        cardW = Math.Max((int)Math.Round(430 * s), Math.Min((int)Math.Round(780 * s), desired));
                    }
                }
                int cardH = Math.Max(70, (int)Math.Round(74 * s));
                cardRect = new RectangleF(shadowPadPx, shadowPadPx, cardW, cardH);
                Size next = new Size(cardW + shadowPadPx * 2, cardH + shadowPadPx * 2);
                if (Size != next) Size = next;
            }

            internal static string FormatHudHeaderLine(NativeStreamStats s)
            {
                if (s == null) return "BoBo V6 · 全内置 D3D11VA 硬解";
                string fpsPart;
                if (s.HasDxgiDisplayStats && s.DisplayedFps >= 1.5)
                {
                    fpsPart = (s.Fps >= 1.5 && Math.Abs(s.Fps - s.DisplayedFps) >= 2.0)
                        ? string.Format(CultureInfo.InvariantCulture, "出画 {0:F1}/提交 {1:F1} FPS", s.DisplayedFps, s.Fps)
                        : string.Format(CultureInfo.InvariantCulture, "出画 {0:F1} FPS", s.DisplayedFps);
                }
                else if (s.Fps >= 1.5)
                {
                    fpsPart = (s.DecodedFps > 0.5 && Math.Abs(s.DecodedFps - s.Fps) >= 2.0)
                        ? string.Format(CultureInfo.InvariantCulture, "上屏 {0:F1}/解码 {1:F1} FPS", s.Fps, s.DecodedFps)
                        : string.Format(CultureInfo.InvariantCulture, "提交 {0:F1} FPS", s.Fps);
                }
                else
                {
                    fpsPart = "静止省流";
                }
                string hzPart = "";
                if (s.TargetFps > 0 || s.ConfirmedHostFps > 0 || s.LocalDisplayHz > 0)
                {
                    int tgt = s.TargetFps > 0 ? s.TargetFps : s.ConfirmedHostFps;
                    int conf = s.ConfirmedHostFps > 0 ? s.ConfirmedHostFps : tgt;
                    hzPart = s.LocalDisplayHz > 0
                        ? string.Format(CultureInfo.InvariantCulture, " (目标{0}/确认{1}/本机{2}Hz)", tgt, conf, s.LocalDisplayHz)
                        : string.Format(CultureInfo.InvariantCulture, " (目标{0}/确认{1}Hz)", tgt, conf);
                }
                string codecStr = string.IsNullOrEmpty(s.Codec) ? "H.264" : s.Codec;
                string chromaStr = string.IsNullOrEmpty(s.ChromaFormat) ? "NV12 4:2:0" : s.ChromaFormat;
                return string.Format(CultureInfo.InvariantCulture,
                    "{0}{1} | {2}x{3} {4} {5} | {6} | {7}",
                    fpsPart, hzPart, s.Width, s.Height, codecStr, chromaStr,
                    s.Transport ?? "",
                    string.IsNullOrEmpty(s.Decoder) ? "D3D11VA" : s.Decoder);
            }

            internal static string FormatHudMetricsLine(NativeStreamStats s)
            {
                if (s == null) return "等待网络指标…";
                int tgtKbps = s.TargetBitrateKbps > 0 ? s.TargetBitrateKbps : s.BitrateKbps;
                int encKbps = s.EncoderBitrateKbps > 0 ? s.EncoderBitrateKbps : tgtKbps;
                int measKbps = s.MeasuredRecvKbps > 0 ? s.MeasuredRecvKbps : s.MeasuredSendKbps;
                bool staticLowFlow = !s.BandwidthLimited && tgtKbps >= 10000 && encKbps >= (int)(tgtKbps * 0.75) && measKbps > 0 && measKbps <= 4500;
                string rateNote = s.BandwidthLimited ? " (带宽受限)" : (staticLowFlow ? " (静止省流)" : "");
                string ratePart = (s.EncoderBitrateKbps > 0 || measKbps > 0)
                    ? string.Format(CultureInfo.InvariantCulture,
                        "设定 {0:F1}M · 生效 {1:F1}M · 实测 {2:F1}M{3}",
                        tgtKbps / 1000.0, encKbps / 1000.0, measKbps / 1000.0, rateNote)
                    : string.Format(CultureInfo.InvariantCulture, "{0:F1} Mbps{1}", tgtKbps / 1000.0, rateNote);
                string tr = s.Transport ?? "";
                bool isUdp = tr.IndexOf("UDP", StringComparison.OrdinalIgnoreCase) >= 0;
                return isUdp
                    ? string.Format(CultureInfo.InvariantCulture,
                        "RTT {0:F0}ms(±{1:F0}) · 丢包 {2:F1}% · F{3}/N{4} · {5}",
                        s.RttMs, s.JitterMs, s.PacketLossPct, s.FecRecoveredPackets, s.NackRecoveredPackets, ratePart)
                    : string.Format(CultureInfo.InvariantCulture,
                        "RTT {0:F0}ms · 丢包 {1:F1}% · {2}",
                        s.RttMs, s.PacketLossPct, ratePart);
            }

            internal static string FormatHudPipelineLine(NativeStreamStats s)
            {
                if (s == null) return "帧管线等待首帧…";
                double totalMs = s.FrameTotalMs > 0.0 ? s.FrameTotalMs : (s.QueueWaitMs + s.DecodeMs + s.RenderMs);
                var sb = new StringBuilder(144);
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "帧管线 {0:F1}ms（排队 {1:F1} · 解码 {2:F1} · 渲染 {3:F1}）· 队列 {4}帧",
                    totalMs, s.QueueWaitMs, s.DecodeMs, s.RenderMs, s.QueueDepth);
                if (s.FrameIntervalP99Ms > 0.2)
                {
                    sb.AppendFormat(CultureInfo.InvariantCulture, " · P99 {0:F1}ms", s.FrameIntervalP99Ms);
                }
                if (s.StutterOver50Ms > 0)
                {
                    sb.AppendFormat(CultureInfo.InvariantCulture, " >50ms:{0}", s.StutterOver50Ms);
                }
                if (s.DecodeDroppedFrames > 0 || s.DecodeQueueResets > 0)
                {
                    sb.AppendFormat(CultureInfo.InvariantCulture,
                        " · 丢帧 {0}/重置 {1}",
                        s.DecodeDroppedFrames, s.DecodeQueueResets);
                }
                if (s.DroppedIncompleteFrames > 0 || s.PacingSkippedFrames > 0 || s.DwmReplacedFrames > 0)
                {
                    sb.AppendFormat(CultureInfo.InvariantCulture,
                        " · 归因(网{0}/跳{1}/替{2})",
                        s.DroppedIncompleteFrames, s.PacingSkippedFrames, s.DwmReplacedFrames);
                }
                if (s.WaitingForKeyframe)
                {
                    sb.Append(" · 等待关键帧");
                }
                if (s.VideoStalled)
                {
                    sb.Append(" · 画面未刷新");
                }
                return sb.ToString();
            }

            internal void UpdateStats(NativeStreamStats s, string modeTag)
            {
                if (s == null || IsDisposed) return;
                string next1 = FormatHudHeaderLine(s);
                string next2 = FormatHudMetricsLine(s);
                string next3 = FormatHudPipelineLine(s);
                bool nextWarn = s.VideoStalled || s.WaitingForKeyframe || s.QueueDepth >= 6 || s.MaxQueueWaitMs >= 120.0;
                if (nextWarn == line3Warn
                    && string.Equals(next1, line1, StringComparison.Ordinal)
                    && string.Equals(next2, line2, StringComparison.Ordinal)
                    && string.Equals(next3, line3, StringComparison.Ordinal))
                {
                    return;
                }
                line1 = next1;
                line2 = next2;
                line3 = next3;
                line3Warn = nextWarn;
                ApplyHudSize();
                if (Visible && IsHandleCreated) RenderLayered();
            }

            private void RenderLayered()
            {
                if (IsDisposed || !IsHandleCreated || Width <= 0 || Height <= 0) return;
                float s = Theme.GetDpiScale(this);
                using (var bmp = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
                {
                    bmp.SetResolution(96f * s, 96f * s);
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        g.Clear(Color.Transparent);

                        LayeredGlassHost.PaintFrostedPanel(g, cardRect, 12f * s, s);

                        float padX = 12f * s;
                        float dotD = 6.5f * s;
                        float line1Y = cardRect.Y + 7f * s;
                        float line2Y = cardRect.Y + 28f * s;
                        float line3Y = cardRect.Y + 49f * s;
                        float lineH = 19f * s;
                        float textW = Math.Max(40f, cardRect.Width - padX * 2f);

                        Color dotColor = line3Warn ? Theme.WarningDot : Theme.SuccessDot;
                        float dotX = cardRect.X + padX;
                        float dotY = line1Y + (lineH - dotD) * 0.5f;
                        using (var halo = new SolidBrush(Color.FromArgb(42, dotColor)))
                            g.FillEllipse(halo, dotX - 2.2f * s, dotY - 2.2f * s, dotD + 4.4f * s, dotD + 4.4f * s);
                        using (var core = new SolidBrush(dotColor))
                            g.FillEllipse(core, dotX, dotY, dotD, dotD);

                        Font f2 = Theme.GetFont(Theme.TextSize.Small);
                        using (var b1 = new SolidBrush(Theme.Ink))
                        using (var b2 = new SolidBrush(Theme.Muted))
                        using (var b3 = new SolidBrush(line3Warn ? Theme.Warning : Theme.Muted))
                        {
                            g.DrawString(line1, CachedHeaderFont, b1, new RectangleF(dotX + dotD + 7f * s, line1Y, Math.Max(20f, textW - dotD - 7f * s), lineH), CachedLeftFmt);
                            g.DrawString(line2, f2, b2, new RectangleF(cardRect.X + padX, line2Y, textW, lineH), CachedLeftFmt);
                            g.DrawString(line3, f2, b3, new RectangleF(cardRect.X + padX, line3Y, textW, lineH), CachedLeftFmt);
                        }
                    }
                    LayeredGlassHost.Present(Handle, bmp, 246);
                    layeredRenderCount++;
                }
            }
        }

        internal sealed class WeakNetworkSmartMatch
        {
            internal int Width;
            internal int Height;
            internal int Fps;
            internal int BitrateKbps;
            internal ControlQualityTier Tier;
            internal bool AutoBitrate;
            internal string ShortTag;
            internal string ToastDetail;
        }

        internal sealed class WeakNetworkAdvisoryEvaluator
        {
            internal const int TriggerBadTicks = 30;        // ~15.0s sustained severe network degradation (at 500ms tick)
            internal const double MinSustainedBadSec = 14.0;// wall-clock floor so rapid bursts can never trip early
            internal const int RecoverHealthyTicks = 8;     // ~4.0s smooth recovery auto-hide
            internal const long DismissCooldownSec = 300L;  // 5-minute silence after manual dismiss
            internal const long GracePeriodSec = 15L;       // 15s post-connect / post-reconfigure warm-up grace

            private int badTicks;
            private int healthyTicks;
            private long sustainedBadStartTicks;
            private long dismissedUntilTicks;
            private long graceUntilTicks;
            private bool bannerVisible;
            private double baselineRttMs = -1.0;
            private double emaRttMs = -1.0;
            private int prevIncompleteDropped = -1;
            private long prevDecodeDropped = -1;
            private long prevDecodeResets = -1;

            internal bool BannerVisible { get { return bannerVisible; } }

            internal void Reset()
            {
                badTicks = 0;
                healthyTicks = 0;
                sustainedBadStartTicks = 0;
                dismissedUntilTicks = 0;
                graceUntilTicks = 0;
                bannerVisible = false;
                baselineRttMs = -1.0;
                emaRttMs = -1.0;
                prevIncompleteDropped = -1;
                prevDecodeDropped = -1;
                prevDecodeResets = -1;
            }

            internal void MarkStreamStarted(long nowTicks)
            {
                badTicks = 0;
                healthyTicks = 0;
                sustainedBadStartTicks = 0;
                bannerVisible = false;
                baselineRttMs = -1.0;
                emaRttMs = -1.0;
                graceUntilTicks = nowTicks + Stopwatch.Frequency * GracePeriodSec;
            }

            internal void MarkReconfigured(long nowTicks)
            {
                badTicks = 0;
                healthyTicks = 0;
                sustainedBadStartTicks = 0;
                bannerVisible = false;
                graceUntilTicks = nowTicks + Stopwatch.Frequency * GracePeriodSec;
            }

            internal void MarkDismissed(long nowTicks)
            {
                bannerVisible = false;
                badTicks = 0;
                healthyTicks = 0;
                sustainedBadStartTicks = 0;
                dismissedUntilTicks = nowTicks + Stopwatch.Frequency * DismissCooldownSec;
            }

            internal static void ComputeDowngradeTarget(ControlQualityTier curTier, int curHeight, int measuredRecvKbps, out bool to1080p60)
            {
                bool highTier = (curTier == ControlQualityTier.Original || curTier == ControlQualityTier.UltraHd || curHeight > 1080);
                to1080p60 = highTier && measuredRecvKbps >= 4500;
            }

            /// <summary>
            /// 根据当前实测可用带宽、RTT、丢包率与抖动，一次计算最匹配的画质/分辨率/刷新率/码率（保持主机宽高比，点击即生效无需二次挑选）。
            /// </summary>
            internal static WeakNetworkSmartMatch ComputeSmartMatchProfile(
                int measuredRecvKbps, int encoderBitrateKbps, double rttMs, double lossPct, double jitterMs,
                int hostNativeW, int hostNativeH, int curW, int curH, int curFps, ControlQualityTier curTier)
            {
                int srcW = hostNativeW > 0 ? hostNativeW : (curW > 0 ? curW : 1920);
                int srcH = hostNativeH > 0 ? hostNativeH : (curH > 0 ? curH : 1080);
                int effCurH = curH > 0 ? curH : srcH;
                int effCurFps = curFps > 0 ? curFps : 60;

                int rawBw = measuredRecvKbps >= 300
                    ? measuredRecvKbps
                    : (encoderBitrateKbps >= 300 ? encoderBitrateKbps : 5000);
                double penalty = 1.0;
                if (lossPct >= 10.0) penalty *= 0.62;
                else if (lossPct >= 5.0) penalty *= 0.78;
                if (rttMs >= 340.0) penalty *= 0.72;
                else if (rttMs >= 240.0 || jitterMs >= 85.0) penalty *= 0.85;
                int effBw = (int)Math.Round(rawBw * penalty);

                int maxH;
                int targetFps;
                int targetBps;
                ControlQualityTier targetTier;
                bool targetAuto;

                bool canStepTo1080 = effCurH > 1080 || effCurFps > 60 || curTier == ControlQualityTier.Original || curTier == ControlQualityTier.UltraHd;
                if (canStepTo1080 && effBw >= 8500 && rttMs < 260.0 && lossPct < 7.0)
                {
                    maxH = 1080;
                    targetFps = Math.Min(60, effCurFps);
                    targetBps = Math.Max(7500, Math.Min(11000, (int)(effBw * 0.85)));
                    targetTier = ControlQualityTier.StandardHd;
                    targetAuto = true;
                }
                else if (effBw >= 4800 && rttMs < 240.0 && lossPct < 6.0 && (effCurH > 900 || effCurFps > 60 || curTier != ControlQualityTier.Auto))
                {
                    maxH = 900;
                    targetFps = Math.Min(60, effCurFps);
                    targetBps = Math.Max(5000, Math.Min(7000, (int)(effBw * 0.85)));
                    targetTier = ControlQualityTier.Auto;
                    targetAuto = true;
                }
                else if (effBw >= 4000 && (rttMs >= 240.0 || lossPct >= 6.0) && effCurH > 720)
                {
                    maxH = 900;
                    targetFps = 30;
                    targetBps = Math.Max(4000, Math.Min(5500, (int)(effBw * 0.82)));
                    targetTier = ControlQualityTier.Auto;
                    targetAuto = true;
                }
                else if (effBw >= 3000 && rttMs < 210.0 && lossPct < 5.0 && (effCurH > 720 || effCurFps > 60))
                {
                    maxH = 720;
                    targetFps = Math.Min(60, effCurFps);
                    targetBps = Math.Max(3400, Math.Min(4500, (int)(effBw * 0.85)));
                    targetTier = ControlQualityTier.Auto;
                    targetAuto = true;
                }
                else
                {
                    maxH = 720;
                    targetFps = 30;
                    targetBps = effBw < 2400 || rttMs >= 360.0 || lossPct >= 10.0 ? 2400 : 3200;
                    targetTier = ControlQualityTier.Auto;
                    targetAuto = true;
                }

                int maxW = (int)Math.Round(maxH * ((double)srcW / Math.Max(1, srcH)));
                Size fit = FitResolutionBox(srcW, srcH, Math.Max(640, maxW), maxH);
                if (fit.Height > maxH) fit = FitResolutionBox(srcW, srcH, (int)Math.Round(maxH * 2.4), maxH);
                int roundedMbps = Math.Max(2, (int)Math.Round(targetBps / 1000.0));
                string tag = fit.Height + "p " + targetFps + "Hz";
                return new WeakNetworkSmartMatch
                {
                    Width = fit.Width,
                    Height = fit.Height,
                    Fps = targetFps,
                    BitrateKbps = targetBps,
                    Tier = targetTier,
                    AutoBitrate = targetAuto,
                    ShortTag = tag,
                    ToastDetail = fit.Width + "×" + fit.Height + " · " + targetFps + "Hz · " + roundedMbps + "M（自动防膨胀）"
                };
            }

            internal bool EvaluateSample(NativeStreamStats s, long nowTicks, out string reason)
            {
                reason = "";
                if (s == null) return bannerVisible;

                int deltaIncomplete = (prevIncompleteDropped >= 0 && s.DroppedIncompleteFrames >= prevIncompleteDropped)
                    ? (s.DroppedIncompleteFrames - prevIncompleteDropped) : 0;
                long deltaDecDrop = (prevDecodeDropped >= 0 && s.DecodeDroppedFrames >= prevDecodeDropped)
                    ? (s.DecodeDroppedFrames - prevDecodeDropped) : 0;
                long deltaDecReset = (prevDecodeResets >= 0 && s.DecodeQueueResets >= prevDecodeResets)
                    ? (s.DecodeQueueResets - prevDecodeResets) : 0;
                prevIncompleteDropped = s.DroppedIncompleteFrames;
                prevDecodeDropped = s.DecodeDroppedFrames;
                prevDecodeResets = s.DecodeQueueResets;

                if (s.RttMs > 0.5 && s.RttMs < 8000.0)
                {
                    if (emaRttMs <= 0.0)
                        emaRttMs = s.RttMs;
                    else
                        emaRttMs = emaRttMs * 0.72 + s.RttMs * 0.28;

                    if (baselineRttMs <= 0.0 || s.RttMs < baselineRttMs)
                    {
                        baselineRttMs = s.RttMs;
                    }
                    else if (s.PacketLossPct < 2.0 && s.JitterMs < 35.0)
                    {
                        baselineRttMs = baselineRttMs * 0.992 + s.RttMs * 0.008;
                    }
                }

                if ((dismissedUntilTicks != 0 && nowTicks < dismissedUntilTicks) ||
                    (graceUntilTicks != 0 && nowTicks < graceUntilTicks))
                {
                    bannerVisible = false;
                    badTicks = 0;
                    healthyTicks = 0;
                    sustainedBadStartTicks = 0;
                    return false;
                }

                // Already on lowest weak-network profile: do not keep nagging to downgrade.
                if (s.Height > 0 && s.Height <= 720 && s.TargetBitrateKbps > 0 && s.TargetBitrateKbps <= 4000)
                {
                    bannerVisible = false;
                    badTicks = 0;
                    healthyTicks = 0;
                    sustainedBadStartTicks = 0;
                    return false;
                }

                double queueBloatMs = (baselineRttMs > 0.5 && s.RttMs > baselineRttMs) ? (s.RttMs - baselineRttMs) : 0.0;
                double effectiveEmaRtt = emaRttMs > 0.0 ? emaRttMs : s.RttMs;
                bool frameDropActive = s.VideoStalled || deltaIncomplete >= 3 || deltaDecReset >= 1 || deltaDecDrop >= 6;
                bool hostThrottled = s.BandwidthLimited ||
                    (s.EncoderBitrateKbps > 0 && s.TargetBitrateKbps > 0 && s.EncoderBitrateKbps < s.TargetBitrateKbps * 0.50);
                int activeCeilingKbps = (s.EncoderBitrateKbps > 0 && s.TargetBitrateKbps > 0 && s.EncoderBitrateKbps < s.TargetBitrateKbps)
                    ? s.EncoderBitrateKbps
                    : s.TargetBitrateKbps;
                bool appQuiet = s.MeasuredSendKbps > 0 && activeCeilingKbps > 0 &&
                    s.MeasuredSendKbps < (activeCeilingKbps * 0.65) &&
                    s.MeasuredRecvKbps >= (s.MeasuredSendKbps * 0.78);

                // Only warn when link degradation is genuinely severe AND sustained for >= 14-15s (never on brief Wi-Fi/ISP spikes).
                int starveCeilingKbps = s.TargetBitrateKbps > 0 ? Math.Min(5500, (int)(s.TargetBitrateKbps * 0.28)) : 0;
                bool starved = s.TargetBitrateKbps >= 14000 &&
                    s.MeasuredRecvKbps >= 300 &&
                    s.MeasuredRecvKbps < starveCeilingKbps &&
                    !appQuiet &&
                    (s.RttMs >= 240.0 || s.PacketLossPct >= 6.0 || (hostThrottled && frameDropActive));

                // BoBo-BWE v9 keeps RTT low even on congested links by throttling encoder bitrate & FPS; detect sustained severe crush too
                bool fpsCollapsed = s.Fps >= 1.5 && s.TargetFps >= 60 && s.Fps < (s.TargetFps * 0.50);
                bool bweCrushed = hostThrottled &&
                    !appQuiet &&
                    s.TargetBitrateKbps >= 12000 &&
                    s.EncoderBitrateKbps > 0 &&
                    s.EncoderBitrateKbps < (s.TargetBitrateKbps * 0.42) &&
                    (s.RttMs >= 220.0 || s.PacketLossPct >= 5.0 || frameDropActive || fpsCollapsed);

                bool severeRtt = (s.RttMs >= 320.0 && effectiveEmaRtt >= 280.0) ||
                    (queueBloatMs >= 160.0 && s.RttMs >= 250.0 && effectiveEmaRtt >= 225.0);
                bool severeLoss = s.PacketLossPct >= 10.0 ||
                    (s.PacketLossPct >= 6.5 && (s.RttMs >= 220.0 || s.JitterMs >= 80.0 || frameDropActive));
                bool severeJitter = s.JitterMs >= 120.0 && (s.RttMs >= 230.0 || s.PacketLossPct >= 5.0 || frameDropActive);
                bool severeStall = s.VideoStalled && (s.RttMs >= 220.0 || s.PacketLossPct >= 5.0 || hostThrottled);
                bool poor = severeRtt || severeLoss || severeJitter || starved || bweCrushed || severeStall;

                double sustainedSec = 0.0;
                if (poor)
                {
                    if (badTicks == 0 || sustainedBadStartTicks == 0)
                        sustainedBadStartTicks = nowTicks;
                    healthyTicks = 0;
                    badTicks++;
                    sustainedSec = Math.Max(0.0, (nowTicks - sustainedBadStartTicks) / (double)Stopwatch.Frequency);
                    if (badTicks >= TriggerBadTicks && sustainedSec >= MinSustainedBadSec)
                        bannerVisible = true;
                }
                else
                {
                    bool healthy = s.RttMs < 220.0 && queueBloatMs < 100.0 && s.PacketLossPct < 4.5 && !starved && !bweCrushed && !frameDropActive;
                    badTicks = Math.Max(0, badTicks - (healthy ? 4 : 1));
                    if (badTicks == 0) sustainedBadStartTicks = 0;
                    if (healthy)
                    {
                        healthyTicks++;
                        if (healthyTicks >= RecoverHealthyTicks)
                        {
                            bannerVisible = false;
                            badTicks = 0;
                            sustainedBadStartTicks = 0;
                        }
                    }
                    else
                    {
                        healthyTicks = 0;
                    }
                }

                if (bannerVisible)
                {
                    if (sustainedBadStartTicks > 0)
                        sustainedSec = Math.Max(sustainedSec, (nowTicks - sustainedBadStartTicks) / (double)Stopwatch.Frequency);
                    int durSec = Math.Max((int)Math.Ceiling(MinSustainedBadSec), (int)Math.Round(sustainedSec));
                    if (starved || bweCrushed)
                    {
                        int showKbps = s.MeasuredRecvKbps >= 300 ? s.MeasuredRecvKbps : s.EncoderBitrateKbps;
                        reason = "持续带宽受限 " + durSec + "s · 约 " + (showKbps / 1000.0).ToString("F1", CultureInfo.InvariantCulture) + "M";
                    }
                    else if (severeLoss)
                    {
                        reason = "持续高丢包 " + durSec + "s · " + s.PacketLossPct.ToString("F1", CultureInfo.InvariantCulture) + "%";
                    }
                    else if (s.VideoStalled)
                    {
                        reason = "画面持续卡顿 " + durSec + "s · 建议降质";
                    }
                    else
                    {
                        reason = "持续高延迟 " + durSec + "s · " + Math.Round(s.RttMs, 0) + "ms";
                    }
                }
                return bannerVisible;
            }
        }

        /// <summary>
        /// 右上角毛玻璃胶囊弱网建议浮条（遵循 RemoteTheme 极简纸白/磨砂玻璃视觉体系）：
        /// - 采用 WS_EX_LAYERED 32-bit ARGB 抗锯齿分层绘制，零锯齿圆角 + 柔和悬浮阴影 + 磨砂颗粒 + 双向 Fresnel 高光；
        /// - 不抢焦点（WS_EX_NOACTIVATE）、动态度量文宽绝不截断，支持平滑淡入淡出与主题实时同步。
        /// </summary>
        private sealed class WeakNetworkBanner : Form
        {
            private const int WsExToolWindow = 0x00000080;
            private const int WsExNoActivate = 0x08000000;
            private const int WsExTopMost = 0x00000008;
            private const int WsExLayered = 0x00080000;
            private const int WmMouseActivate = 0x0021;
            private const int MaNoActivate = 3;
            private static readonly Font CachedBtnFont = new Font("Microsoft YaHei UI", 8.25f, FontStyle.Bold);
            private static readonly StringFormat CachedBtnFmt = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap
            };

            [DllImport("user32.dll", SetLastError = true)]
            private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
            private static readonly IntPtr HwndTopMost = new IntPtr(-1);
            private const uint SwpNoMove = 0x0002;
            private const uint SwpNoSize = 0x0001;
            private const uint SwpNoActivate = 0x0010;

            private readonly Action onDowngrade;
            private readonly Action onDismiss;
            private readonly System.Windows.Forms.Timer fadeTimer;
            private string curReason = "网络延迟偏高 · 建议降质";
            private string curActionLabel = "一键适配";
            private float fadeAlpha;
            private bool fadingOut;
            private bool hoverAction;
            private bool pressAction;
            private bool hoverClose;
            private bool pressClose;
            private RectangleF pillRect;
            private RectangleF actionRect;
            private RectangleF closeRect;
            private RectangleF textRect;
            private int shadowPadPx = 8;

            internal int ShadowPaddingPx { get { return shadowPadPx; } }
            internal int LayeredPresentCount { get { return layeredPresentCount; } }
            internal bool IsFadeTimerRunning { get { return fadeTimer.Enabled; } }
            private int layeredPresentCount;
            internal void ForceSteadyVisibleForTest()
            {
                fadeTimer.Stop();
                fadingOut = false;
                fadeAlpha = 1f;
            }

            internal WeakNetworkBanner(Action onDowngrade, Action onDismiss)
            {
                this.onDowngrade = onDowngrade;
                this.onDismiss = onDismiss;
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                DoubleBuffered = true;
                fadeTimer = new System.Windows.Forms.Timer { Interval = 16 };
                fadeTimer.Tick += delegate { TickFade(); };
                RecalculateLayout();
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= WsExToolWindow | WsExNoActivate | WsExTopMost | WsExLayered;
                    return cp;
                }
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WmMouseActivate)
                {
                    m.Result = new IntPtr(MaNoActivate);
                    return;
                }
                base.WndProc(ref m);
            }

            internal void UpdateAdvisory(string reason, string recommendedTag = null)
            {
                string next = string.IsNullOrEmpty(reason) ? "网络延迟偏高 · 建议降质" : reason;
                string nextAction = string.IsNullOrEmpty(recommendedTag) ? "一键适配" : ("适配 " + recommendedTag);
                if (!string.Equals(curReason, next, StringComparison.Ordinal) ||
                    !string.Equals(curActionLabel, nextAction, StringComparison.Ordinal))
                {
                    curReason = next;
                    curActionLabel = nextAction;
                    RecalculateLayout();
                    if (Visible && IsHandleCreated) RenderLayeredFrame();
                }
            }

            internal void EnsureTopMostNoActivate()
            {
                if (IsDisposed || !IsHandleCreated) return;
                try { SetWindowPos(Handle, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate); }
                catch { }
            }

            internal void SyncTheme()
            {
                if (IsDisposed) return;
                RecalculateLayout();
                if (Visible && IsHandleCreated) RenderLayeredFrame();
            }

            internal void ShowAnimated(Form owner)
            {
                if (IsDisposed) return;
                // Already fully visible and idle: zero redundant layout/UpdateLayeredWindow churn on polling ticks
                if (Visible && !fadingOut && fadeAlpha >= 0.999f)
                {
                    if (fadeTimer.Enabled) fadeTimer.Stop();
                    return;
                }
                fadingOut = false;
                RecalculateLayout();
                bool anim = UiTransition.AreAnimationsEnabled();
                if (!anim)
                {
                    fadeAlpha = 1f;
                    fadeTimer.Stop();
                    if (!Visible)
                    {
                        if (owner != null && !owner.IsDisposed && owner.IsHandleCreated) Show(owner);
                        else Show();
                    }
                    EnsureTopMostNoActivate();
                    RenderLayeredFrame();
                    return;
                }
                fadeAlpha = Math.Max(0.05f, fadeAlpha);
                if (!Visible)
                {
                    if (owner != null && !owner.IsDisposed && owner.IsHandleCreated) Show(owner);
                    else Show();
                }
                EnsureTopMostNoActivate();
                RenderLayeredFrame();
                if (fadeAlpha < 1f)
                {
                    fadeTimer.Start();
                }
                else
                {
                    fadeTimer.Stop();
                }
            }

            internal void HideAnimated()
            {
                if (IsDisposed || !Visible) return;
                if (!UiTransition.AreAnimationsEnabled())
                {
                    fadeTimer.Stop();
                    fadeAlpha = 0f;
                    fadingOut = false;
                    Hide();
                    return;
                }
                fadingOut = true;
                fadeTimer.Start();
            }

            private void TickFade()
            {
                if (IsDisposed) { fadeTimer.Stop(); return; }
                if (fadingOut)
                {
                    fadeAlpha -= 0.14f;
                    if (fadeAlpha <= 0.02f)
                    {
                        fadeAlpha = 0f;
                        fadingOut = false;
                        fadeTimer.Stop();
                        Hide();
                        return;
                    }
                }
                else
                {
                    fadeAlpha += 0.15f;
                    if (fadeAlpha >= 1f)
                    {
                        fadeAlpha = 1f;
                        fadeTimer.Stop();
                    }
                }
                if (Visible && IsHandleCreated) RenderLayeredFrame();
            }

            private void RecalculateLayout()
            {
                float s = Theme.GetDpiScale(this);
                shadowPadPx = (int)Math.Round(8 * s);
                int pillH = (int)Math.Round(40 * s);
                int padL = (int)Math.Round(14 * s);
                int dotSpace = (int)Math.Round(17 * s);
                int gapAfterText = (int)Math.Round(12 * s);
                int btnH = (int)Math.Round(26 * s);
                int gapBtnClose = (int)Math.Round(6 * s);
                int closeSz = (int)Math.Round(22 * s);
                int padR = (int)Math.Round(9 * s);

                int textW;
                int btnW;
                using (var bmp = new Bitmap(1, 1))
                {
                    bmp.SetResolution(96f * s, 96f * s);
                    using (var g = Graphics.FromImage(bmp))
                    using (var btnFont = new Font("Microsoft YaHei UI", 8.25f, FontStyle.Bold))
                    {
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        SizeF sz = g.MeasureString(curReason, Theme.GetFont(Theme.TextSize.Small), (int)Math.Round(420 * s), StringFormat.GenericTypographic);
                        textW = Math.Max((int)Math.Round(112 * s), Math.Min((int)Math.Round(250 * s), (int)Math.Ceiling(sz.Width + 8 * s)));
                        SizeF bsz = g.MeasureString(curActionLabel, btnFont, (int)Math.Round(200 * s), StringFormat.GenericTypographic);
                        btnW = Math.Max((int)Math.Round(74 * s), Math.Min((int)Math.Round(128 * s), (int)Math.Ceiling(bsz.Width + 20 * s)));
                    }
                }

                int pillW = padL + dotSpace + textW + gapAfterText + btnW + gapBtnClose + closeSz + padR;
                int totalW = pillW + shadowPadPx * 2;
                int totalH = pillH + shadowPadPx * 2;
                if (Size.Width != totalW || Size.Height != totalH)
                {
                    Size = new Size(totalW, totalH);
                }

                pillRect = new RectangleF(shadowPadPx, shadowPadPx, pillW, pillH);
                textRect = new RectangleF(
                    pillRect.X + padL + dotSpace,
                    pillRect.Y,
                    textW,
                    pillRect.Height);
                actionRect = new RectangleF(
                    textRect.Right + gapAfterText,
                    pillRect.Y + (pillRect.Height - btnH) * 0.5f,
                    btnW,
                    btnH);
                closeRect = new RectangleF(
                    actionRect.Right + gapBtnClose,
                    pillRect.Y + (pillRect.Height - closeSz) * 0.5f,
                    closeSz,
                    closeSz);
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                RecalculateLayout();
                if (Visible) RenderLayeredFrame();
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                PointF pt = new PointF(e.X, e.Y);
                bool nextCls = closeRect.Contains(pt);
                bool nextAct = !nextCls && pillRect.Contains(pt);
                Cursor = (nextAct || nextCls) ? Cursors.Hand : Cursors.Default;
                if (nextAct != hoverAction || nextCls != hoverClose)
                {
                    hoverAction = nextAct;
                    hoverClose = nextCls;
                    if (Visible && IsHandleCreated) RenderLayeredFrame();
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (hoverAction || hoverClose || pressAction || pressClose)
                {
                    hoverAction = false;
                    hoverClose = false;
                    pressAction = false;
                    pressClose = false;
                    Cursor = Cursors.Default;
                    if (Visible && IsHandleCreated) RenderLayeredFrame();
                }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                PointF pt = new PointF(e.X, e.Y);
                pressClose = closeRect.Contains(pt);
                pressAction = !pressClose && pillRect.Contains(pt);
                if (pressAction || pressClose)
                {
                    if (Visible && IsHandleCreated) RenderLayeredFrame();
                }
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (e.Button != MouseButtons.Left) return;
                PointF pt = new PointF(e.X, e.Y);
                bool fireClose = pressClose && closeRect.Contains(pt);
                bool fireAction = pressAction && !fireClose && pillRect.Contains(pt);
                pressAction = false;
                pressClose = false;
                if (Visible && IsHandleCreated) RenderLayeredFrame();
                if (fireAction && onDowngrade != null) onDowngrade();
                else if (fireClose && onDismiss != null) onDismiss();
            }

            private void RenderLayeredFrame()
            {
                if (IsDisposed || !IsHandleCreated || Width <= 0 || Height <= 0) return;
                float s = Theme.GetDpiScale(this);
                using (var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb))
                {
                    bmp.SetResolution(96f * s, 96f * s);
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        g.Clear(Color.Transparent);

                        float radius = pillRect.Height * 0.5f;

                        // 1. Translucent Liquid Glass floating capsule harmonized with Warm Paper (#F3EFE6 / #E8E2D4 / #1A1A1A)
                        float hoverGlow = (hoverAction || hoverClose) ? 1f : 0f;
                        Theme.DrawLiquidGlassCapsule(g, pillRect, radius, s, true, hoverGlow);

                        // 2. Restrained warm amber indicator orb with soft optical halo
                        float dotSz = 7f * s;
                        float dotX = pillRect.X + 14f * s;
                        float dotY = pillRect.Y + (pillRect.Height - dotSz) * 0.5f;
                        using (var aura = new SolidBrush(Color.FromArgb(52, Theme.WarningDot)))
                            g.FillEllipse(aura, dotX - 2.8f * s, dotY - 2.8f * s, dotSz + 5.6f * s, dotSz + 5.6f * s);
                        using (var dotBr = new SolidBrush(Theme.WarningDot))
                            g.FillEllipse(dotBr, dotX, dotY, dotSz, dotSz);

                        // 3. Crisp RemoteTheme typography (Microsoft YaHei UI, warm ink)
                        using (var sf = new StringFormat
                        {
                            Alignment = StringAlignment.Near,
                            LineAlignment = StringAlignment.Center,
                            Trimming = StringTrimming.EllipsisCharacter,
                            FormatFlags = StringFormatFlags.NoWrap
                        })
                        using (var textBr = new SolidBrush(Theme.Ink))
                        {
                            g.DrawString(curReason, Theme.GetFont(Theme.TextSize.Small), textBr, textRect, sf);
                        }

                        // 4. Liquid Glass monochrome obsidian pill CTA button (auto-matched precision target, 1-click apply)
                        RectangleF btnR = pressAction
                            ? RectangleF.Inflate(actionRect, -0.6f * s, -0.6f * s)
                            : (hoverAction ? RectangleF.Inflate(actionRect, 0.5f * s, 0.4f * s) : actionRect);
                        Color btnFill = pressAction ? Theme.AccentPressed : (hoverAction ? Theme.AccentHover : Theme.Accent);
                        using (var btnPath = Theme.Round(btnR, btnR.Height * 0.5f))
                        using (var btnBr = new SolidBrush(Color.FromArgb(238, btnFill)))
                        {
                            g.FillPath(btnBr, btnPath);
                        }
                        Theme.DrawLiquidGlassOptics(g, btnR, btnR.Height * 0.5f, true, hoverAction ? 0.95f : 0.68f, false);
                        using (var btnTextBr = new SolidBrush(Theme.Paper))
                        {
                            g.DrawString(curActionLabel, CachedBtnFont, btnTextBr, btnR, CachedBtnFmt);
                        }

                        // 5. Translucent circular dismiss orb with vector glyph
                        if (hoverClose || pressClose)
                        {
                            Color clsBg = Color.FromArgb(196, pressClose ? Theme.NavActive : Theme.NavHover);
                            using (var clsBr = new SolidBrush(clsBg))
                                g.FillEllipse(clsBr, closeRect);
                            Theme.DrawLiquidGlassOptics(g, closeRect, closeRect.Height * 0.5f, false, 0.65f, false);
                        }
                        float iconDim = 9.5f * s;
                        var iconRect = new RectangleF(
                            closeRect.X + (closeRect.Width - iconDim) * 0.5f,
                            closeRect.Y + (closeRect.Height - iconDim) * 0.5f,
                            iconDim,
                            iconDim);
                        Theme.DrawGlyph(g, Theme.Glyph.Close, iconRect, (hoverClose || pressClose) ? Theme.Ink : Theme.Muted);
                    }

                    byte alphaByte = (byte)Math.Max(1, Math.Min(255, (int)Math.Round(255f * Math.Max(0f, Math.Min(1f, fadeAlpha)))));
                    LayeredGlassHost.Present(Handle, bmp, alphaByte);
                    layeredPresentCount++;
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    try { fadeTimer.Stop(); fadeTimer.Dispose(); } catch { }
                }
                base.Dispose(disposing);
            }
        }
    }
}
