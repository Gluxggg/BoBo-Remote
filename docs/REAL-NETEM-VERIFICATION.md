# BoBo Remote Real OS-Socket End-to-End Network Verification (`8.6.0`)

- **Pipeline**: Real `BoBoHostServer` (`BoBoCore.dll` MF H.264 + `BoBo-BWE v9` + `GF(2^8)` RS-FEC + AES-128-GCM UDP) → Real `tools/bobo-netem` / `tools/bobo-relay` OS UDP+TCP Sockets → Real `BoBoStreamClient` (`BoBoNetworkIntelligence`)
- **Measured At (UTC)**: `2026-12-06 09:02:10 UTC`
- **Host Machine**: `GLUX-WERRIHT` (Microsoft Windows NT 10.0.19045.0, 12 vCPU)
- **Duration per Scenario**: `4s` (real encrypted UDP/TCP media + real OS drops + real V8 relay & failover)

| Scenario | Path Mode | Result | Connect / First Frame | Assembled Frames | Frame P95 | Netem Video (Fwd / Drop) | RS-FEC / NACK | RTT P50 / P95 / P99 | Failover / MaxQ |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| `lan-clean` | P2P/Netem-UDP | PASS | 598 / 1674 ms | 135 (33.6 fps) | 77.0 ms | 4512 / 0 | 8 / 0 | 2.2 / 9.2 / 649.1 ms | Q 0.4 ms |
| `wifi-random-5pct` | P2P/Netem-UDP | PASS | 628 / 1444 ms | 107 (26.4 fps) | 89.7 ms | 3709 / 217 | 101 / 39 | 16.0 / 575.9 / 575.9 ms | Q 5.9 ms |
| `wifi-burst-loss` | P2P/Netem-UDP | PASS | 732 / 1618 ms | 51 (12.7 fps) | 334.4 ms | 2087 / 125 | 34 / 43 | 24.6 / 30.9 / 584.1 ms | Q 3.6 ms |
| `isp-peak-jitter` | P2P/Netem-UDP | PASS | 848 / 1819 ms | 55 (13.7 fps) | 364.1 ms | 2091 / 54 | 60 / 1 | 96.0 / 154.6 / 679.9 ms | Q 72.9 ms |
| `asymmetric-uplink-spike` | P2P/Netem-UDP | PASS | 772 / 1637 ms | 155 (38.7 fps) | 68.5 ms | 4472 / 0 | 30 / 0 | 87.0 / 146.4 / 691.7 ms | Q 2.5 ms |
| `bandwidth-cliff-50to3` | P2P/Netem-UDP | PASS | 632 / 1507 ms | 38 (9.5 fps) | 387.0 ms | 1711 / 225 | 3 / 0 | 34.0 / 556.9 / 673.4 ms | Q 524.3 ms |
| `udp-blocked-tcp-fallback` | TCP+TLS | PASS | 551 / 1310 ms | 185 (45.2 fps) | 51.4 ms | 0 / 0 | 0 / 0 | 0.3 / 585.4 / 585.4 ms | Q 0.0 ms |
| `happy-eyeballs-race` | Parallel-Race | PASS | 629 / 629 ms | 0 (0.0 fps) | 0.0 ms | 0 / 0 | 0 / 0 | 533.4 / 533.4 / 533.4 ms | Q 0.0 ms |
| `v8-relay-room-e2e` | V8-Relay-BOP8 | PASS | 829 / 1661 ms | 55 (13.5 fps) | 340.5 ms | 0 / 0 | 0 / 0 | 0.2 / 0.5 / 529.0 ms | Q 0.0 ms |
| `relay-failover-migration` | V8-Failover | PASS | 2111 / 2937 ms | 26 (8.5 fps) | 379.0 ms | 0 / 0 | 0 / 0 | 0.2 / 535.4 / 535.4 ms | Failover 2937 ms |

> Note: This harness verifies the **complete Windows Host → OS UDP/TCP impairment proxy (`bobo-netem`) / multi-tenant Go relay (`bobo-relay`) → Windows Client** pipeline end-to-end on real sockets (including P50/P95/P99 RTT, connect-to-first-frame, UDP-blocked TCP+TLS fallback, Happy Eyeballs racing, and live V8 relay failover). Cross-ISP physical two-machine WAN tests remain complementary field validation.
