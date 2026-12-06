package main

import (
	"encoding/json"
	"flag"
	"fmt"
	"io"
	"log"
	"net"
	"net/http"
	"os"
	"os/signal"
	"sort"
	"strings"
	"sync"
	"syscall"
	"time"
)

// UdpChaosProxy proxies UDP between clients and a target address with asymmetric LinkImpairers.
type UdpChaosProxy struct {
	listenConn *net.UDPConn
	targetAddr *net.UDPAddr
	fwd        *LinkImpairer
	rev        *LinkImpairer
	sched      *DelayScheduler
	stopCh     chan struct{}
	wg         sync.WaitGroup

	mu       sync.Mutex
	sessions map[string]*udpSession
}

type udpSession struct {
	clientAddr *net.UDPAddr
	upstream   *net.UDPConn
	lastActive time.Time
}

func StartUdpChaosProxy(listenAddr, targetAddr string, profile Profile) (*UdpChaosProxy, error) {
	return StartUdpChaosProxyWithDir(listenAddr, targetAddr, profile, false)
}

// StartUdpChaosProxyWithDir allows mapping the forward (video) impairer onto upstream->client
// traffic when proxying BoBo Host -> Client streams through a local chaos proxy.
func StartUdpChaosProxyWithDir(listenAddr, targetAddr string, profile Profile, videoFromUpstream bool) (*UdpChaosProxy, error) {
	lAddr, err := net.ResolveUDPAddr("udp", listenAddr)
	if err != nil {
		return nil, err
	}
	tAddr, err := net.ResolveUDPAddr("udp", targetAddr)
	if err != nil {
		return nil, err
	}
	lc, err := net.ListenUDP("udp", lAddr)
	if err != nil {
		return nil, err
	}
	_ = lc.SetReadBuffer(4 * 1024 * 1024)
	_ = lc.SetWriteBuffer(4 * 1024 * 1024)

	nowNs := time.Now().UnixNano()
	clientToUp := NewLinkImpairer(profile, videoFromUpstream, nowNs)
	upToClient := NewLinkImpairer(profile, !videoFromUpstream, nowNs)
	p := &UdpChaosProxy{
		listenConn: lc,
		targetAddr: tAddr,
		fwd:        clientToUp,
		rev:        upToClient,
		sched:      NewDelayScheduler(),
		stopCh:     make(chan struct{}),
		sessions:   make(map[string]*udpSession),
	}
	p.wg.Add(1)
	go p.readClientLoop()
	return p, nil
}

func (p *UdpChaosProxy) LocalAddr() string {
	return p.listenConn.LocalAddr().String()
}

func (p *UdpChaosProxy) Stats() (LinkStats, LinkStats) {
	return p.fwd.Stats(), p.rev.Stats()
}

func (p *UdpChaosProxy) readClientLoop() {
	defer p.wg.Done()
	buf := make([]byte, 65536)
	for {
		n, src, err := p.listenConn.ReadFromUDP(buf)
		if err != nil {
			select {
			case <-p.stopCh:
				return
			default:
				continue
			}
		}
		if n <= 0 {
			continue
		}
		sess, err := p.getOrCreateSession(src)
		if err != nil {
			continue
		}
		dec := p.fwd.Evaluate(time.Now().UnixNano(), n)
		if dec.Drop {
			continue
		}
		up := sess.upstream
		p.sched.Enqueue(dec.DeliverAtNs, buf[:n], func(pkt []byte) {
			_, _ = up.Write(pkt)
		})
	}
}

func (p *UdpChaosProxy) getOrCreateSession(src *net.UDPAddr) (*udpSession, error) {
	key := src.String()
	p.mu.Lock()
	if s, ok := p.sessions[key]; ok {
		s.lastActive = time.Now()
		p.mu.Unlock()
		return s, nil
	}
	p.mu.Unlock()

	up, err := net.DialUDP("udp", nil, p.targetAddr)
	if err != nil {
		return nil, err
	}
	_ = up.SetReadBuffer(4 * 1024 * 1024)
	_ = up.SetWriteBuffer(4 * 1024 * 1024)

	s := &udpSession{clientAddr: src, upstream: up, lastActive: time.Now()}
	p.mu.Lock()
	if existing, ok := p.sessions[key]; ok {
		p.mu.Unlock()
		_ = up.Close()
		return existing, nil
	}
	p.sessions[key] = s
	p.mu.Unlock()

	p.wg.Add(1)
	go p.readUpstreamLoop(key, s)
	return s, nil
}

func (p *UdpChaosProxy) readUpstreamLoop(key string, s *udpSession) {
	defer p.wg.Done()
	buf := make([]byte, 65536)
	for {
		_ = s.upstream.SetReadDeadline(time.Now().Add(60 * time.Second))
		n, err := s.upstream.Read(buf)
		if err != nil {
			p.mu.Lock()
			delete(p.sessions, key)
			p.mu.Unlock()
			_ = s.upstream.Close()
			return
		}
		if n <= 0 {
			continue
		}
		dec := p.rev.Evaluate(time.Now().UnixNano(), n)
		if dec.Drop {
			continue
		}
		dst := s.clientAddr
		p.sched.Enqueue(dec.DeliverAtNs, buf[:n], func(pkt []byte) {
			_, _ = p.listenConn.WriteToUDP(pkt, dst)
		})
	}
}

func (p *UdpChaosProxy) Close() {
	close(p.stopCh)
	_ = p.listenConn.Close()
	p.mu.Lock()
	for k, s := range p.sessions {
		_ = s.upstream.Close()
		delete(p.sessions, k)
	}
	p.mu.Unlock()
	p.sched.Close()
	p.wg.Wait()
}

