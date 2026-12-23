package core

import (
	"context"
	"encoding/json"
	"fmt"
	"os"
	"unsafe"
)

func (r *LookupReport) appendAttempt(ctx context.Context, a Attempt) error {
	if r.history == nil {
		r.history = newRecordStore(ctx, storeMemoryBytes, "")
	}
	raw, err := json.Marshal(a)
	if err != nil {
		return err
	}
	if err = r.history.appendSized(raw, 1, len(raw)+len(a.Records)*int(unsafe.Sizeof(Record{}))); err != nil {
		return err
	}
	if r.history.file == nil {
		r.Attempts = append(r.Attempts, a)
	} else {
		r.Attempts = nil
	}
	return nil
}
func (r *LookupReport) appendEmptyAttempts(ctx context.Context, n int) error {
	if n == 0 {
		return nil
	}
	empty := Attempt{Status: AttemptNotStarted, Records: []Record{}}
	// 小结果不因超时就强制要求磁盘；仍在相同小块预算中追加。
	if n <= 16 && (r.history == nil || r.history.file == nil) {
		for i := 0; i < n; i++ {
			if err := r.appendAttempt(ctx, empty); err != nil {
				return err
			}
		}
		return nil
	}
	if r.history == nil {
		r.history = newRecordStore(ctx, storeMemoryBytes, "")
	}
	raw, err := json.Marshal(empty)
	if err != nil {
		return err
	}
	if err := r.history.append(raw, n); err != nil {
		return err
	}
	r.Attempts = nil
	return nil
}
func (r *LookupReport) HasAttempts() bool { return r != nil && (r.history != nil || r.Attempts != nil) }
func (r *LookupReport) HistorySpilled() bool {
	return r != nil && r.history != nil && (r.history.file != nil || r.Attempts == nil)
}
func (r *LookupReport) AttemptCount() int {
	if r.history != nil {
		return r.history.count
	}
	return len(r.Attempts)
}
func (r *LookupReport) EachAttempt(fn func(int, Attempt) error) error {
	index := 0
	if r.history == nil {
		for _, a := range r.Attempts {
			if err := fn(index, a); err != nil {
				return err
			}
			index++
		}
		return nil
	}
	return r.history.each(func(raw []byte, n int) error {
		var a Attempt
		if err := json.Unmarshal(raw, &a); err != nil {
			return err
		}
		for i := 0; i < n; i++ {
			if err := r.history.check(); err != nil {
				return err
			}
			if err := fn(index, a); err != nil {
				return err
			}
			index++
		}
		return nil
	})
}

// EachAttemptRun保留压缩计数，渲染器可复用同一记录的编码，避免超时尾段反复编解码。
func (r *LookupReport) EachAttemptRun(fn func(Attempt, int) error) error {
	if r.history == nil {
		for _, a := range r.Attempts {
			if e := fn(a, 1); e != nil {
				return e
			}
		}
		return nil
	}
	return r.history.each(func(raw []byte, n int) error {
		var a Attempt
		if e := json.Unmarshal(raw, &a); e != nil {
			return e
		}
		return fn(a, n)
	})
}
func (r *LookupReport) NewOutputStage() (*os.File, error) {
	if r.history == nil {
		return nil, fmt.Errorf("没有重复查询历史")
	}
	return r.history.newStage()
}
func (r *LookupReport) CloseHistory() error {
	if r == nil || r.history == nil {
		return nil
	}
	return r.history.close()
}
func (r *LookupReport) OutputContext() context.Context {
	if r.history != nil {
		return r.history.ctx
	}
	return context.Background()
}

func (r *LookupReport) ValidateHistory() error {
	if r.history == nil {
		return nil
	}
	return r.history.each(func([]byte, int) error { return nil })
}
