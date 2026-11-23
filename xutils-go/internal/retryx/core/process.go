package core

import (
	"bufio"
	"context"
	"errors"
	"fmt"
	"io"
	"io/fs"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"runtime"
	"strconv"
	"strings"
	"sync/atomic"
	"time"
)

// RunRequest 是一次子进程调用的输入。
type RunRequest struct {
	Path        string
	Args        []string
	Env         []string
	Stdin       io.Reader
	Stdout      io.Writer
	Stderr      io.Writer
	StderrMatch *regexp.Regexp
	Signals     <-chan os.Signal // nil 则不在本次 Run 中接收信号
	// Timeout 是单次尝试超时。RealRunner 在进程已挂入进程树并恢复执行后才开始计时。
	// 0 表示不另设单次超时；ctx 取消与更早的 deadline 仍然生效。
	Timeout time.Duration
}

// RunResult 是一次子进程调用的输出。
type RunResult struct {
	ExitCode      int
	TimedOut      bool
	StartErr      error
	PID           int
	StderrMatched bool
	Signaled      bool
	Signal        os.Signal
}

// Runner 抽象 LookPath 与执行，测试可注入假实现。
type Runner interface {
	LookPath(file string) (string, error)
	Run(ctx context.Context, req RunRequest) RunResult
}

// RealRunner 使用 os/exec 启动真实子进程。
type RealRunner struct{}

