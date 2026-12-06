using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using Theme = DualRemote.RemoteTheme;

namespace DualRemote
{
    internal sealed partial class MainForm
    {
        private readonly Theme.StatusBanner deviceBanner = new Theme.StatusBanner("正在检查本机与同网设备…");
        private readonly List<SavedDevice> favorites = new List<SavedDevice>();
        private readonly List<TsPeer> cachedPeers = new List<TsPeer>();
        private readonly ToolTip deviceCardToolTip = new ToolTip();
        private Button addDeviceBtn;
        private Button refreshDevices;

        private TableLayoutPanel devicesDesk;
        private Theme.SlimScrollViewport devicesViewport;
        private int devicesGuideRow = -1;
        private int devicesGuideSpacerRow = -1;
        private CrossNetPerchSlot devicesGuideSlot;
        private Theme.Card devicesGuideCard;
        private CrossNetGuideHost devicesGuideHost;
        private CrossNetVisualStage devicesGuideStage;
        private CrossNetHeadlineBar devicesGuideHeadline;
        private CrossNetStepTrackBar devicesGuideStepTrack;
        private Label devicesGuideSubLabel;
        private TextBox quickConnectInput;
        private Button quickConnectBtn;
        private int deviceBannerRow = -1;
        private int deviceBannerGapRow = -1;
        private bool deviceBannerEverUpdated;
        private int currentPeerGridCols = 1;
        private string lastPeerGridSignature = "";
        private GuideActionsStrip devicesGuideActionsHost;
        private Button devicesGuideLoginBtn;
        private Button devicesGuideHelpBtn;
        private Button devicesGuideOpenAuthBtn;
        private Button devicesGuideCopyUrlBtn;
        private Button devicesGuideCancelBtn;
        private Button devicesGuideTroubleshootBtn;
        private Button devicesGuideCopyIpBtn;
        private Button devicesGuideLogoutBtn;
        private Button devicesGuideCloseBtn;
        private bool devicesGuideDismissed;

        private string lastEmbeddedAuthUrl = "";
        private string lastEmbeddedBackendState = "";
        private bool embeddedTsBusy;

        private Button computersGroupBtn;
        private bool computersExpanded = true;
        private TableLayoutPanel peerListHost;
        private int peerListRow = -1;

        private Button mobilesGroupBtn;
        private bool mobilesExpanded = true;
        private TableLayoutPanel mobileListHost;
        private int mobileSpacerRow = -1;
        private int mobileGroupRow = -1;
        private int mobileGroupGapRow = -1;
        private int mobileListRow = -1;
        private bool hasMobilePeers;
        private Label devicesHintLabel;
        private int deviceRefreshGeneration;

        // Quick-access sidebar device & Detail Page state
        private string quickDeviceName = "";
        private string quickDeviceAddress = "";
        private bool quickDeviceOnline;
        private DevicePresenceState quickDevicePresence = DevicePresenceState.Offline;
        private TsPeer quickDevicePeer;
        private string quickDeviceLink = "";
        private bool quickDeviceIsStream = true;

        private string detailDeviceName = "";
        private string detailDeviceAddress = "";
        private bool detailDeviceOnline;
        private DevicePresenceState detailDevicePresence = DevicePresenceState.Offline;
        private TsPeer detailDevicePeer;
        private string detailDeviceLink = "";
        private bool detailDeviceIsStream = true;

        private TableLayoutPanel detailDesk;
        private Theme.SlimScrollViewport detailViewport;
        private Theme.Badge detailStatusBadge;
        private Label detailTitleLabel;
        private Button detailFavButton;
        private Button detailRemoveButton;
        private DevicePreviewCanvas detailPreviewCanvas;
        private TableLayoutPanel detailPreviewCardLayout;
        private int detailPreviewRow = -1;
        private int detailHeroCardRow = -1;
        private Control detailHeroCard;

        // Favorites Page state
        private TableLayoutPanel favoritesDesk;
        private Control addFavoriteCard;
        private int addFavoriteRow = -1;
        private bool addFavoriteOpen;
        private ComboBox addFavoriteKind;
        private TextBox addFavoriteInput;
        private TableLayoutPanel favoritesListHost;
        private int favoritesListRow = -1;
        private TableLayoutPanel recentListHost;
        private int recentListRow = -1;
        private readonly Theme.StatusBanner favoritesBanner = new Theme.StatusBanner("常用电脑加入收藏后，可一键发起高清低延迟串流。");

        private Control BuildDevicesPage()
        {
            TableLayoutPanel desk;
            var viewport = CreatePage(640, out desk);
            devicesViewport = viewport;
            devicesDesk = desk;
            LoadFavorites();

            var headActions = Theme.Grid(3);
            Theme.FixedColumn(headActions, 108);
            Theme.FixedColumn(headActions, 8);
            Theme.FixedColumn(headActions, 84);
            addDeviceBtn = Theme.Action("添加设备", Theme.ButtonStyle.Secondary, Theme.Glyph.Plus);
            addDeviceBtn.Click += delegate { ShowAddDeviceDialog(); };
            refreshDevices = Theme.Action("刷新", Theme.ButtonStyle.Secondary, Theme.Glyph.Refresh);
            refreshDevices.Click += async delegate { await RefreshDashboardAsync(); };
            Theme.Row(headActions, 34, addDeviceBtn, null, refreshDevices);
            AddPageHeader(desk, "全部设备", null, headActions, 200);
            Theme.Row(desk, 12);

            // Quick-Connect Command Strip: 9-digit BoBo code / LAN IP / Tailnet IP instant connect right on the main fleet canvas
            Theme.Row(desk, 52, BuildQuickConnectBar());
            Theme.Row(desk, 10);

            // Mounted status banner (zero-height until updated with actionable feedback)
            deviceBanner.Visible = false;
            deviceBanner.MessageUpdated += delegate
            {
                deviceBannerEverUpdated = true;
                SyncDeviceBannerVisibility();
            };
            deviceBannerRow = desk.RowCount;
            Theme.Row(desk, 0, deviceBanner);
            deviceBannerGapRow = desk.RowCount;
            Theme.Row(desk, 0);

            // Single dismissible onboarding / cross-net banner card
            var guideCard = BuildDevicesGuideCard();
            devicesGuideRow = desk.RowCount;
            Theme.Row(desk, DevicesGuideCardHeight(), guideCard);
            devicesGuideSpacerRow = desk.RowCount;
            Theme.Row(desk, 14);

            // Collapsible "电脑 N" section header
            var groupRow = Theme.Grid(2);
            Theme.FixedColumn(groupRow, 168);
            Theme.FillColumn(groupRow);
            computersGroupBtn = Theme.Action("电脑 1", Theme.ButtonStyle.Quiet, Theme.Glyph.ChevronRight);
            Theme.SetChevronExpanded(computersGroupBtn, computersExpanded);
            computersGroupBtn.Click += delegate
            {
                computersExpanded = !computersExpanded;
                Theme.SetChevronExpanded(computersGroupBtn, computersExpanded);
                SyncPeerListLayout();
            };
            Theme.Row(groupRow, 28, computersGroupBtn, null);
            Theme.Row(desk, 28, groupRow);
            Theme.Row(desk, 8);

            peerListHost = Theme.Grid(1);
            Theme.FillColumn(peerListHost);
            peerListRow = desk.RowCount;
            Theme.Row(desk, 64, peerListHost);

            // Collapsible "手机/平板 M" section (shown automatically whenever mobile peers exist)
            mobileSpacerRow = desk.RowCount;
            Theme.Row(desk, 0);
            var mobileHeadRow = Theme.Grid(2);
            Theme.FixedColumn(mobileHeadRow, 180);
            Theme.FillColumn(mobileHeadRow);
            mobilesGroupBtn = Theme.Action("手机/平板 0", Theme.ButtonStyle.Quiet, Theme.Glyph.ChevronRight);
            Theme.SetChevronExpanded(mobilesGroupBtn, mobilesExpanded);
            mobilesGroupBtn.Click += delegate
            {
                mobilesExpanded = !mobilesExpanded;
                Theme.SetChevronExpanded(mobilesGroupBtn, mobilesExpanded);
                SyncPeerListLayout();
            };
            Theme.Row(mobileHeadRow, 28, mobilesGroupBtn, null);
            mobileGroupRow = desk.RowCount;
            Theme.Row(desk, 0, mobileHeadRow);
            mobileGroupGapRow = desk.RowCount;
            Theme.Row(desk, 0);

            mobileListHost = Theme.Grid(1);
            Theme.FillColumn(mobileListHost);
            mobileListHost.Visible = false;
            mobileListRow = desk.RowCount;
            Theme.Row(desk, 0, mobileListHost);

            Theme.Row(desk, 10);
            devicesHintLabel = Theme.Text("", Theme.TextSize.Small, Theme.Muted);
            devicesHintLabel.AutoEllipsis = true;
            Theme.Row(desk, 22, devicesHintLabel);

            viewport.ContentWidthChanged += delegate(int contentW) { SyncDevicesResponsiveMetrics(contentW); };
            DrawPeerRows(null);
            RecalculateDevicesDeskHeight();

            if (!isHeadlessSelfTest) Shown += async delegate { await RefreshDashboardAsync(); };
            return viewport;
        }

        internal static int CalculateDeviceGridColumns(int logicalContentWidth)
        {
            if (logicalContentWidth >= 1140) return 3;
            if (logicalContentWidth >= 740) return 2;
            return 1;
        }

        internal bool IsDeviceBannerMountedForTest { get { return deviceBanner != null && deviceBanner.Parent != null; } }
        internal bool HasQuickConnectBarForTest { get { return quickConnectInput != null && quickConnectInput.Parent != null; } }

        private Control BuildQuickConnectBar()
        {
            var card = new Theme.Card { Padding = new Padding(12, 7, 10, 7) };
            var bar = Theme.Grid(7);
            Theme.FixedColumn(bar, 32);
            Theme.FixedColumn(bar, 10);
            Theme.FillColumn(bar);
            Theme.FixedColumn(bar, 10);
            Theme.FixedColumn(bar, 106);
            Theme.FixedColumn(bar, 8);
            Theme.FixedColumn(bar, 88);

            var boltTile = new Theme.IconTile(Theme.Glyph.Bolt, true, Theme.AccentLight, Theme.Accent, 7f);
            quickConnectInput = Theme.InputBox("快速连接设备码或 IP", "");
            quickConnectInput.MaxLength = 256;
            Theme.Cue(quickConnectInput, "输入 9 位设备码、局域网/跨网 IP 或邀请口令，回车一键直连…");

            quickConnectBtn = Theme.Action("一键连接", Theme.ButtonStyle.Primary, Theme.Glyph.Arrow);
            Action submitQuickConnect = async delegate
            {
                string target = (quickConnectInput.Text ?? "").Trim();
                if (string.IsNullOrEmpty(target))
                {
                    Theme.TriggerCodeShake(quickConnectInput.Parent);
                    SetDeviceBanner("请先输入对方的 9 位 BoBo 设备码或 IP 地址。", Theme.PillTone.Warning);
                    quickConnectInput.Focus();
                    return;
                }
                await ConnectToDeviceAsync(target, null, null);
            };
            quickConnectBtn.Click += delegate { submitQuickConnect(); };
            quickConnectInput.KeyDown += delegate(object s, KeyEventArgs ke)
            {
                if (ke.KeyCode == Keys.Enter)
                {
                    ke.SuppressKeyPress = true;
                    submitQuickConnect();
                }
            };

            var pairAssistBtn = Theme.Action("配对协助", Theme.ButtonStyle.Secondary, Theme.Glyph.Key);
            pairAssistBtn.Click += delegate { ShowPage(AssistPage); };

            Theme.Row(bar, 36, boltTile, null, Theme.WrapInput(quickConnectInput), null, quickConnectBtn, null, pairAssistBtn);
            card.Controls.Add(bar);
            return card;
        }

        private void SetDeviceBanner(string text, Theme.PillTone tone)
        {
            deviceBanner.Set(text, tone);
        }

        private void SyncDeviceBannerVisibility()
        {
            if (devicesDesk == null || deviceBannerRow < 0 || deviceBannerRow >= devicesDesk.RowStyles.Count) return;
            bool show = deviceBannerEverUpdated && !string.IsNullOrWhiteSpace(deviceBanner.Message);
            float scale = initialScaleApplied ? CurrentDpiScale() : 1f;
            float targetH = show ? (float)Math.Round(40f * scale) : 0f;
            float targetGap = show ? (float)Math.Round(10f * scale) : 0f;
            bool changed = deviceBanner.Visible != show
                || Math.Abs(devicesDesk.RowStyles[deviceBannerRow].Height - targetH) > 0.5f;
            if (!changed) return;
            deviceBanner.Visible = show;
            devicesDesk.RowStyles[deviceBannerRow].Height = targetH;
            if (deviceBannerGapRow >= 0 && deviceBannerGapRow < devicesDesk.RowStyles.Count)
                devicesDesk.RowStyles[deviceBannerGapRow].Height = targetGap;
            RecalculateDevicesDeskHeight();
            if (devicesViewport != null) devicesViewport.RefreshLayout();
        }

        private int DevicesGuideCardHeight()
        {
            if (devicesGuideDismissed) return 0;
            float scale = initialScaleApplied ? CurrentDpiScale() : 1f;
            if (devicesGuideHost == null || devicesGuideCard == null) return (int)Math.Round(74f * scale);
            int availW = devicesGuideCard.ClientSize.Width > 80
                ? devicesGuideCard.ClientSize.Width
                : (devicesDesk != null && devicesDesk.ClientSize.Width > 80
                    ? Math.Max(260, devicesDesk.ClientSize.Width - devicesDesk.Padding.Horizontal - devicesGuideCard.Padding.Horizontal)
                    : (int)Math.Round(720f * scale));
            int h = devicesGuideHost.ComputeDesiredHeight(availW, scale) + devicesGuideCard.Padding.Vertical;
            int topPerch = devicesGuideSlot != null ? devicesGuideSlot.ComputeTopHeadroom(scale) : 0;
            return Math.Max((int)Math.Round(68f * scale), h) + topPerch;
        }

        private void SyncDevicesGuideRowHeight()
        {
            if (devicesGuideDismissed || devicesDesk == null || devicesGuideRow < 0) return;
            int targetH = DevicesGuideCardHeight();
            if (Math.Abs(devicesDesk.RowStyles[devicesGuideRow].Height - targetH) >= 1f)
            {
                devicesDesk.RowStyles[devicesGuideRow].Height = targetH;
                RecalculateDevicesDeskHeight();
                if (devicesViewport != null) devicesViewport.RefreshLayout();
            }
        }

        private Control BuildDevicesGuideCard()
        {
            var card = new Theme.Card { Padding = new Padding(16, 12, 14, 12) };
            devicesGuideCard = card;

            devicesGuideStage = new CrossNetVisualStage();

            devicesGuideHeadline = new CrossNetHeadlineBar(this, delegate(string ip)
            {
                CopyHostAddress("内置 Tailscale IP", ip);
            });

            devicesGuideCloseBtn = Theme.Action("", Theme.ButtonStyle.IconGhost, Theme.Glyph.Close);
            devicesGuideCloseBtn.AccessibleName = "收起提示卡片";
            devicesGuideCloseBtn.Click += delegate { DismissDevicesGuideCard(); };

            devicesGuideSubLabel = Theme.Text("跨网登录同一 Tailscale 账号，或点右上角「添加设备」即可一键远控。", Theme.TextSize.Small, Theme.Muted);
            devicesGuideSubLabel.AutoEllipsis = true;
            devicesGuideSubLabel.BackColor = Theme.Paper;

            devicesGuideStepTrack = new CrossNetStepTrackBar();

            devicesGuideLoginBtn = Theme.Action("跨网账号登录", Theme.ButtonStyle.AccentSoft);
            devicesGuideLoginBtn.Click += async delegate { await BeginEmbeddedTailnetLoginAsync(); };

            devicesGuideHelpBtn = Theme.Action("如何添加", Theme.ButtonStyle.Secondary);
            devicesGuideHelpBtn.Click += delegate { ShowAddDeviceDialog(); };

            devicesGuideOpenAuthBtn = Theme.Action("打开登录页", Theme.ButtonStyle.AccentSoft);
            devicesGuideOpenAuthBtn.Click += delegate { OpenEmbeddedAuthUrlInBrowser(); };

            devicesGuideCopyUrlBtn = Theme.Action("复制链接", Theme.ButtonStyle.Secondary, Theme.Glyph.Copy);
            devicesGuideCopyUrlBtn.Click += delegate { CopyEmbeddedAuthUrlToClipboard(); };

            devicesGuideCancelBtn = Theme.Action("取消", Theme.ButtonStyle.Secondary);
            devicesGuideCancelBtn.Click += async delegate { await CancelOrLogoutEmbeddedTailnetAsync(); };

            devicesGuideTroubleshootBtn = Theme.Action("打不开？", Theme.ButtonStyle.Secondary);
            devicesGuideTroubleshootBtn.Click += delegate { ShowCrossNetTroubleshootDialog(); };

            devicesGuideCopyIpBtn = Theme.Action("复制 IP", Theme.ButtonStyle.Secondary, Theme.Glyph.Copy);
            devicesGuideCopyIpBtn.Click += delegate
            {
                EmbeddedTailnetSnapshot s = BoBoEmbeddedTailnet.Default.LatestSnapshot;
                CopyHostAddress("内置 Tailscale IP", s != null ? s.SelfIp4 : "");
            };

            devicesGuideLogoutBtn = Theme.Action("退出账号", Theme.ButtonStyle.DangerSoft);
            devicesGuideLogoutBtn.Click += async delegate { await CancelOrLogoutEmbeddedTailnetAsync(); };

            devicesGuideActionsHost = new GuideActionsStrip(
                this,
                devicesGuideLoginBtn,
                devicesGuideHelpBtn,
                devicesGuideOpenAuthBtn,
                devicesGuideCopyUrlBtn,
                devicesGuideCancelBtn,
                devicesGuideTroubleshootBtn,
                devicesGuideCopyIpBtn,
                devicesGuideLogoutBtn);

            devicesGuideHost = new CrossNetGuideHost(
                this,
                devicesGuideStage,
                devicesGuideHeadline,
                devicesGuideSubLabel,
                devicesGuideStepTrack,
                devicesGuideActionsHost,
                devicesGuideCloseBtn);

            card.Dock = DockStyle.None;
            card.Controls.Add(devicesGuideHost);
            devicesGuideSlot = new CrossNetPerchSlot(this, card);
            ApplyEmbeddedTailnetUi(BoBoEmbeddedTailnet.Default.LatestSnapshot);
            return devicesGuideSlot;
        }

        private void DismissDevicesGuideCard()
        {
            devicesGuideDismissed = true;
            if (devicesGuideSlot != null)
            {
                devicesGuideSlot.SetSleepingActive(false);
                devicesGuideSlot.Visible = false;
            }
            if (devicesGuideCard != null) devicesGuideCard.Visible = false;
            if (devicesDesk != null)
            {
                if (devicesGuideRow >= 0) devicesDesk.RowStyles[devicesGuideRow].Height = 0;
                if (devicesGuideSpacerRow >= 0) devicesDesk.RowStyles[devicesGuideSpacerRow].Height = 0;
                RecalculateDevicesDeskHeight();
                if (devicesViewport != null) devicesViewport.RefreshLayout();
            }
        }

        private void RestoreDevicesGuideCard()
        {
            if (!devicesGuideDismissed) return;
            devicesGuideDismissed = false;
            if (devicesGuideCard != null) devicesGuideCard.Visible = true;
            if (devicesGuideSlot != null) devicesGuideSlot.Visible = true;
            if (devicesDesk != null)
            {
                float scale = initialScaleApplied ? CurrentDpiScale() : 1f;
                if (devicesGuideRow >= 0) devicesDesk.RowStyles[devicesGuideRow].Height = DevicesGuideCardHeight();
                if (devicesGuideSpacerRow >= 0) devicesDesk.RowStyles[devicesGuideSpacerRow].Height = (int)Math.Round(14f * scale);
                RecalculateDevicesDeskHeight();
                if (devicesViewport != null) devicesViewport.RefreshLayout();
            }
        }

        /// <summary>
        /// 登录栏顶部栖息容器（借鉴 yetone/magpie 喜鹊落位 UI 栏边缘思路）：
        /// 登录完成（mode == 2）后，在登录栏卡片上方留出 25px 暖纸呼吸区，让 1:1 复刻图标的奶牛猫直接趴在登录栏顶沿睡觉，
        /// 并将一只白描边前爪与纯黑长尾自然垂过登录栏顶边线（悬停时轻竖耳、半睁白杏仁眼偷看）。
        /// </summary>
        private sealed class CrossNetPerchSlot : Panel
        {
            private readonly MainForm owner;
            private readonly Theme.Card card;
            private readonly Timer sleepTimer;
            private readonly System.Diagnostics.Stopwatch sleepClock = System.Diagnostics.Stopwatch.StartNew();
            private double lastWakeTickSec;
            private bool highResAcquired;
            private bool sleepingActive;
            private bool catHovered;
            private float wakeAmount;
            private float frozenSec;

            internal CrossNetPerchSlot(MainForm owner, Theme.Card card)
            {
                this.owner = owner;
                this.card = card;
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                Padding = Padding.Empty;
                BackColor = Theme.Workspace;
                DoubleBuffered = true;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

                Controls.Add(card);
                card.Paint += OnCardRimPaint;
                card.MouseMove += OnCardMouseMove;
                card.MouseLeave += delegate { SetCatHovered(false); };

                sleepTimer = new Timer { Interval = 33 };
                sleepTimer.Tick += delegate
                {
                    if (IsDisposed || !Visible || !sleepingActive || !UiTransition.AreAnimationsEnabled())
                    {
                        StopSleepTimer();
                        return;
                    }
                    if (owner != null && (owner.WindowState == FormWindowState.Minimized || !owner.Visible)) return;
                    if (Theme.IsControlHiddenByScroll(this)) return;
                    double nowSec = sleepClock.Elapsed.TotalSeconds;
                    float dt = (float)Math.Max(0.001, Math.Min(0.08, nowSec - lastWakeTickSec));
                    lastWakeTickSec = nowSec;
                    float targetWake = catHovered ? 1f : 0f;
                    bool animatingWake = Math.Abs(wakeAmount - targetWake) > 0.003f;
                    if (animatingWake)
                    {
                        float speed = catHovered ? 11.5f : 5.8f;
                        float blend = 1f - (float)Math.Exp(-speed * dt);
                        wakeAmount = wakeAmount + (targetWake - wakeAmount) * blend;
                    }
                    else
                    {
                        wakeAmount = targetWake;
                    }
                    int desiredInterval = (animatingWake || catHovered) ? 16 : 33;
                    if (sleepTimer.Interval != desiredInterval) sleepTimer.Interval = desiredInterval;

                    float scale = owner.initialScaleApplied ? owner.CurrentDpiScale() : 1f;
                    int topPad = ComputeTopHeadroom(scale);
                    Invalidate(new Rectangle(0, 0, Width, topPad + 3));
                    if (card != null && !card.IsDisposed)
                        card.Invalidate(new Rectangle(0, 0, card.Width, (int)Math.Ceiling(16f * scale)));
                };
            }

