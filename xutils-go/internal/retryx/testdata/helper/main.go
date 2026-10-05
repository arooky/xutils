package main

import (
	"flag"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"time"
)

// 测试夹具：由 retryx 测试 go build 到临时目录后作为被重试命令。
func main() {
	exit := flag.Int("exit", 1, "退出码")
	sleep := flag.Duration("sleep", 0, "退出前睡眠")
	stderrMsg := flag.String("stderr", "", "写到 stderr 的一行")
	stderrBytes := flag.Int("stderr-bytes", 0, "自行生成并写入 stderr 的字节数")
	stderrFill := flag.String("stderr-fill", "x", "stderr-bytes 的填充，只取首字节")
	stderrNewline := flag.Bool("stderr-newline", false, "stderr-bytes 之后写换行，结束该行")
	crlf := flag.Bool("crlf", false, "stderr 使用 CRLF")
	succeedOn := flag.Int("succeed-on", 0, "RETRYX_ATTEMPT 达到该值时改以 0 退出")
	echoArgs := flag.Bool("echo-args", false, "把剩余参数逐行写到 stdout")
	echoEnv := flag.Bool("echo-env", false, "打印 RETRYX_ATTEMPT / RETRYX_MAX_ATTEMPTS")
	hang := flag.Bool("hang", false, "永不退出")
	spawnHang := flag.Bool("spawn-hang", false, "再拉起一个 hang 子进程并等待（进程树测试）")
	pidFile := flag.String("pidfile", "", "把 pid 写入文件（spawn-hang / hang）")
	flag.Parse()

	// publishPIDs 在同目录原子改名。调用方只在改名成功后才认为进程树就绪。
	publishPIDs := func(child int) error {
		if *pidFile == "" {
			return nil
		}
		dir := filepath.Dir(*pidFile)
		tmp, err := os.CreateTemp(dir, "pids-*.tmp")
		if err != nil {
			return err
		}
		tmpName := tmp.Name()
		text := strconv.Itoa(os.Getpid())
		if child > 0 {
			text += " " + strconv.Itoa(child)
		}
		if _, err := fmt.Fprintln(tmp, text); err != nil {
			_ = tmp.Close()
			_ = os.Remove(tmpName)
			return err
		}
		if err := tmp.Sync(); err != nil {
			_ = tmp.Close()
			_ = os.Remove(tmpName)
			return err
		}
		if err := tmp.Close(); err != nil {
			_ = os.Remove(tmpName)
			return err
		}
		if err := os.Rename(tmpName, *pidFile); err != nil {
			_ = os.Remove(tmpName)
			return err
		}
		return nil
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
	if *stderrBytes > 0 {
		fill := byte('x')
		if *stderrFill != "" {
			fill = (*stderrFill)[0]
		}
		if err := writeRepeated(os.Stderr, fill, *stderrBytes); err != nil {
			fmt.Fprintf(os.Stderr, "retryx-helper: 写入 stderr 失败：%v\n", err)
			os.Exit(1)
		}
	}
	if *stderrNewline {
		nl := []byte{'\n'}
		if *crlf {
			nl = []byte{'\r', '\n'}
		}
		if _, err := os.Stderr.Write(nl); err != nil {
			fmt.Fprintf(os.Stderr, "retryx-helper: 写入 stderr 失败：%v\n", err)
			os.Exit(1)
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
			fmt.Fprintf(os.Stderr, "retryx-helper: 定位自身失败：%v\n", err)
			os.Exit(1)
		}
		cmd := exec.Command(self, "-hang")
		if err := cmd.Start(); err != nil {
			fmt.Fprintf(os.Stderr, "retryx-helper: 启动孙进程失败：%v\n", err)
			os.Exit(1)
		}
		if err := publishPIDs(cmd.Process.Pid); err != nil {
			_ = cmd.Process.Kill()
			fmt.Fprintf(os.Stderr, "retryx-helper: 写入 pidfile 失败：%v\n", err)
			os.Exit(1)
		}
		fmt.Printf("parent=%d child=%d\n", os.Getpid(), cmd.Process.Pid)
		_ = cmd.Wait()
		os.Exit(0)
	}
	if *hang {
		if err := publishPIDs(0); err != nil {
			fmt.Fprintf(os.Stderr, "retryx-helper: 写入 pidfile 失败：%v\n", err)
			os.Exit(1)
		}
		for {
			time.Sleep(time.Hour)
		}
	}
	if *sleep > 0 {
		time.Sleep(*sleep)
	}
	os.Exit(*exit)
}

// writeRepeated 在夹具进程内生成填充字节，避免把超长 stderr 放进 argv。
func writeRepeated(w io.Writer, fill byte, n int) error {
	buf := make([]byte, 32*1024)
	for i := range buf {
		buf[i] = fill
	}
	left := n
	for left > 0 {
		chunk := buf
		if left < len(chunk) {
			chunk = buf[:left]
		}
		nw, err := w.Write(chunk)
		left -= nw
		if err != nil {
			return err
		}
		if nw == 0 {
			return io.ErrShortWrite
		}
	}
	return nil
}
