package main

import (
	"bytes"
	"crypto/rand"
	"crypto/rsa"
	"crypto/tls"
	"crypto/x509"
	"crypto/x509/pkix"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"encoding/pem"
	"io"
	"math/big"
	"net"
	"net/http"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
	"time"
)

func startEchoServer(t *testing.T) (string, func()) {
	t.Helper()
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	go func() {
		for {
			c, err := ln.Accept()
			if err != nil {
				return
			}
			go func(conn net.Conn) {
				defer conn.Close()
				_, _ = io.Copy(conn, conn)
			}(c)
		}
	}()
	return ln.Addr().String(), func() { _ = ln.Close() }
}

func fetchHealth(t *testing.T, addr string) HealthSnapshot {
	t.Helper()
	resp, err := http.Get("http://" + addr + "/bobo-relay/health")
	if err != nil {
		t.Fatal(err)
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("unexpected health status: %d", resp.StatusCode)
	}
	var snap HealthSnapshot
	if err := json.NewDecoder(resp.Body).Decode(&snap); err != nil {
		t.Fatal(err)
	}
	return snap
}

func TestRelayEchoAndHealthCounts(t *testing.T) {
	echoAddr, stopEcho := startEchoServer(t)
	defer stopEcho()

	srv := NewRelayServer(RelayConfig{
		ListenAddr:       "127.0.0.1:0",
		TargetAddr:       echoAddr,
		HealthListenAddr: "127.0.0.1:0",
		MaxSessions:      2,
		MaxBandwidthMbps: 100,
		Region:           "cn-test",
	})
	if err := srv.Start(); err != nil {
		t.Fatal(err)
	}
	defer srv.Close()

	snapIdle := fetchHealth(t, srv.HealthAddr())
	if !snapIdle.OK || !snapIdle.Accepting || snapIdle.ActiveSessions != 0 || snapIdle.Region != "cn-test" {
		t.Fatalf("unexpected idle health snapshot: %+v", snapIdle)
	}

	conn, err := net.DialTimeout("tcp", srv.RelayAddr(), 2*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	payload := []byte("BOBO-RELAY-TLS-BLIND")
	if _, err := conn.Write(payload); err != nil {
		t.Fatal(err)
	}
	buf := make([]byte, len(payload))
	if _, err := io.ReadFull(conn, buf); err != nil {
		t.Fatal(err)
	}
	if string(buf) != string(payload) {
		t.Fatalf("echo mismatch: got %q, want %q", string(buf), string(payload))
	}

	snapBusy := fetchHealth(t, srv.HealthAddr())
	if snapBusy.ActiveSessions != 1 || snapBusy.Load < 0.5 {
		t.Fatalf("expected activeSessions=1 and load>=0.5, got %+v", snapBusy)
	}

	_ = conn.Close()
	deadline := time.Now().Add(2 * time.Second)
	for time.Now().Before(deadline) {
		if s := fetchHealth(t, srv.HealthAddr()); s.ActiveSessions == 0 {
			return
		}
		time.Sleep(25 * time.Millisecond)
	}
	t.Fatalf("activeSessions did not return to 0 after close: %+v", fetchHealth(t, srv.HealthAddr()))
}

func TestRelaySaturationAndDrain(t *testing.T) {
	echoAddr, stopEcho := startEchoServer(t)
	defer stopEcho()

	srv := NewRelayServer(RelayConfig{
		ListenAddr:       "127.0.0.1:0",
		TargetAddr:       echoAddr,
		HealthListenAddr: "127.0.0.1:0",
		MaxSessions:      1,
		MaxBandwidthMbps: 100,
	})
	if err := srv.Start(); err != nil {
		t.Fatal(err)
	}
	defer srv.Close()

	c1, err := net.DialTimeout("tcp", srv.RelayAddr(), 2*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	defer c1.Close()

	// Wait until c1 is accepted and tracked
	deadline := time.Now().Add(2 * time.Second)
	for time.Now().Before(deadline) {
		s := fetchHealth(t, srv.HealthAddr())
		if s.ActiveSessions == 1 {
			if s.Accepting || s.Load < 0.99 {
				t.Fatalf("expected saturated snapshot accepting=false load=1.0, got %+v", s)
			}
			break
		}
		time.Sleep(20 * time.Millisecond)
	}

	// Second connection should be rejected quickly by saturation gate
	c2, err := net.DialTimeout("tcp", srv.RelayAddr(), 2*time.Second)
	if err == nil {
		_ = c2.SetReadDeadline(time.Now().Add(500 * time.Millisecond))
		one := make([]byte, 1)
		if _, rErr := c2.Read(one); rErr == nil {
			_ = c2.Close()
			t.Fatalf("expected 2nd connection to be closed when at max-sessions=1")
		}
		_ = c2.Close()
	}

	// Test explicit drain flag
	_ = c1.Close()
	srv.SetAccepting(false)
	drainSnap := fetchHealth(t, srv.HealthAddr())
	if !drainSnap.OK || drainSnap.Accepting {
		t.Fatalf("expected ok=true accepting=false during drain, got %+v", drainSnap)
	}
}

func TestNormalizeHealthMath(t *testing.T) {
	if got := computeNormalizedLoad(32, 64, 15.0, 20.0, 200.0); got != 0.5 {
		t.Fatalf("expected 0.5 load, got %v", got)
	}
	if got := computeNormalizedLoad(1, 100, 92.5, 10.0, 200.0); got != 0.925 {
		t.Fatalf("expected 0.925 cpu load, got %v", got)
	}
	if got := computeNormalizedLoad(100, 64, 10.0, 400.0, 200.0); got != 1.0 {
		t.Fatalf("expected clamped 1.0 load, got %v", got)
	}
}

func TestUdpRelayEchoAndHealthPorts(t *testing.T) {
	echoAddr, stopEcho := startEchoServer(t)
	defer stopEcho()

	udpEcho, err := net.ListenUDP("udp", &net.UDPAddr{IP: net.ParseIP("127.0.0.1"), Port: 0})
	if err != nil {
		t.Fatal(err)
	}
	defer udpEcho.Close()
	go func() {
		buf := make([]byte, 2048)
		for {
			n, addr, rErr := udpEcho.ReadFromUDP(buf)
			if rErr != nil {
				return
			}
			_, _ = udpEcho.WriteToUDP(buf[:n], addr)
		}
	}()

	srv := NewRelayServer(RelayConfig{
		ListenAddr:       "127.0.0.1:0",
		TargetAddr:       echoAddr,
		UDPListenAddr:    "127.0.0.1:0",
		UDPTargetAddr:    udpEcho.LocalAddr().String(),
		STUNListenAddr:   "127.0.0.1:0",
		HealthListenAddr: "127.0.0.1:0",
		MaxSessions:      8,
		MaxBandwidthMbps: 100,
		Region:           "cn-udp",
	})
	if err := srv.Start(); err != nil {
		t.Fatal(err)
	}
	defer srv.Close()

	snap := fetchHealth(t, srv.HealthAddr())
	if snap.UDPPort <= 0 || snap.STUNPort <= 0 || !snap.OK {
		t.Fatalf("expected udpPort and stunPort > 0 in health snapshot, got %+v", snap)
	}

	client, err := net.DialTimeout("udp", srv.UdpAddr(), 2*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	defer client.Close()
	msg := make([]byte, 1024)
	copy(msg, "BOBO-UDP-BLIND-RELAY-OK")
	if _, err := client.Write(msg); err != nil {
		t.Fatal(err)
	}
	_ = client.SetReadDeadline(time.Now().Add(2 * time.Second))
	buf := make([]byte, len(msg)+16)
	n, err := client.Read(buf)
	if err != nil {
		t.Fatal(err)
	}
	if n != len(msg) || string(buf[:len("BOBO-UDP-BLIND-RELAY-OK")]) != "BOBO-UDP-BLIND-RELAY-OK" {
		t.Fatalf("udp relay echo mismatch: got len=%d want len=%d", n, len(msg))
	}
	snapAfter := fetchHealth(t, srv.HealthAddr())
	if snapAfter.ActiveUdpSessions != 1 || snapAfter.MaxUdpSessions <= 0 || snapAfter.UdpBandwidthMbps <= 0 {
		t.Fatalf("expected activeUdpSessions=1, maxUdpSessions>0, udpBandwidthMbps>0, got %+v", snapAfter)
	}
}

func TestUdpRelaySaturationAndDropTelemetry(t *testing.T) {
	echoAddr, stopEcho := startEchoServer(t)
	defer stopEcho()

	udpEcho, err := net.ListenUDP("udp", &net.UDPAddr{IP: net.ParseIP("127.0.0.1"), Port: 0})
	if err != nil {
		t.Fatal(err)
	}
	defer udpEcho.Close()
	go func() {
		buf := make([]byte, 2048)
		for {
			n, addr, rErr := udpEcho.ReadFromUDP(buf)
			if rErr != nil {
				return
			}
			_, _ = udpEcho.WriteToUDP(buf[:n], addr)
		}
	}()

	srv := NewRelayServer(RelayConfig{
		ListenAddr:       "127.0.0.1:0",
		TargetAddr:       echoAddr,
		UDPListenAddr:    "127.0.0.1:0",
		UDPTargetAddr:    udpEcho.LocalAddr().String(),
		HealthListenAddr: "127.0.0.1:0",
		MaxSessions:      8,
		MaxUdpSessions:   1,
	})
	if err := srv.Start(); err != nil {
		t.Fatal(err)
	}
	defer srv.Close()

	c1, err := net.DialTimeout("udp", srv.UdpAddr(), 2*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	defer c1.Close()
	if _, err := c1.Write([]byte("C1")); err != nil {
		t.Fatal(err)
	}
	_ = c1.SetReadDeadline(time.Now().Add(2 * time.Second))
	oneBuf := make([]byte, 16)
	if _, err := c1.Read(oneBuf); err != nil {
		t.Fatal(err)
	}

	c2, err := net.DialTimeout("udp", srv.UdpAddr(), 2*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	defer c2.Close()
	if _, err := c2.Write([]byte("OVERFLOW")); err != nil {
		t.Fatal(err)
	}

	deadline := time.Now().Add(2 * time.Second)
	for time.Now().Before(deadline) {
		snap := fetchHealth(t, srv.HealthAddr())
		if snap.ActiveUdpSessions == 1 && snap.MaxUdpSessions == 1 && snap.UdpDroppedPackets >= 1 && !snap.Accepting && snap.Load >= 0.99 {
			return
		}
		time.Sleep(20 * time.Millisecond)
	}
	t.Fatalf("expected UDP saturation & dropped packet telemetry, got %+v", fetchHealth(t, srv.HealthAddr()))
}

func TestStunBindingResponse(t *testing.T) {
	echoAddr, stopEcho := startEchoServer(t)
	defer stopEcho()

	srv := NewRelayServer(RelayConfig{
		ListenAddr:       "127.0.0.1:0",
		TargetAddr:       echoAddr,
		STUNListenAddr:   "127.0.0.1:0",
		HealthListenAddr: "127.0.0.1:0",
		MaxSessions:      4,
	})
	if err := srv.Start(); err != nil {
		t.Fatal(err)
	}
	defer srv.Close()

	c, err := net.DialTimeout("udp", srv.StunAddr(), 2*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	defer c.Close()

	txId := []byte{1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12}
	req := make([]byte, 20)
	binary.BigEndian.PutUint16(req[0:2], 0x0001)
	binary.BigEndian.PutUint16(req[2:4], 0)
	binary.BigEndian.PutUint32(req[4:8], stunMagicCookie)
	copy(req[8:20], txId)

	if _, err := c.Write(req); err != nil {
		t.Fatal(err)
	}
	_ = c.SetReadDeadline(time.Now().Add(2 * time.Second))
	resp := make([]byte, 128)
	n, err := c.Read(resp)
	if err != nil {
		t.Fatal(err)
	}
	if n != 32 || binary.BigEndian.Uint16(resp[0:2]) != 0x0101 || binary.BigEndian.Uint32(resp[4:8]) != stunMagicCookie {
		t.Fatalf("unexpected STUN binding response len=%d head=%x", n, resp[:minInt(n, 20)])
	}
	for i := 0; i < 12; i++ {
		if resp[8+i] != txId[i] {
			t.Fatalf("transaction id mismatch at %d", i)
		}
	}
	if binary.BigEndian.Uint16(resp[20:22]) != 0x0020 || resp[25] != 0x01 {
		t.Fatalf("missing XOR-MAPPED-ADDRESS IPv4 attribute: %x", resp[20:n])
	}
	xorPort := binary.BigEndian.Uint16(resp[26:28]) ^ uint16(stunMagicCookie>>16)
	localPort := uint16(c.LocalAddr().(*net.UDPAddr).Port)
	if xorPort != localPort {
		t.Fatalf("mapped port mismatch: got %d want %d", xorPort, localPort)
	}
	mappedIp := net.IPv4(resp[28]^resp[4], resp[29]^resp[5], resp[30]^resp[6], resp[31]^resp[7])
	if !mappedIp.Equal(net.ParseIP("127.0.0.1")) {
		t.Fatalf("mapped ip mismatch: got %v want 127.0.0.1", mappedIp)
	}
}

func TestRelayCloseBoundedWithOpenTcpSession(t *testing.T) {
	echoAddr, stopEcho := startEchoServer(t)
	defer stopEcho()

	srv := NewRelayServer(RelayConfig{
		ListenAddr:   "127.0.0.1:0",
		TargetAddr:   echoAddr,
		MaxSessions:  4,
		DrainTimeout: 150 * time.Millisecond,
	})
	if err := srv.Start(); err != nil {
		t.Fatal(err)
	}

	conn, err := net.DialTimeout("tcp", srv.RelayAddr(), 2*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	defer conn.Close()

	if _, err := conn.Write([]byte("PIN")); err != nil {
		t.Fatal(err)
	}
	buf := make([]byte, 3)
	if _, err := io.ReadFull(conn, buf); err != nil {
		t.Fatal(err)
	}

	start := time.Now()
	srv.Close()
	elapsed := time.Since(start)
	if elapsed > 800*time.Millisecond {
		t.Fatalf("RelayServer.Close blocked %v with open TCP connection (want <= 800ms)", elapsed)
	}
}

func minInt(a, b int) int {
	if a < b {
		return a
	}
	return b
}

func TestV8MultiTenantSignalingAndDynamicTcpUdpRelay(t *testing.T) {
	srv := NewRelayServer(RelayConfig{
		ListenAddr:       "127.0.0.1:0",
		UDPListenAddr:    "127.0.0.1:0",
		STUNListenAddr:   "127.0.0.1:0",
		HealthListenAddr: "127.0.0.1:0",
		MaxSessions:      16,
		Region:           "v8-multi",
	})
	if err := srv.Start(); err != nil {
		t.Fatal(err)
	}
	defer srv.Close()

	baseURL := "http://" + srv.HealthAddr()
	fpHost := strings.Repeat("A", 64)
	fpRogue := strings.Repeat("B", 64)

	// 1. Host registers 9-digit BoBo device code without any vendor account
	regBody := `{"deviceCode":"888123456","nodeId":"node-host-1","certThumbprint":"` + fpHost + `","deviceName":"OfficePC","platform":"windows","endpoints":["192.168.1.50:49810"],"stunEndpoints":["203.0.113.9:51234"],"hostPort":49810}`
	resp, err := http.Post(baseURL+"/v8/register", "application/json", bytes.NewBufferString(regBody))
	if err != nil {
		t.Fatal(err)
	}
	resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("register failed: status=%d", resp.StatusCode)
	}

	// 2. Hijack attempt on active deviceCode with different nodeId/thumbprint MUST fail with 409 Conflict
	hijackBody := `{"deviceCode":"888123456","nodeId":"rogue-node","certThumbprint":"` + fpRogue + `","deviceName":"FakePC"}`
	respHijack, err := http.Post(baseURL+"/v8/register", "application/json", bytes.NewBufferString(hijackBody))
	if err != nil {
		t.Fatal(err)
	}
	respHijack.Body.Close()
	if respHijack.StatusCode != http.StatusConflict {
		t.Fatalf("expected 409 Conflict on deviceCode hijack, got %d", respHijack.StatusCode)
	}

	// 3. Controller resolves 9-digit code -> receives pinned identity + STUN endpoints + relay ports
	respRes, err := http.Get(baseURL + "/v8/resolve?code=888123456")
	if err != nil {
		t.Fatal(err)
	}
	var resolved struct {
		OK             bool     `json:"ok"`
		NodeId         string   `json:"nodeId"`
		CertThumbprint string   `json:"certThumbprint"`
		StunEndpoints  []string `json:"stunEndpoints"`
		RelayTcpPort   int      `json:"relayTcpPort"`
		RelayUdpPort   int      `json:"relayUdpPort"`
	}
	if err := json.NewDecoder(respRes.Body).Decode(&resolved); err != nil {
		t.Fatal(err)
	}
	respRes.Body.Close()
	if !resolved.OK || resolved.NodeId != "node-host-1" || resolved.CertThumbprint != fpHost || len(resolved.StunEndpoints) != 1 || resolved.RelayTcpPort <= 0 {
		t.Fatalf("unexpected resolve payload: %+v", resolved)
	}

	// 4. Controller requests dynamic V8 room token; Host polls and receives invite immediately
	pairBody := `{"deviceCode":"888123456","controllerNodeId":"node-ctrl-1","controllerEndpoints":["198.51.100.8:60001"]}`
	respPair, err := http.Post(baseURL+"/v8/pair-session", "application/json", bytes.NewBufferString(pairBody))
	if err != nil {
		t.Fatal(err)
	}
	var pairRes struct {
		OK           bool   `json:"ok"`
		SessionToken string `json:"sessionToken"`
	}
	if err := json.NewDecoder(respPair.Body).Decode(&pairRes); err != nil {
		t.Fatal(err)
	}
	respPair.Body.Close()
	if !pairRes.OK || len(pairRes.SessionToken) != 32 {
		t.Fatalf("unexpected pair-session response: %+v", pairRes)
	}

	// Wrong thumbprint on /v8/poll MUST return 403 Forbidden
	respBadPoll, err := http.Get(baseURL + "/v8/poll?code=888123456&nodeId=node-host-1&thumbprint=" + fpRogue)
	if err != nil {
		t.Fatal(err)
	}
	respBadPoll.Body.Close()
	if respBadPoll.StatusCode != http.StatusForbidden {
		t.Fatalf("expected 403 on wrong poll thumbprint, got %d", respBadPoll.StatusCode)
	}

	respPoll, err := http.Get(baseURL + "/v8/poll?code=888123456&nodeId=node-host-1&thumbprint=" + fpHost)
	if err != nil {
		t.Fatal(err)
	}
	var pollRes struct {
		OK              bool              `json:"ok"`
		PendingSessions []v8PendingInvite `json:"pendingSessions"`
	}
	if err := json.NewDecoder(respPoll.Body).Decode(&pollRes); err != nil {
		t.Fatal(err)
	}
	respPoll.Body.Close()
	if !pollRes.OK || len(pollRes.PendingSessions) != 1 || pollRes.PendingSessions[0].SessionToken != pairRes.SessionToken {
		t.Fatalf("unexpected poll result: %+v", pollRes)
	}

	// 5. Dynamic Multi-Tenant UDP BOP8 room forwarding (Host <-> Relay <-> Client)
	tokBytes, _ := hex.DecodeString(pairRes.SessionToken)
	udpSrvAddr, _ := net.ResolveUDPAddr("udp", srv.UdpAddr())
	hostUdp, err := net.DialUDP("udp", nil, udpSrvAddr)
	if err != nil {
		t.Fatal(err)
	}
	defer hostUdp.Close()
	ctrlUdp, err := net.DialUDP("udp", nil, udpSrvAddr)
	if err != nil {
		t.Fatal(err)
	}
	defer ctrlUdp.Close()

	makeBop8 := func(role byte, body string) []byte {
		p := make([]byte, 21+len(body))
		copy(p[0:4], "BOP8")
		copy(p[4:20], tokBytes)
		p[20] = role
		copy(p[21:], body)
		return p
	}
	// Host announces UDP room binding, then Client sends payload -> Host receives exact payload
	if _, err := hostUdp.Write(makeBop8(1, "")); err != nil {
		t.Fatal(err)
	}
	time.Sleep(25 * time.Millisecond)
	if _, err := ctrlUdp.Write(makeBop8(2, "V8-UDP-PING")); err != nil {
		t.Fatal(err)
	}
	_ = hostUdp.SetReadDeadline(time.Now().Add(2 * time.Second))
	uBuf := make([]byte, 64)
	un, err := hostUdp.Read(uBuf)
	if err != nil || string(uBuf[:un]) != "V8-UDP-PING" {
		t.Fatalf("UDP BOP8 client->host failed: n=%d err=%v got=%q", un, err, string(uBuf[:un]))
	}
	if _, err := hostUdp.Write(makeBop8(1, "V8-UDP-PONG")); err != nil {
		t.Fatal(err)
	}
	_ = ctrlUdp.SetReadDeadline(time.Now().Add(2 * time.Second))
	un, err = ctrlUdp.Read(uBuf)
	if err != nil || string(uBuf[:un]) != "V8-UDP-PONG" {
		t.Fatalf("UDP BOP8 host->client failed: n=%d err=%v got=%q", un, err, string(uBuf[:un]))
	}

	// 6. Dynamic Multi-Tenant TCP BOBOR8 room pairing & bidirectional zero-copy splice
	dialRoom := func(role string) (net.Conn, error) {
		c, dErr := net.DialTimeout("tcp", srv.RelayAddr(), 2*time.Second)
		if dErr != nil {
			return nil, dErr
		}
		hs := v8TcpMagic + `{"token":"` + pairRes.SessionToken + `","role":"` + role + `"}` + "\n"
		if _, wErr := c.Write([]byte(hs)); wErr != nil {
			_ = c.Close()
			return nil, wErr
		}
		return c, nil
	}
	hostTcp, err := dialRoom("host")
	if err != nil {
		t.Fatal(err)
	}
	defer hostTcp.Close()
	ctrlTcp, err := dialRoom("client")
	if err != nil {
		t.Fatal(err)
	}
	defer ctrlTcp.Close()

	ackH := make([]byte, 3)
	ackC := make([]byte, 3)
	_ = hostTcp.SetReadDeadline(time.Now().Add(2 * time.Second))
	_ = ctrlTcp.SetReadDeadline(time.Now().Add(2 * time.Second))
	if _, err := io.ReadFull(hostTcp, ackH); err != nil || string(ackH) != "OK\n" {
		t.Fatalf("host TCP room ack failed: %q err=%v", string(ackH), err)
	}
	if _, err := io.ReadFull(ctrlTcp, ackC); err != nil || string(ackC) != "OK\n" {
		t.Fatalf("client TCP room ack failed: %q err=%v", string(ackC), err)
	}

	if _, err := ctrlTcp.Write([]byte("BOBO-V8-E2EE-TLS")); err != nil {
		t.Fatal(err)
	}
	recvH := make([]byte, 16)
	if _, err := io.ReadFull(hostTcp, recvH); err != nil || string(recvH) != "BOBO-V8-E2EE-TLS" {
		t.Fatalf("TCP room relay mismatch: %q err=%v", string(recvH), err)
	}

	snap := fetchHealth(t, srv.HealthAddr())
	if !snap.V8Rendezvous || snap.RegisteredHosts < 1 {
		t.Fatalf("expected V8 health telemetry, got %+v", snap)
	}
}

func TestV8AntiAbuseRateLimitAndEnumLockout(t *testing.T) {
	srv := NewRelayServer(RelayConfig{
		ListenAddr:              "127.0.0.1:0",
		HealthListenAddr:        "127.0.0.1:0",
		TrustProxy:              true,
		ResolvePerMinPerIP:      12,
		ResolveMissBanThreshold: 3,
		ResolveBanDuration:      30 * time.Second,
	})
	if err := srv.Start(); err != nil {
		t.Fatal(err)
	}
	defer srv.Close()

	base := "http://" + srv.HealthAddr()
	doResolve := func(ip, code string) *http.Response {
		req, _ := http.NewRequest(http.MethodGet, base+"/v8/resolve?code="+code, nil)
		req.Header.Set("X-Forwarded-For", ip)
		resp, err := http.DefaultClient.Do(req)
		if err != nil {
			t.Fatal(err)
		}
		return resp
	}

	// 3 consecutive unknown-code misses from attacker IP should trigger anti-enumeration ban
	for i := 0; i < 3; i++ {
		resp := doResolve("203.0.113.10", "999999991")
		if resp.StatusCode != http.StatusNotFound {
			t.Fatalf("miss %d expected 404, got %d", i+1, resp.StatusCode)
		}
		resp.Body.Close()
	}
	blocked := doResolve("203.0.113.10", "999999992")
	defer blocked.Body.Close()
	if blocked.StatusCode != http.StatusTooManyRequests || blocked.Header.Get("Retry-After") == "" {
		t.Fatalf("expected 429 + Retry-After after 3 enumeration misses, got status=%d retry=%q",
			blocked.StatusCode, blocked.Header.Get("Retry-After"))
	}

	// Clean IP must remain unaffected
	clean := doResolve("198.51.100.7", "999999993")
	defer clean.Body.Close()
	if clean.StatusCode != http.StatusNotFound {
		t.Fatalf("expected clean IP to receive 404 (not banned), got %d", clean.StatusCode)
	}

	snap := fetchHealth(t, srv.HealthAddr())
	if snap.EnumBlockedTotal < 1 {
		t.Fatalf("expected EnumBlockedTotal >= 1, got %+v", snap)
	}
}

func TestV8PerIPRoomQuotaAndAuthToken(t *testing.T) {
	srv := NewRelayServer(RelayConfig{
		ListenAddr:       "127.0.0.1:0",
		HealthListenAddr: "127.0.0.1:0",
		AuthToken:        "cluster-secret-v85",
		MaxRoomsPerIP:    2,
		PairPerMinPerIP:  50,
	})
	if err := srv.Start(); err != nil {
		t.Fatal(err)
	}
	defer srv.Close()

	base := "http://" + srv.HealthAddr()
	regBody := `{"deviceCode":"555666777","nodeId":"bobo-h1","certThumbprint":"` + strings.Repeat("b", 64) + `","deviceName":"H1","platform":"windows","hostPort":49810}`

	// Unauthenticated request rejected with 401
	unauth, err := http.Post(base+"/v8/register", "application/json", strings.NewReader(regBody))
	if err != nil {
		t.Fatal(err)
	}
	unauth.Body.Close()
	if unauth.StatusCode != http.StatusUnauthorized {
		t.Fatalf("expected 401 without auth token, got %d", unauth.StatusCode)
	}

	// Authenticated registration succeeds
	reqReg, _ := http.NewRequest(http.MethodPost, base+"/v8/register", strings.NewReader(regBody))
	reqReg.Header.Set("Content-Type", "application/json")
	reqReg.Header.Set("X-BoBo-Relay-Token", "cluster-secret-v85")
	respReg, err := http.DefaultClient.Do(reqReg)
	if err != nil {
		t.Fatal(err)
	}
	respReg.Body.Close()
	if respReg.StatusCode != http.StatusOK {
		t.Fatalf("expected 200 with valid auth token, got %d", respReg.StatusCode)
	}

	// 2 rooms succeed; 3rd room from same IP hits per-IP quota 429
	pairBody := `{"deviceCode":"555666777","controllerNodeId":"bobo-c1"}`
	for i := 0; i < 3; i++ {
		reqP, _ := http.NewRequest(http.MethodPost, base+"/v8/pair-session", strings.NewReader(pairBody))
		reqP.Header.Set("Content-Type", "application/json")
		reqP.Header.Set("X-BoBo-Relay-Token", "cluster-secret-v85")
		rp, err := http.DefaultClient.Do(reqP)
		if err != nil {
			t.Fatal(err)
		}
		rp.Body.Close()
		want := http.StatusOK
		if i == 2 {
			want = http.StatusTooManyRequests
		}
		if rp.StatusCode != want {
			t.Fatalf("pair attempt %d expected %d, got %d", i+1, want, rp.StatusCode)
		}
	}
}

func TestV8NativeTLSSignalingAndMetrics(t *testing.T) {
	priv, err := rsa.GenerateKey(rand.Reader, 2048)
	if err != nil {
		t.Fatal(err)
	}
	tmpl := &x509.Certificate{
		SerialNumber: big.NewInt(1),
		Subject:      pkix.Name{CommonName: "127.0.0.1"},
		IPAddresses:  []net.IP{net.ParseIP("127.0.0.1")},
		NotBefore:    time.Now().Add(-time.Hour),
		NotAfter:     time.Now().Add(24 * time.Hour),
		KeyUsage:     x509.KeyUsageDigitalSignature | x509.KeyUsageKeyEncipherment,
		ExtKeyUsage:  []x509.ExtKeyUsage{x509.ExtKeyUsageServerAuth},
	}
	der, err := x509.CreateCertificate(rand.Reader, tmpl, tmpl, &priv.PublicKey, priv)
	if err != nil {
		t.Fatal(err)
	}
	tmpDir := t.TempDir()
	certFile := filepath.Join(tmpDir, "relay.crt")
	keyFile := filepath.Join(tmpDir, "relay.key")
	_ = os.WriteFile(certFile, pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: der}), 0600)
	_ = os.WriteFile(keyFile, pem.EncodeToMemory(&pem.Block{Type: "RSA PRIVATE KEY", Bytes: x509.MarshalPKCS1PrivateKey(priv)}), 0600)

	srv := NewRelayServer(RelayConfig{
		ListenAddr:       "127.0.0.1:0",
		HealthListenAddr: "127.0.0.1:0",
		TLSCertFile:      certFile,
		TLSKeyFile:       keyFile,
		Region:           "tls-test",
	})
	if err := srv.Start(); err != nil {
		t.Fatal(err)
	}
	defer srv.Close()

	hc := &http.Client{
		Transport: &http.Transport{
			TLSClientConfig: &tls.Config{InsecureSkipVerify: true, MinVersion: tls.VersionTLS12},
		},
		Timeout: 3 * time.Second,
	}
	resp, err := hc.Get("https://" + srv.HealthAddr() + "/v8/metrics")
	if err != nil {
		t.Fatal(err)
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("expected 200 on HTTPS /v8/metrics, got %d", resp.StatusCode)
	}
	var snap HealthSnapshot
	if err := json.NewDecoder(resp.Body).Decode(&snap); err != nil {
		t.Fatal(err)
	}
	if !snap.OK || !snap.TLS || !snap.V8SignalingEnabled || snap.Region != "tls-test" {
		t.Fatalf("unexpected TLS metrics snapshot: %+v", snap)
	}
}

func TestV8TcpRoomPreservesFirstPeerPipelinedBytesAndUtf8Name(t *testing.T) {
	srv := NewRelayServer(RelayConfig{
		ListenAddr:       "127.0.0.1:0",
		HealthListenAddr: "127.0.0.1:0",
		MaxSessions:      16,
	})
	if err := srv.Start(); err != nil {
		t.Fatal(err)
	}
	defer srv.Close()

	base := "http://" + srv.HealthAddr()
	// 70 Chinese runes (> 64 runes / > 200 UTF-8 bytes) must truncate cleanly at rune boundary without invalid UTF-8
	longUtf8 := strings.Repeat("工作站", 25)
	regBody := `{"deviceCode":"777888999","nodeId":"utf8-node","certThumbprint":"` + strings.Repeat("c", 64) + `","deviceName":"` + longUtf8 + `","platform":"windows","hostPort":49810}`
	resp, err := http.Post(base+"/v8/register", "application/json", strings.NewReader(regBody))
	if err != nil {
		t.Fatal(err)
	}
	resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("register failed: %d", resp.StatusCode)
	}

	resResp, err := http.Get(base + "/v8/resolve?code=777888999")
	if err != nil {
		t.Fatal(err)
	}
	var resolved struct {
		DeviceName string `json:"deviceName"`
	}
	_ = json.NewDecoder(resResp.Body).Decode(&resolved)
	resResp.Body.Close()
	if len([]rune(resolved.DeviceName)) != 64 || !strings.HasPrefix(longUtf8, resolved.DeviceName) {
		t.Fatalf("expected valid 64-rune UTF-8 truncation, got len=%d name=%q", len([]rune(resolved.DeviceName)), resolved.DeviceName)
	}

	pairResp, err := http.Post(base+"/v8/pair-session", "application/json", strings.NewReader(`{"deviceCode":"777888999","controllerNodeId":"c1"}`))
	if err != nil {
		t.Fatal(err)
	}
	var paired struct {
		SessionToken string `json:"sessionToken"`
	}
	_ = json.NewDecoder(pairResp.Body).Decode(&paired)
	pairResp.Body.Close()

	// Peer 1 connects first and pipelines "FIRST-PIPELINE" right after the handshake newline in a single TCP write
	c1, err := net.DialTimeout("tcp", srv.RelayAddr(), 2*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	defer c1.Close()
	hs1 := v8TcpMagic + `{"token":"` + paired.SessionToken + `","role":"host"}` + "\n" + "FIRST-PIPELINE"
	if _, err := c1.Write([]byte(hs1)); err != nil {
		t.Fatal(err)
	}
	time.Sleep(40 * time.Millisecond)

	c2, err := net.DialTimeout("tcp", srv.RelayAddr(), 2*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	defer c2.Close()
	hs2 := v8TcpMagic + `{"token":"` + paired.SessionToken + `","role":"client"}` + "\n" + "SECOND-PIPE"
	if _, err := c2.Write([]byte(hs2)); err != nil {
		t.Fatal(err)
	}

	_ = c1.SetReadDeadline(time.Now().Add(2 * time.Second))
	_ = c2.SetReadDeadline(time.Now().Add(2 * time.Second))
	wantC2 := "OK\nFIRST-PIPELINE"
	gotC2 := make([]byte, len(wantC2))
	if _, err := io.ReadFull(c2, gotC2); err != nil {
		t.Fatalf("c2 read failed: %v", err)
	}
	if string(gotC2) != wantC2 {
		t.Fatalf("peer1 pipelined bytes lost: got %q want %q", string(gotC2), wantC2)
	}
	wantC1 := "OK\nSECOND-PIPE"
	gotC1 := make([]byte, len(wantC1))
	if _, err := io.ReadFull(c1, gotC1); err != nil {
		t.Fatalf("c1 read failed: %v", err)
	}
	if string(gotC1) != wantC1 {
		t.Fatalf("peer2 pipelined bytes lost: got %q want %q", string(gotC1), wantC1)
	}
}

func TestV8AbuseGuardBoundedIpTracking(t *testing.T) {
	guard := newV8AbuseGuard(RelayConfig{})
	now := time.Now()
	for i := 0; i < v8MaxTrackedIPs+256; i++ {
		ip := "10." + strconv.Itoa((i>>16)&0xFF) + "." + strconv.Itoa((i>>8)&0xFF) + "." + strconv.Itoa(i&0xFF)
		guard.allowResolve(ip, now.Add(time.Duration(i)*time.Millisecond))
	}
	guard.mu.Lock()
	tracked := len(guard.ips)
	guard.mu.Unlock()
	if tracked > v8MaxTrackedIPs {
		t.Fatalf("abuse guard map exceeded hard bound: got %d > %d", tracked, v8MaxTrackedIPs)
	}
}

func TestBopQStatelessUdpQualityProbe(t *testing.T) {
	srv := NewRelayServer(RelayConfig{
		ListenAddr:       "127.0.0.1:0",
		UDPListenAddr:    "127.0.0.1:0",
		HealthListenAddr: "127.0.0.1:0",
		MaxSessions:      10,
		MaxUdpSessions:   10,
		Region:           "cn-east",
		ISP:              "bgp",
	})
	if err := srv.Start(); err != nil {
		t.Fatal(err)
	}
	defer srv.Close()

	snap := fetchHealth(t, srv.HealthAddr())
	if !snap.UDPProbeSupported || snap.ISP != "bgp" || snap.TCPPort <= 0 {
		t.Fatalf("expected udpProbeSupported=true, isp=bgp, tcpPort>0, got %+v", snap)
	}

	conn, err := net.DialTimeout("udp", srv.UdpAddr(), 2*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	defer conn.Close()

	var req [v8UdpProbeReqBytes]byte
	copy(req[0:4], v8UdpProbeMagic)
	binary.LittleEndian.PutUint32(req[4:8], 42)
	binary.LittleEndian.PutUint64(req[8:16], 1234567890)
	if _, err := conn.Write(req[:]); err != nil {
		t.Fatal(err)
	}
	_ = conn.SetReadDeadline(time.Now().Add(2 * time.Second))
	var resp [64]byte
	n, err := conn.Read(resp[:])
	if err != nil {
		t.Fatal(err)
	}
	if n != v8UdpProbeRespBytes || string(resp[0:4]) != v8UdpProbeMagic {
		t.Fatalf("unexpected BOPQ response: len=%d magic=%q", n, string(resp[0:4]))
	}
	if gotSeq := binary.LittleEndian.Uint32(resp[4:8]); gotSeq != 42 {
		t.Fatalf("BOPQ seq mismatch: got %d want 42", gotSeq)
	}
	if gotStamp := binary.LittleEndian.Uint64(resp[8:16]); gotStamp != 1234567890 {
		t.Fatalf("BOPQ stamp mismatch: got %d want 1234567890", gotStamp)
	}
	if resp[17] != 1 {
		t.Fatalf("expected accepting=1 while healthy, got %d", resp[17])
	}

	// Drain mode must reflect accepting=0 in BOPQ echo immediately
	srv.SetAccepting(false)
	binary.LittleEndian.PutUint32(req[4:8], 43)
	if _, err := conn.Write(req[:]); err != nil {
		t.Fatal(err)
	}
	_ = conn.SetReadDeadline(time.Now().Add(2 * time.Second))
	n, err = conn.Read(resp[:])
	if err != nil || n != v8UdpProbeRespBytes || resp[17] != 0 {
		t.Fatalf("expected accepting=0 in drain BOPQ echo, got n=%d acc=%d err=%v", n, resp[17], err)
	}
}

func TestV8UdpRoomCapacityAccountingAndAdmission(t *testing.T) {
	srv := NewRelayServer(RelayConfig{
		ListenAddr:       "127.0.0.1:0",
		UDPListenAddr:    "127.0.0.1:0",
		HealthListenAddr: "127.0.0.1:0",
		MaxSessions:      10,
		MaxUdpSessions:   1,
	})
	if err := srv.Start(); err != nil {
		t.Fatal(err)
	}
	defer srv.Close()

	base := "http://" + srv.HealthAddr()
	fp := strings.Repeat("a", 64)
	regBody := `{"deviceCode":"555666777","nodeId":"host-cap","certThumbprint":"` + fp + `","deviceName":"CapHost","endpoints":["127.0.0.1:49810"]}`
	resp, err := http.Post(base+"/v8/register", "application/json", strings.NewReader(regBody))
	if err != nil || resp.StatusCode != http.StatusOK {
		t.Fatalf("register failed: err=%v resp=%v", err, resp)
	}
	_ = resp.Body.Close()

	pair := func() string {
		r, pErr := http.Post(base+"/v8/pair-session", "application/json", strings.NewReader(`{"deviceCode":"555666777","controllerNodeId":"cli-1"}`))
		if pErr != nil || r.StatusCode != http.StatusOK {
			t.Fatalf("pair-session failed: err=%v resp=%v", pErr, r)
		}
		defer r.Body.Close()
		var out struct {
			OK           bool   `json:"ok"`
			SessionToken string `json:"sessionToken"`
		}
		if dErr := json.NewDecoder(r.Body).Decode(&out); dErr != nil || !out.OK || len(out.SessionToken) != 32 {
			t.Fatalf("invalid pair response: %+v err=%v", out, dErr)
		}
		return out.SessionToken
	}

	tok1 := pair()
	tok2 := pair()

	buildBop8 := func(tokHex string, role byte, body string) []byte {
		tokBin, _ := hex.DecodeString(tokHex)
		pkt := make([]byte, v8UdpHeaderBytes+len(body))
		copy(pkt[0:4], v8UdpMagic)
		copy(pkt[4:20], tokBin)
		pkt[20] = role
		copy(pkt[21:], body)
		return pkt
	}

	uHost, err := net.DialTimeout("udp", srv.UdpAddr(), 2*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	defer uHost.Close()
	uCli, err := net.DialTimeout("udp", srv.UdpAddr(), 2*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	defer uCli.Close()

	// Room 1 activates UDP slot (1/1) -> must show ActiveUdpSessions=1, V8UdpRooms=1, Accepting=false
	_, _ = uHost.Write(buildBop8(tok1, 1, ""))
	_, _ = uCli.Write(buildBop8(tok1, 2, "PING1"))
	time.Sleep(40 * time.Millisecond)

	snap1 := fetchHealth(t, srv.HealthAddr())
	if snap1.ActiveUdpSessions != 1 || snap1.V8UdpRooms != 1 || snap1.Accepting {
		t.Fatalf("expected activeUdpSessions=1, v8UdpRooms=1, accepting=false at cap=1, got %+v", snap1)
	}

	// Room 2 attempts UDP while cap=1 is saturated -> must be dropped and not exceed cap
	_, _ = uHost.Write(buildBop8(tok2, 1, "BLOCKED"))
	time.Sleep(40 * time.Millisecond)
	snap2 := fetchHealth(t, srv.HealthAddr())
	if snap2.V8UdpRooms != 1 || snap2.UdpDroppedPackets < 1 {
		t.Fatalf("expected 2nd V8 UDP room shed at maxUdpSessions=1, got %+v", snap2)
	}

	// Splice & close room 1 TCP -> must release V8 UDP slot back to 0!
	t1, _ := net.DialTimeout("tcp", srv.RelayAddr(), 2*time.Second)
	t2, _ := net.DialTimeout("tcp", srv.RelayAddr(), 2*time.Second)
	_, _ = t1.Write([]byte(v8TcpMagic + `{"token":"` + tok1 + `","role":"host"}` + "\n"))
	_, _ = t2.Write([]byte(v8TcpMagic + `{"token":"` + tok1 + `","role":"client"}` + "\n"))
	okBuf := make([]byte, 3)
	_ = t1.SetReadDeadline(time.Now().Add(2 * time.Second))
	_, _ = io.ReadFull(t1, okBuf)
	_ = t1.Close()
	_ = t2.Close()

	deadline := time.Now().Add(2 * time.Second)
	for time.Now().Before(deadline) {
		if s := fetchHealth(t, srv.HealthAddr()); s.V8UdpRooms == 0 && s.ActiveUdpSessions == 0 && s.Accepting {
			return
		}
		time.Sleep(25 * time.Millisecond)
	}
	t.Fatalf("V8 UDP room slot not released after room close: %+v", fetchHealth(t, srv.HealthAddr()))
}

func TestV8NodesDirectoryAndIspTags(t *testing.T) {
	peers := parsePeerNodeSpecs("10.0.0.2:49810@cn-south/cmcc, 10.0.0.3:49810@hk/bgp")
	if len(peers) != 2 || peers[0].Region != "cn-south" || peers[0].ISP != "cmcc" || peers[1].Region != "hk" {
		t.Fatalf("unexpected parsed peers: %+v", peers)
	}

	srv := NewRelayServer(RelayConfig{
		ListenAddr:       "127.0.0.1:0",
		UDPListenAddr:    "127.0.0.1:0",
		STUNListenAddr:   "127.0.0.1:0",
		HealthListenAddr: "127.0.0.1:0",
		AuthToken:        "cluster-secret",
		Region:           "cn-north",
		ISP:              "bgp",
		PublicHost:       "relay-bj.example.com",
		NodeName:         "华北 BGP-1",
		PeerNodes:        peers,
	})
	if err := srv.Start(); err != nil {
		t.Fatal(err)
	}
	defer srv.Close()

	// Must reject unauthorized request
	unauth, err := http.Get("http://" + srv.HealthAddr() + "/v8/nodes")
	if err != nil {
		t.Fatal(err)
	}
	_ = unauth.Body.Close()
	if unauth.StatusCode != http.StatusUnauthorized {
		t.Fatalf("expected 401 without auth token, got %d", unauth.StatusCode)
	}

	req, _ := http.NewRequest(http.MethodGet, "http://"+srv.HealthAddr()+"/v8/nodes", nil)
	req.Header.Set("X-BoBo-Relay-Token", "cluster-secret")
	resp, err := http.DefaultClient.Do(req)
	if err != nil || resp.StatusCode != http.StatusOK {
		t.Fatalf("authorized /v8/nodes failed: err=%v resp=%v", err, resp)
	}
	defer resp.Body.Close()

	var body struct {
		OK    bool                  `json:"ok"`
		Nodes []RelayNodeDescriptor `json:"nodes"`
	}
	if err := json.NewDecoder(resp.Body).Decode(&body); err != nil {
		t.Fatal(err)
	}
	if !body.OK || len(body.Nodes) != 3 {
		t.Fatalf("expected 3 directory nodes (self+2 peers), got %+v", body)
	}
	if body.Nodes[0].Host != "relay-bj.example.com" || body.Nodes[0].Region != "cn-north" || body.Nodes[0].ISP != "bgp" || body.Nodes[0].UDPPort <= 0 {
		t.Fatalf("unexpected self descriptor: %+v", body.Nodes[0])
	}
}
