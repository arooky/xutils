package core

import (
	"context"
	"os"
	"path/filepath"
	"syscall"
	"testing"
	"time"
)

func TestProcNameReadGaps(t *testing.T) {
	root := t.TempDir()
	for _, pid := range []string{"12", "34"} {
		if err := os.Mkdir(filepath.Join(root, pid), 0700); err != nil {
			t.Fatal(err)
		}
	}
	for _, tc := range []struct {
		label, first, second string
		firstErr, secondErr  error
		positive, inverted   int
	}{
		{"普通", "job\n", "other\n", nil, nil, 0, 1},
		{"末尾 CR", "job\r\n", "other\n", nil, nil, 1, 0},
		{"末尾 LF", "job\n\n", "other\n", nil, nil, 1, 0},
		{"进程退出", "", "", syscall.ENOENT, syscall.ESRCH, 1, 0},
		{"未读完", "job", "other\n", nil, nil, 1, 1},
		{"空读取", "", "other\n", nil, nil, 1, 1},
		{"读失败", "", "other\n", syscall.EIO, nil, 1, 1},
		{"权限优先", "", "", syscall.EIO, syscall.EACCES, 5, 5},
		{"读失败不覆盖权限", "", "", syscall.EPERM, syscall.EIO, 5, 5},
		{"其他项无权限仍可确认", "", "job\n", syscall.EACCES, nil, 0, 1},
		{"先命中再有错误", "job\n", "", nil, syscall.EIO, 0, 1},
	} {
		t.Run(tc.label, func(t *testing.T) {
			read := func(path string) ([]byte, error) {
				data, err := tc.first, tc.firstErr
				if path == filepath.Join(root, "34", "comm") {
					data, err = tc.second, tc.secondErr
				} else if path != filepath.Join(root, "12", "comm") {
					t.Fatalf("意外路径 %q", path)
				}
				if err != nil {
					err = &os.PathError{Op: "open", Path: path, Err: err}
				}
				return []byte(data), err
			}
			probe := func(context.Context) ProbeResult {
				return nameResult(countProcNames(root, "job", read))
			}
			for _, invert := range []bool{false, true} {
				want := tc.positive
				if invert {
					want = tc.inverted
				}
				ctx := context.Background()
				out := Wait(ctx, Options{Kind: KindName, Target: "job", Probe: probe, Once: true, Invert: invert})
				ran := false
				out = ExecAfterWait(ctx, nil, out, []string{"marker"}, fakeRunner{ran: &ran}, nil, nil, nil)
				if out.ExitCode != want || ran != (want == 0) || out.Report.Satisfied != (want == 0) {
					t.Fatalf("invert=%v 期望 %d，实际 %+v，执行=%v", invert, want, out, ran)
				}
				if tc.positive == 1 && tc.inverted == 1 && out.Report.LastMessage != "process table incomplete" {
					t.Fatalf("错误消息 %q", out.Report.LastMessage)
				}
			}
		})
	}
}

func TestNameReadGapRetryAndTimeout(t *testing.T) {
	for _, recover := range []bool{false, true} {
		now := time.Unix(0, 0)
		calls := 0
		out := Wait(context.Background(), Options{
			Kind: KindName, Target: "job", Invert: true, Interval: time.Second, Timeout: 2 * time.Second,
			Now: func() time.Time { return now },
			Sleep: func(_ context.Context, d time.Duration, _ <-chan os.Signal) (os.Signal, error) {
				now = now.Add(d)
				return nil, nil
			},
			Probe: func(context.Context) ProbeResult {
				calls++
				if calls == 2 && recover {
					return nameResult(0, nil)
				}
				return nameResult(0, os.ErrPermission)
			},
		})
		want := ExitTimeout
		if recover {
			want = ExitOK
		}
		if out.ExitCode != want || calls != 2 || out.Report.Satisfied != recover {
			t.Fatalf("recover=%v 调用=%d 结果=%+v", recover, calls, out)
		}
	}
}
