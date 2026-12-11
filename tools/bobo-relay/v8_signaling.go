package main

import (
	"bufio"
	"crypto/rand"
	"crypto/subtle"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"io"
	"math"
	"net"
	"net/http"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"
)

const (
	v8HostTTL                 = 90 * time.Second
	v8RoomIdleTTL             = 90 * time.Second
	v8MaxHosts                = 4096
	v8MaxRooms                = 1024
	v8DefaultMaxRoomsPerIP    = 16
	v8DefaultResolveRPM       = 20
	v8DefaultPairRPM          = 30
	v8DefaultMissBanThreshold = 8
	v8DefaultBanDuration      = 60 * time.Second
	v8MaxInvitesHost          = 16
	v8MaxTrackedIPs           = 8192
	v8TcpMagic                = "BOBOR8\r\n"
	v8UdpMagic                = "BOP8"
	v8UdpProbeMagic           = "BOPQ"
	v8UdpHeaderBytes          = 21 // 4B magic + 16B token + 1B role (1=host, 2=client)
	v8UdpProbeReqBytes        = 16 // 4B "BOPQ" + 4B seq + 8B client timestamp
	v8UdpProbeRespBytes       = 20 // 16B echo + 1B loadPct + 1B accepting + 2B activeUdp
)

type v8IPState struct {
	resolveTokens float64
	resolveLast   time.Time
	pairTokens    float64
	pairLast      time.Time
	regTokens     float64
	regLast       time.Time
	missCount     int
	missWindowEnd time.Time
	bannedUntil   time.Time
	lastSeen      time.Time
}

type v8AbuseGuard struct {
	mu               sync.Mutex
	ips              map[string]*v8IPState
	resolveRPM       float64
	pairRPM          float64
	missBanThreshold int
	banDuration      time.Duration
	rateLimitedTotal atomic.Int64
	enumBlockedTotal atomic.Int64
}

func newV8AbuseGuard(cfg RelayConfig) *v8AbuseGuard {
	rRPM := cfg.ResolvePerMinPerIP
	if rRPM <= 0 {
		rRPM = v8DefaultResolveRPM
	}
	pRPM := cfg.PairPerMinPerIP
	if pRPM <= 0 {
		pRPM = v8DefaultPairRPM
	}
	missTh := cfg.ResolveMissBanThreshold
	if missTh <= 0 {
		missTh = v8DefaultMissBanThreshold
	}
	banDur := cfg.ResolveBanDuration
	if banDur <= 0 {
		banDur = v8DefaultBanDuration
	}
	return &v8AbuseGuard{
		ips:              make(map[string]*v8IPState),
		resolveRPM:       float64(rRPM),
		pairRPM:          float64(pRPM),
		missBanThreshold: missTh,
		banDuration:      banDur,
	}
}

func (g *v8AbuseGuard) getOrCreateLocked(ip string, now time.Time) *v8IPState {
	if st, ok := g.ips[ip]; ok {
		st.lastSeen = now
		return st
	}
	if len(g.ips) >= v8MaxTrackedIPs {
		cutoff := now.Add(-5 * time.Minute)
		for k, st := range g.ips {
			if st.lastSeen.Before(cutoff) && now.After(st.bannedUntil) {
				delete(g.ips, k)
			}
		}
		// Hard cap against unique-IP flood within 5 minutes: evict oldest unbanned entry (or oldest overall)
		if len(g.ips) >= v8MaxTrackedIPs {
			var oldestKey string
			var oldestTime time.Time
			var fallbackKey string
			var fallbackTime time.Time
			for k, st := range g.ips {
				if fallbackKey == "" || st.lastSeen.Before(fallbackTime) {
					fallbackKey = k
					fallbackTime = st.lastSeen
				}
				if now.After(st.bannedUntil) && (oldestKey == "" || st.lastSeen.Before(oldestTime)) {
					oldestKey = k
					oldestTime = st.lastSeen
				}
			}
			if oldestKey != "" {
				delete(g.ips, oldestKey)
			} else if fallbackKey != "" {
				delete(g.ips, fallbackKey)
			}
		}
	}
	st := &v8IPState{
		resolveTokens: g.resolveRPM,
		resolveLast:   now,
		pairTokens:    g.pairRPM,
		pairLast:      now,
		regTokens:     60,
		regLast:       now,
		lastSeen:      now,
	}
	g.ips[ip] = st
	return st
}

func consumeToken(tokens *float64, last *time.Time, rpm float64, now time.Time) (bool, int) {
	elapsed := now.Sub(*last).Seconds()
	if elapsed > 0 {
		*tokens += elapsed * (rpm / 60.0)
		if *tokens > rpm {
			*tokens = rpm
		}
		*last = now
	}
	if *tokens >= 1.0 {
		*tokens -= 1.0
		return true, 0
	}
	needSec := (1.0 - *tokens) / (rpm / 60.0)
	retry := int(needSec) + 1
	if retry < 1 {
		retry = 1
	}
	return false, retry
}

