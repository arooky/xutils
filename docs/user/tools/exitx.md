# exitx · 读懂上一个命令的退出状态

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

## 区分退出码与终止信号

`run --` 直接启动指定程序。下例适用于有 `sh` 的系统。

```sh
exitx --json run -- sh -c 'exit 143'
```

这里子进程主动返回 143，结果包含 `result.code`。如果 Unix 直接子进程被 SIGTERM 终止，结果会给出 `result.signal.name` 和 `result.signal.number`，省略 `code`、`input` 和 `value`。两种情况解释成功时 exitx 都返回 0。判断是否被信号终止请检查 `result.signal`，单看数字匹配项无法判断。

## 已把退出码传给另一个进程时

`last` 读取进程环境中的 `LASTEXITCODE`。它无法直接读取父 Shell 的内部变量。以下写法适用于 Bash。

```sh
LASTEXITCODE=1 exitx --json last
```

[完整参数、结果与退出码](../../tools/exitx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
