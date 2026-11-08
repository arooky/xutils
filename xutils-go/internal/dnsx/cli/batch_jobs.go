package cli

import (
	"context"
	"fmt"
	"io"
	"sync"
	"time"

	"github.com/xutils/xutils-go/internal/dnsx/core"
	"github.com/xutils/xutils-go/internal/dnsx/output"
)

const (
	slotEmpty = iota
	slotDone
	slotDrop
)

type batchSlot struct {
	state   int
	outcome core.Outcome
}

// lockedWriter 把每一次 Write 串起来，保证 -v 诊断以整次写为单位，不会交错半行。
type lockedWriter struct {
	mu sync.Mutex
	w  io.Writer
}

func (l *lockedWriter) Write(p []byte) (int, error) {
	l.mu.Lock()
	defer l.mu.Unlock()
	return l.w.Write(p)
}

// runBatchJobs 最多 jobs 个名字同时 Lookup。输出只推进已完成的连续前缀。
// 调用方已读完并校验全部名字；jobs ≥ 2。
func runBatchJobs(stdout, stderr io.Writer, opts Options, names []string, types []string, timeout time.Duration, server string, jobs int, stderrIsTTY bool, lookups core.Lookups, base context.Context) int {
	color := colorFrom(opts.NoColor, stderrIsTTY)
	quiet := opts.Quiet || opts.JSON
	if base == nil {
		base = context.Background()
	}
	ctx, cancel := context.WithCancel(base)
	defer cancel()

	stderr = &lockedWriter{w: stderr}
	stopPipe := armPipeSignals()
	defer stopPipe()
	stop, taken := armSignals(ctx, cancel, quiet, stderr, color)
	defer stop()

	slots := make([]batchSlot, len(names))
	var mu sync.Mutex
	next := 0
	wrote := false
	agg := core.ExitOK
	var ioFailed bool

	publish := func(i int, done bool, outcome core.Outcome) {
		mu.Lock()
		defer mu.Unlock()
		if slots[i].state != slotEmpty {
			return
		}
		if !done {
			slots[i].state = slotDrop
			return
		}
		slots[i] = batchSlot{state: slotDone, outcome: outcome}
		if ioFailed {
			return
		}
		for next < len(slots) && slots[next].state == slotDone {
			oc := slots[next].outcome
			if werr := emitBatch(stdout, opts, oc, quiet, &wrote); werr != nil {
				fmt.Fprintf(stderr, "dnsx: 输出错误（io_error）：%v\n", werr)
				ioFailed = true
				cancel()
				return
			}
			if !quiet && opts.Verbose >= 2 && oc.Err != nil {
				fmt.Fprintf(stderr, "dnsx: %s\n", oc.Err.Message)
			}
			agg = core.MergeQueryExit(agg, oc.ExitCode)
			next++
		}
	}

	sem := make(chan struct{}, jobs)
	var wg sync.WaitGroup

dispatch:
	for i, name := range names {
		select {
		case <-ctx.Done():
			break dispatch
		case sem <- struct{}{}:
		}
		if ctx.Err() != nil {
			<-sem
			break dispatch
		}
		wg.Add(1)
		go func(i int, name string) {
			defer wg.Done()
			defer func() { <-sem }()
			if ctx.Err() != nil {
				publish(i, false, core.Outcome{})
				return
			}
			if !quiet && opts.Verbose >= 1 {
				output.WriteProgress(stderr, output.FormatLookup(core.LookupKind(types), name, server, timeout), output.KindInfo, color)
			}
			outcome := core.Lookup(ctx, lookupOptions(name, types, timeout, server, 0, opts, lookups))
			if outcome.ExitCode == core.ExitInterrupted || ctx.Err() != nil {
				publish(i, false, core.Outcome{})
				cancel()
				return
			}
			publish(i, true, outcome)
		}(i, name)
	}
	wg.Wait()

	mu.Lock()
	failed := ioFailed
	code := agg
	mu.Unlock()
	if failed {
		return core.ExitNo
	}
	if ctx.Err() != nil {
		return core.ExitCodeForSignal(taken())
	}
	return code
}
