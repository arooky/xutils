package core

import (
	"bytes"
	"compress/gzip"
	"context"
	"fmt"
	"io"
	"net/http"
	"net/http/httptest"
	"testing"
	"testing/iotest"
	"time"
)

func TestReadContentWindow(t *testing.T) {
	data := make([]byte, 3*contentWindow+73)
	for i := range data {
		data[i] = byte(i % 251)
	}
	for _, size := range []int{0, 1, 32768, contentWindow - 1, contentWindow, contentWindow + 1, 2 * contentWindow, len(data)} {
		want := data[max(0, size-contentWindow):size]
		// 同时覆盖最后一批数据与 EOF 分开返回、同一次返回。
		for _, r := range []io.Reader{bytes.NewReader(data[:size]), iotest.DataErrReader(bytes.NewReader(data[:size]))} {
			got, err := readContentWindow(r)
			if err != nil || !bytes.Equal(got, want) {
				t.Fatalf("%T 输入 %d 字节，窗口长度 %d，错误 %v", r, size, len(got), err)
			}
		}
	}
}

func TestHTTPResponseReadsAndMatches(t *testing.T) {
	data := bytes.Repeat([]byte{'x'}, 2*contentWindow+32)
	copy(data, "prefix")
	copy(data[len(data)-contentWindow-1:], "ABCD")
	copy(data[2*contentWindow-1:], "就绪.*\r\n")
	for _, tc := range []struct {
		status   int
		contains string
		ok       bool
		message  string
		unread   int
	}{
		{503, "", false, "status 503", len(data)},
		{503, "就绪", false, "status 503", len(data)},
		{200, "", true, "status 200", 0},
		{200, "prefix", false, "missing substring", 0},
		{200, "ABCD", false, "missing substring", 0},
		{200, "BCD", true, "status 200", 0},
		{200, "就绪.*\r\n", true, "status 200", 0},
		{200, "就绪.*\n", false, "missing substring", 0},
	} {
		body := bytes.NewReader(data)
		resp := &http.Response{StatusCode: tc.status, Body: io.NopCloser(body)}
		got := inspectHTTPResponse(resp, tc.contains, nil, "")
		if got.OK != tc.ok || got.Message != tc.message || got.incomplete || body.Len() != tc.unread {
			t.Fatalf("输入 %+v，结果 %+v，未读 %d 字节", tc, got, body.Len())
		}
		if tc.unread > 0 && got.Detail != "status 503 body skipped" {
			t.Fatalf("未读取的正文不应报告长度：%s", got.Detail)
		}
		if tc.contains == "" && tc.ok && got.Detail != fmt.Sprintf("status 200 body %d bytes", len(data)) {
			t.Fatalf("不截留窗口时应报告实际读取量：%s", got.Detail)
		}
	}
}

func TestProbeHTTPGzip(t *testing.T) {
	var compressed bytes.Buffer
	w := gzip.NewWriter(&compressed)
	if _, err := w.Write([]byte("ready")); err != nil {
		t.Fatal(err)
	}
	if err := w.Close(); err != nil {
		t.Fatal(err)
	}
	broken := bytes.Clone(compressed.Bytes())
	broken[len(broken)-1] ^= 1
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Content-Encoding", "gzip")
		if r.URL.Path == "/broken" {
			_, _ = w.Write(broken)
			return
		}
		_, _ = w.Write(compressed.Bytes())
	}))
	defer srv.Close()
	ctx, cancel := context.WithTimeout(t.Context(), 5*time.Second)
	defer cancel()
	if got := probeHTTP(ctx, srv.URL, "ready", nil, false, "", nil); !got.OK {
		t.Fatalf("自动解压后应命中：%+v", got)
	}
	for _, contains := range []string{"", "ready"} {
		got := probeHTTP(ctx, srv.URL+"/broken", contains, nil, false, "", nil)
		if got.OK || !got.incomplete || got.Message != gzip.ErrChecksum.Error() {
			t.Fatalf("损坏的 gzip 不得判定就绪或缺少文本：%+v", got)
		}
	}
}

func TestHTTPStreamingDeadline(t *testing.T) {
	for _, tc := range []struct {
		name, contains string
		headers, once  bool
		exit           int
	}{
		{"no-headers", "", false, true, ExitOK},
		{"status", "", true, true, ExitNotReady},
		{"contains", "ready", true, true, ExitNotReady},
		{"overall", "ready", true, false, ExitTimeout},
	} {
		t.Run(tc.name, func(t *testing.T) {
			done := make(chan struct{})
			srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
				if tc.headers {
					_, _ = io.WriteString(w, "ready")
					w.(http.Flusher).Flush()
				}
				<-r.Context().Done()
				close(done)
			}))
			defer srv.Close()
			out := Wait(t.Context(), Options{
				Kind: KindHTTP, Target: srv.URL, Contains: tc.contains, Invert: true,
				Timeout: 250 * time.Millisecond, Interval: time.Second, Once: tc.once,
			})
			if out.ExitCode != tc.exit || out.Report.Satisfied != (tc.exit == ExitOK) {
				t.Errorf("未收到响应头与读取中断应分别判断：%+v，%+v", out, out.Report)
			}
			select {
			case <-done:
			case <-time.After(2 * time.Second):
				srv.CloseClientConnections()
				t.Fatal("探测结束后流式响应仍未关闭")
			}
		})
	}
}

func BenchmarkHTTPContentWindow(b *testing.B) {
	for _, tc := range []struct {
		name string
		size int
	}{{"small", 512}, {"large", 8*contentWindow + 7}} {
		b.Run(tc.name, func(b *testing.B) {
			data := bytes.Repeat([]byte{'x'}, tc.size)
			want := data[max(0, len(data)-contentWindow):]
			want[0], want[len(want)-1] = 'a', 'b'
			b.SetBytes(int64(len(data)))
			b.ReportAllocs()
			for b.Loop() {
				got, err := readContentWindow(bytes.NewReader(data))
				if err != nil || !bytes.Equal(got, want) {
					b.Fatalf("响应窗口错误，长度 %d，错误 %v", len(got), err)
				}
			}
		})
	}
}
