using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using Theme = DualRemote.RemoteTheme;

namespace DualRemote
{
    /// <summary>
    /// 1:1 复刻 BoBo 图标（assets/bobo-logo.png）轮廓与黑白分界的关节动画奶牛猫引擎（v8.2.1 精修版）：
    /// - 严格沿用图标 256×256 基准比例：修长侧颜宾士猫、高过双耳的 J 形弧尾、双尖黑耳与克制收尖的耳间白发丝线、
    ///   纯白斜杏仁负空间眼缝、黑鼻尖、颊后白缺口、腰腹 S 形黑白波浪分界、纯黑后双腿、纯白黑描边前双腿；
    /// - 全姿势统一采用「纯黑底廓优先 + 内嵌裁剪纯白肚胸/吻部」绘制管线，彻底消除颈肩交界 1px 浅缝与黑背抗锯齿白边；
    /// - 动效细节全面升级：非对称自然猫科呼吸曲线、4 节点行波渐变垂尾与偶发梦境尾尖轻弹、6 拍 Catmull-Rom 无顿挫驰骋、
    ///   腾空猫爪自然微屈/触地平踏反馈，以及悬停双耳错拍竖起与平滑睁眼编舞。
    /// </summary>
    internal static class CowCat3DAnimator
    {
        // Strictly faithful 1:1 monochrome ink-on-warm-paper palette (harmonized with Dot Screen & bobo-logo.png)
        private static readonly Color FurBlack = Color.FromArgb(37, 37, 37);         // #252525 exact sampled logo charcoal
        private static readonly Color FurBlackSoft = Color.FromArgb(52, 52, 52);     // subtle far-limb depth separation
        private static readonly Color FurWhite = Color.FromArgb(250, 249, 246);      // #FAF9F6 crisp warm paper white
        private static readonly Color FurWhiteFar = Color.FromArgb(236, 232, 224);   // gentle AO tint for far white foreleg
        private static readonly Color EyeCutoutWhite = Color.FromArgb(254, 254, 254);// #FEFEFE crisp negative-space eye slit

        private struct IconCatPose
        {
            // Canonical 256x256 logo space offsets/angles (ground baseline = 215, body center ~(128, 138))
            internal float BodyPitchDeg;
            internal float SpineArchPx;        // + arches spine up (coiled), - flattens/extends sleek
            internal float StretchX;           // ~0.90..1.12
            internal float SquashY;            // ~0.90..1.08
            internal float HeadPitchDeg;
            internal float HeadOffsetX;
            internal float HeadOffsetY;
            internal float EarTwitchNearDeg;
            internal float EarTwitchFarDeg;
            internal float Blink;              // 0 = open almond slit, 1 = closed hairline
            internal float Breath;             // -1..+1 gentle ribcage expansion
            // Tail spline modulation around canonical J-hook
            internal float TailBaseAngleDeg;   // 0 = canonical upright J-hook; negative tilts further back, positive lifts forward
            internal float TailCurlScale;      // 1.0 = canonical hook, 0.55 = sleeker stretched gallop tail
            internal float TailWavePhase;
            internal float TailWaveAmpPx;
            internal float TailTipFlickPx;     // secondary organic tip lag/flick
            // Paw targets in canonical 256x256 coordinates (relative to body center (128, 138))
            internal PointF FarHindPaw;        // canonical: (-26, +77) -> x=102, y=215
            internal PointF NearHindPaw;       // canonical: (-81, +77) -> x=47,  y=215
            internal PointF FarFrontPaw;       // canonical: (+80, +77) -> x=208, y=215
            internal PointF NearFrontPaw;      // canonical: (+29, +77) -> x=157, y=215
            // Natural midair paw flexion (0 = planted flat on ground matching icon 1:1, 1 = gracefully curled in flight)
            internal float FarHindFlex;
            internal float NearHindFlex;
            internal float FarFrontFlex;
            internal float NearFrontFlex;
            internal bool FlipX;
            internal bool Sitting;
            // World-space contact shadow
            internal bool HasGroundShadow;
            internal PointF ShadowCenterWorld;
            internal float ShadowRadiusX;
            internal float ShadowRadiusY;
            internal float ShadowAlpha;
        }

        private static float Clamp01(float v) { return v < 0f ? 0f : (v > 1f ? 1f : v); }
        private static float Lerp(float a, float b, float t) { return a + (b - a) * t; }
        private static PointF LerpPt(PointF a, PointF b, float t) { return new PointF(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t); }
        private static float SmoothStep(float t) { t = Clamp01(t); return t * t * (3f - 2f * t); }

        /// <summary>
        /// 真实猫科非对称呼吸包络（返回值 0..1）：
        /// 柔缓吸气膨胀（32%）→ 短暂饱满停顿（10%）→ 慵懒深呼气落回（44%）→ 静谧歇息（14%）。
        /// </summary>
        private static float EvaluateFelineBreath(float timeSec, float periodSec)
        {
            float u = (timeSec % periodSec) / periodSec;
            if (u < 0f) u += 1f;
            if (u < 0.32f) return SmoothStep(u / 0.32f);
            if (u < 0.42f) return 1f - 0.04f * SmoothStep((u - 0.32f) / 0.10f);
            if (u < 0.86f) return 0.96f * (1f - SmoothStep((u - 0.42f) / 0.44f));
            return 0f;
        }

        /// <summary>偶发梦境尾尖轻弹（每 ~6.8 秒仅尾梢柔和轻挑回落一次）。</summary>
        private static float EvaluateDreamTailFlick(float timeSec)
        {
            const float period = 6.8f;
            float u = (timeSec + 1.9f) % period;
            if (u < 0f) u += period;
            if (u < period - 0.92f) return 0f;
            float p = (u - (period - 0.92f)) / 0.92f;
            return (float)(Math.Sin(Math.PI * p) * Math.Sin(Math.PI * 1.65 * p));
        }

