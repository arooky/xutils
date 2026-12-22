# 六个跨工具练习

用下面的脚本在临时目录复现任务。先把要用的工具及其依赖放在同一个可信目录。示例假定在仓库根目录运行，`./bin` 是这次要验证的安装目录，系统已有 Python 3 和 Git。

```sh
python scripts/tests/task-chains.py --bin ./bin --output checks.json
python scripts/tests/task-chains.py --bin ./bin --group D01 --group D06 --output selected.json
```

省略 `--group` 会运行六组，可重复指定组号。`--output` 可省略，指定时只创建新文件。脚本逐组显示结果，所有选中组都通过时返回 0，阻塞或失败返回 1。参数错误返回 2。报告只保留组号、执行阶段、工具名、退出码和固定说明，省略路径、摘要值、日志、变量、进程号与命令行。脚本使用系统临时目录，不加载业务配置，不安装工具。

每组先验证上游故障能截断流程，再用成功数据跑完整条链。按步骤检查退出码，部分结果也不能直接交给下游。清单通过原始字节传递，避免文本管道拆分路径。重复消费同一清单时保持工作目录一致。

## D01 提交前检查文件

在仓库根目录按来源选择一条命令。下面生成的清单用 NUL 分隔，适合程序读取。要在终端查看状态和路径，可去掉 `--files-only --existing -0`。

```sh
gitrecent --staged --renames --files-only --existing -0
gitrecent --unstaged --files-only --existing -0
gitrecent --untracked --files-only --existing -0
```

第一条查看暂存区，改名只交出新路径。第二条查看已跟踪文件在暂存后发生的变化。第三条列出没有被忽略的未跟踪文件。三条都只保留当前存在的普通文件。需要核对删除项时，用 `gitrecent --staged --status D --json` 查看原路径。

脚本先等 Gitrecent 成功退出，再把同一份路径清单分别交给 `encx --files0-from - --json` 和 `linex --files0-from - --json`。两个工具都读取**磁盘当前内容**。练习把一行 JSON 暂存后改成三行，同一路径出现在前两份清单里，两次都读到三行。

练习也保留两个已提交端点的对照。用 `gitrecent --files-only --net --range HEAD~1..HEAD --existing -0` 找出仍存在的净变化文件。空清单应得到零个文件。无效范围或同时指定两个来源时，脚本不会启动下游。清单中的路径也可能敏感。

只查看新增项时给两条 Gitrecent 调用都加 `--status A`。练习将结构化变更路径与给下游使用的 NUL 路径逐项对照。

### 只检查准备提交的内容

假设仓库根目录的 `app source.txt` 已暂存一行 `{"msg":"索引"}`，磁盘上已改成三行。给 `--staged-content` 一个相对仓库根目录的字面文件名。输出是这个文件的内容，直接用 `-` 读取。不要传给 `--files0-from`。

下面的 Bash 命令用 `mktemp` 创建私有文件，三个工具都读取同一份暂存内容。文件可能含敏感信息，检查完后请移除本次创建的临时文件。

```sh
staged=$(mktemp) &&
  gitrecent --staged-content 'app source.txt' > "$staged" &&
  encx --expect-encoding utf-8 --json - < "$staged" &&
  linex --json - < "$staged" &&
  jsoncheck --input-format jsonl --quality --duplicate-keys --assert string:/msg --json - < "$staged"
```

Linex 应报告一行，Jsoncheck 应报告一条有效记录。如果文件只在磁盘上、尚未加入索引，Gitrecent 返回 4，后面的检查都不运行。练习还暂存了一个 UTF-16 文件，Encx 返回 1 后不再计行和校验 JSON。

## D02 检查构建产物

先用 `waitx file artifact.json --stable-for 100ms --interval 25ms --timeout 3s --json` 等待文件稳定。用 `hashx` 核对已知内容的 SHA-256，再让 `jsoncheck --baseline expected.json artifact.json --json` 核对结构。练习中另用缺失文件触发等待超时。

稳定窗口只能说明采样期间未观察到变化。实际使用应由可信来源提供摘要和结构基准，并让生产者完成写入后再交付文件。结构一致不保证字段值正确。

## D03 排查运行环境

用 `runx --context --out record -- …` 启动一次受控程序，读取记录中的平台和程序路径来源。用 `driftx verify --json requirements.json` 检查所需程序和 PATH 条目，再用 `whichx` 核对本次查找结果。脚本从 `runx output record --stream stdout --raw` 取出原始日志，先用 Jsoncheck 排除重复键并确认 `service` 和 `msg` 都是字符串，再用 Logx 统计，并单列没有时间的命中。

损坏或缺失记录会阻止后续分析。程序查找只说明当前环境，不能证明过去启动的是同一份程序。日志、命令参数和工作目录均可能含敏感信息，记录只放在私有目录。练习只运行自建命令，不执行记录中的内容。

### 查找顺序变了，实际运行的程序也变了吗

脚本把 Whichx 和 Jsoncheck 分别复制到两个私有目录，使用同一个临时文件名。两次运行之间只反转子进程 PATH 的目录顺序。每次都采集 Driftx 快照、`whichx -a --json` 查找结果，并用 Runx 记录同名程序的 `--version` 输出。先核对实际输出来自哪一个工具，再比较记录。

```sh
runx compare left right --byte-diff --drift-report path-delta.json --which-before left-choice.json --which-after right-choice.json --json
```

