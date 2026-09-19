package cli

// 帮助文本：一句话定位 + USAGE + 示例即契约 + 退出码表（conventions §1.3 / 设计文档 §2.4、§3）。

const helpHeader = `exitx — 退出码解释器

解释用户给出的一个退出码/状态码（十进制或 0x 十六进制）：常见 POSIX/shell
与一小撮常见 Windows NTSTATUS/Win32。不是 winerror.h 百科全书。
可用 --domain 只列出指定域。动词 last 只读环境变量 LASTEXITCODE。
动词 run -- 不经 shell 跑命令，取其退出码再解释（成功解释恒为 0）。

用法：
  exitx [选项] <code>
  exitx [选项] last
  exitx [选项] run -- <命令> [参数...]

`

const helpExamples = `示例：
  # 解释 shell「命令未找到」
  exitx 127
  #   值块 + POSIX/shell command_not_found                         退出码 0

  # JSON 机器轨解释 NTSTATUS 访问违例
  exitx --json 0xC0000005
  #   {"tool":"exitx","version":"0.4.0","command":"exitx","ok":true,...}

  # 只看 POSIX/shell 域（码 1 缺省会同时命中 Win32）
  exitx --domain posix 1
  #   值块 + POSIX/shell general_error（不含 Win32）                 退出码 0

  # 解释环境变量 LASTEXITCODE（十进制；须写入环境，不是父 shell 变量）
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
  #   {"tool":"exitx","version":"0.4.0","command":"run","ok":true,...}

退出码：
  0 成功解释（含未收录的常见码、含 --domain 滤空、含 run 子进程非 0；与被解释的码是否为 0 无关）
  1 一般性失败（run 时进程未能启动；不用 1 表示子进程非 0）
  2 用法错误（未知 flag、缺参数、多余参数、--domain 缺值、last 后还有参数、run 缺 -- 或 argv 空）
  3 输入无效（不是十进制或 0x 十六进制，或超出 32 位；未知 --domain；last 时 LASTEXITCODE 未设置或非整数）
  4 资源不存在（run 时找不到可执行文件）

`
