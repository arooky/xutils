// sizex 的薄入口（对应设计文档 §7.2 的 cmd/sizex/main.go）。
//
// 只做三件事：调用 internal/cli 装配与解析、调度、按退出码 os.Exit。
// 不含任何业务逻辑（算法在 core，渲染在 output，编排在 cli）。
//
// Go 与 C# 做法不同处（文档 §7.2 素材）：C# 的 Program.cs 装配 System.CommandLine 命令树、
// 靠 catch 异常转退出码；Go 的 main 直接 os.Exit(cli.Run(...))，退出码由 Run 以 int 返回。
package main

import (
	"os"

	"github.com/xutils/xutils-go/internal/cli"
)

func main() {
	os.Exit(cli.Run(os.Args[1:], os.Stdout, os.Stderr, os.Stdin, cli.StdoutIsTTY()))
}