func (g *v8AbuseGuard) allowResolve(ip string, now time.Time) (bool, int, string) {
	g.mu.Lock()
	defer g.mu.Unlock()
	st := g.getOrCreateLocked(ip, now)
	if now.Before(st.bannedUntil) {
		g.enumBlockedTotal.Add(1)
		retry := int(st.bannedUntil.Sub(now).Seconds()) + 1
		return false, retry, "too many unknown device code lookups; temporarily blocked"
	}
	ok, retry := consumeToken(&st.resolveTokens, &st.resolveLast, g.resolveRPM, now)
	if !ok {
		g.rateLimitedTotal.Add(1)
		return false, retry, "resolve rate limit exceeded"
	}
	return true, 0, ""
}

func (g *v8AbuseGuard) recordResolveMiss(ip string, now time.Time) {
	g.mu.Lock()
	defer g.mu.Unlock()
	st := g.getOrCreateLocked(ip, now)
	if now.After(st.missWindowEnd) {
		st.missCount = 0
		st.missWindowEnd = now.Add(60 * time.Second)
	}
	st.missCount++
	if st.missCount >= g.missBanThreshold {
		st.bannedUntil = now.Add(g.banDuration)
		st.missCount = 0
		g.enumBlockedTotal.Add(1)
	}
}

func (g *v8AbuseGuard) allowPair(ip string, now time.Time) (bool, int) {
	g.mu.Lock()
	defer g.mu.Unlock()
	st := g.getOrCreateLocked(ip, now)
	if now.Before(st.bannedUntil) {
		g.enumBlockedTotal.Add(1)
		return false, int(st.bannedUntil.Sub(now).Seconds()) + 1
	}
	ok, retry := consumeToken(&st.pairTokens, &st.pairLast, g.pairRPM, now)
	if !ok {
		g.rateLimitedTotal.Add(1)
	}
	return ok, retry
}

func (g *v8AbuseGuard) allowRegister(ip string, now time.Time) (bool, int) {
	g.mu.Lock()
	defer g.mu.Unlock()
	st := g.getOrCreateLocked(ip, now)
	ok, retry := consumeToken(&st.regTokens, &st.regLast, 60.0, now)
	if !ok {
		g.rateLimitedTotal.Add(1)
	}
	return ok, retry
}

type v8HostRecord struct {
	DeviceCode     string
	NodeId         string
	CertThumbprint string
	DeviceName     string
	Platform       string
	Endpoints      []string
	StunEndpoints  []string
	ObservedIp     string
	HostPort       int
	UpdatedAt      time.Time
	ExpiresAt      time.Time
	Invites        []v8PendingInvite
	NotifyCh       chan struct{}
}

type v8PendingInvite struct {
	SessionToken        string   `json:"sessionToken"`
	ControllerNodeId    string   `json:"controllerNodeId,omitempty"`
	ControllerEndpoints []string `json:"controllerEndpoints,omitempty"`
	CreatedUnix         int64    `json:"createdUnix"`
}

type v8RelayRoom struct {
	Token      string
	TokenBytes [16]byte
	DeviceCode string
	CreatorIP  string
	CreatedAt  time.Time
	LastUnix   atomic.Int64

	mu            sync.Mutex
	hostConn      net.Conn
	clientConn    net.Conn
	firstBuffered []byte
	paired        bool
	pairedCh      chan struct{}
	doneCh        chan struct{}
	doneOnce      sync.Once
	closed        bool

	udpMu     sync.Mutex
	hostUdp   *net.UDPAddr
	clientUdp *net.UDPAddr
	udpActive atomic.Bool
}

func (rm *v8RelayRoom) releaseUdpSlot(counter *atomic.Int64) {
	if rm != nil && counter != nil && rm.udpActive.CompareAndSwap(true, false) {
		counter.Add(-1)
	}
}

type v8Registry struct {
	mu          sync.Mutex
	hosts       map[string]*v8HostRecord
	roomsByHex  map[string]*v8RelayRoom
	roomsByBin  map[[16]byte]*v8RelayRoom
}

func newV8Registry() *v8Registry {
	return &v8Registry{
		hosts:      make(map[string]*v8HostRecord),
		roomsByHex: make(map[string]*v8RelayRoom),
		roomsByBin: make(map[[16]byte]*v8RelayRoom),
	}
}

func isValidDeviceCode(code string) bool {
	if len(code) != 9 {
		return false
	}
	for i := 0; i < 9; i++ {
		if code[i] < '0' || code[i] > '9' {
			return false
		}
	}
	return true
}

