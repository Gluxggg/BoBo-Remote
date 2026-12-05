using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using Theme = DualRemote.RemoteTheme;

namespace DualRemote
{
    /// <summary>
    /// 1:1 复刻 BoBo 图标（assets/bobo-logo.png）轮廓与黑白分界的关节动画奶牛猫引擎：
    /// - 严格沿用图标 256×256 基准比例：修长侧颜宾士猫、高过双耳的 J 形弧尾、双尖黑耳与耳间白色负空间发丝线、
    ///   纯白斜杏仁负空间眼缝、黑鼻尖、颊后白缺口、腰腹 S 形黑白波浪分界、纯黑后双腿、纯白黑描边前双腿；
    /// - 借鉴 yetone/magpie 喜鹊实现思路：不脱离品牌图标重造卡通球体，而是把 1:1 极简矢量轮廓按真实关节
    ///   （尾根、髋/膝/踝、肩/肘、颈/头、双耳、眼缝）拆分驱动，自然落位在 UI 栏边缘与界面呼吸互动；
    /// - 提供四套统一建模动效：1:1 站立轻呼吸（未登录）、猫爬架五段攀爬（跨网登录中）、
    ///   趴在登录栏顶沿睡觉并垂下白爪与长尾（登录完成，悬停还会轻动耳朵睁眼偷看）、连接页四拍驰骋。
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
            // Paw targets in canonical 256x256 coordinates (relative to body center (128, 138))
            internal PointF FarHindPaw;        // canonical: (-26, +77) -> x=102, y=215
            internal PointF NearHindPaw;       // canonical: (-81, +77) -> x=47,  y=215
            internal PointF FarFrontPaw;       // canonical: (+80, +77) -> x=208, y=215
            internal PointF NearFrontPaw;      // canonical: (+29, +77) -> x=157, y=215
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

