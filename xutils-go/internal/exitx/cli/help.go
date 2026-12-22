package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.4、§3）。

const helpHeader = `exitx — 解释退出码和状态码

示例：查询 127 的可能含义
  exitx 127
  在 POSIX shell 中通常表示找不到命令。请结合平台和原程序判断。
  解释成功时 exitx 返回 0，即使被解释的值不是 0。

可输入十进制或 0x 十六进制。用 --domain 限定 POSIX/shell、NTSTATUS 或 Win32。
last 读取环境变量 LASTEXITCODE。run -- 会直接启动指定程序并解释其退出码。
Unix 子进程被信号终止时，run 显示信号名称和编号，-q 只显示名称，exitx 返回 0。

用法：
  exitx [选项] <code>
  exitx [选项] last
  exitx [选项] run -- <命令> [参数...]

`

const helpExamples = `更多示例：
  # JSON 机器轨解释 NTSTATUS 访问违例
  exitx --json 0xC0000005
  #   {"tool":"exitx","version":"0.5.0","command":"exitx","ok":true,...}

  # 只看 POSIX/shell 域（码 1 缺省会同时命中 Win32）
  exitx --domain posix 1
  #   值块 + POSIX/shell general_error（不含 Win32）                 退出码 0

  # 在 POSIX shell 中解释环境变量 LASTEXITCODE（十进制；须写入环境，不是父 shell 变量）
  LASTEXITCODE=1 exitx last
  #   值块与 exitx 1 相同；JSON command=last                        退出码 0

  # 未设置 LASTEXITCODE
  exitx last
  #   error.code=no_last                                            退出码 3

  # 跑命令并解释其退出码（Windows；POSIX 可用 false）
  exitx run -- cmd /c exit 1
  #   命令行 + 退出码 1 + 值块（与 exitx 1 相同）                    退出码 0

  # JSON 机器轨 run
  exitx --json run -- cmd /c exit 1
  #   {"tool":"exitx","version":"0.5.0","command":"run","ok":true,...}

退出码：
  0 成功解释（含未收录的常见码、含 --domain 滤空、含 run 子进程非 0；与被解释的码是否为 0 无关）
  1 一般性失败（run 时进程未能启动；不用 1 表示子进程非 0）
  2 用法错误（未知 flag、缺参数、多余参数、--domain 缺值、last 后还有参数、run 缺 -- 或 argv 空）
  3 输入无效（不是十进制或 0x 十六进制，或超出 32 位；未知 --domain；last 时 LASTEXITCODE 未设置或非整数）
  4 资源不存在（run 时找不到可执行文件）

`
