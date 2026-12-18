package main

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/url"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"tailscale.com/net/netmon"
	"tailscale.com/net/netns"
)

func TestSanitizeHostname(t *testing.T) {
	cases := map[string]string{
		"":                    "bobo-node",
		"WORKSTATION-01":      "bobo-workstation-01",
		"BoBo-Laptop":         "bobo-laptop",
		"My_Home PC.local":    "bobo-my-home-pc-local",
		"VeryLongComputerNameThatExceedsMaximumTailscaleLength": "bobo-verylongcomputernamethatexce",
	}
	for input, want := range cases {
		if len(want) > 32 {
			want = want[:32]
		}
		got := sanitizeHostname(input)
		if got != want {
			t.Fatalf("sanitizeHostname(%q) = %q, want %q", input, got, want)
		}
	}
}

func TestAllowedTailnetDestination(t *testing.T) {
	known := map[string]bool{
		"home-pc":                  true,
		"home-pc.tailnet.ts.net":   true,
	}
	allowed := []string{
		"100.64.0.12",
		"100.127.255.254",
		"fd7a:115c:a1e0::1234",
		"[fd7a:115c:a1e0::1234]",
		"laptop.example.ts.net",
		"laptop.example.ts.net.",
		"HOME-PC",
	}
	for _, h := range allowed {
		if !isAllowedTailnetHost(h, known) {
			t.Fatalf("expected tailnet host %q to be allowed", h)
		}
	}
	blocked := []string{
		"",
		"127.0.0.1",
		"192.168.1.5",
		"10.0.0.1",
		"8.8.8.8",
		"google.com",
		"unknown-host",
	}
	for _, h := range blocked {
		if isAllowedTailnetHost(h, known) {
			t.Fatalf("expected non-tailnet host %q to be rejected", h)
		}
	}
}

