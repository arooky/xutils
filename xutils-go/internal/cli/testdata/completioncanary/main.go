package main

import "os"

// 只用于补全消费测试，记录意外启动。
func main() {
	if path := os.Getenv("SIZEX_COMPLETION_CANARY"); path != "" {
		_ = os.WriteFile(path, []byte("意外启动"), 0600)
	}
}
