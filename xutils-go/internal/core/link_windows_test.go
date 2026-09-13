//go:build windows

package core

import (
	"io/fs"
	"os"
	"path/filepath"
	"syscall"
	"testing"
	"time"
)

// fakeReparseFileInfo 注入「Mode 为 regular 但带 FILE_ATTRIBUTE_REPARSE_POINT」的 FileInfo，
// 模拟 DEDUP/WOF(CompactOS)/CLOUD(OneDrive) 等非名字代理重解析点语义：它们其实是普通文件，
// 不应被判为符号链接（固化决策 D9）。真实 DEDUP 需 Windows Server 数据去重环境、WOF 需 CompactOS，
// 本机难以可靠构造，故用假 FileInfo 注入法覆盖分类逻辑。
type fakeReparseFileInfo struct {
	mode  fs.FileMode
	attrs uint32
}

func (f fakeReparseFileInfo) Name() string       { return "fake" }
func (f fakeReparseFileInfo) Size() int64        { return 4096 }
func (f fakeReparseFileInfo) Mode() fs.FileMode  { return f.mode }
func (f fakeReparseFileInfo) ModTime() time.Time { return time.Time{} }
func (f fakeReparseFileInfo) IsDir() bool        { return false }
func (f fakeReparseFileInfo) Sys() any {
	return &syscall.Win32FileAttributeData{FileAttributes: f.attrs}
}

// TestIsNameSurrogateTag 表驱动验证名字代理位（0x20000000）判定（D9）：
// symlink/mount-point(junction) 置位判为链接；DEDUP/WOF/CLOUD/AF_UNIX 未置位判为非链接。
func TestIsNameSurrogateTag(t *testing.T) {
	cases := []struct {
		name string
		tag  uint32
		want bool
	}{
		{"symlink", 0xA000000C, true},              // IO_REPARSE_TAG_SYMLINK
		{"mount_point_junction", 0xA0000003, true}, // IO_REPARSE_TAG_MOUNT_POINT
		{"dedup", 0x80000013, false},               // IO_REPARSE_TAG_DEDUP（Windows Server 去重）
		{"wof_compactos", 0x80000017, false},       // IO_REPARSE_TAG_WOF（CompactOS）
		{"cloud_onedrive", 0x9000001A, false},      // IO_REPARSE_TAG_CLOUD（OneDrive 占位）
		{"af_unix", 0x80000023, false},             // IO_REPARSE_TAG_AF_UNIX（Unix socket）
		{"zero", 0x00000000, false},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			if got := isNameSurrogateTag(c.tag); got != c.want {
				t.Errorf("isNameSurrogateTag(%#08x) = %v, 期望 %v", c.tag, got, c.want)
			}
		})
	}
}

// TestIsLink_ReparseButRegular_NotLink 验证 D9 核心：带 reparse 属性但 Mode 为 regular（DEDUP 语义）
// 的项不被 isLink 判为链接——从而计入 files、顶层 type=="file"，不再少计/误报 symlink。
// 用注入的假 FileInfo（attrs 置 reparse 位、mode 为 regular）+ 指向不存在的 path（FindFirstFile
// 取不到真实 tag → 保守判非链接）。真实 DEDUP 需 Windows Server 环境，此处以注入法覆盖。
func TestIsLink_ReparseButRegular_NotLink(t *testing.T) {
	fake := fakeReparseFileInfo{mode: 0 /*regular*/, attrs: fileAttributeReparsePoint}
	missing := filepath.Join(t.TempDir(), "no-such-reparse-file")
	if isLink(fake, missing) {
		t.Error("reparse 但 regular（DEDUP/WOF/CLOUD 语义）的项不应判为链接")
	}
}

// TestIsLink_JunctionIsNameSurrogate 验证正例：真实 junction（名字代理 reparse point）被 isLink
// 识别为链接。junction 在 Go 1.27 归为 ModeIrregular（非 ModeSymlink），必须靠 reparse-tag 识别，
// 故不能简单删掉 reparse 判断（否则 junction 漏识别）。
func TestIsLink_JunctionIsNameSurrogate(t *testing.T) {
	base := t.TempDir()
	target := filepath.Join(base, "target")
	mustMkdir(t, target)
	link := filepath.Join(base, "link")
	if !makeDirLink(t, link, target) {
		t.Skip("无法创建 junction，跳过")
	}
	info, err := os.Lstat(link)
	if err != nil {
		t.Fatalf("Lstat: %v", err)
	}
	if !isLink(info, link) {
		t.Error("junction 应被 isLink 识别为链接（名字代理 reparse point）")
	}
}
