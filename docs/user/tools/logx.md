# 用 logx 从日志中找出失败请求

用 `logx -h` 快速回忆查找和统计方法，`logx --help` 离线查看全部选项、限制和退出码。

先试两条无需准备文件的命令。末尾的 `-` 表示从管道读取。

```sh
echo "connection refused" | logx --contains refused -
echo "connection refused" | logx --stats -q -
```

第一条显示 `-  -  connection refused`。前两列分别是时间和级别，原文中没有这些信息，所以都用 `-` 占位。第二条只输出 `1`。没有命中时也能成功退出。

**统计 JSONL 会跳过空行。** 若要求每行都是有效记录，请先做[逐行检查和整批校验](../tasks.md#查看这次运行里哪个服务最常出现)，成功后再把同一份原始日志交给 logx。校验报告本身也是 JSON，但它描述的是检查结果。

从 0.18.0 起，直接在终端查看时，消息或来源路径里的 ESC 和制表符会显示成 `\x1b` 和 `\t`，不会改变屏幕颜色或挤乱列。上下文、跟随、`-q` 和无色模式也适用。错误和进度按标准错误是否连接终端单独处理。

管道中的普通文本消息仍可能含有控制字符。查看不熟悉的日志时，直接让 logx 输出到终端。若下游要还原字段，请用 `--json`，跟随时逐行解析 JSON。文本输入中的回车可以分隔日志行。

## 筛选日志文件

在 `app.log` 中写入两行，第一行是 `ready`，第二行是 `connection refused`。

```sh
logx --contains 'connection refused' app.log
logx --json --contains ready app.log
```

第一条只显示第二行。第二条把匹配第一行的结果写成 JSON，适合交给脚本。读取时将标准错误和标准输出分开。

## 按排查目标选择统计方法

- 已知服务名，先[按字段筛选](#按字段锁定服务)。
- 想区分请求多和失败率高，分别看[日志数量](#哪个服务的日志最多)和[各服务的 503 占比](#各服务有多少请求返回-503)。
- 想定位故障开始的时间，可以[每五分钟分组](#每五分钟有多少条日志)或[对照两个时段](#比较两个时段的速率和服务变化)。
- 需要持续观察文件时，见[跟踪日志](#跟踪日志)。

## 从 JSONL 日志筛选

将下面两行保存为 UTF-8 文件 `app.jsonl`。

```jsonl
{"level":"info","msg":"ready"}
{"level":"error","msg":"connection refused"}
```

```sh
logx --input-format jsonl --level error -q app.jsonl
```

只输出 `connection refused`。输入格式由 `--input-format jsonl` 指定，扩展名不会自动切换解析方式。上面的 `--json` 只决定输出格式。每行需要一个字符串消息，默认取 `msg`。若消息写在 `message` 中，加 `--message-field message`。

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

沿用前面的 `api.jsonl`，先看全部服务，再只看第一名。

```sh
logx --input-format jsonl --stats --group-by service api.jsonl
logx --input-format jsonl --stats --group-by service --top 1 --json api.jsonl
```

两个服务各命中一次，按名称排列，第一名为 api。第二条的 `result.stats.by_field` 中 `distinct` 为 2，`groups` 只列 api，`omitted` 为 1，表示另有一次命中未展示。多个文件合并排名，同一路径重复传入会重复统计。上下文不计，没命中仍成功。

同次数先按类型名再按值排序，按 UTF-8 字节升序比较。字符串与数字、布尔值分开。数字用原文区分，`503` 和 `503.0` 属于两组。空字符串、null、缺键分别计数，数组、对象各自汇成一组。字段值会直接显示，请避开敏感字段。

`--top` 接受 1 到 65536。计算排名需要统计所有不同值，超过 65536 组或组值总量超过 4 MiB 时返回 3。可用 `--since` 或 `--field` 缩小范围。单独调小 `--top` 只减少展示组数。

如果程序把同样格式的日志写到标准输出，还可以统计 [runx](runx.md) 保存的记录。假设运行时指定了 `--out events`，逐行日志在 `events/stdout`，执行摘要在 `events/run.json`。请将前者交给 logx。

```sh
logx --input-format jsonl --stats --group-by service events/stdout
```

## 按服务和状态一起统计

将下面四行保存为 UTF-8 文件 `requests.jsonl`。

```jsonl
{"service":"api","status":503,"msg":"重试"}
{"service":"api","status":503,"msg":"重试"}
{"service":"api","status":200,"msg":"完成"}
{"service":"web","status":503,"msg":"重试"}
```

```sh
logx --input-format jsonl --stats --group-by service --group-with status requests.jsonl
logx --input-format jsonl --stats --group-by service --group-with status --top 1 --json requests.jsonl
```

第一条列出三个组合。api 的 503 出现两次，api 的 200 和 web 的 503 各一次。第二条只保留最常见的组合。在 `result.stats.by_pair` 中，`fields` 给出列顺序，`groups[0].values` 依次为字符串 api 和数字原文 503，`count` 为 2。`distinct` 为 3，`omitted` 为 2，表示还有两次命中未展示。将文件名换成 `-` 可从管道读取。

两列都按上面的单字段规则区分类型和值。同次数先比较第一列，再比较第二列。`--top` 对所有组合统一排名。键名按原样读取，逗号和点都可用。请给两个不同的键，各用一次 `--group-by` 和 `--group-with`。重复指定 `--group-by` 仍返回 2。组合统计不支持跟随、时间桶和时段比较。

最多统计 65536 个不同组合，所有组合两列的值合计最多 4 MiB。同一服务出现在不同状态中时，每个组合都要计算服务名所占字节。超限或日志格式错误会返回 3，整次统计无结果。两个字段的值都会显示，请避开敏感信息。

## 各服务有多少请求返回 503

沿用上面的四行 `requests.jsonl`。排查失败请求时可能用了 `--field status=503`。**要算全部请求中的 503 占比，先移除这个筛选**，再用 `--ratio-field` 指定哪些请求算进分子。

```sh
logx --input-format jsonl --stats --group-by service --ratio-field status=503 requests.jsonl
logx --input-format jsonl --stats --group-by service --ratio-field status=503 --json requests.jsonl
```

api 有 2/3 的请求返回 503，占 66.67%。web 为 1/1，占 100.00%。在 `result.stats.by_field.groups[]` 中，`value` 是服务名，`ratio_count` 是分子，`count` 是分母，`ratio_pct` 是百分数，四舍五入到两位。JSON 中的 100 表示 100%。只加 `--top 1` 会保留请求最多的 api，同次数仍按类型名和值升序排列。

下面两条命令可以核对排名和分母。

```sh
logx --input-format jsonl --stats --group-by service --ratio-field status=503 --top 1 requests.jsonl
logx --input-format jsonl --stats --group-by service --ratio-field status=503 --field status=503 requests.jsonl
```

第一条按分母排名，api 的 3 次命中排在 web 的 1 次之前。报告显示未展示 1 次命中，对应 `result.stats.by_field.omitted`。第二条先筛掉了 api 的 200 请求，因此显示 2/2，报告提示已用 `--field` 筛选占比字段。此时 `result.stats.by_field.ratio_key_filtered` 为 true。

分母只计经过全部筛选的直接命中，合并所有输入，忽略上下文。上述标志为 false 时，时间范围或其他字段仍可能限制分母。例如只加 `--field service=api`，会只剩 api 的 2/3。

分子按 `--field` 的规则匹配。状态缺失、为 null 或为数组、对象时只计入分母。服务名缺失和 null 各自成组。没有 503 的组仍显示 0.00%。筛选后没有请求则成功返回空列表。每次只能给一个占比条件，仅限静态 JSONL 单字段分组，不能同时用 `--group-with`、`--bucket`、`--compare-window` 或 `-f`。

结果用 `result.stats.by_field.ratio_key` 标明条件键名。命令行仍会留下条件值，分组值和原有 `--field` 条件也会出现在结果中，请避开敏感信息。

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

## 比较两个时段的速率和服务变化

继续用上面的 `timed.jsonl`。比较 09:00 起的五分钟和 09:05 起的十分钟，按服务查看哪些类别新增或消失。

```sh
logx --input-format jsonl --stats --group-by service --compare-window 2026-12-12T09:00:00+08:00/2026-12-12T09:05:00+08:00 --compare-window 2026-12-12T09:05:00+08:00/2026-12-12T09:15:00+08:00 timed.jsonl
```

两段各命中一次，次数没有变化。后一段时长翻倍，每秒命中数下降 50%。09:05 的记录只进入后一段，api 消失，web 新增。web 在基线中没有命中，次数和速率仍显示差值，百分比显示“无基线”。最后一条没有时间，单独计数。此时 `-q` 给出含无时间记录的总命中数 3。

加 `--json` 后，在 `result.stats.comparison.totals` 查看 `count_delta` 和 `rate_change_pct`。逐组结果在 `comparison.by_field.groups`，`status` 表示新增（added）、消失（removed）或两边均有（retained），`change` 给出对应差异，基线次数为零时两个百分比都是 null。`untimed` 统计无时间命中，`outside` 统计两窗以外和间隔内的命中。两者均计入全局统计。选作分组的值会显示在输出中，请避开敏感字段。

也可以直接用日期比较相邻两天，例如 `logx --stats --compare-window 2026-12-11/2026-12-12 --compare-window 2026-12-12/2026-12-13 app.log`。日期取 UTC 零点，时分秒需精确到整秒且带时区。两段都包含起点、排除终点，先后有序、允许间隔，反向或重叠返回 3。计数按直接命中，速率按整个指定时段计算，采集中断也算在时长里。请指定两次 `--compare-window` 并加 `--stats`，不要同时传 `--since`、`--until`、`--top`、`--bucket` 或 `-f`，组合错误返回 2。沿用全局的 65536 组与 4 MiB 组值上限，超过限制返回 3。

## 从文件时间查到事件时间

[recentx](recentx.md) 筛选文件的时间，logx 筛选文件内每条事件的时间。以 UTC+08:00 的 09:00 至 10:00 为例，两条命令都包含起点并排除 10:00。

```sh
recentx --since 2026-12-12T09:00:00+08:00 --until 2026-12-12T10:00:00+08:00 .
logx --input-format jsonl --since 2026-12-12T09:00:00+08:00 --until 2026-12-12T09:59:59.999999999+08:00 timed.jsonl
```

recentx 的精确上界不含端点，logx 的精确上界含端点。只写日期时，两者都包含截止日全天，recentx 按本地日历，logx 按 UTC。logx 的时间筛选会排除无时间事件。文件修改时间不一定覆盖内部事件的时间，按文件时间预筛可能漏掉目标日志。

扫描目录时名为 `-` 的普通文件仍按文件读取。只有单独传 `-` 才会读取标准输入。Unix 下目录参数中链接后的 `..` 会保留，重新打开输出路径时请保留这些分量。

## 在当前会话启用补全

确认本机 logx 来源可信后，按当前 Shell 选择一段命令。可先单独运行 `logx --completion bash`、`logx --completion zsh` 或 `logx --completion pwsh` 查看脚本内容。Zsh 需先加载 `compinit`。

```bash
source <(logx --completion bash)
```

```zsh
source <(logx --completion zsh)
```

```powershell
$xutilsCompletion = logx --completion pwsh
if ($LASTEXITCODE -eq 0) { . ([scriptblock]::Create($xutilsCompletion -join "`n")) }
```

输入 `logx --level er` 再按 Tab 可补成 `error`。脚本不会在补全时执行 logx。

## 跟踪日志

跟随文件时可用 `logx -f --idle-timeout 500ms app.log`，读到末尾且半秒没有新数据就成功退出。用 `--timeout 5s` 限制总时长，到期返回 124。两种时限都要传正时长，未启用跟随时使用会返回 2。若脚本里的时限、级别或起止时间变量为空，请省略对应选项。显式传空值会在读取前返回 3。`--field key=` 仍可匹配空字符串。

没有匹配时先检查原文和大小写。输入是结构化日志时，先确认每行是不是一个完整 JSON 对象。
