<p align="center">
  <img src="assets/bobo-logo.png" alt="BoBo Remote logo" width="152" />
</p>

<h1 align="center">BoBo Remote · BoBo远程</h1>

<p align="center">
  <strong>开源、免账号、直连优先的四端低延迟远程桌面与自建 VPS 兜底方案</strong><br />
  <sub>Windows · Android · macOS · iOS / iPadOS · BoBo6.2 统一跨端协议 + AES-128-GCM 加密 UDP · MIT 开源</sub>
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

### 核心速览（`v7.6.7`）

- **物理弹簧滑块动效、UU 风格在线体系、全量 78 枚精准图标与六级字体规范（`v7.6.7` 新增）**：
  - **弹簧滑块与共享滑轨选项卡（[`UiTransition.cs`](src/UiTransition.cs) · [`RemoteTheme.cs`](src/RemoteTheme.cs)）**：新增 `SpringSmooth` 二阶阻尼弹簧曲线，`Theme.Switch` 采用无硬边框柔灰轨 + 纯白悬浮圆钮（按压弹性拉宽 + `240 ms` 弹簧回弹），去掉冗余「开/关」尾字并修复初态闪烁；新增共享滑块选项卡 `SlidingTabStrip`、`SettingRow` 行高光与 `IconTile` 联动放大、`SlimScrollViewport` 平滑滚轮、`电脑/手机` 分组箭头 `90°` 旋转及按钮图标微动效；
  - **UU 风格「在线」微标签与六级桌面字体（[`MainForm.Devices.cs`](src/MainForm.Devices.cs) · [`MainForm.Pages.cs`](src/MainForm.Pages.cs) · [`MainForm.cs`](src/MainForm.cs)）**：重构 `Theme.Badge` 与 `SelfDeviceTitle`（`5px` 细边角圆点 + 翠绿呼吸光晕、设备头像在线角标及侧边栏快捷设备绿点，传入底色彻底消灭 ClearType 彩边）；确立 `9pt–16.25pt` 六级清晰字阶与克制粗体；扩展至 `78` 枚专题矢量 `Glyph` 并覆盖设置四大页签与全部右键弹出菜单；
- **UU 风格极简界面重构、设备目录增删去重、端口自愈与首次直连/跨网握手根治（`v7.6.6`）**：
  - **初连稳定性与被控端口自愈（[`BoBoStreamClient.cs`](src/Backend/BoBoStreamClient.cs) · [`BoBoHostServer.cs`](src/Backend/BoBoHostServer.cs) · [`BoBoEmbeddedTailnet.cs`](src/Backend/BoBoEmbeddedTailnet.cs) · [`main.go`](native/bobo-tsnet/main.go)）**：彻底拦截握手超时取消关闭 `TcpClient` 导致的 `.NET ObjectDisposedException`（“无法访问已释放的对象”）文案泄漏，增加冷启动内置 `tsnet` 就绪等待、`BoBoCore.dll` 后台预热、`ProbeHostAsync` / `ConnectAndStartStreamAsync` 首次瞬态自动重试；禁用全链路 TCP/UDP 句柄子进程继承，新增备用端口（`49820..49829`）无缝绑定与释放后 `TryPromoteToRequestedPort()` 自动升回 `49810`，并支持通过 `POST /forward-target` 在不断开 WireGuard 会话的情况下热更新 `BoBoTsNet` 转发目标；
  - **极简设备与协助体验（[`MainForm.Devices.cs`](src/MainForm.Devices.cs) · [`MainForm.Pages.cs`](src/MainForm.Pages.cs) · [`RemoteTheme.cs`](src/RemoteTheme.cs) · [`Settings.cs`](src/Backend/Settings.cs)）**：重构 `全部设备`（合并多路重复节点、排除本机自连、分列电脑/手机卡片，支持手动添加设备、重命名与移除/恢复隐藏）、点击 `• • • •` 区域直接生成并脉冲高亮 4 位配对码、将 `防窥与显示` 纳入 `设置` 标签页、优化卡片悬停与页面滑入动效，并折叠默认高级中转控件以大幅提升留白与信息可读性；