            internal int ComputeTopHeadroom(float scale)
            {
                return sleepingActive ? (int)Math.Round(30f * scale) : 0;
            }

            internal void SetSleepingActive(bool active)
            {
                if (sleepingActive != active)
                {
                    sleepingActive = active;
                    if (!active)
                    {
                        catHovered = false;
                        wakeAmount = 0f;
                    }
                    PerformLayout();
                    Invalidate(true);
                }
                SyncTimer();
            }

            private void StopSleepTimer()
            {
                if (sleepTimer.Enabled)
                {
                    frozenSec = (float)sleepClock.Elapsed.TotalSeconds;
                    sleepTimer.Stop();
                }
                if (highResAcquired)
                {
                    highResAcquired = false;
                    UiTransition.ReleaseGlobalHighRes();
                }
            }

            private void SyncTimer()
            {
                if (IsDisposed) return;
                bool shouldRun = Visible && IsHandleCreated && sleepingActive && UiTransition.AreAnimationsEnabled();
                if (shouldRun)
                {
                    // Ambient sleeping breath never needs 1ms kernel timer (timeBeginPeriod)
                    if (!sleepTimer.Enabled)
                    {
                        lastWakeTickSec = sleepClock.Elapsed.TotalSeconds;
                        sleepTimer.Start();
                    }
                }
                else
                {
                    StopSleepTimer();
                }
            }

            private float ComputeCatAnchorX(int width, float scale)
            {
                // Place perched sleeping cat gracefully in the airy center-right clear zone between headline badges and right action buttons
                float minX = 96f * scale;
                float maxX = Math.Max(minX, width - 140f * scale);
                return Math.Max(minX, Math.Min(maxX, width * 0.56f));
            }

            private void SetCatHovered(bool next)
            {
                if (catHovered == next) return;
                catHovered = next;
                if (!UiTransition.AreAnimationsEnabled())
                {
                    wakeAmount = next ? 1f : 0f;
                    Invalidate(true);
                }
            }

            private void OnCardMouseMove(object sender, MouseEventArgs e)
            {
                if (!sleepingActive) return;
                float scale = owner.initialScaleApplied ? owner.CurrentDpiScale() : 1f;
                float cx = ComputeCatAnchorX(Width, scale);
                bool hit = e.Y <= (int)Math.Round(14f * scale) && Math.Abs(e.X - cx) <= 42f * scale;
                SetCatHovered(hit);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (!sleepingActive) return;
                float scale = owner.initialScaleApplied ? owner.CurrentDpiScale() : 1f;
                float cx = ComputeCatAnchorX(Width, scale);
                int topPad = ComputeTopHeadroom(scale);
                bool hit = e.Y <= topPad + 4 && Math.Abs(e.X - cx) <= 44f * scale;
                SetCatHovered(hit);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (sleepingActive)
                {
                    Point p = PointToClient(Cursor.Position);
                    float scale = owner.initialScaleApplied ? owner.CurrentDpiScale() : 1f;
                    float cx = ComputeCatAnchorX(Width, scale);
                    int topPad = ComputeTopHeadroom(scale);
                    if (p.Y < 0 || p.Y > topPad + (int)Math.Round(12f * scale) || Math.Abs(p.X - cx) > 44f * scale)
                        SetCatHovered(false);
                }
            }

            protected override void OnVisibleChanged(EventArgs e)
            {
                base.OnVisibleChanged(e);
                if (!Visible) StopSleepTimer();
                else SyncTimer();
            }

            protected override void OnHandleDestroyed(EventArgs e)
            {
                StopSleepTimer();
                base.OnHandleDestroyed(e);
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                SyncTimer();
            }

            protected override void OnLayout(LayoutEventArgs levent)
            {
                base.OnLayout(levent);
                if (card == null || card.IsDisposed || ClientSize.Width < 16 || ClientSize.Height < 16) return;
                float scale = owner.initialScaleApplied ? owner.CurrentDpiScale() : 1f;
                int topPad = ComputeTopHeadroom(scale);
                int cardH = Math.Max(24, ClientSize.Height - topPad);
                var nextBounds = new Rectangle(0, topPad, ClientSize.Width, cardH);
                if (card.Bounds != nextBounds) card.Bounds = nextBounds;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Color bg = Theme.ResolveSurface(Parent, Theme.Workspace);
                g.Clear(bg);
                if (!sleepingActive || Width < 40) return;

                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float scale = Math.Max(1f, g.DpiX / 96f);
                int topPad = ComputeTopHeadroom(scale);
                float catX = ComputeCatAnchorX(Width, scale);
                float tSec = UiTransition.AreAnimationsEnabled() ? (float)sleepClock.Elapsed.TotalSeconds : frozenSec;
                CowCat3DAnimator.DrawSleepingOnBarCatUpper(g, new PointF(catX, topPad + 0.5f), scale, tSec, wakeAmount, 1f);
            }

            private void OnCardRimPaint(object sender, PaintEventArgs e)
            {
                if (!sleepingActive || card == null || card.IsDisposed || card.Width < 40) return;
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float scale = Math.Max(1f, g.DpiX / 96f);
                float catX = ComputeCatAnchorX(Width, scale);
                float tSec = UiTransition.AreAnimationsEnabled() ? (float)sleepClock.Elapsed.TotalSeconds : frozenSec;
                CowCat3DAnimator.DrawSleepingOnBarCatRimOverlap(g, new PointF(catX, 0.5f), scale, tSec, wakeAmount, 1f);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    try { StopSleepTimer(); sleepTimer.Dispose(); } catch { }
                }
                base.Dispose(disposing);
            }
        }

        private sealed class CrossNetGuideHost : Panel
        {
            private readonly MainForm owner;
            private readonly CrossNetVisualStage stage;
            private readonly CrossNetHeadlineBar headline;
            private readonly Label subLabel;
            private readonly CrossNetStepTrackBar stepTrack;
            private readonly GuideActionsStrip actions;
            private readonly Button closeBtn;
            private int mode;

            internal CrossNetGuideHost(
                MainForm owner,
                CrossNetVisualStage stage,
                CrossNetHeadlineBar headline,
                Label subLabel,
                CrossNetStepTrackBar stepTrack,
                GuideActionsStrip actions,
                Button closeBtn)
            {
                this.owner = owner;
                this.stage = stage;
                this.headline = headline;
                this.subLabel = subLabel;
                this.stepTrack = stepTrack;
                this.actions = actions;
                this.closeBtn = closeBtn;
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                BackColor = Theme.Paper;
                DoubleBuffered = true;

                Controls.Add(stage);
                Controls.Add(headline);
                Controls.Add(subLabel);
                Controls.Add(stepTrack);
                Controls.Add(actions);
                Controls.Add(closeBtn);
            }

            internal void SetMode(int nextMode)
            {
                if (mode != nextMode)
                {
                    mode = nextMode;
                    stepTrack.Visible = (mode == 1);
                    subLabel.AutoEllipsis = (mode != 1);
                    PerformLayout();
                }
            }

            internal int ComputeDesiredHeight(int availWidth, float scale)
            {
                if (mode == 1)
                    return (int)Math.Round(134f * scale);
                bool compactInline = availWidth >= (int)Math.Round(540f * scale);
                return compactInline ? (int)Math.Round(48f * scale) : (int)Math.Round(84f * scale);
            }

            protected override void OnLayout(LayoutEventArgs levent)
            {
                base.OnLayout(levent);
                int w = ClientSize.Width;
                int h = ClientSize.Height;
                if (w < 40 || h < 20) return;

                float scale = owner.initialScaleApplied ? owner.CurrentDpiScale() : 1f;
                int closeSz = (int)Math.Round(28f * scale);
                int closeX = Math.Max(0, w - closeSz);

                if (mode == 1)
                {
                    int stageW = (int)Math.Round(156f * scale);
                    int stageH = Math.Min(h, (int)Math.Round(108f * scale));
                    stage.Bounds = new Rectangle(0, Math.Max(0, (h - stageH) / 2), stageW, stageH);

                    int leftX = stageW + (int)Math.Round(14f * scale);
                    int contentW = Math.Max(60, closeX - leftX - (int)Math.Round(8f * scale));
                    int titleH = (int)Math.Round(24f * scale);
                    int subH = (int)Math.Round(34f * scale);
                    int stepH = (int)Math.Round(18f * scale);
                    int actH = (int)Math.Round(30f * scale);

                    headline.Bounds = new Rectangle(leftX, 0, contentW, titleH);
                    closeBtn.Bounds = new Rectangle(closeX, 0, closeSz, closeSz);
                    subLabel.Bounds = new Rectangle(leftX, titleH + (int)Math.Round(2f * scale), Math.Max(60, w - leftX), subH);
                    stepTrack.Visible = true;
                    stepTrack.Bounds = new Rectangle(leftX, titleH + subH + (int)Math.Round(4f * scale), Math.Max(80, w - leftX), stepH);
                    actions.Bounds = new Rectangle(leftX, Math.Max(titleH + subH + stepH + (int)Math.Round(6f * scale), h - actH), Math.Max(60, w - leftX), actH);
                    return;
                }

                stepTrack.Visible = false;
                int orbW = (int)Math.Round(42f * scale);
                int orbH = (int)Math.Round(40f * scale);
                int actionsW = actions.ComputePreferredWidth(scale);
                bool inlineRow = w >= (int)Math.Round(540f * scale);

                if (inlineRow)
                {
                    stage.Bounds = new Rectangle(0, Math.Max(0, (h - orbH) / 2), orbW, orbH);
                    closeBtn.Bounds = new Rectangle(closeX, Math.Max(0, (h - closeSz) / 2), closeSz, closeSz);

                    int actW = Math.Min(actionsW, Math.Max(120, closeX - orbW - (int)Math.Round(160f * scale)));
                    int actH = (int)Math.Round(32f * scale);
                    int actX = Math.Max(orbW + (int)Math.Round(12f * scale), closeX - (int)Math.Round(10f * scale) - actW);
                    actions.Bounds = new Rectangle(actX, Math.Max(0, (h - actH) / 2), actW, actH);

                    int textX = orbW + (int)Math.Round(12f * scale);
                    int textW = Math.Max(40, actX - textX - (int)Math.Round(12f * scale));
                    int headH = (int)Math.Round(24f * scale);
                    int subH = (int)Math.Round(18f * scale);
                    int blockTop = Math.Max(0, (h - (headH + subH + (int)Math.Round(2f * scale))) / 2);
                    headline.Bounds = new Rectangle(textX, blockTop, textW, headH);
                    subLabel.Bounds = new Rectangle(textX, blockTop + headH + (int)Math.Round(2f * scale), textW, subH);
                }
                else
                {
                    int textX = orbW + (int)Math.Round(10f * scale);
                    int headH = (int)Math.Round(24f * scale);
                    int subH = (int)Math.Round(18f * scale);
                    stage.Bounds = new Rectangle(0, (int)Math.Round(2f * scale), orbW, orbH);
                    closeBtn.Bounds = new Rectangle(closeX, 0, closeSz, closeSz);
                    headline.Bounds = new Rectangle(textX, 0, Math.Max(40, closeX - textX - (int)Math.Round(8f * scale)), headH);
                    subLabel.Bounds = new Rectangle(textX, headH + (int)Math.Round(2f * scale), Math.Max(40, w - textX), subH);
                    int actH = (int)Math.Round(30f * scale);
                    actions.Bounds = new Rectangle(textX, Math.Max(headH + subH + (int)Math.Round(6f * scale), h - actH), Math.Max(60, w - textX), actH);
                }
            }
        }

        private sealed class CrossNetVisualStage : Control
        {
            private readonly Timer animTimer;
            private readonly System.Diagnostics.Stopwatch animClock = System.Diagnostics.Stopwatch.StartNew();
            private bool highResAcquired;
            private float elapsedSec;
            private int mode;
            private bool hasAuthUrl;

            internal CrossNetVisualStage()
            {
                Dock = DockStyle.None;
                Margin = Padding.Empty;
                TabStop = false;
                DoubleBuffered = true;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                animTimer = new Timer { Interval = 16 };
                animTimer.Tick += delegate
                {
                    if (IsDisposed || !Visible || !UiTransition.AreAnimationsEnabled())
                    {
                        StopAnimTimer();
                        return;
                    }
                    Form host = FindForm();
                    if (host != null && (host.WindowState == FormWindowState.Minimized || !host.Visible)) return;
                    if (Theme.IsControlHiddenByScroll(this)) return;
                    elapsedSec = (float)animClock.Elapsed.TotalSeconds;
                    Invalidate();
                };
            }

            internal void SetState(int nextMode, bool hasUrl)
            {
                bool changed = (mode != nextMode || hasAuthUrl != hasUrl);
                mode = nextMode;
                hasAuthUrl = hasUrl;
                animTimer.Interval = (mode == 2) ? 33 : 16;
                SyncTimer();
                if (changed) Invalidate();
            }

            private void StopAnimTimer()
            {
                if (animTimer.Enabled) animTimer.Stop();
                if (highResAcquired)
                {
                    highResAcquired = false;
                    UiTransition.ReleaseGlobalHighRes();
                }
            }

            private void SyncTimer()
            {
                if (IsDisposed) return;
                bool shouldRun = Visible && IsHandleCreated && UiTransition.AreAnimationsEnabled();
                if (shouldRun)
                {
                    if (!animTimer.Enabled) animTimer.Start();
                }
                else
                {
                    StopAnimTimer();
                }
            }

            protected override void OnVisibleChanged(EventArgs e)
            {
                base.OnVisibleChanged(e);
                if (!Visible) StopAnimTimer();
                else SyncTimer();
            }

            protected override void OnHandleDestroyed(EventArgs e)
            {
                StopAnimTimer();
                base.OnHandleDestroyed(e);
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                SyncTimer();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    try { StopAnimTimer(); animTimer.Dispose(); } catch { }
                }
                base.Dispose(disposing);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Color bg = Theme.ResolveSurface(this, Theme.Paper);
                g.Clear(bg);
                if (Width < 12 || Height < 12) return;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float scale = Math.Max(1f, g.DpiX / 96f);
                float tSec = UiTransition.AreAnimationsEnabled() ? (float)animClock.Elapsed.TotalSeconds : elapsedSec;

                if (mode == 2)
                {
                    float side = Math.Min(Width - 4f * scale, Height - 4f * scale);
                    var badgeRect = new RectangleF((Width - side) * 0.5f, (Height - side) * 0.5f, side, side);
                    Theme.Surface(g, badgeRect, side * 0.5f, Theme.SuccessLight, Theme.SuccessBorder, 1f);
                    // Adapted from https://github.com/guanmo-ai/ui-moments (MIT License) — gallery/originals/gestures.html (Breath Orb)
                    Theme.DrawBreathOrb(g, new PointF(Width * 0.5f, Height * 0.5f), 4.2f * scale, Theme.SuccessDot, tSec, true);
                    return;
                }

                if (mode == 0)
                {
                    float side = Math.Min(Width - 2f * scale, Height - 2f * scale);
                    var podRect = new RectangleF((Width - side) * 0.5f, (Height - side) * 0.5f, side, side);
                    Theme.Surface(g, podRect, 10f * scale, Theme.SurfaceSubtle, Theme.Stroke, 1f);
                    CowCat3DAnimator.DrawIconStandingCowCat(
                        g,
                        new PointF(Width * 0.5f, podRect.Bottom - 4.5f * scale),
                        Math.Max(16f, side * 0.72f),
                        tSec,
                        false,
                        1f);
                    return;
                }

