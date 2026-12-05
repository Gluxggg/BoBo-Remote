using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using Theme = DualRemote.RemoteTheme;

namespace DualRemote
{
    /// <summary>
    /// 60fps Blender 三点柔光质感 + 真实猫科骨骼运动学（3-Segment Feline IK）奶牛猫渲染引擎：
    /// - 真实猫科生物力学：前肢肘部向后微弯 + 后肢标志性 Z 字形结构（丰满大腿 → 前倾膝盖 → 后折踝关节 → 肉垫），杜绝反关节与穿地；
    /// - Blender 工作室三点柔光体积渐变：球形高光、暖白漫反射、丝绒黑颈背无缝包裹、远近肢体 AO 景深分层、垫面接触影与光泽双高光眨眼；
    /// - 交错零碰撞 3D 猫爬架五段自然攀爬编舞（左侧空旷蓄力 → 腾跃上 1 层 → 紧贴剑麻柱交替抓挠上 2 层 → 越沿跃登顶层 → 乖坐 J 形摇尾眺望信号天线）；
    /// - 连接页四拍驰骋（伸展腾空 → 前爪落地撑跃 → 拱背蓄力收拢 → 后肢爆发蹬地），四帧姿态鲜明、零交叉零穿地。
    /// </summary>
    internal static class CowCat3DAnimator
    {
        private struct CatPose
        {
            internal float BodyPitchDeg;      // positive = nose down, negative = nose up
            internal float SpineArch;         // + arches spine convex upward (gathered), - stretches sleek/concave
            internal float BodyStretchX;      // horizontal stretch (~0.90..1.14)
            internal float BodySquashY;       // vertical squash (~0.88..1.08)
            internal float HeadPitchDeg;      // world-space head angle
            internal float HeadOffsetX;
            internal float HeadOffsetY;
            internal float EarBounce;         // -1..+1 secondary ear lag
            internal float Blink;             // 0 = open, 1 = closed
            internal float TailBaseDeg;       // exit angle from rump in degrees (180=left, 270=up)
            internal float TailSweepDeg;      // total natural curl sweep in degrees (+ = curve upward toward 270)
            internal float TailWavePhase;     // traveling wave phase (radians)
            internal float TailWaveAmp;       // tip wave strength
            internal float Breath;            // -1..+1 gentle breathing
            // Target paws in body-local unit space (+X forward, +Y down)
            internal PointF FarFrontPaw;
            internal PointF NearFrontPaw;
            internal PointF FarHindPaw;
            internal PointF NearHindPaw;
            internal bool FlipX;
            internal bool Sitting;
            // World-space contact shadow override (anchor strictly to the surface below the cat!)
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

        /// <summary>自然周期眨眼（每 3.4 秒轻眨一次，时长 ~0.22 秒）。</summary>
        private static float EvaluateBlink(float timeSec)
        {
            float cyc = timeSec % 3.4f;
            if (cyc < 0f) cyc += 3.4f;
            if (cyc < 3.18f) return 0f;
            float b = (cyc - 3.18f) / 0.22f;
            return (float)Math.Sin(Math.PI * Clamp01(b));
        }

        /// <summary>两段式解析 IK（用于前肢：bendSign = +1 时在向下延伸中肘部自然向后弯）。</summary>
        private static PointF SolveTwoBoneIk(PointF root, PointF target, float len1, float len2, float bendSign)
        {
            float dx = target.X - root.X;
            float dy = target.Y - root.Y;
            float dist = (float)Math.Sqrt(dx * dx + dy * dy);
            float minDist = Math.Abs(len1 - len2) + 0.02f;
            float maxDist = (len1 + len2) * 0.985f;
            float clamped = Math.Max(minDist, Math.Min(maxDist, dist));
            if (dist < 1e-4f) return new PointF(root.X, root.Y + len1);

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

        /// <summary>
        /// 绘制连接阶段：60fps 真实四拍猫科驰骋动画（伸展腾空 → 前爪落地撑跃 → 拱背收拢 → 后肢蹬地起跳）。
        /// 保证所有着地爪严格贴齐基线（绝不穿透），前后腿按解剖学安全区交替运动（绝不打结交叉）。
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

            // 1. 沿轨迹淡出爪印（严格落于轨迹线上）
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
                    float pr = (1.65f - i * 0.14f) * scale;
                    pawBr.Color = Color.FromArgb((int)Math.Round(66f * sf), accentInk);
                    g.FillEllipse(pawBr, sp.X - pr, sp.Y + yOff - pr, pr * 2f, pr * 2f);
                    g.FillEllipse(pawBr, sp.X - pr * 1.85f, sp.Y + yOff - pr * 1.15f, pr * 0.95f, pr * 0.95f);
                    g.FillEllipse(pawBr, sp.X + pr * 0.85f, sp.Y + yOff - pr * 1.15f, pr * 0.95f, pr * 0.95f);
                }
            }

            // 2. 确定性四拍驰骋关键帧插值（phase01 ∈ [0, 1): 0=伸展腾空, 0.25=前爪撑跃, 0.50=拱背收拢, 0.75=后肢蹬离）
            const float stridePeriodSec = 0.62f; // ~1.61 strides/sec: lively, legible, natural kitten gallop
            float phase01 = (timeSec / stridePeriodSec) % 1f;
            if (phase01 < 0f) phase01 += 1f;

            // Define the 4 unmistakable feline gallop keyframes
            // Keyframe 0 (0.00): Extended Suspension — stretched sleek, front paws reaching ahead, hind legs trailing back
            // Keyframe 1 (0.25): Forelimb Strike & Vault — near front paw grounded on track, body vaulting over shoulder, hind swinging forward
            // Keyframe 2 (0.50): Coiled / Gathered Spring — convex arched spine, front & hind legs tucked cleanly underneath WITHOUT crossing
            // Keyframe 3 (0.75): Hind Push-Off Launch — hind paws pushing off track, chest lifting upward, front paws unfolding forward
            float[] kLiftU     = { 0.22f, 0.02f, 0.16f, 0.03f };
            float[] kPitchDeg  = { -2.5f, 8.5f,  2.0f, -12.5f };
            float[] kArch      = { -0.42f, -0.05f, 0.62f, -0.15f };
            float[] kStretchX  = { 1.10f, 1.00f, 0.89f, 1.06f };
            float[] kSquashY   = { 0.93f, 0.99f, 1.08f, 0.96f };
            float[] kHeadDeg   = { -2.0f, 3.0f,  1.5f, -5.5f };
            float[] kTailBase  = { 194f,  204f,  186f, 198f };
            float[] kTailSweep = { 28f,   42f,   56f,  34f };

            // Strictly non-crossing safe X zones: Front ∈ [+0.14..+0.68], Hind ∈ [-0.66..-0.14]
            PointF[] kNearFront = { new PointF(0.66f, 0.34f), new PointF(0.34f, 0.58f), new PointF(0.16f, 0.43f), new PointF(0.52f, 0.30f) };
            PointF[] kFarFront  = { new PointF(0.54f, 0.42f), new PointF(0.20f, 0.46f), new PointF(0.24f, 0.38f), new PointF(0.62f, 0.42f) };
            PointF[] kNearHind  = { new PointF(-0.64f, 0.35f), new PointF(-0.34f, 0.40f), new PointF(-0.16f, 0.44f), new PointF(-0.42f, 0.58f) };
            PointF[] kFarHind   = { new PointF(-0.48f, 0.42f), new PointF(-0.22f, 0.45f), new PointF(-0.24f, 0.40f), new PointF(-0.56f, 0.50f) };

            float segF = phase01 * 4f;
            int i0 = ((int)Math.Floor(segF)) & 3;
            int i1 = (i0 + 1) & 3;
            float lt = SmoothStep(segF - (float)Math.Floor(segF));

            float unit = 25.0f * scale;
            float liftU = Lerp(kLiftU[i0], kLiftU[i1], lt);
            float bodyPitch = slopeDeg + Lerp(kPitchDeg[i0], kPitchDeg[i1], lt);
            float bodyCenterY = trackPt.Y - (0.62f + liftU) * unit;

