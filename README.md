<p align="center">
  <img src="assets/bobo-logo.png" alt="BoBo Remote logo" width="152" />
</p>

<h1 align="center">BoBo Remote · BoBo远程</h1>

<p align="center">
  <strong>开源、免账号、直连优先的四端低延迟远程桌面与加密传文件方案</strong><br />
  <sub>Windows · Android · macOS · iOS / iPadOS · BoBo6.2 协议 + 2.8K/4K @ 240Hz 硬件 H.265 + GPU CAS 锐化 + AES-128-GCM UDP · MIT 开源</sub>
</p>

<p align="center">
  <a href="README.md"><img src="https://img.shields.io/badge/%E8%AF%AD%E8%A8%80-%E7%AE%80%E4%BD%93%E4%B8%AD%E6%96%87-dc2626" alt="简体中文"></a>
  <a href="README.en.md"><img src="https://img.shields.io/badge/Language-English-2563eb" alt="English"></a>
</p>

<p align="center">
  <a href="https://github.com/Gluxggg/BoBo-Remote/actions/workflows/ci.yml"><img src="https://github.com/Gluxggg/BoBo-Remote/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/Gluxggg/BoBo-Remote/releases/latest"><img src="https://img.shields.io/github/v/release/Gluxggg/BoBo-Remote?label=release&color=337aff" alt="Release"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue.svg" alt="MIT License"></a>
  <img src="https://img.shields.io/badge/platforms-Windows%20%7C%20Android%20%7C%20macOS%20%7C%20iOS-0ea5e9" alt="Platforms">
  <a href="protocol/BOBO6-SPEC.md"><img src="https://img.shields.io/badge/protocol-BoBo6.2%20%C2%B7%20TLS%201.2%20%2B%20AES--GCM-2e4ecb" alt="BoBo6.2 Protocol"></a>
</p>

---

**BoBo Remote（BoBo远程）** 是一款从零自主研发、MIT 开源的四端原生远程桌面与加密文件传输软件：包含 **Windows（C++17 原生媒体内核 + 纯 Go `tsnet` + C# WinForms）**、**Android（Kotlin + Jetpack Compose）** 与 **macOS / iOS / iPadOS（Swift / SwiftUI）**。四端共享同一套确定性二进制协议 [**BoBo6.2**](protocol/BOBO6-SPEC.md) 与跨语言测试向量 [`golden-vectors.json`](protocol/golden-vectors.json)，**无需注册 BoBo 官方账号**，安装包**不含任何外置第三方远程桌面引擎二进制**。

### 核心速览（`v9.0.7`）

- **双端登录却提示「不在同一局域网」跨网不可达根因修复（`v9.0.7` 稳定性热修）**：
  - **内置 `BoBoTsNet` 多网卡黑洞消除与 DERP 自动代理回退（[main.go](native/bobo-tsnet/main.go)）**：纯用户态 `tsnet` 启动即调用 `netns.SetEnabled(false)`，彻底避免 Windows 将 DERP TCP 与 WireGuard UDP 强绑到低跃点失效网卡（如无外网 USB 共享/虚拟网卡）造成全量 DERP 超时假活；同时保留直连优先策略，连续 3 次 DERP 直连失败自动切换至可用本地代理兜底，代理同样失败则自动回退直连。
  - **跨网地址持久化、设备别名自动关联与快照防竞态（[BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) · [BoBoIdentity.cs](src/Backend/BoBoIdentity.cs) · [BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs) · [BoBoEmbeddedTailnet.cs](src/Backend/BoBoEmbeddedTailnet.cs) · [MainForm.Connection.cs](src/MainForm.Connection.cs) · [MainForm.Devices.cs](src/MainForm.Devices.cs)）**：`HELLO_OK` 新增广播 `tailnetIps` 并写入 `KnownEndpoints`；已授权设备连接与列表构建自动关联同名在线跨网节点（受 `NodeId` + 证书指纹强钉扎保护，兼容重新登录后的 IP 轮换与 `-1/-2` 重名后缀）；按需刷新陈旧跨网快照消除 12 秒盲窗；双路探测全败时精准提示跨网状态，不再误报“请确认双端处于同一局域网”。

- **全链路反反复复断链重连根治（`v9.0.6` 稳定性热修）**：
  - **4:4:4 帧上限放行与控制通道长连接保活（[BoBoProtocol.cs](src/Backend/BoBoProtocol.cs) · [BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs) · [BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) · [main.go](native/bobo-tsnet/main.go) · [main.go](tools/bobo-relay/main.go)）**：将 `VideoLossless444` 纳入 16 MiB 视频帧配额消除静止 85ms 后 2 MiB 错杀；UDP 活跃期保持 3s 轻量化 TCP `PING` 与 `BoBoTsNet`/`bobo-relay` 15s TCP KeepAlive；宿主空闲看门狗改以真实入站心跳判活，写失败即刻感知并支持同 peer 秒级无缝顶替。
  - **内置 Tailnet 代理识别、UDP 退避升级与编解码恢复闭环（[BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) · [BoBoUdpTransport.cs](src/Backend/BoBoUdpTransport.cs) · [NativeStreamForm.cs](src/NativeStreamForm.cs) · [mf_encoder.cpp](native/bobo-core/src/mf_encoder.cpp)）**：修正内置 `BoBoTsNet` `127.0.0.1` 代理被误判为千兆局域网导致 50 Mbps 洪泛的问题；UDP 失败冷却由固定 15s 升级为 `15s -> 45s -> 120s -> 300s` 指数退避并修复 `dropUntilKeyframe` 限流死锁与 Windows `WSAECONNRESET` 误杀 UDP 桥；窗口最小化不误触发断流重连，卡顿 8.5s 优先会话内回退 TCP 并补发关键帧，同时完善 HEVC IRAP（16..21）识别与强制 IDR 重试。

- **校园网半开 UDP 分裂与双 NVIDIA GPU（NVENC / D3D11VA）首帧停滞根因修复（`v9.0.5` 稳定性热修）**：
  - **校园网半开 UDP 分裂与假活回收（[BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs) · [BoBoHostServer.cs](src/Backend/BoBoHostServer.cs)）**：抑制窗口内阻断误探测、`ProbeOnly` 先探后选路、服务端 `4.5s` 单向假活自动回退 TCP 与 `TRANSPORT_FALLBACK` `1.5s` 防重激活，并即时补发关键帧。
  - **多隔离网卡重连预算防饿死（[NativeStreamForm.cs](src/NativeStreamForm.cs)）**：自动重连单候选分层超时（非 Tailnet/中继备选 `4s`、Tailnet/中继 `9s`、单候选 `12s`），避免耗尽 `45s` 总重连预算。
  - **NVIDIA NVENC 异步 MFT 与 D3D11VA 首帧修复（[mf_encoder.cpp](native/bobo-core/src/mf_encoder.cpp) · [bobo_core.cpp](native/bobo-core/src/bobo_core.cpp) · [mf_decoder.cpp](native/bobo-stream-player/src/mf_decoder.cpp)）**：移除动态分辨率模式与热调码率改质操作，新增 IDR 前队列排空与多帧独立吐出队列，并在 D3D11VA 硬解收到 `MF_E_TRANSFORM_STREAM_CHANGE` 后重试拉取首帧。

- **前端全页面居中、50 / 50 对称、加粗字阶与防拥挤视觉精修（`v9.0.4` 界面打磨）**：
  - **顶栏胶囊窗体真居中与宽屏居中收口（[RemoteTheme.cs](src/RemoteTheme.cs) · [MainForm.Pages.cs](src/MainForm.Pages.cs)）**：`StudioTopNav` 按窗体中线光学真居中（消除右侧控件组引起的偏左偏移），微调顶栏本机胶囊与品牌区比例并增强下拉箭头与选项卡在浅白卡片上的对比度；`CreatePage` 对工作台/互助/设备详情（`1240px`）与偏好设置（`900px`）设定宽屏居中最大宽度；统一强化设置项标题、更新策略、本机诊断版本、按钮与 `Badge`（`9pt Bold`）以及 `20pt Bold` 4 位配对码方块字阶；修复获焦/已创建句柄输入框的占位符显示并对齐设置左栏底部的「关于 BoBo远程」图标。
  - **工作台 Bento 网格、互助连控与设备控制台严格对称（[MainForm.Devices.cs](src/MainForm.Devices.cs) · [MainForm.cs](src/MainForm.cs) · [MainForm.Display.cs](src/MainForm.Display.cs)）**：精简工作台直连栏并放宽卡片间距（`16dp`）与留白，补齐空状态居中徽标及「检测中…」角标圆点；「互助连控」与「设备控制台」均改为严格的 `50% / 50%` 等高分栏，「连接伙伴设备」直接展示线路/画质控制并与左卡 `56px` 底部栏齐平，彻底消除指纹截断、协议摘要省略号与底部大块空白。

- **彻底修复“断开后二次重连循环 + 解锁密码界面冻住不动”（`v9.0.3` 关键稳定性热修）**：
  - **TCP→UDP 切换期首帧 IDR 保留守卫（[BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs) · [BoBoClient.kt](android/app/src/main/java/com/bobo/remote/network/BoBoClient.kt) · [BoBoClient.swift](apple/BoBoAppleCore/Sources/BoBoAppleCore/BoBoClient.swift)）**：四端仅在真实收到首个 UDP 视频帧（`lastUdpVideoRxTicks != 0` / `hasReceivedVideo == true`）后才屏蔽在途 TCP 视频，彻底防止 `HelloAck` 切换窗口丢弃首帧关键帧导致的反复断线重连死循环。
  - **跨桌面 `ERROR_BUSY` 无损 FIFO 保序与断连锁屏先后顺序修复（[BoBoSystemService.cs](src/Backend/BoBoSystemService.cs) · [MainForm.cs](src/MainForm.cs)）**：对无 UI 的 `DesktopHelper` 启用进程级 `ImmDisableIME(0xFFFFFFFF)` 与最佳尝试 `TokenUIAccess`；将输入队列升级为 `LinkedList` 无损保序重入队列，遭遇 `SetThreadDesktop` `ERROR_BUSY (-1)` 时头插保留未执行指令并无缝迁移新线程（队列 `>512` 仅丢连续位移，100% 保留点击/按键/SAS），并在 `LockWorkStation()` 前先解除 `Default` 桌面低级键鼠钩子与光标掩码。
  - **静止 `Winlogon` 跨 VBlank 唤醒与全黑瞬态帧免疫（[bobo_core.cpp](native/bobo-core/src/bobo_core.cpp) · [screen_capture.cpp](native/bobo-core/src/screen_capture.cpp)）**：在独立无污染线程执行跨 VBlank 双步鼠标微动（`+2px -> 22ms -> -2px`）唤醒静止锁屏 DWM；为 GDI `CAPTUREBLT` 增加瞬态全黑过滤并守住硬件零拷贝链路；将 DXGI 连续失败重建阈值提高至 45 帧，避免跨桌面切换期循环撕毁采集器。

- **全链路音频采集/传输/播放深度重构 + 原创顶栏工作室布局与自动更新中心（`v9.0.2` 体验大更新）**：
  - **高保真低卡顿全链路音频引擎（[wasapi_loopback.cpp](native/bobo-core/src/wasapi_loopback.cpp) · [mf_audio_aac.cpp](native/bobo-core/src/mf_audio_aac.cpp) · [ima_adpcm.h](native/bobo-core/src/ima_adpcm.h)）**：修复 5.1/7.1 环绕及空间音频设备采集丢弃中置人声（Center）导致“听不清说话”的问题（按 ITU-R BS.775 软限幅混音）；补齐 24/32-bit 整型 PCM 采集与 24-bit 渲染输出；内置抗混叠重采样器将 96k/192k/32k 声卡统一规整至 48kHz 确保稳定启用 192kbps AAC-LC；扩大环回缓冲至 60ms 并新增 240ms 静音尾帧防吞字/MDCT 拼接爆音；客户端改用独立 `Pro Audio` 播放线程 + 自适应抖动缓冲（50–160ms）+ 100ms 硬件 DMA 缓冲 + 连续相位微调漂移控制与 6ms 欠载柔和淡出，彻底根除 40ms 缓冲反复丢包卡顿与采样率错配变调。
  - **TCP 高优音频通道 + UDP RFC 2198 单帧 RED 抗丢包冗余（[BoBoUdpTransport.cs](src/Backend/BoBoUdpTransport.cs) · [BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) · [BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs)）**：将 TCP 音频移入高优先级队列并放宽队列上限至 12 包，防止大视频关键帧阻塞语音；双端协商 `udpAudioRed` 后在单包内捎带上一帧冗余（严格 ≤1160B 零分片），单次随机丢包与乱序均零卡顿恢复且 100% 兼容旧端与移动端。
  - **原创顶栏胶囊导航布局与全自动静默更新中心（[RemoteTheme.cs](src/RemoteTheme.cs) · [MainForm.Pages.cs](src/MainForm.Pages.cs) · [MainForm.Devices.cs](src/MainForm.Devices.cs) · [AppUpdater.cs](src/Backend/AppUpdater.cs)）**：重构为极简 54px 顶栏胶囊导航 + 设备工作台（一键速连命令栏、实时筛选搜索与 Bento 卡片）+ 双栏协助/设置工作室，去除旧侧栏冗余；新增 4 档自动更新策略（手动/仅提醒/自动下载校验/空闲自动热更新）、实时下载速率/校验进度条与防重启循环保护。

- **根除反复连接与锁屏/解锁页卡死全链路修复（`v9.0.1` 稳定性热修，零架构改动）**：
  - **SYSTEM 管道查询/输入彻底解耦与离散输入零丢桌面（[BoBoSystemService.cs](src/Backend/BoBoSystemService.cs) · [BoBoHostServer.cs](src/Backend/BoBoHostServer.cs)）**：将 `OpGetCursorInfo` 与 `OpEnumerateMonitors` 从 `BoBoHelperInputThread` 迁出到独立无窗口 `BoBoHelperQueryThread` 并彻底解除管道读循环 `done.Wait()` 阻塞，缓存客户端镜像 SHA-256 消除建连磁盘重哈希；推迟光标轮询至 `STREAM_STARTED` 之后并将锁屏轮询由 30Hz 降至 ~8Hz；修复锁屏/安全桌面下 `START_STREAM`/`SET_PRIVACY` 2.5s 防窥阻塞与断连 `RestoreSuperDisplay` 3s 阻塞；缩短离散键鼠/SAS 切桌面自愈冷却并在冷却期兜底独立线程注入，锁屏时自动重试并中途自动升格至 SYSTEM 辅助进程。
  - **Winlogon ↔ Default 切桌面采集自愈与静止锁屏首帧唤醒（[bobo_core.cpp](native/bobo-core/src/bobo_core.cpp)）**：修复切桌面瞬态 `DuplicateOutput` 失败后永久退化 GDI 且连续采集失败不重探 DXGI 导致的解锁页死冻；为静止锁屏首帧超时增加零位移 DWM 唤醒微动、为异步硬件 MFT 首帧缓冲补发 drain 帧，并在切桌面成功时立即失效显示器坐标缓存。
  - **UDP 显式选路防双端分裂、零视频帧黑洞主动回落 TCP 与重连首帧预算校准（[BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) · [BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs) · [NativeStreamForm.cs](src/NativeStreamForm.cs)）**：阻止乱序旧 `Hello` 在显式选路 2.5s 内劫持宿主 `remoteEp` 并允许认证视频分片在静默 900ms 后自动对齐端点；新增“心跳存活但零视频帧”黑洞检测（初始 2.8s / 运行中 5.0s 自动发 PLI 并回落 TCP+TLS）；将自动重连首帧等待上限由 5.5s 提升至 10s 并在 `STREAM_STARTED` 后分阶段补发关键帧，彻底消除反复重连死循环。

- **BoBo 原创科学布局重构 + 百倍级前端渲染/时钟性能优化 + 全量边界漏洞清零（`v9.0.0` 前端架构大升级）**：
  - **主窗口原创科学人因布局（[MainForm.Devices.cs](src/MainForm.Devices.cs) · [MainForm.cs](src/MainForm.cs) · [MainForm.Pages.cs](src/MainForm.Pages.cs)）**：在 100% 完整保留 BoBo 独有暖纸水墨双主题（CodexInset / ClassicCard）、3D 奶牛猫动画、随机风景壁纸预览与液态玻璃微交互的前提下，将「全部设备」升级为顶部「一键直连命令栏 + 状态横幅 + 1/2/3 列自适应设备卡片网格」（大幅缩短鼠标操作路径，告别单列长条与跨页找输入框）；「远程协助」在宽屏下自动并排双列展示「远控伙伴设备 / 本设备」；右侧检验栏显示阈值提升至 `1180px` 并支持滚动防裁切；侧栏设备码胶囊点击仅复制并播放对钩动画，不再强跳页面。
  - **全局单时钟动画调度 + `LockBits` 抠图与线程局部画笔缓存（[UiTransition.cs](src/UiTransition.cs) · [RemoteTheme.cs](src/RemoteTheme.cs) · [CowCat3DAnimator.cs](src/CowCat3DAnimator.cs) · [RemoteFileBrowserDialog.cs](src/RemoteFileBrowserDialog.cs)）**：将数十个控件级 `Timer` 合并为单 UI 线程共享时钟与按父控件合并重绘，静态待机零 `timeBeginPeriod(1)` 消耗；以 `LockBits` 内存级扫描替代 `GetPixel`/`SetPixel` 奶牛猫抠图并缓存缩放位图；为高频绘制引入线程局部有界 `SolidBrush`/`Pen` 池；缓存猫爬架离屏背景与关键帧数组；修复 `SlidingTabStrip` 每帧重复测字、文件浏览器 `O(N²)` 磁盘 I/O 与多列表冗余重建。
  - **串流覆盖层精简重构、全量 DPI 适配与 GDI/竞态漏洞清零（[NativeStreamForm.cs](src/NativeStreamForm.cs) · [StreamControlCenter.cs](src/StreamControlCenter.cs) · [StreamToolbarOverlay.cs](src/StreamToolbarOverlay.cs) · [OnboardingTour.cs](src/OnboardingTour.cs)）**：移除重复 70 余行分层窗口 P/Invoke 与多处死代码，统一 5 个高 DPI 自适应弹窗框架彻底消除 150%/200% 裁切；缓存连接卡/顶栏/HUD 全部字体消除每秒千次 GDI 分配，加入 HUD 脏检查与全量 `Dispose(bool)` 释放；消除置顶小窗双标题栏并保留全屏进入还原状态，补齐窄窗顶栏防重叠、跨屏 `WM_DPICHANGED`、悬浮球隐藏停表、控制中心失焦自动收起与跨网探测 UI 线程安全提交。

- **根治 `v8.6.0` 并发竞速反复重连与锁屏页面卡死（`v8.6.1` Bug 修复）**：
  - **预认证并发容量对齐并发竞速 + 多候选跨网唤醒重试（[BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) · [BoBoNetworkIntelligence.cs](src/Backend/BoBoNetworkIntelligence.cs) · [MainForm.Connection.cs](src/MainForm.Connection.cs)）**：将主机预认证上限从单 IP `3`/总计 `8` 提升至单 IP `12`/总计 `24`（总连接 `32`），彻底消除 `v8.6.0` 并发路径竞速（及 `BoBoTsNet` 本地回环 `127.0.0.1` 汇聚流量）挤爆预认证槽位导致静默断连并陷入反复重连的问题；同步解除多候选地址下 Tailnet 瞬态唤醒重试被 `raceCandidates.Count == 1` 错误禁用的回归。
  - **意外掉线/自动重连锁屏宽限窗 + 锁屏态双向校准与非阻塞建流（[BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) · [BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs) · [NativeStreamForm.cs](src/NativeStreamForm.cs) · [MainForm.cs](src/MainForm.cs)）**：主控端在自动重连或中继切换时携带 `reconnecting: true`，被控端严格区分主动断开与异常掉线——主动断开仍于 `T+0ms` 立即锁屏，异常掉线/重连期间保持防窥遮挡并给予 15 秒重连宽限窗（宽限期内未恢复仍自动锁屏），杜绝网络瞬断把被控端强锁到 Winlogon；修复 `ReconcileLiveSessionLockState()` 双向同步系统真实锁屏态、消除 `START_STREAM` 无超时同步 `Invoke` 阻塞，并在锁屏状态下跳过超级屏分辨率切换。
  - **Winlogon 锁屏光标穿透、输入线程自愈与 `BoBoTsNet` 回环 UDP 修复（[BoBoSystemService.cs](src/Backend/BoBoSystemService.cs) · [BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) · [BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs)）**：在 SYSTEM `DesktopHelper` 命名管道新增 `OpGetCursorInfo` RPC 并对安全桌面强制兜底可见箭头光标，根除锁屏页鼠标隐身问题；移出鼠标点击/滚轮的高频节流跳过项并为 `InputWorkerLoop` 增加 `SetThreadDesktop` 失败自动重建线程自愈；修复 `HostUdpSession` 误拒 `BoBoTsNet` `127.0.0.1` 转发包导致的输入/心跳黑洞，并在 UDP 静默 ≥900ms 时自动经可靠 TCP 投递离散点击与密码按键。

