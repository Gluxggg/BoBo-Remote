# BoBo Remote 中继网络与统一网络智能调度层（Network Intelligence Layer）架构文档

本文档基于 BoBo Remote 当前源码，完整梳理 **设备发现 → Happy Eyeballs 竞速建连 → NAT 穿透打洞 → P2P/中继竞争 → BWE v9 拥塞控制 → TCP 回退 / V8 热迁移 / 多节点断线自愈** 的端到端时序链路，并与网易 UU 远程的厂商托管模式做逐层技术对照，同时列出已落地与验证的三阶段架构升级。

---

## 一、BoBo Remote 完整网络连接时序图（源码级）

```mermaid
sequenceDiagram
    autonumber
    participant H as 被控端 BoBoHostServer
    participant R1 as 中继节点 A (bobo-relay)
    participant R2 as 中继节点 B (bobo-relay)
    participant C as 主控端 BoBoStreamClient / MainForm
    participant NIL as Network Intelligence Layer

    rect rgb(235, 245, 255)
        Note over H,R2: 阶段 A · 多节点并发注册 & 目录发现（零串行阻塞）
        H->>R1: STUN RFC5389 双栈探测（缓存映射地址 stunEndpoints）
        par 独立节点并发 Worker（非串行）
            H->>R1: POST /v8/register (9位码, nodeId, certFP, LAN/IPv6 + stunEndpoints)
            H->>R1: GET /v8/poll?waitMs=2000 (长轮询实时唤醒)
        and
            H->>R2: POST /v8/register (同身份多节点热备)
            H->>R2: GET /v8/poll?waitMs=2000 (独立故障熔断)
        end
        C->>R1: GET /v8/nodes（可选：种子节点/目录 URL 自动发现集群节点）
        R1-->>C: 返回多区域/ISP 中继列表（含 udpPort/stunPort/region/isp/weight）
    end

    rect rgb(238, 250, 240)
        Note over C,R2: 阶段 B · 真实 UDP+TCP+负载探测 & Happy Eyeballs 竞速建连
        par 并发中继体检 (BoBoRelayScheduler)
            C->>R1: TCP Connect RTT + GET /bobo-relay/health + 3x BOPQ UDP 质量探测
            R1-->>C: TCP RTT + CPU/Session/V8 UDP容量/丢包 + BOPQ Echo (UDP RTT/抖动/丢包)
        and
            C->>R2: TCP Connect RTT + GET /bobo-relay/health + 3x BOPQ UDP 质量探测
            R2-->>C: TCP RTT + 负载 + BOPQ Echo
        end
        C->>NIL: 发起连接（9位码 / IP / Tailnet / 邀请口令）
        NIL->>R1: 并发 V8 Resolve 竞速（跳过熔断节点）
        NIL->>R2: 并发 V8 Resolve 竞速
        R1-->>NIL: 返回 certThumbprint + LAN/IPv6/STUN 候选 + 端口
        par Happy Eyeballs 分级错峰竞速 (RaceEndpointsAsync)
            Note right of NIL: t=0ms LAN / 历史优选路径
            C->>H: ProbeHost (LAN / IPv6 直连 TCP+TLS 1.2 + TOFU 指纹锁定)
        and
            Note right of NIL: t+180ms Tailnet (系统/内置 tsnet)
            C->>H: ProbeHost (Tailnet)
        and
            Note right of NIL: t+320ms 最优健康 V8 中继节点
            C->>R1: POST /v8/pair-session (携带 controllerEndpoints 预打洞候选)
            R1-->>H: 瞬时唤醒 /v8/poll（<10ms 交付 sessionToken + client 候选）
            par 双端拼接 BOBOR8 加密房间
                H->>R1: TCP "BOBOR8\r\n" + {"token", "role":"host"}
                C->>R1: TCP "BOBOR8\r\n" + {"token", "role":"client"}
            end
            R1-->>H: "OK\n"（盲转发，中继零明文权限）
            R1-->>C: "OK\n"
        end
        NIL-->>C: 最快通过证书指纹核验的路径胜出（立即取消败方探测）
    end

    rect rgb(255, 248, 232)
        Note over H,C: 阶段 C · TLS 1.2 双向认证 & NAT 穿透 + P2P/中继竞争
        C->>H: TLS 1.2 + HELLO + AUTH_PROOF (RSA 挑战签名) + START_STREAM (含本地 UDP 候选)
        H-->>C: STREAM_STARTED (udpSessionId, AES-128-GCM 密钥, Host 候选)
        H->>R1: 立即发 2x BOP8 21B 头注册 Host UDP 房间映射
        par 双端并发 NAT 穿透
            H->>R1: STUN 双栈 + UPnP/NAT-PMP 端口租约 → UDP_CANDIDATES
            C->>R1: STUN 双栈 + UPnP/NAT-PMP 端口租约 → UDP_CANDIDATES
            H->>C: BOP7 无状态打洞包 + 对称 NAT 端口预测扩散
            C->>H: BO74 Hello 探测（LAN / IPv6 / STUN / Tailnet / BOP8 Relay 全候选竞争）
        end
        H-->>C: BO74 HelloAck (ProbeOnly 非侵入测速 vs ExplicitSwitch 显式切流)
        C->>NIL: BoBoUdpPathQualitySelector 持续评估 RTT/抖动/丢包/残帧停滞
        alt 直连 P2P 持续优于中继（满足滞后阈值与停留时间）
            C->>H: BO74 Hello (ForceSelect | ExplicitSwitch) 切换至直连 UDP
            H->>H: BoBoBweV9Controller.OnPathSwitched() 重置 RTT/OWD 基线
        else 直连恶化但中继健康
            C->>H: BO74 Hello (ExplicitSwitch) 切回健康中继 / Tailnet UDP
            H->>H: BoBoBweV9Controller.OnPathSwitched() 重新锚定基线
        end
    end

    rect rgb(248, 240, 255)
        Note over H,C: 阶段 D · 实时媒体传输（BWE v9 + RS-FEC + NACK）
        H->>C: AES-128-GCM 加密 UDP 视频分片 + GF(2^8) 系统 RS-FEC 冗余片
        C->>H: 缺失分片快速 NACK 重传请求（高 RTT/高丢包熔断保护）
        C->>H: 每 200ms Feedback (RTT, 抖动, 丢包, 接收码率, 正向 OWD 队列 & 斜率, 最大突发丢包簇)
        H->>H: BoBo-BWE v9 三层解耦决策（Startup/Drain/Cruise/ProbeBw/ProbeRtt/Recover）
        H->>H: 动态求解 编码净码率 + RS-FEC (k,m) + Pacer + FPS
    end

    rect rgb(255, 238, 238)
        Note over H,C: 阶段 E · 弱网兜底、Make-Before-Break V8 热迁移与多节点断线自愈
        alt UDP 被企业/校园网阻断（首包未通 >=1.8s）或持续严重丢包/帧停滞
            C->>H: 控制面发送 TRANSPORT_FALLBACK
            H->>C: 瞬时切至可靠 TCP+TLS 传输 + 立即补发 IDR 关键帧
            Note over C: 后台低频探测 UDP，网络恢复后自动无感升回 UDP
        end
        alt 当前中继节点过载 / 维护 / BOPQ UDP 恶化 / 断连
            C->>NIL: 触发中继健康重评（结合服务端负载 + 真实客户端 UDP 丢包/抖动）
            NIL->>R2: Make-Before-Break 预检（V8 房间或直连 ProbeHost + 指纹锁）
            Note over C: 确认节点 B 可达且通过身份校验后才切换，避免无谓黑屏
            C->>R2: 切换至节点 B（含完整 v8RelayBaseUrl 更新与失败回滚保护）
        end
        alt 当前中继彻底宕机导致会话中断
            C->>NIL: Multi-Relay Auto-Reconnect（自动遍历 RelayStore 全部健康节点）
            C->>R2: 自动在节点 B 重新 V8 Resolve / Pair 并锁定原 Host 指纹恢复画面
        end
    end
```

