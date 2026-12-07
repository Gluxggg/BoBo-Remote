using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DualRemote
{
    internal static class RemoteTheme
    {
        internal enum UiDesignMode
        {
            CodexInset = 0,
            ClassicCard = 1
        }

        internal static UiDesignMode CurrentMode { get; private set; }
        internal static event EventHandler ModeChanged;

        private static Color _chromeBg;
        private static Color _workspace;
        private static Color _paper;
        private static Color _surfaceSubtle;
        private static Color _navHover;
        private static Color _navActive;

        private static Color _ink;
        private static Color _bodyInk;
        private static Color _captionInk;
        private static Color _muted;
        private static Color _placeholder;

        private static Color _stroke;
        private static Color _strokeStrong;
        private static Color _divider;

        private static Color _accent;
        private static Color _accentHover;
        private static Color _accentPressed;
        private static Color _accentLight;
        private static Color _accentBorder;
        private static Color _accentSky;

        private static Color _disabledBg;
        private static Color _disabledText;

        private static Color _success;
        private static Color _successDot;
        private static Color _successLight;
        private static Color _successBorder;
        private static Color _warning;
        private static Color _warningDot;
        private static Color _warningLight;
        private static Color _warningBorder;
        private static Color _alert;
        private static Color _alertDot;
        private static Color _alertLight;
        private static Color _alertBorder;
        private static Color _switchOffTrack;
        private static Color _switchOffHover;
        private static Color _videoBackdrop;
        private static Color _overlaySurface;
        private static Color _overlayInk;
        private static Color _overlayMuted;

        internal static Color ChromeBg { get { return _chromeBg; } }
        internal static Color Rail { get { return _chromeBg; } }
        internal static Color Workspace { get { return _workspace; } }
        internal static Color Paper { get { return _paper; } }
        internal static Color SurfaceSubtle { get { return _surfaceSubtle; } }
        internal static Color NavHover { get { return _navHover; } }
        internal static Color NavActive { get { return _navActive; } }

        internal static Color Ink { get { return _ink; } }
        internal static Color BodyInk { get { return _bodyInk; } }
        internal static Color CaptionInk { get { return _captionInk; } }
        internal static Color Muted { get { return _muted; } }
        internal static Color Placeholder { get { return _placeholder; } }

        internal static Color Stroke { get { return _stroke; } }
        internal static Color StrokeStrong { get { return _strokeStrong; } }
        internal static Color Divider { get { return _divider; } }
        internal static Color WindowBorder { get { return _strokeStrong; } }

        internal static Color Accent { get { return _accent; } }
        internal static Color AccentHover { get { return _accentHover; } }
        internal static Color AccentPressed { get { return _accentPressed; } }
        internal static Color AccentLight { get { return _accentLight; } }
        internal static Color AccentBorder { get { return _accentBorder; } }
        internal static Color AccentSky { get { return _accentSky; } }

        internal static Color DisabledBg { get { return _disabledBg; } }
        internal static Color DisabledText { get { return _disabledText; } }

        internal static Color Success { get { return _success; } }
        internal static Color SuccessDot { get { return _successDot; } }
        internal static Color SuccessLight { get { return _successLight; } }
        internal static Color SuccessBorder { get { return _successBorder; } }
        internal static Color Warning { get { return _warning; } }
        internal static Color WarningDot { get { return _warningDot; } }
        internal static Color WarningLight { get { return _warningLight; } }
        internal static Color WarningBorder { get { return _warningBorder; } }
        internal static Color Alert { get { return _alert; } }
        internal static Color AlertDot { get { return _alertDot; } }
        internal static Color AlertLight { get { return _alertLight; } }
        internal static Color AlertBorder { get { return _alertBorder; } }
        internal static Color SwitchOffTrack { get { return _switchOffTrack; } }
        internal static Color SwitchOffHover { get { return _switchOffHover; } }
        internal static Color VideoBackdrop { get { return _videoBackdrop; } }
        internal static Color OverlaySurface { get { return _overlaySurface; } }
        internal static Color OverlayInk { get { return _overlayInk; } }
        internal static Color OverlayMuted { get { return _overlayMuted; } }

        private static readonly string MonoFamilyName = ResolveMonoFamily();
        private static readonly Font BodyFont = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular);
        private static readonly Font SmallFont = new Font("Microsoft YaHei UI", 9.0f, FontStyle.Regular);
        private static readonly Font CaptionFont = new Font("Microsoft YaHei UI", 9.0f, FontStyle.Bold);
        private static readonly Font LabelFont = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular);
        private static readonly Font LabelBoldFont = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
        private static readonly Font SectionFont = new Font("Microsoft YaHei UI", 11.0f, FontStyle.Bold);
        private static readonly Font TitleFont = new Font("Microsoft YaHei UI", 16.25f, FontStyle.Bold);
        private static readonly Font CodeFont = new Font(MonoFamilyName, 9.5f, FontStyle.Regular);
        private static readonly Font CodeBoldFont = new Font(MonoFamilyName, 9.75f, FontStyle.Bold);
        private static readonly Font BigCodeFont = new Font(MonoFamilyName, 16.5f, FontStyle.Bold);
        private static readonly Font PinDigitFont = new Font(MonoFamilyName, 20.0f, FontStyle.Bold);

        static RemoteTheme()
        {
            ApplyMode(UiDesignMode.CodexInset);
        }

        internal static void ApplyMode(UiDesignMode mode)
        {
            CurrentMode = mode;
            // Shared ink, editorial status accents, and dark stream-overlay surface across both design modes
            _ink = Color.FromArgb(26, 26, 26);              // #1A1A1A primary ink
            _bodyInk = Color.FromArgb(58, 58, 58);          // #3A3A3A mid charcoal
            _surfaceSubtle = Color.FromArgb(236, 230, 217); // #ECE6D9 subtle recessed stone
            _success = Color.FromArgb(38, 99, 71);
            _successDot = Color.FromArgb(47, 125, 87);
            _successLight = Color.FromArgb(230, 239, 230);
            _successBorder = Color.FromArgb(183, 206, 186);
            _warning = Color.FromArgb(154, 91, 19);
            _warningDot = Color.FromArgb(194, 120, 28);
            _warningLight = Color.FromArgb(244, 235, 220);
            _warningBorder = Color.FromArgb(222, 196, 154);
            _alert = Color.FromArgb(166, 52, 41);
            _alertDot = Color.FromArgb(201, 70, 56);
            _alertLight = Color.FromArgb(244, 228, 224);
            _alertBorder = Color.FromArgb(220, 182, 174);
            _videoBackdrop = Color.FromArgb(26, 26, 26);    // #1A1A1A
            _overlaySurface = Color.FromArgb(43, 43, 43);   // #2B2B2B
            _overlayInk = Color.FromArgb(243, 239, 230);    // #F3EFE6
            _overlayMuted = Color.FromArgb(184, 176, 160);

            if (mode == UiDesignMode.CodexInset)
            {
                // Dot Screen warm archival paper & ink palette (#F3EFE6 / #E8E2D4 / #3A3A3A / #2B2B2B / #1A1A1A)
                _chromeBg = Color.FromArgb(232, 226, 212);      // #E8E2D4 warm sand rail
                _workspace = Color.FromArgb(243, 239, 230);     // #F3EFE6 archival cream paper
                _paper = Color.FromArgb(250, 247, 240);         // #FAF7F0 softly lifted ivory card
                _navHover = Color.FromArgb(223, 216, 200);
                _navActive = Color.FromArgb(215, 208, 191);

                _captionInk = Color.FromArgb(102, 96, 85);      // warm editorial graphite
                _muted = Color.FromArgb(125, 118, 106);
                _placeholder = Color.FromArgb(166, 158, 144);

                _stroke = Color.FromArgb(221, 213, 197);
                _strokeStrong = Color.FromArgb(197, 187, 168);
                _divider = Color.FromArgb(228, 221, 208);

                _accent = Color.FromArgb(26, 26, 26);           // #1A1A1A
                _accentHover = Color.FromArgb(43, 43, 43);      // #2B2B2B
                _accentPressed = Color.FromArgb(58, 58, 58);    // #3A3A3A
                _accentLight = Color.FromArgb(232, 226, 212);   // #E8E2D4
                _accentBorder = Color.FromArgb(186, 176, 158);
                _accentSky = Color.FromArgb(143, 135, 120);

                _disabledBg = Color.FromArgb(228, 222, 209);
                _disabledText = Color.FromArgb(157, 149, 134);
                _switchOffTrack = Color.FromArgb(212, 204, 187);
                _switchOffHover = Color.FromArgb(196, 187, 168);
            }
            else
            {
                // Warm Sand & Deep Charcoal grouped-card edition (same #F3EFE6/#E8E2D4/#3A3A3A/#2B2B2B/#1A1A1A family)
                _chromeBg = Color.FromArgb(225, 218, 202);      // deeper linen rail
                _workspace = Color.FromArgb(232, 226, 212);     // #E8E2D4 warm sand workspace
                _paper = Color.FromArgb(243, 239, 230);         // #F3EFE6 warm paper grouped cards
                _navHover = Color.FromArgb(216, 209, 192);
                _navActive = Color.FromArgb(243, 239, 230);

                _captionInk = Color.FromArgb(96, 90, 79);
                _muted = Color.FromArgb(118, 111, 99);
                _placeholder = Color.FromArgb(158, 150, 136);

                _stroke = Color.FromArgb(212, 204, 187);
                _strokeStrong = Color.FromArgb(184, 174, 154);
                _divider = Color.FromArgb(220, 212, 196);

                _accent = Color.FromArgb(43, 43, 43);           // #2B2B2B deep charcoal
                _accentHover = Color.FromArgb(58, 58, 58);      // #3A3A3A
                _accentPressed = Color.FromArgb(26, 26, 26);    // #1A1A1A
                _accentLight = Color.FromArgb(227, 220, 205);
                _accentBorder = Color.FromArgb(175, 165, 146);
                _accentSky = Color.FromArgb(132, 124, 110);

                _disabledBg = Color.FromArgb(222, 215, 200);
                _disabledText = _muted;
                _switchOffTrack = Color.FromArgb(206, 198, 181);
                _switchOffHover = Color.FromArgb(189, 180, 162);
            }
            EventHandler handler = ModeChanged;
            if (handler != null) handler(null, EventArgs.Empty);
        }

        private static string ResolveMonoFamily()
        {
            try
            {
                using (var fc = new InstalledFontCollection())
                {
                    bool hasConsolas = false;
                    FontFamily[] fams = fc.Families;
                    for (int i = 0; i < fams.Length; i++)
                    {
                        string name = fams[i].Name;
                        if (string.Equals(name, "Cascadia Mono", StringComparison.OrdinalIgnoreCase))
                            return "Cascadia Mono";
                        if (string.Equals(name, "Consolas", StringComparison.OrdinalIgnoreCase))
                            hasConsolas = true;
                    }
                    if (hasConsolas) return "Consolas";
                }
            }
            catch { }
            return "Segoe UI";
        }

        internal enum TextSize { Small, Caption, Body, Label, LabelBold, Section, Title, Code, CodeBold, BigCode }

        internal enum ButtonStyle
        {
            Primary,
            Secondary,
            Navigation,
            NavSection,
            Quiet,
            Link,
            Caption,
            Close,
            AccentSoft,
            UnderlineTab,
            Chip,
            ToolbarAction,
            IconGhost,
            DangerPill,
            WarningSoft,
            DangerSoft
        }

        internal enum Glyph
        {
            None,
            Devices,
            AllDevices,
            BentoGrid,
            Desktop,
            WindowsTile,
            Smartphone,
            Laptop,
            Apple,
            Linux,
            Link,
            Assist,
            Star,
            StarFilled,
            Gear,
            Help,
            Compass,
            Refresh,
            History,
            CloudDownload,
            Layers,
            Folder,
            Send,
            Arrow,
            ChevronRight,
            ChevronLeft,
            ChevronDown,
            ChevronUp,
            Edit,
            Plus,
            Pin,
            Tray,
            Power,
            Sun,
            Dimmer,
            Minus,
            Maximize,
            Restore,
            Close,
            Shield,
            Privacy,
            ScreenLock,
            Key,
            Bolt,
            Copy,
            Image,
            Eye,
            EyeOff,
            Check,
            Info,
            InfoMark,
            MessageSquare,
            Bell,
            Menu,
            Terminal,
            Network,
            Globe,
            Server,
            Cpu,
            QualityHd,
            FloatBall,
            MoreDots,
            Trash,
            Lock,
            Keypad,
            Activity,
            Sliders,
            Mouse,
            Volume,
            VolumeOff,
            Speaker,
            Expand,
            SwitchDisplay,
            Keyboard,
            Camera,
            Mic,
            Window,
            Clipboard,
            Exit,
            Search,
            WarningMark,
            LayoutSwitch
        }

        internal enum PillTone { Neutral, Success, Warning, Alert, Info }

        internal enum TileStatus { None, Online, Offline, Warning }

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate uint GetDpiForWindowDelegate(IntPtr hwnd);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate uint GetDpiForSystemDelegate();

        private const int LogPixelsX = 88;
        private static bool dpiApiProbed;
        private static GetDpiForWindowDelegate pGetDpiForWindow;
        private static GetDpiForSystemDelegate pGetDpiForSystem;
        private static float cachedSystemDpiScale;

        private static void EnsureDpiApisProbed()
        {
            if (dpiApiProbed) return;
            dpiApiProbed = true;
            try
            {
                IntPtr user32 = GetModuleHandle("user32.dll");
                if (user32 != IntPtr.Zero)
                {
                    IntPtr fnWin = GetProcAddress(user32, "GetDpiForWindow");
                    if (fnWin != IntPtr.Zero)
                        pGetDpiForWindow = (GetDpiForWindowDelegate)Marshal.GetDelegateForFunctionPointer(fnWin, typeof(GetDpiForWindowDelegate));
                    IntPtr fnSys = GetProcAddress(user32, "GetDpiForSystem");
                    if (fnSys != IntPtr.Zero)
                        pGetDpiForSystem = (GetDpiForSystemDelegate)Marshal.GetDelegateForFunctionPointer(fnSys, typeof(GetDpiForSystemDelegate));
                }
            }
            catch { }
        }

        /// <summary>
        /// 跨 Windows 10 / 11 全版本可靠获取真实系统/窗口 DPI 缩放倍率（彻底绕开 csc.exe .NET 4.0 兼容模式下 Control.DeviceDpi 恒返回 96 的缺陷）。
        /// 与 AutoScaleMode.Dpi (GetDeviceCaps LOGPIXELSX) 严格 1:1 对齐，确保静态与动态控件缩放完全一致。
        /// </summary>
        internal static float GetDpiScale(Control control = null)
        {
            EnsureDpiApisProbed();
            try
            {
                if (control != null && !control.IsDisposed && control.IsHandleCreated && pGetDpiForWindow != null)
                {
                    uint winDpi = pGetDpiForWindow(control.Handle);
                    if (winDpi >= 72 && winDpi <= 960)
                        return Math.Max(1f, winDpi / 96f);
                }
            }
            catch { }

            if (cachedSystemDpiScale >= 1f)
                return cachedSystemDpiScale;

            float resolved = 1f;
            try
            {
                IntPtr screenDc = GetDC(IntPtr.Zero);
                if (screenDc != IntPtr.Zero)
                {
                    try
                    {
                        int dpiX = GetDeviceCaps(screenDc, LogPixelsX);
                        if (dpiX >= 72 && dpiX <= 960)
                            resolved = Math.Max(1f, dpiX / 96f);
                    }
                    finally
                    {
                        ReleaseDC(IntPtr.Zero, screenDc);
                    }
                }
            }
            catch { }

            if (resolved <= 1f && pGetDpiForSystem != null)
            {
                try
                {
                    uint sysDpi = pGetDpiForSystem();
                    if (sysDpi >= 72 && sysDpi <= 960)
                        resolved = Math.Max(1f, sysDpi / 96f);
                }
                catch { }
            }

            cachedSystemDpiScale = resolved;
            return resolved;
        }

        internal static Font GetFont(TextSize size)
        {
            switch (size)
            {
                case TextSize.Small: return SmallFont;
                case TextSize.Caption: return CaptionFont;
                case TextSize.Label: return LabelFont;
                case TextSize.LabelBold: return LabelBoldFont;
                case TextSize.Section: return SectionFont;
                case TextSize.Title: return TitleFont;
                case TextSize.Code: return CodeFont;
                case TextSize.CodeBold: return CodeBoldFont;
                case TextSize.BigCode: return BigCodeFont;
                default: return BodyFont;
            }
        }

        /// <summary>
        /// 双行自适应居中排版控件（主标题 + 副标题）：
        /// 在 OnPaint 时基于当前 Graphics 真实物理 DPI 即时度量两行文字高度并垂直居中绘制，
        /// 传入真实背景色以彻底消除 GDI ClearType 边缘彩边。
        /// </summary>
        internal sealed class TwoLineText : Control
        {
            private string titleText;
            private string subtitleText;
            private TextSize titleSize;
            private Color titleColor;
            private Color subtitleColor;
            private bool titleFollowsInk;
            private readonly bool subtitleFollowsMuted;
            private Color? surfaceOverride;

            internal TwoLineText(string title, string subtitle, TextSize titleFontKind = TextSize.Label,
                Color? customTitleColor = null, Color? customSubtitleColor = null)
            {
                this.titleText = title ?? "";
                this.subtitleText = subtitle ?? "";
                this.titleSize = titleFontKind;
                this.titleFollowsInk = !customTitleColor.HasValue || customTitleColor.Value == Ink;
                this.subtitleFollowsMuted = !customSubtitleColor.HasValue || customSubtitleColor.Value == Muted;
                this.titleColor = customTitleColor.HasValue ? customTitleColor.Value : Ink;
                this.subtitleColor = customSubtitleColor.HasValue ? customSubtitleColor.Value : Muted;
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                TabStop = false;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                BackColor = Paper;
            }

            internal string TitleText
            {
                get { return titleText; }
                set { titleText = value ?? ""; Invalidate(); }
            }

            internal string SubtitleText
            {
                get { return subtitleText; }
                set { subtitleText = value ?? ""; Invalidate(); }
            }

            internal void SetTitleColor(Color color)
            {
                titleColor = color;
                titleFollowsInk = (color == Ink);
                Invalidate();
            }

            internal void SetSurfaceOverride(Color? color)
            {
                surfaceOverride = color;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (Width <= 2 || Height <= 2) return;
                Graphics g = e.Graphics;
                Color bg = surfaceOverride.HasValue ? surfaceOverride.Value : ResolveSurface(this, Paper);
                g.Clear(bg);
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                Color effectiveTitleCol = titleFollowsInk ? Ink : titleColor;
                Color effectiveSubCol = subtitleFollowsMuted ? Muted : subtitleColor;
                float scale = Math.Max(1f, g.DpiX / 96f);
                Font fTitle = GetFont(titleSize);
                Font fSub = SmallFont;
                int availW = Math.Max(16, Width - 2);

                TextFormatFlags measureFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
                TextFormatFlags drawFlags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
                    | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

                Size szTitle = TextRenderer.MeasureText(g, string.IsNullOrEmpty(titleText) ? "Ag" : titleText, fTitle, new Size(int.MaxValue, Height), measureFlags);
                bool hasSub = !string.IsNullOrEmpty(subtitleText);
                if (!hasSub)
                {
                    int h1 = szTitle.Height + (int)Math.Ceiling(4f * scale);
                    var r1 = new Rectangle(0, (Height - h1) / 2, availW, h1);
                    TextRenderer.DrawText(g, titleText, fTitle, r1, effectiveTitleCol, bg, drawFlags);
                    return;
                }

                Size szSub = TextRenderer.MeasureText(g, subtitleText, fSub, new Size(int.MaxValue, Height), measureFlags);
                int row1H = szTitle.Height + (int)Math.Ceiling(3f * scale);
                int row2H = szSub.Height + (int)Math.Ceiling(3f * scale);
                int gap = Math.Max(1, (int)Math.Round(2f * scale));
                int totalH = row1H + gap + row2H;
                int startY = Math.Max(0, (Height - totalH) / 2);

                var rectTitle = new Rectangle(0, startY, availW, row1H);
                var rectSub = new Rectangle(0, startY + row1H + gap, availW, row2H);
                TextRenderer.DrawText(g, titleText, fTitle, rectTitle, effectiveTitleCol, bg, drawFlags);
                TextRenderer.DrawText(g, subtitleText, fSub, rectSub, effectiveSubCol, bg, drawFlags);
            }
        }

        /// <summary>
        /// 设备名称 + 状态微标签（支持在线呼吸绿点、本机/局域网与离线胶囊，传入真实填充底色消除 ClearType 彩边）。
        /// </summary>
        internal sealed class SelfDeviceTitle : Control
        {
            private readonly string hostTitle;
            private readonly string pillText;
            private readonly PillTone pillTone;
            private readonly string secondaryPillText;

            internal SelfDeviceTitle(string hostTitle, string pillText, PillTone pillTone = PillTone.Info, string secondaryPillText = null)
            {
                this.hostTitle = hostTitle ?? "";
                this.pillText = pillText ?? "";
                this.pillTone = pillTone;
                this.secondaryPillText = secondaryPillText ?? "";
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                TabStop = false;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                BackColor = Paper;
            }

            private static void MeasureMicroBadge(Graphics g, string caption, PillTone tone, float scale, out int width, out int height)
            {
                TextFormatFlags measureFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
                Size textSz = TextRenderer.MeasureText(g, caption, SmallFont, new Size(int.MaxValue, 128), measureFlags);
                bool hasDot = tone == PillTone.Success || tone == PillTone.Warning || tone == PillTone.Alert || tone == PillTone.Neutral;
                int dotExtra = hasDot ? (int)Math.Round(10 * scale) : 0;
                width = Math.Max((int)Math.Round(38 * scale), textSz.Width + dotExtra + (int)Math.Round(14 * scale));
                height = Math.Max((int)Math.Round(19 * scale), textSz.Height + (int)Math.Round(4 * scale));
            }

            private static void PaintMicroBadge(Graphics g, RectangleF box, string caption, PillTone tone, float scale)
            {
                Color fill, border, dotCol, fg;
                GetTagColors(tone, out fill, out border, out dotCol, out fg);
                bool hasDot = tone == PillTone.Success || tone == PillTone.Warning || tone == PillTone.Alert || tone == PillTone.Neutral;
                DrawStatusPill(g, box, 4.5f * scale, caption, SmallFont, fill, border, dotCol, fg,
                    hasDot, tone == PillTone.Success, scale, false, 6f, 5.2f, 4.5f);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Color bg = ResolveSurface(this, Paper);
                g.Clear(bg);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                float scale = Math.Max(1f, g.DpiX / 96f);
                Font nameFont = LabelBoldFont;
                TextFormatFlags measureFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

                bool hasPill1 = !string.IsNullOrEmpty(pillText);
                bool hasPill2 = !string.IsNullOrEmpty(secondaryPillText);
                int p1W = 0, p1H = 0, p2W = 0, p2H = 0;
                int gap1 = (int)Math.Round(9 * scale);
                int gap2 = (int)Math.Round(6 * scale);
                if (hasPill1) MeasureMicroBadge(g, pillText, pillTone, scale, out p1W, out p1H);
                if (hasPill2) MeasureMicroBadge(g, secondaryPillText, PillTone.Info, scale, out p2W, out p2H);

                int badgesReserve = (hasPill1 ? p1W + gap1 : 0) + (hasPill2 ? p2W + gap2 : 0);
                int maxNameW = Math.Max(40, Width - badgesReserve - 4);
                Size fullNameSz = TextRenderer.MeasureText(g, hostTitle, nameFont, new Size(int.MaxValue, Height), measureFlags);
                int drawNameW = Math.Min(maxNameW, fullNameSz.Width + (int)Math.Ceiling(4 * scale));

                var nameRect = new Rectangle(0, 0, drawNameW, Height);
                TextRenderer.DrawText(g, hostTitle, nameFont, nameRect, Ink, bg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
                    | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

                float cursorX = drawNameW + gap1;
                if (hasPill1 && cursorX + p1W <= Width)
                {
                    PaintMicroBadge(g, new RectangleF(cursorX, (Height - p1H) / 2f, p1W, p1H), pillText, pillTone, scale);
                    cursorX += p1W + gap2;
                }
                if (hasPill2 && cursorX + p2W <= Width)
                {
                    PaintMicroBadge(g, new RectangleF(cursorX, (Height - p2H) / 2f, p2W, p2H), secondaryPillText, PillTone.Info, scale);
                }
            }
        }

        private static void GetTagColors(PillTone tone, out Color fill, out Color border, out Color dotColor, out Color textColor)
        {
            if (tone == PillTone.Success)
            {
                fill = SuccessLight;
                border = SuccessBorder;
                dotColor = SuccessDot;
                textColor = Success;
            }
            else if (tone == PillTone.Warning)
            {
                fill = WarningLight;
                border = WarningBorder;
                dotColor = WarningDot;
                textColor = Warning;
            }
            else if (tone == PillTone.Alert)
            {
                fill = AlertLight;
                border = AlertBorder;
                dotColor = AlertDot;
                textColor = Alert;
            }
            else if (tone == PillTone.Info)
            {
                fill = AccentLight;
                border = AccentBorder;
                dotColor = Accent;
                textColor = AccentHover;
            }
            else
            {
                fill = SurfaceSubtle;
                border = Stroke;
                dotColor = Placeholder;
                textColor = CaptionInk;
            }
        }

        internal static Label Text(string content, TextSize size, Color color)
        {
            Font font = GetFont(size);
            return new Label
            {
                AutoEllipsis = true,
                Dock = DockStyle.Fill,
                ForeColor = color,
                Font = font,
                Text = content,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = Padding.Empty,
                BackColor = Color.Transparent,
                UseMnemonic = false
            };
        }

        internal static Button Action(string caption, ButtonStyle style, Glyph glyph = Glyph.None)
        {
            Font f = LabelFont;
            if (style == ButtonStyle.Primary || style == ButtonStyle.DangerPill || style == ButtonStyle.AccentSoft) f = LabelBoldFont;
            else if (style == ButtonStyle.Chip || style == ButtonStyle.Link || style == ButtonStyle.NavSection) f = SmallFont;
            else if (style == ButtonStyle.ToolbarAction) f = BodyFont;

            return new ActionButton(style, glyph)
            {
                Text = caption,
                AccessibleName = string.IsNullOrEmpty(caption) ? glyph.ToString() : caption,
                Font = f,
                Dock = DockStyle.Fill,
                Margin = Padding.Empty
            };
        }

        internal static void Highlight(Button button, bool active, bool instant = false)
        {
            var action = button as ActionButton;
            if (action == null) return;
            action.SetActive(active, instant);
        }

        internal static void SetGlyphTint(Button button, Color tint)
        {
            var action = button as ActionButton;
            if (action == null) return;
            action.CustomGlyphColor = tint;
            action.GlyphTracksAccent = tint == Accent;
            action.GlyphTracksBodyInk = tint == BodyInk;
            action.GlyphTracksMuted = tint == Muted;
            action.Invalidate();
        }

        internal static void SetNavIndent(Button button, int indentPx)
        {
            var action = button as ActionButton;
            if (action == null) return;
            action.NavIndent = indentPx;
            action.Invalidate();
        }

        internal static void SetIndicatorDot(Button button, bool show, Color color)
        {
            var action = button as ActionButton;
            if (action == null) return;
            action.ShowIndicatorDot = show;
            action.IndicatorDotColor = color;
            action.IndicatorDotTracksAccent = color == Accent;
            action.Invalidate();
        }

        internal static void SetQuickDeviceIndicator(Button button, bool hasDevice, bool online)
        {
            var action = button as ActionButton;
            if (action == null) return;
            action.LeadingDotVisible = hasDevice;
            action.LeadingDotColor = online ? SuccessDot : StrokeStrong;
            action.FilledTileColor = hasDevice ? (online ? Accent : Placeholder) : Color.Empty;
            action.TileTracksAccent = hasDevice && online;
            action.CustomGlyphColor = hasDevice ? Paper : Muted;
            action.GlyphTracksMuted = !hasDevice;
            action.ShowIndicatorDot = false;
            action.Invalidate();
        }

        internal static void SetChevronExpanded(Button button, bool expanded)
        {
            var action = button as ActionButton;
            if (action == null) return;
            action.AnimateGroupChevron = true;
            action.SetActive(expanded);
        }

        internal static void ChangeGlyph(Button button, Glyph glyph)
        {
            var action = button as ActionButton;
            if (action == null || action.Icon == glyph) return;
            action.Icon = glyph;
            action.Invalidate();
        }

        internal static void ChangeStyle(Button button, ButtonStyle style)
        {
            var action = button as ActionButton;
            if (action == null || action.Style == style) return;
            action.Style = style;
            action.Font = (style == ButtonStyle.Primary || style == ButtonStyle.DangerPill) ? LabelBoldFont : LabelFont;
            action.Invalidate();
        }

        internal static TableLayoutPanel Grid(int columns)
        {
            return new GridPanel
            {
                ColumnCount = columns,
                RowCount = 0,
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                BackColor = Color.Transparent
            };
        }

        internal class GridPanel : TableLayoutPanel
        {
            internal GridPanel()
            {
                DoubleBuffered = true;
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                Color bg = BackColor.A == 255 ? BackColor : ResolveSurface(this, Workspace);
                FillBg(e.Graphics, e.ClipRectangle, bg);
            }

            protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
            {
                var oldColumnSize = new float[ColumnStyles.Count];
                var oldRowSize = new float[RowStyles.Count];
                for (int i = 0; i < oldColumnSize.Length; i++) oldColumnSize[i] = ColumnStyles[i].Width;
                for (int i = 0; i < oldRowSize.Length; i++) oldRowSize[i] = RowStyles[i].Height;
                base.ScaleControl(factor, specified);
                if ((specified & BoundsSpecified.Width) != 0)
                    for (int i = 0; i < oldColumnSize.Length; i++)
                        if (ColumnStyles[i].SizeType == SizeType.Absolute) ColumnStyles[i].Width = oldColumnSize[i] * factor.Width;
                if ((specified & BoundsSpecified.Height) != 0)
                    for (int i = 0; i < oldRowSize.Length; i++)
                        if (RowStyles[i].SizeType == SizeType.Absolute) RowStyles[i].Height = oldRowSize[i] * factor.Height;
            }
        }

        internal static void Row(TableLayoutPanel grid, float height, params Control[] controls)
        {
            int row = grid.RowCount++;
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            for (int col = 0; col < controls.Length; col++)
                if (controls[col] != null) grid.Controls.Add(controls[col], col, row);
        }

        internal static void FillRow(TableLayoutPanel grid, Control content = null)
        {
            int row = grid.RowCount++;
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            if (content != null) grid.Controls.Add(content, 0, row);
        }

        internal static void FillColumn(TableLayoutPanel grid)
        {
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        }

        internal static void FixedColumn(TableLayoutPanel grid, int width)
        {
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
        }

        internal static Panel Rule()
        {
            return new Panel { Dock = DockStyle.Fill, BackColor = Divider, Margin = Padding.Empty, TabStop = false };
        }

        internal static Panel StrongRule()
        {
            return new Panel { Dock = DockStyle.Fill, BackColor = Stroke, Margin = Padding.Empty, TabStop = false };
        }

        internal static ComboBox Choice(string name, bool editable)
        {
            if (!editable)
            {
                return new StyledChoiceBox
                {
                    AccessibleName = name
                };
            }
            return new ComboBox
            {
                AccessibleName = name,
                Dock = DockStyle.None,
                DropDownStyle = ComboBoxStyle.DropDown,
                FlatStyle = FlatStyle.Flat,
                BackColor = Paper,
                ForeColor = Ink,
                Font = BodyFont,
                Margin = Padding.Empty
            };
        }

        internal sealed class StyledChoiceBox : ComboBox
        {
            private const int WmPaint = 0x000F;
            private const int WmEraseBkgnd = 0x0014;
            private const int WmKeyDown = 0x0100;
            private const int WmSysKeyDown = 0x0104;
            private const int CbShowDropDown = 0x014F;
            private const int CbGetDroppedState = 0x0157;
            private const int WmLButtonDown = 0x0201;
            private const int WmLButtonUp = 0x0202;
            private const int WmLButtonDblClk = 0x0203;
            private const int WmMouseWheel = 0x020A;
            private const int WmPrint = 0x0317;
            private const int WmPrintClient = 0x0318;
            private const int DefaultMaxVisibleItems = 10;

            internal struct ChoicePopupLayout
            {
                internal Rectangle Bounds;
                internal int RowHeight;
                internal int RowGap;
                internal int PadX;
                internal int PadY;
                internal int ContentHeight;
                internal int ViewportHeight;
                internal bool NeedsScroll;
                internal bool OpensUpward;
                internal int ScrollbarReserve;
                internal int VisibleItemCount;
            }

            [ThreadStatic]
            private static StyledChoiceBox activeDroppedChoice;

            private readonly UiTransition hoverTransition;
            private readonly UiTransition openTransition;
            private StyledChoicePopup activePopup;
            private PopupMessageFilter popupFilter;
            private Form hookedOwnerForm;
            private bool hovered;
            private long suppressReopenUntilTicks;

            internal StyledChoiceBox()
            {
                hoverTransition = new UiTransition(this);
                openTransition = new UiTransition(this);
                Dock = DockStyle.None;
                DropDownStyle = ComboBoxStyle.DropDownList;
                FlatStyle = FlatStyle.Flat;
                DrawMode = DrawMode.OwnerDrawFixed;
                IntegralHeight = false;
                MaxDropDownItems = DefaultMaxVisibleItems;
                BackColor = Paper;
                ForeColor = Ink;
                Font = BodyFont;
                Cursor = Cursors.Hand;
                Margin = Padding.Empty;
            }

            internal bool IsPopupOpen
            {
                get { return activePopup != null && !activePopup.IsDisposed && activePopup.Visible; }
            }

            internal StyledChoicePopup ActivePopupForTest
            {
                get { return activePopup; }
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                UpdateClosedItemHeight();
            }

            protected override void OnFontChanged(EventArgs e)
            {
                base.OnFontChanged(e);
                UpdateClosedItemHeight();
            }

            private void UpdateClosedItemHeight()
            {
                if (!IsHandleCreated) return;
                float scale = GetDpiScale(this);
                int desired = Math.Max(18, Math.Min(36, (int)Math.Round(22f * scale)));
                try { ItemHeight = desired; } catch { }
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                hovered = true;
                hoverTransition.AnimateTo(Enabled ? 1f : 0f, 110, UiEase.EaseOutExpo);
                Invalidate();
                base.OnMouseEnter(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                hovered = false;
                hoverTransition.AnimateTo(0f, 110, UiEase.EaseOutExpo);
                Invalidate();
                base.OnMouseLeave(e);
            }

            protected override void OnGotFocus(EventArgs e)
            {
                Invalidate();
                base.OnGotFocus(e);
            }

            protected override void OnLostFocus(EventArgs e)
            {
                Invalidate();
                base.OnLostFocus(e);
            }

            protected override void OnVisibleChanged(EventArgs e)
            {
                if (!Visible && IsPopupOpen) ClosePopup();
                base.OnVisibleChanged(e);
            }

            internal static StyledChoiceBox ActiveDroppedChoice
            {
                get { return activeDroppedChoice != null && !activeDroppedChoice.IsDisposed && activeDroppedChoice.IsPopupOpen ? activeDroppedChoice : null; }
            }

            internal static void CloseAnyDroppedDown()
            {
                StyledChoiceBox active = activeDroppedChoice;
                if (active != null && !active.IsDisposed)
                {
                    active.ClosePopup();
                }
                activeDroppedChoice = null;
            }

            internal static ComboBox FindDroppedComboBox(Control root)
            {
                if (root == null || root.IsDisposed) return null;
                var styled = root as StyledChoiceBox;
                if (styled != null)
                {
                    if (styled.IsPopupOpen) return styled;
                    return null;
                }
                var cb = root as ComboBox;
                if (cb != null && cb.DroppedDown) return cb;
                foreach (Control child in root.Controls)
                {
                    ComboBox found = FindDroppedComboBox(child);
                    if (found != null) return found;
                }
                return null;
            }

            internal static ChoicePopupLayout ComputePopupLayout(
                Rectangle anchorScreen,
                Rectangle workingArea,
                int itemCount,
                int maxMeasuredTextWidth,
                float dpiScale,
                int maxVisibleItems)
            {
                float scale = Math.Max(1f, Math.Min(2.5f, dpiScale));
                int count = Math.Max(0, itemCount);
                int rowH = Math.Max(30, (int)Math.Round(34f * scale));
                int rowGap = Math.Max(2, (int)Math.Round(2f * scale));
                int padX = Math.Max(5, (int)Math.Round(6f * scale));
                int padY = Math.Max(5, (int)Math.Round(6f * scale));
                int gap = Math.Max(4, (int)Math.Round(5f * scale));
                int margin = Math.Max(8, (int)Math.Round(10f * scale));
                const int border = 2;

                int contentH = count > 0 ? count * rowH + (count - 1) * rowGap : rowH;
                int capItems = Math.Max(4, maxVisibleItems);
                int cappedCount = Math.Min(Math.Max(1, count), capItems);
                int idealViewportH = cappedCount * rowH + Math.Max(0, cappedCount - 1) * rowGap;
                int idealPopupH = idealViewportH + padY * 2 + border;

                int spaceBelow = Math.Max(0, workingArea.Bottom - (anchorScreen.Bottom + gap) - margin);
                int spaceAbove = Math.Max(0, (anchorScreen.Top - gap) - workingArea.Top - margin);
                bool opensUpward = (spaceBelow < idealPopupH) && (spaceAbove > spaceBelow);
                int minH = rowH + padY * 2 + border;
                int availSpace = Math.Max(minH, opensUpward ? spaceAbove : spaceBelow);
                int maxScreenH = Math.Max(minH, workingArea.Height - margin * 2);
                int popupH = Math.Min(idealPopupH, Math.Min(availSpace, maxScreenH));
                int viewportH = Math.Max(rowH, popupH - padY * 2 - border);
                bool needsScroll = contentH > viewportH;
                if (!needsScroll && count > 0)
                {
                    viewportH = contentH;
                    popupH = contentH + padY * 2 + border;
                }

                int scrollReserve = needsScroll ? Math.Max(10, (int)Math.Round(12f * scale)) : 0;
                int visibleCount = count <= 0
                    ? 0
                    : (needsScroll ? Math.Max(1, (viewportH + rowGap) / Math.Max(1, rowH + rowGap)) : count);

                int innerLeftPad = Math.Max(10, (int)Math.Round(12f * scale));
                int rightCheckReserve = Math.Max(26, (int)Math.Round(30f * scale));
                int safetyPad = Math.Max(4, (int)Math.Round(6f * scale));
                int contentNeededW = border + padX * 2 + innerLeftPad + Math.Max(0, maxMeasuredTextWidth)
                    + rightCheckReserve + scrollReserve + safetyPad;
                int maxScreenW = Math.Max(anchorScreen.Width, workingArea.Width - margin * 2);
                int popupW = Math.Min(maxScreenW, Math.Max(anchorScreen.Width, contentNeededW));

                int x = anchorScreen.Left;
                if (x + popupW > workingArea.Right - margin)
                    x = workingArea.Right - margin - popupW;
                if (x < workingArea.Left + margin)
                    x = workingArea.Left + margin;

                int y = opensUpward ? (anchorScreen.Top - gap - popupH) : (anchorScreen.Bottom + gap);
                if (y < workingArea.Top + margin)
                    y = workingArea.Top + margin;
                if (y + popupH > workingArea.Bottom - margin)
                    y = Math.Max(workingArea.Top + margin, workingArea.Bottom - margin - popupH);

                return new ChoicePopupLayout
                {
                    Bounds = new Rectangle(x, y, popupW, popupH),
                    RowHeight = rowH,
                    RowGap = rowGap,
                    PadX = padX,
                    PadY = padY,
                    ContentHeight = contentH,
                    ViewportHeight = viewportH,
                    NeedsScroll = needsScroll,
                    OpensUpward = opensUpward,
                    ScrollbarReserve = scrollReserve,
                    VisibleItemCount = visibleCount
                };
            }

            private int MeasureMaxItemTextWidth(out string[] labels)
            {
                int count = Items.Count;
                labels = new string[count];
                int maxItemW = 0;
                TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
                var limit = new Size(int.MaxValue, int.MaxValue);
                Graphics g = null;
                try
                {
                    if (IsHandleCreated) g = CreateGraphics();
                    for (int i = 0; i < count; i++)
                    {
                        string itemText = GetItemText(Items[i]) ?? "";
                        labels[i] = itemText;
                        if (itemText.Length == 0) continue;
                        Size sz = g != null
                            ? TextRenderer.MeasureText(g, itemText, LabelBoldFont, limit, flags)
                            : TextRenderer.MeasureText(itemText, LabelBoldFont, limit, flags);
                        if (sz.Width > maxItemW) maxItemW = sz.Width;
                    }
                }
                finally
                {
                    if (g != null) g.Dispose();
                }
                return maxItemW;
            }

            internal void SyncDropDownWidth()
            {
                float scale = GetDpiScale(this);
                string[] labels;
                int maxItemW = MeasureMaxItemTextWidth(out labels);
                int anchorW = (Parent is InputShell && Parent.Width > 0) ? Parent.Width : Width;
                Rectangle wa = IsHandleCreated
                    ? Screen.FromControl(this).WorkingArea
                    : Screen.PrimaryScreen.WorkingArea;
                ChoicePopupLayout layout = ComputePopupLayout(
                    new Rectangle(0, 0, Math.Max(16, anchorW), Math.Max(24, Height)),
                    wa,
                    labels.Length,
                    maxItemW,
                    scale,
                    Math.Max(DefaultMaxVisibleItems, MaxDropDownItems));
                DropDownWidth = Math.Max(16, layout.Bounds.Width);
            }

            internal bool IsPopupScrollableAt(Point screenPt)
            {
                return IsPopupOpen && activePopup.HasOverflow && activePopup.Bounds.Contains(screenPt);
            }

            internal void TogglePopupFromUserClick()
            {
                if (IsPopupOpen)
                {
                    ClosePopup(true);
                    return;
                }
                if (System.Diagnostics.Stopwatch.GetTimestamp() < suppressReopenUntilTicks) return;
                OpenPopup();
            }

            internal void OpenPopup()
            {
                if (IsDisposed || !Enabled || Items.Count == 0 || !IsHandleCreated) return;
                if (IsPopupOpen) return;

                CloseAnyDroppedDown();
                float scale = GetDpiScale(this);
                string[] labels;
                int maxItemW = MeasureMaxItemTextWidth(out labels);
                if (labels.Length == 0) return;

                Control anchorCtrl = (Parent is InputShell && !Parent.IsDisposed && Parent.IsHandleCreated)
                    ? Parent
                    : (Control)this;
                Rectangle anchorScreen = anchorCtrl.RectangleToScreen(anchorCtrl.ClientRectangle);
                Screen scr = Screen.FromControl(anchorCtrl);
                Rectangle workingArea = scr != null ? scr.WorkingArea : Screen.PrimaryScreen.WorkingArea;
                int maxVis = Math.Max(DefaultMaxVisibleItems, MaxDropDownItems);
                ChoicePopupLayout layout = ComputePopupLayout(
                    anchorScreen,
                    workingArea,
                    labels.Length,
                    maxItemW,
                    scale,
                    maxVis);
                DropDownWidth = Math.Max(16, layout.Bounds.Width);

                OnDropDown(EventArgs.Empty);
                var popup = new StyledChoicePopup(this, labels, SelectedIndex, layout, scale, Font);
                activePopup = popup;
                activeDroppedChoice = this;

                Form ownerForm = FindForm();
                if (ownerForm != null && !ownerForm.IsDisposed && ownerForm.Visible)
                    popup.Show(ownerForm);
                else
                    popup.Show();
                popup.EnsureTopMost();

                if (IsDisposed || !object.ReferenceEquals(activePopup, popup) || popup.IsDisposed) return;

                if (ownerForm != null && !ownerForm.IsDisposed)
                {
                    hookedOwnerForm = ownerForm;
                    hookedOwnerForm.Deactivate += OnOwnerWindowDismiss;
                    hookedOwnerForm.Move += OnOwnerWindowDismiss;
                    hookedOwnerForm.Resize += OnOwnerWindowDismiss;
                    hookedOwnerForm.FormClosing += OnOwnerFormClosing;
                }

                popupFilter = new PopupMessageFilter(this, popup, anchorCtrl);
                Application.AddMessageFilter(popupFilter);
            }

            internal void ClosePopup(bool suppressImmediateReopen = false, bool immediateDispose = false)
            {
                if (suppressImmediateReopen)
                {
                    suppressReopenUntilTicks = System.Diagnostics.Stopwatch.GetTimestamp()
                        + (System.Diagnostics.Stopwatch.Frequency * 180L) / 1000L;
                }

                PopupMessageFilter filter = popupFilter;
                popupFilter = null;
                if (filter != null)
                {
                    try { Application.RemoveMessageFilter(filter); } catch { }
                }

                Form ownerForm = hookedOwnerForm;
                hookedOwnerForm = null;
                if (ownerForm != null)
                {
                    try
                    {
                        ownerForm.Deactivate -= OnOwnerWindowDismiss;
                        ownerForm.Move -= OnOwnerWindowDismiss;
                        ownerForm.Resize -= OnOwnerWindowDismiss;
                        ownerForm.FormClosing -= OnOwnerFormClosing;
                    }
                    catch { }
                }

                StyledChoicePopup popup = activePopup;
                activePopup = null;
                if (object.ReferenceEquals(activeDroppedChoice, this)) activeDroppedChoice = null;

                if (popup != null)
                {
                    popup.StopAnimationsAndHide();
                    // Defer Close/Dispose past the active WinForms message frame (e.g. Control.WmMouseUp) to prevent ObjectDisposedException.
                    if (immediateDispose || IsDisposed || Disposing || !IsHandleCreated)
                    {
                        DisposePopupSafely(popup);
                    }
                    else
                    {
                        try
                        {
                            BeginInvoke(new Action(delegate { DisposePopupSafely(popup); }));
                        }
                        catch
                        {
                            DisposePopupSafely(popup);
                        }
                    }
                }

                if (popup != null && !IsDisposed)
                {
                    OnDropDownClosed(EventArgs.Empty);
                }
            }

            private static void DisposePopupSafely(StyledChoicePopup popup)
            {
                if (popup == null || popup.IsDisposed) return;
                try { popup.Close(); } catch { }
                try { if (!popup.IsDisposed) popup.Dispose(); } catch { }
            }

            internal void CommitPopupSelection(int index)
            {
                ClosePopup(false);
                if (IsDisposed || index < 0 || index >= Items.Count) return;
                if (SelectedIndex != index)
                {
                    SelectedIndex = index;
                    OnSelectionChangeCommitted(EventArgs.Empty);
                }
                else
                {
                    Invalidate();
                }
            }

            private void OnOwnerWindowDismiss(object sender, EventArgs e)
            {
                ClosePopup(false);
            }

            private void OnOwnerFormClosing(object sender, FormClosingEventArgs e)
            {
                ClosePopup(false);
            }

            protected override void OnDropDown(EventArgs e)
            {
                activeDroppedChoice = this;
                openTransition.AnimateTo(1f, 170, UiEase.EaseOutQuint);
                Invalidate();
                base.OnDropDown(e);
            }

            protected override void OnDropDownClosed(EventArgs e)
            {
                if (object.ReferenceEquals(activeDroppedChoice, this)) activeDroppedChoice = null;
                openTransition.AnimateTo(0f, 160, UiEase.EaseOutQuint);
                Invalidate();
                base.OnDropDownClosed(e);
            }

            protected override void OnHandleDestroyed(EventArgs e)
            {
                ClosePopup(false, true);
                base.OnHandleDestroyed(e);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    ClosePopup(false, true);
                    if (object.ReferenceEquals(activeDroppedChoice, this))
                        activeDroppedChoice = null;
                }
                base.Dispose(disposing);
            }

            protected override void OnSelectedIndexChanged(EventArgs e)
            {
                Invalidate();
                base.OnSelectedIndexChanged(e);
            }

            protected override void OnEnabledChanged(EventArgs e)
            {
                if (!Enabled && IsPopupOpen) ClosePopup(false);
                BackColor = Enabled ? Paper : SurfaceSubtle;
                ForeColor = Enabled ? Ink : Muted;
                Invalidate();
                if (Parent != null) Parent.Invalidate();
                base.OnEnabledChanged(e);
            }

            protected override void OnTextChanged(EventArgs e)
            {
                Invalidate();
                base.OnTextChanged(e);
            }

            protected override void OnDrawItem(DrawItemEventArgs e)
            {
                if ((e.State & DrawItemState.ComboBoxEdit) != 0)
                {
                    PaintClosedFace(e.Graphics, e.Bounds);
                }
            }

            internal void PaintClosedFace(Graphics g, Rectangle bounds)
            {
                if (g == null || bounds.Width <= 0 || bounds.Height <= 0) return;
                bool highContrast = SystemInformation.HighContrast;
                Color bg = highContrast ? SystemColors.Window : (Enabled ? Paper : SurfaceSubtle);
                FillBg(g, bounds, bg);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                float scale = Math.Max(1f, g.DpiX / 96f);
                int leftPad = Math.Max(4, (int)Math.Round(4f * scale));
                int rightPad = Math.Max(6, (int)Math.Round(6f * scale));
                float chevSize = (float)Math.Round(13f * scale);
                int chevReserve = (int)Math.Ceiling(chevSize + rightPad + 4f * scale);

                var textRect = new Rectangle(
                    bounds.X + leftPad,
                    bounds.Y,
                    Math.Max(8, bounds.Width - leftPad - chevReserve),
                    bounds.Height);
                string display = (SelectedIndex >= 0 && SelectedIndex < Items.Count)
                    ? GetItemText(Items[SelectedIndex])
                    : (Text ?? "");
                Color fg = highContrast
                    ? (Enabled ? SystemColors.WindowText : SystemColors.GrayText)
                    : (Enabled ? Ink : Muted);
                TextRenderer.DrawText(g, display, Font, textRect, fg, bg,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine
                    | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

                float hoverT = Enabled ? Math.Max(hoverTransition.Value, hovered && !hoverTransition.IsRunning ? 1f : 0f) : 0f;
                float openT = openTransition.IsRunning ? openTransition.Value : (IsPopupOpen ? 1f : openTransition.Value);
                float activeAccent = Math.Max(hoverT, Math.Max(openT, Focused ? 1f : 0f));
                Color chevColor = highContrast
                    ? (Enabled ? SystemColors.WindowText : SystemColors.GrayText)
                    : (Enabled ? Mix(Muted, Accent, activeAccent) : StrokeStrong);
                var chevRect = new RectangleF(
                    bounds.Right - rightPad - chevSize,
                    bounds.Y + (bounds.Height - chevSize) * 0.5f,
                    chevSize,
                    chevSize);
                DrawRotatedChevron(g, chevRect, chevColor, openT);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == CbGetDroppedState)
                {
                    m.Result = IsPopupOpen ? new IntPtr(1) : IntPtr.Zero;
                    return;
                }
                if (m.Msg == CbShowDropDown)
                {
                    if (m.WParam != IntPtr.Zero) OpenPopup();
                    else ClosePopup(false);
                    m.Result = new IntPtr(1);
                    return;
                }
                if (m.Msg == WmLButtonDown || m.Msg == WmLButtonDblClk)
                {
                    if (CanFocus) Focus();
                    TogglePopupFromUserClick();
                    m.Result = IntPtr.Zero;
                    return;
                }
                if (m.Msg == WmLButtonUp)
                {
                    m.Result = IntPtr.Zero;
                    return;
                }
                if (m.Msg == WmKeyDown || m.Msg == WmSysKeyDown)
                {
                    Keys key = (Keys)(int)(m.WParam.ToInt64() & 0xFFFF);
                    bool altDown = (Control.ModifierKeys & Keys.Alt) != 0;
                    if (key == Keys.F4 || (altDown && (key == Keys.Down || key == Keys.Up)))
                    {
                        if (IsPopupOpen) ClosePopup(false);
                        else OpenPopup();
                        m.Result = IntPtr.Zero;
                        return;
                    }
                    if (!IsPopupOpen && key == Keys.Space)
                    {
                        OpenPopup();
                        m.Result = IntPtr.Zero;
                        return;
                    }
                    if (IsPopupOpen && activePopup != null && activePopup.HandleKeyDown(key))
                    {
                        m.Result = IntPtr.Zero;
                        return;
                    }
                }
                if (m.Msg == WmMouseWheel)
                {
                    int delta = (short)((long)m.WParam >> 16);
                    if (IsPopupOpen && activePopup != null && activePopup.HasOverflow && activePopup.Bounds.Contains(Control.MousePosition))
                    {
                        activePopup.ScrollByWheel(delta);
                        m.Result = IntPtr.Zero;
                        return;
                    }
                    if (IsPopupOpen) ClosePopup(false);
                    Control cur = Parent;
                    while (cur != null)
                    {
                        var vp = cur as SlimScrollViewport;
                        if (vp != null)
                        {
                            vp.ScrollByWheel(delta);
                            break;
                        }
                        cur = cur.Parent;
                    }
                    m.Result = IntPtr.Zero;
                    return;
                }
                if (m.Msg == WmEraseBkgnd)
                {
                    m.Result = (IntPtr)1;
                    return;
                }
                if ((m.Msg == WmPrint || m.Msg == WmPrintClient) && m.WParam != IntPtr.Zero && Width > 0 && Height > 0)
                {
                    using (Graphics g = Graphics.FromHdc(m.WParam))
                    {
                        PaintClosedFace(g, ClientRectangle);
                    }
                    m.Result = (IntPtr)1;
                    return;
                }
                if (m.Msg == WmPaint)
                {
                    var ps = new PaintStruct();
                    IntPtr hdc = BeginPaint(Handle, out ps);
                    try
                    {
                        if (hdc != IntPtr.Zero && Width > 0 && Height > 0)
                        {
                            using (Graphics g = Graphics.FromHdc(hdc))
                            using (BufferedGraphics buf = BufferedGraphicsManager.Current.Allocate(g, ClientRectangle))
                            {
                                PaintClosedFace(buf.Graphics, ClientRectangle);
                                buf.Render(g);
                            }
                        }
                    }
                    finally
                    {
                        EndPaint(Handle, ref ps);
                    }
                    m.Result = IntPtr.Zero;
                    return;
                }
                base.WndProc(ref m);
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct PaintStruct
            {
                public IntPtr hdc;
                public bool fErase;
                public int rcLeft;
                public int rcTop;
                public int rcRight;
                public int rcBottom;
                public bool fRestore;
                public bool fIncUpdate;
                [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
                public byte[] rgbReserved;
            }

            [DllImport("user32.dll")]
            private static extern IntPtr BeginPaint(IntPtr hWnd, out PaintStruct lpPaint);

            [DllImport("user32.dll")]
            private static extern bool EndPaint(IntPtr hWnd, ref PaintStruct lpPaint);

            private sealed class PopupMessageFilter : IMessageFilter
            {
                private const int MsgLButtonDown = 0x0201;
                private const int MsgRButtonDown = 0x0204;
                private const int MsgMButtonDown = 0x0207;
                private const int MsgNcLButtonDown = 0x00A1;
                private const int MsgNcRButtonDown = 0x00A4;
                private const int MsgMouseWheel = 0x020A;
                private const int MsgKeyDown = 0x0100;
                private const int MsgSysKeyDown = 0x0104;

                private readonly StyledChoiceBox owner;
                private readonly StyledChoicePopup popup;
                private readonly Control anchor;

                internal PopupMessageFilter(StyledChoiceBox owner, StyledChoicePopup popup, Control anchor)
                {
                    this.owner = owner;
                    this.popup = popup;
                    this.anchor = anchor;
                }

                public bool PreFilterMessage(ref Message m)
                {
                    if (owner.IsDisposed || popup.IsDisposed || !popup.Visible) return false;

                    if (m.Msg == MsgLButtonDown || m.Msg == MsgRButtonDown || m.Msg == MsgMButtonDown
                        || m.Msg == MsgNcLButtonDown || m.Msg == MsgNcRButtonDown)
                    {
                        Point pt = Control.MousePosition;
                        if (popup.Bounds.Contains(pt)) return false;

                        bool clickedAnchor = anchor != null && !anchor.IsDisposed && anchor.IsHandleCreated
                            && anchor.RectangleToScreen(anchor.ClientRectangle).Contains(pt);
                        if (clickedAnchor)
                        {
                            owner.ClosePopup(true);
                            return m.Msg == MsgLButtonDown;
                        }
                        owner.ClosePopup(false);
                        return false;
                    }

                    if (m.Msg == MsgMouseWheel)
                    {
                        Point pt = Control.MousePosition;
                        if (popup.HasOverflow && popup.Bounds.Contains(pt))
                        {
                            int delta = (short)((long)m.WParam >> 16);
                            popup.ScrollByWheel(delta);
                            return true;
                        }
                        owner.ClosePopup(false);
                        return false;
                    }

                    if (m.Msg == MsgKeyDown || m.Msg == MsgSysKeyDown)
                    {
                        Keys key = (Keys)(int)(m.WParam.ToInt64() & 0xFFFF);
                        if (popup.HandleKeyDown(key)) return true;
                    }
                    return false;
                }
            }

            internal sealed class StyledChoicePopup : Form
            {
                private const int WsExTopMost = 0x00000008;
                private const int WsExToolWindow = 0x00000080;
                private const int WsExNoActivate = 0x08000000;
                private const int CsDropShadow = 0x00020000;
                private const int WmMouseActivate = 0x0021;
                private const int MaNoActivate = 3;
                private const int DwmwaWindowCornerPreference = 33;
                private const int DwmwcpRound = 2;
                private const uint SwpNoSize = 0x0001;
                private const uint SwpNoMove = 0x0002;
                private const uint SwpNoActivate = 0x0010;
                private static readonly IntPtr HwndTopMost = new IntPtr(-1);

                private readonly StyledChoiceBox owner;
                private readonly string[] labels;
                private readonly int committedIndex;
                private readonly ChoicePopupLayout layout;
                private readonly float dpiScale;
                private readonly Font itemFont;
                private readonly Rectangle viewportRect;
                private readonly int slideDistance;

                private readonly UiTransition openTransition;
                private readonly UiTransition hoverBarY;
                private readonly UiTransition hoverBarAlpha;
                private readonly UiTransition scrollTransition;
                private readonly UiTransition thumbEmphasis;

                private bool hoverBarInitialized;
                private int hoveredIndex = -1;
                private int pressedIndex = -1;
                private float targetScrollOffset;
                private bool thumbHot;
                private bool draggingThumb;
                private float dragStartMouseY;
                private float dragStartOffset;
                private bool dwmRoundedApplied;
                private bool closing;
                private readonly bool animateEntrance;

                internal StyledChoicePopup(
                    StyledChoiceBox owner,
                    string[] labels,
                    int committedIndex,
                    ChoicePopupLayout layout,
                    float dpiScale,
                    Font itemFont)
                {
                    this.owner = owner;
                    this.labels = labels ?? new string[0];
                    this.committedIndex = committedIndex;
                    this.layout = layout;
                    this.dpiScale = Math.Max(1f, Math.Min(2.5f, dpiScale));
                    this.itemFont = itemFont ?? BodyFont;
                    slideDistance = Math.Max(4, (int)Math.Round(6f * this.dpiScale));
                    animateEntrance = UiTransition.AreAnimationsEnabled() && layout.Bounds.Left > -2000 && layout.Bounds.Top > -2000;
                    viewportRect = new Rectangle(
                        1 + layout.PadX,
                        1 + layout.PadY,
                        Math.Max(16, layout.Bounds.Width - 2 - layout.PadX * 2 - layout.ScrollbarReserve),
                        Math.Max(layout.RowHeight, layout.Bounds.Height - 2 - layout.PadY * 2));

                    AutoScaleMode = AutoScaleMode.None;
                    FormBorderStyle = FormBorderStyle.None;
                    ShowInTaskbar = false;
                    StartPosition = FormStartPosition.Manual;
                    TopMost = true;
                    BackColor = Paper;
                    DoubleBuffered = true;
                    Cursor = Cursors.Hand;
                    SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

                    float initialScroll = ComputeInitialScrollOffset();
                    targetScrollOffset = initialScroll;

                    openTransition = new UiTransition(this, animateEntrance ? 0f : 1f, OnOpenTick);
                    hoverBarY = new UiTransition(this);
                    hoverBarAlpha = new UiTransition(this);
                    scrollTransition = new UiTransition(this, initialScroll, OnScrollTick);
                    thumbEmphasis = new UiTransition(this);

                    if (animateEntrance)
                    {
                        Opacity = 0.08;
                        Bounds = new Rectangle(
                            layout.Bounds.X,
                            layout.Bounds.Y + (layout.OpensUpward ? slideDistance : -slideDistance),
                            layout.Bounds.Width,
                            layout.Bounds.Height);
                    }
                    else
                    {
                        Opacity = 1.0;
                        Bounds = layout.Bounds;
                    }
                }

                internal void StopAnimationsAndHide()
                {
                    closing = true;
                    draggingThumb = false;
                    pressedIndex = -1;
                    try { if (!IsDisposed && !Disposing && Capture) Capture = false; } catch { }
                    try { openTransition.SnapTo(1f); } catch { }
                    try { hoverBarY.SnapTo(hoverBarY.Value); } catch { }
                    try { hoverBarAlpha.SnapTo(0f); } catch { }
                    try { scrollTransition.SnapTo(scrollTransition.Value); } catch { }
                    try { thumbEmphasis.SnapTo(0f); } catch { }
                    try { if (!IsDisposed && !Disposing && Visible) Hide(); } catch { }
                }

                internal int CommittedIndex { get { return committedIndex; } }
                internal int HoveredIndex { get { return hoveredIndex; } }
                internal bool HasOverflow { get { return layout.NeedsScroll && MaxScrollOffset > 0.5f; } }
                internal ChoicePopupLayout LayoutInfo { get { return layout; } }

                private float MaxScrollOffset
                {
                    get { return Math.Max(0f, layout.ContentHeight - layout.ViewportHeight); }
                }

                internal bool ShouldDrawCheckmark(int index)
                {
                    return index >= 0 && index < labels.Length && index == committedIndex;
                }

                internal void SetHoveredIndexForTest(int index)
                {
                    UpdateHoverIndex(index, true);
                }

                internal RectangleF GetScrollbarThumbForTest()
                {
                    RectangleF track;
                    RectangleF thumb;
                    GetScrollbarGeometry(out track, out thumb);
                    return thumb;
                }

                protected override bool ShowWithoutActivation { get { return true; } }

                protected override CreateParams CreateParams
                {
                    get
                    {
                        CreateParams cp = base.CreateParams;
                        cp.ExStyle |= WsExTopMost | WsExToolWindow | WsExNoActivate;
                        cp.ClassStyle |= CsDropShadow;
                        return cp;
                    }
                }

                protected override void OnHandleCreated(EventArgs e)
                {
                    base.OnHandleCreated(e);
                    try
                    {
                        int pref = DwmwcpRound;
                        dwmRoundedApplied = DwmSetWindowAttribute(Handle, DwmwaWindowCornerPreference, ref pref, sizeof(int)) == 0;
                    }
                    catch { dwmRoundedApplied = false; }
                    if (!dwmRoundedApplied) ApplyRoundedRegion();
                }

                protected override void OnSizeChanged(EventArgs e)
                {
                    base.OnSizeChanged(e);
                    if (!closing && !dwmRoundedApplied && IsHandleCreated) ApplyRoundedRegion();
                }

                protected override void OnShown(EventArgs e)
                {
                    base.OnShown(e);
                    if (closing || IsDisposed || Disposing) return;
                    if (animateEntrance)
                    {
                        openTransition.RestartFrom(0f, 1f, 135, UiEase.EaseOutQuint);
                    }
                    else
                    {
                        Opacity = 1.0;
                        Top = layout.Bounds.Y;
                        openTransition.SnapTo(1f);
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

                internal void EnsureTopMost()
                {
                    if (closing || IsDisposed || Disposing || !IsHandleCreated) return;
                    try { SetWindowPos(Handle, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate); }
                    catch { }
                }

                private void OnOpenTick()
                {
                    if (closing || IsDisposed || Disposing || !IsHandleCreated) return;
                    float t = Math.Max(0f, Math.Min(1f, openTransition.Value));
                    Opacity = 0.08 + 0.92 * t;
                    int offsetY = (int)Math.Round((1f - t) * (layout.OpensUpward ? slideDistance : -slideDistance));
                    int nextY = layout.Bounds.Y + offsetY;
                    if (Top != nextY) Top = nextY;
                }

                private void OnScrollTick()
                {
                    if (closing || IsDisposed || Disposing || !IsHandleCreated) return;
                    if (!draggingThumb && Visible)
                    {
                        Point clientPt = PointToClient(Control.MousePosition);
                        if (viewportRect.Contains(clientPt))
                        {
                            int hit = HitTestRow(clientPt);
                            if (hit >= 0 && hit != hoveredIndex) UpdateHoverIndex(hit, true);
                        }
                    }
                    Invalidate();
                }

                private void ApplyRoundedRegion()
                {
                    if (Width <= 4 || Height <= 4) return;
                    try
                    {
                        using (GraphicsPath path = Round(new Rectangle(0, 0, Width, Height), Math.Max(6, (int)Math.Round(10f * dpiScale))))
                        {
                            Region old = Region;
                            Region = new Region(path);
                            if (old != null) old.Dispose();
                        }
                    }
                    catch { }
                }

                private float ComputeInitialScrollOffset()
                {
                    if (!HasOverflow || committedIndex < 0 || committedIndex >= labels.Length) return 0f;
                    float rowTop = GetRowTop(committedIndex);
                    float rowBottom = rowTop + layout.RowHeight;
                    if (rowBottom <= layout.ViewportHeight) return 0f;
                    float centered = rowTop - (layout.ViewportHeight - layout.RowHeight) * 0.5f;
                    return Math.Max(0f, Math.Min(MaxScrollOffset, centered));
                }

                private float GetRowTop(int index)
                {
                    return index * (layout.RowHeight + layout.RowGap);
                }

                private int HitTestRow(Point pt)
                {
                    if (!viewportRect.Contains(pt)) return -1;
                    float y = (pt.Y - viewportRect.Y) + scrollTransition.Value;
                    if (y < 0f || y >= layout.ContentHeight) return -1;
                    int stride = layout.RowHeight + layout.RowGap;
                    int idx = (int)(y / stride);
                    if (idx < 0 || idx >= labels.Length) return -1;
                    float inRow = y - idx * stride;
                    return inRow <= layout.RowHeight ? idx : -1;
                }

                private void UpdateHoverIndex(int nextIndex, bool snapIfUninitialized)
                {
                    if (nextIndex < 0 || nextIndex >= labels.Length)
                    {
                        if (hoveredIndex != -1)
                        {
                            hoveredIndex = -1;
                            hoverBarAlpha.AnimateTo(0f, 110, UiEase.EaseOutExpo);
                            Invalidate();
                        }
                        return;
                    }
                    bool changed = hoveredIndex != nextIndex;
                    hoveredIndex = nextIndex;
                    float rowTop = GetRowTop(nextIndex);
                    if (!hoverBarInitialized && snapIfUninitialized)
                    {
                        hoverBarInitialized = true;
                        hoverBarY.SnapTo(rowTop);
                    }
                    else
                    {
                        hoverBarInitialized = true;
                        hoverBarY.AnimateTo(rowTop, 115, UiEase.EaseOutQuint);
                    }
                    hoverBarAlpha.AnimateTo(1f, 90, UiEase.EaseOutExpo);
                    if (changed) Invalidate();
                }

                private void EnsureRowVisible(int index)
                {
                    if (!HasOverflow || index < 0 || index >= labels.Length) return;
                    float rowTop = GetRowTop(index);
                    float rowBottom = rowTop + layout.RowHeight;
                    float cur = targetScrollOffset;
                    if (rowTop < cur)
                        ScrollTo(rowTop, true);
                    else if (rowBottom > cur + layout.ViewportHeight)
                        ScrollTo(rowBottom - layout.ViewportHeight, true);
                }

                internal void ScrollByWheel(int wheelDelta)
                {
                    if (closing || IsDisposed || Disposing || !HasOverflow || wheelDelta == 0) return;
                    float steps = wheelDelta / 120f;
                    float stride = (layout.RowHeight + layout.RowGap) * 2.2f;
                    ScrollTo(targetScrollOffset - steps * stride, true);
                }

                private void ScrollTo(float nextOffset, bool animated)
                {
                    float clamped = Math.Max(0f, Math.Min(MaxScrollOffset, nextOffset));
                    targetScrollOffset = clamped;
                    if (animated && UiTransition.AreAnimationsEnabled())
                        scrollTransition.AnimateTo(clamped, 120, UiEase.EaseOutQuint);
                    else
                        scrollTransition.SnapTo(clamped);
                    Invalidate();
                }

                internal bool HandleKeyDown(Keys key)
                {
                    if (key == Keys.Escape || key == Keys.F4)
                    {
                        owner.ClosePopup(false);
                        return true;
                    }
                    if (key == Keys.Tab)
                    {
                        owner.ClosePopup(false);
                        return false;
                    }
                    if (key == Keys.Enter || key == Keys.Space)
                    {
                        int target = hoveredIndex >= 0 ? hoveredIndex : committedIndex;
                        if (target >= 0 && target < labels.Length)
                            owner.CommitPopupSelection(target);
                        else
                            owner.ClosePopup(false);
                        return true;
                    }
                    if (labels.Length == 0) return false;
                    int baseIdx = hoveredIndex >= 0 ? hoveredIndex : (committedIndex >= 0 ? committedIndex : 0);
                    int next = -1;
                    if (key == Keys.Down) next = Math.Min(labels.Length - 1, baseIdx + 1);
                    else if (key == Keys.Up) next = Math.Max(0, baseIdx - 1);
                    else if (key == Keys.Home) next = 0;
                    else if (key == Keys.End) next = labels.Length - 1;
                    else if (key == Keys.PageDown) next = Math.Min(labels.Length - 1, baseIdx + Math.Max(1, layout.VisibleItemCount - 1));
                    else if (key == Keys.PageUp) next = Math.Max(0, baseIdx - Math.Max(1, layout.VisibleItemCount - 1));
                    if (next < 0) return false;

                    UpdateHoverIndex(next, true);
                    EnsureRowVisible(next);
                    return true;
                }

                private void GetScrollbarGeometry(out RectangleF track, out RectangleF thumb)
                {
                    float idleW = 4f * dpiScale;
                    float hotW = 5.5f * dpiScale;
                    float emphasis = draggingThumb ? 1f : thumbEmphasis.Value;
                    float thumbW = idleW + (hotW - idleW) * emphasis;
                    float rightPad = Math.Max(3f, 4f * dpiScale);
                    float trackTop = viewportRect.Y + 2f * dpiScale;
                    float trackH = Math.Max(12f, viewportRect.Height - 4f * dpiScale);
                    float trackX = Width - 1f - rightPad - hotW;
                    track = new RectangleF(trackX, trackTop, hotW, trackH);

                    float ratio = layout.ContentHeight > 0
                        ? Math.Min(1f, (float)layout.ViewportHeight / layout.ContentHeight)
                        : 1f;
                    float thumbH = Math.Max(22f * dpiScale, trackH * ratio);
                    thumbH = Math.Min(trackH, thumbH);
                    float maxTravel = Math.Max(0f, trackH - thumbH);
                    float progress = MaxScrollOffset > 0.5f ? Math.Max(0f, Math.Min(1f, scrollTransition.Value / MaxScrollOffset)) : 0f;
                    float thumbX = Width - 1f - rightPad - thumbW;
                    thumb = new RectangleF(thumbX, trackTop + maxTravel * progress, thumbW, thumbH);
                }

                private RectangleF GetScrollbarHitZone()
                {
                    return new RectangleF(viewportRect.Right, viewportRect.Y, Math.Max(10, Width - viewportRect.Right), viewportRect.Height);
                }

                protected override void OnMouseMove(MouseEventArgs e)
                {
                    base.OnMouseMove(e);
                    if (closing || IsDisposed || Disposing) return;
                    if (draggingThumb && HasOverflow)
                    {
                        RectangleF track;
                        RectangleF thumb;
                        GetScrollbarGeometry(out track, out thumb);
                        float travel = Math.Max(1f, track.Height - thumb.Height);
                        float deltaOffset = ((e.Y - dragStartMouseY) / travel) * MaxScrollOffset;
                        ScrollTo(dragStartOffset + deltaOffset, false);
                        return;
                    }

                    bool overBar = HasOverflow && GetScrollbarHitZone().Contains(e.Location);
                    if (overBar != thumbHot)
                    {
                        thumbHot = overBar;
                        thumbEmphasis.AnimateTo(thumbHot ? 1f : 0f, 110, UiEase.EaseOutExpo);
                    }
                    if (overBar)
                    {
                        Cursor = Cursors.Default;
                        UpdateHoverIndex(-1, true);
                        return;
                    }

                    Cursor = Cursors.Hand;
                    UpdateHoverIndex(HitTestRow(e.Location), true);
                }

                protected override void OnMouseLeave(EventArgs e)
                {
                    base.OnMouseLeave(e);
                    if (closing || IsDisposed || Disposing) return;
                    if (!draggingThumb)
                    {
                        pressedIndex = -1;
                        if (thumbHot)
                        {
                            thumbHot = false;
                            thumbEmphasis.AnimateTo(0f, 120, UiEase.EaseOutExpo);
                        }
                        UpdateHoverIndex(-1, true);
                    }
                }

                protected override void OnMouseDown(MouseEventArgs e)
                {
                    base.OnMouseDown(e);
                    if (closing || IsDisposed || Disposing || e.Button != MouseButtons.Left) return;

                    if (HasOverflow && GetScrollbarHitZone().Contains(e.Location))
                    {
                        RectangleF track;
                        RectangleF thumb;
                        GetScrollbarGeometry(out track, out thumb);
                        if (e.Y >= thumb.Top - 4f && e.Y <= thumb.Bottom + 4f)
                        {
                            draggingThumb = true;
                            dragStartMouseY = e.Y;
                            dragStartOffset = scrollTransition.Value;
                            thumbEmphasis.AnimateTo(1f, 70, UiEase.EaseOutExpo);
                            Capture = true;
                            Invalidate();
                        }
                        else
                        {
                            float travel = Math.Max(1f, track.Height - thumb.Height);
                            float targetRatio = Math.Max(0f, Math.Min(1f, (e.Y - track.Top - thumb.Height * 0.5f) / travel));
                            ScrollTo(targetRatio * MaxScrollOffset, true);
                        }
                        return;
                    }

                    int hit = HitTestRow(e.Location);
                    pressedIndex = hit;
                    if (hit >= 0) UpdateHoverIndex(hit, true);
                    Invalidate();
                }

                protected override void OnMouseUp(MouseEventArgs e)
                {
                    base.OnMouseUp(e);
                    if (closing || IsDisposed || Disposing) return;
                    if (draggingThumb)
                    {
                        draggingThumb = false;
                        Capture = false;
                        thumbHot = HasOverflow && GetScrollbarHitZone().Contains(e.Location);
                        thumbEmphasis.AnimateTo(thumbHot ? 1f : 0f, 120, UiEase.EaseOutExpo);
                        Invalidate();
                        return;
                    }
                    if (e.Button != MouseButtons.Left) return;

                    int hit = HitTestRow(e.Location);
                    int prevPressed = pressedIndex;
                    pressedIndex = -1;
                    if (hit >= 0 && (prevPressed < 0 || hit == prevPressed))
                    {
                        owner.CommitPopupSelection(hit);
                    }
                    else
                    {
                        Invalidate();
                    }
                }

                protected override void OnPaint(PaintEventArgs e)
                {
                    if (closing || IsDisposed || Disposing || Width <= 2 || Height <= 2) return;
                    Graphics g = e.Graphics;
                    bool highContrast = SystemInformation.HighContrast;
                    Color cardBg = highContrast ? SystemColors.Window : Paper;
                    Color cardBorder = highContrast
                        ? SystemColors.WindowFrame
                        : (CurrentMode == UiDesignMode.CodexInset ? StrokeStrong : Stroke);

                    FillBg(g, ClientRectangle, cardBg);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                    float cornerRadius = dwmRoundedApplied ? 8f * dpiScale : 10f * dpiScale;
                    float scrollY = scrollTransition.Value;
                    float rowRadius = 6f * dpiScale;

                    GraphicsState savedClip = g.Save();
                    g.SetClip(viewportRect);

                    // 1. Committed selection subtle resting pill (strictly ONLY for committedIndex)
                    if (!highContrast && committedIndex >= 0 && committedIndex < labels.Length)
                    {
                        float selY = viewportRect.Y + GetRowTop(committedIndex) - scrollY;
                        if (selY + layout.RowHeight >= viewportRect.Top - 2 && selY <= viewportRect.Bottom + 2)
                        {
                            var selPill = new RectangleF(viewportRect.X, selY, viewportRect.Width, layout.RowHeight);
                            Color selFill = CurrentMode == UiDesignMode.CodexInset ? SurfaceSubtle : Color.FromArgb(244, 248, 255);
                            Color selStroke = CurrentMode == UiDesignMode.CodexInset ? Stroke : Color.FromArgb(215, 228, 248);
                            Surface(g, selPill, rowRadius, selFill, selStroke, 1f);
                        }
                    }

                    // 2. Smoothly gliding hover / keyboard highlight pill
                    float hoverAlpha = Math.Max(0f, Math.Min(1f, hoverBarAlpha.Value));
                    if (hoverAlpha > 0.01f && hoverBarInitialized)
                    {
                        float pillY = viewportRect.Y + hoverBarY.Value - scrollY;
                        var hoverPill = new RectangleF(viewportRect.X, pillY, viewportRect.Width, layout.RowHeight);
                        if (highContrast)
                        {
                            using (var b = new SolidBrush(SystemColors.Highlight))
                            {
                                g.FillRectangle(b, hoverPill);
                            }
                        }
                        else
                        {
                            bool isPressed = pressedIndex >= 0 && pressedIndex == hoveredIndex;
                            Color baseFill = CurrentMode == UiDesignMode.CodexInset
                                ? (isPressed ? Stroke : NavHover)
                                : (isPressed ? AccentBorder : AccentLight);
                            Color baseStroke = CurrentMode == UiDesignMode.CodexInset
                                ? StrokeStrong
                                : AccentBorder;
                            Color fillCol = Color.FromArgb(Math.Max(1, Math.Min(255, (int)Math.Round(255f * hoverAlpha))), baseFill);
                            Color strokeCol = Color.FromArgb(Math.Max(1, Math.Min(255, (int)Math.Round(185f * hoverAlpha))), baseStroke);
                            Surface(g, hoverPill, rowRadius, fillCol, strokeCol, 1f);
                        }
                    }

                    // 3. Item text and EXCLUSIVE checkmark on committedIndex
                    int leftPad = Math.Max(10, (int)Math.Round(12f * dpiScale));
                    int rightCheckZone = Math.Max(26, (int)Math.Round(30f * dpiScale));
                    float checkSize = (float)Math.Round(13f * dpiScale);
                    TextFormatFlags textFlags = TextFormatFlags.VerticalCenter | TextFormatFlags.Left
                        | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis
                        | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

                    for (int i = 0; i < labels.Length; i++)
                    {
                        float ry = viewportRect.Y + GetRowTop(i) - scrollY;
                        if (ry + layout.RowHeight < viewportRect.Top - 2) continue;
                        if (ry > viewportRect.Bottom + 2) break;

                        bool isCommitted = ShouldDrawCheckmark(i);
                        bool isHovered = i == hoveredIndex && hoverAlpha > 0.25f;
                        int rightReserve = isCommitted ? rightCheckZone : leftPad;
                        var textRect = new Rectangle(
                            viewportRect.X + leftPad,
                            (int)Math.Round(ry),
                            Math.Max(8, viewportRect.Width - leftPad - rightReserve),
                            layout.RowHeight);

                        Color fg = highContrast
                            ? (isHovered ? SystemColors.HighlightText : SystemColors.WindowText)
                            : (CurrentMode == UiDesignMode.CodexInset
                                ? (isCommitted || isHovered ? Ink : BodyInk)
                                : (isCommitted ? Accent : Ink));
                        Font drawFont = (isCommitted && !highContrast) ? LabelBoldFont : itemFont;
                        TextRenderer.DrawText(g, labels[i], drawFont, textRect, fg, textFlags);

                        if (isCommitted)
                        {
                            var checkRect = new RectangleF(
                                viewportRect.Right - 10f * dpiScale - checkSize,
                                ry + (layout.RowHeight - checkSize) * 0.5f,
                                checkSize,
                                checkSize);
                            Color checkCol = highContrast
                                ? (isHovered ? SystemColors.HighlightText : SystemColors.WindowText)
                                : Accent;
                            DrawGlyph(g, Glyph.Check, checkRect, checkCol);
                        }
                    }

                    g.Restore(savedClip);

                    // 4. Sleek floating capsule scrollbar (ONLY when items exceed visible height)
                    if (HasOverflow)
                    {
                        RectangleF track;
                        RectangleF thumb;
                        GetScrollbarGeometry(out track, out thumb);
                        Color idleThumb = highContrast ? SystemColors.ControlDark : Color.FromArgb(120, StrokeStrong);
                        Color hotThumb = highContrast ? SystemColors.ControlDarkDark : Muted;
                        Color thumbCol = draggingThumb
                            ? (highContrast ? SystemColors.WindowText : BodyInk)
                            : Mix(idleThumb, hotThumb, thumbEmphasis.Value);
                        thumb.Y = (float)Math.Round(thumb.Y);
                        Surface(g, thumb, thumb.Width * 0.5f, thumbCol, Color.Transparent);
                    }

                    // 5. Crisp 1px rounded outer card border
                    var outerBorder = new RectangleF(0.5f, 0.5f, Math.Max(2f, Width - 1f), Math.Max(2f, Height - 1f));
                    using (GraphicsPath borderPath = Round(outerBorder, Math.Max(4f, cornerRadius)))
                    using (var pen = new Pen(cardBorder, 1f))
                    {
                        g.DrawPath(pen, borderPath);
                    }
                }

                protected override void Dispose(bool disposing)
                {
                    if (disposing)
                    {
                        Region old = Region;
                        Region = null;
                        if (old != null) try { old.Dispose(); } catch { }
                    }
                    base.Dispose(disposing);
                }

                [DllImport("dwmapi.dll")]
                private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

                [DllImport("user32.dll")]
                private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
            }
        }

        internal static TextBox InputBox(string name, string text)
        {
            return new TextBox
            {
                AccessibleName = name,
                Dock = DockStyle.None,
                BorderStyle = BorderStyle.None,
                BackColor = Paper,
                ForeColor = Ink,
                Font = BodyFont,
                Text = text ?? "",
                Margin = Padding.Empty
            };
        }

        internal static Panel WrapInput(Control inner, Glyph leadingGlyph = Glyph.None)
        {
            return new InputShell(inner, leadingGlyph);
        }

        internal static void TriggerCodeShake(Control target)
        {
            var shell = target as InputShell;
            if (shell != null) shell.TriggerShake();
        }

        internal static void FlashCopiedFeedback(Button button, string copiedCaption = "已复制")
        {
            var action = button as ActionButton;
            if (action != null) action.TriggerCopiedFeedback(copiedCaption);
        }

        internal static void SetButtonInteractiveStateForTest(Button button, bool hovered, bool pressed)
        {
            var action = button as ActionButton;
            if (action != null) action.SetInteractiveStateForTest(hovered, pressed);
        }

        private sealed class InputShell : Panel
        {
            private readonly Control inner;
            private readonly Glyph leadingGlyph;
            private readonly Panel comboClip;
            private readonly UiTransition hoverTransition;
            private readonly UiTransition focusTransition;
            private readonly UiTransition shakeTransition;
            private bool focused;
            private bool hovered;
            private bool dropped;
            private bool shaking;

            internal InputShell(Control inner, Glyph leadingGlyph = Glyph.None)
            {
                this.inner = inner;
                this.leadingGlyph = leadingGlyph;
                hoverTransition = new UiTransition(this);
                focusTransition = new UiTransition(this);
                shakeTransition = new UiTransition(this, 1f, HandleShakeTick);
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                BackColor = Paper;
                DoubleBuffered = true;
                ResizeRedraw = true;
                inner.BackColor = inner.Enabled ? Paper : SurfaceSubtle;
                inner.GotFocus += delegate { focused = true; SyncVisualTransitions(); };
                inner.LostFocus += delegate { focused = false; SyncVisualTransitions(); };
                inner.MouseEnter += delegate { hovered = true; SyncVisualTransitions(); };
                inner.MouseLeave += delegate { hovered = false; SyncVisualTransitions(); };
                inner.EnabledChanged += delegate
                {
                    inner.BackColor = inner.Enabled ? Paper : SurfaceSubtle;
                    SyncVisualTransitions();
                };
                var styledChoice = inner as StyledChoiceBox;
                if (styledChoice != null)
                {
                    Cursor = Cursors.Hand;
                    styledChoice.DropDown += delegate { dropped = true; SyncVisualTransitions(); };
                    styledChoice.DropDownClosed += delegate { dropped = false; SyncVisualTransitions(); };
                    Controls.Add(inner);
                }
                else if (inner is ComboBox)
                {
                    // Clip off the native 1px flat square border of editable WinForms ComboBox so only our crisp rounded shell shows
                    comboClip = new Panel { BackColor = Paper, Margin = Padding.Empty, Padding = Padding.Empty };
                    comboClip.Controls.Add(inner);
                    Controls.Add(comboClip);
                }
                else
                {
                    Controls.Add(inner);
                }
            }

            private void SyncVisualTransitions()
            {
                bool active = inner != null && inner.Enabled;
                hoverTransition.AnimateTo(active && hovered ? 1f : 0f, 110, UiEase.EaseOutExpo);
                focusTransition.AnimateTo(active && (focused || dropped) ? 1f : 0f, 160, UiEase.EaseOutQuint);
                Invalidate();
            }

            // Adapted from https://github.com/guanmo-ai/ui-moments (MIT License) — gallery/originals/actions.html (Code Shake: horizontal damped error shake + warn tint)
            internal void TriggerShake()
            {
                if (IsDisposed || Disposing) return;
                shaking = true;
                shakeTransition.RestartFrom(0f, 1f, 360, UiEase.EaseOutCubic);
            }

            private void HandleShakeTick()
            {
                if (IsDisposed) return;
                if (!shakeTransition.IsRunning && shakeTransition.Value >= 0.999f)
                    shaking = false;
                PerformLayout();
                Invalidate();
            }

            private int ComputeShakeOffsetPx()
            {
                if (!shaking && !shakeTransition.IsRunning) return 0;
                float t = Math.Max(0f, Math.Min(1f, shakeTransition.Value));
                if (t >= 0.999f) return 0;
                float scale = GetDpiScale(this);
                double amp = Math.Sin(t * Math.PI * 5.0) * (1.0 - t) * (4.8 * scale);
                return (int)Math.Round(amp);
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                hovered = true;
                SyncVisualTransitions();
                base.OnMouseEnter(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                hovered = false;
                SyncVisualTransitions();
                base.OnMouseLeave(e);
            }

            protected override void OnClick(EventArgs e)
            {
                base.OnClick(e);
                if (inner != null && inner.CanFocus)
                {
                    inner.Focus();
                    var choice = inner as StyledChoiceBox;
                    if (choice != null && choice.Enabled)
                        choice.TogglePopupFromUserClick();
                }
            }

            protected override void OnLayout(LayoutEventArgs levent)
            {
                base.OnLayout(levent);
                if (inner == null) return;
                float scale = GetDpiScale(this);
                int padX = Math.Max(8, (int)Math.Round(10 * scale));
                int w = Math.Max(16, ClientSize.Width - padX * 2);
                var tb = inner as TextBoxBase;
                int h = tb != null ? tb.PreferredHeight : inner.Height;
                if (h <= 0) h = inner.PreferredSize.Height;
                if (h <= 0) h = Math.Max(18, (int)Math.Round(20 * scale));
                if (inner is StyledChoiceBox)
                {
                    int clipPadX = Math.Max(6, (int)Math.Round(6 * scale));
                    int choiceW = Math.Max(16, ClientSize.Width - clipPadX * 2);
                    int prefH = inner.PreferredSize.Height;
                    int choiceH = Math.Max(18, Math.Min(ClientSize.Height - 4, prefH > 0 ? prefH : h));
                    int choiceY = Math.Max(2, (ClientSize.Height - choiceH) / 2);
                    inner.Bounds = new Rectangle(clipPadX, choiceY, choiceW, choiceH);
                }
                else if (comboClip != null)
                {
                    int clipPadX = Math.Max(6, (int)Math.Round(6 * scale));
                    int clipW = Math.Max(16, ClientSize.Width - clipPadX * 2);
                    int clipH = Math.Max(18, Math.Min(ClientSize.Height - 4, h - 2));
                    int clipY = Math.Max(2, (ClientSize.Height - clipH) / 2);
                    comboClip.Bounds = new Rectangle(clipPadX, clipY, clipW, clipH);
                    inner.Bounds = new Rectangle(-1, -1, clipW + 2, clipH + 2);
                }
                else
                {
                    int leftPad = leadingGlyph != Glyph.None ? Math.Max(26, (int)Math.Round(30 * scale)) : padX;
                    int innerW = Math.Max(16, ClientSize.Width - leftPad - padX);
                    int y = Math.Max(2, (ClientSize.Height - h) / 2);
                    int shakeDx = ComputeShakeOffsetPx();
                    inner.Bounds = new Rectangle(leftPad + shakeDx, y, innerW, h);
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (leadingGlyph == Glyph.None || Width < 24 || Height < 16) return;
                float scale = Math.Max(1f, e.Graphics.DpiX / 96f);
                float dim = (float)Math.Round(13.5f * scale);
                float ix = (float)Math.Round(10f * scale);
                float iy = (Height - dim) * 0.5f;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                DrawGlyph(e.Graphics, leadingGlyph, new RectangleF(ix, iy, dim, dim), focused ? Accent : Muted);
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                Color parentBg = ResolveSurface(this, Paper);
                FillBg(e.Graphics, e.ClipRectangle, parentBg);
                if (Width <= 2 || Height <= 2) return;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float scale = e.Graphics.DpiX / 96f;
                bool disabled = inner != null && !inner.Enabled;
                float hoverT = disabled ? 0f : hoverTransition.Value;
                float focusT = disabled ? 0f : focusTransition.Value;
                float shakeGlow = (!disabled && (shaking || shakeTransition.IsRunning))
                    ? Math.Max(0f, 1f - shakeTransition.Value)
                    : 0f;
                Color fill = disabled ? SurfaceSubtle : Paper;
                Color border = disabled ? Stroke : Mix(Mix(Mix(StrokeStrong, AccentBorder, hoverT), Accent, focusT), Alert, shakeGlow);
                float borderWidth = 1f + Math.Max(0.45f * focusT, 0.7f * shakeGlow);
                if (!disabled && (focusT > 0.01f || shakeGlow > 0.01f) && !SystemInformation.HighContrast)
                {
                    Color haloBase = shakeGlow > 0.01f ? Alert : Accent;
                    float haloStrength = Math.Max(focusT, shakeGlow);
                    Color halo = Color.FromArgb((int)Math.Round(34f * haloStrength), haloBase);
                    Surface(e.Graphics, new RectangleF(1.35f, 1.35f, Width - 2.7f, Height - 2.7f),
                        Math.Max(2f, 6f * scale - 0.8f), Color.Transparent, halo, 1.6f * scale);
                }
                Surface(e.Graphics, new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), 6f * scale, fill, border, borderWidth);
            }
        }

        internal static void Cue(ComboBox field, string text)
        {
            if (field == null) return;
            Action apply = delegate { NativeSendMessage(field.Handle, 0x1703, IntPtr.Zero, text ?? ""); };
            field.HandleCreated += delegate { apply(); };
            if (field.IsHandleCreated) apply();
        }

        internal static void Cue(TextBox field, string text)
        {
            if (field == null) return;
            Action apply = delegate { NativeSendMessage(field.Handle, 0x1501, new IntPtr(1), text ?? ""); };
            field.HandleCreated += delegate { apply(); };
            if (field.IsHandleCreated) apply();
        }

        [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode)]
        private static extern IntPtr NativeSendMessage(IntPtr handle, uint message, IntPtr flag, string text);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconEx(string file, int index, IntPtr largeIcon, out IntPtr smallIcon, uint count);

        internal static Icon CreateSmallAppIcon()
        {
            IntPtr handle = IntPtr.Zero;
            try
            {
                ExtractIconEx(Application.ExecutablePath, 0, IntPtr.Zero, out handle, 1);
                if (handle != IntPtr.Zero)
                {
                    using (Icon icon = Icon.FromHandle(handle))
                        return (Icon)icon.Clone();
                }
            }
            catch { }
            finally
            {
                if (handle != IntPtr.Zero) DestroyIcon(handle);
            }
            return null;
        }

        private static Bitmap cachedBrandLogo;
        private static bool brandLogoLoaded;
        private static Bitmap cachedBrandCatCutout;
        private static bool brandCatCutoutBuilt;
        private static Bitmap cachedFrostedNoise;
        private static readonly object cutoutLock = new object();
        private static readonly Dictionary<long, Bitmap> scaledBrandCache = new Dictionary<long, Bitmap>(24);

        private static Bitmap GetScaledBrandBitmap(int kind, Bitmap src, int w, int h, bool flipX, WrapMode wrapMode)
        {
            if (src == null || w <= 0 || h <= 0 || w > 256 || h > 256) return null;
            long key = ((long)kind << 33) | ((long)(flipX ? 1 : 0) << 32) | ((long)w << 16) | (uint)h;
            lock (cutoutLock)
            {
                Bitmap cached;
                if (scaledBrandCache.TryGetValue(key, out cached)) return cached;
                if (scaledBrandCache.Count >= 24) return null;
                var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                try
                {
                    using (var bg = Graphics.FromImage(bmp))
                    {
                        bg.Clear(Color.Transparent);
                        bg.SmoothingMode = SmoothingMode.HighQuality;
                        bg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        bg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        bg.CompositingQuality = CompositingQuality.HighQuality;
                        using (var attrib = new ImageAttributes())
                        {
                            attrib.SetWrapMode(wrapMode);
                            if (flipX)
                            {
                                PointF[] pts = new[] { new PointF(w, 0f), new PointF(0f, 0f), new PointF(w, h) };
                                bg.DrawImage(src, pts, new RectangleF(0f, 0f, src.Width, src.Height), GraphicsUnit.Pixel, attrib);
                            }
                            else
                            {
                                bg.DrawImage(src, new Rectangle(0, 0, w, h), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, attrib);
                            }
                        }
                    }
                    scaledBrandCache[key] = bmp;
                    return bmp;
                }
                catch
                {
                    try { bmp.Dispose(); } catch { }
                    return null;
                }
            }
        }

        internal static Bitmap GetBrandLogoBitmap()
        {
            if (brandLogoLoaded) return cachedBrandLogo;
            lock (cutoutLock)
            {
                if (brandLogoLoaded) return cachedBrandLogo;
                brandLogoLoaded = true;
                try
                {
                    using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DualRemote.bobo-logo.png"))
                    {
                        if (stream != null)
                        {
                            using (var img = Image.FromStream(stream))
                                cachedBrandLogo = new Bitmap(img);
                            return cachedBrandLogo;
                        }
                    }
                }
                catch { }

                try
                {
                    Icon associated = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                    if (associated != null)
                    {
                        using (associated)
                            cachedBrandLogo = associated.ToBitmap();
                    }
                }
                catch { }
                return cachedBrandLogo;
            }
        }

        /// <summary>绘制 BoBo远程 专属奶牛猫徽章 Logo（优先加载内嵌高分资源，TileFlipXY 抗锯齿消除透明缩放杂边，并缓存已缩放位图）。</summary>
        internal static void DrawBrandMark(Graphics g, RectangleF area)
        {
            if (area.Width < 2f || area.Height < 2f) return;
            Bitmap logo = GetBrandLogoBitmap();
            if (logo != null)
            {
                Rectangle destRect = Rectangle.Round(area);
                if (destRect.Width <= 0 || destRect.Height <= 0) return;
                Bitmap scaled = GetScaledBrandBitmap(1, logo, destRect.Width, destRect.Height, false, WrapMode.TileFlipXY);
                if (scaled != null)
                {
                    g.DrawImageUnscaled(scaled, destRect.X, destRect.Y);
                    return;
                }
                var st = g.Save();
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                using (var attrib = new ImageAttributes())
                {
                    attrib.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(logo, destRect, 0, 0, logo.Width, logo.Height, GraphicsUnit.Pixel, attrib);
                }
                g.Restore(st);
                return;
            }

            // Fallback crisp circular monogram if compiled without embedded logo resource
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            Surface(g, area, area.Width * 0.24f, Paper, StrokeStrong, 1f);
            using (var pen = new Pen(Ink, Math.Max(1.4f, area.Width * 0.08f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                float r = area.Width * 0.24f;
                g.DrawEllipse(pen, area.X + area.Width * 0.5f - r, area.Y + area.Height * 0.5f - r, r * 2f, r * 2f);
            }
            g.Restore(state);
        }

        /// <summary>
        /// 从品牌图标自动抠出纯透明底的奶牛猫剪影（LockBits 内存级洪水填充剔除圆角白卡与灰边框，完整保留胸腹白色毛发与轮廓抗锯齿去白边）。
        /// </summary>
        internal static Bitmap GetBrandCatCutoutBitmap()
        {
            if (brandCatCutoutBuilt) return cachedBrandCatCutout;
            lock (cutoutLock)
            {
                if (brandCatCutoutBuilt) return cachedBrandCatCutout;
                brandCatCutoutBuilt = true;
                Bitmap src = GetBrandLogoBitmap();
                if (src == null) return null;
                try
                {
                    int w = src.Width;
                    int h = src.Height;
                    if (w < 8 || h < 8) return null;

                    int pixelCount = w * h;
                    byte[] srcBytes = new byte[pixelCount * 4];
                    BitmapData sData = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        int stride = sData.Stride;
                        if (stride == w * 4)
                        {
                            Marshal.Copy(sData.Scan0, srcBytes, 0, srcBytes.Length);
                        }
                        else
                        {
                            for (int y = 0; y < h; y++)
                                Marshal.Copy(IntPtr.Add(sData.Scan0, y * stride), srcBytes, y * w * 4, w * 4);
                        }
                    }
                    finally
                    {
                        src.UnlockBits(sData);
                    }

                    bool[] visited = new bool[pixelCount];
                    int[] q = new int[pixelCount];
                    int head = 0, tail = 0;
                    for (int x = 0; x < w; x++)
                    {
                        visited[x] = true; q[tail++] = x;
                        if (h > 1)
                        {
                            int bi = (h - 1) * w + x;
                            visited[bi] = true; q[tail++] = bi;
                        }
                    }
                    for (int y = 1; y < h - 1; y++)
                    {
                        int li = y * w;
                        visited[li] = true; q[tail++] = li;
                        if (w > 1)
                        {
                            int ri = li + (w - 1);
                            visited[ri] = true; q[tail++] = ri;
                        }
                    }

                    while (head < tail)
                    {
                        int idx = q[head++];
                        int cx = idx % w;
                        int cy = idx / w;
                        // Check 4 neighbors inline without array indirection
                        for (int d = 0; d < 4; d++)
                        {
                            int nx = cx + (d == 0 ? 1 : (d == 1 ? -1 : 0));
                            int ny = cy + (d == 2 ? 1 : (d == 3 ? -1 : 0));
                            if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                            int nIdx = ny * w + nx;
                            if (visited[nIdx]) continue;
                            int p = nIdx * 4;
                            int b = srcBytes[p];
                            int g = srcBytes[p + 1];
                            int r = srcBytes[p + 2];
                            int a = srcBytes[p + 3];
                            int lum = (r * 299 + g * 587 + b * 114) / 1000;
                            int maxRgb = r > g ? (r > b ? r : b) : (g > b ? g : b);
                            int minRgb = r < g ? (r < b ? r : b) : (g < b ? g : b);
                            if (a < 220 || (lum >= 165 && (maxRgb - minRgb) < 40))
                            {
                                visited[nIdx] = true;
                                q[tail++] = nIdx;
                            }
                        }
                    }

                    byte[] outBytes = new byte[pixelCount * 4];
                    int minX = w, maxX = -1, minY = h, maxY = -1;
                    for (int y = 0; y < h; y++)
                    {
                        int rowOff = y * w;
                        for (int x = 0; x < w; x++)
                        {
                            int idx = rowOff + x;
                            if (visited[idx]) continue;
                            int p = idx * 4;
                            int b = srcBytes[p];
                            int g = srcBytes[p + 1];
                            int r = srcBytes[p + 2];
                            int a = srcBytes[p + 3];
                            bool touchesExt =
                                (x + 1 < w && visited[idx + 1]) ||
                                (x > 0 && visited[idx - 1]) ||
                                (y + 1 < h && visited[idx + w]) ||
                                (y > 0 && visited[idx - w]);
                            if (touchesExt)
                            {
                                int lum = (r * 299 + g * 587 + b * 114) / 1000;
                                if (lum >= 145)
                                {
                                    a = Math.Max(0, Math.Min(255, (int)Math.Round((238 - lum) * 255.0 / 93.0)));
                                    r = Math.Max(20, (int)Math.Round(r * 0.55));
                                    g = Math.Max(20, (int)Math.Round(g * 0.55));
                                    b = Math.Max(20, (int)Math.Round(b * 0.55));
                                }
                            }
                            outBytes[p] = (byte)b;
                            outBytes[p + 1] = (byte)g;
                            outBytes[p + 2] = (byte)r;
                            outBytes[p + 3] = (byte)a;
                            if (a > 16)
                            {
                                if (x < minX) minX = x;
                                if (x > maxX) maxX = x;
                                if (y < minY) minY = y;
                                if (y > maxY) maxY = y;
                            }
                        }
                    }

                    int pad = (maxX >= minX && maxY >= minY) ? 2 : 0;
                    int cropX = pad > 0 ? minX : 0;
                    int cropY = pad > 0 ? minY : 0;
                    int copyW = pad > 0 ? (maxX - minX + 1) : w;
                    int copyH = pad > 0 ? (maxY - minY + 1) : h;
                    int cw = copyW + pad * 2;
                    int ch = copyH + pad * 2;
                    var result = new Bitmap(cw, ch, PixelFormat.Format32bppArgb);
                    try
                    {
                        BitmapData dData = result.LockBits(new Rectangle(0, 0, cw, ch), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                        try
                        {
                            int dStride = dData.Stride;
                            byte[] zeroRow = new byte[dStride];
                            for (int y = 0; y < ch; y++)
                                Marshal.Copy(zeroRow, 0, IntPtr.Add(dData.Scan0, y * dStride), dStride);
                            for (int y = 0; y < copyH; y++)
                            {
                                int srcOff = ((cropY + y) * w + cropX) * 4;
                                IntPtr dstPtr = IntPtr.Add(dData.Scan0, (y + pad) * dStride + pad * 4);
                                Marshal.Copy(outBytes, srcOff, dstPtr, copyW * 4);
                            }
                        }
                        finally
                        {
                            result.UnlockBits(dData);
                        }
                        cachedBrandCatCutout = result;
                    }
                    catch
                    {
                        try { result.Dispose(); } catch { }
                    }
                }
                catch { }
                return cachedBrandCatCutout;
            }
        }

        /// <summary>绘制抠图后的纯透明底奶牛猫（保持原比例且脚掌贴合区域底部，可选水平翻转与接触影，支持缩放位图缓存）。</summary>
        internal static void DrawBrandCatCutout(Graphics g, RectangleF area, bool flipHorizontal = false, bool drawGroundShadow = false, float opacity = 1f)
        {
            if (area.Width < 2f || area.Height < 2f || opacity <= 0.01f) return;
            Bitmap cat = GetBrandCatCutoutBitmap();
            if (cat == null)
            {
                DrawBrandMark(g, area);
                return;
            }

            float aspect = (float)cat.Width / Math.Max(1, cat.Height);
            float drawW = area.Width;
            float drawH = drawW / aspect;
            if (drawH > area.Height)
            {
                drawH = area.Height;
                drawW = drawH * aspect;
            }
            float dx = area.X + (area.Width - drawW) * 0.5f;
            float dy = area.Bottom - drawH;

            if (drawGroundShadow)
            {
                float shW = drawW * 0.68f;
                float shH = Math.Max(2f, drawH * 0.11f);
                float shX = dx + (drawW - shW) * 0.5f;
                float shY = area.Bottom - shH * 0.55f;
                int shAlpha = (int)Math.Round(24f * Math.Max(0f, Math.Min(1f, opacity)));
                if (shAlpha > 0)
                {
                    SmoothingMode prevSm = g.SmoothingMode;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.FillEllipse(GetCachedBrush(Color.FromArgb(shAlpha, Ink)), shX, shY, shW, shH);
                    g.SmoothingMode = prevSm;
                }
            }

            if (opacity >= 0.995f)
            {
                int iw = Math.Max(1, (int)Math.Round(drawW));
                int ih = Math.Max(1, (int)Math.Round(drawH));
                Bitmap scaled = GetScaledBrandBitmap(2, cat, iw, ih, flipHorizontal, WrapMode.Clamp);
                if (scaled != null)
                {
                    g.DrawImageUnscaled(scaled, (int)Math.Round(dx), (int)Math.Round(dy));
                    return;
                }
            }

            GraphicsState state = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;

                using (var attrib = new ImageAttributes())
                {
                    attrib.SetWrapMode(WrapMode.Clamp);
                    if (opacity < 0.995f)
                    {
                        var cm = new ColorMatrix
                        {
                            Matrix33 = Math.Max(0f, Math.Min(1f, opacity))
                        };
                        attrib.SetColorMatrix(cm);
                    }
                    PointF[] destPts = flipHorizontal
                        ? new[]
                        {
                            new PointF(dx + drawW, dy),
                            new PointF(dx, dy),
                            new PointF(dx + drawW, dy + drawH)
                        }
                        : new[]
                        {
                            new PointF(dx, dy),
                            new PointF(dx + drawW, dy),
                            new PointF(dx, dy + drawH)
                        };
                    g.DrawImage(cat, destPts, new RectangleF(0f, 0f, cat.Width, cat.Height), GraphicsUnit.Pixel, attrib);
                }
            }
            finally
            {
                g.Restore(state);
            }
        }

        internal static Bitmap GetFrostedNoiseBitmap()
        {
            if (cachedFrostedNoise != null) return cachedFrostedNoise;
            lock (cutoutLock)
            {
                if (cachedFrostedNoise != null) return cachedFrostedNoise;
                var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
                byte[] buf = new byte[32 * 32 * 4];
                uint seed = 0x5A17C9B3u;
                for (int i = 0; i < 32 * 32; i++)
                {
                    seed = seed * 1664525u + 1013904223u;
                    uint v = (seed >> 24) & 0xFFu;
                    bool bright = (v & 1u) == 0u;
                    byte alpha = (byte)(3 + (int)((v >> 5) & 0x05u));
                    int p = i * 4;
                    buf[p] = bright ? (byte)255 : (byte)36;
                    buf[p + 1] = bright ? (byte)255 : (byte)28;
                    buf[p + 2] = bright ? (byte)255 : (byte)24;
                    buf[p + 3] = alpha;
                }
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, 32, 32), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try { Marshal.Copy(buf, 0, bd.Scan0, buf.Length); }
                finally { bmp.UnlockBits(bd); }
                cachedFrostedNoise = bmp;
                return cachedFrostedNoise;
            }
        }

        // Adapted from https://github.com/guanmo-ai/ui-moments (MIT License) — gallery/originals/gestures.html (Breath Orb: concentric staggered rings)
        internal static void DrawBreathOrb(Graphics g, PointF center, float coreRadius, Color dotColor, float phaseSec, bool animate)
        {
            if (coreRadius <= 0.5f) return;
            if (animate && UiTransition.AreAnimationsEnabled())
            {
                const float periodSec = 4.2f;
                double w1 = 0.62 + 0.38 * (0.5 - 0.5 * Math.Cos(2.0 * Math.PI * ((phaseSec + periodSec - 0.25f) / periodSec)));
                double w2 = 0.62 + 0.38 * (0.5 - 0.5 * Math.Cos(2.0 * Math.PI * ((phaseSec + periodSec - 0.50f) / periodSec)));

                float r2 = coreRadius * (float)(1.95 * w2 + 0.55);
                int a2 = (int)Math.Round(20.0 + 18.0 * w2);
                g.FillEllipse(GetCachedBrush(Color.FromArgb(a2, dotColor)), center.X - r2, center.Y - r2, r2 * 2f, r2 * 2f);

                float r1 = coreRadius * (float)(1.48 * w1 + 0.35);
                int a1 = (int)Math.Round(42.0 + 36.0 * w1);
                g.FillEllipse(GetCachedBrush(Color.FromArgb(a1, dotColor)), center.X - r1, center.Y - r1, r1 * 2f, r1 * 2f);
            }
            else
            {
                float haloR = coreRadius * 1.65f;
                g.FillEllipse(GetCachedBrush(Color.FromArgb(44, dotColor)), center.X - haloR, center.Y - haloR, haloR * 2f, haloR * 2f);
            }

            g.FillEllipse(GetCachedBrush(dotColor), center.X - coreRadius, center.Y - coreRadius, coreRadius * 2f, coreRadius * 2f);
        }

        // Adapted from https://github.com/guanmo-ai/ui-moments (MIT License) — gallery/originals/gestures.html (Step Track: active progress rail + spring node pop)
        internal static void DrawStepTrack(Graphics g, RectangleF bounds, int totalSteps, int currentStepIndex, float stepPopT, float scale)
        {
            if (totalSteps < 2 || bounds.Width < 20f) return;
            int clamped = Math.Max(0, Math.Min(totalSteps - 1, currentStepIndex));
            float cy = bounds.Y + bounds.Height * 0.5f;
            float dotR = 3.4f * scale;
            float leftX = bounds.X + dotR + 2f * scale;
            float rightX = bounds.Right - dotR - 2f * scale;
            if (rightX <= leftX) return;

            float span = rightX - leftX;
            float fillFrac = (float)clamped / (totalSteps - 1);
            float trackH = Math.Max(1.6f, 2f * scale);

            g.FillRectangle(GetCachedBrush(Stroke), leftX, cy - trackH * 0.5f, span, trackH);
            if (fillFrac > 0f)
                g.FillRectangle(GetCachedBrush(Accent), leftX, cy - trackH * 0.5f, span * fillFrac, trackH);

            for (int i = 0; i < totalSteps; i++)
            {
                float x = leftX + span * ((float)i / (totalSteps - 1));
                bool isOn = i <= clamped;
                bool isCurrent = i == clamped;
                float r = dotR;
                if (isCurrent)
                {
                    float pop = 1f + 0.35f * (float)Math.Sin(Math.PI * Math.Max(0f, Math.Min(1f, stepPopT)));
                    r = dotR * pop;
                }
                Color fillCol = isOn ? Accent : Paper;
                Color rimCol = isOn ? Accent : StrokeStrong;
                if (isCurrent)
                {
                    float ringR = r + 2.5f * scale;
                    g.FillEllipse(GetCachedBrush(Color.FromArgb(34, Accent)), x - ringR, cy - ringR, ringR * 2f, ringR * 2f);
                }
                g.FillEllipse(GetCachedBrush(fillCol), x - r, cy - r, r * 2f, r * 2f);
                if (!isOn) g.DrawEllipse(GetCachedPen(rimCol, 1.2f * scale), x - r, cy - r, r * 2f, r * 2f);
            }
        }

        // Adapted from https://github.com/guanmo-ai/ui-moments (MIT License) — gallery/originals/actions.html (Copy Button: progressive check stroke-dashoffset draw)
        internal static void DrawAnimatedCheck(Graphics g, RectangleF bounds, Color color, float progress, float scale)
        {
            float p = Math.Max(0f, Math.Min(1f, progress));
            if (p <= 0.01f) return;
            float strokeW = Math.Max(1.8f, 1.85f * scale);
            PointF a = new PointF(bounds.X + bounds.Width * 0.18f, bounds.Y + bounds.Height * 0.54f);
            PointF b = new PointF(bounds.X + bounds.Width * 0.42f, bounds.Y + bounds.Height * 0.78f);
            PointF c = new PointF(bounds.X + bounds.Width * 0.84f, bounds.Y + bounds.Height * 0.28f);

            using (var pen = new Pen(color, strokeW) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                float split = 0.42f;
                if (p <= split)
                {
                    float s1 = p / split;
                    g.DrawLine(pen, a, new PointF(a.X + (b.X - a.X) * s1, a.Y + (b.Y - a.Y) * s1));
                }
                else
                {
                    float s2 = (p - split) / (1f - split);
                    g.DrawLine(pen, a, b);
                    g.DrawLine(pen, b, new PointF(b.X + (c.X - b.X) * s2, b.Y + (c.Y - b.Y) * s2));
                }
            }
        }

        internal static Icon CreateAppIcon()
        {
            try
            {
                Icon associated = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (associated != null) return associated;
            }
            catch { }

            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                DrawBrandMark(g, new RectangleF(1, 1, 30, 30));
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon temp = Icon.FromHandle(hIcon))
                        return (Icon)temp.Clone();
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        // Thread-local bounded GDI+ SolidBrush / Pen caches: zero locks, zero cross-thread corruption, zero handle churn on hot paint paths.
        // Invariant: callers must consume the returned object immediately without calling the same cache method again before drawing finishes.
        [ThreadStatic] private static Dictionary<int, SolidBrush> tlsSolidBrushes;
        [ThreadStatic] private static Dictionary<long, Pen> tlsSolidPens;

        private static SolidBrush GetCachedBrush(Color color)
        {
            if (tlsSolidBrushes == null) tlsSolidBrushes = new Dictionary<int, SolidBrush>(64);
            int key = color.ToArgb();
            SolidBrush brush;
            if (tlsSolidBrushes.TryGetValue(key, out brush)) return brush;
            if (tlsSolidBrushes.Count >= 192)
            {
                foreach (var kv in tlsSolidBrushes) { try { kv.Value.Dispose(); } catch { } }
                tlsSolidBrushes.Clear();
            }
            brush = new SolidBrush(color);
            tlsSolidBrushes[key] = brush;
            return brush;
        }

        private static Pen GetCachedPen(Color color, float width)
        {
            if (tlsSolidPens == null) tlsSolidPens = new Dictionary<long, Pen>(64);
            int wq = Math.Max(1, (int)Math.Round(width * 20f));
            long key = ((long)wq << 32) | (uint)color.ToArgb();
            Pen pen;
            if (tlsSolidPens.TryGetValue(key, out pen)) return pen;
            if (tlsSolidPens.Count >= 192)
            {
                foreach (var kv in tlsSolidPens) { try { kv.Value.Dispose(); } catch { } }
                tlsSolidPens.Clear();
            }
            pen = new Pen(color, wq / 20f);
            tlsSolidPens[key] = pen;
            return pen;
        }

        private static GraphicsPath RoundCorners(RectangleF bounds, float radius, bool topLeft, bool topRight, bool bottomRight, bool bottomLeft)
        {
            var path = new GraphicsPath();
            if (bounds.Width <= 0f || bounds.Height <= 0f) return path;
            radius = Math.Min(radius, Math.Min(bounds.Width, bounds.Height) * 0.5f);
            if (radius < 0.8f || (!topLeft && !topRight && !bottomRight && !bottomLeft))
            {
                path.AddRectangle(bounds);
                return path;
            }
            float d = 2f * radius;
            if (topLeft) path.AddArc(bounds.X, bounds.Y, d, d, 180f, 90f);
            else path.AddLine(bounds.X, bounds.Y, bounds.X, bounds.Y);
            if (topRight) path.AddArc(bounds.Right - d, bounds.Y, d, d, 270f, 90f);
            else path.AddLine(topLeft ? bounds.X + radius : bounds.X, bounds.Y, bounds.Right, bounds.Y);
            if (bottomRight) path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0f, 90f);
            else path.AddLine(bounds.Right, topRight ? bounds.Y + radius : bounds.Y, bounds.Right, bounds.Bottom);
            if (bottomLeft) path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90f, 90f);
            else path.AddLine(bottomRight ? bounds.Right - radius : bounds.Right, bounds.Bottom, bounds.X, bounds.Bottom);
            path.CloseFigure();
            return path;
        }

        internal static GraphicsPath Round(RectangleF bounds, float radius)
        {
            return RoundCorners(bounds, radius, true, true, true, true);
        }

        /// <summary>无抗锯齿实心填充背景（杜绝 GDI+ AntiAlias FillRectangle 在双缓冲上产生顶部/左侧黑边）。</summary>
        internal static void FillBg(Graphics g, Rectangle rect, Color color)
        {
            if (rect.Width <= 0 || rect.Height <= 0) return;
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.Default;
            g.FillRectangle(GetCachedBrush(color), rect);
        }

        internal static GraphicsPath RoundTop(RectangleF bounds, float radius)
        {
            return RoundCorners(bounds, radius, true, true, false, false);
        }

        internal static GraphicsPath RoundTopLeft(RectangleF bounds, float radius)
        {
            return RoundCorners(bounds, radius, true, false, false, false);
        }

        internal static void Surface(Graphics graphics, RectangleF bounds, float radius, Color background, Color border, float borderWidth = 1f)
        {
            if (bounds.Width < 1 || bounds.Height < 1) return;
            using (var path = Round(bounds, radius))
            {
                if (background.A > 0)
                    graphics.FillPath(GetCachedBrush(background), path);
                if (border.A > 0)
                    graphics.DrawPath(GetCachedPen(border, borderWidth), path);
            }
        }

        private static void DrawStatusPill(
            Graphics g, RectangleF box, float radius, string caption, Font font,
            Color fill, Color border, Color dotCol, Color fg,
            bool hasDot, bool drawSuccessHalo, float scale, bool ellipsis,
            float leftPadDp, float dotDp, float textGapDp)
        {
            if (box.Width < 4f || box.Height < 4f) return;
            Surface(g, box, radius, fill, border, 1f);
            TextFormatFlags baseFlags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
                | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding
                | (ellipsis ? TextFormatFlags.EndEllipsis : TextFormatFlags.Default);
            if (!hasDot)
            {
                TextRenderer.DrawText(g, caption, font, Rectangle.Round(box), fg, fill,
                    TextFormatFlags.HorizontalCenter | baseFlags);
                return;
            }
            float dot = dotDp * scale;
            float dx = box.X + (float)Math.Round(leftPadDp * scale);
            float dy = box.Y + (box.Height - dot) * 0.5f;
            if (drawSuccessHalo)
            {
                float halo = (dotDp + 3.4f) * scale;
                g.FillEllipse(GetCachedBrush(Color.FromArgb(45, dotCol)),
                    dx - (halo - dot) * 0.5f, box.Y + (box.Height - halo) * 0.5f, halo, halo);
            }
            g.FillEllipse(GetCachedBrush(dotCol), dx, dy, dot, dot);
            int textX = (int)Math.Round(dx + dot + textGapDp * scale);
            int textW = Math.Max(8, (int)Math.Round(box.Right) - textX - (int)Math.Round(4.5f * scale));
            var textRect = new Rectangle(textX, (int)Math.Round(box.Y), textW, (int)Math.Round(box.Height));
            TextRenderer.DrawText(g, caption, font, textRect, fg, fill, TextFormatFlags.Left | baseFlags);
        }

        private static void HookRecursiveHover(Control owner, Control root, Action<bool> setHovered)
        {
            if (owner == null || root == null || setHovered == null) return;
            root.MouseEnter += delegate { setHovered(true); };
            root.MouseLeave += delegate
            {
                if (!owner.IsHandleCreated || owner.IsDisposed) return;
                Point clientPt = owner.PointToClient(Cursor.Position);
                if (!owner.ClientRectangle.Contains(clientPt)) setHovered(false);
            };
            root.ControlAdded += delegate(object sender, ControlEventArgs e)
            {
                if (e != null && e.Control != null)
                    HookRecursiveHover(owner, e.Control, setHovered);
            };
            foreach (Control child in root.Controls)
                HookRecursiveHover(owner, child, setHovered);
        }

        /// <summary>
        /// Liquid Glass optical lens overlay harmonized with Warm Archival Paper (#F3EFE6 / #E8E2D4 / #1A1A1A).
        /// Draws a top caustic meniscus sheen, optional frosted quartz grain, and dual-angle Fresnel rim refraction
        /// without breaking high-contrast accessibility or creating harsh dark edges.
        /// </summary>
        internal static void DrawLiquidGlassOptics(Graphics g, RectangleF bounds, float radius, bool darkInkBody, float intensity, bool frostedGrain = false)
        {
            if (SystemInformation.HighContrast || bounds.Width < 6f || bounds.Height < 6f) return;
            float clamped = Math.Max(0f, Math.Min(1f, intensity));
            if (clamped <= 0.02f) return;
            float r = Math.Max(1.5f, Math.Min(radius, Math.Min(bounds.Width, bounds.Height) * 0.5f));

            using (var clipPath = Round(bounds, r))
            {
                GraphicsState st = g.Save();
                try
                {
                    g.SetClip(clipPath, CombineMode.Intersect);
                    if (frostedGrain)
                    {
                        Bitmap noise = GetFrostedNoiseBitmap();
                        if (noise != null)
                        {
                            using (var tb = new TextureBrush(noise, WrapMode.Tile))
                                g.FillRectangle(tb, bounds);
                        }
                    }

                    if (darkInkBody)
                    {
                        // Restrained obsidian satin falloff: preserves deep #1A1A1A tone with zero Vista gray wash
                        float sheenH = Math.Max(2f, bounds.Height * 0.56f);
                        var sheenRect = new RectangleF(bounds.X, bounds.Y, bounds.Width, sheenH);
                        int sheenAlpha = (int)Math.Round(16f * clamped);
                        if (sheenAlpha > 1)
                        {
                            using (var sheenGrad = new LinearGradientBrush(
                                sheenRect,
                                Color.FromArgb(sheenAlpha, 255, 253, 248),
                                Color.FromArgb(0, 255, 253, 248),
                                LinearGradientMode.Vertical))
                            {
                                g.FillRectangle(sheenGrad, sheenRect);
                            }
                        }
                    }
                    else
                    {
                        // Feather-soft warm quartz top meniscus
                        float sheenH = Math.Max(2f, bounds.Height * 0.42f);
                        var sheenRect = new RectangleF(bounds.X, bounds.Y, bounds.Width, sheenH);
                        int sheenAlpha = (int)Math.Round(52f * clamped);
                        if (sheenAlpha > 2)
                        {
                            using (var sheenGrad = new LinearGradientBrush(
                                sheenRect,
                                Color.FromArgb(sheenAlpha, 255, 254, 250),
                                Color.FromArgb(0, 255, 254, 250),
                                LinearGradientMode.Vertical))
                            {
                                g.FillRectangle(sheenGrad, sheenRect);
                            }
                        }

                        // Subtle bottom warm-stone counter-refraction lift
                        float liftH = Math.Max(2f, bounds.Height * 0.20f);
                        var liftRect = new RectangleF(bounds.X, bounds.Bottom - liftH, bounds.Width, liftH);
                        int liftAlpha = (int)Math.Round(18f * clamped);
                        if (liftAlpha > 2)
                        {
                            using (var liftGrad = new LinearGradientBrush(
                                liftRect,
                                Color.FromArgb(0, 255, 253, 248),
                                Color.FromArgb(liftAlpha, 255, 252, 244),
                                LinearGradientMode.Vertical))
                            {
                                g.FillRectangle(liftGrad, liftRect);
                            }
                        }
                    }
                }
                finally
                {
                    g.Restore(st);
                }

                // Hairline Fresnel specular inner rim (razor-fine on dark obsidian, luminous warm ivory on light quartz)
                float rimInset = darkInkBody ? -0.5f : -0.55f;
                RectangleF rimRect = RectangleF.Inflate(bounds, rimInset, rimInset);
                if (rimRect.Width > 3f && rimRect.Height > 3f)
                {
                    using (var rimPath = Round(rimRect, Math.Max(1.2f, r + rimInset)))
                    using (var rimBrush = new LinearGradientBrush(rimRect, Color.White, Color.White, 132f))
                    {
                        var cb = new ColorBlend(3);
                        cb.Positions = darkInkBody ? new[] { 0f, 0.38f, 1f } : new[] { 0f, 0.45f, 1f };
                        cb.Colors = darkInkBody
                            ? new[]
                            {
                                Color.FromArgb((int)Math.Round(44f * clamped), 255, 252, 246),
                                Color.FromArgb(0, 255, 252, 246),
                                Color.FromArgb((int)Math.Round(14f * clamped), 216, 208, 194)
                            }
                            : new[]
                            {
                                Color.FromArgb((int)Math.Round(156f * clamped), 255, 254, 250),
                                Color.FromArgb((int)Math.Round(10f * clamped), 255, 254, 250),
                                Color.FromArgb((int)Math.Round(52f * clamped), 192, 183, 165)
                            };
                        rimBrush.InterpolationColors = cb;
                        using (var rimPen = new Pen(rimBrush, darkInkBody ? 0.85f : 0.95f))
                            g.DrawPath(rimPen, rimPath);
                    }
                }
            }
        }

        /// <summary>Draws a translucent frosted Liquid Glass capsule/panel suitable for floating over live video.</summary>
        internal static void DrawLiquidGlassCapsule(Graphics g, RectangleF rect, float radius, float scale, bool warmAlertTint = false, float hoverGlow = 0f)
        {
            if (rect.Width < 8f || rect.Height < 8f) return;
            float r = Math.Max(4f, Math.Min(radius, Math.Min(rect.Width, rect.Height) * 0.5f));

            // Multi-layer airy ambient drop shadow (zero harsh dark box)
            for (int layer = 3; layer >= 1; layer--)
            {
                float spread = layer * 2.1f * scale;
                float yOff = layer * 1.45f * scale;
                int a = layer == 1 ? 26 : (layer == 2 ? 14 : 7);
                var sr = new RectangleF(rect.X - spread * 0.42f, rect.Y + yOff, rect.Width + spread * 0.84f, rect.Height + spread * 0.35f);
                using (var sp = Round(sr, Math.Min(sr.Height * 0.5f, r + spread * 0.32f)))
                using (var sb = new SolidBrush(Color.FromArgb(a, 24, 22, 18)))
                    g.FillPath(sb, sp);
            }

            // Translucent warm quartz body so remote video gently breathes through while keeping text razor-legible
            int topAlpha = Math.Min(232, (int)Math.Round(206f + 16f * hoverGlow));
            int botAlpha = Math.Min(222, (int)Math.Round(192f + 16f * hoverGlow));
            Color topGlass = warmAlertTint
                ? Color.FromArgb(topAlpha, 252, 247, 236)
                : Color.FromArgb(topAlpha, 250, 247, 240);
            Color botGlass = warmAlertTint
                ? Color.FromArgb(botAlpha, 238, 229, 210)
                : Color.FromArgb(botAlpha, 234, 228, 214);

            using (var path = Round(rect, r))
            {
                using (var bodyGrad = new LinearGradientBrush(rect, topGlass, botGlass, LinearGradientMode.Vertical))
                    g.FillPath(bodyGrad, path);

                DrawLiquidGlassOptics(g, rect, r, false, 0.82f + 0.18f * hoverGlow, true);

                // Crisp translucent outer crystal edge
                using (var outerGrad = new LinearGradientBrush(
                    rect,
                    Color.FromArgb(228, 255, 254, 250),
                    Color.FromArgb(168, 176, 167, 150),
                    LinearGradientMode.Vertical))
                using (var outerPen = new Pen(outerGrad, 1.05f))
                    g.DrawPath(outerPen, path);
            }
        }

        internal static void DrawRotatedChevron(Graphics graphics, RectangleF bounds, Color color, float openProgress)
        {
            if (openProgress <= 0.001f)
            {
                DrawGlyph(graphics, Glyph.ChevronDown, bounds, color);
                return;
            }
            if (openProgress >= 0.999f)
            {
                DrawGlyph(graphics, Glyph.ChevronUp, bounds, color);
                return;
            }
            GraphicsState state = graphics.Save();
            try
            {
                float cx = bounds.X + bounds.Width * 0.5f;
                float cy = bounds.Y + bounds.Height * 0.5f;
                graphics.TranslateTransform(cx, cy);
                graphics.RotateTransform(-180f * openProgress);
                DrawGlyph(graphics, Glyph.ChevronDown,
                    new RectangleF(-bounds.Width * 0.5f, -bounds.Height * 0.5f, bounds.Width, bounds.Height), color);
            }
            finally
            {
                graphics.Restore(state);
            }
        }

        internal static void DrawClickRipple(Graphics graphics, RectangleF bounds, float radius,
            PointF origin, float progress, Color rippleColor, int maxAlpha)
        {
            if (progress <= 0f || progress >= 1f || bounds.Width < 2f || bounds.Height < 2f || maxAlpha <= 0) return;
            float fade = (1f - progress);
            int alpha = (int)Math.Round(maxAlpha * fade * fade);
            if (alpha <= 0) return;

            float ox = Math.Max(bounds.Left, Math.Min(bounds.Right, origin.X));
            float oy = Math.Max(bounds.Top, Math.Min(bounds.Bottom, origin.Y));
            float dx = Math.Max(ox - bounds.Left, bounds.Right - ox);
            float dy = Math.Max(oy - bounds.Top, bounds.Bottom - oy);
            float maxDist = (float)Math.Sqrt(dx * dx + dy * dy);
            float r = Math.Max(4f, maxDist * (0.22f + 0.88f * progress));

            GraphicsState state = graphics.Save();
            try
            {
                using (var clipPath = Round(bounds, radius))
                using (var brush = new SolidBrush(Color.FromArgb(alpha, rippleColor)))
                {
                    graphics.SetClip(clipPath, CombineMode.Intersect);
                    graphics.FillEllipse(brush, ox - r, oy - r, r * 2f, r * 2f);
                }
            }
            finally
            {
                graphics.Restore(state);
            }
        }

        internal static Color Mix(Color from, Color to, float amount)
        {
            if (amount <= 0f) return from;
            if (amount >= 1f) return to;
            return Color.FromArgb(
                (int)Math.Round(from.A + (to.A - from.A) * amount),
                (int)Math.Round(from.R + (to.R - from.R) * amount),
                (int)Math.Round(from.G + (to.G - from.G) * amount),
                (int)Math.Round(from.B + (to.B - from.B) * amount));
        }

        private static void FocusOutline(Graphics graphics, RectangleF bounds, float radius, Color color, float width)
        {
            using (var path = Round(bounds, radius))
            using (var pen = new Pen(color, width))
                graphics.DrawPath(pen, path);
        }

        internal static Color ResolveSurface(Control control, Color fallback)
        {
            for (Control current = control.Parent; current != null; current = current.Parent)
            {
                var row = current as SettingRow;
                if (row != null) return row.ActiveSurfaceColor();
                var card = current as Card;
                if (card != null) return card.ActiveSurfaceColor();
                if (current is WorkspaceFrame) return Workspace;
                if (current.BackColor.A == 255) return current.BackColor;
            }
            return fallback;
        }

        private static int activeScrollingViewportCount;

        internal static bool AnyViewportScrolling
        {
            get { return activeScrollingViewportCount > 0; }
        }

        private static bool IsInsideScrollingViewport(Control control)
        {
            for (Control cur = control != null ? control.Parent : null; cur != null; cur = cur.Parent)
            {
                var vp = cur as SlimScrollViewport;
                if (vp != null) return vp.IsScrolling;
            }
            return false;
        }

        /// <summary>
        /// Returns true if an animated widget inside a SlimScrollViewport should skip background paint ticks
        /// (either while the viewport is actively scrolling or while the widget is scrolled off-screen).
        /// </summary>
        internal static bool IsControlHiddenByScroll(Control control)
        {
            if (control == null || control.IsDisposed) return true;
            for (Control cur = control.Parent; cur != null; cur = cur.Parent)
            {
                var vp = cur as SlimScrollViewport;
                if (vp != null)
                {
                    if (vp.IsScrolling) return true;
                    if (!vp.Visible || !vp.IsHandleCreated || !control.IsHandleCreated) return false;
                    try
                    {
                        Rectangle vpRect = vp.ClientRectangle;
                        Rectangle ctrlInVp = vp.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
                        vpRect.Inflate(16, 16);
                        return !vpRect.IntersectsWith(ctrlInVp);
                    }
                    catch { return false; }
                }
            }
            return false;
        }

        [DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
        private const uint RdwInvalidate = 0x0001;
        private const uint RdwAllChildren = 0x0080;
        private const uint RdwUpdateNow = 0x0100;
        private const uint ScrollSwpFlags = 0x0001u | 0x0004u | 0x0010u | 0x0200u; // SWP_NOSIZE|SWP_NOZORDER|SWP_NOACTIVATE|SWP_NOOWNERZORDER

        /// <summary>纯白圆角工作区容器（支持 Codex 极简四面圆角内嵌画布 与 经典模式左上切角工作区）。</summary>
        internal sealed class WorkspaceFrame : Panel
        {
            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.Style |= 0x02000000; // WS_CLIPCHILDREN
                    return cp;
                }
            }

            internal WorkspaceFrame()
            {
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                BackColor = Workspace;
                DoubleBuffered = true;
                ResizeRedraw = true;
                SyncModeMetrics();
            }

            internal void SyncModeMetrics()
            {
                if (CurrentMode == UiDesignMode.CodexInset)
                {
                    float scale = GetDpiScale(this);
                    int outer = Math.Max(6, (int)Math.Round(10f * scale));
                    int inner = Math.Max(2, (int)Math.Round(3f * scale));
                    Padding = new Padding(outer + inner, inner + 1, outer + inner, outer + inner);
                }
                else
                {
                    Padding = new Padding(0, 1, 0, 0);
                }
                BackColor = Workspace;
                PerformLayout();
                Invalidate();
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                FillBg(g, e.ClipRectangle, ChromeBg);
                if (Width < 4 || Height < 4) return;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float scale = g.DpiX / 96f;
                float radius = 12f * scale;
                if (CurrentMode == UiDesignMode.CodexInset)
                {
                    float outer = (float)Math.Round(10f * scale);
                    var rect = new RectangleF(outer, 0.5f, Math.Max(8f, Width - outer * 2f - 1f), Math.Max(8f, Height - outer - 1f));
                    using (var path = Round(rect, radius))
                    {
                        using (var fill = new SolidBrush(Workspace)) g.FillPath(fill, path);
                        using (var pen = new Pen(Stroke, 1f)) g.DrawPath(pen, path);
                    }
                    return;
                }
                using (var fill = new SolidBrush(Workspace))
                    g.FillRectangle(fill, 0, 1, Width, Math.Max(1, Height - 1));
                using (var pen = new Pen(Stroke, 1f))
                    g.DrawLine(pen, 0, 0, Width, 0);
            }
        }

        private sealed class ActionButton : Button
        {
            private ButtonStyle style;
            internal ButtonStyle Style { get { return style; } set { style = value; } }
            private readonly UiTransition hoverTransition;
            private readonly UiTransition pressTransition;
            private readonly UiTransition activeTransition;
            private readonly UiTransition rippleTransition;
            private readonly UiTransition copiedTransition;
            private Timer copiedRevertTimer;
            private string copiedSavedText;
            private Glyph copiedSavedIcon;
            private bool copiedFlashActive;
            private bool hovered;
            private bool pressed;
            private bool keyboardFocus;
            private bool active;
            private PointF rippleOrigin;
            private bool rippleVisible;
            internal Glyph Icon;
            internal bool Active { get { return active; } set { SetActive(value); } }
            internal Color CustomGlyphColor = Color.Empty;
            internal bool GlyphTracksAccent;
            internal bool GlyphTracksBodyInk;
            internal bool GlyphTracksMuted;
            internal int NavIndent = 0;
            internal bool ShowIndicatorDot;
            internal Color IndicatorDotColor = SuccessDot;
            internal bool IndicatorDotTracksAccent;
            internal bool LeadingDotVisible;
            internal Color LeadingDotColor = SuccessDot;
            internal Color FilledTileColor = Color.Empty;
            internal bool TileTracksAccent;
            internal bool AnimateGroupChevron;

            internal ActionButton(ButtonStyle style, Glyph icon)
            {
                this.style = style;
                hoverTransition = new UiTransition(this);
                pressTransition = new UiTransition(this);
                activeTransition = new UiTransition(this);
                rippleTransition = new UiTransition(this);
                copiedTransition = new UiTransition(this);
                Icon = icon;
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                UseVisualStyleBackColor = false;
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                    | ControlStyles.SupportsTransparentBackColor, true);
                BackColor = Color.Transparent;
                Cursor = Cursors.Hand;
            }

            internal void SetActive(bool next, bool instant = false)
            {
                if (active == next) return;
                active = next;
                if (activeTransition != null)
                {
                    if (instant || !Visible || !IsHandleCreated)
                        activeTransition.SnapTo(next ? 1f : 0f);
                    else
                        activeTransition.AnimateTo(next ? 1f : 0f, 195, UiEase.EaseOutQuint);
                }
                Invalidate();
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                hovered = true;
                UpdateHover();
                base.OnMouseEnter(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                hovered = false;
                if (pressed)
                {
                    pressed = false;
                    UpdatePress(false);
                }
                UpdateHover();
                base.OnMouseLeave(e);
            }

            // Adapted from https://github.com/guanmo-ai/ui-moments (MIT License) — gallery/originals/actions.html (Copy Button: morph to progressive checkmark)
            internal void TriggerCopiedFeedback(string copiedCaption)
            {
                if (IsDisposed || Disposing) return;
                if (!copiedFlashActive)
                {
                    copiedSavedText = Text;
                    copiedSavedIcon = Icon;
                    copiedFlashActive = true;
                }
                if (Icon == Glyph.None) Icon = Glyph.Check;
                if (!string.IsNullOrEmpty(copiedCaption))
                    Text = copiedCaption;
                copiedTransition.RestartFrom(0f, 1f, 340, UiEase.UiMomentsSpring);
                if (copiedRevertTimer == null)
                {
                    copiedRevertTimer = new Timer { Interval = 1500 };
                    copiedRevertTimer.Tick += delegate { ClearCopiedFeedback(); };
                }
                copiedRevertTimer.Stop();
                if (Visible && IsHandleCreated) copiedRevertTimer.Start();
                Invalidate();
            }

            internal void SetInteractiveStateForTest(bool isHovered, bool isPressed)
            {
                hovered = isHovered;
                pressed = isPressed;
                if (hoverTransition != null) hoverTransition.SnapTo(isHovered ? 1f : 0f);
                if (pressTransition != null) pressTransition.SnapTo(isPressed ? 1f : 0f);
                Invalidate();
            }

            private void ClearCopiedFeedback()
            {
                if (copiedRevertTimer != null) copiedRevertTimer.Stop();
                if (!copiedFlashActive) return;
                copiedFlashActive = false;
                Text = copiedSavedText ?? "";
                Icon = copiedSavedIcon;
                copiedTransition.SnapTo(0f);
                Invalidate();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && copiedRevertTimer != null)
                {
                    try { copiedRevertTimer.Stop(); copiedRevertTimer.Dispose(); } catch { }
                    copiedRevertTimer = null;
                }
                base.Dispose(disposing);
            }

            protected override void OnVisibleChanged(EventArgs e)
            {
                base.OnVisibleChanged(e);
                if (Visible) return;
                ClearCopiedFeedback();
                hovered = false;
                pressed = false;
                rippleVisible = false;
                if (pressTransition != null) pressTransition.SnapTo(0f);
                if (rippleTransition != null) rippleTransition.SnapTo(1f);
                UpdateHover();
            }

            protected override void OnEnabledChanged(EventArgs e)
            {
                base.OnEnabledChanged(e);
                if (!Enabled)
                {
                    hovered = false;
                    pressed = false;
                    rippleVisible = false;
                    UpdatePress(false);
                }
                UpdateHover();
            }

            private void UpdateHover()
            {
                if (hoverTransition != null)
                    hoverTransition.AnimateTo(Enabled && hovered ? 1f : 0f,
                        style == ButtonStyle.Close ? 95 : 120, UiEase.EaseOutExpo);
                Invalidate();
            }

            private void UpdatePress(bool down)
            {
                if (pressTransition != null)
                    pressTransition.AnimateTo(Enabled && down ? 1f : 0f,
                        down ? 55 : 185, UiEase.EaseOutQuint);
                Invalidate();
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                keyboardFocus = false;
                if (e.Button == MouseButtons.Left && Enabled)
                {
                    pressed = true;
                    UpdatePress(true);
                    if (style != ButtonStyle.Caption && style != ButtonStyle.Close
                        && style != ButtonStyle.Link && style != ButtonStyle.UnderlineTab)
                    {
                        rippleOrigin = e.Location;
                        rippleVisible = true;
                        if (rippleTransition != null)
                            rippleTransition.RestartFrom(0f, 1f, 280, UiEase.EaseOutExpo);
                    }
                }
                Invalidate();
                base.OnMouseDown(e);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                if (pressed)
                {
                    pressed = false;
                    UpdatePress(false);
                }
                base.OnMouseUp(e);
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                base.OnMouseCaptureChanged(e);
                if (!pressed || Capture) return;
                pressed = false;
                UpdatePress(false);
            }

            protected override void OnEnter(EventArgs e)
            {
                keyboardFocus = Control.MouseButtons == MouseButtons.None;
                base.OnEnter(e);
                Invalidate();
            }
            protected override void OnKeyDown(KeyEventArgs e)
            {
                keyboardFocus = true;
                base.OnKeyDown(e);
                Invalidate();
            }
            protected override void OnLostFocus(EventArgs e)
            {
                keyboardFocus = false;
                base.OnLostFocus(e);
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (Width < 3 || Height < 3) return;
                Graphics g = e.Graphics;
                GraphicsState state = g.Save();
                try
                {
                    Color defaultParent = (style == ButtonStyle.Navigation || style == ButtonStyle.NavSection
                        || style == ButtonStyle.Caption || style == ButtonStyle.Close || style == ButtonStyle.IconGhost
                        || style == ButtonStyle.DangerPill)
                        ? ChromeBg : Paper;
                    Color surface = ResolveSurface(this, defaultParent);
                    g.Clear(surface);

                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                    Color background = Color.Transparent;
                    Color stroke = Color.Transparent;
                    Color text = Ink;
                    Color glyphColor = Color.Empty;
                    float hover = !Enabled ? 0f : hoverTransition.Value;
                    float press = !Enabled ? 0f : pressTransition.Value;
                    float activeT = activeTransition.Value;
                    float rippleT = rippleTransition.Value;
                    if (rippleVisible && !rippleTransition.IsRunning && rippleT >= 1f)
                        rippleVisible = false;
                    float glowT = Math.Max(hover, press);
                    float scale = GetDpiScale(this);

                    if (style == ButtonStyle.Primary)
                    {
                        background = !Enabled ? DisabledBg : Mix(Mix(Accent, AccentHover, hover), AccentPressed, press);
                        text = !Enabled ? DisabledText : Paper;
                    }
                    else if (style == ButtonStyle.Secondary)
                    {
                        background = !Enabled ? SurfaceSubtle : Mix(Mix(Paper, SurfaceSubtle, hover), NavHover, press);
                        stroke = Mix(Mix(StrokeStrong, AccentBorder, hover), Accent, press * 0.55f);
                        text = Enabled ? Ink : Muted;
                    }
                    else if (style == ButtonStyle.AccentSoft)
                    {
                        if (CurrentMode == UiDesignMode.CodexInset)
                        {
                            float t = !Enabled ? 0f : Math.Max(hover, Math.Max(activeT, press));
                            background = !Enabled ? SurfaceSubtle : Mix(Paper, Accent, t);
                            stroke = !Enabled ? Stroke : Mix(Mix(StrokeStrong, Accent, 0.14f), Accent, t);
                            text = !Enabled ? Muted : (t >= 0.45f ? Paper : Ink);
                        }
                        else
                        {
                            float strength = Math.Max(activeT, press);
                            background = Mix(Mix(AccentLight, NavHover, hover), NavActive, strength);
                            stroke = Mix(AccentBorder, Accent, Math.Max(activeT, press * 0.7f));
                            text = Accent;
                        }
                    }
                    else if (style == ButtonStyle.WarningSoft || style == ButtonStyle.DangerSoft)
                    {
                        bool warning = style == ButtonStyle.WarningSoft;
                        text = warning ? Warning : Alert;
                        Color softBase = warning ? WarningLight : AlertLight;
                        background = Mix(softBase, warning ? Color.FromArgb(245, 229, 198) : Color.FromArgb(245, 217, 222), press * 0.7f);
                        stroke = Mix(warning ? WarningBorder : AlertBorder, text, glowT * 0.72f);
                    }
                    else if (style == ButtonStyle.Chip)
                    {
                        if (CurrentMode == UiDesignMode.CodexInset)
                        {
                            background = Mix(Mix(Mix(Paper, SurfaceSubtle, hover), Accent, activeT), AccentHover, press * 0.45f);
                            stroke = Mix(Mix(Stroke, StrokeStrong, hover), Accent, Math.Max(activeT, press * 0.6f));
                            text = Mix(BodyInk, Paper, activeT);
                        }
                        else
                        {
                            background = Mix(Mix(Mix(Paper, SurfaceSubtle, hover), AccentLight, activeT), NavActive, press * 0.45f);
                            stroke = Mix(Mix(StrokeStrong, AccentBorder, hover), Accent, Math.Max(activeT, press * 0.6f));
                            text = Mix(Ink, Accent, activeT);
                        }
                    }
                    else if (style == ButtonStyle.UnderlineTab)
                    {
                        background = surface;
                        text = Mix(Mix(Muted, BodyInk, glowT), Ink, activeT);
                    }
                    else if (style == ButtonStyle.Navigation)
                    {
                        background = Mix(Mix(Mix(surface, NavHover, hover), NavActive, activeT), NavHover, press * 0.35f);
                        text = Mix(BodyInk, Ink, Math.Max(glowT, activeT));
                    }
                    else if (style == ButtonStyle.NavSection)
                    {
                        background = Mix(Mix(surface, NavHover, hover), NavActive, press * 0.35f);
                        text = Ink;
                    }
                    else if (style == ButtonStyle.ToolbarAction)
                    {
                        background = Mix(Mix(Paper, SurfaceSubtle, hover), NavHover, press * 0.65f);
                        text = Enabled ? BodyInk : Muted;
                    }
                    else if (style == ButtonStyle.Link)
                    {
                        background = surface;
                        text = Enabled ? Mix(Accent, AccentHover, glowT) : Muted;
                    }
                    else if (style == ButtonStyle.Quiet)
                    {
                        background = Mix(Mix(surface, SurfaceSubtle, hover), NavHover, press * 0.65f);
                        text = Enabled ? Mix(BodyInk, Accent, activeT) : Muted;
                    }
                    else if (style == ButtonStyle.IconGhost)
                    {
                        background = Mix(Mix(Mix(surface, NavHover, hover), NavActive, activeT), NavHover, press * 0.45f);
                        text = Ink;
                    }
                    else if (style == ButtonStyle.Close)
                    {
                        background = Mix(surface, Alert, glowT);
                        text = Mix(BodyInk, Paper, glowT);
                    }
                    else if (style == ButtonStyle.Caption)
                    {
                        background = Mix(Mix(surface, NavHover, hover), NavActive, press * 0.5f);
                        text = BodyInk;
                    }
                    else if (style == ButtonStyle.DangerPill)
                    {
                        background = !Enabled ? DisabledBg : Mix(Alert, ControlPaint.Dark(Alert, 0.12f), Math.Max(hover * 0.55f, press));
                        stroke = Mix(Color.Transparent, Ink, glowT * 0.45f);
                        text = Enabled ? Paper : DisabledText;
                    }

                    if (!Enabled && style != ButtonStyle.Primary && style != ButtonStyle.DangerPill)
                        text = style == ButtonStyle.IconGhost ? DisabledText : Muted;
                    if (copiedFlashActive && Enabled && style != ButtonStyle.DangerPill)
                    {
                        float cp = Math.Max(0f, Math.Min(1f, copiedTransition.Value));
                        if (style == ButtonStyle.Primary)
                        {
                            background = Mix(background, Success, 0.85f * Math.Min(1f, cp + 0.4f));
                            text = Paper;
                            glyphColor = Paper;
                        }
                        else
                        {
                            background = Mix(background.A == 0 ? surface : background, SuccessLight, 0.88f * Math.Min(1f, cp + 0.4f));
                            stroke = Mix(stroke.A == 0 ? Stroke : stroke, SuccessBorder, Math.Min(1f, cp + 0.4f));
                            text = Mix(text, Success, Math.Min(1f, cp + 0.5f));
                            glyphColor = text;
                        }
                    }
                    if (SystemInformation.HighContrast)
                    {
                        background = active ? SystemColors.Highlight : SystemColors.ButtonFace;
                        text = !Enabled ? SystemColors.GrayText : active ? SystemColors.HighlightText : SystemColors.ControlText;
                        stroke = SystemColors.WindowFrame;
                    }
                    if (background.A == 0) background = surface;

                    float radius = (style == ButtonStyle.Caption || style == ButtonStyle.Close || style == ButtonStyle.UnderlineTab
                        || style == ButtonStyle.Link || style == ButtonStyle.ToolbarAction)
                        ? 0f : style == ButtonStyle.DangerPill ? (Height - 2f) * 0.5f : (style == ButtonStyle.Navigation || style == ButtonStyle.NavSection) ? 8f * scale : 6.5f * scale;

                    bool allowCompress = style != ButtonStyle.Caption && style != ButtonStyle.Close
                        && style != ButtonStyle.UnderlineTab && style != ButtonStyle.Link && style != ButtonStyle.ToolbarAction;
                    float inset = allowCompress ? press * 0.85f * scale : 0f;
                    var surfaceRect = new RectangleF(0.5f + inset, 0.5f + inset,
                        Math.Max(2f, Width - 1f - inset * 2f), Math.Max(2f, Height - 1f - inset * 2f));

                    if (style != ButtonStyle.UnderlineTab && style != ButtonStyle.Link)
                    {
                        // Truthful perceptual luminance check so hovered dark buttons (e.g. CodexInset AccentSoft) never receive light-glass glare
                        bool darkBody = (background.R * 299 + background.G * 587 + background.B * 114) < 135000;
                        bool glassTactile = !SystemInformation.HighContrast && radius > 2f &&
                            (style == ButtonStyle.Primary || style == ButtonStyle.Secondary || style == ButtonStyle.AccentSoft
                             || style == ButtonStyle.Chip || style == ButtonStyle.DangerPill || style == ButtonStyle.DangerSoft
                             || style == ButtonStyle.WarningSoft);
                        if (glassTactile && Enabled && hover > 0.02f && press < 0.85f &&
                            (style == ButtonStyle.Primary || style == ButtonStyle.Secondary || style == ButtonStyle.AccentSoft || style == ButtonStyle.DangerPill))
                        {
                            float lift = hover * (1f - press);
                            var shRect = new RectangleF(surfaceRect.X + 0.25f, surfaceRect.Y + 0.9f * scale, surfaceRect.Width - 0.5f, surfaceRect.Height);
                            Surface(g, shRect, radius, Color.FromArgb((int)Math.Round((darkBody ? 22f : 14f) * lift), Ink), Color.Transparent);
                        }
                        Surface(g, surfaceRect, radius, background, stroke);
                        if (glassTactile && Enabled)
                        {
                            float glassIntensity = darkBody
                                ? (0.42f + 0.36f * glowT)
                                : (0.20f + 0.46f * Math.Max(glowT, activeT));
                            DrawLiquidGlassOptics(g, surfaceRect, radius, darkBody, glassIntensity, false);
                        }
                        if (rippleVisible && !SystemInformation.HighContrast && style != ButtonStyle.Caption && style != ButtonStyle.Close)
                        {
                            Color rippleTint = darkBody ? Paper
                                : style == ButtonStyle.DangerSoft ? Alert
                                : style == ButtonStyle.WarningSoft ? Warning
                                : Accent;
                            int maxAlpha = darkBody ? 36 : 24;
                            DrawClickRipple(g, surfaceRect, radius, rippleOrigin, rippleT, rippleTint, maxAlpha);
                        }
                    }

                    // Inset accent marker for the active page (classic mode uses crisp blue left bar; Codex mode uses clean pill fill + bold ink)
                    if (style == ButtonStyle.Navigation && CurrentMode != UiDesignMode.CodexInset && activeT > 0.01f)
                    {
                        float barW = Math.Max(2.5f, 2.5f * scale);
                        float maxBarH = Math.Min(Height - 14f * scale, 18f * scale);
                        float barH = Math.Max(3f * scale, maxBarH * (0.28f + 0.72f * activeT));
                        Color barColor = SystemInformation.HighContrast ? text : Color.FromArgb((int)Math.Round(255f * Math.Min(1f, activeT)), Accent);
                        Surface(g, new RectangleF(1.5f * scale + inset * 0.4f, (Height - barH) / 2f, barW, barH), barW * 0.5f, barColor, Color.Transparent);
                    }

                    // Accent underline for the active tab (subtle hover hint + crisp active glide)
                    if (style == ButtonStyle.UnderlineTab)
                    {
                        float lineH = Math.Max(2.5f, 2.5f * scale);
                        if (hover > 0.01f && activeT < 0.99f && !SystemInformation.HighContrast)
                        {
                            float hintW = Math.Min(Width - 8f * scale, 16f * scale) * hover;
                            Color hintColor = Color.FromArgb((int)Math.Round(96f * hover * (1f - activeT)), AccentBorder);
                            Surface(g, new RectangleF((Width - hintW) / 2f, Height - lineH - 1f, hintW, lineH), lineH * 0.5f, hintColor, Color.Transparent);
                        }
                        if (activeT > 0.01f)
                        {
                            float maxLineW = Math.Min(Width - 8f * scale, 22f * scale);
                            float lineW = Math.Max(4f * scale, maxLineW * (0.25f + 0.75f * activeT));
                            Color lineColor = SystemInformation.HighContrast ? text : Color.FromArgb((int)Math.Round(255f * Math.Min(1f, activeT)), Accent);
                            Surface(g, new RectangleF((Width - lineW) / 2f, Height - lineH - 1f, lineW, lineH), lineH * 0.5f, lineColor, Color.Transparent);
                        }
                    }

                    if (keyboardFocus && Focused && style != ButtonStyle.Caption && style != ButtonStyle.Close)
                        FocusOutline(g, new RectangleF(1.5f, 1.5f, Width - 3f, Height - 3f), Math.Max(2f, radius - 1f),
                            SystemInformation.HighContrast || style == ButtonStyle.Primary || style == ButtonStyle.DangerPill ? text : Accent, 1.5f);

                    Color resolvedCustomGlyph = GlyphTracksAccent ? Accent : (GlyphTracksBodyInk ? BodyInk : (GlyphTracksMuted ? Muted : CustomGlyphColor));
                    glyphColor = resolvedCustomGlyph.IsEmpty || SystemInformation.HighContrast ? text : resolvedCustomGlyph;
                    if (style == ButtonStyle.Navigation && Enabled && GlyphTracksAccent && FilledTileColor.IsEmpty)
                        glyphColor = CurrentMode == UiDesignMode.CodexInset ? Mix(CaptionInk, Ink, activeT) : Mix(BodyInk, Accent, activeT);
                    if (!Enabled && FilledTileColor.IsEmpty) glyphColor = text;
                    if (style == ButtonStyle.Primary || style == ButtonStyle.DangerPill) glyphColor = text;

                    Font drawFont = Font;
                    if ((active && (style == ButtonStyle.UnderlineTab || style == ButtonStyle.Navigation || style == ButtonStyle.Chip))
                        || (style == ButtonStyle.AccentSoft && CurrentMode == UiDesignMode.CodexInset))
                        drawFont = LabelBoldFont;

                    Color effectiveTileFill = TileTracksAccent ? Accent : FilledTileColor;
                    Color effectiveIndDot = IndicatorDotTracksAccent ? Accent : IndicatorDotColor;

                    if (style == ButtonStyle.Navigation || style == ButtonStyle.NavSection)
                    {
                        float iconSize = (float)Math.Round((style == ButtonStyle.NavSection ? 14f : 16f) * scale);
                        float padLeft = LeadingDotVisible ? (10f * scale) : (style == ButtonStyle.NavSection ? 10f : (14f + NavIndent)) * scale;
                        float x = (float)Math.Round(padLeft);
                        if (style == ButtonStyle.Navigation && LeadingDotVisible)
                        {
                            float dot = Math.Max(6f, 6.2f * scale);
                            float dotY = (Height - dot) * 0.5f;
                            if (LeadingDotColor == SuccessDot && !SystemInformation.HighContrast)
                            {
                                float halo = 9.5f * scale;
                                using (var hb = new SolidBrush(Color.FromArgb(44, LeadingDotColor)))
                                    g.FillEllipse(hb, x - (halo - dot) * 0.5f, (Height - halo) * 0.5f, halo, halo);
                            }
                            using (var db = new SolidBrush(LeadingDotColor))
                                g.FillEllipse(db, x, dotY, dot, dot);
                            x += dot + (float)Math.Round(8f * scale);
                        }
                        if (!effectiveTileFill.IsEmpty)
                        {
                            float tileSide = (float)Math.Round(20f * scale);
                            var tileBox = new RectangleF(x, (float)Math.Round((Height - tileSide) * 0.5f), tileSide, tileSide);
                            Surface(g, tileBox, 5f * scale, effectiveTileFill, Color.Transparent);
                            float innerSz = (float)Math.Round(12.5f * scale);
                            DrawAnimatedGlyph(g, Icon, new RectangleF(tileBox.X + (tileSide - innerSz) * 0.5f, tileBox.Y + (tileSide - innerSz) * 0.5f, innerSz, innerSz),
                                Paper, hover, press, scale);
                            x += tileSide + (float)Math.Round(9f * scale);
                        }
                        else if (Icon != Glyph.None)
                        {
                            DrawAnimatedGlyph(g, Icon, new RectangleF(x, (float)Math.Round((Height - iconSize) / 2f), iconSize, iconSize),
                                glyphColor, hover, press, scale);
                            x += iconSize + (float)Math.Round(10f * scale);
                        }
                        int rightReserve = style == ButtonStyle.NavSection
                            ? (int)Math.Round(26 * scale)
                            : (ShowIndicatorDot ? (int)Math.Round(22 * scale) : (int)Math.Round(10 * scale));
                        Color navTextColor = style == ButtonStyle.NavSection ? Mix(Muted, CaptionInk, glowT) : text;
                        var labelRect = new Rectangle((int)Math.Round(x), 0, Math.Max(8, Width - (int)Math.Round(x) - rightReserve), Height);
                        TextRenderer.DrawText(g, Text, drawFont, labelRect, navTextColor, Color.Transparent,
                            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine
                            | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

                        if (style == ButtonStyle.Navigation && ShowIndicatorDot)
                        {
                            float dot = Math.Max(6f, 6.5f * scale);
                            float dotX = Width - (float)Math.Round(12f * scale) - dot;
                            float dotY = (Height - dot) * 0.5f;
                            using (var db = new SolidBrush(effectiveIndDot))
                                g.FillEllipse(db, dotX, dotY, dot, dot);
                        }

                        if (style == ButtonStyle.NavSection)
                        {
                            float chevSize = (float)Math.Round(13f * scale);
                            DrawRotatedChevron(g,
                                new RectangleF(Width - (float)Math.Round(8f * scale) - chevSize,
                                    (float)Math.Round((Height - chevSize) / 2f), chevSize, chevSize),
                                Mix(Muted, BodyInk, glowT), activeT);
                        }
                        return;
                    }

                    if (string.IsNullOrEmpty(Text))
                    {
                        float s = (float)Math.Round(((style == ButtonStyle.Caption || style == ButtonStyle.Close) ? 13f : 16f) * scale);
                        DrawAnimatedGlyph(g, Icon, new RectangleF((float)Math.Round((Width - s) / 2f), (float)Math.Round((Height - s) / 2f), s, s),
                            glyphColor, hover, press, scale);
                        if (ShowIndicatorDot)
                        {
                            float dot = 6.5f * scale;
                            using (var db = new SolidBrush(effectiveIndDot))
                                g.FillEllipse(db, Width / 2f + 4f * scale, Height / 2f - 9f * scale, dot, dot);
                        }
                        return;
                    }

                    int textTopOffset = style == ButtonStyle.UnderlineTab ? -(int)Math.Round(3 * scale) : 0;

                    if (Icon == Glyph.None && style != ButtonStyle.Link && style != ButtonStyle.Quiet)
                    {
                        int padX = (int)Math.Round(6 * scale);
                        var centerRect = new Rectangle(padX, textTopOffset, Math.Max(8, Width - padX * 2), Height - textTopOffset);
                        TextRenderer.DrawText(g, Text, drawFont, centerRect, text, Color.Transparent,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
                            | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                        return;
                    }

                    TextFormatFlags measureFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
                    Size textSize = TextRenderer.MeasureText(g, Text, drawFont, new Size(int.MaxValue, Height), measureFlags);
                    float iconDim = Icon == Glyph.None ? 0f : (float)Math.Round(14f * scale);
                    float gap = Icon == Glyph.None ? 0f : (float)Math.Round(6f * scale);
                    float contentW = iconDim + gap + textSize.Width;
                    float padEdge = (float)Math.Round(6f * scale);
                    float startX = Math.Max(padEdge, (float)Math.Round((Width - contentW) / 2f));
                    if (style == ButtonStyle.Link) startX = 0f;
                    else if (style == ButtonStyle.Quiet) startX = (float)Math.Round(4f * scale);

                    if (Icon != Glyph.None)
                    {
                        var iconBounds = new RectangleF((float)Math.Round(startX), (float)Math.Round((Height - iconDim) / 2f), iconDim, iconDim);
                        if (copiedFlashActive)
                        {
                            DrawAnimatedCheck(g, iconBounds, style == ButtonStyle.Primary ? Paper : Success, copiedTransition.Value, scale);
                        }
                        else if (AnimateGroupChevron && (Icon == Glyph.ChevronRight || Icon == Glyph.ChevronDown))
                        {
                            GraphicsState chevState = g.Save();
                            float cx = iconBounds.X + iconBounds.Width * 0.5f;
                            float cy = iconBounds.Y + iconBounds.Height * 0.5f;
                            g.TranslateTransform(cx, cy);
                            g.RotateTransform(90f * activeT);
                            DrawGlyph(g, Glyph.ChevronRight, new RectangleF(-iconBounds.Width * 0.5f, -iconBounds.Height * 0.5f, iconBounds.Width, iconBounds.Height), glyphColor);
                            g.Restore(chevState);
                        }
                        else
                        {
                            DrawAnimatedGlyph(g, Icon, iconBounds, glyphColor, hover, press, scale);
                        }
                        startX += iconDim + gap;
                    }
                    int rightPad = (style == ButtonStyle.Link) ? 0 : (int)Math.Round(4 * scale);
                    var rect = new Rectangle((int)Math.Round(startX), textTopOffset, Math.Max(8, Width - (int)Math.Round(startX) - rightPad), Height - textTopOffset);
                    Color finalTextColor = (style == ButtonStyle.Quiet && AnimateGroupChevron) ? Mix(CaptionInk, Ink, glowT) : text;
                    TextRenderer.DrawText(g, Text, drawFont, rect, finalTextColor, Color.Transparent,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine
                        | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }
                finally
                {
                    g.Restore(state);
                }
            }

            private static void DrawAnimatedGlyph(Graphics g, Glyph icon, RectangleF bounds, Color color, float hover, float press, float scale)
            {
                if (hover <= 0.005f && press <= 0.005f)
                {
                    DrawGlyph(g, icon, bounds, color);
                    return;
                }
                float angle = 0f;
                float tx = 0f;
                float ty = 0f;
                float zoom = 1f;
                if (icon == Glyph.Refresh) angle = 38f * hover + 72f * press;
                else if (icon == Glyph.History) angle = -38f * hover - 72f * press;
                else if (icon == Glyph.Gear) angle = 30f * hover;
                else if (icon == Glyph.Plus) angle = 90f * hover;
                else if (icon == Glyph.Arrow || icon == Glyph.ChevronRight || icon == Glyph.Send || icon == Glyph.Exit)
                    tx = (2.1f * hover - 0.8f * press) * scale;
                else if (icon == Glyph.ChevronDown)
                    ty = (1.5f * hover + 0.6f * press) * scale;
                else if (icon == Glyph.ChevronUp)
                    ty = (-1.5f * hover - 0.6f * press) * scale;
                else
                    zoom = 1f + 0.08f * hover - 0.04f * press;

                if (angle == 0f && tx == 0f && ty == 0f && Math.Abs(zoom - 1f) < 0.002f)
                {
                    DrawGlyph(g, icon, bounds, color);
                    return;
                }
                GraphicsState gs = g.Save();
                try
                {
                    float cx = bounds.X + bounds.Width * 0.5f;
                    float cy = bounds.Y + bounds.Height * 0.5f;
                    g.TranslateTransform(cx + tx, cy + ty);
                    if (angle != 0f) g.RotateTransform(angle);
                    if (Math.Abs(zoom - 1f) >= 0.002f) g.ScaleTransform(zoom, zoom);
                    DrawGlyph(g, icon, new RectangleF(-bounds.Width * 0.5f, -bounds.Height * 0.5f, bounds.Width, bounds.Height), color);
                }
                finally
                {
                    g.Restore(gs);
                }
            }
        }

        /// <summary>浅色内容卡片（支持柔和悬停边线与轻量微升过渡动画）。</summary>
        internal sealed class Card : Panel
        {
            private readonly UiTransition hoverTransition;
            private bool hovered;
            private int lastChildSurfaceArgb;
            internal bool DashedBorder { get; set; }
            internal bool Interactive;

            internal Card()
            {
                hoverTransition = new UiTransition(this, 0f, OnHoverTick);
                Padding = new Padding(22, 18, 22, 18);
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                BackColor = Paper;
                ResizeRedraw = true;
                DoubleBuffered = true;
            }

            private void OnHoverTick()
            {
                int argb = ActiveSurfaceColor().ToArgb();
                if (argb != lastChildSurfaceArgb)
                {
                    lastChildSurfaceArgb = argb;
                    Invalidate(true);
                }
                else
                {
                    Invalidate(false);
                }
            }

            internal Color ActiveSurfaceColor()
            {
                return DashedBorder ? Paper : Mix(Paper, SurfaceSubtle, 0.72f * (Interactive ? hoverTransition.Value : 0f));
            }

            internal void SetHoveredForTest(bool next, bool immediate)
            {
                if (!Interactive) return;
                hovered = next;
                if (immediate) hoverTransition.SnapTo(next ? 1f : 0f);
                else hoverTransition.AnimateTo(next ? 1f : 0f, 140, UiEase.EaseOutQuart);
                lastChildSurfaceArgb = ActiveSurfaceColor().ToArgb();
                Invalidate(true);
            }

            internal void AttachInteractiveHover(Control target)
            {
                HookRecursiveHover(this, target, SetHovered);
            }

            private void SetHovered(bool next)
            {
                if (!Interactive || hovered == next) return;
                if (next && IsInsideScrollingViewport(this)) return;
                hovered = next;
                hoverTransition.AnimateTo(next ? 1f : 0f, 140, UiEase.EaseOutQuart);
                OnHoverTick();
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                base.OnMouseEnter(e);
                SetHovered(true);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (!IsHandleCreated) return;
                Point clientPt = PointToClient(Cursor.Position);
                if (!ClientRectangle.Contains(clientPt)) SetHovered(false);
            }

            protected override void OnVisibleChanged(EventArgs e)
            {
                base.OnVisibleChanged(e);
                if (!Visible && hovered)
                {
                    hovered = false;
                    hoverTransition.SnapTo(0f);
                }
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                Color bg = ResolveSurface(this, Workspace);
                FillBg(e.Graphics, e.ClipRectangle, bg);
                if (Width <= 2 || Height <= 2) return;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float scale = e.Graphics.DpiX / 96f;
                float radius = 10f * scale;
                if (DashedBorder)
                {
                    var dashBox = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
                    using (var path = Round(dashBox, radius))
                    {
                        using (var fill = new SolidBrush(Paper)) e.Graphics.FillPath(fill, path);
                        using (var pen = new Pen(StrokeStrong, 1f) { DashStyle = DashStyle.Dash })
                            e.Graphics.DrawPath(pen, path);
                    }
                    return;
                }
                float hover = Interactive ? hoverTransition.Value : 0f;
                Color fillCol = ActiveSurfaceColor();
                Color borderCol = Mix(Stroke, CurrentMode == UiDesignMode.CodexInset ? StrokeStrong : AccentBorder, hover);
                var box = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1.5f);
                if (!SystemInformation.HighContrast && hover > 0.02f)
                {
                    var shadowBox = new RectangleF(box.X + 0.5f, box.Y + 1.2f * scale, box.Width - 1f, box.Height);
                    Surface(e.Graphics, shadowBox, radius, Color.FromArgb((int)Math.Round(18f * hover), Ink), Color.Transparent);
                }
                Surface(e.Graphics, box, radius, fillCol, borderCol, 1f);
                if (!SystemInformation.HighContrast && Width > 24 && Height > 12)
                {
                    using (var topHi = new Pen(Color.FromArgb(150, 252, 250, 245), 1f))
                        e.Graphics.DrawLine(topHi, box.X + radius, box.Y + 1f, box.Right - radius, box.Y + 1f);
                }
            }
        }

        internal sealed class SlimScrollViewport : Panel
        {
            private const int ScrollbarReserve = 14;
            private const float SmoothScrollOmega = 21.0f;
            private const float SettleEpsilonPx = 0.35f;
            private const float SettleVelocityPxPerSec = 8.0f;

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.Style |= 0x02000000; // WS_CLIPCHILDREN
                    return cp;
                }
            }

            internal bool IsScrolling
            {
                get { return scrollAnimating || dragging; }
            }

            internal float CurrentOffsetForTest { get { return scrollOffsetF; } }
            internal float TargetOffsetForTest { get { return wheelTargetOffsetF; } }
            internal float VelocityForTest { get { return scrollVelocity; } }
            internal int ScrollFrameCountForTest { get; private set; }
            internal bool LastScrollUsedFullTreeInvalidateForTest { get; private set; }

            private readonly UiTransition thumbEmphasis;
            private readonly UiTransition entranceTransition;
            private Timer scrollTimer;
            private Control content;
            private int offset;
            private float scrollOffsetF;
            private float wheelTargetOffsetF;
            private float scrollVelocity;
            private bool scrollAnimating;
            private bool highResScrollAcquired;
            private bool countedAsScrolling;
            private long lastScrollStepTicks;
            private long lastWheelEventTicks;
            private int lastWheelDir;
            private int rapidWheelStreak;
            private float cachedDpiScale = 1f;
            private bool dragging;
            private bool thumbHot;
            private float thumbGrab;

            internal int MaxContentWidth = 1680;
            internal bool SuspendResponsiveLayout;
            internal event Action<int> ContentWidthChanged;

            internal SlimScrollViewport()
            {
                thumbEmphasis = new UiTransition(this, invalidate: InvalidateScrollbar);
                entranceTransition = new UiTransition(this, 1f, ApplyEntranceOffset);
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                Padding = Padding.Empty;
                BackColor = Workspace;
                DoubleBuffered = true;
                ResizeRedraw = true;
            }

            private void SyncGlobalScrollingCounter()
            {
                bool active = scrollAnimating || dragging;
                if (active == countedAsScrolling) return;
                countedAsScrolling = active;
                if (active) activeScrollingViewportCount++;
                else if (activeScrollingViewportCount > 0) activeScrollingViewportCount--;
            }

            private float GetCachedDpiScale()
            {
                if (cachedDpiScale < 1f) cachedDpiScale = GetDpiScale(this);
                return cachedDpiScale;
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                cachedDpiScale = GetDpiScale(this);
            }

            protected override void OnHandleDestroyed(EventArgs e)
            {
                StopSmoothScroll(false);
                dragging = false;
                SyncGlobalScrollingCounter();
                base.OnHandleDestroyed(e);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    StopSmoothScroll(false);
                    dragging = false;
                    SyncGlobalScrollingCounter();
                    if (scrollTimer != null)
                    {
                        try { scrollTimer.Stop(); scrollTimer.Dispose(); } catch { }
                        scrollTimer = null;
                    }
                }
                base.Dispose(disposing);
            }

            internal void AnimateEntrance()
            {
                if (!Visible || !IsHandleCreated || !UiTransition.AreAnimationsEnabled())
                {
                    entranceTransition.SnapTo(1f);
                    ApplyEntranceOffset();
                    return;
                }
                entranceTransition.RestartFrom(0f, 1f, 180, UiEase.EaseOutQuint);
            }

            private void ApplyEntranceOffset()
            {
                if (content == null || content.IsDisposed) return;
                int shift = (int)Math.Round((1f - entranceTransition.Value) * 10f * GetCachedDpiScale());
                int targetTop = -offset + shift;
                if (content.Top != targetTop)
                {
                    MoveContentFast(content.Left, targetTop);
                }
            }

            private void EnsureScrollTimer()
            {
                int interval = UiTransition.ResolveRefreshIntervalMs(this);
                if (scrollTimer == null)
                {
                    scrollTimer = new Timer { Interval = interval };
                    scrollTimer.Tick += OnSmoothScrollTick;
                }
                else if (scrollTimer.Interval != interval)
                {
                    scrollTimer.Interval = interval;
                }
            }

            private void StartSmoothScroll()
            {
                if (!scrollAnimating)
                {
                    scrollAnimating = true;
                    lastScrollStepTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                    SyncGlobalScrollingCounter();
                }
                if (!highResScrollAcquired)
                {
                    UiTransition.AcquireGlobalHighRes();
                    highResScrollAcquired = true;
                }
                EnsureScrollTimer();
                if (!scrollTimer.Enabled) scrollTimer.Start();
            }

            private void StopSmoothScroll(bool snapToTarget)
            {
                if (scrollTimer != null && scrollTimer.Enabled) scrollTimer.Stop();
                if (highResScrollAcquired)
                {
                    highResScrollAcquired = false;
                    UiTransition.ReleaseGlobalHighRes();
                }
                scrollAnimating = false;
                scrollVelocity = 0f;
                lastScrollStepTicks = 0;
                if (snapToTarget)
                {
                    int clamped = Math.Max(0, Math.Min(MaxOffset(), (int)Math.Round(wheelTargetOffsetF)));
                    scrollOffsetF = clamped;
                    wheelTargetOffsetF = clamped;
                    ApplyOffsetImmediate(clamped);
                }
                SyncGlobalScrollingCounter();
            }

            private void OnSmoothScrollTick(object sender, EventArgs e)
            {
                if (IsDisposed || Disposing || !Visible || !IsHandleCreated)
                {
                    StopSmoothScroll(true);
                    return;
                }
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                float dt = lastScrollStepTicks != 0
                    ? (float)((now - lastScrollStepTicks) / (double)System.Diagnostics.Stopwatch.Frequency)
                    : 0.008f;
                lastScrollStepTicks = now;
                StepSmoothScroll(dt);
            }

            internal bool StepSmoothScrollForTest(float dtSec)
            {
                return StepSmoothScroll(dtSec);
            }

            private bool StepSmoothScroll(float dtSec)
            {
                int maxOff = MaxOffset();
                if (wheelTargetOffsetF < 0f) wheelTargetOffsetF = 0f;
                else if (wheelTargetOffsetF > maxOff) wheelTargetOffsetF = maxOff;

                UiTransition.StepCriticallyDampedSpring(ref scrollOffsetF, ref scrollVelocity, wheelTargetOffsetF, dtSec, SmoothScrollOmega);

                if (scrollOffsetF <= 0f)
                {
                    scrollOffsetF = 0f;
                    if (wheelTargetOffsetF <= 0f) scrollVelocity = 0f;
                }
                else if (scrollOffsetF >= maxOff)
                {
                    scrollOffsetF = maxOff;
                    if (wheelTargetOffsetF >= maxOff) scrollVelocity = 0f;
                }

                float err = Math.Abs(scrollOffsetF - wheelTargetOffsetF);
                if (err <= SettleEpsilonPx && Math.Abs(scrollVelocity) <= SettleVelocityPxPerSec)
                {
                    StopSmoothScroll(true);
                    return false;
                }

                int nextPx = Math.Max(0, Math.Min(maxOff, (int)Math.Round(scrollOffsetF)));
                if (nextPx != offset)
                {
                    ApplyOffsetImmediate(nextPx);
                }
                return true;
            }

            internal void ScrollByWheel(int delta)
            {
                if (delta == 0 || !HasOverflow()) return;
                StyledChoiceBox.CloseAnyDroppedDown();
                float scale = GetCachedDpiScale();
                int maxOff = MaxOffset();

                // Precision hi-res touchpad / free-spin wheel (|delta| < 120): 1:1 direct zero-latency tracking
                if (Math.Abs(delta) < 120)
                {
                    int fineStep = (int)Math.Round(delta * 0.55f * scale);
                    if (fineStep == 0) fineStep = delta > 0 ? 1 : -1;
                    SetOffset(offset - fineStep);
                    return;
                }

                // Discrete mouse wheel: DPI-aware stride + gentle rapid-spin momentum boost
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                int dir = delta > 0 ? -1 : 1; // -1=up, +1=down
                double msSincePrev = lastWheelEventTicks != 0
                    ? (now - lastWheelEventTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency
                    : 999.0;
                if (dir == lastWheelDir && msSincePrev < 95.0)
                    rapidWheelStreak = Math.Min(4, rapidWheelStreak + 1);
                else
                    rapidWheelStreak = 0;
                lastWheelDir = dir;
                lastWheelEventTicks = now;

                float accel = 1.0f + rapidWheelStreak * 0.16f; // 1.00x -> 1.64x on rapid spin
                float stride = delta * 0.64f * scale * accel;
                if (Math.Abs(stride) < 1f) stride = delta > 0 ? 1f : -1f;

                if (!Visible || !IsHandleCreated || !UiTransition.AreAnimationsEnabled())
                {
                    SetOffset((int)Math.Round(offset - stride));
                    return;
                }

                bool reversing = scrollAnimating && ((dir > 0 && wheelTargetOffsetF < scrollOffsetF) || (dir < 0 && wheelTargetOffsetF > scrollOffsetF));
                if (!scrollAnimating || reversing)
                {
                    scrollOffsetF = offset;
                    wheelTargetOffsetF = scrollOffsetF;
                    if (reversing) scrollVelocity = 0f;
                }

                float nextTarget = Math.Max(0f, Math.Min(maxOff, wheelTargetOffsetF - stride));
                float deltaTarget = nextTarget - scrollOffsetF;
                if (Math.Abs(deltaTarget) < 0.5f)
                {
                    if (scrollAnimating) StopSmoothScroll(true);
                    return;
                }
                wheelTargetOffsetF = nextTarget;

                // Seed bounded initial velocity when launching from rest/reversal for crisp frame-1 snap with zero overshoot (|v0| <= omega*|d0|)
                float maxSafeVel = SmoothScrollOmega * Math.Abs(deltaTarget);
                if (!scrollAnimating || reversing)
                {
                    scrollVelocity = Math.Sign(deltaTarget) * Math.Min(maxSafeVel, 0.58f * maxSafeVel);
                }
                else
                {
                    // Preserve continuous velocity while clamping strictly below overshoot boundary
                    if (Math.Sign(scrollVelocity) == Math.Sign(deltaTarget))
                    {
                        float boost = Math.Abs(scrollVelocity) + 0.18f * SmoothScrollOmega * Math.Abs(stride);
                        scrollVelocity = Math.Sign(deltaTarget) * Math.Min(maxSafeVel, boost);
                    }
                    else
                    {
                        scrollVelocity = Math.Sign(deltaTarget) * (0.45f * maxSafeVel);
                    }
                }

                StartSmoothScroll();
                // Immediate micro-step so the very first wheel notch moves pixels on the same frame without waiting a timer period
                StepSmoothScroll(0.008f);
            }

            internal void ResetScroll()
            {
                SetOffset(0);
            }

            internal void RefreshLayout()
            {
                LayoutContent();
            }

            protected override void OnControlAdded(ControlEventArgs e)
            {
                base.OnControlAdded(e);
                if (content == null && e.Control != null)
                {
                    content = e.Control;
                    content.Dock = DockStyle.None;
                    content.Anchor = AnchorStyles.Top | AnchorStyles.Left;
                    content.SizeChanged += delegate { ClampOffsetAndRedraw(); };
                    HookMouseWheel(content);
                    LayoutContent();
                }
            }

            protected override void OnSizeChanged(EventArgs e)
            {
                base.OnSizeChanged(e);
                LayoutContent();
            }

            protected override void OnVisibleChanged(EventArgs e)
            {
                base.OnVisibleChanged(e);
                if (Visible)
                {
                    cachedDpiScale = GetDpiScale(this);
                    LayoutContent();
                }
                else
                {
                    StopSmoothScroll(false);
                    if (dragging || thumbHot) FinishDrag(false);
                }
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                base.OnMouseWheel(e);
                ScrollByWheel(e.Delta);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left || !HasOverflow()) return;
                RectangleF track;
                RectangleF thumb;
                GetScrollbarGeometry(out track, out thumb);
                bool overThumb = HitsThumb(e.Location, track, thumb);
                if (!overThumb && !track.Contains(e.Location)) return;

                thumbGrab = overThumb ? (e.Y - thumb.Top) / thumb.Height : 0.5f;
                StopSmoothScroll(false);
                dragging = true;
                SyncGlobalScrollingCounter();
                Capture = true;
                UpdateThumbState(true);
                if (!overThumb) MoveThumb(e.Y, track, thumb);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (dragging)
                {
                    RectangleF track;
                    RectangleF thumb;
                    GetScrollbarGeometry(out track, out thumb);
                    MoveThumb(e.Y, track, thumb);
                    return;
                }

                bool hot = IsOverThumb(e.Location);
                if (hot != thumbHot) UpdateThumbState(hot);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (dragging && e.Button == MouseButtons.Left) FinishDrag(IsOverThumb(e.Location));
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                base.OnMouseCaptureChanged(e);
                if (dragging && !Capture) FinishDrag(Visible && IsOverThumb(PointToClient(Cursor.Position)));
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (!dragging && thumbHot) UpdateThumbState(false);
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                Color background = BackColor.A == 0 ? Workspace : BackColor;
                FillBg(e.Graphics, e.ClipRectangle, background);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (!HasOverflow()) return;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
                RectangleF track;
                RectangleF thumb;
                GetScrollbarGeometry(out track, out thumb);
                Color idleThumb = Color.FromArgb(148, StrokeStrong);
                Color hoverThumb = Muted;
                Color color = dragging ? BodyInk : Mix(idleThumb, hoverThumb, thumbEmphasis.Value);
                thumb.Y = (float)Math.Round(thumb.Y);
                Surface(e.Graphics, thumb, thumb.Width * 0.5f, color, Color.Transparent);
            }

            private void HookMouseWheel(Control control)
            {
                control.MouseWheel += delegate(object sender, MouseEventArgs e)
                {
                    var combo = sender as ComboBox;
                    if (combo != null && combo.DroppedDown) return;
                    var handled = e as HandledMouseEventArgs;
                    if (handled != null)
                    {
                        if (handled.Handled) return;
                        handled.Handled = true;
                    }
                    ScrollByWheel(e.Delta);
                };
                control.ControlAdded += delegate(object sender, ControlEventArgs e) { HookMouseWheel(e.Control); };
                foreach (Control child in control.Controls)
                    HookMouseWheel(child);
            }

            private int ScrollbarWidth
            {
                get { return Math.Max(8, (int)Math.Round(ScrollbarReserve * GetCachedDpiScale())); }
            }

            private void LayoutContent()
            {
                if (content == null || SuspendResponsiveLayout) return;
                float scale = GetDpiScale(this);
                cachedDpiScale = scale;
                int avail = Math.Max(280, ClientSize.Width - ScrollbarWidth);
                int targetWidth = MaxContentWidth > 0
                    ? Math.Min(avail, (int)Math.Round(MaxContentWidth * scale))
                    : avail;
                int leftX = avail > targetWidth ? (avail - targetWidth) / 2 : 0;

                bool widthChanged = content.Width != targetWidth;
                if (widthChanged)
                {
                    content.Width = targetWidth;
                    var handler = ContentWidthChanged;
                    if (handler != null) handler(targetWidth);
                }
                int maxOff = MaxOffset();
                offset = Math.Min(maxOff, offset);
                scrollOffsetF = Math.Min(maxOff, Math.Max(0f, scrollOffsetF));
                wheelTargetOffsetF = Math.Min(maxOff, Math.Max(0f, wheelTargetOffsetF));
                if (!scrollAnimating) scrollOffsetF = wheelTargetOffsetF = offset;
                int shift = (int)Math.Round((1f - entranceTransition.Value) * 10f * scale);
                content.Location = new Point(leftX, -offset + shift);
                if (!HasOverflow() && (dragging || thumbHot)) FinishDrag(false);
                Invalidate();
            }

            private void ClampOffsetAndRedraw()
            {
                SetOffset(offset);
                if (!HasOverflow() && (dragging || thumbHot)) FinishDrag(false);
                InvalidateScrollbar();
            }

            private bool HasOverflow()
            {
                return MaxOffset() > 1;
            }

            private int MaxOffset()
            {
                return content == null ? 0 : Math.Max(0, content.Height - ClientSize.Height);
            }

            private void SetOffset(int value)
            {
                int next = Math.Max(0, Math.Min(MaxOffset(), value));
                StopSmoothScroll(false);
                scrollOffsetF = next;
                wheelTargetOffsetF = next;
                ApplyOffsetImmediate(next);
            }

            private void MoveContentFast(int leftX, int targetTop)
            {
                if (content == null || content.IsDisposed) return;
                if (content.IsHandleCreated)
                {
                    SuspendLayout();
                    try
                    {
                        // DWM surface bit-copy move: shifts unchanged child pixels on GPU and marks ONLY the newly uncovered strip dirty
                        SetWindowPos(content.Handle, IntPtr.Zero, leftX, targetTop, 0, 0, ScrollSwpFlags);
                    }
                    finally
                    {
                        ResumeLayout(false);
                    }
                }
                else
                {
                    content.Location = new Point(leftX, targetTop);
                }
            }

            private void ApplyOffsetImmediate(int value)
            {
                int next = Math.Max(0, Math.Min(MaxOffset(), value));
                if (offset == next) return;
                offset = next;
                int shift = (int)Math.Round((1f - entranceTransition.Value) * 10f * GetCachedDpiScale());
                if (content != null) MoveContentFast(content.Left, -offset + shift);
                if (thumbHot && !dragging && !IsOverThumb(PointToClient(Cursor.Position))) UpdateThumbState(false);
                InvalidateScrollbar();
                ScrollFrameCountForTest++;
                LastScrollUsedFullTreeInvalidateForTest = false;
                // Flush ONLY the tiny newly-uncovered edge strip + 14px scrollbar (NEVER RDW_INVALIDATE across all children!)
                if (IsHandleCreated && Visible)
                    RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, RdwAllChildren | RdwUpdateNow);
            }

            private void GetScrollbarGeometry(out RectangleF track, out RectangleF thumb)
            {
                float scale = GetCachedDpiScale();
                float top = (float)Math.Round(8f * scale);
                float trackHeight = Math.Max(1f, ClientSize.Height - top * 2f);
                int reserve = ScrollbarWidth;
                track = new RectangleF(ClientSize.Width - reserve, top, reserve, trackHeight);

                float width = (3f + 2.5f * thumbEmphasis.Value) * scale;
                int contentH = content != null ? content.Height : 0;
                float thumbHeight = Math.Max(32f * scale, trackHeight * ClientSize.Height / Math.Max(1f, contentH));
                thumbHeight = Math.Min(trackHeight, (float)Math.Round(thumbHeight));
                float travel = trackHeight - thumbHeight;
                float thumbTop = top + travel * offset / Math.Max(1f, MaxOffset());
                thumb = new RectangleF(track.Left + (reserve - width) / 2f, thumbTop, width, thumbHeight);
            }

            private bool IsOverThumb(Point point)
            {
                if (!HasOverflow()) return false;
                RectangleF track;
                RectangleF thumb;
                GetScrollbarGeometry(out track, out thumb);
                return HitsThumb(point, track, thumb);
            }

            private bool HitsThumb(Point point, RectangleF track, RectangleF thumb)
            {
                var hit = new RectangleF(track.Left, thumb.Top, track.Width, thumb.Height);
                hit.Inflate(0, 4f * GetCachedDpiScale());
                return hit.Contains(point);
            }

            private void MoveThumb(int pointerY, RectangleF track, RectangleF thumb)
            {
                StyledChoiceBox.CloseAnyDroppedDown();
                float travel = track.Height - thumb.Height;
                if (travel <= 0) return;
                float ratio = (pointerY - track.Top - thumbGrab * thumb.Height) / travel;
                SetOffset((int)Math.Round(ratio * MaxOffset()));
            }

            private void FinishDrag(bool hot)
            {
                dragging = false;
                SyncGlobalScrollingCounter();
                if (Capture) Capture = false;
                UpdateThumbState(hot);
            }

            private void UpdateThumbState(bool hot)
            {
                thumbHot = hot;
                Cursor = hot ? Cursors.Hand : Cursors.Default;
                thumbEmphasis.MoveTo(hot ? 1f : 0f, 120);
                InvalidateScrollbar();
            }

            private void InvalidateScrollbar()
            {
                int width = Math.Min(ClientSize.Width, ScrollbarWidth);
                Invalidate(new Rectangle(ClientSize.Width - width, 0, width, ClientSize.Height));
            }
        }

        internal sealed class IconTile : Control
        {
            private enum SemanticPalette { None, AccentFill, SoftAccent, SoftSubtle }
            private readonly Glyph glyph;
            private readonly bool soft;
            private Color customBg;
            private Color customFg;
            private SemanticPalette semanticPalette;
            private bool hasCustom;
            private readonly float customRadius;
            private float hoverProgress;
            private Color? surfaceOverride;
            internal TileStatus Status = TileStatus.None;

            internal IconTile(Glyph glyph, bool soft = false)
            {
                this.glyph = glyph;
                this.soft = soft;
                this.customRadius = 7f;
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                TabStop = false;
                DoubleBuffered = true;
            }

            internal IconTile(Glyph glyph, bool soft, Color bg, Color fg, float radius = 7f) : this(glyph, soft)
            {
                customBg = bg;
                customFg = fg;
                hasCustom = true;
                customRadius = radius;
                if (bg == Accent && fg == Paper) semanticPalette = SemanticPalette.AccentFill;
                else if (bg == AccentLight && fg == Accent) semanticPalette = SemanticPalette.SoftAccent;
                else if (bg == SurfaceSubtle && fg == BodyInk) semanticPalette = SemanticPalette.SoftSubtle;
            }

            internal void SetColors(Color bg, Color fg)
            {
                customBg = bg;
                customFg = fg;
                hasCustom = true;
                if (bg == Accent && fg == Paper) semanticPalette = SemanticPalette.AccentFill;
                else if (bg == AccentLight && fg == Accent) semanticPalette = SemanticPalette.SoftAccent;
                else if (bg == SurfaceSubtle && fg == BodyInk) semanticPalette = SemanticPalette.SoftSubtle;
                else semanticPalette = SemanticPalette.None;
                Invalidate();
            }

            internal void SetInteractiveHover(float progress, Color? parentSurface = null)
            {
                float clamped = Math.Max(0f, Math.Min(1f, progress));
                if (Math.Abs(hoverProgress - clamped) < 0.005f && surfaceOverride == parentSurface) return;
                hoverProgress = clamped;
                surfaceOverride = parentSurface;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Color bg = surfaceOverride.HasValue ? surfaceOverride.Value : ResolveSurface(this, Paper);
                g.Clear(bg);
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float scale = g.DpiX / 96f;
                float side = Math.Min(Width - 2f, Height - 2f);
                if (side < 8f) return;
                var box = new RectangleF((float)Math.Round((Width - side) / 2f), (float)Math.Round((Height - side) / 2f), (float)Math.Round(side), (float)Math.Round(side));
                Color resolvedBg = customBg;
                Color resolvedFg = customFg;
                if (semanticPalette == SemanticPalette.AccentFill) { resolvedBg = Accent; resolvedFg = Paper; }
                else if (semanticPalette == SemanticPalette.SoftAccent) { resolvedBg = AccentLight; resolvedFg = Accent; }
                else if (semanticPalette == SemanticPalette.SoftSubtle) { resolvedBg = SurfaceSubtle; resolvedFg = BodyInk; }
                Color fill = hasCustom ? resolvedBg : (soft ? SurfaceSubtle : Accent);
                Color fg = hasCustom ? resolvedFg : (soft ? Accent : Paper);
                if (soft && hoverProgress > 0.005f)
                {
                    fill = Mix(fill, AccentLight, hoverProgress);
                    fg = Mix(fg, Accent, hoverProgress);
                }
                if (fill.A > 0)
                    Surface(g, box, customRadius * scale, fill, Color.Transparent);
                float pad = fill.A > 0 ? side * 0.24f : side * 0.14f;
                var glyphBox = RectangleF.Inflate(box, -pad, -pad);
                if (hoverProgress > 0.005f)
                {
                    float zoom = 1f + 0.09f * hoverProgress;
                    float cx = glyphBox.X + glyphBox.Width * 0.5f;
                    float cy = glyphBox.Y + glyphBox.Height * 0.5f;
                    GraphicsState gs = g.Save();
                    g.TranslateTransform(cx, cy);
                    g.ScaleTransform(zoom, zoom);
                    DrawGlyph(g, glyph, new RectangleF(-glyphBox.Width * 0.5f, -glyphBox.Height * 0.5f, glyphBox.Width, glyphBox.Height), fg);
                    g.Restore(gs);
                }
                else
                {
                    DrawGlyph(g, glyph, glyphBox, fg);
                }

                if (Status != TileStatus.None)
                {
                    float ringD = 10.5f * scale;
                    float innerD = 6.5f * scale;
                    float dx = Math.Min(Width - ringD - 0.5f, box.Right - ringD * 0.65f);
                    float dy = Math.Min(Height - ringD - 0.5f, box.Bottom - ringD * 0.65f);
                    g.FillEllipse(GetCachedBrush(bg), dx, dy, ringD, ringD);
                    Color dotColor = Status == TileStatus.Online
                        ? SuccessDot
                        : (Status == TileStatus.Warning ? Warning : StrokeStrong);
                    float padDot = (ringD - innerD) * 0.5f;
                    g.FillEllipse(GetCachedBrush(dotColor), dx + padDot, dy + padDot, innerD, innerD);
                }
            }
        }

        /// <summary>设置页交互行容器：支持柔和悬停高光与左侧 IconTile 联动微放大。</summary>
        internal sealed class SettingRow : Panel
        {
            private readonly UiTransition hoverTransition;
            private readonly IconTile iconTile;
            private readonly TwoLineText textBlock;
            private bool hovered;
            private int lastChildSurfaceArgb;

            internal SettingRow(IconTile iconTile, TwoLineText textBlock)
            {
                this.iconTile = iconTile;
                this.textBlock = textBlock;
                hoverTransition = new UiTransition(this, 0f, SyncChildSurfaces);
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                BackColor = Paper;
                DoubleBuffered = true;
                ResizeRedraw = true;
            }

            internal void HookHoverChildren(Control root)
            {
                HookRecursiveHover(this, root, SetHovered);
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                base.OnMouseEnter(e);
                SetHovered(true);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (!IsHandleCreated) return;
                Point clientPt = PointToClient(Cursor.Position);
                if (!ClientRectangle.Contains(clientPt)) SetHovered(false);
            }

            private void SetHovered(bool next)
            {
                if (hovered == next) return;
                if (next && IsInsideScrollingViewport(this)) return;
                hovered = next;
                hoverTransition.AnimateTo(next ? 1f : 0f, 150, UiEase.EaseOutCubic);
                SyncChildSurfaces();
            }

            internal Color ActiveSurfaceColor()
            {
                return CurrentRowColor();
            }

            private Color CurrentRowColor()
            {
                float t = hoverTransition != null ? hoverTransition.Value : 0f;
                return Mix(Paper, SurfaceSubtle, 0.72f * t);
            }

            private void SyncChildSurfaces()
            {
                float t = hoverTransition != null ? hoverTransition.Value : 0f;
                Color c = CurrentRowColor();
                Color? surf = t > 0.005f ? (Color?)c : null;
                if (iconTile != null && !iconTile.IsDisposed)
                    iconTile.SetInteractiveHover(t, surf);
                int argb = c.ToArgb();
                if (argb != lastChildSurfaceArgb)
                {
                    lastChildSurfaceArgb = argb;
                    if (textBlock != null && !textBlock.IsDisposed)
                        textBlock.SetSurfaceOverride(surf);
                    Invalidate(true);
                }
                else
                {
                    Invalidate(false);
                }
            }

            protected override void OnVisibleChanged(EventArgs e)
            {
                base.OnVisibleChanged(e);
                if (!Visible && hovered)
                {
                    hovered = false;
                    hoverTransition.SnapTo(0f);
                    SyncChildSurfaces();
                }
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
                FillBg(e.Graphics, e.ClipRectangle, CurrentRowColor());
            }
        }

        internal sealed class Switch : CheckBox
        {
            private readonly UiTransition position;
            private readonly UiTransition hoverTransition;
            private readonly UiTransition pressTransition;
            private bool pressed;
            internal bool ShowStateText = false;
            internal bool Compact = false;

            internal float PositionValue { get { return position.Value; } }

            internal Switch()
            {
                position = new UiTransition(this);
                hoverTransition = new UiTransition(this);
                pressTransition = new UiTransition(this);
                AutoSize = false;
                Cursor = Cursors.Hand;
                Margin = Padding.Empty;
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                    | ControlStyles.SupportsTransparentBackColor, true);
                BackColor = Color.Transparent;
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                if (!position.IsRunning) position.SnapTo(Checked ? 1f : 0f);
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                hoverTransition.AnimateTo(Enabled ? 1f : 0f, 130, UiEase.EaseOutCubic);
                Invalidate();
                base.OnMouseEnter(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                if (pressed)
                {
                    pressed = false;
                    pressTransition.AnimateTo(0f, 160, UiEase.EaseOutCubic);
                }
                hoverTransition.AnimateTo(0f, 130, UiEase.EaseOutCubic);
                Invalidate();
                base.OnMouseLeave(e);
            }

            protected override void OnMouseDown(MouseEventArgs mevent)
            {
                if (mevent.Button == MouseButtons.Left && Enabled)
                {
                    pressed = true;
                    pressTransition.AnimateTo(1f, 75, UiEase.EaseOutCubic);
                    Invalidate();
                }
                base.OnMouseDown(mevent);
            }

            protected override void OnMouseUp(MouseEventArgs mevent)
            {
                if (pressed)
                {
                    pressed = false;
                    pressTransition.AnimateTo(0f, 160, UiEase.EaseOutCubic);
                    Invalidate();
                }
                base.OnMouseUp(mevent);
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                base.OnMouseCaptureChanged(e);
                if (!pressed || Capture) return;
                pressed = false;
                pressTransition.AnimateTo(0f, 160, UiEase.EaseOutCubic);
                Invalidate();
            }

            protected override void OnVisibleChanged(EventArgs e)
            {
                base.OnVisibleChanged(e);
                if (Visible) return;
                pressed = false;
                hoverTransition.SnapTo(0f);
                pressTransition.SnapTo(0f);
            }

            protected override void OnEnabledChanged(EventArgs e)
            {
                base.OnEnabledChanged(e);
                if (!Enabled)
                {
                    pressed = false;
                    hoverTransition.AnimateTo(0f, 130, UiEase.EaseOutCubic);
                    pressTransition.AnimateTo(0f, 160, UiEase.EaseOutCubic);
                }
                Invalidate();
            }

            protected override void OnCheckedChanged(EventArgs e)
            {
                base.OnCheckedChanged(e);
                // Adapted from https://github.com/guanmo-ai/ui-moments (MIT License) — gallery/originals/index.html (Ink Drop Switch spring)
                position.AnimateTo(Checked ? 1f : 0f, 260, UiEase.UiMomentsSpring);
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (Width <= 2 || Height <= 2) return;
                Graphics g = e.Graphics;
                Color parentSurface = ResolveSurface(this, Paper);
                g.Clear(parentSurface);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                float scale = GetDpiScale(this);
                float w = (float)Math.Round((Compact ? 34f : 38f) * scale);
                float h = (float)Math.Round((Compact ? 18f : 20f) * scale);
                float inset = (float)Math.Ceiling(3f * scale);
                float x = Math.Max(inset, Width - w - inset);
                float y = (float)Math.Round((Height - h) / 2f);
                float progress = position.Value;
                float clampedP = Math.Max(0f, Math.Min(1f, progress));
                float hover = Enabled ? hoverTransition.Value : 0f;
                float press = Enabled ? pressTransition.Value : 0f;

                if (ShowStateText && x > 22f * scale)
                {
                    var textRect = new Rectangle(0, 0, (int)Math.Floor(x - 8f * scale), Height);
                    TextRenderer.DrawText(g, Checked ? "开" : "关", LabelFont, textRect, Enabled ? BodyInk : Muted, Color.Transparent,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }

                if (hover > 0.01f && Enabled && !SystemInformation.HighContrast)
                {
                    float glowPad = 2.0f * scale;
                    Color haloCol = Color.FromArgb((int)Math.Round((clampedP > 0.3f ? 28f : 16f) * hover), clampedP > 0.3f ? Accent : BodyInk);
                    Surface(g, new RectangleF(x - glowPad, y - glowPad, w + glowPad * 2f, h + glowPad * 2f),
                        h / 2f + glowPad, haloCol, Color.Transparent);
                }

                Color onFill = Enabled ? Mix(Accent, AccentHover, Math.Max(hover, press * 0.55f)) : AccentBorder;
                Color offFill = Enabled ? Mix(SwitchOffTrack, SwitchOffHover, Math.Max(hover, press * 0.7f)) : DisabledBg;
                Color trackFill = Mix(offFill, onFill, clampedP);
                Color trackBorder = Enabled ? Color.FromArgb(clampedP > 0.5f ? 0 : 28, Ink) : StrokeStrong;
                Surface(g, new RectangleF(x, y, w, h), h / 2f, trackFill, trackBorder, 1f);

                float pad = (float)Math.Round((Compact ? 2.2f : 2.5f) * scale);
                float diameter = h - pad * 2f;
                float flight = Math.Max(0f, 4f * clampedP * (1f - clampedP));
                float lensMorph = Math.Min(1f, flight * 0.95f + press * 0.85f);
                float stretch = (3.4f * press + 3.2f * flight) * scale;
                float thumbW = Math.Min(w - pad * 2f, diameter + Math.Max(0f, stretch));
                float thumbH = diameter + (1.3f * lensMorph) * scale;
                float travel = w - pad * 2f - thumbW;
                float rawX = x + pad + travel * progress;
                float thumbX = Math.Max(x + 1.2f * scale, Math.Min(x + w - 1.2f * scale - thumbW, rawX));
                float thumbY = y + (h - thumbH) * 0.5f;

                if (!SystemInformation.HighContrast)
                {
                    Surface(g, new RectangleF(thumbX, thumbY + 0.9f * scale, thumbW, thumbH),
                        thumbH * 0.5f, Color.FromArgb(Enabled ? 34 : 12, Ink), Color.Transparent);
                }
                // Liquid Glass Switch verb: knob swells into translucent refractive lens while crossing track, then settles crisp ivory
                int knobAlpha = (Enabled && !SystemInformation.HighContrast)
                    ? (int)Math.Round(255f - 78f * lensMorph)
                    : 255;
                Color thumbFill = Enabled ? Color.FromArgb(knobAlpha, Paper) : SurfaceSubtle;
                Color thumbRing = lensMorph > 0.08f
                    ? Color.FromArgb((int)Math.Round(200f * lensMorph + 36f), 255, 254, 250)
                    : Color.FromArgb(24, Ink);
                var thumbRect = new RectangleF(thumbX, thumbY, thumbW, thumbH);
                Surface(g, thumbRect, thumbH * 0.5f, thumbFill, thumbRing, lensMorph > 0.08f ? 1.15f : 1f);
                if (Enabled && !SystemInformation.HighContrast)
                {
                    DrawLiquidGlassOptics(g, thumbRect, thumbH * 0.5f, false, 0.32f + 0.68f * Math.Max(lensMorph, hover * 0.5f), false);
                }

                // ui-moments Ink-Drop micro core bloom inside knob when active
                if (Enabled && clampedP > 0.55f && !SystemInformation.HighContrast)
                {
                    float coreT = (clampedP - 0.55f) / 0.45f;
                    float coreD = Math.Max(2.5f, diameter * 0.28f * coreT);
                    float cx = thumbX + thumbW * 0.5f;
                    float cy = thumbY + thumbH * 0.5f;
                    using (var inkCore = new SolidBrush(Color.FromArgb((int)Math.Round(110f * coreT), Accent)))
                        g.FillEllipse(inkCore, cx - coreD * 0.5f, cy - coreD * 0.5f, coreD, coreD);
                }

                if (Focused && ShowFocusCues)
                {
                    float gap = 2f * scale;
                    FocusOutline(g, new RectangleF(x - gap, y - gap, w + gap * 2f, h + gap * 2f),
                        h / 2f + gap, Accent, 1.25f * scale);
                }
            }
        }

        /// <summary>微边框呼吸圆点状态标签（传入纯色背景消除 GDI ClearType 彩边）。</summary>
        internal sealed class Badge : Label
        {
            private readonly UiTransition toneTransition;
            private PillTone prevTone;
            private PillTone tone;
            internal bool AlignRight;

            internal Badge(string caption, bool positive)
                : this(caption, positive ? PillTone.Success : PillTone.Neutral) { }

            internal Badge(string caption, PillTone tone)
            {
                this.tone = tone;
                this.prevTone = tone;
                this.toneTransition = new UiTransition(this, 1f);
                Text = caption;
                AccessibleName = caption;
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                Font = CaptionFont;
                DoubleBuffered = true;
                ResizeRedraw = true;
            }

            internal void UpdateStatus(string caption, PillTone newTone)
            {
                if (Text == caption && tone == newTone) return;
                Text = caption;
                AccessibleName = caption;
                if (newTone != tone)
                {
                    prevTone = tone;
                    tone = newTone;
                    toneTransition.RestartFrom(0f, 1f, 180, UiEase.EaseOutCubic);
                }
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (Width <= 2 || Height <= 2) return;
                Graphics g = e.Graphics;
                Color parentBg = ResolveSurface(this, Paper);
                g.Clear(parentBg);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                Color fill, border, dotCol, fg;
                GetTagColors(tone, out fill, out border, out dotCol, out fg);
                float mixT = toneTransition.Value;
                if (mixT < 0.999f && prevTone != tone)
                {
                    Color pFill, pBorder, pDot, pFg;
                    GetTagColors(prevTone, out pFill, out pBorder, out pDot, out pFg);
                    fill = Mix(pFill, fill, mixT);
                    border = Mix(pBorder, border, mixT);
                    dotCol = Mix(pDot, dotCol, mixT);
                    fg = Mix(pFg, fg, mixT);
                }

                float scale = Math.Max(1f, g.DpiX / 96f);
                Size textSize = TextRenderer.MeasureText(g, Text, Font, new Size(Width, Height),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                int dotZone = (int)Math.Round(10 * scale);
                int pillW = Math.Max((int)Math.Round(34 * scale), Math.Min(Width - 2, textSize.Width + dotZone + (int)Math.Round(18 * scale)));
                int pillH = Math.Max((int)Math.Round(20 * scale), Math.Min(Height - 2, (int)Math.Round(24 * scale)));
                float boxX = AlignRight ? Math.Max(1f, Width - pillW - 1f) : 1f;
                var box = new RectangleF(boxX, (Height - pillH) / 2f, pillW, pillH);
                DrawStatusPill(g, box, box.Height * 0.5f, Text, Font, fill, border, dotCol, fg,
                    true, tone == PillTone.Success, scale, true, 7.5f, 5.4f, 5f);
            }
        }

        internal sealed class TabEntry
        {
            internal readonly string Title;
            internal readonly Glyph Icon;
            internal TabEntry(string title, Glyph icon = Glyph.None)
            {
                Title = title ?? "";
                Icon = icon;
            }
        }

        /// <summary>共享滑块选项卡条（单条底部滑轨在各标签间物理弹簧飞跃，带图标与悬停高光）。</summary>
        internal sealed class SlidingTabStrip : Control
        {
            private readonly TabEntry[] tabs;
            private readonly UiTransition indicatorX;
            private readonly UiTransition indicatorW;
            private readonly UiTransition travelStretch;
            private Rectangle[] tabBounds;
            private int selectedIndex;
            private int hoveredIndex = -1;
            private bool layoutDirty = true;
            private int lastLayoutHeight = -1;
            private int lastLayoutDpiQ = -1;

            internal event EventHandler SelectedIndexChanged;

            internal SlidingTabStrip(params TabEntry[] entries)
            {
                tabs = entries ?? new TabEntry[0];
                tabBounds = new Rectangle[tabs.Length];
                indicatorX = new UiTransition(this);
                indicatorW = new UiTransition(this);
                travelStretch = new UiTransition(this, 0f);
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                BackColor = Workspace;
                Cursor = Cursors.Hand;
                TabStop = true;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }

            internal int SelectedIndex
            {
                get { return selectedIndex; }
                set { SelectTab(value, false); }
            }

            internal void SelectTab(int index, bool silent = false)
            {
                if (tabs.Length == 0) return;
                int next = Math.Max(0, Math.Min(tabs.Length - 1, index));
                bool changed = selectedIndex != next;
                selectedIndex = next;
                EnsureLayout(null);
                SyncIndicatorToSelection(changed);
                Invalidate();
                if (changed && !silent && SelectedIndexChanged != null)
                    SelectedIndexChanged(this, EventArgs.Empty);
            }

            private void EnsureLayout(Graphics g)
            {
                int dpiQ = g != null ? (int)Math.Round(g.DpiX) : (IsHandleCreated ? (int)Math.Round(GetDpiScale(this) * 96f) : 96);
                if (!layoutDirty && tabBounds.Length == tabs.Length && lastLayoutHeight == Height && lastLayoutDpiQ == dpiQ)
                    return;
                bool ownsG = g == null;
                if (ownsG)
                {
                    if (!IsHandleCreated) return;
                    g = CreateGraphics();
                    dpiQ = (int)Math.Round(g.DpiX);
                }
                try
                {
                    float scale = Math.Max(1f, g.DpiX / 96f);
                    int gap = (int)Math.Round(8 * scale);
                    int x = 0;
                    int h = Math.Max(24, Height);
                    TextFormatFlags mf = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
                    for (int i = 0; i < tabs.Length; i++)
                    {
                        Size tsz = TextRenderer.MeasureText(g, tabs[i].Title, LabelBoldFont, new Size(int.MaxValue, h), mf);
                        int iconW = tabs[i].Icon == Glyph.None ? 0 : (int)Math.Round(15 * scale) + (int)Math.Round(6 * scale);
                        int padX = (int)Math.Round(12 * scale);
                        int itemW = padX * 2 + iconW + tsz.Width;
                        tabBounds[i] = new Rectangle(x, 0, itemW, h);
                        x += itemW + gap;
                    }
                    lastLayoutHeight = Height;
                    lastLayoutDpiQ = dpiQ;
                    layoutDirty = false;
                }
                finally
                {
                    if (ownsG && g != null) g.Dispose();
                }
            }

            private void SyncIndicatorToSelection(bool animate)
            {
                if (selectedIndex < 0 || selectedIndex >= tabBounds.Length) return;
                Rectangle b = tabBounds[selectedIndex];
                if (b.Width <= 0) return;
                float scale = GetDpiScale(this);
                int inset = (int)Math.Round(10 * scale);
                float targetX = b.Left + inset;
                float targetW = Math.Max(18f * scale, b.Width - inset * 2);
                if (!animate || !Visible || !IsHandleCreated)
                {
                    indicatorX.SnapTo(targetX);
                    indicatorW.SnapTo(targetW);
                    travelStretch.SnapTo(0f);
                }
                else
                {
                    indicatorX.AnimateTo(targetX, 245, UiEase.SpringSmooth);
                    indicatorW.AnimateTo(targetW, 245, UiEase.SpringSmooth);
                    travelStretch.RestartFrom(0f, 1f, 245, UiEase.EaseOutCubic);
                }
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                layoutDirty = true;
                EnsureLayout(null);
                SyncIndicatorToSelection(false);
            }

            protected override void OnSizeChanged(EventArgs e)
            {
                base.OnSizeChanged(e);
                layoutDirty = true;
                EnsureLayout(null);
                SyncIndicatorToSelection(false);
            }

            protected override void OnVisibleChanged(EventArgs e)
            {
                base.OnVisibleChanged(e);
                if (!Visible)
                {
                    hoveredIndex = -1;
                    SyncIndicatorToSelection(false);
                }
                else
                {
                    layoutDirty = true;
                    EnsureLayout(null);
                    SyncIndicatorToSelection(false);
                }
            }

            private int HitTestTab(Point pt)
            {
                for (int i = 0; i < tabBounds.Length; i++)
                    if (tabBounds[i].Contains(pt)) return i;
                return -1;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                int hit = HitTestTab(e.Location);
                if (hit != hoveredIndex)
                {
                    hoveredIndex = hit;
                    Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default;
                    Invalidate();
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (hoveredIndex != -1)
                {
                    hoveredIndex = -1;
                    Invalidate();
                }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                int hit = HitTestTab(e.Location);
                if (hit >= 0) SelectTab(hit, false);
            }

            protected override bool IsInputKey(Keys keyData)
            {
                if (keyData == Keys.Left || keyData == Keys.Right) return true;
                return base.IsInputKey(keyData);
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Right && selectedIndex + 1 < tabs.Length)
                {
                    SelectTab(selectedIndex + 1, false);
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.Left && selectedIndex > 0)
                {
                    SelectTab(selectedIndex - 1, false);
                    e.Handled = true;
                }
                base.OnKeyDown(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Color bg = ResolveSurface(this, Workspace);
                g.Clear(bg);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                EnsureLayout(g);
                float scale = Math.Max(1f, g.DpiX / 96f);
                if (indicatorW.Value <= 1f && selectedIndex >= 0 && selectedIndex < tabBounds.Length && tabBounds[selectedIndex].Width > 0)
                    SyncIndicatorToSelection(false);

                // Bottom crisp baseline
                using (var basePen = new Pen(Divider, 1f))
                    g.DrawLine(basePen, 0, Height - 1, Width, Height - 1);

                // Liquid Glass Tabs verb: traveling glass lens pill that glides with spring physics across options
                float barW = indicatorW.Value;
                float stretchT = travelStretch.Value;
                float flightWave = (float)Math.Sin(Math.PI * Math.Max(0f, Math.Min(1f, stretchT)));
                RectangleF lensRect = RectangleF.Empty;
                bool onPaperCard = bg.ToArgb() == Paper.ToArgb();
                Color lensFill = (CurrentMode == UiDesignMode.CodexInset && !onPaperCard) ? Paper : Mix(bg, AccentLight, onPaperCard ? 0.92f : 0.78f);
                Color lensBorder = (CurrentMode == UiDesignMode.CodexInset && !onPaperCard) ? StrokeStrong : AccentBorder;
                if (barW > 1f)
                {
                    float insetPad = 10f * scale;
                    float extraStretch = flightWave * (6f * scale);
                    float lx = indicatorX.Value - insetPad + 2f - extraStretch * 0.5f;
                    float lw = barW + insetPad * 2f - 4f + extraStretch;
                    float lh = Math.Max(20f * scale, Height - 8f * scale);
                    lensRect = new RectangleF(lx, 2.5f * scale, lw, lh);
                    if (!SystemInformation.HighContrast)
                    {
                        var shR = new RectangleF(lensRect.X + 0.5f, lensRect.Y + 1.2f * scale, lensRect.Width - 1f, lensRect.Height);
                        Surface(g, shR, 8f * scale, Color.FromArgb(18, Ink), Color.Transparent);
                    }
                    Surface(g, lensRect, 8f * scale, lensFill, lensBorder, 1f);
                    DrawLiquidGlassOptics(g, lensRect, 8f * scale, false, 0.65f + 0.35f * flightWave, false);
                }

                for (int i = 0; i < tabs.Length; i++)
                {
                    Rectangle itemRect = tabBounds[i];
                    bool active = i == selectedIndex;
                    bool hot = i == hoveredIndex;
                    Color itemBg = active ? lensFill : bg;
                    if (!active && hot)
                    {
                        itemBg = Mix(bg, SurfaceSubtle, 0.9f);
                        var pillRect = new RectangleF(itemRect.X + 2f, itemRect.Y + 3f * scale, itemRect.Width - 4f, itemRect.Height - 9f * scale);
                        Surface(g, pillRect, 8f * scale, itemBg, Color.Transparent);
                    }

                    Color fg = active ? (onPaperCard ? AccentHover : Accent) : (hot ? BodyInk : Muted);
                    Font drawFont = active ? LabelBoldFont : LabelFont;

                    int contentX = itemRect.X + (int)Math.Round(12 * scale);
                    int textY = 0;
                    int contentH = Math.Max(16, itemRect.Height - (int)Math.Round(4 * scale));
                    if (tabs[i].Icon != Glyph.None)
                    {
                        float icoDim = (float)Math.Round(14.5f * scale);
                        DrawGlyph(g, tabs[i].Icon, new RectangleF(contentX, (contentH - icoDim) * 0.5f, icoDim, icoDim), fg);
                        contentX += (int)Math.Round(icoDim + 6f * scale);
                    }
                    var txtRect = new Rectangle(contentX, textY, Math.Max(8, itemRect.Right - contentX - (int)Math.Round(8 * scale)), contentH);
                    TextRenderer.DrawText(g, tabs[i].Title, drawFont, txtRect, fg, Color.Transparent,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }

                // Refined obsidian accent notch beneath the traveling glass lens
                if (barW > 1f)
                {
                    float barH = Math.Max(2.2f, 2.5f * scale);
                    float extraStretch = flightWave * (5f * scale);
                    float drawW = Math.Max(14f * scale, barW * 0.72f + extraStretch);
                    float drawX = indicatorX.Value + (barW - drawW) * 0.5f;
                    var barRect = new RectangleF(drawX, Height - barH - 0.5f, drawW, barH);
                    Surface(g, barRect, barH * 0.5f, Accent, Color.Transparent);
                }
            }
        }

        internal sealed class StatusBanner : Control
        {
            private readonly UiTransition toneTransition;
            private string messageText;
            private PillTone prevTone = PillTone.Info;
            private PillTone tone = PillTone.Info;

            internal StatusBanner(string initial)
            {
                toneTransition = new UiTransition(this, 1f);
                messageText = initial ?? "";
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                TabStop = false;
                BackColor = Workspace;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }

            internal string Message { get { return messageText; } }
            internal event EventHandler MessageUpdated;

            internal void Set(string message, PillTone newTone = PillTone.Info)
            {
                messageText = message ?? "";
                if (newTone != tone)
                {
                    prevTone = tone;
                    tone = newTone;
                    toneTransition.RestartFrom(0f, 1f, 200, UiEase.EaseOutExpo);
                }
                else
                {
                    tone = newTone;
                }
                AccessibleName = messageText;
                Invalidate();
                EventHandler handler = MessageUpdated;
                if (handler != null) handler(this, EventArgs.Empty);
            }

            private static void GetTonePalette(PillTone which, out Color bg, out Color border, out Color dotColor, out Color textColor)
            {
                GetTagColors(which, out bg, out border, out dotColor, out textColor);
                if (which == PillTone.Info)
                    textColor = BodyInk;
                else if (which == PillTone.Neutral)
                {
                    dotColor = Accent;
                    textColor = BodyInk;
                }
            }

            protected override void OnPaintBackground(PaintEventArgs e)
            {
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (Width <= 2 || Height <= 2) return;
                Graphics g = e.Graphics;
                Color parentBg = ResolveSurface(this, Workspace);
                g.Clear(parentBg);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                float scale = Math.Max(1f, g.DpiX / 96f);
                Color bg, border, dotColor, textColor;
                GetTonePalette(tone, out bg, out border, out dotColor, out textColor);
                float mixT = toneTransition.Value;
                if (mixT < 0.999f && prevTone != tone)
                {
                    Color prevBg, prevBorder, prevDot, prevText;
                    GetTonePalette(prevTone, out prevBg, out prevBorder, out prevDot, out prevText);
                    bg = Mix(prevBg, bg, mixT);
                    border = Mix(prevBorder, border, mixT);
                    dotColor = Mix(prevDot, dotColor, mixT);
                    textColor = Mix(prevText, textColor, mixT);
                }

                if (SystemInformation.HighContrast)
                {
                    bg = SystemColors.Window;
                    border = SystemColors.WindowFrame;
                    dotColor = textColor = SystemColors.WindowText;
                }
                Surface(g, new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), 8f * scale, bg, border);
                Glyph marker = tone == PillTone.Success ? Glyph.Check :
                    tone == PillTone.Warning || tone == PillTone.Alert ? Glyph.WarningMark : Glyph.Info;
                float iconSize = (float)Math.Round(16f * scale);
                DrawGlyph(g, marker, new RectangleF(12f * scale, (Height - iconSize) / 2f, iconSize, iconSize), dotColor);

                int leftPad = (int)Math.Round(36 * scale);
                int rightPad = (int)Math.Round(14 * scale);
                var textRect = new Rectangle(leftPad, 0, Math.Max(16, Width - leftPad - rightPad), Height);
                TextRenderer.DrawText(g, messageText, SmallFont, textRect, textColor, bg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
                    | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }
        }

        private static void DrawWindowGlyph(Graphics g, Glyph icon, Rectangle bounds, Color color)
        {
            int side = (int)Math.Round(bounds.Width * 0.65f);
            int stroke = Math.Max(1, (int)Math.Round(bounds.Width / 13f));
            int x = bounds.Left + (bounds.Width - side) / 2;
            int y = bounds.Top + (bounds.Height - side) / 2;
            GraphicsState state = g.Save();
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.None;
            using (var ink = new SolidBrush(color))
            {
                if (icon == Glyph.Minus)
                {
                    g.FillRectangle(ink, x, y + (side - stroke) / 2, side, stroke);
                }
                else if (icon == Glyph.Maximize)
                {
                    FillPixelFrame(g, ink, new Rectangle(x, y, side, side), stroke);
                }
                else
                {
                    int shift = Math.Max(stroke + 1, side / 4);
                    int face = side - shift;
                    g.FillRectangle(ink, x + shift, y, face, stroke);
                    g.FillRectangle(ink, x + side - stroke, y + stroke, stroke, Math.Max(1, face - stroke));
                    g.FillRectangle(ink, x + shift, y + stroke, stroke, shift - stroke);
                    g.FillRectangle(ink, x + face, y + face - stroke, shift, stroke);
                    FillPixelFrame(g, ink, new Rectangle(x, y + shift, face, face), stroke);
                }
            }
            g.Restore(state);
        }

        private static void FillPixelFrame(Graphics g, Brush ink, Rectangle box, int stroke)
        {
            g.FillRectangle(ink, box.Left, box.Top, box.Width, stroke);
            g.FillRectangle(ink, box.Left, box.Bottom - stroke, box.Width, stroke);
            g.FillRectangle(ink, box.Left, box.Top + stroke, stroke, box.Height - stroke * 2);
            g.FillRectangle(ink, box.Right - stroke, box.Top + stroke, stroke, box.Height - stroke * 2);
        }

        internal static void DrawGlyph(Graphics g, Glyph icon, RectangleF area, Color color)
        {
            if (icon == Glyph.None || area.Width < 2f || area.Height < 2f) return;
            int dim = (int)Math.Round(Math.Min(area.Width, area.Height));
            int x = (int)Math.Round(area.X + (area.Width - dim) * 0.5f);
            int y = (int)Math.Round(area.Y + (area.Height - dim) * 0.5f);
            if (dim >= 8 && (icon == Glyph.Minus || icon == Glyph.Maximize || icon == Glyph.Restore))
            {
                DrawWindowGlyph(g, icon, new Rectangle(x, y, dim, dim), color);
                return;
            }

            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            float unit = dim / 24f;
            g.TranslateTransform(x, y);
            g.ScaleTransform(unit, unit);
            float strokeW = Math.Max(1.8f, 1.5f / unit);
            using (var p = new Pen(color, strokeW) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var fill = new SolidBrush(color))
            {
                switch (icon)
                {
                    case Glyph.Devices:
                        using (var mon = Round(new RectangleF(2.5f, 4.5f, 12.5f, 9.5f), 1.6f))
                            g.DrawPath(p, mon);
                        g.DrawLine(p, 5.8f, 18.2f, 11.8f, 18.2f);
                        g.DrawLine(p, 8.8f, 14f, 8.8f, 18.2f);
                        using (var phone = Round(new RectangleF(17.2f, 9.5f, 4.4f, 9.2f), 1.2f))
                            g.DrawPath(p, phone);
                        break;
                    case Glyph.AllDevices:
                        for (int row = 0; row < 2; row++)
                        {
                            for (int col = 0; col < 2; col++)
                            {
                                using (var tile = Round(new RectangleF(3.8f + col * 9.6f, 3.8f + row * 9.6f, 6.8f, 6.8f), 1.4f))
                                    g.DrawPath(p, tile);
                            }
                        }
                        break;
                    case Glyph.WindowsTile:
                        using (var r1 = Round(new RectangleF(4f, 4f, 7f, 7f), 1.3f)) g.FillPath(fill, r1);
                        using (var r2 = Round(new RectangleF(13f, 4f, 7f, 7f), 1.3f)) g.FillPath(fill, r2);
                        using (var r3 = Round(new RectangleF(4f, 13f, 7f, 7f), 1.3f)) g.FillPath(fill, r3);
                        using (var r4 = Round(new RectangleF(13f, 13f, 7f, 7f), 1.3f)) g.FillPath(fill, r4);
                        break;
                    case Glyph.Desktop:
                        using (var screen = Round(new RectangleF(3f, 4.2f, 18f, 12.2f), 2f))
                            g.DrawPath(p, screen);
                        g.DrawLine(p, 12f, 16.4f, 12f, 19.8f);
                        g.DrawLine(p, 7.5f, 19.8f, 16.5f, 19.8f);
                        break;
                    case Glyph.Assist:
                        using (var screen = Round(new RectangleF(3.2f, 4.5f, 17.6f, 12.8f), 2f))
                            g.DrawPath(p, screen);
                        g.DrawLine(p, 8f, 20.4f, 16f, 20.4f);
                        g.DrawLine(p, 8f, 13.4f, 15.7f, 8.2f);
                        g.DrawLines(p, new[] { new PointF(11.7f, 8.2f), new PointF(15.7f, 8.2f), new PointF(15.7f, 12.2f) });
                        break;
                    case Glyph.Star:
                        var star = new PointF[10];
                        for (int i = 0; i < star.Length; i++)
                        {
                            double angle = -Math.PI / 2 + i * Math.PI / 5;
                            float radius = i % 2 == 0 ? 8.8f : 4.3f;
                            star[i] = new PointF(12f + radius * (float)Math.Cos(angle), 12.6f + radius * (float)Math.Sin(angle));
                        }
                        if (color == Accent) g.FillPolygon(fill, star);
                        g.DrawPolygon(p, star);
                        break;
                    case Glyph.Link:
                        g.DrawLines(p, new[] { new PointF(4f, 8f), new PointF(19.5f, 8f), new PointF(15.5f, 4.2f) });
                        g.DrawLine(p, 19.5f, 8f, 15.5f, 11.8f);
                        g.DrawLines(p, new[] { new PointF(20f, 16f), new PointF(4.5f, 16f), new PointF(8.5f, 12.2f) });
                        g.DrawLine(p, 4.5f, 16f, 8.5f, 19.8f);
                        break;
                    case Glyph.Gear:
                        g.DrawEllipse(p, 6.2f, 6.2f, 11.6f, 11.6f);
                        g.DrawEllipse(p, 9.6f, 9.6f, 4.8f, 4.8f);
                        for (int i = 0; i < 6; i++)
                        {
                            double a = i * Math.PI / 3;
                            g.DrawLine(p, 12f + (float)(6.2 * Math.Cos(a)), 12f + (float)(6.2 * Math.Sin(a)),
                                12f + (float)(8.8 * Math.Cos(a)), 12f + (float)(8.8 * Math.Sin(a)));
                        }
                        break;
                    case Glyph.Help:
                        g.DrawEllipse(p, 3.5f, 3.5f, 17f, 17f);
                        g.DrawArc(p, 9.2f, 7.2f, 5.6f, 5.2f, 190, 220);
                        g.DrawLine(p, 12f, 12.8f, 12f, 14.3f);
                        g.FillEllipse(fill, 10.9f, 16.5f, 2.2f, 2.2f);
                        break;
                    case Glyph.Info:
                        g.DrawEllipse(p, 3.5f, 3.5f, 17f, 17f);
                        g.FillEllipse(fill, 10.9f, 7.3f, 2.2f, 2.2f);
                        g.DrawLine(p, 12f, 11.2f, 12f, 16.5f);
                        break;
                    case Glyph.InfoMark:
                        g.FillEllipse(fill, 10.4f, 4.6f, 3.2f, 3.2f);
                        using (var boldPen = new Pen(color, Math.Max(2.6f, strokeW * 1.25f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawLine(boldPen, 12f, 10.5f, 12f, 18.6f);
                        break;
                    case Glyph.Refresh:
                        g.DrawArc(p, 4.2f, 4.2f, 15.6f, 15.6f, -35, 295);
                        g.DrawLines(p, new[] { new PointF(19.8f, 4f), new PointF(19.8f, 9.8f), new PointF(14.2f, 9.8f) });
                        break;
                    case Glyph.Folder:
                        g.DrawPolygon(p, new[] { new PointF(3.2f, 6.2f), new PointF(9.6f, 6.2f), new PointF(11.8f, 8.6f), new PointF(20.8f, 8.6f), new PointF(20.8f, 18.6f), new PointF(3.2f, 18.6f) });
                        break;
                    case Glyph.Arrow:
                        g.DrawLine(p, 4.5f, 12f, 19.5f, 12f);
                        g.DrawLines(p, new[] { new PointF(14f, 6.5f), new PointF(19.5f, 12f), new PointF(14f, 17.5f) });
                        break;
                    case Glyph.ChevronRight:
                        g.DrawLines(p, new[] { new PointF(9.2f, 6.2f), new PointF(15f, 12f), new PointF(9.2f, 17.8f) });
                        break;
                    case Glyph.ChevronLeft:
                        g.DrawLines(p, new[] { new PointF(14.8f, 6.2f), new PointF(9f, 12f), new PointF(14.8f, 17.8f) });
                        break;
                    case Glyph.Edit:
                        g.DrawLine(p, 15.2f, 4.8f, 19.2f, 8.8f);
                        g.DrawPolygon(p, new[] { new PointF(5f, 19f), new PointF(5.6f, 14.6f), new PointF(15.2f, 4.8f), new PointF(19.2f, 8.8f), new PointF(9.4f, 18.4f) });
                        break;
                    case Glyph.ChevronDown:
                        g.DrawLines(p, new[] { new PointF(6.2f, 9.2f), new PointF(12f, 15f), new PointF(17.8f, 9.2f) });
                        break;
                    case Glyph.ChevronUp:
                        g.DrawLines(p, new[] { new PointF(6.2f, 14.8f), new PointF(12f, 9f), new PointF(17.8f, 14.8f) });
                        break;
                    case Glyph.Plus:
                        g.DrawLine(p, 5.2f, 12f, 18.8f, 12f);
                        g.DrawLine(p, 12f, 5.2f, 12f, 18.8f);
                        break;
                    case Glyph.Pin:
                        g.DrawPolygon(p, new[] { new PointF(8f, 4f), new PointF(16f, 4f), new PointF(15f, 9f),
                            new PointF(18f, 13.2f), new PointF(6f, 13.2f), new PointF(9f, 9f) });
                        g.DrawLine(p, 12f, 13.2f, 12f, 20.5f);
                        break;
                    case Glyph.Lock:
                        using (var body = Round(new RectangleF(5.2f, 10.6f, 13.6f, 9.4f), 2f))
                            g.DrawPath(p, body);
                        g.DrawArc(p, 8.2f, 4.4f, 7.6f, 9f, 180, 180);
                        g.DrawLine(p, 12f, 14f, 12f, 16.8f);
                        break;
                    case Glyph.Minus:
                        g.DrawLine(p, 5f, 12f, 19f, 12f);
                        break;
                    case Glyph.Maximize:
                        g.DrawRectangle(p, 5.2f, 5.2f, 13.6f, 13.6f);
                        break;
                    case Glyph.Restore:
                        g.DrawRectangle(p, 4.8f, 8.2f, 11f, 11f);
                        g.DrawLines(p, new[] { new PointF(8.2f, 8.2f), new PointF(8.2f, 4.8f), new PointF(19.2f, 4.8f), new PointF(19.2f, 15.8f), new PointF(15.8f, 15.8f) });
                        break;
                    case Glyph.Close:
                        g.DrawLine(p, 6.2f, 6.2f, 17.8f, 17.8f);
                        g.DrawLine(p, 6.2f, 17.8f, 17.8f, 6.2f);
                        break;
                    case Glyph.Shield:
                        g.DrawPolygon(p, new[] { new PointF(12f, 3.4f), new PointF(19.6f, 6.6f), new PointF(18.6f, 14f), new PointF(12f, 20.6f), new PointF(5.4f, 14f), new PointF(4.4f, 6.6f) });
                        g.DrawLines(p, new[] { new PointF(8.8f, 12f), new PointF(11.1f, 14.3f), new PointF(15.5f, 9.6f) });
                        break;
                    case Glyph.Bolt:
                        g.DrawPolygon(p, new[] { new PointF(13f, 3f), new PointF(5.8f, 13.2f), new PointF(11.6f, 13.2f), new PointF(10.8f, 21f), new PointF(18.2f, 10.8f), new PointF(12.4f, 10.8f) });
                        break;
                    case Glyph.Copy:
                        using (var front = Round(new RectangleF(8.8f, 8.8f, 11f, 11f), 1.6f))
                            g.DrawPath(p, front);
                        g.DrawLines(p, new[] { new PointF(6f, 15f), new PointF(4.2f, 15f), new PointF(4.2f, 4.2f), new PointF(15f, 4.2f), new PointF(15f, 6f) });
                        break;
                    case Glyph.Image:
                        using (var frame = Round(new RectangleF(3.2f, 5f, 17.6f, 14f), 1.8f))
                            g.DrawPath(p, frame);
                        g.FillEllipse(fill, 7.2f, 8.2f, 2.6f, 2.6f);
                        g.DrawLines(p, new[] { new PointF(4.5f, 17f), new PointF(9.2f, 12.2f), new PointF(13f, 15.2f), new PointF(16f, 11.4f), new PointF(19.6f, 17f) });
                        break;
                    case Glyph.Eye:
                        using (var eye = new GraphicsPath())
                        {
                            eye.AddBezier(3f, 12f, 7.5f, 5.8f, 16.5f, 5.8f, 21f, 12f);
                            eye.AddBezier(21f, 12f, 16.5f, 18.2f, 7.5f, 18.2f, 3f, 12f);
                            g.DrawPath(p, eye);
                        }
                        g.FillEllipse(fill, 9.6f, 9.6f, 4.8f, 4.8f);
                        break;
                    case Glyph.EyeOff:
                        g.DrawBezier(p, 11.2f, 7.3f, 15f, 6.5f, 19f, 9.2f, 21f, 12f);
                        g.DrawBezier(p, 21f, 12f, 20.3f, 13.1f, 19.6f, 13.7f, 18.6f, 14.5f);
                        g.DrawBezier(p, 5.5f, 9.5f, 4.5f, 10.1f, 3.6f, 11.1f, 3f, 12f);
                        g.DrawBezier(p, 3f, 12f, 5.2f, 15.5f, 9.8f, 17.7f, 13.4f, 16.6f);
                        g.DrawLine(p, 4.2f, 4.2f, 19.8f, 19.8f);
                        break;
                    case Glyph.Check:
                        g.DrawLines(p, new[] { new PointF(5.2f, 12.5f), new PointF(10f, 17.2f), new PointF(18.8f, 7.2f) });
                        break;
                    case Glyph.Bell:
                        g.DrawArc(p, 6.2f, 4.2f, 11.6f, 12.2f, 180, 180);
                        g.DrawLine(p, 6.2f, 10.3f, 5.2f, 16.2f);
                        g.DrawLine(p, 17.8f, 10.3f, 18.8f, 16.2f);
                        g.DrawLine(p, 3.8f, 16.2f, 20.2f, 16.2f);
                        g.DrawArc(p, 9.8f, 16.8f, 4.4f, 3.2f, 0, 180);
                        break;
                    case Glyph.Menu:
                        g.DrawLine(p, 4.5f, 7f, 19.5f, 7f);
                        g.DrawLine(p, 4.5f, 12f, 19.5f, 12f);
                        g.DrawLine(p, 4.5f, 17f, 19.5f, 17f);
                        break;
                    case Glyph.Terminal:
                        using (var term = Round(new RectangleF(3.2f, 4.8f, 17.6f, 14.4f), 1.8f))
                            g.DrawPath(p, term);
                        g.DrawLines(p, new[] { new PointF(7f, 9.5f), new PointF(10.5f, 12.3f), new PointF(7f, 15.2f) });
                        g.DrawLine(p, 12.5f, 15.2f, 17f, 15.2f);
                        break;
                    case Glyph.Network:
                        g.DrawLines(p, new[] { new PointF(5.7f, 16.2f), new PointF(12f, 7f), new PointF(18.3f, 16.2f) });
                        g.FillEllipse(fill, 9.35f, 4.35f, 5.3f, 5.3f);
                        g.FillEllipse(fill, 3.05f, 13.55f, 5.3f, 5.3f);
                        g.FillEllipse(fill, 15.65f, 13.55f, 5.3f, 5.3f);
                        break;
                    case Glyph.WarningMark:
                        g.DrawPolygon(p, new[] { new PointF(12f, 3.7f), new PointF(20.6f, 19.6f), new PointF(3.4f, 19.6f) });
                        g.DrawLine(p, 12f, 9f, 12f, 13.1f);
                        g.FillEllipse(fill, 10.9f, 15.2f, 2.2f, 2.2f);
                        break;
                    case Glyph.MoreDots:
                        g.FillEllipse(fill, 10.2f, 4.5f, 3.6f, 3.6f);
                        g.FillEllipse(fill, 10.2f, 10.2f, 3.6f, 3.6f);
                        g.FillEllipse(fill, 10.2f, 15.9f, 3.6f, 3.6f);
                        break;
                    case Glyph.Keypad:
                        using (var pad = Round(new RectangleF(5.4f, 3.4f, 13.2f, 17.2f), 2.2f))
                            g.DrawPath(p, pad);
                        for (int row = 0; row < 3; row++)
                            for (int col = 0; col < 2; col++)
                                g.FillEllipse(fill, 8f + col * 5.5f, 6.9f + row * 4f, 2.4f, 2.4f);
                        break;
                    case Glyph.Activity:
                        g.DrawLines(p, new[] { new PointF(3.4f, 12.5f), new PointF(7.8f, 12.5f), new PointF(10.8f, 5.4f),
                            new PointF(14f, 18.6f), new PointF(16.8f, 12.5f), new PointF(20.6f, 12.5f) });
                        break;
                    case Glyph.Sliders:
                        g.DrawLine(p, 3.5f, 8f, 7f, 8f);
                        g.DrawLine(p, 12f, 8f, 20.5f, 8f);
                        g.DrawEllipse(p, 7f, 5.5f, 5f, 5f);
                        g.DrawLine(p, 3.5f, 16f, 12f, 16f);
                        g.DrawLine(p, 17f, 16f, 20.5f, 16f);
                        g.DrawEllipse(p, 12f, 13.5f, 5f, 5f);
                        break;
                    case Glyph.Mouse:
                        using (var mouse = Round(new RectangleF(6.4f, 3.6f, 11.2f, 16.8f), 5.4f))
                            g.DrawPath(p, mouse);
                        g.DrawLine(p, 12f, 7f, 12f, 10.2f);
                        break;
                    case Glyph.Volume:
                    case Glyph.VolumeOff:
                        g.DrawPolygon(p, new[] { new PointF(3.6f, 9.2f), new PointF(7.4f, 9.2f), new PointF(12.2f, 5.1f),
                            new PointF(12.2f, 18.9f), new PointF(7.4f, 14.8f), new PointF(3.6f, 14.8f) });
                        if (icon == Glyph.Volume) g.DrawArc(p, 10f, 5.8f, 10.1f, 12.4f, -58f, 116f);
                        else
                        {
                            g.DrawLine(p, 15.4f, 9.6f, 20.3f, 14.4f);
                            g.DrawLine(p, 15.4f, 14.4f, 20.3f, 9.6f);
                        }
                        break;
                    case Glyph.Expand:
                        g.DrawLines(p, new[] { new PointF(4.6f, 9.2f), new PointF(4.6f, 4.6f), new PointF(9.2f, 4.6f) });
                        g.DrawLines(p, new[] { new PointF(14.8f, 4.6f), new PointF(19.4f, 4.6f), new PointF(19.4f, 9.2f) });
                        g.DrawLines(p, new[] { new PointF(4.6f, 14.8f), new PointF(4.6f, 19.4f), new PointF(9.2f, 19.4f) });
                        g.DrawLines(p, new[] { new PointF(14.8f, 19.4f), new PointF(19.4f, 19.4f), new PointF(19.4f, 14.8f) });
                        break;
                    case Glyph.SwitchDisplay:
                        using (var frontScreen = Round(new RectangleF(3.6f, 8.3f, 13.3f, 10.8f), 1.8f))
                            g.DrawPath(p, frontScreen);
                        g.DrawLines(p, new[] { new PointF(7.5f, 5f), new PointF(20.4f, 5f), new PointF(20.4f, 15.1f) });
                        break;
                    case Glyph.Keyboard:
                        using (var keys = Round(new RectangleF(3.1f, 6f, 17.8f, 12f), 2f))
                            g.DrawPath(p, keys);
                        for (int col = 0; col < 3; col++) g.FillEllipse(fill, 6.4f + col * 4.3f, 8.9f, 2.5f, 2.5f);
                        g.DrawLine(p, 7.6f, 14.2f, 16.4f, 14.2f);
                        break;
                    case Glyph.Camera:
                        using (var camera = Round(new RectangleF(3.4f, 6.8f, 17.2f, 12f), 2f))
                            g.DrawPath(p, camera);
                        g.DrawLine(p, 9f, 4.6f, 15f, 4.6f);
                        g.DrawEllipse(p, 9f, 9.7f, 6f, 6f);
                        break;
                    case Glyph.Mic:
                        using (var mic = Round(new RectangleF(8.7f, 3.6f, 6.6f, 10.7f), 3.3f))
                            g.DrawPath(p, mic);
                        g.DrawArc(p, 5.7f, 6.7f, 12.6f, 11.3f, 0f, 180f);
                        g.DrawLine(p, 12f, 18f, 12f, 20.6f);
                        break;
                    case Glyph.Window:
                        using (var window = Round(new RectangleF(3.4f, 4.6f, 17.2f, 14.8f), 2f))
                            g.DrawPath(p, window);
                        g.DrawLine(p, 3.7f, 9f, 20.3f, 9f);
                        break;
                    case Glyph.Clipboard:
                        using (var sheet = Round(new RectangleF(5.4f, 5.7f, 13.2f, 14.4f), 1.8f))
                            g.DrawPath(p, sheet);
                        using (var clip = Round(new RectangleF(8.7f, 3.3f, 6.6f, 3.7f), 1.4f))
                            g.FillPath(fill, clip);
                        g.DrawLine(p, 9f, 12f, 15f, 12f);
                        g.DrawLine(p, 9f, 15.6f, 14f, 15.6f);
                        break;
                    case Glyph.Exit:
                        g.DrawLines(p, new[] { new PointF(12.5f, 4.3f), new PointF(4.3f, 4.3f), new PointF(4.3f, 19.7f), new PointF(12.5f, 19.7f) });
                        g.DrawLine(p, 9.5f, 12f, 20.3f, 12f);
                        g.DrawLines(p, new[] { new PointF(16.5f, 8.2f), new PointF(20.3f, 12f), new PointF(16.5f, 15.8f) });
                        break;
                    case Glyph.Search:
                        g.DrawEllipse(p, 4f, 4f, 11.8f, 11.8f);
                        g.DrawLine(p, 14.3f, 14.3f, 20.1f, 20.1f);
                        break;
                    case Glyph.Trash:
                        g.DrawLine(p, 4.4f, 6.6f, 19.6f, 6.6f);
                        g.DrawLine(p, 9.5f, 4.2f, 14.5f, 4.2f);
                        using (var bin = Round(new RectangleF(6.6f, 6.6f, 10.8f, 13.2f), 1.4f))
                            g.DrawPath(p, bin);
                        g.DrawLine(p, 10.2f, 10f, 10.2f, 16.4f);
                        g.DrawLine(p, 13.8f, 10f, 13.8f, 16.4f);
                        break;
                    case Glyph.BentoGrid:
                        for (int row = 0; row < 2; row++)
                            for (int col = 0; col < 2; col++)
                                using (var cell = Round(new RectangleF(4f + col * 9.2f, 4f + row * 9.2f, 6.8f, 6.8f), 2f))
                                    g.FillPath(fill, cell);
                        break;
                    case Glyph.StarFilled:
                    {
                        var fstar = new PointF[10];
                        for (int i = 0; i < fstar.Length; i++)
                        {
                            double ang = -Math.PI / 2 + i * Math.PI / 5;
                            float rad = i % 2 == 0 ? 8.8f : 4.3f;
                            fstar[i] = new PointF(12f + rad * (float)Math.Cos(ang), 12.6f + rad * (float)Math.Sin(ang));
                        }
                        g.FillPolygon(fill, fstar);
                        g.DrawPolygon(p, fstar);
                        break;
                    }
                    case Glyph.Power:
                        g.DrawArc(p, 4.4f, 5.2f, 15.2f, 15.2f, -52f, 284f);
                        g.DrawLine(p, 12f, 3.4f, 12f, 11.4f);
                        break;
                    case Glyph.Sun:
                        g.DrawEllipse(p, 7.6f, 7.6f, 8.8f, 8.8f);
                        for (int i = 0; i < 8; i++)
                        {
                            double ang = i * Math.PI / 4;
                            g.DrawLine(p, 12f + 6.8f * (float)Math.Cos(ang), 12f + 6.8f * (float)Math.Sin(ang),
                                12f + 9.4f * (float)Math.Cos(ang), 12f + 9.4f * (float)Math.Sin(ang));
                        }
                        break;
                    case Glyph.Dimmer:
                        g.DrawEllipse(p, 4f, 4f, 16f, 16f);
                        using (var clipHalf = new GraphicsPath())
                        {
                            clipHalf.AddArc(4f, 4f, 16f, 16f, -90f, 180f);
                            clipHalf.CloseFigure();
                            g.FillPath(fill, clipHalf);
                        }
                        break;
                    case Glyph.Tray:
                        g.DrawLines(p, new[] { new PointF(4f, 13.5f), new PointF(4f, 19.2f), new PointF(20f, 19.2f), new PointF(20f, 13.5f) });
                        g.DrawLine(p, 12f, 4.4f, 12f, 14.4f);
                        g.DrawLines(p, new[] { new PointF(8.4f, 10.8f), new PointF(12f, 14.4f), new PointF(15.6f, 10.8f) });
                        break;
                    case Glyph.History:
                        g.DrawArc(p, 4.2f, 4.2f, 15.6f, 15.6f, 145f, 265f);
                        g.DrawLines(p, new[] { new PointF(4.2f, 5.2f), new PointF(4.2f, 9.8f), new PointF(8.8f, 9.8f) });
                        g.DrawLines(p, new[] { new PointF(12f, 7.6f), new PointF(12f, 12.2f), new PointF(15.2f, 14f) });
                        break;
                    case Glyph.CloudDownload:
                        g.DrawArc(p, 4.2f, 8.6f, 6.2f, 6.2f, 90f, 160f);
                        g.DrawArc(p, 7.2f, 4.4f, 8.6f, 8.2f, 195f, 165f);
                        g.DrawArc(p, 14.2f, 8.2f, 5.8f, 6.6f, -70f, 160f);
                        g.DrawLine(p, 7.3f, 14.8f, 8.8f, 14.8f);
                        g.DrawLine(p, 15.2f, 14.8f, 17f, 14.8f);
                        g.DrawLine(p, 12f, 11.4f, 12f, 19.8f);
                        g.DrawLines(p, new[] { new PointF(9.2f, 17f), new PointF(12f, 19.8f), new PointF(14.8f, 17f) });
                        break;
                    case Glyph.Compass:
                        g.DrawEllipse(p, 3.6f, 3.6f, 16.8f, 16.8f);
                        g.DrawPolygon(p, new[] { new PointF(15.4f, 8.6f), new PointF(10.6f, 10.6f), new PointF(8.6f, 15.4f), new PointF(13.4f, 13.4f) });
                        g.FillEllipse(fill, 11.1f, 11.1f, 1.8f, 1.8f);
                        break;
                    case Glyph.Layers:
                        g.DrawPolygon(p, new[] { new PointF(12f, 3.6f), new PointF(20.2f, 8.2f), new PointF(12f, 12.8f), new PointF(3.8f, 8.2f) });
                        g.DrawLines(p, new[] { new PointF(3.8f, 12.2f), new PointF(12f, 16.8f), new PointF(20.2f, 12.2f) });
                        g.DrawLines(p, new[] { new PointF(3.8f, 16.2f), new PointF(12f, 20.8f), new PointF(20.2f, 16.2f) });
                        break;
                    case Glyph.Cpu:
                        using (var chip = Round(new RectangleF(6.2f, 6.2f, 11.6f, 11.6f), 1.6f))
                            g.DrawPath(p, chip);
                        using (var core = Round(new RectangleF(9.4f, 9.4f, 5.2f, 5.2f), 0.8f))
                            g.DrawPath(p, core);
                        g.DrawLine(p, 9.5f, 3.4f, 9.5f, 6f);
                        g.DrawLine(p, 14.5f, 3.4f, 14.5f, 6f);
                        g.DrawLine(p, 9.5f, 18f, 9.5f, 20.6f);
                        g.DrawLine(p, 14.5f, 18f, 14.5f, 20.6f);
                        g.DrawLine(p, 3.4f, 9.5f, 6f, 9.5f);
                        g.DrawLine(p, 3.4f, 14.5f, 6f, 14.5f);
                        g.DrawLine(p, 18f, 9.5f, 20.6f, 9.5f);
                        g.DrawLine(p, 18f, 14.5f, 20.6f, 14.5f);
                        break;
                    case Glyph.Speaker:
                        g.DrawPolygon(p, new[] { new PointF(3.8f, 9.4f), new PointF(7.6f, 9.4f), new PointF(12.2f, 5.2f),
                            new PointF(12.2f, 18.8f), new PointF(7.6f, 14.6f), new PointF(3.8f, 14.6f) });
                        g.DrawArc(p, 11.2f, 8.2f, 5.8f, 7.6f, -55f, 110f);
                        g.DrawArc(p, 12.2f, 5.4f, 8.2f, 13.2f, -55f, 110f);
                        break;
                    case Glyph.FloatBall:
                        g.DrawEllipse(p, 4.2f, 4.2f, 15.6f, 15.6f);
                        g.FillEllipse(fill, 8.8f, 8.8f, 6.4f, 6.4f);
                        break;
                    case Glyph.Smartphone:
                        using (var mob = Round(new RectangleF(6.4f, 3.2f, 11.2f, 17.6f), 2.2f))
                            g.DrawPath(p, mob);
                        g.DrawLine(p, 10.4f, 5.8f, 13.6f, 5.8f);
                        g.FillEllipse(fill, 11.1f, 17.4f, 1.8f, 1.8f);
                        break;
                    case Glyph.Laptop:
                        using (var lidRect = Round(new RectangleF(4.2f, 5.2f, 15.6f, 11f), 1.6f))
                            g.DrawPath(p, lidRect);
                        g.DrawLine(p, 2.6f, 18.6f, 21.4f, 18.6f);
                        break;
                    case Glyph.Apple:
                        g.DrawBezier(p, 12f, 7.6f, 15.5f, 6.2f, 19f, 8.5f, 18.4f, 13.4f);
                        g.DrawBezier(p, 18.4f, 13.4f, 18f, 17.4f, 15.6f, 20f, 13.4f, 19.8f);
                        g.DrawBezier(p, 13.4f, 19.8f, 12.4f, 19.6f, 11.6f, 19.6f, 10.6f, 19.8f);
                        g.DrawBezier(p, 10.6f, 19.8f, 8.4f, 20f, 6f, 17.4f, 5.6f, 13.4f);
                        g.DrawBezier(p, 5.6f, 13.4f, 5f, 8.5f, 8.5f, 6.2f, 12f, 7.6f);
                        g.DrawBezier(p, 12.2f, 6.4f, 12.6f, 4.2f, 14.8f, 3.4f, 16f, 3.8f);
                        break;
                    case Glyph.Linux:
                        using (var term = Round(new RectangleF(3.6f, 4.4f, 16.8f, 15.2f), 2.4f))
                            g.DrawPath(p, term);
                        g.DrawLines(p, new[] { new PointF(7.4f, 9.2f), new PointF(10.8f, 12f), new PointF(7.4f, 14.8f) });
                        g.DrawLine(p, 12.2f, 14.8f, 16.6f, 14.8f);
                        break;
                    case Glyph.Privacy:
                        g.DrawPolygon(p, new[] { new PointF(12f, 3.4f), new PointF(19.4f, 6.5f), new PointF(18.5f, 13.8f), new PointF(12f, 20.6f), new PointF(5.5f, 13.8f), new PointF(4.6f, 6.5f) });
                        g.DrawArc(p, 8.2f, 9.6f, 7.6f, 4.8f, 0f, 180f);
                        break;
                    case Glyph.ScreenLock:
                        using (var mon = Round(new RectangleF(3.2f, 4f, 17.6f, 12.2f), 1.8f))
                            g.DrawPath(p, mon);
                        g.DrawLine(p, 8.4f, 19.8f, 15.6f, 19.8f);
                        using (var lk = Round(new RectangleF(9.2f, 9.8f, 5.6f, 4.4f), 0.9f))
                            g.DrawPath(p, lk);
                        g.DrawArc(p, 10.2f, 6.8f, 3.6f, 4f, 180f, 180f);
                        break;
                    case Glyph.Key:
                        g.DrawEllipse(p, 3.8f, 8.2f, 7.4f, 7.4f);
                        g.DrawLine(p, 11.2f, 12f, 20.2f, 12f);
                        g.DrawLine(p, 16.5f, 12f, 16.5f, 15.6f);
                        g.DrawLine(p, 19.6f, 12f, 19.6f, 15.2f);
                        break;
                    case Glyph.MessageSquare:
                        g.DrawLines(p, new[] { new PointF(3.6f, 5f), new PointF(20.4f, 5f), new PointF(20.4f, 16.2f),
                            new PointF(9.2f, 16.2f), new PointF(5.2f, 19.8f), new PointF(5.2f, 16.2f), new PointF(3.6f, 16.2f), new PointF(3.6f, 5f) });
                        g.DrawLine(p, 7.8f, 9.2f, 16.2f, 9.2f);
                        g.DrawLine(p, 7.8f, 12.6f, 13.6f, 12.6f);
                        break;
                    case Glyph.Globe:
                        g.DrawEllipse(p, 3.6f, 3.6f, 16.8f, 16.8f);
                        g.DrawEllipse(p, 8.2f, 3.6f, 7.6f, 16.8f);
                        g.DrawLine(p, 4.2f, 9.4f, 19.8f, 9.4f);
                        g.DrawLine(p, 4.2f, 14.6f, 19.8f, 14.6f);
                        break;
                    case Glyph.Server:
                        using (var s1 = Round(new RectangleF(3.8f, 4.4f, 16.4f, 6.4f), 1.4f))
                            g.DrawPath(p, s1);
                        using (var s2 = Round(new RectangleF(3.8f, 13.2f, 16.4f, 6.4f), 1.4f))
                            g.DrawPath(p, s2);
                        g.FillEllipse(fill, 6.4f, 6.7f, 1.8f, 1.8f);
                        g.FillEllipse(fill, 6.4f, 15.5f, 1.8f, 1.8f);
                        g.DrawLine(p, 10.2f, 7.6f, 17f, 7.6f);
                        g.DrawLine(p, 10.2f, 16.4f, 17f, 16.4f);
                        break;
                    case Glyph.QualityHd:
                        using (var qf = Round(new RectangleF(3.2f, 4.8f, 17.6f, 14.4f), 2f))
                            g.DrawPath(p, qf);
                        g.DrawEllipse(p, 8.8f, 8.8f, 6.4f, 6.4f);
                        g.FillEllipse(fill, 11.1f, 11.1f, 1.8f, 1.8f);
                        break;
                    case Glyph.Send:
                        g.DrawPolygon(p, new[] { new PointF(20.4f, 4.2f), new PointF(13.2f, 20f), new PointF(10.6f, 13.4f), new PointF(4f, 10.8f) });
                        g.DrawLine(p, 20.4f, 4.2f, 10.6f, 13.4f);
                        break;
                    case Glyph.LayoutSwitch:
                        using (var frame = Round(new RectangleF(3.2f, 4.4f, 17.6f, 15.2f), 2.2f))
                            g.DrawPath(p, frame);
                        g.DrawLine(p, 9.2f, 4.6f, 9.2f, 19.4f);
                        using (var dot = Round(new RectangleF(5.1f, 7.6f, 2.2f, 2.2f), 0.7f))
                            g.FillPath(fill, dot);
                        using (var bar = Round(new RectangleF(11.6f, 7.4f, 6.4f, 9.2f), 1.1f))
                            g.DrawPath(p, bar);
                        break;
                }
            }
            g.Restore(state);
        }

        /// <summary>
        /// 统一 Dot Screen 无系统白框二级弹窗外壳：暖纸炭墨顶栏（BoBo 小猫徽标 + 粗体标题 + 统一红悬停关闭键）、
        /// Win11 硬件圆角与微阴影、拖拽移动与 Esc 快捷键退出，供快捷键说明/设备管理/授权确认等全部二级窗体复用。
        /// </summary>
        internal sealed class UnifiedDialogForm : Form
        {
            private const int CsDropShadow = 0x00020000;
            private const int WmNcLButtonDown = 0x00A1;
            private const int HtCaption = 2;
            private const int DwmwaWindowCornerPreference = 33;

            [DllImport("user32.dll")]
            private static extern bool ReleaseCapture();
            [DllImport("user32.dll")]
            private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
            [DllImport("dwmapi.dll")]
            private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

            internal readonly Panel HeaderBar;
            internal readonly Panel BodyHost;
            internal readonly Button HeaderCloseBtn;
            internal readonly float DpiScale;

            internal UnifiedDialogForm(string title, int clientW, int clientH, bool topMost, Icon icon, float explicitScale)
            {
                DpiScale = explicitScale > 0.5f ? Math.Max(1f, Math.Min(2.5f, explicitScale)) : GetDpiScale(null);
                Text = title ?? "BoBo远程";
                FormBorderStyle = FormBorderStyle.None;
                MaximizeBox = false;
                MinimizeBox = false;
                ShowInTaskbar = false;
                TopMost = topMost;
                StartPosition = FormStartPosition.CenterScreen;
                BackColor = Paper;
                ForeColor = Ink;
                KeyPreview = true;
                DoubleBuffered = true;
                Padding = new Padding(1);
                if (icon != null) Icon = icon;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

                int hdrH = Math.Max(36, (int)Math.Round(40f * DpiScale));
                HeaderBar = new Panel
                {
                    Dock = DockStyle.Top,
                    Height = hdrH,
                    BackColor = ChromeBg,
                    Margin = Padding.Empty,
                    Padding = new Padding((int)Math.Round(14f * DpiScale), 0, (int)Math.Round(6f * DpiScale), 0)
                };
                HeaderBar.Paint += delegate(object s, PaintEventArgs pe)
                {
                    pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    pe.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    int logoSz = (int)Math.Round(18f * DpiScale);
                    int logoX = (int)Math.Round(12f * DpiScale);
                    int logoY = (HeaderBar.Height - logoSz) / 2;
                    DrawBrandCatCutout(pe.Graphics, new RectangleF(logoX, logoY, logoSz, logoSz), false, true);
                    int textX = logoX + logoSz + (int)Math.Round(8f * DpiScale);
                    int textW = Math.Max(40, HeaderBar.Width - textX - (int)Math.Round(46f * DpiScale));
                    TextRenderer.DrawText(pe.Graphics, Text, GetFont(TextSize.LabelBold),
                        new Rectangle(textX, 0, textW, HeaderBar.Height), Ink, Color.Transparent,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                    using (var pen = new Pen(Divider, 1f))
                        pe.Graphics.DrawLine(pen, 0, HeaderBar.Height - 1, HeaderBar.Width, HeaderBar.Height - 1);
                };
                HeaderBar.MouseDown += delegate(object s, MouseEventArgs me)
                {
                    if (me.Button != MouseButtons.Left) return;
                    try { ReleaseCapture(); SendMessage(Handle, WmNcLButtonDown, new IntPtr(HtCaption), IntPtr.Zero); } catch { }
                };

                HeaderCloseBtn = Action("", ButtonStyle.Close, Glyph.Close);
                HeaderCloseBtn.Dock = DockStyle.Right;
                HeaderCloseBtn.Width = Math.Max(34, (int)Math.Round(38f * DpiScale));
                HeaderCloseBtn.AccessibleName = "关闭窗口";
                HeaderCloseBtn.TabStop = false;
                HeaderCloseBtn.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
                HeaderBar.Controls.Add(HeaderCloseBtn);

                BodyHost = new Panel
                {
                    Dock = DockStyle.Fill,
                    BackColor = Paper,
                    Margin = Padding.Empty,
                    Padding = Padding.Empty
                };

                Controls.Add(BodyHost);
                Controls.Add(HeaderBar);
                ClientSize = new Size(Math.Max(260, clientW) + 2, Math.Max(120, clientH) + hdrH + 2);
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ClassStyle |= CsDropShadow;
                    return cp;
                }
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                try
                {
                    int pref = 2; // DWMWCP_ROUND
                    DwmSetWindowAttribute(Handle, DwmwaWindowCornerPreference, ref pref, sizeof(int));
                }
                catch { }
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    DialogResult = DialogResult.Cancel;
                    Close();
                    e.Handled = true;
                    return;
                }
                base.OnKeyDown(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (Width <= 2 || Height <= 2) return;
                e.Graphics.DrawRectangle(GetCachedPen(StrokeStrong, 1f), 0, 0, Width - 1, Height - 1);
            }
        }

        /// <summary>BoBo 原创顶部居中胶囊分段主导航（彻底替代传统侧边折叠树，留白区域自动透传窗口拖拽）。</summary>
        internal sealed class StudioTopNav : Control
        {
            private const int WmNcHitTest = 0x0084;
            private const int HtTransparent = -1;

            private readonly TabEntry[] items;
            private readonly bool[] badgeDots;
            private readonly Color[] badgeColors;
            private readonly UiTransition pillX;
            private readonly UiTransition pillW;
            private Rectangle[] itemRects;
            private Rectangle trackRect = Rectangle.Empty;
            private int selectedIndex;
            private int hoveredIndex = -1;
            private bool layoutDirty = true;
            private int lastW = -1;
            private int lastH = -1;
            private int lastDpiQ = -1;
            private int lastParentW = -1;
            private int lastLeft = -1;

            internal event EventHandler SelectedIndexChanged;

            internal StudioTopNav(params TabEntry[] entries)
            {
                items = entries ?? new TabEntry[0];
                badgeDots = new bool[items.Length];
                badgeColors = new Color[items.Length];
                itemRects = new Rectangle[items.Length];
                pillX = new UiTransition(this);
                pillW = new UiTransition(this);
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                BackColor = ChromeBg;
                Cursor = Cursors.Default;
                TabStop = true;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }

            internal int SelectedIndex
            {
                get { return selectedIndex; }
                set { SelectItem(value, false); }
            }

            internal int ItemCount { get { return items.Length; } }

            internal Rectangle TrackBoundsForTest
            {
                get
                {
                    EnsureLayout(null);
                    return trackRect;
                }
            }

            internal void SelectItem(int index, bool silent = false)
            {
                if (items.Length == 0) return;
                int next = Math.Max(0, Math.Min(items.Length - 1, index));
                bool changed = selectedIndex != next;
                selectedIndex = next;
                EnsureLayout(null);
                SyncPill(changed && !silent);
                Invalidate();
                if (changed && !silent && SelectedIndexChanged != null)
                    SelectedIndexChanged(this, EventArgs.Empty);
            }

            internal void SetItemBadgeDot(int index, bool visible, Color color)
            {
                if (index < 0 || index >= badgeDots.Length) return;
                if (badgeDots[index] == visible && badgeColors[index] == color) return;
                badgeDots[index] = visible;
                badgeColors[index] = color;
                layoutDirty = true;
                Invalidate();
            }

            private static Point UnpackPoint(IntPtr lParam)
            {
                int raw = unchecked((int)lParam.ToInt64());
                return new Point((short)(raw & 0xFFFF), (short)((raw >> 16) & 0xFFFF));
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WmNcHitTest)
                {
                    EnsureLayout(null);
                    Point pt = PointToClient(UnpackPoint(m.LParam));
                    if (trackRect.IsEmpty || !trackRect.Contains(pt))
                    {
                        m.Result = new IntPtr(HtTransparent);
                        return;
                    }
                }
                base.WndProc(ref m);
            }

            private void EnsureLayout(Graphics g)
            {
                int dpiQ = g != null ? (int)Math.Round(g.DpiX) : (IsHandleCreated ? (int)Math.Round(GetDpiScale(this) * 96f) : 96);
                int parentW = Parent != null ? Parent.Width : -1;
                if (!layoutDirty && lastW == Width && lastH == Height && lastDpiQ == dpiQ
                    && lastParentW == parentW && lastLeft == Left) return;
                bool ownsG = g == null;
                if (ownsG)
                {
                    if (!IsHandleCreated) return;
                    g = CreateGraphics();
                    dpiQ = (int)Math.Round(g.DpiX);
                }
                try
                {
                    float scale = Math.Max(1f, g.DpiX / 96f);
                    int padOuter = (int)Math.Round(3f * scale);
                    int itemGap = (int)Math.Round(4f * scale);
                    int trackH = Math.Max(30, Math.Min(Height - (int)Math.Round(8f * scale), (int)Math.Round(38f * scale)));
                    int trackY = Math.Max(2, (Height - trackH) / 2);
                    int itemH = Math.Max(22, trackH - padOuter * 2);
                    TextFormatFlags mf = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

                    int[] widths = new int[items.Length];
                    int totalW = padOuter * 2;
                    for (int i = 0; i < items.Length; i++)
                    {
                        Size sz = TextRenderer.MeasureText(g, items[i].Title, LabelBoldFont, new Size(int.MaxValue, itemH), mf);
                        int iconW = items[i].Icon == Glyph.None ? 0 : (int)Math.Round(14.5f * scale) + (int)Math.Round(6.5f * scale);
                        int padX = (int)Math.Round(17f * scale);
                        int dotReserve = badgeDots[i] ? (int)Math.Round(10f * scale) : 0;
                        widths[i] = Math.Max((int)Math.Round(84f * scale), padX * 2 + iconW + sz.Width + dotReserve);
                        totalW += widths[i];
                        if (i > 0) totalW += itemGap;
                    }
                    if (Width > 20 && totalW > Width - 8)
                    {
                        float shrink = (float)(Width - 8 - padOuter * 2 - itemGap * Math.Max(0, items.Length - 1))
                            / Math.Max(1, totalW - padOuter * 2 - itemGap * Math.Max(0, items.Length - 1));
                        totalW = padOuter * 2;
                        for (int i = 0; i < items.Length; i++)
                        {
                            widths[i] = Math.Max((int)Math.Round(56f * scale), (int)Math.Floor(widths[i] * shrink));
                            totalW += widths[i];
                            if (i > 0) totalW += itemGap;
                        }
                    }

                    int trackX = Math.Max(2, (Width - totalW) / 2);
                    int guard = (int)Math.Round(6f * scale);
                    if (Parent != null && Parent.Width > Width + 40 && Width >= totalW + guard * 2)
                    {
                        int idealX = (Parent.Width - totalW) / 2 - Left;
                        int maxX = Math.Max(guard, Width - totalW - guard);
                        trackX = Math.Max(guard, Math.Min(maxX, idealX));
                    }
                    trackRect = new Rectangle(trackX, trackY, totalW, trackH);
                    int cx = trackX + padOuter;
                    for (int i = 0; i < items.Length; i++)
                    {
                        itemRects[i] = new Rectangle(cx, trackY + padOuter, widths[i], itemH);
                        cx += widths[i] + itemGap;
                    }
                    lastW = Width;
                    lastH = Height;
                    lastDpiQ = dpiQ;
                    lastParentW = parentW;
                    lastLeft = Left;
                    layoutDirty = false;
                    if (!ownsG && !pillX.IsRunning && !pillW.IsRunning)
                        SyncPill(false);
                }
                finally
                {
                    if (ownsG && g != null) g.Dispose();
                }
            }

            private void SyncPill(bool animate)
            {
                if (selectedIndex < 0 || selectedIndex >= itemRects.Length) return;
                Rectangle b = itemRects[selectedIndex];
                if (b.Width <= 0) return;
                if (!animate || !Visible || !IsHandleCreated)
                {
                    pillX.SnapTo(b.Left);
                    pillW.SnapTo(b.Width);
                }
                else
                {
                    pillX.AnimateTo(b.Left, 220, UiEase.SpringSmooth);
                    pillW.AnimateTo(b.Width, 220, UiEase.SpringSmooth);
                }
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                layoutDirty = true;
                EnsureLayout(null);
                SyncPill(false);
            }

            protected override void OnSizeChanged(EventArgs e)
            {
                base.OnSizeChanged(e);
                layoutDirty = true;
                EnsureLayout(null);
                SyncPill(false);
            }

            protected override void OnLocationChanged(EventArgs e)
            {
                base.OnLocationChanged(e);
                layoutDirty = true;
                EnsureLayout(null);
                SyncPill(false);
                Invalidate();
            }

            private int HitItem(Point pt)
            {
                for (int i = 0; i < itemRects.Length; i++)
                    if (itemRects[i].Contains(pt)) return i;
                return -1;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                int hit = HitItem(e.Location);
                if (hit != hoveredIndex)
                {
                    hoveredIndex = hit;
                    Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default;
                    Invalidate();
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (hoveredIndex != -1)
                {
                    hoveredIndex = -1;
                    Cursor = Cursors.Default;
                    Invalidate();
                }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                int hit = HitItem(e.Location);
                if (hit >= 0) SelectItem(hit, false);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(ChromeBg);
                if (Width < 16 || Height < 16 || items.Length == 0) return;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                EnsureLayout(g);
                if (trackRect.Width <= 4 || trackRect.Height <= 4) return;
                float scale = Math.Max(1f, g.DpiX / 96f);
                if (pillW.Value <= 1f && selectedIndex >= 0 && selectedIndex < itemRects.Length && itemRects[selectedIndex].Width > 0)
                    SyncPill(false);

                // Recessed warm linen capsule track
                var tr = new RectangleF(trackRect.X + 0.5f, trackRect.Y + 0.5f, trackRect.Width - 1f, trackRect.Height - 1f);
                float trackR = tr.Height * 0.5f;
                Color trackFill = Mix(ChromeBg, Stroke, 0.34f);
                Surface(g, tr, trackR, trackFill, Stroke, 1f);

                // Traveling elevated ivory pill
                float pw = pillW.Value;
                if (pw > 2f && selectedIndex >= 0 && selectedIndex < itemRects.Length)
                {
                    var pr = new RectangleF(pillX.Value, itemRects[selectedIndex].Y, pw, itemRects[selectedIndex].Height);
                    float prR = pr.Height * 0.5f;
                    if (!SystemInformation.HighContrast)
                    {
                        var sh = new RectangleF(pr.X, pr.Y + 1.2f * scale, pr.Width, pr.Height);
                        Surface(g, sh, prR, Color.FromArgb(24, Ink), Color.Transparent);
                    }
                    Surface(g, pr, prR, Paper, StrokeStrong, 1f);
                    DrawLiquidGlassOptics(g, pr, prR, false, 0.55f, false);
                }

                for (int i = 0; i < items.Length; i++)
                {
                    Rectangle r = itemRects[i];
                    if (r.Width <= 4 || r.Height <= 4) continue;
                    bool active = i == selectedIndex;
                    bool hot = i == hoveredIndex && !active;
                    if (hot)
                    {
                        var hr = new RectangleF(r.X + 1f, r.Y + 1f, r.Width - 2f, r.Height - 2f);
                        Surface(g, hr, hr.Height * 0.5f, Color.FromArgb(115, Paper), Color.Transparent);
                    }
                    Color fg = active ? Ink : (hot ? BodyInk : Muted);
                    Font drawFont = active ? LabelBoldFont : LabelFont;
                    TextFormatFlags mf = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
                    Size tsz = TextRenderer.MeasureText(g, items[i].Title, drawFont, new Size(r.Width, r.Height), mf);
                    float icoDim = items[i].Icon == Glyph.None ? 0f : (float)Math.Round(14f * scale);
                    float gap = items[i].Icon == Glyph.None ? 0f : (float)Math.Round(6.5f * scale);
                    float contentW = icoDim + gap + tsz.Width;
                    float dotShift = badgeDots[i] ? (4f * scale) : 0f;
                    float sx = r.X + Math.Max(4f, (r.Width - contentW - dotShift) * 0.5f);
                    if (items[i].Icon != Glyph.None)
                    {
                        DrawGlyph(g, items[i].Icon, new RectangleF(sx, r.Y + (r.Height - icoDim) * 0.5f, icoDim, icoDim), active ? Accent : fg);
                        sx += icoDim + gap;
                    }
                    var trText = new Rectangle((int)Math.Round(sx), r.Y, Math.Max(8, r.Right - (int)Math.Round(sx) - 4), r.Height);
                    TextRenderer.DrawText(g, items[i].Title, drawFont, trText, fg, Color.Transparent,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

                    if (badgeDots[i])
                    {
                        float dotD = Math.Max(5.5f, 6f * scale);
                        float dx = r.Right - dotD - 8f * scale;
                        float dy = r.Y + (r.Height - dotD) * 0.5f;
                        Color dc = badgeColors[i].IsEmpty ? SuccessDot : badgeColors[i];
                        using (var br = new SolidBrush(dc))
                            g.FillEllipse(br, dx, dy, dotD, dotD);
                    }
                }
            }
        }

        /// <summary>工作台水平筛选胶囊栏（支持实时计数与动态隐藏空分类）。</summary>
        internal sealed class FilterPillBar : Control
        {
            private readonly string[] labels;
            private readonly int[] counts;
            private readonly bool[] itemVisible;
            private Rectangle[] rects;
            private int selectedIndex;
            private int hoveredIndex = -1;
            private bool layoutDirty = true;
            private int lastW = -1;
            private int lastH = -1;

            internal event EventHandler SelectedIndexChanged;

            internal FilterPillBar(params string[] titles)
            {
                labels = titles ?? new string[0];
                counts = new int[labels.Length];
                itemVisible = new bool[labels.Length];
                for (int i = 0; i < itemVisible.Length; i++)
                {
                    counts[i] = -1;
                    itemVisible[i] = true;
                }
                rects = new Rectangle[labels.Length];
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                BackColor = Workspace;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }

            internal int SelectedIndex
            {
                get { return selectedIndex; }
                set { SelectIndex(value, false); }
            }

            internal void SelectIndex(int index, bool silent = false)
            {
                if (labels.Length == 0) return;
                int next = Math.Max(0, Math.Min(labels.Length - 1, index));
                if (!itemVisible[next]) next = 0;
                bool changed = selectedIndex != next;
                selectedIndex = next;
                Invalidate();
                if (changed && !silent && SelectedIndexChanged != null)
                    SelectedIndexChanged(this, EventArgs.Empty);
            }

            internal void UpdateCounts(int[] nextCounts, bool[] nextVisible = null)
            {
                bool changed = false;
                for (int i = 0; i < labels.Length; i++)
                {
                    int nc = (nextCounts != null && i < nextCounts.Length) ? nextCounts[i] : -1;
                    bool nv = (nextVisible != null && i < nextVisible.Length) ? nextVisible[i] : true;
                    if (counts[i] != nc || itemVisible[i] != nv)
                    {
                        counts[i] = nc;
                        itemVisible[i] = nv;
                        changed = true;
                    }
                }
                if (selectedIndex >= 0 && selectedIndex < itemVisible.Length && !itemVisible[selectedIndex])
                {
                    selectedIndex = 0;
                    changed = true;
                    if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
                }
                if (changed)
                {
                    layoutDirty = true;
                    Invalidate();
                }
            }

            private string FormatItem(int i)
            {
                return counts[i] >= 0 ? (labels[i] + " " + counts[i]) : labels[i];
            }

            private void EnsureLayout(Graphics g)
            {
                if (!layoutDirty && lastW == Width && lastH == Height) return;
                float scale = Math.Max(1f, g.DpiX / 96f);
                int gap = (int)Math.Round(8f * scale);
                int pillH = Math.Max(26, Math.Min(Height - 2, (int)Math.Round(32f * scale)));
                int py = Math.Max(0, (Height - pillH) / 2);
                int cx = 0;
                TextFormatFlags mf = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
                for (int i = 0; i < labels.Length; i++)
                {
                    if (!itemVisible[i])
                    {
                        rects[i] = Rectangle.Empty;
                        continue;
                    }
                    Size sz = TextRenderer.MeasureText(g, FormatItem(i), LabelBoldFont, new Size(int.MaxValue, pillH), mf);
                    int pw = sz.Width + (int)Math.Round(24f * scale);
                    rects[i] = new Rectangle(cx, py, pw, pillH);
                    cx += pw + gap;
                }
                lastW = Width;
                lastH = Height;
                layoutDirty = false;
            }

            private int HitTest(Point pt)
            {
                for (int i = 0; i < rects.Length; i++)
                    if (itemVisible[i] && !rects[i].IsEmpty && rects[i].Contains(pt)) return i;
                return -1;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                int hit = HitTest(e.Location);
                if (hit != hoveredIndex)
                {
                    hoveredIndex = hit;
                    Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default;
                    Invalidate();
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (hoveredIndex != -1)
                {
                    hoveredIndex = -1;
                    Cursor = Cursors.Default;
                    Invalidate();
                }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;
                int hit = HitTest(e.Location);
                if (hit >= 0) SelectIndex(hit, false);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Color bg = ResolveSurface(this, Workspace);
                g.Clear(bg);
                if (Width < 12 || Height < 12) return;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                EnsureLayout(g);

                for (int i = 0; i < labels.Length; i++)
                {
                    if (!itemVisible[i] || rects[i].Width <= 2 || rects[i].Height <= 2) continue;
                    Rectangle r = rects[i];
                    if (r.Left >= Width) break;
                    bool active = i == selectedIndex;
                    bool hot = i == hoveredIndex && !active;
                    var rf = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f);
                    float rad = rf.Height * 0.5f;
                    Color fill = active ? Accent : (hot ? SurfaceSubtle : Paper);
                    Color bd = active ? Accent : (hot ? StrokeStrong : Stroke);
                    Color fg = active ? Paper : (hot ? Ink : BodyInk);
                    Surface(g, rf, rad, fill, bd, 1f);
                    TextRenderer.DrawText(g, FormatItem(i), active ? LabelBoldFont : LabelFont, r, fg, Color.Transparent,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }
            }
        }

        /// <summary>原创 4 位分段配对码方块阵列 + 底部倒计时细进度条（点击直接生成或显隐）。</summary>
        internal sealed class PinCodeTileStrip : Control
        {
            private readonly UiTransition flashTransition;
            private string pinValue = "";
            private bool revealed = true;
            private float remainingRatio = 0f;
            private bool hovered;

            internal event EventHandler TileClicked;

            internal PinCodeTileStrip()
            {
                flashTransition = new UiTransition(this, 0f);
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                BackColor = Paper;
                Cursor = Cursors.Hand;
                DoubleBuffered = true;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }

            internal void SetPinState(string pin, bool visible, float ratio01, bool triggerPulse)
            {
                pinValue = pin ?? "";
                revealed = visible;
                remainingRatio = Math.Max(0f, Math.Min(1f, ratio01));
                if (triggerPulse && pinValue.Length > 0)
                    flashTransition.RestartFrom(1f, 0f, 520, UiEase.EaseOutQuart);
                Invalidate();
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                hovered = true;
                Invalidate();
                base.OnMouseEnter(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                hovered = false;
                Invalidate();
                base.OnMouseLeave(e);
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                base.OnMouseClick(e);
                if (e.Button == MouseButtons.Left && TileClicked != null)
                    TileClicked(this, EventArgs.Empty);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Color bg = ResolveSurface(this, Paper);
                g.Clear(bg);
                if (Width < 32 || Height < 24) return;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                float scale = Math.Max(1f, g.DpiX / 96f);
                bool hasPin = pinValue.Length >= 4;
                float pulse = flashTransition.Value;

                int barH = Math.Max(5, (int)Math.Round(5f * scale));
                int barGap = (int)Math.Round(9f * scale);
                int tileH = Math.Max(30, Height - barH - barGap - 2);
                int gap = (int)Math.Round(12f * scale);
                int tileW = Math.Max(36, (Width - gap * 3 - 2) / 4);
                int totalW = tileW * 4 + gap * 3;
                int startX = Math.Max(1, (Width - totalW) / 2);

                Color tileFill = hasPin
                    ? Mix(Paper, SuccessLight, 0.45f * pulse)
                    : (hovered ? SurfaceSubtle : Mix(Paper, SurfaceSubtle, 0.72f));
                Color tileBorder = hasPin
                    ? Mix(hovered ? Accent : StrokeStrong, SuccessBorder, pulse)
                    : (hovered ? StrokeStrong : Stroke);
                Color digitFg = hasPin ? Mix(Ink, Success, pulse) : Muted;

                for (int i = 0; i < 4; i++)
                {
                    var rc = new RectangleF(startX + i * (tileW + gap), 1f, tileW, tileH);
                    Surface(g, rc, 10f * scale, tileFill, tileBorder, hasPin ? 1.2f : 1f);
                    string ch = hasPin ? (revealed ? pinValue[i].ToString() : "•") : "·";
                    TextRenderer.DrawText(g, ch, PinDigitFont, Rectangle.Round(rc), digitFg, Color.Transparent,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                }

                var trackRect = new RectangleF(startX, tileH + barGap, totalW, barH);
                Surface(g, trackRect, barH * 0.5f, SurfaceSubtle, Color.Transparent, 0f);
                if (hasPin && remainingRatio > 0.005f)
                {
                    float fillW = Math.Max(barH, totalW * remainingRatio);
                    Color fillCol = remainingRatio <= 0.22f ? WarningDot : SuccessDot;
                    Surface(g, new RectangleF(trackRect.X, trackRect.Y, fillW, barH), barH * 0.5f, fillCol, Color.Transparent, 0f);
                }
            }
        }

        /// <summary>极简平滑动效更新进度条（支持确定百分比与不定态检查/校验流动高光，空闲零计时器）。</summary>
        internal sealed class UpdateProgressBar : Control
        {
            private readonly UiTransition fillTransition;
            private readonly Timer shimmerTimer;
            private float shimmerPhase;
            private bool indeterminate;
            private PillTone tone = PillTone.Info;

            internal UpdateProgressBar()
            {
                fillTransition = new UiTransition(this, 0f);
                shimmerTimer = new Timer { Interval = 33 };
                shimmerTimer.Tick += delegate
                {
                    if (IsDisposed || !Visible || !indeterminate || !UiTransition.AreAnimationsEnabled())
                    {
                        shimmerTimer.Stop();
                        return;
                    }
                    shimmerPhase += 0.035f;
                    if (shimmerPhase > 1.4f) shimmerPhase -= 1.4f;
                    Invalidate();
                };
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                BackColor = Paper;
                DoubleBuffered = true;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }

            internal void SetState(int percent0To100, bool isIndeterminate, PillTone nextTone)
            {
                tone = nextTone;
                indeterminate = isIndeterminate;
                float target = Math.Max(0f, Math.Min(1f, percent0To100 / 100f));
                if (Visible && IsHandleCreated && !isIndeterminate)
                    fillTransition.AnimateTo(target, 160, UiEase.EaseOutCubic);
                else
                    fillTransition.SnapTo(target);
                SyncTimer();
                Invalidate();
            }

            private void SyncTimer()
            {
                bool run = !IsDisposed && Visible && IsHandleCreated && indeterminate && UiTransition.AreAnimationsEnabled();
                if (run && !shimmerTimer.Enabled) shimmerTimer.Start();
                else if (!run && shimmerTimer.Enabled) shimmerTimer.Stop();
            }

            protected override void OnVisibleChanged(EventArgs e)
            {
                base.OnVisibleChanged(e);
                SyncTimer();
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
                    try { shimmerTimer.Stop(); shimmerTimer.Dispose(); } catch { }
                }
                base.Dispose(disposing);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Color bg = ResolveSurface(this, Paper);
                g.Clear(bg);
                if (Width < 12 || Height < 4) return;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float scale = Math.Max(1f, g.DpiX / 96f);
                float h = Math.Min(Height - 1f, Math.Max(4f, 6f * scale));
                float y = (Height - h) * 0.5f;
                var track = new RectangleF(0.5f, y, Width - 1f, h);
                Surface(g, track, h * 0.5f, SurfaceSubtle, Color.Transparent, 0f);

                Color fillCol = tone == PillTone.Success ? SuccessDot
                    : (tone == PillTone.Warning ? WarningDot
                    : (tone == PillTone.Alert ? AlertDot : Accent));
                if (indeterminate)
                {
                    float segW = Math.Max(h * 3f, track.Width * 0.34f);
                    float x = track.X + (shimmerPhase - 0.35f) * (track.Width + segW);
                    float clipLeft = Math.Max(track.X, x);
                    float clipRight = Math.Min(track.Right, x + segW);
                    if (clipRight - clipLeft > 2f)
                        Surface(g, new RectangleF(clipLeft, y, clipRight - clipLeft, h), h * 0.5f, fillCol, Color.Transparent, 0f);
                }
                else
                {
                    float v = fillTransition.Value;
                    if (v > 0.005f)
                    {
                        float fw = Math.Max(h, track.Width * v);
                        Surface(g, new RectangleF(track.X, y, Math.Min(track.Width, fw), h), h * 0.5f, fillCol, Color.Transparent, 0f);
                    }
                }
            }
        }

        internal static UnifiedDialogForm CreateUnifiedDialog(string title, int clientW, int clientH, bool topMost = false, Icon icon = null, float explicitScale = 0f)
        {
            return new UnifiedDialogForm(title, clientW, clientH, topMost, icon, explicitScale);
        }
    }
}