- **高刷（`120 / 144 Hz`）超清/原画清晰度与防坍缩全面根治（`v7.6.5`）**：
  - **分辨率+刷新率联动画质档位与 `80 Mbps` 编码管线（[`StreamControlCenter.cs`](src/StreamControlCenter.cs) · [`NativeStreamForm.cs`](src/NativeStreamForm.cs) · [`mf_encoder.cpp`](native/bobo-core/src/mf_encoder.cpp)）**：将「高清 / 超清 / 原画」从固定码率升级为随分辨率与帧率按比例自适应扩档（支持 `30/60/90/120/144 帧`，如 `2K144Hz` 超清 `43 Mbps` / 原画 `75 Mbps`，全链路码率上限放开至 `80 Mbps`）；将硬件 MFT 编码器 VBV 缓冲由 `256 KB` 扩充至 `100–200 ms`（最高 `2 MiB`）、`QualityVsSpeed` 提升至 `35/50` 并设置 `MaxQP` 上限及 H.264 High Profile 级联，切高刷热重开同步刷新率并结合 VFR 动效帧率做最高 `1.75x` 码率补偿；
  - **`1 ms` UDP Pacer、发送后重传登记与手动档防坍缩（[`BoBoHostServer.cs`](src/Backend/BoBoHostServer.cs) · [`BoBoUdpTransport.cs`](src/Backend/BoBoUdpTransport.cs) · [`bobo_core.cpp`](native/bobo-core/src/bobo_core.cpp)）**：宿主 `VideoPacerLoop` 启用独立 `timeBeginPeriod(1)` 与 `32–64 KB` 突发信用窗口消除 `15.6 ms` 睡眠饥饿，仅对已发出分片渐进写入重传缓存消除 `0.0%` 丢包下的虚假 NACK 风暴；为手动固定档设置 `35%`（最低 `2.5 Mbps`）抗坍缩地板并放宽常规抖动恢复门限，客户端解码队列扩至 **`32 帧 / 12 MiB`** 避免 NACK 批量补齐时误重置；
- **NVIDIA / AMD / Intel 跨显卡全互通 & Optimus 双显卡笔记本深度适配（`v7.6.4`）**：
  - **跨显卡编码器全打通（[`mf_encoder.cpp`](native/bobo-core/src/mf_encoder.cpp)）**：完整处理 NVIDIA NVENC 异步 MFT 首次 `MF_E_TRANSFORM_STREAM_CHANGE` 输出类型重协商、基于 `MFT_ENUM_ADAPTER_LUID` 自动匹配独显/核显并构建 **GPU NV12 上传环形池**（消除 Optimus 笔记本跨卡拒绝与锁鼠/GDI 软回退）、保证探针后时间戳严格单调递增，并在每次强制 IDR 时自动提取/补全完整 **`VPS / SPS / PPS`** 参数集；
  - **跨显卡硬件解码裁切与同步（[`mf_decoder.cpp`](native/bobo-stream-player/src/mf_decoder.cpp) · [`d3d11_renderer.cpp`](native/bobo-stream-player/src/d3d11_renderer.cpp)）**：精准解析 `MF_MT_MINIMUM_DISPLAY_APERTURE` 裁掉 `1920×1088` / `2560×1472` 等解码器宏块填充底边、`IMFSample` 生命周期绑定纹理防异步覆写、增加 `CopySubresourceRegion` 单片兼容路径，并移除异步解码器无泵解锁失败支路；
