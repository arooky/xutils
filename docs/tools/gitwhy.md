# gitwhy — 解释一个路径最近一次是谁改的

> 版本：v0.9.1 · 技术栈：C#/.NET · 修订：2026-12-29。

> 遵循 [docs/conventions.md](../conventions.md) 全局契约

## v0.9.1 提交和归属字段的显示

在含 ESC 的提交上，`git log -1 --format=%an%x00%s` 和 `git blame --line-porcelain` 会把控制字符保留在元数据里。直接拼入摘要可让终端改色。`gitwhy README.md`、历史列表、行归属表和两端比较在排版时转义作者、邮箱、标题和路径，stderr 同样处理输入和 Git 错误。反斜杠显示为 `\\`，换行、回车、制表符和 ESC 分别显示为 `\n`、`\r`、`\t`、`\x1b`，双向控制符用 Unicode 转义。

`--show-files` 的特殊路径仍按 JSON 字符串引用，单独含双向控制符的路径也要引用。无历史仍返回 4。显示转义不进入路径查询、行归属比较或 JSON 字段，源码正文仍不输出。

## v0.9.0 区分工作树与提交行号

查询已保存文件的一行时，`--line N` 默认跟随 [Git blame 的行号选择](https://github.com/git/git/blob/master/Documentation/git-blame.adoc)，使用工作树。摘要标出 `revision   工作树`。仅当这次单行归属返回全零对象号时，报 `no_history` / 4，说明本行尚未提交、可加 `--revision HEAD` 查提交以及行号可能改变。不能把没有提交的仓库、未跟踪路径或越界行都判为未提交编辑。诊断不拼接文件正文，也不将任意文件名插入命令。

`--lines N:N` 仍默认先固定 HEAD 的提交号，再从快照读取同一行号。插入首行后，原首行在工作树中变为第二行，在 HEAD 中仍为第一行。两种查询都显式指定同一提交才能稳定对照。`--line N --history` 采用 `git log -L`，行号来自指定提交或默认 HEAD。保留静默输出、JSON 字段与按坐标比较的语义。

## v0.8.2 响应文件路径与展开限制

Unix 由系统按原路径顺序打开 `@jump/../args.rsp`。链接目录与 `..` 不能提前相消，普通文件后接 `/../` 也不会退回同名文件。Windows 沿用系统完整路径规则。只在一次解析内按区分大小写的路径缓存成功读取的内容。Unix 合并中间的 `.` 和重复分隔符，保留 `..`，不同链接拼写可能分别读取。嵌套路径仍相对进程工作目录，保留 System.CommandLine 逐行分词、引号、整行注释和 BOM 识别。

每次调用最多累计读取和展开 8 MiB 文件字节、65,536 个文件内分词、4,096 次响应文件引用。字节包括 BOM 和注释，分词包括嵌套的 `@文件`。顶层、空文件和缓存命中都按次计入引用，重复展开也重计相应字节和分词。三项分别限制长行、密集短参数和空文件反复引用，仍允许两次引用同一条 1,500 层的普通短路径链。超限按用法错误返回 2。`--` 后的文件名即使以 `@` 开头，也不会被当作另一份响应文件。

## v0.8.1 按字面路径查找提交

全部查询按相对仓库根的字面路径调用 Git。以 `file[1].txt` 和 `file1.txt` 分别提交的仓库为例，`gitwhy --json 'file[1].txt'` 的 `result.sha` 应与 `git --literal-pathspecs log -1 --format=%H -- 'file[1].txt'` 一致。只传 `--` 可以分隔选项与路径，Git 仍可能把方括号解释为模式，所以查询同时传入 `--literal-pathspecs`。该规则适用于普通、历史、跟随改名、单行、区间、指定修订和比较查询。已删除路径仍能查到删除提交，从未出现过的路径返回 `no_history`（4）。

Windows 下反斜杠表示路径分隔符。Unix 下 `x\y` 和 `x/y` 分属不同路径，星号和开头的 `:(glob)` 等也按文件名原文处理。命令行使用单引号保护文件名，防止 shell 在启动程序前展开通配符。

## v0.8.0 比较两个快照中同一行号的归属

`gitwhy --compare HEAD~1 --lines 1:2 README.md` 按行号查看上一提交和当前 HEAD 的归属变化。基准由 `--compare REV` 指定，目标由 `--revision REV` 指定，省略目标取 HEAD。两端解析为完整提交号，在各自的树中核对同一字面路径，无须检出文件。原有单次查询、区间严格越界错误、未提交内容规则与字段保持。

- `--compare` 必须配合 `--lines START:END`，仍限一基正整数、闭区间最多 10000 行。与 `--line`、`--history`、`--follow`、`--show-files`、`--stat` 或独立工件混用按 usage/2 拒绝。可用 `--` 传字面路径。修订非法为 invalid_revision/3，区间非法为 invalid_lines/3。
- 对照本机 Git 的 `blame --line-porcelain -L START,END`。超出文件尾时 Git 可只返回部分行，起点越界时会报告实际行数。比较允许一侧缺文件或缺行，记录空值。两侧均无此路径为 no_history/4，任一侧是目录、链接或子模块为 invalid_path/3。对可能截短的结果核实首个缺失行已越界。出现跳行、无效归属或协议损坏按 git_failed/1 失败。每次区间查询沿用 30 秒和两流合计 64 MiB 预算，超时 timeout/124，超限 output_limit/3。无部分报告。
- 成功时 `result` 包含 `path`、`repo`、完整提交号 `from_revision` 与 `to_revision`、`start_line`、`end_line`、是否存在普通文件 `before_exists` 与 `after_exists`、固定 `alignment="line_number"`、`changes` 数组。每个请求行号恰有一项，含 `line`、`status`、`before`、`after`。两侧各为原区间的 `lines[]` 归属记录，缺失为 null。完整归属提交号、原始路径和原始行号都相同时为 `unchanged`，否则为 `changed`。只有基准或只有目标有此行分别为 `before_only` 或 `after_only`，两侧均无此行为 `missing`。成功比较均退出 0。结果不含源码正文。
- 文本展示快照、路径、两侧归属和中文状态。`-v` 展开完整提交号、邮箱和时间，`-q` 每行以制表符分隔行号、状态码、两侧短提交号，缺失写 `-`。从 `original_path`、`original_line` 和 `sha` 可继续追溯历史位置。仅比较固定行号，不做内容对齐，插入会导致后续行错位。两个端点不自动跟随改名，但各自 blame 仍可能报告旧路径。浅克隆只能解释本地可见历史。验收覆盖改动、插入、删除、缺文件、空文件、反向、工作区隔离、错误与旧区间兼容。

## v0.7.0 查同次提交修改的路径

- `gitwhy README.md --show-files` 查询文件最后一次修改的提交，`gitwhy --line 1 README.md --show-files` 查询首行归属的提交。目录仍按原单路径查询取最近一次变更。可搭配 `--revision` 查看历史快照的归属，允许原合法组合的 `--follow`、`--stat` 和详细显示。关联对象始终是 `result.sha`，可能早于 `result.revision`。沿用原有工作区单行语义，未提交行仍为 no_history/4。没有归属时不执行关联查询。
- `--history`（含只取一次）和 `--lines`（含单行区间）属于多记录模式，与 `--show-files` 互斥。非 JSON 的 quiet 只允许短提交号，与该选项互斥。以上冲突及与离线工件混用均在查询前按 usage/2 拒绝。JSON 与 quiet 共用仍以 JSON 为准。
- 在同一工作树对确认的完整提交 OID 额外执行一次只读 `git diff-tree --root --diff-merges=first-parent --no-commit-id -r --no-renames --name-only -z <OID> --`，禁用颜色、外部 diff 和文本转换。不传查询路径，不检出快照，不按磁盘现状过滤。根提交对空树，合并提交对第一父提交；只报告该比较中发生变化的仓库相对路径，包括增删、改名两端和 Git 链接等路径。既有行数统计仍按原查询路径。空变更列表为 `[]`，指定空提交作快照时仍追溯实际修改该路径的提交。
- 成功 JSON 仅启用此项时追加 `result.files`（字符串数组，例如 `["README.md","src/app.cs"]`）。路径保留 Git 的 `/`、大小写、前后空白和控制字符，按 Ordinal 去重、排序。人类轨追加 `files` 计数和缩进的逐条路径；需要转义的路径用 JSON 字符串显示。不输出文件内容，不按扩展名或目录聚合。没有该选项时不新增字段或查询。
- 关联查询沿用 Git 子进程收容与严格 UTF-8。合计 stdout 和 stderr 最多 64 MiB，路径记录最多 10000 条，每次 Git 30 秒。超限 output_limit/3，超时 timeout/124，损坏字节、无效 OID 或 NUL 记录 git_failed/1，不输出部分成功报告。
- 工作树根只剥离 `rev-parse --show-toplevel` 的一个 LF，Windows 兼容 CRLF，Unix 保留路径自身的 CR、LF、空格。核对 Gitrecent 后仅两个工具需要该处理，不满足规范 §5 三工具提取条件，保留局部函数和等价测试。两产品的进程限制与错误分类继续独立。

## v0.6.2 日常帮助

先展示追溯文件和指定行的命令，说明仓库与提交要求。前 15 行提供首条实际调用，完整参数继续可查。原有命令、数据输出和退出码不变。

## v0.6 批准范围

保持单路径最后变更、follow、line/history、revision/lines和既有JSON字段/退出码；新增独立 `--completion <bash|zsh|pwsh>` 与 `--man`，禁止与路径、查询或JSON选项混用，不查询Git、不读取业务输入。仅quiet/verbose/no-color等展示选项可伴随工件；不改变历史查询模型。全部根帮助例子实跑，帮助只列任务所需说明，完整错误/字段契约留本设计与man。

入口显式区分Main argv与根标识，`--`后路径逐字保留；保留 `--history [n]` 默认10及数字消费规则。响应文件保留官方分词/整行注释/BOM/嵌套相对cwd，显式栈检测循环，普通文件同句柄确认，FIFO等非普通输入有界拒绝，解析失败2。帮助/版本不启动Git。

标准流使用既有XUtils.Cli按句柄路由：真实Windows控制台Unicode输出、管道/文件无BOM UTF8；不读取stdin、不更改宿主输入代码页。IO断管为1，诊断尽力写stderr；真实屏幕与精确非BMP管道字节分开验收。

Git进程退出及stdout/stderr排空共用原30秒期限；两路严格UTF8，非法字节作为git_failed/1，不默默替换。保持仅lines模式64MiB合计预算，超限output_limit/3。进程关闭stdin并禁止交互，使用命令级配置排除签名/分页/外部diff影响；只清本次登记的Git树，系统CtrlC退出类别保持，不承诺脱离daemon生命周期。空仓与坏引用须区分，坏引用不伪装无历史。

不新增Git写操作、仓库摘要、历史编辑、全文件blame或新平台承诺。必需Windows/Linux本机AOT、完整.NET Release、严格指定产物smoke、帮助与两任务、真CP936/65001路由/保护、子进程边界及三shell/man；macOS/ARM未实跑不标通过。

## v0.6.1 兼容补丁

普通文件重定向及双流合写保留实际写入顺序。

## 1. 一句话定位

gitwhy 解释**一个路径最近一次**是谁在哪个提交里改的（commit / author / date / message，可选 +/- 行数）；加上 **`--line <N>`** 时改为对该文件**第 N 行**做只读 blame；加上 **`--history [<n>]`** 时改为列出该路径（或该行）最近 n 次提交；加上 **`--lines START:END`** 时改为查询**某一个历史快照**里该闭区间每一行的归属。**只读，spawn 本机 git，不是 gitk，不做任何写操作**。

核心边界（防止功能膨胀）：

- 缺省只回答「这个路径最后一次变更」；`--line` 只回答「这一行最后一次是谁改的」。`--history` 只对该**单路径**列出最近 n 次提交，不是仓库摘要。
- 恰好一个路径参数；平坦式；Git 是 I/O，测试必须在临时真实仓库上 spawn git。
- 不捆绑 git、不引 LibGit2Sharp。
- v0.2 只增加可选 `--follow`；缺省不加，与 v0.1 兼容。
- v0.3 只增加可选 `--line <N>`；缺省不加，与 v0.2 兼容。
- v0.4 只增加可选 `--history [<n>]`；缺省不加，与 v0.3 兼容。
- v0.5 增加 `--revision` 与 `--lines START:END`。不传这两个 flag 时，旧命令（含旧 `--line` 的工作区语义）与旧 JSON 字段保持不变。

### 1.1 与 gitrecent 的分界

| | gitwhy | gitrecent |
|--|--------|-----------|
| 动作 | 盯**单个路径**的最后一次变更（可选按行 blame；可选该路径最近 n 次） | 扫仓库**近期摘要**（提交/作者/文件排行） |
| 输入 | 必需 `<path>` | 可选 `[repo]`（默认 cwd） |
| 输出 | 缺省一条提交；`--history` 时该路径的 `commits[]` | 多条提交 + 作者计数 + 文件触及 |
| 无历史 | 退出码 **4**（`no_history`） | 空列表仍成功（退出码 0） |

脚本里「这个文件最后是谁动的 / 这一行是谁改的 / 这个文件最近几次谁动的」用 gitwhy；「仓库最近动过什么」用 gitrecent。不复制 gitrecent 的作者汇总、heatmap、整仓 `--limit` / `--days` / `--author` / `--since` / `--first-parent`。**不改 gitrecent。**

### 1.2 对标与取舍

| 工具 | 核心能力 | gitwhy 采纳 | gitwhy 不采纳 |
|------|----------|-------------|---------------|
| `git log -1 -- path` | 路径最后一次提交 | 默认动作；pretty + numstat | 自定义 pretty 模板、pager |
| `git log --follow` | 跨重命名追踪 | v0.2 `--follow` → `git log --follow -1`（`--history` 时改为 `-n`） | 自定义 pretty |
| `git blame -L` | 按行归责 | v0.3 `--line <N>` → `git blame -L N,N --porcelain`；v0.5 `--lines START:END` → 一次 `git blame --line-porcelain -L START,END <OID>` | 整文件 blame、`-C`/`-M`、源码行回显 |
| `git rev-parse --verify <rev>^{commit}` | 把修订固定成提交 OID | v0.5 `--revision` / `--lines` 默认 HEAD | 范围修订、`--all`、写操作 |
| `git log -n -- path` | 路径最近 n 次 | v0.4 `--history [<n>]` | 整仓 log、作者排行 |
| `git log -L n,n:file` | 一行的变更历史 | v0.4 `--history` + `--line` | patch 回显、`-L` 与 `--follow` 同用（git 做不到） |
| gitk | 交互浏览 | 无 | TUI |

入口形态（conventions §1.1）：只有一个核心动作——「解释路径（或其中一行、或历史快照中的一个行区间）的归属」，故 **平坦式**（无子命令）。`<path>` 是名词参数；`--stat` / `--follow` / `--line` / `--history` / `--revision` / `--lines` 是修饰。

## 2. 命令面

```
gitwhy [options] <path>
```

平坦设计下 JSON `command` 字段恒等于工具名 `gitwhy`。

| 位置参数 | 约束 |
|----------|------|
| `<path>` | 必需；恰好一个字面路径（文件或目录；`--line` 时必须是文件） |
| 空字符串 / 仅空白 | 输入无效（退出码 **3**），不发起查询 |

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 单路径 `git log -1`：sha / 作者 / 日期 / subject；`--stat` 显示 +/-；双轨输出 | 最小可用集；标签 `gitwhy-v0.1.0` |
| v0.2（已发布） | `--follow`：跨重命名追踪该路径最后一次变更（spawn `git log --follow -1`） | 缺省不加 `--follow`，与 v0.1 兼容；标签 `gitwhy-v0.2.0` |
| v0.3（已发布） | `--line <N>`：对该文件第 N 行做只读 blame（spawn `git blame -L N,N --porcelain`） | 缺省不加 `--line`，与 v0.2 兼容；标签 `gitwhy-v0.3.0`（本版不覆盖） |
| v0.4（已发布） | `--history [<n>]`：对该路径列出最近 n 次提交（缺省 n=10）；可与 `--follow` 同用；与 `--line` 同用时为该行的 `git log -L` 历史 | 缺省不加 `--history`，与 v0.3 兼容；标签 `gitwhy-v0.4.0`（本版不覆盖） |
| v0.4.1（已发布） | `--` 之后的路径不再被当成未知选项 | 不新增 flag；标签 `gitwhy-v0.4.1`（本版不覆盖） |
| v0.4.2（已发布） | `git log` / `git blame` 显式覆盖 `i18n.logOutputEncoding=utf-8`。仓库把 log 输出改成非 UTF-8 时，作者与主题不再被按 UTF-8 解码成 U+FFFD | 不新增 flag；标签 `gitwhy-v0.4.2`（本版不覆盖） |
| v0.5.0（已发布） | `--revision REV`：把现有最后变更、`--history`、`--line` 固定到该提交。`--lines START:END`：查询目标快照中闭区间每一行的归属。`--lines` 默认固定 `HEAD`，可与 `--revision` 同用 | 与 `--line` / `--history` / `--follow` 互斥；不读未提交内容；envelope 与 `-V` 为 `0.5.0` |
| **v0.5.1（历史版本）** | Windows CP936 等控制台环境下，stdout/stderr 均显式写无 BOM UTF-8；Unicode 作者、主题、路径、帮助与错误保持完整 | 不改 stdin、控制台代码页、CLI/JSON 字段、退出码及查询语义；旧标签不动，版本为 0.5.1 |
| **v0.6.0（已发布）** | 按句柄路由真实控制台与 UTF-8 重定向；独立 completion/man、参数与响应文件边界、Git 总超时和严格 UTF-8 | 不改变既有查询、JSON 字段及退出码；范围与验收见本文“v0.6 批准范围” |
| 更后 | gitk / TUI、写操作、裸仓、作者汇总、整文件 blame | 明确非目标，见 §6 |

v0.4 兼容：不传 `--history` 时，spawn 仍为 `git log -1` 或 `git blame`（可加 `--follow` / `--line`）；人类轨布局与 v0.3 相同。`--json` 的 `version` 在 v0.4 升为 `0.4.0`，并**追加**默认字段 `history=null`、`commits=null`。`follow` / `line` 字段含义不变。顶层 `sha` / `author_*` / `subject` 等仍表示**最近一次**变更。

v0.4.1 不追加字段、不新增 flag。以 `-` 开头的 pathspec 只有出现在 `--` 之前才判为用法错误。

v0.4.2 不追加字段、不新增 flag。每次 spawn 仍是 `-C <toplevel> -c core.quotepath=false`，紧接着、且仍在子命令之前追加 `-c i18n.logOutputEncoding=utf-8`。`log` / `blame` 自身的参数顺序不变。该覆盖只作用于本次进程，不写仓库配置，也不写全局 Git 配置。

v0.5.0 在不传 `--revision` / `--lines` 时不追加 JSON 字段。显式 `--revision` 的旧查询在同一 `WhyReport` 上追加 `revision`（完整快照 OID）；未传时该字段省略，旧 schema / golden 不变。`--lines` 使用另一结果模型 `LineRangeReport`，不伪造顶层唯一作者或提交。envelope `version` 与 `-V/--version` 在首发时为 `0.5.0`（当前版本为 `0.9.1`）。

v0.4 扩展**不得**把 gitwhy 做成 gitrecent（不要作者汇总、heatmap、整仓 `--since`）或 gitk。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `WhyReport` |
| `-q, --quiet` | 只输出结果本身：缺省一行短 sha；`--history` 时一行一个短 sha。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式：完整 sha、完整 `%aI`、`Name <email>`，并打印 +/- |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本（`--version` 输出 `gitwhy 0.9.1`） |

本工具无修改系统状态的操作，故不提供 `--dry-run`。

工具专有选项：

| Flag | 默认 | 说明 |
|------|------|------|
| `--compare REV` | 关 | 与 `--lines` 同用，比较基准和目标快照的行归属 |
| `--show-files` | 关 | 按已定位的单个提交列出同次修改路径，见本文 v0.7.0 |
| `--stat` | 关 | 人类轨追加 `insertions` / `deletions`。JSON **始终**带这两个字段（与是否传 `--stat` 无关）。`--line` 模式下无 numstat，两字段为 `null`，人类轨打 `-` |
| `--follow` | 关 | 传给 `git log --follow`：跨重命名追踪该路径。缺省关闭（与 v0.1 / 默认 `git log -1` 一致）。git 限制：仅对**单个文件**有效；目录 pathspec 时 git 忽略 `--follow`，本工具不额外拦截或改退出码。与 `--line` **互斥**（退出码 **2**）。可与 `--history` 同用（`git log --follow -n`） |
| `--line <N>` | 关 | 对该文件第 **N** 行做只读 blame（1-based 正整数）。缺省关闭。`--porcelain` 仅作解析格式，等同 log 的 pretty format。与 `--history` 同用时改为该行的 blame 历史（见 §2.1.2） |
| `--history [<n>]` | 关 | 列出该路径最近 **n** 次提交。缺省关闭。n 省略为 **10**。可与 `--follow` 同用；可与 `--line` 同用（该行历史）。与 `--lines` **互斥** |
| `--revision <REV>` | 关 | 用 `git rev-parse --verify --end-of-options "<REV>^{commit}"` 把修订固定成提交 OID。可用于最后变更、`--history`、`--line`，也可与 `--lines` 同用。后续 git 命令只使用该 OID，不经 shell |
| `--lines <START:END>` | 关 | 查询目标快照中闭区间每一行的归属。默认固定 `HEAD`。与 `--line`、`--history`、`--follow` **互斥** |

`--line` 与 `--follow` 同现 → 退出码 **2**（用法错误）。blame / `git log -L` 都不吃 `--follow`（git 报 `--follow requires exactly one pathspec`），本工具也不偷偷改成 `-C`/`-M`。因此 `--history --line --follow` 同样退出码 **2**。

`--lines` 与 `--line` 或 `--history` 或 `--follow` 同现 → 退出码 **2**。`--lines` / `--revision` 缺参数 → 退出码 **2**。

#### 2.1.1 `--line <N>`（v0.3）

N 必须是十进制正整数（≥ 1）。校验在 spawn git **之前**：

- 非十进制整数、`0`、负数、空串 / 仅空白 → `error.code="invalid_line"`，退出码 **3**
- `--line` 出现但缺参数 → System.CommandLine 用法错误，退出码 **2**
- git 报该文件 `has only N lines`（行号越界，含空文件）→ `error.code="invalid_line"`，退出码 **3**
- `--line` 打目录 → `error.code="invalid_path"`，退出码 **3**（blame 只对文件）
- porcelain 空输出，或 sha 为全 0（工作区未提交行；SHA-1 为 40 个 0，SHA-256 为 64 个 0，不写死长度）→ `error.code="no_history"`，退出码 **4**

`--line` 不回显被归责的源码行正文。`insertions` / `deletions` 在 blame 模式下为 `null`。

确定性「第 N 行对照本机 `git blame -L N,N --porcelain`」用临时真实 git 仓库覆盖，不写入 `--help`。

#### 2.1.2 `--history [<n>]`（v0.4）

n 必须是十进制正整数（≥ 1）。缺省 **10**。校验在 spawn git **之前**：

- `--history` 出现且下一 token 不是十进制整数（或不跟 token）→ n=10
- `--history 5` / `--history=5` → n=5
- `0`、负数（`--history=-1`）、非整数（`--history=foo` / `--history=1.5`）→ `error.code="invalid_history"`，退出码 **3**
- `--history -1`（`-1` 作为独立 token）可能被解析器当成未知 flag → 退出码 **2**；契约用例用 `--history=-1`
- 独立 token 仅当匹配 `^[0-9]+$` 时才当作 n，以免 `gitwhy --history README.md` 把路径吞成 n。`--` 不是 n，因此 `gitwhy --history -- -file` 的 n 为 10，`-file` 是路径。`--help` 示例写死带数字：`gitwhy --history 2 README.md`
- 实际提交数可以少于 n（与 `git log -n` 相同）；0 条 → `no_history`，退出码 **4**

spawn（I/O）：

- 无 `--line`：`git --literal-pathspecs log [--follow] -n <n> --pretty=tformat:… --numstat -- <pathspec>`
- 有 `--line <N>`：`git --literal-pathspecs log -L <N>,<N>:<pathspec> -n <n> --pretty=tformat:… -s`（`--no-patch`）。git 做得到行历史，故**不**与 `--line` 互斥
- 不得加 `--since` / `--author` / `--first-parent`

以下示例使用仓库 `C:/src/sample`。第一次提交在 `config/app.toml` 中设置日志目录和超时时间，第二次提交只修改第一行的日志目录。

人类轨（非 `-q`）：**一行一次变更**，不重复 v0.3 的 path/commit 块：

```
d1b228e  2026-09-17  林舟  fix: 修正日志目录路径
709d0e9  2026-09-16  林舟  feat: 配置日志目录和超时时间
```

- 默认：`{short_sha}  {日历日}  {author_name}  {subject}`
- `-v`：完整 sha、完整 `%aI`、`Name <email>`；有 numstat 时追加 `  +{insertions}/-{deletions}`（null 打 `-`）
- `--stat`（非 `-q`）：每行追加 `  +{insertions}/-{deletions}`
- `-q`：每行一个短 sha
- `--line` 时人类轨仍不回显源码；JSON `line` 为 N，`insertions` / `deletions` 为 `null`
- 颜色只装饰短 sha（无色时信息不丢失）；人类轨**不**回显 `--history` 的 n（查询条件在 JSON 的 `history`）

JSON：`history` 为请求的 n；`commits` 为与人类轨同源的数组（最近的在前，与 `git log` 默认顺序一致）。顶层 `sha` / `subject` 等与 `commits[0]` 相同。不传 `--history` 时 `history` 与 `commits` 均为 `null`。显式 `--revision` 时，非 `-q` 人类轨在提交列表前多一行 `revision   <完整 OID>`，JSON 追加 `revision`；`-q` 仍是一行一个短 sha。

#### 2.1.3 `--revision <REV>`（v0.5）

`REV` 是 Git 修订表达式（提交、分支、轻量或附注标签等）。解析只做一次：

```text
git rev-parse --verify --end-of-options <REV>^{commit}
```

参数经 `ArgumentList` 传递，不经 shell。成功时 stdout 的一整行必须是 40（SHA-1）或 64（SHA-256）位十六进制 OID；此后 `log` / `blame` / `ls-tree` 只把这个 OID 当作修订，不再读取符号名 `HEAD`，因此处理途中 `HEAD` 移动不会改变结果。

- 缺参数 → 退出码 **2**
- 空修订、解析失败、剥不到提交、输出不是单个 OID → `error.code="invalid_revision"`，退出码 **3**
- 仓库尚无任何提交 → 仍是 `no_history`，退出码 **4**（与 v0.4 相同，不把空仓说成非法修订）

未传 `--revision` 时，最后变更与 `--history` 也按字面路径执行。`--line` 在未传 `--revision` 时仍 blame **当前工作区**（未提交行 → `no_history`）。

显式 `--revision` 之后：

- 最后变更：`git --literal-pathspecs log <OID> -1 … -- <path>`
- `--history`：同一形式，`-n` 替换 `-1`；可保留 `--follow`
- `--history` + `--line`：`git --literal-pathspecs log <OID> -L N,N:<path> -n … -s`
- `--line`：`git --literal-pathspecs blame -L N,N --porcelain <OID> -- <path>`，并且先用目标树对象判断路径，**不用**工作区里该路径当前是不是目录

路径按**目标树当时的名称**解析：工作区里已经删除、或已经改成目录，仍可查询该 OID 上的历史名称。最后变更 / `--history` 不要求路径在该快照里仍是文件（删除提交本身可以是最后一次变更）。`--line` 与 `--lines` 要求它在该 OID 上是可 blame 的普通文件。

指定快照时，JSON 追加 `revision`（完整 OID）。文本在非 `-q` 时列出 `revision`，`-q` 仍只输出原有短 sha。未指定修订的单行归属摘要标明工作树，单行 JSON 仍省略 `revision`。

#### 2.1.4 `--lines <START:END>`（v0.5）

闭区间，`START` 与 `END` 都是十进制正整数，`START<=END`，行数 `END-START+1` 最多 **10000**。校验在 spawn blame **之前**：

- 缺参数、与 `--line` / `--history` / `--follow` 同现 → 退出码 **2**
- 非 `START:END`、含空白、`0`、负数、非整数、`START>END`、跨度超过 10000 → `error.code="invalid_lines"`，退出码 **3**
- 起点越过文件末行，或 git 只返回了比请求更少的行（`git blame -L 1,5` 在短文件上会成功但只吐出已有行）→ `invalid_lines`，退出码 **3**，**不**返回一条看起来完整的短列表
- 目标快照没有该路径 → `no_history`，退出码 **4**
- 路径在目标树上是目录、符号链接、子模块或其他非普通文件 → `invalid_path`，退出码 **3**（明确说明不是可 blame 的文件）
- stdout 与 stderr 合计超过 **64MiB** → `output_limit`，退出码 **3**；丢弃已读字节，不解析、不返回部分 `lines[]`

默认修订是 `HEAD^{commit}`。与 `--revision` 同用时用该 OID。两种情况都先固定 OID，再 `ls-tree` / `blame`，不读取未提交工作区，也不在中途重新解析 `HEAD`。

存在性以目标树对象为准（`git --literal-pathspecs ls-tree -z <OID> -- <path>`），不用当前磁盘上的文件或目录代替。普通文件指 mode `100644` / `100755` 且类型 `blob`。

路径是**一个字面文件名**，不是 pathspec magic：上述命令带 `--literal-pathspecs`，路径放在 `--` 之后，经 `ArgumentList` 原样传递。前导 `-`、`:`、空格、Unicode 按字面处理；仅 Windows 把 `\` 当作分隔符，Unix 上 `\` 留在文件名里。

只 spawn **一次**：

```text
git blame --line-porcelain -L START,END <OID> -- <path>
```

（其前仍有 `-C`、两个 `-c` 与 `--literal-pathspecs`。）`--line-porcelain` 让每一行都带完整元数据。解析器按记录切分，**不**按提交号缓存作者，因此相邻行即使 SHA 重复也各留各的作者、日期、主题、原始行号与原始路径。支持 SHA-1 与 SHA-256。`boundary`（根提交）只是记录头，不把 SHA 换成空白。未提交占位是「全 0 且长度为 40 或 64」，不写死 40 个 0；`--lines` 若见到该占位则整次失败（`no_history`），因为本查询不能读未提交内容。

以制表符开头的源码正文行读过后立即丢弃，不进入结果、日志或错误摘录。

人类轨（非 `-q`）是归属表，与 JSON 同一 `LineRangeReport`：

```text
path       notes.txt
revision   <完整快照 OID>
lines      1:2
1  <短 sha>  <日历日>  <作者>  <subject>  <原始路径>
2  <短 sha>  <日历日>  <作者>  <subject>  <原始路径>
```

- `-v`：完整 SHA、完整时间、`Name <email>`
- `-q`：每行 `目标行号<TAB>短 sha`，没有别的列
- 不打印源码，不为多行结果发明顶层唯一作者或提交
- `--stat` 不追加 +/-（区间查询没有 numstat）
- 颜色只装饰 sha；无色时信息不丢失

### 2.2 参数与行为

#### `<path>` — 待查询的 git 路径

必须恰好一个路径参数。缺省查询的是该路径在当前工作树历史中**最后一次**被触及的提交；加上 `--follow` 时，按 git 的重命名检测沿该文件的前身继续找；加上 `--line <N>` 时，查询的是该文件第 N 行最后一次被改到的提交；加上 `--history [<n>]` 时，改为列出最近 n 次（`--line` 时为该行的 n 次）；加上 `--lines START:END` 时，改为目标快照中该闭区间每一行的归属。

```bash
gitwhy README.md
gitwhy --json README.md
gitwhy --follow README.md
gitwhy --line 1 README.md
gitwhy --history 2 README.md
gitwhy --lines 1:2 README.md
gitwhy --revision HEAD --line 1 README.md
```

输入来源：

- Windows 上路径同时接受 `/` 与 `\`
- 以 `-` 开头且不是单独 `-` 的参数，在 `--` 之前视为未知 flag（退出码 **2**）。`--` 结束选项解析，其后的 token 只作为路径，即使以 `-` 开头也不再按选项判断。真实路径以 `-` 开头时请写 `./-file` 或 `-- -file`。这不接受 `--` 之前的未知选项（如 `--no-such`、`-file`）
- 单独 `-` 按字面路径处理（通常无历史 → 退出码 4）；**不**把 `-` 当作 stdin
- 缺少参数、多余参数 → 退出码 **2**
- 空路径字符串 → 退出码 **3**
- **不要求**工作区里该路径当前仍存在：已删除但仍有历史的路径可以查到最后一次变更（**不提供 `--deleted` 旗标**）。未带 `--revision` 的 `--line` 需要 git blame 能读到工作区里的该文件；已删除路径通常无 blame 记录 → 退出码 **4**。`--lines` 与带 `--revision` 的 `--line` 看目标树，不看磁盘
- 目录按 git pathspec：该树最后一次触及。未带 `--revision` 的 `--line` 打到磁盘上的目录 → 退出码 **3**。`--lines` 打到目标树上的目录 → 退出码 **3**（不是可 blame 的文件），即使工作区里它已经是文件

仓库发现与 Git 调用（I/O，不是纯函数）：

- 对 `<path>` 做 `GetFullPath`；从「路径父目录（文件存在时）/ 路径自身（目录存在时）/ 父目录存在时用父目录 / 否则 cwd」出发
- `git -C <start> rev-parse --show-toplevel` 得到工作树根
- 字面路径用相对仓库根的 `/` 路径交给 `git log` / `git blame`
- 通过 `ProcessStartInfo` + `ArgumentList` spawn 本机 `git`，不经 shell，不引 LibGit2Sharp
- 固定注入 `-C <toplevel> -c core.quotepath=false -c i18n.logOutputEncoding=utf-8`。两个 `-c` 都在子命令之前；`quotepath` 仍在前。其后的 `log` / `blame` 查询统一启用字面路径。`logOutputEncoding` 覆盖仓库或用户配置里的同名项，保证作者、主题和文件名按 UTF-8 输出
- 环境变量 `GIT_TERMINAL_PROMPT=0`
- stdout/stderr 按 **UTF-8**
- 子进程超时 **30s** → 退出码 **124**
- 缺省日志：`git --literal-pathspecs log -1 --pretty=tformat:%H%x1f%an%x1f%ae%x1f%aI%x1f%s --numstat -- <pathspec>`
- `--follow`：`git --literal-pathspecs log --follow -1 --pretty=tformat:%H%x1f%an%x1f%ae%x1f%aI%x1f%s --numstat -- <pathspec>`
- `--line <N>`（无 `--revision`）：`git --literal-pathspecs blame -L <N>,<N> --porcelain -- <pathspec>`
- `--history [<n>]`：`git --literal-pathspecs log [--follow] -n <n> --pretty=tformat:%H%x1f%an%x1f%ae%x1f%aI%x1f%s --numstat -- <pathspec>`
- `--history` + `--line <N>`：`git --literal-pathspecs log -L <N>,<N>:<pathspec> -n <n> --pretty=tformat:%H%x1f%an%x1f%ae%x1f%aI%x1f%s -s`
- `--revision` / `--lines`：先 `rev-parse --verify --end-of-options`，再只把 OID 传给后续命令，并加 `--literal-pathspecs`（见 §2.1.3、§2.1.4）
- 无 `-m` / `--first-parent` / `--since` / `--author`；`--line` 不加 `-C` / `-M`
- 尚无任何提交的仓库、未跟踪路径、从未提交过的路径：退出码 **4**，`error.code="no_history"`

成功时人类轨（默认）来自同一 `WhyReport`：

```
path       config/app.toml
commit     d1b228e
author     林舟
date       2026-09-17
message    fix: 修正日志目录路径
```

传 `--line <N>` 时，在 `path` 后追加一行（不传则无此行，与 v0.2 布局相同）：

```
path       config/app.toml
line       1
revision   工作树
commit     d1b228e
author     林舟
date       2026-09-17
message    fix: 修正日志目录路径
```

- `path`：调用方给出的路径原样
- `line`：仅 `--line` 时出现；值为 N
- `commit`：完整 sha 的短 7 位
- `author`：作者名（不含邮箱）
- `date`：作者日期 `%aI` 的日历日（`T` 之前）；`--line` 时由 porcelain 的 `author-time` + `author-tz` 格式化为同一形态
- `message`：subject（`%s`）；`--line` 时取 porcelain 的 `summary`
- `-v`：完整 sha、完整 `%aI`、`Name <email>`，并打印 `insertions` / `deletions`
- `--stat`（非 `-q`）：在默认摘要后追加 `insertions` / `deletions`；`--line` 时两值为 `-`
- `-q`：stdout 仅一行短 sha；无历史时走失败路径（无空成功）
- 二进制 numstat（`-`）时 `insertions` / `deletions` 为 `null`；人类轨打印 `-`
- 目录 pathspec 多行 numstat：数值行求和；全部为二进制则 `null`
- 颜色只装饰标签，无色时信息不丢失
- 人类轨**不**回显 `--follow`（查询条件只在 `--json` 的 `follow`）
- 人类轨**不**回显 blamed 源码行正文

失败场景：

- 缺参数 / 多余位置参数 / 未知 flag / `--line` 缺参数 / `--line` 与 `--follow` 同现 → 退出码 **2**（解析期或动作互斥；人类轨写 stderr；`--json` 未成功进入命令动作时不保证 envelope；互斥在进入命令动作后可出 envelope）
- 空路径 → `error.code="invalid_path"`，退出码 **3**
- `--line` 打目录 → `error.code="invalid_path"`，退出码 **3**
- 非法 N / 行号越界 → `error.code="invalid_line"`，退出码 **3**
- 非法或越界的 `--lines`、blame 行数不足 → `error.code="invalid_lines"`，退出码 **3**
- 非法 `--revision` → `error.code="invalid_revision"`，退出码 **3**
- `--lines` 的 git 输出超过 64MiB → `error.code="output_limit"`，退出码 **3**
- 非法 `--history` n → `error.code="invalid_history"`，退出码 **3**
- 目录存在但不是 git 工作树（含裸仓）→ `error.code="not_a_repo"`，退出码 **4**
- 路径无历史（未跟踪 / 从未提交 / 空仓 / 未提交行 / 空 blame / `--history` 零条）→ `error.code="no_history"`，退出码 **4**
- PATH 上找不到 `git` → `error.code="git_not_found"`，退出码 **4**
- `git` 子进程非零且不是「不是仓库 / 尚无提交 / 无历史 / 行号越界」→ `error.code="git_failed"`，退出码 **1**
- 无权读仓库或执行 git → `error.code="permission_denied"`，退出码 **5**
- git 子进程超过 30s → `error.code="timeout"`，退出码 **124**

查到至少一次提交 → 退出码 **0**（`ok=true`）。

### 2.3 stdin 批处理

**不做** stdin / JSONL 批处理。`path` 省略是用法错误，不是从 stdin 读路径列表。

### 2.4 示例即契约（`--help` 内嵌，每条都有对应测试）

以下示例真实可运行。它们读取**当前目录所在 git 工作树**中的 `README.md`（Git 是 I/O）；在本仓库根执行即可。

示例 1 — 查询 README.md 最后一次变更：

```bash
gitwhy README.md
# → stdout: path / commit / author / date / message
# → 退出码: 0（该路径有历史时）
```

示例 2 — JSON 机器轨：

```bash
gitwhy --json README.md
# → stdout: 单个 JSON envelope；result.sha 为完整提交；result.subject 非空；result.follow 为 false；result.line 为 null；result.history 为 null；result.commits 为 null
# → 退出码: 0（该路径有历史时）
```

示例 3 — 跨重命名追踪：

```bash
gitwhy --follow README.md
# → stdout: 与示例 1 相同布局的最后一次变更（沿重命名链）
# → 退出码: 0（该路径有历史时）
```

示例 4 — 按行 blame：

```bash
gitwhy --line 1 README.md
# → stdout: 与示例 1 相同布局，并在 path 后多一行 line 1
# → 退出码: 0（该行有历史时）
```

示例 5 — 最近 2 次提交：

```bash
gitwhy --history 2 README.md
# → stdout: 两行（或更少），每行一次变更：short_sha  日期  作者  subject
# → 退出码: 0（该路径有历史时）
```

示例 6 — 历史快照中的行区间：

```bash
gitwhy --lines 1:2 README.md
# → stdout: path / revision / lines，然后按目标行号各一行归属（无源码正文）
# → 退出码: 0（该快照中该文件有这两行时）
```

示例 7 — 把单行 blame 固定到某个修订：

```bash
gitwhy --revision HEAD --line 1 README.md
# → stdout: 与示例 4 相同布局，并多一行 revision（完整快照 OID）
# → 退出码: 0（该修订中该行有历史时）
```

「无历史=4 / 非仓=4 / `--stat` +/- / 临时仓 rename 与 `--follow` 差异 / 非法 N=3 / `--line` 与 `--follow` 互斥=2 / 非法 history n=3 / `--history` 默认 n=10 / `--history`+`--line` 行历史 / 标签与分叉合并 / 删除与改名 / 文件类型变化 / dirty tree / 多作者相邻行 / 根提交 / SHA-256 / 区间上下界 / 特殊文件名 / LF 与 CRLF」用临时真实 git 仓库覆盖，不写入 `--help`。示例不读取本仓库源码正文。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

**查找语义（写死）**：缺省查找「这个路径的最后一次变更记录」；`--line` 时查找「这一行的最后一次变更记录」；`--history` 时查找「这个路径（或该行）最近 n 次变更记录」；`--lines` 时查找「目标快照中该闭区间每一行的归属」。

- **查到至少一次提交，或区间内每一行都有归属 → 0**。
- **非 git 工作树 → 4**（`not_a_repo`）。
- **路径无历史，或目标快照没有该路径 → 4**（`no_history`）。查找类：记录不存在，**不用退出码 1**。
- **N 非法或越界 → 3**（`invalid_line`）。输入无效，**不用退出码 1**。
- **history n 非法 → 3**（`invalid_history`）。
- **行区间非法、越界或 blame 输出被截断 → 3**（`invalid_lines` / `output_limit`）。
- **修订非法 → 3**（`invalid_revision`）。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 已定位该路径（或该行）最后一次变更提交；`--history` 时已列出至少一条；`--lines` 时已给出请求的每一行 |
| 1 | 一般性失败 / 结果为否 | git 子进程失败（非「不是仓库」、非「无历史 / 尚无提交」、非「行号越界」、非「修订非法」） |
| 2 | 用法错误 | 未知 flag、缺少或多余路径参数、`--line` / `--lines` / `--revision` 缺参数、`--line` 与 `--follow` 同现、`--lines` 与 `--line` / `--history` / `--follow` 同现 |
| 3 | 输入无效 | 空路径、`--line` 打目录、目标不是可 blame 的文件、非法或越界的 N、非法 `--history` n、非法或越界的行区间、非法修订、区间 blame 或关联查询超过 64MiB、关联路径超过 10000 条 |
| 4 | 资源不存在 | 不是 git 工作树、路径/该行无历史、目标快照缺路径、git 不在 PATH |
| 5 | 权限不足 | 无权读该目录或执行 git |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | git 子进程超过 30s |

v0.5 实际可能出现的退出码：**0、1、2、3、4、5、124**（不新增编号；新场景仍落在 2 / 3 / 4）。

## 4. JSON 输出

### 4.1 Envelope

成功（缺省，无 `--line`）：

```json
{
  "tool": "gitwhy",
  "version": "0.9.1",
  "command": "gitwhy",
  "ok": true,
  "result": {
    "path": "config/app.toml",
    "repo": "C:/src/sample",
    "sha": "d1b228ea858d46441b4281286d4a9094aa651026",
    "short_sha": "d1b228e",
    "author_name": "林舟",
    "author_email": "lin@example.com",
    "committed_at": "2026-09-17T22:00:00+08:00",
    "subject": "fix: 修正日志目录路径",
    "insertions": 1,
    "deletions": 1,
    "follow": false,
    "line": null,
    "history": null,
    "commits": null
  },
  "error": null
}
```

成功（`--line 1`）：`line` 为 `1`，`follow` 为 `false`，`insertions` / `deletions` 为 `null`，`history` / `commits` 为 `null`。未传 `--revision` 时**没有** `revision` 字段。

成功（`--history 2`）：`history` 为 `2`，`commits` 为数组（最近的在前，长度 1–2），顶层 `sha` / `subject` 等与 `commits[0]` 相同。`--history` + `--line 1` 时 `line` 为 `1`，各条 `insertions` / `deletions` 为 `null`。显式 `--revision` 时同一对象追加 `revision`（完整快照 OID）；它是查询钉住的提交，可以不同于顶层 `sha`（后者仍是路径上最近一次变更）。

成功（`--lines 1:2`，另一结果模型，无顶层作者 / 提交）：

```json
{
  "tool": "gitwhy",
  "version": "0.9.1",
  "command": "gitwhy",
  "ok": true,
  "result": {
    "path": "config/app.toml",
    "repo": "C:/src/sample",
    "revision": "d1b228ea858d46441b4281286d4a9094aa651026",
    "start_line": 1,
    "end_line": 2,
    "lines": [
      {
        "line": 1,
        "original_line": 1,
        "sha": "d1b228ea858d46441b4281286d4a9094aa651026",
        "short_sha": "d1b228e",
        "author_name": "林舟",
        "author_email": "lin@example.com",
        "committed_at": "2026-09-17T22:00:00+08:00",
        "subject": "fix: 修正日志目录路径",
        "original_path": "config/app.toml"
      },
      {
        "line": 2,
        "original_line": 2,
        "sha": "709d0e9c4812582e6388806d503c77648b9afca4",
        "short_sha": "709d0e9",
        "author_name": "林舟",
        "author_email": "lin@example.com",
        "committed_at": "2026-09-16T15:00:00+08:00",
        "subject": "feat: 配置日志目录和超时时间",
        "original_path": "config/app.toml"
      }
    ]
  },
  "error": null
}
```

`lines[]` 按目标行号升序，长度等于 `end_line-start_line+1`。没有任何字段回显源码正文。

无历史 / 非仓等查找失败（`ok=false`，`result` 为 `null`）：

```json
{
  "tool": "gitwhy",
  "version": "0.9.1",
  "command": "gitwhy",
  "ok": false,
  "result": null,
  "error": {
    "code": "no_history",
    "message": "no commit history for path 'untracked.txt'"
  }
}
```

用法 / 输入无效、尚未形成报告时：`ok=false`，`result` 为 `null`，`error` 非空。平坦设计下 `command` 恒为 `"gitwhy"`。`committed_at` 取自 git `%aI`（作者日期；`--line` 时由 porcelain 作者时间格式化；`--history` + `--line` 时取 `git log -L` 的 `%aI`）。二进制文件与 `--line` 模式的 `insertions` / `deletions` 为 `null`。

### 4.2 result schema

| 字段 | 可空性 | 说明 |
|------|--------|------|
| `path` | 否 | 调用方给出的路径原样 |
| `repo` | 否 | `show-toplevel` 路径 |
| `sha` | 否 | 完整提交哈希 |
| `short_sha` | 否 | 短 7 位 |
| `author_name` | 否 | `%an` / porcelain `author` |
| `author_email` | 否 | `%ae` / porcelain `author-mail`（去 `<>`） |
| `committed_at` | 否 | `%aI` / porcelain `author-time`+`author-tz` |
| `subject` | 否 | `%s` / porcelain `summary` |
| `insertions` | 二进制、无数值或 `--line` 为 `null` | `--numstat` 新增行 |
| `deletions` | 二进制、无数值或 `--line` 为 `null` | `--numstat` 删除行 |
| `follow` | 否 | 是否传了 `--follow`；缺省 `false`；`--line` 时必为 `false` |
| `line` | 未传 `--line` 为 `null` | 1-based 行号；JSON **始终**带此字段 |
| `history` | 未传 `--history` 为 `null` | 请求的 n；JSON **始终**带此字段 |
| `commits` | 未传 `--history` 为 `null` | 与人类轨同源的提交数组；每项含 `sha` / `short_sha` / `author_name` / `author_email` / `committed_at` / `subject` / `insertions` / `deletions` |
| `revision` | 未传 `--revision` 时**省略** | 显式 `--revision` 时的完整快照 OID。省略而不是 `null`，避免改动旧 schema |

人类轨与 `--json` 轨共用 `WhyReport`（conventions §3.1）。JSON 始终包含 `insertions` / `deletions`，不因省略 `--stat` 而缺失。JSON 始终包含 `follow`，不因省略 `--follow` 而缺失。JSON 始终包含 `line`，不因省略 `--line` 而缺失。JSON 始终包含 `history` / `commits`，不因省略 `--history` 而缺失。`revision` 只在显式传入时出现。

`--lines` 的 `result` 是 `LineRangeReport`，与上表不是同一组字段：

| 字段 | 可空性 | 说明 |
|------|--------|------|
| `path` | 否 | 调用方给出的路径原样 |
| `repo` | 否 | `show-toplevel` 路径 |
| `revision` | 否 | 本次钉住的完整快照 OID（默认 `HEAD^{commit}`，或 `--revision`） |
| `start_line` | 否 | 闭区间起点 |
| `end_line` | 否 | 闭区间终点 |
| `lines` | 否 | 按目标行号升序；每项含 `line` / `original_line` / `sha` / `short_sha` / `author_name` / `author_email` / `committed_at` / `subject` / `original_path` |

`lines[]` 不包含源码正文，也没有顶层 `sha` / `author_name` / `subject`。人类轨与 `--json` 共用这一模型。

### 4.3 错误码（error.code）

`usage` · `invalid_path` · `invalid_line` · `invalid_history` · `invalid_lines` · `invalid_revision` · `output_limit` · `not_a_repo` · `no_history` · `git_not_found` · `git_failed` · `permission_denied` · `timeout`

## 5. 平台与编码规则

- 路径参数在 Windows 上同时接受 `/` 与 `\`；Linux/macOS 按 POSIX 路径
- 所有文本按 UTF-8 处理（conventions §4）；git log / blame 解析器将 CRLF / CR 规范为 LF
- `core.quotepath=false`，中文等 Unicode 文件名按 UTF-8 原样进入 `path` / numstat
- 命令行 `i18n.logOutputEncoding=utf-8` 盖过仓库的非 UTF-8 `logOutputEncoding`。不覆盖时，GBK 等输出被按 UTF-8 解码会变成 U+FFFD；覆盖后人类轨与 `--json` 仍是作者和主题原文
- Git 可执行文件名：`git`（Windows 上即 PATH 中的 `git.exe`）
- 只支持**工作树**；裸仓视为 `not_a_repo`
- 本机必须安装 Git；工具不捆绑 git
- Git 是 I/O，不得把 `git log` / `git blame` 当成纯函数

## 6. 非目标

- ❌ 不做 gitk / TUI / 分页浏览
- ❌ 不做交互式 rebase、commit、push、reset、checkout、stash 或任何写操作
- ❌ 不做 LibGit2Sharp / libgit2（AOT 与原生库负担；本工具是进程调用 + 文本解析）
- ❌ 不做 `--deleted` 旗标（已删除路径若仍有历史，直接 `git log -- path` 即可）
- ❌ 不做裸仓、`--all` 全引用
- ❌ 不做 stdin 路径列表 / JSONL 批处理
- ❌ 不做仓库近期摘要、作者汇总、heatmap、整仓 `--since`（那是 gitrecent）
- man / completion 在 v0.6 作为独立文档工件交付，历史版本的非目标限制不适用于既有版本；不做写入 profile 或自动安装。
- ❌ 不做整文件 blame、blame `-C`/`-M`、回显源码行
- ❌ 不做 Git GUI、交互式 blame、把多行区间收成一个“代表提交”

`--follow` 已在 v0.2 交付，`--line` 已在 v0.3 交付，`--history` 已在 v0.4 交付，`--revision` 与 `--lines` 在 v0.5 交付，不再列为非目标。不得借 `--history` 或 `--lines` 做成 gitrecent 或 gitk。

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 解析 | 2.0.10 | ConsoleAppFramework | 与 pathx/gitrecent/envx 同一官方库；Microsoft Learn 确认 trim-friendly / AOT-capable | ✅ |
| System.Text.Json | envelope 源生成序列化 | 运行时自带（.NET 10） | Newtonsoft.Json | 禁反射序列化；`JsonSerializerContext` 源生成 | ✅ |
| 本机 `git` | 仓库查询（I/O） | 用户环境 | LibGit2Sharp | 与 gitrecent 相同：进程调用与文本解析；无额外原生库 | N/A（外部进程） |

无第三方 Git 库。测试依赖（xunit 等）不入发布物。不抽取 gitrecent 的 `GitProcess`（尚未出现「相同且会因同一原因一起变化」的第三个调用方，conventions §5）。

### 7.2 交叉点文件（历史v0.6实现阶段原计划，当前补丁范围见顶部）

| 文件 | v0.4 | 说明 |
|------|------|------|
| `xutils-dotnet/src/Gitwhy` 与 `tests/Gitwhy.Tests` | 改 | 本版实现与测试 |
| `scripts/smoke.ps1` | 改 | 只改 gitwhy 段：`-V` 与 envelope `version` 对齐 `0.6.0`；用临时仓库而不是本仓库源码（不改其他工具用例） |

| `xutils-dotnet/XUtils.slnx` | 不改 | v0.1 已挂入 |
| `docs/conventions.md` | 不改 | 不扩写全局规范 |
| `samples/generate.ps1` | 不改 | **不**造 `.git` 夹具 |
| gitrecent 源码 / 测试 | 不改 | 产品独立 |

## 8. AOT 发布配置（C# 线）

csproj 采用 [conventions.md §9.2](../conventions.md) 标准模板（`PublishAot` + `InvariantGlobalization` + `StripSymbols`）。`InvariantGlobalization` 已在 `Directory.Build.props` 全局启用。AOT 不支持交叉编译，各 RID 在对应平台编译（CI 矩阵见 conventions §11）。

| RID | 产物命名 |
|-----|----------|
| `win-x64` | `gitwhy.exe` |
| `linux-x64` | `gitwhy` |

体积与冷启动预算见 conventions §9.3。`JsonOut.ToolVersion` 与 csproj `<Version>` 必须同为 `0.9.1`。

## 9. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Gitwhy/` + `xutils-dotnet/tests/Gitwhy.Tests/`，挂入 `XUtils.slnx`
- 分层对齐 conventions §14：`Program.cs` 纯入口 + `Cli/` + `Cli/Commands/RootCommand.cs` + `Cli/GitProcess.cs`（I/O）+ `Core/GitLogParser.cs` + `Core/GitBlameParser.cs`（纯函数）+ `Output/` + `Docs/`；目录不映射命名空间
- Git 是 I/O：spawn 与编码在 `GitProcess`；log 解析在 `GitLogParser`，blame porcelain 解析在 `GitBlameParser`；禁止把 `git log` / `git blame` 当成纯函数去 mock 掉真实进程路径
- 命令级 golden：人类轨与 `--json` 轨双覆盖；`--help` 九条示例均有对应测试（七条既有查询与两条文档工件）；命令级用例在**临时真实 git 仓库**上跑
- `--follow` 必须在临时仓里 `git mv` 造重命名，再对照本机 `git log --follow -1` 的 sha / subject
- `--line` 必须对照本机 `git blame -L N,N --porcelain` 的 sha / author / summary；同一文件不同行可归到不同提交
- `--history` 必须在临时仓造多次提交，对照本机 `git log -n` 的 sha 列表；`--history` + `--line` 对照 `git log -L`
- 缺省不加 `--line` / `--follow` / `--history` / `--revision` / `--lines` 的兼容性用例必须保留；未传 `--revision` 时 JSON 不得出现 `revision`
- 非法 N（`0` / `-1` / `foo`）→ 3；`--line` 缺参数 → 2；`--line` + `--follow` → 2；越界行 → 3
- 非法 history n（`0` / `--history=-1` / `--history=foo`）→ 3；`--history` 省略 n → 10
- `--revision` 覆盖最后变更、`--history`、`--line`；附注标签要剥到提交 OID。未传时旧 `--line` 仍看工作区（脏行 → `no_history`）
- `--lines` 覆盖多作者相邻行、重复 SHA 仍逐行保留元数据、根提交 `boundary`、SHA-256、区间上下界、超过 10000 行、短文件上 `1:5` 不得返回残缺列表、删除 / 改名 / 文件改成目录、dirty tree 不影响已固定的 OID
- 字面路径：前导 `-`、冒号、空格、Unicode、glob 字符；Unix 反斜杠只在非 Windows 上作为文件名
- `--lines` 的 stdout 不得含源码正文。blame 输出超过上限 → 3 / `output_limit`，且不给出部分 `lines[]`
- 测试夹具隔离用户 Git 环境：`HOME`、全局/系统 config、template、hooks、`GIT_DIR` / `GIT_WORK_TREE` 及同类变量；作者与日期固定。不改用户环境，不用本仓库当测试仓
- 必测跨平台用例：Windows 路径 `/` 与 `\`；UTF-8 中文文件名；解析器吞 CRLF；二进制 numstat → `null`
- 临时 Git 仓库只写本地 `i18n.logOutputEncoding=GBK`（不写全局配置、不用业务仓库），提交非 ASCII 作者与主题。缺省 `git log`、`--line` 的 `git blame`、`--history`、`--history --line` 的人类轨与 `--json` 原文都不得出现 U+FFFD，作者与主题与提交时一致
- 交叉点（最小）：见 §7.2

## 10. v0.5 范围冻结

v0.4 只交付 `--history`。v0.4.1 不扩命令面：只把 `--` 之后的路径从未知选项里放开。v0.4.2 不扩命令面：只让 `git log` / `git blame` 的输出编码固定为 UTF-8。v0.5 交付 `--revision` 与 `--lines`：历史快照上的行区间归属，以及让已有最后变更 / history / 单行查询能钉住修订。不覆盖 `gitwhy-v0.4.2`。

不进入本标签：`--deleted` 旗标、裸仓、man/completion、整文件 blame、`-C`/`-M`、源码回显、写操作、Git GUI、gitrecent 式作者汇总。未在对应平台实跑的 RID 必须在交付报告里单列。

### 2026-11-23 v0.5.1 兼容补丁冻结

第3轮专项验收在原0.5.0真实Main子进程与私有CP936控制台复现：成功JSON/verbose、缺失路径人类/JSON、help五项标准双流严格UTF8检查0/5；原退出码与控制台页936正确，Unicode字节损坏。红回归和原始双流保全于本批运行证据。
本补丁仅在Main装配无BOM UTF8 stdout/stderr writer，finally恢复原writer并leaveOpen，不改变控制台代码页或stdin；进程内命令测试调用内部Run，实际入口由独立CP936子进程回归覆盖。版本/JSON envelope为0.5.1，原0.5.0标签保持。七条帮助示例与原能力全部复验，双平台完整solution、对应本机AOT、专项矩阵/原smoke为必需验收条件。未发现其他缺陷前不扩展能力。
### v0.5.1 附带既定区间契约修复（先红后修）

专项检查同时实证 `--lines` 外围空格或TAB被Trim接受，随后进入Git查询；设计§2.1.4已明确含空白应为invalid_lines/3，StrictRangeTests三条红回归实际得到4而非预期3。0.5.1一并去除区间外围Trim，使含空白的区间在Git之前严格拒绝；保留合法1:2、内部空白和跨度负例。不新增语法或改变已承诺能力。原失败日志range-whitespace-red.log保全。

### v0.5.1 附带原始路径解码修复（先红后修）

quoted-path-red.log五条严格回归确认porcelain的filename被原样放入original_path，导致引号、反斜杠、TAB、LF和八进制UTF8文件名带Git转义，违背原始路径字段语义。依据[Git core.quotePath官方说明](https://git-scm.com/docs/git-config#Documentation/git-config.txt-corequotePath)，false仍转义双引号、反斜杠和控制字符；[blame porcelain](https://git-scm.com/docs/git-blame#_the_porcelain_format)提供归属提交中的文件名。0.5.1增加有限C风格路径解码，与本仓gitrecent已验证适配保持一致，不改变输入路径或源码正文处理；真实Unix特殊路径和纯解析回归同时验收。Git仍负责查询/协议生成，不自行实现Git。
