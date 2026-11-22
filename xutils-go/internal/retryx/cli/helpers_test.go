package cli

import (
	"bytes"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"testing"
)

func buildHelper(t *testing.T) string {
	t.Helper()
	goBin, err := exec.LookPath("go")
	if err != nil {
		t.Skipf("PATH 中无 go：%v", err)
	}
	cwd, err := os.Getwd()
	if err != nil {
		t.Fatalf("Getwd: %v", err)
	}
	src := filepath.Join(cwd, "..", "testdata", "helper")
	name := "retryx-helper"
	if runtime.GOOS == "windows" {
		name += ".exe"
	}
	out := filepath.Join(t.TempDir(), name)
	cmd := exec.Command(goBin, "build", "-o", out, ".")
	cmd.Dir = src
	if b, err := cmd.CombinedOutput(); err != nil {
		t.Fatalf("build helper 失败：%v\n%s", err, b)
	}
	return out
}

func runCLI(args []string) (stdout, stderr string, exit int) {
	var out, errb bytes.Buffer
	if bin := os.Getenv("RETRYX_TEST_BINARY"); bin != "" {
		cmd := exec.Command(bin, args...)
		cmd.Stdout, cmd.Stderr = &out, &errb
		exit = exitCode(cmd.Run())
	} else {
		exit = Run(args, &out, &errb, false)
	}
	return out.String(), errb.String(), exit
}