- **Windows 登录后锁屏（`Win+L` / `Winlogon`）、UAC 直通与全链路安全合规（`v7.6.2` – `v7.6.3` 根治修复）**：
  - **真·锁屏无缝切桌、双监听无间隙管道与 `16×8` 无绿边（[`BoBoSystemService.cs`](src/Backend/BoBoSystemService.cs) · [`bobo_core.cpp`](native/bobo-core/src/bobo_core.cpp)）**：彻底根除 `RestoreSuperDisplay` / `ApplySuperDisplay` 在 `START_STREAM` 阶段泄漏占用单实例管道导致的回退黑屏与误报“需安装锁屏服务”；升级为 `16` 实例并发管道（`v7.6.3` 双 Acceptors 零空窗监听 + `Dispose` 排空句柄 + 退避重试，附 `GetNamedPipeClientProcessId` 会话/可执行镜像校验 + 登录后动态重建用户 SID 管道 ACL）、先卸载 DXGI/D3D11 资源再切换桌面并支持无 HWND 采集工作线程自动重生穿透 `Winlogon`、静态首帧 8 样本预热兼容软件编码器，并将编码分辨率对齐至 `16×8` 消除右侧绿色边带；安装向导默认勾选启用锁屏穿透服务；
  - **全栈安全防线升级（[`BoBoIdentity.cs`](src/Backend/BoBoIdentity.cs) · [`BoBoEmbeddedTailnet.cs`](src/Backend/BoBoEmbeddedTailnet.cs) · [`BoBoCoreInterop.cs`](src/Backend/BoBoCoreInterop.cs)）**：`BoBoRemoteService` (`NT AUTHORITY\SYSTEM`) 仅部署于管理员/SYSTEM 可写的 **`%ProgramFiles%\BoBoRemote\Service\`** 并由全 `256` 位 SHA-256 + `LoadLibraryExW` 保护；已授权对端列表升级为绑定本机证书指纹的 `CurrentUser` DPAPI 密文库（`authorized-peers.dpapi`，拒绝未授权明文篡改注入）；`BoBoTsNet.exe` 释放与复用执行全 `256` 位 SHA-256 自愈校验且严禁在 `SYSTEM` 身份下运行；防窥钩子宽松窗收紧至 `60 ms`、更新器强制核验重定向 HTTPS 协议；
  - **与 UU 远程开机前架构差异说明**：用户登录后按 `Win+L` / 断开自动锁屏 / UAC / `Ctrl+Alt+Del` 可直接控制并输入密码解锁；为坚持最小权限安全原则、避免让网络/JSON 解析器在无人值守冷启动阶段以 `SYSTEM` 身份暴露于公网，未登录 Windows 桌面前的开机阶段默认不提前开放 `:49810` 网络监听；
- **跨网对称 NAT 双向破壁、按路径隔离测量与线速总预算流控（`v7.6.1` 深度根治）**：
  - **无状态 `BOP7` 打洞探测 + 分路径时延/丢包隔离（[`BoBoUdpTransport.cs`](src/Backend/BoBoUdpTransport.cs) · [`BoBoStreamClient.cs`](src/Backend/BoBoStreamClient.cs) · [`BoBoHostServer.cs`](src/Backend/BoBoHostServer.cs)）**：打洞探测与较低优先级备用探针不再消耗媒体防重放序号，TLS 控制通道 `PONG` 不再覆盖已激活 UDP 直连 RTT，解决“已走直连却仍显示 `225 ms` 中转延迟与虚高丢包误降码率”问题；并由 [`BoBoNatTraversal.cs`](src/Backend/BoBoNatTraversal.cs) 统一端口步长预测，以及独立超时的 `NAT-PMP + UPnP IGD` 并发映射、续租与会话结束清理；
  - **线速总预算优先分配（Wire-Budget-First Pacing）+ 高 RTT FEC 调优**：先按目标总发送预算扣除当前 `G=2/3/5/8` FEC 冗余、协议头与重传预留再下发编码码率，配合 `2300 B / 4600 B` 2 分片亚毫秒 `SpinWait` 步调，避免高动态画面下发包队列自积压。
- **Android 持久化正式签名与配对加密迁移 + 四端协议与防窥加固**：自 **`v7.6.1`** 起 Android 发布包使用仓库固定 `v2+v3` 签名证书（兼容覆盖升级）；Android 设置页新增 **PBKDF2 + AES-256-GCM 身份与配对备份导出/导入**，方便 `v7.5.0`/`v7.6.0` 用户无缝迁移原 9 位设备码与已授权名单；防窥控制回执与分辨率重配均待实际生效后再真实确认。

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
  <img src="assets/screenshot-devices.png" alt="BoBo Remote v7.6.0 商务简约设备管理主界面" width="900" />
</p>

---

## 对比传统商业方案与同类开源

| 对比维度 | 商业闭源远控 | 开源套壳 / 单协议串流 | BoBo Remote (`v7.6.7`) |
| --- | --- | --- | --- |
| **账号体系与控制权** | 强制注册厂商云账号，设备列表与路由受第三方控制 | 仅专注本地游戏串流或依赖第三方完整 Daemon | **零 BoBo 官方账号、零遥测**：配置与密钥全存本机；内置免安装用户态 `tsnet` + **IPv6/STUN 打洞** + **自建 VPS TCP+UDP 盲中转** |
| **功能限制与授权** | 高刷、2K/4K、防窥屏、移动端常设会员付费墙 | 缺少防窥、文件传输或跨端移动宿主 | **MIT 100% 开源全解锁**：**硬件 H.265 / H.264**、**2K @ 90 Hz 跨网**、**登录后锁屏/UAC 穿透**、超级屏、物理键鼠锁防窥、2 GiB 文件传输全部开放 |
| **安装模式与锁屏能力** | 默认常驻特权服务，含闭源驱动与商业推广 | 不处理 `Winlogon` / UAC 导致 `Win+L` 断控 | **绿跑/受保护服务双模**：绿色免装即开即用；管理员安装或手动提权将 **`BoBoRemoteService` (`SYSTEM`)** 部署至受保护 `Program Files\BoBoRemote\Service`，支持**登录后** `Win+L` 解锁、UAC 与 `Ctrl+Alt+Del` |
| **弱网传输与音视频引擎** | 黑盒协议与中继限速 | 仅单一 TCP 或缺动态 FEC/NACK | **硬件 `H.265` + `AES-128-GCM` UDP + 无状态 `BOP7`/IPv6/UPnP 打洞 + 线速总预算 Pacer + 分路 RTT/丢包 ABR + Tight-FEC/`NACK` + `AAC-LC 96k`** |
| **物理防窥与交互体验** | 假黑屏易被输入法弹窗、任务栏点击穿透；界面卡顿广告多 | 无物理隐私幕布或仅简单列表切换 | **`WDA_EXCLUDEFROMCAPTURE` + 2ms 突发抗穿防窥线程 + 实效确认回执 + 现场键鼠锁 + 120 Hz 按需微交互 UI** |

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
- **零驱动用户态 Tailscale（[`BoBoTsNet`](native/bobo-tsnet/main.go)）**：纯 Go 编译压缩进主程序，安装双端后点击「一键登录账号」即可浏览器授权自有 Tailscale；不仅支持随机 128-bit Token 鉴权的 Tailnet-only SOCKS5 与 `49810` TLS 透传，自 `v7.4.0` 起同步开放宿主机 `:49811` UDP 监听及 `/udp-bridge` 本地 UDP 转发，让内置跨网直连也能跑满 `UDP+FEC/NACK`（并压缩单分片为 `1060 B` 以防 IPv6/WireGuard MTU 分片）。
- **公网 IPv6 直连竞速 + 国内 STUN / ICE-Lite 双向打洞（[`BoBoNatTraversal`](src/Backend/BoBoNatTraversal.cs)）**：双端建连后通过认证 TLS 通道交换公网 IPv6 与并行 RFC 5389 STUN（优先自建 STUN 及 `stun.miwifi.com` / `stun.chat.bilibili.com` / `stun.qq.com`）映射端口，使用 `"BO74"` 路径权重探测包双向并发打洞并无缝切换至最优直连路径。
- **自建 VPS TCP+UDP 盲中转与智能调度（[`BoBoRelayScheduler`](src/Backend/BoBoRelayScheduler.cs) · [`tools/bobo-relay`](tools/bobo-relay/README.md)）**：`bobo-relay` 自 `v7.4.0` 起原生内置 `-udp-listen :49811` 媒体盲转发与 `-stun-listen :49812` RFC 5389 STUN 服务，并在 `/bobo-relay/health` 上报 `udpPort` / `stunPort`、CPU 与在线会话负载，支持最多 12 个自建节点的并发优选、熔断与过载无感热迁移。

### 4. 单文件原生媒体内核与 2K @ 90 Hz 硬件管线
- **Windows (`BoBoCore.dll`)**：**DXGI Desktop Duplication**（自动 GDI 兼容回退）→ GPU D3D11 NV12 → **Media Foundation 硬件 `H.265 (HEVC)` / `H.264` 编码（无 HEVC 扩展主机平滑回退 H.264）** → **有界视频解码队列（`32 帧 / 12 MiB / 250 ms` 硬上限 + IDR 自动恢复）+ D3D11 Flip-Model 渲染** → **WASAPI 48 kHz 立体声采集 + MF `AAC-LC 96 kbps` / IMA-ADPCM 编码**；全面解锁公网与局域网 **2K @ 144 Hz / 最高 80 Mbps** 清晰高刷串流。
- **Android / macOS / iOS**：Android 主控 `MediaCodec` 零拷贝硬解 + 被控无 Root `MediaProjection` + `AccessibilityService` 触控注入；macOS 原生 `ScreenCaptureKit` 音视频 + `VideoToolbox` + `CGEventTap` + `⌘→Ctrl` 智能映射；iOS 支持前台低延迟主控与 `ReplayKit Broadcast Extension` 共享观屏。

### 5. 商务简约桌面 UI、120 Hz 按需微交互与三行遥测 HUD
- **商务简约分组卡片与高刷物理动效（`v7.3.0` – `v7.3.2`）**：将设备页、防窥页与设置页的多层重框收拢为纯白分组卡片 + `1px` 分割线与中性灰蓝主次视觉，全面兼容 `WM_PRINTCLIENT` 离屏绘制的 `StyledChoiceBox`（消除 Win32 蓝底）。`v7.3.2` 升级 [`UiTransition`](src/UiTransition.cs) 按需引用计数 `timeBeginPeriod(1)` 120 Hz 节拍器与 `EaseOutQuint` / `EaseOutExpo` / `SpringSettle` 阻尼曲线，为按钮（微压缩 + 指针起点水波纹）、开关（拨片拉伸回弹）、侧栏指示条、设置下划线、分组旋转箭头、输入框光晕、设备预览卡片及通知栏带来零闲置功耗、跟手细腻的微交互反馈（自动响应系统动效关闭设置）。
- **超级屏 v2 与极简流控中心**：自动匹配主控视口长宽比并在退出后精确还原原分辨率；自由出框鼠标同步远端指针形态，锁定模式下轻敲 `Ctrl + Alt` 瞬间释鼠；支持四边贴边平滑伸缩悬浮球、控制中心弹出淡入与滑动菜单高亮胶囊、置顶透明度小窗、无跳变音量条及 **三行全链路管线 HUD**。

### 6. 零信任双向认证与物理级防窥守护
- **RSA-2048 TOFU + 防爆破 4 位配对码**：首连强制验证一次性 `HMAC-SHA256` 4 位临时配对码（120s 过期，连错 5 次锁定销毁），TLS 1.2 握手直接钉选宿主叶子证书 SHA-256 指纹；内置加密通道支持最大 **2 GiB** 文件传输并自动校验 SHA-256。
- **独立 STA 防窥线程（`v7.3.1` 2 ms Z 序防穿）+ ScreenCaptureKit 排除**：Windows 使用 `WDA_EXCLUDEFROMCAPTURE` + `SetWinEventHook` + 底边栏/输入法突发 `2 ms` 高频 Z 序守卫及 `WM_WINDOWPOSCHANGING` 反降层，彻底阻断激活态任务栏悬停或复用 HWND 输入法闪烁穿透；默认启用物理键鼠锁（只放行远控指令与紧急退出组合键 `Ctrl+Alt+Shift+P` / `⌘+⌥+⇧+P`），并支持仅限非 HDR 屏幕 `VCP 0x10` 的安全 DDC/CI 背光降亮选项。

---

## 四端矩阵与发行产物

| 平台 | 系统要求 | `v7.6.7` 发行产物 | 作为主控端 (接收方) | 作为被控端 (推流方) | 核心特性 |
| --- | --- | --- | --- | --- | --- |
| **Windows** | Windows 10 / 11 x64 | `BoBoRemote-Setup-x64.exe` (~9.5 MB)<br>`BoBoRemote-Portable-x64.zip` (~9.2 MB)<br>`BoBoRemote-Update-x64.zip` (~9.2 MB) | ✅ **完整功能 · 支持加密 UDP 接收与 TLS 回退**<br>含 Android 导航与 iOS 观看 | ✅ **完整功能 · 支持加密 UDP+FEC/NACK 推流与 TLS 回退**<br>DXGI/GDI + MF HEVC/H.264/AAC + WASAPI + **`Program Files` 受保护 `SYSTEM` 服务** | 内嵌 `BoBoCore.dll`（144 Hz 联动 + `2 MiB` VBV + 无锁 Helper 重建/`SendSAS`）+ 无状态 `BOP7`/IPv6/UPnP/`PortDelta` 打洞 + `1 ms` UDP Pacer + `:49813` `BoBoTsNet` + 2ms 防窥 |
| **Android** | Android 8.0+ (API 26+) | `BoBoRemote-Android.apk` (~1.1 MB) | ✅ **完整功能 · 支持加密 UDP 接收与 TLS 回退**<br>`MediaCodec` 硬解 + 48kHz 立体声 | ✅ **免 Root 完整宿主 · 当前走 TLS 推流**<br>`MediaProjection` + 无障碍触控 | 持久化 `v2+v3` 发布签名、**加密身份/配对备份导出导入**、触控板/直触、悬浮球、PC 快捷键栏与蓝牙键映射 |
| **macOS** | macOS 13.0+ (Ventura+) | `BoBoRemote-macOS.dmg` (~2.6 MB)<br>Universal 2（Apple Silicon & Intel） | ✅ **完整功能 · 支持加密 UDP 接收与 TLS 回退**<br>`AVSampleBufferDisplayLayer` | ✅ **完整功能 · 当前走 TLS 推流**<br>`ScreenCaptureKit` 音视频 + VideoToolbox | CryptoKit + VideoToolbox + 超级屏、`⌘→Ctrl`、防截屏遮罩 + `CGEventTap` 物理锁键鼠 |
| **iOS / iPadOS** | iOS / iPadOS 16.0+ | `BoBoRemote-iOS-Unsigned.ipa` (~850 KB) | ✅ **前台完整主控 · 支持加密 UDP 接收与 TLS 回退**<br>VideoToolbox 硬解 + 触控板 | 👁️ **ReplayKit 仅观看 · 当前走 TLS 推流** | 内嵌 ReplayKit 录屏扩展与本地回环桥接；支持 Sideloadly / AltStore / SideStore / Xcode 自签 |

> 四端权限开启步骤与跨网联调细节请见：[**四端安装、权限配置与联调指南 (`docs/CROSS-PLATFORM-GUIDE.md`)**](docs/CROSS-PLATFORM-GUIDE.md)。

---

## 系统架构与协议管线

### 当前已落地架构（`BoBo6.2` · `v7.6.7`）

```mermaid
flowchart LR
  subgraph WINHOST["Windows 宿主端双层桌面采编架构 (v7.6.7)"]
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
  <img src="assets/screenshot-privacy-display.png" alt="BoBo Remote v7.4.0 防窥与显示分组策略配置" width="450" />
  <img src="assets/screenshot-onboarding.png" alt="7 步双层 ClearType 新手引导" width="450" />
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

