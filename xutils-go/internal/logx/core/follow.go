package core

import (
	"fmt"
	"io"
	"os"
	"strings"
	"time"
)

const defaultFollowPoll = 50 * time.Millisecond

// FollowCtl 控制 -f 的停止条件与时钟。墙钟和休眠都是 I/O，由调用方注入。
type FollowCtl struct {
	Input   Input
	Idle    time.Duration
	Timeout time.Duration
	Poll    time.Duration
	Sleep   func(d time.Duration)
	Now     func() time.Time
	Stop    <-chan struct{}
	// Abort 是调用方遇到不可恢复的输出错误时使用的额外停止源。
	Abort <-chan struct{}
	// OnEvent 每条新匹配事件回调一次。scanned / matched 为发出时的累计值。
	OnEvent func(ev Event, scanned, matched int)
}

func (c FollowCtl) poll() time.Duration {
	if c.Poll > 0 {
		return c.Poll
	}
	return defaultFollowPoll
}

func (c FollowCtl) now() time.Time {
	if c.Now != nil {
		return c.Now()
	}
	return time.Time{}
}

func (c FollowCtl) sleep(d time.Duration) {
	if c.Sleep != nil {
		c.Sleep(d)
	}
}

func (c FollowCtl) stopped() bool {
	return stopClosed(c.Stop) || stopClosed(c.Abort)
}

type followAcc struct {
	displays []string
	scanned  int
	// matched 是已输出事件：未启用上下文时只有直接命中，启用时含 context。
	matched []Event
	direct  int
	filter  Filter
	ctx     Context
	exclude []string
	onEvent func(ev Event, scanned, matched int)
}

// addRaw 喂入一个流新抽出的事件。win 为 nil 表示未启用上下文。
func (a *followAcc) addRaw(events []Event, display string, fileIndex int, win *StreamWindow) *Error {
	for i := range events {
		events[i].Path = display
		events[i].FileIndex = fileIndex
		a.scanned++
		hit := a.filter.Match(events[i])
		if win == nil {
			if hit {
				a.emit(events[i])
			}
			continue
		}
		for _, ev := range win.Push(events[i], hit) {
			a.emit(ev)
		}
	}
	return nil
}

func (a *followAcc) emit(ev Event) {
	if ev.Role != RoleContext {
		a.direct++
	}
	a.matched = append(a.matched, ev)
	if a.onEvent != nil {
		a.onEvent(ev, a.scanned, a.direct)
	}
}

func (a *followAcc) newWindow() *StreamWindow {
	if !a.ctx.Enabled() {
		return nil
	}
	return NewStreamWindow(a.ctx)
}

func (a *followAcc) report() *LogReport {
	if a.matched == nil {
		a.matched = []Event{}
	}
	path := ""
	if len(a.displays) > 0 {
		path = a.displays[0]
	}
	rep := &LogReport{
		Path:    path,
		Paths:   append([]string(nil), a.displays...),
		Scanned: a.scanned,
		Matched: a.direct,
		Exclude: excludeOrNil(a.exclude),
		Events:  a.matched,
	}
	a.filter.Stamp(rep)
	a.ctx.Stamp(rep)
	return rep
}

func followOutcome(acc *followAcc, code int, errObj *Error) Outcome {
	if code != ExitOK {
		return Outcome{ExitCode: code, Err: errObj}
	}
	return Outcome{ExitCode: ExitOK, Report: acc.report()}
}

// ScanFollow 先抽当前已匹配事件，再跟随增长。停止条件：EOF / idle / timeout / Stop。
func ScanFollow(paths []string, stdin io.Reader, filter Filter, ctl FollowCtl) Outcome {
	return ScanFollowExclude(paths, stdin, filter, ctl, nil, Context{})
}

// ScanFollowExclude 与 ScanFollow 相同，并应用 --exclude 与上下文窗口。目录只 Expand 一次。
func ScanFollowExclude(paths []string, stdin io.Reader, filter Filter, ctl FollowCtl, exclude []string, ctx Context) Outcome {
	if len(paths) == 0 {
		return Outcome{
			ExitCode: ExitUsage,
			Err:      &Error{Code: CodeUsageError, Message: "需要 <file>"},
		}
	}
	if len(paths) == 1 && paths[0] == "-" {
		return followStdin(stdin, filter, ctl, exclude, ctx)
	}
	files, errObj := Expand(paths, exclude)
	if errObj != nil {
		return Outcome{ExitCode: exitFor(errObj), Err: errObj}
	}
	return FollowFiles(paths, files, filter, ctl, exclude, ctx)
}

