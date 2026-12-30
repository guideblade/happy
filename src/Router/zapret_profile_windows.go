package route

import (
	"crypto/sha256"
	"errors"
	"fmt"
	"golang.org/x/sys/windows"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
)

func zapretPort(network string, port uint16) bool {
	switch network {
	case "tcp":
		switch port {
		case 80, 443, 2053, 2083, 2087, 2096, 8443:
			return true
		}
	case "udp":
		return port == 443 || port >= 19294 && port <= 19344 || port >= 50000 && port <= 50100
	}
	return false
}

// The service owns this tree. Validate the entire flat directory before
// launching, including DLLs, interpreted scripts and data loaded by the helper.
func verifyZapret(folder string, pins map[string]string) error {
	invalid := errors.New("invalid managed Zapret package")
	for _, path := range []string{filepath.Dir(filepath.Dir(folder)), filepath.Dir(folder), folder} {
		name, err := windows.UTF16PtrFromString(path)
		if err != nil {
			return err
		}
		flags, err := windows.GetFileAttributes(name)
		if err != nil || flags&(windows.FILE_ATTRIBUTE_REPARSE_POINT|windows.FILE_ATTRIBUTE_DIRECTORY) != windows.FILE_ATTRIBUTE_DIRECTORY {
			return invalid
		}
	}
	entries, err := os.ReadDir(folder)
	if err != nil || len(entries) != len(pins) || len(entries) == 0 {
		return invalid
	}
	for _, entry := range entries {
		pin, ok := pins[entry.Name()]
		if !ok || !entry.Type().IsRegular() {
			return invalid
		}
		info, err := entry.Info()
		if err != nil || info.Size() < 1 || info.Size() > 4<<20 {
			return invalid
		}
		data, err := os.ReadFile(filepath.Join(folder, entry.Name()))
		if err != nil || fmt.Sprintf("%x", sha256.Sum256(data)) != pin {
			return invalid
		}
	}
	return nil
}

// The port constructor restricts the remote endpoints. The additional AND
// condition requires the local end to be in the router's exclusive reservation.
// A raw part (OR) would include unrelated applications on this PC.
func zapretArgs(tf, tl, uf, ul uint16) ([]string, error) {
	if tf < 1024 || uf < 1024 || tl < tf || ul < uf || tl-tf >= 1024 || ul-uf >= 256 {
		return nil, errors.New("invalid Direct port reservation")
	}
	local := func(proto string, start, end uint16) string {
		return fmt.Sprintf("(%[1]s and ((outbound and %[1]s.SrcPort >= %[2]d and %[1]s.SrcPort <= %[3]d) or (inbound and %[1]s.DstPort >= %[2]d and %[1]s.DstPort <= %[3]d)))", proto, start, end)
	}
	filter := "!loopback and !impostor and (" + local("tcp", tf, tl) + " or " + local("udp", uf, ul) + ")"
	args := []string{
		"--wf-tcp-out=80,443,2053,2083,2087,2096,8443",
		"--wf-udp-out=443,19294-19344,50000-50100",
		"--wf-raw-filter=" + filter,
		"--lua-init=@blobs.lua", "--lua-init=@zapret-lib.lua",
		"--lua-init=@zapret-antidpi.lua", "--lua-init=@zapret-auto.lua",
	}
	// Fixed profiles derived from Flowseal 2.0.0 General and ALT variants.
	// Zapret's own per-host failure detector advances the strategy using
	// real traffic. No background website probes or downloaded batch commands.
	profile := func(ports, targets, payload string, choices ...string) {
		if len(args) > 7 {
			args = append(args, "--new")
		}
		args = append(args, ports, "--ipset-exclude=ipset-exclude.txt", "--hostlist-exclude=list-exclude.txt")
		args = append(args, strings.Fields(targets)...)
		args = append(args, "--in-range=-n8", "--lua-desync=circular", "--in-range=x", "--payload="+payload)
		for i, choice := range choices {
			args = append(args, fmt.Sprintf("--lua-desync=%s:strategy=%d", choice, i+1))
		}
	}
	profile("--filter-udp=443", "--hostlist=list-general.txt --hostlist=list-google.txt", "quic_initial",
		"fake:blob=quic_google:repeats=6", "fake:blob=quic_google2:repeats=4")
	profile("--filter-udp=19294-19344,50000-50100", "--filter-l7=discord,stun", "discord_ip_discovery,stun",
		"fake:blob=ACTIVE_DISCORD:repeats=6", "fake:blob=quic_google2:repeats=3")
	profile("--filter-tcp=2053,2083,2087,2096,8443", "--hostlist-domains=discord.media", "tls_client_hello",
		"multisplit:pos=1:seqovl=681:seqovl_pattern=tls_google", "multisplit:pos=2:seqovl=652:seqovl_pattern=tls_google")
	profile("--filter-tcp=443", "--hostlist=list-google.txt", "tls_client_hello",
		"multisplit:pos=1:seqovl=681:seqovl_pattern=tls_google:ip_id=zero", "multisplit:pos=2:seqovl=652:seqovl_pattern=tls_google:ip_id=zero")
	profile("--filter-tcp=80,443", "--hostlist=list-general.txt", "tls_client_hello,http_req",
		"multisplit:pos=1:seqovl=568:seqovl_pattern=tls_4pda", "multisplit:pos=2:seqovl=652:seqovl_pattern=tls_google")
	return args, nil
}

func zapretCommand(folder string, tf, tl, uf, ul uint16) (*exec.Cmd, error) {
	if !filepath.IsAbs(folder) || filepath.Base(folder) != zapretVersion {
		return nil, errors.New("unrecognized package")
	}
	if err := verifyZapret(folder, zapretFiles); err != nil {
		return nil, err
	}
	args, err := zapretArgs(tf, tl, uf, ul)
	if err != nil {
		return nil, err
	}
	cmd := exec.Command(filepath.Join(folder, "winws2.exe"), args...)
	cmd.Dir = folder
	return cmd, nil
}
