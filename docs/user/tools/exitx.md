# 用 exitx 读懂上一个命令的退出状态

命令结束后，趁下一条命令还没覆盖退出码，直接将它传给 `exitx`。按当前终端选一条。

| 终端 | 解释刚才的退出码 |
| --- | --- |
| Bash | `exitx "$?"` |
| PowerShell | `exitx $LASTEXITCODE`，适用于刚运行过的外部程序 |

如果脚本还要用原退出码决定是否继续，先把它保存到变量中。`exitx` 成功解释一个数字时，自己的退出码是 0。

## 手里只有一个数字

```sh
exitx 127
exitx 124 --json
```

在常见的 Shell 约定中，127 表示找不到命令，124 常表示超时。第二条的 `result.matches` 列出匹配的解释。不同程序可能赋予同一数字不同含义，请结合原命令的说明判断。例如 [diffline](diffline.md) 比较完成且发现差异时返回 1。

默认先列出名称、来源和含义。例如 `exitx 1` 同时列出 Shell 和 Windows 的解释，可用 `exitx --domain posix 1` 限定范围。`exitx 42` 提示未收录，仍给出 `0x2A`，JSON 中 `matches` 为空数组。两种情况解释成功都返回 0。

Windows 中收到负数时可直接运行 `exitx -1073741819`。它与无符号的 `3221225477`、十六进制的 `0xC0000005` 是相同的位模式。NTSTATUS 表中对应 `STATUS_ACCESS_VIOLATION`。仅凭数字无法确定原程序是否发生访问违例。

## 区分退出码与终止信号

`run --` 直接启动指定程序。下例适用于有 `sh` 的系统。

```sh
exitx --json run -- sh -c 'exit 143'
```

这里子进程主动返回 143，结果包含 `result.code`。数字对应的 `SIGTERM` 只是 Shell 约定。下面的 Unix 示例让新启动的子 Shell 给自己发送 SIGTERM，仅终止这个子进程。

```sh
exitx --json run -- sh -c 'kill -TERM "$$"'
```

第二条结果给出 `result.signal.name` 和 `result.signal.number`，省略 `code`、`input` 和 `value`。`-q` 在这两例中都可能输出 `SIGTERM`，脚本请检查 `result.signal`。只能判断直接子进程怎样结束。如果中间的 Shell 把信号转成数字再退出，exitx 只能看到这个数字。默认文字不复述命令参数，`--json` 中仍含 `argv`，分享前请核对。

## 四个工具怎样记录退出状态

在 Linux 上把上面的两条 `sh` 命令分别交给各工具，使用 `--json` 查看 `result`。前三个工具各执行一次，retryx 加了 `--max-attempts 2 --delay 0 --fail-on-exit 143`。外层退出码是调用脚本收到的工具退出码。

| 工具 | 子进程主动退出 143 | 子进程被 SIGTERM 终止 | 外层退出码（前者 / 后者） |
| --- | --- | --- | --- |
| `exitx run` | `code=143` | `signal.name=SIGTERM`，`signal.number=15` | 0 / 0 |
| `timex` | `timings[0].exit_code=143` | `timings[0].exit_code=143` | 0 / 0 |
| `runx` | `exit_code=143` | `exit_code=143` | 1 / 1 |
| `retryx` | 1 次，`history` 记 143 | 2 次，`history` 依次记 -1、-1 | 143 / 255 |

timex、runx 和 retryx 自身处理取消或超时时，请检查 `error.code`。特别注意 [retryx 的中断和超时](retryx.md#判断重试是否被取消)，外层返回 143 也可能是重试被取消。`exitx run` 没有超时选项，会实际执行命令。不要为查明旧的退出码而重复执行有副作用的操作。

在 Windows x64 上，四个工具都能记录子进程返回的 259。若子进程主动返回 `0xC0000005`，exitx 和 retryx 记录 `3221225477`，timex 和 runx 记录 `-1073741819`。这两个十进制数表示相同的 32 位状态。单凭这个数值不能断定子进程发生了异常。

## 已把退出码传给另一个进程时

`last` 读取进程环境中的 `LASTEXITCODE`。它无法直接读取父 Shell 的内部变量。以下写法适用于 Bash。

```sh
LASTEXITCODE=1 exitx --json last
```
