# BoBo远程 串流 RTT 膨胀卡顿与画质模糊问题深度调研及架构重构记录（v7.6.18 – v7.6.22）

**撰写日期**：2026-12-01  
**涉及版本**：回退对比 `v7.6.17`（58d7b7e）、问题版本 `v7.6.18 – v7.6.21`（3fd91e5）、第一轮修复 `v7.6.22`（5d69186）、根本重构 `v7.6.23`  
**核心结论**：`v7.6.21` 出现“RTT 极高不可用 + 画面严重糊屏”并非单一参数失调，而是 **Tailscale/公网 IPv6 被误判为千兆局域网**、**手选画质档位默认关闭链路容量保护且设置高额固定地板**、**硬件编码器切换为大 VBV 的 PeakConstrainedVBR 并锁死低 MaxQP=20/27**、**码率回调触发 1.2s MFT 销毁重建并狂吐巨型 IDR**、**Pacer 双重放大发包突发** 与 **客户端固定 0.72 CAS 锐化放大马赛克块效应** 六大缺陷叠加形成的正反馈死循环。

---

## 一、实测环境与现场配置画像

通过核查本机网络接口、显卡编码能力及本地运行配置，确认复现场景的关键物理约束如下：

| 维度 | 实测观测事实 | 对实时串流的影响 |
| :--- | :--- | :--- |
| **本地硬件与显示** | AMD Radeon RX 6750 GRE 10GB；主显示器原生分辨率 `2560×1440` | 本地支持硬件 `AMDh264Encoder` / `AMDh265Encoder`（`hevcEnc=1`），但系统未安装 HEVC 视频扩展时客户端 `hevcDec=0`，实际会话回落 **H.264 编码链路** |
| **活跃物理网卡** | `WLAN`（Wi-Fi）：IPv4 `192.168.0.41/24`、公网 IPv6 `2409:8900:21c3:d6f:...`（中国移动） | 中国移动家庭宽带/无线链路具备**低空载 RTT（同城/省内约 8–22 ms）**，但**上行带宽存在严格 ISP 令牌桶限速（典型 20–35 Mbps）**，且 Wi-Fi 空口存在 2–15 ms 微突发抖动 |
| **虚拟组网网卡** | `Tailscale` 虚拟网卡：IPv4 `100.122.116.56/32`、IPv6 `fd7a:115c:a1e0::b937:7438/128` | 走 DERP 中转或 NAT 打洞直连，实际承载于上述家宽上行物理瓶颈之上，并非千兆物理二层内网 |
| **本地偏好配置** | `preferences.txt` v2：第 2 行默认档位索引 `5`（`2560×1600 · 90 帧 · 24 Mbps`）、`preferHevc=1` | 默认档位及控制中心手选「高清 / 超清 / 原画 / 自定义」均以 **`autoBitrate = false`** 启动与切换 |

---

## 二、为什么 v7.6.17 能流畅使用，而 v7.6.21 完全卡死且极度模糊？

对比 `v7.6.17`（`58d7b7e`）与 `v7.6.21`（`3fd91e5`）的完整代码差异，定位出以下六处相互耦合的工程缺陷：

