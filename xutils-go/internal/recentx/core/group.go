package core

import "path/filepath"

// GroupFiles 按立即父目录聚合已选出的文件。纯函数，零 I/O。
//
// 组顺序为 files 中父目录首次出现的顺序（调用方须已按全局 mtime 降序排好）。
// 组内保持输入顺序。0 条时返回空切片（JSON []），不是 nil。
func GroupFiles(files []FileEntry) []FileGroup {
	groups := make([]FileGroup, 0)
	index := make(map[string]int, len(files))
	for _, f := range files {
		dir := filepath.Dir(f.Path)
		i, ok := index[dir]
		if !ok {
			i = len(groups)
			index[dir] = i
			groups = append(groups, FileGroup{
				Dir:   dir,
				Files: []FileEntry{},
			})
		}
		groups[i].Files = append(groups[i].Files, f)
		groups[i].Count = len(groups[i].Files)
	}
	return groups
}
