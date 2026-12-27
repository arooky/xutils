package cli

import (
	"bytes"
	"context"
	"os"
	"os/exec"
	"strings"
	"testing"
	"time"
)

func TestReleaseDiagnosticFullDevice(t *testing.T) {
	runReleaseDiagnosticFailure(t, func() *os.File {
		f, err := os.OpenFile("/dev/full", os.O_WRONLY, 0)
		if err != nil {
			t.Fatal(err)
		}
		return f
	})
}

func TestReleaseSingleOutputFullDevice(t *testing.T) {
	bin := buildPortcheck(t)
	s := newReleaseServer(t, "tcp4", nil)
	closed := listenThenClose(t, "tcp4", "127.0.0.1:0")
	for _, c := range []struct {
		args         []string
		want, probes int
	}{
		{[]string{s.address}, 1, 1}, {[]string{"-q", s.address}, 1, 1}, {[]string{"--json", s.address}, 1, 1},
		{[]string{closed}, 1, 0}, {[]string{"-q", closed}, 1, 0}, {[]string{"--json", closed}, 1, 0},
		{[]string{"--help"}, 1, 0}, {[]string{"-V"}, 1, 0}, {[]string{"--json", "--unknown"}, 2, 0},
		{[]string{"--json", "bad"}, 3, 0}, {[]string{"--json", "--timeout", "soon", s.address}, 3, 0},
	} {
		f, err := os.OpenFile("/dev/full", os.O_WRONLY, 0)
		if err != nil {
			t.Fatal(err)
		}
		ctx, cancel := context.WithTimeout(context.Background(), 8*time.Second)
		cmd := exec.CommandContext(ctx, bin, c.args...)
		var diag bytes.Buffer
		cmd.Stdout, cmd.Stderr = f, &diag
		start := time.Now()
		err = cmd.Run()
		elapsed, ctxErr := time.Since(start), ctx.Err()
		cancel()
		_ = f.Close()
		releaseEvidence(t, c.args, nil, nil, diag.Bytes(), cmd.ProcessState.ExitCode(), elapsed)
		if ctxErr != nil {
			t.Fatal(ctxErr)
		}
		if err == nil || cmd.ProcessState.ExitCode() != c.want || strings.Count(diag.String(), "输出错误（io_error）") != 1 || !strings.Contains(diag.String(), "no space left on device") {
			t.Errorf("args=%v exit=%v want=%d diag=%q", c.args, err, c.want, diag.String())
		}
	}
	s.expect(t, 3)
}
