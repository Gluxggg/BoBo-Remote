# bobo-netem — 跨平台弱网混沌代理（零内核驱动）

用于 BoBo Remote 弱网拥塞控制与抗丢包回归测试，支持 Windows / Linux / macOS，内置 12 组确定性网络损伤场景（Gilbert-Elliott 突发丢包、非对称延迟、带宽悬崖台阶、800ms Bufferbloat、8 秒全断流自愈）。

## 快速使用

```bash
# 查看 12 组内置场景
go run . -list-presets

# 启动 UDP 弱网混沌代理（将 127.0.0.1:59810 经 5% 随机丢包转发至本地被控端 49810）
go run . -preset wifi-random-5pct -udp-listen 127.0.0.1:59810 -udp-target 127.0.0.1:49810 -admin 127.0.0.1:59819

# 运行单元测试与实机延迟校验
go test -v ./...
```
