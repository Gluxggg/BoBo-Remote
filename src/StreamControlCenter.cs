using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Theme = DualRemote.RemoteTheme;

namespace DualRemote
{
    internal enum ControlResolutionMode
    {
        FollowLocal = 0,
        FollowHost = 1,
        Custom = 2
    }

    internal enum ControlMouseMode
    {
        Free = 0,
        Locked = 1,
        ViewOnly = 2
    }

    internal enum ControlQualityTier
    {
        Auto = 0,
        StandardHd = 1,
        UltraHd = 2,
        Original = 3,
        Custom = 4
    }

    /// <summary>
    /// 控制中心实时状态与回调模型（由 NativeStreamForm / MainForm 共同驱动，
    /// 窗口顶栏「控制中心」按钮与全屏贴边悬浮球复用同一份完整菜单与实时状态）。
    /// </summary>
    internal sealed class StreamControlCenterModel
    {
        internal string HostDisplayName = "远程主机";
        internal string DisplayDeviceName = "显示屏 1";
        internal List<BoBoMonitorDescriptor> RemoteMonitors;
        internal int SelectedMonitorIndex;
        internal Action<int> OnSelectMonitor;
        internal int LocalDisplayWidth = 1920;
        internal int LocalDisplayHeight = 1080;
        internal int HostNativeWidth = 1920;
        internal int HostNativeHeight = 1080;
        internal int HostDisplayHz = 0;
        internal int LocalDisplayHz = 0;
        internal double MeasuredFps = 0.0;
        internal double DisplayedFps = 0.0;
        internal bool HasDxgiDisplayStats = false;
        internal double FrameIntervalP99Ms = 0.0;
        internal double LiveRttMs = 0.0;
        internal string ChromaFormat = "NV12 4:2:0";
        internal bool Chroma444Enabled = false;
        internal bool Chroma444Active = false;
        internal int PacingMode = 0; // 0=低延迟直出, 1=平滑出画
        internal int QualityScenario = 0; // 0=自动/自定义, 1=文字清晰, 2=动作流畅
        internal int CurrentWidth = 1920;
        internal int CurrentHeight = 1080;
        internal int DisplayScalePercent = 100;
        internal bool DisplayScalePending = false;
        internal int DisplayScalePendingTarget = 0;
        internal ControlResolutionMode ResolutionMode = ControlResolutionMode.FollowHost;

        internal int BitrateKbps = 14000;
        internal int TargetBitrateKbps = 0;
        internal int EncoderBitrateKbps = 0;
        internal int MeasuredSendKbps = 0;
        internal int MeasuredRecvKbps = 0;
        internal int CustomBitrateKbps = 50000;
        internal bool AutoBitrate = true;
        internal ControlQualityTier QualityTier = ControlQualityTier.Auto;
        internal int Fps = 60;
        internal bool TrueColor = false;
        internal bool HdrEnabled = false;
        internal int SharpnessPreset = -1; // -1=自动, 0=关闭, 24=柔和, 46=清晰, 70=极锐
        internal bool ReconfigurePending = false;
        internal ControlQualityTier PendingQualityTier = ControlQualityTier.Auto;
        internal int PendingFps = 0;
        internal bool PendingTrueColor = false;
        internal int PendingBitrateKbps = 0;
        internal bool PendingAutoBitrate = false;
        internal int ConfirmedFps = 60;
        internal bool AutoClipboardSync = true;
        internal bool ClipboardSyncPending = false;
        internal bool ClipboardSyncPendingTarget = false;
        internal bool IsSessionOnly = false;

        internal bool AspectFit = true;
        internal int ScaleMode = 1; // 0=1:1, 1=AspectFit, 2=Stretch
        internal bool SuperDisplayActive;
        internal string SuperDisplayStatus = "";
        internal string ConnectionRoute = "";
        internal bool MiniWindowMode = false;
        internal int MiniWindowOpacity = 100;
        internal bool IsFullscreen = false;

        internal int VolumePercent = 100;
        internal bool AudioMuted = false;

        internal bool LockHostOnDisconnect = false;
        internal bool DisconnectPolicyPending = false;
        internal bool DisconnectPolicyPendingLock = false;
        internal bool DisconnectPolicyPendingRestore = true;
        internal bool MuteHostAudio = true;
        internal bool MuteHostPending = false;
        internal bool MuteHostPendingTarget = false;
        internal bool RestoreHostAudioOnDisconnect = true;
        internal bool RemotePrivacyActive = false;
        internal bool PrivacyPending = false;
        internal bool PrivacyPendingTarget = false;
        internal bool AutoRemotePrivacyOnConnect = false;
        internal bool LocalPrivacyActive = false;
        internal bool Chroma444Pending = false;
        internal bool Chroma444PendingTarget = false;

        internal bool SendSystemShortcuts = true;
        internal ControlMouseMode MouseMode = ControlMouseMode.Free;
        internal bool MicEnabled = false;

        internal bool ShowNetworkStats = false;
        internal bool HideFloatBallInFullscreen = false;
        internal bool ShowFloatBallInWindowed = false;

        // Callbacks
        internal Action<int, int, ControlResolutionMode> OnSelectResolution;
        internal Action<int> OnSelectDisplayScale;
        internal Action OnToggleSuperDisplay;
        internal Action OnSwitchNextDisplay;

        internal Action<int, bool> OnSelectBitrate;
        internal Action<ControlQualityTier, int> OnSelectQualityTier;
        internal Action<int> OnSelectFps;
        internal Action<bool> OnSelectTrueColor;
        internal Action<bool> OnToggleHdr;
        internal Action<int> OnSelectSharpnessPreset;
        internal Action<int> OnSelectQualityScenario; // 1=文字清晰, 2=动作流畅
        internal Action<int> OnSelectPacingMode; // 0=低延迟直出, 1=平滑出画
        internal Action<bool> OnToggleChroma444;
        internal Action OnExportPacingBenchmark;
        internal Action<bool> OnToggleAutoClipboardSync;
        internal Action OnSelectWeakNetwork;

        internal Action<bool> OnSelectAspectFit;
        internal Action<int> OnSelectScaleMode;
        internal Action OnToggleMiniWindow;
        internal Action<int> OnSelectMiniOpacity;

        internal Action<int, bool> OnVolumeChanged;

        internal Action<bool> OnToggleLockHostOnDisconnect;
        internal Action<bool> OnToggleMuteHostAudio;
        internal Action<bool> OnToggleRestoreHostAudio;
        internal Action<bool> OnSetRemotePrivacyNow;
        internal Action<bool> OnToggleAutoRemotePrivacy;
        internal Action OnToggleLocalPrivacy;

        internal Action<bool> OnToggleSendSystemShortcuts;
        internal Action<ControlMouseMode> OnSelectMouseMode;
        internal Action OnToggleMic;

        internal Action<int[]> OnSendRemoteKeys;
        internal Action OnSendClipboardText;
        internal Action OnCaptureScreenshot;
        internal Action OnRemoteRegionScreenshot;
        internal Action OnLockRemoteScreen;
        internal Action OnRestoreMainWindow;
        internal Action OnSendFilesToRemote;
        internal Action OnPullFilesFromRemote;
        internal Action OnOpenReceivedFilesFolder;

        internal Action<bool> OnToggleNetworkStats;
        internal Action<bool> OnToggleHideFloatBallInFullscreen;
        internal Action<bool> OnToggleShowFloatBallInWindowed;

        internal Action OnToggleFullscreen;
        internal Action OnDisconnect;

        internal static Size FitTierBox(int srcW, int srcH, int maxW, int maxH)
        {
            int w = srcW > 0 ? srcW : 1920;
            int h = srcH > 0 ? srcH : 1080;
            if (w <= maxW && h <= maxH)
            {
                return new Size(Math.Max(640, w & ~1), Math.Max(360, h & ~1));
            }
            double scale = Math.Min((double)maxW / w, (double)maxH / h);
            int fitW = Math.Max(640, ((int)Math.Round(w * scale)) & ~1);
            int fitH = Math.Max(360, ((int)Math.Round(h * scale)) & ~1);
            return new Size(fitW, fitH);
        }

        internal static Size ResolveQualityTierSize(ControlQualityTier tier, int baseWidth, int baseHeight)
        {
            int w = baseWidth > 0 ? baseWidth : 1920;
            int h = baseHeight > 0 ? baseHeight : 1080;
            if (tier == ControlQualityTier.Original)
            {
                return FitTierBox(w, h, 3840, 2400);
            }
            if (tier == ControlQualityTier.UltraHd || tier == ControlQualityTier.Auto)
            {
                return FitTierBox(w, h, 2880, 1800);
            }
            if (tier == ControlQualityTier.StandardHd)
            {
                // Preserve crisp native 1080p on 1080p PCs (never downgrade 1080p desktop text to blurry 720p),
                // while cleanly downscaling 2.5K/4K hosts to razor-sharp 1080p/1200p via GPU Lanczos-2.
                return FitTierBox(w, h, 1920, 1200);
            }
            return new Size(Math.Max(640, w & ~1), Math.Max(360, h & ~1));
        }

        internal static int ComputeTierBitrateKbps(ControlQualityTier tier, int width, int height, int fps)
        {
            double pixels = Math.Max(1280.0 * 720.0, (double)Math.Max(320, width) * Math.Max(240, height));
            double pixelRatio = Math.Max(0.75, Math.Min(4.0, pixels / (1920.0 * 1080.0)));
            double resScale = Math.Pow(pixelRatio, pixelRatio > 1.01 ? 0.85 : 0.72);
            double fpsScale = Math.Pow(Math.Max(0.65, Math.Min(3.5, Math.Max(30, fps) / 60.0)), 0.65);

            int baseKbps;
            int minKbps;
            int maxKbps;
            if (tier == ControlQualityTier.StandardHd)
            {
                baseKbps = 10000;
                minKbps = 10000;
                maxKbps = 36000;
            }
            else if (tier == ControlQualityTier.Original)
            {
                baseKbps = 45000;
                minKbps = 45000;
                maxKbps = 160000;
            }
            else
            {
                baseKbps = 16000;
                minKbps = 16000;
                maxKbps = 100000;
            }

            int scaled = (int)(Math.Round((baseKbps * resScale * fpsScale) / 1000.0) * 1000.0);
            if (scaled < minKbps) scaled = minKbps;
            if (scaled > maxKbps) scaled = maxKbps;
            return scaled;
        }

        internal static ControlQualityTier InferQualityTier(bool autoBitrate, int bitrateKbps, int width, int height, int fps)
        {
            if (autoBitrate) return ControlQualityTier.Auto;
            if (bitrateKbps == ComputeTierBitrateKbps(ControlQualityTier.Original, width, height, fps))
                return ControlQualityTier.Original;
            if (bitrateKbps == ComputeTierBitrateKbps(ControlQualityTier.UltraHd, width, height, fps) || bitrateKbps == 14000)
                return ControlQualityTier.UltraHd;
            if (bitrateKbps == ComputeTierBitrateKbps(ControlQualityTier.StandardHd, width, height, fps) || bitrateKbps == 8000)
                return ControlQualityTier.StandardHd;
            return ControlQualityTier.Custom;
        }

        /// <summary>Single source of truth for synchronizing ALL mutable live state into an open Control Center session.</summary>
        internal void CopyLiveStateFrom(StreamControlCenterModel updated)
        {
            if (updated == null) return;
            if (!string.IsNullOrEmpty(updated.HostDisplayName)) HostDisplayName = updated.HostDisplayName;
            if (!string.IsNullOrEmpty(updated.DisplayDeviceName)) DisplayDeviceName = updated.DisplayDeviceName;
            if (updated.RemoteMonitors != null) RemoteMonitors = updated.RemoteMonitors;
            SelectedMonitorIndex = updated.SelectedMonitorIndex;
            if (updated.LocalDisplayWidth > 0) LocalDisplayWidth = updated.LocalDisplayWidth;
            if (updated.LocalDisplayHeight > 0) LocalDisplayHeight = updated.LocalDisplayHeight;
            if (updated.HostNativeWidth > 0) HostNativeWidth = updated.HostNativeWidth;
            if (updated.HostNativeHeight > 0) HostNativeHeight = updated.HostNativeHeight;
            HostDisplayHz = updated.HostDisplayHz;
            LocalDisplayHz = updated.LocalDisplayHz;
            MeasuredFps = updated.MeasuredFps;
            DisplayedFps = updated.DisplayedFps;
            HasDxgiDisplayStats = updated.HasDxgiDisplayStats;
            FrameIntervalP99Ms = updated.FrameIntervalP99Ms;
            LiveRttMs = updated.LiveRttMs;
            if (!string.IsNullOrEmpty(updated.ChromaFormat)) ChromaFormat = updated.ChromaFormat;
            Chroma444Enabled = updated.Chroma444Enabled;
            Chroma444Active = updated.Chroma444Active;
            Chroma444Pending = updated.Chroma444Pending;
            Chroma444PendingTarget = updated.Chroma444PendingTarget;
            PacingMode = updated.PacingMode;
            QualityScenario = updated.QualityScenario;
            CurrentWidth = updated.CurrentWidth;
            CurrentHeight = updated.CurrentHeight;
            DisplayScalePercent = updated.DisplayScalePercent;
            DisplayScalePending = updated.DisplayScalePending;
            DisplayScalePendingTarget = updated.DisplayScalePendingTarget;
            ResolutionMode = updated.ResolutionMode;

            BitrateKbps = updated.BitrateKbps;
            TargetBitrateKbps = updated.TargetBitrateKbps;
            EncoderBitrateKbps = updated.EncoderBitrateKbps;
            MeasuredSendKbps = updated.MeasuredSendKbps;
            MeasuredRecvKbps = updated.MeasuredRecvKbps;
            CustomBitrateKbps = updated.CustomBitrateKbps;
            AutoBitrate = updated.AutoBitrate;
            QualityTier = updated.QualityTier;
            Fps = updated.Fps;
            ConfirmedFps = updated.ConfirmedFps > 0 ? updated.ConfirmedFps : updated.Fps;
            TrueColor = updated.TrueColor;
            HdrEnabled = updated.HdrEnabled;
            SharpnessPreset = updated.SharpnessPreset;
            ReconfigurePending = updated.ReconfigurePending;
            PendingQualityTier = updated.PendingQualityTier;
            PendingFps = updated.PendingFps;
            PendingTrueColor = updated.PendingTrueColor;
            PendingBitrateKbps = updated.PendingBitrateKbps;
            PendingAutoBitrate = updated.PendingAutoBitrate;
            AutoClipboardSync = updated.AutoClipboardSync;
            ClipboardSyncPending = updated.ClipboardSyncPending;
            ClipboardSyncPendingTarget = updated.ClipboardSyncPendingTarget;
            IsSessionOnly = updated.IsSessionOnly;

            AspectFit = updated.AspectFit;
            ScaleMode = updated.ScaleMode;
            SuperDisplayActive = updated.SuperDisplayActive;
            if (!string.IsNullOrEmpty(updated.SuperDisplayStatus)) SuperDisplayStatus = updated.SuperDisplayStatus;
            if (!string.IsNullOrEmpty(updated.ConnectionRoute)) ConnectionRoute = updated.ConnectionRoute;
            MiniWindowMode = updated.MiniWindowMode;
            MiniWindowOpacity = updated.MiniWindowOpacity;
            IsFullscreen = updated.IsFullscreen;

            VolumePercent = updated.VolumePercent;
            AudioMuted = updated.AudioMuted;

            LockHostOnDisconnect = updated.LockHostOnDisconnect;
            DisconnectPolicyPending = updated.DisconnectPolicyPending;
            DisconnectPolicyPendingLock = updated.DisconnectPolicyPendingLock;
            DisconnectPolicyPendingRestore = updated.DisconnectPolicyPendingRestore;
            MuteHostAudio = updated.MuteHostAudio;
            MuteHostPending = updated.MuteHostPending;
            MuteHostPendingTarget = updated.MuteHostPendingTarget;
            RestoreHostAudioOnDisconnect = updated.RestoreHostAudioOnDisconnect;
            RemotePrivacyActive = updated.RemotePrivacyActive;
            PrivacyPending = updated.PrivacyPending;
            PrivacyPendingTarget = updated.PrivacyPendingTarget;
            AutoRemotePrivacyOnConnect = updated.AutoRemotePrivacyOnConnect;
            LocalPrivacyActive = updated.LocalPrivacyActive;

            SendSystemShortcuts = updated.SendSystemShortcuts;
            MouseMode = updated.MouseMode;
            MicEnabled = updated.MicEnabled;

            ShowNetworkStats = updated.ShowNetworkStats;
            HideFloatBallInFullscreen = updated.HideFloatBallInFullscreen;
            ShowFloatBallInWindowed = updated.ShowFloatBallInWindowed;
        }
    }

    internal enum CcIcon
    {
        None = 0,
        Monitor,
        SwitchMonitor,
        Quality,
        Window,
        Sound,
        SoundMuted,
        Shield,
        Peripheral,
        Tool,
        More,
        Fullscreen,
        ExitFullscreen,
        Exit,
        SuperScreen,
        MiniWindow,
        Opacity,
        PrivacyEye,
        Keyboard,
        Mouse,
        Screenshot,
        Clipboard,
        Home,
        Lock,
        Mic,
        Activity,
        Folder,
        Send,
        Download
    }

    internal sealed class CcMenuItem
    {
        internal string Text = "";
        internal string Subtitle = "";
        internal string Shortcut = "";
        internal CcIcon Icon = CcIcon.None;
        internal bool IsSeparator;
        internal bool IsHeader;
        internal bool IsDanger;
        internal bool Enabled = true;
        internal bool RadioSelected;
        internal bool CheckSelected;
        internal bool CloseOnClick = true;
        internal Action OnClick;
        internal Func<List<CcMenuItem>> SubmenuBuilder;
        internal bool IsVolumeSliderSubmenu;
        internal bool IsBitrateSliderSubmenu;
    }

