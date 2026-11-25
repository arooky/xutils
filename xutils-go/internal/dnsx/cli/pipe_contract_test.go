package cli

import (
	"bytes"
	"context"
	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
	"os"
	"os/exec"
	"runtime"
	"strings"
	"testing"
	"time"
)

func TestActualOSBrokenPipeAllOutputKinds(t *testing.T) {
	bin := buildDnsx(t)
	server := dnstest.Start(t)
	cases := []struct {
		args       []string
		management bool
	}{{[]string{"--help"}, true}, {[]string{"--version"}, true}, {[]string{"--completion", "bash"}, true}, {[]string{"--completion", "zsh"}, true}, {[]string{"--completion", "pwsh"}, true}, {[]string{"--json", "--unknown"}, false}, {[]string{"--json", "--ttl", "localhost"}, false}, {[]string{"--json", "--type", "A", "--server", server, dnstest.StubName}, false}, {[]string{"--type", "A", "--server", server, dnstest.StubName}, false}, {[]string{"-q", "--type", "A", "--server", server, dnstest.StubName}, false}, {[]string{"--json", "--type", "A", "--server", server, "--repeat", "10000", "--timeout", "10ms", dnstest.StubName}, false}, {[]string{"--type", "A", "--server", server, "--repeat", "10000", "--timeout", "10ms", dnstest.StubName}, false}, {[]string{"--json", "--type", "A", "--server", server, "--jobs", "4", "-"}, false}, {[]string{"--type", "A", "--server", server, "-"}, false}}
	for _, c := range cases {
		t.Run(strings.Join(c.args, "_"), func(t *testing.T) {
			root := t.TempDir()
			read, write, e := os.Pipe()
			if e != nil {
				t.Fatal(e)
			}
			_ = read.Close()
			ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
			defer cancel()
			cmd := exec.CommandContext(ctx, bin, c.args...)
			cmd.Env = append(os.Environ(), "TEMP="+root, "TMPDIR="+root, "TMP="+root)
			cmd.Stdout = write
			cmd.Stdin = strings.NewReader(dnstest.StubName + "\n" + dnstest.StubName + "\n")
			var stderr bytes.Buffer
			cmd.Stderr = &stderr
			e = cmd.Start()
			_ = write.Close()
			if e != nil {
				t.Fatal(e)
			}
			e = cmd.Wait()
			if !expectedDNSPipeExit(e, c.management) {
				t.Fatalf("断管退出错误：%v stderr=%q", e, stderr.String())
			}
			if runtime.GOOS == "windows" || !c.management {
				if strings.Count(stderr.String(), "输出错误（io_error）") != 1 && strings.Count(stderr.String(), "输入/输出错误（io_error）") != 1 {
					t.Fatalf("缺少唯一写失败诊断：%q", stderr.String())
				}
			}
			files, _ := os.ReadDir(root)
			if len(files) != 0 {
				t.Fatalf("断管遗留私有暂存：%v", files)
			}
			t.Logf("argv=%q exit=%v stderr=%q privateLeftovers=0", c.args, e, stderr.String())
		})
	}
}
