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
func runBatchJobs(stdout, stderr io.Writer, opts Options, names *core.NameStore, types []string, timeout time.Duration, server string, jobs int, stderrIsTTY bool, lookups core.Lookups, base context.Context) int {
	color := colorFrom(opts.NoColor, stderrIsTTY)
	quiet := opts.Quiet || opts.JSON
	ctx, cancel := context.WithCancel(base)
	defer cancel()
	stderr = &lockedWriter{w: stderr}
	// 仅窗口内的jobs个序号可调度；慢首项不会让后续结果无限积压。
	pending := make([]chan core.Outcome, 0, jobs)
	var workers sync.WaitGroup
	agg := core.ExitOK
	wrote := false
	publish := func() error {
		var out core.Outcome
		select {
		case out = <-pending[0]:
		case <-ctx.Done():
			return ctx.Err()
		}
		pending[0] = nil
		pending = pending[1:]
		if out.ExitCode == core.ExitInterrupted || ctx.Err() != nil {
			return context.Canceled
		}
		writeLookupDiagnostic(stderr, opts, out)
		if err := emitBatch(stdout, opts, out, quiet, &wrote); err != nil {
			return err
		}
		if !quiet && opts.Verbose >= 2 && out.Err != nil {
			fmt.Fprintf(stderr, "dnsx: %s\n", out.Err.Message)
		}
		agg = core.MergeQueryExit(agg, out.ExitCode)
		return nil
	}
	err := names.Each(func(name string) error {
		if len(pending) == jobs {
			if err := publish(); err != nil {
				return err
			}
		}
		if ctx.Err() != nil {
			return ctx.Err()
		}
		result := make(chan core.Outcome, 1)
		pending = append(pending, result)
		workers.Add(1)
		go func() {
			defer workers.Done()
			if !quiet && opts.Verbose >= 1 {
				output.WriteProgress(stderr, output.FormatLookup(core.LookupKind(types), name, server, timeout), output.KindInfo, color)
			}
			result <- core.Lookup(ctx, lookupOptions(name, types, timeout, server, 0, opts, lookups))
		}()
		return nil
	})
	for err == nil && len(pending) > 0 {
		err = publish()
	}
	if err != nil {
		cancel()
	}
	workers.Wait()
	if base.Err() != nil {
		return core.ExitInterrupted
	}
	if err != nil {
		markOutputError(stdout)
		fmt.Fprintf(stderr, "dnsx: 输入/输出错误（io_error）：%v\n", err)
		return core.ExitNo
	}
	return agg
}
