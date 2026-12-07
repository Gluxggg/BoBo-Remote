using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;
using Theme = DualRemote.RemoteTheme;

namespace DualRemote
{
    internal sealed partial class MainForm
    {
        private const int AllDevicesPage = 0;
        private const int DeviceDetailPage = 1;
        private const int AssistPage = 2;
        private const int FavoritesPage = 3;
        private const int PrivacyPage = 4;
        private const int SettingsPage = 5;

        private const int TopBarLogicalHeight = 54;

        private readonly Control[] pages = new Control[6];
        private readonly Theme.StatusBanner settingsBanner = new Theme.StatusBanner("设置变更会自动保存到本机。");
        private readonly Theme.Badge diagStatusBadge = new Theme.Badge("检测本机宿主中…", Theme.PillTone.Neutral);
        private readonly Label diagVersionLabel = Theme.Text("正在检查本机 BoBo V6 状态…", Theme.TextSize.LabelBold, Theme.Ink);
        private readonly Label diagDetailsLabel = Theme.Text("", Theme.TextSize.Small, Theme.BodyInk);

        private TableLayoutPanel topBarGrid;
        private BorderFramePanel borderFrame;
        private Theme.WorkspaceFrame workspaceFrame;
        private Theme.StudioTopNav studioTopNav;
        private TopHostStatusPill topHostPill;
        private Button topUpdatePillBtn;
        private int topUpdateCol = -1;
        private int topUpdateGapCol = -1;
        private Button topDisconnectBtn;
        private int topDisconnectCol = -1;
        private int topDisconnectGapCol = -1;
        private ComboBox settingsUiModeCombo;
        private Button topPrivacyBtn;
        private Button topMenuBtn;
        private Button maxRestoreBtn;
        private Control perfDiagCard;
        private Theme.TwoLineText settingsCrossNetText;
        private Button settingsCrossNetBtn;
        private OnboardingOverlayForm activeOnboardingTour;
        private bool forceOnboardingOnLaunch;
        private bool onboardingScheduled;
        private bool isHeadlessSelfTest;
        private Theme.UiDesignMode uiDesignMode = Theme.UiDesignMode.CodexInset;
        private bool suppressUiModeSync;
        private bool suppressHostPermSync;
        private CheckBox settingsIncomingSwitch;
        private CheckBox settingsFileReadSwitch;
        private CheckBox settingsFileWriteSwitch;
        private CheckBox settingsFullDriveSwitch;

        // Settings Two-Pane Master-Detail state
        private Panel settingsRootPane;
        private Panel settingsNavPane;
        private readonly Button[] settingsCategoryButtons = new Button[4];
        private Label settingsCategoryHeading;
        private Label settingsCategorySubtitle;
        private Theme.SlimScrollViewport settingsViewport;
        private TableLayoutPanel settingsDesk;
        private Panel settingsTabHost;
        private int settingsTabRow = -1;
        private Control[] settingsTabPanels;
        private int activeSettingsTab = 0;

        // Auto-Update Center UI & state
        private Theme.Card updateCenterCard;
        private TableLayoutPanel updateCenterLayout;
        private TableLayoutPanel updateTopRowGrid;
        private Theme.IconTile updateCenterIcon;
        private Label updateCenterTitleLabel;
        private Theme.Badge updateCenterBadge;
        private Label updateCenterDetailLabel;
        private Theme.UpdateProgressBar updateProgressBar;
        private int updateProgressRowIndex = -1;
        private int updateSecondaryCol = -1;
        private int updateSecondaryGapCol = -1;
        private Button updateActionButton;
        private Button updateSecondaryButton;
        private ComboBox autoUpdateModeCombo;
        private Theme.TwoLineText autoUpdatePolicyText;
        private Label updateMetaFooterLabel;
        private bool suppressAutoUpdateModeSync;
        private AutoUpdateStage updateStage = AutoUpdateStage.Idle;
        private string stagedUpdatePath = "";
        private DateTime lastUpdateCheckUtc = DateTime.MinValue;
        private Timer periodicUpdateTimer;
        private Timer autoApplyIdleTimer;
        private int autoApplyIdleTicks;

        // Persisted preferences
        private int defaultQuality = AutoQualityProfile;
        private bool fillLastTarget = true;
        private bool showStreamStats = false;
        private bool playAudioOnHost = false;
        private bool windowedStream = false;
        private bool preferHevc = true;
        private bool preferCompressedAudio = true;
        private bool useAbsoluteMouse = true;
        private bool minimizeToTray = false;
        private bool allowBackgroundIncoming = false;
        private bool keepThisComputerAwake = false;
        private bool autoCheckUpdates = true;
        private AutoUpdateMode autoUpdateMode = AutoUpdateMode.AutoDownload;
        private bool autoRemotePrivacyOnConnect = false;
        private ControlResolutionMode defaultResolutionMode = ControlResolutionMode.FollowHost;
        private ComboBox defaultResolutionModeCombo;
        private bool syncingResolutionModePref;
        private bool lockHostOnDisconnect = false;
        private bool hideFloatBallInFullscreen = false;
        private bool showFloatBallInWindowed = false;
        private bool sendSystemShortcuts = true;
        private int customBitrateKbps = 50000;
        private int miniWindowOpacity = 100;
        private int streamSharpnessPreset = -1;
        private bool autoClipboardSync = true;
        private int streamVolumePercent = 100;

        internal bool UsesTopSegmentedNavForTest { get { return studioTopNav != null && studioTopNav.Parent != null && studioTopNav.ItemCount == 3; } }
        internal bool HasAutoUpdateCenterForTest { get { return updateCenterCard != null && autoUpdateModeCombo != null && updateProgressBar != null; } }
        internal AutoUpdateMode CurrentAutoUpdateModeForTest { get { return autoUpdateMode; } }

        private Control BuildChrome()
        {
            var outer = new BorderFramePanel();
            borderFrame = outer;
            var frame = new CaptionPassThroughGrid { ColumnCount = 1, RowCount = 0, Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = Padding.Empty };
            Theme.FillColumn(frame);
            frame.BackColor = Theme.ChromeBg;

            Theme.Row(frame, TopBarLogicalHeight, BuildTopBar());

            var workspace = new Theme.WorkspaceFrame();
            workspaceFrame = workspace;
            pages[AllDevicesPage] = BuildDevicesPage();
            pages[DeviceDetailPage] = BuildDeviceDetailPage();
            pages[AssistPage] = BuildWorkspace();
            pages[FavoritesPage] = null;
            pages[PrivacyPage] = null;
            pages[SettingsPage] = BuildSettingsPage();
            for (int i = 0; i < pages.Length; i++)
            {
                if (pages[i] == null) continue;
                pages[i].Visible = false;
                workspace.Controls.Add(pages[i]);
            }
            ShowPage(AllDevicesPage);

            Theme.FillRow(frame, workspace);
            outer.Controls.Add(frame);
            return outer;
        }

        private sealed class BorderFramePanel : Panel
        {
            private int cachedTopBarBottom;

            internal void InvalidateCachedTopBarBottom() { cachedTopBarBottom = 0; }

            internal BorderFramePanel()
            {
                Dock = DockStyle.Fill;
                Padding = new Padding(1);
                BackColor = Theme.WindowBorder;
                DoubleBuffered = true;
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                using (var b = new SolidBrush(BackColor))
                    e.Graphics.FillRectangle(b, ClientRectangle);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WmNcHitTest)
                {
                    if (cachedTopBarBottom <= 0)
                    {
                        var mf = FindForm() as MainForm;
                        float s = mf != null ? mf.CurrentDpiScale() : Theme.GetDpiScale(this);
                        cachedTopBarBottom = (int)Math.Round((TopBarLogicalHeight + 1f) * s);
                    }
                    Point pt = PointToClient(UnpackPointLParam(m.LParam));
                    if (pt.Y <= cachedTopBarBottom)
                    {
                        m.Result = new IntPtr(HtTransparent);
                        return;
                    }
                }
                base.WndProc(ref m);
            }
        }

