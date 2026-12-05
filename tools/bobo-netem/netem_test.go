package main

import (
	"net"
	"testing"
	"time"
)

func TestPresetsComplete(t *testing.T) {
	if len(Presets) < 12 {
		t.Fatalf("expected >= 12 presets, got %d", len(Presets))
	}
	for name, p := range Presets {
		if p.Name != name || p.Description == "" {
			t.Fatalf("preset %q missing name/description", name)
		}
	}
}

func TestRandomLossAndGilbertElliottBurst(t *testing.T) {
	// 1. 5% uniform random loss should drop ~5% with zero congestion drops
	randImp := NewLinkImpairer(Presets["wifi-random-5pct"], false, 0)
	const total = 2000
	for i := 0; i < total; i++ {
		// 1 packet every 2ms (~4.8 Mbps << 45 Mbps cap)
		randImp.Evaluate(int64(i)*2_000_000, 1200)
	}
	st := randImp.Stats()
	lossPct := float64(st.RandomDrops) * 100.0 / float64(total)
	if lossPct < 2.5 || lossPct > 8.0 || st.CongestionDrops != 0 {
		t.Fatalf("unexpected wifi-random-5pct stats: loss=%.2f%% cong=%d", lossPct, st.CongestionDrops)
	}

	// 2. Gilbert-Elliott burst profile must produce correlated consecutive loss streaks >= 2
	burstImp := NewLinkImpairer(Presets["wifi-burst-loss"], false, 0)
	curStreak, maxStreak, burstDrops := 0, 0, 0
	for i := 0; i < 4000; i++ {
		d := burstImp.Evaluate(int64(i)*2_000_000, 1200)
		if d.Drop && d.DropReason == "burst" {
			burstDrops++
			curStreak++
			if curStreak > maxStreak {
				maxStreak = curStreak
			}
		} else {
			curStreak = 0
		}
	}
	if burstDrops < 40 || maxStreak < 2 {
		t.Fatalf("expected correlated burst drops >=40 & maxStreak >=2, got drops=%d maxStreak=%d", burstDrops, maxStreak)
	}
}

func TestBandwidthCliffAndBlackoutWindow(t *testing.T) {
	// 1. Bandwidth cliff 50M -> 3M at t=3s must produce congestion tail-drops when fed at 20 Mbps
	cliff := NewLinkImpairer(Presets["bandwidth-cliff-50to3"], false, 0)
	// Before cliff (0..2s) at 20 Mbps -> 0 congestion drops
	for i := 0; i < 4000; i++ {
		cliff.Evaluate(int64(i)*500_000, 1250) // 20 Mbps
	}
	if s := cliff.Stats(); s.CongestionDrops != 0 {
		t.Fatalf("expected 0 drops before cliff, got %d", s.CongestionDrops)
	}
	// After cliff (3.5..5.5s) still feeding 20 Mbps into 3 Mbps pipe -> must tail-drop!
	for i := 0; i < 4000; i++ {
		cliff.Evaluate(3_500_000_000+int64(i)*500_000, 1250)
	}
	if s := cliff.Stats(); s.CongestionDrops < 1000 || s.MaxQueueDelayMs < 50 {
		t.Fatalf("expected heavy congestion drops & queue buildup after 50->3M cliff, got %+v", s)
	}

	// 2. Blackout window (4s..12s) drops 100% inside window and 0% outside
	blk := NewLinkImpairer(Presets["blackout-8s-reconnect"], false, 0)
	if d := blk.Evaluate(2_000_000_000, 1000); d.Drop {
		t.Fatalf("unexpected drop before blackout: %+v", d)
	}
	if d := blk.Evaluate(6_000_000_000, 1000); !d.Drop || d.DropReason != "blackout" {
		t.Fatalf("expected blackout drop at t=6s, got %+v", d)
	}
	if d := blk.Evaluate(12_500_000_000, 1000); d.Drop {
		t.Fatalf("unexpected drop after blackout ended: %+v", d)
	}
}

func TestLiveUdpChaosProxyLatency(t *testing.T) {
	echo, err := net.ListenUDP("udp", &net.UDPAddr{IP: net.ParseIP("127.0.0.1"), Port: 0})
	if err != nil {
		t.Fatalf("echo listen: %v", err)
	}
	defer echo.Close()
	go func() {
		buf := make([]byte, 2048)
		for {
			n, src, rErr := echo.ReadFromUDP(buf)
			if rErr != nil {
				return
			}
			_, _ = echo.WriteToUDP(buf[:n], src)
		}
	}()

	prof := Profile{
		Name: "test-40ms-rtt", BaseDelayMs: 20, ReverseDelayMs: 20,
		BandwidthKbps: 50000, QueueCapacityBytes: 256 * 1024, Seed: 7,
	}
	proxy, err := StartUdpChaosProxy("127.0.0.1:0", echo.LocalAddr().String(), prof)
	if err != nil {
		t.Fatalf("start proxy: %v", err)
	}
	defer proxy.Close()

	cli, err := net.Dial("udp", proxy.LocalAddr())
	if err != nil {
		t.Fatalf("dial proxy: %v", err)
	}
	defer cli.Close()
	_ = cli.SetReadDeadline(time.Now().Add(2 * time.Second))

	t0 := time.Now()
	if _, err := cli.Write([]byte("BOBO-PING-V83")); err != nil {
		t.Fatalf("write: %v", err)
	}
	resp := make([]byte, 64)
	n, err := cli.Read(resp)
	if err != nil {
		t.Fatalf("read: %v", err)
	}
	rttMs := float64(time.Since(t0).Microseconds()) / 1000.0
	if string(resp[:n]) != "BOBO-PING-V83" {
		t.Fatalf("echo mismatch: %q", string(resp[:n]))
	}
	if rttMs < 30.0 || rttMs > 300.0 {
		t.Fatalf("expected ~40ms RTT through chaos proxy, got %.1fms", rttMs)
	}
}
