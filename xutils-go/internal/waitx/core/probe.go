package core

import (
	"bytes"
	"context"
	"crypto/tls"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"os"
	"time"
)

// ProbeResult 是一次探测的结果。
type ProbeResult struct {
	OK         bool
	Message    string
	PermError  bool
	Verbose    string
	Detail     string
	file       os.FileInfo
	incomplete bool // 读取中断或观察对象发生变化，不能据此判断反向条件成立。
	Empty      bool // 普通文件且 Size==0；供 --invert 空约定使用
}

// ProbeFunc 可注入的探测；nil 时按 Kind 使用真实探测。
type ProbeFunc func(ctx context.Context) ProbeResult

func probeFile(ctx context.Context, path, contains string) ProbeResult {
	return inspectFile(ctx, path, contains, false, openForProbe)
}

func inspectFile(ctx context.Context, path, contains string, stable bool, open func(string) (*os.File, error)) ProbeResult {
	if err := ctx.Err(); err != nil {
		return fileError(err)
	}
	fi, err := os.Stat(path)
	if err != nil {
		if os.IsNotExist(err) {
			return ProbeResult{OK: false, Message: "not found"}
		}
		if os.IsPermission(err) {
			return ProbeResult{OK: false, Message: "permission denied", PermError: true}
		}
		return fileError(err)
	}
	empty := fi.Mode().IsRegular() && fi.Size() == 0
	if contains == "" && !stable {
		return ProbeResult{
			OK:      true,
			Message: "exists",
			Empty:   empty,
			Detail:  fmt.Sprintf("size %d mode %s", fi.Size(), fi.Mode()),
		}
	}
	if !fi.Mode().IsRegular() {
		return ProbeResult{OK: false, Message: "not a regular file", Detail: fi.Mode().String()}
	}
	f, err := open(path)
	if err != nil {
		if os.IsPermission(err) {
			return ProbeResult{OK: false, Message: "permission denied", PermError: true}
		}
		return fileError(err)
	}
	defer f.Close()
	// 长度和读取窗口必须来自同一打开句柄。初次 Stat 仅用于排除已知特殊文件。
	info, err := f.Stat()
	if err != nil {
		return fileError(err)
	}
	if !info.Mode().IsRegular() {
		return ProbeResult{Message: "not a regular file", incomplete: true}
	}
	var window []byte
	if contains != "" {
		window, err = readFileWindow(f, info.Size())
		if err != nil {
			return fileError(err)
		}
	}
	current, err := os.Stat(path)
	if err != nil {
		return fileError(err)
	}
	if !sameSample(info, current) {
		return ProbeResult{Message: "file changed", incomplete: true}
	}
	if err := ctx.Err(); err != nil {
		return fileError(err)
	}
	if contains == "" {
		return ProbeResult{OK: true, Message: "exists", file: info}
	}
	if !bytes.Contains(window, []byte(contains)) {
		return ProbeResult{
			OK:      false,
			Message: "missing substring",
			Detail:  fmt.Sprintf("window %d bytes", len(window)),
		}
	}
	return ProbeResult{
		OK:      true,
		Message: "contains",
		file:    info,
		Detail:  fmt.Sprintf("window %d bytes", len(window)),
	}
}

func readFileWindow(f *os.File, size int64) ([]byte, error) {
	if size <= contentWindow {
		return io.ReadAll(io.LimitReader(f, size))
	}
	if _, err := f.Seek(size-contentWindow, io.SeekStart); err != nil {
		return nil, err
	}
	return io.ReadAll(io.LimitReader(f, contentWindow))
}

func probeTCP(ctx context.Context, target string) ProbeResult {
	var d net.Dialer
	conn, err := d.DialContext(ctx, "tcp", target)
	if err != nil {
		msg := shortenNetErr(err)
		return ProbeResult{OK: false, Message: msg, Verbose: msg, Detail: err.Error()}
	}
	addr := conn.RemoteAddr().String()
	_ = conn.Close()
	return ProbeResult{OK: true, Message: "connected", Detail: "remote " + addr}
}