func isValidThumbprint(fp string) bool {
	if len(fp) != 64 {
		return false
	}
	for i := 0; i < 64; i++ {
		c := fp[i]
		if !((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')) {
			return false
		}
	}
	return true
}

func sanitizeEndpoints(in []string) []string {
	out := make([]string, 0, len(in))
	seen := make(map[string]struct{}, len(in))
	for _, raw := range in {
		ep := strings.TrimSpace(raw)
		if ep == "" || len(ep) > 96 {
			continue
		}
		if _, dup := seen[ep]; dup {
			continue
		}
		seen[ep] = struct{}{}
		out = append(out, ep)
		if len(out) >= 12 {
			break
		}
	}
	return out
}

func (reg *v8Registry) pruneLocked(now time.Time, v8UdpCounter *atomic.Int64) {
	for code, rec := range reg.hosts {
		if now.After(rec.ExpiresAt) {
			delete(reg.hosts, code)
		}
	}
	cutoffUnix := now.Add(-v8RoomIdleTTL).Unix()
	for tok, rm := range reg.roomsByHex {
		if rm.LastUnix.Load() < cutoffUnix {
			delete(reg.roomsByHex, tok)
			delete(reg.roomsByBin, rm.TokenBytes)
			rm.releaseUdpSlot(v8UdpCounter)
			rm.mu.Lock()
			rm.closed = true
			hc := rm.hostConn
			cc := rm.clientConn
			rm.mu.Unlock()
			rm.doneOnce.Do(func() { close(rm.doneCh) })
			if hc != nil {
				_ = hc.Close()
			}
			if cc != nil {
				_ = cc.Close()
			}
		}
	}
}

func (reg *v8Registry) counts(v8UdpCounter *atomic.Int64) (int, int) {
	now := time.Now()
	reg.mu.Lock()
	reg.pruneLocked(now, v8UdpCounter)
	h := len(reg.hosts)
	r := len(reg.roomsByHex)
	reg.mu.Unlock()
	return h, r
}

func writeJson(w http.ResponseWriter, status int, v interface{}) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.Header().Set("Cache-Control", "no-store")
	w.Header().Set("X-Content-Type-Options", "nosniff")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(v)
}

func writeRateLimited(w http.ResponseWriter, retrySec int, msg string) {
	if retrySec < 1 {
		retrySec = 1
	}
	w.Header().Set("Retry-After", strconv.Itoa(retrySec))
	writeJson(w, http.StatusTooManyRequests, map[string]interface{}{
		"ok":          false,
		"error":       msg,
		"retryAfterS": retrySec,
	})
}

func extractRemoteIp(r *http.Request) string {
	host, _, err := net.SplitHostPort(strings.TrimSpace(r.RemoteAddr))
	if err == nil && host != "" {
		return host
	}
	return strings.TrimSpace(r.RemoteAddr)
}

func (s *RelayServer) clientIp(r *http.Request) string {
	if s.cfg.TrustProxy {
		if xff := strings.TrimSpace(r.Header.Get("X-Forwarded-For")); xff != "" {
			first := strings.TrimSpace(strings.Split(xff, ",")[0])
			if ip := net.ParseIP(first); ip != nil {
				return ip.String()
			}
		}
		if xri := strings.TrimSpace(r.Header.Get("X-Real-IP")); xri != "" {
			if ip := net.ParseIP(xri); ip != nil {
				return ip.String()
			}
		}
	}
	return extractRemoteIp(r)
}

func (s *RelayServer) checkAuthToken(w http.ResponseWriter, r *http.Request) bool {
	expected := s.cfg.AuthToken
	if expected == "" {
		return true
	}
	got := strings.TrimSpace(r.Header.Get("X-BoBo-Relay-Token"))
	if len(got) != len(expected) || subtle.ConstantTimeCompare([]byte(got), []byte(expected)) != 1 {
		writeJson(w, http.StatusUnauthorized, map[string]interface{}{"ok": false, "error": "relay auth token required"})
		return false
	}
	return true
}

func (s *RelayServer) handleV8Metrics(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		w.WriteHeader(http.StatusMethodNotAllowed)
		return
	}
	if !s.checkAuthToken(w, r) {
		return
	}
	writeJson(w, http.StatusOK, s.Snapshot())
}

func parsePeerNodeSpecs(raw string) []RelayNodeDescriptor {
	raw = strings.TrimSpace(raw)
	if raw == "" {
		return nil
	}
	parts := strings.FieldsFunc(raw, func(r rune) bool {
		return r == ',' || r == ';' || r == '\n'
	})
	out := make([]RelayNodeDescriptor, 0, len(parts))
	for i, part := range parts {
		item := strings.TrimSpace(part)
		if item == "" {
			continue
		}
		epPart := item
		region := ""
		isp := ""
		if at := strings.IndexByte(item, '@'); at >= 0 {
			epPart = strings.TrimSpace(item[:at])
			meta := strings.TrimSpace(item[at+1:])
			if sl := strings.IndexByte(meta, '/'); sl >= 0 {
				region = strings.TrimSpace(meta[:sl])
				isp = strings.TrimSpace(meta[sl+1:])
			} else {
				region = meta
			}
		}
		host, portStr, err := net.SplitHostPort(epPart)
		if err != nil || strings.TrimSpace(host) == "" {
			continue
		}
		port, err := strconv.Atoi(strings.TrimSpace(portStr))
		if err != nil || port < 1 || port > 65535 {
			continue
		}
		name := host
		if region != "" {
			name = region
			if isp != "" {
				name = region + "-" + isp
			}
		}
		out = append(out, RelayNodeDescriptor{
			ID:        "peer_" + strconv.Itoa(i+1),
			Name:      name,
			Host:      strings.TrimSpace(host),
			Port:      port,
			Region:    region,
			ISP:       isp,
			Weight:    100,
			Accepting: true,
		})
	}
	return out
}

