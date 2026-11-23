package main

import "os"

func main() {
	if p := os.Getenv("DRIFTX_COMPLETION_CANARY"); p != "" {
		_ = os.WriteFile(p, []byte("unexpected execution"), 0600)
	}
}
