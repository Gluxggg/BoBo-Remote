# BoBo Remote Protocol Specification (`BOBO6` · v6.2 Cross-Platform)

本规范定义 **BoBo远程** 四端互通（Windows / Android / macOS / iOS）的唯一权威线协议。所有平台实现必须通过同目录下的 [`golden-vectors.json`](golden-vectors.json) 字节级一致性测试。

---

## 1. 传输层与端口约定

| 项目 | 约定 |
|---|---|
| 协议魔数 | `BOBO6` |
| 控制与媒体端口 | `TCP 49810`，使用 TLS 1.2+ 和 SNI `BoBoRemote-V6-Node`。Windows 被控端可推送加密 UDP+FEC/NACK（`UDP 49811`），Windows/Android/macOS/iOS 四端作为主控端均可接收加密 UDP；Android/macOS/iOS 作为被控端时目前仍通过 TLS 推流（`BoBoTsNet` 自 `v7.6.0` 起固定首选 WireGuard UDP 端口 `:49813` 并透出 `addrs`，`bobo-relay` `v7.6.1` 支持 `UDP 49811` 媒体转发及 `-drain-timeout` 默认 `10s` 有界优雅退出，`2–4 MiB` 套接字缓冲）。iOS ReplayKit 有独立的本机桥接，使用 `TCP 127.0.0.1:49811`。 |
| 局域网发现 / STUN | `UDP 49812`（被控端局域网发现广播 UTF-8 JSON；独立部署的 `bobo-relay` 自 `v7.4.0` 起默认在 `:49812` 提供可选 RFC 5389 STUN 服务）。 |
| 证书与双向身份证明模型 | 被控端持有本地生成的自签名 RSA-2048 X.509 证书；控制端必须直接从 TLS 握手叶证书计算 `SHA-256` 小写十六进制指纹（`certThumbprint`）并执行严格 TOFU 钉扎（绝不信任 JSON 自报指纹或静默覆盖变更指纹）。控制端在 `HELLO` 附带自身 `clientCertDer`（Base64 X.509 DER），并在已配对重连（`AUTH_PROOF`）或首次配对（`PAIR_REQUEST.authSig`）时使用自身 RSA 私钥对 `BOBO6-AUTH:<nonce>\|<clientThumb>\|<hostThumb>` 签名（RSASSA-PKCS1-v1_5 + SHA-256），由被控端核验 `SHA256(clientCertDer) == clientThumbprint` 及公钥验签，彻底杜绝伪造 JSON `certThumbprint` 绕过鉴权。 |
| 预认证帧限制与防爆破 | 完成鉴权前单帧载荷上限严格限制为 `64 KiB`；4 位临时配对码连续失败 `5` 次立即作废，每次失败延迟 `500 ms` 并立即断开当前连接。 |
| 跨网互联与安全桌面 | 局域网直连（UDP `49812` 自动发现）、公网 IPv6 直连竞速、NAT-PMP (`:5351`)/UPnP IGD 并行端口映射与续租/断开清理、RFC 5389 STUN + 统一对称 NAT `PortDelta` 步长预测 + `"BOP7"` 无状态 HMAC 反向打洞学习、嵌入式 `BoBoTsNet`（SOCKS5 + `/udp-bridge` + 节点真实公网候选提取）及自建 `bobo-relay` TCP+UDP 盲中转兜底。Windows 被控端默认在安装向导启用受 ACL 保护的 **`BoBoRemoteService`** (`NT AUTHORITY\SYSTEM`，`%ProgramFiles%\BoBoRemote\Service\`) + 多实例并发管道（校验证书/镜像路径与 `GetNamedPipeClientProcessId`）+ 独立采集工作线程与 `sas.dll!SendSAS(FALSE)` 穿透**登录后** `Win+L` 锁屏与 UAC 桌面（注：网络监听仍由桌面端在用户登录后拉起，开机尚未登录前的冷启动桌面不在该服务独立穿透范围内）。 |

---

## 2. 身份、9 位设备码与 4 位临时配对码算法

1. **证书指纹 `certThumbprint`**：
   - `hex_lower(SHA256(X509_DER_BYTES))`（64 位小写十六进制字符串）。
2. **9 位设备码 `deviceCode`**（纯数字，展示时格式化为 `XXX XXX XXX`）：
   - `digest = SHA256(UTF8("BOBO6-CODE:" + certThumbprint))`
   - `u32 = ReadUInt32LE(digest, 0)`
   - `code = (u32 % 900000000) + 100000000`（9 位十进制，范围 `100000000..999999999`）
3. **4 位临时配对码校验值 `proof`**：
   - 有效期默认 `120` 秒，单次消费。
   - `key = UTF8("BOBO6-PIN:" + pin)`
   - `msg = UTF8(lower(nonceHex) + "|" + lower(clientThumbprint) + "|" + lower(hostThumbprint))`
   - `proof = hex_lower(HMAC_SHA256(key, msg))`（必须使用常量时间比较）。

---

## 3. 二进制帧封装（所有多字节整数均为 Little-Endian）

每帧固定 **9 字节帧头** + 变长载荷：

```
Offset  Size  Type      Field
0       1     uint8     type          (0x01..0x06)
1       4     int32 LE  payloadLength (预认证 <= 64 KiB，Video <= 16 MiB，FileChunk <= 512 KiB，其他 <= 2 MiB)
5       4     uint32 LE flagsOrTimestamp
9       N     bytes     payload
```

### 3.1 帧类型定义

| `type` | 名称 | 载荷结构 |
|---|---|---|
| `0x01` | `ControlJson` | UTF-8 编码 JSON 对象 |
| `0x02` | `VideoH264` | `[0..1] uint16 LE width`, `[2..3] uint16 LE height`, `[4] uint8 keyframeFlag (bit0=1 表示 IDR)`, `[5..] H.264 Annex-B 码流 (00 00 00 01 起始码，IDR 前必须含 SPS+PPS)` |
| `0x03` | `AudioAdpcm` | `[0..3] int32 LE sampleRate (48000)`, `[4] uint8 channels (2)`, `[5..6] uint16 LE sampleCount`, `[7..] IMA-ADPCM 立体声数据` |
| `0x04` | `InputEvent` | 固定 6 字节：`[0] uint8 kind`, `[1] uint8 flags`, `[2..3] int16 LE a`, `[4..5] int16 LE b` |
| `0x05` | `FileChunk` | `[0..15] 16B ASCII transferId (右补 0x00)`, `[16..23] int64 LE fileOffset`, `[24..] 文件块原始字节`（单块 `<= 512 KiB`，单文件 `<= 1 TiB` 64 位流式传输，强制校验 `offset >= 0 && offset + len <= totalBytes` 及必填 64 位 SHA-256） |
| `0x06` | `CursorShape` | `[0] uint8 standardCursorId (0=Hidden, 1=Arrow, 2=IBeam, ... 13=Help)`。客户端在 `START_STREAM` 声明 `cursorMetrics: true` 后，主机可追加 `[1] uint8 width`、`[2] uint8 height`，单位为主机桌面像素，每边最大 128。UDP 类型的载荷在此格式前另带 4 字节小端序号。旧端只发送和读取光标编号。 |
| `0x07` | `AudioAac` | `[0..3] int32 LE sampleRate (48000)`, `[4] uint8 channels (2)`, `[5..6] uint16 LE sampleCount`, `[7..] ADTS 封装 AAC-LC 音频帧（当 `START_STREAM.audioCodecs` 协商 `"aac"` 时启用，否则保持 `0x03` IMA-ADPCM）` |
| `0x08` | `VideoHevc` | `v7.4.0+`：帧结构同 `0x02`，`[5..]` 为 H.265 (HEVC) Annex-B 码流（IRAP 前含 VPS+SPS+PPS，当双方协商 `"hevc"` 时启用，不兼容设备无感回落 `0x02 VideoH264`） |

### 3.2 `InputEvent`（`0x04`）编码表

| `kind` | 语义 | `flags` | `a` (`int16 LE`) | `b` (`int16 LE`) |
|---|---|---|---|---|
| `1` | 绝对鼠标位置 | `0` | `x`（无符号 `0..65535` 强转 `int16`） | `y`（无符号 `0..65535` 强转 `int16`） |
| `2` | 相对鼠标位移（锁鼠/触控板） | `0` | `dx` | `dy` |
| `3` | 鼠标按键 | `bit0`: `1=Down, 0=Up` | `1=Left, 2=Middle, 3=Right, 4=X1, 5=X2` | `0` |
| `4` | 鼠标滚轮 | `bit0`: `0=垂直, 1=水平` | `wheelDelta`（标准 `±120`） | `0` |
| `5` | 键盘按键 | `bit0`: `1=Down, 0=Up`; `bit1`: `1=Extended` | Windows `VK_*`（低 8 位） | `0` |
| `6` | 释放全部修饰键 | `0` | `0` | `0` |
| `7` | **V6.2 多指触控指针** | `low4`: `0=Down, 1=Move, 2=Up, 3=Cancel`; `high4`: `pointerId (0..15)` | `x`（无符号 `0..65535`） | `y`（无符号 `0..65535`） |
| `8` | **V6.2 移动系统导航动作** | `0` | `1=Back, 2=Home, 3=Recents, 4=Notifications, 5=Lock, 6=VolUp, 7=VolDown, 8=PowerDialog` | `0` |

> **向后兼容规则**：Windows/macOS 被控端收到 `kind=7` 且 `pointerId==0` 时自动映射为绝对鼠标左键按下/移动/松开；未识别的 `kind` 静默忽略，不断开连接。

### 3.3 `IMA-ADPCM` 立体声音频编码（`0x03` 载荷偏移 7 起）

- 头部 **8 字节**：
  - `[0..1]` `int16 LE` 左声道初始 `predictor`（等于首帧左采样）
  - `[2]` `uint8` 左声道初始 `stepIndex`（`0..88`，初始为 `0`）
  - `[3]` `0x00` 保留
  - `[4..5]` `int16 LE` 右声道初始 `predictor`（等于首帧右采样）
  - `[6]` `uint8` 右声道初始 `stepIndex`（`0..88`，初始为 `0`）
  - `[7]` `0x00` 保留
- 数据区 `sampleFrames` 字节：每字节编码 1 对立体声采样，`low4 = leftNibble`，`high4 = rightNibble`，使用标准 89 项 IMA `StepTable` 与 16 项 `IndexTable`。

---

## 4. 控制信令 JSON 流程（`0x01 ControlJson`）

### 4.1 握手（`HELLO` → `HELLO_ACK`）

Client → Host:
```json
{
  "type": "HELLO",
  "protocol": "BOBO6",
  "protocolVersion": "6.2",
  "platform": "android",
  "nodeId": "<uuid-hex>",
  "deviceCode": "123456789",
  "deviceName": "Pixel 9",
  "certThumbprint": "<64-hex>",
  "version": "6.2.0"
}
```

Host → Client:
```json
{
  "type": "HELLO_ACK",
  "protocol": "BOBO6",
  "protocolVersion": "6.2",
  "platform": "windows",
  "hostControlMode": "full",
  "screenOrientation": 0,
  "nodeId": "<uuid-hex>",
  "deviceCode": "987654321",
  "deviceName": "Workstation",
  "certThumbprint": "<64-hex>",
  "version": "8.5.3",
  "allowIncoming": true,
  "authorized": true,
  "tcpPort": 49810,
  "publicIpv6s": ["2409:8900:..."],
  "nonce": "<32-hex>",
  "monitors": [
    { "index": 0, "name": "DISPLAY1 (2560x1440)", "width": 2560, "height": 1440, "primary": true }
  ]
}
```

- `platform` 取值：`"windows"` | `"macos"` | `"android"` | `"ios"`（旧版缺失时默认 `"windows"`）。
- `hostControlMode` 取值：`"full"`（完整键鼠/触控控制）或 `"view_only"`（如 iOS ReplayKit 仅查看投屏协助）。
- `tcpPort`（`v7.6.10+` 可选）：告知控制端被控端当前真实监听的直连 TCP 端口（冲突回退至备用口后仍可被直连解析与文件传输准确命中）。

### 4.2 会话身份验证与配对

控制端在免码串流或发送文件前校验本地配对记录中的设备 ID 和实际 TLS 证书指纹。`HELLO_ACK.authorized` 表示被控端已保存该控制设备的配对记录。升级后的被控端还要求会话私钥签名，使用旧版控制端连接时需升级控制端。

- 当 `HELLO_ACK.authorized == true` 且 `HELLO_ACK.authChallenge == true` 时，Client 在发起 `START_STREAM` 或 `FILE_OFFER` 前必须发送：
  - `{"type": "AUTH_PROOF", "signature": "<base64-RSA-PKCS1v15-SHA256>", "clientCertDer": "<base64-X509-DER>"}`
  - 签名原文为 UTF-8 字符串：`BOBO6-AUTH:<lower(nonce)>|<lower(clientThumbprint)>|<lower(hostThumbprint)>`
  - Host 验证通过后回复 `{"type": "AUTH_RESULT", "ok": true}`；验证失败则回复 `{"type": "AUTH_RESULT", "ok": false, "error": "..."}` 并立即关闭连接。
- 当 `HELLO_ACK.authorized == false` 时，Client 计算 `proof` 与 `authSig` 发送：
  - `{"type": "PAIR_REQUEST", "proof": "<64-hex>", "authSig": "<base64-RSA-PKCS1v15-SHA256>", "clientCertDer": "<base64-X509-DER>"}`
  - Host 回复 `{"type": "PAIR_RESULT", "ok": true, "hostName": "...", "hostDeviceCode": "..."}`（失败带 `"error"`，延迟 500ms 并立即关闭连接；单次 PIN 累计失败 5 次自动作废）。

### 4.3 推流与动态控制

| 消息 `type` | 方向 | 关键字段 |
|---|---|---|
| `START_STREAM` | C → H | `monitorIndex`, `width`, `height`, `fps`, `bitrateKbps`, `muteHost`, `requestPrivacy`, `superDisplay`, `clientWidth`, `clientHeight`（V6.3–v7.6.11 可选：`autoBitrate`, `freeMouse`, `lockOnDisconnect`, `restoreHostAudio`, `udpTransport`, `udpCipher`, `udpCiphers`, `udpInterleavedFec`, `udpNack`, `audioCodecs`, `preferHevc`, `videoCodecs`, `stunHost`, `stunPort`, `nativeLocalCursor`, `initialRttMs`, `udpCandidates`） |
| `STREAM_STARTED` | H → C | `width`, `height`, `fps`, `bitrateKbps`, `monitorIndex`, `superDisplayActive`, `superDisplayNativeMatch`, `monitors`, `platform`, `hostControlMode`, `hostCursorComposited`（V6.3–v7.6.11 可选：`udpPort`, `tsnetUdpPort`, `targetBitrateKbps`, `encoderBitrateKbps`, `udpSendBufBytes`, `udpRecvBufBytes`, `udpSessionId`, `udpKey`, `udpCipher`, `udpNack`, `audioCodec`, `videoCodec`, `lockServiceActive`, `udpCandidates`；`v7.6.12+` 新增 `privacyActive` 表示被控屏当前真实防窥状态；`v7.6.13+` 新增 `displayScalePercent` 与 `hostDisplayHz`） |
| `BITRATE_STATS` | H → C | `v7.6.10+`：约 1s 上报一次 `targetBitrateKbps`、`encoderBitrateKbps`（编码器 `ICodecAPI` 实际回读值）、`actualSendKbps` 与 OS 回读的 `udpSendBufBytes` / `udpRecvBufBytes`；`v7.6.11+` 新增 `bandwidthLimited` |
| `UDP_CANDIDATES` | 双向 | `v7.4.0+`：`candidates` 数组（`kind`: `lan`/`ipv6`/`direct4`/`srflx`/`relay`/`tsnet`, `host`, `port`, `priority`；`v7.5.0+` 新增 `"sym": true`；`v7.6.0+` 新增有符号 `"delta"` 指示统一对称 NAT 端口步长预测与并行 NAT-PMP/UPnP IGD 外部端口租约），经已认证 TLS 通道交换并用 SSRF 白名单校验 |
| `RECONFIGURE` / `RECONFIGURED` | C ↔ H | `monitorIndex`, `width`, `height`, `fps`, `bitrateKbps`（Windows `v7.6.2+` 强制 `16×8` 编码尺寸对齐以消除硬编右/底边绿边）；`v7.6.11+` 支持 `preserveNativeResolution`、`preferHevc`，回执携带 `ok`、`error`、`notice`、`hostDisplayHz`、`targetBitrateKbps`、`encoderBitrateKbps`、`videoCodec`，失败或超时时保持当前画面与参数（并由被控端回滚逻辑目标）；`v7.6.12+` 支持请求编号 `requestId` 并在切屏重配期间暂停输入以防误触；`v7.6.13+` 以新配置首个真实非预热编码帧确认生效（超时或失败回滚实际采集/编码/输入映射并作废迟到请求），回执新增 `displayScalePercent` |
| `SET_SUPER_DISPLAY` / `SUPER_DISPLAY_STATE` | C ↔ H | `enable`/`active`, `nativeMatch`, `clientWidth`/`width`, `clientHeight`/`height` |
| `SET_DISPLAY_SCALE` / `DISPLAY_SCALE_STATE` | C ↔ H | `v7.6.13+`：动态设置被控显示器系统 DPI 缩放（`monitorIndex`, `scalePercent` `100..500`，界面常用 `100..300`），回执携带 `ok`、`monitorIndex`、`scalePercent`、可选 `error`，会话结束自动还原原缩放 |
| `SET_CURSOR_MODE` / `CURSOR_MODE_STATE` | C ↔ H | `composite` / `hostCursorComposited` |
| `REQUEST_KEYFRAME` | C → H | 无 |
| `SET_MUTE_HOST` | C → H | `mute` |
| `SET_PRIVACY` / `PRIVACY_STATE` | C ↔ H | `enable`/`active`；`v7.6.1+` 携带 `requested` 与 `ok`，待被控端 UI 线程防窥遮罩与本地键鼠锁实际生效后确认 |
| `SET_DISCONNECT_POLICY` / `DISCONNECT_POLICY_STATE` | C ↔ H | `v7.6.10+`：实时保存并双向确认 `lockOnDisconnect`、`restoreHostAudio` 与 `ok`（被控端同步写入原生 WASAPI `SetRestoreAudioOnStop` 并在会话结束后按确认策略执行锁屏与声音恢复） |
| `LOCK_WORKSTATION` | C → H | 可选：`deferUntilDisconnect`、`clearDeferredLock`（`v7.6.9+` 支持会话内预登记或撤销断开后锁屏） |
| `SYNC_LOCK_KEYS` | C → H | `v7.6.9+`：`mask` 位掩码（bit0=`CapsLock`、bit1=`NumLock`、bit2=`ScrollLock`），控制端激活/连接时自动对齐锁定键 |
| `SEND_SAS` | C → H | `v7.6.0+`：由被控端 `SYSTEM` 会话 Helper 执行 `OpenInputDesktop`/`SyncInputDesktop` 与 `sas.dll!SendSAS(FALSE)` 触发安全注意序列（解锁前 `Ctrl+Alt+Del`） |
| `HOST_NOTICE` | H → C | `v7.6.0+`：`code`（如 `"LOCK_SERVICE_NEEDED"`）, `message`。当宿主未安装 `BoBoRemoteService` 且进入 `Winlogon`/UAC 安全桌面时节流提示控制端 |
| `CLIPBOARD_TEXT` | C → H | `text`, `injectUnicode` |
| `PING` / `PONG` | C ↔ H | `ts`（回传相同数值） |
| `FILE_OFFER` → `FILE_ACCEPT` → `0x05 FileChunk*` → `FILE_DONE` → `FILE_ACK` | C ↔ H | `transferId` (16B ASCII), `fileName`, `totalBytes` (`<= 1 TiB`), `sha256` (必填 64-hex), `ok`, `savedPath`, `error`；`v7.6.11+` `FILE_ACCEPT` 新增 `resumeOffset` 与 `alreadyCompleted` 支持断线续传与 20 分钟幂等去重 |
| `FILE_LIST_REQ` → `FILE_LIST_RESP` · `FILE_PULL_REQ` → `FILE_PULL_OFFER` → `0x05 FileChunk*` → `FILE_PULL_DONE` | C ↔ H | `v7.6.11+`：会话内双向浏览与从被控端拉取文件。`FILE_LIST_REQ{path}` / `FILE_LIST_RESP{ok, currentPath, parentPath, entries[]}`；`FILE_PULL_REQ{transferId, path, resumeOffset, knownSha256}` / `FILE_PULL_OFFER{ok, transferId, fileName, totalBytes, sha256, resumeOffset}` / `FILE_PULL_DONE{ok, transferId, totalBytes, sha256}`；拒绝重解析点及 `node.pfx`/`authorized-peers.dpapi` 等受保护状态目录；`v7.6.12+` 默认仅共享桌面/下载/文档及显式授权目录，并在打开句柄后校验 `GetFinalPathNameByHandleW` 真实路径；`v7.6.13+` 新增 `FILE_PULL_PREPARING{transferId, hashedBytes, totalBytes}` 异步分块哈希准备进度心跳，并在哈希、发包与收尾阶段全程复核共享目录范围与读写开关 |
| `SESSION_ENDED` | H → C | `v7.6.12+`（`v7.6.26+` 四端互通）：`code`（如 `HOST_USER_DISCONNECT` / `HOST_DISABLED` / `AUTH_REVOKED` / `SESSION_SUPERSEDED` / `HOST_SHUTDOWN`）、`reason`、`allowAutoReconnect`。用于区分被控主动断开/撤权/会话抢占与普通网络中断，禁止主动结束会话触发自动重连 |
| `DISCONNECT` | 双向 | 优雅断开（`v7.6.8+` `C → H` 可选携带 `lockOnDisconnect`、`restoreHostAudio`；`v7.6.10+` 保证在取消连接令牌前通过 `BypassCancellation` 入队冲洗并 `Shutdown(Send)`） |
| `ERROR` | H → C | `code`, `message`。Android 和 Apple 被控端在有活动串流时可返回 `HOST_BUSY`，采集未就绪时可返回 `CAPTURE_NOT_READY`。 |

Windows 被控端可以在 `HELLO_ACK` 中声明 `superDisplayVersion: 2`。支持此版本的 Windows 控制端在 `START_STREAM` 中回传版本，`clientWidth` / `clientHeight` 表示视频区域的实际像素大小，`fullscreen` 表示当前是否全屏。调整窗口后用 `SET_SUPER_DISPLAY` 更新这三个字段，并发送递增的 `displayRequestId`。全屏时可以临时切换当前被控显示器的模式。窗口模式使用原桌面比例调整串流尺寸。

协商后的 `STREAM_STARTED`、`RECONFIGURED` 和 `SUPER_DISPLAY_STATE` 中，`width` / `height` 表示串流尺寸，`desktopWidth` / `desktopHeight` 表示被控显示器模式，`desktopModeChanged` 表示当前会话是否临时更改了该模式。`superDisplayNativeMatch`（更新回执中为 `nativeMatch`）要求桌面像素尺寸与视频区域完全一致。回执携带 `clientWidth`、`clientHeight` 和 `displayRequestId`。未协商版本的旧客户端仍收到原格式，`SUPER_DISPLAY_STATE.width` / `height` 对它们表示桌面尺寸。

Windows 端在 `START_STREAM` 与 `STREAM_STARTED` 协商 `udpNack: true` 后，加密 UDP 通道支持分片级选择性重传：客户端通过报文类型 `10 (Nack)` 发送 `[uint16 LE count]` 与最多 48 条 `[uint32 LE frameId][uint16 LE shardIdx]` 请求补发；被控端在 36 帧 / 12 MiB（`v7.6.8+`，最高适配 200 Mbps）环形缓存与限速预算（单窗最多 48 片）内补发原数据分片，并在分片标志位附加 `0x08`（重传标记）；接收端支持最长 `380 ms` NACK 宽限及 `320–450 ms` 高 RTT 重传窗口。自 `v7.4.0` 起发送端默认每分片数据载荷收缩至 `1060 B`（兼容 `1140 B` 接收上限）以适配 `1280 B` IPv6+WireGuard MTU，并新增分片标志位 `0x10`（`FlagHevc`）指示 H.265 负载。

### 4.4 加密 UDP 通道（`UDP 49811` · 四端互通 `AES-128-GCM` + `v7.4`–`v7.6.1` 路径隔离、BOP7 探测与总发送预算 FEC）

1. **密码套件协商**：控制端在 `START_STREAM` 声明 `"udpCipher": "aes-128-gcm"`（可选数组 `"udpCiphers": ["aes-128-gcm", "aes-128-ctr-hmac"]`），被控端在 `STREAM_STARTED` 确认 `"udpCipher"`；旧版仅支持 `v7.2` 的节点回落为 `"aes-128-ctr-hmac"`。
2. **AES-128-GCM 密钥派生与线格式**（详见 [`golden-vectors.json`](golden-vectors.json) `udpAesGcm`）：
   - 方向密钥：`HMAC_SHA256(masterKey32, ASCII("BoBo7.3-UDP-GCM-H2C" | "BoBo7.3-UDP-GCM-C2H") || LE32(sessionId))[0..15]`。
   - AAD（9 字节明文包头）：`LE32(sessionId) || LE32(seq) || pktType(1B)`。
   - Nonce（12 字节）：`Header(9B) || dir(1B: 1=H2C, 0=C2H) || 0x00 || 0x00`。
   - 数据报布局：`Header(9B) || Ciphertext(N) || GCMTag(16B)`（认证失败绝不更新 512 包防重放窗口；发送序号达 `0xFFFFFF00` 强制 fail-closed 停止复用）。
3. **UDP 包类型（`pktType`）与反馈遥测**：
   - `1=Hello`, `2=HelloAck`, `3=VideoShard`, `4=Audio`（ADPCM）, `5=Input`, `6=Ping`, `7=Pong`, `8=CursorShape`, `9=Feedback`, `10=Nack`, `11=AudioAac`。
   - `Feedback`（11 字节）：`[0..1] lossX100`, `[2..3] rttX10`, `[4..5] jitterX10`, `[6..9] lastDeliveredFrameId`, `[10] flags (bit0=PLI)`。
   - **v7.4–v7.6.26 路径竞速、无扰探测与质量选路**：`"BO74"` `14B` 扩展打洞载荷（`[0..3]="BO74"`, `[4..7]=probeId`, `[8]=rank`, `[9]=flags`, `[10..13]=stampMs`）兼容 v6.3 `"BO63"`；`v7.6.26+` 当宿主在 `STREAM_STARTED` 声明 `"udpQualityRouting": true` 时，支持 `flags bit1 (0x02)=ProbeOnly`（仅原样回显 `HelloAck` 测算 RTT/丢包而不劫持活跃 `remoteEp`）与 `flags bit2 (0x04)=ExplicitSwitch`（按实测 RTT/抖动/丢包/出画表现双向切路，允许从拥塞直连切回健康 Tailscale/中转），并在持续高抖动/残帧停滞时主动切路或优雅回退可靠 TCP+TLS。`PAIR_RESULT` / `HELLO_ACK` 亦支持 `"sessionOnly": true` 指示「仅允许本次」内存级临时授权（不写入持久信任名单且临时文件权限独立确认）。

---

## 5. 局域网发现广播（`UDP 49812`）

```json
{
  "kind": "BOBO6_HELLO",
  "protocol": "BOBO6",
  "protocolVersion": "6.2",
  "platform": "windows",
  "hostControlMode": "full",
  "nodeId": "<uuid-hex>",
  "deviceCode": "987654321",
  "deviceName": "Workstation",
  "port": 49810,
  "version": "6.2.0",
  "allowIncoming": true
}
```
- `kind` 支持：`BOBO6_PROBE`（收到后单播回复 `BOBO6_HELLO`）、`BOBO6_HELLO`（每 3.5 秒心跳）、`BOBO6_BYE`（退出时立即下线通知）。
