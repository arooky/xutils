# 30 款工具的帮助首例与使用前提

按[根帮助首例清单](../../scripts/tests/daily-help.json)逐项核对本轮帮助源码和[用户手册](../user/tools/)。下表保留命令里的文件名，最后一栏指出手册换用的素材或操作。工具名链接到各自手册。默认在可读的练习目录操作，工具可从当前终端启动。使用示例数据，避免将真实路径、配置和程序输出写进共享日志。

这份核对记录说明怎样准备输入、怎样理解结果。它只依据源码与文档。首例在帮助中的位置由[帮助检查脚本](../../scripts/tests/daily-help.py)核对，执行实物时另用 `python -B scripts/tests/daily-examples.py --bin ./bin --output daily.json`。使用全新结果路径，保留 8080 端口和可写临时目录。报告只保存摘要，阻塞和失败分开记录。组合用法见[六组任务](../user/task-chains.md)。

## 文件、路径和目录

| 手册 | 帮助首例 | 任务与前提 | 手册对照 |
|---|---|---|---|
| [diffline](../user/tools/diffline.md) | `diffline before.txt before.txt` | 用同一个稳定、可读的文本文件验证相同，返回 0 | 改动 `after.txt` 的一行后与原文件比较，有差异返回 1 |
| [emptyx](../user/tools/emptyx.md) | `emptyx --kind file .` | 在当前目录树找零字节文件，可准备一个空文件 | 同例。没有命中也可成功 |
| [encx](../user/tools/encx.md) | `encx README.txt` | 准备一份 UTF-8 文本，只读检查编码、BOM 和换行 | 以 `notes.txt` 示范，再增加预期编码检查 |
| [hashx](../user/tools/hashx.md) | `hashx before.txt` | 准备可读文件，计算默认 SHA-256 | 同例。副本 `copy.txt` 用于下一步比较 |
| [headx](../user/tools/headx.md) | `headx demo.zip` | 准备含文件条目的 ZIP，按内容识别类型 | 同例。列条目另加 `--entries` |
| [linex](../user/tools/linex.md) | `linex notes.txt` | 写两行长短不同的文本，查看行数与最长行 | 同例，随后可看行长分布 |
| [newerx](../user/tools/newerx.md) | `newerx source.txt build.txt` | 比较修改时间。先写构建结果，隔几秒写源文件，第一个更新时返回 0 | 改用 `input.txt output.txt`，保持源文件在前 |
| [pathx](../user/tools/pathx.md) | `pathx normalize "./src/../src/main.cpp"` | 整理路径字符串，文件可不存在 | 换成中文目录名，仍消解 `..` |
| [recentx](../user/tools/recentx.md) | `recentx --top 5 .` | 在练习目录树按修改时间列出至多五个文件 | 同例，随后可按时段筛选 |
| [sizex](../user/tools/sizex.md) | `sizex .` | 在含若干已知大小文件的目录里查看总量 | 从父目录指定 `demo`，换了扫描根 |
| [watchfile](../user/tools/watchfile.md) | `watchfile watchfile-demo --once --timeout 8s` | 预建该目录，启动监听后在另一终端于 8 秒内保存文件，观察一次变更 | 手册目录名为 `demo`，也要配合第二个终端 |

## 配置、日志和地址

| 手册 | 帮助首例 | 任务与前提 | 手册对照 |
|---|---|---|---|
| [driftx](../user/tools/driftx.md) | `driftx snapshot --scope path env.json` | 在私有空目录保存 PATH。已有同名文件会被替换，结果可能含个人目录名 | 示例改存 `paths.json`，检查时沿用 `--scope path` |
| [envx](../user/tools/envx.md) | `envx PATH` | 查询当前进程的 PATH，会显示原值 | 同例。仅检查是否设置时可用 `--check` |
| [jsoncheck](../user/tools/jsoncheck.md) | `jsoncheck config.json` | 将 `{"name":"demo","items":[1,2]}` 存为 UTF-8，验证一份文档 | 同例。读取字段和断言另选相应选项 |
| [kvx](../user/tools/kvx.md) | `kvx inspect app.env` | 用 `DB_HOST=localhost` 准备配置，查看文件结构 | 手册先取主机名，再在“核对文件结构”使用此例 |
| [logx](../user/tools/logx.md) | `echo "connection refused" \| logx --contains refused -` | 把一行模拟日志送入标准输入，筛选含 refused 的消息 | 同例。没有命中也成功 |
| [urlx](../user/tools/urlx.md) | `urlx "https://user@example.com:8443/api?a=1#result"` | 本地拆分网址，保留双引号以便整串传入 | 同例。不会访问目标地址 |

## Git 与命令执行