            // Clamp paws strictly above or tangent to the track baseline (NEVER below trackPt.Y!)
            float maxPawLocalY = (trackPt.Y - bodyCenterY) / unit - 0.055f;
            PointF nf = ClampPawY(LerpPt(kNearFront[i0], kNearFront[i1], lt), maxPawLocalY);
            PointF ff = ClampPawY(LerpPt(kFarFront[i0], kFarFront[i1], lt), maxPawLocalY);
            PointF nh = ClampPawY(LerpPt(kNearHind[i0], kNearHind[i1], lt), maxPawLocalY);
            PointF fh = ClampPawY(LerpPt(kFarHind[i0], kFarHind[i1], lt), maxPawLocalY);

            // Subtle push-off dust puff right at Hind Launch (phase ~0.70..0.90)
            if (phase01 >= 0.68f && phase01 <= 0.92f && alpha > 0.25f)
            {
                float puffT = (phase01 - 0.68f) / 0.24f;
                int puffA = (int)Math.Round(46f * (1f - puffT) * alpha);
                if (puffA > 3)
                {
                    float r1 = (2.0f + puffT * 3.4f) * scale;
                    using (var puffBr = new SolidBrush(Color.FromArgb(puffA, 150, 147, 140)))
                        g.FillEllipse(puffBr, trackPt.X - (13f + puffT * 8f) * scale - r1, trackPt.Y - r1 * 1.1f, r1 * 2.1f, r1 * 1.25f);
                }
            }

            float airNorm = Clamp01(liftU / 0.24f);
            var pose = new CatPose
            {
                BodyPitchDeg = bodyPitch,
                SpineArch = Lerp(kArch[i0], kArch[i1], lt),
                BodyStretchX = Lerp(kStretchX[i0], kStretchX[i1], lt),
                BodySquashY = Lerp(kSquashY[i0], kSquashY[i1], lt),
                HeadPitchDeg = slopeDeg * 0.45f + Lerp(kHeadDeg[i0], kHeadDeg[i1], lt),
                HeadOffsetX = 0.03f * (Lerp(kStretchX[i0], kStretchX[i1], lt) - 1f),
                HeadOffsetY = -0.02f * airNorm,
                EarBounce = (float)Math.Sin(phase01 * Math.PI * 2.0 - 0.6),
                Blink = EvaluateBlink(timeSec),
                TailBaseDeg = Lerp(kTailBase[i0], kTailBase[i1], lt),
                TailSweepDeg = Lerp(kTailSweep[i0], kTailSweep[i1], lt),
                TailWavePhase = timeSec * 8.5f,
                TailWaveAmp = 0.22f,
                Breath = 0f,
                FarFrontPaw = ff,
                NearFrontPaw = nf,
                FarHindPaw = fh,
                NearHindPaw = nh,
                FlipX = false,
                Sitting = false,
                HasGroundShadow = true,
                ShadowCenterWorld = new PointF(trackPt.X, trackPt.Y + 0.5f * scale),
                ShadowRadiusX = unit * (0.72f - 0.16f * airNorm),
                ShadowRadiusY = unit * (0.12f - 0.03f * airNorm),
                ShadowAlpha = alpha * (0.85f - 0.35f * airNorm)
            };

            DrawCowCat3D(g, new PointF(trackPt.X, bodyCenterY), unit, pose, alpha);
        }

        private static PointF ClampPawY(PointF p, float maxY)
        {
            return p.Y > maxY ? new PointF(p.X, maxY) : p;
        }

        /// <summary>
        /// 绘制乖巧端坐、轻柔呼吸、偶尔眨眼与 BoBo 经典 J 形柔和摇尾的 3D 奶牛猫（含柔和垫面接触影）。
        /// </summary>
        internal static void DrawSittingIdleCowCat(
            Graphics g, PointF seatBottomCenter, float unitSize, float timeSec, bool flipX = false, float lookUpDeg = -4f, float opacity = 1f)
        {
            float breath = (float)Math.Sin(timeSec * 2.3f);
            float headNod = (float)Math.Sin(timeSec * 1.25f) * 2.8f;
            float earTwitch = (timeSec % 4.6f > 4.35f)
                ? (float)Math.Sin(((timeSec % 4.6f) - 4.35f) / 0.25f * Math.PI) * 1.2f
                : 0f;

            var pose = new CatPose
            {
                BodyPitchDeg = 0f,
                SpineArch = 0.1f,
                BodyStretchX = 1.0f + 0.014f * breath,
                BodySquashY = 1.0f - 0.014f * breath,
                HeadPitchDeg = lookUpDeg + headNod,
                HeadOffsetX = 0f,
                HeadOffsetY = -0.015f * breath,
                EarBounce = earTwitch,
                Blink = EvaluateBlink(timeSec),
                // Classic graceful upward BoBo J-curve tail sweeping from rump (198° -> curving cleanly UP to ~292°!)
                TailBaseDeg = 196f,
                TailSweepDeg = 98f,
                TailWavePhase = timeSec * 2.4f,
                TailWaveAmp = 0.24f,
                Breath = breath,
                FlipX = flipX,
                Sitting = true,
                HasGroundShadow = true,
                ShadowCenterWorld = new PointF(seatBottomCenter.X, seatBottomCenter.Y + 0.4f),
                ShadowRadiusX = unitSize * 0.54f,
                ShadowRadiusY = unitSize * 0.12f,
                ShadowAlpha = opacity * 0.95f
            };

            PointF center = new PointF(seatBottomCenter.X, seatBottomCenter.Y - unitSize * 0.50f);
            DrawCowCat3D(g, center, unitSize, pose, opacity);
        }

