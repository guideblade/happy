package route

import (
	"context"
	"io"
	"net/netip"
	"os"
	"strconv"
	"strings"
	"sync/atomic"
	"unicode"

	"github.com/sagernet/sing-box/adapter"
	C "github.com/sagernet/sing-box/constant"
	"github.com/sagernet/sing-box/log"
	"github.com/sagernet/sing-box/option"
	R "github.com/sagernet/sing-box/route/rule"
	"github.com/sagernet/sing-tun"
	"golang.org/x/sys/windows"
)

// Only the new Guard opts in. Old services keep the upstream diagnostic
// format. Checks, local probes and compatibility inbounds never emit flows.
func (r *Router) ObserveHappy(factory log.Factory, findProcess bool, inbounds []option.Inbound) {
	if !findProcess || os.Getenv("HAPPY_DECISIONS") != "2" {
		return
	}
	for _, inbound := range inbounds {
		if inbound.Type == C.TypeTun && inbound.Tag == "tun-in" {
			if factory.Level() > log.LevelWarn {
				factory.SetLevel(log.LevelWarn)
			}
			r.happy = &decisionSink{queue: make(chan decision, 512)}
			go r.happy.write(r.ctx, os.Stderr)
			go monitorZapret(r.ctx)
			return
		}
	}
}

type decisionSink struct {
	queue  chan decision
	missed atomic.Uint64
}

type decision struct {
	tick, index                  int64
	source, target               netip.AddrPort
	network, domain, image, user string
	via, fallback                string
}

func (s *decisionSink) start(m *adapter.InboundContext) int64 {
	if s == nil || m.Inbound != "tun-in" || m.InboundType != C.TypeTun ||
		(m.Network != "tcp" && m.Network != "udp") {
		return -1
	}
	return windows.DurationSinceBoot().Milliseconds()
}

// A preliminary match usually continues through the full router. Report it
// here only when the TUN driver takes a terminal decision itself.
func (s *decisionSink) preMatch(tick int64, m *adapter.InboundContext, rule adapter.Rule, index int, result adapter.PreMatchResult) {
	switch result.Action {
	case adapter.PreMatchFlow:
		if _, ok := result.Outbound.(tun.Port); ok {
			s.record(tick, m, rule, index, false)
		}
	case adapter.PreMatchReject, adapter.PreMatchDrop:
		s.record(tick, m, rule, index, true)
	}
}

func (s *decisionSink) record(tick int64, m *adapter.InboundContext, rule adapter.Rule, index int, rejected bool) {
	if tick < 0 {
		return
	}
	d := decision{tick: tick, index: int64(index), network: m.Network, source: m.Source.AddrPort(), fallback: "0"}
	switch a := rule.Action().(type) {
	case *R.RuleActionRoute:
		d.via = a.Outbound
	case *R.RuleActionReject:
		d.via = "Block"
	default:
		return // DNS hijacks and intermediate resolve actions are not user traffic.
	}
	if rejected {
		d.via = "Block"
	}
	if simple, ok := rule.(*R.DefaultRule); ok && simple.HappyFallback() {
		d.fallback = "1"
	}
	if m.FakeIP {
		d.target = m.OriginDestination.AddrPort()
		d.domain = m.Destination.Fqdn
	} else {
		d.target = m.Destination.AddrPort()
	}
	if p := m.ProcessInfo; p != nil {
		d.image = p.ProcessPath
		if d.image != "" && (strings.HasPrefix(p.UserName, "S-1-5-21-") || strings.HasPrefix(p.UserName, "S-1-12-1-")) {
			d.user = p.UserName
		}
	}
	// Never block a connection on an observer, and never retain the request,
	// route object or live metadata on the writer's queue.
	select {
	case s.queue <- d:
	default:
		s.missed.Add(1)
	}
}

func (d decision) encode(seq, missed uint64) string {
	if !d.source.IsValid() || !d.target.IsValid() || d.source.Port() == 0 || d.target.Port() == 0 ||
		len(d.domain) > 254 || len(d.user) > 68 || len(d.image) > 4096 ||
		strings.ContainsAny(d.domain, "/\\:@?#") ||
		(d.via != "Direct" && d.via != "Block" && (len(d.via) != 32 || strings.Trim(d.via, "0123456789abcdef") != "")) {
		return ""
	}
	for _, field := range []string{d.domain, d.image, d.user} {
		if strings.IndexFunc(field, unicode.IsControl) >= 0 {
			return ""
		}
	}
	line := strings.Join([]string{
		"HAPPY2", strconv.FormatInt(d.tick, 10), d.network, d.source.String(), d.target.String(),
		d.domain, d.image, d.via, d.fallback, d.user, strconv.FormatInt(d.index, 10),
		strconv.FormatUint(seq, 10), strconv.FormatUint(missed, 10),
	}, "\t") + "\n"
	if len(line) > 4096 {
		return ""
	}
	return line
}

func (s *decisionSink) write(ctx context.Context, output io.Writer) {
	var seq uint64
	for {
		select {
		case <-ctx.Done():
			return
		case record := <-s.queue:
			line := record.encode(seq+1, s.missed.Load())
			if line != "" {
				// One write on the same synchronized file as the error logger.
				if n, err := io.WriteString(output, line); err == nil && n == len(line) {
					seq++
					continue
				}
			}
			s.missed.Add(1)
		}
	}
}