// FollowFiles 跟随已经 Expand 过的普通文件列表。跟随时不重新扫目录、不加新文件。
// 每个文件各有一个上下文状态机，窗口不跨文件。
func FollowFiles(userPaths, files []string, filter Filter, ctl FollowCtl, exclude []string, ctx Context) Outcome {
	return followFiles(userPaths, files, filter, ctl, exclude, ctx)
}

type fileTail struct {
	path    string
	display string
	index   int
	offset  int64
	ext     Extractor
	// ident 是打开句柄上的文件身份（f.Stat），不是事后按路径再解析的结果。
	// Windows 的 os.Stat 会把文件索引留到 SameFile 时才按路径打开；轮转后那次打开会看到新文件。
	ident os.FileInfo
	win   *StreamWindow
}

func (t *fileTail) resetStream() {
	t.ext = Extractor{input: t.ext.input}
	t.offset = 0
	if t.win != nil {
		t.win.Reset()
	}
}

func followFiles(userPaths, files []string, filter Filter, ctl FollowCtl, exclude []string, ctx Context) Outcome {
	acc := &followAcc{
		displays: append([]string(nil), userPaths...),
		filter:   filter,
		ctx:      ctx,
		exclude:  exclude,
		onEvent:  nil,
		matched:  []Event{},
	}
	tails := make([]*fileTail, 0, len(files))
	initial := make([][]Event, len(files))

	for i, path := range files {
		t, events, errObj := openTail(path, i, ctl.Input)
		if errObj != nil {
			return Outcome{ExitCode: exitFor(errObj), Err: errObj}
		}
		t.win = acc.newWindow()
		tails = append(tails, t)
		for j := range events {
			events[j].Path = t.display
			events[j].FileIndex = i
		}
		initial[i] = events
	}

	// 初始阶段沿用静态算法：每个文件先选窗口再多文件合并；随后静默重放建立跟随起点。
	var snap []Event
	scanned := 0
	for i, events := range initial {
		scanned += len(events)
		chosen, direct := SelectContext(events, filter, ctx)
		snap = append(snap, chosen...)
		acc.direct += direct
		if w := tails[i].win; w != nil {
			for _, ev := range events {
				w.Push(ev, filter.Match(ev))
			}
		}
	}
	if snap == nil {
		snap = []Event{}
	}
	if len(files) > 1 {
		sortMatched(snap)
	}
	acc.scanned = scanned
	acc.matched = snap
	acc.onEvent = ctl.OnEvent
	if ctl.OnEvent != nil {
		hits := 0
		for _, ev := range snap {
			if ev.Role != RoleContext {
				hits++
			}
			ctl.OnEvent(ev, acc.scanned, hits)
		}
	}

	start := ctl.now()
	lastData := start
	for {
		if ctl.stopped() {
			if errObj := flushTails(tails, acc); errObj != nil {
				return Outcome{ExitCode: exitFor(errObj), Err: errObj}
			}
			return followOutcome(acc, ExitOK, nil)
		}
		now := ctl.now()
		if ctl.Timeout > 0 && !start.IsZero() && now.Sub(start) >= ctl.Timeout {
			_ = flushTails(tails, acc)
			return Outcome{
				ExitCode: ExitTimeout,
				Err:      &Error{Code: CodeTimeout, Message: "跟随超时"},
			}
		}

		grew := false
		for _, t := range tails {
			events, errObj, n := t.readNew()
			if errObj != nil {
				if ctl.Input.Format == "jsonl" {
					acc.addRaw(events, t.display, t.index, t.win)
				}
				return Outcome{ExitCode: exitFor(errObj), Err: errObj}
			}
			if n > 0 {
				grew = true
				if errObj := acc.addRaw(events, t.display, t.index, t.win); errObj != nil {
					return Outcome{ExitCode: exitFor(errObj), Err: errObj}
				}
			}
		}
		if grew {
			lastData = ctl.now()
		} else if ctl.Idle > 0 && !lastData.IsZero() && ctl.now().Sub(lastData) >= ctl.Idle {
			if errObj := flushTails(tails, acc); errObj != nil {
				return Outcome{ExitCode: exitFor(errObj), Err: errObj}
			}
			return followOutcome(acc, ExitOK, nil)
		}
		ctl.sleep(ctl.poll())
	}
}

