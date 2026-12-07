using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Theme = DualRemote.RemoteTheme;

namespace DualRemote
{
    internal sealed partial class MainForm : Form
    {
        private readonly ComboBox remoteId = Theme.Choice("远程设备码", true);
        private readonly ComboBox streamHost = Theme.Choice("串流主机地址", true);
        private readonly ComboBox quality = Theme.Choice("串流画质", false);
        private readonly Button discover = Theme.Action("发现设备", Theme.ButtonStyle.Secondary, Theme.Glyph.Search);
        private readonly Theme.StatusBanner assistBanner = new Theme.StatusBanner("输入伙伴设备地址或 9 位设备码即可连接；首次高速串流会在此展开 4 位配对码授权。");
        private readonly Theme.Badge streamModeBadge = new Theme.Badge("检测串流组件", Theme.PillTone.Neutral);
        private readonly Label streamHint = Theme.Text("", Theme.TextSize.Small, Theme.Muted);
        private readonly Timer localPairTimer = new Timer();

        private Label localAssistAddressLabel;
        private Button localAssistAddressEyeButton;
        private bool localAssistAddressVisible = false;
        private Theme.PinCodeTileStrip localPairTileStrip;
        private Theme.Badge assistHostBadge;
        private Label localPairStatusLabel;
        private Button localPairGenerateButton;
        private Button localPairCancelButton;
        private TableLayoutPanel localPairActRowGrid;
        private int localPairCancelCol = -1;
        private int localPairCancelGapCol = -1;
        private Button localPairEyeButton;
        private bool localPairPinVisible = true;
        private string localPairPin;
        private Button localCopyShareBtn;
        private ComboBox localPairModeChoice;
        private CheckBox localPairAllowFilesCheck;
        private Control assistRecentCard;
        private FlowLayoutPanel assistRecentFlow;
        private int assistRecentRow = -1;
        private int assistRecentGapRow = -1;
        private BoBoLocalPairSession localPairSession;
        private BoBoHostServer boboHostServer;
        private bool allowIncomingControl = true;
        private bool allowRemoteFileRead = false;
        private bool allowRemoteFileWrite = false;
        private bool allowFullDriveBrowse = false;
        private bool fileTransferBusy;

        private Theme.SlidingTabStrip assistModeTabs;
        private Control assistStreamModePanel;
        private Control assistRustDeskModePanel;
        private Panel assistModeHost;
        private int assistModeHostRow = -1;
        private int activeAssistMode = 0;
        private Button streamConnectBtn;
        private Button rustDeskConnectBtn;
        private TableLayoutPanel assistAdvancedPanel;
        private int assistAdvancedSpacerRowIndex = -1;
        private int assistAdvancedRowIndex = -1;
        private bool assistAdvancedExpanded = true;
        private Label partnerFooterInfoLabel;
        private int assistBannerRowIndex = -1;

        private const int WanWideProfile = 0;
        private const int WeakNetProfile = 3;
        private const int AutoQualityProfile = 9;
        private const int WmDpiChanged = 0x02E0;

        private const int HotkeyPrivacyId = 0x51A0;
        private const int HotkeyPrivacyEnableId = 0x51A1;
        private const int HotkeyPrivacyDisableId = 0x51A2;
        private const int HotkeyRemoteLockId = 0x51A3;
        private const uint ModAlt = 0x0001;
        private const uint ModControl = 0x0002;
        private const uint ModShift = 0x0004;
        private const uint ModNoRepeat = 0x4000;
        private const uint VkP = 0x50;
        private const uint VkF9 = 0x78;
        private const uint VkF11 = 0x7A;
        private const uint VkF12 = 0x7B;
        private const int WmHotkey = 0x0312;
        private const int WmWtsSessionChange = 0x02B1;
        private const int WtsSessionLock = 0x7;
        private const int WtsSessionUnlock = 0x8;
        private const uint NotifyForThisSession = 0;
        private const int WmGetMinMaxInfo = 0x0024;
        private const int WmNcHitTest = 0x0084;
        private const int WmNcLButtonDown = 0x00A1;
        private const int WmNcLButtonDblClk = 0x00A3;
        private const int WmMouseMoveMsg = 0x0200;
        private const int WmLButtonUpMsg = 0x0202;
        private const int WmCaptureChangedMsg = 0x0215;
        private const int WmEnterSizeMove = 0x0231;
        private const int WmExitSizeMove = 0x0232;
        private const int HtTransparent = -1;
        private const int HtClient = 1;
        private const int HtCaption = 2;
        private const uint MsgFltAllow = 1u;
        private const int WsBorder = 0x00800000;
        private const int WsDlgFrame = 0x00400000;
        private const int WsCaption = 0x00C00000;
        private const int WsThickFrame = 0x00040000;
        private const int WsMinimizeBox = 0x00020000;
        private const int WsMaximizeBox = 0x00010000;
        private const int WsSysMenu = 0x00080000;
        private const uint MonitorDefaultToNearest = 2;

        private const int AssistPageHeight = 640;
        private const int LocalPairLifetimeSeconds = 120;

        private static readonly QualityOption[] QualityOptions =
        {
            new QualityOption("低延迟自适应 · 1080p · 60 帧 · 10 Mbps", 1920, 1080, 60, 10000),
            new QualityOption("外网 16:10 · 1920×1200 · 60 帧 · 10 Mbps", 1920, 1200, 60, 10000),
            new QualityOption("外网高清 · 1440p · 60 帧 · 14 Mbps", 2560, 1440, 60, 14000),
            new QualityOption("弱网抗丢包 · 720p · 30 帧 · 3.5 Mbps", 1280, 720, 30, 3500),
            new QualityOption("高速 / 局域网 · 2560×1440 · 90 帧 · 22 Mbps", 2560, 1440, 90, 22000),
            new QualityOption("高速 / 局域网 16:10 · 2560×1600 · 90 帧 · 24 Mbps", 2560, 1600, 90, 24000),
            new QualityOption("局域网高刷 · 2560×1440 · 120 帧 · 30 Mbps", 2560, 1440, 120, 30000),
            new QualityOption("极速电竞高刷 · 2560×1440 · 144 帧 · 45 Mbps", 2560, 1440, 144, 45000),
            new QualityOption("4K 超清办公 · 3840×2160 · 60 帧 · 35 Mbps", 3840, 2160, 60, 35000),
            new QualityOption("自动推荐 · 根据线路选择画质", 1920, 1080, 60, 10000)
        };

        private readonly RecentStore recent;
        private readonly DeviceCatalogStore deviceCatalog;
        private readonly BoBoRelayStore customRelayStore;
        private readonly PrivacyWallpaperConfig privacyConfig;
        private readonly PrivacyCurtainManager privacyCurtain;
        private readonly PrivacyGuardState privacyGuard = new PrivacyGuardState();
        private readonly Timer remoteGuardTimer = new Timer();
        private HostSnapshot hostSnapshot = new HostSnapshot();
        private NotifyIcon trayIcon;
        private ToolStripMenuItem trayBackgroundItem;
        private Icon trayAppIcon;
        private Icon appIcon;
        private bool forceExit;
        private bool hiddenInTray;
        private bool remoteSessionsTornDown;
        private bool guardPollBusy;
        private long lastHostSelfHealTicks;
        private bool hotkeyRegistered;
        private bool remoteHotkeysRegistered;
        private bool wtsRegistered;
        private bool sessionEventsHooked;
        private DateTime lastSessionUnlockUtc = DateTime.MinValue;
        private DateTime lastPrivacyPointerDownUtc = DateTime.MinValue;
        private Control lastPrivacyPointerControl;
        private TableLayoutPanel assistDesk;
        private Control assistLocalCard;
        private Control assistPartnerCard;
        private Panel assistCardsHost;
        private TableLayoutPanel assistCardsGrid;
        private bool assistSideBySideMode;
        private int assistCardsRow = -1;
        private Timer onboardingDelayTimer;
        private Timer updateCheckTimer;
        private WindowMessageFilter windowFilter;
        private SmoothWindowDragger windowDragger;
        private NativeStreamForm activeNativeStreamForm;
        private readonly List<TsPeer> recentSessionDisplayPeers = new List<TsPeer>();
        private StreamToolbarOverlay activeStreamToolbar;
        private string activeStreamHost = "";
        private int activeStreamPid;
        private bool hostCurrentlyControlled;
        private bool pendingDisconnectLockBanner;
        private Timer disconnectLockVerifyTimer;
        private bool initialScaleApplied;
        private float appliedDpiScale = 1f;
        private string updatedFromVersion;
        private bool updatedWithIncompleteService;
        private bool updateBusy;
        private bool inSizeMoveLoop;
        private bool pendingMaximizedDrag;
        private Point maxDragStartScreen;
        private UpdateCheckResult pendingUpdate;
        private System.Threading.CancellationTokenSource updateCts;
        private ComboBox settingsDefaultProfileCombo;

        internal MainForm() : this(false, null, false, false) { }

        internal MainForm(bool forceTour, string updatedVersion = null, bool serviceUpgradeIncomplete = false, bool headlessSelfTest = false)
        {
            isHeadlessSelfTest = headlessSelfTest;
            privacyCurtain = new PrivacyCurtainManager(this);
            forceOnboardingOnLaunch = forceTour;
            updatedFromVersion = updatedVersion;
            updatedWithIncompleteService = serviceUpgradeIncomplete;
            initialScaleApplied = false;
            SuspendLayout();
            Text = "BoBo远程";
            AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.None;
            ControlBox = false;
            MinimizeBox = true;
            MaximizeBox = true;
            ClientSize = new Size(1180, 736);
            MinimumSize = new Size(880, 560);
            Padding = Padding.Empty;
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;

            recent = RecentStore.Load();
            deviceCatalog = DeviceCatalogStore.Load();
            customRelayStore = BoBoRelayStore.Load();
            privacyConfig = PrivacyWallpaperConfig.Load();
            streamModeBadge.AlignRight = true;
            remoteId.MaxLength = 64;
            streamHost.MaxLength = 512;
            Theme.Cue(remoteId, "请输入对方的 9 位 BoBo 设备码或局域网/Tailscale IP");
            Theme.Cue(streamHost, "粘贴对方邀请口令，或输入跨网 IP / 局域网 IP / 9 位设备码");
            streamHint.AutoEllipsis = true;
            streamHint.UseMnemonic = false;
            LoadPreferences();
            Theme.ApplyMode(uiDesignMode);
            BackColor = Theme.ChromeBg;
            remoteId.BackColor = streamHost.BackColor = quality.BackColor = Theme.Paper;
            remoteId.ForeColor = streamHost.ForeColor = quality.ForeColor = Theme.Ink;
            streamHint.ForeColor = Theme.Muted;

            if (!headlessSelfTest)
            {
                try
                {
                    appIcon = Theme.CreateAppIcon();
                    Icon = appIcon;
                }
                catch { }
            }

            RestoreRecents(remoteId, recent.RustDeskIds);
            RestoreRecents(streamHost, recent.MoonlightHosts);
            if (fillLastTarget)
            {
                if (remoteId.Items.Count > 0) remoteId.SelectedIndex = 0;
                if (streamHost.Items.Count > 0) streamHost.SelectedIndex = 0;
            }
            quality.Items.AddRange(QualityOptions);
            quality.DropDownWidth = 370;
            quality.SelectedIndex = defaultQuality;
            quality.SelectedIndexChanged += delegate { UpdateStreamHint(); };
            UpdateStreamHint();

            privacyCurtain.StateChanged += OnPrivacyCurtainStateChanged;
            privacyCurtain.LocalEscapeRequested += delegate { TogglePrivacyCurtain(true, false); };
            if (!headlessSelfTest)
            {
                SystemEvents.SessionSwitch += OnSessionSwitch;
                sessionEventsHooked = true;
            }
            remoteGuardTimer.Interval = 350;
            remoteGuardTimer.Tick += async delegate { await PollRemoteGuardTick(); };
            localPairTimer.Interval = 1000;
            localPairTimer.Tick += delegate { PollLocalPairingTick(); };

            Controls.Add(BuildChrome());
            windowDragger = new SmoothWindowDragger(this, delegate(bool active) { inSizeMoveLoop = active; });
            if (!headlessSelfTest)
            {
                SetupTrayIcon();
                SyncHostBackgroundStandby();
                windowFilter = new WindowMessageFilter(this);
                Application.AddMessageFilter(windowFilter);
            }

            AutoScaleDimensions = new SizeF(96f, 96f);
            ResumeLayout(false);
            PerformAutoScale();
            float autoScale = AutoScaleDimensions.Width >= 72f ? (AutoScaleDimensions.Width / 96f) : 1f;
            appliedDpiScale = Math.Max(1f, Math.Max(autoScale, Theme.GetDpiScale(this)));
            initialScaleApplied = true;
            SyncAllPagesAfterScale();
            PerformLayout();
        }

        internal float CurrentDpiScale()
        {
            if (!initialScaleApplied) return 1f;
            return Math.Max(1f, appliedDpiScale);
        }

        internal bool IsDirectWindowDragging
        {
            get { return windowDragger != null && windowDragger.IsDragging; }
        }

        internal SmoothWindowDragger WindowDraggerForTest
        {
            get { return windowDragger; }
        }

        private void SyncAllPagesAfterScale()
        {
            float scale = CurrentDpiScale();
            quality.DropDownWidth = (int)Math.Round(400f * scale);
            if (localPairModeChoice != null)
                localPairModeChoice.DropDownWidth = (int)Math.Round(250f * scale);
            if (connectionRouteChoice != null)
                connectionRouteChoice.DropDownWidth = (int)Math.Round(300f * scale);
            if (customRelayChoice != null)
                customRelayChoice.DropDownWidth = (int)Math.Round(340f * scale);
            if (customRelayModeChoice != null)
                customRelayModeChoice.DropDownWidth = (int)Math.Round(290f * scale);
            if (settingsDefaultProfileCombo != null)
                settingsDefaultProfileCombo.DropDownWidth = (int)Math.Round(380f * scale);
            if (autoUpdateModeCombo != null)
                autoUpdateModeCombo.DropDownWidth = (int)Math.Round(276f * scale);
            if (settingsHostDisconnectActionCombo != null) settingsHostDisconnectActionCombo.DropDownWidth = DevicePixels(196);
            if (privacyHostDisconnectActionCombo != null) privacyHostDisconnectActionCombo.DropDownWidth = DevicePixels(196);

            for (int i = 0; i < pages.Length; i++)
            {
                var vp = pages[i] as Theme.SlimScrollViewport;
                if (vp != null) vp.SuspendResponsiveLayout = false;
            }
            if (settingsViewport != null) settingsViewport.SuspendResponsiveLayout = false;
            SyncNavigationSectionVisibility();
            SyncCodexInspectorVisibility();
            SyncRestoreCrossNetButton();
            SyncUiModeControls();
            SyncTopUpdatePillVisibility();
            SetCustomRelayPanelExpanded(customRelayPanelExpanded);
            SelectAssistMode(activeAssistMode);
            RecalculateDevicesDeskHeight();
            RecalculateFavoritesDeskHeight();
            RecalculateSettingsDeskHeight();
            if (privacyDesk != null)
            {
                privacyDesk.Height = SumRows(privacyDesk);
                privacyDesk.PerformLayout();
            }
            RecalculateDetailDeskHeight();
            for (int i = 0; i < pages.Length; i++)
            {
                var vp = pages[i] as Theme.SlimScrollViewport;
                if (vp != null) vp.RefreshLayout();
            }
        }

        private void NotifyOnboardingLayoutChanged()
        {
            if (activeOnboardingTour != null && !activeOnboardingTour.IsDisposed)
                activeOnboardingTour.NotifyHostContentChanged();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                // 纯无边框模式：绝不附加 WS_CAPTION / WS_THICKFRAME / WS_SYSMENU，彻底杜绝经典 Windows 蓝色标题栏重绘遮挡；
                // 保留 WS_MINIMIZEBOX / WS_MAXIMIZEBOX 支持任务栏点击最小化/还原；
                // 使用 DWM 原生硬件合成阴影替代老式 CPU SysShadow (CS_DROPSHADOW)，彻底消除 Win10/11 拖动粘滞卡顿。
                cp.Style |= WsMinimizeBox | WsMaximizeBox;
                cp.Style &= ~(WsCaption | WsThickFrame | WsSysMenu | WsBorder | WsDlgFrame);
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (!isHeadlessSelfTest)
            {
                try
                {
                    hotkeyRegistered = RegisterHotKey(Handle, HotkeyPrivacyId, ModControl | ModAlt | ModShift | ModNoRepeat, VkP);
                }
                catch { hotkeyRegistered = false; }

                try
                {
                    uint mods = ModControl | ModAlt | ModShift | ModNoRepeat;
                    bool ok1 = RegisterHotKey(Handle, HotkeyPrivacyEnableId, mods, VkF11);
                    bool ok2 = RegisterHotKey(Handle, HotkeyPrivacyDisableId, mods, VkF12);
                    bool ok3 = RegisterHotKey(Handle, HotkeyRemoteLockId, mods, VkF9);
                    remoteHotkeysRegistered = ok1 || ok2 || ok3;
                }
                catch { remoteHotkeysRegistered = false; }

                try
                {
                    wtsRegistered = WTSRegisterSessionNotification(Handle, NotifyForThisSession);
                }
                catch { wtsRegistered = false; }
            }

            // 放行单实例唤醒消息穿透 UIPI，避免管理员权限运行后普通权限快捷方式双击无反应
            if (Program.WmShowExistingInstance != 0)
            {
                try { ChangeWindowMessageFilterEx(Handle, (uint)Program.WmShowExistingInstance, MsgFltAllow, IntPtr.Zero); }
                catch { }
            }

            // Win10 与 Win11 均显式开启 DWM 非客户区硬件合成（Win11 额外启用 DWMWCP_ROUND 硬件圆角），
            // 修复此前因 Win10 不支持 attribute 33 (E_INVALIDARG) 而跳过 DWMNCRP_ENABLED 的问题。
            try
            {
                int ncPolicy = 2; // DWMNCRP_ENABLED
                DwmSetWindowAttribute(Handle, 2, ref ncPolicy, sizeof(int));
            }
            catch { }
            try
            {
                int preference = 2; // DWMWCP_ROUND (Win11+)
                DwmSetWindowAttribute(Handle, 33, ref preference, sizeof(int));
            }
            catch { }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (wtsRegistered && IsHandleCreated)
            {
                try { WTSUnRegisterSessionNotification(Handle); } catch { }
                wtsRegistered = false;
            }
            if (hotkeyRegistered && IsHandleCreated)
            {
                try { UnregisterHotKey(Handle, HotkeyPrivacyId); } catch { }
                hotkeyRegistered = false;
            }
            if (remoteHotkeysRegistered && IsHandleCreated)
            {
                try { UnregisterHotKey(Handle, HotkeyPrivacyEnableId); } catch { }
                try { UnregisterHotKey(Handle, HotkeyPrivacyDisableId); } catch { }
                try { UnregisterHotKey(Handle, HotkeyRemoteLockId); } catch { }
                remoteHotkeysRegistered = false;
            }
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (Program.WmShowExistingInstance != 0 && m.Msg == Program.WmShowExistingInstance)
            {
                RestoreFromTray();
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WmWtsSessionChange)
            {
                int reason = m.WParam.ToInt32();
                if (reason == WtsSessionLock) HandleSessionLocked();
                else if (reason == WtsSessionUnlock) HandleSessionUnlocked();
            }
            if (m.Msg == WmHotkey)
            {
                int hkId = m.WParam.ToInt32();
                if (hkId == HotkeyPrivacyId)
                {
                    TogglePrivacyCurtain(true, false);
                    return;
                }
                if (hkId == HotkeyPrivacyEnableId)
                {
                    bool act = ActivatePrivacyFromRemoteCommand();
                    if (boboHostServer != null) boboHostServer.NotifyPrivacyStateChanged(act);
                    return;
                }
                if (hkId == HotkeyPrivacyDisableId)
                {
                    bool act = DeactivatePrivacyFromRemoteCommand();
                    if (boboHostServer != null) boboHostServer.NotifyPrivacyStateChanged(act);
                    return;
                }
                if (hkId == HotkeyRemoteLockId)
                {
                    WindowsSession.TryLockWorkstation();
                    return;
                }
            }
            if (windowDragger != null && windowDragger.HandleWndProc(ref m))
            {
                return;
            }
            if (pendingMaximizedDrag)
            {
                if (m.Msg == WmMouseMoveMsg)
                {
                    if ((Control.MouseButtons & MouseButtons.Left) == 0)
                    {
                        pendingMaximizedDrag = false;
                        if (Capture) Capture = false;
                    }
                    else
                    {
                        Point cur = Control.MousePosition;
                        if (Math.Abs(cur.X - maxDragStartScreen.X) >= 5 || Math.Abs(cur.Y - maxDragStartScreen.Y) >= 5)
                        {
                            pendingMaximizedDrag = false;
                            if (Capture) Capture = false;
                            RestoreFromMaximizedAndBeginDrag(cur);
                        }
                    }
                    m.Result = IntPtr.Zero;
                    return;
                }
                if (m.Msg == WmLButtonUpMsg || m.Msg == WmCaptureChangedMsg)
                {
                    pendingMaximizedDrag = false;
                    if (Capture) Capture = false;
                    m.Result = IntPtr.Zero;
                    return;
                }
            }
            if (m.Msg == WmEnterSizeMove)
            {
                inSizeMoveLoop = true;
            }
            else if (m.Msg == WmExitSizeMove)
            {
                inSizeMoveLoop = false;
            }
            if (m.Msg == WmNcLButtonDblClk && m.WParam.ToInt32() == HtCaption)
            {
                ToggleWindowMaximize();
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WmNcLButtonDown && m.WParam.ToInt32() == HtCaption)
            {
                if (WindowState == FormWindowState.Maximized)
                {
                    pendingMaximizedDrag = true;
                    maxDragStartScreen = UnpackPointLParam(m.LParam);
                    Capture = true;
                }
                else if (windowDragger != null)
                {
                    // 直接接管顶栏拖动，按显示器刷新率合并 SetWindowPos，彻底消除高回报率鼠标下 DefWindowProc 拖窗滞后粘滞
                    windowDragger.BeginDrag(UnpackPointLParam(m.LParam));
                }
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WmNcHitTest)
            {
                base.WndProc(ref m);
                if (m.Result.ToInt32() == HtClient)
                {
                    Point clientPt = PointToClient(UnpackPointLParam(m.LParam));
                    float scale = CurrentDpiScale();
                    int topBarBottom = (int)Math.Round((TopBarLogicalHeight + 1f) * scale);
                    if (clientPt.Y >= 0 && clientPt.Y <= topBarBottom)
                    {
                        if (WindowState == FormWindowState.Normal)
                        {
                            int grip = Math.Max(4, (int)Math.Round(4f * scale));
                            if (clientPt.Y <= grip)
                            {
                                int captionZoneW = (int)Math.Round(132f * scale);
                                bool inTopCaption = clientPt.X >= ClientSize.Width - captionZoneW && clientPt.X <= ClientSize.Width - 3 && clientPt.Y >= 2;
                                // 最顶部 4px 保持 HTCLIENT 交由 WindowMessageFilter 平滑处理 8 向拉伸，不返回无 WS_THICKFRAME 的死区 HTTOP
                                if (!inTopCaption) return;
                            }
                        }
                        m.Result = new IntPtr(HtCaption);
                    }
                }
                return;
            }
            if (m.Msg == WmGetMinMaxInfo)
            {
                ApplyMonitorWorkAreaMinMax(m.LParam);
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WmDpiChanged)
            {
                int newDpi = (int)(m.WParam.ToInt64() & 0xFFFF);
                if (newDpi >= 96 && newDpi <= 480)
                {
                    appliedDpiScale = Math.Max(1f, newDpi / 96f);
                    var bfp = borderFrame as BorderFramePanel;
                    if (bfp != null) bfp.InvalidateCachedTopBarBottom();
                    var tbg = topBarGrid as CaptionPassThroughGrid;
                    if (tbg != null) tbg.InvalidateCachedTopBarBottom();
                    SafeBeginInvoke(delegate { SyncAllPagesAfterScale(); });
                }
            }
            base.WndProc(ref m);
        }