        private sealed class CaptionPassThroughPanel : Panel
        {
            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WmNcHitTest)
                {
                    m.Result = new IntPtr(HtTransparent);
                    return;
                }
                base.WndProc(ref m);
            }
        }

        private sealed class CaptionPassThroughGrid : Theme.GridPanel
        {
            private int cachedTopBarBottom;

            internal void InvalidateCachedTopBarBottom() { cachedTopBarBottom = 0; }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WmNcHitTest)
                {
                    if (cachedTopBarBottom <= 0)
                    {
                        var mf = FindForm() as MainForm;
                        float s = mf != null ? mf.CurrentDpiScale() : Theme.GetDpiScale(this);
                        cachedTopBarBottom = (int)Math.Round((TopBarLogicalHeight + 1f) * s);
                    }
                    Point pt = PointToClient(UnpackPointLParam(m.LParam));
                    if (pt.Y <= cachedTopBarBottom)
                    {
                        m.Result = new IntPtr(HtTransparent);
                        return;
                    }
                }
                base.WndProc(ref m);
            }
        }

        private Control BuildTopBar()
        {
            var bar = new CaptionPassThroughGrid { ColumnCount = 15, RowCount = 0, Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = Padding.Empty };
            topBarGrid = bar;
            Theme.FixedColumn(bar, 212);           // 0: Brand + Version pill
            Theme.FillColumn(bar);                 // 1: Centered StudioTopNav (passes drag on empty margins)
            topUpdateCol = bar.ColumnStyles.Count;
            Theme.FixedColumn(bar, 0);             // 2: Conditional Update Ready Pill
            topUpdateGapCol = bar.ColumnStyles.Count;
            Theme.FixedColumn(bar, 0);             // 3: Gap
            topDisconnectCol = bar.ColumnStyles.Count;
            Theme.FixedColumn(bar, 0);             // 4: Conditional Exit Control Pill
            topDisconnectGapCol = bar.ColumnStyles.Count;
            Theme.FixedColumn(bar, 0);             // 5: Gap
            Theme.FixedColumn(bar, 146);           // 6: Compact Live Host Identity Pill (copy code / popover)
            Theme.FixedColumn(bar, 8);             // 7: Gap
            Theme.FixedColumn(bar, 34);            // 8: Privacy Shield Quick Toggle
            Theme.FixedColumn(bar, 6);             // 9: Gap
            Theme.FixedColumn(bar, 34);            // 10: More Menu (...)
            Theme.FixedColumn(bar, 13);            // 11: Hairline divider
            Theme.FixedColumn(bar, 38);            // 12: Minimize
            Theme.FixedColumn(bar, 38);            // 13: Maximize/Restore
            Theme.FixedColumn(bar, 40);            // 14: Close
            bar.BackColor = Theme.ChromeBg;

            var brand = new BrandHeaderControl();

            studioTopNav = new Theme.StudioTopNav(
                new Theme.TabEntry("工作台", Theme.Glyph.BentoGrid),
                new Theme.TabEntry("互助连控", Theme.Glyph.Link),
                new Theme.TabEntry("偏好设置", Theme.Glyph.Sliders));
            studioTopNav.SelectedIndexChanged += delegate
            {
                int idx = studioTopNav.SelectedIndex;
                if (idx == 0) ShowPage(AllDevicesPage);
                else if (idx == 1) ShowPage(AssistPage);
                else if (idx == 2) ShowPage(SettingsPage);
            };

            topUpdatePillBtn = Theme.Action("重启升级", Theme.ButtonStyle.AccentSoft, Theme.Glyph.CloudDownload);
            topUpdatePillBtn.AccessibleName = "应用已就绪的新版本更新";
            topUpdatePillBtn.Margin = new Padding(0, 10, 0, 10);
            topUpdatePillBtn.Visible = false;
            topUpdatePillBtn.Click += async delegate { await HandleTopUpdatePillClickAsync(); };

            topDisconnectBtn = Theme.Action("退出控制", Theme.ButtonStyle.DangerPill, Theme.Glyph.Close);
            topDisconnectBtn.AccessibleName = "退出当前远控控制";
            topDisconnectBtn.Margin = new Padding(0, 10, 0, 10);
            topDisconnectBtn.Visible = false;
            topDisconnectBtn.Click += delegate { DisconnectAllRemoteSessionsFromUi(); };

            topHostPill = new TopHostStatusPill();
            topHostPill.Margin = new Padding(0, 10, 0, 10);
            topHostPill.CopyClicked += delegate
            {
                topHostPill.TriggerCopiedFeedback();
                CopyHostAddress("本机 BoBo 设备码", BoBoIdentityStore.Default.FormattedDeviceCode);
            };
            topHostPill.DetailsClicked += delegate { ShowHostStatusPopover(); };

            topPrivacyBtn = Theme.Action("", Theme.ButtonStyle.IconGhost, Theme.Glyph.Privacy);
            topPrivacyBtn.AccessibleName = "防窥壁纸快捷开关";
            topPrivacyBtn.Margin = new Padding(0, 10, 0, 10);
            BindPrivacyToggleButton(topPrivacyBtn);

            topMenuBtn = Theme.Action("", Theme.ButtonStyle.IconGhost, Theme.Glyph.MoreDots);
            topMenuBtn.AccessibleName = "更多功能菜单";
            topMenuBtn.Margin = new Padding(0, 10, 0, 10);
            topMenuBtn.Click += delegate { ShowTopMenuPopover(); };

            var sepWrap = new CaptionPassThroughPanel { Dock = DockStyle.Fill, BackColor = Theme.ChromeBg, Padding = new Padding(7, 17, 7, 17), Margin = Padding.Empty };
            sepWrap.Controls.Add(new CaptionPassThroughPanel { Dock = DockStyle.Fill, BackColor = Theme.StrokeStrong });

            var minBtn = Theme.Action("", Theme.ButtonStyle.Caption, Theme.Glyph.Minus);
            minBtn.AccessibleName = "最小化";
            minBtn.Click += delegate { WindowState = FormWindowState.Minimized; };

            maxRestoreBtn = Theme.Action("", Theme.ButtonStyle.Caption, Theme.Glyph.Maximize);
            maxRestoreBtn.AccessibleName = "最大化";
            maxRestoreBtn.Click += delegate { ToggleWindowMaximize(); };

            var closeBtn = Theme.Action("", Theme.ButtonStyle.Close, Theme.Glyph.Close);
            closeBtn.AccessibleName = "关闭";
            closeBtn.Click += delegate { Close(); };

            Theme.Row(bar, TopBarLogicalHeight,
                brand, studioTopNav,
                topUpdatePillBtn, null,
                topDisconnectBtn, null,
                topHostPill, null,
                topPrivacyBtn, null,
                topMenuBtn, sepWrap,
                minBtn, maxRestoreBtn, closeBtn);
            return bar;
        }

        private sealed class BrandHeaderControl : Control
        {
            private static readonly Font CachedTitleFont = new Font("Microsoft YaHei UI", 10.75f, FontStyle.Bold);

            internal BrandHeaderControl()
            {
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                BackColor = Theme.ChromeBg;
                DoubleBuffered = true;
                ResizeRedraw = true;
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WmNcHitTest)
                {
                    m.Result = new IntPtr(HtTransparent);
                    return;
                }
                base.WndProc(ref m);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(Theme.ChromeBg);
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                float scale = g.DpiX / 96f;
                float catW = (float)Math.Round(29f * scale);
                float catH = (float)Math.Round(26f * scale);
                float left = (float)Math.Round(16f * scale);
                float top = (float)Math.Round((Height - catH) / 2f);
                var catRect = new RectangleF(left, top, catW, catH);
                Theme.DrawBrandCatCutout(g, catRect, false, true);

                int textLeft = (int)Math.Round(left + catW + 8f * scale);
                var titleTextRect = new Rectangle(textLeft, 0, Math.Max(10, Width - textLeft - 4), Height);
                TextRenderer.DrawText(g, "BoBo远程", CachedTitleFont, titleTextRect, Theme.Ink, Theme.ChromeBg,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

                Size titleSz = TextRenderer.MeasureText(g, "BoBo远程", CachedTitleFont, new Size(int.MaxValue, Height),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                string ver = "v" + AppUpdater.CurrentVersion;
                Font verFont = Theme.GetFont(Theme.TextSize.Code);
                Size verSz = TextRenderer.MeasureText(g, ver, verFont, new Size(int.MaxValue, Height),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                int pillW = verSz.Width + (int)Math.Round(10 * scale);
                int pillH = Math.Max((int)Math.Round(18 * scale), verSz.Height + (int)Math.Round(2 * scale));
                int pillX = textLeft + titleSz.Width + (int)Math.Round(6 * scale);
                if (pillX + pillW + 2 < Width)
                {
                    var pillBox = new RectangleF(pillX, (Height - pillH) * 0.5f, pillW, pillH);
                    Theme.Surface(g, pillBox, 5f * scale, Theme.SurfaceSubtle, Theme.Stroke, 1f);
                    TextRenderer.DrawText(g, ver, verFont, Rectangle.Round(pillBox), Theme.Muted, Theme.SurfaceSubtle,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }
            }
        }

        /// <summary>顶栏本机身份胶囊（左侧绿点 + 9位设备码点击即复制，右侧下拉箭头展开本机地址与状态浮层）。</summary>
        private sealed class TopHostStatusPill : Control
        {
            private readonly UiTransition hoverTransition;
            private readonly UiTransition copiedTransition;
            private readonly Timer breathTimer;
            private readonly Timer copiedResetTimer;
            private readonly ToolTip tip;
            private bool hovered;
            private bool overChevron;
            private bool copiedActive;
            private float breathPhaseSec;
            private string codeText = BoBoIdentityStore.Default.FormattedDeviceCode;
            private bool hostReady = true;
            private string statusHint = "被控就绪";
            private Rectangle chevronRect = Rectangle.Empty;

            internal event EventHandler CopyClicked;
            internal event EventHandler DetailsClicked;

            internal TopHostStatusPill()
            {
                hoverTransition = new UiTransition(this);
                copiedTransition = new UiTransition(this);
                breathTimer = new Timer { Interval = 50 };
                breathTimer.Tick += delegate
                {
                    if (IsDisposed || !Visible || !hostReady || !UiTransition.AreAnimationsEnabled())
                    {
                        breathTimer.Stop();
                        return;
                    }
                    Form host = FindForm();
                    if (host != null && (host.WindowState == FormWindowState.Minimized || !host.Visible)) return;
                    if (Theme.AnyViewportScrolling) return;
                    breathPhaseSec += 0.05f;
                    if (breathPhaseSec >= 4.2f) breathPhaseSec -= 4.2f;
                    Invalidate();
                };
                copiedResetTimer = new Timer { Interval = 1400 };
                copiedResetTimer.Tick += delegate
                {
                    copiedResetTimer.Stop();
                    if (copiedActive)
                    {
                        copiedActive = false;
                        copiedTransition.SnapTo(0f);
                        Invalidate();
                    }
                };
                tip = new ToolTip();
                Dock = DockStyle.Fill;
                Cursor = Cursors.Hand;
                DoubleBuffered = true;
                ResizeRedraw = true;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
                AccessibleName = "本机设备码与被控状态";
                SyncTooltip();
            }

            internal void UpdateState(string code, bool ready, string hint)
            {
                codeText = code ?? "";
                hostReady = ready;
                statusHint = hint ?? "";
                SyncTooltip();
                SyncBreathTimer();
                Invalidate();
            }

            internal void TriggerCopiedFeedback()
            {
                if (IsDisposed || Disposing) return;
                copiedActive = true;
                copiedTransition.RestartFrom(0f, 1f, 340, UiEase.UiMomentsSpring);
                copiedResetTimer.Stop();
                if (Visible && IsHandleCreated) copiedResetTimer.Start();
                Invalidate();
            }

            private void SyncTooltip()
            {
                try
                {
                    tip.SetToolTip(this, "本机 " + Environment.MachineName + " · " + statusHint + "（点击复制设备码，点右侧箭头查看全部地址）");
                }
                catch { }
            }

            private void SyncBreathTimer()
            {
                if (IsDisposed) return;
                bool shouldRun = Visible && IsHandleCreated && hostReady && UiTransition.AreAnimationsEnabled();
                if (shouldRun && !breathTimer.Enabled) breathTimer.Start();
                else if (!shouldRun && breathTimer.Enabled) breathTimer.Stop();
            }

            protected override void OnVisibleChanged(EventArgs e)
            {
                base.OnVisibleChanged(e);
                if (!Visible) { breathTimer.Stop(); copiedResetTimer.Stop(); copiedActive = false; }
                else SyncBreathTimer();
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                SyncBreathTimer();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    try { breathTimer.Stop(); breathTimer.Dispose(); } catch { }
                    try { copiedResetTimer.Stop(); copiedResetTimer.Dispose(); } catch { }
                    try { tip.Dispose(); } catch { }
                }
                base.Dispose(disposing);
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                hovered = true;
                hoverTransition.AnimateTo(1f, 120, UiEase.EaseOutExpo);
                Invalidate();
                base.OnMouseEnter(e);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                bool chev = !chevronRect.IsEmpty && chevronRect.Contains(e.Location);
                if (chev != overChevron)
                {
                    overChevron = chev;
                    Invalidate();
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                hovered = false;
                overChevron = false;
                hoverTransition.AnimateTo(0f, 140, UiEase.EaseOutExpo);
                Invalidate();
                base.OnMouseLeave(e);
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                base.OnMouseClick(e);
                if (e.Button == MouseButtons.Right || (e.Button == MouseButtons.Left && !chevronRect.IsEmpty && chevronRect.Contains(e.Location)))
                {
                    if (DetailsClicked != null) DetailsClicked(this, EventArgs.Empty);
                    return;
                }
                if (e.Button == MouseButtons.Left && CopyClicked != null)
                    CopyClicked(this, EventArgs.Empty);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(Theme.ChromeBg);
                if (Width < 24 || Height < 16) return;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                float scale = Math.Max(1f, g.DpiX / 96f);
                float hT = hovered || hoverTransition.IsRunning ? hoverTransition.Value : 0f;
                float cT = copiedActive ? Math.Max(0f, Math.Min(1f, copiedTransition.Value)) : 0f;

                var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
                float rad = rect.Height * 0.5f;
                Color bg = copiedActive ? Theme.SuccessLight : Theme.Mix(Theme.Paper, Theme.SurfaceSubtle, 0.25f * (1f - hT));
                Color bd = copiedActive ? Theme.SuccessBorder : Theme.Mix(Theme.Stroke, Theme.StrokeStrong, hT);
                Theme.Surface(g, rect, rad, bg, bd, 1f);

                int chevW = (int)Math.Round(24f * scale);
                chevronRect = new Rectangle(Width - chevW, 0, chevW, Height);
                if (overChevron && !copiedActive)
                {
                    var chevBg = new RectangleF(chevronRect.X + 1f, 2f, chevronRect.Width - 3f, Height - 4f);
                    Theme.Surface(g, chevBg, chevBg.Height * 0.5f, Theme.SurfaceSubtle, Color.Transparent, 0f);
                }

                // Subtle divider before chevron
                using (var divPen = new Pen(copiedActive ? Theme.SuccessBorder : Theme.Divider, 1f))
                    g.DrawLine(divPen, chevronRect.X, (int)Math.Round(7f * scale), chevronRect.X, Height - (int)Math.Round(7f * scale));

                float orbR = Math.Max(3.0f, 3.1f * scale);
                float orbCx = 13f * scale;
                float orbCy = Height * 0.5f;
                Theme.DrawBreathOrb(g, new PointF(orbCx, orbCy), orbR, hostReady ? Theme.SuccessDot : Theme.WarningDot, breathPhaseSec, hostReady);

                int textLeft = (int)Math.Round(orbCx + orbR + 7f * scale);
                int textRight = chevronRect.X - (int)Math.Round(4f * scale);
                if (copiedActive)
                {
                    float chkDim = 12f * scale;
                    Theme.DrawAnimatedCheck(g, new RectangleF(textLeft, (Height - chkDim) * 0.5f, chkDim, chkDim), Theme.Success, cT, scale);
                    var tr = new Rectangle(textLeft + (int)Math.Round(chkDim + 4f * scale), 0, Math.Max(10, textRight - textLeft - (int)Math.Round(chkDim + 4f * scale)), Height);
                    TextRenderer.DrawText(g, "已复制", Theme.GetFont(Theme.TextSize.LabelBold), tr, Theme.Success, Color.Transparent,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }
                else
                {
                    var tr = new Rectangle(textLeft, 0, Math.Max(10, textRight - textLeft), Height);
                    TextRenderer.DrawText(g, codeText, Theme.GetFont(Theme.TextSize.CodeBold), tr, Theme.Ink, Color.Transparent,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }

                float icoSz = 11.5f * scale;
                Theme.DrawGlyph(g, Theme.Glyph.ChevronDown,
                    new RectangleF(chevronRect.X + (chevronRect.Width - icoSz) * 0.5f, (Height - icoSz) * 0.5f, icoSz, icoSz),
                    overChevron ? Theme.Ink : Theme.BodyInk);
            }
        }

        private void SyncNavigationSectionVisibility()
        {
            NotifyOnboardingLayoutChanged();
        }

        private void SyncCodexInspectorVisibility()
        {
            // Replaced legacy 3-pane right inspector with single-source TopHostStatusPill & full-width workspace.
        }

        internal void OpenPrivacySettings()
        {
            ShowPage(SettingsPage);
            SelectSettingsTab(1);
            ResetPageScroll(SettingsPage);
        }

        private void ShowPage(int selected)
        {
            if (selected == PrivacyPage)
            {
                OpenPrivacySettings();
                return;
            }
            if (selected == FavoritesPage)
            {
                ShowPage(AllDevicesPage);
                SelectWorkspaceFilter(WorkspaceFilterFavorites);
                return;
            }
            if (selected < 0 || selected >= pages.Length) return;
            bool switched = pages[selected] != null && !pages[selected].Visible;
            for (int i = 0; i < pages.Length; i++)
            {
                bool active = i == selected;
                if (pages[i] != null) pages[i].Visible = active;
            }
            if (studioTopNav != null)
            {
                int navIdx = (selected == AllDevicesPage || selected == DeviceDetailPage) ? 0
                    : (selected == AssistPage ? 1 : (selected == SettingsPage ? 2 : 0));
                studioTopNav.SelectItem(navIdx, true);
            }
            if (pages[selected] != null)
            {
                pages[selected].BringToFront();
                var vp = pages[selected] as Theme.SlimScrollViewport;
                if (vp != null)
                {
                    vp.RefreshLayout();
                    if (switched) vp.AnimateEntrance();
                }
                else if (selected == SettingsPage && settingsViewport != null)
                {
                    RecalculateSettingsDeskHeight();
                    if (switched) settingsViewport.AnimateEntrance();
                }
            }
            if (selected == AssistPage)
            {
                if (streamHost != null && streamHost.IsHandleCreated && !streamHost.Focused) streamHost.SelectionLength = 0;
                if (remoteId != null && remoteId.IsHandleCreated && !remoteId.Focused) remoteId.SelectionLength = 0;
                RefreshAssistRecentChips();
            }
            else if (selected == AllDevicesPage)
            {
                UpdateQuickDeviceShortcut();
            }
        }

        private Theme.SlimScrollViewport CreatePage(int initialHeight, out TableLayoutPanel desk, int maxContentLogicalWidth = 1240)
        {
            var viewport = new Theme.SlimScrollViewport { SuspendResponsiveLayout = !initialScaleApplied };
            var pageDesk = Theme.Grid(1);
            Theme.FillColumn(pageDesk);
            pageDesk.Dock = DockStyle.None;
            pageDesk.Height = initialHeight;
            pageDesk.Padding = new Padding(28, 24, 28, 28);
            pageDesk.BackColor = Theme.Workspace;
            viewport.ContentWidthChanged += delegate(int contentW)
            {
                if (!initialScaleApplied) return;
                float scale = CurrentDpiScale();
                float logicalW = contentW / Math.Max(1f, scale);
                int basePad = logicalW < 760f ? 18 : (logicalW < 1180f ? 28 : 34);
                int centeredPad = (maxContentLogicalWidth > 0 && logicalW > maxContentLogicalWidth + basePad * 2)
                    ? (int)Math.Round((logicalW - maxContentLogicalWidth) * 0.5f)
                    : basePad;
                int hPadLogical = Math.Max(basePad, centeredPad);
                int hPad = (int)Math.Round(hPadLogical * scale);
                int topPad = (int)Math.Round(24 * scale);
                int botPad = (int)Math.Round(28 * scale);
                Padding next = new Padding(hPad, topPad, hPad, botPad);
                if (pageDesk.Padding != next)
                    pageDesk.Padding = next;
            };
            viewport.Controls.Add(pageDesk);
            desk = pageDesk;
            return viewport;
        }

        private static void AddPageHeader(TableLayoutPanel grid, string title, string subtitle, Control trailing = null, int actionWidth = 122)
        {
            bool hasSub = !string.IsNullOrEmpty(subtitle);
            int headerH = hasSub ? 58 : 40;
            var titles = Theme.Grid(1);
            Theme.FillColumn(titles);
            Theme.Row(titles, 36, Theme.Text(title, Theme.TextSize.Title, Theme.Ink));
            if (hasSub) Theme.Row(titles, 22, Theme.Text(subtitle, Theme.TextSize.Small, Theme.Muted));

            if (trailing == null)
            {
                Theme.Row(grid, headerH, titles);
                return;
            }
            var heading = Theme.Grid(3);
            Theme.FillColumn(heading);
            Theme.FixedColumn(heading, 12);
            Theme.FixedColumn(heading, actionWidth);
            int vPad = hasSub ? 11 : 3;
            trailing.Margin = new Padding(0, vPad, 0, vPad);
            Theme.Row(heading, headerH, titles, null, trailing);
            Theme.Row(grid, headerH, heading);
        }

        // ==================== TWO-PANE MASTER-DETAIL SETTINGS & AUTO-UPDATE CENTER ====================

        private static readonly string[] SettingsCategoryTitles =
        {
            "常规与更新",
            "防窥与显示",
            "画质与操控",
            "安全与跨网"
        };

        private static readonly string[] SettingsCategorySubtitles =
        {
            "自动更新策略、启动行为与桌面视觉风格",
            "物理屏防窥壁纸、快捷键保护与断开后安全动作",
            "硬件编码、超级屏分辨率适配、鼠键与热键同步",
            "本机被控诊断、Tailscale 跨网通道、权限矩阵与系统穿透服务"
        };

        private Control BuildSettingsPage()
        {
            var root = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = Padding.Empty, BackColor = Theme.Workspace };
            settingsRootPane = root;

            var split = Theme.Grid(3);
            split.BackColor = Theme.Workspace;
            Theme.FixedColumn(split, 204);
            Theme.FixedColumn(split, 1);
            Theme.FillColumn(split);
            Theme.FillRow(split);

            // Left clean category rail (inside Settings page, not app-wide UU tree)
            var navHost = new Panel
            {
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
                Padding = new Padding(16, 24, 14, 18),
                BackColor = Theme.Workspace
            };
            settingsNavPane = navHost;
            var navGrid = Theme.Grid(1);
            navGrid.BackColor = Theme.Workspace;
            Theme.FillColumn(navGrid);

            var navHeader = Theme.Text("偏好设置", Theme.TextSize.Section, Theme.Ink);
            navHeader.Padding = new Padding(14, 0, 0, 0);
            Theme.Row(navGrid, 32, navHeader);
            Theme.Row(navGrid, 14);

            Theme.Glyph[] catGlyphs =
            {
                Theme.Glyph.CloudDownload,
                Theme.Glyph.Privacy,
                Theme.Glyph.QualityHd,
                Theme.Glyph.Globe
            };
            for (int i = 0; i < SettingsCategoryTitles.Length; i++)
            {
                int idx = i;
                var btn = Theme.Action(SettingsCategoryTitles[i], Theme.ButtonStyle.Navigation, catGlyphs[i]);
                Theme.SetNavIndent(btn, 0);
                btn.Click += delegate { SelectSettingsTab(idx); };
                settingsCategoryButtons[i] = btn;
                Theme.Row(navGrid, 40, btn);
                Theme.Row(navGrid, 6);
            }

            Theme.FillRow(navGrid);
            Theme.Row(navGrid, 1, Theme.Rule());
            Theme.Row(navGrid, 12);
            var aboutBtn = Theme.Action("关于 BoBo远程", Theme.ButtonStyle.Navigation, Theme.Glyph.Info);
            Theme.SetNavIndent(aboutBtn, 0);
            aboutBtn.Click += delegate { ShowAboutDialog(); };
            Theme.Row(navGrid, 36, aboutBtn);
            navHost.Controls.Add(navGrid);

            var divider = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Theme.Divider };

            // Right fluid scrollable content viewport
            TableLayoutPanel desk;
            var viewport = CreatePage(760, out desk, 900);
            settingsViewport = viewport;
            settingsDesk = desk;

            settingsCategoryHeading = Theme.Text(SettingsCategoryTitles[0], Theme.TextSize.Title, Theme.Ink);
            settingsCategorySubtitle = Theme.Text(SettingsCategorySubtitles[0], Theme.TextSize.Small, Theme.Muted);
            Theme.Row(desk, 38, settingsCategoryHeading);
            Theme.Row(desk, 24, settingsCategorySubtitle);
            Theme.Row(desk, 20);

            settingsTabHost = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Theme.Workspace };
            settingsTabPanels = new Control[]
            {
                BuildGeneralSettingsTab(),
                BuildPrivacySettingsTab(viewport),
                BuildStreamSettingsTab(),
                BuildNetworkAndServiceTab()
            };

            for (int i = 0; i < settingsTabPanels.Length; i++)
            {
                settingsTabPanels[i].Dock = DockStyle.Fill;
                settingsTabPanels[i].Visible = false;
                settingsTabHost.Controls.Add(settingsTabPanels[i]);
            }

            settingsTabRow = desk.RowCount;
            Theme.Row(desk, 460, settingsTabHost);
            Theme.Row(desk, 16);
            Theme.Row(desk, 42, settingsBanner);

            split.Controls.Add(navHost, 0, 0);
            split.Controls.Add(divider, 1, 0);
            split.Controls.Add(viewport, 2, 0);
            root.Controls.Add(split);

            SelectSettingsTab(0);
            return root;
        }

        private void SelectSettingsTab(int selected)
        {
            if (settingsTabPanels == null || selected < 0 || selected >= settingsTabPanels.Length) return;
            bool tabChanged = activeSettingsTab != selected;
            activeSettingsTab = selected;
            for (int i = 0; i < settingsTabPanels.Length; i++)
            {
                bool active = i == selected;
                settingsTabPanels[i].Visible = active;
                if (settingsCategoryButtons[i] != null)
                    Theme.Highlight(settingsCategoryButtons[i], active, true);
            }
            if (settingsCategoryHeading != null) settingsCategoryHeading.Text = SettingsCategoryTitles[selected];
            if (settingsCategorySubtitle != null) settingsCategorySubtitle.Text = SettingsCategorySubtitles[selected];
            settingsTabPanels[selected].BringToFront();
            RecalculateSettingsDeskHeight();
            if (tabChanged && settingsViewport != null)
            {
                settingsViewport.ResetScroll();
                if (settingsViewport.Visible) settingsViewport.AnimateEntrance();
            }
        }

        private void RecalculateSettingsDeskHeight()
        {
            if (settingsDesk == null || settingsTabPanels == null || settingsTabRow < 0) return;
            if (updateCenterLayout != null && updateCenterCard != null && updateCenterCard.Parent is TableLayoutPanel)
            {
                var genGrid = (TableLayoutPanel)updateCenterCard.Parent;
                if (genGrid.RowStyles.Count > 2)
                {
                    int cardH = SumRows(updateCenterLayout) + updateCenterCard.Padding.Vertical;
                    if (cardH > 80) genGrid.RowStyles[2].Height = cardH;
                }
            }
            int tabH = SumRows(settingsTabPanels[activeSettingsTab]);
            if (tabH < 200) tabH = DevicePixels(420);
            settingsDesk.RowStyles[settingsTabRow].Height = tabH;
            settingsDesk.Height = SumRows(settingsDesk);
            settingsDesk.PerformLayout();
            if (settingsViewport != null) settingsViewport.RefreshLayout();
            NotifyOnboardingLayoutChanged();
        }

        private Control BuildAutoUpdateCenterCard()
        {
            var card = new Theme.Card { Padding = new Padding(22, 18, 22, 16) };
            updateCenterCard = card;
            var root = Theme.Grid(1);
            Theme.FillColumn(root);
            updateCenterLayout = root;

            // Row 0: Version hero + status badge + actions (Check / Update / Restart + Cancel / Notes)
            var top = Theme.Grid(7);
            updateTopRowGrid = top;
            Theme.FixedColumn(top, 40);
            Theme.FixedColumn(top, 14);
            Theme.FillColumn(top);
            Theme.FixedColumn(top, 12);
            updateSecondaryCol = top.ColumnStyles.Count;
            Theme.FixedColumn(top, 0);
            updateSecondaryGapCol = top.ColumnStyles.Count;
            Theme.FixedColumn(top, 0);
            Theme.FixedColumn(top, 136);

            updateCenterIcon = new Theme.IconTile(Theme.Glyph.CloudDownload, true, Theme.SurfaceSubtle, Theme.Accent, 9f);
            updateCenterIcon.Margin = new Padding(0, 4, 0, 4);

            var titleStack = Theme.Grid(1);
            Theme.FillColumn(titleStack);
            var titleLine = Theme.Grid(3);
            Theme.FixedColumn(titleLine, 138);
            Theme.FixedColumn(titleLine, 8);
            Theme.FillColumn(titleLine);
            updateCenterTitleLabel = Theme.Text("BoBo远程 v" + AppUpdater.CurrentVersion, Theme.TextSize.Section, Theme.Ink);
            updateCenterBadge = new Theme.Badge("自动更新已开启", Theme.PillTone.Success);
            updateCenterBadge.Margin = new Padding(0, 2, 0, 2);
            Theme.Row(titleLine, 26, updateCenterTitleLabel, null, updateCenterBadge);
            Theme.Row(titleStack, 26, titleLine);
            updateCenterDetailLabel = Theme.Text("后台静默校验 GitHub Releases · 支持增量热更与自动回滚保护", Theme.TextSize.Small, Theme.Muted);
            updateCenterDetailLabel.AutoEllipsis = true;
            Theme.Row(titleStack, 22, updateCenterDetailLabel);

            updateSecondaryButton = Theme.Action("更新日志", Theme.ButtonStyle.Secondary, Theme.Glyph.Info);
            updateSecondaryButton.Visible = false;
            updateSecondaryButton.Margin = new Padding(0, 6, 0, 6);
            updateSecondaryButton.Click += delegate { HandleUpdateSecondaryClick(); };

            updateActionButton = Theme.Action("检查更新", Theme.ButtonStyle.Primary, Theme.Glyph.CloudDownload);
            updateActionButton.Margin = new Padding(0, 6, 0, 6);
            updateActionButton.Click += async delegate { await HandleUpdateButtonClickAsync(); };

            Theme.Row(top, 48, updateCenterIcon, null, titleStack, null, updateSecondaryButton, null, updateActionButton);
            Theme.Row(root, 48, top);

            // Row 1: Smooth animated progress bar (collapses to 0px when idle)
            updateProgressBar = new Theme.UpdateProgressBar { Visible = false, Margin = new Padding(0, 8, 0, 2) };
            updateProgressRowIndex = root.RowCount;
            Theme.Row(root, 0, updateProgressBar);

            Theme.Row(root, 14);
            Theme.Row(root, 1, Theme.Rule());
            Theme.Row(root, 14);

            // Row 5: Unified Auto-Update Policy selector right inside the Version Card!
            var policyRow = Theme.Grid(3);
            Theme.FillColumn(policyRow);
            Theme.FixedColumn(policyRow, 14);
            Theme.FixedColumn(policyRow, 238);

            autoUpdatePolicyText = new Theme.TwoLineText(
                "自动更新模式",
                DescribeAutoUpdateMode(autoUpdateMode),
                Theme.TextSize.LabelBold,
                Theme.Ink,
                Theme.Muted);

            autoUpdateModeCombo = Theme.Choice("自动更新模式", false);
            autoUpdateModeCombo.DropDownWidth = 276;
            autoUpdateModeCombo.Items.AddRange(new object[]
            {
                "手动检查更新",
                "仅检查并提醒",
                "自动下载并提示重启（推荐）",
                "空闲时静默自动升级"
            });
            suppressAutoUpdateModeSync = true;
            autoUpdateModeCombo.SelectedIndex = Math.Max(0, Math.Min(3, (int)autoUpdateMode));
            suppressAutoUpdateModeSync = false;
            autoUpdateModeCombo.SelectedIndexChanged += delegate
            {
                if (suppressAutoUpdateModeSync || autoUpdateModeCombo.SelectedIndex < 0) return;
                SetAutoUpdateMode((AutoUpdateMode)autoUpdateModeCombo.SelectedIndex, true);
            };
            Theme.Row(policyRow, 40, autoUpdatePolicyText, null, Theme.WrapInput(autoUpdateModeCombo));
            Theme.Row(root, 40, policyRow);
            Theme.Row(root, 10);
            Theme.Row(root, 1, Theme.Rule());
            Theme.Row(root, 8);

            // Row 9: Clean footer status metadata
            updateMetaFooterLabel = Theme.Text("校验通道：GitHub Releases · SHA-256 强校验 · 上次检查：尚未检查", Theme.TextSize.Small, Theme.Muted);
            updateMetaFooterLabel.AutoEllipsis = true;
            Theme.Row(root, 20, updateMetaFooterLabel);

            card.Controls.Add(root);
            SyncUpdateCenterVisualState();
            return card;
        }

        private static string DescribeAutoUpdateMode(AutoUpdateMode mode)
        {
            if (mode == AutoUpdateMode.AutoInstallWhenIdle)
                return "静默下载校验，无远控会话且空闲时自动热更重启（适合无人值守主机）";
            if (mode == AutoUpdateMode.AutoDownload)
                return "后台定时检测并自动下载校验，就绪后顶部一键秒级重启升级";
            if (mode == AutoUpdateMode.NotifyOnly)
                return "后台静默检查新版本并通知，由你手动决定何时下载安装";
            return "关闭后台检查，仅在手动点击「检查更新」时联网检测";
        }

        private void SetAutoUpdateMode(AutoUpdateMode nextMode, bool save)
        {
            autoUpdateMode = nextMode;
            autoCheckUpdates = nextMode != AutoUpdateMode.Manual;
            if (autoUpdatePolicyText != null)
                autoUpdatePolicyText.SubtitleText = DescribeAutoUpdateMode(nextMode);
            if (autoUpdateModeCombo != null && autoUpdateModeCombo.SelectedIndex != (int)nextMode)
            {
                suppressAutoUpdateModeSync = true;
                autoUpdateModeCombo.SelectedIndex = Math.Max(0, Math.Min(3, (int)nextMode));
                suppressAutoUpdateModeSync = false;
            }
            SyncPeriodicUpdateTimers();
            SyncUpdateCenterVisualState();
            if (save)
            {
                SavePreferences();
                ShowSettingsBanner("自动更新模式已更新：" + DescribeAutoUpdateMode(nextMode), Theme.PillTone.Success);
            }
            if (!isHeadlessSelfTest && pendingUpdate != null && pendingUpdate.HasUpdate && !updateBusy)
            {
                if ((nextMode == AutoUpdateMode.AutoDownload || nextMode == AutoUpdateMode.AutoInstallWhenIdle)
                    && string.IsNullOrEmpty(stagedUpdatePath)
                    && pendingUpdate.PackageKind != UpdatePackageKind.None)
                {
                    var _ = StageUpdateInBackgroundAsync(pendingUpdate);
                }
                else if (nextMode == AutoUpdateMode.AutoInstallWhenIdle && !string.IsNullOrEmpty(stagedUpdatePath))
                {
                    EnsureAutoApplyIdleTimerStarted();
                }
            }
        }

        private Control BuildGeneralSettingsTab()
        {
            var page = Theme.Grid(1);
            Theme.FillColumn(page);

            // Section 1: Dedicated Auto-Update Center (front & center)
            Theme.Row(page, 26, Theme.Text("软件与自动更新", Theme.TextSize.Caption, Theme.CaptionInk));
            Theme.Row(page, 10);
            var updCard = BuildAutoUpdateCenterCard();
            Theme.Row(page, SumRows(updateCenterLayout) + updCard.Padding.Vertical, updCard);
            Theme.Row(page, 22);

            // Section 2: System & Preferences
            Theme.Row(page, 26, Theme.Text("启动与行为", Theme.TextSize.Caption, Theme.CaptionInk));
            Theme.Row(page, 10);

            var basicCard = new Theme.Card { Padding = new Padding(1, 2, 1, 2) };
            var basicList = Theme.Grid(1);
            Theme.FillColumn(basicList);

            settingsUiModeCombo = Theme.Choice("桌面端界面风格", false);
            settingsUiModeCombo.DropDownWidth = 280;
            settingsUiModeCombo.Items.Add("暖纸墨韵 · 极简画布（推荐）");
            settingsUiModeCombo.Items.Add("暖砂深炭 · 经典质感");
            settingsUiModeCombo.SelectedIndex = uiDesignMode == Theme.UiDesignMode.ClassicCard ? 1 : 0;
            settingsUiModeCombo.SelectedIndexChanged += delegate
            {
                if (suppressUiModeSync) return;
                Theme.UiDesignMode next = settingsUiModeCombo.SelectedIndex == 1
                    ? Theme.UiDesignMode.ClassicCard
                    : Theme.UiDesignMode.CodexInset;
                ApplyUiDesignMode(next, true, true);
            };
            AddGroupedSettingRow(basicList, false, Theme.Glyph.LayoutSwitch, "界面视觉风格",
                "在暖纸墨韵悬浮画布与暖砂深炭通栏风格间即时切换",
                Theme.WrapInput(settingsUiModeCombo), 248);

            AddGroupedSettingRow(basicList, true, Theme.Glyph.Power, "开机自动启动",
                "登录后自动在后台待命",
                SystemToggle("开机自动启动", WindowsSession.StartsAtSignIn(), WindowsSession.TrySetStartAtSignIn));

            AddGroupedSettingRow(basicList, true, Theme.Glyph.Sun, "防止电脑休眠",
                "保持被控端屏幕与网络在线",
                SystemToggle("防止电脑休眠", false, ChangeKeepAwake));

            AddGroupedSettingRow(basicList, true, Theme.Glyph.Tray, "最小化到托盘",
                "关闭窗口时转入系统托盘",
                PreferenceToggle("最小化到托盘", minimizeToTray, value => minimizeToTray = value));

            AddGroupedSettingRow(basicList, true, Theme.Glyph.ScreenLock, "后台无人值守被控",
                "隐藏到托盘后仍允许远控连入（关闭则仅窗口打开时可被控）",
                PreferenceToggle("后台无人值守被控", allowBackgroundIncoming, delegate(bool value)
                {
                    allowBackgroundIncoming = value;
                    SyncHostBackgroundStandby();
                }));

            AddGroupedSettingRow(basicList, true, Theme.Glyph.History, "自动填入上次设备",
                "启动时回填最近连接目标",
                PreferenceToggle("启动时填入上次设备", fillLastTarget, value => fillLastTarget = value));

            var defaultProfile = Theme.Choice("默认串流画质", false);
            settingsDefaultProfileCombo = defaultProfile;
            defaultProfile.DropDownWidth = 340;
            foreach (var item in quality.Items) defaultProfile.Items.Add(item);
            defaultProfile.SelectedIndex = defaultQuality;
            defaultProfile.SelectedIndexChanged += delegate
            {
                defaultQuality = defaultProfile.SelectedIndex;
                quality.SelectedIndex = defaultQuality;
                SavePreferences();
            };
            AddGroupedSettingRow(basicList, true, Theme.Glyph.QualityHd, "默认串流画质",
                "发起桌面串流时的默认画质档位",
                Theme.WrapInput(defaultProfile), 344);

            settingsHostDisconnectActionCombo = CreateHostDisconnectActionCombo();
            AddGroupedSettingRow(basicList, true, Theme.Glyph.ScreenLock, "被控断开后动作",
                "远控结束时回到桌面、锁屏或防窥",
                Theme.WrapInput(settingsHostDisconnectActionCombo), 176);

            basicCard.Controls.Add(basicList);
            Theme.Row(page, SumRows(basicList) + basicCard.Padding.Vertical, basicCard);
            Theme.Row(page, 22);

            Theme.Row(page, 26, Theme.Text("引导与数据", Theme.TextSize.Caption, Theme.CaptionInk));
            Theme.Row(page, 10);

            var miscCard = new Theme.Card { Padding = new Padding(1, 2, 1, 2) };
            var miscList = Theme.Grid(1);
            Theme.FillColumn(miscList);

            var replayGuide = Theme.Action("重新查看", Theme.ButtonStyle.Secondary, Theme.Glyph.Refresh);
            replayGuide.Click += delegate { StartOnboardingTour(false); };
            AddGroupedSettingRow(miscList, false, Theme.Glyph.Compass, "新手引导",
                "分步熟悉工作台、互助连控与防窥保护",
                replayGuide, 124);

            var clear = Theme.Action("清空记录", Theme.ButtonStyle.Secondary);
            clear.Click += delegate { ClearRecents(); };
            AddGroupedSettingRow(miscList, true, Theme.Glyph.Trash, "清除连接历史",
                "清空最近地址与设备码记录",
                clear, 114);

            miscCard.Controls.Add(miscList);
            Theme.Row(page, SumRows(miscList) + miscCard.Padding.Vertical, miscCard);
            return page;
        }

        private Control BuildStreamSettingsTab()
        {
            var page = Theme.Grid(1);
            Theme.FillColumn(page);

            Theme.Row(page, 26, Theme.Text("画面与音频", Theme.TextSize.Caption, Theme.CaptionInk));
            Theme.Row(page, 10);

            var mediaCard = new Theme.Card { Padding = new Padding(1, 2, 1, 2) };
            var mediaList = Theme.Grid(1);
            Theme.FillColumn(mediaList);

            AddGroupedSettingRow(mediaList, false, Theme.Glyph.Cpu, "优先使用 HEVC (H.265)",
                "高清场景节省约 35% 带宽",
                PreferenceToggle("优先使用 HEVC 编码", preferHevc, value => { preferHevc = value; UpdateStreamHint(); }));

            AddGroupedSettingRow(mediaList, true, Theme.Glyph.Volume, "高效 AAC-LC 音频编码",
                "96 kbps 压缩传输 · 不支持时回落 ADPCM",
                PreferenceToggle("高效 AAC 音频", preferCompressedAudio, value => preferCompressedAudio = value));

            AddGroupedSettingRow(mediaList, true, Theme.Glyph.Speaker, "在被控端播放声音",
                "关闭时声音仅传至主控端",
                PreferenceToggle("在被控端同时播放声音", playAudioOnHost, value => playAudioOnHost = value));

            AddGroupedSettingRow(mediaList, true, Theme.Glyph.Activity, "实时性能浮层 (OSD)",
                "Ctrl+Alt+Shift+S 切换显示",
                PreferenceToggle("串流统计", showStreamStats, value => showStreamStats = value));

            defaultResolutionModeCombo = Theme.Choice("默认画面分辨率适配", false);
            defaultResolutionModeCombo.Items.AddRange(new object[]
            {
                "跟随被控端（原分辨率）",
                "跟随主控端（超级屏匹配）"
            });
            defaultResolutionModeCombo.SelectedIndex = defaultResolutionMode == ControlResolutionMode.FollowLocal ? 1 : 0;
            defaultResolutionModeCombo.SelectedIndexChanged += delegate
            {
                if (syncingResolutionModePref) return;
                defaultResolutionMode = defaultResolutionModeCombo.SelectedIndex == 1
                    ? ControlResolutionMode.FollowLocal
                    : ControlResolutionMode.FollowHost;
                SavePreferences();
            };
            AddGroupedSettingRow(mediaList, true, Theme.Glyph.Desktop, "画面分辨率适配（超级屏）",
                "跟随主控端自动匹配本机分辨率点对点无黑边，断开自动还原",
                Theme.WrapInput(defaultResolutionModeCombo), 204);

            mediaCard.Controls.Add(mediaList);
            Theme.Row(page, SumRows(mediaList) + mediaCard.Padding.Vertical, mediaCard);
            Theme.Row(page, 22);

            Theme.Row(page, 26, Theme.Text("操控与隐私", Theme.TextSize.Caption, Theme.CaptionInk));
            Theme.Row(page, 10);

            var controlCard = new Theme.Card { Padding = new Padding(1, 2, 1, 2) };
            var controlList = Theme.Grid(1);
            Theme.FillColumn(controlList);

            AddGroupedSettingRow(controlList, false, Theme.Glyph.Mouse, "自由出框鼠标（绝对坐标）",
                "精准点击 · 3D 游戏可切锁鼠模式",
                PreferenceToggle("绝对坐标鼠标", useAbsoluteMouse, value => useAbsoluteMouse = value));

            AddGroupedSettingRow(controlList, true, Theme.Glyph.Window, "窗口模式打开串流",
                "关闭时默认无边框全屏",
                PreferenceToggle("使用窗口模式", windowedStream, value => windowedStream = value));

            AddGroupedSettingRow(controlList, true, Theme.Glyph.Privacy, "连接后自动开启防窥",
                "接通瞬间自动遮挡被控物理屏",
                PreferenceToggle("自动开启被控端防窥", autoRemotePrivacyOnConnect, value => autoRemotePrivacyOnConnect = value));

            AddGroupedSettingRow(controlList, true, Theme.Glyph.FloatBall, "全屏隐藏悬浮球",
                "Ctrl+Alt+G 显示或隐藏",
                PreferenceToggle("全屏隐藏悬浮球", hideFloatBallInFullscreen, value => hideFloatBallInFullscreen = value));

            AddGroupedSettingRow(controlList, true, Theme.Glyph.Keyboard, "同步系统与截图快捷键",
                "窗口激活时转发 Win+Shift+S / PrtScn / Alt+Tab 等热键",
                PreferenceToggle("同步系统与截图快捷键", sendSystemShortcuts, value => sendSystemShortcuts = value));

            controlCard.Controls.Add(controlList);
            Theme.Row(page, SumRows(controlList) + controlCard.Padding.Vertical, controlCard);
            return page;
        }

        private Control BuildNetworkAndServiceTab()
        {
            var page = Theme.Grid(1);
            Theme.FillColumn(page);

            var hostCard = new Theme.Card { Padding = new Padding(22, 18, 22, 18) };
            perfDiagCard = hostCard;
            var h = Theme.Grid(1);
            Theme.FillColumn(h);

            diagStatusBadge.AlignRight = true;
            var head = Theme.Grid(3);
            Theme.FillColumn(head);
            Theme.FixedColumn(head, 12);
            Theme.FixedColumn(head, 206);
            Theme.Row(head, 28, Theme.Text("本机被控诊断", Theme.TextSize.Section, Theme.Ink), null, diagStatusBadge);
            Theme.Row(h, 28, head);
            Theme.Row(h, 6);
            Theme.Row(h, 24, diagVersionLabel);
            Theme.Row(h, 6);
            diagDetailsLabel.TextAlign = ContentAlignment.TopLeft;
            diagDetailsLabel.AutoEllipsis = false;
            Theme.Row(h, 52, diagDetailsLabel);
            Theme.Row(h, 12);

            var btnBar = Theme.Grid(4);
            Theme.FixedColumn(btnBar, 114);
            Theme.FixedColumn(btnBar, 10);
            Theme.FixedColumn(btnBar, 146);
            Theme.FillColumn(btnBar);
            var refreshDiag = Theme.Action("刷新诊断", Theme.ButtonStyle.Secondary, Theme.Glyph.Refresh);
            refreshDiag.Click += async delegate
            {
                refreshDiag.Enabled = false;
                try { await RefreshHostDiagnosticsAsync(); }
                finally { if (!IsDisposed) refreshDiag.Enabled = true; }
            };
            var exportDiag = Theme.Action("导出脱敏诊断包", Theme.ButtonStyle.Secondary, Theme.Glyph.CloudDownload);
            exportDiag.Click += async delegate
            {
                exportDiag.Enabled = false;
                try
                {
                    string zipPath = await System.Threading.Tasks.Task.Run(delegate { return ConnectionTelemetry.ExportAnonymizedDiagnosticBundle(); });
                    if (!IsDisposed && !string.IsNullOrEmpty(zipPath))
                    {
                        try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + zipPath + "\""); } catch { }
                        MessageBox.Show(this,
                            "已导出脱敏诊断包（含 12 场景拥塞基线、60 秒飞行日志与会话体检，已自动隐去原始 IP）：\r\n" + zipPath,
                            "BoBo远程 · 诊断包已导出",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
                    }
                }
                catch (Exception ex)
                {
                    if (!IsDisposed)
                        MessageBox.Show(this, "导出诊断包失败：" + ex.Message, "BoBo远程", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                finally { if (!IsDisposed) exportDiag.Enabled = true; }
            };
            Theme.Row(btnBar, 36, refreshDiag, null, exportDiag, null);
            Theme.Row(h, 36, btnBar);
            hostCard.Controls.Add(h);

            Theme.Row(page, 204, hostCard);
            Theme.Row(page, 22);

            Theme.Row(page, 26, Theme.Text("跨网与权限矩阵", Theme.TextSize.Caption, Theme.CaptionInk));
            Theme.Row(page, 10);

            var card = new Theme.Card { Padding = new Padding(1, 2, 1, 2) };
            var list = Theme.Grid(1);
            Theme.FillColumn(list);

            settingsCrossNetBtn = Theme.Action("一键登录", Theme.ButtonStyle.AccentSoft, Theme.Glyph.Globe);
            settingsCrossNetBtn.Click += async delegate
            {
                EmbeddedTailnetSnapshot cur = BoBoEmbeddedTailnet.Default.LatestSnapshot;
                if (cur != null && string.Equals(cur.BackendState ?? "", "Running", StringComparison.OrdinalIgnoreCase))
                    await CancelOrLogoutEmbeddedTailnetAsync();
                else
                    await HandleCrossNetCardClickAsync(settingsCrossNetBtn);
            };
            settingsCrossNetText = AddGroupedSettingRowWithDesc(list, false, Theme.Glyph.Globe,
                "内置跨网账号 (Tailscale)",
                "免装虚拟网卡 · 双端同账号即可异地直连",
                settingsCrossNetBtn, 120);
            SyncSettingsCrossNetRow(BoBoEmbeddedTailnet.Default.LatestSnapshot);

            settingsIncomingSwitch = AddHostPermSettingRow(list, Theme.Glyph.Shield, "允许本机被控 (:49810)",
                "TLS 1.2 + AES-128-GCM 实时加密传输", "允许本机被控", allowIncomingControl, 0);
            settingsFileReadSwitch = AddHostPermSettingRow(list, Theme.Glyph.CloudDownload, "允许远程读取共享文件",
                "允许已授权主控端浏览共享目录并拉取文件", "允许远程读取共享文件", allowRemoteFileRead, 1);
            settingsFileWriteSwitch = AddHostPermSettingRow(list, Theme.Glyph.Send, "允许接收远程文件",
                "允许已授权主控端向本机「下载\\BoBoRemote」发送文件", "允许接收远程文件", allowRemoteFileWrite, 2);
            settingsFullDriveSwitch = AddHostPermSettingRow(list, Theme.Glyph.Folder, "允许浏览全部本地磁盘",
                "关闭时仅共享「桌面 / 下载 / 文档」目录（更安全）", "允许浏览全部本地磁盘", allowFullDriveBrowse, 3);

            AddGroupedSettingRow(list, true, Theme.Glyph.Key, "本机设备码：" + BoBoIdentityStore.Default.FormattedDeviceCode,
                "管理本机已授权的远控设备名单",
                BuildEngineActionRow(true, "管理授权", delegate { ShowAuthorizedPeersDialog(); }), 186);

            settingsLockSvcBadge = new Theme.Badge("检测中", Theme.PillTone.Neutral);
            settingsLockSvcBtn = Theme.Action("安装/修复", Theme.ButtonStyle.Secondary);
            var lockSvcBox = Theme.Grid(3);
            Theme.FixedColumn(lockSvcBox, 78);
            Theme.FixedColumn(lockSvcBox, 8);
            Theme.FixedColumn(lockSvcBox, 98);
            Theme.Row(lockSvcBox, 34, settingsLockSvcBadge, null, settingsLockSvcBtn);
            settingsLockSvcText = AddGroupedSettingRowWithDesc(
                list, true, Theme.Glyph.Server,
                "锁屏远控与穿透服务（SYSTEM / UAC）",
                "正在检测系统锁屏穿透服务状态…",
                lockSvcBox, 184);
            settingsLockSvcBtn.Click += delegate
            {
                settingsLockSvcBtn.Enabled = false;
                settingsLockSvcBtn.Text = "配置中…";
                System.Threading.Tasks.Task.Run(delegate
                {
                    string svcMsg;
                    bool ok = BoBoSystemService.TryInstallOrRepairElevated(out svcMsg);
                    bool nowInst, nowRun, nowSec;
                    string nowExe, nowVer, nowUpReason;
                    BoBoSystemService.InspectInstalledService(out nowInst, out nowRun, out nowSec, out nowExe, out nowVer);
                    bool nowNeedsUp = nowRun && BoBoSystemService.NeedsServiceUpgradeOrMigration(out nowUpReason);
                    string nowStatusLabel = BoBoSystemService.GetServiceStatusLabel();
                    SafeBeginInvoke(delegate
                    {
                        ApplySystemServiceSnapshotToUi(nowInst, nowRun, nowNeedsUp, nowStatusLabel);
                        if (settingsLockSvcBtn != null) settingsLockSvcBtn.Enabled = true;
                        ShowSettingsBanner(svcMsg, ok ? Theme.PillTone.Success : Theme.PillTone.Alert);
                    });
                });
            };

            card.Controls.Add(list);
            Theme.Row(page, SumRows(list) + card.Padding.Vertical, card);
            return page;
        }

        private static void AddGroupedSettingRow(TableLayoutPanel list, bool addTopRule, Theme.Glyph glyph, string title, string description, Control action, int actionWidth = 108)
        {
            AddGroupedSettingRowWithDesc(list, addTopRule, glyph, title, description, action, actionWidth);
        }

        private static Theme.TwoLineText AddGroupedSettingRowWithDesc(TableLayoutPanel list, bool addTopRule, Theme.Glyph glyph, string title, string description, Control action, int actionWidth = 108)
        {
            if (addTopRule) Theme.Row(list, 1, Theme.Rule());

            var row = Theme.Grid(5);
            Theme.FixedColumn(row, 34);
            Theme.FixedColumn(row, 14);
            Theme.FillColumn(row);
            Theme.FixedColumn(row, 16);
            Theme.FixedColumn(row, actionWidth);

            var icon = new Theme.IconTile(glyph, true, Theme.SurfaceSubtle, Theme.BodyInk, 8f);
            icon.Margin = new Padding(0, 4, 0, 4);
            var textBlock = new Theme.TwoLineText(title, description, Theme.TextSize.LabelBold, Theme.Ink, Theme.Muted);

            action.Margin = new Padding(0, 3, 0, 3);
            Theme.Row(row, 42, icon, null, textBlock, null, action);

            var rowWrap = new Theme.SettingRow(icon, textBlock) { Padding = new Padding(20, 12, 20, 12) };
            rowWrap.Controls.Add(row);
            rowWrap.HookHoverChildren(rowWrap);
            Theme.Row(list, 66, rowWrap);
            return textBlock;
        }

        private void RunNativeCoreSelfTestDialog()
        {
            string report;
            bool ok = BoBoCoreInterop.RunNativeSelfTest(out report);
            ShowSettingsBanner(ok ? "BoBo V6 原生内核自检全部通过！" : "BoBo V6 原生内核自检发现异常。",
                ok ? Theme.PillTone.Success : Theme.PillTone.Alert);
            MessageBox.Show(this,
                string.IsNullOrEmpty(report) ? (ok ? "BoBoCore 自检通过。" : "无法加载 BoBoCore。") : report,
                "BoBo V6 全内置原生内核自检",
                MessageBoxButtons.OK,
                ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }

        private static Control BuildEngineActionRow(bool ready, string buttonText, EventHandler onClick)
        {
            var box = Theme.Grid(3);
            Theme.FixedColumn(box, 78);
            Theme.FixedColumn(box, 8);
            Theme.FixedColumn(box, 98);
            var btn = Theme.Action(buttonText, Theme.ButtonStyle.Secondary);
            btn.Enabled = ready;
            btn.Click += onClick;
            Theme.Row(box, 34, EngineAvailability(ready), null, btn);
            return box;
        }

        private Theme.Badge settingsLockSvcBadge;
        private Button settingsLockSvcBtn;
        private Theme.TwoLineText settingsLockSvcText;
        private string cachedSvcStatusLabel = "正在检测系统锁屏穿透服务状态…";

        private CheckBox AddHostPermSettingRow(TableLayoutPanel list, Theme.Glyph glyph, string title, string desc, string a11y, bool initial, int permIndex)
        {
            var sw = BuildToggle(a11y, initial);
            sw.CheckedChanged += delegate
            {
                if (suppressHostPermSync) return;
                SetHostPermissionByIndex(permIndex, sw.Checked);
            };
            AddGroupedSettingRow(list, true, glyph, title, desc, sw);
            return sw;
        }

        private void RefreshSystemServiceStatusAsync()
        {
            if (isHeadlessSelfTest) return;
            System.Threading.Tasks.Task.Run(delegate
            {
                try
                {
                    bool inst, run, sec;
                    string exe, ver, upReason;
                    BoBoSystemService.InspectInstalledService(out inst, out run, out sec, out exe, out ver);
                    bool needsUp = run && BoBoSystemService.NeedsServiceUpgradeOrMigration(out upReason);
                    string label = BoBoSystemService.GetServiceStatusLabel();
                    SafeBeginInvoke(delegate { ApplySystemServiceSnapshotToUi(inst, run, needsUp, label); });
                }
                catch { }
            });
        }

        private void ApplySystemServiceSnapshotToUi(bool inst, bool run, bool needsUp, string statusLabel)
        {
            cachedSvcStatusLabel = statusLabel ?? "";

            if (settingsLockSvcBadge != null && !settingsLockSvcBadge.IsDisposed)
            {
                string badgeText = !inst ? "未配置" : (needsUp ? "需升级" : (run ? "已就绪" : "未启动"));
                Theme.PillTone tone = (!inst || !run)
                    ? Theme.PillTone.Neutral
                    : (needsUp ? Theme.PillTone.Warning : Theme.PillTone.Success);
                settingsLockSvcBadge.UpdateStatus(badgeText, tone);
            }
            if (settingsLockSvcBtn != null && !settingsLockSvcBtn.IsDisposed && settingsLockSvcBtn.Enabled)
            {
                settingsLockSvcBtn.Text = !inst ? "安装/修复" : (needsUp ? "升级/迁移" : (run ? "重新配置" : "安装/修复"));
            }
            if (settingsLockSvcText != null && !settingsLockSvcText.IsDisposed)
            {
                settingsLockSvcText.SubtitleText = cachedSvcStatusLabel;
            }
        }

        private void UpdateDiagnosticsUi()
        {
            bool serverUp = boboHostServer != null && boboHostServer.IsRunning;
            bool allowing = serverUp && boboHostServer.AllowIncomingControl;
            int actualPort = serverUp ? boboHostServer.ListeningPort : BoBoProtocol.DefaultTcpPort;
            int peerCount = BoBoIdentityStore.Default.ListAuthorizedPeers().Count;
            if (allowing)
            {
                string portLabel = boboHostServer.IsUsingFallbackPort
                    ? ("V6 运行中 · 备用端口 " + actualPort)
                    : ("V6 内置运行中 · 端口 " + actualPort);
                diagStatusBadge.UpdateStatus(portLabel, Theme.PillTone.Success);
            }
            else if (serverUp)
                diagStatusBadge.UpdateStatus("已暂停入站被控", Theme.PillTone.Warning);
            else
                diagStatusBadge.UpdateStatus("被控服务未启动", Theme.PillTone.Alert);

            diagVersionLabel.Text = "全内置 BoBoCore v" + AppUpdater.CurrentVersion + " · 本机设备码：" + BoBoIdentityStore.Default.FormattedDeviceCode;
            diagDetailsLabel.Text = "已授权设备 " + peerCount + " 台 · 控制口 TCP " + actualPort + " (TLS 1.2)"
                + (serverUp && boboHostServer.IsUsingFallbackPort ? "（49810 被旧进程占用，已自动切换）" : "") + "\r\n"
                + "媒体流 UDP+AES-128-GCM+FEC/NACK · 局域网发现 UDP " + BoBoProtocol.DiscoveryUdpPort;

            if (topHostPill != null)
            {
                string stLabel = allowing ? ("被控就绪 :" + actualPort) : (serverUp ? "已暂停被控" : "待启动");
                topHostPill.UpdateState(BoBoIdentityStore.Default.FormattedDeviceCode, allowing, stLabel);
            }
            SyncAssistHostStatusBadge(allowing, serverUp, actualPort);
        }

        private void SyncSettingsCrossNetRow(EmbeddedTailnetSnapshot snap)
        {
            if (settingsCrossNetText != null && settingsCrossNetBtn != null)
            {
                string st = snap != null ? (snap.BackendState ?? "Stopped") : "Stopped";
                bool running = string.Equals(st, "Running", StringComparison.OrdinalIgnoreCase);
                bool waiting = !running && snap != null && !string.IsNullOrEmpty(snap.AuthUrl);
                if (running)
                {
                    string acct = !string.IsNullOrEmpty(snap.DisplayName) ? snap.DisplayName
                        : (!string.IsNullOrEmpty(snap.LoginName) ? snap.LoginName : "已登录");
                    settingsCrossNetText.TitleText = "跨网账号 · " + acct;
                    settingsCrossNetText.SubtitleText = string.IsNullOrEmpty(snap.SelfIp4)
                        ? "跨网通道在线 · 已自动对接本地被控端口"
                        : ("跨网 IP：" + snap.SelfIp4 + " · 发现 " + (snap.Peers != null ? snap.Peers.Count : 0) + " 台设备");
                    settingsCrossNetBtn.Text = "退出账号";
                }
                else if (waiting)
                {
                    settingsCrossNetText.TitleText = "跨网账号 · 等待浏览器授权";
                    settingsCrossNetText.SubtitleText = "点击右侧按钮继续在浏览器完成 Tailscale 登录";
                    settingsCrossNetBtn.Text = "打开登录页";
                }
                else
                {
                    settingsCrossNetText.TitleText = "内置跨网账号 (Tailscale)";
                    settingsCrossNetText.SubtitleText = "免装虚拟网卡 · 双端同账号即可异地直连";
                    settingsCrossNetBtn.Text = "一键登录";
                }
            }
        }

        // ==================== TOP BAR POPOVERS ====================

        private void ShowTopMenuPopover()
        {
            var menu = CreateCleanPopupMenu();
            if (pendingUpdate != null && pendingUpdate.HasUpdate)
            {
                string updLabel = !string.IsNullOrEmpty(stagedUpdatePath)
                    ? ("重启并升级到 " + pendingUpdate.ReleaseTag + "（已就绪）")
                    : ("发现新版本 " + pendingUpdate.ReleaseTag + "（立即更新）");
                AddPopupItem(menu, updLabel, delegate
                {
                    var _ = HandleTopUpdatePillClickAsync();
                }, Theme.Glyph.CloudDownload);
                menu.Items.Add(new ToolStripSeparator());
            }
            AddPopupItem(menu, "刷新全部设备与本机状态 (F5)", delegate { var _ = RefreshDashboardAsync(); }, Theme.Glyph.Refresh);
            AddPopupItem(menu,
                uiDesignMode == Theme.UiDesignMode.CodexInset ? "切换界面风格：暖砂深炭" : "切换界面风格：暖纸墨韵",
                delegate { ToggleUiDesignMode(); }, Theme.Glyph.LayoutSwitch);
            AddPopupItem(menu, "新手引导使用教程", delegate { StartOnboardingTour(false); }, Theme.Glyph.Compass);
            AddPopupItem(menu, "软件更新中心（当前 v" + AppUpdater.CurrentVersion + "）", delegate
            {
                ShowPage(SettingsPage);
                SelectSettingsTab(0);
                var _ = CheckForUpdatesAsync(false);
            }, Theme.Glyph.CloudDownload);
            menu.Items.Add(new ToolStripSeparator());
            AddPopupItem(menu, "管理已授权设备（本机码 " + BoBoIdentityStore.Default.FormattedDeviceCode + "）", delegate { ShowAuthorizedPeersDialog(); }, Theme.Glyph.Shield);
            AddPopupItem(menu, "运行 V6 全内置内核自检", delegate { RunNativeCoreSelfTestDialog(); }, Theme.Glyph.Activity);
            AddPopupItem(menu, "BoBo远程使用指南", delegate { OpenGuide("README.md"); }, Theme.Glyph.Help);
            menu.Items.Add(new ToolStripSeparator());
            AddPopupItem(menu, "断开当前远控会话", delegate { DisconnectAllRemoteSessionsFromUi(); }, Theme.Glyph.Power);
            AddPopupItem(menu, "关于 BoBo远程", delegate { ShowAboutDialog(); }, Theme.Glyph.Info);
            AddPopupItem(menu, "退出 BoBo远程（断开远控）", delegate { forceExit = true; Close(); }, Theme.Glyph.Exit, true);

            int menuW = Math.Max(DevicePixels(238), menu.PreferredSize.Width);
            Point pt = topMenuBtn.PointToScreen(new Point(topMenuBtn.Width - menuW, topMenuBtn.Height + DevicePixels(6)));
            menu.Show(pt);
        }

        private void ShowHostStatusPopover()
        {
            var menu = CreateCleanPopupMenu(false);
            bool serverUp = boboHostServer != null && boboHostServer.IsRunning;
            bool allowing = serverUp && boboHostServer.AllowIncomingControl;
            string hostState = allowing
                ? ("被控就绪 · 端口 " + boboHostServer.ListeningPort)
                : (serverUp ? "已暂停被控" : "被控服务未启动");
            int vertPad = (int)Math.Round(5 * Theme.GetDpiScale());
            int horizPad = (int)Math.Round(10 * Theme.GetDpiScale());
            var header = new ToolStripMenuItem("本机：" + Environment.MachineName + "  (" + hostState + ")")
            {
                Enabled = false,
                ShowShortcutKeys = false,
                Padding = new Padding(horizPad, vertPad, horizPad, vertPad)
            };
            menu.Items.Add(header);
            menu.Items.Add(new ToolStripSeparator());

            string code = BoBoIdentityStore.Default.FormattedDeviceCode;
            string lan = string.IsNullOrEmpty(hostSnapshot.LanIpv4) ? "未连接" : hostSnapshot.LanIpv4;
            string ts = string.IsNullOrEmpty(hostSnapshot.TailscaleIpv4) ? "未登录" : hostSnapshot.TailscaleIpv4;
            string v6 = string.IsNullOrEmpty(hostSnapshot.PublicIpv6) ? "无公网 IPv6" : ShortenIpv6(hostSnapshot.PublicIpv6);

            AddPopupItem(menu, "复制本机 BoBo 设备码：" + code, delegate { CopyHostAddress("本机 BoBo 设备码", code); }, Theme.Glyph.None);
            AddPopupItem(menu, "复制局域网 IP：" + lan, delegate { CopyHostAddress("局域网 IP", hostSnapshot.LanIpv4); }, Theme.Glyph.None);
            AddPopupItem(menu, "复制 Tailscale IP：" + ts, delegate { CopyHostAddress("Tailscale IP", hostSnapshot.TailscaleIpv4); }, Theme.Glyph.None);
            AddPopupItem(menu, "复制公网 IPv6：" + v6, delegate { CopyHostAddress("公网 IPv6", hostSnapshot.PublicIpv6); }, Theme.Glyph.None);
            menu.Items.Add(new ToolStripSeparator());

            AddPopupItem(menu, allowIncomingControl ? "暂停允许本机被控" : "开启允许本机被控", delegate
            {
                SetHostPermissionByIndex(0, !allowIncomingControl);
            }, Theme.Glyph.None);

            EmbeddedTailnetSnapshot emb = BoBoEmbeddedTailnet.Default.LatestSnapshot;
            bool embRunning = emb != null && string.Equals(emb.BackendState, "Running", StringComparison.OrdinalIgnoreCase);
            if (embRunning)
            {
                AddPopupItem(menu, "退出内置跨网账号（" + (string.IsNullOrEmpty(emb.DisplayName) ? emb.SelfIp4 : emb.DisplayName) + "）",
                    delegate { var _ = CancelOrLogoutEmbeddedTailnetAsync(); }, Theme.Glyph.None);
            }
            else
            {
                AddPopupItem(menu, "登录内置跨网账号（Tailscale）",
                    delegate { var _ = HandleCrossNetCardClickAsync(); }, Theme.Glyph.None);
            }
            AddPopupItem(menu, "前往「互助连控」生成 4 位配对码", delegate { ShowPage(AssistPage); }, Theme.Glyph.None);
            AddPopupItem(menu, "打开「安全与跨网」详细设置", delegate { ShowPage(SettingsPage); SelectSettingsTab(3); }, Theme.Glyph.None);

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
                }, Theme.Glyph.None);
            }

            Control anchor = (Control)topHostPill ?? topMenuBtn;
            int menuW = Math.Max(DevicePixels(276), menu.PreferredSize.Width);
            Point pt = anchor.PointToScreen(new Point(anchor.Width - menuW, anchor.Height + DevicePixels(6)));
            menu.Show(pt);
        }

        private static readonly Font PopupMenuFont = Theme.GetFont(Theme.TextSize.Label);
        private static readonly Dictionary<int, Bitmap> MenuIconPlaceholders = new Dictionary<int, Bitmap>();

        private static Bitmap GetMenuPlaceholderIcon(int sizePx)
        {
            lock (MenuIconPlaceholders)
            {
                Bitmap bmp;
                if (!MenuIconPlaceholders.TryGetValue(sizePx, out bmp) || bmp == null)
                {
                    bmp = new Bitmap(sizePx, sizePx, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    MenuIconPlaceholders[sizePx] = bmp;
                }
                return bmp;
            }
        }

        private ContextMenuStrip CreateCleanPopupMenu(bool showIcons = true)
        {
            int icoPx = Math.Max(16, (int)Math.Round(16 * Theme.GetDpiScale()));
            var menu = new ContextMenuStrip
            {
                ShowImageMargin = showIcons,
                ShowCheckMargin = false,
                ImageScalingSize = new Size(icoPx, icoPx),
                BackColor = Theme.Paper,
                ForeColor = Theme.Ink,
                Font = PopupMenuFont,
                Padding = new Padding(4, 6, 4, 6),
                Renderer = new CleanMenuRenderer()
            };
            menu.Closed += delegate
            {
                if (IsDisposed || !IsHandleCreated)
                {
                    try { menu.Dispose(); } catch { }
                    return;
                }
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        try { menu.Dispose(); } catch { }
                    }));
                }
                catch { }
            };
            return menu;
        }

        private static void AddPopupItem(ContextMenuStrip menu, string text, EventHandler click,
            Theme.Glyph glyph = Theme.Glyph.None, bool danger = false)
        {
            float scale = Theme.GetDpiScale();
            int icoPx = Math.Max(16, (int)Math.Round(16 * scale));
            int leftPad = (menu != null && menu.ShowImageMargin)
                ? (int)Math.Round(4 * scale)
                : (int)Math.Round(10 * scale);
            int vertPad = (int)Math.Round(6 * scale);
            int rightPad = (int)Math.Round(14 * scale);
            var item = new ToolStripMenuItem(text)
            {
                ShowShortcutKeys = false,
                Padding = new Padding(leftPad, vertPad, rightPad, vertPad),
                ForeColor = danger ? Theme.Alert : Theme.Ink,
                Tag = glyph
            };
            if (menu != null && menu.ShowImageMargin && glyph != Theme.Glyph.None)
            {
                item.Image = GetMenuPlaceholderIcon(icoPx);
                item.ImageScaling = ToolStripItemImageScaling.None;
            }
            item.Click += click;
            menu.Items.Add(item);
        }

        private sealed class CleanMenuRenderer : ToolStripProfessionalRenderer
        {
            internal CleanMenuRenderer() : base(new CleanMenuColors()) { }

            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                using (var pen = new Pen(Theme.StrokeStrong, 1f))
                    e.Graphics.DrawRectangle(pen, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
            }

            protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
            {
                using (var b = new SolidBrush(Theme.Paper))
                    e.Graphics.FillRectangle(b, e.AffectedBounds);
            }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                using (var b = new SolidBrush(Theme.Paper))
                    e.Graphics.FillRectangle(b, new Rectangle(0, 0, e.Item.Width, e.Item.Height));
                if (e.Item.Selected && e.Item.Enabled)
                {
                    var rect = new Rectangle(4, 1, Math.Max(4, e.Item.Width - 8), Math.Max(4, e.Item.Height - 2));
                    Theme.Surface(e.Graphics, rect, 5f, Theme.SurfaceSubtle, Color.Transparent);
                }
            }

            protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e)
            {
                if (!(e.Item.Tag is Theme.Glyph)) return;
                var glyph = (Theme.Glyph)e.Item.Tag;
                if (glyph == Theme.Glyph.None) return;
                float scale = Math.Max(1f, e.Graphics.DpiX / 96f);
                float icoSize = Math.Max(13f, 14.5f * scale);
                float ix = e.ImageRectangle.Left + (e.ImageRectangle.Width - icoSize) * 0.5f;
                float iy = (e.Item.Height - icoSize) * 0.5f;
                Color iconColor = (e.Item.ForeColor == Theme.Alert)
                    ? Theme.Alert
                    : (e.Item.Selected && e.Item.Enabled ? Theme.Accent : Theme.BodyInk);
                Theme.DrawGlyph(e.Graphics, glyph, new RectangleF(ix, iy, icoSize, icoSize), iconColor);
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                if (string.IsNullOrEmpty(e.Text)) return;
                Color rowBg = (e.Item.Selected && e.Item.Enabled) ? Theme.SurfaceSubtle : Theme.Paper;
                Color textColor = !e.Item.Enabled ? Theme.Muted : e.Item.ForeColor;
                e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                if (!e.Item.Enabled)
                {
                    float scale = Math.Max(1f, e.Graphics.DpiX / 96f);
                    int padX = (int)Math.Round(12f * scale);
                    var headerRect = new Rectangle(padX, 0, Math.Max(8, e.Item.Width - padX * 2), e.Item.Height);
                    TextRenderer.DrawText(e.Graphics, e.Text, Theme.GetFont(Theme.TextSize.Caption), headerRect,
                        textColor, rowBg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                        | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                    return;
                }
                TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, textColor, rowBg,
                    e.TextFormat | TextFormatFlags.NoPrefix);
            }
        }

        private sealed class CleanMenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Theme.Paper; } }
            public override Color MenuBorder { get { return Theme.StrokeStrong; } }
            public override Color SeparatorDark { get { return Theme.Divider; } }
            public override Color SeparatorLight { get { return Theme.Paper; } }
            public override Color ImageMarginGradientBegin { get { return Theme.Paper; } }
            public override Color ImageMarginGradientMiddle { get { return Theme.Paper; } }
            public override Color ImageMarginGradientEnd { get { return Theme.Paper; } }
        }

        private void ShowAboutDialog()
        {
            DialogResult res = ShowScaledDialog("关于 BoBo远程", 560, 336, delegate(Theme.UnifiedDialogForm dlg, TableLayoutPanel root)
            {
                root.Padding = new Padding(24, 20, 24, 18);

                var hero = Theme.Grid(3);
                Theme.FixedColumn(hero, 58);
                Theme.FixedColumn(hero, 14);
                Theme.FillColumn(hero);

                var logoBox = new BrandLogoPreviewBox();
                var titleStack = Theme.Grid(1);
                Theme.FillColumn(titleStack);
                titleStack.Padding = new Padding(0, 2, 0, 0);
                Theme.Row(titleStack, 40, Theme.Text("BoBo远程 v" + AppUpdater.CurrentVersion, Theme.TextSize.Title, Theme.Ink));
                Theme.Row(titleStack, 22, Theme.Text("四端原生低延迟高刷远程桌面 · 锁屏穿透、物理防窥与自动更新", Theme.TextSize.Small, Theme.Muted));
                Theme.Row(hero, 64, logoBox, null, titleStack);
                Theme.Row(root, 64, hero);
                Theme.Row(root, 14);

                var infoCard = new Theme.Card { Padding = new Padding(16, 12, 16, 12) };
                var ic = Theme.Grid(1);
                Theme.FillColumn(ic);
                Theme.Row(ic, 26, Theme.Text("• 自研内核：BoBo6.2 四端互通（DXGI + 硬件 H.265/H.264 144Hz/200M + D3D11VA + AAC-LC）", Theme.TextSize.Small, Theme.BodyInk));
                Theme.Row(ic, 26, Theme.Text("• 网络与安全：TLS 1.2 钉扎 + 4 位配对码授权 + AES-128-GCM 加密 UDP/FEC/NACK", Theme.TextSize.Small, Theme.BodyInk));
                Theme.Row(ic, 26, Theme.Text("• 自动更新与隐私：后台静默校验增量热更 + 锁屏穿透服务 + 物理级防窥壁纸", Theme.TextSize.Small, Theme.BodyInk));
                Theme.Row(ic, 26, Theme.Text("• 配置目录：" + RecentStore.DirPath, Theme.TextSize.Small, Theme.Muted));
                infoCard.Controls.Add(ic);
                Theme.Row(root, 134, infoCard);
                Theme.Row(root, 16);

                var footer = Theme.Grid(6);
                Theme.FillColumn(footer);
                Theme.FixedColumn(footer, 116);
                Theme.FixedColumn(footer, 10);
                Theme.FixedColumn(footer, 132);
                Theme.FixedColumn(footer, 10);
                Theme.FixedColumn(footer, 88);

                var checkUpdBtn = Theme.Action("检查更新", Theme.ButtonStyle.Secondary, Theme.Glyph.CloudDownload);
                checkUpdBtn.Click += delegate { dlg.DialogResult = DialogResult.Yes; dlg.Close(); };
                var tourBtn = Theme.Action("新手使用引导", Theme.ButtonStyle.AccentSoft, Theme.Glyph.Compass);
                tourBtn.Click += delegate { dlg.DialogResult = DialogResult.Retry; dlg.Close(); };
                var okBtn = Theme.Action("确定", Theme.ButtonStyle.Primary);
                okBtn.Click += delegate { dlg.Close(); };

                Theme.Row(footer, 36, null, checkUpdBtn, null, tourBtn, null, okBtn);
                Theme.Row(root, 36, footer);
                dlg.AcceptButton = okBtn;
                dlg.CancelButton = okBtn;
            });

            if (res == DialogResult.Retry)
                StartOnboardingTour(false);
            else if (res == DialogResult.Yes)
            {
                ShowPage(SettingsPage);
                SelectSettingsTab(0);
                var _ = CheckForUpdatesAsync(false);
            }
        }

        // ==================== SMART AUTO-UPDATE ORCHESTRATOR ====================

        private void StartAutoUpdateLifecycleOnShown()
        {
            if (isHeadlessSelfTest) return;
            SyncPeriodicUpdateTimers();
            if (autoUpdateMode != AutoUpdateMode.Manual && updateCheckTimer == null)
            {
                updateCheckTimer = new Timer { Interval = 2600 };
                updateCheckTimer.Tick += async delegate
                {
                    if (updateCheckTimer != null)
                    {
                        updateCheckTimer.Stop();
                        updateCheckTimer.Dispose();
                        updateCheckTimer = null;
                    }
                    if (!IsDisposed && autoUpdateMode != AutoUpdateMode.Manual)
                        await CheckForUpdatesAsync(true);
                };
                updateCheckTimer.Start();
            }
        }

        private void SyncPeriodicUpdateTimers()
        {
            if (isHeadlessSelfTest || IsDisposed) return;
            if (autoUpdateMode == AutoUpdateMode.Manual)
            {
                StopAutoUpdateTimers();
                return;
            }
            if (periodicUpdateTimer == null)
            {
                periodicUpdateTimer = new Timer { Interval = 4 * 60 * 60 * 1000 }; // 4 hours periodic check
                periodicUpdateTimer.Tick += async delegate
                {
                    if (!IsDisposed && !updateBusy && autoUpdateMode != AutoUpdateMode.Manual)
                        await CheckForUpdatesAsync(true);
                };
                periodicUpdateTimer.Start();
            }
            if (autoUpdateMode != AutoUpdateMode.AutoInstallWhenIdle && autoApplyIdleTimer != null)
            {
                autoApplyIdleTimer.Stop();
                autoApplyIdleTimer.Dispose();
                autoApplyIdleTimer = null;
            }
        }

        private void StopAutoUpdateTimers()
        {
            if (periodicUpdateTimer != null)
            {
                try { periodicUpdateTimer.Stop(); periodicUpdateTimer.Dispose(); } catch { }
                periodicUpdateTimer = null;
            }
            if (autoApplyIdleTimer != null)
            {
                try { autoApplyIdleTimer.Stop(); autoApplyIdleTimer.Dispose(); } catch { }
                autoApplyIdleTimer = null;
            }
        }

        private void EnsureAutoApplyIdleTimerStarted()
        {
            if (isHeadlessSelfTest || IsDisposed || autoUpdateMode != AutoUpdateMode.AutoInstallWhenIdle) return;
            if (pendingUpdate == null || !pendingUpdate.HasUpdate || string.IsNullOrEmpty(stagedUpdatePath)) return;
            if (!AppUpdater.CanAutoInstallSilently(pendingUpdate)) return;
            if (AppUpdater.WasAutoApplyRecentlyAttempted(pendingUpdate.ReleaseTag)) return;

            autoApplyIdleTicks = 0;
            if (autoApplyIdleTimer == null)
            {
                autoApplyIdleTimer = new Timer { Interval = 15000 };
                autoApplyIdleTimer.Tick += delegate { OnAutoApplyIdleCheckTick(); };
                autoApplyIdleTimer.Start();
            }
        }

        private void OnAutoApplyIdleCheckTick()
        {
            if (IsDisposed || autoUpdateMode != AutoUpdateMode.AutoInstallWhenIdle || updateBusy)
            {
                if (autoApplyIdleTimer != null) { autoApplyIdleTimer.Stop(); autoApplyIdleTimer.Dispose(); autoApplyIdleTimer = null; }
                return;
            }
            if (pendingUpdate == null || !pendingUpdate.HasUpdate || string.IsNullOrEmpty(stagedUpdatePath) || !File.Exists(stagedUpdatePath))
            {
                if (autoApplyIdleTimer != null) { autoApplyIdleTimer.Stop(); autoApplyIdleTimer.Dispose(); autoApplyIdleTimer = null; }
                return;
            }
            bool beingControlled = hostCurrentlyControlled || (boboHostServer != null && boboHostServer.HasActiveRemoteSession);
            bool defer = AppUpdater.ShouldDeferAutoInstall(IsActivelyControlling(), beingControlled, fileTransferBusy, !string.IsNullOrEmpty(localPairPin));
            if (defer || Form.ActiveForm != null && Form.ActiveForm != this)
            {
                autoApplyIdleTicks = 0;
                return;
            }
            autoApplyIdleTicks++;
            // Wait 2 consecutive quiet 15s ticks (30s idle with zero active sessions) before silent hot-swap restart
            if (autoApplyIdleTicks >= 2 && AppUpdater.CanAutoInstallSilently(pendingUpdate)
                && !AppUpdater.WasAutoApplyRecentlyAttempted(pendingUpdate.ReleaseTag))
            {
                if (autoApplyIdleTimer != null) { autoApplyIdleTimer.Stop(); autoApplyIdleTimer.Dispose(); autoApplyIdleTimer = null; }
                AppUpdater.RecordAutoApplyAttempt(pendingUpdate.ReleaseTag);
                ApplyStagedUpdateAndRestart(pendingUpdate, stagedUpdatePath);
            }
        }

        private void SetUpdateProgressBarVisible(bool show, int percent = 0, bool indeterminate = false, Theme.PillTone tone = Theme.PillTone.Info)
        {
            if (updateProgressBar == null || updateCenterLayout == null || updateProgressRowIndex < 0) return;
            updateProgressBar.SetState(percent, indeterminate, tone);
            bool visChanged = updateProgressBar.Visible != show;
            updateProgressBar.Visible = show;
            float targetH = show ? DevicePixels(18) : 0f;
            if (visChanged || Math.Abs(updateCenterLayout.RowStyles[updateProgressRowIndex].Height - targetH) > 0.5f)
            {
                updateCenterLayout.RowStyles[updateProgressRowIndex].Height = targetH;
                RecalculateSettingsDeskHeight();
            }
        }

        private void SyncTopUpdatePillVisibility()
        {
            if (topUpdatePillBtn == null || topBarGrid == null || topUpdateCol < 0 || topUpdateGapCol < 0) return;
            bool hasReady = pendingUpdate != null && pendingUpdate.HasUpdate && !string.IsNullOrEmpty(stagedUpdatePath) && File.Exists(stagedUpdatePath);
            bool hasAvail = pendingUpdate != null && pendingUpdate.HasUpdate && !hasReady;
            bool show = hasReady || hasAvail;

            if (hasReady)
            {
                topUpdatePillBtn.Text = "重启升级 " + pendingUpdate.ReleaseTag;
                Theme.ChangeStyle(topUpdatePillBtn, Theme.ButtonStyle.Primary);
                Theme.ChangeGlyph(topUpdatePillBtn, Theme.Glyph.Refresh);
            }
            else if (hasAvail)
            {
                topUpdatePillBtn.Text = updateStage == AutoUpdateStage.Downloading
                    ? "正在下载…"
                    : ("新版本 " + pendingUpdate.ReleaseTag);
                Theme.ChangeStyle(topUpdatePillBtn, Theme.ButtonStyle.AccentSoft);
                Theme.ChangeGlyph(topUpdatePillBtn, Theme.Glyph.CloudDownload);
            }

            if (studioTopNav != null)
                studioTopNav.SetItemBadgeDot(2, show, hasReady ? Theme.SuccessDot : Theme.WarningDot);
            if (settingsCategoryButtons[0] != null)
                Theme.SetIndicatorDot(settingsCategoryButtons[0], show, hasReady ? Theme.SuccessDot : Theme.WarningDot);
            if (topMenuBtn != null)
                Theme.SetIndicatorDot(topMenuBtn, show, hasReady ? Theme.SuccessDot : Theme.Accent);

            float scale = CurrentDpiScale();
            float targetW = show ? (float)Math.Round((hasReady ? 136f : 122f) * scale) : 0f;
            float targetGap = show ? (float)Math.Round(6f * scale) : 0f;
            if (topUpdatePillBtn.Visible != show || Math.Abs(topBarGrid.ColumnStyles[topUpdateCol].Width - targetW) > 1f)
            {
                topBarGrid.SuspendLayout();
                topUpdatePillBtn.Visible = show;
                topBarGrid.ColumnStyles[topUpdateCol].Width = targetW;
                topBarGrid.ColumnStyles[topUpdateGapCol].Width = targetGap;
                topBarGrid.ResumeLayout(true);
            }
        }

        private void SyncUpdateCenterVisualState()
        {
            if (updateCenterBadge == null || updateActionButton == null) return;
            bool hasUpd = pendingUpdate != null && pendingUpdate.HasUpdate;
            bool hasStaged = hasUpd && !string.IsNullOrEmpty(stagedUpdatePath) && File.Exists(stagedUpdatePath);

            if (updateMetaFooterLabel != null)
            {
                string checkDesc = AppUpdater.FormatRelativeCheckTime(lastUpdateCheckUtc);
                string kindDesc = hasUpd && pendingUpdate.AssetSizeBytes > 0
                    ? (" · " + (pendingUpdate.PackageKind == UpdatePackageKind.LightZip ? "轻量热更 " : "完整安装包 ") + AppUpdater.FormatSizeText(pendingUpdate.AssetSizeBytes))
                    : "";
                updateMetaFooterLabel.Text = "校验通道：GitHub Releases · SHA-256 强校验" + kindDesc + " · " + checkDesc;
            }

            switch (updateStage)
            {
                case AutoUpdateStage.Checking:
                    updateCenterBadge.UpdateStatus("检查中…", Theme.PillTone.Info);
                    updateActionButton.Enabled = false;
                    updateActionButton.Text = "检查中…";
                    Theme.ChangeStyle(updateActionButton, Theme.ButtonStyle.Secondary);
                    if (updateSecondaryButton != null) updateSecondaryButton.Visible = false;
                    SetUpdateProgressBarVisible(true, 40, true, Theme.PillTone.Info);
                    break;
                case AutoUpdateStage.Downloading:
                case AutoUpdateStage.Verifying:
                    updateCenterBadge.UpdateStatus(updateStage == AutoUpdateStage.Verifying ? "校验中…" : "下载中", Theme.PillTone.Info);
                    updateActionButton.Enabled = false;
                    Theme.ChangeStyle(updateActionButton, Theme.ButtonStyle.Secondary);
                    if (updateSecondaryButton != null)
                    {
                        updateSecondaryButton.Text = "取消下载";
                        Theme.ChangeGlyph(updateSecondaryButton, Theme.Glyph.Close);
                        updateSecondaryButton.Visible = true;
                        updateSecondaryButton.Enabled = true;
                    }
                    break;
                case AutoUpdateStage.ReadyToRestart:
                    updateCenterBadge.UpdateStatus("已就绪 · 待重启", Theme.PillTone.Success);
                    if (updateCenterIcon != null) updateCenterIcon.SetColors(Theme.SuccessLight, Theme.Success);
                    updateActionButton.Enabled = true;
                    updateActionButton.Text = "立即重启升级";
                    Theme.ChangeStyle(updateActionButton, Theme.ButtonStyle.Primary);
                    Theme.ChangeGlyph(updateActionButton, Theme.Glyph.Refresh);
                    if (updateSecondaryButton != null)
                    {
                        updateSecondaryButton.Text = "更新日志";
                        Theme.ChangeGlyph(updateSecondaryButton, Theme.Glyph.Info);
                        updateSecondaryButton.Visible = hasUpd;
                        updateSecondaryButton.Enabled = true;
                    }
                    SetUpdateProgressBarVisible(true, 100, false, Theme.PillTone.Success);
                    break;
                case AutoUpdateStage.Available:
                    updateCenterBadge.UpdateStatus("发现 " + (hasUpd ? pendingUpdate.ReleaseTag : "新版本"), Theme.PillTone.Warning);
                    if (updateCenterIcon != null) updateCenterIcon.SetColors(Theme.WarningLight, Theme.Warning);
                    updateActionButton.Enabled = true;
                    updateActionButton.Text = hasUpd && pendingUpdate.PackageKind != UpdatePackageKind.None
                        ? ("立即更新 " + pendingUpdate.ReleaseTag)
                        : "打开发布页";
                    Theme.ChangeStyle(updateActionButton, Theme.ButtonStyle.Primary);
                    Theme.ChangeGlyph(updateActionButton, Theme.Glyph.CloudDownload);
                    if (updateSecondaryButton != null)
                    {
                        updateSecondaryButton.Text = "更新日志";
                        Theme.ChangeGlyph(updateSecondaryButton, Theme.Glyph.Info);
                        updateSecondaryButton.Visible = hasUpd;
                        updateSecondaryButton.Enabled = true;
                    }
                    SetUpdateProgressBarVisible(false);
                    break;
                case AutoUpdateStage.UpToDate:
                    updateCenterBadge.UpdateStatus("已是最新", Theme.PillTone.Success);
                    if (updateCenterIcon != null) updateCenterIcon.SetColors(Theme.SuccessLight, Theme.Success);
                    updateActionButton.Enabled = true;
                    updateActionButton.Text = "检查更新";
                    Theme.ChangeStyle(updateActionButton, Theme.ButtonStyle.Secondary);
                    Theme.ChangeGlyph(updateActionButton, Theme.Glyph.Refresh);
                    if (updateSecondaryButton != null) updateSecondaryButton.Visible = false;
                    SetUpdateProgressBarVisible(false);
                    break;
                case AutoUpdateStage.Error:
                    updateCenterBadge.UpdateStatus("检查/更新异常", Theme.PillTone.Warning);
                    if (updateCenterIcon != null) updateCenterIcon.SetColors(Theme.WarningLight, Theme.Warning);
                    updateActionButton.Enabled = true;
                    updateActionButton.Text = hasUpd ? "重试更新" : "重新检查";
                    Theme.ChangeStyle(updateActionButton, Theme.ButtonStyle.AccentSoft);
                    Theme.ChangeGlyph(updateActionButton, Theme.Glyph.Refresh);
                    if (updateSecondaryButton != null) updateSecondaryButton.Visible = false;
                    SetUpdateProgressBarVisible(false);
                    break;
                default:
                    string idleBadge = autoUpdateMode == AutoUpdateMode.Manual ? "手动检查"
                        : (autoUpdateMode == AutoUpdateMode.AutoInstallWhenIdle ? "静默自动更新" : "自动更新已开启");
                    updateCenterBadge.UpdateStatus(idleBadge, autoUpdateMode == AutoUpdateMode.Manual ? Theme.PillTone.Neutral : Theme.PillTone.Success);
                    if (updateCenterIcon != null) updateCenterIcon.SetColors(Theme.SurfaceSubtle, Theme.Accent);
                    updateActionButton.Enabled = true;
                    updateActionButton.Text = hasStaged ? "立即重启升级" : "检查更新";
                    Theme.ChangeStyle(updateActionButton, hasStaged ? Theme.ButtonStyle.Primary : Theme.ButtonStyle.AccentSoft);
                    Theme.ChangeGlyph(updateActionButton, hasStaged ? Theme.Glyph.Refresh : Theme.Glyph.CloudDownload);
                    if (updateSecondaryButton != null) updateSecondaryButton.Visible = false;
                    SetUpdateProgressBarVisible(false);
                    break;
            }
            SyncTopUpdatePillVisibility();
            SyncUpdateSecondaryButtonColumn();
        }

        private void SyncUpdateSecondaryButtonColumn()
        {
            if (updateTopRowGrid == null || updateSecondaryButton == null || updateSecondaryCol < 0 || updateSecondaryGapCol < 0) return;
            bool show = updateSecondaryButton.Visible;
            float scale = CurrentDpiScale();
            float colW = show ? (float)Math.Round(98f * scale) : 0f;
            float gapW = show ? (float)Math.Round(8f * scale) : 0f;
            if (Math.Abs(updateTopRowGrid.ColumnStyles[updateSecondaryCol].Width - colW) > 1f
                || Math.Abs(updateTopRowGrid.ColumnStyles[updateSecondaryGapCol].Width - gapW) > 1f)
            {
                updateTopRowGrid.SuspendLayout();
                updateTopRowGrid.ColumnStyles[updateSecondaryCol].Width = colW;
                updateTopRowGrid.ColumnStyles[updateSecondaryGapCol].Width = gapW;
                updateTopRowGrid.ResumeLayout(true);
            }
        }

        private void HandleUpdateSecondaryClick()
        {
            if (updateStage == AutoUpdateStage.Downloading || updateStage == AutoUpdateStage.Verifying)
            {
                if (updateCts != null)
                {
                    try { updateCts.Cancel(); } catch { }
                }
                return;
            }
            if (pendingUpdate != null && pendingUpdate.HasUpdate)
                ShowReleaseNotesDialog(pendingUpdate);
        }

        private void ShowReleaseNotesDialog(UpdateCheckResult update)
        {
            if (update == null) return;
            DialogResult res = ShowScaledDialog("新版本说明 · " + update.ReleaseTag, 520, 344, delegate(Theme.UnifiedDialogForm dlg, TableLayoutPanel root)
            {
                root.Padding = new Padding(22, 18, 22, 18);

                string kind = update.PackageKind == UpdatePackageKind.LightZip ? "轻量增量包（免重装秒级热更）"
                    : (update.PackageKind == UpdatePackageKind.FullSetup ? "完整安装包（保留本地配对）" : "GitHub Releases 页面下载");
                string meta = "当前 v" + update.CurrentVersion + "  →  最新 " + update.ReleaseTag
                    + "  ·  " + kind
                    + (update.AssetSizeBytes > 0 ? ("  ·  " + AppUpdater.FormatSizeText(update.AssetSizeBytes)) : "");
                Theme.Row(root, 24, Theme.Text(meta, Theme.TextSize.Small, Theme.Muted));
                Theme.Row(root, 10);

                string notes = !string.IsNullOrWhiteSpace(update.ReleaseNotesFull)
                    ? update.ReleaseNotesFull
                    : (!string.IsNullOrWhiteSpace(update.ReleaseNotesSummary) ? update.ReleaseNotesSummary : "该发行版包含稳定性与体验优化，点击下方按钮可安全校验并升级。");

                var box = new TextBox
                {
                    Multiline = true,
                    ReadOnly = true,
                    ScrollBars = ScrollBars.Vertical,
                    BorderStyle = BorderStyle.None,
                    BackColor = Theme.SurfaceSubtle,
                    ForeColor = Theme.BodyInk,
                    Font = Theme.GetFont(Theme.TextSize.Small),
                    Text = notes,
                    Dock = DockStyle.Fill,
                    Margin = Padding.Empty
                };
                var notesCard = new Theme.Card { Padding = new Padding(14, 12, 14, 12), BackColor = Theme.SurfaceSubtle };
                notesCard.Controls.Add(box);
                Theme.Row(root, 184, notesCard);
                Theme.Row(root, 14);

                var footer = Theme.Grid(6);
                Theme.FillColumn(footer);
                Theme.FixedColumn(footer, 114);
                Theme.FixedColumn(footer, 8);
                Theme.FixedColumn(footer, 126);
                Theme.FixedColumn(footer, 8);
                Theme.FixedColumn(footer, 82);

                var webBtn = Theme.Action("打开发布页", Theme.ButtonStyle.Secondary);
                webBtn.Click += delegate { OpenExternalUrl(update.ReleasePageUrl ?? AppUpdater.ReleasesWebUrl, "已打开 GitHub Releases 发布页面。"); };

                bool ready = !string.IsNullOrEmpty(stagedUpdatePath) && File.Exists(stagedUpdatePath);
                var goBtn = Theme.Action(ready ? "立即重启升级" : "立即下载更新", Theme.ButtonStyle.Primary, ready ? Theme.Glyph.Refresh : Theme.Glyph.CloudDownload);
                goBtn.Click += delegate { dlg.DialogResult = DialogResult.Yes; dlg.Close(); };

                var closeBtn = Theme.Action("关闭", Theme.ButtonStyle.Secondary);
                closeBtn.Click += delegate { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); };

                Theme.Row(footer, 36, null, webBtn, null, goBtn, null, closeBtn);
                Theme.Row(root, 36, footer);
                dlg.AcceptButton = goBtn;
                dlg.CancelButton = closeBtn;
            });

            if (res == DialogResult.Yes)
            {
                var _ = HandleUpdateButtonClickAsync();
            }
        }

        private async System.Threading.Tasks.Task HandleTopUpdatePillClickAsync()
        {
            if (pendingUpdate != null && pendingUpdate.HasUpdate && !string.IsNullOrEmpty(stagedUpdatePath) && File.Exists(stagedUpdatePath))
            {
                ApplyStagedUpdateAndRestart(pendingUpdate, stagedUpdatePath);
                return;
            }
            ShowPage(SettingsPage);
            SelectSettingsTab(0);
            await HandleUpdateButtonClickAsync();
        }

        private async System.Threading.Tasks.Task CheckForUpdatesAsync(bool silent)
        {
            if (updateBusy || IsDisposed) return;
            updateBusy = true;
            if (!silent)
            {
                updateStage = AutoUpdateStage.Checking;
                if (updateCenterDetailLabel != null)
                    updateCenterDetailLabel.Text = "正在连接 GitHub Releases 检查最新版本与 SHA-256 校验清单…";
                SyncUpdateCenterVisualState();
                ShowSettingsBanner("正在检查最新版本…", Theme.PillTone.Info);
            }

            UpdateCheckResult res = null;
            try
            {
                res = await AppUpdater.CheckForUpdateAsync();
            }
            catch (Exception ex)
            {
                res = new UpdateCheckResult { CurrentVersion = AppUpdater.CurrentVersion, Error = ex.Message };
            }
            finally
            {
                updateBusy = false;
            }

            if (IsDisposed) return;
            lastUpdateCheckUtc = DateTime.UtcNow;

            if (res == null || !res.Checked)
            {
                if (!silent)
                {
                    updateStage = AutoUpdateStage.Error;
                    string err = (res != null && !string.IsNullOrEmpty(res.Error)) ? res.Error : "检查更新失败，请稍后重试。";
                    if (updateCenterDetailLabel != null) updateCenterDetailLabel.Text = err;
                    ShowSettingsBanner(err, Theme.PillTone.Warning);
                    SyncUpdateCenterVisualState();
                }
                else
                {
                    SyncUpdateCenterVisualState();
                }
                return;
            }

            if (res.HasUpdate)
            {
                pendingUpdate = res;
                string cachedPath = await System.Threading.Tasks.Task.Run(delegate { return AppUpdater.GetCachedVerifiedPackagePath(res); });
                if (IsDisposed) return;

                if (!string.IsNullOrEmpty(cachedPath))
                {
                    stagedUpdatePath = cachedPath;
                    updateStage = AutoUpdateStage.ReadyToRestart;
                    if (updateCenterDetailLabel != null)
                        updateCenterDetailLabel.Text = "新版本 " + res.ReleaseTag + " 已完成下载与 SHA-256 校验，点击「立即重启升级」秒级生效。";
                    SyncUpdateCenterVisualState();
                    string readyMsg = "新版本 " + res.ReleaseTag + " 已在后台下载校验完毕，点顶栏「重启升级」即可秒级更新。";
                    ShowSettingsBanner(readyMsg, Theme.PillTone.Success);
                    if (silent) SetDeviceBanner(readyMsg, Theme.PillTone.Success);
                    if (autoUpdateMode == AutoUpdateMode.AutoInstallWhenIdle) EnsureAutoApplyIdleTimerStarted();
                    return;
                }

                stagedUpdatePath = "";
                updateStage = AutoUpdateStage.Available;
                string kindText = res.PackageKind == UpdatePackageKind.LightZip
                    ? "轻量增量包，秒级更新"
                    : (res.PackageKind == UpdatePackageKind.FullSetup ? "完整覆盖包，保留本地配对" : "需前往 Releases 页面下载");
                string desc = "发现新版本 " + res.ReleaseTag + "（" + kindText + "）"
                    + (string.IsNullOrEmpty(res.ReleaseNotesSummary) ? "" : "：" + res.ReleaseNotesSummary);
                if (updateCenterDetailLabel != null) updateCenterDetailLabel.Text = desc;
                SyncUpdateCenterVisualState();

                bool shouldAutoStage = (autoUpdateMode == AutoUpdateMode.AutoDownload || autoUpdateMode == AutoUpdateMode.AutoInstallWhenIdle)
                    && res.PackageKind != UpdatePackageKind.None;
                if (shouldAutoStage)
                {
                    await StageUpdateInBackgroundAsync(res);
                }
                else
                {
                    string banner = "发现新版本 " + res.ReleaseTag + "（当前 v" + res.CurrentVersion + "），可点击顶栏或「偏好设置 → 常规与更新」一键升级。";
                    ShowSettingsBanner(banner, Theme.PillTone.Info);
                    if (silent) SetDeviceBanner(banner, Theme.PillTone.Info);
                }
            }
            else
            {
                pendingUpdate = null;
                stagedUpdatePath = "";
                updateStage = AutoUpdateStage.UpToDate;
                string upToDate = "当前已是最新版本 v" + res.CurrentVersion + "（最新发行版 " + res.ReleaseTag + "）";
                if (updateCenterDetailLabel != null) updateCenterDetailLabel.Text = upToDate;
                SyncUpdateCenterVisualState();
                if (!silent) ShowSettingsBanner(upToDate, Theme.PillTone.Success);
            }
        }

        private async System.Threading.Tasks.Task StageUpdateInBackgroundAsync(UpdateCheckResult update)
        {
            if (updateBusy || update == null || IsDisposed || update.PackageKind == UpdatePackageKind.None) return;
            updateBusy = true;
            updateStage = AutoUpdateStage.Downloading;
            if (updateCts != null)
            {
                try { updateCts.Cancel(); updateCts.Dispose(); } catch { }
            }
            updateCts = new System.Threading.CancellationTokenSource();

            if (updateActionButton != null) updateActionButton.Text = "后台下载 0%";
            if (updateCenterDetailLabel != null)
                updateCenterDetailLabel.Text = "正在后台静默下载 " + update.ReleaseTag + "（完成后自动校验 SHA-256）…";
            SetUpdateProgressBarVisible(true, 0, false, Theme.PillTone.Info);
            SyncUpdateCenterVisualState();

            try
            {
                string path = await AppUpdater.DownloadAndVerifyDetailedAsync(update, delegate(UpdateDownloadProgress p)
                {
                    if (IsDisposed || !IsHandleCreated || p == null) return;
                    SafeBeginInvoke(delegate
                    {
                        if (IsDisposed) return;
                        if (p.Percent >= 99 && p.IsIndeterminate)
                            updateStage = AutoUpdateStage.Verifying;
                        if (updateActionButton != null)
                            updateActionButton.Text = p.Percent >= 100 ? "校验完成" : ("下载中 " + p.Percent + "%");
                        if (updateCenterDetailLabel != null && !string.IsNullOrEmpty(p.StageText))
                            updateCenterDetailLabel.Text = p.StageText;
                        SetUpdateProgressBarVisible(true, p.Percent, p.IsIndeterminate, Theme.PillTone.Info);
                    });
                }, updateCts.Token);

                if (IsDisposed) return;
                stagedUpdatePath = path;
                updateBusy = false;
                updateStage = AutoUpdateStage.ReadyToRestart;
                if (updateCenterDetailLabel != null)
                    updateCenterDetailLabel.Text = "新版本 " + update.ReleaseTag + " 已下载并校验通过！点击「立即重启升级」秒级生效，绝不打断进行中的远控。";
                SyncUpdateCenterVisualState();

                string msg = "新版本 " + update.ReleaseTag + " 已在后台自动准备就绪，点顶栏「重启升级」即可完成更新。";
                ShowSettingsBanner(msg, Theme.PillTone.Success);
                SetDeviceBanner(msg, Theme.PillTone.Success);
                if (autoUpdateMode == AutoUpdateMode.AutoInstallWhenIdle)
                    EnsureAutoApplyIdleTimerStarted();
            }
            catch (OperationCanceledException)
            {
                updateBusy = false;
                if (IsDisposed) return;
                updateStage = AutoUpdateStage.Available;
                if (updateCenterDetailLabel != null)
                    updateCenterDetailLabel.Text = "已取消后台下载，随时可点击「立即更新」重新获取 " + update.ReleaseTag + "。";
                SyncUpdateCenterVisualState();
            }
            catch (Exception ex)
            {
                updateBusy = false;
                if (IsDisposed) return;
                updateStage = AutoUpdateStage.Error;
                string err = "自动下载新版本失败：" + ex.Message;
                if (updateCenterDetailLabel != null) updateCenterDetailLabel.Text = err;
                SyncUpdateCenterVisualState();
                ShowSettingsBanner(err, Theme.PillTone.Warning);
            }
        }

        private async System.Threading.Tasks.Task HandleUpdateButtonClickAsync()
        {
            if (updateBusy || IsDisposed) return;
            if (pendingUpdate != null && pendingUpdate.HasUpdate && !string.IsNullOrEmpty(stagedUpdatePath) && File.Exists(stagedUpdatePath))
            {
                ApplyStagedUpdateAndRestart(pendingUpdate, stagedUpdatePath);
                return;
            }
            if (pendingUpdate == null || !pendingUpdate.HasUpdate)
            {
                await CheckForUpdatesAsync(false);
                if (pendingUpdate == null || !pendingUpdate.HasUpdate || IsDisposed) return;
                if (!string.IsNullOrEmpty(stagedUpdatePath) && File.Exists(stagedUpdatePath))
                    return;
            }
            if (pendingUpdate.PackageKind == UpdatePackageKind.None)
            {
                OpenExternalUrl(pendingUpdate.ReleasePageUrl ?? AppUpdater.ReleasesWebUrl, "已打开 GitHub Releases 下载页面。");
                return;
            }
            await StartDownloadAndInstallUpdateAsync(pendingUpdate);
        }

        private async System.Threading.Tasks.Task StartDownloadAndInstallUpdateAsync(UpdateCheckResult update)
        {
            if (updateBusy || update == null || IsDisposed) return;
            updateBusy = true;
            updateStage = AutoUpdateStage.Downloading;
            if (updateCts != null)
            {
                try { updateCts.Cancel(); updateCts.Dispose(); } catch { }
            }
            updateCts = new System.Threading.CancellationTokenSource();

            if (updateActionButton != null) updateActionButton.Text = "下载中 0%";
            if (updateCenterDetailLabel != null)
                updateCenterDetailLabel.Text = "正在下载 " + update.ReleaseTag + "（将自动校验 SHA-256）…";
            SetUpdateProgressBarVisible(true, 0, false, Theme.PillTone.Info);
            SyncUpdateCenterVisualState();
            ShowSettingsBanner("正在下载新版本 " + update.ReleaseTag + "…", Theme.PillTone.Info);

            try
            {
                string downloadedPath = await AppUpdater.DownloadAndVerifyDetailedAsync(update, delegate(UpdateDownloadProgress p)
                {
                    if (IsDisposed || !IsHandleCreated || p == null) return;
                    SafeBeginInvoke(delegate
                    {
                        if (IsDisposed) return;
                        if (p.Percent >= 99 && p.IsIndeterminate)
                            updateStage = AutoUpdateStage.Verifying;
                        if (updateActionButton != null)
                            updateActionButton.Text = p.Percent >= 100 ? "正在安装…" : ("下载中 " + p.Percent + "%");
                        if (updateCenterDetailLabel != null && !string.IsNullOrEmpty(p.StageText))
                            updateCenterDetailLabel.Text = p.StageText;
                        SetUpdateProgressBarVisible(true, p.Percent, p.IsIndeterminate, Theme.PillTone.Info);
                    });
                }, updateCts.Token);

                if (IsDisposed) return;
                stagedUpdatePath = downloadedPath;
                updateBusy = false;
                ApplyStagedUpdateAndRestart(update, downloadedPath);
            }
            catch (OperationCanceledException)
            {
                updateBusy = false;
                if (IsDisposed) return;
                updateStage = AutoUpdateStage.Available;
                if (updateCenterDetailLabel != null)
                    updateCenterDetailLabel.Text = "已取消下载，点击「立即更新」可随时重试。";
                SyncUpdateCenterVisualState();
            }
            catch (Exception ex)
            {
                updateBusy = false;
                if (IsDisposed) return;
                updateStage = AutoUpdateStage.Error;
                string err = "自动更新失败：" + ex.Message;
                if (updateCenterDetailLabel != null) updateCenterDetailLabel.Text = err;
                SyncUpdateCenterVisualState();
                ShowSettingsBanner(err, Theme.PillTone.Alert);
            }
        }

        private void ApplyStagedUpdateAndRestart(UpdateCheckResult update, string downloadedPath)
        {
            if (IsDisposed || update == null || string.IsNullOrEmpty(downloadedPath)) return;
            updateStage = AutoUpdateStage.Installing;
            if (updateCenterDetailLabel != null) updateCenterDetailLabel.Text = "校验通过，正在关闭旧进程并启动新版热更…";
            TeardownRemoteSessionsOnExit();
            string launchErr;
            if (!AppUpdater.TryLaunchDownloadedUpdate(update, downloadedPath, out launchErr))
            {
                remoteSessionsTornDown = false;
                EnsureBoBoHostServerStarted();
                updateStage = AutoUpdateStage.Error;
                if (updateCenterDetailLabel != null) updateCenterDetailLabel.Text = launchErr;
                SyncUpdateCenterVisualState();
                ShowSettingsBanner(launchErr, Theme.PillTone.Alert);
                return;
            }
            ShowSettingsBanner("校验通过，正在重启并完成自动更新…", Theme.PillTone.Success);
            forceExit = true;
            Close();
        }

        private sealed class BrandLogoPreviewBox : Control
        {
            internal BrandLogoPreviewBox()
            {
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                BackColor = Theme.Workspace;
                DoubleBuffered = true;
                ResizeRedraw = true;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(Theme.Workspace);
                float side = Math.Min(Width, Height) - 2f;
                if (side < 8f) return;
                Theme.DrawBrandCatCutout(e.Graphics, new RectangleF((Width - side) * 0.5f, (Height - side) * 0.5f, side, side), false, true);
            }
        }

        internal void StartOnboardingTour(bool markCompleteOnExit)
        {
            if (IsDisposed || !Visible) return;
            if (activeOnboardingTour != null && !activeOnboardingTour.IsDisposed)
            {
                try { activeOnboardingTour.Activate(); }
                catch { }
                return;
            }

            var steps = BuildOnboardingSteps();
            activeOnboardingTour = new OnboardingOverlayForm(this, steps, markCompleteOnExit, delegate
            {
                activeOnboardingTour = null;
                if (!IsDisposed)
                {
                    ShowPage(AllDevicesPage);
                    ResetPageScroll(AllDevicesPage);
                }
            });
            activeOnboardingTour.StartTour();
        }

        private void ResetPageScroll(int pageIndex)
        {
            if (pageIndex == SettingsPage && settingsViewport != null)
            {
                settingsViewport.ResetScroll();
                return;
            }
            if (pageIndex < 0 || pageIndex >= pages.Length) return;
            var vp = pages[pageIndex] as Theme.SlimScrollViewport;
            if (vp != null) vp.ResetScroll();
        }

        private Rectangle GetClientRectForControl(Control control)
        {
            if (control == null || control.IsDisposed || !control.Visible)
                return Rectangle.Empty;
            if (!control.IsHandleCreated)
            {
                try { control.CreateControl(); }
                catch { return Rectangle.Empty; }
            }
            if (!control.IsHandleCreated) return Rectangle.Empty;
            Point topLeft = PointToClient(control.PointToScreen(Point.Empty));
            var rect = new Rectangle(topLeft.X, topLeft.Y, control.Width, control.Height);
            if (workspaceFrame != null && !workspaceFrame.IsDisposed && workspaceFrame.IsHandleCreated && IsDescendantOf(control, workspaceFrame))
            {
                Point wsTopLeft = PointToClient(workspaceFrame.PointToScreen(Point.Empty));
                var wsRect = new Rectangle(wsTopLeft.X, wsTopLeft.Y, workspaceFrame.Width, workspaceFrame.Height);
                rect = Rectangle.Intersect(rect, wsRect);
            }
            return rect;
        }

        private static bool IsDescendantOf(Control child, Control ancestor)
        {
            for (Control cur = child; cur != null; cur = cur.Parent)
                if (cur == ancestor) return true;
            return false;
        }

        private Rectangle GetClientRectForSpan(Control first, Control last)
        {
            Rectangle r1 = GetClientRectForControl(first);
            Rectangle r2 = GetClientRectForControl(last);
            if (r1.IsEmpty) return r2;
            if (r2.IsEmpty) return r1;
            return Rectangle.Union(r1, r2);
        }

        private System.Collections.Generic.List<OnboardingStep> BuildOnboardingSteps()
        {
            return new System.Collections.Generic.List<OnboardingStep>
            {
                new OnboardingStep
                {
                    Title = "全新极简顶栏 · 三区直达",
                    Description = "顶部居中胶囊将全部功能精简为「工作台」「互助连控」「偏好设置」三大空间，右侧胶囊直接展示本机 9 位设备码（点击即复制）与防窥快捷开关。",
                    Tip = "支持 Ctrl+1 / Ctrl+2 / Ctrl+3 秒切空间，Ctrl+K 直接聚焦极速连控栏。",
                    PaddingPx = 4,
                    Prepare = delegate
                    {
                        ShowPage(AllDevicesPage);
                        ResetPageScroll(AllDevicesPage);
                    },
                    ResolveTargetClientRect = delegate { return GetClientRectForControl(studioTopNav); }
                },
                new OnboardingStep
                {
                    Title = "全宽设备工作台 · 极速直连与筛选",
                    Description = "顶部的极速直连条支持直接粘贴邀请口令或输入 9 位设备码回车连控；下方可通过「全部 / 在线 / 收藏 / 电脑 / 移动」胶囊与实时搜索秒找设备。",
                    Tip = "每张设备卡片都支持一键收藏、直达传文件与一键连控，同机多通道自动去重。",
                    PaddingPx = 6,
                    Prepare = delegate
                    {
                        ShowPage(AllDevicesPage);
                        ResetPageScroll(AllDevicesPage);
                    },
                    ResolveTargetClientRect = delegate
                    {
                        Rectangle r = GetClientRectForControl(peerListHost);
                        return !r.IsEmpty ? r : GetClientRectForControl(devicesGuideCard);
                    }
                },
                new OnboardingStep
                {
                    Title = "互助连控 · 左右对称协同空间",
                    Description = "左侧「邀请对方连我」以四格独立数字方块展示 120 秒临时配对码与倒计时进度条；右侧「连接伙伴设备」支持桌面远控与 SHA-256 加密传文件。",
                    Tip = "点击 4 位方块区即可立即生成配对码，一键复制完整邀请口令发给对方。",
                    PaddingPx = 6,
                    Prepare = delegate
                    {
                        ShowPage(AssistPage);
                        SelectAssistMode(0);
                        ResetPageScroll(AssistPage);
                    },
                    ResolveTargetClientRect = delegate
                    {
                        return GetClientRectForControl(assistCardsHost ?? assistLocalCard ?? assistPartnerCard);
                    }
                },
                new OnboardingStep
                {
                    Title = "智能自动更新中心",
                    Description = "在「偏好设置 → 常规与更新」可配置自动后台下载校验或空闲静默升级。新版本在后台通过 SHA-256 校验后，顶栏自动亮起「重启升级」，绝不打断远控。",
                    Tip = "长期无人值守被控主机推荐开启「空闲时静默自动升级」。",
                    PaddingPx = 6,
                    Prepare = delegate
                    {
                        ShowPage(SettingsPage);
                        SelectSettingsTab(0);
                        ResetPageScroll(SettingsPage);
                    },
                    ResolveTargetClientRect = delegate { return GetClientRectForControl(updateCenterCard); }
                },
                new OnboardingStep
                {
                    Title = "防窥壁纸与物理屏保护",
                    Description = "开启后被控物理屏立刻覆盖防窥壁纸，远控端依然高清可见；支持 6 套原创壁纸与自定义图片，Ctrl+Alt+Shift+P 随时紧急解除。",
                    Tip = "也可随时点击右上角小盾牌按钮一键切换防窥状态。",
                    PaddingPx = 6,
                    Prepare = delegate
                    {
                        OpenPrivacySettings();
                    },
                    ResolveTargetClientRect = delegate { return GetClientRectForControl(wallpaperCardControl); }
                },
                new OnboardingStep
                {
                    Title = "本机状态胶囊 · 一键复制与快速菜单",
                    Description = "右上角状态胶囊实时呼吸显示被控就绪态，点设备码立刻复制，点右侧箭头可查看全部局域网/跨网地址并管理被控权限。",
                    Tip = "引导完成后不再自动弹出，随时可在右上角「⋯」或「偏好设置」中重看！",
                    PaddingPx = 6,
                    Prepare = delegate
                    {
                        ShowPage(AllDevicesPage);
                        ResetPageScroll(AllDevicesPage);
                    },
                    ResolveTargetClientRect = delegate { return GetClientRectForSpan(topHostPill, topMenuBtn); }
                }
            };
        }

        private void OpenExternalUrl(string url, string statusText)
        {
            string err;
            if (Engines.TryOpenUrl(url, out err)) ShowSettingsBanner(statusText, Theme.PillTone.Success);
            else ShowSettingsBanner("无法打开浏览器：" + err, Theme.PillTone.Alert);
        }

        private delegate bool ChangeSystemToggle(bool enabled, out string error);

        private CheckBox SystemToggle(string name, bool current, ChangeSystemToggle change)
        {
            var field = BuildToggle(name, current);
            bool restoring = false;
            field.CheckedChanged += delegate
            {
                if (restoring) return;
                string error;
                if (change(field.Checked, out error))
                    ShowSettingsBanner(field.Checked ? (name + "已开启。") : (name + "已关闭。"), Theme.PillTone.Success);
                else
                {
                    restoring = true;
                    field.Checked = !field.Checked;
                    restoring = false;
                    ShowSettingsBanner(error, Theme.PillTone.Alert);
                }
            };
            return field;
        }

        private bool ChangeKeepAwake(bool enabled, out string error)
        {
            if (!WindowsSession.TryKeepAwake(enabled, out error)) return false;
            keepThisComputerAwake = enabled;
            return true;
        }

        private static CheckBox BuildToggle(string name, bool current)
        {
            return new Theme.Switch
            {
                AccessibleName = name,
                Checked = current,
                Text = name,
                Dock = DockStyle.Fill
            };
        }

        private CheckBox PreferenceToggle(string name, bool current, Action<bool> toggle)
        {
            var field = BuildToggle(name, current);
            field.CheckedChanged += delegate { toggle(field.Checked); SavePreferences(); };
            return field;
        }

        private static Label EngineAvailability(bool present)
        {
            return new Theme.Badge(present ? "已就绪" : "未找到", present);
        }

        private static string PreferencePath { get { return Path.Combine(RecentStore.DirPath, "preferences.txt"); } }

        private void LoadPreferences()
        {
            preferHevc = true;
            preferCompressedAudio = true;
            useAbsoluteMouse = true;
            minimizeToTray = false;
            allowBackgroundIncoming = false;
            autoCheckUpdates = true;
            autoUpdateMode = AutoUpdateMode.AutoDownload;
            defaultQuality = AutoQualityProfile;
            preferredConnectionRoute = BoBoRoutePreference.Auto;

            try
            {
                if (!File.Exists(PreferencePath)) return;
                string[] lines = File.ReadAllLines(PreferencePath);
                if (lines.Length > 0 && lines[0] == "v2")
                {
                    int profile;
                    if (lines.Length > 1 && int.TryParse(lines[1], out profile) && profile >= 0 && profile < QualityOptions.Length)
                        defaultQuality = profile;
                    if (lines.Length > 2) fillLastTarget = lines[2] != "0";
                    showStreamStats = ReadFlag(lines, 3, false);
                    playAudioOnHost = ReadFlag(lines, 4, false);
                    windowedStream = ReadFlag(lines, 5, false);
                    preferHevc = ReadFlag(lines, 6, true);
                    minimizeToTray = ReadFlag(lines, 10, false);
                    autoCheckUpdates = ReadFlag(lines, 11, true);
                    autoUpdateMode = autoCheckUpdates ? AutoUpdateMode.AutoDownload : AutoUpdateMode.Manual;
                    useAbsoluteMouse = ReadFlag(lines, 12, true);
                    autoRemotePrivacyOnConnect = ReadFlag(lines, 14, false);
                    lockHostOnDisconnect = ReadFlag(lines, 15, false);
                    hideFloatBallInFullscreen = ReadFlag(lines, 16, false);
                    showFloatBallInWindowed = ReadFlag(lines, 17, false);
                    bool sysKeysInit = ReadFlag(lines, 23, false);
                    sendSystemShortcuts = sysKeysInit ? ReadFlag(lines, 18, true) : true;
                    int op;
                    if (lines.Length > 19 && int.TryParse(lines[19], out op) && op >= 50 && op <= 100)
                        miniWindowOpacity = op;
                    allowIncomingControl = ReadFlag(lines, 20, true);
                    int routePref;
                    if (lines.Length > 21 && int.TryParse(lines[21], out routePref)
                        && routePref >= (int)BoBoRoutePreference.Auto
                        && routePref <= (int)BoBoRoutePreference.CustomRelayFallback)
                        preferredConnectionRoute = (BoBoRoutePreference)routePref;
                    preferCompressedAudio = ReadFlag(lines, 22, true);
                    int savedCustomBps;
                    if (lines.Length > 24 && int.TryParse(lines[24], out savedCustomBps)
                        && savedCustomBps >= 1000 && savedCustomBps <= BoBoUdpFec.MaxEncoderBitrateKbps)
                        customBitrateKbps = savedCustomBps;
                    allowRemoteFileRead = ReadFlag(lines, 25, false);
                    allowRemoteFileWrite = ReadFlag(lines, 26, false);
                    allowFullDriveBrowse = ReadFlag(lines, 27, false);
                    int uiModeVal;
                    if (lines.Length > 28 && int.TryParse(lines[28], out uiModeVal) && uiModeVal == (int)Theme.UiDesignMode.ClassicCard)
                        uiDesignMode = Theme.UiDesignMode.ClassicCard;
                    else
                        uiDesignMode = Theme.UiDesignMode.CodexInset;
                    allowBackgroundIncoming = ReadFlag(lines, 29, false);
                    int savedResMode;
                    if (lines.Length > 30 && int.TryParse(lines[30], out savedResMode) && savedResMode == (int)ControlResolutionMode.FollowLocal)
                        defaultResolutionMode = ControlResolutionMode.FollowLocal;
                    else
                        defaultResolutionMode = ControlResolutionMode.FollowHost;
                    int savedSharp;
                    if (lines.Length > 31 && int.TryParse(lines[31], out savedSharp) && savedSharp >= -1 && savedSharp <= 100)
                        streamSharpnessPreset = savedSharp;
                    autoClipboardSync = ReadFlag(lines, 32, true);
                    int savedVol;
                    if (lines.Length > 33 && int.TryParse(lines[33], out savedVol) && savedVol >= 0 && savedVol <= 100)
                        streamVolumePercent = savedVol;
                    int savedUpdMode;
                    if (lines.Length > 34 && int.TryParse(lines[34], out savedUpdMode)
                        && savedUpdMode >= (int)AutoUpdateMode.Manual && savedUpdMode <= (int)AutoUpdateMode.AutoInstallWhenIdle)
                    {
                        autoUpdateMode = (AutoUpdateMode)savedUpdMode;
                        autoCheckUpdates = autoUpdateMode != AutoUpdateMode.Manual;
                    }
                }
                else
                {
                    if (lines.Length > 1) fillLastTarget = lines[1] != "0";
                    showStreamStats = ReadFlag(lines, 2, false);
                    playAudioOnHost = ReadFlag(lines, 3, false);
                    windowedStream = ReadFlag(lines, 4, false);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static bool ReadFlag(string[] lines, int index, bool fallback)
        {
            if (lines.Length <= index) return fallback;
            return lines[index] == "1";
        }

        private static string WriteFlag(bool value) { return value ? "1" : "0"; }

        private void SavePreferences()
        {
            try
            {
                Directory.CreateDirectory(RecentStore.DirPath);
                File.WriteAllLines(PreferencePath, new[]
                {
                    "v2",
                    defaultQuality.ToString(),
                    WriteFlag(fillLastTarget),
                    WriteFlag(showStreamStats),
                    WriteFlag(playAudioOnHost),
                    WriteFlag(windowedStream),
                    WriteFlag(preferHevc),
                    "0",
                    "1",
                    "0",
                    WriteFlag(minimizeToTray),
                    WriteFlag(autoCheckUpdates),
                    WriteFlag(useAbsoluteMouse),
                    "1",
                    WriteFlag(autoRemotePrivacyOnConnect),
                    WriteFlag(lockHostOnDisconnect),
                    WriteFlag(hideFloatBallInFullscreen),
                    WriteFlag(showFloatBallInWindowed),
                    WriteFlag(sendSystemShortcuts),
                    miniWindowOpacity.ToString(),
                    WriteFlag(allowIncomingControl),
                    ((int)preferredConnectionRoute).ToString(),
                    WriteFlag(preferCompressedAudio),
                    "1",
                    customBitrateKbps.ToString(),
                    WriteFlag(allowRemoteFileRead),
                    WriteFlag(allowRemoteFileWrite),
                    WriteFlag(allowFullDriveBrowse),
                    ((int)uiDesignMode).ToString(),
                    WriteFlag(allowBackgroundIncoming),
                    ((int)defaultResolutionMode).ToString(),
                    streamSharpnessPreset.ToString(),
                    WriteFlag(autoClipboardSync),
                    streamVolumePercent.ToString(),
                    ((int)autoUpdateMode).ToString()
                });
                ShowSettingsBanner("设置已自动保存到本机。", Theme.PillTone.Success);
            }
            catch (IOException) { PreferenceError(); }
            catch (UnauthorizedAccessException) { PreferenceError(); }
        }

        private void PreferenceError()
        {
            ShowSettingsBanner("当前 Windows 用户无法写入配置文件，本次修改仅在窗口打开期间生效。", Theme.PillTone.Warning);
        }

        private void ShowSettingsBanner(string text, Theme.PillTone tone)
        {
            settingsBanner.Set(text, tone);
        }

        private void ClearRecents()
        {
            recent.RustDeskIds.Clear();
            recent.MoonlightHosts.Clear();
            remoteId.Items.Clear();
            streamHost.Items.Clear();
            remoteId.Text = "";
            streamHost.Text = "";
            try
            {
                recent.Save();
                RefreshSavedDevices();
                RefreshAssistRecentChips();
                ShowSettingsBanner("已清空本机最近连接历史。", Theme.PillTone.Success);
            }
            catch (IOException) { PreferenceError(); }
            catch (UnauthorizedAccessException) { PreferenceError(); }
        }

        private static string FormatSpacedPin(string pin)
        {
            if (string.IsNullOrEmpty(pin)) return "• • • •";
            var chars = new char[pin.Length * 2 - 1];
            for (int i = 0; i < pin.Length; i++)
            {
                chars[i * 2] = pin[i];
                if (i + 1 < pin.Length) chars[i * 2 + 1] = ' ';
            }
            return new string(chars);
        }

        private void SetHostPermissionByIndex(int index, bool value)
        {
            CheckBox settingsSw = null;
            if (index == 0)
            {
                allowIncomingControl = value;
                if (boboHostServer != null) boboHostServer.AllowIncomingControl = value;
                settingsSw = settingsIncomingSwitch;
            }
            else if (index == 1)
            {
                allowRemoteFileRead = value;
                if (boboHostServer != null) boboHostServer.AllowRemoteFileRead = value;
                settingsSw = settingsFileReadSwitch;
            }
            else if (index == 2)
            {
                allowRemoteFileWrite = value;
                if (boboHostServer != null) boboHostServer.AllowRemoteFileWrite = value;
                settingsSw = settingsFileWriteSwitch;
            }
            else if (index == 3)
            {
                allowFullDriveBrowse = value;
                if (boboHostServer != null) boboHostServer.AllowFullDriveBrowse = value;
                settingsSw = settingsFullDriveSwitch;
            }
            suppressHostPermSync = true;
            if (settingsSw != null) settingsSw.Checked = value;
            suppressHostPermSync = false;
            SavePreferences();
            if (index == 0) ApplyHostSnapshotToUi();
        }

        private void SetIncomingControlPermission(bool value) { SetHostPermissionByIndex(0, value); }

        private void TriggerCopyButtonFlash(Button btn, string restoreText)
        {
            if (btn == null || btn.IsDisposed || isHeadlessSelfTest) return;
            Theme.FlashCopiedFeedback(btn, "已复制");
        }

        private void SyncUiModeControls()
        {
            bool codex = uiDesignMode == Theme.UiDesignMode.CodexInset;
            if (settingsUiModeCombo != null)
            {
                suppressUiModeSync = true;
                settingsUiModeCombo.SelectedIndex = codex ? 0 : 1;
                suppressUiModeSync = false;
            }
        }

        internal void ToggleUiDesignMode()
        {
            Theme.UiDesignMode next = uiDesignMode == Theme.UiDesignMode.CodexInset
                ? Theme.UiDesignMode.ClassicCard
                : Theme.UiDesignMode.CodexInset;
            ApplyUiDesignMode(next, true, true);
        }

        internal void ApplyUiDesignMode(Theme.UiDesignMode nextMode, bool save, bool animate)
        {
            uiDesignMode = nextMode;
            Color prevChrome = Theme.ChromeBg;
            Color prevWorkspace = Theme.Workspace;
            Color prevPaper = Theme.Paper;
            Color prevSubtle = Theme.SurfaceSubtle;
            Color prevDivider = Theme.Divider;
            Color prevStroke = Theme.Stroke;
            Color prevStrokeStrong = Theme.StrokeStrong;
            Color prevAccent = Theme.Accent;
            Color prevMuted = Theme.Muted;
            Color prevBodyInk = Theme.BodyInk;
            Color prevCaptionInk = Theme.CaptionInk;
            Color prevInk = Theme.Ink;

            Theme.ApplyMode(nextMode);
            if (borderFrame != null) borderFrame.BackColor = Theme.WindowBorder;
            BackColor = Theme.ChromeBg;

            RefreshControlTreeTheme(this, prevChrome, prevWorkspace, prevPaper, prevSubtle, prevDivider, prevStroke, prevStrokeStrong,
                prevAccent, prevMuted, prevBodyInk, prevCaptionInk, prevInk);

            if (workspaceFrame != null) workspaceFrame.SyncModeMetrics();
            SyncUiModeControls();
            RefreshLocalPairPinDisplay();
            ApplyHostSnapshotToUi();

            if (pages != null)
            {
                for (int i = 0; i < pages.Length; i++)
                {
                    var vp = pages[i] as Theme.SlimScrollViewport;
                    if (vp == null) continue;
                    vp.BackColor = Theme.Workspace;
                    vp.RefreshLayout();
                    if (animate && vp.Visible) vp.AnimateEntrance();
                }
            }
            if (settingsViewport != null)
            {
                settingsViewport.BackColor = Theme.Workspace;
                settingsViewport.RefreshLayout();
                if (animate && settingsRootPane != null && settingsRootPane.Visible) settingsViewport.AnimateEntrance();
            }
            if (activeNativeStreamForm != null && !activeNativeStreamForm.IsDisposed)
                activeNativeStreamForm.SyncThemeMode();

            if (save) SavePreferences();
            ShowSettingsBanner(nextMode == Theme.UiDesignMode.CodexInset
                ? "已切换至暖纸墨韵 · 极简画布风格。"
                : "已切换至暖砂深炭 · 经典质感风格。", Theme.PillTone.Success);
            Invalidate(true);
            Update();
        }

        private static bool IsInsideCard(Control c)
        {
            for (Control cur = c != null ? c.Parent : null; cur != null; cur = cur.Parent)
            {
                if (cur is Theme.Card) return true;
                if (cur is Theme.SlimScrollViewport || cur is Theme.WorkspaceFrame) return false;
            }
            return false;
        }

        private static void RefreshControlTreeTheme(
            Control root,
            Color prevChrome, Color prevWorkspace, Color prevPaper, Color prevSubtle, Color prevDivider,
            Color prevStroke, Color prevStrokeStrong, Color prevAccent, Color prevMuted,
            Color prevBodyInk, Color prevCaptionInk, Color prevInk)
        {
            if (root == null || root.IsDisposed) return;

            bool inCard = IsInsideCard(root);
            Color bg = root.BackColor;
            if (root is BorderFramePanel)
            {
                root.BackColor = Theme.WindowBorder;
            }
            else if (root is Theme.StudioTopNav)
            {
                root.BackColor = Theme.ChromeBg;
            }
            else if (root is Theme.WorkspaceFrame || root is Theme.SlimScrollViewport || root is Theme.FilterPillBar)
            {
                root.BackColor = Theme.Workspace;
            }
            else if (root is Theme.Card || root is Theme.PinCodeTileStrip || root is Theme.UpdateProgressBar)
            {
                root.BackColor = Theme.Paper;
            }
            else if (root is Theme.StyledChoiceBox)
            {
                root.BackColor = root.Enabled ? Theme.Paper : Theme.SurfaceSubtle;
                root.ForeColor = root.Enabled ? Theme.Ink : Theme.Muted;
            }
            else if (root is Theme.SlidingTabStrip)
            {
                root.BackColor = inCard ? Theme.Paper : Theme.Workspace;
            }
            else if (inCard || root is TextBoxBase || root is ComboBox)
            {
                if (bg == prevPaper || bg == prevWorkspace)
                    root.BackColor = Theme.Paper;
                else if (bg == prevSubtle)
                    root.BackColor = Theme.SurfaceSubtle;
                else if (bg == prevDivider)
                    root.BackColor = Theme.Divider;
                else if (bg == prevStroke)
                    root.BackColor = Theme.Stroke;
            }
            else if (bg == prevChrome)
            {
                root.BackColor = Theme.ChromeBg;
            }
            else if (bg == prevWorkspace)
            {
                root.BackColor = Theme.Workspace;
            }
            else if (bg == prevPaper)
            {
                root.BackColor = Theme.Paper;
            }
            else if (bg == prevDivider)
            {
                root.BackColor = Theme.Divider;
            }
            else if (bg == prevStrokeStrong)
            {
                root.BackColor = Theme.StrokeStrong;
            }
            else if (bg == prevStroke)
            {
                root.BackColor = Theme.Stroke;
            }
            else if (bg == prevSubtle)
            {
                root.BackColor = Theme.SurfaceSubtle;
            }

            Color fg = root.ForeColor;
            if (fg == prevInk) root.ForeColor = Theme.Ink;
            else if (fg == prevBodyInk) root.ForeColor = Theme.BodyInk;
            else if (fg == prevCaptionInk) root.ForeColor = Theme.CaptionInk;
            else if (fg == prevMuted) root.ForeColor = Theme.Muted;
            else if (fg == prevAccent) root.ForeColor = Theme.Accent;

            root.Invalidate();
            foreach (Control child in root.Controls)
            {
                RefreshControlTreeTheme(child, prevChrome, prevWorkspace, prevPaper, prevSubtle, prevDivider, prevStroke, prevStrokeStrong,
                    prevAccent, prevMuted, prevBodyInk, prevCaptionInk, prevInk);
            }
        }
    }
}
