using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DualRemote
{
    internal enum UiEase
    {
        EaseOutCubic,
        EaseOutQuart,
        EaseOutQuint,
        EaseOutExpo,
        EaseOutBackSoft,
        SpringSettle,
        SpringSmooth,
        // Adapted from https://github.com/guanmo-ai/ui-moments (MIT License) — gallery/originals/interaction.mjs (springValue damped spring)
        UiMomentsSpring
    }

    internal sealed class UiTransition
    {
        private const uint GetClientAreaAnimation = 0x1042;
        private static readonly object HighResLock = new object();
        private static int highResRefCount;
        private static long animEnabledCacheTicks;
        private static bool animEnabledCacheValue = true;
        private static long refreshHzCacheTicks;
        private static string refreshHzCacheDevice = "";
        private static int refreshHzCacheValue = 60;
        private static readonly float SpringSettleNorm = ComputeRawSpring(1f);
        private static readonly float UiMomentsSpringNorm = ComputeRawUiMomentsSpring(1f);
        // Single shared UI-thread animation clock: replaces per-control timers (3-5 timers/widget) and coalesces invalidations per owner.
        private static readonly List<UiTransition> ActiveTransitions = new List<UiTransition>(32);
        private static readonly List<UiTransition> TickSnapshot = new List<UiTransition>(32);
        private static readonly HashSet<Control> CoalescedInvalidates = new HashSet<Control>();
        private static Timer sharedClock;
        private static bool sharedClockHighRes;
        internal static int ActiveTransitionCount { get { return ActiveTransitions.Count; } }

        internal static string DescribeActiveTransitionsForTest()
        {
            if (ActiveTransitions.Count == 0) return "none";
            var names = new string[ActiveTransitions.Count];
            for (int i = 0; i < ActiveTransitions.Count; i++)
                names[i] = ActiveTransitions[i].owner != null ? ActiveTransitions[i].owner.GetType().Name : "null";
            return string.Join(",", names);
        }

        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SystemParametersInfo(uint action, uint parameter,
            [MarshalAs(UnmanagedType.Bool)] out bool enabled, uint flags);

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint period);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint period);

        private readonly Control owner;
        private readonly Action invalidate;
        private readonly bool usesDefaultOwnerInvalidate;
        private bool running;
        private float start;
        private float target;
        private long startedAt;
        private int duration;
        private UiEase activeEase = UiEase.EaseOutQuart;

        internal UiTransition(Control owner, float initial = 0f, Action invalidate = null)
        {
            this.owner = owner;
            this.usesDefaultOwnerInvalidate = (invalidate == null);
            this.invalidate = invalidate ?? new Action(owner.Invalidate);
            Value = target = initial;
            owner.VisibleChanged += delegate { if (!owner.Visible) Finish(); };
            owner.HandleDestroyed += delegate { Finish(); };
            owner.Disposed += delegate { UnregisterFromSharedClock(); };
        }

        internal static int ActiveHighResCount
        {
            get
            {
                lock (HighResLock) return highResRefCount;
            }
        }

        internal float Value { get; private set; }

        internal bool IsRunning
        {
            get { return running; }
        }

        internal static bool AreAnimationsEnabled()
        {
            return AnimationsEnabled();
        }

        /// <summary>
        /// Exact analytical critically-damped spring step (zeta = 1): C1 velocity-continuous across
        /// rapid inputs, unconditionally stable at any dt, and guaranteed zero overshoot when |v0| <= omega * |d0|.
        /// </summary>
        internal static void StepCriticallyDampedSpring(ref float position, ref float velocity, float target, float dtSec, float omega)
        {
            float dt = Math.Max(0.0005f, Math.Min(0.05f, dtSec));
            float w = Math.Max(1f, omega);
            float d = position - target;
            float exp = (float)Math.Exp(-w * dt);
            float vPlusWd = velocity + w * d;
            position = target + (d + vPlusWd * dt) * exp;
            velocity = (velocity - w * vPlusWd * dt) * exp;
        }

        /// <summary>Returns a monitor-synced timer interval (4ms on >=100Hz displays, 7ms on 75Hz, 8ms on 60Hz).</summary>
        internal static int ResolveRefreshIntervalMs(Control control)
        {
            int hz = GetCachedDisplayRefreshHz(control);
            if (hz >= 100) return 4;
            if (hz >= 75) return 7;
            return 8;
        }

        internal static int GetCachedDisplayRefreshHz(Control control)
        {
            long now = Stopwatch.GetTimestamp();
            Form f = null;
            string dev = "";
            try
            {
                if (control != null && !control.IsDisposed)
                {
                    f = control as Form ?? control.FindForm();
                    if (f != null && !f.IsDisposed && f.IsHandleCreated)
                        dev = Screen.FromHandle(f.Handle).DeviceName ?? "";
                }
            }
            catch { }

            if (refreshHzCacheTicks != 0 &&
                string.Equals(dev, refreshHzCacheDevice, StringComparison.Ordinal) &&
                (now - refreshHzCacheTicks) < Stopwatch.Frequency * 5L)
            {
                return refreshHzCacheValue;
            }
            int hz = SmoothWindowDragger.QueryDisplayRefreshHz(f);
            refreshHzCacheDevice = dev;
            refreshHzCacheValue = hz;
            refreshHzCacheTicks = now;
            return hz;
        }

        internal static float EvaluateCurve(float t, UiEase ease)
        {
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f;
            switch (ease)
            {
                case UiEase.EaseOutCubic:
                {
                    float r = 1f - t;
                    return 1f - r * r * r;
                }
                case UiEase.EaseOutQuart:
                {
                    float r = 1f - t;
                    float r2 = r * r;
                    return 1f - r2 * r2;
                }
                case UiEase.EaseOutQuint:
                {
                    float r = 1f - t;
                    float r2 = r * r;
                    return 1f - r2 * r2 * r;
                }
                case UiEase.EaseOutExpo:
                    return 1f - (float)Math.Pow(2.0, -10.0 * t);
                case UiEase.EaseOutBackSoft:
                {
                    const float s = 1.05f;
                    float r = t - 1f;
                    return 1f + (s + 1f) * r * r * r + s * r * r;
                }
                case UiEase.SpringSettle:
                {
                    float norm = SpringSettleNorm > 0.0001f ? SpringSettleNorm : 1f;
                    return ComputeRawSpring(t) / norm;
                }
                case UiEase.SpringSmooth:
                {
                    double t4 = (double)t * t;
                    double decay = Math.Exp(-5.0 * t) * (1.0 - t4 * t4);
                    double osc = Math.Cos(4.6 * t) + 1.08 * Math.Sin(4.6 * t);
                    return (float)(1.0 - decay * osc);
                }
                case UiEase.UiMomentsSpring:
                {
                    // Adapted from https://github.com/guanmo-ai/ui-moments (MIT License) — gallery/originals/interaction.mjs (springValue: exp(-15t)*[cos(13t)+(15/13)sin(13t)])
                    float norm = UiMomentsSpringNorm > 0.0001f ? UiMomentsSpringNorm : 1f;
                    return ComputeRawUiMomentsSpring(t) / norm;
                }
                default:
                {
                    float r = 1f - t;
                    float r2 = r * r;
                    return 1f - r2 * r2;
                }
            }
        }

        private static float ComputeRawSpring(float t)
        {
            return 1f - (float)(Math.Exp(-6.8 * t) * (Math.Cos(7.8 * t) + (6.8 / 7.8) * Math.Sin(7.8 * t)));
        }

        private static float ComputeRawUiMomentsSpring(float t)
        {
            double s = (double)t * 0.48;
            return (float)(1.0 - Math.Exp(-15.0 * s) * (Math.Cos(13.0 * s) + (15.0 / 13.0) * Math.Sin(13.0 * s)));
        }

        internal void MoveTo(float next, int milliseconds)
        {
            AnimateTo(next, milliseconds, UiEase.EaseOutQuart);
        }

        private static bool IsOwnerEffectivelyVisible(Control c)
        {
            if (c == null || c.IsDisposed || c.Disposing || !c.IsHandleCreated || !c.Visible) return false;
            Form form = c as Form ?? c.FindForm();
            return form != null && !form.IsDisposed && form.Visible && form.WindowState != FormWindowState.Minimized;
        }

        internal void AnimateTo(float next, int milliseconds, UiEase ease)
        {
            if (owner.IsDisposed || owner.Disposing) return;
            if (milliseconds > 0 && next == target && ease == activeEase && (IsRunning || Value == next)) return;
            target = next;
            activeEase = ease;

            if (Value == target || milliseconds <= 0 || !IsOwnerEffectivelyVisible(owner) || !AnimationsEnabled())
            {
                bool changed = Value != target;
                Finish();
                if (changed) invalidate();
                return;
            }

            start = Value;
            duration = milliseconds;
            startedAt = Stopwatch.GetTimestamp();
            RegisterOnSharedClock();
        }

        internal void RestartFrom(float fromValue, float toValue, int milliseconds, UiEase ease)
        {
            if (owner.IsDisposed || owner.Disposing) return;
            target = toValue;
            activeEase = ease;

            if (milliseconds <= 0 || !IsOwnerEffectivelyVisible(owner) || !AnimationsEnabled())
            {
                bool changed = Value != target;
                Finish();
                if (changed) invalidate();
                return;
            }

            Value = fromValue;
            start = fromValue;
            duration = milliseconds;
            startedAt = Stopwatch.GetTimestamp();
            RegisterOnSharedClock();
            invalidate();
        }

        internal void SnapTo(float next)
        {
            if (owner.IsDisposed || owner.Disposing)
            {
                UnregisterFromSharedClock();
                return;
            }
            bool changed = Value != next;
            target = next;
            Finish();
            if (changed) invalidate();
        }

        private void RegisterOnSharedClock()
        {
            int interval = ResolveRefreshIntervalMs(owner);
            if (!running)
            {
                running = true;
                ActiveTransitions.Add(this);
            }
            if (sharedClock == null)
            {
                sharedClock = new Timer { Interval = interval };
                sharedClock.Tick += OnSharedClockTick;
            }
            else if (sharedClock.Interval != interval)
            {
                sharedClock.Interval = interval;
            }
            if (!sharedClockHighRes)
            {
                AcquireGlobalHighRes();
                sharedClockHighRes = true;
            }
            if (!sharedClock.Enabled) sharedClock.Start();
        }

        private void UnregisterFromSharedClock()
        {
            if (!running) return;
            running = false;
            ActiveTransitions.Remove(this);
            if (ActiveTransitions.Count == 0)
            {
                if (sharedClock != null && sharedClock.Enabled) sharedClock.Stop();
                if (sharedClockHighRes)
                {
                    sharedClockHighRes = false;
                    ReleaseGlobalHighRes();
                }
            }
        }

        private static void OnSharedClockTick(object sender, EventArgs e)
        {
            if (ActiveTransitions.Count == 0)
            {
                if (sharedClock != null) sharedClock.Stop();
                if (sharedClockHighRes)
                {
                    sharedClockHighRes = false;
                    ReleaseGlobalHighRes();
                }
                return;
            }
            long now = Stopwatch.GetTimestamp();
            double freq = Stopwatch.Frequency;
            TickSnapshot.Clear();
            for (int i = 0; i < ActiveTransitions.Count; i++) TickSnapshot.Add(ActiveTransitions[i]);
            CoalescedInvalidates.Clear();

            for (int i = 0; i < TickSnapshot.Count; i++)
            {
                UiTransition tr = TickSnapshot[i];
                if (!tr.running) continue;
                if (tr.owner.IsDisposed || tr.owner.Disposing || !tr.owner.Visible)
                {
                    tr.Finish();
                    continue;
                }
                double elapsed = (now - tr.startedAt) * 1000.0 / freq;
                float t = Math.Min(1f, Math.Max(0f, (float)(elapsed / Math.Max(1, tr.duration))));
                tr.Value = tr.start + (tr.target - tr.start) * EvaluateCurve(t, tr.activeEase);
                if (t >= 1f) tr.Finish();

                if (tr.usesDefaultOwnerInvalidate)
                {
                    if (CoalescedInvalidates.Add(tr.owner))
                    {
                        try { tr.owner.Invalidate(); } catch { }
                    }
                }
                else
                {
                    try { tr.invalidate(); } catch { }
                }
            }
            TickSnapshot.Clear();
            CoalescedInvalidates.Clear();
        }

        internal static void AcquireGlobalHighRes()
        {
            lock (HighResLock)
            {
                if (highResRefCount == 0)
                {
                    try { timeBeginPeriod(1); } catch { }
                }
                highResRefCount++;
            }
        }

        internal static void ReleaseGlobalHighRes()
        {
            lock (HighResLock)
            {
                if (highResRefCount > 0)
                {
                    highResRefCount--;
                    if (highResRefCount == 0)
                    {
                        try { timeEndPeriod(1); } catch { }
                    }
                }
            }
        }

        private static bool AnimationsEnabled()
        {
            long now = Stopwatch.GetTimestamp();
            if (animEnabledCacheTicks != 0 && (now - animEnabledCacheTicks) < Stopwatch.Frequency * 2L)
            {
                return animEnabledCacheValue;
            }
            bool enabled;
            bool result = SystemParametersInfo(GetClientAreaAnimation, 0, out enabled, 0)
                ? enabled : SystemInformation.UIEffectsEnabled;
            animEnabledCacheValue = result;
            animEnabledCacheTicks = now;
            return result;
        }

        private void Finish()
        {
            UnregisterFromSharedClock();
            Value = target;
        }
    }

    /// <summary>
    /// 面向高回报率鼠标（1000Hz–8000Hz）与多子控件 WinForms 窗体的零粘滞直接拖动器：
    /// 绕开 DefWindowProc(WM_NCLBUTTONDOWN, HTCAPTION) 同步逐包 MoveWindow 造成的输入队列积压与 4px 起拖死区，
    /// 改为按显示器真实刷新率合并节拍 + 实时硬件 GetCursorPos + SetWindowPos(SWP_NOCOPYBITS)，
    /// 并辅以 PostMessage 异步尾帧追赶与高精度定时器，彻底消除 Win10 / Win11 拖动滞后与尾帧粘滞。
    /// </summary>
    internal sealed class SmoothWindowDragger : IDisposable
    {
        private const int WmMouseMove = 0x0200;
        private const int WmLButtonUp = 0x0202;
        private const int WmCaptureChanged = 0x0215;
        private const int WmCancelMode = 0x001F;
        private const int WmKeyDown = 0x0100;
        private const int VkLButton = 0x01;
        private const int VkRButton = 0x02;
        private const int VkEscape = 0x1B;
        private const int EnumCurrentSettings = -1;
        private const uint SwpNoSize = 0x0001u;
        private const uint SwpNoZOrder = 0x0004u;
        private const uint SwpNoActivate = 0x0010u;
        private const uint SwpNoCopyBits = 0x0100u;
        private const uint SwpNoOwnerZOrder = 0x0200u;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out NativePoint lpPoint);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr SetCapture(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetCapture();

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

        private IntPtr EnterOwnerDpiContext()
        {
            if (disposed || owner == null || owner.IsDisposed || !owner.IsHandleCreated) return IntPtr.Zero;
            try
            {
                IntPtr ctx = GetWindowDpiAwarenessContext(owner.Handle);
                if (ctx != IntPtr.Zero) return SetThreadDpiAwarenessContext(ctx);
            }
            catch (EntryPointNotFoundException) { }
            catch { }
            return IntPtr.Zero;
        }

        private static void RestoreDpiContext(IntPtr prev)
        {
            if (prev == IntPtr.Zero) return;
            try { SetThreadDpiAwarenessContext(prev); }
            catch { }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DevModeW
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
        private static extern bool EnumDisplaySettingsW(string lpszDeviceName, int iModeNum, ref DevModeW lpDevMode);

        private readonly Form owner;
        private readonly Action<bool> onStateChanged;
        private readonly Action flushQueuedTailAction;
        private Timer flushTimer;
        private bool isDragging;
        private bool movePending;
        private bool asyncFlushQueued;
        private bool highResAcquired;
        private bool disposed;
        private int grabOffsetX;
        private int grabOffsetY;
        private int lastX;
        private int lastY;
        private long lastMoveTicks;
        private double minMoveIntervalMs = 6.0;
        private int moveApplyCount;

        internal SmoothWindowDragger(Form owner, Action<bool> onStateChanged = null)
        {
            this.owner = owner;
            this.onStateChanged = onStateChanged;
            this.flushQueuedTailAction = FlushQueuedTail;
            owner.HandleDestroyed += delegate { EndDrag(false); };
            owner.Disposed += delegate { Dispose(); };
        }

        private static bool IsPrimaryDragButtonDown()
        {
            int vk = SystemInformation.MouseButtonsSwapped ? VkRButton : VkLButton;
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        internal bool IsDragging { get { return isDragging; } }

        internal int LastSessionMoveCount { get { return moveApplyCount; } }

        internal static double ComputeCoalesceIntervalMs(int displayHz)
        {
            int hz = (displayHz >= 30 && displayHz <= 360) ? displayHz : 60;
            // Tight 2.0-4.0ms pacing (half VBlank or faster) prevents 60Hz Win10 DWM frame-skip & rubber-band lag
            return Math.Max(2.0, Math.Min(4.0, 500.0 / hz));
        }

        internal static int QueryDisplayRefreshHz(Form form)
        {
            try
            {
                string device = null;
                if (form != null && !form.IsDisposed && form.IsHandleCreated)
                    device = Screen.FromHandle(form.Handle).DeviceName;
                if (string.IsNullOrEmpty(device))
                    device = Screen.PrimaryScreen != null ? Screen.PrimaryScreen.DeviceName : null;
                if (!string.IsNullOrEmpty(device))
                {
                    var dm = new DevModeW();
                    dm.dmSize = (short)Marshal.SizeOf(typeof(DevModeW));
                    if (EnumDisplaySettingsW(device, EnumCurrentSettings, ref dm) &&
                        dm.dmDisplayFrequency >= 30 && dm.dmDisplayFrequency <= 360)
                    {
                        return dm.dmDisplayFrequency;
                    }
                }
            }
            catch { }
            return 60;
        }

        internal void BeginDrag(Point fallbackScreenCursor)
        {
            if (disposed || owner.IsDisposed || !owner.IsHandleCreated) return;
            if (isDragging) EndDrag(false);

            try
            {
                if (GetForegroundWindow() != owner.Handle) owner.Activate();
            }
            catch { }

            IntPtr oldDpiCtx = EnterOwnerDpiContext();
            Point startPt;
            int winX, winY;
            try
            {
                NativePoint cur;
                startPt = GetCursorPos(out cur) ? new Point(cur.X, cur.Y) : fallbackScreenCursor;
                NativeRect wr;
                if (GetWindowRect(owner.Handle, out wr))
                {
                    winX = wr.Left;
                    winY = wr.Top;
                }
                else
                {
                    winX = owner.Left;
                    winY = owner.Top;
                }
            }
            finally
            {
                RestoreDpiContext(oldDpiCtx);
            }

            minMoveIntervalMs = ComputeCoalesceIntervalMs(QueryDisplayRefreshHz(owner));
            grabOffsetX = startPt.X - winX;
            grabOffsetY = startPt.Y - winY;
            lastX = winX;
            lastY = winY;
            lastMoveTicks = 0;
            movePending = false;
            asyncFlushQueued = false;
            moveApplyCount = 0;
            isDragging = true;

            AcquireHighRes();
            EnsureFlushTimer();
            flushTimer.Interval = Math.Max(2, (int)Math.Floor(minMoveIntervalMs));
            flushTimer.Start();

            try { SetCapture(owner.Handle); } catch { }
            if (onStateChanged != null)
            {
                try { onStateChanged(true); } catch { }
            }
        }

        internal void BeginSyntheticDragForTest(Point startCursor, int simulatedHz)
        {
            if (disposed || owner.IsDisposed || !owner.IsHandleCreated) return;
            if (isDragging) EndDrag(false);
            minMoveIntervalMs = ComputeCoalesceIntervalMs(simulatedHz);
            grabOffsetX = startCursor.X - owner.Left;
            grabOffsetY = startCursor.Y - owner.Top;
            lastX = owner.Left;
            lastY = owner.Top;
            lastMoveTicks = 0;
            movePending = false;
            asyncFlushQueued = false;
            moveApplyCount = 0;
            isDragging = true;
            AcquireHighRes();
            if (onStateChanged != null)
            {
                try { onStateChanged(true); } catch { }
            }
        }

        internal bool StepToCursor(Point screenCursor, bool force)
        {
            if (!isDragging || disposed || owner.IsDisposed || !owner.IsHandleCreated) return false;
            long now = Stopwatch.GetTimestamp();
            if (!force && lastMoveTicks != 0)
            {
                double elapsedMs = (now - lastMoveTicks) * 1000.0 / Stopwatch.Frequency;
                if (elapsedMs < minMoveIntervalMs)
                {
                    movePending = true;
                    return false;
                }
            }

            int nx = screenCursor.X - grabOffsetX;
            int ny = screenCursor.Y - grabOffsetY;
            lastMoveTicks = now;
            movePending = false;
            if (nx == lastX && ny == lastY) return false;

            IntPtr oldDpiCtx = EnterOwnerDpiContext();
            try
            {
                SetWindowPos(owner.Handle, IntPtr.Zero, nx, ny, 0, 0,
                    SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpNoOwnerZOrder | SwpNoCopyBits);
            }
            finally
            {
                RestoreDpiContext(oldDpiCtx);
            }
            lastX = nx;
            lastY = ny;
            moveApplyCount++;
            return true;
        }

        internal void EndSyntheticDragForTest(Point finalCursor)
        {
            if (!isDragging) return;
            StepToCursor(finalCursor, true);
            EndDrag(false);
        }

        internal bool HandleWndProc(ref Message m)
        {
            if (!isDragging) return false;

            if (m.Msg == WmMouseMove)
            {
                if (!IsPrimaryDragButtonDown())
                {
                    EndDrag(true);
                    m.Result = IntPtr.Zero;
                    return true;
                }
                long now = Stopwatch.GetTimestamp();
                if (lastMoveTicks == 0 || ((now - lastMoveTicks) * 1000.0 / Stopwatch.Frequency) >= minMoveIntervalMs)
                {
                    FlushLiveCursor(true);
                }
                else
                {
                    movePending = true;
                    QueueImmediateTailFlush();
                }
                m.Result = IntPtr.Zero;
                return true;
            }

            if (m.Msg == WmLButtonUp)
            {
                EndDrag(true);
                m.Result = IntPtr.Zero;
                return true;
            }

            if (m.Msg == WmCaptureChanged || m.Msg == WmCancelMode)
            {
                EndDrag(false);
                return false;
            }

            if (m.Msg == WmKeyDown && (int)(m.WParam.ToInt64() & 0xFFFF) == VkEscape)
            {
                EndDrag(false);
                m.Result = IntPtr.Zero;
                return true;
            }

            return false;
        }

        internal void EndDrag(bool flushFinal)
        {
            if (!isDragging) return;
            if (flushFinal && !disposed && !owner.IsDisposed && owner.IsHandleCreated)
            {
                FlushLiveCursor(true);
            }
            isDragging = false;
            movePending = false;
            asyncFlushQueued = false;
            if (flushTimer != null) flushTimer.Stop();
            ReleaseHighRes();
            if (!owner.IsDisposed && owner.IsHandleCreated)
            {
                try
                {
                    if (GetCapture() == owner.Handle) ReleaseCapture();
                }
                catch { }
            }
            if (onStateChanged != null)
            {
                try { onStateChanged(false); } catch { }
            }
        }

        private void FlushLiveCursor(bool force)
        {
            if (!isDragging || disposed || owner.IsDisposed || !owner.IsHandleCreated) return;
            IntPtr oldDpiCtx = EnterOwnerDpiContext();
            try
            {
                NativePoint pt;
                if (!GetCursorPos(out pt)) return;
                long now = Stopwatch.GetTimestamp();
                if (!force && lastMoveTicks != 0 && ((now - lastMoveTicks) * 1000.0 / Stopwatch.Frequency) < minMoveIntervalMs)
                {
                    movePending = true;
                    return;
                }
                int nx = pt.X - grabOffsetX;
                int ny = pt.Y - grabOffsetY;
                lastMoveTicks = now;
                movePending = false;
                if (nx == lastX && ny == lastY) return;
                SetWindowPos(owner.Handle, IntPtr.Zero, nx, ny, 0, 0,
                    SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpNoOwnerZOrder | SwpNoCopyBits);
                lastX = nx;
                lastY = ny;
                moveApplyCount++;
            }
            finally { RestoreDpiContext(oldDpiCtx); }
        }

        private void QueueImmediateTailFlush()
        {
            if (asyncFlushQueued || flushTimer == null || disposed || owner.IsDisposed || !owner.IsHandleCreated) return;
            asyncFlushQueued = true;
            try
            {
                owner.BeginInvoke(flushQueuedTailAction);
            }
            catch
            {
                asyncFlushQueued = false;
            }
        }

        private void FlushQueuedTail()
        {
            asyncFlushQueued = false;
            if (!isDragging || !movePending || disposed || owner.IsDisposed || !owner.IsHandleCreated) return;
            if (!IsPrimaryDragButtonDown())
            {
                EndDrag(true);
                return;
            }
            long now = Stopwatch.GetTimestamp();
            if (lastMoveTicks == 0 || ((now - lastMoveTicks) * 1000.0 / Stopwatch.Frequency) >= minMoveIntervalMs * 0.75)
            {
                FlushLiveCursor(true);
            }
        }

        private void EnsureFlushTimer()
        {
            if (flushTimer != null) return;
            flushTimer = new Timer { Interval = 4 };
            flushTimer.Tick += delegate
            {
                if (!isDragging || disposed || owner.IsDisposed || !owner.IsHandleCreated)
                {
                    EndDrag(false);
                    return;
                }
                if (!IsPrimaryDragButtonDown())
                {
                    EndDrag(true);
                    return;
                }
                FlushLiveCursor(true);
            };
        }

        private void AcquireHighRes()
        {
            if (highResAcquired) return;
            UiTransition.AcquireGlobalHighRes();
            highResAcquired = true;
        }

        private void ReleaseHighRes()
        {
            if (!highResAcquired) return;
            highResAcquired = false;
            UiTransition.ReleaseGlobalHighRes();
        }

        public void Dispose()
        {
            if (disposed) return;
            EndDrag(false);
            disposed = true;
            if (flushTimer != null)
            {
                flushTimer.Stop();
                flushTimer.Dispose();
                flushTimer = null;
            }
        }
    }
}
