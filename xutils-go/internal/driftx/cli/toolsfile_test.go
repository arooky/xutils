package cli

import (
	"path/filepath"
	"testing"

	"github.com/xutils/xutils-go/internal/driftx/core"
)

func TestToolsFileExplicitEmptyStopsBeforeCapture(t *testing.T) {
	for _, cmd := range []string{"snapshot", "check"} {
		t.Run(cmd, func(t *testing.T) {
			for _, tc := range []struct {
				name  string
				flags []string
			}{
				{"空值", []string{"--tools-file="}},
				{"空参数且未选工具", []string{"--scope=path", "--tools-file", ""}},
				{"末次为空", []string{"--tools-file=missing", "--tools-file=", "--dry-run"}},
				{"优先于变量清单", []string{"--tools-file=", "--vars-file=missing"}},
			} {
				t.Run(tc.name, func(t *testing.T) {
					dir := t.TempDir()
					base := filepath.Join(dir, "已有基线.json")
					writeSnap(t, base, core.CaptureWithScope(syntheticProbe(), core.Scope{Path: true}))
					before, names := mustRead(t, base), varsDirectoryNames(t, dir)
					probe, calls := varsTrackedProbe()
					args := append([]string{"--json", cmd, "--probe-version"}, tc.flags...)
					out, _, exit := runCLIWith(probe, append(args, base)...)
					env := decodeEnvelope(t, out)
					if exit != 3 || env.Command != cmd || env.OK || env.Result != nil || env.Error == nil || env.Error.Code != core.CodeInvalidPath {
						t.Fatalf("exit=%d envelope=%+v", exit, env)
					}
					assertVarsNoCapture(t, calls)
					varsAssertUnchanged(t, dir, base, before, names)
				})
			}
		})
	}
}

func TestToolsFileExplicitEmptyPrecedence(t *testing.T) {
	dir := t.TempDir()
	empty, base := filepath.Join(dir, "空 表.txt"), filepath.Join(dir, "基线.json")
	varsWriteFixture(t, empty, nil)
	for _, tc := range []struct {
		args []string
		code string
		exit int
	}{
		{[]string{"--tools-file=", "check", base}, core.CodeNotFound, 4},
		{[]string{"check", "--use-snapshot-scope", "--tools-file=", base}, core.CodeUsageError, 2},
		{[]string{"snapshot", base, "--tools-file"}, core.CodeUsageError, 2},
	} {
		out, _, exit := runCLIWith(bombProbe(t), append([]string{"--json"}, tc.args...)...)
		env := decodeEnvelope(t, out)
		if exit != tc.exit || env.Error == nil || env.Error.Code != tc.code {
			t.Fatalf("args=%q exit=%d out=%s", tc.args, exit, out)
		}
	}
	// 空清单只是不追加工具名；省略参数时仍能与相同的默认名单匹配。
	for _, args := range [][]string{
		{"snapshot", "--scope=tools", "--tools-file=", "--tools-file", empty, base},
		{"check", "--scope=tools", base},
		{"check", "--scope=tools", "--tools-file", empty, base},
		{"diff", "--tools-file=", base, base},
	} {
		out, errb, exit := runCLIWith(syntheticProbe(), args...)
		if exit != 0 {
			t.Fatalf("args=%q exit=%d out=%s err=%s", args, exit, out, errb)
		}
	}
}
