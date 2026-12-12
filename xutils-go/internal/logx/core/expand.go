package core

import (
	"fmt"
	"os"
	"path/filepath"
	"sort"
	"strings"
)

// Expand 把用户 argv 展开为普通文件列表。单独 "-" 原样返回。
// 顶层用 Stat（文件符号链接跟随，与 v0.5 兼容）；目录递归子项用 Lstat，不跟随目录链接。
// 每个顶层目录内的文件按路径字面量（分隔符归一 /）排序后再按 argv 拼接。文件系统是 I/O。
func Expand(userPaths []string, exclude []string) (files []string, errObj *Error) {
	if len(userPaths) == 0 {
		return nil, &Error{Code: CodeUsageError, Message: "需要 <file>"}
	}
	if len(userPaths) == 1 && userPaths[0] == "-" {
		return []string{"-"}, nil
	}
	out := make([]string, 0, len(userPaths))
	for _, p := range userPaths {
		if strings.TrimSpace(p) == "" {
			return nil, &Error{Code: CodeInvalidInput, Message: "路径为空"}
		}
		more, err := expandOne(p, exclude)
		if err != nil {
			return nil, err
		}
		out = append(out, more...)
	}
	return out, nil
}

func expandOne(root string, exclude []string) ([]string, *Error) {
	info, err := os.Stat(root)
	if err != nil {
		return nil, classifyStat(root, err)
	}
	if info.Mode().IsRegular() {
		return []string{root}, nil
	}
	if !info.IsDir() {
		return nil, &Error{Code: CodeNotAFile, Message: fmt.Sprintf("不是普通文件：'%s'", root)}
	}
	var files []string
	if errObj := walkDir(root, root, exclude, &files); errObj != nil {
		return nil, errObj
	}
	sort.Slice(files, func(i, j int) bool {
		return slashSep(files[i]) < slashSep(files[j])
	})
	return files, nil
}

func walkDir(root, dir string, exclude []string, files *[]string) *Error {
	entries, err := os.ReadDir(dir)
	if err != nil {
		return classifyStat(dir, err)
	}
	sort.Slice(entries, func(i, j int) bool {
		return entries[i].Name() < entries[j].Name()
	})
	for _, e := range entries {
		child := childPath(dir, e.Name())
		info, err := os.Lstat(child)
		if err != nil {
			return classifyStat(child, err)
		}
		if child != root && len(exclude) > 0 {
			rel, rerr := filepath.Rel(root, child)
			if rerr != nil {
				rel = child
			}
			if MatchExclude(rel, info.Name(), exclude) {
				continue
			}
		}
		if isSkippedLink(info) {
			continue
		}
		if info.IsDir() {
			if errObj := walkDir(root, child, exclude, files); errObj != nil {
				return errObj
			}
			continue
		}
		if info.Mode().IsRegular() {
			// 只有位置参数中的单独 "-" 代表 stdin。
			if child == "-" {
				child = "." + string(filepath.Separator) + "-"
			}
			*files = append(*files, child)
		}
	}
	return nil
}

// Unix 逐段解析链接后的 ..，不能在打开子项前用 Join 折叠。
func childPath(dir, name string) string {
	if filepath.Separator == '/' && (strings.Contains(dir, "/../") || strings.HasSuffix(dir, "/..")) {
		return strings.TrimSuffix(dir, "/") + "/" + name
	}
	return filepath.Join(dir, name)
}
