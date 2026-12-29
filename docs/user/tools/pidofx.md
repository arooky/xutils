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

权限不足时可能读不到命令行。`-v` 或 `--json` 会显示读到的完整命令行，分享前请检查敏感参数。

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

- `no_match` 表示枚举完成，但在可见范围内没有匹配项，返回 1。
- `io_error` 表示枚举中途失败，返回 1。工具丢弃不完整的快照，可稍后重试。
- `permission_denied` 表示快照无法打开或枚举时权限不足，返回 5。

## 使用提示

各条示例分别启动一个新进程，PID 通常不同。查看完整层级可用 [proctree](proctree.md)。
