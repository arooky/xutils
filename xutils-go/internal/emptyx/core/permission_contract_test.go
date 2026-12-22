package core_test

import (
	"bytes"
	"context"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/emptyx/cli"
	"github.com/xutils/xutils-go/internal/emptyx/core"
	"github.com/xutils/xutils-go/internal/emptyx/output"
)

// TestDirectoryListPermissionContract 使用真实权限，防止 Lstat 成功掩盖 ReadDir 失败。
// 外部测试包同时检查核心结果与 CLI 双轨，不让 core 生产代码反向依赖 cli。
func TestDirectoryListPermissionContract(t *testing.T) {
	for _, name := range []string{"root", "multiple_denied_last", "multiple_denied_first", "follow_root", "deep", "deep_boundary", "unfollowed_root", "follow_trailing", "unfollowed_trailing"} {
		t.Run(name, func(t *testing.T) {
			base := t.TempDir()
			root := filepath.Join(base, "root")
			denied := filepath.Join(root, "denied")
			if err := os.MkdirAll(denied, 0o755); err != nil {
				t.Fatal(err)
			}
			good := filepath.Join(root, "good.txt")
			if err := os.WriteFile(good, nil, 0o644); err != nil {
				t.Fatal(err)
			}
			roots := []string{denied}
			errorRoot := denied
			follow := false
			var maxDepth *int
			wantExit, wantCode := core.ExitPermission, core.CodePermissionDenied
			switch name {
			case "multiple_denied_last":
				roots = []string{good, denied}
			case "multiple_denied_first":
				roots = []string{denied, good}
			case "follow_root", "unfollowed_root", "follow_trailing", "unfollowed_trailing":
				link := filepath.Join(base, "via-link")
				makePermissionDirLink(t, link, denied)
				if strings.HasSuffix(name, "_trailing") {
					link += string(filepath.Separator)
				}
				roots = []string{link}
				errorRoot = link
				follow = name == "follow_root" || name == "follow_trailing"
				if !follow {
					wantExit, wantCode = core.ExitOK, ""
				}
			case "deep", "deep_boundary":
				roots = []string{root}
				if name == "deep_boundary" {
					maxDepth = new(int)
				}
				wantExit, wantCode = core.ExitPartial, core.CodePartialFailure
			}
			denyDirectoryList(t, denied)
			// 必须证明这是枚举错误，而不是已有的顶层 Lstat 预检路径。
			if _, err := os.Lstat(denied); err != nil {
				t.Fatalf("夹具应允许 Lstat：%v", err)
			}
			if _, err := os.ReadDir(denied); !os.IsPermission(err) {
				t.Fatalf("夹具应拒绝 ReadDir：%v", err)
			}
			if follow {
				if _, err := os.Stat(roots[0]); err != nil {
					t.Fatalf("跟随根链接的 Stat 应成功：%v", err)
				}
			}

			outcome := core.Scan(context.Background(), core.ScanRequest{Roots: roots, Kinds: core.AllKinds(), Follow: follow, MaxDepth: maxDepth})
			if outcome.ExitCode != wantExit {
				t.Fatalf("核心退出码=%d，期望=%d；结果=%+v", outcome.ExitCode, wantExit, outcome)
			}
			checkPermissionReport(t, name, outcome.Report, good, denied)
			if wantCode != "" && (outcome.Err == nil || outcome.Err.Code != wantCode) {
				t.Fatalf("核心错误=%+v，期望=%s", outcome.Err, wantCode)
			}
			if wantExit == core.ExitPermission && outcome.Err.Message != core.FormatPermission(errorRoot) {
				t.Fatalf("错误未保留输入根路径：%s", outcome.Err.Message)
			}

			args := append([]string{}, roots...)
			if maxDepth != nil {
				args = append([]string{"--max-depth", "0"}, args...)
			}
			if follow {
				args = append([]string{"-L"}, args...)
			}
			var stdout, stderr bytes.Buffer
			if code := cli.Run(args, &stdout, &stderr, false); code != wantExit {
				t.Fatalf("人类轨退出码=%d，期望=%d", code, wantExit)
			}
			if wantExit == core.ExitPermission && (stdout.Len() != 0 || !strings.Contains(stderr.String(), outcome.Err.Message)) {
				t.Fatalf("顶层失败只能在 stderr 报错：stdout=%q stderr=%q", stdout.String(), stderr.String())
			}
			if (name == "deep" || name == "deep_boundary") && !strings.Contains(stdout.String(), "file\t"+good) {
				t.Fatalf("深层失败应保留成功路径：%q", stdout.String())
			}
			stdout.Reset()
			stderr.Reset()
			if code := cli.Run(append([]string{"--json"}, args...), &stdout, &stderr, false); code != wantExit {
				t.Fatalf("JSON 轨退出码=%d，期望=%d", code, wantExit)
			}
			var envelope output.Envelope
			if err := json.Unmarshal(stdout.Bytes(), &envelope); err != nil {
				t.Fatalf("JSON 无效：%v，输出=%q", err, stdout.String())
			}
			if envelope.Tool != core.ToolName || envelope.Version != core.Version || envelope.OK != (wantExit == core.ExitOK) || stderr.Len() != 0 {
				t.Fatalf("JSON envelope 或流分离错误：%+v stderr=%q", envelope, stderr.String())
			}
			if wantCode != "" && (envelope.Error == nil || envelope.Error.Code != wantCode) {
				t.Fatalf("JSON error=%+v，期望=%s", envelope.Error, wantCode)
			}
			checkPermissionReport(t, name, envelope.Result, good, denied)
		})
	}
}

func checkPermissionReport(t *testing.T, name string, report *core.EmptyReport, good, denied string) {
	t.Helper()
	switch name {
	case "deep", "deep_boundary":
		if report == nil || len(report.Items) != 1 || report.Items[0].Path != good || report.EmptyFiles != 1 || len(report.Errors) != 1 || report.Errors[0].Path != denied || report.Errors[0].Code != core.CodePermissionDenied {
			t.Fatalf("深层失败必须保留成功项与权限错误：%+v", report)
		}
	case "unfollowed_root", "unfollowed_trailing":
		if report == nil || report.Follow || len(report.Items) != 0 || len(report.Errors) != 0 {
			t.Fatalf("缺省应跳过根链接：%+v", report)
		}
	default:
		if report != nil {
			t.Fatalf("根目录访问失败不应返回部分报告：%+v", report)
		}
	}
}