- **统一网络智能调度层（Network Intelligence Layer）+ `BOPQ` 真实 UDP 中继探测 + 并发 V8 信令与 Make-Before-Break 无感容灾（`v8.6.0`）**：
  - **Happy Eyeballs 分级错峰建连竞速 + 统一运行时决策引擎（[BoBoNetworkIntelligence.cs](src/Backend/BoBoNetworkIntelligence.cs) · [MainForm.Connection.cs](src/MainForm.Connection.cs)）**：将多候选串行瀑布探测（10~25s 最坏超时）重构为 LAN → 直连 IPv6/IPv4 → Tailnet → V8/自建中继并发错峰竞速（带 140ms 直连优胜宽限期、身份冲突拒收与对端历史路径记忆），黑洞主地址下实测 488ms 命中健康节点；联合 UDP Path Selector、Relay Scheduler、BWE v9 与 TCP+TLS 回退输出统一调度决策。
  - **Go 中继 `BOPQ` 真实 UDP 质量探测 + V8 UDP 容量计费 + `/v8/nodes` 目录发现（[main.go](tools/bobo-relay/main.go) · [v8_signaling.go](tools/bobo-relay/v8_signaling.go) · [BoBoRelayScheduler.cs](src/Backend/BoBoRelayScheduler.cs) · [BoBoRelayStore.cs](src/Backend/BoBoRelayStore.cs)）**：中继新增零分配无状态 `BOPQ` UDP 回声探测，提前识破“TCP 可连但 UDP 被校园网/企业防火墙阻断”节点（+450 罚分）；修复 V8 多租户 UDP 房间未计入 `activeUdpSessions` 导致容量失真问题并接入带宽准入；支持 `-isp`/`-public-host`/`-peers` 与 `GET /v8/nodes` 集群节点自动发现；修复 `ShouldMigrateActiveRelay` 终生丢包计数误触发并接入客户端实时媒体丢包/抖动/UDP 阻断指标。
  - **Host 独立并发 V8 Worker + Make-Before-Break V8 热迁移 + 多节点自动重连 + BWE v9 切路重锚定（[BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) · [NativeStreamForm.cs](src/NativeStreamForm.cs) · [BoBoBweV9.cs](src/Backend/BoBoBweV9.cs) · [BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs) · [RELAY-AND-NETWORK-INTELLIGENCE-ARCHITECTURE.md](docs/RELAY-AND-NETWORK-INTELLIGENCE-ARCHITECTURE.md)）**：被控端为每个 V8 中继分配独立异步长轮询 Worker（彻底消除单节点卡死阻塞其余节点）并支持非阻塞 STUN 缓存与预打洞；打通 V8 动态房间热迁移预检与回滚、中继宕机自动遍历全部健康备用节点重连（双 `bobo-relay` 强杀实测 3037ms 恢复出画）、跨路径切换 `OnPathSwitched` 重置 BWE 基线以及 10 场景真实 OS Socket 端到端压测矩阵（[REAL-NETEM-VERIFICATION.md](docs/REAL-NETEM-VERIFICATION.md)）。

- **修复拖拽图片巨型鼠标光标 + 新设备跨网授权受阻/截断引导 + 死代理与备用端口防火墙隐患（`v8.5.3` Bug 修复）**：
  - **拖放图片/文件巨型光标双端根治（[screen_capture.cpp](native/bobo-core/src/screen_capture.cpp) · [bobo_core.cpp](native/bobo-core/src/bobo_core.cpp)）**：修复 Windows OLE / Chromium / Electron 拖拽图片到对话框时，被控端将未匹配自定义拖拽光标的大尺寸位图（最高 128×128）误套用到回退标准箭头并由主控端 `CopyImage` 拉伸成巨型光标的问题；被控端仅对真正匹配的标准系统光标上报正方形尺寸，主控端同时按视口比例缩放并拦截旧版被控端泄漏的超大/非正方形光标尺寸，且未上报尺寸时直接沿用本机 DPI 原生光标。
  - **跨网账号登录受阻排查、进度条完整展示与状态清理（[MainForm.Devices.cs](src/MainForm.Devices.cs) · [BoBoEmbeddedTailnet.cs](src/Backend/BoBoEmbeddedTailnet.cs) · [main.go](native/bobo-tsnet/main.go)）**：修复等待授权卡片进度条 `2/3 等待浏览器完成登录` 被截断为 `...` 的布局问题；针对国内网络选择 Google 登录触发 `accounts.google.com ERR_CONNECTION_CLOSED` 增加直观引导与一键「打不开？」排查对话框（提示改选 Microsoft / Apple / 邮箱、临时开代理，或免登直接点同局域网「验证连接」），并支持强制刷新授权链接；新增 `incomplete_login.flag` 杜绝未完成登录重启后永久自启卡在 `NeedsLogin`，离线/受限网络点「取消」立即清理状态无阻塞。
  - **死本地代理自动回落与防火墙备用端口放行（[main.go](native/bobo-tsnet/main.go) · [BoBoNatTraversal.cs](src/Backend/BoBoNatTraversal.cs) · [BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) · [BoBoSetup.cs](installer/BoBoSetup.cs)）**：`BoBoTsNet` 探测失效的本地回环代理（如异常退出的 `127.0.0.1:7890`）后自动回落直连并补充代理/断连中文报错；Windows 防火墙规则同步放行备用回退端口 `49820-49829`。

- **修复 `真4:4:4` + `H.265` 跨通道乱序旧帧闪现与增量画布失步（`v8.5.2` Bug 修复）**：
  - **跨通道时间戳 + 入队序号双校验 & 有界 FIFO 4:4:4 队列（[bobo_core.cpp](native/bobo-core/src/bobo_core.cpp) · [BoBoCoreInterop.cs](src/Backend/BoBoCoreInterop.cs) · [BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs)）**：修复 UDP 主视频流与 TCP `真4:4:4` 无损精修流在跨网 RTT/TCP 慢启动及解码队列排队期间乱序到达、旧画面 4:4:4 帧覆盖新画面的闪屏问题；客户端改为按 FIFO 顺序持续解码所有 4:4:4 增量包以维持参考画布严格同步，仅在无更新视频帧入队、时间戳不晚于最新主视频帧且分辨率一致时才上屏，并补齐原生 `staleGuard` 回归自测。
  - **主机端 4:4:4 增量丢包自愈与精修节拍对齐（[BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) · [bobo_core.cpp](native/bobo-core/src/bobo_core.cpp)）**：修复 `lossless444InFlight > 1` 或超 4 MiB 跳过发送导致有状态 4:4:4 编码器参考帧失步残留旧画面脏块的问题（在途 TCP 写完后自动重置编码器补发全帧）；改为在捕获 BGRA 前打时间戳，并在发出 4:4:4 后跳过多余的 105ms/220ms 4:2:0 静帧精修帧。
  - **异步硬件解码器与采集槽位边界加固（[mf_decoder.cpp](native/bobo-stream-player/src/mf_decoder.cpp) · [screen_capture.cpp](native/bobo-core/src/screen_capture.cpp) · [d3d11_renderer.cpp](native/bobo-stream-player/src/d3d11_renderer.cpp)）**：异步 HEVC/H.264 MFT 解码改为每样本独立输入缓冲避免并发覆写；主机端 GPU NV12 采集改为 4 槽轮转并在 CPU 回退时清空旧 GPU 纹理指针；软件渲染回退同步复位 `lastFrameWasBgra444_`。

- **前端零全树重绘弹簧平滑滚动引擎 + POP 全项操作可信度闭环（Pending → ACK → 回滚）+ RS-FEC/中继边界安全加固（`v8.5.1`）**：
  - **前端滚轮零卡顿架构重构 + 临界阻尼弹簧滑动动画（[RemoteTheme.cs](src/RemoteTheme.cs) · [UiTransition.cs](src/UiTransition.cs) · [MainForm.Devices.cs](src/MainForm.Devices.cs) · [MainForm.Pages.cs](src/MainForm.Pages.cs)）**：彻底移除 `SlimScrollViewport` 滚动帧内触发整棵控件树同步重绘的 `RDW_INVALIDATE | RDW_ALLCHILDREN`，改用无布局 Win32 `SetWindowPos` DWM 表面硬件位块拷贝 + 仅刷出新露出边缘条与 14px 滚动条；以精确解析解临界阻尼弹簧（$\zeta=1$、连续速度保持、零超调收敛、连滚渐进加速、反向瞬间折返、按屏幕刷新率自动匹配 4ms/7ms/8ms 节拍）替代 95ms 重启式 `EaseOutCubic`；缓存 `SystemParametersInfo` / 刷新率并在滚动及离屏期间暂停后台 100Hz 装饰动画重绘。
  - **POP 操作可信度闭环 + 全字段实时热同步 + 空闲零重绘 + UIA 无障碍增强（[StreamControlCenter.cs](src/StreamControlCenter.cs) · [NativeStreamForm.cs](src/NativeStreamForm.cs) · [StreamToolbarOverlay.cs](src/StreamToolbarOverlay.cs) · [BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) · [BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs)）**：抽离单一权威 `CopyLiveStateFrom()` 补齐 `RefreshLiveModel()` 全部遗漏字段（`RestoreHostAudioOnDisconnect`、`AutoRemotePrivacyOnConnect`、`HdrEnabled`、`TargetBitrateKbps`、`EncoderBitrateKbps`、`LocalPrivacyActive`、`AspectFit`、`MiniWindowOpacity`、`SendSystemShortcuts` 等），并让经典级联菜单也支持无关闭实时重建；将 `DisconnectPolicy`、`DisplayScale`、`Chroma444`、`Hdr` 统一纳入 `Pending → 远端执行 → requestId ACK → 生效/超时回滚` 闭环（同时修复失败缩放回显非法目标值、断连点击卡死 Pending 与 `OnToggleRestoreHostAudio` 漏刷控制中心）；为 `CodexStreamCommandForm` 增加视觉状态指纹实现静态遥测零冗余重绘、拖动滑块防覆写及 UIA 焦点/确认态实时通知。
  - **RS-FEC 缓存行分片加速与原子恢复 + 公网中继边界修复 + 文档同步（[BoBoRsFec.cs](src/Backend/BoBoRsFec.cs) · [v8_signaling.go](tools/bobo-relay/v8_signaling.go) · [CROSS-PLATFORM-GUIDE.md](docs/CROSS-PLATFORM-GUIDE.md)）**：`BoBoRsFec` 改为 256B L1 缓存行切片 + `coeff==1` 零查表直异或 + 4 字节展开与越界/原子校验提交；修复 `bobo-relay` V8 TCP 房间首连方管线字节丢失、15s 超时房间残留占配额、>8192 IP 追踪无界增长、过期房间连接泄漏与中文设备名按字节截断损坏 UTF-8；同步 `docs/CROSS-PLATFORM-GUIDE.md` 至 1 TiB 协议上限。

- **真实 OS 套接字弱网验收闭环 + 消除 BWE v9 实机脑裂 + 公网中继安全加固 + 1 TiB 大文件与原生远程开机 + 全端纯抠图奶牛猫（`v8.5.0`）**：
  - **真实 `BoBoHostServer → bobo-netem → BoBoStreamClient` 端到端弱网验收（[BoBoNetemE2E.cs](src/Backend/BoBoNetemE2E.cs) · [REAL-NETEM-VERIFICATION.md](docs/REAL-NETEM-VERIFICATION.md)）**：不再止步于算法仿真，新增 `--netem-e2e` 与 [run-real-e2e.ps1](tools/bobo-netem/run-real-e2e.ps1)（已接入 GitHub Actions Windows CI），让完整 Windows 被控端（`BoBoCore.dll` MF H.264 + `BoBo-BWE v9` + `GF(2^8)` RS-FEC + AES-128-GCM UDP）真实穿透 `bobo-netem` OS 套接字损伤代理直连主控端。实测立竿见影抓出并根治了 2 处仅在真实套接字才暴露的 `BoBoHostServer` 脑裂 Bug（TCP `NET_TELEMETRY` 与 `NotifyAbrBackpressure` 覆写 `BoBo-BWE v9`）及冷启动 `appLimited` 误判：6 场景实测 6/6 全通过，`wifi-random-5pct`（真实丢包 320 个、RS-FEC 恢复 184 + NACK 恢复 79）实测码率从 `610 → 5,405–6,589 kbps`（**~10× 实机跃升**，队列仅 `2.0ms`）、`wifi-burst-loss` 达 `8,530 kbps`。
  - **公网信令与中继生产级安全加固 + 客户端多节点自动故障转移**：[tools/bobo-relay](tools/bobo-relay/main.go) 新增原生 HTTPS/TLS 1.2+（`-tls-cert/-tls-key`）、`-trust-proxy`、每 IP `/v8/resolve` 与 `/v8/pair-session` 令牌桶限流、9 位设备码防枚举 404 临时封禁（`429 Retry-After`）、每 IP 动态房间配额（`-max-rooms-per-ip`）、可选集群令牌（`-auth-token`）、`/v8/metrics` 观测接口及 `Docker + Caddy` 自动 HTTPS 一键部署模板；客户端 [BoBoSignalingClient.cs](src/Backend/BoBoSignalingClient.cs) 新增多节点自动故障转移与 `5xx`/`429` 熔断冷却（并支持 `BOBO_BOOTSTRAP_RELAYS` 集群引导）。
  - **突破 2GiB 限制至 1 TiB 64 位流式文件传输 + 原生 Wake-on-LAN 远程开机 + 4:4:4 提速**：Windows / Android / Apple 全四端统一放开单文件传输上限至 `1 TiB`（64 位偏移流式分块零内存堆积）；新增 [BoBoWakeOnLan.cs](src/Backend/BoBoWakeOnLan.cs) 自动采集并加密保存被控端物理网卡 MAC，离线设备卡片与右键菜单支持一键发送 102 字节 IEEE UDP Magic Packet 局域网广播唤醒；4:4:4 静止无损文字精修触发阈值由 `140ms → 85ms`（[bobo_core.cpp](native/bobo-core/src/bobo_core.cpp)）。
  - **全端纯透明奶牛猫抠图统一**：将控制中心头栏（[StreamControlCenter.cs](src/StreamControlCenter.cs)）、串流顶栏（[NativeStreamForm.cs](src/NativeStreamForm.cs)）、液态玻璃悬浮球（[StreamToolbarOverlay.cs](src/StreamToolbarOverlay.cs)）、关于页、引导页与对话框标题栏的白底方框 `.ico` 统一替换为 `DrawBrandCatCutout` 纯透明抠图奶牛猫。

- **全端深色光学质感重构 + 透明 ClearType 无贴片渲染 + 控制中心与主窗口交互微细节精修（`v8.4.2`）**：
  - **深色按钮与胶囊去灰斑光学精修**：重构 [RemoteTheme.cs](src/RemoteTheme.cs) `DrawLiquidGlassOptics`（深色黑曜石面收束为克制丝绒微光与极细单层顶缘高光线，彻底消除重灰斑与双层边框），`ActionButton` 与 [StreamControlCenter.cs](src/StreamControlCenter.cs) 改用实际渲染背景色感知亮度实时判定深浅材质，解决悬停 `检查更新`、`复制 IP` 与 `H.265` 等深色控件出现大面积发白反光的问题。
  - **全端透明文字合成（根治文字黑框/暖纸贴片）**：将 `ActionButton`、`SlidingTabStrip`、`Switch`、`CodexStreamCommandForm`（全 13 处文字绘制）与 `StreamMenuPopupForm` 统一改为 `Color.Transparent` 透明底 ClearType 合成，彻底消除按钮文字、滑动标签透镜与磨砂控制中心面板上的实心矩形贴片，并移除悬浮球 [StreamToolbarOverlay.cs](src/StreamToolbarOverlay.cs) 重复双内描边。
  - **控制中心头栏防截断与主界面交互微打磨**：`CodexStreamCommandForm` 适度拓宽至 `444px` 并新增自适应紧凑遥测排版（完整显示分辨率、出画帧率/刷新率、P99 与 RTT 不再出现 `...` 截断）、统一 `H.265` 与 `×` 高度对齐并为奶牛猫徽章补齐暖纸圆角裁剪与热按微压；修复设置页已登录跨网按钮「退出账号」点击未退出、右侧栏「复制 IP」点击误跳页与缺失绿勾回弹动效问题，并补齐像素级防回归自测。

- **小浮窗全选项即点即生效 + 透明 Liquid Glass 弱网一键智能适配胶囊 + 全端液态光学微交互与前端极简化（`v8.4.1`）**：
  - **小浮窗全选项零延迟即刻生效**：彻底打通悬浮球 [StreamToolbarOverlay.cs](src/StreamToolbarOverlay.cs) 与顶栏双入口控制中心实时双向同步（[NativeStreamForm.cs](src/NativeStreamForm.cs) `ExternalControlCenterProvider`），补全 `RefreshLiveModel` 全字段回执更新、每 1s 头部实时遥测刷新、禁用双击吞点与捕获丢失恢复，点击防窥/剪贴/画质/帧率/超显/DPI/锐化即刻生效并反馈，彻底告别「关闭重开才刷新」。
  - **透明悬浮弱网胶囊 + 一键精准匹配画质与帧率**：重构 `WeakNetworkBanner` 为与「暖纸墨韵」色系浑然一体的半透明 Liquid Glass 悬浮胶囊（全条主体均可点击、强置 TopMost 永不沉底）；升级 `WeakNetworkAdvisoryEvaluator` 感知 `BoBo-BWE v9` 持续重度限速（仍严格屏蔽短时尖峰与稳态跨区），新增 `ComputeSmartMatchProfile` 按实测带宽/RTT/丢包与主机宽高比一次精准匹配最佳分辨率、刷新率与码率，一键切换无需二次挑选。
  - **Liquid Glass 光学交互语言落地 + 精简重复控件**：在 [RemoteTheme.cs](src/RemoteTheme.cs) 引入 `DrawLiquidGlassOptics` / `DrawLiquidGlassCapsule`（遵循「容器素雅、控件透光折射」原则），落地液态滑移标签透镜（`SlidingTabStrip`）、过轨透光膨胀开关（`Switch`）、悬停/拖动展开的液态滑块透镜（[StreamControlCenter.cs](src/StreamControlCenter.cs) 码率与音量滑块）及半透明分层浮层；同时移除顶栏重复的界面风格/引导按钮、设置页冗余行及控制中心重复的第三枚超级屏按钮。

- **`v9.0` 工程演进 Phase 2：`BoBo-BWE v9` 三层正交解耦拥塞控制 + `GF(2^8)` Systematic Reed-Solomon FEC + 12 场景弱网实测全面越级（`v8.4.0`）**：
  - **`BoBo-BWE v9` 三层解耦拥塞引擎（单向延迟 OWD + BBR 交付速率 + 随机/拥塞丢包精准分离）**：新增 [BoBoBweV9.cs](src/Backend/BoBoBweV9.cs)（`BoBoOwdObserver` + `BoBoBweV9Controller`）与 23 字节向后兼容扩展 UDP `Feedback`（[BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs) · [BoBoHostServer.cs](src/Backend/BoBoHostServer.cs)），彻底剥离反向 ACK 链路噪声与时钟偏移，精准区分 Wi-Fi/5G 随机丢包与路由器队列溢出，并新增 `ProbeRtt` 主动排空根治 Bufferbloat 与基于 BPP 的文字/动作联合分配。
  - **零依赖高速 `GF(2^8)` Systematic Cauchy Reed-Solomon FEC**：新增 [BoBoRsFec.cs](src/Backend/BoBoRsFec.cs) 与分片保留位 `FlagRsFec (0x20)`（[BoBoUdpTransport.cs](src/Backend/BoBoUdpTransport.cs)，通过 `udpRsFec` 自动协商、100% 兼容旧端），采用已知片消元 + `E×E` 极小子矩阵求逆，支持 0-RTT 瞬间恢复条带内任意位置（含连续突发与末尾变长短片）最多 4–6 个丢失视频包。
  - **同台 12 场景确定性弱网仿真对比实测（`v8.2` → `BoBo-BWE v9`）**：5% Wi-Fi 随机丢包利用率 `4.2% → 91.0%`（净码率 **27.8×**：`911 → 25,334 kbps`，误降码 `100% → 0%`，`30 → 90 FPS`）；反向 ACK 抖动利用率 `7.2% → 95.8%`（净码率 **17.4×**：`1,743 → 30,400 kbps`）；校园网 8% 混合丢包利用率 `7.6% → 86.7%`（净码率 **13.5×**：`748 → 10,109 kbps`）；800ms Bufferbloat 队列 P95 `63.0ms → 14.0ms`；50M→3M 带宽悬崖与 5G 切站 100ms 级瞬时收敛。

- **`v9.0` 工程底座 Phase 1：弱网混沌实验台、12 场景拥塞基线仿真、Session QoE v2 飞行记录仪与中继探测热修复（`v8.3.0`）**：
  - **跨平台弱网混沌代理 `tools/bobo-netem` + 12 场景确定性拥塞基线仿真台**：新增零驱动依赖的跨平台 Go 弱网损伤代理 [tools/bobo-netem](tools/bobo-netem/README.md)（支持 Gilbert-Elliott 突发丢包、非对称延迟抖动、带宽悬崖台阶、800ms Bufferbloat 与 8 秒断流黑洞）与 C# 确定性仿真台 [BoBoBweSimulator.cs](src/Backend/BoBoBweSimulator.cs)，为 `v8.4` 拥塞重构提供 12 场景可复现量化基线（利用率、排队 P95、平稳度 CV%、误降码率）。
  - **隐私友好型 Session QoE v2 + 60 秒飞行记录仪 + 崩溃 MiniDump + 一键脱敏诊断包**：[ConnectionTelemetry.cs](src/Backend/ConnectionTelemetry.cs) 升级为本地 Schema v2 完整会话体检（首帧耗时、获胜路径、P50/P95/P99 帧间隔、250ms 冻结计数、FEC/NACK 恢复、断连归因码），接入 [Program.cs](src/Backend/Program.cs) 原生 `MiniDumpWriteDump` 崩溃捕获，并在设置页 [MainForm.Pages.cs](src/MainForm.Pages.cs) 新增「导出脱敏诊断包 (.zip)」自动对 IPv4/IPv6 做短哈希脱敏。
  - **V8 信令探测字段修复与长轮询连接池复用**：修复 [BoBoRelayScheduler.cs](src/Backend/BoBoRelayScheduler.cs) 与 [tools/bobo-relay/main.go](tools/bobo-relay/main.go) 的 `v8Rendezvous / v8SignalingEnabled` 双字段兼容问题，并在 [BoBoSignalingClient.cs](src/Backend/BoBoSignalingClient.cs) 启用 HTTP Keep-Alive 连接复用。

