//go:build unix

// 仅供 Unix 测试启动。向自己发送 SIGTERM，用来观察 RealRunner 拿到的 ExitCode。
package main

import (
	"os"
	"syscall"
	"time"
)

func main() {
	p, err := os.FindProcess(os.Getpid())
	if err != nil {
		os.Stderr.WriteString(err.Error())
		os.Exit(98)
	}
	if err := p.Signal(syscall.SIGTERM); err != nil {
		os.Stderr.WriteString(err.Error())
		os.Exit(98)
	}
	time.Sleep(5 * time.Second)
	os.Exit(97)
}
