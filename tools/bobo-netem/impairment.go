package main

import (
	"container/heap"
	"math"
	"math/rand"
	"sync"
	"sync/atomic"
	"time"
)

// BandwidthStep changes link capacity at AtSec from session start.
type BandwidthStep struct {
	AtSec         float64 `json:"atSec"`
	BandwidthKbps float64 `json:"bandwidthKbps"`
}

// Profile describes a reproducible directional network impairment scenario.
type Profile struct {
	Name                string          `json:"name"`
	Description         string          `json:"description"`
	BaseDelayMs         float64         `json:"baseDelayMs"`
	JitterMs            float64         `json:"jitterMs"`
	ReverseDelayMs      float64         `json:"reverseDelayMs"`
	ReverseJitterMs     float64         `json:"reverseJitterMs"`
	BandwidthKbps       float64         `json:"bandwidthKbps"`       // 0 = unlimited
	QueueCapacityBytes  int             `json:"queueCapacityBytes"`  // 0 = auto (~1.5x BDP or 256KiB)
	LossPct             float64         `json:"lossPct"`             // uniform random loss (0..100)
	BurstEnterProb      float64         `json:"burstEnterProb"`      // Gilbert-Elliott p (Good -> Bad)
	BurstLeaveProb      float64         `json:"burstLeaveProb"`      // Gilbert-Elliott r (Bad -> Good)
	BurstLossProb       float64         `json:"burstLossProb"`       // drop prob inside Bad state (0..1)
	ReorderPct          float64         `json:"reorderPct"`          // out-of-order probability (0..100)
	BlackoutStartSec    float64         `json:"blackoutStartSec"`    // >0 enables full blackout window
	BlackoutDurationSec float64         `json:"blackoutDurationSec"` // duration in seconds
	Steps               []BandwidthStep `json:"steps,omitempty"`
	Seed                int64           `json:"seed"`
}

