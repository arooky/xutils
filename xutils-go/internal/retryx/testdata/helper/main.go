package main

import (
	"flag"
	"fmt"
	"os"
	"os/exec"
	"strconv"
	"time"
)

// 测试夹具：由 retryx 测试 go build 到临时目录后作为被重试命令。
func main() {
	exit := flag.Int("exit", 1, "退出码")
	sleep := flag.Duration("sleep", 0, "退出前睡眠")
	stderrMsg := flag.String("stderr", "", "写到 stderr 的一行")
	crlf := flag.Bool("crlf", false, "stderr 使用 CRLF")
	succeedOn := flag.Int("succeed-on", 0, "RETRYX_ATTEMPT 达到该值时改以 0 退出")
	echoArgs := flag.Bool("echo-args", false, "把剩余参数逐行写到 stdout")
	echoEnv := flag.Bool("echo-env", false, "打印 RETRYX_ATTEMPT / RETRYX_MAX_ATTEMPTS")
	hang := flag.Bool("hang", false, "永不退出")
	spawnHang := flag.Bool("spawn-hang", false, "再拉起一个 hang 子进程并等待（进程树测试）")
	pidFile := flag.String("pidfile", "", "把 pid 写入文件（spawn-hang / hang）")
	flag.Parse()

	writePidFile := func(extra int) {
		if *pidFile == "" {
			return
		}
		text := strconv.Itoa(os.Getpid())
		if extra > 0 {
			text += " " + strconv.Itoa(extra)
		}
		_ = os.WriteFile(*pidFile, []byte(text+"\n"), 0o644)
	}

	if *echoArgs {
		for _, a := range flag.Args() {
			fmt.Println(a)
		}
		os.Exit(*exit)
	}
	if *echoEnv {
		fmt.Printf("RETRYX_ATTEMPT=%s\n", os.Getenv("RETRYX_ATTEMPT"))
		fmt.Printf("RETRYX_MAX_ATTEMPTS=%s\n", os.Getenv("RETRYX_MAX_ATTEMPTS"))
		os.Exit(*exit)
	}
	if *succeedOn > 0 {
		att, _ := strconv.Atoi(os.Getenv("RETRYX_ATTEMPT"))
		if att >= *succeedOn {
			os.Exit(0)
		}
	}
	if *stderrMsg != "" {
		nl := "\n"
		if *crlf {
			nl = "\r\n"
		}
		fmt.Fprint(os.Stderr, *stderrMsg+nl)
	}
	if *spawnHang {
		self, err := os.Executable()
		if err != nil {
			fmt.Fprintln(os.Stderr, err)
			os.Exit(1)
		}
		cmd := exec.Command(self, "-hang")
		if err := cmd.Start(); err != nil {
			fmt.Fprintln(os.Stderr, err)
			os.Exit(1)
		}
		writePidFile(cmd.Process.Pid)
		fmt.Printf("parent=%d child=%d\n", os.Getpid(), cmd.Process.Pid)
		_ = cmd.Wait()
		os.Exit(0)
	}
	if *hang {
		writePidFile(0)
		for {
			time.Sleep(time.Hour)
		}
	}
	if *sleep > 0 {
		time.Sleep(*sleep)
	}
	os.Exit(*exit)
}