        /// <summary>
        /// 绘制「跨网登录」专属 3D 奶牛猫爬猫爬架舞台（物理零穿插交错路径）：
        /// - 左侧空旷地板起跳 → 跃上左下跳板(P1) → 紧贴中右剑麻立柱右前侧交替抓挠爬上中右跳板(P2) →
        ///   从 P2 向左上越过顶板右缘轻盈跃登顶层瞭望台 → 乖巧端坐、J 形柔尾轻摆并眺望顶部立体信号天线！
        /// </summary>
        internal static void DrawCatTreeClimbingScene(
            Graphics g, RectangleF stageRect, float timeSec, bool hasAuthUrl, float scale)
        {
            float stageR = 11f * scale;
            using (var stagePath = Theme.Round(stageRect, stageR))
            {
                using (var bgGrad = new LinearGradientBrush(
                    stageRect,
                    Color.FromArgb(250, 249, 246),
                    Color.FromArgb(240, 238, 232),
                    LinearGradientMode.Vertical))
                {
                    g.FillPath(bgGrad, stagePath);
                }

                GraphicsState clipSave = g.Save();
                g.SetClip(stagePath);

                // Physically realistic staggered cat-tower geometry (zero head-overhang collisions!)
                float floorY = stageRect.Bottom - 8.5f * scale;
                float baseTopY = floorY - 6.0f * scale;
                float postX = stageRect.X + stageRect.Width * 0.55f;
                float postW = 9.2f * scale;

                float lowPlatY = stageRect.Y + stageRect.Height * 0.69f;  // P1: left-center perch
                float midPlatY = stageRect.Y + stageRect.Height * 0.49f;  // P2: right perch (clear of Top right edge!)
                float topPlatY = stageRect.Y + stageRect.Height * 0.29f;  // Top lookout: upper-left/center perch

                var p1Rect = new RectangleF(stageRect.X + stageRect.Width * 0.26f, lowPlatY, stageRect.Width * 0.30f, 6.2f * scale);
                var p2Rect = new RectangleF(postX + postW * 0.30f, midPlatY, stageRect.Width * 0.33f, 6.2f * scale);
                var topRect = new RectangleF(stageRect.X + stageRect.Width * 0.16f, topPlatY, stageRect.Width * 0.48f, 7.0f * scale);

                // Soft ambient floor shadow
                using (var floorSh = new SolidBrush(Color.FromArgb(24, 36, 32, 26)))
                    g.FillEllipse(floorSh, stageRect.X + 8f * scale, floorY - 2f * scale, stageRect.Width - 16f * scale, 6.5f * scale);

                // 1. 3D 猫爬架（底座 + 圆柱剑麻立柱 + 交错三层绒垫跳板 + 摆动毛球 + 顶层立体信号天线）
                Draw3DCatTower(g, stageRect, floorY, postX, postW, p1Rect, p2Rect, topRect, timeSec, hasAuthUrl, scale);

                // 2. 真实 5 阶段零碰撞攀爬编舞（6.4 秒自然循环；拿到授权链接后停留在顶层乖坐眺望信号天线）
                float catUnit = 15.8f * scale;
                float launchX = stageRect.X + stageRect.Width * 0.15f; // Completely open space left of P1!
                float p1LandX = p1Rect.X + p1Rect.Width * 0.56f;
                float p2LandX = p2Rect.X + p2Rect.Width * 0.52f;
                float topSitX = topRect.X + topRect.Width * 0.60f; // Faces LEFT continuously from P4 landing toward left-mounted beacon!

                if (hasAuthUrl)
                {
                    float lookTrack = -9f + 4.5f * (float)Math.Sin(timeSec * 1.8f);
                    DrawSittingIdleCowCat(g, new PointF(topSitX, topPlatY + 0.6f * scale), catUnit * 1.06f, timeSec, true, lookTrack, 1f);
                }
                else
                {
                    const float cycleSec = 6.4f;
                    float cyc = (timeSec % cycleSec) / cycleSec;

                    if (cyc < 0.16f)
                    {
                        // Phase 1: Floor Crouch & Pre-Jump Coil in clear open left launch zone looking UP at P1
                        float t = cyc / 0.16f;
                        float coil = SmoothStep(t < 0.72f ? t / 0.72f : 1f);
                        float wiggle = (float)Math.Sin(t * Math.PI * 4.0) * 0.035f * coil;
                        float cy = baseTopY - catUnit * (0.48f - 0.11f * coil);
                        float maxY = (baseTopY - cy) / catUnit - 0.05f;
                        var pose = new CatPose
                        {
                            BodyPitchDeg = -14f * coil,
                            SpineArch = 0.36f * coil,
                            BodyStretchX = 1.0f - 0.10f * coil,
                            BodySquashY = 1.0f - 0.10f * coil,
                            HeadPitchDeg = -24f * coil,
                            HeadOffsetX = 0.06f * coil,
                            HeadOffsetY = 0.05f * coil,
                            EarBounce = -0.35f * coil,
                            Blink = EvaluateBlink(timeSec),
                            TailBaseDeg = 188f,
                            TailSweepDeg = 72f - 18f * coil,
                            TailWavePhase = timeSec * 7.2f,
                            TailWaveAmp = 0.30f,
                            FarFrontPaw = ClampPawY(new PointF(0.32f, 0.46f), maxY),
                            NearFrontPaw = ClampPawY(new PointF(0.42f, 0.48f), maxY),
                            FarHindPaw = ClampPawY(new PointF(-0.34f + wiggle, 0.48f), maxY),
                            NearHindPaw = ClampPawY(new PointF(-0.24f - wiggle, 0.49f), maxY),
                            FlipX = false,
                            Sitting = false,
                            HasGroundShadow = true,
                            ShadowCenterWorld = new PointF(launchX, baseTopY + 0.3f * scale),
                            ShadowRadiusX = catUnit * 0.64f,
                            ShadowRadiusY = catUnit * 0.11f,
                            ShadowAlpha = 0.92f
                        };
                        DrawCowCat3D(g, new PointF(launchX, cy), catUnit, pose, 1f);
                    }
                    else if (cyc < 0.35f)
                    {
                        // Phase 2: Graceful Spring Leap Arc from Floor Left -> Platform 1 (extended forelegs reaching toward P1!)
                        float t = (cyc - 0.16f) / 0.19f;
                        float e = SmoothStep(t);
                        float air = (float)Math.Sin(Math.PI * t);
                        float arc = air * 14.5f * scale;
                        float x = Lerp(launchX, p1LandX, e);
                        float startY = baseTopY - catUnit * 0.46f;
                        float endY = lowPlatY - catUnit * 0.54f;
                        float y = Lerp(startY, endY, e) - arc;
                        float landSquash = t > 0.80f ? (float)Math.Sin(((t - 0.80f) / 0.20f) * Math.PI) : 0f;

                        // Project shadow onto whichever surface is directly underneath the leaping cat (floor or P1!)
                        float surfY = (x >= p1Rect.X - 2f * scale) ? lowPlatY : baseTopY;
                        float distAboveSurf = Math.Max(0f, (surfY - (y + catUnit * 0.50f)) / (24f * scale));
                        var pose = new CatPose
                        {
                            BodyPitchDeg = Lerp(-30f, 9f, t) * (1f - landSquash),
                            SpineArch = -0.36f * air + 0.28f * landSquash,
                            BodyStretchX = 1.0f + 0.13f * air - 0.08f * landSquash,
                            BodySquashY = 1.0f - 0.07f * air - 0.08f * landSquash,
                            HeadPitchDeg = Lerp(-16f, 2f, t),
                            EarBounce = -0.55f * (float)Math.Cos(Math.PI * t),
                            Blink = 0f,
                            TailBaseDeg = 192f,
                            TailSweepDeg = 42f + 22f * (1f - air),
                            TailWavePhase = timeSec * 7.8f,
                            TailWaveAmp = 0.24f,
                            // Outstretched agile feline forelegs reaching forward, hind legs trailing cleanly!
                            FarFrontPaw = LerpPt(new PointF(0.60f, 0.24f), new PointF(0.42f, 0.52f), e),
                            NearFrontPaw = LerpPt(new PointF(0.68f, 0.18f), new PointF(0.34f, 0.54f), e),
                            FarHindPaw = LerpPt(new PointF(-0.62f, 0.46f), new PointF(-0.34f, 0.52f), e),
                            NearHindPaw = LerpPt(new PointF(-0.54f, 0.52f), new PointF(-0.26f, 0.54f), e),
                            FlipX = false,
                            Sitting = false,
                            HasGroundShadow = true,
                            ShadowCenterWorld = new PointF(x, surfY + 0.3f * scale),
                            ShadowRadiusX = catUnit * Math.Max(0.32f, 0.64f - 0.24f * distAboveSurf),
                            ShadowRadiusY = catUnit * Math.Max(0.06f, 0.11f - 0.04f * distAboveSurf),
                            ShadowAlpha = Math.Max(0.18f, 0.85f * (1f - 0.55f * distAboveSurf))
                        };
                        DrawCowCat3D(g, new PointF(x, y), catUnit, pose, 1f);
                    }
                    else if (cyc < 0.62f)
                    {
                        // Phase 3: Hand-over-hand Sisal Post Climb & Vault onto Platform 2 (CLEAR of Top Platform overhang!)
                        float t = (cyc - 0.35f) / 0.27f;
                        float climbE = SmoothStep(t);
                        float climbPhase = t * (float)(Math.PI * 4.5);
                        float lReach = (float)Math.Sin(climbPhase);
                        float rReach = (float)Math.Sin(climbPhase + Math.PI);

                        // Move along RIGHT/FRONT face of the sisal column up onto P2 (open sky on right side!)
                        float x;
                        float y;
                        float pitch;
                        if (t < 0.68f)
                        {
                            float ct = SmoothStep(t / 0.68f);
                            x = Lerp(p1LandX + 4f * scale, postX + 4.5f * scale, Math.Min(1f, ct * 1.4f));
                            y = Lerp(lowPlatY - catUnit * 0.50f, midPlatY - catUnit * 0.52f, ct);
                            pitch = -44f;
                        }
                        else
                        {
                            float vt = SmoothStep((t - 0.68f) / 0.32f);
                            x = Lerp(postX + 4.5f * scale, p2LandX, vt);
                            y = midPlatY - catUnit * 0.54f - (float)Math.Sin(Math.PI * vt) * 5.5f * scale;
                            pitch = Lerp(-44f, 4f, vt);
                        }

                        var pose = new CatPose
                        {
                            BodyPitchDeg = pitch,
                            SpineArch = 0.14f * (float)Math.Sin(climbPhase * 2f),
                            BodyStretchX = 1.04f,
                            BodySquashY = 0.96f,
                            HeadPitchDeg = Math.Min(0f, pitch * 0.45f),
                            EarBounce = 0.35f * lReach,
                            Blink = 0f,
                            TailBaseDeg = 196f,
                            TailSweepDeg = 68f + 16f * lReach,
                            TailWavePhase = timeSec * 8.5f,
                            TailWaveAmp = 0.25f,
                            // Both front and hind paws visibly gripping/pushing against the sisal post!
                            FarFrontPaw = new PointF(0.46f + 0.14f * lReach, 0.24f - 0.10f * lReach),
                            NearFrontPaw = new PointF(0.50f + 0.14f * rReach, 0.28f - 0.10f * rReach),
                            FarHindPaw = new PointF(-0.34f + 0.12f * rReach, 0.42f - 0.08f * rReach),
                            NearHindPaw = new PointF(-0.28f + 0.12f * lReach, 0.46f - 0.08f * lReach),
                            FlipX = false,
                            Sitting = false,
                            HasGroundShadow = t >= 0.68f,
                            ShadowCenterWorld = new PointF(x, midPlatY + 0.3f * scale),
                            ShadowRadiusX = catUnit * 0.55f,
                            ShadowRadiusY = catUnit * 0.10f,
                            ShadowAlpha = t >= 0.68f ? 0.72f : 0f
                        };
                        DrawCowCat3D(g, new PointF(x, y), catUnit, pose, 1f);
                    }
                    else if (cyc < 0.79f)
                    {
                        // Phase 4: Clean Arcing Hop UP-LEFT from P2 OVER Top Platform's right lip -> squarely onto Top Platform!
                        float t = (cyc - 0.62f) / 0.17f;
                        float e = SmoothStep(t);
                        float air = (float)Math.Sin(Math.PI * t);
                        float arc = air * 14f * scale;
                        float x = Lerp(p2LandX, topSitX, e);
                        float y = Lerp(midPlatY - catUnit * 0.54f, topPlatY - catUnit * 0.54f, e) - arc;
                        float landSquash = t > 0.80f ? (float)Math.Sin(((t - 0.80f) / 0.20f) * Math.PI) : 0f;

                        // Keep all paws strictly ABOVE topPlatY once clearing over topRect so hind legs NEVER hang below the board!
                        float surfY = (x <= topRect.Right + 2f * scale) ? topPlatY : midPlatY;
                        float maxPawY = Math.Min(0.52f, (surfY - y) / catUnit - 0.05f);
                        float distAbove = Math.Max(0f, (surfY - (y + catUnit * 0.50f)) / (24f * scale));

                        var pose = new CatPose
                        {
                            BodyPitchDeg = Lerp(-28f, 7f, t) * (1f - landSquash),
                            SpineArch = -0.34f * air + 0.24f * landSquash,
                            BodyStretchX = 1.0f + 0.12f * air - 0.08f * landSquash,
                            BodySquashY = 1.0f - 0.07f * air - 0.08f * landSquash,
                            HeadPitchDeg = Lerp(-14f, 0f, t),
                            EarBounce = -0.45f * (float)Math.Cos(Math.PI * t),
                            Blink = 0f,
                            TailBaseDeg = 194f,
                            TailSweepDeg = 48f + 24f * (1f - air),
                            TailWavePhase = timeSec * 8.0f,
                            TailWaveAmp = 0.22f,
                            FarFrontPaw = ClampPawY(LerpPt(new PointF(0.58f, 0.24f), new PointF(0.38f, 0.50f), e), maxPawY),
                            NearFrontPaw = ClampPawY(LerpPt(new PointF(0.64f, 0.18f), new PointF(0.32f, 0.52f), e), maxPawY),
                            FarHindPaw = ClampPawY(LerpPt(new PointF(-0.56f, 0.42f), new PointF(-0.30f, 0.48f), e), maxPawY),
                            NearHindPaw = ClampPawY(LerpPt(new PointF(-0.48f, 0.46f), new PointF(-0.24f, 0.50f), e), maxPawY),
                            FlipX = true,
                            Sitting = false,
                            HasGroundShadow = true,
                            ShadowCenterWorld = new PointF(x, surfY + 0.3f * scale),
                            ShadowRadiusX = catUnit * Math.Max(0.30f, 0.60f - 0.22f * distAbove),
                            ShadowRadiusY = catUnit * Math.Max(0.06f, 0.10f - 0.04f * distAbove),
                            ShadowAlpha = Math.Max(0.18f, 0.84f * (1f - 0.55f * distAbove))
                        };
                        DrawCowCat3D(g, new PointF(x, y), catUnit, pose, 1f);
                    }
                    else
                    {
                        // Phase 5: Victorious calm perch on Top Lookout Platform, continuously facing left at the signal antenna!
                        float localT = (cyc - 0.79f) / 0.21f;
                        float settle = localT < 0.16f ? (float)Math.Sin((localT / 0.16f) * Math.PI) * 1.1f * scale : 0f;
                        DrawSittingIdleCowCat(g, new PointF(topSitX, topPlatY + 0.6f * scale + settle), catUnit * 1.06f, timeSec, true, -8f, 1f);
                    }
                }

                g.Restore(clipSave);
                using (var borderPen = new Pen(Theme.Stroke, 1f))
                    g.DrawPath(borderPen, stagePath);
            }
        }

