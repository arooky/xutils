package cli

import (
	"os"
	"testing"
)

func TestReleaseDiagnosticBrokenPipe(t *testing.T) {
	runReleaseDiagnosticFailure(t, func() *os.File {
		r, w, err := os.Pipe()
		if err != nil {
			t.Fatal(err)
		}
		_ = r.Close()
		return w
	})
}