    /// <summary>
    /// 串流控制中心高清浅色圆角级联菜单宿主（支持悬停多级展开、子标题说明、分组头、
    /// 实时音量滑块条、高清矢量图标、快捷键提示、DPI 自适应与安全斜向移动防误关闭）。
    /// </summary>
    internal sealed class StreamControlCenterSession : IDisposable
    {
        private readonly List<StreamMenuPopupForm> activePopups = new List<StreamMenuPopupForm>();
        private CodexStreamCommandForm activeCodexForm;
        private readonly OutsideClickFilter clickFilter;
        private readonly StreamControlCenterModel model;
        private readonly Action onClosed;
        private Form ownerWindow;
        private float sessionDpiScale = 1f;
        private bool closed = true;

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromRect(ref NativeRect lprc, uint dwFlags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { public int Left, Top, Right, Bottom; }

        internal static float ResolveScaleForAnchor(Control ownerForm, Rectangle anchorScreenRect)
        {
            if (ownerForm != null && !ownerForm.IsDisposed && ownerForm.IsHandleCreated)
            {
                float winScale = Theme.GetDpiScale(ownerForm);
                if (winScale >= 0.99f && winScale <= 3.0f) return Math.Min(2.5f, winScale);
            }
            try
            {
                Rectangle r = anchorScreenRect.IsEmpty ? new Rectangle(0, 0, 1, 1) : anchorScreenRect;
                var nr = new NativeRect { Left = r.Left, Top = r.Top, Right = Math.Max(r.Left + 1, r.Right), Bottom = Math.Max(r.Top + 1, r.Bottom) };
                IntPtr hmon = MonitorFromRect(ref nr, 2u /* MONITOR_DEFAULTTONEAREST */);
                if (hmon != IntPtr.Zero)
                {
                    uint dx, dy;
                    if (GetDpiForMonitor(hmon, 0 /* MDT_EFFECTIVE_DPI */, out dx, out dy) == 0 && dx >= 96u)
                        return Math.Max(1f, Math.Min(2.5f, dx / 96f));
                }
            }
            catch { }
            return Theme.GetDpiScale(null);
        }

        internal bool IsOpen
        {
            get { return !closed && (activePopups.Count > 0 || (activeCodexForm != null && !activeCodexForm.IsDisposed)); }
        }

        internal CodexStreamCommandForm ActiveCodexForm { get { return activeCodexForm; } }
        internal int ActivePopupCount { get { return activePopups.Count; } }

        internal void AttachCodexFormForTest(CodexStreamCommandForm form)
        {
            activeCodexForm = form;
            closed = form == null;
        }

        internal StreamControlCenterSession(StreamControlCenterModel model, Action onClosed)
        {
            this.model = model ?? new StreamControlCenterModel();
            this.onClosed = onClosed;
            this.clickFilter = new OutsideClickFilter(this);
        }

        private static Point ComputeRootPopupLocation(Point anchorScreenPoint, Rectangle anchorRect, Size popupSize, Rectangle wa)
        {
            int gap = 8;
            int x = anchorScreenPoint.X;
            int y = anchorScreenPoint.Y;
            if (!anchorRect.IsEmpty && anchorScreenPoint.X < anchorRect.Left)
            {
                x = anchorRect.Left - popupSize.Width - gap;
            }
            if (x + popupSize.Width > wa.Right - 8)
            {
                int leftOfAnchor = (!anchorRect.IsEmpty ? anchorRect.Left : wa.Right - 8) - popupSize.Width - gap;
                x = leftOfAnchor >= wa.Left + 8
                    ? leftOfAnchor
                    : Math.Max(wa.Left + 8, (anchorRect.IsEmpty ? wa.Right - 8 : anchorRect.Right) - popupSize.Width);
            }
            if (x < wa.Left + 8) x = wa.Left + 8;

            if (!anchorRect.IsEmpty && anchorScreenPoint.Y < anchorRect.Top)
            {
                y = anchorRect.Top - popupSize.Height - gap;
            }
            if (y + popupSize.Height > wa.Bottom - 8)
            {
                int aboveY = (anchorRect.IsEmpty ? anchorScreenPoint.Y : anchorRect.Top) - popupSize.Height - 6;
                y = aboveY >= wa.Top + 8 ? aboveY : Math.Max(wa.Top + 8, wa.Bottom - popupSize.Height - 8);
            }
            if (y < wa.Top + 8) y = wa.Top + 8;
            return new Point(x, y);
        }

        internal void ShowAt(Point anchorScreenPoint, Rectangle anchorRect, Form ownerForm)
        {
            CloseAll();
            closed = false;
            ownerWindow = ownerForm;

            Rectangle probeRect = anchorRect.IsEmpty ? new Rectangle(anchorScreenPoint, new Size(1, 1)) : anchorRect;
            Screen scr = (ownerForm != null && !ownerForm.IsDisposed && ownerForm.IsHandleCreated)
                ? Screen.FromControl(ownerForm)
                : Screen.FromRectangle(probeRect);
            if (scr == null) scr = Screen.FromRectangle(probeRect);
            if (scr == null) scr = Screen.PrimaryScreen;
            Rectangle wa = scr != null ? scr.Bounds : new Rectangle(0, 0, 1920, 1080);
            sessionDpiScale = ResolveScaleForAnchor(ownerForm, probeRect);

            if (Theme.CurrentMode == Theme.UiDesignMode.CodexInset)
            {
                var panel = new CodexStreamCommandForm(this, model, sessionDpiScale, wa);
                activeCodexForm = panel;
                panel.Location = ComputeRootPopupLocation(anchorScreenPoint, anchorRect, panel.Size, wa);
                Application.AddMessageFilter(clickFilter);
                if (ownerForm != null && !ownerForm.IsDisposed && ownerForm.IsHandleCreated)
                    panel.Show(ownerForm);
                else
                    panel.Show();
                panel.EnsureTopMost();
                return;
            }

            Func<List<CcMenuItem>> rootBuilder = delegate { return BuildRootMenuItems(model, this); };
            List<CcMenuItem> rootItems = rootBuilder();
            var root = new StreamMenuPopupForm(this, 0, rootItems, false, false, model, sessionDpiScale, rootBuilder);
            activePopups.Add(root);

            root.Location = ComputeRootPopupLocation(anchorScreenPoint, anchorRect, root.Size, wa);
            Application.AddMessageFilter(clickFilter);
            if (ownerForm != null && !ownerForm.IsDisposed && ownerForm.IsHandleCreated)
                root.Show(ownerForm);
            else
                root.Show();
            root.EnsureTopMost();
        }

        internal void OpenSubmenu(int parentLevel, Rectangle itemScreenRect, CcMenuItem item, Form ownerForm, bool focusFirstByKeyboard = false)
        {
            if (closed) return;
            CloseFromLevel(parentLevel + 1);
            if (item == null || (!item.IsVolumeSliderSubmenu && !item.IsBitrateSliderSubmenu && item.SubmenuBuilder == null)) return;

            float subDpi = ResolveScaleForAnchor(ownerForm ?? ownerWindow, itemScreenRect);
            StreamMenuPopupForm sub;
            if (item.IsVolumeSliderSubmenu)
            {
                sub = new StreamMenuPopupForm(this, parentLevel + 1, null, true, false, model, subDpi);
            }
            else if (item.IsBitrateSliderSubmenu)
            {
                sub = new StreamMenuPopupForm(this, parentLevel + 1, null, false, true, model, subDpi);
            }
            else
            {
                Func<List<CcMenuItem>> subBuilder = item.SubmenuBuilder;
                List<CcMenuItem> items = subBuilder();
                if (items == null || items.Count == 0) return;
                sub = new StreamMenuPopupForm(this, parentLevel + 1, items, false, false, model, subDpi, subBuilder);
            }

            Screen scr = Screen.FromRectangle(itemScreenRect);
            if (scr == null) scr = Screen.PrimaryScreen;
            Rectangle wa = scr != null ? scr.Bounds : new Rectangle(0, 0, 1920, 1080);

            var ancestorBounds = new List<Rectangle>(activePopups.Count);
            for (int i = 0; i < activePopups.Count; i++)
            {
                StreamMenuPopupForm f = activePopups[i];
                ancestorBounds.Add((f != null && !f.IsDisposed) ? f.Bounds : Rectangle.Empty);
            }
            sub.Location = ComputeSubmenuLocation(itemScreenRect, sub.Size, wa, ancestorBounds, parentLevel);
            if (focusFirstByKeyboard) sub.FocusFirstItemForKeyboard();
            activePopups.Add(sub);
            if (ownerForm != null && !ownerForm.IsDisposed && ownerForm.IsHandleCreated)
                sub.Show(ownerForm);
            else if (activePopups.Count > 1)
                sub.Show(activePopups[0]);
            else
                sub.Show();
            sub.EnsureTopMost();
        }

        internal static Point ComputeSubmenuLocation(
            Rectangle itemScreenRect,
            Size subSize,
            Rectangle workArea,
            List<Rectangle> ancestorBounds,
            int parentLevel)
        {
            int gap = 6;
            int y = itemScreenRect.Top - 6;
            if (y + subSize.Height > workArea.Bottom - 8)
                y = Math.Max(workArea.Top + 8, workArea.Bottom - subSize.Height - 8);
            if (y < workArea.Top + 8) y = workArea.Top + 8;

            int xRight = itemScreenRect.Right + gap;
            int xLeft = itemScreenRect.Left - subSize.Width - gap;
            bool parentCascadedLeft = parentLevel >= 1
                && ancestorBounds != null
                && ancestorBounds.Count > parentLevel
                && !ancestorBounds[parentLevel].IsEmpty
                && !ancestorBounds[parentLevel - 1].IsEmpty
                && ancestorBounds[parentLevel].Left < ancestorBounds[parentLevel - 1].Left;

            bool rightOverlapsAncestor = false;
            if (ancestorBounds != null)
            {
                var rightCandidate = new Rectangle(xRight, y, subSize.Width, subSize.Height);
                int checkLimit = Math.Min(parentLevel, ancestorBounds.Count);
                for (int i = 0; i < checkLimit; i++)
                {
                    if (!ancestorBounds[i].IsEmpty && rightCandidate.IntersectsWith(ancestorBounds[i]))
                    {
                        rightOverlapsAncestor = true;
                        break;
                    }
                }
            }

            int x;
            if ((parentCascadedLeft || rightOverlapsAncestor || xRight + subSize.Width > workArea.Right - 8)
                && xLeft >= workArea.Left + 8)
            {
                x = xLeft;
            }
            else if (xRight + subSize.Width <= workArea.Right - 8)
            {
                x = xRight;
            }
            else
            {
                x = Math.Max(workArea.Left + 8, Math.Min(xLeft >= workArea.Left + 8 ? xLeft : xRight, workArea.Right - subSize.Width - 8));
            }
            return new Point(x, y);
        }

        internal void CloseFromLevel(int minLevel)
        {
            for (int i = activePopups.Count - 1; i >= 0; i--)
            {
                if (activePopups[i].Level >= minLevel)
                {
                    StreamMenuPopupForm f = activePopups[i];
                    activePopups.RemoveAt(i);
                    try { if (!f.IsDisposed) f.Close(); } catch { }
                    try { f.Dispose(); } catch { }
                }
            }
        }

        internal bool ContainsScreenPoint(Point screenPt)
        {
            if (activeCodexForm != null && !activeCodexForm.IsDisposed && activeCodexForm.Visible && activeCodexForm.Bounds.Contains(screenPt))
                return true;
            for (int i = 0; i < activePopups.Count; i++)
            {
                StreamMenuPopupForm f = activePopups[i];
                if (f != null && !f.IsDisposed && f.Visible && f.Bounds.Contains(screenPt))
                    return true;
            }
            return false;
        }

        internal Rectangle ActiveScreenBounds
        {
            get
            {
                Rectangle union = Rectangle.Empty;
                if (activeCodexForm != null && !activeCodexForm.IsDisposed && activeCodexForm.Visible)
                    union = activeCodexForm.Bounds;
                for (int i = 0; i < activePopups.Count; i++)
                {
                    StreamMenuPopupForm f = activePopups[i];
                    if (f != null && !f.IsDisposed && f.Visible)
                        union = union.IsEmpty ? f.Bounds : Rectangle.Union(union, f.Bounds);
                }
                return union;
            }
        }

        internal void RefreshLiveModel(StreamControlCenterModel updated)
        {
            if (closed || updated == null) return;
            model.CopyLiveStateFrom(updated);
            if (activeCodexForm != null && !activeCodexForm.IsDisposed)
            {
                activeCodexForm.RefreshFromModel();
            }
            for (int i = 0; i < activePopups.Count; i++)
            {
                StreamMenuPopupForm f = activePopups[i];
                if (f != null && !f.IsDisposed) f.RefreshFromModel();
            }
        }

        internal bool HandleKeyDown(Keys keyCode, bool shift)
        {
            if (!IsOpen) return false;
            if (activeCodexForm != null && !activeCodexForm.IsDisposed)
            {
                if (keyCode == Keys.Escape)
                {
                    CloseAll();
                    return true;
                }
                return activeCodexForm.HandleKeyDown(keyCode, shift);
            }
            if (activePopups.Count > 0)
            {
                StreamMenuPopupForm top = activePopups[activePopups.Count - 1];
                if (top != null && !top.IsDisposed)
                {
                    if (keyCode == Keys.Escape)
                    {
                        if (activePopups.Count > 1)
                        {
                            CloseFromLevel(top.Level);
                            StreamMenuPopupForm parent = activePopups[activePopups.Count - 1];
                            if (parent != null && !parent.IsDisposed) parent.OnChildSubmenuClosed();
                        }
                        else
                        {
                            CloseAll();
                        }
                        return true;
                    }
                    return top.HandleKeyDown(keyCode, shift);
                }
            }
            return false;
        }

        internal void CloseAll()
        {
            if (closed && activePopups.Count == 0 && activeCodexForm == null) return;
            closed = true;
            Form restoreOwner = ownerWindow;
            ownerWindow = null;
            try { Application.RemoveMessageFilter(clickFilter); } catch { }
            CloseFromLevel(0);
            if (activeCodexForm != null)
            {
                CodexStreamCommandForm cf = activeCodexForm;
                activeCodexForm = null;
                try { if (!cf.IsDisposed) cf.Close(); } catch { }
                try { cf.Dispose(); } catch { }
            }
            if (restoreOwner != null && !restoreOwner.IsDisposed && restoreOwner.IsHandleCreated && restoreOwner.Visible)
            {
                try { restoreOwner.Focus(); } catch { }
            }
            if (onClosed != null)
            {
                try { onClosed(); } catch { }
            }
        }

        public void Dispose()
        {
            CloseAll();
        }

        internal static List<CcMenuItem> BuildRootMenuItems(StreamControlCenterModel m, StreamControlCenterSession session)
        {
            var list = new List<CcMenuItem>();

            // 1. 显示屏 1
            string dispTitle = string.IsNullOrEmpty(m.DisplayDeviceName)
                ? ("显示屏 1 (" + m.CurrentWidth + "×" + m.CurrentHeight + ")")
                : m.DisplayDeviceName;
            list.Add(new CcMenuItem
            {
                Icon = CcIcon.Monitor,
                Text = dispTitle,
                SubmenuBuilder = delegate { return BuildDisplaySubmenu(m); }
            });

            // 2. 切换下一个屏幕
            list.Add(new CcMenuItem
            {
                Icon = CcIcon.SwitchMonitor,
                Text = "切换下一个屏幕",
                Shortcut = "Ctrl+Alt+→",
                OnClick = delegate { if (m.OnSwitchNextDisplay != null) m.OnSwitchNextDisplay(); }
            });

            list.Add(new CcMenuItem { IsSeparator = true });

            // 3. 画质
            int activeMbps = Math.Max(1, (int)Math.Round(m.BitrateKbps / 1000.0));
            int tgtKbps = m.TargetBitrateKbps > 0 ? m.TargetBitrateKbps : m.BitrateKbps;
            int encKbps = m.EncoderBitrateKbps;
            int measKbps = m.MeasuredRecvKbps > 0 ? m.MeasuredRecvKbps : m.MeasuredSendKbps;
            string qualityTag;
            if (m.AutoBitrate)
            {
                qualityTag = encKbps > 0 ? ("自动(" + Math.Max(1, (int)Math.Round(encKbps / 1000.0)) + "M)") : "自动";
            }
            else
            {
                string prefix = (m.QualityTier == ControlQualityTier.Custom ? "自定义 " : "") + activeMbps + "M";
                if (encKbps > 0 && tgtKbps > 0 && Math.Abs(encKbps - tgtKbps) >= Math.Max(3000, tgtKbps / 10))
                    qualityTag = prefix + "→实" + Math.Max(1, (int)Math.Round(encKbps / 1000.0)) + "M";
                else if (measKbps > 0 && activeMbps >= 50)
                    qualityTag = prefix + "(" + (measKbps / 1000.0).ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + "M)";
                else
                    qualityTag = prefix;
            }
            list.Add(new CcMenuItem
            {
                Icon = CcIcon.Quality,
                Text = "画质",
                Shortcut = qualityTag,
                SubmenuBuilder = delegate { return BuildQualitySubmenu(m); }
            });

            // 4. 窗口
            list.Add(new CcMenuItem
            {
                Icon = CcIcon.Window,
                Text = "窗口",
                SubmenuBuilder = delegate { return BuildWindowSubmenu(m); }
            });

            // 5. 声音（实时音量滑块条）
            list.Add(new CcMenuItem
            {
                Icon = (m.AudioMuted || m.VolumePercent <= 0) ? CcIcon.SoundMuted : CcIcon.Sound,
                Text = "声音",
                IsVolumeSliderSubmenu = true
            });

            // 6. 安全
            list.Add(new CcMenuItem
            {
                Icon = CcIcon.Shield,
                Text = "安全",
                SubmenuBuilder = delegate { return BuildSecuritySubmenu(m); }
            });

            // 7. 外设
            list.Add(new CcMenuItem
            {
                Icon = CcIcon.Peripheral,
                Text = "外设",
                SubmenuBuilder = delegate { return BuildPeripheralSubmenu(m, session); }
            });

            // 7b. 文件传输（会话内双向发/取文件）
            list.Add(new CcMenuItem
            {
                Icon = CcIcon.Folder,
                Text = "文件传输",
                SubmenuBuilder = delegate { return BuildFileTransferSubmenu(m); }
            });

            // 8. 工具
            list.Add(new CcMenuItem
            {
                Icon = CcIcon.Tool,
                Text = "工具",
                SubmenuBuilder = delegate { return BuildToolsSubmenu(m); }
            });

            // 9. 更多
            list.Add(new CcMenuItem
            {
                Icon = CcIcon.More,
                Text = "更多",
                SubmenuBuilder = delegate { return BuildMoreSubmenu(m); }
            });

            list.Add(new CcMenuItem { IsSeparator = true });

            // 10. 全屏
            list.Add(new CcMenuItem
            {
                Icon = m.IsFullscreen ? CcIcon.ExitFullscreen : CcIcon.Fullscreen,
                Text = m.IsFullscreen ? "退出全屏" : "全屏",
                Shortcut = "Ctrl+Alt+F",
                OnClick = delegate { if (m.OnToggleFullscreen != null) m.OnToggleFullscreen(); }
            });

            list.Add(new CcMenuItem { IsSeparator = true });

            // 11. 退出远控
            list.Add(new CcMenuItem
            {
                Icon = CcIcon.Exit,
                Text = "退出远控",
                IsDanger = true,
                OnClick = delegate { if (m.OnDisconnect != null) m.OnDisconnect(); }
            });

            return list;
        }

        private static List<CcMenuItem> BuildDisplaySubmenu(StreamControlCenterModel m)
        {
            var items = new List<CcMenuItem>();
            if (m.RemoteMonitors != null && m.RemoteMonitors.Count > 1)
            {
                for (int i = 0; i < m.RemoteMonitors.Count; i++)
                {
                    int index = i;
                    BoBoMonitorDescriptor monitor = m.RemoteMonitors[i];
                    items.Add(new CcMenuItem
                    {
                        Text = "显示屏 " + (index + 1) + " · " + monitor.Width + " × " + monitor.Height,
                        Subtitle = monitor.Name,
                        RadioSelected = m.SelectedMonitorIndex == index,
                        OnClick = delegate { if (m.OnSelectMonitor != null) m.OnSelectMonitor(index); }
                    });
                }
                items.Add(new CcMenuItem { IsSeparator = true });
            }
            int lw = m.LocalDisplayWidth > 0 ? m.LocalDisplayWidth : 1920;
            int lh = m.LocalDisplayHeight > 0 ? m.LocalDisplayHeight : 1080;
            int hw = m.HostNativeWidth > 0 ? m.HostNativeWidth : m.CurrentWidth;
            int hh = m.HostNativeHeight > 0 ? m.HostNativeHeight : m.CurrentHeight;

            items.Add(new CcMenuItem
            {
                Text = "跟随主控端 (" + lw + " × " + lh + ")",
                Subtitle = "自动匹配本机屏幕分辨率（开启超级屏）",
                RadioSelected = m.ResolutionMode == ControlResolutionMode.FollowLocal,
                OnClick = delegate
                {
                    if (m.OnSelectResolution != null) m.OnSelectResolution(lw, lh, ControlResolutionMode.FollowLocal);
                }
            });
            items.Add(new CcMenuItem
            {
                Text = "跟随被控端 (" + hw + " × " + hh + ")",
                Subtitle = "保留被控端原生分辨率与桌面布局",
                RadioSelected = m.ResolutionMode == ControlResolutionMode.FollowHost,
                OnClick = delegate
                {
                    if (m.OnSelectResolution != null) m.OnSelectResolution(hw, hh, ControlResolutionMode.FollowHost);
                }
            });
            items.Add(new CcMenuItem
            {
                Text = "其他分辨率",
                RadioSelected = m.ResolutionMode == ControlResolutionMode.Custom,
                SubmenuBuilder = delegate
                {
                    var resList = new List<CcMenuItem>();
                    int[,] presets = new int[,]
                    {
                        { 3840, 2160 },
                        { 2560, 1600 },
                        { 2560, 1440 },
                        { 1920, 1200 },
                        { 1920, 1080 },
                        { 1600, 900 },
                        { 1280, 720 }
                    };
                    for (int i = 0; i < presets.GetLength(0); i++)
                    {
                        int pw = presets[i, 0];
                        int ph = presets[i, 1];
                        resList.Add(new CcMenuItem
                        {
                            Text = pw + " × " + ph,
                            RadioSelected = m.ResolutionMode == ControlResolutionMode.Custom && m.CurrentWidth == pw && m.CurrentHeight == ph,
                            OnClick = delegate
                            {
                                if (m.OnSelectResolution != null) m.OnSelectResolution(pw, ph, ControlResolutionMode.Custom);
                            }
                        });
                    }
                    return resList;
                }
            });

            items.Add(new CcMenuItem { IsSeparator = true });

            int[] scales = new[] { 100, 125, 150, 175, 200 };
            foreach (int pct in scales)
            {
                int captured = pct;
                string suffix = (captured == 100 && lw <= 1920) || (captured == 150 && lw >= 2560 && lw < 2800) || (captured == 200 && lw >= 2800)
                    ? " (推荐)"
                    : "";
                bool scalePend = m.DisplayScalePending && m.DisplayScalePendingTarget == captured;
                items.Add(new CcMenuItem
                {
                    Text = scalePend ? ("缩放 " + captured + "% · 确认中…") : ("缩放 " + captured + "%" + suffix),
                    Enabled = !m.DisplayScalePending,
                    RadioSelected = m.DisplayScalePercent == captured,
                    OnClick = delegate
                    {
                        if (m.OnSelectDisplayScale != null) m.OnSelectDisplayScale(captured);
                    }
                });
            }
            items.Add(new CcMenuItem
            {
                Text = "其他缩放",
                RadioSelected = m.DisplayScalePercent > 200,
                SubmenuBuilder = delegate
                {
                    var moreScales = new List<CcMenuItem>();
                    foreach (int s in new[] { 225, 250, 300 })
                    {
                        int cap = s;
                        moreScales.Add(new CcMenuItem
                        {
                            Text = "缩放 " + cap + "%",
                            RadioSelected = m.DisplayScalePercent == cap,
                            OnClick = delegate { if (m.OnSelectDisplayScale != null) m.OnSelectDisplayScale(cap); }
                        });
                    }
                    return moreScales;
                }
            });

            items.Add(new CcMenuItem { IsSeparator = true });

            items.Add(new CcMenuItem
            {
                Icon = CcIcon.SuperScreen,
                Text = "超级屏",
                Subtitle = m.SuperDisplayStatus,
                CheckSelected = m.SuperDisplayActive,
                OnClick = delegate { if (m.OnToggleSuperDisplay != null) m.OnToggleSuperDisplay(); }
            });
            return items;
        }

        private static List<CcMenuItem> BuildQualitySubmenu(StreamControlCenterModel m)
        {
            bool hasHostNative = m.HostNativeWidth > 0 && m.HostNativeHeight > 0 &&
                !(m.HostNativeWidth == 1920 && m.HostNativeHeight == 1080 && (long)m.CurrentWidth * m.CurrentHeight > 1920L * 1080L);
            int refW = hasHostNative ? m.HostNativeWidth : m.CurrentWidth;
            int refH = hasHostNative ? m.HostNativeHeight : m.CurrentHeight;
            Size hdSize = hasHostNative ? StreamControlCenterModel.ResolveQualityTierSize(ControlQualityTier.StandardHd, refW, refH) : new Size(refW, refH);
            Size ultraSize = hasHostNative ? StreamControlCenterModel.ResolveQualityTierSize(ControlQualityTier.UltraHd, refW, refH) : new Size(refW, refH);
            Size origSize = hasHostNative ? StreamControlCenterModel.ResolveQualityTierSize(ControlQualityTier.Original, refW, refH) : new Size(refW, refH);

            int hdKbps = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.StandardHd, hdSize.Width, hdSize.Height, m.Fps);
            int ultraKbps = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.UltraHd, ultraSize.Width, ultraSize.Height, m.Fps);
            int origKbps = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.Original, origSize.Width, origSize.Height, m.Fps);
            ControlQualityTier activeTier = m.AutoBitrate
                ? ControlQualityTier.Auto
                : (m.QualityTier == ControlQualityTier.Auto
                    ? StreamControlCenterModel.InferQualityTier(false, m.BitrateKbps, m.CurrentWidth, m.CurrentHeight, m.Fps)
                    : m.QualityTier);

