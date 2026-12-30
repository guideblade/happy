package route

import (
	"crypto/sha256"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestHappyZapretHosts(t *testing.T) {
	folder := t.TempDir()
	pins := make(map[string]string)
	write := func(name, data string) {
		t.Helper()
		if err := os.WriteFile(filepath.Join(folder, name), []byte(data), 0600); err != nil {
			t.Fatal(err)
		}
		pins[name] = fmt.Sprintf("%x", sha256.Sum256([]byte(data)))
	}
	write("list-google.txt", "YouTube.com\r\ngooglevideo.com\r\n")
	write("list-general.txt", "# comment\n\n ^dns.google\ndiscord.media\n^googlevideo.com\ncdn.skip.youtube.com")
	write("list-exclude.txt", "skip.YouTube.com\r\n^private.discord.media\r\n")
	matches, err := readZapretHosts(folder, pins)
	if err != nil {
		t.Fatal(err)
	}
	for _, host := range []string{
		"youtube.com", "WWW.YouTube.COM.", "r1.cdn.googlevideo.com", "DNS.GOOGLE.",
		"discord.media", "voice.discord.media", "child.private.discord.media",
	} {
		if !matches(host) {
			t.Errorf("missing host %q", host)
		}
	}
	for _, host := range []string{
		"example.com", "www.google.com", "notyoutube.com", "youtube.com.example.com",
		"sub.dns.google", "skip.youtube.com", "CDN.skip.youtube.com.", "private.discord.media",
		"", ".", "1.1.1.1", "::1", ".youtube.com", "a..youtube.com", "youtube.com..",
		"youtube.com:443", "https://www.youtube.com", strings.Repeat("a", 64) + ".youtube.com",
	} {
		if matches(host) {
			t.Errorf("unexpected host %q", host)
		}
	}
	if _, err := loadZapretHosts(folder); err == nil {
		t.Fatal("accepted fixture with production pins")
	}
	for name, digest := range pins {
		pins[name] = strings.Repeat("0", 64)
		if _, err := readZapretHosts(folder, pins); err == nil {
			t.Errorf("accepted invalid pin for %s", name)
		}
		pins[name] = digest
	}
	write("list-exclude.txt", "!unsupported.youtube.com")
	if _, err := readZapretHosts(folder, pins); err == nil {
		t.Fatal("ignored unfamiliar exclusion syntax")
	}
}
