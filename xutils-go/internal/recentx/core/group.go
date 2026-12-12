package core

import (
	"fmt"
	"path/filepath"
	"strings"
)

const (
	GroupByDirectory = "directory"
	GroupByExtension = "extension"
)

// ParseGroupBy 只接受 directory 与 extension。空值与未知值都是 invalid_group_by。
// 先 TrimSpace；不折叠大小写。纯函数，零 I/O。
func ParseGroupBy(s string) (string, *Error) {
	raw := strings.TrimSpace(s)
	switch raw {
	case GroupByDirectory, GroupByExtension:
		return raw, nil
	default:
		return "", &Error{
			Code:    CodeInvalidGroupBy,
			Message: fmt.Sprintf("%q: --group-by 须为 directory 或 extension", s),
		}
	}
}

// ExtensionKey 取 basename 里最后一个非首位、非末位 '.' 之后的后缀。
// 结果是小写且含点。没有合格的点时返回空字符串（无扩展名）。纯函数，零 I/O。
func ExtensionKey(path string) string {
	base := filepath.Base(path)
	last := -1
	for i := 1; i < len(base)-1; i++ {
		if base[i] == '.' {
			last = i
		}
	}
	if last < 0 {
		return ""
	}
	return "." + strings.ToLower(base[last+1:])
}

// GroupFiles 按立即父目录聚合已选出的文件。纯函数，零 I/O。
//
// 组顺序为 files 中父目录首次出现的顺序（调用方须已按全局选用时间戳降序排好）。
// 组内保持输入顺序。0 条时返回空切片（JSON []），不是 nil。
func GroupFiles(files []FileEntry) []FileGroup {
	return GroupFilesBy(files, GroupByDirectory)
}

// GroupFilesBy 按 directory 或 extension 聚合已选出的文件。纯函数，零 I/O。
//
// 组顺序为 files 中分组键首次出现的顺序。组内保持输入顺序。
// 0 条时返回空切片（JSON []），不是 nil。未知 by 按目录处理，调用方应先 ParseGroupBy。
func GroupFilesBy(files []FileEntry, by string) []FileGroup {
	if by == "" {
		by = GroupByDirectory
	}
	groups := make([]FileGroup, 0)
	index := make(map[string]int, len(files))
	for _, f := range files {
		key, seeded := seedGroup(f.Path, by)
		i, ok := index[key]
		if !ok {
			i = len(groups)
			index[key] = i
			seeded.Files = []FileEntry{}
			groups = append(groups, seeded)
		}
		groups[i].Files = append(groups[i].Files, f)
		groups[i].Count = len(groups[i].Files)
	}
	return groups
}

func seedGroup(path, by string) (string, FileGroup) {
	if by == GroupByExtension {
		ext := ExtensionKey(path)
		return "ext\x00" + ext, FileGroup{Extension: &ext}
	}
	dir := filepath.Dir(path)
	if hasParent(path) {
		dir, _ = filepath.Split(path)
		dir = strings.TrimSuffix(dir, "/")
	}
	return "dir\x00" + dir, FileGroup{Dir: dir}
}
