# 按任务找工具

## 路径与文件

| 想做什么 | 从这里开始 | 你会看到什么 |
| --- | --- | --- |
| [找到刚才保存的文件](tools/recentx.md) | `recentx --top 5 .` | 最近修改的五个文件。时间列用 UTC，输入日期或时分按本地时间解释 |
| [找到最大的文件](tools/sizex.md) | `sizex --top-files 3 .` | 默认按逻辑长度排名。按磁盘分配空间排名时加 `--allocated --top-by allocated` |
| [列出空文件](tools/emptyx.md) | `emptyx --kind file .` | 默认显示类型和路径。只列路径加 `-q`，用 NUL 分隔加 `-0` |
| [判断是否需要重新生成产物](tools/newerx.md) | `newerx input.txt output.txt` | 只比时间。输入严格更新返回 0，未更新返回 1。缺失返回 4，无权读取返回 5，先查失败原因 |
| [等待下一次保存](tools/watchfile.md) | `watchfile . --once --timeout 8s` | 观察第一批变化。收到溢出警告时应重新核对目录 |
| [整理包含 `..` 的路径](tools/pathx.md) | `pathx normalize draft/../report.csv` | 只整理字符串。查实际位置用 `resolve`，判断是否为同一文件对象用 `same --physical` |
| [核对下载文件](tools/hashx.md) | `hashx verify --root . SHA256SUMS` | 使用可信清单，逐项核对。比较两份本地文件用 `hashx compare before.txt copy.txt` |
| [判断扩展名是否可信](tools/headx.md) | `headx demo.zip` | 查看识别的格式。确认可展示文件内容后，再用 `--hex N` 查看开头字节 |

## 文本与配置

