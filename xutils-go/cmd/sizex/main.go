// sizex 的薄入口（对应设计文档 §7.2 的 cmd/sizex/main.go）。
//
// 只做三件事：调用 internal/cli 装配与解析、调度、按退出码 os.Exit。
// 不含任何业务逻辑（算法在 core，渲染在 output，编排在 cli）。
//
// Go 与 C# 做法不同处（文档 §7.2 素材）：C# 的 Program.cs 装配 System.CommandLine 命令树、
// 靠 catch 异常转退出码；Go 的 main 直接 os.Exit(cli.Run(...))，退出码由 Run 以 int 返回。
package main

import (
	"context"
	"io"
	"os"
	"os/signal"
	"slices"
	"syscall"

	"github.com/xutils/xutils-go/internal/cli"
)

func main() {
	os.Exit(run(os.Args[1:]))
}

func run(args []string) int {
	if !slices.Contains(args, "-") {
		return cli.Run(args, os.Stdout, os.Stderr, os.Stdin, cli.StdoutIsTTY())
	}
	// 清单模式需收口临时文件；断管交给写入错误路径，中断时唤醒阻塞中的 stdin。
	signal.Ignore(syscall.SIGPIPE)
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	r, w := io.Pipe()
	defer r.Close()
	unblock := context.AfterFunc(ctx, func() { _ = r.CloseWithError(ctx.Err()) })
	defer unblock()
	in := &interruptibleInput{reader: r, writer: w, source: os.Stdin}
	return cli.RunContext(ctx, args, os.Stdout, os.Stderr, in, cli.StdoutIsTTY())
}

// 参数检查结束后才在首次 Read 时启动。部分系统上的阻塞读取不能由 Close 唤醒，
// 中断时主流程从管道返回并清理暂存目录，底层阻塞的读取随进程退出结束。
type interruptibleInput struct {
	reader *io.PipeReader
	writer *io.PipeWriter
	source io.Reader
}

func (in *interruptibleInput) Read(buf []byte) (int, error) {
	if in.writer != nil {
		w := in.writer
		in.writer = nil
		go func() {
			_, err := io.Copy(w, in.source)
			_ = w.CloseWithError(err)
		}()
	}
	return in.reader.Read(buf)
}
