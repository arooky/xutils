package core

import (
	"bufio"
	"container/heap"
	"encoding/gob"
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"sort"
)

const eventStoreBudget = 4 * 1024 * 1024
const mergeFanIn = 32

type runRef struct {
	path  string
	first uint64 // 原始段顺序；各层最终归并时仍保留相同键的原序。
}

// EventStore 保存选中事件；单文件一个连续spool，多文件32进制在线分层归并。
type EventStore struct {
	sorted                 bool
	budget, bytes          int
	chunk                  []Event
	runs                   []runRef
	levels                 [][]runRef
	dir, tempRoot          string
	serial                 int
	flushedChunks          uint64
	prepared               bool
	firstPath              string
	hasPath, multiplePaths bool

	streamFile    *os.File
	streamWriter  *bufio.Writer
	streamEncoder *gob.Encoder

	// 统计实际打开/关闭的本实例文件和索引峰值，用于资源边界验收，不写用户JSON。
	openFiles, peakOpenFiles, peakRunRefs int
}

func NewEventStore(sorted bool) *EventStore {
	return &EventStore{sorted: sorted, budget: eventStoreBudget}
}
func (s *EventStore) MultiplePaths() bool { return s.multiplePaths }

func (s *EventStore) Add(ev Event) *Error {
	if !s.hasPath {
		s.firstPath, s.hasPath = ev.Path, true
	} else if s.firstPath != ev.Path {
		s.multiplePaths = true
	}
	s.chunk = append(s.chunk, ev)
	// 预算仅为事件工作集；段索引另为O(log32 R)，读取和显式上下文另计。
	s.bytes += 256 + 2*(len(ev.Raw)+len(ev.Message)+len(ev.Path))
	if s.bytes >= s.budget {
		if err := s.flush(); err != nil {
			return storeError(err)
		}
	}
	return nil
}

func storeError(err error) *Error {
	return &Error{Code: CodeIOError, Message: fmt.Sprintf("日志临时存储失败（请检查临时目录权限与可用空间）：%v", err)}
}

func (s *EventStore) opened() {
	s.openFiles++
	if s.openFiles > s.peakOpenFiles {
		s.peakOpenFiles = s.openFiles
	}
}
func (s *EventStore) closeFile(file *os.File) error {
	err := file.Close()
	s.openFiles--
	return err
}
func (s *EventStore) openRun(path string) (*os.File, error) {
	file, err := os.Open(path)
	if err == nil {
		s.opened()
	}
	return file, err
}
func (s *EventStore) observeIndex(extra ...int) {
	n := len(s.runs)
	for _, level := range s.levels {
		n += len(level)
	}
	for _, count := range extra {
		n += count
	}
	if n > s.peakRunRefs {
		s.peakRunRefs = n
	}
}
func (s *EventStore) newRun() (*os.File, error) {
	if s.dir == "" {
		dir, err := os.MkdirTemp(s.tempRoot, "logx-events-*")
		if err != nil {
			return nil, err
		}
		s.dir = dir
	}
	s.serial++
	file, err := os.OpenFile(filepath.Join(s.dir, fmt.Sprintf("run-%08d.gob", s.serial)), os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0600)
	if err == nil {
		s.opened()
	}
	return file, err
}

func encodeEvents(enc *gob.Encoder, events []Event) error {
	for i := range events {
		if err := enc.Encode(&events[i]); err != nil {
			return err
		}
	}
	return nil
}

func (s *EventStore) flush() error {
	if len(s.chunk) == 0 {
		return nil
	}
	if !s.sorted {
		return s.flushSequential()
	}
	sortMatched(s.chunk)
	file, err := s.newRun()
	if err != nil {
		return err
	}
	writer := bufio.NewWriterSize(file, 64*1024)
	err = encodeEvents(gob.NewEncoder(writer), s.chunk)
	if err == nil {
		err = writer.Flush()
	}
	closeErr := s.closeFile(file)
	if err != nil {
		return err
	}
	if closeErr != nil {
		return closeErr
	}
	ref := runRef{file.Name(), s.flushedChunks}
	s.flushedChunks++
	s.chunk = nil
	s.bytes = 0
	// 每层最多31段；第32段立即归并并向更高层进位，不等输入EOF。
	for level := 0; ; level++ {
		if level == len(s.levels) {
			s.levels = append(s.levels, nil)
		}
		s.levels[level] = append(s.levels[level], ref)
		s.observeIndex()
		if len(s.levels[level]) < mergeFanIn {
			return nil
		}
		ref, err = s.mergeGroup(s.levels[level])
		if err != nil {
			return err
		}
		s.levels[level] = nil
	}
}

func (s *EventStore) flushSequential() error {
	if s.streamFile == nil {
		file, err := s.newRun()
		if err != nil {
			return err
		}
		s.streamFile = file
		s.streamWriter = bufio.NewWriterSize(file, 64*1024)
		s.streamEncoder = gob.NewEncoder(s.streamWriter)
		s.runs = []runRef{{path: file.Name()}}
		s.observeIndex()
	}
	if err := encodeEvents(s.streamEncoder, s.chunk); err != nil {
		return err
	}
	if err := s.streamWriter.Flush(); err != nil {
		return err
	}
	s.flushedChunks++
	s.chunk = nil
	s.bytes = 0
	return nil
}