                // mode == 1: 60fps Blender 三点柔光 3D 奶牛猫爬猫爬架编舞舞台
                CowCat3DAnimator.DrawCatTreeClimbingScene(
                    g,
                    new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f),
                    tSec,
                    hasAuthUrl,
                    scale);
            }
        }

        private sealed class CrossNetHeadlineBar : Control
        {
            private readonly MainForm owner;
            private readonly Action<string> onCopyIp;
            private readonly Timer copiedTimer;
            private string titleText = "添加你的其他设备";
            private string badgeText = "";
            private Theme.PillTone badgeTone = Theme.PillTone.Neutral;
            private string ipChipText = "";
            private bool ipHovered;
            private bool ipCopiedFlash;
            private RectangleF ipChipRect = RectangleF.Empty;

            internal CrossNetHeadlineBar(MainForm owner, Action<string> onCopyIp)
            {
                this.owner = owner;
                this.onCopyIp = onCopyIp;
                Dock = DockStyle.None;
                Margin = Padding.Empty;
                TabStop = false;
                DoubleBuffered = true;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                copiedTimer = new Timer { Interval = 1400 };
                copiedTimer.Tick += delegate
                {
                    copiedTimer.Stop();
                    ipCopiedFlash = false;
                    Invalidate();
                };
            }

            internal void SetData(string title, string badge, Theme.PillTone tone, string ipChip)
            {
                titleText = title ?? "";
                badgeText = badge ?? "";
                badgeTone = tone;
                ipChipText = ipChip ?? "";
                Cursor = !string.IsNullOrEmpty(ipChipText) ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }

            protected override void OnVisibleChanged(EventArgs e)
            {
                base.OnVisibleChanged(e);
                if (!Visible)
                {
                    copiedTimer.Stop();
                    ipCopiedFlash = false;
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    try { copiedTimer.Stop(); copiedTimer.Dispose(); } catch { }
                }
                base.Dispose(disposing);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                bool over = !ipChipRect.IsEmpty && ipChipRect.Contains(e.Location);
                if (over != ipHovered)
                {
                    ipHovered = over;
                    Cursor = over ? Cursors.Hand : Cursors.Default;
                    Invalidate();
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (ipHovered)
                {
                    ipHovered = false;
                    Cursor = Cursors.Default;
                    Invalidate();
                }
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                base.OnMouseClick(e);
                if (e.Button == MouseButtons.Left && !string.IsNullOrEmpty(ipChipText) && !ipChipRect.IsEmpty && ipChipRect.Contains(e.Location))
                {
                    ipCopiedFlash = true;
                    copiedTimer.Stop();
                    if (Visible && IsHandleCreated) copiedTimer.Start();
                    Invalidate();
                    if (onCopyIp != null) onCopyIp(ipChipText);
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Color bg = Theme.ResolveSurface(this, Theme.Paper);
                g.Clear(bg);
                if (Width < 16 || Height < 12) return;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                float scale = Math.Max(1f, g.DpiX / 96f);
                TextFormatFlags mFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

                Font titleFont = Theme.GetFont(Theme.TextSize.LabelBold);
                Font chipFont = Theme.GetFont(Theme.TextSize.Small);
                Font ipFont = Theme.GetFont(Theme.TextSize.Code);

                bool hasBadge = !string.IsNullOrEmpty(badgeText);
                int badgeW = 0;
                int badgeH = 0;
                if (hasBadge)
                {
                    Size bs = TextRenderer.MeasureText(g, badgeText, chipFont, new Size(int.MaxValue, Height), mFlags);
                    badgeW = bs.Width + (int)Math.Round(14f * scale);
                    badgeH = Math.Max((int)Math.Round(18f * scale), bs.Height + (int)Math.Round(3f * scale));
                }

                string ipDrawText = ipCopiedFlash ? "已复制 IP" : ipChipText;
                bool hasIp = !string.IsNullOrEmpty(ipDrawText);
                int ipW = 0;
                int ipH = 0;
                if (hasIp)
                {
                    Size ips = TextRenderer.MeasureText(g, ipDrawText, ipCopiedFlash ? chipFont : ipFont, new Size(int.MaxValue, Height), mFlags);
                    ipW = ips.Width + (int)Math.Round(14f * scale);
                    ipH = Math.Max((int)Math.Round(19f * scale), ips.Height + (int)Math.Round(3f * scale));
                }

                int gap = (int)Math.Round(7f * scale);
                int reserve = (hasBadge ? badgeW + gap : 0) + (hasIp ? ipW + gap : 0);
                int maxTitleW = Math.Max(48, Width - reserve - 2);
                Size ts = TextRenderer.MeasureText(g, titleText, titleFont, new Size(int.MaxValue, Height), mFlags);
                int drawTitleW = Math.Min(maxTitleW, ts.Width + (int)Math.Ceiling(4f * scale));

                TextRenderer.DrawText(g, titleText, titleFont, new Rectangle(0, 0, drawTitleW, Height), Theme.Ink, bg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

                float cx = drawTitleW + gap;
                if (hasBadge && cx + badgeW <= Width)
                {
                    Color fill = badgeTone == Theme.PillTone.Success ? Theme.SuccessLight
                        : (badgeTone == Theme.PillTone.Warning ? Theme.WarningLight : Theme.SurfaceSubtle);
                    Color bd = badgeTone == Theme.PillTone.Success ? Theme.SuccessBorder
                        : (badgeTone == Theme.PillTone.Warning ? Theme.WarningBorder : Theme.Stroke);
                    Color fg = badgeTone == Theme.PillTone.Success ? Theme.Success
                        : (badgeTone == Theme.PillTone.Warning ? Theme.Warning : Theme.CaptionInk);
                    var bBox = new RectangleF(cx, (Height - badgeH) * 0.5f, badgeW, badgeH);
                    Theme.Surface(g, bBox, 4.5f * scale, fill, bd, 1f);
                    TextRenderer.DrawText(g, badgeText, chipFont, Rectangle.Round(bBox), fg, fill,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                    cx += badgeW + gap;
                }

                ipChipRect = RectangleF.Empty;
                if (hasIp && cx + ipW <= Width)
                {
                    Color ipFill = ipCopiedFlash ? Theme.SuccessLight : (ipHovered ? Theme.NavHover : Theme.SurfaceSubtle);
                    Color ipBd = ipCopiedFlash ? Theme.SuccessBorder : (ipHovered ? Theme.StrokeStrong : Theme.Stroke);
                    Color ipFg = ipCopiedFlash ? Theme.Success : Theme.BodyInk;
                    ipChipRect = new RectangleF(cx, (Height - ipH) * 0.5f, ipW, ipH);
                    Theme.Surface(g, ipChipRect, 4.5f * scale, ipFill, ipBd, 1f);
                    TextRenderer.DrawText(g, ipDrawText, ipCopiedFlash ? chipFont : ipFont, Rectangle.Round(ipChipRect), ipFg, ipFill,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }
            }
        }

        private sealed class CrossNetStepTrackBar : Control
        {
            private readonly UiTransition stepPopTransition;
            private int currentStep;

            internal CrossNetStepTrackBar()
            {
                stepPopTransition = new UiTransition(this);
                Dock = DockStyle.None;
                Margin = Padding.Empty;
                TabStop = false;
                DoubleBuffered = true;
                Visible = false;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }

            internal void SetStep(int stepIndex)
            {
                if (currentStep != stepIndex)
                {
                    currentStep = stepIndex;
                    stepPopTransition.RestartFrom(0f, 1f, 380, UiEase.UiMomentsSpring);
                    Invalidate();
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Color bg = Theme.ResolveSurface(this, Theme.Paper);
                g.Clear(bg);
                if (Width < 40 || Height < 10) return;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                float scale = Math.Max(1f, g.DpiX / 96f);
                float trackW = Math.Min(Width * 0.48f, 118f * scale);
                // Adapted from https://github.com/guanmo-ai/ui-moments (MIT License) — gallery/originals/gestures.html (Step Track)
                Theme.DrawStepTrack(g, new RectangleF(0f, 0f, trackW, Height), 3, currentStep, stepPopTransition.Value, scale);

                string label = currentStep == 0 ? "1/3 准备跨网通道" : (currentStep == 1 ? "2/3 等待浏览器完成登录" : "3/3 跨网直连就绪");
                int tx = (int)Math.Round(trackW + 10f * scale);
                if (tx + 20 < Width)
                {
                    TextRenderer.DrawText(g, label, Theme.GetFont(Theme.TextSize.Small),
                        new Rectangle(tx, 0, Width - tx, Height), Theme.Muted, bg,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }
            }
        }

        private sealed class GuideActionsStrip : Panel
        {
            private readonly MainForm owner;
            private readonly Button loginBtn;
            private readonly Button helpBtn;
            private readonly Button openAuthBtn;
            private readonly Button copyUrlBtn;
            private readonly Button cancelBtn;
            private readonly Button troubleshootBtn;
            private readonly Button copyIpBtn;
            private readonly Button logoutBtn;

            internal GuideActionsStrip(
                MainForm owner,
                Button loginBtn,
                Button helpBtn,
                Button openAuthBtn,
                Button copyUrlBtn,
                Button cancelBtn,
                Button troubleshootBtn,
                Button copyIpBtn,
                Button logoutBtn)
            {
                this.owner = owner;
                this.loginBtn = loginBtn;
                this.helpBtn = helpBtn;
                this.openAuthBtn = openAuthBtn;
                this.copyUrlBtn = copyUrlBtn;
                this.cancelBtn = cancelBtn;
                this.troubleshootBtn = troubleshootBtn;
                this.copyIpBtn = copyIpBtn;
                this.logoutBtn = logoutBtn;
                Dock = DockStyle.None;
                Margin = Padding.Empty;
                BackColor = Theme.Paper;
                DoubleBuffered = true;

                Button[] all = new[] { loginBtn, helpBtn, openAuthBtn, copyUrlBtn, cancelBtn, troubleshootBtn, copyIpBtn, logoutBtn };
                for (int i = 0; i < all.Length; i++)
                {
                    all[i].Dock = DockStyle.None;
                    Controls.Add(all[i]);
                }
            }

            internal int ComputePreferredWidth(float scale)
            {
                int gap = (int)Math.Round(8f * scale);
                Button[] items = new[] { loginBtn, helpBtn, openAuthBtn, copyUrlBtn, cancelBtn, troubleshootBtn, copyIpBtn, logoutBtn };
                int[] logicalWidths = new[] { 108, 86, 98, 92, 62, 78, 92, 86 };
                int total = 0;
                int visCount = 0;
                for (int i = 0; i < items.Length; i++)
                {
                    if (!items[i].Visible) continue;
                    if (visCount > 0) total += gap;
                    total += (int)Math.Round(logicalWidths[i] * scale);
                    visCount++;
                }
                return Math.Max(48, total);
            }

            internal void SetMode(int mode, bool busy, bool hasAuthUrl)
            {
                // mode: 0=unlogged, 1=waiting auth, 2=running
                loginBtn.Visible = mode == 0;
                loginBtn.Enabled = mode == 0 && !busy;
                helpBtn.Visible = mode == 0;
                helpBtn.Enabled = mode == 0;

                openAuthBtn.Visible = mode == 1;
                openAuthBtn.Enabled = mode == 1 && hasAuthUrl;
                copyUrlBtn.Visible = mode == 1;
                copyUrlBtn.Enabled = mode == 1 && hasAuthUrl;
                cancelBtn.Visible = mode == 1;
                cancelBtn.Enabled = mode == 1;
                troubleshootBtn.Visible = mode == 1;
                troubleshootBtn.Enabled = mode == 1;

                copyIpBtn.Visible = mode == 2;
                copyIpBtn.Enabled = mode == 2;
                logoutBtn.Visible = mode == 2;
                logoutBtn.Enabled = mode == 2 && !busy;

                PerformLayout();
            }

            protected override void OnLayout(LayoutEventArgs levent)
            {
                base.OnLayout(levent);
                float scale = owner.initialScaleApplied ? owner.CurrentDpiScale() : 1f;
                int gap = (int)Math.Round(8f * scale);
                int h = Math.Min(ClientSize.Height, (int)Math.Round(30f * scale));
                int y = Math.Max(0, (ClientSize.Height - h) / 2);
                int x = 0;

                Button[] items = new[] { loginBtn, helpBtn, openAuthBtn, copyUrlBtn, cancelBtn, troubleshootBtn, copyIpBtn, logoutBtn };
                int[] logicalWidths = new[] { 108, 86, 98, 92, 62, 78, 92, 86 };

                for (int i = 0; i < items.Length; i++)
                {
                    Button btn = items[i];
                    if (!btn.Visible) continue;
                    int bw = Math.Min((int)Math.Round(logicalWidths[i] * scale), Math.Max(48, ClientSize.Width - x));
                    btn.Bounds = new Rectangle(x, y, bw, h);
                    x += bw + gap;
                }
            }
        }

        private void HookAndAutoStartEmbeddedTailnet()
        {
            BoBoEmbeddedTailnet.Default.StateChanged += OnEmbeddedTailnetStateChanged;
            if (BoBoEmbeddedTailnet.HasSavedState)
            {
                StartEmbeddedTailnetBackgroundAsync().ContinueWith(delegate { }, TaskContinuationOptions.OnlyOnFaulted);
            }
        }

        private async Task StartEmbeddedTailnetBackgroundAsync()
        {
            try
            {
                await BoBoEmbeddedTailnet.Default.EnsureStartedAsync(System.Threading.CancellationToken.None);
            }
            catch { }
        }

        private void OnEmbeddedTailnetStateChanged(EmbeddedTailnetSnapshot snap)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    if (IsDisposed) return;
                    string prevState = lastEmbeddedBackendState;
                    ApplyEmbeddedTailnetUi(snap);
                    string nextState = snap != null ? (snap.BackendState ?? "") : "";
                    if (!string.Equals(prevState, "Running", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(nextState, "Running", StringComparison.OrdinalIgnoreCase))
                    {
                        RefreshDashboardAsync().ContinueWith(delegate { }, TaskContinuationOptions.OnlyOnFaulted);
                    }
                }));
            }
            catch { }
        }

        private void ApplyEmbeddedTailnetUi(EmbeddedTailnetSnapshot snap)
        {
            string state = snap != null ? (snap.BackendState ?? "Stopped") : "Stopped";
            lastEmbeddedBackendState = state;
            lastEmbeddedAuthUrl = snap != null ? (snap.AuthUrl ?? "") : "";

            SyncSettingsCrossNetRow(snap);

            bool isRunning = string.Equals(state, "Running", StringComparison.OrdinalIgnoreCase);
            bool hasUrl = !string.IsNullOrEmpty(lastEmbeddedAuthUrl);
            bool isWaiting = !isRunning && (hasUrl
                || string.Equals(state, "Starting", StringComparison.OrdinalIgnoreCase)
                || string.Equals(state, "NeedsMachineAuth", StringComparison.OrdinalIgnoreCase));

            if (topStatusBtn != null)
            {
                bool hostFail = boboHostServer == null || !boboHostServer.IsRunning;
                if (hostFail)
                    Theme.SetIndicatorDot(topStatusBtn, true, Theme.WarningDot);
                else if (isRunning)
                    Theme.SetIndicatorDot(topStatusBtn, true, Theme.SuccessDot);
                else if (isWaiting)
                    Theme.SetIndicatorDot(topStatusBtn, true, Theme.WarningDot);
                else
                    Theme.SetIndicatorDot(topStatusBtn, false, Theme.Accent);
            }

            if (devicesGuideCard == null) return;

            bool hostReady = boboHostServer != null && boboHostServer.IsRunning;
            int hostPort = hostReady ? boboHostServer.ListeningPort : BoBoProtocol.DefaultTcpPort;
            var actions = devicesGuideActionsHost as GuideActionsStrip;

            if (isRunning)
            {
                string account = (snap != null && !string.IsNullOrEmpty(snap.DisplayName)) ? snap.DisplayName
                    : (snap != null && !string.IsNullOrEmpty(snap.LoginName)) ? snap.LoginName
                    : (snap != null && !string.IsNullOrEmpty(snap.TailnetName)) ? snap.TailnetName
                    : "已登录";
                string ipText = snap != null && !string.IsNullOrEmpty(snap.SelfIp4) ? snap.SelfIp4 : "分配中";
                int count = snap != null && snap.Peers != null ? snap.Peers.Count : 0;
                if (devicesGuideStage != null) devicesGuideStage.SetState(2, false);
                if (devicesGuideHeadline != null) devicesGuideHeadline.SetData(account, "跨网直连在线", Theme.PillTone.Success, ipText);
                devicesGuideSubLabel.ForeColor = Theme.Muted;
                devicesGuideSubLabel.Text = hostReady
                    ? ("已对接本机被控端口 " + hostPort + " · 发现 " + count + " 台跨网设备")
                    : ("跨网通道已在线（发现 " + count + " 台设备），本机被控端口初始化中");
                if (actions != null) actions.SetMode(2, embeddedTsBusy, false);
                if (devicesGuideHost != null) devicesGuideHost.SetMode(2);
                if (devicesGuideSlot != null) devicesGuideSlot.SetSleepingActive(true);
            }
            else if (isWaiting || embeddedTsBusy)
            {
                if (devicesGuideSlot != null) devicesGuideSlot.SetSleepingActive(false);
                if (devicesGuideStage != null) devicesGuideStage.SetState(1, hasUrl);
                if (devicesGuideHeadline != null)
                {
                    devicesGuideHeadline.SetData(
                        hasUrl ? "请在浏览器完成跨网账号授权" : "奶牛猫正在爬上跨网猫爬架…",
                        hasUrl ? "等待授权" : "准备通道",
                        Theme.PillTone.Warning,
                        null);
                }
                if (devicesGuideStepTrack != null) devicesGuideStepTrack.SetStep(hasUrl ? 1 : 0);
                string cleanErr = BoBoEmbeddedTailnet.SanitizeStatusError(snap != null ? snap.Error : null, state);
                devicesGuideSubLabel.ForeColor = !string.IsNullOrEmpty(cleanErr) ? Theme.Warning : Theme.Muted;
                devicesGuideSubLabel.Text = hasUrl
                    ? "若 Google 登录打不开，请改选 Microsoft / Apple / 邮箱登录或开启代理；同局域网设备可直接点下方「验证连接」。"
                    : (!string.IsNullOrEmpty(cleanErr) ? cleanErr : "正在初始化内置跨网引擎，请稍候片刻…");
                if (actions != null) actions.SetMode(1, embeddedTsBusy, hasUrl);
                if (devicesGuideHost != null) devicesGuideHost.SetMode(1);
            }
            else
            {
                if (devicesGuideStage != null) devicesGuideStage.SetState(0, false);
                if (devicesGuideHeadline != null)
                    devicesGuideHeadline.SetData("添加你的其他设备", "免装虚拟网卡", Theme.PillTone.Neutral, null);
                string err = BoBoEmbeddedTailnet.SanitizeStatusError(snap != null ? snap.Error : "", state);
                if (!string.IsNullOrEmpty(err))
                {
                    devicesGuideSubLabel.ForeColor = Theme.Warning;
                    devicesGuideSubLabel.Text = err;
                }
                else
                {
                    devicesGuideSubLabel.ForeColor = Theme.Muted;
                    devicesGuideSubLabel.Text = "登录同一 Tailscale 账号或点右上角「添加设备」，异地即可直接远控。";
                }
                if (actions != null) actions.SetMode(0, embeddedTsBusy, false);
                if (devicesGuideHost != null) devicesGuideHost.SetMode(0);
                if (devicesGuideSlot != null) devicesGuideSlot.SetSleepingActive(false);
            }
            SyncDevicesGuideRowHeight();
            devicesGuideCard.Invalidate(true);
            if (devicesGuideSlot != null) devicesGuideSlot.Invalidate(true);
        }

        private async Task HandleCrossNetCardClickAsync(Button sourceButton = null)
        {
            EmbeddedTailnetSnapshot snap = BoBoEmbeddedTailnet.Default.LatestSnapshot;
            string st = snap != null ? (snap.BackendState ?? "") : "";
            if (string.Equals(st, "Running", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(snap.SelfIp4))
                {
                    CopyHostAddress("内置 Tailscale IP", snap.SelfIp4);
                    Theme.FlashCopiedFeedback(sourceButton ?? inspectorTailnetBtn, "已复制");
                }
                await RefreshDashboardAsync();
                return;
            }
            ShowPage(AllDevicesPage);
            RestoreDevicesGuideCard();
            if (snap != null && !string.IsNullOrEmpty(snap.AuthUrl))
            {
                OpenEmbeddedAuthUrlInBrowser();
                return;
            }
            await BeginEmbeddedTailnetLoginAsync();
        }

        private async Task BeginEmbeddedTailnetLoginAsync(bool forceRefresh = false)
        {
            if (embeddedTsBusy) return;
            RestoreDevicesGuideCard();
            embeddedTsBusy = true;
            ApplyEmbeddedTailnetUi(BoBoEmbeddedTailnet.Default.LatestSnapshot);
            SetDevicesHint(forceRefresh ? "正在重新获取跨网授权链接，请稍候…" : "正在启动内置免安装跨网引擎，请稍候…", Theme.Muted);
            try
            {
                EmbeddedTailnetSnapshot snap = await BoBoEmbeddedTailnet.Default.BeginLoginAsync(System.Threading.CancellationToken.None, forceRefresh);
                if (IsDisposed) return;
                ApplyEmbeddedTailnetUi(snap);
                if (snap != null && !string.IsNullOrEmpty(snap.AuthUrl))
                {
                    OpenEmbeddedAuthUrlInBrowser();
                    SetDevicesHint("已在浏览器打开登录页；若 Google 登录无法访问，请改选 Microsoft/Apple 账号或点「打不开？」。", Theme.Accent);
                }
                else if (snap != null && string.Equals(snap.BackendState, "Running", StringComparison.OrdinalIgnoreCase))
                {
                    SetDevicesHint("内置跨网通道已上线（" + snap.SelfIp4 + "）。", Theme.Success);
                    await RefreshDashboardAsync();
                }
                else if (snap != null && !string.IsNullOrEmpty(snap.Error))
                {
                    SetDevicesHint(snap.Error, Theme.Warning);
                }
            }
            finally
            {
                embeddedTsBusy = false;
                if (!IsDisposed)
                    ApplyEmbeddedTailnetUi(BoBoEmbeddedTailnet.Default.LatestSnapshot);
            }
        }

        private void OpenEmbeddedAuthUrlInBrowser()
        {
            string url = lastEmbeddedAuthUrl;
            if (string.IsNullOrEmpty(url))
            {
                EmbeddedTailnetSnapshot cur = BoBoEmbeddedTailnet.Default.LatestSnapshot;
                url = cur != null ? cur.AuthUrl : "";
            }
            if (string.IsNullOrEmpty(url)) return;
            string err;
            if (Engines.TryOpenUrl(url, out err))
                SetDevicesHint("已打开登录页；若 Google 登录无法访问，可改选 Microsoft/Apple 账号或点「打不开？」查看说明。", Theme.Accent);
            else
                SetDevicesHint("无法自动拉起浏览器：" + err + "，请点「复制链接」后粘贴打开。", Theme.Warning);
        }

        private void CopyEmbeddedAuthUrlToClipboard()
        {
            if (string.IsNullOrEmpty(lastEmbeddedAuthUrl)) return;
            try
            {
                Clipboard.SetText(lastEmbeddedAuthUrl);
                Theme.FlashCopiedFeedback(devicesGuideCopyUrlBtn, "已复制");
                SetDevicesHint("已复制 Tailscale 登录授权链接。", Theme.Success);
            }
            catch
            {
                SetDevicesHint("无法访问剪贴板，请直接点击「打开登录页」。", Theme.Warning);
            }
        }

        private async Task CancelOrLogoutEmbeddedTailnetAsync()
        {
            if (embeddedTsBusy) return;
            EmbeddedTailnetSnapshot beforeSnap = BoBoEmbeddedTailnet.Default.LatestSnapshot;
            bool wasLoggedIn = beforeSnap != null && string.Equals(beforeSnap.BackendState, "Running", StringComparison.OrdinalIgnoreCase);
            embeddedTsBusy = true;
            ApplyEmbeddedTailnetUi(beforeSnap);
            try
            {
                await BoBoEmbeddedTailnet.Default.LogoutAsync(System.Threading.CancellationToken.None);
                if (!IsDisposed)
                {
                    SetDevicesHint(wasLoggedIn ? "已退出内置跨网账号。" : "已取消跨网账号授权。", Theme.Muted);
                    await RefreshDashboardAsync();
                }
            }
            finally
            {
                embeddedTsBusy = false;
                if (!IsDisposed)
                    ApplyEmbeddedTailnetUi(BoBoEmbeddedTailnet.Default.LatestSnapshot);
            }
        }

        private void ShowCrossNetTroubleshootDialog()
        {
            int choice = 0; // 0=close, 1=refresh link, 2=cancel login
            ShowScaledDialog("跨网登录无法访问？", 496, 338, delegate(Theme.UnifiedDialogForm dlg, TableLayoutPanel root)
            {
                root.Padding = new Padding(22, 16, 22, 16);

                var tip1 = Theme.Text("1. 浏览器提示 accounts.google.com 无法访问 (ERR_CONNECTION_CLOSED)", Theme.TextSize.LabelBold, Theme.Ink);
                var body1 = Theme.Text("Tailscale 登录页本身在国内可直接打开，但 Google 账号登录受网络限制。请在 Tailscale 登录页改选 Microsoft / Apple / 邮箱（Passkey）登录；若其他设备已用 Google 登录，请临时开启代理完成本次授权（成功后远控直连无需一直开代理）。", Theme.TextSize.Small, Theme.Muted);
                var tip2 = Theme.Text("2. 不登录跨网账号也能直接远控", Theme.TextSize.LabelBold, Theme.Ink);
                var body2 = Theme.Text("同局域网设备直接点设备列表的「验证连接」即可高速直连；跨网也可在左侧「开始协助」使用邀请口令、公网 IPv6 或自建中转连接。", Theme.TextSize.Small, Theme.Muted);

                Theme.Row(root, 22, tip1);
                Theme.Row(root, 4);
                Theme.Row(root, 72, body1);
                Theme.Row(root, 12);
                Theme.Row(root, 22, tip2);
                Theme.Row(root, 4);
                Theme.Row(root, 44, body2);
                Theme.Row(root, 14);

                var btnRow = Theme.Grid(6);
                Theme.FixedColumn(btnRow, 112);
                Theme.FixedColumn(btnRow, 8);
                Theme.FixedColumn(btnRow, 108);
                Theme.FillColumn(btnRow);
                Theme.FixedColumn(btnRow, 8);
                Theme.FixedColumn(btnRow, 92);

                var refreshBtn = Theme.Action("重新获取链接", Theme.ButtonStyle.Secondary);
                refreshBtn.Click += delegate { choice = 1; dlg.Close(); };
                var cancelLoginBtn = Theme.Action("取消本次登录", Theme.ButtonStyle.DangerSoft);
                cancelLoginBtn.Click += delegate { choice = 2; dlg.Close(); };
                var okBtn = Theme.Action("我知道了", Theme.ButtonStyle.Primary);
                okBtn.Click += delegate { choice = 0; dlg.Close(); };

                Theme.Row(btnRow, 36, refreshBtn, null, cancelLoginBtn, null, null, okBtn);
                Theme.Row(root, 36, btnRow);

                dlg.AcceptButton = okBtn;
                dlg.CancelButton = okBtn;
            });

            if (choice == 1)
            {
                var _ = BeginEmbeddedTailnetLoginAsync(true);
            }
            else if (choice == 2)
            {
                var _ = CancelOrLogoutEmbeddedTailnetAsync();
            }
        }

        private void SetDevicesHint(string text, Color color)
        {
            if (devicesHintLabel == null) return;
            devicesHintLabel.ForeColor = color;
            devicesHintLabel.Text = text ?? "";
        }

        private void SyncDevicesResponsiveMetrics(int contentWidth)
        {
            if (!initialScaleApplied || contentWidth <= 0 || WindowState == FormWindowState.Minimized || devicesDesk == null) return;
            float scale = CurrentDpiScale();
            int logicalW = (int)Math.Round(contentWidth / Math.Max(1f, scale));
            int nextCols = CalculateDeviceGridColumns(logicalW);
            if (nextCols != currentPeerGridCols)
            {
                currentPeerGridCols = nextCols;
                DrawPeerRows(cachedPeers);
            }
            if (devicesGuideRow >= 0 && !devicesGuideDismissed)
                devicesDesk.RowStyles[devicesGuideRow].Height = DevicesGuideCardHeight();
            if (devicesGuideHost != null) devicesGuideHost.PerformLayout();
            RecalculateDevicesDeskHeight();
        }

        private static int SumRows(Control grid)
        {
            var table = grid as TableLayoutPanel;
            if (table == null) return 0;
            float height = table.Padding.Vertical;
            foreach (RowStyle style in table.RowStyles)
            {
                if (style.SizeType == SizeType.Absolute)
                    height += style.Height;
            }
            return (int)Math.Ceiling(height);
        }

        private void RecalculateDevicesDeskHeight()
        {
            if (devicesDesk == null) return;
            devicesDesk.Height = SumRows(devicesDesk);
            devicesDesk.PerformLayout();
        }

        private int DevicePixels(int logical)
        {
            return (int)Math.Round(logical * CurrentDpiScale());
        }

        private void CopyHostAddress(string label, string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                SetDevicesHint("本机暂未获取到" + label + "。", Theme.Warning);
                SetStatus("本机暂未获取到" + label + "。", Theme.PillTone.Warning);
                return;
            }
            try
            {
                Clipboard.SetText(value);
                if (label.IndexOf("Tailscale", StringComparison.OrdinalIgnoreCase) >= 0 && devicesGuideCopyIpBtn != null && devicesGuideCopyIpBtn.Visible)
                    Theme.FlashCopiedFeedback(devicesGuideCopyIpBtn, "已复制");
                string ok = "已复制本机" + label + "到剪贴板。";
                SetDevicesHint(ok, Theme.Success);
                SetStatus(ok, Theme.PillTone.Success);
            }
            catch
            {
                SetDevicesHint("无法写入剪贴板，请手动复制。", Theme.Warning);
            }
        }

        private async Task RefreshDashboardAsync()
        {
            await RefreshHostDiagnosticsAsync();
            await RefreshNetworkDevices();
        }

        private async Task RefreshHostDiagnosticsAsync()
        {
            try
            {
                HostSnapshot snap = await Task.Run(() => HostNetworkInfo.Collect());
                if (IsDisposed) return;
                hostSnapshot = snap;
                ApplyHostSnapshotToUi();
            }
            catch { }
        }

        private void ApplyHostSnapshotToUi()
        {
            ApplyEmbeddedTailnetUi(BoBoEmbeddedTailnet.Default.LatestSnapshot);
            UpdateLocalAssistAddressLabel();
            UpdateDiagnosticsUi();
            UpdatePrivacyIndicators();
        }

        private static string ShortenIpv6(string ipv6)
        {
            if (string.IsNullOrEmpty(ipv6) || ipv6.Length <= 24) return ipv6;
            return ipv6.Substring(0, 12) + "…" + ipv6.Substring(ipv6.Length - 8);
        }

        private HashSet<string> CollectLocalIpSet()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            set.Add("127.0.0.1");
            set.Add("::1");
            if (!string.IsNullOrWhiteSpace(hostSnapshot.LanIpv4)) set.Add(hostSnapshot.LanIpv4.Trim());
            if (!string.IsNullOrWhiteSpace(hostSnapshot.TailscaleIpv4)) set.Add(hostSnapshot.TailscaleIpv4.Trim());
            if (!string.IsNullOrWhiteSpace(hostSnapshot.PublicIpv6)) set.Add(hostSnapshot.PublicIpv6.Trim());
            EmbeddedTailnetSnapshot emb = BoBoEmbeddedTailnet.Default.LatestSnapshot;
            if (emb != null && !string.IsNullOrWhiteSpace(emb.SelfIp4)) set.Add(emb.SelfIp4.Trim());
            try
            {
                System.Net.NetworkInformation.NetworkInterface[] nics =
                    System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    var props = nics[i].GetIPProperties();
                    if (props == null) continue;
                    foreach (var ua in props.UnicastAddresses)
                    {
                        if (ua != null && ua.Address != null)
                            set.Add(ua.Address.ToString());
                    }
                }
            }
            catch { }
            return set;
        }

        private static bool IsMobilePeer(TsPeer peer)
        {
            if (peer == null) return false;
            string os = (peer.Os ?? "").ToLowerInvariant();
            if (os.Contains("android") || os.Contains("ios") || os.Contains("iphone") || os.Contains("ipad"))
                return true;
            string link = (peer.LinkText ?? "").ToLowerInvariant();
            return link.Contains("android") || link.Contains("ios");
        }

        internal static void MergeDedupPeer(
            List<TsPeer> targetList,
            Dictionary<string, int> identityIndexMap,
            Dictionary<string, int> endpointIndexMap,
            HashSet<string> localIps,
            string selfNodeId,
            string selfDeviceCode,
            DeviceCatalogStore catalog,
            TsPeer candidate)
        {
            if (targetList == null || candidate == null || string.IsNullOrWhiteSpace(candidate.Ip)) return;
            string ip = candidate.Ip.Trim();
            int port = (candidate.Port > 0 && candidate.Port <= 65535) ? candidate.Port : BoBoProtocol.DefaultTcpPort;
            candidate.Ip = ip;
            candidate.Port = port;
            candidate.AddEndpoint(ip, port);

            if (localIps != null && localIps.Contains(ip)) return;
            if (!string.IsNullOrEmpty(selfNodeId) && !string.IsNullOrEmpty(candidate.NodeId) &&
                string.Equals(candidate.NodeId, selfNodeId, StringComparison.OrdinalIgnoreCase))
                return;
            string normSelfCode = BoBoIdentityStore.NormalizeDeviceCode(selfDeviceCode);
            string normCandCode = BoBoIdentityStore.NormalizeDeviceCode(candidate.DeviceCode);
            if (normSelfCode.Length == 9 && normCandCode.Length == 9 &&
                string.Equals(normSelfCode, normCandCode, StringComparison.Ordinal))
                return;

            if (catalog != null && catalog.IsHidden(ip, candidate.HostName))
                return;

            var idKeys = new List<string>(3);
            if (!string.IsNullOrWhiteSpace(candidate.NodeId))
                idKeys.Add("node:" + candidate.NodeId.Trim().ToLowerInvariant());
            if (!string.IsNullOrWhiteSpace(candidate.CertThumbprint))
                idKeys.Add("cert:" + candidate.CertThumbprint.Trim().ToLowerInvariant());
            if (normCandCode.Length == 9)
                idKeys.Add("code:" + normCandCode);

            var epKeys = new List<string>(4);
            string primaryEp = Engines.FormatHostPort(ip, port).ToLowerInvariant();
            if (!string.IsNullOrEmpty(primaryEp)) epKeys.Add("ep:" + primaryEp);
            epKeys.Add("ip:" + ip.ToLowerInvariant());
            for (int i = 0; i < candidate.Endpoints.Count; i++)
            {
                string ep = (candidate.Endpoints[i] ?? "").Trim().ToLowerInvariant();
                if (ep.Length > 0 && !epKeys.Contains("ep:" + ep)) epKeys.Add("ep:" + ep);
            }

            int matchedIdx = -1;
            if (identityIndexMap != null)
            {
                for (int i = 0; i < idKeys.Count && matchedIdx < 0; i++)
                {
                    int idx;
                    if (identityIndexMap.TryGetValue(idKeys[i], out idx)) matchedIdx = idx;
                }
            }
            if (matchedIdx < 0 && endpointIndexMap != null)
            {
                for (int i = 0; i < epKeys.Count && matchedIdx < 0; i++)
                {
                    int idx;
                    if (endpointIndexMap.TryGetValue(epKeys[i], out idx)) matchedIdx = idx;
                }
            }

            if (matchedIdx < 0)
            {
                int newIdx = targetList.Count;
                targetList.Add(candidate);
                if (identityIndexMap != null)
                {
                    for (int i = 0; i < idKeys.Count; i++) identityIndexMap[idKeys[i]] = newIdx;
                }
                if (endpointIndexMap != null)
                {
                    for (int i = 0; i < epKeys.Count; i++) endpointIndexMap[epKeys[i]] = newIdx;
                }
                return;
            }

            TsPeer prev = targetList[matchedIdx];
            for (int i = 0; i < candidate.Endpoints.Count; i++)
            {
                string cHost;
                int cPort;
                string cErr;
                if (Engines.TryNormalizeHostAndPort(candidate.Endpoints[i], BoBoProtocol.DefaultTcpPort, out cHost, out cPort, out cErr))
                    prev.AddEndpoint(cHost, cPort);
            }

            DevicePresenceState prevPres = prev.EffectivePresence;
            DevicePresenceState candPres = candidate.EffectivePresence;
            if (candidate.TailscaleOnline) prev.TailscaleOnline = true;
            if (candidate.MutualAuthorized == true)
                prev.MutualAuthorized = true;
            else if (!prev.MutualAuthorized.HasValue && candidate.MutualAuthorized.HasValue)
                prev.MutualAuthorized = candidate.MutualAuthorized;
            if (candPres > prevPres)
            {
                prev.Ip = candidate.Ip;
                prev.Port = candidate.Port;
                prev.Online = candidate.Online;
                prev.ExplicitPresence = candPres;
                if (candidate.MutualAuthorized.HasValue) prev.MutualAuthorized = candidate.MutualAuthorized;
                prev.HostBoBoStopped = candidate.HostBoBoStopped;
                if (!string.IsNullOrWhiteSpace(candidate.LinkText)) prev.LinkText = candidate.LinkText;
            }
            else if (prevPres == DevicePresenceState.Online && candPres == DevicePresenceState.Online &&
                     !BoBoProtocol.IsPrivateLanIp(prev.Ip) && BoBoProtocol.IsPrivateLanIp(candidate.Ip))
            {
                // Prefer verified direct LAN address as primary route while keeping Tailnet endpoint in Endpoints
                prev.Ip = candidate.Ip;
                prev.Port = candidate.Port;
                if (!string.IsNullOrWhiteSpace(candidate.LinkText)) prev.LinkText = candidate.LinkText;
            }
            if (string.IsNullOrWhiteSpace(prev.HostName) && !string.IsNullOrWhiteSpace(candidate.HostName))
                prev.HostName = candidate.HostName;
            if (string.IsNullOrWhiteSpace(prev.DnsName) && !string.IsNullOrWhiteSpace(candidate.DnsName))
                prev.DnsName = candidate.DnsName;
            if (string.IsNullOrWhiteSpace(prev.Os) && !string.IsNullOrWhiteSpace(candidate.Os))
                prev.Os = candidate.Os;
            if (string.IsNullOrWhiteSpace(prev.NodeId) && !string.IsNullOrWhiteSpace(candidate.NodeId))
                prev.NodeId = candidate.NodeId;
            if (string.IsNullOrWhiteSpace(prev.DeviceCode) && !string.IsNullOrWhiteSpace(candidate.DeviceCode))
                prev.DeviceCode = candidate.DeviceCode;
            if (string.IsNullOrWhiteSpace(prev.CertThumbprint) && !string.IsNullOrWhiteSpace(candidate.CertThumbprint))
                prev.CertThumbprint = candidate.CertThumbprint;

            if (identityIndexMap != null)
            {
                for (int i = 0; i < idKeys.Count; i++) identityIndexMap[idKeys[i]] = matchedIdx;
            }
            if (endpointIndexMap != null)
            {
                for (int i = 0; i < epKeys.Count; i++) endpointIndexMap[epKeys[i]] = matchedIdx;
            }
        }

        private async Task RefreshNetworkDevices()
        {
            if (refreshDevices == null || !refreshDevices.Enabled) return;
            refreshDevices.Enabled = false;
            try
            {
                if (boboHostServer != null) boboHostServer.SendDiscoveryProbeNow();
                var result = await Task.Run(() => Tailscale.LoadPeers(4200));
                if (IsDisposed) return;

                var merged = new List<TsPeer>();
                var identityIndexMap = new Dictionary<string, int>(StringComparer.Ordinal);
                var endpointIndexMap = new Dictionary<string, int>(StringComparer.Ordinal);
                HashSet<string> localIps = CollectLocalIpSet();
                string selfNodeId = BoBoIdentityStore.Default.NodeId;
                string selfDeviceCode = BoBoIdentityStore.Default.DeviceCode;

                // 1. Live LAN auto-discovered BoBo V6 peers (carries verified NodeId + actual listening port)
                if (boboHostServer != null)
                {
                    foreach (BoBoDiscoveredPeer lp in boboHostServer.GetDiscoveredLanPeers())
                    {
                        if (string.IsNullOrWhiteSpace(lp.Host)) continue;
                        string platTag = "Windows";
                        if (string.Equals(lp.Platform, BoBoProtocol.PlatformMacOS, StringComparison.OrdinalIgnoreCase)) platTag = "macOS";
                        else if (string.Equals(lp.Platform, BoBoProtocol.PlatformAndroid, StringComparison.OrdinalIgnoreCase)) platTag = "Android";
                        else if (string.Equals(lp.Platform, BoBoProtocol.PlatformIOS, StringComparison.OrdinalIgnoreCase)) platTag = "iOS";
                        bool isViewOnly = string.Equals(lp.HostControlMode, BoBoProtocol.ControlModeViewOnly, StringComparison.OrdinalIgnoreCase);
                        int lpPort = (lp.Port > 0 && lp.Port <= 65535) ? lp.Port : BoBoProtocol.DefaultTcpPort;
                        string portTag = lpPort != BoBoProtocol.DefaultTcpPort ? (" · 端口 " + lpPort) : "";
                        bool lanPaired = !string.IsNullOrWhiteSpace(lp.NodeId)
                            && BoBoIdentityStore.Default.FindPeerByNodeId(lp.NodeId) != null;
                        var lanPeer = new TsPeer
                        {
                            HostName = lp.DeviceName,
                            Ip = lp.Host,
                            Port = lpPort,
                            NodeId = lp.NodeId ?? "",
                            DeviceCode = lp.DeviceCode ?? "",
                            Os = platTag,
                            Online = lp.AllowIncoming,
                            ExplicitPresence = lp.AllowIncoming ? DevicePresenceState.Online : DevicePresenceState.HostNotReady,
                            MutualAuthorized = lp.AllowIncoming ? (bool?)lanPaired : false,
                            HostBoBoStopped = false,
                            LinkText = lp.AllowIncoming
                                ? (platTag + (isViewOnly ? " · 仅投屏观看" : (lanPaired ? " · 局域网可直接连接" : " · 局域网在线（首次需验证）")) + portTag + " · 码 " + BoBoIdentityStore.FormatDeviceCode(lp.DeviceCode))
                                : (platTag + " · 局域网设备在线，对方已关闭被控" + portTag)
                        };
                        MergeDedupPeer(merged, identityIndexMap, endpointIndexMap, localIps, selfNodeId, selfDeviceCode, deviceCatalog, lanPeer);
                    }
                }

                // 2. Tailscale peers: network online != BoBo ready; mark Unverified until background BoBo probe confirms!
                if (result.Ok && result.Peers != null)
                {
                    foreach (TsPeer tp in result.Peers)
                    {
                        if (tp == null) continue;
                        tp.Port = BoBoProtocol.DefaultTcpPort;
                        tp.TailscaleOnline = tp.Online;
                        if (tp.Online)
                        {
                            tp.Online = false;
                            tp.ExplicitPresence = DevicePresenceState.Unverified;
                            tp.MutualAuthorized = null;
                            tp.LinkText = "组网在线 · 正在检测 BoBo 状态…";
                        }
                        else
                        {
                            tp.ExplicitPresence = DevicePresenceState.Offline;
                            tp.MutualAuthorized = null;
                        }
                        BoBoAuthorizedPeer matchedAuth = BoBoIdentityStore.Default.FindPeerByAddress(tp.Ip);
                        if (matchedAuth != null)
                        {
                            if (string.IsNullOrEmpty(tp.NodeId)) tp.NodeId = matchedAuth.NodeId;
                            if (string.IsNullOrEmpty(tp.DeviceCode)) tp.DeviceCode = matchedAuth.DeviceCode;
                            if (string.IsNullOrEmpty(tp.CertThumbprint)) tp.CertThumbprint = matchedAuth.CertThumbprint;
                            if (matchedAuth.LastPort > 0 && matchedAuth.LastPort <= 65535 &&
                                string.Equals(matchedAuth.LastHost, tp.Ip, StringComparison.OrdinalIgnoreCase))
                            {
                                tp.Port = matchedAuth.LastPort;
                            }
                        }
                        MergeDedupPeer(merged, identityIndexMap, endpointIndexMap, localIps, selfNodeId, selfDeviceCode, deviceCatalog, tp);
                    }
                }

                // 3. Previously authorized BoBo V6 peers: honest Unverified status until live reachability confirmed
                foreach (BoBoAuthorizedPeer ap in BoBoIdentityStore.Default.ListAuthorizedPeers())
                {
                    if (string.IsNullOrWhiteSpace(ap.LastHost)) continue;
                    int apPort = (ap.LastPort > 0 && ap.LastPort <= 65535) ? ap.LastPort : BoBoProtocol.DefaultTcpPort;
                    string apPortTag = apPort != BoBoProtocol.DefaultTcpPort ? (":" + apPort) : "";
                    var authPeer = new TsPeer
                    {
                        HostName = string.IsNullOrWhiteSpace(ap.DeviceName) ? ap.LastHost : ap.DeviceName,
                        Ip = ap.LastHost,
                        Port = apPort,
                        NodeId = ap.NodeId ?? "",
                        DeviceCode = ap.DeviceCode ?? "",
                        CertThumbprint = ap.CertThumbprint ?? "",
                        Online = false,
                        ExplicitPresence = DevicePresenceState.Unverified,
                        LinkText = "已配对（待验证）· 码 " + BoBoIdentityStore.FormatDeviceCode(ap.DeviceCode) + (apPortTag.Length > 0 ? " · 端口 " + apPort : "")
                    };
                    if (ap.KnownEndpoints != null)
                    {
                        for (int k = 0; k < ap.KnownEndpoints.Count; k++)
                        {
                            string kh;
                            int kp;
                            string ke;
                            if (Engines.TryNormalizeHostAndPort(ap.KnownEndpoints[k], BoBoProtocol.DefaultTcpPort, out kh, out kp, out ke))
                                authPeer.AddEndpoint(kh, kp);
                        }
                    }
                    MergeDedupPeer(merged, identityIndexMap, endpointIndexMap, localIps, selfNodeId, selfDeviceCode, deviceCatalog, authPeer);
                }

                // 3b. Active connected remote stream host: always visible immediately as Online in All Devices
                NativeStreamForm activeStream = activeNativeStreamForm;
                if (activeStream != null && !activeStream.IsDisposed && activeStream.IsRemoteSessionConnected && !string.IsNullOrWhiteSpace(activeStream.Host))
                {
                    TsPeer activePeer = BuildActiveStreamPeer(
                        activeStream.HostDisplayName,
                        activeStream.Host,
                        activeStream.TargetPort,
                        activeStream.PinnedHostNodeId,
                        activeStream.ConnectedHostDeviceCode,
                        activeStream.PinnedHostThumbprint,
                        activeStream.ConnectedRemotePlatform,
                        activeStream.IsSessionOnlyHost);
                    MergeDedupPeer(merged, identityIndexMap, endpointIndexMap, localIps, selfNodeId, selfDeviceCode, deviceCatalog, activePeer);
                }

                // 3c. In-memory session-only peers (default temporary pairing): visible during this app run without persisting to DPAPI
                foreach (BoBoAuthorizedPeer sp in BoBoIdentityStore.Default.ListSessionPeers())
                {
                    TsPeer sessionPeer = BuildSessionOnlyPeer(sp);
                    if (sessionPeer != null)
                        MergeDedupPeer(merged, identityIndexMap, endpointIndexMap, localIps, selfNodeId, selfDeviceCode, deviceCatalog, sessionPeer);
                }

                // 3d. Recently connected hosts during this app run (display-only, grants zero auth; keeps just-connected temp hosts visible after disconnect)
                for (int i = 0; i < recentSessionDisplayPeers.Count; i++)
                {
                    TsPeer recentCopy = CloneRecentDisplayPeer(recentSessionDisplayPeers[i]);
                    if (recentCopy != null)
                        MergeDedupPeer(merged, identityIndexMap, endpointIndexMap, localIps, selfNodeId, selfDeviceCode, deviceCatalog, recentCopy);
                }

                // 4. Manually added devices from DeviceCatalogStore (also Unverified until confirmed online)
                if (deviceCatalog != null)
                {
                    for (int i = 0; i < deviceCatalog.ManualDevices.Count; i++)
                    {
                        ManagedDeviceItem m = deviceCatalog.ManualDevices[i];
                        if (string.IsNullOrWhiteSpace(m.Address)) continue;
                        string mHost;
                        int mPort;
                        List<string> unusedAlt;
                        string unusedErr;
                        if (!ResolveBoBoTargetEndpoint(m.Address, null, out mHost, out mPort, out unusedAlt, out unusedErr))
                        {
                            mHost = m.Address.Trim();
                            mPort = BoBoProtocol.DefaultTcpPort;
                        }
                        var manualPeer = new TsPeer
                        {
                            HostName = string.IsNullOrWhiteSpace(m.Alias) ? m.Address : m.Alias,
                            Ip = mHost,
                            Port = mPort,
                            Os = m.IsMobile ? "ios" : "windows",
                            Online = false,
                            ExplicitPresence = DevicePresenceState.Unverified,
                            LinkText = "手动添加（待验证）" + (mPort != BoBoProtocol.DefaultTcpPort ? (" · 端口 " + mPort) : "")
                        };
                        MergeDedupPeer(merged, identityIndexMap, endpointIndexMap, localIps, selfNodeId, selfDeviceCode, deviceCatalog, manualPeer);
                    }
                }

                int refreshGen = ++deviceRefreshGeneration;
                cachedPeers.Clear();
                cachedPeers.AddRange(merged);
                DrawPeerRows(merged, merged.Count == 0 && !result.Ok ? result.Error : null);
                UpdateQuickDeviceShortcut();
                if (!isHeadlessSelfTest)
                {
                    Task _probeBg = ProbeTailscalePeersReadinessAsync(refreshGen, new List<TsPeer>(merged));
                }

                bool serverReady = boboHostServer != null && boboHostServer.IsRunning && boboHostServer.AllowIncomingControl;
                if (boboHostServer != null && boboHostServer.IsRunning)
                {
                    string portText = boboHostServer.IsUsingFallbackPort
                        ? ("备用端口 " + boboHostServer.ListeningPort)
                        : ("端口 " + boboHostServer.ListeningPort);
                    SetDevicesHint(
                        serverReady
                            ? ("本机码 " + BoBoIdentityStore.Default.FormattedDeviceCode + " · " + portText + " 就绪")
                            : "已暂停本机被控（可在「设置 → 网络与服务」开启）",
                        serverReady ? Theme.Muted : Theme.Warning);
                }
                else
                {
                    SetDevicesHint("本机被控端口暂未启动 · 点击「开始协助」可自动修复或切换备用端口", Theme.Warning);
                }
            }
            catch
            {
                if (!IsDisposed)
                    SetDevicesHint("暂未获取同网列表 · 可点右上角「添加设备」或「开始协助」直连", Theme.Warning);
            }
            finally { if (!IsDisposed) refreshDevices.Enabled = true; }
        }

        internal static TsPeer BuildActiveStreamPeer(
            string hostDisplayName, string host, int port, string nodeId, string deviceCode, string thumbprint, string remotePlatform, bool sessionOnly)
        {
            int p = (port > 0 && port <= 65535) ? port : BoBoProtocol.DefaultTcpPort;
            string platTag = "Windows";
            if (string.Equals(remotePlatform, BoBoProtocol.PlatformMacOS, StringComparison.OrdinalIgnoreCase)) platTag = "macOS";
            else if (string.Equals(remotePlatform, BoBoProtocol.PlatformAndroid, StringComparison.OrdinalIgnoreCase)) platTag = "Android";
            else if (string.Equals(remotePlatform, BoBoProtocol.PlatformIOS, StringComparison.OrdinalIgnoreCase)) platTag = "iOS";
            string codePart = !string.IsNullOrWhiteSpace(deviceCode)
                ? (" · 码 " + BoBoIdentityStore.FormatDeviceCode(deviceCode))
                : "";
            string portPart = p != BoBoProtocol.DefaultTcpPort ? (" · 端口 " + p) : "";
            return new TsPeer
            {
                HostName = string.IsNullOrWhiteSpace(hostDisplayName) ? host : hostDisplayName,
                Ip = host,
                Port = p,
                NodeId = nodeId ?? "",
                DeviceCode = deviceCode ?? "",
                CertThumbprint = thumbprint ?? "",
                Os = platTag,
                Online = true,
                ExplicitPresence = DevicePresenceState.Online,
                MutualAuthorized = true,
                LinkText = "当前远控中 · " + (sessionOnly ? "临时协助（不记住）" : platTag) + codePart + portPart
            };
        }

        internal static TsPeer BuildSessionOnlyPeer(BoBoAuthorizedPeer sp)
        {
            if (sp == null || string.IsNullOrWhiteSpace(sp.LastHost)) return null;
            int spPort = (sp.LastPort > 0 && sp.LastPort <= 65535) ? sp.LastPort : BoBoProtocol.DefaultTcpPort;
            string spPortTag = spPort != BoBoProtocol.DefaultTcpPort ? (" · 端口 " + spPort) : "";
            string codeTag = !string.IsNullOrWhiteSpace(sp.DeviceCode)
                ? (" · 码 " + BoBoIdentityStore.FormatDeviceCode(sp.DeviceCode))
                : "";
            var peer = new TsPeer
            {
                HostName = string.IsNullOrWhiteSpace(sp.DeviceName) ? sp.LastHost : sp.DeviceName,
                Ip = sp.LastHost,
                Port = spPort,
                NodeId = sp.NodeId ?? "",
                DeviceCode = sp.DeviceCode ?? "",
                CertThumbprint = sp.CertThumbprint ?? "",
                Online = false,
                ExplicitPresence = DevicePresenceState.Unverified,
                LinkText = "本次临时协助（不记住）" + codeTag + spPortTag
            };
            if (sp.KnownEndpoints != null)
            {
                for (int k = 0; k < sp.KnownEndpoints.Count; k++)
                {
                    string kh;
                    int kp;
                    string ke;
                    if (Engines.TryNormalizeHostAndPort(sp.KnownEndpoints[k], BoBoProtocol.DefaultTcpPort, out kh, out kp, out ke))
                        peer.AddEndpoint(kh, kp);
                }
            }
            return peer;
        }

        private void RecordRecentSessionDisplayPeer(NativeStreamForm form)
        {
            if (form == null || form.IsDisposed || string.IsNullOrWhiteSpace(form.Host)) return;
            string host = form.Host.Trim();
            int port = (form.TargetPort > 0 && form.TargetPort <= 65535) ? form.TargetPort : BoBoProtocol.DefaultTcpPort;
            string nodeId = form.PinnedHostNodeId ?? "";
            string code = form.ConnectedHostDeviceCode ?? "";
            string thumb = form.PinnedHostThumbprint ?? "";
            bool sessionOnly = form.IsSessionOnlyHost;
            string platTag = "Windows";
            if (string.Equals(form.ConnectedRemotePlatform, BoBoProtocol.PlatformMacOS, StringComparison.OrdinalIgnoreCase)) platTag = "macOS";
            else if (string.Equals(form.ConnectedRemotePlatform, BoBoProtocol.PlatformAndroid, StringComparison.OrdinalIgnoreCase)) platTag = "Android";
            else if (string.Equals(form.ConnectedRemotePlatform, BoBoProtocol.PlatformIOS, StringComparison.OrdinalIgnoreCase)) platTag = "iOS";
            string codeTag = !string.IsNullOrWhiteSpace(code) ? (" · 码 " + BoBoIdentityStore.FormatDeviceCode(code)) : "";
            string portTag = port != BoBoProtocol.DefaultTcpPort ? (" · 端口 " + port) : "";
            var entry = new TsPeer
            {
                HostName = string.IsNullOrWhiteSpace(form.HostDisplayName) ? host : form.HostDisplayName,
                Ip = host,
                Port = port,
                NodeId = nodeId,
                DeviceCode = code,
                CertThumbprint = thumb,
                Os = platTag,
                Online = false,
                ExplicitPresence = DevicePresenceState.Unverified,
                LinkText = (sessionOnly ? "最近临时协助（重连需新配对码）" : "最近连接") + codeTag + portTag
            };
            entry.AddEndpoint(host, port);

            recentSessionDisplayPeers.RemoveAll(delegate(TsPeer p)
            {
                if (!string.IsNullOrEmpty(nodeId) && string.Equals(p.NodeId, nodeId, StringComparison.OrdinalIgnoreCase)) return true;
                return string.Equals(p.Ip, host, StringComparison.OrdinalIgnoreCase) && p.Port == port;
            });
            recentSessionDisplayPeers.Insert(0, entry);
            if (recentSessionDisplayPeers.Count > 8)
                recentSessionDisplayPeers.RemoveRange(8, recentSessionDisplayPeers.Count - 8);
        }

        private static TsPeer CloneRecentDisplayPeer(TsPeer src)
        {
            if (src == null || string.IsNullOrWhiteSpace(src.Ip)) return null;
            var copy = new TsPeer
            {
                HostName = src.HostName,
                Ip = src.Ip,
                Port = src.Port,
                NodeId = src.NodeId,
                DeviceCode = src.DeviceCode,
                CertThumbprint = src.CertThumbprint,
                Os = src.Os,
                Online = false,
                ExplicitPresence = DevicePresenceState.Unverified,
                LinkText = src.LinkText
            };
            for (int i = 0; i < src.Endpoints.Count; i++)
            {
                string h;
                int p;
                string err;
                if (Engines.TryNormalizeHostAndPort(src.Endpoints[i], BoBoProtocol.DefaultTcpPort, out h, out p, out err))
                    copy.AddEndpoint(h, p);
            }
            return copy;
        }

        private async Task ProbeTailscalePeersReadinessAsync(int refreshGen, List<TsPeer> snapshot)
        {
            if (snapshot == null || snapshot.Count == 0) return;
            var toProbe = new List<TsPeer>();
            for (int i = 0; i < snapshot.Count && toProbe.Count < 24; i++)
            {
                TsPeer p = snapshot[i];
                if (p == null || string.IsNullOrWhiteSpace(p.Ip)) continue;
                bool isPendingTailnet = p.TailscaleOnline && p.EffectivePresence == DevicePresenceState.Unverified;
                bool isOnlinePeer = p.EffectivePresence == DevicePresenceState.Online;
                if (isPendingTailnet || isOnlinePeer)
                {
                    toProbe.Add(p);
                }
            }
            if (toProbe.Count == 0) return;

            var sem = new System.Threading.SemaphoreSlim(6, 6);
            var tasks = new List<Task>(toProbe.Count);
            int uiSyncScheduled = 0;
            Action scheduleUiSync = delegate
            {
                if (IsDisposed || !IsHandleCreated || refreshGen != deviceRefreshGeneration) return;
                if (System.Threading.Interlocked.Exchange(ref uiSyncScheduled, 1) != 0) return;
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        System.Threading.Interlocked.Exchange(ref uiSyncScheduled, 0);
                        if (IsDisposed || refreshGen != deviceRefreshGeneration) return;
                        DeduplicateProbedPeersByIdentity();
                        DrawPeerRows(cachedPeers);
                        UpdateQuickDeviceShortcut();
                    }));
                }
                catch
                {
                    System.Threading.Interlocked.Exchange(ref uiSyncScheduled, 0);
                }
            };

            for (int i = 0; i < toProbe.Count; i++)
            {
                TsPeer peer = toProbe[i];
                bool wasLanOnline = !peer.TailscaleOnline && peer.EffectivePresence == DevicePresenceState.Online;
                tasks.Add(Task.Run(async delegate
                {
                    await sem.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        int timeoutMs = peer.TailscaleOnline ? 5000 : 1500;
                        BoBoHostProbeResult probe = await BoBoStreamClient.ProbeHostAsync(
                            peer.Ip, peer.Port, BoBoIdentityStore.Default, timeoutMs, System.Threading.CancellationToken.None,
                            null, null).ConfigureAwait(false);

                        if (peer.TailscaleOnline && !probe.Reachable && probe.TransientFailure && !probe.ConnectionRefused)
                        {
                            try
                            {
                                if (BoBoEmbeddedTailnet.Default.ShouldRouteHost(peer.Ip))
                                    BoBoEmbeddedTailnet.Default.PingPeerSync(peer.Ip, 1800);
                            }
                            catch { }
                            probe = await BoBoStreamClient.ProbeHostAsync(
                                peer.Ip, peer.Port, BoBoIdentityStore.Default, 4500, System.Threading.CancellationToken.None,
                                null, null).ConfigureAwait(false);
                        }

                        if (wasLanOnline && (!probe.Reachable || !probe.IsBoBoHost))
                        {
                            // 局域网广播刚发现的在线节点若偶发单次握手超时，保留其在线可连态，仅在明确握手返回时同步双向授权态
                            return;
                        }
                        BoBoHostProbeResult capturedProbe = probe;
                        SafeBeginInvoke(delegate
                        {
                            if (refreshGen != deviceRefreshGeneration) return;
                            ApplyProbeOutcomeToPeer(peer, capturedProbe);
                            scheduleUiSync();
                        });
                    }
                    catch
                    {
                        if (!wasLanOnline)
                        {
                            SafeBeginInvoke(delegate
                            {
                                if (refreshGen != deviceRefreshGeneration) return;
                                peer.Online = false;
                                peer.ExplicitPresence = DevicePresenceState.HostNotReady;
                                peer.MutualAuthorized = false;
                                peer.HostBoBoStopped = true;
                                peer.LinkText = "设备在线，远控未就绪 · 未检测到对方运行 BoBo远程";
                                scheduleUiSync();
                            });
                        }
                    }
                    finally
                    {
                        sem.Release();
                    }
                }));
            }
            try { await Task.WhenAll(tasks.ToArray()).ConfigureAwait(false); } catch { }
            sem.Dispose();
            if (IsDisposed || !IsHandleCreated || refreshGen != deviceRefreshGeneration) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    if (IsDisposed || refreshGen != deviceRefreshGeneration) return;
                    DeduplicateProbedPeersByIdentity();
                    DrawPeerRows(cachedPeers);
                    UpdateQuickDeviceShortcut();
                }));
            }
            catch { }
        }

        private void DeduplicateProbedPeersByIdentity()
        {
            if (cachedPeers == null || cachedPeers.Count <= 1) return;
            var rededup = new List<TsPeer>(cachedPeers.Count);
            var idMap = new Dictionary<string, int>(StringComparer.Ordinal);
            var epMap = new Dictionary<string, int>(StringComparer.Ordinal);
            HashSet<string> localIps = CollectLocalIpSet();
            string selfNodeId = BoBoIdentityStore.Default.NodeId;
            string selfDeviceCode = BoBoIdentityStore.Default.DeviceCode;
            for (int i = 0; i < cachedPeers.Count; i++)
            {
                MergeDedupPeer(rededup, idMap, epMap, localIps, selfNodeId, selfDeviceCode, deviceCatalog, cachedPeers[i]);
            }
            if (rededup.Count != cachedPeers.Count)
            {
                cachedPeers.Clear();
                cachedPeers.AddRange(rededup);
            }
        }

        internal static void ApplyProbeOutcomeToPeer(TsPeer peer, BoBoHostProbeResult probe)
        {
            if (peer == null) return;
            if (probe != null && probe.Reachable && probe.IsBoBoHost && probe.AllowIncoming)
            {
                peer.Online = true;
                peer.ExplicitPresence = DevicePresenceState.Online;
                peer.MutualAuthorized = probe.Authorized;
                peer.HostBoBoStopped = false;
                if (string.IsNullOrEmpty(peer.NodeId) && !string.IsNullOrEmpty(probe.HostNodeId))
                    peer.NodeId = probe.HostNodeId;
                if (string.IsNullOrEmpty(peer.DeviceCode) && !string.IsNullOrEmpty(probe.HostDeviceCode))
                    peer.DeviceCode = probe.HostDeviceCode;
                if (string.IsNullOrEmpty(peer.CertThumbprint) && !string.IsNullOrEmpty(probe.HostThumbprint))
                    peer.CertThumbprint = probe.HostThumbprint;
                if (probe.Port > 0 && probe.Port <= 65535) peer.Port = probe.Port;
                string codeTag = !string.IsNullOrEmpty(peer.DeviceCode)
                    ? (" · 码 " + BoBoIdentityStore.FormatDeviceCode(peer.DeviceCode))
                    : "";
                peer.LinkText = (probe.Authorized ? "跨网可直接连接" : "跨网在线 · 首次连接需验证配对码") + codeTag;
            }
            else if (probe != null && probe.Reachable && probe.IsBoBoHost && !probe.AllowIncoming)
            {
                peer.Online = false;
                peer.ExplicitPresence = DevicePresenceState.HostNotReady;
                peer.MutualAuthorized = false;
                peer.HostBoBoStopped = false;
                peer.LinkText = string.Equals(probe.AllowIncomingReason, "HOST_CLIENT_CLOSED", StringComparison.OrdinalIgnoreCase)
                    ? "设备在线，远控未就绪 · 对方仅托盘静默且未开启后台被控"
                    : "设备在线，远控未就绪 · 对方已关闭「允许本机被控」";
            }
            else
            {
                peer.Online = false;
                peer.ExplicitPresence = DevicePresenceState.HostNotReady;
                peer.MutualAuthorized = false;
                peer.HostBoBoStopped = true;
                peer.LinkText = (probe != null && probe.ConnectionRefused)
                    ? "设备在线，远控未就绪 · 对方未启动 BoBo远程"
                    : "设备在线，远控未就绪 · BoBo 端口暂未响应";
            }
        }

        private static int PeerSortRank(TsPeer p)
        {
            if (p == null) return 99;
            if (p.IsDirectConnectReady) return 0;
            if (p.IsOnlineNeedsVerification) return 1;
            DevicePresenceState s = p.EffectivePresence;
            if (s == DevicePresenceState.Unverified) return 2;
            if (s == DevicePresenceState.HostNotReady) return p.HostBoBoStopped ? 4 : 3;
            return 5;
        }

        private void UpdateQuickDeviceShortcut()
        {
            TsPeer best = null;
            foreach (var p in cachedPeers)
            {
                if (string.IsNullOrWhiteSpace(p.Ip)) continue;
                if (best == null || PeerSortRank(p) < PeerSortRank(best)) best = p;
            }
            if (best != null)
            {
                quickDeviceName = deviceCatalog != null
                    ? deviceCatalog.ResolveDisplayName(best.Ip, best.HostName, PeerName(best))
                    : PeerName(best);
                quickDeviceAddress = best.PrimaryEndpoint;
                quickDevicePresence = best.EffectivePresence;
                quickDeviceOnline = best.IsDirectConnectReady;
                quickDevicePeer = best;
                quickDeviceLink = best.LinkText;
                quickDeviceIsStream = true;
            }
            else if (favorites.Count > 0)
            {
                var f = favorites[0];
                quickDeviceName = deviceCatalog != null
                    ? deviceCatalog.ResolveDisplayName(f.Address, f.Address, f.Address)
                    : f.Address;
                quickDeviceAddress = f.Address;
                quickDevicePresence = DevicePresenceState.Unverified;
                quickDeviceOnline = false;
                quickDevicePeer = null;
                quickDeviceLink = f.Stream ? "收藏串流主机（待验证）" : "收藏协助设备";
                quickDeviceIsStream = f.Stream;
            }
            else if (recent.MoonlightHosts.Count > 0)
            {
                quickDeviceName = recent.MoonlightHosts[0];
                quickDeviceAddress = recent.MoonlightHosts[0];
                quickDevicePresence = DevicePresenceState.Unverified;
                quickDeviceOnline = false;
                quickDevicePeer = null;
                quickDeviceLink = "最近连接主机（待验证）";
                quickDeviceIsStream = true;
            }
            else
            {
                quickDeviceName = "";
                quickDeviceAddress = "";
                quickDevicePresence = DevicePresenceState.Offline;
                quickDeviceOnline = false;
                quickDevicePeer = null;
            }

            if (navQuickDevice != null)
            {
                navQuickDevice.Text = string.IsNullOrEmpty(quickDeviceName) ? "暂无设备" : quickDeviceName;
                navQuickDevice.AccessibleName = navQuickDevice.Text;
                Theme.ChangeGlyph(navQuickDevice, best != null ? PeerOsGlyph(best) : Theme.Glyph.WindowsTile);
                Theme.SetQuickDeviceIndicator(navQuickDevice, !string.IsNullOrEmpty(quickDeviceAddress), quickDeviceOnline);
            }
            SyncNavigationSectionVisibility();
        }

        private string BuildPeerGridSignature(List<TsPeer> pcPeers, List<TsPeer> mobPeers, int cols, float scale)
        {
            var sb = new System.Text.StringBuilder(256);
            bool hostReady = allowIncomingControl && boboHostServer != null && boboHostServer.IsRunning;
            sb.Append(cols).Append('|').Append((int)Math.Round(scale * 100f)).Append('|')
              .Append(allowIncomingControl ? '1' : '0').Append(hostReady ? '1' : '0')
              .Append('|').Append((int)Theme.CurrentMode);
            for (int i = 0; i < pcPeers.Count; i++) AppendPeerSig(sb, pcPeers[i]);
            sb.Append("#M#");
            for (int i = 0; i < mobPeers.Count; i++) AppendPeerSig(sb, mobPeers[i]);
            return sb.ToString();
        }

        private void AppendPeerSig(System.Text.StringBuilder sb, TsPeer p)
        {
            string dn = deviceCatalog != null
                ? deviceCatalog.ResolveDisplayName(p.Ip, p.HostName, PeerName(p))
                : PeerName(p);
            sb.Append(';').Append(p.PrimaryEndpoint).Append('|').Append(dn).Append('|')
              .Append((int)p.EffectivePresence).Append('|')
              .Append(p.IsDirectConnectReady ? '1' : '0').Append(p.IsOnlineNeedsVerification ? '1' : '0')
              .Append('|').Append(p.LinkText ?? "");
        }

        private static void PopulatePeerGrid(TableLayoutPanel host, List<Control> cards, int cols, float cardHeightDp, float scale)
        {
            host.SuspendLayout();
            try
            {
                for (int i = host.Controls.Count - 1; i >= 0; i--) host.Controls[i].Dispose();
                host.RowStyles.Clear();
                host.ColumnStyles.Clear();
                host.RowCount = 0;

                int cCount = Math.Max(1, cols);
                if (cCount == 1)
                {
                    host.ColumnCount = 1;
                    Theme.FillColumn(host);
                    for (int i = 0; i < cards.Count; i++)
                    {
                        if (i > 0) Theme.Row(host, 8f * scale);
                        if (scale != 1f) cards[i].Scale(new SizeF(scale, scale));
                        Theme.Row(host, cardHeightDp * scale, cards[i]);
                    }
                    return;
                }

                host.ColumnCount = cCount * 2 - 1;
                float pct = 100f / cCount;
                for (int c = 0; c < cCount; c++)
                {
                    host.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, pct));
                    if (c + 1 < cCount) host.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, (float)Math.Round(12f * scale)));
                }

                int rows = (cards.Count + cCount - 1) / cCount;
                for (int r = 0; r < rows; r++)
                {
                    if (r > 0) Theme.Row(host, 10f * scale);
                    int rowIdx = host.RowCount;
                    host.RowCount = rowIdx + 1;
                    host.RowStyles.Add(new RowStyle(SizeType.Absolute, cardHeightDp * scale));
                    for (int c = 0; c < cCount; c++)
                    {
                        int idx = r * cCount + c;
                        if (idx >= cards.Count) break;
                        Control card = cards[idx];
                        if (scale != 1f) card.Scale(new SizeF(scale, scale));
                        host.Controls.Add(card, c * 2, rowIdx);
                    }
                }
            }
            finally
            {
                host.ResumeLayout(true);
            }
        }

        private void DrawPeerRows(List<TsPeer> peers, string issue = null)
        {
            if (peerListHost == null) return;
            var pcPeers = new List<TsPeer>();
            var mobPeers = new List<TsPeer>();
            if (peers != null)
            {
                for (int i = 0; i < peers.Count; i++)
                {
                    TsPeer p = peers[i];
                    if (string.IsNullOrWhiteSpace(p.Ip)) continue;
                    if (IsMobilePeer(p)) mobPeers.Add(p);
                    else pcPeers.Add(p);
                }
            }
            Comparison<TsPeer> peerSorter = delegate(TsPeer a, TsPeer b)
            {
                int cmp = PeerSortRank(a).CompareTo(PeerSortRank(b));
                if (cmp != 0) return cmp;
                return StringComparer.OrdinalIgnoreCase.Compare(PeerName(a), PeerName(b));
            };
            pcPeers.Sort(peerSorter);
            mobPeers.Sort(peerSorter);

            float scale = CurrentDpiScale();
            int availLogicalW = devicesDesk != null && devicesDesk.ClientSize.Width > 80
                ? (int)Math.Round((devicesDesk.ClientSize.Width - devicesDesk.Padding.Horizontal) / Math.Max(1f, scale))
                : (int)Math.Round(Math.Max(640, ClientSize.Width - 260) / Math.Max(1f, scale));
            int cols = CalculateDeviceGridColumns(availLogicalW);
            currentPeerGridCols = cols;

            string sig = BuildPeerGridSignature(pcPeers, mobPeers, cols, scale);
            if (string.Equals(sig, lastPeerGridSignature, StringComparison.Ordinal) && peerListHost.Controls.Count > 0)
            {
                return;
            }
            lastPeerGridSignature = sig;

            bool gridMode = cols >= 2;
            float cardHeightDp = gridMode ? 104f : 60f;

            var pcCards = new List<Control>(1 + pcPeers.Count);
            pcCards.Add(gridMode ? BuildThisPcGridCard() : BuildThisPcCard());
            for (int i = 0; i < pcPeers.Count; i++)
                pcCards.Add(gridMode ? BuildPeerGridCard(pcPeers[i]) : BuildPeerDeviceCard(pcPeers[i]));
            PopulatePeerGrid(peerListHost, pcCards, cols, cardHeightDp, scale);

            if (computersGroupBtn != null)
                computersGroupBtn.Text = "电脑 " + (1 + pcPeers.Count);

            hasMobilePeers = mobPeers.Count > 0;
            if (mobileListHost != null)
            {
                var mobCards = new List<Control>(mobPeers.Count);
                for (int i = 0; i < mobPeers.Count; i++)
                    mobCards.Add(gridMode ? BuildPeerGridCard(mobPeers[i]) : BuildPeerDeviceCard(mobPeers[i]));
                PopulatePeerGrid(mobileListHost, mobCards, cols, cardHeightDp, scale);
                if (mobilesGroupBtn != null)
                    mobilesGroupBtn.Text = "手机/平板 " + mobPeers.Count;
            }

            SyncPeerListLayout();
        }

        private Control BuildThisPcGridCard()
        {
            var card = new Theme.Card { Padding = new Padding(14, 10, 12, 10), Interactive = true };
            var stack = Theme.Grid(1);
            Theme.FillColumn(stack);

            bool hostReady = allowIncomingControl && boboHostServer != null && boboHostServer.IsRunning;
            var icon = new Theme.IconTile(Theme.Glyph.WindowsTile, false, Theme.Accent, Theme.Paper, 8f)
            {
                Status = hostReady ? Theme.TileStatus.Online : Theme.TileStatus.None
            };
            var nameLbl = Theme.Text(Environment.MachineName, Theme.TextSize.LabelBold, Theme.Ink);
            nameLbl.AutoEllipsis = true;
            nameLbl.Cursor = Cursors.Hand;
            nameLbl.Click += delegate { ShowPage(AssistPage); };

            var infoBtn = Theme.Action("", Theme.ButtonStyle.IconGhost, Theme.Glyph.Info);
            infoBtn.AccessibleName = "查看本机网络与隐藏设备管理";
            infoBtn.Click += delegate { ShowThisPcMenu(infoBtn); };

            var top = Theme.Grid(5);
            Theme.FixedColumn(top, 36);
            Theme.FixedColumn(top, 10);
            Theme.FillColumn(top);
            Theme.FixedColumn(top, 4);
            Theme.FixedColumn(top, 30);
            Theme.Row(top, 36, icon, null, nameLbl, null, infoBtn);

            string tag = !allowIncomingControl ? "已暂停被控" : (hostReady ? "本机 · 就绪" : "本机 · 初始化");
            var badge = new Theme.Badge(tag, hostReady ? Theme.PillTone.Success : Theme.PillTone.Neutral);
            var assistBtn = Theme.Action("配对码", Theme.ButtonStyle.Secondary, Theme.Glyph.Key);
            assistBtn.Click += delegate { ShowPage(AssistPage); };

            var bot = Theme.Grid(3);
            Theme.FillColumn(bot);
            Theme.FixedColumn(bot, 8);
            Theme.FixedColumn(bot, 88);
            Theme.Row(bot, 32, badge, null, assistBtn);

            Theme.Row(stack, 36, top);
            Theme.Row(stack, 10);
            Theme.Row(stack, 32, bot);
            card.Controls.Add(stack);
            card.AttachInteractiveHover(stack);
            return card;
        }

        private Control BuildPeerGridCard(TsPeer peer)
        {
            var card = new Theme.Card { Padding = new Padding(14, 10, 12, 10), Interactive = true };
            string displayName = deviceCatalog != null
                ? deviceCatalog.ResolveDisplayName(peer.Ip, peer.HostName, PeerName(peer))
                : PeerName(peer);
            DevicePresenceState presence = peer.EffectivePresence;
            bool isOnline = presence == DevicePresenceState.Online;
            bool isHostNotReady = presence == DevicePresenceState.HostNotReady;
            bool isUnverified = presence == DevicePresenceState.Unverified;
            bool canConnect = isOnline || isUnverified || isHostNotReady;
            string endpoint = peer.PrimaryEndpoint;

            string primaryPill;
            Theme.PillTone stateTone;
            Theme.TileStatus tileStatus;
            TsPeer.ResolveCardBadge(peer, out primaryPill, out stateTone, out tileStatus);

            bool directReady = peer.IsDirectConnectReady;
            bool needsVerify = peer.IsOnlineNeedsVerification;
            Color tileBg = directReady ? Theme.Accent : (needsVerify ? Theme.WarningLight : Theme.SurfaceSubtle);
            Color tileFg = directReady ? Theme.Paper : (needsVerify ? Theme.Warning : Theme.Muted);

            var icon = new Theme.IconTile(PeerOsGlyph(peer), !directReady, tileBg, tileFg, 8f) { Status = tileStatus };
            var titleBlock = new Theme.TwoLineText(displayName, endpoint, Theme.TextSize.LabelBold, Theme.Ink, Theme.Muted);
            titleBlock.Cursor = Cursors.Hand;
            titleBlock.Click += delegate { OpenDeviceDetail(displayName, endpoint, presence, peer.LinkText, true, peer); };
            titleBlock.DoubleClick += async delegate { if (canConnect) await ConnectToDeviceAsync(endpoint, displayName, peer); };
            deviceCardToolTip.SetToolTip(titleBlock, primaryPill + " · " + endpoint + " · " + peer.LinkText);

            var infoBtn = Theme.Action("", Theme.ButtonStyle.IconGhost, Theme.Glyph.Info);
            infoBtn.AccessibleName = "管理此设备";
            infoBtn.Click += delegate { ShowPeerActionMenu(infoBtn, peer, displayName); };

            var top = Theme.Grid(5);
            Theme.FixedColumn(top, 36);
            Theme.FixedColumn(top, 10);
            Theme.FillColumn(top);
            Theme.FixedColumn(top, 4);
            Theme.FixedColumn(top, 30);
            Theme.Row(top, 38, icon, null, titleBlock, null, infoBtn);

            var badge = new Theme.Badge(primaryPill, stateTone);
            string peerMac = ResolvePeerMacAddress(peer);
            bool canWake = !canConnect && !string.IsNullOrEmpty(peerMac);
            string btnText = directReady ? "连接" : (needsVerify ? "验证连接" : (isHostNotReady ? "重试" : (isUnverified ? "连接" : (canWake ? "唤醒" : "离线"))));
            Theme.ButtonStyle btnStyle = directReady ? Theme.ButtonStyle.AccentSoft
                : (needsVerify ? Theme.ButtonStyle.WarningSoft : Theme.ButtonStyle.Secondary);
            Theme.Glyph btnGlyph = needsVerify ? Theme.Glyph.Key : (canConnect ? Theme.Glyph.Arrow : (canWake ? Theme.Glyph.Power : Theme.Glyph.None));

            var connectBtn = Theme.Action(btnText, btnStyle, btnGlyph);
            connectBtn.Enabled = canConnect || canWake;
            connectBtn.Click += async delegate
            {
                if (canWake) { TriggerWakeOnLan(displayName, peerMac); return; }
                await ConnectToDeviceAsync(endpoint, displayName, peer);
            };

            var bot = Theme.Grid(3);
            Theme.FillColumn(bot);
            Theme.FixedColumn(bot, 8);
            Theme.FixedColumn(bot, 96);
            Theme.Row(bot, 32, badge, null, connectBtn);

            var stack = Theme.Grid(1);
            Theme.FillColumn(stack);
            Theme.Row(stack, 38, top);
            Theme.Row(stack, 10);
            Theme.Row(stack, 32, bot);
            card.Controls.Add(stack);
            card.AttachInteractiveHover(stack);
            icon.MouseUp += delegate(object s, MouseEventArgs me) { if (me.Button == MouseButtons.Right) ShowPeerActionMenu(card, peer, displayName); };
            titleBlock.MouseUp += delegate(object s, MouseEventArgs me) { if (me.Button == MouseButtons.Right) ShowPeerActionMenu(card, peer, displayName); };
            return card;
        }

        private void SyncPeerListLayout()
        {
            if (devicesDesk == null || peerListHost == null || peerListRow < 0) return;
            float scale = CurrentDpiScale();
            peerListHost.Visible = computersExpanded;
            devicesDesk.RowStyles[peerListRow].Height = computersExpanded ? SumRows(peerListHost) : 0;

            if (mobileSpacerRow >= 0 && mobileGroupRow >= 0 && mobileGroupGapRow >= 0 && mobileListRow >= 0 && mobileListHost != null)
            {
                if (mobilesGroupBtn != null && mobilesGroupBtn.Parent != null)
                    mobilesGroupBtn.Parent.Visible = hasMobilePeers;
                mobileListHost.Visible = hasMobilePeers && mobilesExpanded;
                devicesDesk.RowStyles[mobileSpacerRow].Height = hasMobilePeers ? 14f * scale : 0f;
                devicesDesk.RowStyles[mobileGroupRow].Height = hasMobilePeers ? 28f * scale : 0f;
                devicesDesk.RowStyles[mobileGroupGapRow].Height = (hasMobilePeers && mobilesExpanded) ? 8f * scale : 0f;
                devicesDesk.RowStyles[mobileListRow].Height = (hasMobilePeers && mobilesExpanded) ? SumRows(mobileListHost) : 0f;
            }

            RecalculateDevicesDeskHeight();
            if (devicesViewport != null) devicesViewport.RefreshLayout();
            NotifyOnboardingLayoutChanged();
        }

        private Control BuildThisPcCard()
        {
            var card = new Theme.Card { Padding = new Padding(16, 10, 14, 10), Interactive = true };
            var row = Theme.Grid(6);
            Theme.FixedColumn(row, 38);
            Theme.FixedColumn(row, 14);
            Theme.FillColumn(row);
            Theme.FixedColumn(row, 8);
            Theme.FixedColumn(row, 32);
            Theme.FixedColumn(row, 28);

            bool hostReady = allowIncomingControl && boboHostServer != null && boboHostServer.IsRunning;
            var icon = new Theme.IconTile(Theme.Glyph.WindowsTile, false, Theme.Accent, Theme.Paper, 8f)
            {
                Status = hostReady ? Theme.TileStatus.Online : Theme.TileStatus.None
            };
            string tag = "本机";
            if (!allowIncomingControl) tag = "本机 · 已暂停被控";
            else if (boboHostServer == null || !boboHostServer.IsRunning) tag = "本机 · 端口未就绪";
            var selfTitle = new Theme.SelfDeviceTitle(Environment.MachineName, tag, Theme.PillTone.Info);

            var infoBtn = Theme.Action("", Theme.ButtonStyle.IconGhost, Theme.Glyph.Info);
            infoBtn.AccessibleName = "查看本机网络与隐藏设备管理";
            infoBtn.Margin = new Padding(0, 4, 0, 4);
            infoBtn.Click += delegate { ShowThisPcMenu(infoBtn); };

            var openBtn = Theme.Action("", Theme.ButtonStyle.IconGhost, Theme.Glyph.ChevronRight);
            openBtn.AccessibleName = "前往本机远程协助与配对";
            openBtn.Margin = new Padding(0, 4, 0, 4);
            openBtn.Click += delegate { ShowPage(AssistPage); };

            Theme.Row(row, 38, icon, null, selfTitle, null, infoBtn, openBtn);
            card.Controls.Add(row);
            card.AttachInteractiveHover(row);
            selfTitle.Cursor = Cursors.Hand;
            selfTitle.Click += delegate { ShowPage(AssistPage); };
            return card;
        }

        private Control BuildPeerDeviceCard(TsPeer peer)
        {
            var card = new Theme.Card { Padding = new Padding(16, 10, 14, 10), Interactive = true };
            string displayName = deviceCatalog != null
                ? deviceCatalog.ResolveDisplayName(peer.Ip, peer.HostName, PeerName(peer))
                : PeerName(peer);
            bool hasLanTag = !string.IsNullOrEmpty(peer.LinkText) && peer.LinkText.IndexOf("局域网", StringComparison.Ordinal) >= 0;
            DevicePresenceState presence = peer.EffectivePresence;
            bool isOnline = presence == DevicePresenceState.Online;
            bool isHostNotReady = presence == DevicePresenceState.HostNotReady;
            bool isUnverified = presence == DevicePresenceState.Unverified;
            bool canConnect = isOnline || isUnverified || isHostNotReady;
            string endpoint = peer.PrimaryEndpoint;

            var row = Theme.Grid(9);
            Theme.FixedColumn(row, 38);
            Theme.FixedColumn(row, 14);
            Theme.FillColumn(row);
            Theme.FixedColumn(row, 10);
            Theme.FixedColumn(row, 96);
            Theme.FixedColumn(row, 6);
            Theme.FixedColumn(row, 32);
            Theme.FixedColumn(row, 2);
            Theme.FixedColumn(row, 28);

            string primaryPill;
            Theme.PillTone stateTone;
            Theme.TileStatus tileStatus;
            TsPeer.ResolveCardBadge(peer, out primaryPill, out stateTone, out tileStatus);

            bool directReady = peer.IsDirectConnectReady;
            bool needsVerify = peer.IsOnlineNeedsVerification;
            Color tileBg = directReady ? Theme.Accent : (needsVerify ? Theme.WarningLight : Theme.SurfaceSubtle);
            Color tileFg = directReady ? Theme.Paper : (needsVerify ? Theme.Warning : Theme.Muted);

            var icon = new Theme.IconTile(
                PeerOsGlyph(peer),
                !directReady,
                tileBg,
                tileFg,
                8f);
            icon.Status = tileStatus;

            string secondaryPill = (isOnline && hasLanTag) ? "局域网" : null;
            var titleCtrl = new Theme.SelfDeviceTitle(displayName, primaryPill, stateTone, secondaryPill);
            titleCtrl.Cursor = Cursors.Hand;
            titleCtrl.Click += delegate { OpenDeviceDetail(displayName, endpoint, presence, peer.LinkText, true, peer); };
            titleCtrl.DoubleClick += async delegate
            {
                if (canConnect) await ConnectToDeviceAsync(endpoint, displayName, peer);
            };
            deviceCardToolTip.SetToolTip(titleCtrl, primaryPill + " · " + endpoint + " · " + peer.LinkText);

            string peerMac = ResolvePeerMacAddress(peer);
            bool canWake = !canConnect && !string.IsNullOrEmpty(peerMac);
            string btnText = directReady ? "连接" : (needsVerify ? "验证连接" : (isHostNotReady ? "重试" : (isUnverified ? "连接" : (canWake ? "唤醒" : "离线"))));
            Theme.ButtonStyle btnStyle = directReady ? Theme.ButtonStyle.AccentSoft
                : (needsVerify ? Theme.ButtonStyle.WarningSoft : Theme.ButtonStyle.Secondary);
            Theme.Glyph btnGlyph = needsVerify ? Theme.Glyph.Key : (canConnect ? Theme.Glyph.Arrow : (canWake ? Theme.Glyph.Power : Theme.Glyph.None));

            var connectBtn = Theme.Action(btnText, btnStyle, btnGlyph);
            connectBtn.Enabled = canConnect || canWake;
            connectBtn.Margin = new Padding(0, 3, 0, 3);
            connectBtn.Click += async delegate
            {
                if (canWake)
                {
                    TriggerWakeOnLan(displayName, peerMac);
                    return;
                }
                await ConnectToDeviceAsync(endpoint, displayName, peer);
            };

            var infoBtn = Theme.Action("", Theme.ButtonStyle.IconGhost, Theme.Glyph.Info);
            infoBtn.AccessibleName = "管理此设备";
            infoBtn.Margin = new Padding(0, 4, 0, 4);
            infoBtn.Click += delegate { ShowPeerActionMenu(infoBtn, peer, displayName); };

            var detailBtn = Theme.Action("", Theme.ButtonStyle.IconGhost, Theme.Glyph.ChevronRight);
            detailBtn.AccessibleName = "查看设备详情";
            detailBtn.Margin = new Padding(0, 4, 0, 4);
            detailBtn.Click += delegate { OpenDeviceDetail(displayName, endpoint, presence, peer.LinkText, true, peer); };

            Theme.Row(row, 38, icon, null, titleCtrl, null, connectBtn, null, infoBtn, null, detailBtn);
            card.Controls.Add(row);
            card.AttachInteractiveHover(row);
            icon.MouseUp += delegate(object sender, MouseEventArgs me)
            {
                if (me.Button == MouseButtons.Right) ShowPeerActionMenu(card, peer, displayName);
            };
            titleCtrl.MouseUp += delegate(object sender, MouseEventArgs me)
            {
                if (me.Button == MouseButtons.Right) ShowPeerActionMenu(card, peer, displayName);
            };
            return card;
        }

        private void ShowThisPcMenu(Control anchor)
        {
            var menu = CreateCleanPopupMenu();
            bool serverUp = boboHostServer != null && boboHostServer.IsRunning;
            string portText = serverUp ? ("端口 " + boboHostServer.ListeningPort + (boboHostServer.IsUsingFallbackPort ? " (备用)" : "")) : "未启动";
            var header = new ToolStripMenuItem("本机：" + Environment.MachineName + " · " + portText)
            {
                Enabled = false,
                ShowShortcutKeys = false,
                Padding = new Padding(DevicePixels(10), DevicePixels(5), DevicePixels(14), DevicePixels(5))
            };
            menu.Items.Add(header);
            menu.Items.Add(new ToolStripSeparator());

            string code = BoBoIdentityStore.Default.FormattedDeviceCode;
            AddPopupItem(menu, "复制本机设备码：" + code, delegate { CopyHostAddress("本机设备码", code); }, Theme.Glyph.Copy);
            if (!string.IsNullOrEmpty(hostSnapshot.LanIpv4))
                AddPopupItem(menu, "复制局域网 IP：" + hostSnapshot.LanIpv4, delegate { CopyHostAddress("局域网 IP", hostSnapshot.LanIpv4); }, Theme.Glyph.Copy);
            if (!string.IsNullOrEmpty(hostSnapshot.TailscaleIpv4))
                AddPopupItem(menu, "复制跨网 IP：" + hostSnapshot.TailscaleIpv4, delegate { CopyHostAddress("跨网 IP", hostSnapshot.TailscaleIpv4); }, Theme.Glyph.Copy);
            AddPopupItem(menu, "前往「开始协助」生成 4 位配对码", delegate { ShowPage(AssistPage); }, Theme.Glyph.Key);

            int hiddenCount = deviceCatalog != null ? deviceCatalog.HiddenKeys.Count : 0;
            if (hiddenCount > 0)
            {
                menu.Items.Add(new ToolStripSeparator());
                AddPopupItem(menu, "恢复已隐藏的设备（" + hiddenCount + " 条规则）", async delegate
                {
                    deviceCatalog.UnhideAll();
                    deviceCatalog.Save();
                    SetDevicesHint("已恢复所有此前隐藏的设备，正在刷新列表…", Theme.Success);
                    await RefreshNetworkDevices();
                }, Theme.Glyph.Refresh);
            }

            ShowMenuAnchored(menu, anchor);
        }

        private void ShowPeerActionMenu(Control anchor, TsPeer peer, string displayName)
        {
            if (peer == null) return;
            var menu = CreateCleanPopupMenu();
            string endpoint = peer.PrimaryEndpoint;
            DevicePresenceState presence = peer.EffectivePresence;
            var infoHeader = new ToolStripMenuItem(endpoint + "  ·  " + peer.LinkText)
            {
                Enabled = false,
                ShowShortcutKeys = false,
                Padding = new Padding(DevicePixels(10), DevicePixels(5), DevicePixels(14), DevicePixels(5))
            };
            menu.Items.Add(infoHeader);
            menu.Items.Add(new ToolStripSeparator());

            if (presence == DevicePresenceState.Online || presence == DevicePresenceState.Unverified || presence == DevicePresenceState.HostNotReady)
            {
                AddPopupItem(menu, presence == DevicePresenceState.HostNotReady ? "重新检测并连接" : "连接远程桌面",
                    async delegate { await ConnectToDeviceAsync(endpoint, displayName, peer); }, Theme.Glyph.Arrow);
            }
            string menuMac = ResolvePeerMacAddress(peer);
            if (!string.IsNullOrEmpty(menuMac))
            {
                AddPopupItem(menu, "远程开机唤醒 (WoL · " + menuMac + ")", delegate { TriggerWakeOnLan(displayName, menuMac); }, Theme.Glyph.Power);
            }
            AddPopupItem(menu, "发送文件到此设备", delegate
            {
                remoteId.Text = endpoint;
                ShowPage(AssistPage);
                SelectAssistMode(1);
            }, Theme.Glyph.Send);
            AddPopupItem(menu, "修改备注名称…", delegate { ShowRenameDeviceDialog(peer, displayName); }, Theme.Glyph.Sliders);
            AddPopupItem(menu, "复制设备地址：" + endpoint, delegate { CopyHostAddress("设备地址", endpoint); }, Theme.Glyph.Copy);

            bool isFav = favorites.Exists(f => f.Stream && string.Equals(f.Address, endpoint, StringComparison.OrdinalIgnoreCase));
            AddPopupItem(menu, isFav ? "移出收藏设备" : "加入收藏设备", delegate
            {
                var item = new SavedDevice(true, endpoint);
                if (isFav) favorites.RemoveAll(f => f.SameAs(item));
                else favorites.Insert(0, item);
                SaveFavorites();
            }, isFav ? Theme.Glyph.StarFilled : Theme.Glyph.Star);

            menu.Items.Add(new ToolStripSeparator());
            AddPopupItem(menu, "移除 / 隐藏此设备", delegate { RemoveOrHidePeer(peer, displayName); }, Theme.Glyph.Trash, true);

            ShowMenuAnchored(menu, anchor);
        }

        private void ShowMenuAnchored(ContextMenuStrip menu, Control anchor)
        {
            if (menu == null) return;
            menu.PerformLayout();
            Size pref = menu.PreferredSize;
            Point pt = (anchor != null && !anchor.IsDisposed && anchor.Width <= DevicePixels(64))
                ? anchor.PointToScreen(new Point(anchor.Width - pref.Width, anchor.Height + DevicePixels(4)))
                : Cursor.Position;

            Screen scr = Screen.FromPoint(pt);
            if (scr == null) scr = Screen.PrimaryScreen;
            if (scr != null)
            {
                Rectangle wa = scr.WorkingArea;
                int x = Math.Max(wa.Left + 8, Math.Min(pt.X, Math.Max(wa.Left + 8, wa.Right - pref.Width - 8)));
                int y = Math.Max(wa.Top + 8, Math.Min(pt.Y, Math.Max(wa.Top + 8, wa.Bottom - pref.Height - 8)));
                pt = new Point(x, y);
            }
            menu.Show(pt);
        }

        private void RemoveOrHidePeer(TsPeer peer, string displayName)
        {
            if (peer == null || deviceCatalog == null) return;
            deviceCatalog.HideDevice(peer.Ip, peer.HostName);
            deviceCatalog.Save();
            cachedPeers.RemoveAll(p => string.Equals(p.Ip, peer.Ip, StringComparison.OrdinalIgnoreCase));
            DrawPeerRows(cachedPeers);
            UpdateQuickDeviceShortcut();
            SetDevicesHint("已移除「" + displayName + "」（在本机 (i) 菜单中可随时恢复）。", Theme.Muted);
        }

        private string ResolvePeerMacAddress(TsPeer peer)
        {
            if (peer == null) return "";
            try
            {
                List<BoBoAuthorizedPeer> saved = BoBoIdentityStore.Default.ListAuthorizedPeers();
                if (saved == null) return "";
                string peerIp = (peer.Ip ?? "").Trim();
                string peerCode = BoBoIdentityStore.NormalizeDeviceCode(peer.DeviceCode ?? "");
                string peerNode = (peer.NodeId ?? "").Trim();
                for (int i = 0; i < saved.Count; i++)
                {
                    BoBoAuthorizedPeer sp = saved[i];
                    if (sp == null || string.IsNullOrEmpty(sp.MacAddress)) continue;
                    if ((!string.IsNullOrEmpty(peerNode) && string.Equals(sp.NodeId, peerNode, StringComparison.OrdinalIgnoreCase)) ||
                        (peerCode.Length == 9 && string.Equals(BoBoIdentityStore.NormalizeDeviceCode(sp.DeviceCode), peerCode, StringComparison.Ordinal)) ||
                        (!string.IsNullOrEmpty(peerIp) && string.Equals(sp.LastHost, peerIp, StringComparison.OrdinalIgnoreCase)))
                    {
                        return sp.MacAddress;
                    }
                }
            }
            catch { }
            return "";
        }

        private void TriggerWakeOnLan(string displayName, string macAddress)
        {
            Tuple<bool, int, string> res = BoBoWakeOnLan.SendMagicPacket(macAddress);
            if (res.Item1)
            {
                SetDevicesHint("已向「" + displayName + "」(" + macAddress + ") 发送远程唤醒包（" + res.Item2 + " 路局域网广播），请稍候刷新。", Theme.Success);
                SetStatus("已发送远程开机唤醒包：" + displayName + " (" + macAddress + ")", Theme.PillTone.Success);
            }
            else
            {
                SetDevicesHint(res.Item3, Theme.Warning);
                SetStatus(res.Item3, Theme.PillTone.Warning);
            }
        }

        private void ShowAddDeviceDialog()
        {
            DialogResult res = ShowScaledDialog("添加设备", 440, 290, delegate(Theme.UnifiedDialogForm dlg, TableLayoutPanel root)
            {
                root.Padding = new Padding(22, 18, 22, 18);

                Theme.Row(root, 22, Theme.Text("设备地址或 9 位设备码", Theme.TextSize.Small, Theme.Muted));
                Theme.Row(root, 6);
                TextBox addrInput = Theme.InputBox("设备地址", "");
                Theme.Cue(addrInput, "例如 192.168.1.20、100.x.x.x 或 9 位 BoBo 设备码");
                Theme.Row(root, 38, Theme.WrapInput(addrInput));
                Theme.Row(root, 12);

                Theme.Row(root, 22, Theme.Text("备注名称（选填）", Theme.TextSize.Small, Theme.Muted));
                Theme.Row(root, 6);
                TextBox aliasInput = Theme.InputBox("备注名称", "");
                Theme.Cue(aliasInput, "例如：家里台式机 / 办公室笔记本");
                Theme.Row(root, 38, Theme.WrapInput(aliasInput));
                Theme.Row(root, 12);

                var typeRow = Theme.Grid(3);
                Theme.FixedColumn(typeRow, 76);
                Theme.FixedColumn(typeRow, 10);
                Theme.FillColumn(typeRow);
                ComboBox typeChoice = Theme.Choice("设备类型", false);
                typeChoice.Items.AddRange(new object[] { "电脑 (Windows / macOS)", "手机 / 平板 (Android / iOS)" });
                typeChoice.SelectedIndex = 0;
                Theme.Row(typeRow, 36, Theme.Text("设备类型", Theme.TextSize.Small, Theme.Muted), null, Theme.WrapInput(typeChoice));
                Theme.Row(root, 36, typeRow);
                Theme.Row(root, 16);

                var btnRow = Theme.Grid(4);
                Theme.FillColumn(btnRow);
                Theme.FixedColumn(btnRow, 86);
                Theme.FixedColumn(btnRow, 10);
                Theme.FixedColumn(btnRow, 104);
                var cancelBtn = Theme.Action("取消", Theme.ButtonStyle.Secondary);
                cancelBtn.Click += delegate { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); };
                var okBtn = Theme.Action("添加设备", Theme.ButtonStyle.Primary);
                okBtn.Click += delegate
                {
                    string err;
                    string clean = NormalizeFavoriteTarget(addrInput.Text, out err);
                    if (clean == null)
                    {
                        MessageBox.Show(dlg, err ?? "请输入有效的 IP 地址或 9 位 BoBo 设备码。", "格式无效", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        addrInput.Focus();
                        return;
                    }
                    if (deviceCatalog != null)
                    {
                        deviceCatalog.AddOrUpdateManual(clean, aliasInput.Text, typeChoice.SelectedIndex == 1);
                        deviceCatalog.Save();
                    }
                    dlg.DialogResult = DialogResult.OK;
                    dlg.Close();
                };
                Theme.Row(btnRow, 36, null, cancelBtn, null, okBtn);
                Theme.Row(root, 36, btnRow);

                dlg.AcceptButton = okBtn;
                dlg.CancelButton = cancelBtn;
            });

            if (res == DialogResult.OK)
            {
                SetDevicesHint("已添加设备到列表，正在更新状态…", Theme.Success);
                var _ = RefreshNetworkDevices();
            }
        }

        private void ShowRenameDeviceDialog(TsPeer peer, string currentName)
        {
            DialogResult res = ShowScaledDialog("修改设备备注", 392, 180, delegate(Theme.UnifiedDialogForm dlg, TableLayoutPanel root)
            {
                root.Padding = new Padding(22, 18, 22, 16);
                Theme.Row(root, 22, Theme.Text("为 " + peer.Ip + " 设置备注（留空恢复默认）", Theme.TextSize.Small, Theme.Muted));
                Theme.Row(root, 8);
                TextBox box = Theme.InputBox("备注名称", currentName);
                Theme.Row(root, 38, Theme.WrapInput(box));
                Theme.Row(root, 16);

                var btnRow = Theme.Grid(4);
                Theme.FillColumn(btnRow);
                Theme.FixedColumn(btnRow, 82);
                Theme.FixedColumn(btnRow, 10);
                Theme.FixedColumn(btnRow, 88);
                var cancelBtn = Theme.Action("取消", Theme.ButtonStyle.Secondary);
                cancelBtn.Click += delegate { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); };
                var saveBtn = Theme.Action("保存", Theme.ButtonStyle.Primary);
                saveBtn.Click += delegate
                {
                    if (deviceCatalog != null)
                    {
                        deviceCatalog.SetAlias(peer.Ip, peer.HostName, box.Text);
                        deviceCatalog.Save();
                    }
                    dlg.DialogResult = DialogResult.OK;
                    dlg.Close();
                };
                Theme.Row(btnRow, 36, null, cancelBtn, null, saveBtn);
                Theme.Row(root, 36, btnRow);

                dlg.AcceptButton = saveBtn;
                dlg.CancelButton = cancelBtn;
            });

            if (res == DialogResult.OK)
            {
                lastPeerGridSignature = "";
                DrawPeerRows(cachedPeers);
                UpdateQuickDeviceShortcut();
            }
        }

        // ==================== DEVICE DETAIL PAGE ====================

        private Control BuildDeviceDetailPage()
        {
            TableLayoutPanel desk;
            detailViewport = CreatePage(640, out desk);
            detailDesk = desk;

            // Header: [可远控/远控未就绪/待验证/离线] DEVICE-NAME  ...  [收藏] [移除]
            var head = Theme.Grid(7);
            Theme.FixedColumn(head, 146);
            Theme.FixedColumn(head, 12);
            Theme.FillColumn(head);
            Theme.FixedColumn(head, 12);
            Theme.FixedColumn(head, 92);
            Theme.FixedColumn(head, 8);
            Theme.FixedColumn(head, 76);

            detailStatusBadge = new Theme.Badge("可远控", Theme.PillTone.Success);
            detailTitleLabel = Theme.Text("未选择设备", Theme.TextSize.Title, Theme.Ink);
            detailFavButton = Theme.Action("收藏", Theme.ButtonStyle.Secondary, Theme.Glyph.Star);
            detailFavButton.Margin = new Padding(0, 4, 0, 4);
            detailFavButton.Click += delegate { ToggleDetailDeviceFavorite(); };

            detailRemoveButton = Theme.Action("移除", Theme.ButtonStyle.DangerSoft);
            detailRemoveButton.Margin = new Padding(0, 4, 0, 4);
            detailRemoveButton.Click += delegate
            {
                if (string.IsNullOrEmpty(detailDeviceAddress) || deviceCatalog == null) return;
                deviceCatalog.HideDevice(detailDeviceAddress, detailDeviceName);
                deviceCatalog.Save();
                cachedPeers.RemoveAll(p => string.Equals(p.Ip, detailDeviceAddress, StringComparison.OrdinalIgnoreCase));
                DrawPeerRows(cachedPeers);
                UpdateQuickDeviceShortcut();
                ShowPage(AllDevicesPage);
                SetDevicesHint("已移除「" + detailDeviceName + "」。", Theme.Muted);
            };

            Theme.Row(head, 44, detailStatusBadge, null, detailTitleLabel, null, detailFavButton, null, detailRemoveButton);
            Theme.Row(desk, 44, head);
            Theme.Row(desk, 18);

            // Hero Preview Card with attached bottom toolbar
            var heroCard = new Theme.Card { Padding = new Padding(0) };
            detailHeroCard = heroCard;
            var hc = Theme.Grid(1);
            Theme.FillColumn(hc);
            detailPreviewCardLayout = hc;

            detailPreviewCanvas = new DevicePreviewCanvas();
            detailPreviewCanvas.ConnectRequested += async delegate
            {
                if (!string.IsNullOrEmpty(detailDeviceAddress))
                    await ConnectToDeviceAsync(detailDeviceAddress, detailDeviceName, detailDevicePeer);
            };
            detailPreviewCanvas.DisconnectRequested += delegate
            {
                DisconnectActiveStreamSession();
            };
            detailPreviewRow = hc.RowCount;
            Theme.Row(hc, 228, detailPreviewCanvas);
            Theme.Row(hc, 1, Theme.Rule());

            // Attached 4-slot action strip: 低延迟串流 | 通用桌面 | 文件传输 | 画质设置
            var strip = Theme.Grid(7);
            Theme.FillColumn(strip);
            Theme.FixedColumn(strip, 1);
            Theme.FillColumn(strip);
            Theme.FixedColumn(strip, 1);
            Theme.FillColumn(strip);
            Theme.FixedColumn(strip, 1);
            Theme.FillColumn(strip);

            var actStream = Theme.Action("低延迟串流", Theme.ButtonStyle.ToolbarAction, Theme.Glyph.Bolt);
            Theme.SetGlyphTint(actStream, Theme.Accent);
            actStream.Click += async delegate
            {
                if (!string.IsNullOrEmpty(detailDeviceAddress))
                    await ConnectToDeviceAsync(detailDeviceAddress, detailDeviceName, detailDevicePeer);
            };

            var actDesktop = Theme.Action("发送文件", Theme.ButtonStyle.ToolbarAction, Theme.Glyph.Send);
            actDesktop.Click += delegate
            {
                if (!string.IsNullOrEmpty(detailDeviceAddress)) remoteId.Text = detailDeviceAddress;
                ShowPage(AssistPage);
                SelectAssistMode(1);
            };

            var actFile = Theme.Action("管理授权", Theme.ButtonStyle.ToolbarAction, Theme.Glyph.Shield);
            actFile.Click += delegate
            {
                ShowAuthorizedPeersDialog();
            };

            var actSettings = Theme.Action("画质与抗丢包", Theme.ButtonStyle.ToolbarAction, Theme.Glyph.Sliders);
            actSettings.Click += delegate
            {
                ShowPage(SettingsPage);
                SelectSettingsTab(2);
            };

            Theme.Row(strip, 52, actStream, MakeToolbarDivider(), actDesktop, MakeToolbarDivider(), actFile, MakeToolbarDivider(), actSettings);
            Theme.Row(hc, 52, strip);
            heroCard.Controls.Add(hc);

            detailHeroCardRow = desk.RowCount;
            Theme.Row(desk, 282, heroCard);
            Theme.Row(desk, 24);

            // Quick-launch quality presets section
            Theme.Row(desk, 26, Theme.Text("快速启动画质档位", Theme.TextSize.Caption, Theme.CaptionInk));
            Theme.Row(desk, 10);

            var quickCard = new Theme.Card { Padding = new Padding(18, 18, 18, 18), DashedBorder = true };
            var qGrid = Theme.Grid(5);
            Theme.FillColumn(qGrid);
            Theme.FixedColumn(qGrid, 12);
            Theme.FillColumn(qGrid);
            Theme.FixedColumn(qGrid, 12);
            Theme.FillColumn(qGrid);

            Theme.Row(qGrid, 44,
                MakeQuickPresetButton("外网流畅 1080p60", WanWideProfile), null,
                MakeQuickPresetButton("外网高清 2K60", 2), null,
                MakeQuickPresetButton("弱网抗丢包 720p30", WeakNetProfile));
            Theme.Row(qGrid, 12);
            Theme.Row(qGrid, 44,
                MakeQuickPresetButton("局域网 2K120 高刷", 6), null,
                MakeQuickPresetButton("电竞高刷 2K144", 7), null,
                MakeQuickPresetButton("4K60 超清办公", 8));
            quickCard.Controls.Add(qGrid);
            Theme.Row(desk, 136, quickCard);

            detailViewport.ContentWidthChanged += delegate(int contentW) { AdjustDetailPreviewAspect(contentW); };
            RecalculateDetailDeskHeight();
            return detailViewport;
        }

        private static Control MakeToolbarDivider()
        {
            var wrap = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Paper, Padding = new Padding(0, 14, 0, 14), Margin = Padding.Empty };
            wrap.Controls.Add(new Panel { Dock = DockStyle.Fill, BackColor = Theme.Divider });
            return wrap;
        }

        private Button MakeQuickPresetButton(string caption, int presetIndex)
        {
            var btn = Theme.Action(caption, Theme.ButtonStyle.Secondary, Theme.Glyph.Bolt);
            btn.Click += async delegate
            {
                if (presetIndex >= 0 && presetIndex < quality.Items.Count)
                    quality.SelectedIndex = presetIndex;
                if (!string.IsNullOrEmpty(detailDeviceAddress))
                    await ConnectToDeviceAsync(detailDeviceAddress, detailDeviceName);
                else
                    ShowPage(AssistPage);
            };
            return btn;
        }

        private void AdjustDetailPreviewAspect(int contentWidth)
        {
            if (!initialScaleApplied || detailPreviewCardLayout == null || detailDesk == null || detailPreviewRow < 0 || detailHeroCardRow < 0) return;
            float scale = CurrentDpiScale();
            int innerW = Math.Max(320, contentWidth - detailDesk.Padding.Horizontal);
            int targetPreviewH = (int)Math.Round(innerW * 0.28f);
            int minH = (int)Math.Round(196 * scale);
            int maxH = (int)Math.Round(268 * scale);
            targetPreviewH = Math.Max(minH, Math.Min(maxH, targetPreviewH));

            detailPreviewCardLayout.RowStyles[detailPreviewRow].Height = targetPreviewH;
            detailDesk.RowStyles[detailHeroCardRow].Height = SumRows(detailPreviewCardLayout) + (detailHeroCard == null ? 0 : detailHeroCard.Padding.Vertical);
            RecalculateDetailDeskHeight();
        }

        private void RecalculateDetailDeskHeight()
        {
            if (detailDesk == null) return;
            detailDesk.Height = SumRows(detailDesk);
            detailDesk.PerformLayout();
        }

        private void OpenDeviceDetail(string name, string address, bool online, string link, bool isStream)
        {
            TsPeer matched = null;
            DevicePresenceState state = online ? DevicePresenceState.Online : DevicePresenceState.Offline;
            if (quickDevicePeer != null && string.Equals(address, quickDeviceAddress, StringComparison.OrdinalIgnoreCase))
            {
                matched = quickDevicePeer;
                state = quickDevicePresence;
            }
            else if (!online && cachedPeers != null && !string.IsNullOrEmpty(address))
            {
                for (int i = 0; i < cachedPeers.Count; i++)
                {
                    if (string.Equals(cachedPeers[i].PrimaryEndpoint, address, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(cachedPeers[i].Ip, address, StringComparison.OrdinalIgnoreCase))
                    {
                        matched = cachedPeers[i];
                        state = matched.EffectivePresence;
                        break;
                    }
                }
                if (matched == null && !string.IsNullOrEmpty(link) && link.IndexOf("待验证", StringComparison.Ordinal) >= 0)
                    state = DevicePresenceState.Unverified;
            }
            OpenDeviceDetail(name, address, state, link, isStream, matched);
        }

        private void OpenDeviceDetail(string name, string address, DevicePresenceState presence, string link, bool isStream, TsPeer sourcePeer)
        {
            detailDeviceName = string.IsNullOrWhiteSpace(name) ? address : name;
            detailDeviceAddress = address ?? "";
            detailDevicePresence = presence;
            detailDeviceOnline = presence == DevicePresenceState.Online;
            detailDevicePeer = sourcePeer;
            detailDeviceLink = link ?? "";
            detailDeviceIsStream = isStream;

            if (detailTitleLabel != null) detailTitleLabel.Text = detailDeviceName;
            if (detailStatusBadge != null)
            {
                if (sourcePeer != null)
                {
                    string pillText;
                    Theme.PillTone tone;
                    Theme.TileStatus unusedTile;
                    TsPeer.ResolveCardBadge(sourcePeer, out pillText, out tone, out unusedTile);
                    detailStatusBadge.UpdateStatus(pillText, tone);
                }
                else
                {
                    string pillText = TsPeer.FormatPresenceLabel(presence, true);
                    Theme.PillTone tone = presence == DevicePresenceState.Online
                        ? Theme.PillTone.Success
                        : (presence == DevicePresenceState.HostNotReady ? Theme.PillTone.Warning : Theme.PillTone.Neutral);
                    detailStatusBadge.UpdateStatus(pillText, tone);
                }
            }
            if (detailPreviewCanvas != null)
                detailPreviewCanvas.SetDevice(detailDeviceName, detailDeviceAddress, detailDeviceLink, presence);
            SyncDetailFavoriteButton();
            SyncActiveControlIndicators();
            ShowPage(DeviceDetailPage);
        }

        private void SyncDetailFavoriteButton()
        {
            if (detailFavButton == null) return;
            bool exists = !string.IsNullOrEmpty(detailDeviceAddress) && favorites.Exists(f =>
                f.Stream == detailDeviceIsStream && string.Equals(f.Address, detailDeviceAddress, StringComparison.OrdinalIgnoreCase));
            detailFavButton.Text = exists ? "已收藏" : "收藏";
            Theme.ChangeGlyph(detailFavButton, exists ? Theme.Glyph.StarFilled : Theme.Glyph.Star);
            Theme.SetGlyphTint(detailFavButton, exists ? Theme.Accent : Theme.Muted);
        }

        private void ToggleDetailDeviceFavorite()
        {
            if (string.IsNullOrEmpty(detailDeviceAddress)) return;
            var item = new SavedDevice(detailDeviceIsStream, detailDeviceAddress);
            int idx = favorites.FindIndex(f => f.SameAs(item));
            if (idx >= 0) favorites.RemoveAt(idx);
            else favorites.Insert(0, item);
            SaveFavorites();
            SyncDetailFavoriteButton();
        }

        private sealed class DevicePreviewCanvas : Control
        {
            private static readonly Font CachedLiveFont = new Font("Microsoft YaHei UI", 8.4f, FontStyle.Bold);
            private static readonly Font CachedShuffleFont = new Font("Microsoft YaHei UI", 8.1f, FontStyle.Regular);
            private static readonly Font CachedCtaFont = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            private static readonly Font CachedMetaFont = new Font("Consolas", 8.75f);
            private readonly UiTransition ctaHoverTransition;
            private readonly UiTransition shuffleHoverTransition;
            private readonly UiTransition pressTransition;
            private string deviceName = "";
            private string deviceAddress = "";
            private string linkText = "";
            private bool online = true;
            private DevicePresenceState presence = DevicePresenceState.Offline;
            private bool controlling;
            private bool hovered;
            private bool hoverShuffle;
            private bool pressed;
            private int wallpaperIndex;
            private RectangleF shuffleRect = RectangleF.Empty;

            internal event Action ConnectRequested;
            internal event Action DisconnectRequested;

            internal DevicePreviewCanvas()
            {
                ctaHoverTransition = new UiTransition(this);
                shuffleHoverTransition = new UiTransition(this);
                pressTransition = new UiTransition(this);
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                Cursor = Cursors.Hand;
                DoubleBuffered = true;
                ResizeRedraw = true;
                wallpaperIndex = DeviceWallpaperGallery.GetOrAssignIndex("__init__");
            }

            internal void SetDevice(string name, string address, string link, bool isOnline)
            {
                SetDevice(name, address, link, isOnline ? DevicePresenceState.Online : DevicePresenceState.Offline);
            }

            internal void SetDevice(string name, string address, string link, DevicePresenceState state)
            {
                deviceName = name ?? "";
                deviceAddress = address ?? "";
                linkText = link ?? "";
                presence = state;
                online = state == DevicePresenceState.Online;
                string key = !string.IsNullOrEmpty(deviceAddress) ? deviceAddress : deviceName;
                wallpaperIndex = DeviceWallpaperGallery.GetOrAssignIndex(key);
                Invalidate();
            }

            internal void SetControlling(bool active)
            {
                if (controlling == active) return;
                controlling = active;
                Invalidate();
            }

            private void SyncHoverState()
            {
                ctaHoverTransition.AnimateTo(hovered && !hoverShuffle ? 1f : 0f, 135, UiEase.EaseOutExpo);
                shuffleHoverTransition.AnimateTo(hoverShuffle ? 1f : 0f, 110, UiEase.EaseOutExpo);
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                hovered = true;
                SyncHoverState();
                Invalidate();
                base.OnMouseEnter(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                hovered = false;
                hoverShuffle = false;
                if (pressed)
                {
                    pressed = false;
                    pressTransition.AnimateTo(0f, 180, UiEase.EaseOutQuint);
                }
                SyncHoverState();
                Invalidate();
                base.OnMouseLeave(e);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    pressed = true;
                    pressTransition.AnimateTo(1f, 60, UiEase.EaseOutQuint);
                    Invalidate();
                }
                base.OnMouseDown(e);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                if (pressed)
                {
                    pressed = false;
                    pressTransition.AnimateTo(0f, 180, UiEase.EaseOutQuint);
                    Invalidate();
                }
                base.OnMouseUp(e);
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                base.OnMouseCaptureChanged(e);
                if (!pressed || Capture) return;
                pressed = false;
                pressTransition.AnimateTo(0f, 180, UiEase.EaseOutQuint);
                Invalidate();
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                bool overShuffle = !shuffleRect.IsEmpty && shuffleRect.Contains(e.Location);
                if (overShuffle != hoverShuffle)
                {
                    hoverShuffle = overShuffle;
                    SyncHoverState();
                    Invalidate();
                }
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                base.OnMouseClick(e);
                if (e.Button != MouseButtons.Left) return;
                if (!shuffleRect.IsEmpty && shuffleRect.Contains(e.Location))
                {
                    string key = !string.IsNullOrEmpty(deviceAddress) ? deviceAddress : deviceName;
                    wallpaperIndex = DeviceWallpaperGallery.CycleRandomIndex(key);
                    Invalidate();
                    return;
                }
                if (controlling)
                {
                    var handler = DisconnectRequested;
                    if (handler != null) handler();
                    return;
                }
                var connectHandler = ConnectRequested;
                if (connectHandler != null) connectHandler();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(Theme.Paper);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                float scale = g.DpiX / 96f;
                float ctaHover = ctaHoverTransition.Value;
                float shuffleHover = shuffleHoverTransition.Value;
                float press = pressTransition.Value;

                var rect = new RectangleF(1f, 1f, Math.Max(2f, Width - 2f), Math.Max(2f, Height - 1f));
                var clipState = g.Save();
                using (var topClip = Theme.RoundTop(rect, 7.5f * scale))
                {
                    g.SetClip(topClip);

                    // 随机 Windows 系统风景图（或内置高质感 Windows 风景场景）
                    DeviceWallpaperGallery.DrawWallpaper(g, rect, wallpaperIndex, online);

                    float h = Height;
                    float w = Width;

                    // Top-left live status badge when actively controlling this device
                    if (controlling)
                    {
                        string liveText = "● 正在远程控制中";
                        Size lsz = TextRenderer.MeasureText(g, liveText, CachedLiveFont, new Size(260, 26),
                            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                        var livePill = new RectangleF(16f * scale, 14f * scale, lsz.Width + 22f * scale, 26f * scale);
                        Theme.Surface(g, livePill, 13f * scale, Color.FromArgb(238, Theme.Success), Color.FromArgb(115, 243, 239, 230), 1f);
                        TextRenderer.DrawText(g, liveText, CachedLiveFont, Rectangle.Round(livePill), Theme.Paper,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                    }

                    // Top-right frosted "换壁纸" mini pill
                    {
                        const string shuffleLabel = "换风景图";
                        Size ssz = TextRenderer.MeasureText(g, shuffleLabel, CachedShuffleFont, new Size(160, 24),
                            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                        float sw = ssz.Width + 22f * scale;
                        float sh = 24f * scale;
                        shuffleRect = new RectangleF(w - sw - 14f * scale, 14f * scale, sw, sh);
                        float shufflePress = hoverShuffle ? press : 0f;
                        RectangleF drawShuffle = shuffleRect;
                        drawShuffle.Y += shufflePress * 0.7f * scale;
                        int sAlpha = (int)Math.Round(168f + 62f * Math.Max(shuffleHover, shufflePress));
                        Color sBg = Color.FromArgb(sAlpha, 26, 26, 26);
                        Theme.Surface(g, drawShuffle, sh * 0.5f, sBg, Color.FromArgb(95 + (int)Math.Round(45f * shuffleHover), 243, 239, 230), 1f);
                        TextRenderer.DrawText(g, shuffleLabel, CachedShuffleFont, Rectangle.Round(drawShuffle), Color.FromArgb(243, 239, 230),
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                    }

                    // Centered clean CTA pill (connect or exit remote control)
                    string ctaText = controlling ? "退出远程控制"
                        : (presence == DevicePresenceState.Online ? "进入远程桌面"
                        : (presence == DevicePresenceState.HostNotReady ? "重新检测并连接"
                        : (presence == DevicePresenceState.Unverified ? "连接并验证" : "设备离线")));
                    float ctaH = 42f * scale;
                    float iconSz = (float)Math.Round(16f * scale);
                    float gap = (float)Math.Round(8f * scale);
                    {
                        Size textSz = TextRenderer.MeasureText(g, ctaText, CachedCtaFont, new Size(int.MaxValue, (int)ctaH),
                            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                        float contentW = iconSz + gap + textSz.Width;
                        float ctaW = Math.Max(154f * scale, contentW + 46f * scale);
                        float ctaPress = hoverShuffle ? 0f : press;
                        float liftY = (-1.1f * ctaHover + 1.2f * ctaPress) * scale;
                        var ctaRect = new RectangleF((w - ctaW) / 2f, (h - ctaH) / 2f - 4f * scale + liftY, ctaW, ctaH);
                        // Soft elevation shadow so pill stands out crisply over bright scenic photos
                        int shadowAlpha = (int)Math.Round((68f + 26f * ctaHover) * (1f - 0.35f * ctaPress));
                        var shadowRect = new RectangleF(ctaRect.X, ctaRect.Y + (3f - 1.2f * ctaPress + 0.8f * ctaHover) * scale, ctaRect.Width, ctaRect.Height);
                        Theme.Surface(g, shadowRect, ctaH * 0.5f, Color.FromArgb(Math.Max(20, shadowAlpha), 26, 24, 21), Color.Transparent, 0f);

                        Color ctaBg;
                        if (controlling)
                        {
                            Color hotAlert = ControlPaint.Dark(Theme.Alert, 0.08f);
                            ctaBg = MixPreviewColor(Theme.Alert, hotAlert, Math.Max(ctaHover, ctaPress));
                        }
                        else if (presence == DevicePresenceState.Unverified || presence == DevicePresenceState.HostNotReady)
                        {
                            Color neutralBase = presence == DevicePresenceState.HostNotReady
                                ? Color.FromArgb(236, Theme.Warning)
                                : Color.FromArgb(236, 43, 43, 43);
                            Color neutralHot = presence == DevicePresenceState.HostNotReady
                                ? Color.FromArgb(246, Theme.WarningDot)
                                : Color.FromArgb(246, 26, 26, 26);
                            ctaBg = MixPreviewColor(neutralBase, neutralHot, Math.Max(ctaHover, ctaPress));
                        }
                        else if (!online)
                        {
                            ctaBg = Color.FromArgb(206, 118, 111, 99);
                        }
                        else
                        {
                            ctaBg = MixPreviewColor(MixPreviewColor(Theme.Accent, Theme.AccentHover, ctaHover), Theme.AccentPressed, ctaPress);
                        }

                        Theme.Surface(g, ctaRect, ctaH * 0.5f, ctaBg, Color.FromArgb(135, 243, 239, 230), 1.1f);

                        float startX = (float)Math.Round(ctaRect.X + (ctaW - contentW) / 2f);
                        Theme.Glyph ctaGlyph = controlling ? Theme.Glyph.Close : Theme.Glyph.Desktop;
                        Theme.DrawGlyph(g, ctaGlyph, new RectangleF(startX, (float)Math.Round(ctaRect.Y + (ctaH - iconSz) / 2f), iconSz, iconSz), Theme.Paper);
                        TextRenderer.DrawText(g, ctaText, CachedCtaFont,
                            new Rectangle((int)Math.Round(startX + iconSz + gap), (int)Math.Round(ctaRect.Y), textSz.Width + 6, (int)Math.Round(ctaH)),
                            Theme.Paper, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                    }

                    // Bottom-left crisp frosted address & path chip
                    string meta = string.IsNullOrEmpty(deviceAddress) ? "请选择一台设备" : (deviceAddress + (string.IsNullOrEmpty(linkText) ? "" : "  ·  " + linkText));
                    {
                        Size sz = TextRenderer.MeasureText(g, meta, CachedMetaFont, new Size((int)(w - 40), 26),
                            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                        var chip = new RectangleF(16f * scale, h - 36f * scale, Math.Min(w - 32f * scale, sz.Width + 22f * scale), 24f * scale);
                        Theme.Surface(g, chip, chip.Height * 0.5f, Color.FromArgb(236, 243, 239, 230), Color.FromArgb(90, 26, 26, 26), 1f);
                        TextRenderer.DrawText(g, meta, CachedMetaFont, Rectangle.Round(chip), Theme.Ink,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                    }
                }
                g.Restore(clipState);
            }

            private static Color MixPreviewColor(Color a, Color b, float t)
            {
                if (t <= 0f) return a;
                if (t >= 1f) return b;
                return Color.FromArgb(
                    (int)Math.Round(a.A + (b.A - a.A) * t),
                    (int)Math.Round(a.R + (b.R - a.R) * t),
                    (int)Math.Round(a.G + (b.G - a.G) * t),
                    (int)Math.Round(a.B + (b.B - a.B) * t));
            }
        }

        // ==================== FAVORITES PAGE ====================

        private Control BuildFavoritesPage()
        {
            TableLayoutPanel desk;
            var viewport = CreatePage(640, out desk);
            favoritesDesk = desk;

            var addBtn = Theme.Action("添加收藏设备", Theme.ButtonStyle.Secondary);
            addBtn.Click += delegate { ToggleAddFavoriteBar(); };
            AddPageHeader(desk, "收藏设备", null, addBtn, 138);
            Theme.Row(desk, 18);

            addFavoriteCard = BuildAddFavoriteCard();
            addFavoriteCard.Visible = false;
            addFavoriteRow = desk.RowCount;
            Theme.Row(desk, 0, addFavoriteCard);

            favoritesListHost = Theme.Grid(1);
            Theme.FillColumn(favoritesListHost);
            favoritesListRow = desk.RowCount;
            Theme.Row(desk, 190, favoritesListHost);
            Theme.Row(desk, 20);

            Theme.Row(desk, 28, Theme.Text("最近连接", Theme.TextSize.Caption, Theme.CaptionInk));
            Theme.Row(desk, 10);

            recentListHost = Theme.Grid(1);
            Theme.FillColumn(recentListHost);
            recentListRow = desk.RowCount;
            Theme.Row(desk, 90, recentListHost);
            Theme.Row(desk, 16);
            Theme.Row(desk, 42, favoritesBanner);

            RefreshSavedDevices();
            return viewport;
        }

        private Control BuildAddFavoriteCard()
        {
            var card = new Theme.Card { Padding = new Padding(20, 16, 20, 16) };
            var grid = Theme.Grid(1);
            Theme.FillColumn(grid);
            Theme.Row(grid, 26, Theme.Text("添加新的收藏设备", Theme.TextSize.LabelBold, Theme.Ink));
            Theme.Row(grid, 10);

            var row = Theme.Grid(7);
            Theme.FixedColumn(row, 158);
            Theme.FixedColumn(row, 10);
            Theme.FillColumn(row);
            Theme.FixedColumn(row, 10);
            Theme.FixedColumn(row, 88);
            Theme.FixedColumn(row, 8);
            Theme.FixedColumn(row, 76);

            addFavoriteKind = Theme.Choice("收藏类型", false);
            addFavoriteKind.Items.Add("高速串流主机");
            addFavoriteKind.Items.Add("临时协助设备码");
            addFavoriteKind.SelectedIndex = 0;

            addFavoriteInput = Theme.InputBox("设备地址或设备码", "");
            Theme.Cue(addFavoriteInput, "输入主机 IP / Tailscale IP 或 9 位设备码");

            var saveBtn = Theme.Action("保存", Theme.ButtonStyle.Primary);
            saveBtn.Click += delegate { SaveNewFavoriteFromBar(); };
            var cancelBtn = Theme.Action("取消", Theme.ButtonStyle.Secondary);
            cancelBtn.Click += delegate { ToggleAddFavoriteBar(false); };

            Theme.Row(row, 38, Theme.WrapInput(addFavoriteKind), null, Theme.WrapInput(addFavoriteInput), null, saveBtn, null, cancelBtn);
            Theme.Row(grid, 38, row);
            card.Controls.Add(grid);
            return card;
        }

        private void ToggleAddFavoriteBar(bool? forceOpen = null)
        {
            addFavoriteOpen = forceOpen.HasValue ? forceOpen.Value : !addFavoriteOpen;
            if (addFavoriteCard != null) addFavoriteCard.Visible = addFavoriteOpen;
            if (favoritesDesk != null && addFavoriteRow >= 0)
            {
                int openH = DevicePixels(120);
                if (addFavoriteCard != null && addFavoriteCard.Controls.Count > 0)
                {
                    int inner = SumRows(addFavoriteCard.Controls[0]);
                    if (inner > 0) openH = inner + addFavoriteCard.Padding.Vertical + DevicePixels(12);
                }
                favoritesDesk.RowStyles[addFavoriteRow].Height = addFavoriteOpen ? openH : 0;
                RecalculateFavoritesDeskHeight();
            }
            if (addFavoriteOpen && addFavoriteInput != null) addFavoriteInput.Focus();
        }

        private void SaveNewFavoriteFromBar()
        {
            bool isStream = addFavoriteKind != null && addFavoriteKind.SelectedIndex == 0;
            string raw = addFavoriteInput == null ? "" : (addFavoriteInput.Text ?? "").Trim();
            string error;
            string clean = NormalizeFavoriteTarget(raw, out error);
            if (clean == null)
            {
                favoritesBanner.Set(error ?? "请输入有效的设备地址或设备码。", Theme.PillTone.Warning);
                return;
            }
            var item = new SavedDevice(isStream, clean);
            if (!favorites.Exists(f => f.SameAs(item))) favorites.Insert(0, item);
            if (addFavoriteInput != null) addFavoriteInput.Text = "";
            ToggleAddFavoriteBar(false);
            SaveFavorites();
        }

        private void RefreshSavedDevices()
        {
            RenderFavoritesList();
            RenderRecentsList();
            UpdateQuickDeviceShortcut();
        }

        private void RenderFavoritesList()
        {
            if (favoritesListHost == null) return;
            favoritesListHost.SuspendLayout();
            try
            {
                for (int i = favoritesListHost.Controls.Count - 1; i >= 0; i--) favoritesListHost.Controls[i].Dispose();
                favoritesListHost.RowStyles.Clear();
                favoritesListHost.RowCount = 0;

                float scale = CurrentDpiScale();
                if (favorites.Count == 0)
                {
                    var empty = new EmptyFavoritesCanvas();
                    Theme.Row(favoritesListHost, 180f * scale, empty);
                }
                else
                {
                    foreach (var fav in favorites)
                    {
                        var item = fav;
                        var card = BuildSavedDeviceCard(item, true);
                        if (scale != 1f) card.Scale(new SizeF(scale, scale));
                        Theme.Row(favoritesListHost, 76f * scale, card);
                        Theme.Row(favoritesListHost, 10f * scale);
                    }
                }
            }
            finally { favoritesListHost.ResumeLayout(true); }
            RecalculateFavoritesDeskHeight();
        }

        private void RenderRecentsList()
        {
            if (recentListHost == null) return;
            recentListHost.SuspendLayout();
            try
            {
                for (int i = recentListHost.Controls.Count - 1; i >= 0; i--) recentListHost.Controls[i].Dispose();
                recentListHost.RowStyles.Clear();
                recentListHost.RowCount = 0;

                float scale = CurrentDpiScale();
                var all = new List<SavedDevice>();
                foreach (string h in recent.MoonlightHosts) all.Add(new SavedDevice(true, h));
                foreach (string r in recent.RustDeskIds) all.Add(new SavedDevice(false, r));

                if (all.Count == 0)
                {
                    var card = new Theme.Card { Padding = new Padding(18, 12, 18, 12), DashedBorder = true };
                    card.Controls.Add(Theme.Text("暂无最近连接记录，完成一次远程连接后会自动记录在这里。", Theme.TextSize.Small, Theme.Muted));
                    if (scale != 1f) card.Scale(new SizeF(scale, scale));
                    Theme.Row(recentListHost, 58f * scale, card);
                }
                else
                {
                    foreach (var rec in all)
                    {
                        var card = BuildSavedDeviceCard(rec, false);
                        if (scale != 1f) card.Scale(new SizeF(scale, scale));
                        Theme.Row(recentListHost, 76f * scale, card);
                        Theme.Row(recentListHost, 10f * scale);
                    }
                }
            }
            finally { recentListHost.ResumeLayout(true); }
            RecalculateFavoritesDeskHeight();
        }

        private Control BuildSavedDeviceCard(SavedDevice device, bool isFavoriteList)
        {
            var card = new Theme.Card { Padding = new Padding(18, 12, 18, 12) };
            var row = Theme.Grid(7);
            Theme.FixedColumn(row, 42);
            Theme.FixedColumn(row, 14);
            Theme.FillColumn(row);
            Theme.FixedColumn(row, 14);
            Theme.FixedColumn(row, 86);
            Theme.FixedColumn(row, 8);
            Theme.FixedColumn(row, 88);

            var icon = new Theme.IconTile(device.Stream ? Theme.Glyph.WindowsTile : Theme.Glyph.Send,
                true, Theme.AccentLight, Theme.Accent, 8f);

            var info = new Theme.TwoLineText(
                device.Address,
                device.Stream ? "低延迟高速串流主机" : "临时协助 / 文件传输设备码",
                Theme.TextSize.Label,
                Theme.Ink,
                Theme.Muted);

            var connect = Theme.Action("连接", Theme.ButtonStyle.Primary);
            connect.Margin = new Padding(0, 8, 0, 8);
            connect.Click += async delegate { await ConnectSavedDeviceAsync(device); };

            Button second;
            if (isFavoriteList)
            {
                second = Theme.Action("移出", Theme.ButtonStyle.Secondary);
                second.Click += delegate { favorites.RemoveAll(f => f.SameAs(device)); SaveFavorites(); };
            }
            else
            {
                bool alreadyFav = favorites.Exists(f => f.SameAs(device));
                second = Theme.Action(alreadyFav ? "已收藏" : "收藏", Theme.ButtonStyle.Secondary);
                second.Enabled = !alreadyFav;
                second.Click += delegate
                {
                    if (!favorites.Exists(f => f.SameAs(device)))
                    {
                        favorites.Insert(0, device);
                        SaveFavorites();
                    }
                };
            }
            second.Margin = new Padding(0, 8, 0, 8);

            Theme.Row(row, 52, icon, null, info, null, connect, null, second);
            card.Controls.Add(row);
            return card;
        }

        private void RecalculateFavoritesDeskHeight()
        {
            if (favoritesDesk == null) return;
            if (favoritesListRow >= 0 && favoritesListHost != null)
                favoritesDesk.RowStyles[favoritesListRow].Height = Math.Max(DevicePixels(76), SumRows(favoritesListHost));
            if (recentListRow >= 0 && recentListHost != null)
                favoritesDesk.RowStyles[recentListRow].Height = Math.Max(DevicePixels(58), SumRows(recentListHost));
            favoritesDesk.Height = SumRows(favoritesDesk);
            favoritesDesk.PerformLayout();
        }

        /// <summary>「暂无收藏」轻蓝简约空态插画。</summary>
        private sealed class EmptyFavoritesCanvas : Control
        {
            private static readonly Font CachedCaptionFont = new Font("Microsoft YaHei UI", 9.5f);

            internal EmptyFavoritesCanvas()
            {
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                BackColor = Theme.Workspace;
                DoubleBuffered = true;
                ResizeRedraw = true;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(Theme.Workspace);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                float scale = g.DpiX / 96f;
                float cx = Width / 2f;
                float cy = Height / 2f - 14f * scale;

                float bw = 64f * scale;
                float bh = 46f * scale;
                var box = new RectangleF(cx - bw / 2f, cy - bh / 2f + 8f * scale, bw, bh);

                // Open box back flap
                PointF[] backFlap = new[]
                {
                    new PointF(box.Left + 6 * scale, box.Top),
                    new PointF(box.Left + 16 * scale, box.Top - 14 * scale),
                    new PointF(box.Right - 4 * scale, box.Top - 16 * scale),
                    new PointF(box.Right - 10 * scale, box.Top)
                };
                using (var b = new SolidBrush(Color.FromArgb(168, 212, 250))) g.FillPolygon(b, backFlap);

                // Box front body
                Theme.Surface(g, box, 5f * scale, Color.FromArgb(196, 228, 255), Color.Transparent);

                // Top lid shading
                var lid = new RectangleF(box.X, box.Y, box.Width, 8f * scale);
                using (var b = new SolidBrush(Color.FromArgb(158, 206, 248))) g.FillRectangle(b, lid);

                // White star centered on box
                PointF[] star = new PointF[10];
                float sx = cx;
                float sy = box.Y + box.Height * 0.56f;
                for (int i = 0; i < 10; i++)
                {
                    double a = -Math.PI / 2 + i * Math.PI / 5;
                    float r = (i % 2 == 0) ? 11f * scale : 5f * scale;
                    star[i] = new PointF(sx + (float)(r * Math.Cos(a)), sy + (float)(r * Math.Sin(a)));
                }
                using (var sb = new SolidBrush(Theme.Paper)) g.FillPolygon(sb, star);

                // Caption below
                TextRenderer.DrawText(g, "暂无收藏", CachedCaptionFont,
                    new Rectangle(0, (int)(box.Bottom + 14f * scale), Width, (int)(26f * scale)),
                    Theme.BodyInk, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        private static Theme.Glyph PeerOsGlyph(TsPeer peer)
        {
            string os = (peer != null && peer.Os != null ? peer.Os : "").Trim().ToLowerInvariant();
            if (os.Length == 0 && peer != null && !string.IsNullOrEmpty(peer.LinkText))
            {
                string lt = peer.LinkText.ToLowerInvariant();
                if (lt.IndexOf("[android]", StringComparison.Ordinal) >= 0 || lt.IndexOf("[ios]", StringComparison.Ordinal) >= 0)
                    return Theme.Glyph.Smartphone;
                if (lt.IndexOf("[macos]", StringComparison.Ordinal) >= 0 || lt.IndexOf("[darwin]", StringComparison.Ordinal) >= 0)
                    return Theme.Glyph.Apple;
                if (lt.IndexOf("[linux]", StringComparison.Ordinal) >= 0)
                    return Theme.Glyph.Linux;
            }
            if (os == "android" || os == "ios") return Theme.Glyph.Smartphone;
            if (os == "macos" || os == "darwin") return Theme.Glyph.Apple;
            if (os == "linux" || os == "freebsd" || os == "openbsd") return Theme.Glyph.Linux;
            return Theme.Glyph.WindowsTile;
        }

        private static string PeerName(TsPeer peer)
        {
            if (!string.IsNullOrWhiteSpace(peer.HostName)) return peer.HostName;
            if (!string.IsNullOrWhiteSpace(peer.DnsName)) return peer.DnsName;
            return peer.Ip;
        }

        private async Task ConnectSavedDeviceAsync(SavedDevice selected)
        {
            if (selected == null) return;
            if (!selected.Stream)
            {
                ShowPage(AssistPage);
                SelectAssistMode(1);
                remoteId.Text = selected.Address;
                remoteId.Focus();
                SetStatus("已填入临时协助设备码，点击「连接」或「传输文件」即可开始。", Theme.PillTone.Info);
                return;
            }
            await ConnectToDeviceAsync(selected.Address, null);
        }

        private static string NormalizeFavoriteTarget(string raw, out string error)
        {
            string code = BoBoIdentityStore.NormalizeDeviceCode(raw);
            if (code.Length == 0)
            {
                string cleanHost;
                int parsedPort;
                if (!Engines.TryNormalizeHostAndPort(raw, BoBoProtocol.DefaultTcpPort, out cleanHost, out parsedPort, out error))
                    return null;
                return Engines.FormatHostPort(cleanHost, parsedPort);
            }
            error = null;
            return code;
        }

        private static string FavoritesPath { get { return Path.Combine(RecentStore.DirPath, "favorites.txt"); } }

        private void LoadFavorites()
        {
            if (!File.Exists(FavoritesPath)) return;
            try
            {
                foreach (string line in File.ReadLines(FavoritesPath))
                {
                    if (line.Length < 3 || line[1] != '\t' || (line[0] != 'S' && line[0] != 'R')) continue;
                    bool stream = line[0] == 'S';
                    string raw = line.Substring(2);
                    string error;
                    string address = NormalizeFavoriteTarget(raw, out error);
                    if (address == null && !stream) address = Engines.NormalizeRustDeskId(raw, out error);
                    if (address == null) continue;
                    var item = new SavedDevice(stream, address);
                    if (!favorites.Exists(value => value.SameAs(item))) favorites.Add(item);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void SaveFavorites()
        {
            RefreshSavedDevices();
            try
            {
                Directory.CreateDirectory(RecentStore.DirPath);
                File.WriteAllLines(FavoritesPath, favorites.ConvertAll(item => (item.Stream ? "S\t" : "R\t") + item.Address));
                deviceBanner.Set("收藏列表已保存到本机。", Theme.PillTone.Success);
                favoritesBanner.Set("收藏列表已保存到本机。", Theme.PillTone.Success);
            }
            catch (IOException) { FavoriteError(); }
            catch (UnauthorizedAccessException) { FavoriteError(); }
        }

        private void FavoriteError()
        {
            deviceBanner.Set("无法保存收藏，本次改动仅在窗口打开期间生效。", Theme.PillTone.Warning);
            favoritesBanner.Set("无法保存收藏，本次改动仅在窗口打开期间生效。", Theme.PillTone.Warning);
        }

        private sealed class SavedDevice
        {
            internal readonly bool Stream;
            internal readonly string Address;
            internal SavedDevice(bool stream, string address) { Stream = stream; Address = address; }
            internal bool SameAs(SavedDevice other)
            {
                return Stream == other.Stream && string.Equals(Address, other.Address, StringComparison.OrdinalIgnoreCase);
            }
            public override string ToString() { return (Stream ? "高速串流 · " : "临时协助 · ") + Address; }
        }
    }
}