这条命令使用练习中生成的文件。输出不同返回 1。两份版本输出从偏移 0 开始不同，标准错误相同，对应的 `byte_diff.first_changed_offset` 为 null。查看 `result.diagnostics` 下的 `drift.path_reordered` 和 `resolution.selected_changed`，本例两者均为 true。另一个对照只改变环境变量状态，查找结果保持一致。原始报告可能含路径和变量名，应按私有数据管理。

### 确认日志质量后再统计

按 [Logx 手册](tools/logx.md) 准备四行 `requests.jsonl`，检查期间保持文件不变。即使只按服务和状态码分组，Logx 也需要字符串消息。例如 `{"service":"api","status":503}` 有两个分组字段，却缺少 `msg`。将下面的规则保存为 UTF-8 文件 `rules.json`。

```json
{"schema":"jsoncheck.rules.v1","assertions":["string:/service","number:/status","string:/msg"],"duplicate_keys":true}
```

在 Bash 或 PowerShell 7 中用 `&&` 让前一步失败时立即停止。第一条命令也可以写成 `jsoncheck --input-format jsonl --quality --duplicate-keys --assert string:/service --assert number:/status --assert string:/msg requests.jsonl`。

```sh
jsoncheck --input-format jsonl --quality --rules rules.json requests.jsonl && logx --input-format jsonl --stats --group-by service --group-with status --top 1 --json requests.jsonl
```

第一名是 api/503，共两次。`result.stats.by_pair.omitted` 为 2，表示未展示的命中次数。去掉 `--top 1`，还应依次看到 api/200 一次、web/503 一次。统计会显示分组值，请避开敏感字段。

脚本把同一份原始字节分别送到各程序的标准输入，核对内联断言和规则文件的结果。可在私有副本末尾加一条记录观察流程停在哪里。

| 情况 | 处理 |
|---|---|
| 必需字段缺失、为 null 或类型不符，键重复，或某行 JSON 损坏 | Jsoncheck 返回 1，不启动 Logx。 |
| 规则文件含未知成员 | Jsoncheck 返回 3，不启动 Logx。 |
| 消息和分组字段合格，但 `time` 为无效的 RFC 3339 时间或 `level` 为布尔值 | 这组规则允许省略时间和级别。Logx 检查它们的值，返回 3 后停止，不使用部分统计。 |

### 还要拦住空日志、空消息和未知服务

若这批请求只应来自 api 或 web，把下面的内容另存为 `requests.rules.json`。保留重复键检查，在文件规则里增加最低记录数、非空字符串和服务名枚举。

```json
{"schema":"jsoncheck.rules.v1","assertions":["string:/service","number:/status","string:/msg"],"duplicate_keys":true,"min_records":1,"non_empty":["/msg"],"enums":{"/service":["api","web"]}}
```

用 `jsoncheck --input-format jsonl --quality --rules requests.rules.json --json requests.jsonl` 检查。空文件、`msg` 为空字符串或服务名不在枚举内都会返回 1，停止统计。非空检查保留空格，服务名区分大小写。空文件的 `result.invalid` 仍是 0，此时 `result.min_records_met` 为 false。决定是否继续时请看退出码。

### 各服务的请求中有多少返回 503

沿用四行样本和 `requests.rules.json`。用 Bash 在检查成功后将同一文件送入 Logx 的标准输入。

```sh
jsoncheck --input-format jsonl --quality --rules requests.rules.json requests.jsonl &&
  logx --input-format jsonl --stats --group-by service --ratio-field status=503 --json - < requests.jsonl
```

在 `result.stats.by_field.groups` 中，`ratio_count` 是返回 503 的次数，`count` 是该服务的请求数，`ratio_pct` 是百分数。api 为 2/3（66.67%），web 为 1/1（100%）。如果先用 `--field status=503` 过滤，api 的那条 200 也会从分母中消失。要看每个状态码的次数，单独运行前面的 `--group-with status` 示例。

## D04 盘点清理候选

用 `recentx --type file --top 2 -0 .` 选择最近修改的两个文件。先用 `sizex --read0 --json -` 汇总，再将原始清单交给 `hashx hash --files0-from - --json` 检查内容摘要。练习另选一个不存在的目录验证失败路径。

此流程只列举、统计和读取文件。相同大小不足以证明内容相同，相同摘要也不能判断文件能否删除。脚本不删除业务文件。

## D05 核对本机监听

临时绑定 `127.0.0.1` 的系统分配端口。监听前先核对 `portcheck` 返回未连通，开始监听后再确认连通。用 `ownx` 查询监听者，按名称交给 `pidofx --parent`，从候选中按进程号核对身份，再用 `proctree --pid` 和 `--ancestors` 核对父子关系。

只连接本次练习占用的回环端口。观察过程不向服务发送应用数据，不操作进程。其他用户、容器或权限限制可能影响可见性，缺少权限会单独报告。几次查询并非同一时刻的系统快照。

## D06 验证部署配置

将必需键及类型放入 `rules.json`。用 `kvx check --rules rules.json target.env --json` 检查文件，并保留模板检查作对照。用 `envx --check --non-empty XR_CONFIG --json` 检查进程中的变量，再用 `driftx snapshot --scope env --env-state-only --vars-file vars.txt state.json` 保存状态，`driftx check --use-snapshot-scope --json state.json` 复核。

类型错误的配置应在第一步停止。配置文件不会自动注入环境。仅记录状态时，非空值替换为另一个非空值不会触发变化，移除变量才会报告。键名、主机信息和快照文件仍需妥善保管。
