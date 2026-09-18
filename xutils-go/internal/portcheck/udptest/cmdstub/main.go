// portcheck UDP 应答桩：在 127.0.0.1 随机端口回射数据报。stdout 一行 host:port，收到 SIGINT 后退出。
package main

import (
	"fmt"
	"os"
	"os/signal"

	"github.com/xutils/xutils-go/internal/portcheck/udptest"
)

func main() {
	addr, stop, err := udptest.ListenEcho("udp4", "127.0.0.1:0")
	if err != nil {
		fmt.Fprintf(os.Stderr, "portcheck-udp-stub: %v\n", err)
		os.Exit(1)
	}
	defer stop()
	fmt.Println(addr)
	_ = os.Stdout.Sync()
	ch := make(chan os.Signal, 1)
	signal.Notify(ch, os.Interrupt)
	<-ch
}
