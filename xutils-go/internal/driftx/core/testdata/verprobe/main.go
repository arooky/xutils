package main

import (
	"fmt"
	"os"
	"time"
)

// 测试夹具：由 driftx 测试 go build 后作为版本探测目标。子进程是 I/O。
func main() {
	if len(os.Args) < 2 {
		os.Exit(2)
	}
	switch os.Args[1] {
	case "-hang":
		time.Sleep(time.Hour)
	case "-fail":
		os.Exit(2)
	case "-stderr":
		fmt.Fprintln(os.Stderr, "stderr-version 9.9.9")
	case "-empty":
		return
	case "--version", "version":
		fmt.Println("fixture 1.2.3")
	default:
		fmt.Fprintf(os.Stderr, "unknown %s\n", os.Args[1])
		os.Exit(2)
	}
}
