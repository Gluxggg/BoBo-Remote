# BoBo Remote Real OS-Socket End-to-End Network Verification (`8.5.0`)

- **Pipeline**: Real `BoBoHostServer` (`BoBoCore.dll` MF H.264 + `BoBo-BWE v9` + `GF(2^8)` RS-FEC + AES-128-GCM UDP) → Real `tools/bobo-netem` OS UDP/TCP Chaos Proxy → Real `BoBoStreamClient`
- **Measured At (UTC)**: `2026-12-06 04:30:31 UTC`
- **Host Machine**: `GLUX-WERRIHT` (Microsoft Windows NT 10.0.19045.0, 12 vCPU)
- **Duration per Scenario**: `5s` (real encrypted UDP media + real OS packet drops + real RS-FEC/NACK recovery)

| Scenario | Result | UDP Active | First Frame | Assembled Frames | Frame P95 | Netem Video Pkts (Fwd / Drop) | RS-FEC Recovered | NACK Recovered | Live RTT | Max Queue |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| `lan-clean` | PASS | Yes | 1421 ms | 100 (19.7 fps) | 158.1 ms | 3830 / 0 | 1 | 0 | 2.1 ms | 0.4 ms |
| `wifi-random-5pct` | PASS | Yes | 1429 ms | 67 (13.4 fps) | 250.3 ms | 2786 / 167 | 74 | 44 | 18.2 ms | 1.8 ms |
| `wifi-burst-loss` | PASS | Yes | 1448 ms | 93 (18.6 fps) | 137.7 ms | 3450 / 182 | 73 | 85 | 26.2 ms | 4.1 ms |
| `isp-peak-jitter` | PASS | Yes | 1747 ms | 43 (8.6 fps) | 371.4 ms | 1474 / 34 | 34 | 2 | 99.9 ms | 44.9 ms |
| `asymmetric-uplink-spike` | PASS | Yes | 1559 ms | 171 (34.2 fps) | 75.8 ms | 5858 / 0 | 33 | 0 | 105.0 ms | 2.5 ms |
| `bandwidth-cliff-50to3` | PASS | Yes | 1521 ms | 43 (8.6 fps) | 391.2 ms | 1518 / 136 | 2 | 0 | 32.9 ms | 524.3 ms |

> Note: This harness verifies the **complete Windows Host → OS UDP/TCP impairment proxy (`bobo-netem`) → Windows Client** pipeline end-to-end on real sockets, closing the gap between deterministic simulation (`BoBoBweSimulator`) and real-socket verification. Cross-ISP physical two-machine WAN tests remain complementary field validation.
