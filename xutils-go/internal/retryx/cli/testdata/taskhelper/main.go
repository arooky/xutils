package main

import (
	"encoding/json"
	"io"
	"os"
	"os/exec"
	"os/signal"
	"strconv"
	"syscall"
	"time"
)

func main() {
	if marker := os.Getenv("RETRYX_COMPLETION_CANARY"); marker != "" {
		_ = os.WriteFile(marker, []byte("补全不应执行此程序"), 0600)
	}
	if len(os.Args) < 2 {
		return
	}
	switch os.Args[1] {
	case "echo":
		_ = json.NewEncoder(os.Stdout).Encode(os.Args[2:])
	case "stdin":
		_, _ = io.Copy(os.Stdout, os.Stdin)
	case "touch":
		if len(os.Args) > 2 {
			_ = os.WriteFile(os.Args[2], []byte("executed"), 0600)
		}
	case "exit":
		n, _ := strconv.Atoi(os.Args[2])
		os.Exit(n)
	case "worker":
		signal.Ignore(os.Interrupt, syscall.SIGTERM)
		if len(os.Args) > 2 {
			_ = os.WriteFile(os.Args[2], []byte(strconv.Itoa(os.Getpid())), 0600)
		}
		for {
			time.Sleep(time.Second)
		}
	case "tree", "fast-parent", "background":
		ch := make(chan os.Signal, 1)
		if os.Args[1] == "fast-parent" {
			signal.Notify(ch, os.Interrupt, syscall.SIGTERM)
		} else {
			signal.Ignore(os.Interrupt, syscall.SIGTERM)
		}
		exe, _ := os.Executable()
		ready := os.Args[2] + ".worker-ready"
		child := exec.Command(exe, "worker", ready)
		if os.Args[1] != "background" {
			child.Stdout = os.Stdout
			child.Stderr = os.Stderr
		}
		if err := child.Start(); err != nil {
			os.Exit(9)
		}
		deadline := time.Now().Add(5 * time.Second)
		for {
			if _, err := os.Stat(ready); err == nil {
				break
			}
			if time.Now().After(deadline) {
				_ = child.Process.Kill()
				_ = child.Wait()
				os.Exit(7)
			}
			time.Sleep(time.Millisecond)
		}
		raw, _ := json.Marshal([]int{os.Getpid(), child.Process.Pid})
		if err := os.WriteFile(os.Args[2]+".tmp", raw, 0600); err != nil {
			_ = child.Process.Kill()
			_ = child.Wait()
			os.Exit(8)
		}
		if err := os.Rename(os.Args[2]+".tmp", os.Args[2]); err != nil {
			_ = child.Process.Kill()
			_ = child.Wait()
			os.Exit(8)
		}
		if os.Args[1] == "background" {
			return
		}
		if os.Args[1] == "fast-parent" {
			<-ch
			return
		}
		signal.Ignore(os.Interrupt, syscall.SIGTERM)
		for {
			time.Sleep(time.Second)
		}
	}
}
