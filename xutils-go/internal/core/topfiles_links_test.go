package core

import (
	"path/filepath"
	"testing"
)

func TestTopFiles_DirectoryLinksAndPartialCycle(t *testing.T) {
	base := t.TempDir()
	outside := filepath.Join(base, "outside")
	root := filepath.Join(base, "root")
	writeFile(t, filepath.Join(outside, "big"), 300)
	writeFile(t, filepath.Join(root, "own"), 20)
	link := filepath.Join(root, "linked")
	if !makeDirLink(t, link, outside) {
		t.Fatal("本包目录链接夹具不可用")
	}
	for _, jobs := range []int{1, 4} {
		r := topStat(t, root, WalkOptions{TopFiles: 10, Jobs: jobs})
		if len(r.TopFiles.Entries) != 1 || r.TopFiles.Entries[0].Bytes != 20 {
			t.Fatal("默认不跟随的链接不参加文件榜单")
		}
		symlink := topStat(t, link, WalkOptions{TopFiles: 10, Jobs: jobs})
		if len(symlink.TopFiles.Entries) != 0 {
			t.Fatal("顶层目录链接自身不应入榜")
		}
		followed := topStat(t, root, WalkOptions{TopFiles: 10, Jobs: jobs, Follow: true})
		if len(followed.TopFiles.Entries) != 2 || followed.TopFiles.Entries[0].Path != filepath.Join(link, "big") {
			t.Fatalf("跟随应保留访问路径：%+v", followed.TopFiles)
		}
	}
	loop := filepath.Join(root, "loop")
	if !makeDirLink(t, loop, root) {
		t.Fatal("本包目录环夹具不可用")
	}
	for _, jobs := range []int{1, 4} {
		r := topStat(t, root, WalkOptions{TopFiles: 10, Jobs: jobs, Follow: true})
		if len(r.Errors) != 1 || r.Errors[0].Code != CodeSymlinkLoop || len(r.TopFiles.Entries) != 2 {
			t.Fatalf("部分错误应保留已统计榜单：%+v", r)
		}
	}
}
