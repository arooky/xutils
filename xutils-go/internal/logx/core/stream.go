package core

// StreamWindow 是单个流（一个文件或 stdin）在 -f 下的上下文状态机。纯内存，零 I/O。
// 同一事件序列逐条 Push 的输出与对整段调用 SelectContext 的结果相同。
type StreamWindow struct {
	before  int
	after   int
	buf     []Event
	pending int
}

// NewStreamWindow 按已解析的上下文建状态机。未指定方向按 0 计。
func NewStreamWindow(c Context) *StreamWindow {
	return &StreamWindow{before: c.BeforeN(), after: c.AfterN()}
}

// Push 喂入一条事件及其是否直接命中，返回此刻要输出的事件（已写 role，按原顺序）。
func (w *StreamWindow) Push(ev Event, hit bool) []Event {
	if hit {
		out := make([]Event, 0, len(w.buf)+1)
		for _, b := range w.buf {
			b.Role = RoleContext
			out = append(out, b)
		}
		ev.Role = RoleMatch
		out = append(out, ev)
		w.buf = w.buf[:0]
		w.pending = w.after
		return out
	}
	if w.pending > 0 {
		w.pending--
		ev.Role = RoleContext
		return []Event{ev}
	}
	if w.before == 0 {
		return nil
	}
	if len(w.buf) >= w.before {
		// 丢最旧的一条；切片前移后 append 摊还 O(1)，内存上限约 2B。
		w.buf = w.buf[1:]
	}
	w.buf = append(w.buf, ev)
	return nil
}

// Reset 清空前缓冲与 after 剩余计数（轮转、截断时调用）。
func (w *StreamWindow) Reset() {
	w.buf = nil
	w.pending = 0
}
