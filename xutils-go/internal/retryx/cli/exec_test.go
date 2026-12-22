package cli

import (
	"bytes"
	"encoding/json"
	"errors"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"testing"

	"github.com/xutils/xutils-go/internal/retryx/output"
)

func buildRetryx(t *testing.T) string {
	t.Helper()
	if bin := os.Getenv("RETRYX_TEST_BINARY"); bin != "" {
		if !filepath.IsAbs(bin) {
			t.Fatal("RETRYX_TEST_BINARY 必须是优化产物绝对路径")
		}
		if info, err := os.Stat(bin); err != nil || info.IsDir() {
			t.Fatalf("指定产物无效：%s (%v)", bin, err)
		}
		t.Logf("实跑指定产物：%s", bin)
		return bin
	}
	goBin, err := exec.LookPath("go")
	if err != nil {
		t.Skipf("PATH 中无 go：%v", err)
	}
	cwd, err := os.Getwd()
	if err != nil {
		t.Fatalf("Getwd: %v", err)
	}
	modRoot := filepath.Join(cwd, "..", "..", "..")
	name := "retryx"
	if runtime.GOOS == "windows" {
		name += ".exe"
	}
	bin := filepath.Join(t.TempDir(), name)
	cmd := exec.Command(goBin, "build", "-o", bin, "./cmd/retryx")
	cmd.Dir = modRoot
	if out, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("go build retryx 失败：%v\n%s", err, out)
	}
	return bin
}

func TestExec_VersionAndHelp(t *testing.T) {
	bin := buildRetryx(t)
	cmd := exec.Command(bin, "--version")
	var out bytes.Buffer
	cmd.Stdout = &out
	if err := cmd.Run(); err != nil {
		t.Fatalf("--version：%v", err)
	}
	if strings.TrimSpace(out.String()) != "retryx 0.4.3" {
		t.Errorf("version=%q", out.String())
	}

	help := exec.Command(bin, "--help")
	var hout bytes.Buffer
	help.Stdout = &hout
	if err := help.Run(); err != nil {
		t.Fatalf("--help：%v", err)
	}
	if !strings.Contains(hout.String(), "示例：") {
		t.Errorf("help 无示例")
	}
}

func TestExec_JSONAndUsage(t *testing.T) {
	bin := buildRetryx(t)
	h := buildHelper(t)

	cmd := exec.Command(bin, "--json", "--max-attempts", "1", "--", h, "-exit", "0")
	var out bytes.Buffer
	cmd.Stdout = &out
	if err := cmd.Run(); err != nil {
		t.Fatalf("json 成功路径：%v", err)
	}
	var env output.Envelope
	if err := json.Unmarshal(out.Bytes(), &env); err != nil {
		t.Fatal(err)
	}
	if !env.OK || env.Tool != "retryx" {
		t.Errorf("envelope=%+v", env)
	}

	bad := exec.Command(bin, "--bogus")
	err := bad.Run()
	var ee *exec.ExitError
	if !errors.As(err, &ee) || ee.ExitCode() != 2 {
		t.Fatalf("未知 flag 退出码应为 2，err=%v", err)
	}
}
