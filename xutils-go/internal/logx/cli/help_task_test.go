package cli

import (
	"bytes"
	"path/filepath"
	"regexp"
	"strings"
	"testing"
	"time"
)

func TestHelpTaskLayersAndCompleteOptions(t *testing.T) {
	out, errb, code := runCLI("--help")
	if code != 0 || errb != "" {
		t.Fatalf("help: %d %q %q", code, out, errb)
	}
	previous := -1
	for _, heading := range []string{"用法：", "示例：筛选已有日志", "示例：跟随追加日志", "输入选项：", "筛选与上下文选项：", "跟随选项：", "输出与通用选项：", "输入与输出：", "跟随与资源边界：", "退出码："} {
		pos := strings.Index(out, heading)
		if pos <= previous {
			t.Fatalf("帮助层级缺失或顺序错误：%q", heading)
		}
		previous = pos
	}
	// 只统计选项定义行；说明与示例中的同名选项不计数。
	options := out[strings.Index(out, "输入选项："):strings.Index(out, "输入与输出：")]
	definitions := regexp.MustCompile(`(?m)^\s+(?:-\w, )?--([a-z-]+)\b`).FindAllStringSubmatch(options, -1)
	counts := map[string]int{}
	for _, item := range definitions {
		counts[item[1]]++
	}
	for _, name := range strings.Fields("input-format time-field level-field message-field exclude level since until contains regex after-context before-context context follow idle-timeout timeout json quiet verbose no-color help version field stats bucket compare-window group-by group-with ratio-field top completion") {
		if counts[name] != 1 {
			t.Errorf("--%s 选项定义次数=%d", name, counts[name])
		}
	}
	if len(definitions) != 31 {
		t.Errorf("完整选项应为31，得到%d", len(definitions))
	}
	for _, phrase := range []string{`(default "text")`, `(default "time")`, `(default "level")`, `(default "msg")`, "单独的 -", "不发现新文件", "前上下文窗口", "私有临时磁盘", "累计结果", "124"} {
		if !strings.Contains(out, phrase) {
			t.Errorf("缺少默认值或边界：%q", phrase)
		}
	}
	for _, internal := range []string{"envelope", "冻结 now", "ELK", "ingest"} {
		if strings.Contains(out, internal) {
			t.Errorf("用户帮助仍含无关实现术语：%q", internal)
		}
	}
}

// 三条跟随帮助示例均验证文件确实增长后输出追加事件，不只检查初始快照。
func TestFollowHelpExamplesAppend(t *testing.T) {
	for _, mode := range []string{"人读", "JSONL", "上下文"} {
		t.Run(mode, func(t *testing.T) {
			path := filepath.Join(t.TempDir(), "app.log")
			writeFile(t, path, "2026-11-03T08:00:00Z INFO started\n2026-11-03T08:00:01Z ERROR connection refused\n2026-11-03T08:00:02Z INFO recovered\n")
			args := []string{"-f", "--idle-timeout", "500ms", path}
			if mode == "JSONL" {
				args = append(args, "--json")
			} else if mode == "上下文" {
				args = append(args, "-C", "1", "--contains", "connection refused")
			}
			ctl := steppedCtl(appendFile(t, path, "2026-11-03T08:00:03Z WARN retrying\n2026-11-03T08:00:04Z ERROR connection refused again\n2026-11-03T08:00:05Z INFO done\n"))
			out, errb, code := runCLIWith(time.Date(2026, 11, 3, 8, 0, 0, 0, time.UTC), ctl, nil, args...)
			if code != 0 || errb != "" {
				t.Fatalf("%d %q %q", code, out, errb)
			}
			if mode == "JSONL" {
				envs := decodeJSONL(t, out)
				if len(envs) != 6 {
					t.Fatalf("初始3条+追加3条且无汇总，应为6行：%s", out)
				}
				for i, env := range envs {
					if !env.OK || env.Result == nil || len(env.Result.Events) != 1 || env.Result.Events[0].Line != i+1 {
						t.Fatalf("JSONL 行%d：%+v", i, env)
					}
				}
				if envs[0].Result.Events[0].Message != "started" || envs[4].Result.Events[0].Message != "connection refused again" || envs[5].Result.Events[0].Message != "done" {
					t.Fatal(out)
				}
				return
			}
			lines := strings.Split(strings.TrimSuffix(out, "\n"), "\n")
			if len(lines) != 6 || !strings.Contains(lines[4], "connection refused again") || !strings.HasSuffix(lines[5], "\tdone") {
				t.Fatalf("初始与追加输出错误：%s", out)
			}
			if mode == "上下文" {
				for i, line := range lines {
					role := "context"
					if i == 1 || i == 4 {
						role = "match"
					}
					if !strings.HasPrefix(line, role+"\t") {
						t.Fatalf("上下文角色错误：%s", line)
					}
				}
			}
		})
	}
}

func TestPipeHelpExample(t *testing.T) {
	for _, newline := range []string{"\n", "\r\n"} {
		out, diagnostic, code := runCLIStdin(bytes.NewReader([]byte("connection refused"+newline)), "--contains", "refused", "-")
		if code != 0 || diagnostic != "" || out != "-\t-\tconnection refused\n" {
			t.Fatalf("%d %q %q", code, out, diagnostic)
		}
	}
}
