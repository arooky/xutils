//go:build windows

package core

import (
	"fmt"
	"io/fs"
	"os"
	"syscall"
)

// fileAttributeReparsePoint 是 Win32 的 FILE_ATTRIBUTE_REPARSE_POINT（0x400）。
// junction / 符号链接 / DEDUP / WOF(CompactOS) / CLOUD(OneDrive) / AF_UNIX 等都是 reparse point，
// 因此仅凭该属性位不足以判定「符号链接语义」——见 isNameSurrogateLink（固化决策 D9）。
const fileAttributeReparsePoint = 0x400

// reparseTagNameSurrogateBit 是 reparse tag 的「名字代理（name surrogate）」标志位（0x20000000）。
// 只有置了该位的 tag 才代表「通过名字重定向到别处」的链接语义：
//   - IO_REPARSE_TAG_SYMLINK       = 0xA000000C（置位）
//   - IO_REPARSE_TAG_MOUNT_POINT   = 0xA0000003（junction / 卷挂载点，置位）
//
// 未置位的是「非名字代理」reparse point，它们本质是普通/特殊文件而非链接：
//   - IO_REPARSE_TAG_DEDUP         = 0x80000013（Windows Server 数据去重）
//   - IO_REPARSE_TAG_WOF           = 0x80000017（CompactOS 压缩）
//   - IO_REPARSE_TAG_CLOUD         = 0x9000001A（OneDrive 占位）
//   - IO_REPARSE_TAG_AF_UNIX       = 0x80000023（Unix socket）
//
// 与 Go 内部 os.isReparseTagNameSurrogate 同语义，避免把上述非代理项误判为符号链接（D9）。
const reparseTagNameSurrogateBit = 0x20000000

// isNameSurrogateLink 判定 info/path 是否为「名字代理 reparse point」（符号链接 / junction）。
// 只有这类才在语义上等价于 Unix 符号链接，应被 isLink 识别为链接（固化决策 D9）。
//
// 采用「方案 b（彻底修法）」：先用廉价的属性位门控排除绝大多数普通文件，再对确带
// reparse 属性的项读取真实 ReparseTag（存于 WIN32_FIND_DATA.Reserved0），只在名字代理位
// 置位时判为链接。相比只查属性位的旧实现，可正确排除 DEDUP/WOF/CLOUD/AF_UNIX 等非代理项，
// 避免普通文件被误判为 symlink 导致 files 少计、顶层 type 误报。
//
// 注意 junction 在 Go 1.27 归为 ModeIrregular（非 ModeSymlink），故不能简单删掉 reparse 判断，
// 否则 junction 会漏识别；本函数正是为此保留并精确化 reparse 判定。
func isNameSurrogateLink(info fs.FileInfo, path string) bool {
	// 廉价门控：非 reparse point 直接排除，避免为每个普通文件付出一次 FindFirstFile 系统调用。
	if !hasReparseAttr(info) {
		return false
	}
	// 取真实 ReparseTag 判定名字代理位。取不到（长路径/权限/竞态）时保守返回 false：
	// 宁可把不确定的项当作普通文件计入 files，也不误判为链接而少计（D9 的核心目标）。
	tag, ok := reparseTagOf(path)
	if !ok {
		return false
	}
	return isNameSurrogateTag(tag)
}

// hasReparseAttr 从 FileInfo.Sys() 的 *syscall.Win32FileAttributeData 读 FILE_ATTRIBUTE_REPARSE_POINT 位。
// ReadDir 返回的 DirEntry.Info() 已在 Windows 上填充该结构，无需额外系统调用（廉价门控）。
func hasReparseAttr(info fs.FileInfo) bool {
	if d, ok := info.Sys().(*syscall.Win32FileAttributeData); ok {
		return d.FileAttributes&fileAttributeReparsePoint != 0
	}
	return false
}

// isNameSurrogateTag 是纯函数：名字代理位（0x20000000）置位即为链接语义。
// 抽出纯函数便于表驱动单测——无需真实构造 DEDUP/WOF/CLOUD 等罕见 reparse point 即可验证分类逻辑。
func isNameSurrogateTag(tag uint32) bool {
	return tag&reparseTagNameSurrogateBit != 0
}

// reparseTagOf 通过 syscall.FindFirstFile 读取 path 的 ReparseTag（WIN32_FIND_DATA.Reserved0）。
// FindFirstFile 不跟随 reparse point（等价 lstat 语义），返回项自身的 tag。
// 第二个返回值 ok=false 表示未能取到 tag（路径过长/含非法字符/权限/竞态删除等）。
func reparseTagOf(path string) (tag uint32, ok bool) {
	p, err := syscall.UTF16PtrFromString(path)
	if err != nil {
		return 0, false
	}
	var fd syscall.Win32finddata
	h, err := syscall.FindFirstFile(p, &fd)
	if err != nil {
		return 0, false
	}
	_ = syscall.FindClose(h)
	// WIN32_FIND_DATAW.Reserved0 在 reparse point 上即为 ReparseTag（Win32 文档约定）。
	return fd.Reserved0, true
}

// isSymlinkLoopErr 在 Windows 上恒为 false：Windows 无 Unix 的 ELOOP errno，
// 顶层符号链接环由 walk.go 的 isTopSymlinkLoop 用「stat 失败但 lstat 成功且为名字代理」启发式识别。
func isSymlinkLoopErr(err error) bool { return false }

// dirID 返回目录的唯一标识（卷序列号 + 文件索引），用于 --follow 环检测（文档 §5.3）。
// Windows 无 Unix 的 dev+inode 概念，改用 GetFileInformationByHandle 的文件索引。
func dirID(path string) (dirKey, bool) {
	by, ok := byHandleInfo(path)
	if !ok {
		return "", false
	}
	return fileIndexKey(by), true
}

// byHandleInfo 打开 path 并取 ByHandleFileInformation（卷序列号 + FileIndex + 硬链接数）。
func byHandleInfo(path string) (syscall.ByHandleFileInformation, bool) {
	f, err := os.Open(path)
	if err != nil {
		return syscall.ByHandleFileInformation{}, false
	}
	defer func() { _ = f.Close() }()

	var by syscall.ByHandleFileInformation
	if err := syscall.GetFileInformationByHandle(syscall.Handle(f.Fd()), &by); err != nil {
		return syscall.ByHandleFileInformation{}, false
	}
	return by, true
}

func fileIndexKey(by syscall.ByHandleFileInformation) dirKey {
	return dirKey(fmt.Sprintf("%d:%d:%d", by.VolumeSerialNumber, by.FileIndexHigh, by.FileIndexLow))
}

// fileID 返回普通文件的 (卷序列号, FileIndex) 与硬链接数，供 --dedupe-hardlinks 使用（文档 §5.4）。
// Windows 的 DirEntry.Info() 不含 FileIndex，必须 GetFileInformationByHandle。
func fileID(path string, info fs.FileInfo) (dirKey, uint64, bool) {
	_ = info
	by, ok := byHandleInfo(path)
	if !ok {
		return "", 0, false
	}
	return fileIndexKey(by), uint64(by.NumberOfLinks), true
}
