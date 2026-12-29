package cli

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"math"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"testing"
	"time"
)

// 本文件是命令级（os/exec）门禁测试（conventions §6 / go-stack 硬要求）：go build 出真实二进制后运行，
// 使 cmd/sizex/main.go 的入口契约（--version、人类轨 TAB、--json 可解析、退出码 0/2/4）进入测试门禁。

// buildBinary 用 go build 把 cmd/sizex 编译到临时目录，返回可执行文件路径。
func buildBinary(t *testing.T) string {
	t.Helper()
	goBin, err := exec.LookPath("go")
	if err != nil {
		t.Skipf("PATH 中无 go，无法编译真实二进制，跳过：%v", err)
	}
	cwd, err := os.Getwd()
	if err != nil {
		t.Fatalf("Getwd: %v", err)
	}
	// internal/cli → module 根（xutils-go）。
	modRoot := filepath.Join(cwd, "..", "..")
	name := "sizex"
	if runtime.GOOS == "windows" {
		name = "sizex.exe"
	}
	binPath := filepath.Join(t.TempDir(), name)
	cmd := exec.Command(goBin, "build", "-o", binPath, "./cmd/sizex")
	cmd.Dir = modRoot
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("go build 失败：%v\n%s", err, out)
	}
	return binPath
}

// TestExec_Version 验证真实二进制 --version 输出 "sizex 0.9.6" 且退出码 0（无 ExitError）。
func TestExec_Version(t *testing.T) {
	bin := buildBinary(t)
	cmd := exec.Command(bin, "--version")
	var out bytes.Buffer
	cmd.Stdout = &out
	if err := cmd.Run(); err != nil {
		t.Fatalf("--version 应以退出码 0 结束（无 ExitError），实际 err=%v", err)
	}
	if got := strings.TrimSpace(out.String()); got != "sizex 0.9.6" {
		t.Errorf("--version 输出 = %q, 期望 'sizex 0.9.6'", got)
	}
}

// 启动成本不能随并行度的字面值增长。用独立进程限制旧实现预填巨量令牌时的等待。
func TestExec_JobsLargestInt(t *testing.T) {
	bin := buildBinary(t)
	root := t.TempDir()
	for _, dir := range []string{"甲", "乙", "c/d"} {
		path := filepath.Join(root, dir)
		if err := os.MkdirAll(path, 0o755); err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(filepath.Join(path, "示例.txt"), []byte(dir), 0o600); err != nil {
			t.Fatal(err)
		}
	}
	var serial []byte
	for _, jobs := range []string{"1", "4", strconv.Itoa(math.MaxInt)} {
		ctx, cancel := context.WithTimeout(t.Context(), 5*time.Second)
		cmd := exec.CommandContext(ctx, bin, "--jobs", jobs, "--max-depth", "2", "--top-files", "3", "--json", root)
		got, err := cmd.Output()
		timedOut := ctx.Err() == context.DeadlineExceeded
		cancel()
		if timedOut {
			t.Fatalf("--jobs %s 未在时限内完成小目录统计", jobs)
		}
		if err != nil {
			t.Fatalf("--jobs %s 运行失败：%v", jobs, err)
		}
		if jobs == "1" {
			serial = got
		} else if !bytes.Equal(serial, got) {
			t.Fatalf("--jobs %s 改变了目录顺序或统计结果：\n%s\n%s", jobs, serial, got)
		}
	}
}

// TestExec_HumanAndJSON 验证真实二进制的人类轨（TAB 分隔）与 JSON 轨（可解析、字段齐备）均退出码 0。
func TestExec_HumanAndJSON(t *testing.T) {
	bin := buildBinary(t)
	tree := buildTreeFixture(t)

	// 人类轨：TAB 分隔，退出码 0。
	var hout bytes.Buffer
	human := exec.Command(bin, tree)
	human.Stdout = &hout
	if err := human.Run(); err != nil {
		t.Fatalf("人类轨应退出码 0：%v", err)
	}
	if !strings.Contains(hout.String(), "\t") {
		t.Errorf("人类轨应以 TAB 分隔：%q", hout.String())
	}

	// JSON 轨：可解析，tool=sizex、result.paths[0].bytes=4600，退出码 0。
	var jout bytes.Buffer
	js := exec.Command(bin, "--json", tree)
	js.Stdout = &jout
	if err := js.Run(); err != nil {
		t.Fatalf("JSON 轨应退出码 0：%v", err)
	}
	var env struct {
		Tool    string `json:"tool"`
		Command string `json:"command"`
		Result  struct {
			Paths []struct {
				Bytes int64 `json:"bytes"`
			} `json:"paths"`
		} `json:"result"`
	}
	if err := json.Unmarshal(jout.Bytes(), &env); err != nil {
		t.Fatalf("JSON 解析失败：%v\n%s", err, jout.String())
	}
	if env.Tool != "sizex" || env.Command != "sizex" {
		t.Errorf("envelope 头部异常：tool=%q command=%q", env.Tool, env.Command)
	}
	if len(env.Result.Paths) != 1 || env.Result.Paths[0].Bytes != 4600 {
		t.Errorf("JSON 内容异常：paths=%+v", env.Result.Paths)
	}
}

