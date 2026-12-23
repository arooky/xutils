//go:build unix

package core

import (
	"errors"
	"os"
	"path/filepath"
	"testing"
)

// 不用 filepath.Join 构造被测参数，它会在系统看到路径之前消掉 jump/..。
func TestSnapshotOperandThroughLink(t *testing.T) {
	for _, tc := range []struct{ name, operand, target string }{
		{"relative", "jump/../snap", "data.json"},
		{"absolute", "jump/../snap", "data.json"},
		{"same-name-chain", "jump/../next", "data.json"},
		{"existing", "jump/../plain", "plain"},
		{"create", "jump/../plain", "plain"},
		{"backslash", "jump/../snap", "file\\name"},
		{"replace-error", "jump/../plain", "plain"},
	} {
		t.Run(tc.name, func(t *testing.T) {
			root := t.TempDir()
			t.Chdir(root)
			if err := os.MkdirAll("实际/sub", 0o755); err != nil {
				t.Fatal(err)
			}
			symlinkOrSkip(t, "实际/sub", "jump")
			symlinkOrSkip(t, tc.target, "实际/snap")
			// 两个不同目录的同名链接，按字面去掉 jump/.. 会被误判成环。
			symlinkOrSkip(t, "../next", "实际/next")
			symlinkOrSkip(t, "实际/data.json", "next")
			dest := "实际/" + tc.target
			if err := os.WriteFile(tc.target, []byte("other"), 0o600); err != nil {
				t.Fatal(err)
			}
			if tc.name != "create" {
				if err := os.WriteFile(dest, []byte("old"), 0o600); err != nil {
					t.Fatal(err)
				}
			}
			operand := tc.operand
			if tc.name == "absolute" {
				operand = root + "/" + operand
			}
			real, err := os.Stat("实际")
			if err != nil {
				t.Fatal(err)
			}
			orig := replaceSnapshot
			t.Cleanup(func() { replaceSnapshot = orig })
			injected := errors.New("模拟替换失败")
			replaceSnapshot = func(tmp, path string) error {
				parent, _ := filepath.Split(tmp)
				if parent == "" {
					parent = "."
				}
				info, err := os.Stat(parent)
				if err != nil || !os.SameFile(real, info) {
					t.Errorf("临时文件 %q 未放在实际父目录：%v", tmp, err)
				}
				if tc.name == "replace-error" {
					return injected
				}
				return orig(tmp, path)
			}
			want := "new"
			err = writeSnapshotBytes(operand, []byte(want))
			if tc.name == "replace-error" {
				if !errors.Is(err, injected) {
					t.Fatalf("期望替换失败，得到 %v", err)
				}
				want = "old"
			} else if err != nil {
				t.Fatal(err)
			}
			for name, expected := range map[string]string{dest: want, operand: want, tc.target: "other"} {
				if got, err := os.ReadFile(name); err != nil || string(got) != expected {
					t.Errorf("读取 %q = %q，期望 %q，错误 %v", name, got, expected, err)
				}
			}
			assertSymlink(t, "jump", "实际/sub")
			assertSymlink(t, "实际/snap", tc.target)
			assertSymlink(t, "实际/next", "../next")
			assertSymlink(t, "next", "实际/data.json")
			assertNoDriftxTemp(t, ".")
			assertNoDriftxTemp(t, "实际")
		})
	}
}

func TestSnapshotOperandInvalidParent(t *testing.T) {
	t.Chdir(t.TempDir())
	if err := os.MkdirAll("real/sub", 0o755); err != nil {
		t.Fatal(err)
	}
	symlinkOrSkip(t, "real/sub", "jump")
	symlinkOrSkip(t, "data", "real/broken")
	symlinkOrSkip(t, "cycle", "real/cycle")
	if err := os.WriteFile("data", []byte("old"), 0o600); err != nil {
		t.Fatal(err)
	}
	for _, tc := range []struct{ name, code string }{
		{"jump/../broken", CodeNotFound},
		{"jump/../cycle", CodeInvalidPath},
		{"data/../data", CodeInvalidPath},
		{"absent/../data", CodeNotFound},
	} {
		if err := WriteDocument(tc.name, Capture(testProbe())); err == nil || err.Code != tc.code {
			t.Errorf("%s 期望 %s，得到 %v", tc.name, tc.code, err)
		}
	}
	if got, err := os.ReadFile("data"); err != nil || string(got) != "old" {
		t.Errorf("同名哨兵被修改：%q %v", got, err)
	}
	assertSymlink(t, "real/broken", "data")
	assertSymlink(t, "real/cycle", "cycle")
	if _, err := os.Lstat("real/data"); !errors.Is(err, os.ErrNotExist) {
		t.Fatalf("悬空链接目标被创建：%v", err)
	}
	assertNoDriftxTemp(t, ".")
	assertNoDriftxTemp(t, "real")
}
