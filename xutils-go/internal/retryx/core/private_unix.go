//go:build unix

package core

import "os"

func protectPrivateDirectory(path string) error { return os.Chmod(path, 0700) }
