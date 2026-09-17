package core

import (
	"strings"
	"testing"
	"time"
)

const sampleLog = "" +
	"2026-07-27T17:10:00+08:00 INFO started\n" +
	"2026-07-27T17:25:00+08:00 DEBUG connecting to db\n" +
	"2026-07-27T17:30:15.291+08:00 [ERROR] connection refused\n" +
	"    at Worker.Run line 42\n" +
	"2026-07-27T17:35:00+08:00 WARN retrying\n" +
	"2026-07-27T17:45:00+08:00 INFO 完成\n"

func TestExtractSample(t *testing.T) {
	ev := Extract(sampleLog)
	if len(ev) != 6 {
		t.Fatalf("scanned=%d 期望 6 %#v", len(ev), ev)
	}
	if ev[0].Level != LevelInfo || ev[0].Message != "started" || ev[0].Line != 1 {
		t.Fatalf("ev0=%+v", ev[0])
	}
	if ev[2].Level != LevelError || ev[2].Message != "connection refused" || ev[2].Line != 3 {
		t.Fatalf("ev2=%+v", ev[2])
	}
	if ev[3].Level != LevelError || ev[3].Line != 4 || !strings.Contains(ev[3].Message, "Worker.Run") {
		t.Fatalf("续行=%+v", ev[3])
	}
	if ev[3].Timestamp == nil || ev[2].Timestamp == nil || *ev[3].Timestamp != *ev[2].Timestamp {
		t.Fatalf("续行应继承时间戳：%v %v", ev[3].Timestamp, ev[2].Timestamp)
	}
	if ev[5].Message != "完成" {
		t.Fatalf("中文消息=%q", ev[5].Message)
	}
}

func TestExtractCRLFSameAsLF(t *testing.T) {
	lf := Extract(sampleLog)
	crlf := Extract(strings.ReplaceAll(sampleLog, "\n", "\r\n"))
	if len(lf) != len(crlf) {
		t.Fatalf("CRLF 事件数 %d != LF %d", len(crlf), len(lf))
	}
	for i := range lf {
		if lf[i].Level != crlf[i].Level || lf[i].Message != crlf[i].Message || lf[i].Line != crlf[i].Line {
			t.Fatalf("第 %d 条不一致 LF=%+v CRLF=%+v", i, lf[i], crlf[i])
		}
	}
}

func TestExtractNaiveTimestampUTC(t *testing.T) {
	ev := Extract("2026-07-27 17:30:15 ERROR boom\n")
	if len(ev) != 1 {
		t.Fatalf("%+v", ev)
	}
	if !ev[0].HasTime {
		t.Fatal("应解析时间戳")
	}
	want := time.Date(2026, 7, 27, 17, 30, 15, 0, time.UTC)
	if !ev[0].Instant.Equal(want) {
		t.Fatalf("无时区应按 UTC：got %s", ev[0].Instant)
	}
	if ev[0].Level != LevelError || ev[0].Message != "boom" {
		t.Fatalf("%+v", ev[0])
	}
}

func TestExtractSlashDateAndWarningAlias(t *testing.T) {
	ev := Extract("2026/07/27 17:30:15 [WARNING] disk\n")
	if len(ev) != 1 || ev[0].Level != LevelWarn || ev[0].Message != "disk" {
		t.Fatalf("%+v", ev)
	}
}

func TestExtractLevelWithoutTimestamp(t *testing.T) {
	ev := Extract("ERROR naked\n")
	if len(ev) != 1 || ev[0].HasTime || ev[0].Level != LevelError || ev[0].Message != "naked" {
		t.Fatalf("%+v", ev)
	}
}

func TestExtractEmptyAndBlankLines(t *testing.T) {
	if ev := Extract(""); len(ev) != 0 {
		t.Fatalf("%+v", ev)
	}
	ev := Extract("INFO a\n\nINFO b\n")
	if len(ev) != 2 || ev[0].Line != 1 || ev[1].Line != 3 {
		t.Fatalf("空行应占行号：%+v", ev)
	}
}

func TestExtractBOM(t *testing.T) {
	ev := Extract("\ufeffINFO hello\n")
	if len(ev) != 1 || ev[0].Level != LevelInfo || ev[0].Message != "hello" {
		t.Fatalf("%+v", ev)
	}
}

func TestCanonicalLevel(t *testing.T) {
	c, r, err := CanonicalLevel("WARNING")
	if err != nil || c != LevelWarn || r != 3 {
		t.Fatalf("%s %d %v", c, r, err)
	}
	if _, _, err := CanonicalLevel("nope"); err == nil {
		t.Fatal("期望非法级别")
	}
}