func (s *RelayServer) handleV8Nodes(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		w.WriteHeader(http.StatusMethodNotAllowed)
		return
	}
	if !s.checkAuthToken(w, r) {
		return
	}
	snap := s.Snapshot()
	nodes := make([]RelayNodeDescriptor, 0, 1+len(s.cfg.PeerNodes))

	selfHost := strings.TrimSpace(s.cfg.PublicHost)
	if selfHost == "" && strings.TrimSpace(r.Host) != "" {
		if h, _, err := net.SplitHostPort(strings.TrimSpace(r.Host)); err == nil && h != "" {
			selfHost = h
		} else {
			selfHost = strings.TrimSpace(r.Host)
		}
	}
	if selfHost != "" && snap.TCPPort > 0 {
		scheme := "http"
		if s.httpTLS || r.TLS != nil {
			scheme = "https"
		}
		healthUrl := ""
		if strings.TrimSpace(r.Host) != "" {
			healthUrl = scheme + "://" + strings.TrimSpace(r.Host) + "/bobo-relay/health"
		}
		name := strings.TrimSpace(s.cfg.NodeName)
		if name == "" {
			if snap.Region != "" {
				name = snap.Region
				if snap.ISP != "" {
					name += "-" + snap.ISP
				}
			} else {
				name = selfHost
			}
		}
		nodes = append(nodes, RelayNodeDescriptor{
			ID:        "self",
			Name:      name,
			Host:      selfHost,
			Port:      snap.TCPPort,
			HealthURL: healthUrl,
			UDPPort:   snap.UDPPort,
			STUNPort:  snap.STUNPort,
			Region:    snap.Region,
			ISP:       snap.ISP,
			Weight:    100,
			Accepting: snap.Accepting,
			Load:      snap.Load,
		})
	}
	for _, p := range s.cfg.PeerNodes {
		if strings.TrimSpace(p.Host) == "" || p.Port <= 0 || p.Port > 65535 {
			continue
		}
		if p.Weight <= 0 {
			p.Weight = 100
		}
		nodes = append(nodes, p)
	}
	writeJson(w, http.StatusOK, map[string]interface{}{
		"ok":      true,
		"version": relayVersion,
		"nodes":   nodes,
	})
}

func (s *RelayServer) tcpListenPort() int {
	if s.ln == nil {
		return 0
	}
	if ta, ok := s.ln.Addr().(*net.TCPAddr); ok {
		return ta.Port
	}
	return 0
}

func (s *RelayServer) handleV8Register(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		w.WriteHeader(http.StatusMethodNotAllowed)
		return
	}
	if !s.checkAuthToken(w, r) {
		return
	}
	obsIp := s.clientIp(r)
	now := time.Now()
	if s.abuse != nil {
		if ok, retry := s.abuse.allowRegister(obsIp, now); !ok {
			writeRateLimited(w, retry, "register rate limit exceeded")
			return
		}
	}
	var req struct {
		DeviceCode     string   `json:"deviceCode"`
		NodeId         string   `json:"nodeId"`
		CertThumbprint string   `json:"certThumbprint"`
		DeviceName     string   `json:"deviceName"`
		Platform       string   `json:"platform"`
		Endpoints      []string `json:"endpoints"`
		StunEndpoints  []string `json:"stunEndpoints"`
		HostPort       int      `json:"hostPort"`
	}
	if err := json.NewDecoder(io.LimitReader(r.Body, 8192)).Decode(&req); err != nil {
		writeJson(w, http.StatusBadRequest, map[string]interface{}{"ok": false, "error": "invalid json"})
		return
	}
	code := strings.ReplaceAll(strings.TrimSpace(req.DeviceCode), " ", "")
	nodeId := strings.TrimSpace(req.NodeId)
	fp := strings.ToUpper(strings.TrimSpace(req.CertThumbprint))
	if !isValidDeviceCode(code) || nodeId == "" || len(nodeId) > 80 || !isValidThumbprint(fp) {
		writeJson(w, http.StatusBadRequest, map[string]interface{}{"ok": false, "error": "invalid deviceCode, nodeId, or certThumbprint"})
		return
	}

	s.v8.mu.Lock()
	s.v8.pruneLocked(now, &s.v8UdpRooms)
	existing := s.v8.hosts[code]
	if existing != nil && now.Before(existing.ExpiresAt) {
		if existing.NodeId != nodeId || existing.CertThumbprint != fp {
			s.v8.mu.Unlock()
			writeJson(w, http.StatusConflict, map[string]interface{}{"ok": false, "error": "deviceCode already bound to another host identity"})
			return
		}
	} else if existing == nil && len(s.v8.hosts) >= s.cfg.MaxHosts {
		s.v8.mu.Unlock()
		writeJson(w, http.StatusServiceUnavailable, map[string]interface{}{"ok": false, "error": "registry full"})
		return
	}
	if existing == nil {
		existing = &v8HostRecord{
			DeviceCode:     code,
			NodeId:         nodeId,
			CertThumbprint: fp,
			NotifyCh:       make(chan struct{}),
		}
		s.v8.hosts[code] = existing
	}
	existing.DeviceName = strings.TrimSpace(req.DeviceName)
	if runes := []rune(existing.DeviceName); len(runes) > 64 {
		existing.DeviceName = string(runes[:64])
	}
	existing.Platform = strings.TrimSpace(req.Platform)
	if existing.Platform == "" {
		existing.Platform = "windows"
	}
	existing.Endpoints = sanitizeEndpoints(req.Endpoints)
	existing.StunEndpoints = sanitizeEndpoints(req.StunEndpoints)
	existing.ObservedIp = obsIp
	if req.HostPort > 0 && req.HostPort <= 65535 {
		existing.HostPort = req.HostPort
	}
	existing.UpdatedAt = now
	existing.ExpiresAt = now.Add(v8HostTTL)
	s.v8.mu.Unlock()

	writeJson(w, http.StatusOK, map[string]interface{}{
		"ok":           true,
		"ttlSec":       int(v8HostTTL.Seconds()),
		"observedIp":   obsIp,
		"relayTcpPort": s.tcpListenPort(),
		"relayUdpPort": s.udpPort,
		"stunPort":     s.stunPort,
	})
}

