package dialer

import (
	"context"
	"net"
	"net/netip"
	"testing"

	"github.com/sagernet/sing-box/adapter"
	C "github.com/sagernet/sing-box/constant"
	M "github.com/sagernet/sing/common/metadata"
	"golang.org/x/sys/windows"
)

func TestHappyFinalDirect(t *testing.T) {
	p := &HappyDirectPorts{target: func(net string, port uint16) bool { return port == 443 }}
	dst := M.SocksaddrFrom(netip.MustParseAddr("1.1.1.1"), 443)
	m := adapter.InboundContext{Inbound: "tun-in", InboundType: C.TypeTun, Network: "tcp", RouteOutbound: "Direct", Outbound: "Direct", Destination: dst}
	var base net.Dialer
	ctx := adapter.WithContext(context.Background(), &m)
	if happyDialer(ctx, &base, "tcp", dst) != &base {
		t.Fatal("changed disabled Direct")
	}
	p.Activate(func(host string) bool { return host == "www.youtube.com" })
	defer p.Deactivate()
	if happyDialer(ctx, &base, "tcp", dst) != &base || base.Control != nil {
		t.Fatal("TCP must never enter the WinDivert range")
	}
	m.Network = "udp"
	m.UDPConnect = true
	m.Destination = M.ParseSocksaddr("www.youtube.com:443")
	for _, edit := range []func(*adapter.InboundContext){
		func(x *adapter.InboundContext) { x.Inbound = "probe" },
		func(x *adapter.InboundContext) { x.InboundType = "socks" },
		func(x *adapter.InboundContext) { x.RouteOutbound = "VPN" },
		func(x *adapter.InboundContext) { x.Outbound = "VPN" },
		func(x *adapter.InboundContext) { x.RouteOutbound = "Block" },
		func(x *adapter.InboundContext) { x.Destination.Port = 22 },
		func(x *adapter.InboundContext) { x.Destination.Fqdn = "example.com" },
	} {
		x := m
		edit(&x)
		if happyDialer(adapter.WithContext(ctx, &x), &base, "udp", dst) != &base {
			t.Fatal("intercepted unrelated flow")
		}
	}
	if happyDialer(adapter.ContextWithDNSTransportTag(ctx, "bootstrap"), &base, "udp", dst) != &base {
		t.Fatal("intercepted resolver")
	}
	for _, ip := range []string{"0.0.0.0", "127.0.0.1", "::1", "fe80::1", "10.0.0.1", "100.65.1.1", "192.168.1.1", "198.19.1.1", "fd00::1", "::ffff:127.0.0.1"} {
		if happyDialer(ctx, &base, "udp", M.SocksaddrFrom(netip.MustParseAddr(ip), 443)) != &base {
			t.Fatal("intercepted local address", ip)
		}
	}
	m.UDPConnect = false
	if !HappyDirectUDP(&m) || happyDialer(ctx, &base, "udp", dst) != &base {
		t.Fatal("mixed UDP sockets are ineligible")
	}
	m.UDPConnect = true
	if happyDialer(ctx, &base, "udp", dst) == &base {
		t.Fatal("missed connected Direct UDP")
	}
	p.Deactivate()
	if HappyDirectUDP(&m) {
		t.Fatal("disabled UDP")
	}
}

// Only local socket binds. No listeners, outbound packets or network drivers.
func TestHappyRuntimeReservation(t *testing.T) {
	for _, kind := range []struct{ typ, proto int32 }{{windows.SOCK_STREAM, windows.IPPROTO_TCP}, {windows.SOCK_DGRAM, windows.IPPROTO_UDP}} {
		r, err := reservePorts(kind.typ, kind.proto, 8)
		if err != nil {
			t.Fatal("acquire", kind, err)
		}
		defer windows.Closesocket(r.socket)
		for _, af := range []int32{windows.AF_INET, windows.AF_INET6} {
			outsider, err := windows.WSASocket(af, kind.typ, kind.proto, nil, 0, windows.WSA_FLAG_NO_HANDLE_INHERIT)
			if err != nil {
				t.Fatal(err)
			}
			defer windows.Closesocket(outsider)
			var explicit windows.Sockaddr = &windows.SockaddrInet4{Port: int(r.First)}
			if af == windows.AF_INET6 {
				explicit = &windows.SockaddrInet6{Port: int(r.First)}
			}
			if err = windows.Bind(outsider, explicit); err == nil {
				t.Fatal("unassociated socket bound to a reserved port", kind, af)
			}
			s, err := windows.WSASocket(af, kind.typ, kind.proto, nil, 0, windows.WSA_FLAG_NO_HANDLE_INHERIT)
			if err != nil {
				t.Fatal(err)
			}
			defer windows.Closesocket(s)
			if err = r.associate(s); err != nil {
				t.Fatal("associate", kind, af, err)
			}
			var addr windows.Sockaddr = &windows.SockaddrInet4{}
			if af == windows.AF_INET6 {
				addr = &windows.SockaddrInet6{}
			}
			if err = windows.Bind(s, addr); err != nil {
				t.Fatal("bind", kind, af, err)
			}
			local, err := windows.Getsockname(s)
			if err != nil {
				t.Fatal(err)
			}
			var port int
			switch a := local.(type) {
			case *windows.SockaddrInet4:
				port = a.Port
			case *windows.SockaddrInet6:
				port = a.Port
			}
			if port < int(r.First) || port > int(r.Last) {
				t.Fatal("bound outside reservation", port, r.First, r.Last, kind, af)
			}
		}
	}
}
