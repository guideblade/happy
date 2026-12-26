package route

import (
	"context"
	"strings"
	"testing"

	"github.com/sagernet/sing-box/adapter"
	"github.com/sagernet/sing-box/log"
	"github.com/sagernet/sing-box/option"
	R "github.com/sagernet/sing-box/route/rule"
	M "github.com/sagernet/sing/common/metadata"
)

func TestHappyDecision(t *testing.T) {
	const sid = "S-1-5-21-1-2-3-1001"
	factory := log.NewNOPFactory()
	makeRule := func(action string, users, apps []string) adapter.Rule {
		var options option.DefaultRule
		options.Action = action
		options.RouteOptions.Outbound = "Direct"
		options.User = users
		options.ProcessName = apps
		r, err := R.NewDefaultRule(context.Background(), factory.Logger(), options)
		if err != nil {
			t.Fatal(err)
		}
		return r
	}
	m := &adapter.InboundContext{
		Inbound: "tun-in", InboundType: "tun", Network: "tcp",
		Source: M.ParseSocksaddr("10.0.0.1:5000"), OriginDestination: M.ParseSocksaddr("198.19.0.1:443"),
		Destination: M.ParseSocksaddr("example.org:443"), FakeIP: true,
		ProcessInfo: &adapter.ConnectionOwner{ProcessPath: `C:\Apps\Player.exe`, UserName: sid},
	}
	s := &decisionSink{queue: make(chan decision, 1)}
	if s.start(m) < 0 {
		t.Fatal("missing TUN timestamp")
	}
	rule := makeRule("route", []string{sid}, []string{"Player.exe"})
	s.record(1000, m, rule, 12, false)
	s.record(1000, m, rule, 12, false)
	if s.missed.Load() != 1 || len(s.queue) != 1 {
		t.Fatal("queue overflow was not counted")
	}
	d := <-s.queue
	want := "HAPPY2\t1000\ttcp\t10.0.0.1:5000\t198.19.0.1:443\texample.org\tC:\\Apps\\Player.exe\tDirect\t0\t" + sid + "\t12\t1\t0\n"
	if got := d.encode(1, 0); got != want {
		t.Fatalf("unexpected decision %q", got)
	}
	for _, image := range []string{"injected\nrecord", "extra\tfield", strings.Repeat("x", 4096)} {
		d.image = image
		if d.encode(1, 0) != "" {
			t.Fatal("malformed or oversized decision")
		}
	}
	for _, users := range [][]string{nil, {sid}} {
		s.record(1010, m, makeRule("reject", users, nil), 14, false)
		if got := <-s.queue; got.via != "Block" || got.fallback != "1" {
			t.Fatal("default rejection was not recognized")
		}
	}
	s.preMatch(1010, m, rule, 14, adapter.PreMatchResult{Action: adapter.PreMatchContinue})
	s.record(1010, m, makeRule("hijack-dns", nil, nil), 2, false)
	m.Inbound = "local"
	s.record(s.start(m), m, rule, 12, false)
	if len(s.queue) != 0 {
		t.Fatal("preliminary verdict, DNS or local probe emitted a decision")
	}
}
