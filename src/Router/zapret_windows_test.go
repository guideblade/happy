package route

import (
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/sagernet/sing-box/common/dialer"
)

func TestHappyZapretMarker(t *testing.T) {
	root := t.TempDir()
	calls := 0
	w := zapretWatch{root: root, start: func(folder string) (*zapretChild, error) {
		if folder != filepath.Join(root, "Private", "Zapret", zapretVersion) {
			t.Fatal("unexpected managed path")
		}
		calls++
		return nil, os.ErrNotExist
	}}
	now := time.Now()
	file := filepath.Join(root, "zapret.txt")
	write := func(s string) {
		if err := os.WriteFile(file, []byte(s), 0600); err != nil {
			t.Fatal(err)
		}
	}
	w.poll(now)
	write("../other")
	w.poll(now)
	if calls != 0 || w.status != "" {
		t.Fatal("disabled or unknown version started a helper")
	}
	write(zapretVersion)
	w.poll(now)
	w.poll(now.Add(4 * time.Second))
	if calls != 1 || w.status != "failed" {
		t.Fatal("no startup backoff")
	}
	w.poll(now.Add(6 * time.Second))
	if calls != 2 || w.delay != 10*time.Second {
		t.Fatal("retry")
	}
	now = now.Add(7 * time.Second)
	if err := os.Chtimes(file, now, now); err != nil {
		t.Fatal(err)
	}
	w.poll(now)
	if calls != 3 || w.delay != 5*time.Second {
		t.Fatal("manual retry should reset backoff")
	}
	if err := os.Remove(file); err != nil {
		t.Fatal(err)
	}
	w.poll(now)
	if calls != 3 || w.status != "stopped" {
		t.Fatal("disable failed")
	}
	data, err := os.ReadFile(filepath.Join(root, "zapret-state.txt"))
	if err != nil || !strings.HasSuffix(string(data), " stopped") {
		t.Fatal("missing status")
	}
}

func TestHappyZapretJob(t *testing.T) {
	// The test process launches another copy of itself, never the actual helper.
	if len(os.Args) == 2 && os.Args[1] == "-test.run=^TestHappyZapretJob$" {
		time.Sleep(20 * time.Second)
		return
	}
	self, err := os.Executable()
	if err != nil {
		t.Fatal(err)
	}
	ports, err := dialer.ReserveHappyDirect(zapretPort)
	if err != nil {
		t.Fatal(err)
	}
	child := &zapretChild{ports: ports}
	cmd := exec.Command(self, "-test.run=^TestHappyZapretJob$")
	cmd.Dir = t.TempDir()
	if err = child.spawn(cmd); err != nil {
		child.close()
		t.Fatal(err)
	}
	alive := child.alive()
	begin := time.Now()
	child.close()
	if !alive || time.Since(begin) > 5*time.Second {
		t.Fatal("job did not own helper lifetime")
	}
}
