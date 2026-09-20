package core

import (
	"context"
	"fmt"
	"time"
)

func lookupRepeat(ctx context.Context, opts Options, report *LookupReport, now func() time.Time, start time.Time, types []string) Outcome {
	n := opts.Repeat
	attempts := make([]Attempt, 0, n)
	var firstChain []string
	anyTimeout := false
	anyFailed := false
	interrupted := false

	repeatOpts := opts
	repeatOpts.Compare = false
	repeatOpts.Repeat = 0

	for i := 0; i < n; i++ {
		recs, chain, code, exit := lookupChannel(ctx, repeatOpts, types)
		if recs == nil {
			recs = []Record{}
		} else {
			recs = append([]Record(nil), recs...)
		}
		attempts = append(attempts, Attempt{Records: recs})
		if i == 0 {
			firstChain = chain
			report.Records = recs
		}
		if exit == ExitInterrupted {
			interrupted = true
			break
		}
		if exit == ExitTimeout {
			anyTimeout = true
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
	report.Attempts = attempts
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

	match := true
	for i := 1; i < len(attempts); i++ {
		if !RecordsEqual(attempts[0].Records, attempts[i].Records) {
			match = false
			break
		}
	}
	report.Match = &match
	if match {
		return Outcome{Report: report, ExitCode: ExitOK}
	}
	return finish(CodeMismatch, ExitNo, fmt.Sprintf("%s: repeated RDATA differ", opts.Name))
}
