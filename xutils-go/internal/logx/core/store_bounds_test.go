package core

import (
	"fmt"
	"os"
	"reflect"
	"strings"
	"testing"
)

func TestThousandsOfRunsHaveLogarithmicIndexAndBoundedOpenFiles(t *testing.T) {
	for _, sorted := range []bool{false, true} {
		t.Run(fmt.Sprintf("sorted=%v", sorted), func(t *testing.T) {
			s := NewEventStore(sorted)
			s.budget = 1
			s.tempRoot = t.TempDir()
			defer s.Close()
			const count = 4097 // 跨32和1024两次进位，不能只测一个归并批次。
			want := make([]Event, 0, count)
			for i := 0; i < count; i++ {
				// 键完全相同而内容各不相同，检验跨层真正稳定性，不能依赖唯一行号。
				ev := Event{Path: "same", Line: 1, Message: fmt.Sprintf("row-%04d", i), Raw: "中"}
				want = append(want, ev)
				if err := s.Add(ev); err != nil {
					t.Fatal(err)
				}
				if sorted {
					for _, level := range s.levels {
						if len(level) >= mergeFanIn {
							t.Fatal("扫描返回时层中不得滞留32段")
						}
					}
					if s.openFiles != 0 {
						t.Fatal("扫描返回后归并句柄未关闭")
					}
				} else if len(s.runs) != 1 || s.serial != 1 || s.openFiles != 1 {
					t.Fatalf("单文件必须保持一个连续spool：refs=%d files=%d handles=%d", len(s.runs), s.serial, s.openFiles)
				}
				if i > 0 && i%257 == 0 {
					entries, err := os.ReadDir(s.dir)
					if err != nil {
						t.Fatal(err)
					}
					bound := 1
					if sorted {
						bound = (mergeFanIn - 1) * len(s.levels)
					}
					if len(entries) > bound {
						t.Fatalf("磁盘仍保留全部历史段：%d > %d", len(entries), bound)
					}
				}
			}
			if err := s.Prepare(); err != nil {
				t.Fatal(err)
			}
			if s.openFiles != 0 {
				t.Fatal("Prepare后句柄未关闭")
			}
			got := []Event{}
			if err := s.Replay(func(ev Event) error { got = append(got, ev); return nil }); err != nil {
				t.Fatal(err)
			}
			if !reflect.DeepEqual(want, got) {
				t.Fatal("跨层或顺序spool改变了相同键的原序/字段")
			}
			if sorted && (s.peakRunRefs > 94 || s.peakOpenFiles > mergeFanIn+1) {
				t.Fatalf("索引/句柄越界：refs=%d handles=%d", s.peakRunRefs, s.peakOpenFiles)
			}
			if !sorted && (s.peakRunRefs != 1 || s.peakOpenFiles != 1) {
				t.Fatal("单文件资源未保持常数")
			}
			if s.openFiles != 0 {
				t.Fatal("回放后句柄未关闭")
			}
			t.Logf("原始段=%d，sorted=%v，最大索引引用=%d，最大同时打开文件=%d，累计创建文件=%d", s.flushedChunks, sorted, s.peakRunRefs, s.peakOpenFiles, s.serial)
			dir := s.dir
			if err := s.Close(); err != nil {
				t.Fatal(err)
			}
			if _, err := os.Stat(dir); !os.IsNotExist(err) {
				t.Fatal("私有临时目录未清理")
			}
		})
	}
}

func TestOnlineMergeFailureClosesEveryHandleAndCleansOwnedDirectory(t *testing.T) {
	s := NewEventStore(true)
	s.budget = 1
	s.tempRoot = t.TempDir()
	defer s.Close()
	for i := 0; i < mergeFanIn-1; i++ {
		if err := s.Add(Event{Line: i, Message: "ok"}); err != nil {
			t.Fatal(err)
		}
	}
	// 损坏已关闭的一段；第32段在Add期间立即归并，必须立即报错而非等EOF。
	if err := os.WriteFile(s.levels[0][0].path, []byte("bad gob"), 0600); err != nil {
		t.Fatal(err)
	}
	if err := s.Add(Event{Line: 99}); err == nil || err.Code != CodeIOError {
		t.Fatalf("在线归并失败未传播：%v", err)
	}
	if s.openFiles != 0 {
		t.Fatalf("在线归并失败后泄漏句柄：%d", s.openFiles)
	}
	dir := s.dir
	if err := s.Close(); err != nil {
		t.Fatal(err)
	}
	if _, err := os.Stat(dir); !os.IsNotExist(err) {
		t.Fatal("失败后残留私有目录")
	}
}

func TestSequentialSpoolWriteFailureClosesHandleAndCleansDirectory(t *testing.T) {
	s := NewEventStore(false)
	s.budget = 1
	s.tempRoot = t.TempDir()
	defer s.Close()
	if err := s.Add(Event{Message: "first"}); err != nil {
		t.Fatal(err)
	}
	// 实际关闭本任务文件使后续Flush失败，保留生产Close的最后关闭与回收路径。
	if err := s.streamFile.Close(); err != nil {
		t.Fatal(err)
	}
	if err := s.Add(Event{Message: strings.Repeat("x", 100000)}); err == nil || err.Code != CodeIOError {
		t.Fatalf("写失败被吞掉：%v", err)
	}
	dir := s.dir
	if err := s.Close(); err == nil {
		t.Fatal("重复关闭的真实错误应保留")
	}
	if s.openFiles != 0 {
		t.Fatal("失败回收后仍记为打开")
	}
	if _, err := os.Stat(dir); !os.IsNotExist(err) {
		t.Fatal("关闭错误不得阻止清理私有目录")
	}
}
