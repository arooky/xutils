//go:build !unix

package cli

import (
	"os"

	"github.com/xutils/xutils-go/internal/exitx/core"
)

// Windows 含高位的退出码也按原值解释。
func childSignal(*os.ProcessState) *core.TerminationSignal { return nil }
