// 由独立OS进程测峰值；执行生产Retry和WriteJSON，命令由固定Runner替代以排除spawn成本。
package main

import (
	"context"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"strconv"
	"time"

	"github.com/xutils/xutils-go/internal/retryx/core"
	"github.com/xutils/xutils-go/internal/retryx/output"
)

type runner struct{}

func (runner) LookPath(file string) (string, error) { return file, nil }
func (runner) Run(context.Context, core.RunRequest) core.RunResult {
	return core.RunResult{ExitCode: 7}
}

func run() int {
	if len(os.Args) != 3 {
		fmt.Fprintln(os.Stderr, "用法：resource-probe <记录数> <任务临时根>")
		return 2
	}
	count, err := strconv.Atoi(os.Args[1])
	if err != nil || count < 1 {
		return 2
	}
	started := time.Now()
	outcome := core.Retry(context.Background(), core.Options{MaxAttempts: count, Argv: []string{"synthetic-resource-only"}, Runner: runner{}, Environ: []string{}, TempRoot: os.Args[2], Sleep: func(context.Context, time.Duration, <-chan os.Signal) (os.Signal, error) { return nil, nil }})
	if outcome.Report == nil {
		fmt.Fprintln(os.Stderr, outcome.Err)
		return 1
	}
	report := outcome.Report
	defer report.Close()
	historyDuration := time.Since(started)
	if report.AttemptsUsed != count || !report.HistorySpilled() || len(report.History) != 0 {
		fmt.Fprintln(os.Stderr, "历史记录数量或溢写状态错误")
		return 1
	}
	if err := output.WriteJSON(io.Discard, report, false, outcome.Err); err != nil {
		fmt.Fprintln(os.Stderr, err)
		return 1
	}
	if err := report.Close(); err != nil {
		fmt.Fprintln(os.Stderr, err)
		return 1
	}
	entries, err := os.ReadDir(os.Args[2])
	if err != nil || len(entries) != 0 {
		fmt.Fprintln(os.Stderr, "临时文件未清理", err)
		return 1
	}
	result := map[string]any{"records": count, "used": report.AttemptsUsed, "memory_history_records": len(report.History), "history_ms": float64(historyDuration) / float64(time.Millisecond), "total_ms": float64(time.Since(started)) / float64(time.Millisecond), "private_files_after": len(entries), "production_version": core.Version, "child_runner": "固定假Runner，不启动外部命令；使用生产Retry/WriteJSON完整路径"}
	if err := json.NewEncoder(os.Stdout).Encode(result); err != nil {
		return 1
	}
	return 0
}

func main() { os.Exit(run()) }