- **1:1 奶牛猫模型精修、零黑框零颈缝与真 60+ FPS 高精度动效引擎升级（`v8.2.1`）**：
  - **纯黑底廓无接缝建模 + 细节精修**：[CowCat3DAnimator.cs](src/CowCat3DAnimator.cs) 站立、端坐、趴睡、攀爬与驰骋全姿态改用「纯黑底廓优先 + 内嵌裁剪纯白肚胸/吻部」管线，并加入随抬头形变的纯黑肩颈桥与纯白咽喉桥，彻底根治颈肩 1px 浅缝与黑背抗锯齿白边；移除后胯人造灰弧线，耳间白色负空间发丝线收尖克制，趴睡白前爪补齐精致爪瓣刻线，登录栏顶部呼吸空间拓至 `30px` 防悬停竖耳裁顶。
  - **60+ FPS 高精度节拍 + 进阶猫科生物力学**：[MainForm.Devices.cs](src/MainForm.Devices.cs)（`CrossNetPerchSlot` / `CrossNetVisualStage`）与 [NativeStreamForm.cs](src/NativeStreamForm.cs)（`ConnectingOverlayCard`）全部收紧至 `10ms` 定时器并接入引用计数 `UiTransition.AcquireGlobalHighRes()`（隐藏/销毁自动释放）与帧率无关 `Stopwatch` 弹簧阻尼，摆脱 Windows 默认 15.6ms 节拍量化卡顿；新增非对称猫科呼吸曲线、5 节点跨栏沿无缝行波垂尾与偶发梦境尾尖轻弹、错拍竖耳平滑睁眼，以及 6 拍 Catmull-Rom 无顿挫驰骋与腾空屈爪反馈。

- **1:1 图标奶牛猫关节建模与登录栏趴睡、单栏合并玻璃砂质顶栏、悬浮球极速贴边小竖条、控制中心黑框即时跟随与持续长时高延迟弱网判定（`v8.2.0`）**：
  - **1:1 图标奶牛猫重构 + 登录后趴在登录栏顶沿睡觉**：借鉴 `yetone/magpie` 品牌轮廓关节拆层驱动架构，按 [bobo-logo.png](assets/bobo-logo.png) 256×256 像素蓝图 1:1 重写 [CowCat3DAnimator.cs](src/CowCat3DAnimator.cs)（高挑 J 形黑尾、双耳白发丝线、白杏仁负空间眼缝、S 波浪黑白分界、纯白描边前双腿与纯黑后双腿）；在 [MainForm.Devices.cs](src/MainForm.Devices.cs) 新增 `CrossNetPerchSlot`，跨网登录完成后小猫趴在登录栏顶边线慢呼吸并垂下白爪与黑尾，鼠标悬停会抬头竖耳睁眼偷看。
  - **单栏合并串流顶栏 + 无黑角玻璃砂质遥测胶囊 + 全套二级弹窗统一暖纸设计**：[NativeStreamForm.cs](src/NativeStreamForm.cs) 通过 `WM_NCCALCSIZE` + `DwmExtendFrameIntoClientArea` 把系统标题栏与串流控制栏合二为一并内置统一三键，根治 `TopBarTelemetryPill` 四角纯黑并重绘为带 `GetFrostedNoiseBitmap` 砂粒质感与双 Fresnel 边缘的磨砂玻璃胶囊；[RemoteTheme.cs](src/RemoteTheme.cs) 新增统一 `Dot Screen` 无系统白框二级弹窗外壳 `CreateUnifiedDialog`，重写快捷键说明及全部设置/授权弹窗并按多 DPI 动态度量彻底消除截断。
  - **悬浮球连接后 450ms 极速贴边成侧边小竖条 + 控制中心全项黑框即时跟随 + 持续 15 秒高延迟才触发降质提醒**：[StreamToolbarOverlay.cs](src/StreamToolbarOverlay.cs) 将连接自动贴边从 `3200ms` 提速至 `450ms`（空闲回收 `650ms`、防刷新打断过渡动画）；[StreamControlCenter.cs](src/StreamControlCenter.cs) 拓宽面板消除 `P9…` / `超清…` 截断，点击画质/帧率/编码/场景/码率/锐化时黑色选中框立即联动跟随（被控端降档或回滚时仍准确同步）；[NativeStreamForm.cs](src/NativeStreamForm.cs) `WeakNetworkAdvisoryEvaluator` 提升至连续 30 采样（约 15 秒）且真实经过 ≥ 14 秒重度劣化 + EMA RTT 平滑 + 15 秒冷启动保护，杜绝短时抖动误报。

- **全端「暖纸墨韵（Dot Screen）」视觉色系重构与细节精修（`v8.1.2`）**：
  - **四端 + 安装向导 + 串流全浮层统一暖纸墨韵色板**：以 `#F3EFE6` 暖纸画布、`#E8E2D4` 暖砂壳层、`#FAF7F0` 柔象牙浮卡与 `#3A3A3A / #2B2B2B / #1A1A1A` 阶梯炭墨全面重构 [RemoteTheme.cs](src/RemoteTheme.cs)（双模式「暖纸墨韵 · 极简画布」与「暖砂深炭 · 经典分组卡」）、[MainForm.Pages.cs](src/MainForm.Pages.cs)、[MainForm.Devices.cs](src/MainForm.Devices.cs)、[MainForm.Display.cs](src/MainForm.Display.cs)、[OnboardingTour.cs](src/OnboardingTour.cs)、[BoBoSetup.cs](installer/BoBoSetup.cs) 以及 Android / macOS / iOS 前端。
  - **串流内使用界面微细节精修**：[NativeStreamForm.cs](src/NativeStreamForm.cs) 全部磨砂浮层（HUD / 轻提示 / 弱网横幅 / 文件传输卡）与 [StreamToolbarOverlay.cs](src/StreamToolbarOverlay.cs) 悬浮球切换为暖纸半透玻璃与暖墨投影；[StreamControlCenter.cs](src/StreamControlCenter.cs) 码率与音量滑块升级为极细轨道 + 实心深墨滑钮 + 暖象牙外环，[RemoteTheme.cs](src/RemoteTheme.cs) 状态徽章统一为全圆角极细描边胶囊。

- **`SYSTEM` 锁屏服务真 RGB 4:4:4 管道打通 + V8 9 位码无账号实时信令/动态 `BOBOR8` TCP 与 `BOP8` UDP 房间全链路接入（`v8.1.0`）**：
  - **`BoBoRemoteService` (`SYSTEM`) 命名管道 4:4:4 全量转发与自动恢复**：[BoBoSystemService.cs](src/Backend/BoBoSystemService.cs) 新增 `OpSetChroma444 (27)` 与 `OpLossless444Frame (113)` IPC 指令，安装锁屏服务模式下与绿色版同等享有真 RGB 4:4:4 静止无损文字精修，且在 Helper 重建与桌面切换后自动恢复 4:4:4 状态。
  - **9 位设备码跨网一键直通（直连优先 → `BOBOR8` TCP 房间 → `BOP8` UDP 加密媒体房间）**：[BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) 在后台自动向已配置的 V8 多租户 `bobo-relay` 注册 9 位设备码与证书指纹并长轮询建房指令，拼房成功后复用完整 TLS 1.2 + RSA-2048 TOFU + 4 位码鉴权；[BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs)、[MainForm.Connection.cs](src/MainForm.Connection.cs)、[NativeStreamForm.cs](src/NativeStreamForm.cs) 与 [RemoteFileBrowserDialog.cs](src/RemoteFileBrowserDialog.cs) 全面接入 V8 9 位码查询、直连优先、动态 TCP 房间（含探测/配对/串流/发文件/远端浏览取回）及 `BOP8` 动态 UDP 房间封包，并同步修正控制中心 HDR 提示的真实表述。
  - **真节点端到端 `V8.1` 全链路回归**：[SelfTest.cs](src/Backend/SelfTest.cs) 新增真实 `BoBoHostServer` 自动注册/长轮询 + `BoBoStreamClient` 9 位码经 `BOBOR8` 动态房间完成 TLS 探测与 4 位码配对 + `DesktopHelperServer` 4:4:4 管道自检。

- **真 RGB 4:4:4 像素级无损文字精修引擎、Waitable SwapChain（`MaxLatency=1`）、多租户 9 位码无账号信令/动态中转房间与 PresentMon 级帧间隔体检导出（`v8.0.0`）**：
  - **64×64 脏块差分 + `XPRESS_HUFF` 真 RGB 4:4:4 无损引擎（动静分离零拖累）**：新增 [lossless_444.h](native/bobo-core/src/lossless_444.h)，升级 [screen_capture.cpp](native/bobo-core/src/screen_capture.cpp)、[d3d11_renderer.cpp](native/bobo-stream-player/src/d3d11_renderer.cpp) 与 [bobo_core.cpp](native/bobo-core/src/bobo_core.cpp)；动态高刷（120–240Hz）期间零额外开销，画面静止满 `140ms` 且传输积压 `<35ms` 后自动捕获增量脏块通过新帧型 `VideoLossless444 (0x09)` 经独立 HLSL BGRA 4:4:4 着色器直出，彻底消除 4:2:0 色度亚采样对 VS Code / Excel / CAD 红蓝 1px 细字的色晕（640×360 深色 IDE 全屏无损压缩比达 **123× / 5.6 KB**，局部编辑仅 **162 字节**，运动来袭立刻让路，HUD 与顶栏据实切换 `RGB 4:4:4 无损` 与 `NV12 4:2:0`）。
  - **Waitable SwapChain（`MaxFrameLatency=1`）+ P50/P95/P99/Max 24 列帧间隔体检报告**：[d3d11_renderer.cpp](native/bobo-stream-player/src/d3d11_renderer.cpp) 启用 `DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT` 并在「动作流畅」模式下执行 `WaitForFrameLatencySlot` 柔和对齐降低 DWM 替换帧；[StreamControlCenter.cs](src/StreamControlCenter.cs) 新增「真4:4:4」独立开关（「文字清晰」预设自动开启）与「导出帧间隔体检报告（`Ctrl+Alt+Shift+D`）」，一键导出含 DXGI 出画 FPS、P50/P95/P99/Max 帧间隔、三路丢帧、色度状态及当前 POP 浮层开关标记的 24 列 CSV。
  - **V8 多租户零账号 9 位码信令与动态 TCP/UDP 房间**：升级 [v8_signaling.go](tools/bobo-relay/v8_signaling.go) / [main.go](tools/bobo-relay/main.go)（`-target` 改为可选，单节点即可服务最多 4096 台零账号设备，含防劫持 `409`/鉴权 `403`、`BOBOR8\r\n` TCP 动态拼房与 `BOP8` UDP 房间路由）并新增零外部依赖客户端 [BoBoSignalingClient.cs](src/Backend/BoBoSignalingClient.cs)，通过原生 `V8.0`、纯 Go `8/8` 与 C# `V8.0` 全链路自检。

- **DXGI 真实出画帧率与 P99 帧间隔归因、切档确认态同步、场景预设、弱网零冗余重绘与小窗收折排布（`v7.8.2`）**：
  - **DXGI 真实出画统计、静止省流显式标注与 P99 / 三路丢帧归因**：[d3d11_renderer.cpp](native/bobo-stream-player/src/d3d11_renderer.cpp) 与 [bobo_core.cpp](native/bobo-core/src/bobo_core.cpp) 新增 `IDXGISwapChain::GetFrameStatistics` 与 56 字节 `BoBoClientPacingStats` 导出接口，分别计量 DXGI 实际出画 FPS、动态画面帧间隔 `P95 / P99`、`>50ms` 卡顿计数，并将网络残帧、解码丢帧、解码后主动跳帧与 DWM 替换帧分流归因；顶栏与 HUD 严禁在静态桌面回填目标帧率，明确标示 `静止省流` 及 `目标 / 被控确认 / 本机刷新率` 与真实编码色度 `NV12 4:2:0`。
  - **切档确认态真实同步 + 「文字清晰 / 动作流畅」场景与平滑出画节拍**：[StreamControlCenter.cs](src/StreamControlCenter.cs) 与 [NativeStreamForm.cs](src/NativeStreamForm.cs) 改造切画质/帧率/编码链路，点击后保留上次已生效档位并对待确认项标注「切换中…」，收到被控端回执（含显示器能力降档说明）或超时回滚时即时刷新已打开面板与标题栏，并等待新画面到达（或静态桌面 450ms）后再结束生效提示；新增一键「文字清晰（办公/代码/CAD：低延迟直出 + RCAS 46%）」与「动作流畅（游戏/滚动：平滑出画稳帧 + 零锐化）」预设。
  - **弱网横幅零冗余分层重绘 + `520×240` 小窗防遮挡收折**：修复 [NativeStreamForm.cs](src/NativeStreamForm.cs) `WeakNetworkBanner.ShowAnimated` 稳态轮询每次提交两次整窗 `UpdateLayeredWindow` 的开销（稳态降至 0 重绘）；小窗（`<680` 宽或 `<360` 高）将弱网提示自动收折进顶栏可点胶囊、文件进度卡缩为 `36px` 单行可展开条，并把控制中心与悬浮球纳入统一避让矩形，通过 `V7.8.2` 原生与 C# 全链路自检。

- **POP 操作可信度闭环、全键盘可访问控制中心与统一无重叠零重绘弹层（`v7.8.1`）**：
  - **剪贴板双向会话协商（临时协助默认关闭）+ 防窥/远端静音权威确认回执**：[BoBoHostServer.cs](src/Backend/BoBoHostServer.cs)、[BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs) 与 [NativeStreamForm.cs](src/NativeStreamForm.cs) 新增 `SET_CLIPBOARD_SYNC / CLIPBOARD_SYNC_STATE` 与 `MUTE_HOST_STATE`，并补齐 `PRIVACY_STATE` 的 `requestId` 与具体失败原因；临时协助会话默认关闭剪贴板自动同步，暂停后被控端同步停发；防窥、远端静音与剪贴板均先显示「正在等待确认…」，收到被控端真实回执后才确认或回滚并给出原因。
  - **文件传输六态全闭环、远端审批弹窗取消即关与逐文件重试**：[BoBoProtocol.cs](src/Backend/BoBoProtocol.cs)、[BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs)、[MainForm.cs](src/MainForm.cs) 与 [NativeStreamForm.cs](src/NativeStreamForm.cs) 将文件卡拆分为「连接中 → 等待对方批准 → 发送中（≤99%）→ 对方正在校验 → 已校验落盘 / 正在停止 → 已取消（明确说明是否已落盘）」，以可取消倒计时弹窗替换阻塞 `MessageBox`（发送端取消或断线瞬间关闭被控端弹窗），批量结果保留逐文件状态并支持一键「重试失败」。
  - **控制中心全键盘导航 + 按下移开防误触 + 多弹层统一防遮挡与静止零重绘**：[StreamControlCenter.cs](src/StreamControlCenter.cs) 补齐 `Tab / 方向键 / Enter / Space / Esc` 完整键盘焦点、UIA 读屏语义、鼠标按下移开取消（防误触「退出远控」）、关闭后焦点恢复与分屏 `GetDpiForWindow / GetDpiForMonitor` 缩放；[NativeStreamForm.cs](src/NativeStreamForm.cs) 统一编排 HUD / 弱网条 / 文件卡 / 提示条零重叠排布，长错误自动多行不截断，且静止期彻底停用 16ms 定时重绘，新增 [SelfTest.cs](src/Backend/SelfTest.cs) `V7.8.1` 全链路回归自检。

