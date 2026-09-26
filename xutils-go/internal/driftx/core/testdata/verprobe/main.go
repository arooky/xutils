package main

import (
	"fmt"
	"os"
	"strconv"
	"time"
)

// 测试夹具：由 driftx 测试 go build 后作为版本探测目标。子进程是 I/O。
func main() {
	if len(os.Args) < 2 {
		os.Exit(2)
	}
	switch os.Args[1] {
	case "-hang":
		if len(os.Args) >= 3 {
			_ = os.WriteFile(os.Args[2], []byte(strconv.Itoa(os.Getpid())), 0o644)
		}
		time.Sleep(time.Hour)
	case "-fail":
		os.Exit(2)
	case "-stderr":
		fmt.Fprintln(os.Stderr, "stderr-version 9.9.9")
	case "-empty":
		return
	case "-touch":
		if len(os.Args) < 3 {
			os.Exit(2)
		}
		if err := os.WriteFile(os.Args[2], []byte("ran"), 0o644); err != nil {
			fmt.Fprintln(os.Stderr, err)
			os.Exit(1)
		}
	case "-flood":
		fmt.Println("fixture 1.2.3")
		chunk := make([]byte, 4096)
		for i := range chunk {
			chunk[i] = 'x'
		}
		for i := 0; i < 512; i++ {
			if _, err := os.Stdout.Write(chunk); err != nil {
				return
			}
		}
	case "--version", "version":
		fmt.Println("fixture 1.2.3")
	default:
		fmt.Fprintf(os.Stderr, "unknown %s\n", os.Args[1])
		os.Exit(2)
	}
}
