package core

import (
	"context"
	"errors"
	"os"
)

// probePid 缺省等到 PID 不存在：存在则未就绪（OK=false），不存在则就绪。
func probePid(_ context.Context, target string) ProbeResult {
	pid, err := ParsePID(target)
	if err != nil {
		return ProbeResult{Message: "invalid pid", incomplete: true}
	}
	return pidResult(pidAlive(pid))
}

func pidResult(alive bool, err error) ProbeResult {
	if errors.Is(err, os.ErrPermission) {
		return ProbeResult{Message: "permission denied", PermError: true, Detail: err.Error()}
	}
	if err != nil {
		return ProbeResult{Message: "process status unknown", incomplete: true, Detail: err.Error()}
	}
	if alive {
		return ProbeResult{OK: false, Message: "alive"}
	}
	return ProbeResult{OK: true, Message: "not found"}
}
