// dnsx 测试桩：在 127.0.0.1 随机 UDP 端口应答 dnsx-stub.test。stdout 一行 host:port，收到 SIGINT 后退出。
package main

import (
	"fmt"
	"os"
	"os/signal"

	"github.com/xutils/xutils-go/internal/dnsx/dnstest"
)

func main() {
	addr, stop, err := dnstest.Listen(dnstest.Handler)
	if err != nil {
		fmt.Fprintf(os.Stderr, "dnsx-stub: %v\n", err)
		os.Exit(1)
	}
	defer stop()
	fmt.Println(addr)
	_ = os.Stdout.Sync()
	ch := make(chan os.Signal, 1)
	signal.Notify(ch, os.Interrupt)
	<-ch
}
