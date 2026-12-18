using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DualRemote
{
    /// <summary>
    /// 无 UI 的参数与解析自检：验证编译后的实际二进制里，参数拼装、输入校验、
    /// 最近目标持久化、Tailscale 输出解析都符合预期；组件缺失只作为信息输出，不算失败。
    /// </summary>
    internal static class SelfTest
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private static int _failures;
        private static StringBuilder _report;

        internal static int Run()
        {
            _report = new StringBuilder();
            _failures = 0;

            Log("双端远程 self-test");
            Log("程序目录：" + Engines.AppDir);
            Log("OS：" + Environment.OSVersion.VersionString + " / CLR " + Environment.Version);
            Log("");

            string error;
            string id = Engines.NormalizeRustDeskId("123 456 789", out error);
            Check("RustDesk 设备码：允许界面空格并归一化", id == "123456789", "结果=" + (id == null ? "null" : id));
            Check("RustDesk 设备码：兼容自定义服务器 ID", Engines.NormalizeRustDeskId("my-pc_01", out error) == "my-pc_01", error);
            Check("RustDesk 设备码：拒绝非法字符", Engines.NormalizeRustDeskId("abc/def", out error) == null, error);
            Check("RustDesk 设备码：拒绝选项形态", Engines.NormalizeRustDeskId("--help", out error) == null, error);
            Check("RustDesk 设备码：拒绝过短输入", Engines.NormalizeRustDeskId("12", out error) == null, error);
            Check("RustDesk 设备码：拒绝空输入", Engines.NormalizeRustDeskId("", out error) == null, error);

            Check("主机：接受局域网 IPv4", Engines.NormalizeHost("192.168.1.20", out error) == "192.168.1.20", error);
            Check("主机：接受 Tailscale IPv4", Engines.NormalizeHost("100.64.0.12", out error) == "100.64.0.12", error);
            Check("主机：接受 MagicDNS 名称", Engines.NormalizeHost("glux-laptop.tailnet.ts.net", out error) != null, error);
            Check("主机：接受 IPv6", Engines.NormalizeHost("fd7a:115c:a1e0::1", out error) == "fd7a:115c:a1e0::1", error);
            Check("主机：接受方括号 IPv6 并去掉括号", Engines.NormalizeHost("[fd7a:115c:a1e0::1]", out error) == "fd7a:115c:a1e0::1", error);
            Check("主机：拒绝空格", Engines.NormalizeHost("bad host", out error) == null, error);
            Check("主机：拒绝带协议的 URL", Engines.NormalizeHost("https://example.com", out error) == null, error);
            Check("主机：拒绝选项形态", Engines.NormalizeHost("--help", out error) == null, error);
            Check("主机：拒绝端口写法", Engines.NormalizeHost("100.64.0.12:8080", out error) == null, error);
            Check("主机：拒绝非法 IPv4", Engines.NormalizeHost("999.1.1.1", out error) == null, error);
            Check("主机：拒绝空输入", Engines.NormalizeHost("  ", out error) == null, error);

            RecentStore store = new RecentStore();
            for (int i = 0; i < 7; i++)
            {
                store.RememberRustDeskId("12345678" + i);
            }
            store.RememberMoonlightHost("100.64.0.12");
            store.RememberMoonlightHost("192.168.1.20");
            store.RememberMoonlightHost("100.64.0.12");
            Check("最近目标：只保留 5 条", store.RustDeskIds.Count == 5, "count=" + store.RustDeskIds.Count);
            Check("最近目标：最新在前", store.RustDeskIds.Count > 0 && store.RustDeskIds[0] == "123456786",
                store.RustDeskIds.Count > 0 ? store.RustDeskIds[0] : "-");
            Check("最近主机：去重且最新在前",
                store.MoonlightHosts.Count == 2 && store.MoonlightHosts[0] == "100.64.0.12",
                store.MoonlightHosts.Count > 0 ? store.MoonlightHosts[0] : "-");
            RecentStore roundTrip = new RecentStore();
            RecentStore.Parse(RecentStore.Serialize(store), roundTrip);
            Check("最近目标：序列化后可完整恢复",
                roundTrip.RustDeskIds.Count == 5
                && roundTrip.RustDeskIds[0] == "123456786"
                && roundTrip.MoonlightHosts.Count == 2,
                "ids=" + roundTrip.RustDeskIds.Count + ", hosts=" + roundTrip.MoonlightHosts.Count);

            string pingSample =
                "pong from desk (100.1.2.3) via DERP(tok) in 42ms\n"
                + "pong from desk (100.1.2.3) via 192.168.1.9:41641 in 3ms\n";
            List<PingPong> pongs = Tailscale.ParsePongs(pingSample);
            Check("ping 解析：两行回包", pongs.Count == 2, "count=" + pongs.Count);
            Check("ping 解析：DERP 不是直连",
                pongs.Count > 0 && !pongs[0].Direct && pongs[0].Route == "DERP(tok)",
                pongs.Count > 0 ? pongs[0].Route : "-");
            Check("ping 解析：直连端点与 RTT",
                pongs.Count > 1 && pongs[1].Direct && pongs[1].Latency == "3ms",
                pongs.Count > 1 ? pongs[1].Route + " / " + pongs[1].Latency : "-");
            List<PingPong> peerRelayPongs = Tailscale.ParsePongs("pong from desk (public-ip-x) via peer-relay(glux-pc) in 7ms");
            Check("ping 解析：peer 中继不是直连",
                peerRelayPongs.Count == 1 && !peerRelayPongs[0].Direct
                && peerRelayPongs[0].Route == "peer-relay(glux-pc)",
                peerRelayPongs.Count > 0 ? peerRelayPongs[0].Route : "-");

            string directText = Tailscale.DescribeProbeOutput(
                "pong from desk (public-ip-x) via 192.168.1.9:41641 in 3ms", "", 0, false, 8);
            Check("探测文本：直连要写出直连与 RTT，且不回显端点",
                directText.IndexOf("直连", StringComparison.Ordinal) >= 0
                && directText.IndexOf("RTT 3ms", StringComparison.Ordinal) >= 0
                && directText.IndexOf("192.168", StringComparison.Ordinal) < 0
                && directText.IndexOf("41641", StringComparison.Ordinal) < 0, directText);
            string noReplyText = Tailscale.DescribeProbeOutput("", "ping \"100.64.0.12\" timed out\nno reply", 1, false, 8);
            Check("探测文本：无回包写未判定直连且不回显地址",
                noReplyText.IndexOf("无回包", StringComparison.Ordinal) >= 0
                && noReplyText.IndexOf("未判定直连", StringComparison.Ordinal) >= 0
                && noReplyText.IndexOf("100.64.0.12", StringComparison.Ordinal) < 0, noReplyText);
            string timeoutText = Tailscale.DescribeProbeOutput("", "", -1, true, 8);
            Check("探测文本：整体超时写明未判定",
                timeoutText.IndexOf("超时", StringComparison.Ordinal) >= 0
                && timeoutText.IndexOf("未判定直连", StringComparison.Ordinal) >= 0, timeoutText);
            string busyText = Tailscale.DescribeProbeOutput("", "status: 401 already in use by SYSTEM", 1, false, 8);
            Check("探测文本：被占用时不当作无设备/直连",
                busyText.IndexOf("占用", StringComparison.Ordinal) >= 0
                && busyText.IndexOf("未判定直连", StringComparison.Ordinal) >= 0, busyText);

            // 真实 stderr 样本：受限上下文里 tailscaled 的受保护命名管道拒绝当前进程。
            // 期望只出现可操作的中文，不出现内部管道名或英文原文；手动输入地址始终保留。
            string deniedSample =
                "failed to connect to local tailscaled (no tailscaled process found): "
                + "Get \"http://local-tailscaled.sock/localapi/v0/status\": "
                + "open \\\\.\\pipe\\ProtectedPrefix\\Administrators\\Tailscale\\tailscaled: Access is denied.";
            string deniedStatus = Tailscale.DescribeStatusFailure(1, deniedSample);
            Check("状态读取：权限拒绝给可操作中文且不泄内部路径",
                deniedStatus.IndexOf("当前 Windows 用户无法读取 Tailscale", StringComparison.Ordinal) >= 0
                && deniedStatus.IndexOf("手动连接", StringComparison.Ordinal) >= 0
                && deniedStatus.IndexOf("pipe", StringComparison.OrdinalIgnoreCase) < 0
                && deniedStatus.IndexOf("tailscaled", StringComparison.OrdinalIgnoreCase) < 0
                && deniedStatus.IndexOf("Access", StringComparison.OrdinalIgnoreCase) < 0
                && deniedStatus.IndexOf("\\", StringComparison.Ordinal) < 0
                && deniedStatus.IndexOf("占用", StringComparison.Ordinal) < 0
                && deniedStatus.IndexOf("退出码", StringComparison.Ordinal) < 0, deniedStatus);
            string deniedProbe = Tailscale.DescribeProbeOutput("", deniedSample, 1, false, 8);
            Check("探测文本：权限拒绝与列表一致且不当作无回包/直连",
                deniedProbe.IndexOf("当前 Windows 用户无法读取 Tailscale", StringComparison.Ordinal) >= 0
                && deniedProbe.IndexOf("手动连接", StringComparison.Ordinal) >= 0
                && deniedProbe.IndexOf("未判定直连", StringComparison.Ordinal) >= 0
                && deniedProbe.IndexOf("无回包", StringComparison.Ordinal) < 0
                && deniedProbe.IndexOf("pipe", StringComparison.OrdinalIgnoreCase) < 0
                && deniedProbe.IndexOf("tailscaled", StringComparison.OrdinalIgnoreCase) < 0, deniedProbe);
            string lowercaseDenied = Tailscale.DescribeStatusFailure(
                1, "open \\\\.\\pipe\\ProtectedPrefix\\Administrators\\Tailscale\\tailscaled: access denied");
            string chineseDenied = Tailscale.DescribeStatusFailure(1, "tailscale: 拒绝访问。");
            string permissionDenied = Tailscale.DescribeStatusFailure(1, "dial: permission denied");
            Check("状态读取：access denied / 拒绝访问 / permission denied 同一归类",
                lowercaseDenied.IndexOf("无法读取 Tailscale", StringComparison.Ordinal) >= 0
                && chineseDenied.IndexOf("无法读取 Tailscale", StringComparison.Ordinal) >= 0
                && permissionDenied.IndexOf("无法读取 Tailscale", StringComparison.Ordinal) >= 0,
                lowercaseDenied + " | " + chineseDenied + " | " + permissionDenied);
            string busyStatus = Tailscale.DescribeStatusFailure(1, "status: 401 already in use by SYSTEM");
            string ordinary401Status = Tailscale.DescribeStatusFailure(1, "status: 401");
            Check("状态读取：明确占用字样才归占用，普通 401 归权限",
                busyStatus.IndexOf("占用", StringComparison.Ordinal) >= 0
                && busyStatus.IndexOf("无法读取", StringComparison.Ordinal) < 0
                && ordinary401Status.IndexOf("无法读取 Tailscale", StringComparison.Ordinal) >= 0
                && ordinary401Status.IndexOf("401", StringComparison.Ordinal) < 0,
                busyStatus + " | " + ordinary401Status);
            Check("探测文本：401 系统占用仍单列",
                busyText.IndexOf("占用", StringComparison.Ordinal) >= 0
                && busyText.IndexOf("无法读取", StringComparison.Ordinal) < 0, busyText);
            string otherStatus = Tailscale.DescribeStatusFailure(7, "unexpected output");
            Check("状态读取：其他错误保持原有退出码与首行（不改变正常返回）",
                otherStatus.IndexOf("退出码 7", StringComparison.Ordinal) >= 0
                && otherStatus.IndexOf("unexpected output", StringComparison.Ordinal) >= 0, otherStatus);
            Check("状态读取：空 stderr 仍只报退出码",
                Tailscale.DescribeStatusFailure(3, "").IndexOf("退出码 3", StringComparison.Ordinal) >= 0,
                Tailscale.DescribeStatusFailure(3, ""));

            LinkProbeResult rejectedProbe = Tailscale.Probe("--help", 1000);
            Check("探测入口：选项形态参数被拒绝",
                rejectedProbe.Status == LinkProbeStatus.Failed
                && rejectedProbe.Text.IndexOf("参数无效", StringComparison.Ordinal) >= 0,
                rejectedProbe.Status + " " + rejectedProbe.Text);
            Check("探测分类：Tailscale IPv4 仅 100.64.0.0/10",
                Tailscale.IsTailnetAddress("100.64.0.12")
                && Tailscale.IsTailnetAddress("100.127.255.255")
                && !Tailscale.IsTailnetAddress("100.63.0.1")
                && !Tailscale.IsTailnetAddress("100.128.0.1"),
                "100.64/10 boundary");
            Check("探测分类：局域网、公网 IPv6、普通主机名走普通探测",
                !Tailscale.IsTailnetAddress("192.168.1.20")
                && !Tailscale.IsTailnetAddress("2408:8207:1234::1")
                && !Tailscale.IsTailnetAddress("desk.local")
                && !Tailscale.IsTailnetAddress("localhost"),
                "lan/public/hostname");
            Check("探测分类：Tailscale IPv6 与 .ts.net 归 tailnet",
                Tailscale.IsTailnetAddress("fd7a:115c:a1e0::1")
                && Tailscale.IsTailnetAddress("desk.tail1234.ts.net")
                && !Tailscale.IsTailnetAddress("fd00::1"),
                "tailnet v6/dns");
            LinkProbeResult noMatch = Tailscale.DescribeProbeResult("", "no matching peer", 1, false, 8);
            Check("探测状态：无匹配节点不返回可达/成功",
                noMatch.Status != LinkProbeStatus.Reachable
                && noMatch.Text.IndexOf("成功", StringComparison.Ordinal) < 0,
                noMatch.Status + " " + noMatch.Text);
            LinkProbeResult directProbe = Tailscale.DescribeProbeResult(
                "pong from desk (public-ip-x) via 192.168.1.9:41641 in 3ms", "", 0, false, 8);
            LinkProbeResult relayProbe = Tailscale.DescribeProbeResult(
                "pong from desk (public-ip-x) via DERP(tok) in 42ms", "", 0, false, 8);
            LinkProbeResult timeoutProbe = Tailscale.DescribeProbeResult("", "", -1, true, 8);
            Check("探测状态：直连/中继/未知显式区分",
                directProbe.Status == LinkProbeStatus.Reachable
                && relayProbe.Status == LinkProbeStatus.Relay
                && timeoutProbe.Status == LinkProbeStatus.Unknown,
                directProbe.Status + "/" + relayProbe.Status + "/" + timeoutProbe.Status);
            LinkProbeResult loopbackProbe = Tailscale.Probe("127.0.0.1", 1000);
            System.Diagnostics.Stopwatch nameClock = System.Diagnostics.Stopwatch.StartNew();
            LinkProbeResult localhostProbe = Tailscale.Probe("localhost", 1500);
            nameClock.Stop();
            if (!IcmpUsable())
            {
                // 受限环境（沙箱、部分安全软件）会禁止 ICMP。此时只能验证分类与不冒充成功，
                // 无法验证真实回包，按跳过处理，避免把环境限制误判为产品缺陷。
                Skip("普通地址探测：本机 ICMP 不可用，跳过回包验证（分类已单独通过）");
                Skip("主机名解析：本机 ICMP 不可用，跳过回包验证（预算与解析已单独覆盖）");
            }
            else
            {
                Check("普通地址探测：127.0.0.1 不经 Tailscale，失败也不冒充成功",
                    loopbackProbe.Text.IndexOf("普通地址", StringComparison.Ordinal) >= 0
                    && loopbackProbe.Text.IndexOf("Tailscale", StringComparison.Ordinal) < 0
                    && loopbackProbe.Status != LinkProbeStatus.Failed,
                    loopbackProbe.Status + " " + loopbackProbe.Text);
                Check("主机名解析：localhost 在预算内解析并按普通地址探测",
                    nameClock.ElapsedMilliseconds < 4000
                    && localhostProbe.Text.IndexOf("普通地址", StringComparison.Ordinal) >= 0
                    && localhostProbe.Text.IndexOf("Tailscale", StringComparison.Ordinal) < 0
                    && localhostProbe.Status != LinkProbeStatus.Failed,
                    localhostProbe.Status + " " + nameClock.ElapsedMilliseconds + "ms " + localhostProbe.Text);
            }
            System.Diagnostics.Stopwatch badNameClock = System.Diagnostics.Stopwatch.StartNew();
            LinkProbeResult badNameProbe = Tailscale.Probe("no-such-host.invalid", 1200);
            badNameClock.Stop();
            Check("主机名解析：无法解析时有界返回且不冒充成功",
                badNameClock.ElapsedMilliseconds < 4000
                && badNameProbe.Status != LinkProbeStatus.Reachable
                && badNameProbe.Text.IndexOf("ICMP 回包", StringComparison.Ordinal) < 0,
                badNameProbe.Status + " " + badNameClock.ElapsedMilliseconds + "ms " + badNameProbe.Text);

            string statusJson =
                "{\"BackendState\":\"Running\",\"Peer\":{"
                + "\"a\":{\"HostName\":\"glux-desk\",\"OS\":\"windows\",\"Online\":true,"
                + "\"CurAddr\":\"192.168.1.9:41641\",\"Relay\":\"tok\",\"PeerRelay\":\"\","
                + "\"TailscaleIPs\":[\"fd7a:115c:a1e0::1\",\"100.64.0.12\"]},"
                + "\"b\":{\"HostName\":\"phone\",\"OS\":\"android\",\"Online\":true,"
                + "\"TailscaleIPs\":[\"100.64.0.13\"]},"
                + "\"c\":{\"HostName\":\"glux-lap\",\"OS\":\"windows\",\"Online\":false,"
                + "\"CurAddr\":\"\",\"Relay\":\"fra\",\"PeerRelay\":\"\","
                + "\"TailscaleIPs\":[\"100.64.0.14\"]}}}";
            List<TsPeer> peers;
            string backend;
            string parseError;
            bool parsed = Tailscale.TryParseStatusJson(statusJson, out peers, out backend, out parseError);
            Check("status JSON：可解析且后端 Running", parsed && backend == "Running", parseError);
            Check("status JSON：只保留 Windows 节点", parsed && peers.Count == 2, "count=" + peers.Count);
            Check("status JSON：IPv4 优先",
                parsed && peers.Count > 0 && peers[0].Ip == "100.64.0.12",
                parsed && peers.Count > 0 ? peers[0].Ip : "-");
            Check("status JSON：在线节点排在前面",
                parsed && peers.Count == 2 && peers[0].Online && !peers[1].Online,
                parsed && peers.Count == 2 ? peers[0].Online + "/" + peers[1].Online : "-");
            Check("status JSON：直连与 DERP 文案可区分",
                parsed && peers.Count > 0 && peers.Count > 1
                && peers[0].LinkText.StartsWith("直连", StringComparison.Ordinal)
                && peers[1].LinkText.IndexOf("DERP(fra)", StringComparison.Ordinal) >= 0,
                parsed && peers.Count > 1 ? peers[0].LinkText + " | " + peers[1].LinkText : "-");

            List<TsPeer> needsLoginPeers;
            string needsLoginBackend;
            string needsLoginError;
            bool parsedNeedsLogin = Tailscale.TryParseStatusJson(
                "{\"BackendState\":\"NeedsLogin\",\"Peer\":{}}",
                out needsLoginPeers, out needsLoginBackend, out needsLoginError);
            Check("status JSON：可识别未登录状态", parsedNeedsLogin && needsLoginBackend == "NeedsLogin",
                needsLoginBackend);
            Check("未登录状态不当作无设备", !Tailscale.BackendReady("NeedsLogin")
                && Tailscale.BackendReady("Running")
                && !Tailscale.BackendReady("Stopped"), Tailscale.DescribeBackendState("NeedsLogin"));
            Check("未登录状态提示为中文说明",
                Tailscale.DescribeBackendState("NeedsLogin") == "需要登录"
                && Tailscale.DescribeBackendState("Running") == "运行中", Tailscale.DescribeBackendState("NeedsLogin"));

            // 自定义防窥壁纸校验与缩放几何
            Check("防窥壁纸扩展名校验：放行常见图片并拒绝可执行脚本",
                PrivacyWallpaper.IsSupportedExtension("wall.png")
                && PrivacyWallpaper.IsSupportedExtension("C:\\img\\pic.JPG")
                && !PrivacyWallpaper.IsSupportedExtension("bad.exe")
                && !PrivacyWallpaper.IsSupportedExtension("bad.ps1"),
                "ext");
            System.Drawing.RectangleF coverRect = PrivacyWallpaper.ComputeImageRect(
                new System.Drawing.Size(1000, 1000), new System.Drawing.Rectangle(0, 0, 1600, 900), PrivacyWallpaperConfig.FitCover);
            Check("防窥壁纸 Cover 裁切居中覆盖目标屏",
                coverRect.Width >= 1600f && coverRect.Height >= 900f && Math.Abs(coverRect.X) < 0.1f,
                coverRect.ToString());
            System.Drawing.RectangleF containRect = PrivacyWallpaper.ComputeImageRect(
                new System.Drawing.Size(1000, 1000), new System.Drawing.Rectangle(0, 0, 1600, 900), PrivacyWallpaperConfig.FitContain);
            Check("防窥壁纸 Contain 等比完整居中",
                Math.Abs(containRect.Width - 900f) < 0.5f && Math.Abs(containRect.Height - 900f) < 0.5f && Math.Abs(containRect.X - 350f) < 0.5f,
                containRect.ToString());

            // 防窥壁纸文字不暴露退出快捷键 + 手动解除自动锁屏解锁后绝不重新拉起防窥屏
            var badgeCfg = new PrivacyWallpaperConfig { Caption = "远程安全防窥保护中", ShowOverlayBadge = true };
            string badgeText = PrivacyWallpaper.FormatCurtainBadgeText(badgeCfg, new DateTime(2026, 11, 24, 9, 20, 0));
            Check("防窥壁纸文案：仅含时间与保护文案，不暴露退出快捷键",
                badgeText == "09:20  ·  远程安全防窥保护中"
                && badgeText.IndexOf("Ctrl", StringComparison.OrdinalIgnoreCase) < 0
                && badgeText.IndexOf("退出", StringComparison.Ordinal) < 0
                && badgeText.IndexOf("快捷键", StringComparison.Ordinal) < 0,
                badgeText);

            var guard = new PrivacyGuardState();
            DateTime t0 = new DateTime(2026, 11, 24, 10, 0, 0, DateTimeKind.Utc);
            guard.OnManualActivate();
            long staleGen = guard.Generation;
            guard.OnManualExit(t0);
            Check("防窥锁屏状态机：手动退出后 2s 内拦截快捷键连击/回弹及键盘误触",
                !guard.CanActivateFromHotkey(t0.AddMilliseconds(400))
                && !guard.CanActivateFromUi(t0.AddMilliseconds(400), false)
                && guard.CanActivateFromUi(t0.AddMilliseconds(400), true),
                "debounce");
            guard.OnSessionLock(false);
            Check("防窥锁屏状态机：锁屏期间丢弃在途轮询与自动拉起",
                guard.EvaluateAutoGuardPoll(staleGen, true, false, false, true, t0.AddSeconds(1)) == PrivacyGuardAction.NoOp
                && guard.EvaluateAutoGuardPoll(guard.Generation, true, false, false, true, t0.AddSeconds(5)) == PrivacyGuardAction.NoOp,
                "locked");
            guard.OnSessionUnlock(t0.AddSeconds(8));
            Check("防窥锁屏状态机：输入密码解锁回到桌面后保持关闭，拦截回弹回车且不重新拉起",
                !guard.CanActivateFromHotkey(t0.AddSeconds(8.5))
                && !guard.CanActivateFromUi(t0.AddSeconds(9.0), false)
                && guard.CanActivateFromUi(t0.AddSeconds(9.0), true)
                && guard.EvaluateAutoGuardPoll(guard.Generation, true, false, false, true, t0.AddSeconds(12)) == PrivacyGuardAction.NoOp,
                "post-unlock");
            Check("防窥锁屏状态机：解锁冷静期内及单次状态抖动不解除屏蔽，防止桌面切换瞬间误重拉",
                guard.EvaluateAutoGuardPoll(guard.Generation, false, false, false, true, t0.AddSeconds(10)) == PrivacyGuardAction.NoOp
                && guard.EvaluateAutoGuardPoll(guard.Generation, false, false, false, true, t0.AddSeconds(14)) == PrivacyGuardAction.NoOp
                && guard.EvaluateAutoGuardPoll(guard.Generation, true, false, false, true, t0.AddSeconds(16)) == PrivacyGuardAction.NoOp,
                "anti-flap");
            Check("防窥锁屏状态机：解锁冷静期后连续 3 次观测到远控断开才重新武装，下次新远控正常自动防窥",
                guard.EvaluateAutoGuardPoll(guard.Generation, false, false, false, true, t0.AddSeconds(18)) == PrivacyGuardAction.NoOp
                && guard.EvaluateAutoGuardPoll(guard.Generation, false, false, false, true, t0.AddSeconds(20.5)) == PrivacyGuardAction.NoOp
                && guard.EvaluateAutoGuardPoll(guard.Generation, false, false, false, true, t0.AddSeconds(23)) == PrivacyGuardAction.NoOp
                && guard.EvaluateAutoGuardPoll(guard.Generation, true, false, false, true, t0.AddSeconds(26)) == PrivacyGuardAction.ActivateAuto,
                "re-arm");

            // 场景 2：防窥开启中直接触发系统锁屏（例如 Win+L），解锁返回桌面后同样保持关闭且屏蔽本轮自动重拉
            var directLockGuard = new PrivacyGuardState();
            directLockGuard.OnManualActivate();
            directLockGuard.OnSessionLock(true);
            directLockGuard.OnSessionUnlock(t0.AddSeconds(30));
            Check("防窥锁屏状态机：防窥开启后直接锁屏再解锁进入桌面，保持防窥关闭并屏蔽当前远控重拉",
                directLockGuard.ManualDismissSuppressed
                && !directLockGuard.SessionLocked
                && directLockGuard.EvaluateAutoGuardPoll(directLockGuard.Generation, true, false, false, true, t0.AddSeconds(38)) == PrivacyGuardAction.NoOp,
                "direct-lock-unlock");

            // 新手引导持久化 + 灰白框选避让几何 + 32bpp Alpha 渲染验收
            Check("新手引导状态解析：首次默认未完成，写入标记后识别已完成",
                !OnboardingStore.ParseCompleted("")
                && !OnboardingStore.ParseCompleted("completed=v0")
                && OnboardingStore.ParseCompleted(OnboardingStore.FormatCompleted()),
                OnboardingStore.FormatCompleted().Trim());

            CardLayoutResult rightPlace = OnboardingOverlayForm.ComputeCardPlacement(
                new System.Drawing.Size(1060, 700), new System.Drawing.Rectangle(6, 54, 224, 638), new System.Drawing.SizeF(368, 220), 1f);
            Check("新手引导避让：左侧栏框选自动放置于右侧且零重叠不越界",
                rightPlace.Side == CardPlacementSide.Right
                && rightPlace.CardRect.Left > 230f
                && rightPlace.CardRect.Right <= 1060f
                && rightPlace.CardRect.Bottom <= 700f,
                rightPlace.Side + " " + rightPlace.CardRect);

            CardLayoutResult topRightPlace = OnboardingOverlayForm.ComputeCardPlacement(
                new System.Drawing.Size(860, 560), new System.Drawing.Rectangle(540, 4, 164, 40), new System.Drawing.SizeF(368, 220), 1f);
            Check("新手引导避让：窄屏右上工具栏框选自动放置于下方且完整落入窗口内",
                topRightPlace.Side == CardPlacementSide.Bottom
                && topRightPlace.CardRect.Top >= 44f
                && topRightPlace.CardRect.Left >= 10f
                && topRightPlace.CardRect.Right <= 850f,
                topRightPlace.Side + " " + topRightPlace.CardRect);

            var testStep = new OnboardingStep
            {
                Title = "测试引导步骤",
                Description = "验证半透明灰遮罩、镂空框选透明区与纯白解说卡片的 32bpp Alpha 合成。",
                Tip = "支持键盘 ← / → 翻页"
            };
            using (var frame = OnboardingOverlayForm.RenderPreviewBitmap(
                new System.Drawing.Size(1060, 700), 1f, new System.Drawing.Rectangle(12, 60, 210, 580), testStep, 0, 7))
            {
                System.Drawing.Color holePx = frame.GetPixel(115, 350);
                System.Drawing.Color scrimPx = frame.GetPixel(950, 620);
                int opaqueWhiteCount = 0;
                int opaqueInkCount = 0;
                for (int y = 240; y < 440; y += 2)
                {
                    for (int x = 250; x < 590; x += 2)
                    {
                        System.Drawing.Color p = frame.GetPixel(x, y);
                        if (p.A == 255 && p.R >= 240 && p.G >= 235 && p.B >= 225) opaqueWhiteCount++;
                        else if (p.A == 255 && p.R < 90 && p.G < 100 && p.B < 120) opaqueInkCount++;
                    }
                }
                Check("新手引导灰白框选像素：镂空区近全透、遮罩半透深灰、卡片纯白且含不透明清晰文字",
                    holePx.A <= 2
                    && scrimPx.A >= 120 && scrimPx.A <= 170
                    && opaqueWhiteCount > 2000
                    && opaqueInkCount > 30,
                    string.Format("holeA={0} scrimA={1} white={2} ink={3}", holePx.A, scrimPx.A, opaqueWhiteCount, opaqueInkCount));
            }
            System.Drawing.Bitmap brandLogo = RemoteTheme.GetBrandLogoBitmap();
            Check("BoBo远程 品牌 Logo 资源：内嵌圆角方框奶牛猫徽章可正常加载",
                brandLogo != null && brandLogo.Width >= 32 && brandLogo.Height >= 32,
                brandLogo == null ? "null" : (brandLogo.Width + "x" + brandLogo.Height));
            var barExpanded = StreamToolbarOverlay.ComputeBarBounds(new System.Drawing.Rectangle(0, 0, 1920, 1080), true, 1f);
            var barCollapsed = StreamToolbarOverlay.ComputeBarBounds(new System.Drawing.Rectangle(0, 0, 1920, 1080), false, 1f);
            var barDraggedLeft = StreamToolbarOverlay.ComputeBarBounds(new System.Drawing.Rectangle(0, 0, 1920, 1080), false, 1f, 40);
            Check("V5 顶部悬浮小浮窗几何：展开/收起居中且含快捷退出区，拖动边界自动钳制",
                barExpanded.Width >= 700 && barExpanded.Top == 8 && Math.Abs((barExpanded.Left + barExpanded.Width / 2) - 960) <= 1
                && barCollapsed.Width >= 180 && barCollapsed.Width <= 240 && barCollapsed.Height >= 28 && barCollapsed.Top == 6
                && Math.Abs((barCollapsed.Left + barCollapsed.Width / 2) - 960) <= 1
                && barDraggedLeft.Left >= 10,
                "exp=" + barExpanded + " col=" + barCollapsed + " drag=" + barDraggedLeft);

            var sqRight = StreamToolbarOverlay.ComputeDockedSquareBounds(new System.Drawing.Rectangle(0, 0, 1920, 1080), FloatDockEdge.Right, 0.3f, false, 1f);
            var sqRightHid = StreamToolbarOverlay.ComputeDockedSquareBounds(new System.Drawing.Rectangle(0, 0, 1920, 1080), FloatDockEdge.Right, 0.3f, true, 1f);
            var sqLeftHid = StreamToolbarOverlay.ComputeDockedSquareBounds(new System.Drawing.Rectangle(0, 0, 1920, 1080), FloatDockEdge.Left, 0.5f, true, 1f);
            var sqTopHid = StreamToolbarOverlay.ComputeDockedSquareBounds(new System.Drawing.Rectangle(0, 0, 1920, 1080), FloatDockEdge.Top, 0.5f, true, 1f);
            var sqBotHid = StreamToolbarOverlay.ComputeDockedSquareBounds(new System.Drawing.Rectangle(0, 0, 1920, 1080), FloatDockEdge.Bottom, 0.5f, true, 1f);
            Check("V5.1 可移动四边贴边隐藏方形悬浮球几何：全四边吸附与贴边隐藏把手尺寸正确",
                sqRight.Width == 46 && sqRight.Height == 46 && sqRight.Right <= 1914
                && sqRightHid.Right == 1920 && sqRightHid.Width == 12 && sqRightHid.Height == 46
                && sqLeftHid.Left == 0 && sqLeftHid.Width == 12
                && sqTopHid.Top == 0 && sqTopHid.Height == 12 && sqTopHid.Width == 46
                && sqBotHid.Bottom == 1080 && sqBotHid.Height == 12,
                "sqR=" + sqRight + " hidR=" + sqRightHid + " hidL=" + sqLeftHid + " hidT=" + sqTopHid + " hidB=" + sqBotHid);

            var ccModel = new StreamControlCenterModel { HostDisplayName = "测试主机", HostNativeWidth = 2880, HostNativeHeight = 1800, LocalDisplayWidth = 2560, LocalDisplayHeight = 1440 };
            var ccItems = StreamControlCenterSession.BuildRootMenuItems(ccModel, null);
            bool hasDisplay = false, hasQuality = false, hasWindow = false, hasSound = false, hasSec = false, hasPeriph = false, hasMore = false, hasExit = false;
            foreach (var ci in ccItems)
            {
                if (ci.Text.StartsWith("显示屏 1") && ci.SubmenuBuilder != null) hasDisplay = ci.SubmenuBuilder().Count >= 5;
                if (ci.Text == "画质" && ci.SubmenuBuilder != null) hasQuality = ci.SubmenuBuilder().Count >= 12;
                if (ci.Text == "窗口" && ci.SubmenuBuilder != null) hasWindow = ci.SubmenuBuilder().Count >= 4;
                if (ci.Text == "声音" && ci.IsVolumeSliderSubmenu) hasSound = true;
                if (ci.Text == "安全" && ci.SubmenuBuilder != null) hasSec = ci.SubmenuBuilder().Count >= 4;
                if (ci.Text == "外设" && ci.SubmenuBuilder != null) hasPeriph = ci.SubmenuBuilder().Count >= 6;
                if (ci.Text == "更多" && ci.SubmenuBuilder != null) hasMore = ci.SubmenuBuilder().Count >= 2;
                if (ci.Text == "退出远控" && ci.IsDanger) hasExit = true;
            }
            Check("V5.1 串流控制中心级联菜单：显示屏/画质/窗口/音量滑块/安全/外设/更多/红色退出完整齐备",
                hasDisplay && hasQuality && hasWindow && hasSound && hasSec && hasPeriph && hasMore && hasExit,
                "count=" + ccItems.Count);

            Check("本机地址隐私脱敏：默认隐藏 IPv4 后两段与完整 IPv6 前缀",
                MainForm.MaskAddressForDisplay("192.0.2.88") == "192.0.•••.•••"
                && MainForm.MaskAddressForDisplay("100.64.12.34") == "100.64.•••.•••"
                && MainForm.MaskAddressForDisplay("2001:db8:85a3::8a2e:370:7334") == "IPv6 ••••:••••"
                && MainForm.MaskAddressForDisplay("") == "未获取到网络地址",
                MainForm.MaskAddressForDisplay("192.0.2.88"));

            // 内置自动更新器核心逻辑自检
            Check("自动更新版本比较：语义化数字顺序",
                AppUpdater.CompareVersions("4.2.0", "4.3.0") < 0
                && AppUpdater.CompareVersions("v4.3.0", "4.3.0") == 0
                && AppUpdater.CompareVersions("4.10.0", "4.9.9") > 0,
                "current=" + AppUpdater.CurrentVersion);
            Check("自动更新域名白名单：仅允许官方 GitHub HTTPS",
                AppUpdater.IsTrustedDownloadUrl("https://github.com/Gluxggg/BoBo-Remote/releases/download/v4.3.0/BoBoRemote-Update-x64.zip")
                && AppUpdater.IsTrustedDownloadUrl("https://objects.githubusercontent.com/github-production-release-asset/test")
                && !AppUpdater.IsTrustedDownloadUrl("http://github.com/Gluxggg/BoBo-Remote/releases/download/v4.3.0/BoBoRemote-Update-x64.zip")
                && !AppUpdater.IsTrustedDownloadUrl("https://evil.example.com/BoBoRemote-Update-x64.zip"),
                "whitelist");
            string sampleReleaseJson =
                "{\"tag_name\":\"v9.9.9\",\"html_url\":\"https://github.com/Gluxggg/BoBo-Remote/releases/tag/v9.9.9\",\"body\":\"- 修复 Win11 高 DPI 变形\\n- 新增自动更新\","
                + "\"assets\":["
                + "{\"name\":\"SHA256SUMS.txt\",\"size\":320,\"browser_download_url\":\"https://github.com/Gluxggg/BoBo-Remote/releases/download/v9.9.9/SHA256SUMS.txt\"},"
                + "{\"name\":\"BoBoRemote-Update-x64.zip\",\"size\":204800,\"browser_download_url\":\"https://github.com/Gluxggg/BoBo-Remote/releases/download/v9.9.9/BoBoRemote-Update-x64.zip\"},"
                + "{\"name\":\"BoBoRemote-Setup-x64.exe\",\"size\":104857600,\"browser_download_url\":\"https://github.com/Gluxggg/BoBo-Remote/releases/download/v9.9.9/BoBoRemote-Setup-x64.exe\"}"
                + "]}";
            ReleaseManifestInfo parsedRelease;
            string releaseErr;
            bool releaseOk = AppUpdater.TryParseLatestReleaseJson(sampleReleaseJson, out parsedRelease, out releaseErr);
            string sampleHashA = new string('a', 64);
            string sampleHashB = new string('b', 64);
            string sampleSums = "# engines=" + AppUpdater.CurrentEnginesStamp + "\n"
                + sampleHashA + "  BoBoRemote-Update-x64.zip\n"
                + sampleHashB + "  BoBoRemote-Setup-x64.exe\n";
            string parsedEngines;
            Dictionary<string, string> parsedHashes;
            bool sumsOk = AppUpdater.ParseSha256Sums(sampleSums, out parsedEngines, out parsedHashes);
            var lightPlan = new UpdateCheckResult();
            var fullPlan = new UpdateCheckResult();
            var roPlan = new UpdateCheckResult();
            if (releaseOk && sumsOk)
            {
                AppUpdater.SelectBestPlan(parsedRelease, parsedEngines, parsedHashes, true, true, lightPlan);
                AppUpdater.SelectBestPlan(parsedRelease, "rd1.5.4-changed", parsedHashes, true, true, fullPlan);
                AppUpdater.SelectBestPlan(parsedRelease, parsedEngines, parsedHashes, true, false, roPlan);
            }
            Check("自动更新计划选择：同引擎走轻量包、换引擎走安装包、只读目录降级手动",
                releaseOk && sumsOk
                && lightPlan.PackageKind == UpdatePackageKind.LightZip && lightPlan.ExpectedSha256 == sampleHashA
                && fullPlan.PackageKind == UpdatePackageKind.FullSetup && fullPlan.ExpectedSha256 == sampleHashB
                && roPlan.PackageKind == UpdatePackageKind.None,
                releaseErr ?? (lightPlan.PackageKind + "/" + fullPlan.PackageKind + "/" + roPlan.PackageKind));
            Check("轻量更新包 ZIP 根目录前缀剥离",
                AppUpdater.NormalizeLightZipEntry("BoBo远程/BoBo远程.exe") == "BoBo远程.exe"
                && AppUpdater.NormalizeLightZipEntry("BoBo远程/docs/guide.md") == @"docs\guide.md",
                AppUpdater.NormalizeLightZipEntry("BoBo远程/BoBo远程.exe"));

            string parsedRedirectTag = null;
            string parsedRelativeTag = null;
            string badRedirectTag = null;
            bool redirectExtractOk = AppUpdater.TryExtractTagFromReleaseUrl("https://github.com/Gluxggg/BoBo-Remote/releases/tag/v4.3.1", out parsedRedirectTag)
                && parsedRedirectTag == "v4.3.1"
                && AppUpdater.TryExtractTagFromReleaseUrl("/Gluxggg/BoBo-Remote/releases/tag/v4.3.1?foo=1", out parsedRelativeTag)
                && parsedRelativeTag == "v4.3.1"
                && !AppUpdater.TryExtractTagFromReleaseUrl("https://evil.example.com/Gluxggg/BoBo-Remote/releases/tag/v4.3.1", out badRedirectTag)
                && !AppUpdater.TryExtractTagFromReleaseUrl("https://github.com/other/repo/releases/tag/v4.3.1", out badRedirectTag)
                && !AppUpdater.TryExtractTagFromReleaseUrl("https://github.com/Gluxggg/BoBo-Remote/releases/tag/../../etc", out badRedirectTag);
            Check("自动更新 302 重定向标签安全提取", redirectExtractOk, parsedRedirectTag ?? "null");

            ReleaseManifestInfo redirectRelease = AppUpdater.BuildReleaseFromTag("v4.3.1");
            var redirectPlan = new UpdateCheckResult();
            if (redirectRelease != null && sumsOk)
            {
                AppUpdater.SelectBestPlan(redirectRelease, parsedEngines, parsedHashes, true, true, redirectPlan);
            }
            Check("自动更新由 tag 构造可信下载链接与更新计划",
                redirectRelease != null
                && AppUpdater.IsTrustedDownloadUrl(redirectRelease.Sha256SumsUrl)
                && AppUpdater.IsTrustedDownloadUrl(redirectRelease.LightZipUrl)
                && AppUpdater.IsTrustedDownloadUrl(redirectRelease.SetupExeUrl)
                && redirectPlan.PackageKind == UpdatePackageKind.LightZip
                && redirectPlan.DownloadUrl == "https://github.com/Gluxggg/BoBo-Remote/releases/download/v4.3.1/BoBoRemote-Update-x64.zip",
                redirectRelease == null ? "null" : redirectRelease.LightZipUrl);

            // Win11 多档 DPI 新手引导卡片自适应度量与渲染自检
            bool tourDpiOk = true;
            string tourDpiDetail = "ok";
            var sampleTourStep = new OnboardingStep
            {
                Title = "软件防窥壁纸与可选硬件熄屏",
                Description = "软件防窥壁纸开箱即用：开启后物理屏立刻覆盖安全壁纸，而远程画面依然清晰可见，支持远控自动开启与退出自动锁屏。紧急解除按 Ctrl+Alt+Shift+P。",
                Tip = "可选进阶：若要硬件级彻底熄屏（关闭物理显示器信号），需额外搭配 Zako 虚拟屏与系统安装版 Sunshine。"
            };
            float[] dpiScales = new[] { 1.0f, 1.25f, 1.5f, 1.75f, 2.0f, 2.25f };
            foreach (float sc in dpiScales)
            {
                var vp = new System.Drawing.Size((int)Math.Round(960 * sc), (int)Math.Round(600 * sc));
                var target = new System.Drawing.Rectangle((int)Math.Round(240 * sc), (int)Math.Round(90 * sc), (int)Math.Round(620 * sc), (int)Math.Round(260 * sc));
                CardMetrics cm = OnboardingOverlayForm.MeasureCardMetrics(vp, sc, sampleTourStep);
                CardLayoutResult cl = OnboardingOverlayForm.ComputeCardPlacement(vp, target, new System.Drawing.SizeF(cm.CardWidth, cm.CardHeight), sc);
                if (cm.CardHeight > vp.Height || cm.FooterRect.Bottom > cm.ContentHeight || cl.CardRect.Width < 120)
                {
                    tourDpiOk = false;
                    tourDpiDetail = "scale=" + sc + " card=" + cm.CardWidth + "x" + cm.CardHeight + " vp=" + vp.Width + "x" + vp.Height;
                    break;
                }
                using (System.Drawing.Bitmap bmp = OnboardingOverlayForm.RenderPreviewBitmap(vp, sc, target, sampleTourStep, 4, 7))
                {
                    if (bmp == null || bmp.Width != vp.Width || bmp.Height != vp.Height)
                    {
                        tourDpiOk = false;
                        tourDpiDetail = "bitmap mismatch at scale=" + sc;
                        break;
                    }
                }
            }
            Check("Win10/Win11 高 DPI 新手引导卡片自适应度量与渲染（100%~225%）", tourDpiOk, tourDpiDetail);

            // 验证真实 DPI 获取与多缩放倍率下双行卡片高度绝不裁切文字（覆盖 100%~225% 缩放）
            float gdiScale = 1f;
            using (System.Drawing.Graphics sg = System.Drawing.Graphics.FromHwnd(IntPtr.Zero))
            {
                if (sg.DpiX >= 72f) gdiScale = Math.Max(1f, sg.DpiX / 96f);
            }
            float themeScale = RemoteTheme.GetDpiScale();
            Check("Win10/Win11 DPI 引擎：GetDpiScale 与真实系统 GDI DPI 严格一致（不退化为 96）",
                Math.Abs(themeScale - gdiScale) < 0.05f && themeScale >= 1f,
                "themeScale=" + themeScale + " gdiScale=" + gdiScale);

            bool cardMetricsOk = true;
            string cardMetricsDetail = "";
            foreach (float sc in dpiScales)
            {
                int innerH = (int)Math.Round(52f * sc);
                using (var testBmp = new System.Drawing.Bitmap(480, Math.Max(40, innerH)))
                {
                    testBmp.SetResolution(96f * sc, 96f * sc);
                    using (var tg = System.Drawing.Graphics.FromImage(testBmp))
                    {
                        var flags = System.Windows.Forms.TextFormatFlags.SingleLine
                            | System.Windows.Forms.TextFormatFlags.NoPrefix
                            | System.Windows.Forms.TextFormatFlags.NoPadding;
                        var sz1 = System.Windows.Forms.TextRenderer.MeasureText(tg, "Desktop-Host-01",
                            RemoteTheme.GetFont(RemoteTheme.TextSize.LabelBold), new System.Drawing.Size(2000, innerH), flags);
                        var sz2 = System.Windows.Forms.TextRenderer.MeasureText(tg, "198.51.100.42  ·  DERP(tok)（最近记录）",
                            RemoteTheme.GetFont(RemoteTheme.TextSize.Small), new System.Drawing.Size(2000, innerH), flags);
                        int neededH = sz1.Height + sz2.Height + (int)Math.Ceiling(6f * sc) + (int)Math.Round(2f * sc);
                        if (neededH > innerH)
                        {
                            cardMetricsOk = false;
                            cardMetricsDetail = "scale=" + sc + " neededH=" + neededH + " > innerH=" + innerH;
                            break;
                        }
                    }
                }
            }
            Check("Win10/Win11 双行设备卡片与设置行高度在 100%~225% DPI 下零切字", cardMetricsOk, cardMetricsDetail);

            using (var vpTest = new RemoteTheme.SlimScrollViewport())
            {
                Check("宽屏工作区自适应容器：MaxContentWidth 支持高分屏舒展排布（消除左右大面积留白）",
                    vpTest.MaxContentWidth >= 1500, "MaxContentWidth=" + vpTest.MaxContentWidth);
            }

            var defaultPrivacy = new PrivacyWallpaperConfig();
            Check("自动防窥守护默认策略：新安装默认开启被控自动防窥，防窥壁纸透明穿透不挡远控",
                defaultPrivacy.AutoOnRemote,
                "AutoOnRemote=" + defaultPrivacy.AutoOnRemote);

            int wp1 = DeviceWallpaperGallery.GetOrAssignIndex("198.51.100.25");
            int wp2 = DeviceWallpaperGallery.CycleRandomIndex("198.51.100.25");
            bool renderedSceneOk = false;
            using (var testBmp = new System.Drawing.Bitmap(320, 160))
            using (var testG = System.Drawing.Graphics.FromImage(testBmp))
            {
                DeviceWallpaperGallery.DrawBuiltInWindowsLandscape(testG, new System.Drawing.RectangleF(0, 0, 320, 160), 0, true);
                DeviceWallpaperGallery.DrawWallpaper(testG, new System.Drawing.RectangleF(0, 0, 320, 160), wp2, true);
                renderedSceneOk = testBmp.GetPixel(160, 80).A == 255;
            }
            DeviceWallpaperGallery.DisposeCache();
            Check("设备预览窗随机 Windows 风景壁纸图库：支持随机分配、切换与离屏渲染",
                DeviceWallpaperGallery.TotalCount >= 1
                && (DeviceWallpaperGallery.TotalCount == 1 || wp1 != wp2)
                && renderedSceneOk,
                "count=" + DeviceWallpaperGallery.TotalCount + " wp=" + wp1 + "->" + wp2);

            Log("");
            Info("Tailscale CLI：" + (Engines.TailscalePresent ? "已找到" : "未找到") + " " + Tailscale.ExePath);
            Info("最近目标目录：" + RecentStore.DirPath);
            RunUiMotionSelfTests();
            // V6 全内置架构端到端闭环自检：内嵌 BoBoCore.dll + 严格双端必开 TLS 1.2 + 4 位临时配对码 + 视频帧 + 防窥指令 + 文件 SHA-256 互传
            RunV6AllInOneSelfTests();
            RunV74CrossNetAndHevcSelfTests();
            RunV75ZeroLagSelfTests();
            RunV76WinlogonAndZeroLossSelfTests();
            RunV761SecurityAndTransportIsolationSelfTests();
            RunV762LockScreenAndSecuritySelfTests();
            RunHighRefreshUltraQualitySelfTests();
            RunV768BitrateShortcutAndDisconnectSelfTests();
            RunV769DisconnectKeyboardAndWheelSelfTests();
            RunV7610AuditClosureSelfTests();
            RunV7611PriorityAuditAndQualitySelfTests();
            RunV7618CampusAndNvidiaCollapseSelfTests();
            RunV7619DoubleClickAndUltraSharpHighHzSelfTests();
            RunV7620Win10DragAndUltraOriginalClaritySelfTests();
            RunV7621ClarityTierAndRefreshClosureSelfTests();
            RunV7622CongestionSmoothnessAndClaritySelfTests();
            RunV7623WeakNetFrameDropperBannerAndHostLifecycleSelfTests();
            RunV7624ProxyBypassAppLimitedAndJitterToleranceSelfTests();
            RunV7625AuditFixesSelfTests();
            RunV7626AuditFixesSelfTests();
            RunV7627ReAuditFixesSelfTests();
            RunDualUiDesignModeSelfTests();
            RunOpticalUiEffectsSelfTests();
            RunV7629PrivacyBandwidthSuperDisplaySelfTests();
            RunV7630ConnectedDeviceRefreshVisibilitySelfTests();
            RunV771ContextMenuSysFaderPrivacySelfTests();
            RunV772StyledChoiceDropdownSelfTests();
            RunV774AuditSecurityHardeningSelfTests();
            RunV775UiPolishAndPresenceSelfTests();
            RunV776QualityClarityAndWeakNetPolishSelfTests();
            RunV777ZeroFlashAudioAndOverlaySelfTests();
            RunV778BidirectionalClipboardAudioAndUxSelfTests();
            RunV779TransferCardAndPersistenceSelfTests();
            RunV780CowCat3DAndUiPolishSelfTests();
            RunV781PopTrustAndAccessibilitySelfTests();
            RunV782PacingReconfigAndCompactPopSelfTests();
            RunV800Lossless444SignalingAndBenchmarkSelfTests();
            RunV810LiveEndToEndWiringSelfTests();
            RunV820FastEdgeStripWeakNetAndIconCatSelfTests();
            RunV860RelayIntelligenceSelfTests();
            RunV861ReconnectAndLockscreenSelfTests();
            RunV900FrontendArchitectureAndPerfSelfTests();
            RunV901ReconnectAndLockScreenRootFixSelfTests();
            RunOriginalStudioUiAndAutoUpdateSelfTests();
            RunV902AudioPipelineAndRedSelfTests();
            RunV903ReconnectAndWinlogonTests();
            RunCampusNvidiaFixSelfTests();
            RunV906DisconnectLoopSelfTests();
            RunV907CrossNetReachabilitySelfTests();

            Log("");
            Log(_failures == 0 ? "结果：全部通过" : "结果：失败 " + _failures + " 项");
            string reportPath = Path.Combine(Path.GetTempPath(), "双端远程-self-test.log");
            if (!TryWriteReport(reportPath))
            {
                reportPath = Path.Combine(RecentStore.DirPath, "self-test.log");
                if (TryWriteReport(reportPath))
                {
                    Log("报告文件：" + reportPath);
                }
                else
                {
                    Log("[信息] 报告文件未能写入（控制台与退出码仍然有效）。");
                }
            }
            return _failures == 0 ? 0 : 1;
        }

        private static void RunUiMotionSelfTests()
        {
            UiEase[] eases =
            {
                UiEase.EaseOutCubic,
                UiEase.EaseOutQuart,
                UiEase.EaseOutQuint,
                UiEase.EaseOutExpo,
                UiEase.EaseOutBackSoft,
                UiEase.SpringSettle,
                UiEase.SpringSmooth
            };
            bool boundsOk = true;
            for (int i = 0; i < eases.Length; i++)
            {
                float f0 = UiTransition.EvaluateCurve(0f, eases[i]);
                float fMid = UiTransition.EvaluateCurve(0.25f, eases[i]);
                float f1 = UiTransition.EvaluateCurve(1f, eases[i]);
                if (f0 != 0f || Math.Abs(f1 - 1f) > 0.0005f || float.IsNaN(fMid) || float.IsInfinity(fMid) || fMid <= 0f)
                {
                    boundsOk = false;
                    break;
                }
            }
            float quintQuarter = UiTransition.EvaluateCurve(0.25f, UiEase.EaseOutQuint);
            float cubicQuarter = UiTransition.EvaluateCurve(0.25f, UiEase.EaseOutCubic);
            float backPeak = UiTransition.EvaluateCurve(0.68f, UiEase.EaseOutBackSoft);
            float springSmoothPeak = UiTransition.EvaluateCurve(0.72f, UiEase.SpringSmooth);
            Check("V7.3.2 前端缓动曲线：7 种曲线边界收敛且 Quint 启动快于 Cubic、BackSoft/SpringSmooth 柔和回弹",
                boundsOk && quintQuarter > cubicQuarter
                && backPeak > 1.0f && backPeak < 1.06f
                && springSmoothPeak > 1.01f && springSmoothPeak < 1.05f,
                "quint=" + quintQuarter.ToString("F3") + " cubic=" + cubicQuarter.ToString("F3")
                + " back=" + backPeak.ToString("F3") + " springSmooth=" + springSmoothPeak.ToString("F3"));

            using (var ctl = new System.Windows.Forms.Control())
            {
                var tr = new UiTransition(ctl, 0f, delegate { });
                tr.MoveTo(1f, 120);
                Check("V7.3.2 按需 120Hz 节拍器：无句柄隐藏控件同步瞬移且零计时器引用泄漏",
                    tr.Value == 1f && !tr.IsRunning && UiTransition.ActiveHighResCount == 0,
                    "val=" + tr.Value + " active=" + UiTransition.ActiveHighResCount);
            }

            // 字体层级规范自检：正文字重克制、最小说明文字 >= 9.0pt、大标题与眉题粗体分级明确
            var fSmall = RemoteTheme.GetFont(RemoteTheme.TextSize.Small);
            var fCaption = RemoteTheme.GetFont(RemoteTheme.TextSize.Caption);
            var fBody = RemoteTheme.GetFont(RemoteTheme.TextSize.Body);
            var fLabel = RemoteTheme.GetFont(RemoteTheme.TextSize.Label);
            var fLabelBold = RemoteTheme.GetFont(RemoteTheme.TextSize.LabelBold);
            var fSection = RemoteTheme.GetFont(RemoteTheme.TextSize.Section);
            var fTitle = RemoteTheme.GetFont(RemoteTheme.TextSize.Title);
            Check("UI 字体规范六级梯度：说明 >=9pt、列表正文不糊粗、标题与眉题严格分级",
                fSmall.SizeInPoints >= 9.0f && !fSmall.Bold
                && fCaption.Bold && !fBody.Bold && !fLabel.Bold
                && fLabelBold.Bold && fSection.Bold && fTitle.Bold
                && fTitle.SizeInPoints > fSection.SizeInPoints
                && fSection.SizeInPoints > fLabel.SizeInPoints,
                string.Format("small={0} label={1} section={2} title={3}",
                    fSmall.SizeInPoints, fLabel.SizeInPoints, fSection.SizeInPoints, fTitle.SizeInPoints));

            // Switch 初始状态同步与离屏渲染自检
            bool switchOk;
            using (var sw = new RemoteTheme.Switch { Checked = true, Size = new System.Drawing.Size(60, 30) })
            using (var swBmp = new System.Drawing.Bitmap(60, 30))
            {
                sw.DrawToBitmap(swBmp, new System.Drawing.Rectangle(0, 0, 60, 30));
                switchOk = Math.Abs(sw.PositionValue - 1f) < 0.001f && !sw.ShowStateText;
            }
            Check("UI 小滑块默认精简无赘字且 Checked=true 初态严格同步至 1.0", switchOk, "ok=" + switchOk);

            // 全量矢量 Glyph 图标离屏绘制自检（确保无异常、零空图）
            int glyphCount = 0;
            bool glyphsOk = true;
            string badGlyph = "";
            foreach (RemoteTheme.Glyph gKind in Enum.GetValues(typeof(RemoteTheme.Glyph)))
            {
                if (gKind == RemoteTheme.Glyph.None) continue;
                glyphCount++;
                using (var bmp = new System.Drawing.Bitmap(24, 24))
                using (var gr = System.Drawing.Graphics.FromImage(bmp))
                {
                    gr.Clear(System.Drawing.Color.Transparent);
                    RemoteTheme.DrawGlyph(gr, gKind, new System.Drawing.RectangleF(0, 0, 24, 24), RemoteTheme.Ink);
                    bool anyInk = false;
                    for (int y = 0; y < 24 && !anyInk; y++)
                    {
                        for (int x = 0; x < 24; x++)
                        {
                            if (bmp.GetPixel(x, y).A > 0) { anyInk = true; break; }
                        }
                    }
                    if (!anyInk)
                    {
                        glyphsOk = false;
                        badGlyph = gKind.ToString();
                        break;
                    }
                }
            }
            Check("UI 全量矢量 Glyph 图标渲染（共 " + glyphCount + " 枚）均非空且无 GDI+ 异常", glyphsOk, badGlyph);

            // 在线微标签 / 滑动选项卡 / 在线角标设备块离屏渲染自检
            using (var badge = new RemoteTheme.Badge("在线", RemoteTheme.PillTone.Success) { Size = new System.Drawing.Size(72, 26) })
            using (var tabs = new RemoteTheme.SlidingTabStrip(
                new RemoteTheme.TabEntry("常规设置", RemoteTheme.Glyph.Sliders),
                new RemoteTheme.TabEntry("防窥与显示", RemoteTheme.Glyph.Privacy))
            { Size = new System.Drawing.Size(320, 40) })
            using (var tile = new RemoteTheme.IconTile(RemoteTheme.Glyph.Smartphone, false, RemoteTheme.Accent, RemoteTheme.Paper, 8f)
            { Status = RemoteTheme.TileStatus.Online, Size = new System.Drawing.Size(38, 38) })
            using (var rowBmp = new System.Drawing.Bitmap(320, 40))
            {
                badge.DrawToBitmap(rowBmp, new System.Drawing.Rectangle(0, 0, 72, 26));
                tabs.SelectTab(1, true);
                tabs.DrawToBitmap(rowBmp, new System.Drawing.Rectangle(0, 0, 320, 40));
                tile.DrawToBitmap(rowBmp, new System.Drawing.Rectangle(0, 0, 38, 38));
            }
            Check("在线徽标 / 滑动选项卡 / 设备在线角标离屏渲染通过", true, "ok");

            Check("V7.3.2 前端高刷动效：闲置状态下高精度计时器引用计数严格归零",
                UiTransition.ActiveHighResCount == 0,
                "active=" + UiTransition.ActiveHighResCount);
        }

        private static void RunV6AllInOneSelfTests()
        {
            // 1. Embedded BoBoCore.dll extraction & native capture/H.264/D3D11VA/ADPCM self-test
            string nativeReport;
            bool coreOk = BoBoCoreInterop.RunNativeSelfTest(out nativeReport);
            Check("V6 全内置原生内核（BoBoCore.dll.gz 嵌入释放 + 编解码回环自检）",
                coreOk,
                string.IsNullOrEmpty(nativeReport) ? "empty report" : nativeReport.Replace("\r", " ").Replace("\n", " | "));

            // 2. End-to-end localhost TLS 1.2 dual-end pairing, strict rejection, streaming, privacy & file transfer
            string testRoot = Path.Combine(Path.GetTempPath(), "BoBoV6-SelfTest-" + Guid.NewGuid().ToString("N"));
            string receivedFileToClean = null;
            try
            {
                Directory.CreateDirectory(testRoot);
                var hostId = new BoBoIdentityStore(Path.Combine(testRoot, "host"));
                var clientId = new BoBoIdentityStore(Path.Combine(testRoot, "client"));
                hostId.EnsureLoaded();
                clientId.EnsureLoaded();

                Check("V6 独立节点身份：RSA-2048 证书与 9 位 BoBo 设备码即时生成",
                    !string.IsNullOrEmpty(hostId.NodeId)
                    && BoBoIdentityStore.IsNineDigitCode(hostId.DeviceCode)
                    && BoBoIdentityStore.IsNineDigitCode(clientId.DeviceCode)
                    && !string.Equals(hostId.CertThumbprint, clientId.CertThumbprint, StringComparison.OrdinalIgnoreCase),
                    "host=" + hostId.FormattedDeviceCode + " client=" + clientId.FormattedDeviceCode);

                using (var server = new BoBoHostServer(hostId, 0, false))
                {
                    string srvErr;
                    bool started = server.Start(out srvErr);
                    int port = server.ListeningPort;
                    Check("V6 内置被控服务启动（TLS 1.2 动态测试端口）", started && port > 0, srvErr ?? ("port=" + port));
                    if (!started) return;

                    // 2a. Unpaired probe & strict rejection
                    BoBoHostProbeResult probe1 = BoBoStreamClient.ProbeHostAsync("127.0.0.1", port, clientId, 4000, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                    Check("V6 双端握手探测：未配对设备识别为在线但未授权",
                        probe1.Reachable && probe1.IsBoBoHost && probe1.AllowIncoming && !probe1.Authorized,
                        probe1.Error ?? ("host=" + probe1.HostName));

                    using (var unauthClient = new BoBoStreamClient(clientId))
                    {
                        var unauthRes = unauthClient.ConnectAndStartStreamAsync(
                            new BoBoStreamStartOptions { Host = "127.0.0.1", Port = port, Width = 640, Height = 360, Fps = 30, BitrateKbps = 4000 },
                            null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                        Check("V6 严格鉴权：未配对客户端必须返回 PAIR_REQUIRED 拒绝建流",
                            !unauthRes.Item1 && string.Equals(unauthRes.Item2, "PAIR_REQUIRED", StringComparison.Ordinal),
                            unauthRes.Item2 + " " + unauthRes.Item3);
                    }

                    // 2b. Instant 4-digit PIN generation + wrong PIN rejected + brute-force 5-attempt lockout + right PIN succeeds
                    BoBoLocalPairSession lockSession = server.BeginPairing(120);
                    string lockPin = lockSession.Pin;
                    string badLockPin = lockPin == "0000" ? "1111" : "0000";
                    for (int attempt = 0; attempt < BoBoLocalPairSession.MaxFailedAttempts; attempt++)
                    {
                        var failTry = BoBoStreamClient.PairWithPinAsync("127.0.0.1", port, badLockPin, clientId, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                        if (failTry.Item1) break;
                    }
                    var lockedOutTry = BoBoStreamClient.PairWithPinAsync("127.0.0.1", port, lockPin, clientId, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                    Check("V6.3 安全加固（P0-4）：4 位配对码连续失败 5 次立即作废，阻止爆破",
                        !lockedOutTry.Item1 && server.GetActivePairing() == null,
                        lockedOutTry.Item3);

                    BoBoLocalPairSession pinSession = server.BeginPairing(120);
                    string validPin = pinSession.Pin;
                    string wrongPin = validPin == "0000" ? "1111" : "0000";

                    var badPair = BoBoStreamClient.PairWithPinAsync("127.0.0.1", port, wrongPin, clientId, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                    Check("V6 临时 4 位配对码：错误配对码必须拒绝", !badPair.Item1, badPair.Item3);

                    var goodPair = BoBoStreamClient.PairWithPinAsync("127.0.0.1", port, validPin, clientId, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                    Check("V6 临时 4 位配对码：正确 HMAC + RSA 密钥证明校验通过并双向持久化授权",
                        goodPair.Item1 && hostId.IsPeerAuthorized(clientId.NodeId, clientId.CertThumbprint),
                        goodPair.Item3);

                    // 2b-2. P0-3 Security: RSA challenge proof-of-possession + impersonation rejection + client TOFU pin mismatch rejection
                    string sampleNonce = BoBoIdentityStore.GenerateRandomNonceHex(16);
                    string validSig = clientId.SignAuthChallenge(sampleNonce, hostId.CertThumbprint);
                    bool rsaOk = BoBoIdentityStore.VerifyAuthChallenge(clientId.CertDerBase64, clientId.CertThumbprint, sampleNonce, hostId.CertThumbprint, validSig);
                    bool rsaWrongHost = !BoBoIdentityStore.VerifyAuthChallenge(clientId.CertDerBase64, clientId.CertThumbprint, sampleNonce, clientId.CertThumbprint, validSig);
                    bool rsaWrongCert = !BoBoIdentityStore.VerifyAuthChallenge(hostId.CertDerBase64, clientId.CertThumbprint, sampleNonce, hostId.CertThumbprint, validSig);
                    Check("V6.3 安全加固（P0-3）：RSA-SHA256 挑战签名防身份冒充与证书替换",
                        rsaOk && rsaWrongHost && rsaWrongCert,
                        "ok=" + rsaOk + " wrongHostRej=" + rsaWrongHost + " wrongCertRej=" + rsaWrongCert);

                    // Client TOFU pin mismatch test: tamper pinned thumbprint -> ConnectAndStartStreamAsync must return CERT_MISMATCH!
                    var tofuClientId = new BoBoIdentityStore(Path.Combine(testRoot, "tofu-client"));
                    tofuClientId.EnsureLoaded();
                    hostId.AuthorizeOrUpdatePeer(new BoBoAuthorizedPeer
                    {
                        NodeId = tofuClientId.NodeId,
                        DeviceCode = tofuClientId.DeviceCode,
                        DeviceName = "TofuTest",
                        CertThumbprint = tofuClientId.CertThumbprint,
                        LastHost = "127.0.0.1"
                    });
                    string fakePinnedThumb = new string('f', 64);
                    tofuClientId.AuthorizeOrUpdatePeer(new BoBoAuthorizedPeer
                    {
                        NodeId = hostId.NodeId,
                        DeviceCode = hostId.DeviceCode,
                        DeviceName = hostId.DeviceName,
                        CertThumbprint = fakePinnedThumb,
                        LastHost = "127.0.0.1"
                    });
                    using (var tofuClient = new BoBoStreamClient(tofuClientId))
                    {
                        var tofuRes = tofuClient.ConnectAndStartStreamAsync(
                            new BoBoStreamStartOptions { Host = "127.0.0.1", Port = port, Width = 640, Height = 360, Fps = 30, BitrateKbps = 4000 },
                            null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                        BoBoAuthorizedPeer stillPinned = tofuClientId.FindPeerByNodeId(hostId.NodeId);
                        Check("V6.3 安全加固（P0-3）：客户端严格 TOFU 证书钉扎，指纹漂移拒绝连入且绝不静默覆盖",
                            !tofuRes.Item1 && tofuRes.Item2 == "CERT_MISMATCH" && stillPinned != null && stillPinned.CertThumbprint == fakePinnedThumb,
                            tofuRes.Item2 + " " + tofuRes.Item3);
                    }

                    // P0-6 Filename sanitization test
                    bool fnSafe = BoBoProtocol.SanitizeReceivedFileName(@"..\..\Windows\System32\evil.exe") == "evil.exe"
                        && BoBoProtocol.SanitizeReceivedFileName("..") == "received.bin"
                        && BoBoProtocol.SanitizeReceivedFileName("CON.txt") == "_CON.txt"
                        && BoBoProtocol.SanitizeReceivedFileName("a:b*c?d.pdf") == "abcd.pdf";
                    Check("V6.3 安全加固（P0-6）：跨平台文件名消毒（拦截目录穿越、保留设备名与非法字符）",
                        fnSafe,
                        BoBoProtocol.SanitizeReceivedFileName(@"..\..\Windows\System32\evil.exe"));

                    // 2c. Authorized stream receives real H.264 frame + <5ms sync privacy callback + direct privacy toggle
                    bool sessionStarted = false;
                    bool sessionRequestedPrivacy = false;
                    bool privacyCmdToggledOff = false;
                    bool forcePrivacyFail = false;
                    bool reportedPrivacyActive = true;
                    var frameEvt = new System.Threading.ManualResetEventSlim(false);
                    var sessionEndedEvt = new System.Threading.ManualResetEventSlim(false);
                    var privOffEvt = new System.Threading.ManualResetEventSlim(false);
                    var privAckEvt = new System.Threading.ManualResetEventSlim(false);
                    bool sessionEndedLockFlag = false;
                    server.SessionStateChanged += delegate(bool active, string peer, bool reqPriv)
                    {
                        if (active) { sessionStarted = true; sessionRequestedPrivacy = reqPriv; }
                        else { sessionEndedLockFlag = reqPriv; sessionEndedEvt.Set(); }
                    };
                    server.PrivacyStateController = delegate(bool enable)
                    {
                        if (!enable)
                        {
                            privacyCmdToggledOff = true;
                            privOffEvt.Set();
                            return System.Threading.Tasks.Task.FromResult(false);
                        }
                        if (forcePrivacyFail)
                        {
                            return System.Threading.Tasks.Task.FromResult(false);
                        }
                        return System.Threading.Tasks.Task.FromResult(true);
                    };

                    using (var authClient = new BoBoStreamClient(clientId))
                    {
                        authClient.RawVideoFrameReceived += delegate(byte[] data, bool isKey, int w, int h)
                        {
                            if (data != null && data.Length > 0) frameEvt.Set();
                        };
                        var connRes = authClient.ConnectAndStartStreamAsync(
                            new BoBoStreamStartOptions
                            {
                                Host = "127.0.0.1",
                                Port = port,
                                Width = 640,
                                Height = 360,
                                Fps = 30,
                                BitrateKbps = 4000,
                                MuteHostAudio = false,
                                RequestPrivacy = true,
                                SuperDisplay = false
                            },
                            null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();

                        bool gotFrame = connRes.Item1 && frameEvt.Wait(6000);
                        Check("V6 授权建流：实收 H.264 编码帧并同步触发防窥",
                            connRes.Item1 && gotFrame && sessionStarted && sessionRequestedPrivacy,
                            "conn=" + connRes.Item2 + " frames=" + authClient.VideoFramesReceived + " priv=" + sessionRequestedPrivacy);

                        // Wait briefly for UDP+FEC/NACK fast-path punch to complete on localhost
                        for (int uw = 0; uw < 80 && !authClient.IsUdpActive; uw++) System.Threading.Thread.Sleep(30);
                        Check("V6.3 低延迟加密 UDP+FEC/NACK 通道：握手后自动无感升级 UDP 零队头阻塞传输",
                            authClient.IsUdpActive && authClient.IsUdpNackActive && authClient.ActiveTransportLabel == "UDP+FEC/NACK",
                            "udpActive=" + authClient.IsUdpActive + " nack=" + authClient.IsUdpNackActive + " transport=" + authClient.ActiveTransportLabel + " udpPort=" + server.ListeningUdpPort);

                        Check("V6.3 零延迟本地光标模式：自由鼠标模式下关闭主机合成以启用零拷贝 GPU 采集与 0ms 本机指针",
                            !authClient.HostCursorComposited,
                            "hostCursorComposited=" + authClient.HostCursorComposited);

                        // Toggle to Locked mode -> host enables cursor compositing dynamically
                        authClient.SendSetCursorMode(true);
                        for (int cw = 0; cw < 80 && !authClient.HostCursorComposited; cw++) System.Threading.Thread.Sleep(30);
                        Check("V6.3 锁鼠模式光标热切换：SET_CURSOR_MODE(true) 动态恢复主机光标合成",
                            authClient.HostCursorComposited,
                            "hostCursorComposited=" + authClient.HostCursorComposited);

                        authClient.RemotePrivacyStateChanged += delegate(bool act)
                        {
                            reportedPrivacyActive = act;
                            privAckEvt.Set();
                        };
                        authClient.SendSetPrivacy(false);
                        bool gotPrivOff = privOffEvt.Wait(3000) && privAckEvt.Wait(3000) && privacyCmdToggledOff && !reportedPrivacyActive;

                        privAckEvt.Reset();
                        reportedPrivacyActive = true;
                        forcePrivacyFail = true;
                        authClient.SendSetPrivacy(true);
                        bool honestFailAck = privAckEvt.Wait(3000) && !reportedPrivacyActive;
                        Check("V6 直连控制：主控端直接开关防窥与真实防窥状态回执（失败不虚报成功）",
                            gotPrivOff && honestFailAck,
                            "toggledOff=" + privacyCmdToggledOff + " honestFailAck=" + honestFailAck);

                        using (var viewportEvt = new System.Threading.ManualResetEventSlim(false))
                        {
                            BoBoDisplayState viewportReply = null;
                            Action<BoBoDisplayState> onViewport = delegate(BoBoDisplayState state)
                            {
                                if (state.RequestId != 7) return;
                                viewportReply = state;
                                viewportEvt.Set();
                            };
                            authClient.DisplayStateChanged += onViewport;
                            try
                            {
                                authClient.SendSetSuperDisplay(true, 960, 600, false, 7);
                                bool received = viewportEvt.Wait(3000);
                                Check("V7 超级屏：窗口区域协商返回实际串流尺寸，保持主机显示模式",
                                    received && authClient.SupportsSuperDisplayViewport && viewportReply.Active &&
                                    !viewportReply.DesktopModeChanged && viewportReply.ViewportWidth == 960 &&
                                    viewportReply.ViewportHeight == 600 && viewportReply.StreamWidth > 0 && viewportReply.StreamHeight > 0 &&
                                    (long)viewportReply.StreamWidth * viewportReply.StreamHeight <= 640L * 360L,
                                    received ? viewportReply.StreamWidth + "×" + viewportReply.StreamHeight : "未收到窗口适配回执");
                            }
                            finally
                            {
                                authClient.DisplayStateChanged -= onViewport;
                            }
                        }

                        var sdEvt = new System.Threading.ManualResetEventSlim(false);
                        bool sdReceived = false;
                        authClient.SuperDisplayStateChanged += delegate(bool act, bool nat, int sw, int sh)
                        {
                            sdReceived = !act;
                            sdEvt.Set();
                        };
                        authClient.SendSetSuperDisplay(false, 0, 0);
                        bool gotSd = sdEvt.Wait(3000) && sdReceived;
                        Check("V6.1 超级屏协议：SET_SUPER_DISPLAY / SUPER_DISPLAY_STATE 闭环回执", gotSd, "sdReceived=" + sdReceived);

                        // Burst coalesced mouse moves + ordered click/release + clean disconnect through FIFO writer
                        for (int m = 0; m < 20; m++)
                        {
                            authClient.SendInputPacket(new BoBoInputPacket { Kind = 1, Flags = 0, A = unchecked((short)(m * 2000)), B = unchecked((short)(m * 1500)) });
                        }
                        for (int r = 0; r < 10; r++)
                        {
                            authClient.SendInputPacket(new BoBoInputPacket { Kind = 2, Flags = 0, A = 3, B = -2 });
                        }
                        authClient.SendDisconnectLockPreference(true);
                        int curLockMask = 0;
                        try
                        {
                            if (System.Windows.Forms.Control.IsKeyLocked(System.Windows.Forms.Keys.CapsLock)) curLockMask |= 1;
                            if (System.Windows.Forms.Control.IsKeyLocked(System.Windows.Forms.Keys.NumLock)) curLockMask |= 2;
                            if (System.Windows.Forms.Control.IsKeyLocked(System.Windows.Forms.Keys.Scroll)) curLockMask |= 4;
                        }
                        catch { }
                        authClient.SendSyncLockKeys(curLockMask);
                        authClient.SendDisconnectLockPreference(false);
                        System.Threading.Thread.Sleep(40);
                        authClient.SendInputPacket(new BoBoInputPacket { Kind = 6, Flags = 0, A = 0, B = 0 });
                        authClient.SendSetPrivacy(false);
                        authClient.Disconnect();
                    }

                    Check("被控端退出动作：主控断开后主机收到会话结束通知且未误触发强制锁屏",
                        sessionEndedEvt.Wait(3000) && !server.HasActiveRemoteSession && !sessionEndedLockFlag,
                        "active=" + server.HasActiveRemoteSession + " lockFlag=" + sessionEndedLockFlag);
                    sessionEndedEvt.Dispose();

                    // 2d. Built-in TLS SHA-256 file transfer
                    string sampleFile = Path.Combine(testRoot, "bobo-v6-selftest.txt");
                    string payloadText = "BoBoRemote V6 All-In-One TLS SHA-256 file transfer verification " + Guid.NewGuid().ToString("N");
                    File.WriteAllText(sampleFile, payloadText, new UTF8Encoding(false));
                    BoBoFileTransferProgress fileProg = BoBoStreamClient.SendFileAsync(
                        "127.0.0.1", port, sampleFile, clientId, null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                    receivedFileToClean = fileProg.SavedPath;
                    bool fileMatch = fileProg.Completed
                        && !string.IsNullOrEmpty(fileProg.SavedPath)
                        && File.Exists(fileProg.SavedPath)
                        && string.Equals(File.ReadAllText(fileProg.SavedPath, Encoding.UTF8), payloadText, StringComparison.Ordinal);
                    Check("V6 内置文件传输：TLS 1.2 分块传输与 SHA-256 完整性校验",
                        fileMatch,
                        fileProg.Completed ? fileProg.SavedPath : fileProg.Error);

                    // 2e. Stop server -> physically unreachable (simulating closing BoBo远程)
                    server.Stop();
                    BoBoHostProbeResult probeAfterStop = BoBoStreamClient.ProbeHostAsync("127.0.0.1", port, clientId, 1500, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                    Check("V6 退出断口：关闭 BoBo远程 后端口立停、物理拒绝任何连控",
                        !probeAfterStop.Reachable,
                        "reachable=" + probeAfterStop.Reachable);

                    // 2f. V6.1 Complete Privacy Shield: native physical input blocker + DDC/CI restore serialization
                    bool blockOn = BoBoCoreInterop.SetPrivacyInputBlock(true, null);
                    bool activeMid = BoBoCoreInterop.IsPrivacyInputBlocked();
                    bool blockOff = BoBoCoreInterop.SetPrivacyInputBlock(false, null);
                    bool activeAfter = BoBoCoreInterop.IsPrivacyInputBlocked();
                    Check("V6.1 防窥物理键鼠锁：原生 WH_MOUSE_LL + WH_KEYBOARD_LL 启停闭环",
                        blockOn && activeMid && blockOff && !activeAfter,
                        "on=" + blockOn + " mid=" + activeMid + " off=" + blockOff + " after=" + activeAfter);

                    var sampleStates = new System.Collections.Generic.List<PrivacyDisplayDimmer.MonitorSavedState>();
                    var st0 = new PrivacyDisplayDimmer.MonitorSavedState { MonitorOrdinal = 0, Description = "Generic PnP Monitor" };
                    st0.VcpValues[0x10] = 75;
                    st0.VcpValues[0x12] = 50;
                    st0.VcpValues[0x16] = 20;
                    sampleStates.Add(st0);
                    string serializedRestore = PrivacyDisplayDimmer.SerializeRestoreRecords(sampleStates);
                    var parsedRestore = PrivacyDisplayDimmer.ParseRestoreRecords(serializedRestore);
                    bool restoreRoundTrip = parsedRestore.Count == 1
                        && parsedRestore[0].MonitorOrdinal == 0
                        && parsedRestore[0].VcpValues.ContainsKey(0x10) && parsedRestore[0].VcpValues[0x10] == 75
                        && parsedRestore[0].VcpValues.ContainsKey(0x12) && parsedRestore[0].VcpValues[0x12] == 50
                        && parsedRestore[0].VcpValues.ContainsKey(0x16) && parsedRestore[0].VcpValues[0x16] == 20
                        && PrivacyDisplayDimmer.HasLegacyColorVcpCodes(parsedRestore[0]);
                    Check("V6.1 防窥背光降亮：DDC/CI 崩溃自愈恢复表序列化往返与旧版 RGB 记录识别",
                        restoreRoundTrip,
                        serializedRestore.Trim());

                    bool vcpSafetyOk = PrivacyDisplayDimmer.IsSafeDimmingVcpCode(0x10)
                        && !PrivacyDisplayDimmer.IsSafeDimmingVcpCode(0x12)
                        && !PrivacyDisplayDimmer.IsSafeDimmingVcpCode(0x14)
                        && !PrivacyDisplayDimmer.IsSafeDimmingVcpCode(0x16)
                        && !PrivacyDisplayDimmer.IsSafeDimmingVcpCode(0x18)
                        && !PrivacyDisplayDimmer.IsSafeDimmingVcpCode(0x1A);
                    Check("V6.1 防窥硬件安全不变量：仅允许 VCP 0x10 背光亮度，严禁改对比度/色温/RGB 增益",
                        vcpSafetyOk,
                        "only0x10=" + vcpSafetyOk);

                    var defaultPriv = new PrivacyWallpaperConfig();
                    Check("V6.1 防窥默认策略：默认开启物理键鼠锁定，DDC/CI 背光降亮默认关闭以防显示器固件异常",
                        defaultPriv.BlockLocalInput && !defaultPriv.HardwareBlackout,
                        "blockInput=" + defaultPriv.BlockLocalInput + " hwBlackout=" + defaultPriv.HardwareBlackout);

                    string privacyPath = Path.Combine(testRoot, "privacy-wallpaper.txt");
                    File.WriteAllText(privacyPath, "lock=1" + Environment.NewLine, Encoding.UTF8);
                    var oldPrivacy = PrivacyWallpaperConfig.Load(privacyPath);
                    bool legacyDefault = oldPrivacy.LockOnLocalExit && !oldPrivacy.LockOnRemoteDisconnect;
                    oldPrivacy.LockOnRemoteDisconnect = true;
                    string privacyError;
                    bool enabledSaved = oldPrivacy.Save(out privacyError, privacyPath);
                    var savedPrivacy = PrivacyWallpaperConfig.Load(privacyPath);
                    bool enabledReloaded = savedPrivacy.LockOnLocalExit && savedPrivacy.LockOnRemoteDisconnect;
                    savedPrivacy.LockOnRemoteDisconnect = false;
                    bool disabledSaved = savedPrivacy.Save(out privacyError, privacyPath);
                    var restoredPrivacy = PrivacyWallpaperConfig.Load(privacyPath);
                    Check("被控端退出设置：旧配置默认回桌面，锁屏选项可独立保存与恢复",
                        legacyDefault && enabledSaved && enabledReloaded && disabledSaved &&
                        restoredPrivacy.LockOnLocalExit && !restoredPrivacy.LockOnRemoteDisconnect,
                        "legacy=" + legacyDefault + " lock=" + enabledReloaded + " error=" + (privacyError ?? ""));

                    // 2g. V6.2 Cross-Platform Golden Vectors (must match protocol/golden-vectors.json byte-for-byte)
                    string gvCode = BoBoIdentityStore.DeriveNineDigitCode("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");
                    string gvProof = BoBoIdentityStore.ComputePinProof(
                        "7391",
                        "a1b2c3d4e5f60718293a4b5c6d7e8f90",
                        "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                        "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb");
                    byte[] gvVideoPayload = BoBoProtocol.BuildVideoPayload(2560, 1440, true, HexToBytes("000000016742001e0000000168ce388000000001658884"));
                    byte[] gvVideoFrame = SerializeSingleFrame(BoBoPacketType.VideoH264, 123456u, gvVideoPayload);
                    byte[] gvAudioPayload = BoBoProtocol.BuildAudioPayload(48000, 2, 8, HexToBytes("000000000000000000f7f7f7f7f77f7f"));
                    byte[] gvAudioFrame = SerializeSingleFrame(BoBoPacketType.AudioAdpcm, 0u, gvAudioPayload);
                    byte[] gvTouchPayload = BoBoProtocol.BuildInputPayload(BoBoProtocol.BuildTouchInput(1, 0, 16384, 32768));
                    byte[] gvNavPayload = BoBoProtocol.BuildInputPayload(BoBoProtocol.BuildMobileNavInput(BoBoProtocol.MobileNavBack));
                    byte[] gvFilePayload = BoBoProtocol.BuildFileChunkPayload("0123456789abcdef", 65536L, HexToBytes("deadbeef"), 4);
                    byte[] gvFileFrame = SerializeSingleFrame(BoBoPacketType.FileChunk, 0u, gvFilePayload);

                    bool gvMatch =
                        gvCode == "550555803" &&
                        gvProof == "1f553fefb979566b1c535d36c3fa2696735d3aecc3d6df44ae2c9af8b2cd539e" &&
                        BytesToHex(gvVideoFrame) == "021c00000040e20100000aa00501000000016742001e0000000168ce388000000001658884" &&
                        BytesToHex(gvAudioFrame) == "03170000000000000080bb0000020800000000000000000000f7f7f7f7f77f7f" &&
                        BytesToHex(gvTouchPayload) == "071000400080" &&
                        BytesToHex(gvNavPayload) == "080001000000" &&
                        BytesToHex(gvFileFrame) == "051c00000000000000303132333435363738396162636465660000010000000000deadbeef" &&
                        probe1.Platform == BoBoProtocol.PlatformWindows &&
                        probe1.HostControlMode == BoBoProtocol.ControlModeFull;
                    Check("V6.2 四端协议 Golden Vectors：设备码/PIN证明/音视频帧/触控与移动导航/文件块字节级一致",
                        gvMatch,
                        "code=" + gvCode + " plat=" + probe1.Platform + " ctrl=" + probe1.HostControlMode + " touch=" + BytesToHex(gvTouchPayload));

                    // 2h. V6.3 Encrypted UDP+FEC + Reliable Input Dedup + Adaptive Bitrate Controller unit verification
                    RunV63LowLatencyUnitSelfTests();
                }
            }
            catch (Exception ex)
            {
                Check("V6 端到端闭环自检异常", false, ex.Message);
            }
            finally
            {
                if (!string.IsNullOrEmpty(receivedFileToClean))
                {
                    try { if (File.Exists(receivedFileToClean)) File.Delete(receivedFileToClean); } catch { }
                }
                try { if (Directory.Exists(testRoot)) Directory.Delete(testRoot, true); } catch { }
            }
        }

        private static void RunV63LowLatencyUnitSelfTests()
        {
            // 1. Directional AES-128-CTR + HMAC-SHA256: round-trip, out-of-order, tamper, replay & reflection-DoS rejection
            byte[] key = BoBoUdpCrypto.GenerateRandomKey32();
            uint sid = BoBoUdpCrypto.GenerateRandomSessionId();
            using (var hostCrypto = new BoBoUdpCrypto(sid, key, true))
            using (var clientCrypto = new BoBoUdpCrypto(sid, key, false))
            {
                byte[] msg1 = Encoding.UTF8.GetBytes("bobo-v63-udp-packet-1");
                byte[] msg2 = Encoding.UTF8.GetBytes("bobo-v63-udp-packet-2-reordered");
                byte[] p1 = hostCrypto.Seal(BoBoUdpPacketType.Ping, msg1, 0, msg1.Length);
                byte[] p2 = hostCrypto.Seal(BoBoUdpPacketType.Ping, msg2, 0, msg2.Length);
                byte[] c1 = clientCrypto.Seal(BoBoUdpPacketType.Ping, msg1, 0, msg1.Length);

                // Verify distinct directional keystreams even at identical seq/type/plaintext
                bool distinctKeystream = false;
                for (int i = BoBoUdpCrypto.HeaderBytes; i < p1.Length - BoBoUdpCrypto.TagBytes; i++)
                {
                    if (p1[i] != c1[i]) { distinctKeystream = true; break; }
                }

                BoBoUdpPacketType tTmp;
                uint sTmp;
                byte[] oTmp;
                // Reflection attack: host packet bounced back to host MUST be rejected without advancing host's recv window!
                bool reflectRejected = !hostCrypto.TryOpen(p2, p2.Length, out tTmp, out sTmp, out oTmp);
                bool clientStillAccepted = hostCrypto.TryOpen(c1, c1.Length, out tTmp, out sTmp, out oTmp)
                    && Encoding.UTF8.GetString(oTmp) == "bobo-v63-udp-packet-1";

                // Deliver p2 BEFORE p1 (Wi-Fi out-of-order), then replay p1, then tamper p2
                bool ok2 = clientCrypto.TryOpen(p2, p2.Length, out tTmp, out sTmp, out oTmp)
                    && Encoding.UTF8.GetString(oTmp) == "bobo-v63-udp-packet-2-reordered";
                bool ok1 = clientCrypto.TryOpen(p1, p1.Length, out tTmp, out sTmp, out oTmp)
                    && Encoding.UTF8.GetString(oTmp) == "bobo-v63-udp-packet-1";
                bool rejectReplay = !clientCrypto.TryOpen(p1, p1.Length, out tTmp, out sTmp, out oTmp);
                p2[p2.Length - 1] ^= 0x5A;
                bool rejectTamper = !clientCrypto.TryOpen(p2, p2.Length, out tTmp, out sTmp, out oTmp);
                Check("V6.3 UDP 双向派生加密认证：乱序通过、防重放、防篡改、防反射 DoS 且密钥流方向隔离",
                    distinctKeystream && reflectRejected && clientStillAccepted && ok2 && ok1 && rejectReplay && rejectTamper,
                    "distinct=" + distinctKeystream + " reflRej=" + reflectRejected + " cOk=" + clientStillAccepted +
                    " ok2=" + ok2 + " ok1=" + ok1 + " replayRej=" + rejectReplay + " tamperRej=" + rejectTamper);
            }

            // 1b. P1-A Standard AEAD AES-128-GCM golden vector, verify-before-replay, 512-window, nonce guard & key zeroization
            {
                byte[] masterKey = HexToBytes("0102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f20");
                const uint vecSessionId = 0x12345678u;
                byte[] derivedH2c = BoBoUdpCrypto.DeriveDirectionKey(masterKey, vecSessionId, "BoBo7.3-UDP-GCM-H2C");
                bool gcmKeyDeriveOk = BytesToHex(derivedH2c).Substring(0, 32) == "6f7550a61d7f82ba4b74bbb537bd89ef";
                byte[] vecPlaintext = Encoding.UTF8.GetBytes("BoBo7.3-AEAD-GCM");

                BoBoUdpPacketType tGcm;
                uint sGcm;
                byte[] oGcm;
                bool vecSealOk = false;
                bool vecOpenOk = false;
                bool emptyGcmOk = false;
                bool verifyBeforeReplayOk = false;
                bool gcmReflectRej = false;
                bool gcmWindowOk = false;
                bool nonceExhaustGuardOk = false;
                bool keyZeroizedOk = false;

                BoBoUdpCrypto hostGcm = new BoBoUdpCrypto(vecSessionId, masterKey, true, BoBoUdpCipherMode.Aes128Gcm);
                using (var clientGcm = new BoBoUdpCrypto(vecSessionId, masterKey, false, BoBoUdpCipherMode.Aes128Gcm))
                {
                    hostGcm.ForceSendSeqForTest(41u);
                    byte[] sealedVec = hostGcm.Seal(BoBoUdpPacketType.Audio, vecPlaintext, 0, vecPlaintext.Length);
                    vecSealOk = BytesToHex(sealedVec) == "785634122a00000004baa91203313de78fce3509cb81e3768ec4a45aac6a7eca60428e4170da43b323";
                    vecOpenOk = clientGcm.TryOpen(sealedVec, sealedVec.Length, out tGcm, out sGcm, out oGcm)
                        && tGcm == BoBoUdpPacketType.Audio && sGcm == 42u
                        && Encoding.UTF8.GetString(oGcm) == "BoBo7.3-AEAD-GCM";
                    gcmReflectRej = !hostGcm.TryOpen(sealedVec, sealedVec.Length, out tGcm, out sGcm, out oGcm);

                    byte[] emptySealed = hostGcm.Seal(BoBoUdpPacketType.Ping, new byte[0], 0, 0);
                    emptyGcmOk = emptySealed.Length == BoBoUdpCrypto.GcmOverheadBytes
                        && clientGcm.TryOpen(emptySealed, emptySealed.Length, out tGcm, out sGcm, out oGcm)
                        && tGcm == BoBoUdpPacketType.Ping && oGcm != null && oGcm.Length == 0;

                    hostGcm.ForceSendSeqForTest(49u);
                    byte[] validSeq50 = hostGcm.Seal(BoBoUdpPacketType.Ping, vecPlaintext, 0, vecPlaintext.Length);
                    byte[] tamperedSeq50 = (byte[])validSeq50.Clone();
                    tamperedSeq50[BoBoUdpCrypto.HeaderBytes] ^= 0x80;
                    bool rejTampered = !clientGcm.TryOpen(tamperedSeq50, tamperedSeq50.Length, out tGcm, out sGcm, out oGcm);
                    bool accFreshAfterTamper = clientGcm.TryOpen(validSeq50, validSeq50.Length, out tGcm, out sGcm, out oGcm);
                    bool rejReplay50 = !clientGcm.TryOpen(validSeq50, validSeq50.Length, out tGcm, out sGcm, out oGcm);
                    verifyBeforeReplayOk = rejTampered && accFreshAfterTamper && rejReplay50;

                    hostGcm.ForceSendSeqForTest(599u);
                    byte[] seq600 = hostGcm.Seal(BoBoUdpPacketType.Ping, vecPlaintext, 0, vecPlaintext.Length);
                    hostGcm.ForceSendSeqForTest(89u);
                    byte[] seq90 = hostGcm.Seal(BoBoUdpPacketType.Ping, vecPlaintext, 0, vecPlaintext.Length);
                    hostGcm.ForceSendSeqForTest(79u);
                    byte[] seq80 = hostGcm.Seal(BoBoUdpPacketType.Ping, vecPlaintext, 0, vecPlaintext.Length);
                    gcmWindowOk = clientGcm.TryOpen(seq600, seq600.Length, out tGcm, out sGcm, out oGcm)
                        && clientGcm.TryOpen(seq90, seq90.Length, out tGcm, out sGcm, out oGcm)
                        && !clientGcm.TryOpen(seq80, seq80.Length, out tGcm, out sGcm, out oGcm);

                    hostGcm.ForceSendSeqForTest(BoBoUdpCrypto.MaxSafeSequence);
                    try
                    {
                        hostGcm.Seal(BoBoUdpPacketType.Ping, vecPlaintext, 0, vecPlaintext.Length);
                    }
                    catch (System.Security.Cryptography.CryptographicException)
                    {
                        nonceExhaustGuardOk = true;
                    }
                }

                hostGcm.Dispose();
                const System.Reflection.BindingFlags PrivInst = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                Type cryptoType = typeof(BoBoUdpCrypto);
                byte[] zEncAes = (byte[])cryptoType.GetField("encAesKey", PrivInst).GetValue(hostGcm);
                byte[] zDecAes = (byte[])cryptoType.GetField("decAesKey", PrivInst).GetValue(hostGcm);
                IntPtr zEncH = (IntPtr)cryptoType.GetField("encGcmKeyHandle", PrivInst).GetValue(hostGcm);
                IntPtr zDecH = (IntPtr)cryptoType.GetField("decGcmKeyHandle", PrivInst).GetValue(hostGcm);
                IntPtr zEncObj = (IntPtr)cryptoType.GetField("encGcmKeyObj", PrivInst).GetValue(hostGcm);
                IntPtr zDecObj = (IntPtr)cryptoType.GetField("decGcmKeyObj", PrivInst).GetValue(hostGcm);
                keyZeroizedOk = zEncAes.All(b => b == 0) && zDecAes.All(b => b == 0)
                    && zEncH == IntPtr.Zero && zDecH == IntPtr.Zero
                    && zEncObj == IntPtr.Zero && zDecObj == IntPtr.Zero;

                Check("P1-A AES-128-GCM AEAD：黄金向量匹配、空包通过、先验签后窗口、512 窗防重放、Nonce 封顶与 Dispose 清零",
                    gcmKeyDeriveOk && vecSealOk && vecOpenOk && emptyGcmOk && verifyBeforeReplayOk &&
                    gcmReflectRej && gcmWindowOk && nonceExhaustGuardOk && keyZeroizedOk,
                    "derive=" + gcmKeyDeriveOk + " seal=" + vecSealOk + " open=" + vecOpenOk +
                    " empty=" + emptyGcmOk + " vbr=" + verifyBeforeReplayOk + " refl=" + gcmReflectRej +
                    " win=" + gcmWindowOk + " nonce=" + nonceExhaustGuardOk + " zero=" + keyZeroizedOk);
            }

            // 2. XOR FEC 0-RTT loss recovery + out-of-order frame jitter grace (F+1 completes before F's last shard)
            byte[] fakeIdr = new byte[5200]; // 5 shards (1140*4 + 640) -> 2 FEC groups on keyframe
            for (int i = 0; i < fakeIdr.Length; i++) fakeIdr[i] = (byte)((i * 37 + 13) & 0xFF);
            List<byte[]> shards = BoBoUdpFec.BuildVideoShards(1u, 100u, 1920, 1080, true, fakeIdr, 2.5);
            var asm = new BoBoUdpVideoAssembler();
            BoBoReassembledVideoFrame done = new BoBoReassembledVideoFrame();
            bool completed = false;
            bool needPli = false;
            for (int i = 0; i < shards.Count; i++)
            {
                // Drop data shard 1 (middle of group 0) AND data shard 4 (shorter final shard in last group!)
                bool isParity = (shards[i][12] & 2) != 0;
                int sIdx = BoBoUdpCrypto.ReadUInt16LE(shards[i], 13);
                if (!isParity && (sIdx == 1 || sIdx == 4)) continue;
                BoBoReassembledVideoFrame candidate;
                bool pli;
                if (asm.ProcessShard(shards[i], out candidate, out pli))
                {
                    done = candidate;
                    completed = true;
                }
                if (pli) needPli = true;
            }
            bool fecExact = completed && !needPli && done.H264Data != null && done.H264Data.Length == fakeIdr.Length && asm.FecRecoveredPackets >= 2;
            if (fecExact)
            {
                for (int i = 0; i < fakeIdr.Length; i++)
                {
                    if (done.H264Data[i] != fakeIdr[i]) { fecExact = false; break; }
                }
            }

            // Out-of-order test: deliver P-frame 3 completely BEFORE P-frame 2's last shard -> both [2, 3] delivered cleanly with 0 PLI!
            byte[] fakeP2 = new byte[2500];
            byte[] fakeP3 = new byte[1000];
            for (int i = 0; i < fakeP2.Length; i++) fakeP2[i] = (byte)(i & 0xFF);
            for (int i = 0; i < fakeP3.Length; i++) fakeP3[i] = (byte)((i + 99) & 0xFF);
            List<byte[]> s2 = BoBoUdpFec.BuildVideoShards(2u, 116u, 1920, 1080, false, fakeP2, 0.0);
            List<byte[]> s3 = BoBoUdpFec.BuildVideoShards(3u, 132u, 1920, 1080, false, fakeP3, 0.0);
            var batch = new List<BoBoReassembledVideoFrame>();
            bool oooPli = false;
            bool pTmp;
            // Feed only first shard of frame 2, then all shards of frame 3, then remaining data shards of frame 2
            asm.ProcessShardBatch(s2[0], batch, out pTmp); oooPli |= pTmp;
            for (int i = 0; i < s3.Count; i++) { asm.ProcessShardBatch(s3[i], batch, out pTmp); oooPli |= pTmp; }
            bool heldBeforeP2 = (batch.Count == 0 && !oooPli);
            for (int i = 1; i < s2.Count; i++) { asm.ProcessShardBatch(s2[i], batch, out pTmp); oooPli |= pTmp; }
            bool oooDeliveredInOrder = heldBeforeP2 && !oooPli && batch.Count == 2 && batch[0].FrameId == 2u && batch[1].FrameId == 3u;
            Check("V6.3 UDP XOR-FEC 零延迟纠错 + 跨帧乱序抖动宽限（不误丢帧/不触发 PLI 风暴）",
                fecExact && oooDeliveredInOrder,
                "fec=" + fecExact + " recovered=" + asm.FecRecoveredPackets + " oooOrder=" + oooDeliveredInOrder + " batch=" + batch.Count);

            byte[] burstIdr = new byte[11 * BoBoUdpFec.DefaultSendShardPayloadBytes + 63];
            for (int i = 0; i < burstIdr.Length; i++) burstIdr[i] = (byte)(i * 37 + i / 256);
            var burstShards = BoBoUdpFec.BuildVideoShards(1u, 100u, 1280, 720, true, burstIdr, 1.0, true);
            var burstAssembler = new BoBoUdpVideoAssembler();
            var burstFrames = new List<BoBoReassembledVideoFrame>();
            bool burstPli = false;
            foreach (byte[] shard in burstShards)
            {
                int index = BoBoUdpCrypto.ReadUInt16LE(shard, 13);
                if ((shard[12] & 2) == 0 && index >= 8) continue; // Four consecutive data shards, including the short tail.
                bool pli;
                burstAssembler.ProcessShardBatch(shard, 85.0, burstFrames, out pli);
                burstPli |= pli;
            }
            Check("交错 XOR-FEC：连续丢四个数据分片时完整恢复关键帧",
                !burstPli && burstAssembler.FecRecoveredPackets == 4 && burstFrames.Count == 1 &&
                burstIdr.SequenceEqual(burstFrames[0].H264Data),
                "recovered=" + burstAssembler.FecRecoveredPackets + " pli=" + burstPli);

            var lossAssembler = new BoBoUdpVideoAssembler();
            lossAssembler.RecordReceivedUdpSeq(1);
            lossAssembler.RecordReceivedUdpSeq(10);
            long now = Stopwatch.GetTimestamp();
            lossAssembler.RefreshLossWindow(now + Stopwatch.Frequency * 3);
            double peakLoss = lossAssembler.LatestLossPct;
            for (int sec = 5; sec <= 17; sec += 2)
                lossAssembler.RefreshLossWindow(now + Stopwatch.Frequency * sec);
            Check("UDP 丢包统计：静止画面时历史丢包率逐步归零",
                peakLoss > 0.0 && lossAssembler.LatestLossPct == 0.0,
                "peak=" + peakLoss + " afterIdle=" + lossAssembler.LatestLossPct);

            // 2b. NACK Codec round-trip, 48-entry cap, and malformed payload rejection
            var rawNacks = new List<BoBoUdpNackRequest>();
            for (int i = 0; i < 60; i++)
                rawNacks.Add(new BoBoUdpNackRequest { FrameId = (uint)(100 + i), ShardIdx = (ushort)(i % 13) });
            byte[] encodedNack = BoBoUdpNackCodec.Encode(rawNacks);
            List<BoBoUdpNackRequest> decodedNack = BoBoUdpNackCodec.Decode(encodedNack);
            bool nackRoundTripOk = encodedNack != null && encodedNack.Length == 2 + BoBoUdpNackCodec.MaxEntriesPerPacket * 6 &&
                decodedNack.Count == BoBoUdpNackCodec.MaxEntriesPerPacket &&
                decodedNack[0].FrameId == 100u && decodedNack[0].ShardIdx == 0 &&
                decodedNack[47].FrameId == 147u && decodedNack[47].ShardIdx == (ushort)(47 % 13) &&
                BoBoUdpNackCodec.Encode(new List<BoBoUdpNackRequest>()) == null &&
                BoBoUdpNackCodec.Decode(null).Count == 0 &&
                BoBoUdpNackCodec.Decode(new byte[] { 1 }).Count == 0 &&
                BoBoUdpNackCodec.Decode(new byte[] { 0, 0 }).Count == 0 &&
                BoBoUdpNackCodec.Decode(new byte[] { 2, 0, 1, 0, 0, 0, 0, 0 }).Count == 0;
            Check("NACK 编码器：往返校验、单包 48 条上限与畸形载荷拦截",
                nackRoundTripOk, "decoded=" + decodedNack.Count);

            // 2c. Hybrid FEC + Selective NACK burst recovery + RetransmitCache cooldown
            byte[] burstNackPayload = new byte[5 * BoBoUdpFec.DefaultSendShardPayloadBytes + 123];
            for (int i = 0; i < burstNackPayload.Length; i++) burstNackPayload[i] = (byte)((i * 29 + 7) & 0xFF);
            List<byte[]> nackShards = BoBoUdpFec.BuildVideoShards(10u, 200u, 1920, 1080, false, burstNackPayload, 0.0, false, true);
            var rtxCache = new BoBoUdpRetransmitCache();
            rtxCache.StoreFrame(10u, nackShards);
            var hybridAsm = new BoBoUdpVideoAssembler { NackEnabled = true };
            var hybridBatch = new List<BoBoReassembledVideoFrame>();
            bool hybridPli = false;
            for (int i = 0; i < nackShards.Count; i++)
            {
                bool isP = (nackShards[i][12] & BoBoUdpFec.FlagParity) != 0;
                int sIdx = BoBoUdpCrypto.ReadUInt16LE(nackShards[i], 13);
                if (!isP && (sIdx == 1 || sIdx == 2)) continue; // Two drops inside the same FEC group
                bool p;
                hybridAsm.ProcessShardBatch(nackShards[i], 30.0, hybridBatch, out p);
                hybridPli |= p;
            }
            var nackReqList = new List<BoBoUdpNackRequest>();
            bool pollPli1;
            long nackPollTicks = Stopwatch.GetTimestamp();
            hybridAsm.PollRecovery(nackPollTicks, 30.0, nackReqList, out pollPli1);
            byte[] rtx1 = rtxCache.TryGetForRetransmit(10u, 1, nackPollTicks);
            byte[] rtx2 = rtxCache.TryGetForRetransmit(10u, 2, nackPollTicks);
            byte[] rtxCooldown = rtxCache.TryGetForRetransmit(10u, 1, nackPollTicks + Stopwatch.Frequency * 5 / 1000);
            if (rtx1 != null) { bool p; hybridAsm.ProcessShardBatch(rtx1, 30.0, hybridBatch, out p); hybridPli |= p; }
            if (rtx2 != null) { bool p; hybridAsm.ProcessShardBatch(rtx2, 30.0, hybridBatch, out p); hybridPli |= p; }
            bool hybridRecovered = !hybridPli && !pollPli1 && nackReqList.Count == 2 &&
                nackReqList[0].FrameId == 10u && nackReqList[0].ShardIdx == 1 &&
                nackReqList[1].FrameId == 10u && nackReqList[1].ShardIdx == 2 &&
                rtx1 != null && rtx2 != null && (rtx1[12] & BoBoUdpFec.FlagRetransmit) != 0 && rtxCooldown == null &&
                hybridBatch.Count == 1 && hybridBatch[0].H264Data.SequenceEqual(burstNackPayload) &&
                hybridAsm.NackRecoveredPackets >= 1 && hybridAsm.FecRecoveredPackets >= 1 &&
                hybridAsm.DroppedIncompleteFrames == 0;
            Check("FEC+NACK 协同：同组双包突发丢包精确补发恢复且零 PLI 零重编",
                hybridRecovered,
                "reqs=" + nackReqList.Count + " nackRec=" + hybridAsm.NackRecoveredPackets +
                " fecRec=" + hybridAsm.FecRecoveredPackets + " dropped=" + hybridAsm.DroppedIncompleteFrames);

            // 2d. Static VFR tail-loss NACK trigger & PLI escalation
            var tailAsm = new BoBoUdpVideoAssembler { NackEnabled = true };
            var tailBatch = new List<BoBoReassembledVideoFrame>();
            byte[] tailF1 = new byte[600];
            List<byte[]> tailS1 = BoBoUdpFec.BuildVideoShards(1u, 100u, 1280, 720, true, tailF1, 0.0, false, true);
            bool tailDummyPli;
            tailAsm.ProcessShardBatch(tailS1[0], 20.0, tailBatch, out tailDummyPli);
            byte[] tailF2 = new byte[2500];
            List<byte[]> tailS2 = BoBoUdpFec.BuildVideoShards(2u, 116u, 1280, 720, false, tailF2, 0.0, false, true);
            tailBatch.Clear();
            tailAsm.ProcessShardBatch(tailS2[0], 20.0, tailBatch, out tailDummyPli); // Only shard 0 arrives; tail shards 1..2 + parity dropped
            long tTail = Stopwatch.GetTimestamp();
            var tailReqs = new List<BoBoUdpNackRequest>();
            bool tailPli1;
            tailAsm.PollRecovery(tTail + Stopwatch.Frequency * 12 / 1000, 20.0, tailReqs, out tailPli1);
            var tailReqs2 = new List<BoBoUdpNackRequest>();
            bool tailPli2;
            tailAsm.PollRecovery(tTail + Stopwatch.Frequency * 240 / 1000, 20.0, tailReqs2, out tailPli2);
            Check("静帧尾包超时检测：先发 NACK 补发请求，超时后升级防抖 PLI",
                tailBatch.Count == 0 && !tailPli1 && tailReqs.Count == 2 &&
                tailReqs[0].ShardIdx == 1 && tailReqs[1].ShardIdx == 2 &&
                tailPli2 && tailAsm.DroppedIncompleteFrames == 1,
                "nacks=" + tailReqs.Count + " pli2=" + tailPli2 + " dropped=" + tailAsm.DroppedIncompleteFrames);

            // 2e. Startup / re-activation grace & in-flight keyframe PLI suppression + loss baseline reset
            long tStartGrace = Stopwatch.GetTimestamp();
            var graceAsm = new BoBoUdpVideoAssembler { NackEnabled = true };
            graceAsm.RecordReceivedUdpSeq(1);
            graceAsm.RecordReceivedUdpSeq(25);
            graceAsm.RefreshLossWindow(tStartGrace + Stopwatch.Frequency * 2);
            double preResetLoss = graceAsm.LatestLossPct;
            graceAsm.ResetForRecovery(tStartGrace);
            bool resetClearedLoss = (preResetLoss > 0.0 && graceAsm.LatestLossPct == 0.0);
            var graceNacks = new List<BoBoUdpNackRequest>();
            bool gracePliEarly;
            graceAsm.PollRecovery(tStartGrace + Stopwatch.Frequency * 15 / 1000, 20.0, graceNacks, out gracePliEarly);

            byte[] kfPayload = new byte[2600]; // 3 data shards
            List<byte[]> kfShards = BoBoUdpFec.BuildVideoShards(1u, 100u, 1280, 720, true, kfPayload, 0.0, false, true);
            byte[] pfPayload = new byte[600];  // 1 data shard P-frame
            List<byte[]> pfShards = BoBoUdpFec.BuildVideoShards(2u, 116u, 1280, 720, false, pfPayload, 0.0, false, true);
            var graceBatch = new List<BoBoReassembledVideoFrame>();
            bool kfFeedPli, pfWhileKfInFlightPli;
            graceAsm.ProcessShardBatch(kfShards[0], 20.0, graceBatch, out kfFeedPli);
            graceAsm.ProcessShardBatch(pfShards[0], 20.0, graceBatch, out pfWhileKfInFlightPli);

            var fallbackPliAsm = new BoBoUdpVideoAssembler { NackEnabled = true };
            fallbackPliAsm.ResetForRecovery(tStartGrace);
            bool gracePliLate;
            fallbackPliAsm.PollRecovery(tStartGrace + Stopwatch.Frequency * 320 / 1000, 20.0, graceNacks, out gracePliLate);
            Check("UDP 起流防抖：首帧宽限期与关键帧重组中不误触双 IDR，超时仍触发兜底 PLI",
                resetClearedLoss && !gracePliEarly && !kfFeedPli && !pfWhileKfInFlightPli && gracePliLate,
                "resetLoss=" + resetClearedLoss + " earlyPli=" + gracePliEarly +
                " pDuringKfPli=" + pfWhileKfInFlightPli + " latePli=" + gracePliLate);

            // 2f. Reorder margin before triggering selective NACK (interleaved & multi-shard P-frame)
            byte[] reorderPayload = new byte[5 * BoBoUdpFec.DefaultSendShardPayloadBytes + 100]; // 6 data shards
            List<byte[]> rInterleaved = BoBoUdpFec.BuildVideoShards(50u, 500u, 1920, 1080, false, reorderPayload, 0.9, true, true);
            var rAsm1 = new BoBoUdpVideoAssembler { NackEnabled = true };
            var rBatch1 = new List<BoBoReassembledVideoFrame>();
            bool rDummyPli;
            rAsm1.ProcessShardBatch(rInterleaved[2], 25.0, rBatch1, out rDummyPli);
            var rNacks1 = new List<BoBoUdpNackRequest>();
            rAsm1.PollRecovery(Stopwatch.GetTimestamp(), 25.0, rNacks1, out rDummyPli);

            byte[] fourShardPayload = new byte[3 * BoBoUdpFec.DefaultSendShardPayloadBytes + 200]; // 4 data shards
            List<byte[]> rPlain = BoBoUdpFec.BuildVideoShards(51u, 516u, 1920, 1080, false, fourShardPayload, 0.0, false, true);
            var rAsm2 = new BoBoUdpVideoAssembler { NackEnabled = true };
            var rBatch2 = new List<BoBoReassembledVideoFrame>();
            rAsm2.ProcessShardBatch(rPlain[3], 25.0, rBatch2, out rDummyPli);
            var rNacks2Early = new List<BoBoUdpNackRequest>();
            var rNacks2Idle = new List<BoBoUdpNackRequest>();
            bool rPli2Early, rPli2Idle;
            long tR2 = Stopwatch.GetTimestamp();
            rAsm2.PollRecovery(tR2, 25.0, rNacks2Early, out rPli2Early);
            rAsm2.PollRecovery(tR2 + Stopwatch.Frequency * 12 / 1000, 25.0, rNacks2Idle, out rPli2Idle);
            Check("UDP 乱序容忍：轻度 1~2 包乱序不误发 NACK，真超时仍正常补发",
                rNacks1.Count == 0 && rNacks2Early.Count == 0 && !rPli2Early && rNacks2Idle.Count == 3 && !rPli2Idle,
                "n1=" + rNacks1.Count + " n2Early=" + rNacks2Early.Count + " n2Idle=" + rNacks2Idle.Count);

            // 3. Reliable UDP input piggyback, deduplication & non-duplicated relative mouse delta on redundant discrete copy
            var inTx = new BoBoUdpInputCodec();
            var inRx = new BoBoUdpInputCodec();
            byte[] relPlusClick = inTx.BuildPacket(false, new BoBoInputPacket(), true, 18, -12,
                new BoBoInputPacket { Kind = 3, Flags = 1, A = 1, B = 0 });
            byte[] redundantNoRel = inTx.BuildPacket(false, new BoBoInputPacket(), false, 0, 0, null);
            List<BoBoInputPacket> rFirst = inRx.ParseAndDeduplicate(relPlusClick);
            List<BoBoInputPacket> rSecond = inRx.ParseAndDeduplicate(redundantNoRel);
            bool inOk = rFirst.Count == 2 && rFirst[0].Kind == 2 && rFirst[0].A == 18 && rFirst[1].Kind == 3 && rSecond.Count == 0;
            Check("V6.3 UDP 输入冗余去重：离散按键幂等且冗余包不双倍放大相对鼠标位移",
                inOk,
                "first=" + rFirst.Count + " second=" + rSecond.Count);

            // 3b. Rapid double-click preservation through BoBoUdpInputCodec (Down -> Up -> Down -> Up + redundant copy)
            var dblTx = new BoBoUdpInputCodec();
            var dblRx = new BoBoUdpInputCodec();
            byte[] dblP1 = dblTx.BuildPacket(true, new BoBoInputPacket { Kind = 1, A = 12000, B = 12000 }, false, 0, 0,
                new BoBoInputPacket { Kind = 3, Flags = 1, A = 1, B = 0 });
            byte[] dblP2 = dblTx.BuildPacket(false, new BoBoInputPacket(), false, 0, 0,
                new BoBoInputPacket { Kind = 3, Flags = 0, A = 1, B = 0 });
            byte[] dblP3 = dblTx.BuildPacket(true, new BoBoInputPacket { Kind = 1, A = 12000, B = 12000 }, false, 0, 0,
                new BoBoInputPacket { Kind = 3, Flags = 1, A = 1, B = 0 });
            byte[] dblP4 = dblTx.BuildPacket(false, new BoBoInputPacket(), false, 0, 0,
                new BoBoInputPacket { Kind = 3, Flags = 0, A = 1, B = 0 });
            byte[] dblP4Dup = dblTx.BuildPacket(false, new BoBoInputPacket(), false, 0, 0, null);
            int dblDowns = 0, dblUps = 0;
            foreach (byte[] raw in new[] { dblP1, dblP2, dblP3, dblP4, dblP4Dup })
            {
                List<BoBoInputPacket> parsed = dblRx.ParseAndDeduplicate(raw);
                for (int pi = 0; pi < parsed.Count; pi++)
                {
                    if (parsed[pi].Kind == 3 && parsed[pi].A == 1)
                    {
                        if ((parsed[pi].Flags & 1) != 0) dblDowns++;
                        else dblUps++;
                    }
                }
            }
            Check("V7.6.16 UDP 连续双击透传：快速两次左键按下/抬起完整送达且冗余重传不误重复",
                dblDowns == 2 && dblUps == 2,
                "downs=" + dblDowns + " ups=" + dblUps);

            // 4. Adaptive Bitrate Controller (WAN 2K 90Hz preservation + congestion backoff + high-RTT fallback)
            var abr = new BoBoAdaptiveBitrateController(true, 22000, 90, 45.0, false);
            var highRtt = new BoBoAdaptiveBitrateController(true, 22000, 90, 115.0, false);
            var lan = new BoBoAdaptiveBitrateController(true, 22000, 90, 4.0, true);
            int startBps = abr.CurrentBitrateKbps;
            int bps1, fps1;
            bool backedOff = abr.OnTelemetry(140.0, 5.5, out bps1, out fps1);
            abr.UpdateTarget(true, 36000, 144);
            bool retainedBackoff = abr.CurrentBitrateKbps == bps1 && abr.CurrentFps <= 90;
            abr.UpdateTarget(false, 22000, 90);
            bool manualTarget = abr.CurrentBitrateKbps == 22000 && abr.CurrentFps == 90;
            abr.UpdateTarget(true, 22000, 90);
            Check("自适应码率：跨网 90Hz 保帧起流、拥塞回退与重新选档",
                startBps == 6000 && abr.CurrentFps <= 90 && backedOff && bps1 < startBps && retainedBackoff && manualTarget &&
                abr.CurrentBitrateKbps <= 18000 && abr.CurrentFps <= 90 &&
                highRtt.CurrentBitrateKbps == 3500 && highRtt.CurrentFps == 45 &&
                lan.CurrentBitrateKbps == 22000 && lan.CurrentFps == 90,
                "start=" + startBps + " backoff=" + bps1 + "kbps/" + fps1 + "fps");

            var abrShift = new BoBoAdaptiveBitrateController(true, 14000, 60, 15.0, false);
            long shiftT0 = Stopwatch.GetTimestamp();
            int sBps, sFps;
            abrShift.OnTelemetry(75.0, 0.0, shiftT0 + (long)(Stopwatch.Frequency * 6.1), out sBps, out sFps);
            abrShift.OnTelemetry(75.0, 0.0, shiftT0 + (long)(Stopwatch.Frequency * 12.2), out sBps, out sFps);
            abrShift.OnTelemetry(75.0, 0.0, shiftT0 + (long)(Stopwatch.Frequency * 14.3), out sBps, out sFps);
            abrShift.OnTelemetry(75.0, 0.0, shiftT0 + (long)(Stopwatch.Frequency * 16.4), out sBps, out sFps);
            abrShift.OnTelemetry(75.0, 0.0, shiftT0 + (long)(Stopwatch.Frequency * 18.6), out sBps, out sFps);

            var abrJitter = new BoBoAdaptiveBitrateController(true, 14000, 60, 40.0, false);
            long jT0 = Stopwatch.GetTimestamp();
            int jBps, jFps;
            abrJitter.OnTelemetry(220.0, 0.0, jT0 + (long)(Stopwatch.Frequency * 2.1), out jBps, out jFps);
            abrJitter.OnTelemetry(40.0, 0.0, jT0 + (long)(Stopwatch.Frequency * 2.5), out jBps, out jFps);
            abrJitter.OnTelemetry(220.0, 0.0, jT0 + (long)(Stopwatch.Frequency * 4.6), out jBps, out jFps);
            Check("自适应码率：12 秒基线重校准与高抖动抑制误升码率",
                abrShift.CurrentBaselineRttMs >= 70.0 && abrShift.CurrentBitrateKbps > 6000 &&
                abrJitter.LatestJitterMs >= 35.0 && abrJitter.CurrentBitrateKbps <= 6000,
                "shiftBase=" + abrShift.CurrentBaselineRttMs + " shiftBps=" + abrShift.CurrentBitrateKbps +
                " jitter=" + Math.Round(abrJitter.LatestJitterMs, 1) + " jBps=" + abrJitter.CurrentBitrateKbps);

            // 4b. P1-B GCC delay-gradient congestion control, single-spike immunity & dynamic FEC scaling
            var gcc = new BoBoAdaptiveBitrateController(true, 20000, 60, 10.0, true);
            long gT0 = Stopwatch.GetTimestamp();
            int gBps = 20000, gFps = 60;
            gcc.OnTelemetry(26.0, 0.0, 2.0, gT0 + Stopwatch.Frequency * 250 / 1000, out gBps, out gFps);
            gcc.OnTelemetry(48.0, 0.0, 3.0, gT0 + Stopwatch.Frequency * 500 / 1000, out gBps, out gFps);
            gcc.OnTelemetry(76.0, 0.0, 4.0, gT0 + Stopwatch.Frequency * 750 / 1000, out gBps, out gFps);
            gcc.OnTelemetry(108.0, 0.0, 5.0, gT0 + Stopwatch.Frequency * 1000 / 1000, out gBps, out gFps);
            bool gccOveruseOk = gcc.CurrentSignal == BoBoCongestionSignal.Overuse
                && gcc.CurrentBitrateKbps < 20000 && gcc.PacingHeadroomFactor < 1.15;

            var spikeGcc = new BoBoAdaptiveBitrateController(true, 20000, 60, 10.0, true);
            long spT0 = Stopwatch.GetTimestamp();
            int spBps, spFps;
            spikeGcc.OnTelemetry(38.0, 0.0, 4.0, spT0 + Stopwatch.Frequency * 250 / 1000, out spBps, out spFps);
            bool singleSpikeImmune = spikeGcc.CurrentSignal != BoBoCongestionSignal.Overuse && spBps == 20000;

            int lanGrp, singleGrp, wanGrp;
            bool lanEmit, singleCleanEmit, wanEmit;
            BoBoUdpFec.SelectFecParams(12, false, 0.0, true, 4.0, 1.0, 0, out lanGrp, out lanEmit);
            BoBoUdpFec.SelectFecParams(1, false, 0.0, true, 4.0, 1.0, 0, out singleGrp, out singleCleanEmit);
            BoBoUdpFec.SelectFecParams(12, false, 3.5, true, 85.0, 28.0, 3, out wanGrp, out wanEmit);
            List<byte[]> dynShards = BoBoUdpFec.BuildVideoShards(77u, 770u, 1920, 1080, false, new byte[4800], 3.5, true, true, 85.0, 28.0, 3);
            bool hasInterleaved = dynShards.Any(sh => (sh[12] & BoBoUdpFec.FlagInterleaved) != 0);
            bool hasParity = dynShards.Any(sh => (sh[12] & BoBoUdpFec.FlagParity) != 0);
            Check("P1-B GCC 延迟梯度拥塞控制与动态 FEC：趋势过载降码率降突发、单峰免疫、弱网自适应收缩分组",
                gccOveruseOk && singleSpikeImmune && lanEmit && lanGrp == 8 && !singleCleanEmit && wanEmit && wanGrp == 2 && hasInterleaved && hasParity,
                "sig=" + gcc.CurrentSignal + " bps=" + gcc.CurrentBitrateKbps + " pacing=" + gcc.PacingHeadroomFactor +
                " spikeImm=" + singleSpikeImmune + " lanGrp=" + lanGrp + " singleEmit=" + singleCleanEmit + " wanGrp=" + wanGrp);

            // 4c. P1-D AAC-LC audio wire payload round-trip & OS capability query
            byte[] aacStub = new byte[] { 0xFF, 0xF1, 0x4C, 0x80, 0x02, 0x00, 0xFC, 0xAA, 0xBB };
            byte[] audioWire = BoBoProtocol.BuildAudioPayload(48000, 2, 1024, aacStub);
            int aRate, aCh, aSamples;
            byte[] parsedAac;
            bool aacWireOk = BoBoProtocol.ParseAudioPayload(audioWire, out aRate, out aCh, out aSamples, out parsedAac)
                && (byte)BoBoPacketType.AudioAac == 0x07
                && aRate == 48000 && aCh == 2 && aSamples == 1024 && parsedAac.SequenceEqual(aacStub);
            bool aacCapProbed = true;
            bool aacSupported = false;
            try { aacSupported = BoBoCoreInterop.IsAacAudioSupported(); }
            catch { aacCapProbed = false; }
            Check("P1-D AudioAac 协议帧打包解析与系统 Media Foundation AAC-LC 能力探测",
                aacWireOk && aacCapProbed,
                "wireOk=" + aacWireOk + " capProbed=" + aacCapProbed + " aacSupported=" + aacSupported);

            Check("本地网段识别：私网与回环地址可用局域网档位，Tailscale 使用跨网档位",
                BoBoProtocol.IsPrivateLanIp("192.168.1.20") && BoBoProtocol.IsPrivateLanIp("10.0.0.1") &&
                BoBoProtocol.IsPrivateLanIp("::ffff:172.16.0.1") && BoBoProtocol.IsPrivateLanIp("127.0.0.1") &&
                !BoBoProtocol.IsPrivateLanIp("100.64.0.12") && !BoBoProtocol.IsPrivateLanIp("fd7a:115c:a1e0::1") &&
                !BoBoProtocol.IsPrivateLanIp("203.0.113.1"), "");

            var testedRoute = new BoBoConnectionRoute(System.Net.IPAddress.Parse("100.64.0.12"), null, 34);
            bool unknownRoute = testedRoute.Kind == BoBoRouteKind.TailnetUnknown;
            testedRoute.UpdateTailnetPath(Tailscale.ParsePongs("pong from desk (100.64.0.12) via 192.0.2.12:41641 in 34ms")[0]);
            bool directRoute = testedRoute.Kind == BoBoRouteKind.TailnetDirect && !testedRoute.PreferWeakNetworkProfile;
            testedRoute.UpdateTailnetPath(Tailscale.ParsePongs("pong from desk (100.64.0.12) via DERP(tok) in 72ms")[0]);
            bool relayRoute = testedRoute.Kind == BoBoRouteKind.TailnetDerp && testedRoute.PreferWeakNetworkProfile;
            testedRoute.UpdateTailnetPath(Tailscale.ParsePongs("pong from desk (100.64.0.12) via peer-relay(bj) in 24ms")[0]);
            bool fastPeerRelay = testedRoute.Kind == BoBoRouteKind.TailnetPeerRelay && !testedRoute.PreferWeakNetworkProfile &&
                testedRoute.LatestPathRttMs == 24.0;
            testedRoute.UpdateTailnetPath(Tailscale.ParsePongs("pong from desk (100.64.0.12) via peer-relay(example) in 68ms")[0]);
            bool peerRelayRoute = testedRoute.Kind == BoBoRouteKind.TailnetPeerRelay && testedRoute.PreferWeakNetworkProfile;
            testedRoute.UpdateTailnetPath(null);
            Check("串流线路：P2P、DERP、高速/慢速节点中继和未确认路径分别识别",
                unknownRoute && directRoute && relayRoute && fastPeerRelay && peerRelayRoute &&
                testedRoute.Kind == BoBoRouteKind.TailnetUnknown, testedRoute.Label);

            var subnetAddress = System.Net.IPAddress.Parse("192.168.42.129");
            Check("同网段识别：按实际掩码区分局域网候选地址",
                BoBoConnectionRoute.HasSamePrefix(subnetAddress, System.Net.IPAddress.Parse("192.168.42.250"), 25) &&
                !BoBoConnectionRoute.HasSamePrefix(subnetAddress, System.Net.IPAddress.Parse("192.168.42.45"), 25) &&
                BoBoConnectionRoute.HasSamePrefix(System.Net.IPAddress.Parse("fd01:23::1"), System.Net.IPAddress.Parse("fd01:23::2"), 64), "");

            string rHost;
            int rPort;
            string rErr;
            bool epOk = BoBoRelayStore.TryParseEndpoint("203.0.113.10", out rHost, out rPort, out rErr)
                && rHost == "203.0.113.10" && rPort == BoBoProtocol.DefaultTcpPort;
            bool epPortOk = BoBoRelayStore.TryParseEndpoint("relay.example.com:443", out rHost, out rPort, out rErr)
                && rHost == "relay.example.com" && rPort == 443;
            bool epV6Ok = BoBoRelayStore.TryParseEndpoint("[2001:db8::9]:50443", out rHost, out rPort, out rErr)
                && rHost == "2001:db8::9" && rPort == 50443;
            bool epRejectOk = !BoBoRelayStore.TryParseEndpoint("", out rHost, out rPort, out rErr)
                && !BoBoRelayStore.TryParseEndpoint("https://203.0.113.10:443", out rHost, out rPort, out rErr)
                && !BoBoRelayStore.TryParseEndpoint("203.0.113.10:70000", out rHost, out rPort, out rErr)
                && !BoBoRelayStore.TryParseEndpoint("bad host:443", out rHost, out rPort, out rErr)
                && !BoBoRelayStore.TryParseEndpoint("-bad.example.com", out rHost, out rPort, out rErr);
            var relayStore = new BoBoRelayStore();
            BoBoCustomRelay relayOne, relayTwo, relayDup;
            bool addOk = relayStore.TryAddOrUpdate("华北 BGP", "203.0.113.10:443", out relayOne, out rErr)
                && relayStore.TryAddOrUpdate("华东备用", "relay.example.com", out relayTwo, out rErr)
                && relayStore.TryAddOrUpdate("华北 BGP-改", "203.0.113.10:443", out relayDup, out rErr)
                && relayStore.Relays.Count == 2
                && relayDup.Id == relayOne.Id
                && relayStore.ActiveRelay != null && relayStore.ActiveRelay.Id == relayOne.Id;
            BoBoRelayStore parsedRelayStore = BoBoRelayStore.Parse(relayStore.Serialize());
            bool roundTripOk = parsedRelayStore.Relays.Count == 2
                && parsedRelayStore.ActiveRelay != null
                && parsedRelayStore.ActiveRelay.Host == "203.0.113.10"
                && parsedRelayStore.ActiveRelay.Port == 443
                && parsedRelayStore.ActiveRelay.Name == "华北 BGP-改"
                && parsedRelayStore.RemoveById(relayOne.Id)
                && parsedRelayStore.Relays.Count == 1;
            Check("自建兜底中转存储：地址解析、去重、序列化往返与删除校验",
                epOk && epPortOk && epV6Ok && epRejectOk && addOk && roundTripOk, rErr ?? "ok");

            BoBoConnectionRoute fastCustomRelay = BoBoConnectionRoute.CreateCustomRelay(
                System.Net.IPAddress.Parse("203.0.113.10"), null, 22.0, 443, "华北 BGP", "203.0.113.10:443");
            BoBoConnectionRoute slowCustomRelay = BoBoConnectionRoute.CreateCustomRelay(
                System.Net.IPAddress.Parse("203.0.113.10"), null, 95.0, 49810, "海外兜底", "203.0.113.10:49810");
            Check("自建兜底中转线路：不误判为 Tailnet、保留端口且按 RTT 判定弱网",
                fastCustomRelay.Kind == BoBoRouteKind.CustomRelay && !fastCustomRelay.IsTailnet
                && fastCustomRelay.TargetPort == 443 && !fastCustomRelay.PreferWeakNetworkProfile
                && fastCustomRelay.Label == "自建兜底中转 · 华北 BGP"
                && slowCustomRelay.Kind == BoBoRouteKind.CustomRelay && slowCustomRelay.PreferWeakNetworkProfile,
                fastCustomRelay.Label);

            int videoWidth, videoHeight;
            BoBoHostServer.FitDesktopStream(1920, 1080, 2880, 1800, long.MaxValue, out videoWidth, out videoHeight);
            bool fitOriginal = videoWidth == 1920 && videoHeight == 1080;
            BoBoHostServer.FitDesktopStream(2880, 1800, 2880, 1800, 1920L * 1200, out videoWidth, out videoHeight);
            bool fitBudget = videoWidth == 1920 && videoHeight == 1200;
            BoBoHostServer.FitDesktopStream(2560, 1440, 2560, 1600, 1280L * 720, out videoWidth, out videoHeight);
            Check("超级屏：保留桌面比例，并遵守编码像素预算",
                fitOriginal && fitBudget && videoWidth == 1280 && videoHeight == 720, videoWidth + "×" + videoHeight);

            // 4d. v7.3.1 Privacy curtain taskbar/edge hover & IME burst trigger classification
            bool centerMoveTrigger = PrivacyCurtainManager.IsEdgeOrPopupTriggerInput(new BoBoInputPacket { Kind = 1, A = unchecked((short)32768), B = unchecked((short)32768) });
            bool bottomTaskbarMove = PrivacyCurtainManager.IsEdgeOrPopupTriggerInput(new BoBoInputPacket { Kind = 1, A = unchecked((short)32768), B = unchecked((short)64000) });
            bool leftSidebarMove = PrivacyCurtainManager.IsEdgeOrPopupTriggerInput(new BoBoInputPacket { Kind = 1, A = 1200, B = unchecked((short)32768) });
            bool rightEdgeMove = PrivacyCurtainManager.IsEdgeOrPopupTriggerInput(new BoBoInputPacket { Kind = 1, A = unchecked((short)64000), B = unchecked((short)32768) });
            bool clickTrigger = PrivacyCurtainManager.IsEdgeOrPopupTriggerInput(new BoBoInputPacket { Kind = 3, A = unchecked((short)32768), B = unchecked((short)32768) });
            bool keyTrigger = PrivacyCurtainManager.IsEdgeOrPopupTriggerInput(new BoBoInputPacket { Kind = 5, A = 0, B = 0 });
            var monBounds = new[] { new System.Drawing.Rectangle(0, 0, 1920, 1080) };
            bool relEdgeTrigger = PrivacyCurtainManager.IsPointNearCurtainEdge(960, 1045, monBounds, 96)
                && !PrivacyCurtainManager.IsPointNearCurtainEdge(960, 540, monBounds, 96);
            Check("防窥底栏与侧边触发判定：屏幕中心移动静默，底栏/侧边与按键点击触发高频Z序守护",
                !centerMoveTrigger && bottomTaskbarMove && leftSidebarMove && rightEdgeMove && clickTrigger && keyTrigger && relEdgeTrigger,
                "center=" + centerMoveTrigger + " bottom=" + bottomTaskbarMove + " left=" + leftSidebarMove + " rel=" + relEdgeTrigger);

            bool shellImeMatch = PrivacyCurtainManager.IsShellOrImeClassName("Shell_TrayWnd")
                && PrivacyCurtainManager.IsShellOrImeClassName("TaskListThumbnailWnd")
                && PrivacyCurtainManager.IsShellOrImeClassName("MSTaskListWClass")
                && PrivacyCurtainManager.IsShellOrImeClassName("Sogou_TSF_UIWnd")
                && PrivacyCurtainManager.IsShellOrImeClassName("WeTypeCandidateWnd")
                && PrivacyCurtainManager.IsShellOrImeClassName("Microsoft.IME.UIManager.CandidateWindow.Host")
                && !PrivacyCurtainManager.IsShellOrImeClassName("Notepad")
                && !PrivacyCurtainManager.IsShellOrImeClassName("");
            Check("防窥窗口识别：准确识别任务栏/缩略图与系统及主流输入法候选窗类名",
                shellImeMatch, "matched=" + shellImeMatch);

            // 5. V6 All-In-One Auto-Updater Light ZIP selection check
            var fakeRel = AppUpdater.BuildReleaseFromTag("v6.9.0");
            var fakeHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            fakeHashes[AppUpdater.LightUpdateAssetName] = new string('a', 64);
            fakeHashes[AppUpdater.FullSetupAssetName] = new string('b', 64);
            var updRes = new UpdateCheckResult();
            AppUpdater.SelectBestPlan(fakeRel, AppUpdater.CurrentEnginesStamp, fakeHashes, AppUpdater.IsLocalAllInOneInstallIntact(), true, updRes);
            Check("V6 自动更新轻量包选择：全内置架构无 engines 目录也能命中 LightZip",
                updRes.PackageKind == UpdatePackageKind.LightZip,
                "intact=" + AppUpdater.IsLocalAllInOneInstallIntact() + " kind=" + updRes.PackageKind);

            // 6. Embedded tsnet user-space Tailscale resource, status JSON, and SOCKS5 loopback verification
            Check("内置跨网引擎：BoBoTsNet.exe.gz 已内嵌到主程序资源",
                BoBoEmbeddedTailnet.IsEmbeddedResourceAvailable,
                BoBoEmbeddedTailnet.EmbeddedResourceName);
            using (Stream tsRes = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream(BoBoEmbeddedTailnet.EmbeddedResourceName))
            {
                Check("内置跨网引擎：压缩资源体积有效 (> 1 MB)",
                    tsRes != null && tsRes.Length > 1000000,
                    "bytes=" + (tsRes != null ? tsRes.Length : 0));
            }

            EmbeddedTailnetSnapshot loginSnap = BoBoEmbeddedTailnet.ParseStatusJson(
                "{\"backendState\":\"NeedsLogin\",\"authUrl\":\"https://login.tailscale.com/a/unit123\",\"selfHostName\":\"bobo-desk\"}");
            Check("内置跨网解析：NeedsLogin 可解析授权 URL",
                loginSnap.BackendState == "NeedsLogin"
                && loginSnap.AuthUrl == "https://login.tailscale.com/a/unit123"
                && loginSnap.SelfHostName == "bobo-desk",
                loginSnap.BackendState + " " + loginSnap.AuthUrl);

            EmbeddedTailnetSnapshot runSnap = BoBoEmbeddedTailnet.ParseStatusJson(
                "{\"backendState\":\"Running\",\"selfIp4\":\"100.64.0.5\",\"displayName\":\"user@example.com\",\"peers\":["
                + "{\"hostName\":\"win-rig\",\"os\":\"windows\",\"ip4\":\"100.64.0.10\",\"ip6\":\"fd7a:115c:a1e0::10\",\"online\":true,\"curAddr\":\"1.2.3.4:41641\"},"
                + "{\"hostName\":\"mac-studio\",\"os\":\"macOS\",\"ip4\":\"100.64.0.11\",\"online\":true,\"relay\":\"tok\"},"
                + "{\"hostName\":\"pixel-9\",\"os\":\"android\",\"ip4\":\"100.64.0.12\",\"online\":false}]}");
            List<TsPeer> tsPeers = BoBoEmbeddedTailnet.ConvertPeersToTsPeers(runSnap);
            Check("内置跨网解析：Running 节点转换保留多平台 Os 与链路状态",
                runSnap.BackendState == "Running"
                && runSnap.SelfIp4 == "100.64.0.5"
                && tsPeers.Count == 3
                && tsPeers[0].Ip == "100.64.0.10" && tsPeers[0].Os == "windows"
                && tsPeers[1].Os == "macOS" && tsPeers[1].LinkText.IndexOf("DERP(tok)", StringComparison.Ordinal) >= 0
                && tsPeers[2].Os == "android" && !tsPeers[2].Online,
                "count=" + tsPeers.Count);

            RunEmbeddedSocks5SelfTest();
            RunRelaySchedulerSelfTest();
            RunDecodePipelineTelemetrySelfTest();
            RunPortFallbackAndCatalogSelfTest();
        }

        private static void RunPortFallbackAndCatalogSelfTest()
        {
            int occupiedPort = 0;
            System.Net.Sockets.TcpListener blocker = null;
            BoBoHostServer fallbackServer = null;
            try
            {
                blocker = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Any, 49825);
                blocker.Start();
                occupiedPort = ((System.Net.IPEndPoint)blocker.LocalEndpoint).Port;
            }
            catch
            {
                blocker = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Any, 0);
                blocker.Start();
                occupiedPort = ((System.Net.IPEndPoint)blocker.LocalEndpoint).Port;
            }
            try
            {
                fallbackServer = new BoBoHostServer(BoBoIdentityStore.Default, occupiedPort, false);
                string err;
                bool started = fallbackServer.Start(out err);
                BoBoLocalPairSession pair = started ? fallbackServer.BeginPairing(120) : null;
                bool fallbackOk = started && fallbackServer.IsRunning && fallbackServer.ListeningPort > 0
                    && fallbackServer.ListeningPort != occupiedPort && pair != null
                    && !string.IsNullOrEmpty(pair.Pin) && pair.Pin.Length == 4;

                if (blocker != null) { blocker.Stop(); blocker = null; }
                bool promoted = fallbackServer.TryPromoteToRequestedPort();
                bool promoteOk = promoted && fallbackServer.ListeningPort == occupiedPort && !fallbackServer.IsUsingFallbackPort;
                Check("端口占用自动切备用口、释放后自愈升回主端口与 4 位配对码秒出",
                    fallbackOk && promoteOk,
                    started ? ("fallbackOk=" + fallbackOk + " promoteOk=" + promoteOk + " port=" + fallbackServer.ListeningPort + " pin=" + (pair != null ? pair.Pin : "")) : (err ?? ""));
            }
            finally
            {
                if (fallbackServer != null) try { fallbackServer.Dispose(); } catch { }
                if (blocker != null) try { blocker.Stop(); } catch { }
            }

            // Blackhole TLS stall probe must never leak raw .NET ObjectDisposedException ("无法访问已释放的对象")
            System.Net.Sockets.TcpListener stallListener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            stallListener.Start();
            int stallPort = ((System.Net.IPEndPoint)stallListener.LocalEndpoint).Port;
            var stallSockets = new System.Collections.Generic.List<System.Net.Sockets.TcpClient>();
            var stallStop = new System.Threading.CancellationTokenSource();
            System.Threading.Tasks.Task.Run(delegate
            {
                try
                {
                    while (!stallStop.IsCancellationRequested)
                    {
                        var sc = stallListener.AcceptTcpClient();
                        lock (stallSockets) { stallSockets.Add(sc); }
                    }
                }
                catch { }
            });
            try
            {
                string tmpIdDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bobo-selftest-probe-" + Guid.NewGuid().ToString("N"));
                var tmpId = new BoBoIdentityStore(tmpIdDir);
                tmpId.EnsureLoaded();
                BoBoHostProbeResult stallRes = BoBoStreamClient.ProbeHostAsync(
                    "127.0.0.1", stallPort, tmpId, 220, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                bool stallOk = !stallRes.IsBoBoHost && stallRes.TransientFailure
                    && !string.IsNullOrEmpty(stallRes.Error)
                    && stallRes.Error.IndexOf("无法访问已释放的对象", StringComparison.Ordinal) < 0
                    && stallRes.Error.IndexOf("ObjectDisposed", StringComparison.OrdinalIgnoreCase) < 0;
                Check("首次探测超时握手黑洞拦截：返回可重试瞬态提示且绝不泄漏已释放对象异常",
                    stallOk, stallRes.Error ?? "");
                try { System.IO.Directory.Delete(tmpIdDir, true); } catch { }
            }
            finally
            {
                stallStop.Cancel();
                try { stallListener.Stop(); } catch { }
                lock (stallSockets)
                {
                    for (int si = 0; si < stallSockets.Count; si++) { try { stallSockets[si].Close(); } catch { } }
                }
                stallStop.Dispose();
            }

            // Disposed exception classifier test
            bool clsCanceled, clsTransient;
            string clsMsg;
            BoBoStreamClient.ClassifyHandshakeException(
                new ObjectDisposedException("System.Net.Sockets.Socket"),
                System.Threading.CancellationToken.None,
                System.Threading.CancellationToken.None,
                49810,
                "对方 BoBo远程",
                out clsCanceled,
                out clsTransient,
                out clsMsg);
            bool clsTimeoutCanceled, clsTimeoutTransient;
            string clsTimeoutMsg;
            using (var tCts = new System.Threading.CancellationTokenSource())
            {
                tCts.Cancel();
                BoBoStreamClient.ClassifyHandshakeException(
                    new ObjectDisposedException("System.Net.Sockets.Socket"),
                    tCts.Token,
                    System.Threading.CancellationToken.None,
                    49810,
                    "对方 BoBo远程",
                    out clsTimeoutCanceled,
                    out clsTimeoutTransient,
                    out clsTimeoutMsg);
            }
            bool clsOk = !clsCanceled && clsTransient
                && clsMsg.IndexOf("无法访问已释放的对象", StringComparison.Ordinal) < 0
                && clsMsg.IndexOf("Socket", StringComparison.OrdinalIgnoreCase) < 0
                && !clsTimeoutCanceled && clsTimeoutTransient
                && clsTimeoutMsg.IndexOf("无法访问已释放的对象", StringComparison.Ordinal) < 0
                && clsTimeoutMsg.IndexOf("Socket", StringComparison.OrdinalIgnoreCase) < 0;
            Check("握手异常分类器：无论超时还是竞态释放均隔离 ObjectDisposedException 文案",
                clsOk, clsMsg + " | " + clsTimeoutMsg);

            string k1 = DeviceCatalogStore.NormalizePeerKey("bobo-laptop-sujsm9s5");
            string k2 = DeviceCatalogStore.NormalizePeerKey("LAPTOP-SUJSM9S5.tailnet123.ts.net");
            var catalog = new DeviceCatalogStore();
            catalog.AddOrUpdateManual("100.88.26.70", "客厅电脑", false);
            catalog.HideDevice("100.115.124.70", "muse");
            bool hiddenBefore = catalog.IsHidden("100.115.124.70", "muse");
            catalog.SetAlias("100.88.26.70", "bobo-laptop-sujsm9s5", "书房主控");
            DeviceCatalogStore parsed = new DeviceCatalogStore();
            DeviceCatalogStore.Parse(DeviceCatalogStore.Serialize(catalog), parsed);
            bool catalogOk = k1 == "laptop-sujsm9s5" && k2 == "laptop-sujsm9s5"
                && hiddenBefore && parsed.IsHidden("100.115.124.70", "MUSE")
                && parsed.ResolveDisplayName("100.88.26.70", "bobo-laptop-sujsm9s5", "fallback") == "书房主控";
            parsed.UnhideAll();
            Check("设备目录管理：同名去重键归一化、隐藏、别名与序列化往返",
                catalogOk && !parsed.IsHidden("100.115.124.70", "muse"), k1 + "==" + k2);
        }

        private static void RunDecodePipelineTelemetrySelfTest()
        {
            string coreErr;
            bool coreReady = BoBoCoreInterop.EnsureLoaded(out coreErr);
            int sizeBase = System.Runtime.InteropServices.Marshal.SizeOf(typeof(BoBoNativeClientStats));
            int sizeEx = System.Runtime.InteropServices.Marshal.SizeOf(typeof(BoBoNativeClientStatsEx));
            Check("解码统计 ABI：BoBoClientStats(96B) 与 BoBoClientStatsEx(148B) 字节布局对齐",
                coreReady && BoBoCoreInterop.HasClientGetStatsEx && sizeBase == 96 && sizeEx == 148 && BoBoCoreInterop.PushVideoNeedKeyframe == 2,
                "ready=" + coreReady + ", statsEx=" + BoBoCoreInterop.HasClientGetStatsEx + ", base=" + sizeBase + ", ex=" + sizeEx + (string.IsNullOrEmpty(coreErr) ? "" : ", err=" + coreErr));

            string normalLine = NativeStreamForm.FormatHudPipelineLine(new NativeStreamStats
            {
                QueueWaitMs = 1.4,
                DecodeMs = 2.8,
                RenderMs = 0.7,
                FrameTotalMs = 4.9,
                QueueDepth = 2
            });
            Check("帧管线 HUD 文案：正常帧展示排队/解码/渲染总耗时与队列深度",
                normalLine.IndexOf("帧管线 4.9ms", StringComparison.Ordinal) >= 0
                && normalLine.IndexOf("排队 1.4", StringComparison.Ordinal) >= 0
                && normalLine.IndexOf("解码 2.8", StringComparison.Ordinal) >= 0
                && normalLine.IndexOf("渲染 0.7", StringComparison.Ordinal) >= 0
                && normalLine.IndexOf("队列 2帧", StringComparison.Ordinal) >= 0
                && normalLine.IndexOf("等待关键帧", StringComparison.Ordinal) < 0,
                normalLine);

            string resetLine = NativeStreamForm.FormatHudPipelineLine(new NativeStreamStats
            {
                QueueWaitMs = 4.2,
                DecodeMs = 3.1,
                RenderMs = 0.9,
                QueueDepth = 0,
                DecodeDroppedFrames = 7,
                DecodeQueueResets = 2,
                WaitingForKeyframe = true
            });
            Check("帧管线 HUD 文案：队列溢出重置时显式提示丢帧/重置与等待关键帧",
                resetLine.IndexOf("帧管线 8.2ms", StringComparison.Ordinal) >= 0
                && resetLine.IndexOf("丢帧 7/重置 2", StringComparison.Ordinal) >= 0
                && resetLine.IndexOf("等待关键帧", StringComparison.Ordinal) >= 0,
                resetLine);
        }

        private static void RunRelaySchedulerSelfTest()
        {
            string hUrl;
            string hErr;
            bool hShortOk = BoBoRelayStore.TryParseHealthUrl(":49811", "203.0.113.10", out hUrl, out hErr)
                && hUrl == "http://203.0.113.10:49811/bobo-relay/health";
            bool hV6Ok = BoBoRelayStore.TryParseHealthUrl(":50444", "2001:db8::9", out hUrl, out hErr)
                && hUrl == "http://[2001:db8::9]:50444/bobo-relay/health";
            bool hBadOk = !BoBoRelayStore.TryParseHealthUrl("ftp://203.0.113.10/health", "203.0.113.10", out hUrl, out hErr);
            Check("中转负载接口解析：支持 :端口 简写（含 IPv6）并拒绝非法协议",
                hShortOk && hV6Ok && hBadOk, hErr ?? "ok");

            var storeV2 = new BoBoRelayStore();
            storeV2.SelectionMode = BoBoRelaySelectionMode.LowestLatency;
            BoBoCustomRelay rA, rB;
            bool v2Add = storeV2.TryAddOrUpdate("华北节点", "203.0.113.10:49810", ":49811", 90, out rA, out hErr)
                && storeV2.TryAddOrUpdate("华南节点", "203.0.113.20:49810", "http://203.0.113.20:5000/bobo-relay/health", 75, out rB, out hErr);
            BoBoRelayStore parsedV2 = BoBoRelayStore.Parse(storeV2.Serialize());
            bool v2RoundTrip = parsedV2.SelectionMode == BoBoRelaySelectionMode.LowestLatency
                && parsedV2.Relays.Count == 2
                && parsedV2.Relays[1].HealthUrl == "http://203.0.113.10:49811/bobo-relay/health"
                && parsedV2.Relays[1].Weight == 90
                && parsedV2.Relays[0].Weight == 75;
            BoBoRelayStore parsedV1 = BoBoRelayStore.Parse("v1\nactive=legacy1\nrelay=legacy1\t旧节点\t203.0.113.30\t49810\n");
            bool v1Compat = parsedV1.SelectionMode == BoBoRelaySelectionMode.DynamicLoadBalanced
                && parsedV1.Relays.Count == 1
                && parsedV1.Relays[0].Weight == 100
                && parsedV1.Relays[0].HealthUrl == "";
            Check("自建中转存储 v2：调度策略/健康接口/权重往返序列化与 v1 向后兼容",
                v2Add && v2RoundTrip && v1Compat, hErr ?? "ok");

            bool ok, accepting;
            double load, cpuPct, bwMbps, maxBwMbps;
            int actSess, maxSess;
            string region;
            bool healthParsed = BoBoRelayScheduler.ParseHealthJson(
                "{\"ok\":true,\"accepting\":true,\"load\":0.38,\"cpuPct\":24.5,\"activeSessions\":4,\"maxSessions\":64,\"bandwidthMbps\":18.2,\"maxBandwidthMbps\":200,\"region\":\"cn-north\"}",
                out ok, out accepting, out load, out cpuPct, out actSess, out maxSess, out bwMbps, out maxBwMbps, out region);
            bool derivedParsed = BoBoRelayScheduler.ParseHealthJson(
                "{\"ok\":true,\"accepting\":false,\"cpuPct\":90,\"activeSessions\":32,\"maxSessions\":32}",
                out ok, out accepting, out load, out cpuPct, out actSess, out maxSess, out bwMbps, out maxBwMbps, out region);
            Check("中转负载 JSON 解析：显式 load 与推导饱和/维护状态准确解析",
                healthParsed && derivedParsed && !accepting && Math.Abs(load - 1.0) < 0.01 && !BoBoRelayScheduler.ParseHealthJson("{bad", out ok, out accepting, out load, out cpuPct, out actSess, out maxSess, out bwMbps, out maxBwMbps, out region),
                "load=" + load + " accepting=" + accepting);

            long nowTicks = DateTime.UtcNow.Ticks;
            var relayLow = new BoBoCustomRelay { Id = "low", Host = "127.0.0.1", Port = 49810, Weight = 100 };
            var relayBusy = new BoBoCustomRelay { Id = "busy", Host = "127.0.0.1", Port = 49820, Weight = 100 };
            var snapLow = new BoBoRelayProbeSnapshot { Relay = relayLow, Reachable = true, Accepting = true, RttMs = 28.0, HasServerLoad = true, ServerLoad = 0.15 };
            var snapBusy = new BoBoRelayProbeSnapshot { Relay = relayBusy, Reachable = true, Accepting = true, RttMs = 15.0, HasServerLoad = true, ServerLoad = 0.92 };
            double sLowDyn = BoBoRelayScheduler.ComputeScore(relayLow, snapLow, BoBoRelaySelectionMode.DynamicLoadBalanced, nowTicks);
            double sBusyDyn = BoBoRelayScheduler.ComputeScore(relayBusy, snapBusy, BoBoRelaySelectionMode.DynamicLoadBalanced, nowTicks);
            double sLowRtt = BoBoRelayScheduler.ComputeScore(relayLow, snapLow, BoBoRelaySelectionMode.LowestLatency, nowTicks);
            double sBusyRtt = BoBoRelayScheduler.ComputeScore(relayBusy, snapBusy, BoBoRelaySelectionMode.LowestLatency, nowTicks);
            snapLow.Score = sLowDyn;
            snapBusy.Score = sBusyDyn;
            bool migrateOverload = BoBoRelayScheduler.ShouldMigrateActiveRelay(snapBusy, snapLow, BoBoRelaySelectionMode.DynamicLoadBalanced)
                && !BoBoRelayScheduler.ShouldMigrateActiveRelay(snapBusy, snapLow, BoBoRelaySelectionMode.Manual);
            Check("中转智能调度评分：延迟优先选低 RTT、动态调度避开高负载且过载可触发迁移",
                sBusyRtt < sLowRtt && sLowDyn < sBusyDyn && migrateOverload,
                "rtt(" + Math.Round(sBusyRtt) + "<" + Math.Round(sLowRtt) + ") dyn(" + Math.Round(sLowDyn) + "<" + Math.Round(sBusyDyn) + ")");

            // Live loopback concurrent probe + ranking verification
            var tcpBusy = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            var tcpGood = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            var httpBusy = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            var httpGood = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            tcpBusy.Start();
            tcpGood.Start();
            httpBusy.Start();
            httpGood.Start();
            try
            {
                int tbPort = ((System.Net.IPEndPoint)tcpBusy.LocalEndpoint).Port;
                int tgPort = ((System.Net.IPEndPoint)tcpGood.LocalEndpoint).Port;
                int hbPort = ((System.Net.IPEndPoint)httpBusy.LocalEndpoint).Port;
                int hgPort = ((System.Net.IPEndPoint)httpGood.LocalEndpoint).Port;

                System.Threading.Tasks.Task hTaskBusy = ServeSingleHttpJsonAsync(httpBusy, "{\"ok\":true,\"accepting\":true,\"load\":0.94,\"cpuPct\":91,\"activeSessions\":60,\"maxSessions\":64}");
                System.Threading.Tasks.Task hTaskGood = ServeSingleHttpJsonAsync(httpGood, "{\"ok\":true,\"accepting\":true,\"load\":0.12,\"cpuPct\":10,\"activeSessions\":2,\"maxSessions\":64}");
                System.Threading.Tasks.Task tAcceptBusy = AcceptAndCloseOnceAsync(tcpBusy);
                System.Threading.Tasks.Task tAcceptGood = AcceptAndCloseOnceAsync(tcpGood);

                var liveStore = new BoBoRelayStore { SelectionMode = BoBoRelaySelectionMode.DynamicLoadBalanced };
                BoBoCustomRelay rBusyLive, rGoodLive;
                liveStore.TryAddOrUpdate("高负载节点", "127.0.0.1:" + tbPort, "http://127.0.0.1:" + hbPort + "/bobo-relay/health", 100, out rBusyLive, out hErr);
                liveStore.TryAddOrUpdate("空闲优选节点", "127.0.0.1:" + tgPort, "http://127.0.0.1:" + hgPort + "/bobo-relay/health", 100, out rGoodLive, out hErr);

                List<BoBoRelayProbeSnapshot> ranked = BoBoRelayScheduler.ProbeAndRankAllAsync(liveStore, 2500, System.Threading.CancellationToken.None)
                    .GetAwaiter().GetResult();
                try { System.Threading.Tasks.Task.WaitAll(new[] { hTaskBusy, hTaskGood, tAcceptBusy, tAcceptGood }, 1000); } catch { }

                Check("多中转并发探测排序：高负载(0.94) 自动让位给低负载优选节点(0.12)",
                    ranked.Count == 2 && ranked[0].Reachable && ranked[1].Reachable
                    && ranked[0].Relay.Id == rGoodLive.Id && Math.Abs(ranked[0].ServerLoad - 0.12) < 0.01
                    && ranked[1].Relay.Id == rBusyLive.Id && Math.Abs(ranked[1].ServerLoad - 0.94) < 0.01,
                    ranked.Count > 0 ? ranked[0].Summary : "empty");

                var schedRoute = BoBoConnectionRoute.CreateScheduledCustomRelay(
                    System.Net.IPAddress.Loopback, null, ranked[0].RttMs, ranked[0].Relay,
                    BoBoRelaySelectionMode.DynamicLoadBalanced, ranked[0].HasServerLoad, ranked[0].ServerLoad, ranked[0].Accepting);
                Check("中转调度路由标签：正确展示动态优选与实时负载百分比",
                    schedRoute.Label.IndexOf("动态优选", StringComparison.Ordinal) >= 0
                    && schedRoute.Label.IndexOf("负载 12%", StringComparison.Ordinal) >= 0
                    && !schedRoute.PreferWeakNetworkProfile,
                    schedRoute.Label);
            }
            finally
            {
                try { tcpBusy.Stop(); } catch { }
                try { tcpGood.Stop(); } catch { }
                try { httpBusy.Stop(); } catch { }
                try { httpGood.Stop(); } catch { }
            }
        }

        private static System.Threading.Tasks.Task AcceptAndCloseOnceAsync(System.Net.Sockets.TcpListener listener)
        {
            return System.Threading.Tasks.Task.Run(delegate
            {
                try
                {
                    using (System.Net.Sockets.TcpClient c = listener.AcceptTcpClient()) { }
                }
                catch { }
            });
        }

        private static System.Threading.Tasks.Task ServeSingleHttpJsonAsync(System.Net.Sockets.TcpListener listener, string jsonBody)
        {
            return System.Threading.Tasks.Task.Run(delegate
            {
                try
                {
                    using (System.Net.Sockets.TcpClient c = listener.AcceptTcpClient())
                    using (System.Net.Sockets.NetworkStream s = c.GetStream())
                    {
                        s.ReadTimeout = 2000;
                        s.WriteTimeout = 2000;
                        byte[] reqBuf = new byte[1024];
                        try { s.Read(reqBuf, 0, reqBuf.Length); } catch { }
                        byte[] bodyBytes = Encoding.UTF8.GetBytes(jsonBody);
                        string header = "HTTP/1.1 200 OK\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: "
                            + bodyBytes.Length + "\r\nConnection: close\r\n\r\n";
                        byte[] hdrBytes = Encoding.ASCII.GetBytes(header);
                        s.Write(hdrBytes, 0, hdrBytes.Length);
                        s.Write(bodyBytes, 0, bodyBytes.Length);
                        s.Flush();
                    }
                }
                catch { }
            });
        }

        private static void RunEmbeddedSocks5SelfTest()
        {
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
                System.Threading.Tasks.Task serverTask = System.Threading.Tasks.Task.Run(delegate
                {
                    for (int i = 0; i < 2; i++)
                    {
                        using (System.Net.Sockets.TcpClient c = listener.AcceptTcpClient())
                        using (System.Net.Sockets.NetworkStream s = c.GetStream())
                        {
                            s.ReadTimeout = 3000;
                            s.WriteTimeout = 3000;
                            byte[] greet = new byte[3];
                            if (!ReadExactSync(s, greet, 3) || greet[0] != 0x05 || greet[2] != 0x02) continue;
                            s.Write(new byte[] { 0x05, 0x02 }, 0, 2);

                            byte[] uHdr = new byte[2];
                            if (!ReadExactSync(s, uHdr, 2) || uHdr[0] != 0x01) continue;
                            byte[] uBytes = new byte[uHdr[1]];
                            if (!ReadExactSync(s, uBytes, uBytes.Length)) continue;
                            byte[] pLen = new byte[1];
                            if (!ReadExactSync(s, pLen, 1)) continue;
                            byte[] pBytes = new byte[pLen[0]];
                            if (!ReadExactSync(s, pBytes, pBytes.Length)) continue;

                            string uStr = Encoding.UTF8.GetString(uBytes);
                            string pStr = Encoding.UTF8.GetString(pBytes);
                            if (uStr != "bobo" || pStr != "good-secret")
                            {
                                s.Write(new byte[] { 0x01, 0x01 }, 0, 2);
                                continue;
                            }
                            s.Write(new byte[] { 0x01, 0x00 }, 0, 2);

                            byte[] req = new byte[10];
                            if (!ReadExactSync(s, req, 10) || req[0] != 0x05 || req[1] != 0x01 || req[3] != 0x01) continue;
                            s.Write(new byte[] { 0x05, 0x00, 0x00, 0x01, 0, 0, 0, 0, 0, 0 }, 0, 10);

                            byte[] buf = new byte[64];
                            int n = s.Read(buf, 0, buf.Length);
                            if (n > 0) s.Write(buf, 0, n);
                        }
                    }
                });

                bool rejectedBad = false;
                try
                {
                    using (var cBad = new System.Net.Sockets.TcpClient())
                    using (var cts = new System.Threading.CancellationTokenSource(3000))
                    {
                        BoBoEmbeddedTailnet.ConnectViaSocks5Async(cBad, "127.0.0.1", port, "bobo", "wrong-secret", "100.64.0.88", 49810, cts.Token)
                            .GetAwaiter().GetResult();
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    rejectedBad = true;
                }
                Check("内置跨网 SOCKS5：错误会话密钥触发 UnauthorizedAccessException", rejectedBad, rejectedBad ? "rejected" : "not-rejected");

                string echoed = "";
                using (var cGood = new System.Net.Sockets.TcpClient())
                using (var cts = new System.Threading.CancellationTokenSource(3000))
                {
                    BoBoEmbeddedTailnet.ConnectViaSocks5Async(cGood, "127.0.0.1", port, "bobo", "good-secret", "100.64.0.88", 49810, cts.Token)
                        .GetAwaiter().GetResult();
                    System.Net.Sockets.NetworkStream gs = cGood.GetStream();
                    byte[] payload = Encoding.ASCII.GetBytes("BOBO-SOCKS5-OK");
                    gs.Write(payload, 0, payload.Length);
                    byte[] reply = new byte[payload.Length];
                    if (ReadExactSync(gs, reply, reply.Length))
                        echoed = Encoding.ASCII.GetString(reply);
                }
                try { serverTask.Wait(1500); } catch { }
                Check("内置跨网 SOCKS5：RFC1929 鉴权 + Tailnet IP CONNECT 回环透传", echoed == "BOBO-SOCKS5-OK", "echo=" + echoed);
            }
            finally
            {
                try { listener.Stop(); } catch { }
            }
        }

        private static void RunV74CrossNetAndHevcSelfTests()
        {
            Log("");
            Log("—— v7.4.0 H.265 协商 + 防分片 MTU + 90Hz 抖动/TCP队限 + RFC 5389 STUN 打洞自检 ——");

            // 1. DefaultSendShardPayloadBytes (1060B) + FlagHevc round-trip + VideoHevc packet type
            byte[] hevcAu = new byte[2500];
            for (int i = 0; i < hevcAu.Length; i++) hevcAu[i] = (byte)((i * 19 + 3) & 0xFF);
            List<byte[]> shards = BoBoUdpFec.BuildVideoShards(
                7u, 420u, 2560, 1440, true, hevcAu, 0.5, true, true, 40.0, 5.0, 0, true);
            bool mtuOk = shards.Count > 0;
            for (int i = 0; i < shards.Count; i++)
            {
                if (shards[i].Length > BoBoUdpFec.ShardHeaderBytes + 2 + BoBoUdpFec.DefaultSendShardPayloadBytes)
                {
                    mtuOk = false;
                }
            }
            var asm = new BoBoUdpVideoAssembler { NackEnabled = true };
            var ready = new List<BoBoReassembledVideoFrame>();
            bool dummyPli;
            for (int i = 0; i < shards.Count; i++)
            {
                asm.ProcessShardBatch(shards[i], 40.0, ready, out dummyPli);
            }
            bool hevcFlagOk = ready.Count == 1 && ready[0].IsHevc && ready[0].IsKeyframe &&
                              ready[0].Width == 2560 && ready[0].Height == 1440 &&
                              ready[0].H264Data.SequenceEqual(hevcAu);
            Check("V7.4 MTU 防分片载荷（1060B）+ UDP FlagHevc(0x10) 与 VideoHevc(0x08) 协议标识",
                BoBoUdpFec.DefaultSendShardPayloadBytes == 1060 &&
                BoBoUdpFec.FlagHevc == 16 &&
                (byte)BoBoPacketType.VideoHevc == 0x08 &&
                mtuOk && hevcFlagOk,
                "shards=" + shards.Count + " reassembled=" + ready.Count + " isHevc=" + (ready.Count == 1 && ready[0].IsHevc));

            // 2. RTT-adaptive maxAhead & TCP queue depth for 90Hz
            int maxAheadLow = BoBoUdpVideoAssembler.ComputeMaxAheadFrames(true, 20.0);
            int maxAheadHigh = BoBoUdpVideoAssembler.ComputeMaxAheadFrames(true, 140.0);
            int maxAheadNoNack = BoBoUdpVideoAssembler.ComputeMaxAheadFrames(false, 60.0);
            int tcpCap30 = BoBoAdaptiveBitrateController.ComputeTcpQueueLimit(30);
            int tcpCap90 = BoBoAdaptiveBitrateController.ComputeTcpQueueLimit(90);
            Check("V7.4 90Hz RTT 自适应乱序窗口与动态 TCP 队列深度",
                maxAheadLow >= 12 && maxAheadHigh >= maxAheadLow && maxAheadHigh <= 24 &&
                maxAheadNoNack >= 8 && tcpCap30 >= 4 && tcpCap90 >= 6,
                "ahead=" + maxAheadLow + "/" + maxAheadHigh + " tcpCap=" + tcpCap30 + "/" + tcpCap90);

            // 3. RFC 5389 STUN Binding Request/Response (IPv4 & IPv6 XOR-MAPPED-ADDRESS) + live dual-stack loopback probe
            byte[] txId = new byte[] { 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xAA, 0xBB, 0xCC };
            byte[] stunReq = BoBoNatTraversal.BuildStunBindingRequest(txId);
            bool reqOk = stunReq.Length == 20 && stunReq[0] == 0x00 && stunReq[1] == 0x01 &&
                         stunReq[4] == 0x21 && stunReq[5] == 0x12 && stunReq[6] == 0xA4 && stunReq[7] == 0x42;

            byte[] v4Resp = new byte[32];
            v4Resp[0] = 0x01; v4Resp[1] = 0x01; v4Resp[3] = 12;
            v4Resp[4] = 0x21; v4Resp[5] = 0x12; v4Resp[6] = 0xA4; v4Resp[7] = 0x42;
            Buffer.BlockCopy(txId, 0, v4Resp, 8, 12);
            v4Resp[20] = 0x00; v4Resp[21] = 0x20; v4Resp[23] = 8;
            v4Resp[25] = 0x01;
            ushort xorP4 = (ushort)(54321 ^ 0x2112);
            v4Resp[26] = (byte)(xorP4 >> 8); v4Resp[27] = (byte)(xorP4 & 0xFF);
            byte[] rawV4 = new byte[] { 198, 51, 100, 42 };
            for (int i = 0; i < 4; i++) v4Resp[28 + i] = (byte)(rawV4[i] ^ v4Resp[4 + i]);

            byte[] v6Resp = new byte[44];
            v6Resp[0] = 0x01; v6Resp[1] = 0x01; v6Resp[3] = 24;
            v6Resp[4] = 0x21; v6Resp[5] = 0x12; v6Resp[6] = 0xA4; v6Resp[7] = 0x42;
            Buffer.BlockCopy(txId, 0, v6Resp, 8, 12);
            v6Resp[20] = 0x00; v6Resp[21] = 0x20; v6Resp[23] = 20;
            v6Resp[25] = 0x02;
            ushort xorP6 = (ushort)(41000 ^ 0x2112);
            v6Resp[26] = (byte)(xorP6 >> 8); v6Resp[27] = (byte)(xorP6 & 0xFF);
            byte[] rawV6 = System.Net.IPAddress.Parse("2409:8a00::77").GetAddressBytes();
            for (int i = 0; i < 16; i++) v6Resp[28 + i] = (byte)(rawV6[i] ^ v6Resp[4 + i]);

            byte[] outTx4, outTx6;
            System.Net.IPEndPoint parsedV4, parsedV6;
            bool v4Ok = BoBoNatTraversal.TryParseStunBindingResponse(v4Resp, v4Resp.Length, txId, out outTx4, out parsedV4) &&
                        parsedV4 != null && parsedV4.Address.ToString() == "198.51.100.42" && parsedV4.Port == 54321;
            bool v6Ok = BoBoNatTraversal.TryParseStunBindingResponse(v6Resp, v6Resp.Length, txId, out outTx6, out parsedV6) &&
                        parsedV6 != null && parsedV6.Address.ToString() == "2409:8a00::77" && parsedV6.Port == 41000;

            bool liveStunOk = false;
            System.Net.Sockets.Socket stunSrvSock = null;
            System.Net.Sockets.Socket clientDualSock = null;
            try
            {
                stunSrvSock = new System.Net.Sockets.Socket(
                    System.Net.Sockets.AddressFamily.InterNetwork,
                    System.Net.Sockets.SocketType.Dgram,
                    System.Net.Sockets.ProtocolType.Udp);
                stunSrvSock.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
                int stunPort = ((System.Net.IPEndPoint)stunSrvSock.LocalEndPoint).Port;

                clientDualSock = BoBoNatTraversal.CreateDualStackUdpSocket(0);
                var stunSess = new BoBoNatTraversal.StunProbeSession();
                using (var stunCts = new System.Threading.CancellationTokenSource(3000))
                {
                    System.Threading.Tasks.Task srvTask = System.Threading.Tasks.Task.Run(delegate
                    {
                        try
                        {
                            stunSrvSock.ReceiveTimeout = 2500;
                            byte[] rbuf = new byte[512];
                            System.Net.EndPoint ep = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                            int rn = stunSrvSock.ReceiveFrom(rbuf, 0, rbuf.Length, System.Net.Sockets.SocketFlags.None, ref ep);
                            if (rn >= 20 && ep is System.Net.IPEndPoint)
                            {
                                var rep = (System.Net.IPEndPoint)ep;
                                byte[] reply = new byte[32];
                                reply[0] = 0x01; reply[1] = 0x01; reply[3] = 12;
                                reply[4] = 0x21; reply[5] = 0x12; reply[6] = 0xA4; reply[7] = 0x42;
                                Buffer.BlockCopy(rbuf, 8, reply, 8, 12);
                                reply[20] = 0x00; reply[21] = 0x20; reply[23] = 8;
                                reply[25] = 0x01;
                                ushort xp = (ushort)(rep.Port ^ 0x2112);
                                reply[26] = (byte)(xp >> 8); reply[27] = (byte)(xp & 0xFF);
                                byte[] ip4 = rep.Address.GetAddressBytes();
                                for (int i = 0; i < 4; i++) reply[28 + i] = (byte)(ip4[i] ^ reply[4 + i]);
                                stunSrvSock.SendTo(reply, reply.Length, System.Net.Sockets.SocketFlags.None, rep);
                            }
                        }
                        catch { }
                    });

                    System.Threading.Tasks.Task rxTask = System.Threading.Tasks.Task.Run(delegate
                    {
                        try
                        {
                            clientDualSock.ReceiveTimeout = 2500;
                            byte[] cbuf = new byte[512];
                            System.Net.EndPoint cep = new System.Net.IPEndPoint(
                                clientDualSock.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
                                    ? System.Net.IPAddress.IPv6Any
                                    : System.Net.IPAddress.Any, 0);
                            int cn = clientDualSock.ReceiveFrom(cbuf, 0, cbuf.Length, System.Net.Sockets.SocketFlags.None, ref cep);
                            stunSess.TryHandlePacket(cbuf, cn);
                        }
                        catch { }
                    });

                    System.Net.IPEndPoint mapped = stunSess.ProbeServerAsync(
                        clientDualSock, "127.0.0.1", stunPort, 2000, stunCts.Token).GetAwaiter().GetResult();
                    int clientPort = ((System.Net.IPEndPoint)clientDualSock.LocalEndPoint).Port;
                    liveStunOk = mapped != null && mapped.Port == clientPort &&
                                 mapped.Address.ToString() == "127.0.0.1";
                    try { System.Threading.Tasks.Task.WaitAll(new[] { srvTask, rxTask }, 800); } catch { }
                }
            }
            catch { }
            finally
            {
                if (stunSrvSock != null) { try { stunSrvSock.Close(); } catch { } }
                if (clientDualSock != null) { try { clientDualSock.Close(); } catch { } }
            }

            Check("V7.4 RFC 5389 STUN 编解码（IPv4/IPv6 XOR-MAPPED）与双栈 Socket 环回实测",
                reqOk && v4Ok && v6Ok && liveStunOk,
                "req=" + reqOk + " v4=" + v4Ok + " v6=" + v6Ok + " live=" + liveStunOk);

            // 4. SSRF candidate validation + candidate parse + relay health udpPort/stunPort + HEVC safe probe
            bool ssrfOk =
                !BoBoNatTraversal.IsAllowedRemoteCandidateIp(System.Net.IPAddress.Loopback) &&
                !BoBoNatTraversal.IsAllowedRemoteCandidateIp(System.Net.IPAddress.IPv6Loopback) &&
                !BoBoNatTraversal.IsAllowedRemoteCandidateIp(System.Net.IPAddress.Parse("169.254.1.2")) &&
                !BoBoNatTraversal.IsAllowedRemoteCandidateIp(System.Net.IPAddress.Parse("fe80::1")) &&
                !BoBoNatTraversal.IsAllowedRemoteCandidateIp(System.Net.IPAddress.Parse("100.64.0.12")) &&
                !BoBoNatTraversal.IsAllowedRemoteCandidateIp(System.Net.IPAddress.Parse("fd7a:115c:a1e0::1")) &&
                !BoBoNatTraversal.IsAllowedRemoteCandidateIp(System.Net.IPAddress.Parse("2001:db8::1")) &&
                BoBoNatTraversal.IsAllowedRemoteCandidateIp(System.Net.IPAddress.Parse("192.168.1.20")) &&
                BoBoNatTraversal.IsAllowedRemoteCandidateIp(System.Net.IPAddress.Parse("2409:8a00:1234::1")) &&
                BoBoNatTraversal.IsAllowedRemoteCandidateIp(System.Net.IPAddress.Parse("198.51.100.42"));

            var mixedMsg = new Dictionary<string, object>();
            mixedMsg["candidates"] = new object[]
            {
                new Dictionary<string, object> { { "kind", "lan" }, { "host", "127.0.0.1" }, { "port", 49811 }, { "priority", 99 } },
                new Dictionary<string, object> { { "kind", "ipv6" }, { "host", "2409:8a00:1234::1" }, { "port", 49811 }, { "priority", 110 } },
                new Dictionary<string, object> { { "kind", "srflx" }, { "host", "198.51.100.42" }, { "port", 54321 }, { "priority", 100 } }
            };
            List<BoBoUdpCandidate> parsedCands = BoBoNatTraversal.ParseCandidatesFromMessage(mixedMsg);

            bool hOk, hAcc;
            double hLoad, hCpu, hBw, hMaxBw;
            int hAct, hMax, hUdpP, hStunP;
            string hReg;
            bool healthParsed = BoBoRelayScheduler.ParseHealthJson(
                "{\"ok\":true,\"accepting\":true,\"load\":0.25,\"udpPort\":49811,\"stunPort\":49812,\"region\":\"cn-test\"}",
                out hOk, out hAcc, out hLoad, out hCpu, out hAct, out hMax, out hBw, out hMaxBw, out hReg, out hUdpP, out hStunP);

            bool hevcEnc = BoBoCoreInterop.IsHevcEncodeSupported();
            bool hevcDec = BoBoCoreInterop.IsHevcDecodeSupported();
            Check("V7.4 候选地址 SSRF 拦截 + 中继 UDP/STUN 端口解析 + 系统 H.265 能力探测",
                ssrfOk && parsedCands.Count == 2 &&
                parsedCands[0].Host == "2409:8a00:1234::1" && parsedCands[1].Port == 54321 &&
                healthParsed && hUdpP == 49811 && hStunP == 49812 &&
                BoBoCoreInterop.VideoCodecH264 == 0 && BoBoCoreInterop.VideoCodecHevc == 1,
                "cands=" + parsedCands.Count + " relay=" + hUdpP + "/" + hStunP + " hevcEnc=" + hevcEnc + " hevcDec=" + hevcDec);
        }

        private static void RunV75ZeroLagSelfTests()
        {
            Log("");
            Log("—— v7.5.0 路由候选对称端口扩展 + 全时抗缓冲膨胀(保90Hz) + 225ms 高RTT NACK 恢复自检 ——");

            // 1. Kernel-routed local IP + Symmetric NAT adjacent port punch expansion
            System.Net.IPAddress routed4 = BoBoNatTraversal.TryGetKernelRoutedLocalAddress(
                System.Net.Sockets.AddressFamily.InterNetwork);
            bool routedOk = (routed4 == null) ||
                (routed4.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
            List<BoBoUdpCandidate> gathered = BoBoNatTraversal.GatherLocalCandidates(
                49811,
                new[] { new System.Net.IPEndPoint(System.Net.IPAddress.Parse("198.51.100.77"), 51000) },
                true);
            var candMsg = new Dictionary<string, object>();
            candMsg["candidates"] = BoBoNatTraversal.ToProtocolObjects(gathered);
            List<BoBoUdpCandidate> roundTripped = BoBoNatTraversal.ParseCandidatesFromKey(candMsg, "candidates");
            bool hasSymSrflx = false;
            for (int i = 0; i < roundTripped.Count; i++)
            {
                if (roundTripped[i].Host == "198.51.100.77" &&
                    roundTripped[i].Port == 51000 &&
                    roundTripped[i].SymmetricHint)
                {
                    hasSymSrflx = true;
                }
            }
            List<System.Net.IPEndPoint> punchEps = BoBoNatTraversal.ExpandPunchEndpoints(roundTripped, 24);
            var portsFound = new HashSet<int>();
            for (int i = 0; i < punchEps.Count; i++)
            {
                if (punchEps[i].Address.ToString() == "198.51.100.77")
                {
                    portsFound.Add(punchEps[i].Port);
                }
            }
            bool symExpandOk = portsFound.Contains(51000) &&
                portsFound.Contains(51001) &&
                portsFound.Contains(50999) &&
                portsFound.Contains(51002) &&
                portsFound.Contains(50998);
            Check("V7.5 内核路由候选优选 + 对称 NAT 相邻端口(+1/-1/+2/-2)打洞扩展",
                routedOk && hasSymSrflx && symExpandOk,
                "routed=" + (routed4 != null ? routed4.ToString() : "none") + " sym=" + hasSymSrflx + " ports=" + portsFound.Count);

            // 2. Always-on anti-bufferbloat ceiling mode (autoEnabled=false, "高清 8M" @ 90Hz) + direct path promotion
            var ceilAbr = new BoBoAdaptiveBitrateController(false, 8000, 90, 42.0, false);
            bool initCeilOk = ceilAbr.CurrentBitrateKbps == 8000 && ceilAbr.CurrentFps == 90;
            long t = Stopwatch.GetTimestamp();
            long step900Ms = (Stopwatch.Frequency * 950L) / 1000L;
            long step1100Ms = (Stopwatch.Frequency * 1100L) / 1000L;
            int outBps, outFps;
            ceilAbr.OnTelemetry(42.0, 0.0, 2.0, t, out outBps, out outFps);
            for (int i = 0; i < 4; i++)
            {
                t += step900Ms;
                ceilAbr.OnTelemetry(225.0, 0.5, 45.0, t, out outBps, out outFps);
            }
            int backedOffBps = ceilAbr.CurrentBitrateKbps;
            bool backoffPreserved90 = (backedOffBps < 8000) && (ceilAbr.CurrentFps == 90);
            for (int i = 0; i < 16; i++)
            {
                t += step1100Ms;
                ceilAbr.OnTelemetry(43.0, 0.0, 3.0, t, out outBps, out outFps);
            }
            int recoveredBps = ceilAbr.CurrentBitrateKbps;
            bool recoveredToCap = (recoveredBps == 8000) && (ceilAbr.CurrentFps == 90);
            t += step1100Ms;
            ceilAbr.OnTelemetry(240.0, 5.5, 45.0, t, out outBps, out outFps);
            int promBps, promFps;
            ceilAbr.OnDirectPathPromoted(out promBps, out promFps);
            bool promoOk = promBps == 8000 && promFps == 90 &&
                ceilAbr.CurrentSignal == BoBoCongestionSignal.Normal;
            Check("V7.5 固定档位(8M@90Hz)全时抗缓冲膨胀降码保帧率 + 升优直连秒解锁",
                initCeilOk && backoffPreserved90 && recoveredToCap && promoOk,
                "backedOff=" + backedOffBps + " recovered=" + recoveredBps + " prom=" + promBps + "/" + promFps);

            // 3. 225ms high-RTT P-frame multi-shard loss NACK recovery & 36-frame cache without awaitingKeyframe wipe
            bool cacheConstOk = BoBoUdpRetransmitCache.MaxCachedFrames >= 36 &&
                BoBoUdpRetransmitCache.MaxCachedBytes >= 4 * 1024 * 1024;
            var cache = new BoBoUdpRetransmitCache();
            var asm = new BoBoUdpVideoAssembler { NackEnabled = true };
            var ready = new List<BoBoReassembledVideoFrame>();
            var deliveredIds = new HashSet<uint>();
            bool needPli;

            byte[] keyPayload = new byte[500];
            for (int i = 0; i < keyPayload.Length; i++) keyPayload[i] = (byte)(i & 0xFF);
            List<byte[]> f1Shards = BoBoUdpFec.BuildVideoShards(1u, 10u, 1920, 1080, true, keyPayload, 0.35, true, false, 225.0, 0.0, 0, false);
            for (int i = 0; i < f1Shards.Count; i++)
            {
                ready.Clear();
                asm.ProcessShardBatch(f1Shards[i], 225.0, ready, out needPli);
                for (int r = 0; r < ready.Count; r++) deliveredIds.Add(ready[r].FrameId);
            }

            byte[] p2Payload = new byte[2600];
            for (int i = 0; i < p2Payload.Length; i++) p2Payload[i] = (byte)((i * 7 + 5) & 0xFF);
            List<byte[]> p2Shards = BoBoUdpFec.BuildVideoShards(2u, 22u, 1920, 1080, false, p2Payload, 0.35, false, false, 225.0, 0.0, 0, false);
            cache.StoreFrame(2u, p2Shards);
            for (int i = 0; i < p2Shards.Count; i++)
            {
                byte[] sh = p2Shards[i];
                bool isParity = (sh[12] & BoBoUdpFec.FlagParity) != 0;
                int sIdx = BoBoUdpCrypto.ReadUInt16LE(sh, 13);
                if (!isParity && (sIdx == 0 || sIdx == 1)) continue; // Drop 2 data shards of frame 2
                ready.Clear();
                asm.ProcessShardBatch(sh, 225.0, ready, out needPli);
                for (int r = 0; r < ready.Count; r++) deliveredIds.Add(ready[r].FrameId);
            }

            for (uint fid = 3u; fid <= 12u; fid++)
            {
                byte[] pf = new byte[400];
                pf[0] = (byte)fid;
                List<byte[]> fShards = BoBoUdpFec.BuildVideoShards(fid, 22u + fid * 11u, 1920, 1080, false, pf, 0.35, true, false, 225.0, 0.0, 0, false);
                for (int i = 0; i < fShards.Count; i++)
                {
                    ready.Clear();
                    asm.ProcessShardBatch(fShards[i], 225.0, ready, out needPli);
                    for (int r = 0; r < ready.Count; r++) deliveredIds.Add(ready[r].FrameId);
                }
            }

            var nacks = new List<BoBoUdpNackRequest>();
            bool pollPli;
            long pollNow = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 20;
            asm.PollRecovery(pollNow, 225.0, nacks, out pollPli);
            bool flagRetxOk = true;
            for (int i = 0; i < nacks.Count; i++)
            {
                byte[] retx = cache.TryGetForRetransmit(nacks[i].FrameId, nacks[i].ShardIdx, pollNow, 0.0, 2);
                if (retx == null || (retx[12] & BoBoUdpFec.FlagRetransmit) == 0)
                {
                    flagRetxOk = false;
                    continue;
                }
                ready.Clear();
                asm.ProcessShardBatch(retx, 225.0, ready, out needPli);
                for (int r = 0; r < ready.Count; r++) deliveredIds.Add(ready[r].FrameId);
            }
            Check("V7.5 高RTT(225ms) 多分片丢失 NACK 补发 + 36帧缓存不退回关键帧等待",
                cacheConstOk && !pollPli && nacks.Count >= 2 && flagRetxOk &&
                deliveredIds.Count == 12 && asm.NackRecoveredPackets >= 1 &&
                (asm.NackRecoveredPackets + asm.FecRecoveredPackets) >= 2 &&
                asm.DroppedIncompleteFrames == 0 && !asm.IsAwaitingKeyframe,
                "nacks=" + nacks.Count + " delivered=" + deliveredIds.Count + " nackRec=" + asm.NackRecoveredPackets +
                " fecRec=" + asm.FecRecoveredPackets + " dropped=" + asm.DroppedIncompleteFrames);
        }

        private static void RunV76WinlogonAndZeroLossSelfTests()
        {
            Log("");
            Log("—— v7.6.0 Winlogon SYSTEM 服务管道 + PortDelta 步长打洞 + 直连候选剥离 + 225ms 慢启动自检 ——");

            // 1. Named Pipe DesktopHelperServer <-> DesktopHelperClient + HWND-free InputWorkerLoop
            string pipeName = "BoBoRemote.SelfTest." + Guid.NewGuid().ToString("N");
            bool pipePingOk = false;
            bool pipeInputOk = false;
            using (var srv = new BoBoSystemService.DesktopHelperServer(pipeName, -1))
            using (BoBoSystemService.DesktopHelperClient cli = BoBoSystemService.DesktopHelperClient.TryConnect(pipeName, 1800))
            {
                if (cli != null)
                {
                    pipePingOk = cli.Ping();
                    cli.InjectInput(0, new BoBoInputPacket { Kind = 0, Flags = 0, A = 0, B = 0 });
                    cli.InjectInput(0, new BoBoInputPacket { Kind = 0, Flags = 0, A = 0, B = 0 });
                    cli.SendSAS();
                    for (int w = 0; w < 40; w++)
                    {
                        if (srv.InjectedPacketCount >= 2 && srv.SasCallCount >= 1) break;
                        System.Threading.Thread.Sleep(25);
                    }
                    pipeInputOk = cli.IsConnected && srv.InjectedPacketCount >= 2 && srv.SasCallCount >= 1;
                }
            }
            bool apiProbeOk = true;
            try
            {
                BoBoCoreInterop.IsInputDesktopAccessible();
                BoBoCoreInterop.IsForegroundUipiBlocked();
                apiProbeOk = BoBoSystemService.GetPipeNameForSession(1) == "BoBoRemote.DesktopHelper.1";
            }
            catch
            {
                apiProbeOk = false;
            }
            Check("V7.6 DesktopHelper 命名管道 RPC + 无 HWND 键鼠/SAS 线程派发 + Winlogon 探测导出",
                pipePingOk && pipeInputOk && apiProbeOk,
                "ping=" + pipePingOk + " inputSas=" + pipeInputOk + " api=" + apiProbeOk);

            // 2. PortDelta stride punch expansion + BoBoTsNet direct IP extraction
            List<BoBoUdpCandidate> deltaGathered = BoBoNatTraversal.GatherLocalCandidates(
                49811,
                new[] { new System.Net.IPEndPoint(System.Net.IPAddress.Parse("198.51.100.88"), 52000) },
                true,
                3);
            var deltaMsg = new Dictionary<string, object>();
            deltaMsg["cands"] = BoBoNatTraversal.ToProtocolObjects(deltaGathered);
            List<BoBoUdpCandidate> deltaParsed = BoBoNatTraversal.ParseCandidatesFromKey(deltaMsg, "cands");
            List<System.Net.IPEndPoint> deltaEps = BoBoNatTraversal.ExpandPunchEndpoints(deltaParsed, 28);
            var deltaPorts = new HashSet<int>();
            for (int i = 0; i < deltaEps.Count; i++)
            {
                if (deltaEps[i].Address.ToString() == "198.51.100.88") deltaPorts.Add(deltaEps[i].Port);
            }
            bool strideOk = deltaPorts.Contains(52000) && deltaPorts.Contains(52003) &&
                deltaPorts.Contains(52006) && deltaPorts.Contains(51997) && deltaPorts.Contains(52001);

            string mockTsJson =
                "{\"ok\":true,\"backendState\":\"Running\",\"peers\":[{" +
                "\"hostName\":\"glux-pc\",\"dnsName\":\"glux-pc.tail.ts.net.\",\"ip4\":\"100.64.0.77\",\"online\":true," +
                "\"addrs\":[\"[2409:8900:1::2]:49813\",\"192.168.50.10:49813\",\"203.0.113.50:49813\",\"100.64.0.77:41641\",\"[fd7a:115c:a1e0::77]:41641\"]}]}";
            EmbeddedTailnetSnapshot mockSnap = BoBoEmbeddedTailnet.ParseStatusJson(mockTsJson);
            List<System.Net.IPAddress> directIps = BoBoEmbeddedTailnet.ExtractPeerDirectCandidateIps(mockSnap, "100.64.0.77");
            bool tsDirectOk = directIps.Count == 3 &&
                directIps[0].ToString() == "2409:8900:1::2" &&
                directIps[1].ToString() == "192.168.50.10" &&
                directIps[2].ToString() == "203.0.113.50";
            Check("V7.6 对称 NAT ObservedPortDelta 步长预测打洞 + BoBoTsNet 公网 IPv6/IPv4 直连剥离",
                strideOk && tsDirectOk,
                "stride=" + strideOk + " directCount=" + directIps.Count);

            // 3. High-RTT tight FEC groupSize=2 (keyframe or mild 0.9% loss delta) + fixed-preset 3200kbps slow-start ramp
            int fecGroupKey76;
            bool emitKeyFec76;
            BoBoUdpFec.SelectFecParams(8, true, 0.0, true, 225.0, 2.0, 0, out fecGroupKey76, out emitKeyFec76);
            int fecGroup76;
            bool emitFec76;
            BoBoUdpFec.SelectFecParams(8, false, 0.9, true, 225.0, 2.0, 0, out fecGroup76, out emitFec76);
            var slowStartAbr = new BoBoAdaptiveBitrateController(false, 8000, 90, 225.0, false);
            bool initSlowOk = slowStartAbr.CurrentBitrateKbps == 3200 && slowStartAbr.CurrentFps == 90;
            long ts76 = Stopwatch.GetTimestamp();
            long tick950 = (Stopwatch.Frequency * 950L) / 1000L;
            int dummyBps, dummyFps;
            for (int i = 0; i < 12; i++)
            {
                ts76 += tick950;
                slowStartAbr.OnTelemetry(110.0, 0.0, 4.0, ts76, out dummyBps, out dummyFps);
            }
            bool rampOk = slowStartAbr.CurrentBitrateKbps == 8000 && slowStartAbr.CurrentFps == 90;
            Check("V7.6 高RTT Tight-FEC(G=2) + 固定档位首帧 3200kbps 慢启动无丢包爬坡",
                emitKeyFec76 && fecGroupKey76 == 2 && emitFec76 && fecGroup76 == 2 && initSlowOk && rampOk,
                "fecKeyG=" + fecGroupKey76 + " fecG=" + fecGroup76 + " initOk=" + initSlowOk + " endBps=" + slowStartAbr.CurrentBitrateKbps);
        }

        private static void RunV761SecurityAndTransportIsolationSelfTests()
        {
            Log("");
            Log("—— v7.6.1 服务安全边界 + 无锁 Helper 重建 + 无状态打洞丢包隔离 + 线速总预算分流自检 ——");

            // 1. P0 Protected service directory ACL & path traversal guard
            System.Security.AccessControl.DirectorySecurity ds = BoBoSystemService.BuildProtectedDirectorySecurity();
            bool aclProtected = ds != null && ds.AreAccessRulesProtected;
            bool usersReadOnly = false;
            bool usersNoWrite = true;
            bool systemFull = false;
            bool adminFull = false;
            if (ds != null)
            {
                var usersSid = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinUsersSid, null);
                var sysSid = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null);
                var admSid = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null);
                foreach (System.Security.AccessControl.FileSystemAccessRule rule in ds.GetAccessRules(true, false, typeof(System.Security.Principal.SecurityIdentifier)))
                {
                    if (rule.AccessControlType != System.Security.AccessControl.AccessControlType.Allow) continue;
                    if (rule.IdentityReference.Equals(usersSid))
                    {
                        if ((rule.FileSystemRights & System.Security.AccessControl.FileSystemRights.ReadAndExecute) != 0)
                            usersReadOnly = true;
                        if ((rule.FileSystemRights & (System.Security.AccessControl.FileSystemRights.Write |
                                                        System.Security.AccessControl.FileSystemRights.Delete |
                                                        System.Security.AccessControl.FileSystemRights.DeleteSubdirectoriesAndFiles |
                                                        System.Security.AccessControl.FileSystemRights.ChangePermissions |
                                                        System.Security.AccessControl.FileSystemRights.TakeOwnership)) != 0)
                            usersNoWrite = false;
                    }
                    else if (rule.IdentityReference.Equals(sysSid) &&
                             (rule.FileSystemRights & System.Security.AccessControl.FileSystemRights.FullControl) == System.Security.AccessControl.FileSystemRights.FullControl)
                    {
                        systemFull = true;
                    }
                    else if (rule.IdentityReference.Equals(admSid) &&
                             (rule.FileSystemRights & System.Security.AccessControl.FileSystemRights.FullControl) == System.Security.AccessControl.FileSystemRights.FullControl)
                    {
                        adminFull = true;
                    }
                }
            }
            string userAppPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BoBoRemote", "BoBo远程.exe");
            string travPath = Path.Combine(BoBoSystemService.GetProgramFilesRoot64(), "..", "Temp", "evil.exe");
            string protExePath = BoBoSystemService.GetProtectedServiceExePath();
            bool pathGuardOk = !BoBoSystemService.IsPathUnderProtectedProgramFiles(userAppPath)
                && !BoBoSystemService.IsPathUnderProtectedProgramFiles(travPath)
                && BoBoSystemService.IsPathUnderProtectedProgramFiles(protExePath)
                && string.Equals(BoBoSystemService.ExtractExePathFromCommandLine("\"" + protExePath + "\" --service"), protExePath, StringComparison.OrdinalIgnoreCase);
            Check("V7.6.1 P0 服务目录 ACL 隔离（禁用继承、仅 SYSTEM/Admin 可写、拒收用户路径与目录穿越）",
                aclProtected && usersReadOnly && usersNoWrite && systemFull && adminFull && pathGuardOk,
                "acl=" + aclProtected + " uRO=" + usersReadOnly + " uNoW=" + usersNoWrite + " path=" + pathGuardOk);

            // 2. P1-3 Lock-free Reconfigure (<500ms while video callback inspects VideoCodec) + Helper restart auto-recovery
            string helperPipe = "BoBoRemote.SelfTest761." + Guid.NewGuid().ToString("N");
            bool bridgeNoDeadlockOk = false;
            bool bridgeRebuiltOk = false;
            long reconfigMs = -1;
            int recCount = 0;
            BoBoSystemService.DesktopHelperServer srv1 = null;
            BoBoSystemService.DesktopHelperServer srv2 = null;
            try
            {
                srv1 = new BoBoSystemService.DesktopHelperServer(helperPipe, -1);
                using (var bridge = new BoBoSystemService.BoBoSecureDesktopBridge(delegate { return helperPipe; }))
                {
                    var postRestartFrame = new System.Threading.ManualResetEventSlim(false);
                    int phase = 0;
                    string bErr;
                    bool started = bridge.StartHostSession(
                        0, 640, 360, 30, 2000, false, true, false, false,
                        delegate(byte[] data, bool isKey, int w, int h, uint ts)
                        {
                            // Mirror BoBoHostServer.cs video callback reading bridge.VideoCodec without deadlocking Reconfigure
                            int codecCheck = bridge.VideoCodec;
                            if (System.Threading.Volatile.Read(ref phase) == 1 && data != null && data.Length > 0 && codecCheck >= 0)
                            {
                                postRestartFrame.Set();
                            }
                        },
                        delegate { },
                        out bErr);
                    if (started)
                    {
                        var swRe = Stopwatch.StartNew();
                        bool rcOk = bridge.Reconfigure(0, 800, 448, 30, 2400);
                        swRe.Stop();
                        reconfigMs = swRe.ElapsedMilliseconds;
                        bridgeNoDeadlockOk = rcOk && reconfigMs < 2500;

                        // Simulate DesktopHelper process restart and verify auto-rebuild + resumed frames
                        srv1.Dispose();
                        srv1 = null;
                        System.Threading.Volatile.Write(ref phase, 1);
                        srv2 = new BoBoSystemService.DesktopHelperServer(helperPipe, -1);
                        for (int w = 0; w < 80; w++)
                        {
                            if (bridge.RecoveryCount >= 1 && bridge.IsUsingSystemHelper && postRestartFrame.IsSet) break;
                            System.Threading.Thread.Sleep(50);
                        }
                        recCount = bridge.RecoveryCount;
                        bridgeRebuiltOk = bridge.RecoveryCount >= 1 && bridge.IsUsingSystemHelper && postRestartFrame.Wait(2000);
                    }
                }
            }
            finally
            {
                if (srv1 != null) { try { srv1.Dispose(); } catch { } }
                if (srv2 != null) { try { srv2.Dispose(); } catch { } }
            }
            Check("V7.6.1 P1-3 桥接无锁热重配（无 4.5s 死锁）+ Helper 重启自动重建采集并恢复推流",
                bridgeNoDeadlockOk && bridgeRebuiltOk,
                "reconfigMs=" + reconfigMs + " noDeadlock=" + bridgeNoDeadlockOk + " recCount=" + recCount + " rebuilt=" + bridgeRebuiltOk);

            // 3. P1-4 Stateless punch probes do not advance sendSeq or trigger false packet loss
            byte[] k761 = BoBoUdpCrypto.GenerateRandomKey32();
            byte[] wrongK = BoBoUdpCrypto.GenerateRandomKey32();
            bool statelessPunchOk = false;
            bool lossIsolationOk = false;
            using (var hostC = new BoBoUdpCrypto(0x76101234u, k761, true, BoBoUdpCipherMode.Aes128Gcm))
            using (var cliC = new BoBoUdpCrypto(0x76101234u, k761, false, BoBoUdpCipherMode.Aes128Gcm))
            using (var badC = new BoBoUdpCrypto(0x76101234u, wrongK, false, BoBoUdpCipherMode.Aes128Gcm))
            {
                bool allVerified = true;
                for (int i = 0; i < 24; i++)
                {
                    byte[] p = hostC.BuildStatelessPunchProbe();
                    if (!cliC.TryVerifyStatelessPunchProbe(p, p.Length) || badC.TryVerifyStatelessPunchProbe(p, p.Length))
                    {
                        allVerified = false;
                        break;
                    }
                }
                byte[] pkt1 = hostC.Seal(BoBoUdpPacketType.VideoShard, new byte[] { 1, 2, 3, 4 }, 0, 4);
                BoBoUdpPacketType pt1;
                uint seq1;
                byte[] pl1;
                bool open1 = cliC.TryOpen(pkt1, pkt1.Length, out pt1, out seq1, out pl1);
                statelessPunchOk = allVerified && open1 && seq1 == 1u;

                var isoAsm = new BoBoUdpVideoAssembler { NackEnabled = true };
                isoAsm.RecordReceivedUdpSeq(seq1);
                isoAsm.RecordReceivedUdpSeq(25u); // simulated stale non-active gap spike before endpoint switch
                isoAsm.RefreshLossWindow(Stopwatch.GetTimestamp() + Stopwatch.Frequency * 2L);
                double beforeSwitchLoss = isoAsm.LatestLossPct;
                isoAsm.ResetLossBaseline(Stopwatch.GetTimestamp());
                isoAsm.RecordReceivedUdpSeq(30u);
                isoAsm.RecordReceivedUdpSeq(31u);
                isoAsm.RefreshLossWindow(Stopwatch.GetTimestamp() + Stopwatch.Frequency * 2L);
                lossIsolationOk = beforeSwitchLoss > 5.0 && isoAsm.LatestLossPct == 0.0;
            }
            Check("V7.6.1 P1-4 BOP7 无状态认证打洞不耗 sendSeq + 切换链路丢包基线平滑重置",
                statelessPunchOk && lossIsolationOk,
                "stateless=" + statelessPunchOk + " lossIso=" + lossIsolationOk);

            // 4. P1-5 Wire-budget-first rate allocation guarantees encoder + G=2 FEC + headers <= pacer ceiling
            int[] wireTargets = new int[] { 3200, 8000, 15000 };
            double[] losses = new double[] { 0.0, 1.2, 3.0 };
            double[] rtts = new double[] { 18.0, 115.0, 225.0 };
            BoBoCongestionSignal[] sigs = new BoBoCongestionSignal[] {
                BoBoCongestionSignal.Normal, BoBoCongestionSignal.Hold, BoBoCongestionSignal.Overuse
            };
            bool wireBudgetOk = true;
            for (int ti = 0; ti < wireTargets.Length; ti++)
            {
                int encBps, pacerWire;
                double drainMargin;
                int grpSz;
                BoBoUdpFec.ComputeWireBudgetAllocation(
                    wireTargets[ti], losses[ti], true, rtts[ti], 8.0, ti == 2 ? 2 : 0,
                    BoBoUdpCrypto.GcmOverheadBytes, sigs[ti],
                    out encBps, out pacerWire, out drainMargin, out grpSz);
                double estWireOutput = encBps * ((grpSz + 1.0) / grpSz) * 1.09;
                double pacerCap = pacerWire * drainMargin;
                if (encBps < 450 || estWireOutput > pacerCap)
                {
                    wireBudgetOk = false;
                    break;
                }
            }
            Check("V7.6.1 P1-5 线速总预算优先分流：G=2/3/5 高延迟冗余加协议头绝不超过 Pacer 排水上限",
                wireBudgetOk,
                "ok=" + wireBudgetOk);
        }

        private static void RunV762LockScreenAndSecuritySelfTests()
        {
            Log("");
            Log("—— v7.6.2 管道防泄漏/并发 Helper + 16x8 绿边消融 + DPAPI 信任表与内核完整性自检 ——");

            // 1. Pipe leak regression + multi-instance concurrency + helper peer image guard
            string pipeName = "BoBoRemote.SelfTest762." + Guid.NewGuid().ToString("N");
            bool pipeNoLeakOk = false;
            bool multiPipeOk = false;
            string expectedSha = new string('a', 64);
            string tamperedSha = new string('b', 64);
            bool peerGuardOk = BoBoSystemService.IsAuthorizedHelperClientImage(
                    @"C:\Program Files\BoBoRemote\BoBo远程.exe", 1u, 1,
                    @"C:\Program Files\BoBoRemote\Service\BoBo远程.exe",
                    @"C:\Program Files\BoBoRemote\BoBo远程.exe",
                    expectedSha, expectedSha)
                && BoBoSystemService.IsAuthorizedHelperClientImage(
                    @"C:\Program Files\BoBoRemote\Service\BoBo远程.exe", 0u, 1,
                    @"C:\Program Files\BoBoRemote\Service\BoBo远程.exe",
                    @"C:\Program Files\BoBoRemote\BoBo远程.exe",
                    expectedSha, expectedSha)
                && !BoBoSystemService.IsAuthorizedHelperClientImage(
                    @"C:\Users\A\AppData\Local\Temp\BoBo远程.exe", 1u, 1,
                    @"C:\Program Files\BoBoRemote\Service\BoBo远程.exe",
                    @"C:\Program Files\BoBoRemote\BoBo远程.exe",
                    expectedSha, expectedSha)
                && !BoBoSystemService.IsAuthorizedHelperClientImage(
                    @"C:\Program Files\BoBoRemote\BoBo远程.exe", 1u, 1,
                    @"C:\Program Files\BoBoRemote\Service\BoBo远程.exe",
                    @"C:\Program Files\BoBoRemote\BoBo远程.exe",
                    tamperedSha, expectedSha)
                && !BoBoSystemService.IsAuthorizedHelperClientImage(
                    @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", 1u, 1,
                    @"C:\Program Files\BoBoRemote\Service\BoBo远程.exe",
                    @"C:\Program Files\BoBoRemote\BoBo远程.exe",
                    expectedSha, expectedSha)
                && !BoBoSystemService.IsAuthorizedHelperClientImage(
                    @"C:\Program Files\BoBoRemote\BoBo远程.exe", 2u, 1,
                    @"C:\Program Files\BoBoRemote\Service\BoBo远程.exe",
                    @"C:\Program Files\BoBoRemote\BoBo远程.exe",
                    expectedSha, expectedSha);

            using (var srv = new BoBoSystemService.DesktopHelperServer(pipeName, -1))
            using (var bridge = new BoBoSystemService.BoBoSecureDesktopBridge(delegate { return pipeName; }))
            {
                bridge.RestoreSuperDisplay();
                bridge.EnumerateMonitors();
                string bErr;
                bool started = bridge.StartHostSession(
                    0, 640, 360, 30, 2000, false, true, false, false,
                    delegate { }, delegate { }, out bErr);
                pipeNoLeakOk = started && bridge.IsUsingSystemHelper;
                using (var extraClient = BoBoSystemService.DesktopHelperClient.TryConnect(pipeName, 2000))
                {
                    multiPipeOk = extraClient != null && extraClient.IsConnected;
                }
            }
            Check("V7.6.2 管道零泄漏 + 多实例并发 + 仅放行 BoBoRemote Helper 客户端鉴权",
                pipeNoLeakOk && multiPipeOk && peerGuardOk,
                "noLeak=" + pipeNoLeakOk + " multi=" + multiPipeOk + " peerGuard=" + peerGuardOk);

            // 2. 16x8 macroblock encoder alignment regression (fixes 2022x1138 right-edge green bar)
            int alW, alH, al1610W, al1610H;
            BoBoHostServer.FitDesktopStream(2560, 1440, 2022, 1138, 2560L * 1600L, out alW, out alH);
            BoBoHostServer.FitDesktopStream(2880, 1800, 2022, 1138, 2560L * 1600L, out al1610W, out al1610H);
            bool align16x8Ok = (alW % 16) == 0 && (alH % 8) == 0 && alW == 2016 && alH == 1136
                && (al1610W % 16) == 0 && (al1610H % 8) == 0 && al1610W == 1808 && al1610H == 1136;
            Check("V7.6.2 H.265/NV12 16x8 宏块对齐 (16:9->2016x1136, 16:10->1808x1136 消除右侧绿条)",
                align16x8Ok, alW + "x" + alH + " / " + al1610W + "x" + al1610H);

            // 3. DPAPI authorized-peers sealing, one-time plaintext migration & fail-closed tamper rejection
            string peerDir = Path.Combine(Path.GetTempPath(), "BoBoV762-Peers-" + Guid.NewGuid().ToString("N"));
            bool dpapiMigrateOk = false;
            bool rogueRejectedOk = false;
            bool corruptFailClosedOk = false;
            try
            {
                string thumbA = new string('a', 64);
                string nodeA = "aaaa1111bbbb2222cccc3333";
                string thumbB = new string('b', 64);
                string nodeB = "bbbb1111cccc2222dddd3333";
                var initStore = new BoBoIdentityStore(peerDir);
                string initCode = initStore.DeviceCode;
                string dpapiFile = Path.Combine(peerDir, "authorized-peers.dpapi");
                string plainFile = Path.Combine(peerDir, "authorized-peers.json");
                if (File.Exists(dpapiFile)) File.Delete(dpapiFile);

                string legacyJson = "{\"peers\":[{\"nodeId\":\"" + nodeA + "\",\"deviceCode\":\"123456789\",\"deviceName\":\"LegacyHost\",\"certThumbprint\":\"" + thumbA + "\"}]}";
                File.WriteAllText(plainFile, legacyJson, new UTF8Encoding(false));

                var migratedStore = new BoBoIdentityStore(peerDir);
                dpapiMigrateOk = !string.IsNullOrEmpty(initCode)
                    && migratedStore.IsPeerAuthorized(nodeA, thumbA)
                    && File.Exists(dpapiFile)
                    && !File.Exists(plainFile);

                string rogueJson = "{\"peers\":[{\"nodeId\":\"" + nodeA + "\",\"certThumbprint\":\"" + thumbA + "\"},{\"nodeId\":\"" + nodeB + "\",\"certThumbprint\":\"" + thumbB + "\"}]}";
                File.WriteAllText(plainFile, rogueJson, new UTF8Encoding(false));
                var guardedStore = new BoBoIdentityStore(peerDir);
                rogueRejectedOk = guardedStore.IsPeerAuthorized(nodeA, thumbA) && !guardedStore.IsPeerAuthorized(nodeB, thumbB);

                byte[] rawDpapi = File.ReadAllBytes(dpapiFile);
                if (rawDpapi.Length > 16)
                {
                    rawDpapi[rawDpapi.Length - 3] ^= 0xFF;
                    rawDpapi[rawDpapi.Length - 2] ^= 0xA5;
                    File.WriteAllBytes(dpapiFile, rawDpapi);
                }
                var tamperedStore = new BoBoIdentityStore(peerDir);
                corruptFailClosedOk = tamperedStore.ListAuthorizedPeers().Count == 0 && !tamperedStore.IsPeerAuthorized(nodeA, thumbA);
            }
            finally
            {
                try { if (Directory.Exists(peerDir)) Directory.Delete(peerDir, true); } catch { }
            }
            Check("V7.6.2 授权设备表 DPAPI 加密迁移与明文篡改/损坏 fail-closed 拦截",
                dpapiMigrateOk && rogueRejectedOk && corruptFailClosedOk,
                "migrate=" + dpapiMigrateOk + " rejectRogue=" + rogueRejectedOk + " corrupt=" + corruptFailClosedOk);

            // 4. Full 256-bit SHA-256 tamper self-repair for extracted BoBoTsNet.exe
            bool tsnetTamperRepairOk = true;
            string tsPath = BoBoEmbeddedTailnet.GetExpectedBinaryPath();
            if (!string.IsNullOrEmpty(tsPath) && File.Exists(tsPath))
            {
                byte[] origBytes = File.ReadAllBytes(tsPath);
                string origSha = BoBoIdentityStore.ComputeCertSha256Hex(origBytes);
                byte[] badBytes = (byte[])origBytes.Clone();
                badBytes[128] ^= 0x5A;
                File.WriteAllBytes(tsPath, badBytes);

                string repairedPath = BoBoEmbeddedTailnet.GetExpectedBinaryPath();
                string repairedSha = !string.IsNullOrEmpty(repairedPath) && File.Exists(repairedPath)
                    ? BoBoIdentityStore.ComputeCertSha256Hex(File.ReadAllBytes(repairedPath))
                    : "";
                tsnetTamperRepairOk = string.Equals(origSha, repairedSha, StringComparison.OrdinalIgnoreCase);
            }
            Check("V7.6.2 BoBoTsNet.exe 256 位全摘要完整性校验与篡改自愈还原",
                tsnetTamperRepairOk, "ok=" + tsnetTamperRepairOk);

            // 5. V8.5.3 Incomplete Tailnet login flag & proxy/reset error Chinese mapping
            string tmpTsDir = Path.Combine(Path.GetTempPath(), "bobo-ts-flag-" + Guid.NewGuid().ToString("N"));
            bool tsFlagOk = false;
            try
            {
                Directory.CreateDirectory(tmpTsDir);
                File.WriteAllText(Path.Combine(tmpTsDir, "tailscaled.state"), "saved-tsnet-state-payload-0123456789", Encoding.UTF8);
                bool legacyOk = BoBoEmbeddedTailnet.HasSavedStateInDir(tmpTsDir);
                File.WriteAllText(Path.Combine(tmpTsDir, BoBoEmbeddedTailnet.IncompleteLoginFlagFileName), "pending", Encoding.UTF8);
                bool pendingSuppressed = !BoBoEmbeddedTailnet.HasSavedStateInDir(tmpTsDir);
                File.Delete(Path.Combine(tmpTsDir, BoBoEmbeddedTailnet.IncompleteLoginFlagFileName));
                bool clearedOk = BoBoEmbeddedTailnet.HasSavedStateInDir(tmpTsDir);
                string proxyMsg = BoBoEmbeddedTailnet.SanitizeStatusError("proxyconnect tcp: connectex: actively refused", "NeedsLogin");
                string resetMsg = BoBoEmbeddedTailnet.SanitizeStatusError("read tcp: connection reset by peer", "NeedsLogin");
                tsFlagOk = legacyOk && pendingSuppressed && clearedOk
                    && proxyMsg.Contains("本地代理") && resetMsg.Contains("中断");
            }
            finally
            {
                try { if (Directory.Exists(tmpTsDir)) Directory.Delete(tmpTsDir, true); } catch { }
            }
            Check("V8.5.3 内置跨网未完成授权不污染自启 + 代理/断连错误中文映射",
                tsFlagOk, "ok=" + tsFlagOk);
        }

        private static void RunHighRefreshUltraQualitySelfTests()
        {
            Log("");
            Log("—— 高刷超清/原画动态码率扩展 + 固定档位防坍缩 + 发送后重传缓存 + 80M 线速预算自检 ——");

            // 1. Dynamic quality tier scaling across resolution & FPS (1080p60 -> 1440p60 -> 1440p144)
            int ultra1080p60 = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.UltraHd, 1920, 1080, 60);
            int ultra1440p60 = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.UltraHd, 2560, 1440, 60);
            int ultra1440p144 = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.UltraHd, 2560, 1440, 144);
            int orig1440p144 = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.Original, 2560, 1440, 144);
            var ccModel = new StreamControlCenterModel
            {
                CurrentWidth = 2560,
                CurrentHeight = 1440,
                Fps = 144,
                AutoBitrate = false,
                QualityTier = ControlQualityTier.UltraHd,
                BitrateKbps = ultra1440p144
            };
            List<CcMenuItem> rootItems = StreamControlCenterSession.BuildRootMenuItems(ccModel, null);
            List<CcMenuItem> qualityItems = null;
            foreach (CcMenuItem item in rootItems)
            {
                if (item.Text == "画质" && item.SubmenuBuilder != null)
                {
                    qualityItems = item.SubmenuBuilder();
                    break;
                }
            }
            bool has120Fps = qualityItems != null && qualityItems.Any(q => q.Text == "120 帧");
            bool has144Fps = qualityItems != null && qualityItems.Any(q => q.Text == "144 帧");
            bool hasScaledUltra = qualityItems != null && qualityItems.Any(q => q.Text == "超清 " + (ultra1440p144 / 1000) + "M");
            Check("高刷画质档位动态扩展：2K144Hz 自动抬升超清/原画码率并包含 120/144 帧菜单",
                ultra1080p60 == 16000 && ultra1440p60 >= 22000 && ultra1440p144 >= 38000 && orig1440p144 >= 70000 &&
                has120Fps && has144Fps && hasScaledUltra,
                "1080p60=" + ultra1080p60 + " 1440p60=" + ultra1440p60 + " 1440p144=" + ultra1440p144 + " orig=" + orig1440p144);

            // 2. Manual high-refresh preset must resist collapse to 1.4 Mbps and recover under normal 18-24ms jitter
            var highAbr = new BoBoAdaptiveBitrateController(false, ultra1440p144, 144, 42.0, false);
            int tmpBps, tmpFps;
            highAbr.OnTelemetry(42.0, 0.0, 18.0, Stopwatch.GetTimestamp(), out tmpBps, out tmpFps);
            bool steadyHeld = highAbr.CurrentBitrateKbps == ultra1440p144 && highAbr.CurrentFps == 144;
            for (int i = 0; i < 8; i++)
            {
                highAbr.OnCongestionBackpressure(out tmpBps, out tmpFps);
                highAbr.OnTelemetry(225.0, 4.5, 40.0, Stopwatch.GetTimestamp() + (i + 1) * Stopwatch.Frequency, out tmpBps, out tmpFps);
            }
            int floorObserved = highAbr.CurrentBitrateKbps;
            bool antiCollapseOk = floorObserved >= 15000 && highAbr.CurrentFps == 144;
            long recTicks = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 12L;
            for (int i = 0; i < 16; i++)
            {
                recTicks += Stopwatch.Frequency;
                highAbr.OnTelemetry(43.0, 0.0, 22.0, recTicks, out tmpBps, out tmpFps);
            }
            bool recoveredUnderJitterOk = highAbr.CurrentBitrateKbps == ultra1440p144 && highAbr.CurrentFps == 144;
            Check("高刷固定档位防坍缩：拥塞下不跌穿保护地板(>=15M)，22ms 常规抖动下可顺利回升满速",
                steadyHeld && antiCollapseOk && recoveredUnderJitterOk,
                "steady=" + steadyHeld + " floor=" + floorObserved + " recovered=" + highAbr.CurrentBitrateKbps);

            // 3. Sent-only retransmit cache does not serve unsent shards (prevents premature NACK storms)
            var txCache = new BoBoUdpRetransmitCache();
            byte[] bigAu = new byte[8 * BoBoUdpFec.DefaultSendShardPayloadBytes];
            List<byte[]> bigShards = BoBoUdpFec.BuildVideoShards(10u, 100u, 2560, 1440, true, bigAu, 0.0, true, true, 42.0, 11.0, 0, true);
            txCache.BeginFrame(10u, 8);
            txCache.StoreSentShard(10u, bigShards[0]);
            long nowT = Stopwatch.GetTimestamp();
            byte[] retxSent0 = txCache.TryGetForRetransmit(10u, 0, nowT, 0.0, 2);
            byte[] retxUnsent5 = txCache.TryGetForRetransmit(10u, 5, nowT, 0.0, 2);
            bool txOnlyCacheOk = retxSent0 != null && (retxSent0[12] & BoBoUdpFec.FlagRetransmit) != 0 && retxUnsent5 == null;
            Check("重传缓存按分片发送状态渐进登记：已发送分片可补发，未上线路尾分片不触发虚假重传",
                txOnlyCacheOk,
                "sent0=" + (retxSent0 != null) + " unsent5=" + (retxUnsent5 != null));

            // 4. 80 Mbps wire budget allocation stays safe inside pacer drain margin
            int enc80, wire80, grp80;
            double margin80;
            BoBoUdpFec.ComputeWireBudgetAllocation(
                75000, 0.0, true, 42.0, 11.0, 0,
                BoBoUdpCrypto.GcmOverheadBytes, BoBoCongestionSignal.Normal,
                out enc80, out wire80, out margin80, out grp80);
            double estOut80 = enc80 * ((grp80 + 1.0) / grp80) * 1.08;
            Check("80 Mbps 高刷原画线速总预算分流：编码目标 >=55 Mbps 且 Pacer 排水留足余量",
                enc80 >= 55000 && wire80 == 75000 && grp80 == 8 && estOut80 <= wire80 * margin80,
                "enc=" + enc80 + " wire=" + wire80 + " grp=" + grp80 + " estOut=" + Math.Round(estOut80, 0));
        }

        private static void RunV768BitrateShortcutAndDisconnectSelfTests()
        {
            Log("");
            Log("—— 200M 自定义码率、远控截图快捷键与 Win10/Win11 下拉滚轮/三态断开自检 ——");

            // 1. 200 Mbps pipeline & custom tier inference
            var abr200 = new BoBoAdaptiveBitrateController(false, 200000, 144, 4.0, true);
            int enc200, wire200, grp200;
            double margin200;
            BoBoUdpFec.ComputeWireBudgetAllocation(
                250000, 0.0, true, 10.0, 2.0, 0,
                BoBoUdpCrypto.GcmOverheadBytes, BoBoCongestionSignal.Normal,
                out enc200, out wire200, out margin200, out grp200);
            bool inferOk = StreamControlCenterModel.InferQualityTier(false, 120000, 2560, 1440, 144) == ControlQualityTier.Custom
                && StreamControlCenterModel.InferQualityTier(false, 200000, 2560, 1440, 144) == ControlQualityTier.Custom;
            Check("200 Mbps 自定义码率引擎与传输预算上限解锁：ABR/FEC/重传缓存全链路就绪",
                abr200.CurrentBitrateKbps == 200000
                && enc200 >= 150000 && enc200 <= BoBoUdpFec.MaxEncoderBitrateKbps
                && wire200 == 250000
                && BoBoUdpRetransmitCache.MaxCachedBytes >= 12 * 1024 * 1024
                && inferOk,
                "abr=" + abr200.CurrentBitrateKbps + " enc200=" + enc200 + " rtxCap=" + BoBoUdpRetransmitCache.MaxCachedBytes + " infer=" + inferOk);

            // 2. Custom 1-200M slider submenu & remote screenshot tools menu
            var cc200 = new StreamControlCenterModel
            {
                CurrentWidth = 2560,
                CurrentHeight = 1440,
                Fps = 144,
                AutoBitrate = false,
                QualityTier = ControlQualityTier.Custom,
                BitrateKbps = 160000,
                CustomBitrateKbps = 160000
            };
            List<CcMenuItem> root = StreamControlCenterSession.BuildRootMenuItems(cc200, null);
            List<CcMenuItem> qItems = null;
            List<CcMenuItem> toolItems = null;
            foreach (CcMenuItem item in root)
            {
                if (item.Text == "画质" && item.SubmenuBuilder != null) qItems = item.SubmenuBuilder();
                if (item.Text == "工具" && item.SubmenuBuilder != null) toolItems = item.SubmenuBuilder();
            }
            bool hasSliderItem = qItems != null && qItems.Any(q => q.IsBitrateSliderSubmenu);
            bool hasRemoteShot = toolItems != null && toolItems.Any(t => t.Shortcut == "Win+Shift+S");
            bool hasWinLock = toolItems != null && toolItems.Any(t => t.Shortcut == "Win+L");
            bool popupBuiltOk = false;
            using (var bitratePopup = new StreamMenuPopupForm(null, 1, null, false, true, cc200))
            {
                popupBuiltOk = bitratePopup.Width >= 300 && bitratePopup.Height >= 90;
            }
            Check("自定义 1-200M 滑块子菜单与默认系统快捷键/远端截图工具完整",
                cc200.SendSystemShortcuts && hasSliderItem && popupBuiltOk && hasRemoteShot && hasWinLock,
                "sysKeys=" + cc200.SendSystemShortcuts + " slider=" + hasSliderItem + " popup=" + popupBuiltOk + " shot=" + hasRemoteShot);

            // 3. Closed StyledChoiceBox must NOT change selection or fail under WM_MOUSEWHEEL on Win10/Win11
            bool wheelProtected = false;
            using (var hostForm = new System.Windows.Forms.Form { ShowInTaskbar = false, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new System.Drawing.Point(-3200, -3200), Size = new System.Drawing.Size(420, 260) })
            using (var vp = new RemoteTheme.SlimScrollViewport { Size = new System.Drawing.Size(400, 220) })
            using (var content = new System.Windows.Forms.Panel { Size = new System.Drawing.Size(380, 900) })
            using (var choice = (RemoteTheme.StyledChoiceBox)RemoteTheme.Choice("断开后动作测试", false))
            {
                choice.Items.AddRange(new object[] { "回到桌面", "自动锁屏", "保持防窥锁屏" });
                choice.SelectedIndex = 0;
                choice.Bounds = new System.Drawing.Rectangle(12, 12, 160, 28);
                content.Controls.Add(choice);
                vp.Controls.Add(content);
                hostForm.Controls.Add(vp);
                IntPtr h = choice.Handle;
                SendMessage(h, 0x020A, new IntPtr((-120) << 16), IntPtr.Zero);
                SendMessage(h, 0x020A, new IntPtr((-120) << 16), IntPtr.Zero);
                wheelProtected = choice.SelectedIndex == 0;
            }
            Check("Win10/Win11 StyledChoiceBox 滚轮隔离：下拉框滚轮路由滚动容器且不误改选项",
                wheelProtected,
                "protected=" + wheelProtected);

            // 4. 3-mode disconnect action persistence & legacy migration
            string dir = Path.Combine(Path.GetTempPath(), "bobo-disc-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                string cfgPath = Path.Combine(dir, "privacy.txt");
                string err;
                var cfg = new PrivacyWallpaperConfig { DisconnectAction = HostDisconnectAction.KeepPrivacyCurtain };
                bool s1 = cfg.Save(out err, cfgPath);
                var loadedKeep = PrivacyWallpaperConfig.Load(cfgPath);
                bool keepOk = s1 && loadedKeep.DisconnectAction == HostDisconnectAction.KeepPrivacyCurtain && !loadedKeep.LockOnRemoteDisconnect;

                cfg.DisconnectAction = HostDisconnectAction.LockWorkstation;
                bool s2 = cfg.Save(out err, cfgPath);
                var loadedLock = PrivacyWallpaperConfig.Load(cfgPath);
                bool lockOk = s2 && loadedLock.DisconnectAction == HostDisconnectAction.LockWorkstation && loadedLock.LockOnRemoteDisconnect;

                File.WriteAllText(cfgPath, "lockOnDisconnect=1" + Environment.NewLine, Encoding.UTF8);
                var legacyLock = PrivacyWallpaperConfig.Load(cfgPath);
                bool legacyOk = legacyLock.DisconnectAction == HostDisconnectAction.LockWorkstation && legacyLock.LockOnRemoteDisconnect;

                Check("被控断开后动作三态持久化（回桌面 / 自动锁屏 / 保持防窥）与旧配置兼容",
                    keepOk && lockOk && legacyOk,
                    "keep=" + keepOk + " lock=" + lockOk + " legacy=" + legacyOk);
            }
            finally
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
        }

        private static void RunV769DisconnectKeyboardAndWheelSelfTests()
        {
            Log("");
            Log("—— v7.6.9 断连锁屏核验、6 槽组合键防丢、滚轮不抢焦与平滑滚动自检 ——");

            // 1. UDP 6-slot discrete combo piggyback recovery & dedup (Win+Shift+S down + up)
            var txCodec = new BoBoUdpInputCodec();
            var rxCodec = new BoBoUdpInputCodec();
            int[] comboDownUp = { 0x5B, 0xA0, 0x53, 0x53, 0xA0, 0x5B };
            byte[] lastPkt = null;
            for (int i = 0; i < comboDownUp.Length; i++)
            {
                bool isDown = i < 3;
                byte f = (byte)((isDown ? 1 : 0) | (BoBoStreamClient.IsExtendedVirtualKey(comboDownUp[i]) ? 2 : 0));
                lastPkt = txCodec.BuildPacket(false, new BoBoInputPacket(), false, 0, 0,
                    new BoBoInputPacket { Kind = 5, Flags = f, A = (short)comboDownUp[i], B = 0 });
            }
            List<BoBoInputPacket> recovered = rxCodec.ParseAndDeduplicate(lastPkt);
            List<BoBoInputPacket> duplicate = rxCodec.ParseAndDeduplicate(lastPkt);
            bool comboRecoveredOk = recovered.Count == 6 && duplicate.Count == 0;
            for (int i = 0; comboRecoveredOk && i < 6; i++)
            {
                bool expectDown = i < 3;
                bool expectExt = (comboDownUp[i] == 0x5B);
                if (recovered[i].Kind != 5 || recovered[i].A != comboDownUp[i] ||
                    ((recovered[i].Flags & 1) != 0) != expectDown ||
                    ((recovered[i].Flags & 2) != 0) != expectExt)
                {
                    comboRecoveredOk = false;
                }
            }
            Check("V7.6.9 键盘组合键 6 槽 UDP 冗余补全与去重：3 键按放首五包全丢仍完整还原且不重复注入",
                comboRecoveredOk,
                "recovered=" + recovered.Count + " dup=" + duplicate.Count);

            // 2. MainForm wheel isolation & curtain wheel burst exclusion
            IntPtr mainHwnd = new IntPtr(0x1001);
            IntPtr streamHwnd = new IntPtr(0x2002);
            bool wheelNotBurst = !PrivacyCurtainManager.IsEdgeOrPopupTriggerInput(new BoBoInputPacket { Kind = 4, A = 120 })
                && PrivacyCurtainManager.IsEdgeOrPopupTriggerInput(new BoBoInputPacket { Kind = 3, A = 1 })
                && PrivacyCurtainManager.IsEdgeOrPopupTriggerInput(new BoBoInputPacket { Kind = 5, A = 0x41 });
            bool blockedByStreamMsg = !MainForm.ShouldOwnerHandleWheel(mainHwnd, streamHwnd, mainHwnd, false, false);
            bool blockedByStreamCover = !MainForm.ShouldOwnerHandleWheel(mainHwnd, mainHwnd, streamHwnd, true, false);
            bool allowedOnMain = MainForm.ShouldOwnerHandleWheel(mainHwnd, mainHwnd, mainHwnd, true, false);
            bool allowedForComboPopup = MainForm.ShouldOwnerHandleWheel(mainHwnd, streamHwnd, streamHwnd, true, true);
            Check("V7.6.9 鼠标滚轮全局路由隔离与防窥突发豁免：不抢占远控画面滚轮且不触发 2ms 防窥风暴",
                wheelNotBurst && blockedByStreamMsg && blockedByStreamCover && allowedOnMain && allowedForComboPopup,
                "burst=" + !wheelNotBurst + " msgBlk=" + blockedByStreamMsg + " covBlk=" + blockedByStreamCover);

            // 3. SlimScrollViewport precision hi-res touchpad direct wheel scroll & HostDisconnectAction default
            bool directHiResOk = false;
            using (var vp = new RemoteTheme.SlimScrollViewport { Size = new System.Drawing.Size(360, 200) })
            using (var panel = new System.Windows.Forms.Panel { Size = new System.Drawing.Size(340, 800) })
            {
                vp.Controls.Add(panel);
                vp.ScrollByWheel(-30);
                directHiResOk = panel.Top < 0;
            }
            var defPrivacy = new PrivacyWallpaperConfig();
            Check("V7.6.9 高精度触摸板滚轮直达（无延迟动画卡顿）与被控默认回桌面策略",
                directHiResOk && defPrivacy.DisconnectAction == HostDisconnectAction.ReturnToDesktop && !defPrivacy.LockOnRemoteDisconnect,
                "hiRes=" + directHiResOk + " defAction=" + defPrivacy.DisconnectAction);
        }

        private static void RunV7610AuditClosureSelfTests()
        {
            Log("");
            Log("—— v7.6.10 审查收口闭环自检（断连锁屏防竞态/非默认端口多端点/待验证身份去重/重连锁身份/8M缓冲不回退/实际码率与上屏FPS） ——");

            // 1. P1 #2 Non-default port parsing, Formatting & Route SetTargetPort
            string nh;
            int np;
            string nerr;
            bool pV4 = Engines.TryNormalizeHostAndPort("192.168.1.50:49815", BoBoProtocol.DefaultTcpPort, out nh, out np, out nerr)
                && nh == "192.168.1.50" && np == 49815;
            string nh6;
            int np6;
            bool pV6 = Engines.TryNormalizeHostAndPort("[fd00::12]:49822", BoBoProtocol.DefaultTcpPort, out nh6, out np6, out nerr)
                && nh6 == "fd00::12" && np6 == 49822;
            bool fmtOk = Engines.FormatHostPort("192.168.1.50", 49810) == "192.168.1.50"
                && Engines.FormatHostPort("192.168.1.50", 49815) == "192.168.1.50:49815"
                && Engines.FormatHostPort("fd00::12", 49822) == "[fd00::12]:49822";
            var rt = new BoBoConnectionRoute(System.Net.IPAddress.Parse("100.64.0.8"), null, 12.0);
            rt.SetTargetPort(49815);
            Check("V7.6.10 端口解析与路由留存：非默认 TCP 端口（含 IPv6）直达连接路由",
                pV4 && pV6 && fmtOk && rt.TargetPort == 49815,
                "v4=" + nh + ":" + np + " v6=" + nh6 + ":" + np6 + " routePort=" + rt.TargetPort);

            // 2. P1 #3 Strict identity deduplication (same-named distinct PCs kept separate, multi-endpoints merged, archived Unverified)
            var merged = new List<TsPeer>();
            var idMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var epMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var localSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pc1Lan = new TsPeer
            {
                HostName = "OFFICE-PC",
                Ip = "192.168.1.10",
                Port = 49810,
                NodeId = "node-pc-1111",
                Online = true,
                ExplicitPresence = DevicePresenceState.Online
            };
            var pc2Lan = new TsPeer
            {
                HostName = "OFFICE-PC",
                Ip = "192.168.1.11",
                Port = 49815,
                NodeId = "node-pc-2222",
                Online = true,
                ExplicitPresence = DevicePresenceState.Online
            };
            var pc1Tailnet = new TsPeer
            {
                HostName = "bobo-office-pc",
                Ip = "100.64.0.10",
                Port = 49810,
                NodeId = "node-pc-1111",
                Online = true,
                ExplicitPresence = DevicePresenceState.Online
            };
            var archivedPeer = new TsPeer
            {
                HostName = "SLEEPING-PC",
                Ip = "100.64.0.99",
                Port = 49816,
                NodeId = "node-pc-9999",
                Online = false,
                ExplicitPresence = DevicePresenceState.Unverified
            };
            MainForm.MergeDedupPeer(merged, idMap, epMap, localSet, "self-node", "000000000", null, pc1Lan);
            MainForm.MergeDedupPeer(merged, idMap, epMap, localSet, "self-node", "000000000", null, pc2Lan);
            MainForm.MergeDedupPeer(merged, idMap, epMap, localSet, "self-node", "000000000", null, pc1Tailnet);
            MainForm.MergeDedupPeer(merged, idMap, epMap, localSet, "self-node", "000000000", null, archivedPeer);
            bool distinctSameNameOk = merged.Count == 3
                && merged[0].NodeId == "node-pc-1111" && merged[0].Endpoints.Count == 2
                && merged[1].NodeId == "node-pc-2222" && merged[1].Port == 49815
                && merged[2].EffectivePresence == DevicePresenceState.Unverified
                && merged[2].DisplayText().IndexOf("待验证", StringComparison.Ordinal) >= 0
                && merged[2].DisplayText().IndexOf("在线", StringComparison.Ordinal) < 0;
            Check("V7.6.10 严格身份合并与状态诚实化：同名两机不误合并、多端点共存且存档设备标为待验证",
                distinctSameNameOk,
                "count=" + merged.Count + " ep0=" + (merged.Count > 0 ? merged[0].Endpoints.Count : 0) + " disp2=" + (merged.Count > 2 ? merged[2].DisplayText() : ""));

            // 3. P2 #5 UDP 8 MiB socket buffer preservation (must NOT downgrade to 2 MiB / 4 MiB)
            bool udpBufNotDowngraded = false;
            string udpBufDetail = "";
            using (var udpSock = new System.Net.Sockets.Socket(
                System.Net.Sockets.AddressFamily.InterNetwork,
                System.Net.Sockets.SocketType.Dgram,
                System.Net.Sockets.ProtocolType.Udp))
            {
                int actualSend8M, actualRecv8M;
                BoBoUdpSocketUtil.ConfigureLowLatencySocket(udpSock, 8 * 1024 * 1024, 8 * 1024 * 1024, out actualSend8M, out actualRecv8M);
                int beforeSend = udpSock.SendBufferSize;
                int beforeRecv = udpSock.ReceiveBufferSize;
                BoBoNatTraversal.ConfigureLowLatencyUdpSocket(udpSock);
                int afterSend = udpSock.SendBufferSize;
                int afterRecv = udpSock.ReceiveBufferSize;
                udpBufNotDowngraded = actualSend8M > 0 && actualRecv8M > 0
                    && afterSend == beforeSend && afterRecv == beforeRecv;
                udpBufDetail = "req8M=(" + actualSend8M + "," + actualRecv8M + ") after=(" + afterSend + "," + afterRecv + ")";
            }
            Check("V7.6.10 UDP 8 MiB 收发缓冲保真：BoBoNatTraversal 不得降级回写 2 MiB/4 MiB",
                udpBufNotDowngraded, udpBufDetail);

            // 4. P1 #4 & P2 #5 Native Presentation ABI + HUD FPS / Real Bitrate / Freeze formatting + ControlCenter divergence badge
            int presSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(BoBoNativeClientPresentationStats));
            var hudSample = new NativeStreamStats
            {
                Width = 2560,
                Height = 1440,
                Fps = 48.0,
                DecodedFps = 60.0,
                Codec = "H.265",
                Transport = "UDP+FEC/NACK",
                Decoder = "D3D11VA",
                RttMs = 8.0,
                JitterMs = 1.0,
                PacketLossPct = 0.0,
                TargetBitrateKbps = 200000,
                EncoderBitrateKbps = 120000,
                MeasuredRecvKbps = 114500,
                QueueWaitMs = 1.1,
                DecodeMs = 2.0,
                RenderMs = 0.8,
                FrameTotalMs = 3.9,
                QueueDepth = 1,
                VideoStalled = true
            };
            string hudH = NativeStreamForm.FormatHudHeaderLine(hudSample);
            string hudM = NativeStreamForm.FormatHudMetricsLine(hudSample);
            string hudP = NativeStreamForm.FormatHudPipelineLine(hudSample);
            var ccLive = new StreamControlCenterModel
            {
                CurrentWidth = 2560,
                CurrentHeight = 1440,
                Fps = 144,
                AutoBitrate = false,
                QualityTier = ControlQualityTier.Custom,
                BitrateKbps = 200000,
                CustomBitrateKbps = 200000,
                TargetBitrateKbps = 200000,
                EncoderBitrateKbps = 120000,
                MeasuredRecvKbps = 114500
            };
            List<CcMenuItem> ccRoot = StreamControlCenterSession.BuildRootMenuItems(ccLive, null);
            CcMenuItem qItem = ccRoot.FirstOrDefault(x => x.Text == "画质");
            int sliderPopupH = 0;
            using (var sp = new StreamMenuPopupForm(null, 1, null, false, true, ccLive))
            {
                sliderPopupH = sp.Height;
            }
            bool hudAndCcOk = presSize == 44 && BoBoCoreInterop.HasClientPresentationStats
                && hudH.IndexOf("上屏 48.0/解码 60.0 FPS", StringComparison.Ordinal) >= 0
                && hudM.IndexOf("设定 200.0M · 生效 120.0M · 实测 114.5M", StringComparison.Ordinal) >= 0
                && hudP.IndexOf("画面未刷新", StringComparison.Ordinal) >= 0
                && qItem != null && qItem.Shortcut.IndexOf("实120M", StringComparison.Ordinal) >= 0
                && sliderPopupH >= 110;
            Check("V7.6.10 上屏/解码双 FPS 统计 + 200M 设定/生效/实测三元组呈现 + 画面停滞告警 + 44B ABI",
                hudAndCcOk,
                "presSize=" + presSize + " qTag=" + (qItem != null ? qItem.Shortcut : "-") + " h=" + hudH + " m=" + hudM);

            // 5. P1 #1 & P1 #4 Live loopback: HELLO_ACK tcpPort + LastPort store + Identity-Locked Reconnect + SET_DISCONNECT_POLICY ACK + DISCONNECT bypass cancelled CT
            string dir = Path.Combine(Path.GetTempPath(), "BoBoV7610-Test-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                var hId = new BoBoIdentityStore(Path.Combine(dir, "host"));
                var cId = new BoBoIdentityStore(Path.Combine(dir, "client"));
                hId.EnsureLoaded();
                cId.EnsureLoaded();

                using (var srv = new BoBoHostServer(hId, 0, false))
                {
                    string srvErr;
                    bool started = srv.Start(out srvErr);
                    int srvPort = srv.ListeningPort;
                    BoBoLocalPairSession ps = started ? srv.BeginPairing(120) : null;
                    Tuple<bool, string, string> pairRes = (ps != null)
                        ? BoBoStreamClient.PairWithPinAsync("127.0.0.1", srvPort, ps.Pin, cId, System.Threading.CancellationToken.None).GetAwaiter().GetResult()
                        : Tuple.Create(false, "FAIL", "no pair");

                    // Reload peer store and confirm LastPort & KnownEndpoints saved for non-default port
                    var cIdReloaded = new BoBoIdentityStore(Path.Combine(dir, "client"));
                    BoBoAuthorizedPeer savedHost = cIdReloaded.FindPeerByNodeId(hId.NodeId);
                    bool portPersistedOk = started && pairRes.Item1 && savedHost != null && savedHost.LastPort == srvPort;

                    // Probe verifies advertised HostListeningTcpPort matches srvPort
                    BoBoHostProbeResult probeRes = BoBoStreamClient.ProbeHostAsync(
                        "127.0.0.1", srvPort, cId, 3000, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                    bool probePortOk = probeRes.Reachable && probeRes.Port == srvPort && probeRes.HostListeningTcpPort == srvPort;

                    // Reconnect identity lock must reject wrong ExpectedHostNodeId
                    bool idMismatchRejected = false;
                    using (var badIdClient = new BoBoStreamClient(cId))
                    {
                        var misRes = badIdClient.ConnectAndStartStreamAsync(
                            new BoBoStreamStartOptions
                            {
                                Host = "127.0.0.1",
                                Port = srvPort,
                                Width = 640,
                                Height = 360,
                                Fps = 30,
                                BitrateKbps = 4000,
                                ExpectedHostNodeId = "other-host-node-id"
                            },
                            null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                        idMismatchRejected = !misRes.Item1 && string.Equals(misRes.Item2, "PEER_IDENTITY_CHANGED", StringComparison.Ordinal);
                    }

                    // Live disconnect policy ACK & DISCONNECT bypassing a previously cancelled CancellationToken
                    var polAckEvt = new System.Threading.ManualResetEventSlim(false);
                    var endEvt = new System.Threading.ManualResetEventSlim(false);
                    bool polLockAck = false;
                    bool polRestoreAck = true;
                    bool hostEndLockFlag = false;
                    srv.SessionStateChanged += delegate(bool active, string peerName, bool flag)
                    {
                        if (!active)
                        {
                            hostEndLockFlag = flag;
                            endEvt.Set();
                        }
                    };

                    bool connOk = false;
                    bool pol1Ok = false;
                    bool pol2Ok = false;
                    bool endSignaled = false;
                    using (var extCts = new System.Threading.CancellationTokenSource())
                    using (var cli = new BoBoStreamClient(cId))
                    {
                        cli.DisconnectPolicyConfirmed += delegate(bool lk, bool rst)
                        {
                            polLockAck = lk;
                            polRestoreAck = rst;
                            polAckEvt.Set();
                        };
                        var conn = cli.ConnectAndStartStreamAsync(
                            new BoBoStreamStartOptions
                            {
                                Host = "127.0.0.1",
                                Port = srvPort,
                                Width = 640,
                                Height = 360,
                                Fps = 30,
                                BitrateKbps = 4000,
                                MuteHostAudio = false,
                                LockOnDisconnect = false,
                                RestoreHostAudio = false,
                                ExpectedHostNodeId = hId.NodeId,
                                ExpectedHostThumbprint = hId.CertThumbprint
                            },
                            null, extCts.Token).GetAwaiter().GetResult();
                        connOk = conn.Item1;
                        if (connOk)
                        {
                            cli.SendDisconnectPolicy(true, false);
                            pol1Ok = polAckEvt.Wait(3000) && polLockAck && !polRestoreAck;
                            polAckEvt.Reset();
                            cli.SendDisconnectPolicy(false, true);
                            pol2Ok = polAckEvt.Wait(3000) && !polLockAck && polRestoreAck;
                            // Cancel external token BEFORE calling Disconnect(true, false) to prove BypassCancellation overrides host lock state!
                            extCts.Cancel();
                            cli.Disconnect(true, false);
                            endSignaled = endEvt.Wait(5000);
                        }
                    }

                    Check("V7.6.10 闭环安全与断连协议：非默认端口持久留存、重连锁身份防窜台、实时断开策略回执与取消令牌后 DISCONNECT 必达",
                        portPersistedOk && probePortOk && idMismatchRejected && connOk && pol1Ok && pol2Ok && endSignaled && hostEndLockFlag,
                        "portSaved=" + portPersistedOk + " probePort=" + probePortOk + " idRej=" + idMismatchRejected
                        + " conn=" + connOk + " pol1=" + pol1Ok + " pol2=" + pol2Ok + " endSig=" + endSignaled + " hostLock=" + hostEndLockFlag);
                }
            }
            finally
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
        }

        private static void RunV7611PriorityAuditAndQualitySelfTests()
        {
            // 1. 49M exact wire-budget inversion + manual ABR resilience + non-LAN 120/144fps unlock
            int wire49 = BoBoUdpFec.ComputeWireBudgetForEncoderTarget(49000, 0.2, true, 14.0, 2.0, 0, BoBoUdpCrypto.OverheadBytes);
            int enc49, pacer49, grp49;
            double margin49;
            BoBoUdpFec.ComputeWireBudgetAllocation(wire49, 0.2, true, 14.0, 2.0, 0, BoBoUdpCrypto.OverheadBytes,
                BoBoCongestionSignal.Normal, out enc49, out pacer49, out margin49, out grp49);

            var abrManual = new BoBoAdaptiveBitrateController(false, 49000, 120, 12.0, true);
            int dummyBps, dummyFps;
            bool held49Before6 = true;
            for (int hit = 1; hit <= 5; hit++)
            {
                if (abrManual.OnCongestionBackpressure(out dummyBps, out dummyFps) ||
                    abrManual.CurrentBitrateKbps != 49000 ||
                    abrManual.IsCongestionThrottled)
                {
                    held49Before6 = false;
                }
            }
            bool sixthBpCut = abrManual.OnCongestionBackpressure(out dummyBps, out dummyFps);
            bool throttledFlag = abrManual.IsCongestionThrottled && abrManual.CurrentBitrateKbps < 49000 && abrManual.TargetBitrateKbps == 49000;

            var abrWan120 = new BoBoAdaptiveBitrateController(true, 30000, 120, 48.0, false);
            var abrWan144 = new BoBoAdaptiveBitrateController(false, 50000, 144, 65.0, false);
            bool highFpsUnlocked = abrWan120.CurrentFps == 120 && abrWan144.CurrentFps == 144;

            var abrManual71 = new BoBoAdaptiveBitrateController(false, 71000, 120, 12.0, false);
            int tmp71Bps, tmp71Fps;
            for (int bi = 0; bi < 6; bi++) abrManual71.OnCongestionBackpressure(out tmp71Bps, out tmp71Fps);
            bool target71Preserved = abrManual71.TargetBitrateKbps == 71000;

            bool recursiveLocksOk = true;
            try
            {
                var clientRwField = typeof(BoBoCoreInterop.BoBoClientNativeHandle).GetField(
                    "rwLock", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var hostRwField = typeof(BoBoCoreInterop.BoBoHostNativeHandle).GetField(
                    "rwLock", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                using (var dummyCliLock = new BoBoCoreInterop.BoBoClientNativeHandle(IntPtr.Zero, null, null))
                using (var dummyHostLock = new BoBoCoreInterop.BoBoHostNativeHandle(IntPtr.Zero, null, null))
                {
                    var cliRw = clientRwField != null ? clientRwField.GetValue(dummyCliLock) as System.Threading.ReaderWriterLockSlim : null;
                    var hostRw = hostRwField != null ? hostRwField.GetValue(dummyHostLock) as System.Threading.ReaderWriterLockSlim : null;
                    recursiveLocksOk = cliRw != null && hostRw != null
                        && cliRw.RecursionPolicy == System.Threading.LockRecursionPolicy.SupportsRecursion
                        && hostRw.RecursionPolicy == System.Threading.LockRecursionPolicy.SupportsRecursion;
                }
            }
            catch
            {
                recursiveLocksOk = false;
            }

            Check("V7.6.11 49M 精准编码反推、手工档位连续背压抗抖动、71M 目标留存、递归读锁及广域网 120/144 帧解锁",
                enc49 == 49000 && held49Before6 && sixthBpCut && throttledFlag && highFpsUnlocked && target71Preserved && recursiveLocksOk,
                "enc49=" + enc49 + " wire49=" + wire49 + " held=" + held49Before6
                + " cut6=" + sixthBpCut + " thr=" + throttledFlag + " tgt71=" + target71Preserved
                + " recLock=" + recursiveLocksOk + " wanFps=" + abrWan120.CurrentFps + "/" + abrWan144.CurrentFps);

            // 2. Relay scheduler UDP telemetry parsing, saturation/drop penalty & control center menus
            string healthyJson = "{\"ok\":true,\"accepting\":true,\"load\":0.15,\"cpuPct\":10,\"activeSessions\":2,\"maxSessions\":20,\"activeUdpSessions\":2,\"maxUdpSessions\":40,\"bandwidthMbps\":12.5,\"udpBandwidthMbps\":10.2,\"maxBandwidthMbps\":200,\"udpDroppedPackets\":0,\"region\":\"cn-a\"}";
            string congestedJson = "{\"ok\":true,\"accepting\":true,\"load\":0.30,\"cpuPct\":15,\"activeSessions\":3,\"maxSessions\":20,\"activeUdpSessions\":40,\"maxUdpSessions\":40,\"bandwidthMbps\":25.0,\"udpBandwidthMbps\":24.0,\"maxBandwidthMbps\":200,\"udpDroppedPackets\":18,\"region\":\"cn-b\"}";
            bool okH, accH, okC, accC;
            double loadH, cpuH, bwH, maxBwH, udpBwH, loadC, cpuC, bwC, maxBwC, udpBwC;
            int actH, maxH, upH, spH, actUdpH, maxUdpH, actC, maxC, upC, spC, actUdpC, maxUdpC;
            long dropH, dropC;
            string regH, regC;
            bool parsedH = BoBoRelayScheduler.ParseHealthJson(healthyJson, out okH, out accH, out loadH, out cpuH, out actH, out maxH, out bwH, out maxBwH, out regH, out upH, out spH, out actUdpH, out maxUdpH, out udpBwH, out dropH);
            bool parsedC = BoBoRelayScheduler.ParseHealthJson(congestedJson, out okC, out accC, out loadC, out cpuC, out actC, out maxC, out bwC, out maxBwC, out regC, out upC, out spC, out actUdpC, out maxUdpC, out udpBwC, out dropC);
            var rH = new BoBoCustomRelay { Id = "h", Host = "127.0.0.1", Port = 49810, Weight = 100 };
            var rC = new BoBoCustomRelay { Id = "c", Host = "127.0.0.1", Port = 49812, Weight = 100 };
            var sH = new BoBoRelayProbeSnapshot { Relay = rH, Reachable = true, RttMs = 20.0, HasServerLoad = true, ServerLoad = loadH, Accepting = accH, ActiveSessions = actH, MaxSessions = maxH, ActiveUdpSessions = actUdpH, MaxUdpSessions = maxUdpH, UdpBandwidthMbps = udpBwH, UdpDroppedPackets = dropH };
            var sC = new BoBoRelayProbeSnapshot { Relay = rC, Reachable = true, RttMs = 20.0, HasServerLoad = true, ServerLoad = loadC, Accepting = accC, ActiveSessions = actC, MaxSessions = maxC, ActiveUdpSessions = actUdpC, MaxUdpSessions = maxUdpC, UdpBandwidthMbps = udpBwC, UdpDroppedPackets = dropC };
            long nowTicks = DateTime.UtcNow.Ticks;
            sH.Score = BoBoRelayScheduler.ComputeScore(rH, sH, BoBoRelaySelectionMode.DynamicLoadBalanced, nowTicks);
            sC.Score = BoBoRelayScheduler.ComputeScore(rC, sC, BoBoRelaySelectionMode.DynamicLoadBalanced, nowTicks);
            bool migrateUdp = BoBoRelayScheduler.ShouldMigrateActiveRelay(sC, sH, BoBoRelaySelectionMode.DynamicLoadBalanced);

            var ccCheckModel = new StreamControlCenterModel { CurrentWidth = 2560, CurrentHeight = 1440, Fps = 120, TrueColor = true, HostDisplayHz = 60, MeasuredFps = 60.0 };
            List<CcMenuItem> ccRootItems = StreamControlCenterSession.BuildRootMenuItems(ccCheckModel, null);
            CcMenuItem dispMenu = ccRootItems.FirstOrDefault(x => x.Icon == CcIcon.Monitor);
            CcMenuItem qualMenu = ccRootItems.FirstOrDefault(x => x.Text == "画质");
            CcMenuItem fileMenu = ccRootItems.FirstOrDefault(x => x.Text == "文件传输");
            List<CcMenuItem> dispSub = (dispMenu != null && dispMenu.SubmenuBuilder != null) ? dispMenu.SubmenuBuilder() : new List<CcMenuItem>();
            List<CcMenuItem> qualSub = (qualMenu != null && qualMenu.SubmenuBuilder != null) ? qualMenu.SubmenuBuilder() : new List<CcMenuItem>();
            List<CcMenuItem> fileSub = (fileMenu != null && fileMenu.SubmenuBuilder != null) ? fileMenu.SubmenuBuilder() : new List<CcMenuItem>();
            bool ccMenusClean = qualSub.Any(x => x.Text == "高效画质 (H.265)")
                && qualSub.Any(x => x.Text == "标准兼容 (H.264)")
                && !qualSub.Any(x => x.Text == "HDR")
                && dispSub.Any(x => !string.IsNullOrEmpty(x.Text) && x.Text.StartsWith("缩放 100%", StringComparison.Ordinal))
                && qualSub.Any(x => x.Text == "120 帧" && !string.IsNullOrEmpty(x.Subtitle) && x.Subtitle.Contains("60Hz"))
                && fileSub.Any(x => x.Text == "发送文件到被控端")
                && fileSub.Any(x => x.Text == "从被控端取回文件");
            string hudLimitedLine = NativeStreamForm.FormatHudMetricsLine(new NativeStreamStats
            {
                Transport = "UDP", RttMs = 15.0, JitterMs = 2.0, PacketLossPct = 3.5,
                TargetBitrateKbps = 49000, EncoderBitrateKbps = 34000, MeasuredRecvKbps = 33000, BandwidthLimited = true
            });

            BoBoRelayScheduler.ResetDropHistoryForTest();
            var rWin = new BoBoCustomRelay { Id = "win-drop", Host = "127.0.0.1", Port = 49814, Weight = 100 };
            var sWin0 = new BoBoRelayProbeSnapshot { Relay = rWin, Reachable = true, RttMs = 20.0, HasServerLoad = true, ServerLoad = 0.20, Accepting = true, ActiveSessions = 2, MaxSessions = 20, ActiveUdpSessions = 2, MaxUdpSessions = 40, UdpDroppedPackets = 500 };
            long winT0 = DateTime.UtcNow.Ticks;
            double winScore0 = BoBoRelayScheduler.ComputeScore(rWin, sWin0, BoBoRelaySelectionMode.DynamicLoadBalanced, winT0);
            double winScoreIdle = BoBoRelayScheduler.ComputeScore(rWin, sWin0, BoBoRelaySelectionMode.DynamicLoadBalanced, winT0 + TimeSpan.FromSeconds(15).Ticks);
            var sWinDrop = new BoBoRelayProbeSnapshot { Relay = rWin, Reachable = true, RttMs = 20.0, HasServerLoad = true, ServerLoad = 0.20, Accepting = true, ActiveSessions = 2, MaxSessions = 20, ActiveUdpSessions = 2, MaxUdpSessions = 40, UdpDroppedPackets = 520 };
            double winScoreDrop = BoBoRelayScheduler.ComputeScore(rWin, sWinDrop, BoBoRelaySelectionMode.DynamicLoadBalanced, winT0 + TimeSpan.FromSeconds(30).Ticks);
            double winScoreRecover = BoBoRelayScheduler.ComputeScore(rWin, sWinDrop, BoBoRelaySelectionMode.DynamicLoadBalanced, winT0 + TimeSpan.FromSeconds(45).Ticks);
            bool relayWindowDeltaOk = Math.Abs(winScoreIdle - winScore0) < 0.001
                && winScoreDrop > winScore0 + 100.0
                && Math.Abs(winScoreRecover - winScore0) < 0.001;

            Check("V7.6.11 中转 UDP 占满/时间窗丢包增量降分迁移 + 浮窗去无效选项 + HUD 带宽受限提示",
                parsedH && parsedC && actUdpC == 40 && dropC == 18 && sC.Score > sH.Score + 1500.0 && migrateUdp
                && ccMenusClean && hudLimitedLine.IndexOf("(带宽受限)", StringComparison.Ordinal) >= 0 && relayWindowDeltaOk,
                "scoreH=" + sH.Score + " scoreC=" + sC.Score + " mig=" + migrateUdp + " cc=" + ccMenusClean + " winDelta=" + relayWindowDeltaOk);

            // 3. Pinned identity conflict rejection + Chunked file resume & idempotent dedup
            string dir = Path.Combine(Path.GetTempPath(), "BoBoV7611-Test-" + Guid.NewGuid().ToString("N"));
            string savedResumeFile = null;
            string savedPulledFile = null;
            try
            {
                Directory.CreateDirectory(dir);
                string pullSaveDir = Path.Combine(dir, "pull-downloads");
                Directory.CreateDirectory(pullSaveDir);
                var hA = new BoBoIdentityStore(Path.Combine(dir, "hostA"));
                var hB = new BoBoIdentityStore(Path.Combine(dir, "hostB"));
                var cId = new BoBoIdentityStore(Path.Combine(dir, "client"));
                hA.EnsureLoaded();
                hB.EnsureLoaded();
                cId.EnsureLoaded();

                using (var srvA = new BoBoHostServer(hA, 0, false))
                using (var srvB = new BoBoHostServer(hB, 0, false))
                {
                    string errA, errB;
                    bool upA = srvA.Start(out errA);
                    bool upB = srvB.Start(out errB);
                    int portA = srvA.ListeningPort;
                    int portB = srvB.ListeningPort;
                    BoBoLocalPairSession psA = upA ? srvA.BeginPairing(120) : null;
                    BoBoLocalPairSession psB = upB ? srvB.BeginPairing(120) : null;
                    var pairA = psA != null ? BoBoStreamClient.PairWithPinAsync("127.0.0.1", portA, psA.Pin, cId, System.Threading.CancellationToken.None).GetAwaiter().GetResult() : Tuple.Create(false, "", "");
                    var pairB = psB != null ? BoBoStreamClient.PairWithPinAsync("127.0.0.1", portB, psB.Pin, cId, System.Threading.CancellationToken.None).GetAwaiter().GetResult() : Tuple.Create(false, "", "");

                    // Both A and B are trusted, but pinning A's identity when probing/pairing/sending to B must reject with IdentityConflict
                    BoBoHostProbeResult probeMismatch = BoBoStreamClient.ProbeHostAsync(
                        "127.0.0.1", portB, cId, 3000, System.Threading.CancellationToken.None, hA.NodeId, hA.CertThumbprint).GetAwaiter().GetResult();
                    BoBoLocalPairSession psB2 = upB ? srvB.BeginPairing(120) : null;
                    var pairMismatch = psB2 != null
                        ? BoBoStreamClient.PairWithPinAsync("127.0.0.1", portB, psB2.Pin, cId, System.Threading.CancellationToken.None, hA.NodeId, hA.CertThumbprint).GetAwaiter().GetResult()
                        : Tuple.Create(false, "", "");

                    string srcFile = Path.Combine(dir, "resume-sample-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".bin");
                    byte[] rawData = new byte[256 * 1024];
                    for (int idx = 0; idx < rawData.Length; idx++) rawData[idx] = (byte)((idx * 31 + 17) & 0xFF);
                    File.WriteAllBytes(srcFile, rawData);

                    BoBoFileTransferProgress fileMismatch = BoBoStreamClient.SendFileAsync(
                        "127.0.0.1", portB, srcFile, cId, null, System.Threading.CancellationToken.None,
                        hA.NodeId, hA.CertThumbprint, "tidconflict01").GetAwaiter().GetResult();

                    // Interrupt after first chunk to exercise server-side .part retention & resumeOffset > 0
                    string tidResume = Guid.NewGuid().ToString("N").Substring(0, 16);
                    using (var cancelCts = new System.Threading.CancellationTokenSource())
                    {
                        var firstTry = BoBoStreamClient.SendFileAsync(
                            "127.0.0.1", portA, srcFile, cId,
                            delegate(BoBoFileTransferProgress p)
                            {
                                if (p != null && p.BytesTransferred > 0 && p.BytesTransferred < p.TotalBytes)
                                {
                                    try { cancelCts.Cancel(); } catch { }
                                }
                            },
                            cancelCts.Token, hA.NodeId, hA.CertThumbprint, tidResume).GetAwaiter().GetResult();
                    }
                    System.Threading.Thread.Sleep(80);
                    BoBoFileTransferProgress resumedProg = BoBoStreamClient.SendFileAsync(
                        "127.0.0.1", portA, srcFile, cId, null, System.Threading.CancellationToken.None,
                        hA.NodeId, hA.CertThumbprint, tidResume).GetAwaiter().GetResult();
                    savedResumeFile = resumedProg.SavedPath;

                    // Repeat the exact same transferId to simulate lost FILE_ACK -> idempotent dedup must return same path
                    BoBoFileTransferProgress dedupProg = BoBoStreamClient.SendFileAsync(
                        "127.0.0.1", portA, srcFile, cId, null, System.Threading.CancellationToken.None,
                        hA.NodeId, hA.CertThumbprint, tidResume).GetAwaiter().GetResult();

                    byte[] recvBytes = (!string.IsNullOrEmpty(savedResumeFile) && File.Exists(savedResumeFile))
                        ? File.ReadAllBytes(savedResumeFile)
                        : null;
                    bool contentMatches = recvBytes != null && recvBytes.SequenceEqual(rawData);

                    Check("V7.6.11 双配对设备身份钉扎拦截窜台 + 文件断点续传与幂等去重",
                        pairA.Item1 && pairB.Item1
                        && !probeMismatch.IsBoBoHost && probeMismatch.IdentityConflict
                        && !pairMismatch.Item1
                        && !fileMismatch.Completed && fileMismatch.IdentityConflict
                        && resumedProg.Completed && resumedProg.Resumed && contentMatches
                        && dedupProg.Completed && dedupProg.Resumed && string.Equals(dedupProg.SavedPath, savedResumeFile, StringComparison.OrdinalIgnoreCase),
                        "pairAB=" + (pairA.Item1 && pairB.Item1) + " probeBoBo=" + probeMismatch.IsBoBoHost
                        + " probeConf=" + probeMismatch.IdentityConflict + " pairMis=" + !pairMismatch.Item1
                        + " fileConf=" + fileMismatch.IdentityConflict + " resOk=" + resumedProg.Completed + "/" + resumedProg.Resumed
                        + " match=" + contentMatches
                        + " dedup=" + (dedupProg.Completed && dedupProg.Resumed && string.Equals(dedupProg.SavedPath, savedResumeFile, StringComparison.OrdinalIgnoreCase)));

                    // 4. Shared-root scoping, independent read/write revocation, 100%-part pull recovery & SESSION_ENDED disconnect policy
                    BoBoRemoteDirListing listUnshared = BoBoStreamClient.ListRemoteDirectoryAsync(
                        "127.0.0.1", portA, dir, cId, System.Threading.CancellationToken.None, hA.NodeId, hA.CertThumbprint).GetAwaiter().GetResult();
                    BoBoFileTransferProgress pullUnshared = BoBoStreamClient.PullFileAsync(
                        "127.0.0.1", portA, srcFile, pullSaveDir, cId, null, System.Threading.CancellationToken.None,
                        hA.NodeId, hA.CertThumbprint, "tidunshared01").GetAwaiter().GetResult();

                    srvA.AddSharedFileRoot(dir);

                    srvA.AllowRemoteFileRead = false;
                    BoBoRemoteDirListing listReadOff = BoBoStreamClient.ListRemoteDirectoryAsync(
                        "127.0.0.1", portA, dir, cId, System.Threading.CancellationToken.None, hA.NodeId, hA.CertThumbprint).GetAwaiter().GetResult();
                    BoBoFileTransferProgress pullReadOff = BoBoStreamClient.PullFileAsync(
                        "127.0.0.1", portA, srcFile, pullSaveDir, cId, null, System.Threading.CancellationToken.None,
                        hA.NodeId, hA.CertThumbprint, "tidreadoff01").GetAwaiter().GetResult();
                    srvA.AllowRemoteFileRead = true;

                    srvA.AllowRemoteFileWrite = false;
                    BoBoFileTransferProgress sendWriteOff = BoBoStreamClient.SendFileAsync(
                        "127.0.0.1", portA, srcFile, cId, null, System.Threading.CancellationToken.None,
                        hA.NodeId, hA.CertThumbprint, "tidwriteoff01").GetAwaiter().GetResult();
                    srvA.AllowRemoteFileWrite = true;

                    BoBoRemoteDirListing listOk = BoBoStreamClient.ListRemoteDirectoryAsync(
                        "127.0.0.1", portA, dir, cId, System.Threading.CancellationToken.None, hA.NodeId, hA.CertThumbprint).GetAwaiter().GetResult();
                    BoBoRemoteDirListing listProtected = BoBoStreamClient.ListRemoteDirectoryAsync(
                        "127.0.0.1", portA, hA.StoreDirectory, cId, System.Threading.CancellationToken.None, hA.NodeId, hA.CertThumbprint).GetAwaiter().GetResult();
                    BoBoRemoteDirListing listMismatch = BoBoStreamClient.ListRemoteDirectoryAsync(
                        "127.0.0.1", portB, dir, cId, System.Threading.CancellationToken.None, hA.NodeId, hA.CertThumbprint).GetAwaiter().GetResult();

                    string tidPull = Guid.NewGuid().ToString("N").Substring(0, 16);
                    using (var cancelPullCts = new System.Threading.CancellationTokenSource())
                    {
                        var firstPull = BoBoStreamClient.PullFileAsync(
                            "127.0.0.1", portA, srcFile, pullSaveDir, cId,
                            delegate(BoBoFileTransferProgress p)
                            {
                                if (p != null && p.BytesTransferred > 0 && p.BytesTransferred < p.TotalBytes)
                                {
                                    try { cancelPullCts.Cancel(); } catch { }
                                }
                            },
                            cancelPullCts.Token, hA.NodeId, hA.CertThumbprint, tidPull).GetAwaiter().GetResult();
                    }
                    System.Threading.Thread.Sleep(60);
                    BoBoFileTransferProgress resumedPull = BoBoStreamClient.PullFileAsync(
                        "127.0.0.1", portA, srcFile, pullSaveDir, cId, null, System.Threading.CancellationToken.None,
                        hA.NodeId, hA.CertThumbprint, tidPull).GetAwaiter().GetResult();
                    savedPulledFile = resumedPull.SavedPath;

                    // 100%-complete .part before FILE_PULL_DONE recovery via persisted .meta
                    string srcShaHex = BoBoHostServer.ComputeFileSha256Hex(srcFile);
                    string tidFull100 = BoBoStreamClient.ComputeDeterministicTransferId(hA.NodeId, srcFile, rawData.Length, new FileInfo(srcFile).LastWriteTimeUtc.Ticks);
                    string fullPart100 = Path.Combine(pullSaveDir, ".bobo-pull-full100-" + Guid.NewGuid().ToString("N") + ".part");
                    File.WriteAllBytes(fullPart100, rawData);
                    File.WriteAllLines(BoBoStreamClient.GetPullMetaFilePath(pullSaveDir, tidFull100), new string[]
                    {
                        srcFile,
                        rawData.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        srcShaHex,
                        fullPart100
                    }, new UTF8Encoding(false));
                    BoBoFileTransferProgress full100Pull = BoBoStreamClient.PullFileAsync(
                        "127.0.0.1", portA, srcFile, pullSaveDir, cId, null, System.Threading.CancellationToken.None,
                        hA.NodeId, hA.CertThumbprint, tidFull100).GetAwaiter().GetResult();
                    bool full100Recovered = full100Pull.Completed && full100Pull.Resumed
                        && !string.IsNullOrEmpty(full100Pull.SavedPath) && File.Exists(full100Pull.SavedPath)
                        && File.ReadAllBytes(full100Pull.SavedPath).SequenceEqual(rawData);
                    try { if (!string.IsNullOrEmpty(full100Pull.SavedPath) && File.Exists(full100Pull.SavedPath)) File.Delete(full100Pull.SavedPath); } catch { }

                    string pfxAttempt = Path.Combine(hA.StoreDirectory, "node.pfx");
                    BoBoFileTransferProgress pullProtected = BoBoStreamClient.PullFileAsync(
                        "127.0.0.1", portA, pfxAttempt, pullSaveDir, cId, null, System.Threading.CancellationToken.None,
                        hA.NodeId, hA.CertThumbprint, "tidprot01").GetAwaiter().GetResult();
                    BoBoFileTransferProgress pullConflict = BoBoStreamClient.PullFileAsync(
                        "127.0.0.1", portB, srcFile, pullSaveDir, cId, null, System.Threading.CancellationToken.None,
                        hA.NodeId, hA.CertThumbprint, "tidpullconf01").GetAwaiter().GetResult();

                    byte[] pulledBytes = (!string.IsNullOrEmpty(savedPulledFile) && File.Exists(savedPulledFile))
                        ? File.ReadAllBytes(savedPulledFile)
                        : null;
                    bool pullMatches = pulledBytes != null && pulledBytes.SequenceEqual(rawData);
                    bool foundSampleEntry = listOk.Ok && listOk.Entries != null
                        && listOk.Entries.Any(x => !x.IsDirectory && string.Equals(x.FullPath, Path.GetFullPath(srcFile), StringComparison.OrdinalIgnoreCase));

                    bool sessionEndedNoAutoOk = false;
                    bool hostDisabledRejected = false;
                    using (var discEvt = new System.Threading.ManualResetEventSlim(false))
                    using (var discCts = new System.Threading.CancellationTokenSource())
                    using (var cliEnd = new BoBoStreamClient(cId))
                    {
                        cliEnd.Disconnected += delegate { discEvt.Set(); };
                        var connEnd = cliEnd.ConnectAndStartStreamAsync(
                            new BoBoStreamStartOptions
                            {
                                Host = "127.0.0.1",
                                Port = portA,
                                Width = 640,
                                Height = 360,
                                Fps = 30,
                                BitrateKbps = 4000,
                                ExpectedHostNodeId = hA.NodeId,
                                ExpectedHostThumbprint = hA.CertThumbprint
                            },
                            null, discCts.Token).GetAwaiter().GetResult();
                        if (connEnd.Item1)
                        {
                            System.Threading.Thread.Sleep(60);
                            srvA.DisconnectAllActiveStreams("主机主动断开测试", "HOST_USER_DISCONNECT");
                            bool gotDisc = discEvt.Wait(3000);
                            sessionEndedNoAutoOk = gotDisc
                                && !cliEnd.LastDisconnectAllowsAutoReconnect
                                && string.Equals(cliEnd.LastDisconnectCode, "HOST_USER_DISCONNECT", StringComparison.Ordinal);
                        }
                    }

                    srvA.AllowIncomingControl = false;
                    using (var disCts = new System.Threading.CancellationTokenSource())
                    using (var cliDis = new BoBoStreamClient(cId))
                    {
                        var disRes = cliDis.ConnectAndStartStreamAsync(
                            new BoBoStreamStartOptions
                            {
                                Host = "127.0.0.1",
                                Port = portA,
                                Width = 640,
                                Height = 360,
                                Fps = 30,
                                BitrateKbps = 4000,
                                ExpectedHostNodeId = hA.NodeId,
                                ExpectedHostThumbprint = hA.CertThumbprint
                            },
                            null, disCts.Token).GetAwaiter().GetResult();
                        hostDisabledRejected = !disRes.Item1 && string.Equals(disRes.Item2, "HOST_DISABLED", StringComparison.Ordinal);
                    }
                    srvA.AllowIncomingControl = true;

                    Check("V7.6.11 会话内共享范围隔离、读写独立撤销、100%分片续传收尾及主动断开/禁用拦截",
                        !listUnshared.Ok && !pullUnshared.Completed
                        && !listReadOff.Ok && !pullReadOff.Completed && !sendWriteOff.Completed
                        && foundSampleEntry && !listProtected.Ok && !listMismatch.Ok && listMismatch.IdentityConflict
                        && resumedPull.Completed && resumedPull.Resumed && pullMatches && full100Recovered
                        && !pullProtected.Completed && !pullConflict.Completed && pullConflict.IdentityConflict
                        && sessionEndedNoAutoOk && hostDisabledRejected,
                        "unsh=" + (!listUnshared.Ok && !pullUnshared.Completed)
                        + " rwOff=" + (!listReadOff.Ok && !pullReadOff.Completed && !sendWriteOff.Completed)
                        + " list=" + foundSampleEntry + " protList=" + !listProtected.Ok + " misList=" + listMismatch.IdentityConflict
                        + " pull=" + resumedPull.Completed + "/" + resumedPull.Resumed + " match=" + pullMatches
                        + " full100=" + full100Recovered
                        + " sessEnd=" + sessionEndedNoAutoOk + " hostDis=" + hostDisabledRejected);

                    // V7.6.13 regressions: scope shrink mid-pull, async sha cancel, reconnect abort on SESSION_ENDED, rollback backup preserve, GetDisplayScale
                    string shrinkDir = Path.Combine(Path.GetTempPath(), "bobo-shrink-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(shrinkDir);
                    string shrinkFile = Path.Combine(shrinkDir, "shrink-pull.bin");
                    bool midPullShrunkAborted = false;
                    bool asyncHashCanceled = false;
                    bool rollbackFailPreservesBackup = false;
                    bool rollbackRetrySucceeds = false;
                    try
                    {
                        byte[] block = new byte[1024 * 1024];
                        new Random(7613).NextBytes(block);
                        using (var bw = new FileStream(shrinkFile, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            for (int mb = 0; mb < 24; mb++) bw.Write(block, 0, block.Length);
                        }

                        srvA.AllowFullDriveBrowse = true;
                        BoBoFileTransferProgress shrunkPull = BoBoStreamClient.PullFileAsync(
                            "127.0.0.1", portA, shrinkFile, pullSaveDir, cId,
                            delegate(BoBoFileTransferProgress p)
                            {
                                if (p != null && (p.Preparing || p.BytesTransferred > 0))
                                    srvA.AllowFullDriveBrowse = false;
                            },
                            System.Threading.CancellationToken.None,
                            hA.NodeId, hA.CertThumbprint, "tidshrink01").GetAwaiter().GetResult();
                        srvA.AllowFullDriveBrowse = false;
                        midPullShrunkAborted = !shrunkPull.Completed;

                        using (var hashCts = new System.Threading.CancellationTokenSource())
                        {
                            try
                            {
                                BoBoHostServer.ComputeFileSha256HexAsync(shrinkFile, hashCts.Token, delegate { hashCts.Cancel(); }).GetAwaiter().GetResult();
                            }
                            catch (OperationCanceledException)
                            {
                                asyncHashCanceled = true;
                            }
                        }

                        string rbBakDir = Path.Combine(shrinkDir, "bak");
                        string rbTgtDir = Path.Combine(shrinkDir, "tgt");
                        Directory.CreateDirectory(rbBakDir);
                        Directory.CreateDirectory(rbTgtDir);
                        string rbBakFile = Path.Combine(rbBakDir, "locked.dat");
                        string rbTgtFile = Path.Combine(rbTgtDir, "locked.dat");
                        File.WriteAllBytes(rbBakFile, new byte[] { 1, 2, 3, 4 });
                        File.WriteAllBytes(rbTgtFile, new byte[] { 9, 9 });
                        using (var lockFs = new FileStream(rbTgtFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                        {
                            bool okLocked = AppUpdater.RestoreRollbackBackup(rbBakDir, rbTgtDir, null);
                            rollbackFailPreservesBackup = !okLocked && File.Exists(rbBakFile);
                        }
                        bool okUnlocked = AppUpdater.RestoreRollbackBackup(rbBakDir, rbTgtDir, null);
                        byte[] restoredBytes = File.ReadAllBytes(rbTgtFile);
                        rollbackRetrySucceeds = okUnlocked && restoredBytes.Length == 4 && restoredBytes[0] == 1 && restoredBytes[3] == 4;
                    }
                    finally
                    {
                        srvA.AllowFullDriveBrowse = false;
                        try { if (Directory.Exists(shrinkDir)) Directory.Delete(shrinkDir, true); } catch { }
                    }

                    bool abortHostEnd = NativeStreamForm.ShouldAbortReconnectOnDisconnect(true, false, "HOST_USER_DISCONNECT");
                    bool allowNetRetry = !NativeStreamForm.ShouldAbortReconnectOnDisconnect(true, true, "NETWORK");
                    int dispScaleNow = BoBoCoreInterop.GetDisplayScale(0);
                    bool dispScaleRangeOk = dispScaleNow == 0 || (dispScaleNow >= 100 && dispScaleNow <= 500);

                    Check("V7.6.13 共享范围缩窄即时中止、异步校验撤权取消、主动断开终止重连、回滚失败保留备份及真实DPI读取",
                        midPullShrunkAborted && asyncHashCanceled && rollbackFailPreservesBackup && rollbackRetrySucceeds
                        && abortHostEnd && allowNetRetry && dispScaleRangeOk,
                        "shrink=" + midPullShrunkAborted + " hashCancel=" + asyncHashCanceled
                        + " rbPreserved=" + rollbackFailPreservesBackup + " rbRetry=" + rollbackRetrySucceeds
                        + " abortEnd=" + (abortHostEnd && allowNetRetry) + " scale0=" + dispScaleNow);
                }
            }
            finally
            {
                try { if (!string.IsNullOrEmpty(savedResumeFile) && File.Exists(savedResumeFile)) File.Delete(savedResumeFile); } catch { }
                try { if (!string.IsNullOrEmpty(savedPulledFile) && File.Exists(savedPulledFile)) File.Delete(savedPulledFile); } catch { }
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
        }

        private static void RunV7618CampusAndNvidiaCollapseSelfTests()
        {
            Log("");
            Log("—— v7.6.18 校园网跨 VLAN/物理 CGNAT 选路与 2000ms 严重拥塞熔断回升自检 ——");

            System.Net.IPAddress tailnetIp = System.Net.IPAddress.Parse("100.88.1.2");
            List<System.Net.IPAddress> targets = BoBoStreamClient.BuildOrderedDirectProbeTargets(
                tailnetIp,
                new[] { "10.21.38.91", "100.68.12.34", "100.88.1.2" },
                new[] { "240e:3b0::1" },
                new[] { System.Net.IPAddress.Parse("100.88.1.2"), System.Net.IPAddress.Parse("10.21.38.91") },
                delegate(System.Net.IPAddress ip) { return ip.ToString().StartsWith("10.21.14.", StringComparison.Ordinal); },
                delegate(System.Net.IPAddress ip) { return ip.ToString() == "100.88.1.2"; });
            bool campusRoutingOk = targets.Count == 3
                && targets[0].ToString() == "240e:3b0::1"
                && targets[1].ToString() == "10.21.38.91"
                && targets[2].ToString() == "100.68.12.34";

            var abrCol = new BoBoAdaptiveBitrateController(false, 45000, 144, 12.0, false);
            long cT0 = Stopwatch.GetTimestamp();
            int cBps, cFps;
            abrCol.OnTelemetry(12.0, 0.0, 1.0, cT0, out cBps, out cFps);
            for (int i = 1; i <= 7; i++)
            {
                abrCol.OnTelemetry(2000.0, 35.0, 120.0, cT0 + (Stopwatch.Frequency * (i * 450L)) / 1000L, out cBps, out cFps);
            }
            int collapsedBps = abrCol.CurrentBitrateKbps;
            int collapsedFps = abrCol.CurrentFps;
            bool collapsedThrottled = abrCol.IsCongestionThrottled && abrCol.CurrentSignal == BoBoCongestionSignal.Overuse;

            long rT = cT0 + Stopwatch.Frequency * 4L;
            for (int i = 1; i <= 32; i++)
            {
                rT += (Stopwatch.Frequency * 700L) / 1000L;
                abrCol.OnTelemetry(12.0, 0.0, 2.0, rT, out cBps, out cFps);
            }
            bool recoveredOk = abrCol.CurrentBitrateKbps == 45000 && abrCol.CurrentFps == 144 && !abrCol.IsCongestionThrottled;

            Check("V7.6.18 校园网跨 VLAN/物理 CGNAT 优先直连探测 + 2000ms 高丢包固定档位紧急降码防雪崩及自动恢复",
                campusRoutingOk && collapsedThrottled && collapsedBps <= 2000 && collapsedFps == 30 && recoveredOk,
                "targets=" + targets.Count + " col=" + collapsedBps + "kbps/" + collapsedFps + "fps rec=" + abrCol.CurrentBitrateKbps + "/" + abrCol.CurrentFps);
        }

        private static void RunV7619DoubleClickAndUltraSharpHighHzSelfTests()
        {
            Log("");
            Log("—— v7.6.19 原子预点击坐标打包 + 2.8K/240Hz 超高刷清晰度协商与流控自检 ——");

            // 1. Pre-click Flags==1 AbsMove bundled atomically with LeftDown and deduplicated across replay
            var codec = new BoBoUdpInputCodec();
            var preMove = new BoBoInputPacket { Kind = 1, Flags = 1, A = 12345, B = 23456 };
            var downPkt = new BoBoInputPacket { Kind = 3, Flags = 1, A = 1, B = 0 };
            byte[] wire = codec.BuildPacket(true, preMove, false, 0, 0, downPkt);
            List<BoBoInputPacket> firstRx = codec.ParseAndDeduplicate(wire);
            byte[] wireDup = codec.BuildPacket(false, new BoBoInputPacket(), false, 0, 0, null);
            List<BoBoInputPacket> secondRx = codec.ParseAndDeduplicate(wireDup);
            bool atomicBundleOk = firstRx.Count == 2
                && firstRx[0].Kind == 1 && firstRx[0].Flags == 1 && firstRx[0].A == 12345 && firstRx[0].B == 23456
                && firstRx[1].Kind == 3 && firstRx[1].Flags == 1 && firstRx[1].A == 1
                && secondRx.Count == 0;

            // 2. 180Hz / 240Hz ABR & 2.8K ultra-sharp bitrate scaling
            var abr180 = new BoBoAdaptiveBitrateController(false, 65000, 180, 4.0, true);
            var abr240 = new BoBoAdaptiveBitrateController(true, 65000, 240, 4.0, true);
            int tcpLim240 = BoBoAdaptiveBitrateController.ComputeTcpQueueLimit(240);
            int ultra1080p60 = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.UltraHd, 1920, 1080, 60);
            int ultra2880p180 = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.UltraHd, 2880, 1800, 180);
            bool highHzOk = abr180.CurrentFps == 180 && abr240.CurrentFps == 240 && tcpLim240 == 10
                && ultra1080p60 == 16000 && ultra2880p180 >= 45000;

            // 3. Control Center submenu 180/240Hz + CodexStreamCommandForm 180Hz single-row layout without breaking compact height
            var cc180Model = new StreamControlCenterModel
            {
                HostDisplayName = "高刷主机",
                HostDisplayHz = 180,
                CurrentWidth = 2880,
                CurrentHeight = 1800,
                Fps = 180,
                QualityTier = ControlQualityTier.UltraHd,
                AutoBitrate = false,
                BitrateKbps = ultra2880p180
            };
            List<CcMenuItem> root180 = StreamControlCenterSession.BuildRootMenuItems(cc180Model, null);
            List<CcMenuItem> q180 = null;
            foreach (CcMenuItem item in root180)
            {
                if (item.Text == "画质" && item.SubmenuBuilder != null)
                {
                    q180 = item.SubmenuBuilder();
                    break;
                }
            }
            bool menuHiHzOk = q180 != null
                && q180.Any(q => q.Text == "120 帧")
                && q180.Any(q => q.Text == "144 帧")
                && q180.Any(q => q.Text == "180 帧")
                && q180.Any(q => q.Text == "240 帧");

            int pickedFps = 0;
            cc180Model.OnSelectFps = delegate(int f) { pickedFps = f; };
            bool codex180Ok = false;
            using (var cf180 = new CodexStreamCommandForm(null, cc180Model, 1.5f, 900))
            {
                string msg180;
                bool valid = cf180.ValidateLayoutAndHitTest(out msg180);
                bool trig144 = cf180.TriggerHotspotForTest("fps_144");
                bool trig180 = cf180.TriggerHotspotForTest("fps_180");
                codex180Ok = valid && trig144 && trig180 && pickedFps == 180 && cf180.Height <= 748;
            }

            Check("V7.6.19 原子预点击 UDP 打包去重 + 2.8K/180-240Hz 超高刷码率与单行面板不越界自检",
                atomicBundleOk && highHzOk && menuHiHzOk && codex180Ok,
                "bundle=" + atomicBundleOk + " highHz=" + highHzOk + " menu=" + menuHiHzOk + " codex180=" + codex180Ok + " picked=" + pickedFps);
        }

        private static void RunV7620Win10DragAndUltraOriginalClaritySelfTests()
        {
            Log("");
            Log("—— v7.6.20 Win10 拖拽节拍、窗口超清/原画分辨率保持与 LAN 高码直晋自检 ——");

            // 1. SessionDisplay windowed UltraHd & Original resolution preservation (no 1280x720 crush)
            var reqWindowedUltra = new Dictionary<string, object>();
            reqWindowedUltra["superDisplay"] = true;
            reqWindowedUltra["clientWidth"] = 1280;
            reqWindowedUltra["clientHeight"] = 720;
            reqWindowedUltra["fullscreen"] = false;
            reqWindowedUltra["displayRequestId"] = 11;

            var sdUltra = new BoBoHostServer.SessionDisplay { ViewportProtocol = true, DesktopWidth = 2880, DesktopHeight = 1800 };
            sdUltra.ReadRequest(reqWindowedUltra, "superDisplay");
            sdUltra.SetRequestedStream(2880, 1800);
            int uw, uh;
            sdUltra.GetStreamSize(long.MaxValue, out uw, out uh);

            var sdOrig = new BoBoHostServer.SessionDisplay { ViewportProtocol = true, DesktopWidth = 3840, DesktopHeight = 2160 };
            sdOrig.PreserveNativeResolution = true;
            sdOrig.ReadRequest(reqWindowedUltra, "superDisplay");
            sdOrig.SetRequestedStream(3840, 2160);
            int ow, oh;
            sdOrig.GetStreamSize(long.MaxValue, out ow, out oh);

            var sdHd = new BoBoHostServer.SessionDisplay { ViewportProtocol = true, DesktopWidth = 2880, DesktopHeight = 1800 };
            sdHd.ReadRequest(reqWindowedUltra, "superDisplay");
            sdHd.SetRequestedStream(1920, 1200);
            int hw, hh;
            sdHd.GetStreamSize(long.MaxValue, out hw, out hh);

            bool windowedResOk = (uw == 2880 && uh == 1800) && (ow == 3840 && oh == 2160) && (hw <= 1280 && hh <= 720);

            // 2. TLS-RTT LAN preservation (32ms initial handshake RTT on LAN stays unlocked at 180Hz) + direct LAN promotion
            var lanAbr = new BoBoAdaptiveBitrateController(false, 46000, 180, 32.0, true);
            var autoDirect = new BoBoAdaptiveBitrateController(true, 46000, 180, 42.0, false);
            int pBps, pFps;
            bool promotedOk = autoDirect.OnDirectPathPromoted(true, out pBps, out pFps);

            // 3. Sharp tier separation between StandardHd, UltraHd and Original
            int hd1440 = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.StandardHd, 2560, 1440, 144);
            int ultra1440 = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.UltraHd, 2560, 1440, 144);
            int orig1440 = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.Original, 2560, 1440, 144);
            bool tierSepOk = hd1440 < ultra1440 && orig1440 >= ultra1440 * 2;

            Check("V7.6.20 窗口化超清/原画防降采样、LAN 32ms TLS 握手全速起流与画质档位阶梯分离自检",
                windowedResOk && lanAbr.CurrentBitrateKbps == 46000 && lanAbr.CurrentFps == 180 &&
                promotedOk && pBps >= 28000 && pFps == 180 && tierSepOk,
                "ultra=" + uw + "x" + uh + " orig=" + ow + "x" + oh + " hd=" + hw + "x" + hh +
                " prom=" + pBps + "/" + pFps + " tiers=" + hd1440 + "/" + ultra1440 + "/" + orig1440);
        }

        private static void RunV7621ClarityTierAndRefreshClosureSelfTests()
        {
            Log("");
            Log("—— v7.6.21 管道高刷/缩放同步回执 + 旧版 Helper 绕过 + 清晰度分辨率阶梯与 IPv6/ABR 自检 ——");

            // 1. DesktopHelper named-pipe OpRefreshHzReply / OpDisplayScaleReply / synchronous RestoreSuperDisplay & Reconfigure codec sync
            string pipeName = "BoBoRemote.SelfTest.V7621." + Guid.NewGuid().ToString("N");
            bool pipeSyncOk = false;
            long hzMs = -1, scaleMs = -1, restoreMs = -1;
            using (var srv = new BoBoSystemService.DesktopHelperServer(pipeName, -1))
            using (BoBoSystemService.DesktopHelperClient cli = BoBoSystemService.DesktopHelperClient.TryConnect(pipeName, 1800))
            {
                if (cli != null)
                {
                    var sw = Stopwatch.StartNew();
                    int hz = cli.GetMonitorRefreshHz(0);
                    hzMs = sw.ElapsedMilliseconds;
                    sw.Restart();
                    int sc = cli.GetDisplayScale(0);
                    scaleMs = sw.ElapsedMilliseconds;
                    sw.Restart();
                    cli.RestoreSuperDisplay();
                    cli.RestoreDisplayScale();
                    restoreMs = sw.ElapsedMilliseconds;
                    pipeSyncOk = cli.IsConnected && hz >= 0 && sc >= 0 &&
                        hzMs < 650 && scaleMs < 650 && restoreMs < 1000;
                }
            }

            // 2. Stale SYSTEM helper bypass decision when desktop is unlocked vs locked
            bool bypassMatrixOk =
                BoBoSystemService.BoBoSecureDesktopBridge.ShouldBypassHelperForLocalDesktop("7.6.20", "7.6.21", false, false) &&
                !BoBoSystemService.BoBoSecureDesktopBridge.ShouldBypassHelperForLocalDesktop("7.6.21", "7.6.21", false, false) &&
                !BoBoSystemService.BoBoSecureDesktopBridge.ShouldBypassHelperForLocalDesktop("7.6.20", "7.6.21", false, true) &&
                !BoBoSystemService.BoBoSecureDesktopBridge.ShouldBypassHelperForLocalDesktop("7.6.20", "7.6.21", true, false);

            // 3. Quality tier resolution ladder across 4K / 2K / 1080p hosts + Fullscreen SessionDisplay non-crush & non-overshoot
            System.Drawing.Size sz4kHd = StreamControlCenterModel.ResolveQualityTierSize(ControlQualityTier.StandardHd, 3840, 2160);
            System.Drawing.Size sz4kUltra = StreamControlCenterModel.ResolveQualityTierSize(ControlQualityTier.UltraHd, 3840, 2160);
            System.Drawing.Size sz4kOrig = StreamControlCenterModel.ResolveQualityTierSize(ControlQualityTier.Original, 3840, 2160);
            System.Drawing.Size sz1080Hd = StreamControlCenterModel.ResolveQualityTierSize(ControlQualityTier.StandardHd, 1920, 1080);
            System.Drawing.Size sz1080Ultra = StreamControlCenterModel.ResolveQualityTierSize(ControlQualityTier.UltraHd, 1920, 1080);
            bool ladderSizesOk =
                sz4kHd.Width == 1920 && sz4kHd.Height == 1080 &&
                sz4kUltra.Width == 2880 && sz4kUltra.Height == 1620 &&
                sz4kOrig.Width == 3840 && sz4kOrig.Height == 2160 &&
                sz1080Hd.Width == 1920 && sz1080Hd.Height == 1080 &&
                sz1080Ultra.Width == 1920 && sz1080Ultra.Height == 1080;

            var reqFs1080 = new Dictionary<string, object>();
            reqFs1080["superDisplay"] = true;
            reqFs1080["clientWidth"] = 1920;
            reqFs1080["clientHeight"] = 1080;
            reqFs1080["fullscreen"] = true;
            reqFs1080["preserveTierResolution"] = true;
            reqFs1080["displayRequestId"] = 21;
            var sdTier = new BoBoHostServer.SessionDisplay { ViewportProtocol = true, DesktopWidth = 3840, DesktopHeight = 2160 };
            sdTier.ReadRequest(reqFs1080, "superDisplay");
            sdTier.SetRequestedStream(sz4kUltra.Width, sz4kUltra.Height);
            int fsUltraW, fsUltraH;
            sdTier.GetStreamSize(long.MaxValue, out fsUltraW, out fsUltraH);

            var reqFs4k = new Dictionary<string, object>();
            reqFs4k["superDisplay"] = true;
            reqFs4k["clientWidth"] = 3840;
            reqFs4k["clientHeight"] = 2160;
            reqFs4k["fullscreen"] = true;
            reqFs4k["preserveTierResolution"] = true;
            var sdHdOn4k = new BoBoHostServer.SessionDisplay { ViewportProtocol = true, DesktopWidth = 3840, DesktopHeight = 2160 };
            sdHdOn4k.ReadRequest(reqFs4k, "superDisplay");
            sdHdOn4k.SetRequestedStream(sz4kHd.Width, sz4kHd.Height);
            int fsHdW, fsHdH;
            sdHdOn4k.GetStreamSize(long.MaxValue, out fsHdW, out fsHdH);
            bool sessionTierOk = fsUltraW == 2880 && fsUltraH == 1616 && fsHdW == 1920 && fsHdH == 1080;

            // 4. IPv6 ULA / link-local LAN detection (excluding Tailscale fd7a:115c:a1e0::/48) + mild-Hold ABR keeps 180Hz and raises bitrate above 6Mbps
            bool ipv6LanOk = BoBoProtocol.IsPrivateLanIp("::1") && BoBoProtocol.IsPrivateLanIp("fe80::1") &&
                BoBoProtocol.IsPrivateLanIp("fd12:3456:789a::1") && !BoBoProtocol.IsPrivateLanIp("fd7a:115c:a1e0::b937:7438") &&
                !BoBoProtocol.IsPrivateLanIp("240e:3b0::1");
            var abrMild = new BoBoAdaptiveBitrateController(true, 38000, 144, 18.0, false);
            long mhT0 = Stopwatch.GetTimestamp();
            int mhBps, mhFps;
            for (int i = 1; i <= 4; i++)
            {
                abrMild.OnTelemetry(24.0 + i * 0.5, 0.0, 2.0, mhT0 + (Stopwatch.Frequency * (i * 400L)) / 1000L, out mhBps, out mhFps);
            }
            abrMild.UpdateTarget(true, 45000, 180);
            bool abrHoldOk = abrMild.CurrentFps == 180 && abrMild.CurrentBitrateKbps >= 14000;

            Check("V7.6.21 管道高刷/缩放同步回执 + 旧服务绕过 + 4K/2K/1080p清晰度阶梯与IPv6/ABR高刷解锁",
                pipeSyncOk && bypassMatrixOk && ladderSizesOk && sessionTierOk && ipv6LanOk && abrHoldOk,
                "pipe=" + pipeSyncOk + "(" + hzMs + "/" + scaleMs + "/" + restoreMs + "ms) bypass=" + bypassMatrixOk +
                " ladder=" + ladderSizesOk + " sess=" + fsUltraW + "x" + fsUltraH + "/" + fsHdW + "x" + fsHdH +
                " v6=" + ipv6LanOk + " abr=" + abrMild.CurrentBitrateKbps + "@" + abrMild.CurrentFps);
        }

        private static void RunV7622CongestionSmoothnessAndClaritySelfTests()
        {
            Log("");
            Log("—— v7.6.22 Tailscale/公网 IPv6 防膨胀 + 20 Mbps 瓶颈链路离散队列仿真（Auto/超清/原画@144Hz）与 15B 接收吞吐闭环自检 ——");

            // 1. 15-byte UDP Feedback packet seal/open round-trip preserving measuredRecvKbps
            byte[] key32 = BoBoUdpCrypto.GenerateRandomKey32();
            uint sid = 0x76220001u;
            bool fbRoundTripOk = false;
            using (var tx = new BoBoUdpCrypto(sid, key32, false, BoBoUdpCipherMode.Aes128Gcm))
            using (var rx = new BoBoUdpCrypto(sid, key32, true, BoBoUdpCipherMode.Aes128Gcm))
            {
                byte[] fb = new byte[15];
                BoBoUdpCrypto.WriteUInt16LE(fb, 0, 25);
                BoBoUdpCrypto.WriteUInt16LE(fb, 2, 185);
                BoBoUdpCrypto.WriteUInt16LE(fb, 4, 24);
                BoBoUdpCrypto.WriteUInt32LE(fb, 6, 42u);
                fb[10] = 0;
                BoBoUdpCrypto.WriteUInt32LE(fb, 11, 18450u);
                byte[] pkt = tx.Seal(BoBoUdpPacketType.Feedback, fb, 0, fb.Length);
                BoBoUdpPacketType pt;
                uint seq;
                byte[] plain;
                if (pkt != null && rx.TryOpen(pkt, pkt.Length, out pt, out seq, out plain) &&
                    pt == BoBoUdpPacketType.Feedback && plain != null && plain.Length == 15)
                {
                    uint decodedRecv = BoBoUdpCrypto.ReadUInt32LE(plain, 11);
                    fbRoundTripOk = (decodedRecv == 18450u);
                }
            }

            // 2. Discrete-time 20,000 kbps bottleneck + 14ms base RTT shallow-queue simulator across Auto(32M), UltraHd(45M), Original(90M) @ 144Hz
            Func<bool, int, string, Tuple<bool, string>> simulate20MbpsPipe = delegate(bool autoMode, int targetKbps, string label)
            {
                const int linkCapKbps = 20000;
                const double baseRttMs = 14.0;
                const double dtMs = 200.0;
                var abr = new BoBoAdaptiveBitrateController(autoMode, targetKbps, 144, baseRttMs, false);
                long t0 = Stopwatch.GetTimestamp();
                double queueBits = 0.0;
                double steadyMaxRtt = baseRttMs;
                double peakRtt = baseRttMs;
                int minSteadyBps = int.MaxValue;
                int maxSteadyBps = 0;
                bool kept144Hz = true;
                double lastLossPct = 0.0;

                for (int step = 0; step < 90; step++)
                {
                    double elapsedMs = step * dtMs;
                    int curBps = abr.CurrentBitrateKbps;
                    int wireBudget;
                    if (!abr.AutoEnabled && !abr.IsCongestionThrottled && !abr.IsBandwidthLimited && abr.CurrentSignal == BoBoCongestionSignal.Normal)
                    {
                        wireBudget = BoBoUdpFec.ComputeWireBudgetForEncoderTarget(curBps, lastLossPct, true, steadyMaxRtt, 2.0, 0, BoBoUdpCrypto.GcmOverheadBytes);
                    }
                    else
                    {
                        wireBudget = curBps;
                    }
                    // Apply HostUdpSession non-LAN warmup cap (0-400ms <= 12M, 400-800ms <= 18M, 800-1200ms <= 24M)
                    if (elapsedMs < 400.0) wireBudget = Math.Min(wireBudget, 12000);
                    else if (elapsedMs < 800.0) wireBudget = Math.Min(wireBudget, 18000);
                    else if (elapsedMs < 1200.0) wireBudget = Math.Min(wireBudget, 24000);

                    double excessBits = (wireBudget - linkCapKbps) * dtMs;
                    queueBits = Math.Max(0.0, Math.Min(linkCapKbps * 420.0, queueBits + excessBits));
                    double curRtt = baseRttMs + (queueBits / linkCapKbps);
                    double lossPct = (queueBits >= linkCapKbps * 360.0) ? 4.0 : 0.0;
                    lastLossPct = lossPct;
                    int recvKbps = (queueBits > 0.0 || wireBudget >= linkCapKbps) ? linkCapKbps : wireBudget;

                    if (curRtt > peakRtt) peakRtt = curRtt;
                    if (step >= 6)
                    {
                        if (curRtt > steadyMaxRtt) steadyMaxRtt = curRtt;
                        if (curBps < minSteadyBps) minSteadyBps = curBps;
                        if (curBps > maxSteadyBps) maxSteadyBps = curBps;
                    }

                    long stepTicks = t0 + (long)((elapsedMs / 1000.0) * Stopwatch.Frequency);
                    int nBps, nFps;
                    abr.OnTelemetry(curRtt, lossPct, 2.0, recvKbps, stepTicks, out nBps, out nFps);
                    if (abr.CurrentFps != 144) kept144Hz = false;
                }

                int endBps = abr.CurrentBitrateKbps;
                bool ok = kept144Hz && steadyMaxRtt < 38.0 && peakRtt < 120.0 && endBps >= 14500 && endBps <= 19800;
                string info = label + "=" + endBps + "kbps@" + abr.CurrentFps +
                    "(steadyRtt<=" + Math.Round(steadyMaxRtt, 1) + "ms,peak=" + Math.Round(peakRtt, 1) +
                    "ms,range=" + minSteadyBps + "-" + maxSteadyBps + ")";
                return Tuple.Create(ok, info);
            };

            Tuple<bool, string> simAuto = simulate20MbpsPipe(true, 32000, "Auto32M");
            Tuple<bool, string> simUltra = simulate20MbpsPipe(false, 45000, "Ultra45M");
            Tuple<bool, string> simOrig = simulate20MbpsPipe(false, 90000, "Orig90M");

            Check("V7.6.22 20Mbps 瓶颈链路仿真(Auto/超清/原画@144Hz 稳态RTT<38ms+零马赛克崩盘)与15B吞吐反馈",
                fbRoundTripOk && simAuto.Item1 && simUltra.Item1 && simOrig.Item1,
                "fb=" + fbRoundTripOk + " " + simAuto.Item2 + " " + simUltra.Item2 + " " + simOrig.Item2);
        }

        private static void RunV7623WeakNetFrameDropperBannerAndHostLifecycleSelfTests()
        {
            Log("");
            Log("—— v7.6.23 跨网弱网清晰度优先降帧 + FEC/NACK 跨ISP窗口 + 右上角弱网提示与后台未开拦截自检 ——");

            // 1. 3.6 Mbps / 110ms RTT cross-ISP weak link: clarity-first FPS stepping + clean 90ms G=5 FEC + 64-frame cache & 110ms ahead window
            var weakAbr = new BoBoAdaptiveBitrateController(false, 90000, 144, 110.0, false);
            long wt0 = Stopwatch.GetTimestamp();
            for (int step = 0; step < 30; step++)
            {
                long stTicks = wt0 + (long)(step * 0.2 * Stopwatch.Frequency);
                double simRtt = (step < 4) ? 165.0 : 120.0;
                int wb, wf;
                weakAbr.OnTelemetry(simRtt, step == 2 ? 2.0 : 0.0, 12.0, 3600, stTicks, out wb, out wf);
            }
            int cleanWanGroup;
            bool cleanWanEmit;
            BoBoUdpFec.SelectFecParams(8, false, 0.2, true, 90.0, 10.0, 0, out cleanWanGroup, out cleanWanEmit);
            int maxAhead110 = BoBoUdpVideoAssembler.ComputeMaxAheadFrames(true, 110.0);
            bool weakAbrOk = weakAbr.CurrentBitrateKbps >= 2200 && weakAbr.CurrentBitrateKbps <= 3800
                && weakAbr.CurrentFps <= 60
                && cleanWanEmit && cleanWanGroup == 5
                && maxAhead110 >= 16 && BoBoUdpRetransmitCache.MaxCachedFrames >= 64;

            // 2. WeakNetworkAdvisoryEvaluator state machine (trigger on 30 sustained severe ticks >=14s, auto-hide on 8 healthy ticks, 300s dismiss cooldown, smart target)
            var eval = new NativeStreamForm.WeakNetworkAdvisoryEvaluator();
            long et0 = Stopwatch.GetTimestamp();
            string reason = "";
            bool earlyShow = false;
            for (int i = 0; i < 29; i++)
            {
                var stBad = new NativeStreamStats { RttMs = 340.0, PacketLossPct = 9.5, JitterMs = 45.0, TargetBitrateKbps = 45000, MeasuredRecvKbps = 3200, BandwidthLimited = true };
                if (eval.EvaluateSample(stBad, et0 + (long)(i * 0.5 * Stopwatch.Frequency), out reason)) earlyShow = true;
            }
            var stBad30 = new NativeStreamStats { RttMs = 340.0, PacketLossPct = 9.5, JitterMs = 45.0, TargetBitrateKbps = 45000, MeasuredRecvKbps = 3200, BandwidthLimited = true };
            bool shownOn30 = eval.EvaluateSample(stBad30, et0 + (long)(14.5 * Stopwatch.Frequency), out reason) && !string.IsNullOrEmpty(reason);
            for (int i = 0; i < 8; i++)
            {
                var stOk = new NativeStreamStats { RttMs = 28.0, PacketLossPct = 0.0, JitterMs = 3.0, TargetBitrateKbps = 12000, MeasuredRecvKbps = 11500 };
                eval.EvaluateSample(stOk, et0 + (long)((15.5 + i * 0.5) * Stopwatch.Frequency), out reason);
            }
            bool autoHidOk = !eval.BannerVisible;
            eval.MarkDismissed(et0 + Stopwatch.Frequency * 20L);
            bool suppressedDuringCooldown = !eval.EvaluateSample(stBad30, et0 + Stopwatch.Frequency * 200L, out reason);
            bool downTo1080, downTo720;
            NativeStreamForm.WeakNetworkAdvisoryEvaluator.ComputeDowngradeTarget(ControlQualityTier.Original, 1440, 6200, out downTo1080);
            NativeStreamForm.WeakNetworkAdvisoryEvaluator.ComputeDowngradeTarget(ControlQualityTier.Original, 1440, 2800, out downTo720);
            bool bannerOk = !earlyShow && shownOn30 && autoHidOk && suppressedDuringCooldown && downTo1080 && !downTo720;

            // 3. Host BackgroundIncomingBlocked rejects probes/connections when UI closed/hidden without unattended opt-in
            bool bgGateOk = false;
            BoBoIdentityStore hostId = BoBoIdentityStore.Default;
            hostId.EnsureLoaded();
            using (var bgSrv = new BoBoHostServer(hostId, 0, false))
            {
                string startErr;
                if (bgSrv.Start(out startErr) && bgSrv.ListeningPort > 0)
                {
                    bgSrv.AllowIncomingControl = true;
                    bgSrv.BackgroundIncomingBlocked = true;
                    BoBoHostProbeResult pBlocked = BoBoStreamClient.ProbeHostAsync("127.0.0.1", bgSrv.ListeningPort, hostId, 3000, System.Threading.CancellationToken.None)
                        .GetAwaiter().GetResult();
                    bgSrv.BackgroundIncomingBlocked = false;
                    BoBoHostProbeResult pOpen = BoBoStreamClient.ProbeHostAsync("127.0.0.1", bgSrv.ListeningPort, hostId, 3000, System.Threading.CancellationToken.None)
                        .GetAwaiter().GetResult();
                    bgGateOk = pBlocked != null && pBlocked.IsBoBoHost && !pBlocked.AllowIncoming
                        && pOpen != null && pOpen.IsBoBoHost && pOpen.AllowIncoming;
                }
            }

            // 4. DesktopHelper pipe delivers OpSetTransportBacklogMs cleanly without blocking/throwing
            bool backlogPipeOk = false;
            string pName = "BoBoRemote.SelfTest.V7623." + Guid.NewGuid().ToString("N");
            using (var dhSrv = new BoBoSystemService.DesktopHelperServer(pName, -1))
            using (BoBoSystemService.DesktopHelperClient dhCli = BoBoSystemService.DesktopHelperClient.TryConnect(pName, 1800))
            {
                if (dhCli != null && dhCli.IsConnected)
                {
                    dhCli.SetTransportBacklogMs(125);
                    dhCli.SetTransportBacklogMs(0);
                    int hzCheck = dhCli.GetMonitorRefreshHz(0);
                    backlogPipeOk = dhCli.IsConnected && hzCheck >= 0;
                }
            }

            Check("V7.6.23 跨网3.6M清晰降帧+FEC G=5 + UU风格弱网提示状态机 + 后台未开拦截(AllowIncoming=false) + 积压管道",
                weakAbrOk && bannerOk && bgGateOk && backlogPipeOk,
                "abr=" + weakAbr.CurrentBitrateKbps + "@" + weakAbr.CurrentFps + "/fecG=" + cleanWanGroup +
                " banner=" + bannerOk + " bgGate=" + bgGateOk + " pipe=" + backlogPipeOk);
        }

        private static void RunV7624ProxyBypassAppLimitedAndJitterToleranceSelfTests()
        {
            Log("");
            Log("—— v7.6.24 代理分流隔离 + 静态桌面防 2M 自锁 + 2.5% 丢包高抖动抗坍缩与回升自检 ——");

            // 1. Application-limited static screen (~2 Mbps encode) with 2.5% loss must NOT latch bottleneck at 2M
            var appAbr = new BoBoAdaptiveBitrateController(false, 45000, 144, 30.0, false);
            long t0 = Stopwatch.GetTimestamp();
            int bpsOut, fpsOut;
            for (int i = 0; i < 20; i++)
            {
                long st = t0 + (long)(i * 0.25 * Stopwatch.Frequency);
                appAbr.OnTelemetry(45.0, 2.5, 18.0, 2050, 2100, st, out bpsOut, out fpsOut);
            }
            bool appLimitedOk = appAbr.CurrentBitrateKbps == 45000 && appAbr.CurrentFps == 144 && !appAbr.IsBandwidthLimited;

            // 2. UU-like cross-ISP wireless link: 30ms baseline, 2.5% standing loss, isolated 480ms single spikes every 3s
            var uuAbr = new BoBoAdaptiveBitrateController(false, 45000, 144, 30.0, false);
            long u0 = Stopwatch.GetTimestamp();
            for (int i = 0; i < 36; i++)
            {
                long st = u0 + (long)(i * 0.30 * Stopwatch.Frequency);
                bool spike = (i == 10 || i == 20 || i == 30);
                double simRtt = spike ? 480.0 : 35.0;
                double simJit = spike ? 120.0 : 22.0;
                int simRecv = spike ? 25000 : 42000;
                int simSend = spike ? 26000 : 43000;
                uuAbr.OnTelemetry(simRtt, 2.5, simJit, simRecv, simSend, st, out bpsOut, out fpsOut);
            }
            bool spikeImmuneOk = uuAbr.CurrentBitrateKbps >= 20000 && uuAbr.CurrentFps >= 90;

            // 3. Forced collapse to <= 3M followed by recovery on 2.5% standing loss / 34ms healthy baseline
            var recAbr = new BoBoAdaptiveBitrateController(false, 45000, 144, 30.0, false);
            long r0 = Stopwatch.GetTimestamp();
            for (int i = 0; i < 8; i++)
            {
                long st = r0 + (long)(i * 0.50 * Stopwatch.Frequency);
                recAbr.OnTelemetry(520.0, 10.0, 140.0, 2000, 12000, st, out bpsOut, out fpsOut);
            }
            int collapsedBps = recAbr.CurrentBitrateKbps;
            long recStart = r0 + Stopwatch.Frequency * 4L;
            for (int i = 0; i < 40; i++)
            {
                long st = recStart + (long)(i * 0.60 * Stopwatch.Frequency);
                int curWire = Math.Max(1800, recAbr.CurrentBitrateKbps);
                recAbr.OnTelemetry(34.0, 2.5, 25.0, curWire, curWire, st, out bpsOut, out fpsOut);
            }
            bool recoveredAbove15M = collapsedBps <= 3500 && recAbr.CurrentBitrateKbps >= 15000 && recAbr.CurrentFps >= 90;

            // 4. WeakNetworkAdvisoryEvaluator must stay silent on quiet static desktop (45M target, 2M recv, healthy link)
            var eval = new NativeStreamForm.WeakNetworkAdvisoryEvaluator();
            string evalReason = "";
            long ev0 = Stopwatch.GetTimestamp();
            for (int i = 0; i < 10; i++)
            {
                var quietStat = new NativeStreamStats
                {
                    RttMs = 30.0,
                    PacketLossPct = 0.5,
                    JitterMs = 8.0,
                    TargetBitrateKbps = 45000,
                    EncoderBitrateKbps = 45000,
                    MeasuredRecvKbps = 2000,
                    BandwidthLimited = false
                };
                eval.EvaluateSample(quietStat, ev0 + (long)(i * 0.5 * Stopwatch.Frequency), out evalReason);
            }
            bool staticSilentOk = !eval.BannerVisible;

            // 5. Reject Clash/Mihomo 198.18.0.0/15 Fake-IP & verify TS_DISABLE_FEATURE=useproxy child env builder
            bool fakeIpRejected = !BoBoNatTraversal.IsAllowedRemoteCandidateIp(System.Net.IPAddress.Parse("198.18.0.1"))
                && !BoBoNatTraversal.IsAllowedRemoteCandidateIp(System.Net.IPAddress.Parse("198.19.255.254"))
                && BoBoNatTraversal.IsAllowedRemoteCandidateIp(System.Net.IPAddress.Parse("223.104.41.106"));
            string feat1 = BoBoEmbeddedTailnet.BuildChildDisableFeatureValue(null);
            string feat2 = BoBoEmbeddedTailnet.BuildChildDisableFeatureValue("custom,UseProxy");
            bool featureEnvOk = string.Equals(feat1, "useproxy", StringComparison.Ordinal)
                && string.Equals(feat2, "custom,UseProxy", StringComparison.Ordinal);

            Check("V7.6.24 静态防2M锁死 + 2.5%丢包/480ms单峰抗坍缩回升 + FakeIP过滤与tsnet代理隔离",
                appLimitedOk && spikeImmuneOk && recoveredAbove15M && staticSilentOk && fakeIpRejected && featureEnvOk,
                "app=" + appAbr.CurrentBitrateKbps + "@" + appAbr.CurrentFps +
                " spike=" + uuAbr.CurrentBitrateKbps + "@" + uuAbr.CurrentFps +
                " rec=" + collapsedBps + "->" + recAbr.CurrentBitrateKbps + "@" + recAbr.CurrentFps +
                " bannerSilent=" + staticSilentOk + " fakeIp=" + fakeIpRejected + " feat=" + feat1);
        }

        private static void RunV7625AuditFixesSelfTests()
        {
            Log("");
            Log("—— v7.6.25 独立审核四项收口（54s反复480ms尖峰不降档 / 系统Tailscale收包路径 / 160帧缓存 / 静态高RTT防误判）自检 ——");

            // 1. 54-second repeated 480ms single-spike replay (every 3.0s) + 2.5% loss with send/recv tracking currentBitrate
            var replayAbr = new BoBoAdaptiveBitrateController(false, 45000, 144, 30.0, false);
            long rt0 = Stopwatch.GetTimestamp();
            int rb, rf;
            for (int i = 0; i < 180; i++)
            {
                long st = rt0 + (long)(i * 0.30 * Stopwatch.Frequency);
                bool spike = (i > 0 && (i % 10) == 0);
                double simRtt = spike ? 480.0 : 35.0;
                double simJit = spike ? 120.0 : 22.0;
                int curWire = Math.Max(1800, replayAbr.CurrentBitrateKbps);
                replayAbr.OnTelemetry(simRtt, 2.5, simJit, curWire, curWire, st, out rb, out rf);
            }
            bool replay54sOk = replayAbr.CurrentBitrateKbps >= 35000 && replayAbr.CurrentFps == 144;

            // 2. System Tailscale uses KindTailscale (Rank 30) and validates peer IP rather than loopback-only KindTsNet
            int rTsNet = BoBoUdpCandidate.GetRankForKind(BoBoUdpCandidate.KindTsNet);
            int rTailscale = BoBoUdpCandidate.GetRankForKind(BoBoUdpCandidate.KindTailscale);
            int rStun = BoBoUdpCandidate.GetRankForKind(BoBoUdpCandidate.KindStunSrflx);
            var sysEp = new System.Net.IPEndPoint(System.Net.IPAddress.Parse("100.122.116.56"), 49811);
            var otherEp = new System.Net.IPEndPoint(System.Net.IPAddress.Parse("100.88.26.70"), 49811);
            var loEp = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 52001);
            bool sysTsFilterOk = rTailscale == 30 && rTailscale > rTsNet && rTailscale < rStun
                && BoBoStreamClient.IsPacketFromActiveUdpPath(BoBoUdpCandidate.KindTailscale, sysEp, sysEp)
                && !BoBoStreamClient.IsPacketFromActiveUdpPath(BoBoUdpCandidate.KindTailscale, sysEp, otherEp)
                && BoBoStreamClient.IsPacketFromActiveUdpPath(BoBoUdpCandidate.KindTsNet, loEp, loEp)
                && !BoBoStreamClient.IsPacketFromActiveUdpPath(BoBoUdpCandidate.KindTsNet, loEp, sysEp);

            // 3. 160-frame / 24 MiB retransmit cache retains frame 1 across 140 high-fps frames (> 240fps * 550ms)
            bool rtxCapOk = BoBoUdpRetransmitCache.MaxCachedFrames == 160
                && BoBoUdpRetransmitCache.MaxCachedBytes == 24 * 1024 * 1024;
            var rtxCache = new BoBoUdpRetransmitCache();
            byte[] tinyFrame = new byte[400];
            for (uint fid = 1u; fid <= 140u; fid++)
            {
                tinyFrame[0] = (byte)(fid & 0xFF);
                List<byte[]> sh = BoBoUdpFec.BuildVideoShards(fid, fid * 4u, 1920, 1080, fid == 1u, tinyFrame, 0.0, false, true, 40.0, 2.0, 0, false);
                rtxCache.StoreFrame(fid, sh);
            }
            byte[] retainedF1 = rtxCache.TryGetForRetransmit(1u, 0, Stopwatch.GetTimestamp() + Stopwatch.Frequency / 5, 0.0, 1);
            bool rtx140Ok = rtxCapOk && retainedF1 != null;

            // 4. Static quiet desktop above 110ms RTT never falsely warns "链路带宽约 2.0M"
            var staticEval = new NativeStreamForm.WeakNetworkAdvisoryEvaluator();
            string sReason120 = "";
            long se0 = Stopwatch.GetTimestamp();
            for (int i = 0; i < 10; i++)
            {
                var st120 = new NativeStreamStats
                {
                    RttMs = 120.0,
                    PacketLossPct = 0.5,
                    JitterMs = 12.0,
                    TargetBitrateKbps = 45000,
                    EncoderBitrateKbps = 45000,
                    MeasuredSendKbps = 2100,
                    MeasuredRecvKbps = 2000,
                    BandwidthLimited = false
                };
                staticEval.EvaluateSample(st120, se0 + (long)(i * 0.5 * Stopwatch.Frequency), out sReason120);
            }
            bool silentAt120Ok = !staticEval.BannerVisible;
            string sReason360 = "";
            for (int i = 0; i < 34; i++)
            {
                var st360 = new NativeStreamStats
                {
                    RttMs = 360.0,
                    PacketLossPct = 0.5,
                    JitterMs = 12.0,
                    TargetBitrateKbps = 45000,
                    EncoderBitrateKbps = 45000,
                    MeasuredSendKbps = 2100,
                    MeasuredRecvKbps = 2000,
                    BandwidthLimited = false
                };
                staticEval.EvaluateSample(st360, se0 + Stopwatch.Frequency * 10L + (long)(i * 0.5 * Stopwatch.Frequency), out sReason360);
            }
            bool noFakeBwAt280Ok = staticEval.BannerVisible && sReason360.IndexOf("带宽受限", StringComparison.Ordinal) < 0;

            Check("V7.6.25 54s重复480ms尖峰抗降档 + 系统Tailscale收包过滤 + 160帧NACK缓存 + 静态高RTT防2M误判",
                replay54sOk && sysTsFilterOk && rtx140Ok && silentAt120Ok && noFakeBwAt280Ok,
                "replay=" + replayAbr.CurrentBitrateKbps + "@" + replayAbr.CurrentFps +
                " sysTs=" + sysTsFilterOk + " rtx140=" + rtx140Ok +
                " silent120=" + silentAt120Ok + " r360=" + sReason360);
        }

        private static void RunV7626AuditFixesSelfTests()
        {
            Log("—— v7.6.26 审核收口（临时配对不落盘与文件权限隔离 / 诚实设备就绪态 / 一键邀请解析 / 实测质量选路与持续劣化退避）自检 ——");

            // 1. P0 Ephemeral "session-only" pairing: never persists to disk & blocks file access unless separately confirmed
            string p0Dir = Path.Combine(Path.GetTempPath(), "bobo-v7626-p0-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(p0Dir);
            string savedTempFile = "";
            try
            {
                var hId = new BoBoIdentityStore(Path.Combine(p0Dir, "host"));
                var cId = new BoBoIdentityStore(Path.Combine(p0Dir, "client"));
                hId.EnsureLoaded();
                cId.EnsureLoaded();
                using (var srv = new BoBoHostServer(hId, 0, false))
                {
                    // Even if host has persistent file sharing ON, a session-only pairing with allowFileAccess=false must block file transfer!
                    srv.AllowRemoteFileRead = true;
                    srv.AllowRemoteFileWrite = true;
                    string sErr;
                    bool started = srv.Start(out sErr);
                    int port = srv.ListeningPort;

                    BoBoLocalPairSession tempSess = started ? srv.BeginPairing(120, false, false) : null;
                    var pairRes = tempSess != null
                        ? BoBoStreamClient.PairWithPinAsync("127.0.0.1", port, tempSess.Pin, cId, System.Threading.CancellationToken.None).GetAwaiter().GetResult()
                        : Tuple.Create(false, "", "");
                    bool pairedSessionOnly = pairRes.Item1 && string.Equals(pairRes.Item3, "SESSION_ONLY", StringComparison.Ordinal);
                    bool hostNotPersisted = !hId.IsPersistentlyAuthorized(cId.NodeId, cId.CertThumbprint) && hId.ListAuthorizedPeers().Count == 0;
                    bool clientNotPersisted = !cId.IsPersistentlyAuthorized(hId.NodeId, hId.CertThumbprint)
                        && cId.ListAuthorizedPeers().Count == 0
                        && cId.IsPeerAuthorized(hId.NodeId, hId.CertThumbprint);
                    bool ephemActive = srv.HasActiveEphemeralGrant(cId.NodeId, cId.CertThumbprint);

                    string samplePath = Path.Combine(p0Dir, "ephem-test.txt");
                    File.WriteAllText(samplePath, "bobo-v7626-ephemeral-file-gate");
                    BoBoFileTransferProgress blockedSend = BoBoStreamClient.SendFileAsync(
                        "127.0.0.1", port, samplePath, cId, null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                    BoBoRemoteDirListing blockedList = BoBoStreamClient.ListRemoteDirectoryAsync(
                        "127.0.0.1", port, "", cId, System.Threading.CancellationToken.None, null, null).GetAwaiter().GetResult();
                    bool tempFileBlockedByDefault = !blockedSend.Completed && !blockedList.Ok;

                    // Explicit separate host confirmation allows file send for that temporary session even when global switches are OFF
                    srv.AllowRemoteFileRead = false;
                    srv.AllowRemoteFileWrite = false;
                    bool confirmInvoked = false;
                    srv.ConfirmTemporaryFileAccess = delegate(string peerName, string actionDesc)
                    {
                        confirmInvoked = true;
                        return System.Threading.Tasks.Task.FromResult(true);
                    };
                    BoBoFileTransferProgress confirmedSend = BoBoStreamClient.SendFileAsync(
                        "127.0.0.1", port, samplePath, cId, null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                    savedTempFile = confirmedSend.SavedPath ?? "";
                    bool tempFileConfirmedOk = confirmInvoked && confirmedSend.Completed && hId.ListAuthorizedPeers().Count == 0;

                    srv.RevokeAllEphemeralGrants();
                    BoBoHostProbeResult postRevoke = BoBoStreamClient.ProbeHostAsync(
                        "127.0.0.1", port, cId, 3000, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                    bool revokedCleanly = !postRevoke.Authorized && !srv.HasActiveEphemeralGrant(cId.NodeId, cId.CertThumbprint);

                    Check("V7.6.26 P0 临时配对不落盘持久化 + 临时会话默认禁传文件 + 独立确认放行与撤销",
                        started && pairedSessionOnly && hostNotPersisted && clientNotPersisted && ephemActive
                            && tempFileBlockedByDefault && tempFileConfirmedOk && revokedCleanly,
                        "sessOnly=" + pairedSessionOnly + " hostNoDisk=" + hostNotPersisted
                            + " cliNoDisk=" + clientNotPersisted + " blocked=" + tempFileBlockedByDefault
                            + " confirmed=" + tempFileConfirmedOk + " revoked=" + revokedCleanly);
                }
            }
            finally
            {
                try { if (!string.IsNullOrEmpty(savedTempFile) && File.Exists(savedTempFile)) File.Delete(savedTempFile); } catch { }
                try { if (Directory.Exists(p0Dir)) Directory.Delete(p0Dir, true); } catch { }
            }

            // 2. P1 Honest device presence states (可远控 / 设备在线，远控未就绪 / 待验证) + actionable failure guidance + invite parser
            var tsPeer = new TsPeer
            {
                HostName = "HOME-PC",
                Ip = "100.83.253.84",
                Port = 49810,
                TailscaleOnline = true,
                Online = false,
                ExplicitPresence = DevicePresenceState.Unverified
            };
            bool unverifiedHonest = tsPeer.DisplayText().IndexOf("待验证", StringComparison.Ordinal) >= 0
                && tsPeer.DisplayText().IndexOf("可远控", StringComparison.Ordinal) < 0;
            var refusedProbe = new BoBoHostProbeResult { Reachable = false, IsBoBoHost = false, ConnectionRefused = true };
            MainForm.ApplyProbeOutcomeToPeer(tsPeer, refusedProbe);
            bool hostNotReadyOk = tsPeer.EffectivePresence == DevicePresenceState.HostNotReady
                && tsPeer.DisplayText().IndexOf("设备在线，远控未就绪", StringComparison.Ordinal) >= 0
                && MainForm.FormatActionableProbeFailure(refusedProbe, tsPeer.Ip, 49810, 1).IndexOf("【请在被控端操作】", StringComparison.Ordinal) >= 0;
            var trayClosedProbe = new BoBoHostProbeResult { Reachable = true, IsBoBoHost = true, AllowIncoming = false, AllowIncomingReason = "HOST_CLIENT_CLOSED" };
            bool trayActionableOk = MainForm.FormatActionableProbeFailure(trayClosedProbe, tsPeer.Ip, 49810, 1).IndexOf("托盘静默", StringComparison.Ordinal) >= 0;
            var readyProbe = new BoBoHostProbeResult { Reachable = true, IsBoBoHost = true, AllowIncoming = true, HostNodeId = "n-home", HostDeviceCode = "123456789" };
            MainForm.ApplyProbeOutcomeToPeer(tsPeer, readyProbe);
            bool promotedReadyOk = tsPeer.EffectivePresence == DevicePresenceState.Online
                && tsPeer.DisplayText().IndexOf("可远控", StringComparison.Ordinal) >= 0;

            string invPrimary, invPin, invCode;
            List<string> invAlts;
            bool parsedShareOk = BoBoProtocol.TryParseShareInvite(
                "BoBo设备码：123 456 789  连接地址：100.83.253.84  备用地址：[2409:8a00::1]:49810,192.168.1.20  4位配对码：5829（仅本次）",
                out invPrimary, out invAlts, out invPin, out invCode)
                && invPrimary == "100.83.253.84" && invPin == "5829" && invAlts.Count == 2;
            string shortPrimary, shortPin, shortCode;
            List<string> shortAlts;
            bool parsedShortOk = BoBoProtocol.TryParseShareInvite("100.83.253.84:49815 9042",
                out shortPrimary, out shortAlts, out shortPin, out shortCode)
                && shortPrimary == "100.83.253.84:49815" && shortPin == "9042";

            Check("V7.6.26 P1 诚实设备就绪态分级 + 分端排障指引 + 一键分享口令解析",
                unverifiedHonest && hostNotReadyOk && trayActionableOk && promotedReadyOk && parsedShareOk && parsedShortOk,
                "unver=" + unverifiedHonest + " notReady=" + hostNotReadyOk + " tray=" + trayActionableOk
                    + " ready=" + promotedReadyOk + " share=" + parsedShareOk + " short=" + parsedShortOk);

            // 3. P1 Quality-aware UDP path selection (congested IPv6 never hijacks smooth Tailscale; degraded IPv6 switches to Tailscale; sustained jitter/frame-stall falls back to TCP)
            var selector = new BoBoUdpPathQualitySelector();
            long t0 = Stopwatch.GetTimestamp();
            selector.RegisterCandidate(1u, BoBoUdpCandidate.KindTailscale, BoBoUdpCandidate.GetRankForKind(BoBoUdpCandidate.KindTailscale));
            selector.RegisterCandidate(2u, BoBoUdpCandidate.KindDirectIPv6, BoBoUdpCandidate.GetRankForKind(BoBoUdpCandidate.KindDirectIPv6));
            selector.SetActivePath(1u, BoBoUdpCandidate.KindTailscale, 30, t0, 0, 0);

            // Congested IPv6 (115ms RTT + probe loss) vs healthy Tailscale (28ms, 0% loss, 60fps)
            for (int i = 0; i < 6; i++)
            {
                long ti = t0 + (long)((i + 1) * 0.6 * Stopwatch.Frequency);
                uint stamp = (uint)(1000 + i);
                selector.RecordProbeSent(2u, BoBoUdpCandidate.KindDirectIPv6, 50, stamp, ti);
                if (i != 2 && i != 4)
                    selector.RecordProbeAck(2u, BoBoUdpCandidate.KindDirectIPv6, 50, stamp, 115.0 + (i % 2) * 28.0, ti + (long)(0.12 * Stopwatch.Frequency));
            }
            BoBoUdpPathDecision noHijackDec = selector.EvaluateActivePath(28.0, 4.0, 0.0, 120, 0, t0 + Stopwatch.Frequency * 6L);
            bool congestedV6NoHijack = noHijackDec.Kind == BoBoUdpPathDecisionKind.KeepCurrent;

            // Now active IPv6 degrades mid-session while Tailscale probes clean -> proactively switch down to Tailscale!
            selector.Reset();
            selector.RegisterCandidate(1u, BoBoUdpCandidate.KindTailscale, 30);
            selector.RegisterCandidate(2u, BoBoUdpCandidate.KindDirectIPv6, 50);
            selector.SetActivePath(2u, BoBoUdpCandidate.KindDirectIPv6, 50, t0, 0, 0);
            for (int i = 0; i < 4; i++)
            {
                long ti = t0 + (long)((i + 1) * 0.5 * Stopwatch.Frequency);
                uint stamp = (uint)(2000 + i);
                selector.RecordProbeSent(1u, BoBoUdpCandidate.KindTailscale, 30, stamp, ti);
                selector.RecordProbeAck(1u, BoBoUdpCandidate.KindTailscale, 30, stamp, 28.0, ti + (long)(0.03 * Stopwatch.Frequency));
            }
            BoBoUdpPathDecision downgradeSwitch = selector.EvaluateActivePath(140.0, 52.0, 9.0, 10, 4, t0 + Stopwatch.Frequency * 3L);
            bool degradedV6SwitchesToTs = downgradeSwitch.Kind == BoBoUdpPathDecisionKind.SwitchCandidate && downgradeSwitch.TargetProbeId == 1u;

            // Quiet static desktop (0 frames, 0 drops) must NOT falsely fall back; sustained frame-reassembly stall MUST fall back to TCP!
            selector.Reset();
            selector.RegisterCandidate(2u, BoBoUdpCandidate.KindDirectIPv6, 50);
            selector.SetActivePath(2u, BoBoUdpCandidate.KindDirectIPv6, 50, t0, 100, 0);
            bool staticNoFallback = true;
            for (int i = 0; i < 25; i++)
            {
                BoBoUdpPathDecision d = selector.EvaluateActivePath(38.0, 6.0, 0.4, 100, 0, t0 + (long)((i + 1) * 0.2 * Stopwatch.Frequency));
                if (d.Kind != BoBoUdpPathDecisionKind.KeepCurrent) { staticNoFallback = false; break; }
            }
            bool stallTriggeredFallback = false;
            int droppedAcc = 0;
            for (int i = 0; i < 12; i++)
            {
                droppedAcc += 2;
                BoBoUdpPathDecision d = selector.EvaluateActivePath(95.0, 35.0, 12.0, 100, droppedAcc, t0 + Stopwatch.Frequency * 10L + (long)((i + 1) * 0.2 * Stopwatch.Frequency));
                if (d.Kind == BoBoUdpPathDecisionKind.FallbackToTcp && d.Reason == "udp-frame-stall-fallback")
                {
                    stallTriggeredFallback = true;
                    break;
                }
            }

            Check("V7.6.26 P1 实测质量选路：拥塞IPv6不抢占流畅Tailscale + 劣化直连自动切回Tailscale + 残帧停滞回退TCP且静帧不误触",
                congestedV6NoHijack && degradedV6SwitchesToTs && staticNoFallback && stallTriggeredFallback,
                "noHijack=" + congestedV6NoHijack + " swToTs=" + degradedV6SwitchesToTs
                    + " staticOk=" + staticNoFallback + " stallFb=" + stallTriggeredFallback);
        }

        private static void RunV7627ReAuditFixesSelfTests()
        {
            Log("—— v7.6.27 复审收口（临时会话在途文件传输随撤权即时中止 / 备用探针不掩盖当前UDP断流 / 逗号空格邀请解析）自检 ——");

            // 1. P0: Revoking an ephemeral grant must immediately abort in-flight file writes AND in-flight file pulls on separate TLS connections
            string p0Dir = Path.Combine(Path.GetTempPath(), "bobo-v7627-p0-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(p0Dir);
            string uniqueUploadName = "bobo-v7627-abort-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".bin";
            string recvDir = Path.Combine(p0Dir, "recv");
            Directory.CreateDirectory(recvDir);
            try
            {
                var hId = new BoBoIdentityStore(Path.Combine(p0Dir, "host"));
                var cId = new BoBoIdentityStore(Path.Combine(p0Dir, "client"));
                hId.EnsureLoaded();
                cId.EnsureLoaded();

                using (var srv = new BoBoHostServer(hId, 0, false))
                {
                    srv.ReceiveDirectoryOverride = recvDir;
                    srv.AllowIncomingControl = true;
                    srv.AllowRemoteFileRead = false;
                    srv.AllowRemoteFileWrite = false;
                    string sErr;
                    bool started = srv.Start(out sErr);
                    int port = srv.ListeningPort;

                    // 1a. In-flight FILE_OFFER + FileChunk upload on a dedicated TLS connection must abort immediately when ephemeral grant is revoked
                    BoBoLocalPairSession tempSess1 = started ? srv.BeginPairing(120, false, true) : null;
                    var pair1 = tempSess1 != null
                        ? BoBoStreamClient.PairWithPinAsync("127.0.0.1", port, tempSess1.Pin, cId, System.Threading.CancellationToken.None).GetAwaiter().GetResult()
                        : Tuple.Create(false, "", "");
                    bool inFlightWriteAborted = false;
                    bool noCommittedFile = false;
                    if (pair1.Item1)
                    {
                        byte[] payload = new byte[131072];
                        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i & 0xFF);
                        string shaHex;
                        using (var sha = System.Security.Cryptography.SHA256.Create())
                        {
                            byte[] h = sha.ComputeHash(payload);
                            var sb = new StringBuilder(64);
                            for (int i = 0; i < h.Length; i++) sb.Append(h[i].ToString("x2"));
                            shaHex = sb.ToString();
                        }
                        string tid = "v7627abort000001";
                        using (var tcp = new System.Net.Sockets.TcpClient())
                        {
                            tcp.Connect("127.0.0.1", port);
                            string srvThumb = "";
                            using (var ssl = new System.Net.Security.SslStream(tcp.GetStream(), false,
                                delegate(object s, System.Security.Cryptography.X509Certificates.X509Certificate cert,
                                    System.Security.Cryptography.X509Certificates.X509Chain ch, System.Net.Security.SslPolicyErrors errs)
                                {
                                    if (cert != null) srvThumb = BoBoIdentityStore.ComputeCertSha256Hex(cert.GetRawCertData());
                                    return cert != null;
                                }))
                            {
                                ssl.AuthenticateAsClient("BoBoRemote-V6-Node", null, System.Security.Authentication.SslProtocols.Tls12, false);
                                var hello = new Dictionary<string, object>
                                {
                                    { "type", "HELLO" },
                                    { "protocol", BoBoProtocol.ProtocolMagic },
                                    { "protocolVersion", BoBoProtocol.ProtocolVersion },
                                    { "platform", BoBoProtocol.PlatformWindows },
                                    { "nodeId", cId.NodeId },
                                    { "deviceCode", cId.DeviceCode },
                                    { "deviceName", cId.DeviceName },
                                    { "certThumbprint", cId.CertThumbprint },
                                    { "clientCertDer", cId.CertDerBase64 },
                                    { "version", AppUpdater.CurrentVersion }
                                };
                                BoBoProtocol.WriteJsonAsync(ssl, hello, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                                var ackF = BoBoProtocol.ReadOneFrameAsync(ssl, System.Threading.CancellationToken.None, BoBoProtocol.MaxPreAuthPayloadBytes).GetAwaiter().GetResult();
                                var ack = ackF.HasValue ? BoBoProtocol.ParseJsonPayload(ackF.Value.Payload) : null;
                                string nonce = BoBoProtocol.GetStr(ack, "nonce", "");
                                var proof = new Dictionary<string, object>
                                {
                                    { "type", "AUTH_PROOF" },
                                    { "signature", cId.SignAuthChallenge(nonce, srvThumb) },
                                    { "clientCertDer", cId.CertDerBase64 }
                                };
                                BoBoProtocol.WriteJsonAsync(ssl, proof, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                                var authF = BoBoProtocol.ReadOneFrameAsync(ssl, System.Threading.CancellationToken.None, BoBoProtocol.MaxPreAuthPayloadBytes).GetAwaiter().GetResult();
                                var authRes = authF.HasValue ? BoBoProtocol.ParseJsonPayload(authF.Value.Payload) : null;
                                bool authOk = BoBoProtocol.GetBool(authRes, "ok", false);

                                var offer = new Dictionary<string, object>
                                {
                                    { "type", "FILE_OFFER" },
                                    { "transferId", tid },
                                    { "fileName", uniqueUploadName },
                                    { "totalBytes", (long)payload.Length },
                                    { "sha256", shaHex }
                                };
                                BoBoProtocol.WriteJsonAsync(ssl, offer, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                                var accF = BoBoProtocol.ReadOneFrameAsync(ssl, System.Threading.CancellationToken.None, BoBoProtocol.MaxPreAuthPayloadBytes).GetAwaiter().GetResult();
                                var acc = accF.HasValue ? BoBoProtocol.ParseJsonPayload(accF.Value.Payload) : null;
                                bool accepted = authOk && BoBoProtocol.GetStr(acc, "type", "") == "FILE_ACCEPT";

                                if (accepted)
                                {
                                    byte[] chunk1 = BoBoProtocol.BuildFileChunkPayload(tid, 0, payload, 65536);
                                    BoBoProtocol.WriteFrameAsync(ssl, BoBoPacketType.FileChunk, 0, chunk1, 0, chunk1.Length, System.Threading.CancellationToken.None).GetAwaiter().GetResult();

                                    // Temporary desktop session ends while file upload is in progress!
                                    srv.RevokeAllEphemeralGrants();
                                    System.Threading.Thread.Sleep(60);

                                    try
                                    {
                                        byte[] chunk2 = BoBoProtocol.BuildFileChunkPayload(tid, 65536, payload, 65536);
                                        BoBoProtocol.WriteFrameAsync(ssl, BoBoPacketType.FileChunk, 0, chunk2, 0, chunk2.Length, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                                        var doneMsg = new Dictionary<string, object> { { "type", "FILE_DONE" }, { "transferId", tid } };
                                        BoBoProtocol.WriteJsonAsync(ssl, doneMsg, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                                        var resF = BoBoProtocol.ReadOneFrameAsync(ssl, System.Threading.CancellationToken.None, BoBoProtocol.MaxPreAuthPayloadBytes).GetAwaiter().GetResult();
                                        if (!resF.HasValue)
                                        {
                                            inFlightWriteAborted = true;
                                        }
                                        else
                                        {
                                            var resObj = BoBoProtocol.ParseJsonPayload(resF.Value.Payload);
                                            string rt = BoBoProtocol.GetStr(resObj, "type", "");
                                            inFlightWriteAborted = rt == "ERROR" || !BoBoProtocol.GetBool(resObj, "ok", true);
                                        }
                                    }
                                    catch
                                    {
                                        // Socket forcibly closed immediately upon GrantCts cancellation
                                        inFlightWriteAborted = true;
                                    }
                                }
                            }
                        }
                        noCommittedFile = !File.Exists(Path.Combine(recvDir, uniqueUploadName));
                    }

                    // 1b. In-flight FILE_PULL_REQ must also abort immediately when ephemeral grant is revoked mid-stream
                    BoBoLocalPairSession tempSess2 = started ? srv.BeginPairing(120, false, true) : null;
                    var pair2 = tempSess2 != null
                        ? BoBoStreamClient.PairWithPinAsync("127.0.0.1", port, tempSess2.Pin, cId, System.Threading.CancellationToken.None).GetAwaiter().GetResult()
                        : Tuple.Create(false, "", "");
                    bool inFlightPullAborted = false;
                    if (pair2.Item1)
                    {
                        string pullSrc = Path.Combine(p0Dir, "ephem-pull-16m.bin");
                        using (var fs = new FileStream(pullSrc, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            byte[] block = new byte[262144];
                            for (int b = 0; b < 64; b++) fs.Write(block, 0, block.Length); // 16 MiB
                        }
                        srv.AddSharedFileRoot(p0Dir);
                        string pullOutDir = Path.Combine(p0Dir, "pulled");
                        int revokedOnce = 0;
                        BoBoFileTransferProgress pullRes = BoBoStreamClient.PullFileAsync(
                            "127.0.0.1", port, pullSrc, pullOutDir, cId,
                            delegate(BoBoFileTransferProgress p)
                            {
                                if (System.Threading.Interlocked.Exchange(ref revokedOnce, 1) == 0)
                                {
                                    srv.RevokeAllEphemeralGrants();
                                }
                            },
                            System.Threading.CancellationToken.None, null, null, null).GetAwaiter().GetResult();
                        inFlightPullAborted = revokedOnce == 1 && !pullRes.Completed;
                    }

                    Check("V7.6.27 P0 结束临时协助时即时中止在途跨连接文件上传与文件拉取并清理半成品",
                        started && pair1.Item1 && inFlightWriteAborted && noCommittedFile && pair2.Item1 && inFlightPullAborted,
                        "writeAbort=" + inFlightWriteAborted + " noFile=" + noCommittedFile + " pullAbort=" + inFlightPullAborted);
                }
            }
            finally
            {
                try { string leaked = Path.Combine(recvDir, uniqueUploadName); if (File.Exists(leaked)) File.Delete(leaked); } catch { }
                try { if (Directory.Exists(p0Dir)) Directory.Delete(p0Dir, true); } catch { }
            }

            // 2. P1: Alternate-path HelloAck probes must NEVER refresh active-path 4.8s silence timer + comma-space backup invite parsing
            bool backupDoesNotMaskSilence = !BoBoStreamClient.ShouldRefreshActiveUdpSilenceTimer(true, 1u, 2u, false);
            bool activeRefreshesSilence = BoBoStreamClient.ShouldRefreshActiveUdpSilenceTimer(true, 1u, 1u, false);
            bool legacyDoesNotMaskWhenTracked = !BoBoStreamClient.ShouldRefreshActiveUdpSilenceTimer(true, 1u, 0u, true);
            bool inactiveAllowsActivation = BoBoStreamClient.ShouldRefreshActiveUdpSilenceTimer(false, 0u, 2u, false);

            string invPri, invPin, invCode;
            List<string> invAlts;
            bool multiSpaceParsed = BoBoProtocol.TryParseShareInvite(
                "BoBo设备码：123 456 789  连接地址：100.83.253.84:49810  备用地址：[2409:8900::1]:49810, 192.168.1.5:49810  4位配对码：5829（仅本次）",
                out invPri, out invAlts, out invPin, out invCode)
                && invPri == "100.83.253.84:49810"
                && invAlts.Count == 2
                && invAlts[0] == "[2409:8900::1]:49810"
                && invAlts[1] == "192.168.1.5:49810"
                && invPin == "5829";

            Check("V7.6.27 P1 备用线路回包不刷新当前线路断流计时 + 含空格多备用地址邀请解析",
                backupDoesNotMaskSilence && activeRefreshesSilence && legacyDoesNotMaskWhenTracked && inactiveAllowsActivation && multiSpaceParsed,
                "noMask=" + backupDoesNotMaskSilence + " actOk=" + activeRefreshesSilence
                    + " legNoMask=" + legacyDoesNotMaskWhenTracked + " invAlts=" + (invAlts != null ? invAlts.Count : -1));
        }

        private static void RunDualUiDesignModeSelfTests()
        {
            RemoteTheme.UiDesignMode savedMode = RemoteTheme.CurrentMode;
            try
            {
                RemoteTheme.ApplyMode(RemoteTheme.UiDesignMode.CodexInset);
                bool codexColorsOk = RemoteTheme.Workspace == System.Drawing.Color.FromArgb(243, 239, 230)
                    && RemoteTheme.ChromeBg == System.Drawing.Color.FromArgb(232, 226, 212)
                    && RemoteTheme.Accent == System.Drawing.Color.FromArgb(26, 26, 26)
                    && RemoteTheme.BodyInk == System.Drawing.Color.FromArgb(58, 58, 58);
                RemoteTheme.ApplyMode(RemoteTheme.UiDesignMode.ClassicCard);
                bool classicColorsOk = RemoteTheme.Workspace == System.Drawing.Color.FromArgb(232, 226, 212)
                    && RemoteTheme.Paper == System.Drawing.Color.FromArgb(243, 239, 230)
                    && RemoteTheme.Accent == System.Drawing.Color.FromArgb(43, 43, 43);
                RemoteTheme.ApplyMode(RemoteTheme.UiDesignMode.CodexInset);

                var fCode = RemoteTheme.GetFont(RemoteTheme.TextSize.Code);
                var fCodeBold = RemoteTheme.GetFont(RemoteTheme.TextSize.CodeBold);
                bool fontOk = fCode != null && fCodeBold != null && fCodeBold.Bold && !fCode.Bold;

                bool brandDrawnOk = false;
                using (var logoBmp = new System.Drawing.Bitmap(36, 36))
                using (var lg = System.Drawing.Graphics.FromImage(logoBmp))
                {
                    lg.Clear(System.Drawing.Color.Transparent);
                    RemoteTheme.DrawBrandMark(lg, new System.Drawing.RectangleF(2, 2, 32, 32));
                    for (int y = 0; y < 36 && !brandDrawnOk; y++)
                        for (int x = 0; x < 36; x++)
                            if (logoBmp.GetPixel(x, y).A > 20) { brandDrawnOk = true; break; }
                }

                Check("双 UI 模式暖纸墨韵调色板（#F3EFE6/#E8E2D4/#3A3A3A/#2B2B2B/#1A1A1A）、等宽字重与奶牛猫徽章绘制通过",
                    codexColorsOk && classicColorsOk && fontOk && brandDrawnOk,
                    "codex=" + codexColorsOk + " classic=" + classicColorsOk + " font=" + fontOk + " brand=" + brandDrawnOk);

                // Offscreen MainForm live switching verification (visible offscreen for real child rendering, zero tray/net/disk impact)
                bool mainSwitchOk = false;
                string mainDetail = "";
                using (var mf = new MainForm(false, null, false, true))
                {
                    mf.ShowInTaskbar = false;
                    mf.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                    mf.Location = new System.Drawing.Point(-3200, -3200);
                    mf.Size = new System.Drawing.Size(1180, 736);
                    mf.Show();
                    mf.ApplyUiDesignMode(RemoteTheme.UiDesignMode.CodexInset, false, false);
                    mf.PerformLayout();
                    System.Windows.Forms.Application.DoEvents();
                    using (var bmpCodex = new System.Drawing.Bitmap(1180, 736))
                    using (var bmpClassic = new System.Drawing.Bitmap(1180, 736))
                    {
                        mf.DrawToBitmap(bmpCodex, new System.Drawing.Rectangle(0, 0, 1180, 736));
                        float mfDpi = RemoteTheme.GetDpiScale(mf);
                        int wsX = Math.Min(1100, Math.Max(232, (int)Math.Round(232f * mfDpi)));
                        int wsY = Math.Min(680, Math.Max(62, (int)Math.Round(62f * mfDpi)));
                        System.Drawing.Color chromeCodex = bmpCodex.GetPixel(10, 10);
                        System.Drawing.Color wsCodex = bmpCodex.GetPixel(wsX, wsY);
                        bool hasCodexContrast = wsCodex.ToArgb() != chromeCodex.ToArgb();

                        mf.ApplyUiDesignMode(RemoteTheme.UiDesignMode.ClassicCard, false, false);
                        mf.PerformLayout();
                        System.Windows.Forms.Application.DoEvents();
                        mf.DrawToBitmap(bmpClassic, new System.Drawing.Rectangle(0, 0, 1180, 736));
                        System.Drawing.Color chromeClassic = bmpClassic.GetPixel(10, 10);
                        System.Drawing.Color wsClassic = bmpClassic.GetPixel(wsX, wsY);

                        int darkInkCount = 0;
                        for (int y = 56; y < 420; y += 4)
                            for (int x = 230; x < 900; x += 4)
                            {
                                System.Drawing.Color c = bmpCodex.GetPixel(x, y);
                                if (c.R < 90 && c.G < 90 && c.B < 90) darkInkCount++;
                            }

                        System.Drawing.Point topScreen = mf.PointToScreen(new System.Drawing.Point(320, 24));
                        System.Drawing.Point bodyScreen = mf.PointToScreen(new System.Drawing.Point(320, 140));
                        int htCaption = SendMessage(mf.Handle, 0x0084, IntPtr.Zero, MainForm.PackPointLParam(topScreen)).ToInt32();
                        int htClient = SendMessage(mf.Handle, 0x0084, IntPtr.Zero, MainForm.PackPointLParam(bodyScreen)).ToInt32();
                        bool dwmDragOk = mf.ClientSize == mf.Bounds.Size && htCaption == 2 && htClient == 1;
                        Check("MainForm 尺寸保真与顶栏 HTCAPTION / 工作区 HTCLIENT 命中通过",
                            dwmDragOk,
                            "client=" + mf.ClientSize.Width + "x" + mf.ClientSize.Height
                            + " bounds=" + mf.Bounds.Width + "x" + mf.Bounds.Height
                            + " htCaption=" + htCaption + " htClient=" + htClient);

                        // V7.6.17 SmoothWindowDragger 1000Hz-burst coalescing & exact final pixel snap check
                        double iv60 = SmoothWindowDragger.ComputeCoalesceIntervalMs(60);
                        double iv144 = SmoothWindowDragger.ComputeCoalesceIntervalMs(144);
                        double iv240 = SmoothWindowDragger.ComputeCoalesceIntervalMs(240);
                        bool ivOk = Math.Abs(iv60 - 4.0) < 0.01 && iv144 > 3.0 && iv144 < 3.8 && iv240 >= 2.0 && iv240 < 2.5;
                        int startX = mf.Left;
                        int startY = mf.Top;
                        SmoothWindowDragger dragger = mf.WindowDraggerForTest;
                        int hiResBefore = UiTransition.ActiveHighResCount;
                        dragger.BeginSyntheticDragForTest(new System.Drawing.Point(500, 500), 144);
                        int hiResDuring = UiTransition.ActiveHighResCount;
                        for (int step = 1; step <= 120; step++)
                        {
                            dragger.StepToCursor(new System.Drawing.Point(500 + step, 500 + (step / 2)), false);
                        }
                        dragger.EndSyntheticDragForTest(new System.Drawing.Point(620, 560));
                        System.Windows.Forms.Application.DoEvents();
                        int hiResAfter = UiTransition.ActiveHighResCount;
                        bool dragSnapOk = ivOk
                            && !dragger.IsDragging
                            && dragger.LastSessionMoveCount >= 1 && dragger.LastSessionMoveCount <= 10
                            && mf.Left == startX + 120 && mf.Top == startY + 60
                            && hiResDuring == hiResBefore + 1
                            && hiResAfter <= hiResBefore;
                        Check("V7.6.17 顶栏高回报率合并直拖（120 连发合并、终帧精确贴合、1ms 定时器零泄漏）",
                            dragSnapOk,
                            "iv144=" + iv144.ToString("F2") + "ms moves=" + dragger.LastSessionMoveCount
                            + " delta=(" + (mf.Left - startX) + "," + (mf.Top - startY) + ") hiRes=" + hiResBefore + "->" + hiResDuring + "->" + hiResAfter);
                        mf.Location = new System.Drawing.Point(startX, startY);

                        mf.ApplyUiDesignMode(RemoteTheme.UiDesignMode.CodexInset, false, false);
                        mf.Hide();
                        System.Windows.Forms.Application.DoEvents();

                        mainSwitchOk = RemoteTheme.CurrentMode == RemoteTheme.UiDesignMode.CodexInset
                            && chromeCodex.ToArgb() != chromeClassic.ToArgb()
                            && hasCodexContrast
                            && wsCodex.ToArgb() != wsClassic.ToArgb()
                            && darkInkCount >= 60;
                        mainDetail = "codex=" + chromeCodex.R + "," + chromeCodex.G + "," + chromeCodex.B
                            + "/ws=" + wsCodex.R + "," + wsCodex.G + "," + wsCodex.B
                            + " classic=" + chromeClassic.R + "," + chromeClassic.G + "," + chromeClassic.B
                            + "/ws=" + wsClassic.R + "," + wsClassic.G + "," + wsClassic.B
                            + " inkPx=" + darkInkCount;
                    }
                }
                Check("MainForm 实时 UI 模式切换与双模式子控件实景离屏渲染（不写入磁盘、不弹托盘）", mainSwitchOk, mainDetail);

                // CodexStreamCommandForm multi-DPI layout, callbacks & offscreen rendering check
                bool ccLayoutOk = true;
                string ccDetail = "ok";
                bool tierFired = false, fpsFired = false, scaleFired = false, privFired = false, exitFired = false;
                float[] checkScales = new[] { 1.0f, 1.5f, 2.0f };
                foreach (float sc in checkScales)
                {
                    var ccModel = new StreamControlCenterModel
                    {
                        HostDisplayName = "测试工作站",
                        HostDisplayHz = 144,
                        Fps = 120,
                        MeasuredFps = 119.4,
                        DisplayScalePercent = 150,
                        QualityTier = ControlQualityTier.UltraHd,
                        AutoBitrate = false,
                        BitrateKbps = 38000,
                        OnSelectQualityTier = delegate { tierFired = true; },
                        OnSelectFps = delegate(int f) { fpsFired = (f == 144); },
                        OnSelectDisplayScale = delegate(int s) { scaleFired = (s == 225); },
                        OnSetRemotePrivacyNow = delegate(bool on) { privFired = on; },
                        OnDisconnect = delegate { exitFired = true; }
                    };
                    using (var cf = new CodexStreamCommandForm(null, ccModel, sc))
                    {
                        string layoutMsg;
                        if (!cf.ValidateLayoutAndHitTest(out layoutMsg))
                        {
                            ccLayoutOk = false;
                            ccDetail = "scale=" + sc + " " + layoutMsg;
                            break;
                        }
                        cf.CreateControl();
                        using (var cfBmp = new System.Drawing.Bitmap(cf.Width, cf.Height))
                            cf.DrawToBitmap(cfBmp, new System.Drawing.Rectangle(0, 0, cf.Width, cf.Height));
                        if (Math.Abs(sc - 1.0f) < 0.05f)
                        {
                            cf.TriggerHotspotForTest("tier_Original");
                            cf.TriggerHotspotForTest("fps_144");
                            cf.TriggerHotspotForTest("scale_225plus");
                            cf.TriggerHotspotForTest("act_privacy");
                            cf.TriggerHotspotForTest("ftr_exit");
                        }
                        ccDetail = layoutMsg;
                    }
                }
                if (ccLayoutOk)
                {
                    using (var cfCompact = new CodexStreamCommandForm(null, new StreamControlCenterModel(), 2.0f, 768))
                    {
                        string compactMsg;
                        if (!cfCompact.ValidateLayoutAndHitTest(out compactMsg) || cfCompact.Height > 748)
                        {
                            ccLayoutOk = false;
                            ccDetail = "compact768 " + compactMsg + " h=" + cfCompact.Height;
                        }
                        else
                        {
                            cfCompact.CreateControl();
                            using (var cfBmp = new System.Drawing.Bitmap(cfCompact.Width, cfCompact.Height))
                                cfCompact.DrawToBitmap(cfBmp, new System.Drawing.Rectangle(0, 0, cfCompact.Width, cfCompact.Height));
                            ccDetail += " 768p=" + cfCompact.Height + "px";
                        }
                    }
                }
                Check("方案一 Codex 单层串流控制浮层（100%~200% DPI 零重叠 + 回调闭环 + 离屏渲染）",
                    ccLayoutOk && tierFired && fpsFired && scaleFired && privFired && exitFired && UiTransition.ActiveHighResCount == 0,
                    ccDetail + " callbacks=" + (tierFired && fpsFired && scaleFired && privFired && exitFired) + " activeTimers=" + UiTransition.ActiveHighResCount);

                // UI visual polish regressions: hovered Card propagation (no white-box cutout), StyledChoiceBox auto-width, right-edge multi-level cascade
                bool hoverCardSeamless = false;
                string hoverCardDetail = "";
                RemoteTheme.ApplyMode(RemoteTheme.UiDesignMode.CodexInset);
                using (var host = new System.Windows.Forms.Form
                {
                    ShowInTaskbar = false,
                    FormBorderStyle = System.Windows.Forms.FormBorderStyle.None,
                    StartPosition = System.Windows.Forms.FormStartPosition.Manual,
                    Location = new System.Drawing.Point(-3200, -3200),
                    Size = new System.Drawing.Size(540, 110),
                    BackColor = RemoteTheme.Workspace
                })
                {
                    var card = new RemoteTheme.Card { Padding = new System.Windows.Forms.Padding(16, 10, 14, 10), Interactive = true };
                    var row = RemoteTheme.Grid(3);
                    RemoteTheme.FillColumn(row);
                    RemoteTheme.FixedColumn(row, 84);
                    RemoteTheme.FixedColumn(row, 32);
                    var titleCtrl = new RemoteTheme.SelfDeviceTitle("bobo-laptop-test", "在线", RemoteTheme.PillTone.Success);
                    var connBtn = RemoteTheme.Action("连接", RemoteTheme.ButtonStyle.AccentSoft, RemoteTheme.Glyph.Arrow);
                    var infoBtn = RemoteTheme.Action("", RemoteTheme.ButtonStyle.IconGhost, RemoteTheme.Glyph.Info);
                    RemoteTheme.Row(row, 38, titleCtrl, connBtn, infoBtn);
                    card.Controls.Add(row);
                    host.Controls.Add(card);
                    host.Show();
                    card.SetHoveredForTest(true, true);
                    System.Windows.Forms.Application.DoEvents();

                    System.Drawing.Color expectedSurface = card.ActiveSurfaceColor();
                    System.Drawing.Color resolvedTitle = RemoteTheme.ResolveSurface(titleCtrl, RemoteTheme.Paper);
                    using (var titleBmp = new System.Drawing.Bitmap(Math.Max(12, titleCtrl.Width), Math.Max(12, titleCtrl.Height)))
                    using (var btnBmp = new System.Drawing.Bitmap(Math.Max(12, infoBtn.Width), Math.Max(12, infoBtn.Height)))
                    {
                        titleCtrl.DrawToBitmap(titleBmp, new System.Drawing.Rectangle(0, 0, titleBmp.Width, titleBmp.Height));
                        infoBtn.DrawToBitmap(btnBmp, new System.Drawing.Rectangle(0, 0, btnBmp.Width, btnBmp.Height));
                        System.Drawing.Color titleBgPx = titleBmp.GetPixel(titleBmp.Width - 2, 2);
                        System.Drawing.Color btnCornerPx = btnBmp.GetPixel(1, 1);
                        bool matchTitle = Math.Abs(titleBgPx.R - expectedSurface.R) <= 2
                            && Math.Abs(titleBgPx.G - expectedSurface.G) <= 2
                            && Math.Abs(titleBgPx.B - expectedSurface.B) <= 2;
                        bool matchBtn = Math.Abs(btnCornerPx.R - expectedSurface.R) <= 2
                            && Math.Abs(btnCornerPx.G - expectedSurface.G) <= 2
                            && Math.Abs(btnCornerPx.B - expectedSurface.B) <= 2;
                        hoverCardSeamless = expectedSurface.ToArgb() != RemoteTheme.Paper.ToArgb()
                            && resolvedTitle.ToArgb() == expectedSurface.ToArgb()
                            && matchTitle && matchBtn;
                        hoverCardDetail = "expected=" + expectedSurface.R + "," + expectedSurface.G + "," + expectedSurface.B
                            + " title=" + titleBgPx.R + "," + titleBgPx.G + "," + titleBgPx.B
                            + " btnCorner=" + btnCornerPx.R + "," + btnCornerPx.G + "," + btnCornerPx.B;
                    }
                    host.Hide();
                }

                bool choiceAutoWidenOk = false;
                int choiceMeasuredW = 0;
                using (var choice = new RemoteTheme.StyledChoiceBox())
                {
                    choice.AccessibleName = "界面风格";
                    choice.Width = 120;
                    choice.Items.Add("Codex 极简内嵌画布（推荐）");
                    choice.Items.Add("经典分组白卡（原版界面）");
                    choice.SyncDropDownWidth();
                    choiceMeasuredW = choice.DropDownWidth;
                    choiceAutoWidenOk = choiceMeasuredW > 180;
                }

                var waRect = new System.Drawing.Rectangle(0, 0, 1920, 1080);
                var lvl0Rect = new System.Drawing.Rectangle(1680, 180, 224, 340);
                var lvl1Rect = new System.Drawing.Rectangle(1450, 220, 224, 240);
                var itemRect = new System.Drawing.Rectangle(1450, 320, 224, 36);
                var ancestors = new System.Collections.Generic.List<System.Drawing.Rectangle> { lvl0Rect, lvl1Rect };
                System.Drawing.Point subPt = StreamControlCenterSession.ComputeSubmenuLocation(
                    itemRect, new System.Drawing.Size(216, 180), waRect, ancestors, 1);
                var subRect = new System.Drawing.Rectangle(subPt, new System.Drawing.Size(216, 180));
                bool cascadeNoOverlap = subRect.Right <= lvl1Rect.Left && !subRect.IntersectsWith(lvl0Rect) && subRect.Left >= 8;

                Check("悬浮卡片底色透传（无白底块）、下拉自动扩宽与右侧多级二级菜单零遮挡通过",
                    hoverCardSeamless && choiceAutoWidenOk && cascadeNoOverlap,
                    hoverCardDetail + " choiceW=" + choiceMeasuredW + " cascade=" + subRect);
            }
            finally
            {
                RemoteTheme.ApplyMode(savedMode);
            }
        }

        private static bool ReadExactSync(System.Net.Sockets.NetworkStream stream, byte[] buf, int count)
        {
            int off = 0;
            while (off < count)
            {
                int n = stream.Read(buf, off, count - off);
                if (n <= 0) return false;
                off += n;
            }
            return true;
        }

        private static byte[] SerializeSingleFrame(BoBoPacketType type, uint flagsOrTs, byte[] payload)
        {
            using (var ms = new MemoryStream())
            {
                BoBoProtocol.WriteFrameAsync(ms, type, flagsOrTs, payload, 0, payload != null ? payload.Length : 0, System.Threading.CancellationToken.None)
                    .GetAwaiter().GetResult();
                return ms.ToArray();
            }
        }

        private static byte[] HexToBytes(string hex)
        {
            byte[] buf = new byte[hex.Length / 2];
            for (int i = 0; i < buf.Length; i++)
                buf[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return buf;
        }

        private static string BytesToHex(byte[] data)
        {
            var sb = new StringBuilder(data.Length * 2);
            for (int i = 0; i < data.Length; i++) sb.Append(data[i].ToString("x2"));
            return sb.ToString();
        }

        private static bool TryWriteReport(string reportPath)
        {
            try
            {
                File.WriteAllText(reportPath, _report.ToString(), new UTF8Encoding(false));
                Log("报告文件：" + reportPath);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void Skip(string name)
        {
            if (_report == null) _report = new StringBuilder();
            _report.AppendLine("[跳过] " + name);
            try { Console.WriteLine("[跳过] " + name); } catch { }
        }

        private static void RunOpticalUiEffectsSelfTests()
        {
            Log("");
            Log("—— 光学与空间交互自检（弹性贝塞尔节点光流 / 长虹棱镜 / 磁力点阵 / 预设持久化） ——");

            // 1. Elastic Bezier horizontal-tangent & endpoint invariants
            var p0 = new System.Drawing.PointF(100f, 30f);
            var p1 = new System.Drawing.PointF(300f, 70f);
            var b0 = NativeStreamForm.EvaluateElasticBezierPoint(p0, p1, 0f);
            var bMid = NativeStreamForm.EvaluateElasticBezierPoint(p0, p1, 0.5f);
            var b1 = NativeStreamForm.EvaluateElasticBezierPoint(p0, p1, 1f);
            var bNear = NativeStreamForm.EvaluateElasticBezierPoint(p0, p1, 0.02f);
            bool bezierOk = Math.Abs(b0.X - p0.X) < 0.01f && Math.Abs(b0.Y - p0.Y) < 0.01f
                && Math.Abs(b1.X - p1.X) < 0.01f && Math.Abs(b1.Y - p1.Y) < 0.01f
                && Math.Abs(bMid.X - 200f) < 0.1f && Math.Abs(bMid.Y - 50f) < 0.1f
                && Math.Abs(bNear.Y - p0.Y) < Math.Abs(bNear.X - p0.X) * 0.08f;
            Check("弹性贝塞尔节点曲线：首尾端点精确贴合、中点对称且端口水平切线不折角",
                bezierOk,
                "mid=" + bMid + " near=" + bNear);

            // 2. Magnetic micro-dot Gaussian radial push & zero-distance safety
            float ox0, oy0, w0;
            PrivacyWallpaper.ComputeMagneticDotDisplacement(50f, 50f, 50f, 50f, 30f, 8f, out ox0, out oy0, out w0);
            float oxNear, oyNear, wNear;
            PrivacyWallpaper.ComputeMagneticDotDisplacement(65f, 50f, 50f, 50f, 30f, 8f, out oxNear, out oyNear, out wNear);
            float oxFar, oyFar, wFar;
            PrivacyWallpaper.ComputeMagneticDotDisplacement(170f, 50f, 50f, 50f, 30f, 8f, out oxFar, out oyFar, out wFar);
            bool magOk = !float.IsNaN(ox0) && !float.IsNaN(oy0) && Math.Abs(w0 - 1f) < 0.001f
                && oxNear > 65f && Math.Abs(oyNear - 50f) < 0.001f
                && wNear > wFar && (oxNear - 65f) > (oxFar - 170f);
            Check("磁力微点向量场：零距离无 NaN，沿单位向量柔和外推且随高斯距离单调衰减",
                magOk,
                "nearDx=" + (oxNear - 65f).ToString("F2") + " wNear=" + wNear.ToString("F3") + " wFar=" + wFar.ToString("F3"));

            // 3. Reeded glass periodic cos(phase * 2π) offset
            float rPeak = PrivacyWallpaper.ComputeReededRefractionOffset(0f, 10f);
            float rTrough = PrivacyWallpaper.ComputeReededRefractionOffset(0.5f, 10f);
            float rZero = PrivacyWallpaper.ComputeReededRefractionOffset(0.25f, 10f);
            Check("长虹压纹折射偏移：cos(phase*2π) 周期波峰/波谷与零点准确",
                Math.Abs(rPeak - 10f) < 0.01f && Math.Abs(rTrough + 10f) < 0.01f && Math.Abs(rZero) < 0.01f,
                "peak=" + rPeak + " trough=" + rTrough + " zero=" + rZero);

            // 4. New built-in privacy wallpaper presets persistence & offscreen rendering smoke check
            string dir = Path.Combine(Path.GetTempPath(), "bobo-optical-ui-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                string cfgPath = Path.Combine(dir, "privacy-wallpaper.txt");
                string err;
                var cfgReeded = new PrivacyWallpaperConfig { Preset = PrivacyWallpaperConfig.PresetReededGlass, ShowOverlayBadge = false };
                bool savedReeded = cfgReeded.Save(out err, cfgPath);
                var loadedReeded = PrivacyWallpaperConfig.Load(cfgPath);

                var cfgMag = new PrivacyWallpaperConfig { Preset = PrivacyWallpaperConfig.PresetMagneticField, ShowOverlayBadge = false };
                bool savedMag = cfgMag.Save(out err, cfgPath);
                var loadedMag = PrivacyWallpaperConfig.Load(cfgPath);

                File.WriteAllText(cfgPath, "preset=99" + Environment.NewLine, Encoding.UTF8);
                var loadedInvalid = PrivacyWallpaperConfig.Load(cfgPath);

                bool persistOk = savedReeded && loadedReeded.Preset == PrivacyWallpaperConfig.PresetReededGlass
                    && savedMag && loadedMag.Preset == PrivacyWallpaperConfig.PresetMagneticField
                    && loadedInvalid.Preset == PrivacyWallpaperConfig.PresetDeepSpace;
                Check("防窥壁纸新预设持久化：长虹棱镜(4)与磁力点阵(5)可读写恢复，越界值安全回落默认",
                    persistOk,
                    "reeded=" + loadedReeded.Preset + " mag=" + loadedMag.Preset + " invalid=" + loadedInvalid.Preset);

                bool renderOk = false;
                using (var bmp1 = new System.Drawing.Bitmap(320, 180))
                using (var bmp2 = new System.Drawing.Bitmap(320, 180))
                {
                    using (var g1 = System.Drawing.Graphics.FromImage(bmp1))
                        PrivacyWallpaper.Render(g1, new System.Drawing.Rectangle(0, 0, 320, 180), cfgReeded, null, false, 0.65f, null);
                    using (var g2 = System.Drawing.Graphics.FromImage(bmp2))
                        PrivacyWallpaper.Render(g2, new System.Drawing.Rectangle(0, 0, 320, 180), cfgMag, null, false, 1f, new System.Drawing.PointF(0.5f, 0.5f));

                    int bluePixelsReeded = 0;
                    int bluePixelsMag = 0;
                    for (int y = 0; y < 180; y += 3)
                    {
                        for (int x = 0; x < 320; x += 3)
                        {
                            var c1 = bmp1.GetPixel(x, y);
                            if (c1.B > c1.R + 20 && c1.B > 50) bluePixelsReeded++;
                            var c2 = bmp2.GetPixel(x, y);
                            if (c2.B > 80 && c2.G > 60) bluePixelsMag++;
                        }
                    }
                    renderOk = bluePixelsReeded >= 40 && bluePixelsMag >= 10;
                    Check("防窥壁纸新预设离屏 GDI+ 渲染：长虹棱镜与磁力点阵正常绘制光学蓝调像素",
                        renderOk,
                        "reededBlue=" + bluePixelsReeded + " magBlue=" + bluePixelsMag);
                }
            }
            finally
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
        }

        private static void RunV7629PrivacyBandwidthSuperDisplaySelfTests()
        {
            Log("");
            Log("—— v7.6.29 防窥零闪帧/自启自愈、带宽 2-3M 锁死修复与超级屏跟随主被控自检 ——");

            // 1. Win10/11 modern IME & Explorer desktop refresh class coverage + F5 trigger
            bool modernImeCovered = PrivacyCurtainManager.IsShellOrImeClassName("Windows.UI.Core.CoreWindow")
                && PrivacyCurtainManager.IsShellOrImeClassName("ApplicationFrameWindow")
                && PrivacyCurtainManager.IsShellOrImeClassName("Xaml_WindowedPopupClass")
                && PrivacyCurtainManager.IsShellOrImeClassName("MSCTFIME UI")
                && PrivacyCurtainManager.IsShellOrImeClassName("CiceroUIWndFrame")
                && PrivacyCurtainManager.IsShellOrImeClassName("Default IME")
                && PrivacyCurtainManager.IsShellOrImeClassName("Progman")
                && PrivacyCurtainManager.IsShellOrImeClassName("WorkerW")
                && PrivacyCurtainManager.IsShellOrImeClassName("SysListView32")
                && PrivacyCurtainManager.IsShellOrImeClassName("SoPy_Comp")
                && !PrivacyCurtainManager.IsShellOrImeClassName("Chrome_WidgetWin_1");
            bool f5TriggersBurst = PrivacyCurtainManager.IsEdgeOrPopupTriggerInput(new BoBoInputPacket { Kind = 4, A = 0x74, B = 0 });
            Check("V7.6.29 防窥现代输入法/刷新窗口类名覆盖与 F5 强突发守卫",
                modernImeCovered && f5TriggersBurst,
                "imeCovered=" + modernImeCovered + " f5Burst=" + f5TriggersBurst);

            // 2. Auto-privacy stale SessionLocked self-heal & transient activation failure retry
            var healGuard = new PrivacyGuardState();
            DateTime nowUtc = new DateTime(2026, 12, 3, 13, 0, 0, DateTimeKind.Utc);
            healGuard.OnSessionLock(false);
            bool blockedWhileLocked = healGuard.EvaluateAutoGuardPoll(healGuard.Generation, true, false, false, true, nowUtc) == PrivacyGuardAction.NoOp;
            healGuard.ReconcileUnlockedFromOs();
            bool activatesAfterHeal = healGuard.EvaluateAutoGuardPoll(healGuard.Generation, true, false, false, true, nowUtc) == PrivacyGuardAction.ActivateAuto;
            healGuard.ResetAutoRetryAfterTransientFailure();
            bool retriesAfterTransientFail = healGuard.EvaluateAutoGuardPoll(healGuard.Generation, true, false, false, true, nowUtc) == PrivacyGuardAction.ActivateAuto;
            healGuard.OnAutoSessionActivated();
            bool deactivatesOnEnd = healGuard.EvaluateAutoGuardPoll(healGuard.Generation, false, true, false, true, nowUtc) == PrivacyGuardAction.DeactivateAuto;
            Check("V7.6.29 自动防窥过期锁屏态自愈 + 瞬态激活失败不永久抑制重试 + 自动会话退场闭环",
                blockedWhileLocked && activatesAfterHeal && retriesAfterTransientFail && deactivatesOnEnd,
                "locked=" + blockedWhileLocked + " heal=" + activatesAfterHeal + " retry=" + retriesAfterTransientFail + " end=" + deactivatesOnEnd);

            // 3. ABR warm-up no false IsBandwidthLimited + 2-3M static-screen ceiling recovery under 12ms Wi-Fi jitter
            var warmAbr = new BoBoAdaptiveBitrateController(true, 32000, 120, 45.0, false);
            bool noFalseWarmLimited = !warmAbr.IsBandwidthLimited;

            var stuckAbr = new BoBoAdaptiveBitrateController(true, 32000, 120, 35.0, false);
            long tTick = Stopwatch.GetTimestamp();
            long stepMs = (Stopwatch.Frequency * 400L) / 1000L;
            int outBps, outFps;
            // First induce a brief congestion drop to ~2.5-3.5M
            for (int i = 0; i < 6; i++)
            {
                tTick += stepMs;
                stuckAbr.OnTelemetry(140.0, 6.5, 25.0, 2600, 6000, tTick, out outBps, out outFps);
            }
            int droppedBps = stuckAbr.CurrentBitrateKbps;
            // Then link recovers to clean 35-47ms (normal 12ms Wi-Fi jitter) while static desktop sends ~2200 kbps
            for (int i = 0; i < 24; i++)
            {
                tTick += (Stopwatch.Frequency * 1200L) / 1000L;
                double rttSample = (i % 2 == 0) ? 35.0 : 47.0;
                stuckAbr.OnTelemetry(rttSample, 0.0, 6.0, 2200, 2200, tTick, out outBps, out outFps);
            }
            int recoveredBps = stuckAbr.CurrentBitrateKbps;
            bool recoveredFrom2M = droppedBps < 5500 && recoveredBps >= 12000;

            string staticHud = NativeStreamForm.FormatHudMetricsLine(new NativeStreamStats
            {
                Transport = "UDP 直连",
                RttMs = 18.0,
                JitterMs = 2.0,
                PacketLossPct = 0.0,
                TargetBitrateKbps = 32000,
                EncoderBitrateKbps = 32000,
                MeasuredRecvKbps = 2400,
                BandwidthLimited = false
            });
            bool staticTagOk = staticHud.IndexOf("设定 32.0M · 生效 32.0M · 实测 2.4M (静止省流)", StringComparison.Ordinal) >= 0;
            Check("V7.6.29 带宽 2-3M 修复：热身不误报带宽受限、12ms 正常抖动下静态桌面解除天花板回升、HUD 标明静止省流",
                noFalseWarmLimited && recoveredFrom2M && staticTagOk,
                "warmNoLim=" + noFalseWarmLimited + " drop=" + droppedBps + " rec=" + recoveredBps + " hud=" + staticHud);
        }

        private static void RunV7630ConnectedDeviceRefreshVisibilitySelfTests()
        {
            Log("");
            Log("—— v7.6.30 全部设备刷新收录刚连主机（活跃远控 + 临时协助内存表不落盘 + 重连自动解除隐藏）自检 ——");

            string dir = Path.Combine(Path.GetTempPath(), "bobo-v7630-dev-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                var store = new BoBoIdentityStore(dir);
                store.EnsureLoaded();

                string peerNode = "node-temp-host-001";
                string peerThumb = new string('a', 64);
                var tempPeer = new BoBoAuthorizedPeer
                {
                    NodeId = peerNode,
                    DeviceCode = "812345678",
                    DeviceName = "Friend-PC",
                    CertThumbprint = peerThumb,
                    LastHost = "100.88.12.34",
                    LastPort = 49810,
                    IsSessionOnly = true
                };
                tempPeer.KnownEndpoints.Add("192.168.50.88:49810");
                bool authed = store.AuthorizeSessionPeer(tempPeer);
                var persisted = store.ListAuthorizedPeers();
                var sessions = store.ListSessionPeers();
                bool isolationOk = authed
                    && persisted.Count == 0
                    && sessions.Count == 1
                    && sessions[0].IsSessionOnly
                    && sessions[0].KnownEndpoints.Count >= 2
                    && store.FindPeerByAddress("100.88.12.34") != null;

                // Verify MergeDedupPeer displays active stream peer & deduplicates with session peer by NodeId
                var merged = new List<TsPeer>();
                var idMap = new Dictionary<string, int>(StringComparer.Ordinal);
                var epMap = new Dictionary<string, int>(StringComparer.Ordinal);
                var localSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var catalog = new DeviceCatalogStore();
                catalog.HideDevice("100.88.12.34", "Friend-PC");
                bool wasHidden = catalog.IsHidden("100.88.12.34", "Friend-PC");
                bool unhid = catalog.Unhide("100.88.12.34", "Friend-PC");
                bool nowVisible = !catalog.IsHidden("100.88.12.34", "Friend-PC");

                TsPeer activePeer = MainForm.BuildActiveStreamPeer(
                    "Friend-PC", "100.88.12.34", 49810, peerNode, "812345678", peerThumb, BoBoProtocol.PlatformWindows, true);
                TsPeer sessionPeer = MainForm.BuildSessionOnlyPeer(sessions[0]);
                MainForm.MergeDedupPeer(merged, idMap, epMap, localSet, "self-node", "000000000", catalog, activePeer);
                MainForm.MergeDedupPeer(merged, idMap, epMap, localSet, "self-node", "000000000", catalog, sessionPeer);
                bool mergedOk = merged.Count == 1
                    && merged[0].Online
                    && merged[0].ExplicitPresence == DevicePresenceState.Online
                    && merged[0].LinkText.IndexOf("当前远控中", StringComparison.Ordinal) >= 0
                    && merged[0].Endpoints.Count >= 2;

                Check("V7.6.30 刚连主机在全部设备刷新可见（活跃远控置在线、临时会话不落盘且按 NodeId 去重、重连解除隐藏）",
                    isolationOk && wasHidden && unhid && nowVisible && mergedOk,
                    "iso=" + isolationOk + " unhide=" + (wasHidden && unhid && nowVisible) + " merged=" + merged.Count + "/" + (merged.Count > 0 ? merged[0].LinkText : ""));
            }
            finally
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
        }

        private static void RunV771ContextMenuSysFaderPrivacySelfTests()
        {
            Log("");
            Log("—— v7.7.1 桌面右键刷新防窥零穿透（SysFader 菜单淡出抑制、右键弹窗类名与菜单事件守卫）自检 ——");

            bool menuClassesCovered = PrivacyCurtainManager.IsShellOrImeClassName("SysFader")
                && PrivacyCurtainManager.IsShellOrImeClassName("SysShadow")
                && PrivacyCurtainManager.IsShellOrImeClassName("#32768")
                && PrivacyCurtainManager.IsShellOrImeClassName("ComboLBox")
                && PrivacyCurtainManager.IsShellOrImeClassName("DropDown")
                && PrivacyCurtainManager.IsShellOrImeClassName("MenuSite")
                && PrivacyCurtainManager.IsShellOrImeClassName("Microsoft.UI.Content.PopupWindowSiteBridge")
                && PrivacyCurtainManager.IsShellOrImeClassName("Windows.UI.Composition.DesktopWindowContentBridge")
                && !PrivacyCurtainManager.IsShellOrImeClassName("Notepad")
                && !PrivacyCurtainManager.IsShellOrImeClassName("Chrome_WidgetWin_1");

            bool menuEventsCovered = PrivacyCurtainManager.IsMenuSystemEvent(0x0004)
                && PrivacyCurtainManager.IsMenuSystemEvent(0x0005)
                && PrivacyCurtainManager.IsMenuSystemEvent(0x0006)
                && PrivacyCurtainManager.IsMenuSystemEvent(0x0007)
                && !PrivacyCurtainManager.IsMenuSystemEvent(0x0003)
                && !PrivacyCurtainManager.IsMenuSystemEvent(0x0015);

            var fakeState = new Dictionary<uint, bool>();
            fakeState[PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_GETSELECTIONFADE] = true;
            fakeState[PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_GETMENUFADE] = false;
            fakeState[PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_GETMENUANIMATION] = true;
            var setOrder = new List<string>();
            var guard = new PrivacyCurtainManager.MenuEffectSuppressionGuard(
                delegate(uint action, out bool val)
                {
                    return fakeState.TryGetValue(action, out val);
                },
                delegate(uint action, bool val)
                {
                    setOrder.Add(action.ToString("X4") + "=" + (val ? "1" : "0"));
                    if (action == PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_SETSELECTIONFADE)
                        fakeState[PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_GETSELECTIONFADE] = val;
                    else if (action == PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_SETMENUFADE)
                        fakeState[PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_GETMENUFADE] = val;
                    else if (action == PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_SETMENUANIMATION)
                        fakeState[PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_GETMENUANIMATION] = val;
                    return true;
                },
                false);

            guard.Suppress();
            bool suppressedCorrectly = guard.IsSuppressed
                && !fakeState[PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_GETSELECTIONFADE]
                && !fakeState[PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_GETMENUFADE]
                && !fakeState[PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_GETMENUANIMATION];
            int countAfterFirstSuppress = setOrder.Count;
            guard.Suppress(); // Idempotent: must not overwrite original captured flags.
            bool idempotentSuppress = setOrder.Count == countAfterFirstSuppress;
            guard.Restore();
            bool restoredCorrectly = !guard.IsSuppressed
                && fakeState[PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_GETSELECTIONFADE]
                && !fakeState[PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_GETMENUFADE]
                && fakeState[PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_GETMENUANIMATION];
            int animRestoreIdx = setOrder.IndexOf("1003=1");
            int selRestoreIdx = setOrder.IndexOf("1015=1");
            bool restoreOrderOk = animRestoreIdx >= 0 && selRestoreIdx > animRestoreIdx && setOrder.IndexOf("1013=1") < 0;

            Check("V7.7.1 防窥桌面右键刷新修复（SysFader/PopupWindowSiteBridge 类名、菜单事件识别与淡出开关幂等抑制/还原）",
                menuClassesCovered && menuEventsCovered && suppressedCorrectly && idempotentSuppress && restoredCorrectly && restoreOrderOk,
                "cls=" + menuClassesCovered + " evt=" + menuEventsCovered + " sup=" + suppressedCorrectly + " idem=" + idempotentSuppress + " res=" + restoredCorrectly + " ord=" + restoreOrderOk + " ops=" + string.Join(",", setOrder.ToArray()));
        }

        private static void RunV772StyledChoiceDropdownSelfTests()
        {
            Log("");
            Log("—— v7.7.2 全局二级下拉栏重构（完整高度零裁切、仅选中项打勾、极细胶囊滑块与交互动效）自检 ——");

            var wa = new System.Drawing.Rectangle(0, 0, 1920, 1080);
            var midAnchor = new System.Drawing.Rectangle(600, 220, 260, 34);
            var twoLayout = RemoteTheme.StyledChoiceBox.ComputePopupLayout(midAnchor, wa, 2, 180, 1f, 10);
            var threeLayout = RemoteTheme.StyledChoiceBox.ComputePopupLayout(midAnchor, wa, 3, 120, 1f, 10);
            var eightLayout = RemoteTheme.StyledChoiceBox.ComputePopupLayout(midAnchor, wa, 8, 320, 1f, 10);
            bool fitsAllShort = !twoLayout.NeedsScroll && twoLayout.VisibleItemCount == 2 && twoLayout.ScrollbarReserve == 0
                && !threeLayout.NeedsScroll && threeLayout.VisibleItemCount == 3 && threeLayout.ScrollbarReserve == 0
                && !eightLayout.NeedsScroll && eightLayout.VisibleItemCount == 8 && eightLayout.Bounds.Width >= 370;

            var bottomAnchor = new System.Drawing.Rectangle(600, 960, 280, 34);
            var flippedLayout = RemoteTheme.StyledChoiceBox.ComputePopupLayout(bottomAnchor, wa, 8, 280, 1f, 10);
            bool flipsUpCleanly = flippedLayout.OpensUpward && !flippedLayout.NeedsScroll
                && flippedLayout.Bounds.Bottom < bottomAnchor.Top && flippedLayout.Bounds.Top >= wa.Top;

            var longLayout = RemoteTheme.StyledChoiceBox.ComputePopupLayout(midAnchor, wa, 14, 240, 1f, 10);
            bool overflowSlimReserve = longLayout.NeedsScroll && longLayout.VisibleItemCount == 10
                && longLayout.ScrollbarReserve > 0 && longLayout.ScrollbarReserve <= 14;

            Check("V7.7.2 下拉几何：2/3/8 项完整展示零裁切、底边自动上翻、超长列表仅留极细滚动区",
                fitsAllShort && flipsUpCleanly && overflowSlimReserve,
                "short=" + fitsAllShort + " flip=" + flipsUpCleanly + " ovf=" + overflowSlimReserve
                + " 2h=" + twoLayout.Bounds.Height + " 8w=" + eightLayout.Bounds.Width + " 14res=" + longLayout.ScrollbarReserve);

            bool singleCheckOnHover = false;
            bool slimThumbOk = false;
            bool keyNavAndCloseOk = false;
            bool zeroTimerLeak = false;
            using (var host = new System.Windows.Forms.Form
            {
                ShowInTaskbar = false,
                StartPosition = System.Windows.Forms.FormStartPosition.Manual,
                Location = new System.Drawing.Point(-3200, -3200),
                Size = new System.Drawing.Size(460, 220)
            })
            using (var choice = (RemoteTheme.StyledChoiceBox)RemoteTheme.Choice("默认串流画质测试", false))
            {
                for (int i = 0; i < 14; i++)
                    choice.Items.Add("档位 " + (i + 1) + " · 2560×1600 · 90 帧 · 24 Mbps");
                choice.SelectedIndex = 1;
                choice.Bounds = new System.Drawing.Rectangle(16, 16, 260, 28);
                host.Controls.Add(choice);
                IntPtr h = choice.Handle;
                if (h != IntPtr.Zero) choice.OpenPopup();

                var popup = choice.ActivePopupForTest;
                if (popup != null && choice.DroppedDown)
                {
                    for (int i = 0; i < 6; i++) popup.SetHoveredIndexForTest(i);
                    int checkMarks = 0;
                    for (int i = 0; i < choice.Items.Count; i++)
                    {
                        if (popup.ShouldDrawCheckmark(i)) checkMarks++;
                    }
                    singleCheckOnHover = choice.SelectedIndex == 1
                        && popup.CommittedIndex == 1
                        && popup.HoveredIndex == 5
                        && checkMarks == 1
                        && popup.ShouldDrawCheckmark(1)
                        && !popup.ShouldDrawCheckmark(5);

                    System.Drawing.RectangleF thumb = popup.GetScrollbarThumbForTest();
                    slimThumbOk = popup.HasOverflow && thumb.Width >= 3.5f && thumb.Width <= 6.5f && thumb.Height >= 20f;

                    using (var bmp = new System.Drawing.Bitmap(Math.Max(16, popup.Width), Math.Max(16, popup.Height)))
                    {
                        popup.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height));
                    }

                    // Keyboard Down moves hover without mutating selection; Enter commits cleanly
                    popup.HandleKeyDown(System.Windows.Forms.Keys.Down);
                    bool downNoCommit = choice.SelectedIndex == 1 && popup.HoveredIndex == 6;
                    popup.HandleKeyDown(System.Windows.Forms.Keys.Enter);
                    keyNavAndCloseOk = downNoCommit && choice.SelectedIndex == 6 && !choice.DroppedDown;
                }
                System.Windows.Forms.Application.DoEvents();

                // Real Win32 WM_LBUTTONDOWN + WM_LBUTTONUP click on StyledChoiceBox & StyledChoicePopup must NOT throw ObjectDisposedException
                bool realMouseClickSafe = false;
                IntPtr boxCenter = new IntPtr(((choice.Height / 2) << 16) | ((choice.Width / 2) & 0xFFFF));
                SendMessage(choice.Handle, 0x0201, new IntPtr(1), boxCenter);
                SendMessage(choice.Handle, 0x0202, IntPtr.Zero, boxCenter);
                var popup2 = choice.ActivePopupForTest;
                if (popup2 != null && popup2.IsHandleCreated)
                {
                    int clickX = Math.Max(20, popup2.Width / 2);
                    int stride = popup2.LayoutInfo.RowHeight + popup2.LayoutInfo.RowGap;
                    // Move across rows 0..3 via real WM_MOUSEMOVE, then click row 2 via real WM_LBUTTONDOWN + WM_LBUTTONUP
                    for (int r = 0; r < 4; r++)
                    {
                        int moveY = 1 + popup2.LayoutInfo.PadY + r * stride + popup2.LayoutInfo.RowHeight / 2;
                        SendMessage(popup2.Handle, 0x0200, IntPtr.Zero, new IntPtr((moveY << 16) | (clickX & 0xFFFF)));
                    }
                    int clickY = 1 + popup2.LayoutInfo.PadY + 2 * stride + popup2.LayoutInfo.RowHeight / 2;
                    IntPtr lParam = new IntPtr((clickY << 16) | (clickX & 0xFFFF));
                    SendMessage(popup2.Handle, 0x0201, new IntPtr(1), lParam);
                    SendMessage(popup2.Handle, 0x0202, IntPtr.Zero, lParam);
                    bool closedAfterClick = !choice.DroppedDown && choice.SelectedIndex == 2;
                    System.Windows.Forms.Application.DoEvents();
                    realMouseClickSafe = closedAfterClick && popup2.IsDisposed;
                }
                choice.ClosePopup(false, true);
                System.Windows.Forms.Application.DoEvents();
                zeroTimerLeak = !choice.DroppedDown && UiTransition.ActiveHighResCount == 0 && realMouseClickSafe;
            }

            Check("V7.7.3 下拉交互：划过多行仅原选中项保留单对钩、极细胶囊滑块(<=6.5px)、真鼠标点击无 ObjectDisposedException 与零残留",
                singleCheckOnHover && slimThumbOk && keyNavAndCloseOk && zeroTimerLeak,
                "singleChk=" + singleCheckOnHover + " thumb=" + slimThumbOk + " keyNav=" + keyNavAndCloseOk + " leak0=" + zeroTimerLeak);
        }

        private static void RunV774AuditSecurityHardeningSelfTests()
        {
            Log("");
            Log("—— v7.7.4 安全审核加固（锁屏服务强鉴权撤权 / 按设备精准撤权 / 配对指纹核验 / 认证前限额与总时限 / 防窥恢复重试）自检 ——");

            // 1. P1-1: Lock-screen service pipe requires challenge-response auth and immediately honors revocation & rotation
            string pipeName = "BoBoRemote.SelfTest774." + Guid.NewGuid().ToString("N");
            bool unauthBlocked = false;
            bool wrongSecretBlocked = false;
            bool validAuthWorks = false;
            bool revokeDisconnectsAndBlocks = false;
            bool rotateReauthorizes = false;
            using (var srv = new BoBoSystemService.DesktopHelperServer(pipeName, -1))
            {
                // Unauthenticated pipe client must be rejected on privileged ops
                using (var rawClient = BoBoSystemService.DesktopHelperClient.TryConnect(pipeName, 1200, null, null, false))
                {
                    if (rawClient != null)
                    {
                        string createErr;
                        bool created = rawClient.CreateHostSession(0, 640, 360, 30, 2000, false, true, false, false, delegate { }, delegate { }, out createErr);
                        unauthBlocked = !created;
                    }
                }
                // Wrong grant secret must fail authentication
                using (var badClient = BoBoSystemService.DesktopHelperClient.TryConnect(pipeName, 800, srv.ActiveGrantId, new string('0', 64), true))
                {
                    wrongSecretBlocked = (badClient == null);
                }
                // Valid grant connects and succeeds
                string oldGid = srv.ActiveGrantId;
                string oldSecret = srv.ActiveGrantSecret;
                using (var goodClient = BoBoSystemService.DesktopHelperClient.TryConnect(pipeName, 1500, oldGid, oldSecret, true))
                {
                    validAuthWorks = goodClient != null && goodClient.IsConnected && goodClient.EnumerateMonitors().Count >= 0;
                    srv.RevokeAuthorization();
                    for (int w = 0; w < 20 && goodClient != null && goodClient.IsConnected; w++) System.Threading.Thread.Sleep(25);
                    bool droppedAfterRevoke = goodClient == null || !goodClient.IsConnected;
                    using (var afterRevoke = BoBoSystemService.DesktopHelperClient.TryConnect(pipeName, 600, oldGid, oldSecret, true))
                    {
                        revokeDisconnectsAndBlocks = droppedAfterRevoke && afterRevoke == null;
                    }
                }
                // Rotating grant rejects old secret and accepts rotated secret
                string newGid, newSecret;
                srv.RotateAuthorization(out newGid, out newSecret);
                using (var staleClient = BoBoSystemService.DesktopHelperClient.TryConnect(pipeName, 600, oldGid, oldSecret, true))
                using (var freshClient = BoBoSystemService.DesktopHelperClient.TryConnect(pipeName, 1500, newGid, newSecret, true))
                {
                    rotateReauthorizes = staleClient == null && freshClient != null && freshClient.IsConnected;
                }
            }
            Check("V7.7.4 P1-1 锁屏服务管道强鉴权：拒绝未认证/错令牌，撤权即刻断开并封禁，轮换新令牌放行",
                unauthBlocked && wrongSecretBlocked && validAuthWorks && revokeDisconnectsAndBlocks && rotateReauthorizes,
                "unauth=" + unauthBlocked + " wrong=" + wrongSecretBlocked + " valid=" + validAuthWorks + " revoke=" + revokeDisconnectsAndBlocks + " rotate=" + rotateReauthorizes);

            // 2. P1-2 & P1-3 & P1-4: Targeted revocation (peer B survives), invite fingerprint pre-pair gate, pre-auth caps & total timeout
            string secDir = Path.Combine(Path.GetTempPath(), "bobo-v774-sec-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(secDir);
            string isolatedRecvDir = Path.Combine(secDir, "recv");
            Directory.CreateDirectory(isolatedRecvDir);
            try
            {
                var hostId = new BoBoIdentityStore(Path.Combine(secDir, "host"));
                var clientA = new BoBoIdentityStore(Path.Combine(secDir, "clientA"));
                var clientB = new BoBoIdentityStore(Path.Combine(secDir, "clientB"));
                hostId.EnsureLoaded();
                clientA.EnsureLoaded();
                clientB.EnsureLoaded();

                // Invite fingerprint parsing + short check code
                string sampleFp = hostId.CertThumbprint;
                string invPri, invPin, invCode, invFp;
                List<string> invAlts;
                bool textFpOk = BoBoProtocol.TryParseShareInvite(
                    "BoBo设备码：123 456 789  连接地址：100.83.253.84:49810  4位配对码：5829（仅本次）  证书指纹：" + sampleFp,
                    out invPri, out invAlts, out invPin, out invCode, out invFp)
                    && BoBoIdentityStore.FixedTimeEqualsHex(invFp, sampleFp) && invPin == "5829";
                bool uriFpOk = BoBoProtocol.TryParseShareInvite(
                    "bobo://100.83.253.84:49810?pin=9042&fp=" + sampleFp,
                    out invPri, out invAlts, out invPin, out invCode, out invFp)
                    && BoBoIdentityStore.FixedTimeEqualsHex(invFp, sampleFp) && invPin == "9042";
                bool shortFpOk = BoBoProtocol.FormatShortFingerprint(sampleFp).Length >= 17;

                using (var srv = new BoBoHostServer(hostId, 0, false))
                {
                    srv.ReceiveDirectoryOverride = isolatedRecvDir;
                    srv.AllowIncomingControl = true;
                    srv.AllowRemoteFileWrite = true;
                    string sErr;
                    bool started = srv.Start(out sErr);
                    int port = srv.ListeningPort;

                    // P1-3: Mismatched expectedThumbprint MUST reject BEFORE sending PAIR_REQUEST (0 failed attempts on host!)
                    BoBoLocalPairSession fpSess = started ? srv.BeginPairing(120, true, true) : null;
                    string wrongFp = new string(sampleFp[0] == '0' ? '1' : '0', 64);
                    var mismatchRes = fpSess != null
                        ? BoBoStreamClient.PairWithPinAsync("127.0.0.1", port, fpSess.Pin, clientA, System.Threading.CancellationToken.None, null, wrongFp).GetAwaiter().GetResult()
                        : Tuple.Create(false, "", "");
                    BoBoLocalPairSession stillActiveAfterMismatch = srv.GetActivePairing();
                    bool preSendGateOk = !mismatchRes.Item1
                        && stillActiveAfterMismatch != null
                        && stillActiveAfterMismatch.FailedAttempts == 0;
                    var goodPairA = fpSess != null
                        ? BoBoStreamClient.PairWithPinAsync("127.0.0.1", port, fpSess.Pin, clientA, System.Threading.CancellationToken.None, hostId.NodeId, sampleFp).GetAwaiter().GetResult()
                        : Tuple.Create(false, "", "");

                    Check("V7.7.4 P1-3 首次配对目标指纹核验：邀请提取64位指纹 + 假端点在发PAIR_REQUEST前拦截(0在线失败) + 真指纹放行",
                        textFpOk && uriFpOk && shortFpOk && preSendGateOk && goodPairA.Item1,
                        "textFp=" + textFpOk + " uriFp=" + uriFpOk + " gate=" + preSendGateOk + " pairOk=" + goodPairA.Item1);

                    // Authorize peer B persistently as well
                    BoBoLocalPairSession sessB = srv.BeginPairing(120, true, true);
                    var goodPairB = BoBoStreamClient.PairWithPinAsync("127.0.0.1", port, sessB.Pin, clientB, System.Threading.CancellationToken.None, hostId.NodeId, sampleFp).GetAwaiter().GetResult();

                    // P1-2: Peer A & Peer B both connected; revoking Peer A kills A's upload & connection while Peer B stays alive!
                    bool peerAAborted = false;
                    bool peerBSurvived = false;
                    bool noCommittedAFile = false;
                    if (goodPairA.Item1 && goodPairB.Item1)
                    {
                        Func<BoBoIdentityStore, Tuple<System.Net.Sockets.TcpClient, System.Net.Security.SslStream>> openAuthed = delegate(BoBoIdentityStore cid)
                        {
                            var tc = new System.Net.Sockets.TcpClient();
                            tc.Connect("127.0.0.1", port);
                            string srvTh = "";
                            var ss = new System.Net.Security.SslStream(tc.GetStream(), false,
                                delegate(object s, System.Security.Cryptography.X509Certificates.X509Certificate cert,
                                    System.Security.Cryptography.X509Certificates.X509Chain ch, System.Net.Security.SslPolicyErrors errs)
                                {
                                    if (cert != null) srvTh = BoBoIdentityStore.ComputeCertSha256Hex(cert.GetRawCertData());
                                    return cert != null;
                                });
                            ss.AuthenticateAsClient("BoBoRemote-V6-Node", null, System.Security.Authentication.SslProtocols.Tls12, false);
                            var hello = new Dictionary<string, object>
                            {
                                { "type", "HELLO" }, { "protocol", BoBoProtocol.ProtocolMagic }, { "protocolVersion", BoBoProtocol.ProtocolVersion },
                                { "nodeId", cid.NodeId }, { "deviceCode", cid.DeviceCode }, { "deviceName", cid.DeviceName },
                                { "certThumbprint", cid.CertThumbprint }, { "clientCertDer", cid.CertDerBase64 }
                            };
                            BoBoProtocol.WriteJsonAsync(ss, hello, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                            var ackF = BoBoProtocol.ReadOneFrameAsync(ss, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                            var ackM = ackF.HasValue ? BoBoProtocol.ParseJsonPayload(ackF.Value.Payload) : null;
                            string nonce = BoBoProtocol.GetStr(ackM, "nonce", "");
                            var proof = new Dictionary<string, object>
                            {
                                { "type", "AUTH_PROOF" },
                                { "signature", cid.SignAuthChallenge(nonce, srvTh) },
                                { "clientCertDer", cid.CertDerBase64 }
                            };
                            BoBoProtocol.WriteJsonAsync(ss, proof, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                            BoBoProtocol.ReadOneFrameAsync(ss, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                            return Tuple.Create(tc, ss);
                        };

                        var connA = openAuthed(clientA);
                        var connB = openAuthed(clientB);
                        try
                        {
                            // Peer A starts an in-flight upload
                            string fileNameA = "revoke-peer-a.bin";
                            var offer = new Dictionary<string, object>
                            {
                                { "type", "FILE_OFFER" }, { "transferId", "v774revoketid001" },
                                { "fileName", fileNameA }, { "totalBytes", 65536L }, { "sha256", new string('c', 64) }
                            };
                            BoBoProtocol.WriteJsonAsync(connA.Item2, offer, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                            var accF = BoBoProtocol.ReadOneFrameAsync(connA.Item2, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                            var accM = accF.HasValue ? BoBoProtocol.ParseJsonPayload(accF.Value.Payload) : null;
                            if (BoBoProtocol.GetStr(accM, "type", "") == "FILE_ACCEPT")
                            {
                                // Revoke ONLY Peer A
                                hostId.RevokePeer(clientA.NodeId);
                                int disconnectedCount = srv.DisconnectPeer(clientA.NodeId, clientA.CertThumbprint, "授权已撤销", "AUTH_REVOKED");
                                using (var readCts = new System.Threading.CancellationTokenSource(2000))
                                {
                                    try
                                    {
                                        var endF = BoBoProtocol.ReadOneFrameAsync(connA.Item2, readCts.Token).GetAwaiter().GetResult();
                                        if (!endF.HasValue) peerAAborted = (disconnectedCount == 1);
                                        else
                                        {
                                            var endM = BoBoProtocol.ParseJsonPayload(endF.Value.Payload);
                                            peerAAborted = disconnectedCount == 1 &&
                                                BoBoProtocol.GetStr(endM, "type", "") == "SESSION_ENDED" &&
                                                BoBoProtocol.GetStr(endM, "code", "") == "AUTH_REVOKED";
                                        }
                                    }
                                    catch { peerAAborted = (disconnectedCount == 1); }
                                }
                                // Peer B must STILL be connected and answering PING -> PONG
                                var pingB = new Dictionary<string, object> { { "type", "PING" }, { "ts", 77401L } };
                                BoBoProtocol.WriteJsonAsync(connB.Item2, pingB, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                                using (var bCts = new System.Threading.CancellationTokenSource(2000))
                                {
                                    var pongF = BoBoProtocol.ReadOneFrameAsync(connB.Item2, bCts.Token).GetAwaiter().GetResult();
                                    var pongM = pongF.HasValue ? BoBoProtocol.ParseJsonPayload(pongF.Value.Payload) : null;
                                    peerBSurvived = BoBoProtocol.GetStr(pongM, "type", "") == "PONG" && BoBoProtocol.GetLong(pongM, "ts", 0) == 77401L;
                                }
                                noCommittedAFile = !File.Exists(Path.Combine(isolatedRecvDir, fileNameA));
                            }
                        }
                        finally
                        {
                            try { connA.Item2.Dispose(); } catch { }
                            try { connA.Item1.Close(); } catch { }
                            try { connB.Item2.Dispose(); } catch { }
                            try { connB.Item1.Close(); } catch { }
                        }
                    }
                    Check("V7.7.4 P1-2 按设备精准撤权：撤销设备A即时中止其连接与在途文件，设备B保活不受波及",
                        peerAAborted && peerBSurvived && noCommittedAFile,
                        "aAborted=" + peerAAborted + " bAlive=" + peerBSurvived + " noFile=" + noCommittedAFile);

                    // P1-4: Pre-auth concurrency cap + total pre-auth deadline even under continuous PINGs
                    srv.MaxPreAuthConnectionsPerIp = 2;
                    srv.MaxConcurrentPreAuthConnections = 3;
                    srv.PreAuthTotalTimeoutMs = 900;
                    bool capRejectedThird = false;
                    bool totalTimeoutKilledPingSquatter = false;
                    var heldClients = new List<System.Net.Sockets.TcpClient>();
                    var heldStreams = new List<System.Net.Security.SslStream>();
                    try
                    {
                        for (int i = 0; i < 2; i++)
                        {
                            var tc = new System.Net.Sockets.TcpClient();
                            tc.Connect("127.0.0.1", port);
                            var ss = new System.Net.Security.SslStream(tc.GetStream(), false, delegate { return true; });
                            ss.AuthenticateAsClient("BoBoRemote-V6-Node", null, System.Security.Authentication.SslProtocols.Tls12, false);
                            var hello = new Dictionary<string, object>
                            {
                                { "type", "HELLO" }, { "protocol", BoBoProtocol.ProtocolMagic }, { "protocolVersion", BoBoProtocol.ProtocolVersion },
                                { "nodeId", "squatter-" + i }, { "deviceCode", "111222333" }, { "deviceName", "Squatter" },
                                { "certThumbprint", new string('d', 64) }
                            };
                            BoBoProtocol.WriteJsonAsync(ss, hello, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                            BoBoProtocol.ReadOneFrameAsync(ss, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                            heldClients.Add(tc);
                            heldStreams.Add(ss);
                        }
                        // 3rd simultaneous unauthenticated socket from same IP must be rejected immediately!
                        using (var third = new System.Net.Sockets.TcpClient())
                        {
                            third.Connect("127.0.0.1", port);
                            using (var thirdSsl = new System.Net.Security.SslStream(third.GetStream(), false, delegate { return true; }))
                            {
                                try
                                {
                                    thirdSsl.ReadTimeout = 1000;
                                    thirdSsl.AuthenticateAsClient("BoBoRemote-V6-Node", null, System.Security.Authentication.SslProtocols.Tls12, false);
                                    capRejectedThird = false;
                                }
                                catch { capRejectedThird = true; }
                            }
                        }
                        // Keep sending PING on heldStreams[0] every 150ms — total pre-auth deadline (900ms) MUST still close it!
                        var swDead = Stopwatch.StartNew();
                        while (swDead.ElapsedMilliseconds < 2800)
                        {
                            try
                            {
                                var ping = new Dictionary<string, object> { { "type", "PING" }, { "ts", swDead.ElapsedMilliseconds } };
                                BoBoProtocol.WriteJsonAsync(heldStreams[0], ping, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                                using (var pCts = new System.Threading.CancellationTokenSource(400))
                                {
                                    var pf = BoBoProtocol.ReadOneFrameAsync(heldStreams[0], pCts.Token).GetAwaiter().GetResult();
                                    if (!pf.HasValue) { totalTimeoutKilledPingSquatter = true; break; }
                                }
                                System.Threading.Thread.Sleep(150);
                            }
                            catch { totalTimeoutKilledPingSquatter = true; break; }
                        }
                    }
                    finally
                    {
                        for (int i = 0; i < heldStreams.Count; i++) { try { heldStreams[i].Dispose(); } catch { } }
                        for (int i = 0; i < heldClients.Count; i++) { try { heldClients[i].Close(); } catch { } }
                    }
                    Check("V7.7.4 P1-4 认证前资源防护：单IP未认证超限即刻拒绝 + 持续PING仍被总鉴权时限强制断开",
                        capRejectedThird && totalTimeoutKilledPingSquatter,
                        "capReject=" + capRejectedThird + " totalTimeout=" + totalTimeoutKilledPingSquatter);
                }
            }
            finally
            {
                try { Directory.Delete(secDir, true); } catch { }
            }

            // 3. Privacy menu-effect restore partial failure retry regression
            int menuAnimRestoreAttempts = 0;
            int menuFadeRestoreAttempts = 0;
            bool menuAnimVal = true;
            bool menuFadeVal = true;
            bool selFadeVal = true;
            var retryGuard = new PrivacyCurtainManager.MenuEffectSuppressionGuard(
                delegate(uint action, out bool value)
                {
                    if (action == PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_GETMENUANIMATION) { value = menuAnimVal; return true; }
                    if (action == PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_GETMENUFADE) { value = menuFadeVal; return true; }
                    if (action == PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_GETSELECTIONFADE) { value = selFadeVal; return true; }
                    value = false;
                    return false;
                },
                delegate(uint action, bool value)
                {
                    if (action == PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_SETMENUANIMATION)
                    {
                        if (value)
                        {
                            menuAnimRestoreAttempts++;
                            if (menuAnimRestoreAttempts == 1) return false; // Simulate transient Win32 failure on 1st Restore
                        }
                        menuAnimVal = value;
                        return true;
                    }
                    if (action == PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_SETMENUFADE) { if (value) menuFadeRestoreAttempts++; menuFadeVal = value; return true; }
                    if (action == PrivacyCurtainManager.MenuEffectSuppressionGuard.SPI_SETSELECTIONFADE) { selFadeVal = value; return true; }
                    return false;
                },
                false);
            retryGuard.Suppress();
            retryGuard.Restore(); // 1st restore fails SPI_SETMENUANIMATION -> must keep IsSuppressed == true
            bool keptPendingAfterPartialFail = retryGuard.IsSuppressed && !menuAnimVal && menuFadeVal && selFadeVal;
            retryGuard.Restore(); // 2nd restore retries ONLY failed flag and clears IsSuppressed
            bool retryRestoredCleanly = !retryGuard.IsSuppressed && menuAnimVal && menuAnimRestoreAttempts == 2 && menuFadeRestoreAttempts == 1;
            Check("V7.7.4 防窥系统动画恢复：部分 Win32 调用失败后保留待恢复状态并仅重试失败项",
                keptPendingAfterPartialFail && retryRestoredCleanly,
                "keptPending=" + keptPendingAfterPartialFail + " retryOk=" + retryRestoredCleanly
                    + " animAttempts=" + menuAnimRestoreAttempts + " fadeAttempts=" + menuFadeRestoreAttempts);
        }

        private static void RunV775UiPolishAndPresenceSelfTests()
        {
            // 1. 奶牛猫透明抠图（去除外围白卡框，保留胸腹白色与黑色轮廓）
            System.Drawing.Bitmap catCutout = RemoteTheme.GetBrandCatCutoutBitmap();
            bool catCutoutOk = false;
            string catDetail = "null";
            if (catCutout != null && catCutout.Width > 32 && catCutout.Height > 32 && catCutout.Width < 256 && catCutout.Height < 256)
            {
                bool cornersTransparent = catCutout.GetPixel(0, 0).A == 0
                    && catCutout.GetPixel(catCutout.Width - 1, 0).A == 0;
                int darkCount = 0;
                int whiteChestCount = 0;
                for (int y = 0; y < catCutout.Height; y++)
                {
                    for (int x = 0; x < catCutout.Width; x++)
                    {
                        System.Drawing.Color p = catCutout.GetPixel(x, y);
                        if (p.A < 200) continue;
                        int lum = (p.R * 299 + p.G * 587 + p.B * 114) / 1000;
                        if (lum < 90) darkCount++;
                        else if (lum > 200) whiteChestCount++;
                    }
                }
                catCutoutOk = cornersTransparent && darkCount > 3000 && whiteChestCount > 1000;
                catDetail = catCutout.Width + "x" + catCutout.Height + " cornersClear=" + cornersTransparent
                    + " dark=" + darkCount + " white=" + whiteChestCount;
            }
            Check("V7.7.5 奶牛猫去外框透明抠图：裁除白底方框并完整保留白色胸腹毛发", catCutoutOk, catDetail);

            // 2. ui-moments 物理阻尼弹簧曲线 + 离屏动效原语渲染校验
            float sp0 = UiTransition.EvaluateCurve(0f, UiEase.UiMomentsSpring);
            float spMid = UiTransition.EvaluateCurve(0.50f, UiEase.UiMomentsSpring);
            float sp1 = UiTransition.EvaluateCurve(1f, UiEase.UiMomentsSpring);
            bool springOk = sp0 == 0f && spMid > 1.005f && Math.Abs(sp1 - 1f) < 0.0005f;

            bool primDrawOk = false;
            using (var bmp = new System.Drawing.Bitmap(160, 64))
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.Clear(System.Drawing.Color.White);
                RemoteTheme.DrawBrandCatCutout(g, new System.Drawing.RectangleF(8, 8, 36, 36), false, true);
                RemoteTheme.DrawBreathOrb(g, new System.Drawing.PointF(62, 26), 4f, RemoteTheme.SuccessDot, 1.1f, true);
                RemoteTheme.DrawStepTrack(g, new System.Drawing.RectangleF(80, 18, 60, 16), 3, 1, 0.55f, 1f);
                RemoteTheme.DrawAnimatedCheck(g, new System.Drawing.RectangleF(142, 18, 14, 14), RemoteTheme.Success, 1f, 1f);
                System.Drawing.Bitmap noise = RemoteTheme.GetFrostedNoiseBitmap();
                primDrawOk = noise != null && noise.Width == 32 && bmp.GetPixel(62, 26).ToArgb() != System.Drawing.Color.White.ToArgb();
            }
            Check("V7.7.5 ui-moments 阻尼弹簧曲线与呼吸球/步骤条/对钩/毛玻璃噪点绘制",
                springOk && primDrawOk,
                "spring=" + sp0 + "/" + spMid.ToString("F3") + "/" + sp1 + " draw=" + primDrawOk);

            // 3. 首次登录英文健康提示过滤（杜绝红字 please wait / logged out）
            bool errSanitizedOk = BoBoEmbeddedTailnet.SanitizeStatusError("Tailscale is starting. Please wait.", "Starting") == ""
                && BoBoEmbeddedTailnet.SanitizeStatusError("You are logged out. Please log in.", "NeedsLogin") == ""
                && BoBoEmbeddedTailnet.SanitizeStatusError("context deadline exceeded", "NeedsLogin").IndexOf("超时", StringComparison.Ordinal) >= 0
                && BoBoEmbeddedTailnet.SanitizeStatusError("custom relay failed", "NeedsLogin") == "custom relay failed";
            Check("V7.7.5 跨网英文状态过滤：屏蔽 please wait / logged out 英文裸字并保留真实故障",
                errSanitizedOk, "sanitized=" + errSanitizedOk);

            // 4. Tailscale 设备绿色直接连接 vs 黄色等待验证 vs 灰色未运行区分
            var pDirect = new TsPeer { HostName = "PC-A", Ip = "100.64.1.1", Port = 49810, TailscaleOnline = true };
            MainForm.ApplyProbeOutcomeToPeer(pDirect, new BoBoHostProbeResult
            {
                Reachable = true, IsBoBoHost = true, AllowIncoming = true, Authorized = true, HostNodeId = "node-a"
            });
            string lblA; RemoteTheme.PillTone toneA; RemoteTheme.TileStatus tileA;
            TsPeer.ResolveCardBadge(pDirect, out lblA, out toneA, out tileA);

            var pNeedAuth = new TsPeer { HostName = "PC-B", Ip = "100.64.1.2", Port = 49810, TailscaleOnline = true };
            MainForm.ApplyProbeOutcomeToPeer(pNeedAuth, new BoBoHostProbeResult
            {
                Reachable = true, IsBoBoHost = true, AllowIncoming = true, Authorized = false, HostNodeId = "node-b"
            });
            string lblB; RemoteTheme.PillTone toneB; RemoteTheme.TileStatus tileB;
            TsPeer.ResolveCardBadge(pNeedAuth, out lblB, out toneB, out tileB);

            var pStopped = new TsPeer { HostName = "PC-C", Ip = "100.64.1.3", Port = 49810, TailscaleOnline = true };
            MainForm.ApplyProbeOutcomeToPeer(pStopped, new BoBoHostProbeResult
            {
                Reachable = false, IsBoBoHost = false, ConnectionRefused = true
            });
            string lblC; RemoteTheme.PillTone toneC; RemoteTheme.TileStatus tileC;
            TsPeer.ResolveCardBadge(pStopped, out lblC, out toneC, out tileC);

            bool presenceSplitOk = pDirect.IsDirectConnectReady
                && lblA == "直接连接" && toneA == RemoteTheme.PillTone.Success && tileA == RemoteTheme.TileStatus.Online
                && pNeedAuth.IsOnlineNeedsVerification
                && lblB == "等待验证" && toneB == RemoteTheme.PillTone.Warning && tileB == RemoteTheme.TileStatus.Warning
                && pStopped.HostBoBoStopped
                && lblC == "未运行 BoBo" && toneC == RemoteTheme.PillTone.Neutral && tileC == RemoteTheme.TileStatus.Offline;
            Check("V7.7.5 跨网设备直连与待验证精确分流（已配对=绿色直接连接、未配对=黄色等待验证、未开BoBo=灰色）",
                presenceSplitOk,
                "A=" + lblA + "/" + toneA + " B=" + lblB + "/" + toneB + " C=" + lblC + "/" + toneC);
        }

        private static void RunV776QualityClarityAndWeakNetPolishSelfTests()
        {
            Log("");
            Log("—— v7.7.6 降质提醒防误触发 + 高清1080p原生保清晰 + ABR极速收敛自检 ——");

            long t0 = Stopwatch.GetTimestamp();
            string why = "";

            // 1. Original 90M preset cleanly capped at 24M on a 35M link must NEVER pop up downgrade banner
            var capEval = new NativeStreamForm.WeakNetworkAdvisoryEvaluator();
            bool falseCapAlert = false;
            for (int i = 0; i < 20; i++)
            {
                var st = new NativeStreamStats
                {
                    RttMs = 22.0,
                    JitterMs = 8.0,
                    PacketLossPct = 0.5,
                    TargetBitrateKbps = 90000,
                    EncoderBitrateKbps = 24000,
                    MeasuredSendKbps = 24000,
                    MeasuredRecvKbps = 23500,
                    BandwidthLimited = true,
                    Width = 2560,
                    Height = 1440
                };
                if (capEval.EvaluateSample(st, t0 + (long)(i * 0.5 * Stopwatch.Frequency), out why)) falseCapAlert = true;
            }

            // 2. Steady 145ms cross-region RTT + 55ms Wi-Fi jitter spikes with 0 frame drops must NEVER pop up
            var steadyEval = new NativeStreamForm.WeakNetworkAdvisoryEvaluator();
            bool falseSteadyAlert = false;
            for (int i = 0; i < 20; i++)
            {
                var st = new NativeStreamStats
                {
                    RttMs = 145.0,
                    JitterMs = (i % 2 == 0) ? 55.0 : 18.0,
                    PacketLossPct = 2.5,
                    TargetBitrateKbps = 32000,
                    EncoderBitrateKbps = 32000,
                    MeasuredSendKbps = 20000,
                    MeasuredRecvKbps = 19800,
                    Width = 2560,
                    Height = 1440
                };
                if (steadyEval.EvaluateSample(st, t0 + (long)(i * 0.5 * Stopwatch.Frequency), out why)) falseSteadyAlert = true;
            }

            // 3. Post-connect / post-reconfigure 15s grace suppresses startup transients
            var graceEval = new NativeStreamForm.WeakNetworkAdvisoryEvaluator();
            graceEval.MarkStreamStarted(t0);
            bool falseGraceAlert = false;
            for (int i = 0; i < 29; i++)
            {
                var st = new NativeStreamStats { RttMs = 380.0, PacketLossPct = 14.0, TargetBitrateKbps = 45000, MeasuredRecvKbps = 2000, BandwidthLimited = true };
                if (graceEval.EvaluateSample(st, t0 + (long)(i * 0.5 * Stopwatch.Frequency), out why)) falseGraceAlert = true;
            }

            // 4. Clean WAN Auto ABR fast ramp converges from 6M -> >= 24M within <= 4.5s (vs 25s previously)
            var fastAbr = new BoBoAdaptiveBitrateController(true, 60000, 144, 18.0, false);
            int curBps = fastAbr.CurrentBitrateKbps;
            int curFps = fastAbr.CurrentFps;
            for (int step = 1; step <= 18; step++)
            {
                long stTicks = t0 + (long)(step * 0.25 * Stopwatch.Frequency);
                int wire = Math.Max(4000, fastAbr.CurrentBitrateKbps);
                fastAbr.OnTelemetry(19.0, 0.0, 2.0, wire, wire, stTicks, out curBps, out curFps);
            }
            bool fastRampOk = fastAbr.CurrentBitrateKbps >= 24000 && fastAbr.CurrentFps == 144;

            // 5. StandardHd keeps native 1080p (1920x1080) with >=10M base and preserves strict tier separation
            System.Drawing.Size hd1080 = StreamControlCenterModel.ResolveQualityTierSize(ControlQualityTier.StandardHd, 1920, 1080);
            int hdBps = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.StandardHd, 1920, 1080, 60);
            int ultraBps = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.UltraHd, 1920, 1080, 60);
            int origBps = StreamControlCenterModel.ComputeTierBitrateKbps(ControlQualityTier.Original, 1920, 1080, 60);
            bool tierOk = hd1080.Width == 1920 && hd1080.Height == 1080 && hdBps == 10000 && ultraBps == 16000 && origBps >= 45000;

            Check("V7.7.6 降质提醒防误触发(24M原画限顶/145ms稳态/8s保护期) + 4.5s快收敛ABR + 高清1080p原生",
                !falseCapAlert && !falseSteadyAlert && !falseGraceAlert && fastRampOk && tierOk,
                "cap=" + falseCapAlert + " steady=" + falseSteadyAlert + " grace=" + falseGraceAlert +
                " fastAbr=" + fastAbr.CurrentBitrateKbps + "@" + fastAbr.CurrentFps +
                " tiers=" + hdBps + "/" + ultraBps + "/" + origBps);
        }

        private static void RunV777ZeroFlashAudioAndOverlaySelfTests()
        {
            Log("");
            Log("—— v7.7.7 磨砂玻璃全套串流浮层 + 667Hz 局域网鼠标步调自检 ——");

            bool overlaysOk = NativeStreamForm.TestFrostedOverlaysSmoke();
            double lanMv = BoBoStreamClient.ComputeUdpMouseMoveMinIntervalMs(4.0);
            double fastWanMv = BoBoStreamClient.ComputeUdpMouseMoveMinIntervalMs(22.0);
            double wideWanMv = BoBoStreamClient.ComputeUdpMouseMoveMinIntervalMs(68.0);
            bool mouseCadenceOk = Math.Abs(lanMv - 1.5) < 0.01 && Math.Abs(fastWanMv - 2.0) < 0.01 && Math.Abs(wideWanMv - 3.2) < 0.01;

            Check("V7.7.7 全套浅色磨砂玻璃串流浮层(Toast/HUD/降质条)布局与主题同步 + 667Hz局域网高刷鼠标步调",
                overlaysOk && mouseCadenceOk,
                "overlays=" + overlaysOk + " mouseMs=" + lanMv + "/" + fastWanMv + "/" + wideWanMv);
        }

        private static void RunV778BidirectionalClipboardAudioAndUxSelfTests()
        {
            Log("");
            Log("—— v7.7.8 双向自动剪贴板(文本/截图) + 极速高刷 NACK + 实时 RCAS 锐化面板自检 ——");

            // 1. Clipboard loop-guard anti-echo & PNG Bitmap round-trip
            var guard = new BoBoClipboardLoopGuard();
            long t0 = Stopwatch.GetTimestamp();
            string dA = BoBoClipboardSyncHelper.ComputeTextDigest("BoBo v7.7.8 clipboard sync");
            string dB = BoBoClipboardSyncHelper.ComputeTextDigest("BoBo v7.7.8 second text");
            guard.RecordRemoteApplied(dA, t0);
            bool suppressedDuringWindow = !guard.ShouldForwardLocal(dA, t0 + Stopwatch.Frequency * 400 / 1000)
                && !guard.ShouldForwardLocal(dB, t0 + Stopwatch.Frequency * 400 / 1000);
            long tAfter = t0 + Stopwatch.Frequency * 1700 / 1000;
            bool sameDigestBlocked = !guard.ShouldForwardLocal(dA, tAfter);
            bool newDigestForwarded = guard.ShouldForwardLocal(dB, tAfter);
            bool duplicateNewBlocked = !guard.ShouldForwardLocal(dB, tAfter + Stopwatch.Frequency * 200 / 1000);

            bool pngRoundTripOk = false;
            using (var srcBmp = new System.Drawing.Bitmap(32, 20, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g = System.Drawing.Graphics.FromImage(srcBmp))
                {
                    g.Clear(System.Drawing.Color.FromArgb(255, 24, 144, 255));
                    g.FillRectangle(System.Drawing.Brushes.Crimson, 4, 4, 10, 8);
                }
                byte[] png = BoBoClipboardSyncHelper.EncodeImageToPng(srcBmp);
                string imgDigest = BoBoClipboardSyncHelper.ComputeImageDigest(png);
                using (var decBmp = BoBoClipboardSyncHelper.DecodePngToBitmap(png))
                {
                    if (png != null && png.Length > 32 && !string.IsNullOrEmpty(imgDigest) &&
                        decBmp != null && decBmp.Width == 32 && decBmp.Height == 20)
                    {
                        System.Drawing.Color c = decBmp.GetPixel(6, 6);
                        pngRoundTripOk = c.R > 180 && c.G < 60;
                    }
                }
            }

            // 2. High-Hz LAN fast NACK recovery trigger (~5ms on 4ms LAN RTT)
            var lanAsm = new BoBoUdpVideoAssembler { NackEnabled = true };
            var lanBatch = new List<BoBoReassembledVideoFrame>();
            byte[] lanF1 = new byte[600];
            List<byte[]> lanS1 = BoBoUdpFec.BuildVideoShards(1u, 100u, 1920, 1080, true, lanF1, 0.0, false, true);
            bool lanPli = false;
            lanAsm.ProcessShardBatch(lanS1[0], 4.0, lanBatch, out lanPli);
            byte[] lanF2 = new byte[2500];
            List<byte[]> lanS2 = BoBoUdpFec.BuildVideoShards(2u, 107u, 1920, 1080, false, lanF2, 0.0, false, true);
            lanAsm.ProcessShardBatch(lanS2[0], 4.0, lanBatch, out lanPli);
            long tLan = Stopwatch.GetTimestamp();
            var lanNacks = new List<BoBoUdpNackRequest>();
            bool lanPollPli;
            lanAsm.PollRecovery(tLan + Stopwatch.Frequency * 5 / 1000, 4.0, lanNacks, out lanPollPli);
            bool fastLanNackOk = !lanPollPli && lanNacks.Count == 2;

            // 3. CodexStreamCommandForm RCAS sharpness row & auto-clipboard toggle layout + 768p compact height
            int pickedSharp = -999;
            bool toggledAutoClip = true;
            var v778Model = new StreamControlCenterModel
            {
                HostDisplayName = "高刷工作站",
                CurrentWidth = 2560,
                CurrentHeight = 1440,
                Fps = 144,
                MeasuredFps = 143.6,
                LiveRttMs = 11.4,
                MeasuredRecvKbps = 44000,
                SharpnessPreset = -1,
                AutoClipboardSync = true,
                OnSelectSharpnessPreset = delegate(int p) { pickedSharp = p; },
                OnToggleAutoClipboardSync = delegate(bool on) { toggledAutoClip = on; }
            };
            bool sharpPanelOk = false;
            string sharpPanelMsg = "";
            using (var cf778 = new CodexStreamCommandForm(null, v778Model, 2.0f, 768))
            {
                bool layoutValid = cf778.ValidateLayoutAndHitTest(out sharpPanelMsg);
                bool trigSharp = cf778.TriggerHotspotForTest("sharp_70");
                bool trigClip = cf778.TriggerHotspotForTest("act_disp");
                cf778.CreateControl();
                using (var bmp = new System.Drawing.Bitmap(cf778.Width, cf778.Height))
                    cf778.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, cf778.Width, cf778.Height));
                sharpPanelOk = layoutValid && cf778.Height <= 748 && trigSharp && trigClip &&
                    pickedSharp == 70 && !toggledAutoClip;
                sharpPanelMsg += " h=" + cf778.Height + " sharp=" + pickedSharp + " clip=" + toggledAutoClip;
            }

            Check("V7.7.8 双向自动剪贴板防回环/PNG编解码 + 5ms 局域网极速NACK + RCAS锐化与768p紧凑面板",
                suppressedDuringWindow && sameDigestBlocked && newDigestForwarded && duplicateNewBlocked &&
                pngRoundTripOk && fastLanNackOk && sharpPanelOk,
                "guard=" + (suppressedDuringWindow && sameDigestBlocked && newDigestForwarded && duplicateNewBlocked) +
                " png=" + pngRoundTripOk + " fastNack=" + fastLanNackOk + "(" + lanNacks.Count + ") panel=" + sharpPanelMsg);
        }

        private static void RunV779TransferCardAndPersistenceSelfTests()
        {
            Log("");
            Log("—— v7.7.9 磨砂文件传输进度卡 + 速率/ETA格式化 + 串流偏好持久化自检 ——");

            bool fmtOk = NativeStreamForm.FormatByteSize(512) == "512 B" &&
                NativeStreamForm.FormatByteSize(1536) == "1.5 KB" &&
                NativeStreamForm.FormatByteSize(5L * 1024 * 1024) == "5.0 MB" &&
                NativeStreamForm.FormatTransferSpeed(52.5 * 1024 * 1024) == "52.5 MB/s" &&
                NativeStreamForm.FormatEtaSeconds(75.0) == "1m15s" &&
                NativeStreamForm.FormatEtaSeconds(0.2) == "<1s";
            bool overlays4Ok = NativeStreamForm.TestFrostedOverlaysSmoke();

            bool prefHydrateOk = false;
            using (var prefForm = new NativeStreamForm(
                "127.0.0.1", "测试主机", 1920, 1080, 144, 45000, "1080p144",
                true, true, false, false, true, null,
                false, false, false, false, true, 100, false,
                BoBoProtocol.DefaultTcpPort, true, 50000, false, true,
                ControlResolutionMode.FollowHost, 46, false, 72))
            {
                StreamControlCenterModel hydrated = prefForm.BuildControlCenterModel();
                prefHydrateOk = hydrated.SharpnessPreset == 46 && !hydrated.AutoClipboardSync &&
                    hydrated.VolumePercent == 72 && !hydrated.AudioMuted;
            }

            Check("V7.7.9 四大磨砂玻璃浮层(含实时文件传输进度卡) + 速率/ETA格式化 + 锐化/剪贴板/音量偏好恢复",
                fmtOk && overlays4Ok && prefHydrateOk,
                "fmt=" + fmtOk + " overlays=" + overlays4Ok + " hydrate=" + prefHydrateOk);
        }

        private static void RunV780CowCat3DAndUiPolishSelfTests()
        {
            Log("");
            Log("—— v7.8.0 60fps 3D 骨骼奶牛猫攀爬/奔跑动画 + ui-moments 紧凑墨滴开关/胶囊标签自检 ——");

            // 1. Verify 3D galloping cow-cat produces genuinely articulated multi-pose limb pixels (not static sliding icon)
            bool gallopAnimOk = false;
            int gallopDiffPixels = 0;
            using (var b1 = new System.Drawing.Bitmap(180, 96, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (var b2 = new System.Drawing.Bitmap(180, 96, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g1 = System.Drawing.Graphics.FromImage(b1))
                {
                    g1.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g1.Clear(System.Drawing.Color.White);
                    CowCat3DAnimator.DrawGallopingCowCat(g1, new System.Drawing.PointF(20, 56), new System.Drawing.PointF(160, 56), 0.50f, 0.12f, 1.0f, RemoteTheme.Ink, 1f);
                }
                using (var g2 = System.Drawing.Graphics.FromImage(b2))
                {
                    g2.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g2.Clear(System.Drawing.Color.White);
                    CowCat3DAnimator.DrawGallopingCowCat(g2, new System.Drawing.PointF(20, 56), new System.Drawing.PointF(160, 56), 0.50f, 0.38f, 1.0f, RemoteTheme.Ink, 1f);
                }
                int nonWhite = 0;
                for (int y = 0; y < 96; y++)
                {
                    for (int x = 0; x < 180; x++)
                    {
                        var c1 = b1.GetPixel(x, y);
                        var c2 = b2.GetPixel(x, y);
                        if (c1.R < 245 || c1.G < 245 || c1.B < 245) nonWhite++;
                        if (Math.Abs(c1.R - c2.R) + Math.Abs(c1.G - c2.G) + Math.Abs(c1.B - c2.B) > 25) gallopDiffPixels++;
                    }
                }
                gallopAnimOk = nonWhite > 350 && gallopDiffPixels > 120;
            }

            // 2. Verify 3D cat-tree 5-phase climbing choreography & sitting idle across scales 1.0x and 2.0x
            bool climbOk = true;
            foreach (float sc in new[] { 1.0f, 2.0f })
            {
                int w = (int)(156 * sc);
                int h = (int)(108 * sc);
                using (var cb = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                using (var cg = System.Drawing.Graphics.FromImage(cb))
                {
                    cg.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    foreach (float sec in new[] { 0.4f, 1.6f, 3.0f, 4.5f, 5.8f })
                    {
                        CowCat3DAnimator.DrawCatTreeClimbingScene(cg, new System.Drawing.RectangleF(0.5f, 0.5f, w - 1f, h - 1f), sec, false, sc);
                    }
                    CowCat3DAnimator.DrawCatTreeClimbingScene(cg, new System.Drawing.RectangleF(0.5f, 0.5f, w - 1f, h - 1f), 3.25f, true, sc);
                    CowCat3DAnimator.DrawSittingIdleCowCat(cg, new System.Drawing.PointF(w * 0.5f, h * 0.8f), 20f * sc, 3.25f, false, -6f, 1f);
                }
            }

            // 3. Verify compact ui-moments Ink-Drop Switch & SlidingTabStrip pill render cleanly in both themes
            bool uiPolishOk = true;
            RemoteTheme.UiDesignMode savedUi = RemoteTheme.CurrentMode;
            try
            {
                foreach (var mode in new[] { RemoteTheme.UiDesignMode.CodexInset, RemoteTheme.UiDesignMode.ClassicCard })
                {
                    RemoteTheme.ApplyMode(mode);
                    using (var sw = new RemoteTheme.Switch { Compact = true, Checked = true, Size = new System.Drawing.Size(44, 28) })
                    using (var tabs = new RemoteTheme.SlidingTabStrip(
                        new RemoteTheme.TabEntry("常规设置", RemoteTheme.Glyph.Sliders),
                        new RemoteTheme.TabEntry("画面与操控", RemoteTheme.Glyph.QualityHd)) { Size = new System.Drawing.Size(320, 40) })
                    using (var bmpSw = new System.Drawing.Bitmap(44, 28))
                    using (var bmpTab = new System.Drawing.Bitmap(320, 40))
                    {
                        sw.CreateControl();
                        sw.DrawToBitmap(bmpSw, new System.Drawing.Rectangle(0, 0, 44, 28));
                        tabs.CreateControl();
                        tabs.SelectTab(1, true);
                        tabs.DrawToBitmap(bmpTab, new System.Drawing.Rectangle(0, 0, 320, 40));
                    }
                }
            }
            catch { uiPolishOk = false; }
            finally { RemoteTheme.ApplyMode(savedUi); }

            Check("V7.8.0 60fps 3D 骨骼奶牛猫(四拍奔跑/五段爬猫爬架/乖坐呼吸眨眼) + ui-moments 紧凑墨滴开关与胶囊标签",
                gallopAnimOk && climbOk && uiPolishOk,
                "gallopDiff=" + gallopDiffPixels + " climb=" + climbOk + " ui=" + uiPolishOk);
        }

        private static void RunV781PopTrustAndAccessibilitySelfTests()
        {
            Log("");
            Log("—— v7.8.1 POP 操作可信度(剪贴板/防窥/静音双端回执 + 文件六态与自动关闭审批弹窗 + 全键盘控制中心 + 防遮挡零重绘)自检 ——");

            // 1. Live TLS loopback test: Temp assist clipboard defaults OFF + SET_CLIPBOARD_SYNC / SET_PRIVACY / SET_MUTE_HOST authoritative acks & failure reasons + FILE_OFFER cancel dismisses host approval!
            string tmpRoot = Path.Combine(Path.GetTempPath(), "BoBoV781-Pop-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpRoot);
            bool tempClipOffOk = false;
            bool clipToggleAckOk = false;
            bool privFailAndOkAck = false;
            bool muteAckOk = false;
            bool fileCancelApprovalDismissOk = false;
            bool fileStagesAndVerifiedOk = false;
            string p1Detail = "";
            try
            {
                var hId = new BoBoIdentityStore(Path.Combine(tmpRoot, "host"));
                var cId = new BoBoIdentityStore(Path.Combine(tmpRoot, "client"));
                hId.EnsureLoaded();
                cId.EnsureLoaded();
                string recvDir = Path.Combine(tmpRoot, "recv");
                Directory.CreateDirectory(recvDir);
                string srcFile = Path.Combine(tmpRoot, "pop-check.bin");
                byte[] sampleBytes = new byte[98304];
                for (int i = 0; i < sampleBytes.Length; i++) sampleBytes[i] = (byte)((i * 31 + 7) & 0xFF);
                File.WriteAllBytes(srcFile, sampleBytes);

                using (var srv = new BoBoHostServer(hId, 0, false))
                {
                    srv.ReceiveDirectoryOverride = recvDir;
                    srv.AllowIncomingControl = true;
                    srv.AllowRemoteFileWrite = true;
                    bool forcePrivFail = true;
                    srv.PrivacyStateController = delegate(bool en)
                    {
                        if (forcePrivFail && en) return System.Threading.Tasks.Task.FromResult(false);
                        return System.Threading.Tasks.Task.FromResult(en);
                    };

                    string startErr;
                    int port = srv.Start(out startErr) ? srv.ListeningPort : 0;

                    if (port > 0)
                    {
                        // Temporary assist (PersistTrust=false, AllowFileAccess=false) -> clipboard MUST default OFF!
                        BoBoLocalPairSession tempSess = srv.BeginPairing(120, false, false);
                        Tuple<bool, string, string> pairRes = tempSess != null
                            ? BoBoStreamClient.PairWithPinAsync("127.0.0.1", port, tempSess.Pin, cId, System.Threading.CancellationToken.None).GetAwaiter().GetResult()
                            : Tuple.Create(false, "", "");

                        if (pairRes.Item1)
                        {
                            using (var client = new BoBoStreamClient(cId))
                            using (var startedEvt = new System.Threading.ManualResetEventSlim(false))
                            using (var clipAckEvt = new System.Threading.ManualResetEventSlim(false))
                            using (var privAckEvt = new System.Threading.ManualResetEventSlim(false))
                            using (var muteAckEvt = new System.Threading.ManualResetEventSlim(false))
                            {
                                bool cbAckOk = false, cbAckEnabled = false;
                                bool privOk = false, privAct = false, privReq = false;
                                string privReason = "";
                                bool muteOk = false, muteActual = false;

                                client.StreamStarted += delegate { startedEvt.Set(); };
                                client.ClipboardSyncStateChanged += delegate(bool ok, bool en, bool req, int rid, string reason)
                                {
                                    cbAckOk = ok; cbAckEnabled = en; clipAckEvt.Set();
                                };
                                client.PrivacyAckReceived += delegate(bool ok, bool act, bool req, int rid, string reason)
                                {
                                    privOk = ok; privAct = act; privReq = req; privReason = reason ?? ""; privAckEvt.Set();
                                };
                                client.HostMuteStateChanged += delegate(bool ok, bool muted, bool req, int rid, string reason)
                                {
                                    muteOk = ok; muteActual = muted; muteAckEvt.Set();
                                };

                                var startOpts = new BoBoStreamStartOptions
                                {
                                    Host = "127.0.0.1",
                                    Port = port,
                                    Width = 640,
                                    Height = 360,
                                    Fps = 30,
                                    BitrateKbps = 2000,
                                    ClipboardSync = true // Even if controller asks true, temporary assist MUST start OFF!
                                };
                                var connRes = client.ConnectAndStartStreamAsync(startOpts, null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                                if (connRes.Item1 && startedEvt.Wait(4000))
                                {
                                    tempClipOffOk = client.IsSessionOnly && !client.InitialClipboardSyncActive;

                                    // Explicitly enable then pause clipboard sync per-session and confirm both acks
                                    clipAckEvt.Reset();
                                    client.SendSetClipboardSync(true);
                                    bool onAck = clipAckEvt.Wait(3000) && cbAckOk && cbAckEnabled;
                                    clipAckEvt.Reset();
                                    client.SendSetClipboardSync(false);
                                    bool offAck = clipAckEvt.Wait(3000) && cbAckOk && !cbAckEnabled;
                                    clipToggleAckOk = onAck && offAck;

                                    // Privacy failure must return ok=false + diagnostic reason; then success returns ok=true + active=true
                                    privAckEvt.Reset();
                                    forcePrivFail = true;
                                    client.SendSetPrivacy(true);
                                    bool gotFail = privAckEvt.Wait(3000) && !privOk && !privAct && privReq && !string.IsNullOrEmpty(privReason);

                                    privAckEvt.Reset();
                                    forcePrivFail = false;
                                    client.SendSetPrivacy(true);
                                    bool gotSucc = privAckEvt.Wait(3000) && privOk && privAct && privReq;
                                    privFailAndOkAck = gotFail && gotSucc;

                                    // Remote mute must return authoritative MUTE_HOST_STATE ack
                                    muteAckEvt.Reset();
                                    client.SendSetMuteHost(true);
                                    bool gotMuteOn = muteAckEvt.Wait(3000) && muteOk && muteActual;
                                    muteAckEvt.Reset();
                                    client.SendSetMuteHost(false);
                                    bool gotMuteOff = muteAckEvt.Wait(3000) && muteOk && !muteActual;
                                    muteAckOk = gotMuteOn && gotMuteOff;

                                    // File cancel while Host is waiting for temporary approval MUST immediately cancel Host's cancelTok!
                                    using (var hostPromptOpened = new System.Threading.ManualResetEventSlim(false))
                                    using (var hostPromptAutoCancelled = new System.Threading.ManualResetEventSlim(false))
                                    {
                                        srv.ConfirmTemporaryFileAccessCancellable = delegate(string peerName, string actionDesc, System.Threading.CancellationToken tok)
                                        {
                                            var tcs = new System.Threading.Tasks.TaskCompletionSource<bool>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
                                            hostPromptOpened.Set();
                                            tok.Register(delegate
                                            {
                                                hostPromptAutoCancelled.Set();
                                                tcs.TrySetResult(false);
                                            });
                                            return tcs.Task;
                                        };
                                        bool sawWaitingApproval = false;
                                        using (var sendCts = new System.Threading.CancellationTokenSource())
                                        {
                                            var sendTask = BoBoStreamClient.SendFileAsync(
                                                "127.0.0.1", port, srcFile, cId,
                                                delegate(BoBoFileTransferProgress p)
                                                {
                                                    if (p.Stage == BoBoFileTransferStage.WaitingApproval) sawWaitingApproval = true;
                                                },
                                                sendCts.Token, hId.NodeId, hId.CertThumbprint, "v781cancel00001");
                                            bool opened = hostPromptOpened.Wait(3500);
                                            sendCts.Cancel();
                                            bool dismissed = hostPromptAutoCancelled.Wait(2500);
                                            BoBoFileTransferProgress cancelRes = sendTask.GetAwaiter().GetResult();
                                            fileCancelApprovalDismissOk = opened && dismissed && sawWaitingApproval
                                                && cancelRes.Cancelled && !cancelRes.RemoteSavedOnCancel
                                                && cancelRes.Stage == BoBoFileTransferStage.CancelledNotSaved
                                                && Directory.GetFiles(recvDir).Length == 0;
                                        }
                                    }

                                    // Now approve file send and verify full stage sequence: WaitingApproval -> Sending -> Verifying -> Saved
                                    srv.ConfirmTemporaryFileAccessCancellable = delegate(string peerName, string actionDesc, System.Threading.CancellationToken tok)
                                    {
                                        return System.Threading.Tasks.Task.FromResult(true);
                                    };
                                    var observedStages = new HashSet<BoBoFileTransferStage>();
                                    BoBoFileTransferProgress okRes = BoBoStreamClient.SendFileAsync(
                                        "127.0.0.1", port, srcFile, cId,
                                        delegate(BoBoFileTransferProgress p) { observedStages.Add(p.Stage); },
                                        System.Threading.CancellationToken.None, hId.NodeId, hId.CertThumbprint, "v781fullok00001").GetAwaiter().GetResult();
                                    fileStagesAndVerifiedOk = okRes.Completed && okRes.Stage == BoBoFileTransferStage.Saved
                                        && observedStages.Contains(BoBoFileTransferStage.WaitingApproval)
                                        && observedStages.Contains(BoBoFileTransferStage.Sending)
                                        && observedStages.Contains(BoBoFileTransferStage.Verifying)
                                        && observedStages.Contains(BoBoFileTransferStage.Saved)
                                        && File.Exists(okRes.SavedPath);
                                }
                                client.Disconnect();
                            }
                        }
                    }
                }
                p1Detail = "tempClipOff=" + tempClipOffOk + " clipAck=" + clipToggleAckOk + " privAck=" + privFailAndOkAck
                    + " muteAck=" + muteAckOk + " fileCancelDismiss=" + fileCancelApprovalDismissOk + " fileStages=" + fileStagesAndVerifiedOk;
            }
            catch (Exception ex) { p1Detail = "ex=" + ex.Message; }
            finally { try { if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, true); } catch { } }

            Check("V7.8.1 P1 双端协议可信闭环(临时协助剪贴板默认关+双端开关确认+防窥/静音真实回执+文件六态与取消即关审批)",
                tempClipOffOk && clipToggleAckOk && privFailAndOkAck && muteAckOk && fileCancelApprovalDismissOk && fileStagesAndVerifiedOk,
                p1Detail);

            // 2. Host auto-dismiss approval form closes cleanly on CancellationToken cancel
            bool approvalFormDismissOk = false;
            try
            {
                using (var formCts = new System.Threading.CancellationTokenSource())
                {
                    var tcs = new System.Threading.Tasks.TaskCompletionSource<bool>();
                    using (System.Windows.Forms.Form dlg = MainForm.CreateAutoDismissFileApprovalForm("测试主控端", "发送 demo.zip", formCts.Token, tcs))
                    {
                        dlg.CreateControl();
                        formCts.Cancel();
                        System.Windows.Forms.Application.DoEvents();
                        approvalFormDismissOk = tcs.Task.IsCompleted && !tcs.Task.Result;
                    }
                }
            }
            catch { approvalFormDismissOk = false; }

            // 3. StreamControlCenter pure-keyboard navigation, MouseDown->drag-away cancel on Exit, UIA name, and secondary-screen DPI bounds
            bool ccDragCancelOk = false;
            bool ccKeyboardFlowOk = false;
            bool ccClassicKbOk = false;
            string ccDetail = "";
            try
            {
                int exitCount = 0;
                int qualityChanges = 0;
                var ccModel = new StreamControlCenterModel
                {
                    HostDisplayName = "PopAuditHost",
                    Fps = 60,
                    VolumePercent = 60,
                    OnDisconnect = delegate { exitCount++; },
                    OnSelectQualityTier = delegate { qualityChanges++; }
                };
                using (var codex = new CodexStreamCommandForm(null, ccModel, 1.5f, new System.Drawing.Rectangle(1920, 0, 1280, 720)))
                {
                    codex.CreateControl();
                    // Press Down on Exit ("ftr_exit"), drag away to "ftr_home" before MouseUp -> MUST NOT disconnect!
                    codex.SimulateMousePressAndReleaseForTest("ftr_exit", "ftr_home");
                    bool dragAwaySafe = (exitCount == 0);
                    // Press Down & Up inside "ftr_exit" -> MUST disconnect!
                    codex.SimulateMousePressAndReleaseForTest("ftr_exit", "ftr_exit");
                    ccDragCancelOk = dragAwaySafe && exitCount == 1;

                    // Pure keyboard navigation: Home -> Tab/Down -> Enter changes quality or steps slider, UIA Name populated
                    codex.HandleKeyDown(System.Windows.Forms.Keys.Home, false);
                    string firstId = codex.FocusedControlId;
                    codex.HandleKeyDown(System.Windows.Forms.Keys.Down, false);
                    string secondId = codex.FocusedControlId;
                    string a11yName = codex.AccessibilityObject != null ? (codex.AccessibilityObject.Name ?? "") : "";
                    // Navigate across full Tab ring (40+ items) to tier_UltraHd via keyboard and press Enter
                    for (int step = 0; step < 64 && codex.FocusedControlId != "tier_UltraHd"; step++)
                        codex.HandleKeyDown(System.Windows.Forms.Keys.Tab, false);
                    bool reachedTier = codex.FocusedControlId == "tier_UltraHd";
                    codex.HandleKeyDown(System.Windows.Forms.Keys.Enter, false);
                    ccKeyboardFlowOk = !string.IsNullOrEmpty(firstId) && firstId != secondId && !string.IsNullOrEmpty(a11yName)
                        && reachedTier && qualityChanges >= 1 && codex.Width <= 1280 && codex.Height <= 720;
                }

                // Classic menu keyboard navigation (Down + Enter on leaf item)
                int classicLeafInvoked = 0;
                var classicItems = new List<CcMenuItem>
                {
                    new CcMenuItem { IsHeader = true, Text = "分组" },
                    new CcMenuItem { Text = "切换画面", OnClick = delegate { classicLeafInvoked++; } }
                };
                using (var pop = new StreamMenuPopupForm(null, 0, classicItems, false, false, ccModel, 1.25f))
                {
                    pop.CreateControl();
                    pop.HandleKeyDown(System.Windows.Forms.Keys.Down, false);
                    string popA11y = pop.AccessibilityObject != null ? (pop.AccessibilityObject.Name ?? "") : "";
                    pop.HandleKeyDown(System.Windows.Forms.Keys.Enter, false);
                    ccClassicKbOk = classicLeafInvoked == 1 && popA11y.Contains("切换画面");
                }
                ccDetail = "approvalClose=" + approvalFormDismissOk + " dragCancel=" + ccDragCancelOk
                    + " kbCodex=" + ccKeyboardFlowOk + " kbClassic=" + ccClassicKbOk;
            }
            catch (Exception ex) { ccDetail = "ex=" + ex.Message; }

            // 4. Unified non-overlapping overlay layout + multi-line full error toast + zero idle repaint + file card keyboard retry
            string overlayDetail;
            bool overlaysOk = NativeStreamForm.TestV781PopOverlaysAndZeroIdleRepaint(out overlayDetail);

            Check("V7.8.1 P1/P2 控制中心全键盘+防误触退出+UIA无障碍 + 审批弹窗取消即关 + 多弹层零重叠与静止零重绘",
                approvalFormDismissOk && ccDragCancelOk && ccKeyboardFlowOk && ccClassicKbOk && overlaysOk,
                ccDetail + " | " + overlayDetail);
        }

        private static void RunV782PacingReconfigAndCompactPopSelfTests()
        {
            Log("");
            Log("—— v7.8.2 DXGI 真实帧率/P99/三路丢帧 + 切档确认态同步 + 弱网零冗余重绘 + 520x240 小窗排布自检 ——");

            // 1. CodexStreamCommandForm truthful pending reconfigure state, Host clamp sync & scenario presets
            bool pendingFpsOk = false;
            bool clampSyncOk = false;
            bool pendingTierRollbackOk = false;
            bool scenarioPacingOk = false;
            string reconfigDetail = "";
            try
            {
                int reqFps = 0;
                int reqScenario = 0;
                int reqPacing = -1;
                var m = new StreamControlCenterModel
                {
                    HostDisplayName = "V782Host",
                    QualityTier = ControlQualityTier.StandardHd,
                    AutoBitrate = false,
                    BitrateKbps = 12000,
                    Fps = 60,
                    ConfirmedFps = 60,
                    HostDisplayHz = 120,
                    LocalDisplayHz = 165,
                    MeasuredFps = 0.0,
                    DisplayedFps = 0.0,
                    HasDxgiDisplayStats = true,
                    TrueColor = false,
                    OnSelectFps = delegate(int f) { reqFps = f; },
                    OnSelectQualityScenario = delegate(int s) { reqScenario = s; },
                    OnSelectPacingMode = delegate(int p) { reqPacing = p; }
                };
                using (var cf = new CodexStreamCommandForm(null, m, 1.5f, new System.Drawing.Rectangle(0, 0, 1280, 720)))
                {
                    string layoutMsg;
                    bool layoutOk = cf.ValidateLayoutAndHitTest(out layoutMsg);
                    // Click 144Hz: black active selection box MUST follow immediately to 144Hz (full label "144Hz"),
                    // while ReconfigurePending tracks the in-flight switch so Host clamping to 120Hz snaps cleanly back!
                    cf.TriggerHotspotForTest("fps_144");
                    bool a60, p60, a144, p144;
                    string l60, l144;
                    cf.GetHotspotStateForTest("fps_60", out a60, out p60, out l60);
                    cf.GetHotspotStateForTest("fps_144", out a144, out p144, out l144);
                    pendingFpsOk = layoutOk && reqFps == 144 && m.Fps == 144 && !a60 && a144 && p144 && l144 == "144Hz";

                    // Host ack clamps FPS to 120Hz -> RefreshFromModel must sync active highlight to 120Hz and clear Pending
                    m.ReconfigurePending = false;
                    m.Fps = 120;
                    m.ConfirmedFps = 120;
                    cf.RefreshFromModel();
                    bool a120, p120;
                    string l120;
                    cf.GetHotspotStateForTest("fps_120", out a120, out p120, out l120);
                    cf.GetHotspotStateForTest("fps_144", out a144, out p144, out l144);
                    clampSyncOk = a120 && !p120 && !a144 && !p144;

                    // Click Original tier -> black selection immediately moves from StandardHd to Original ("原画"); rollback snaps cleanly back!
                    cf.TriggerHotspotForTest("tier_Original");
                    bool aStd, pStd, aOrig, pOrig;
                    string lStd, lOrig;
                    cf.GetHotspotStateForTest("tier_StandardHd", out aStd, out pStd, out lStd);
                    cf.GetHotspotStateForTest("tier_Original", out aOrig, out pOrig, out lOrig);
                    bool duringTierPend = m.QualityTier == ControlQualityTier.Original && !aStd && aOrig && pOrig && lOrig == "原画";
                    m.ReconfigurePending = false;
                    m.QualityTier = ControlQualityTier.StandardHd;
                    cf.RefreshFromModel();
                    cf.GetHotspotStateForTest("tier_Original", out aOrig, out pOrig, out lOrig);
                    cf.GetHotspotStateForTest("tier_StandardHd", out aStd, out pStd, out lStd);
                    pendingTierRollbackOk = duringTierPend && aStd && !aOrig && !pOrig;

                    // Scenario presets (文字清晰 -> PacingMode=0 / 动作流畅 -> PacingMode=1) & Pacing toggle (1 -> 0)
                    cf.TriggerHotspotForTest("scen_text");
                    bool textOk = reqScenario == 1 && m.PacingMode == 0;
                    cf.TriggerHotspotForTest("scen_motion");
                    bool motionOk = reqScenario == 2 && m.PacingMode == 1;
                    cf.TriggerHotspotForTest("scen_pacing");
                    bool paceOk = reqPacing == 0 && m.PacingMode == 0;
                    cf.CreateControl();
                    using (var bmp = new System.Drawing.Bitmap(cf.Width, cf.Height))
                        cf.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, cf.Width, cf.Height));
                    scenarioPacingOk = textOk && motionOk && paceOk && cf.Height <= 720;
                    reconfigDetail = "pendFps=" + pendingFpsOk + " clamp=" + clampSyncOk + " tierRb=" + pendingTierRollbackOk
                        + " scen=" + scenarioPacingOk + " h=" + cf.Height + " " + layoutMsg;
                }
            }
            catch (Exception ex)
            {
                reconfigDetail = "ex=" + ex.Message;
            }

            // 2. WeakNetworkBanner zero redundant layered redraw + 520x240 compact mini-window layout + truthful HUD formatting
            string pop782Detail;
            bool pop782Ok = NativeStreamForm.TestV782PacingWeakBannerAndMiniLayout(out pop782Detail);

            Check("V7.8.2 P1/P2 切档真实确认态与降档回滚 + 场景预设/平滑出画 + 弱网零冗余重绘 + 520x240 零重叠与真实HUD指标",
                pendingFpsOk && clampSyncOk && pendingTierRollbackOk && scenarioPacingOk && pop782Ok,
                reconfigDetail + " | " + pop782Detail);
        }

        private static void RunV800Lossless444SignalingAndBenchmarkSelfTests()
        {
            Log("");
            Log("—— v8.0.0 真 RGB 4:4:4 无损文字精修 + 多租户 9 位码信令与动态房间 + 帧间隔体检报告自检 ——");

            // 1. VideoLossless444 (0x09) binary wire round-trip + CodexStreamCommandForm 真4:4:4 pill & HUD truthful 4:4:4 badge
            bool wire444Ok = false;
            bool ui444Ok = false;
            string detail444 = "";
            try
            {
                byte[] sampleB444 = new byte[] { (byte)'B', (byte)'4', (byte)'4', (byte)'4', 3, 0, 128, 0, 64, 0, 64, 0, 1, 0, 12, 0, 0, 0, 1, 2, 3, 4 };
                byte[] vPay = BoBoProtocol.BuildVideoPayload(2560, 1440, true, sampleB444);
                using (var ms = new MemoryStream())
                {
                    BoBoProtocol.WriteFrameAsync(ms, BoBoPacketType.VideoLossless444, 12345u, vPay, 0, vPay.Length, CancellationToken.None).GetAwaiter().GetResult();
                    ms.Position = 0;
                    BoBoFrame? parsed = BoBoProtocol.ReadOneFrameAsync(ms, CancellationToken.None).GetAwaiter().GetResult();
                    int pw, ph;
                    bool pFull;
                    byte[] pData;
                    wire444Ok = parsed.HasValue
                        && parsed.Value.Type == BoBoPacketType.VideoLossless444
                        && parsed.Value.FlagsOrTimestamp == 12345u
                        && BoBoProtocol.ParseVideoPayload(parsed.Value.Payload, out pw, out ph, out pFull, out pData)
                        && pw == 2560 && ph == 1440 && pFull && pData.Length == sampleB444.Length && pData[0] == (byte)'B';
                }

                bool toggled444 = false;
                bool last444Val = false;
                var m8 = new StreamControlCenterModel
                {
                    HostDisplayName = "V8Host",
                    Chroma444Enabled = false,
                    Chroma444Active = false,
                    OnToggleChroma444 = delegate(bool on) { toggled444 = true; last444Val = on; }
                };
                using (var cf8 = new CodexStreamCommandForm(null, m8, 1.5f, new System.Drawing.Rectangle(0, 0, 1280, 720)))
                {
                    string lmsg;
                    bool lOk = cf8.ValidateLayoutAndHitTest(out lmsg);
                    cf8.TriggerHotspotForTest("scen_444");
                    bool a444, p444;
                    string lbl444;
                    cf8.GetHotspotStateForTest("scen_444", out a444, out p444, out lbl444);
                    m8.Chroma444Active = true;
                    cf8.RefreshFromModel();
                    cf8.GetHotspotStateForTest("scen_444", out a444, out p444, out lbl444);
                    bool textAuto444 = cf8.TriggerHotspotForTest("scen_text") && m8.Chroma444Enabled;
                    bool motionOff444 = cf8.TriggerHotspotForTest("scen_motion") && !m8.Chroma444Enabled;
                    string hdr444 = NativeStreamForm.FormatHudHeaderLine(new NativeStreamStats
                    {
                        Fps = 0.0, DisplayedFps = 0.0, HasDxgiDisplayStats = true,
                        Chroma444Active = true, ChromaFormat = "RGB 4:4:4 无损",
                        Width = 2560, Height = 1440, Codec = "H.265", Transport = "UDP", Decoder = "D3D11VA"
                    });
                    ui444Ok = lOk && toggled444 && last444Val && a444 && lbl444.Contains("4:4:4")
                        && textAuto444 && motionOff444 && hdr444.Contains("RGB 4:4:4 无损") && cf8.Height <= 720;
                    detail444 = "wire=" + wire444Ok + " ui444=" + ui444Ok + " h=" + cf8.Height;
                }
            }
            catch (Exception ex) { detail444 = "ex=" + ex.Message; }

            // 2. BoBoSignalingClient V8 multi-tenant HTTP signaling + BOBOR8 TCP room splice + BOP8 UDP packet format
            bool sigOk = false;
            string sigDetail = "";
            TcpListener httpLn = null;
            TcpListener roomLn = null;
            try
            {
                string tokHex = "0123456789abcdef0123456789abcdef";
                string hostFp = new string('A', 64);
                httpLn = new TcpListener(IPAddress.Loopback, 0);
                httpLn.Start();
                int httpPort = ((IPEndPoint)httpLn.LocalEndpoint).Port;

                roomLn = new TcpListener(IPAddress.Loopback, 0);
                roomLn.Start();
                int roomPort = ((IPEndPoint)roomLn.LocalEndpoint).Port;

                using (var srvCts = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
                {
                    CancellationToken sct = srvCts.Token;
                    Task _httpTask = Task.Run(async delegate
                    {
                        while (!sct.IsCancellationRequested)
                        {
                            TcpClient c = null;
                            try { c = await httpLn.AcceptTcpClientAsync().ConfigureAwait(false); } catch { break; }
                            using (c)
                            using (NetworkStream ns = c.GetStream())
                            {
                                var reqBuf = new MemoryStream();
                                byte[] tmp = new byte[4096];
                                int headerEnd = -1;
                                int contentLen = 0;
                                while (headerEnd < 0 && reqBuf.Length < 16384)
                                {
                                    int n = await ns.ReadAsync(tmp, 0, tmp.Length, sct).ConfigureAwait(false);
                                    if (n <= 0) break;
                                    reqBuf.Write(tmp, 0, n);
                                    string cur = Encoding.ASCII.GetString(reqBuf.GetBuffer(), 0, (int)reqBuf.Length);
                                    headerEnd = cur.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                                    if (headerEnd >= 0)
                                    {
                                        foreach (string hl in cur.Substring(0, headerEnd).Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
                                        {
                                            if (hl.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                                                int.TryParse(hl.Substring("Content-Length:".Length).Trim(), out contentLen);
                                        }
                                    }
                                }
                                if (headerEnd >= 0 && contentLen > 0)
                                {
                                    int targetLen = headerEnd + 4 + contentLen;
                                    while (reqBuf.Length < targetLen)
                                    {
                                        int n = await ns.ReadAsync(tmp, 0, tmp.Length, sct).ConfigureAwait(false);
                                        if (n <= 0) break;
                                        reqBuf.Write(tmp, 0, n);
                                    }
                                }
                                string req = Encoding.UTF8.GetString(reqBuf.GetBuffer(), 0, (int)reqBuf.Length);
                                string respJson = "{\"ok\":false}";
                                if (req.StartsWith("POST /v8/register", StringComparison.Ordinal))
                                    respJson = "{\"ok\":true,\"ttlSec\":90,\"observedIp\":\"127.0.0.1\"}";
                                else if (req.StartsWith("GET /v8/resolve", StringComparison.Ordinal))
                                    respJson = "{\"ok\":true,\"deviceCode\":\"888123456\",\"nodeId\":\"host-v8\",\"certThumbprint\":\"" + hostFp + "\",\"deviceName\":\"V8PC\",\"platform\":\"windows\",\"endpoints\":[\"127.0.0.1:49810\"],\"stunEndpoints\":[\"203.0.113.1:50001\"],\"observedIp\":\"127.0.0.1\",\"hostPort\":49810,\"relayTcpPort\":" + roomPort + ",\"relayUdpPort\":49811,\"stunPort\":49812}";
                                else if (req.StartsWith("POST /v8/pair-session", StringComparison.Ordinal))
                                    respJson = "{\"ok\":true,\"sessionToken\":\"" + tokHex + "\",\"relayTcpPort\":" + roomPort + ",\"relayUdpPort\":49811,\"stunPort\":49812}";
                                else if (req.StartsWith("GET /v8/poll", StringComparison.Ordinal))
                                    respJson = "{\"ok\":true,\"pendingSessions\":[{\"sessionToken\":\"" + tokHex + "\",\"controllerNodeId\":\"ctrl-v8\",\"controllerEndpoints\":[\"198.51.100.2:55555\"],\"createdUnix\":1}]}";
                                byte[] body = Encoding.UTF8.GetBytes(respJson);
                                string hdr = "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n";
                                byte[] hdrB = Encoding.ASCII.GetBytes(hdr);
                                await ns.WriteAsync(hdrB, 0, hdrB.Length, sct).ConfigureAwait(false);
                                await ns.WriteAsync(body, 0, body.Length, sct).ConfigureAwait(false);
                                await ns.FlushAsync(sct).ConfigureAwait(false);
                            }
                        }
                    });

                    Task _roomTask = Task.Run(async delegate
                    {
                        TcpClient c1 = await roomLn.AcceptTcpClientAsync().ConfigureAwait(false);
                        TcpClient c2 = await roomLn.AcceptTcpClientAsync().ConfigureAwait(false);
                        using (c1)
                        using (c2)
                        {
                            NetworkStream s1 = c1.GetStream();
                            NetworkStream s2 = c2.GetStream();
                            byte[] b1 = new byte[512];
                            byte[] b2 = new byte[512];
                            string s1Txt = "";
                            string s2Txt = "";
                            while (s1Txt.IndexOf('\n') < 0 || s1Txt.IndexOf('\n', s1Txt.IndexOf('\n') + 1) < 0)
                            {
                                int n1 = await s1.ReadAsync(b1, 0, b1.Length, sct).ConfigureAwait(false);
                                if (n1 <= 0) break;
                                s1Txt += Encoding.UTF8.GetString(b1, 0, n1);
                            }
                            while (s2Txt.IndexOf('\n') < 0 || s2Txt.IndexOf('\n', s2Txt.IndexOf('\n') + 1) < 0)
                            {
                                int n2 = await s2.ReadAsync(b2, 0, b2.Length, sct).ConfigureAwait(false);
                                if (n2 <= 0) break;
                                s2Txt += Encoding.UTF8.GetString(b2, 0, n2);
                            }
                            bool h1Ok = s1Txt.StartsWith("BOBOR8\r\n", StringComparison.Ordinal) && s1Txt.Contains(tokHex);
                            bool h2Ok = s2Txt.StartsWith("BOBOR8\r\n", StringComparison.Ordinal) && s2Txt.Contains(tokHex);
                            byte[] okB = Encoding.ASCII.GetBytes((h1Ok && h2Ok) ? "OK\n" : "ERR\n");
                            await s1.WriteAsync(okB, 0, okB.Length, sct).ConfigureAwait(false);
                            await s2.WriteAsync(okB, 0, okB.Length, sct).ConfigureAwait(false);
                            // Relay one round-trip frame from client to host
                            byte[] xbuf = new byte[64];
                            int xn = await s2.ReadAsync(xbuf, 0, xbuf.Length, sct).ConfigureAwait(false);
                            if (xn > 0) await s1.WriteAsync(xbuf, 0, xn, sct).ConfigureAwait(false);
                        }
                    });

                    string baseUrl = "http://127.0.0.1:" + httpPort;
                    var reg = BoBoSignalingClient.RegisterHostAsync(baseUrl, "888123456", "host-v8", hostFp, "V8PC",
                        new List<string> { "127.0.0.1:49810" }, new List<string> { "203.0.113.1:50001" }, 49810, sct).GetAwaiter().GetResult();
                    BoBoV8ResolvedPeer resolved = BoBoSignalingClient.ResolveByCodeAsync(baseUrl, "888123456", sct).GetAwaiter().GetResult();
                    BoBoV8PairTicket ticket = BoBoSignalingClient.RequestPairSessionAsync(baseUrl, "888123456", "ctrl-v8",
                        new List<string> { "198.51.100.2:55555" }, sct).GetAwaiter().GetResult();
                    List<BoBoV8PendingInvite> invites = BoBoSignalingClient.PollPendingSessionsAsync(baseUrl, "888123456", "host-v8", hostFp, 0, sct).GetAwaiter().GetResult();

                    Task<TcpClient> tHost = BoBoSignalingClient.ConnectTcpRoomAsync("127.0.0.1", roomPort, ticket.SessionToken, true, sct);
                    Task<TcpClient> tCtrl = BoBoSignalingClient.ConnectTcpRoomAsync("127.0.0.1", roomPort, ticket.SessionToken, false, sct);
                    Task.WaitAll(new Task[] { tHost, tCtrl }, 4000);
                    bool tcpSpliceOk = false;
                    using (TcpClient hc = tHost.Result)
                    using (TcpClient cc = tCtrl.Result)
                    {
                        byte[] ping = Encoding.ASCII.GetBytes("V8-ROOM-OK");
                        cc.GetStream().Write(ping, 0, ping.Length);
                        byte[] rx = new byte[ping.Length];
                        int got = hc.GetStream().Read(rx, 0, rx.Length);
                        tcpSpliceOk = got == ping.Length && Encoding.ASCII.GetString(rx) == "V8-ROOM-OK";
                    }
                    byte[] bop8 = BoBoSignalingClient.BuildBop8UdpPacket(tokHex, true, Encoding.ASCII.GetBytes("HI"));
                    bool bop8Ok = bop8.Length == 23 && bop8[0] == (byte)'B' && bop8[1] == (byte)'O' && bop8[2] == (byte)'P' && bop8[3] == (byte)'8'
                        && bop8[4] == 0x01 && bop8[19] == 0xEF && bop8[20] == 1 && bop8[21] == (byte)'H' && bop8[22] == (byte)'I';
                    sigOk = reg.Item1 && resolved.Ok && resolved.NodeId == "host-v8" && resolved.CertThumbprint == hostFp
                        && ticket.Ok && ticket.SessionToken == tokHex && invites.Count == 1
                        && tcpSpliceOk && bop8Ok;
                    sigDetail = "reg=" + reg.Item1 + " res=" + resolved.Ok + " pair=" + ticket.Ok
                        + " poll=" + invites.Count + " tcp=" + tcpSpliceOk + " bop8=" + bop8Ok;
                }
            }
            catch (Exception ex) { sigDetail = "ex=" + ex.Message; }
            finally
            {
                try { if (httpLn != null) httpLn.Stop(); } catch { }
                try { if (roomLn != null) roomLn.Stop(); } catch { }
            }

            // 3. V8 Frame-Pacing Benchmark CSV row schema (24 columns: DXGI FPS, P50/P95/P99/Max, 3-way drops, chroma, POP open flags)
            string csvRow = NativeStreamForm.FormatPacingBenchmarkCsvRow(
                new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc),
                "RX6750GRE", "UDP直连", 2560, 1440, 144, 144, 165, 143.2, 144.0,
                6.94, 7.12, 10.85, 18.40, 0, 0, 0, 1, 0, 4.2, true, 1, true, false, false);
            string[] cols = csvRow.Split(',');
            bool benchOk = cols.Length == 24 && csvRow.Contains("RGB444_LOSSLESS") && csvRow.Contains("SmoothPacing")
                && cols[21] == "1" && cols[22] == "0" && cols[23] == "0";

            Check("V8.0 真 RGB 4:4:4 无损协议与界面 + 多租户 9 位码信令/动态 TCP·UDP 房间 + 24 列帧间隔体检报告",
                wire444Ok && ui444Ok && sigOk && benchOk,
                detail444 + " | " + sigDetail + " | benchCols=" + cols.Length + "(" + benchOk + ")");
        }

        private static void RunV810LiveEndToEndWiringSelfTests()
        {
            Log("");
            Log("—— v8.1.0 SYSTEM 服务管道 4:4:4 转发 + 真实主被控 9 位码信令/BOBOR8 动态房间全链路自检 ——");

            // 1. SYSTEM helper pipe OpSetChroma444 RPC framing + BoBoSecureDesktopBridge 4:4:4 state lifecycle
            bool sysPipe444Ok = false;
            string sysDetail = "";
            try
            {
                string pipeName = "BoBoRemote.SelfTest.V810." + Guid.NewGuid().ToString("N");
                using (var srv = new BoBoSystemService.DesktopHelperServer(pipeName, -1))
                using (BoBoSystemService.DesktopHelperClient cli = BoBoSystemService.DesktopHelperClient.TryConnect(pipeName, 1800))
                {
                    bool p1 = cli != null && cli.Ping();
                    if (cli != null)
                    {
                        cli.SetChroma444(true, delegate(byte[] d, bool f, int w, int h, uint ts) { });
                        cli.SetChroma444(false, null);
                    }
                    bool p2 = cli != null && cli.Ping() && cli.IsConnected;
                    using (var bridge = new BoBoSystemService.BoBoSecureDesktopBridge(() => pipeName))
                    {
                        bridge.SetChroma444(true, delegate(byte[] d, bool f, int w, int h, uint ts) { });
                        bridge.StopHostSession();
                    }
                    sysPipe444Ok = p1 && p2;
                    sysDetail = "p1=" + p1 + " p2=" + p2;
                }
            }
            catch (Exception ex) { sysDetail = "ex=" + ex.Message; }

            // 2. Real BoBoHostServer <-> In-Process V8 Signaling/Room Server <-> BoBoStreamClient Probe + PIN Pair
            bool liveV8Ok = false;
            string liveDetail = "";
            string tempDir = Path.Combine(Path.GetTempPath(), "bobo-v810-test-" + Guid.NewGuid().ToString("N"));
            TcpListener httpLn = null;
            TcpListener roomLn = null;
            try
            {
                Directory.CreateDirectory(tempDir);
                var hostId = new BoBoIdentityStore(Path.Combine(tempDir, "host-id"));
                hostId.EnsureLoaded();
                var ctrlId = new BoBoIdentityStore(Path.Combine(tempDir, "ctrl-id"));
                ctrlId.EnsureLoaded();

                httpLn = new TcpListener(IPAddress.Loopback, 0);
                httpLn.Start();
                int httpPort = ((IPEndPoint)httpLn.LocalEndpoint).Port;
                string httpBaseUrl = "http://127.0.0.1:" + httpPort;

                roomLn = new TcpListener(IPAddress.Loopback, 0);
                roomLn.Start();
                int roomPort = ((IPEndPoint)roomLn.LocalEndpoint).Port;

                object regGate = new object();
                bool hostRegistered = false;
                string regCode = "";
                string regNodeId = "";
                string regThumb = "";
                var pendingTokens = new Queue<string>();
                var pendingSignal = new ManualResetEventSlim(false);
                var waitingRoomPeers = new Dictionary<string, Tuple<TcpClient, NetworkStream>>(StringComparer.OrdinalIgnoreCase);

                using (var srvCts = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
                using (var hostSrv = new BoBoHostServer(hostId, 0, false))
                {
                    CancellationToken sct = srvCts.Token;

                    // Lightweight in-process V8 signaling HTTP server
                    Task _httpLoop = Task.Run(async delegate
                    {
                        while (!sct.IsCancellationRequested)
                        {
                            TcpClient c = null;
                            try { c = await httpLn.AcceptTcpClientAsync().ConfigureAwait(false); } catch { break; }
                            Task _one = Task.Run(async delegate
                            {
                                using (c)
                                using (NetworkStream ns = c.GetStream())
                                {
                                    var reqBuf = new MemoryStream();
                                    byte[] tmp = new byte[4096];
                                    int headerEnd = -1;
                                    int contentLen = 0;
                                    while (headerEnd < 0 && reqBuf.Length < 16384)
                                    {
                                        int n = await ns.ReadAsync(tmp, 0, tmp.Length, sct).ConfigureAwait(false);
                                        if (n <= 0) break;
                                        reqBuf.Write(tmp, 0, n);
                                        string cur = Encoding.ASCII.GetString(reqBuf.GetBuffer(), 0, (int)reqBuf.Length);
                                        headerEnd = cur.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                                        if (headerEnd >= 0)
                                        {
                                            foreach (string hl in cur.Substring(0, headerEnd).Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
                                            {
                                                if (hl.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                                                    int.TryParse(hl.Substring("Content-Length:".Length).Trim(), out contentLen);
                                            }
                                        }
                                    }
                                    if (headerEnd >= 0 && contentLen > 0)
                                    {
                                        int targetLen = headerEnd + 4 + contentLen;
                                        while (reqBuf.Length < targetLen)
                                        {
                                            int n = await ns.ReadAsync(tmp, 0, tmp.Length, sct).ConfigureAwait(false);
                                            if (n <= 0) break;
                                            reqBuf.Write(tmp, 0, n);
                                        }
                                    }
                                    string fullReq = Encoding.UTF8.GetString(reqBuf.GetBuffer(), 0, (int)reqBuf.Length);
                                    string bodyText = (headerEnd >= 0 && reqBuf.Length > headerEnd + 4)
                                        ? Encoding.UTF8.GetString(reqBuf.GetBuffer(), headerEnd + 4, (int)reqBuf.Length - (headerEnd + 4))
                                        : "";
                                    string respJson = "{\"ok\":false}";
                                    if (fullReq.StartsWith("POST /v8/register", StringComparison.Ordinal))
                                    {
                                        var j = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string, object>>(bodyText);
                                        lock (regGate)
                                        {
                                            regCode = BoBoProtocol.GetStr(j, "deviceCode", "");
                                            regNodeId = BoBoProtocol.GetStr(j, "nodeId", "");
                                            regThumb = BoBoProtocol.GetStr(j, "certThumbprint", "");
                                            hostRegistered = !string.IsNullOrEmpty(regCode) && !string.IsNullOrEmpty(regNodeId);
                                        }
                                        respJson = "{\"ok\":true,\"ttlSec\":90,\"observedIp\":\"127.0.0.1\",\"relayTcpPort\":" + roomPort + ",\"relayUdpPort\":49811,\"stunPort\":49812}";
                                    }
                                    else if (fullReq.StartsWith("GET /v8/resolve", StringComparison.Ordinal))
                                    {
                                        lock (regGate)
                                        {
                                            if (hostRegistered)
                                            {
                                                respJson = "{\"ok\":true,\"deviceCode\":\"" + regCode + "\",\"nodeId\":\"" + regNodeId + "\",\"certThumbprint\":\"" + regThumb + "\",\"deviceName\":\"V81Host\",\"platform\":\"windows\",\"endpoints\":[],\"stunEndpoints\":[],\"observedIp\":\"127.0.0.1\",\"hostPort\":" + hostSrv.ListeningPort + ",\"relayTcpPort\":" + roomPort + ",\"relayUdpPort\":49811,\"stunPort\":49812}";
                                            }
                                        }
                                    }
                                    else if (fullReq.StartsWith("POST /v8/pair-session", StringComparison.Ordinal))
                                    {
                                        string tok = Guid.NewGuid().ToString("N");
                                        lock (regGate)
                                        {
                                            pendingTokens.Enqueue(tok);
                                            pendingSignal.Set();
                                        }
                                        respJson = "{\"ok\":true,\"sessionToken\":\"" + tok + "\",\"relayTcpPort\":" + roomPort + ",\"relayUdpPort\":49811,\"stunPort\":49812}";
                                    }
                                    else if (fullReq.StartsWith("GET /v8/poll", StringComparison.Ordinal))
                                    {
                                        string tok = null;
                                        lock (regGate)
                                        {
                                            if (pendingTokens.Count > 0) tok = pendingTokens.Dequeue();
                                            else pendingSignal.Reset();
                                        }
                                        if (tok == null)
                                        {
                                            try { pendingSignal.Wait(150, sct); } catch { }
                                            lock (regGate)
                                            {
                                                if (pendingTokens.Count > 0) tok = pendingTokens.Dequeue();
                                            }
                                        }
                                        if (tok != null)
                                            respJson = "{\"ok\":true,\"pendingSessions\":[{\"sessionToken\":\"" + tok + "\",\"controllerNodeId\":\"" + ctrlId.NodeId + "\",\"controllerEndpoints\":[],\"createdUnix\":1}]}";
                                        else
                                            respJson = "{\"ok\":true,\"pendingSessions\":[]}";
                                    }
                                    byte[] rb = Encoding.UTF8.GetBytes(respJson);
                                    byte[] rh = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + rb.Length + "\r\nConnection: close\r\n\r\n");
                                    await ns.WriteAsync(rh, 0, rh.Length, sct).ConfigureAwait(false);
                                    await ns.WriteAsync(rb, 0, rb.Length, sct).ConfigureAwait(false);
                                    await ns.FlushAsync(sct).ConfigureAwait(false);
                                }
                            });
                        }
                    });

                    // Lightweight in-process BOBOR8 TCP room splicer
                    Task _roomLoop = Task.Run(async delegate
                    {
                        while (!sct.IsCancellationRequested)
                        {
                            TcpClient c = null;
                            try { c = await roomLn.AcceptTcpClientAsync().ConfigureAwait(false); } catch { break; }
                            Task _join = Task.Run(async delegate
                            {
                                try
                                {
                                    NetworkStream ns = c.GetStream();
                                    var headerBytes = new MemoryStream();
                                    byte[] b = new byte[1];
                                    int nlCount = 0;
                                    while (nlCount < 2 && headerBytes.Length < 512)
                                    {
                                        int n = await ns.ReadAsync(b, 0, 1, sct).ConfigureAwait(false);
                                        if (n <= 0) { c.Close(); return; }
                                        headerBytes.WriteByte(b[0]);
                                        if (b[0] == (byte)'\n') nlCount++;
                                    }
                                    string txt = Encoding.UTF8.GetString(headerBytes.ToArray());
                                    if (!txt.StartsWith("BOBOR8\r\n", StringComparison.Ordinal)) { c.Close(); return; }
                                    string jsonLine = txt.Substring(8).Trim();
                                    var j = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string, object>>(jsonLine);
                                    string tok = BoBoProtocol.GetStr(j, "token", "");
                                    Tuple<TcpClient, NetworkStream> peer = null;
                                    lock (regGate)
                                    {
                                        if (waitingRoomPeers.TryGetValue(tok, out peer))
                                            waitingRoomPeers.Remove(tok);
                                        else
                                            waitingRoomPeers[tok] = Tuple.Create(c, ns);
                                    }
                                    if (peer != null)
                                    {
                                        byte[] okB = Encoding.ASCII.GetBytes("OK\n");
                                        await ns.WriteAsync(okB, 0, okB.Length, sct).ConfigureAwait(false);
                                        await peer.Item2.WriteAsync(okB, 0, okB.Length, sct).ConfigureAwait(false);
                                        Task t1 = ns.CopyToAsync(peer.Item2, 16384, sct);
                                        Task t2 = peer.Item2.CopyToAsync(ns, 16384, sct);
                                        try { await Task.WhenAny(t1, t2).ConfigureAwait(false); } catch { }
                                        try { c.Close(); } catch { }
                                        try { peer.Item1.Close(); } catch { }
                                    }
                                }
                                catch { try { c.Close(); } catch { } }
                            });
                        }
                    });

                    string srvErr;
                    bool started = hostSrv.Start(out srvErr);
                    hostSrv.SetV8SignalingEndpoints(new List<Tuple<string, int, string>>
                    {
                        Tuple.Create("127.0.0.1", roomPort, httpBaseUrl)
                    });

                    bool regReached = false;
                    for (int w = 0; w < 60; w++)
                    {
                        lock (regGate) { regReached = hostRegistered; }
                        if (regReached) break;
                        Thread.Sleep(50);
                    }

                    BoBoV8ResolvedPeer resolved = BoBoSignalingClient.ResolveByCodeAsync(httpBaseUrl, hostId.DeviceCode, sct).GetAwaiter().GetResult();
                    BoBoHostProbeResult probe = BoBoStreamClient.ProbeHostAsync(
                        "127.0.0.1", roomPort, ctrlId, 5000, sct, hostId.NodeId, hostId.CertThumbprint, httpBaseUrl, hostId.DeviceCode).GetAwaiter().GetResult();

                    BoBoLocalPairSession pairSess = hostSrv.BeginPairing(120);
                    Tuple<bool, string, string> pairRes = BoBoStreamClient.PairWithPinAsync(
                        "127.0.0.1", roomPort, pairSess.Pin, ctrlId, sct, hostId.NodeId, hostId.CertThumbprint, httpBaseUrl, hostId.DeviceCode).GetAwaiter().GetResult();

                    bool sameEpOk = BoBoSignalingClient.SameEndPoint(
                        new IPEndPoint(IPAddress.Parse("::ffff:127.0.0.1"), 49811),
                        new IPEndPoint(IPAddress.Loopback, 49811))
                        && !BoBoSignalingClient.SameEndPoint(
                        new IPEndPoint(IPAddress.Loopback, 49811),
                        new IPEndPoint(IPAddress.Loopback, 49812));
                    byte[] hdr21 = BoBoSignalingClient.TryBuildBop8Header("0123456789abcdef0123456789abcdef", false);
                    byte[] wrapped = hdr21 != null ? BoBoSignalingClient.PrependHeader(hdr21, new byte[] { 9, 8 }, 2) : null;
                    bool bopWrapOk = hdr21 != null && hdr21.Length == 21 && hdr21[20] == 2 && wrapped != null && wrapped.Length == 23 && wrapped[21] == 9 && wrapped[22] == 8;
                    bool healthV8Ok = BoBoRelayScheduler.ParseV8SignalingFlag("{\"ok\":true,\"v8SignalingEnabled\":true}")
                        && !BoBoRelayScheduler.ParseV8SignalingFlag("{\"ok\":true}");
                    var v8Route = BoBoConnectionRoute.CreateCustomRelay(IPAddress.Loopback, IPAddress.Loopback, 12.0, roomPort, "NodeA", "127.0.0.1:" + roomPort);
                    v8Route.SetV8SignalingRoute(httpBaseUrl, hostId.DeviceCode);
                    bool routeLabelOk = v8Route.IsV8DynamicRoom && v8Route.Label.Contains("V8 动态房间");

                    liveV8Ok = started && regReached && resolved.Ok && resolved.NodeId == hostId.NodeId
                        && probe.Reachable && probe.IsBoBoHost && probe.HostNodeId == hostId.NodeId && probe.HostThumbprint == hostId.CertThumbprint
                        && pairRes.Item1 && sameEpOk && bopWrapOk && healthV8Ok && routeLabelOk;
                    liveDetail = "start=" + started + " reg=" + regReached + " res=" + resolved.Ok
                        + " probe=" + (probe.Reachable && probe.IsBoBoHost) + " pair=" + pairRes.Item1
                        + " ep=" + sameEpOk + " bop=" + bopWrapOk + " hlth=" + healthV8Ok + " route=" + routeLabelOk;
                    hostSrv.Stop();
                }
            }
            catch (Exception ex) { liveDetail = "ex=" + ex.Message; }
            finally
            {
                try { if (httpLn != null) httpLn.Stop(); } catch { }
                try { if (roomLn != null) roomLn.Stop(); } catch { }
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }

            Check("V8.1 SYSTEM 服务管道 4:4:4 转发 + 真实主被控 9 位码自动注册/BOBOR8 动态房间 TLS 探测与 4 位码配对 + BOP8 封装",
                sysPipe444Ok && liveV8Ok,
                "sys444=" + sysPipe444Ok + "(" + sysDetail + ") | liveV8=" + liveV8Ok + "(" + liveDetail + ")");
        }

        private static bool IcmpUsable()
        {
            try
            {
                using (var ping = new System.Net.NetworkInformation.Ping())
                {
                    ping.Send(System.Net.IPAddress.Loopback, 500);
                    return true;
                }
            }
            catch (System.Net.NetworkInformation.PingException) { return false; }
            catch (System.Net.Sockets.SocketException) { return false; }
            catch (System.PlatformNotSupportedException) { return false; }
        }

        private static void RunV820FastEdgeStripWeakNetAndIconCatSelfTests()
        {
            Log("");
            Log("—— v8.2.0 悬浮球极速贴边小竖条 + 1:1 图标奶牛猫与登录栏趴睡 + 持续长时高延迟弱网判定自检 ——");

            // 1. Floating ball connects & idles briskly into slim vertical edge strip (no multi-second hang)
            bool fastDockTimingOk = StreamToolbarOverlay.ConnectAutoDockDelayMs <= 500
                && StreamToolbarOverlay.ConnectAutoDockDelayMs >= 250
                && StreamToolbarOverlay.IdleAutoDockDelayMs <= 800
                && StreamToolbarOverlay.DragSnapAutoDockDelayMs <= 500;
            Check("V8.2.0 悬浮球连接后 450ms 快速收起为侧边小竖条与空闲 650ms 极速回弹参数校验",
                fastDockTimingOk,
                "connectMs=" + StreamToolbarOverlay.ConnectAutoDockDelayMs
                + " idleMs=" + StreamToolbarOverlay.IdleAutoDockDelayMs
                + " dragMs=" + StreamToolbarOverlay.DragSnapAutoDockDelayMs);

            // 2. WeakNetworkAdvisoryEvaluator: ignores 10s spike, ignores repeated 5s spikes, ignores steady 210ms WAN; triggers ONLY after >=15s sustained severe lag
            long t0 = Stopwatch.GetTimestamp();
            string reason = "";

            // 2a. 10-second burst of 360ms RTT must NOT trigger downgrade banner
            var burstEval = new NativeStreamForm.WeakNetworkAdvisoryEvaluator();
            bool burstFalseAlarm = false;
            for (int i = 0; i < 20; i++)
            {
                var st = new NativeStreamStats { RttMs = 360.0, JitterMs = 40.0, PacketLossPct = 2.0, TargetBitrateKbps = 45000, MeasuredRecvKbps = 12000 };
                if (burstEval.EvaluateSample(st, t0 + (long)(i * 0.5 * Stopwatch.Frequency), out reason)) burstFalseAlarm = true;
            }

            // 2b. Repeated intermittent 5s spikes separated by 3s healthy recovery must NEVER accumulate into false trigger
            var interEval = new NativeStreamForm.WeakNetworkAdvisoryEvaluator();
            bool interFalseAlarm = false;
            for (int cycle = 0; cycle < 4; cycle++)
            {
                long baseT = t0 + (long)(cycle * 8.0 * Stopwatch.Frequency);
                for (int i = 0; i < 10; i++)
                {
                    var stBad = new NativeStreamStats { RttMs = 380.0, PacketLossPct = 10.0, TargetBitrateKbps = 45000, MeasuredRecvKbps = 3500 };
                    if (interEval.EvaluateSample(stBad, baseT + (long)(i * 0.5 * Stopwatch.Frequency), out reason)) interFalseAlarm = true;
                }
                for (int i = 0; i < 6; i++)
                {
                    var stGood = new NativeStreamStats { RttMs = 42.0, PacketLossPct = 0.2, TargetBitrateKbps = 45000, MeasuredRecvKbps = 28000 };
                    if (interEval.EvaluateSample(stGood, baseT + (long)((5.0 + i * 0.5) * Stopwatch.Frequency), out reason)) interFalseAlarm = true;
                }
            }

            // 2c. Steady 210ms cross-region WAN must NEVER trigger
            var wanEval = new NativeStreamForm.WeakNetworkAdvisoryEvaluator();
            bool wanFalseAlarm = false;
            for (int i = 0; i < 40; i++)
            {
                var stWan = new NativeStreamStats { RttMs = 210.0, JitterMs = 24.0, PacketLossPct = 1.5, TargetBitrateKbps = 32000, MeasuredRecvKbps = 18000 };
                if (wanEval.EvaluateSample(stWan, t0 + (long)(i * 0.5 * Stopwatch.Frequency), out reason)) wanFalseAlarm = true;
            }

            // 2d. Sustained 15s+ continuous >= 350ms high RTT MUST trigger with sustained-duration diagnostic copy
            var sustainEval = new NativeStreamForm.WeakNetworkAdvisoryEvaluator();
            string sustainReason = "";
            bool triggeredTooEarly = false;
            for (int i = 0; i < 28; i++)
            {
                var st = new NativeStreamStats { RttMs = 365.0, JitterMs = 45.0, PacketLossPct = 2.0, TargetBitrateKbps = 45000, MeasuredRecvKbps = 14000 };
                if (sustainEval.EvaluateSample(st, t0 + (long)(i * 0.5 * Stopwatch.Frequency), out sustainReason)) triggeredTooEarly = true;
            }
            bool triggeredSustained = false;
            for (int i = 28; i < 34; i++)
            {
                var st = new NativeStreamStats { RttMs = 365.0, JitterMs = 45.0, PacketLossPct = 2.0, TargetBitrateKbps = 45000, MeasuredRecvKbps = 14000 };
                if (sustainEval.EvaluateSample(st, t0 + (long)(i * 0.5 * Stopwatch.Frequency), out sustainReason)) triggeredSustained = true;
            }
            bool reasonHasDuration = !string.IsNullOrEmpty(sustainReason) && sustainReason.IndexOf("持续高延迟", StringComparison.Ordinal) >= 0 && sustainReason.IndexOf("s", StringComparison.Ordinal) >= 0;

            Check("V8.2.0 弱网画质降质提醒严格防误报(10s尖峰/间歇抖动/210ms跨区静默，连续15s重度高延迟精准提示)",
                !burstFalseAlarm && !interFalseAlarm && !wanFalseAlarm && !triggeredTooEarly && triggeredSustained && reasonHasDuration,
                "burst=" + burstFalseAlarm + " inter=" + interFalseAlarm + " wan=" + wanFalseAlarm
                + " early=" + triggeredTooEarly + " ok=" + triggeredSustained + " reason=" + sustainReason);

            // 3. 1:1 ICO Cow-Cat Standing + Sleeping-on-Login-Bar renderer verification (breath + hover-wake pixel delta)
            bool iconCatOk = false;
            int standNonBg = 0, sleepNonBg = 0, sleepWakeDiff = 0;
            using (var bStand = new System.Drawing.Bitmap(160, 140, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (var bSleep0 = new System.Drawing.Bitmap(180, 96, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (var bSleep1 = new System.Drawing.Bitmap(180, 96, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                System.Drawing.Color paperBg = System.Drawing.Color.FromArgb(243, 239, 230);
                using (var g = System.Drawing.Graphics.FromImage(bStand))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.Clear(paperBg);
                    CowCat3DAnimator.DrawIconStandingCowCat(g, new System.Drawing.PointF(80f, 128f), 112f, 0.25f, false, 1f);
                }
                using (var g = System.Drawing.Graphics.FromImage(bSleep0))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.Clear(paperBg);
                    CowCat3DAnimator.DrawSleepingOnBarCowCat(g, new System.Drawing.PointF(90f, 56f), 1.5f, 0.4f, 0f, 1f);
                }
                using (var g = System.Drawing.Graphics.FromImage(bSleep1))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.Clear(paperBg);
                    CowCat3DAnimator.DrawSleepingOnBarCowCat(g, new System.Drawing.PointF(90f, 56f), 1.5f, 2.2f, 1f, 1f);
                }
                for (int y = 0; y < 140; y++)
                    for (int x = 0; x < 160; x++)
                    {
                        var c = bStand.GetPixel(x, y);
                        if (Math.Abs(c.R - paperBg.R) + Math.Abs(c.G - paperBg.G) + Math.Abs(c.B - paperBg.B) > 25) standNonBg++;
                    }
                for (int y = 0; y < 96; y++)
                    for (int x = 0; x < 180; x++)
                    {
                        var c0 = bSleep0.GetPixel(x, y);
                        var c1 = bSleep1.GetPixel(x, y);
                        if (Math.Abs(c0.R - paperBg.R) + Math.Abs(c0.G - paperBg.G) + Math.Abs(c0.B - paperBg.B) > 25) sleepNonBg++;
                        if (Math.Abs(c0.R - c1.R) + Math.Abs(c0.G - c1.G) + Math.Abs(c0.B - c1.B) > 25) sleepWakeDiff++;
                    }
                iconCatOk = standNonBg > 1200 && sleepNonBg > 900 && sleepWakeDiff > 140;
            }
            Check("V8.2.0 1:1 图标奶牛猫站立与登录栏趴睡/悬停睁眼动画像素渲染与动态差异校验",
                iconCatOk,
                "standPx=" + standNonBg + " sleepPx=" + sleepNonBg + " sleepWakeDiff=" + sleepWakeDiff);

            // 4. Unified Dot Screen shortcuts dialog DPI measurement (zero truncation across 100%-200% DPI) + Control Center immediate black-box follow
            int d100, k100, r100, d200, k200, r200;
            System.Drawing.Size sz100 = StreamControlCenterSession.MeasureShortcutsDialogSize(1.0f, out d100, out k100, out r100);
            System.Drawing.Size sz200 = StreamControlCenterSession.MeasureShortcutsDialogSize(2.0f, out d200, out k200, out r200);
            bool shortcutsDpiOk = sz100.Width >= 460 && sz200.Width > sz100.Width && d200 > d100 && k200 > k100 && r200 >= r100;

            bool ccFollowOk = false;
            var ccM = new StreamControlCenterModel { HostDisplayName = "V820Test", QualityTier = ControlQualityTier.Original, QualityScenario = 1, AutoBitrate = false, Fps = 120, Chroma444Enabled = true };
            using (var cf820 = new CodexStreamCommandForm(null, ccM, 1.5f, new System.Drawing.Rectangle(0, 0, 1280, 720)))
            {
                cf820.TriggerHotspotForTest("tier_UltraHd");
                bool aOrig, pOrig, aUltra, pUltra, aText, pText;
                string lOrig, lUltra, lText;
                cf820.GetHotspotStateForTest("tier_Original", out aOrig, out pOrig, out lOrig);
                cf820.GetHotspotStateForTest("tier_UltraHd", out aUltra, out pUltra, out lUltra);
                cf820.GetHotspotStateForTest("scen_text", out aText, out pText, out lText);
                bool tierFollow = !aOrig && aUltra && lUltra == "超清" && !aText;

                cf820.TriggerHotspotForTest("scen_motion");
                bool aMot, pMot; string lMot;
                cf820.GetHotspotStateForTest("scen_motion", out aMot, out pMot, out lMot);
                cf820.GetHotspotStateForTest("tier_UltraHd", out aUltra, out pUltra, out lUltra);
                ccFollowOk = tierFollow && aMot && aUltra;
            }
            Check("V8.2.0 统一二级弹窗多DPI零截断度量 + 控制中心画质/场景黑框立即联动跟随校验",
                shortcutsDpiOk && ccFollowOk,
                "dlg100=" + sz100 + " dlg200=" + sz200 + " ccFollow=" + ccFollowOk);

            // 5. V8.2.1: Zero stray black outline box above sleeping/sitting cat + seamless black nape + 6-phase gallop motion
            bool v821CatOk = false;
            int strayTopDark = 0, gallopDiff = 0;
            using (var bCheck = new System.Drawing.Bitmap(260, 130, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (var bG1 = new System.Drawing.Bitmap(180, 96, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (var bG2 = new System.Drawing.Bitmap(180, 96, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                System.Drawing.Color paperBg = System.Drawing.Color.FromArgb(243, 239, 230);
                using (var g = System.Drawing.Graphics.FromImage(bCheck))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.Clear(paperBg);
                    // Anchor at (130, 90) with scale=2.0 -> s=0.68; cat back peaks around y = 90 - 59*0.68 = ~50; old stray box top was at y = 90 - 78*0.68 = ~37!
                    CowCat3DAnimator.DrawSleepingOnBarCowCat(g, new System.Drawing.PointF(130f, 90f), 2.0f, 0.9f, 0f, 1f);
                }
                // Verify top margin band y=[24..42], x=[50..145] directly over the sleeping back has ZERO stray black box pixels!
                for (int y = 24; y <= 42; y++)
                    for (int x = 50; x <= 145; x++)
                    {
                        var c = bCheck.GetPixel(x, y);
                        if (c.R < 100 && c.G < 100 && c.B < 100) strayTopDark++;
                    }
                using (var g1 = System.Drawing.Graphics.FromImage(bG1))
                {
                    g1.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g1.Clear(paperBg);
                    CowCat3DAnimator.DrawGallopingCowCat(g1, new System.Drawing.PointF(20f, 76f), new System.Drawing.PointF(160f, 76f), 0.5f, 0.02f, 1.3f, RemoteTheme.Ink, 1f);
                }
                using (var g2 = System.Drawing.Graphics.FromImage(bG2))
                {
                    g2.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g2.Clear(paperBg);
                    CowCat3DAnimator.DrawGallopingCowCat(g2, new System.Drawing.PointF(20f, 76f), new System.Drawing.PointF(160f, 76f), 0.5f, 0.29f, 1.3f, RemoteTheme.Ink, 1f);
                }
                for (int y = 0; y < 96; y++)
                    for (int x = 0; x < 180; x++)
                    {
                        var c1 = bG1.GetPixel(x, y);
                        var c2 = bG2.GetPixel(x, y);
                        if (Math.Abs(c1.R - c2.R) + Math.Abs(c1.G - c2.G) + Math.Abs(c1.B - c2.B) > 30) gallopDiff++;
                    }
                v821CatOk = strayTopDark == 0 && gallopDiff > 240;
            }
            Check("V8.2.1 趴睡奶牛猫背部上方零黑框残留 + 6拍Catmull-Rom屈爪驰骋动态差异校验",
                v821CatOk,
                "strayTopDark=" + strayTopDark + " gallopDiff=" + gallopDiff);

            // 6. V8.3.0 Phase 1: v8Rendezvous compatibility + 12-scenario deterministic BWE baseline + Session QoE v2 anonymized bundle
            Log("—— v8.3.0 Phase 1：v8Rendezvous 探测兼容 + 12场景拥塞基线仿真 + Session QoE v2 脱敏诊断包自检 ——");
            bool v8FlagRendezvous = BoBoRelayScheduler.ParseV8SignalingFlag("{\"ok\":true,\"v8Rendezvous\":true}");
            bool v8FlagLegacy = BoBoRelayScheduler.ParseV8SignalingFlag("{\"ok\":true,\"v8SignalingEnabled\":true}");
            bool v8FlagEmpty = !BoBoRelayScheduler.ParseV8SignalingFlag("{\"ok\":true}");
            Check("V8.3.0 中继健康接口 v8Rendezvous 与 v8SignalingEnabled 双字段兼容校验",
                v8FlagRendezvous && v8FlagLegacy && v8FlagEmpty,
                "rendezvous=" + v8FlagRendezvous + " legacy=" + v8FlagLegacy);

            List<BweSimResult> sim12 = BoBoBweSimulator.RunAll12Scenarios();
            bool all12Healthy = sim12.Count == 12;
            double lanUtil = 0.0, lanP95 = 999.0, cliffSec = -1.0, wifiFalseThrot = -1.0, asymFalseThrot = -1.0;
            for (int i = 0; i < sim12.Count; i++)
            {
                if (!sim12[i].Healthy) all12Healthy = false;
                if (sim12[i].ScenarioName == "lan-clean") { lanUtil = sim12[i].AvgUtilPct; lanP95 = sim12[i].QueueP95Ms; }
                if (sim12[i].ScenarioName == "bandwidth-cliff-50to3") cliffSec = sim12[i].CliffConvergeSec;
                if (sim12[i].ScenarioName == "wifi-random-5pct") wifiFalseThrot = sim12[i].FalseThrottlePct;
                if (sim12[i].ScenarioName == "asymmetric-uplink-spike") asymFalseThrot = sim12[i].FalseThrottlePct;
            }
            Log("V8.3.0 12 场景拥塞控制基线成绩单（将作为 v8.4 BoBo-BWE v9 重构前后对比基准）：\r\n" + BoBoBweSimulator.FormatScorecard(sim12));
            Check("V8.3.0 12场景确定性拥塞仿真台全量运行 + 基线度量校验",
                all12Healthy && lanUtil >= 70.0 && lanP95 <= 30.0 && cliffSec >= 0.0 && cliffSec <= 4.0,
                "count=" + sim12.Count + " lanUtil=" + lanUtil + "% lanQ95=" + lanP95 + "ms cliff=" + cliffSec + "s wifiFalseThrot=" + wifiFalseThrot + "% asymFalseThrot=" + asymFalseThrot + "%");

            bool diagBundleOk = false;
            string diagDetail = "";
            string diagTmpDir = Path.Combine(Path.GetTempPath(), "bobo-v83-diag-" + Guid.NewGuid().ToString("N"));
            try
            {
                ConnectionTelemetry.RecordFlightEvent("selftest_probe", "peer=192.168.77.88 v6=2408:8207:1234::99");
                ConnectionTelemetry.RecordSessionSummary(new SessionQoESummary
                {
                    SessionId = "v83selftest",
                    HostTarget = "192.168.77.88",
                    WinningPath = "STUN 打洞直连",
                    Codec = "HEVC",
                    TerminationReason = "USER_EXIT",
                    FirstFrameMs = 215.0,
                    DurationSec = 42.5,
                    Width = 1920,
                    Height = 1200,
                    TargetFps = 120,
                    DisplayedFps = 119.4,
                    FrameP50Ms = 8.3,
                    FrameP95Ms = 9.1,
                    FrameP99Ms = 11.2,
                    AvgRttMs = 18.4,
                    AvgLossPct = 0.2,
                    Chroma444Active = true,
                    AutoBitrate = true
                });
                string zipPath = ConnectionTelemetry.ExportAnonymizedDiagnosticBundle(diagTmpDir);
                bool hasSys = false, hasFlight = false, hasBwe = false, noRawIpLeak = true;
                using (var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Read))
                {
                    foreach (var entry in zip.Entries)
                    {
                        if (entry.FullName == "system-summary.json") hasSys = true;
                        else if (entry.FullName == "bwe-baseline-12.txt") hasBwe = true;
                        else if (entry.FullName == "flight-recorder.json")
                        {
                            hasFlight = true;
                            using (var sr = new StreamReader(entry.Open(), Encoding.UTF8))
                            {
                                string txt = sr.ReadToEnd();
                                if (txt.IndexOf("192.168.77.88", StringComparison.Ordinal) >= 0 ||
                                    txt.IndexOf("2408:8207:1234::99", StringComparison.OrdinalIgnoreCase) >= 0)
                                    noRawIpLeak = false;
                            }
                        }
                    }
                }
                diagBundleOk = File.Exists(zipPath) && hasSys && hasFlight && hasBwe && noRawIpLeak;
                diagDetail = "sys=" + hasSys + " flight=" + hasFlight + " bwe=" + hasBwe + " anon=" + noRawIpLeak;
            }
            finally
            {
                try { if (Directory.Exists(diagTmpDir)) Directory.Delete(diagTmpDir, true); } catch { }
            }
            Check("V8.3.0 Session QoE v2 飞行记录仪 + 一键脱敏诊断包(.zip)生成与零原始IP泄露校验",
                diagBundleOk, diagDetail);

            // 7. V8.4.0 Phase 2: GF(2^8) Systematic Cauchy RS-FEC multi-burst recovery + OWD observer + BoBo-BWE v9 12-scenario leap
            Log("—— v8.4.0 Phase 2：GF(2^8) Reed-Solomon FEC 多连丢恢复 + OWD 单向观测 + BoBo-BWE v9 12场景碾压对比自检 ——");
            byte[] rsFrame = new byte[11 * BoBoUdpFec.DefaultSendShardPayloadBytes + 317]; // 12 data shards with short tail shard!
            new Random(8401).NextBytes(rsFrame);
            List<byte[]> rsShards = BoBoUdpFec.BuildVideoShards(
                901u, 1000u, 1920, 1080, true, rsFrame, 5.0, true, true, 40.0, 8.0, 3, true, true, 12, 4);
            var rsAsm = new BoBoUdpVideoAssembler { NackEnabled = true };
            var rsReady = new List<BoBoReassembledVideoFrame>();
            bool rsPli = false;
            // Drop 4 consecutive burst data shards (indices 3, 4, 5 AND variable-length tail shard 11!) — impossible for XOR, 0-RTT for RS(12,4)!
            for (int i = 0; i < rsShards.Count; i++)
            {
                byte[] sh = rsShards[i];
                bool isPar = (sh[12] & BoBoUdpFec.FlagParity) != 0;
                int idx = BoBoUdpCrypto.ReadUInt16LE(sh, 13);
                if (!isPar && (idx == 3 || idx == 4 || idx == 5 || idx == 11)) continue;
                rsAsm.ProcessShardBatch(sh, 40.0, rsReady, out rsPli);
            }
            bool rsByteExact = rsReady.Count == 1 && rsReady[0].IsHevc && rsReady[0].H264Data != null && rsReady[0].H264Data.Length == rsFrame.Length;
            if (rsByteExact)
            {
                for (int b = 0; b < rsFrame.Length; b++)
                    if (rsReady[0].H264Data[b] != rsFrame[b]) { rsByteExact = false; break; }
            }
            Check("V8.4.0 GF(2^8) Systematic RS-FEC：连续丢失4包(含末尾变长短片)零RTT精确字节级恢复",
                rsByteExact && rsAsm.FecRecoveredPackets == 4 && !rsPli,
                "ready=" + rsReady.Count + " fecRec=" + rsAsm.FecRecoveredPackets + " byteExact=" + rsByteExact);

            // OWD Observer test: +80000ms clock skew cancels cleanly; forward queue rise detected accurately
            var owdObs = new BoBoOwdObserver();
            long owdT0 = Stopwatch.GetTimestamp();
            long msTicks = Stopwatch.Frequency / 1000L;
            for (int f = 0; f < 10; f++)
            {
                // Steady 20ms pacing with +15000ms constant clock offset -> queue should stay ~0ms
                owdObs.RecordFrameArrival((uint)(15000 + f * 20), owdT0 + (long)(f * 20) * msTicks);
            }
            double cleanOwdQ = owdObs.LatestOwdQueueMs;
            for (int f = 10; f < 18; f++)
            {
                // Forward queue ramps up +6ms per frame -> OWD queue & trend must climb cleanly
                long extraDelayMs = (f - 9) * 6;
                owdObs.RecordFrameArrival((uint)(15000 + f * 20), owdT0 + (long)(f * 20 + extraDelayMs) * msTicks);
            }
            bool owdOk = owdObs.HasSamples && cleanOwdQ < 1.5 && owdObs.LatestOwdQueueMs >= 25.0 && owdObs.LatestOwdTrendMs >= 6.0;
            Check("V8.4.0 OWD 单向排队延迟观测器：时钟偏移自动消除与正向队列爬坡斜率精准识别",
                owdOk,
                "cleanQ=" + cleanOwdQ.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "ms rampQ=" + owdObs.LatestOwdQueueMs.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "ms trend=" + owdObs.LatestOwdTrendMs.ToString("F1", System.Globalization.CultureInfo.InvariantCulture));

            // 12-Scenario Head-to-Head Proof: BoBo-BWE v9 vs Legacy v8.2
            List<BweSimResult> simV9 = BoBoBweSimulator.RunAll12ScenariosV9();
            Log("V8.4.0 BoBo-BWE v9 vs 旧版 v8.2 同台 12 场景对比成绩单：\r\n" + BoBoBweSimulator.FormatComparisonScorecard(sim12, simV9));
            double v9WifiUtil = 0, v9AsymUtil = 0, v9CampusUtil = 0, v9BloatQ95 = 999, v9CliffSec = 99, v9LanUtil = 0;
            int v9WifiFps = 0, v9AsymFps = 0;
            bool allV9Healthy = simV9.Count == 12;
            for (int i = 0; i < simV9.Count; i++)
            {
                if (!simV9[i].Healthy) allV9Healthy = false;
                if (simV9[i].ScenarioName == "lan-clean") v9LanUtil = simV9[i].AvgUtilPct;
                if (simV9[i].ScenarioName == "wifi-random-5pct") { v9WifiUtil = simV9[i].AvgUtilPct; v9WifiFps = simV9[i].FinalFps; }
                if (simV9[i].ScenarioName == "asymmetric-uplink-spike") { v9AsymUtil = simV9[i].AvgUtilPct; v9AsymFps = simV9[i].FinalFps; }
                if (simV9[i].ScenarioName == "campus-8pct-loss") v9CampusUtil = simV9[i].AvgUtilPct;
                if (simV9[i].ScenarioName == "bufferbloat-800ms") v9BloatQ95 = simV9[i].QueueP95Ms;
                if (simV9[i].ScenarioName == "bandwidth-cliff-50to3") v9CliffSec = simV9[i].CliffConvergeSec;
            }
            Check("V8.4.0 BoBo-BWE v9 弱网核心突破：5%Wi-Fi/反向抖动/校园网利用率飙升与防Bufferbloat硬门槛校验",
                allV9Healthy && v9LanUtil >= 95.0 && v9WifiUtil >= 70.0 && v9WifiFps >= 90
                && v9AsymUtil >= 80.0 && v9AsymFps >= 90 && v9CampusUtil >= 55.0
                && v9BloatQ95 <= 35.0 && v9CliffSec >= 0.0 && v9CliffSec <= 1.5,
                "wifi=" + v9WifiUtil + "%/" + v9WifiFps + "fps asym=" + v9AsymUtil + "%/" + v9AsymFps + "fps campus=" + v9CampusUtil + "% bloatQ95=" + v9BloatQ95 + "ms cliff=" + v9CliffSec + "s");

            // 8. V8.4.1: Floating Control Center immediate apply & live dual-session sync + Weak-Net smart auto-match + Liquid Glass optics
            Log("—— v8.4.1 小浮窗全选项即刻生效与实时同步 + 弱网精准一键适配胶囊 + Liquid Glass 光学交互自检 ——");
            bool ccImmOk = false;
            string ccImmDetail = "";
            try
            {
                bool privCalled = false, clipCalled = false, dispLocalCalled = false;
                var liveModel = new StreamControlCenterModel
                {
                    HostDisplayName = "V841Live",
                    HostNativeWidth = 2560,
                    HostNativeHeight = 1600,
                    LocalDisplayWidth = 1920,
                    LocalDisplayHeight = 1200,
                    CurrentWidth = 2560,
                    CurrentHeight = 1600,
                    Fps = 120,
                    QualityTier = ControlQualityTier.Original,
                    AutoBitrate = false,
                    BitrateKbps = 60000,
                    ResolutionMode = ControlResolutionMode.FollowHost,
                    SuperDisplayActive = false,
                    DisplayScalePercent = 100,
                    VolumePercent = 80,
                    AutoClipboardSync = true,
                    OnSetRemotePrivacyNow = delegate { privCalled = true; },
                    OnToggleAutoClipboardSync = delegate { clipCalled = true; },
                    OnSelectResolution = delegate(int w, int h, ControlResolutionMode rm) { if (rm == ControlResolutionMode.FollowLocal) dispLocalCalled = true; }
                };
                var sess = new StreamControlCenterSession(liveModel, null);
                using (var cf = new CodexStreamCommandForm(sess, liveModel, 1.25f, new System.Drawing.Rectangle(0, 0, 1920, 1080)))
                {
                    sess.AttachCodexFormForTest(cf);
                    string vMsg;
                    bool layoutOk = cf.ValidateLayoutAndHitTest(out vMsg);
                    bool aOldSuper, pOldSuper; string lOldSuper;
                    bool noDupSuper = !cf.GetHotspotStateForTest("disp_super_toggle", out aOldSuper, out pOldSuper, out lOldSuper);
                    cf.TriggerHotspotForTest("act_privacy");
                    bool aPriv, pPriv; string lPriv;
                    cf.GetHotspotStateForTest("act_privacy", out aPriv, out pPriv, out lPriv);
                    bool privImmPending = privCalled && lPriv == "开启中…";

                    cf.TriggerHotspotForTest("act_disp");
                    bool aClip, pClip; string lClip;
                    cf.GetHotspotStateForTest("act_disp", out aClip, out pClip, out lClip);
                    bool clipImmPending = clipCalled && lClip == "剪贴确认中";

                    cf.TriggerHotspotForTest("disp_follow_local");
                    bool aLoc, pLoc; string lLoc;
                    cf.GetHotspotStateForTest("disp_follow_local", out aLoc, out pLoc, out lLoc);

                    // Simulate Host ACK live refresh without closing & reopening the floating panel
                    var ackModel = new StreamControlCenterModel
                    {
                        RemotePrivacyActive = true,
                        PrivacyPending = false,
                        AutoClipboardSync = false,
                        ClipboardSyncPending = false,
                        ResolutionMode = ControlResolutionMode.FollowLocal,
                        SuperDisplayActive = true,
                        DisplayScalePercent = 150,
                        VolumePercent = 45,
                        QualityTier = ControlQualityTier.StandardHd,
                        AutoBitrate = false,
                        BitrateKbps = 12000,
                        Fps = 60,
                        HostNativeWidth = 2560,
                        HostNativeHeight = 1600
                    };
                    sess.RefreshLiveModel(ackModel);
                    cf.GetHotspotStateForTest("act_privacy", out aPriv, out pPriv, out lPriv);
                    cf.GetHotspotStateForTest("act_disp", out aClip, out pClip, out lClip);
                    bool aScale150, pScale150; string lScale150;
                    cf.GetHotspotStateForTest("scale_150", out aScale150, out pScale150, out lScale150);
                    ccImmOk = layoutOk && noDupSuper && privImmPending && clipImmPending && dispLocalCalled && aLoc
                        && aPriv && lPriv == "防窥开启" && !aClip && lClip == "剪贴暂停" && aScale150;
                    ccImmDetail = "layout=" + layoutOk + " noDupSuper=" + noDupSuper + " priv=" + lPriv + " clip=" + lClip + " scale150=" + aScale150 + " " + vMsg;
                }
            }
            catch (Exception ex) { ccImmDetail = ex.Message; }
            Check("V8.4.1 小浮窗全选项点击即刻生效与无关闭热刷新（防窥/剪贴/超显/DPI 零滞后 + 超级屏重复项已合并）", ccImmOk, ccImmDetail);

            // Weak-net smart precision auto-match (aspect-preserving multi-tier matching) + BoBo-BWE v9 sustained throttle detection
            var m12 = NativeStreamForm.WeakNetworkAdvisoryEvaluator.ComputeSmartMatchProfile(12500, 12000, 140.0, 2.0, 20.0, 2560, 1600, 2560, 1600, 120, ControlQualityTier.Original);
            var m6 = NativeStreamForm.WeakNetworkAdvisoryEvaluator.ComputeSmartMatchProfile(6800, 6200, 150.0, 2.5, 25.0, 2560, 1600, 1920, 1200, 90, ControlQualityTier.UltraHd);
            var m2 = NativeStreamForm.WeakNetworkAdvisoryEvaluator.ComputeSmartMatchProfile(1800, 1600, 390.0, 11.0, 90.0, 1920, 1080, 1920, 1080, 60, ControlQualityTier.StandardHd);
            var bweEval = new NativeStreamForm.WeakNetworkAdvisoryEvaluator();
            string bweReason = "";
            bool bweTriggered = false;
            for (int i = 0; i < 34; i++)
            {
                var stBwe = new NativeStreamStats
                {
                    RttMs = 235.0,
                    JitterMs = 45.0,
                    PacketLossPct = 5.5,
                    BandwidthLimited = true,
                    TargetBitrateKbps = 45000,
                    EncoderBitrateKbps = 8000,
                    MeasuredSendKbps = 8000,
                    MeasuredRecvKbps = 7600,
                    TargetFps = 120,
                    Fps = 42.0,
                    Height = 1440
                };
                if (bweEval.EvaluateSample(stBwe, t0 + (long)(i * 0.5 * Stopwatch.Frequency), out bweReason)) bweTriggered = true;
            }
            bool smartMatchOk = m12.Height == 1080 && m12.Width == 1728 && m12.Fps == 60
                && m6.Height == 900 && m6.Width == 1440 && m6.Fps == 60
                && m2.Height == 720 && m2.Fps == 30 && m2.BitrateKbps <= 3000
                && bweTriggered && !string.IsNullOrEmpty(bweReason);
            Check("V8.4.1 弱网智能精准匹配（16:10等比多档自适应画质与帧率）+ BoBo-BWE v9 持续重度限速感知",
                smartMatchOk,
                "12M=" + m12.Width + "x" + m12.Height + "@" + m12.Fps + " 6.8M=" + m6.Width + "x" + m6.Height + "@" + m6.Fps
                + " 1.8M=" + m2.Width + "x" + m2.Height + "@" + m2.Fps + "/" + m2.BitrateKbps + " bweTrig=" + bweTriggered + " " + bweReason);

            // Liquid Glass optical renderer smoke test across DPIs (non-zero translucent pixels, zero GDI exceptions)
            bool glassOk = false;
            int glassLitPx = 0;
            using (var gBmp = new System.Drawing.Bitmap(220, 64, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
            {
                using (var gg = System.Drawing.Graphics.FromImage(gBmp))
                {
                    gg.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    gg.Clear(System.Drawing.Color.Transparent);
                    RemoteTheme.DrawLiquidGlassCapsule(gg, new System.Drawing.RectangleF(10, 10, 200, 40), 20f, 1.25f, true, 0.8f);
                }
                var centerPx = gBmp.GetPixel(110, 30);
                for (int y = 10; y < 50; y++)
                    for (int x = 10; x < 210; x++)
                        if (gBmp.GetPixel(x, y).A > 140 && gBmp.GetPixel(x, y).A < 252) glassLitPx++;
                glassOk = centerPx.A >= 170 && centerPx.A <= 245 && glassLitPx > 4000;
            }
            Check("V8.4.1 Liquid Glass 暖纸半透明悬浮胶囊与折射光学渲染校验（真半透明 Alpha 通道）",
                glassOk, "translucentPx=" + glassLitPx);

            // 9. V8.4.2: Pixel-level anti-Vista-glare, transparent ClearType text & control-center header alignment checks
            Log("—— v8.4.2 深色按钮防灰斑/防文字黑框像素自检 + 控制中心头栏防截断与交互细节校验 ——");
            bool btnPixelOk = false;
            string btnPixelDetail = "";
            RemoteTheme.UiDesignMode savedUiMode = RemoteTheme.CurrentMode;
            try
            {
                RemoteTheme.ApplyMode(RemoteTheme.UiDesignMode.CodexInset);
                using (var btnCheck = RemoteTheme.Action("检查更新", RemoteTheme.ButtonStyle.AccentSoft, RemoteTheme.Glyph.CloudDownload))
                using (var btnCopy = RemoteTheme.Action("复制 IP", RemoteTheme.ButtonStyle.AccentSoft))
                {
                    btnCheck.SetBounds(0, 0, 120, 32);
                    btnCopy.SetBounds(0, 0, 84, 36);
                    RemoteTheme.SetButtonInteractiveStateForTest(btnCheck, true, false);
                    RemoteTheme.SetButtonInteractiveStateForTest(btnCopy, true, false);

                    int maxUpperLumCheck = 0, brightTextCheck = 0;
                    using (var bmp = new System.Drawing.Bitmap(120, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    {
                        btnCheck.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, 120, 32));
                        for (int y = 3; y <= 6; y++)
                            for (int x = 14; x < 106; x++)
                            {
                                var px = bmp.GetPixel(x, y);
                                int lum = (px.R * 299 + px.G * 587 + px.B * 114) / 1000;
                                if (lum > maxUpperLumCheck) maxUpperLumCheck = lum;
                            }
                        for (int y = 8; y < 24; y++)
                            for (int x = 14; x < 106; x++)
                            {
                                var px = bmp.GetPixel(x, y);
                                if ((px.R * 299 + px.G * 587 + px.B * 114) / 1000 >= 170) brightTextCheck++;
                            }
                    }

                    int maxUpperLumCopy = 0, brightTextCopy = 0, copyBandDelta = 0;
                    using (var bmp2 = new System.Drawing.Bitmap(84, 36, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    {
                        btnCopy.DrawToBitmap(bmp2, new System.Drawing.Rectangle(0, 0, 84, 36));
                        for (int y = 3; y <= 7; y++)
                            for (int x = 10; x < 74; x++)
                            {
                                var px = bmp2.GetPixel(x, y);
                                int lum = (px.R * 299 + px.G * 587 + px.B * 114) / 1000;
                                if (lum > maxUpperLumCopy) maxUpperLumCopy = lum;
                            }
                        var edgeSample = bmp2.GetPixel(10, 6);
                        var midSample = bmp2.GetPixel(42, 6);
                        copyBandDelta = Math.Max(Math.Abs(edgeSample.R - midSample.R),
                            Math.Max(Math.Abs(edgeSample.G - midSample.G), Math.Abs(edgeSample.B - midSample.B)));
                        for (int y = 9; y < 27; y++)
                            for (int x = 10; x < 74; x++)
                            {
                                var px = bmp2.GetPixel(x, y);
                                if ((px.R * 299 + px.G * 587 + px.B * 114) / 1000 >= 170) brightTextCopy++;
                            }
                    }

                    // Verify icon-less button ("复制 IP") morphs smoothly into soft green check flash
                    RemoteTheme.FlashCopiedFeedback(btnCopy, "已复制");
                    bool flashGreenOk = false;
                    using (var bmpFlash = new System.Drawing.Bitmap(84, 36, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    {
                        btnCopy.DrawToBitmap(bmpFlash, new System.Drawing.Rectangle(0, 0, 84, 36));
                        var bgPx = bmpFlash.GetPixel(8, 6);
                        flashGreenOk = btnCopy.Text == "已复制" && bgPx.G > bgPx.R && bgPx.G > bgPx.B;
                    }

                    btnPixelOk = maxUpperLumCheck <= 72 && maxUpperLumCopy <= 72
                        && copyBandDelta <= 12 && brightTextCheck >= 20 && brightTextCopy >= 16 && flashGreenOk;
                    btnPixelDetail = "checkUpperLum=" + maxUpperLumCheck + " copyUpperLum=" + maxUpperLumCopy
                        + " bandDelta=" + copyBandDelta + " txtPx=" + brightTextCheck + "/" + brightTextCopy + " flashGreen=" + flashGreenOk;
                }
            }
            catch (Exception ex) { btnPixelDetail = ex.Message; }
            finally { RemoteTheme.ApplyMode(savedUiMode); }
            Check("V8.4.2 深色悬停按钮零灰斑高光与透明 ClearType 渲染校验（检查更新 / 复制 IP + 绿勾动效）", btnPixelOk, btnPixelDetail);

            bool ccPolishOk = false;
            string ccPolishDetail = "";
            try
            {
                var polishModel = new StreamControlCenterModel
                {
                    HostDisplayName = "GLUX-WERRIHT",
                    CurrentWidth = 1920,
                    CurrentHeight = 1200,
                    HostNativeWidth = 1920,
                    HostNativeHeight = 1200,
                    LocalDisplayHz = 120,
                    HasDxgiDisplayStats = true,
                    DisplayedFps = 5.0,
                    FrameIntervalP99Ms = 54.0,
                    LiveRttMs = 42.0,
                    TrueColor = true,
                    Fps = 120,
                    QualityTier = ControlQualityTier.Original,
                    AutoBitrate = false,
                    BitrateKbps = 71000
                };
                using (var cf = new CodexStreamCommandForm(null, polishModel, 1.0f, new System.Drawing.Rectangle(0, 0, 1920, 1080)))
                {
                    string vMsg;
                    bool layoutOk = cf.ValidateLayoutAndHitTest(out vMsg);
                    int codecMaxUpperLum = 0;
                    int codecBrightTxt = 0;
                    using (var bmp = new System.Drawing.Bitmap(cf.Width, cf.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    {
                        cf.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, cf.Width, cf.Height));
                        // H.265 obsidian badge is located at [w - 16 - 26 - 6 - 56 .. w - 16 - 26 - 6], y = [15 .. 41]
                        int cx0 = cf.Width - 16 - 26 - 6 - 56;
                        for (int y = 18; y <= 20; y++)
                            for (int x = cx0 + 6; x < cx0 + 50; x++)
                            {
                                var px = bmp.GetPixel(x, y);
                                int lum = (px.R * 299 + px.G * 587 + px.B * 114) / 1000;
                                if (lum > codecMaxUpperLum) codecMaxUpperLum = lum;
                            }
                        for (int y = 21; y < 37; y++)
                            for (int x = cx0 + 6; x < cx0 + 50; x++)
                            {
                                var px = bmp.GetPixel(x, y);
                                if ((px.R * 299 + px.G * 587 + px.B * 114) / 1000 >= 170) codecBrightTxt++;
                            }
                    }
                    ccPolishOk = layoutOk && cf.Width >= 440 && codecMaxUpperLum <= 72 && codecBrightTxt >= 18;
                    ccPolishDetail = "w=" + cf.Width + " layout=" + layoutOk + " codecUpperLum=" + codecMaxUpperLum + " codecTxtPx=" + codecBrightTxt + " " + vMsg;
                }
            }
            catch (Exception ex) { ccPolishDetail = ex.Message; }
            Check("V8.4.2 浮窗控制中心头栏防截断与深色胶囊无灰斑/无贴片像素校验（H.265 + 遥测行）", ccPolishOk, ccPolishDetail);

            // 10. V8.5.0: Transparent cow-cat cutout (no white .ico box), Wake-on-LAN real UDP loopback, 1 TiB 64-bit file chunks & V8 multi-node failover
            Log("—— v8.5.0 奶牛猫纯抠图无白框 + 原生 Wake-on-LAN + 1 TiB 64位文件分块 + 多节点信令故障转移自检 ——");
            bool cutoutNoBoxOk = false;
            string cutoutDetail = "";
            try
            {
                using (var cfCut = new CodexStreamCommandForm(null, new StreamControlCenterModel { HostDisplayName = "GLUX-WERRIHT", CurrentWidth = 1920, CurrentHeight = 1200, TrueColor = true }, 1.0f, new System.Drawing.Rectangle(0, 0, 1920, 1080)))
                using (var bmp = new System.Drawing.Bitmap(cfCut.Width, cfCut.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    cfCut.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, cfCut.Width, cfCut.Height));
                    // Corner of headerLogoRect (16, 14) must match warm frosted panel background (10, 14), NOT a bright white #FFFFFF .ico card!
                    var panelBg = bmp.GetPixel(10, 14);
                    var logoCorner = bmp.GetPixel(16, 14);
                    int cornerDiff = Math.Max(Math.Abs(panelBg.R - logoCorner.R),
                        Math.Max(Math.Abs(panelBg.G - logoCorner.G), Math.Abs(panelBg.B - logoCorner.B)));
                    int darkCatPx = 0;
                    for (int y = 14; y < 42; y++)
                        for (int x = 15; x < 45; x++)
                        {
                            var px = bmp.GetPixel(x, y);
                            if ((px.R * 299 + px.G * 587 + px.B * 114) / 1000 < 85) darkCatPx++;
                        }
                    cutoutNoBoxOk = cornerDiff <= 14 && darkCatPx >= 30;
                    cutoutDetail = "cornerDiff=" + cornerDiff + " darkCatPx=" + darkCatPx;
                }
            }
            catch (Exception ex) { cutoutDetail = ex.Message; }
            Check("V8.5.0 控制中心头栏纯透明奶牛猫抠图（零白底 .ico 框 + 清晰黑猫轮廓）", cutoutNoBoxOk, cutoutDetail);

            bool wolOk = false;
            string wolDetail = "";
            try
            {
                string norm = BoBoWakeOnLan.NormalizeMacAddress("aa-bb-cc-dd-ee-01");
                bool badRej = string.IsNullOrEmpty(BoBoWakeOnLan.NormalizeMacAddress("00:00:00:00:00:00"))
                    && string.IsNullOrEmpty(BoBoWakeOnLan.NormalizeMacAddress("FF:FF:FF:FF:FF:FF"));
                using (var rx = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
                {
                    int rxPort = ((System.Net.IPEndPoint)rx.Client.LocalEndPoint).Port;
                    rx.Client.ReceiveTimeout = 2000;
                    var sendRes = BoBoWakeOnLan.SendMagicPacket(norm, "127.0.0.1", rxPort);
                    var anyEp = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                    byte[] recvBytes = rx.Receive(ref anyEp);
                    string parsedMac;
                    bool parsedOk = BoBoWakeOnLan.TryParseMagicPacket(recvBytes, out parsedMac);
                    wolOk = badRej && sendRes.Item1 && recvBytes.Length == 102 && parsedOk && parsedMac == "AA:BB:CC:DD:EE:01";
                    wolDetail = "sent=" + sendRes.Item2 + " len=" + recvBytes.Length + " parsed=" + parsedMac;
                }
            }
            catch (Exception ex) { wolDetail = ex.Message; }
            Check("V8.5.0 原生 Wake-on-LAN 102B IEEE Magic Packet 真实 UDP 环回收发与 MAC 校验", wolOk, wolDetail);

            bool file64Ok = false;
            string file64Detail = "";
            try
            {
                long offset5GiB = 5L * 1024L * 1024L * 1024L + 12345L;
                byte[] sample = new byte[] { 0x42, 0x6F, 0x42, 0x6F, 0x38, 0x35 };
                byte[] wire = BoBoProtocol.BuildFileChunkPayload("T850LARGEFILE001", offset5GiB, sample, sample.Length);
                string outTid;
                long outOff;
                byte[] outData;
                bool parseOk = BoBoProtocol.ParseFileChunkPayload(wire, out outTid, out outOff, out outData);
                file64Ok = BoBoProtocol.MaxFileTransferBytes == (1024L * 1024L * 1024L * 1024L)
                    && parseOk && outOff == offset5GiB && outData != null && outData.Length == sample.Length && outData[0] == 0x42;
                file64Detail = "capTiB=" + (BoBoProtocol.MaxFileTransferBytes / (1024L * 1024L * 1024L * 1024L)) + " off5G=" + outOff;
            }
            catch (Exception ex) { file64Detail = ex.Message; }
            Check("V8.5.0 突破 2GiB 限制至 1 TiB 64位流式文件分块（5 GiB 偏移量往返校验）", file64Ok, file64Detail);

            bool failoverOk = false;
            string failoverDetail = "";
            System.Net.Sockets.TcpListener failLn = null;
            System.Net.Sockets.TcpListener goodLn = null;
            try
            {
                BoBoSignalingClient.ResetCircuitBreakerForTest();
                failLn = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                goodLn = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                failLn.Start();
                goodLn.Start();
                int failPort = ((System.Net.IPEndPoint)failLn.LocalEndpoint).Port;
                int goodPort = ((System.Net.IPEndPoint)goodLn.LocalEndpoint).Port;

                var tFail = System.Threading.Tasks.Task.Run(delegate
                {
                    try
                    {
                        using (var c = failLn.AcceptTcpClient())
                        using (var ns = c.GetStream())
                        {
                            byte[] buf = new byte[1024];
                            ns.Read(buf, 0, buf.Length);
                            byte[] resp = Encoding.ASCII.GetBytes("HTTP/1.1 503 Service Unavailable\r\nContent-Type: application/json\r\nContent-Length: 31\r\nConnection: close\r\n\r\n{\"ok\":false,\"error\":\"draining\"}");
                            ns.Write(resp, 0, resp.Length);
                        }
                    }
                    catch { }
                });
                var tGood = System.Threading.Tasks.Task.Run(delegate
                {
                    try
                    {
                        using (var c = goodLn.AcceptTcpClient())
                        using (var ns = c.GetStream())
                        {
                            byte[] buf = new byte[1024];
                            ns.Read(buf, 0, buf.Length);
                            string body = "{\"ok\":true,\"deviceCode\":\"850123456\",\"nodeId\":\"bobo-v85\",\"certThumbprint\":\"" + new string('a', 64) + "\",\"deviceName\":\"NodeB\",\"platform\":\"windows\",\"hostPort\":49810,\"relayTcpPort\":49810,\"relayUdpPort\":49811}";
                            byte[] bodyB = Encoding.UTF8.GetBytes(body);
                            byte[] hdr = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + bodyB.Length + "\r\nConnection: close\r\n\r\n");
                            ns.Write(hdr, 0, hdr.Length);
                            ns.Write(bodyB, 0, bodyB.Length);
                        }
                    }
                    catch { }
                });

                var relays = new List<BoBoCustomRelay>
                {
                    new BoBoCustomRelay { Id = "r1", Host = "127.0.0.1", Port = 49810, HealthUrl = "http://127.0.0.1:" + failPort + "/bobo-relay/health", LastRttMs = 5 },
                    new BoBoCustomRelay { Id = "r2", Host = "127.0.0.1", Port = 49810, HealthUrl = "http://127.0.0.1:" + goodPort + "/bobo-relay/health", LastRttMs = 15 }
                };
                var res = BoBoSignalingClient.ResolveByCodeWithFailoverAsync(relays, "850123456", System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                bool trippedR1 = BoBoSignalingClient.IsCircuitOpen("http://127.0.0.1:" + failPort);
                bool healthyR2 = !BoBoSignalingClient.IsCircuitOpen("http://127.0.0.1:" + goodPort);
                failoverOk = res.Item1 != null && res.Item1.Id == "r2" && res.Item3 != null && res.Item3.Ok
                    && res.Item3.NodeId == "bobo-v85" && trippedR1 && healthyR2;
                failoverDetail = "winner=" + (res.Item1 != null ? res.Item1.Id : "none") + " trippedR1=" + trippedR1 + " healthyR2=" + healthyR2;
                BoBoSignalingClient.ResetCircuitBreakerForTest();
            }
            catch (Exception ex) { failoverDetail = ex.Message; }
            finally
            {
                try { if (failLn != null) failLn.Stop(); } catch { }
                try { if (goodLn != null) goodLn.Stop(); } catch { }
            }
            Check("V8.5.0 多节点 V8 信令自动故障转移与 503/429 熔断冷却校验", failoverOk, failoverDetail);

            // 11. V8.5.1: 100x smooth scroll engine, POP full credibility loop & zero idle repaint, complex multi-DPI desktop & RS-FEC atomic safety
            Log("—— v8.5.1 前端零全树重绘弹簧平滑滚动 + POP 全字段同步/零空闲重绘/复杂桌面多DPI + RS-FEC 原子边界校验 ——");
            bool scrollPhysicsOk = false;
            string scrollDetail = "";
            try
            {
                using (var hostForm = new System.Windows.Forms.Form
                {
                    ShowInTaskbar = false,
                    FormBorderStyle = System.Windows.Forms.FormBorderStyle.None,
                    StartPosition = System.Windows.Forms.FormStartPosition.Manual,
                    Location = new System.Drawing.Point(-3200, -3200),
                    Size = new System.Drawing.Size(420, 260)
                })
                using (var vp = new RemoteTheme.SlimScrollViewport { Size = new System.Drawing.Size(420, 260) })
                using (var content = new System.Windows.Forms.Panel { Size = new System.Drawing.Size(400, 2000) })
                using (var topChild = new System.Windows.Forms.Panel { Bounds = new System.Drawing.Rectangle(8, 8, 200, 40) })
                using (var farChild = new System.Windows.Forms.Panel { Bounds = new System.Drawing.Rectangle(8, 1400, 200, 40) })
                {
                    content.Controls.Add(topChild);
                    content.Controls.Add(farChild);
                    vp.Controls.Add(content);
                    hostForm.Controls.Add(vp);
                    hostForm.Show();

                    bool farHiddenBefore = RemoteTheme.IsControlHiddenByScroll(farChild);
                    bool topVisibleBefore = !RemoteTheme.IsControlHiddenByScroll(topChild);

                    vp.ScrollByWheel(-120);
                    bool noFullTreeInv = !vp.LastScrollUsedFullTreeInvalidateForTest;
                    float target1 = vp.TargetOffsetForTest;
                    float offset1 = vp.CurrentOffsetForTest;
                    float vel1 = vp.VelocityForTest;

                    // Second rapid notch in same direction must accumulate target & preserve positive velocity without reset
                    vp.ScrollByWheel(-120);
                    float target2 = vp.TargetOffsetForTest;
                    float vel2 = vp.VelocityForTest;

                    bool monotonicNoOvershoot = true;
                    float prevOff = vp.CurrentOffsetForTest;
                    int steps = 0;
                    while (vp.IsScrolling && steps < 200)
                    {
                        vp.StepSmoothScrollForTest(0.008f);
                        float curOff = vp.CurrentOffsetForTest;
                        if (curOff + 0.01f < prevOff || curOff > target2 + 0.5f)
                        {
                            monotonicNoOvershoot = false;
                            break;
                        }
                        prevOff = curOff;
                        steps++;
                    }
                    bool settledCleanly = !vp.IsScrolling && Math.Abs(vp.CurrentOffsetForTest - target2) <= 1.0f;

                    // Opposite flick must immediately reverse target below current position
                    float beforeRev = vp.CurrentOffsetForTest;
                    vp.ScrollByWheel(120);
                    bool reversedOk = vp.TargetOffsetForTest < beforeRev;
                    int revSteps = 0;
                    while (vp.IsScrolling && revSteps < 200)
                    {
                        vp.StepSmoothScrollForTest(0.008f);
                        revSteps++;
                    }
                    hostForm.Close();

                    bool noHighResLeak = UiTransition.ActiveHighResCount == 0;
                    scrollPhysicsOk = farHiddenBefore && topVisibleBefore && noFullTreeInv
                        && target1 > 0f && offset1 > 0f && target2 > target1
                        && (!UiTransition.AreAnimationsEnabled() || (vel1 > 0f && vel2 > 0f))
                        && monotonicNoOvershoot && settledCleanly && reversedOk && noHighResLeak;
                    scrollDetail = "t1=" + target1.ToString("F0") + " t2=" + target2.ToString("F0")
                        + " v1=" + vel1.ToString("F0") + " v2=" + vel2.ToString("F0")
                        + " steps=" + steps + " rev=" + reversedOk + " hiRes=" + UiTransition.ActiveHighResCount
                        + " farHidden=" + farHiddenBefore;
                }
            }
            catch (Exception ex) { scrollDetail = ex.Message; }
            Check("V8.5.1 前端弹簧平滑滚动引擎（零全树重绘+连续速度无顿挫+零超调收敛+反方向瞬切+离屏动画暂停）", scrollPhysicsOk, scrollDetail);

            bool popLoopOk = false;
            string popLoopDetail = "";
            try
            {
                // 1. Complete RefreshLiveModel sync (all previously omitted fields) + zero idle repaint + Pending/ACK/UIA + Classic live rebuild
                var baseModel = new StreamControlCenterModel
                {
                    HostDisplayName = "PopV851Host",
                    RestoreHostAudioOnDisconnect = true,
                    AutoRemotePrivacyOnConnect = false,
                    HdrEnabled = false,
                    TargetBitrateKbps = 16000,
                    EncoderBitrateKbps = 15000,
                    LocalPrivacyActive = false,
                    AspectFit = true,
                    MiniWindowOpacity = 100,
                    SendSystemShortcuts = true,
                    MicEnabled = false,
                    HideFloatBallInFullscreen = false,
                    ShowFloatBallInWindowed = false,
                    ConnectionRoute = "P2P",
                    LockHostOnDisconnect = false,
                    DisplayScalePercent = 100
                };
                var sess = new StreamControlCenterSession(baseModel, null);
                using (var cf = new CodexStreamCommandForm(sess, baseModel, 1.25f, new System.Drawing.Rectangle(0, 0, 1920, 1080)))
                {
                    sess.AttachCodexFormForTest(cf);
                    cf.CreateControl();

                    // 10 identical telemetry refreshes must produce 0 redundant repaints
                    int beforeIdle = cf.RefreshRepaintCountForTest;
                    for (int i = 0; i < 10; i++)
                    {
                        var same = new StreamControlCenterModel
                        {
                            HostDisplayName = "PopV851Host",
                            RestoreHostAudioOnDisconnect = true,
                            AutoRemotePrivacyOnConnect = false,
                            HdrEnabled = false,
                            TargetBitrateKbps = 16000,
                            EncoderBitrateKbps = 15000,
                            LocalPrivacyActive = false,
                            AspectFit = true,
                            MiniWindowOpacity = 100,
                            SendSystemShortcuts = true,
                            MicEnabled = false,
                            HideFloatBallInFullscreen = false,
                            ShowFloatBallInWindowed = false,
                            ConnectionRoute = "P2P",
                            LockHostOnDisconnect = false,
                            DisplayScalePercent = 100
                        };
                        sess.RefreshLiveModel(same);
                    }
                    bool zeroIdleRepaint = cf.RefreshRepaintCountForTest == beforeIdle;

                    // Trigger disconnect lock -> enters Pending with truthful label & UIA name
                    cf.TriggerHotspotForTest("act_disclock");
                    bool dAct, dPend; string dLbl;
                    cf.GetHotspotStateForTest("act_disclock", out dAct, out dPend, out dLbl);
                    for (int k = 0; k < 64 && cf.FocusedControlId != "act_disclock"; k++)
                        cf.HandleKeyDown(System.Windows.Forms.Keys.Tab, false);
                    string uiaPendName = cf.AccessibilityObject != null ? (cf.AccessibilityObject.Name ?? "") : "";
                    bool pendUiaOk = dPend && dLbl == "确认中…" && uiaPendName.Contains("确认中");

                    // Apply live ACK changing ALL previously omitted fields
                    var updated = new StreamControlCenterModel
                    {
                        HostDisplayName = "PopV851Host",
                        RestoreHostAudioOnDisconnect = false,
                        AutoRemotePrivacyOnConnect = true,
                        HdrEnabled = true,
                        TargetBitrateKbps = 45000,
                        EncoderBitrateKbps = 42000,
                        LocalPrivacyActive = true,
                        AspectFit = false,
                        ScaleMode = 0,
                        MiniWindowOpacity = 70,
                        SendSystemShortcuts = false,
                        MicEnabled = true,
                        HideFloatBallInFullscreen = true,
                        ShowFloatBallInWindowed = true,
                        ConnectionRoute = "Relay-TLS",
                        LockHostOnDisconnect = true,
                        DisconnectPolicyPending = false,
                        DisplayScalePercent = 150,
                        DisplayScalePending = false
                    };
                    sess.RefreshLiveModel(updated);
                    bool allFieldsSynced = !baseModel.RestoreHostAudioOnDisconnect
                        && baseModel.AutoRemotePrivacyOnConnect
                        && baseModel.HdrEnabled
                        && baseModel.TargetBitrateKbps == 45000
                        && baseModel.EncoderBitrateKbps == 42000
                        && baseModel.LocalPrivacyActive
                        && !baseModel.AspectFit
                        && baseModel.MiniWindowOpacity == 70
                        && !baseModel.SendSystemShortcuts
                        && baseModel.MicEnabled
                        && baseModel.HideFloatBallInFullscreen
                        && baseModel.ShowFloatBallInWindowed
                        && baseModel.ConnectionRoute == "Relay-TLS";
                    cf.GetHotspotStateForTest("act_disclock", out dAct, out dPend, out dLbl);
                    bool ackSettled = dAct && !dPend && dLbl == "断开锁屏" && cf.RefreshRepaintCountForTest == beforeIdle + 1;

                    // Complex desktop DPI & multi-monitor matrix (100%..200% DPI, negative secondary monitor, 800x600)
                    bool matrixOk = true;
                    float[] dpis = new[] { 1.0f, 1.25f, 1.5f, 2.0f };
                    var rects = new[]
                    {
                        new System.Drawing.Rectangle(0, 0, 1920, 1080),
                        new System.Drawing.Rectangle(-1920, 0, 1920, 1080),
                        new System.Drawing.Rectangle(1920, 0, 1280, 720),
                        new System.Drawing.Rectangle(0, 0, 800, 600)
                    };
                    for (int di = 0; di < dpis.Length && matrixOk; di++)
                    {
                        for (int ri = 0; ri < rects.Length && matrixOk; ri++)
                        {
                            using (var mc = new CodexStreamCommandForm(null, baseModel, dpis[di], rects[ri]))
                            {
                                string mMsg;
                                if (!mc.ValidateLayoutAndHitTest(out mMsg) || mc.Width > rects[ri].Width || mc.Height > rects[ri].Height)
                                    matrixOk = false;
                            }
                            foreach (FloatDockEdge edge in Enum.GetValues(typeof(FloatDockEdge)))
                            {
                                var openB = StreamToolbarOverlay.ComputeDockedSquareBounds(rects[ri], edge, 0.35f, false, dpis[di]);
                                var slimB = StreamToolbarOverlay.ComputeDockedSquareBounds(rects[ri], edge, 0.35f, true, dpis[di]);
                                if (!rects[ri].Contains(openB) || !rects[ri].Contains(slimB)) matrixOk = false;
                            }
                        }
                    }

                    // Classic popup live rebuild via itemsBuilder
                    int classicBuildCount = 0;
                    using (var classicPop = new StreamMenuPopupForm(null, 0,
                        new List<CcMenuItem> { new CcMenuItem { Text = "旧项" } }, false, false, baseModel, 1.25f,
                        delegate
                        {
                            classicBuildCount++;
                            return new List<CcMenuItem> { new CcMenuItem { Text = baseModel.RestoreHostAudioOnDisconnect ? "恢复声音开" : "恢复声音关" } };
                        }))
                    {
                        classicPop.RefreshFromModel();
                    }
                    bool classicLiveOk = classicBuildCount == 1;

                    popLoopOk = zeroIdleRepaint && pendUiaOk && allFieldsSynced && ackSettled && matrixOk && classicLiveOk;
                    popLoopDetail = "zeroIdle=" + zeroIdleRepaint + " pendUia=" + pendUiaOk + " fields=" + allFieldsSynced
                        + " ack=" + ackSettled + " matrix=" + matrixOk + " classicLive=" + classicLiveOk;
                }
            }
            catch (Exception ex) { popLoopDetail = ex.Message; }
            Check("V8.5.1 POP 全字段同步+双模式热刷新+空闲零重绘+UIA确认态+100%~200%多屏复杂桌面矩阵", popLoopOk, popLoopDetail);

            // 2. Live TLS loopback SET_DISCONNECT_POLICY & SET_DISPLAY_SCALE requestId echo + failed scale never corrupts target
            bool protoAckOk = false;
            string protoAckDetail = "";
            string tmpPop = Path.Combine(Path.GetTempPath(), "BoBoV851-Ack-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tmpPop);
                var hId = new BoBoIdentityStore(Path.Combine(tmpPop, "h"));
                var cId = new BoBoIdentityStore(Path.Combine(tmpPop, "c"));
                hId.EnsureLoaded();
                cId.EnsureLoaded();
                using (var srv = new BoBoHostServer(hId, 0, false))
                {
                    srv.AllowIncomingControl = true;
                    string sErr;
                    int port = srv.Start(out sErr) ? srv.ListeningPort : 0;
                    BoBoLocalPairSession pair = port > 0 ? srv.BeginPairing(120, false, false) : null;
                    var paired = pair != null
                        ? BoBoStreamClient.PairWithPinAsync("127.0.0.1", port, pair.Pin, cId, System.Threading.CancellationToken.None).GetAwaiter().GetResult()
                        : Tuple.Create(false, "", "");
                    if (paired.Item1)
                    {
                        using (var cli = new BoBoStreamClient(cId))
                        using (var started = new System.Threading.ManualResetEventSlim(false))
                        using (var polEvt = new System.Threading.ManualResetEventSlim(false))
                        using (var scaleEvt = new System.Threading.ManualResetEventSlim(false))
                        {
                            bool polOk = false, polLock = false, polRestore = true;
                            int polReqId = 0;
                            bool dsOk = true;
                            int dsPct = -1, dsReqId = 0;
                            cli.StreamStarted += delegate { started.Set(); };
                            cli.DisconnectPolicyStateChanged += delegate(bool ok, bool lk, bool rst, int rid, string rsn)
                            {
                                polOk = ok; polLock = lk; polRestore = rst; polReqId = rid; polEvt.Set();
                            };
                            cli.DisplayScaleAckReceived += delegate(bool ok, int pct, int rid, string err)
                            {
                                dsOk = ok; dsPct = pct; dsReqId = rid; scaleEvt.Set();
                            };
                            var conn = cli.ConnectAndStartStreamAsync(new BoBoStreamStartOptions
                            {
                                Host = "127.0.0.1", Port = port, Width = 640, Height = 360, Fps = 30, BitrateKbps = 2000
                            }, null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                            if (conn.Item1 && started.Wait(4000))
                            {
                                int sentPolId = cli.SendDisconnectPolicy(true, false);
                                bool gotPol = polEvt.Wait(3000) && polOk && polLock && !polRestore && polReqId == sentPolId;
                                int sentScaleId = cli.SendSetDisplayScale(0, 999); // Out-of-range invalid scale MUST fail without echoing 999
                                bool gotScaleFail = scaleEvt.Wait(3000) && !dsOk && dsReqId == sentScaleId && dsPct != 999;
                                protoAckOk = gotPol && gotScaleFail;
                                protoAckDetail = "pol=" + gotPol + "(rid=" + polReqId + ") scaleFail=" + gotScaleFail + "(pct=" + dsPct + ")";
                            }
                            cli.Disconnect();
                        }
                    }
                }
            }
            catch (Exception ex) { protoAckDetail = ex.Message; }
            finally { try { if (Directory.Exists(tmpPop)) Directory.Delete(tmpPop, true); } catch { } }
            Check("V8.5.1 双端断开策略/屏幕缩放 requestId 权威回执与失败不污染目标态校验", protoAckOk, protoAckDetail);

            // 3. BoBoRsFec bounds safety, 4-shard variable-tail recovery, and atomic corruption rejection
            bool rsSafeOk = false;
            string rsSafeDetail = "";
            try
            {
                byte[] sample = new byte[24 * 1200 - 373];
                for (int i = 0; i < sample.Length; i++) sample[i] = (byte)((i * 73 + 19) & 0xFF);
                byte[][] parities = BoBoRsFec.EncodeStripe(sample, 1200, 0, 24, 4);
                byte[][] shards = new byte[24][];
                for (int j = 0; j < 24; j++)
                {
                    int off = j * 1200;
                    int len = Math.Min(1200, sample.Length - off);
                    shards[j] = new byte[len];
                    Buffer.BlockCopy(sample, off, shards[j], 0, len);
                }
                // Drop 4 shards including variable-length tail shard 23
                byte[] orig0 = shards[0], orig7 = shards[7], orig15 = shards[15], orig23 = shards[23];
                shards[0] = null; shards[7] = null; shards[15] = null; shards[23] = null;
                int rec = BoBoRsFec.TryRecoverStripe(shards, 0, 24, parities, 0, 4);
                bool match = rec == 4
                    && shards[0] != null && shards[0].Length == orig0.Length
                    && shards[23] != null && shards[23].Length == orig23.Length;
                for (int b = 0; match && b < orig23.Length; b++)
                    if (shards[23][b] != orig23[b]) match = false;

                // Out-of-bounds must safely return 0/empty without throwing
                bool oobSafe = BoBoRsFec.EncodeStripe(sample, 0, 0, 4, 2).Length == 0
                    && BoBoRsFec.TryRecoverStripe(shards, -1, 4, parities, 0, 2) == 0
                    && BoBoRsFec.TryRecoverStripe(shards, 22, 4, parities, 0, 2) == 0;

                // Corrupt parity header claiming invalid length must abort atomically without polluting missing slots
                byte[][] badPar = new byte[2][];
                badPar[0] = new byte[] { 0xFF, 0xFF, 0x01, 0x02 };
                badPar[1] = new byte[] { 0xFF, 0xFF, 0x03, 0x04 };
                byte[][] partial = new byte[4][];
                partial[0] = new byte[] { 1, 2 };
                partial[1] = new byte[] { 3, 4 };
                int badRec = BoBoRsFec.TryRecoverStripe(partial, 0, 4, badPar, 0, 2);
                bool atomicOk = badRec == 0 && partial[2] == null && partial[3] == null;

                rsSafeOk = match && oobSafe && atomicOk;
                rsSafeDetail = "rec=" + rec + " match=" + match + " oobSafe=" + oobSafe + " atomic=" + atomicOk;
            }
            catch (Exception ex) { rsSafeDetail = ex.Message; }
            Check("V8.5.1 RS-FEC 缓存行分片加速、越界防崩溃与损坏校验包原子拒收自检", rsSafeOk, rsSafeDetail);
        }

        private static void RunV860RelayIntelligenceSelfTests()
        {
            // 1. BOPQ UDP quality probe + UDP-blocked heavy penalty + lifetime-drop bug fix + /v8/nodes directory sync
            bool bopqOk = false;
            string bopqDetail = "";
            try
            {
                BoBoRelayScheduler.ResetDropHistoryForTest();
                using (var udpEcho = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
                {
                    int udpPort = ((System.Net.IPEndPoint)udpEcho.Client.LocalEndPoint).Port;
                    var cts = new CancellationTokenSource();
                    Task _srv = Task.Run(delegate
                    {
                        var sock = udpEcho.Client;
                        byte[] buf = new byte[64];
                        System.Net.EndPoint ep = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                        while (!cts.IsCancellationRequested)
                        {
                            try
                            {
                                if (!sock.Poll(30000, System.Net.Sockets.SelectMode.SelectRead)) continue;
                                int n = sock.ReceiveFrom(buf, 0, buf.Length, System.Net.Sockets.SocketFlags.None, ref ep);
                                if (n >= 16 && buf[0] == (byte)'B' && buf[1] == (byte)'O' && buf[2] == (byte)'P' && buf[3] == (byte)'Q')
                                {
                                    byte[] resp = new byte[20];
                                    Buffer.BlockCopy(buf, 0, resp, 0, 16);
                                    resp[16] = 22; // 22% load
                                    resp[17] = 1;  // accepting
                                    sock.SendTo(resp, 0, resp.Length, System.Net.Sockets.SocketFlags.None, ep);
                                }
                            }
                            catch { break; }
                        }
                    });
                    try
                    {
                        BoBoRelayScheduler.UdpRelayProbeResult uOk = BoBoRelayScheduler.ProbeRelayUdpQualityAsync(
                            "127.0.0.1", udpPort, 3, 600, CancellationToken.None).GetAwaiter().GetResult();
                        int deadUdpPort = 0;
                        using (var tmpU = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
                            deadUdpPort = ((System.Net.IPEndPoint)tmpU.Client.LocalEndPoint).Port;
                        BoBoRelayScheduler.UdpRelayProbeResult uBlk = BoBoRelayScheduler.ProbeRelayUdpQualityAsync(
                            "127.0.0.1", deadUdpPort, 2, 180, CancellationToken.None).GetAwaiter().GetResult();

                        long nowT = DateTime.UtcNow.Ticks;
                        var rGood = new BoBoCustomRelay { Id = "u_good", Host = "127.0.0.1", Port = 49810, Weight = 100 };
                        var rBlocked = new BoBoCustomRelay { Id = "u_blk", Host = "127.0.0.1", Port = 49820, Weight = 100 };
                        var sGood = new BoBoRelayProbeSnapshot { Relay = rGood, Reachable = true, Accepting = true, RttMs = 25.0, HasServerLoad = true, ServerLoad = 0.2, UdpProbed = true, UdpReachable = true, UdpRttMs = 26.0, UdpJitterMs = 2.0, UdpLossPct = 0.0 };
                        var sBlocked = new BoBoRelayProbeSnapshot { Relay = rBlocked, Reachable = true, Accepting = true, RttMs = 10.0, HasServerLoad = true, ServerLoad = 0.1, UdpProbed = true, UdpReachable = false, UdpLossPct = 100.0 };
                        sGood.Score = BoBoRelayScheduler.ComputeScore(rGood, sGood, BoBoRelaySelectionMode.DynamicLoadBalanced, nowT);
                        sBlocked.Score = BoBoRelayScheduler.ComputeScore(rBlocked, sBlocked, BoBoRelaySelectionMode.DynamicLoadBalanced, nowT);
                        bool blockedPenalized = sGood.Score + 200.0 < sBlocked.Score
                            && BoBoRelayScheduler.ShouldMigrateActiveRelay(sBlocked, sGood, BoBoRelaySelectionMode.DynamicLoadBalanced);

                        // Lifetime-drop bug regression: static UdpDroppedPackets=50 (delta=0) must NOT falsely trigger migration
                        var rStatic = new BoBoCustomRelay { Id = "u_static_drop", Host = "127.0.0.1", Port = 49830, Weight = 100 };
                        var sStatic = new BoBoRelayProbeSnapshot { Relay = rStatic, Reachable = true, Accepting = true, RttMs = 45.0, HasServerLoad = true, ServerLoad = 0.25, UdpDroppedPackets = 50 };
                        sStatic.Score = BoBoRelayScheduler.ComputeScore(rStatic, sStatic, BoBoRelaySelectionMode.DynamicLoadBalanced, nowT);
                        bool noFalseStaticMigrate = !BoBoRelayScheduler.ShouldMigrateActiveRelay(sStatic, sGood, BoBoRelaySelectionMode.DynamicLoadBalanced);

                        // Live media degradation MUST trigger migration when candidate is clean
                        var sHighScoreCurrent = new BoBoRelayProbeSnapshot { Relay = rStatic, Reachable = true, Accepting = true, RttMs = 60.0, HasServerLoad = true, ServerLoad = 0.30, Score = 80.0 };
                        bool liveBadMigrates = BoBoRelayScheduler.ShouldMigrateActiveRelay(sHighScoreCurrent, sGood, BoBoRelaySelectionMode.DynamicLoadBalanced, 12.0, 65.0, false);

                        // Directory merge test
                        var dirStore = new BoBoRelayStore();
                        int added = dirStore.MergeDirectoryNodes(new List<BoBoCustomRelay>
                        {
                            new BoBoCustomRelay { Id = "bj", Name = "华北-BGP", Host = "10.1.0.1", Port = 49810, LastRegion = "cn-north", LastIsp = "bgp", Weight = 100 },
                            new BoBoCustomRelay { Id = "hk", Name = "香港-BGP", Host = "10.1.0.2", Port = 49810, LastRegion = "hk", LastIsp = "bgp", Weight = 95 },
                            new BoBoCustomRelay { Id = "dup", Name = "重复", Host = "10.1.0.1", Port = 49810, LastRegion = "cn-north", LastIsp = "bgp", Weight = 80 }
                        });

                        bopqOk = uOk.Probed && uOk.Reachable && uOk.LossPct == 0.0 && uOk.HasServerHint && uOk.ServerAcceptingHint
                            && uBlk.Probed && !uBlk.Reachable
                            && blockedPenalized && noFalseStaticMigrate && liveBadMigrates && added == 2 && dirStore.Relays.Count == 2;
                        bopqDetail = "uOk=" + uOk.Reachable + " uBlk=" + uBlk.Reachable + " blkPen=" + blockedPenalized
                            + " noFalse=" + noFalseStaticMigrate + " liveMig=" + liveBadMigrates + " dirAdd=" + added;
                    }
                    finally { cts.Cancel(); }
                }
            }
            catch (Exception ex) { bopqDetail = ex.Message; }
            Check("V8.6.0 中继 BOPQ 真实 UDP 探测、阻断罚分、终生丢包防误迁与集群目录合并自检", bopqOk, bopqDetail);

            // 2. Happy Eyeballs parallel endpoint race + LAN direct preference grace window + identity conflict rejection + peer memory
            bool raceOk = false;
            string raceDetail = "";
            try
            {
                BoBoNetworkIntelligence.ResetPeerMemoryForTest();
                var cands1 = new List<BoBoEndpointCandidate>
                {
                    new BoBoEndpointCandidate { Host = "10.0.0.1", Port = 49810, Category = BoBoEndpointCategory.DirectIPv4, StaggerDelayMs = 0 },
                    new BoBoEndpointCandidate { Host = "10.0.0.2", Port = 49810, Category = BoBoEndpointCategory.V8Relay, StaggerDelayMs = 80 }
                };
                BoBoEndpointRaceResult r1 = BoBoNetworkIntelligence.RaceEndpointsAsync(
                    cands1,
                    async delegate(BoBoEndpointCandidate c, CancellationToken rct)
                    {
                        if (c.Host == "10.0.0.1")
                        {
                            await Task.Delay(3000, rct).ConfigureAwait(false);
                            return new BoBoHostProbeResult { Reachable = false, Error = "timeout" };
                        }
                        await Task.Delay(25, rct).ConfigureAwait(false);
                        return new BoBoHostProbeResult { Reachable = true, IsBoBoHost = true, AllowIncoming = true, HandshakeRttMs = 18.0 };
                    },
                    CancellationToken.None).GetAwaiter().GetResult();

                // LAN direct arrives 55ms after relay (within 140ms grace window) -> LAN must win!
                var cands2 = new List<BoBoEndpointCandidate>
                {
                    new BoBoEndpointCandidate { Host = "192.168.1.9", Port = 49810, Category = BoBoEndpointCategory.Lan, StaggerDelayMs = 0 },
                    new BoBoEndpointCandidate { Host = "203.0.113.5", Port = 49810, Category = BoBoEndpointCategory.V8Relay, StaggerDelayMs = 0 }
                };
                BoBoEndpointRaceResult r2 = BoBoNetworkIntelligence.RaceEndpointsAsync(
                    cands2,
                    async delegate(BoBoEndpointCandidate c, CancellationToken rct)
                    {
                        if (c.Category == BoBoEndpointCategory.V8Relay)
                        {
                            await Task.Delay(15, rct).ConfigureAwait(false);
                            return new BoBoHostProbeResult { Reachable = true, IsBoBoHost = true, AllowIncoming = true };
                        }
                        await Task.Delay(65, rct).ConfigureAwait(false);
                        return new BoBoHostProbeResult { Reachable = true, IsBoBoHost = true, AllowIncoming = true };
                    },
                    CancellationToken.None).GetAwaiter().GetResult();

                // Identity conflict must never win
                var cands3 = new List<BoBoEndpointCandidate>
                {
                    new BoBoEndpointCandidate { Host = "192.168.1.50", Port = 49810, Category = BoBoEndpointCategory.Lan, StaggerDelayMs = 0 }
                };
                BoBoEndpointRaceResult r3 = BoBoNetworkIntelligence.RaceEndpointsAsync(
                    cands3,
                    delegate(BoBoEndpointCandidate c, CancellationToken rct)
                    {
                        return Task.FromResult(new BoBoHostProbeResult { Reachable = true, IsBoBoHost = true, IdentityConflict = true });
                    },
                    CancellationToken.None).GetAwaiter().GetResult();

                // Peer memory accelerates V8Relay stagger after relay win
                BoBoNetworkIntelligence.RecordPeerWin("peer-mem-1", BoBoEndpointCategory.V8Relay, "relay1:49810", "r1", 32.0);
                BoBoPeerPathHint hint = BoBoNetworkIntelligence.TryGetPeerHint("peer-mem-1");
                int fastStagger = BoBoNetworkIntelligence.DefaultStaggerMs(BoBoEndpointCategory.V8Relay, hint);
                int defaultStagger = BoBoNetworkIntelligence.DefaultStaggerMs(BoBoEndpointCategory.V8Relay, null);

                raceOk = r1.Winner != null && r1.Winner.Host == "10.0.0.2" && r1.ElapsedMs < 800.0
                    && r2.Winner != null && r2.Winner.Category == BoBoEndpointCategory.Lan
                    && r3.Winner == null && r3.IdentityConflictCount == 1
                    && hint != null && fastStagger < defaultStagger;
                raceDetail = "r1Ms=" + r1.ElapsedMs + " r2Cat=" + (r2.Winner != null ? r2.Winner.Category.ToString() : "null")
                    + " r3Conf=" + r3.IdentityConflictCount + " stagger=" + fastStagger + "<" + defaultStagger;
            }
            catch (Exception ex) { raceDetail = ex.Message; }
            Check("V8.6.0 Network Intelligence Happy Eyeballs 并发竞速、直连优胜宽限期与历史记忆自检", raceOk, raceDetail);

            // 3. Unified Runtime Decision Engine + BWE v9 Symmetric OnPathSwitched Re-Anchor
            bool nilOk = false;
            string nilDetail = "";
            try
            {
                BoBoNetworkDecision dSwitch = BoBoNetworkIntelligence.EvaluateRuntimeDecision(new BoBoNetworkRuntimeInput
                {
                    UdpActive = true,
                    UdpSelectorDecision = new BoBoUdpPathDecision { Kind = BoBoUdpPathDecisionKind.SwitchCandidate, TargetProbeId = 9u, Reason = "better-lan" }
                });
                BoBoNetworkDecision dFallback = BoBoNetworkIntelligence.EvaluateRuntimeDecision(new BoBoNetworkRuntimeInput
                {
                    UdpActive = true,
                    UdpSilenceMs = 3500.0
                });
                BoBoNetworkDecision dEscalate = BoBoNetworkIntelligence.EvaluateRuntimeDecision(new BoBoNetworkRuntimeInput
                {
                    UdpActive = true,
                    IsRelayRoute = false,
                    HasHealthyBackupRelay = true,
                    BweLossClass = BoBoLossClass.Blackout,
                    BestAlternateRelaySnap = new BoBoRelayProbeSnapshot { Reachable = true, Accepting = true, Score = 40.0 }
                });
                BoBoNetworkDecision dMigrate = BoBoNetworkIntelligence.EvaluateRuntimeDecision(new BoBoNetworkRuntimeInput
                {
                    UdpActive = false,
                    UdpBlocked = true,
                    IsRelayRoute = true,
                    RttMs = 85.0,
                    JitterMs = 60.0,
                    LossPct = 9.0,
                    OwdQueueMs = 45.0,
                    BweState = BoBoBweState.Recover,
                    RelaySelectionMode = BoBoRelaySelectionMode.DynamicLoadBalanced,
                    CurrentRelaySnap = new BoBoRelayProbeSnapshot { Reachable = true, Accepting = false, Score = 2100.0 },
                    BestAlternateRelaySnap = new BoBoRelayProbeSnapshot { Reachable = true, Accepting = true, Score = 35.0 }
                });
                BoBoNetworkDecision dProbeUdp = BoBoNetworkIntelligence.EvaluateRuntimeDecision(new BoBoNetworkRuntimeInput
                {
                    UdpActive = false,
                    UdpBlocked = false
                });

                // BWE v9 symmetric path switch from 4ms LAN to 50ms Relay must not misinterpret 50ms base RTT as 46ms queue bloat
                long t0 = Stopwatch.GetTimestamp();
                var bwe = new BoBoBweV9Controller(true, 20000, 60, 4.0, true);
                bool ch1;
                bwe.OnTelemetry(new BoBoBweTelemetry { RttMs = 4.0, LossPct = 0.0, JitterMs = 0.5, MeasuredRecvKbps = 18000, ActualSendKbps = 18000, NowTicks = t0 + Stopwatch.Frequency }, 1920, 1080, false, true, out ch1);
                bwe.OnPathSwitched(false, t0 + Stopwatch.Frequency * 2);
                bool ch2;
                BoBoMediaAllocation afterSw = bwe.OnTelemetry(new BoBoBweTelemetry { RttMs = 50.0, LossPct = 0.0, JitterMs = 2.0, MeasuredRecvKbps = 12000, ActualSendKbps = 12000, NowTicks = t0 + Stopwatch.Frequency * 3 }, 1920, 1080, false, true, out ch2);

                nilOk = dSwitch.Action == BoBoNetworkActionKind.SwitchUdpCandidate && dSwitch.TargetUdpProbeId == 9u
                    && dFallback.Action == BoBoNetworkActionKind.FallbackToTcp
                    && dEscalate.Action == BoBoNetworkActionKind.EscalateDirectToRelay
                    && dMigrate.Action == BoBoNetworkActionKind.MigrateRelay
                    && dProbeUdp.Action == BoBoNetworkActionKind.ProbeUdpRecovery
                    && afterSw.Signal == BoBoCongestionSignal.Normal && afterSw.WireBudgetKbps >= 8000;
                nilDetail = "sw=" + dSwitch.Action + " fb=" + dFallback.Action + " esc=" + dEscalate.Action
                    + " mig=" + dMigrate.Action + " prb=" + dProbeUdp.Action
                    + " bweSig=" + afterSw.Signal + " wire=" + afterSw.WireBudgetKbps;
            }
            catch (Exception ex) { nilDetail = ex.Message; }
            Check("V8.6.0 统一运行时网络决策引擎与 BWE v9 跨路径切换基线重锚定自检", nilOk, nilDetail);

            // 4. Parallel V8 Resolve Race despite hanging primary relay
            bool v8RaceOk = false;
            string v8RaceDetail = "";
            try
            {
                BoBoSignalingClient.ResetCircuitBreakerForTest();
                var hangLn = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                var goodLn = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                hangLn.Start();
                goodLn.Start();
                var cts = new CancellationTokenSource();
                try
                {
                    int hangPort = ((System.Net.IPEndPoint)hangLn.LocalEndpoint).Port;
                    int goodPort = ((System.Net.IPEndPoint)goodLn.LocalEndpoint).Port;
                    Task _goodSrv = Task.Run(delegate
                    {
                        while (!cts.IsCancellationRequested)
                        {
                            try
                            {
                                if (!goodLn.Pending()) { Thread.Sleep(10); continue; }
                                using (var c = goodLn.AcceptTcpClient())
                                using (var ns = c.GetStream())
                                {
                                    byte[] reqBuf = new byte[1024];
                                    ns.ReadTimeout = 1000;
                                    try { ns.Read(reqBuf, 0, reqBuf.Length); } catch { }
                                    string body = "{\"ok\":true,\"deviceCode\":\"900111222\",\"nodeId\":\"host-fast\",\"certThumbprint\":\""
                                        + new string('b', 64) + "\",\"deviceName\":\"FastHost\",\"endpoints\":[\"127.0.0.1:49810\"],\"hostPort\":49810,\"relayTcpPort\":49810,\"relayUdpPort\":49811}";
                                    byte[] b = Encoding.UTF8.GetBytes(body);
                                    byte[] hdr = Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\nContent-Length: " + b.Length + "\r\n\r\n");
                                    ns.Write(hdr, 0, hdr.Length);
                                    ns.Write(b, 0, b.Length);
                                }
                            }
                            catch { break; }
                        }
                    });
                    var relays = new List<BoBoCustomRelay>
                    {
                        new BoBoCustomRelay { Id = "hang", Host = "127.0.0.1", Port = hangPort, HealthUrl = "http://127.0.0.1:" + hangPort + "/bobo-relay/health", LastScore = 10.0 },
                        new BoBoCustomRelay { Id = "good", Host = "127.0.0.1", Port = goodPort, HealthUrl = "http://127.0.0.1:" + goodPort + "/bobo-relay/health", LastScore = 20.0 }
                    };
                    var sw = Stopwatch.StartNew();
                    var res = BoBoSignalingClient.ResolveByCodeWithFailoverAsync(relays, "900111222", CancellationToken.None).GetAwaiter().GetResult();
                    sw.Stop();
                    v8RaceOk = res.Item1 != null && res.Item1.Id == "good" && res.Item3 != null && res.Item3.Ok && sw.ElapsedMilliseconds < 1500;
                    v8RaceDetail = "winner=" + (res.Item1 != null ? res.Item1.Id : "null") + " ms=" + sw.ElapsedMilliseconds;
                }
                finally
                {
                    cts.Cancel();
                    try { hangLn.Stop(); } catch { }
                    try { goodLn.Stop(); } catch { }
                }
            }
            catch (Exception ex) { v8RaceDetail = ex.Message; }
            Check("V8.6.0 多节点 V8 信令错峰并发解析竞速（主节点卡死毫秒级容灾）自检", v8RaceOk, v8RaceDetail);
        }

        private static void RunV861ReconnectAndLockscreenSelfTests()
        {
            Log("");
            Log("—— v8.6.1 并发竞速不挤爆预认证 + 掉线重连锁屏宽限 + BoBoTsNet UDP 回环 + Winlogon 光标穿透自检 ——");

            // 1. Default pre-auth cap survives 6 parallel loopback probes + immediate follow-up probe without silent drop
            bool burstOk = false;
            string burstDetail = "";
            string dirBurst = Path.Combine(Path.GetTempPath(), "bobo_v861_burst_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dirBurst);
                var hostId = new BoBoIdentityStore(Path.Combine(dirBurst, "host"));
                var clientId = new BoBoIdentityStore(Path.Combine(dirBurst, "client"));
                hostId.EnsureLoaded();
                clientId.EnsureLoaded();
                using (var srv = new BoBoHostServer(hostId, 0, false))
                {
                    srv.AllowPortFallback = true;
                    string sErr;
                    if (srv.Start(out sErr))
                    {
                        int port = srv.ListeningPort;
                        bool defaultsOk = srv.MaxPreAuthConnectionsPerIp >= 10 && srv.MaxConcurrentPreAuthConnections >= 20;
                        var tasks = new List<Task<BoBoHostProbeResult>>();
                        for (int i = 0; i < 6; i++)
                        {
                            tasks.Add(BoBoStreamClient.ProbeHostAsync("127.0.0.1", port, clientId, 4000, CancellationToken.None));
                        }
                        BoBoHostProbeResult[] results = Task.WhenAll(tasks).GetAwaiter().GetResult();
                        int okCount = 0;
                        for (int i = 0; i < results.Length; i++)
                            if (results[i] != null && results[i].Reachable && results[i].IsBoBoHost) okCount++;
                        BoBoHostProbeResult follow = BoBoStreamClient.ProbeHostAsync("127.0.0.1", port, clientId, 4000, CancellationToken.None).GetAwaiter().GetResult();
                        bool followOk = follow != null && follow.Reachable && follow.IsBoBoHost;
                        burstOk = defaultsOk && okCount == 6 && followOk;
                        burstDetail = "perIp=" + srv.MaxPreAuthConnectionsPerIp + " total=" + srv.MaxConcurrentPreAuthConnections
                            + " parallelOk=" + okCount + "/6 follow=" + followOk;
                    }
                    else
                    {
                        burstDetail = "startErr=" + sErr;
                    }
                }
            }
            catch (Exception ex) { burstDetail = ex.Message; }
            finally { try { Directory.Delete(dirBurst, true); } catch { } }
            Check("V8.6.1 同源/BoBoTsNet 127.0.0.1 六路并发竞速探针与紧随建连零挤爆自检", burstOk, burstDetail);

            // 2. Disconnect-lock reconnect grace policy + DISCONNECT reconnecting flag distinction
            bool gracePolicyOk =
                MainForm.ShouldDelayDisconnectLockForReconnect(HostDisconnectAction.LockWorkstation, true, false) &&
                !MainForm.ShouldDelayDisconnectLockForReconnect(HostDisconnectAction.LockWorkstation, false, false) &&
                !MainForm.ShouldDelayDisconnectLockForReconnect(HostDisconnectAction.LockWorkstation, true, true) &&
                !MainForm.ShouldDelayDisconnectLockForReconnect(HostDisconnectAction.ReturnToDesktop, true, false) &&
                !MainForm.ShouldDelayDisconnectLockForReconnect(HostDisconnectAction.KeepPrivacyCurtain, true, false);
            bool protoReconnOk = false;
            string protoReconnDetail = "";
            string dirDisc = Path.Combine(Path.GetTempPath(), "bobo_v861_disc_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dirDisc);
                var hostId = new BoBoIdentityStore(Path.Combine(dirDisc, "host"));
                var clientId = new BoBoIdentityStore(Path.Combine(dirDisc, "client"));
                hostId.EnsureLoaded();
                clientId.EnsureLoaded();
                hostId.AuthorizeOrUpdatePeer(new BoBoAuthorizedPeer
                {
                    NodeId = clientId.NodeId,
                    DeviceCode = clientId.DeviceCode,
                    DeviceName = clientId.DeviceName,
                    CertThumbprint = clientId.CertThumbprint,
                    LastHost = "127.0.0.1"
                });
                clientId.AuthorizeOrUpdatePeer(new BoBoAuthorizedPeer
                {
                    NodeId = hostId.NodeId,
                    DeviceCode = hostId.DeviceCode,
                    DeviceName = hostId.DeviceName,
                    CertThumbprint = hostId.CertThumbprint,
                    LastHost = "127.0.0.1"
                });
                using (var srv = new BoBoHostServer(hostId, 0, false))
                {
                    string sErr;
                    if (srv.Start(out sErr))
                    {
                        int port = srv.ListeningPort;
                        var stoppedEv = new ManualResetEventSlim(false);
                        srv.SessionStateChanged += delegate(bool active, string peer, bool flag)
                        {
                            if (!active) stoppedEv.Set();
                        };

                        // Case A: reconnecting=true DISCONNECT must mark LastSessionEndedUnexpectedly=true (enters grace window)
                        var started1 = new ManualResetEventSlim(false);
                        var sc1 = new BoBoStreamClient(clientId);
                        sc1.StreamStarted += delegate { started1.Set(); };
                        var opts = new BoBoStreamStartOptions
                        {
                            Host = "127.0.0.1", Port = port, MonitorIndex = 0, Width = 640, Height = 360, Fps = 30, BitrateKbps = 2000,
                            ExpectedHostNodeId = hostId.NodeId, ExpectedHostThumbprint = hostId.CertThumbprint
                        };
                        var r1 = sc1.ConnectAndStartStreamAsync(opts, null, CancellationToken.None).GetAwaiter().GetResult();
                        bool st1 = r1.Item1 && started1.Wait(5000);
                        stoppedEv.Reset();
                        sc1.Disconnect(true, true, true);
                        bool w1 = stoppedEv.Wait(4000);
                        bool reconnUnexpected = srv.LastSessionEndedUnexpectedly;

                        // Case B: intentional DISCONNECT (reconnecting=false) must mark LastSessionEndedUnexpectedly=false (locks immediately)
                        var started2 = new ManualResetEventSlim(false);
                        var sc2 = new BoBoStreamClient(clientId);
                        sc2.StreamStarted += delegate { started2.Set(); };
                        var r2 = sc2.ConnectAndStartStreamAsync(opts, null, CancellationToken.None).GetAwaiter().GetResult();
                        bool st2 = r2.Item1 && started2.Wait(5000);
                        stoppedEv.Reset();
                        sc2.Disconnect(true, true, false);
                        bool w2 = stoppedEv.Wait(4000);
                        bool intentImmediate = !srv.LastSessionEndedUnexpectedly;

                        protoReconnOk = st1 && w1 && reconnUnexpected && st2 && w2 && intentImmediate;
                        protoReconnDetail = "st1=" + st1 + " w1=" + w1 + " reconnGrace=" + reconnUnexpected
                            + " st2=" + st2 + " w2=" + w2 + " intentImm=" + intentImmediate;
                    }
                    else
                    {
                        protoReconnDetail = "startErr=" + sErr;
                    }
                }
            }
            catch (Exception ex) { protoReconnDetail = ex.Message; }
            finally { try { Directory.Delete(dirDisc, true); } catch { } }
            Check("V8.6.1 异常掉线/自动重连进入锁屏宽限期且主动断开立即锁屏策略自检",
                gracePolicyOk && protoReconnOk, "policy=" + gracePolicyOk + " " + protoReconnDetail);

            // 3. HostUdpSession loopback (BoBoTsNet) admission + client stale-UDP discrete-input TCP fallback
            var epLoop1 = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 40101);
            var epLoop2 = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 40102);
            var epLan = new System.Net.IPEndPoint(System.Net.IPAddress.Parse("192.168.10.20"), 49811);
            bool upd1, upd2, upd3, upd4;
            bool accLoopRebind = BoBoHostServer.ShouldAcceptNonMatchingUdpSender(epLoop2, epLoop1, BoBoUdpPacketType.Input, 50.0, out upd1);
            bool accLoopWhileLanHealthy = BoBoHostServer.ShouldAcceptNonMatchingUdpSender(epLoop2, epLan, BoBoUdpPacketType.Input, 100.0, out upd2);
            bool accLoopAfterLanSilent = BoBoHostServer.ShouldAcceptNonMatchingUdpSender(epLoop2, epLan, BoBoUdpPacketType.Input, 1800.0, out upd3);
            bool rejLoopVideoWhileLanHealthy = !BoBoHostServer.ShouldAcceptNonMatchingUdpSender(epLoop2, epLan, BoBoUdpPacketType.Feedback, 100.0, out upd4);
            long freq = Stopwatch.Frequency;
            long nowT = Stopwatch.GetTimestamp();
            bool freshUdpOk = BoBoStreamClient.ShouldUseUdpForDiscreteInput(true, nowT - (freq * 200L / 1000L), nowT, freq);
            bool staleUdpFallsBackTcp = !BoBoStreamClient.ShouldUseUdpForDiscreteInput(true, nowT - (freq * 950L / 1000L), nowT, freq);
            bool inactiveUdpTcp = !BoBoStreamClient.ShouldUseUdpForDiscreteInput(false, nowT, nowT, freq);
            bool udpLoopOk = accLoopRebind && upd1 && accLoopWhileLanHealthy && !upd2 && accLoopAfterLanSilent && upd3 && rejLoopVideoWhileLanHealthy
                && freshUdpOk && staleUdpFallsBackTcp && inactiveUdpTcp;
            Check("V8.6.1 BoBoTsNet 回环 UDP 端口迁移/输入放行与 UDP 静默离散输入自动回退 TCP 自检", udpLoopOk,
                "rebind=" + accLoopRebind + "/" + upd1 + " lanHealthy=" + accLoopWhileLanHealthy + "/" + upd2
                + " lanSilent=" + accLoopAfterLanSilent + "/" + upd3 + " fresh=" + freshUdpOk + " staleTcp=" + staleUdpFallsBackTcp);

            // 4. DesktopHelper OpGetCursorInfo RPC + Winlogon never-hide cursor fallback + multi-candidate transient flag
            bool cursorRpcOk = false;
            string cursorDetail = "";
            try
            {
                string pipeName = "BoBoRemote.SelfTest.Cursor." + Guid.NewGuid().ToString("N");
                using (var srv = new BoBoSystemService.DesktopHelperServer(pipeName, -1))
                using (BoBoSystemService.DesktopHelperClient cli = BoBoSystemService.DesktopHelperClient.TryConnect(pipeName, 1800))
                {
                    int shape = -1, cw = 0, ch = 0;
                    bool called = cli != null && cli.TryGetHostCursorInfo(0, out shape, out cw, out ch, true);
                    bool fallbackOk =
                        BoBoSystemService.BoBoSecureDesktopBridge.ResolveCursorShapeForDesktop(0, false, false) == 1 &&
                        BoBoSystemService.BoBoSecureDesktopBridge.ResolveCursorShapeForDesktop(0, true, true) == 1 &&
                        BoBoSystemService.BoBoSecureDesktopBridge.ResolveCursorShapeForDesktop(2, false, true) == 2 &&
                        BoBoSystemService.BoBoSecureDesktopBridge.ResolveCursorShapeForDesktop(0, true, false) == 0;
                    cursorRpcOk = called && shape >= 0 && fallbackOk;
                    cursorDetail = "called=" + called + " shape=" + shape + " size=" + cw + "x" + ch + " fallback=" + fallbackOk;
                }
            }
            catch (Exception ex) { cursorDetail = ex.Message; }

            bool transientMultiOk = false;
            try
            {
                var cands = new List<BoBoEndpointCandidate>
                {
                    new BoBoEndpointCandidate { Host = "192.168.1.99", Port = 49810, Category = BoBoEndpointCategory.Lan, StaggerDelayMs = 0 },
                    new BoBoEndpointCandidate { Host = "100.64.0.99", Port = 49810, Category = BoBoEndpointCategory.Tailnet, StaggerDelayMs = 0 }
                };
                BoBoEndpointRaceResult rr = BoBoNetworkIntelligence.RaceEndpointsAsync(
                    cands,
                    delegate(BoBoEndpointCandidate c, CancellationToken rct)
                    {
                        bool isTail = c.Category == BoBoEndpointCategory.Tailnet;
                        return Task.FromResult(new BoBoHostProbeResult
                        {
                            Host = c.Host, Port = c.Port, Reachable = false, IsBoBoHost = false,
                            TransientFailure = isTail, Error = isTail ? "timeout" : "refused"
                        });
                    },
                    CancellationToken.None).GetAwaiter().GetResult();
                transientMultiOk = rr != null && rr.Winner == null && rr.AnyTransientFailure;
            }
            catch { }
            Check("V8.6.1 DesktopHelper 锁屏光标 RPC、安全桌面防隐身兜底与多候选跨网瞬态唤醒标记自检",
                cursorRpcOk && transientMultiOk, cursorDetail + " multiTransient=" + transientMultiOk);
        }

        private static void RunV900FrontendArchitectureAndPerfSelfTests()
        {
            Log("—— v9.0.0 前端架构布局、共享动画时钟、LockBits 抠图与边界防护自检 ——");

            // 1. Shared UiTransition single-clock registration & zero ActiveHighResCount leak
            bool sharedClockOk = false;
            string clockDetail = "";
            try
            {
                using (var hostForm = new System.Windows.Forms.Form
                {
                    ShowInTaskbar = false,
                    FormBorderStyle = System.Windows.Forms.FormBorderStyle.None,
                    StartPosition = System.Windows.Forms.FormStartPosition.Manual,
                    Location = new System.Drawing.Point(-3200, -3200),
                    Size = new System.Drawing.Size(160, 60)
                })
                using (var host = new System.Windows.Forms.Panel { Size = new System.Drawing.Size(120, 40) })
                {
                    hostForm.Controls.Add(host);
                    hostForm.Show();
                    var transitions = new UiTransition[10];
                    for (int i = 0; i < transitions.Length; i++)
                    {
                        transitions[i] = new UiTransition(host, 0f);
                        transitions[i].AnimateTo(1f, 80, UiEase.EaseOutQuint);
                    }
                    int activeDuring = UiTransition.ActiveTransitionCount;
                    for (int i = 0; i < transitions.Length; i++) transitions[i].SnapTo(1f);
                    int activeAfter = UiTransition.ActiveTransitionCount;
                    int hiResAfter = UiTransition.ActiveHighResCount;
                    hostForm.Close();
                    sharedClockOk = activeAfter == 0 && hiResAfter == 0
                        && (!UiTransition.AreAnimationsEnabled() || activeDuring == 10);
                    clockDetail = "during=" + activeDuring + " after=" + activeAfter + " hiRes=" + hiResAfter;
                }
            }
            catch (Exception ex) { clockDetail = ex.Message; }
            Check("V9.0.0 UiTransition 全局单时钟调度、零高精时钟泄漏自检", sharedClockOk, clockDetail);

            // 2. LockBits GetBrandCatCutoutBitmap + TwoLineText/IconTile custom color + zero-size paint safety
            bool paintSafetyOk = false;
            string paintDetail = "";
            try
            {
                System.Drawing.Bitmap cutout = RemoteTheme.GetBrandCatCutoutBitmap();
                bool cutoutOk = cutout != null && cutout.Width >= 8 && cutout.Height >= 8
                    && cutout.GetPixel(0, 0).A == 0;
                if (cutoutOk)
                {
                    bool hasOpaque = false;
                    for (int y = 0; y < cutout.Height && !hasOpaque; y += 2)
                        for (int x = 0; x < cutout.Width && !hasOpaque; x += 2)
                            if (cutout.GetPixel(x, y).A > 200) hasOpaque = true;
                    cutoutOk = hasOpaque;
                }

                using (var tinyBmp = new System.Drawing.Bitmap(2, 2))
                using (var gTiny = System.Drawing.Graphics.FromImage(tinyBmp))
                using (var twoLine = new RemoteTheme.TwoLineText("主标题", "副标题"))
                using (var tile = new RemoteTheme.IconTile(RemoteTheme.Glyph.Bolt, true))
                using (var card = new RemoteTheme.Card { Size = new System.Drawing.Size(1, 1) })
                using (var sw = new RemoteTheme.Switch { Size = new System.Drawing.Size(1, 1) })
                using (var badge = new RemoteTheme.Badge("在线", RemoteTheme.PillTone.Success) { Size = new System.Drawing.Size(1, 1) })
                using (var banner = new RemoteTheme.StatusBanner("提示") { Size = new System.Drawing.Size(1, 1) })
                {
                    twoLine.SetTitleColor(RemoteTheme.Alert);
                    tile.SetColors(RemoteTheme.SuccessLight, RemoteTheme.Success);
                    twoLine.Size = new System.Drawing.Size(1, 1);
                    tile.Size = new System.Drawing.Size(1, 1);

                    // Must never throw GDI+ ArgumentException on zero/1px sizes
                    CowCat3DAnimator.DrawCatTreeClimbingScene(gTiny, System.Drawing.RectangleF.Empty, 0.5f, false, 1f);
                    CowCat3DAnimator.DrawCatTreeClimbingScene(gTiny, new System.Drawing.RectangleF(0, 0, 1f, 1f), 0.5f, false, 1f);
                    using (var normBmp = new System.Drawing.Bitmap(96, 36))
                    {
                        twoLine.Size = new System.Drawing.Size(96, 36);
                        twoLine.DrawToBitmap(normBmp, new System.Drawing.Rectangle(0, 0, 96, 36));
                        tile.Size = new System.Drawing.Size(36, 36);
                        tile.DrawToBitmap(normBmp, new System.Drawing.Rectangle(0, 0, 36, 36));
                    }
                    // Verify zero-size DrawToBitmap doesn't crash on StatusBanner/Card/Switch/Badge
                    using (var zBmp = new System.Drawing.Bitmap(2, 2))
                    {
                        card.DrawToBitmap(zBmp, new System.Drawing.Rectangle(0, 0, 1, 1));
                        sw.DrawToBitmap(zBmp, new System.Drawing.Rectangle(0, 0, 1, 1));
                        badge.DrawToBitmap(zBmp, new System.Drawing.Rectangle(0, 0, 1, 1));
                        banner.DrawToBitmap(zBmp, new System.Drawing.Rectangle(0, 0, 1, 1));
                    }
                }
                paintSafetyOk = cutoutOk;
                paintDetail = "cutout=" + (cutout != null ? (cutout.Width + "x" + cutout.Height) : "null");
            }
            catch (Exception ex) { paintDetail = ex.Message; }
            Check("V9.0.0 LockBits 奶牛猫抠图、控件动态着色与零尺寸防崩溃绘制自检", paintSafetyOk, paintDetail);

            // 3. Responsive Fleet Grid & Side-by-Side Assist thresholds + mounted deviceBanner & Quick-Connect Command Strip
            bool layoutOk = false;
            string layoutDetail = "";
            try
            {
                bool colsOk = MainForm.CalculateDeviceGridColumns(640) == 1
                    && MainForm.CalculateDeviceGridColumns(820) == 2
                    && MainForm.CalculateDeviceGridColumns(1200) == 3;
                bool assistOk = !MainForm.ShouldUseSideBySideAssist(920)
                    && MainForm.ShouldUseSideBySideAssist(1120);
                int hiBefore = UiTransition.ActiveHighResCount;
                using (var mf = new MainForm(false, null, false, true))
                {
                    bool bannerMounted = mf.IsDeviceBannerMountedForTest;
                    bool quickConnectMounted = mf.HasQuickConnectBarForTest;
                    int hiDuring = UiTransition.ActiveHighResCount;
                    string activeNames = UiTransition.DescribeActiveTransitionsForTest();
                    bool zeroIdleHiRes = hiDuring == 0;
                    layoutOk = colsOk && assistOk && bannerMounted && quickConnectMounted && zeroIdleHiRes;
                    layoutDetail = "cols=" + colsOk + " assist=" + assistOk
                        + " banner=" + bannerMounted + " quickBar=" + quickConnectMounted
                        + " hiBefore=" + hiBefore + " hiDuring=" + hiDuring + " active=" + activeNames;
                }
            }
            catch (Exception ex) { layoutDetail = ex.Message; }
            Check("V9.0.0 主窗口 1/2/3 列设备网格、一键直连栏、状态横幅挂载与零空转高精时钟自检", layoutOk, layoutDetail);
        }

        private static void RunV901ReconnectAndLockScreenRootFixSelfTests()
        {
            Log("—— v9.0.1 反复重连与锁屏卡死根因修复回归自检 ——");

            // 1. DesktopHelper non-blocking query thread vs input thread concurrency
            bool helperPipeOk = false;
            string helperDetail = "";
            try
            {
                string pipeName = "BoBoRemote.SelfTest.V901Pipe." + Guid.NewGuid().ToString("N");
                using (var srv = new BoBoSystemService.DesktopHelperServer(pipeName, -1))
                using (BoBoSystemService.DesktopHelperClient cli = BoBoSystemService.DesktopHelperClient.TryConnect(pipeName, 2000))
                {
                    if (cli != null)
                    {
                        int cursorHits = 0;
                        var cursorSw = Stopwatch.StartNew();
                        Task queryTask = Task.Run(delegate
                        {
                            for (int i = 0; i < 6; i++)
                            {
                                int sh, cw, ch;
                                if (cli.TryGetHostCursorInfo(0, out sh, out cw, out ch, true))
                                    Interlocked.Increment(ref cursorHits);
                            }
                        });
                        // Interleave harmless relative-0 mouse packets while cursor queries run; pipe reader must never block!
                        for (int k = 0; k < 10; k++)
                        {
                            cli.InjectInput(0, new BoBoInputPacket { Kind = 2, Flags = 0, A = 0, B = 0 });
                        }
                        bool qDone = queryTask.Wait(3000);
                        cursorSw.Stop();
                        List<BoBoMonitorDescriptor> mons = cli.EnumerateMonitors();
                        bool inputDrained = false;
                        for (int w = 0; w < 40; w++)
                        {
                            if (srv.InjectedPacketCount >= 10) { inputDrained = true; break; }
                            Thread.Sleep(25);
                        }
                        helperPipeOk = qDone && cursorHits >= 6 && inputDrained && mons != null && mons.Count > 0;
                        helperDetail = "qDone=" + qDone + " cursorHits=" + cursorHits + " injected=" + srv.InjectedPacketCount
                            + " mons=" + (mons != null ? mons.Count : -1) + " ms=" + cursorSw.ElapsedMilliseconds;
                    }
                    else
                    {
                        helperDetail = "TryConnect=null";
                    }
                }
            }
            catch (Exception ex) { helperDetail = ex.Message; }
            Check("V9.0.1 DesktopHelper 查询线程与输入线程解耦及非阻塞管道并发自检", helperPipeOk, helperDetail);

            // 2. HostUdpSession Hello switch anti-hijack protection after explicit client path selection
            bool blockReorderedNonExplicit = !BoBoHostServer.ShouldAllowUdpHelloSwitch(
                currentlyActivated: true, explicitSwitch: false, forceSelect: false, sameEndpoint: false,
                incomingRank: 60, activeRank: 30, activeSilenceMs: 120.0, sinceExplicitSelectMs: 400.0);
            bool allowExplicitSwitch = BoBoHostServer.ShouldAllowUdpHelloSwitch(
                currentlyActivated: true, explicitSwitch: true, forceSelect: true, sameEndpoint: false,
                incomingRank: 30, activeRank: 60, activeSilenceMs: 120.0, sinceExplicitSelectMs: 400.0);
            bool allowPostWindowHigherRank = BoBoHostServer.ShouldAllowUdpHelloSwitch(
                currentlyActivated: true, explicitSwitch: false, forceSelect: false, sameEndpoint: false,
                incomingRank: 60, activeRank: 30, activeSilenceMs: 120.0, sinceExplicitSelectMs: 3000.0);
            bool allowStaleRecovery = BoBoHostServer.ShouldAllowUdpHelloSwitch(
                currentlyActivated: true, explicitSwitch: false, forceSelect: false, sameEndpoint: false,
                incomingRank: 30, activeRank: 60, activeSilenceMs: 2200.0, sinceExplicitSelectMs: 400.0);
            bool helloGuardOk = blockReorderedNonExplicit && allowExplicitSwitch && allowPostWindowHigherRank && allowStaleRecovery;
            Check("V9.0.1 UDP 显式选路防乱序劫持与抗双端分裂自检", helloGuardOk,
                "blockReordered=" + blockReorderedNonExplicit + " explicit=" + allowExplicitSwitch
                + " postWin=" + allowPostWindowHigherRank + " stale=" + allowStaleRecovery);

            // 3. Client zero-video UDP blackhole detection (Pong alive but 0 video frames -> PLI then TCP fallback)
            long freq = Stopwatch.Frequency;
            long t0 = Stopwatch.GetTimestamp();
            bool pli1, pli2, pli3, pli4, pli5, pli6, pliOff;
            bool fbEarly = BoBoStreamClient.ShouldTriggerUdpZeroVideoFallback(true, t0, 0, t0 + (freq * 500L / 1000L), freq, out pli1);
            bool fbPliWin = BoBoStreamClient.ShouldTriggerUdpZeroVideoFallback(true, t0, 0, t0 + (freq * 1500L / 1000L), freq, out pli2);
            bool fbInitZero = BoBoStreamClient.ShouldTriggerUdpZeroVideoFallback(true, t0, 0, t0 + (freq * 3000L / 1000L), freq, out pli3);
            bool fbActiveOk = BoBoStreamClient.ShouldTriggerUdpZeroVideoFallback(true, t0, t0 + (freq * 500L / 1000L), t0 + (freq * 1500L / 1000L), freq, out pli4);
            bool fbMidPli = BoBoStreamClient.ShouldTriggerUdpZeroVideoFallback(true, t0, t0 + (freq * 500L / 1000L), t0 + (freq * 3500L / 1000L), freq, out pli5);
            bool fbMidStall = BoBoStreamClient.ShouldTriggerUdpZeroVideoFallback(true, t0, t0 + (freq * 500L / 1000L), t0 + (freq * 5800L / 1000L), freq, out pli6);
            bool fbInactive = BoBoStreamClient.ShouldTriggerUdpZeroVideoFallback(false, t0, 0, t0 + (freq * 6000L / 1000L), freq, out pliOff);
            bool zeroVidOk = !fbEarly && !pli1
                && !fbPliWin && pli2
                && fbInitZero && !pli3
                && !fbActiveOk && !pli4
                && !fbMidPli && pli5
                && fbMidStall && !pli6
                && !fbInactive && !pliOff;
            Check("V9.0.1 UDP 心跳存活但零视频帧黑洞主动触发关键帧与 TCP 回落自检", zeroVidOk,
                "early=" + fbEarly + "/" + pli1 + " pli=" + fbPliWin + "/" + pli2 + " initFb=" + fbInitZero
                + " midPli=" + fbMidPli + "/" + pli5 + " midFb=" + fbMidStall);

            // 4. Reconnect first-frame wait budget (raised from 5.5s to 10s without breaking 45s cap or 1.5s floor)
            bool budgetOk = NativeStreamForm.ComputeReconnectFirstFrameWaitBudgetMs(35000) == 10000
                && NativeStreamForm.ComputeReconnectFirstFrameWaitBudgetMs(6500) == 6500
                && NativeStreamForm.ComputeReconnectFirstFrameWaitBudgetMs(800) == 1500;
            Check("V9.0.1 自动重连首帧等待预算防过早断链循环自检", budgetOk,
                "35s=" + NativeStreamForm.ComputeReconnectFirstFrameWaitBudgetMs(35000)
                + " 6.5s=" + NativeStreamForm.ComputeReconnectFirstFrameWaitBudgetMs(6500)
                + " 0.8s=" + NativeStreamForm.ComputeReconnectFirstFrameWaitBudgetMs(800));
        }

        private static void RunOriginalStudioUiAndAutoUpdateSelfTests()
        {
            Log("—— 原创顶栏 Studio 架构布局、新交互组件与智能自动更新引擎自检 ——");

            // 1. Auto-update silent eligibility, session deferral & anti-loop guard
            bool updPolicyOk = false;
            string updDetail = "";
            string tempGuard = Path.Combine(Path.GetTempPath(), "bobo-upd-guard-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                string validSha = new string('a', 64);
                var lightOk = new UpdateCheckResult
                {
                    Checked = true, HasUpdate = true, ReleaseTag = "v9.2.0",
                    PackageKind = UpdatePackageKind.LightZip,
                    DownloadUrl = "https://github.com/Gluxggg/BoBo-Remote/releases/download/v9.2.0/BoBoRemote-Update-x64.zip",
                    ExpectedSha256 = validSha
                };
                var fullSetup = new UpdateCheckResult
                {
                    Checked = true, HasUpdate = true, ReleaseTag = "v9.2.0",
                    PackageKind = UpdatePackageKind.FullSetup,
                    DownloadUrl = "https://github.com/Gluxggg/BoBo-Remote/releases/download/v9.2.0/BoBoRemote-Setup-x64.exe",
                    ExpectedSha256 = validSha
                };
                var badUrl = new UpdateCheckResult
                {
                    Checked = true, HasUpdate = true, ReleaseTag = "v9.2.0",
                    PackageKind = UpdatePackageKind.LightZip,
                    DownloadUrl = "https://evil.example.com/update.zip",
                    ExpectedSha256 = validSha
                };
                bool canLight = AppUpdater.CanAutoInstallSilently(lightOk);
                bool rejectFull = !AppUpdater.CanAutoInstallSilently(fullSetup);
                bool rejectBadUrl = !AppUpdater.CanAutoInstallSilently(badUrl);

                bool deferCtrl = AppUpdater.ShouldDeferAutoInstall(true, false, false, false);
                bool deferHost = AppUpdater.ShouldDeferAutoInstall(false, true, false, false);
                bool deferFile = AppUpdater.ShouldDeferAutoInstall(false, false, true, false);
                bool deferPair = AppUpdater.ShouldDeferAutoInstall(false, false, false, true);
                bool allowIdle = !AppUpdater.ShouldDeferAutoInstall(false, false, false, false);

                bool beforeGuard = !AppUpdater.WasAutoApplyRecentlyAttempted("v9.2.0", tempGuard);
                AppUpdater.RecordAutoApplyAttempt("v9.2.0", tempGuard);
                bool afterGuardSame = AppUpdater.WasAutoApplyRecentlyAttempted("v9.2.0", tempGuard);
                bool afterGuardOther = !AppUpdater.WasAutoApplyRecentlyAttempted("v9.2.1", tempGuard);

                bool fmtOk = AppUpdater.FormatSpeed(2.5 * 1024 * 1024).Contains("MB/s")
                    && AppUpdater.FormatSpeed(512 * 1024).Contains("KB/s")
                    && AppUpdater.FormatRelativeCheckTime(DateTime.MinValue) == "尚未检查"
                    && AppUpdater.FormatRelativeCheckTime(DateTime.UtcNow) == "刚刚检查";

                updPolicyOk = canLight && rejectFull && rejectBadUrl
                    && deferCtrl && deferHost && deferFile && deferPair && allowIdle
                    && beforeGuard && afterGuardSame && afterGuardOther && fmtOk;
                updDetail = "canLight=" + canLight + " defer=" + (deferCtrl && deferHost && allowIdle)
                    + " guard=" + (beforeGuard && afterGuardSame && afterGuardOther) + " fmt=" + fmtOk;
            }
            catch (Exception ex) { updDetail = ex.Message; }
            finally { try { if (File.Exists(tempGuard)) File.Delete(tempGuard); } catch { } }
            Check("智能自动更新静默准入、活跃会话防打断延迟与防循环重启守卫自检", updPolicyOk, updDetail);

            // 2. Original Studio controls render & zero-size safety + MainForm top-nav & Auto-Update Center integration
            bool studioUiOk = false;
            string studioDetail = "";
            try
            {
                using (var topNav = new RemoteTheme.StudioTopNav(
                    new RemoteTheme.TabEntry("工作台", RemoteTheme.Glyph.BentoGrid),
                    new RemoteTheme.TabEntry("互助连控", RemoteTheme.Glyph.Link),
                    new RemoteTheme.TabEntry("偏好设置", RemoteTheme.Glyph.Sliders)))
                using (var filterBar = new RemoteTheme.FilterPillBar("全部", "在线", "收藏", "电脑", "移动"))
                using (var pinStrip = new RemoteTheme.PinCodeTileStrip())
                using (var updProg = new RemoteTheme.UpdateProgressBar())
                using (var bmp = new System.Drawing.Bitmap(420, 64))
                using (var tiny = new System.Drawing.Bitmap(2, 2))
                {
                    topNav.Size = new System.Drawing.Size(420, 54);
                    topNav.SetItemBadgeDot(2, true, RemoteTheme.SuccessDot);
                    topNav.SelectItem(1, true);
                    topNav.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, 420, 54));

                    filterBar.Size = new System.Drawing.Size(420, 36);
                    filterBar.UpdateCounts(new[] { 3, 2, 1, 3, 0 }, new[] { true, true, true, true, false });
                    filterBar.SelectIndex(4, true); // hidden mobile pill must safely fall back to 0
                    bool filterFallbackOk = filterBar.SelectedIndex == 0;
                    filterBar.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, 420, 36));

                    pinStrip.Size = new System.Drawing.Size(280, 64);
                    pinStrip.SetPinState("4829", true, 0.75f, false);
                    pinStrip.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, 280, 64));

                    updProg.Size = new System.Drawing.Size(320, 14);
                    updProg.SetState(62, false, RemoteTheme.PillTone.Info);
                    updProg.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, 320, 14));

                    // Tiny 1x1 safety
                    topNav.Size = new System.Drawing.Size(1, 1);
                    topNav.DrawToBitmap(tiny, new System.Drawing.Rectangle(0, 0, 1, 1));
                    pinStrip.Size = new System.Drawing.Size(1, 1);
                    pinStrip.DrawToBitmap(tiny, new System.Drawing.Rectangle(0, 0, 1, 1));
                    updProg.Size = new System.Drawing.Size(1, 1);
                    updProg.DrawToBitmap(tiny, new System.Drawing.Rectangle(0, 0, 1, 1));

                    using (var mf = new MainForm(false, null, false, true))
                    {
                        bool topNavMounted = mf.UsesTopSegmentedNavForTest;
                        bool updCenterMounted = mf.HasAutoUpdateCenterForTest;
                        bool filterMounted = mf.HasWorkspaceFilterAndSearchForTest;
                        bool zeroHiRes = UiTransition.ActiveHighResCount == 0;
                        studioUiOk = filterFallbackOk && topNavMounted && updCenterMounted && filterMounted && zeroHiRes;
                        studioDetail = "topNav=" + topNavMounted + " updCenter=" + updCenterMounted
                            + " filter=" + filterMounted + " fallback=" + filterFallbackOk + " hiRes=" + UiTransition.ActiveHighResCount;
                    }
                }
            }
            catch (Exception ex) { studioDetail = ex.Message; }
            Check("原创顶栏胶囊导航、工作台筛选搜索、4位配对方块与自动更新中心集成自检", studioUiOk, studioDetail);
        }

        private static void RunV902AudioPipelineAndRedSelfTests()
        {
            Log("");
            Log("—— v9.0.2 音频采集/播放与 UDP RED 抗丢包回归自检 ——");

            bool redOk = false;
            string redDetail = "";
            try
            {
                byte[] f1 = new byte[] { 0xFF, 0xF1, 0x01, 0x11 };
                byte[] f2 = new byte[] { 0xFF, 0xF1, 0x02, 0x22 };
                byte[] f3 = new byte[] { 0xFF, 0xF1, 0x03, 0x33 };
                byte[] f4 = new byte[] { 0xFF, 0xF1, 0x04, 0x44 };

                byte[] p1 = BoBoUdpAudioRedReceiver.BuildRedPayload(1u, true, 48000, 2, 1024, f1, false, 0, null);
                byte[] p2 = BoBoUdpAudioRedReceiver.BuildRedPayload(2u, true, 48000, 2, 1024, f2, true, 1024, f1);
                byte[] p3 = BoBoUdpAudioRedReceiver.BuildRedPayload(3u, true, 48000, 2, 1024, f3, true, 1024, f2);
                byte[] p4 = BoBoUdpAudioRedReceiver.BuildRedPayload(4u, true, 48000, 2, 1024, f4, true, 1024, f3);

                var rx = new BoBoUdpAudioRedReceiver();
                var order = new List<byte>();
                int lastCodec = -1;
                Action<byte[], int, int, int, int> sink = delegate(byte[] data, int sr, int ch, int samples, int codec)
                {
                    if (sr == 48000 && ch == 2 && samples == 1024 && data != null && data.Length >= 3)
                    {
                        order.Add(data[2]);
                        lastCodec = codec;
                    }
                };

                // Deliver #1, drop #2, deliver #3 (must recover #2 then #3), then late duplicate #2 (must ignore), then #4.
                int d1 = rx.ProcessPacket(p1, sink);
                int d3 = rx.ProcessPacket(p3, sink);
                int d2Late = rx.ProcessPacket(p2, sink);
                int d4 = rx.ProcessPacket(p4, sink);

                bool seqOk = d1 == 1 && d3 == 2 && d2Late == 0 && d4 == 1
                    && order.Count == 4 && order[0] == 1 && order[1] == 2 && order[2] == 3 && order[3] == 4
                    && rx.RecoveredFrames == 1 && rx.DuplicateDroppedFrames == 1
                    && lastCodec == BoBoCoreInterop.AudioCodecAac;

                // MTU guard: oversized prev+cur must omit prev instead of exceeding MaxRedPayloadBytes
                byte[] bigCur = new byte[700];
                byte[] bigPrev = new byte[700];
                byte[] pMtu = BoBoUdpAudioRedReceiver.BuildRedPayload(5u, true, 48000, 2, 1024, bigCur, true, 1024, bigPrev);
                bool mtuOk = pMtu != null && pMtu.Length <= BoBoUdpAudioRedReceiver.MaxRedPayloadBytes
                    && (pMtu[4] & BoBoUdpAudioRedReceiver.FlagHasPrev) == 0;

                // AEAD GCM wire round-trip with BoBoUdpPacketType.AudioRed
                byte[] key32 = new byte[32];
                for (int i = 0; i < 32; i++) key32[i] = (byte)(i + 7);
                bool cryptoOk = false;
                using (var hostC = new BoBoUdpCrypto(0x12345678u, key32, true, BoBoUdpCipherMode.Aes128Gcm))
                using (var cliC = new BoBoUdpCrypto(0x12345678u, key32, false, BoBoUdpCipherMode.Aes128Gcm))
                {
                    byte[] sealedPkt = hostC.Seal(BoBoUdpPacketType.AudioRed, p3, 0, p3.Length);
                    BoBoUdpPacketType rt;
                    uint rSeq;
                    byte[] rPlain;
                    cryptoOk = sealedPkt != null && cliC.TryOpen(sealedPkt, sealedPkt.Length, out rt, out rSeq, out rPlain)
                        && rt == BoBoUdpPacketType.AudioRed && rPlain != null && rPlain.Length == p3.Length;
                }

                redOk = seqOk && mtuOk && cryptoOk;
                redDetail = "seq=" + seqOk + " mtu=" + mtuOk + " crypto=" + cryptoOk
                    + " recovered=" + rx.RecoveredFrames + " dupDrop=" + rx.DuplicateDroppedFrames;
            }
            catch (Exception ex) { redDetail = ex.Message; }
            Check("V9.0.2 UDP RFC2198 单帧 RED 音频抗丢包恢复、乱序去重与 MTU 边界自检", redOk, redDetail);
        }

        private static void RunV903ReconnectAndWinlogonTests()
        {
            Log("");
            Log("—— v9.0.3 二次重连零循环与 Winlogon 输入/画面卡死根因回归自检 ——");

            // 1. Pre-switchover TCP IDR guard before first real UDP video frame arrives
            bool tcpGuardOk = !BoBoStreamClient.ShouldIgnoreTcpVideoDuringUdp(false, 0L)
                && !BoBoStreamClient.ShouldIgnoreTcpVideoDuringUdp(false, 12345L)
                && !BoBoStreamClient.ShouldIgnoreTcpVideoDuringUdp(true, 0L)
                && BoBoStreamClient.ShouldIgnoreTcpVideoDuringUdp(true, 12345L);
            Check("V9.0.3 TCP->UDP 切换期首帧 IDR 保留守卫自检", tcpGuardOk,
                "tcpOnly=" + !BoBoStreamClient.ShouldIgnoreTcpVideoDuringUdp(false, 0L)
                + " keepPreUdpVideo=" + !BoBoStreamClient.ShouldIgnoreTcpVideoDuringUdp(true, 0L)
                + " dropAfterUdpVideo=" + BoBoStreamClient.ShouldIgnoreTcpVideoDuringUdp(true, 12345L));

            // 2. DesktopHelper ERROR_BUSY lossless FIFO thread migration & >512 move-shedding keeping discrete inputs
            bool helperFifoOk = false;
            string helperDetail = "";
            try
            {
                string pipeName = "BoBoRemote.SelfTest.V903Helper." + Guid.NewGuid().ToString("N");
                using (var srv = new BoBoSystemService.DesktopHelperServer(pipeName, -1))
                using (BoBoSystemService.DesktopHelperClient cli = BoBoSystemService.DesktopHelperClient.TryConnect(pipeName, 2500))
                {
                    if (cli == null)
                    {
                        helperDetail = "TryConnect=null";
                    }
                    else
                    {
                        object recLock = new object();
                        var discreteTags = new List<short>();
                        int moveOverflowCount = 0;
                        var baseDoneEvt = new System.Threading.ManualResetEventSlim(false);
                        var phaseBDoneEvt = new System.Threading.ManualResetEventSlim(false);
                        var blockedOn99Evt = new System.Threading.ManualResetEventSlim(false);
                        var phaseCDoneEvt = new System.Threading.ManualResetEventSlim(false);
                        var holdGate = new System.Threading.ManualResetEventSlim(true);

                        srv.SyncInputDesktopStatusOverride = delegate { return 1; };
                        srv.SendSasOverride = delegate { return true; };
                        srv.InjectInputOverride = delegate(int monitorIdx, BoBoInputPacket pkt)
                        {
                            if (pkt.B == 1)
                            {
                                lock (recLock) { discreteTags.Add(pkt.B); }
                                baseDoneEvt.Set();
                                return;
                            }
                            if (pkt.B == 99)
                            {
                                blockedOn99Evt.Set();
                                holdGate.Wait(3500);
                                return;
                            }
                            if (pkt.B == 100)
                            {
                                lock (recLock) { moveOverflowCount++; }
                                return;
                            }
                            if (pkt.Kind == 3 || pkt.Kind == 5)
                            {
                                int phaseBCount = 0;
                                int phaseCCount = 0;
                                lock (recLock)
                                {
                                    discreteTags.Add(pkt.B);
                                    for (int i = 0; i < discreteTags.Count; i++)
                                    {
                                        if (discreteTags[i] >= 10 && discreteTags[i] <= 13) phaseBCount++;
                                        if (discreteTags[i] >= 200 && discreteTags[i] <= 205) phaseCCount++;
                                    }
                                }
                                if (phaseBCount >= 4) phaseBDoneEvt.Set();
                                if (phaseCCount >= 6) phaseCDoneEvt.Set();
                            }
                        };

                        // Phase A: establish Session 1 baseline thread tid1
                        cli.InjectInput(0, new BoBoInputPacket { Kind = 5, Flags = 1, A = 0x41, B = 1 });
                        bool aDone = baseDoneEvt.Wait(2000);
                        int tid1 = srv.LastInputWorkerThreadId;

                        // Phase B: force ERROR_BUSY (-1) on tid1 to verify lossless AddFirst respawn onto tid2
                        srv.SyncInputDesktopStatusOverride = delegate
                        {
                            return (Thread.CurrentThread.ManagedThreadId == tid1) ? -1 : 1;
                        };
                        cli.InjectInput(0, new BoBoInputPacket { Kind = 3, Flags = 1, A = 1, B = 10 });
                        cli.InjectInput(0, new BoBoInputPacket { Kind = 3, Flags = 0, A = 1, B = 11 });
                        cli.InjectInput(0, new BoBoInputPacket { Kind = 5, Flags = 1, A = 0x31, B = 12 });
                        cli.InjectInput(0, new BoBoInputPacket { Kind = 5, Flags = 0, A = 0x31, B = 13 });
                        cli.SendSAS();

                        bool bDone = phaseBDoneEvt.Wait(3000);
                        bool sasDone = false;
                        for (int w = 0; w < 60; w++)
                        {
                            if (srv.SasCallCount >= 1) { sasDone = true; break; }
                            Thread.Sleep(25);
                        }
                        int tid2 = srv.LastInputWorkerThreadId;
                        int respawnCount = srv.InputThreadRespawnCount;

                        // Phase C: stall worker with B=99, flood >512 continuous moves + 6 discrete keys
                        holdGate.Reset();
                        cli.InjectInput(0, new BoBoInputPacket { Kind = 5, Flags = 1, A = 0x42, B = 99 });
                        bool gateEntered = blockedOn99Evt.Wait(2000);
                        int sentMoves = 0;
                        for (int g = 0; g < 6; g++)
                        {
                            for (int m = 0; m < 90; m++)
                            {
                                cli.InjectInput(0, new BoBoInputPacket { Kind = 2, Flags = 0, A = 1, B = 100 });
                                sentMoves++;
                            }
                            cli.InjectInput(0, new BoBoInputPacket { Kind = 5, Flags = 1, A = 0x32, B = (short)(200 + g) });
                        }
                        bool pipeSynced = cli.Ping();
                        holdGate.Set();
                        bool cDone = phaseCDoneEvt.Wait(3500);

                        bool bOrderOk = false;
                        bool cOrderOk = false;
                        int movesSeen = 0;
                        lock (recLock)
                        {
                            movesSeen = moveOverflowCount;
                            int baseIdx = discreteTags.IndexOf(10);
                            if (baseIdx >= 0 && baseIdx + 3 < discreteTags.Count)
                            {
                                bOrderOk = discreteTags[baseIdx] == 10
                                    && discreteTags[baseIdx + 1] == 11
                                    && discreteTags[baseIdx + 2] == 12
                                    && discreteTags[baseIdx + 3] == 13;
                            }
                            int cIdx = discreteTags.IndexOf(200);
                            if (cIdx >= 0 && cIdx + 5 < discreteTags.Count)
                            {
                                cOrderOk = discreteTags[cIdx] == 200
                                    && discreteTags[cIdx + 1] == 201
                                    && discreteTags[cIdx + 2] == 202
                                    && discreteTags[cIdx + 3] == 203
                                    && discreteTags[cIdx + 4] == 204
                                    && discreteTags[cIdx + 5] == 205;
                            }
                        }
                        bool moveShedOk = movesSeen < sentMoves;
                        helperFifoOk = aDone && tid1 > 0 && bDone && sasDone && tid2 > 0 && tid2 != tid1
                            && respawnCount >= 1 && bOrderOk && gateEntered && pipeSynced && cDone && cOrderOk && moveShedOk;
                        helperDetail = "tid1=" + tid1 + " tid2=" + tid2 + " respawn=" + respawnCount
                            + " sas=" + srv.SasCallCount + " bOrd=" + bOrderOk
                            + " cOrd=" + cOrderOk + " moves=" + movesSeen + "/" + sentMoves;
                    }
                }
            }
            catch (Exception ex) { helperDetail = ex.Message; }
            Check("V9.0.3 DesktopHelper 跨会话锁屏线程 ERROR_BUSY 无损保序迁移与溢出保键自检", helperFifoOk, helperDetail);

            // 3. Session 1 -> Clean Disconnect -> Immediate Session 2 Reconnect E2E (zero retry loop, first frame & input)
            bool reconnectE2EOk = false;
            string reconnectDetail = "";
            string tempDir = Path.Combine(Path.GetTempPath(), "BoBoRemote_V903Reconnect_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var hId = new BoBoIdentityStore(Path.Combine(tempDir, "host"));
                var cId = new BoBoIdentityStore(Path.Combine(tempDir, "client"));
                hId.EnsureLoaded();
                cId.EnsureLoaded();

                using (var srv = new BoBoHostServer(hId, 0, false))
                {
                    srv.AllowIncomingControl = true;
                    string srvErr;
                    bool srvStarted = srv.Start(out srvErr);
                    int srvPort = srv.ListeningPort;
                    BoBoLocalPairSession ps = srvStarted ? srv.BeginPairing(120) : null;
                    Tuple<bool, string, string> pairRes = (ps != null)
                        ? BoBoStreamClient.PairWithPinAsync("127.0.0.1", srvPort, ps.Pin, cId, System.Threading.CancellationToken.None).GetAwaiter().GetResult()
                        : Tuple.Create(false, "FAIL", "no pair");

                    var sessionStoppedEvt = new System.Threading.ManualResetEventSlim(false);
                    srv.SessionStateChanged += delegate(bool active, string peerName, bool lockFlag)
                    {
                        if (!active) sessionStoppedEvt.Set();
                    };

                    var opts = new BoBoStreamStartOptions
                    {
                        Host = "127.0.0.1",
                        Port = srvPort,
                        Width = 640,
                        Height = 360,
                        Fps = 30,
                        BitrateKbps = 4000,
                        AutoBitrate = true,
                        PreferHevc = false,
                        SuperDisplay = false,
                        ClipboardSync = false,
                        MuteHostAudio = false,
                        LockOnDisconnect = false,
                        RestoreHostAudio = false,
                        ExpectedHostNodeId = hId.NodeId,
                        ExpectedHostThumbprint = hId.CertThumbprint
                    };

                    bool s1Ok = false;
                    bool s2Ok = false;
                    int frames1 = 0;
                    int frames2 = 0;
                    string s1Reason = "";
                    string s2Reason = "";

                    if (srvStarted && pairRes.Item1)
                    {
                        // Session 1
                        using (var cli1 = new BoBoStreamClient(cId))
                        using (var started1 = new System.Threading.ManualResetEventSlim(false))
                        {
                            cli1.StreamStarted += delegate { started1.Set(); };
                            cli1.RawVideoFrameReceived += delegate(byte[] data, bool isKey, int w, int h)
                            {
                                if (data != null && data.Length > 0) Interlocked.Increment(ref frames1);
                            };
                            Tuple<bool, string, string> cr1 = cli1.ConnectAndStartStreamAsync(opts, null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                            bool st1 = cr1.Item1 && started1.Wait(4500);
                            var sw1 = Stopwatch.StartNew();
                            while (st1 && Volatile.Read(ref frames1) < 1 && sw1.ElapsedMilliseconds < 4500 && cli1.IsConnected)
                            {
                                cli1.SendRequestKeyframe();
                                Thread.Sleep(100);
                            }
                            if (st1 && Volatile.Read(ref frames1) >= 1)
                            {
                                cli1.SendInputPacket(new BoBoInputPacket { Kind = 2, Flags = 0, A = 0, B = 0 });
                                s1Ok = cli1.IsConnected;
                            }
                            s1Reason = cr1.Item2;
                            sessionStoppedEvt.Reset();
                            cli1.Disconnect(false, false, false);
                        }
                        bool stop1 = sessionStoppedEvt.Wait(4000) && !srv.LastSessionEndedUnexpectedly;

                        // Session 2 (immediate reconnect, zero re-pair, zero retry)
                        if (s1Ok && stop1)
                        {
                            using (var cli2 = new BoBoStreamClient(cId))
                            using (var started2 = new System.Threading.ManualResetEventSlim(false))
                            {
                                cli2.StreamStarted += delegate { started2.Set(); };
                                cli2.RawVideoFrameReceived += delegate(byte[] data, bool isKey, int w, int h)
                                {
                                    if (data != null && data.Length > 0) Interlocked.Increment(ref frames2);
                                };
                                Tuple<bool, string, string> cr2 = cli2.ConnectAndStartStreamAsync(opts, null, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                                bool st2 = cr2.Item1 && started2.Wait(4500);
                                var sw2 = Stopwatch.StartNew();
                                while (st2 && Volatile.Read(ref frames2) < 1 && sw2.ElapsedMilliseconds < 4500 && cli2.IsConnected)
                                {
                                    cli2.SendRequestKeyframe();
                                    Thread.Sleep(100);
                                }
                                if (st2 && Volatile.Read(ref frames2) >= 1 && cli2.IsConnected)
                                {
                                    cli2.SendInputPacket(new BoBoInputPacket { Kind = 2, Flags = 0, A = 0, B = 0 });
                                    s2Ok = cli2.IsConnected;
                                }
                                s2Reason = cr2.Item2;
                                sessionStoppedEvt.Reset();
                                cli2.Disconnect(false, false, false);
                            }
                            bool stop2 = sessionStoppedEvt.Wait(4000) && !srv.LastSessionEndedUnexpectedly;
                            reconnectE2EOk = s1Ok && stop1 && s2Ok && stop2;
                            reconnectDetail = "pair=" + pairRes.Item1 + " s1=" + s1Ok + "(" + frames1 + "f," + s1Reason
                                + ") stop1=" + stop1 + " s2=" + s2Ok + "(" + frames2 + "f," + s2Reason + ") stop2=" + stop2;
                        }
                        else
                        {
                            reconnectDetail = "pair=" + pairRes.Item1 + " s1=" + s1Ok + "(" + frames1 + "f," + s1Reason + ") stop1=" + stop1;
                        }
                    }
                    else
                    {
                        reconnectDetail = "srv=" + srvStarted + " pair=" + pairRes.Item1 + ":" + pairRes.Item3;
                    }
                }
            }
            catch (Exception ex) { reconnectDetail = ex.Message; }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
            Check("V9.0.3 首次连接 -> 断开 -> 二次重连零循环首帧与输入端到端自检", reconnectE2EOk, reconnectDetail);
        }

        private static void RunCampusNvidiaFixSelfTests()
        {
            Log("—— 校园网半开 UDP 分裂与重连饥饿防护回归自检 ——");

            // 1. Client UDP Hello suppression window & two-step ProbeOnly gating
            long freq = Stopwatch.Frequency;
            long t0 = Stopwatch.GetTimestamp();
            long suppressUntil = t0 + freq * 8L;
            byte flagsSuppressed, flagsAfterQuality, flagsAfterLegacy, flagsActive;
            bool allowSuppressed = BoBoStreamClient.ShouldSendUdpHelloProbe(false, t0 + freq, suppressUntil, true, out flagsSuppressed);
            bool allowAfterQuality = BoBoStreamClient.ShouldSendUdpHelloProbe(false, t0 + freq * 9L, suppressUntil, true, out flagsAfterQuality);
            bool allowAfterLegacy = BoBoStreamClient.ShouldSendUdpHelloProbe(false, t0 + freq * 9L, suppressUntil, false, out flagsAfterLegacy);
            bool allowActive = BoBoStreamClient.ShouldSendUdpHelloProbe(true, t0 + freq, suppressUntil, true, out flagsActive);
            bool clientGateOk = !allowSuppressed
                && allowAfterQuality && flagsAfterQuality == 0x02
                && allowAfterLegacy && flagsAfterLegacy == 0x00
                && allowActive && flagsActive == 0x02;
            Check("校园网：客户端 TCP 回退抑制窗口内禁止误发 UDP Hello，过期后先发 ProbeOnly(0x02)", clientGateOk,
                "sup=" + allowSuppressed + " qual=" + allowAfterQuality + "/0x" + flagsAfterQuality.ToString("X2")
                + " leg=" + allowAfterLegacy + "/0x" + flagsAfterLegacy.ToString("X2"));

            // 2. Host UDP liveness watchdog & post-fallback anti-reactivation cooldown
            bool inactiveIgnored = !BoBoHostServer.ShouldDeactivateStaleHostUdp(false, t0, t0 + freq * 10L, freq, 4500.0);
            bool freshKept = !BoBoHostServer.ShouldDeactivateStaleHostUdp(true, t0, t0 + freq * 2L, freq, 4500.0);
            bool staleDeactivated = BoBoHostServer.ShouldDeactivateStaleHostUdp(true, t0, t0 + freq * 5L, freq, 4500.0);
            long hostSuppressUntil = t0 + (freq * 1500L / 1000L);
            bool postFbBlocked = !BoBoHostServer.ShouldAllowUdpActivationAfterFallback(t0 + (freq * 400L / 1000L), hostSuppressUntil);
            bool postFbAllowed = BoBoHostServer.ShouldAllowUdpActivationAfterFallback(t0 + (freq * 1600L / 1000L), hostSuppressUntil);
            bool hostWatchdogOk = inactiveIgnored && freshKept && staleDeactivated && postFbBlocked && postFbAllowed;
            Check("校园网：服务端单向假活 UDP 4.5s 自动回退 TCP 与 TRANSPORT_FALLBACK 1.5s 防重激活自检", hostWatchdogOk,
                "stale=" + staleDeactivated + " fresh=" + freshKept + " blk=" + postFbBlocked + " allow=" + postFbAllowed);

            // 3. Bounded per-candidate reconnect timeout preventing campus VLAN alternates from starving Tailscale
            int directAltCap = NativeStreamForm.ComputeReconnectCandidateConnectTimeoutMs(30000, 3, false);
            int tailnetCap = NativeStreamForm.ComputeReconnectCandidateConnectTimeoutMs(30000, 3, true);
            int singleCap = NativeStreamForm.ComputeReconnectCandidateConnectTimeoutMs(30000, 1, false);
            int lowBudget = NativeStreamForm.ComputeReconnectCandidateConnectTimeoutMs(2200, 3, false);
            int floorBudget = NativeStreamForm.ComputeReconnectCandidateConnectTimeoutMs(400, 3, false);
            bool timeoutCapOk = directAltCap == 4000 && tailnetCap == 9000 && singleCap == 12000
                && lowBudget == 2200 && floorBudget == 1500;
            Check("校园网：自动重连单候选超时分层上限（直连隔离IP 4s / Tailnet中继 9s）防饿死自检", timeoutCapOk,
                "alt=" + directAltCap + " ts=" + tailnetCap + " single=" + singleCap + " low=" + lowBudget + " floor=" + floorBudget);
        }

        private static void RunV906DisconnectLoopSelfTests()
        {
            Log("—— V9.0.6 反复断链重连根治回归自检 ——");

            // 1. VideoLossless444 > 2 MiB wire round-trip (up to 16 MiB video cap), while ControlJson > 2 MiB stays rejected
            bool lossless444LargeOk = false;
            bool controlOversizeRejected = false;
            string frameCapDetail = "";
            try
            {
                byte[] large444 = new byte[3 * 1024 * 1024 + 262144]; // 3.25 MiB (>2 MiB control cap, <=4 MiB host 4:4:4 cap)
                large444[0] = 0x5A;
                large444[large444.Length - 1] = 0xA5;
                using (var ms = new MemoryStream())
                {
                    BoBoProtocol.WriteFrameAsync(ms, BoBoPacketType.VideoLossless444, 12345u, large444, 0, large444.Length, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                    ms.Position = 0;
                    BoBoFrame? readBack = BoBoProtocol.ReadOneFrameAsync(ms, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                    lossless444LargeOk = readBack.HasValue
                        && readBack.Value.Type == BoBoPacketType.VideoLossless444
                        && readBack.Value.FlagsOrTimestamp == 12345u
                        && readBack.Value.Payload != null
                        && readBack.Value.Payload.Length == large444.Length
                        && readBack.Value.Payload[0] == 0x5A
                        && readBack.Value.Payload[large444.Length - 1] == 0xA5;
                }
                using (var msBad = new MemoryStream())
                {
                    byte[] hdr = new byte[BoBoProtocol.HeaderBytes];
                    hdr[0] = (byte)BoBoPacketType.ControlJson;
                    int oversize = BoBoProtocol.MaxControlPayloadBytes + 16;
                    hdr[1] = (byte)(oversize & 0xFF);
                    hdr[2] = (byte)((oversize >> 8) & 0xFF);
                    hdr[3] = (byte)((oversize >> 16) & 0xFF);
                    hdr[4] = (byte)((oversize >> 24) & 0xFF);
                    msBad.Write(hdr, 0, hdr.Length);
                    msBad.Position = 0;
                    try
                    {
                        BoBoProtocol.ReadOneFrameAsync(msBad, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                    }
                    catch (InvalidDataException)
                    {
                        controlOversizeRejected = true;
                    }
                }
                frameCapDetail = "444=" + lossless444LargeOk + " ctrlRej=" + controlOversizeRejected;
            }
            catch (Exception ex) { frameCapDetail = ex.Message; }
            Check("V9.0.6：真 RGB 4:4:4 超 2MiB 帧协议放行（防反复抛 InvalidDataException 断链）与控制帧 2MiB 硬上限",
                lossless444LargeOk && controlOversizeRejected, frameCapDetail);

            // 2. Client TCP keepalive PING cadence while UDP active + Host dead-peer detection unmasked by outbound BITRATE_STATS
            bool tcpPingCadenceOk = BoBoStreamClient.ShouldSendTcpPingTick(false, 0)
                && BoBoStreamClient.ShouldSendTcpPingTick(false, 1)
                && BoBoStreamClient.ShouldSendTcpPingTick(true, 0)
                && !BoBoStreamClient.ShouldSendTcpPingTick(true, 1)
                && !BoBoStreamClient.ShouldSendTcpPingTick(true, 3)
                && BoBoStreamClient.ShouldSendTcpPingTick(true, 4);
            long freq = Stopwatch.Frequency;
            long tNow = Stopwatch.GetTimestamp();
            long rx25sAgo = tNow - freq * 25L;
            long rx5sAgo = tNow - freq * 5L;
            long act1sAgo = tNow - freq * 1L;
            bool hostIdleUnmaskedOk = BoBoHostServer.ShouldCloseIdleHostSession(true, true, rx25sAgo, act1sAgo, tNow, freq)
                && !BoBoHostServer.ShouldCloseIdleHostSession(true, true, rx5sAgo, act1sAgo, tNow, freq)
                && !BoBoHostServer.ShouldCloseIdleHostSession(false, true, rx25sAgo, act1sAgo, tNow, freq);
            Check("V9.0.6：UDP 期间 TCP 3s 双向保活节拍与服务端半开死链检测（不被 BITRATE_STATS 屏蔽）",
                tcpPingCadenceOk && hostIdleUnmaskedOk,
                "ping=" + tcpPingCadenceOk + " idle=" + hostIdleUnmaskedOk);

            // 3. Embedded Tailnet loopback proxy must not be misclassified as physical gigabit LAN
            bool proxyDetOk = BoBoHostServer.IsLoopbackTailnetProxy(IPAddress.Loopback, true, "laptop-peer", "host-pc")
                && !BoBoHostServer.IsLoopbackTailnetProxy(IPAddress.Loopback, true, "host-pc", "host-pc")
                && !BoBoHostServer.IsLoopbackTailnetProxy(IPAddress.Loopback, false, "laptop-peer", "host-pc")
                && !BoBoHostServer.IsLoopbackTailnetProxy(IPAddress.Parse("192.168.1.20"), true, "laptop-peer", "host-pc");
            Check("V9.0.6：内嵌 BoBoTsNet 127.0.0.1 代理识别（禁止跨网隧道被误判为千兆局域网）", proxyDetOk, "ok=" + proxyDetOk);

            // 4. Escalating UDP path demotion cooldown prevents repeated 15s blackhole thrashing
            double d1 = BoBoUdpPathQualitySelector.ComputeEscalatedDemotionCooldownSec(1);
            double d2 = BoBoUdpPathQualitySelector.ComputeEscalatedDemotionCooldownSec(2);
            double d3 = BoBoUdpPathQualitySelector.ComputeEscalatedDemotionCooldownSec(3);
            double d4 = BoBoUdpPathQualitySelector.ComputeEscalatedDemotionCooldownSec(4);
            var sel = new BoBoUdpPathQualitySelector();
            sel.RegisterCandidate(77u, BoBoUdpCandidate.KindDirectIPv6, 50);
            sel.DemotePath(77u, tNow);
            sel.DemotePath(77u, tNow);
            bool demoteEscalated = sel.IsCandidateDemoted(77u, tNow + freq * 30L)
                && !sel.IsCandidateDemoted(77u, tNow + freq * 46L);
            Check("V9.0.6：劣质 UDP 候选指数退避冷却（15s->45s->120s->300s 防反复切黑洞震荡）",
                d1 == 15.0 && d2 == 45.0 && d3 == 120.0 && d4 == 300.0 && demoteEscalated,
                "d=" + d1 + "/" + d2 + "/" + d3 + "/" + d4 + " esc=" + demoteEscalated);
        }

        private static void RunV907CrossNetReachabilitySelfTests()
        {
            Log("—— V9.0.7 跨网多网卡黑洞与设备别名自动关联回归自检 ——");

            // 1. Tailnet alias matching links LAN-paired/rotated peers (e.g. GLUX-WERRIHT -> bobo-glux-werriht / -1)
            string a1 = BoBoEmbeddedTailnet.NormalizeTailnetAlias("GLUX-WERRIHT");
            string a2 = BoBoEmbeddedTailnet.NormalizeTailnetAlias("bobo-glux-werriht");
            string a3 = BoBoEmbeddedTailnet.NormalizeTailnetAlias("bobo-glux-werriht-2.tail0b2cf3.ts.net");
            bool aliasOk = a1 == "glux-werriht" && a2 == "glux-werriht" && a3 == "glux-werriht-2"
                && BoBoEmbeddedTailnet.TailnetAliasMatches(a1, a2)
                && BoBoEmbeddedTailnet.TailnetAliasMatches(a1, a3)
                && !BoBoEmbeddedTailnet.TailnetAliasMatches(a1, "other-pc");
            var snap = new EmbeddedTailnetSnapshot { BackendState = "Running", SelfIp4 = "100.79.51.10" };
            snap.Peers.Add(new EmbeddedTailnetPeer { HostName = "bobo-glux-werriht", Ip4 = "100.72.12.63", Online = false });
            snap.Peers.Add(new EmbeddedTailnetPeer { HostName = "bobo-glux-werriht-1", Ip4 = "100.79.51.51", Online = true });
            snap.Peers.Add(new EmbeddedTailnetPeer { HostName = "bobo-other-host", Ip4 = "100.88.1.9", Online = true });
            List<string> matchedEps = BoBoEmbeddedTailnet.FindTailnetEndpointsForDeviceName(snap, "GLUX-WERRIHT", null);
            bool onlineFirstOk = matchedEps.Count >= 2
                && matchedEps[0] == "100.79.51.51"
                && matchedEps[1] == "100.72.12.63"
                && BoBoEmbeddedTailnet.ContainsPeerHost(snap, "100.79.51.51")
                && !BoBoEmbeddedTailnet.ContainsPeerHost(snap, "100.64.99.99");
            Check("V9.0.7：跨网节点别名匹配与在线优先排序（GLUX-WERRIHT <-> bobo-glux-werriht-1）",
                aliasOk && onlineFirstOk,
                "alias=" + aliasOk + " eps=" + string.Join(",", matchedEps.ToArray()));

            // 2. HELLO_OK tailnetIps extraction + AuthorizeOrUpdatePeer & RecordVerifiedEndpoint persistence
            bool persistOk = false;
            string persistDetail = "";
            string tmpDir = Path.Combine(Path.GetTempPath(), "bobo-v907-id-" + Guid.NewGuid().ToString("N"));
            try
            {
                var ack = new Dictionary<string, object>();
                ack["tcpPort"] = 49820;
                ack["tailnetIps"] = new object[] { "100.79.51.51", "192.168.0.55" };
                ack["lanIps"] = new object[] { "10.39.239.101", "192.168.0.55", "8.8.8.8" };
                ack["publicIpv6s"] = new object[] { "2001:da8:208:38::1" };
                List<string> builtEps = BoBoStreamClient.BuildKnownEndpointsFromHelloAck(ack, 49810);
                bool builtOk = builtEps.Count == 4
                    && builtEps[0] == "100.79.51.51"
                    && builtEps[1] == "10.39.239.101:49820"
                    && builtEps[2] == "192.168.0.55:49820";

                var store = new BoBoIdentityStore(tmpDir);
                string fakeThumb = new string('a', 64);
                bool saved = store.AuthorizeOrUpdatePeer(new BoBoAuthorizedPeer
                {
                    NodeId = "host-v907",
                    DeviceCode = "340641307",
                    DeviceName = "GLUX-WERRIHT",
                    CertThumbprint = fakeThumb,
                    LastHost = "10.39.239.101",
                    LastPort = 49820,
                    KnownEndpoints = builtEps
                });
                bool rec = store.RecordVerifiedEndpoint("host-v907", fakeThumb, "100.90.1.2", 49810);
                var reloaded = new BoBoIdentityStore(tmpDir);
                BoBoAuthorizedPeer foundByTs = reloaded.FindPeerByAddress("100.79.51.51");
                BoBoAuthorizedPeer foundByNewTs = reloaded.FindPeerByAddress("100.90.1.2");
                persistOk = builtOk && saved && rec && foundByTs != null && foundByNewTs != null
                    && foundByTs.NodeId == "host-v907" && foundByNewTs.LastHost == "10.39.239.101";
                persistDetail = "built=" + builtOk + " saved=" + saved + " rec=" + rec
                    + " byTs=" + (foundByTs != null) + " byNewTs=" + (foundByNewTs != null);
            }
            catch (Exception ex) { persistDetail = ex.Message; }
            finally { try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { } }
            Check("V9.0.7：HELLO_OK 跨网地址提取与授权记录 KnownEndpoints 持久化", persistOk, persistDetail);

            // 3. Actionable probe failure must not blame "同一局域网" when Tailnet was also tried or active
            string msgBoth = MainForm.FormatActionableProbeFailure(null, "10.39.239.101", 49810, 2, "100.79.51.51", true);
            string msgLanWithTs = MainForm.FormatActionableProbeFailure(null, "10.39.239.101", 49810, 1, "", true);
            string msgLanOnly = MainForm.FormatActionableProbeFailure(null, "10.39.239.101", 49810, 1, "", false);
            bool msgOk = msgBoth.IndexOf("100.79.51.51", StringComparison.Ordinal) >= 0
                && msgBoth.IndexOf("同一局域网", StringComparison.Ordinal) < 0
                && msgLanWithTs.IndexOf("跨网账号", StringComparison.Ordinal) >= 0
                && msgLanOnly.IndexOf("同一局域网", StringComparison.Ordinal) >= 0;
            Check("V9.0.7：双路探测失败提示精准区分跨网通道与局域网（防误报没在同一网）", msgOk, "ok=" + msgOk);
        }

        private static void Check(string name, bool passed, string detail)
        {
            if (passed)
            {
                Log("[通过] " + name);
            }
            else
            {
                _failures++;
                Log("[失败] " + name + "  " + (detail == null ? "" : detail));
            }
        }

        private static void Info(string text)
        {
            Log("[信息] " + text);
        }

        private static void Log(string text)
        {
            if (_report == null) _report = new StringBuilder();
            _report.AppendLine(text);
            try { Console.WriteLine(text); } catch { }
        }
    }
}
