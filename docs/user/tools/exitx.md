# exitx · 读懂命令的退出状态

查询数值 127 的可能含义。解释成功时 exitx 返回 0，具体原因要结合产生该值的程序。

```sh
exitx 127
```

## 对照常见约定

手头只有一个数字时，可以先查看它在常见约定中的解释。

```sh
exitx 0
```

通常表示成功。

## 查看超时状态的解释

```sh
exitx 124 --json
```

`result.matches` 给出匹配的约定。此例中的 `posix` 和 `timeout` 表示超时，解释操作本身成功返回 0。

## 区分退出码与终止信号

`run --` 直接启动指定程序。下例适用于有 `sh` 的系统。

```sh
exitx --json run -- sh -c 'exit 143'
```

这里子进程主动返回 143，结果包含 `result.code`。如果 Unix 直接子进程被 SIGTERM 终止，结果会给出 `result.signal.name` 和 `result.signal.number`，省略 `code`、`input` 和 `value`。两种情况解释成功时 exitx 都返回 0。判断是否被信号终止请检查 `result.signal`，单看数字匹配项无法判断。

需要解释已有环境变量时，先确认 `LASTEXITCODE` 已传入进程环境。`last` 无法读取父 shell 内部变量。

```sh
LASTEXITCODE=1 exitx --json last
```

## 使用提示

不同程序可能给同一数字不同含义。检查类工具经常用 1 表示条件不成立，最终以原程序的说明为准。

[完整参数、结果与退出码](../../tools/exitx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
