# 用 pidofx 从程序名查进程号

不知道 PID 时，用程序名搜索。下面查询正在运行的 `pidofx` 自身，看到的数字就是进程号。

```sh
pidofx pidofx
```

同名程序可能返回多个 PID。要判断哪一个是目标，可用 `pidofx --paths python` 查看路径，也可加 `--started` 核对启动时间。将 `python` 换成实际名称。

进程已退出或权限不足时，JSON 中无法读取的路径和启动时间为 `null`。PID 可能被重用，后续操作前请重新确认目标。

## 从启动参数找进程

只记得任务脚本的名字时，可以把下面的 `worker.py` 换成实际文件名。

```sh
pidofx --command-line worker.py
```

进程名匹配或命令行包含查询词都算命中。当前这次查询只按进程名匹配，所以输入的 `worker.py` 不会让 pidofx 把自己列出来。`pidofx --command-line pidofx` 仍能按名称查到自身。

从 0.8.0 起，`--command-line` 只扩大搜索范围。单独加 `-v` 或 `--json` 也不会回显命令行和查询词。此时 JSON 的 `queries` 为 `null`，进程对象省略 `command_line`。

确实需要核对参数时，显式加 `--show-command-line`。这个选项单独使用时仍按名称搜索。可与 `--command-line` 同时使用，输出中可能有令牌、路径等敏感信息，分享前请检查。

```sh
pidofx --json --show-command-line pidofx
```

文本把命令行放在最后一列，控制字符转义显示，`-q` 只打印 PID。JSON 的 `command_line` 为字符串，未读到时为 `null`，读到空命令行时为 `""`。

查询命令行时，部分进程不可读可能造成漏报。文本会给出提示，成功 JSON 的 `command_line_unavailable` 给出未读到的数量。匹配时统计参与查询的进程，只显示时统计名称命中的进程。

## 同时查看父进程信息

```sh
pidofx --parent pidofx
```

第二列是父进程号。看到 `0` 时，加上 `--diagnostics` 确认这个值是否读到了。

```sh
pidofx --json --parent --diagnostics pidofx
```

`ppid_status` 为 `available` 时，`ppid` 是系统返回的整数，可能为 0。状态为 `unavailable` 时，工具没有读到有效的父进程号，用 0 占位。去掉 `--json` 可在父进程号后查看状态。该状态只说明本次读取结果，父进程可能已经退出。

## 如何判断没有结果

工具只读查询当前可见的进程。权限、命名空间和进程退出都可能影响可见范围。用 `--json` 查看 `error.code`。

- `no_match` 表示枚举完成，但在可见范围内没有匹配项，返回 1。若提示部分命令行不可读，仍有漏报可能。
- `io_error` 表示枚举中途失败或整批命令行查询失败，返回 1，可稍后重试。
- `permission_denied` 表示快照无法打开、枚举时权限不足或命令行查询因权限问题整批不可用，返回 5。

## 使用提示

各条示例分别启动一个新进程，PID 通常不同。查看完整层级可用 [proctree](proctree.md)。
