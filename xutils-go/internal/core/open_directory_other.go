//go:build !unix

package core

import "os"

func openDirectory(path string) (directoryReader, error) {
	return os.Open(path)
}
