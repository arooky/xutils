package cli

import (
	"os"
	"path/filepath"
	"testing"
)

// 明确路径的存在性与可执行性分开；保留真正不存在的127及重试边界负例。
func TestExec_ExplicitPathClassification(t *testing.T) {
	bin := buildRetryx(t)
	dir := t.TempDir()
	for _, name := range []string{"普通文件", "普通文件.txt", "无效程序.exe", "目录", "目录.exe"} {
		t.Run(name, func(t *testing.T) {
			path := filepath.Join(dir, name)
			if name == "目录" || name == "目录.exe" {
				if err := os.Mkdir(path, 0700); err != nil {
					t.Fatal(err)
				}
			} else if err := os.WriteFile(path, []byte("自建非执行内容"), 0600); err != nil {
				t.Fatal(err)
			}
			for _, tc := range []struct {
				name     string
				flags    []string
				attempts int
				machine  string
			}{
				{"默认重试", nil, 2, "retries_exhausted"},
				{"126白名单", []string{"--retry-on-exit", "126"}, 2, "retries_exhausted"},
				{"白名单未中", []string{"--retry-on-exit", "1"}, 1, ""},
				{"黑名单优先", []string{"--retry-on-exit", "126", "--fail-on-exit", "126"}, 1, "fail_on_triggered"},
			} {
				t.Run(tc.name, func(t *testing.T) {
					args := append([]string{"--json", "-n", "2", "-d", "1ms"}, tc.flags...)
					args = append(args, "--", path)
					out, _, code := runRetryxBounded(t, stderrOverlongDeadline, bin, args...)
					env := decodeEnvelope(t, out)
					if code != 126 || env.OK || env.Result == nil || env.Result.AttemptsUsed != tc.attempts || env.Result.FinalExitCode != 126 {
						t.Fatalf("明确存在对象应126且参与判定：code=%d env=%+v", code, env)
					}
					if tc.machine == "" {
						if env.Error != nil {
							t.Fatalf("不应报耗尽：%+v", env.Error)
						}
					} else if env.Error == nil || env.Error.Code != tc.machine {
						t.Fatalf("error=%+v", env.Error)
					}
				})
			}
		})
	}
	for _, path := range []string{filepath.Join(dir, "不存在.exe"), "nonexist-retryx-contract-c42f19"} {
		out, _, code := runRetryxBounded(t, stderrOverlongDeadline, bin, "--json", "-n", "2", "-d", "1ms", "--", path)
		env := decodeEnvelope(t, out)
		if code != 127 || env.Result != nil || env.Error == nil || env.Error.Code != "command_not_found" {
			t.Fatalf("不存在应127且无尝试：code=%d env=%+v", code, env)
		}
	}
}
