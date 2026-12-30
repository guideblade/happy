package route

import (
	"crypto/sha256"
	"fmt"
	"os"
	"path/filepath"
	"strings"

	M "github.com/sagernet/sing/common/metadata"
)

// Every key matches itself. A true value also matches its subdomains.
type zapretHostList map[string]bool

func (hosts zapretHostList) matches(host string) bool {
	if _, ok := hosts[host]; ok {
		return true
	}
	for {
		_, parent, ok := strings.Cut(host, ".")
		if !ok {
			return false
		}
		if hosts[parent] {
			return true
		}
		host = parent
	}
}

func loadZapretHosts(folder string) (func(string) bool, error) {
	return readZapretHosts(folder, zapretFiles)
}

func readZapretHosts(folder string, pins map[string]string) (func(string) bool, error) {
	include, exclude := zapretHostList{}, zapretHostList{}
	for _, list := range []struct {
		name  string
		hosts zapretHostList
	}{
		{"list-google.txt", include},
		{"list-general.txt", include},
		{"list-exclude.txt", exclude},
	} {
		// Pin the bytes we parse, even if the folder was replaced after verification.
		data, err := os.ReadFile(filepath.Join(folder, list.name))
		if err != nil || fmt.Sprintf("%x", sha256.Sum256(data)) != pins[list.name] {
			return nil, fmt.Errorf("invalid Zapret host list %s", list.name)
		}
		for line := range strings.Lines(string(data)) {
			fields := strings.Fields(line)
			if len(fields) == 0 || strings.ContainsAny(fields[0][:1], "#;/") {
				continue
			}
			// The pinned lists use ^ for exact matches. Reject unfamiliar flags.
			name, exact := strings.CutPrefix(fields[0], "^")
			if !M.IsDomainName(name) || name == "." {
				return nil, fmt.Errorf("invalid host in %s", list.name)
			}
			name = strings.ToLower(strings.TrimSuffix(name, "."))
			list.hosts[name] = list.hosts[name] || !exact
		}
	}
	return func(host string) bool {
		if !M.IsDomainName(host) {
			return false
		}
		host = strings.ToLower(strings.TrimSuffix(host, "."))
		return include.matches(host) && !exclude.matches(host)
	}, nil
}
