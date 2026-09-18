// Package udptest 提供本机 UDP 应答桩。网络是 I/O，测试与 smoke 禁止依赖公网。
package udptest

import (
	"net"
	"testing"
)

// ListenEcho 在 bind 上监听并把收到的数据报原样写回。调用方负责 stop。
func ListenEcho(network, bind string) (addr string, stop func(), err error) {
	if network == "" {
		network = "udp4"
	}
	if bind == "" {
		bind = "127.0.0.1:0"
	}
	pc, err := net.ListenPacket(network, bind)
	if err != nil {
		return "", nil, err
	}
	done := make(chan struct{})
	go func() {
		defer close(done)
		buf := make([]byte, 2048)
		for {
			n, from, rerr := pc.ReadFrom(buf)
			if rerr != nil {
				return
			}
			_, _ = pc.WriteTo(buf[:n], from)
		}
	}()
	stop = func() {
		_ = pc.Close()
		<-done
	}
	return pc.LocalAddr().String(), stop, nil
}

// Start 给测试用：启动 IPv4 环回应答桩并在 Cleanup 时关闭。
func Start(tb testing.TB) string {
	tb.Helper()
	return StartOn(tb, "udp4", "127.0.0.1:0")
}

// StartOn 启动指定网络与绑定的应答桩。Listen 失败则 Skip。
func StartOn(tb testing.TB, network, bind string) string {
	tb.Helper()
	addr, stop, err := ListenEcho(network, bind)
	if err != nil {
		tb.Skipf("本机无法监听 UDP %s %s：%v", network, bind, err)
	}
	tb.Cleanup(stop)
	return addr
}
