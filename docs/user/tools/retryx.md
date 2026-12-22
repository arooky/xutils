# retryx · 为偶发失败限定重试次数

确认 hostname 可用后查看主机名。失败会重新执行命令，只重试能安全重复的操作。

```sh
retryx -- hostname
```

## 限制尝试次数

先用本机 Git 验证成功即停的行为。只对可以安全重复执行的命令使用重试。

```sh
retryx --max-attempts 3 -- git --version
```

第一次成功就结束，最多尝试三次。

## 观察连续失败

```sh
retryx --max-attempts 2 --delay 100ms -- git --xutils-invalid-option
```

这里故意给 Git 一个不存在的选项。应看到失败，最多尝试两次，间隔 100 毫秒。

## 限制每次尝试和总时长

```sh
retryx --timeout 5s --timeout-total 15s -- git --version
```

每次最多运行 5 秒，全部尝试和等待合计最多 15 秒。省略这两个选项时默认不限时。`--delay` 默认等 1 秒，`--max-delay` 默认不设间隔上限。

从 0.4.3 起，这四个选项都拒绝空值。旧脚本如果用 `--timeout=` 或 `--delay ""` 表示零，请改写为 `--timeout 0` 或 `--delay 0`。前者关闭单次超时，后者立即重试。`--timeout-total 0` 关闭总超时，`--max-delay 0` 取消间隔上限。

脚本从变量读取时长时，请先检查变量，再用引号保留参数边界。空串、纯空白和非法时长会在执行命令前退出 3（`invalid_input`）。选项缺值时退出 2（`usage_error`）。如果 shell 去掉了未加引号的空参数，Retryx 只能看到展开后传入的参数。

## 判断重试是否被取消

按 Ctrl+C 取消后，Retryx 退出 130。在 Unix 上收到 SIGTERM 时退出 143。子命令也可能自行返回相同数字，脚本请用 `--json` 检查 `error.code`。从 0.4.3 起，Retryx 取消时会返回 `interrupted` 和中文说明。总超时仍返回 `timeout`，退出 124。

取消后可查看 `result.history`。命令尚未启动时历史为空，执行中取消会记录本次中断，等待下次重试时取消只保留已完成的尝试。此时 `result.final_exit_code` 仍是上次尝试的退出码。

## 使用提示

参数拼错时增加重试次数没有帮助。先单独执行分隔符后面的命令，确认失败是否可能自行恢复。

[完整参数、结果与退出码](../../tools/retryx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