        private void ApplyMonitorWorkAreaMinMax(IntPtr lParam)
        {
            try
            {
                IntPtr monitor = MonitorFromWindow(Handle, MonitorDefaultToNearest);
                if (monitor == IntPtr.Zero) return;
                var info = new MonitorInfoStruct { CbSize = Marshal.SizeOf(typeof(MonitorInfoStruct)) };
                if (!GetMonitorInfo(monitor, ref info)) return;
                var mmi = (MinMaxInfoStruct)Marshal.PtrToStructure(lParam, typeof(MinMaxInfoStruct));
                mmi.MaxPosition.X = Math.Abs(info.WorkArea.Left - info.MonitorArea.Left);
                mmi.MaxPosition.Y = Math.Abs(info.WorkArea.Top - info.MonitorArea.Top);
                mmi.MaxSize.X = Math.Abs(info.WorkArea.Right - info.WorkArea.Left);
                mmi.MaxSize.Y = Math.Abs(info.WorkArea.Bottom - info.WorkArea.Top);
                mmi.MinTrackSize.X = Math.Max(mmi.MinTrackSize.X, MinimumSize.Width);
                mmi.MinTrackSize.Y = Math.Max(mmi.MinTrackSize.Y, MinimumSize.Height);
                Marshal.StructureToPtr(mmi, lParam, true);
            }
            catch { }
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (WindowState == FormWindowState.Minimized || ClientSize.Width <= 0 || ClientSize.Height <= 0)
                return;
            bool maxed = WindowState == FormWindowState.Maximized;
            if (borderFrame != null)
            {
                borderFrame.Padding = maxed ? Padding.Empty : new Padding(1);
            }
            if (maxRestoreBtn != null)
            {
                Theme.ChangeGlyph(maxRestoreBtn, maxed ? Theme.Glyph.Restore : Theme.Glyph.Maximize);
                maxRestoreBtn.AccessibleName = maxed ? "还原" : "最大化";
            }
            SyncCodexInspectorVisibility();
        }