        /// <summary>周期性 Catmull-Rom 样条插值（关键帧处保持连续速度，彻底消除 SmoothStep 停顿感）。</summary>
        private static float EvaluateCyclicCatmullRom(float[] k, float phase01)
        {
            int n = k.Length;
            float f = phase01 * n;
            int i1 = ((int)Math.Floor(f)) % n;
            if (i1 < 0) i1 += n;
            float t = f - (float)Math.Floor(f);
            int i0 = (i1 + n - 1) % n;
            int i2 = (i1 + 1) % n;
            int i3 = (i1 + 2) % n;
            float p0 = k[i0], p1 = k[i1], p2 = k[i2], p3 = k[i3];
            float t2 = t * t;
            float t3 = t2 * t;
            return 0.5f * ((2f * p1)
                + (-p0 + p2) * t
                + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2
                + (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
        }

        private static PointF EvaluateCyclicCatmullRomPt(PointF[] k, float phase01)
        {
            int n = k.Length;
            float f = phase01 * n;
            int i1 = ((int)Math.Floor(f)) % n;
            if (i1 < 0) i1 += n;
            float t = f - (float)Math.Floor(f);
            int i0 = (i1 + n - 1) % n;
            int i2 = (i1 + 1) % n;
            int i3 = (i1 + 2) % n;
            PointF p0 = k[i0], p1 = k[i1], p2 = k[i2], p3 = k[i3];
            float t2 = t * t;
            float t3 = t2 * t;
            float x = 0.5f * ((2f * p1.X) + (-p0.X + p2.X) * t + (2f * p0.X - 5f * p1.X + 4f * p2.X - p3.X) * t2 + (-p0.X + 3f * p1.X - 3f * p2.X + p3.X) * t3);
            float y = 0.5f * ((2f * p1.Y) + (-p0.Y + p2.Y) * t + (2f * p0.Y - 5f * p1.Y + 4f * p2.Y - p3.Y) * t2 + (-p0.Y + 3f * p1.Y - 3f * p2.Y + p3.Y) * t3);
            return new PointF(x, y);
        }

        /// <summary>自然周期眨眼（含偶发慵懒轻眨变奏，每 3.8 秒轻眨一次）。</summary>
        private static float EvaluateBlink(float timeSec)
        {
            float cyc = timeSec % 3.8f;
            if (cyc < 0f) cyc += 3.8f;
            if (cyc < 3.56f) return 0f;
            float b = (cyc - 3.56f) / 0.24f;
            return (float)Math.Sin(Math.PI * Clamp01(b));
        }

        /// <summary>偶发轻柔竖耳微颤（每 ~4.8 秒轻抖一下）。</summary>
        private static float EvaluateEarTwitch(float timeSec, float periodSec, float phaseOffset)
        {
            float cyc = (timeSec + phaseOffset) % periodSec;
            if (cyc < 0f) cyc += periodSec;
            if (cyc < periodSec - 0.24f) return 0f;
            float u = (cyc - (periodSec - 0.24f)) / 0.24f;
            return (float)Math.Sin(Math.PI * 2.0 * u) * (1f - u * 0.4f);
        }

        /// <summary>两段式解析 IK（bendSign = +1 时前肢肘部自然微向后弯）。</summary>
        private static PointF SolveTwoBoneIk(PointF root, PointF target, float len1, float len2, float bendSign)
        {
            float dx = target.X - root.X;
            float dy = target.Y - root.Y;
            float dist = (float)Math.Sqrt(dx * dx + dy * dy);
            float minDist = Math.Abs(len1 - len2) + 0.5f;
            float maxDist = (len1 + len2) * 0.99f;
            float clamped = Math.Max(minDist, Math.Min(maxDist, dist));
            if (dist < 1e-3f) return new PointF(root.X, root.Y + len1);

            float ux = dx / dist;
            float uy = dy / dist;
            float cosA = (len1 * len1 + clamped * clamped - len2 * len2) / (2f * len1 * clamped);
            cosA = Math.Max(-1f, Math.Min(1f, cosA));
            float sinA = (float)Math.Sqrt(Math.Max(0f, 1f - cosA * cosA));
            float px = -uy * bendSign;
            float py = ux * bendSign;
            return new PointF(
                root.X + (ux * cosA + px * sinA) * len1,
                root.Y + (uy * cosA + py * sinA) * len1);
        }

        private static Color ScaleAlpha(Color c, float opacity)
        {
            int a = (int)Math.Round(c.A * Clamp01(opacity));
            if (a < 0) a = 0;
            if (a > 255) a = 255;
            return Color.FromArgb(a, c.R, c.G, c.B);
        }

        // =====================================================================
        // 1. 1:1 ICO-FAITHFUL STANDING / POISED IDLE POSE (Exact bobo-logo.png)
        // =====================================================================

        /// <summary>
        /// 绘制 1:1 复刻 bobo-logo.png 的原版优雅奶牛猫站立姿态（非对称呼吸、行波 J 尾、眨眼与耳尖微颤）。
        /// groundBottomCenter 为四爪落脚中点，catHeight 为猫体总高（对应图标中 Y=[33..215] 即 182px 高度）。
        /// </summary>
        internal static void DrawIconStandingCowCat(
            Graphics g, PointF groundBottomCenter, float catHeight, float timeSec, bool flipX = false, float opacity = 1f)
        {
            if (catHeight < 8f || opacity <= 0.02f) return;
            float s = catHeight / 182f;
            float breath01 = EvaluateFelineBreath(timeSec, 3.4f);
            float breath = breath01 * 2f - 1f;
            float headNod = (float)Math.Sin(timeSec * 0.95f) * 1.9f + (breath01 - 0.5f) * 1.2f;
            float nearEar = EvaluateEarTwitch(timeSec, 4.9f, 0.3f) * 6.5f;
            float farEar = EvaluateEarTwitch(timeSec, 4.9f, 0.38f) * 4.5f;
            float tailFlick = EvaluateDreamTailFlick(timeSec) * 4.5f;

            var pose = new IconCatPose
            {
                BodyPitchDeg = 0f,
                SpineArchPx = 1.4f * breath,
                StretchX = 1f + 0.008f * breath,
                SquashY = 1f - 0.006f * breath,
                HeadPitchDeg = headNod,
                HeadOffsetX = 0f,
                HeadOffsetY = -1.35f * breath,
                EarTwitchNearDeg = nearEar,
                EarTwitchFarDeg = farEar,
                Blink = EvaluateBlink(timeSec),
                Breath = breath,
                TailBaseAngleDeg = (float)Math.Sin(timeSec * 0.85f) * 1.6f,
                TailCurlScale = 1.0f,
                TailWavePhase = timeSec * 2.15f,
                TailWaveAmpPx = 4.6f,
                TailTipFlickPx = tailFlick,
                // Exact 1:1 bobo-logo.png paw positions relative to body center (128, 138)
                NearHindPaw = new PointF(-81f, 77f),
                FarHindPaw = new PointF(-26f, 77f),
                NearFrontPaw = new PointF(29f, 77f),
                FarFrontPaw = new PointF(80f, 77f),
                FlipX = flipX,
                Sitting = false,
                HasGroundShadow = true,
                ShadowCenterWorld = new PointF(groundBottomCenter.X, groundBottomCenter.Y + 0.6f * s),
                ShadowRadiusX = 86f * s,
                ShadowRadiusY = 7.5f * s,
                ShadowAlpha = opacity * 0.72f
            };

            // Ground baseline y=215 -> body center is 77 canonical px above groundBottomCenter
            DrawIconCatArticulated(g, new PointF(groundBottomCenter.X, groundBottomCenter.Y - 77f * s), s, pose, opacity);
        }

        /// <summary>
        /// 兼容入口：绘制乖巧端坐/轻呼吸的 1:1 图标风格奶牛猫（猫爬架登顶瞭望、未登录小窗、断线等待复用）。
        /// </summary>
        internal static void DrawSittingIdleCowCat(
            Graphics g, PointF seatBottomCenter, float unitSize, float timeSec, bool flipX = false, float lookUpDeg = -4f, float opacity = 1f)
        {
            if (unitSize < 4f || opacity <= 0.02f) return;
            float s = (unitSize * 1.48f) / 182f;
            float breath01 = EvaluateFelineBreath(timeSec, 3.3f);
            float breath = breath01 * 2f - 1f;
            float headNod = (float)Math.Sin(timeSec * 1.05f) * 2.3f + (breath01 - 0.5f) * 1.0f;
            float nearEar = EvaluateEarTwitch(timeSec, 4.7f, 0.2f) * 7.0f;
            float farEar = EvaluateEarTwitch(timeSec, 4.7f, 0.28f) * 5.0f;
            float tailFlick = EvaluateDreamTailFlick(timeSec) * 5.0f;

            var pose = new IconCatPose
            {
                BodyPitchDeg = 0f,
                SpineArchPx = 2.0f * breath,
                StretchX = 1f + 0.010f * breath,
                SquashY = 1f - 0.008f * breath,
                HeadPitchDeg = lookUpDeg + headNod,
                HeadOffsetX = 0f,
                HeadOffsetY = -1.4f * breath,
                EarTwitchNearDeg = nearEar,
                EarTwitchFarDeg = farEar,
                Blink = EvaluateBlink(timeSec),
                Breath = breath,
                TailBaseAngleDeg = 4f + (float)Math.Sin(timeSec * 0.9f) * 1.8f,
                TailCurlScale = 1.0f,
                TailWavePhase = timeSec * 2.25f,
                TailWaveAmpPx = 5.4f,
                TailTipFlickPx = tailFlick,
                FlipX = flipX,
                Sitting = true,
                HasGroundShadow = true,
                ShadowCenterWorld = new PointF(seatBottomCenter.X, seatBottomCenter.Y + 0.5f),
                ShadowRadiusX = unitSize * 0.58f,
                ShadowRadiusY = unitSize * 0.11f,
                ShadowAlpha = opacity * 0.78f
            };

            DrawIconCatArticulated(g, new PointF(seatBottomCenter.X, seatBottomCenter.Y - 77f * s), s, pose, opacity);
        }

        // =====================================================================
        // 2. LOGIN COMPLETE — SLEEPING ON TOP OF THE LOGIN BAR (MAGPIE-STYLE)
        // =====================================================================

        /// <summary>
        /// 完整绘制「登录完成后趴在登录栏顶沿睡觉」的 1:1 奶牛猫（栏顶上方躯干 + 垂在栏沿前方的白爪与黑尾）。
        /// </summary>
        internal static void DrawSleepingOnBarCowCat(
            Graphics g, PointF barRimCenter, float scale, float timeSec, float wakeAmount = 0f, float opacity = 1f)
        {
            DrawSleepingOnBarCatUpper(g, barRimCenter, scale, timeSec, wakeAmount, opacity);
            DrawSleepingOnBarCatRimOverlap(g, barRimCenter, scale, timeSec, wakeAmount, opacity);
        }

        private static float s_cachedSleepTailTime = float.NaN;
        private static float s_cachedSleepTailWake = float.NaN;
        private static PointF[] s_cachedSleepTailNodes;

        private static readonly float[] kGallopLiftPx   = { 23f,   3f,    10f,   19f,   4f,    11f };
        private static readonly float[] kGallopPitchDeg = { -4f,   7.5f,  5.5f,  1.0f,  -9.5f, -12.5f };
        private static readonly float[] kGallopArchPx   = { -9f,   -2f,   7.5f,  14.5f, 4.0f,  -5.5f };
        private static readonly float[] kGallopStretchX = { 1.10f, 1.02f, 0.95f, 0.90f, 0.98f, 1.07f };
        private static readonly float[] kGallopSquashY  = { 0.93f, 0.98f, 1.03f, 1.07f, 1.01f, 0.95f };
        private static readonly float[] kGallopHeadDeg  = { -2.5f, 3.0f,  2.5f,  0.5f,  -3.5f, -5.0f };
        private static readonly float[] kGallopTailDeg  = { -30f,  -18f,  -10f,  -4f,   -14f,  -25f };
        private static readonly float[] kGallopTailCurl = { 0.58f, 0.72f, 0.84f, 0.92f, 0.78f, 0.64f };
        private static readonly PointF[] kGallopNearFront =
        {
            new PointF(92f, 46f), new PointF(50f, 77f), new PointF(24f, 68f),
            new PointF(34f, 57f), new PointF(64f, 46f), new PointF(84f, 42f)
        };
        private static readonly PointF[] kGallopFarFront =
        {
            new PointF(76f, 56f), new PointF(34f, 65f), new PointF(38f, 58f),
            new PointF(52f, 52f), new PointF(82f, 56f), new PointF(90f, 52f)
        };
        private static readonly PointF[] kGallopNearHind =
        {
            new PointF(-96f, 48f), new PointF(-60f, 56f), new PointF(-36f, 60f),
            new PointF(-28f, 61f), new PointF(-54f, 77f), new PointF(-84f, 68f)
        };
        private static readonly PointF[] kGallopFarHind =
        {
            new PointF(-76f, 56f), new PointF(-44f, 60f), new PointF(-32f, 58f),
            new PointF(-44f, 56f), new PointF(-72f, 71f), new PointF(-92f, 60f)
        };

        private static Bitmap s_towerBackdropCache;
        private static int s_towerCacheW;
        private static int s_towerCacheH;
        private static int s_towerCacheScaleQ;
        private static int s_towerCacheStrokeArgb;

        /// <summary>计算 5 节点行波渐变睡猫垂尾坐标（Upper 与 RimOverlap 严格共用，同帧单次计算缓存）。</summary>
        private static PointF[] ComputeSleepingTailNodes(float timeSec, float wake)
        {
            if (s_cachedSleepTailNodes != null && s_cachedSleepTailTime == timeSec && s_cachedSleepTailWake == wake)
                return s_cachedSleepTailNodes;
            float baseAmp = 4.8f + 2.8f * wake;
            float flick = EvaluateDreamTailFlick(timeSec) * (1f - wake * 0.55f);
            float ph = timeSec * 1.25f;
            float s1 = (float)Math.Sin(ph - 0.45f) * baseAmp;
            float s2 = (float)Math.Sin(ph - 1.10f) * baseAmp;
            float s3 = (float)Math.Sin(ph - 1.85f) * baseAmp;
            float s4 = (float)Math.Sin(ph - 2.55f) * baseAmp;
            float wakeCurl = wake * 4.5f;

            var pts = new[]
            {
                new PointF(-72f, -13f),
                new PointF(-95f + s1 * 0.22f, -11.5f),
                new PointF(-102.5f + s2 * 0.55f, 3.0f),
                new PointF(-95.5f + s3 * 0.92f + flick * 3.8f, 19.2f - flick * 2.2f - wakeCurl * 0.35f),
                new PointF(-78.5f + s4 * 1.15f + flick * 8.2f + wakeCurl * 0.6f, 23.0f - flick * 6.2f - wakeCurl)
            };
            s_cachedSleepTailTime = timeSec;
            s_cachedSleepTailWake = wake;
            s_cachedSleepTailNodes = pts;
            return pts;
        }

        /// <summary>
        /// 栏顶上方层（绘制在登录栏顶部留白区中，Y <= barRimCenter.Y + 2）：
        /// 纯黑底廓优先 + 内嵌裁剪纯白 S 波浪肚皮 + 无接缝肩颈桥 + 精致折爪 + 错拍竖耳平滑睁眼 + 轻柔 z z Z。
        /// </summary>
        internal static void DrawSleepingOnBarCatUpper(
            Graphics g, PointF barRimCenter, float scale, float timeSec, float wakeAmount = 0f, float opacity = 1f)
        {
            if (scale <= 0.1f || opacity <= 0.02f) return;
            float wake = Clamp01(wakeAmount);
            float breath01 = EvaluateFelineBreath(timeSec, 4.0f);
            float dreamEar = EvaluateEarTwitch(timeSec, 5.6f, 1.1f) * 5.6f * (1f - wake * 0.6f);
            float s = 0.34f * scale;

            // 1. Delicate warm-ink contact shadow hugging the login bar top border
            int shA = (int)Math.Round(34f * Clamp01(opacity));
            if (shA > 2)
            {
                using (var shPath = new GraphicsPath())
                {
                    shPath.AddEllipse(barRimCenter.X - 88f * s, barRimCenter.Y - 3.5f * s, 178f * s, 7.5f * s);
                    using (var pgb = new PathGradientBrush(shPath))
                    {
                        pgb.CenterColor = Color.FromArgb(shA, 32, 30, 26);
                        pgb.SurroundColors = new[] { Color.FromArgb(0, 32, 30, 26) };
                        g.FillPath(pgb, shPath);
                    }
                }
            }

            GraphicsState save = g.Save();
            try
            {
                g.TranslateTransform(barRimCenter.X, barRimCenter.Y);
                g.ScaleTransform(s, s);

                float inkW = 2.75f;
                float breathLift = 3.8f * breath01;

                // 2. Smooth tapered upper tail arch arching from rump to bar rim (clipped cleanly at rim)
                PointF[] tailPts = ComputeSleepingTailNodes(timeSec, wake);
                GraphicsState tClip = g.Save();
                g.SetClip(new RectangleF(-135f, -45f, 90f, 47.2f));
                using (var tUpper = new Pen(ScaleAlpha(FurBlack, opacity), 13.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawCurve(tUpper, new[] { tailPts[0], tailPts[1], tailPts[2], tailPts[3] }, 0.52f);
                g.Restore(tClip);

                // 3. Sleek, lower, naturally proportioned sleeping tuxedo torso — BLACK FIRST for zero anti-alias halo!
                float headWake = SmoothStep(wake);
                float headPitch = Lerp(12.5f + 1.1f * breath01, -7.5f, headWake);
                float headX = Lerp(56.5f, 54.5f, headWake);
                float headY = Lerp(-17.8f - 0.55f * breath01, -32.5f, headWake);

                using (var bodyPath = new GraphicsPath())
                {
                    // Sleek tapered rump -> graceful feline ribcage -> shoulder contour -> tucked lower chest flush on y = 0
                    bodyPath.AddBezier(
                        -80f, -1.5f,
                        -85f, -29f,
                        -55f, -51.5f - breathLift * 0.65f,
                        -16f, -54.5f - breathLift);
                    bodyPath.AddBezier(
                        -16f, -54.5f - breathLift,
                        16f, -55.5f - breathLift * 0.85f,
                        40f, -45.5f - breathLift * 0.40f,
                        53f, -28f - headWake * 5f);
                    bodyPath.AddBezier(
                        53f, -28f - headWake * 5f,
                        60.5f, -17f,
                        60f, -2.5f,
                        48f, 0f);
                    bodyPath.AddLine(48f, 0f, -77f, 0f);
                    bodyPath.AddBezier(-77f, 0f, -80f, 0f, -80f, -0.8f, -80f, -1.5f);
                    bodyPath.CloseFigure();

                    // Fill solid #252525 black silhouette FIRST (zero pale edge fringe on spine & rump!)
                    using (var blkBr = new SolidBrush(ScaleAlpha(FurBlack, opacity)))
                        g.FillPath(blkBr, bodyPath);

                    // Clip ONLY the iconic 1:1 warm-paper S-wave lower belly inside the torso!
                    GraphicsState clip = g.Save();
                    g.SetClip(bodyPath);
                    using (var whiteBelly = new GraphicsPath())
                    {
                        whiteBelly.AddLine(66f, -24f, 66f, 6f);
                        whiteBelly.AddLine(66f, 6f, -57f, 6f);
                        // Sharp white crescent carving cleanly into the black hind haunch (1:1 bobo-logo.png signature!)
                        whiteBelly.AddBezier(
                            -57f, 6f,
                            -62f, -2f,
                            -59f, -9f,
                            -50f, -14.5f);
                        // Graceful mid-flank S-wave swell lifting softly on inhale
                        whiteBelly.AddBezier(
                            -50f, -14.5f,
                            -30f, -26.5f - breathLift * 0.32f,
                            -12f, -13.5f - breathLift * 0.14f,
                            11f, -11.5f - breathLift * 0.12f);
                        whiteBelly.AddBezier(
                            11f, -11.5f - breathLift * 0.12f,
                            31f, -10.0f,
                            46f, -17.5f,
                            66f, -24f);
                        whiteBelly.CloseFigure();
                        using (var wBr = new SolidBrush(ScaleAlpha(FurWhite, opacity)))
                            g.FillPath(wBr, whiteBelly);
                    }
                    g.Restore(clip);

                    // Crisp ink contour strictly along the white belly & lower chest edge (never double-thickens black spine!)
                    using (var bellyEdge = new GraphicsPath())
                    {
                        bellyEdge.AddBezier(53f, -28f - headWake * 5f, 60.5f, -17f, 60f, -2.5f, 48f, 0f);
                        bellyEdge.AddLine(48f, 0f, -57f, 0f);
                        using (var outline = new Pen(ScaleAlpha(FurBlack, opacity), inkW) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                            g.DrawPath(outline, bellyEdge);
                    }
                }

                // 4. Seamless feline neck bridge (white throat + solid-black nape) fusing torso smoothly into skull at every wake angle!
                using (var throatBridge = new GraphicsPath())
                {
                    throatBridge.AddBezier(
                        headX + 4f, headY - 4f,
                        headX + 18f, headY + 3f,
                        headX + 16f, headY + 12f,
                        56f, -10f);
                    throatBridge.AddLine(56f, -10f, 38f, -8f);
                    throatBridge.AddLine(38f, -8f, headX + 4f, headY - 4f);
                    throatBridge.CloseFigure();
                    using (var wBr = new SolidBrush(ScaleAlpha(FurWhite, opacity)))
                        g.FillPath(wBr, throatBridge);
                }
                if (headWake > 0.08f)
                {
                    using (var throatEdge = new GraphicsPath())
                    {
                        throatEdge.AddBezier(
                            headX + 16.5f, headY + 7.5f,
                            headX + 13.5f, Lerp(headY + 11f, -18f, headWake),
                            58.5f, -15f,
                            57.5f, -7f);
                        using (var oPen = new Pen(ScaleAlpha(FurBlack, opacity), inkW) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawPath(oPen, throatEdge);
                    }
                }
                using (var napeBridge = new GraphicsPath())
                {
                    napeBridge.AddBezier(
                        30f, -48f - breathLift * 0.6f,
                        42f, -45f - headWake * 7f,
                        headX - 10f, headY - 19f,
                        headX + 2f, headY - 16f);
                    napeBridge.AddLine(headX + 2f, headY - 16f, headX + 6f, headY + 4f);
                    napeBridge.AddBezier(
                        headX + 6f, headY + 4f,
                        49f, -13f - headWake * 4f,
                        42f, -18f,
                        28f, -26f);
                    napeBridge.CloseFigure();
                    using (var blkBr = new SolidBrush(ScaleAlpha(FurBlack, opacity)))
                        g.FillPath(blkBr, napeBridge);
                }

                // 5. Sleek tucked white front mitten nestled beneath the chin with a delicate minimalist toe crease
                using (var tuckedPaw = new GraphicsPath())
                {
                    tuckedPaw.AddBezier(45.5f, -1.5f, 44.5f, -11.5f, 59.5f, -13.5f, 71.5f, -9.2f);
                    tuckedPaw.AddBezier(71.5f, -9.2f, 79.5f, -6.2f, 79.0f, 0.2f, 69.5f, 0.5f);
                    tuckedPaw.AddLine(69.5f, 0.5f, 45.5f, 0.5f);
                    tuckedPaw.CloseFigure();
                    using (var wBr = new SolidBrush(ScaleAlpha(FurWhite, opacity)))
                        g.FillPath(wBr, tuckedPaw);
                    using (var oPen = new Pen(ScaleAlpha(FurBlack, opacity), inkW) { LineJoin = LineJoin.Round })
                        g.DrawPath(oPen, tuckedPaw);
                }
                using (var toePen = new Pen(ScaleAlpha(FurBlack, opacity * 0.85f), 1.65f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawBezier(toePen, 68.5f, -5.2f, 71.0f, -3.5f, 72.2f, -1.8f, 72.4f, -0.4f);

                // 6. Exact 1:1 bobo-logo.png Head with staggered ear perk choreography
                float nearEarWake = SmoothStep(wake * 1.40f);
                float farEarWake = SmoothStep((wake - 0.10f) * 1.35f);
                float nearEarDeg = Lerp(-13.5f, 5.5f, nearEarWake) + dreamEar;
                float farEarDeg = Lerp(-9.5f, 6.5f, farEarWake) + dreamEar * 0.72f;

                GraphicsState headSave = g.Save();
                g.TranslateTransform(headX, headY);
                g.RotateTransform(headPitch);
                g.ScaleTransform(0.93f, 0.93f);
                DrawIconHead1to1(g, nearEarDeg, farEarDeg, 0f, true, wake, opacity);
                g.Restore(headSave);

                // 7. Minimal floating warm-ink "z  z  Z" dream wisps (fade away softly when hovered/awake)
                float zVis = (1f - wake) * opacity;
                if (zVis > 0.08f)
                {
                    DrawSleepZzzWisps(g, new PointF(95f, -41f), timeSec, zVis);
                }
            }
            finally
            {
                g.Restore(save);
            }
        }

        /// <summary>
        /// 栏沿前方叠加层（绘制在登录栏卡片内部最顶缘 Y >= 0）：
        /// 渲染与栏顶完全相切的 4 段渐变黑尾垂落微摆 + 纤巧垂挂白前爪与细微爪瓣刻线。
        /// </summary>
        internal static void DrawSleepingOnBarCatRimOverlap(
            Graphics g, PointF barRimCenter, float scale, float timeSec, float wakeAmount = 0f, float opacity = 1f)
        {
            if (scale <= 0.1f || opacity <= 0.02f) return;
            float wake = Clamp01(wakeAmount);
            float breath01 = EvaluateFelineBreath(timeSec, 4.0f);
            float s = 0.34f * scale;
            float pawBob = (breath01 - 0.5f) * 1.8f;

            GraphicsState save = g.Save();
            try
            {
                g.TranslateTransform(barRimCenter.X, barRimCenter.Y);
                g.ScaleTransform(s, s);

                float inkW = 2.75f;
                PointF[] tailPts = ComputeSleepingTailNodes(timeSec, wake);

                // 1. Continuous traveling-wave tapered black tail over left rim (clipped cleanly to y >= -0.5)
                GraphicsState tClip = g.Save();
                g.SetClip(new RectangleF(-135f, -0.6f, 100f, 52f));
                using (var shPen = new Pen(ScaleAlpha(Color.FromArgb(24, 28, 25, 22), opacity), 14.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    GraphicsState ts = g.Save();
                    g.TranslateTransform(2.0f, 2.8f);
                    g.DrawCurve(shPen, new[] { tailPts[1], tailPts[2], tailPts[3], tailPts[4] }, 0.54f);
                    g.Restore(ts);
                }
                using (var midPen = new Pen(ScaleAlpha(FurBlack, opacity), 13.0f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                using (var tipPen = new Pen(ScaleAlpha(FurBlack, opacity), 11.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    g.DrawCurve(midPen, new[] { tailPts[1], tailPts[2], tailPts[3] }, 0.52f);
                    g.DrawCurve(tipPen, new[] { tailPts[2], tailPts[3], tailPts[4] }, 0.55f);
                }
                g.Restore(tClip);

                // 2. Gracefully tapered dangling white ink-outlined front paw with soft shadow & delicate toe ticks
                using (var dangPaw = new GraphicsPath())
                {
                    dangPaw.AddBezier(
                        63.5f, -1.5f,
                        70.5f, 4.5f,
                        76.5f, 12.2f + pawBob,
                        76.0f, 19.2f + pawBob);
                    dangPaw.AddBezier(
                        76.0f, 19.2f + pawBob,
                        75.5f, 25.0f + pawBob,
                        66.2f, 25.0f + pawBob,
                        63.5f, 19.2f + pawBob);
                    dangPaw.AddBezier(
                        63.5f, 19.2f + pawBob,
                        61.2f, 13.5f + pawBob * 0.6f,
                        56.2f, 5.2f,
                        53.0f, -1.5f);
                    dangPaw.CloseFigure();

                    using (var shBr = new SolidBrush(ScaleAlpha(Color.FromArgb(24, 28, 25, 22), opacity)))
                    {
                        GraphicsState ps = g.Save();
                        g.TranslateTransform(1.8f, 2.6f);
                        g.FillPath(shBr, dangPaw);
                        g.Restore(ps);
                    }

                    using (var wBr = new SolidBrush(ScaleAlpha(FurWhite, opacity)))
                        g.FillPath(wBr, dangPaw);
                    using (var oPen = new Pen(ScaleAlpha(FurBlack, opacity), inkW) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawBezier(oPen, 63.5f, 0f, 70.5f, 4.8f, 76.5f, 12.2f + pawBob, 76.0f, 19.2f + pawBob);
                        g.DrawBezier(oPen, 76.0f, 19.2f + pawBob, 75.5f, 25.0f + pawBob, 66.2f, 25.0f + pawBob, 63.5f, 19.2f + pawBob);
                        g.DrawBezier(oPen, 63.5f, 19.2f + pawBob, 61.2f, 13.5f + pawBob * 0.6f, 56.2f, 5.2f, 53.5f, 0f);
                    }
                    // Subtle feline toe division ticks
                    using (var toePen = new Pen(ScaleAlpha(FurBlack, opacity * 0.80f), 1.55f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawLine(toePen, 67.8f, 20.6f + pawBob, 68.1f, 23.4f + pawBob);
                        g.DrawLine(toePen, 72.1f, 20.1f + pawBob, 72.7f, 22.9f + pawBob);
                    }
                }
            }
            finally
            {
                g.Restore(save);
            }
        }

        private static void DrawSleepZzzWisps(Graphics g, PointF origin, float timeSec, float opacity)
        {
            const float cycle = 3.2f;
            for (int i = 0; i < 3; i++)
            {
                float phase = ((timeSec / cycle) + i * 0.33f) % 1f;
                if (phase < 0f) phase += 1f;
                float fade = phase < 0.22f ? (phase / 0.22f) : (phase > 0.72f ? ((1f - phase) / 0.28f) : 1f);
                int alpha = (int)Math.Round(135f * fade * Clamp01(opacity));
                if (alpha < 6) continue;

                float zx = origin.X + phase * 28f + (float)Math.Sin(phase * Math.PI * 2.0 + i) * 4.2f;
                float zy = origin.Y - phase * 31f;
                float sz = Lerp(8.2f, 13.8f, phase);
                using (var zPen = new Pen(Color.FromArgb(alpha, 88, 84, 76), Math.Max(1.75f, sz * 0.18f))
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                })
                {
                    g.DrawLines(zPen, new[]
                    {
                        new PointF(zx, zy),
                        new PointF(zx + sz, zy),
                        new PointF(zx, zy + sz),
                        new PointF(zx + sz, zy + sz)
                    });
                }
            }
        }

        // =====================================================================
        // 3. CONNECTION STAGE: 1:1 ICO COW-CAT 6-PHASE CATMULL-ROM GALLOP
        // =====================================================================

        /// <summary>
        /// 绘制连接阶段：1:1 图标造型奶牛猫 6 拍 Catmull-Rom 流畅驰骋动画（零停顿脊柱波浪 + 腾空猫爪微屈/落地平踏）。
        /// </summary>
        internal static void DrawGallopingCowCat(
            Graphics g, PointF p0, PointF p1, float pathT, float timeSec, float scale, Color accentInk, float opacity = 1f)
        {
            if (opacity <= 0.02f) return;
            float edgeFade = 1f;
            if (pathT < 0.08f) edgeFade = Math.Max(0.05f, pathT / 0.08f);
            else if (pathT > 0.92f) edgeFade = Math.Max(0.05f, (1f - pathT) / 0.08f);
            float alpha = Clamp01(opacity * edgeFade);

            PointF trackPt = NativeStreamForm.EvaluateElasticBezierPoint(p0, p1, pathT);
            PointF nextPt = NativeStreamForm.EvaluateElasticBezierPoint(p0, p1, Math.Min(1f, pathT + 0.02f));
            float slopeDeg = (float)(Math.Atan2(nextPt.Y - trackPt.Y, Math.Max(1f, nextPt.X - trackPt.X)) * (180.0 / Math.PI));
            slopeDeg = Math.Max(-12f, Math.Min(12f, slopeDeg));

            // 1. Minimalist ink paw prints trailing along the link track
            using (var pawBr = new SolidBrush(Color.Black))
            {
                for (int i = 5; i >= 1; i--)
                {
                    float st = pathT - i * 0.062f;
                    if (st <= 0.02f || st >= 0.96f) continue;
                    float sf = (1f - i * 0.16f) * alpha;
                    if (sf <= 0.04f) continue;
                    PointF sp = NativeStreamForm.EvaluateElasticBezierPoint(p0, p1, st);
                    float yOff = ((i % 2 == 0) ? -1.1f : 1.1f) * scale;
                    float pr = (1.6f - i * 0.14f) * scale;
                    pawBr.Color = Color.FromArgb((int)Math.Round(64f * sf), accentInk);
                    g.FillEllipse(pawBr, sp.X - pr, sp.Y + yOff - pr, pr * 2f, pr * 2f);
                    g.FillEllipse(pawBr, sp.X - pr * 1.8f, sp.Y + yOff - pr * 1.1f, pr * 0.9f, pr * 0.9f);
                    g.FillEllipse(pawBr, sp.X + pr * 0.8f, sp.Y + yOff - pr * 1.1f, pr * 0.9f, pr * 0.9f);
                }
            }

            // 2. Smooth 6-phase cyclic Catmull-Rom rotary feline gallop keyframes
            const float stridePeriodSec = 0.58f;
            float phase01 = (timeSec / stridePeriodSec) % 1f;
            if (phase01 < 0f) phase01 += 1f;

            // Phases: 0=Extended Flight, 1=Front Touchdown, 2=Front Vault, 3=Gathered Suspension, 4=Hind Plant, 5=Hind Launch
            float s = 0.245f * scale;
            float liftPx = Math.Max(0f, EvaluateCyclicCatmullRom(kGallopLiftPx, phase01));
            float bodyCenterY = trackPt.Y - (77f + liftPx) * s;
            float maxPawY = (trackPt.Y - bodyCenterY) / s - 1.5f;

            PointF nf = ClampPawY(EvaluateCyclicCatmullRomPt(kGallopNearFront, phase01), maxPawY);
            PointF ff = ClampPawY(EvaluateCyclicCatmullRomPt(kGallopFarFront, phase01), maxPawY);
            PointF nh = ClampPawY(EvaluateCyclicCatmullRomPt(kGallopNearHind, phase01), maxPawY);
            PointF fh = ClampPawY(EvaluateCyclicCatmullRomPt(kGallopFarHind, phase01), maxPawY);

            // Subtle push-off puff at hind launch (phases 4.6..5.7)
            if (phase01 >= 0.72f && phase01 <= 0.94f && alpha > 0.25f)
            {
                float puffT = (phase01 - 0.72f) / 0.22f;
                int puffA = (int)Math.Round(44f * (1f - puffT) * alpha);
                if (puffA > 3)
                {
                    float r1 = (2.0f + puffT * 3.4f) * scale;
                    using (var puffBr = new SolidBrush(Color.FromArgb(puffA, 138, 132, 122)))
                        g.FillEllipse(puffBr, trackPt.X - (14f + puffT * 9f) * scale - r1, trackPt.Y - r1 * 1.05f, r1 * 2.2f, r1 * 1.2f);
                }
            }

            float airNorm = Clamp01(liftPx / 25f);
            float stretchX = EvaluateCyclicCatmullRom(kGallopStretchX, phase01);
            float earLag = (float)Math.Sin(phase01 * Math.PI * 2.0 - 0.65) * 6.0f;
            var pose = new IconCatPose
            {
                BodyPitchDeg = slopeDeg + EvaluateCyclicCatmullRom(kGallopPitchDeg, phase01),
                SpineArchPx = EvaluateCyclicCatmullRom(kGallopArchPx, phase01),
                StretchX = stretchX,
                SquashY = EvaluateCyclicCatmullRom(kGallopSquashY, phase01),
                HeadPitchDeg = slopeDeg * 0.45f + EvaluateCyclicCatmullRom(kGallopHeadDeg, phase01),
                HeadOffsetX = 4.5f * (stretchX - 1f),
                HeadOffsetY = -2.4f * airNorm,
                EarTwitchNearDeg = earLag,
                EarTwitchFarDeg = earLag * 0.75f,
                Blink = EvaluateBlink(timeSec),
                TailBaseAngleDeg = EvaluateCyclicCatmullRom(kGallopTailDeg, phase01),
                TailCurlScale = Clamp01(EvaluateCyclicCatmullRom(kGallopTailCurl, phase01)),
                TailWavePhase = timeSec * 8.6f,
                TailWaveAmpPx = 8.2f,
                TailTipFlickPx = (float)Math.Sin(phase01 * Math.PI * 2.0 - 1.2) * 5.0f,
                FarFrontPaw = ff,
                NearFrontPaw = nf,
                FarHindPaw = fh,
                NearHindPaw = nh,
                FarFrontFlex = Clamp01((maxPawY - ff.Y) / 14f),
                NearFrontFlex = Clamp01((maxPawY - nf.Y) / 14f),
                FarHindFlex = Clamp01((maxPawY - fh.Y) / 14f),
                NearHindFlex = Clamp01((maxPawY - nh.Y) / 14f),
                FlipX = false,
                Sitting = false,
                HasGroundShadow = true,
                ShadowCenterWorld = new PointF(trackPt.X, trackPt.Y + 0.5f * scale),
                ShadowRadiusX = (84f - 19f * airNorm) * s,
                ShadowRadiusY = (7.5f - 2.2f * airNorm) * s,
                ShadowAlpha = alpha * (0.78f - 0.35f * airNorm)
            };

            DrawIconCatArticulated(g, new PointF(trackPt.X, bodyCenterY), s, pose, alpha);
        }

        private static PointF ClampPawY(PointF p, float maxY)
        {
            return p.Y > maxY ? new PointF(p.X, maxY) : p;
        }

        // =====================================================================
        // 4. CROSS-NET LOGIN STAGE: 1:1 ICO COW-CAT CLIMBING WARM-INK CAT TOWER
        // =====================================================================

        private static Bitmap GetCachedTowerBackdrop(int bw, int bh, float scale)
        {
            int scaleQ = (int)Math.Round(scale * 100f);
            int strokeArgb = Theme.Stroke.ToArgb();
            if (s_towerBackdropCache != null && s_towerCacheW == bw && s_towerCacheH == bh &&
                s_towerCacheScaleQ == scaleQ && s_towerCacheStrokeArgb == strokeArgb)
            {
                return s_towerBackdropCache;
            }
            var bmp = new Bitmap(bw, bh, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            try
            {
                using (Graphics bg = Graphics.FromImage(bmp))
                {
                    bg.SmoothingMode = SmoothingMode.AntiAlias;
                    bg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    bg.Clear(Color.Transparent);
                    var localRect = new RectangleF(0f, 0f, bw, bh);
                    float stageR = 10f * scale;
                    using (var stagePath = Theme.Round(localRect, stageR))
                    {
                        using (var bgGrad = new LinearGradientBrush(
                            localRect,
                            Color.FromArgb(250, 247, 240),
                            Color.FromArgb(241, 236, 224),
                            LinearGradientMode.Vertical))
                        {
                            bg.FillPath(bgGrad, stagePath);
                        }
                        GraphicsState clipSave = bg.Save();
                        bg.SetClip(stagePath);

                        float floorY = localRect.Bottom - 8.5f * scale;
                        float postX = localRect.Width * 0.55f;
                        float postW = 9.0f * scale;
                        float lowPlatY = localRect.Height * 0.69f;
                        float midPlatY = localRect.Height * 0.49f;
                        float topPlatY = localRect.Height * 0.29f;
                        var p1Rect = new RectangleF(localRect.Width * 0.26f, lowPlatY, localRect.Width * 0.30f, 6.0f * scale);
                        var p2Rect = new RectangleF(postX + postW * 0.30f, midPlatY, localRect.Width * 0.33f, 6.0f * scale);
                        var topRect = new RectangleF(localRect.Width * 0.16f, topPlatY, localRect.Width * 0.48f, 6.8f * scale);

                        using (var floorSh = new SolidBrush(Color.FromArgb(22, 37, 35, 31)))
                            bg.FillEllipse(floorSh, 8f * scale, floorY - 2f * scale, localRect.Width - 16f * scale, 6.2f * scale);

                        var postRect = new RectangleF(postX - postW * 0.5f, topRect.Bottom - 1f * scale, postW, Math.Max(8f, floorY - 5f * scale - (topRect.Bottom - 1f * scale)));
                        using (var postBr = new SolidBrush(Color.FromArgb(228, 220, 204)))
                            bg.FillRectangle(postBr, postRect);
                        using (var ropePen = new Pen(Color.FromArgb(120, 148, 138, 120), 0.95f * scale))
                        {
                            for (float ry = postRect.Y + 3.5f * scale; ry < postRect.Bottom - 2.5f * scale; ry += 4.6f * scale)
                                bg.DrawLine(ropePen, postRect.X + 0.8f, ry, postRect.Right - 0.8f, ry + 2.0f * scale);
                        }
                        using (var postRim = new Pen(Color.FromArgb(140, 96, 90, 80), 0.95f))
                            bg.DrawRectangle(postRim, postRect.X, postRect.Y, postRect.Width, postRect.Height);

                        DrawEditorialPlatform(bg, new RectangleF(8f * scale, floorY - 6f * scale, localRect.Width - 16f * scale, 6.0f * scale), true, scale);
                        DrawEditorialPlatform(bg, p1Rect, false, scale);
                        DrawEditorialPlatform(bg, p2Rect, false, scale);
                        DrawEditorialPlatform(bg, topRect, false, scale);

                        float antX = topRect.Left + 8.5f * scale;
                        float antBaseY = topRect.Y + 0.5f * scale;
                        float antTipY = topRect.Y - 12.2f * scale;
                        using (var stemPen = new Pen(Color.FromArgb(95, 92, 86), 1.45f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            bg.DrawLine(stemPen, antX, antBaseY, antX, antTipY);
                        using (var capBr = new SolidBrush(Color.FromArgb(130, 126, 118)))
                            bg.FillEllipse(capBr, antX - 2.5f * scale, antBaseY - 1.3f * scale, 5.0f * scale, 2.2f * scale);

                        bg.Restore(clipSave);
                    }
                }
            }
            catch
            {
                bmp.Dispose();
                return null;
            }
            Bitmap old = s_towerBackdropCache;
            s_towerBackdropCache = bmp;
            s_towerCacheW = bw;
            s_towerCacheH = bh;
            s_towerCacheScaleQ = scaleQ;
            s_towerCacheStrokeArgb = strokeArgb;
            if (old != null) { try { old.Dispose(); } catch { } }
            return bmp;
        }

        /// <summary>
        /// 绘制「跨网登录中」专属 1:1 图标奶牛猫爬猫爬架舞台（Dot Screen 暖纸与炭墨风格，静态猫爬架离屏缓存，5 阶段零碰撞攀爬编舞）。
        /// </summary>
        internal static void DrawCatTreeClimbingScene(
            Graphics g, RectangleF stageRect, float timeSec, bool hasAuthUrl, float scale)
        {
            if (stageRect.Width < 12f || stageRect.Height < 12f || scale <= 0.1f) return;
            float stageR = 10f * scale;
            int bw = Math.Max(16, (int)Math.Ceiling(stageRect.Width));
            int bh = Math.Max(16, (int)Math.Ceiling(stageRect.Height));
            Bitmap cachedBg = GetCachedTowerBackdrop(bw, bh, scale);

            using (var stagePath = Theme.Round(stageRect, stageR))
            {
                if (cachedBg != null)
                {
                    g.DrawImageUnscaled(cachedBg, (int)Math.Round(stageRect.X), (int)Math.Round(stageRect.Y));
                }
                else
                {
                    using (var bgGrad = new LinearGradientBrush(
                        stageRect,
                        Color.FromArgb(250, 247, 240),
                        Color.FromArgb(241, 236, 224),
                        LinearGradientMode.Vertical))
                    {
                        g.FillPath(bgGrad, stagePath);
                    }
                }

                GraphicsState clipSave = g.Save();
                g.SetClip(stagePath);

                float floorY = stageRect.Bottom - 8.5f * scale;
                float baseTopY = floorY - 6.0f * scale;
                float postX = stageRect.X + stageRect.Width * 0.55f;
                float postW = 9.0f * scale;

                float lowPlatY = stageRect.Y + stageRect.Height * 0.69f;
                float midPlatY = stageRect.Y + stageRect.Height * 0.49f;
                float topPlatY = stageRect.Y + stageRect.Height * 0.29f;

                var p1Rect = new RectangleF(stageRect.X + stageRect.Width * 0.26f, lowPlatY, stageRect.Width * 0.30f, 6.0f * scale);
                var p2Rect = new RectangleF(postX + postW * 0.30f, midPlatY, stageRect.Width * 0.33f, 6.0f * scale);
                var topRect = new RectangleF(stageRect.X + stageRect.Width * 0.16f, topPlatY, stageRect.Width * 0.48f, 6.8f * scale);

                // Only dynamic tower elements (swinging pom-pom toy + breathing beacon orb) redraw per frame
                DrawEditorialCatTowerDynamic(g, p2Rect, topRect, timeSec, hasAuthUrl, scale);

                float catScale = 0.165f * scale;
                float catUnit = 16.5f * scale;
                float launchX = stageRect.X + stageRect.Width * 0.16f;
                float p1LandX = p1Rect.X + p1Rect.Width * 0.56f;
                float p2LandX = p2Rect.X + p2Rect.Width * 0.52f;
                float topSitX = topRect.X + topRect.Width * 0.60f;

                if (hasAuthUrl)
                {
                    float lookTrack = -8f + 4f * (float)Math.Sin(timeSec * 1.8f);
                    DrawSittingIdleCowCat(g, new PointF(topSitX, topPlatY + 0.5f * scale), catUnit * 1.05f, timeSec, true, lookTrack, 1f);
                }
                else
                {
                    const float cycleSec = 6.4f;
                    float cyc = (timeSec % cycleSec) / cycleSec;

                    if (cyc < 0.16f)
                    {
                        // Phase 1: Pre-jump coil on open left floor gazing up at Platform 1
                        float t = cyc / 0.16f;
                        float coil = SmoothStep(t < 0.72f ? t / 0.72f : 1f);
                        float wiggle = (float)Math.Sin(t * Math.PI * 4.0) * 5f * coil;
                        float cy = baseTopY - (77f - 14f * coil) * catScale;
                        float maxY = (baseTopY - cy) / catScale - 2f;
                        var pose = new IconCatPose
                        {
                            BodyPitchDeg = -13f * coil,
                            SpineArchPx = 12f * coil,
                            StretchX = 1.0f - 0.08f * coil,
                            SquashY = 1.0f - 0.08f * coil,
                            HeadPitchDeg = -22f * coil,
                            HeadOffsetX = 6f * coil,
                            HeadOffsetY = 6f * coil,
                            EarTwitchNearDeg = -4f * coil,
                            EarTwitchFarDeg = -3f * coil,
                            Blink = EvaluateBlink(timeSec),
                            TailBaseAngleDeg = -8f * coil,
                            TailCurlScale = 0.92f,
                            TailWavePhase = timeSec * 7.0f,
                            TailWaveAmpPx = 8f,
                            NearFrontPaw = ClampPawY(new PointF(46f, 75f), maxY),
                            FarFrontPaw = ClampPawY(new PointF(68f, 74f), maxY),
                            NearHindPaw = ClampPawY(new PointF(-66f + wiggle, 76f), maxY),
                            FarHindPaw = ClampPawY(new PointF(-36f - wiggle, 76f), maxY),
                            FlipX = false,
                            Sitting = false,
                            HasGroundShadow = true,
                            ShadowCenterWorld = new PointF(launchX, baseTopY + 0.3f * scale),
                            ShadowRadiusX = 82f * catScale,
                            ShadowRadiusY = 8f * catScale,
                            ShadowAlpha = 0.80f
                        };
                        DrawIconCatArticulated(g, new PointF(launchX, cy), catScale, pose, 1f);
                    }
                    else if (cyc < 0.35f)
                    {
                        // Phase 2: Agile spring leap arc Floor -> Platform 1
                        float t = (cyc - 0.16f) / 0.19f;
                        float e = SmoothStep(t);
                        float air = (float)Math.Sin(Math.PI * t);
                        float x = Lerp(launchX, p1LandX, e);
                        float y = Lerp(baseTopY - 75f * catScale, lowPlatY - 77f * catScale, e) - air * 14f * scale;
                        float landSquash = t > 0.80f ? (float)Math.Sin(((t - 0.80f) / 0.20f) * Math.PI) : 0f;
                        float surfY = (x >= p1Rect.X - 2f * scale) ? lowPlatY : baseTopY;
                        float distAbove = Math.Max(0f, (surfY - (y + 77f * catScale)) / (24f * scale));

                        var pose = new IconCatPose
                        {
                            BodyPitchDeg = Lerp(-28f, 8f, t) * (1f - landSquash),
                            SpineArchPx = -10f * air + 8f * landSquash,
                            StretchX = 1.0f + 0.11f * air - 0.06f * landSquash,
                            SquashY = 1.0f - 0.06f * air - 0.06f * landSquash,
                            HeadPitchDeg = Lerp(-14f, 2f, t),
                            EarTwitchNearDeg = -5f * (float)Math.Cos(Math.PI * t),
                            EarTwitchFarDeg = -4f * (float)Math.Cos(Math.PI * t),
                            TailBaseAngleDeg = -22f * air,
                            TailCurlScale = 0.72f + 0.25f * (1f - air),
                            TailWavePhase = timeSec * 7.6f,
                            TailWaveAmpPx = 6f,
                            FarFrontPaw = LerpPt(new PointF(84f, 38f), new PointF(64f, 74f), e),
                            NearFrontPaw = LerpPt(new PointF(92f, 30f), new PointF(40f, 76f), e),
                            FarHindPaw = LerpPt(new PointF(-84f, 66f), new PointF(-36f, 75f), e),
                            NearHindPaw = LerpPt(new PointF(-96f, 72f), new PointF(-64f, 76f), e),
                            FarFrontFlex = air * 0.85f,
                            NearFrontFlex = air * 0.90f,
                            FarHindFlex = air * 0.75f,
                            NearHindFlex = air * 0.85f,
                            FlipX = false,
                            Sitting = false,
                            HasGroundShadow = true,
                            ShadowCenterWorld = new PointF(x, surfY + 0.3f * scale),
                            ShadowRadiusX = 80f * catScale * Math.Max(0.45f, 1f - 0.35f * distAbove),
                            ShadowRadiusY = 7.5f * catScale * Math.Max(0.45f, 1f - 0.35f * distAbove),
                            ShadowAlpha = Math.Max(0.18f, 0.78f * (1f - 0.55f * distAbove))
                        };
                        DrawIconCatArticulated(g, new PointF(x, y), catScale, pose, 1f);
                    }
                    else if (cyc < 0.62f)
                    {
                        // Phase 3: Nimble sisal post climb & vault onto Platform 2
                        float t = (cyc - 0.35f) / 0.27f;
                        float climbPhase = t * (float)(Math.PI * 4.5);
                        float lReach = (float)Math.Sin(climbPhase);
                        float rReach = (float)Math.Sin(climbPhase + Math.PI);
                        float x, y, pitch;
                        if (t < 0.68f)
                        {
                            float ct = SmoothStep(t / 0.68f);
                            x = Lerp(p1LandX + 4f * scale, postX + 4.5f * scale, Math.Min(1f, ct * 1.4f));
                            y = Lerp(lowPlatY - 75f * catScale, midPlatY - 75f * catScale, ct);
                            pitch = -42f;
                        }
                        else
                        {
                            float vt = SmoothStep((t - 0.68f) / 0.32f);
                            x = Lerp(postX + 4.5f * scale, p2LandX, vt);
                            y = midPlatY - 77f * catScale - (float)Math.Sin(Math.PI * vt) * 5.5f * scale;
                            pitch = Lerp(-42f, 4f, vt);
                        }

                        var pose = new IconCatPose
                        {
                            BodyPitchDeg = pitch,
                            SpineArchPx = 4f * (float)Math.Sin(climbPhase * 2f),
                            StretchX = 1.03f,
                            SquashY = 0.97f,
                            HeadPitchDeg = Math.Min(0f, pitch * 0.45f),
                            EarTwitchNearDeg = 4f * lReach,
                            EarTwitchFarDeg = 3f * lReach,
                            TailBaseAngleDeg = -10f + 8f * lReach,
                            TailCurlScale = 0.88f,
                            TailWavePhase = timeSec * 8.2f,
                            TailWaveAmpPx = 6.5f,
                            FarFrontPaw = new PointF(64f + 16f * lReach, 40f - 12f * lReach),
                            NearFrontPaw = new PointF(70f + 16f * rReach, 46f - 12f * rReach),
                            FarHindPaw = new PointF(-48f + 14f * rReach, 62f - 10f * rReach),
                            NearHindPaw = new PointF(-66f + 14f * lReach, 68f - 10f * lReach),
                            FarFrontFlex = 0.55f,
                            NearFrontFlex = 0.55f,
                            FarHindFlex = 0.45f,
                            NearHindFlex = 0.45f,
                            FlipX = false,
                            Sitting = false,
                            HasGroundShadow = t >= 0.68f,
                            ShadowCenterWorld = new PointF(x, midPlatY + 0.3f * scale),
                            ShadowRadiusX = 74f * catScale,
                            ShadowRadiusY = 7f * catScale,
                            ShadowAlpha = t >= 0.68f ? 0.68f : 0f
                        };
                        DrawIconCatArticulated(g, new PointF(x, y), catScale, pose, 1f);
                    }
                    else if (cyc < 0.79f)
                    {
                        // Phase 4: Graceful arc hop UP-LEFT from P2 onto Top Lookout Platform
                        float t = (cyc - 0.62f) / 0.17f;
                        float e = SmoothStep(t);
                        float air = (float)Math.Sin(Math.PI * t);
                        float x = Lerp(p2LandX, topSitX, e);
                        float y = Lerp(midPlatY - 77f * catScale, topPlatY - 77f * catScale, e) - air * 13.5f * scale;
                        float landSquash = t > 0.80f ? (float)Math.Sin(((t - 0.80f) / 0.20f) * Math.PI) : 0f;
                        float surfY = (x <= topRect.Right + 2f * scale) ? topPlatY : midPlatY;
                        float maxPawY = Math.Min(77f, (surfY - y) / catScale - 2f);
                        float distAbove = Math.Max(0f, (surfY - (y + 77f * catScale)) / (24f * scale));

                        var pose = new IconCatPose
                        {
                            BodyPitchDeg = Lerp(-26f, 6f, t) * (1f - landSquash),
                            SpineArchPx = -9f * air + 7f * landSquash,
                            StretchX = 1.0f + 0.10f * air - 0.06f * landSquash,
                            SquashY = 1.0f - 0.06f * air - 0.06f * landSquash,
                            HeadPitchDeg = Lerp(-12f, 0f, t),
                            EarTwitchNearDeg = -4.5f * (float)Math.Cos(Math.PI * t),
                            EarTwitchFarDeg = -3.5f * (float)Math.Cos(Math.PI * t),
                            TailBaseAngleDeg = -18f * air,
                            TailCurlScale = 0.78f + 0.20f * (1f - air),
                            TailWavePhase = timeSec * 7.8f,
                            TailWaveAmpPx = 6f,
                            FarFrontPaw = ClampPawY(LerpPt(new PointF(80f, 38f), new PointF(56f, 74f), e), maxPawY),
                            NearFrontPaw = ClampPawY(LerpPt(new PointF(88f, 30f), new PointF(36f, 75f), e), maxPawY),
                            FarHindPaw = ClampPawY(LerpPt(new PointF(-76f, 60f), new PointF(-36f, 74f), e), maxPawY),
                            NearHindPaw = ClampPawY(LerpPt(new PointF(-88f, 66f), new PointF(-60f, 75f), e), maxPawY),
                            FarFrontFlex = air * 0.85f,
                            NearFrontFlex = air * 0.90f,
                            FarHindFlex = air * 0.75f,
                            NearHindFlex = air * 0.85f,
                            FlipX = true,
                            Sitting = false,
                            HasGroundShadow = true,
                            ShadowCenterWorld = new PointF(x, surfY + 0.3f * scale),
                            ShadowRadiusX = 76f * catScale * Math.Max(0.45f, 1f - 0.32f * distAbove),
                            ShadowRadiusY = 7f * catScale * Math.Max(0.45f, 1f - 0.32f * distAbove),
                            ShadowAlpha = Math.Max(0.18f, 0.76f * (1f - 0.55f * distAbove))
                        };
                        DrawIconCatArticulated(g, new PointF(x, y), catScale, pose, 1f);
                    }
                    else
                    {
                        // Phase 5: Victorious poised sit on Top Lookout facing left at signal antenna
                        float localT = (cyc - 0.79f) / 0.21f;
                        float settle = localT < 0.16f ? (float)Math.Sin((localT / 0.16f) * Math.PI) * 1.1f * scale : 0f;
                        DrawSittingIdleCowCat(g, new PointF(topSitX, topPlatY + 0.5f * scale + settle), catUnit * 1.05f, timeSec, true, -8f, 1f);
                    }
                }

                g.Restore(clipSave);
                using (var borderPen = new Pen(Theme.Stroke, 1f))
                    g.DrawPath(borderPen, stagePath);
            }
        }

        private static void DrawEditorialCatTowerDynamic(
            Graphics g, RectangleF p2Rect, RectangleF topRect, float timeSec, bool hasAuthUrl, float scale)
        {
            float swayRad = (float)Math.Sin(timeSec * 2.9f) * (hasAuthUrl ? 0.08f : 0.24f);
            PointF toyAnchor = new PointF(p2Rect.Right - 9f * scale, p2Rect.Bottom - 0.5f * scale);
            float cordLen = 13.0f * scale;
            PointF toyCenter = new PointF(toyAnchor.X + (float)Math.Sin(swayRad) * cordLen, toyAnchor.Y + (float)Math.Cos(swayRad) * cordLen);
            using (var cordPen = new Pen(Color.FromArgb(135, 110, 104, 94), 1.0f * scale))
                g.DrawLine(cordPen, toyAnchor, toyCenter);
            float toyR = 3.2f * scale;
            using (var toyBr = new SolidBrush(FurWhite))
            using (var toyPen = new Pen(Color.FromArgb(150, 58, 58, 58), 1.0f))
            {
                g.FillEllipse(toyBr, toyCenter.X - toyR, toyCenter.Y - toyR, toyR * 2f, toyR * 2f);
                g.DrawEllipse(toyPen, toyCenter.X - toyR, toyCenter.Y - toyR, toyR * 2f, toyR * 2f);
            }

            float antX = topRect.Left + 8.5f * scale;
            float antTipY = topRect.Y - 12.2f * scale;
            Color beaconCol = hasAuthUrl ? Theme.WarningDot : Theme.Ink;
            Theme.DrawBreathOrb(g, new PointF(antX, antTipY), 2.5f * scale, beaconCol, hasAuthUrl ? timeSec : (timeSec * 0.45f), true);
        }

        private static void DrawEditorialPlatform(Graphics g, RectangleF rect, bool woodBase, float scale)
        {
            float r = Math.Min(rect.Height * 0.45f, 3.0f * scale);
            var shRect = new RectangleF(rect.X + 1.0f * scale, rect.Y + 1.8f * scale, rect.Width - 1.0f * scale, rect.Height);
            using (var sp = Theme.Round(shRect, r))
            using (var sb = new SolidBrush(Color.FromArgb(18, 37, 35, 31)))
                g.FillPath(sb, sp);

            Color fillCol = woodBase ? Color.FromArgb(228, 221, 206) : Color.FromArgb(250, 247, 240);
            Color rimCol = woodBase ? Color.FromArgb(156, 148, 134) : Color.FromArgb(164, 158, 146);
            using (var p = Theme.Round(rect, r))
            using (var br = new SolidBrush(fillCol))
            using (var bp = new Pen(rimCol, 0.95f))
            {
                g.FillPath(br, p);
                g.DrawPath(bp, p);
            }
        }

        // =====================================================================
        // 5. CORE 1:1 ARTICULATED ICON CAT RENDERER (CANONICAL 256x256 RIG)
        // =====================================================================

        private static void DrawIconCatArticulated(Graphics g, PointF bodyCenter, float s, IconCatPose pose, float opacity)
        {
            if (s < 0.02f || opacity <= 0.02f) return;

            if (pose.HasGroundShadow && pose.ShadowAlpha > 0.02f && pose.ShadowRadiusX > 1f && pose.ShadowRadiusY > 0.5f)
            {
                int sa = (int)Math.Round(38f * Clamp01(pose.ShadowAlpha));
                if (sa > 2)
                {
                    using (var gp = new GraphicsPath())
                    {
                        gp.AddEllipse(
                            pose.ShadowCenterWorld.X - pose.ShadowRadiusX,
                            pose.ShadowCenterWorld.Y - pose.ShadowRadiusY,
                            pose.ShadowRadiusX * 2f,
                            pose.ShadowRadiusY * 2f);
                        using (var pgb = new PathGradientBrush(gp))
                        {
                            pgb.CenterColor = Color.FromArgb(sa, 30, 28, 25);
                            pgb.SurroundColors = new[] { Color.FromArgb(0, 30, 28, 25) };
                            g.FillPath(pgb, gp);
                        }
                    }
                }
            }

            GraphicsState worldSave = g.Save();
            try
            {
                g.TranslateTransform(bodyCenter.X, bodyCenter.Y);
                if (pose.FlipX) g.ScaleTransform(-1f, 1f);
                g.ScaleTransform(s, s);

                if (pose.Sitting)
                {
                    DrawIconSitting1to1(g, pose, opacity);
                }
                else
                {
                    g.RotateTransform(pose.BodyPitchDeg);
                    g.ScaleTransform(pose.StretchX, pose.SquashY);
                    DrawIconQuadruped1to1(g, pose, opacity);
                }
            }
            finally
            {
                g.Restore(worldSave);
            }
        }

        private static void DrawIconQuadruped1to1(Graphics g, IconCatPose pose, float opacity)
        {
            float arch = pose.SpineArchPx;
            PointF tailRoot = new PointF(-66f, -20f - arch * 0.25f);
            PointF nearHip = new PointF(-60f, -4f);
            PointF farHip = new PointF(-44f, 4f);
            PointF farShoulder = new PointF(46f, 2f);
            PointF nearShoulder = new PointF(34f, 6f);
            PointF headPivot = new PointF(58f + pose.HeadOffsetX, -36f + pose.HeadOffsetY - arch * 0.2f);

            DrawIconTail1to1(g, tailRoot, pose.TailBaseAngleDeg, pose.TailCurlScale, pose.TailWavePhase, pose.TailWaveAmpPx, pose.TailTipFlickPx, opacity);
            DrawIconHindLeg1to1(g, farHip, pose.FarHindPaw, true, pose.FarHindFlex, opacity);
            DrawIconFrontLeg1to1(g, farShoulder, pose.FarFrontPaw, true, pose.FarFrontFlex, opacity);
            DrawIconTorsoAndNeck1to1(g, arch, headPivot, pose.Breath, opacity);
            DrawIconHindLeg1to1(g, nearHip, pose.NearHindPaw, false, pose.NearHindFlex, opacity);
            DrawIconFrontLeg1to1(g, nearShoulder, pose.NearFrontPaw, false, pose.NearFrontFlex, opacity);

            GraphicsState hs = g.Save();
            g.TranslateTransform(headPivot.X, headPivot.Y);
            g.RotateTransform(pose.HeadPitchDeg - pose.BodyPitchDeg);
            DrawIconHead1to1(g, pose.EarTwitchNearDeg, pose.EarTwitchFarDeg, pose.Blink, false, 0f, opacity);
            g.Restore(hs);
        }

        private static void DrawIconTail1to1(
            Graphics g, PointF root, float baseAngleDeg, float curlScale, float wavePhase, float waveAmpPx, float tipFlickPx, float opacity)
        {
            PointF[] canon =
            {
                new PointF(0f, 0f),
                new PointF(-16f, -19f),
                new PointF(-28f, -45f),
                new PointF(-26f, -69f),
                new PointF(-12f, -83f),
                new PointF(4f, -79f)
            };

            float rad = baseAngleDeg * (float)(Math.PI / 180.0);
            float cos = (float)Math.Cos(rad);
            float sin = (float)Math.Sin(rad);

            var pts = new PointF[canon.Length];
            for (int i = 0; i < canon.Length; i++)
            {
                float frac = i / (float)(canon.Length - 1);
                float lx = canon[i].X * Lerp(1.15f, 1.0f, curlScale) - (1f - curlScale) * 26f * frac * frac;
                float ly = canon[i].Y * Lerp(0.72f, 1.0f, curlScale);
                float wave = (float)Math.Sin(wavePhase - frac * 2.25f) * waveAmpPx * frac * frac;
                float tip = tipFlickPx * frac * frac * frac;
                lx += wave + tip;
                ly -= Math.Abs(tip) * 0.25f;
                float rx = lx * cos - ly * sin;
                float ry = lx * sin + ly * cos;
                pts[i] = new PointF(root.X + rx, root.Y + ry);
            }

            // Smooth 3-tier feline tail taper (18.2px base -> 16.8px mid -> 15.4px soft rounded tip)
            using (var basePen = new Pen(ScaleAlpha(FurBlack, opacity), 18.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var midPen = new Pen(ScaleAlpha(FurBlack, opacity), 16.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var tipPen = new Pen(ScaleAlpha(FurBlack, opacity), 15.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawCurve(basePen, new[] { pts[0], pts[1], pts[2] }, 0.54f);
                g.DrawCurve(midPen, new[] { pts[1], pts[2], pts[3], pts[4] }, 0.56f);
                g.DrawCurve(tipPen, new[] { pts[3], pts[4], pts[5] }, 0.58f);
            }
        }

        /// <summary>
        /// 1:1 复刻 bobo-logo.png 躯干与颈部轮廓（纯黑底廓优先 + 裁剪内嵌纯白胸腹 S 波浪 + 胸下暗角三角，零背部白边）。
        /// </summary>
        private static void DrawIconTorsoAndNeck1to1(Graphics g, float arch, PointF headPivot, float breath, float opacity)
        {
            float inkW = 2.8f;
            float br = 1.6f * breath;
            float hx = headPivot.X;
            float hy = headPivot.Y;

            using (var torsoPath = new GraphicsPath())
            {
                torsoPath.AddBezier(-72f, -12f, -64f, -34f, -36f, -34f - arch * 0.7f, -6f, -29f - arch);
                torsoPath.AddBezier(-6f, -29f - arch, 22f, -24f - arch * 0.6f, 36f, -32f, hx - 12f, hy - 14f);
                torsoPath.AddLine(hx - 12f, hy - 14f, hx + 18f, hy + 8f);
                torsoPath.AddBezier(hx + 18f, hy + 8f, hx + 11f, hy + 28f, 70f + br, -2f, 63f + br, 16f);
                torsoPath.AddBezier(63f + br, 16f, 54f, 31f + br, 30f, 34f - arch * 0.35f + br, 2f, 32f - arch * 0.45f + br);
                torsoPath.AddBezier(2f, 32f - arch * 0.45f + br, -22f, 30f - arch * 0.3f, -40f, 20f, -54f, 24f);
                torsoPath.AddBezier(-54f, 24f, -72f, 28f, -78f, 6f, -72f, -12f);
                torsoPath.CloseFigure();

                // Fill solid #252525 black silhouette FIRST (zero pale edge fringe along spine, rump & nape!)
                using (var blkBr = new SolidBrush(ScaleAlpha(FurBlack, opacity)))
                    g.FillPath(blkBr, torsoPath);

                // Clip ONLY the warm-paper white throat, chest & S-wave belly inside the torso!
                GraphicsState clip = g.Save();
                g.SetClip(torsoPath);
                using (var whiteBelly = new GraphicsPath())
                {
                    whiteBelly.AddLine(hx - 2f, hy - 4f, hx + 26f, hy - 4f);
                    whiteBelly.AddLine(hx + 26f, hy - 4f, 82f, 46f);
                    whiteBelly.AddLine(82f, 46f, -46f, 46f);
                    whiteBelly.AddLine(-46f, 46f, -55f, 25f);
                    // Exact reverse S-wave fur boundary (hip crescent -> mid-flank arch -> ribcage dip -> shoulder -> nape)
                    whiteBelly.AddBezier(-55f, 25f, -54f, 14f, -44f, 2f, -30f, -1f - arch * 0.30f);
                    whiteBelly.AddBezier(-30f, -1f - arch * 0.30f, -16f, -3f - arch * 0.45f, -4f, 11f - arch * 0.45f, 12f, 14f - arch * 0.40f);
                    whiteBelly.AddBezier(12f, 14f - arch * 0.40f, 22f, 15f - arch * 0.35f, 28f, 6f, 38f, -6f);
                    whiteBelly.AddBezier(38f, -6f, 50f, -20f, hx - 3f, hy + 14f, hx - 2f, hy - 4f);
                    whiteBelly.CloseFigure();

                    using (var whiteBr = new SolidBrush(ScaleAlpha(FurWhite, opacity)))
                        g.FillPath(whiteBr, whiteBelly);
                }

                // Under-chest dark triangular armpit shadow wedge
                using (var wedge = new GraphicsPath())
                {
                    wedge.AddPolygon(new[]
                    {
                        new PointF(68f + br, 10f),
                        new PointF(47f, 24f),
                        new PointF(56f, 34f)
                    });
                    using (var blkBr = new SolidBrush(ScaleAlpha(FurBlack, opacity)))
                        g.FillPath(blkBr, wedge);
                }
                g.Restore(clip);

                // Crisp ink contour strictly along white throat, chest & belly edge
                using (var outerStroke = new GraphicsPath())
                {
                    outerStroke.AddBezier(hx + 16f, hy + 10f, hx + 11f, hy + 28f, 70f + br, -2f, 63f + br, 16f);
                    outerStroke.AddBezier(63f + br, 16f, 54f, 31f + br, 30f, 34f - arch * 0.35f + br, 2f, 32f - arch * 0.45f + br);
                    outerStroke.AddBezier(2f, 32f - arch * 0.45f + br, -22f, 30f - arch * 0.3f, -40f, 20f, -54f, 24f);
                    using (var outlinePen = new Pen(ScaleAlpha(FurBlack, opacity), inkW) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        g.DrawPath(outlinePen, outerStroke);
                }
            }
        }

        /// <summary>
        /// 1:1 复刻 bobo-logo.png 纯黑三段式猫科后肢（支持腾空时猫爪自然下垂微屈，着地瞬间平滑展开平贴地面）。
        /// </summary>
        private static void DrawIconHindLeg1to1(Graphics g, PointF hip, PointF paw, bool isFar, float pawFlex, float opacity)
        {
            Color fillCol = ScaleAlpha(isFar ? FurBlackSoft : FurBlack, opacity);
            float dx = paw.X - hip.X;
            float dy = paw.Y - hip.Y;
            float backExt = Clamp01((-dx - 8f) / 40f);
            float flex = Clamp01(pawFlex);

            PointF knee = new PointF(
                hip.X + Lerp(12f, -4f, backExt) + Math.Max(0f, dx) * 0.25f,
                hip.Y + 24f + Math.Max(0f, dy - 60f) * 0.12f);
            PointF hock = new PointF(
                Lerp(knee.X, paw.X, 0.54f) - Lerp(15f, 7f, backExt),
                Lerp(knee.Y, paw.Y, 0.52f));

            // Natural feline midair paw droop & toe point (0 = flat icon paw, 1 = curved airborne paw)
            float toeDrop = flex * 8.5f;
            float toePull = flex * 4.5f;

            using (var leg = new GraphicsPath())
            {
                leg.AddBezier(
                    hip.X + 20f, hip.Y + 2f,
                    knee.X + 12f, knee.Y - 4f,
                    hock.X + 11f, hock.Y - 2f,
                    paw.X + 4f - toePull * 0.3f, paw.Y - 9f);
                leg.AddBezier(
                    paw.X + 4f - toePull * 0.3f, paw.Y - 9f,
                    paw.X + 17f - toePull, paw.Y - 9f + toeDrop * 0.35f,
                    paw.X + 19f - toePull * 1.2f, paw.Y + toeDrop,
                    paw.X + 12.5f - toePull, paw.Y + toeDrop);
                leg.AddLine(paw.X + 12.5f - toePull, paw.Y + toeDrop, paw.X - 6f, paw.Y + toeDrop * 0.35f);
                leg.AddBezier(
                    paw.X - 6f, paw.Y + toeDrop * 0.35f,
                    paw.X - 11f, paw.Y - 4f,
                    hock.X - 7f, hock.Y + 4f,
                    hock.X - 7f, hock.Y - 2f);
                leg.AddBezier(
                    hock.X - 7f, hock.Y - 2f,
                    hock.X - 5f, hock.Y - 12f,
                    hip.X - 16f, hip.Y + 26f,
                    hip.X - 16f, hip.Y - 6f);
                leg.CloseFigure();

                using (var br = new SolidBrush(fillCol))
                    g.FillPath(br, leg);
            }
        }

        /// <summary>
        /// 1:1 复刻 bobo-logo.png 纯白黑描边前肢（支持腾空腕部自然轻屈，着地恢复原版修长平掌）。
        /// </summary>
        private static void DrawIconFrontLeg1to1(Graphics g, PointF shoulder, PointF paw, bool isFar, float pawFlex, float opacity)
        {
            float dx = paw.X - shoulder.X;
            float bendRatio = Clamp01(1f - Math.Max(0f, dx - 10f) / 36f);
            float flex = Clamp01(pawFlex);
            PointF ikElbow = SolveTwoBoneIk(shoulder, new PointF(paw.X, paw.Y - 4f), 37f, 39f, 1f);
            PointF straightMid = new PointF(Lerp(shoulder.X, paw.X, 0.48f) - 1.5f, Lerp(shoulder.Y, paw.Y - 4f, 0.48f));
            PointF elbow = LerpPt(straightMid, ikElbow, 0.25f + 0.75f * bendRatio);

            float topW = isFar ? 10.5f : 13.5f;
            float toeDrop = flex * 8.0f;
            float toePull = flex * 5.0f;

            PointF a0 = new PointF(shoulder.X - topW, shoulder.Y - 8f);
            PointF b0 = new PointF(shoulder.X + topW, shoulder.Y - 6f);
            PointF a1 = new PointF(elbow.X - 8.2f, elbow.Y);
            PointF b1 = new PointF(elbow.X + 8.2f, elbow.Y);
            PointF a2 = new PointF(paw.X - 7.0f, paw.Y - 6f);
            PointF b2 = new PointF(paw.X + 5.0f - toePull * 0.25f, paw.Y - 9f);

            using (var fillPath = new GraphicsPath())
            {
                fillPath.AddBezier(b0.X, b0.Y, b1.X, b1.Y - 4f, b1.X, b1.Y + 8f, b2.X, b2.Y);
                fillPath.AddBezier(b2.X, b2.Y, paw.X + 17.5f - toePull, paw.Y - 9f + toeDrop * 0.35f, paw.X + 18.5f - toePull * 1.2f, paw.Y + toeDrop, paw.X + 12f - toePull, paw.Y + toeDrop);
                fillPath.AddLine(paw.X + 12f - toePull, paw.Y + toeDrop, paw.X - 5f, paw.Y + toeDrop * 0.35f);
                fillPath.AddBezier(paw.X - 5f, paw.Y + toeDrop * 0.35f, paw.X - 9.5f, paw.Y - 1.5f + toeDrop * 0.2f, a2.X, a2.Y + 2f, a2.X, a2.Y);
                fillPath.AddBezier(a2.X, a2.Y, a1.X - 1f, a1.Y + 10f, a1.X - 1.5f, a1.Y - 4f, a0.X, a0.Y);
                fillPath.CloseFigure();

                using (var wBr = new SolidBrush(ScaleAlpha(isFar ? FurWhiteFar : FurWhite, opacity)))
                    g.FillPath(wBr, fillPath);
            }

            using (var strokePath = new GraphicsPath())
            {
                strokePath.AddBezier(b0.X, b0.Y + (isFar ? 8f : 15f), b1.X, b1.Y - 4f, b1.X, b1.Y + 8f, b2.X, b2.Y);
                strokePath.AddBezier(b2.X, b2.Y, paw.X + 17.5f - toePull, paw.Y - 9f + toeDrop * 0.35f, paw.X + 18.5f - toePull * 1.2f, paw.Y + toeDrop, paw.X + 12f - toePull, paw.Y + toeDrop);
                strokePath.AddLine(paw.X + 12f - toePull, paw.Y + toeDrop, paw.X - 5f, paw.Y + toeDrop * 0.35f);
                strokePath.AddBezier(paw.X - 5f, paw.Y + toeDrop * 0.35f, paw.X - 9.5f, paw.Y - 1.5f + toeDrop * 0.2f, a2.X, a2.Y + 2f, a2.X, a2.Y);
                strokePath.AddBezier(a2.X, a2.Y, a1.X - 1f, a1.Y + 10f, a1.X - 1.5f, a1.Y - 4f, a0.X, a0.Y + (isFar ? 10f : 17f));

                using (var inkPen = new Pen(ScaleAlpha(FurBlack, opacity), 2.85f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawPath(inkPen, strokePath);
            }
        }

        /// <summary>
        /// 1:1 图标风格端坐姿态（纯黑底廓优先 + 内嵌裁剪纯白胸腹，零背部白边，舒展高挑 J 形黑尾清晰可见）。
        /// </summary>
        private static void DrawIconSitting1to1(Graphics g, IconCatPose pose, float opacity)
        {
            float inkW = 2.8f;
            float br = 1.5f * pose.Breath;

            // 1. Tall iconic BoBo J-hook black tail sweeping cleanly OUT-LEFT & UP above the back
            DrawIconTail1to1(g, new PointF(-44f, 52f), pose.TailBaseAngleDeg - 14f, 1.0f, pose.TailWavePhase, pose.TailWaveAmpPx, pose.TailTipFlickPx, opacity);

            // 2. Sculpted sleek seated feline silhouette — BLACK FIRST for zero anti-alias halo!
            using (var bodyPath = new GraphicsPath())
            {
                bodyPath.AddBezier(-46f, 75f, -60f, 44f, -48f, -8f, -14f, -34f);
                bodyPath.AddBezier(-14f, -34f, 4f, -44f, 20f, -36f, 27f + br, -12f);
                bodyPath.AddBezier(27f + br, -12f, 36f + br, 16f, 37f, 54f, 34f, 76f);
                bodyPath.AddLine(34f, 76f, -42f, 76f);
                bodyPath.AddBezier(-42f, 76f, -46f, 76f, -46f, 75f, -46f, 75f);
                bodyPath.CloseFigure();

                using (var blkBr = new SolidBrush(ScaleAlpha(FurBlack, opacity)))
                    g.FillPath(blkBr, bodyPath);

                // Clip ONLY the warm-paper white chest & front legs inside bodyPath
                GraphicsState clip = g.Save();
                g.SetClip(bodyPath);
                using (var whiteChest = new GraphicsPath())
                {
                    whiteChest.AddLine(8f, -44f, 52f, -44f);
                    whiteChest.AddLine(52f, -44f, 52f, 86f);
                    whiteChest.AddLine(52f, 86f, -12f, 86f);
                    whiteChest.AddBezier(-12f, 84f, -6f, 64f, -16f, 49f, -6f, 34f);
                    whiteChest.AddBezier(-6f, 34f, 6f, 14f, 2f, -14f, 8f, -40f);
                    whiteChest.CloseFigure();
                    using (var wBr = new SolidBrush(ScaleAlpha(FurWhite, opacity)))
                        g.FillPath(wBr, whiteChest);
                }
                g.Restore(clip);

                // Stroke clean ink contour along white chest & bottom baseline
                using (var frontEdge = new GraphicsPath())
                {
                    frontEdge.AddBezier(8f, -39f, 18f, -35f, 24f + br, -21f, 27f + br, -12f);
                    frontEdge.AddBezier(27f + br, -12f, 36f + br, 16f, 37f, 54f, 34f, 76f);
                    frontEdge.AddLine(34f, 76f, -12f, 76f);
                    using (var oPen = new Pen(ScaleAlpha(FurBlack, opacity), inkW) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        g.DrawPath(oPen, frontEdge);
                }
            }

            // 3. Slender seated front-leg separation line + neatly placed white front paws flush on y = +77
            using (var legSep = new Pen(ScaleAlpha(FurBlack, opacity), 2.25f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawBezier(legSep, 16f, 22f, 15f, 44f, 15f, 60f, 18f, 74f);

            using (var paw = new GraphicsPath())
            {
                paw.AddBezier(22f, 66f, 42f, 65f, 50f, 70f, 47f, 77f);
                paw.AddLine(47f, 77f, 14f, 77f);
                paw.AddBezier(14f, 77f, 10f, 73f, 14f, 66f, 22f, 66f);
                paw.CloseFigure();
                using (var wBr = new SolidBrush(ScaleAlpha(FurWhite, opacity)))
                    g.FillPath(wBr, paw);
                using (var oPen = new Pen(ScaleAlpha(FurBlack, opacity), inkW) { LineJoin = LineJoin.Round })
                    g.DrawPath(oPen, paw);
            }

            // 4. Exact 1:1 Head poised upright on the slender neck (seamless black nape overlap!)
            GraphicsState hs = g.Save();
            g.TranslateTransform(10f, -44f + pose.HeadOffsetY);
            g.RotateTransform(pose.HeadPitchDeg);
            DrawIconHead1to1(g, pose.EarTwitchNearDeg, pose.EarTwitchFarDeg, pose.Blink, false, 0f, opacity);
            g.Restore(hs);
        }

        /// <summary>
        /// 1:1 像素级复刻 bobo-logo.png 头部五官（原点 = 颈顶枢轴 (186, 102)）：
        /// 纯黑底廓优先 + 内嵌裁剪纯白吻部/下颌/颊后白缺口，彻底根除后脑/颈肩 1px 浅缝；
        /// 耳间白色负空间发丝线收尖克制，绝不突兀溢界。
        /// </summary>
        private static void DrawIconHead1to1(
            Graphics g,
            float nearEarDeg,
            float farEarDeg,
            float blink,
            bool sleeping,
            float sleepWake,
            float opacity)
        {
            float inkW = 2.8f;

            // 1. Far (front/right) sharp triangular black ear — independently articulated
            GraphicsState farEarSave = g.Save();
            g.TranslateTransform(17f, -31f);
            g.RotateTransform(farEarDeg);
            using (var farEar = new GraphicsPath())
            {
                farEar.AddBezier(-5f, 3f, -2f, -6f, 0.5f, -13.5f, 2.5f, -13.5f);
                farEar.AddBezier(2.5f, -13.5f, 5f, -12.5f, 7.5f, -4f, 8.5f, 3.5f);
                farEar.CloseFigure();
                using (var br = new SolidBrush(ScaleAlpha(FurBlack, opacity)))
                    g.FillPath(br, farEar);
            }
            g.Restore(farEarSave);

            // 2. Main head silhouette — FILL SOLID BLACK FIRST so crown, forehead & nape have ZERO pale seam!
            using (var headOutline = new GraphicsPath())
            {
                headOutline.AddBezier(-11f, -5f, -10.5f, -24f, -3f, -32f, 16f, -32f);
                headOutline.AddBezier(16f, -32f, 27f, -31f, 34f, -24f, 36.5f, -17.5f);
                headOutline.AddBezier(36.5f, -17.5f, 39.5f, -15.5f, 41.5f, -14.0f, 41.2f, -11.5f);
                headOutline.AddBezier(41.2f, -11.5f, 40.2f, -4.5f, 35.5f, 1.5f, 26f, 2.8f);
                headOutline.AddBezier(26f, 2.8f, 18f, 3.8f, 12f, 7.5f, 6f, 12f);
                headOutline.AddLine(6f, 12f, -12f, 9f);
                headOutline.CloseFigure();

                using (var blkBr = new SolidBrush(ScaleAlpha(FurBlack, opacity)))
                    g.FillPath(blkBr, headOutline);

                // Clip ONLY the warm paper-white lower muzzle, chin & iconic cheek-nape white notch inside headOutline!
                GraphicsState hClip = g.Save();
                g.SetClip(headOutline);
                using (var whiteMuzzle = new GraphicsPath())
                {
                    // Follows exact 1:1 logo cheek lobe & white notch boundary, sweeping down across chin & throat
                    whiteMuzzle.AddLine(46f, -10.5f, 41.5f, -10.5f);
                    whiteMuzzle.AddBezier(41.5f, -10.5f, 37f, -11.5f, 31f, -8.0f, 23f, -5.0f);
                    whiteMuzzle.AddBezier(23f, -5.0f, 16f, -1.5f, 10f, -1.2f, 6f, -3.5f);
                    whiteMuzzle.AddBezier(6f, -3.5f, 3.5f, -5.2f, 1.5f, -1.5f, -1.2f, 14.5f);
                    whiteMuzzle.AddLine(-1.2f, 14.5f, 46f, 16f);
                    whiteMuzzle.CloseFigure();
                    using (var wBr = new SolidBrush(ScaleAlpha(FurWhite, opacity)))
                        g.FillPath(wBr, whiteMuzzle);
                }
                g.Restore(hClip);

                // Stroke clean 1:1 charcoal contour along the white muzzle & chin
                using (var muzzleOutline = new GraphicsPath())
                {
                    muzzleOutline.AddBezier(41.0f, -11.8f, 40.2f, -4.5f, 35.5f, 1.5f, 26f, 2.8f);
                    muzzleOutline.AddBezier(26f, 2.8f, 21f, 3.6f, 17.5f, 6.2f, 16f, 10.0f);
                    using (var oPen = new Pen(ScaleAlpha(FurBlack, opacity), inkW) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawPath(oPen, muzzleOutline);
                }
            }

            // 3. Crisp tapered 1.8px white inter-ear hairline strictly along the overlap seam (no protruding dot!)
            GraphicsState nearEarSave = g.Save();
            g.TranslateTransform(6f, -31f);
            g.RotateTransform(nearEarDeg);
            using (var sepPen = new Pen(ScaleAlpha(EyeCutoutWhite, opacity), 1.85f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawBezier(sepPen, 4.3f, -11.2f, 5.9f, -6.2f, 7.0f, -1.5f, 7.6f, 2.2f);
            }

            // 4. Near (rear/left) sharp triangular black ear — sleek foreground silhouette
            using (var nearEar = new GraphicsPath())
            {
                nearEar.AddBezier(-11f, 5f, -8f, -5f, -1.5f, -14.5f, 2.0f, -14.5f);
                nearEar.AddBezier(2.0f, -14.5f, 4.5f, -13.5f, 6.4f, -4.5f, 7.3f, 3.5f);
                nearEar.CloseFigure();
                using (var br = new SolidBrush(ScaleAlpha(FurBlack, opacity)))
                    g.FillPath(br, nearEar);
            }
            g.Restore(nearEarSave);

            // 5. Exact 1:1 Minimalist White Negative-Space Eye Cutout (smooth sleeping crescent -> almond slit morph!)
            PointF eyeCenter = new PointF(26.0f, -19.4f);
            if (sleeping)
            {
                if (sleepWake > 0.28f)
                {
                    float openAmt = SmoothStep((sleepWake - 0.28f) / 0.72f);
                    DrawIconAlmondEyeCutout(g, eyeCenter, 0.20f + 0.80f * openAmt, opacity);
                }
                else
                {
                    float lift = SmoothStep(sleepWake / 0.28f);
                    float dip = Lerp(2.9f, 1.3f, lift);
                    float sy = eyeCenter.Y - 1.1f;
                    using (var sleepPen = new Pen(ScaleAlpha(EyeCutoutWhite, opacity), 2.15f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawBezier(sleepPen,
                            eyeCenter.X - 4.1f, sy - 0.1f,
                            eyeCenter.X - 1.5f, sy + dip,
                            eyeCenter.X + 2.0f, sy + dip * 0.92f,
                            eyeCenter.X + 4.3f, sy - 0.35f);
                    }
                }
            }
            else
            {
                float openH = Math.Max(0.08f, 1f - blink * 0.92f);
                DrawIconAlmondEyeCutout(g, eyeCenter, openH, opacity);
            }
        }

        /// <summary>绘制 bobo-logo.png 标志性斜向下纯白负空间杏仁眼缝（\ 倾角，无虹膜无瞳孔）。</summary>
        private static void DrawIconAlmondEyeCutout(Graphics g, PointF center, float openScale, float opacity)
        {
            GraphicsState es = g.Save();
            g.TranslateTransform(center.X, center.Y);
            g.RotateTransform(34f);
            float rx = 3.7f;
            float ry = Math.Max(0.65f, 1.95f * openScale);
            using (var eyePath = new GraphicsPath())
            {
                eyePath.AddBezier(-rx, 0f, -rx * 0.45f, -ry * 1.25f, rx * 0.55f, -ry * 1.05f, rx, 0.1f);
                eyePath.AddBezier(rx, 0.1f, rx * 0.45f, ry * 1.05f, -rx * 0.45f, ry * 1.15f, -rx, 0f);
                eyePath.CloseFigure();
                using (var br = new SolidBrush(ScaleAlpha(EyeCutoutWhite, opacity)))
                    g.FillPath(br, eyePath);
            }
            g.Restore(es);
        }
    }
}
