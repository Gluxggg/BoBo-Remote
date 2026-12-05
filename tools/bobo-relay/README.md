# bobo-relay — 开源轻量多租户 9 位码信令、TCP+UDP 动态盲中转与内置 STUN 服务

`bobo-relay` 是随 BoBo Remote（`v8.0.0` 升级多租户动态房间与 9 位码无账号信令）提供的零外部依赖纯 Go 服务（`CGO_ENABLED=0`），一台单节点即可同时服务最多 **4096** 台零账号被控设备：

- **V8 多租户零配置 9 位码信令 + 动态 TCP/UDP 盲中转房间（`-target` 可省略）**：
  - 节点在 `/v8/register`（同号异主防劫持返回 `409 Conflict`）、`/v8/resolve`、`/v8/pair-session` 与 `/v8/poll`（校验 `nodeId + certThumbprint`，不符返回 `403`）完成设备码发现与候选地址交换；
  - TCP `:49810` 通过 `BOBOR8\r\n` 房间握手将对应主被控端实时拼通，UDP `:49811` 通过 21 字节 `BOP8` 房间头按需转发媒体包；若仍传入 `-target`，则兼容旧版固定单目标盲转发；
  - 端到端 TLS 1.2 + RSA-2048 TOFU + AES-128-GCM 密钥始终只留在主被控端，中转节点零明文访问。
- **内置 RFC 5389 STUN 探测服务**：默认监听 `:49812` UDP（`XOR-MAPPED-ADDRESS`），协助校园网/移动热点等双 NAT 环境获取公网映射端口，配合打洞竞速实现高帧率直连。
- **内置实时负载接口**：在 `/bobo-relay/health`（默认监听 TCP `:49811`，与 UDP `:49811` 协议隔离无冲突）实时上报系统 CPU、活跃会话数、UDP 丢包与吞吐、`v8SignalingEnabled`、`v8RegisteredPeers`、`v8ActiveRooms` 与综合负载 `load`（`0.0 ~ 1.0`），供 BoBo 客户端多节点智能优选、熔断退避与过载迁移。

## 一键编译运行

```bash
cd tools/bobo-relay
CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o bobo-relay .

# V8 多租户模式（推荐，无需 -target，一台 VPS 服务所有 9 位码设备 + STUN + 动态 TCP/UDP 房间）：
./bobo-relay -listen :49810 -udp-listen :49811 -stun-listen :49812 -health-listen :49811 -max-sessions 128 -max-bandwidth-mbps 500 -region cn-north

# 兼容旧版固定单目标转发模式：
./bobo-relay -listen :49810 -udp-listen :49811 -stun-listen :49812 -target 100.64.0.12:49810 -health-listen :49811 -max-sessions 64 -max-bandwidth-mbps 200 -region cn-north
```

## 命令行参数

| 参数 | 默认值 | 说明 |
| --- | --- | --- |
| `-listen` | `:49810` | 对外暴露的 TCP 中转与 V8 `BOBOR8` 动态房间监听地址 |
| `-udp-listen` | `:49811` | 对外暴露的 UDP 媒体与 V8 `BOP8` 动态房间盲中转监听地址（留空关闭） |
| `-udp-target` | *(自动推算)* | 仅固定转发模式生效：转发 UDP 目的地 `host:port`（默认推算为 `-target` 的 `port+1`） |
| `-stun-listen` | `:49812` | 内置 RFC 5389 STUN UDP 监听地址（留空关闭） |
| `-target` | `""` *(可选)* | 留空启用 V8 多租户 9 位码信令与动态房间模式；填写 `host:port` 时兼顾旧版固定单目标转发 |
| `-health-listen` | `:49811` | HTTP 负载监控与 `/v8/*` 多租户信令监听地址（留空关闭） |
| `-max-sessions` | `64` | 最大并发连接数；达到上限后自动将 `accepting` 置为 `false` |
| `-max-bandwidth-mbps` | `200` | 参考带宽容量（Mbps），用于计算带宽占用比 |
| `-region` | `""` | 可选区域标签（如 `cn-north` / `hk-bgp`） |

## 单元测试

```bash
cd tools/bobo-relay
go test -v ./...
```