func probeUDP(ctx context.Context, target string) ProbeResult {
	var d net.Dialer
	conn, err := d.DialContext(ctx, "udp", target)
	if err != nil {
		msg := shortenNetErr(err)
		return ProbeResult{OK: false, Message: msg, Verbose: msg, Detail: err.Error()}
	}
	return probeUDPConn(ctx, conn)
}

func probeUDPConn(ctx context.Context, conn net.Conn) ProbeResult {
	defer conn.Close()
	if dl, ok := ctx.Deadline(); ok {
		_ = conn.SetDeadline(dl)
	}
	// Read/Write 不观察 context。取消时把 deadline 收到过去，阻塞读立刻返回，不等最初的 deadline。
	stop := context.AfterFunc(ctx, func() {
		_ = conn.SetDeadline(time.Unix(1, 0))
	})
	defer stop()
	if _, err := conn.Write(UDPPayload); err != nil {
		msg := shortenNetErr(err)
		return ProbeResult{OK: false, Message: msg, Verbose: msg, Detail: err.Error()}
	}
	buf := make([]byte, 512)
	n, err := conn.Read(buf)
	if err != nil {
		msg := shortenNetErr(err)
		return ProbeResult{OK: false, Message: msg, Verbose: msg, Detail: err.Error()}
	}
	_ = n // 应答内容不是 banner，丢弃
	return ProbeResult{OK: true, Message: "replied", Detail: "udp reply"}
}

func probeUnix(ctx context.Context, path string) ProbeResult {
	var d net.Dialer
	conn, err := d.DialContext(ctx, "unix", path)
	if err != nil {
		msg := shortenNetErr(err)
		return ProbeResult{OK: false, Message: msg, Verbose: msg, Detail: err.Error()}
	}
	addr := conn.RemoteAddr().String()
	_ = conn.Close()
	return ProbeResult{OK: true, Message: "connected", Detail: "remote " + addr}
}

func probeHTTP(ctx context.Context, rawURL, contains string, expect []int, insecure bool, method string, headers []HTTPHeader) ProbeResult {
	return probeHTTPAuth(ctx, rawURL, contains, expect, insecure, method, headers, "", "")
}

func probeHTTPAuth(ctx context.Context, rawURL, contains string, expect []int, insecure bool, method string, headers []HTTPHeader, user, pass string) ProbeResult {
	if method == "" {
		method = http.MethodGet
	}
	req, err := http.NewRequestWithContext(ctx, method, rawURL, nil)
	if err != nil {
		return ProbeResult{OK: false, Message: redactHTTPText(err.Error())}
	}
	for _, h := range headers {
		req.Header.Add(h.Name, h.Value)
	}
	if user != "" {
		req.SetBasicAuth(user, pass)
	}
	transport := http.DefaultTransport.(*http.Transport).Clone()
	// 每次探测独占这份 Clone。所有返回路径都关掉空闲连接，避免 keep-alive 留到进程退出。
	defer transport.CloseIdleConnections()
	if insecure {
		transport.TLSClientConfig = &tls.Config{InsecureSkipVerify: true} //nolint:gosec // 契约：--insecure 显式跳过校验
	}
	client := &http.Client{
		Transport: transport,
		CheckRedirect: func(_ *http.Request, _ []*http.Request) error {
			return http.ErrUseLastResponse
		},
	}
	resp, err := client.Do(req)
	if err != nil {
		msg := redactHTTPText(shortenNetErr(err))
		return ProbeResult{OK: false, Message: msg, Verbose: msg, Detail: redactHTTPText(err.Error())}
	}
	defer resp.Body.Close()
	window, readErr := readContentWindow(resp.Body)
	if readErr != nil && !errors.Is(readErr, io.EOF) {
		return ProbeResult{OK: false, Message: readErr.Error(), Detail: fmt.Sprintf("status %d", resp.StatusCode)}
	}
	authNote := ""
	if user != "" {
		authNote = " basic user " + user
	}
	if !statusMatches(resp.StatusCode, expect) {
		return ProbeResult{
			OK:      false,
			Message: fmt.Sprintf("status %d", resp.StatusCode),
			Verbose: fmt.Sprintf("status %d%s", resp.StatusCode, authNote),
			Detail:  fmt.Sprintf("status %d body %d bytes", resp.StatusCode, len(window)),
		}
	}
	if contains != "" && !bytes.Contains(window, []byte(contains)) {
		return ProbeResult{
			OK:      false,
			Message: "missing substring",
			Verbose: "missing substring" + authNote,
			Detail:  fmt.Sprintf("status %d window %d bytes", resp.StatusCode, len(window)),
		}
	}
	msg := fmt.Sprintf("status %d", resp.StatusCode)
	return ProbeResult{OK: true, Message: msg, Verbose: msg + authNote, Detail: fmt.Sprintf("%s window %d bytes", msg, len(window))}
}

