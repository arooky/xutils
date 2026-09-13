//go:build !windows

package core

import (
	"errors"
	"fmt"
	"io/fs"
	"syscall"
)

// isNameSurrogateLink 在非 Windows 平台恒为 false：Unix 无 reparse point 概念，
// 符号链接一律由 info.Mode()&fs.ModeSymlink 判定（见 walk.go 的 isLink），
// junction / mount point 等 Windows 名字代理在此无对应物（固化决策 D9）。
//
// Go 与 C# 做法不同处（文档 §7.2 素材）：平台差异用构建标签 _windows.go / !windows
// 在编译期分派，而非 C# 的 RuntimeInformation.IsOSPlatform 运行时分支。
func isNameSurrogateLink(info fs.FileInfo, path string) bool { return false }

// isSymlinkLoopErr 判定 err 是否为符号链接环错误：Unix 下即 syscall.ELOOP（固化决策 D1）。
// 统一分类器 classifyErr 据此把「跟随符号链接遇到环」归为 symlink_loop（顶层退出码 1）。
func isSymlinkLoopErr(err error) bool { return errors.Is(err, syscall.ELOOP) }

// dirID 返回目录的唯一标识（dev + inode），用于 --follow 环检测（文档 §5.3）。
// Unix 有 inode 概念，同一 inode 的多个硬链接/链接目标可据此识别环。
func dirID(path string) (dirKey, bool) {
	var st syscall.Stat_t
	if err := syscall.Stat(path, &st); err != nil {
		return "", false
	}
	return dirKey(fmt.Sprintf("%d:%d", st.Dev, st.Ino)), true
}