        private static void Draw3DCatTower(
            Graphics g, RectangleF stageRect, float floorY, float postX, float postW,
            RectangleF p1Rect, RectangleF p2Rect, RectangleF topRect, float timeSec, bool hasAuthUrl, float scale)
        {
            // 1. Cylindrical sisal-wrapped column with 3D cylindrical lighting
            var postRect = new RectangleF(postX - postW * 0.5f, topRect.Bottom - 1f * scale, postW, Math.Max(8f, floorY - 5f * scale - (topRect.Bottom - 1f * scale)));
            using (var postGrad = new LinearGradientBrush(postRect, Color.FromArgb(236, 224, 200), Color.FromArgb(182, 165, 136), LinearGradientMode.Horizontal))
            {
                ColorBlend cb = new ColorBlend(3);
                cb.Colors = new[] { Color.FromArgb(216, 202, 176), Color.FromArgb(245, 236, 218), Color.FromArgb(174, 157, 128) };
                cb.Positions = new[] { 0f, 0.34f, 1f };
                postGrad.InterpolationColors = cb;
                g.FillRectangle(postGrad, postRect);
            }
            using (var ropeLight = new Pen(Color.FromArgb(95, 255, 250, 238), 1.0f * scale))
            using (var ropeDark = new Pen(Color.FromArgb(95, 138, 122, 96), 1.0f * scale))
            {
                for (float ry = postRect.Y + 3.5f * scale; ry < postRect.Bottom - 2.5f * scale; ry += 4.5f * scale)
                {
                    g.DrawLine(ropeDark, postRect.X + 0.8f, ry, postRect.Right - 0.8f, ry + 2.1f * scale);
                    g.DrawLine(ropeLight, postRect.X + 0.8f, ry + 1.0f * scale, postRect.Right - 0.8f, ry + 3.1f * scale);
                }
            }
            using (var postRim = new Pen(Color.FromArgb(120, 145, 132, 110), 0.9f))
                g.DrawRectangle(postRim, postRect.X, postRect.Y, postRect.Width, postRect.Height);

            // 2. Hanging plush pom-pom toy under Platform 2 (gentle natural swing)
            float swingAmp = hasAuthUrl ? 0.08f : 0.25f;
            float swayRad = (float)Math.Sin(timeSec * 3.0f) * swingAmp;
            PointF toyAnchor = new PointF(p2Rect.Right - 9f * scale, p2Rect.Bottom - 0.5f * scale);
            float cordLen = 13.5f * scale;
            PointF toyCenter = new PointF(toyAnchor.X + (float)Math.Sin(swayRad) * cordLen, toyAnchor.Y + (float)Math.Cos(swayRad) * cordLen);
            using (var cordPen = new Pen(Color.FromArgb(145, 155, 144, 128), 1.0f * scale))
                g.DrawLine(cordPen, toyAnchor, toyCenter);
            float toyR = 3.5f * scale;
            Draw3DSphere(g, toyCenter, toyR, toyR, Color.FromArgb(255, 253, 248), Color.FromArgb(232, 226, 215), Color.FromArgb(196, 188, 174), 1f);

            // 3. Base oak plinth + 3 staggered plush velvet platforms with soft AO shadows
            Draw3DPlatform(g, new RectangleF(stageRect.X + 8f * scale, floorY - 6f * scale, stageRect.Width - 16f * scale, 6.2f * scale), true, scale);
            Draw3DPlatform(g, p1Rect, false, scale);
            Draw3DPlatform(g, p2Rect, false, scale);
            Draw3DPlatform(g, topRect, false, scale);

            // 4. Cohesive 3D signal antenna mounted cleanly on Top Platform's LEFT corner (zero P4 jump intersection!)
            float antX = topRect.Left + 8.5f * scale;
            float antBaseY = topRect.Y + 0.5f * scale;
            float antTipY = topRect.Y - 12.5f * scale;
            using (var stemPen = new Pen(Color.FromArgb(156, 154, 148), 1.5f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(stemPen, antX, antBaseY, antX, antTipY);
            using (var capBr = new SolidBrush(Color.FromArgb(182, 178, 170)))
                g.FillEllipse(capBr, antX - 2.6f * scale, antBaseY - 1.4f * scale, 5.2f * scale, 2.4f * scale);
            Color beaconCol = hasAuthUrl ? Theme.WarningDot : Theme.Accent;
            // Fixed core radius + gentle ui-moments Breath Orb halo
            Theme.DrawBreathOrb(g, new PointF(antX, antTipY), 2.7f * scale, beaconCol, hasAuthUrl ? timeSec : (timeSec * 0.45f), true);
        }

        private static void Draw3DPlatform(Graphics g, RectangleF rect, bool woodBase, float scale)
        {
            float r = Math.Min(rect.Height * 0.48f, 3.4f * scale);
            var shRect = new RectangleF(rect.X + 1.4f * scale, rect.Y + 2.0f * scale, rect.Width - 1.4f * scale, rect.Height);
            using (var sp = Theme.Round(shRect, r))
            using (var sb = new SolidBrush(Color.FromArgb(24, 32, 28, 24)))
                g.FillPath(sb, sp);

            Color topCol = woodBase ? Color.FromArgb(232, 222, 204) : Color.FromArgb(255, 255, 253);
            Color botCol = woodBase ? Color.FromArgb(204, 190, 168) : Color.FromArgb(231, 228, 221);
            Color rimCol = woodBase ? Color.FromArgb(172, 158, 136) : Color.FromArgb(202, 198, 190);
            using (var p = Theme.Round(rect, r))
            {
                using (var lg = new LinearGradientBrush(rect, topCol, botCol, LinearGradientMode.Vertical))
                    g.FillPath(lg, p);
                using (var topHi = new Pen(Color.FromArgb(195, 255, 255, 255), 1.0f))
                    g.DrawLine(topHi, rect.X + r, rect.Y + 1f, rect.Right - r, rect.Y + 1f);
                using (var bp = new Pen(rimCol, 0.95f))
                    g.DrawPath(bp, p);
            }
        }

        private static void DrawCowCat3D(Graphics g, PointF center, float unit, CatPose pose, float opacity)
        {
            if (unit < 4f || opacity <= 0.02f) return;

            // Surface-anchored soft ambient occlusion contact shadow
            if (pose.HasGroundShadow && pose.ShadowAlpha > 0.02f && pose.ShadowRadiusX > 1f && pose.ShadowRadiusY > 0.6f)
            {
                int sa = (int)Math.Round(56f * Clamp01(pose.ShadowAlpha));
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
                            pgb.CenterColor = Color.FromArgb(sa, 22, 24, 28);
                            pgb.SurroundColors = new[] { Color.FromArgb(0, 22, 24, 28) };
                            g.FillPath(pgb, gp);
                        }
                    }
                }
            }

