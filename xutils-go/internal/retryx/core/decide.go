package core

// ShouldRetry 实现设计文档 §3.2 的冲突裁决：
//
//	fail_on_exit 一票否决；
//	should_retry = exit_code_retryable OR stderr_matched。
//
// retryOnExit 为 nil/空：非 0 全重试。stderrMatched 在退出码判定之后仍可单独触发重试。
func ShouldRetry(exitCode int, stderrMatched bool, retryOnExit, failOnExit []int) (retry, failOnHit bool) {
	for _, c := range failOnExit {
		if c == exitCode {
			return false, true
		}
	}
	retryable := exitCodeRetryable(exitCode, retryOnExit)
	return retryable || stderrMatched, false
}

func exitCodeRetryable(exitCode int, retryOnExit []int) bool {
	if len(retryOnExit) == 0 {
		return exitCode != 0
	}
	for _, c := range retryOnExit {
		if c == exitCode {
			return true
		}
	}
	return false
}

// ContainsExit 判断列表是否包含退出码（供测试与校验）。
func ContainsExit(codes []int, code int) bool {
	for _, c := range codes {
		if c == code {
			return true
		}
	}
	return false
}
