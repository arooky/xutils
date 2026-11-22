package core

import (
	"context"
	"os"
	"path/filepath"
	"testing"
	"time"
)

func TestRootLinkWithTrailingSeparator(t *testing.T) {
	root := t.TempDir()
	target := filepath.Join(root, "target")
	writeFile(t, filepath.Join(target, "private.txt"), "合成内容")
	link := filepath.Join(root, "linked")
	if !makeDirLink(t, link, target) {
		t.Fatal("专属链接夹具创建失败")
	}
	for _, suffix := range []string{"", string(os.PathSeparator), string(os.PathSeparator) + string(os.PathSeparator)} {
		out := Scan(context.Background(), ScanRequest{Root: link + suffix})
		if out.ExitCode != 3 || out.Report != nil || out.Err == nil || out.Err.Code != CodeNotADirectory {
			t.Errorf("尾缀=%q 应拒绝顶层链接，实际=%+v", suffix, out)
		}
	}
}

func TestSelectedFieldExactBoundary(t *testing.T) {
	now := time.Date(2026, 11, 22, 0, 0, 0, 0, time.UTC)
	for _, field := range []string{TimeMtime, TimeAtime, TimeCtime} {
		t.Run(field, func(t *testing.T) {
			files := []FileEntry{}
			for _, v := range []struct {
				name  string
				delta time.Duration
			}{{"old", -5*time.Second - time.Nanosecond}, {"z", -5 * time.Second}, {"B", -5 * time.Second}, {"future", time.Second}} {
				f := FileEntry{Path: v.name, Mtime: now.Add(-time.Hour), Atime: now.Add(-time.Hour), Ctime: now.Add(-time.Hour)}
				switch field {
				case TimeMtime:
					f.Mtime = now.Add(v.delta)
				case TimeAtime:
					f.Atime = now.Add(v.delta)
				case TimeCtime:
					f.Ctime = now.Add(v.delta)
				}
				files = append(files, f)
			}
			got := SelectRecent(files, now, 5*time.Second, 2, field)
			if len(got) != 2 || got[0].Path != "future" || got[1].Path != "B" {
				t.Fatalf("精确边界/未来/字节序/全局top错误: %+v", got)
			}
			if files[0].Path != "old" {
				t.Fatal("选择不应修改调用方输入")
			}
		})
	}
}