            GraphicsState worldSave = g.Save();
            try
            {
                g.TranslateTransform(center.X, center.Y);
                if (pose.FlipX) g.ScaleTransform(-1f, 1f);

                if (pose.Sitting)
                {
                    DrawSittingBody3D(g, unit, pose, opacity);
                }
                else
                {
                    g.RotateTransform(pose.BodyPitchDeg);
                    g.ScaleTransform(pose.BodyStretchX, pose.BodySquashY);
                    DrawQuadrupedBody3D(g, unit, pose, opacity);
                }
            }
            finally
            {
                g.Restore(worldSave);
            }
        }

        private static void DrawQuadrupedBody3D(Graphics g, float u, CatPose pose, float opacity)
        {
            PointF hip = new PointF(-0.34f * u, 0.02f * u);
            PointF shoulder = new PointF(0.32f * u, -0.02f * u);
            float archY = -pose.SpineArch * 0.18f * u;

            // 1. Volumetric Curved Tail (gracefully sweeping behind & up)
            DrawVolumetricTail3D(g, new PointF(hip.X - 0.14f * u, hip.Y - 0.08f * u), u,
                pose.TailBaseDeg, pose.TailSweepDeg, pose.TailWavePhase, pose.TailWaveAmp, opacity);

            // 2. Far-side limbs (AO darkened for crisp 3D depth)
            DrawFelineHindLeg3D(g,
                new PointF(hip.X + 0.03f * u, hip.Y + 0.03f * u),
                new PointF(pose.FarHindPaw.X * u, pose.FarHindPaw.Y * u),
                true, u, opacity);
            DrawFelineFrontLeg3D(g,
                new PointF(shoulder.X + 0.03f * u, shoulder.Y + 0.05f * u),
                new PointF(pose.FarFrontPaw.X * u, pose.FarFrontPaw.Y * u),
                true, u, opacity);

            // 3. Soft 3D Throat Underside (behind torso; black velvet nape is fused seamlessly OVER shoulder after torso!)
            PointF headCenter = new PointF(shoulder.X + (0.25f + pose.HeadOffsetX) * u, shoulder.Y + (-0.21f + pose.HeadOffsetY) * u);
            DrawNeckThroat3D(g, shoulder, headCenter, u, opacity);

            // 4. Sculpted 3D Plush Torso (thicker athletic ribcage + deep wrapped velvet-black cow saddle!)
            using (var torsoPath = BuildFlexingTorsoPath(hip, shoulder, archY, u))
            {
                RectangleF tb = torsoPath.GetBounds();
                using (var bodyGrad = new LinearGradientBrush(
                    new PointF(tb.Left, tb.Top - 2f),
                    new PointF(tb.Left + tb.Width * 0.18f, tb.Bottom + 2f),
                    ScaleAlpha(Color.FromArgb(255, 255, 253), opacity),
                    ScaleAlpha(Color.FromArgb(204, 200, 192), opacity)))
                {
                    ColorBlend cb = new ColorBlend(3);
                    cb.Colors = new[]
                    {
                        ScaleAlpha(Color.FromArgb(255, 255, 253), opacity),
                        ScaleAlpha(Color.FromArgb(245, 243, 238), opacity),
                        ScaleAlpha(Color.FromArgb(192, 188, 180), opacity)
                    };
                    cb.Positions = new[] { 0f, 0.55f, 1f };
                    bodyGrad.InterpolationColors = cb;
                    g.FillPath(bodyGrad, torsoPath);
                }

                // Deep wrapped velvet-black cow-cat saddle extending continuously across upper shoulder & nape!
                GraphicsState torsoClip = g.Save();
                g.SetClip(torsoPath);
                using (var patchPath = new GraphicsPath())
                {
                    patchPath.AddBezier(
                        hip.X - 0.34f * u, hip.Y + 0.38f * u,
                        hip.X - 0.28f * u, hip.Y - 0.38f * u,
                        shoulder.X + 0.34f * u, shoulder.Y - 0.42f * u + archY,
                        shoulder.X + 0.36f * u, shoulder.Y + 0.04f * u);
                    patchPath.AddBezier(
                        shoulder.X + 0.36f * u, shoulder.Y + 0.04f * u,
                        shoulder.X + 0.04f * u, shoulder.Y + 0.11f * u + archY * 0.35f,
                        hip.X + 0.16f * u, hip.Y + 0.12f * u,
                        hip.X - 0.02f * u, hip.Y + 0.38f * u);
                    patchPath.CloseFigure();

                    using (var velvetGrad = new LinearGradientBrush(
                        new PointF(tb.Left, tb.Top - 1f),
                        new PointF(tb.Left, tb.Bottom + 1f),
                        ScaleAlpha(Color.FromArgb(84, 86, 92), opacity),
                        ScaleAlpha(Color.FromArgb(18, 19, 22), opacity)))
                    {
                        ColorBlend vcb = new ColorBlend(3);
                        vcb.Colors = new[]
                        {
                            ScaleAlpha(Color.FromArgb(88, 90, 96), opacity),
                            ScaleAlpha(Color.FromArgb(34, 36, 40), opacity),
                            ScaleAlpha(Color.FromArgb(18, 19, 22), opacity)
                        };
                        vcb.Positions = new[] { 0f, 0.42f, 1f };
                        velvetGrad.InterpolationColors = vcb;
                        g.FillPath(velvetGrad, patchPath);
                    }
                }
                // Soft top studio rim highlight along spine
                using (var rimPen = new Pen(ScaleAlpha(Color.FromArgb(95, 255, 255, 255), opacity), Math.Max(1.0f, 0.055f * u)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawBezier(rimPen,
                        hip.X - 0.06f * u, hip.Y - 0.20f * u,
                        -0.04f * u, -0.24f * u + archY,
                        0.14f * u, -0.24f * u + archY,
                        shoulder.X + 0.02f * u, shoulder.Y - 0.19f * u);
                }
                g.Restore(torsoClip);

                using (var rimOutline = new Pen(ScaleAlpha(Color.FromArgb(46, 28, 30, 34), opacity), Math.Max(0.75f, 0.030f * u)))
                    g.DrawPath(rimOutline, torsoPath);
            }

            // 4b. Seamless velvet-black nape bridge layered smoothly over upper shoulder into skull crown (ZERO white collar seam!)
            DrawNeckNape3D(g, shoulder, headCenter, u, opacity);

            // 5. Near-side limbs (brighter key-lit foreground)
            DrawFelineHindLeg3D(g,
                new PointF(hip.X - 0.02f * u, hip.Y + 0.05f * u),
                new PointF(pose.NearHindPaw.X * u, pose.NearHindPaw.Y * u),
                false, u, opacity);
            DrawFelineFrontLeg3D(g,
                new PointF(shoulder.X - 0.02f * u, shoulder.Y + 0.06f * u),
                new PointF(pose.NearFrontPaw.X * u, pose.NearFrontPaw.Y * u),
                false, u, opacity);

            // 6. Sculpted 3D Head (counter-rotated to stay steady & focused ahead!)
            GraphicsState headSave = g.Save();
            g.TranslateTransform(headCenter.X, headCenter.Y);
            g.RotateTransform(pose.HeadPitchDeg - pose.BodyPitchDeg);
            DrawHead3D(g, u * 0.305f, pose.EarBounce, pose.Blink, opacity);
            g.Restore(headSave);
        }

        private static void DrawNeckThroat3D(Graphics g, PointF shoulder, PointF headCenter, float u, float opacity)
        {
            PointF throatA = new PointF(shoulder.X + 0.06f * u, shoulder.Y + 0.06f * u);
            PointF throatB = new PointF(headCenter.X + 0.01f * u, headCenter.Y + 0.14f * u);
            Draw3DCapsule(g, throatA, throatB, 0.23f * u, Color.FromArgb(248, 246, 241), Color.FromArgb(204, 200, 192), opacity);
        }

        private static void DrawNeckNape3D(Graphics g, PointF shoulder, PointF headCenter, float u, float opacity)
        {
            PointF napeA = new PointF(shoulder.X - 0.04f * u, shoulder.Y - 0.11f * u);
            PointF napeB = new PointF(headCenter.X - 0.09f * u, headCenter.Y - 0.05f * u);
            Draw3DCapsule(g, napeA, napeB, 0.24f * u, Color.FromArgb(66, 68, 74), Color.FromArgb(20, 21, 25), opacity);
        }

        /// <summary>真实猫科前肢：短上臂 → 向后微屈肘关节 → 纤细前臂 → 柔软前翘白肉垫。</summary>
        private static void DrawFelineFrontLeg3D(Graphics g, PointF shoulder, PointF paw, bool isFar, float u, float opacity)
        {
            PointF elbow = SolveTwoBoneIk(shoulder, paw, 0.255f * u, 0.265f * u, 1f);
            Color cHi = isFar ? Color.FromArgb(226, 222, 215) : Color.FromArgb(255, 255, 253);
            Color cMid = isFar ? Color.FromArgb(202, 198, 190) : Color.FromArgb(238, 235, 228);
            Color cLo = isFar ? Color.FromArgb(172, 167, 159) : Color.FromArgb(196, 192, 184);

            Draw3DCapsule(g, shoulder, elbow, 0.145f * u, cHi, cLo, opacity);
            Draw3DCapsule(g, elbow, paw, 0.105f * u, cHi, cLo, opacity);
            Draw3DSphere(g, new PointF(paw.X + 0.032f * u, paw.Y), 0.090f * u, 0.062f * u, cHi, cMid, cLo, opacity);
        }

        /// <summary>真实猫科三段式 Z 形后肢：随伸展度平滑过渡（收拢时前膝后踝标准 Z 折，后蹬/腾空时自然舒展绝不反折尖角）。</summary>
        private static void DrawFelineHindLeg3D(Graphics g, PointF hip, PointF paw, bool isFar, float u, float opacity)
        {
            Color cHi = isFar ? Color.FromArgb(46, 48, 52) : Color.FromArgb(74, 76, 82);
            Color cMid = isFar ? Color.FromArgb(24, 25, 28) : Color.FromArgb(34, 36, 40);
            Color cLo = Color.FromArgb(14, 15, 18);

            // Extension ratio: 0 = tucked/under-hip (tight Z-fold), 1 = streaming back in midair (sleek open sweep)
            float dxN = (paw.X - hip.X) / u;
            float dyN = (paw.Y - hip.Y) / u;
            float backExt = Clamp01((-dxN - 0.04f) / 0.30f);

            // 1. Forward-angled muscular feline thigh -> knee
            PointF knee = new PointF(
                hip.X + (Lerp(0.14f, -0.05f, backExt) + Math.Max(0f, dxN) * 0.28f) * u,
                hip.Y + (Lerp(0.15f, 0.14f, backExt) + Math.Max(0f, dyN) * 0.15f) * u);

            // 2. Natural feline hock (ankle): cleanly behind knee while never snapping sharply behind paw on push-off/extension!
            float midX = Lerp(knee.X, paw.X, 0.52f);
            float hockBack = Lerp(0.105f, 0.025f, backExt) * u;
            PointF hock = new PointF(midX - hockBack, Lerp(knee.Y, paw.Y, 0.54f));

            // Muscular thigh volume + sculpted hip haunch + lower shin + metatarsal + rounded hind paw
            Draw3DCapsule(g, hip, knee, 0.195f * u, cHi, cLo, opacity);
            Draw3DSphere(g, new PointF(Lerp(hip.X, knee.X, 0.38f), Lerp(hip.Y, knee.Y, 0.38f)), 0.145f * u, 0.165f * u, cHi, cMid, cLo, opacity);
            Draw3DCapsule(g, knee, hock, 0.120f * u, cHi, cLo, opacity);
            Draw3DCapsule(g, hock, paw, 0.092f * u, cHi, cLo, opacity);
            Draw3DSphere(g, new PointF(paw.X + 0.030f * u, paw.Y), 0.088f * u, 0.060f * u, cHi, cMid, cLo, opacity);
        }

        private static void DrawSittingBody3D(Graphics g, float u, CatPose pose, float opacity)
        {
            float breath = pose.Breath;
            // 1. Iconic BoBo graceful upward-sweeping J-curve 3D tail
            DrawVolumetricTail3D(g, new PointF(-0.22f * u, 0.28f * u), u * 1.06f,
                pose.TailBaseDeg, pose.TailSweepDeg, pose.TailWavePhase, pose.TailWaveAmp, opacity);

            // 2. Sculpted seated pear-shaped plush body
            using (var bodyPath = new GraphicsPath())
            {
                float bx = 0.02f * u;
                float by = 0.06f * u;
                float rx = (0.35f + 0.015f * breath) * u;
                float ry = (0.44f - 0.010f * breath) * u;
                bodyPath.AddBezier(
                    bx - rx * 0.72f, by - ry * 0.76f,
                    bx - rx * 1.16f, by + ry * 0.15f,
                    bx - rx * 0.92f, by + ry * 1.02f,
                    bx - rx * 0.08f, by + ry * 1.02f);
                bodyPath.AddBezier(
                    bx - rx * 0.08f, by + ry * 1.02f,
                    bx + rx * 0.85f, by + ry * 1.02f,
                    bx + rx * 0.98f, by + ry * 0.18f,
                    bx + rx * 0.62f, by - ry * 0.76f);
                bodyPath.AddBezier(
                    bx + rx * 0.62f, by - ry * 0.76f,
                    bx + rx * 0.25f, by - ry * 1.05f,
                    bx - rx * 0.35f, by - ry * 1.05f,
                    bx - rx * 0.72f, by - ry * 0.76f);
                bodyPath.CloseFigure();

                RectangleF bb = bodyPath.GetBounds();
                using (var whiteGrad = new LinearGradientBrush(
                    new PointF(bb.Right, bb.Top),
                    new PointF(bb.Left, bb.Bottom),
                    ScaleAlpha(Color.FromArgb(255, 255, 253), opacity),
                    ScaleAlpha(Color.FromArgb(202, 198, 190), opacity)))
                {
                    g.FillPath(whiteGrad, bodyPath);
                }

                GraphicsState clip = g.Save();
                g.SetClip(bodyPath);
                using (var saddle = new GraphicsPath())
                {
                    saddle.AddEllipse(bx - rx * 1.28f, by - ry * 0.90f, rx * 1.66f, ry * 2.00f);
                    using (var vg = new LinearGradientBrush(
                        new PointF(bb.Left, bb.Top),
                        new PointF(bb.Right, bb.Bottom),
                        ScaleAlpha(Color.FromArgb(78, 80, 86), opacity),
                        ScaleAlpha(Color.FromArgb(18, 19, 22), opacity)))
                    {
                        g.FillPath(vg, saddle);
                    }
                }
                using (var chestGlow = new SolidBrush(ScaleAlpha(Color.FromArgb(82, 255, 255, 255), opacity)))
                    g.FillEllipse(chestGlow, bx + 0.02f * u, by - 0.16f * u, 0.18f * u, 0.30f * u);
                g.Restore(clip);

                using (var outline = new Pen(ScaleAlpha(Color.FromArgb(48, 28, 30, 34), opacity), Math.Max(0.75f, 0.030f * u)))
                    g.DrawPath(outline, bodyPath);
            }

            // 3. Tucked plush black hind haunch
            Draw3DSphere(g, new PointF(-0.18f * u, 0.31f * u), 0.19f * u, 0.18f * u,
                Color.FromArgb(76, 78, 84), Color.FromArgb(30, 31, 35), Color.FromArgb(16, 17, 20), opacity);

            // 4. Neatly tucked front paws resting cleanly on the cushion
            Draw3DSphere(g, new PointF(0.24f * u, 0.43f * u), 0.10f * u, 0.072f * u,
                Color.FromArgb(242, 240, 235), Color.FromArgb(214, 210, 202), Color.FromArgb(176, 171, 163), opacity);
            Draw3DSphere(g, new PointF(0.13f * u, 0.45f * u), 0.11f * u, 0.078f * u,
                Color.FromArgb(255, 255, 253), Color.FromArgb(236, 233, 226), Color.FromArgb(196, 192, 184), opacity);

            // 5. Sculpted 3D Head
            GraphicsState headSave = g.Save();
            g.TranslateTransform(0.08f * u, (-0.36f + pose.HeadOffsetY) * u);
            g.RotateTransform(pose.HeadPitchDeg);
            DrawHead3D(g, u * 0.335f, pose.EarBounce, pose.Blink, opacity);
            g.Restore(headSave);
        }

        private static GraphicsPath BuildFlexingTorsoPath(PointF hip, PointF shoulder, float archY, float u)
        {
            var path = new GraphicsPath();
            float rHip = 0.255f * u;
            float rSh = 0.250f * u;
            float midX = (hip.X + shoulder.X) * 0.5f;

            path.AddBezier(
                hip.X - rHip * 0.85f, hip.Y - rHip * 0.35f,
                hip.X - rHip * 0.15f, hip.Y - rHip * 1.12f + archY * 0.5f,
                midX, -0.265f * u + archY,
                shoulder.X + rSh * 0.35f, shoulder.Y - rSh * 0.94f);
            path.AddBezier(
                shoulder.X + rSh * 0.35f, shoulder.Y - rSh * 0.94f,
                shoulder.X + rSh * 1.12f, shoulder.Y - rSh * 0.52f,
                shoulder.X + rSh * 1.05f, shoulder.Y + rSh * 0.62f,
                shoulder.X + rSh * 0.10f, shoulder.Y + rSh * 0.90f);
            path.AddBezier(
                shoulder.X + rSh * 0.10f, shoulder.Y + rSh * 0.90f,
                midX + 0.05f * u, 0.22f * u + archY * 0.55f,
                hip.X + rHip * 0.35f, hip.Y + rHip * 0.88f,
                hip.X - rHip * 0.30f, hip.Y + rHip * 0.88f);
            path.AddBezier(
                hip.X - rHip * 0.30f, hip.Y + rHip * 0.88f,
                hip.X - rHip * 1.08f, hip.Y + rHip * 0.72f,
                hip.X - rHip * 1.12f, hip.Y + rHip * 0.05f,
                hip.X - rHip * 0.85f, hip.Y - rHip * 0.35f);
            path.CloseFigure();
            return path;
        }

        private static void Draw3DCapsule(Graphics g, PointF a, PointF b, float width, Color lightCol, Color shadowCol, float opacity)
        {
            float dx = b.X - a.X;
            float dy = b.Y - a.Y;
            if (dx * dx + dy * dy < 0.25f) return;
            using (var shadowPen = new Pen(ScaleAlpha(shadowCol, opacity), width) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var corePen = new Pen(ScaleAlpha(lightCol, opacity), width * 0.68f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(shadowPen, a, b);
                float off = width * 0.14f;
                g.DrawLine(corePen, a.X - off, a.Y - off, b.X - off, b.Y - off);
            }
        }

        /// <summary>6 段渐细 3D 体积尾巴：支持从水平后摆到优雅上翘 BoBo J 形弧线 + 尾尖柔波。</summary>
        private static void DrawVolumetricTail3D(
            Graphics g, PointF basePt, float u, float baseDeg, float sweepDeg, float wavePhase, float waveAmp, float opacity)
        {
            const int segs = 6;
            var pts = new PointF[segs + 1];
            pts[0] = basePt;
            float segLen = 0.140f * u;
            float baseRad = baseDeg * (float)(Math.PI / 180.0);
            float sweepRad = sweepDeg * (float)(Math.PI / 180.0);

            for (int i = 1; i <= segs; i++)
            {
                float frac = i / (float)segs;
                float wave = (float)Math.Sin(wavePhase - frac * 2.2f) * waveAmp * (0.25f + 0.75f * frac);
                float curAng = baseRad + frac * frac * sweepRad + wave;
                pts[i] = new PointF(
                    pts[i - 1].X + (float)Math.Cos(curAng) * segLen,
                    pts[i - 1].Y + (float)Math.Sin(curAng) * segLen);
            }

            float baseW = Math.Max(2.2f, 0.150f * u);
            using (var tailDark = new Pen(ScaleAlpha(Color.FromArgb(24, 25, 29), opacity), baseW) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var tailSpec = new Pen(ScaleAlpha(Color.FromArgb(84, 87, 94), opacity), baseW * 0.42f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawCurve(tailDark, pts, 0.60f);
                var hiPts = new PointF[pts.Length];
                float off = baseW * 0.18f;
                for (int i = 0; i < pts.Length; i++) hiPts[i] = new PointF(pts[i].X - off, pts[i].Y - off);
                g.DrawCurve(tailSpec, hiPts, 0.60f);
            }
        }

        private static void DrawHead3D(Graphics g, float r, float earBounce, float blink, float opacity)
        {
            DrawSculptedEar3D(g, new PointF(0.42f * r, -0.62f * r), r * 0.56f, 18f + earBounce * 5f, true, opacity);

            float headRx = r * 1.12f;
            float headRy = r * 0.96f;
            using (var headPath = new GraphicsPath())
            {
                headPath.AddEllipse(-headRx, -headRy, headRx * 2f, headRy * 2f);
                Draw3DSphere(g, PointF.Empty, headRx, headRy,
                    Color.FromArgb(255, 255, 253), Color.FromArgb(244, 241, 235), Color.FromArgb(200, 196, 188), opacity);

                GraphicsState hClip = g.Save();
                g.SetClip(headPath);
                using (var maskPath = new GraphicsPath())
                {
                    maskPath.AddBezier(
                        -headRx * 1.15f, -headRy * 0.25f,
                        -headRx * 0.95f, -headRy * 1.25f,
                        headRx * 0.95f, -headRy * 1.25f,
                        headRx * 1.15f, -headRy * 0.10f);
                    maskPath.AddBezier(
                        headRx * 1.15f, -headRy * 0.10f,
                        headRx * 0.62f, -headRy * 0.02f,
                        headRx * 0.36f, headRy * 0.34f,
                        0.05f * r, headRy * 0.14f);
                    maskPath.AddBezier(
                        0.05f * r, headRy * 0.14f,
                        -headRx * 0.36f, headRy * 0.32f,
                        -headRx * 0.85f, headRy * 0.45f,
                        -headRx * 1.15f, headRy * 0.50f);
                    maskPath.CloseFigure();

                    using (var maskGrad = new LinearGradientBrush(
                        new PointF(-headRx, -headRy),
                        new PointF(headRx, headRy * 0.5f),
                        ScaleAlpha(Color.FromArgb(78, 80, 86), opacity),
                        ScaleAlpha(Color.FromArgb(20, 21, 24), opacity)))
                    {
                        g.FillPath(maskGrad, maskPath);
                    }
                }
                using (var crownHi = new SolidBrush(ScaleAlpha(Color.FromArgb(54, 255, 255, 255), opacity)))
                    g.FillEllipse(crownHi, -0.48f * r, -0.82f * r, 0.84f * r, 0.34f * r);
                g.Restore(hClip);

                using (var headRim = new Pen(ScaleAlpha(Color.FromArgb(48, 28, 30, 34), opacity), Math.Max(0.75f, r * 0.075f)))
                    g.DrawPath(headRim, headPath);
            }

            DrawSculptedEar3D(g, new PointF(-0.34f * r, -0.66f * r), r * 0.62f, -14f - earBounce * 6f, false, opacity);

            Draw3DSphere(g, new PointF(0.62f * r, 0.26f * r), 0.38f * r, 0.28f * r,
                Color.FromArgb(255, 255, 254), Color.FromArgb(245, 242, 236), Color.FromArgb(212, 207, 198), opacity);

            PointF eyePos = new PointF(0.42f * r, -0.06f * r);
            float eyeR = Math.Max(1.3f, 0.22f * r);
            if (blink > 0.48f)
            {
                // Happy curved blink arc crisp against the velvet-black head mask (soft champagne highlight + dark crease!)
                float arcW = eyeR * 2.15f;
                float arcH = eyeR * 1.15f;
                using (var creasePen = new Pen(ScaleAlpha(Color.FromArgb(16, 17, 20), opacity), Math.Max(1.4f, r * 0.15f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                using (var lashPen = new Pen(ScaleAlpha(Color.FromArgb(228, 220, 206), opacity), Math.Max(0.95f, r * 0.095f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawArc(creasePen, eyePos.X - arcW * 0.5f, eyePos.Y - arcH * 0.35f, arcW, arcH, 200f, 140f);
                    g.DrawArc(lashPen, eyePos.X - arcW * 0.5f, eyePos.Y - arcH * 0.42f, arcW, arcH, 205f, 130f);
                }
            }
            else
            {
                float openH = Math.Max(0.42f, 1f - blink * 0.85f);
                float erY = eyeR * openH;
                using (var irisBr = new SolidBrush(ScaleAlpha(Color.FromArgb(196, 154, 78), opacity)))
                    g.FillEllipse(irisBr, eyePos.X - eyeR * 1.05f, eyePos.Y - erY * 1.05f, eyeR * 2.1f, erY * 2.1f);
                using (var pupilBr = new SolidBrush(ScaleAlpha(Color.FromArgb(16, 17, 20), opacity)))
                    g.FillEllipse(pupilBr, eyePos.X - eyeR * 0.86f, eyePos.Y - erY * 0.86f, eyeR * 1.72f, erY * 1.72f);
                float hl1 = Math.Max(0.9f, eyeR * 0.42f);
                float hl2 = Math.Max(0.55f, eyeR * 0.20f);
                using (var glBr = new SolidBrush(ScaleAlpha(Color.FromArgb(248, 255, 255, 255), opacity)))
                {
                    g.FillEllipse(glBr, eyePos.X - eyeR * 0.42f, eyePos.Y - erY * 0.54f, hl1, hl1);
                    g.FillEllipse(glBr, eyePos.X + eyeR * 0.16f, eyePos.Y + erY * 0.14f, hl2, hl2);
                }
            }

            float noseR = Math.Max(1.0f, 0.13f * r);
            Draw3DSphere(g, new PointF(0.92f * r, 0.16f * r), noseR * 1.05f, noseR * 0.82f,
                Color.FromArgb(245, 178, 178), Color.FromArgb(224, 138, 142), Color.FromArgb(172, 98, 104), opacity);

            if (r >= 5.5f)
            {
                using (var wPen = new Pen(ScaleAlpha(Color.FromArgb(90, 96, 94, 90), opacity), Math.Max(0.65f, r * 0.055f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(wPen, 0.84f * r, 0.26f * r, 1.24f * r, 0.20f * r);
                    g.DrawLine(wPen, 0.82f * r, 0.34f * r, 1.20f * r, 0.38f * r);
                }
            }
        }

        private static void DrawSculptedEar3D(Graphics g, PointF basePos, float size, float angleDeg, bool isFar, float opacity)
        {
            GraphicsState es = g.Save();
            g.TranslateTransform(basePos.X, basePos.Y);
            g.RotateTransform(angleDeg);
            using (var earPath = new GraphicsPath())
            {
                earPath.AddBezier(
                    -size * 0.48f, size * 0.22f,
                    -size * 0.42f, -size * 0.58f,
                    -size * 0.08f, -size * 0.96f,
                    0f, -size * 0.96f);
                earPath.AddBezier(
                    0f, -size * 0.96f,
                    size * 0.14f, -size * 0.94f,
                    size * 0.48f, -size * 0.46f,
                    size * 0.46f, size * 0.24f);
                earPath.CloseFigure();

                Color hi = isFar ? Color.FromArgb(46, 48, 52) : Color.FromArgb(78, 80, 86);
                Color lo = isFar ? Color.FromArgb(16, 17, 20) : Color.FromArgb(22, 23, 27);
                using (var eg = new LinearGradientBrush(
                    new PointF(-size * 0.5f, -size),
                    new PointF(size * 0.5f, size * 0.3f),
                    ScaleAlpha(hi, opacity),
                    ScaleAlpha(lo, opacity)))
                {
                    g.FillPath(eg, earPath);
                }

                if (!isFar)
                {
                    using (var innerEar = new GraphicsPath())
                    {
                        innerEar.AddBezier(
                            -size * 0.10f, size * 0.12f,
                            -size * 0.08f, -size * 0.48f,
                            size * 0.06f, -size * 0.72f,
                            size * 0.14f, -size * 0.66f);
                        innerEar.AddBezier(
                            size * 0.14f, -size * 0.66f,
                            size * 0.34f, -size * 0.38f,
                            size * 0.34f, size * 0.10f,
                            -size * 0.10f, size * 0.12f);
                        innerEar.CloseFigure();
                        using (var pinkGrad = new LinearGradientBrush(
                            new PointF(0f, -size * 0.72f),
                            new PointF(size * 0.25f, size * 0.15f),
                            ScaleAlpha(Color.FromArgb(236, 176, 174), opacity),
                            ScaleAlpha(Color.FromArgb(166, 108, 114), opacity)))
                        {
                            g.FillPath(pinkGrad, innerEar);
                        }
                    }
                }
            }
            g.Restore(es);
        }

        private static void Draw3DSphere(Graphics g, PointF center, float rx, float ry, Color keyHighlight, Color midTone, Color shadowEdge, float opacity)
        {
            if (rx < 0.6f || ry < 0.6f) return;
            using (var gp = new GraphicsPath())
            {
                gp.AddEllipse(center.X - rx, center.Y - ry, rx * 2f, ry * 2f);
                using (var pgb = new PathGradientBrush(gp))
                {
                    pgb.CenterPoint = new PointF(center.X - rx * 0.28f, center.Y - ry * 0.32f);
                    pgb.CenterColor = ScaleAlpha(keyHighlight, opacity);
                    pgb.SurroundColors = new[] { ScaleAlpha(shadowEdge, opacity) };
                    ColorBlend cb = new ColorBlend(3);
                    cb.Colors = new[]
                    {
                        ScaleAlpha(shadowEdge, opacity),
                        ScaleAlpha(midTone, opacity),
                        ScaleAlpha(keyHighlight, opacity)
                    };
                    cb.Positions = new[] { 0f, 0.46f, 1f };
                    pgb.InterpolationColors = cb;
                    g.FillPath(pgb, gp);
                }
            }
        }

        private static Color ScaleAlpha(Color c, float opacity)
        {
            int a = (int)Math.Round(c.A * Clamp01(opacity));
            return Color.FromArgb(Math.Max(0, Math.Min(255, a)), c.R, c.G, c.B);
        }
    }
}