| 想做什么 | 从这里开始 | 你会看到什么 |
| --- | --- | --- |
| [两份文件看起来一样，摘要却不同](tools/encx.md) | `encx a.csv b.csv` | 分别核对编码依据、BOM 和换行，在新副本上预览改写 |
| [查第一处改动](tools/diffline.md) | `diffline before.txt after.txt` | 新增、删除、修改的连续差异块数，以及首处差异在左侧的行号 |
| [找出超长行](tools/linex.md) | `linex --longer-than 120 notes.txt` | 列出严格超过 120 个 Unicode 标量的路径、行号和长度。用 `linex -v notes.txt` 查最长行的位置 |
| [从日志中找失败请求](tools/logx.md) | `logx --contains refused app.log` | 可持续跟踪。算[各服务的 503 占比](tools/logx.md#各服务有多少请求返回-503)时，先移除只保留失败请求的筛选 |
| [检查 JSON 配置里的字段](tools/jsoncheck.md) | `jsoncheck --get /name config.json` | 指定位置的 JSON 值。校验整份文件可省略 `--get /name` |
| [检查配置文件中有哪些键](tools/kvx.md) | `kvx inspect app.env` | 键名、数量和重复项。部署前可按模板检查 |

## 进程与网络

| 手上的线索 | 从这里开始 | 下一步 |
| --- | --- | --- |
| [端口被占用](tools/ownx.md) | `ownx --explain port 8080` | 按监听地址核对已确认的 PID 和无法归属的记录。`-q` 只列已确认的 PID，并去重 |
| [已知进程名](tools/pidofx.md) | `pidofx --paths python` | 核对 PID 和路径。只知道启动参数时加 `--command-line` |
| [已知进程号](tools/proctree.md) | `proctree --pid 1234 --ancestors` | 沿父进程查启动来源。把 1234 换成实际 PID |
| [服务是否能连通](tools/portcheck.md) | `portcheck 127.0.0.1:8080` | 查看连接结果和耗时。超时或 UDP 无应答不能证明端口已关闭 |
| [域名解析到哪里](tools/dnsx.md) | `dnsx localhost` | 查看系统解析结果。重复查询时先看完成轮数和有记录的轮数，两轮都没有记录也可能一致 |
| [链接中的参数或转义字符](tools/urlx.md) | `urlx 'https://example.org/docs?q=hello'` | 在本机查看主机、路径和查询参数 |

查不到监听者时，先看权限提示和 `--diagnostics`。同一 PID 可能被重用，继续排查前请重新核对名称和路径。详见[从端口追溯启动来源](task-chains.md#核对本机监听)。

## 执行与环境检查

| 想做什么 | 从这里开始 | 怎么选 |
| --- | --- | --- |
| [刚升级却仍在运行旧程序](tools/whichx.md) | `whichx -a --why git` | 查 PATH 顺序，另用 `--trace` 看转发线索。回到原终端用 PowerShell 的 `Get-Command git -All` 或 Bash 的 `type -t git` 核对实际选择 |
| [检查进程是否继承了变量](tools/envx.md) | `envx --check PATH` | 只看是否设置或为空，避免输出变量原值 |
| [核对两个环境的差异](tools/driftx.md) | `driftx check --scope path paths.json` | 先按手册保存一份 PATH 快照，稍后与当前环境对照 |
| [保留一次运行的输出](tools/runx.md) | `runx --out run-demo -- git --version` | 将报告和两路输出写入新目录。使用不含敏感参数的命令 |
| [比较已有的两次运行](tools/runx.md) | `runx compare before after` | 核对退出状态和两路输出的首差位置，查看是否采集了上下文。不会重跑命令 |
| [量一次运行需要多久](tools/timex.md) | `timex -- git --version` | 用 `--` 分隔被测命令。加 `--json` 后子进程输出转到 stderr |
| [等文件出现后继续](tools/waitx.md) | `waitx --timeout 2s file ready.txt` | 空文件也算存在。等待写入内容加 `--non-empty`，超时返回 124 |
| [让偶发失败的操作再试一次](tools/retryx.md) | `retryx --max-attempts 2 -- git --version` | 默认首次返回 0 即停。设了判定规则时以 retryx 退出码为准，只重试可安全重复的操作 |
| [解释退出码](tools/exitx.md) | `exitx 127` | 数字只能提示惯例。要确认 Unix 直接子进程是否由信号终止，用 `exitx run` 观察该次执行 |

## Git 查询

在有提交记录的仓库根目录运行。下面以已跟踪的 `README.md` 为例。

| 想知道什么 | 从这里开始 | 怎么看结果 |
| --- | --- | --- |
| [最近提交了什么](tools/gitrecent.md) | `gitrecent --limit 5` | 先看提交、作者和文件数量，再读最近五条记录 |
| [哪些提交改过这份文件](tools/gitrecent.md) | `gitrecent --limit 5 -- README.md` | 只看涉及这份文件的最近五条记录。文件名要放在 `--` 后面 |
| [谁最后改了第一行](tools/gitwhy.md) | `gitwhy --revision HEAD --line 1 README.md` | 指定 `HEAD` 以提交为准。省略版本时，单行归属按工作树，区间和 `--history` 按 `HEAD` |

暂存后又改了文件时，用 `gitrecent --staged-content` 读取将要提交的内容。把暂存路径直接交给其他命令，它们通常读到磁盘上的新内容。见[只检查准备提交的内容](task-chains.md#只检查准备提交的内容)。

## 怎么读第一条结果

先看结果，再看退出码。PowerShell 用 `$LASTEXITCODE`，Bash 用 `$?`，都要紧接上一条命令读取。

- **没有输出**　`emptyx` 没找到空文件或 `logx` 没匹配到日志时仍可成功。查询进程时还要检查权限和可见范围。
- **退出码为 1**　`diffline` 比较完成且发现变化、`newerx` 判断第一个文件没有更新时都可能返回 1。脚本可结合 `--json` 的结果和错误码区分读取失败。
- **路径不存在**　帮助中出现的 `samples/fixtures` 来自源码仓库。可换成本机文件，或按对应手册创建小样本。

## 把文件清单交给另一个命令

以下 Bash 示例在同一工作目录运行。先选一个只含练习文件的目录，进入后执行。括号中的 `pipefail` 只在当前示例里生效，能让上游读取失败反映在整条管道的退出状态中。

```bash
(set -o pipefail; recentx --top 5 -0 . | sizex --read0 --json -)
(set -o pipefail; emptyx --kind file -0 . | pathx normalize --read0 -0 -)
```

第一条管道按最近修改顺序统计最多五个文件的大小。第二条只取零字节文件，演示如何规范化 UTF-8 路径并保留 NUL 分隔。Linux 文件名中有字面反斜杠时给 `normalize` 加 `--as unix`。如果路径里有符号链接和 `..`，重新打开文件时要保留原始路径，避免指向另一个文件。不要把原始 NUL 清单存入 Shell 字符串。文件名含换行时，逐行读取会破坏记录边界。

要据此决定是否继续操作，先单独保存上游的原始输出并检查退出码。上游失败时即使有结果也要停。上游成功但清单为零字节，表示没有路径，`hashx` 会拒绝这种输入。非空时先排除空项，并确认末尾有 NUL。`pathx` 可能为截断的末项补上 NUL，无法用它判断原文是否完整。见[六种读取方式和先检查再使用的示例](../development/path-pipes.md#字节和错误边界)。

确定至少有一个匹配文件时，可将路径交给 [hashx](tools/hashx.md)。

```bash
(set -o pipefail; recentx --within 24h -0 . | hashx hash --files0-from - --json)
```

如果没有命中，Recentx 成功并写出零字节。Sizex 接受空清单并返回空结果，Hashx 则按清单规则返回 3。若要在扫描失败时完全阻止下一步，应先将清单写入扫描范围外的临时文件，核对扫描退出码和清单长度后再交给消费端。部分失败时，管道中可能已经写入部分结果。

需要定位管道中哪一步失败时，在 Bash 中立即保存 `PIPESTATUS`。以下示例假设当前 Shell 没有开启遇错即退的 `set -e`。

```bash
recentx --top 3 --zero . | sizex --read0 --json -
codes=("${PIPESTATUS[@]}")
printf 'recentx=%s sizex=%s\n' "${codes[0]}" "${codes[1]}"
```

两项都为 0 才能确认管道两端成功。扫描根目录不存在时，Recentx 返回 4，Sizex 仍可能成功读到空清单。

## 检查中文管道

在 PowerShell 7 或 Bash 中运行下面这条命令。它只处理字符串，不会打开或创建文件。

```sh
pathx normalize 资料/临时/../说明.txt | logx --contains 说明 -
```

应能看到“资料”和“说明.txt”，中间的“临时”目录已经消去。开头两个短横线表示这段路径没有日志时间和级别。若单独运行 `pathx` 时中文正常，经过管道后却看不到结果，先检查 Shell 的管道编码。末尾的 `-` 让 `logx` 从标准输入读取。

## 继续排查

- [命令组合示例](task-chains.md)涵盖提交前检查、构建产物、环境变化、磁盘清理、端口归属和部署配置。
- 用 `--version` 查看本机版本。升级前查[变更记录](../../CHANGELOG.md)和[安装与更新](install.md)。

### 查看这次运行里哪个服务最常出现

先在新的私有目录用 `runx --out record -- 你的命令` 保存记录。示例要求标准输出每行是一个 JSON 对象，`msg` 和 `service` 都是字符串。记录和导出的日志可能包含敏感内容。下面用 Bash 将原始字节保存到新文件，每一步成功才运行下一步。

```sh
(set -C; runx output record --stream stdout --raw > run.jsonl) &&
  jsoncheck --input-format jsonl --quality --duplicate-keys --assert string:/service --assert string:/msg run.jsonl &&
  logx --input-format jsonl --stats --group-by service --top 5 --json run.jsonl
```

`set -C` 防止覆盖已有的普通文件。导出成功后保持文件不变，统计时仍读取 `run.jsonl`，不要把校验报告传给 `logx`。

例如下面两条事件之间有一行空白。

```text
{"msg":"one","service":"api"}

{"msg":"two","service":"api"}
```

直接统计会跳过空行，仍报两条命中。上面的整批检查会返回 1，统计不会启动。用 `jsoncheck --input-format jsonl --json run.jsonl` 逐行排查，第二份结果的 `result.record_line` 是 2，错误码为 `invalid_json`。修正日志来源后重新导出并检查，两行通过后才能看到 `api` 的计数为 2。

在 `result.stats.by_field` 中按出现次数查看 `groups`，`omitted` 是未展示的命中条数。字段检查通过后，Logx 仍可能因时间格式或级别类型错误返回 3。若日志还含数字 `status`，可以[按服务和状态码统计次数](task-chains.md#确认日志质量后再统计)，或[比较各服务的 503 占比](task-chains.md#各服务的请求中有多少返回-503)。

### 区分模板缺项、环境未设置和运行环境变化

假设模板和实际文件中都应有 XR_CONFIG，进程也应设置该变量。在私有新目录准备只含一行 `XR_CONFIG` 的 vars.txt。下列命令不会把配置文件载入进程。

```sh
kvx check --template template.env target.env --non-empty
envx --check --non-empty XR_CONFIG
driftx snapshot --scope env --env-state-only --vars-file vars.txt state.json
driftx check --use-snapshot-scope state.json
```

前两条分别检查文件与进程。`state.json` 必须是新文件名。若要更新基线，请另存到新路径，成功后再用 `check` 读取新快照。状态快照还会核对默认变量，忽略非空值之间的变化。文件名和变量名仍可见。