// TestExec_ExitCodes 验证真实二进制的 cmd.ExitError.ExitCode() 覆盖退出码 2（用法错误）与 4（不存在）。
// 退出码 0 已在 TestExec_Version/HumanAndJSON 覆盖（无 ExitError）。
func TestExec_ExitCodes(t *testing.T) {
	bin := buildBinary(t)
	tree := buildTreeFixture(t)

	t.Run("usage_error_2", func(t *testing.T) {
		err := exec.Command(bin, "--bogus-flag", tree).Run()
		var ee *exec.ExitError
		if !errors.As(err, &ee) {
			t.Fatalf("未知 flag 应返回 *exec.ExitError，实际 err=%v", err)
		}
		if ee.ExitCode() != 2 {
			t.Errorf("未知 flag 退出码 = %d, 期望 2", ee.ExitCode())
		}
	})

	t.Run("not_found_4", func(t *testing.T) {
		err := exec.Command(bin, filepath.Join(tree, "does-not-exist")).Run()
		var ee *exec.ExitError
		if !errors.As(err, &ee) {
			t.Fatalf("不存在路径应返回 *exec.ExitError，实际 err=%v", err)
		}
		if ee.ExitCode() != 4 {
			t.Errorf("不存在路径退出码 = %d, 期望 4", ee.ExitCode())
		}
	})

	t.Run("invalid_jobs_3", func(t *testing.T) {
		err := exec.Command(bin, "--jobs", "0", tree).Run()
		var ee *exec.ExitError
		if !errors.As(err, &ee) {
			t.Fatalf("--jobs 0 应返回 *exec.ExitError，实际 err=%v", err)
		}
		if ee.ExitCode() != 3 {
			t.Errorf("--jobs 0 退出码 = %d, 期望 3", ee.ExitCode())
		}
	})
}

// TestExec_StdinDash 验证真实二进制单独 - 从 stdin 读路径（文档 §2.3）。
func TestExec_StdinDash(t *testing.T) {
	bin := buildBinary(t)
	tree := buildTreeFixture(t)

	cmd := exec.Command(bin, "--bytes", "-")
	cmd.Stdin = strings.NewReader(tree + "\n")
	var out bytes.Buffer
	cmd.Stdout = &out
	if err := cmd.Run(); err != nil {
		t.Fatalf("stdin - 应退出码 0：%v", err)
	}
	line := strings.TrimRight(out.String(), "\n")
	if !strings.Contains(line, "\t") || !strings.HasSuffix(line, tree) {
		t.Errorf("人类轨应为 size\\tpath，实际 %q", out.String())
	}
	if !strings.HasPrefix(line, "4600\t") {
		t.Errorf("夹具 bytes=4600，实际 %q", out.String())
	}

	mix := exec.Command(bin, "-", tree)
	if err := mix.Run(); err == nil {
		t.Fatal("混用应非零退出")
	} else {
		var ee *exec.ExitError
		if !errors.As(err, &ee) || ee.ExitCode() != 2 {
			t.Errorf("混用退出码期望 2，实际 err=%v", err)
		}
	}
}

func TestExec_Jobs1EqualsJobs4(t *testing.T) {
	bin := buildBinary(t)
	tree := buildTreeFixture(t)

	run := func(jobs string) string {
		t.Helper()
		var out bytes.Buffer
		cmd := exec.Command(bin, "--json", "--jobs", jobs, tree)
		cmd.Stdout = &out
		if err := cmd.Run(); err != nil {
			t.Fatalf("--jobs %s 应退出码 0：%v", jobs, err)
		}
		return out.String()
	}
	if run("1") != run("4") {
		t.Error("真实二进制同一夹具 --jobs 1 与 --jobs 4 的 JSON 应相等")
	}
}
