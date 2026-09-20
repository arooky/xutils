package core

import (
	"context"
	"fmt"
	"time"
)

// RecordsEqual 比较两条记录切片是否为同一 (type, value) 集合（与展示排序无关）。
func RecordsEqual(a, b []Record) bool {
	type key struct{ t, v string }
	ma := map[key]struct{}{}
	for _, r := range a {
		ma[key{r.Type, r.Value}] = struct{}{}
	}
	mb := map[key]struct{}{}
	for _, r := range b {
		mb[key{r.Type, r.Value}] = struct{}{}
	}
	if len(ma) != len(mb) {
		return false
	}
	for k := range ma {
		if _, ok := mb[k]; !ok {
			return false
		}
	}
	return true
}

func lookupCompare(ctx context.Context, opts Options, report *LookupReport, now func() time.Time, start time.Time, types []string) Outcome {
	sysOpts := opts
	sysOpts.Server = ""
	sysOpts.Compare = false
	sysRecs, _, sysCode, sysExit := lookupChannel(ctx, sysOpts, types)

	srvOpts := opts
	srvOpts.Compare = false
	srvRecs, srvChain, srvCode, srvExit := lookupChannel(ctx, srvOpts, types)

	elapsed := now().Sub(start)
	if elapsed < 0 {
		elapsed = 0
	}
	report.ElapsedMs = DurationMs(elapsed)
	report.Server = opts.Server
	if sysRecs == nil {
		sysRecs = []Record{}
	}
	if srvRecs == nil {
		srvRecs = []Record{}
	}
	sysCopy := sysRecs
	report.System = &sysCopy
	report.Records = srvRecs
	attachCNAME(report, opts, types, srvChain)

	finish := func(code string, exit int, msg string) Outcome {
		out := Outcome{Report: report, ExitCode: exit}
		if code != "" {
			out.Err = &Error{Code: code, Message: msg}
		}
		return out
	}

	if sysExit == ExitInterrupted || srvExit == ExitInterrupted {
		return Outcome{Report: report, ExitCode: ExitInterrupted}
	}

	matchFalse := false
	if sysExit == ExitTimeout || srvExit == ExitTimeout {
		report.Match = &matchFalse
		return finish(CodeTimeout, ExitTimeout, fmt.Sprintf("%s: lookup timeout", opts.Name))
	}

	if sysCode == CodeLookupFailed || srvCode == CodeLookupFailed {
		report.Match = &matchFalse
		return finish(CodeLookupFailed, ExitNo, fmt.Sprintf("%s: lookup failed", opts.Name))
	}

	match := RecordsEqual(sysRecs, srvRecs)
	report.Match = &match
	if match {
		return Outcome{Report: report, ExitCode: ExitOK}
	}
	return finish(CodeMismatch, ExitNo, fmt.Sprintf("%s: system and server RDATA differ", opts.Name))
}

func lookupChannel(ctx context.Context, opts Options, types []string) (recs []Record, chain []string, code string, exit int) {
	var err error
	if opts.Server != "" {
		recs, chain, err = lookupViaServer(ctx, opts, types)
	} else {
		recs, err = lookupRecords(ctx, opts, types)
	}
	if recs == nil {
		recs = []Record{}
	}
	if err != nil {
		code, exit, _ = classifyLookupErr(err)
		return recs, chain, code, exit
	}
	if len(recs) == 0 {
		return recs, chain, CodeNoRecords, ExitNo
	}
	return recs, chain, "", ExitOK
}