func (s *RelayServer) handleV8Resolve(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		w.WriteHeader(http.StatusMethodNotAllowed)
		return
	}
	if !s.checkAuthToken(w, r) {
		return
	}
	ip := s.clientIp(r)
	now := time.Now()
	if s.abuse != nil {
		if ok, retry, reason := s.abuse.allowResolve(ip, now); !ok {
			writeRateLimited(w, retry, reason)
			return
		}
	}
	code := strings.ReplaceAll(strings.TrimSpace(r.URL.Query().Get("code")), " ", "")
	if !isValidDeviceCode(code) {
		writeJson(w, http.StatusBadRequest, map[string]interface{}{"ok": false, "error": "invalid device code"})
		return
	}
	s.v8.mu.Lock()
	s.v8.pruneLocked(now, &s.v8UdpRooms)
	rec := s.v8.hosts[code]
	if rec == nil || now.After(rec.ExpiresAt) {
		s.v8.mu.Unlock()
		if s.abuse != nil {
			s.abuse.recordResolveMiss(ip, now)
		}
		writeJson(w, http.StatusNotFound, map[string]interface{}{"ok": false, "error": "host offline or not registered"})
		return
	}
	resp := map[string]interface{}{
		"ok":             true,
		"deviceCode":     rec.DeviceCode,
		"nodeId":         rec.NodeId,
		"certThumbprint": rec.CertThumbprint,
		"deviceName":     rec.DeviceName,
		"platform":       rec.Platform,
		"endpoints":      append([]string(nil), rec.Endpoints...),
		"stunEndpoints":  append([]string(nil), rec.StunEndpoints...),
		"observedIp":     rec.ObservedIp,
		"hostPort":       rec.HostPort,
		"relayTcpPort":   s.tcpListenPort(),
		"relayUdpPort":   s.udpPort,
		"stunPort":       s.stunPort,
	}
	s.v8.mu.Unlock()
	writeJson(w, http.StatusOK, resp)
}