- **60fps 3D 立体骨骼奶牛猫攀爬/奔跑动画引擎 + `guanmo-ai/ui-moments` 前端设计精修（`v7.8.0`）**：
  - **告别静态图标平移，原生 60fps Blender 质感 3D 骨骼奶牛猫引擎**：新增 [CowCat3DAnimator.cs](src/CowCat3DAnimator.cs)，以三点柔光体积渐变、丝绒黑高光、远近肢体 AO 景深分层、两段式解析 IK 四肢、弹性弯曲脊柱、6 段 S 形动态尾波、双高光光泽眼球周期眨眼与耳尖滞后弹跳重构全部动画。
  - **三层 3D 剑麻猫爬架五段自然攀爬编舞 + 连接页四拍驰骋**：[MainForm.Devices.cs](src/MainForm.Devices.cs) 升级 3D 圆柱剑麻立柱、斜向麻绳纹理、绒面跳板与摆动毛球挂饰，奶牛猫按「蹲伏蓄力 → 腾跃上板 → 交替抓挠爬柱 → 跃登瞭望台 → 乖坐眨眼眺望 Breath Orb」自然演绎；[NativeStreamForm.cs](src/NativeStreamForm.cs) 连接卡片切换为 60fps 真实四拍奔跑（含蹬地微尘、动态接触投影与错误态端坐呼吸）。
  - **借鉴 [`guanmo-ai/ui-moments`](https://github.com/guanmo-ai/ui-moments) 的全站前端细节打磨**：[RemoteTheme.cs](src/RemoteTheme.cs) 升级墨滴弹簧开关（`UiMomentsSpring` 紧凑比例 + 中心墨核微亮）、带顶缘高光与悬停微升层次的圆角卡片及柔和胶囊底衬滑动标签栏；[MainForm.Pages.cs](src/MainForm.Pages.cs) 与 [MainForm.cs](src/MainForm.cs) 优化右侧检查器圆角设备码容器、紧凑权限开关节奏与协助页防截断直连地址芯片；[OnboardingTour.cs](src/OnboardingTour.cs) 修正聚光高亮环主题自适应，并通过 [SelfTest.cs](src/Backend/SelfTest.cs) `V7.8.0` 多姿态像素差分与双主题渲染自检。

- **PC 端到 PC 端无爆音自适应音频抗漂移、8000Hz 游戏鼠标原生合并、磨砂文件传输进度卡与全偏好记忆（`v7.7.9`）**：
  - **WASAPI 零爆音微淡入 + 3.1% 平滑音频延迟漂移收敛**：[wasapi_loopback.h](native/bobo-core/src/wasapi_loopback.h) 与 [wasapi_loopback.cpp](native/bobo-core/src/wasapi_loopback.cpp) 在启动、耳机热切换、欠载恢复与溢出恢复处自动施加 `3ms` 线性淡入斜坡消除爆音，并在广域网抖动造成播放缓冲高于 `28ms` 时以 `~3.1%` 线性插值平滑抽帧把音画延迟无感收敛回 `<20ms` 甜点区。
  - **1000Hz–8000Hz 游戏鼠标原生 Raw Input 1ms 合并 + 点击保序屏障 + 4 倍提速帧快照**：[bobo_core.cpp](native/bobo-core/src/bobo_core.cpp) 在 C++ 原生层完成锁鼠模式超高回报率鼠标增量微合并（1ms 封顶上限，降 8 倍跨托管边界开销），并在每次按键/滚轮/键击前强制刷出像素精确屏障；[d3d11_renderer.cpp](native/bobo-stream-player/src/d3d11_renderer.cpp) 将 GPU 帧快照刷新周期收紧至 `45ms / 500ms`，拖窗、实时锐化与一键截屏画面更鲜活。
  - **串流内右下角 32 位磨砂玻璃实时文件传输进度卡 + 跨会话偏好持久化 + 快捷热键**：[NativeStreamForm.cs](src/NativeStreamForm.cs)、[MainForm.cs](src/MainForm.cs)、[MainForm.Pages.cs](src/MainForm.Pages.cs) 与 [StreamControlCenter.cs](src/StreamControlCenter.cs) 新增右下角磨砂玻璃传输进度卡（实时显示文件名、EWMA 速率 `MB/s`、进度条、剩余 ETA 与一键取消），自动持久化 RCAS 锐化档位、双向剪贴板开关与播放音量，并新增 `Ctrl+Alt+S` 一键无损高清截屏与 `Ctrl+Alt+Shift+R` 实时循环锐化，通过原生 `31/31` 与 `V7.7.9` 全套自检。

- **PC 端到 PC 端双向自动剪贴板（文本/截图）、音频热切换、实时 RCAS 锐化预览、全画面文件拖放与极速高刷 NACK（`v7.7.8`）**：
  - **双向自动剪贴板同步（文本 + 截图 PNG，防回环去重）**：[BoBoProtocol.cs](src/Backend/BoBoProtocol.cs)、[BoBoHostServer.cs](src/Backend/BoBoHostServer.cs)、[BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs)、[MainForm.cs](src/MainForm.cs) 与 [NativeStreamForm.cs](src/NativeStreamForm.cs) 打通主控与被控端 `Ctrl+C / Ctrl+V` 文本与图片截图无感双向互通（`AddClipboardFormatListener` + `GetClipboardSequenceNumber` 零 CPU 轮询 + SHA-256 1.5s 防回环守卫）。
  - **音频输出设备热切换（`<30ms` 无断流）+ 视频全区域文件直接拖放**：[wasapi_loopback.cpp](native/bobo-core/src/wasapi_loopback.cpp) 注册 `IMMNotificationClient`，串流中插拔耳机或切换 Windows 默认播放设备自动无缝热切；[bobo_core.cpp](native/bobo-core/src/bobo_core.cpp) 与 [NativeStreamForm.cs](src/NativeStreamForm.cs) 开放原生视频视口 `WM_DROPFILES` 直传，支持将文件直接拖入画面任意位置秒发远端，并统一首帧初始化清屏底色为 `#121211`。
  - **RCAS 锐化 5 档实时预览 + 顶栏实时遥测胶囊与一键全屏 + 120–240Hz 极速 NACK**：[d3d11_renderer.cpp](native/bobo-stream-player/src/d3d11_renderer.cpp) 调节锐化强度时在静止画面即时重绘缓存帧；[StreamControlCenter.cs](src/StreamControlCenter.cs) 与 [NativeStreamForm.cs](src/NativeStreamForm.cs) 新增 5 档 RCAS 锐化切换（自动/关闭/柔和/清晰/极锐）、双向剪贴板开关、窗口顶栏实时遥测胶囊（点击切换性能浮层）与一键全屏按钮；[BoBoUdpTransport.cs](src/Backend/BoBoUdpTransport.cs) 收紧高刷 NACK 重传间隔与尾包触发阈值至 `~3.5–10ms`，并在原生内核（`30/30`）与 [SelfTest.cs](src/Backend/SelfTest.cs) 新增全套 `V7.7.8` 回归自检。

- **PC 端到 PC 端零黑屏重绘、静止瞬时精修、192kbps 低延迟音频与全套磨砂玻璃浮层（`v7.7.7`）**：
  - **双端 Lanczos-2 核精确数学修正 + 零黑屏拖窗/切缩放重绘**：[d3d11_renderer.cpp](native/bobo-stream-player/src/d3d11_renderer.cpp) 与 [screen_capture.cpp](native/bobo-core/src/screen_capture.cpp) 修正 `4K/2.5K → 1080p`/窗口化缩放时的 Lanczos-2 核归一化距离与 MPEG-2 Type-0 水平共位色度对齐；窗口拉伸（`ResizeSwapChain`）与 `1:1 / 等比 / 铺满` 切换时立即重绘缓存帧，彻底消除静止画面拖窗黑屏。
  - **60Hz+ VFR 单帧防饥饿 + Crisp-Settle 瞬时 QP 精修**：[bobo_core.cpp](native/bobo-core/src/bobo_core.cpp) 将 VFR 桌面单帧动态码率补偿扩展至 `60–240Hz`，并在滚动停止后的 35/105/220ms 精修帧上即时抬升编码名义码率至 `1.65x`（严格受线速与发送积压护栏保护），静态文字瞬间锐利。
  - **192kbps 录音室级 AAC-LC 音频 + ~35ms 低延迟 Pro Audio 管线 + 667Hz 局域网鼠标**：[wasapi_loopback.cpp](native/bobo-core/src/wasapi_loopback.cpp) 升级 AAC-LC 至 `192 kbps`、收紧采播缓冲至 `20ms / 40ms` 并启用 MMCSS `Pro Audio` 调度；[BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) 提升千兆局域网关键帧突发上限至 `128–256 KB`；[BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs) 将局域网鼠标采样率提升至 `1.5ms`（~667Hz）。
  - **全套抗锯齿浅色磨砂玻璃串流浮层**：[NativeStreamForm.cs](src/NativeStreamForm.cs) 将顶部轻提示（`StreamHintToast`）与左上角性能浮层（`NativeHudOverlay`）统一重构为 `WS_EX_LAYERED` 32 位分层磨砂玻璃胶囊/卡片，自适应 DPI 宽度零裁切、带状态呼吸圆点与实时主题同步，并在 [SelfTest.cs](src/Backend/SelfTest.cs) 与原生内核新增全套 `V7.7.7` 回归自检（29/29）。

- **PC 端到 PC 端全链路画质/高刷飞跃与右上角降质提醒重构（`v7.7.6`）**：
  - **右上角降质提醒防误触发 + 原生浅色毛玻璃胶囊重绘**：[NativeStreamForm.cs](src/NativeStreamForm.cs) 将弱网判定门限收紧至连续 6s 严重劣化、增加连接/切档后 8s 保护期与 180s 关闭冷静期，消除原画限顶 10–30M、跨区 135–180ms 稳态延迟与孤立抖动尖峰误报；视觉层重构为 `WS_EX_LAYERED` 全自绘浅色磨砂胶囊，与 `RemoteTheme` 字体、配色与动效统一。
  - **双端直连 GPU HLSL 采样/缩图/RCAS 锐化 + 全 GPU 零拷贝光标合成**：客户端 [d3d11_renderer.cpp](native/bobo-stream-player/src/d3d11_renderer.cpp) 启用自研 HLSL NV12→BGRA 管线（1:1 原生亮度直取 + Type-0 4×4 抗振铃 Catmull-Rom 色度重建、16-tap Catmull-Rom 放大、4×4 Lanczos-2 缩小与 AMD FidelityFX RCAS 噪点抑制锐化）；宿主机 [screen_capture.cpp](native/bobo-core/src/screen_capture.cpp) 启用 HLSL BT.709 6-tap/Lanczos-2 转换与全 GPU 零拷贝光标合成（消除锁鼠整帧 PCIe 回读）。
  - **高刷防码率饥饿、事件驱动硬解与高清 1080p 原生保真**：[mf_encoder.cpp](native/bobo-core/src/mf_encoder.cpp) 补齐 BT.709 VUI 色彩元数据、开启 Spatial AQ 并下放全档位 MinQP/MaxQP；[bobo_core.cpp](native/bobo-core/src/bobo_core.cpp) 新增 90–240Hz VFR 桌面动态码率补偿与 MMCSS `Games` 实时调度（禁 Win11 EcoQoS）；[mf_decoder.cpp](native/bobo-stream-player/src/mf_decoder.cpp) 异步硬件解码改为 `IMFAsyncCallback` 事件驱动；[StreamControlCenter.cs](src/StreamControlCenter.cs) 保持高清档位 1080p 原生不降采（`1920×1200` / 10M 起），[BoBoUdpTransport.cs](src/Backend/BoBoUdpTransport.cs) 分段 ABR 4.5s 快收敛且 20M 瓶颈稳态 RTT `<38ms`，[BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) 提升千兆局域网直发阈值至 256 KB 并将光标形态轮询缩至 12ms。

- **Windows 桌面端交互动效升级、奶牛猫立绘/动画重塑与 Tailscale 直连分流修复（`v7.7.5`）**：
  - **跨网在线卡片重构 & 消除生硬英文提示 + 猫爬架登录动画**：[main.go](native/bobo-tsnet/main.go) 与 [BoBoEmbeddedTailnet.cs](src/Backend/BoBoEmbeddedTailnet.cs) 过滤启动与未登录阶段的 `"please wait"` / `"logged out"` 等英文裸字；[MainForm.Devices.cs](src/MainForm.Devices.cs) 重构「跨网直连在线」卡片为紧凑单行横排（Breath Orb 呼吸环 + 状态徽标 + 可点击复制 IP 芯片），并在首次登录授权过程呈现透明抠图奶牛猫攀爬三层猫爬架与三步进度动效。
  - **左上角去框立猫、侧栏毛玻璃胶囊 & 连接页奶牛猫奔跑过场**：[RemoteTheme.cs](src/RemoteTheme.cs) 实现外围洪水填充透明抠图 `GetBrandCatCutoutBitmap` / `DrawBrandCatCutout`；[MainForm.Pages.cs](src/MainForm.Pages.cs) 左上角去掉方框改由立猫直接站立，左侧本机状态块重构为多层毛玻璃质感胶囊（`LocalHostNavPill`）；[NativeStreamForm.cs](src/NativeStreamForm.cs) 将串流连接卡片改为奶牛猫沿贝塞尔链路三步腾跃奔跑、带爪印拖尾与抵达涟漪的过场动画。
  - **修复 Tailscale 设备「绿色直接连接 / 黄色等待验证」分流逻辑**：[Tailscale.cs](src/Backend/Tailscale.cs)、[MainForm.Devices.cs](src/MainForm.Devices.cs) 与 [MainForm.Connection.cs](src/MainForm.Connection.cs) 扩大并发探测上限至 24 台、提速超时并增加 DERP 唤醒重试与 `NodeId` 二次去重，严格区分已互信配对（绿色「直接连接」）、首次在线未配对（黄色「等待验证」）与未运行（灰色「未运行 BoBo」），并在 4 位码配对成功后即时升为可直连。
  - **借鉴 MIT 开源交互图鉴 [guanmo-ai/ui-moments](https://github.com/guanmo-ai/ui-moments) 并在源码及 [THIRD-PARTY-LICENSES.txt](THIRD-PARTY-LICENSES.txt) 标明归属**：引入阻尼弹簧曲线（`UiMomentsSpring`）、`Breath Orb` 呼吸球、`Copy Button` 渐进对钩、`Step Track` 步骤条、`Code Shake` 配对码抖动与 `Ripple Pad` 抵达涟漪环，并在 [SelfTest.cs](src/Backend/SelfTest.cs) 新增全套 `V7.7.5` 回归自检。

- **全四端安全审核加固与构建合规收口（`v7.7.4`）**：
  - **[P1-1] Windows 锁屏服务强身份核验与可撤销操作授权**：[BoBoSystemService.cs](src/Backend/BoBoSystemService.cs) 淘汰仅凭进程文件名放行的弱校验，在管理员安装/升级时将受保护程序精确路径、SHA-256 与随机操作授权凭据写入 ACL 锁定的 `Program Files\BoBoRemote\Service\service-auth.cfg`；管道接入强制核验最终 NTFS 路径与二进制 SHA-256 一致，并要求每条连接完成随机挑战 HMAC 鉴权（`OpGetChallenge` / `OpAuthenticate`），支持立即撤销与轮换（`RevokeAuthorization` / `OpRevokeAuth`）且即刻踢断旧连接。
  - **[P1-2] 四端统一按设备身份精准撤权并即时中止既有会话**：Windows（[BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) / [MainForm.cs](src/MainForm.cs)）、Android（[BoBoHostServer.kt](android/app/src/main/java/com/bobo/remote/network/BoBoHostServer.kt) / [MainActivity.kt](android/app/src/main/java/com/bobo/remote/ui/MainActivity.kt)）、macOS（[BoBoRemoteMacApp.swift](apple/BoBoRemoteMac/Sources/BoBoRemoteMac/BoBoRemoteMacApp.swift)）与 iOS（[BoBoRemoteiOSApp.swift](apple/BoBoRemoteiOS/Sources/App/BoBoRemoteiOSApp.swift) / [BoBoHostServer.swift](apple/BoBoAppleCore/Sources/BoBoAppleCore/BoBoHostServer.swift)）统一新增 `DisconnectPeer` / `disconnectPeer`，移除某台已信任设备时仅精准终止该设备的既有远控流、输入与在途文件传输（同时在主循环实时复核持久信任状态），不再漏放既有连接，Windows 端也不再误断其他已连设备。
  - **[P1-3] 首次配对独立目标指纹核对**：Windows 复制邀请口令自动附带完整 64 位 `证书指纹`，四端统一解析中文邀请与 `bobo://...?fp=` 中的完整指纹并在发 `PAIR_REQUEST` 前钉选核验（假端点在发配对证明前即拦截，0 次在线试错）；手工输入地址未带完整指纹时，四端配对弹窗展示对方证书核对码并要求与被控端配对卡片核对勾选确认后方可提交。
  - **[P1-4] 认证前并发限额、总鉴权时限与资源延迟分配**：Windows [BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) 接入全局与单 IP 认证前并发上限（`MaxConcurrentPreAuthConnections=8` / `MaxPreAuthConnectionsPerIp=3`）、不可被 `PING` 刷新的总鉴权时限（`20s`）并延后 `BoBoSecureDesktopBridge` 分配至认证通过后；Android 与 Apple 同步补齐认证前并发限额与总鉴权时限。
  - **其余审核项与跨端测试收口**：修复 [PrivacyCurtainForm.cs](src/PrivacyCurtainForm.cs) 防窥恢复部分 Win32 调用失败后不重试的问题、[ci/build.ps1](ci/build.ps1) 绝对输出路径拼接缺陷、[SelfTest.cs](src/Backend/SelfTest.cs) 文件自检目录隔离，Windows 组包随附 Tailscale BSD-3-Clause 全文（[THIRD-PARTY-LICENSES.txt](THIRD-PARTY-LICENSES.txt)），补齐 Android/Apple 15 字节 UDP 实收码率反馈（`recvKbps`）及 Apple 重连首帧渲染层失败状态检查，并在三端测试套件新增对应安全回归用例。

- **紧急修复下拉弹出层点击崩溃（`ObjectDisposedException: StyledChoicePopup`）与入场首帧细节（`v7.7.3`）**：
  - **异步延迟销毁弹出窗，彻底根除鼠标点击选项时 `Control.WmMouseUp` 访问已释放对象崩溃**：[RemoteTheme.cs](src/RemoteTheme.cs) 在 `StyledChoiceBox.ClosePopup` 中改为立即停表隐藏（`StopAnimationsAndHide()`）并通过 `BeginInvoke` 延后至下一消息循环执行 `Close + Dispose`，并将主窗 `Deactivate/Move/Resize` 监听移至 `popup.Show` 之后、拦截孤立 `WM_LBUTTONUP`、构造阶段预设入场透明度与偏移并设 `AutoScaleMode.None`，同时在滚轮滚动时实时更新悬停条与滑块状态。
  - **补齐真实 Win32 鼠标消息派发自检**：[SelfTest.cs](src/Backend/SelfTest.cs) 直接向活体 `StyledChoiceBox` 与 `StyledChoicePopup` 句柄派发 `WM_LBUTTONDOWN` / `WM_MOUSEMOVE` / `WM_LBUTTONUP` 回归验证零异常、单对钩、正确提交选中与延迟释放归零。

- **全局二级下拉选择栏重构：自定义圆角悬浮层、单选中对钩、极细胶囊滚动条与 120Hz 交互动效（`v7.7.2`）**：
  - **彻底告别原生 `ComboLBox` 的裁切窄窗与蓝框粗滚动条**：[RemoteTheme.cs](src/RemoteTheme.cs) 重构 `StyledChoiceBox` 并内置自定义无激活圆角弹出窗 `StyledChoicePopup`（覆盖全部 13 处二级下拉选择栏），统一按真实展开行高计算高度与防截断宽度，2～10 项全量完整展示零滚动条，底边空间不足时自动向上翻转展开，超出可视高度时仅显示 4px 极细悬浮胶囊滑块（悬停/拖拽平滑加粗至 5.5px）。
  - **根除鼠标划过每行误打对钩残留并补齐交互动效**：将真实选中态 `committedIndex` 与悬停态 `hoveredIndex` 严格解耦，对钩 `✓` 与粗体仅绘制在当前已确认项上；内置 135ms 淡入微滑展开动效、115ms `EaseOutQuint` 丝滑跟随悬停高亮条、平滑滚轮缓动、按压反馈与全键盘方向键/回车/Esc 导航，并在 [MainForm.cs](src/MainForm.cs) 精准隔离弹出层滚轮路由与窗口失焦/滚动自动收起。

- **彻底根除防窥屏下桌面右键点击「刷新」瞬闪菜单项穿透（`v7.7.1`）**：
  - **瞬态关闭 Win32 菜单选中淡出特效（`SysFader`）并保证全路径还原**：Windows 默认开启的 `SPI_GETSELECTIONFADE` / `SPI_GETMENUFADE` / `SPI_GETMENUANIMATION` 会在点击桌面右键「刷新」瞬间在顶层 `HWND_TOPMOST` 独立创建 `SysFader` 淡出窗显示刚点的「刷新」一项；[PrivacyCurtainForm.cs](src/PrivacyCurtainForm.cs) 新增 `MenuEffectSuppressionGuard`，仅在实时防窥激活时以内存态（`fWinIni = 0`，不改写注册表）暂关上述三项并在退出防窥、`Dispose`、紧急逃生回退及 `ProcessExit` 时按序幂等恢复原用户设置。
  - **补全右键菜单/淡出窗类名与同层异步降序锁，输入守卫前置唤醒**：[PrivacyCurtainForm.cs](src/PrivacyCurtainForm.cs) 将 `SysFader` / `SysShadow` / `ComboLBox` / `DropDown` / `MenuSite` 与 Win11 现代右键菜单 `PopupWindowSiteBridge` / `DesktopWindowContentBridge` 纳入防窥监控类，对 `EVENT_SYSTEM_MENUSTART..MENUPOPUPEND` 强制提顶并对残余同层顶窗异步降序到防窥幕布后（`SWP_ASYNCWINDOWPOS | SWP_NOREDRAW` 不阻塞）；[BoBoCoreInterop.cs](src/Backend/BoBoCoreInterop.cs) 与 [BoBoSystemService.cs](src/Backend/BoBoSystemService.cs) 将 `RemoteInputHook` / `RemoteTextInputHook` 前置于输入注入之前，在 Explorer 收到点击前即切入 `1 ms` 高频守卫。

- **「全部设备」实时收录刚连上的被控主机（不破坏临时协助不落盘隔离，`v7.6.30`）**：
  - **活跃远控会话与本次临时协助主机立即可见**：[BoBoIdentity.cs](src/Backend/BoBoIdentity.cs) 新增内存级 `ListSessionPeers()` 快照（保持 `ListAuthorizedPeers()` 仅返回持久化授权列表，临时协助仍绝不写入 `authorized-peers.dpapi`）；[MainForm.Devices.cs](src/MainForm.Devices.cs) 刷新「全部设备」时合并当前活跃远控主机（在线标注 `当前远控中`）、进程内临时协助主机（`本次临时协助（不记住）`）与本次运行最近连接展示条目（不授予免密信任，断开后重连仍须新配对码），并按 `NodeId` 自动去重合并多端点。
  - **连上即自动解除隐藏并刷新列表**：[Settings.cs](src/Backend/Settings.cs) 新增 `DeviceCatalogStore.Unhide()`，[MainForm.cs](src/MainForm.cs) 在 `StreamConnected` 与 `SessionEnded` 时自动解除此前手动隐藏状态并即时刷新「全部设备」，解决跨网直连或默认「仅允许本次」连上后刷新列表不见主机的问题。

- **防窥零闪帧与自启可靠闭环、带宽 2–3M 锁死与静止省流区分、超级屏「跟随主控 / 跟随被控」重构与黑白极简连接动效（`v7.6.29`）**：
  - **彻底根除防窥屏在桌面刷新 (F5) 与打输入法 (IME) 时的 1 帧闪屏**：[PrivacyCurtainForm.cs](src/PrivacyCurtainForm.cs) 为防窥幕布引入 `32bppPArgb` 离屏缓存位图并按分钟刷新（消除每秒 4K 全屏重绘与擦底闪烁），`WndProc` 吞掉 `WM_ERASEBKGND` 并拦截 `SWP_HIDEWINDOW`，所有 Z 序重申带 `SWP_NOREDRAW`，换屏重绘先 `Update()` 再替换旧窗；补全 Win10/11 现代 IME（`Windows.UI.Core.CoreWindow` / `Xaml_WindowedPopupClass` / `MSCTFIME UI` / `CiceroUIWndFrame` / `TextInputHost`）及桌面刷新（`Progman` / `WorkerW` / `SysListView32` / `F5`）监控类并启用 `1 ms` 高频突发守卫。
  - **修复双端开启自动防窥仍偶发漏进防窥模式**：[BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) 在 `START_STREAM` 首帧前统一检查主控 `requestPrivacy` 与本机 `AutoOnRemote` 并同步拉起防窥；[MainForm.cs](src/MainForm.cs) 与 [PrivacyWallpaper.cs](src/Backend/PrivacyWallpaper.cs) 新增系统真实锁屏态自愈 `ReconcileLiveSessionLockState()`，修复瞬态激活失败误调 `OnManualExit` 永久抑制重试的缺陷，并在 [NativeStreamForm.cs](src/NativeStreamForm.cs) 补加连接后 450ms 自动兜底重试。
  - **修复非局域网码率被误锁 2–3M 及 `(带宽受限)` 误报**：[BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs) 改取轻量 `AUTH_RESULT` 最小 RTT 避免首次枚举显示器拖高 `initialRttMs` 触发 3.2M 慢启动；[BoBoUdpTransport.cs](src/Backend/BoBoUdpTransport.cs) 修复热身期误标 `IsBandwidthLimited`、放宽单包 10ms 正常抖动对 `bottleneckCeilingKbps` 爬坡的冻结及低码区静态桌面 `appLimited` 判定；HUD 在高设定低实时码流且无受限时清晰标注 `(静止省流)`。
  - **重构超级屏逻辑并开放「跟随被控端 / 跟随主控端」独立选择**：参考 UU 远程 / Parsec / Apollo 最佳实践，[bobo_core.cpp](native/bobo-core/src/bobo_core.cpp) 升级 `BoBoHost_ApplySuperDisplayEx` 支持近比例（`<=2.5%`，涵盖 `1366×768` / Mac 刘海屏）与跨比例容差（`<=14%`）匹配；[BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) 解除 `PreserveTierResolution` 对超级屏的误拦截；在 [MainForm.Pages.cs](src/MainForm.Pages.cs) 串流设置、[StreamControlCenter.cs](src/StreamControlCenter.cs) 单层聚光灯「画面适配」与经典菜单全量开放 **跟随被控 / 跟随主控 / 超级屏** 一键热切（窗口与全屏统一按主控物理显示器分辨率点对点匹配，断开或切回跟随被控立即还原主机原屏）。
  - **连接卡片与悬浮球回归黑白简约视觉**：将 [NativeStreamForm.cs](src/NativeStreamForm.cs) 的 `ConnectingOverlayCard` 链路画布与 [StreamToolbarOverlay.cs](src/StreamToolbarOverlay.cs) 菲涅尔高光统一调整为纯白/暖灰/炭黑单色极简风格与沉稳静态节点平滑单色光流，与 Codex 极简画布完全统一。

- **光学链路过渡卡片、防窥壁纸「长虹棱镜 / 磁力点阵」新预设与悬浮球菲涅尔亮边质感（`v7.6.28`）**：
  - **串流连接/重连卡片升级为弹性贝塞尔节点光流 + 磁力微点向量场**：重构 [NativeStreamForm.cs](src/NativeStreamForm.cs) 的 `ConnectingOverlayCard`，以深邃黑曜石光学画布呈现 `LOCAL → REMOTE` 极简节点卡与水平切线锁定的 3 次贝塞尔光流曲线，底层 `17×5` 磁力微点随信号光点或悬停指针按高斯衰减柔和外推并泛起天蓝微光（重连/回退转琥珀色、错误转红虚线）；首帧上屏隐藏后立即停表，串流期间零占用。
  - **新增「长虹棱镜」与「磁力点阵」两款内置防窥壁纸预设及交互式预览**：[PrivacyWallpaper.cs](src/Backend/PrivacyWallpaper.cs) 扩展 `PresetReededGlass (4)`（纯黑钴蓝光核 + `cos(phase*2π)` 竖向棱纹折射光柱与脊线高光）与 `PresetMagneticField (5)`（`17×9 = 153` 颗极简微粒向量场），完整保持 `0..3` 旧配置向后兼容；[MainForm.Display.cs](src/MainForm.Display.cs) 防窥主题升级为 `2×3` 布局，预览显示器支持切换长虹棱镜一次性 520ms 扫光及磁力点阵悬停轻推，全屏防窥静态渲染零后台开销。
  - **串流悬浮球双方向菲涅尔亮边质感升级与光学交互自检**：[StreamToolbarOverlay.cs](src/StreamToolbarOverlay.cs) 为悬浮球与贴边把手叠加柔和顶光渐变、`135°` 双方向菲涅尔内高光与状态点柔光晕，完整保留零粘滞跟手拖动；[SelfTest.cs](src/Backend/SelfTest.cs) 新增 5 项光学曲线/向量场/折射公式、预设持久化及离屏 GDI+ 渲染自检。

- **临时协助全端权责收口、在途文件即时中止、选路断流计时解耦与移动多地址邀请（`v7.6.27` · [深度调研与架构记录](docs/STREAMING-QOS-AND-CLARITY-ARCHITECTURE.md)）**：
  - **[P0] 结束临时协助时即时中止已开始的跨连接文件读写**：`EphemeralPeerGrant` 现绑定独立 `Revoked` 状态与 `GrantCts` 取消令牌并串联至所有 `FILE_OFFER` 写入与 `FILE_PULL_REQ` 读取通道；桌面临时会话正常断开、主机主动断开/接管或撤销授权后，另一条连接上正在进行的文件传输会被立即中止并清理半成品 `.part` 文件，不再继续完成落盘。
  - **[P1] 「仅允许本次」与文件权限隔离覆盖全部四端被控宿主**：Android (`BoBoHostServer.kt`) 与 Apple (`BoBoHostServer.swift` / macOS / iOS) 被控端同步支持默认「仅允许本次（不落盘）」与「记住此设备」切换及临时会话文件开关，消除帮人操作手机或 Mac 时的授权行为差异。
  - **[P1] 备用线路回包不再掩盖当前视频线路断流 & iOS/macOS 重连计时防串轮**：Windows 客户端按候选路径分别记录收包时间，备用线路 `ProbeOnly` 应答绝不刷新当前主路的 4.8 秒断流退避计时器；Apple 端新增 `@MainActor BoBoReconnectAttemptGate` 为每轮重连绑定独立超时任务与代际 ID，杜绝旧轮 10 秒计时器误杀新一轮切网重连。
  - **[P1/P2] 移动端/macOS 完整邀请多地址顺序回退 & 发送端 40s 文件确认等待**：Android、iOS、macOS 完整解析邀请口令中的主地址与全部备用地址（含 `备用地址：` 逗号/空格与 `bobo://` URI）并按顺序探测回退；Windows/Android/Apple 发文件等待 `FILE_ACCEPT` 超时统一拉长至 `40s`，覆盖被控端 `30s` 临时文件确认弹窗。

- **临时协助权限最小化、设备真实就绪态分级、实测质量选路、移动端/macOS 自动重连与发文件入口（`v7.6.26` · [深度调研与架构记录](docs/STREAMING-QOS-AND-CLARITY-ARCHITECTURE.md)）**：
  - **[P0] 区分「仅允许本次」与「记住此设备」兼临时会话文件权限隔离**：Windows 本机配对卡片新增显式授权范围选择（默认「仅允许本次（临时协助，不记住）」，不写入持久化 `authorized-peers.dpapi`，断开即自动撤销、异常掉网仅保留 60 秒重连宽限），默认关闭新安装远程文件读写权限；临时协助会话默认拒绝文件读写，须勾选「临时会话允许传文件」或经被控端独立确认弹窗放行；同步补齐 `FILE_LIST_REQ` / `FILE_PULL_REQ` 认证前拦截，并在 Android/Apple 客户端同步支持内存级临时信任。
  - **[P1] 设备列表诚实分级与分端明确指引 + 一键粘贴邀请口令**：`DevicePresenceState` 细分为「可远控」「设备在线，远控未就绪」「待验证」「离线」；Tailscale 在线节点不再直接绿标“在线”，而是异步轻探 BoBo 服务就绪状态并区分未启动、关闭被控与仅托盘静默，连接失败时按【请在被控端操作】/【请检查双端跨网通道】给出明确排障步骤；「复制并分享」附带主/备地址与 4 位配对码，主控端直接粘贴整段邀请口令即可一键提取地址与配对码并连入。
  - **[P1] 基于实测出画与链路质量的 UDP 双向选路与持续劣化退避**：新增 `BoBoUdpPathQualitySelector` 与 `BO74` 无扰 `ProbeOnly` / `ExplicitSwitch` 协议，停止公网 IPv6 单包盲目抢占更稳定的系统 Tailscale 线路；综合多拍 RTT、抖动、探针丢包与真实视频收帧/残帧丢弃率双向切路，并在持续高抖动/高丢包或残帧停滞（即使仍断续收包）时自动切备选路或优雅回退可靠 TCP+TLS。
  - **[P1/P2] Android / iOS / macOS 全量自动重连、移动发文件 UI 与 Go `1.27.4+` 文档对齐**：将 Windows 的多轮退避自动重连、保留画质/显示器/输入设定、等待真实首帧上屏以及收到 `SESSION_ENDED`（主机主动断开/撤权/抢占）立即止损规则完整带入 Android、iOS 与 macOS；在 Android/iOS/macOS 串流控制中心正式开放「发送文件」入口（复用 SHA-256 校验传输），并修正源码构建 Go 版本说明为 `1.27.4+`。

- **重复尖峰不降档、系统 Tailscale UDP 通路修复、240 Hz `160 帧`重传缓存与真实 TCP 发速（`v7.6.25` · [深度调研与架构记录](docs/STREAMING-QOS-AND-CLARITY-ARCHITECTURE.md)）**：
  - **3 点中值滤波免疫每 3 秒反复 `480 ms` 尖峰**：[BoBoUdpTransport.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoUdpTransport.cs) 新增 `Median3(rttWin0, rttWin1, rttWin2)` 对单样本异常毛刺先滤除再平滑 `smoothedRttMs`，并对 `rttJitterMs` 单跳限制 `120 ms` 封顶、`Overuse` 锁顶限定仅在存在 `deliveryGap` 时激活；彻底解决连续 54 秒周期 `480 ms` 尖峰将 45M/144Hz 拖垮到 `2.73M/30Hz` 的问题，同时保留连续真排队秒降能力。
  - **修复系统 Tailscale UDP 收包被回环过滤误弃回归**：[BoBoNatTraversal.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoNatTraversal.cs) 新增独立候选 **`KindTailscale`（Rank `30`，高于中转与内置 `tsnet`、低于 STUN/IPv6/LAN）**，[BoBoStreamClient.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoStreamClient.cs) 通过 `IsPacketFromActiveUdpPath` 仅对内置回环桥接 `KindTsNet + Loopback` 限定回环源地址，恢复系统 Tailscale 直连 P2P UDP 视频正常收包。
  - **160 帧 / 24 MiB 环形重传缓存 + 静帧高 RTT 防误报与真实 TCP 发速**：`BoBoUdpRetransmitCache` 扩至 **`160 帧 / 24 MiB`**（`240 fps` 保留 `667 ms`，匹配主机 `550 ms` NACK）；`WeakNetworkAdvisoryEvaluator` 对应用层静态限速桌面（发≈收）不再触发 `"链路带宽约 2.0M"` 误报；[BoBoHostServer.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoHostServer.cs) 改为在 `DrainSendQueueAsync` 中 `WriteFrameAsync` 真正完成写盘发送后才累加 `tcpSentMediaBytesTotal`。

- **解决双端开代理变慢/DERP 绕行海外、静态桌面误锁 `2M (带宽受限)` 与 `2.5%` 丢包 + `30–500 ms` 抖动（`v7.6.24` · [深度调研与架构记录](docs/STREAMING-QOS-AND-CLARITY-ARCHITECTURE.md)）**：
  - **内置 `BoBoTsNet` 代理分流隔离（DERP 与 IP 直连不再被 Clash/FlClash 劫持）**：[BoBoEmbeddedTailnet.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoEmbeddedTailnet.cs) 拉起 `BoBoTsNet` 时设置 `TS_DISABLE_FEATURE=useproxy`，由 [main.go](file:///e:/各类文件/DSH%20工作文件夹/双端远程/native/bobo-tsnet/main.go) 注册分流钩子 `boboSmartProxyFromEnv`——**仅 `controlplane/login/log.tailscale.*` 控制登录域名按需走系统代理，所有 DERP 中继、IPv4/IPv6 与 `.ts.net` 一律直通绕过 `127.0.0.1:7890` 等本机代理**；同步过滤 `Clash / Mihomo / FlClash / Sing-box / aTrust` TUN 网卡与 `198.18.0.0/15` Fake-IP，消除代理开启下 `DERP(nue) 2.126s` 海外绕行陷阱。
  - **对照宿主真实发码 `actualSendKbps`，彻底摘除静态桌面“假 2M 带宽受限”**：[BoBoHostServer.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoHostServer.cs) 在 UDP Pacer 与 TCP `TELEMETRY` 采样 `200 ms` 真实发送速率并传给 `BoBoAdaptiveBitrateController.OnTelemetry(..., actualSendKbps, ...)`；引入 `appLimited` 对照，静止屏幕本身只编发 ~2M 时绝不再触发 `receiverBacklogged` 或把 `bottleneckCeilingKbps` 焊死在 2M，队列排空自动解封并阻止 [WeakNetworkAdvisoryEvaluator](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/NativeStreamForm.cs) 对静态画面误弹窗。
  - **对标 UU 远程的高抖动与随机丢包容错（`30–500 ms` 波动 + `2.5%` loss 稳态回升）**：孤立单次 `>= 420 ms` 毛刺不再直接腰斩码率，需持续平滑排队或极端丢包才触发 `severeCollapse`；将 `Overuse` 丢包门限抬至 `>= 5.5%`（交由 `G=3/5` FEC 与与客户端对齐的 **`550 ms / 22%` 主机 NACK 窗口**消化 `~2.5%` 随机丢包），并在 `< 12M` 排空区间以 `+22%` 步长顺畅爬坡回升。

- **跨网弱网（移动无线 ↔ 校园网）“既糊又卡”根治、UU 式弱网降质提示与主机后台被控权限闭环（`v7.6.23` · [深度调研与架构记录](docs/STREAMING-QOS-AND-CLARITY-ARCHITECTURE.md)）**：
  - **编码前 `FrameDropper` 背压门控（根除 1 FPS 模糊 IDR 死循环）**：借鉴 WebRTC `FrameDropper` 与 CrossDesk/MiniRTC，新增 `BoBoHost_SetTransportBacklogMs`（经受保护 `SYSTEM` 服务管道 `OpSetTransportBacklogMs=23` 直达采集线程），由 UDP Pacer 与 TCP 出站队列实时回传发送积压，在 `>= 55 ms` 时于 `CaptureFrame` **之前**跳过采样并凭 `deferredMotionPending` 队列排空后补发终帧；同时将 Pacer 关键帧超时宽限改为按码率动态计算（`450–1200 ms`），彻底消除编码后丢帧破坏 H.264 参考链引发的无限糊屏 IDR 风暴。
  - **低码率分辨率感知 VBV 下限 + 清晰度优先平滑降帧阶梯**：`MfH264Encoder::ApplyRateControlBufferAndQp` 在 `< 8 Mbps` 下按像素量强制保底 `128–192 KB` VBV（不再压至低于单帧 IDR 的 `32 KB`）；`BoBoAdaptiveBitrateController.ComputeClarityFpsCap` 在真实带宽瓶颈下按 `14M→满帧 / 7.5M→90Hz / 4M→60Hz / <4M→30Hz` 先降帧再保分辨率，稳住单帧锐度。
  - **跨网宽容 FEC/NACK + `BoBoTsNet` 有界防阻塞 + UU 式右上角 `WeakNetworkBanner`**：干净 `65–119 ms` 跨网保留 `G=5` FEC 省出带宽；重传缓存扩至 `64 帧 / 16 MiB`（`maxAhead=48`、`nackGraceMs=520 ms`、NACK 上限 `450–550 ms`）；`BoBoTsNet` Host UDP 出站新增 `192` 槽队列与 `200 ms` 写超时；取消 `260 ms` 激进重配改为 `650 ms` 仅兜底旧端，并新增右上角**非抢焦点弱网建议横幅**（一键按吞吐智能切换 `1080p60` 或 `720p30`）。
  - **主机未开桌面客户端不被随意连入**：移除 `MainForm.OnFormClosing` 中 `privacyConfig.AutoOnRemote` 自动将关闭 `×` 劫持为隐入托盘的逻辑；新增 **`allowBackgroundIncoming`（「后台无人值守被控」，默认关闭）** 与 `BoBoHostServer.BackgroundIncomingBlocked`，主窗口关闭或托盘隐藏时默认以 `HOST_CLIENT_CLOSED` 拒收新控制连入。

- **彻底根治跨网/Tailscale/公网 IPv6 下 RTT 膨胀与模糊死循环（`v7.6.22` · [深度调研与架构记录](docs/STREAMING-QOS-AND-CLARITY-ARCHITECTURE.md)）**：
  - **准确剥离物理千兆内网与受限宽带直连**：`BoBoProtocol.IsPrivateLanIp` 显式排除 Tailscale 虚拟 IPv6（`fd7a:115c:a1e0::/48`）；移除将 `<=22 ms` 公网 IPv6 与 `rank>=50` 误提权为千兆内网的逻辑，取消非物理内网跳过包间隔的 `cleanLanFastBurst` 微突发并加装 `400/1000 ms` 慢启动热身与 `16 KB` Pacer 突发上限，彻底消除首帧及公网高刷直接灌爆浅队列的 Bufferbloat 根源。
  - **接收吞吐闭环 + GCC 早期延迟梯度护栏**：客户端缩短 `ClientMeasuredRecvKbps` 采样至 `200 ms` 并扩展 `15 B` UDP `Feedback`（及 TLS `TELEMETRY`）回传真实交付速率；手选（`高清/超清/原画`）与自动档位均接入 `queueDelay >= 16 ms` 接收容量锁顶与 `1.04–1.12` 紧凑 Pacer 排水系数，避免无视链路上行天花板猛撞墙后再崩盘跌至 `600 kbps` 糊屏（同时为未升级旧版宿主增设客户端失控 RTT 保护）。
  - **零重建严格 `CBR` 码控与分档自适应 `GPU CAS`**：`MfH264Encoder` 统一优先严格 `CBR` 兼极浅 VBV（`<=1–1.5 MiB`），将决定静止文字锐度的 `MinQP (3/11/20/22)` 与按实时链路动态防爆的 `MaxQP (34..45)` 解耦，删除 `RunEncodeLoop` 因码率调降/爬坡而每秒重建 MFT 狂吐巨型 IDR 的逻辑；`BoBoClient_SetSharpness` 按「高清 0 / 超清 32 / 原画 58」联动锐度并在弱网低码下自动归零防放大块效应。

- **画质清晰度真阶梯（`高清 → 超清 → 原画`）、`30–240 Hz` 真高刷落地与锁屏服务管道闭环（`v7.6.21`）**：
  - **打通「高清 → 超清 → 原画」真实分辨率与编码质量阶梯**：在 `SessionDisplay` 新增 `PreserveTierResolution` 兼持久化真实 `NativeDesktopWidth/Height`（全屏超级屏降分后切换「超清/原画」即时无黑屏还原物理原生分辨率、不再覆盖客户端原生基准或被 1080p 视口钳制）；确立确定性阶梯 `ResolveQualityTierSize`（4K 宿主下高清 `1920×1080` → 超清 `2880×1616` → 原画 `3840×2160`；1080p 宿主下高清 `1280×720` → 超清 `1920×1080` → 原画全像素峰值码率），联动超清/自动档位重开 `HEVC (H.265)` 与 `MfH264Encoder` 分档 `PeakConstrainedVBR`（`>=15M` `MinQP=6` / `>=36M` `MinQP=2`），并为 `NativeStreamForm` + `SmoothWindowDragger` 启用 `Per-Monitor V2` 1:1 物理像素视口消除多屏/高分屏 DWM 位图模糊，同时合并原子 `RECONFIGURE` 兼回显实效生效参数 Toast。
  - **彻底打通 `30–240 Hz` 刷新率热切换与零回滚防拍频**：修复 `DesktopHelperClient.ReadLoop()` 长期遗漏 `OpRefreshHzReply (109)` 与 `OpDisplayScaleReply (110)` 导致的 `800–1500 ms` 假超时、`RestoreSuperDisplay` 异步竞态及未升级锁屏服务在未锁屏桌面下劫持新版 `BoBoCore.dll` 的根因；支持窗口化、原画与跨比例（如 `16:10` ↔ `16:9`）连接按 `>=90 Hz` 原生分辨率直接提频宿主物理显示模式；消除 `BoBoHost_ReconfigureEx` 首帧超时瞬态误回滚（`1650 ms` 重试窗口）、引入 `leadUs` 提前唤醒修复 `curFps < captureRefreshHz` 下的 DXGI VBlank 相位减半掉帧（`144 Hz` 下稳跑 `60/90/120`）、按硬件真实帧率上限折算 MFT 码控防止过冲重启，并补齐 IPv6 链路/ULA 局域网识别与轻度抖动（`Hold`）下保留 `180/240 Hz` 高帧与 `Auto` 升码。

- **Win10 彻底零粘滞直拖 & 原画/超清与真高刷底层根治（`v7.6.20`）**：
  - **彻底根除 Windows 10 客户端拖窗粘滞**：修复 `MainForm` 因不支持 Win11 attribute 33 而跳过 Win10 `DWMNCRP_ENABLED` 的缺陷；将 `SmoothWindowDragger` 节拍收紧至 `2.0–4.0 ms`、`QueryDisplayRefreshHz` 改用零创建开销 `EnumDisplaySettingsW`、引入 `PostMessage` (`BeginInvoke`) 优先尾帧追赶绕开 Win10 低优先级 `WM_TIMER` 饥饿并启用 `SWP_NOCOPYBITS` 跳过 `win32k` 客户端区位图拷回；补齐窗口化 `NativeStreamForm` 原生标题栏 `HTCAPTION` 直拖接管，并免除拖动中逐像素 `Screen.FromControl` 与隐藏态 HUD 刷新。
  - **真正拉开「高清 / 超清 / 原画」清晰度差距并打通 `180–240 Hz` 全链路**：修复 `MfH264Encoder::Open`（与 `BoBoHost_ReconfigureEx`）遗留 `144 Hz` 硬截断回落 `60 FPS` 的缺陷；当流中码率显著拉升（`>= 1.35×`）或人工切换画质档位时自动重开硬件编码器，根除 NVIDIA NVENC / AMD AMF 长期锁死在起步 `3.5–6 Mbps` 导致的各档同糊问题；窗口化「超清 / 原画」通过 `SessionDisplay` 拒绝被小窗口强行降采样至 `720p`，开放异步硬解 `HEVC (H.265)` MFT 解锁 (`MF_TRANSFORM_ASYNC_UNLOCK` + `IMFMediaEventGenerator`)；按档位拉开多参考帧（`2–3` 帧零重排）、`PeakConstrainedVBR`（原画 `42–160 Mbps` · `MinQP=2 / MaxQP=24`）与 3 段快速静止文字精修，并将局域网 TLS 握手 RTT 宽限调至 `55 ms` 兼直连升优直达高码满帧。

- **全链路双击防抖原子透传 & `2.8K / 240 Hz` + GPU CAS 锐化与静态文字精修（`v7.6.19`）**：
  - **彻底根除远控桌面图标、浏览器链接与文件夹双击无响应**：主控端原生视口（`ClientViewportWndProc`）与宿主端（`BoBoHost_InjectInput`）双双切入瞬时 `Per-Monitor v2` 物理像素坐标系并用准确像素中心公式（`((x - origin) * 65536 + 32768) / span`）消除虚拟桌面偏移误判；客户端新增 `180 ms` 按住防误拖与双击像素锁定，UDP 协议栈通过预点击标识把 `[AbsMove + MouseDown]` 打包进同一数据报并清除过期冗余移动，宿主端同步具备防微抖保护、双击坐标锚定与 `<12 ms / <8 ms` 爆发退聚间隔（含触控双击防抖），桌面图标与网页链接双击零丢漏。
  - **`2.8K / 4K @ 240 Hz` 物理屏智能自适应、`CABAC` + 静态高画质落定（Crisp-Settle）兼 `GPU CAS` 对比度自适应锐化**：默认「自动推荐」不再固定下发 `1080p @ 60fps · 10 Mbps`，改为按实测路线与物理显示模式（`EnumDisplaySettingsW`）自动解锁原生/超清分辨率与最高 `240 Hz` 刷新率；采编全面开放至 `15–240 Hz`（控制中心同步支持 `180 / 240 Hz`）、修复 DXGI `VBlank` 等待截断与 Wi-Fi 双包突发过早丢帧、放宽千兆直连 P 帧零休眠突发、下调静态 `MinQP`（`8–16`）兼显式启用 H.264 `CABAC` 与运动停止后 `+70 ms / +200 ms` 静态文字精修帧（Crisp-Settle），并在主被控两侧关闭驱动电影降噪叠加客户端全屏 **Contrast-Adaptive Sharpening (`d3dcompiler_47.dll` GPU Shader，无损回退直接 Blt)**，文字与代码边缘锐利跟手全面超越常规流控表现。

- **校园网跨 VLAN/CGNAT 直连提权、NVIDIA NVENC 码率防超发与 `2000ms` 拥塞雪崩熔断（`v7.6.18`）**：
  - **校园网跨子网与物理 CGNAT 优先直连，摆脱误走跨洋 DERP 中继**：`TryResolveDirectLanHostAsync`（`BuildOrderedDirectProbeTargets`）不再把跨楼栋/跨 AP 的校园网三层私网地址（如 `10.x` ↔ `10.y`、`172.16–31.x`）以同 `/24` 规则拒之门外；`BoBoProtocol.GetLocalLanIpv4Addresses` 与 `BoBoNatTraversal` 精准按物理/虚拟隧道网卡区分，保留物理网卡下的校园网 `100.64.0.0/10` 地址并依托 `BoBoEmbeddedTailnet.IsKnownTailnetVirtualIp` 严格识别真实虚拟组网节点，彻底避免同校双机被迫走中继绕行。
  - **英伟达 NVENC 码率/QP 解箍与超发重开自愈**：放宽 `MfH264Encoder::ApplyRateControlBufferAndQp` 中过严的 `MaxQP` 钳位（避免复杂画面或切屏帧在 NVENC MFT 下无视 CBR 预算暴力超发）并收紧中低码率 VBV 缓冲区上限（`256–768 KiB`）压低 IDR 突发尖峰；`RunEncodeLoop` 实时统计 `1.2 s` 滑动实际输出码率并在陡降 `>= 45%` 或实测持续超发 `> 1.85×` 时自动重开编码器，根治部分 NVENC 异步 MFT 忽略流中 `ICodecAPI` 降码的问题。
  - **彻底根除 IDR 关键帧风暴、NACK 放大与 `/udp-bridge` 缓冲膨胀**：收紧 `HostUdpSession` 发送队列上限至 `10–16` 帧（超时阈值 `75–160 ms`）并禁用过期 IDR 重新回队，溢出请求关键帧增加 `max(850 ms, 1.6×RTT)` 防抖；高 RTT（`>= 280 ms`）或重度丢包（`>= 18%`）时自动熔断 NACK 重传并将正常窗口重传上限按当前步调码率的 `~25%` 动态缩放，拥塞下停止无条件放大固定档位线速预算；固定与自动档位统一接入 `>= 420 ms` RTT / `>= 14%` 丢包严重拥塞熔断（急降并短暂降至 `30 fps`，恢复正常后自动回升满速）；`bobo-tsnet` `/udp-bridge` 改为 `32` 包有界防阻塞丢老队列兼 `250 ms` 写超时防 `2000 ms` 中继膨胀。

- **高回报率鼠标零粘滞顶栏直拖与 Win10 DWM 合成减负（`v7.6.17`）**：
  - **彻底消除拖动顶栏的粘滞感与弹性滞后**：新增 `SmoothWindowDragger` 直接接管 `MainForm` 顶栏与 `NativeStreamForm` 窗口化顶栏拖动，绕开 Windows 内置 `DefWindowProc(WM_NCLBUTTONDOWN, HTCAPTION)` 在 1000Hz–8000Hz 鼠标下逐包同步调用 `MoveWindow`（触发每包 `WM_GETMINMAXINFO` 与 165 子句柄重扫）造成的输入队列积压及 `4px` 起拖死区；改为按显示器真实刷新率（`CreateDC` + `GetDeviceCaps(VREFRESH)`，144Hz 约 `5.9 ms`）合并节拍、实时读取硬件 `GetCursorPos` 并以 `SetWindowPos(SWP_NOSENDCHANGING)` 零开销位移，辅以 `1 ms` 尾帧定时器在停手/松手瞬间 1:1 精准贴合光标。
  - **Win10 移除冗余 DWM 玻璃帧开销、缩放/悬浮球同步节流与 UIPI 唤醒加固**：Windows 10 下跳过触发每帧额外合成开销的 `DwmExtendFrameIntoClientArea`（Win11 保留原生 `DWMWCP_ROUND` 硬件圆角阴影）；`WindowMessageFilter` 8 向拉伸与 `StreamToolbarOverlay` 悬浮球拖动同步启用刷新率合并与 `SWP_NOSENDCHANGING`；`BorderFramePanel` / `CaptionPassThroughGrid` / `HitTestEdge` 缓存 DPI 缩放消除逐消息 P/Invoke，并对 `WmShowExistingInstance` 放行 UIPI（`ChangeWindowMessageFilterEx`）防止提权后二次点击无响应。

- **远控双击修复与全链路超低延迟流畅度优化（`v7.6.16`）**：
  - **修复远控画面双击无响应**：移除原生视频视口 `BoBoV6InProcViewport` 窗口类的 `CS_DBLCLKS` 样式，并同步在 `ClientViewportWndProc` 中对 `WM_LBUTTONDBLCLK` / `WM_RBUTTONDBLCLK` / `WM_MBUTTONDBLCLK` / `WM_XBUTTONDBLCLK` 全量兜底转发鼠标按下事件，彻底解决快速双击第二下被系统吞掉的问题（新增原生与 UDP 连续双击自检断言）。
  - **消除采编 VBlank 相位抖动与硬件单通低延迟提速**：`ScreenCapturer` 缓存输入/输出 `VideoProcessorView` 免除每帧重建开销，当 DXGI 采集频率不低于主机物理刷新率时由 DWM VBlank 直接驱动、跳过竞争性软件 `nextDeadline` 休眠；`MfH264Encoder` 将 `QualityVsSpeed` 调整至实时单通低延迟区间（`18–35`，同时保留各档 `MinQP`/`MaxQP` 清晰度阶梯）并将异步 MFT 等待缩短至 `2 ms`；主机 `BoBoHost_InjectInput` 改用零堆分配 `2s` 缓存表，彻底消除每 `250 ms` 在 UDP 线程上枚举显示器的微卡顿。
  - **客户端 `1 ms` 系统定时精度、解码视图缓存与超跟手鼠标/传输**：客户端 `RunDecodeLoop` 启用 `ScopedTimerResolution1ms` 与 `THREAD_PRIORITY_ABOVE_NORMAL`（与主机采编线程同步提权），让 `Task.Delay` 与 `sock.Poll` 摆脱 Windows 默认 `15.6 ms` 量化抖动；`D3D11Renderer` 新增 D3D11VA 解码纹理数组与 `gpuCopyNv12` 的 `InputView` 缓存并将后台静默截图 VRAM 拷贝间隔放宽至 `2 s`；平滑化 `skipPresent` 防双包偶发跳帧；客户端鼠标 UDP 限频缩至 `2.0 ms`（`500 Hz`）兼 `2 ms` 尾包补发，UDP 接收改用单轮最多 `64` 包批量排空与 `3–12 ms` 校验后快速 NACK，干净局域网 P 帧（`<= 64 KB`）启用零休眠突发发送兼紧凑非关键帧队列上限。

- **DWM 原生硬件阴影与零粘滞拖动、无残影平滑滚轮兼悬停/二级弹层精修（`v7.6.15`）**：
  - **DWM 硬件阴影与内核级 `HTCAPTION` 零粘滞拖窗**：移除 `MainForm` / `StreamToolbarOverlay` 的 GDI `CsDropShadow` 窗口锯齿滞后，启用 Win10/11 DWM 原生阴影与 `DWMWCP_ROUND` 圆角，通过 `WM_NCHITTEST`（`HTCAPTION` + 顶部改尺寸热区 + `5px` 最大化拖出还原）交由系统内核零延迟跟手拖窗；悬浮球改为 `4px*scale` 启动兼 `SetWindowPos` 1:1 跟手位移并缓存裁剪 `Region`，原生串流顶栏拖动不再逐像素重算视野与裁角。
  - **异步 `BitBlt` 清零 · 上下滚轮零残影流畅滚动**：`WorkspaceFrame` 与 `SlimScrollViewport` 启用 `WS_CLIPCHILDREN`，`GridPanel.OnPaintBackground` 直接实色接管 `ResolveSurface` 绘制以跳过 WinForms 多层透明回溯，滚动期间抑制掠过卡片/行触发多余悬停动画，并以 `RedrawWindow(RdwAllChildren | RdwUpdateNow)` 同步冲刷双缓冲与原生下拉句柄彻底消除滚轮撕裂残影。
  - **悬停卡片透传清白块、高对比度「连接」按钮与二级菜单对齐精修**：修复交互 `Card` 悬停时 `SelfDeviceTitle` / `IconTile` / `ActionButton` 底色未随动画同步导致 `#FFFFFF` 白底块，重构 `CodexInset` 下 `AccentSoft`「连接」按钮为白底深边框兼炭黑填充悬停态；`StyledChoiceBox` 自动测宽防高 DPI 截断兼 ClearType 实底渲染，`StreamControlCenterSession` 右侧停靠多级级联子菜单自动避让父级菜单不遮挡，`CleanMenuRenderer` 与设备 `(i)` 弹出菜单右对齐且清除边角残影。

- **桌面端双前端实时切换（`Codex 极简内嵌画布` ↔ `经典分组白卡`）、单层聚光灯流控面板与奶牛猫图标精修（`v7.6.14`）**：
  - **双前端视觉架构无缝热切**：默认启用 `#F5F5F3` 暖白灰壳层 + 四角 `10px` 独立圆角 `#FFFFFF` 内嵌画布 + `#181817` 炭黑主交互色（`CodexInset`），同时完整保留经典浅蓝分组白卡（`ClassicCard`）；顶栏快捷切换胶囊、右上 `≡` 菜单与「设置 → 常规设置 → 界面视觉风格」三处双向同步并持久化至本地配置，宽屏模式自适应展开右侧本机宿主遥测与四项被控/文件权限速控边栏（含 9 位设备码一键复制微闪回执）。
  - **单层无折叠聚光灯串流控制面板（`CodexStreamCommandForm`）**：串流小浮窗在极简画布模式下直出单层扁平控制面板，一屏集齐高清奶牛猫徽标、分辨率/实测 FPS/物理屏 Hz、`H.265/H.264` 切换、四档画质与 `1–200 Mbps` 无级码率滑块（支持滚轮 `±5M`）、`30–144 Hz` 刷新率、`100%–300%` Windows 系统 DPI 缩放、静音 + `0–100%` 音量及 `4×3` 十二宫格快捷动作（经典模式继续提供级联菜单）。
  - **高清防灰晕品牌图标、等宽数字字阶与历史标识清理**：`DrawBrandMark` 启用 `ImageAttributes(WrapMode.TileFlipXY)` 双三次插值彻底消除小尺寸缩放透明边缘灰晕，扩充至 `79` 枚自绘矢量图标；设备码、配对码与实时遥测数字统一采用 `Cascadia Mono` / `Consolas` 等宽字阶并强化导航/选项卡激活态 `Bold` 与常规态 `Regular` 层级对比；全面清理遗留竞品参考文档与旧类名前缀。
- **画质高刷实感调档、被控屏真实 DPI 缩放、首帧确认回滚与在途文件撤权闭环（`v7.6.13`）**：
  - **硬件编码流变保码率、DXGI 高刷 VBlank 节拍与 D3D11 `OutputView` 缓存**：修复 GPU 硬件 MFT 在 `HandleOutputStreamChange`（`MF_E_TRANSFORM_STREAM_CHANGE`）重协商输出类型时丢失 `MF_MT_AVG_BITRATE`/`MF_MT_FRAME_RATE` 与低延迟 `ICodecAPI` 属性导致的原画/超清码率塌缩，并拉开各档位质量/QP 阶梯；修复 DXGI `90/120/144 Hz` 采集超时跨 VBlank 睡眠导致的帧率锁死；D3D11 渲染路径按 Swapchain 缓存复用视频处理器输出视图（`ResizeSwapChain` 与重建前严格冲洗释放）并将高刷连续截图拷贝节流，自检渲染 `P95` 约 `5.5 ms`。
  - **被控屏真实 DPI 缩放（`100%–300%`）与 `BoBoHost_ReconfigureEx` 首帧确认原子回滚**：恢复控制中心「显示 → 缩放 `100%–200%` / 其他缩放 (`225%–300%`)」真实 Windows 系统 DPI 缩放切换（`SET_DISPLAY_SCALE` / `DISPLAY_SCALE_STATE`，断开或停服时 `BoBoHost_RestoreDisplayScale` 自动还原），帧率菜单实时标注「实测 XX fps」与「受被控端物理屏 XXHz 限制」；切屏与调档改以新配置吐出首个真实非预热编码帧为确认点，超时或失败自动回滚实际采集/编码/输入映射并作废迟到请求。
  - **在途文件权限即时阻断与大文件异步预检（`FILE_PULL_PREPARING`）**：文件接收端在 `FILE_DONE` 异步校验与 `File.Move` 落盘前全程保留 `activeWriteOpCts` 并复核接收权限；读取端按规范化真实路径追踪 `activeFileReadOps`，关闭整盘浏览或缩窄共享目录时即时取消越界在途发送，并在哈希、发包与收尾前逐段复核权限；大文件拉取准备阶段改为异步分块哈希（`ComputeFileSha256HexAsync`）+ `FILE_PULL_PREPARING` 心跳（独立于 `15s` 建连鉴权超时），并合并下载进度 UI 刷新以防高块频卡顿。
  - **主动结束抢断在途重连、健康流延后切中转、声卡播中秒切与回滚保护**：收到 `SESSION_ENDED` 时通过 `ShouldAbortReconnectOnDisconnect` 优先抢断正在进行或首帧等待中的重连循环；旧线路持续健康出画时延后软触发自动切中转，失败/回退与转重连状态诚实提示；WASAPI 注册 `DefaultRenderDeviceNotifyClient`（`IMMNotificationClient`）支持播放音频期间切换默认扬声器/耳机即时重绑；`RestoreRollbackBackup` 失败时保留 `.rollback-*` 备份，`--smoke-check` 同步核验 `BoBoCore.dll` 原生加载。
- **权限隔离与细粒度文件开关、主动断开禁自动重连、防窥诚实回执与高码率实效闭环（`v7.6.12`）**：
  - **递归读锁修复与无重影弹层 UI**：`BoBoClientNativeHandle` / `BoBoHostNativeHandle` 切换至 `LockRecursionPolicy.SupportsRecursion` 并加固视口缩放/聚焦防重入，彻底消除首次建连偶发「不允许以递归方式获取读取锁定」异常；重构 `CleanMenuRenderer.OnRenderItemText` 修复菜单双列重影叠字与图标碰撞，并清理点击即复制行多余复制图标及 `Mbps` 重复单位。
  - **71M+/高刷实效调档、3 缓冲撕裂呈现与编解码/音频热恢复**：按目标码率分层配置 MF `MinQP`/`MaxQP`/`QualityVsSpeed` 并保持用户 `TargetBitrateKbps`（放宽手工档位 6 次连续背压门槛兼 48 帧/260ms 队列），`BoBoHost_Reconfigure` 同步等待采编重配落盘并在同分辨率参数变更时重开硬件编码器，`RECONFIGURE` 带 `requestId` 顺序校验兼切屏期间暂停误触输入；D3D11 渲染升级 `BufferCount=3` + `ALLOW_TEARING` 及 `DXGI_ERROR_DEVICE_REMOVED` / 连续解码失败一键恢复并自动请求关键帧；WASAPI 改按 `IMMDevice::GetId()` 保存恢复静音并在默认播放设备切换时自动重绑。
  - **被控开关统一拦截、文件权限独立撤销与句柄级路径校验**：`AllowIncomingControl` 统管 `AUTH_PROOF`、会话指令与文件收发，`AllowRemoteFileRead` / `AllowRemoteFileWrite` / `AllowFullDriveBrowse` 可独立开关兼实时 Cancel 终止在途传输；默认仅允许浏览「桌面 / 下载 / 文档」及显式共享目录，打开文件后以 `GetFinalPathNameByHandleW` 二次校验最终真实路径。
  - **主动断开禁重连、防窥真实状态回执与可靠续传**：被控主动断开、禁用或撤销授权通过 `SESSION_ENDED`（`allowAutoReconnect: false`）阻断自动重连兼防双主控反复抢占；`STREAM_STARTED.privacyActive` 与断开后「保持防窥」按实际开启结果诚实汇报；长文件下载由 `ActiveClientConnection.OnFrameSent` 刷新空闲计时并保留 `100%` 已写满未收尾 `.part`，引入确定性 `TransferId`、`.meta` 跨重启续传与可见「继续传输」按钮；异步化初连 Tailscale 探测，中转按最近时间窗丢包增量评分且新路先验出画再切换（失败自动回退），轻量更新前备份 `.rollback-*` 兼 `--smoke-check` 启动检验。
- **设备身份全链路钉扎、真实出画重连、UAC 防误报锁屏与四端调档回滚一致（`v7.6.11`）**：
  - **设备身份全链路防窜台**：从点击设备卡片起锁定目标 `NodeId` 与证书指纹，并贯穿探活、配对、串流、断网重连及文件传输/会内文件拉取全流程；多地址轮询遇到身份冲突直接跳过该端点，不再被备用探测响应覆盖，也不会错连或错传同网段另一台已配对设备。
  - **真实桌面出画门禁、预热帧隔离与停滞/设备丢失恢复**：重连循环改为等到首帧真实桌面帧在 D3D11 Swapchain 上屏后才算完成（总恢复超时可控，单路超时顺延下一已核验端点），编码预热生成的空白帧（`warmupOnly`）仅留被控端内部不吐出；呈现调度引入最长 `33 ms` `skipPresent` 上限防连续跳帧，并补齐运行时 `VideoProcessor` 回退与 `DXGI_ERROR_DEVICE_REMOVED` 自动降档 WARP 恢复。
  - **UAC 弹窗防误报锁屏 & 升级状态诚实回报**：引入 `BoBoCore_QuerySessionLockState`（`WTSQuerySessionInformation` 会话锁定查询）核验真实锁定事件，避免 UAC 授权切至安全桌面时误判「已锁屏」并提早撤除防窥；安装器与更新器分别核对主程序与锁屏服务版本，取消 UAC 或服务升级失败通过 `--service-upgrade-incomplete` 诚实提示并保留一键修复入口。
  - **四端调档回滚一致 & 小浮窗高清/原画/120Hz/49M 真实生效**：`Windows` / `Android` / `macOS` / `iOS` 统一解析 `RECONFIGURED` 成功、`error`、`notice` 及 `5s` 超时（失败或超时保持原画面与原档位，Apple 端不再多刷关键帧致额外黑屏）；修复 49M 线速反推与编码器实际码率对齐、手工档位单次背压抗抖动、解锁广域网 `120/144 Hz`（联动被控端物理刷新率提示）、补充 `preserveNativeResolution` / `preferHevc` 与 `HUD` 拥塞受限标注，并去除浮窗未实际生效选项。
  - **会内双向/批量文件传输 & 自建中转 UDP 拥塞感知**：发送端支持 `FILE_ACCEPT` `resumeOffset` 断点续传与 20 分钟幂等去重；主界面与原生串流窗口控制中心支持**多选批量发送**、**拖拽文件至串流窗直接发送**，以及会内打开**远端文件浏览器**（`FILE_LIST_REQ` / `FILE_PULL_REQ`）安全浏览与断点拉取被控端文件至本机「下载\BoBoRemote」（严格禁止读取重解析点及密钥/授权配置目录）；`bobo-relay` `/bobo-relay/health` 新增 `activeUdpSessions`、`maxUdpSessions`、`udpBandwidthMbps` 与 `udpDroppedPackets` 供调度器感知媒体拥堵并迁移。
- **连接确定性、首帧出画门禁、断网保窗重连与断开策略核验闭环（`v7.6.10`）**：
  - **断开锁屏与声音策略双向闭环**：修正关闭流窗先取消令牌导致 `DISCONNECT` 漏发及异步取消竞态；新增 `SET_DISCONNECT_POLICY` / `DISCONNECT_POLICY_STATE` 实时回执与 WASAPI `SetRestoreAudioOnStop` 策略（初始静音即时生效、关闭「断开后恢复声音」不再被原生退出还原），被控端仅在 `SessionLock` 或桌面不可达复核后才确认「已自动锁定 Windows」。
  - **多端口直连透传与诚实设备状态**：连接/配对/文件传输共享含非默认端口（`49820..49829` 等）的目标解析与备用端点故障切换，分离宿主 UDP 监听口与 `BoBoTsNet` UDP `:49811` 转发口（支持 `--udp-forward-target` 与 `/forward-target` 独立更新）；授权存档与手动条目诚实显示 **`待验证`**，严格按 `NodeId` / 证书指纹 / 设备码合并（绝不误合同名双机）并保留多端点。
  - **真首帧出画、断网保窗重连、200M 真实码率与纯净截图**：收到 Swapchain 首个有效上屏帧才收起等待层（区分 `上屏 FPS` / `解码 FPS`，心跳在线但画面停滞 `6.5s/12.5s` 自动告警/重连），短时断网保留窗口/画质设置并锁定原 `NodeId`+证书指纹退避重连；移除 `2 MiB / 4 MiB` UDP 缓冲覆写，回读 OS 缓冲与 MFT 实际平均码率并显示 `设定 / 编码生效 / 实测`；本机截图直取 D3D11 已解码 BGRA 帧（零浮窗遮挡）并修净快速启停下的 `MFPlat` 并发崩溃。
- **主被控键盘全链路同步、滚轮流畅不抢焦与断连锁屏可靠闭环（`v7.6.9`）**：原生流窗关闭本地输入法劫持（`ImmAssociateContext`）兼恢复 `VK_PROCESSKEY`、统一左右 `L/R` 修饰键码并自动同步 `CapsLock`/`NumLock`/`ScrollLock`、`Win+L` 抬起彻底拦截、UDP 离散 6 槽冗余与关键键双发、全键松开防卡死及顶栏操作即时还焦；阻止后台主窗滚轮过滤器抢占远控滚轮，免除滚轮 `2 ms` 防窥突发与每包 `SyncInputDesktop` 阻塞并优化 `SlimScrollViewport` 局部重绘/高精度触控板直滚；支持断连默认归回桌面，开启自动锁屏后无论点控制中心断开、点关闭 `×` 或突发断线均可靠触发并带二次核验。
- **200M 自定义码率、连后秒出悬浮球、远控截图同步与 Win11 下拉/三态断开加固（`v7.6.8`）**：画质菜单新增无级 `1–200 Mbps` 自定义码率滑块（支持滚轮 `±5M` 与预设快捷档），打通 MF 硬件编码器/VBV `6 MiB`/Pacer `260M` 总预算/`12 MiB` RTX 缓存/`24 MiB` 解码队列；连后小浮窗前置即显并支持 `50 ms` 近边唤醒；默认开启系统与截图快捷键同步（`PrtScn`、`Win+Shift+S` 远端区域截图、`Win+L` 与 `Ctrl+Alt+End` → SAS）；被控断开后动作支持「回到桌面 / 自动锁屏 / 保持防窥锁屏」三态，并彻底隔离 Win10/Win11 下拉框滚轮穿透偏移。
- **极简分组白卡界面、物理弹簧滑块、78 枚精准图标与六级字体规范（`v7.6.7`）**：新增 `SpringSmooth` 阻尼弹簧曲线与无硬边柔灰开关拨片、`SlidingTabStrip` 共享滑轨选项卡、`SettingRow` 联动缩放与平滑滚轮；重构 ClearType 无彩边绿点 `在线` 微标签与设备状态点；确立 `9pt–16.25pt` 六级清晰字阶与 `78` 枚全界面匹配矢量图标；设备目录合并去重并支持手动增删改名，点击 `• • • •` 即可生成配对码，并将「防窥与显示」归并至设置页。
- **首次建连高可靠 & 端口自愈（`v7.6.6`）**：彻底隔离握手中途取消关闭 `TcpClient` 导致的 `.NET ObjectDisposedException`，冷启动等待内置 `tsnet` 就绪并后台预热 `BoBoCore.dll` 兼自动瞬态重试；全链路禁用子进程句柄继承，端口冲突时无缝切至 `49820..49829` 并在释放后 `TryPromoteToRequestedPort()` 自动升回 `49810`，支持 `POST /forward-target` 热更新零断线。
- **跨显卡互通与 `2.8K/4K @ 240 Hz`（最高 `200 Mbps` + `GPU CAS`）硬件管线（`v7.6.4` – `v7.6.25`）**：**DXGI**（自动 GDI 回退）→ GPU D3D11 NV12（关驱动电影降噪 + `OPTIMAL_QUALITY`）→ **Media Foundation 硬件 `H.265` / `H.264`（`CABAC` + 严格低延迟 CBR + 静止精修）**（兼容 NVIDIA NVENC / AMD AMF / Intel QSV 及 Optimus 跨卡 LUID 上传环、动态 `15–240 Hz` 与最高 `200 Mbps` 联动画质、浅 VBV、`16×8` 裁切对齐与 `32 帧 / 24 MiB` 防重置解码队列 + **客户端分档自适应 `GPU CAS` 锐化**）+ **WASAPI 48 kHz 立体声 / `AAC-LC 96 kbps`**。
- **弱网传输引擎、内置免装 Tailscale 与多路径 NAT 穿透**：统一 [**BoBo6.2**](protocol/BOBO6-SPEC.md) + **`AES-128-GCM` 加密 UDP** + **`1 ms` Wire-Budget-First Pacer** + **GCC 延迟梯度 ABR** + **动态 Tight-FEC (`G=2/3/5/8`) / 发送后 NACK**；内置纯 Go `BoBoTsNet`（`:49813` + `/udp-bridge`）、公网 IPv6、`NAT-PMP + UPnP IGD`、`BOP7` 无状态对称打洞与自建 VPS 双栈 [`bobo-relay`](tools/bobo-relay/README.md)。
- **锁屏穿透、物理防窥守护与四端一致体验**：受保护 `Program Files\BoBoRemote\Service` **`SYSTEM`** 服务（16 实例零空窗双向管道 + 进程镜像鉴权）支持登录后 `Win+L` / UAC / `Ctrl+Alt+Del` 无感续连；STA `2 ms` 突发防窥幕布（`WDA_EXCLUDEFROMCAPTURE` + 物理键鼠锁）；最大 **2 GiB** SHA-256 加密传文件；Android 持久化 `v2+v3` 签名与加密备份迁移、macOS 原生 `ScreenCaptureKit` 及 iOS `ReplayKit`。

> 完整历史版本演进明细见底部 [**演进路线图**](#演进路线图)。

<p align="center">
  <a href="#对比传统商业方案与同类开源">方案对比</a> ·
  <a href="#六大核心技术特性">六大特性</a> ·
  <a href="#四端矩阵与发行产物">四端矩阵</a> ·
  <a href="#系统架构与协议管线">系统架构</a> ·
  <a href="#界面预览">界面预览</a> ·
  <a href="#快速上手与快捷键">快速上手</a> ·
  <a href="#源码构建与全链路自检">构建自检</a> ·
  <a href="#演进路线图">路线图</a>
</p>

<p align="center">
  <img src="assets/screenshot-devices.png" alt="BoBo Remote v7.6.25 Codex 极简内嵌画布设备管理主界面" width="900" />
</p>

---

## 对比传统商业方案与同类开源

| 对比维度 | 商业闭源远控 | 开源套壳 / 单协议串流 | BoBo Remote (`v9.0.7`) |
| --- | --- | --- | --- |
| **账号体系与控制权** | 强制注册厂商云账号，设备列表与路由受第三方控制 | 仅专注本地游戏串流或依赖第三方完整 Daemon | **零 BoBo 官方账号、零遥测**：配置与密钥全存本机；内置免安装用户态 `tsnet` + **IPv6/STUN 打洞** + **自建 VPS TCP+UDP 盲中转（含时间窗丢包监测）** |
| **功能限制与授权** | 高刷、2K/4K、防窥屏、移动端、高速传文件常设会员付费墙 | 缺少防窥、双向文件浏览器或跨端移动宿主 | **MIT 100% 开源全解锁**：**硬件 H.265 / H.264**、**2.8K/4K @ 240 Hz（最高 200 Mbps + GPU CAS 锐化）**、**登录后锁屏/UAC 穿透**、超级屏、物理键鼠锁防窥、**会内双向文件浏览/多选拖拽/跨重启断点续传 (2 GiB)** 全部开放 |
| **安装模式与锁屏能力** | 默认常驻特权服务，含闭源驱动与商业推广 | 不处理 `Winlogon` / UAC 导致 `Win+L` 断控 | **绿跑/受保护服务双模**：绿色免装即开即用；管理员安装或手动提权将 **`BoBoRemoteService` (`SYSTEM`)** 部署至受保护 `Program Files\BoBoRemote\Service`，支持**登录后** `Win+L` 解锁、UAC 与 `Ctrl+Alt+Del` |
| **弱网传输与音视频引擎** | 黑盒协议与中继限速 | 仅单一 TCP 或缺动态 FEC/NACK | **硬件 `H.265` + `AES-128-GCM` UDP + 无状态 `BOP7`/IPv6/UPnP 打洞 + `1 ms` 线速总预算 Pacer + 分层 QP & 3 缓冲直出 + Tight-FEC/`NACK` + `AAC-LC 96k`** |
| **物理防窥与交互体验** | 假黑屏易被输入法弹窗、任务栏点击穿透；广告多 | 无物理隐私幕布或仅简单列表切换 | **`WDA_EXCLUDEFROMCAPTURE` + 2ms 突发防窥 + 实效确认回执 + 共享目录/句柄路径隔离 + 主动断开禁重连 + `WTS` UAC 防误报锁屏 & `--smoke-check` 更新回滚** |

---

## 六大核心技术特性

### 1. 自主 `BoBo6.2` 跨端协议与黄金向量一致性
- [`protocol/BOBO6-SPEC.md`](protocol/BOBO6-SPEC.md) 定义统一 **9 字节小端定长帧头**，覆盖 8 类核心帧：`ControlJson (0x01)`、`VideoH264 (0x02)`、`AudioAdpcm (0x03)`、`InputEvent (0x04)`、`FileChunk (0x05)`、`CursorShape (0x06)`、`AudioAac (0x07)` 与 `VideoHevc (0x08)`，打通桌面键鼠、多指触控（`kind=7`）及 Android 系统导航动作（`kind=8`：返回 / 主页 / 多任务 / 通知 / 锁屏 / 音量 / 电源）。
- 四端全部采用 **零外置重量依赖** 的原生加密与组帧实现，严格对齐 [`protocol/golden-vectors.json`](protocol/golden-vectors.json) 字节级黄金向量（含 `v7.3` 新增的 `udpAesGcm` AEAD 向量）。

### 2. 标准 AEAD `AES-128-GCM` 审计加固与全四端 `UDP+FEC/NACK`
- **P1-A 密码学审计加固**：[`BoBoUdpCrypto`](src/Backend/BoBoUdpTransport.cs) 默认协商标准 **`AES-128-GCM`**（128-bit 认证标签，Windows 直调 `bcrypt.dll` CNG、Android 调用 `javax.crypto` `AES/GCM/NoPadding`、Apple 调用 `CryptoKit.AES.GCM`），同时保留 `aes-128-ctr-hmac` 向后兼容。强约束包括：
  - 方向隔离派生密钥：`HMAC-SHA256(masterKey32, "BoBo7.3-UDP-GCM-H2C" | "BoBo7.3-UDP-GCM-C2H" || LE32(sessionId))[0..15]`，彻底免疫反射攻击；
  - **先验签、后更新防重放窗口**：密文或标签被篡改时绝不污染 512 包滑动窗口；
  - **Nonce 耗尽 Fail-Closed 上限**：发送序号达 `0xFFFFFF00` 自动阻断继续封包，杜绝 32-bit Nonce 回绕复用；
  - **严格密钥擦除**：`Dispose()` 销毁 CNG 句柄并原地清零收发密钥与临时缓冲区。
- **P1-B GCC 延迟梯度拥塞控制 & 动态 FEC**：
  - 主控端将接收抖动压缩为 `jitterX10` 随 `Feedback` 包（`[4..5]` 字节）实时回传，被控端 [`BoBoAdaptiveBitrateController`](src/Backend/BoBoUdpTransport.cs) 计算平滑 RTT 延迟梯度与噪声自适应阈值，识别 `Normal / Hold / Overuse` 并免疫单包 Wi-Fi 毛刺；
  - [`HostUdpSession`](src/Backend/BoBoHostServer.cs) 依据拥塞状态动态调整发包步调冗余（`1.35x / 1.22x / 1.12x`），[`BoBoUdpFec.SelectFecParams`](src/Backend/BoBoUdpTransport.cs) 结合 RTT、抖动、丢包与突发连丢实时切换 FEC 分组大小（`2 / 3 / 5 / 8`）。
- **P1-C Android / macOS / iOS 全平台推通**：[`BoBoUdpTransport.kt`](android/app/src/main/java/com/bobo/remote/network/BoBoUdpTransport.kt) 与 [`BoBoUdpTransport.swift`](apple/BoBoAppleCore/Sources/BoBoAppleCore/BoBoUdpTransport.swift) 完整实现加密 UDP 通道、交错 XOR FEC 重组、选择性 NACK 与 3.5s 静默平滑切换 TCP+TLS。

### 3. 免安装内置 Tailscale + IPv6 / STUN 打洞 + TCP/UDP 双栈 VPS 中转
- **零驱动用户态 Tailscale（[`BoBoTsNet`](native/bobo-tsnet/main.go)）**：纯 Go 编译压缩进主程序，安装双端后点击「一键登录账号」即可浏览器授权自有 Tailscale；同步开放宿主机 `:49811` UDP 监听、`/udp-bridge` 本地转发（`1060 B` MTU 防分片）与 `/forward-target` 零断线热切，支持 `:49810` 冲突时 `49820..49829` 备用口并自动 `TryPromoteToRequestedPort()` 升回。
- **公网 IPv6 直连竞速 + 国内 STUN / ICE-Lite 双向打洞（[`BoBoNatTraversal`](src/Backend/BoBoNatTraversal.cs)）**：双端建连后通过认证 TLS 通道交换公网 IPv6 与并行 RFC 5389 STUN（优先自建 STUN 及 `stun.miwifi.com` / `stun.chat.bilibili.com` / `stun.qq.com`）映射端口，使用无状态 HMAC 鉴权 **`"BOP7"`** 路径探测包并发打洞（不污染重放序号与直连 RTT），并结合 `NAT-PMP + UPnP IGD` 与对称端口预测切换至最优路径。
- **自建 VPS TCP+UDP 盲中转与智能调度（[`BoBoRelayScheduler`](src/Backend/BoBoRelayScheduler.cs) · [`tools/bobo-relay`](tools/bobo-relay/README.md)）**：`bobo-relay` 原生内置 `-udp-listen :49811` 媒体盲转发与 `-stun-listen :49812` RFC 5389 STUN 服务，并在 `/bobo-relay/health` 上报 `udpPort` / `stunPort`、CPU 与负载，支持最多 12 个自建节点的并发优选、熔断与过载无感热迁移。

### 4. 单文件原生媒体内核与 `2.8K/4K @ 240 Hz` 跨显卡硬件管线
- **Windows (`BoBoCore.dll`)**：**DXGI Desktop Duplication**（自动 GDI 回退）→ GPU D3D11 NV12（关驱动电影降噪）→ **Media Foundation 硬件 `H.265 (HEVC)` / `H.264`（`CABAC` + 静止精修）编码**（全面打通 NVIDIA NVENC / AMD AMF / Intel QSV 及 Optimus 跨卡 LUID 上传环、`16×8` 裁切对齐与 `VPS/SPS/PPS` 强关键帧补全）→ **有界解码队列（`32 帧 / 24 MiB / 250 ms` + `MF_MT_MINIMUM_DISPLAY_APERTURE` 宏块裁切）+ D3D11 Flip-Model `GPU CAS` 锐化渲染** → **WASAPI 48 kHz 立体声采集 + MF `AAC-LC 96 kbps` / IMA-ADPCM 编码**；支持 `15–240 Hz` 与 **`1–200 Mbps`** 自定义高码率联调。
- **Android / macOS / iOS**：Android 主控 `MediaCodec` 零拷贝硬解 + 被控无 Root `MediaProjection` + `AccessibilityService` 触控注入；macOS 原生 `ScreenCaptureKit` 音视频 + `VideoToolbox` + `CGEventTap` + `⌘→Ctrl` 智能映射；iOS 支持前台低延迟主控与 `ReplayKit Broadcast Extension` 共享观屏。

### 5. `v7.6.25` 重复尖峰中值免疫、系统 Tailscale UDP 修复、160 帧缓存与代理分流（兼编码前弱网护栏与 `240 Hz`）
- **双前端实时热切、物理弹簧微交互与精准设计体系（[`UiTransition.cs`](src/UiTransition.cs) · [`RemoteTheme.cs`](src/RemoteTheme.cs) · [`MainForm.Pages.cs`](src/MainForm.Pages.cs)）**：支持 **`CodexInset`（暖白灰壳层 + `10px` 独立内嵌白画布 + 宽屏右侧宿主遥测/4 权限速控面板）** 与 **`ClassicCard`（浅蓝分组白卡）** 三入口一键热切兼偏好持久化；`TileFlipXY` 抗锯齿奶牛猫徽标、按需 `120 Hz` `SpringSmooth` 阻尼弹簧（`Theme.Switch`、`SlidingTabStrip`、`SettingRow` + `IconTile`、`SlimScrollViewport` 与水波纹）；ClearType 消除彩边的 `5px` 翠绿呼吸微标签 `● 在线`；`9pt–16.25pt` 六级排版 + `Cascadia Mono` 等宽数字字阶 + `79` 枚全界面矢量图标；整合 `全部设备` 增删去重、点击直出配对码与设置内「防窥与显示」分页。
- **超级屏 v2、双模控制中心（`CodexStreamCommandForm` 单层面板 + 真实 DPI 缩放）与会内双向文件传输**：极简画布模式提供单层无级联 `CodexStreamCommandForm` 聚光灯串流控制面板（`1–200 Mbps` 无级码率、`30–240 Hz` 自适应物理高刷、`100%–300%` 系统 DPI 缩放、静音与音量滑块、`4×3` 十二宫格快捷动作，经典模式保留级联菜单）；四端统一处理 `RECONFIGURED` 成功/拒改/5s 超时及 `BoBoHost_ReconfigureEx` 首帧确认回滚与物理刷新率/实测帧率标注；支持控制中心「文件传输」（多选批量发送、浏览被控端常用目录与磁盘并断点拉取）兼拖拽发送、四边贴边悬浮球与 **三行全链路管线 HUD**。

### 6. 零信任双向认证与物理级防窥守护
- **RSA-2048 TOFU + 防爆破 4 位配对码**：首连强制验证一次性 `HMAC-SHA256` 4 位临时配对码（120s 过期，连错 5 次锁定销毁），TLS 1.2 握手直接钉选宿主 `NodeId` 与叶子证书 SHA-256 指纹；内置加密通道支持最大 **2 GiB** 双向文件传输、20 分钟断点续传与幂等去重，传输前后强制校验 SHA-256，并隔离密钥及受保护目录。
- **独立 STA 防窥线程（`v7.3.1` 2 ms Z 序防穿）+ ScreenCaptureKit 排除**：Windows 使用 `WDA_EXCLUDEFROMCAPTURE` + `SetWinEventHook` + 底边栏/输入法突发 `2 ms` 高频 Z 序守卫及 `WM_WINDOWPOSCHANGING` 反降层，彻底阻断激活态任务栏悬停或复用 HWND 输入法闪烁穿透；默认启用物理键鼠锁（只放行远控指令与紧急退出组合键 `Ctrl+Alt+Shift+P` / `⌘+⌥+⇧+P`），并支持仅限非 HDR 屏幕 `VCP 0x10` 的安全 DDC/CI 背光降亮选项。

---

## 四端矩阵与发行产物

| 平台 | 系统要求 | `v9.0.7` 发行产物 | 作为主控端 (接收方) | 作为被控端 (推流方) | 核心特性 |
| --- | --- | --- | --- | --- | --- |
| **Windows** | Windows 10 / 11 x64 | `BoBoRemote-Setup-x64.exe` (~9.5 MB)<br>`BoBoRemote-Portable-x64.zip` (~9.2 MB)<br>`BoBoRemote-Update-x64.zip` (~9.2 MB) | ✅ **完整功能 · 支持加密 UDP 接收与 TLS 回退**<br>含 Android 导航、iOS 观看与双向文件浏览器 | ✅ **完整功能 · 支持加密 UDP+FEC/NACK 推流与 TLS 回退**<br>DXGI/GDI + MF HEVC/H.264/AAC + WASAPI + **`Program Files` 受保护 `SYSTEM` 服务** | 内嵌 `BoBoCore.dll`（240 Hz / 200M + `GPU CAS` + `CABAC`/静止精修 + 原子防抖双击 + `Per-Monitor v2`）+ 无状态 `BOP7`/IPv6/UPnP/`PortDelta` 打洞 + 会内双向/批量断点续传 + `:49813` `BoBoTsNet` + 2ms 防窥 |
| **Android** | Android 8.0+ (API 26+) | `BoBoRemote-Android.apk` (~1.1 MB) | ✅ **完整功能 · 支持加密 UDP 接收与 TLS 回退**<br>`MediaCodec` 硬解 + 48kHz 立体声 | ✅ **免 Root 完整宿主 · 当前走 TLS 推流**<br>`MediaProjection` + 无障碍触控 | 持久化 `v2+v3` 发布签名、**加密身份/配对备份导出导入**、统一 `RECONFIGURED` 回滚、触控板/直触、悬浮球、PC 快捷键栏与蓝牙键映射 |
| **macOS** | macOS 13.0+ (Ventura+) | `BoBoRemote-macOS.dmg` (~2.6 MB)<br>Universal 2（Apple Silicon & Intel） | ✅ **完整功能 · 支持加密 UDP 接收与 TLS 回退**<br>`AVSampleBufferDisplayLayer` | ✅ **完整功能 · 当前走 TLS 推流**<br>`ScreenCaptureKit` 音视频 + VideoToolbox | CryptoKit + VideoToolbox + 统一 `RECONFIGURED` 无黑屏回滚、超级屏、`⌘→Ctrl`、防截屏遮罩 + `CGEventTap` 物理锁键鼠 |
| **iOS / iPadOS** | iOS / iPadOS 16.0+ | `BoBoRemote-iOS-Unsigned.ipa` (~850 KB) | ✅ **前台完整主控 · 支持加密 UDP 接收与 TLS 回退**<br>VideoToolbox 硬解 + 触控板 | 👁️ **ReplayKit 仅观看 · 当前走 TLS 推流** | 内嵌 ReplayKit 录屏扩展与本地回环桥接、统一调档失败回滚；支持 Sideloadly / AltStore / SideStore / Xcode 自签 |

> 四端权限开启步骤与跨网联调细节请见：[**四端安装、权限配置与联调指南 (`docs/CROSS-PLATFORM-GUIDE.md`)**](docs/CROSS-PLATFORM-GUIDE.md)。

---

## 系统架构与协议管线

### 当前已落地架构（`BoBo6.2` · `v9.0.7`）

```mermaid
flowchart LR
  subgraph WINHOST["Windows 宿主端双层桌面采编架构 (v9.0.7)"]
    direction TB
    SVC["BoBoRemoteService (Program Files 受保护目录 SYSTEM)"]
    HLP["--desktop-helper (Session Console SYSTEM · 重启自愈)"]
    DESK["WinSta0 Default <-> 登录后 Winlogon 锁屏 <-> UAC (SendSAS)"]
    PIPE["ACL 安全命名管道 (无锁媒体/RPC 解耦 · BoBoRemote.DesktopHelper.<sid>)"]
    SVC -->|CreateProcessAsUserW| HLP
    HLP <-->|热切换采编 / 无HWND输入| DESK
    PIPE <--> HLP
  end

  subgraph PROTO["BoBo6.2 协议与跨网分路隔离实时引擎"]
    direction TB
    DISC["UDP 49812 / NAT-PMP+UPnP (独立超时续租清理) + STUN"]
    TLS["TCP 49810 / tsnet (:49813+addrs) / 自建中转 · TLS 1.2+ TOFU + 独立 TLS RTT"]
    AUTH["RSA 挑战签名 + 4 位配对码 + 真实状态回执"]
    UDP["UDP 49811 · AES-128-GCM · BOP7 无状态打洞 + 线速总预算 Pacer + Tight-FEC + NACK"]
    DISC --> TLS --> AUTH --> UDP
  end

  NET["局域网 > 公网 IPv6 / NAT-PMP+UPnP / BOP7 对称打洞 > VPS UDP 中转 > tsnet (/udp-bridge)"]

  WINHOST <--> PROTO
  PROTO <--> NET
```

---

## 界面预览

<p align="center">
  <img src="assets/screenshot-privacy-display.png" alt="BoBo Remote v7.6.25 设置页防窥与显示配置" width="450" />
  <img src="assets/screenshot-onboarding.png" alt="BoBo Remote v7.6.25 6 步双层 ClearType 新手引导" width="450" />
</p>

<details>
<summary>点击展开被控端物理全屏防窥壁纸实拍效果</summary>
<p align="center">
  <img src="assets/screenshot-privacy-wallpaper.png" alt="Host fullscreen privacy wallpaper rendering" width="760" />
</p>
</details>

---

## 快速上手与快捷键

前往 [**GitHub Releases (latest)**](https://github.com/Gluxggg/BoBo-Remote/releases/latest) 下载对应平台产物，并结合同页面 `SHA256SUMS.txt` 校验完整性：

- **Windows 10 / 11 x64**：运行 **`BoBoRemote-Setup-x64.exe`**（主界面与绿色版默认位于 `%LOCALAPPDATA%\BoBoRemote`，管理员安装或设置页启用服务时会自动把 `BoBoRemoteService` 与核验后的 `BoBoCore.dll` 独立部署到仅管理员/SYSTEM 可写的 `%ProgramFiles%\BoBoRemote\Service\`；支持事务化升级与失败自动回滚，并在「设置 → 网络与服务」真实反馈服务安装与版本状态）。
- **Android 8.0+**：安装 **`BoBoRemote-Android.apk`**（自 `v7.6.1` 起使用持久化 `v2+v3` 发布签名支持覆盖升级；若已装 `v7.5.0`/`v7.6.0`，先在旧版「设置 → 身份与配对加密备份迁移」导出，卸旧重装后一键导入即可保留 9 位设备码与全部已授权设备）。作为主控端零敏感权限即可连控 Windows/macOS；若需被控，开启系统投屏与无障碍触控服务即可免 Root 操控。
- **macOS 13.0+**：打开 **`BoBoRemote-macOS.dmg`** 将 `BoBoRemote.app` 拖入「应用程序」，被控端按提示授予「屏幕与系统音频录制」和「辅助功能」权限。
- **iOS / iPadOS 16.0+**：通过 [Sideloadly](https://sideloadly.io/)、[AltStore](https://altstore.io/)、[SideStore](https://sidestore.io/) 或 Xcode 签装 **`BoBoRemote-iOS-Unsigned.ipa`** 并允许「本地网络」权限。

### 四步建立首次全功能安全连接（含登录后锁屏控制与跨网直连）
1. **启用受保护锁屏穿透服务（Windows 被控端推荐）**：通过安装向导 UAC 授权或在「设置 → 网络与服务 → 锁屏远控与穿透服务」点击 **安装/修复**；部署完成后，用户会话运行期间即使主机按 `Win+L` 锁屏或触发 UAC / `Ctrl+Alt+Del` 均不断流且可直接解锁（开机尚未登录桌面时服务不会提前暴露 `:49810` 网络监听）。
2. **打通网络可达性**：局域网可自动发现；跨网可在侧边栏/设备页 **一键登录 Tailscale**（`BoBoTsNet` 固定 `:49813` 并优先探测对端真实公网 IPv6/IPv4 直连，尽量绕开 DERP），或直连公网 IPv6，或在连接线路选择 **直连优先 + 自建中转兜底** 配置 [`bobo-relay`](tools/bobo-relay/README.md)。
3. **生成 4 位临时配对码**：在被控端开启「允许被控」并点击 `• • • •` 配对码区域直接生成（120 秒内单次有效）。
4. **完成 TOFU 配对并串流**：主控端点击设备或输入 IP / 9 位设备码完成一次性双向 RSA 验证，后续重连自动钉选证书零弹窗直连。

### 常用快捷键

| 快捷键 | 平台 | 功能说明 |
| --- | --- | --- |
| `Ctrl + Alt`（轻敲） | Windows | 锁定鼠标模式下瞬间释鼠并呼出控制栏 |
| `Ctrl + Alt + F` | Windows | 切换全屏 / 窗口模式 |
| `Ctrl + Alt + U` | Windows | 切换置顶透明迷你小窗 |
| `Ctrl + Alt + G` | Windows | 隐藏 / 显示全屏四边贴边悬浮球 |
| `Ctrl + Alt + M` | Windows | 切换自由出框 / 锁鼠视角模式 |
| `Ctrl + Alt + →` | Windows | 轮切远端多显示器 |
| `Ctrl + Alt + Shift + B` | Windows | 打开 / 开关控制中心 |
| `Ctrl + Alt + Shift + S` | Windows | 开关三行全链路帧管线性能浮层 (OSD) |
| `Ctrl + Alt + Shift + Q` | Windows | 立即断开当前远控会话 |
| `Ctrl + Alt + Shift + P` | Windows | 紧急退出被控端物理防窥壁纸（防窥期间唯一本地放行快捷键） |
| `⌘ + ⌥ + ⇧ + P` | macOS | 紧急退出 macOS 物理防窥遮罩 |

---

## 源码构建与全链路自检

在仓库根目录执行对应平台构建命令（流水线详见 [`.github/workflows/ci.yml`](.github/workflows/ci.yml) 与 [`.github/workflows/release.yml`](.github/workflows/release.yml)）：

```powershell
# Windows x64（依赖 MSVC Build Tools、Windows SDK 10.0.19041、Go 1.27.4+ / GOTOOLCHAIN=auto 与 .NET Framework 4.8 csc.exe）
.\ci\build.ps1        # 编译 BoBoCore.dll.gz + BoBoTsNet.exe.gz + BoBoRemote.exe + Setup 并自动执行 --self-test
.\build.ps1           # 组装便携版 ZIP、轻量更新 ZIP 与图形安装器 BoBoRemote-Setup-x64.exe
```

```bash
# Android APK（JDK 17、Android SDK 34、Gradle 8.7）
(cd android && gradle :app:testDebugUnitTest :app:assembleRelease --stacktrace)

# Apple 共享核心包单测 & macOS Universal 2 DMG（macOS + Xcode）
(cd apple/BoBoAppleCore && swift test -v)
bash apple/scripts/package-macos-dmg.sh

# iOS / iPadOS 未签名 IPA（macOS + Xcode + XcodeGen）
if ! command -v xcodegen >/dev/null 2>&1; then brew install xcodegen; fi
bash apple/scripts/package-ios-ipa.sh
```

**`v8.6.0` 已验证测试矩阵**（清晰区分「确定性仿真」与「真实 OS 套接字 `Host → bobo-netem / bobo-relay → Client` 10 场景实测」，完整实测表见 [REAL-NETEM-VERIFICATION.md](docs/REAL-NETEM-VERIFICATION.md)）：
- **本地 Windows 与纯 Go 全量回归**：
  - 原生 `BoBoCore.dll` 自检 **`33/33`**（解锁桌面 CI 全通过；涵盖 **`v8.0.0`** 真 RGB 4:4:4 脏块无损编解码/畸形包防崩/HLSL BGRA 4:4:4 渲染/Waitable SwapChain `MaxLatency=1` 与 P50–Max 统计、**`v7.8.2`** DXGI 56B 出画与 P99 归因、`v7.7.9` WASAPI 无爆音微淡入与 8000Hz 原生合并，MSVC `/W4 /WX` 零警告）
  - 纯 Go `native/bobo-tsnet` **`12/12`** 单测 + `--self-test` 通过；纯 Go `tools/bobo-relay` **`8/8`** 单测通过（新增 V8 多租户 9 位码注册/防劫持 `409`/解析/配对/鉴权轮询 `403` + `BOBOR8` TCP 拼房 + `BOP8` UDP 房间端到端自检）
  - 托管核心 `BoBo远程.exe --self-test` & `--smoke-check` 全量通过（新增 **`v7.6.25`** 54 秒周期 `480 ms` 尖峰回放抗降档、系统 Tailscale `KindTailscale` UDP 收包过滤、`160 帧 / 24 MiB` 重传缓存高刷留存与静态桌面高 RTT 防 2M 误判自检，叠加 `v7.6.24`–`BoBo6.2` 全回归，零 `/warn:4` 警告）
  - 安装器 `BoBoRemote-Setup-x64.exe --self-test` 与仓内全部 PowerShell 脚本 AST 校验全数通过
- **GitHub Actions 四端 CI / Release 流水线**：自动跑通 Windows x64（含 CI `--self-test` 失败日志直出）、Android（`testDebugUnitTest` + 固定密钥 `v2+v3` 签名校验 `assembleRelease`）、Apple `BoBoAppleCore` Swift XCTest 与 macOS DMG / iOS IPA 构建并发布 `SHA256SUMS.txt`。（注：上述为本地 AMD/软件模拟与 CI 自动化自检；同条件双 Windows 真机与移动双端在局域网/手机热点/中转下的 P95 延迟、调档实观与锁屏/声音实测对比仍待多机物理环境验证。）

---

## 仓库目录结构

<details>
<summary>点击展开完整仓库结构树</summary>

```text
BoBo-Remote/
├── protocol/
│   ├── BOBO6-SPEC.md                        # BoBo6.2 权威二进制协议、AES-128-GCM 与信令规范
│   └── golden-vectors.json                  # C# / Kotlin / Swift 三端字节级一致性测试向量（含 udpAesGcm）
├── native/
│   ├── bobo-core/                           # Windows C++17 内嵌原生媒体与输入内核 (BoBoCore.dll)
│   │   ├── build-core.ps1
│   │   └── src/                             # bobo_core / screen_capture / mf_encoder / mf_audio_aac / wasapi_loopback / ima_adpcm
│   └── bobo-tsnet/                          # Windows 纯 Go 免安装 Tailscale 用户态引擎 (BoBoTsNet.exe.gz)
│       ├── build-tsnet.ps1
│       └── main.go / parent_windows.go / main_test.go
├── src/
│   ├── MainForm*.cs                         # 双前端热切主界面（Codex 极简内嵌画布 / 经典分组白卡）、宿主遥测边栏与设置页
│   ├── NativeStreamForm.cs                  # 原生内嵌串流窗口、超级屏、光标、3 行 HUD 与移动导航条
│   ├── StreamControlCenter.cs & StreamToolbarOverlay.cs
│   ├── PrivacyCurtainForm.cs                # 独立 STA 线程物理屏防窥幕布与 WinEvent 防闪弹压制
│   ├── OnboardingTour.cs                    # 6 步双层 ClearType 聚光灯新手引导
│   ├── RemoteTheme.cs & UiTransition.cs     # 自定义控件（含 WM_PRINTCLIENT 兼容 StyledChoiceBox）与动效
│   └── Backend/                             # BoBoProtocol / BoBoIdentity / BoBoHostServer / BoBoStreamClient /
│                                            # BoBoEmbeddedTailnet / BoBoUdpTransport (AEAD+GCC+FEC) / BoBoRelayStore /
│                                            # BoBoRelayScheduler / BoBoCoreInterop / AppUpdater / SelfTest
├── tools/
│   └── bobo-relay/                          # 开源纯 Go BYO-VPS 盲中转与 /bobo-relay/health 负载上报服务端
├── installer/
│   └── BoBoSetup.cs                         # Windows 图形化安装 / 静默升级 / 安全卸载向导
├── android/
│   └── app/src/main/java/com/bobo/remote/   # protocol / network (BoBoUdpTransport.kt) / media / input / ui
├── apple/
│   ├── BoBoAppleCore/                       # 共享纯 Swift 核心包 (含 CryptoKit AES-128-GCM UDP) 与 XCTest
│   ├── BoBoRemoteMac/                       # macOS SwiftUI 应用（ScreenCaptureKit + CGEventTap + 防窥）
│   ├── BoBoRemoteiOS/                       # iOS / iPadOS 主 App + ReplayKit Broadcast Extension
│   └── scripts/                             # package-macos-dmg.sh / package-ios-ipa.sh
├── docs/
│   ├── CROSS-PLATFORM-GUIDE.md              # 四端安装、权限配置与跨网联调指南
│   └── STREAMING-QOS-AND-CLARITY-ARCHITECTURE.md # 串流防缓冲膨胀流控与清晰度阶梯架构调研记录
├── ci/
│   ├── build.ps1 & release-package.ps1      # Windows CI 编译与发布组装脚本
├── build.ps1                                # Windows 单文件全内置一键打包脚本
└── .github/workflows/                       # ci.yml & release.yml
```

</details>

---

## 隐私安全与已知边界

- **本地最小化存储 & 中继零解密**：无 BoBo 官方云端设备目录；若启用内置免安装 Tailscale，节点凭据仅存本机 `%LOCALAPPDATA%\双端远程\tsnet\`（点击「退出账号」即刻抹除）；经 Tailscale 或自建 VPS 兜底中转时，TLS 1.2 与 `AES-128-GCM` 密钥均仅在主被控双端协商持有，中转服务器全程盲转零解密。
- **绿跑与可选 `SYSTEM` 服务透明边界**：默认支持免装绿跑（退出即终止子进程、释放 `49810` 端口及输入钩子）；仅当用户在安装向导授权 UAC 或手动在「设置 → 网络与服务」点击「安装/修复」（也可 CLI 运行 `--install-service`）时才注册开源可审计的 **`BoBoRemoteService`** (`NT AUTHORITY\SYSTEM`)，用于穿透 Windows 锁屏 (`Winlogon`) 与 UAC 桌面；通过控制面板卸载或运行 `--uninstall-service` 可瞬间停止并彻底清除服务与防火墙规则。若未启用服务而宿主进入 `Winlogon`/UAC，主机将节流向控制端发送 `HOST_NOTICE` 指引启用。
- **DDC/CI 显示器安全边界**：硬件调暗默认关闭，启用后仅读写非 HDR 显示器背光亮度（`VCP 0x10`），严禁修改对比度或 RGB 增益。
- **平台机制与签名说明**：
  - **iOS / iPadOS**：主控操作需 App 保持前台活跃；ReplayKit 屏幕共享为 `view_only`，主 App 退入后台即暂停发送帧。
  - **未购买商业代码签名**：个人开源发行产物在 Windows SmartScreen、macOS Gatekeeper 与 iOS 侧载安装时需按系统安全提示手动放行或自签。

---

## 演进路线图

| 阶段 | 里程碑内容 | 状态 |
| --- | --- | --- |
| **V1 – V5** | WinForms 自绘主题与 6 步新手引导、独立防窥守护与安装/更新器、原生内嵌串流窗、控制中心与贴边悬浮球 | ✅ 已完成 |
| **V6.0 – V6.2** | 内嵌 C++17 `BoBoCore.dll`（零外置引擎）、`BoBo6.2` 统一跨端协议、物理级键鼠锁防窥、**Windows / Android / macOS / iOS 四端发布** | ✅ 已完成 |
| **V7.0 – V7.2 (`v7.2.1`)** | 超级屏 v2、主机尺寸光标、纯 Go 内嵌免安装 `tsnet` Tailscale、多自建 VPS 并发测速与负载调度（[`tools/bobo-relay`](tools/bobo-relay/README.md)）、**P0 有界 `12f/4MiB/250ms` 视频解码队列 + 3 行帧管线 HUD** | ✅ 已完成 |
| **V7.3 (`v7.3.0` – `v7.3.2`)** | **全量 P1 + 商务简约重构、防窥 2ms Z序加固与 120 Hz 微交互动画**：① 标准 AEAD **`AES-128-GCM`**；② **GCC 拥塞控制**与动态 FEC；③ **全四端加密 `UDP+FEC/NACK`**；④ **`AAC-LC 96 kbps`** 音频；⑤ **商务简约分组白卡 UI**、`v7.3.1` **2 ms 防窥突发守卫**与 `v7.3.2` **按需 120 Hz 微交互动效引擎** | ✅ 已完成 |
| **V7.4 (`v7.4.0`)** | **校园网/热点跨网直连与 2K @ 90 Hz 架构升级**：① 端到端硬件 **`H.265 (HEVC)`** 协商与平滑 H.264 回退；② 内置 `BoBoTsNet` **`:49811` UDP 监听 + `/udp-bridge`** 与 `1060 B` MTU 防分片；③ **IPv6 直连竞速 + 国内 RFC 5389 STUN / ICE-Lite 双向打洞**与路径自动升优；④ **`bobo-relay` UDP `:49811` 盲中转 + 内置 `:49812` STUN 服务**；⑤ 消除 TCP `depth>2 + 1500ms` 僵死并将跨网 ABR 全面开放至 **2K @ 90 Hz / 30 Mbps** | ✅ 已完成 |
| **V7.5 (`v7.5.0`)** | **跨网低延迟直连穿透、全时抗缓冲膨胀与 90 Hz 解耦管线**：① **Capture+Encode 双线程解耦 + 4 槽 GPU NV12 环形池**与微秒 VBlank 节拍消除 `30 FPS` 半频阶梯；② 固定档位启用 **全时 GCC 抗缓冲膨胀上限模式（保 90 Hz）** + `4ms` 微突发步调；③ **OS 内核路由 IPv6/STUN + 对称 NAT 相邻端口扩展 + `1.4s` 持续打洞与无感升优** + `2–4 MiB` 本地/中继缓冲；④ **`36 帧 / 4 MiB` 高 RTT NACK 恢复与乱序宽限放宽** | ✅ 已完成 |
| **V7.6 (`v7.6.0` – `v7.6.25`)** | **重复尖峰中值免疫与系统 Tailscale 收包修复 (`v7.6.25`) + 代理分流与防 2M 自锁 (`v7.6.24`) + 编码前弱网防糊与后台开关 (`v7.6.23`) + 零膨胀 CBR/GCC (`v7.6.22`) + 清晰度真阶梯 & `240 Hz` (`v7.6.21`) + Win10/GPU CAS (`v7.6.0`–`v7.6.20`)**：① **`v7.6.25` 审核四项收口**：ABR 3 点中值滤波 `Median3` 兼 `120 ms` 抖动夹紧与 `deliveryGap` 锁顶门控根除 54s 周期 `480 ms` 尖峰掉速；独立 `KindTailscale (Rank 30)` 兼 `IsPacketFromActiveUdpPath` 修复系统 Tailscale UDP 视频收包被拒；`BoBoUdpRetransmitCache` 扩至 `160 帧 / 24 MiB` 匹配 240Hz + 550ms NACK；`WeakNetworkAdvisoryEvaluator` 静态高 RTT 防误判兼 `BoBoHostServer` TCP `OnFrameWritten` 真写完计量；② **`v7.6.24` 代理分流与防锁死**：`BoBoTsNet` 绕过 Clash 代理、Fake-IP 过滤、`actualSendKbps` 对照与 `2.5%` 丢包容忍；③ **`v7.6.0`–`v7.6.23` 基线**：编码前 `FrameDropper`、VBV/ABR、`240 Hz` 与 `SYSTEM` 服务 | ✅ 已完成 |
| **V8 / P2** | `AV1` / `H.264 4:4:4` 编码协商（代码/设计极致锐度）、HDR 与高刷新率多屏增强、Android/Apple 原生 HEVC 硬编互通、TURN/TCP 443 穿透、社区公益中继与 Linux 客户端探索 | 🚧 规划 / 演进中 |

---

## Star History

<p align="center">
  <a href="https://www.star-history.com/#Gluxggg/BoBo-Remote&Date">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/svg?repos=Gluxggg/BoBo-Remote&type=Date&theme=dark" />
      <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/svg?repos=Gluxggg/BoBo-Remote&type=Date&theme=light" />
      <img alt="Star History Chart" src="https://api.star-history.com/svg?repos=Gluxggg/BoBo-Remote&type=Date&theme=light" width="700" />
    </picture>
  </a>
</p>

## 参与贡献与许可证

- **参与贡献**：欢迎提交 Issue 或 Pull Request！提交前请阅读 [CONTRIBUTING.md](CONTRIBUTING.md) 并确认对应平台的编译与 Golden Vectors 单测通过；报告 Bug 请附上系统版本、`--self-test` 或复现步骤。
- **MIT 开源许可**：项目自研源码（`src/`、`native/`、`installer/`、`android/`、`apple/`、`protocol/`、`tools/`、`ci/`、`build.ps1` 与文档）均以 [**MIT License**](LICENSE) 开源；Windows 单文件压缩内嵌的 Go `tailscale.com/tsnet` 依赖遵循 `BSD-3-Clause` 许可，官方发行产物**不包含任何外置第三方远程桌面二进制引擎**。致谢与历史归档见：[THIRD-PARTY.md](THIRD-PARTY.md) · [NOTICE.md](NOTICE.md) · [V5-NATIVE-STREAM-PLAN.md](docs/V5-NATIVE-STREAM-PLAN.md)。
- **独立自研与非关联声明**：本项目为个人从零独立编写的开源技术研究与学习工程（通信协议、原生音视频管线、网络穿透与四端界面代码均为自研实现），**与任何第三方商业远程控制品牌及产品均无隶属、合作、授权或代码关联**；第三方品牌名称仅在技术对比说明中作指代使用。

---

<p align="center"><sub>为私密、轻量、全端一致的高效远程连接而生 · BoBo Remote</sub></p>
