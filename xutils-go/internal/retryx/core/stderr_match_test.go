package core

import (
	"bytes"
	"regexp"
	"sync/atomic"
	"testing"
)

func matchStderr(t *testing.T, re string, data []byte) bool {
	t.Helper()
	compiled := regexp.MustCompile(re)
	var matched atomic.Bool
	consumeStderrMatch(bytes.NewReader(data), compiled, &matched)
	return matched.Load()
}

func TestStderrMatch_LFCRLFAndNoNewline(t *testing.T) {
	if !matchStderr(t, `limited$`, []byte("rate limited\n")) {
		t.Fatal("LF 行应匹配")
	}
	if !matchStderr(t, `limited$`, []byte("rate limited\r\n")) {
		t.Fatal("CRLF 应先去掉行尾 CR 再匹配")
	}
	if !matchStderr(t, `limited$`, []byte("rate limited")) {
		t.Fatal("末尾无换行仍应匹配")
	}
	if !matchStderr(t, `limited$`, []byte("rate limited\r")) {
		t.Fatal("末尾只有 CR 时也应先去掉再匹配")
	}
}

func TestStderrMatch_ExactLimit(t *testing.T) {
	line := bytes.Repeat([]byte{'a'}, maxStderrMatchLine)
	if !matchStderr(t, `^a+$`, append(append([]byte(nil), line...), '\n')) {
		t.Fatal("恰好 1 MiB 且以 LF 结束的行应匹配")
	}
	if !matchStderr(t, `^a+$`, line) {
		t.Fatal("恰好 1 MiB 且末尾无换行应匹配")
	}
	withCR := append(append([]byte(nil), line...), '\r', '\n')
	if !matchStderr(t, `^a+$`, withCR) {
		t.Fatal("1 MiB 内容加 CRLF 应匹配")
	}
}

func TestStderrMatch_OverlongSkippedThenNextLine(t *testing.T) {
	over := bytes.Repeat([]byte{'x'}, maxStderrMatchLine+10)
	if matchStderr(t, `x`, over) {
		t.Fatal("超长且无换行不应匹配")
	}
	overLine := append(append([]byte(nil), over...), '\n')
	if matchStderr(t, `^x+$`, overLine) {
		t.Fatal("超长完整行不应匹配")
	}

	var buf bytes.Buffer
	buf.Write(over)
	buf.WriteString("\n")
	buf.WriteString("noise\n")
	buf.WriteString("ok\n")
	if !matchStderr(t, `^ok$`, buf.Bytes()) {
		t.Fatal("丢弃超长行缓存后，后续正常行应继续匹配")
	}
	if matchStderr(t, `^x+$`, buf.Bytes()) {
		t.Fatal("超长行不应与后续行拼在一起再匹配")
	}

	onePast := bytes.Repeat([]byte{'a'}, maxStderrMatchLine+1)
	onePast = append(onePast, '\n')
	if matchStderr(t, `^a+$`, onePast) {
		t.Fatal("超过 1 MiB 一字节的行不应匹配")
	}
}
