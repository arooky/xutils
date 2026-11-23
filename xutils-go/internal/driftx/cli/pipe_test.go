package cli

import (
	"bytes"
	"context"
	"os"
	"os/exec"
	"runtime"
	"strings"
	"testing"
	"time"
)

func TestActualOSBrokenPipeEveryOutputBranch(t *testing.T) {
	h := newAcceptance(t)
	h.run(0, "snapshot", "--scope", "path", "env.json")
	h.run(0, "snapshot", "--scope", "path", "before.json")
	h.run(0, "snapshot", "--scope", "path", "after.json")
	cases := [][]string{{"--help"}, {"snapshot", "target", "--help"}, {"diff", "left", "right", "--help"}, {"check", "base", "--help"}, {"--version"}, {"--completion", "bash"}, {"--completion", "zsh"}, {"--completion", "pwsh"}, {"--json", "--unknown"}, {"--json", "unknown"}, {"--json", "diff", "missing", "after.json"}, {"snapshot", "--scope", "path", "--dry-run", "env.json"}, {"snapshot", "--scope", "path", "--dry-run", "--json", "env.json"}, {"snapshot", "--scope", "path", "--dry-run", "-q", "env.json"}, {"diff", "--scope", "path", "before.json", "after.json"}, {"diff", "--json", "before.json", "after.json"}, {"check", "--scope", "path", "env.json"}, {"check", "--scope", "path", "--json", "env.json"}}
	for i, args := range cases {
		t.Run(strings.Join(args, "_"), func(t *testing.T) {
			read, write, e := os.Pipe()
			if e != nil {
				t.Fatal(e)
			}
			_ = read.Close()
			ctx, cancel := context.WithTimeout(context.Background(), 4*time.Second)
			defer cancel()
			cmd := exec.CommandContext(ctx, h.bin, args...)
			cmd.Dir = h.dir
			cmd.Env = h.env
			cmd.Stdout = write
			var stderr bytes.Buffer
			cmd.Stderr = &stderr
			e = cmd.Start()
			_ = write.Close()
			if e != nil {
				t.Fatal(e)
			}
			e = cmd.Wait()
			if ctx.Err() != nil {
				t.Fatal("断管后未及时退出")
			}
			if !isExpectedBrokenPipeExit(e) {
				t.Fatalf("实际断管返回不正确：%v stderr=%q", e, stderr.String())
			}
			if runtime.GOOS == "windows" && strings.Count(stderr.String(), "无法写入输出") != 1 {
				t.Fatalf("Windows断管缺少唯一诊断：%q", stderr.String())
			}
			t.Logf("分支%d argv=%q exit=%v stderr=%q", i, args, e, stderr.String())
		})
	}
}
