# logx · 从日志中找出失败请求

通过管道筛选含 refused 的消息。缺少时间或级别时相应列显示 -，没有命中也成功。

```sh
echo "connection refused" | logx --contains refused -
```

## 筛选日志文件

在 `app.log` 放两行文本，一行含 ready，另一行含 connection refused。

```sh
logx --contains 'connection refused' app.log
```

只看包含完整短语的事件。示例没有时间和级别，输出中这两列以 `-` 占位。

## 保留结构化结果

```sh
logx --json --contains ready app.log
```

查看匹配事件的机器输出。传给后续程序时保持标准错误单独输出。

## 从 JSONL 日志筛选

将下面两行保存为 UTF-8 文件 `app.jsonl`。

```jsonl
{"level":"info","msg":"ready"}
{"level":"error","msg":"connection refused"}
```

```sh
logx --input-format jsonl --level error -q app.jsonl
```

只输出 `connection refused`。输入格式由 `--input-format jsonl` 指定，扩展名不会自动切换解析方式。上面的 `--json` 只决定输出格式。

## 按字段锁定服务

准备一份 UTF-8 文件 `api.jsonl`，每行一个 JSON 对象。

```jsonl
{"service":"api","status":503,"level":"ERROR","msg":"暂不可用"}
{"service":"web","status":200,"level":"INFO","msg":"已就绪"}
```

```sh
logx --input-format jsonl --field service=api --field status=503 api.jsonl
```

两项同时满足，只显示第一条。键区分大小写，点是键名的一部分。值按字符串内容、数字原文或布尔文本比较，所以数字 `503` 与字符串 `"503"` 都能命中，`503.0` 不命中。缺键、null、数组和对象都不命中。条件可与 `-f` 和 `-C` 一起用。条件会出现在命令行和 JSON 结果中，避免直接填入秘密。

## 比较级别和来源

```sh
logx --input-format jsonl --stats --json api.jsonl
```

`matched` 为 2，`stats.by_level` 中的 `info` 与 `error` 各为 1，`stats.by_source` 中 `api.jsonl` 为 2。统计模式不输出事件明细，`events` 为空数组。只想要命中总数可把 `--json` 换成 `-q`。静态统计仅计直接命中，前后文不计数，不支持同时跟随文件。

`--json` 默认输出一个完整对象。配合 `-f` 时每行一个对象，可按行使用 [JSON Schema](../../schemas/logx-output.schema.json) 校验。跟随模式分块读取，保留未完成行和必要的上下文。只监视启动时找到的文件。

## 哪个服务的日志最多

沿用前面的 api.jsonl，先看全部服务，再只看第一名。

```sh
logx --input-format jsonl --stats --group-by service api.jsonl
logx --input-format jsonl --stats --group-by service --top 1 --json api.jsonl
```

两个服务各命中一次，按名称排列，第一名为 api。第二条的 `result.stats.by_field` 中 `distinct` 为 2，`groups` 只列 api，`omitted` 为 1，表示另有一次命中未展示。多个文件合并排名，同一路径重复传入会重复统计。上下文不计，没命中仍成功。

同次数先按类型名再按值排序，按 UTF-8 字节升序比较。字符串与数字、布尔值分开。数字用原文区分，`503` 和 `503.0` 属于两组。空字符串、null、缺键分别计数，数组、对象各自汇成一组。字段值会直接显示，请避开敏感字段。

`--top` 接受 1 到 65536。计算排名需要统计所有不同值，超过 65536 组或组值总量超过 4 MiB 时返回 3。可用 `--since` 或 `--field` 缩小范围。单独调小 `--top` 只减少展示组数。

## 每五分钟有多少条日志

准备 UTF-8 文件 `timed.jsonl`。

```jsonl
{"time":"2026-12-12T09:04:59+08:00","service":"api","msg":"重试"}
{"time":"2026-12-12T09:05:00+08:00","service":"web","msg":"重试"}
{"service":"web","msg":"未记录时间"}
```

```sh
logx --input-format jsonl --stats --bucket 5m timed.jsonl
logx --input-format jsonl --stats --bucket 5m --group-by service --top 1 --json timed.jsonl
```

第一条显示 UTC 时间 01:00 和 01:05 各一次命中，另有一次无时间命中。每个桶包含起点，恰好 09:05 的事件计入新桶。只列非空桶。第二条保留全局第一名 web，每桶另排第一名，分别为 api 和 web。可从 `result.stats.by_time.buckets` 读取，`untimed` 单列无时间命中数。

间隔按 Unix 纪元对齐，接受 1 秒至 24 小时的整秒间隔。最多 65536 个非空桶，桶内合计最多 65536 组及 4 MiB 组值。相同值出现在多个桶时按桶累计。超过限制时返回 3，可增大间隔或缩小范围。

## 从文件时间查到事件时间

[recentx](recentx.md) 筛选文件的时间，logx 筛选文件内每条事件的时间。以 UTC+08:00 的 09:00 至 10:00 为例，两条命令都包含起点并排除 10:00。

```sh
recentx --since 2026-12-12T09:00:00+08:00 --until 2026-12-12T10:00:00+08:00 .
logx --input-format jsonl --since 2026-12-12T09:00:00+08:00 --until 2026-12-12T09:59:59.999999999+08:00 timed.jsonl
```

recentx 的精确上界不含端点，logx 的精确上界含端点。只写日期时，两者都包含截止日全天，recentx 按本地日历，logx 按 UTC。logx 的时间筛选会排除无时间事件。文件修改时间不一定覆盖内部事件的时间，按文件时间预筛可能漏掉目标日志。

扫描目录时名为 `-` 的普通文件仍按文件读取。只有单独传 `-` 才会读取标准输入。Unix 下目录参数中链接后的 `..` 会保留，重新打开输出路径时请保留这些分量。

## 在当前会话启用补全

确认本机 logx 来源可信后，按所用的 Shell 选择一条。Zsh 需先加载 `compinit`。

```bash
source <(logx --completion bash)
```

```zsh
source <(logx --completion zsh)
```

```powershell
logx --completion pwsh | Out-String | Invoke-Expression
```

输入 `logx --level er` 再按 Tab 可补成 `error`。脚本不会在补全时执行 logx。

## 使用提示

没有匹配时先检查原文和大小写。输入是结构化日志时，先确认每行是不是一个完整 JSON 对象。

[完整参数、结果与退出码](../../tools/logx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