        /// <summary>自然周期眨眼（每 3.6 秒轻眨一次，时长 ~0.22 秒）。</summary>
        private static float EvaluateBlink(float timeSec)
        {
            float cyc = timeSec % 3.6f;
            if (cyc < 0f) cyc += 3.6f;
            if (cyc < 3.38f) return 0f;
            float b = (cyc - 3.38f) / 0.22f;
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
        /// 绘制 1:1 复刻 bobo-logo.png 的原版优雅奶牛猫站立姿态（带自然微呼吸、J 尾轻摆、眨眼与耳尖微颤）。
        /// groundBottomCenter 为四爪落脚中点，catHeight 为猫体总高（对应图标中 Y=[33..215] 即 182px 高度）。
        /// </summary>
        internal static void DrawIconStandingCowCat(
            Graphics g, PointF groundBottomCenter, float catHeight, float timeSec, bool flipX = false, float opacity = 1f)
        {
            if (catHeight < 8f || opacity <= 0.02f) return;
            float s = catHeight / 182f;
            float breath = (float)Math.Sin(timeSec * 2.1f);
            float headNod = (float)Math.Sin(timeSec * 1.15f) * 1.8f;
            float nearEar = EvaluateEarTwitch(timeSec, 4.9f, 0.3f) * 6.5f;
            float farEar = EvaluateEarTwitch(timeSec, 4.9f, 0.38f) * 4.5f;

            var pose = new IconCatPose
            {
                BodyPitchDeg = 0f,
                SpineArchPx = 1.2f * breath,
                StretchX = 1f + 0.008f * breath,
                SquashY = 1f - 0.006f * breath,
                HeadPitchDeg = headNod,
                HeadOffsetX = 0f,
                HeadOffsetY = -1.2f * breath,
                EarTwitchNearDeg = nearEar,
                EarTwitchFarDeg = farEar,
                Blink = EvaluateBlink(timeSec),
                Breath = breath,
                TailBaseAngleDeg = 0f,
                TailCurlScale = 1.0f,
                TailWavePhase = timeSec * 2.2f,
                TailWaveAmpPx = 4.2f,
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
            float breath = (float)Math.Sin(timeSec * 2.2f);
            float headNod = (float)Math.Sin(timeSec * 1.2f) * 2.4f;
            float nearEar = EvaluateEarTwitch(timeSec, 4.7f, 0.2f) * 7.0f;
            float farEar = EvaluateEarTwitch(timeSec, 4.7f, 0.28f) * 5.0f;

            var pose = new IconCatPose
            {
                BodyPitchDeg = 0f,
                SpineArchPx = 2f * breath,
                StretchX = 1f + 0.010f * breath,
                SquashY = 1f - 0.008f * breath,
                HeadPitchDeg = lookUpDeg + headNod,
                HeadOffsetX = 0f,
                HeadOffsetY = -1.4f * breath,
                EarTwitchNearDeg = nearEar,
                EarTwitchFarDeg = farEar,
                Blink = EvaluateBlink(timeSec),
                Breath = breath,
                TailBaseAngleDeg = 4f,
                TailCurlScale = 1.0f,
                TailWavePhase = timeSec * 2.35f,
                TailWaveAmpPx = 5.2f,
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
        // 2. NEW: LOGIN COMPLETE — SLEEPING ON TOP OF THE LOGIN BAR (MAGPIE-STYLE)
        // =====================================================================

        /// <summary>
        /// 完整绘制「登录完成后趴在登录栏顶沿睡觉」的 1:1 奶牛猫（同时包含栏顶上方躯干与垂在栏沿前方的白爪与黑尾）。
        /// barRimCenter 为登录栏顶边线上的落位锚点 (x, barTopY)；scale 为 DPI 缩放（1.0 = 96 DPI）；
        /// wakeAmount ∈ [0, 1]（0 = 熟睡闭眼，鼠标悬停平滑过渡至 1 = 轻竖耳半睁白杏仁眼偷看）。
        /// </summary>
        internal static void DrawSleepingOnBarCowCat(
            Graphics g, PointF barRimCenter, float scale, float timeSec, float wakeAmount = 0f, float opacity = 1f)
        {
            DrawSleepingOnBarCatUpper(g, barRimCenter, scale, timeSec, wakeAmount, opacity);
            DrawSleepingOnBarCatRimOverlap(g, barRimCenter, scale, timeSec, wakeAmount, opacity);
        }

        /// <summary>
        /// 栏顶上方层（绘制在登录栏顶部留白区中，Y <= barRimCenter.Y + 2）：
        /// 包含接触阴影、1:1 黑白波浪呼吸睡姿躯干、低伏头部、双尖耳与白缝、闭眼/偷看眼缝、微蜷白前爪及飘浮 z z Z。
        /// </summary>
        internal static void DrawSleepingOnBarCatUpper(
            Graphics g, PointF barRimCenter, float scale, float timeSec, float wakeAmount = 0f, float opacity = 1f)
        {
            if (scale <= 0.1f || opacity <= 0.02f) return;
            float wake = Clamp01(wakeAmount);
            // Slow deeply calming feline sleep breath (~3.8s/cycle)
            float breath = (float)Math.Sin(timeSec * 1.65f);
            float dreamEar = EvaluateEarTwitch(timeSec, 5.6f, 1.1f) * 5.8f * (1f - wake * 0.6f);
            float s = 0.34f * scale; // ~68px wide x 23px tall above bar rim at 1.0x DPI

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
                // Canonical sleeping coordinate space: origin = barRimCenter (bar top edge is y = 0)
                g.TranslateTransform(barRimCenter.X, barRimCenter.Y);
                g.ScaleTransform(s, s);

                float inkW = Math.Max(2.6f, 2.8f);
                float breathLift = 3.2f * breath; // subtle back rise & settle on inhale/exhale

                // 2. Tail root arching softly from left rump down to the bar rim (exact tangent handoff to RimOverlap!)
                using (var tailUpper = new GraphicsPath())
                {
                    float sway = (float)Math.Sin(timeSec * 1.15f) * (5.0f + 2.5f * wake);
                    tailUpper.AddBezier(
                        -74f, -15f,
                        -94f, -16f,
                        -104f, -9f,
                        -104f + sway * 0.18f, 1.5f);
                    using (var tPen = new Pen(ScaleAlpha(FurBlack, opacity), 14.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawPath(tPen, tailUpper);
                }

                // 3. Sleek Loaf/Sprawl Curled Torso resting flush on y = 0 (preserving 1:1 bobo-logo.png S-wave fur pattern!)
                using (var bodyPath = new GraphicsPath())
                {
                    // Left rump -> rounded breathing black spine -> shoulder -> lower chest/belly along y = 0
                    bodyPath.AddBezier(
                        -80f, -2f,
                        -86f, -34f,
                        -56f, -58f - breathLift * 0.7f,
                        -16f, -61f - breathLift);
                    bodyPath.AddBezier(
                        -16f, -61f - breathLift,
                        18f, -62f - breathLift * 0.9f,
                        44f, -50f - breathLift * 0.4f,
                        56f, -32f);
                    bodyPath.AddBezier(
                        56f, -32f,
                        63f, -20f,
                        62f, -3f,
                        50f, 0f);
                    // Flat cozy resting underside hugging the login bar top rim (y = 0)
                    bodyPath.AddLine(50f, 0f, -76f, 0f);
                    bodyPath.AddBezier(-76f, 0f, -80f, 0f, -80f, -1f, -80f, -2f);
                    bodyPath.CloseFigure();

                    // Fill warm-white base first
                    using (var whiteBr = new SolidBrush(ScaleAlpha(FurWhite, opacity)))
                        g.FillPath(whiteBr, bodyPath);

                    // Clip exact 1:1 S-wave black dorsal saddle & hind haunch inside torso
                    GraphicsState clip = g.Save();
                    g.SetClip(bodyPath);
                    using (var saddle = new GraphicsPath())
                    {
                        // Covers entire back, rump & upper shoulder, leaving the signature S-wave white belly peeking at rim!
                        saddle.AddLine(-96f, 6f, -96f, -78f);
                        saddle.AddLine(-96f, -78f, 76f, -78f);
                        saddle.AddLine(76f, -78f, 62f, -26f);
                        // Exact iconic S-wave fur boundary sweeping from shoulder down to ribcage and arching over white belly
                        saddle.AddBezier(
                            62f, -26f,
                            46f, -18f,
                            30f, -10f,
                            10f, -12f);
                        saddle.AddBezier(
                            10f, -12f,
                            -14f, -14f,
                            -30f, -27f - breathLift * 0.25f,
                            -52f, -14f);
                        // Sharp crescent notch back into the black hind haunch (1:1 bobo-logo.png detail!)
                        saddle.AddBezier(
                            -52f, -14f,
                            -60f, -8f,
                            -64f, -2f,
                            -58f, 6f);
                        saddle.CloseFigure();
                        using (var blkBr = new SolidBrush(ScaleAlpha(FurBlack, opacity)))
                            g.FillPath(blkBr, saddle);
                    }
                    g.Restore(clip);

                    // Crisp 1:1 ink contour along white lower belly & chest
                    using (var outline = new Pen(ScaleAlpha(FurBlack, opacity), inkW) { LineJoin = LineJoin.Round })
                        g.DrawPath(outline, bodyPath);
                }

                // 4. Subtle tucked hind-leg fold crease line on the black haunch (gives organic feline rest depth)
                using (var creasePen = new Pen(ScaleAlpha(Color.FromArgb(72, 245, 242, 236), opacity), 2.1f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawBezier(creasePen, -64f, -18f, -54f, -28f, -38f, -28f, -31f, -18f);
                }

                // 5. Tucked white front paw nestled under the chin right on the rim (far paw dangles over rim in RimOverlap!)
                using (var tuckedPaw = new GraphicsPath())
                {
                    tuckedPaw.AddBezier(46f, -2f, 44f, -13f, 60f, -15f, 72f, -10f);
                    tuckedPaw.AddBezier(72f, -10f, 80f, -7f, 80f, 0f, 70f, 0.5f);
                    tuckedPaw.AddLine(70f, 0.5f, 46f, 0.5f);
                    tuckedPaw.CloseFigure();
                    using (var wBr = new SolidBrush(ScaleAlpha(FurWhite, opacity)))
                        g.FillPath(wBr, tuckedPaw);
                    using (var oPen = new Pen(ScaleAlpha(FurBlack, opacity), inkW) { LineJoin = LineJoin.Round })
                        g.DrawPath(oPen, tuckedPaw);
                }

                // 6. Exact 1:1 bobo-logo.png Sculpted Side-Profile Head nestled low & cozy in sleep!
                // Larger expressive delta between deep sleep (tucked low, relaxed ears) and hover-wake (perked alert peek)!
                float headPitch = Lerp(16f + 1.3f * breath, -6f, wake);
                float headX = Lerp(57f, 55f, wake);
                float headY = Lerp(-19f - 0.8f * breath, -32f, wake);
                float nearEarDeg = Lerp(-14f, 4f, wake) + dreamEar;
                float farEarDeg = Lerp(-10f, 5f, wake) + dreamEar * 0.7f;

                GraphicsState headSave = g.Save();
                g.TranslateTransform(headX, headY);
                g.RotateTransform(headPitch);
                // Slightly larger scale (0.94) so the 1:1 icon head reads unmistakably even at compact login-bar height!
                g.ScaleTransform(0.94f, 0.94f);
                DrawIconHead1to1(g, nearEarDeg, farEarDeg, 0f, true, wake, opacity);
                g.Restore(headSave);

                // 7. Minimal floating warm-ink "z  z  Z" dream wisps (fade away softly when hovered/awake)
                float zVis = (1f - wake) * opacity;
                if (zVis > 0.08f)
                {
                    DrawSleepZzzWisps(g, new PointF(96f, -44f), timeSec, zVis);
                }
            }
            finally
            {
                g.Restore(save);
            }
        }

        /// <summary>
        /// 栏沿前方叠加层（绘制在登录栏卡片内部最顶缘 Y >= 0）：
        /// 渲染自然垂在登录栏边框外侧的一只纯白黑描边前爪 + 慵懒垂落微摆的纯黑猫尾尖，附带柔和接触投影。
        /// </summary>
        internal static void DrawSleepingOnBarCatRimOverlap(
            Graphics g, PointF barRimCenter, float scale, float timeSec, float wakeAmount = 0f, float opacity = 1f)
        {
            if (scale <= 0.1f || opacity <= 0.02f) return;
            float wake = Clamp01(wakeAmount);
            float s = 0.34f * scale;
            float sway = (float)Math.Sin(timeSec * 1.15f) * (5.5f + 2.5f * wake);
            float pawBob = (float)Math.Sin(timeSec * 1.65f + 0.5f) * 0.9f;

            GraphicsState save = g.Save();
            try
            {
                g.TranslateTransform(barRimCenter.X, barRimCenter.Y);
                g.ScaleTransform(s, s);

                float inkW = 2.8f;

                // 1. Lazy dangling black tail tip curving in a smooth feline S-sway over the left rim
                using (var tailDrop = new GraphicsPath())
                {
                    tailDrop.AddBezier(
                        -104f + sway * 0.18f, -0.5f,
                        -104f + sway * 0.45f, 11f,
                        -96f + sway * 0.90f, 23f,
                        -81f + sway, 24.5f);
                    using (var shPen = new Pen(ScaleAlpha(Color.FromArgb(26, 28, 25, 22), opacity), 15.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        GraphicsState ts = g.Save();
                        g.TranslateTransform(2.2f, 3.0f);
                        g.DrawPath(shPen, tailDrop);
                        g.Restore(ts);
                    }
                    using (var tPen = new Pen(ScaleAlpha(FurBlack, opacity), 14.0f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawPath(tPen, tailDrop);
                }

                // 2. Signature casually dangling white ink-outlined front paw hanging softly over the login bar top border!
                using (var dangPaw = new GraphicsPath())
                {
                    dangPaw.AddBezier(
                        64f, -1.5f,
                        72f, 4f,
                        78f, 12f + pawBob,
                        77.5f, 19.5f + pawBob);
                    dangPaw.AddBezier(
                        77.5f, 19.5f + pawBob,
                        77f, 25.5f + pawBob,
                        67.5f, 25.5f + pawBob,
                        64.5f, 19.5f + pawBob);
                    dangPaw.AddBezier(
                        64.5f, 19.5f + pawBob,
                        62f, 13.5f + pawBob * 0.6f,
                        56f, 5f,
                        52.5f, -1.5f);
                    dangPaw.CloseFigure();

                    using (var shBr = new SolidBrush(ScaleAlpha(Color.FromArgb(24, 28, 25, 22), opacity)))
                    {
                        GraphicsState ps = g.Save();
                        g.TranslateTransform(1.8f, 2.8f);
                        g.FillPath(shBr, dangPaw);
                        g.Restore(ps);
                    }

                    using (var wBr = new SolidBrush(ScaleAlpha(FurWhite, opacity)))
                        g.FillPath(wBr, dangPaw);
                    using (var oPen = new Pen(ScaleAlpha(FurBlack, opacity), inkW) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawBezier(oPen, 64f, 0f, 72f, 4.5f, 78f, 12f + pawBob, 77.5f, 19.5f + pawBob);
                        g.DrawBezier(oPen, 77.5f, 19.5f + pawBob, 77f, 25.5f + pawBob, 67.5f, 25.5f + pawBob, 64.5f, 19.5f + pawBob);
                        g.DrawBezier(oPen, 64.5f, 19.5f + pawBob, 62f, 13.5f + pawBob * 0.6f, 56f, 5f, 53f, 0f);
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

                float zx = origin.X + phase * 30f + (float)Math.Sin(phase * Math.PI * 2.0 + i) * 4.5f;
                float zy = origin.Y - phase * 34f;
                float sz = Lerp(8.5f, 14.5f, phase);
                using (var zPen = new Pen(Color.FromArgb(alpha, 88, 84, 76), Math.Max(1.8f, sz * 0.18f))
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
        // 3. CONNECTION STAGE: 1:1 ICO COW-CAT 4-BEAT GALLOP
        // =====================================================================

        /// <summary>
        /// 绘制连接阶段：1:1 图标造型奶牛猫四拍自然驰骋动画（伸展腾空 → 前白爪落地撑跃 → 拱背收拢 → 后黑腿爆发蹬地）。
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

            // 2. Crisp 4-beat feline gallop keyframes in canonical 256x256 space
            const float stridePeriodSec = 0.62f;
            float phase01 = (timeSec / stridePeriodSec) % 1f;
            if (phase01 < 0f) phase01 += 1f;

            float[] kLiftPx    = { 24f,  2f,   18f,   3f };
            float[] kPitchDeg  = { -3f,  7.5f, 2f,   -11f };
            float[] kArchPx    = { -8f,  -1f,  14f,  -3f };
            float[] kStretchX  = { 1.09f, 1.00f, 0.90f, 1.06f };
            float[] kSquashY   = { 0.94f, 0.99f, 1.07f, 0.96f };
            float[] kHeadDeg   = { -2f,  3f,   1f,   -5f };
            float[] kTailDeg   = { -28f, -14f, -4f,  -22f };
            float[] kTailCurl  = { 0.62f, 0.78f, 0.92f, 0.70f };

            // Strictly non-crossing anatomical safe zones in canonical 256x256 relative coordinates
            PointF[] kNearFront = { new PointF(92f, 48f), new PointF(44f, 77f), new PointF(34f, 59f), new PointF(74f, 44f) };
            PointF[] kFarFront  = { new PointF(76f, 58f), new PointF(28f, 64f), new PointF(48f, 54f), new PointF(88f, 58f) };
            PointF[] kNearHind  = { new PointF(-96f, 50f), new PointF(-52f, 58f), new PointF(-28f, 62f), new PointF(-66f, 77f) };
            PointF[] kFarHind   = { new PointF(-72f, 58f), new PointF(-36f, 62f), new PointF(-40f, 56f), new PointF(-84f, 68f) };

            float segF = phase01 * 4f;
            int i0 = ((int)Math.Floor(segF)) & 3;
            int i1 = (i0 + 1) & 3;
            float lt = SmoothStep(segF - (float)Math.Floor(segF));

            float s = 0.245f * scale; // ~48px wide sleek 1:1 cat gliding across track
            float liftPx = Lerp(kLiftPx[i0], kLiftPx[i1], lt);
            float bodyCenterY = trackPt.Y - (77f + liftPx) * s;
            float maxPawY = (trackPt.Y - bodyCenterY) / s - 2f;

            PointF nf = ClampPawY(LerpPt(kNearFront[i0], kNearFront[i1], lt), maxPawY);
            PointF ff = ClampPawY(LerpPt(kFarFront[i0], kFarFront[i1], lt), maxPawY);
            PointF nh = ClampPawY(LerpPt(kNearHind[i0], kNearHind[i1], lt), maxPawY);
            PointF fh = ClampPawY(LerpPt(kFarHind[i0], kFarHind[i1], lt), maxPawY);

            // Subtle push-off puff at hind launch
            if (phase01 >= 0.68f && phase01 <= 0.92f && alpha > 0.25f)
            {
                float puffT = (phase01 - 0.68f) / 0.24f;
                int puffA = (int)Math.Round(42f * (1f - puffT) * alpha);
                if (puffA > 3)
                {
                    float r1 = (2.0f + puffT * 3.2f) * scale;
                    using (var puffBr = new SolidBrush(Color.FromArgb(puffA, 138, 132, 122)))
                        g.FillEllipse(puffBr, trackPt.X - (14f + puffT * 8f) * scale - r1, trackPt.Y - r1 * 1.05f, r1 * 2.1f, r1 * 1.2f);
                }
            }

            float airNorm = Clamp01(liftPx / 26f);
            float earLag = (float)Math.Sin(phase01 * Math.PI * 2.0 - 0.6) * 5.5f;
            var pose = new IconCatPose
            {
                BodyPitchDeg = slopeDeg + Lerp(kPitchDeg[i0], kPitchDeg[i1], lt),
                SpineArchPx = Lerp(kArchPx[i0], kArchPx[i1], lt),
                StretchX = Lerp(kStretchX[i0], kStretchX[i1], lt),
                SquashY = Lerp(kSquashY[i0], kSquashY[i1], lt),
                HeadPitchDeg = slopeDeg * 0.45f + Lerp(kHeadDeg[i0], kHeadDeg[i1], lt),
                HeadOffsetX = 4f * (Lerp(kStretchX[i0], kStretchX[i1], lt) - 1f),
                HeadOffsetY = -2.5f * airNorm,
                EarTwitchNearDeg = earLag,
                EarTwitchFarDeg = earLag * 0.75f,
                Blink = EvaluateBlink(timeSec),
                TailBaseAngleDeg = Lerp(kTailDeg[i0], kTailDeg[i1], lt),
                TailCurlScale = Lerp(kTailCurl[i0], kTailCurl[i1], lt),
                TailWavePhase = timeSec * 8.2f,
                TailWaveAmpPx = 7.5f,
                FarFrontPaw = ff,
                NearFrontPaw = nf,
                FarHindPaw = fh,
                NearHindPaw = nh,
                FlipX = false,
                Sitting = false,
                HasGroundShadow = true,
                ShadowCenterWorld = new PointF(trackPt.X, trackPt.Y + 0.5f * scale),
                ShadowRadiusX = (84f - 18f * airNorm) * s,
                ShadowRadiusY = (7.5f - 2.0f * airNorm) * s,
                ShadowAlpha = alpha * (0.78f - 0.34f * airNorm)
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

        /// <summary>
        /// 绘制「跨网登录中」专属 1:1 图标奶牛猫爬猫爬架舞台（Dot Screen 暖纸与炭墨风格，5 阶段零碰撞攀爬编舞）。
        /// </summary>
        internal static void DrawCatTreeClimbingScene(
            Graphics g, RectangleF stageRect, float timeSec, bool hasAuthUrl, float scale)
        {
            float stageR = 10f * scale;
            using (var stagePath = Theme.Round(stageRect, stageR))
            {
                using (var bgGrad = new LinearGradientBrush(
                    stageRect,
                    Color.FromArgb(250, 247, 240),
                    Color.FromArgb(241, 236, 224),
                    LinearGradientMode.Vertical))
                {
                    g.FillPath(bgGrad, stagePath);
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

                using (var floorSh = new SolidBrush(Color.FromArgb(22, 37, 35, 31)))
                    g.FillEllipse(floorSh, stageRect.X + 8f * scale, floorY - 2f * scale, stageRect.Width - 16f * scale, 6.2f * scale);

                // Editorial Dot Screen warm-oak & ink cat tower
                DrawEditorialCatTower(g, stageRect, floorY, postX, postW, p1Rect, p2Rect, topRect, timeSec, hasAuthUrl, scale);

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

        private static void DrawEditorialCatTower(
            Graphics g, RectangleF stageRect, float floorY, float postX, float postW,
            RectangleF p1Rect, RectangleF p2Rect, RectangleF topRect, float timeSec, bool hasAuthUrl, float scale)
        {
            // Minimalist archival paper & warm-oak sisal post matching Dot Screen palette
            var postRect = new RectangleF(postX - postW * 0.5f, topRect.Bottom - 1f * scale, postW, Math.Max(8f, floorY - 5f * scale - (topRect.Bottom - 1f * scale)));
            using (var postBr = new SolidBrush(Color.FromArgb(228, 220, 204)))
                g.FillRectangle(postBr, postRect);
            using (var ropePen = new Pen(Color.FromArgb(120, 148, 138, 120), 0.95f * scale))
            {
                for (float ry = postRect.Y + 3.5f * scale; ry < postRect.Bottom - 2.5f * scale; ry += 4.6f * scale)
                    g.DrawLine(ropePen, postRect.X + 0.8f, ry, postRect.Right - 0.8f, ry + 2.0f * scale);
            }
            using (var postRim = new Pen(Color.FromArgb(140, 96, 90, 80), 0.95f))
                g.DrawRectangle(postRim, postRect.X, postRect.Y, postRect.Width, postRect.Height);

            // Gentle swinging minimal pom-pom under P2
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

            // Crisp architectural wood & paper shelves
            DrawEditorialPlatform(g, new RectangleF(stageRect.X + 8f * scale, floorY - 6f * scale, stageRect.Width - 16f * scale, 6.0f * scale), true, scale);
            DrawEditorialPlatform(g, p1Rect, false, scale);
            DrawEditorialPlatform(g, p2Rect, false, scale);
            DrawEditorialPlatform(g, topRect, false, scale);

            // Clean ink antenna on Top Platform's left corner
            float antX = topRect.Left + 8.5f * scale;
            float antBaseY = topRect.Y + 0.5f * scale;
            float antTipY = topRect.Y - 12.2f * scale;
            using (var stemPen = new Pen(Color.FromArgb(95, 92, 86), 1.45f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(stemPen, antX, antBaseY, antX, antTipY);
            using (var capBr = new SolidBrush(Color.FromArgb(130, 126, 118)))
                g.FillEllipse(capBr, antX - 2.5f * scale, antBaseY - 1.3f * scale, 5.0f * scale, 2.2f * scale);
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

            // Grounded soft contact shadow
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

        /// <summary>
        /// 1:1 复刻 bobo-logo.png 四足站立/奔跑/攀爬关节绘法（所有坐标直接对应原图 256×256 减去中心 (128, 138)）。
        /// </summary>
        private static void DrawIconQuadruped1to1(Graphics g, IconCatPose pose, float opacity)
        {
            // Canonical joints relative to body center (128, 138):
            // Rump tail root: (60-128, 114-138) = (-68, -24)
            // Hip center:     (72-128, 134-138) = (-56, -4)
            // Shoulder:       (168-128, 132-138) = (+40, -6)
            // Head pivot:     (186-128, 102-138) = (+58, -36)
            float arch = pose.SpineArchPx;
            PointF tailRoot = new PointF(-66f, -20f - arch * 0.25f);
            PointF nearHip = new PointF(-60f, -4f);
            PointF farHip = new PointF(-44f, 4f);
            PointF farShoulder = new PointF(46f, 2f);
            PointF nearShoulder = new PointF(34f, 6f);
            PointF headPivot = new PointF(58f + pose.HeadOffsetX, -36f + pose.HeadOffsetY - arch * 0.2f);

            // Layer 1: Iconic Tall J-Hook Solid Black Tail
            DrawIconTail1to1(g, tailRoot, pose.TailBaseAngleDeg, pose.TailCurlScale, pose.TailWavePhase, pose.TailWaveAmpPx, opacity);

            // Layer 2: Far Hind Leg (solid #252525 black silhouette, forward-stepping hock)
            DrawIconHindLeg1to1(g, farHip, pose.FarHindPaw, true, opacity);

            // Layer 3: Far Front Leg (pure white + crisp #252525 ink outline + under-chest dark armpit wedge!)
            DrawIconFrontLeg1to1(g, farShoulder, pose.FarFrontPaw, true, opacity);

            // Layer 4: Sleek Flexing Torso + Graceful Neck + EXACT S-Wave Black/White Fur Boundary!
            DrawIconTorsoAndNeck1to1(g, arch, headPivot, pose.Breath, opacity);

            // Layer 5: Near Hind Leg (solid #252525 black silhouette merging seamlessly into black rump)
            DrawIconHindLeg1to1(g, nearHip, pose.NearHindPaw, false, opacity);

            // Layer 6: Near Front Leg (pure white + open shoulder junction + crisp #252525 ink outline!)
            DrawIconFrontLeg1to1(g, nearShoulder, pose.NearFrontPaw, false, opacity);

            // Layer 7: Exact 1:1 Sculpted Side-Profile Head (counter-rotated for poised gaze)
            GraphicsState hs = g.Save();
            g.TranslateTransform(headPivot.X, headPivot.Y);
            g.RotateTransform(pose.HeadPitchDeg - pose.BodyPitchDeg);
            DrawIconHead1to1(g, pose.EarTwitchNearDeg, pose.EarTwitchFarDeg, pose.Blink, false, 0f, opacity);
            g.Restore(hs);
        }

        private static void DrawIconTail1to1(
            Graphics g, PointF root, float baseAngleDeg, float curlScale, float wavePhase, float waveAmpPx, float opacity)
        {
            // Canonical bobo-logo.png tall question-mark/C-hook tail relative to root (60,118):
            // Sweeps generously out-left to x=31 and curves forward-right into bulbous hook tip (62, 39)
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
                // Smoothly relax the forward top hook when running (curlScale < 1)
                float lx = canon[i].X * Lerp(1.15f, 1.0f, curlScale) - (1f - curlScale) * 26f * frac * frac;
                float ly = canon[i].Y * Lerp(0.72f, 1.0f, curlScale);
                float wave = (float)Math.Sin(wavePhase - frac * 2.1f) * waveAmpPx * frac * frac;
                lx += wave;
                float rx = lx * cos - ly * sin;
                float ry = lx * sin + ly * cos;
                pts[i] = new PointF(root.X + rx, root.Y + ry);
            }

            // Thick smooth tapered black silhouette matching bobo-logo.png (18px near base -> 16px rounded bulbous tip)
            using (var basePen = new Pen(ScaleAlpha(FurBlack, opacity), 18.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var tipPen = new Pen(ScaleAlpha(FurBlack, opacity), 16.0f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawCurve(basePen, new[] { pts[0], pts[1], pts[2], pts[3] }, 0.55f);
                g.DrawCurve(tipPen, new[] { pts[2], pts[3], pts[4], pts[5] }, 0.58f);
            }
        }

        /// <summary>
        /// 1:1 复刻 bobo-logo.png 躯干与颈部轮廓，内嵌精确 S 形波浪黑白毛色分界线及胸下暗角三角。
        /// </summary>
        private static void DrawIconTorsoAndNeck1to1(Graphics g, float arch, PointF headPivot, float breath, float opacity)
        {
            float inkW = 2.8f;
            float br = 1.6f * breath;
            // Neck top joins head nape smoothly; throat joins chin smoothly
            float hx = headPivot.X;
            float hy = headPivot.Y;

            using (var torsoPath = new GraphicsPath())
            {
                // 1. Rump -> sleek dorsal spine -> sweeping upward nape to skull
                torsoPath.AddBezier(
                    -72f, -12f,
                    -64f, -34f,
                    -36f, -34f - arch * 0.7f,
                    -6f, -29f - arch);
                torsoPath.AddBezier(
                    -6f, -29f - arch,
                    22f, -24f - arch * 0.6f,
                    36f, -32f,
                    hx - 12f, hy - 14f);
                // Across neck interior (covered cleanly by head layer)
                torsoPath.AddLine(hx - 12f, hy - 14f, hx + 18f, hy + 8f);
                // 2. Graceful white throat & proud arched chest (canonical x=204..196 -> +76..+68)
                torsoPath.AddBezier(
                    hx + 18f, hy + 8f,
                    hx + 11f, hy + 28f,
                    70f + br, -2f,
                    63f + br, 16f);
                // 3. Chest lower curve -> sleek arched white belly -> hip tuck (canonical y=169..158 -> +31..+20)
                torsoPath.AddBezier(
                    63f + br, 16f,
                    54f, 31f + br,
                    30f, 34f - arch * 0.35f + br,
                    2f, 32f - arch * 0.45f + br);
                torsoPath.AddBezier(
                    2f, 32f - arch * 0.45f + br,
                    -22f, 30f - arch * 0.3f,
                    -40f, 20f,
                    -54f, 24f);
                // Close smoothly around left black hip/rump
                torsoPath.AddBezier(
                    -54f, 24f,
                    -72f, 28f,
                    -78f, 6f,
                    -72f, -12f);
                torsoPath.CloseFigure();

                // Fill warm paper white base
                using (var whiteBr = new SolidBrush(ScaleAlpha(FurWhite, opacity)))
                    g.FillPath(whiteBr, torsoPath);

                // Clip EXACT 1:1 S-Wave Black Saddle + Nape inside torso silhouette!
                GraphicsState clip = g.Save();
                g.SetClip(torsoPath);
                using (var saddle = new GraphicsPath())
                {
                    // Start well outside left/top to cover entire rump, back, and nape seamlessly
                    saddle.AddLine(-95f, 45f, -95f, -72f);
                    saddle.AddLine(-95f, -72f, hx + 20f, hy - 32f);
                    // Vertical black nape border descending right behind the signature white cheek notch (canonical x=184 -> +56)
                    saddle.AddBezier(
                        hx - 2f, hy - 4f,
                        hx - 3f, hy + 14f,
                        50f, -20f,
                        38f, -6f);
                    // Steep shoulder sweep down into ribcage dip (canonical (165,131)->(145,152) => (+37,-7)->(+17,+14))
                    saddle.AddBezier(
                        38f, -6f,
                        28f, 6f,
                        22f, 15f - arch * 0.35f,
                        12f, 14f - arch * 0.40f);
                    // Signature high mid-flank S-arch (canonical peak (100,137) => (-28,-1))
                    saddle.AddBezier(
                        12f, 14f - arch * 0.40f,
                        -4f, 11f - arch * 0.45f,
                        -16f, -3f - arch * 0.45f,
                        -30f, -1f - arch * 0.30f);
                    // Sharp white crescent point carving back into black hip (canonical (74,161) => (-54,+23))
                    saddle.AddBezier(
                        -30f, -1f - arch * 0.30f,
                        -44f, 2f,
                        -54f, 14f,
                        -55f, 25f);
                    // Sweep down across entire hindquarters (black hip/thigh)
                    saddle.AddLine(-55f, 25f, -44f, 45f);
                    saddle.CloseFigure();

                    using (var blkBr = new SolidBrush(ScaleAlpha(FurBlack, opacity)))
                        g.FillPath(blkBr, saddle);
                }

                // Under-chest dark triangular armpit shadow wedge (canonical x=175..198, y=152..172 => (+47..+70, +14..+34))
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

                // Stroke ONLY the outer throat, chest & belly contours (omit internal neck line so chin flows cleanly into throat!)
                using (var outerStroke = new GraphicsPath())
                {
                    outerStroke.AddBezier(
                        hx + 16f, hy + 10f,
                        hx + 11f, hy + 28f,
                        70f + br, -2f,
                        63f + br, 16f);
                    outerStroke.AddBezier(
                        63f + br, 16f,
                        54f, 31f + br,
                        30f, 34f - arch * 0.35f + br,
                        2f, 32f - arch * 0.45f + br);
                    outerStroke.AddBezier(
                        2f, 32f - arch * 0.45f + br,
                        -22f, 30f - arch * 0.3f,
                        -40f, 20f,
                        -54f, 24f);
                    using (var outlinePen = new Pen(ScaleAlpha(FurBlack, opacity), inkW) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        g.DrawPath(outlinePen, outerStroke);
                }
            }
        }

        /// <summary>
        /// 1:1 复刻 bobo-logo.png 纯黑三段式猫科后肢（丰满大腿 → 清晰后折踝关节 hock → 优雅朝右平底猫爪）。
        /// </summary>
        private static void DrawIconHindLeg1to1(Graphics g, PointF hip, PointF paw, bool isFar, float opacity)
        {
            Color fillCol = ScaleAlpha(isFar ? FurBlackSoft : FurBlack, opacity);
            float dx = paw.X - hip.X;
            float dy = paw.Y - hip.Y;
            float backExt = Clamp01((-dx - 8f) / 40f);

            // Authentic feline knee & sharp backward-angled hock matching bobo-logo.png's iconic hind silhouette
            PointF knee = new PointF(
                hip.X + Lerp(12f, -4f, backExt) + Math.Max(0f, dx) * 0.25f,
                hip.Y + 24f + Math.Max(0f, dy - 60f) * 0.12f);
            PointF hock = new PointF(
                Lerp(knee.X, paw.X, 0.54f) - Lerp(15f, 7f, backExt),
                Lerp(knee.Y, paw.Y, 0.52f));

            using (var leg = new GraphicsPath())
            {
                // Seamless sculpted feline hind silhouette (no ball-and-stick seams!)
                // Front thigh edge -> knee -> shin -> ankle front -> rounded right-facing paw toe
                leg.AddBezier(
                    hip.X + 20f, hip.Y + 2f,
                    knee.X + 12f, knee.Y - 4f,
                    hock.X + 11f, hock.Y - 2f,
                    paw.X + 4f, paw.Y - 9f);
                // Sleek right-facing cat paw (flat sole on paw.Y, rounded toe extending +14px forward!)
                leg.AddBezier(
                    paw.X + 4f, paw.Y - 9f,
                    paw.X + 17f, paw.Y - 9f,
                    paw.X + 19f, paw.Y,
                    paw.X + 13f, paw.Y);
                leg.AddLine(paw.X + 13f, paw.Y, paw.X - 6f, paw.Y);
                // Heel -> back of hock -> back of thigh -> seamless into black rump!
                leg.AddBezier(
                    paw.X - 6f, paw.Y,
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
        /// 1:1 复刻 bobo-logo.png 纯白黑描边前肢（与白胸无缝相连无肩部横截黑线，外轮廓 Crisp 2.8px 炭墨描边）。
        /// </summary>
        private static void DrawIconFrontLeg1to1(Graphics g, PointF shoulder, PointF paw, bool isFar, float opacity)
        {
            // Sleek feline forelimb: straightens naturally during forward stride (matching bobo-logo.png's crisp diagonal far leg!)
            float dx = paw.X - shoulder.X;
            float bendRatio = Clamp01(1f - Math.Max(0f, dx - 10f) / 36f);
            PointF ikElbow = SolveTwoBoneIk(shoulder, new PointF(paw.X, paw.Y - 4f), 37f, 39f, 1f);
            PointF straightMid = new PointF(Lerp(shoulder.X, paw.X, 0.48f) - 1.5f, Lerp(shoulder.Y, paw.Y - 4f, 0.48f));
            PointF elbow = LerpPt(straightMid, ikElbow, 0.25f + 0.75f * bendRatio);

            float topW = isFar ? 10.5f : 13.5f;
            PointF a0 = new PointF(shoulder.X - topW, shoulder.Y - 8f);
            PointF b0 = new PointF(shoulder.X + topW, shoulder.Y - 6f);
            PointF a1 = new PointF(elbow.X - 8.2f, elbow.Y);
            PointF b1 = new PointF(elbow.X + 8.2f, elbow.Y);
            PointF a2 = new PointF(paw.X - 7.0f, paw.Y - 6f);
            PointF b2 = new PointF(paw.X + 5.0f, paw.Y - 9f);

            using (var fillPath = new GraphicsPath())
            {
                fillPath.AddBezier(b0.X, b0.Y, b1.X, b1.Y - 4f, b1.X, b1.Y + 8f, b2.X, b2.Y);
                fillPath.AddBezier(b2.X, b2.Y, paw.X + 17.5f, paw.Y - 9f, paw.X + 18.5f, paw.Y, paw.X + 12f, paw.Y);
                fillPath.AddLine(paw.X + 12f, paw.Y, paw.X - 5f, paw.Y);
                fillPath.AddBezier(paw.X - 5f, paw.Y, paw.X - 9.5f, paw.Y - 1.5f, a2.X, a2.Y + 2f, a2.X, a2.Y);
                fillPath.AddBezier(a2.X, a2.Y, a1.X - 1f, a1.Y + 10f, a1.X - 1.5f, a1.Y - 4f, a0.X, a0.Y);
                fillPath.CloseFigure();

                using (var wBr = new SolidBrush(ScaleAlpha(isFar ? FurWhiteFar : FurWhite, opacity)))
                    g.FillPath(wBr, fillPath);
            }

            // Stroke ONLY outer contours (near front leg blends seamlessly into white chest with zero cross-cut seam!)
            using (var strokePath = new GraphicsPath())
            {
                strokePath.AddBezier(b0.X, b0.Y + (isFar ? 8f : 15f), b1.X, b1.Y - 4f, b1.X, b1.Y + 8f, b2.X, b2.Y);
                strokePath.AddBezier(b2.X, b2.Y, paw.X + 17.5f, paw.Y - 9f, paw.X + 18.5f, paw.Y, paw.X + 12f, paw.Y);
                strokePath.AddLine(paw.X + 12f, paw.Y, paw.X - 5f, paw.Y);
                strokePath.AddBezier(paw.X - 5f, paw.Y, paw.X - 9.5f, paw.Y - 1.5f, a2.X, a2.Y + 2f, a2.X, a2.Y);
                strokePath.AddBezier(a2.X, a2.Y, a1.X - 1f, a1.Y + 10f, a1.X - 1.5f, a1.Y - 4f, a0.X, a0.Y + (isFar ? 10f : 17f));

                using (var inkPen = new Pen(ScaleAlpha(FurBlack, opacity), 2.85f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawPath(inkPen, strokePath);
            }
        }

        /// <summary>
        /// 1:1 图标风格端坐姿态（舒展高挑 J 形黑尾清晰可见、修长侧颜与 S 波浪黑白分界、前白爪平贴垫面）。
        /// </summary>
        private static void DrawIconSitting1to1(Graphics g, IconCatPose pose, float opacity)
        {
            float inkW = 2.8f;
            float br = 1.5f * pose.Breath;

            // 1. Tall iconic BoBo J-hook black tail sweeping cleanly OUT-LEFT & UP above the back (never buried in rump!)
            DrawIconTail1to1(g, new PointF(-44f, 52f), pose.TailBaseAngleDeg - 14f, 1.0f, pose.TailWavePhase, pose.TailWaveAmpPx, opacity);

            // 2. Sculpted sleek seated feline silhouette (lithe graceful waist, matching bobo-logo.png elegance)
            using (var bodyPath = new GraphicsPath())
            {
                bodyPath.AddBezier(
                    -46f, 75f,
                    -60f, 44f,
                    -48f, -8f,
                    -14f, -34f);
                bodyPath.AddBezier(
                    -14f, -34f,
                    4f, -45f,
                    24f, -34f,
                    30f + br, -12f);
                bodyPath.AddBezier(
                    30f + br, -12f,
                    38f + br, 16f,
                    38f, 54f,
                    34f, 76f);
                bodyPath.AddLine(34f, 76f, -42f, 76f);
                bodyPath.AddBezier(-42f, 76f, -46f, 76f, -46f, 75f, -46f, 75f);
                bodyPath.CloseFigure();

                using (var wBr = new SolidBrush(ScaleAlpha(FurWhite, opacity)))
                    g.FillPath(wBr, bodyPath);

                // Clip exact 1:1 sweeping S-wave black dorsal mantle & seated hind haunch
                GraphicsState clip = g.Save();
                g.SetClip(bodyPath);
                using (var mantle = new GraphicsPath())
                {
                    mantle.AddLine(-78f, 90f, -78f, -55f);
                    mantle.AddLine(-78f, -55f, 8f, -55f);
                    mantle.AddBezier(
                        8f, -40f,
                        2f, -14f,
                        6f, 14f,
                        -6f, 34f);
                    mantle.AddBezier(
                        -6f, 34f,
                        -16f, 49f,
                        -6f, 64f,
                        -12f, 84f);
                    mantle.CloseFigure();
                    using (var blkBr = new SolidBrush(ScaleAlpha(FurBlack, opacity)))
                        g.FillPath(blkBr, mantle);
                }
                g.Restore(clip);

                using (var oPen = new Pen(ScaleAlpha(FurBlack, opacity), inkW) { LineJoin = LineJoin.Round })
                    g.DrawPath(oPen, bodyPath);
            }

            // 3. Subtle slender seated front-leg inner separation line + neatly placed white front paws flush on y = +77
            using (var legSep = new Pen(ScaleAlpha(FurBlack, opacity), 2.3f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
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

            // 4. Exact 1:1 Head poised upright on the slender neck
            GraphicsState hs = g.Save();
            g.TranslateTransform(10f, -45f + pose.HeadOffsetY);
            g.RotateTransform(pose.HeadPitchDeg);
            DrawIconHead1to1(g, pose.EarTwitchNearDeg, pose.EarTwitchFarDeg, pose.Blink, false, 0f, opacity);
            g.Restore(hs);
        }

        /// <summary>
        /// 1:1 像素级复刻 bobo-logo.png 头部五官（原点 = 颈顶枢轴 (186, 102)）：
        /// - 错落双尖黑耳（近耳宽、远耳前探）+ 标志性 1.8px 纯白负空间分隔发丝线；
        /// - 纯黑额顶与面罩 + 标志性向下黑脸颊叶 + 颊后小白色上挑缺口；
        /// - 尖小黑鼻尖 + 柔和纯白下颌嘴部 + 2.8px 干净外描边（零粉耳、零粉鼻、零胡须、零卡通黄瞳）；
        /// - 纯白负空间斜杏仁眼缝（站立可自然眨眼；睡眠态平滑合拢为温柔弯弧，悬停 wakeAmount→1 慵懒睁开）。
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
            // Coordinates directly relative to canonical pivot (186, 102) from our 256x256 pixel blueprint:
            // Near ear tip:  (194-186, 57-102) = (+8, -45)
            // Far ear tip:   (205-186, 58-102) = (+19, -44)
            // Nose tip:      (227-186, 89-102) = (+41, -13)
            // Chin bottom:   (217-186, 104-102)= (+31, +2)
            // Eye slit:      (212-186, 82.5-102)=(+26, -19.5)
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

            // 2. Main head silhouette (white lower muzzle/chin base + clipped black crown/mask + clean contour)
            using (var headOutline = new GraphicsPath())
            {
                // Back of skull -> crown -> forehead -> nose bridge -> nose tip -> rounded white muzzle & chin -> throat
                headOutline.AddBezier(-10f, -6f, -10f, -24f, -3f, -32f, 16f, -32f);
                headOutline.AddBezier(16f, -32f, 27f, -31f, 34f, -24f, 36.5f, -17.5f);
                headOutline.AddBezier(36.5f, -17.5f, 39.5f, -15.5f, 41.5f, -14.0f, 41.2f, -11.5f);
                // Rounded white muzzle curving gracefully into chin (exact bobo-logo.png profile!)
                headOutline.AddBezier(41.2f, -11.5f, 40.2f, -4.5f, 35.5f, 1.5f, 26f, 2.8f);
                headOutline.AddBezier(26f, 2.8f, 18f, 3.8f, 12f, 7.5f, 6f, 12f);
                headOutline.AddLine(6f, 12f, -11f, 8f);
                headOutline.CloseFigure();

                using (var wBr = new SolidBrush(ScaleAlpha(FurWhite, opacity)))
                    g.FillPath(wBr, headOutline);

                // Clip EXACT 1:1 black facial cap, nose tip, rounded cheek lobe & tiny white nape notch!
                GraphicsState hClip = g.Save();
                g.SetClip(headOutline);
                using (var mask = new GraphicsPath())
                {
                    mask.AddLine(-18f, 16f, -18f, -44f);
                    mask.AddLine(-18f, -44f, 48f, -44f);
                    mask.AddLine(48f, -44f, 46f, -10f);
                    // Tiny solid black nose tip (41, -13) sweeping smoothly across upper muzzle -> cheek lobe!
                    mask.AddBezier(
                        41.5f, -10.5f,
                        37f, -11.5f,
                        31f, -8.0f,
                        23f, -5.0f);
                    // Signature rounded downward black cheek lobe (canonical (194..204, 97..101) => (+8..+18, -5..-1))
                    mask.AddBezier(
                        23f, -5.0f,
                        16f, -1.5f,
                        10f, -1.2f,
                        6f, -3.5f);
                    // Signature tiny upward white notch separating cheek lobe from black nape!
                    mask.AddBezier(
                        6f, -3.5f,
                        3.5f, -5.2f,
                        1.5f, -1.5f,
                        -1.5f, 14f);
                    mask.CloseFigure();
                    using (var blkBr = new SolidBrush(ScaleAlpha(FurBlack, opacity)))
                        g.FillPath(blkBr, mask);
                }
                g.Restore(hClip);

                // Stroke clean 1:1 charcoal contour along the white muzzle & chin (hands off seamlessly to torso throat!)
                using (var muzzleOutline = new GraphicsPath())
                {
                    muzzleOutline.AddBezier(41.0f, -11.8f, 40.2f, -4.5f, 35.5f, 1.5f, 26f, 2.8f);
                    muzzleOutline.AddBezier(26f, 2.8f, 21f, 3.6f, 17.5f, 6.2f, 16f, 10.0f);
                    using (var oPen = new Pen(ScaleAlpha(FurBlack, opacity), inkW) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawPath(oPen, muzzleOutline);
                }
            }

            // 3. Signature crisp 1.8px white negative-space hairline separating near & far ears (trimmed cleanly inside far ear)
            GraphicsState nearEarSave = g.Save();
            g.TranslateTransform(6f, -31f);
            g.RotateTransform(nearEarDeg);
            using (var sepPen = new Pen(ScaleAlpha(EyeCutoutWhite, opacity), 2.1f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawBezier(sepPen, 5.2f, -10.5f, 6.8f, -5.5f, 7.6f, -1.0f, 8.2f, 1.2f);
                g.DrawLine(sepPen, 8.2f, 1.2f, 12.2f, 1.5f);
            }

            // 4. Near (rear/left) sharp triangular black ear — larger & crisp in foreground
            using (var nearEar = new GraphicsPath())
            {
                nearEar.AddBezier(-11f, 5f, -8f, -5f, -1.5f, -14.5f, 2.0f, -14.5f);
                nearEar.AddBezier(2.0f, -14.5f, 4.5f, -13.5f, 6.5f, -4.5f, 7.5f, 3.5f);
                nearEar.CloseFigure();
                using (var br = new SolidBrush(ScaleAlpha(FurBlack, opacity)))
                    g.FillPath(br, nearEar);
            }
            g.Restore(nearEarSave);

            // 5. Exact 1:1 Minimalist White Negative-Space Eye Cutout (canonical (+26, -19.5))
            PointF eyeCenter = new PointF(26.0f, -19.4f);
            if (sleeping)
            {
                if (sleepWake > 0.35f)
                {
                    // Lazily cracking the iconic white almond eye open when hovered!
                    float openAmt = Clamp01((sleepWake - 0.35f) / 0.65f);
                    DrawIconAlmondEyeCutout(g, eyeCenter, 0.32f + 0.68f * openAmt, opacity);
                }
                else
                {
                    // Serene peaceful sleeping crescent arc (︶) in crisp paper-white against the charcoal face mask
                    using (var sleepPen = new Pen(ScaleAlpha(EyeCutoutWhite, opacity), 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawBezier(sleepPen,
                            eyeCenter.X - 4.0f, eyeCenter.Y - 0.5f,
                            eyeCenter.X - 1.5f, eyeCenter.Y + 2.8f,
                            eyeCenter.X + 2.0f, eyeCenter.Y + 2.8f,
                            eyeCenter.X + 4.4f, eyeCenter.Y + 0.2f);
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
            g.RotateTransform(34f); // exact downward-right diagonal tilt (\) from bobo-logo.png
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
