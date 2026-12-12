package core

import (
	"os"
	"time"
)

func fileError(err error) ProbeResult {
	if os.IsPermission(err) {
		return ProbeResult{Message: "permission denied", PermError: true}
	}
	return ProbeResult{Message: err.Error(), incomplete: true}
}

func sameSample(a, b os.FileInfo) bool {
	return a != nil && b != nil && os.SameFile(a, b) && a.Size() == b.Size() && a.ModTime().Equal(b.ModTime())
}

// 每次等待独占观察状态。间隔内不可见的变动不能由轮询证明。
type stability struct {
	last  os.FileInfo
	start time.Time
}

func (s *stability) sample(r ProbeResult, now time.Time, period time.Duration) ProbeResult {
	if !r.OK || r.file == nil {
		*s = stability{}
		r.OK = false
		return r
	}
	if !sameSample(s.last, r.file) {
		s.last = r.file
		s.start = now
	}
	r.OK = now.Sub(s.start) >= period
	r.Message = "not stable yet"
	if r.OK {
		r.Message = "stable"
	}
	return r
}
