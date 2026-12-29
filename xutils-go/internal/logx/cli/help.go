package cli

const shortHelp = `logx  查找日志消息，统计命中或跟随新增内容

用法  logx [选项] 文件或目录，也可用 - 读取管道

示例  第一条查看命中行，第二条只看命中数
  echo "connection refused" | logx --contains refused -
  echo "connection refused" | logx --stats -q -

  --contains 文本      只看包含该文本的消息
  -C 行数              查看命中前后的记录
  -f                   持续跟随，用 Ctrl+C 停止
  --input-format jsonl 按行读取 JSON 对象
  --json               输出报告，跟随时每条一行

没有命中也会成功。JSONL 读取跳过空行。
严格检查请先校验原始日志，校验失败就停止。
重定向的消息可能保留控制字符和敏感内容。

更多筛选、分组、时限与退出码见 logx --help
`

// 帮助先展示用户任务，再列完整选项和边界；选项默认值从实际解析器生成。
const helpHeader = `logx — 筛选、合并和跟随文本或 JSONL 日志事件

用法：
  logx [选项] <path>...
  logx [选项] -

示例：从管道筛选消息
  echo "connection refused" | logx --contains refused -
  末尾的 - 表示读入管道。时间和级别缺失时各显示一个 -，没有命中也返回 0。

单独用 -h 查看一屏示例，--help 查看完整参考。
JSONL 读取会跳过空行。若空行也应报错，请先逐行校验，成功后再统计同一份原始日志。
--json 选择报告格式。不要把上游的校验报告当作日志事件。

默认读完退出，按文本解析并输出人类可读时间线；无过滤、无上下文。
path 可为普通文件或目录；目录递归普通文件，不进入子目录链接。
单独的 - 从 stdin 读取，不能与路径混用。所有输入须为 UTF-8。
终端会把消息、路径和诊断中的控制字符显示为转义序列。--no-color 不关闭此保护。
重定向的文本消息可能保留控制字符。直接检查未知日志时，请让 logx 输出到终端。

`

const helpExamples = `示例：筛选已有日志
  # 以下命令需准备对应的 UTF-8 日志，可把 samples/fixtures 下的路径换成自己的文件或目录。
  # 查看时间线；多文件时按时间戳合并，并标明来源
  logx samples/fixtures/logx/app.log
  logx --json samples/fixtures/logx/app.log samples/fixtures/logx/worker.log

  # 选出 error 及以上级别；或从 10 分钟前起筛选
  logx --level error --json samples/fixtures/logx/app.log
  logx --since 10m --json samples/fixtures/logx/recent.log

  # 按消息筛选，或在命中前后各带 1 条事件
  logx --contains "connection refused" --json samples/fixtures/logx/app.log
  logx --regex "^connection (refused|reset)" --json samples/fixtures/logx/app.log
  logx -C 1 --contains "connection refused" --json samples/fixtures/logx/app.log

  # 扫描目录；可排除路径（--exclude 可重复）
  logx --json samples/fixtures/logx
  logx --exclude worker.log --json samples/fixtures/logx

  # JSONL 输入须显式选择；可映射顶层字段
  logx --input-format jsonl --level warn --json samples/fixtures/logx-jsonl/app.jsonl
  logx --input-format jsonl --message-field body -q samples/fixtures/logx-jsonl/custom.jsonl

  # 按原始级别字段精确筛选并统计，或生成补全脚本
  logx --input-format jsonl --field level=WARN --stats samples/fixtures/logx-jsonl/app.jsonl
  logx --input-format jsonl --stats --group-by level --top 5 samples/fixtures/logx-jsonl/app.jsonl
  # 统计服务与状态的组合。请先准备含 msg、service、status 的 requests.jsonl
  logx --input-format jsonl --stats --group-by service --group-with status --top 1 requests.jsonl
  # 用全部请求作分母时不要加 --field status=503，否则只剩 503 请求
  logx --input-format jsonl --stats --group-by service --ratio-field status=503 --json requests.jsonl
  logx --stats --bucket 5m samples/fixtures/logx/app.log
  logx --stats --compare-window 2026-07-26/2026-07-27 --compare-window 2026-07-27/2026-07-28 samples/fixtures/logx/app.log
  logx --completion bash

示例：跟随追加日志
  # 先输出已有事件，再输出新追加事件；空闲 500ms 后成功结束
  logx -f --idle-timeout 500ms samples/fixtures/logx/app.log
  logx --json -f --idle-timeout 500ms samples/fixtures/logx/app.log

  # 追加的命中也带前后文；窗口按文件独立维护
  logx -f -C 1 --contains "connection refused" --idle-timeout 500ms samples/fixtures/logx/app.log

`