---

## 二、BoBo Remote vs 网易 UU 远程 架构逐层对照

| 架构层次 | 网易 UU 远程（厂商托管模式） | BoBo Remote（本次升级后架构） | 真实状态对比 |
| :--- | :--- | :--- | :--- |
| **控制与发现平面** | 网易云端账号体系、设备在线态、全局信令 | 去中心化 9 位设备码 + RSA-2048 证书指纹 TOFU + **多节点并发 V8 信令 + `/v8/nodes` 目录自动发现** | 协议解耦、无强制账号与云端明文权限；发现与多节点容灾能力已对齐 |
| **建连竞速策略** | 自动并行尝试直连与优化中继，用户零配置 | **Happy Eyeballs 分级错峰竞速**（LAN → Direct IPv6/v4 → Tailnet → V8 中继并发竞速 + 节点历史记忆） | 从旧版 10~25s 串行瀑布超时压缩至 **< 0.5~1.5s** |
| **NAT 穿透与选路** | 自动打洞优先 P2P，失败切优化中继 | 双栈 STUN + UPnP/NAT-PMP + BOP7 无状态打洞 + 对称 NAT 端口预测 + **V8 信令前置候选交换** + `BoBoUdpPathQualitySelector` 双向质量切路 | 具备完整多路径双向质量竞争（升优/降级/防盲目抢占） |
| **中继探测与调度** | 厂商全球多线节点 + 内部调度 | **TCP RTT + HTTP 负载 + `BOPQ` 真实 UDP 质量探测（UDP 可达/RTT/抖动/丢包）** + V8 UDP 房间真实容量计数 + 动态准入控制 | 彻底解决“TCP 通但 UDP 被限/丢包”的盲选问题 |
| **媒体传输与弱网恢复** | 私有传输 + 自动降码率（高阶会员 4K/144/500M） | AES-128-GCM UDP + GF(2⁸) RS-FEC + NACK + **BoBo-BWE v9 三层解耦 + 切路自动重锚定** + 快速 UDP 阻断识别与 TCP+TLS 无缝回退 | 弱网核心传输与恢复机制已完备且全部开源可实测 |
| **故障热迁移与自愈** | 厂商骨干网自动容灾 | **Make-Before-Break V8/中继热迁移** + **多节点自动断线重连（跳过宕机节点）** + 完整回滚保护 | 修复了旧版 V8 动态房间无法迁移和断线死磕坏节点的致命短板 |
| **基础设施运营** | 网易自营全球 BGP 节点与规模运维 | 支持用户自建单/多台 `bobo-relay` 与接入公共目录集群（`/v8/nodes`） | 物理 BGP 覆盖仍取决于实际部署的节点数量与线路质量 |

