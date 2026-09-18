package core

import (
	"bytes"
	"context"
	"errors"
	"fmt"
	"os/exec"
	"strings"
	"time"
)

// DefaultVersionTimeout 是单工具版本探测上限，避免拖垮 smoke。
const DefaultVersionTimeout = time.Second

// VersionProbeResult 是一次版本 spawn 的结果。超时/非零/启动失败时 Line 不采用。
type VersionProbeResult struct {
	Line     string
	TimedOut bool
	NonZero  bool
	StartErr string
}

// ProbeToolVersion 只读 spawn path+args，捕获首行。这是 I/O，测试须用夹具或短超时。
func ProbeToolVersion(path string, args []string, timeout time.Duration) VersionProbeResult {
	if timeout <= 0 {
		timeout = DefaultVersionTimeout
	}
	ctx, cancel := context.WithTimeout(context.Background(), timeout)
	defer cancel()
	cmd := exec.CommandContext(ctx, path, args...)
	applyNoWindow(cmd)
	var stdout, stderr bytes.Buffer
	cmd.Stdout = &stdout
	cmd.Stderr = &stderr
	err := cmd.Run()
	if ctx.Err() == context.DeadlineExceeded {
		return VersionProbeResult{TimedOut: true}
	}
	if err != nil {
		var ee *exec.ExitError
		if errors.As(err, &ee) {
			return VersionProbeResult{NonZero: true}
		}
		return VersionProbeResult{StartErr: err.Error()}
	}
	return VersionProbeResult{Line: FirstVersionLine(stdout.Bytes(), stderr.Bytes())}
}

// FirstVersionLine 先看 stdout 再看 stderr，取第一条非空行。
func FirstVersionLine(stdout, stderr []byte) string {
	for _, block := range [][]byte{stdout, stderr} {
		for _, line := range strings.Split(string(block), "\n") {
			line = strings.TrimSpace(strings.TrimSuffix(line, "\r"))
			if line != "" {
				return line
			}
		}
	}
	return ""
}

func versionWarning(name string, args []string, timeout time.Duration, res VersionProbeResult) string {
	argv := name
	if len(args) > 0 {
		argv = name + " " + strings.Join(args, " ")
	}
	switch {
	case res.TimedOut:
		return fmt.Sprintf("%s 超时（%s），version=null", argv, timeout)
	case res.NonZero:
		return fmt.Sprintf("%s 退出码非零，version=null", argv)
	case res.StartErr != "":
		return fmt.Sprintf("%s 无法启动：%s，version=null", argv, res.StartErr)
	case res.Line == "":
		return fmt.Sprintf("%s 无版本输出，version=null", argv)
	default:
		return ""
	}
}