func statusMatches(code int, expect []int) bool {
	if len(expect) == 0 {
		return code >= 200 && code <= 299
	}
	for _, e := range expect {
		if e == code {
			return true
		}
	}
	return false
}

func readContentWindow(r io.Reader) ([]byte, error) {
	buf := make([]byte, 0, 32*1024)
	tmp := make([]byte, 32*1024)
	for {
		n, err := r.Read(tmp)
		if n > 0 {
			buf = append(buf, tmp[:n]...)
			if len(buf) > contentWindow {
				buf = append([]byte(nil), buf[len(buf)-contentWindow:]...)
			}
		}
		if err == io.EOF {
			return buf, nil
		}
		if err != nil {
			return buf, err
		}
	}
}

func shortenNetErr(err error) string {
	s := err.Error()
	if errors.Is(err, context.DeadlineExceeded) || errors.Is(err, context.Canceled) {
		return "timeout"
	}
	if ne, ok := err.(net.Error); ok && ne.Timeout() {
		return "timeout"
	}
	if errors.Is(err, os.ErrDeadlineExceeded) {
		return "timeout"
	}
	const prefixes = "dial tcp "
	// 保留常见短句：connection refused 等
	if i := lastColonMessage(s); i != "" {
		return i
	}
	_ = prefixes
	return s
}

func lastColonMessage(s string) string {
	// net 错误常为 "dial tcp 127.0.0.1:1: connectex: No connection could be made..." 或 "connection refused"
	lower := s
	needles := []string{
		"connection refused",
		"port unreachable",
		"forcibly closed",
		"connection reset",
		"no such host",
		"network is unreachable",
		"i/o timeout",
		"timeout",
	}
	for _, needle := range needles {
		if containsFold(lower, needle) {
			if needle == "i/o timeout" || needle == "timeout" {
				return "timeout"
			}
			if needle == "forcibly closed" || needle == "connection reset" || needle == "port unreachable" {
				return "port unreachable"
			}
			return needle
		}
	}
	if i := lastSep(s, ": "); i >= 0 && i+2 < len(s) {
		return s[i+2:]
	}
	return s
}

func containsFold(s, sub string) bool {
	return bytes.Contains(bytes.ToLower([]byte(s)), []byte(sub))
}

func lastSep(s, sep string) int {
	return bytes.LastIndex([]byte(s), []byte(sep))
}

func realProbe(opts Options) ProbeFunc {
	switch opts.Kind {
	case KindFile:
		return func(ctx context.Context) ProbeResult {
			return inspectFile(ctx, opts.Target, opts.Contains, opts.StableFor > 0, openForProbe)
		}
	case KindTCP:
		return func(ctx context.Context) ProbeResult {
			return probeTCP(ctx, opts.Target)
		}
	case KindHTTP:
		return func(ctx context.Context) ProbeResult {
			return probeHTTPAuth(ctx, opts.Target, opts.Contains, opts.ExpectStatus, opts.Insecure, opts.Method, opts.Headers, opts.BasicUser, opts.BasicPass)
		}
	case KindPid:
		return func(ctx context.Context) ProbeResult {
			return probePid(ctx, opts.Target)
		}
	case KindUnix:
		return func(ctx context.Context) ProbeResult {
			return probeUnix(ctx, opts.Target)
		}
	case KindName:
		return func(ctx context.Context) ProbeResult {
			return probeName(ctx, opts.Target)
		}
	case KindUDP:
		return func(ctx context.Context) ProbeResult {
			return probeUDP(ctx, opts.Target)
		}
	default:
		return func(ctx context.Context) ProbeResult {
			return ProbeResult{OK: false, Message: "unknown kind"}
		}
	}
}
