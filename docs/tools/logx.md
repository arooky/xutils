# logx — 文本与 JSONL 日志事件抽取器

> 当前版本：v0.20.0 · 技术栈：Go

> 遵循 [docs/conventions.md](../conventions.md) 全局契约

## v0.20.0 一屏查看日志入口

参考 [ripgrep 的分层帮助](https://github.com/BurntSushi/ripgrep/blob/master/GUIDE.md)，单独调用 `logx -h` 给出两条可从管道执行的示例、零命中语义和日志风险。`--no-color` 可前后同用。显式 `--help` 保留完整选项、示例、约束和退出码。只对这三种根调用选择短版，其他组合沿用解析器，避免把 `--` 后的文件名或参数值当成帮助。

读取 JSONL 时，空行被跳过，因此一次成功的统计无法证明逐行校验通过。严格流程先检查同一份原始输入，失败即停。工具不自动执行校验器。帮助由结果流写出，继续检查断管和退出码。

## v0.19.0 解释占比分母和排名

用 `logx --input-format jsonl --stats --group-by service --ratio-field status=503 requests.jsonl` 查看各服务的失败比例。对照 PowerShell 7.7 的 `Group-Object service`，在分组前加 `Where-Object status -eq 503` 会从分母中剔除其他状态。要看全部请求中的占比，应先分组再在每组内数 503。logx 保留现有一次扫描的统计规则，在装配统计对象时核对解析后的顶层键名，无需回读日志。

仅计算占比时，`result.stats.by_field.ratio_key_filtered` 为布尔值，表示至少一个 `--field` 使用了与 `--ratio-field` 相同的键。值不同、条件重复或没有命中也按键判断。false 不排除其他筛选。普通报告在有同键筛选时给出移除筛选的提示，不在提示中复制条件值。使用 `--top` 时说明按筛选后的分母排名，`omitted` 仍按未展示的命中次数计。`-q`、退出码及原有 `result.fields` 保持不变。

## v0.18.0 终端控制字符

旧版只对结构化输入引用字符串，普通消息、来源路径与诊断中的控制字符可以直接改变终端显示。静态回放和跟随统一在输出字段上处理，原始事件仍用于筛选、统计和 JSON。程序生成的分隔符保留，进度颜色在处理诊断后添加。标准输出和标准错误分别判断，`NO_COLOR` 与 `--no-color` 只关闭程序自己的颜色。

以 Go `strconv.Quote` 的字符串转义为参照，含不可打印字符的字段使用同一套转义并去掉外层引号，普通路径保持原样。保留已有 JSONL 输入的引用规则，不重复转义。重定向的普通消息保留原输出契约，遵循原有 CR、LF、CRLF 分行规则。转义只影响显示，不隐藏敏感内容。

用 `python -B scripts/tests/logx-terminal.py <logx路径>` 在独立 Windows 控制台与 Linux 伪终端对照管道。检查中文、ESC、制表符、上下文和日志分行，分别检查跟随事件、每行 JSON、来源路径、诊断和颜色。

## v0.17.0 各服务的 503 占多少

`logx --input-format jsonl --stats --group-by service --ratio-field status=503 --json requests.jsonl` 读取[四行样本](../user/tools/logx.md#按服务和状态一起统计)。`result.matched` 为 4，`result.stats.by_field` 为

```json
{"field":"service","top":null,"ratio_key":"status","ratio_key_filtered":false,"distinct":2,"omitted":0,"groups":[{"type":"string","value":"api","count":3,"ratio_count":2,"ratio_pct":66.67},{"type":"string","value":"web","count":1,"ratio_count":1,"ratio_pct":100}]}
```

- 本机 PowerShell 7.6.11 对照 `Get-Content requests.jsonl | ConvertFrom-Json | Group-Object service | ForEach-Object { "$($_.Name) $(@($_.Group | Where-Object status -eq 503).Count)/$($_.Count)" }` 得到 api 2/3、web 1/1。默认分组保留成员，缺键与 null 合并，坏行 `!` 在转换时报错。Logx 沿用单字段的类型区分，单遍累计，不留成员。旧命令加 `--field status=503` 会把总命中降到 3，无法单独给出原分母。
- 仅限静态 `--input-format jsonl --stats --group-by KEY`。分子条件只能指定一次，沿用 `--field` 的顶层字面键、首个等号和标量比较规则。`key=` 匹配空字符串，缺键、null、对象和数组不计入分子。缺参数、重复或与 `--group-with`、`--bucket`、`--compare-window`、跟随混用返回 2。显式空条件、缺等号或空键返回 3。读取前校验。
- 跨输入汇总通过全部原筛选的直接命中，邻居不计。每组 `count` 为分母，`ratio_count` 为分子，`ratio_pct` 为百分数，按整数分数四舍五入到百分数小数点后两位。人类轨显示分子/分母与两位百分数。只输出条件键名 `ratio_key`，分组值及原有 `--field` 条件仍可见。未选占比时三个新字段均省略。
- 沿用 `count` 降序、同次按类型名和值的 UTF-8 字节升序，百分比不参与排序。先计全量再取 `--top N`，并列不扩展，`omitted` 按未展示组分母求和。分子为零仍显示，分母为零不建组。无直接命中时成功返回空数组。quiet 只给命中总数，JSON 优先。
- 分子计数的键仅来自已通过 65536 组、4 MiB 值总量校验的全局分组表。错误时不交付部分统计。双平台验收覆盖多文件、管道、筛选、同分、空值、类型、舍入、超限、坏行、输出失败、帮助和三种补全。保留普通测试堆预算，不扩展到时间统计。

## v0.16.0 哪些服务和状态组合最常见

`logx --input-format jsonl --stats --group-by service --group-with status --top 1 --json requests.jsonl` 按两列的组合做一次全局排名。使用[四行样本](../user/tools/logx.md#按服务和状态一起统计)，全部结果依次是 api/503 两次、api/200 一次、web/503 一次。只取第一组时 `result.stats.by_pair` 为

```json
{"fields":["service","status"],"top":1,"distinct":3,"omitted":2,"groups":[{"values":[{"type":"string","value":"api"},{"type":"number","value":"503"}],"count":2}]}
```

- 本机 PowerShell 7.7 对照 `Get-Content requests.jsonl | ConvertFrom-Json | Group-Object service,status` 默认按组名列出三组及其成员，次数为 1、2、1。坏行 `!` 在转换时报错。`'{}','{"status":null}' | ConvertFrom-Json | Group-Object status` 将两条归为一组。Logx 需要区分缺键和 null，保留原始数字写法，扫描出错不交付部分结果。用独立选项指定第二个键，保留含逗号的字面键和原先重复 `--group-by` 返回 2 的行为。
- 仅静态 JSONL，必须有 `--stats` 和一个 `--group-by`。两键按选项角色定序，与传参先后无关。不能与跟随、时间桶或两窗比较同用。组合不当、缺参数、重复分组选项或重复 `--top` 返回 2（`usage_error`）。任一键为空、两键相同或 N 不是 1..65536 的 ASCII 十进制整数返回 3（`invalid_input`）。读取前校验。允许筛选和上下文，沿用含端点的时间窗。跨文件只计直接命中，重复路径重复计，单独的 `-` 读 stdin。
- 两个键都是区分大小写的顶层字面键。复用 Go 标准库解码和单字段分类，重复键取最后一个值。按顺序用两个独立的（类型，值）作为可比较的键。字符串含空串按解码结果，数字按原文，布尔按 true 或 false 文本。缺失、null、数组、对象各按类型归组，值写 JSON null，不比较容器内容。无需额外依赖或拼接分隔符。
- 双字段只增加 `by_pair`，不输出 `by_field`。两项 `values` 与 `fields` 一一对应。按命中数降序，同数依次按第一列类型、值、第二列类型、值的 UTF-8 字节升序。默认 `top` 为 null，列全部组。指定 N 不扩展并列。截取前有 `distinct` 组，未展示组的命中之和为 `omitted`，加上已展示次数等于 `matched`。无命中成功，组列表为 `[]`。人类轨沿用字段、类型和值的转义规则，逐行列两列和次数。`-q` 只显示总命中数，`--json` 优先。分组字段和值可见，请避免敏感字段。
- 先精确计数，最多 65536 个不同组合，所有不同组合两列值的 UTF-8 字节合计最多 4 MiB。相同组合多次命中只占一份，同一值跨组合分别计入预算，无值类型计零字节。超限返回 3（`invalid_input`），不回显组值。小 N 复用候选堆，不放宽限额。最大记录、文件和来源表、输出编码开销另计。
- Windows 和 Linux x64 验收覆盖上述基准、类型及分隔符冲突、调换键顺序、重复键、并列、空结果、文件和管道、换行和编码、晚错、两种上限、写入失败、帮助示例、补全与机器契约。普通扫描堆预算保持不变。

## 显式空值与省略选项

`logx -f --timeout= app.log` 和 `logx -f --timeout "" app.log` 均在访问输入前返回 3，`--idle-timeout` 同理。省略时没有对应时限。未启用跟随却传入任一超时选项，即使值为空也返回 2。显式空的 `--level`、`--since`、`--until` 返回 3。缺少参数仍为用法错误 2。人类轨只在 stderr 诊断，机器轨返回空结果和 `invalid_input`（3）或 `usage_error`（2），跟随时仍为单行错误对象。

对照 pflag v1.0.10 的 `durationValue.Set`，Go 的 `time.ParseDuration("")` 返回错误，`time.ParseDuration("500ms")` 返回半秒。保留字符串解析和 `FlagSet.Changed`，以便在帮助、版本、参数组合和路径用法检查之后依次校验空闲时限、总时限、级别、起点和终点。验收覆盖两种空值写法、首错顺序、未读取 stdin、缺失文件、正时长、默认值、重复标量末值生效及合法的 `--field key=`。

## v0.15.0 两段时间的命中差异

`logx --stats --compare-window 2026-07-26/2026-07-27 --compare-window 2026-07-27/2026-07-28 samples/fixtures/logx/app.log` 比较前后两个 UTC 日的命中次数和每秒命中数。可用不同长度的时间段，速率按整个指定时长平均，包含无事件的时段。仅统计输入可见的直接命中，不推断采集是否完整，不计算显著性，不回读或修改日志。

- 静态 `--stats` 下恰好两次 `--compare-window START/END`，先基线再当前，均含起点、不含终点。允许相接或有间隔。缺参数、次数不符、缺 `--stats` 或与 `--since`、`--until`、`--bucket`、`--top`、`--follow` 同用返回 2。保留全组以免截掉新增或消失组。
- 边界接受 UTC 日期 `YYYY-MM-DD` 的零点或带 Z、±HH:MM 的整秒 RFC3339（如 `2026-07-27T08:00:00+08:00`）。按标准库解析，偏移小时 00–23，分钟 00–59，转 UTC 后年份须为 0000–9999。无时区的时分秒、相对时间、小数秒、空值、非法值、非正时长、逆序或重叠返回 3。用 Unix 秒之差计算时长，避免长时间段纳秒溢出。比较事件时保留已解析的亚秒精度。参数在访问输入前校验，错误不回显时间窗原值。
- 任何静态输入均适用。原有消息、级别、字段及路径筛选先执行，重复输入、续行继承时间、上下文仅计直接命中的规则不变。全局统计仍含无时间及两窗外命中。只有启用比较时，[机器轨](../schemas/logx-output.schema.json) 的 `result.stats.comparison` 才出现。`baseline`、`current` 各有 UTC 整秒的 `start`、`end` 及正整数 `seconds`。`untimed` 是无时间命中数，`outside` 是带时间但落在两窗外（包括间隔）的命中数，二者加两窗次数等于 `matched`。
- `totals` 中 `baseline_count`、`current_count` 与各自除以秒数的 `baseline_per_second`、`current_per_second` 给出前后数量及速率。`count_delta`、`per_second_delta` 均为当前减基线。`count_change_pct`、`rate_change_pct` 为对应差值除以对应基线再乘 100，速率及百分比按双精度计算。基线次数为零时两项百分比均为 JSON null，人类轨写“无基线”，仍保留差值。无命中也成功。
- 同用 `--input-format jsonl --group-by KEY` 时增加 `comparison.by_field`，含 `field`、新增组数 `added`、消失组数 `removed` 及 `groups`。只列在任一窗出现的组，沿用全局分组顺序（含窗外与无时间命中的全局次数降序，同次按类型、值升序），无组输出空数组。组的 `type` 与 `value` 沿用全局分组规则，`status` 为仅当前有的 `added`、仅基线有的 `removed` 或两边都有的 `retained`，`change` 与 `totals` 同结构。每组仅额外保存两份计数，键集是已校验全局表的子集。全局仍限制 65536 组与 4 MiB 值总量，超限返回 3，输入中途失败不返回部分统计。
- 人类轨显示两窗边界、时长、无时间及窗外次数、总计和可选逐组差异。字符串按已有规则转义，选作分组的值会完整显示，避免选用敏感字段。quiet 仍只显示全局命中数，JSON 优先。验收涵盖不等长窗口、跨时区、边界和间隔、无时间、空基线、类型区分、晚错、限额、旧命令、三种补全、帮助示例及两轨输出。

## v0.14.0 按时间统计与文件路径修正

`logx --stats --bucket 5m app.log` 显示每五分钟直接命中的事件数。适用于静态文本和 JSONL，文件、目录和单独 stdin 均可。时间筛选、字段筛选和重复输入沿用全局统计规则。无数据仍成功。命令不跟随增长，不补齐空桶，不推断缺失时间，不提供日历月、时区切换或滑动窗口。

- `--bucket D` 只可指定一次，须同时给 `--stats`。缺值、重复、组合错误（含 `-f`）返回 2 和 `usage_error`。D 按 Go 标准库 `time.ParseDuration` 解析，解析结果须为 1 秒至 24 小时内的整秒数，例如 `5m`、`1h30m`。空值、非法值或超限返回 3 和 `invalid_input`。先校验再访问输入。
- 按 Unix 纪元起算的固定秒数向下取整，以 UTC 表示，含起点、不含终点，负时间同样向下取整。先执行原有的含首尾时间筛选，恰在桶边界的命中落入新桶。无时间命中计入全局统计，另计 `untimed`，不进入任一桶。任一时间筛选会先排除无时间事件。沿用文本续行继承规则。
- [JSON Schema](../schemas/logx-output.schema.json) 的 `result.stats.by_time` 仅启用时出现。例如 `{"seconds":300,"untimed":1,"buckets":[{"start":"2026-11-20T00:00:00Z","count":2}]}`。仅列非空桶，按起点升序。起点为四位年份的 UTC RFC3339 时间，越界返回 3。每个 count 为正，合计加 untimed 等于 matched。没有带时间的命中时 buckets 为 `[]`。
- 同用 `--input-format jsonl --group-by KEY [--top N]` 时保留全局排名。另在每个桶内给出 `by_field`，含 `distinct`、`omitted` 和 `groups`。组结构、排序及截取同全局，逐桶独立排名，组次数加 omitted 等于本桶 count。人类轨同源显示间隔、无时间数、起点、次数及可选的每桶排名。quiet 仍只给总命中数，JSON 优先。
- 全局分组限制不变。时间表额外允许最多 65536 个非空桶、全部桶合计 65536 个桶内组和 4 MiB 桶内组值（同值跨桶重复计预算）。超出任一限额返回 3，不返回部分结果。原有来源、文件列表、最大记录及输出编码开销另计。使用 Go 标准库计时和排序。高基数小 N 在完整计数后以最差候选为堆顶，减少排序工作集，保留全量计数限制。
- 对照 Go 标准库 `time.Unix(-1, 0).UTC().Truncate(5*time.Minute)` 得到 1969-12-31 23:55 UTC。采用同样的半开区间。对不能整除一天的间隔显式采用 Unix 纪元对齐，整数秒运算避免跨世纪纳秒溢出。
- 只有显式传入单个 `-` 才读 stdin。目录扫描到的同名文件保留可重新打开的相对路径，如 Unix 下的 `./-`。Unix 将形如 `link/../data` 的目录参数交给文件系统逐段解析，递归、排除、来源显示及跟随保持对象一致。Windows 保持现有平台路径规则。
- 验收覆盖双平台路径、静态与跟随、无时间和无结果、边界和时区、乱序、重复输入、分组排名差分、资源限制及静态失败、双轨、帮助示例、补全、smoke 与 Schema。现用 [recentx](recentx.md) 查询文件时间时，日期按本地日历、精确上界排除。logx 查询事件时间时，日期按 UTC、精确上界包含。

### 排名开销对照

在 `xutils-go` 下运行 `go test -run '^$' -bench '^BenchmarkStatsFinish$' -benchtime=5x -count=3 ./internal/logx/core`。使用同一份计数表比较全量排名和前十组，先确认结果前缀一致。此项只测排名，文件读取和 JSON 编码另计。

## v0.13.0 按字段统计与前 N 组

`logx --input-format jsonl --stats --group-by service [--top 20] api.jsonl` 在静态摘要中增加一份跨输入的字段统计。保留 `scanned`、`matched`、筛选元数据、`events=[]`、`by_level` 和 `by_source`。只累计所有筛选都通过的直接命中，重复路径重复计数，邻居与未命中记录不计。可读普通文件、目录和单独的 stdin。无命中仍成功，组列表为空。普通统计和跟随结果不带新字段。人类轨在来源之后列出分组字段、展示/总组数、未展示的命中数及类型、值和次数，字符串加双引号并转义，quiet 仍仅给命中总数，JSON 优先。

- `--group-by KEY` 按顶层字面键取值，键名区分大小写，点无特殊含义，重复键以后者为准。统计原始字段，映射和级别规范化不改写分组值。与 `--field` 可组合。空串是有效的字符串组。数组和对象各按类型汇总，不展开、序列化或比较容器内容。分组值可能含敏感信息，请避免选择密码、令牌或私人消息字段。
- [机器 Schema](../schemas/logx-output.schema.json) 中的 `result.stats.by_field` 含 `field`、`top`（未指定为 null）、`distinct`（截取前组数）、`omitted`（未展示的命中总数）和 `groups` 数组。每组 `{type,value,count}`，count 为正整数。type 为 `string` 时 value 是 JSON 解码后的原字符串，`number` 为数字原文字符串（1、1.0、1e0 分开），`boolean` 为字符串 true 或 false。缺失、null、数组和对象分别为 `missing`、`null`、`array`、`object`，value 为 JSON null。各组次数之和加 omitted 等于 matched。
- 精确计数后按次数降序、类型名升序、值升序排序，后两项按 UTF-8 字节比较。默认展示全部组。指定 `--top N` 后恰好取前 min(N, distinct) 组，同次数不扩展。N 为 1..65536 的 ASCII 十进制整数。两选项只能各用一次。重复、缺值、缺 `--stats` 或 `--input-format jsonl`、单用 `--top`、混用 `-f` 均返回 2 和 `usage_error`。空键或 N 非法返回 3 和 `invalid_input`，参数在打开输入前校验。
- 额外分组表最多 65536 组，各组值的 UTF-8 字节数之和最多 4 MiB。超出任一边界返回 3 和 `invalid_input`，不给部分结果或近似排名，错误不回显分组值。前 N 仅限制输出，不放宽限制。保留原扫描的最大单行、来源和文件列表开销，按组索引和排序，额外空间受组数、值字节和输出编码开销限制，不随重复命中次数增长。复用 Go 标准库解析与排序，无新增依赖。
- 本机 PowerShell 对照 `'api','web','api' | Group-Object | Sort-Object Count -Descending | Select-Object -First 1 Count,Name` 得到 2 次 api。沿用计数排名任务，补足 JSON 类型区分、稳定并列顺序和扫描失败无结果的约束。验证包含类型、空与缺失、多文件、直接命中、无结果、上下限和高基数超限、静态错误、帮助样例、补全、smoke 和机器契约。

## v0.12.0 结构化筛选、静态统计与补全

面向从一批日志里查出特定服务的事件、判断错误集中在哪份文件的任务。沿用单一事件模型。与 `jq select` 和 `grep -c` 的使用场景相近，只支持顶层等值条件和固定分组，避免要求调用者写查询表达式。缺省仍输出原有时间线和 JSON 结构。跟随时分块读取、初始快照、资源上界及回归见[跟随模式设计](logx-follow.md)。

### 按 JSONL 字段筛选

`logx --input-format jsonl --field service=api --field status=503 -`。仅限显式 JSONL 输入。可重复，所有条件与原筛选条件取交集。静态、跟随和上下文使用同一直接命中判定。先按原规则验证完整记录，即使字段不匹配也不能略过坏记录。

按第一个 `=` 分割，左侧为非空顶层字面键，点无特殊含义，右侧可为空或包含 `=`。两侧保留空白，区分大小写。按原对象解析器解码，重复键取最后一个值。字符串比较解码后文本，数字比较原始 JSON 写法（`1` 和 `1.0` 不同），布尔值比较 `true` 或 `false`。同一文本可同时匹配数字和字符串或布尔值和字符串。缺键、null、对象、数组均不命中。未启用时不保留额外字段。指定时 `result.fields` 回显原始条件，调用方应注意命令参数和结果中可能包含敏感数据。

### 按级别和来源统计

`logx --stats --level error app.log` 只输出摘要。复用原扫描和过滤过程，按规范化级别（包括 `unknown`）和事件来源路径各计一次直接命中。来源按事件路径原文合并，重复输入重复计数，stdin 记为 `-`。上下文窗口可用，邻居不进入计数。无命中仍成功，两组均为空对象。人类轨显示扫描和命中总数以及两组明细，级别按严重度递增、unknown 在后，来源按路径字典序并以双引号转义。quiet 只输出命中总数。JSON 保留 `scanned`、`matched`、`events=[]` 和筛选元数据，新增 `stats.by_level`、`stats.by_source`，只包含正计数。两组各自之和都等于 `matched`。只维护分组计数，无需为统计排序或暂存事件。指定上下文时仍校验并回显窗口大小，统计过程跳过邻居缓冲。普通查询无 `stats` 字段。

`--stats` 与 `--follow` 混用、文本输入使用 `--field` 或选项缺值返回 2。条件缺等号或键为空返回 3。先校验参数，再访问输入。静态失败仍无部分结果。使用 Go 标准库 JSON 解码与现有 pflag，不增加依赖。

### 补全与机器契约

单独执行 `logx --completion bash`、`logx --completion zsh` 或 `logx --completion pwsh` 输出静态脚本，也接受等号赋值。未知 Shell、重复或混用返回 2。脚本从公开参数生成，补全长短选项、输入格式、级别与 Shell 枚举，在 `--` 后停止提示选项，不执行 logx 或修改配置。输出失败沿用原写出规则。

[JSON Schema](../schemas/logx-output.schema.json) 使用 Draft 2020-12，根入口验证静态对象或 JSONL 中的一行。专用 `#/$defs/line` 额外要求成功行恰有一条事件并禁止统计，失败行沿用错误对象。流中每行独立校验。字段计数总和、事件序和关联条件另由行为测试核实。必测结构化字段类型/缺键/重复/多条件、上下文、静态和跟随、坏记录、无命中、多来源、命令示例、写入失败、三 Shell 真实消费与 Schema 正负例。

## v0.11.4 日常使用

根帮助首例为 `echo "connection refused" | logx --contains refused -`。通过管道筛选含 refused 的消息。缺少时间或级别时相应列显示 -，没有命中也成功。未知选项、缺值和无效选项值在标准错误中用中文说明。保留原有机器错误消息、默认结果、退出码和参数语义。

## v0.11.3 帮助分层与代表任务

根帮助先给出一句话定位与路径/stdin 用法，再按「筛选已有日志」「跟随追加日志」展示代表任务；完整选项按输入、筛选与上下文、跟随、输出与通用分组。未指定 `-f` 时读完退出；默认文本输入、人类轨输出、无过滤、无上下文。保留每个选项及解析器默认值，不新增子命令、flag、格式或业务能力。根帮助用「一个 JSON 对象」「每条事件一行 JSON 对象」说明输出，字段契约仍见本文 §4。

帮助示例采用仓库生成夹具，按任务分组；既有十四条示例均保留行为断言。时间过滤测试注入固定时刻和受控输入；跟随代表任务在临时普通文件真正追加日志，断言初始和追加事件及 JSONL 结构。帮助显示 stdin 必须单独 `-`、JSONL 输入须显式选择、目录不跟随子目录链接且跟随时不发现新文件，以及静态内存/临时磁盘与 follow 的真实资源边界。退出码保留完整数字清单与简短含义，详细触发条件仍由本文退出码表承载。

兼容范围：事件解析、过滤、排序、F05 有界静态扫描、JSON 字段与 follow 时序不变，版本字段更新为 `0.11.3`。保留并加强 v0.11.2 输出失败测试：stdin 持续打开、未指定任何业务超时，首个写入错误仍及时取消；测试看门狗仅防挂死，不参与产品退出。双平台完整 Go module test/vet、原生优化产物及指定 BinariesRoot smoke 必需通过；macOS 本轮未实跑。

## v0.11.2 输出失败契约修复

follow 人读/quiet 与 JSONL 在首个 stdout 写入错误后停止继续写入、取消跟随并返回 1；静态扫描沿用已存在的错误处理。已写出的部分字节无法撤回，不在损坏的 stdout 上追加错误 envelope。帮助、版本、业务结果与成功路径的诊断输出均检查首个写入错误；短写且未返回 error 按 io.ErrShortWrite 处理，失败后不再向同一底层流写入。退出码优先级：已有业务非零码保持；仅原成功（0）转换为 I/O 失败（1）。正常数据内容与 JSON 字段保持不变。回归通过真实 CLI 注入立即失败与部分写入后失败的 writer，保留旧红新绿证据；不新增 flag 或依赖。 Unix 原生 fd1/fd2 的真实无读端管道可能在错误返回给 CLI 前由 Go 默认 SIGPIPE 终止；本次 Linux 实测为信号 13（父进程 returncode=-13，shell 常呈现 141），不把该平台信号终止冒写成显式返回 1。上述退出码优先级适用于能够返回到 CLI 的 I/O 错误。

## v0.11.1 资源修复（F05）

静态扫描改为64KiB起始缓冲的物理行迭代（LF/CRLF/CR/末行），每条事件即按原解析器/Filter.Match处理；上下文复用已验证的StreamWindow，窗口按文件和重复参数隔离。普通文件与stdin不再ReadAll/ReadFile或全事件保留。无命中输入的活跃内存仅为读缓冲、最大物理行、解析前态及最多B条前上下文，不随总文件字节增长。允许任意长度记录和显式大B，因此上界含最大记录/窗口大小，不冒称固定总进程内存。沿用先完整检查NUL、再UTF-8、再JSONL记录错误的优先级；发现解析错误仍完成编码验证，失败前不输出静态结果。

CLI选中的事件同源进入4MiB估算工作集的EventStore。单文件始终保源顺序；多文件无论输入自身有序或乱序，均按原比较器（有时间优先、瞬时值、FileIndex、物理行）稳定排序，不假定每份文件已排序。未超事件工作集预算时在内存排序。单文件溢写后只维护一个连续gob顺序流、一个encoder和一个写句柄，不积累段路径。多文件将有序段写入本任务新建的0700私有临时目录，使用标准库gob保留完整Event内部字段；扫描期间按32进制在线分层归并，每层最多31段，第32段立即归并后向更高层进位，不等EOF。R为已溢写原始段数，层数O(log32 R)，稳态段索引最多31×层数，进位中多一个段引用、结束归并下一层引用另计O(log R)；不会把全部历史段路径留到输入结束。扫描期间最多32读+1写共33个本实例文件同时打开；结束按原段先后收集剩余层段后受限路数归并，保留相同键的真正稳定顺序。磁盘耗尽/权限/溢写损坏沿用io_error/退出1，清理本任务独占临时目录。预算不含输入最大记录、上下文窗口与运行时；特大单事件可单独成段，不把文件大小或记录长度当新拒绝条件。

人读与单JSON envelope从同一EventStore逐事件渲染；report的scanned/matched/过滤字段/事件结构不变，JSON仍pretty、非follow不改JSONL。所有文件验证与外部归并成功后才开始stdout；输出端失败可能留下部分结果并返回1，符合I/O失败语义。内部兼容ScanFiles接口收集选中事件以返回LogReport，空间随返回结果量增长；产品CLI使用有界回放，不把便利接口描述成固定内存。

follow的增量读取、轮转、上下文与JSONL时序不改，需要完整回归；原有follow初始快照/返回报告保留的选中结果不宣称由静态修复一起变为有界。

采用Go官方[Scanner分割接口](https://pkg.go.dev/bufio#Scanner)、[heap](https://pkg.go.dev/container/heap)及[GNU sort外部多路合并](https://www.gnu.org/software/coreutils/manual/html_node/sort-invocation.html)的成熟处理方式，不引入新module。验收包含旧解析/窗口差分、跨块字符/BOM/CRLF、无命中16/64MiB内存、强制多轮溢写/乱序稳定顺序/故障清理、完整follow回归、双平台全module test/vet与优化产物smoke。
> 负责人：xutils-go 线 · 日期：2026-11-03
> logx 是 Go 项目（`xutils-go/`）的第十个工具。落地路径：`cmd/logx` + `internal/logx/{cli,core,output}`（避开 sizex 已占用的 `internal/{cli,core,output}`）。早期方案中的 ingest / Event Log / SQL / Nginx / AI explain 全部降为非目标；v0.1 读一份文本日志抽事件；v0.2 升格多文件按时间戳合并；v0.3 升格相对时间窗；v0.4 升格 `--follow` / `-f`；v0.5 升格 `--json` 与 `-f` 同用时为 JSONL；v0.6 升格目录递归：位置参数若是目录，递归普通文件（不跟随目录链接），可重复 `--exclude`。缺省文件路径行为与 v0.5 兼容。无 `-f` 的 `--json` 仍是单个 envelope。v0.6.1 不新增 flag，只稳定分块解码与 follow 停止。v0.6.2 不新增 flag，只让 `--follow` 在路径指向另一个文件时丢掉未完成片段并从字节 0 重读，并把版本串对齐到 0.6.2。**v0.7 新增 `--contains <literal>`**：按已提取 `message` 做区分大小写的字面子串过滤，不做搜索索引或多行事件重构。**v0.8 新增 `--regex <pattern>`**：用 Go 标准库 `regexp`（RE2 语法）对已提取 `message` 做搜索匹配，每次运行只编译一次；仍只做单事件消息过滤，不加专用 parser、索引或 ELK。**v0.8.1 不新增 flag**：续行 `message` 在去掉行终止符后原样保留（含缩进、尾部空格、tab 与 Unicode 空白）。普通非续行两端修剪、空行、继承范围、`raw` 与排序不变。**v0.9 新增 `-A/--after-context`、`-B/--before-context`、`-C/--context`**：静态扫描在每个文件抽完事件后，用既有 `Filter.Apply` 标出直接命中，再按事件下标取前后窗口的并集，最后才做多文件时间线合并。不传这些 flag 时，事件集合、人类轨与 JSON 字段集合除 `version` 外与 v0.8.1 相同。v0.9 时上下文不能与 `-f` 同用。**v0.10 让 `-A` / `-B` / `-C` 可与 `-f` 同用（流式上下文）**：初始阶段沿用 v0.9 静态窗口；跟随阶段按文件（stdin 为一个流）独立维护「最近 B 条未输出事件」缓冲与剩余 after 计数，已输出事件不重复，轮转或截断时清空。不传上下文 flag 时 follow 与静态扫描的行为、JSON 字段集合除 `version` 外与 v0.9.0 相同。

## v0.11.0 结构化日志输入

`logx --input-format jsonl [既有选项] <path...|->` 逐行读取结构化日志。默认 `--input-format text` 沿用文本抽取。输入格式独立于输出选项 `--json`，始终显式选择，不按扩展名或内容推断。以下历史文本解析规则仅适用于 text。

| 选项 | 默认顶层字面键 | 值的含义 |
|---|---|---|
| `--message-field KEY` | `msg` | 必需字符串，允许空，解码后保留全部字符 |
| `--time-field KEY` | `time` | 缺失或 null 表示无时间，否则为含时区的 RFC3339 / RFC3339Nano 字符串 |
| `--level-field KEY` | `level` | 缺失、null 或未知字符串为 unknown，其他字符串沿用级别别名，拒绝其他类型 |

映射只适用于显式 jsonl。键区分大小写、非空、彼此不同，点按字面匹配。缺值、未知选项、在文本模式指定映射返回 2；格式名非法、键为空或重合返回 3。校验在文件访问及 stdin 读取前完成。

每个非空白物理行须为单个 UTF-8 JSON 对象。使用 Go 标准库 encoding/json 解码到顶层键表，同名键保留最后一个值，孤立的转义代理项按标准库规则替换成 U+FFFD。数组、标量、null、多个值和语法错误返回 3。兼容文件首 UTF-8 BOM、单独 CR，支持 LF、CRLF 及无换行末行。空白行计入物理行号。raw 保存移除 BOM 和行终止符后的原行；忽略其他属性，每行独立，不从 message 推断时间或级别。

过滤、上下文、按文件窗口、多文件排序和计数均复用 Event/LogReport。文件、目录、多路径、单独 stdin 均可跟随。轮转或可观测截断清空半行及窗口，保留映射。暂时 EOF 保留半行，最终 stdin EOF 或文件 idle 冲刷末行；取消时同样冲刷，坏末行优先返回 3。总超时到期优先返回 124。已经处理的完整坏记录立即返回 3。静态错误 result=null；流中已发出的事件保留，随后按既有错误 envelope 结束。invalid_record 仅给物理行号及类别，不回显记录内容。人类轨和 quiet 对 JSONL 的 message 按 Go 双引号字符串规则转义并去除外层引号，JSON 轨保存逻辑字符串。两种输入共用既有输出字段。

示例：

```sh
logx --input-format jsonl --level warn --json samples/fixtures/logx-jsonl/app.jsonl
logx --input-format jsonl --message-field body -q samples/fixtures/logx-jsonl/custom.jsonl
```

验收要求为 win-x64 与 linux-x64 的全 Go module test/vet、优化产物 version/help、功能与 logx smoke。保留既有平台兼容。本版不展开任意属性，不提供 JSONPath、查询表达式或嵌套映射。

## 1. 一句话定位

logx 读 **≥1 份**文本或 JSONL 日志（普通文件或目录），抽出带时间戳与级别的事件，可按最低级别、时间窗（绝对时刻或相对「现在」的 duration）、已提取 message 的字面量子串或 Go 正则过滤后打**一条**时间线；多文件按时间戳合并。可用 `-A` / `-B` / `-C` 在直接命中前后按**事件**补上下文（静态扫描与 `-f` 均可）。目录递归普通文件，不跟随目录链接。可选 `--follow` / `-f` 在打出当前命中后继续跟随文件增长。`--json` 与 `-f` 同用时按 JSONL 流式写出（每条输出的事件一行完整 envelope；未启用上下文时即每条新匹配事件一行）；缺省不加 `-f` 时 `--json` 仍是单个 envelope。**不是 ELK**，不做 Windows Event Log ingest、不做 SQL/Nginx 专用解析、不做 AI explain。

核心边界（防止功能膨胀）：

- 默认输出事件时间线，可补上下文或跟随增长。静态查询可用 `--stats` 汇总所有输入中的直接命中。JSONL 支持按顶层字段筛选和分组。`--contains` / `--regex` 只匹配单条已提取的 `message`，上下文窗口不改变匹配条件。不建索引，不写回。
- 通用启发式解析（行首时间戳 + 级别词），不是某种日志格式的完整 parser。
- 读文件是 I/O，不得把文件系统当成纯函数。墙钟也是 I/O：相对窗以一次运行开始时冻结的 now 计算；跟随的空闲/总时限同样注入时钟与休眠，禁止把 `time.Now` / `time.Sleep` 当纯函数。解析与过滤在给定 now 后是纯函数。
- 输入必须由用户显式给出 ≥1 个路径（或单独 `-` 表示 stdin）。路径可以是普通文件或目录；目录递归收集普通文件。缺省不加 `-f`，与 v0.5 一次性读完兼容。

### 1.1 与 linex / encx 的分界

| | logx | linex | encx |
|--|------|-------|------|
| 动作 | 提取、筛选和统计事件 | 数行（总行/空行/非空/最长行） | 检查/转换编码与换行 |
| 输入 | ≥1 份文本或 JSONL 日志（文件 / 目录 / stdin） | 文件 / 目录 / stdin | 文本文件 |
| 输出 | 事件时间线或命中摘要 | 行统计摘要 | 编码/换行报告 |
| 读什么 | 文件、目录递归或 stdin（I/O） | 文件/目录/stdin（I/O） | 文件（I/O） |

「这些日志里发生了什么」用 logx；「这份文本有多少行」用 linex；「这份文件是什么编码」用 encx。不改 linex / recentx。

### 1.2 对标与取舍

| 工具 | 核心能力 | logx 采纳 | logx 不采纳 |
|------|----------|-----------|-------------|
| 早期方案 `logx ingest/query/correlate/explain` | 多来源统一事件 | 抽事件 + 级别/时间窗 + 多文件按时间戳合并成一条时间线 | Event Log / SQL / Nginx ingest、query 语言、correlate、AI explain |
| `grep -F` | 按字面量子串过滤 | v0.7 `--contains`：对已提取 `message` 做区分大小写的 `strings.Contains` | 搜索索引、跨事件拼接 |
| `grep -E` / `rg` | 按正则过滤行 | v0.8 `--regex`：Go `regexp`（RE2）对已提取 `message` 做搜索匹配；可用内联标志 `(?i)` | PCRE 反向引用/环视、`-i` 等专用开关、匹配高亮、`-o` 抽取、跨事件拼接 |
| `grep -A/-B/-C` | 命中前后的上下文 | v0.9 静态扫描按**事件下标**取窗口并集；只有中心事件过过滤，邻居可不过滤。v0.10 与 `-f` 同用时按文件流式维护前缓冲与后计数（对照 `tail -f \| grep -C` 的行为，但按事件计） | 按物理行计数、空行占额度、跨文件窗口、`--` 组分隔符 |
| `tail -f` | 先读现有再跟随增长 | `--follow` / `-f` 先输出当前已匹配事件，再解析追加的新行 | 多文件 header 分隔、`--pid`、inotify 专用；跟随时自动发现新文件 |
| ELK / Loki | 索引与检索 | 无 | 服务端、索引、仪表盘 |
| emptyx `--exclude` | glob 排除 | 分隔符归一 `/`、相对路径 + 裸名、可重复 OR、根自身不参与 | 不复制 emptyx 源码、不抽共享包 |

入口形态（conventions §1.1）：只有一个核心动作——「抽这些日志的事件并打一条时间线」，故 **平坦式**（无子命令）。`<file>...` 是名词参数，`--level` / `--since` / `--until` / `--contains` / `--regex` / `-A` / `-B` / `-C` / `--follow` / `--exclude` 只修饰过滤、上下文或读取范围。

## 2. 命令面

```
logx [选项] <file>...
```

`command` 字段恒等于工具名 `logx`（对齐 sizex / urlx / recentx 平坦式惯例）。

| 位置参数 | 约束 |
|----------|------|
| `<file>...`（≥1） | 普通文件或目录；或**单独一个** `-` 表示 stdin（无 `-f` 时整份读完；有 `-f` 时按行跟随直到流 EOF） |
| 缺省 | 用法错误（退出码 **2**） |
| `-` 与路径混用，或多个 `-` | 用法错误（退出码 **2**） |

顶层路径用 `Stat` 判定（文件符号链接跟随目标，与 v0.5 兼容）。判定为普通文件则直接读；判定为目录则递归。其它非普通文件 → `not_a_file` / **3**。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1 | 读一份文本；抽时间戳/级别/消息；`--level` / `--since` / `--until`；双轨时间线 | 已发布 `logx-v0.1.0` |
| v0.2 | 接受多个文件路径（≥1）；按时间戳合并成一条时间线；JSON 标明每条事件的 `path` | 已发布 `logx-v0.2.0` |
| v0.3 | `--since` / `--until` 除绝对时刻外，接受相对窗 `10m` / `1h30m` / `500ms` | 已发布 `logx-v0.3.0` |
| v0.4 | `--follow` / `-f`：先输出当前已匹配事件，再跟随文件增长追加新行；`--idle-timeout` 在 EOF 后空闲结束（0）；`--timeout` 总时限（124） | 已发布 `logx-v0.4.0` |
| v0.5 | `--json` 与 `-f` 同用时改为 JSONL：每条新匹配事件一行完整 envelope；无 `-f` 的 `--json` 仍是单个 envelope | 已发布 `logx-v0.5.0` |
| v0.6（已发布） | 位置参数若是目录，递归普通文件（不跟随目录链接）；可重复 `--exclude`；多文件仍按时间戳合并 | 已发布 `logx-v0.6.0`（本版不覆盖） |
| v0.6.1（已发布） | 无新 flag。跨 Read 的 CRLF、BOM 与半个 UTF-8 不再被误切或整文件拒绝；Stop 后不再把 stdin 读协程堵在发送上 | 已发布 `logx-v0.6.1`（本版不覆盖） |
| v0.6.2（已发布） | 无新 flag。`--follow` 按路径跟随时记住打开时的文件身份；路径换成另一个文件（同尺寸或更大替换）时丢弃旧文件未完成片段，偏移与 Extractor 归零，从新文件字节 0 读取。同一文件追加、原文件截断、固定文件列表、不重新扫描目录保持不变 | 已发布 `logx-v0.6.2`（本版不覆盖） |
| v0.7（已发布） | `--contains <literal>`：对已提取 `Event.Message` 做区分大小写的字面子串过滤（`strings.Contains`）。与 `--level` / `--since` / `--until` 取 AND。未传时行为与 JSON 字段集合不变；传入时 `result.contains` 为该字面量 | 已发布 `logx-v0.7.0`（本版不覆盖） |
| v0.8（已发布） | `--regex <pattern>`：用 Go 标准库 `regexp` 对已提取 `Event.Message` 做搜索匹配（`Regexp.MatchString`），每次运行编译一次。与 `--level` / `--since` / `--until` / `--contains` 取 AND。未传时行为与 JSON 字段集合不变；传入时 `result.regex` 为原始模式 | 已发布 `logx-v0.8.0`（本版不覆盖）。不改解析方言、监听策略、`go.mod` |
| v0.8.1（已发布） | 无新 flag。续行 `message` 改为去掉行终止符后的原行，保留缩进、尾部空格、tab 与 Unicode 空白，不再从右侧修剪。普通非续行 message 两端修剪、空行规则、同一文件继承、`raw` 与排序不变。`--regex` / `--contains` 仍只匹配这条保留后的 `message` | 已发布 `logx-v0.8.1`（不覆盖 `logx-v0.8.0`）。不改命令面、正则语义、`go.mod` |
| v0.9.0（已发布） | `-A/--after-context <n>`、`-B/--before-context <n>`、`-C/--context <n>`。静态扫描在每个文件 `Extract` 之后、`sortMatched` 之前，用 `Filter.Apply` 确定直接命中，再按事件下标取 `[i-B, i+A]` 的并集。`matched` 只计直接命中；`events` 是并集。未指定时不输出 `role` / `before_context` / `after_context` | 已发布 `logx-v0.9.0`（本版不覆盖）。当时不与 `-f` 同用 |
| **v0.10.0** | `-A` / `-B` / `-C` 可与 `-f` 同用（流式上下文，§2.2.5）。初始阶段沿用 v0.9 静态窗口；跟随阶段按文件独立维护前缓冲与 after 剩余计数，已输出事件不重复，初始窗口延续到跟随阶段，轮转/截断时清空。启用上下文时 `-f` 人类轨也有角色列，JSONL 每条输出事件一行并带 `role` 与上下文回显 | 附注标签 `logx-v0.11.0`。不改静态上下文语义、Extractor、`Filter.Apply` 谓词、轮转/截断规则、JSONL 完整 envelope 形状（§4.5 仍待裁决）、`go.mod` |
| **v0.11.0（已交付）** | JSONL 显式输入与字段映射 | 见文首结构化日志输入契约 |
| **v0.17.0** | JSONL 单字段分组的条件命中占比 | 见文首 |
| **v0.16.0** | JSONL 按两个字段组合统计与排名 | 见文首 |
| **v0.15.0** | 两段时间的次数、速率与分组差异 | 见文首 |
| **v0.14.0** | 静态时间桶统计及目录路径修正 | 见文首 |
| **v0.13.0** | JSONL 静态统计按字段分组，可选前 N 项 | 见文首 |
| v0.12.0 | 字段筛选、静态统计、三 Shell 补全和跟随资源改进 | 见文首 |
| 长期候选（仅记录） | 专用 parser、ELK、索引 | 见 §6 |

v0.6 兼容：只传普通文件、不传 `--exclude` 时，命令行、过滤规则、人类轨布局与 v0.5 相同（当时 envelope `version` 升为 `0.6.0`；JSON 新增 `exclude`，未指定为 `null`）。无 `-f` 的 `--json` **不得**悄悄变成 JSONL。目录递归是新增能力，不改变「给出一个普通文件」的字段形状（`path` / `paths` / `events[].path` 仍是该文件）。v0.6.1 兼容：命令面与 JSON 字段形状与 v0.6.0 相同，仅 envelope `version` 升为 `0.6.1`。v0.6.2 兼容：命令面与 JSON 字段形状与 v0.6.1 相同，仅 envelope `version` 升为 `0.6.2`；修正的是路径轮转漏读新文件前缀，不新增字段。v0.7 兼容：不传 `--contains` 时，其余命令面、过滤规则、人类轨布局与 JSON 字段集合与 v0.6.2 相同，仅 envelope `version` 升为 `0.7.0`。传入 `--contains` 时 `result` 多一个字符串字段 `contains`（调用方字面量，不 Trim）；未传时该字段不出现，也不是 `null`。v0.8 兼容：不传 `--regex` 时，其余命令面、过滤规则、人类轨布局与 JSON 字段集合与 v0.7.0 相同，仅 envelope `version` 升为 `0.8.0`。传入 `--regex` 时 `result` 多一个字符串字段 `regex`（调用方原始模式，不 Trim、不规范化）；未传时该字段不出现，也不是 `null`。v0.8.1 兼容：不新增 flag、不改 JSON 字段集合，仅 envelope `version` 升为 `0.8.1`。续行 `message` 改为去掉行终止符后的原行（保留尾部空白）；普通非续行 message 的两端修剪与 v0.8.0 相同。v0.9 兼容：不传 `-A` / `-B` / `-C` 时，事件集合、人类轨布局与 JSON 字段集合与 v0.8.1 相同，仅 envelope `version` 升为 `0.9.0`。传入任一上下文 flag（含显式 0）时，`result` 回显已指定方向的 `before_context` / `after_context`，`events[].role` 为 `match` 或 `context`；`matched` 只计直接命中，因此可以小于 `events.length`。v0.10 兼容：不传 `-A` / `-B` / `-C` 时，静态扫描与 `-f`（人类轨、`-q`、`-v`、JSONL）的行为与 JSON 字段集合与 v0.9.0 相同，仅 envelope `version` 升为 `0.10.0`。静态扫描的上下文语义不变。原先「上下文与 `-f` 同现 → 2」的组合现在合法：上下文取值仍先校验（非法为 **3**），合法时进入流式上下文。后续扩展**不得**把 logx 做成 ELK 或 linex。

### 2.1 全局 flag（继承全局契约）

保留 flag 语义严格遵循 conventions §1.2，长 flag 一律 kebab-case，不改义。

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `LogReport`。无 `-f` 时仍是**单个** envelope。与 `-f` 同用时为 **JSONL**：每条输出的事件一行完整 envelope（未启用上下文时即每条新匹配事件；启用时命中与上下文各占一行，同一字段，禁止第二套 schema）；跟随结束不再另写汇总 envelope |
| `-q, --quiet` | 静态统计只输出总命中数，其余每行一条事件的 `message`；**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 向 **stderr** 输出 `paths` / `scanned` / `matched` 摘要；`-vv` 追加过滤条件。未传 `--contains` / `--regex` 时该行仍只有 level/since/until；传入后依次追加 `contains=` / `regex=`。已指定上下文方向时再追加 `before_context=` / `after_context=`（含显式 0）；未指定不追加。`-f` 时摘要在跟随**结束**后写一次（计入追加行）；`--json` 仍隐含 quiet |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用 |
| `-h, --help` | 帮助，含 ≥2 条真实可运行示例（§2.5 与文首） |
| `--bucket D` | `--stats` 每 D 统计一次直接命中，详见文首 |
| `-V, --version` | 版本，输出 `logx 0.17.0` |

**不提供 `--dry-run`**：logx 只读，不修改系统状态；`--dry-run` 无意义、不实现。

### 2.2 工具专有选项

| Flag | 说明 |
|------|------|
| `--field KEY=VALUE` | 仅 JSONL 顶层标量文本，重复取交集 |
| `--stats` | 静态统计直接命中，按级别和来源分组 |
| `--compare-window START/END` | 静态统计时指定两次，比较两窗次数与速率，详见文首 |
| `--group-by KEY` | JSONL 静态统计增加顶层字段分组 |
| `--group-with KEY` | 与 `--group-by` 的键一起按组合排名，不与时间桶或两窗比较同用 |
| `--ratio-field KEY=VALUE` | 静态 JSONL 单字段分组，统计各组直接命中中满足此条件的次数和百分比 |
| `--top N` | 只展示排名最前的 N 个字段组 |
| `--completion SHELL` | 独立输出 bash、zsh 或 pwsh 脚本 |
| `--level <name>` | 最低级别（含）。合法值（大小写不敏感）：`trace`、`debug`、`info`、`warn`（`warning`）、`error`（`err`）、`fatal`（`critical`、`panic`）。未给出则不过滤级别。 |
| `--since <time>` | 时间窗下界（含）。绝对时刻或相对 duration。见 §2.3。未给出则无下界。 |
| `--until <time>` | 时间窗上界（含）。绝对时刻或相对 duration。见 §2.3。未给出则无上界。 |
| `--contains <literal>` | 对已提取 `message` 做区分大小写的字面子串过滤（§2.2.2）。未给出则不过滤正文。与 `--level` / `--since` / `--until` 取 AND。 |
| `--regex <pattern>` | 用 Go `regexp` 对已提取 `message` 做搜索匹配（§2.2.3）。未给出则不按正则过滤。与 `--level` / `--since` / `--until` / `--contains` 取 AND。 |
| `-A, --after-context <n>` | 每条直接命中后再纳入其后 n 条事件（静态 §2.2.4；与 `-f` 同用时流式 §2.2.5）。n 为非负整数。未给出则该方向窗口为 0，且 JSON 不出现 `after_context`。 |
| `-B, --before-context <n>` | 每条直接命中再纳入其前 n 条事件（静态或流式）。未给出则该方向窗口为 0，且 JSON 不出现 `before_context`。 |
| `-C, --context <n>` | 同时把前后窗口设为 n。与 `-A` / `-B` 混用时按 argv 顺序，后赋值覆盖同方向旧值。 |
| `-f, --follow` | 先输出当前已匹配事件，再跟随文件（或 stdin）增长并解析新行。缺省关闭（与 v0.5 一次性读完兼容）。对目录：只跟随**本次扫描到的**普通文件，见 §2.3.1。可与 `-A` / `-B` / `-C` 同用（v0.10，§2.2.5）。 |
| `--idle-timeout <duration>` | **仅与 `-f` 联用**。到达当前 EOF 后若持续无新字节超过该 duration，结束跟随并成功退出 **0**。Go `time.ParseDuration`，必须 **> 0**。测试与 smoke **必须**带此 flag（或走 stdin EOF），禁止无限 follow。 |
| `--timeout <duration>` | **仅与 `-f` 联用**。进入跟随后的总墙钟；到期退出 **124**（`error.code="timeout"`）。Go `time.ParseDuration`，必须 **> 0**。与 `--idle-timeout` 同现时，谁先到谁生效。 |
| `--exclude <glob>` | 排除匹配 glob 的路径，可重复（§2.2.1）。只作用于目录递归的子项；用户显式给出的顶层路径（含单独一个普通文件）不参与 glob。 |

非法 `--level` / `--since` / `--until` / `--idle-timeout` / `--timeout` / `--exclude`，显式空 `--contains` / `--regex`，非法 `--regex` 表达式，上下文 flag 的空值、负数（含 `-0`）、非整数或溢出，或 `--since` 晚于 `--until` → `error.code="invalid_input"`，退出码 **3**。

`--idle-timeout` 或 `--timeout` 在未给 `-f` 时出现 → `error.code="usage_error"`，退出码 **2**。`--exclude`、`--contains`、`--regex` 或上下文 flag 缺值（flag 未带参数）→ 退出码 **2**。校验顺序：`-f` 配套 flag 是否单独出现 → `--idle-timeout` / `--timeout` 取值 → 级别/时间窗 → `--exclude` → `--contains` → `--regex` → 上下文取值。全部在目录展开、路径 `Stat` 和 stdin 读取之前；多个问题同时存在时报告最先校验到的那个。v0.10 起上下文 flag 可与 `-f` 同现，不再有「上下文与 `-f` 互斥」这一步；有无 `-f`，非法上下文取值都为 **3** 且先于路径不存在。上下文取值是十进制整数，允许前导 `+`，不 Trim；前导减号视为负数。

#### 2.2.1 `--exclude`（v0.6）

对齐 emptyx，**不复制** emptyx 源码、不抽共享包：

- **分隔符**：pattern 与相对路径都把 `\` 归一为 `/` 再 `path.Match`。
- **层级穿透**：对每个子项取相对扫描根的 `filepath.Rel`（失败时退回完整路径），对相对路径与裸文件名各匹配一次，以支持 `--exclude worker.log` 命中任意深度下的 `worker.log`。
- **根自身**：扫描根（用户给出的顶层路径，含作为顶层给出的单文件、以及 `-` 的 stdin）不参与 glob。
- **多次指定**：`--exclude` 可重复（StringArray），逻辑 OR。
- **JSON**：未指定时 `exclude` 为 `null`；指定时为调用方给出的 pattern 数组（原样字面量）。
- 空模式或 glob 语法非法 → `error.code="invalid_input"`，退出码 **3**。

#### 2.2.2 `--contains`（v0.7）

对**已经抽取完成**的单条事件做过滤，不另写扫描器，也不改解析方言：

- **匹配对象**：`Event.Message`。不匹配 `Raw`，不把时间戳或级别词算进针。
- **比较**：`strings.Contains`，区分大小写。`.`、`*`、`[` 等字符按字面量，不编译正则。
- **不跨事件**：不把相邻行或续行拼成一条再搜。续行仍是独立事件，继承上一条的时间戳与级别；父行未命中**不**清除这份继承。未指定上下文 flag 时，父行也不会被补进结果；指定 `-A` / `-B` / `-C` 后，父行只在落入该命中的事件窗口时作为 `context` 出现（§2.2.4），过滤谓词本身仍不把父行算作命中。
- **组合**：与 `--level` / `--since` / `--until` 同时给出时取 AND。`scanned` 仍是提取出的事件数（含未命中）；`matched` 才是过滤后的命中数。
- **缺省**：未传 flag 时行为与 JSON 字段集合不变（不出现 `contains`）。
- **取值**：缺参数（flag 未带值）→ `usage_error` / **2**。显式空串（`--contains ""` 或 `--contains=`）→ `invalid_input` / **3**。非空空白原样保留，不 `Trim`。重复指定时最后一个生效。
- **时机**：级别、时间窗、`--exclude` 等既有过滤参数校验之后，目录展开和读文件 / stdin 之前。静态扫描、stdin 与 `--follow` 共用 `Filter.Apply`，不各写一套。
- **JSON**：仅当传入 flag 时 `result.contains` 为该字面量。静态单个 envelope、空结果、follow 的每条 JSONL 都从同一份 `LogReport` 传递。不追加 follow 结束汇总行。

#### 2.2.3 `--regex`（v0.8）

与 `--contains` 同一位置、同一套数据流，只把比较换成正则：

- **匹配对象**：抽取与续行继承完成后的 `Event.Message`。不匹配 `Raw`、`path`、时间戳或级别字段；不把相邻行或续行拼成一条再搜。
- **语法**：Go 标准库 `regexp`（RE2）。不支持反向引用与环视（如 `(?<=x)`、`\1`），这类模式按非法表达式处理。
- **比较**：`Regexp.MatchString`，即**搜索**匹配（命中 message 任意位置即可），不是整串匹配；需要整串时自己写 `^...$`。默认区分大小写；可用 `regexp` 自带的内联标志，如 `(?i)`、`(?s)`。`^` / `$` 锚定 message 的首尾（message 不含换行）。
- **编译**：每次运行在参数校验阶段编译**一次**，静态扫描、stdin、`--follow` 共用这一份编译结果，不按事件重新编译。
- **组合**：与 `--level` / `--since` / `--until` / `--contains` 同时给出时取 AND。`scanned` 仍为提取出的事件数；`matched` 为过滤后命中数。零命中仍退出 **0**。
- **继承**：父行未命中不清除续行已继承的时间戳与级别。未指定上下文 flag 时不把父行补进结果；指定后是否出现由 §2.2.4 的事件窗口决定，不改变本谓词。
- **取值**：缺参数 → `usage_error` / **2**。显式空串（`--regex ""` 或 `--regex=`）→ `invalid_input` / **3**。编译失败 → `invalid_input` / **3**，`error.message` 带 `regexp` 的原因。模式原样使用，**不 Trim**（非空空白也是合法模式）。重复指定时最后一个生效。
- **时机**：`--contains` 校验之后、目录展开和读文件 / stdin 之前。因此 stdin 输入时非法模式不读取 stdin 即失败。
- **缺省**：未传 flag 时行为与 JSON 字段集合不变（不出现 `regex`）。
- **JSON**：仅当传入 flag 时 `result.regex` 为调用方原始模式字符串。静态单个 envelope、空结果、follow 的每条 JSONL 都经 `Filter.Stamp` 从同一份 `LogReport` 传递。不追加 follow 结束汇总行。
- **follow**：只在 `Filter.Apply` 层生效；既有轮转、半行、CRLF/BOM/UTF-8 跨块处理不改。

#### 2.2.4 上下文窗口（v0.9）

本节是**静态扫描**（无 `-f`）的窗口算法；`-f` 的初始阶段也用它（§2.2.5）。位置在每个文件 `Extract` 完成之后、多文件 `sortMatched` 之前。不改 Extractor、续行继承、尾部空白，也不改 `Filter.Apply` 的谓词。

- **直接命中**：对该文件的原始 `[]Event` 调用现有 `Filter.Apply`。无级别、时间窗、`--contains`、`--regex` 时，全部事件都是直接命中。
- **窗口**：对每个直接命中下标 `i` 取 `[i-B, i+A]`，再求并集。`B` / `A` 未指定的方向按 0。下标按**事件**，不按物理行号：空行不产生事件，因此不占额度。续行是独立事件，可以是命中或上下文。越界截断到该次数组的首尾。
- **角色**：直接命中即使落在另一条命中的窗口里，`role` 仍是 `match`。其余被并进来的邻居是 `context`，它们可以没通过 level / since / until / contains / regex。重叠下标只保留一条。
- **不跨边界**：窗口不跨文件、不跨目录展开项、不跨同一路径被 argv 重复给出时的两次读取。
- **计数**：`scanned` 仍是全部抽取事件数。`matched` 只计直接命中。`events` 是直接命中与上下文的并集，启用上下文时可以长于 `matched`。零直接命中时 `events=[]`，退出 **0**，不借邻居凑结果。
- **输出**：只有指定了任一上下文 flag（含显式 0）时，事件才带 `role`（`match` 或 `context`），`result` 才回显已指定方向的 `before_context` / `after_context`。未指定的方向不出现，显式 0 出现为 `0`。人类轨在时间戳列前增加角色列；`-q` 仍只输出 `message`。
- **与 `-f`**：v0.9 时互斥（退出 **2**）。v0.10 起可同用，语义见 §2.2.5；静态扫描的结果不受影响。
- **取值**：缺参数 → **2**。空串、负数（含 `-0`）、非整数、溢出 → **3**。重复与 `-A`/`-B`/`-C` 混合按 argv 顺序覆盖同方向。`-C n` 同时写两个方向。
- **合并**：每个文件选完之后，才执行既有多文件时间线排序。单文件（展开后 N=1）仍不重排。

#### 2.2.5 流式上下文（v0.10，`-f` 与 `-A` / `-B` / `-C` 同用）

只在传入任一上下文 flag（含显式 0）时启用。未启用时 `-f` 与 v0.9 完全相同。直接命中仍只由 `Filter.Apply` 决定，谓词不变。

1. **初始阶段**：`-f` 先输出的现有事件，沿用 §2.2.4 静态窗口算法：每个文件按事件下标取窗口，然后多文件按时间戳合并（N=1 不重排）。输出顺序、角色与同一份内容的静态扫描相同。例外是文件末尾无换行的未完成行：跟随时它留在抽取器里，补齐换行或结束 flush 后才走状态机按正确角色输出（与 v0.9 的未完成行处理一致），最终结果仍与静态扫描相同，只是输出时机靠后。
2. **跟随阶段**：按文件独立维护状态；stdin（单独 `-`）视为一个流。状态不跨文件、不跨目录展开项。每个流有：
   - **前缓冲**：最近 B 条**未输出**事件组成的环形缓冲（容量 B）。任何事件一旦输出，缓冲清空，因此缓冲里只有上次输出之后的事件。
   - **after 剩余计数**：最近一条命中之后还要补的事件数。
3. **新命中**：先按原顺序输出前缓冲中的事件（`role=context`），再输出命中本身（`role=match`），清空缓冲，把 after 剩余计数重置为 A。窗口内再次命中同样重置为 A（不是累加）。
4. **非命中事件**：after 剩余计数 > 0 时作为 `context` 输出并减 1；否则进入前缓冲（缓冲满时丢最旧的一条）。
5. **不重复**：每条事件最多输出一次。命中即使落在另一条命中的窗口内也只输出一次，角色为 `match`。
6. **衔接**：初始阶段末尾的窗口延续到跟随阶段。实现上把该文件初始事件按同一状态机走一遍（只建状态，不重复输出），得到的前缓冲与 after 剩余计数作为跟随阶段的起点。例如初始最后一条是命中且 A>0 时，之后追加的事件仍补作 context；初始末尾未输出的事件仍可作为后续命中的前文。
7. **续行**：续行是独立事件，可作为命中、前文或后文；不把多行拼起来。
8. **轮转与截断**：路径换成另一个文件、或原文件被截断时，与现有「丢弃未完成片段并从字节 0 重读」同时清空该文件的前缓冲和 after 剩余计数。已经输出的事件不撤回。
9. **结束**：跟随按 §2.3.1 的停止条件结束（stdin EOF / `--idle-timeout` / `--timeout` / 信号）。结束时 flush 的末行照常走状态机。仍未补满的 after 窗口**不等待、不补齐**，按停止条件正常退出。
10. **计数**：`scanned` 照旧（全部抽取事件，含追加）。`matched` 只计直接命中。JSONL 每行的 `matched` 是发出该行时已输出的直接命中累计数，前文行先于其命中输出，因此还不含该命中。
11. **输出**：人类轨每输出一条事件立即写一行，带角色列，布局与静态扫描相同（单文件 `role<TAB>timestamp<TAB>level<TAB>message`；多文件 `path<TAB>role<TAB>…`）；`-q` 仍只输出 `message`。`--json -f` 每条输出的事件一行完整 envelope，`events[0].role` 为 `match` 或 `context`，`result` 回显已指定方向的 `before_context` / `after_context`。显式 0（如 `-C 0`）有角色列和回显，但没有邻居。
12. **非目标**：不做跨文件窗口、组分隔符 `--`、等待补齐 after 窗口、按物理行计数。

### 2.3 解析与过滤规则

输入来源：

- 给出文件路径：按文件读取；Windows 上路径同时接受 `/` 与 `\`
- 给出目录路径：递归收集普通文件（§2.3.2），不跟随目录符号链接 / Windows junction
- 参数为单独一个 `-`：从 stdin 读取；报告里 `path` / `paths` / `events[].path` 为 `"-"`
- **要么全是普通路径，要么单独一个 `-`**。`-` 与路径混用、或多个 `-` → `error.code="usage_error"`，退出码 **2**
- 以 `-` 开头且不是单独 `-` 的参数视为未知 flag；真实文件名以 `-` 开头时请写 `./-file`
- 空路径字符串 → 退出码 **3**
- 顶层路径是其它非普通文件（非文件、非目录）→ `error.code="not_a_file"`，退出码 **3**
- 路径不存在 → `error.code="not_found"`，退出码 **4**
- 无权读取 → `error.code="permission_denied"`，退出码 **5**
- 含 `NUL` → `error.code="binary_file"`，退出码 **3**
- 非法 UTF-8 → `error.code="invalid_encoding"`，退出码 **3**
- 多路径 / 目录遍历遇错按 argv **fail-fast**（第一个失败的路径决定退出码；`result=null`），不做部分成功

#### 2.3.2 目录递归（v0.6）

对每个用户给出的顶层路径：

1. `Stat`：普通文件 → 纳入（根自身不参与 `--exclude`）。目录 → 递归。其它 → `not_a_file`。
2. 递归时对子项 `Lstat`：目录符号链接与 Windows junction **不进入**；非普通文件跳过。普通目录按名字排序后继续；普通文件按相对路径纳入，再应用 `--exclude`。
3. **argv 顺序保留**：每个顶层参数展开后的文件按该子树内路径字面量顺序（分隔符归一 `/` 后排序）插入；多个顶层参数按 argv 拼接，不把全部文件做一次全局重排（显式多文件仍与 v0.5 argv 序兼容）。
4. 展开后的每个普通文件按行抽事件；`events[].path` 为该文件路径（不是目录 argv）。
5. `result.path` / `result.paths`：**用户给出的 argv**（目录保持为目录字面量；stdin 为 `"-"`）。
6. **空目录**（或 `--exclude` 后零文件）→ 退出 **0**，`scanned=0`，`matched=0`，`events=[]`。
7. 展开后文件数 **N=1**：顺序与该文件一致，不按时间重排。展开后 **N≥2**：按时间戳合并（同分：展开序 `FileIndex` 再行号）。

人类轨：展开后文件数 ≥2，或事件来自多个 `events[].path` 时，每行带 `path<TAB>` 前缀（单目录展开多文件才可读）。单文件 argv 与 v0.5 相同，不带 path 列。

编码与换行：

- 输入按 **UTF-8** 处理；UTF-8 BOM 可接受并剥离后再解析
- 换行识别 `LF` / `CRLF` / 单独 `CR`；行号 1-based，按**该文件**切分后的物理行计数（含空行）
- **空行**（去掉换行后长度为 0）不产生事件，但仍占用行号
- 无结尾换行的最后一行仍计入（跟随结束时 flush 未完成行，与无 `-f` 一致）

事件抽取（每条非空行一个事件；**续行作用域不跨文件**）：

1. 行首匹配时间戳则写入 `timestamp`（JSON 为 RFC3339Nano 字符串）。支持：
   - RFC3339 / RFC3339Nano（含 `Z` 与 `±HH:MM`）
   - `YYYY-MM-DD HH:MM:SS[.frac]`，可选 `Z` / `±HH:MM`
   - `YYYY/MM/DD HH:MM:SS[.frac]`
   - 带 `T` 但无时区的形式
   - **无时区的时间戳一律按 UTC 解释**（不读本机时区，避免测试与跨平台漂移）
2. 在去掉时间戳后的剩余文本中识别**第一个**级别词（大小写不敏感）：`TRACE`、`DEBUG`、`INFO`、`WARN`/`WARNING`、`ERR`/`ERROR`、`FATAL`、`CRITICAL`、`PANIC`。可带 `[]` 或紧跟 `:`。规范化为 `trace` / `debug` / `info` / `warn` / `error` / `fatal`。未识别则为 `unknown`。
3. `message` 为去掉行首时间戳与该级别词（含包裹的 `[]` / 紧跟的 `:`）后的剩余文本，两端空白修剪。
4. `raw` 为去掉换行后的原始行（保留行内空白）。
5. **续行**：行首为空白（space / tab）且存在**同一文件**上一条事件时，继承上一条的时间戳与级别；`message` 为整行去掉行终止符（LF / CRLF / CR）后的原行，保留缩进、尾部空格、tab 与 Unicode 空白，不再从右侧修剪。没有上一条事件时按普通行处理（两端修剪）。空行不产生事件、不打断继承。用于堆栈之类续行，不是完整 stack 解析器。
6. 无时间戳且非续行：`timestamp` 为 `null`，仍可识别级别。
7. 每条事件带 `path`：该事件来源的普通文件路径，或 stdin 的 `"-"`。目录递归时为展开后的文件路径，不是目录 argv。

合并顺序：

- **单文件（展开后 N=1）**：顺序与文件一致，**不**按时间重排（v0.1 兼容）。
- **多文件（展开后 N≥2）**：每文件独立抽取并过滤后，按时间戳合并成一条时间线。排序键：有时间戳升序；无时间戳排在全部有戳事件之后；同分按 **展开顺序** 再按 **行号**。
- **`-f` 追加阶段**（无论 N）：新行按到达顺序追加，不再重排已输出的初始时间线。

级别序（低 → 高）：`trace < debug < info < warn < error < fatal`。`--level warn` 保留 `warn` 及以上。

时间窗：

- **绝对字面量**（与 v0.2 相同）：RFC3339 / RFC3339Nano；`YYYY-MM-DD HH:MM:SS`；`YYYY-MM-DD`（`--since` 为当日 UTC 00:00:00，`--until` 为当日 UTC 23:59:59.999999999）。无时区按 UTC。先按绝对语法解析，失败再试相对窗。
- **相对窗**（v0.3）：Go `time.ParseDuration`（与 waitx / retryx 相同），如 `10m`、`1h30m`、`500ms`。必须 **> 0**；`0`、负值、无单位纯数字、`10min`、`10 minutes` → `invalid_input`，退出码 **3**。
  - `--since <duration>` = 冻结的 now **减去**该 duration（从现在往回，含端点）。
  - `--until <duration>` = 冻结的 now **加上**该 duration（从现在往前，含端点）。
  - 可与绝对字面量混用。JSON `since` / `until` 仍为解析后的 RFC3339Nano 绝对时刻（不回显 `10m`）。
- **now**：进入命令动作时冻结一次。墙钟是 I/O；`ParseFilter` 接收注入的 now，自身不调用 `time.Now`。
- 比较按绝对时刻；下界、上界均**含**端点。
- 给出任一时窗选项时：无时间戳（且未继承）的事件**丢弃**。
- 给出 `--level` 时：`unknown` 级别**丢弃**（续行继承后不再是 `unknown` 则按继承级别判断）。
- 给出 `--contains` 时：`strings.Contains(message, literal)` 为假则丢弃。比较在抽取与续行继承之后，对每条事件独立进行。父行被滤掉不影响子行已经继承的时间戳与级别。
- 给出 `--regex` 时：编译后的 `Regexp.MatchString(message)` 为假则丢弃。时机与继承规则同 `--contains`。

过滤后 `matched=0` 仍是成功（空时间线），退出码 **0**。logx 是抽取器不是检查器：有没有 ERROR 不改变退出码；脚本请读 JSON 的 `matched`。`scanned` / `matched` 为全输入合计（含 `-f` 追加阶段）。

#### 2.3.1 `--follow` / `-f`

缺省不加 `-f`：行为与 v0.5 相同（读完即退出；目录则一次性抽完展开文件）。

加上 `-f`：

1. **初始快照**：先按 §2.3.2 **展开一次**得到普通文件列表。读出这些文件当前已有内容，按 §2.3 抽取并过滤，先输出已匹配事件（人类轨立即逐行；`--json` 每条命中立即写一行完整 envelope）。空目录展开为零文件：初始无事件，仍须满足停止条件。
2. **跟随增长**：只跟随**本次扫描到的**普通文件（轮询，不引入 fsnotify / 不改 `go.mod`）。**跟随时不重新扫描目录，文件列表固定，新出现的文件不自动加入 watch**（契约写死）。同一文件变大时，从该文件已读偏移继续读新增字节。新的完整行按同一规则解析、过滤后追加（人类轨一行；`--json` 再写一行 envelope）。stdin（单独 `-`）按行读直到流 EOF。
3. **未完成行**：缓冲到换行或跟随结束；结束时 flush，与无 `-f` 时「无结尾换行的最后一行仍计入」一致。路径换成另一个文件时，旧文件尚未成行的片段**丢弃**，不 flush、不接到新文件开头。
4. **同一文件截断**：文件身份不变且尺寸小于已读偏移时，从 0 重新读，该文件行号与续行状态重置；启用上下文时同时清空该文件的前缓冲与 after 剩余计数（§2.2.5）。
5. **路径指向另一个文件**：打开时从该文件句柄记下身份（`os.SameFile`；不在事后仅凭路径重新解析，否则 Windows 上轮转后会仍看成原文件）。再次按同一路径查看时若已不是该文件（轮转、同尺寸替换或更大文件替换），丢弃旧文件未完成片段，将偏移、Extractor 与上下文状态重置，从新文件字节 0 读取。新文件前缀不得因沿用旧偏移而丢失。替换后的文件仍是原来那条 watch，不因此扩大文件列表。
6. **停止条件**（必须有一条，测试与 smoke 禁止无限 follow）：
   - stdin 流 **EOF** → 成功 **0**
   - `--idle-timeout`：当前已到 EOF 且持续无新字节 → 成功 **0**（空目录无文件可跟随时，从进入跟随起算空闲）
   - `--timeout`：总墙钟到期 → **124**
   - SIGINT / SIGTERM（交互）→ 成功 **0**（已收集的事件照常输出；`--json` 已写出的 JSONL 行保留，结束时不另写汇总）
7. 跟随阶段文件消失或其它读失败 → 按既有 I/O 分类（通常 `io_error` / **1**），fail-fast。`--json -f` 时已写出的 JSONL 行保留，再追加一行 `ok=false` 的完整 envelope。

测试：注入有限 reader，或短文件 + 后台追加 + `--idle-timeout` / `--timeout` / 可取消的 stop。Sleep 与 now 可注入。目录 `-f`：扫描后新建的文件不得出现在输出。同尺寸替换与更大文件替换须证明新文件前缀不丢失，且旧文件未完成片段不进入新文件。同一文件追加与原文件截断的既有用例保持。

失败场景：

- 未知 flag / 缺参数 / `-` 与路径混用或多个 `-` / `--idle-timeout` 或 `--timeout` 未配 `-f` / `--exclude`、`--contains`、`--regex` 或上下文 flag 缺值 → 退出码 **2**（解析期；`--json` 未成功进入命令动作时仍尽量给 envelope）
- `--level` / `--since` / `--until` / `--idle-timeout` / `--timeout` / `--exclude` 非法、显式空 `--contains` / `--regex`、非法 `--regex` 表达式、上下文取值非法，或时间窗倒置 → `invalid_input`，退出码 **3**

### 2.4 stdin

`-` 表示 stdin。无 `-f`：把 stdin 作为一份独立日志扫描，读到 EOF 后输出结果并结束。有 `-f`：按行跟随直到流 EOF（自然结束，不必再写 `--idle-timeout`，但写了也不报错：EOF 先到则 0）。规则：要么全是普通路径，要么单独一个 `-`。本版 **不做**逐行路径批处理。从 stdin 读路径列表见 §6。`--exclude` 对 stdin 无效果（根自身不参与）。

### 2.5 示例即契约（`--help` 内嵌，每条都有对应测试）

夹具由 `samples/generate.ps1` 幂等生成。契约是命令行、字段形状与退出码。以下示例保留稳定编号，根帮助按任务重新排列；跟随示例使用空闲时限以便自动结束，实际使用可持续跟随。

示例 1 — 人类轨时间线：

```bash
logx samples/fixtures/logx/app.log
# → stdout: 每行 timestamp<TAB>level<TAB>message
# → 退出码: 0
```

示例 2 — 按最低级别过滤并输出 JSON：

```bash
logx --level error --json samples/fixtures/logx/app.log
# → stdout: 单个 JSON envelope，ok=true，result.matched 为 ERROR 及以上（含继承续行）
# → 退出码: 0
```

示例 3 — 多文件按时间戳合并：

```bash
logx --json samples/fixtures/logx/app.log samples/fixtures/logx/worker.log
# → stdout: 单个 JSON envelope；events 按时间戳交错；每条 events[].path 标明来源
# → 退出码: 0
```

示例 4 — 相对时间窗（最近 10 分钟）：

```bash
logx --since 10m --json samples/fixtures/logx/recent.log
# → stdout: 单个 JSON 对象；保留不早于程序启动前 10 分钟的事件（含边界）
# → 退出码: 0
```

示例 5 — 跟随文件并在空闲后结束：

```bash
logx -f --idle-timeout 500ms samples/fixtures/logx/app.log
# → stdout: 先打出当前已匹配事件；到达 EOF 后空闲 500ms 结束
# → 退出码: 0
```

示例 6 — `--json -f` JSONL（可结束；每条匹配事件一行完整 envelope）：

```bash
logx --json -f --idle-timeout 500ms samples/fixtures/logx/app.log
# → stdout: JSONL，每条新匹配事件一行完整 envelope（同一 LogReport 字段）；空闲结束不再写汇总行
# → 退出码: 0
```

示例 7 — 目录递归普通文件：

```bash
logx --json samples/fixtures/logx
# → stdout: 单个 JSON envelope；递归该目录下普通文件，events[].path 为实际文件；paths 仍是用户给出的目录
# → 退出码: 0
```

示例 8 — 目录递归并排除：

```bash
logx --exclude worker.log --json samples/fixtures/logx
# → stdout: 单个 JSON envelope；exclude 回显 ["worker.log"]；不含 worker.log 中的事件
# → 退出码: 0
```

示例 9 — 按已提取 message 的字面量子串过滤：

```bash
logx --contains "connection refused" --json samples/fixtures/logx/app.log
# → stdout: 单个 JSON envelope；result.contains 为该字面量；只保留 message 含该子串的事件
# → 退出码: 0
```

示例 10 — 按已提取 message 的 Go 正则过滤：

```bash
logx --regex "^connection (refused|reset)" --json samples/fixtures/logx/app.log
# → stdout: 单个 JSON envelope；result.regex 为原始模式；只保留 message 匹配该正则的事件（app.log 中为 connection refused）
# → 退出码: 0
```

示例 11 — 静态扫描命中前后各 1 条事件：

```bash
logx -C 1 --contains "connection refused" --json samples/fixtures/logx/app.log
# → stdout: 单个 JSON envelope；before_context 与 after_context 为 1；matched 只计直接命中；events 含前后各 1 条事件且带 role
# → 退出码: 0
```

示例 12 — 跟随时命中前后各 1 条事件（流式上下文）：

```bash
logx -f -C 1 --contains "connection refused" --idle-timeout 500ms samples/fixtures/logx/app.log
# → stdout: 每行 role<TAB>timestamp<TAB>level<TAB>message；app.log 为 context/match/context 三行；之后追加的命中同样带前后各 1 条
# → 退出码: 0
```

`recent.log` 由 `samples/generate.ps1` 按「现在」写入近期时间戳。命令级测试注入时钟，不把墙钟当纯函数。CRLF、无时区时间戳按 UTC、非法 UTF-8、缺失路径、`-` 混用、非法相对窗、文件增长追加、`--timeout` 124、无 `-f` 的 `--json` 仍是单个 envelope、空目录 0 事件、目录 `-f` 不自动加新文件、`--contains` 的大小写/字面量/空白/续行/跨块、`--regex` 的锚点/交替/Unicode/内联标志/非法表达式/续行/跨块用单测覆盖，不写入 `--help`。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 读完并输出时间线（含 0 条命中、空目录）；`-f` 因 EOF / `--idle-timeout` / 信号结束 |
| 1 | 一般性失败 / 结果为否 | 打开或读取时发生非 4/5 的 I/O 错误 |
| 2 | 用法错误 | 未知 flag、缺参数、`-` 与路径混用、多个 `-`、`--idle-timeout`/`--timeout` 未配 `-f`、`--exclude` 缺值、`--contains` 缺值、`--regex` 缺值、`-A`/`-B`/`-C` 缺值、输入格式或映射选项缺值、文本输入指定字段映射、分组选项重复或组合错误 |
| 3 | 输入无效 | 空路径、非普通文件（非目录）、非法 UTF-8、含 NUL、非法 `--level`/`--since`/`--until`/`--idle-timeout`/`--timeout`/`--exclude`、显式空 `--contains`/`--regex`、非法 `--regex` 表达式、上下文取值非法（空、负数、非整数、溢出）、时间窗倒置、输入格式非法、字段为空或重合、JSONL 记录非法、分组参数值非法或超出分组资源上限 |
| 4 | 资源不存在 | 文件/目录不存在（多路径 fail-fast：第一个不存在的路径） |
| 5 | 权限不足 | 无权读取该文件或目录 |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | `-f --timeout` 总墙钟到期 |

可能出现的退出码为 **0、1、2、3、4、5、124**。只有跟随总时限到期才返回 124。空目录、`--exclude` 后零文件、筛选后零直接命中均成功返回 0。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。平坦式：`command` 恒为 `"logx"`。

成功（`logx --level error --json samples/fixtures/logx/app.log` 形态；不传 `--contains` / `--regex` 时没有 `contains` / `regex` 字段。只传普通文件且不传 `--exclude` 时相对 v0.5 只升 `version` 并增加 `exclude: null`）：

```json
{
  "tool": "logx",
  "version": "0.17.0",
  "command": "logx",
  "ok": true,
  "result": {
    "path": "samples/fixtures/logx/app.log",
    "paths": ["samples/fixtures/logx/app.log"],
    "scanned": 6,
    "matched": 2,
    "level": "error",
    "since": null,
    "until": null,
    "exclude": null,
    "events": [
      {
        "path": "samples/fixtures/logx/app.log",
        "line": 3,
        "timestamp": "2026-07-27T17:30:15.291+08:00",
        "level": "error",
        "message": "connection refused",
        "raw": "2026-07-27T17:30:15.291+08:00 [ERROR] connection refused"
      },
      {
        "path": "samples/fixtures/logx/app.log",
        "line": 4,
        "timestamp": "2026-07-27T17:30:15.291+08:00",
        "level": "error",
        "message": "    at Worker.Run line 42",
        "raw": "    at Worker.Run line 42"
      }
    ]
  },
  "error": null
}
```

文件不存在：

```json
{
  "tool": "logx",
  "version": "0.17.0",
  "command": "logx",
  "ok": false,
  "result": null,
  "error": {
    "code": "not_found",
    "message": "路径不存在：'missing.log'"
  }
}
```

`-f --timeout` 到期（退出码 124；人类轨可能已逐行打出已匹配事件；`--json -f` 时已写出的 JSONL 事件行保留，再追加本行）：

```json
{
  "tool": "logx",
  "version": "0.17.0",
  "command": "logx",
  "ok": false,
  "result": null,
  "error": {
    "code": "timeout",
    "message": "跟随超时"
  }
}
```

`--json -f` JSONL 成功行（compact，一行一个对象；`events` 仅含本条新匹配事件；`scanned` / `matched` 为发出该行时的累计值）：

```json
{"tool":"logx","version":"0.17.0","command":"logx","ok":true,"result":{"path":"samples/fixtures/logx/app.log","paths":["samples/fixtures/logx/app.log"],"scanned":1,"matched":1,"level":null,"since":null,"until":null,"exclude":null,"events":[{"path":"samples/fixtures/logx/app.log","line":1,"timestamp":"2026-07-27T17:10:00+08:00","level":"info","message":"started","raw":"2026-07-27T17:10:00+08:00 INFO started"}]},"error":null}
```

传入 `--contains` 时同一 envelope 在 `until` 与 `exclude` 之间多一个字符串字段（未传则整字段省略，不写 `null`）。无 `-f` 时仍是 pretty-print，例如 `result` 中：

```json
"until": null,
"contains": "connection refused",
"exclude": null
```

`--json -f` 且传入 `--contains` 时，每一行 compact JSONL 的 `result.contains` 同为该字面量；`scanned` / `matched` 仍是发出该行时的累计值。成功结束不另写汇总行。

传入 `--regex` 时同一 envelope 在 `contains`（若有）之后、`exclude` 之前多一个字符串字段 `regex`，值为调用方原始模式（未传则整字段省略，不写 `null`）。例如 `--regex "^connection (refused|reset)"` 的 `result` 中：

```json
"until": null,
"regex": "^connection (refused|reset)",
"exclude": null
```

`--json -f` 且传入 `--regex` 时，每一行 compact JSONL 的 `result.regex` 同为该原始模式。成功结束不另写汇总行。

用法错误：`result` 为 `null`，`error.code` 为 `usage_error`。

未给出 `--level` 时 `result.level` 为 `null`；未给出 `--since` / `--until` 时对应字段为 `null`；未给出 `--exclude` 时 `exclude` 为 `null`；未给出 `--contains` 时不出现 `contains`；未给出 `--regex` 时不出现 `regex`。未指定上下文 flag 时不出现 `before_context`、`after_context` 与 `events[].role`。指定后，已指定方向以数字回显（显式 0 是 `0`，不是省略），每条 `events[]` 带 `role`。无 `-f` 时 `events` 永不缺省，无直接命中为 `[]`。`paths` 永不缺省，长度 ≥1。不新增 `follow` 字段，不新增第二套事件字段。不传 `-f` 时 JSON 不是 JSONL。`--json -f` 未启用上下文时 JSONL 不出现上下文字段（与 v0.9 相同）；启用后每行与静态扫描同样回显 `before_context` / `after_context`，`events[0]` 带 `role`。

指定 `-C 1` 且直接命中带有邻居时，`result` 中多出（未指定的方向不出现）：

```json
"before_context": 1,
"after_context": 1
```

对应事件多一个 `role`，值为 `match` 或 `context`。只指定 `-A 0` 时出现 `"after_context": 0`，不出现 `before_context`。

`--json -f -C 1` 的 JSONL（每行 compact；示意 app.log 初始阶段的前两行，`matched` 为发出该行时已输出的直接命中数，前文行先于命中，故第 1 行为 0）：

```json
{"tool":"logx","version":"0.17.0","command":"logx","ok":true,"result":{"path":"samples/fixtures/logx/app.log","paths":["samples/fixtures/logx/app.log"],"scanned":6,"matched":0,"level":null,"since":null,"until":null,"contains":"connection refused","before_context":1,"after_context":1,"exclude":null,"events":[{"path":"samples/fixtures/logx/app.log","line":2,"timestamp":"2026-07-27T17:25:00+08:00","level":"debug","message":"connecting to db","raw":"2026-07-27T17:25:00+08:00 DEBUG connecting to db","role":"context"}]},"error":null}
{"tool":"logx","version":"0.17.0","command":"logx","ok":true,"result":{"path":"samples/fixtures/logx/app.log","paths":["samples/fixtures/logx/app.log"],"scanned":6,"matched":1,"level":null,"since":null,"until":null,"contains":"connection refused","before_context":1,"after_context":1,"exclude":null,"events":[{"path":"samples/fixtures/logx/app.log","line":3,"timestamp":"2026-07-27T17:30:15.291+08:00","level":"error","message":"connection refused","raw":"2026-07-27T17:30:15.291+08:00 [ERROR] connection refused","role":"match"}]},"error":null}
```

### 4.2 result schema

人类轨与 `--json` 同源，均渲染同一 `LogReport`。`--json -f` 的每一行 envelope 也使用本表，禁止另造 schema。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `path` | string | 非空 | 第一个用户给出的路径，或 stdin 的 `"-"`（v0.1 兼容）。目录递归时仍是该目录 argv，不是展开后的第一个文件 |
| `paths` | string[] | 非空数组 | 用户给出的全部路径（argv 顺序；stdin 为 `["-"]`） |
| `scanned` | int | 否 | 抽取出的事件数（过滤前，不含空行；全输入合计，含 `-f` 追加）。JSONL 行为发出该行时的累计值 |
| `matched` | int | 否 | 直接命中数（`Filter.Apply` 留下的事件）。未启用统计、上下文且无 `-f` 时等于 `events.length`。启用上下文时只计直接命中，`events.length` 可以更大。`--json -f` JSONL：发出该行时已输出的直接命中累计数（`events` 仅含本条，故不必等于 `events.length`）；启用上下文时前文/后文行不计入 |
| `level` | string | 未指定时 `null` | 规范化后的最低级别 |
| `since` | string | 未指定时 `null` | 规范化后的 RFC3339Nano 下界（相对窗已折算成绝对时刻） |
| `until` | string | 未指定时 `null` | 规范化后的 RFC3339Nano 上界（相对窗已折算成绝对时刻） |
| `contains` | string | 未传 flag 时省略 | 仅当指定 `--contains` 时出现，值为调用方字面量（不 Trim）。未传时字段不存在，不是 `null` |
| `regex` | string | 未传 flag 时省略 | 仅当指定 `--regex` 时出现，值为调用方原始模式（不 Trim、不规范化）。未传时字段不存在，不是 `null` |
| `fields` | string[] | 未传时省略 | 显式字段条件，按传入顺序 |
| `stats` | object | 未传时省略 | 直接命中的 by_level 和 by_source 计数映射，可选 by_field、by_pair、by_time 或 comparison，组合限制见文首 |
| `before_context` | int | 未指定 `-B` 或 `-C` 时省略 | 已指定的前窗口。显式 0 输出 `0`，与省略区分。只指定 `-A` 时不出现 |
| `after_context` | int | 未指定 `-A` 或 `-C` 时省略 | 已指定的后窗口。显式 0 输出 `0`。只指定 `-B` 时不出现 |
| `exclude` | string[] \| null | 可空 | 未指定 `--exclude` 时为 `null`；指定时为调用方给出的 pattern 数组 |
| `events` | object[] | 数组（可以为空） | `--stats` 时为 `[]`。其余无 `-f`：直接命中；若启用上下文则为直接命中与邻居的并集（单文件：文件顺序；多文件：先按文件选窗口，再按时间戳合并）。`--json -f` JSONL：仅含本条输出的事件（length=1；未启用上下文时即新匹配事件，启用时为命中或上下文）；无输出则不写行 |
| `events[].path` | string | 非空 | 该事件来源的普通文件路径或 `"-"`（目录递归时为展开后的文件，不是目录 argv） |
| `events[].line` | int | 否 | 1-based 物理行号（相对该文件） |
| `events[].timestamp` | string | 无时间戳时 `null` | RFC3339Nano |
| `events[].level` | string | 否 | 规范化级别或 `unknown` |
| `events[].message` | string | 可空串 | 普通行：去掉时间戳与级别词后两端修剪。续行：去掉行终止符后的原行（保留缩进与尾部空白）。JSONL：解码后的消息字符串，含空串，原样保留 |
| `events[].raw` | string | 否 | 原始行（无换行） |
| `events[].role` | string | 未启用上下文时省略 | 仅当指定了上下文 flag 时出现：直接命中为 `match`，窗口邻居为 `context`。未指定时字段不存在，不是空串 |

### 4.3 错误码（error.code）

`invalid_record` · `usage_error` · `invalid_input` · `invalid_encoding` · `binary_file` · `not_a_file` · `not_found` · `permission_denied` · `io_error` · `timeout`

| error.code | 退出码 | 触发场景 |
|------------|--------|----------|
| `usage_error` | 2 | 未知 flag / 缺参数 / `-` 与路径混用 / 多个 `-` / `--idle-timeout` 或 `--timeout` 未配 `-f` / `--exclude` 缺值 / `--contains` 缺值 / `--regex` 缺值 / `-A`/`-B`/`-C` 缺值、输入格式或映射选项缺值、文本输入指定字段映射、分组选项重复或组合错误 |
| `invalid_input` | 3 | 空路径、非法 `--level`/`--since`/`--until`/`--idle-timeout`/`--timeout`/`--exclude`、显式空 `--contains`/`--regex`、非法 `--regex` 表达式、上下文取值非法、时间窗倒置、输入格式非法、字段为空或重合 |
| `invalid_record` | 3 | JSONL 行不是单个对象，或映射字段违反记录契约 |
| `invalid_encoding` | 3 | 非法 UTF-8 |
| `binary_file` | 3 | 含 `NUL` |
| `not_a_file` | 3 | 顶层路径既不是普通文件也不是目录 |
| `not_found` | 4 | 路径不存在 |
| `permission_denied` | 5 | 无权读取 |
| `io_error` | 1 | 其它读失败 |
| `timeout` | 124 | `-f --timeout` 总墙钟到期 |

### 4.4 双轨输出

| 模式 | stdout | stderr |
|------|--------|--------|
| 人类轨 | 单文件：每行 `timestamp<TAB>level<TAB>message`。多文件（argv ≥2 **或** 展开后多个 `events[].path`）：每行 `path<TAB>timestamp<TAB>level<TAB>message`。启用上下文时在时间戳列前增加 `match`/`context`：单文件 `role<TAB>timestamp<TAB>level<TAB>message`，多文件 `path<TAB>role<TAB>timestamp<TAB>level<TAB>message`。无时间戳或 `unknown` 级别处写 `-`；`-q` 时每行仅 `message`（不输出角色列）。`-f` 时每条输出的事件立即写一行；未启用上下文时无角色列（与 v0.9 相同），启用时角色列布局与静态扫描相同（§2.2.5） | `-v`/`-vv` 摘要（`-f` 在结束后写）。`-vv` 在已传入时追加 `before_context=` / `after_context=`（含显式 0）；未指定不追加。用法/输入错误 |
| `--json`（无 `-f`） | **单个** envelope（pretty-print） | 无进度（`--json` 隐含 quiet）；错误细节在 envelope 内 |
| `--json -f` | **JSONL**：每条输出的事件一行完整 compact envelope（未启用上下文时即每条新匹配事件）；成功结束不另写汇总行；失败再追加一行 `ok=false` envelope | 无进度；人类可读错误仍可写 stderr，机器细节在最后一行 envelope 内 |

颜色仅用于人类轨 stderr；不依赖颜色传达唯一信息。人类轨 stdout 不用颜色（管道友好）。JSONL 每行必须是完整可解析对象（对齐 watchfile 流式 envelope，而不是 pathx stdin 那种裸 result）。

### 4.5 跟随输出的历史约定

`docs/conventions.md` §3.2 写：列表型结果输出 JSONL 时每行一个完整对象，不带外层包装。logx `--json -f` 自 v0.5 起每行是**完整 envelope**（含 `tool` / `version` / `command`），不是裸 `result`。本稳定化只记录冲突，不改字段形状。若要改成无 envelope 的裸对象，需单独裁决后再动契约。

## 5. 平台与编码规则

- 路径参数在 Windows 上同时接受 `/` 与 `\`；Linux/macOS 按 POSIX 路径。
- 所有文本按 UTF-8 处理（conventions §4）；UTF-8 BOM 可接受。
- 换行风格只影响切分，不报告 LF/CRLF（那是 encx 的领域）。
- 无时区时间戳按 UTC；不读取本机时区。
- 命令级输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）。
- 跨平台显式用例：CRLF 与 LF 抽出相同事件；UTF-8 中文消息；Windows 路径 `/` 与 `\`；`--exclude` 分隔符归一。
- 读文件、墙钟、轮询休眠、目录遍历都是 I/O。交叉编译成功 ≠ 该平台运行验证通过。

## 6. 非目标

logx 的产品目标是帮助用户处理日志信息的 CLI，而非服务端日志平台。v0.10.0 的完成按本文已定的读取、事件抽取、过滤、静态与流式上下文、时间线与跟随契约验收；缺少索引服务或平台 UI 不是未完成理由。专用格式、多行事件等若有真实需求，按完整日志处理功能包另行设计，不自动成为本版欠交项。

- ❌ 不做 Windows Event Log / ETW ingest。
- ❌ 不做 SQL Server ERRORLOG、Nginx、Tomcat 专用解析。
- ❌ 不做 `query` 语言、`correlate`、`explain`（含任何 AI 解释）。
- ❌ 不做索引、服务端。
- ❌ 不做行统计（那是 linex）、不做编码探测或转码（那是 encx）。
- ❌ 不做搜索索引，也不把多行拼成一个事件后再匹配。`--contains` / `--regex` 只对单条已提取 `message` 比较。上下文窗口不改变这条谓词。
- ❌ `--regex` 不引入 PCRE 或第三方正则库，不做反向引用/环视，不加 `-i` 等专用开关（用内联 `(?i)`），不做匹配高亮或 `-o` 抽取，不用正则做专用格式 parser。
- ❌ 未指定 `-A`/`-B`/`-C` 时，过滤不把未命中邻居补回。流式上下文不跨文件、不等待或补齐跟随结束时未满的 after 窗口、不回补轮转/截断前的事件。
- ❌ 不把无 `-f` 的 `--json` 改成 JSONL。
- ❌ 不在 core 里直接调用 `time.Now` / `time.Sleep`（相对窗 now、跟随时钟与休眠由 CLI / FollowCtl 注入）。
- ❌ 不做从 stdin 逐行读路径列表、配置文件或 man 页。`--completion` 只输出补全脚本，不自动安装。
- ❌ 不做修改系统状态的操作，因此不提供 `--dry-run`。
- ❌ 不改 linex / recentx / watchfile 行为与 golden。
- ❌ `-f` 对目录不自动 watch 扫描后新出现的文件。
- ❌ 不改 `go.mod`（无新 module）。

`--follow` / `-f` 已在 v0.4 交付；`--json -f` JSONL 已在 v0.5 交付；目录递归已在 v0.6 交付，三者不再列为非目标。

## 7. 依赖评估

### 7.1 库

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 解析（短/长 flag、`-vv` 计数、`--exclude` StringArray） | 已在 `xutils-go/go.mod` 的 v1.0.x | 标准库 `flag`；Cobra | 与 sizex / urlx / recentx 同一解析器；Cobra 对平坦工具过重。**本阶段不改 go.mod**（无新 module） | N/A |
| `regexp` / `time` / `unicode/utf8` | 行首时间戳与级别词、`--regex` 消息过滤（RE2，线性时间）、时刻比较、UTF-8 校验 | 标准库 | 自写扫描；PCRE 绑定 | 用户指定优先标准库；RE2 无灾难性回溯，`-f` 长跑安全 | N/A |
| `encoding/json` | JSONL 对象解码与机器轨 | 标准库 | — | `SetEscapeHTML(false)`，对齐 urlx / dnsx | N/A |
| `sort` / `path` / `path/filepath` / `os` | 多文件按时间戳稳定排序；目录遍历；`--exclude` 的 `path.Match` | 标准库 | doublestar；抽 emptyx 共享包 | 用户指定优先标准库；不抽跨工具共享库 | N/A |

不引入 Cobra。不引入 fsnotify。不把解析或 exclude 抽成跨工具共享库。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.10 | 说明 |
|------|------|------|
| `xutils-go/go.mod` | 不改 | 无新 module；复用已有 pflag，`regexp` 为标准库 |
| `scripts/smoke.ps1` | 改 logx 段 | 版本断言 `0.10.0`；保留既有用例；`-f -C 0` 由用法错误改为成功；追加 `-f -C 1` 人类轨与 JSONL 流式上下文；`-f` 用例带 `--idle-timeout` 或 stdin EOF，必须能结束 |
| `samples/generate.ps1` | 不改 | 示例 7–12 复用已有 `samples/fixtures/logx` |
| `README.md` | 改 logx 行 | 工具状态表 logx 行改为 v0.10.0，写明 `-A`/`-B`/`-C` 可与 `-f` 同用 |
| `docs/conventions.md` | 不改 | 不扩写全局规范 |
| `xutils-go/internal/*` 共享提取 | 不提取 | 独立 `internal/logx` |
| linex / recentx / watchfile | 不改 | 不改行为与 golden |

## 8. 发布配置（Go 线）

按[Go 门禁](../development/go-quality.md)固定工具链，在 Windows 和 Linux x64 分别构建并运行实物。从 `xutils-go` 目录执行下列对应平台的命令。交叉编译只用于检查构建，不能代替原生验收。分发范围见[发行说明](../workflow/distribution.md)。

```powershell
# Windows PowerShell
$env:CGO_ENABLED = '0'
go build -trimpath -ldflags="-s -w" -o dist/logx.exe ./cmd/logx
```

```bash
# Linux
CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o dist/logx ./cmd/logx
```

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `logx.exe` |
| `linux-x64` | `logx` |

- 源码版本 `0.17.0`，版本核对见[版本说明](../workflow/version-index.md)。
- `-V/--version` 输出 `logx 0.17.0`。
- 项目位置：`xutils-go/cmd/logx/` + `xutils-go/internal/logx/{cli,core,output}`。
- 定向验证运行 `go test -count=1 ./internal/logx/... ./cmd/logx` 和 `go vet ./internal/logx/... ./cmd/logx`。每条 `--help` 示例都有对应测试，覆盖人类轨与机器轨。完整模块另按 Go 门禁验收。

## 9. 实现与测试要点

- 分层对齐 urlx / recentx：`cli` 装配 pflag / 颜色 / 调度；`core` 的行解析与过滤纯函数化，读文件与目录遍历隔离在 Load / Expand / Follow；`output` 只渲染 `LogReport`。
- 核心单测：RFC3339、空格分隔无时区按 UTC、`[ERROR]` / `WARNING` 别名、续行继承、CRLF=LF、UTF-8 中文、`--level`、`--since`/`--until`、无时间戳在时窗下丢弃、空文件 0 事件。
- v0.2：多文件交错合并序、单文件不重排、`events[].path`、`-` 与路径混用退出 2、fail-fast 缺失路径 4。
- v0.3：相对窗 `10m` / `1h30m` / `500ms`；`--since` 往回、`--until` 往前；与绝对混用；`0`/负值/非法 duration 退出 3；**全部注入时钟**，禁止在测试里依赖真实 `time.Now` 的墙钟。
- v0.4：`-f` 先打出现有命中再追加；缺省不加 `-f` 与 v0.3 兼容；`--idle-timeout` 空闲结束 0；`--timeout` 124；stdin EOF 结束；短文件后台追加；注入 reader / Sleep / stop，**测试禁止挂死**。
- v0.5：`--json -f` JSONL（每条新匹配事件一行完整 envelope，同一 `LogReport`）；无 `-f` 的 `--json` 仍是单个 envelope；空闲/EOF 结束不写汇总行；`--timeout` 保留已写 JSONL 再追加 `ok=false`；测试与 smoke 必须带 `--idle-timeout` 或 stdin EOF。
- v0.6：目录递归路径序 + 时间戳合并；空目录 0 且 `events=[]`；`--exclude` 分隔符归一、根自身不参与、可重复 OR；子目录链接不进入（造不出则 Skip 并注明）；`-f` 对目录只跟随本次扫描到的文件，扫描后新建的文件不出现；单文件 argv 与 v0.5 字段形状兼容（仅 `version` 与 `exclude=null`）。`Load` 仍拒绝目录（内部只读普通文件）；目录展开在 `Expand`。
- v0.6.2：`--follow` 按路径保存打开时的文件身份；路径换成另一个文件时丢弃未完成片段，偏移与 Extractor 归零并从字节 0 读取。同尺寸替换与更大替换的新文件前缀出现在结果中。同一文件追加不重排、同一文件缩小后行号与续行重置、目录 `-f` 不加入新文件的既有测试保持。
- v0.7：`--contains` 只在 `Filter.Apply` 里用 `strings.Contains` 比较 `message`。覆盖 Unicode、大小写、正则字符按字面、首尾空白不 Trim、仅续行命中、Raw 命中但 Message 不命中、滤掉父行后仍继承、跨读块、末尾 Flush、静态多文件、stdin、follow 初始/追加/轮转、JSONL、0 命中成功，以及未传 flag 时 JSON 不出现 `contains`。静态、空结果、follow 与每条 JSONL 都从同一 `LogReport` 带出该字段。不改 Extractor 的 Push/Flush、轮转与排序。
- v0.8：`--regex` 在 `WithRegex` 里编译一次并存入 `Filter`，`Filter.Apply` 用 `MatchString` 比较 `message`。覆盖锚点、交替、Unicode（含 `\p{Han}` 与 `.` 按 rune）、内联 `(?i)`、默认区分大小写、Raw/时间戳/级别命中但 Message 不命中、与 `--contains` / `--level` 取 AND、空串与非法表达式 3、缺值 2、重复 flag 最后生效、不 Trim、stdin 下非法模式不读取即失败、错误优先级（非法 `--level` 先于非法 `--regex`、非法 `--regex` 先于路径不存在）、零命中 0、仅续行命中且保留继承、跨读块、末尾 Flush、follow 初始/追加/轮转、人类轨、`-q`、静态 JSON、每条 JSONL 带 `regex`，以及未传 flag 时 JSON 不出现 `regex`。
- v0.8.1：不新增 flag，不改普通行提取或正则语义。续行分支的 `Message` 使用已经去掉行终止符的原行，不再 `TrimRightFunc`。覆盖 LF/CRLF/CR、末行无换行、chunk 切分、全空白续行、上一事件不存在时仍两端修剪、跨文件不继承且排序不变、`--regex` / `--contains` 按保留后的 message 匹配。静态抽取、CLI 静态输入与 follow JSONL 走同一 `parseLine`。合成输入，不读真实日志。
- 命令级：进程内 `cli.Run`（生产读一次墙钟后注入）；人类轨与 `--json` 双覆盖；缺失路径 4。相对窗命令级测试走 `RunAt`。跟随走 `RunWith` 注入 FollowCtl。
- `--help` 十四条示例均有对应测试。
- v0.9：`-A`/`-B`/`-C`、显式 0、首尾截断、大窗口、空输入、零命中与全部命中；窗口重叠/相接、命中角色优先、`scanned`/`matched`/`events` 计数；空行不占额度、续行命中与续行上下文、继承与尾部空白；上下文可补入未通过 level/time/contains/regex 的邻居；多文件、乱序时间戳、无时间戳、重复路径、目录递归、exclude、stdin 均不串窗口，且先选择再合并；参数顺序与非法值先于路径错误且不读 stdin；（v0.9 时 follow 组合为用法错误，v0.10 起改为可用）；人类轨/JSON/quiet/verbose；缺省无 `role` 与上下文字段；follow JSONL 字段集合除 `version` 外不变。
- v0.10：`core.StreamWindow` 纯状态机单测覆盖 B 缓冲上限、A 计数、窗口内再次命中重置、已输出不重复、续行事件作上下文、`Reset` 清空；同一事件序列逐条喂入状态机的输出与 `SelectContext` 结果完全相同（性质测试）。初始阶段以 `SelectContext` 输出后静默重放建立状态，覆盖初始阶段末尾窗口延续到跟随阶段。命令级：测试自建临时文件并追加行（`--idle-timeout`），人类轨与 JSONL 走 `testdata` golden；stdin follow；多文件 follow 窗口不跨文件；`-C 0` 有 role 列无邻居；轮转/截断清空缓冲与剩余计数；显式 CRLF/LF 与 BOM；非法上下文值与 `-f` 同现仍退出 3 且不读 stdin；未指定上下文 flag 的 follow 人类轨与 JSONL 除 `version` 外与 v0.9 相同（golden）。
- 跨平台显式用例：CRLF、UTF-8 中文、Windows `/` 与 `\`、`--exclude` 分隔符归一。
- I/O 测试用临时文件 / 注入 reader / 注入时钟与休眠，不把文件系统或墙钟当纯函数。

## 10. v0.10 范围冻结

v0.10 只交付 §2.0「v0.10.0」行：`-A`/`-B`/`-C` 与 `-f` 同用的流式上下文（§2.2.5）。静态上下文语义、无 `-f` 的单 envelope、JSONL 完整 envelope 形状（§4.5 不裁决）均不变。不改 Extractor、继承、尾部空白、`Filter.Apply` 谓词、`go.mod`、解析方言、监听策略、轮转判定与跨块解码。未传上下文 flag 时 follow 与静态扫描的事件集合、人类轨与 JSON 字段集合除 `version` 外与 v0.9.0 相同。Event Log、专用解析器、query 语言、AI explain、索引、匹配高亮、跟随时自动加入新文件、跨文件上下文、等待补齐 after 窗口不得以「顺便」名义进入。

v0.9 已交付静态扫描事件上下文。本版不覆盖 `logx-v0.9.0` 及更早标签。

## v0.11.1 静态查询的资源边界

静态路径保留旧Load对NUL/UTF-8/记录的错误优先级和既有文本多首BOM兼容行为；便利Load/ScanFiles接口仍可用于测试与内部收集，CLI不再调用整份Load。无匹配内存随最大行与B窗口变化；匹配密集时通过私有临时磁盘换取有界选中事件内存。临时磁盘不可写/不足返回io_error；不新增文件字节阈值或flag。follow初始快照和累积报告的资源上界仍是既有行为。这些场景需要单独验证资源使用。

### 扫描时的段索引

连续写入临时文件，扫描时分层归并。每层保留少于 32 个段，段索引空间随溢写次数对数增长。4 MiB 是事件块的估计工作集，读缓冲、最大记录、上下文和运行时开销另计。

强制4097次原始溢写（每事件一段）跨越32/1024进位；逐步核实稳态层中少于32段、磁盘活动段数量、实际打开/关闭计数和峰值，并用相同排序键但不同消息证明跨层稳定性。补损坏段在第32次Add立即触发归并失败、顺序spool真实写入失败、所有句柄和本任务临时目录回收负例。
