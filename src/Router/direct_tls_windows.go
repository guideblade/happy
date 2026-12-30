package dialer

import (
	"context"
	"encoding/binary"
	"net"
	"strings"
	"sync"
	"sync/atomic"

	"github.com/sagernet/sing-box/adapter"
	tf "github.com/sagernet/sing-box/common/tlsfragment"
	M "github.com/sagernet/sing/common/metadata"
)

// Keep the original, interface-bound TCP socket. The router's TLS record
// writer needs a complete initial record, which may span multiple TUN reads.
func HappyDirectTLS(ctx context.Context, conn net.Conn, m *adapter.InboundContext) net.Conn {
	p := directPorts.Load()
	if !p.accepts(m) || m.Network != "tcp" || m.TLSFragment || m.TLSRecordFragment || m.TLSSpoof != "" {
		return conn
	}
	if tag, _ := adapter.DNSTransportTagFromContext(ctx); tag != "" {
		return conn
	}
	remote := M.SocksaddrFromNet(conn.RemoteAddr())
	if !publicDestination(remote.Addr) || remote.Port != m.Destination.Port {
		return conn
	}
	return &directTLSConn{Conn: conn, ctx: ctx, profile: p, port: m.Destination.Port}
}

func (p *HappyDirectPorts) supportsTLS(host string, port uint16) bool {
	name := strings.TrimSuffix(strings.ToLower(host), ".")
	return (port == 443 || name == "discord.media" || strings.HasSuffix(name, ".discord.media")) && p.host(name)
}

type directTLSConn struct {
	port uint16
	net.Conn
	ctx     context.Context
	profile *HappyDirectPorts
	mu      sync.Mutex
	done    atomic.Bool
	pending []byte
}

func (c *directTLSConn) ReaderReplaceable() bool { return true }
func (c *directTLSConn) WriterReplaceable() bool { return c.done.Load() }
func (c *directTLSConn) Upstream() any           { return c.Conn }

func (c *directTLSConn) Write(data []byte) (int, error) {
	c.mu.Lock()
	defer c.mu.Unlock()
	if c.done.Load() {
		return c.Conn.Write(data)
	}
	if len(data) == 0 {
		return 0, nil
	}
	b := data
	joined := len(c.pending) > 0
	if joined {
		b = append(c.pending, data...)
		c.pending = nil
	}
	const maxRecord = 16384
	if b[0] == 22 && (len(b) < 2 || b[1] == 3) {
		if len(b) < 5 {
			if joined {
				c.pending = b
			} else {
				c.pending = append([]byte(nil), b...)
			}
			return len(data), nil
		}
		length := int(binary.BigEndian.Uint16(b[3:5]))
		if length <= maxRecord && len(b) < 5+length {
			if joined {
				c.pending = b
			} else {
				c.pending = append([]byte(nil), b...)
			}
			return len(data), nil
		}
	}
	defer c.done.Store(true)
	var out net.Conn = c.Conn
	if len(b) >= 5 && b[0] == 22 && b[1] == 3 && binary.BigEndian.Uint16(b[3:5]) <= maxRecord && directPorts.Load() == c.profile {
		name := tf.IndexTLSServerName(b)
		if name != nil && name.Length == len(name.ServerName) && validLabels(name.ServerName) && c.profile.supportsTLS(name.ServerName, c.port) {
			// Record framing only. No packet delay, TLS termination or certificate changes.
			out = tf.NewConn(c.Conn, c.ctx, false, true, 0)
		}
	}
	if _, err := out.Write(b); err != nil {
		return 0, err
	}
	return len(data), nil
}

func validLabels(name string) bool {
	if len(name) == 0 || len(name) > 253 {
		return false
	}
	for _, label := range strings.Split(name, ".") {
		if len(label) == 0 || len(label) > 63 {
			return false
		}
	}
	return true
}
