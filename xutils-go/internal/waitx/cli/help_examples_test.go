package cli

import (
	"context"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/xutils/xutils-go/internal/waitx/core"
)

func TestCurrentHelpExamplesRun(t *testing.T) {
	bin := buildWaitx(t)
	dir := t.TempDir()
	if err := os.WriteFile(filepath.Join(dir, "ready.txt"), []byte("ready\n"), 0600); err != nil {
		t.Fatal(err)
	}
	examples := []struct {
		command string
		code    int
	}{
		{"waitx --timeout 30s file ./ready.txt", 0},
		{"waitx --once file . -- hostname", 0},
		{"waitx --json --once file .", 0},
	}
	for _, kind := range []core.Kind{core.KindFile, core.KindTCP, core.KindHTTP, core.KindPid, core.KindName, core.KindUnix, core.KindUDP} {
		help, _, code := runCLI(string(kind), "--help")
		if code != 0 {
			t.Fatal(code)
		}
		for i, command := range targetHelpExamples(kind) {
			if !strings.Contains(help, command) {
				t.Fatalf("%s帮助遗漏示例%s", kind, command)
			}
			code := 0
			if kind == core.KindHTTP || ((kind == core.KindTCP || kind == core.KindName || kind == core.KindUnix || kind == core.KindUDP) && i == 0) {
				code = 1
			}
			if kind == core.KindUnix && !core.AFUNIXSupported() {
				code = 3
			}
			examples = append(examples, struct {
				command string
				code    int
			}{command, code})
		}
	}
	for _, example := range examples {
		t.Run(example.command, func(t *testing.T) {
			ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
			defer cancel()
			cmd := exec.CommandContext(ctx, bin, strings.Fields(example.command)[1:]...)
			cmd.Dir = dir
			out, err := cmd.CombinedOutput()
			if ctx.Err() != nil {
				t.Fatalf("示例未在时限内结束：%v output=%s", ctx.Err(), out)
			}
			actual := 0
			if err != nil {
				if ee, ok := err.(*exec.ExitError); ok {
					actual = ee.ExitCode()
				} else {
					t.Fatal(err)
				}
			}
			if actual != example.code {
				t.Fatalf("exit=%d want=%d output=%s", actual, example.code, out)
			}
		})
	}
	for _, shell := range []string{"bash", "zsh", "pwsh"} {
		out, err := exec.Command(bin, "--completion", shell).Output()
		if err != nil || len(out) == 0 {
			t.Fatalf("补全重定向示例%s：%v", shell, err)
		}
		if err := os.WriteFile(filepath.Join(dir, "waitx."+shell), out, 0600); err != nil {
			t.Fatal(err)
		}
	}
}
