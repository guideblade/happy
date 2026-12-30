package dialer

import (
	"bytes"
	"context"
	"crypto/tls"
	"encoding/binary"
	"github.com/sagernet/sing-box/adapter"
	C "github.com/sagernet/sing-box/constant"
	M "github.com/sagernet/sing/common/metadata"
	"net"
	"net/http"
	"net/http/httptest"
	"testing"
	"time"
)

type observedDirect struct {
	net.Conn
	wire bytes.Buffer
	ip   string
}

func (o *observedDirect) RemoteAddr() net.Addr { return &net.TCPAddr{IP: net.ParseIP(o.ip), Port: 443} }
func (o *observedDirect) Write(p []byte) (int, error) {
	o.wire.Write(p)
	if o.Conn == nil {
		return len(p), nil
	}
	return o.Conn.Write(p)
}

type splitInitial struct {
	net.Conn
	initial []byte
}

func (s *splitInitial) Write(b []byte) (int, error) {
	if s.initial != nil || len(b) < 12 {
		return s.Conn.Write(b)
	}
	s.initial = bytes.Clone(b)
	for _, piece := range [][]byte{b[:1], b[1:4], b[4:11], b[11:]} {
		if _, err := s.Conn.Write(piece); err != nil {
			return 0, err
		}
	}
	return len(b), nil
}
func TestHappyDirectTLS(t *testing.T) {
	ctx := context.Background()
	m := adapter.InboundContext{Inbound: "tun-in", InboundType: C.TypeTun, Network: "tcp", RouteOutbound: "Direct", Destination: M.ParseSocksaddr("example.com:443")}
	p := &HappyDirectPorts{target: func(n string, port uint16) bool { return n == "tcp" && port == 443 }}
	dst := &observedDirect{ip: "1.1.1.1"}
	if HappyDirectTLS(ctx, dst, &m) != dst {
		t.Fatal("helper disabled")
	}
	p.Activate(func(name string) bool { return name == "example.com" })
	defer p.Deactivate()
	for _, edit := range []func(*adapter.InboundContext){
		func(x *adapter.InboundContext) { x.RouteOutbound = "VPN" },
		func(x *adapter.InboundContext) { x.RouteOutbound = "Block" },
		func(x *adapter.InboundContext) { x.Inbound = "probe" },
		func(x *adapter.InboundContext) { x.Destination.Fqdn = "unlisted.example" },
		func(x *adapter.InboundContext) { x.Network = "udp" },
	} {
		copy := m
		edit(&copy)
		if HappyDirectTLS(ctx, dst, &copy) != dst {
			t.Fatal("unrelated connection changed")
		}
	}
	if HappyDirectTLS(adapter.ContextWithDNSTransportTag(ctx, "bootstrap"), dst, &m) != dst {
		t.Fatal("DNS intercepted")
	}
	local := &observedDirect{ip: "127.0.0.1"}
	if HappyDirectTLS(ctx, local, &m) != local {
		t.Fatal("local connection changed")
	}
	// Use a real TLS server with its own trusted test certificate. Simulate a
	// public peer only in RemoteAddr so no test ever leaves the loopback device.
	server := httptest.NewTLSServer(http.NotFoundHandler())
	defer server.Close()
	raw, err := net.DialTimeout("tcp", server.Listener.Addr().String(), 3*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	defer raw.Close()
	raw.SetDeadline(time.Now().Add(5 * time.Second))
	dst.Conn = raw
	split := &splitInitial{Conn: HappyDirectTLS(ctx, dst, &m)}
	cfg := server.Client().Transport.(*http.Transport).TLSClientConfig.Clone()
	cfg.ServerName = "example.com"
	client := tls.Client(split, cfg)
	if err = client.Handshake(); err != nil {
		t.Fatal(err)
	}
	if len(client.ConnectionState().VerifiedChains) == 0 {
		t.Fatal("certificate verification missing")
	}
	first := split.initial
	wire := dst.wire.Bytes()
	if len(wire) < 5 || len(first) < 5 || binary.BigEndian.Uint16(wire[3:5]) >= binary.BigEndian.Uint16(first[3:5]) {
		t.Fatal("record mode inactive")
	}
	// Different names, malformed data and a toggle during a partial write must pass unchanged.
	for _, name := range []string{"another.org", "foo..le.com", "example.com"} {
		other := &observedDirect{ip: "1.1.1.1"}
		conn := HappyDirectTLS(ctx, other, &m)
		msg := bytes.Replace(first, []byte("example.com"), []byte(name), 1)
		conn.Write(msg[:7])
		if name == "example.com" {
			p.Deactivate()
		}
		conn.Write(msg[7:])
		if !bytes.Equal(msg, other.wire.Bytes()) {
			t.Fatal("changed excluded request", name)
		}
	}
}

func TestHappyMediaPorts(t *testing.T) {
	p := &HappyDirectPorts{host: func(string) bool { return true }}
	if p.supportsTLS("youtube.com", 8443) || p.supportsTLS("otherdiscord.media", 2053) || !p.supportsTLS("a.DISCORD.media", 8443) || !p.supportsTLS("youtube.com", 443) {
		t.Fatal("unexpected TLS profile scope")
	}
}
