// portcheck 薄入口：调用 internal/portcheck/cli，按退出码 os.Exit。不含业务逻辑。
package main

import (
	"os"

	"github.com/xutils/xutils-go/internal/portcheck/cli"
)

func main() {
	os.Exit(cli.Run(os.Args[1:], os.Stdout, os.Stderr, cli.StderrIsTTY()))
}
