# 按任务找工具

## 刚安装，先试这三条

在终端里逐条执行。只要对应的程序已在 PATH 中，就不需要下载示例文件、启动服务或进入源码目录。

| 想确认什么 | 可以直接执行 | 看哪里 |
|---|---|---|
| 会找到哪份程序 | `whichx whichx` | [whichx](tools/whichx.md) 给出在搜索路径中找到的程序位置。Shell 别名和函数另查。 |
| 中文路径能否正确显示 | `pathx normalize 资料/临时/../说明.txt` | [pathx](tools/pathx.md) 去掉中间的临时目录，保留“资料”和“说明.txt”。分隔符依平台而定，不会创建文件。 |
| 能否看懂地址中的参数 | `urlx 'https://example.org/docs?q=hello&lang=zh'` | [urlx](tools/urlx.md) 分开显示地址各部分。此操作不会发起连接。请用 PowerShell 或 POSIX Shell 保留单引号。 |

遇到乱码或版本不符，先查[安装与排错](install.md)。各工具的短手册会说明输入如何准备、输出怎么看，末尾链接完整契约。

用命令的 `--version` 查看本机版本。想核对当前提交中 30 个工具各自的版本，可在仓库根目录运行 `python -B scripts/version-index.py --scope source`，详见[版本索引](../workflow/version-index.md)。更新内容见[变更记录](../../CHANGELOG.md)。

## 需要多个工具时

[六个可复现的跨工具练习](task-chains.md)覆盖提交前检查、构建产物、运行环境、磁盘增长、端口归属和部署配置。先用 `--version` 核对版本，旧安装可能不包含新增选项。

