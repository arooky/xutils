package cli

import (
	"os"
	"time"

	"github.com/xutils/xutils-go/internal/driftx/core"
)

// syntheticProbe 是完整注入的采集探针：不读真实环境，不 LookPath，不启动真实工具。
func syntheticProbe() core.Probe {
	env := map[string]string{
		"PATH":      "/synth/a:/synth/b",
		"HOME":      "/synth/home",
		"JAVA_HOME": "",
	}
	return core.Probe{
		LookupEnv: func(name string) (string, bool) {
			v, ok := env[name]
			return v, ok
		},
		LookPath: func(name string) (string, error) {
			if name == "git" {
				return "/synth/bin/git", nil
			}
			return "", os.ErrNotExist
		},
		Now:         func() time.Time { return time.Date(2026, 10, 29, 12, 0, 0, 0, time.UTC) },
		Hostname:    func() string { return "driftx-fixture" },
		GOOS:        "linux",
		GOARCH:      "amd64",
		PathListSep: ':',
		VersionOf: func(path string, args []string, timeout time.Duration) core.VersionProbeResult {
			if path != "/synth/bin/git" {
				return core.VersionProbeResult{StartErr: "unexpected path " + path}
			}
			if len(args) != 1 || args[0] != "--version" {
				return core.VersionProbeResult{StartErr: "unexpected args"}
			}
			return core.VersionProbeResult{Line: "git version driftx-fixture"}
		},
	}
}
