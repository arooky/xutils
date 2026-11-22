// argsink 是 exitx 测试用的合成子进程：只回显参数或写出固定字节，不执行调用方传入的文本。
package main

import (
	"encoding/json"
	"fmt"
	"io"
	"os"
	"strconv"
)

const floodN = 256 * 1024

type dump struct {
	Argv0 string   `json:"argv0"`
	Args  []string `json:"args"`
}

func main() {
	if len(os.Args) < 2 {
		fmt.Fprintln(os.Stderr, "argsink: 需要 dump、flood 或 exit")
		os.Exit(2)
	}
	switch os.Args[1] {
	case "stdin":
		if _, err := io.Copy(os.Stdout, os.Stdin); err != nil {
			os.Exit(2)
		}
	case "dump":
		writeDump(os.Args[2:])
	case "flood":
		code := 0
		if len(os.Args) > 2 {
			n, err := strconv.Atoi(os.Args[2])
			if err != nil {
				fmt.Fprintln(os.Stderr, "argsink: flood 退出码不是十进制")
				os.Exit(2)
			}
			code = n
		}
		writeFlood(code)
	case "exit":
		if len(os.Args) != 3 {
			fmt.Fprintln(os.Stderr, "argsink: exit 需要一个十进制码")
			os.Exit(2)
		}
		n, err := strconv.Atoi(os.Args[2])
		if err != nil {
			fmt.Fprintln(os.Stderr, "argsink: exit 退出码不是十进制")
			os.Exit(2)
		}
		os.Exit(n)
	default:
		fmt.Fprintln(os.Stderr, "argsink: 未知动作")
		os.Exit(2)
	}
}

func writeDump(args []string) {
	payload := dump{Argv0: os.Args[0], Args: args}
	fmt.Fprint(os.Stdout, "STDOUT:")
	enc := json.NewEncoder(os.Stdout)
	enc.SetEscapeHTML(false)
	if err := enc.Encode(payload); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(2)
	}
	fmt.Fprint(os.Stderr, "STDERR:")
	enc = json.NewEncoder(os.Stderr)
	enc.SetEscapeHTML(false)
	if err := enc.Encode(payload); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(2)
	}
}

func writeFlood(code int) {
	chunk := make([]byte, 32*1024)
	for i := range chunk {
		chunk[i] = 'S'
	}
	left := floodN
	for left > 0 {
		n := len(chunk)
		if n > left {
			n = left
		}
		if _, err := os.Stdout.Write(chunk[:n]); err != nil {
			os.Exit(2)
		}
		left -= n
	}
	if _, err := os.Stdout.WriteString("\nMARKER-STDOUT\n"); err != nil {
		os.Exit(2)
	}
	for i := range chunk {
		chunk[i] = 'E'
	}
	left = floodN
	for left > 0 {
		n := len(chunk)
		if n > left {
			n = left
		}
		if _, err := os.Stderr.Write(chunk[:n]); err != nil {
			os.Exit(2)
		}
		left -= n
	}
	if _, err := os.Stderr.WriteString("\nMARKER-STDERR\n"); err != nil {
		os.Exit(2)
	}
	os.Exit(code)
}
