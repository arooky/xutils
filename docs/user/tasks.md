# 按任务找工具

按手上的线索选择任务。点表格第一列的问题，打开对应手册，查看需要准备的文件、输出示例和常见问题。还没安装时，先看[安装指南](install.md)。

[路径与文件](#路径与文件) · [文本与配置](#文本与配置) · [进程与网络](#进程与网络) · [执行与环境检查](#执行与环境检查) · [Git 查询](#git-查询)

[读懂结果和退出码](#怎么读第一条结果) · [传递文件清单](#把文件清单交给另一个命令) · [检查中文管道](#检查中文管道) · [六个跨工具练习](task-chains.md)

## 刚安装，先试这三条

按已安装的工具任选一条。在 PowerShell 或 Bash 中运行，无需准备文件。

| 想确认什么 | 试一试 | 怎么看结果 |
| --- | --- | --- |
| [终端能找到刚安装的程序吗](tools/whichx.md) | `whichx whichx` | 显示按 PATH 找到的程序路径。PowerShell 还可能优先使用别名或函数 |
| [中文路径能正常显示吗](tools/pathx.md) | `pathx normalize 资料/临时/../说明.txt` | 得到 `资料/说明.txt`，不会创建文件 |
| [网址里带了哪些参数](tools/urlx.md) | `urlx 'https://example.org/docs?q=hello&lang=zh'` | 在 `query` 下看到 `q` 和 `lang`。只解析文字，不访问网页 |

## 路径与文件

| 想做什么 | 从这里开始 | 你会看到什么 |
| --- | --- | --- |
| [找到刚才保存的文件](tools/recentx.md) | `recentx --type file --top 5 .` | 最近修改的五个文件，时间在前，路径在后 |
| [找到占空间最大的文件](tools/sizex.md) | `sizex --top-files 3 .` | 目录总量和最大的三个文件。看实际分配空间可加 `--allocated` |
| [列出空文件](tools/emptyx.md) | `emptyx --kind file .` | 零字节文件。找空目录时把 `file` 换成 `dir` |
| [判断是否需要重新生成产物](tools/newerx.md) | `newerx input.txt output.txt` | 输入文件更新时返回 0。只比较时间 |
| [等待下一次保存](tools/watchfile.md) | `watchfile . --once --timeout 8s` | 第一批变化。可在另一个终端修改文件 |
| [整理包含 `..` 的路径](tools/pathx.md) | `pathx normalize draft/../report.csv` | 处理后的路径字符串。要确认文件实际指向哪里，用 `resolve` |
| [核对下载文件与副本](tools/hashx.md) | `hashx compare before.txt copy.txt` | 内容相同时显示 `equal`。验证下载来源还需可信的摘要 |
| [判断扩展名是否可信](tools/headx.md) | `headx demo.zip` | 根据文件头识别的格式和起始字节 |

## 文本与配置

| 想做什么 | 从这里开始 | 你会看到什么 |
| --- | --- | --- |
| [两份文件看起来一样，摘要却不同](tools/encx.md) | `encx notes.txt` | 编码、字节顺序标记和换行形式 |
| [查第一处改动](tools/diffline.md) | `diffline before.txt after.txt` | 变化行数和首处差异 |
| [查行数和最长行](tools/linex.md) | `linex notes.txt` | 总行数、空行数和最大行长 |
| [从日志中找失败请求](tools/logx.md) | `logx --contains refused app.log` | 匹配的日志。还可按服务统计或持续跟踪 |
| [检查 JSON 配置里的字段](tools/jsoncheck.md) | `jsoncheck --get /name config.json` | 指定位置的 JSON 值。校验整份文件可省略 `--get /name` |
| [检查配置文件中有哪些键](tools/kvx.md) | `kvx inspect app.env` | 键名、数量和重复项。部署前可按模板检查 |

## 进程与网络

| 手上的线索 | 从这里开始 | 下一步 |
| --- | --- | --- |
| [端口被占用](tools/ownx.md) | `ownx 8080` | 查监听者的 PID 和名称 |
| [已知进程名](tools/pidofx.md) | `pidofx --paths python` | 核对同名程序的 PID 和路径 |
| [已知进程号](tools/proctree.md) | `proctree --pid 1234 --ancestors` | 沿父进程查启动来源。把 1234 换成实际 PID |
| [服务是否能连通](tools/portcheck.md) | `portcheck 127.0.0.1:8080` | 检查自己服务的 TCP 连接和耗时 |
| [域名解析到哪里](tools/dnsx.md) | `dnsx localhost` | 查看系统解析结果。可指定 DNS 服务器进一步核对 |
| [链接中的参数或转义字符](tools/urlx.md) | `urlx 'https://example.org/docs?q=hello'` | 在本机查看主机、路径和查询参数 |

查不到监听者时，先看权限提示和 `--diagnostics`。同一 PID 可能被重用，继续排查前请重新核对名称和路径。详见[从端口追溯启动来源](task-chains.md#核对本机监听)。

## 执行与环境检查

| 想做什么 | 从这里开始 | 怎么选 |
| --- | --- | --- |
| [刚升级却仍在运行旧程序](tools/whichx.md) | `whichx -a git` | 按查找顺序核对所有候选路径 |
| [检查进程是否继承了变量](tools/envx.md) | `envx --check PATH` | 只看是否设置或为空，避免输出变量原值 |
| [核对两个环境的差异](tools/driftx.md) | `driftx check --scope path paths.json` | 先按手册保存一份 PATH 快照，稍后与当前环境对照 |
| [保留一次运行的输出](tools/runx.md) | `runx --out run-demo -- git --version` | 将报告和两路输出写入新目录。使用不含敏感参数的命令 |
| [量一次运行需要多久](tools/timex.md) | `timex -- git --version` | 查看耗时和退出码。预热也会执行程序 |
| [等文件出现后继续](tools/waitx.md) | `waitx --timeout 2s file ready.txt` | 条件满足立即返回，超时返回 124 |
| [让偶发失败的操作再试一次](tools/retryx.md) | `retryx --max-attempts 2 -- git --version` | 首次成功即停。只重试可安全重复的操作 |
| [解释退出码](tools/exitx.md) | `exitx 124` | 查看常见含义，最终以原程序的约定为准 |

## Git 查询

在有提交记录的仓库根目录运行。下面以已跟踪的 `README.md` 为例。

| 想知道什么 | 从这里开始 | 怎么看结果 |
| --- | --- | --- |
| [最近提交了什么](tools/gitrecent.md) | `gitrecent --limit 5` | 先看提交、作者和文件数量，再读最近五条记录 |
| [哪些提交改过这份文件](tools/gitrecent.md) | `gitrecent --limit 5 -- README.md` | 只看涉及这份文件的最近五条记录。文件名要放在 `--` 后面 |
| [谁最后改了第一行](tools/gitwhy.md) | `gitwhy --revision HEAD --line 1 README.md` | 查看作者和提交说明。行号以 `HEAD` 中的文件为准 |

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

- [六个跨工具练习](task-chains.md)涵盖提交前检查、构建产物、环境变化、磁盘清理、端口归属和部署配置。
- 用 `--version` 查看本机版本。升级前查[变更记录](../../CHANGELOG.md)和[安装与更新](install.md)。

### 查看这次运行里哪个服务最常出现

先在新的私有目录用 `runx --out record -- 你的命令` 保存记录。示例要求标准输出每行是一个 JSON 对象，`msg` 和 `service` 都是字符串。记录和导出的日志可能包含敏感内容。下面用 Bash 将原始字节保存到新文件，每一步成功才运行下一步。

```sh
runx output record --stream stdout --raw > run.jsonl &&
  jsoncheck --input-format jsonl --quality --duplicate-keys --assert string:/service --assert string:/msg run.jsonl &&
  logx --input-format jsonl --stats --group-by service --top 5 --json run.jsonl
```

在 `result.stats.by_field` 中按出现次数查看 `groups`，`omitted` 是未展示的命中条数。字段检查通过后，Logx 仍可能因时间格式或级别类型错误返回 3。若日志还含数字 `status`，可以[按服务和状态码统计次数](task-chains.md#确认日志质量后再统计)，或[比较各服务的 503 占比](task-chains.md#各服务的请求中有多少返回-503)。

### 区分模板缺项、环境未设置和运行环境变化

假设模板和实际文件中都应有 XR_CONFIG，进程也应设置该变量。在私有新目录准备只含一行 `XR_CONFIG` 的 vars.txt。下列命令不会把配置文件载入进程。

```sh
kvx check --template template.env target.env --non-empty
envx --check --non-empty XR_CONFIG
driftx snapshot --scope env --env-state-only --vars-file vars.txt state.json
driftx check --use-snapshot-scope state.json
```

前两条分别检查文件与进程。最后一条可在稍后执行。状态快照还会核对默认变量，忽略非空值之间的变化。文件名和变量名仍可见。
