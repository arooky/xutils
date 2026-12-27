package cli

import "github.com/xutils/xutils-go/internal/waitx/core"

func targetHelpExamples(kind core.Kind) []string {
	switch kind {
	case core.KindFile:
		return []string{"waitx --once file .", "waitx --once --non-empty file ./ready.txt", "waitx --json --once --contains ready file ./ready.txt", "waitx file ready.txt --stable-for 500ms --interval 100ms --timeout 5s"}
	case core.KindTCP:
		return []string{"waitx --once tcp 127.0.0.1:1", "waitx --once --invert tcp 127.0.0.1:1"}
	case core.KindHTTP:
		return []string{"waitx --once --method HEAD http http://127.0.0.1:1", "waitx --json --once --expect-status 200 http http://127.0.0.1:1"}
	case core.KindPid:
		return []string{"waitx --once pid 2147483647", "waitx --json --once pid 2147483647"}
	case core.KindName:
		return []string{"waitx --once name xutils-waitx-example-missing", "waitx --once --invert name xutils-waitx-example-missing"}
	case core.KindUnix:
		return []string{"waitx --once unix ./waitx-example-missing.sock", "waitx --once --invert unix ./waitx-example-missing.sock"}
	case core.KindUDP:
		return []string{"waitx --once --timeout 200ms udp 127.0.0.1:1", "waitx --once --invert --timeout 200ms udp 127.0.0.1 1"}
	}
	return nil
}

// 根帮助面向常见等待任务；完整退出码和平台细节保留在设计文档。
const helpHeader = `waitx — 等待文件、服务或进程满足条件，可在就绪后运行命令。

用法：
  waitx [选项] <类型> <目标> [-- 命令 [参数...]]
  waitx [选项] udp <主机> <端口>

示例：
  # 只检查一次当前目录。就绪返回 0，条件未满足返回 1。
  waitx --once file .

目标类型：
  file <路径>         等待路径出现，空文件也算存在
  tcp <主机:端口>     等待TCP连接成功
  http <URL>          等待HTTP返回成功状态
  pid <PID>           等待指定进程退出，--invert 等待该 PID 出现
  name <进程名>       等待同名进程出现，--invert 等待同名进程全部退出
  unix <套接字路径>   等待本地流套接字可连接
  udp <主机:端口>     等待一次空数据报获得应答

网络探测使用 --invert 时，条件未满足不能证明服务已停止。
默认最多等30秒，每次失败后间隔1秒；--once只检查一次。
等待到期返回124，即使使用 --invert 也不会启动后续命令。
按时就绪后，命令直接接收参数和stdin，不经过shell，运行时长不受等待时限约束。
按类型查看筛选和说明：waitx file --help、waitx http --help。

`

const helpExamples = `更多示例：
  # 等到ready.txt出现；文件已存在时立即完成
  waitx --timeout 30s file ./ready.txt

  # 当前目录就绪后会执行 hostname，请先确认命令可用
  waitx --once file . -- hostname

  # 返回便于脚本读取的检查结果
  waitx --json --once file .

补全：
  # 重定向会创建或覆盖脚本，请在空目录中运行。
  waitx --completion bash > waitx.bash
  waitx --completion zsh > _waitx
  waitx --completion pwsh > waitx.ps1
  Bash中source、Zsh中加载compinit后source、PowerShell中点源相应文件。

结果：
  就绪为0；--once条件未满足为1；等待超时为124。
  执行命令时透传其退出码；Ctrl+C为130，Unix SIGTERM为143。
`
