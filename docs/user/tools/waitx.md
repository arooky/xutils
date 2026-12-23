# waitx · 等待文件就绪

只检查一次当前目录是否存在。条件不满足时返回 1，不持续等待。

```sh
waitx --once file .
```

## 检查上游生成的文件

假设上游任务完成后会生成 `ready.txt`。先在演示目录建一个同名文件，验证就绪分支。

```sh
waitx --once file ready.txt
```

只检查一次。文件已经存在时显示 `ready`，立即成功。

## 给等待设置期限

```sh
waitx --timeout 2s file ready.txt
```

文件必须在两秒内就绪。恰好到期或已超时都返回 124，跳过 `--` 后的命令。按时就绪后，命令只执行一次，运行时间不受这两秒限制。

网络探测使用 `--invert` 时，单次探测无应答且总时限还有剩余，可以判为就绪。总时限耗尽时仍返回 124。使用 `--json` 时，查看 `error.code` 是否为 `timeout`，此时 `result.satisfied` 为 `false`，没有 `result.exec`。单看 `last_message` 无法区分两种超时。

`--once` 只检查一次，不进入等待循环。`--timeout 0` 取消总时限，网络探测仍有单次时限。

## 等待文件停止变化

在练习目录准备一份可读的 ready.txt。

~~~sh
waitx file ready.txt --stable-for 500ms --interval 100ms --timeout 5s
~~~

至少两次观察中，同一普通文件的长度和修改时间保持不变，持续半秒后才成功。文件被替换、消失或不满足附加的 --contains 要求时重新计时。空文件也可以稳定。不能与 --once 或 --invert 合用。机器输出增加 stable_for_ms。观察间隔内发生又恢复的变动可能无法发现。

## 确认进程已经退出

在 Linux 上，只检查一次可见进程中是否还有名为 `job` 的进程。

```sh
waitx --once --invert --json name job
```

按内核记录的短名称精确匹配，首尾空格、回车和换行都算名字的一部分。用脚本传参时不要加多余空格。只要确认还有匹配进程，就返回 1。未找到匹配进程且可见进程的名称都已查清时，返回 0。

若没有匹配且部分进程名无法读取，本次检查不会执行 `--` 后的命令。无权读取时返回 5，其他读取异常返回 1 且 `result.last_message` 为 `process table incomplete`。去掉 `--once` 会继续等待，超时返回 124。

## 使用提示

存在不代表写完。由生产方在完成写入后单独创建就绪标记，可以避免过早读取。

[完整参数、结果与退出码](../../tools/waitx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