func (s *RelayServer) handleV8PairSession(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		w.WriteHeader(http.StatusMethodNotAllowed)
		return
	}
	if !s.checkAuthToken(w, r) {
		return
	}
	if !s.accepting.Load() {
		writeJson(w, http.StatusServiceUnavailable, map[string]interface{}{"ok": false, "error": "relay draining"})
		return
	}
	ip := s.clientIp(r)
	now := time.Now()
	if s.abuse != nil {
		if ok, retry := s.abuse.allowPair(ip, now); !ok {
			writeRateLimited(w, retry, "pair-session rate limit exceeded")
			return
		}
	}
	var req struct {
		DeviceCode          string   `json:"deviceCode"`
		ControllerNodeId    string   `json:"controllerNodeId"`
		ControllerEndpoints []string `json:"controllerEndpoints"`
	}
	if err := json.NewDecoder(io.LimitReader(r.Body, 4096)).Decode(&req); err != nil {
		writeJson(w, http.StatusBadRequest, map[string]interface{}{"ok": false, "error": "invalid json"})
		return
	}
	code := strings.ReplaceAll(strings.TrimSpace(req.DeviceCode), " ", "")
	if !isValidDeviceCode(code) {
		writeJson(w, http.StatusBadRequest, map[string]interface{}{"ok": false, "error": "invalid deviceCode"})
		return
	}

	var tokenBin [16]byte
	if _, err := rand.Read(tokenBin[:]); err != nil {
		writeJson(w, http.StatusInternalServerError, map[string]interface{}{"ok": false, "error": "entropy failure"})
		return
	}
	tokenHex := hex.EncodeToString(tokenBin[:])

	s.v8.mu.Lock()
	s.v8.pruneLocked(now, &s.v8UdpRooms)
	rec := s.v8.hosts[code]
	if rec == nil || now.After(rec.ExpiresAt) {
		s.v8.mu.Unlock()
		if s.abuse != nil {
			s.abuse.recordResolveMiss(ip, now)
		}
		writeJson(w, http.StatusNotFound, map[string]interface{}{"ok": false, "error": "host offline"})
		return
	}
	if len(s.v8.roomsByHex) >= s.cfg.MaxRooms {
		s.v8.mu.Unlock()
		writeJson(w, http.StatusServiceUnavailable, map[string]interface{}{"ok": false, "error": "relay rooms full"})
		return
	}
	if s.cfg.MaxRoomsPerIP > 0 {
		ipRooms := 0
		for _, rm := range s.v8.roomsByHex {
			if rm.CreatorIP == ip {
				ipRooms++
			}
		}
		if ipRooms >= s.cfg.MaxRoomsPerIP {
			s.v8.mu.Unlock()
			if s.abuse != nil {
				s.abuse.rateLimitedTotal.Add(1)
			}
			writeRateLimited(w, 10, "per-IP active room quota exceeded")
			return
		}
	}
	room := &v8RelayRoom{
		Token:      tokenHex,
		TokenBytes: tokenBin,
		DeviceCode: code,
		CreatorIP:  ip,
		CreatedAt:  now,
		pairedCh:   make(chan struct{}),
		doneCh:     make(chan struct{}),
	}
	room.LastUnix.Store(now.Unix())
	s.v8.roomsByHex[tokenHex] = room
	s.v8.roomsByBin[tokenBin] = room

	if len(rec.Invites) >= v8MaxInvitesHost {
		rec.Invites = rec.Invites[1:]
	}
	rec.Invites = append(rec.Invites, v8PendingInvite{
		SessionToken:        tokenHex,
		ControllerNodeId:    strings.TrimSpace(req.ControllerNodeId),
		ControllerEndpoints: sanitizeEndpoints(req.ControllerEndpoints),
		CreatedUnix:         now.Unix(),
	})
	// Wake any long-polling host immediately
	close(rec.NotifyCh)
	rec.NotifyCh = make(chan struct{})
	s.v8.mu.Unlock()

	writeJson(w, http.StatusOK, map[string]interface{}{
		"ok":           true,
		"sessionToken": tokenHex,
		"relayTcpPort": s.tcpListenPort(),
		"relayUdpPort": s.udpPort,
		"stunPort":     s.stunPort,
	})
}

func (s *RelayServer) handleV8Poll(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		w.WriteHeader(http.StatusMethodNotAllowed)
		return
	}
	if !s.checkAuthToken(w, r) {
		return
	}
	q := r.URL.Query()
	code := strings.ReplaceAll(strings.TrimSpace(q.Get("code")), " ", "")
	nodeId := strings.TrimSpace(q.Get("nodeId"))
	fp := strings.ToUpper(strings.TrimSpace(q.Get("thumbprint")))
	waitMs, _ := strconv.Atoi(strings.TrimSpace(q.Get("waitMs")))
	if waitMs < 0 {
		waitMs = 0
	}
	if waitMs > 2500 {
		waitMs = 2500
	}
	if !isValidDeviceCode(code) || nodeId == "" || !isValidThumbprint(fp) {
		writeJson(w, http.StatusBadRequest, map[string]interface{}{"ok": false, "error": "invalid credentials"})
		return
	}

	drainInvites := func() (invites []v8PendingInvite, notifyCh chan struct{}, status int) {
		now := time.Now()
		s.v8.mu.Lock()
		defer s.v8.mu.Unlock()
		rec := s.v8.hosts[code]
		if rec == nil || now.After(rec.ExpiresAt) {
			return nil, nil, http.StatusNotFound
		}
		if rec.NodeId != nodeId || rec.CertThumbprint != fp {
			return nil, nil, http.StatusForbidden
		}
		// Refresh host TTL gently on authenticated poll
		rec.ExpiresAt = now.Add(v8HostTTL)
		if len(rec.Invites) > 0 {
			invites = rec.Invites
			rec.Invites = nil
			return invites, nil, http.StatusOK
		}
		return nil, rec.NotifyCh, http.StatusOK
	}

	invites, notifyCh, st := drainInvites()
	if st != http.StatusOK {
		writeJson(w, st, map[string]interface{}{"ok": false, "error": "host unauthorized or expired"})
		return
	}
	if len(invites) == 0 && waitMs > 0 && notifyCh != nil {
		timer := time.NewTimer(time.Duration(waitMs) * time.Millisecond)
		select {
		case <-notifyCh:
			timer.Stop()
			invites, _, st = drainInvites()
		case <-timer.C:
		case <-r.Context().Done():
			timer.Stop()
			return
		case <-s.stopCh:
			timer.Stop()
			return
		}
	}
	if invites == nil {
		invites = []v8PendingInvite{}
	}
	writeJson(w, http.StatusOK, map[string]interface{}{
		"ok":              true,
		"pendingSessions": invites,
	})
}

