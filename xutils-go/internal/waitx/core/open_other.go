//go:build !unix

package core

import "os"

func openForProbe(path string) (*os.File, error) { return os.Open(path) }
