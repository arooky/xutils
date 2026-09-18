//go:build !windows

package core

import "os/exec"

func applyNoWindow(cmd *exec.Cmd) {}