func (s *RelayServer) serveV8TcpRoom(conn net.Conn) {
	defer conn.Close()
	if !s.trackConn(conn) {
		return
	}
	defer s.untrackConn(conn)
	if tc, ok := conn.(*net.TCPConn); ok {
		_ = tc.SetNoDelay(true)
		_ = tc.SetKeepAlive(true)
		_ = tc.SetKeepAlivePeriod(15 * time.Second)
	}

	_ = conn.SetReadDeadline(time.Now().Add(5 * time.Second))
	br := bufio.NewReaderSize(conn, 1024)
	magic := make([]byte, len(v8TcpMagic))
	if _, err := io.ReadFull(br, magic); err != nil || string(magic) != v8TcpMagic {
		return
	}
	line, err := br.ReadSlice('\n')
	if err != nil || len(line) > 512 {
		_, _ = conn.Write([]byte("ERR\n"))
		return
	}
	_ = conn.SetReadDeadline(time.Time{})

	var hs struct {
		Token string `json:"token"`
		Role  string `json:"role"`
	}
	if err := json.Unmarshal(line, &hs); err != nil {
		_, _ = conn.Write([]byte("ERR\n"))
		return
	}
	tok := strings.ToLower(strings.TrimSpace(hs.Token))
	role := strings.ToLower(strings.TrimSpace(hs.Role))
	if len(tok) != 32 || (role != "host" && role != "client") {
		_, _ = conn.Write([]byte("ERR\n"))
		return
	}

	s.v8.mu.Lock()
	room := s.v8.roomsByHex[tok]
	s.v8.mu.Unlock()
	if room == nil {
		_, _ = conn.Write([]byte("ERR\n"))
		return
	}
	room.LastUnix.Store(time.Now().Unix())

	// Drain any pipelined bytes already buffered by br before splicing so neither peer loses early TLS ClientHello bytes
	var ownExtra []byte
	if br.Buffered() > 0 {
		ownExtra = make([]byte, br.Buffered())
		if n, _ := br.Read(ownExtra); n > 0 {
			ownExtra = ownExtra[:n]
		} else {
			ownExtra = nil
		}
	}

	var peer net.Conn
	var peerExtra []byte
	var isSecond bool
	room.mu.Lock()
	if room.closed || room.paired {
		room.mu.Unlock()
		_, _ = conn.Write([]byte("ERR\n"))
		return
	}
	if role == "host" {
		if room.hostConn != nil {
			room.mu.Unlock()
			_, _ = conn.Write([]byte("ERR\n"))
			return
		}
		room.hostConn = conn
		if room.clientConn != nil {
			peer = room.clientConn
			peerExtra = room.firstBuffered
			room.firstBuffered = nil
			room.paired = true
			isSecond = true
			close(room.pairedCh)
		} else {
			room.firstBuffered = ownExtra
		}
	} else {
		if room.clientConn != nil {
			room.mu.Unlock()
			_, _ = conn.Write([]byte("ERR\n"))
			return
		}
		room.clientConn = conn
		if room.hostConn != nil {
			peer = room.hostConn
			peerExtra = room.firstBuffered
			room.firstBuffered = nil
			room.paired = true
			isSecond = true
			close(room.pairedCh)
		} else {
			room.firstBuffered = ownExtra
		}
	}
	pairedCh := room.pairedCh
	room.mu.Unlock()

	if !isSecond {
		// Wait up to 15s for the matching opposite peer to join the room; then stay alive until spliced
		timer := time.NewTimer(15 * time.Second)
		select {
		case <-pairedCh:
			timer.Stop()
			// Second peer owns the bidirectional splice; hold conn open until closed by splice
			select {
			case <-room.doneCh:
			case <-s.stopCh:
			}
			return
		case <-timer.C:
			room.mu.Lock()
			stillUnpaired := !room.paired
			if stillUnpaired {
				room.closed = true
			}
			room.mu.Unlock()
			if stillUnpaired {
				s.v8.mu.Lock()
				delete(s.v8.roomsByHex, tok)
				delete(s.v8.roomsByBin, room.TokenBytes)
				s.v8.mu.Unlock()
				room.releaseUdpSlot(&s.v8UdpRooms)
				room.doneOnce.Do(func() { close(room.doneCh) })
			}
			_, _ = conn.Write([]byte("ERR\n"))
			return
		case <-s.stopCh:
			timer.Stop()
			return
		}
	}

	// Second peer owns the splice and wakes the first goroutine when complete
	defer func() {
		room.mu.Lock()
		room.closed = true
		room.mu.Unlock()
		room.doneOnce.Do(func() { close(room.doneCh) })
		_ = peer.Close()
		s.v8.mu.Lock()
		delete(s.v8.roomsByHex, tok)
		delete(s.v8.roomsByBin, room.TokenBytes)
		s.v8.mu.Unlock()
		room.releaseUdpSlot(&s.v8UdpRooms)
	}()

	if _, err := conn.Write([]byte("OK\n")); err != nil {
		return
	}
	if _, err := peer.Write([]byte("OK\n")); err != nil {
		return
	}

	// Forward any pipelined bytes buffered from BOTH first and second peers
	if len(ownExtra) > 0 {
		if _, wErr := peer.Write(ownExtra); wErr != nil {
			return
		}
		s.bytesThisWindow.Add(int64(len(ownExtra)))
	}
	if len(peerExtra) > 0 {
		if _, wErr := conn.Write(peerExtra); wErr != nil {
			return
		}
		s.bytesThisWindow.Add(int64(len(peerExtra)))
	}

	var pipeWg sync.WaitGroup
	pipeWg.Add(2)
	copyDir := func(dst, src net.Conn) {
		defer pipeWg.Done()
		buf := make([]byte, 32*1024)
		for {
			n, rErr := src.Read(buf)
			if n > 0 {
				s.bytesThisWindow.Add(int64(n))
				room.LastUnix.Store(time.Now().Unix())
				written := 0
				for written < n {
					w, wErr := dst.Write(buf[written:n])
					if wErr != nil {
						return
					}
					written += w
				}
			}
			if rErr != nil {
				break
			}
		}
		if tc, ok := dst.(interface{ CloseWrite() error }); ok {
			_ = tc.CloseWrite()
		}
	}
	go copyDir(peer, conn)
	go copyDir(conn, peer)
	pipeWg.Wait()
}