- **Windows 10 / 11 x64**：运行 **`BoBoRemote-Setup-x64.exe`**（主界面与绿色版默认位于 `%LOCALAPPDATA%\BoBoRemote`，管理员安装或设置页启用服务时会自动把 `BoBoRemoteService` 与核验后的 `BoBoCore.dll` 独立部署到仅管理员/SYSTEM 可写的 `%ProgramFiles%\BoBoRemote\Service\`；支持事务化升级与失败自动回滚，并在「设置 → 网络与内核」真实反馈服务安装与版本状态）。
- **Android 8.0+**：安装 **`BoBoRemote-Android.apk`**（自 `v7.6.1` 起使用持久化 `v2+v3` 发布签名支持覆盖升级；若已装 `v7.5.0`/`v7.6.0`，先在旧版「设置 → 身份与配对加密备份迁移」导出，卸旧重装后一键导入即可保留 9 位设备码与全部已授权设备）。作为主控端零敏感权限即可连控 Windows/macOS；若需被控，开启系统投屏与无障碍触控服务即可免 Root 操控。
- **macOS 13.0+**：打开 **`BoBoRemote-macOS.dmg`** 将 `BoBoRemote.app` 拖入「应用程序」，被控端按提示授予「屏幕与系统音频录制」和「辅助功能」权限。
- **iOS / iPadOS 16.0+**：通过 [Sideloadly](https://sideloadly.io/)、[AltStore](https://altstore.io/)、[SideStore](https://sidestore.io/) 或 Xcode 签装 **`BoBoRemote-iOS-Unsigned.ipa`** 并允许「本地网络」权限。

### 四步建立首次全功能安全连接（含登录后锁屏控制与跨网直连）
1. **启用受保护锁屏穿透服务（Windows 被控端推荐）**：通过安装向导 UAC 授权或在「设置 → 网络与内核 → 锁屏远控与穿透服务」点击 **安装/修复**；部署完成后，用户会话运行期间即使主机按 `Win+L` 锁屏或触发 UAC / `Ctrl+Alt+Del` 均不断流且可直接解锁（开机尚未登录桌面时服务不会提前暴露 `:49810` 网络监听）。
2. **打通网络可达性**：局域网可自动发现；跨网可在侧边栏/设备页 **一键登录 Tailscale**（`BoBoTsNet` 固定 `:49813` 并优先探测对端真实公网 IPv6/IPv4 直连，尽量绕开 DERP），或直连公网 IPv6，或在连接线路选择 **直连优先 + 自建中转兜底** 配置 [`bobo-relay`](tools/bobo-relay/README.md)。
3. **生成 4 位临时配对码**：在被控端开启「允许本机被控」并点击生成 4 位配对码（120 秒内单次有效）。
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
# Windows x64（依赖 MSVC Build Tools、Windows SDK 10.0.19041、Go 1.26+ 与 .NET Framework 4.8 csc.exe）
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

**`v7.6.7` 已验证测试矩阵**：
- **本地 Windows 与纯 Go 全量回归**：
  - 原生 `BoBoCore.dll` 自检 **`17/17`** 通过（含高刷动态 `FPS` 重开、`2 MiB` VBV/`MaxQP` 编码、`32 帧 / 12 MiB` 解码队列、`1920×1080` D3D11 NV12 上传、回退 PTS 单调防护、中游强关键帧 `SPS/PPS` 与 `1088→1080` 视口裁切冷解码、`2022×1138 → 2016×1136` `16×8` 对齐、`Winlogon` 动态切桌线程重生与 `90 Hz` 管线，MSVC `/W4 /WX` 零警告）
  - 纯 Go `native/bobo-tsnet` **`11/11`** 单测（含 `/forward-target` 热更新校验）+ `--self-test` 通过；纯 Go `tools/bobo-relay` **`6/6`** 单测通过（含活跃连接 `DrainTimeout` 限时退出测试）
  - 托管核心 `BoBo远程.exe --self-test` 全量通过（涵盖 **`78` 枚全量矢量 `Glyph` 离屏绘制**、`SpringSmooth` 物理弹簧缓动、六级字体规范、`Switch` 初态同步、UU 在线微标签/滑动选项卡/设备在线角标渲染、握手黑洞超时/竞态释放隔离、端口占用自愈升回、设备目录管理以及 `BoBo6.2`–`v7.6.6` 全部回归，零 `/warn:4` 警告）
  - 安装器 `BoBoRemote-Setup-x64.exe --self-test`、`CurtainSmoke` 及 PowerShell BOM + AST 校验全数通过
- **GitHub Actions 四端 CI / Release 流水线**：自动跑通 Windows x64（含 CI `--self-test` 失败日志直出）、Android（`testDebugUnitTest` + 固定密钥 `v2+v3` 签名校验 `assembleRelease`）、Apple `BoBoAppleCore` Swift XCTest 与 macOS DMG / iOS IPA 构建并发布 `SHA256SUMS.txt`。（注：上述为本地 AMD/软件模拟与 CI 自动化自检；NVIDIA RTX ↔ NVIDIA / NVIDIA ↔ AMD 真机跨卡串流、Windows 登录后锁屏/UAC/Helper 重启恢复及校园网/热点实网延时丢包仍需物理多卡双机实测验证。）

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
│   ├── MainForm*.cs                         # 商务简约分组白卡主界面、内置跨网卡片、设备/协助/防窥/设置页
│   ├── NativeStreamForm.cs                  # 原生内嵌串流窗口、超级屏、光标、3 行 HUD 与移动导航条
│   ├── StreamControlCenter.cs & StreamToolbarOverlay.cs
│   ├── PrivacyCurtainForm.cs                # 独立 STA 线程物理屏防窥幕布与 WinEvent 防闪弹压制
│   ├── OnboardingTour.cs                    # 7 步双层 ClearType 聚光灯新手引导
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
│   └── CROSS-PLATFORM-GUIDE.md              # 四端安装、权限配置与跨网联调指南
├── ci/
│   ├── build.ps1 & release-package.ps1      # Windows CI 编译与发布组装脚本
├── build.ps1                                # Windows 单文件全内置一键打包脚本
└── .github/workflows/                       # ci.yml & release.yml
```

