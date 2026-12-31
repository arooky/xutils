# 用 retryx 为偶发失败限定重试次数

只在失败可能自行恢复、重复执行也安全时重试。下面用本机 Git 演示，不需要连接远端。

```sh
retryx --max-attempts 3 -- git --version
```

**最多三次包含第一次执行。** Git 能正常启动并返回 0 时，只会看到一次版本信息。失败时最多还会再试两次。

`--` 后面是要执行的命令。若目标程序有写入操作，先确认上一次是否已经产生副作用。只想等文件出现或服务就绪时，用 [waitx](waitx.md) 检查条件，避免重复执行后续操作。

## 观察连续失败

```sh
retryx --max-attempts 2 --delay 100ms -- git --xutils-invalid-option
```

这里故意给 Git 一个不存在的选项。应看到失败，最多尝试两次，间隔 100 毫秒。

## 让脚本区分命令结果和重试结果

下面故意把 Git 正常返回的 0 设为失败条件，用来验证脚本的失败分支。

```sh
retryx --json --fail-on-exit 0 -- git --version
```

Git 正常时只执行一次，版本信息写到标准错误。标准输出的 JSON 中，`ok` 为 `false`，`error.code` 为 `fail_on_triggered`，`result.final_exit_code` 和该次 `result.history` 里的 `exit_code` 仍为 0。**Retryx 自身退出 1**。从 0.5.0 起，命令返回 0 但策略失败时，shell 也会走失败分支。

| 条件 | 行为 |
|---|---|
| `--fail-on-exit 0` 命中 | 即使标准错误也匹配重试规则，仍立即失败 |
| `--retry-on-stderr TEMP` 一直匹配，末次命令返回 0 | 尝试耗尽后退出 1，报告 `retries_exhausted` |
| `--retry-on-exit 7`，命令返回 9，未设置其他规则 | 只执行一次，退出 9，报告 `not_retryable` |
| `--retry-on-exit 7`，每次都返回 7 | 尝试耗尽后退出 7，报告 `retries_exhausted` |

`--retry-on-exit` 只筛选非零退出码。仅指定 `0` 不会让成功的命令再执行一次，也不会按非零码重试。`--retry-on-stderr` 可独立触发重试。

## 子进程被信号终止时还会重试吗

**不要靠 `--fail-on-exit 143` 防止重复写入。** 在 Unix 上，子进程可能已经写完文件才收到 SIGTERM。下面用只给自己发信号的子 Shell 演示。

```sh
retryx --json --max-attempts 2 --delay 0 --fail-on-exit 143 -- sh -c 'exit 143'
retryx --json --max-attempts 2 --delay 0 --fail-on-exit 143 -- sh -c 'kill -TERM "$$"'
```

第一条命中停止规则，只执行一次，`error.code` 为 `fail_on_triggered`，Retryx 退出 143。第二条两次都因信号终止，`result.history[].exit_code` 都是 `-1`，没有命中 143。`error.code` 为 `retries_exhausted`，`result.final_exit_code` 为 `-1`，Shell 收到 255。历史中的 `-1` 无法指出具体信号，见[四个工具的退出状态对照](exitx.md#四个工具怎样记录退出状态)。

`--fail-on-exit` 和 `--retry-on-exit` 只接受 0 到 255。填入 `-1` 或 `259` 会返回 2，子命令不会启动。Windows 子进程仍然可以返回 259。即使指定 `--fail-on-exit 3`，也不会按低 8 位匹配。若两次都返回 259，历史和外层退出码都保留 259。

## 限制每次尝试和总时长

```sh
retryx --timeout 5s --timeout-total 15s -- git --version
```

每次最多运行 5 秒，全部尝试和等待合计最多 15 秒。省略这两个选项时默认不限时。`--delay` 默认等 1 秒，`--max-delay` 默认不设间隔上限。

从 0.4.3 起，这四个选项都拒绝空值。旧脚本如果用 `--timeout=` 或 `--delay ""` 表示零，请改写为 `--timeout 0` 或 `--delay 0`。前者关闭单次超时，后者立即重试。`--timeout-total 0` 关闭总超时，`--max-delay 0` 取消间隔上限。

脚本从变量读取时长时，请先检查变量，再用引号保留参数边界。空串、纯空白和非法时长会在执行命令前退出 3（`invalid_input`）。选项缺值时退出 2（`usage_error`）。如果 shell 去掉了未加引号的空参数，Retryx 只能看到展开后传入的参数。

## 判断重试是否被取消

继续以最多两次、只对 143 设置停止规则为例。用 `--json` 查看 `result.attempts_used` 和每次的 `result.history`，再根据 `error.code` 判断停止原因。

| 发生的事 | 每次的 `exit_code` | 每次的 `timed_out` | `error.code` | Retryx 退出码 |
| --- | --- | --- | --- | --- |
| 首次执行中按 Ctrl+C 取消 Retryx | 130 | false | `interrupted` | 130 |
| 首次执行中 Retryx 收到 SIGTERM（Unix） | 143 | false | `interrupted` | 143 |
| 首次执行中总时限 `--timeout-total` 到期 | 124 | true | `timeout` | 124 |
| 两次都达到单次时限 `--timeout` | 124、124 | true | `retries_exhausted` | 124 |
| 子命令两次都主动退出 124 | 124、124 | false | `retries_exhausted` | 124 |

首次启动前取消，历史为空。等待重试时取消，只保留已完成的尝试，`result.final_exit_code` 仍是上次尝试的退出码。

## 使用提示

参数拼错时增加重试次数没有帮助。先单独执行分隔符后面的命令，确认失败是否可能自行恢复。