func (RealRunner) LookPath(file string) (string, error) {
	path, err := exec.LookPath(file)
	// Windows 的 LookPath 会把目录或没有可执行扩展名的文件也记为不存在。
	// 只核实明确路径；不把 PATH 未命中或 ErrDot 改为执行当前目录对象。
	if runtime.GOOS == "windows" && (errors.Is(err, fs.ErrNotExist) || errors.Is(err, exec.ErrNotFound)) &&
		(filepath.VolumeName(file) != "" || strings.ContainsAny(file, `/\`)) {
		if _, statErr := os.Stat(file); statErr == nil {
			return file, nil // 由 Start 判定不可执行，126 参与正常重试。
		}
	}
	return path, err
}

func (RealRunner) Run(ctx context.Context, req RunRequest) RunResult {
	return runWithProcessTree(ctx, req, attachProcessTree)
}

// 隔离创建可注入错误，确保Windows不能恢复未受管理的挂起进程。
func runWithProcessTree(ctx context.Context, req RunRequest, attach func(*exec.Cmd) error) RunResult {
	if ctx.Err() != nil {
		return RunResult{ExitCode: ExitTimeout, TimedOut: true}
	}
	select {
	case sig := <-req.Signals:
		return RunResult{ExitCode: ExitCodeForSignal(sig), Signaled: true, Signal: sig}
	default:
	}
	cmd := exec.Command(req.Path, req.Args...)
	cmd.Env = req.Env
	cmd.Stdin = req.Stdin
	if req.Stdout != nil {
		cmd.Stdout = req.Stdout
	}
	prepareSysProcAttr(cmd)

	var matched atomic.Bool
	stderrDest := req.Stderr
	if stderrDest == nil {
		stderrDest = io.Discard
	}

	var pipeW *io.PipeWriter
	var scanDone chan struct{}
	if req.StderrMatch != nil {
		pr, pw := io.Pipe()
		pipeW = pw
		scanDone = make(chan struct{})
		go func() {
			defer close(scanDone)
			// 必须一直读到 EOF。Scanner 遇到超长 token 会停读，pipe 无缓冲，
			// 子进程后续写入和 cmd.Wait 会一起卡住。这里不关闭读端。
			consumeStderrMatch(pr, req.StderrMatch, &matched)
		}()
		cmd.Stderr = io.MultiWriter(stderrDest, pw)
	} else {
		cmd.Stderr = stderrDest
	}

	if err := cmd.Start(); err != nil {
		if pipeW != nil {
			_ = pipeW.Close()
			<-scanDone
		}
		if req.Stderr != nil {
			fmt.Fprintf(req.Stderr, "retryx: 无法启动命令：%v\n", err)
		}
		return RunResult{ExitCode: ExitStartFailed, StartErr: err}
	}
	if err := attach(cmd); err != nil {
		_ = cmd.Process.Kill()
		_ = cmd.Wait()
		if pipeW != nil {
			_ = pipeW.Close()
			<-scanDone
		}
		failure := fmt.Errorf("无法安全启动命令（进程隔离失败）：%w", err)
		if req.Stderr != nil {
			fmt.Fprintf(req.Stderr, "retryx: %v\n", failure)
		}
		return RunResult{ExitCode: ExitStartFailed, StartErr: failure, PID: cmd.Process.Pid}
	}
	defer releaseProcessTree(cmd)

	// 挂起加入进程树的时间不计入单次超时；计时从进程已恢复执行开始。
	runCtx, stopRun := context.WithCancel(ctx)
	defer stopRun()
	if req.Timeout > 0 {
		var cancelTimeout context.CancelFunc
		runCtx, cancelTimeout = context.WithTimeout(ctx, req.Timeout)
		defer cancelTimeout()
	}

	waitErr := make(chan error, 1)
	go func() { waitErr <- cmd.Wait() }()

	var timedOut bool
	var signaled bool
	var gotSig os.Signal
	var runErr error
	select {
	case runErr = <-waitErr:
	case <-runCtx.Done():
		timedOut = true
		killProcessTree(cmd)
		runErr = <-waitErr
	case sig := <-req.Signals:
		signaled = true
		gotSig = sig
		ForwardSignal(cmd, sig)
		timer := time.NewTimer(time.Second)
		finished := false
		select {
		case runErr = <-waitErr:
			finished = true
		case <-timer.C:
		case <-runCtx.Done():
		case <-req.Signals:
		}
		timer.Stop()
		// 父已退出也必须清理组/Job中其余后代。
		killProcessTree(cmd)
		if !finished {
			runErr = <-waitErr
		}
	}

	if pipeW != nil {
		_ = pipeW.Close()
		<-scanDone
	}

	result := RunResult{
		PID:           cmd.Process.Pid,
		StderrMatched: matched.Load(),
		TimedOut:      timedOut,
		Signaled:      signaled,
		Signal:        gotSig,
	}
	if signaled {
		result.ExitCode = ExitCodeForSignal(gotSig)
		return result
	}
	if timedOut {
		result.ExitCode = ExitTimeout
		return result
	}
	result.ExitCode = exitCodeFromErr(runErr)
	return result
}

// maxStderrMatchLine 是 --retry-on-stderr 的单行匹配上限（1 MiB）。
// 按去掉结尾 LF、并去掉至多一个行尾 CR 后的内容计。超过上限的行不参与匹配。
const maxStderrMatchLine = 1 << 20

// consumeStderrMatch 持续读完 r。完整且不超过 maxStderrMatchLine 的行按 Go RE2 匹配；
// 超长行丢弃匹配缓存并继续读到行尾或 EOF，其后的正常行仍可匹配。
func consumeStderrMatch(r io.Reader, re *regexp.Regexp, matched *atomic.Bool) {
	br := bufio.NewReaderSize(r, 64*1024)
	var line []byte
	overlong := false
	for {
		chunk, err := br.ReadSlice('\n')
		if len(chunk) > 0 {
			overlong = absorbStderrLine(&line, overlong, chunk, re, matched)
		}
		if err == nil {
			continue
		}
		if err == bufio.ErrBufferFull {
			continue
		}
		// EOF 或其他读错误：末尾没有换行的一段仍按 ScanLines 的 atEOF 规则处理。
		if !overlong && len(line) > 0 {
			tryMatchStderrLine(line, re, matched)
		}
		return
	}
}

// absorbStderrLine 把 chunk 并入当前行。chunk 以 LF 结尾表示这一行结束。
// 行内容超过 1 MiB（另留 1 字节给可被丢弃的行尾 CR）后，丢弃缓存并跳过该行剩余字节。
func absorbStderrLine(line *[]byte, overlong bool, chunk []byte, re *regexp.Regexp, matched *atomic.Bool) bool {
	hasNL := chunk[len(chunk)-1] == '\n'
	body := chunk
	if hasNL {
		body = chunk[:len(chunk)-1]
	}
	if !overlong && len(body) > 0 {
		if len(*line) >= maxStderrMatchLine+1 || len(*line)+len(body) > maxStderrMatchLine+1 {
			*line = nil
			overlong = true
		} else {
			*line = append(*line, body...)
		}
	}
	if !hasNL {
		return overlong
	}
	if !overlong {
		tryMatchStderrLine(*line, re, matched)
		if *line != nil {
			*line = (*line)[:0]
		}
	} else {
		*line = nil
	}
	return false
}

func tryMatchStderrLine(line []byte, re *regexp.Regexp, matched *atomic.Bool) {
	if matched.Load() {
		return
	}
	token := dropTrailingCR(line)
	if len(token) > maxStderrMatchLine {
		return
	}
	if re.Match(token) {
		matched.Store(true)
	}
}

// dropTrailingCR 与 bufio.ScanLines 一样，只去掉行尾一个 CR。
func dropTrailingCR(data []byte) []byte {
	if len(data) > 0 && data[len(data)-1] == '\r' {
		return data[:len(data)-1]
	}
	return data
}

func exitCodeFromErr(err error) int {
	if err == nil {
		return 0
	}
	var ee *exec.ExitError
	if errors.As(err, &ee) {
		return ee.ExitCode()
	}
	return 1
}

// WithRetryEnv 在继承环境上覆盖 RETRYX_ATTEMPT / RETRYX_MAX_ATTEMPTS。
func WithRetryEnv(base []string, attempt, maxAttempts int) []string {
	out := make([]string, 0, len(base)+2)
	for _, e := range base {
		if strings.HasPrefix(e, "RETRYX_ATTEMPT=") || strings.HasPrefix(e, "RETRYX_MAX_ATTEMPTS=") {
			continue
		}
		out = append(out, e)
	}
	out = append(out, "RETRYX_ATTEMPT="+strconv.Itoa(attempt), "RETRYX_MAX_ATTEMPTS="+strconv.Itoa(maxAttempts))
	return out
}

// DefaultEnviron 返回 os.Environ()，供未注入环境时使用。
func DefaultEnviron() []string { return os.Environ() }