// StartTcpChaosProxy proxies TCP streams with bandwidth pacing & base delay/blackout shaping.
func StartTcpChaosProxy(listenAddr, targetAddr string, profile Profile) (net.Listener, func(), error) {
	ln, err := net.Listen("tcp", listenAddr)
	if err != nil {
		return nil, nil, err
	}
	stopCh := make(chan struct{})
	var wg sync.WaitGroup
	wg.Add(1)
	go func() {
		defer wg.Done()
		for {
			c, err := ln.Accept()
			if err != nil {
				select {
				case <-stopCh:
					return
				default:
					continue
				}
			}
			wg.Add(1)
			go func(client net.Conn) {
				defer wg.Done()
				defer client.Close()
				up, dErr := net.DialTimeout("tcp", targetAddr, 5*time.Second)
				if dErr != nil {
					return
				}
				defer up.Close()
				startNs := time.Now().UnixNano()
				fwd := NewLinkImpairer(profile, false, startNs)
				rev := NewLinkImpairer(profile, true, startNs)
				var pipeWg sync.WaitGroup
				pipeWg.Add(2)
				pump := func(dst, src net.Conn, imp *LinkImpairer) {
					defer pipeWg.Done()
					buf := make([]byte, 8192)
					for {
						n, rErr := src.Read(buf)
						if n > 0 {
							dec := imp.Evaluate(time.Now().UnixNano(), n)
							if dec.DropReason == "blackout" {
								time.Sleep(50 * time.Millisecond)
								continue
							}
							if wait := time.Duration(dec.DeliverAtNs - time.Now().UnixNano()); wait > 0 {
								time.Sleep(wait)
							}
							if _, wErr := dst.Write(buf[:n]); wErr != nil {
								return
							}
						}
						if rErr != nil {
							if rErr != io.EOF {
								return
							}
							return
						}
					}
				}
				go pump(up, client, fwd)
				go pump(client, up, rev)
				pipeWg.Wait()
			}(c)
		}
	}()
	return ln, func() {
		close(stopCh)
		_ = ln.Close()
		wg.Wait()
	}, nil
}

func main() {
	presetName := flag.String("preset", "wifi-random-5pct", "Chaos network preset name")
	listPresets := flag.Bool("list-presets", false, "Print all 12 built-in network presets and exit")
	udpListen := flag.String("udp-listen", "", "UDP listen address (e.g. 127.0.0.1:59810)")
	udpTarget := flag.String("udp-target", "", "UDP target address (e.g. 127.0.0.1:49810)")
	tcpListen := flag.String("tcp-listen", "", "TCP listen address (optional)")
	tcpTarget := flag.String("tcp-target", "", "TCP target address (optional)")
	adminAddr := flag.String("admin", "", "Optional HTTP metrics endpoint (e.g. 127.0.0.1:59819)")
	videoFromUpstream := flag.Bool("video-from-upstream", false, "Apply forward (video) impairment to upstream->client UDP traffic and reverse (ACK) to client->upstream")
	flag.Parse()

	if *listPresets {
		names := make([]string, 0, len(Presets))
		for k := range Presets {
			names = append(names, k)
		}
		sort.Strings(names)
		for _, k := range names {
			p := Presets[k]
			fmt.Printf("%-24s bw=%.0fkbps rtt=%.1f/%.1fms loss=%.1f%% burst=%.3f/%0.2f — %s\n",
				p.Name, p.BandwidthKbps, p.BaseDelayMs, p.ReverseDelayMs, p.LossPct, p.BurstEnterProb, p.BurstLossProb, p.Description)
		}
		return
	}

	profile, ok := Presets[strings.TrimSpace(*presetName)]
	if !ok {
		log.Fatalf("unknown preset %q (use -list-presets)", *presetName)
	}

	var udpProxy *UdpChaosProxy
	if *udpListen != "" && *udpTarget != "" {
		var err error
		udpProxy, err = StartUdpChaosProxyWithDir(*udpListen, *udpTarget, profile, *videoFromUpstream)
		if err != nil {
			log.Fatalf("udp proxy failed: %v", err)
		}
		defer udpProxy.Close()
		log.Printf("[bobo-netem] UDP %s -> %s (preset=%s)", udpProxy.LocalAddr(), *udpTarget, profile.Name)
	}

	var stopTcp func()
	if *tcpListen != "" && *tcpTarget != "" {
		ln, stop, err := StartTcpChaosProxy(*tcpListen, *tcpTarget, profile)
		if err != nil {
			log.Fatalf("tcp proxy failed: %v", err)
		}
		stopTcp = stop
		defer stopTcp()
		log.Printf("[bobo-netem] TCP %s -> %s (preset=%s)", ln.Addr().String(), *tcpTarget, profile.Name)
	}

	if udpProxy == nil && stopTcp == nil {
		log.Fatalf("specify -udp-listen/-udp-target or -tcp-listen/-tcp-target (or -list-presets)")
	}

	if *adminAddr != "" {
		mux := http.NewServeMux()
		mux.HandleFunc("/stats", func(w http.ResponseWriter, r *http.Request) {
			w.Header().Set("Content-Type", "application/json")
			resp := map[string]any{"preset": profile}
			if udpProxy != nil {
				fwd, rev := udpProxy.Stats()
				resp["udpForward"] = fwd
				resp["udpReverse"] = rev
			}
			_ = json.NewEncoder(w).Encode(resp)
		})
		go func() { _ = http.ListenAndServe(*adminAddr, mux) }()
	}

	sigCh := make(chan os.Signal, 1)
	signal.Notify(sigCh, os.Interrupt, syscall.SIGTERM)
	<-sigCh
}