func (s *EventStore) mergeGroup(group []runRef) (runRef, error) {
	file, err := s.newRun()
	if err != nil {
		return runRef{}, err
	}
	writer := bufio.NewWriterSize(file, 64*1024)
	enc := gob.NewEncoder(writer)
	err = s.mergeRuns(group, func(ev Event) error { return enc.Encode(&ev) })
	if err == nil {
		err = writer.Flush()
	}
	closeErr := s.closeFile(file)
	if err != nil {
		return runRef{}, err
	}
	if closeErr != nil {
		return runRef{}, closeErr
	}
	for _, ref := range group {
		if err := os.Remove(ref.path); err != nil {
			return runRef{}, err
		}
	}
	return runRef{file.Name(), group[0].first}, nil
}

// Prepare 完成余段归并，之后才允许写stdout。索引不是所有历史段的目录。
func (s *EventStore) Prepare() *Error {
	if s.prepared {
		return nil
	}
	if len(s.runs) == 0 && len(s.levels) == 0 {
		if s.sorted {
			sortMatched(s.chunk)
		}
		s.prepared = true
		return nil
	}
	if err := s.flush(); err != nil {
		return storeError(err)
	}
	if s.streamFile != nil {
		err := s.closeFile(s.streamFile)
		s.streamFile, s.streamWriter, s.streamEncoder = nil, nil, nil
		if err != nil {
			return storeError(err)
		}
	}
	if s.sorted {
		for i, level := range s.levels {
			s.runs = append(s.runs, level...)
			s.levels[i] = nil
		}
		s.levels = nil
		// 低层余段往往比高层段更新；按原段顺序排列，保证真正稳定的相同键排序。
		sort.Slice(s.runs, func(i, j int) bool { return s.runs[i].first < s.runs[j].first })
		s.observeIndex()
		for len(s.runs) > 1 {
			next := []runRef{}
			for first := 0; first < len(s.runs); first += mergeFanIn {
				last := first + mergeFanIn
				if last > len(s.runs) {
					last = len(s.runs)
				}
				group := s.runs[first:last]
				if len(group) == 1 {
					next = append(next, group[0])
					continue
				}
				ref, err := s.mergeGroup(group)
				if err != nil {
					return storeError(err)
				}
				next = append(next, ref)
				s.observeIndex(len(next))
			}
			s.runs = next
		}
	}
	s.prepared = true
	return nil
}

// Replay 逐事件回放同源模型，不把完整结果重新载入内存。
func (s *EventStore) Replay(emit func(Event) error) error {
	if err := s.Prepare(); err != nil {
		return err
	}
	if len(s.runs) == 0 {
		for _, ev := range s.chunk {
			if err := emit(ev); err != nil {
				return err
			}
		}
		return nil
	}
	for _, ref := range s.runs {
		file, err := s.openRun(ref.path)
		if err != nil {
			return err
		}
		dec := gob.NewDecoder(bufio.NewReaderSize(file, 64*1024))
		for {
			var ev Event
			err = dec.Decode(&ev)
			if err != nil {
				break
			}
			if err = emit(ev); err != nil {
				break
			}
		}
		closeErr := s.closeFile(file)
		if err != nil && err != io.EOF {
			return err
		}
		if closeErr != nil {
			return closeErr
		}
	}
	return nil
}

func (s *EventStore) Close() error {
	var closeErr error
	if s.streamFile != nil {
		closeErr = s.closeFile(s.streamFile)
		s.streamFile, s.streamWriter, s.streamEncoder = nil, nil, nil
	}
	if s.dir == "" {
		return closeErr
	}
	return errors.Join(closeErr, os.RemoveAll(s.dir))
}

type runHead struct {
	event   Event
	index   int
	decoder *gob.Decoder
}
type runHeap []runHead

func (h runHeap) Len() int { return len(h) }
func (h runHeap) Less(i, j int) bool {
	a, b := h[i], h[j]
	if eventLess(a.event, b.event) {
		return true
	}
	if eventLess(b.event, a.event) {
		return false
	}
	return a.index < b.index
}
func (h runHeap) Swap(i, j int) { h[i], h[j] = h[j], h[i] }
func (h *runHeap) Push(v any)   { *h = append(*h, v.(runHead)) }
func (h *runHeap) Pop() any     { old := *h; v := old[len(old)-1]; *h = old[:len(old)-1]; return v }

func (s *EventStore) mergeRuns(refs []runRef, emit func(Event) error) error {
	files := []*os.File{}
	defer func() {
		for _, file := range files {
			_ = s.closeFile(file)
		}
	}()
	h := &runHeap{}
	for i, ref := range refs {
		file, err := s.openRun(ref.path)
		if err != nil {
			return err
		}
		files = append(files, file)
		dec := gob.NewDecoder(bufio.NewReaderSize(file, 16*1024))
		var ev Event
		if err := dec.Decode(&ev); err != nil {
			if err == io.EOF {
				continue
			}
			return err
		}
		heap.Push(h, runHead{ev, i, dec})
	}
	for h.Len() != 0 {
		head := heap.Pop(h).(runHead)
		if err := emit(head.event); err != nil {
			return err
		}
		var ev Event
		if err := head.decoder.Decode(&ev); err != nil {
			if err == io.EOF {
				continue
			}
			return err
		}
		head.event = ev
		heap.Push(h, head)
	}
	return nil
}