// Presets contains 12 canonical real-world remote desktop network scenarios.
var Presets = map[string]Profile{
	"lan-clean": {
		Name: "lan-clean", Description: "千兆局域网低延迟干净链路",
		BaseDelayMs: 0.6, JitterMs: 0.2, ReverseDelayMs: 0.6, ReverseJitterMs: 0.2,
		BandwidthKbps: 200000, QueueCapacityBytes: 2 * 1024 * 1024, Seed: 101,
	},
	"wifi-random-5pct": {
		Name: "wifi-random-5pct", Description: "穿墙 Wi-Fi 5% 独立随机丢包（队列未拥塞，检验抗误降码）",
		BaseDelayMs: 8, JitterMs: 4, ReverseDelayMs: 8, ReverseJitterMs: 4,
		BandwidthKbps: 45000, QueueCapacityBytes: 512 * 1024, LossPct: 5.0, Seed: 102,
	},
	"wifi-burst-loss": {
		Name: "wifi-burst-loss", Description: "Wi-Fi 信道干扰连续 2-4 包突发丢包（Gilbert-Elliott 马尔可夫链）",
		BaseDelayMs: 11, JitterMs: 7, ReverseDelayMs: 11, ReverseJitterMs: 7,
		BandwidthKbps: 35000, QueueCapacityBytes: 512 * 1024,
		BurstEnterProb: 0.018, BurstLeaveProb: 0.35, BurstLossProb: 0.88, Seed: 103,
	},
	"metro-5g-handoff": {
		Name: "metro-5g-handoff", Description: "地铁 5G 切站高抖动 + 突发丢包 + 带宽骤降恢复",
		BaseDelayMs: 26, JitterMs: 28, ReverseDelayMs: 30, ReverseJitterMs: 25,
		BandwidthKbps: 24000, QueueCapacityBytes: 384 * 1024,
		BurstEnterProb: 0.02, BurstLeaveProb: 0.32, BurstLossProb: 0.85, ReorderPct: 3.0,
		Steps: []BandwidthStep{{AtSec: 4, BandwidthKbps: 4000}, {AtSec: 9, BandwidthKbps: 18000}}, Seed: 104,
	},
	"isp-peak-jitter": {
		Name: "isp-peak-jitter", Description: "跨省电信↔联通晚高峰 45ms + 抖动 + 2.5% 丢包",
		BaseDelayMs: 45, JitterMs: 18, ReverseDelayMs: 45, ReverseJitterMs: 18,
		BandwidthKbps: 12000, QueueCapacityBytes: 256 * 1024, LossPct: 2.5, ReorderPct: 1.5, Seed: 105,
	},
	"bufferbloat-800ms": {
		Name: "bufferbloat-800ms", Description: "老旧光猫深缓存膨胀路由器（800ms 队列深度，检验防膨胀）",
		BaseDelayMs: 18, JitterMs: 3, ReverseDelayMs: 18, ReverseJitterMs: 3,
		BandwidthKbps: 8000, QueueCapacityBytes: 800 * 1024, Seed: 106,
	},
	"bandwidth-cliff-50to3": {
		Name: "bandwidth-cliff-50to3", Description: "带宽悬崖：50Mbps → 3Mbps 骤降后回升至 25Mbps",
		BaseDelayMs: 16, JitterMs: 3, ReverseDelayMs: 16, ReverseJitterMs: 3,
		BandwidthKbps: 50000, QueueCapacityBytes: 192 * 1024,
		Steps: []BandwidthStep{{AtSec: 3, BandwidthKbps: 3000}, {AtSec: 10, BandwidthKbps: 25000}}, Seed: 107,
	},
	"asymmetric-uplink-spike": {
		Name: "asymmetric-uplink-spike", Description: "反向 ACK 链路拥塞抖动（正向视频路完全干净，检验 OWD 解耦）",
		BaseDelayMs: 14, JitterMs: 2, ReverseDelayMs: 85, ReverseJitterMs: 65,
		BandwidthKbps: 40000, QueueCapacityBytes: 512 * 1024, Seed: 108,
	},
	"cross-region-120ms": {
		Name: "cross-region-120ms", Description: "跨国长肥管道（单向 60ms / 往返 120ms + 1% 随机丢包）",
		BaseDelayMs: 60, JitterMs: 8, ReverseDelayMs: 60, ReverseJitterMs: 8,
		BandwidthKbps: 22000, QueueCapacityBytes: 512 * 1024, LossPct: 1.0, Seed: 109,
	},
	"campus-8pct-loss": {
		Name: "campus-8pct-loss", Description: "校园网高峰 8% 混合丢包 + 15Mbps 限速",
		BaseDelayMs: 22, JitterMs: 14, ReverseDelayMs: 22, ReverseJitterMs: 14,
		BandwidthKbps: 15000, QueueCapacityBytes: 256 * 1024, LossPct: 4.5,
		BurstEnterProb: 0.015, BurstLeaveProb: 0.40, BurstLossProb: 0.85, Seed: 110,
	},
	"background-bt-surge": {
		Name: "background-bt-surge", Description: "同局域网突发大下载抢占带宽（35M → 6M 波动）",
		BaseDelayMs: 12, JitterMs: 9, ReverseDelayMs: 12, ReverseJitterMs: 9,
		BandwidthKbps: 35000, QueueCapacityBytes: 256 * 1024,
		Steps: []BandwidthStep{
			{AtSec: 3, BandwidthKbps: 6000},
			{AtSec: 7, BandwidthKbps: 14000},
			{AtSec: 11, BandwidthKbps: 30000},
		}, Seed: 111,
	},
	"blackout-8s-reconnect": {
		Name: "blackout-8s-reconnect", Description: "Wi-Fi 切换/电梯 8 秒全断流后自动恢复",
		BaseDelayMs: 15, JitterMs: 4, ReverseDelayMs: 15, ReverseJitterMs: 4,
		BandwidthKbps: 30000, QueueCapacityBytes: 384 * 1024,
		BlackoutStartSec: 4.0, BlackoutDurationSec: 8.0, Seed: 112,
	},
}

// LinkStats reports live impairment counters for a single link direction.
type LinkStats struct {
	ForwardedPackets int64   `json:"forwardedPackets"`
	ForwardedBytes   int64   `json:"forwardedBytes"`
	RandomDrops      int64   `json:"randomDrops"`
	CongestionDrops  int64   `json:"congestionDrops"`
	BlackoutDrops    int64   `json:"blackoutDrops"`
	ReorderedPackets int64   `json:"reorderedPackets"`
	MaxQueueDelayMs  float64 `json:"maxQueueDelayMs"`
}

// Decision describes how a single packet should be impaired at virtual time nowNs.
type Decision struct {
	Drop        bool
	DropReason  string // "", "blackout", "random", "burst", "congestion"
	DeliverAtNs int64
	QueueWaitNs int64
	Reordered   bool
}

// LinkImpairer is a deterministic, clock-injectable one-way network channel model.
type LinkImpairer struct {
	mu           sync.Mutex
	profile      Profile
	isReverse    bool
	rng          *rand.Rand
	inBadBurst   bool
	startNs      int64
	nextFreeNs   int64
	maxQueueNs   int64
	fwdPackets   atomic.Int64
	fwdBytes     atomic.Int64
	randDrops    atomic.Int64
	congDrops    atomic.Int64
	blackDrops   atomic.Int64
	reorderCount atomic.Int64
}

