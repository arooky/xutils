# pidofx · 按名称查找进程号

用当前查询程序测试名称匹配，再换成你关心的程序名。

```sh
pidofx pidofx
```

一个名称可以对应多行 PID。查询后进程可能退出，系统也可能重用 PID。结合 `--started` 和 `--paths` 核对目标。Pidofx 只为匹配的进程补查这些字段。进程退出或权限不足时，JSON 中读不到的路径和启动时刻为 `null`。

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

[完整参数、结果与退出码](../../tools/pidofx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