func openTail(path string, index int, input Input) (*fileTail, []Event, *Error) {
	if strings.TrimSpace(path) == "" {
		return nil, nil, &Error{Code: CodeInvalidInput, Message: "路径为空"}
	}
	info, err := os.Stat(path)
	if err != nil {
		return nil, nil, classifyStat(path, err)
	}
	if info.IsDir() || !info.Mode().IsRegular() {
		return nil, nil, &Error{Code: CodeNotAFile, Message: fmt.Sprintf("不是普通文件：'%s'", path)}
	}
	f, err := os.Open(path)
	if err != nil {
		return nil, nil, classifyStat(path, err)
	}
	defer f.Close()
	opened, err := f.Stat()
	if err != nil {
		return nil, nil, classifyStat(path, err)
	}
	if opened.IsDir() || !opened.Mode().IsRegular() {
		return nil, nil, &Error{Code: CodeNotAFile, Message: fmt.Sprintf("不是普通文件：'%s'", path)}
	}
	raw, err := io.ReadAll(f)
	if err != nil {
		return nil, nil, classifyStat(path, err)
	}
	if strings.IndexByte(string(raw), 0) >= 0 {
		return nil, nil, &Error{Code: CodeBinaryFile, Message: fmt.Sprintf("二进制文件（含 NUL）：'%s'", path)}
	}
	// 不在整文件上 utf8.Valid：末尾可能是尚未写完的多字节字符，交给 Extractor 缓冲。
	// 完整行里的非法/截断序列仍在切行时拒绝，不替换成 U+FFFD。
	// ident 取已打开句柄，保证身份与读到的字节是同一文件。
	t := &fileTail{
		ext:     Extractor{input: input},
		path:    path,
		display: path,
		index:   index,
		offset:  int64(len(raw)),
		ident:   opened,
	}
	events, errObj := t.ext.Push(string(raw))
	if errObj != nil {
		if errObj.Code == CodeBinaryFile {
			errObj.Message = fmt.Sprintf("二进制文件（含 NUL）：'%s'", path)
		} else if errObj.Code == CodeInvalidEncoding {
			errObj.Message = fmt.Sprintf("非法 UTF-8：'%s'", path)
		}
		return nil, nil, errObj
	}
	return t, events, nil
}

func (t *fileTail) readNew() (events []Event, errObj *Error, n int64) {
	info, err := os.Stat(t.path)
	if err != nil {
		return nil, classifyStat(t.path, err), 0
	}
	// 同一文件且尺寸未变：不打开。追加（变大）与原文件截断（变小）走下面的读取。
	if t.ident != nil && os.SameFile(t.ident, info) && info.Size() == t.offset {
		return nil, nil, 0
	}
	f, err := os.Open(t.path)
	if err != nil {
		return nil, classifyStat(t.path, err), 0
	}
	defer f.Close()
	opened, err := f.Stat()
	if err != nil {
		return nil, classifyStat(t.path, err), 0
	}
	if t.ident == nil || !os.SameFile(t.ident, opened) {
		// 路径已指向另一个文件：丢掉旧文件未完成片段与上下文状态，从字节 0 重读。
		t.resetStream()
		t.ident = opened
	} else if opened.Size() < t.offset {
		// 仍是原文件，但被截断。
		t.resetStream()
	}
	size := opened.Size()
	if size == t.offset {
		return nil, nil, 0
	}
	if _, err := f.Seek(t.offset, io.SeekStart); err != nil {
		return nil, &Error{Code: CodeIOError, Message: fmt.Sprintf("读取失败：'%s'：%v", t.path, err)}, 0
	}
	buf := make([]byte, size-t.offset)
	if _, err := io.ReadFull(f, buf); err != nil {
		return nil, &Error{Code: CodeIOError, Message: fmt.Sprintf("读取失败：'%s'：%v", t.path, err)}, 0
	}
	n = int64(len(buf))
	t.offset = size
	if strings.IndexByte(string(buf), 0) >= 0 {
		return nil, &Error{Code: CodeBinaryFile, Message: fmt.Sprintf("二进制文件（含 NUL）：'%s'", t.path)}, 0
	}
	events, errObj = t.ext.Push(string(buf))
	if errObj != nil {
		if errObj.Code == CodeBinaryFile {
			errObj.Message = fmt.Sprintf("二进制文件（含 NUL）：'%s'", t.path)
		} else if errObj.Code == CodeInvalidEncoding {
			errObj.Message = fmt.Sprintf("非法 UTF-8：'%s'", t.path)
		}
		return events, errObj, n
	}
	return events, nil, n
}

func flushTails(tails []*fileTail, acc *followAcc) *Error {
	for _, t := range tails {
		events, errObj := t.ext.Flush()
		if errObj != nil {
			if errObj.Code == CodeBinaryFile {
				errObj.Message = fmt.Sprintf("二进制文件（含 NUL）：'%s'", t.path)
			} else if errObj.Code == CodeInvalidEncoding {
				errObj.Message = fmt.Sprintf("非法 UTF-8：'%s'", t.path)
			}
			return errObj
		}
		if errObj := acc.addRaw(events, t.display, t.index, t.win); errObj != nil {
			return errObj
		}
	}
	return nil
}

