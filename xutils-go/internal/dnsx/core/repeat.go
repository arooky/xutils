package core

import (
	"context"
	"fmt"
	"slices"
	"time"
)

func lookupRepeat(ctx context.Context, opts Options, report *LookupReport, now func() time.Time, start time.Time, types []string) Outcome {
	n := opts.Repeat
	report.RepeatSummary = &RepeatSummary{Requested: n}
	report.Attempts = make([]Attempt, 0, min(n, 16))
	report.history = newRecordStore(opts.historyContext, opts.HistoryMemoryBytes, opts.TemporaryRoot)
	var firstRecords []Record
	match := true
	var firstChain []string
	anyTimeout := false
	anyFailed := false
	interrupted := false

	repeatOpts := opts
	repeatOpts.Compare = false
	repeatOpts.Repeat = 0

	deadline, hasDeadline := ctx.Deadline()
	for i := 0; i < n; i++ {
		// 网络读可能先于取消通知超时。总期限已到时只补历史，不再启动下一轮。
		if err := ctx.Err(); err != nil || hasDeadline && time.Until(deadline) <= 0 {
			if err == context.Canceled {
				interrupted = true
				break
			}
			anyTimeout = true
			if err := report.appendEmptyAttempts(opts.historyContext, n-i); err != nil {
				_ = report.CloseHistory()
				return Outcome{Err: &Error{Code: CodeIOError, Message: "无法保存超时历史：" + err.Error()}, ExitCode: ExitNo}
			}
			break
		}
		recs, chain, code, exit := lookupChannel(ctx, repeatOpts, types)
		if exit == ExitInterrupted {
			interrupted = true
			break
		}
		var status string
		switch code {
		case CodeTimeout:
			status = AttemptTimeout
			anyTimeout = true
		case CodeLookupFailed:
			status = AttemptFailed
			anyFailed = true
		default: // 包含 NODATA 和 NXDOMAIN，均以空集合参加比较。
			status = AttemptCompleted
			report.Completed++
			if len(recs) > 0 {
				report.WithRecords++
			}
		}
		// lookupChannel 已将无记录统一为非 nil 的空切片，复制时保留它。
		recs = slices.Clone(recs)
		if err := report.appendAttempt(opts.historyContext, Attempt{Status: status, Records: recs}); err != nil {
			_ = report.CloseHistory()
			if ctx.Err() == context.Canceled {
				return Outcome{ExitCode: ExitInterrupted}
			}
			return Outcome{Err: &Error{Code: CodeIOError, Message: "无法保存重复查询历史：" + err.Error()}, ExitCode: ExitNo}
		}
		if i == 0 {
			firstRecords = recs
			firstChain = chain
			report.Records = recs
		}
		if i > 0 && !RecordsEqual(firstRecords, recs) {
			match = false
		}
	}

	elapsed := now().Sub(start)
	if elapsed < 0 {
		elapsed = 0
	}
	report.ElapsedMs = DurationMs(elapsed)
	attachCNAME(report, opts, types, firstChain)

	finish := func(code string, exit int, msg string) Outcome {
		out := Outcome{Report: report, ExitCode: exit}
		if code != "" {
			out.Err = &Error{Code: code, Message: msg}
		}
		return out
	}

	if interrupted {
		return Outcome{Report: report, ExitCode: ExitInterrupted}
	}

	matchFalse := false
	if anyTimeout {
		report.Match = &matchFalse
		return finish(CodeTimeout, ExitTimeout, fmt.Sprintf("%s: lookup timeout", opts.Name))
	}
	if anyFailed {
		report.Match = &matchFalse
		return finish(CodeLookupFailed, ExitNo, fmt.Sprintf("%s: lookup failed", opts.Name))
	}

	report.Match = &match
	if match {
		return Outcome{Report: report, ExitCode: ExitOK}
	}
	return finish(CodeMismatch, ExitNo, fmt.Sprintf("%s: repeated RDATA differ", opts.Name))
}
