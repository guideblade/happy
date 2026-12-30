package route

import (
	"context"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"time"
	"unsafe"

	"github.com/sagernet/sing-box/common/dialer"
	"golang.org/x/sys/windows"
)

// Only the system router started by Guard may watch the protected marker.
// Never read a helper path, executable arguments or a filter from user input.
func monitorZapret(ctx context.Context) {
	user, err := windows.GetCurrentProcessToken().GetTokenUser()
	if err != nil || !user.User.Sid.IsWellKnown(windows.WinLocalSystemSid) {
		return
	}
	programFiles, err := windows.KnownFolderPath(windows.FOLDERID_ProgramFiles, 0)
	if err != nil {
		return
	}
	root := filepath.Join(programFiles, "RouteLock")
	binary, err := os.Executable()
	if err != nil || !strings.EqualFold(binary, filepath.Join(root, "Private", "sing-box.exe")) {
		return
	}
	w := zapretWatch{root: root, start: startZapret}
	defer w.stop()
	timer := time.NewTicker(2 * time.Second)
	defer timer.Stop()
	for {
		w.poll(time.Now())
		select {
		case <-ctx.Done():
			return
		case <-timer.C:
		}
	}
}

type zapretWatch struct {
	root                           string
	start                          func(string) (*zapretChild, error)
	child                          *zapretChild
	marker, started, retry, report time.Time
	delay                          time.Duration
	status                         string
}

func (w *zapretWatch) stop() {
	if w.child != nil {
		w.child.close()
		w.child = nil
	}
}

func (w *zapretWatch) reportState(now time.Time, state string) {
	if w.status == state && now.Before(w.report) {
		return
	}
	f, err := os.CreateTemp(w.root, ".zapret-state-")
	if err != nil {
		return
	}
	defer os.Remove(f.Name())
	_, err = fmt.Fprintf(f, "%s %d %s", zapretVersion, os.Getpid(), state)
	if closeErr := f.Close(); err != nil || closeErr != nil {
		return
	}
	if os.Rename(f.Name(), filepath.Join(w.root, "zapret-state.txt")) == nil {
		w.report = now.Add(6 * time.Second)
		w.status = state
	}
}

func readZapretMarker(root string) (time.Time, bool) {
	file := filepath.Join(root, "zapret.txt")
	info, err := os.Lstat(file)
	if err != nil || !info.Mode().IsRegular() || info.Size() > 64 {
		return time.Time{}, false
	}
	data, err := os.ReadFile(file)
	if err != nil || strings.TrimSpace(string(data)) != zapretVersion {
		return time.Time{}, false
	}
	return info.ModTime(), true
}

func (w *zapretWatch) poll(now time.Time) {
	marker, enabled := readZapretMarker(w.root)
	if !enabled || marker != w.marker {
		w.stop()
		w.marker = marker
		w.delay = 0
		w.retry = time.Time{}
	}
	if !enabled {
		if w.status != "" && w.status != "stopped" {
			w.reportState(now, "stopped")
		}
		return
	}
	if w.child != nil && w.child.alive() {
		if now.Sub(w.started) > time.Minute {
			w.delay = 0
		}
		w.reportState(now, "running")
		return
	}
	if w.child == nil {
		if now.Before(w.retry) {
			w.reportState(now, "failed")
			return
		}
		folder := filepath.Join(w.root, "Private", "Zapret", zapretVersion)
		child, err := w.start(folder)
		if err == nil {
			w.child = child
			// A disable or repair may race verification and driver startup.
			if stamp, ok := readZapretMarker(w.root); !ok || stamp != marker {
				w.stop()
				w.reportState(now, "stopped")
				return
			}
			child.ports.Activate(child.host)
			w.started = now
			w.reportState(now, "running")
			return
		}
	}
	w.stop()
	w.delay = min(5*time.Minute, max(5*time.Second, w.delay*2))
	w.retry = now.Add(w.delay)
	w.reportState(now, "failed")
}

type zapretChild struct {
	ports        *dialer.HappyDirectPorts
	host         func(string) bool
	job, process windows.Handle
}

func (c *zapretChild) alive() bool {
	status, err := windows.WaitForSingleObject(c.process, 0)
	return err == nil && status == uint32(windows.WAIT_TIMEOUT)
}

func (c *zapretChild) close() {
	c.ports.Deactivate()
	if c.job != 0 {
		windows.CloseHandle(c.job)
	}
	if c.process != 0 {
		// Keep the ports reserved until the filter is gone.
		windows.WaitForSingleObject(c.process, windows.INFINITE)
		windows.CloseHandle(c.process)
	}
	c.ports.Close()
}

func startZapret(folder string) (*zapretChild, error) {
	ports, err := dialer.ReserveHappyDirect(zapretPort)
	if err != nil {
		return nil, err
	}
	cmd, err := zapretCommand(folder, ports.UDP.First, ports.UDP.Last)
	if err != nil {
		ports.Close()
		return nil, err
	}
	host, err := loadZapretHosts(folder)
	if err != nil {
		ports.Close()
		return nil, err
	}
	child := &zapretChild{ports: ports, host: host}
	if err = child.spawn(cmd); err != nil {
		child.close()
		return nil, err
	}
	status, err := windows.WaitForSingleObject(child.process, 500)
	if err != nil || status != uint32(windows.WAIT_TIMEOUT) {
		child.close()
		return nil, fmt.Errorf("zapret exited during startup")
	}
	return child, nil
}

// Guard's outer job covers both processes. This inner job additionally closes
// the filter on router crash. Inherit no handles and never run outside the job.
func (c *zapretChild) spawn(cmd *exec.Cmd) error {
	app, err := windows.UTF16PtrFromString(cmd.Path)
	if err != nil {
		return err
	}
	dir, err := windows.UTF16PtrFromString(cmd.Dir)
	if err != nil {
		return err
	}
	line, err := windows.UTF16PtrFromString(windows.ComposeCommandLine(cmd.Args))
	if err != nil {
		return err
	}
	c.job, err = windows.CreateJobObject(nil, nil)
	if err != nil {
		return err
	}
	var limits windows.JOBOBJECT_EXTENDED_LIMIT_INFORMATION
	limits.BasicLimitInformation.LimitFlags = windows.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
	if _, err = windows.SetInformationJobObject(c.job, windows.JobObjectExtendedLimitInformation,
		uintptr(unsafe.Pointer(&limits)), uint32(unsafe.Sizeof(limits))); err != nil {
		return err
	}
	var si windows.StartupInfo
	si.Cb = uint32(unsafe.Sizeof(si))
	var pi windows.ProcessInformation
	if err = windows.CreateProcess(app, line, nil, nil, false, windows.CREATE_SUSPENDED|windows.CREATE_NO_WINDOW, nil, dir, &si, &pi); err != nil {
		return err
	}
	defer windows.CloseHandle(pi.Thread)
	c.process = pi.Process
	if err = windows.AssignProcessToJobObject(c.job, c.process); err != nil {
		windows.TerminateProcess(c.process, 1)
		return err
	}
	_, err = windows.ResumeThread(pi.Thread)
	return err
}
