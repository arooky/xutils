package cli

import "runtime"

// 根帮助只展示当前任务和使用方式；完整契约与历史仍在设计文档。
const helpHeader = `retryx — 失败时按间隔重试命令，可限制总时长。

用法：
  retryx [选项] -- 命令 [命令参数...]

示例：查看主机名
  # 确认本机有 hostname。成功只执行一次，失败会重试，勿用于不能重复的操作。
  retryx -- hostname

默认最多尝试 3 次，失败后间隔 1 秒。默认命令返回 0 即停止。
--retry-on-stderr 命中时，即使命令返回 0 也会重试。--fail-on-exit 优先停止。
间隔和超时可填 0、500ms 或 1m30s。省略选项使用默认值。
时长为空或格式无效时退出 3，缺少参数时退出 2，均不启动命令。
--后面的命令和参数原样传递，不经过shell；命令自身输出直接显示。
stdin是一次性流，后续尝试只读剩余内容。--json时命令输出改走stderr。

`

func failureExampleArgv() []string {
	if runtime.GOOS == "windows" {
		return []string{"cmd", "/c", "exit", "1"}
	}
	return []string{"sh", "-c", "exit 1"}
}
func failureExampleCommand() string {
	if runtime.GOOS == "windows" {
		return "cmd /c exit 1"
	}
	return "sh -c 'exit 1'"
}
func helpExamples() string {
	return `更多示例：
  # 为脚本返回重试结果
  retryx --json --max-attempts 2 --delay 500ms -- hostname

  # 仅退出码1触发重试，并限制整体时长
  retryx --retry-on-exit 1 --timeout-total 10s -- hostname

  # 本机演示失败重试；固定种子便于重复观察间隔，最终退出1
  retryx --jitter --seed 1 --max-attempts 3 --delay 200ms -- ` + failureExampleCommand() + `

补全：
  # 重定向会创建或覆盖脚本，请在空目录中运行。
  retryx --completion bash > retryx.bash
  retryx --completion zsh > _retryx
  retryx --completion pwsh > retryx.ps1
  Bash中source、Zsh中加载compinit后source、PowerShell中点源相应文件。

结果：
  重试策略成功返回 0。策略失败时透传非零命令退出码，命令返回 0 时改为 1。
  --json 的 result.final_exit_code 保留命令退出码。查看 error.code 判断原因。
  非零码不在重试范围且未命中其他规则时，立即停止并报告 not_retryable。
  超时为124，找不到命令为127，Ctrl+C为130。
  Unix 收到 SIGTERM 时退出 143。取消时 --json 返回 error.code=interrupted。
`
}