</details>

---

## 隐私安全与已知边界

- **本地最小化存储 & 中继零解密**：无 BoBo 官方云端设备目录；若启用内置免安装 Tailscale，节点凭据仅存本机 `%LOCALAPPDATA%\双端远程\tsnet\`（点击「退出账号」即刻抹除）；经 Tailscale 或自建 VPS 兜底中转时，TLS 1.2 与 `AES-128-GCM` 密钥均仅在主被控双端协商持有，中转服务器全程盲转零解密。
- **绿跑与可选 `SYSTEM` 服务透明边界**：默认支持免装绿跑（退出即终止子进程、释放 `49810` 端口及输入钩子）；仅当用户在安装向导授权 UAC 或手动在「设置 → 网络与内核」点击「安装/修复」（也可 CLI 运行 `--install-service`）时才注册开源可审计的 **`BoBoRemoteService`** (`NT AUTHORITY\SYSTEM`)，用于穿透 Windows 锁屏 (`Winlogon`) 与 UAC 桌面；通过控制面板卸载或运行 `--uninstall-service` 可瞬间停止并彻底清除服务与防火墙规则。若未启用服务而宿主进入 `Winlogon`/UAC，主机将节流向控制端发送 `HOST_NOTICE` 指引启用。
- **DDC/CI 显示器安全边界**：硬件调暗默认关闭，启用后仅读写非 HDR 显示器背光亮度（`VCP 0x10`），严禁修改对比度或 RGB 增益。
- **平台机制与签名说明**：
  - **iOS / iPadOS**：主控操作需 App 保持前台活跃；ReplayKit 屏幕共享为 `view_only`，主 App 退入后台即暂停发送帧。
  - **未购买商业代码签名**：个人开源发行产物在 Windows SmartScreen、macOS Gatekeeper 与 iOS 侧载安装时需按系统安全提示手动放行或自签。

---

## 演进路线图

| 阶段 | 里程碑内容 | 状态 |
| --- | --- | --- |
| **V1 – V5** | WinForms 自绘主题与 7 步新手引导、独立防窥守护与安装/更新器、原生内嵌串流窗、控制中心与贴边悬浮球 | ✅ 已完成 |
| **V6.0 – V6.2** | 内嵌 C++17 `BoBoCore.dll`（零外置引擎）、`BoBo6.2` 统一跨端协议、物理级键鼠锁防窥、**Windows / Android / macOS / iOS 四端发布** | ✅ 已完成 |
| **V7.0 – V7.2 (`v7.2.1`)** | 超级屏 v2、主机尺寸光标、纯 Go 内嵌免安装 `tsnet` Tailscale、多自建 VPS 并发测速与负载调度（[`tools/bobo-relay`](tools/bobo-relay/README.md)）、**P0 有界 `12f/4MiB/250ms` 视频解码队列 + 3 行帧管线 HUD** | ✅ 已完成 |
| **V7.3 (`v7.3.0` – `v7.3.2`)** | **全量 P1 + 商务简约重构、防窥 2ms Z序加固与 120 Hz 微交互动画**：① 标准 AEAD **`AES-128-GCM`**；② **GCC 拥塞控制**与动态 FEC；③ **全四端加密 `UDP+FEC/NACK`**；④ **`AAC-LC 96 kbps`** 音频；⑤ **商务简约分组白卡 UI**、`v7.3.1` **2 ms 防窥突发守卫**与 `v7.3.2` **按需 120 Hz 微交互动效引擎** | ✅ 已完成 |
| **V7.4 (`v7.4.0`)** | **校园网/热点跨网直连与 2K @ 90 Hz 架构升级**：① 端到端硬件 **`H.265 (HEVC)`** 协商与平滑 H.264 回退；② 内置 `BoBoTsNet` **`:49811` UDP 监听 + `/udp-bridge`** 与 `1060 B` MTU 防分片；③ **IPv6 直连竞速 + 国内 RFC 5389 STUN / ICE-Lite 双向打洞**与路径自动升优；④ **`bobo-relay` UDP `:49811` 盲中转 + 内置 `:49812` STUN 服务**；⑤ 消除 TCP `depth>2 + 1500ms` 僵死并将跨网 ABR 全面开放至 **2K @ 90 Hz / 30 Mbps** | ✅ 已完成 |
| **V7.5 (`v7.5.0`)** | **跨网低延迟直连穿透、全时抗缓冲膨胀与 90 Hz 解耦管线**：① **Capture+Encode 双线程解耦 + 4 槽 GPU NV12 环形池**与微秒 VBlank 节拍消除 `30 FPS` 半频阶梯；② 固定档位启用 **全时 GCC 抗缓冲膨胀上限模式（保 90 Hz）** + `4ms` 微突发步调；③ **OS 内核路由 IPv6/STUN + 对称 NAT 相邻端口扩展 + `1.4s` 持续打洞与无感升优** + `2–4 MiB` 本地/中继缓冲；④ **`36 帧 / 4 MiB` 高 RTT NACK 恢复与乱序宽限放宽** | ✅ 已完成 |
| **V7.6 (`v7.6.0` – `v7.6.7`)** | **弹簧动效/UU 在线规范/全量图标 (`v7.6.7`) + 极简重构/初连容错/高刷跨卡加固**：① **视觉与动效精雕（`v7.6.7`）**：新增 `SpringSmooth` 物理弹簧滑块、共享滑轨 `SlidingTabStrip`、`SettingRow` 悬停联动、平滑滚轮与折叠箭头过渡；重构 ClearType 无彩边绿点 `在线` 微标签与设备在线角标；落地六级桌面字阶规范与 `78` 枚全界面精准矢量图标（含菜单项）；② **极简界面与初连自愈（`v7.6.6`）**：重构设备目录与设置整合、点击生成配对码、禁用跨进程句柄继承与备用口释放自动升回 `:49810`、`BoBoTsNet` `/forward-target` 热切、冷启动跨网就绪等待、拦截 `ObjectDisposedException` 并支持初连瞬态自动重试；③ **高刷（`120/144 Hz`）超清/原画清晰度与防坍缩（`v7.6.5`）**：分辨率+帧率动态扩档（最高 `80 Mbps`）、`2 MiB` VBV/`MaxQP`、`1 ms` UDP Pacer、发送后渐进重传缓存消融假 NACK、手动档防坍缩地板与 `32 帧/12 MiB` 解码队列；④ **NVIDIA ↔ AMD / Intel 跨显卡 & Optimus 双显卡适配**（NVENC `STREAM_CHANGE` 重协商、LUID GPU 上传环、单调 PTS、全 `VPS/SPS/PPS` 补全与 `1088/1472` 填充边裁切 + `IMFSample` 保活）；⑤ 修复单实例管道泄漏 + `16` 实例双监听零空窗 Helper/进程镜像鉴权 + DXGI 释放重连桌面工作线程穿透 `Winlogon` + `16×8` 编码对齐消除绿边；⑥ `%ProgramFiles%\BoBoRemote\Service` ACL 隔离、全 `256` 位 SHA-256/`LoadLibraryExW`、`authorized-peers.dpapi` 绑定证书密封、`BOP7` 无状态打洞、**Wire-Budget-First Pacing** 与 Android `v2+v3` 签名迁移 | ✅ 已完成 |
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

---

<p align="center"><sub>为私密、轻量、全端一致的高效远程连接而生 · BoBo Remote</sub></p>