| 手册 | 帮助首例 | 任务与前提 | 手册对照 |
|---|---|---|---|
| [exitx](../user/tools/exitx.md) | `exitx 127` | 解释给定数字的常见含义，解释成功返回 0 | 同例。确定实际原因还需查产生它的程序 |
| [gitrecent](../user/tools/gitrecent.md) | `gitrecent` | 安装 Git，在已有提交的仓库内看最近提交摘要，默认最多十条 | 手册显式限制为五条。随后按路径筛选才需要跟踪 README.md |
| [gitwhy](../user/tools/gitwhy.md) | `gitwhy README.md` | 安装 Git，在仓库根目录查询已提交的 README.md 最近修改者 | 同例。随后追溯首行时需有内容 |
| [retryx](../user/tools/retryx.md) | `retryx -- hostname` | 确保可启动 hostname。失败可能重试，替换时只选可安全重复的命令 | 同例。输出可能含主机名 |
| [runx](../user/tools/runx.md) | `runx -- runx --version` | 确保子进程也能在 PATH 找到 runx，运行版本查询并看报告 | 手册改跑 Git 并用 `--out run-demo` 保存记录，需 Git 和新的输出目录 |
| [timex](../user/tools/timex.md) | `timex -- git --version` | 确保 Git 可执行，测量一次版本查询 | 同例。预热和多轮另设选项 |
| [whichx](../user/tools/whichx.md) | `whichx git` | 查询当前 PATH 的 Git 候选，未命中返回 1 | 改查 whichx 自身，也需将目标工具加入可搜索路径才能命中 |

## 系统状态、网络和等待

| 手册 | 帮助首例 | 任务与前提 | 手册对照 |
|---|---|---|---|
| [dnsx](../user/tools/dnsx.md) | `dnsx localhost` | 用系统解析器查询本机地址，结果和是否访问 DNS 取决于本机设置 | 同例。后续指定服务器的示例还需自行准备服务 |
| [ownx](../user/tools/ownx.md) | `ownx 8080` | 只读查询本机 TCP 监听者。为观察命中，可选择自己已启动的服务端口 | 同例。权限会限制可见范围 |
| [pidofx](../user/tools/pidofx.md) | `pidofx pidofx` | 按名称查询程序自身，进程须在可见范围内 | 同例。一个名字可能命中多个 PID |
| [portcheck](../user/tools/portcheck.md) | `portcheck 127.0.0.1:8080` | 向自己的回环 TCP 服务建立连接，先确认端口已监听 | 同例。连通只表明 TCP 连接成功 |
| [proctree](../user/tools/proctree.md) | `proctree --name proctree` | 选择可见的自身进程，查看进程树 | 同例，追溯父进程另加 `--ancestors` |
| [waitx](../user/tools/waitx.md) | `waitx --once file .` | 只检查当前目录是否存在，条件不满足返回 1 | 同例。持续等待另设时限 |

## Git 路径处理的复用边界

按[规范 §5](../conventions.md#5-目录与项目组织按技术栈项目)，底层代码须在三个工具中出现，且会因相同原因一起变化，才评估提取公共库。当前只有 Gitrecent 和 Gitwhy 同时处理这些 Git 路径协议。保留各自实现，复用相同的输入样本与预期。

- **工作树根路径**。[Gitrecent](../../xutils-dotnet/src/Gitrecent/Cli/GitProcess.cs) 和 [Gitwhy](../../xutils-dotnet/src/Gitwhy/Cli/GitProcess.cs) 的 `TopLevelPath` 都处理 `rev-parse --show-toplevel`。只去掉末尾一个 LF，Windows 也接受 CRLF。根目录名尾部空白和 Unix 名字自身的 CR、LF 必须保留。通用的字符串去空白操作会损坏这些名字。
- **带引号的 Git 路径**。[提交日志](../../xutils-dotnet/src/Gitrecent/Core/GitLogParser.cs)和[区间归属](../../xutils-dotnet/src/Gitwhy/Core/GitBlameParser.cs)的 `UnquoteGitPath` 分别接收路径行和 `filename` 字段。可共用引号、反斜杠、制表符、换行及八进制 UTF-8 的对照数据。提交边界与归属字段解析仍由各工具负责。
- **按 NUL 分隔的清单**。Gitrecent 的[文件输出](../../xutils-dotnet/src/Gitrecent/Cli/)（`FileList.cs`）按触及次数和路径排序后按需改写为调用目录可用的名称，行模式拒绝含 CR 或 LF 的路径。Gitwhy 的[关联路径解析](../../xutils-dotnet/src/Gitwhy/Core/)（`GitFileParser.cs`）读取单次提交的 `diff-tree --name-only -z` 原始路径，按仓库相对名称去重排序，不能再次按引号规则解码。两者可比较同一临时提交内的名字与字节，排序和相对目录应各自断言。

[固定种子变异脚本](../../scripts/tests/structured-fuzz.py)在临时仓库中核对过滤路径、NUL 清单、归属提交和关联路径。特殊工作树根、损坏输入及区间归属等边界仍查各产品专项，不能由随机样本推断覆盖。
