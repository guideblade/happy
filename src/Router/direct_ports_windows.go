package dialer

import (
	"context"
	"errors"
	"math/bits"
	"net"
	"net/netip"
	"sync/atomic"
	"syscall"
	"unsafe"

	"github.com/sagernet/sing-box/adapter"
	C "github.com/sagernet/sing-box/constant"
	"github.com/sagernet/sing/common/control"
	M "github.com/sagernet/sing/common/metadata"
	"golang.org/x/sys/windows"
)

// The WinDivert network layer cannot filter by process or by Happy's route.
// Never use a guessed ephemeral range. Windows grants exclusive runtime
// reservations and releases them when their owning sockets close.
type HappyDirectPorts struct {
	UDP    portReservation
	host   func(string) bool
	target func(string, uint16) bool
}

var directPorts atomic.Pointer[HappyDirectPorts]

type portReservation struct {
	socket      windows.Handle
	First, Last uint16
	token       uint64
}

// mstcpip.h: _WSAIOW(IOC_VENDOR, 100/102).
const (
	acquirePorts   = 0x98000064
	associatePorts = 0x98000066
)

func reservePorts(typ, protocol int32, count uint16) (portReservation, error) {
	s, err := windows.WSASocket(windows.AF_INET6, typ, protocol, nil, 0, windows.WSA_FLAG_NO_HANDLE_INHERIT)
	if err != nil {
		return portReservation{}, err
	}
	// INET_PORT_RANGE followed by an aligned INET_PORT_RESERVATION_TOKEN.
	var request = [2]uint16{0, count}
	var result struct {
		first, count uint16
		token        uint64
	}
	var n uint32
	err = windows.WSAIoctl(s, acquirePorts, (*byte)(unsafe.Pointer(&request)), uint32(unsafe.Sizeof(request)),
		(*byte)(unsafe.Pointer(&result)), uint32(unsafe.Sizeof(result)), &n, nil, 0)
	first := bits.ReverseBytes16(result.first)
	if err == nil && (n != uint32(unsafe.Sizeof(result)) || result.count != count || first < 1024 ||
		count == 0 || int(first)+int(count) > 65536 || result.token == 0) {
		err = errors.New("invalid runtime port reservation")
	}
	if err != nil {
		windows.Closesocket(s)
		return portReservation{}, err
	}
	return portReservation{s, first, first + count - 1, result.token}, nil
}

// Existing ephemeral allocations may fragment the range on busy desktops.
func availableRange(typ, protocol int32, count uint16) (portReservation, error) {
	for {
		r, err := reservePorts(typ, protocol, count)
		if count <= 64 || !errors.Is(err, windows.WSAENOBUFS) {
			return r, err
		}
		count /= 2
	}
}

func ReserveHappyDirect(target func(string, uint16) bool) (*HappyDirectPorts, error) {
	udp, err := availableRange(windows.SOCK_DGRAM, windows.IPPROTO_UDP, 256)
	if err != nil {
		return nil, err
	}
	return &HappyDirectPorts{UDP: udp, target: target}, nil
}

func (p *HappyDirectPorts) Activate(host func(string) bool) { p.host = host; directPorts.Store(p) }
func (p *HappyDirectPorts) Deactivate()                     { directPorts.CompareAndSwap(p, nil) }
func (p *HappyDirectPorts) Close() {
	p.Deactivate()
	windows.Closesocket(p.UDP.socket)
}

func (p *HappyDirectPorts) accepts(m *adapter.InboundContext) bool {
	return p != nil && m != nil && m.Inbound == "tun-in" && m.InboundType == C.TypeTun &&
		m.RouteOutbound == "Direct" && p.target(m.Network, m.Destination.Port) &&
		((m.Network == "udp" && (m.Destination.Port != 443 || p.host(m.Destination.Fqdn))) ||
			(m.Network == "tcp" && (m.Destination.Fqdn == "" || p.supportsTLS(m.Destination.Fqdn, m.Destination.Port))))
}

// A reserved UDP socket may only send to its single selected remote endpoint.
func HappyDirectUDP(m *adapter.InboundContext) bool {
	return m.Network == "udp" && directPorts.Load().accepts(m) &&
		(m.Destination.IsDomain() || publicDestination(m.Destination.Addr))
}

var sharedV4 = netip.MustParsePrefix("100.64.0.0/10")
var syntheticV4 = netip.MustParsePrefix("198.18.0.0/15")

func publicDestination(addr netip.Addr) bool {
	addr = addr.Unmap()
	return addr.IsGlobalUnicast() && !addr.IsPrivate() && !sharedV4.Contains(addr) && !syntheticV4.Contains(addr)
}

func (r portReservation) associate(s windows.Handle) error {
	var n uint32
	return windows.WSAIoctl(s, associatePorts, (*byte)(unsafe.Pointer(&r.token)), uint32(unsafe.Sizeof(r.token)), nil, 0, &n, nil, 0)
}

// Apply after DNS resolution and only to the socket for a final TUN Direct
// decision. The same underlying Direct outbound also supplies internal dials.
func happyDialer(ctx context.Context, base *net.Dialer, network string, dst M.Socksaddr) *net.Dialer {
	ports := directPorts.Load()
	if ports == nil || network != "udp" {
		return base
	}
	m := adapter.ContextFrom(ctx)
	if !ports.accepts(m) || m.Outbound != "Direct" || m.Network != network || dst.Port != m.Destination.Port ||
		!publicDestination(dst.Addr) || base.LocalAddr != nil || base.ControlContext != nil {
		return base
	}
	if name, _ := adapter.DNSTransportTagFromContext(ctx); name != "" {
		return base
	}
	if !m.UDPConnect {
		return base
	}
	r := ports.UDP
	d := *base
	d.Control = control.Append(d.Control, func(_, _ string, c syscall.RawConn) error {
		if directPorts.Load() != ports {
			return nil
		}
		return control.Raw(c, func(fd uintptr) error {
			if err := r.associate(windows.Handle(fd)); err != nil {
				return errors.Join(errAssociation, err)
			}
			return nil
		})
	})
	return &d
}

var errAssociation = errors.New("cannot associate reserved Direct port")

// UDP bursts can exhaust the reservation. Only these
// Direct sockets can retry, using a fresh socket and the original controls.
func happyDialContext(ctx context.Context, base *net.Dialer, network string, dst M.Socksaddr) (net.Conn, error) {
	d := happyDialer(ctx, base, network, dst)
	conn, err := d.DialContext(ctx, network, dst.String())
	if d != base && err != nil && ctx.Err() == nil && (errors.Is(err, errAssociation) ||
		errors.Is(err, windows.WSAEADDRINUSE) || errors.Is(err, windows.WSAEADDRNOTAVAIL) ||
		errors.Is(err, windows.WSAENOBUFS)) {
		return base.DialContext(ctx, network, dst.String())
	}
	return conn, err
}
