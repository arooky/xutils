package dnstest

import (
	"errors"
	"net"
	"testing"
)

func TestDualProtocolOccupiedUDPReselectsAndCloses(t *testing.T) {
	first, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { first.Close() })
	occupied, err := net.ListenPacket("udp", first.Addr().String())
	if err != nil {
		t.Fatal(err)
	}
	defer occupied.Close()
	used := false
	ln, pc, err := listenBothSockets(func(network, address string) (net.Listener, error) {
		if !used {
			used = true
			return first, nil
		}
		return net.Listen(network, address)
	}, net.ListenPacket)
	if err != nil {
		t.Fatal(err)
	}
	defer ln.Close()
	defer pc.Close()
	if ln.Addr().String() != pc.LocalAddr().String() || ln.Addr().String() == occupied.LocalAddr().String() {
		t.Fatal("应取得新的同端口双协议监听")
	}
	if err := first.Close(); !errors.Is(err, net.ErrClosed) {
		t.Fatal("冲突候选TCP监听必须关闭", err)
	}
}

func TestDualProtocolListenerFailureIsNotSkipped(t *testing.T) {
	want := errors.New("合成监听失败")
	_, _, err := listenBothSockets(func(string, string) (net.Listener, error) { return nil, want }, net.ListenPacket)
	if !errors.Is(err, want) {
		t.Fatal("无法监听必须原样失败，不能吞错或skip", err)
	}
}