func NewLinkImpairer(p Profile, isReverse bool, startNs int64) *LinkImpairer {
	seed := p.Seed
	if seed == 0 {
		seed = 42
	}
	if isReverse {
		seed ^= 0x517cc1b727220a95
	}
	return &LinkImpairer{
		profile:   p,
		isReverse: isReverse,
		rng:       rand.New(rand.NewSource(seed)),
		startNs:   startNs,
	}
}

func (l *LinkImpairer) activeBandwidthKbpsLocked(elapsedSec float64) float64 {
	bw := l.profile.BandwidthKbps
	for _, st := range l.profile.Steps {
		if elapsedSec >= st.AtSec {
			bw = st.BandwidthKbps
		}
	}
	return bw
}

func (l *LinkImpairer) queueCapacityBytesLocked(bwKbps float64) int {
	if l.profile.QueueCapacityBytes > 0 {
		return l.profile.QueueCapacityBytes
	}
	if bwKbps <= 0 {
		return 1024 * 1024
	}
	// Default ~120ms of queue at current rate, bounded [32 KiB, 2 MiB]
	bytes := int((bwKbps * 1000.0 / 8.0) * 0.12)
	if bytes < 32*1024 {
		bytes = 32 * 1024
	}
	if bytes > 2*1024*1024 {
		bytes = 2 * 1024 * 1024
	}
	return bytes
}

// Evaluate computes the deterministic drop/queue/jitter decision for a packet arriving at nowNs.
func (l *LinkImpairer) Evaluate(nowNs int64, sizeBytes int) Decision {
	l.mu.Lock()
	defer l.mu.Unlock()

	if sizeBytes < 1 {
		sizeBytes = 1
	}
	elapsedSec := float64(nowNs-l.startNs) / 1e9
	if elapsedSec < 0 {
		elapsedSec = 0
	}

	// 1. Full blackout window (elevator / Wi-Fi-to-5G disconnect)
	if l.profile.BlackoutDurationSec > 0 &&
		elapsedSec >= l.profile.BlackoutStartSec &&
		elapsedSec < l.profile.BlackoutStartSec+l.profile.BlackoutDurationSec {
		l.blackDrops.Add(1)
		return Decision{Drop: true, DropReason: "blackout"}
	}

	// 2. Gilbert-Elliott 2-state correlated burst loss
	if l.profile.BurstEnterProb > 0 && l.profile.BurstLossProb > 0 {
		if l.inBadBurst {
			if l.rng.Float64() < l.profile.BurstLeaveProb {
				l.inBadBurst = false
			}
		} else {
			if l.rng.Float64() < l.profile.BurstEnterProb {
				l.inBadBurst = true
			}
		}
		if l.inBadBurst && l.rng.Float64() < l.profile.BurstLossProb {
			l.randDrops.Add(1)
			return Decision{Drop: true, DropReason: "burst"}
		}
	}

	// 3. Uniform random packet loss
	if l.profile.LossPct > 0 && l.rng.Float64()*100.0 < l.profile.LossPct {
		l.randDrops.Add(1)
		return Decision{Drop: true, DropReason: "random"}
	}

	// 4. Bounded FIFO serialization queue (bandwidth shaping + bufferbloat/tail-drop)
	bwKbps := l.activeBandwidthKbpsLocked(elapsedSec)
	var queueWaitNs int64
	if bwKbps > 0 {
		wireBits := float64(sizeBytes+28) * 8.0 // include IP+UDP header overhead
		serialNs := int64(math.Ceil((wireBits / (bwKbps * 1000.0)) * 1e9))
		if l.nextFreeNs < nowNs {
			l.nextFreeNs = nowNs
		}
		queuedNs := l.nextFreeNs - nowNs
		capBytes := l.queueCapacityBytesLocked(bwKbps)
		maxQueuedNs := int64((float64(capBytes*8) / (bwKbps * 1000.0)) * 1e9)
		if queuedNs+serialNs > maxQueuedNs {
			l.congDrops.Add(1)
			return Decision{Drop: true, DropReason: "congestion", QueueWaitNs: queuedNs}
		}
		l.nextFreeNs += serialNs
		queueWaitNs = l.nextFreeNs - nowNs
		if queueWaitNs > l.maxQueueNs {
			l.maxQueueNs = queueWaitNs
		}
	}

	// 5. Propagation delay + triangular jitter + optional reordering
	baseMs := l.profile.BaseDelayMs
	jitterMs := l.profile.JitterMs
	if l.isReverse && (l.profile.ReverseDelayMs > 0 || l.profile.ReverseJitterMs > 0) {
		baseMs = l.profile.ReverseDelayMs
		jitterMs = l.profile.ReverseJitterMs
	}
	var jitterSampleMs float64
	if jitterMs > 0 {
		// Symmetric triangular distribution in [-jitterMs, +jitterMs]
		jitterSampleMs = (l.rng.Float64() - l.rng.Float64()) * jitterMs
	}
	propMs := baseMs + jitterSampleMs
	if propMs < 0 {
		propMs = 0
	}
	reordered := false
	if l.profile.ReorderPct > 0 && l.rng.Float64()*100.0 < l.profile.ReorderPct {
		propMs += 8.0 + l.rng.Float64()*18.0
		reordered = true
		l.reorderCount.Add(1)
	}

	l.fwdPackets.Add(1)
	l.fwdBytes.Add(int64(sizeBytes))
	return Decision{
		Drop:        false,
		DeliverAtNs: nowNs + queueWaitNs + int64(propMs*1e6),
		QueueWaitNs: queueWaitNs,
		Reordered:   reordered,
	}
}