func followStdin(stdin io.Reader, filter Filter, ctl FollowCtl, exclude []string, ctx Context) Outcome {
	if stdin == nil {
		stdin = os.Stdin
	}
	acc := &followAcc{
		displays: []string{"-"},
		matched:  []Event{},
		filter:   filter,
		ctx:      ctx,
		exclude:  exclude,
		onEvent:  ctl.OnEvent,
	}
	win := acc.newWindow()
	// stdin 由调用方拥有：这里只读，不 Close。Stop/超时后读协程在下一次 Read 返回时退出，避免堵在发送上。
	chunks := make(chan stdinChunk, 4)
	done := make(chan struct{})
	defer close(done)
	if !ctl.stopped() {
		go readStdinChunks(stdin, chunks, done)
	}

	ext := Extractor{input: ctl.Input}
	start := ctl.now()
	for {
		if ctl.stopped() {
			if errObj := flushStdin(&ext, acc, win); errObj != nil {
				return Outcome{ExitCode: exitFor(errObj), Err: errObj}
			}
			return followOutcome(acc, ExitOK, nil)
		}
		now := ctl.now()
		if ctl.Timeout > 0 && !start.IsZero() && now.Sub(start) >= ctl.Timeout {
			_ = flushStdin(&ext, acc, win)
			return Outcome{
				ExitCode: ExitTimeout,
				Err:      &Error{Code: CodeTimeout, Message: "跟随超时"},
			}
		}
		select {
		case c, ok := <-chunks:
			if !ok {
				if errObj := flushStdin(&ext, acc, win); errObj != nil {
					return Outcome{ExitCode: exitFor(errObj), Err: errObj}
				}
				return followOutcome(acc, ExitOK, nil)
			}
			if c.err != nil && c.err != io.EOF && len(c.b) == 0 {
				errObj := &Error{Code: CodeIOError, Message: fmt.Sprintf("读取 stdin 失败：%v", c.err)}
				return Outcome{ExitCode: ExitIOError, Err: errObj}
			}
			if len(c.b) > 0 {
				if strings.IndexByte(string(c.b), 0) >= 0 {
					return Outcome{
						ExitCode: ExitInvalidInput,
						Err:      &Error{Code: CodeBinaryFile, Message: "二进制文件（含 NUL）：'-'"},
					}
				}
				events, errObj := ext.Push(string(c.b))
				if errObj != nil {
					if ctl.Input.Format == "jsonl" {
						acc.addRaw(events, "-", 0, win)
					}
					if errObj.Code == CodeBinaryFile {
						errObj.Message = "二进制文件（含 NUL）：'-'"
					} else if errObj.Code == CodeInvalidEncoding {
						errObj.Message = "非法 UTF-8：'-'"
					}
					return Outcome{ExitCode: exitFor(errObj), Err: errObj}
				}
				_ = acc.addRaw(events, "-", 0, win)
			}
			if c.err == io.EOF {
				if errObj := flushStdin(&ext, acc, win); errObj != nil {
					return Outcome{ExitCode: exitFor(errObj), Err: errObj}
				}
				return followOutcome(acc, ExitOK, nil)
			}
			if c.err != nil {
				errObj := &Error{Code: CodeIOError, Message: fmt.Sprintf("读取 stdin 失败：%v", c.err)}
				return Outcome{ExitCode: ExitIOError, Err: errObj}
			}
		default:
			// stdin 以流 EOF / --timeout / Stop 结束；空闲超时只约束文件跟随。
			ctl.sleep(ctl.poll())
		}
	}
}

type stdinChunk struct {
	b   []byte
	err error
}

func readStdinChunks(r io.Reader, ch chan<- stdinChunk, stop <-chan struct{}) {
	defer close(ch)
	buf := make([]byte, 4096)
	for {
		if stopClosed(stop) {
			return
		}
		n, err := r.Read(buf)
		if stopClosed(stop) {
			return
		}
		if n > 0 || err != nil {
			cp := append([]byte(nil), buf[:n]...)
			select {
			case <-stop:
				return
			case ch <- stdinChunk{b: cp, err: err}:
			}
		}
		if err != nil {
			return
		}
	}
}

func stopClosed(stop <-chan struct{}) bool {
	if stop == nil {
		return false
	}
	select {
	case <-stop:
		return true
	default:
		return false
	}
}

func flushStdin(ext *Extractor, acc *followAcc, win *StreamWindow) *Error {
	events, errObj := ext.Flush()
	if errObj != nil {
		if errObj.Code == CodeBinaryFile {
			errObj.Message = "二进制文件（含 NUL）：'-'"
		} else if errObj.Code == CodeInvalidEncoding {
			errObj.Message = "非法 UTF-8：'-'"
		}
		return errObj
	}
	return acc.addRaw(events, "-", 0, win)
}