暂存后又改了文件？`gitrecent --staged --files-only --existing -0` 交给 Linex 的是路径，读到的是磁盘上的新内容。要核对索引中的字节，用 `gitrecent --staged-content` 指定单个文件，见[只检查准备提交的内容](task-chains.md#只检查准备提交的内容)。

## 从一条线索继续排查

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

### 从端口找到程序和父进程

```sh
ownx --diagnostics --json port 8080
pidofx --parent --diagnostics --json python
proctree --pid 1234 --ancestors
```

将端口换成你的本机端口。第二条使用第一条查到的名称，同名时对照 PID，再把第三条的数字换成相同 PID。如果读取状态为 unavailable，保留未知结论。进程可能在两次观察间结束，三条命令也不会停止进程。

## 检查中文管道

在 PowerShell 7 或 Bash 中运行下面这条命令。它只处理字符串，不会打开或创建文件。

```sh
pathx normalize 资料/临时/../说明.txt | logx --contains 说明 -
```

应能看到“资料”和“说明.txt”，中间的“临时”目录已经消去。开头两个短横线表示这段路径没有日志时间和级别。若上表中单独运行 `pathx` 时中文正常，经过管道后却看不到结果，先检查 Shell 的管道编码。末尾的 `-` 让 `logx` 从标准输入读取。

## 怎么读第一条结果

以下片段中的空格只用于分列。终端可能把同一行折成多行。需要在脚本里继续判断时，优先读取工具提供的 JSON 和进程退出码。

| 看到的内容 | 如何判断 |
|---|---|
| [diffline](tools/diffline.md) 的 `identical false`、`changed 1`、`first 2` | 两份文本不同，有一行修改，首处差异在第 2 行。此时返回 1 表示比较结果。 |
| [newerx](tools/newerx.md) 的 `newer first` | 第一个路径比第二个更新。相同或落在容差范围内会返回 1。 |
| [runx](tools/runx.md) 的 `exit 0`、`stdout 29`、`stderr 0` | 子命令成功，标准输出有 29 字节，标准错误为空。两个流的数字表示字节数。 |
| [logx](tools/logx.md) 的 `-  -  connection refused` | 匹配到这条日志，两个短横线分别表示没有解析出时间和级别。 |
| [headx](tools/headx.md) 的 `Kind: zip` 与 `Magic: 50 4b …` | 按文件头识别为 ZIP，后面列出起始字节。要知道包是否完整还需单独校验。 |
| [encx](tools/encx.md) 的 `Encoding: UTF-8`、`Newline: LF`、`BOM: -` | 文本识别为 UTF-8，使用 LF 换行，没有字节顺序标记。短文本的编码判断要结合来源。 |

遇到空输出，先看退出码。在 PowerShell 用 `$LASTEXITCODE`，在 Bash 用 `$?`，都要紧接着上一个命令查看。例如 [emptyx](tools/emptyx.md) 找不到空文件时也会成功。进程或文件占用查询还需留意标准错误里的权限限制。

## 从故障开始

- **装了新版却仍显示旧版本**。先用 [whichx](tools/whichx.md) 确认命中位置，再用 [envx](tools/envx.md) 查搜索目录顺序。若之前保存过基线，可用 [driftx](tools/driftx.md) 核对变化。
- **本机服务无法启动**。先用 [ownx](tools/ownx.md) 查监听进程，用 [proctree](tools/proctree.md) 追溯启动来源。服务启动后用 [portcheck](tools/portcheck.md) 检查端口能否连接。
- **构建失败但终端输出已滚走**。下次先用 [runx](tools/runx.md) 保存执行记录。对保存的文本输出用 [logx](tools/logx.md) 缩小范围，再查 [gitrecent](tools/gitrecent.md) 了解近期变动。时间接近只能提供排查线索。
- **两份看起来一样的文本哈希不同**。用 [encx](tools/encx.md) 核对编码和换行，用 [diffline](tools/diffline.md) 查发生变化的行，最后用 [hashx](tools/hashx.md) 比较原始内容。
- **帮助里的 `samples/fixtures` 路径不存在**。这是源码仓库里的样本。直接按手册换成本机的[日志](tools/logx.md)、[普通文件](tools/hashx.md)、[压缩包](tools/headx.md)、[一对有时间差的文件](tools/newerx.md)或[目录](tools/recentx.md)。

## 路径与文件

- [pathx](tools/pathx.md)：整理路径、切换路径形式或比较路径；多数命令只做词法处理。
- [whichx](tools/whichx.md)：知道命令文件在哪里、是否被另一份安装遮蔽。
- [sizex](tools/sizex.md)：统计文件或目录体积，找出占空间的大文件。
- [emptyx](tools/emptyx.md)：列出零字节文件和空目录，不删除。首次试用可先按参考文档“准备演示目录”建一个含空文件、空目录和 `build/` 的临时目录，再用 `emptyx --kind file .`、`emptyx --kind dir --exclude build .` 实际寻找空项。
- [recentx](tools/recentx.md)：找出按文件系统时间最近变化的文件。
- [newerx](tools/newerx.md)：判断第一个文件或目录是否比第二个更新。
- [hashx](tools/hashx.md)：用哈希比较内容、生成或核对清单、查找重复文件。
- [headx](tools/headx.md)：识别文件头类型，查看支持格式的结构摘要。
- [encx](tools/encx.md)：检查编码、BOM 与换行，或明确执行转换。
- [watchfile](tools/watchfile.md)：监视已有文件或目录的变化，可触发命令。

## 文本与配置

- [jsoncheck](tools/jsoncheck.md)：检查 JSON/JSONL 语法、读取节点或只读美化。
- [linex](tools/linex.md)：统计行数、超长行及文本指标。
- [diffline](tools/diffline.md)：比较两份文本的行级变化。
- [kvx](tools/kvx.md)：只读查看、取值或比较简单配置。
- [envx](tools/envx.md)：查询当前环境变量、配置值或 PATH 条目。
- [logx](tools/logx.md)：筛选、合并、跟随文本或 JSONL 日志事件。
- [urlx](tools/urlx.md)：分解与重建 URL、百分号编解码，不联网。

## 进程与网络

- [proctree](tools/proctree.md)：按父子关系查看当前进程快照。
- [pidofx](tools/pidofx.md)：按进程名查 PID 和可选进程信息。
- [ownx](tools/ownx.md)：查询谁占用端口、文件或其他支持的资源，只读。
- [portcheck](tools/portcheck.md)：探测明确指定的主机和端口是否可达。
- [dnsx](tools/dnsx.md)：查询 DNS 记录，按需比较解析结果。
- [waitx](tools/waitx.md)：等待文件、服务或进程条件成立。

## 执行与环境检查

- [runx](tools/runx.md)：运行一条命令并报告结果，可保存输出与记录。
- [timex](tools/timex.md)：对命令计时，做多轮统计。
- [retryx](tools/retryx.md)：对适合重复执行的命令按策略重试。
- [exitx](tools/exitx.md)：解释退出状态，或运行命令后解释结果。
- [driftx](tools/driftx.md)：保存选定环境快照、比较差异或检查偏移。

## Git 查询

- [gitrecent](tools/gitrecent.md)：汇总一段时间或修订范围内的提交、作者与文件变化。
- [gitwhy](tools/gitwhy.md)：查看某个路径或行是谁在哪个提交中改的。

## 几个容易混淆的选择

文件占多少空间用 sizex，文本有多少行用 linex，空文件或空目录用 emptyx。文件系统最近变化用 recentx，Git 提交活动用 gitrecent，某路径或行的归属用 gitwhy。

命令路径用 whichx；PowerShell 的别名与函数还应使用 `Get-Command` 检查。某个端口能否连接用 portcheck，端口或文件由谁占用用 ownx。URL 字符串处理用 urlx，实际网络探测另选 portcheck、dnsx 或 waitx。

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

## 从监听端口追到启动来源

下面的命令分别查询本机 TCP 端口和进程名。将 8080 和 python 换成实际端口和程序名，按已有线索任选一个入口。

```sh
ownx --diagnostics --json port 8080
pidofx --json --parent --diagnostics --paths python
```

[Ownx](tools/ownx.md) 的 `diagnostics.observation` 为 `not_observed` 表示这次没看到匹配项。`unknown` 表示无法确认。`limited` 为真时，已列出的结果可能不全。[Pidofx](tools/pidofx.md) 可用路径区分同名程序。`ppid_status` 为 `unavailable` 时，父进程号 0 只是占位值。

核对程序名和路径后，把 1234 换成目标进程自己的 PID，用 [Proctree](tools/proctree.md) 查看祖先和子树。

```sh
proctree --pid 1234 --ancestors --show path
```

这些查询只读，各自采集当前快照。进程可能已退出，PID 也可能已被重用。遇到 `io_error` 时应重新查询，不能据此判定目标不存在。

## 一个无需联网的例子

以下 PowerShell 7 示例已在 Windows x64 实跑，只解析字符串：

```powershell
urlx 'https://example.com/docs?q=hello#intro'
```

它会拆出 URL 各部分，不连接示例域名。其他首次运行示例见[使用入口](README.md#第一次运行)。

encx 的转换、driftx 的快照保存会写文件；runx、timex、retryx 和带执行选项的 waitx/watchfile 会执行你指定的命令。使用前按各自帮助确认目标、输出位置及命令能否重复执行。

`treex` 是单独维护的项目，不属于这 30 个工具；若已安装，可用 whichx 查询它的命令路径。