func (l *LinkImpairer) Stats() LinkStats {
	l.mu.Lock()
	maxQ := float64(l.maxQueueNs) / 1e6
	l.mu.Unlock()
	return LinkStats{
		ForwardedPackets: l.fwdPackets.Load(),
		ForwardedBytes:   l.fwdBytes.Load(),
		RandomDrops:      l.randDrops.Load(),
		CongestionDrops:  l.congDrops.Load(),
		BlackoutDrops:    l.blackDrops.Load(),
		ReorderedPackets: l.reorderCount.Load(),
		MaxQueueDelayMs:  math.Round(maxQ*100) / 100,
	}
}

// ScheduledPacket is a heap element ordered by DeliverAtNs.
type ScheduledPacket struct {
	DeliverAtNs int64
	Seq         uint64
	Payload     []byte
	Deliver     func([]byte)
}

type packetHeap []*ScheduledPacket

func (h packetHeap) Len() int { return len(h) }
func (h packetHeap) Less(i, j int) bool {
	if h[i].DeliverAtNs == h[j].DeliverAtNs {
		return h[i].Seq < h[j].Seq
	}
	return h[i].DeliverAtNs < h[j].DeliverAtNs
}
func (h packetHeap) Swap(i, j int) { h[i], h[j] = h[j], h[i] }
func (h *packetHeap) Push(x any)   { *h = append(*h, x.(*ScheduledPacket)) }
func (h *packetHeap) Pop() any {
	old := *h
	n := len(old)
	item := old[n-1]
	old[n-1] = nil
	*h = old[:n-1]
	return item
}

// DelayScheduler delivers queued packets at their exact scheduled timestamps.
type DelayScheduler struct {
	mu     sync.Mutex
	h      packetHeap
	seq    uint64
	wakeCh chan struct{}
	stopCh chan struct{}
	wg     sync.WaitGroup
}

func NewDelayScheduler() *DelayScheduler {
	ds := &DelayScheduler{
		wakeCh: make(chan struct{}, 1),
		stopCh: make(chan struct{}),
	}
	heap.Init(&ds.h)
	ds.wg.Add(1)
	go ds.loop()
	return ds
}

func (ds *DelayScheduler) Enqueue(deliverAtNs int64, payload []byte, deliver func([]byte)) {
	buf := make([]byte, len(payload))
	copy(buf, payload)
	ds.mu.Lock()
	ds.seq++
	heap.Push(&ds.h, &ScheduledPacket{
		DeliverAtNs: deliverAtNs,
		Seq:         ds.seq,
		Payload:     buf,
		Deliver:     deliver,
	})
	ds.mu.Unlock()
	select {
	case ds.wakeCh <- struct{}{}:
	default:
	}
}

func (ds *DelayScheduler) loop() {
	defer ds.wg.Done()
	timer := time.NewTimer(time.Hour)
	defer timer.Stop()

	for {
		ds.mu.Lock()
		var nextWait time.Duration = time.Hour
		nowNs := time.Now().UnixNano()
		for len(ds.h) > 0 && ds.h[0].DeliverAtNs <= nowNs {
			pkt := heap.Pop(&ds.h).(*ScheduledPacket)
			ds.mu.Unlock()
			pkt.Deliver(pkt.Payload)
			ds.mu.Lock()
			nowNs = time.Now().UnixNano()
		}
		if len(ds.h) > 0 {
			diff := ds.h[0].DeliverAtNs - nowNs
			if diff < 0 {
				diff = 0
			}
			nextWait = time.Duration(diff)
		}
		ds.mu.Unlock()

		if !timer.Stop() {
			select {
			case <-timer.C:
			default:
			}
		}
		timer.Reset(nextWait)

		select {
		case <-ds.stopCh:
			return
		case <-ds.wakeCh:
		case <-timer.C:
		}
	}
}

func (ds *DelayScheduler) Close() {
	close(ds.stopCh)
	ds.wg.Wait()
}