        private void SafeBeginInvoke(Action action)
        {
            if (action == null || IsDisposed || Disposing || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    if (!IsDisposed && !Disposing) action();
                }));
            }
            catch { }
        }

        internal DialogResult ShowScaledDialog(string title, int logicalW, int logicalH, Action<Theme.UnifiedDialogForm, TableLayoutPanel> buildBody)
        {
            float dpi = CurrentDpiScale();
            using (var dlg = Theme.CreateUnifiedDialog(title, (int)Math.Round(logicalW * dpi), (int)Math.Round(logicalH * dpi), false, appIcon ?? Icon, dpi))
            {
                dlg.SuspendLayout();
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.BodyHost.BackColor = Theme.Workspace;

                var root = Theme.Grid(1);
                root.BackColor = Theme.Workspace;
                Theme.FillColumn(root);
                if (buildBody != null) buildBody(dlg, root);
                if (dpi > 1.01f) root.Scale(new SizeF(dpi, dpi));
                dlg.BodyHost.Controls.Add(root);

                dlg.ResumeLayout(false);
                dlg.PerformLayout();
                return dlg.ShowDialog(this);
            }
        }

        private void RestoreFromMaximizedAndBeginDrag(Point cursor)
        {
            double ratioX = Width > 0 ? Math.Max(0.15, Math.Min(0.85, (double)(cursor.X - Left) / Width)) : 0.5;
            WindowState = FormWindowState.Normal;
            int newX = cursor.X - (int)Math.Round(Width * ratioX);
            int newY = Math.Max(Screen.FromPoint(cursor).WorkingArea.Top, cursor.Y - 22);
            Location = new Point(newX, newY);
            if (windowDragger != null) windowDragger.BeginDrag(cursor);
        }

        private void ToggleWindowMaximize()
        {
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.K))
            {
                FocusQuickConnectInput();
                return true;
            }
            if (keyData == (Keys.Control | Keys.D1))
            {
                ShowPage(AllDevicesPage);
                return true;
            }
            if (keyData == (Keys.Control | Keys.D2))
            {
                ShowPage(AssistPage);
                return true;
            }
            if (keyData == (Keys.Control | Keys.D3))
            {
                ShowPage(SettingsPage);
                return true;
            }
            if (keyData == Keys.F5)
            {
                if (pages[AllDevicesPage] != null && pages[AllDevicesPage].Visible)
                {
                    var _ = RefreshDashboardAsync();
                    return true;
                }
            }
            if (keyData == Keys.Escape)
            {
                if (pages[DeviceDetailPage] != null && pages[DeviceDetailPage].Visible)
                {
                    ShowPage(AllDevicesPage);
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnLoad(EventArgs args)
        {
            base.OnLoad(args);
            if (isHeadlessSelfTest) return;
            ClampMinimumSizeToWorkArea();
            Rectangle area = Screen.FromControl(this).WorkingArea;
            int width = Math.Min(Width, area.Width - 20);
            int height = Math.Min(Height, area.Height - 20);
            if (width != Width || height != Height)
                SetBounds(area.Left + (area.Width - width) / 2, area.Top + (area.Height - height) / 2, width, height);
            PrivacyDisplayDimmer.RecoverIfNeeded();
            EnsureBoBoHostServerStarted();
            SyncRemoteGuardTimer();
            HookAndAutoStartEmbeddedTailnet();
        }

        private void ClampMinimumSizeToWorkArea()
        {
            try
            {
                Rectangle area = Screen.FromControl(this).WorkingArea;
                float scale = CurrentDpiScale();
                int targetMinW = Math.Min((int)Math.Round(880 * scale), Math.Max(640, area.Width - 40));
                int targetMinH = Math.Min((int)Math.Round(560 * scale), Math.Max(460, area.Height - 40));
                MinimumSize = new Size(targetMinW, targetMinH);
            }
            catch { }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (isHeadlessSelfTest) return;
            ClampMinimumSizeToWorkArea();
            ResizeToWorkingArea(false);

            if (!string.IsNullOrEmpty(updatedFromVersion))
            {
                string capturedUpdatedFrom = updatedFromVersion;
                bool capturedIncomplete = updatedWithIncompleteService;
                updatedFromVersion = null;
                updatedWithIncompleteService = false;
                System.Threading.Tasks.Task.Run(delegate
                {
                    bool svcInstalled, svcRunning, svcSecure;
                    string svcExe, svcVer;
                    BoBoSystemService.InspectInstalledService(out svcInstalled, out svcRunning, out svcSecure, out svcExe, out svcVer);
                    string svcUpgReason;
                    bool svcIncomplete = capturedIncomplete
                        || (svcInstalled && (!svcRunning || !svcSecure || BoBoSystemService.NeedsServiceUpgradeOrMigration(out svcUpgReason)));
                    SafeBeginInvoke(delegate
                    {
                        string verShown = !string.IsNullOrEmpty(AppUpdater.CurrentVersion) ? AppUpdater.CurrentVersion : capturedUpdatedFrom;
                        if (svcIncomplete && svcInstalled)
                        {
                            string svcVerText = string.IsNullOrEmpty(svcVer) ? "未知版本" : "v" + svcVer;
                            string msg = "主程序已更新到 v" + verShown + "，但锁屏安全服务未完成升级或未启动（当前服务 "
                                + svcVerText + (svcRunning ? "，运行中" : "，未运行")
                                + "）。请前往「设置 -> 锁屏与 UAC 穿透服务」点击升级/修复服务。";
                            SetDeviceBanner(msg, Theme.PillTone.Warning);
                            SetStatus(msg, Theme.PillTone.Warning);
                            ShowSettingsBanner(msg, Theme.PillTone.Warning);
                        }
                        else
                        {
                            string svcTail = svcInstalled
                                ? (" · 锁屏服务 " + (string.IsNullOrEmpty(svcVer) ? ("v" + verShown) : ("v" + svcVer)) + (svcRunning ? " 运行中" : ""))
                                : "";
                            string msg = "已自动更新到 BoBo远程 v" + verShown + svcTail + "！";
                            SetDeviceBanner(msg, Theme.PillTone.Success);
                            SetStatus(msg, Theme.PillTone.Success);
                            ShowSettingsBanner(msg, Theme.PillTone.Success);
                        }
                    });
                });
            }

            RefreshSystemServiceStatusAsync();

            System.Threading.Tasks.Task.Run(delegate
            {
                string ignore;
                BoBoCoreInterop.EnsureLoaded(out ignore);
            });

            StartAutoUpdateLifecycleOnShown();

            // First launch (or --tour): run spotlight onboarding guide once initial layout & DPI settle
            if (!onboardingScheduled && (forceOnboardingOnLaunch || !OnboardingStore.IsCompleted()))
            {
                onboardingScheduled = true;
                onboardingDelayTimer = new Timer { Interval = 320 };
                onboardingDelayTimer.Tick += delegate
                {
                    if (onboardingDelayTimer != null)
                    {
                        onboardingDelayTimer.Stop();
                        onboardingDelayTimer.Dispose();
                        onboardingDelayTimer = null;
                    }
                    if (!IsDisposed && Visible && WindowState != FormWindowState.Minimized)
                        StartOnboardingTour(true);
                };
                onboardingDelayTimer.Start();
            }
        }

        private void ResizeToWorkingArea(bool forceMaximum)
        {
            Rectangle area = Screen.FromControl(this).WorkingArea;
            float scale = CurrentDpiScale();
            int preferredW = (int)Math.Round(1160 * scale);
            int preferredH = (int)Math.Round(730 * scale);
            int width = forceMaximum ? area.Width : Math.Min(preferredW, area.Width - 24);
            int height = forceMaximum ? area.Height : Math.Min(preferredH, area.Height - 24);
            if (forceMaximum || Width > area.Width || Height > area.Height)
            {
                Bounds = new Rectangle(area.Left + (area.Width - width) / 2,
                    area.Top + (area.Height - height) / 2, width, height);
            }
        }

        private void SyncHostBackgroundStandby()
        {
            bool blocked = hiddenInTray && !allowBackgroundIncoming;
            if (boboHostServer != null)
            {
                boboHostServer.BackgroundIncomingBlocked = blocked;
            }
            if (trayIcon != null)
            {
                trayIcon.Text = blocked
                    ? "BoBo远程 · 托盘静默（已暂停新远控连入）"
                    : "BoBo远程 · 后台待命（允许无人值守被控）";
            }
            if (trayBackgroundItem != null)
            {
                trayBackgroundItem.Checked = allowBackgroundIncoming;
            }
        }

        private void SetupTrayIcon()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("打开 BoBo远程", null, delegate { RestoreFromTray(); });
            trayBackgroundItem = new ToolStripMenuItem("允许后台无人值守被控") { Checked = allowBackgroundIncoming };
            trayBackgroundItem.Click += delegate
            {
                allowBackgroundIncoming = !allowBackgroundIncoming;
                SyncHostBackgroundStandby();
                SavePreferences();
            };
            menu.Items.Add(trayBackgroundItem);
            menu.Items.Add("开启/关闭防窥壁纸 (Ctrl+Alt+Shift+P)", null, delegate { TogglePrivacyCurtain(false); });
            menu.Items.Add("断开当前远控会话", null, delegate { DisconnectAllRemoteSessionsFromUi(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("彻底退出 BoBo远程（断开远控）", null, delegate { forceExit = true; Close(); });

            trayAppIcon = Theme.CreateSmallAppIcon();
            trayIcon = new NotifyIcon
            {
                Icon = trayAppIcon ?? appIcon ?? SystemIcons.Application,
                Text = allowBackgroundIncoming
                    ? "BoBo远程 · 后台待命（允许无人值守被控）"
                    : "BoBo远程 · 窗口打开时可被控",
                Visible = true,
                ContextMenuStrip = menu
            };
            trayIcon.DoubleClick += delegate { RestoreFromTray(); };
        }

        private void RestoreFromTray()
        {
            hiddenInTray = false;
            SyncHostBackgroundStandby();
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            CancelClientPairing("窗口关闭，已取消配对。");
            CancelLocalPairing("窗口关闭，本机配对码已失效。");
            bool hasActiveSession = boboHostServer != null && boboHostServer.HasActiveRemoteSession;
            if (!forceExit && e.CloseReason == CloseReason.UserClosing &&
                (minimizeToTray || privacyCurtain.IsActive || hasActiveSession))
            {
                e.Cancel = true;
                hiddenInTray = true;
                SyncHostBackgroundStandby();
                Hide();
                if (trayIcon != null)
                {
                    string tip = (!allowBackgroundIncoming && !hasActiveSession)
                        ? "窗口已隐藏至托盘，并暂停新的远控连入；双击托盘恢复窗口，或右键开启「后台无人值守被控」。"
                        : (privacyConfig.AutoOnRemote
                            ? "防窥屏守护与后台被控待命中；双击托盘恢复窗口，右键「彻底退出」将同时断开远控。"
                            : "双击托盘可恢复窗口；右键「彻底退出」将同时断开远控。");
                    trayIcon.ShowBalloonTip(2400, "BoBo远程 仍在托盘运行", tip, ToolTipIcon.Info);
                }
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs args)
        {
            if (sessionEventsHooked)
            {
                try { SystemEvents.SessionSwitch -= OnSessionSwitch; } catch { }
                sessionEventsHooked = false;
            }
            if (windowFilter != null)
            {
                Application.RemoveMessageFilter(windowFilter);
                windowFilter = null;
            }
            if (windowDragger != null)
            {
                windowDragger.Dispose();
                windowDragger = null;
            }
            remoteGuardTimer.Stop();
            remoteGuardTimer.Dispose();
            localPairTimer.Stop();
            localPairTimer.Dispose();
            if (onboardingDelayTimer != null)
            {
                onboardingDelayTimer.Stop();
                onboardingDelayTimer.Dispose();
                onboardingDelayTimer = null;
            }
            if (disconnectLockVerifyTimer != null)
            {
                try { disconnectLockVerifyTimer.Stop(); disconnectLockVerifyTimer.Dispose(); } catch { }
                disconnectLockVerifyTimer = null;
            }
            try { deviceCardToolTip.Dispose(); } catch { }
            StopAutoUpdateTimers();
            if (updateCheckTimer != null)
            {
                updateCheckTimer.Stop();
                updateCheckTimer.Dispose();
                updateCheckTimer = null;
            }
            if (updateCts != null)
            {
                try { updateCts.Cancel(); } catch { }
                try { updateCts.Dispose(); } catch { }
                updateCts = null;
            }
            if (activeOnboardingTour != null && !activeOnboardingTour.IsDisposed)
            {
                try { activeOnboardingTour.Close(); } catch { }
                activeOnboardingTour = null;
            }
            TeardownRemoteSessionsOnExit();
            if (wtsRegistered && IsHandleCreated)
            {
                try { WTSUnRegisterSessionNotification(Handle); } catch { }
                wtsRegistered = false;
            }
            if (hotkeyRegistered && IsHandleCreated)
            {
                try { UnregisterHotKey(Handle, HotkeyPrivacyId); } catch { }
                hotkeyRegistered = false;
            }
            if (remoteHotkeysRegistered && IsHandleCreated)
            {
                try { UnregisterHotKey(Handle, HotkeyPrivacyEnableId); } catch { }
                try { UnregisterHotKey(Handle, HotkeyPrivacyDisableId); } catch { }
                try { UnregisterHotKey(Handle, HotkeyRemoteLockId); } catch { }
                remoteHotkeysRegistered = false;
            }
            privacyCurtain.Dispose();
            DisposePreviewImage();
            DeviceWallpaperGallery.DisposeCache();
            if (trayIcon != null)
            {
                trayIcon.Visible = false;
                ContextMenuStrip trayMenu = trayIcon.ContextMenuStrip;
                trayIcon.ContextMenuStrip = null;
                if (trayMenu != null) try { trayMenu.Dispose(); } catch { }
                trayIcon.Dispose();
                trayIcon = null;
            }
            if (trayAppIcon != null)
            {
                trayAppIcon.Dispose();
                trayAppIcon = null;
            }
            if (appIcon != null)
            {
                try { appIcon.Dispose(); } catch { }
                appIcon = null;
            }
            if (keepThisComputerAwake)
            {
                string error;
                WindowsSession.TryKeepAwake(false, out error);
            }
            base.OnFormClosed(args);
        }

        // ==================== ASSIST STUDIO (SYMMETRIC 2-COLUMN ARCHITECTURE) ====================

        internal static bool ShouldUseSideBySideAssist(int logicalContentWidth)
        {
            return logicalContentWidth >= 960;
        }

        private void SyncAssistHostStatusBadge(bool allowing, bool serverUp, int actualPort)
        {
            if (assistHostBadge == null || assistHostBadge.IsDisposed) return;
            if (allowing)
                assistHostBadge.UpdateStatus("被控就绪 · " + actualPort, Theme.PillTone.Success);
            else if (serverUp)
                assistHostBadge.UpdateStatus("已暂停被控", Theme.PillTone.Warning);
            else
                assistHostBadge.UpdateStatus("待启动", Theme.PillTone.Neutral);
        }

        private Control BuildWorkspace()
        {
            TableLayoutPanel desk;
            var viewport = CreatePage(AssistPageHeight, out desk);
            assistDesk = desk;

            // Left: 邀请对方连我（4格数字配对码 + 倒计时条） | Right: 连接伙伴设备（远控 / 传文件）
            assistLocalCard = BuildLocalDeviceAssistCard();
            assistPartnerCard = BuildPartnerDeviceCard();
            assistCardsHost = new Panel
            {
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                BackColor = Theme.Workspace
            };
            assistCardsRow = desk.RowCount;
            assistStreamCardRow = assistCardsRow;
            RebuildAssistCardsLayout(true);
            Theme.Row(desk, ComputeAssistCardsHostHeight(), assistCardsHost);

            // Bottom compact recent connections strip (auto-hides cleanly when empty)
            assistRecentGapRow = desk.RowCount;
            Theme.Row(desk, 0);
            assistRecentCard = BuildAssistRecentStrip();
            assistRecentCard.Visible = false;
            assistRecentRow = desk.RowCount;
            Theme.Row(desk, 0, assistRecentCard);

            Theme.Row(desk, 12);
            assistBanner.Visible = false;
            assistBannerRowIndex = desk.RowCount;
            Theme.Row(desk, 0, assistBanner);

            viewport.ContentWidthChanged += delegate(int contentW)
            {
                if (!initialScaleApplied || contentW <= 0 || WindowState == FormWindowState.Minimized) return;
                float scale = CurrentDpiScale();
                int logicalW = (int)Math.Round(contentW / Math.Max(1f, scale));
                bool wantSideBySide = ShouldUseSideBySideAssist(logicalW);
                if (wantSideBySide != assistSideBySideMode)
                {
                    RebuildAssistCardsLayout(wantSideBySide);
                    LayoutAssistDesk();
                }
            };

            SelectAssistMode(0);
            RefreshAssistRecentChips();
            LayoutAssistDesk();
            return viewport;
        }

        private Control BuildAssistRecentStrip()
        {
            var card = new Theme.Card { Padding = new Padding(20, 12, 20, 12) };
            var row = Theme.Grid(3);
            Theme.FixedColumn(row, 84);
            Theme.FixedColumn(row, 10);
            Theme.FillColumn(row);

            assistRecentFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoScroll = false,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                BackColor = Theme.Paper
            };

            Theme.Row(row, 34, Theme.Text("最近协作", Theme.TextSize.Caption, Theme.CaptionInk), null, assistRecentFlow);
            card.Controls.Add(row);
            return card;
        }

        private void RefreshAssistRecentChips()
        {
            if (assistRecentFlow == null || assistRecentCard == null || assistDesk == null || assistRecentRow < 0) return;
            assistRecentFlow.SuspendLayout();
            try
            {
                for (int i = assistRecentFlow.Controls.Count - 1; i >= 0; i--)
                    assistRecentFlow.Controls[i].Dispose();

                var items = new List<string>();
                for (int i = 0; i < recent.MoonlightHosts.Count && items.Count < 5; i++)
                {
                    if (!string.IsNullOrWhiteSpace(recent.MoonlightHosts[i]) && !items.Contains(recent.MoonlightHosts[i]))
                        items.Add(recent.MoonlightHosts[i]);
                }
                for (int i = 0; i < recent.RustDeskIds.Count && items.Count < 5; i++)
                {
                    if (!string.IsNullOrWhiteSpace(recent.RustDeskIds[i]) && !items.Contains(recent.RustDeskIds[i]))
                        items.Add(recent.RustDeskIds[i]);
                }

                float scale = initialScaleApplied ? CurrentDpiScale() : 1f;
                int chipH = (int)Math.Round(30f * scale);
                for (int i = 0; i < items.Count; i++)
                {
                    string addr = items[i];
                    var chip = Theme.Action(addr, Theme.ButtonStyle.Secondary, Theme.Glyph.History);
                    chip.Dock = DockStyle.None;
                    chip.Height = chipH;
                    chip.Width = Math.Max((int)Math.Round(112f * scale), (int)Math.Round((addr.Length * 7.5f + 44f) * scale));
                    chip.Margin = new Padding(0, (int)Math.Round(2f * scale), (int)Math.Round(8f * scale), 0);
                    chip.Click += delegate
                    {
                        streamHost.Text = addr;
                        remoteId.Text = addr;
                        UpdateAssistConnectButtons();
                    };
                    chip.DoubleClick += async delegate
                    {
                        streamHost.Text = addr;
                        await ConnectToDeviceAsync(addr, null, null);
                    };
                    assistRecentFlow.Controls.Add(chip);
                }

                bool show = items.Count > 0;
                assistRecentCard.Visible = show;
                if (assistRecentGapRow >= 0 && assistRecentGapRow < assistDesk.RowStyles.Count)
                    assistDesk.RowStyles[assistRecentGapRow].Height = show ? (float)Math.Round(16f * scale) : 0f;
                assistDesk.RowStyles[assistRecentRow].Height = show ? (float)Math.Round(58f * scale) : 0f;
            }
            finally { assistRecentFlow.ResumeLayout(true); }
            LayoutAssistDesk();
        }

        private int ComputeAssistCardsHostHeight()
        {
            int localH = initialScaleApplied ? DevicePixels(410) : 410;
            int partnerH = ClientStreamCardHeight();
            if (partnerH <= 0) partnerH = initialScaleApplied ? DevicePixels(410) : 410;
            if (assistSideBySideMode) return Math.Max(localH, partnerH);
            int gap = initialScaleApplied ? DevicePixels(20) : 20;
            return partnerH + gap + localH;
        }

        private void RebuildAssistCardsLayout(bool sideBySide)
        {
            if (assistCardsHost == null || assistLocalCard == null || assistPartnerCard == null) return;
            assistSideBySideMode = sideBySide;
            assistCardsHost.SuspendLayout();
            try
            {
                if (assistLocalCard.Parent != null) assistLocalCard.Parent.Controls.Remove(assistLocalCard);
                if (assistPartnerCard.Parent != null) assistPartnerCard.Parent.Controls.Remove(assistPartnerCard);
                for (int i = assistCardsHost.Controls.Count - 1; i >= 0; i--)
                    assistCardsHost.Controls[i].Dispose();

                int localH = initialScaleApplied ? DevicePixels(410) : 410;
                int partnerH = ClientStreamCardHeight();
                if (partnerH <= 0) partnerH = initialScaleApplied ? DevicePixels(410) : 410;
                int gap = initialScaleApplied ? DevicePixels(20) : 20;

                if (sideBySide)
                {
                    var grid = Theme.Grid(3);
                    grid.BackColor = Theme.Workspace;
                    grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
                    Theme.FixedColumn(grid, gap);
                    grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
                    Theme.Row(grid, Math.Max(localH, partnerH), assistLocalCard, null, assistPartnerCard);
                    assistCardsGrid = grid;
                    assistCardsHost.Controls.Add(grid);
                }
                else
                {
                    var grid = Theme.Grid(1);
                    grid.BackColor = Theme.Workspace;
                    Theme.FillColumn(grid);
                    Theme.Row(grid, partnerH, assistPartnerCard);
                    Theme.Row(grid, gap);
                    Theme.Row(grid, localH, assistLocalCard);
                    assistCardsGrid = grid;
                    assistCardsHost.Controls.Add(grid);
                }
            }
            finally
            {
                assistCardsHost.ResumeLayout(true);
            }
        }

        private void SyncAssistCardsContainerHeight()
        {
            if (assistDesk == null || assistCardsRow < 0 || assistCardsRow >= assistDesk.RowStyles.Count) return;
            int localH = initialScaleApplied ? DevicePixels(410) : 410;
            int partnerH = ClientStreamCardHeight();
            if (partnerH <= 0) partnerH = initialScaleApplied ? DevicePixels(410) : 410;
            int gap = initialScaleApplied ? DevicePixels(20) : 20;
            if (assistCardsGrid != null && !assistCardsGrid.IsDisposed)
            {
                if (assistSideBySideMode && assistCardsGrid.RowStyles.Count >= 1)
                {
                    assistCardsGrid.RowStyles[0].Height = Math.Max(localH, partnerH);
                }
                else if (!assistSideBySideMode && assistCardsGrid.RowStyles.Count >= 3)
                {
                    assistCardsGrid.RowStyles[0].Height = partnerH;
                    assistCardsGrid.RowStyles[1].Height = gap;
                    assistCardsGrid.RowStyles[2].Height = localH;
                }
            }
            assistDesk.RowStyles[assistCardsRow].Height = ComputeAssistCardsHostHeight();
        }

        private Control BuildLocalDeviceAssistCard()
        {
            var card = new Theme.Card { Padding = new Padding(0) };
            var root = Theme.Grid(1);
            Theme.FillColumn(root);

            // Header: 邀请对方连我 + Live Host Ready Badge
            var header = Theme.Grid(3);
            header.Padding = new Padding(24, 14, 24, 14);
            Theme.FillColumn(header);
            Theme.FixedColumn(header, 10);
            Theme.FixedColumn(header, 142);
            assistHostBadge = new Theme.Badge("被控就绪 · 49810", Theme.PillTone.Success) { AlignRight = true };
            Theme.Row(header, 28, Theme.Text("邀请对方连我", Theme.TextSize.Section, Theme.Ink), null, assistHostBadge);
            Theme.Row(root, 56, header);
            Theme.Row(root, 1, Theme.Rule());

            // Body: Compact Identity Box + Original 4-Digit PIN Tile Strip + Actions
            var body = Theme.Grid(1);
            body.Padding = new Padding(24, 18, 24, 16);
            Theme.FillColumn(body);

            // Row 1: Recessed Identity Strip (9-digit code + masked direct address)
            var idPanel = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(14, 8, 10, 8), BackColor = Theme.Paper };
            idPanel.Paint += delegate(object s, PaintEventArgs pe)
            {
                pe.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                float sc = Math.Max(1f, pe.Graphics.DpiX / 96f);
                Theme.Surface(pe.Graphics, new RectangleF(0.5f, 0.5f, idPanel.Width - 1f, idPanel.Height - 1f),
                    9f * sc, Theme.SurfaceSubtle, Theme.Stroke, 1f);
            };
            var idGrid = Theme.Grid(5);
            idGrid.BackColor = Theme.SurfaceSubtle;
            Theme.FixedColumn(idGrid, 118);
            Theme.FixedColumn(idGrid, 10);
            Theme.FillColumn(idGrid);
            Theme.FixedColumn(idGrid, 6);
            Theme.FixedColumn(idGrid, 30);

            var codeLbl = Theme.Text(BoBoIdentityStore.Default.FormattedDeviceCode, Theme.TextSize.CodeBold, Theme.Ink);
            codeLbl.BackColor = Theme.SurfaceSubtle;
            codeLbl.Cursor = Cursors.Hand;
            codeLbl.AccessibleName = "点击复制本机 9 位设备码";
            codeLbl.Click += delegate { CopyHostAddress("本机 BoBo 设备码", BoBoIdentityStore.Default.FormattedDeviceCode); };

            localAssistAddressLabel = Theme.Text("IP 已隐藏 · 点击查看", Theme.TextSize.Code, Theme.Muted);
            localAssistAddressLabel.BackColor = Theme.SurfaceSubtle;
            localAssistAddressLabel.AutoEllipsis = true;
            localAssistAddressLabel.AccessibleName = "本机连接地址";

            localAssistAddressEyeButton = Theme.Action("", Theme.ButtonStyle.IconGhost, Theme.Glyph.EyeOff);
            localAssistAddressEyeButton.AccessibleName = "显示或隐藏本机 IP 地址";
            localAssistAddressEyeButton.Click += delegate
            {
                localAssistAddressVisible = !localAssistAddressVisible;
                Theme.ChangeGlyph(localAssistAddressEyeButton, localAssistAddressVisible ? Theme.Glyph.Eye : Theme.Glyph.EyeOff);
                UpdateLocalAssistAddressLabel();
            };
            Theme.Row(idGrid, 30, codeLbl, null, localAssistAddressLabel, null, localAssistAddressEyeButton);
            idPanel.Controls.Add(idGrid);
            Theme.Row(body, 46, idPanel);
            Theme.Row(body, 16);

            // Row 2: 4-Digit Segmented PIN Header + Manage Auth Link + Eye Toggle
            var pinHead = Theme.Grid(7);
            Theme.FixedColumn(pinHead, 108);
            Theme.FixedColumn(pinHead, 6);
            Theme.FillColumn(pinHead);
            Theme.FixedColumn(pinHead, 8);
            Theme.FixedColumn(pinHead, 78);
            Theme.FixedColumn(pinHead, 4);
            Theme.FixedColumn(pinHead, 30);
            BoBoIdentityStore.Default.EnsureLoaded();
            string localShortFp = BoBoProtocol.FormatShortFingerprint(BoBoIdentityStore.Default.CertThumbprint);
            var manageAuthBtn = Theme.Action("管理授权", Theme.ButtonStyle.Link, Theme.Glyph.Shield);
            manageAuthBtn.Click += delegate { ShowAuthorizedPeersDialog(); };
            localPairEyeButton = Theme.Action("", Theme.ButtonStyle.IconGhost, Theme.Glyph.Eye);
            localPairEyeButton.AccessibleName = "显示或隐藏配对码";
            localPairEyeButton.Click += delegate
            {
                localPairPinVisible = !localPairPinVisible;
                Theme.ChangeGlyph(localPairEyeButton, localPairPinVisible ? Theme.Glyph.Eye : Theme.Glyph.EyeOff);
                RefreshLocalPairPinDisplay();
            };
            Theme.Row(pinHead, 26,
                Theme.Text("临时 4 位配对码", Theme.TextSize.LabelBold, Theme.Ink), null,
                Theme.Text("指纹 " + localShortFp, Theme.TextSize.Small, Theme.Muted), null,
                manageAuthBtn, null, localPairEyeButton);
            Theme.Row(body, 26, pinHead);
            Theme.Row(body, 10);

            // Row 3: Tactile 4-Digit Tile Strip + Countdown Track
            localPairTileStrip = new Theme.PinCodeTileStrip { AccessibleName = "本机 4 位配对码方块，点击立即生成" };
            localPairTileStrip.TileClicked += async delegate
            {
                if (string.IsNullOrEmpty(localPairPin))
                    await LocalPairPrimaryActionAsync();
                else
                {
                    localPairPinVisible = !localPairPinVisible;
                    if (localPairEyeButton != null)
                        Theme.ChangeGlyph(localPairEyeButton, localPairPinVisible ? Theme.Glyph.Eye : Theme.Glyph.EyeOff);
                    RefreshLocalPairPinDisplay();
                }
            };
            Theme.Row(body, 74, localPairTileStrip);
            Theme.Row(body, 8);

            localPairStatusLabel = Theme.Text("点击生成 4 位临时配对码（120 秒有效，用完作废）", Theme.TextSize.Small, Theme.Muted);
            localPairStatusLabel.AutoEllipsis = true;
            localPairStatusLabel.TextAlign = ContentAlignment.MiddleCenter;
            Theme.Row(body, 22, localPairStatusLabel);
            Theme.Row(body, 14);

            // Row 4: Clean Symmetric Horizontal Action Buttons (Cancel collapses cleanly when idle)
            var actRow = Theme.Grid(5);
            localPairActRowGrid = actRow;
            Theme.FillColumn(actRow);
            Theme.FixedColumn(actRow, 10);
            Theme.FillColumn(actRow);
            localPairCancelGapCol = actRow.ColumnStyles.Count;
            Theme.FixedColumn(actRow, 0);
            localPairCancelCol = actRow.ColumnStyles.Count;
            Theme.FixedColumn(actRow, 0);

            localPairGenerateButton = Theme.Action("生成配对码", Theme.ButtonStyle.Primary, Theme.Glyph.Key);
            localPairGenerateButton.Click += async delegate { await LocalPairPrimaryActionAsync(); };

            localCopyShareBtn = Theme.Action("复制并分享口令", Theme.ButtonStyle.Secondary, Theme.Glyph.Copy);
            localCopyShareBtn.Click += delegate { CopyLocalShareInfo(); };

            localPairCancelButton = Theme.Action("取消", Theme.ButtonStyle.Secondary);
            localPairCancelButton.Enabled = false;
            localPairCancelButton.Visible = false;
            localPairCancelButton.Click += delegate { CancelLocalPairing(); };

            Theme.Row(actRow, 38, localPairGenerateButton, null, localCopyShareBtn, null, localPairCancelButton);
            Theme.Row(body, 38, actRow);
            Theme.Row(root, 296, body);
            Theme.Row(root, 1, Theme.Rule());

            // Footer: Authorization Scope + Temp File Access Checkbox
            var trustBar = Theme.Grid(3);
            trustBar.Padding = new Padding(24, 10, 24, 10);
            Theme.FillColumn(trustBar);
            Theme.FixedColumn(trustBar, 12);
            Theme.FixedColumn(trustBar, 142);

            localPairModeChoice = Theme.Choice("配对授权范围", false);
            localPairModeChoice.Items.AddRange(new object[]
            {
                "仅允许本次（临时协助，不记住）",
                "记住此设备（长期授权，免重配）"
            });
            localPairModeChoice.DropDownWidth = 250;
            localPairModeChoice.SelectedIndex = 0;

            localPairAllowFilesCheck = new CheckBox
            {
                Text = "临时允许传文件",
                Checked = false,
                AutoSize = false,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Theme.BodyInk,
                BackColor = Theme.Paper,
                Font = Theme.GetFont(Theme.TextSize.Small),
                Cursor = Cursors.Hand,
                Margin = Padding.Empty
            };
            localPairModeChoice.SelectedIndexChanged += delegate
            {
                bool tempMode = localPairModeChoice.SelectedIndex == 0;
                if (localPairAllowFilesCheck != null)
                {
                    localPairAllowFilesCheck.Visible = tempMode;
                    if (!tempMode) localPairAllowFilesCheck.Checked = false;
                }
            };
            Theme.Row(trustBar, 36, Theme.WrapInput(localPairModeChoice), null, localPairAllowFilesCheck);
            Theme.Row(root, 56, trustBar);
            Theme.FillRow(root);

            card.Controls.Add(root);
            return card;
        }

        private void UpdateLocalAssistAddressLabel()
        {
            if (localAssistAddressLabel == null) return;
            string preferred = !string.IsNullOrEmpty(hostSnapshot.TailscaleIpv4)
                ? hostSnapshot.TailscaleIpv4
                : !string.IsNullOrEmpty(hostSnapshot.LanIpv4)
                    ? hostSnapshot.LanIpv4
                    : !string.IsNullOrEmpty(hostSnapshot.PublicIpv6)
                        ? ShortenIpv6(hostSnapshot.PublicIpv6)
                        : "未获取到网络地址";
            bool fallbackPort = boboHostServer != null && boboHostServer.IsUsingFallbackPort && string.IsNullOrEmpty(hostSnapshot.TailscaleIpv4);
            if (!localAssistAddressVisible && preferred != "未获取到网络地址")
            {
                localAssistAddressLabel.Text = MaskAddressForDisplay(
                    !string.IsNullOrEmpty(hostSnapshot.TailscaleIpv4) ? hostSnapshot.TailscaleIpv4
                    : !string.IsNullOrEmpty(hostSnapshot.LanIpv4) ? hostSnapshot.LanIpv4
                    : hostSnapshot.PublicIpv6);
            }
            else
            {
                localAssistAddressLabel.Text = fallbackPort && preferred != "未获取到网络地址"
                    ? (preferred + ":" + boboHostServer.ListeningPort)
                    : preferred;
            }
            if (localPairStatusLabel != null && string.IsNullOrEmpty(localPairPin))
            {
                if (boboHostServer != null && boboHostServer.IsRunning)
                {
                    localPairStatusLabel.ForeColor = Theme.Muted;
                    localPairStatusLabel.Text = boboHostServer.IsUsingFallbackPort
                        ? ("端口 " + boboHostServer.ListeningPort + " 就绪 · 点击右侧生成 4 位配对码")
                        : "点击「生成配对码」获取 4 位临时配对码";
                }
                else
                {
                    localPairStatusLabel.ForeColor = Theme.Warning;
                    localPairStatusLabel.Text = "点击「生成配对码」将自动拉起本机被控服务";
                }
            }
        }

        internal static string MaskAddressForDisplay(string address)
        {
            if (string.IsNullOrWhiteSpace(address)) return "未获取到网络地址";
            string trimmed = address.Trim();
            if (trimmed.IndexOf(':') >= 0)
                return "IPv6 ••••:••••";
            string[] parts = trimmed.Split('.');
            if (parts.Length == 4)
                return parts[0] + "." + parts[1] + ".•••.•••";
            return "••••••••";
        }

        private void RefreshLocalPairPinDisplay(bool triggerPulse = false)
        {
            if (localPairTileStrip == null) return;
            float ratio = 0f;
            if (!string.IsNullOrEmpty(localPairPin) && localPairSession != null)
                ratio = Math.Max(0f, Math.Min(1f, (float)localPairSession.RemainingSeconds / Math.Max(1, LocalPairLifetimeSeconds)));
            localPairTileStrip.SetPinState(localPairPin, localPairPinVisible, ratio, triggerPulse);
        }

        private void CopyLocalShareInfo()
        {
            string code = BoBoIdentityStore.Default.FormattedDeviceCode;
            int listenPort = (boboHostServer != null && boboHostServer.IsRunning && boboHostServer.ListeningPort > 0)
                ? boboHostServer.ListeningPort
                : BoBoProtocol.DefaultTcpPort;
            var endpoints = new List<string>();
            Action<string, int> addEp = delegate(string h, int p)
            {
                if (string.IsNullOrWhiteSpace(h)) return;
                string ep = Engines.FormatHostPort(h.Trim(), p);
                if (string.IsNullOrEmpty(ep)) return;
                for (int i = 0; i < endpoints.Count; i++)
                {
                    if (string.Equals(endpoints[i], ep, StringComparison.OrdinalIgnoreCase)) return;
                }
                endpoints.Add(ep);
            };
            if (!string.IsNullOrEmpty(hostSnapshot.TailscaleIpv4))
                addEp(hostSnapshot.TailscaleIpv4, BoBoEmbeddedTailnet.Default.IsRunning ? BoBoProtocol.DefaultTcpPort : listenPort);
            if (!string.IsNullOrEmpty(hostSnapshot.PublicIpv6))
                addEp(hostSnapshot.PublicIpv6, listenPort);
            if (!string.IsNullOrEmpty(hostSnapshot.LanIpv4))
                addEp(hostSnapshot.LanIpv4, listenPort);

            string primaryAddr = endpoints.Count > 0 ? endpoints[0] : "";
            string backupText = "";
            if (endpoints.Count > 1)
            {
                var alts = new List<string>();
                for (int i = 1; i < endpoints.Count && alts.Count < 2; i++) alts.Add(endpoints[i]);
                backupText = "  备用地址：" + string.Join(",", alts.ToArray());
            }

            bool hasPin = !string.IsNullOrEmpty(localPairPin);
            string scopeHint = "";
            if (hasPin && localPairSession != null)
            {
                scopeHint = localPairSession.PersistTrust ? "（记住设备）" : "（仅本次）";
            }
            BoBoIdentityStore.Default.EnsureLoaded();
            string certFp = BoBoIdentityStore.Default.CertThumbprint ?? "";
            string share = "BoBo设备码：" + code
                + (string.IsNullOrEmpty(primaryAddr) ? "" : ("  连接地址：" + primaryAddr))
                + backupText
                + (hasPin ? ("  4位配对码：" + localPairPin + scopeHint) : "")
                + (BoBoProtocol.IsValidHexSha256(certFp) ? ("  证书指纹：" + certFp) : "");
            try
            {
                Clipboard.SetText(share);
                TriggerCopyButtonFlash(localCopyShareBtn, "复制并分享");
                SetStatus(hasPin
                    ? "已复制完整邀请口令（含地址、4 位配对码与证书指纹），对方粘贴到「远控伙伴设备」即可自动核验身份并连入。"
                    : "已将本机 BoBo 设备码、连接地址与证书指纹复制到剪贴板（先点「生成配对码」可一并分享 4 位码）。",
                    Theme.PillTone.Success);
            }
            catch
            {
                SetStatus("无法写入剪贴板，请点击眼睛图标查看并手动复制。", Theme.PillTone.Warning);
            }
        }

        private Control BuildPartnerDeviceCard()
        {
            var card = new Theme.Card { Padding = new Padding(0) };
            var layout = Theme.Grid(1);
            Theme.FillColumn(layout);
            clientPairCard = card;
            clientPairCardLayout = layout;

            var header = Theme.Grid(3);
            header.Padding = new Padding(24, 14, 24, 14);
            Theme.FillColumn(header);
            Theme.FixedColumn(header, 10);
            Theme.FixedColumn(header, 192);
            Theme.Row(header, 28, Theme.Text("连接伙伴设备", Theme.TextSize.Section, Theme.Ink), null, streamModeBadge);
            Theme.Row(layout, 56, header);
            Theme.Row(layout, 1, Theme.Rule());

            var modeStrip = Theme.Grid(1);
            modeStrip.Padding = new Padding(24, 12, 24, 0);
            Theme.FillColumn(modeStrip);

            assistModeTabs = new Theme.SlidingTabStrip(
                new Theme.TabEntry("远程桌面控制", Theme.Glyph.Assist),
                new Theme.TabEntry("内置极速传文件", Theme.Glyph.Send));
            assistModeTabs.BackColor = Theme.Paper;
            assistModeTabs.SelectedIndexChanged += delegate
            {
                SelectAssistMode(assistModeTabs.SelectedIndex);
            };

            Theme.Row(modeStrip, 38, assistModeTabs);
            Theme.Row(layout, 50, modeStrip);

            assistModeHost = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Theme.Paper };
            assistStreamModePanel = BuildStreamModePanel();
            assistRustDeskModePanel = BuildRustDeskModePanel();
            assistModeHost.Controls.Add(assistStreamModePanel);
            assistModeHost.Controls.Add(assistRustDeskModePanel);
            assistModeHostRow = layout.RowCount;
            Theme.Row(layout, 246, assistModeHost);

            clientPairPanel = BuildClientPairPanel();
            clientPairPanel.Visible = false;
            clientPairPanelRow = layout.RowCount;
            Theme.Row(layout, 0, clientPairPanel);
            Theme.Row(layout, 1, Theme.Rule());

            var footerBar = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(24, 10, 24, 10), BackColor = Theme.Paper };
            var protoPill = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(14, 7, 14, 7), BackColor = Theme.Paper };
            protoPill.Paint += delegate(object s, PaintEventArgs pe)
            {
                pe.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                float sc = Math.Max(1f, pe.Graphics.DpiX / 96f);
                Theme.Surface(pe.Graphics, new RectangleF(0.5f, 0.5f, protoPill.Width - 1f, protoPill.Height - 1f),
                    8f * sc, Theme.SurfaceSubtle, Theme.Stroke, 1f);
            };
            partnerFooterInfoLabel = Theme.Text("TLS 1.2 指纹钉扎 · AES-128-GCM 加密 UDP + RS-FEC · 最高 4K / 240Hz", Theme.TextSize.Small, Theme.Muted);
            partnerFooterInfoLabel.BackColor = Theme.SurfaceSubtle;
            partnerFooterInfoLabel.AutoEllipsis = true;
            protoPill.Controls.Add(partnerFooterInfoLabel);
            footerBar.Controls.Add(protoPill);
            Theme.Row(layout, 56, footerBar);

            card.Controls.Add(layout);
            return card;
        }

        private Control BuildStreamModePanel()
        {
            var panel = Theme.Grid(1);
            panel.Dock = DockStyle.Fill;
            panel.Padding = new Padding(24, 14, 24, 8);
            Theme.FillColumn(panel);
            assistStreamPanelLayout = panel;

            Theme.Row(panel, 24, Theme.Text("伙伴设备地址或 9 位设备码", Theme.TextSize.LabelBold, Theme.Ink));
            Theme.Row(panel, 8);

            var row = Theme.Grid(5);
            Theme.FillColumn(row);
            Theme.FixedColumn(row, 8);
            Theme.FixedColumn(row, 96);
            Theme.FixedColumn(row, 8);
            Theme.FixedColumn(row, 98);

            streamConnectBtn = Theme.Action("连接", Theme.ButtonStyle.Primary, Theme.Glyph.Arrow);
            streamConnectBtn.Click += async delegate
            {
                if (IsActivelyControlling())
                {
                    DisconnectActiveStreamSession();
                    return;
                }
                await ConnectToDeviceAsync(SelectedHost(), null, null);
            };
            discover.Click += async delegate { await DiscoverPeers(); };
            streamHost.KeyDown += delegate(object sender, KeyEventArgs args) { RunOnEnter(streamHost, streamConnectBtn, args); };
            streamHost.TextChanged += delegate { UpdateAssistConnectButtons(); };

            Theme.Row(row, 40, Theme.WrapInput(streamHost), null, streamConnectBtn, null, discover);
            Theme.Row(panel, 40, row);

            assistAdvancedSpacerRowIndex = panel.RowCount;
            Theme.Row(panel, 12);

            var adv = Theme.Grid(1);
            adv.Margin = Padding.Empty;
            adv.Visible = true;
            Theme.FillColumn(adv);
            assistAdvancedPanel = adv;

            var routeRow = Theme.Grid(5);
            Theme.FixedColumn(routeRow, 80);
            Theme.FixedColumn(routeRow, 8);
            Theme.FillColumn(routeRow);
            Theme.FixedColumn(routeRow, 14);
            Theme.FixedColumn(routeRow, 92);

            connectionRouteChoice = Theme.Choice("连接线路", false);
            connectionRouteChoice.Items.AddRange(new object[]
            {
                "自动选择（局域网 / P2P 优先）",
                "局域网直连",
                "跨网 · Tailscale（优先 P2P）",
                "直连优先 + 自建中转兜底"
            });
            connectionRouteChoice.DropDownWidth = 300;
            suppressRouteUiEvents = true;
            int initialRouteIdx = Math.Max(0, Math.Min(connectionRouteChoice.Items.Count - 1, (int)preferredConnectionRoute));
            connectionRouteChoice.SelectedIndex = initialRouteIdx;
            suppressRouteUiEvents = false;

            connectionRouteHint = Theme.Text("", Theme.TextSize.Small, Theme.Muted);
            connectionRouteHint.AutoEllipsis = true;
            customRelayToggleBtn = Theme.Action("自建中转", Theme.ButtonStyle.Link, Theme.Glyph.Sliders);
            customRelayToggleBtn.Click += delegate { ToggleCustomRelayPanel(); };

            connectionRouteChoice.SelectedIndexChanged += delegate { HandleConnectionRouteSelectionChanged(); };
            streamHost.TextChanged += delegate { ShowConnectionRouteHint(activeConnectionRoute); };
            Theme.Row(routeRow, 38, Theme.Text("连接线路", Theme.TextSize.LabelBold, Theme.BodyInk), null, Theme.WrapInput(connectionRouteChoice), null, customRelayToggleBtn);
            Theme.Row(adv, 38, routeRow);
            Theme.Row(adv, 4);
            Theme.Row(adv, 20, connectionRouteHint);

            customRelaySpacerRowIndex = adv.RowCount;
            customRelayPanelExpanded = false;
            Theme.Row(adv, 0);
            customRelayPanel = BuildCustomRelayPanel();
            customRelayPanel.Visible = false;
            customRelayRowIndex = adv.RowCount;
            Theme.Row(adv, 0, customRelayPanel);
            Theme.Row(adv, 8);
            SyncCustomRelayUi();
            ShowConnectionRouteHint(null);

            var qRow = Theme.Grid(5);
            Theme.FixedColumn(qRow, 80);
            Theme.FixedColumn(qRow, 8);
            Theme.FillColumn(qRow);
            Theme.FixedColumn(qRow, 14);
            Theme.FixedColumn(qRow, 92);

            var probeBtn = Theme.Action("链路测速", Theme.ButtonStyle.Link, Theme.Glyph.Activity);
            probeBtn.Click += async delegate { await ProbeLink(); };

            Theme.Row(qRow, 38, Theme.Text("画质档位", Theme.TextSize.LabelBold, Theme.BodyInk), null, Theme.WrapInput(quality), null, probeBtn);
            Theme.Row(adv, 38, qRow);
            Theme.Row(adv, 6);
            Theme.Row(adv, 22, streamHint);

            assistAdvancedRowIndex = panel.RowCount;
            Theme.Row(panel, SumRows(adv), adv);
            Theme.FillRow(panel);

            UpdateAssistConnectButtons();
            return panel;
        }

        private Control BuildRustDeskModePanel()
        {
            var panel = Theme.Grid(1);
            panel.Dock = DockStyle.Fill;
            panel.Padding = new Padding(24, 14, 24, 8);
            Theme.FillColumn(panel);

            Theme.Row(panel, 24, Theme.Text("目标电脑的 9 位 BoBo 设备码或 IP 地址", Theme.TextSize.LabelBold, Theme.Ink));
            Theme.Row(panel, 8);

            var row = Theme.Grid(3);
            Theme.FillColumn(row);
            Theme.FixedColumn(row, 10);
            Theme.FixedColumn(row, 160);

            rustDeskConnectBtn = Theme.Action("选择文件发送", Theme.ButtonStyle.Primary, Theme.Glyph.Send);
            rustDeskConnectBtn.Click += async delegate { await StartBuiltInFileTransferAsync(); };
            remoteId.KeyDown += delegate(object sender, KeyEventArgs args) { RunOnEnter(remoteId, rustDeskConnectBtn, args); };
            remoteId.TextChanged += delegate { UpdateAssistConnectButtons(); };

            Theme.Row(row, 40, Theme.WrapInput(remoteId), null, rustDeskConnectBtn);
            Theme.Row(panel, 40, row);
            Theme.Row(panel, 14);
            Theme.Row(panel, 26, Theme.Text("支持多选发送与大文件断点续传，直接保存至对方「下载\\BoBoRemote」目录。", Theme.TextSize.Small, Theme.Muted));
            Theme.FillRow(panel);

            UpdateAssistConnectButtons();
            return panel;
        }

        private void SelectAssistMode(int mode)
        {
            activeAssistMode = mode == 1 ? 1 : 0;
            bool isStream = activeAssistMode == 0;
            if (assistStreamModePanel != null) assistStreamModePanel.Visible = isStream;
            if (assistRustDeskModePanel != null) assistRustDeskModePanel.Visible = !isStream;
            if (assistModeTabs != null && assistModeTabs.SelectedIndex != activeAssistMode)
                assistModeTabs.SelectTab(activeAssistMode, true);
            if (streamModeBadge != null) streamModeBadge.Visible = isStream;
            if (partnerFooterInfoLabel != null)
            {
                partnerFooterInfoLabel.Text = isStream
                    ? "TLS 1.2 指纹钉扎 · AES-128-GCM 加密 UDP + RS-FEC · 最高 4K / 240Hz"
                    : "TLS 1.2 点对点加密传输 · 全程 SHA-256 校验 · 自动保存至下载目录";
            }
            if (!isStream) SetClientPairPanelVisible(false);

            if (clientPairCardLayout != null && assistModeHostRow >= 0)
            {
                Control activePanel = isStream ? assistStreamModePanel : assistRustDeskModePanel;
                int minBodyH = DevicePixels(246);
                int panelH = activePanel != null ? Math.Max(minBodyH, SumRows(activePanel)) : minBodyH;
                clientPairCardLayout.RowStyles[assistModeHostRow].Height = panelH;
                LayoutAssistDesk();
            }
            UpdateAssistConnectButtons();
        }

        private bool IsActivelyControlling()
        {
            return (activeNativeStreamForm != null && !activeNativeStreamForm.IsDisposed)
                || (activeStreamPid > 0 && Engines.IsProcessAlive(activeStreamPid));
        }

        private void UpdateAssistConnectButtons()
        {
            if (streamConnectBtn != null)
            {
                bool controlling = IsActivelyControlling();
                if (controlling)
                {
                    streamConnectBtn.Text = "退出控制";
                    Theme.ChangeStyle(streamConnectBtn, Theme.ButtonStyle.DangerPill);
                    Theme.ChangeGlyph(streamConnectBtn, Theme.Glyph.Exit);
                    streamConnectBtn.Enabled = true;
                }
                else
                {
                    streamConnectBtn.Text = "连接";
                    Theme.ChangeStyle(streamConnectBtn, Theme.ButtonStyle.Primary);
                    Theme.ChangeGlyph(streamConnectBtn, Theme.Glyph.Arrow);
                    bool canConnectWithRelayFallback = SelectedConnectionRoute == BoBoRoutePreference.CustomRelayFallback
                        && customRelayStore != null && customRelayStore.ActiveRelay != null;
                    streamConnectBtn.Enabled = !string.IsNullOrWhiteSpace(streamHost.Text) || canConnectWithRelayFallback;
                }
            }
            if (rustDeskConnectBtn != null)
                rustDeskConnectBtn.Enabled = !string.IsNullOrWhiteSpace(remoteId.Text);
        }

        // ==================== V6 IN-PROCESS HOST SERVER & INSTANT LOCAL PAIRING ====================

        private void EnsureBoBoHostServerStarted()
        {
            if (boboHostServer != null && boboHostServer.IsRunning) return;
            try
            {
                if (boboHostServer == null)
                {
                    boboHostServer = new BoBoHostServer(BoBoIdentityStore.Default, BoBoProtocol.DefaultTcpPort, true);
                    boboHostServer.AllowIncomingControl = allowIncomingControl;
                    SyncHostBackgroundStandby();
                    boboHostServer.AllowRemoteFileRead = allowRemoteFileRead;
                    boboHostServer.AllowRemoteFileWrite = allowRemoteFileWrite;
                    boboHostServer.AllowFullDriveBrowse = allowFullDriveBrowse;
                    boboHostServer.QueryPrivacyState = delegate
                    {
                        return !IsDisposed && privacyCurtain != null && privacyCurtain.IsActive && !privacyCurtain.IsPreview;
                    };
                    boboHostServer.QueryAutoPrivacyEnabled = delegate
                    {
                        return !IsDisposed && privacyConfig != null && privacyConfig.AutoOnRemote;
                    };
                    boboHostServer.SessionStateChanged += OnBoBoHostSessionStateChanged;
                    boboHostServer.LockWorkstationRequested += delegate
                    {
                        if (IsDisposed || !IsHandleCreated) return;
                        try
                        {
                            BeginInvoke(new Action(delegate
                            {
                                if (IsDisposed) return;
                                bool hadCurtain = privacyCurtain != null && privacyCurtain.IsActive && !privacyCurtain.IsPreview;
                                TryLockHostWorkstationCleanly(hadCurtain);
                            }));
                        }
                        catch { }
                    };
                    boboHostServer.PrivacyStateController = delegate(bool enable)
                    {
                        var tcs = new System.Threading.Tasks.TaskCompletionSource<bool>(
                            System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
                        if (IsDisposed || !IsHandleCreated)
                        {
                            tcs.TrySetResult(false);
                            return tcs.Task;
                        }
                        try
                        {
                            BeginInvoke(new Action(delegate
                            {
                                bool actual = false;
                                try
                                {
                                    if (!IsDisposed)
                                    {
                                        actual = enable
                                            ? ActivatePrivacyFromRemoteCommand()
                                            : DeactivatePrivacyFromRemoteCommand();
                                    }
                                }
                                catch
                                {
                                    actual = !IsDisposed && privacyCurtain != null && privacyCurtain.IsActive && !privacyCurtain.IsPreview;
                                }
                                tcs.TrySetResult(actual);
                            }));
                        }
                        catch
                        {
                            tcs.TrySetResult(false);
                        }
                        return tcs.Task;
                    };
                    boboHostServer.PeerPaired += delegate(BoBoAuthorizedPeer peer)
                    {
                        if (IsDisposed || !IsHandleCreated) return;
                        try
                        {
                            BeginInvoke(new Action(delegate
                            {
                                if (IsDisposed) return;
                                string name = string.IsNullOrEmpty(peer.DeviceName) ? peer.LastHost : peer.DeviceName;
                                if (peer.IsSessionOnly)
                                {
                                    CancelLocalPairing("已临时授权（仅本次）：" + name + "，未写入长期名单。");
                                    SetStatus("已临时授权「" + name + "」（仅本次协助，断开即失效，不记住设备）。", Theme.PillTone.Success);
                                }
                                else
                                {
                                    CancelLocalPairing("已双向授权：" + name + "，对方现在可直接连控本机。");
                                    SetStatus("双向授权完成：" + name + " 已加入本机 BoBo 可信名单。", Theme.PillTone.Success);
                                }
                                UpdateDiagnosticsUi();
                            }));
                        }
                        catch { }
                    };
                    boboHostServer.ConfirmTemporaryFileAccessCancellable = delegate(string peerName, string actionDesc, System.Threading.CancellationToken cancelTok)
                    {
                        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        if (isHeadlessSelfTest || IsDisposed || !IsHandleCreated || cancelTok.IsCancellationRequested)
                        {
                            tcs.TrySetResult(false);
                            return tcs.Task;
                        }
                        try
                        {
                            BeginInvoke(new Action(delegate
                            {
                                if (IsDisposed || cancelTok.IsCancellationRequested)
                                {
                                    tcs.TrySetResult(false);
                                    return;
                                }
                                ShowAutoDismissFileApprovalDialog(peerName, actionDesc, cancelTok, tcs);
                            }));
                        }
                        catch { tcs.TrySetResult(false); }
                        return tcs.Task;
                    };
                    boboHostServer.ConfirmTemporaryFileAccess = delegate(string peerName, string actionDesc)
                    {
                        return boboHostServer.ConfirmTemporaryFileAccessCancellable(peerName, actionDesc, System.Threading.CancellationToken.None);
                    };
                    boboHostServer.ClipboardTextReceived += delegate(string text)
                    {
                        if (IsDisposed || !IsHandleCreated || string.IsNullOrEmpty(text)) return;
                        try
                        {
                            BeginInvoke(new Action(delegate
                            {
                                try { Clipboard.SetText(text); } catch { }
                            }));
                        }
                        catch { }
                    };
                    boboHostServer.ClipboardImageReceived += delegate(byte[] pngBytes)
                    {
                        if (IsDisposed || !IsHandleCreated || pngBytes == null || pngBytes.Length < 8) return;
                        try
                        {
                            BeginInvoke(new Action(delegate
                            {
                                try
                                {
                                    using (Bitmap bmp = BoBoClipboardSyncHelper.DecodePngToBitmap(pngBytes))
                                    {
                                        if (bmp != null) Clipboard.SetImage(bmp);
                                    }
                                }
                                catch { }
                            }));
                        }
                        catch { }
                    };
                    boboHostServer.QueryHostClipboardSnapshot = delegate
                    {
                        var tcs = new TaskCompletionSource<BoBoClipboardSnapshot>();
                        if (IsDisposed || !IsHandleCreated)
                        {
                            tcs.TrySetResult(null);
                            return tcs.Task;
                        }
                        try
                        {
                            BeginInvoke(new Action(delegate
                            {
                                BoBoClipboardSnapshot snap = null;
                                try
                                {
                                    if (Clipboard.ContainsText())
                                    {
                                        string txt = Clipboard.GetText();
                                        if (!string.IsNullOrEmpty(txt) && txt.Length <= BoBoClipboardSyncHelper.MaxClipboardTextChars)
                                        {
                                            snap = new BoBoClipboardSnapshot
                                            {
                                                IsImage = false,
                                                Text = txt,
                                                Digest = BoBoClipboardSyncHelper.ComputeTextDigest(txt)
                                            };
                                        }
                                    }
                                    else if (Clipboard.ContainsImage())
                                    {
                                        using (Image img = Clipboard.GetImage())
                                        {
                                            byte[] png = BoBoClipboardSyncHelper.EncodeImageToPng(img);
                                            if (png != null)
                                            {
                                                snap = new BoBoClipboardSnapshot
                                                {
                                                    IsImage = true,
                                                    PngBytes = png,
                                                    Digest = BoBoClipboardSyncHelper.ComputeImageDigest(png)
                                                };
                                            }
                                        }
                                    }
                                }
                                catch { }
                                tcs.TrySetResult(snap);
                            }));
                        }
                        catch { tcs.TrySetResult(null); }
                        return tcs.Task;
                    };
                    boboHostServer.FileReceived += delegate(string senderName, string savedPath)
                    {
                        if (IsDisposed || !IsHandleCreated) return;
                        try
                        {
                            BeginInvoke(new Action(delegate
                            {
                                if (IsDisposed) return;
                                string fn = Path.GetFileName(savedPath ?? "");
                                string note = "已接收来自 " + senderName + " 的文件：" + fn + "（已存至 下载\\BoBoRemote）";
                                SetStatus(note, Theme.PillTone.Success);
                                deviceBanner.Set(note, Theme.PillTone.Success);
                            }));
                        }
                        catch { }
                    };
                }

                string err;
                if (!boboHostServer.Start(out err))
                {
                    SetStatus(err ?? "本机 BoBo V6 被控端口监听失败，请检查防火墙或旧进程残留。", Theme.PillTone.Warning);
                }
                else
                {
                    BoBoEmbeddedTailnet.Default.SetForwardTargetPorts(boboHostServer.ListeningPort, boboHostServer.ListeningUdpPort);
                    if (customRelayStore != null)
                    {
                        boboHostServer.SetV8SignalingRelays(customRelayStore.Relays);
                        string dirUrl = (Environment.GetEnvironmentVariable("BOBO_RELAY_DIRECTORY_URL") ?? "").Trim();
                        if (!isHeadlessSelfTest && dirUrl.Length > 0)
                        {
                            Task _dirSync = Task.Run(async delegate
                            {
                                try
                                {
                                    int added = await BoBoRelayScheduler.SyncDirectoryNodesAsync(
                                        customRelayStore, dirUrl, 2500, System.Threading.CancellationToken.None).ConfigureAwait(false);
                                    if (added > 0 && !IsDisposed)
                                    {
                                        try { boboHostServer.SetV8SignalingRelays(customRelayStore.Relays); } catch { }
                                        try
                                        {
                                            BeginInvoke(new Action(delegate
                                            {
                                                if (!IsDisposed) { SaveCustomRelayStoreSafely(); SyncCustomRelayUi(); }
                                            }));
                                        }
                                        catch { }
                                    }
                                }
                                catch { }
                            });
                        }
                    }
                }
                ApplyHostSnapshotToUi();
            }
            catch (Exception ex)
            {
                SetStatus("启动本机 BoBo V6 服务异常：" + ex.Message, Theme.PillTone.Warning);
            }
        }

        internal const int UnexpectedDropLockGraceMs = 15000;

        internal static bool ShouldDelayDisconnectLockForReconnect(
            HostDisconnectAction effectiveAction,
            bool endedUnexpectedly,
            bool alreadyConfirmedLocked)
        {
            return effectiveAction == HostDisconnectAction.LockWorkstation
                && endedUnexpectedly
                && !alreadyConfirmedLocked;
        }

        private void OnBoBoHostSessionStateChanged(bool active, string peerName, bool sessionFlag)
        {
            if (IsDisposed || !IsHandleCreated) return;
            bool endedUnexpectedly = !active && boboHostServer != null && boboHostServer.LastSessionEndedUnexpectedly;
            Action apply = delegate
            {
                if (IsDisposed || (!active && boboHostServer != null && boboHostServer.HasActiveRemoteSession)) return;
                hostCurrentlyControlled = active;
                if (active)
                {
                    StopDisconnectLockVerifyTimer();
                    pendingDisconnectLockBanner = false;
                }
                SyncActiveControlIndicators();
                if (active)
                {
                    ReconcileLiveSessionLockState();
                    if ((privacyConfig.AutoOnRemote || sessionFlag) && !privacyGuard.SessionLocked)
                    {
                        if (!privacyCurtain.IsActive || privacyCurtain.IsPreview)
                        {
                            ClearPrivacyButtonFocus();
                            string msg;
                            if (privacyCurtain.Activate(privacyConfig, false, out msg))
                            {
                                if (privacyConfig.AutoOnRemote) privacyGuard.OnAutoSessionActivated();
                                else privacyGuard.OnManualActivate();
                                ShowDisplayBanner(msg, Theme.PillTone.Info);
                            }
                            else
                            {
                                privacyGuard.ResetAutoRetryAfterTransientFailure();
                                ShowDisplayBanner(string.IsNullOrEmpty(msg) ? "防窥黑屏开启失败，桌面尚未遮挡。" : msg, Theme.PillTone.Warning);
                            }
                        }
                        if (boboHostServer != null)
                        {
                            boboHostServer.NotifyPrivacyStateChanged(privacyCurtain != null && privacyCurtain.IsActive && !privacyCurtain.IsPreview);
                        }
                    }
                    else
                    {
                        deviceBanner.Set("正在被 " + peerName + " 远程控制中（BoBo V6 全内置加密通道）。", Theme.PillTone.Info);
                    }
                }
                else
                {
                    bool hadCurtain = privacyCurtain.IsActive && !privacyCurtain.IsPreview;
                    HostDisconnectAction effectiveAction = sessionFlag
                        ? HostDisconnectAction.LockWorkstation
                        : privacyConfig.DisconnectAction;

                    if (effectiveAction == HostDisconnectAction.KeepPrivacyCurtain && !privacyGuard.SessionLocked)
                    {
                        bool kept = hadCurtain;
                        string keepErr = "";
                        if (!hadCurtain)
                        {
                            ClearPrivacyButtonFocus();
                            kept = privacyCurtain.Activate(privacyConfig, false, out keepErr)
                                && privacyCurtain.IsActive && !privacyCurtain.IsPreview;
                        }
                        if (kept)
                        {
                            privacyGuard.OnManualActivate();
                            string msgKeep = "远控会话已结束，本机保持防窥黑屏锁定（按 Ctrl+Alt+Shift+P 可本地解除）。";
                            ShowDisplayBanner(msgKeep, Theme.PillTone.Info);
                            deviceBanner.Set(msgKeep, Theme.PillTone.Info);
                        }
                        else
                        {
                            string msgFail = string.IsNullOrEmpty(keepErr)
                                ? "远控会话已结束，但防窥黑屏开启失败，当前桌面已暴露。"
                                : ("远控会话已结束，防窥黑屏开启失败，当前桌面已暴露：" + keepErr);
                            ShowDisplayBanner(msgFail, Theme.PillTone.Alert);
                            deviceBanner.Set(msgFail, Theme.PillTone.Alert);
                        }
                        return;
                    }

                    if (IsHostSessionConfirmedLocked())
                    {
                        HandleSessionLocked();
                        if (!pendingDisconnectLockBanner)
                        {
                            const string lockedMsg = "远控会话已结束，已确认 Windows 自动锁屏。";
                            ShowDisplayBanner(lockedMsg, Theme.PillTone.Info);
                            deviceBanner.Set(lockedMsg, Theme.PillTone.Info);
                        }
                        return;
                    }

                    if (effectiveAction != HostDisconnectAction.LockWorkstation)
                    {
                        if (hadCurtain)
                        {
                            ClearPrivacyButtonFocus();
                            privacyCurtain.Deactivate(false);
                        }
                        string message = hadCurtain
                            ? "远控会话已结束，已收起防窥壁纸并回到桌面。"
                            : "远控会话已结束，本机恢复就绪状态。";
                        ShowDisplayBanner(message, Theme.PillTone.Info);
                        deviceBanner.Set(message, Theme.PillTone.Info);
                        return;
                    }

                    // Keep privacy curtain up (or enable temporarily) while awaiting OS session lock confirmation,
                    // so a UAC secure-desktop prompt never causes a false lock report or leaks the desktop on dismissal.
                    if (!hadCurtain)
                    {
                        ClearPrivacyButtonFocus();
                        string shieldMsg;
                        if (privacyCurtain.Activate(privacyConfig, false, out shieldMsg))
                        {
                            privacyGuard.OnManualActivate();
                        }
                    }

                    StopDisconnectLockVerifyTimer();
                    pendingDisconnectLockBanner = true;
                    bool delayForReconnect = ShouldDelayDisconnectLockForReconnect(effectiveAction, endedUnexpectedly, false);
                    bool lockInitiated = false;
                    int graceTicksRemaining = delayForReconnect ? (UnexpectedDropLockGraceMs / 250) : 0;

                    if (!delayForReconnect)
                    {
                        lockInitiated = true;
                        bool invoked = TryLockHostWorkstationCleanly(hadCurtain);
                        if (IsHostSessionConfirmedLocked())
                        {
                            HandleSessionLocked();
                            return;
                        }

                        bool secureDeskNow = !BoBoCoreInterop.IsInputDesktopAccessible();
                        string waitMsg = secureDeskNow
                            ? "远控会话已结束，检测到系统安全桌面（如 UAC 弹窗），已保持防窥并在关闭后自动锁屏…"
                            : (invoked
                                ? "远控会话已结束，已保持防窥并等待 Windows 锁屏事件确认…"
                                : "远控会话已结束，正在保持防窥并重试触发 Windows 自动锁屏…");
                        ShowDisplayBanner(waitMsg, Theme.PillTone.Info);
                        deviceBanner.Set(waitMsg, Theme.PillTone.Info);
                    }
                    else
                    {
                        string graceMsg = "检测到远控链路意外中断，已保持防窥保护并等待主控端自动重连（"
                            + (UnexpectedDropLockGraceMs / 1000) + " 秒内未重连将自动锁屏）…";
                        ShowDisplayBanner(graceMsg, Theme.PillTone.Info);
                        deviceBanner.Set(graceMsg, Theme.PillTone.Info);
                    }

                    int totalTicks = 0;
                    int normalRetryAttempts = 0;
                    bool notifiedUacWait = !delayForReconnect && !BoBoCoreInterop.IsInputDesktopAccessible();
                    var lockVerify = new Timer { Interval = 250 };
                    disconnectLockVerifyTimer = lockVerify;
                    lockVerify.Tick += delegate
                    {
                        if (IsDisposed || !pendingDisconnectLockBanner || disconnectLockVerifyTimer != lockVerify)
                        {
                            if (disconnectLockVerifyTimer == lockVerify) disconnectLockVerifyTimer = null;
                            lockVerify.Stop();
                            lockVerify.Dispose();
                            return;
                        }
                        if (boboHostServer != null && boboHostServer.HasActiveRemoteSession)
                        {
                            pendingDisconnectLockBanner = false;
                            disconnectLockVerifyTimer = null;
                            lockVerify.Stop();
                            lockVerify.Dispose();
                            return;
                        }
                        if (IsHostSessionConfirmedLocked())
                        {
                            HandleSessionLocked();
                            return;
                        }

                        if (!lockInitiated)
                        {
                            if (--graceTicksRemaining > 0) return;
                            lockInitiated = true;
                            TryLockHostWorkstationCleanly(privacyCurtain.IsActive && !privacyCurtain.IsPreview);
                            if (IsHostSessionConfirmedLocked())
                            {
                                HandleSessionLocked();
                                return;
                            }
                            const string expiredMsg = "主控端未在宽限期内恢复连接，正在执行 Windows 自动锁屏…";
                            ShowDisplayBanner(expiredMsg, Theme.PillTone.Info);
                            deviceBanner.Set(expiredMsg, Theme.PillTone.Info);
                            return;
                        }

                        totalTicks++;
                        bool inputAccessible = BoBoCoreInterop.IsInputDesktopAccessible();
                        if (!inputAccessible)
                        {
                            if (!notifiedUacWait)
                            {
                                notifiedUacWait = true;
                                const string uacWaitMsg = "检测到系统安全桌面（如 UAC 弹窗），已继续保持防窥，弹窗结束后将自动锁屏…";
                                ShowDisplayBanner(uacWaitMsg, Theme.PillTone.Info);
                                deviceBanner.Set(uacWaitMsg, Theme.PillTone.Info);
                            }
                            if (totalTicks < 240) return; // Wait up to 60s across UAC prompts
                        }
                        else if ((totalTicks % 2) == 0)
                        {
                            normalRetryAttempts++;
                            WindowsSession.TryLockWorkstation();
                            if (IsHostSessionConfirmedLocked())
                            {
                                HandleSessionLocked();
                                return;
                            }
                        }

                        if (normalRetryAttempts >= 12 || totalTicks >= 240)
                        {
                            pendingDisconnectLockBanner = false;
                            disconnectLockVerifyTimer = null;
                            lockVerify.Stop();
                            lockVerify.Dispose();
                            const string warnLock = "远控会话已结束，尚未收到 Windows 锁屏确认（已保持防窥保护，请按 Ctrl+Alt+Shift+P 解除）。";
                            ShowDisplayBanner(warnLock, Theme.PillTone.Warning);
                            deviceBanner.Set(warnLock, Theme.PillTone.Warning);
                        }
                    };
                    lockVerify.Start();
                }
            };
            try
            {
                if (InvokeRequired)
                {
                    // PrivacyStateController already executes synchronously with a 2.5s timeout before SessionStateChanged;
                    // always use BeginInvoke here so START_STREAM can never deadlock on a Winlogon-stalled UI thread.
                    BeginInvoke(apply);
                }
                else
                {
                    apply();
                }
            }
            catch { }
        }

        private void StopDisconnectLockVerifyTimer()
        {
            if (disconnectLockVerifyTimer != null)
            {
                try { disconnectLockVerifyTimer.Stop(); disconnectLockVerifyTimer.Dispose(); } catch { }
                disconnectLockVerifyTimer = null;
            }
        }

        private bool IsHostSessionConfirmedLocked()
        {
            return privacyGuard.SessionLocked || BoBoCoreInterop.IsCurrentSessionConfirmedLocked();
        }

        private bool TryLockHostWorkstationCleanly(bool hadCurtain)
        {
            if (IsHostSessionConfirmedLocked())
            {
                privacyGuard.OnSessionLock(hadCurtain);
                return true;
            }
            // Tear down desktop-scoped LL hooks and magnification cursor mask before Desktop -> Winlogon transition.
            try { BoBoCoreInterop.SetPrivacyInputBlock(false, null); } catch { }
            try { BoBoCoreInterop.SetPrivacyCursorMask(false); } catch { }
            bool invoked = WindowsSession.TryLockWorkstation();
            if (IsHostSessionConfirmedLocked())
            {
                privacyGuard.OnSessionLock(hadCurtain);
            }
            else if (!invoked && hadCurtain && privacyCurtain != null && privacyCurtain.IsActive &&
                     !privacyCurtain.IsPreview && privacyConfig != null && privacyConfig.BlockLocalInput &&
                     BoBoCoreInterop.IsInputDesktopAccessible())
            {
                try { privacyCurtain.SetLocalInputBlock(true); } catch { }
            }
            return invoked;
        }

        private Task BeginLocalPairingAsync()
        {
            if (!allowIncomingControl)
            {
                allowIncomingControl = true;
                if (boboHostServer != null) boboHostServer.AllowIncomingControl = true;
                SavePreferences();
            }
            EnsureBoBoHostServerStarted();
            if (boboHostServer == null || !boboHostServer.IsRunning)
            {
                localPairStatusLabel.ForeColor = Theme.Alert;
                localPairStatusLabel.Text = "本机被控端口启动失败，请检查防火墙或重启 BoBo远程。";
                SetStatus(localPairStatusLabel.Text, Theme.PillTone.Alert);
                MessageBox.Show(this,
                    "无法启动本机 BoBo 被控端口（49810 及备用端口 49820-49829 均被占用或拦截）。\r\n"
                    + "请检查防火墙设置，或关闭托盘中残留的旧版 BoBo远程 后重试。",
                    "生成配对码失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return Task.FromResult(0);
            }

            bool persistTrust = localPairModeChoice != null && localPairModeChoice.SelectedIndex == 1;
            bool allowTempFiles = !persistTrust && localPairAllowFilesCheck != null && localPairAllowFilesCheck.Checked;
            BoBoLocalPairSession session = boboHostServer.BeginPairing(LocalPairLifetimeSeconds, persistTrust, allowTempFiles);
            localPairSession = session;
            localPairPin = session.Pin;
            localPairPinVisible = true;
            if (localPairEyeButton != null)
                Theme.ChangeGlyph(localPairEyeButton, Theme.Glyph.Eye);
            RefreshLocalPairPinDisplay(true);

            SyncLocalPairCancelButtonVisibility(true);
            localPairGenerateButton.Enabled = true;
            localPairGenerateButton.Text = "刷新配对码";
            localPairGenerateButton.AccessibleName = "刷新本机 4 位临时配对码";
            localPairStatusLabel.ForeColor = Theme.Success;
            string portHint = boboHostServer.IsUsingFallbackPort ? ("（端口 " + boboHostServer.ListeningPort + "）") : "";
            string scopeTag = persistTrust
                ? "记住此设备"
                : (allowTempFiles ? "仅本次·允许传文件" : "仅本次·禁传文件");
            localPairStatusLabel.Text = "已生成（" + scopeTag + "）" + portHint + " · 剩 " + session.RemainingSeconds + " 秒";
            localPairTimer.Start();
            SetStatus("已生成 4 位配对码（" + scopeTag + "，120 秒有效）：" + session.Pin + "，可点「复制并分享」发给对方。", Theme.PillTone.Success);
            ApplyHostSnapshotToUi();
            return Task.FromResult(0);
        }

        private Task LocalPairPrimaryActionAsync()
        {
            return BeginLocalPairingAsync();
        }

        private void CancelLocalPairing()
        {
            CancelLocalPairing("已取消等待，临时配对码已失效。");
        }

        private void CancelLocalPairing(string status)
        {
            localPairTimer.Stop();
            if (boboHostServer != null) boboHostServer.CancelPairing();
            localPairSession = null;
            localPairPin = null;
            RefreshLocalPairPinDisplay();
            if (localPairStatusLabel != null)
            {
                localPairStatusLabel.ForeColor = Theme.Muted;
                localPairStatusLabel.Text = status;
            }
            if (localPairGenerateButton != null)
            {
                localPairGenerateButton.Text = "生成配对码";
                localPairGenerateButton.AccessibleName = "生成配对码";
                localPairGenerateButton.Enabled = true;
            }
            SyncLocalPairCancelButtonVisibility(false);
        }

        private void SyncLocalPairCancelButtonVisibility(bool visible)
        {
            if (localPairCancelButton != null)
            {
                localPairCancelButton.Visible = visible;
                localPairCancelButton.Enabled = visible;
            }
            if (localPairActRowGrid == null || localPairCancelCol < 0 || localPairCancelGapCol < 0) return;
            float scale = initialScaleApplied ? CurrentDpiScale() : 1f;
            float gapW = visible ? (float)Math.Round(10f * scale) : 0f;
            float colW = visible ? (float)Math.Round(76f * scale) : 0f;
            if (Math.Abs(localPairActRowGrid.ColumnStyles[localPairCancelGapCol].Width - gapW) > 1f
                || Math.Abs(localPairActRowGrid.ColumnStyles[localPairCancelCol].Width - colW) > 1f)
            {
                localPairActRowGrid.SuspendLayout();
                localPairActRowGrid.ColumnStyles[localPairCancelGapCol].Width = gapW;
                localPairActRowGrid.ColumnStyles[localPairCancelCol].Width = colW;
                localPairActRowGrid.ResumeLayout(true);
            }
        }

        private void PollLocalPairingTick()
        {
            if (inSizeMoveLoop || IsDirectWindowDragging) return;
            BoBoLocalPairSession session = localPairSession;
            if (session == null || IsDisposed)
            {
                localPairTimer.Stop();
                return;
            }
            int rem = session.RemainingSeconds;
            if (rem <= 0 || session.IsExpired)
            {
                CancelLocalPairing("临时配对码已过期，请重新点击「生成配对码」。");
                SetStatus("本次 4 位临时配对码已过期，未授权新设备。", Theme.PillTone.Warning);
                return;
            }
            if (localPairStatusLabel != null)
            {
                localPairStatusLabel.ForeColor = Theme.Success;
                localPairStatusLabel.Text = "等待对方输入此 4 位码… 还剩 " + rem + " 秒";
            }
            RefreshLocalPairPinDisplay(false);
        }

        private void ShowAuthorizedPeersDialog()
        {
            List<BoBoAuthorizedPeer> list = BoBoIdentityStore.Default.ListAuthorizedPeers();
            float dpi = CurrentDpiScale();
            using (var dlg = Theme.CreateUnifiedDialog("BoBo远程 · 已授权设备管理", (int)Math.Round(540f * dpi), (int)Math.Round(390f * dpi), false, appIcon, dpi))
            {
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.BodyHost.BackColor = Theme.Workspace;

                var root = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Workspace, Padding = new Padding((int)Math.Round(18f * dpi)) };
                var title = Theme.Text("本机 BoBo 设备码：" + BoBoIdentityStore.Default.FormattedDeviceCode, Theme.TextSize.Section, Theme.Ink);
                title.Dock = DockStyle.Top;
                title.Height = (int)Math.Round(32f * dpi);

                var sub = Theme.Text("以下设备已完成双向 4 位配对码授权，双方同时打开 BoBo远程 时可直接连控；移除后需重新配对。", Theme.TextSize.Small, Theme.Muted);
                sub.Dock = DockStyle.Top;
                sub.Height = (int)Math.Round(38f * dpi);

                var listBox = new ListBox
                {
                    Dock = DockStyle.Fill,
                    Font = Theme.GetFont(Theme.TextSize.Body),
                    BackColor = Theme.Paper,
                    ForeColor = Theme.Ink,
                    BorderStyle = BorderStyle.FixedSingle,
                    IntegralHeight = false
                };

                Action reload = delegate
                {
                    list = BoBoIdentityStore.Default.ListAuthorizedPeers();
                    listBox.Items.Clear();
                    if (list.Count == 0)
                    {
                        listBox.Items.Add("（暂无已授权设备，生成 4 位配对码即可完成首次绑定）");
                    }
                    else
                    {
                        for (int i = 0; i < list.Count; i++)
                        {
                            BoBoAuthorizedPeer p = list[i];
                            listBox.Items.Add(p.DeviceName + "  |  码 " + BoBoIdentityStore.FormatDeviceCode(p.DeviceCode) + "  |  " + p.LastHost);
                        }
                    }
                };
                reload();

                var btnBar = new FlowLayoutPanel
                {
                    Dock = DockStyle.Bottom,
                    Height = (int)Math.Round(46f * dpi),
                    FlowDirection = FlowDirection.RightToLeft,
                    Padding = new Padding(0, (int)Math.Round(8f * dpi), 0, 0)
                };
                var closeBtn = Theme.Action("关闭", Theme.ButtonStyle.Primary);
                closeBtn.Width = (int)Math.Round(88f * dpi);
                closeBtn.Height = (int)Math.Round(34f * dpi);
                closeBtn.Click += delegate { dlg.Close(); };

                var revokeBtn = Theme.Action("撤销选中授权", Theme.ButtonStyle.Secondary);
                revokeBtn.Width = (int)Math.Round(128f * dpi);
                revokeBtn.Height = (int)Math.Round(34f * dpi);
                revokeBtn.Click += delegate
                {
                    int idx = listBox.SelectedIndex;
                    if (idx < 0 || idx >= list.Count) return;
                    BoBoAuthorizedPeer target = list[idx];
                    BoBoIdentityStore.Default.RevokePeer(target.NodeId);
                    if (boboHostServer != null)
                        boboHostServer.DisconnectPeer(target.NodeId, target.CertThumbprint, "您的远程控制授权已被主机撤销", "AUTH_REVOKED");
                    reload();
                    UpdateDiagnosticsUi();
                    SetStatus("已撤销 " + target.DeviceName + " 的远程控制授权。", Theme.PillTone.Info);
                };

                btnBar.Controls.Add(closeBtn);
                btnBar.Controls.Add(revokeBtn);

                root.Controls.Add(listBox);
                root.Controls.Add(sub);
                root.Controls.Add(title);
                root.Controls.Add(btnBar);
                dlg.BodyHost.Controls.Add(root);
                dlg.ShowDialog(this);
            }
        }

        private async Task StartBuiltInFileTransferAsync()
        {
            if (fileTransferBusy) return;
            string raw = (remoteId.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                SetStatus("请先输入对方的 9 位 BoBo 设备码或 IP 地址。", Theme.PillTone.Warning);
                remoteId.Focus();
                return;
            }
            string cleanHost;
            int targetPort;
            List<string> alternateEndpoints;
            string err;
            string expectedNodeId;
            string expectedThumbprint;
            if (!ResolveBoBoTargetEndpoint(raw, null, out cleanHost, out targetPort, out alternateEndpoints,
                out err, out expectedNodeId, out expectedThumbprint))
            {
                SetStatus(err ?? "无法解析目标主机地址，请输入有效 IP、端口或已发现的 9 位 BoBo 设备码。", Theme.PillTone.Warning);
                remoteId.Focus();
                return;
            }

            string[] selectedFiles = null;
            using (var ofd = new OpenFileDialog())
            {
                ofd.Title = "选择要发送到 " + Engines.FormatHostPort(cleanHost, targetPort) + " 的文件（支持多选）";
                ofd.CheckFileExists = true;
                ofd.Multiselect = true;
                if (ofd.ShowDialog(this) != DialogResult.OK || ofd.FileNames == null || ofd.FileNames.Length == 0) return;
                selectedFiles = ofd.FileNames;
            }

            fileTransferBusy = true;
            if (rustDeskConnectBtn != null) rustDeskConnectBtn.Enabled = false;
            SetStatus(selectedFiles.Length == 1
                ? ("正在通过 BoBo V6 TLS 1.2 通道发送 " + Path.GetFileName(selectedFiles[0]) + "…")
                : ("正在通过 BoBo V6 TLS 1.2 通道批量发送 " + selectedFiles.Length + " 个文件…"),
                Theme.PillTone.Info);
            try
            {
                int okCount = 0;
                string lastErr = "";
                string lastSavedName = "";
                for (int fi = 0; fi < selectedFiles.Length; fi++)
                {
                    if (IsDisposed) return;
                    string path = selectedFiles[fi];
                    int idxShown = fi + 1;
                    int totalShown = selectedFiles.Length;
                    string transferId = Guid.NewGuid().ToString("N").Substring(0, 16);
                    string prefix = totalShown > 1 ? ("(" + idxShown + "/" + totalShown + ") ") : "";

                    BoBoFileTransferProgress res = await BoBoStreamClient.SendFileWithFailoverAsync(
                        cleanHost,
                        targetPort,
                        alternateEndpoints,
                        path,
                        BoBoIdentityStore.Default,
                        delegate(BoBoFileTransferProgress p)
                        {
                            if (IsDisposed || !IsHandleCreated) return;
                            try
                            {
                                BeginInvoke(new Action(delegate
                                {
                                    if (IsDisposed) return;
                                    int pct = p.TotalBytes > 0 ? (int)Math.Min(100, (p.BytesTransferred * 100L) / p.TotalBytes) : 100;
                                    string resumeTag = p.Resumed ? "续传 " : "";
                                    SetStatus("正在" + resumeTag + "发送 " + prefix + p.FileName + "（" + pct + "%）…", Theme.PillTone.Info);
                                }));
                            }
                            catch { }
                        },
                        System.Threading.CancellationToken.None,
                        expectedNodeId,
                        expectedThumbprint,
                        transferId);

                    if (IsDisposed) return;
                    if (!res.IdentityConflict)
                    {
                        if (string.IsNullOrEmpty(expectedNodeId) && !string.IsNullOrEmpty(res.RemoteNodeId))
                            expectedNodeId = res.RemoteNodeId;
                        if (string.IsNullOrEmpty(expectedThumbprint) && !string.IsNullOrEmpty(res.RemoteThumbprint))
                            expectedThumbprint = res.RemoteThumbprint;
                    }
                    if (res.Completed)
                    {
                        okCount++;
                        lastSavedName = res.FileName;
                    }
                    else
                    {
                        lastErr = string.IsNullOrEmpty(res.Error) ? ("文件 " + Path.GetFileName(path) + " 发送失败。") : res.Error;
                        if (res.IdentityConflict) break;
                    }
                }

                if (okCount == selectedFiles.Length)
                {
                    recent.RememberRustDeskId(raw);
                    string doneText = okCount == 1
                        ? ("文件 " + lastSavedName + " 已通过 SHA-256 校验并安全送达对方「下载\\BoBoRemote」。")
                        : ("已批量发送 " + okCount + " 个文件并全部通过 SHA-256 校验，送达对方「下载\\BoBoRemote」。");
                    Remember(remoteId, recent.RustDeskIds, doneText, Theme.PillTone.Success);
                }
                else if (okCount > 0)
                {
                    SetStatus("已完成 " + okCount + "/" + selectedFiles.Length + " 个文件发送（部分失败：" + lastErr + "）", Theme.PillTone.Warning);
                }
                else
                {
                    SetStatus(string.IsNullOrEmpty(lastErr) ? "文件发送失败。" : lastErr, Theme.PillTone.Alert);
                }
            }
            finally
            {
                fileTransferBusy = false;
                if (!IsDisposed && rustDeskConnectBtn != null)
                    rustDeskConnectBtn.Enabled = !string.IsNullOrWhiteSpace(remoteId.Text);
            }
        }

        private QualityOption ResolveStreamQuality(BoBoConnectionRoute route)
        {
            if (quality.SelectedIndex == AutoQualityProfile)
            {
                if (route != null && route.PreferWeakNetworkProfile)
                    return QualityOptions[WeakNetProfile];

                int physW, physH, displayHz;
                QueryLocalPhysicalDisplayMode(out physW, out physH, out displayHz);
                bool isLanDirect = route != null && route.Kind == BoBoRouteKind.Lan && !route.PreferWeakNetworkProfile;
                int autoW = isLanDirect ? Math.Max(2880, physW) : Math.Min(2880, Math.Max(1920, physW));
                int autoH = isLanDirect ? Math.Max(1800, physH) : Math.Min(1800, Math.Max(1080, physH));
                int autoFps = isLanDirect ? Math.Min(240, Math.Max(60, displayHz)) : Math.Min(144, Math.Max(60, displayHz));
                int autoKbps = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.UltraHd, autoW, autoH, autoFps);
                autoKbps = Math.Max(isLanDirect ? 24000 : 16000, Math.Min(isLanDirect ? 100000 : 48000, autoKbps));
                return new QualityOption(
                    "自动超清 · " + autoH + "p" + autoFps + " · " + (autoKbps / 1000) + " Mbps",
                    autoW, autoH, autoFps, autoKbps);
            }
            return quality.SelectedItem as QualityOption ?? QualityOptions[WanWideProfile];
        }

        private void QueryLocalPhysicalDisplayMode(out int physW, out int physH, out int displayHz)
        {
            physW = 1920;
            physH = 1080;
            displayHz = 60;
            try
            {
                Screen scr = IsHandleCreated ? Screen.FromControl(this) : Screen.PrimaryScreen;
                if (scr != null)
                {
                    if (scr.Bounds.Width >= 640 && scr.Bounds.Height >= 480)
                    {
                        physW = scr.Bounds.Width;
                        physH = scr.Bounds.Height;
                    }
                    var dm = new DevModeStruct();
                    dm.dmSize = (short)Marshal.SizeOf(typeof(DevModeStruct));
                    if (EnumDisplaySettingsW(scr.DeviceName, -1, ref dm))
                    {
                        if (dm.dmPelsWidth >= 640 && dm.dmPelsHeight >= 480)
                        {
                            physW = dm.dmPelsWidth;
                            physH = dm.dmPelsHeight;
                        }
                        if (dm.dmDisplayFrequency >= 30 && dm.dmDisplayFrequency <= 360)
                        {
                            displayHz = dm.dmDisplayFrequency;
                        }
                    }
                }
            }
            catch { }
        }

        private Task StartStreamAsync(string confirmedHost, BoBoConnectionRoute route = null)
        {
            string message;
            string host = Engines.NormalizeHost(confirmedHost, out message);
            if (host == null)
            {
                SetStatus(message, Theme.PillTone.Warning);
                streamHost.Focus();
                return Task.FromResult(0);
            }

            StartNativeIntegratedStream(host, ResolveStreamQuality(route), route);
            return Task.FromResult(0);
        }

        private void StartNativeIntegratedStream(string host, QualityOption profile, BoBoConnectionRoute route)
        {
            string displayName = string.IsNullOrEmpty(clientPairHostName) ? host : clientPairHostName;
            string modeTag = profile.Height + "p" + profile.Fps + " · D3D11VA";
            int targetPort = (route != null && route.TargetPort > 0 && route.TargetPort <= 65535)
                ? route.TargetPort
                : BoBoProtocol.DefaultTcpPort;

            if (activeNativeStreamForm != null && !activeNativeStreamForm.IsDisposed)
            {
                if (string.Equals(activeNativeStreamForm.Host, host, StringComparison.OrdinalIgnoreCase)
                    && activeNativeStreamForm.TargetPort == targetPort)
                {
                    if (activeNativeStreamForm.WindowState == FormWindowState.Minimized)
                        activeNativeStreamForm.WindowState = FormWindowState.Normal;
                    activeNativeStreamForm.Activate();
                    return;
                }
                NativeStreamForm previous = activeNativeStreamForm;
                activeNativeStreamForm = null;
                previous.DisconnectAndClose(true);
            }

            bool autoModeSelected = (quality.SelectedIndex == AutoQualityProfile);
            bool followLocalSuper = (defaultResolutionMode == ControlResolutionMode.FollowLocal);
            bool autoIsLanDirect = route != null && route.Kind == BoBoRouteKind.Lan && !route.PreferWeakNetworkProfile;
            bool autoPreserveNative = !followLocalSuper && autoModeSelected && autoIsLanDirect;
            var nativeForm = new NativeStreamForm(
                host,
                displayName,
                profile.Width,
                profile.Height,
                profile.Fps,
                profile.BitrateKbps,
                modeTag,
                windowedStream,
                useAbsoluteMouse,
                showStreamStats,
                playAudioOnHost,
                UsesHevc(profile),
                appIcon ?? Icon,
                autoRemotePrivacyOnConnect,
                lockHostOnDisconnect,
                hideFloatBallInFullscreen,
                showFloatBallInWindowed,
                sendSystemShortcuts,
                miniWindowOpacity,
                followLocalSuper,
                targetPort,
                preferCompressedAudio,
                customBitrateKbps,
                autoModeSelected,
                autoPreserveNative,
                defaultResolutionMode,
                streamSharpnessPreset,
                autoClipboardSync,
                streamVolumePercent);

            if (route != null) nativeForm.SetRouteTransportHints(route);
            nativeForm.SetPinnedPeerIdentity(clientPairNodeId, clientPairThumbprint, clientPairAlternateEndpoints);

            nativeForm.LocalPrivacyActiveProvider = delegate { return privacyCurtain.IsActive; };
            nativeForm.FloatBallBoundsProvider = delegate
            {
                return (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed && activeStreamToolbar.Visible)
                    ? activeStreamToolbar.Bounds
                    : Rectangle.Empty;
            };
            nativeForm.ExternalControlCenterProvider = delegate
            {
                return (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
                    ? activeStreamToolbar.ActiveMenuSession
                    : null;
            };
            nativeForm.CloseExternalControlCenterRequested = delegate
            {
                if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
                    activeStreamToolbar.CloseControlCenter();
            };

            nativeForm.StreamConnected += delegate
            {
                if (IsDisposed || activeNativeStreamForm != nativeForm) return;
                SafeBeginInvoke(delegate
                {
                    if (activeNativeStreamForm != nativeForm) return;
                    if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
                    {
                        activeStreamToolbar.NotifyStreamConnected();
                    }
                    if (deviceCatalog != null && deviceCatalog.Unhide(nativeForm.Host, nativeForm.HostDisplayName))
                    {
                        try { deviceCatalog.Save(); } catch { }
                    }
                    RecordRecentSessionDisplayPeer(nativeForm);
                    Task _refreshOnConn = RefreshNetworkDevices();
                });
            };

            nativeForm.Activated += delegate
            {
                if (IsDisposed || activeNativeStreamForm != nativeForm) return;
                if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed && nativeForm.ShouldShowFloatingSquare)
                {
                    activeStreamToolbar.EnsureTopMostNoActivate();
                }
            };

            nativeForm.PlayerProcessStarted += delegate(int pid)
            {
                if (IsDisposed || activeNativeStreamForm != nativeForm) return;
                SafeBeginInvoke(delegate
                {
                    if (activeNativeStreamForm != nativeForm) return;
                    activeStreamPid = pid;
                    if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
                    {
                        activeStreamToolbar.UpdateSession(pid);
                    }
                    SyncActiveControlIndicators();
                });
            };

            nativeForm.MouseModeChanged += delegate(bool free)
            {
                if (IsDisposed || activeNativeStreamForm != nativeForm) return;
                SafeBeginInvoke(delegate
                {
                    if (activeNativeStreamForm != nativeForm) return;
                    useAbsoluteMouse = free;
                    if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
                        activeStreamToolbar.RefreshVisualState();
                });
            };

            nativeForm.ToolbarHotkeyPressed += delegate
            {
                if (IsDisposed || activeNativeStreamForm != nativeForm) return;
                SafeBeginInvoke(delegate
                {
                    if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
                        activeStreamToolbar.RevealFromHotkey();
                });
            };

            nativeForm.BoundsMoved += delegate
            {
                if (IsDisposed || activeNativeStreamForm != nativeForm) return;
                if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
                {
                    activeStreamToolbar.SetVisibleByMode(nativeForm.ShouldShowFloatingSquare);
                    activeStreamToolbar.RepositionToOwnerScreen();
                }
            };

            nativeForm.RestoreMainRequested += delegate
            {
                if (!IsDisposed) RestoreFromTray();
            };

            nativeForm.ToggleWindowedRequested += delegate
            {
                if (IsDisposed || activeNativeStreamForm != nativeForm) return;
                windowedStream = !windowedStream;
                SavePreferences();
                nativeForm.SetWindowedMode(windowedStream);
                if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
                {
                    activeStreamToolbar.SetVisibleByMode(nativeForm.ShouldShowFloatingSquare);
                    activeStreamToolbar.RefreshVisualState();
                }
            };

            nativeForm.ToggleHudRequested += delegate
            {
                if (IsDisposed || activeNativeStreamForm != nativeForm) return;
                showStreamStats = !showStreamStats;
                SavePreferences();
                nativeForm.SetHudVisible(showStreamStats);
                if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
                    activeStreamToolbar.RefreshVisualState();
            };

            nativeForm.ToggleLocalPrivacyRequested += delegate
            {
                if (!IsDisposed) TogglePrivacyCurtain(false);
            };

            nativeForm.HostAudioPreferenceChanged += delegate(bool onHost)
            {
                playAudioOnHost = onHost;
                SavePreferences();
            };

            nativeForm.AutoRemotePrivacyPreferenceChanged += delegate(bool on)
            {
                autoRemotePrivacyOnConnect = on;
                SavePreferences();
            };

            nativeForm.ResolutionModePreferenceChanged += delegate(ControlResolutionMode mode)
            {
                if (mode == ControlResolutionMode.FollowLocal || mode == ControlResolutionMode.FollowHost)
                {
                    defaultResolutionMode = mode;
                    if (defaultResolutionModeCombo != null && !defaultResolutionModeCombo.IsDisposed)
                    {
                        syncingResolutionModePref = true;
                        try { defaultResolutionModeCombo.SelectedIndex = mode == ControlResolutionMode.FollowLocal ? 1 : 0; }
                        finally { syncingResolutionModePref = false; }
                    }
                    SavePreferences();
                }
            };

            nativeForm.LockHostOnDisconnectPreferenceChanged += delegate(bool on)
            {
                lockHostOnDisconnect = on;
                SavePreferences();
            };

            nativeForm.HideFloatBallPreferenceChanged += delegate(bool hide)
            {
                hideFloatBallInFullscreen = hide;
                SavePreferences();
                if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
                    activeStreamToolbar.SetVisibleByMode(nativeForm.ShouldShowFloatingSquare);
            };

            nativeForm.ShowFloatBallWindowedPreferenceChanged += delegate(bool show)
            {
                showFloatBallInWindowed = show;
                SavePreferences();
                if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
                    activeStreamToolbar.SetVisibleByMode(nativeForm.ShouldShowFloatingSquare);
            };

            nativeForm.SendSysKeysPreferenceChanged += delegate(bool on)
            {
                sendSystemShortcuts = on;
                SavePreferences();
            };

            nativeForm.CustomBitratePreferenceChanged += delegate(int kbps)
            {
                customBitrateKbps = kbps;
                SavePreferences();
            };

            nativeForm.MiniOpacityPreferenceChanged += delegate(int pct)
            {
                miniWindowOpacity = pct;
                SavePreferences();
            };

            nativeForm.SharpnessPreferenceChanged += delegate(int pct)
            {
                streamSharpnessPreset = pct;
                SavePreferences();
            };

            nativeForm.AutoClipboardSyncPreferenceChanged += delegate(bool on)
            {
                autoClipboardSync = on;
                SavePreferences();
            };

            nativeForm.VolumePreferenceChanged += delegate(int vol)
            {
                streamVolumePercent = Math.Max(0, Math.Min(100, vol));
                SavePreferences();
            };

            nativeForm.StatusUpdated += delegate(string statusText)
            {
                SafeBeginInvoke(delegate { SetStatus(statusText, Theme.PillTone.Info); });
            };

            nativeForm.PairRequired += delegate(string targetHost)
            {
                SafeBeginInvoke(delegate
                {
                    RestoreFromTray();
                    ShowClientPairPrompt(targetHost, displayName, true, "该主机需要 4 位配对码授权。", route);
                });
            };

            nativeForm.SessionEnded += delegate
            {
                SafeBeginInvoke(delegate
                {
                    if (activeNativeStreamForm == nativeForm)
                    {
                        activeNativeStreamForm = null;
                        activeConnectionRoute = null;
                        ShowConnectionRouteHint(null);
                        activeStreamPid = 0;
                        activeStreamHost = "";
                        if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
                        {
                            activeStreamToolbar.CloseSafely();
                            activeStreamToolbar = null;
                        }
                        SyncActiveControlIndicators();
                        Task _refreshOnEnd = RefreshNetworkDevices();
                    }
                });
            };

            activeNativeStreamForm = nativeForm;
            activeConnectionRoute = route;
            TrackSessionRoute(nativeForm, route);
            activeStreamHost = host;
            activeStreamPid = 0;

            string routeLabel = route == null ? "指定地址" : route.Label;
            string note = "正在连接 " + displayName + " · " + routeLabel + " · " + profile.Height + "p / " + profile.Fps + " 帧";
            ConnectionTelemetry.RecordSubmitted("NativeV5", host, profile.Width,
                profile.Height, profile.Fps, profile.BitrateKbps, false, true, note);
            string rememberHost = (route != null && route.Kind == BoBoRouteKind.CustomRelay && !string.IsNullOrEmpty(clientPairDisplayInput))
                ? clientPairDisplayInput
                : host;
            recent.RememberMoonlightHost(rememberHost);
            Remember(streamHost, recent.MoonlightHosts, note, Theme.PillTone.Info);

            nativeForm.Show();
            ShowOrUpdateStreamToolbar(host, profile, 0, nativeForm);
            if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
            {
                activeStreamToolbar.SetNativeSessionAliveCallback(
                    delegate { return activeNativeStreamForm != null && !activeNativeStreamForm.IsDisposed; });
                activeStreamToolbar.SetVisibleByMode(nativeForm.ShouldShowFloatingSquare);
            }
            SyncActiveControlIndicators();
        }

        private StreamControlCenterModel BuildActiveControlCenterModel()
        {
            if (activeNativeStreamForm != null && !activeNativeStreamForm.IsDisposed)
                return activeNativeStreamForm.BuildControlCenterModel();

            QualityOption p = quality.SelectedItem as QualityOption ?? QualityOptions[0];
            Screen scr = Screen.FromControl(this) ?? Screen.PrimaryScreen;
            return new StreamControlCenterModel
            {
                HostDisplayName = string.IsNullOrEmpty(clientPairHostName) ? activeStreamHost : clientPairHostName,
                DisplayDeviceName = "显示屏 1 (" + (string.IsNullOrEmpty(clientPairHostName) ? activeStreamHost : clientPairHostName) + ")",
                LocalDisplayWidth = scr.Bounds.Width,
                LocalDisplayHeight = scr.Bounds.Height,
                HostNativeWidth = p.Width,
                HostNativeHeight = p.Height,
                CurrentWidth = p.Width,
                CurrentHeight = p.Height,
                BitrateKbps = p.BitrateKbps,
                CustomBitrateKbps = customBitrateKbps,
                Fps = p.Fps,
                SharpnessPreset = streamSharpnessPreset,
                AutoClipboardSync = autoClipboardSync,
                VolumePercent = streamVolumePercent,
                AudioMuted = streamVolumePercent <= 0,
                IsFullscreen = !windowedStream,
                MuteHostAudio = !playAudioOnHost,
                LocalPrivacyActive = privacyCurtain.IsActive,
                AutoRemotePrivacyOnConnect = autoRemotePrivacyOnConnect,
                LockHostOnDisconnect = lockHostOnDisconnect,
                SendSystemShortcuts = sendSystemShortcuts,
                MouseMode = useAbsoluteMouse ? ControlMouseMode.Free : ControlMouseMode.Locked,
                ShowNetworkStats = showStreamStats,
                HideFloatBallInFullscreen = hideFloatBallInFullscreen,
                ShowFloatBallInWindowed = showFloatBallInWindowed,
                OnSelectResolution = delegate(int w, int h, ControlResolutionMode mode) { RestartActiveStreamSession(); },
                OnSelectBitrate = delegate(int kbps, bool isAuto)
                {
                    int idx = kbps >= 28000 ? 6 : (kbps >= 20000 ? 4 : (kbps >= 14000 ? 2 : (kbps <= 6000 ? 3 : 0)));
                    SwitchActiveStreamQuality(idx);
                },
                OnSelectFps = delegate(int fps)
                {
                    int idx = fps >= 144 ? 7 : (fps >= 120 ? 6 : (fps >= 90 ? 4 : 0));
                    SwitchActiveStreamQuality(idx);
                },
                OnToggleMuteHostAudio = delegate(bool mute)
                {
                    playAudioOnHost = !mute;
                    SavePreferences();
                    RestartActiveStreamSession();
                },
                OnToggleLocalPrivacy = delegate { TogglePrivacyCurtain(false); },
                OnSelectMouseMode = delegate(ControlMouseMode m)
                {
                    useAbsoluteMouse = m != ControlMouseMode.Locked;
                    SavePreferences();
                    if (useAbsoluteMouse) Engines.ReleaseCursorClip();
                    RestartActiveStreamSession();
                },
                OnRestoreMainWindow = delegate { RestoreFromTray(); },
                OnToggleNetworkStats = delegate(bool on)
                {
                    showStreamStats = on;
                    SavePreferences();
                    RestartActiveStreamSession();
                },
                OnToggleHideFloatBallInFullscreen = delegate(bool hide)
                {
                    hideFloatBallInFullscreen = hide;
                    SavePreferences();
                    if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
                        activeStreamToolbar.SetVisibleByMode(!hide || windowedStream);
                },
                OnToggleFullscreen = delegate
                {
                    windowedStream = !windowedStream;
                    SavePreferences();
                    RestartActiveStreamSession();
                },
                OnDisconnect = delegate { DisconnectActiveStreamSession(); }
            };
        }

        private void ShowOrUpdateStreamToolbar(string host, QualityOption profile, int pid, Form ownerForm = null)
        {
            activeStreamHost = host ?? "";
            activeStreamPid = pid;
            SyncActiveControlIndicators();

            if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
            {
                if (ownerForm != null) activeStreamToolbar.SetOwnerForm(ownerForm);
                activeStreamToolbar.UpdateSession(pid);
                if (activeNativeStreamForm != null && !activeNativeStreamForm.IsDisposed)
                    activeStreamToolbar.SetVisibleByMode(activeNativeStreamForm.ShouldShowFloatingSquare);
                return;
            }

            activeStreamToolbar = new StreamToolbarOverlay(
                pid,
                string.IsNullOrEmpty(clientPairHostName) ? host : clientPairHostName,
                delegate { return useAbsoluteMouse; },
                delegate { return BuildActiveControlCenterModel(); },
                delegate
                {
                    useAbsoluteMouse = !useAbsoluteMouse;
                    SavePreferences();
                    if (useAbsoluteMouse) Engines.ReleaseCursorClip();
                    if (activeNativeStreamForm != null && !activeNativeStreamForm.IsDisposed)
                        activeNativeStreamForm.SetFreeMouse(useAbsoluteMouse);
                    else
                        RestartActiveStreamSession();
                },
                delegate
                {
                    windowedStream = !windowedStream;
                    SavePreferences();
                    if (activeNativeStreamForm != null && !activeNativeStreamForm.IsDisposed)
                    {
                        activeNativeStreamForm.SetWindowedMode(windowedStream);
                        if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
                            activeStreamToolbar.SetVisibleByMode(activeNativeStreamForm.ShouldShowFloatingSquare);
                    }
                    else
                    {
                        RestartActiveStreamSession();
                    }
                },
                delegate(bool hide)
                {
                    hideFloatBallInFullscreen = hide;
                    SavePreferences();
                    if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
                    {
                        bool show = activeNativeStreamForm != null && !activeNativeStreamForm.IsDisposed
                            ? activeNativeStreamForm.ShouldShowFloatingSquare
                            : (!hide || windowedStream);
                        activeStreamToolbar.SetVisibleByMode(show);
                    }
                },
                delegate { DisconnectActiveStreamSession(); },
                delegate
                {
                    activeStreamToolbar = null;
                    if (activeNativeStreamForm == null || activeNativeStreamForm.IsDisposed)
                    {
                        activeStreamPid = 0;
                        activeStreamHost = "";
                    }
                    SyncActiveControlIndicators();
                });
            activeStreamToolbar.MenuOpening += delegate
            {
                if (activeNativeStreamForm != null && !activeNativeStreamForm.IsDisposed)
                    activeNativeStreamForm.CloseTopBarControlCenter();
            };
            if (ownerForm != null) activeStreamToolbar.SetOwnerForm(ownerForm);
            if (activeNativeStreamForm != null && !activeNativeStreamForm.IsDisposed)
                activeStreamToolbar.SetVisibleByMode(activeNativeStreamForm.ShouldShowFloatingSquare);
            activeStreamToolbar.StartWatching();
        }

        private void SyncActiveControlIndicators()
        {
            if (IsDisposed) return;
            bool nativeActive = activeNativeStreamForm != null && !activeNativeStreamForm.IsDisposed;
            bool controlling = nativeActive || (activeStreamPid > 0 && Engines.IsProcessAlive(activeStreamPid));
            if (!controlling && activeStreamPid > 0)
            {
                activeStreamPid = 0;
                activeStreamHost = "";
            }
            bool anyActive = controlling || hostCurrentlyControlled;

            if (topDisconnectBtn != null && topBarGrid != null && topDisconnectCol >= 0 && topDisconnectGapCol >= 0)
            {
                string label = controlling ? "退出控制" : "断开被控";
                if (topDisconnectBtn.Text != label) topDisconnectBtn.Text = label;
                if (topDisconnectBtn.Visible != anyActive)
                {
                    topDisconnectBtn.Visible = anyActive;
                    float scale = CurrentDpiScale();
                    topBarGrid.SuspendLayout();
                    topBarGrid.ColumnStyles[topDisconnectCol].Width = anyActive ? (float)Math.Round(102f * scale) : 0f;
                    topBarGrid.ColumnStyles[topDisconnectGapCol].Width = anyActive ? (float)Math.Round(6f * scale) : 0f;
                    topBarGrid.ResumeLayout(true);
                }
            }

            if (detailPreviewCanvas != null)
            {
                bool controllingDetail = controlling
                    && !string.IsNullOrEmpty(detailDeviceAddress)
                    && string.Equals(activeStreamHost, detailDeviceAddress, StringComparison.OrdinalIgnoreCase);
                detailPreviewCanvas.SetControlling(controllingDetail);
            }
            UpdateAssistConnectButtons();
        }

        private bool streamQualityOrRestartBusy;

        private async void SwitchActiveStreamQuality(int newIndex)
        {
            if (newIndex < 0 || newIndex >= QualityOptions.Length) return;
            if (streamQualityOrRestartBusy) return;
            streamQualityOrRestartBusy = true;
            try
            {
                quality.SelectedIndex = newIndex;
                SavePreferences();
                if (activeNativeStreamForm != null && !activeNativeStreamForm.IsDisposed)
                {
                    QualityOption p = ResolveStreamQuality(activeConnectionRoute);
                    string modeTag = p.Height + "p" + p.Fps + " · D3D11VA";
                    if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
                        activeStreamToolbar.UpdateSession(activeNativeStreamForm.PlayerPid);
                    await activeNativeStreamForm.SwitchQualityAsync(p.Width, p.Height, p.Fps, p.BitrateKbps, modeTag);
                    return;
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed) SetStatus("切换画质失败：" + ex.Message, Theme.PillTone.Warning);
                return;
            }
            finally
            {
                streamQualityOrRestartBusy = false;
            }
            RestartActiveStreamSession();
        }

        private async void RestartActiveStreamSession()
        {
            if (streamQualityOrRestartBusy) return;
            string target = activeStreamHost;
            if (string.IsNullOrEmpty(target)) return;
            streamQualityOrRestartBusy = true;
            try
            {
                if (activeNativeStreamForm != null && !activeNativeStreamForm.IsDisposed)
                {
                    var p = ResolveStreamQuality(activeConnectionRoute);
                    await activeNativeStreamForm.SwitchQualityAsync(p.Width, p.Height, p.Fps, p.BitrateKbps, p.Height + "p" + p.Fps + " · D3D11VA");
                    return;
                }
                activeStreamPid = 0;
                if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
                    activeStreamToolbar.PauseWatchingForRestart();
                if (!IsDisposed)
                {
                    await StartStreamAsync(target, activeConnectionRoute);
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed) SetStatus("重连远程会话失败：" + ex.Message, Theme.PillTone.Warning);
            }
            finally
            {
                streamQualityOrRestartBusy = false;
            }
        }

        private void DisconnectActiveStreamSession()
        {
            NativeStreamForm nativeForm = activeNativeStreamForm;
            activeNativeStreamForm = null;
            activeConnectionRoute = null;
            ShowConnectionRouteHint(null);
            activeStreamPid = 0;
            activeStreamHost = "";
            Engines.ReleaseCursorClip();
            if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
            {
                activeStreamToolbar.CloseSafely();
                activeStreamToolbar = null;
            }
            if (nativeForm != null && !nativeForm.IsDisposed)
            {
                nativeForm.DisconnectAndClose(true);
            }
            SyncActiveControlIndicators();
            SetStatus("已退出远程控制，BoBo V6 加密会话已断开。", Theme.PillTone.Info);
            deviceBanner.Set("已退出远程控制，BoBo V6 加密会话已断开。", Theme.PillTone.Info);
            RestoreFromTray();
        }

        private void DisconnectAllRemoteSessionsFromUi()
        {
            NativeStreamForm nativeForm = activeNativeStreamForm;
            bool hadNative = nativeForm != null && !nativeForm.IsDisposed;
            activeNativeStreamForm = null;
            activeConnectionRoute = null;
            ShowConnectionRouteHint(null);
            activeStreamPid = 0;
            activeStreamHost = "";
            Engines.ReleaseCursorClip();
            if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
            {
                activeStreamToolbar.CloseSafely();
                activeStreamToolbar = null;
            }
            if (hadNative)
            {
                nativeForm.DisconnectAndClose(true);
            }
            bool hadHostSession = boboHostServer != null && boboHostServer.HasActiveRemoteSession;
            if (hadHostSession)
            {
                boboHostServer.DisconnectAllActiveStreams("本机用户主动断开远控", "HOST_USER_DISCONNECT");
                hostCurrentlyControlled = false;
            }
            SyncActiveControlIndicators();
            string msg = (hadNative || hadHostSession) ? "已断开所有进行中的 BoBo 远控会话。" : "当前没有进行中的远控会话。";
            Theme.PillTone tone = (hadNative || hadHostSession) ? Theme.PillTone.Success : Theme.PillTone.Info;
            SetStatus(msg, tone);
            deviceBanner.Set(msg, tone);
        }

        /// <summary>
        /// 退出 BoBo远程 时，双端同步收尾远控会话并立即关闭内置 49810 监听端口，
        /// 从物理层面杜绝软件未打开时被任何设备连控。
        /// </summary>
        private void TeardownRemoteSessionsOnExit()
        {
            if (remoteSessionsTornDown) return;
            remoteSessionsTornDown = true;

            NativeStreamForm nativeForm = activeNativeStreamForm;
            activeNativeStreamForm = null;
            activeStreamPid = 0;
            activeStreamHost = "";
            if (activeStreamToolbar != null && !activeStreamToolbar.IsDisposed)
            {
                activeStreamToolbar.CloseSafely();
                activeStreamToolbar = null;
            }
            if (nativeForm != null && !nativeForm.IsDisposed)
            {
                try { nativeForm.DisconnectAndClose(true); } catch { }
            }

            BoBoHostServer server = boboHostServer;
            boboHostServer = null;
            if (server != null)
            {
                try { server.Dispose(); } catch { }
            }
            try
            {
                BoBoEmbeddedTailnet.Default.StateChanged -= OnEmbeddedTailnetStateChanged;
                BoBoEmbeddedTailnet.Default.Dispose();
            }
            catch { }
            try { BoBoCoreInterop.SetPrivacyInputBlock(false, null); } catch { }
            try { BoBoCoreInterop.RestoreSuperDisplay(); } catch { }
            try { PrivacyDisplayDimmer.RestoreAllSync(); } catch { }
        }

        private static void RestoreRecents(ComboBox combo, List<string> entries)
        {
            foreach (var entry in entries) combo.Items.Add(entry);
        }

        private void Remember(ComboBox combo, List<string> entries, string note, Theme.PillTone tone = Theme.PillTone.Success)
        {
            for (int i = combo.Items.Count - 1; i >= 0; i--)
            {
                if (combo.Items[i] is string) combo.Items.RemoveAt(i);
            }
            for (int i = 0; i < entries.Count; i++) combo.Items.Insert(i, entries[i]);
            if (entries.Count > 0) combo.SelectedIndex = 0;
            try
            {
                recent.Save();
                RefreshAssistRecentChips();
                SetStatus(note, tone);
            }
            catch (IOException) { SetStatus(note + " 本次地址暂未保存。", tone == Theme.PillTone.Success ? Theme.PillTone.Warning : tone); }
            catch (UnauthorizedAccessException) { SetStatus(note + " 本次地址暂未保存。", tone == Theme.PillTone.Success ? Theme.PillTone.Warning : tone); }
        }

        private string SelectedHost()
        {
            var item = streamHost.SelectedItem as PeerOption;
            return item != null && streamHost.Text == item.ToString() ? item.Address : streamHost.Text;
        }

        private async Task DiscoverPeers()
        {
            discover.Enabled = false;
            if (boboHostServer != null) boboHostServer.SendDiscoveryProbeNow();
            SetStatus("正在扫描局域网在线 BoBo远程 设备与 Tailscale 组网设备…", Theme.PillTone.Info);
            try
            {
                await Task.Delay(350);
                List<BoBoDiscoveredPeer> lanList = boboHostServer != null
                    ? boboHostServer.GetDiscoveredLanPeers()
                    : new List<BoBoDiscoveredPeer>();
                TailnetLoadResult result = await Task.Run(() => Tailscale.LoadPeers(4200));
                if (IsDisposed) return;

                string kept = SelectedHost();
                int foundCount = 0;
                var seenHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                streamHost.BeginUpdate();
                try
                {
                    streamHost.Items.Clear();
                    foreach (BoBoDiscoveredPeer lp in lanList)
                    {
                        if (string.IsNullOrWhiteSpace(lp.Host)) continue;
                        seenHosts.Add(lp.Host);
                        var synth = new TsPeer
                        {
                            HostName = lp.DeviceName + " (BoBo V6 · " + BoBoIdentityStore.FormatDeviceCode(lp.DeviceCode) + ")",
                            Ip = lp.Host,
                            Online = lp.AllowIncoming,
                            LinkText = lp.AllowIncoming ? "局域网直连 · BoBo V6 在线" : "局域网 · 已关闭被控"
                        };
                        streamHost.Items.Add(new PeerOption(synth));
                        foundCount++;
                    }
                    if (result.Ok && result.Peers != null)
                    {
                        foreach (var peer in result.Peers)
                        {
                            if (!string.IsNullOrWhiteSpace(peer.Ip) && seenHosts.Add(peer.Ip))
                            {
                                streamHost.Items.Add(new PeerOption(peer));
                                foundCount++;
                            }
                        }
                    }
                    foreach (string entry in recent.MoonlightHosts)
                    {
                        if (!string.IsNullOrWhiteSpace(entry) && seenHosts.Add(entry.Trim()))
                        {
                            streamHost.Items.Add(entry);
                        }
                    }
                    streamHost.SelectedIndex = -1;
                    streamHost.Text = kept;
                }
                finally { streamHost.EndUpdate(); }

                if (foundCount == 0)
                {
                    SetStatus("暂未发现其他已打开 BoBo远程 的同网设备，可直接输入对方 9 位 BoBo 设备码或 IP。", Theme.PillTone.Info);
                    return;
                }
                SetStatus("已发现 " + foundCount + " 台同网设备，请选择并连接。", Theme.PillTone.Success);
                if (Visible && !IsDisposed && Form.ActiveForm == this && streamHost.Visible && streamHost.Enabled)
                {
                    streamHost.Focus();
                    streamHost.DroppedDown = true;
                }
            }
            catch
            {
                if (!IsDisposed) SetStatus("扫描设备时出现异常，可直接手动输入对方 IP 或设备码。", Theme.PillTone.Warning);
            }
            finally
            {
                if (!IsDisposed) discover.Enabled = true;
            }
        }

        private async Task ProbeLink()
        {
            string rawTarget = SelectedHost();
            if (string.IsNullOrWhiteSpace(rawTarget)
                && SelectedConnectionRoute == BoBoRoutePreference.CustomRelayFallback
                && customRelayStore != null && customRelayStore.Relays.Count > 0)
            {
                await ProbeAndSelectBestCustomRelayAsync();
                return;
            }

            string error;
            string target = Engines.NormalizeHost(rawTarget, out error);
            if (target == null)
            {
                SetStatus(error, Theme.PillTone.Warning);
                streamHost.Focus();
                return;
            }
            discover.Enabled = false;
            SetStatus("正在探测到 " + target + " 的链路路径与往返延迟…", Theme.PillTone.Info);
            try
            {
                LinkProbeResult result = await Task.Run(() => Tailscale.Probe(target, 8000));
                if (!IsDisposed)
                {
                    Theme.PillTone tone;
                    if (result.Status == LinkProbeStatus.Reachable) tone = Theme.PillTone.Success;
                    else if (result.Status == LinkProbeStatus.Failed) tone = Theme.PillTone.Alert;
                    else tone = Theme.PillTone.Warning;
                    SetStatus(result.Text, tone);
                }
            }
            catch
            {
                if (!IsDisposed) SetStatus("链路探测失败，请检查双方网络或 Tailscale 登录状态。", Theme.PillTone.Alert);
            }
            finally
            {
                if (!IsDisposed) discover.Enabled = true;
            }
        }

        private void SetStatus(string text, Theme.PillTone tone)
        {
            assistBanner.Set(text, tone);
            bool show = !string.IsNullOrWhiteSpace(text);
            if (assistBanner.Visible != show) assistBanner.Visible = show;
            if (assistDesk != null && assistBannerRowIndex >= 0 && assistBannerRowIndex < assistDesk.RowStyles.Count)
            {
                float targetH = show ? DevicePixels(42) : 0f;
                if (Math.Abs(assistDesk.RowStyles[assistBannerRowIndex].Height - targetH) > 0.5f)
                {
                    assistDesk.RowStyles[assistBannerRowIndex].Height = targetH;
                    LayoutAssistDesk();
                }
            }
        }

        private void OpenGuide(string preferredFile = "低延迟调优与防窥指南.md")
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, preferredFile);
            if (!File.Exists(path))
                path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "README.md");
            if (File.Exists(path))
            {
                try
                {
                    var editor = Path.Combine(Environment.SystemDirectory, "notepad.exe");
                    var start = new ProcessStartInfo(editor, "\"" + path + "\"") { UseShellExecute = false };
                    using (Process reader = Process.Start(start)) { }
                    return;
                }
                catch (System.ComponentModel.Win32Exception) { }
            }
            MessageBox.Show(this,
                "远程连接与文件互传：在「远程控制」输入对方 9 位 BoBo 设备码或局域网/Tailscale IP，首次将通过 4 位临时配对码完成 TLS 1.2 双端授权。\n低延迟串流：默认启用加密 UDP+FEC 与 D3D11VA 硬解，并支持超级屏自适应无黑边。\n防窥保护：在「防窥与显示」开启防窥壁纸与物理键鼠锁，快捷键 Ctrl+Alt+Shift+P 随时紧急退出。",
                "BoBo远程 使用与调优指南", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private static void RunOnEnter(ComboBox combo, Button button, KeyEventArgs args)
        {
            if (args.KeyCode != Keys.Enter || combo.DroppedDown) return;
            args.SuppressKeyPress = true;
            if (button.Enabled) button.PerformClick();
        }

        private bool UsesHevc(QualityOption profile)
        {
            return profile.Fps >= 90 || profile.Width >= 3840 || preferHevc;
        }

        private void UpdateStreamHint()
        {
            var selected = quality.SelectedItem as QualityOption;
            if (selected == null) return;
            streamModeBadge.UpdateStatus("V6 全内置内核 · 端口 49810", Theme.PillTone.Success);
            streamHint.Text = quality.SelectedIndex == AutoQualityProfile
                ? "按直连/中继路线与屏幕物理刷新率（最高 240Hz）自动匹配超清分辨率与码率。"
                : "优先使用 UDP+FEC，连接后可在性能浮层查看传输协议。";
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (IsDisposed) return;
            Action apply = delegate
            {
                if (IsDisposed) return;
                if (e.Reason == SessionSwitchReason.SessionLock)
                {
                    HandleSessionLocked();
                }
                else if (e.Reason == SessionSwitchReason.SessionUnlock)
                {
                    HandleSessionUnlocked();
                }
            };
            if (InvokeRequired)
            {
                try { BeginInvoke(apply); } catch { }
            }
            else
            {
                apply();
            }
        }

        private void HandleSessionLocked()
        {
            if (IsDisposed) return;
            StopDisconnectLockVerifyTimer();
            bool wasPendingLock = pendingDisconnectLockBanner;
            pendingDisconnectLockBanner = false;
            bool curtainWasActive = privacyCurtain.IsActive && !privacyCurtain.IsPreview;
            if (!privacyGuard.SessionLocked || curtainWasActive)
            {
                privacyGuard.OnSessionLock(curtainWasActive);
            }
            ClearPrivacyButtonFocus();
            // 任何锁屏动作（快捷键自动锁屏、Win+L 或系统锁屏）均立刻撤销物理屏防窥幕布，确保解锁回到桌面时不残留遮挡
            if (privacyCurtain.IsActive)
            {
                privacyCurtain.Deactivate(false);
            }
            UpdatePrivacyIndicators();
            if (wasPendingLock)
            {
                const string lockOkMsg = "远控会话已结束，已确认 Windows 自动锁屏。";
                ShowDisplayBanner(lockOkMsg, Theme.PillTone.Info);
                deviceBanner.Set(lockOkMsg, Theme.PillTone.Info);
            }
        }

        private void HandleSessionUnlocked()
        {
            if (IsDisposed) return;
            DateTime nowUtc = DateTime.UtcNow;
            bool hadCurtain = privacyCurtain.IsActive && !privacyCurtain.IsPreview;
            bool duplicateUnlock = !privacyGuard.SessionLocked
                && lastSessionUnlockUtc != DateTime.MinValue
                && (nowUtc - lastSessionUnlockUtc).TotalMilliseconds < 1000.0;
            if (duplicateUnlock && !privacyCurtain.IsActive)
            {
                return;
            }

            lastSessionUnlockUtc = nowUtc;
            privacyGuard.OnSessionUnlock(nowUtc);
            ClearPrivacyButtonFocus();
            // 解锁进入桌面后无条件保证防窥屏关闭，防止防窥层残留或被锁屏前后竞态重新拉起
            if (privacyCurtain.IsActive)
            {
                privacyCurtain.Deactivate(false);
            }
            UpdatePrivacyIndicators();
            if (hadCurtain)
            {
                ShowDisplayBanner("已解锁返回桌面，防窥屏壁纸已自动关闭。", Theme.PillTone.Info);
            }
        }

        private void BindPrivacyToggleButton(Button button)
        {
            if (button == null) return;
            button.MouseDown += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    lastPrivacyPointerControl = button;
                    lastPrivacyPointerDownUtc = DateTime.UtcNow;
                }
            };
            button.Click += delegate
            {
                bool pointerTriggered = false;
                if (lastPrivacyPointerControl == button
                    && lastPrivacyPointerDownUtc != DateTime.MinValue
                    && (DateTime.UtcNow - lastPrivacyPointerDownUtc).TotalMilliseconds <= 2000.0)
                {
                    try
                    {
                        pointerTriggered = button.ClientRectangle.Contains(button.PointToClient(Cursor.Position));
                    }
                    catch { pointerTriggered = true; }
                }
                lastPrivacyPointerControl = null;
                TogglePrivacyCurtain(false, pointerTriggered);
            };
        }

        private void ClearPrivacyButtonFocus()
        {
            try
            {
                Control active = ActiveControl;
                if (active != null && (active == toggleCurtainBtn || active == topPrivacyBtn))
                {
                    ActiveControl = null;
                }
            }
            catch { }
        }

        private void SyncRemoteGuardTimer()
        {
            if (!remoteGuardTimer.Enabled) remoteGuardTimer.Start();
            if (!privacyConfig.AutoOnRemote)
            {
                bool wasAuto = privacyGuard.AutoActivated;
                privacyGuard.OnAutoGuardDisabled();
                if (wasAuto && privacyCurtain.IsActive && !privacyCurtain.IsPreview)
                {
                    privacyCurtain.Deactivate(false);
                }
            }
            UpdatePrivacyIndicators();
            SyncActiveControlIndicators();
        }

        /// <summary>双向核对系统真实锁屏态：既能从过期锁屏态自愈解锁，也能在重启/漏收 SessionLock 时立刻同步锁屏态并撤下防窥层。</summary>
        private void ReconcileLiveSessionLockState()
        {
            try
            {
                if (BoBoCoreInterop.IsCurrentSessionConfirmedLocked())
                {
                    if (!privacyGuard.SessionLocked || (privacyCurtain != null && privacyCurtain.IsActive))
                    {
                        HandleSessionLocked();
                    }
                    return;
                }
                if (privacyGuard.SessionLocked && BoBoCoreInterop.IsInputDesktopAccessible())
                {
                    privacyGuard.ReconcileUnlockedFromOs();
                }
            }
            catch { }
        }

        /// <summary>主控端发起的幂等「立即开启被控端防窥」指令：返回遮罩与硬件键鼠锁定实际生效状态。</summary>
        private bool ActivatePrivacyFromRemoteCommand()
        {
            if (IsDisposed) return false;
            ReconcileLiveSessionLockState();
            if (privacyGuard.SessionLocked)
                return privacyCurtain != null && privacyCurtain.IsActive && !privacyCurtain.IsPreview;
            if (privacyCurtain.IsActive && !privacyCurtain.IsPreview) return true;
            if (privacyConfig.AutoOnRemote) privacyGuard.OnAutoSessionActivated();
            else privacyGuard.OnManualActivate();
            ClearPrivacyButtonFocus();
            string msg;
            bool ok = privacyCurtain.Activate(privacyConfig, false, out msg);
            if (!ok) privacyGuard.ResetAutoRetryAfterTransientFailure();
            bool actuallyActive = ok && privacyCurtain.IsActive && !privacyCurtain.IsPreview;
            ShowDisplayBanner(actuallyActive ? "主控端已触发防窥模式，本机物理屏已瞬间遮挡。" : (msg ?? "开启防窥壁纸失败。"),
                actuallyActive ? Theme.PillTone.Success : Theme.PillTone.Alert);
            return actuallyActive;
        }

        /// <summary>主控端发起的幂等「立即关闭被控端防窥」指令：返回取消后的实际防窥状态（成功关闭返回 false）。</summary>
        private bool DeactivatePrivacyFromRemoteCommand()
        {
            if (IsDisposed) return false;
            if (!privacyCurtain.IsActive) return false;
            privacyGuard.OnManualExit(DateTime.UtcNow);
            ClearPrivacyButtonFocus();
            privacyCurtain.Deactivate(false);
            bool stillActive = privacyCurtain.IsActive && !privacyCurtain.IsPreview;
            ShowDisplayBanner(stillActive ? "退出防窥遮罩未完全成功。" : "主控端已关闭防窥模式。",
                stillActive ? Theme.PillTone.Warning : Theme.PillTone.Info);
            return stillActive;
        }

        private Task PollRemoteGuardTick()
        {
            if (guardPollBusy || inSizeMoveLoop || IsDisposed) return Task.FromResult(0);
            guardPollBusy = true;
            long pollGeneration = privacyGuard.Generation;
            try
            {
                long nowTicks = Stopwatch.GetTimestamp();
                if (lastHostSelfHealTicks == 0 || ((nowTicks - lastHostSelfHealTicks) * 1000.0 / Stopwatch.Frequency) >= 3000.0)
                {
                    lastHostSelfHealTicks = nowTicks;
                    if (boboHostServer == null || !boboHostServer.IsRunning)
                    {
                        EnsureBoBoHostServerStarted();
                    }
                    else if (boboHostServer.IsUsingFallbackPort && !boboHostServer.HasActiveRemoteSession)
                    {
                        if (boboHostServer.TryPromoteToRequestedPort())
                        {
                            BoBoEmbeddedTailnet.Default.SetForwardTargetPorts(boboHostServer.ListeningPort, boboHostServer.ListeningUdpPort);
                            ApplyHostSnapshotToUi();
                        }
                    }
                }

                bool activeSession = boboHostServer != null && boboHostServer.HasActiveRemoteSession;
                if (hostCurrentlyControlled != activeSession)
                {
                    hostCurrentlyControlled = activeSession;
                }
                SyncActiveControlIndicators();

                ReconcileLiveSessionLockState();
                if (!privacyConfig.AutoOnRemote || privacyGuard.SessionLocked) return Task.FromResult(0);

                PrivacyGuardAction action = privacyGuard.EvaluateAutoGuardPoll(
                    pollGeneration, activeSession, privacyCurtain.IsActive, privacyCurtain.IsPreview,
                    privacyConfig.AutoOnRemote, DateTime.UtcNow);

                if (action == PrivacyGuardAction.ActivateAuto)
                {
                    ClearPrivacyButtonFocus();
                    string msg;
                    if (privacyCurtain.Activate(privacyConfig, false, out msg))
                    {
                        ShowDisplayBanner(msg, Theme.PillTone.Success);
                        if (boboHostServer != null) boboHostServer.NotifyPrivacyStateChanged(true);
                    }
                    else
                    {
                        privacyGuard.ResetAutoRetryAfterTransientFailure();
                        if (boboHostServer != null) boboHostServer.NotifyPrivacyStateChanged(false);
                    }
                }
                else if (action == PrivacyGuardAction.DeactivateAuto && !pendingDisconnectLockBanner && privacyConfig.DisconnectAction != HostDisconnectAction.KeepPrivacyCurtain)
                {
                    ClearPrivacyButtonFocus();
                    privacyCurtain.Deactivate(false);
                    if (boboHostServer != null) boboHostServer.NotifyPrivacyStateChanged(false);
                    ShowDisplayBanner("远控会话已结束，已自动收起防窥壁纸。", Theme.PillTone.Info);
                }
            }
            catch { }
            finally { guardPollBusy = false; }
            return Task.FromResult(0);
        }

        internal void TogglePrivacyCurtain(bool fromLocalHotkey)
        {
            TogglePrivacyCurtain(fromLocalHotkey, !fromLocalHotkey);
        }

        internal void TogglePrivacyCurtain(bool fromLocalHotkey, bool pointerTriggered)
        {
            DateTime nowUtc = DateTime.UtcNow;
            if (privacyCurtain.IsActive)
            {
                bool triggerLock = fromLocalHotkey && !privacyCurtain.IsPreview;
                privacyGuard.OnManualExit(nowUtc);
                ClearPrivacyButtonFocus();
                privacyCurtain.Deactivate(triggerLock);
                if (boboHostServer != null) boboHostServer.NotifyPrivacyStateChanged(privacyCurtain.IsActive && !privacyCurtain.IsPreview);
                ShowDisplayBanner(triggerLock && privacyConfig.LockOnLocalExit
                    ? "已退出防窥屏并触发锁屏，解锁返回桌面后防窥将保持关闭。"
                    : "已退出防窥屏壁纸。", Theme.PillTone.Info);
                return;
            }
            if (fromLocalHotkey && !privacyGuard.CanActivateFromHotkey(nowUtc))
            {
                return;
            }
            if (!fromLocalHotkey && !privacyGuard.CanActivateFromUi(nowUtc, pointerTriggered))
            {
                return;
            }
            privacyGuard.OnManualActivate();
            ClearPrivacyButtonFocus();
            string msg;
            bool ok = privacyCurtain.Activate(privacyConfig, false, out msg);
            if (!ok) privacyGuard.OnManualExit(nowUtc);
            if (boboHostServer != null) boboHostServer.NotifyPrivacyStateChanged(ok && privacyCurtain.IsActive && !privacyCurtain.IsPreview);
            ShowDisplayBanner(msg, ok ? Theme.PillTone.Success : Theme.PillTone.Alert);
        }

        private void OnPrivacyCurtainStateChanged()
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action(UpdatePrivacyIndicators)); } catch { }
                return;
            }
            UpdatePrivacyIndicators();
        }

        internal static bool ShouldOwnerHandleWheel(IntPtr ownerHandle, IntPtr msgRoot, IntPtr cursorRoot, bool ownerIsActive, bool hasOwnerOpenCombo)
        {
            if (ownerIsActive && hasOwnerOpenCombo) return true;
            if (msgRoot != IntPtr.Zero && msgRoot != ownerHandle) return false;
            if (cursorRoot != IntPtr.Zero && cursorRoot != ownerHandle) return false;
            return true;
        }

        /// <summary>
        /// 统一窗口消息过滤器：
        /// 1. 鼠标滚轮全局路由到当前 SlimScrollViewport；
        /// 2. 纯无边框窗体的 8 方向边缘/四角平滑拉伸与光标反馈（零经典标题栏残留）。
        /// </summary>
        private sealed class WindowMessageFilter : IMessageFilter
        {
            private const int WmMouseWheel = 0x020A;
            private const int WmMouseMove = 0x0200;
            private const int WmLButtonDown = 0x0201;
            private const int WmLButtonUp = 0x0202;
            private const int WmCaptureChanged = 0x0215;
            private const uint GaRoot = 2u;

            private enum ResizeEdge { None, Left, Right, Top, Bottom, TopLeft, TopRight, BottomLeft, BottomRight }

            private readonly MainForm owner;
            private ResizeEdge activeEdge = ResizeEdge.None;
            private Point dragStartScreen;
            private Rectangle dragStartBounds;
            private long lastResizeTicks;
            private bool cursorOverrideActive;

            internal WindowMessageFilter(MainForm owner) { this.owner = owner; }

            public bool PreFilterMessage(ref Message m)
            {
                if (owner.IsDisposed || !owner.Visible) return false;
                if (owner.IsDirectWindowDragging) return false;

                if (m.Msg == WmMouseWheel)
                {
                    return HandleWheel(ref m);
                }

                if (activeEdge != ResizeEdge.None)
                {
                    if (m.Msg == WmMouseMove)
                    {
                        ApplyResizeDrag(Control.MousePosition, false);
                        return true;
                    }
                    if (m.Msg == WmLButtonUp || m.Msg == WmCaptureChanged)
                    {
                        EndResizeDrag(m.Msg == WmLButtonUp);
                        return m.Msg == WmLButtonUp;
                    }
                }

                if (owner.WindowState != FormWindowState.Normal) return false;
                if (Form.ActiveForm != owner && m.Msg == WmLButtonDown)
                {
                    // Allow click-through focus unless strictly on outer border
                }

                if (m.Msg == WmMouseMove)
                {
                    if (!IsMessageForOwnerTree(m.HWnd))
                    {
                        ClearResizeCursor();
                        return false;
                    }
                    ResizeEdge hover = HitTestEdge(Control.MousePosition);
                    if (hover != ResizeEdge.None)
                    {
                        Cursor.Current = CursorForEdge(hover);
                        cursorOverrideActive = true;
                        return false;
                    }
                    ClearResizeCursor();
                    return false;
                }

                if (m.Msg == WmLButtonDown)
                {
                    if (!IsMessageForOwnerTree(m.HWnd)) return false;
                    ResizeEdge edge = HitTestEdge(Control.MousePosition);
                    if (edge != ResizeEdge.None)
                    {
                        activeEdge = edge;
                        dragStartScreen = Control.MousePosition;
                        dragStartBounds = owner.Bounds;
                        lastResizeTicks = 0;
                        owner.Capture = true;
                        Cursor.Current = CursorForEdge(edge);
                        return true;
                    }
                }

                return false;
            }

            private bool IsMessageForOwnerTree(IntPtr hwnd)
            {
                if (hwnd == IntPtr.Zero) return false;
                if (hwnd == owner.Handle) return true;
                Control c = Control.FromHandle(hwnd);
                return c != null && c.FindForm() == owner;
            }

            private ResizeEdge HitTestEdge(Point screenPt)
            {
                Rectangle bounds = owner.Bounds;
                if (!bounds.Contains(screenPt)) return ResizeEdge.None;
                float scale = owner.CurrentDpiScale();
                int grip = Math.Max(4, (int)Math.Round(5 * scale));
                int corner = Math.Max(9, (int)Math.Round(10 * scale));
                int dxL = screenPt.X - bounds.Left;
                int dxR = bounds.Right - 1 - screenPt.X;
                int dyT = screenPt.Y - bounds.Top;
                int dyB = bounds.Bottom - 1 - screenPt.Y;

                // Keep top-right window caption buttons easy to click (only outermost 3px triggers top resize there)
                int captionZoneW = (int)Math.Round(132 * scale);
                bool inTopCaptionButtons = dxR < captionZoneW && dyT >= 3 && dyT <= grip && dxR >= 3;
                if (inTopCaptionButtons) return ResizeEdge.None;

                bool left = dxL <= grip;
                bool right = dxR <= grip;
                bool top = dyT <= grip;
                bool bottom = dyB <= grip;

                if (dxL <= corner && dyT <= corner && (left || top)) return ResizeEdge.TopLeft;
                if (dxR <= corner && dyT <= corner && (right || top)) return ResizeEdge.TopRight;
                if (dxL <= corner && dyB <= corner && (left || bottom)) return ResizeEdge.BottomLeft;
                if (dxR <= corner && dyB <= corner && (right || bottom)) return ResizeEdge.BottomRight;
                if (left) return ResizeEdge.Left;
                if (right) return ResizeEdge.Right;
                if (top) return ResizeEdge.Top;
                if (bottom) return ResizeEdge.Bottom;
                return ResizeEdge.None;
            }

            private static Cursor CursorForEdge(ResizeEdge edge)
            {
                switch (edge)
                {
                    case ResizeEdge.Left:
                    case ResizeEdge.Right: return Cursors.SizeWE;
                    case ResizeEdge.Top:
                    case ResizeEdge.Bottom: return Cursors.SizeNS;
                    case ResizeEdge.TopLeft:
                    case ResizeEdge.BottomRight: return Cursors.SizeNWSE;
                    case ResizeEdge.TopRight:
                    case ResizeEdge.BottomLeft: return Cursors.SizeNESW;
                    default: return Cursors.Default;
                }
            }

            private void ApplyResizeDrag(Point currentScreen, bool force)
            {
                if (!force && (Control.MouseButtons & MouseButtons.Left) == 0)
                {
                    EndResizeDrag(true);
                    return;
                }
                long now = Stopwatch.GetTimestamp();
                if (!force && lastResizeTicks != 0 && ((now - lastResizeTicks) * 1000.0 / Stopwatch.Frequency) < 8.0)
                {
                    return;
                }
                int dx = currentScreen.X - dragStartScreen.X;
                int dy = currentScreen.Y - dragStartScreen.Y;
                int minW = Math.Max(640, owner.MinimumSize.Width);
                int minH = Math.Max(480, owner.MinimumSize.Height);

                int l = dragStartBounds.Left;
                int t = dragStartBounds.Top;
                int r = dragStartBounds.Right;
                int b = dragStartBounds.Bottom;

                if (activeEdge == ResizeEdge.Left || activeEdge == ResizeEdge.TopLeft || activeEdge == ResizeEdge.BottomLeft)
                    l = Math.Min(r - minW, dragStartBounds.Left + dx);
                if (activeEdge == ResizeEdge.Right || activeEdge == ResizeEdge.TopRight || activeEdge == ResizeEdge.BottomRight)
                    r = Math.Max(l + minW, dragStartBounds.Right + dx);
                if (activeEdge == ResizeEdge.Top || activeEdge == ResizeEdge.TopLeft || activeEdge == ResizeEdge.TopRight)
                    t = Math.Min(b - minH, dragStartBounds.Top + dy);
                if (activeEdge == ResizeEdge.Bottom || activeEdge == ResizeEdge.BottomLeft || activeEdge == ResizeEdge.BottomRight)
                    b = Math.Max(t + minH, dragStartBounds.Bottom + dy);

                int nw = r - l;
                int nh = b - t;
                lastResizeTicks = now;
                if (l == owner.Left && t == owner.Top && nw == owner.Width && nh == owner.Height) return;
                Cursor.Current = CursorForEdge(activeEdge);
                owner.SetBounds(l, t, nw, nh);
            }

            private void EndResizeDrag(bool flushFinal)
            {
                if (flushFinal && activeEdge != ResizeEdge.None)
                    ApplyResizeDrag(Control.MousePosition, true);
                activeEdge = ResizeEdge.None;
                lastResizeTicks = 0;
                if (owner.Capture) owner.Capture = false;
                ClearResizeCursor();
            }

            private void ClearResizeCursor()
            {
                if (cursorOverrideActive)
                {
                    cursorOverrideActive = false;
                    Cursor.Current = Cursors.Default;
                }
            }

            private bool HandleWheel(ref Message m)
            {
                IntPtr msgRoot = m.HWnd != IntPtr.Zero ? GetAncestor(m.HWnd, GaRoot) : IntPtr.Zero;
                if (msgRoot == IntPtr.Zero) msgRoot = m.HWnd;
                Point cursor = Control.MousePosition;
                IntPtr cursorHwnd = WindowFromPoint(new PointStruct { X = cursor.X, Y = cursor.Y });
                IntPtr cursorRoot = cursorHwnd != IntPtr.Zero ? GetAncestor(cursorHwnd, GaRoot) : IntPtr.Zero;
                if (cursorRoot == IntPtr.Zero) cursorRoot = cursorHwnd;

                Control target = Control.FromHandle(m.HWnd);
                if (target != null)
                {
                    var styledTarget = target as Theme.StyledChoiceBox;
                    if (styledTarget != null && styledTarget.IsPopupScrollableAt(cursor)) return false;
                    var combo = target as ComboBox;
                    if (combo != null && !(combo is Theme.StyledChoiceBox) && combo.DroppedDown && combo.Items.Count > combo.MaxDropDownItems) return false;
                }
                ComboBox openCombo = Theme.StyledChoiceBox.ActiveDroppedChoice ?? Theme.StyledChoiceBox.FindDroppedComboBox(owner);
                bool hasOpenCombo = openCombo != null && openCombo.DroppedDown;
                bool ownerActive = Form.ActiveForm == owner;
                if (!ShouldOwnerHandleWheel(owner.Handle, msgRoot, cursorRoot, ownerActive, hasOpenCombo))
                {
                    return false;
                }
                if (hasOpenCombo)
                {
                    var styledOpen = openCombo as Theme.StyledChoiceBox;
                    if (styledOpen != null)
                    {
                        if (styledOpen.IsPopupScrollableAt(cursor)) return false;
                        styledOpen.ClosePopup(false);
                    }
                    else
                    {
                        if (openCombo.Items.Count > openCombo.MaxDropDownItems) return false;
                        try { openCombo.DroppedDown = false; } catch { }
                    }
                }
                if (!owner.Bounds.Contains(cursor)) return false;

                foreach (Control page in owner.pages)
                {
                    var vp = page as Theme.SlimScrollViewport;
                    if (vp == null || !vp.Visible || !vp.IsHandleCreated) continue;
                    if (vp.RectangleToScreen(vp.ClientRectangle).Contains(cursor))
                    {
                        int delta = (short)((long)m.WParam >> 16);
                        vp.ScrollByWheel(delta);
                        return true;
                    }
                }
                return false;
            }
        }

        internal static Point UnpackPointLParam(IntPtr lParam)
        {
            long v = lParam.ToInt64();
            int x = unchecked((short)(v & 0xFFFF));
            int y = unchecked((short)((v >> 16) & 0xFFFF));
            return new Point(x, y);
        }

        internal static IntPtr PackPointLParam(Point pt)
        {
            int packed = (pt.Y << 16) | (pt.X & 0xFFFF);
            return new IntPtr(packed);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PointStruct { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RectStruct { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MinMaxInfoStruct
        {
            public PointStruct Reserved;
            public PointStruct MaxSize;
            public PointStruct MaxPosition;
            public PointStruct MinTrackSize;
            public PointStruct MaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfoStruct
        {
            public int CbSize;
            public RectStruct MonitorArea;
            public RectStruct WorkArea;
            public int Flags;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSRegisterSessionNotification(IntPtr hWnd, uint dwFlags);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ChangeWindowMessageFilterEx(IntPtr hWnd, uint msg, uint action, IntPtr changeInfo);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfoStruct lpmi);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(PointStruct pt);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DevModeStruct
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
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
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettingsW(string lpszDeviceName, int iModeNum, ref DevModeStruct lpDevMode);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        internal static Form CreateAutoDismissFileApprovalForm(
            string peerName,
            string actionDesc,
            System.Threading.CancellationToken cancelTok,
            TaskCompletionSource<bool> tcs,
            Control anchorOwner = null)
        {
            string displayPeer = string.IsNullOrEmpty(peerName) ? "远端设备" : peerName;
            float dpi = anchorOwner != null && !anchorOwner.IsDisposed ? Theme.GetDpiScale(anchorOwner) : Theme.GetDpiScale(null);
            int bw = (int)Math.Round(452f * dpi);
            int bh = (int)Math.Round(218f * dpi);
            var dlg = Theme.CreateUnifiedDialog("BoBo远程 · 临时会话文件权限确认", bw, bh, true, null, dpi);
            dlg.StartPosition = FormStartPosition.Manual;
            dlg.AccessibleName = "临时会话文件权限确认弹窗";

            Screen scr = anchorOwner != null && !anchorOwner.IsDisposed
                ? Screen.FromControl(anchorOwner)
                : Screen.PrimaryScreen;
            Rectangle wa = scr != null ? scr.WorkingArea : new Rectangle(0, 0, 1280, 720);
            dlg.Location = new Point(
                wa.Left + Math.Max(16, (wa.Width - dlg.Width) / 2),
                wa.Top + Math.Max(16, (wa.Height - dlg.Height) / 2));

            int pad = (int)Math.Round(22f * dpi);
            int innerW = bw - pad * 2;
            var titleLbl = Theme.Text("临时协助设备请求文件权限", Theme.TextSize.Section, Theme.Ink);
            titleLbl.SetBounds(pad, (int)Math.Round(16f * dpi), innerW, (int)Math.Round(28f * dpi));

            var descLbl = new Label
            {
                Text = "设备「" + displayPeer + "」请求" + (actionDesc ?? "传输文件") + "。\r\n\r\n"
                    + "当前为「仅允许本次」临时会话，默认关闭文件与剪贴板权限。确认允许后仅在本次会话有效；若对方取消请求，本弹窗会自动关闭。",
                Font = Theme.GetFont(Theme.TextSize.Body),
                ForeColor = Theme.BodyInk,
                BackColor = Theme.Paper,
                AutoSize = false
            };
            descLbl.SetBounds(pad, (int)Math.Round(50f * dpi), innerW, (int)Math.Round(96f * dpi));

            int remainSec = 30;
            var countLbl = Theme.Text("等待确认 · 剩余 30 秒", Theme.TextSize.Small, Theme.Muted);
            countLbl.SetBounds(pad, (int)Math.Round(166f * dpi), (int)Math.Round(176f * dpi), (int)Math.Round(24f * dpi));

            int btnH = (int)Math.Round(34f * dpi);
            int allowW = (int)Math.Round(108f * dpi);
            int denyW = (int)Math.Round(88f * dpi);
            int btnY = (int)Math.Round(160f * dpi);
            var denyBtn = Theme.Action("拒绝", Theme.ButtonStyle.Secondary);
            denyBtn.Dock = DockStyle.None;
            denyBtn.SetBounds(bw - pad - allowW - (int)Math.Round(10f * dpi) - denyW, btnY, denyW, btnH);
            denyBtn.AccessibleName = "拒绝文件权限请求";
            denyBtn.TabIndex = 0;

            var allowBtn = Theme.Action("允许本次", Theme.ButtonStyle.Primary);
            allowBtn.Dock = DockStyle.None;
            allowBtn.SetBounds(bw - pad - allowW, btnY, allowW, btnH);
            allowBtn.AccessibleName = "允许本次临时协助文件传输";
            allowBtn.TabIndex = 1;

            int decidedFlag = 0;
            var cdTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            System.Threading.CancellationTokenRegistration cancelReg = default(System.Threading.CancellationTokenRegistration);

            Action<bool> finishOnUi = delegate(bool approved)
            {
                if (System.Threading.Interlocked.Exchange(ref decidedFlag, 1) != 0) return;
                try { cdTimer.Stop(); cdTimer.Dispose(); } catch { }
                try { cancelReg.Dispose(); } catch { }
                tcs.TrySetResult(approved);
                try { if (!dlg.IsDisposed) dlg.Close(); } catch { }
            };

            Action<bool> finish = delegate(bool approved)
            {
                try
                {
                    if (!dlg.IsDisposed && dlg.IsHandleCreated && dlg.InvokeRequired)
                    {
                        dlg.BeginInvoke(new Action(delegate { finishOnUi(approved); }));
                        return;
                    }
                }
                catch { }
                if (!dlg.IsDisposed && dlg.InvokeRequired)
                {
                    // Never touch WinForms controls/timers off-thread if handle is torn down or not yet created
                    tcs.TrySetResult(approved);
                    return;
                }
                finishOnUi(approved);
            };

            denyBtn.Click += delegate { finish(false); };
            allowBtn.Click += delegate { finish(true); };
            dlg.FormClosed += delegate { finishOnUi(false); };

            cdTimer.Tick += delegate
            {
                if (System.Threading.Volatile.Read(ref decidedFlag) != 0 || dlg.IsDisposed) { cdTimer.Stop(); return; }
                remainSec--;
                if (remainSec <= 0)
                {
                    finishOnUi(false);
                    return;
                }
                countLbl.Text = "等待确认 · 剩余 " + remainSec + " 秒";
            };

            if (cancelTok.CanBeCanceled)
            {
                cancelReg = cancelTok.Register(delegate { finish(false); });
            }

            dlg.BodyHost.Controls.Add(titleLbl);
            dlg.BodyHost.Controls.Add(descLbl);
            dlg.BodyHost.Controls.Add(countLbl);
            dlg.BodyHost.Controls.Add(denyBtn);
            dlg.BodyHost.Controls.Add(allowBtn);
            dlg.CancelButton = denyBtn;
            dlg.AcceptButton = denyBtn; // Safe default: Enter/Esc rejects unless explicitly tabbed to Allow
            dlg.Shown += delegate
            {
                if (cancelTok.IsCancellationRequested) { finish(false); return; }
                cdTimer.Start();
                denyBtn.Focus();
            };
            return dlg;
        }

        private void ShowAutoDismissFileApprovalDialog(
            string peerName,
            string actionDesc,
            System.Threading.CancellationToken cancelTok,
            TaskCompletionSource<bool> tcs)
        {
            if (IsDisposed || cancelTok.IsCancellationRequested)
            {
                tcs.TrySetResult(false);
                return;
            }
            Form dlg = CreateAutoDismissFileApprovalForm(peerName, actionDesc, cancelTok, tcs, this);
            try
            {
                if (Visible && WindowState != FormWindowState.Minimized) dlg.Show(this);
                else dlg.Show();
            }
            catch
            {
                tcs.TrySetResult(false);
                try { dlg.Dispose(); } catch { }
            }
        }

        private sealed class QualityOption
        {
            private readonly string label;
            internal readonly int Width;
            internal readonly int Height;
            internal readonly int Fps;
            internal readonly int BitrateKbps;

            internal QualityOption(string label, int width, int height, int fps, int bitrateKbps)
            {
                this.label = label;
                Width = width;
                Height = height;
                Fps = fps;
                BitrateKbps = bitrateKbps;
            }

            public override string ToString() { return label; }
        }

        private sealed class PeerOption
        {
            private readonly TsPeer peer;
            internal string Address { get { return peer.Ip; } }
            internal PeerOption(TsPeer peer) { this.peer = peer; }
            public override string ToString() { return peer.DisplayText(); }
        }
    }
}
