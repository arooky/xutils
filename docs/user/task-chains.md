# 命令组合示例

示例中的输出文件请放在新目录中，避免覆盖已有数据。

| 想解决的问题 | 会用到的工具 |
| --- | --- |
| [提交前，怎么只检查已经暂存的内容？](#提交前检查文件) | gitrecent、encx、linex、jsoncheck |
| [构建产物写完了吗，内容符合预期吗？](#检查构建产物) | waitx、hashx、jsoncheck |
| [同一命令执行结果不同，如何查环境和日志？](#排查运行环境) | runx、whichx、driftx、jsoncheck、logx |
| [最近生成的文件占了多少空间？](#盘点清理候选) | recentx、sizex、hashx |
| [服务能否连通，哪个进程在监听？](#核对本机监听) | portcheck、ownx、pidofx、proctree |
| [配置文件写对了，程序为什么仍然读不到？](#验证部署配置) | kvx、envx、driftx |

## 提交前检查文件

在仓库根目录按来源选择一条命令。下面生成的清单用 NUL 分隔，适合程序读取。要在终端查看状态和路径，可去掉 `--files-only --existing -0`。

```sh
gitrecent --staged --renames --files-only --existing -0
gitrecent --unstaged --files-only --existing -0
gitrecent --untracked --files-only --existing -0
```

第一条查看暂存区，改名只交出新路径。第二条查看已跟踪文件在暂存后发生的变化。第三条列出没有被忽略的未跟踪文件。三条都只保留当前存在的普通文件。需要核对删除项时，用 `gitrecent --staged --status D --json` 查看原路径。

将路径清单交给 `encx --files0-from - --json` 或 `linex --files0-from - --json`，读取的都是**磁盘当前内容**。如果暂存一行 JSON 后又把它改成三行，路径可能同时出现在前两份清单里，按路径读取时都会看到三行。

只查看新增文件时加 `--status A`。要对照两次提交，用 `gitrecent --files-only --net --range HEAD~1..HEAD --existing -0` 列出仍然存在且内容有变化的文件。只在上游成功后继续，传递 NUL 清单时保留原始字节，读取时使用相同的工作目录。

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

`linex` 应报告一行，`jsoncheck` 应报告一条有效记录。如果把暂存路径清单传给 `linex --files0-from -`，它会打开工作树里的文件，报告三行。查询文件的提交历史时用 `gitrecent -- README.md`，首个位置参数留给仓库目录。

判断空文件要先看 `gitrecent` 的退出码。已暂存的空文件返回 0，读到零字节。仅用 `git add -N` 登记意向或文件尚未加入索引时返回 4，无法识别 Git 的索引记录时返回 1。遇到这些失败时不要使用重定向产生的空文件。若暂存的是 UTF-16 文件，`encx` 返回 1，后续命令同样不会继续。

## 检查构建产物

将 `{"build":1}` 保存为 `expected.json`，再原样复制为 `artifact.json`。依次运行下面三条命令。

```sh
waitx file artifact.json --stable-for 100ms --interval 25ms --timeout 3s --json
hashx -q artifact.json
jsoncheck --baseline expected.json artifact.json --json
```

1. `waitx` 观察到文件长度和修改时间持续稳定才成功。文件一直没有就绪时，三秒后返回 124。
2. 将 `hashx` 的结果与可信来源给出的 SHA-256 核对。练习时可用 `hashx -q expected.json` 取得对照值。摘要不同就停下来检查。
3. `jsoncheck` 核对结构。若只把 `1` 改成 `2`，结构仍然相同，文件摘要却已经不同。

稳定窗口内没观察到变化，仍有可能是写入暂时停顿。能控制生成程序时，请让它在写完后再交付文件。

## 排查运行环境

同一条命令在两个终端里表现不同，先在每个终端分别核对搜索顺序，再将运行结果保存到不同的新目录。下面以 Git 为例。

```sh
whichx -a git
runx --context --out record -- git --version
runx output record --stream stdout --raw
```

将两份记录放在可信的私有目录内。命令参数、工作目录和日志都可能含有敏感信息。损坏或缺失的记录应先恢复，再作比较。

### 查找顺序变了，实际运行的程序也变了吗

`whichx` 只能说明查询时会找到哪个程序。要回看当时的环境，按 [runx 的离线对照示例](tools/runx.md#用离线报告解释差异)保存两次运行的 PATH 快照和查找结果。项目已有环境要求文件时，还可先用 `driftx verify --json requirements.json` 检查所需程序和搜索路径。

假设两个目录都有同名程序，交换搜索顺序后，先看 `drift.path_reordered` 判断 PATH 是否重排，再看 `resolution.selected_changed` 判断首选程序是否改变。最后对照运行记录中的程序路径、退出码和版本输出。不同路径可能指向相同的版本。缺少当时的记录时，把对应结论留为未知。

`driftx` 的 PATH 快照保存目录数组。`whichx --env` 需要环境变量的原始字符串，不能直接使用这份数组。给 `runx compare` 的 `--which-before` 和 `--which-after` 分别传入两个终端当时保存的 `whichx --json` 报告，用 `--drift-report` 传入差异报告。

### 确认日志质量后再统计

日志来自运行记录时，先[导出并校验标准输出原文](tasks.md#查看这次运行里哪个服务最常出现)。`logx` 跳过空行，命中数无法证明每一行都通过了校验。

按 [logx 的四行请求示例](tools/logx.md#按服务和状态一起统计) 准备四行 `requests.jsonl`，检查期间保持文件不变。即使只按服务和状态码分组，Logx 也需要字符串消息。例如 `{"service":"api","status":503}` 有两个分组字段，却缺少 `msg`。将下面的规则保存为 UTF-8 文件 `rules.json`。

```json
{"schema":"jsoncheck.rules.v1","assertions":["string:/service","number:/status","string:/msg"],"duplicate_keys":true}
```

在 Bash 或 PowerShell 7 中用 `&&` 让前一步失败时立即停止。第一条命令也可以写成 `jsoncheck --input-format jsonl --quality --duplicate-keys --assert string:/service --assert number:/status --assert string:/msg requests.jsonl`。

```sh
jsoncheck --input-format jsonl --quality --rules rules.json requests.jsonl && logx --input-format jsonl --stats --group-by service --group-with status --top 1 --json requests.jsonl
```

第一名是 api/503，共两次。`result.stats.by_pair.omitted` 为 2，表示未展示的命中次数。去掉 `--top 1`，还应依次看到 api/200 一次、web/503 一次。统计会显示分组值，请避开敏感字段。

可在私有副本末尾加一条记录观察流程停在哪里。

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

## 盘点清理候选

在只有练习文件的目录中运行下面的 Bash 命令。先生成清单，再让两个工具读取同一批路径。清单放在扫描范围之外，检查完请移除这份临时文件。

```bash
list=$(mktemp) &&
  recentx --type file --top 2 -0 . > "$list" &&
  test -s "$list" &&
  sizex --read0 --json - < "$list" &&
  hashx hash --files0-from - --json < "$list"
```

`recentx` 选出最近修改的两个文件。没有文件时，`test -s` 会阻止后续操作。`sizex` 显示大小，`hashx` 计算摘要。两次读取之间请保持文件不变。即使内容相同，也要核对每份文件的用途再决定是否清理。

## 核对本机监听

假设自己启动的服务应在本机 TCP 8080 端口监听。先检查能否建立连接，再查进程归属。

```sh
portcheck 127.0.0.1:8080
ownx 8080
```

如果 `ownx` 显示的程序名是 `python`，进程号是 `1234`，可以继续查它的路径和父进程。请用实际查到的名称和 PID。

```sh
pidofx --paths --parent python
proctree --pid 1234 --ancestors
```

先按 PID 区分同名程序，再查看谁启动了它。这些命令不会停止服务。权限、容器边界和进程退出都可能影响结果。查不到监听者时，见 [ownx 的诊断说明](tools/ownx.md#怎样判断未见结果是否可靠)。

## 验证部署配置

把 `XR_CONFIG=demo` 写入 `target.env`，另建 `vars.txt`，只写一行 `XR_CONFIG`。将下面的检查条件保存为 `deploy.rules.json`。

```json
{"required":["XR_CONFIG"],"non_empty":true}
```

分别检查文件和当前进程。第二条可能返回 1，因为写入配置文件不会自动设置进程环境。

```sh
kvx check --rules deploy.rules.json target.env --json
envx --check --non-empty XR_CONFIG --json
```

需要在部署后复查时，先将正常环境的变量状态保存到新的 `state.json`，再到待查环境中运行第二条命令。

```sh
driftx snapshot --scope env --env-state-only --vars-file vars.txt state.json
driftx check --use-snapshot-scope --json state.json
```

快照还会检查默认变量。状态模式能发现变量被移除或变空，但两个不同的非空值会被视作同一种状态。快照可能包含键名和主机信息，请妥善保管。

## 从源码运行整套练习

用下面的脚本在临时目录复现任务。先把要用的工具及其依赖放在同一个可信目录。示例假定在仓库根目录运行，`./bin` 是这次要验证的安装目录，系统已有 Python 3 和 Git。

```sh
python scripts/tests/task-chains.py --bin ./bin --output checks.json
python scripts/tests/task-chains.py --bin ./bin --group D01 --group D06 --output selected.json
```

省略 `--group` 会运行六组，可重复指定组号。`--output` 可省略，指定时只创建新文件。脚本逐组显示结果，所有选中组都通过时返回 0，阻塞或失败返回 1。参数错误返回 2。报告只保留组号、执行阶段、工具名、退出码和固定说明，省略路径、摘要值、日志、变量、进程号与命令行。脚本使用系统临时目录，不加载业务配置，不安装工具。
