package core

import (
	"bytes"
	"errors"
	"fmt"
	"io"
	"os"
	"strings"
	"time"
)

const defaultFollowPoll = 50 * time.Millisecond

// FollowCtl 控制 -f 的停止条件与时钟。墙钟和休眠都是 I/O，由调用方注入。
type FollowCtl struct {
	// StreamOnly 仅在调用方已逐事件消费时启用，默认仍收集完整报告。
	StreamOnly bool
	Input      Input
	Idle       time.Duration
	Timeout    time.Duration
	Poll       time.Duration
	Sleep      func(d time.Duration)
	Now        func() time.Time
	Stop       <-chan struct{}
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
	streamOnly bool
	displays   []string
	scanned    int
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
	if !a.streamOnly {
		a.matched = append(a.matched, ev)
	}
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
		streamOnly: ctl.StreamOnly,
		displays:   append([]string(nil), userPaths...),
		filter:     filter,
		ctx:        ctx,
		exclude:    exclude,
		onEvent:    ctl.OnEvent,
		matched:    []Event{},
	}
	tails, errObj := initialTails(files, ctl, acc)
	if errObj != nil {
		return Outcome{ExitCode: exitFor(errObj), Err: errObj}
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
			n, errObj := t.readNew(acc, ctl.Abort)
			if errObj != nil {
				return Outcome{ExitCode: exitFor(errObj), Err: errObj}
			}
			if n > 0 {
				grew = true
			}
			if stopClosed(ctl.Abort) {
				return followOutcome(acc, ExitOK, nil)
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

// 初始阶段校验所有文件再输出。窗口只推进一次，同一状态直接延续至追加阶段。
func initialTails(files []string, ctl FollowCtl, acc *followAcc) (tails []*fileTail, failure *Error) {
	store := NewEventStore(len(files) > 1)
	defer func() {
		if err := store.Close(); err != nil && failure == nil {
			failure = storeError(err)
		}
	}()
	var writeErr *Error
	stage := followAcc{filter: acc.filter, ctx: acc.ctx, streamOnly: true}
	stage.onEvent = func(ev Event, _, _ int) {
		if writeErr == nil {
			writeErr = store.Add(ev)
		}
	}
	for i, path := range files {
		t, err := openTail(path, i, ctl.Input, stage.newWindow(), func(t *fileTail, events []Event) *Error {
			stage.addRaw(events, t.display, t.index, t.win)
			return writeErr
		})
		if err != nil {
			return nil, err
		}
		tails = append(tails, t)
	}
	acc.scanned = stage.scanned
	if err := store.Replay(func(ev Event) error {
		if stopClosed(ctl.Abort) {
			return errOutputStopped
		}
		acc.emit(ev)
		return nil
	}); err != nil && err != errOutputStopped {
		return nil, storeError(err)
	}
	return tails, nil
}

var errOutputStopped = errors.New("输出已停止")

const followChunk = 64 << 10

// readRange 固定本次观察到的范围，下一次轮询从其结尾继续。
// 即使前段记录非法，也要保留整批含 NUL 时二进制错误优先的既有语义。
func (t *fileTail) readRange(f io.Reader, length int64, consume func([]Event) *Error) *Error {
	buf := make([]byte, min(int64(followChunk), length))
	var first *Error
	for length > 0 {
		n, err := io.ReadFull(f, buf[:min(length, int64(len(buf)))])
		if err != nil {
			return &Error{Code: CodeIOError, Message: fmt.Sprintf("读取失败：'%s'：%v", t.path, err)}
		}
		length -= int64(n)
		t.offset += int64(n)
		if bytes.IndexByte(buf[:n], 0) >= 0 {
			return &Error{Code: CodeBinaryFile, Message: fmt.Sprintf("二进制文件（含 NUL）：'%s'", t.path)}
		}
		if first != nil {
			continue
		}
		events, problem := t.ext.Push(string(buf[:n]))
		if err := consume(events); err != nil {
			return err
		}
		if problem != nil {
			first = problem
			if first.Code == CodeInvalidEncoding {
				first.Message = fmt.Sprintf("非法 UTF-8：'%s'", t.path)
			}
		}
	}
	return first
}

func openTail(path string, index int, input Input, win *StreamWindow, consume func(*fileTail, []Event) *Error) (*fileTail, *Error) {
	if strings.TrimSpace(path) == "" {
		return nil, &Error{Code: CodeInvalidInput, Message: "路径为空"}
	}
	info, err := os.Stat(path)
	if err != nil {
		return nil, classifyStat(path, err)
	}
	if info.IsDir() || !info.Mode().IsRegular() {
		return nil, &Error{Code: CodeNotAFile, Message: fmt.Sprintf("不是普通文件：'%s'", path)}
	}
	f, err := os.Open(path)
	if err != nil {
		return nil, classifyStat(path, err)
	}
	defer f.Close()
	opened, err := f.Stat()
	if err != nil {
		return nil, classifyStat(path, err)
	}
	if opened.IsDir() || !opened.Mode().IsRegular() {
		return nil, &Error{Code: CodeNotAFile, Message: fmt.Sprintf("不是普通文件：'%s'", path)}
	}
	t := &fileTail{ext: Extractor{input: input}, path: path, display: path,
		index: index, ident: opened, win: win}
	if err := t.readRange(f, opened.Size(), func(batch []Event) *Error { return consume(t, batch) }); err != nil {
		return nil, err
	}
	return t, nil
}

func (t *fileTail) readNew(acc *followAcc, abort <-chan struct{}) (n int64, errObj *Error) {
	info, err := os.Stat(t.path)
	if err != nil {
		return 0, classifyStat(t.path, err)
	}
	// 同一文件且尺寸未变：不打开。追加（变大）与原文件截断（变小）走下面的读取。
	if t.ident != nil && os.SameFile(t.ident, info) && info.Size() == t.offset {
		return 0, nil
	}
	f, err := os.Open(t.path)
	if err != nil {
		return 0, classifyStat(t.path, err)
	}
	defer f.Close()
	opened, err := f.Stat()
	if err != nil {
		return 0, classifyStat(t.path, err)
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
		return 0, nil
	}
	if _, err := f.Seek(t.offset, io.SeekStart); err != nil {
		return 0, &Error{Code: CodeIOError, Message: fmt.Sprintf("读取失败：'%s'：%v", t.path, err)}
	}
	n = size - t.offset
	// 一次追加也是一个校验批次。大批量临时溢写，不能先发布随后因 NUL 被拒绝的前缀。
	store := NewEventStore(false)
	defer func() {
		if err := store.Close(); err != nil && errObj == nil {
			errObj = storeError(err)
		}
	}()
	errObj = t.readRange(f, n, func(events []Event) *Error {
		for _, ev := range events {
			if err := store.Add(ev); err != nil {
				return err
			}
		}
		return nil
	})
	if errObj != nil && !(t.ext.input.Format == "jsonl" &&
		(errObj.Code == CodeInvalidRecord || errObj.Code == CodeInvalidEncoding)) {
		return 0, errObj
	}
	if err := store.Replay(func(ev Event) error {
		if stopClosed(abort) {
			return errOutputStopped
		}
		acc.addRaw([]Event{ev}, t.display, t.index, t.win)
		return nil
	}); err != nil && err != errOutputStopped {
		return 0, storeError(err)
	}
	return n, errObj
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
		streamOnly: ctl.StreamOnly,
		displays:   []string{"-"},
		matched:    []Event{},
		filter:     filter,
		ctx:        ctx,
		exclude:    exclude,
		onEvent:    ctl.OnEvent,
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
