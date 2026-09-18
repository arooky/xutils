package core

import "context"

// probePid 缺省等到 PID 不存在：存在则未就绪（OK=false），不存在则就绪。
// 非法 PID 应由 CLI 拦下；此处再解析失败视为不存在，避免把坏输入当仍存活。
func probePid(_ context.Context, target string) ProbeResult {
	pid, err := ParsePID(target)
	if err != nil {
		return ProbeResult{OK: true, Message: "not found"}
	}
	if pidAlive(pid) {
		return ProbeResult{OK: false, Message: "alive"}
	}
	return ProbeResult{OK: true, Message: "not found"}
}