const helpDetails = `输入与输出：
  --input-format 默认 text，jsonl 每个非空行须为一个对象；与 --json 输出独立。
  JSONL 默认字段为 time / level / msg；映射只接受顶层字面键。
  --since 与 --until 的时间窗包含上下界，日期按 UTC 解释，--until 日期包含整天。相对时间从启动时刻计算，跟随期间不滚动。
  --level、--since、--until 和两种跟随时限都不能传空值。无需限制时省略对应选项。
  --contains / --regex 只匹配提取后的消息；多个筛选条件同时满足才命中。
  --field 区分大小写，比较字符串、数字原文或布尔值，缺键和 null 不命中。
  --stats 仅用于静态查询，按级别和来源统计直接命中。加 -q 只给命中总数。
  --compare-window START/END 需与 --stats 同用，先基线后当前，两窗不能重叠。
  每窗含起点、不含终点。边界为 UTC 日期零点或带时区的 RFC3339 整秒时间。
  按整窗秒数计算速率，基线为零时百分比为空。无时间及窗外命中单列。
  --group-by 可列出新增和消失组。比较时不能使用 --since、--until、--bucket 或 --top。
  --bucket 每隔指定秒数汇总，按 UTC 从 Unix 纪元对齐，含起点、不含终点。
  只列非空桶，无时间命中单列。可逐桶分组排名，最多 65536 个桶。
  桶内合计最多 65536 组、4 MiB 组值。超限时增大间隔或缩小时间范围。
  --group-by 按 JSONL 顶层字段的原始类型和值分组，--top 只展示命中次数最多的前 N 组。
  加 --group-with 指定不同的第二个键，按两列组合全局排名，不能与 --bucket 或 --compare-window 同用。
  组合次数相同时先比较第一列，再比较第二列。未展示数按命中次数累计。
  同次数按类型名和值升序。空字符串、null、缺键分开计数，数组和对象各汇成一组。
  --ratio-field 按 --field 规则只计分子，分母为筛选后组内命中数。百分比四舍五入到两位。
  仅限单字段分组，不能与 --group-with、--bucket 或 --compare-window 同用。
  --top 按分母排名，omitted 统计未展示的命中次数。ratio_key_filtered 表示 --field 也筛选了占比字段。
  最多 65536 组，组值总量最多 4 MiB，超限返回 3。分组值可能含敏感信息。
  -A/-B/-C 按事件补上下文，不按物理行；0 命中仍成功。
  --json：静态输出一个 JSON 对象；-f 时每条输出事件一行 JSON 对象（JSONL），
  成功结束不加汇总行，失败追加错误对象。时间线加 -q 每行只输出消息，--json 优先。
  结果写 stdout，诊断写 stderr；人类轨默认每行时间戳、级别、消息，以 TAB 分隔。

跟随与资源边界：
  -f 默认持续等待；stdin 在 EOF 结束，文件可按信号或显式超时结束。
  --idle-timeout 空闲结束为成功；--timeout 总时限到期为 124，两者仅用于 -f。
  跟随目录只监视首次扫描到的文件，不发现新文件；轮转或截断重置上下文。
  静态扫描需最大记录、前上下文窗口和选中事件工作集；结果较多时写入私有临时磁盘。
  多文件还需文件列表与归并索引/缓冲。临时磁盘不可用返回 1；不限制文件或记录长度。
  -f 分块读取并逐条输出，不保留累计结果。内存仍受文件数、最长行和上下文影响。

退出码：
  0 成功（含无命中）  1 I/O 失败  2 用法错误  3 输入无效
  4 路径不存在  5 权限不足  124 跟随总时限到期
`

var helpOptionGroups = []struct {
	title string
	names []string
}{
	{"输入选项", []string{"input-format", "time-field", "level-field", "message-field", "exclude"}},
	{"筛选与上下文选项", []string{"level", "since", "until", "contains", "regex", "field", "after-context", "before-context", "context"}},
	{"跟随选项", []string{"follow", "idle-timeout", "timeout"}},
	{"输出与通用选项", []string{"stats", "bucket", "compare-window", "group-by", "group-with", "ratio-field", "top", "json", "quiet", "verbose", "no-color", "help", "version", "completion"}},
}