            var items = new List<CcMenuItem>();
            items.Add(new CcMenuItem
            {
                Text = "文字清晰（办公 / 代码 / CAD）",
                Subtitle = "真 RGB 4:4:4 无损文字精修 · 低延迟直出 · RCAS 46%",
                RadioSelected = m.QualityScenario == 1,
                OnClick = delegate { if (m.OnSelectQualityScenario != null) m.OnSelectQualityScenario(1); }
            });
            items.Add(new CcMenuItem
            {
                Text = "动作流畅（游戏 / 滚动 / 拖窗）",
                Subtitle = "平滑出画稳帧 · 零边缘锐化 · 高刷新率优先",
                RadioSelected = m.QualityScenario == 2,
                OnClick = delegate { if (m.OnSelectQualityScenario != null) m.OnSelectQualityScenario(2); }
            });
            items.Add(new CcMenuItem
            {
                Text = m.Chroma444Active ? "真 RGB 4:4:4 无损精修（已激活）" : "真 RGB 4:4:4 无损精修",
                Subtitle = "静止 140ms 自动字节级无损 RGB 补帧，彻底消除红蓝细字串色",
                CheckSelected = m.Chroma444Enabled,
                OnClick = delegate { if (m.OnToggleChroma444 != null) m.OnToggleChroma444(!m.Chroma444Enabled); }
            });
            items.Add(new CcMenuItem { IsSeparator = true });
            bool pendAuto = m.ReconfigurePending && (m.PendingAutoBitrate || m.PendingQualityTier == ControlQualityTier.Auto) && !(m.AutoBitrate || activeTier == ControlQualityTier.Auto);
            items.Add(new CcMenuItem
            {
                Text = pendAuto ? "自动 (超清) · 切换中…" : "自动 (超清)",
                Subtitle = "按当前网络动态调节分辨率与码率",
                RadioSelected = m.AutoBitrate || activeTier == ControlQualityTier.Auto,
                OnClick = delegate
                {
                    if (m.OnSelectQualityTier != null) m.OnSelectQualityTier(ControlQualityTier.Auto, ultraKbps);
                    else if (m.OnSelectBitrate != null) m.OnSelectBitrate(ultraKbps, true);
                }
            });
            bool pendOrig = m.ReconfigurePending && !m.PendingAutoBitrate && m.PendingQualityTier == ControlQualityTier.Original && (m.AutoBitrate || activeTier != ControlQualityTier.Original);
            items.Add(new CcMenuItem
            {
                Text = "原画 " + (origKbps / 1000) + "M" + (pendOrig ? " · 切换中…" : ""),
                Subtitle = origSize.Width + "×" + origSize.Height + " · 原生像素峰值码率",
                RadioSelected = !m.AutoBitrate && activeTier == ControlQualityTier.Original,
                OnClick = delegate
                {
                    if (m.OnSelectQualityTier != null) m.OnSelectQualityTier(ControlQualityTier.Original, origKbps);
                    else if (m.OnSelectBitrate != null) m.OnSelectBitrate(origKbps, false);
                }
            });
            bool pendUltra = m.ReconfigurePending && !m.PendingAutoBitrate && m.PendingQualityTier == ControlQualityTier.UltraHd && (m.AutoBitrate || activeTier != ControlQualityTier.UltraHd);
            items.Add(new CcMenuItem
            {
                Text = "超清 " + (ultraKbps / 1000) + "M" + (pendUltra ? " · 切换中…" : ""),
                Subtitle = ultraSize.Width + "×" + ultraSize.Height + " · 锐利高帧",
                RadioSelected = !m.AutoBitrate && activeTier == ControlQualityTier.UltraHd,
                OnClick = delegate
                {
                    if (m.OnSelectQualityTier != null) m.OnSelectQualityTier(ControlQualityTier.UltraHd, ultraKbps);
                    else if (m.OnSelectBitrate != null) m.OnSelectBitrate(ultraKbps, false);
                }
            });
            bool pendHd = m.ReconfigurePending && !m.PendingAutoBitrate && m.PendingQualityTier == ControlQualityTier.StandardHd && (m.AutoBitrate || activeTier != ControlQualityTier.StandardHd);
            items.Add(new CcMenuItem
            {
                Text = "高清 " + (hdKbps / 1000) + "M" + (pendHd ? " · 切换中…" : ""),
                Subtitle = hdSize.Width + "×" + hdSize.Height + " · 清晰流畅省流",
                RadioSelected = !m.AutoBitrate && activeTier == ControlQualityTier.StandardHd,
                OnClick = delegate
                {
                    if (m.OnSelectQualityTier != null) m.OnSelectQualityTier(ControlQualityTier.StandardHd, hdKbps);
                    else if (m.OnSelectBitrate != null) m.OnSelectBitrate(hdKbps, false);
                }
            });
            int curCustomMbps = Math.Max(1, Math.Min(200, (int)Math.Round(
                (activeTier == ControlQualityTier.Custom ? m.BitrateKbps : (m.CustomBitrateKbps > 0 ? m.CustomBitrateKbps : 50000)) / 1000.0)));
            int tgtShowKbps = m.TargetBitrateKbps > 0 ? m.TargetBitrateKbps : (curCustomMbps * 1000);
            int encShowKbps = m.EncoderBitrateKbps > 0 ? m.EncoderBitrateKbps : tgtShowKbps;
            int measShowKbps = m.MeasuredRecvKbps > 0 ? m.MeasuredRecvKbps : m.MeasuredSendKbps;
            string fpsTail = m.MeasuredFps > 0.5
                ? string.Format(System.Globalization.CultureInfo.InvariantCulture, " · 实测 {0:F0} fps", m.MeasuredFps)
                : "";
            string customSub = (m.EncoderBitrateKbps > 0 || measShowKbps > 0)
                ? string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "设定 {0:F0}M · 编码生效 {1:F0}M · 实测 {2:F1} Mbps{3}",
                    tgtShowKbps / 1000.0, encShowKbps / 1000.0, measShowKbps / 1000.0, fpsTail)
                : "1 – 200 Mbps 自由拖动与快捷选择";
            items.Add(new CcMenuItem
            {
                Text = activeTier == ControlQualityTier.Custom ? ("自定义码率 (" + curCustomMbps + "M)") : "自定义码率",
                Subtitle = customSub,
                RadioSelected = !m.AutoBitrate && activeTier == ControlQualityTier.Custom,
                IsBitrateSliderSubmenu = true
            });

            items.Add(new CcMenuItem { IsSeparator = true });

            var fpsChoices = new List<int> { 240, 180, 144, 120, 90, 60, 30 };
            if (m.HostDisplayHz > 144 && m.HostDisplayHz <= 240 && !fpsChoices.Contains(m.HostDisplayHz))
            {
                fpsChoices.Add(m.HostDisplayHz);
                fpsChoices.Sort(delegate(int a, int b) { return b.CompareTo(a); });
            }
            foreach (int fps in fpsChoices)
            {
                int cap = fps;
                string hzSub = (m.HostDisplayHz >= 30 && cap > Math.Max(60, m.HostDisplayHz))
                    ? ("受被控端物理屏 " + m.HostDisplayHz + "Hz 限制")
                    : "";
                bool fpsPending = m.ReconfigurePending && m.PendingFps == cap && m.Fps != cap;
                items.Add(new CcMenuItem
                {
                    Text = fpsPending ? (cap + " 帧 · 切换中…") : (cap + " 帧"),
                    Subtitle = hzSub,
                    RadioSelected = m.Fps == cap,
                    OnClick = delegate { if (m.OnSelectFps != null) m.OnSelectFps(cap); }
                });
            }

            items.Add(new CcMenuItem { IsSeparator = true });

            bool pendHevc = m.ReconfigurePending && m.PendingTrueColor && !m.TrueColor;
            bool pendAvc = m.ReconfigurePending && !m.PendingTrueColor && m.TrueColor;
            items.Add(new CcMenuItem
            {
                Text = pendHevc ? "高效画质 (H.265) · 切换中…" : "高效画质 (H.265)",
                Subtitle = "HEVC NV12 4:2:0 编码 · 同码率更清晰省带宽",
                RadioSelected = m.TrueColor,
                OnClick = delegate { if (m.OnSelectTrueColor != null) m.OnSelectTrueColor(true); }
            });
            items.Add(new CcMenuItem
            {
                Text = pendAvc ? "标准兼容 (H.264) · 切换中…" : "标准兼容 (H.264)",
                Subtitle = "AVC NV12 4:2:0 编码 · 广泛硬件兼容",
                RadioSelected = !m.TrueColor,
                OnClick = delegate { if (m.OnSelectTrueColor != null) m.OnSelectTrueColor(false); }
            });

            items.Add(new CcMenuItem { IsSeparator = true });
            items.Add(new CcMenuItem
            {
                Text = "出画节拍：低延迟直出",
                Subtitle = "最新帧优先，输入跟手优先（办公 / 常规推荐）",
                RadioSelected = m.PacingMode == 0,
                OnClick = delegate { if (m.OnSelectPacingMode != null) m.OnSelectPacingMode(0); }
            });
            items.Add(new CcMenuItem
            {
                Text = "出画节拍：平滑出画",
                Subtitle = "减少解码后主动跳帧，压低高刷帧间隔抖动（游戏 / 滚动）",
                RadioSelected = m.PacingMode == 1,
                OnClick = delegate { if (m.OnSelectPacingMode != null) m.OnSelectPacingMode(1); }
            });

            items.Add(new CcMenuItem { IsSeparator = true });

            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Quality,
                Text = "画面锐化 (RCAS)",
                Subtitle = m.SharpnessPreset < 0 ? "当前：自动匹配画质档位" : (m.SharpnessPreset == 0 ? "当前：关闭" : ("当前：" + m.SharpnessPreset + "% · 实时生效")),
                SubmenuBuilder = delegate
                {
                    var sh = new List<CcMenuItem>();
                    var presets = new[]
                    {
                        Tuple.Create(-1, "自动匹配（推荐）", "随高清 / 超清 / 原画与码率自适应调节"),
                        Tuple.Create(0, "关闭锐化 (0%)", "纯 Lanczos-2 采样，零边缘增强"),
                        Tuple.Create(24, "柔和锐化 (24%)", "轻微提亮桌面小字与细线条"),
                        Tuple.Create(46, "清晰锐化 (46%)", "高对比文本与 UI 边缘清晰锐利"),
                        Tuple.Create(70, "极锐增强 (70%)", "高分辨率代码 / 表格极致锐度")
                    };
                    foreach (var p in presets)
                    {
                        int capVal = p.Item1;
                        sh.Add(new CcMenuItem
                        {
                            Text = p.Item2,
                            Subtitle = p.Item3,
                            RadioSelected = m.SharpnessPreset == capVal,
                            OnClick = delegate { if (m.OnSelectSharpnessPreset != null) m.OnSelectSharpnessPreset(capVal); }
                        });
                    }
                    return sh;
                }
            });

            items.Add(new CcMenuItem { IsSeparator = true });

            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Activity,
                Text = "导出帧间隔体检报告 (P50/P95/P99)",
                Subtitle = "保存当前 DXGI 出画率、三路丢帧归因与弹层状态 CSV/Markdown (Ctrl+Alt+Shift+D)",
                OnClick = m.OnExportPacingBenchmark
            });
            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Activity,
                Text = "弱网抗丢包",
                Subtitle = "720p · 30 帧 · 3.5 Mbps，自适应码率",
                OnClick = m.OnSelectWeakNetwork
            });
            return items;
        }

        private static List<CcMenuItem> BuildWindowSubmenu(StreamControlCenterModel m)
        {
            var items = new List<CcMenuItem>();
            items.Add(new CcMenuItem
            {
                Text = "拉伸铺满",
                RadioSelected = m.ScaleMode == 2,
                OnClick = delegate
                {
                    if (m.OnSelectScaleMode != null) m.OnSelectScaleMode(2);
                    else if (m.OnSelectAspectFit != null) m.OnSelectAspectFit(true);
                }
            });
            items.Add(new CcMenuItem
            {
                Text = "等比居中（保留原比例）",
                RadioSelected = m.ScaleMode == 1,
                OnClick = delegate
                {
                    if (m.OnSelectScaleMode != null) m.OnSelectScaleMode(1);
                    else if (m.OnSelectAspectFit != null) m.OnSelectAspectFit(true);
                }
            });
            items.Add(new CcMenuItem
            {
                Text = "实际大小 1:1",
                RadioSelected = m.ScaleMode == 0,
                OnClick = delegate
                {
                    if (m.OnSelectScaleMode != null) m.OnSelectScaleMode(0);
                    else if (m.OnSelectAspectFit != null) m.OnSelectAspectFit(false);
                }
            });

            items.Add(new CcMenuItem { IsSeparator = true });

            items.Add(new CcMenuItem
            {
                Icon = CcIcon.MiniWindow,
                Text = m.MiniWindowMode ? "退出小窗模式" : "小窗模式",
                Shortcut = "Ctrl+Alt+U",
                CheckSelected = m.MiniWindowMode,
                OnClick = delegate { if (m.OnToggleMiniWindow != null) m.OnToggleMiniWindow(); }
            });
            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Opacity,
                Text = "小窗不透明度",
                SubmenuBuilder = delegate
                {
                    var ops = new List<CcMenuItem>();
                    foreach (int pct in new[] { 100, 90, 80, 70, 60, 50 })
                    {
                        int cap = pct;
                        ops.Add(new CcMenuItem
                        {
                            Text = cap + "%",
                            RadioSelected = m.MiniWindowOpacity == cap,
                            OnClick = delegate { if (m.OnSelectMiniOpacity != null) m.OnSelectMiniOpacity(cap); }
                        });
                    }
                    return ops;
                }
            });
            return items;
        }

        private static List<CcMenuItem> BuildSecuritySubmenu(StreamControlCenterModel m)
        {
            var items = new List<CcMenuItem>();
            items.Add(new CcMenuItem
            {
                Text = m.DisconnectPolicyPending && m.DisconnectPolicyPendingLock != m.LockHostOnDisconnect
                    ? "远程结束后，被控端自动锁屏（等待确认…）"
                    : "远程结束后，被控端自动锁屏",
                Enabled = !m.DisconnectPolicyPending,
                CheckSelected = m.LockHostOnDisconnect,
                OnClick = delegate { if (m.OnToggleLockHostOnDisconnect != null) m.OnToggleLockHostOnDisconnect(!m.LockHostOnDisconnect); }
            });
            items.Add(new CcMenuItem
            {
                Text = m.MuteHostPending
                    ? (m.MuteHostPendingTarget ? "被控端静音运行（正在等待确认…）" : "被控端同步发声（正在等待确认…）")
                    : "被控端静音运行",
                Subtitle = "开启后等待被控端确认静音扬声器，控制端仍能正常播放声音。",
                Enabled = !m.MuteHostPending,
                CheckSelected = m.MuteHostAudio,
                OnClick = delegate { if (m.OnToggleMuteHostAudio != null) m.OnToggleMuteHostAudio(!m.MuteHostAudio); }
            });
            items.Add(new CcMenuItem
            {
                Text = m.DisconnectPolicyPending && m.DisconnectPolicyPendingRestore != m.RestoreHostAudioOnDisconnect
                    ? "远程结束后，恢复被控端声音设置（等待确认…）"
                    : "远程结束后，恢复被控端声音设置",
                Enabled = m.MuteHostAudio && !m.DisconnectPolicyPending,
                CheckSelected = m.MuteHostAudio && m.RestoreHostAudioOnDisconnect,
                OnClick = delegate { if (m.OnToggleRestoreHostAudio != null) m.OnToggleRestoreHostAudio(!m.RestoreHostAudioOnDisconnect); }
            });

            items.Add(new CcMenuItem { IsSeparator = true });

            items.Add(new CcMenuItem
            {
                Icon = CcIcon.PrivacyEye,
                Text = m.PrivacyPending
                    ? (m.PrivacyPendingTarget ? "被控端防窥模式（开启确认中…）" : "被控端防窥模式（关闭确认中…）")
                    : (m.RemotePrivacyActive ? "被控端防窥模式（已确认遮罩）" : "被控端防窥模式"),
                SubmenuBuilder = delegate
                {
                    var p = new List<CcMenuItem>();
                    p.Add(new CcMenuItem
                    {
                        Text = m.PrivacyPending && m.PrivacyPendingTarget ? "正在开启防窥（等待被控端确认…）" : "立即开启被控端防窥",
                        Enabled = !m.PrivacyPending,
                        CheckSelected = m.RemotePrivacyActive,
                        OnClick = delegate { if (m.OnSetRemotePrivacyNow != null) m.OnSetRemotePrivacyNow(true); }
                    });
                    p.Add(new CcMenuItem
                    {
                        Text = m.PrivacyPending && !m.PrivacyPendingTarget ? "正在关闭防窥（等待被控端确认…）" : "立即关闭被控端防窥",
                        Enabled = !m.PrivacyPending,
                        CheckSelected = !m.RemotePrivacyActive,
                        OnClick = delegate { if (m.OnSetRemotePrivacyNow != null) m.OnSetRemotePrivacyNow(false); }
                    });
                    p.Add(new CcMenuItem { IsSeparator = true });
                    p.Add(new CcMenuItem
                    {
                        Text = "被控连接瞬间自动进入防窥模式",
                        Subtitle = "客户端启用后，每次连接成功将立即通知被控端进入防窥屏。",
                        CheckSelected = m.AutoRemotePrivacyOnConnect,
                        OnClick = delegate { if (m.OnToggleAutoRemotePrivacy != null) m.OnToggleAutoRemotePrivacy(!m.AutoRemotePrivacyOnConnect); }
                    });
                    p.Add(new CcMenuItem { IsSeparator = true });
                    p.Add(new CcMenuItem
                    {
                        Text = m.LocalPrivacyActive ? "关闭本机防窥壁纸" : "开启本机防窥壁纸",
                        Shortcut = "Ctrl+Alt+Shift+P",
                        CheckSelected = m.LocalPrivacyActive,
                        OnClick = delegate { if (m.OnToggleLocalPrivacy != null) m.OnToggleLocalPrivacy(); }
                    });
                    return p;
                }
            });
            return items;
        }

        private static List<CcMenuItem> BuildPeripheralSubmenu(StreamControlCenterModel m, StreamControlCenterSession session)
        {
            var items = new List<CcMenuItem>();
            items.Add(new CcMenuItem { IsHeader = true, Text = "键盘" });
            items.Add(new CcMenuItem
            {
                Text = "发送系统快捷键到被控端",
                Subtitle = "开启时，系统快捷键（如 Alt+Tab、Win 键）将传给被控端。BoBo 退出与释放鼠标快捷键始终本地生效。",
                CheckSelected = m.SendSystemShortcuts,
                OnClick = delegate { if (m.OnToggleSendSystemShortcuts != null) m.OnToggleSendSystemShortcuts(!m.SendSystemShortcuts); }
            });
            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Keyboard,
                Text = "配置快捷键",
                OnClick = delegate { ShowShortcutsHelpDialog(); }
            });

            items.Add(new CcMenuItem { IsSeparator = true });
            items.Add(new CcMenuItem { IsHeader = true, Text = "鼠标" });
            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Mouse,
                Text = "鼠标模式",
                SubmenuBuilder = delegate
                {
                    var modes = new List<CcMenuItem>();
                    modes.Add(new CcMenuItem
                    {
                        Text = "自由指针模式 (推荐办公)",
                        Subtitle = "指针可自由移出窗口并直接点击悬浮球与本机任务栏。",
                        RadioSelected = m.MouseMode == ControlMouseMode.Free,
                        OnClick = delegate { if (m.OnSelectMouseMode != null) m.OnSelectMouseMode(ControlMouseMode.Free); }
                    });
                    modes.Add(new CcMenuItem
                    {
                        Text = "锁鼠游戏模式 (FPS 视角)",
                        Subtitle = "隐藏指针并启用相对移动；随时轻按 Ctrl+Alt 立即释放鼠标。",
                        RadioSelected = m.MouseMode == ControlMouseMode.Locked,
                        OnClick = delegate { if (m.OnSelectMouseMode != null) m.OnSelectMouseMode(ControlMouseMode.Locked); }
                    });
                    modes.Add(new CcMenuItem
                    {
                        Text = "仅查看模式 (禁止输入)",
                        Subtitle = "暂停向被控端发送键鼠事件，防止误操作。",
                        RadioSelected = m.MouseMode == ControlMouseMode.ViewOnly,
                        OnClick = delegate { if (m.OnSelectMouseMode != null) m.OnSelectMouseMode(ControlMouseMode.ViewOnly); }
                    });
                    return modes;
                }
            });

            items.Add(new CcMenuItem { IsSeparator = true });
            items.Add(new CcMenuItem { IsHeader = true, Text = "麦克风" });
            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Mic,
                Text = "开启麦克风",
                Subtitle = "Moonlight 串流暂不承载上行语音，建议配合语音工具或 RustDesk 音频通道。",
                CheckSelected = m.MicEnabled,
                OnClick = delegate { if (m.OnToggleMic != null) m.OnToggleMic(); }
            });

            return items;
        }

        private static List<CcMenuItem> BuildFileTransferSubmenu(StreamControlCenterModel m)
        {
            var items = new List<CcMenuItem>();
            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Send,
                Text = "发送文件到被控端",
                Subtitle = "支持多选文件或直接拖入串流窗口（断点续传 + SHA-256 校验）",
                OnClick = delegate { if (m.OnSendFilesToRemote != null) m.OnSendFilesToRemote(); }
            });
            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Download,
                Text = "从被控端取回文件",
                Subtitle = "浏览远端磁盘与常用目录并批量下载至本机（下载\\BoBoRemote）",
                OnClick = delegate { if (m.OnPullFilesFromRemote != null) m.OnPullFilesFromRemote(); }
            });
            items.Add(new CcMenuItem { IsSeparator = true });
            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Folder,
                Text = "打开本机接收文件夹",
                OnClick = delegate { if (m.OnOpenReceivedFilesFolder != null) m.OnOpenReceivedFilesFolder(); }
            });
            return items;
        }

        private static List<CcMenuItem> BuildToolsSubmenu(StreamControlCenterModel m)
        {
            var items = new List<CcMenuItem>();
            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Keyboard,
                Text = "远程任务管理器",
                Shortcut = "Ctrl+Shift+Esc",
                OnClick = delegate { if (m.OnSendRemoteKeys != null) m.OnSendRemoteKeys(new[] { 0x11, 0x10, 0x1B }); }
            });
            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Shield,
                Text = "发送 Ctrl+Alt+Del",
                OnClick = delegate { if (m.OnSendRemoteKeys != null) m.OnSendRemoteKeys(new[] { 0x11, 0x12, 0x2E }); }
            });
            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Window,
                Text = "显示远程桌面",
                Shortcut = "Win+D",
                OnClick = delegate { if (m.OnSendRemoteKeys != null) m.OnSendRemoteKeys(new[] { 0x5B, 0x44 }); }
            });
            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Lock,
                Text = "立即锁定被控端屏幕",
                Shortcut = "Win+L",
                OnClick = delegate
                {
                    if (m.OnLockRemoteScreen != null) m.OnLockRemoteScreen();
                    else if (m.OnSendRemoteKeys != null) m.OnSendRemoteKeys(new[] { 0x5B, 0x4C });
                }
            });
            items.Add(new CcMenuItem { IsSeparator = true });
            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Screenshot,
                Text = "远端区域截图",
                Shortcut = "Win+Shift+S",
                OnClick = delegate
                {
                    if (m.OnRemoteRegionScreenshot != null) m.OnRemoteRegionScreenshot();
                    else if (m.OnSendRemoteKeys != null) m.OnSendRemoteKeys(new[] { 0x5B, 0xA0, 0x53 });
                }
            });
            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Clipboard,
                Text = m.ClipboardSyncPending
                    ? (m.ClipboardSyncPendingTarget ? "双向自动同步剪贴板（开启确认中…）" : "双向自动同步剪贴板（暂停确认中…）")
                    : "双向自动同步剪贴板（文本 / 截图）",
                Subtitle = m.IsSessionOnly
                    ? "临时协助默认关闭，开启或暂停需等待双端确认生效"
                    : "双端协商开关：暂停后两端均停止发送，开启后自动防回环互通",
                Enabled = !m.ClipboardSyncPending,
                CheckSelected = m.AutoClipboardSync,
                OnClick = delegate { if (m.OnToggleAutoClipboardSync != null) m.OnToggleAutoClipboardSync(!m.AutoClipboardSync); }
            });
            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Clipboard,
                Text = "立即推送本机剪贴板到远端（文本 / 图片）",
                OnClick = delegate { if (m.OnSendClipboardText != null) m.OnSendClipboardText(); }
            });
            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Screenshot,
                Text = "截屏保存当前画面（存至本机）",
                OnClick = delegate { if (m.OnCaptureScreenshot != null) m.OnCaptureScreenshot(); }
            });
            items.Add(new CcMenuItem { IsSeparator = true });
            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Home,
                Text = "返回 BoBo远程 主界面",
                OnClick = delegate { if (m.OnRestoreMainWindow != null) m.OnRestoreMainWindow(); }
            });
            return items;
        }

        private static List<CcMenuItem> BuildMoreSubmenu(StreamControlCenterModel m)
        {
            var items = new List<CcMenuItem>();
            items.Add(new CcMenuItem
            {
                Icon = CcIcon.Activity,
                Text = "显示网络状态",
                Subtitle = m.ConnectionRoute,
                CheckSelected = m.ShowNetworkStats,
                OnClick = delegate { if (m.OnToggleNetworkStats != null) m.OnToggleNetworkStats(!m.ShowNetworkStats); }
            });
            items.Add(new CcMenuItem
            {
                Text = "全屏状态隐藏悬浮球",
                Shortcut = "Ctrl+Alt+G",
                CheckSelected = m.HideFloatBallInFullscreen,
                OnClick = delegate { if (m.OnToggleHideFloatBallInFullscreen != null) m.OnToggleHideFloatBallInFullscreen(!m.HideFloatBallInFullscreen); }
            });
            items.Add(new CcMenuItem
            {
                Text = "窗口模式也显示悬浮球",
                CheckSelected = m.ShowFloatBallInWindowed,
                OnClick = delegate { if (m.OnToggleShowFloatBallInWindowed != null) m.OnToggleShowFloatBallInWindowed(!m.ShowFloatBallInWindowed); }
            });
            return items;
        }

        internal static Size MeasureShortcutsDialogSize(float dpiScale, out int descColW, out int keyColW, out int rowH)
        {
            float s = Math.Max(1f, Math.Min(2.5f, dpiScale));
            Font descFont = Theme.GetFont(Theme.TextSize.Body);
            Font keyFont = new Font("Consolas", 9.0f, FontStyle.Bold);
            try
            {
                const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
                int maxDesc = (int)Math.Round(220f * s);
                int maxKey = (int)Math.Round(180f * s);
                int maxLineH = (int)Math.Round(18f * s);
                string[,] rows = GetShortcutsHelpRows();
                for (int i = 0; i < rows.GetLength(0); i++)
                {
                    Size ds = TextRenderer.MeasureText(rows[i, 0], descFont, new Size(int.MaxValue, 64), flags);
                    Size ks = TextRenderer.MeasureText(rows[i, 1], keyFont, new Size(int.MaxValue, 64), flags);
                    if (ds.Width > maxDesc) maxDesc = ds.Width;
                    if (ks.Width > maxKey) maxKey = ks.Width;
                    if (ds.Height > maxLineH) maxLineH = ds.Height;
                    if (ks.Height > maxLineH) maxLineH = ks.Height;
                }
                descColW = maxDesc + (int)Math.Round(24f * s);
                keyColW = maxKey + (int)Math.Round(26f * s);
                rowH = Math.Max((int)Math.Round(30f * s), maxLineH + (int)Math.Round(12f * s));
                int padX = (int)Math.Round(22f * s);
                int colGap = (int)Math.Round(16f * s);
                int totalW = padX * 2 + descColW + colGap + keyColW;
                int headerBlockH = (int)Math.Round(44f * s);
                int footerH = (int)Math.Round(56f * s);
                int totalH = headerBlockH + rows.GetLength(0) * rowH + footerH + (int)Math.Round(18f * s);
                return new Size(totalW, totalH);
            }
            finally
            {
                keyFont.Dispose();
            }
        }

        private static string[,] GetShortcutsHelpRows()
        {
            return new string[,]
            {
                { "锁鼠模式临时释放鼠标并唤出浮窗", "轻按 Ctrl + Alt" },
                { "切换自由指针 / 锁鼠游戏模式", "Ctrl + Alt + M" },
                { "切换全屏 / 窗口模式", "Ctrl + Alt + F" },
                { "切换小窗置顶模式", "Ctrl + Alt + U" },
                { "全屏状态隐藏 / 显示悬浮球", "Ctrl + Alt + G" },
                { "切换下一个远程屏幕", "Ctrl + Alt + →" },
                { "开关三行性能监测浮层 (OSD)", "Ctrl + Alt + Shift + S" },
                { "强制释放鼠标并展开控制中心", "Ctrl + Alt + Shift + B" },
                { "立即断开并退出远控", "Ctrl + Alt + Shift + Q" },
                { "转发远端截屏与系统热键", "Win+Shift+S / PrtScn / Ctrl+Alt+A" },
                { "保存当前无损高清截屏至本机", "Ctrl + Alt + S" },
                { "实时循环切换 RCAS 画面锐化", "Ctrl + Alt + Shift + R" },
                { "开启 / 退出本机防窥壁纸", "Ctrl + Alt + Shift + P" }
            };
        }

        internal static void ShowShortcutsHelpDialog()
        {
            Point cursor = Cursor.Position;
            Screen scr = Screen.FromPoint(cursor) ?? Screen.PrimaryScreen;
            Rectangle wa = scr != null ? scr.WorkingArea : new Rectangle(0, 0, 1280, 720);
            float dpi = ResolveScaleForAnchor(null, new Rectangle(cursor, new Size(1, 1)));
            int descColW, keyColW, rowH;
            Size idealBody = MeasureShortcutsDialogSize(dpi, out descColW, out keyColW, out rowH);
            int hdrH = Math.Max(36, (int)Math.Round(40f * dpi));
            int bodyW = Math.Min(Math.Max(360, wa.Width - 48), idealBody.Width);
            int bodyH = Math.Min(Math.Max(260, wa.Height - hdrH - 48), idealBody.Height);

            using (var dlg = Theme.CreateUnifiedDialog("BoBo远程 · 远控快捷键说明", bodyW, bodyH, true, null, dpi))
            using (var keyFont = new Font("Consolas", 9.0f, FontStyle.Bold))
            {
                dlg.StartPosition = FormStartPosition.Manual;
                dlg.Location = new Point(
                    wa.Left + Math.Max(16, (wa.Width - dlg.Width) / 2),
                    wa.Top + Math.Max(16, (wa.Height - dlg.Height) / 2));

                int padX = (int)Math.Round(22f * dpi);
                int padTop = (int)Math.Round(14f * dpi);
                int footerH = (int)Math.Round(54f * dpi);
                string[,] rows = GetShortcutsHelpRows();

                var intro = new Label
                {
                    Text = "内置远控快捷键（锁鼠模式下同样始终本地生效）",
                    Font = Theme.GetFont(Theme.TextSize.LabelBold),
                    ForeColor = Theme.Ink,
                    BackColor = Theme.Paper,
                    Dock = DockStyle.Top,
                    Height = (int)Math.Round(34f * dpi),
                    Padding = new Padding(padX, (int)Math.Round(8f * dpi), padX, 0),
                    TextAlign = ContentAlignment.MiddleLeft
                };

                var scrollHost = new Panel
                {
                    Dock = DockStyle.Fill,
                    BackColor = Theme.Paper,
                    AutoScroll = true,
                    Padding = new Padding(padX, (int)Math.Round(6f * dpi), padX, (int)Math.Round(6f * dpi))
                };

                var listPanel = new Panel
                {
                    Location = new Point(padX, (int)Math.Round(4f * dpi)),
                    Size = new Size(Math.Max(300, bodyW - padX * 2 - (idealBody.Height > bodyH ? SystemInformation.VerticalScrollBarWidth + 4 : 0)), rows.GetLength(0) * rowH + (int)Math.Round(4f * dpi)),
                    BackColor = Theme.Paper
                };
                listPanel.Paint += delegate(object s, PaintEventArgs pe)
                {
                    Graphics g = pe.Graphics;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                    const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter;
                    Font descFont = Theme.GetFont(Theme.TextSize.Body);
                    int w = listPanel.ClientSize.Width;
                    int pillPadX = (int)Math.Round(10f * dpi);
                    int pillH = Math.Max((int)Math.Round(22f * dpi), rowH - (int)Math.Round(8f * dpi));

                    for (int i = 0; i < rows.GetLength(0); i++)
                    {
                        int ry = i * rowH;
                        Color rowBg = (i % 2 == 0) ? Theme.Paper : Theme.Workspace;
                        if (i % 2 == 1)
                            Theme.Surface(g, new RectangleF(0f, ry + 1f, w, rowH - 2f), 6f * dpi, rowBg, Color.Transparent);

                        Size ks = TextRenderer.MeasureText(g, rows[i, 1], keyFont, new Size(w, pillH), flags);
                        int pillW = Math.Min(w / 2 + (int)Math.Round(40f * dpi), ks.Width + pillPadX * 2);
                        int pillX = w - pillW - (int)Math.Round(4f * dpi);
                        int pillY = ry + (rowH - pillH) / 2;
                        var pillRect = new Rectangle(pillX, pillY, pillW, pillH);
                        Theme.Surface(g, pillRect, 6f * dpi, Theme.SurfaceSubtle, Theme.Stroke, 1f);
                        TextRenderer.DrawText(g, rows[i, 1], keyFont, pillRect, Theme.Ink, Theme.SurfaceSubtle, flags | TextFormatFlags.HorizontalCenter);

                        int descW = Math.Max(80, pillX - (int)Math.Round(16f * dpi));
                        var descRect = new Rectangle((int)Math.Round(8f * dpi), ry, descW, rowH);
                        TextRenderer.DrawText(g, rows[i, 0], descFont, descRect, Theme.BodyInk, rowBg, flags | TextFormatFlags.EndEllipsis);
                    }
                };
                scrollHost.Controls.Add(listPanel);

                var bottom = new Panel
                {
                    Dock = DockStyle.Bottom,
                    Height = footerH,
                    BackColor = Theme.Paper,
                    Padding = new Padding(padX, (int)Math.Round(10f * dpi), padX, (int)Math.Round(10f * dpi))
                };
                bottom.Paint += delegate(object s, PaintEventArgs pe)
                {
                    using (var pen = new Pen(Theme.Divider, 1f))
                        pe.Graphics.DrawLine(pen, padX, 0, bottom.Width - padX, 0);
                };
                var btnClose = Theme.Action("知道了", Theme.ButtonStyle.Primary);
                btnClose.DialogResult = DialogResult.OK;
                btnClose.Dock = DockStyle.Right;
                btnClose.Width = (int)Math.Round(104f * dpi);
                btnClose.Click += delegate { dlg.DialogResult = DialogResult.OK; dlg.Close(); };
                bottom.Controls.Add(btnClose);

                dlg.BodyHost.Controls.Add(scrollHost);
                dlg.BodyHost.Controls.Add(intro);
                dlg.BodyHost.Controls.Add(bottom);
                dlg.AcceptButton = btnClose;
                dlg.ShowDialog();
            }
        }

        private sealed class OutsideClickFilter : IMessageFilter
        {
            private const int WmLButtonDown = 0x0201;
            private const int WmRButtonDown = 0x0204;
            private const int WmNcLButtonDown = 0x00A1;
            private const int WmKeyDown = 0x0100;
            private readonly StreamControlCenterSession session;

            internal OutsideClickFilter(StreamControlCenterSession session)
            {
                this.session = session;
            }

            public bool PreFilterMessage(ref Message m)
            {
                if (!session.IsOpen) return false;
                if (m.Msg == WmKeyDown)
                {
                    Keys key = (Keys)(int)(m.WParam.ToInt64() & 0xFFFF);
                    bool shift = (Control.ModifierKeys & Keys.Shift) != 0;
                    if (key == Keys.Escape || key == Keys.Up || key == Keys.Down ||
                        key == Keys.Left || key == Keys.Right || key == Keys.Tab ||
                        key == Keys.Home || key == Keys.End || key == Keys.Enter || key == Keys.Space)
                    {
                        return session.HandleKeyDown(key, shift);
                    }
                }
                if (m.Msg == WmLButtonDown || m.Msg == WmRButtonDown || m.Msg == WmNcLButtonDown)
                {
                    if (!session.ContainsScreenPoint(Cursor.Position))
                    {
                        session.CloseAll();
                    }
                }
                return false;
            }
        }
    }

    internal static class StreamPopupWindowHelper
    {
        internal const int WsExTopMost = 0x00000008;
        internal const int WsExToolWindow = 0x00000080;
        internal const int WsExNoActivate = 0x08000000;
        internal const int CsDropShadow = 0x00020000;
        internal const int WmMouseActivate = 0x0021;
        internal const int WmActivateApp = 0x001C;
        internal const int MaNoActivate = 3;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoActivate = 0x0010;
        private static readonly IntPtr HwndTopMost = new IntPtr(-1);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        internal static float ResolveScale()
        {
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                    return Math.Max(1f, Math.Min(2.5f, g.DpiX / 96f));
            }
            catch { return 1f; }
        }

        internal static void ApplyWindowCornersAndRegion(Form form, int radiusPx)
        {
            if (form == null || form.IsDisposed) return;
            try
            {
                int pref = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(form.Handle, 33, ref pref, sizeof(int));
            }
            catch { }
            ApplyRoundedRegion(form, radiusPx);
        }

        internal static void ApplyRoundedRegion(Form form, int radiusPx)
        {
            if (form == null || form.IsDisposed || form.Width <= 4 || form.Height <= 4) return;
            try
            {
                using (var path = Theme.Round(new Rectangle(0, 0, form.Width, form.Height), radiusPx))
                {
                    Region old = form.Region;
                    form.Region = new Region(path);
                    if (old != null) old.Dispose();
                }
            }
            catch { }
        }

        internal static void DisposeRegion(Form form)
        {
            if (form == null) return;
            Region old = form.Region;
            form.Region = null;
            if (old != null) try { old.Dispose(); } catch { }
        }

        internal static void EnsureTopMost(Form form)
        {
            if (form == null || form.IsDisposed || !form.IsHandleCreated) return;
            try { SetWindowPos(form.Handle, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate); }
            catch { }
        }
    }

    /// <summary>
    /// 单个串流控制中心浅色圆角浮层菜单窗口（支持普通列表模式与「声音 → 音量滑块」模式）。
    /// </summary>
    internal sealed class StreamMenuPopupForm : Form
    {
        private const TextFormatFlags SingleLineText = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        private const TextFormatFlags MenuText = SingleLineText | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        private const TextFormatFlags SubtitleText = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        private readonly StreamControlCenterSession session;
        internal readonly int Level;
        private List<CcMenuItem> items;
        private readonly Func<List<CcMenuItem>> itemsBuilder;
        private readonly bool volumeSliderMode;
        private readonly bool bitrateSliderMode;
        private readonly StreamControlCenterModel model;
        private readonly float dpiScale;

        private Rectangle[] itemRects;
        private int[] shortcutWidths;
        private int hoveredIndex = -1;
        private int pressedIndex = -1;
        private int focusedIndex = -1;
        private bool keyboardFocusActive;
        private int openSubmenuIndex = -1;
        private readonly UiTransition entranceOpacity;
        private readonly UiTransition hoverBarY;
        private readonly UiTransition hoverBarH;
        private readonly UiTransition hoverBarAlpha;
        private bool hoverBarInitialized;
        private Color hoverBarColor = Theme.SurfaceSubtle;

        private Rectangle speakerRect;
        private Rectangle sliderTrackRect;
        private readonly UiTransition volumePosition;
        private readonly UiTransition bitratePosition;
        private readonly UiTransition sliderEmphasis;
        private readonly UiTransition speakerHoverTransition;
        private static readonly int[] BitratePresetsMbps = new[] { 20, 50, 80, 120, 160, 200 };
        private readonly Rectangle[] presetRects = new Rectangle[6];
        private int hoveredPresetIndex = -1;
        private int pendingCustomMbps = 50;
        private bool speakerHovered;
        private bool draggingSlider;
        private int sliderDragOffset;
        private int lastNonZeroVolume = 80;

        internal StreamMenuPopupForm(StreamControlCenterSession session, int level, List<CcMenuItem> items, bool volumeSliderMode, StreamControlCenterModel model)
            : this(session, level, items, volumeSliderMode, false, model, 0f)
        {
        }

        internal StreamMenuPopupForm(StreamControlCenterSession session, int level, List<CcMenuItem> items, bool volumeSliderMode, bool bitrateSliderMode, StreamControlCenterModel model)
            : this(session, level, items, volumeSliderMode, bitrateSliderMode, model, 0f)
        {
        }

        internal StreamMenuPopupForm(StreamControlCenterSession session, int level, List<CcMenuItem> items, bool volumeSliderMode, bool bitrateSliderMode, StreamControlCenterModel model, float explicitDpiScale, Func<List<CcMenuItem>> itemsBuilder = null)
        {
            this.session = session;
            this.Level = level;
            this.items = items ?? new List<CcMenuItem>();
            this.itemsBuilder = itemsBuilder;
            this.volumeSliderMode = volumeSliderMode;
            this.bitrateSliderMode = bitrateSliderMode;
            this.model = model ?? new StreamControlCenterModel();
            AccessibleName = volumeSliderMode ? "音量调节滑块" : (bitrateSliderMode ? "码率调节滑块" : "串流控制中心菜单");
            AccessibleRole = AccessibleRole.MenuPopup;
            entranceOpacity = new UiTransition(this, 1f, delegate
            {
                if (!IsDisposed) Opacity = Math.Max(0.05, Math.Min(1.0, entranceOpacity.Value));
            });
            hoverBarY = new UiTransition(this);
            hoverBarH = new UiTransition(this);
            hoverBarAlpha = new UiTransition(this);
            if (volumeSliderMode)
            {
                if (this.model.VolumePercent > 0) lastNonZeroVolume = this.model.VolumePercent;
                volumePosition = new UiTransition(this, EffectiveVolume / 100f);
                sliderEmphasis = new UiTransition(this);
                speakerHoverTransition = new UiTransition(this);
            }
            else if (bitrateSliderMode)
            {
                int srcKbps = !this.model.AutoBitrate && this.model.QualityTier == ControlQualityTier.Custom && this.model.BitrateKbps > 0
                    ? this.model.BitrateKbps
                    : (this.model.CustomBitrateKbps > 0 ? this.model.CustomBitrateKbps : Math.Max(20000, this.model.BitrateKbps));
                pendingCustomMbps = Math.Max(1, Math.Min(200, (int)Math.Round(srcKbps / 1000.0)));
                bitratePosition = new UiTransition(this, (pendingCustomMbps - 1) / 199f);
                sliderEmphasis = new UiTransition(this);
            }

            dpiScale = explicitDpiScale >= 0.9f ? Math.Max(1f, Math.Min(2.5f, explicitDpiScale)) : ResolveScale();
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Theme.Paper;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

            MeasureAndLayout();
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new PopupMenuAccessibleObject(this);
        }

        private sealed class PopupMenuAccessibleObject : ControlAccessibleObject
        {
            private readonly StreamMenuPopupForm owner;
            internal PopupMenuAccessibleObject(StreamMenuPopupForm owner) : base(owner) { this.owner = owner; }
            public override AccessibleRole Role { get { return AccessibleRole.MenuPopup; } }
            public override string Name
            {
                get
                {
                    if (owner.focusedIndex >= 0 && owner.focusedIndex < owner.items.Count)
                    {
                        CcMenuItem it = owner.items[owner.focusedIndex];
                        return (it.Text ?? "") + (it.CheckSelected ? "（已开启）" : (it.RadioSelected ? "（当前选中）" : ""));
                    }
                    return base.Name;
                }
            }
        }

        internal void RefreshFromModel()
        {
            if (IsDisposed) return;
            if (volumeSliderMode)
            {
                if (!draggingSlider)
                {
                    if (model.VolumePercent > 0) lastNonZeroVolume = model.VolumePercent;
                    if (volumePosition != null) volumePosition.MoveTo(EffectiveVolume / 100f, 80);
                    Invalidate();
                }
                return;
            }
            if (bitrateSliderMode)
            {
                if (!draggingSlider)
                {
                    int srcKbps = !model.AutoBitrate && model.QualityTier == ControlQualityTier.Custom && model.BitrateKbps > 0
                        ? model.BitrateKbps
                        : (model.CustomBitrateKbps > 0 ? model.CustomBitrateKbps : Math.Max(20000, model.BitrateKbps));
                    pendingCustomMbps = Math.Max(1, Math.Min(200, (int)Math.Round(srcKbps / 1000.0)));
                    if (bitratePosition != null) bitratePosition.MoveTo((pendingCustomMbps - 1) / 199f, 90);
                    Invalidate();
                }
                return;
            }
            if (itemsBuilder != null)
            {
                List<CcMenuItem> rebuilt = null;
                try { rebuilt = itemsBuilder(); } catch { }
                if (rebuilt != null && rebuilt.Count > 0)
                {
                    items = rebuilt;
                    if (focusedIndex >= items.Count) focusedIndex = items.Count - 1;
                    if (hoveredIndex >= items.Count) hoveredIndex = -1;
                    if (openSubmenuIndex >= items.Count) openSubmenuIndex = -1;
                    MeasureAndLayout();
                }
            }
            Invalidate();
        }

        private void NotifyAccessibilityFocusChanged()
        {
            if (!IsHandleCreated || IsDisposed) return;
            try
            {
                AccessibilityNotifyClients(AccessibleEvents.Focus, 0);
                AccessibilityNotifyClients(AccessibleEvents.NameChange, 0);
            }
            catch { }
        }

        internal void FocusFirstItemForKeyboard()
        {
            keyboardFocusActive = true;
            focusedIndex = FindNextSelectableIndex(-1, 1);
            hoveredIndex = focusedIndex;
            UpdateMenuHoverHighlight();
            NotifyAccessibilityFocusChanged();
        }

        internal void OnChildSubmenuClosed()
        {
            openSubmenuIndex = -1;
            if (focusedIndex >= 0) hoveredIndex = focusedIndex;
            UpdateMenuHoverHighlight();
        }

        private int FindNextSelectableIndex(int startIndex, int dir)
        {
            if (items == null || items.Count == 0) return -1;
            int n = items.Count;
            int cur = startIndex;
            for (int step = 0; step < n; step++)
            {
                cur = (cur + dir + n) % n;
                CcMenuItem it = items[cur];
                if (!it.IsSeparator && !it.IsHeader && it.Enabled) return cur;
            }
            return -1;
        }

        internal bool HandleKeyDown(Keys code, bool shift)
        {
            if (volumeSliderMode)
            {
                if (code == Keys.Left || code == Keys.Down) { SetVolume(EffectiveVolume - 5, true); return true; }
                if (code == Keys.Right || code == Keys.Up) { SetVolume(EffectiveVolume + 5, true); return true; }
                if (code == Keys.Space || code == Keys.Enter)
                {
                    SetVolume(EffectiveVolume == 0 ? Math.Max(15, lastNonZeroVolume) : 0, true);
                    return true;
                }
                return true;
            }
            if (bitrateSliderMode)
            {
                if (code == Keys.Left || code == Keys.Down) { CommitCustomBitrate(pendingCustomMbps - 5, true); return true; }
                if (code == Keys.Right || code == Keys.Up) { CommitCustomBitrate(pendingCustomMbps + 5, true); return true; }
                return true;
            }

            if (code == Keys.Down || (code == Keys.Tab && !shift))
            {
                keyboardFocusActive = true;
                focusedIndex = FindNextSelectableIndex(focusedIndex < 0 ? hoveredIndex : focusedIndex, 1);
                hoveredIndex = focusedIndex;
                UpdateMenuHoverHighlight();
                NotifyAccessibilityFocusChanged();
                return true;
            }
            if (code == Keys.Up || (code == Keys.Tab && shift))
            {
                keyboardFocusActive = true;
                int seed = focusedIndex < 0 ? (hoveredIndex < 0 ? 0 : hoveredIndex) : focusedIndex;
                focusedIndex = FindNextSelectableIndex(seed, -1);
                hoveredIndex = focusedIndex;
                UpdateMenuHoverHighlight();
                NotifyAccessibilityFocusChanged();
                return true;
            }
            if (code == Keys.Home)
            {
                keyboardFocusActive = true;
                focusedIndex = FindNextSelectableIndex(-1, 1);
                hoveredIndex = focusedIndex;
                UpdateMenuHoverHighlight();
                NotifyAccessibilityFocusChanged();
                return true;
            }
            if (code == Keys.End)
            {
                keyboardFocusActive = true;
                focusedIndex = FindNextSelectableIndex(0, -1);
                hoveredIndex = focusedIndex;
                UpdateMenuHoverHighlight();
                NotifyAccessibilityFocusChanged();
                return true;
            }
            if (code == Keys.Left)
            {
                if (Level > 0 && session != null)
                {
                    session.CloseFromLevel(Level);
                }
                return true;
            }
            if (code == Keys.Right || code == Keys.Enter || code == Keys.Space)
            {
                int idx = focusedIndex >= 0 ? focusedIndex : hoveredIndex;
                if (idx < 0 || idx >= items.Count)
                {
                    FocusFirstItemForKeyboard();
                    return true;
                }
                CcMenuItem it = items[idx];
                if (it.IsSeparator || it.IsHeader || !it.Enabled) return true;
                if (it.IsVolumeSliderSubmenu || it.IsBitrateSliderSubmenu || it.SubmenuBuilder != null)
                {
                    if (session != null)
                    {
                        openSubmenuIndex = idx;
                        session.OpenSubmenu(Level, RectangleToScreen(itemRects[idx]), it, Owner, true);
                    }
                    return true;
                }
                if (code == Keys.Enter || code == Keys.Space)
                {
                    Action act = it.OnClick;
                    if (it.CloseOnClick && session != null) session.CloseAll();
                    if (act != null) { try { act(); } catch { } }
                    return true;
                }
                return true;
            }
            return false;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (Level == 0 && UiTransition.AreAnimationsEnabled() && Left > -2000 && Top > -2000)
            {
                Opacity = 0.86;
                entranceOpacity.RestartFrom(0.86f, 1f, 55, UiEase.EaseOutQuint);
            }
            else
            {
                Opacity = 1.0;
                entranceOpacity.SnapTo(1f);
            }
        }

        private static float ResolveScale() { return StreamPopupWindowHelper.ResolveScale(); }

        private int S(float px) { return Math.Max(1, (int)Math.Round(px * dpiScale)); }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= StreamPopupWindowHelper.WsExTopMost | StreamPopupWindowHelper.WsExToolWindow | StreamPopupWindowHelper.WsExNoActivate;
                cp.ClassStyle |= StreamPopupWindowHelper.CsDropShadow;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            StreamPopupWindowHelper.ApplyWindowCornersAndRegion(this, S(10));
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == StreamPopupWindowHelper.WmMouseActivate)
            {
                m.Result = new IntPtr(StreamPopupWindowHelper.MaNoActivate);
                return;
            }
            if (m.Msg == StreamPopupWindowHelper.WmActivateApp && m.WParam == IntPtr.Zero && session != null && session.IsOpen)
            {
                session.CloseAll();
            }
            base.WndProc(ref m);
        }

        internal void EnsureTopMost() { StreamPopupWindowHelper.EnsureTopMost(this); }

        private void ApplyRoundedRegion() { StreamPopupWindowHelper.ApplyRoundedRegion(this, S(10)); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) StreamPopupWindowHelper.DisposeRegion(this);
            base.Dispose(disposing);
        }

        private void MeasureAndLayout()
        {
            if (volumeSliderMode)
            {
                Size = new Size(S(322), S(54));
                speakerRect = new Rectangle(S(14), S(11), S(32), S(32));
                sliderTrackRect = new Rectangle(S(96), S(24), S(164), S(6));
                return;
            }
            if (bitrateSliderMode)
            {
                Size = new Size(S(344), S(124));
                sliderTrackRect = new Rectangle(S(18), S(47), S(308), S(6));
                int gap = S(6);
                int left = S(16);
                int chipW = (Width - left * 2 - gap * 5) / 6;
                for (int i = 0; i < BitratePresetsMbps.Length; i++)
                {
                    presetRects[i] = new Rectangle(left + i * (chipW + gap), S(68), chipW, S(24));
                }
                return;
            }

            int padY = S(8);
            int padX = S(6);
            int minW = Level == 0 ? S(286) : S(246);
            int maxW = S(340);
            int textLeft = S(40);
            int subtitleRight = S(14);
            Font mainFont = Theme.GetFont(Theme.TextSize.Label);
            Font smallFont = Theme.GetFont(Theme.TextSize.Small);
            Font headerFont = Theme.GetFont(Theme.TextSize.LabelBold);
            var unconstrained = new Size(int.MaxValue, int.MaxValue);
            itemRects = new Rectangle[items.Count];
            shortcutWidths = new int[items.Count];

            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
            {
                int measuredMaxW = minW;
                for (int i = 0; i < items.Count; i++)
                {
                    CcMenuItem item = items[i];
                    if (item.IsSeparator) continue;
                    Font font = item.IsHeader ? headerFont : mainFont;
                    int titleWidth = TextRenderer.MeasureText(g, item.Text, font, unconstrained, SingleLineText).Width;
                    if (!string.IsNullOrEmpty(item.Shortcut))
                    {
                        int width = TextRenderer.MeasureText(g, item.Shortcut, smallFont, unconstrained, SingleLineText).Width;
                        shortcutWidths[i] = Math.Min(S(112), width + S(2));
                    }
                    int left = item.IsHeader ? S(12) : textLeft;
                    int candidate = padX * 2 + left + titleWidth + TextRightReserve(item, i) + S(2);
                    if (!string.IsNullOrEmpty(item.Subtitle)) candidate = Math.Max(candidate, S(292));
                    measuredMaxW = Math.Max(measuredMaxW, candidate);
                }

                int finalW = Math.Min(maxW, measuredMaxW);
                int itemWidth = finalW - padX * 2;
                int y = padY;
                for (int i = 0; i < items.Count; i++)
                {
                    CcMenuItem item = items[i];
                    if (item.IsSeparator)
                    {
                        itemRects[i] = new Rectangle(S(12), y, finalW - S(24), S(11));
                        y += S(11);
                        continue;
                    }

                    int height = item.IsHeader ? S(26) : S(38);
                    if (!item.IsHeader && !string.IsNullOrEmpty(item.Subtitle))
                    {
                        var available = new Size(itemWidth - textLeft - subtitleRight, int.MaxValue);
                        int subtitleHeight = TextRenderer.MeasureText(g, item.Subtitle, smallFont, available, SubtitleText).Height;
                        height = S(34) + subtitleHeight + S(8);
                    }
                    itemRects[i] = new Rectangle(padX, y, itemWidth, height);
                    y += height + (item.IsHeader ? 0 : S(1));
                }
                Size = new Size(finalW, y + padY);
            }
        }

        private int TextRightReserve(CcMenuItem item, int index)
        {
            bool hasSub = item.SubmenuBuilder != null || item.IsVolumeSliderSubmenu || item.IsBitrateSliderSubmenu;
            if (shortcutWidths[index] > 0)
                return S(12) + shortcutWidths[index] + (hasSub ? S(24) : S(10));
            return hasSub ? S(26) : S(12);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (volumeSliderMode)
            {
                if (draggingSlider) UpdateVolumeFromX(e.X - sliderDragOffset, false);
                UpdateSliderHover(e.Location);
                return;
            }
            if (bitrateSliderMode)
            {
                if (draggingSlider) UpdatePendingBitrateFromX(e.X - sliderDragOffset, false);
                UpdateBitrateSliderHover(e.Location);
                return;
            }

            int hit = HitTest(e.Location);
            if (hit != hoveredIndex)
            {
                hoveredIndex = hit;

                if (hit >= 0 && hit < items.Count)
                {
                    CcMenuItem it = items[hit];
                    if (it.IsVolumeSliderSubmenu || it.IsBitrateSliderSubmenu || it.SubmenuBuilder != null)
                    {
                        if (session != null && openSubmenuIndex != hit)
                        {
                            openSubmenuIndex = hit;
                            Rectangle screenRow = RectangleToScreen(itemRects[hit]);
                            session.OpenSubmenu(Level, screenRow, it, Owner);
                        }
                    }
                    else if (!it.IsSeparator && !it.IsHeader)
                    {
                        openSubmenuIndex = -1;
                        if (session != null) session.CloseFromLevel(Level + 1);
                    }
                }
                UpdateMenuHoverHighlight();
            }
            Cursor = (hit >= 0 && hit < items.Count && !items[hit].IsSeparator && !items[hit].IsHeader && items[hit].Enabled)
                ? Cursors.Hand
                : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (volumeSliderMode)
                UpdateSliderHover(new Point(-1, -1));
            else if (bitrateSliderMode)
                UpdateBitrateSliderHover(new Point(-1, -1));
            else if (openSubmenuIndex < 0)
            {
                hoveredIndex = -1;
                UpdateMenuHoverHighlight();
            }
        }

        private void UpdateMenuHoverHighlight()
        {
            int active = (hoveredIndex >= 0 && hoveredIndex < items.Count && !items[hoveredIndex].IsSeparator && !items[hoveredIndex].IsHeader && items[hoveredIndex].Enabled)
                ? hoveredIndex
                : (openSubmenuIndex >= 0 && openSubmenuIndex < items.Count && !items[openSubmenuIndex].IsSeparator && !items[openSubmenuIndex].IsHeader && items[openSubmenuIndex].Enabled)
                    ? openSubmenuIndex
                    : -1;
            if (active >= 0)
            {
                Rectangle row = itemRects[active];
                CcMenuItem item = items[active];
                hoverBarColor = item.IsDanger ? Theme.AlertLight : active == openSubmenuIndex ? Theme.AccentLight : Theme.SurfaceSubtle;
                if (!hoverBarInitialized || hoverBarAlpha.Value <= 0.02f)
                {
                    hoverBarInitialized = true;
                    hoverBarY.SnapTo(row.Top);
                    hoverBarH.SnapTo(row.Height);
                }
                else
                {
                    hoverBarY.AnimateTo(row.Top, 130, UiEase.EaseOutQuint);
                    hoverBarH.AnimateTo(row.Height, 130, UiEase.EaseOutQuint);
                }
                hoverBarAlpha.AnimateTo(1f, 110, UiEase.EaseOutExpo);
            }
            else
            {
                hoverBarAlpha.AnimateTo(0f, 110, UiEase.EaseOutExpo);
            }
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            if (volumeSliderMode)
            {
                if (speakerRect.Contains(e.Location))
                {
                    SetVolume(EffectiveVolume == 0 ? Math.Max(15, lastNonZeroVolume) : 0, true);
                }
                else if (IsOverSlider(e.Location))
                {
                    bool thumbHit = Math.Abs(e.X - SliderThumbX(volumePosition.Value)) <= S(9);
                    if (thumbHit) volumePosition.MoveTo(volumePosition.Value, 0);
                    sliderDragOffset = thumbHit ? e.X - SliderThumbX(volumePosition.Value) : 0;
                    draggingSlider = true;
                    Capture = true;
                    UpdateSliderHover(e.Location);
                    if (!thumbHit) UpdateVolumeFromX(e.X, true);
                }
                return;
            }
            if (bitrateSliderMode)
            {
                for (int i = 0; i < presetRects.Length; i++)
                {
                    if (presetRects[i].Contains(e.Location))
                    {
                        CommitCustomBitrate(BitratePresetsMbps[i], true);
                        return;
                    }
                }
                if (IsOverSlider(e.Location))
                {
                    bool thumbHit = Math.Abs(e.X - SliderThumbX(bitratePosition.Value)) <= S(10);
                    if (thumbHit) bitratePosition.MoveTo(bitratePosition.Value, 0);
                    sliderDragOffset = thumbHit ? e.X - SliderThumbX(bitratePosition.Value) : 0;
                    draggingSlider = true;
                    Capture = true;
                    UpdateBitrateSliderHover(e.Location);
                    if (!thumbHit) UpdatePendingBitrateFromX(e.X, true);
                }
                return;
            }

            int hit = HitTest(e.Location);
            if (hit < 0 || hit >= items.Count) return;
            CcMenuItem it = items[hit];
            if (it.IsSeparator || it.IsHeader || !it.Enabled) return;

            if (it.IsVolumeSliderSubmenu || it.IsBitrateSliderSubmenu || it.SubmenuBuilder != null)
            {
                if (session != null)
                {
                    openSubmenuIndex = hit;
                    focusedIndex = hit;
                    session.OpenSubmenu(Level, RectangleToScreen(itemRects[hit]), it, Owner);
                }
                return;
            }

            // Arm on MouseDown and commit ONLY on MouseUp inside the same item bounds (prevents accidental clicks on Exit/danger actions!)
            pressedIndex = hit;
            focusedIndex = hit;
            Capture = true;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (draggingSlider)
            {
                draggingSlider = false;
                Capture = false;
                if (bitrateSliderMode)
                {
                    UpdateBitrateSliderHover(e.Location);
                    CommitCustomBitrate(pendingCustomMbps, true);
                }
                else
                {
                    UpdateSliderHover(e.Location);
                }
                return;
            }
            int armed = pressedIndex;
            pressedIndex = -1;
            Capture = false;
            int hit = HitTest(e.Location);
            Invalidate();
            if (armed >= 0 && armed == hit && armed < items.Count)
            {
                CcMenuItem it = items[armed];
                if (!it.IsSeparator && !it.IsHeader && it.Enabled)
                {
                    Action act = it.OnClick;
                    if (it.CloseOnClick && session != null) session.CloseAll();
                    if (act != null)
                    {
                        try { act(); } catch { }
                    }
                }
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (bitrateSliderMode)
            {
                int delta = e.Delta >= 0 ? 5 : -5;
                CommitCustomBitrate(pendingCustomMbps + delta, true);
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!draggingSlider || Capture) return;
            draggingSlider = false;
            Point pt = IsHandleCreated ? PointToClient(Cursor.Position) : new Point(-1, -1);
            if (bitrateSliderMode)
            {
                UpdateBitrateSliderHover(pt);
                CommitCustomBitrate(pendingCustomMbps, true);
            }
            else
            {
                UpdateSliderHover(pt);
            }
        }

        private bool IsOverSlider(Point p)
        {
            return Rectangle.Inflate(sliderTrackRect, S(12), S(13)).Contains(p);
        }

        private void UpdateSliderHover(Point point)
        {
            bool sliderHot = draggingSlider || IsOverSlider(point);
            bool spHot = speakerRect.Contains(point);
            Cursor = sliderHot || spHot ? Cursors.Hand : Cursors.Default;
            sliderEmphasis.MoveTo(sliderHot ? 1f : 0f, 115);
            if (speakerHoverTransition != null && spHot != speakerHovered)
            {
                speakerHovered = spHot;
                speakerHoverTransition.AnimateTo(spHot ? 1f : 0f, 110, UiEase.EaseOutExpo);
            }
        }

        private void UpdateBitrateSliderHover(Point point)
        {
            bool sliderHot = draggingSlider || IsOverSlider(point);
            int presetHit = -1;
            if (!draggingSlider)
            {
                for (int i = 0; i < presetRects.Length; i++)
                {
                    if (presetRects[i].Contains(point)) { presetHit = i; break; }
                }
            }
            hoveredPresetIndex = presetHit;
            Cursor = (sliderHot || presetHit >= 0) ? Cursors.Hand : Cursors.Default;
            sliderEmphasis.MoveTo(sliderHot ? 1f : 0f, 115);
            Invalidate();
        }

        private int EffectiveVolume
        {
            get { return model.AudioMuted ? 0 : Math.Max(0, Math.Min(100, model.VolumePercent)); }
        }

        private int SliderThumbX(float position)
        {
            return sliderTrackRect.Left + (int)Math.Round(sliderTrackRect.Width * position);
        }

        private void UpdateVolumeFromX(int x, bool animate)
        {
            float ratio = (float)(x - sliderTrackRect.Left) / sliderTrackRect.Width;
            SetVolume((int)Math.Round(ratio * 100f), animate);
        }

        private void SetVolume(int percent, bool animate)
        {
            percent = Math.Max(0, Math.Min(100, percent));
            bool muted = percent == 0;
            volumePosition.MoveTo(percent / 100f, animate ? 135 : 0);
            if (model.VolumePercent == percent && model.AudioMuted == muted) return;
            model.VolumePercent = percent;
            model.AudioMuted = muted;
            if (percent > 0) lastNonZeroVolume = percent;
            if (model.OnVolumeChanged != null) model.OnVolumeChanged(percent, muted);
            Invalidate();
        }

        private void UpdatePendingBitrateFromX(int x, bool animate)
        {
            float ratio = Math.Max(0f, Math.Min(1f, (float)(x - sliderTrackRect.Left) / Math.Max(1, sliderTrackRect.Width)));
            int mbps = 1 + (int)Math.Round(ratio * 199f);
            pendingCustomMbps = Math.Max(1, Math.Min(200, mbps));
            if (bitratePosition != null) bitratePosition.MoveTo((pendingCustomMbps - 1) / 199f, animate ? 110 : 0);
            Invalidate();
        }

        private void CommitCustomBitrate(int mbps, bool animate)
        {
            int clampedMbps = Math.Max(1, Math.Min(200, mbps));
            pendingCustomMbps = clampedMbps;
            if (bitratePosition != null) bitratePosition.MoveTo((clampedMbps - 1) / 199f, animate ? 130 : 0);
            int kbps = clampedMbps * 1000;
            model.QualityTier = ControlQualityTier.Custom;
            model.AutoBitrate = false;
            model.BitrateKbps = kbps;
            model.CustomBitrateKbps = kbps;
            if (model.OnSelectQualityTier != null) model.OnSelectQualityTier(ControlQualityTier.Custom, kbps);
            else if (model.OnSelectBitrate != null) model.OnSelectBitrate(kbps, false);
            Invalidate();
        }

        private int HitTest(Point pt)
        {
            for (int i = 0; i < itemRects.Length; i++)
            {
                if (itemRects[i].Contains(pt)) return i;
            }
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            g.Clear(Theme.Paper);
            Theme.Surface(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f),
                S(10), Theme.Paper, Theme.StrokeStrong);

            if (volumeSliderMode)
            {
                PaintVolumeSlider(g);
                return;
            }
            if (bitrateSliderMode)
            {
                PaintBitrateSlider(g);
                return;
            }

            if (!hoverBarAlpha.IsRunning && hoverBarAlpha.Value <= 0.01f)
                hoverBarInitialized = false;
            float pillAlpha = hoverBarAlpha.Value;
            if (hoverBarInitialized && pillAlpha > 0.01f && itemRects.Length > 0)
            {
                var pillRect = new RectangleF(S(6), hoverBarY.Value, Math.Max(8f, Width - S(12)), Math.Max(12f, hoverBarH.Value));
                Color pillColor = Color.FromArgb((int)Math.Round(255f * Math.Min(1f, pillAlpha)), hoverBarColor);
                Theme.Surface(g, pillRect, S(6), pillColor, Color.Transparent);
            }

            Font mainFont = Theme.GetFont(Theme.TextSize.Label);
            Font smallFont = Theme.GetFont(Theme.TextSize.Small);
            Font headerFont = Theme.GetFont(Theme.TextSize.LabelBold);
            Color activeHoverBg = hoverBarInitialized && pillAlpha > 0.01f
                ? BlendColor(Theme.Paper, hoverBarColor, Math.Min(1f, pillAlpha))
                : Theme.Paper;
            for (int i = 0; i < items.Count; i++)
            {
                CcMenuItem item = items[i];
                Rectangle row = itemRects[i];
                if (item.IsSeparator)
                {
                    int midY = row.Top + row.Height / 2;
                    using (var pen = new Pen(Theme.Divider, 1f))
                        g.DrawLine(pen, row.Left, midY, row.Right, midY);
                    continue;
                }
                if (item.IsHeader)
                {
                    var header = new Rectangle(row.Left + S(12), row.Top, row.Width - S(24), row.Height);
                    TextRenderer.DrawText(g, item.Text, headerFont, header, Theme.Muted, Color.Transparent, MenuText);
                    continue;
                }

                bool submenuOpen = i == openSubmenuIndex;
                float rowMidY = row.Top + row.Height * 0.5f;
                bool pillCoversRow = hoverBarInitialized && pillAlpha > 0.01f
                    && rowMidY >= hoverBarY.Value && rowMidY <= hoverBarY.Value + hoverBarH.Value;
                Color rowBg = pillCoversRow ? activeHoverBg : Theme.Paper;

                Color foreground = !item.Enabled ? Theme.Muted : item.IsDanger ? Theme.Alert : Theme.Ink;
                bool hasSubtitle = !string.IsNullOrEmpty(item.Subtitle);
                int titleHeight = hasSubtitle ? S(34) : row.Height;
                int iconCenterX = row.Left + S(21);
                int iconCenterY = row.Top + titleHeight / 2;
                int iconSize = S(16);
                var iconRect = new RectangleF(iconCenterX - iconSize / 2f, iconCenterY - iconSize / 2f, iconSize, iconSize);

                if (item.CheckSelected)
                {
                    Theme.DrawGlyph(g, Theme.Glyph.Check, iconRect, item.Enabled ? Theme.Accent : Theme.Muted);
                }
                else if (item.RadioSelected)
                {
                    int diameter = S(6);
                    using (var dot = new SolidBrush(item.Enabled ? Theme.Accent : Theme.Muted))
                        g.FillEllipse(dot, iconCenterX - diameter / 2, iconCenterY - diameter / 2, diameter, diameter);
                }
                else if (item.Icon != CcIcon.None)
                {
                    Color iconInk = item.IsDanger || !item.Enabled ? foreground : submenuOpen ? Theme.Accent : Theme.BodyInk;
                    DrawMenuIcon(g, item.Icon, iconRect, iconInk);
                }

                int textLeft = row.Left + S(40);
                int textWidth = row.Right - TextRightReserve(item, i) - textLeft;
                var title = new Rectangle(textLeft, row.Top, textWidth, titleHeight);
                TextRenderer.DrawText(g, item.Text, mainFont, title, foreground, Color.Transparent, MenuText);
                if (hasSubtitle)
                {
                    var subtitle = new Rectangle(textLeft, title.Bottom, row.Right - S(14) - textLeft, row.Bottom - title.Bottom);
                    TextRenderer.DrawText(g, item.Subtitle, smallFont, subtitle, Theme.Muted, Color.Transparent, SubtitleText);
                }
                if (keyboardFocusActive && i == focusedIndex)
                {
                    var focusBox = new RectangleF(S(6) + 0.5f, row.Top + 0.5f, Math.Max(8f, Width - S(12) - 1f), Math.Max(12f, row.Height - 1f));
                    Theme.Surface(g, focusBox, S(6), Color.Transparent, item.IsDanger ? Theme.Alert : Theme.Accent, 1.6f);
                }

                bool hasSub = item.SubmenuBuilder != null || item.IsVolumeSliderSubmenu || item.IsBitrateSliderSubmenu;
                if (shortcutWidths[i] > 0)
                {
                    int width = shortcutWidths[i];
                    int rightEdge = hasSub ? (row.Right - S(26)) : (row.Right - S(12));
                    var shortcut = new Rectangle(rightEdge - width, row.Top, width, titleHeight);
                    TextRenderer.DrawText(g, item.Shortcut, smallFont, shortcut, Theme.Muted, Color.Transparent, MenuText | TextFormatFlags.Right);
                }
                if (hasSub)
                {
                    int chevronSize = S(13);
                    var chevron = new RectangleF(row.Right - S(14) - chevronSize / 2f,
                        iconCenterY - chevronSize / 2f, chevronSize, chevronSize);
                    Theme.DrawGlyph(g, Theme.Glyph.ChevronRight, chevron, submenuOpen ? Theme.Accent : Theme.Muted);
                }
            }
        }

        private void PaintVolumeSlider(Graphics g)
        {
            int volume = EffectiveVolume;
            bool muted = volume == 0;
            float spHover = speakerHoverTransition != null ? speakerHoverTransition.Value : 0f;
            Color spBg = muted
                ? BlendColor(Theme.AccentLight, Theme.NavActive, spHover)
                : BlendColor(Theme.SurfaceSubtle, Theme.NavHover, spHover);
            Theme.Surface(g, speakerRect, S(6), spBg, Color.Transparent);
            int speakerSize = S(18);
            var speakerGlyph = new RectangleF(speakerRect.X + (speakerRect.Width - speakerSize) / 2f,
                speakerRect.Y + (speakerRect.Height - speakerSize) / 2f, speakerSize, speakerSize);
            Theme.DrawGlyph(g, muted ? Theme.Glyph.VolumeOff : Theme.Glyph.Volume, speakerGlyph,
                muted ? Theme.Accent : Theme.BodyInk);

            TextRenderer.DrawText(g, "音量", Theme.GetFont(Theme.TextSize.Label),
                new Rectangle(S(50), 0, S(44), Height), Theme.Ink, Color.Transparent, MenuText);
            int readoutLeft = sliderTrackRect.Right + S(14);
            var readout = new Rectangle(readoutLeft, 0, Width - readoutLeft - S(12), Height);
            TextRenderer.DrawText(g, volume + "%", Theme.GetFont(Theme.TextSize.Code), readout,
                Theme.BodyInk, Color.Transparent, MenuText | TextFormatFlags.Right);

            Theme.Surface(g, sliderTrackRect, sliderTrackRect.Height / 2f, Theme.StrokeStrong, Color.Transparent);
            int thumbX = SliderThumbX(volumePosition.Value);
            int fillWidth = thumbX - sliderTrackRect.Left;
            if (fillWidth > 0)
            {
                var fill = new Rectangle(sliderTrackRect.Left, sliderTrackRect.Top, fillWidth, sliderTrackRect.Height);
                Theme.Surface(g, fill, fill.Height / 2f, Theme.Accent, Color.Transparent);
            }

            float thumbY = sliderTrackRect.Top + sliderTrackRect.Height / 2f;
            float emphasis = sliderEmphasis.Value;
            float radius = (6.0f + emphasis * 0.9f) * dpiScale;
            if (emphasis > 0f)
            {
                float halo = radius + 2.6f * dpiScale;
                using (var brush = new SolidBrush(Color.FromArgb((int)Math.Round(34f * emphasis), Theme.Accent)))
                    g.FillEllipse(brush, thumbX - halo, thumbY - halo, halo * 2f, halo * 2f);
            }
            // Dot Screen editorial solid charcoal thumb with crisp warm-paper rim
            using (var fill = new SolidBrush(draggingSlider ? Theme.AccentPressed : Theme.Accent))
            using (var ring = new Pen(Theme.Paper, 1.5f * dpiScale))
            {
                var thumb = new RectangleF(thumbX - radius, thumbY - radius, radius * 2f, radius * 2f);
                g.FillEllipse(fill, thumb);
                g.DrawEllipse(ring, thumb);
            }
        }

        private void PaintBitrateSlider(Graphics g)
        {
            int iconSize = S(16);
            var iconRect = new RectangleF(S(16), S(14), iconSize, iconSize);
            Theme.DrawGlyph(g, Theme.Glyph.Sliders, iconRect, Theme.Accent);
            TextRenderer.DrawText(g, "自定义码率", Theme.GetFont(Theme.TextSize.Label),
                new Rectangle(S(38), S(8), S(168), S(28)), Theme.Ink, Color.Transparent, MenuText);

            var badgeRect = new Rectangle(Width - S(94), S(11), S(78), S(22));
            Theme.Surface(g, badgeRect, S(6), Theme.AccentLight, Theme.AccentBorder, 1f);
            TextRenderer.DrawText(g, pendingCustomMbps + " Mbps", Theme.GetFont(Theme.TextSize.LabelBold),
                badgeRect, Theme.Accent, Color.Transparent, SingleLineText | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            Theme.Surface(g, sliderTrackRect, sliderTrackRect.Height / 2f, Theme.StrokeStrong, Color.Transparent);
            int thumbX = SliderThumbX(bitratePosition != null ? bitratePosition.Value : 0f);
            int fillWidth = thumbX - sliderTrackRect.Left;
            if (fillWidth > 0)
            {
                var fill = new Rectangle(sliderTrackRect.Left, sliderTrackRect.Top, fillWidth, sliderTrackRect.Height);
                Theme.Surface(g, fill, fill.Height / 2f, Theme.Accent, Color.Transparent);
            }

            float thumbY = sliderTrackRect.Top + sliderTrackRect.Height / 2f;
            float emphasis = sliderEmphasis != null ? sliderEmphasis.Value : 0f;
            float radius = (6.0f + emphasis * 0.9f) * dpiScale;
            if (emphasis > 0f)
            {
                float halo = radius + 2.6f * dpiScale;
                using (var brush = new SolidBrush(Color.FromArgb((int)Math.Round(34f * emphasis), Theme.Accent)))
                    g.FillEllipse(brush, thumbX - halo, thumbY - halo, halo * 2f, halo * 2f);
            }
            using (var fill = new SolidBrush(draggingSlider ? Theme.AccentPressed : Theme.Accent))
            using (var ring = new Pen(Theme.Paper, 1.5f * dpiScale))
            {
                var thumb = new RectangleF(thumbX - radius, thumbY - radius, radius * 2f, radius * 2f);
                g.FillEllipse(fill, thumb);
                g.DrawEllipse(ring, thumb);
            }

            Font chipFont = Theme.GetFont(Theme.TextSize.Small);
            for (int i = 0; i < BitratePresetsMbps.Length && i < presetRects.Length; i++)
            {
                int mbps = BitratePresetsMbps[i];
                bool selected = pendingCustomMbps == mbps;
                bool hot = hoveredPresetIndex == i;
                Color bg = selected ? Theme.AccentLight : (hot ? Theme.SurfaceSubtle : Theme.Paper);
                Color border = selected ? Theme.AccentBorder : Theme.Stroke;
                Color fg = selected ? Theme.Accent : Theme.BodyInk;
                Theme.Surface(g, presetRects[i], S(6), bg, border, 1f);
                TextRenderer.DrawText(g, mbps + "M", chipFont, presetRects[i], fg, Color.Transparent,
                    SingleLineText | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }

            if (model != null)
            {
                int tgtK = model.TargetBitrateKbps > 0 ? model.TargetBitrateKbps : (pendingCustomMbps * 1000);
                int encK = model.EncoderBitrateKbps > 0 ? model.EncoderBitrateKbps : tgtK;
                int measK = model.MeasuredRecvKbps > 0 ? model.MeasuredRecvKbps : model.MeasuredSendKbps;
                string infoLine = (model.EncoderBitrateKbps > 0 || measK > 0)
                    ? string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "设定 {0:F0}M  ·  编码生效 {1:F0}M  ·  实测 {2:F1} Mbps",
                        tgtK / 1000.0, encK / 1000.0, measK / 1000.0)
                    : "拖动滑块实时下发至编码器并回读生效码率";
                Color infoColor = (model.EncoderBitrateKbps > 0 && tgtK > 0 && model.EncoderBitrateKbps < tgtK * 85 / 100)
                    ? Theme.Warning
                    : Theme.Muted;
                TextRenderer.DrawText(g, infoLine, chipFont,
                    new Rectangle(S(16), S(96), Width - S(32), S(20)), infoColor, Color.Transparent,
                    SingleLineText | TextFormatFlags.VerticalCenter);
            }
        }

        private static Theme.Glyph GetThemeGlyph(CcIcon icon)
        {
            switch (icon)
            {
                case CcIcon.Monitor: return Theme.Glyph.Desktop;
                case CcIcon.SwitchMonitor: return Theme.Glyph.SwitchDisplay;
                case CcIcon.Quality: return Theme.Glyph.Image;
                case CcIcon.Window: return Theme.Glyph.Window;
                case CcIcon.Sound: return Theme.Glyph.Volume;
                case CcIcon.SoundMuted: return Theme.Glyph.VolumeOff;
                case CcIcon.Shield: return Theme.Glyph.Shield;
                case CcIcon.Peripheral: return Theme.Glyph.Keypad;
                case CcIcon.Tool: return Theme.Glyph.Gear;
                case CcIcon.More: return Theme.Glyph.MoreDots;
                case CcIcon.Fullscreen: return Theme.Glyph.Expand;
                case CcIcon.Exit: return Theme.Glyph.Exit;
                case CcIcon.Opacity: return Theme.Glyph.Sliders;
                case CcIcon.PrivacyEye: return Theme.Glyph.EyeOff;
                case CcIcon.Keyboard: return Theme.Glyph.Keyboard;
                case CcIcon.Mouse: return Theme.Glyph.Mouse;
                case CcIcon.Screenshot: return Theme.Glyph.Camera;
                case CcIcon.Clipboard: return Theme.Glyph.Clipboard;
                case CcIcon.Lock: return Theme.Glyph.Lock;
                case CcIcon.Mic: return Theme.Glyph.Mic;
                case CcIcon.Activity: return Theme.Glyph.Activity;
                case CcIcon.Folder: return Theme.Glyph.Folder;
                case CcIcon.Send: return Theme.Glyph.Send;
                case CcIcon.Download: return Theme.Glyph.CloudDownload;
                default: return Theme.Glyph.None;
            }
        }

        private static void DrawMenuIcon(Graphics g, CcIcon icon, RectangleF area, Color color)
        {
            Theme.Glyph sharedGlyph = GetThemeGlyph(icon);
            if (sharedGlyph != Theme.Glyph.None)
            {
                Theme.DrawGlyph(g, sharedGlyph, area, color);
                return;
            }

            float s = area.Width;
            float x = area.X;
            float y = area.Y;
            float cx = x + s / 2f;
            float cy = y + s / 2f;
            float stroke = Math.Max(1.3f, s / 11.5f);
            using (var pen = new Pen(color, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                switch (icon)
                {
                    case CcIcon.ExitFullscreen:
                        g.DrawLines(pen, new[] { new PointF(x + s * 0.14f, y + s * 0.36f), new PointF(x + s * 0.36f, y + s * 0.36f), new PointF(x + s * 0.36f, y + s * 0.14f) });
                        g.DrawLines(pen, new[] { new PointF(x + s * 0.86f, y + s * 0.36f), new PointF(x + s * 0.64f, y + s * 0.36f), new PointF(x + s * 0.64f, y + s * 0.14f) });
                        g.DrawLines(pen, new[] { new PointF(x + s * 0.14f, y + s * 0.64f), new PointF(x + s * 0.36f, y + s * 0.64f), new PointF(x + s * 0.36f, y + s * 0.86f) });
                        g.DrawLines(pen, new[] { new PointF(x + s * 0.86f, y + s * 0.64f), new PointF(x + s * 0.64f, y + s * 0.64f), new PointF(x + s * 0.64f, y + s * 0.86f) });
                        break;
                    case CcIcon.SuperScreen:
                        g.DrawRectangle(pen, x + s * 0.10f, y + s * 0.16f, s * 0.80f, s * 0.64f);
                        g.DrawLine(pen, cx - s * 0.16f, cy, cx + s * 0.16f, cy);
                        g.DrawLine(pen, cx, cy - s * 0.16f, cx, cy + s * 0.16f);
                        break;
                    case CcIcon.MiniWindow:
                        g.DrawRectangle(pen, x + s * 0.10f, y + s * 0.18f, s * 0.80f, s * 0.64f);
                        using (var fill = new SolidBrush(color))
                            g.FillRectangle(fill, x + s * 0.48f, y + s * 0.46f, s * 0.34f, s * 0.26f);
                        break;
                    case CcIcon.Home:
                        g.DrawLines(pen, new[]
                        {
                            new PointF(x + s * 0.12f, y + s * 0.50f),
                            new PointF(cx, y + s * 0.14f),
                            new PointF(x + s * 0.88f, y + s * 0.50f)
                        });
                        g.DrawRectangle(pen, x + s * 0.24f, y + s * 0.48f, s * 0.52f, s * 0.38f);
                        break;
                }
            }
        }
        private static Color BlendColor(Color a, Color b, float t)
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

    /// <summary>
    /// 方案一专属：单层扁平无级联 Codex 串流指挥面板（复刻 Codex Spotlight Command Popover，
    /// 一屏直达画质档位、1-200M 无级码率滑块、30-144Hz 刷新率、100%-250% 系统 DPI 缩放、音量与快捷动作）。
    /// </summary>
    internal sealed class CodexStreamCommandForm : Form
    {
        private const TextFormatFlags SingleText = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        private sealed class CommandHotspot
        {
            internal string Id;
            internal Rectangle Rect;
            internal string Label;
            internal Theme.Glyph Glyph;
            internal bool Active;
            internal bool Pending;
            internal bool Danger;
            internal bool CloseOnClick;
            internal Action OnClick;
        }

        private static readonly int[] FpsValues = new[] { 30, 60, 90, 120, 144 };
        private static readonly int[] ScaleBaseValues = new[] { 100, 125, 150, 175, 200 };
        private static readonly int[] HighScaleCycle = new[] { 225, 250, 300 };
        private static readonly ControlQualityTier[] TierValues = new[]
        {
            ControlQualityTier.Auto,
            ControlQualityTier.StandardHd,
            ControlQualityTier.UltraHd,
            ControlQualityTier.Original
        };
        private static readonly string[] TierLabels = new[] { "自动", "高清", "超清", "原画" };
        private static readonly int[] SharpnessValues = new[] { -1, 0, 24, 46, 70 };
        private static readonly string[] SharpnessLabels = new[] { "自动", "关闭", "柔和", "清晰", "极锐" };

        private readonly StreamControlCenterSession session;
        private readonly StreamControlCenterModel model;
        private readonly float dpiScale;
        private readonly List<CommandHotspot> hotspots = new List<CommandHotspot>();
        private readonly UiTransition entranceOpacity;
        private readonly UiTransition bitratePos;
        private readonly UiTransition volumePos;
        private readonly UiTransition bitrateEmphasis;
        private readonly UiTransition volumeEmphasis;

        private Rectangle bitrateTrackRect;
        private Rectangle volumeTrackRect;
        private Rectangle volumeMuteRect;
        private Rectangle bitrateReadoutRect;
        private Rectangle volumeReadoutRect;
        private Rectangle headerLogoRect;
        private int headerTextLeft;
        private int headerCloseX;
        private int scenarioRowY;
        private int tierRowY;
        private int bitrateRowY;
        private int fpsRowY;
        private int scaleRowY;
        private int displayModeRowY;
        private int sharpnessRowY;
        private Rectangle[] yDividers;

        private int hoveredHotspotIndex = -1;
        private bool hoveringBitrate;
        private bool hoveringVolume;
        private bool hoveringMute;
        private bool pressedMute;
        private int pressedHotspotIndex = -1;
        private int focusedNavIndex = -1; // 0..hotspots.Count-1 => hotspot, -2=bitrate slider, -3=mute btn, -4=volume slider
        private bool keyboardFocusActive;
        private int draggingWhich; // 0=none, 1=bitrate, 2=volume
        private int pendingMbps;
        private int lastNonZeroVol = 80;
        private string lastVisualSignature = "";
        internal int RefreshRepaintCountForTest { get; private set; }

        internal CodexStreamCommandForm(StreamControlCenterSession session, StreamControlCenterModel model)
            : this(session, model, ResolveScale(), Rectangle.Empty)
        {
        }

        internal CodexStreamCommandForm(StreamControlCenterSession session, StreamControlCenterModel model, int maxDisplayHeight)
            : this(session, model, ResolveScale(), new Rectangle(0, 0, Screen.PrimaryScreen != null ? Screen.PrimaryScreen.Bounds.Width : 1920, maxDisplayHeight > 0 ? maxDisplayHeight : 1080))
        {
        }

        internal CodexStreamCommandForm(StreamControlCenterSession session, StreamControlCenterModel model, float explicitScale)
            : this(session, model, explicitScale, Rectangle.Empty)
        {
        }

        internal CodexStreamCommandForm(StreamControlCenterSession session, StreamControlCenterModel model, float explicitScale, int maxDisplayHeight)
            : this(session, model, explicitScale, new Rectangle(0, 0, Screen.PrimaryScreen != null ? Screen.PrimaryScreen.Bounds.Width : 1920, maxDisplayHeight > 0 ? maxDisplayHeight : 1080))
        {
        }

        internal CodexStreamCommandForm(StreamControlCenterSession session, StreamControlCenterModel model, float explicitScale, Rectangle screenBounds)
        {
            this.session = session;
            this.model = model ?? new StreamControlCenterModel();
            AccessibleName = "BoBo 串流控制中心";
            AccessibleRole = AccessibleRole.Dialog;

            // Use current monitor screenBounds (width AND height!) so mixed-DPI multi-monitor setups scale cleanly
            int availH = !screenBounds.IsEmpty && screenBounds.Height > 0
                ? screenBounds.Height
                : (Screen.PrimaryScreen != null ? Screen.PrimaryScreen.Bounds.Height : 1080);
            int trackMaxH = SystemInformation.MaxWindowTrackSize.Height;
            if (trackMaxH > 200 && trackMaxH - 20 < availH)
                availH = trackMaxH - 20;
            int availW = !screenBounds.IsEmpty && screenBounds.Width > 0
                ? screenBounds.Width
                : (Screen.PrimaryScreen != null ? Screen.PrimaryScreen.Bounds.Width : 1920);
            int trackMaxW = SystemInformation.MaxWindowTrackSize.Width;
            if (trackMaxW > 200 && trackMaxW - 16 < availW)
                availW = trackMaxW - 16;
            float fitScale = Math.Min(Math.Max(320, availW - 16) / 428f, Math.Max(360, availH - 24) / 500f);
            float clampedReq = Math.Max(1f, Math.Min(2.5f, explicitScale));
            float minAllowed = fitScale < 1f ? 0.82f : 1f;
            this.dpiScale = Math.Max(minAllowed, Math.Min(clampedReq, fitScale));

            int initKbps = !this.model.AutoBitrate && this.model.BitrateKbps > 0
                ? this.model.BitrateKbps
                : (this.model.CustomBitrateKbps > 0 ? this.model.CustomBitrateKbps : 14000);
            pendingMbps = Math.Max(1, Math.Min(200, (int)Math.Round(initKbps / 1000.0)));
            if (this.model.VolumePercent > 0) lastNonZeroVol = this.model.VolumePercent;

            entranceOpacity = new UiTransition(this, 1f, delegate
            {
                if (!IsDisposed) Opacity = Math.Max(0.1, Math.Min(1.0, entranceOpacity.Value));
            });
            bitratePos = new UiTransition(this, (pendingMbps - 1) / 199f);
            volumePos = new UiTransition(this, EffectiveVolume / 100f);
            bitrateEmphasis = new UiTransition(this);
            volumeEmphasis = new UiTransition(this);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Theme.Paper;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            SetStyle(ControlStyles.StandardDoubleClick, false);

            BuildLayout();
            lastVisualSignature = ComputeVisualSignature();
        }

        private static float ResolveScale() { return StreamPopupWindowHelper.ResolveScale(); }

        private int S(float px) { return Math.Max(1, (int)Math.Round(px * dpiScale)); }

        private int EffectiveVolume { get { return model.AudioMuted ? 0 : Math.Max(0, Math.Min(100, model.VolumePercent)); } }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= StreamPopupWindowHelper.WsExTopMost | StreamPopupWindowHelper.WsExToolWindow | StreamPopupWindowHelper.WsExNoActivate;
                cp.ClassStyle |= StreamPopupWindowHelper.CsDropShadow;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            StreamPopupWindowHelper.ApplyWindowCornersAndRegion(this, S(12));
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            float targetOp = SystemInformation.HighContrast ? 1.0f : 0.965f;
            if (UiTransition.AreAnimationsEnabled() && Left > -2000 && Top > -2000)
            {
                Opacity = 0.82;
                entranceOpacity.RestartFrom(0.82f, targetOp, 110, UiEase.EaseOutQuint);
            }
            else
            {
                Opacity = targetOp;
                entranceOpacity.SnapTo(targetOp);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == StreamPopupWindowHelper.WmMouseActivate)
            {
                m.Result = new IntPtr(StreamPopupWindowHelper.MaNoActivate);
                return;
            }
            if (m.Msg == StreamPopupWindowHelper.WmActivateApp && m.WParam == IntPtr.Zero && session != null && session.IsOpen)
            {
                session.CloseAll();
            }
            base.WndProc(ref m);
        }

        internal void EnsureTopMost() { StreamPopupWindowHelper.EnsureTopMost(this); }

        private void ApplyRoundedRegion() { StreamPopupWindowHelper.ApplyRoundedRegion(this, S(12)); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) StreamPopupWindowHelper.DisposeRegion(this);
            base.Dispose(disposing);
        }

        private void BuildLayout()
        {
            string prevFocusedId = (focusedNavIndex >= 0 && focusedNavIndex < hotspots.Count) ? hotspots[focusedNavIndex].Id : null;
            hotspots.Clear();
            int w = S(444);
            int padX = S(16);
            int innerW = w - padX * 2;
            var divList = new List<Rectangle>();

            // Header
            int y = S(12);
            headerLogoRect = new Rectangle(padX, y + S(2), S(28), S(28));
            headerTextLeft = headerLogoRect.Right + S(9);
            int closeSize = S(26);
            headerCloseX = w - padX - closeSize;
            hotspots.Add(new CommandHotspot
            {
                Id = "hdr_close",
                Rect = new Rectangle(headerCloseX, y + S(3), closeSize, closeSize),
                Glyph = Theme.Glyph.Close,
                CloseOnClick = true
            });
            int hevcW = S(56);
            bool codecPending = model.ReconfigurePending && model.PendingTrueColor == model.TrueColor;
            hotspots.Add(new CommandHotspot
            {
                Id = "hdr_codec",
                Rect = new Rectangle(headerCloseX - S(6) - hevcW, y + S(3), hevcW, closeSize),
                Label = model.TrueColor ? "H.265" : "H.264",
                Active = model.TrueColor,
                Pending = codecPending,
                OnClick = delegate
                {
                    bool next = !model.TrueColor;
                    // Move selection state immediately so UI follows the click; Host ACK will confirm or roll back if unsupported
                    model.TrueColor = next;
                    model.ReconfigurePending = true;
                    model.PendingTrueColor = next;
                    model.PendingQualityTier = model.QualityTier;
                    model.PendingAutoBitrate = model.AutoBitrate;
                    model.PendingFps = model.Fps;
                    model.PendingBitrateKbps = model.BitrateKbps;
                    if (model.OnSelectTrueColor != null) model.OnSelectTrueColor(next);
                    BuildLayout();
                    Invalidate();
                    Update();
                }
            });
            y += S(38);
            divList.Add(new Rectangle(padX, y, innerW, 1));
            y += S(8);

            // Row 0: Scenario Preset, True 4:4:4 Lossless & Frame Pacing (文字清晰 / 动作流畅 / 真4:4:4 / 平滑|低延迟)
            int labelColW = S(68);
            int segLeft = padX + labelColW;
            int segW = w - padX - segLeft;
            int segGap = S(4);
            scenarioRowY = y;
            int scW = (segW - segGap * 3) / 4;
            int scLastW = Math.Max(scW, segW - 3 * (scW + segGap));
            hotspots.Add(new CommandHotspot
            {
                Id = "scen_text",
                Rect = new Rectangle(segLeft + 0 * (scW + segGap), y, scW, S(24)),
                Label = "文字清晰",
                Active = model.QualityScenario == 1,
                OnClick = delegate
                {
                    int reqFps = Math.Max(60, Math.Min(120, model.Fps > 0 ? model.Fps : 60));
                    int refW = model.HostNativeWidth > 0 ? model.HostNativeWidth : model.CurrentWidth;
                    int refH = model.HostNativeHeight > 0 ? model.HostNativeHeight : model.CurrentHeight;
                    Size origSz = StreamControlCenterModel.ResolveQualityTierSize(ControlQualityTier.Original, refW, refH);
                    int targetBps = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.Original, origSz.Width, origSz.Height, reqFps);
                    model.QualityScenario = 1;
                    model.Chroma444Enabled = true;
                    model.PacingMode = 0;
                    model.SharpnessPreset = 46;
                    model.QualityTier = ControlQualityTier.Original;
                    model.AutoBitrate = false;
                    model.Fps = reqFps;
                    model.BitrateKbps = targetBps;
                    pendingMbps = Math.Max(1, Math.Min(200, (int)Math.Round(targetBps / 1000.0)));
                    bitratePos.MoveTo((pendingMbps - 1) / 199f, 90);
                    model.ReconfigurePending = true;
                    model.PendingQualityTier = ControlQualityTier.Original;
                    model.PendingAutoBitrate = false;
                    model.PendingFps = reqFps;
                    model.PendingBitrateKbps = targetBps;
                    if (model.OnSelectQualityScenario != null) model.OnSelectQualityScenario(1);
                    BuildLayout();
                    Invalidate();
                    Update();
                }
            });
            hotspots.Add(new CommandHotspot
            {
                Id = "scen_motion",
                Rect = new Rectangle(segLeft + 1 * (scW + segGap), y, scW, S(24)),
                Label = "动作流畅",
                Active = model.QualityScenario == 2,
                OnClick = delegate
                {
                    int capHz = model.HostDisplayHz >= 60
                        ? (model.LocalDisplayHz >= 60 ? Math.Min(model.HostDisplayHz, model.LocalDisplayHz) : model.HostDisplayHz)
                        : (model.LocalDisplayHz >= 90 ? Math.Min(144, model.LocalDisplayHz) : 120);
                    int reqFps = capHz >= 144 ? 144 : (capHz >= 120 ? 120 : (capHz >= 90 ? 90 : 60));
                    int refW = model.HostNativeWidth > 0 ? model.HostNativeWidth : model.CurrentWidth;
                    int refH = model.HostNativeHeight > 0 ? model.HostNativeHeight : model.CurrentHeight;
                    Size ultraSz = StreamControlCenterModel.ResolveQualityTierSize(ControlQualityTier.UltraHd, refW, refH);
                    int targetBps = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.UltraHd, ultraSz.Width, ultraSz.Height, reqFps);
                    model.QualityScenario = 2;
                    model.Chroma444Enabled = false;
                    model.PacingMode = 1;
                    model.SharpnessPreset = 0;
                    model.QualityTier = ControlQualityTier.UltraHd;
                    model.AutoBitrate = false;
                    model.Fps = reqFps;
                    model.BitrateKbps = targetBps;
                    pendingMbps = Math.Max(1, Math.Min(200, (int)Math.Round(targetBps / 1000.0)));
                    bitratePos.MoveTo((pendingMbps - 1) / 199f, 90);
                    model.ReconfigurePending = true;
                    model.PendingQualityTier = ControlQualityTier.UltraHd;
                    model.PendingAutoBitrate = false;
                    model.PendingFps = reqFps;
                    model.PendingBitrateKbps = targetBps;
                    if (model.OnSelectQualityScenario != null) model.OnSelectQualityScenario(2);
                    BuildLayout();
                    Invalidate();
                    Update();
                }
            });
            hotspots.Add(new CommandHotspot
            {
                Id = "scen_444",
                Rect = new Rectangle(segLeft + 2 * (scW + segGap), y, scW, S(24)),
                Label = model.Chroma444Pending ? "4:4:4…" : (model.Chroma444Active ? "4:4:4✓" : "真4:4:4"),
                Active = model.Chroma444Enabled,
                Pending = model.Chroma444Pending,
                OnClick = delegate
                {
                    if (model.Chroma444Pending) return;
                    bool next444 = !model.Chroma444Enabled;
                    model.Chroma444Enabled = next444;
                    model.Chroma444Pending = true;
                    model.Chroma444PendingTarget = next444;
                    if (!next444) model.Chroma444Active = false;
                    if (model.OnToggleChroma444 != null) model.OnToggleChroma444(next444);
                    BuildLayout();
                    Invalidate();
                    Update();
                }
            });
            hotspots.Add(new CommandHotspot
            {
                Id = "scen_pacing",
                Rect = new Rectangle(segLeft + 3 * (scW + segGap), y, scLastW, S(24)),
                Label = model.PacingMode == 1 ? "平滑出画" : "低延迟",
                Active = model.PacingMode == 1,
                OnClick = delegate
                {
                    int nextPacing = model.PacingMode == 1 ? 0 : 1;
                    model.PacingMode = nextPacing;
                    if (model.OnSelectPacingMode != null) model.OnSelectPacingMode(nextPacing);
                    BuildLayout();
                    Invalidate();
                    Update();
                }
            });
            y += S(29);
            segGap = S(5);

            // Row 1: Quality Tier Segmented Pills (自动 / 高清 / 超清 / 原画)
            tierRowY = y;
            int tierW = (segW - segGap * 3) / 4;
            for (int i = 0; i < 4; i++)
            {
                ControlQualityTier tier = TierValues[i];
                bool sel = (tier == ControlQualityTier.Auto && (model.AutoBitrate || model.QualityTier == ControlQualityTier.Auto))
                    || (tier != ControlQualityTier.Auto && !model.AutoBitrate && model.QualityTier == tier);
                bool tierPend = model.ReconfigurePending && sel &&
                    (model.PendingQualityTier == tier || (model.PendingAutoBitrate && tier == ControlQualityTier.Auto));
                hotspots.Add(new CommandHotspot
                {
                    Id = "tier_" + tier,
                    Rect = new Rectangle(segLeft + i * (tierW + segGap), y, tierW, S(25)),
                    Label = TierLabels[i],
                    Active = sel,
                    Pending = tierPend,
                    OnClick = delegate
                    {
                        bool hasCustomRef = model.HostNativeWidth > 0 && model.HostNativeHeight > 0 &&
                            !(model.HostNativeWidth == 1920 && model.HostNativeHeight == 1080 && (long)model.CurrentWidth * model.CurrentHeight > 1920L * 1080L);
                        int refW = hasCustomRef ? model.HostNativeWidth : model.CurrentWidth;
                        int refH = hasCustomRef ? model.HostNativeHeight : model.CurrentHeight;
                        Size tierSz = StreamControlCenterModel.ResolveQualityTierSize(tier, refW, refH);
                        int kbps = tier == ControlQualityTier.Auto
                            ? 0
                            : StreamControlCenterModel.ComputeTierBitrateKbps(tier, tierSz.Width, tierSz.Height, model.Fps);
                        // Move the black selection box immediately to the clicked tier (clear scenario preset; rollback only if Host rejects/clamps)
                        model.QualityScenario = 0;
                        model.QualityTier = tier;
                        model.AutoBitrate = tier == ControlQualityTier.Auto;
                        if (kbps > 0)
                        {
                            model.BitrateKbps = kbps;
                            pendingMbps = Math.Max(1, Math.Min(200, (int)Math.Round(kbps / 1000.0)));
                            bitratePos.MoveTo((pendingMbps - 1) / 199f, 90);
                        }
                        model.ReconfigurePending = true;
                        model.PendingQualityTier = tier;
                        model.PendingAutoBitrate = tier == ControlQualityTier.Auto;
                        model.PendingFps = model.Fps;
                        model.PendingTrueColor = model.TrueColor;
                        model.PendingBitrateKbps = kbps > 0 ? kbps : model.BitrateKbps;
                        if (model.OnSelectQualityTier != null) model.OnSelectQualityTier(tier, kbps);
                        BuildLayout();
                        Invalidate();
                        Update();
                    }
                });
            }
            y += S(30);

            // Row 2: Bitrate Slider (1 - 200 Mbps)
            bitrateRowY = y;
            bitrateReadoutRect = new Rectangle(w - padX - S(74), y, S(74), S(20));
            bitrateTrackRect = new Rectangle(segLeft, y + S(9), segW - S(78), S(5));
            y += S(28);

            // Row 3: FPS Segmented Pills (30 / 60 / 90 / 120 / 144 [+ high-refresh host Hz up to 240])
            fpsRowY = y;
            bool showHighHzPill = (model.HostDisplayHz > 144 && model.HostDisplayHz <= 240) || model.Fps > 144 || (model.ReconfigurePending && model.PendingFps > 144);
            int[] rowFps = showHighHzPill
                ? new[] { 30, 60, 90, 120, 144, Math.Max(165, Math.Min(240, Math.Max(model.HostDisplayHz, Math.Max(model.Fps, model.PendingFps)))) }
                : FpsValues;
            int fpsW = (segW - segGap * (rowFps.Length - 1)) / rowFps.Length;
            for (int i = 0; i < rowFps.Length; i++)
            {
                int fpsVal = rowFps[i];
                bool fpsSel = model.Fps == fpsVal;
                bool fpsPend = model.ReconfigurePending && fpsSel && model.PendingFps == fpsVal;
                hotspots.Add(new CommandHotspot
                {
                    Id = "fps_" + fpsVal,
                    Rect = new Rectangle(segLeft + i * (fpsW + segGap), y, fpsW, S(24)),
                    Label = fpsVal + "Hz",
                    Active = fpsSel,
                    Pending = fpsPend,
                    OnClick = delegate
                    {
                        // Move the black selection box immediately to the clicked FPS; Host ACK syncs if clamped (e.g. 144->120Hz)
                        model.Fps = fpsVal;
                        model.ReconfigurePending = true;
                        model.PendingFps = fpsVal;
                        model.PendingQualityTier = model.QualityTier;
                        model.PendingAutoBitrate = model.AutoBitrate;
                        model.PendingTrueColor = model.TrueColor;
                        model.PendingBitrateKbps = model.BitrateKbps;
                        if (model.OnSelectFps != null) model.OnSelectFps(fpsVal);
                        BuildLayout();
                        Invalidate();
                        Update();
                    }
                });
            }
            y += S(30);

            // Row 4: Remote Windows System DPI Scale (100% / 125% / 150% / 175% / 200% / 225%->300% cycle)
            scaleRowY = y;
            int scaleW = (segW - segGap * 5) / 6;
            for (int i = 0; i < ScaleBaseValues.Length; i++)
            {
                int pct = ScaleBaseValues[i];
                bool scalePend = model.DisplayScalePending && model.DisplayScalePendingTarget == pct;
                hotspots.Add(new CommandHotspot
                {
                    Id = "scale_" + pct,
                    Rect = new Rectangle(segLeft + i * (scaleW + segGap), y, scaleW, S(24)),
                    Label = scalePend ? (pct + "%…") : (pct + "%"),
                    Active = model.DisplayScalePercent == pct,
                    Pending = scalePend,
                    OnClick = delegate
                    {
                        if (model.DisplayScalePending) return;
                        model.DisplayScalePending = true;
                        model.DisplayScalePendingTarget = pct;
                        if (model.OnSelectDisplayScale != null) model.OnSelectDisplayScale(pct);
                        BuildLayout();
                        Invalidate();
                        Update();
                    }
                });
            }
            bool highScaleActive = model.DisplayScalePercent > 200;
            bool highScalePend = model.DisplayScalePending && model.DisplayScalePendingTarget > 200;
            hotspots.Add(new CommandHotspot
            {
                Id = "scale_225plus",
                Rect = new Rectangle(segLeft + 5 * (scaleW + segGap), y, Math.Max(scaleW, segW - 5 * (scaleW + segGap)), S(24)),
                Label = highScalePend ? (model.DisplayScalePendingTarget + "%…") : (highScaleActive ? (model.DisplayScalePercent + "%") : "225%+"),
                Active = highScaleActive,
                Pending = highScalePend,
                OnClick = delegate
                {
                    if (model.DisplayScalePending) return;
                    int idx = Array.IndexOf(HighScaleCycle, model.DisplayScalePercent);
                    int nextPct = HighScaleCycle[(idx + 1) % HighScaleCycle.Length];
                    model.DisplayScalePending = true;
                    model.DisplayScalePendingTarget = nextPct;
                    if (model.OnSelectDisplayScale != null) model.OnSelectDisplayScale(nextPct);
                    BuildLayout();
                    Invalidate();
                    Update();
                }
            });
            y += S(30);

            // Row 4b: Display Adaptation — deduplicated 2-choice segmented control (跟随被控原分辨率 / 跟随主控超级屏)
            displayModeRowY = y;
            int dispPillW = (segW - segGap) / 2;
            int dispPillLastW = Math.Max(dispPillW, segW - (dispPillW + segGap));
            hotspots.Add(new CommandHotspot
            {
                Id = "disp_follow_host",
                Rect = new Rectangle(segLeft, y, dispPillW, S(24)),
                Label = "跟随被控（原屏）",
                Active = model.ResolutionMode == ControlResolutionMode.FollowHost && !model.SuperDisplayActive,
                OnClick = delegate
                {
                    int hw = model.HostNativeWidth > 0 ? model.HostNativeWidth : 1920;
                    int hh = model.HostNativeHeight > 0 ? model.HostNativeHeight : 1080;
                    model.ResolutionMode = ControlResolutionMode.FollowHost;
                    model.SuperDisplayActive = false;
                    if (model.OnSelectResolution != null) model.OnSelectResolution(hw, hh, ControlResolutionMode.FollowHost);
                    BuildLayout();
                    Invalidate();
                    Update();
                }
            });
            hotspots.Add(new CommandHotspot
            {
                Id = "disp_follow_local",
                Rect = new Rectangle(segLeft + dispPillW + segGap, y, dispPillLastW, S(24)),
                Label = "跟随主控（超级屏）",
                Active = model.ResolutionMode == ControlResolutionMode.FollowLocal || model.SuperDisplayActive,
                OnClick = delegate
                {
                    int lw = model.LocalDisplayWidth > 0 ? model.LocalDisplayWidth : 1920;
                    int lh = model.LocalDisplayHeight > 0 ? model.LocalDisplayHeight : 1080;
                    model.ResolutionMode = ControlResolutionMode.FollowLocal;
                    model.SuperDisplayActive = true;
                    if (model.OnSelectResolution != null) model.OnSelectResolution(lw, lh, ControlResolutionMode.FollowLocal);
                    BuildLayout();
                    Invalidate();
                    Update();
                }
            });
            y += S(30);

            // Row 4c: Live GPU RCAS Sharpness (自动 / 关闭 / 柔和 / 清晰 / 极锐)
            sharpnessRowY = y;
            int sharpW = (segW - segGap * (SharpnessValues.Length - 1)) / SharpnessValues.Length;
            for (int i = 0; i < SharpnessValues.Length; i++)
            {
                int sharpVal = SharpnessValues[i];
                int itemW = (i == SharpnessValues.Length - 1)
                    ? Math.Max(sharpW, segW - i * (sharpW + segGap))
                    : sharpW;
                hotspots.Add(new CommandHotspot
                {
                    Id = "sharp_" + sharpVal,
                    Rect = new Rectangle(segLeft + i * (sharpW + segGap), y, itemW, S(24)),
                    Label = SharpnessLabels[i],
                    Active = model.SharpnessPreset == sharpVal,
                    OnClick = delegate
                    {
                        model.QualityScenario = 0;
                        model.SharpnessPreset = sharpVal;
                        if (model.OnSelectSharpnessPreset != null) model.OnSelectSharpnessPreset(sharpVal);
                        BuildLayout();
                        Invalidate();
                        Update();
                    }
                });
            }
            y += S(30);
            divList.Add(new Rectangle(padX, y, innerW, 1));
            y += S(8);

            // Row 5: Remote Audio Volume Slider + Mute Button
            volumeMuteRect = new Rectangle(padX, y, S(26), S(24));
            volumeReadoutRect = new Rectangle(w - padX - S(46), y, S(46), S(24));
            volumeTrackRect = new Rectangle(segLeft, y + S(10), segW - S(52), S(5));
            y += S(30);
            divList.Add(new Rectangle(padX, y, innerW, 1));
            y += S(8);

            // Row 6: Quick Control Matrix (4 columns x 3 rows = 12 one-click actions)
            int actGap = S(5);
            int actW = (innerW - actGap * 3) / 4;
            int actH = S(29);

            // Row 6a
            string privLabel = model.PrivacyPending
                ? (model.PrivacyPendingTarget ? "开启中…" : "关闭中…")
                : (model.RemotePrivacyActive ? "防窥开启" : "物理防窥");
            AddActionSpot(padX + 0 * (actW + actGap), y, actW, actH, "act_privacy",
                privLabel, Theme.Glyph.Privacy, model.RemotePrivacyActive, false, false,
                delegate
                {
                    if (model.PrivacyPending) return;
                    bool next = !model.RemotePrivacyActive;
                    model.PrivacyPending = true;
                    model.PrivacyPendingTarget = next;
                    if (model.OnSetRemotePrivacyNow != null) model.OnSetRemotePrivacyNow(next);
                    BuildLayout();
                    Invalidate();
                    Update();
                }, model.PrivacyPending);

            string scaleModeText = model.ScaleMode == 2 ? "铺满画面" : (model.ScaleMode == 0 ? "1:1 像素" : "等比居中");
            AddActionSpot(padX + 1 * (actW + actGap), y, actW, actH, "act_scale_mode",
                scaleModeText, Theme.Glyph.Desktop, model.ScaleMode != 1, false, false,
                delegate
                {
                    int nextScale = model.ScaleMode == 1 ? 2 : (model.ScaleMode == 2 ? 0 : 1);
                    model.ScaleMode = nextScale;
                    if (model.OnSelectScaleMode != null) model.OnSelectScaleMode(nextScale);
                    BuildLayout();
                    Invalidate();
                    Update();
                });

            AddActionSpot(padX + 2 * (actW + actGap), y, actW, actH, "act_mouse",
                model.MouseMode == ControlMouseMode.Locked ? "锁鼠锁定" : "自由鼠标", Theme.Glyph.Mouse, model.MouseMode == ControlMouseMode.Locked, false, false,
                delegate
                {
                    ControlMouseMode next = model.MouseMode == ControlMouseMode.Locked ? ControlMouseMode.Free : ControlMouseMode.Locked;
                    model.MouseMode = next;
                    if (model.OnSelectMouseMode != null) model.OnSelectMouseMode(next);
                    BuildLayout();
                    Invalidate();
                    Update();
                });

            bool multiMon = model.RemoteMonitors != null && model.RemoteMonitors.Count > 1;
            string clipLabel = model.ClipboardSyncPending
                ? "剪贴确认中"
                : (model.AutoClipboardSync ? "双向剪贴" : "剪贴暂停");
            AddActionSpot(padX + 3 * (actW + actGap), y, actW, actH, "act_disp",
                multiMon
                    ? ("切屏 " + (model.SelectedMonitorIndex + 1) + "/" + model.RemoteMonitors.Count)
                    : clipLabel,
                multiMon ? Theme.Glyph.SwitchDisplay : Theme.Glyph.Copy,
                multiMon || model.AutoClipboardSync, false, false,
                delegate
                {
                    if (multiMon && model.OnSwitchNextDisplay != null)
                    {
                        model.SelectedMonitorIndex = (model.SelectedMonitorIndex + 1) % model.RemoteMonitors.Count;
                        model.OnSwitchNextDisplay();
                    }
                    else
                    {
                        if (model.ClipboardSyncPending) return;
                        bool nextClip = !model.AutoClipboardSync;
                        model.ClipboardSyncPending = true;
                        model.ClipboardSyncPendingTarget = nextClip;
                        if (model.OnToggleAutoClipboardSync != null) model.OnToggleAutoClipboardSync(nextClip);
                        else if (nextClip && model.OnSendClipboardText != null) model.OnSendClipboardText();
                    }
                    BuildLayout();
                    Invalidate();
                    Update();
                }, !multiMon && model.ClipboardSyncPending);
            y += actH + actGap;

            // Row 6b
            AddActionSpot(padX + 0 * (actW + actGap), y, actW, actH, "act_send",
                "发送文件", Theme.Glyph.Send, false, false, true,
                delegate { if (model.OnSendFilesToRemote != null) model.OnSendFilesToRemote(); });

            AddActionSpot(padX + 1 * (actW + actGap), y, actW, actH, "act_pull",
                "取回文件", Theme.Glyph.CloudDownload, false, false, true,
                delegate { if (model.OnPullFilesFromRemote != null) model.OnPullFilesFromRemote(); });

            AddActionSpot(padX + 2 * (actW + actGap), y, actW, actH, "act_shot",
                "保存截屏", Theme.Glyph.Camera, false, false, true,
                delegate { if (model.OnCaptureScreenshot != null) model.OnCaptureScreenshot(); });

            AddActionSpot(padX + 3 * (actW + actGap), y, actW, actH, "act_full",
                model.IsFullscreen ? "退出全屏" : "全屏显示", Theme.Glyph.Expand, model.IsFullscreen, false, true,
                delegate { if (model.OnToggleFullscreen != null) model.OnToggleFullscreen(); });
            y += actH + actGap;

            // Row 6c
            AddActionSpot(padX + 0 * (actW + actGap), y, actW, actH, "act_osd",
                model.ShowNetworkStats ? "关闭监测" : "性能浮层", Theme.Glyph.Activity, model.ShowNetworkStats, false, false,
                delegate
                {
                    bool next = !model.ShowNetworkStats;
                    model.ShowNetworkStats = next;
                    if (model.OnToggleNetworkStats != null) model.OnToggleNetworkStats(next);
                    BuildLayout();
                    Invalidate();
                    Update();
                });

            AddActionSpot(padX + 1 * (actW + actGap), y, actW, actH, "act_cad",
                "Ctrl+Alt+Del", Theme.Glyph.Keyboard, false, false, true,
                delegate { if (model.OnSendRemoteKeys != null) model.OnSendRemoteKeys(new[] { 0x11, 0x12, 0x2E }); });

            AddActionSpot(padX + 2 * (actW + actGap), y, actW, actH, "act_mini",
                model.MiniWindowMode ? "还原窗口" : "置顶小窗", Theme.Glyph.Window, model.MiniWindowMode, false, true,
                delegate { if (model.OnToggleMiniWindow != null) model.OnToggleMiniWindow(); });

            string discLockLabel = model.DisconnectPolicyPending ? "确认中…" : "断开锁屏";
            AddActionSpot(padX + 3 * (actW + actGap), y, actW, actH, "act_disclock",
                discLockLabel, Theme.Glyph.ScreenLock, model.LockHostOnDisconnect, false, false,
                delegate
                {
                    if (model.DisconnectPolicyPending) return;
                    bool next = !model.LockHostOnDisconnect;
                    model.DisconnectPolicyPending = true;
                    model.DisconnectPolicyPendingLock = next;
                    model.DisconnectPolicyPendingRestore = model.RestoreHostAudioOnDisconnect;
                    if (model.OnToggleLockHostOnDisconnect != null) model.OnToggleLockHostOnDisconnect(next);
                    BuildLayout();
                    Invalidate();
                    Update();
                }, model.DisconnectPolicyPending);
            y += actH + S(10);
            divList.Add(new Rectangle(padX, y, innerW, 1));
            y += S(10);

            // Footer: [主界面] [快捷键] ... [退出远控]
            int btnH = S(30);
            AddActionSpot(padX, y, S(86), btnH, "ftr_home", "主界面", Theme.Glyph.Layers, false, false, true,
                delegate { if (model.OnRestoreMainWindow != null) model.OnRestoreMainWindow(); });
            AddActionSpot(padX + S(92), y, S(82), btnH, "ftr_keys", "快捷键", Theme.Glyph.Help, false, false, true,
                delegate { StreamControlCenterSession.ShowShortcutsHelpDialog(); });
            AddActionSpot(w - padX - S(98), y, S(98), btnH, "ftr_exit", "退出远控", Theme.Glyph.Exit, false, true, true,
                delegate { if (model.OnDisconnect != null) model.OnDisconnect(); });

            y += btnH + S(12);
            yDividers = divList.ToArray();
            if (!string.IsNullOrEmpty(prevFocusedId))
            {
                for (int i = 0; i < hotspots.Count; i++)
                {
                    if (string.Equals(hotspots[i].Id, prevFocusedId, StringComparison.Ordinal))
                    {
                        focusedNavIndex = i;
                        break;
                    }
                }
            }
            if (Width != w || Height != y)
            {
                Size = new Size(w, y);
                if (IsHandleCreated) ApplyRoundedRegion();
            }
        }

        private void AddActionSpot(int x, int y, int w, int h, string id, string label, Theme.Glyph glyph,
            bool active, bool danger, bool closeOnClick, Action onClick, bool pending = false)
        {
            hotspots.Add(new CommandHotspot
            {
                Id = id,
                Rect = new Rectangle(x, y, w, h),
                Label = label,
                Glyph = glyph,
                Active = active,
                Pending = pending,
                Danger = danger,
                CloseOnClick = closeOnClick,
                OnClick = onClick
            });
        }

        private int HitHotspot(Point pt)
        {
            for (int i = 0; i < hotspots.Count; i++)
            {
                if (hotspots[i].Rect.Contains(pt)) return i;
            }
            return -1;
        }

        private bool IsOverBitrate(Point pt) { return Rectangle.Inflate(bitrateTrackRect, S(10), S(11)).Contains(pt); }
        private bool IsOverVolume(Point pt) { return Rectangle.Inflate(volumeTrackRect, S(10), S(11)).Contains(pt); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (draggingWhich == 1)
            {
                UpdateBitrateFromX(e.X, false);
                return;
            }
            if (draggingWhich == 2)
            {
                UpdateVolumeFromX(e.X, false);
                return;
            }

            int hit = HitHotspot(e.Location);
            bool bitHot = IsOverBitrate(e.Location);
            bool volHot = IsOverVolume(e.Location);
            bool muteHot = volumeMuteRect.Contains(e.Location);
            if (hit != hoveredHotspotIndex || bitHot != hoveringBitrate || volHot != hoveringVolume || muteHot != hoveringMute)
            {
                hoveredHotspotIndex = hit;
                hoveringBitrate = bitHot;
                hoveringVolume = volHot;
                hoveringMute = muteHot;
                bitrateEmphasis.AnimateTo(bitHot ? 1f : 0f, 110, UiEase.EaseOutExpo);
                volumeEmphasis.AnimateTo(volHot ? 1f : 0f, 110, UiEase.EaseOutExpo);
                Invalidate();
            }
            Cursor = (hit >= 0 || bitHot || volHot || muteHot) ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (draggingWhich != 0) return;
            hoveredHotspotIndex = -1;
            hoveringBitrate = false;
            hoveringVolume = false;
            hoveringMute = false;
            bitrateEmphasis.AnimateTo(0f, 110, UiEase.EaseOutExpo);
            volumeEmphasis.AnimateTo(0f, 110, UiEase.EaseOutExpo);
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            if (IsOverBitrate(e.Location))
            {
                draggingWhich = 1;
                focusedNavIndex = -2;
                Capture = true;
                bitrateEmphasis.AnimateTo(1f, 80, UiEase.EaseOutCubic);
                UpdateBitrateFromX(e.X, true);
                return;
            }
            if (IsOverVolume(e.Location))
            {
                draggingWhich = 2;
                focusedNavIndex = -4;
                Capture = true;
                volumeEmphasis.AnimateTo(1f, 80, UiEase.EaseOutCubic);
                UpdateVolumeFromX(e.X, true);
                return;
            }
            if (volumeMuteRect.Contains(e.Location))
            {
                pressedMute = true;
                focusedNavIndex = -3;
                Capture = true;
                Invalidate();
                return;
            }

            int hit = HitHotspot(e.Location);
            if (hit >= 0 && hit < hotspots.Count)
            {
                // Arm on MouseDown; commit ONLY on MouseUp inside the same hotspot so dragging away cancels (especially Exit!)
                pressedHotspotIndex = hit;
                focusedNavIndex = hit;
                Capture = true;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (draggingWhich != 0)
            {
                int ended = draggingWhich;
                draggingWhich = 0;
                Capture = false;
                if (ended == 1) CommitCustomBitrate(pendingMbps, true);
                else if (ended == 2) ApplyVolume(EffectiveVolume, true);
                Invalidate();
                return;
            }
            if (pressedMute)
            {
                pressedMute = false;
                Capture = false;
                bool insideMute = volumeMuteRect.Contains(e.Location);
                Invalidate();
                if (insideMute)
                {
                    int next = EffectiveVolume == 0 ? Math.Max(15, lastNonZeroVol) : 0;
                    ApplyVolume(next, true);
                }
                return;
            }
            int armed = pressedHotspotIndex;
            pressedHotspotIndex = -1;
            Capture = false;
            int hit = HitHotspot(e.Location);
            Invalidate();
            bool matched = armed >= 0 && armed < hotspots.Count &&
                (armed == hit || (!hotspots[armed].Danger && Rectangle.Inflate(hotspots[armed].Rect, S(4), S(4)).Contains(e.Location)));
            if (matched)
            {
                ExecuteHotspot(armed);
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Capture) return;
            if (draggingWhich != 0)
            {
                int ended = draggingWhich;
                draggingWhich = 0;
                if (ended == 1) CommitCustomBitrate(pendingMbps, true);
                else if (ended == 2) ApplyVolume(EffectiveVolume, true);
                Invalidate();
            }
            if (pressedHotspotIndex != -1 || pressedMute)
            {
                pressedHotspotIndex = -1;
                pressedMute = false;
                Invalidate();
            }
        }

        private void ExecuteHotspot(int index)
        {
            if (index < 0 || index >= hotspots.Count) return;
            CommandHotspot hs = hotspots[index];
            Action act = hs.OnClick;
            if (hs.CloseOnClick && session != null) session.CloseAll();
            if (act != null)
            {
                try { act(); } catch { }
            }
        }

        private string ComputeVisualSignature()
        {
            int monCount = model.RemoteMonitors != null ? model.RemoteMonitors.Count : 0;
            int dispFpsInt = (int)Math.Round(model.HasDxgiDisplayStats && model.DisplayedFps >= 1.5 ? model.DisplayedFps : model.MeasuredFps);
            int p99Int = (int)Math.Round(model.FrameIntervalP99Ms);
            int rttInt = (int)Math.Round(model.LiveRttMs);
            return string.Concat(
                model.HostDisplayName ?? "", "|",
                model.CurrentWidth, "x", model.CurrentHeight, "|",
                dispFpsInt, "|", model.ConfirmedFps, "|", model.HostDisplayHz, "|", model.LocalDisplayHz, "|",
                p99Int, "|", rttInt, "|",
                model.TrueColor ? 1 : 0, model.HdrEnabled ? 1 : 0, model.QualityScenario, "|",
                model.Chroma444Enabled ? 1 : 0, model.Chroma444Active ? 1 : 0, model.Chroma444Pending ? 1 : 0, "|",
                model.PacingMode, "|", (int)model.QualityTier, "|", model.AutoBitrate ? 1 : 0, "|",
                model.BitrateKbps, "|", model.CustomBitrateKbps, "|", model.Fps, "|",
                model.DisplayScalePercent, "|", model.DisplayScalePending ? model.DisplayScalePendingTarget : 0, "|",
                (int)model.ResolutionMode, "|", model.SuperDisplayActive ? 1 : 0, "|", model.SharpnessPreset, "|",
                model.VolumePercent, "|", model.AudioMuted ? 1 : 0, "|",
                model.RemotePrivacyActive ? 1 : 0, model.PrivacyPending ? 1 : 0, model.PrivacyPendingTarget ? 1 : 0, "|",
                model.ScaleMode, "|", (int)model.MouseMode, "|", monCount, "|", model.SelectedMonitorIndex, "|",
                model.AutoClipboardSync ? 1 : 0, model.ClipboardSyncPending ? 1 : 0, model.ClipboardSyncPendingTarget ? 1 : 0, "|",
                model.IsFullscreen ? 1 : 0, model.ShowNetworkStats ? 1 : 0, model.MiniWindowMode ? 1 : 0, "|",
                model.LockHostOnDisconnect ? 1 : 0, model.DisconnectPolicyPending ? 1 : 0, model.RestoreHostAudioOnDisconnect ? 1 : 0, "|",
                model.ReconfigurePending ? 1 : 0, (int)model.PendingQualityTier, model.PendingFps, model.PendingTrueColor ? 1 : 0, model.PendingBitrateKbps, model.PendingAutoBitrate ? 1 : 0);
        }

        internal void RefreshFromModel()
        {
            if (IsDisposed) return;
            string sig = ComputeVisualSignature();
            if (string.Equals(sig, lastVisualSignature, StringComparison.Ordinal))
            {
                return; // Zero redundant layout & repaint when idle or telemetry unchanged
            }
            lastVisualSignature = sig;
            if (draggingWhich != 1)
            {
                int initKbps = !model.AutoBitrate && model.BitrateKbps > 0
                    ? model.BitrateKbps
                    : (model.CustomBitrateKbps > 0 ? model.CustomBitrateKbps : 14000);
                pendingMbps = Math.Max(1, Math.Min(200, (int)Math.Round(initKbps / 1000.0)));
                bitratePos.MoveTo((pendingMbps - 1) / 199f, 90);
            }
            if (draggingWhich != 2)
            {
                if (model.VolumePercent > 0) lastNonZeroVol = model.VolumePercent;
                volumePos.MoveTo(EffectiveVolume / 100f, 80);
            }
            BuildLayout();
            RefreshRepaintCountForTest++;
            Invalidate();
            Update();
        }

        private void NotifyAccessibilityFocusChanged()
        {
            if (!IsHandleCreated || IsDisposed) return;
            try
            {
                AccessibilityNotifyClients(AccessibleEvents.Focus, 0);
                AccessibilityNotifyClients(AccessibleEvents.NameChange, 0);
            }
            catch { }
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new CodexCommandAccessibleObject(this);
        }

        private sealed class CodexCommandAccessibleObject : ControlAccessibleObject
        {
            private readonly CodexStreamCommandForm owner;
            internal CodexCommandAccessibleObject(CodexStreamCommandForm owner) : base(owner) { this.owner = owner; }
            public override AccessibleRole Role { get { return AccessibleRole.Dialog; } }
            public override string Name
            {
                get
                {
                    if (owner.focusedNavIndex >= 0 && owner.focusedNavIndex < owner.hotspots.Count)
                    {
                        CommandHotspot hs = owner.hotspots[owner.focusedNavIndex];
                        string lbl = string.IsNullOrEmpty(hs.Label) ? (hs.Id == "hdr_close" ? "关闭控制中心" : hs.Id) : hs.Label;
                        if (hs.Pending) return lbl + "（确认中…）";
                        return lbl + (hs.Active ? "（当前已选）" : "");
                    }
                    if (owner.focusedNavIndex == -2) return "码率滑块 " + owner.pendingMbps + " Mbps";
                    if (owner.focusedNavIndex == -3) return owner.EffectiveVolume == 0 ? "取消静音" : "静音";
                    if (owner.focusedNavIndex == -4) return "音量滑块 " + owner.EffectiveVolume + "%";
                    return base.Name;
                }
            }
        }

        private List<int> BuildKeyboardNavOrder()
        {
            var nav = new List<int>(hotspots.Count + 3);
            for (int i = 0; i < hotspots.Count; i++) nav.Add(i);
            nav.Add(-2); // bitrate slider
            nav.Add(-3); // mute toggle
            nav.Add(-4); // volume slider
            nav.Sort(delegate(int a, int b)
            {
                Rectangle ra = GetNavRect(a);
                Rectangle rb = GetNavRect(b);
                int dy = ra.Top - rb.Top;
                if (Math.Abs(dy) > S(12)) return dy;
                return ra.Left.CompareTo(rb.Left);
            });
            return nav;
        }

        private Rectangle GetNavRect(int navId)
        {
            if (navId >= 0 && navId < hotspots.Count) return hotspots[navId].Rect;
            if (navId == -2) return Rectangle.Inflate(bitrateTrackRect, S(6), S(8));
            if (navId == -3) return volumeMuteRect;
            if (navId == -4) return Rectangle.Inflate(volumeTrackRect, S(6), S(8));
            return Rectangle.Empty;
        }

        internal string FocusedControlId
        {
            get
            {
                if (focusedNavIndex >= 0 && focusedNavIndex < hotspots.Count) return hotspots[focusedNavIndex].Id;
                if (focusedNavIndex == -2) return "slider_bitrate";
                if (focusedNavIndex == -3) return "btn_mute";
                if (focusedNavIndex == -4) return "slider_volume";
                return "";
            }
        }

        internal bool HandleKeyDown(Keys code, bool shift)
        {
            List<int> nav = BuildKeyboardNavOrder();
            if (nav.Count == 0) return false;
            keyboardFocusActive = true;

            // Live slider stepping when focused on bitrate or volume slider
            if (focusedNavIndex == -2 && (code == Keys.Left || code == Keys.Right))
            {
                CommitCustomBitrate(pendingMbps + (code == Keys.Right ? 5 : -5), true);
                return true;
            }
            if (focusedNavIndex == -4 && (code == Keys.Left || code == Keys.Right))
            {
                ApplyVolume(EffectiveVolume + (code == Keys.Right ? 5 : -5), true);
                return true;
            }

            int pos = nav.IndexOf(focusedNavIndex);
            if (code == Keys.Home)
            {
                focusedNavIndex = nav[0];
                Invalidate();
                NotifyAccessibilityFocusChanged();
                return true;
            }
            if (code == Keys.End)
            {
                focusedNavIndex = nav[nav.Count - 1];
                Invalidate();
                NotifyAccessibilityFocusChanged();
                return true;
            }
            if (code == Keys.Tab || code == Keys.Right || code == Keys.Left)
            {
                int dir = (code == Keys.Left || (code == Keys.Tab && shift)) ? -1 : 1;
                focusedNavIndex = pos < 0 ? (dir > 0 ? nav[0] : nav[nav.Count - 1]) : nav[(pos + dir + nav.Count) % nav.Count];
                Invalidate();
                NotifyAccessibilityFocusChanged();
                return true;
            }
            if (code == Keys.Down || code == Keys.Up)
            {
                if (pos < 0)
                {
                    focusedNavIndex = code == Keys.Down ? nav[0] : nav[nav.Count - 1];
                    Invalidate();
                    NotifyAccessibilityFocusChanged();
                    return true;
                }
                Rectangle curR = GetNavRect(focusedNavIndex);
                int curCx = curR.Left + curR.Width / 2;
                int bestId = -1;
                int bestRowDist = int.MaxValue;
                int bestXDist = int.MaxValue;
                for (int i = 0; i < nav.Count; i++)
                {
                    int cand = nav[i];
                    if (cand == focusedNavIndex) continue;
                    Rectangle cr = GetNavRect(cand);
                    int dy = code == Keys.Down ? (cr.Top - curR.Top) : (curR.Top - cr.Top);
                    if (dy <= S(12)) continue;
                    int dx = Math.Abs((cr.Left + cr.Width / 2) - curCx);
                    if (dy < bestRowDist - S(8) || (Math.Abs(dy - bestRowDist) <= S(8) && dx < bestXDist))
                    {
                        bestRowDist = dy;
                        bestXDist = dx;
                        bestId = cand;
                    }
                }
                if (bestId != -1) focusedNavIndex = bestId;
                else focusedNavIndex = code == Keys.Down ? nav[0] : nav[nav.Count - 1];
                Invalidate();
                NotifyAccessibilityFocusChanged();
                return true;
            }
            if (code == Keys.Enter || code == Keys.Space)
            {
                if (focusedNavIndex == -3)
                {
                    int next = EffectiveVolume == 0 ? Math.Max(15, lastNonZeroVol) : 0;
                    ApplyVolume(next, true);
                    return true;
                }
                if (focusedNavIndex >= 0 && focusedNavIndex < hotspots.Count)
                {
                    ExecuteHotspot(focusedNavIndex);
                    return true;
                }
                return true;
            }
            return false;
        }

        internal bool SimulateMousePressAndReleaseForTest(string downHotspotId, string upHotspotId)
        {
            int downIdx = -1;
            int upIdx = -1;
            for (int i = 0; i < hotspots.Count; i++)
            {
                if (hotspots[i].Id == downHotspotId) downIdx = i;
                if (hotspots[i].Id == upHotspotId) upIdx = i;
            }
            if (downIdx < 0) return false;
            Rectangle dr = hotspots[downIdx].Rect;
            Point dp = new Point(dr.Left + dr.Width / 2, dr.Top + dr.Height / 2);
            Point up = upIdx >= 0
                ? new Point(hotspots[upIdx].Rect.Left + hotspots[upIdx].Rect.Width / 2, hotspots[upIdx].Rect.Top + hotspots[upIdx].Rect.Height / 2)
                : new Point(2, 2);
            OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, dp.X, dp.Y, 0));
            OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, up.X, up.Y, 0));
            return true;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (IsOverBitrate(e.Location) || (hoveredHotspotIndex >= 0 && hotspots[hoveredHotspotIndex].Id.StartsWith("tier_")))
            {
                int next = Math.Max(1, Math.Min(200, pendingMbps + (e.Delta >= 0 ? 5 : -5)));
                CommitCustomBitrate(next, true);
            }
            else if (IsOverVolume(e.Location) || volumeMuteRect.Contains(e.Location))
            {
                ApplyVolume(EffectiveVolume + (e.Delta >= 0 ? 5 : -5), true);
            }
        }

        private void UpdateBitrateFromX(int x, bool animate)
        {
            float ratio = Math.Max(0f, Math.Min(1f, (float)(x - bitrateTrackRect.Left) / Math.Max(1, bitrateTrackRect.Width)));
            pendingMbps = 1 + (int)Math.Round(ratio * 199f);
            bitratePos.MoveTo((pendingMbps - 1) / 199f, animate ? 90 : 0);
            Invalidate();
        }

        private void CommitCustomBitrate(int mbps, bool animate)
        {
            pendingMbps = Math.Max(1, Math.Min(200, mbps));
            bitratePos.MoveTo((pendingMbps - 1) / 199f, animate ? 120 : 0);
            int kbps = pendingMbps * 1000;
            model.QualityScenario = 0;
            model.QualityTier = ControlQualityTier.Custom;
            model.AutoBitrate = false;
            model.BitrateKbps = kbps;
            model.ReconfigurePending = true;
            model.PendingQualityTier = ControlQualityTier.Custom;
            model.PendingAutoBitrate = false;
            model.PendingBitrateKbps = kbps;
            model.PendingFps = model.Fps;
            model.PendingTrueColor = model.TrueColor;
            model.CustomBitrateKbps = kbps;
            if (model.OnSelectQualityTier != null) model.OnSelectQualityTier(ControlQualityTier.Custom, kbps);
            else if (model.OnSelectBitrate != null) model.OnSelectBitrate(kbps, false);
            BuildLayout();
            Invalidate();
        }

        private void UpdateVolumeFromX(int x, bool animate)
        {
            float ratio = Math.Max(0f, Math.Min(1f, (float)(x - volumeTrackRect.Left) / Math.Max(1, volumeTrackRect.Width)));
            ApplyVolume((int)Math.Round(ratio * 100f), animate);
        }

        private void ApplyVolume(int percent, bool animate)
        {
            int p = Math.Max(0, Math.Min(100, percent));
            bool muted = p == 0;
            volumePos.MoveTo(p / 100f, animate ? 110 : 0);
            model.VolumePercent = p;
            model.AudioMuted = muted;
            if (p > 0) lastNonZeroVol = p;
            if (model.OnVolumeChanged != null) model.OnVolumeChanged(p, muted);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            g.Clear(Theme.Paper);
            var panelRect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            float panelR = S(12);
            if (!SystemInformation.HighContrast)
            {
                using (var panelPath = Theme.Round(panelRect, panelR))
                using (var panelGrad = new LinearGradientBrush(panelRect, Color.FromArgb(252, 249, 242), Color.FromArgb(241, 236, 224), LinearGradientMode.Vertical))
                {
                    g.FillPath(panelGrad, panelPath);
                    Theme.DrawLiquidGlassOptics(g, panelRect, panelR, false, 0.62f, true);
                    using (var borderPen = new Pen(Theme.StrokeStrong, 1f))
                        g.DrawPath(borderPen, panelPath);
                }
            }
            else
            {
                Theme.Surface(g, panelRect, panelR, Theme.Paper, Theme.StrokeStrong, 1f);
            }

            // Dividers
            if (yDividers != null)
            {
                using (var pen = new Pen(Theme.Divider, 1f))
                {
                    for (int i = 0; i < yDividers.Length; i++)
                        g.DrawLine(pen, yDividers[i].Left, yDividers[i].Top, yDividers[i].Right, yDividers[i].Top);
                }
            }

            // Header: pure transparent cow-cat cutout (no white .ico box) + host title + complete non-truncated live stats
            Theme.DrawBrandCatCutout(g,
                new RectangleF(headerLogoRect.X - S(1), headerLogoRect.Y + S(1), headerLogoRect.Width + S(2), headerLogoRect.Height - S(1)),
                false, true);
            int maxTitleW = Math.Max(80, headerCloseX - S(6) - S(56) - S(8) - headerTextLeft);
            TextRenderer.DrawText(g, model.HostDisplayName ?? "远程桌面", Theme.GetFont(Theme.TextSize.LabelBold),
                new Rectangle(headerTextLeft, S(10), maxTitleW, S(18)), Theme.Ink, Color.Transparent, SingleText | TextFormatFlags.EndEllipsis);

            double liveFps = model.HasDxgiDisplayStats && model.DisplayedFps >= 1.5
                ? model.DisplayedFps
                : model.MeasuredFps;
            string fpsPrefix = (model.HasDxgiDisplayStats && model.DisplayedFps >= 1.5) ? "出画" : "提交";
            string fpsNum = liveFps >= 1.5
                ? (liveFps.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + "fps")
                : ("静止(" + (model.ConfirmedFps > 0 ? model.ConfirmedFps : model.Fps) + "Hz)");
            string fpsStat = liveFps >= 1.5 ? (fpsPrefix + fpsNum) : ("静止省流(" + (model.ConfirmedFps > 0 ? model.ConfirmedFps : model.Fps) + "Hz)");
            string localHzTail = model.LocalDisplayHz >= 30 ? ("/" + model.LocalDisplayHz + "Hz") : "";
            string p99Tail = (liveFps >= 1.5 && model.FrameIntervalP99Ms > 0.2)
                ? (" · P99 " + model.FrameIntervalP99Ms.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + "ms")
                : "";
            string rttTail = model.LiveRttMs > 0.1
                ? (" · " + Math.Round(model.LiveRttMs).ToString(System.Globalization.CultureInfo.InvariantCulture) + "ms")
                : "";
            string resHead = model.CurrentWidth > 0 ? (model.CurrentWidth + "×" + model.CurrentHeight) : "";
            string subStat = (resHead.Length > 0 ? (resHead + " · ") : "") + fpsStat + localHzTail + p99Tail + rttTail;
            Font subFont = Theme.GetFont(Theme.TextSize.Small);
            if (TextRenderer.MeasureText(g, subStat, subFont, new Size(int.MaxValue, S(16)), SingleText).Width > maxTitleW)
            {
                string compactFps = liveFps >= 1.5 ? fpsNum : ("静止" + (model.ConfirmedFps > 0 ? model.ConfirmedFps : model.Fps) + "Hz");
                string compactP99 = (liveFps >= 1.5 && model.FrameIntervalP99Ms > 0.2)
                    ? (" · P99 " + model.FrameIntervalP99Ms.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + "ms")
                    : "";
                subStat = (resHead.Length > 0 ? (resHead + " · ") : "") + compactFps + localHzTail + compactP99 + rttTail;
                if (TextRenderer.MeasureText(g, subStat, subFont, new Size(int.MaxValue, S(16)), SingleText).Width > maxTitleW)
                    subStat = subStat.Replace(" · ", "·");
            }
            TextRenderer.DrawText(g, subStat, subFont,
                new Rectangle(headerTextLeft, S(27), maxTitleW, S(16)), Theme.Muted, Color.Transparent, SingleText | TextFormatFlags.EndEllipsis);

            // Row captions aligned cleanly from BuildLayout coordinates (transparent over panel frosted gradient)
            int padX = S(16);
            int capW = S(64);
            Font labelFont = Theme.GetFont(Theme.TextSize.Label);
            TextRenderer.DrawText(g, "场景模式", labelFont, new Rectangle(padX, scenarioRowY, capW, S(24)), Theme.BodyInk, Color.Transparent, SingleText | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "画质", labelFont, new Rectangle(padX, tierRowY, capW, S(25)), Theme.BodyInk, Color.Transparent, SingleText | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "码率", labelFont, new Rectangle(padX, bitrateRowY, capW, S(20)), Theme.BodyInk, Color.Transparent, SingleText | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "帧率", labelFont, new Rectangle(padX, fpsRowY, capW, S(24)), Theme.BodyInk, Color.Transparent, SingleText | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "系统缩放", labelFont, new Rectangle(padX, scaleRowY, capW, S(24)), Theme.BodyInk, Color.Transparent, SingleText | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "画面适配", labelFont, new Rectangle(padX, displayModeRowY, capW, S(24)), Theme.BodyInk, Color.Transparent, SingleText | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, "画面锐化", labelFont, new Rectangle(padX, sharpnessRowY, capW, S(24)), Theme.BodyInk, Color.Transparent, SingleText | TextFormatFlags.VerticalCenter);

            // Bitrate Slider & Readout
            PaintSlider(g, bitrateTrackRect, bitratePos.Value, bitrateEmphasis.Value, draggingWhich == 1);
            if (keyboardFocusActive && focusedNavIndex == -2)
                Theme.Surface(g, Rectangle.Inflate(bitrateTrackRect, S(6), S(7)), S(6), Color.Transparent, Theme.Accent, 1.6f);
            string bpsText = model.AutoBitrate ? ("自动 " + Math.Max(1, (int)Math.Round(model.BitrateKbps / 1000.0)) + "M") : (pendingMbps + " Mbps");
            TextRenderer.DrawText(g, bpsText, Theme.GetFont(Theme.TextSize.CodeBold), bitrateReadoutRect,
                Theme.Ink, Color.Transparent, SingleText | TextFormatFlags.Right | TextFormatFlags.VerticalCenter);

            // Volume Mute + Slider + Readout
            bool muted = EffectiveVolume == 0;
            bool muteFocused = keyboardFocusActive && focusedNavIndex == -3;
            Color muteBg = muted ? Theme.AccentLight : (hoveringMute || pressedMute ? Theme.NavHover : Theme.SurfaceSubtle);
            RectangleF muteDrawRect = pressedMute ? RectangleF.Inflate(volumeMuteRect, -0.55f * dpiScale, -0.55f * dpiScale) : (RectangleF)volumeMuteRect;
            Theme.Surface(g, muteDrawRect, S(6), muteBg, muteFocused ? Theme.Accent : Theme.Stroke, muteFocused ? 1.8f : 1f);
            if (!SystemInformation.HighContrast && (muted || hoveringMute || pressedMute))
                Theme.DrawLiquidGlassOptics(g, muteDrawRect, S(6), false, pressedMute ? 0.35f : 0.55f, false);
            int spDim = S(14);
            Theme.DrawGlyph(g, muted ? Theme.Glyph.VolumeOff : Theme.Glyph.Volume,
                new RectangleF(muteDrawRect.X + (muteDrawRect.Width - spDim) * 0.5f, muteDrawRect.Y + (muteDrawRect.Height - spDim) * 0.5f, spDim, spDim),
                muted ? Theme.Alert : Theme.BodyInk);
            PaintSlider(g, volumeTrackRect, volumePos.Value, volumeEmphasis.Value, draggingWhich == 2);
            if (keyboardFocusActive && focusedNavIndex == -4)
                Theme.Surface(g, Rectangle.Inflate(volumeTrackRect, S(6), S(7)), S(6), Color.Transparent, Theme.Accent, 1.6f);
            TextRenderer.DrawText(g, EffectiveVolume + "%", Theme.GetFont(Theme.TextSize.CodeBold), volumeReadoutRect,
                Theme.Ink, Color.Transparent, SingleText | TextFormatFlags.Right | TextFormatFlags.VerticalCenter);

            // All Hotspot Pills
            Font chipRegular = Theme.GetFont(Theme.TextSize.Small);
            Font chipBold = Theme.GetFont(Theme.TextSize.Caption);
            for (int i = 0; i < hotspots.Count; i++)
            {
                CommandHotspot hs = hotspots[i];
                bool hot = i == hoveredHotspotIndex;
                bool pressed = i == pressedHotspotIndex && hot;
                bool focused = keyboardFocusActive && i == focusedNavIndex;
                Color bg = hs.Danger
                    ? (pressed || hot ? Theme.Alert : Theme.AlertLight)
                    : hs.Active
                        ? (pressed ? Theme.AccentPressed : (hot ? Theme.AccentHover : Theme.Accent))
                        : hs.Pending
                            ? Theme.WarningLight
                            : (pressed ? Theme.NavActive : (hot ? Theme.NavHover : Theme.SurfaceSubtle));
                Color border = focused
                    ? (hs.Danger ? Theme.Alert : Theme.Ink)
                    : (hs.Danger
                        ? Theme.AlertBorder
                        : hs.Pending ? Theme.Warning : (hs.Active ? Theme.Accent : Theme.Stroke));
                Color fg = hs.Danger
                    ? (pressed || hot ? Theme.Paper : Theme.Alert)
                    : hs.Active ? Theme.Paper : (hs.Pending ? Theme.Warning : (hot ? Theme.Ink : Theme.BodyInk));

                RectangleF pillRect = pressed
                    ? RectangleF.Inflate(hs.Rect, -0.6f * dpiScale, -0.6f * dpiScale)
                    : (RectangleF)hs.Rect;
                Theme.Surface(g, pillRect, S(7), bg, border, focused ? 1.8f : (hs.Pending ? 1.4f : 1f));
                if (!SystemInformation.HighContrast && (hs.Active || hot || hs.Danger))
                {
                    bool darkPill = (bg.R * 299 + bg.G * 587 + bg.B * 114) < 135000;
                    Theme.DrawLiquidGlassOptics(g, pillRect, S(7), darkPill, hs.Active ? (hot ? 0.78f : 0.56f) : 0.45f, false);
                }

                if (hs.Glyph != Theme.Glyph.None && string.IsNullOrEmpty(hs.Label))
                {
                    float gSz = S(13);
                    Theme.DrawGlyph(g, hs.Glyph,
                        new RectangleF(pillRect.X + (pillRect.Width - gSz) * 0.5f, pillRect.Y + (pillRect.Height - gSz) * 0.5f, gSz, gSz), fg);
                    continue;
                }

                if (hs.Glyph != Theme.Glyph.None)
                {
                    float gSz = S(13);
                    float gap = S(4);
                    Font drawF = hs.Active || hs.Danger ? chipBold : chipRegular;
                    Size txtSz = TextRenderer.MeasureText(g, hs.Label, drawF, new Size(hs.Rect.Width, hs.Rect.Height), SingleText);
                    float totalW = gSz + gap + txtSz.Width;
                    float sx = Math.Max(pillRect.X + S(5), pillRect.X + (pillRect.Width - totalW) * 0.5f);
                    Theme.DrawGlyph(g, hs.Glyph, new RectangleF(sx, pillRect.Y + (pillRect.Height - gSz) * 0.5f, gSz, gSz), fg);
                    var txtBox = new Rectangle((int)Math.Round(sx + gSz + gap), hs.Rect.Y, Math.Max(8, hs.Rect.Right - (int)Math.Round(sx + gSz + gap) - S(4)), hs.Rect.Height);
                    TextRenderer.DrawText(g, hs.Label, drawF, txtBox, fg, Color.Transparent, SingleText | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                }
                else
                {
                    Font drawF = hs.Active ? chipBold : chipRegular;
                    TextRenderer.DrawText(g, hs.Label, drawF, hs.Rect, fg, Color.Transparent, SingleText | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                }
            }
        }

        private void PaintSlider(Graphics g, Rectangle track, float pos, float emphasis, bool dragging)
        {
            float clamped = Math.Max(0f, Math.Min(1f, pos));
            // Liquid Glass RangeSlider verb: razor-clean editorial track + thumb that swells into a wide translucent lens when held/hovered
            float lensT = dragging ? 1f : Math.Max(0f, Math.Min(1f, emphasis));
            float sleekH = Math.Max(2.8f, (3.4f + 0.9f * lensT) * dpiScale);
            var sleekTrack = new RectangleF(track.Left, track.Top + (track.Height - sleekH) * 0.5f, track.Width, sleekH);
            Theme.Surface(g, sleekTrack, sleekH * 0.5f, Theme.SwitchOffTrack, Color.Transparent);
            int thumbX = track.Left + (int)Math.Round(track.Width * clamped);
            float fillW = thumbX - sleekTrack.Left;
            if (fillW > 0.5f)
            {
                var fillRect = new RectangleF(sleekTrack.Left, sleekTrack.Top, fillW, sleekH);
                Theme.Surface(g, fillRect, sleekH * 0.5f, Theme.Accent, Color.Transparent);
            }
            float cy = track.Top + track.Height * 0.5f;
            float baseR = 5.6f * dpiScale;
            float thumbW = baseR * (2.0f + 1.45f * lensT);
            float thumbH = baseR * (2.0f + 0.28f * lensT);
            var thumbRect = new RectangleF(thumbX - thumbW * 0.5f, cy - thumbH * 0.5f, thumbW, thumbH);
            if (lensT > 0.04f && !SystemInformation.HighContrast)
            {
                var shRect = new RectangleF(thumbRect.X, thumbRect.Y + 1.2f * dpiScale, thumbRect.Width, thumbRect.Height);
                Theme.Surface(g, shRect, thumbRect.Height * 0.5f, Color.FromArgb((int)Math.Round(34f * lensT), Theme.Ink), Color.Transparent);
                // Translucent quartz lens revealing the track beneath while hovered/dragged
                Color glassCore = Color.FromArgb((int)Math.Round(244f - 54f * lensT), 252, 249, 242);
                Color glassRim = Color.FromArgb((int)Math.Round(195f * lensT + 40f), Theme.Accent);
                Theme.Surface(g, thumbRect, thumbRect.Height * 0.5f, glassCore, glassRim, 1.25f * dpiScale);
                Theme.DrawLiquidGlassOptics(g, thumbRect, thumbRect.Height * 0.5f, false, 0.92f, false);
                // Tiny centered ink core line for razor-sharp alignment feedback
                float coreW = Math.Max(2f, 2.2f * dpiScale);
                float coreH = Math.Max(4f, thumbH * 0.44f);
                Theme.Surface(g, new RectangleF(thumbX - coreW * 0.5f, cy - coreH * 0.5f, coreW, coreH), coreW * 0.5f, Theme.Accent, Color.Transparent);
            }
            else
            {
                using (var fill = new SolidBrush(Theme.Accent))
                using (var ring = new Pen(Theme.Paper, 1.5f * dpiScale))
                {
                    g.FillEllipse(fill, thumbRect);
                    g.DrawEllipse(ring, thumbRect);
                }
            }
        }

        internal bool ValidateLayoutAndHitTest(out string detail)
        {
            var client = new Rectangle(0, 0, Width, Height);
            for (int i = 0; i < hotspots.Count; i++)
            {
                Rectangle r = hotspots[i].Rect;
                if (r.Width <= 4 || r.Height <= 4 || !client.Contains(r))
                {
                    detail = "out-of-bounds: " + hotspots[i].Id + " " + r + " in " + Size;
                    return false;
                }
                for (int j = i + 1; j < hotspots.Count; j++)
                {
                    if (r.IntersectsWith(hotspots[j].Rect))
                    {
                        detail = "overlap: " + hotspots[i].Id + " vs " + hotspots[j].Id;
                        return false;
                    }
                }
            }
            detail = "spots=" + hotspots.Count + " size=" + Width + "x" + Height;
            return hotspots.Count >= 26;
        }

        internal bool TriggerHotspotForTest(string id)
        {
            for (int i = 0; i < hotspots.Count; i++)
            {
                if (string.Equals(hotspots[i].Id, id, StringComparison.Ordinal))
                {
                    Action act = hotspots[i].OnClick;
                    if (act != null) act();
                    return true;
                }
            }
            return false;
        }

        internal bool GetHotspotStateForTest(string id, out bool active, out bool pending, out string label)
        {
            for (int i = 0; i < hotspots.Count; i++)
            {
                if (string.Equals(hotspots[i].Id, id, StringComparison.Ordinal))
                {
                    active = hotspots[i].Active;
                    pending = hotspots[i].Pending;
                    label = hotspots[i].Label ?? "";
                    return true;
                }
            }
            active = false;
            pending = false;
            label = "";
            return false;
        }
    }
}
