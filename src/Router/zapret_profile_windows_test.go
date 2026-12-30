package route

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestHappyZapretProfile(t *testing.T) {
	for _, v := range [][4]uint16{{0, 65535, 1, 2}, {3000, 2000, 4000, 5000}, {3000, 5000, 4000, 4100}, {3000, 3100, 4000, 5000}} {
		if _, err := zapretArgs(v[0], v[1], v[2], v[3]); err == nil {
			t.Fatal("unsafe reservation")
		}
	}
	args, err := zapretArgs(30000, 31023, 50000, 50255)
	if err != nil {
		t.Fatal(err)
	}
	if !strings.HasPrefix(args[2], "--wf-raw-filter=") {
		t.Fatal("missing AND restriction")
	}
	for _, key := range []string{"!loopback", "!impostor", "outbound and tcp.SrcPort >= 30000", "inbound and tcp.DstPort >= 30000", "tcp.DstPort <= 31023", "udp.SrcPort >= 50000", "udp.DstPort <= 50255"} {
		if !strings.Contains(args[2], key) {
			t.Fatal(key)
		}
	}
	joined := strings.Join(args, " ")
	if strings.Contains(joined, "--wf-raw-part") || strings.Count(joined, "--new") != 4 || strings.Count(joined, "--lua-desync=circular") != 5 || strings.Count(joined, ":strategy=2") != 5 {
		t.Fatal("profile scope")
	}
	for _, f := range []string{"zapret-auto.lua", "zapret-antidpi.lua", "zapret-lib.lua", "winws2.exe", "WinDivert.dll", "WinDivert64.sys", "cygwin1.dll", "blobs.lua", "list-general.txt", "list-google.txt"} {
		if len(zapretFiles[f]) != 64 {
			t.Fatal("missing file pin", f)
		}
	}
	if !zapretPort("tcp", 443) || !zapretPort("udp", 50005) || zapretPort("tcp", 50005) || zapretPort("udp", 53) || zapretPort("tcp", 22) {
		t.Fatal("unexpected profile ports")
	}
}

func TestHappyZapretIntegrity(t *testing.T) {
	dir := filepath.Join(t.TempDir(), "Zapret", zapretVersion)
	if err := os.MkdirAll(dir, 0700); err != nil {
		t.Fatal(err)
	}
	pins := map[string]string{"data.txt": "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"}
	file := filepath.Join(dir, "data.txt")
	if err := os.WriteFile(file, []byte("abc"), 0600); err != nil {
		t.Fatal(err)
	}
	if err := verifyZapret(dir, pins); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(file, []byte("def"), 0600); err != nil {
		t.Fatal(err)
	}
	if verifyZapret(dir, pins) == nil {
		t.Fatal("modified data")
	}
	if _, err := zapretCommand(dir, 30000, 31023, 50000, 50255); err == nil {
		t.Fatal("incomplete installation")
	}
}