---

## 三、源码审计定位到的 7 大真实瓶颈与对应改造

在深入审查仓库全部网络源码后，发现以下 7 个真实代码瓶颈（均在本次三阶段工程落地中逐一根治）：

1. **串行探测瀑布导致建连极慢**：`MainForm.Connection.cs` 旧版按顺序逐个探测主地址、重试、备选地址、再排中继，弱网或死地址下可达 10~25 秒；`BoBoSignalingClient.ResolveByCodeWithFailoverAsync` 也是串行 4 秒/节点。  
   → **改造**：引入 `BoBoNetworkIntelligence.RaceEndpointsAsync` 分级 Happy Eyeballs 并发竞速 + V8 并行解析 + 对端历史路径记忆。
2. **V8 动态房间在线热迁移完全失效**：`TrackSessionRoute` 迁移探测未传 `v8RelayBaseUrl`/`v8TargetDeviceCode`，`NativeStreamForm.SwitchEndpointAsync` 也未更新/回滚 `v8RelayBaseUrl`，且在验证前直接销毁正在播放的流。  
   → **改造**：补齐 V8 动态房间热迁移预检、Make-Before-Break 校验与原子回滚。
3. **V8 断线自动重连只死磕同一个宕机中继**：`NativeStreamForm.BuildReconnectCandidates()` 仅重试当前失效节点，不会切换到 `BoBoRelayStore` 内其他健康中继。  
   → **改造**：重连候选自动纳入全部健康备用中继节点，按评分轮换并携带对应 `v8RelayBaseUrl`。
4. **Host 端 V8 信令轮询多节点串行阻塞**：`BoBoHostServer.V8SignalingWorkerLoopAsync` 单循环串行注册与长轮询，任一节点超时即阻塞其余节点 350ms~4000ms，且未上报 `stunEndpoints`、未利用 `controllerEndpoints` 预打洞。  
   → **改造**：每个 V8 中继独立异步长轮询 Worker（<10ms 唤醒）+ Host 上报缓存 STUN 候选 + 收到邀请即预打洞。
5. **`bobo-relay` V8 UDP 房间未计入容量统计且无真实 UDP 质量探测**：`handleV8UdpRoomPacket` 从未更新 `s.udpActive`，导致多租户 V8 节点 `activeUdpSessions` 恒为 0；调度器也只能测 TCP RTT，无法提前识破 UDP 阻断或高丢包线路。  
   → **改造**：修复 V8 UDP 房间活跃计数与清理 + 带宽准入控制 + 新增无状态 `BOPQ` UDP 质量探测 + `/v8/nodes` 集群目录发现与 ISP/区域标签。
6. **调度器 `ShouldMigrateActiveRelay` 终生丢包计数误触发 + 盲于真实媒体质量**：旧版使用累积值 `current.UdpDroppedPackets > 0`，节点开机后只要丢过 1 个包便永久触发迁移条件。  
   → **改造**：改为基于窗口增量 `RecentUdpDropDelta > 0` + 接入 `BOPQ` 实测 UDP 质量与客户端实时丢包/抖动。
7. **跨路径切换（直连 ↔ 中继）时 BWE v9 基线污染 & UDP 阻断等待过久**：降级切路时 `BoBoBweV9Controller` 未重置 `minRtt`/OWD 基线；UDP 完全被防火墙阻断时客户端要苦等 4.8 秒才切 TCP。  
   → **改造**：新增 `BoBoBweV9Controller.OnPathSwitched` 对称重锚定 + 首帧未通 1.8s 快速判定 UDP 阻断并无缝锁定 TCP+TLS（保留后台恢复探测）。

---

## 四、Phase 1 端到端验证矩阵（实测指标体系）

`BoBoNetemE2E`（`--netem-e2e`）现统一输出以下核心工程指标：
- **建连与首帧**：`ConnectMs`、`FirstFrameMs`、路径类型（`P2P` / `V8-Relay` / `TCP-TLS`）
- **延迟分布**：`RTT P50 / P95 / P99`、`Frame Interval P50 / P95 / P99`
- **抗丢包与恢复**：`RS-FEC Recovered`、`NACK Recovered`、`Freeze > 250ms`
- **故障转移与容灾**：UDP 阻断回退成功率与耗时、中继维护/宕机热迁移成功率与切换耗时（`FailoverMs`）、多节点 Happy Eyeballs 竞速建连耗时