// handleUdpQualityProbe responds to stateless "BOPQ" (4B) + seq(4B) + stamp(8B) UDP media-path probes.
// Returns 20B echo + loadPct(1B) + accepting(1B) + activeUdpSessions(2B LE) with zero heap allocations.
func (s *RelayServer) handleUdpQualityProbe(uc *net.UDPConn, sender *net.UDPAddr, pkt []byte) bool {
	if len(pkt) < v8UdpProbeReqBytes || string(pkt[0:4]) != v8UdpProbeMagic {
		return false
	}
	var resp [v8UdpProbeRespBytes]byte
	copy(resp[0:16], pkt[0:16])

	active := s.active.Load()
	udpAct := s.udpActive.Load() + s.v8UdpRooms.Load()
	if udpAct < 0 {
		udpAct = 0
	}
	maxUdp := s.udpMaxSessions.Load()
	bwMbps := s.currentBandwidthMbps()
	load := computeNormalizedLoad(active, s.cfg.MaxSessions, 0, bwMbps, s.cfg.MaxBandwidthMbps)
	if maxUdp > 0 {
		if r := float64(udpAct) / float64(maxUdp); r > load {
			load = math.Min(1.0, r)
		}
	}
	loadPct := int(math.Round(load * 100.0))
	if loadPct < 0 {
		loadPct = 0
	} else if loadPct > 100 {
		loadPct = 100
	}
	bwSat := s.cfg.MaxBandwidthMbps > 0 && bwMbps >= s.cfg.MaxBandwidthMbps*0.98
	acc := s.accepting.Load() && !bwSat &&
		(s.cfg.MaxSessions <= 0 || active < int64(s.cfg.MaxSessions)) &&
		(maxUdp <= 0 || udpAct < maxUdp)

	resp[16] = byte(loadPct)
	if acc {
		resp[17] = 1
	} else {
		resp[17] = 0
	}
	clampedUdp := udpAct
	if clampedUdp > 65535 {
		clampedUdp = 65535
	}
	binary.LittleEndian.PutUint16(resp[18:20], uint16(clampedUdp))
	_, _ = uc.WriteToUDP(resp[:], sender)
	return true
}

// handleV8UdpRoomPacket handles "BOP8" (4B) + token(16B) + role(1B: 1=host,2=client) + payload
func (s *RelayServer) handleV8UdpRoomPacket(uc *net.UDPConn, sender *net.UDPAddr, pkt []byte) bool {
	if len(pkt) < v8UdpHeaderBytes || string(pkt[0:4]) != v8UdpMagic {
		return false
	}
	var tokBin [16]byte
	copy(tokBin[:], pkt[4:20])
	role := pkt[20]
	if role != 1 && role != 2 {
		return true
	}

	s.v8.mu.Lock()
	room := s.v8.roomsByBin[tokBin]
	s.v8.mu.Unlock()
	if room == nil {
		s.udpDroppedPackets.Add(1)
		return true
	}
	if room.udpActive.CompareAndSwap(false, true) {
		maxUdp := s.udpMaxSessions.Load()
		curTotal := s.udpActive.Load() + s.v8UdpRooms.Add(1)
		if maxUdp > 0 && curTotal > maxUdp {
			room.releaseUdpSlot(&s.v8UdpRooms)
			s.udpDroppedPackets.Add(1)
			return true
		}
	}
	room.LastUnix.Store(time.Now().Unix())

	var dst *net.UDPAddr
	room.udpMu.Lock()
	if role == 1 {
		room.hostUdp = sender
		dst = room.clientUdp
	} else {
		room.clientUdp = sender
		dst = room.hostUdp
	}
	room.udpMu.Unlock()

	payload := pkt[v8UdpHeaderBytes:]
	if len(payload) > 0 && dst != nil {
		if _, err := uc.WriteToUDP(payload, dst); err != nil {
			s.udpDroppedPackets.Add(1)
		} else {
			s.bytesThisWindow.Add(int64(len(payload)))
			s.udpBytesThisWindow.Add(int64(len(payload)))
		}
	}
	return true
}
