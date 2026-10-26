package core

import (
	"errors"
	"strconv"
	"strings"
)

const (
	// ContextAfter / ContextBefore / ContextBoth 是 argv 里一次上下文赋值的方向。
	ContextAfter  = "after"
	ContextBefore = "before"
	ContextBoth   = "both"

	RoleMatch   = "match"
	RoleContext = "context"
)

// ContextOp 按 argv 顺序记录一次 -A/-B/-C。Raw 原样保留，校验在 ResolveContext。
type ContextOp struct {
	Kind string
	Raw  string
}

// Context 是静态扫描的前后事件窗口。nil 表示该方向未指定，与显式 0 区分。
type Context struct {
	Before *int
	After  *int
}

// Enabled 报告是否出现过任一上下文 flag（含显式 0）。
func (c Context) Enabled() bool {
	return c.Before != nil || c.After != nil
}

// BeforeN 未指定时按 0 计窗口，不因此变成“已指定”。
func (c Context) BeforeN() int {
	if c.Before == nil {
		return 0
	}
	return *c.Before
}

// AfterN 未指定时按 0 计窗口，不因此变成“已指定”。
func (c Context) AfterN() int {
	if c.After == nil {
		return 0
	}
	return *c.After
}

// Stamp 仅把已指定方向写入报告。显式 0 会留下指针，omitempty 仍输出 0。
func (c Context) Stamp(r *LogReport) {
	if r == nil {
		return
	}
	if c.Before != nil {
		v := *c.Before
		r.BeforeContext = &v
	}
	if c.After != nil {
		v := *c.After
		r.AfterContext = &v
	}
}

// ParseContextCount 解析一个上下文 flag 的取值。空、负数、非整数、溢出均为 invalid_input。
// 十进制，允许前导正号；前导减号（含 -0）视为负数。不 Trim。
func ParseContextCount(flag, raw string) (int, *Error) {
	if raw == "" {
		return 0, &Error{Code: CodeInvalidInput, Message: flag + " 不能为空"}
	}
	if strings.HasPrefix(raw, "-") {
		return 0, &Error{Code: CodeInvalidInput, Message: flag + " 必须是非负整数"}
	}
	n, err := strconv.ParseInt(raw, 10, 0)
	if err != nil {
		var ne *strconv.NumError
		if errors.As(err, &ne) && ne.Err == strconv.ErrRange {
			return 0, &Error{Code: CodeInvalidInput, Message: flag + " 超出整数范围"}
		}
		return 0, &Error{Code: CodeInvalidInput, Message: flag + " 必须是非负整数"}
	}
	if n < 0 {
		return 0, &Error{Code: CodeInvalidInput, Message: flag + " 必须是非负整数"}
	}
	return int(n), nil
}

func contextFlagName(kind string) (string, *Error) {
	switch kind {
	case ContextAfter:
		return "--after-context", nil
	case ContextBefore:
		return "--before-context", nil
	case ContextBoth:
		return "--context", nil
	default:
		return "", &Error{Code: CodeInvalidInput, Message: "未知的上下文选项"}
	}
}

// ResolveContext 按 argv 顺序应用赋值，后写覆盖同方向旧值。-C 同时写两个方向。
func ResolveContext(ops []ContextOp) (Context, *Error) {
	var c Context
	for _, op := range ops {
		flag, errObj := contextFlagName(op.Kind)
		if errObj != nil {
			return Context{}, errObj
		}
		n, errObj := ParseContextCount(flag, op.Raw)
		if errObj != nil {
			return Context{}, errObj
		}
		switch op.Kind {
		case ContextAfter:
			v := n
			c.After = &v
		case ContextBefore:
			v := n
			c.Before = &v
		case ContextBoth:
			b, a := n, n
			c.Before = &b
			c.After = &a
		}
	}
	return c, nil
}

// SelectContext 在单个文件已经抽完的事件上取直接命中及其前后窗口。
// 直接命中只由 Filter.Apply 决定。窗口按事件下标，空行不在切片里故不占额度。
// 未启用上下文时原样返回 Apply 的结果，不写 role。调用方不得把多个文件拼进同一次调用。
func SelectContext(events []Event, f Filter, c Context) (chosen []Event, direct int) {
	hits := Apply(events, f)
	direct = len(hits)
	if !c.Enabled() {
		if hits == nil {
			return []Event{}, direct
		}
		return hits, direct
	}
	if direct == 0 {
		return []Event{}, 0
	}
	match := hitMask(events, hits)
	before, after := c.BeforeN(), c.AfterN()
	n := len(events)
	keep := make([]bool, n)
	for i := range events {
		if !match[i] {
			continue
		}
		lo := contextLo(i, before)
		hi := contextHi(i, after, n)
		for j := lo; j <= hi; j++ {
			keep[j] = true
		}
	}
	out := make([]Event, 0, direct)
	for i := range events {
		if !keep[i] {
			continue
		}
		ev := events[i]
		if match[i] {
			ev.Role = RoleMatch
		} else {
			ev.Role = RoleContext
		}
		out = append(out, ev)
	}
	return out, direct
}

// hitMask 用 Apply 的结果回标原始下标。Apply 保序且不改字段，行号在单次抽取内唯一。
func hitMask(events, hits []Event) []bool {
	mask := make([]bool, len(events))
	j := 0
	for i := range events {
		if j >= len(hits) {
			break
		}
		if sameHit(events[i], hits[j]) {
			mask[i] = true
			j++
		}
	}
	return mask
}

func sameHit(a, b Event) bool {
	if a.Line != b.Line || a.Path != b.Path || a.FileIndex != b.FileIndex ||
		a.Message != b.Message || a.Raw != b.Raw || a.Level != b.Level ||
		a.Rank != b.Rank || a.HasTime != b.HasTime {
		return false
	}
	if a.HasTime && !a.Instant.Equal(b.Instant) {
		return false
	}
	as, bs := "", ""
	if a.Timestamp != nil {
		as = *a.Timestamp
	}
	if b.Timestamp != nil {
		bs = *b.Timestamp
	}
	return as == bs
}

func contextLo(i, before int) int {
	if before > i {
		return 0
	}
	return i - before
}

func contextHi(i, after, n int) int {
	if n <= 0 {
		return 0
	}
	last := n - 1
	if i >= last {
		return last
	}
	room := last - i
	if after >= room {
		return last
	}
	return i + after
}