### 1. Catastrophic Mistake #1：Tailscale IPv6 与低延迟公网 IPv6 被误判为“千兆内网”
* **代码位置**：
  * [BoBoProtocol.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoProtocol.cs#L633-L652)（`IsPrivateLanIp`）
  * [BoBoHostServer.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoHostServer.cs#L1423-L1433) 与 [BoBoHostServer.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoHostServer.cs#L1598-L1610)
  * [MainForm.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/MainForm.cs#L2136-L2147)（`ResolveStreamQuality`）与 [MainForm.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/MainForm.cs#L2225-L2229)
* **根因机制**：
  1. `v7.6.21` 在 `IsPrivateLanIp` 中加入了对 IPv6 ULA（`fc00::/7`，即 `(b6[0] & 0xFE) == 0xFC`）的统一放行，未排除 Tailscale 虚拟网段 `fd7a:115c:a1e0::/48`！所有 Tailscale IPv6 节点都被误判成私网 LAN。
  2. `BoBoHostServer.cs` 新增 `isDirectLowRttV6`（只要是 IPv6 且初始 `initRttMs <= 22.0 ms` 就设 `isLanClient = true`），且在 UDP 升优回调中，只要 `promotedRank >= 50`（`KindDirectIPv6`）且 `curBaseRtt <= 22.0 ms`，直接将 `isLanClient` 强行升级为 `true`（`promotedLan = true`）。
  3. **网络物理常识误区**：**低空载 RTT（<= 22 ms）绝对不等于千兆带宽！**中国移动同城公网 IPv6 的空载 Ping 普遍只有 10–20 ms，但其上行限速仅 20–35 Mbps，路由器与 OLT 队列深度极浅。
* **历史对照**：在 `v7.6.17–v7.6.20` 之前，公网 IPv6 与 Tailscale 均判为 `isLanClient = false`，自动模式从 `6,000 kbps` 温和起流，刚好落在 20–35 Mbps 家宽上行安全区内——这就是此前虽然分辨率/帧率档位拉不开差距，但至少 RTT 平稳、能够正常使用的原因。

### 2. Catastrophic Mistake #2：手选清晰度档位关闭容量上限保护 + 盲目灌入 44–152 Mbps
* **代码位置**：
  * [StreamControlCenter.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/StreamControlCenter.cs#L179-L212)（`ComputeTierBitrateKbps`）
  * [BoBoUdpTransport.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoUdpTransport.cs#L2000-L2451)（`BoBoAdaptiveBitrateController`）
  * [BoBoHostServer.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoHostServer.cs#L2743-L2752)（`ResolveRequestedWireBudgetKbps`）
* **根因机制**：
  1. 在 `2560×1440 @ 144Hz` 下，`超清` 计算码率为 `42–45 Mbps`，`原画` 高达 `88–115 Mbps`；经 `ResolveRequestedWireBudgetKbps` 叠加 FEC + 包头 + 重传预留后，**真实线速需求达到 52–145 Mbps**。
  2. 因为 `autoBitrate = false` 且首帧不限速（`initialRttMs < 95 ms`），第 0 帧就直接向 20–35 Mbps 的家宽/Wi-Fi 管道猛灌 50+ Mbps 数据包！
  3. 更致命的是，在 `v7.6.21` 的拥塞控制器中，手选档位在 `queueDelayMs < 140–180 ms` 且 `lossPct < 6%` 之前完全不降速；即便开始降速，`ManualFloorKbps()` 也强行锁死了 **目标码率的 35%** 作为地板（对于 90 Mbps 原画，地板高达 **31.5 Mbps**！仍大于 20–25 Mbps 物理上行带宽）。只有当队列彻底爆仓触发 `severeCollapse`（`RTT >= 420 ms` 或 `queueDelay >= 300 ms` 或 `loss >= 14%`）时才肯突破地板。
  4. 只要队列稍有排空，手选模式每 `650 ms` 暴力加码 `+30%` 再次撞向 ISP 限速墙，周而复始。

### 3. Catastrophic Mistake #3：`PeakConstrainedVBR` + 4–8 MiB 大 VBV + 锁死 MaxQP=20/27 + 每 1.2 秒销毁重建 MFT 狂吐巨型 IDR
* **代码位置**：
  * [mf_encoder.cpp](file:///e:/各类文件/DSH%20工作文件夹/双端远程/native/bobo-core/src/mf_encoder.cpp#L556-L652)
  * [bobo_core.cpp](file:///e:/各类文件/DSH%20工作文件夹/双端远程/native/bobo-core/src/bobo_core.cpp#L292-L304)
* **根因机制**：
  1. `v7.6.21` 将 >=15 Mbps 全部切换为 `PeakConstrainedVBR`（峰值允许 135%–150%）、VBV 缓冲区扩大至 **4 MiB – 8 MiB**，并将 `MaxQP` 硬性钳位在 **27（超清）** 与 **20（原画）**、`QualityVsSpeed` 拉高至 **58–75**。结果硬件编码器在窗口拖动/滚动画面时**拒绝通过提升 QP 控码率**，单帧体积膨胀到 300 KB – 1.2 MB！
  2. 此外，`UpdateBitrateLive` 遇到拥塞降码时，`useVbr_` 并未切回 `CBR`。
  3. **隐形核弹（`bobo_core.cpp:293-304`）**：当 ABR 将码率下调超过 45%（或回升超过 35%）时，`RunEncodeLoop` 设置了 `forceReopen = true`，以 1.2 秒为冷却周期**直接关闭并重新打开整个硬件 MFT**！每次重建 MFT 不仅耗费 GPU 资源与流水线卡顿，还会立刻生成一帧毫无帧间预测的**巨型 IDR 关键帧**（由于 `MaxQP=20/27`，这帧 IDR 可达数百 KB 乃至上 MB），在链路最拥塞的瞬间继续向队列倾泻洪水，彻底锁死 Bufferbloat。

### 4. Catastrophic Mistake #4：Pacer 双重冗余系数与 Rank 50 无节奏微突发
* **代码位置**：
  * [BoBoUdpTransport.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoUdpTransport.cs#L820-L854) 与 [BoBoUdpTransport.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoUdpTransport.cs#L2043-L2054)
  * [BoBoHostServer.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoHostServer.cs#L4228-L4279)（`VideoPacerLoop`）
* **根因机制**：
  `ComputeWireBudgetForEncoderTarget` 已经把编码目标乘以 FEC、包头与重传因子得到 `wireBudget`；而 `VideoPacerLoop` 发包时又用 `pacingBitrateKbps * headroom`（`1.24x` 乃至初始 `1.35x`）去放行速率，实际突发发送速率超过预算 24%–35%。更糟的是，`cleanLanFastBurst` 对 `activePathRank >= 50`（含公网 IPv6 直连！）直接跳过包间平滑节拍，把整帧几十个分片瞬间一口气砸进路由器队列。

### 5. Catastrophic Mistake #5：`severeCollapse` 跌至 600–1200 kbps 马赛克 + 0.72 固定 CAS 锐化放大块效应
* **代码位置**：
  * [BoBoUdpTransport.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoUdpTransport.cs#L2314-L2332)
  * [d3d11_renderer.cpp](file:///e:/各类文件/DSH%20工作文件夹/双端远程/native/bobo-stream-player/src/d3d11_renderer.cpp#L964)
* **根因机制**：
  当队列膨胀把 RTT 推高到 `420 ms` 以上，`severeCollapse` 每 400ms 砍半一次，把 `2560×1440` 的码率一路砸到 **600–1200 kbps**（此时 `MaxQP` 已回落到 **51**）。如果用户此时仍在低比特率高分辨率下操作，画面只剩严重块状马赛克；同时客户端渲染器固定以 **`sharpness = 0.72f`** 对缩放画面做 FidelityFX CAS 边缘对比度锐化，把粗糙的 16×16 宏块边界和振铃伪影进一步锐化放大，主观观感极其糊且脏。若 UDP 因连续超时超过 `3.5s` 回落 TCP+TLS，控制与媒体在单条 TCP 流产生严重队头阻塞（HoL），RTT 更会恶化到数秒。

### 6. Catastrophic Mistake #6：拥塞控制闭环缺少“客户端实测接收吞吐”反馈
* **代码位置**：
  * [BoBoStreamClient.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoStreamClient.cs#L330-L354) 与 [BoBoStreamClient.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoStreamClient.cs#L3323-L3339)
* **根因机制**：
  客户端明明已经计算了真实收包速率 `ClientMeasuredRecvKbps`，但 UDP `Feedback` 报文（11 字节）只上传了丢包率、RTT 与抖动，没有回传真实交付吞吐 `measuredRecvKbps`。主机端在队列开始轻微增长时，根本不知道链路的真实物理瓶颈是 18 Mbps 还是 80 Mbps，只能靠反复“盲目降码 → 盲目 +30% 撞墙”来试探。

---

## 三、崩溃正反馈循环链路图

```text
Tailscale IPv6 (fd7a:115c:a1e0::/48) / 同城移动 IPv6 (RTT 8–22ms)
        │
        ▼ (被 IsPrivateLanIp & isDirectLowRttV6 误判为 Gigabit LAN / FastLink)
手选超清/原画或自动高档位 (autoBitrate=false 或 fastLink 无限速)
        │
        ▼ (PeakConstrainedVBR + MaxQP=20/27 + 4–8MiB VBV + 1.35x Pacer 无节拍突发)
向 20–35 Mbps 家宽/Wi-Fi 管道灌入 45–150 Mbps 突发码流
        │
        ▼
ISP OLT / 路由器浅队列瞬间打满 ──▶ Bufferbloat: RTT 飙升至 420ms–2000ms+ (不可用)
        │
        ▼ (触发 severeCollapse & 45% 降码阈值)
        ├──▶ 编码码率雪崩至 600–1200 kbps (2.5K/MaxQP=51 重度马赛克) + 0.72 CAS 放大块效应
        └──▶ RunEncodeLoop 触发 MFT 销毁重建 (1.2s 周期) ──▶ 强刷巨型 IDR 继续堵死队列
        │
        ▼ (队列短暂排空后)
手选 650ms +30% 暴力反冲 / 35% 高地板 (16–42 Mbps) ──▶ 再次撞墙，无限循环死锁
```

---

## 四、对标网易 UU 远程：同网络下如何同时做到“RTT 稳如局域网 + 高清/超清/原画清晰分明”？

在两台电脑完全相同的物理网络（中国移动 IPv6 / WLAN / Tailscale）下，网易 UU 远程（及其所代表的云游戏级 RTC + 桌面编码体系）之所以体验远好于 `v7.6.21`，核心在于把**“人眼感知到的画面清晰度”**与**“连续运动时的瞬时线速带宽上限”**彻底解耦：

1. **网络带宽物理第一原则（WebRTC GCC / BBR 思想）**：
   * 无论用户选择的是「自动」「超清」还是「原画」，**用户档位定义的是“空间分辨率 + 目标静态保真度 + 码率天花板”**，而不是无视物理链路容量的硬性灌包指标。
   * 通过 **GCC 早期延迟梯度（queueDelay >= 12–20 ms 即预警，绝不等到 180–420 ms）** + **客户端实测交付吞吐（`measuredRecvKbps`）** 实时锁死真实瓶颈带宽 `C`，将发送总预算钳位在 `0.85–0.90 × C` 以下。因为队列永远不积压，**RTT 始终贴近物理基线（10–25 ms）**。
2. **桌面编码的双态分离策略（Screen-Content Coding）**：
   * **动态大运动阶段（拖窗/滚动/游戏）**：使用严格低延迟 **CBR** + **极小 VBV 缓冲区（~70–100 ms，绝不给 4–8 MiB）**，放开动态 `MaxQP`（36–45）。哪怕 20 Mbps 链路上突然全屏滚动，编码器也能通过局部微抬单帧 QP 严格守住每帧字节预算，**宁可运动瞬间微降几毫秒纹理细节，绝不吐出 1 MB 大包炸毁路由队列**。
   * **静止/微动收敛阶段（办公/看代码/看网页）**：配合 **0 填充器剥离（Filler Stripping）** 与 **静止稳态补帧（Crisp-Settle：65/180 ms 无变化帧补编码）**，桌面画面 90% 的非变化区块码率接近于零；编码器只需几百 Kbps–数 Mbps 就能快速把画质量化参数收敛到各档位独占的 **`MinQP`**（例如：原画 `MinQP=3` 近乎无损文字、超清 `MinQP=11` 锐利、高清 `MinQP=20` 常规清晰）——因此 **即使在 15–25 Mbps 的广域网/移动网络上，「超清 2K」与「原画 1:1」的静止文字、图标锐度依然能清晰拉开决定性差距**。
3. **绝对禁止运行时因调节码率销毁重建编码器**：
   * 全程仅通过 `ICodecAPI::SetValue` 做亚毫秒级参数热更新（Bitrate / VBV / QP），彻底消除重开 MFT 导致的 1.2s IDR 关键帧洪峰。
4. **渲染增强必须与压缩质量联动（自适应 CAS）**：
   * 原生清晰流（原画/超清高码率）叠加轻量 CAS（`0.32–0.58`）提升文字对比度；高清低预算模式不强加高锐化；弱网码率被压低（`<3.5 Mbps`）时自动把 CAS 降为 0，杜绝将编码块边缘锐化成脏糊锯齿。

---

## 五、v7.6.22 根治方案与验证规范

### 核心改动清单
| 模块 | 关键改动 | 预期收益 |
| :--- | :--- | :--- |
| **内网/跨网路由识别** | 1. [BoBoProtocol.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoProtocol.cs) 显式将 Tailscale `fd7a:115c:a1e0::/48` 排除出 `IsPrivateLanIp`；<br>2. [BoBoHostServer.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoHostServer.cs) 删除 `isDirectLowRttV6` 与 `rank>=50` 自动升 LAN 逻辑，仅真实同网段物理内网/回环记为 LAN；<br>3. [MainForm.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/MainForm.cs) 非同网段物理 LAN 统一使用受控跨网策略。 | 彻底杜绝 Tailscale 与家宽公网 IPv6 被当作千兆内网无脑灌包 |
| **接收吞吐闭环 + GCC 早期防膨胀** | 1. [BoBoStreamClient.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoStreamClient.cs) 将 `ClientMeasuredRecvKbps` 窗口缩短至 `0.20s`，扩展 15 字节 UDP `Feedback`（及 TCP `TELEMETRY`）向被控端实时回传 `recvKbps`；<br>2. [BoBoUdpTransport.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoUdpTransport.cs) 在队列延迟 `>= 12–18 ms` 或出现延迟递增趋势时即按 `~0.88 × measuredRecvKbps` 温和封顶并保持 4s 稳定窗口（固定档位与自动档位均受真实链路物理容量约束，不再锁死脱离实际带宽的高地板），仅 `<= 1800 kbps` 时才降帧保连。 | 将端到端排队 RTT 锁定在基线 +15 ms 内，即使在 20 Mbps 上行链路手选原画 144Hz 也不会触发 420 ms+ 崩盘 |
| **Pacer 平滑与非内网慢启动** | [BoBoUdpTransport.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoUdpTransport.cs) & [BoBoHostServer.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoHostServer.cs)：`pacerDrainMargin` 与 `PacingHeadroomFactor` 回调至 `1.04–1.12` 避免双重超发；`cleanLanFastBurst` 严格限 `rank >= 60`（真实物理 LAN）；非物理 LAN 启用 `1200 ms` 起流三级软爬坡（12M/18M/24M）+ 16 KB 突发上限。 | 消除第 0 帧 IDR 及早期分片微突发打穿家宽浅队列 |
| **零重开 CBR 编码器与自适应 CAS** | 1. [mf_encoder.cpp](file:///e:/各类文件/DSH%20工作文件夹/双端远程/native/bobo-core/src/mf_encoder.cpp)：全面优先严控型 **CBR** + **极浅 VBV（<=1–1.5 MiB）** + 静态清晰度 `MinQP(3/11/20/22)` 与动态防爆 `MaxQP(34..45)` 解耦 + 实时快速档 `QualityVsSpeed(18–32)`；<br>2. [bobo_core.cpp](file:///e:/各类文件/DSH%20工作文件夹/双端远程/native/bobo-core/src/bobo_core.cpp)：删除 ABR 降/升码时 `forceReopen` 重建 MFT，刷新率切换优先免重启黑屏；<br>3. [d3d11_renderer.cpp](file:///e:/各类文件/DSH%20工作文件夹/双端远程/native/bobo-stream-player/src/d3d11_renderer.cpp) & [NativeStreamForm.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/NativeStreamForm.cs)：新增 `BoBoClient_SetSharpness` 分档联动（高清 0 / 超清 32 / 原画 58，低码率自动归 0），并加装客户端失控 RTT 兜底保护。 | 消除 1.2s IDR 风暴、降低运动帧滞后、让高清/超清/原画各档在任意带宽下保持锐利不糊 |

> **双端升级说明**：画面采集、硬件编码调优、ABR 拥塞控制与 UDP Pacer 全部运行在**被控端（Host）**，而接收速率统计 `recvKbps` 回传、自适应 CAS 锐化与客户端兜底保护运行在**主控端（Client）**。因此需在主控与被控**双机同步更新至 `v7.6.22`** 以获得完整的 RTT 稳定与清晰度阶梯体验。

### 自检与压测验收标准
1. **20 Mbps 瓶颈链路离散队列仿真自检**（[SelfTest.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/SelfTest.cs)）：在 `14 ms` 基础 RTT + `20,000 kbps` 瓶颈上传链路模型下，分别模拟 `自动超清 32M`、`手动超清 45M`、`手动原画 90M @ 144Hz` 运行 18 秒（90 × 200ms），要求稳态 RTT 全程 **`< 38 ms`**（零 100ms+/420ms+ 崩盘）、码率收敛于 **`[14500, 19800] kbps`** 清晰区间、帧率全程保持 **`144 Hz`** 不丢帧；
2. **原生 C++ 编解码与渲染自检**（[bobo_core.cpp](file:///e:/各类文件/DSH%20工作文件夹/双端远程/native/bobo-core/src/bobo_core.cpp)）：在 RX 6750 GRE 实机验证 `MfH264Encoder` 热调 `45M -> 16M -> 6M -> 38M` 零重建成功，验证 `D3D11Renderer` 在锐度 `0 / 32 / 58` 切换及实际渲染上屏全部通过。

---

## 六、v7.6.23 社区深度调研对比、跨网弱网根治与主机生命周期闭环

### 实测场景补充与社区架构对标

在「主机中国移动无线/IPv6 ↔ 笔记本校园网」跨运营商实测中，我们观测到一个典型对比现象：**网易 UU 远程**在“原画质 + 高帧率”下仅出现轻微卡顿并在右上角弹出“网络情况较差 · 建议降质”，画面依然可用；而 `v7.6.22` 下鼠标点击反馈能送达，视频却长期停留在 **“既模糊又卡死”** 的状态，同时**主机并未打开桌面客户端窗口，却依然被远程连上了**。

结合开源桌面远控 **CrossDesk / MiniRTC**、**WebRTC (`VideoStreamEncoder` / `FrameDropper` / `maintain-resolution`)**、**Parsec / Sunshine + Moonlight / RustDesk** 以及商业实时串流架构的设计对比，定位出深藏在 `v7.6.22` 之外的五大根因并给出 `v7.6.23` 根治方案：

| 维度 | CrossDesk / WebRTC / Parsec / UU 实践 | `v7.6.22` 实际缺陷 | `v7.6.23` 根治改造 |
| :--- | :--- | :--- | :--- |
| **背压丢帧时机（核心！）** | WebRTC `FrameDropper` 与 MiniRTC 均在**送入编码器之前**按在途预算跳过采集帧，绝不破坏已编码参考链 | [BoBoHostServer.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoHostServer.cs) 在**编码后**因 `videoQueue` 超过 `75ms / 10帧`（TCP `depth > 6..10`）直接清空队列并拉高 `dropUntilKeyframe` + 强制刷 IDR；低带宽下 Pacer 发送一帧 2K IDR 需 250–500ms，必然每 75ms 触发溢出 ──▶ 形成**“1 FPS 模糊 IDR 无限循环”**，而高频 `Input` 独立通道绕过 `videoQueue` 所以点击仍有响应 | 新增 `BoBoHost_SetTransportBacklogMs` 与 `OpSetTransportBacklogMs`：Pacer/TCP 实时把在途发送积压回传给 `RunCaptureWorkerLoop`，**`>= 55 ms` 时直接在 `CaptureFrame` 前跳过采集（并靠 `deferredMotionPending` 在队列排空后补发终帧），完整保护 H.264 参考链**；同时把 Pacer 关键帧超时宽限改为按码率动态计算（`450–1200 ms`） |
| **低码率清晰度与 VBV 下限** | 桌面屏幕流优先保证静帧可读与最低单帧比特预算（WebRTC `maintain-resolution` + 合适 VBV 避免 CBR 慌张压码） | [mf_encoder.cpp](file:///e:/各类文件/DSH%20工作文件夹/双端远程/native/bobo-core/src/mf_encoder.cpp) 在 `< 8 Mbps` 时把 `vbvBytes` 压到仅 **`32 KB`**（小于单帧 2K IDR）；同时 ABR 直到 `1800 kbps` 才降帧，导致 `3 Mbps` 下 144Hz 每帧仅 ~2.6 KB 彻底糊屏 | `ApplyRateControlBufferAndQp` 引入**分辨率感知 VBV 下限**（`>= 2M` 像素保底 `192 KB`、`128–384 KB`）；[BoBoUdpTransport.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoUdpTransport.cs) 在真实带宽瓶颈（`bottleneckCeilingKbps > 0` 或 `Overuse`）下启用**清晰度优先平滑降帧梯**（`<14M -> 90Hz`、`<7.5M -> 60Hz`、`<4M -> 30Hz`），保住单帧清晰度 |
| **跨网丢包、NACK 与 DERP 阻塞** | CrossDesk/MiniRTC 与 Parsec 按跨网 RTT 留足乱序/重传窗口，并防止中继/代理阻塞读取线程 | Clean 65–119ms 跨网无丢包即切换 `G=3` 浪费 33% 带宽；接收端 `maxAhead` 仅 `24` 帧（144Hz 下仅 166ms），`RTT > 260ms` 禁用 P 帧 NACK；`BoBoTsNet` Host UDP 出站直写无队列超时的 DERP 通道；客户端 `RTT >= 260ms` 每 4 秒强发 `RECONFIGURE` 再触发一轮全屏 IDR | 干净 65–119ms WAN 保持 `G=5`（省 +13% 视频码率）；重传缓存扩至 `64 帧 / 16 MiB`，`maxAhead` 放至 `48` 帧、NACK 上限 `450–550 ms`、`nackGraceMs` 扩至 `520 ms`；[main.go](file:///e:/各类文件/DSH%20工作文件夹/双端远程/native/bobo-tsnet/main.go) Host UDP 出站加入 `192` 槽有界队列 + `200 ms` 写超时，Client 桥接扩容 `128` 槽；客户端取消 260ms 重配，改用 `650ms / 6s` 仅针对未升级旧端兜底 |
| **弱网交互提示（学习 UU）** | UU 远程右上角轻量提示网络较差并建议一键降质，减少用户茫然感 | 仅顶部胶囊静态显示高 RTT 或 6.5s 完全断画才报警，缺乏“可主动一键降质”的非侵入入口 | [NativeStreamForm.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/NativeStreamForm.cs) 新增 `WeakNetworkAdvisoryEvaluator` 与右上角**非抢焦点 `WeakNetworkBanner`**：持续 3s 高延迟/高丢包/实测带宽不足时弹出提醒与 **`一键降质`** 按钮（按实测吞吐智能切至 `1080p60` 或 `720p30` 自动防膨胀），链路恢复 4s 后自动收起 |
| **客户端关闭/未开与后台被控边界** | 明确区分“仅软件打开可被控”与“无人值守后台服务/托盘常驻” | [MainForm.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/MainForm.cs) `OnFormClosing` 因 `privacyConfig.AutoOnRemote` 自动将关闭 `×` 劫持为隐藏到托盘，导致用户在未感知的情况下 `BoBoHostServer + BoBoTsNet` 持续静音监听接收连接 | 移除 `AutoOnRemote` 对关闭按钮的劫持；新增 **`allowBackgroundIncoming`（「后台无人值守被控」，默认关闭）** 与 [BoBoHostServer.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoHostServer.cs) `BackgroundIncomingBlocked`，窗口关闭或隐入托盘时自动拒收新连入（返回 `HOST_CLIENT_CLOSED`）直到用户打开主界面或显式开启无人值守 |

---

## 七、v7.6.24 代理劫持 DERP 根治、静态桌面 2M 自锁消除与 2.5% 丢包高抖动抗坍缩

### 实机网络与日志实测证据

针对用户“**双端开启代理后宽带明明充裕却长期显示带宽受限 ~2M，而同条件下 UU 远程虽呈现 30–500 ms 延迟波动与 ~2.5% 丢包仍可正常流畅使用**”的实测反馈，在本机实时抓测验证：
- **系统服务 `tailscaled`（运行于 `SYSTEM` 账户，不受当前用户系统代理影响）**：直连对端笔记本 **`laptop-sujsm9s5` (`100.83.253.84`) 仅 `27 ms` P2P 直连**（`123.112.11.127:16289`）；`netcheck` 同时测得本机中国移动侧为 **Symmetric NAT (`MappingVariesByDestIP: true`)**。
- **内置用户态 `BoBoTsNet`（运行于当前用户会话）**：命中本机 `FlClash` 系统代理（`ProxyEnable=1`, `ProxyServer=127.0.0.1:7890`, `HTTPS_PROXY=http://127.0.0.1:7890` 且未绕过 `*.tailscale.com`），`tailscale.com/feature/useproxy` 无条件将所有 DERP 中继 HTTPS 流量送入代理节点，导致内置节点 `bobo-laptop-sujsm9s5` 绕行德国 **`DERP(nue)`（实测延迟高达 `2.126 s`）**。

### 叠加算法锁死根因与 `v7.6.24` 修复清单

| 问题维度 | 此前代码缺陷 | `v7.6.24` 根治改动 |
| :--- | :--- | :--- |
| **系统代理劫持 `BoBoTsNet` DERP 与虚网干扰** | [BoBoEmbeddedTailnet.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoEmbeddedTailnet.cs) 拉起子进程时保留 `useproxy`，所有 DERP 与 IP 探针强制穿过 `127.0.0.1:7890` 代理节点；[BoBoProtocol.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoProtocol.cs) / [BoBoNatTraversal.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoNatTraversal.cs) 未过滤 `Clash/Mihomo/FlClash/Sing-box/aTrust` TUN 与 Fake-IP `198.18.0.0/15`；[BoBoStreamClient.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoStreamClient.cs) 把系统 Tailscale `100.64/10` 标成 Rank `50` 直连 | 1. [BoBoEmbeddedTailnet.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoEmbeddedTailnet.cs) 传入 `TS_DISABLE_FEATURE=useproxy`；<br>2. [main.go](file:///e:/各类文件/DSH%20工作文件夹/双端远程/native/bobo-tsnet/main.go) 注册分流策略 `boboSmartProxyFromEnv`：**仅 `controlplane.tailscale.com / login.tailscale.com / log.tailscale.io` 按需走代理，所有 DERP 中继、IPv6/IPv4 直连节点与 `.ts.net` 一律直通绕过代理**；<br>3. 过滤 Clash/Mihomo/FlClash/aTrust 等 TUN 网卡与 `198.18.0.0/15` Fake-IP，将未确认 `100.64/10` Tailnet IP 降为 Rank `30` (`KindTsNet`) 保证 IPv6/STUN 真直连优先胜出 |
| **静态桌面 `recvKbps≈2M` 误锁成“带宽受限”** | [BoBoUdpTransport.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoUdpTransport.cs) 只看接收速率 `smoothedRecvKbps`（静态画面 H.264/HEVC 本身只发 `1.5–2.2 Mbps`），不对照宿主真实发码 `actualSendKbps`，导致一次毛刺后把 `bottleneckCeilingKbps` 永久焊死在 `~2.0M`；[NativeStreamForm.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/NativeStreamForm.cs) 同步误弹出“链路带宽约 2.0M” | 1. [BoBoHostServer.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoHostServer.cs) 在 UDP (`HostUdpSession.GetRecentSendKbps`) 与 TCP `TELEMETRY` 采样 `200ms` 真实发送速率传入 `OnTelemetry(..., actualSendKbps, ...)`；<br>2. 引入 `appLimited = (smoothedSendKbps < currentBitrateKbps * 0.62)` 与 `deliveryGap` 对照：静态桌面应用受限时绝不触发 `receiverBacklogged` 或锁死 `bottleneckCeilingKbps`，并在队列排空时自动清除陈旧 `bottleneckCeilingKbps`；<br>3. `WeakNetworkAdvisoryEvaluator` 结合 `BandwidthLimited / EncoderBitrateKbps / RTT / Loss` 再判定饥饿，彻底消除静态画面误报警 |
| **~2.5% 随机丢包与单次 30–500 ms 毛刺锁死 2M 兼 NACK 错配** | `1.5%` 丢包就触发 `earlyQueueOveruse`、单帧 `>= 420 ms` 毛刺触发 `severeCollapse`（×0.55）；回升门限要求 `loss < 0.5%` 且 `queueDelay < 6 ms` 兼 `bottleneckCeiling` 仅 +5%，导致 `2.5%` 随机丢包环境下永远爬不出 2M；[BoBoHostServer.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoHostServer.cs) NACK 在 `280 ms` 熔断早于客户端 `450/550 ms` | 1. 单次孤立 `>= 420 ms` 毛刺不再直接腰斩码率（需 `smoothedRttMs >= 420 && rttMs >= 420` 或连续两次严重拥塞或超高丢包才触发 `severeCollapse`）；<br>2. 把 `~2.5%` 随机无线丢包交由 FEC+NACK 消化：`Overuse` 门限上调至 `>= 5.5%`（持续均值 `>= 5.0%` 或 `>= 3.0%` 伴随 `>= 32 ms` 排队）；<br>3. 放宽回升与上限探测至 `smoothedLossPct < 3.5% / rttJitterMs < 65–85 ms`，且 `< 12M` 排空区间以 `+22%`（`900–2000 kbps/步`）快速爬升；<br>4. 主机 NACK 熔断与客户端对齐至 `550 ms / 22% loss` |

---

## 八、v7.6.25 独立审核四项收口（重复尖峰、系统 Tailscale 收包、240fps NACK 缓存与真实发速）

针对 `v7.6.24` 独立代码审核暴露的 4 个回归与边缘漏洞（2×P1 + 2×P2），在 `v7.6.25` 一次性收口：

| 审核项 | 实证问题与根因 | `v7.6.25` 精准修复 |
| :--- | :--- | :--- |
| **[P1] 重复孤立 `480 ms` 尖峰拉垮码率** | 在 54 秒内每 3s 出现一次单点 `480 ms` 尖峰时，`smoothedRttMs` 瞬时跃升至 `190.75 ms`（`queueDelay = 160 ms >= 110 ms`），触发 `BoBoAdaptiveBitrateController` 降码 `-20%` 并锁顶 `3.0s`，导致 45M/144Hz 一路跌到 `2.73 Mbps / 30 Hz` | `BoBoUdpTransport.cs` 引入 **3 点中值滤波 `Median3(rttWin0, rttWin1, rttWin2)`** 喂入 `smoothedRttMs` 兼对 `rttJitterMs` 单次跳变做 `120 ms` 封顶，并要求存在 `deliveryGap` 才由 `Overuse` 锁顶 `bottleneckCeilingKbps`，孤立尖峰不再触发减码与 3s 锁顶；连续排队 `>= 2` 拍仍正常瞬时响应 |
| **[P1] 系统 Tailscale UDP 收包被回环过滤丢弃** | `v7.6.24` 把系统 Tailscale `100.64/10` 候选标成 `KindTsNet`，但接收过滤对所有 `KindTsNet` 强制要求源地址为 `127.0.0.1` 回环，导致系统 Tailscale UDP 握手后丢弃对端发来的 `VideoShard` 并退回 TCP | `BoBoNatTraversal.cs` 新增专用候选类型 **`KindTailscale`（Rank `30`，低于 STUN/IPv6/LAN、高于 Relay/`KindTsNet`）**；`BoBoStreamClient.cs` 改为校验 `IsPacketFromActiveUdpPath`（仅本机回环桥接 `KindTsNet + Loopback` 限回环源，系统 Tailscale 正常放行对端 `100.x` IP） |
| **[P2] 240 fps 下 64 帧重传缓存短于 550 ms** | 主机 NACK 放宽至 `550 ms`，但 `BoBoUdpRetransmitCache` 上限仍为 `64 帧`（`240 fps` 仅留存 `267 ms`），NACK 到达时帧已被淘汰 | 将 `BoBoUdpRetransmitCache` 扩容至 **`160 帧 / 24 MiB`**（`240 fps` 覆盖 `667 ms`、`144 fps` 超 `1.1 s`），完整匹配 `550 ms` 跨网 NACK 周期 |
| **[P2] 静态高 RTT 误报“带宽约 2M”兼 TCP 发速虚高** | ① 静态桌面（发 `2.1M` / 收 `2.0M`）当 `RTT >= 110 ms` 时仍满足 `starved` 条件误报带宽受限；② TCP 路径在 `Enqueue` 时即累加 `tcpSentMediaBytesTotal`，阻塞时会高估真实发送速率 | ① `WeakNetworkAdvisoryEvaluator` 新增 `appQuiet` 判定，发收基本一致的应用限速静帧永不触发带宽饥饿提示（高 RTT 时仅客观提示波动 RTT）；② `BoBoHostServer.cs` 改为在 `DrainSendQueueAsync` 中 `WriteFrameAsync` 真正完成后通过 `OnFrameWritten` 累加 `tcpSentMediaBytesTotal` |

---

## 九、v7.6.26 产品与全端审核收口（临时信任隔离、诚实就绪态、实测质量选路、移动端恢复与发文件）

针对 `v7.6.25` 全面产品与架构审核（1×P0 + 3×P1 + 2×P2），在 `v7.6.26` 同步落地以下收口：

| 审核项 | 问题根因 | `v7.6.26` 落地修复 |
| :--- | :--- | :--- |
| **[P0] 临时配对码写入长期信任 + 默认开放文件权限** | `BoBoHostServer.cs` 配对成功后一律调用 `AuthorizeOrUpdatePeer` 落盘持久化，`MainForm.cs` 默认 `allowRemoteFileRead/Write = true`；且 `FILE_LIST_REQ` / `FILE_PULL_REQ` 缺少认证前置校验 | ① 新增「仅允许本次（不记住设备）」与「记住此设备」显式选项（默认临时会话，采用进程内 `EphemeralPeerGrant` 不落盘，正常断开即撤权、意外掉网保 60s 重连宽限）；② 新安装默认关闭远程文件读写，临时会话默认禁用文件访问，需勾选「允许本次传文件」或经被控端独立确认弹窗放行；③ 补齐 `FILE_LIST_REQ`/`FILE_PULL_REQ` 认证拦截，并在 Android/Apple 客户端镜像内存级临时信任 |
| **[P1] 设备绿标「在线」但 BoBo 未就绪** | Windows 将 Tailscale 在线直接标为绿色 `Online`，点入后才逐一探测失败 | `DevicePresenceState` 细分为 `可远控` / `设备在线，远控未就绪` / `待验证` / `离线`；Tailscale 在线节点先标 `待验证` 并异步探测 BoBo 端口就绪态；失败文案按【请在被控端操作】/【请检查双端跨网通道】明确分端指引，并新增「复制并分享」完整邀请口令一键粘贴解析 |
| **[P1] 高优先级线路单包抢占更稳线路 + 持续抖动不退避** | `BoBoHostServer` 收到高 `Rank` `Hello` 立即切走 `remoteEp` 且拒绝切回低 `Rank`；客户端仅在 4.8s 完全断包后回退 TCP | 新增 `BoBoUdpPathQualitySelector` 与 `BO74` `ProbeOnly (0x02)` / `ExplicitSwitch (0x04)` 标志：多拍对比 RTT、抖动、探针丢包与真实视频成帧/残帧丢弃率，支持双向质量切路；在持续高丢包/高抖动或残帧停滞时自动切换健康备选路或优雅回退可靠 TCP+TLS（静态桌面 0 残帧不误触发） |
| **[P1] 切换网络打断 Android / iOS / macOS 会话** | 非 Windows 端未处理 `SESSION_ENDED` 且断线直接关闭会话 | 三端均接入 `SESSION_ENDED` 与 `isRetriableReconnectError`，实现与 Windows 一致的多轮退避自动重连（保留画质/屏幕/输入设置、重置解码器并等待真实首帧上屏、对方主动断开或撤权立即止损） |
| **[P2] 移动端/macOS 缺发文件入口 & README Go 版本偏差** | Android/Apple 已有 `sendFile` 协议但无界面入口；README 写 Go `1.26+` 与 `go.mod` 的 `1.27.4` 不符 | 在 Android/iOS/macOS 串流控制中心正式开放「发送文件」入口；修正中英文 README 为 `Go 1.27.4+`。（注：真彩 `4:4:4` 涉及跨厂商硬编/移动端硬解兼容性，需独立真机编解码验证后再单独立项，不盲改现有稳定的 NV12 + GPU CAS 管线。） |

---

## 十、v7.6.27 复审六项收口（在途文件即时撤权、全端临时被控、选路断流计时隔离、Apple 防串轮重连与多地址邀请）

针对 `v7.6.26` 复审暴露的 6 项边缘缺口（1×P0 + 4×P1 + 1×P2），在 `v7.6.27` 一次性收口：

| 复审项 | 实证根因 | `v7.6.27` 精准修复 |
| :--- | :--- | :--- |
| **[P0] 结束临时协助后，已在另一条连接开始的文件传输可能继续完成** | `BoBoHostServer.cs` 撤权时仅从 `ephemeralGrants` 移除键，正在进行的写/读连接仍持有旧 `ephemGrant` 对象且 `AllowFileAccess` 保持 `true` | `EphemeralPeerGrant` 新增 `Revoked` 标志与 `GrantCts` 取消令牌；`FILE_OFFER` 写入与 `FILE_PULL_REQ` 读取全部关联 `GrantCts.Token` 并在每个分片/校验/落盘前检查 `IsFileAccessActive()`；会话断开、主机主动断开/接管或撤权时立即取消在途传输并删除半成品 `.part` 文件 |
| **[P1] 「仅允许本次」未覆盖 Android / macOS / iOS 被控端** | Android `BoBoHostServer.kt` 与 Apple `BoBoHostServer.swift` 配对成功后仍无条件落盘 `authorizeOrUpdatePeer` | 三端宿主同步默认 `persistTrust = false, allowFileAccess = false`（进程内 `EphemeralPeerGrant` 不落盘），在 Android/macOS/iOS 被控卡片提供「仅允许本次 / 记住此设备」与「允许本次传文件」开关，并在会话结束时连同在途文件连接一并撤权关闭 |
| **[P1] 备用线路 `ProbeOnly` 回包刷新当前视频线路 4.8s 断流计时** | `BoBoStreamClient.cs` 收到任意 `HelloAck` 即无条件更新共享 `lastUdpRxTicks`，导致主路断流被备用探针掩盖 | `UdpProbeCandidate` 独立记录各自 `LastRxTicks`，`lastUdpRxTicks` 仅由当前活跃路径数据包/激活切换刷新（`ShouldRefreshActiveUdpSilenceTimer`），确保主路断流准时触发 4.8s 退避 |
| **[P1] iOS / macOS 重连轮次 10s 计时器串轮** | 提前失败的轮次未取消其 10s 超时 `Task`，旧计时器到点后误判新一轮超时 | 在 `BoBoAppleCore` 新增 `@MainActor BoBoReconnectAttemptGate`，统一管理每轮 `attemptId` 与可取消 `timeoutTask`，单测验证第 1 轮早退的计时器绝不会干扰第 2 轮 |
| **[P1] 移动端/macOS 粘贴完整邀请只尝试主地址** | Android/Apple 仅提取 `连接地址：` 忽略 `备用地址：` 与 `bobo://` `alt` 参数 | Android (`BoBoProtocol.kt` / `MainActivity.kt`) 与 Apple (`BoBoProtocol.swift` / `BoBoRemoteiOSApp.swift` / `BoBoRemoteMacApp.swift`) 均解析主地址 + 全部备用地址（兼容逗号/空格与 `bobo://` URI）并按顺序自动探测回退 |
| **[P2] 发送端 15s 超时短于被控端 30s 临时文件确认弹窗** | Windows/Android/Apple 发文件在等待 `FILE_ACCEPT` 时超时为 12–15s，短于主机 30s 弹窗预算 | 三端发送侧在 `FILE_OFFER` / `FILE_LIST_REQ` 等待响应阶段统一延长至 `40s`（握手建连仍保持 12–15s 紧超时） |