func TestSocks5RejectsBadTokenAndNonTailnet(t *testing.T) {
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()

	port, ln, err := startSocks5Server(
		ctx,
		"good-token",
		func(context.Context, string) (net.Conn, error) {
			return nil, fmt.Errorf("unexpected dial")
		},
		func(h string) bool { return isAllowedTailnetHost(h, nil) },
	)
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()

	// 1. Bad token must fail subnegotiation
	c1, err := net.DialTimeout("tcp", fmt.Sprintf("127.0.0.1:%d", port), 2*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	defer c1.Close()
	_, _ = c1.Write([]byte{0x05, 0x01, 0x02})
	buf := make([]byte, 2)
	if _, err := io.ReadFull(c1, buf); err != nil || buf[1] != 0x02 {
		t.Fatalf("unexpected method reply: %v %x", err, buf)
	}
	badAuth := []byte{0x01, 0x04, 'b', 'o', 'b', 'o', 0x03, 'b', 'a', 'd'}
	_, _ = c1.Write(badAuth)
	if _, err := io.ReadFull(c1, buf); err != nil || buf[1] == 0x00 {
		t.Fatalf("expected auth rejection, got %x err=%v", buf, err)
	}

	// 2. Valid token + non-tailnet IP must be denied (reply 0x02)
	c2, err := net.DialTimeout("tcp", fmt.Sprintf("127.0.0.1:%d", port), 2*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	defer c2.Close()
	_, _ = c2.Write([]byte{0x05, 0x01, 0x02})
	if _, err := io.ReadFull(c2, buf); err != nil {
		t.Fatal(err)
	}
	goodAuth := append([]byte{0x01, 0x04, 'b', 'o', 'b', 'o', byte(len("good-token"))}, []byte("good-token")...)
	_, _ = c2.Write(goodAuth)
	if _, err := io.ReadFull(c2, buf); err != nil || buf[1] != 0x00 {
		t.Fatalf("expected auth success, got %x", buf)
	}
	_, _ = c2.Write([]byte{0x05, 0x01, 0x00, 0x01, 192, 168, 1, 50, 0x1F, 0x90})
	rep := make([]byte, 10)
	if _, err := io.ReadFull(c2, rep); err != nil || rep[1] != 0x02 {
		t.Fatalf("expected non-tailnet denial 0x02, got %x err=%v", rep, err)
	}
}

func TestRunSelfTest(t *testing.T) {
	if err := runSelfTest(); err != nil {
		t.Fatalf("runSelfTest failed: %v", err)
	}
}

func TestControlAuthAndStatusEncoding(t *testing.T) {
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	mgr := newTsManager(ctx, cancel, "", "my-pc", defaultForwardTarget, "tok123")
	mgr.socksPort = 51234
	mgr.controlPort = 51235
	mux := buildControlMux("tok123", mgr, func(context.Context) StatusDTO {
		return StatusDTO{
			BackendState:   "NeedsLogin",
			AuthURL:        "https://login.tailscale.com/a/example",
			SelfHostName:   "bobo-my-pc",
			ControlPort:    51235,
			SocksPort:      51234,
			Listening49810: false,
			Peers: []PeerDTO{
				{ID: "p1", HostName: "macbook", DNSName: "macbook.ts.net", OS: "macOS", IPv4: "100.64.0.99", Online: true},
			},
		}
	})

	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	srv := &http.Server{Handler: mux}
	go func() { _ = srv.Serve(ln) }()
	defer srv.Close()

	req, _ := http.NewRequest(http.MethodGet, "http://"+ln.Addr().String()+"/status", nil)
	req.Header.Set("X-BoBo-Token", "tok123")
	resp, err := http.DefaultClient.Do(req)
	if err != nil {
		t.Fatal(err)
	}
	defer resp.Body.Close()
	raw, _ := io.ReadAll(resp.Body)
	if !strings.Contains(string(raw), "login.tailscale.com") {
		t.Fatalf("missing authUrl in response: %s", string(raw))
	}
	var decoded StatusDTO
	if err := json.NewDecoder(bytes.NewReader(raw)).Decode(&decoded); err != nil {
		t.Fatal(err)
	}
	if decoded.BackendState != "NeedsLogin" || len(decoded.Peers) != 1 || decoded.Peers[0].OS != "macOS" {
		t.Fatalf("unexpected decoded status: %+v", decoded)
	}
}

func TestHasExistingState(t *testing.T) {
	dir := t.TempDir()
	if hasExistingState(dir) {
		t.Fatalf("expected empty dir to report false")
	}
	stateFile := filepath.Join(dir, "tailscaled.state")
	if err := os.WriteFile(stateFile, []byte("small"), 0o600); err != nil {
		t.Fatal(err)
	}
	if hasExistingState(dir) {
		t.Fatalf("expected tiny state file to report false")
	}
	if err := os.WriteFile(stateFile, []byte("valid-saved-tsnet-state-payload"), 0o600); err != nil {
		t.Fatal(err)
	}
	if !hasExistingState(dir) {
		t.Fatalf("expected valid state file to report true")
	}
	flagFile := filepath.Join(dir, incompleteLoginFlagName)
	if err := os.WriteFile(flagFile, []byte("pending"), 0o600); err != nil {
		t.Fatal(err)
	}
	if hasExistingState(dir) {
		t.Fatalf("expected incomplete_login.flag to suppress hasExistingState")
	}
	clearIncompleteLoginFlag(dir)
	if !hasExistingState(dir) {
		t.Fatalf("expected clearing incomplete_login.flag to restore hasExistingState")
	}
}

func TestControlLogoutClearsStateDir(t *testing.T) {
	stateDir := t.TempDir()
	if err := os.WriteFile(filepath.Join(stateDir, "tailscaled.state"), []byte("saved-state-data-012345"), 0o600); err != nil {
		t.Fatal(err)
	}
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	mgr := newTsManager(ctx, cancel, stateDir, "my-pc", defaultForwardTarget, "tok123")
	mux := buildControlMux("tok123", mgr, nil)

	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	srv := &http.Server{Handler: mux}
	go func() { _ = srv.Serve(ln) }()
	defer srv.Close()

	req, _ := http.NewRequest(http.MethodPost, "http://"+ln.Addr().String()+"/logout", nil)
	req.Header.Set("X-BoBo-Token", "tok123")
	resp, err := http.DefaultClient.Do(req)
	if err != nil {
		t.Fatal(err)
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("expected 200 OK from /logout, got %d", resp.StatusCode)
	}
	var out map[string]any
	if err := json.NewDecoder(resp.Body).Decode(&out); err != nil {
		t.Fatal(err)
	}
	if okVal, _ := out["ok"].(bool); !okVal {
		t.Fatalf("expected ok=true from /logout, got %v", out)
	}
	if hasExistingState(stateDir) {
		t.Fatalf("expected stateDir to be cleared after /logout")
	}
}

func TestDeriveUdpForwardTarget(t *testing.T) {
	if got := deriveUdpForwardTarget("127.0.0.1:49810"); got != "127.0.0.1:49811" {
		t.Fatalf("expected 127.0.0.1:49811, got %q", got)
	}
	if got := deriveUdpForwardTarget("[::1]:50000"); got != "[::1]:50001" {
		t.Fatalf("expected [::1]:50001, got %q", got)
	}
}

func TestUdpBridgeRelayAndAuth(t *testing.T) {
	echoUdp, err := net.ListenUDP("udp", &net.UDPAddr{IP: net.ParseIP("127.0.0.1"), Port: 0})
	if err != nil {
		t.Fatal(err)
	}
	defer echoUdp.Close()
	go func() {
		buf := make([]byte, 2048)
		for {
			n, peer, rErr := echoUdp.ReadFromUDP(buf)
			if rErr != nil {
				return
			}
			_, _ = echoUdp.WriteToUDP(buf[:n], peer)
		}
	}()

	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	mgr := newTsManager(ctx, cancel, "", "udp-pc", defaultForwardTarget, "tok-udp")
	mgr.udpDialFn = func(_ context.Context, _ string) (net.Conn, error) {
		return net.Dial("udp", echoUdp.LocalAddr().String())
	}
	mux := buildControlMux("tok-udp", mgr, nil)
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	srv := &http.Server{Handler: mux}
	go func() { _ = srv.Serve(ln) }()
	defer srv.Close()

	// 1. Non-tailnet destination must return 403 Forbidden
	badReq, _ := http.NewRequest(http.MethodPost,
		"http://"+ln.Addr().String()+"/udp-bridge?peerIp=192.168.1.50&remotePort=49811&localPort=40000", nil)
	badReq.Header.Set("X-BoBo-Token", "tok-udp")
	badResp, err := http.DefaultClient.Do(badReq)
	if err != nil {
		t.Fatal(err)
	}
	_ = badResp.Body.Close()
	if badResp.StatusCode != http.StatusForbidden {
		t.Fatalf("expected 403 Forbidden for LAN peerIp, got %d", badResp.StatusCode)
	}

	// 2. Valid tailnet peer relays UDP packets bidirectionally via local bridgePort
	clientUdp, err := net.ListenUDP("udp", &net.UDPAddr{IP: net.ParseIP("127.0.0.1"), Port: 0})
	if err != nil {
		t.Fatal(err)
	}
	defer clientUdp.Close()
	clientPort := clientUdp.LocalAddr().(*net.UDPAddr).Port

	openReq, _ := http.NewRequest(http.MethodPost,
		fmt.Sprintf("http://%s/udp-bridge?peerIp=100.64.0.12&remotePort=49811&localPort=%d", ln.Addr().String(), clientPort), nil)
	openReq.Header.Set("X-BoBo-Token", "tok-udp")
	openResp, err := http.DefaultClient.Do(openReq)
	if err != nil {
		t.Fatal(err)
	}
	defer openResp.Body.Close()
	if openResp.StatusCode != http.StatusOK {
		t.Fatalf("expected 200 OK from POST /udp-bridge, got %d", openResp.StatusCode)
	}
	var openOut struct {
		OK         bool `json:"ok"`
		BridgePort int  `json:"bridgePort"`
	}
	if err := json.NewDecoder(openResp.Body).Decode(&openOut); err != nil {
		t.Fatal(err)
	}
	if !openOut.OK || openOut.BridgePort <= 0 {
		t.Fatalf("unexpected openOut: %+v", openOut)
	}

	bridgeAddr := &net.UDPAddr{IP: net.ParseIP("127.0.0.1"), Port: openOut.BridgePort}
	want := []byte("BOBO-TSNET-UDP-OK")
	if _, err := clientUdp.WriteToUDP(want, bridgeAddr); err != nil {
		t.Fatal(err)
	}
	_ = clientUdp.SetReadDeadline(time.Now().Add(2 * time.Second))
	got := make([]byte, 128)
	n, _, err := clientUdp.ReadFromUDP(got)
	if err != nil {
		t.Fatal(err)
	}
	if string(got[:n]) != string(want) {
		t.Fatalf("udp bridge echo mismatch: got %q want %q", string(got[:n]), string(want))
	}

	// 2b. Burst excess packets while remote Write temporarily stalls -> bridge bounds queue without deadlocking
	stallMgr := newTsManager(ctx, cancel, "", "udp-stall", defaultForwardTarget, "tok-udp")
	var stallRelease = make(chan struct{})
	stallMgr.udpDialFn = func(_ context.Context, _ string) (net.Conn, error) {
		d, dErr := net.Dial("udp", echoUdp.LocalAddr().String())
		if dErr != nil {
			return nil, dErr
		}
		return &slowTimeoutConn{
			inner:   d,
			release: stallRelease,
		}, nil
	}
	stallBridgePort, sErr := stallMgr.openUdpBridge(ctx, "100.64.0.12", 49811, clientPort)
	if sErr != nil {
		t.Fatal(sErr)
	}
	stallAddr := &net.UDPAddr{IP: net.ParseIP("127.0.0.1"), Port: stallBridgePort}
	for i := 0; i < 256; i++ {
		_, _ = clientUdp.WriteToUDP([]byte(fmt.Sprintf("BURST-%03d", i)), stallAddr)
	}
	time.Sleep(80 * time.Millisecond)
	close(stallRelease)
	_, _ = clientUdp.WriteToUDP([]byte("AFTER-STALL"), stallAddr)
	_ = clientUdp.SetReadDeadline(time.Now().Add(2 * time.Second))
	gotAfterStall := false
	for tries := 0; tries < 192; tries++ {
		n2, _, rErr2 := clientUdp.ReadFromUDP(got)
		if rErr2 != nil {
			break
		}
		if string(got[:n2]) == "AFTER-STALL" {
			gotAfterStall = true
			break
		}
	}
	if !gotAfterStall {
		t.Fatalf("udp bridge stalled or deadlocked after burst overflow")
	}
	_ = stallMgr.closeUdpBridge(stallBridgePort)

	// 3. DELETE /udp-bridge closes cleanly
	delReq, _ := http.NewRequest(http.MethodDelete,
		fmt.Sprintf("http://%s/udp-bridge?port=%d", ln.Addr().String(), openOut.BridgePort), nil)
	delReq.Header.Set("X-BoBo-Token", "tok-udp")
	delResp, err := http.DefaultClient.Do(delReq)
	if err != nil {
		t.Fatal(err)
	}
	_ = delResp.Body.Close()
	if delResp.StatusCode != http.StatusOK {
		t.Fatalf("expected 200 OK from DELETE /udp-bridge, got %d", delResp.StatusCode)
	}
}

func TestPickPreferredWireGuardPortAndPeerAddrsJson(t *testing.T) {
	port := pickPreferredWireGuardPort()
	if port != 0 && port != 49813 {
		t.Fatalf("unexpected preferred WireGuard port: %d", port)
	}
	dto := PeerDTO{
		ID:       "n1",
		HostName: "host",
		Addrs:    []string{"[2409:8a00::1]:49813", "192.168.1.10:49813"},
	}
	raw, err := json.Marshal(dto)
	if err != nil {
		t.Fatal(err)
	}
	if !strings.Contains(string(raw), `"addrs":["[2409:8a00::1]:49813","192.168.1.10:49813"]`) {
		t.Fatalf("PeerDTO addrs missing in JSON: %s", string(raw))
	}
}

func TestControlMuxForwardTargetUpdate(t *testing.T) {
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	mgr := newTsManager(ctx, cancel, "", "fwd-pc", defaultForwardTarget, "tok-fwd")
	mux := buildControlMux("tok-fwd", mgr, nil)

	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	srv := &http.Server{Handler: mux}
	go func() { _ = srv.Serve(ln) }()
	defer srv.Close()

	baseURL := "http://" + ln.Addr().String()

	// 1. Unauthorized must fail with 401
	unauthReq, _ := http.NewRequest(http.MethodPost, baseURL+"/forward-target?port=49823", nil)
	unauthResp, err := http.DefaultClient.Do(unauthReq)
	if err != nil {
		t.Fatal(err)
	}
	_ = unauthResp.Body.Close()
	if unauthResp.StatusCode != http.StatusUnauthorized {
		t.Fatalf("expected 401 without token, got %d", unauthResp.StatusCode)
	}

	// 2. Invalid port must return 400
	badReq, _ := http.NewRequest(http.MethodPost, baseURL+"/forward-target?port=0", nil)
	badReq.Header.Set("X-BoBo-Token", "tok-fwd")
	badResp, err := http.DefaultClient.Do(badReq)
	if err != nil {
		t.Fatal(err)
	}
	_ = badResp.Body.Close()
	if badResp.StatusCode != http.StatusBadRequest {
		t.Fatalf("expected 400 for invalid port, got %d", badResp.StatusCode)
	}

	// 3. Valid port updates both TCP and UDP targets cleanly
	okReq, _ := http.NewRequest(http.MethodPost, baseURL+"/forward-target?port=49823", nil)
	okReq.Header.Set("X-BoBo-Token", "tok-fwd")
	okResp, err := http.DefaultClient.Do(okReq)
	if err != nil {
		t.Fatal(err)
	}
	defer okResp.Body.Close()
	if okResp.StatusCode != http.StatusOK {
		t.Fatalf("expected 200 OK from /forward-target, got %d", okResp.StatusCode)
	}
	var out struct {
		OK               bool   `json:"ok"`
		ForwardTarget    string `json:"forwardTarget"`
		UdpForwardTarget string `json:"udpForwardTarget"`
	}
	if err := json.NewDecoder(okResp.Body).Decode(&out); err != nil {
		t.Fatal(err)
	}
	if !out.OK || out.ForwardTarget != "127.0.0.1:49823" || out.UdpForwardTarget != "127.0.0.1:49824" {
		t.Fatalf("unexpected /forward-target output: %+v", out)
	}
	gotTcp, gotUdp := mgr.getForwardTargets()
	if gotTcp != "127.0.0.1:49823" || gotUdp != "127.0.0.1:49824" {
		t.Fatalf("manager forward targets not updated: tcp=%q udp=%q", gotTcp, gotUdp)
	}

	// 4. Explicit udpPort parameter overrides derived port when host UDP bound to an independent fallback port
	expReq, _ := http.NewRequest(http.MethodPost, baseURL+"/forward-target?port=49823&udpPort=55123", nil)
	expReq.Header.Set("X-BoBo-Token", "tok-fwd")
	expResp, err := http.DefaultClient.Do(expReq)
	if err != nil {
		t.Fatal(err)
	}
	defer expResp.Body.Close()
	if expResp.StatusCode != http.StatusOK {
		t.Fatalf("expected 200 OK with explicit udpPort, got %d", expResp.StatusCode)
	}
	var expOut struct {
		OK               bool   `json:"ok"`
		ForwardTarget    string `json:"forwardTarget"`
		UdpForwardTarget string `json:"udpForwardTarget"`
	}
	if err := json.NewDecoder(expResp.Body).Decode(&expOut); err != nil {
		t.Fatal(err)
	}
	if !expOut.OK || expOut.ForwardTarget != "127.0.0.1:49823" || expOut.UdpForwardTarget != "127.0.0.1:55123" {
		t.Fatalf("unexpected explicit udpPort output: %+v", expOut)
	}
}

type timeoutNetErr struct{}

func (timeoutNetErr) Error() string   { return "i/o timeout" }
func (timeoutNetErr) Timeout() bool   { return true }
func (timeoutNetErr) Temporary() bool { return true }

type slowTimeoutConn struct {
	release chan struct{}
	inner   net.Conn
}

func (c *slowTimeoutConn) Read(b []byte) (int, error) {
	return c.inner.Read(b)
}

func (c *slowTimeoutConn) Write(b []byte) (int, error) {
	select {
	case <-c.release:
		return c.inner.Write(b)
	default:
		time.Sleep(15 * time.Millisecond)
		return 0, timeoutNetErr{}
	}
}

func (c *slowTimeoutConn) Close() error {
	if c.inner != nil {
		return c.inner.Close()
	}
	return nil
}

func (c *slowTimeoutConn) LocalAddr() net.Addr              { return &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: 1} }
func (c *slowTimeoutConn) RemoteAddr() net.Addr             { return &net.UDPAddr{IP: net.IPv4(100, 64, 0, 12), Port: 49811} }
func (c *slowTimeoutConn) SetDeadline(time.Time) error      { return nil }
func (c *slowTimeoutConn) SetReadDeadline(time.Time) error  { return nil }
func (c *slowTimeoutConn) SetWriteDeadline(time.Time) error { return nil }

func TestShouldUseSystemProxySplitHorizon(t *testing.T) {
	directUrls := []string{
		"https://derp4b.tailscale.com/",
		"https://derp20b.tailscale.com/derp",
		"https://103.21.244.1/derp",
		"https://[2409:8900::1]:443/",
		"https://bobo-laptop.tail0b2cf3.ts.net/",
		"http://127.0.0.1:49813/",
	}
	for _, raw := range directUrls {
		u, err := url.Parse(raw)
		if err != nil {
			t.Fatal(err)
		}
		if shouldUseSystemProxy(u) {
			t.Fatalf("expected direct bypass for %s", raw)
		}
		req := &http.Request{URL: u}
		p, err := boboSmartProxyFromEnv(req)
		if err != nil || p != nil {
			t.Fatalf("expected nil proxy for %s, got %v (%v)", raw, p, err)
		}
	}

	proxyUrls := []string{
		"https://controlplane.tailscale.com/ts2021",
		"https://login.tailscale.com/a/test",
		"https://log.tailscale.io/c/tailnode",
	}
	for _, raw := range proxyUrls {
		u, err := url.Parse(raw)
		if err != nil {
			t.Fatal(err)
		}
		if !shouldUseSystemProxy(u) {
			t.Fatalf("expected controlplane/login proxy eligibility for %s", raw)
		}
	}

	// Dead loopback proxy (e.g. closed Clash on 127.0.0.1) must fall back to direct (nil),
	// whereas a live local listener must be preserved.
	liveLn, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	liveURL, _ := url.Parse("http://" + liveLn.Addr().String())
	if got := filterDeadLoopbackProxy(liveURL); got == nil {
		t.Fatalf("expected live loopback proxy %s to be preserved", liveURL)
	}
	deadAddr := liveLn.Addr().String()
	_ = liveLn.Close()
	// Clear cache entry so deadAddr is freshly probed after closing listener
	proxyProbeMu.Lock()
	delete(proxyProbeCache, deadAddr)
	proxyProbeMu.Unlock()
	deadURL, _ := url.Parse("http://" + deadAddr)
	if got := filterDeadLoopbackProxy(deadURL); got != nil {
		t.Fatalf("expected dead loopback proxy %s to fall back to nil, got %v", deadURL, got)
	}
}

func TestTransientLocalUdpErrorAndKeepAlive(t *testing.T) {
	if !isTransientLocalUdpError(timeoutNetErr{}) {
		t.Fatalf("expected timeout error to be transient")
	}
	if !isTransientLocalUdpError(errors.New("wsarecvfrom: An existing connection was forcibly closed by the remote host")) {
		t.Fatalf("expected Windows WSAECONNRESET message to be transient")
	}
	if isTransientLocalUdpError(io.EOF) {
		t.Fatalf("expected io.EOF not to be transient")
	}
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	c, err := net.DialTimeout("tcp", ln.Addr().String(), time.Second)
	if err != nil {
		t.Fatal(err)
	}
	defer c.Close()
	enableTcpKeepAlive(c)
}

func TestNetnsDisabledAndAdaptiveDerpProxyFallback(t *testing.T) {
	// Pure userspace tsnet must keep netns disabled so Windows IP_UNICAST_IF never pins DERP/UDP to a dead lower-metric NIC.
	lc := netns.Listener(func(string, ...any) {}, &netmon.Monitor{})
	if lc.Control != nil {
		t.Fatalf("expected netns.Listener Control to be nil when netns is disabled")
	}

	derpFailStreak.Store(0)
	derpProxyFallbackUntilUnix.Store(0)
	t.Cleanup(func() {
		derpFailStreak.Store(0)
		derpProxyFallbackUntilUnix.Store(0)
	})

	derpURL, _ := url.Parse("https://derp20c.tailscale.com/derp")
	ipURL, _ := url.Parse("https://205.147.105.30/derp")
	if shouldUseSystemProxyWithDerpFallback(derpURL, false) {
		t.Fatalf("expected DERP direct-first when fallback is inactive")
	}
	if !shouldUseSystemProxyWithDerpFallback(derpURL, true) {
		t.Fatalf("expected DERP to use proxy when fallback is active")
	}
	if shouldUseSystemProxyWithDerpFallback(ipURL, true) {
		t.Fatalf("expected raw IP URL to stay direct even during DERP proxy fallback")
	}

	now := int64(1700000000)
	errLine := "magicsock: [0x1] derp.Recv(derp-20): derphttp.Client.Recv connect to region 20 (hkg): context deadline exceeded"
	observeTsnetDerpLog(errLine, now)
	observeTsnetDerpLog(errLine, now+1)
	if derpProxyFallbackUntilUnix.Load() > now {
		t.Fatalf("expected fallback not to trigger before 3 consecutive DERP failures")
	}
	observeTsnetDerpLog("magicsock: derp-20 connected; connGen=1", now+2)
	if derpFailStreak.Load() != 0 {
		t.Fatalf("expected connected log to reset DERP failure streak")
	}

	// 3 consecutive direct failures activate 300s proxy fallback
	observeTsnetDerpLog(errLine, now+3)
	observeTsnetDerpLog(errLine, now+4)
	observeTsnetDerpLog(errLine, now+5)
	if until := derpProxyFallbackUntilUnix.Load(); until != now+305 {
		t.Fatalf("expected DERP proxy fallback until %d, got %d", now+305, until)
	}

	// 3 consecutive failures while in proxy fallback roll back to direct
	observeTsnetDerpLog(errLine, now+10)
	observeTsnetDerpLog(errLine, now+11)
	observeTsnetDerpLog(errLine, now+12)
	if until := derpProxyFallbackUntilUnix.Load(); until != 0 {
		t.Fatalf("expected proxy fallback rollback to 0 on consecutive proxy failures, got %d", until)
	}
}
