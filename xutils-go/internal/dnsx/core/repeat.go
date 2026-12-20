package core

import (
	"context"
	"fmt"
	"time"
)

func lookupRepeat(ctx context.Context, opts Options, report *LookupReport, now func() time.Time, start time.Time, types []string) Outcome {
	n := opts.Repeat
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

	for i := 0; i < n; i++ {
		recs, chain, code, exit := lookupChannel(ctx, repeatOpts, types)
		// 空集合和查找失败都输出 []，避免复制空切片时变成 nil。超时历史仍保留 null。
		if code == CodeNoRecords || code == CodeNotFound || code == CodeLookupFailed {
			recs = []Record{}
		} else {
			recs = append([]Record(nil), recs...)
		}
		if err := report.appendAttempt(opts.historyContext, Attempt{Records: recs}); err != nil {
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
		if exit == ExitInterrupted {
			interrupted = true
			break
		}
		if exit == ExitTimeout {
			anyTimeout = true
			if ctx.Err() == context.DeadlineExceeded {
				if err := report.appendEmptyAttempts(opts.historyContext, n-i-1); err != nil {
					_ = report.CloseHistory()
					return Outcome{Err: &Error{Code: CodeIOError, Message: "无法保存超时历史：" + err.Error()}, ExitCode: ExitNo}
				}
				break
			}
			continue
		}
		if code == CodeLookupFailed {
			anyFailed = true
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
