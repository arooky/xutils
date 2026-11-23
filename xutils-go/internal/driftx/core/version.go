package core

import (
	"bytes"
	"context"
	"errors"
	"fmt"
	"io"
	"os/exec"
	"strings"
	"time"
)

// DefaultVersionTimeout 是单工具版本探测上限，避免拖垮 smoke。
const DefaultVersionTimeout = time.Second

// versionCommandEnv 非 nil 时，版本探测子进程只使用返回的环境块，不继承调用方环境。
var versionCommandEnv func() []string

// SetVersionCommandEnv 替换版本探测子进程环境。fn 为 nil 时恢复继承。返回恢复函数。
// 仅测试用来清空真实环境；生产 DefaultProbe 不调用。
func SetVersionCommandEnv(fn func() []string) func() {
	prev := versionCommandEnv
	versionCommandEnv = fn
	return func() { versionCommandEnv = prev }
}

// maxVersionCapture 限制单次探测保留的 stdout/stderr，超出部分丢弃但仍排空管道。
const maxVersionCapture = 64 << 10

// 测试可注入隔离建立失败；失败时必须在恢复目标进程前结束并回收它。
var attachVersionTree = attachVersionProcess

// VersionProbeResult 是一次版本 spawn 的结果。超时/非零/启动失败时 Line 不采用。
type VersionProbeResult struct {
	Line     string
	TimedOut bool
	NonZero  bool
	StartErr string
}

// ProbeToolVersion 只读 spawn path+args，捕获首行。这是 I/O，测试须用夹具或短超时。
func ProbeToolVersion(path string, args []string, timeout time.Duration) VersionProbeResult {
	return ProbeToolVersionContext(context.Background(), path, args, timeout)
}

func ProbeToolVersionContext(parent context.Context, path string, args []string, timeout time.Duration) VersionProbeResult {
	if timeout <= 0 {
		timeout = DefaultVersionTimeout
	}
	ctx, cancel := context.WithTimeout(parent, timeout)
	defer cancel()
	// 使用调用方给出的路径，避免 Command 对无分隔符的名字再次 LookPath。
	cmd := exec.Command(path, args...)
	cmd.Err = nil
	cmd.Path = path
	cmd.Args = append([]string{path}, args...)
	prepareVersionProcess(cmd)
	// 生产保持 nil：子进程继承当前环境（既有语义）。测试可换成白名单，避免夹具读到真实环境。
	if versionCommandEnv != nil {
		cmd.Env = versionCommandEnv()
	}
	stdout := &limitedWriter{max: maxVersionCapture}
	stderr := &limitedWriter{max: maxVersionCapture}
	// 自己持有管道读端：即使后代脱离进程组仍持有写端，也能在deadline关闭读端。
	outPipe, err := cmd.StdoutPipe()
	if err != nil {
		return VersionProbeResult{StartErr: err.Error()}
	}
	errPipe, err := cmd.StderrPipe()
	if err != nil {
		_ = outPipe.Close()
		return VersionProbeResult{StartErr: err.Error()}
	}
	if err = cmd.Start(); err != nil {
		_ = outPipe.Close()
		_ = errPipe.Close()
		return VersionProbeResult{StartErr: err.Error()}
	}
	if err = attachVersionTree(cmd); err != nil {
		_ = cmd.Process.Kill()
		_ = cmd.Wait()
		_ = outPipe.Close()
		_ = errPipe.Close()
		return VersionProbeResult{StartErr: err.Error()}
	}
	defer releaseVersionProcess(cmd)
	drained := make(chan struct{}, 2)
	go func() { _, _ = io.Copy(stdout, outPipe); drained <- struct{}{} }()
	go func() { _, _ = io.Copy(stderr, errPipe); drained <- struct{}{} }()
	// Wait会关闭StdoutPipe，必须先排空再Wait；deadline独立于直接进程是否已退出。
	for n := 0; n < 2; n++ {
		select {
		case <-drained:
		case <-ctx.Done():
			killVersionProcess(cmd)
			_ = outPipe.Close()
			_ = errPipe.Close()
			for ; n < 2; n++ {
				<-drained
			}
			_ = cmd.Wait()
			return VersionProbeResult{TimedOut: true}
		}
	}
	done := make(chan error, 1)
	go func() { done <- cmd.Wait() }()
	select {
	case err = <-done:
	case <-ctx.Done():
		killVersionProcess(cmd)
		err = <-done
	}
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
	return VersionProbeResult{Line: FirstVersionLine(stdout.buf.Bytes(), stderr.buf.Bytes())}
}

// limitedWriter 只保留前 max 字节，其余写入视为成功以便子进程能退出。
type limitedWriter struct {
	buf bytes.Buffer
	n   int
	max int
}

func (w *limitedWriter) Write(p []byte) (int, error) {
	if w.n < w.max {
		take := w.max - w.n
		if take > len(p) {
			take = len(p)
		}
		_, _ = w.buf.Write(p[:take])
		w.n += take
	}
	return len(p), nil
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
