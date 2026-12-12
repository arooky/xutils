package core

import (
	"fmt"
	"io"
	"os"
	"path/filepath"
	"reflect"
	"strings"
	"testing"
	"time"
)

func TestFollowStreamOnly(t *testing.T) {
	for _, input := range []string{"-", "app.log"} {
		t.Run(input, func(t *testing.T) {
			const n = 18000
			line := "2026-11-01T00:00:00Z ERROR " + strings.Repeat("中", 12) + "\r\n"
			body := strings.Repeat(line, n)
			var stdin io.Reader
			path := input
			if input == "-" {
				stdin = strings.NewReader(body)
			} else {
				path = filepath.Join(t.TempDir(), input)
				if err := os.WriteFile(path, []byte(body), 0600); err != nil {
					t.Fatal(err)
				}
			}
			now := time.Unix(1, 0)
			count := 0
			control := FollowCtl{StreamOnly: true, Idle: time.Millisecond, Now: func() time.Time { return now },
				Sleep: func(d time.Duration) {
					now = now.Add(d)
					if input == "-" {
						time.Sleep(time.Microsecond)
					}
				},
				OnEvent: func(ev Event, scanned, matched int) {
					count++
					if ev.Line != count || matched != count || scanned < matched || (input != "-" && scanned != n) {
						t.Fatalf("第 %d 条收到行 %d、累计 %d/%d", count, ev.Line, matched, scanned)
					}
				},
			}
			got := ScanFollow([]string{path}, stdin, Filter{}, control)
			if got.ExitCode != 0 || count != n || got.Report.Matched != n || got.Report.Scanned != n || len(got.Report.Events) != 0 {
				t.Fatalf("持续输出不应持有历史事件，退出 %d，已发出 %d", got.ExitCode, count)
			}
		})
	}
}

func TestFollowChunkedAppend(t *testing.T) {
	path := filepath.Join(t.TempDir(), "app.log")
	if err := os.WriteFile(path, []byte("before\r\n部分"), 0600); err != nil {
		t.Fatal(err)
	}
	stop := make(chan struct{})
	now := time.Unix(1, 0)
	ticks := 0
	total := 0
	ctrl := FollowCtl{StreamOnly: true, Stop: stop, Now: func() time.Time { return now },
		Sleep: func(d time.Duration) {
			now = now.Add(d)
			ticks++
			if ticks == 1 {
				f, err := os.OpenFile(path, os.O_APPEND|os.O_WRONLY, 0)
				if err != nil {
					t.Fatal(err)
				}
				_, err = f.WriteString("命中\n" + strings.Repeat("连续命中\n", 20000) + "after\n")
				if err != nil {
					t.Fatal(err)
				}
				if err = f.Close(); err != nil {
					t.Fatal(err)
				}
			} else {
				close(stop)
			}
		},
		OnEvent: func(ev Event, scanned, matched int) {
			total++
			if ev.Line != total || (total == 1 && (ev.Role != RoleContext || matched != 0 || scanned != 2)) ||
				(total == 2 && (ev.Message != "部分命中" || ev.Role != RoleMatch || matched != 1)) ||
				(total == 20003 && (ev.Role != RoleContext || matched != 20001)) {
				t.Fatalf("第 %d 条输出异常，%+v", total, ev)
			}
		},
	}
	one := 1
	out := ScanFollowExclude([]string{path}, nil, Filter{HasContains: true, Contains: "命中"}, ctrl, nil, Context{Before: &one, After: &one})
	if out.ExitCode != 0 || total != 20003 || out.Report.Matched != 20001 || len(out.Report.Events) != 0 {
		t.Fatalf("退出 %d，已发出 %d", out.ExitCode, total)
	}
}

func TestFollowBatchFailure(t *testing.T) {
	input := Input{Format: "jsonl", MessageField: "msg", TimeField: "time", LevelField: "level"}
	for _, NUL := range []bool{false, true} {
		t.Run(fmt.Sprint("NUL=", NUL), func(t *testing.T) {
			const good = "{\"msg\":\"ok\"}\n"
			body := strings.Repeat(good, 6000) + "[]\n"
			want, emitted := CodeInvalidRecord, 6000
			if NUL {
				body += strings.Repeat(" ", followChunk) + "\x00"
				want, emitted = CodeBinaryFile, 0
			}
			path := filepath.Join(t.TempDir(), "batch")
			if err := os.WriteFile(path, []byte(body), 0600); err != nil {
				t.Fatal(err)
			}
			count := 0
			acc := followAcc{streamOnly: true, onEvent: func(Event, int, int) { count++ }}
			tail := fileTail{path: path, display: path, ext: Extractor{input: input}}
			_, err := tail.readNew(&acc, nil)
			if err == nil || err.Code != want || count != emitted {
				t.Fatalf("追加得到 %v 和 %d 条", err, count)
			}
			count = 0
			out := ScanFollow([]string{path}, nil, Filter{}, FollowCtl{Input: input, StreamOnly: true, OnEvent: acc.onEvent, Now: time.Now, Timeout: time.Second})
			if out.Err == nil || out.Err.Code != want || count != 0 {
				t.Fatalf("初始无效内容不能提前发出，得到 %v 和 %d 条", out.Err, count)
			}
		})
	}
}

// 比较同一输入整段与任意分块时的行号、内容、时间、级别及错误类别。
func FuzzFollowChunking(f *testing.F) {
	for _, seed := range []string{"", "\ufeff中\r\nline\rend", "\xef\xbb", "\n\r\n", "ERROR msg\n  more\r\n", "\ufeff{\"msg\":\"中\"}\n{\"msg\":\"\"}", "{\"msg\":null}\r", "{\"msg\":\"test\"}\n[]"} {
		f.Add(seed, uint8(1), false)
		f.Add(seed, uint8(3), true)
	}
	f.Fuzz(func(t *testing.T, body string, width uint8, jsonl bool) {
		if len(body) > 32768 || strings.IndexByte(body, 0) >= 0 {
			return
		} // NUL 另测整批拒绝
		input := Input{}
		if jsonl {
			input = Input{Format: "jsonl", MessageField: "msg", TimeField: "time", LevelField: "level"}
		}
		parse := func(size int) ([]Event, string) {
			x := Extractor{input: input}
			text := body
			var out []Event
			for len(text) > 0 {
				n := min(size, len(text))
				events, err := x.Push(text[:n])
				out = append(out, events...)
				if err != nil {
					return out, err.Code
				}
				text = text[n:]
			}
			events, err := x.Flush()
			if err != nil {
				return out, err.Code
			}
			return append(out, events...), ""
		}
		whole, code := parse(len(body) + 1)
		split, other := parse(int(width) + 1)
		if code != other || !reflect.DeepEqual(whole, split) {
			t.Fatalf("整段与分块结果不同，%d/%s 与 %d/%s", len(whole), code, len(split), other)
		}
	})
}
