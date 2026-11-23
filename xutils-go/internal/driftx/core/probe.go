package core

import (
	"context"
	"os"
	"os/exec"
	"runtime"
	"time"
)

// Probe 把环境块 / which / 版本 spawn / 时钟 / 主机名从纯逻辑里拆出去（设计文档 §9）。
// 测试注入假实现；生产用 DefaultProbe。子进程是 I/O，禁止把 spawn 当纯函数。
type Probe struct {
	Context        context.Context
	LookupEnv      func(string) (string, bool)
	LookPath       func(string) (string, error)
	Now            func() time.Time
	Hostname       func() string
	GOOS           string
	GOARCH         string
	PathListSep    rune
	VersionTimeout time.Duration
	VersionOf      func(path string, args []string, timeout time.Duration) VersionProbeResult
}

// DefaultProbe 绑定真实进程环境、OS which 与版本 spawn。
func DefaultProbe() Probe {
	return Probe{
		LookupEnv: os.LookupEnv,
		LookPath:  exec.LookPath,
		Now: func() time.Time {
			return time.Now().UTC()
		},
		Hostname: func() string {
			h, err := os.Hostname()
			if err != nil {
				return ""
			}
			return h
		},
		GOOS:           runtime.GOOS,
		GOARCH:         runtime.GOARCH,
		PathListSep:    os.PathListSeparator,
		VersionTimeout: DefaultVersionTimeout,
		VersionOf:      ProbeToolVersion,
	}
}
