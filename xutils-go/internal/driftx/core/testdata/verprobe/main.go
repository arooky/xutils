package main

import (
	"fmt"
	"os"
	"strconv"
	"strings"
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
	case "-assert-clean":
		allow := map[string]struct{}{
			"DRIFTX_FIXTURE": {},
			"PATH":           {},
			"PATHEXT":        {},
			"SYSTEMROOT":     {},
			"WINDIR":         {},
			"SYSTEMDRIVE":    {},
		}
		for _, kv := range os.Environ() {
			k, _, _ := strings.Cut(kv, "=")
			up := strings.ToUpper(k)
			switch up {
			case "HOME", "USERPROFILE", "USER", "USERNAME", "TEMP", "TMP":
				fmt.Fprintf(os.Stderr, "leaked %s\n", k)
				os.Exit(3)
			}
			if _, ok := allow[up]; !ok {
				fmt.Fprintf(os.Stderr, "unexpected %s\n", k)
				os.Exit(4)
			}
		}
		fmt.Println("clean")
	case "--version", "version":
		fmt.Println("fixture 1.2.3")
	default:
		fmt.Fprintf(os.Stderr, "unknown %s\n", os.Args[1])
		os.Exit(2)
	}
}
