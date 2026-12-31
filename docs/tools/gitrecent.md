# gitrecent — 仓库近期提交 / 作者 / 文件变更只读摘要

> 版本：v0.13.1 · 技术栈：C#/.NET · 修订：2026-12-29。

> 遵循 [docs/conventions.md](../conventions.md) 全局契约

## v0.13.1 摘要字段与原始路径

在含 ESC 的提交上，`git log -1 --format=%an%x00%s` 能原样取回作者和标题。直接拼接这些字段会让终端解释控制序列，即使关闭颜色也会改色。`gitrecent` 和 `-v` 只在排版时转义标题、作者、邮箱、仓库、分支、范围、目录和文件名，stderr 同样处理输入和 Git 错误。反斜杠显示为 `\\`，换行、回车、制表符和 ESC 分别显示为 `\n`、`\r`、`\t`、`\x1b`，双向控制符用 Unicode 转义。净变化和提交前查询保留 JSON 引号路径，可按 JSON 字符串解码。

历史排行 `-q` 在终端转义路径，重定向时保留原路径供已有脚本使用，字段中可能也有制表符或换行。传递任意文件名用 `--files-only -0`。行清单遇换行路径仍返回 3。JSON 字段、路径清单和 `--staged-content` 字节不经过显示转义。

## v0.13.0 短帮助和暂存内容边界

本机 ripgrep 15.2.0 的 `-h` 和 `--help` 分别输出 135 行和 1,621 行。沿用短版和完整参考的分工。为了能在一屏内看完，根命令 `-h` 只保留用途、两条可运行命令、路径和内容的区别、风险与深入入口。单独附带 `--no-color` 时顺序不限。其他组合走原有解析，`--` 后的 `-h` 仍是路径。`--help` 保留所有选项与示例，和 `--man` 共用退出码表。把文件名误写成仓库目录时，诊断给出 `--` 筛选示例。`--repo` 明确要求目录。

暂存一行后把工作树改成三行，按清单读当前文件应得三行，按 `--staged-content` 读索引应得一行。内容必须先验上游成功，不能把零字节当作成功凭据。Windows 和 Linux 对照中，真正的空文件和 `git add -N` 占位项可以指向同一个空对象，`git show :文件` 也无法区分。仍按下节的一次 `ls-files` 读取核定意向位。旧解析只检查行首和末尾的 `flags`，插入未知列也会放行。现在按顺序校验五行调试记录的字段、分隔符、十进制数和十六进制标志。未知格式退出 1，不取对象。占位项退出 4，真正的空文件退出 0。三种情况都没有内容输出。

## v0.12.1 响应文件路径与展开限制

Unix 由系统按原路径顺序打开 `@jump/../args.rsp`。链接目录与 `..` 不能提前相消，普通文件后接 `/../` 也不会退回同名文件。Windows 沿用系统完整路径规则。只在一次解析内按区分大小写的路径缓存成功读取的内容。Unix 合并中间的 `.` 和重复分隔符，保留 `..`，不同链接拼写可能分别读取。嵌套路径仍相对进程工作目录，保留 System.CommandLine 逐行分词、引号、整行注释和 BOM 识别。

每次调用最多累计读取和展开 8 MiB 文件字节、65,536 个文件内分词、4,096 次响应文件引用。字节包括 BOM 和注释，分词包括嵌套的 `@文件`。顶层、空文件和缓存命中都按次计入引用，重复展开也重计相应字节和分词。三项分别限制长行、密集短参数和空文件反复引用，仍允许两次引用同一条 1,500 层的普通短路径链。超限按用法错误返回 2。`--staged-content` 后以 `@` 开头的文件名仍按字面处理。`--` 后的命令行参数仍是路径筛选条件。

## v0.12.0 读取一个暂存文件

`gitrecent [--repo <目录>] --staged-content <路径>` 将索引中一个 stage 0 普通文件的原始 blob 写入管道或重定向文件。路径相对仓库根，大小写精确，不展开通配符、修订、路径魔法或链接。名称与选项相同时用等号。只允许附加 `--repo` 和 `--no-color`，不接受位置参数、查询、路径筛选、清单、JSON、静默或详细模式。终端和用法冲突退出 2。显式要求 JSON 时按原错误外壳报告 usage。原有清单仍只传路径。

- 本地对照用无 HEAD 仓库，给 a 暂存一行后改成三行。`git show :a` 给出一行，缺项报 128，但对 `git add -N` 的占位项也成功输出零字节。`git --literal-pathspecs ls-files --stage -z -- a` 给出模式、完整对象号、阶段、TAB、原路径和 NUL，缺项为空，目录可能命中多个后代。加 `--debug` 在同一次读取中检查 flags 的意向位 0x20000000，避免把意向和真正空文件混淆。调试记录不是稳定协议，无法识别时失败关闭。普通稀疏项即使标记 skip-worktree 仍取索引内容，按 Git 默认展开稀疏索引。
- 以 `git cat-file blob <完整对象号>` 为字节对照。产品通过 `git --no-replace-objects cat-file --batch` 只请求刚核实的一个完整对象号，同时验回显、类型、长度和终止符，避免替换引用、标签解引用和重新按路径查索引。禁用延迟抓取、Git 传输、可选锁、文件系统监视器。不读工作树文件，不用外部过滤、文本转换或 shell。依赖本地 Git 与可信仓库配置，不承诺和下一次查询共用快照。
- 0 含空文件，1 含冲突、Git 协议异常或写失败，3 含非法路径、目录、符号链接、子模块、非 blob 或超限，4 含索引缺项、意向添加或本地对象缺失，5 权限不足，124 单次 Git 超过 30 秒。沿用 64 MiB 查询保护，内容最多 64 MiB，另计批协议头尾。先核实再输出，写入中断仍需检查退出状态。按原约定清理被取消的 Git 进程。

### 清单的分配与验收

提交前查询和需要状态明细的净变化使用同一个 NUL 解析器。清单只存筛选后的结果路径，按 Ordinal 排序并去重，不保留每条变化的明细对象，也不构建带次数的第二份列表。历史清单保持触及次数排序。行模式继续在首字节之前检查所有换行，`--existing` 先完成全部类型检查，再使用同一份筛选结果输出。

用同一组 12000 条倒序改名记录对照明细投影和清单，逐字节核对 UTF-8 与 NUL。记录当前线程托管分配及耗时，包含解析、排序和内存写出，不包括 Git、文件系统和终端。计时受 JIT、GC 和调度影响，只断言输出相等且分配减少。

## v0.11.0 提交前的变更

每次显式选一个来源。默认查询仍看历史，`--net --range A..B` 仍比较两棵提交树。三个来源均返回仓库根相对的变更明细，也可导出相对调用目录的清单。

| 调用 | Git 对照与成本 | 来源与状态 |
|---|---|---|
| `gitrecent --staged` | `git diff --cached` 默认输出 HEAD 与索引的补丁，尚无提交时列出已暂存的新增 | `staged`，已暂存，默认 AMDT |
| `gitrecent --unstaged` | `git diff` 默认输出索引与工作树的补丁，可能读取文件判断内容 | `unstaged`，未暂存，按 Git 的已跟踪差异，含意向添加 |
| `gitrecent --untracked` | `git ls-files --others --exclude-standard` 遍历目录并按标准忽略规则排除，默认每行一个路径 | `untracked`，未跟踪，状态 `?` |

在空仓把 `app` 写成 `one\n` 后暂存，再写成 `two\n`，另建未跟踪的 `new`。两次 diff 加 `--name-status -z` 分别得到 `A\0app\0` 和 `M\0app\0`，ls-files 加 `-z` 得到 `new\0`。同一夹具的 `git --no-optional-locks status --porcelain=v2 -z` 一次返回含模式和对象号的 `1 AM ... app` 与 `? new`，默认可能合并未跟踪目录。需要总览时可直接用它。这里按需执行一次差异或枚举命令，另有仓库身份检查，避免只查暂存时为枚举未跟踪文件遍历目录。价值在于稳定的来源、筛选、错误和路径契约，不承诺比直接调用 Git 更快。

- 三者互斥，均拒绝 `--net`、`--range`、提交数量、作者、时间、第一父提交、分组和热力图。已跟踪差异沿用净变化的 `--status AMDRT` 与 `--renames`，R 需开启改名识别，未暂存查询不会纳入未跟踪的新名。未跟踪查询不接受这两项。Git 先处理仓库根相对的 pathspec，再按状态和 `--extensions` 筛选，按结果路径 Ordinal 升序。路径未匹配成功返回空集。
- 文本首行给出来源与数量，记录沿用净变化格式。`-q` 只写记录，`-v` 另列仓库根。`--json` 单对象沿用净变化外壳，以 `source` 替代 `range`。例如 `gitrecent --unstaged --json` 的 `result` 如下。

```json
{"repo":"/repo","source":"unstaged","renames":false,"status":null,"paths":[],"extensions":null,"change_count":1,"changes":[{"status":"M","path":"app","old_path":null,"similarity":null}]}
```

- `--files-only` 沿用清单互斥、换行检查和 `-0` 规则。删除保留旧路径，显式 `--existing` 才按磁盘普通文件过滤。以上例为准，暂存清单把 `app` 交给下游时读到的是当前的 `two\n`。不提取索引内容，不保证并发快照，不检查暂存字节。
- 使用非交互 Git、可选锁关闭、禁止延迟抓取和 Git 传输，禁用索引自动刷新和文件系统监视器。差异调用带 `--no-ext-diff --no-textconv --no-color --name-status -z`，枚举用 `-z`。仍须信任仓库配置和 Git 内容过滤器。不写索引或工作树。查询以 Git 能观察的变化为准，不深入嵌套仓库。
- 空结果 0，用法冲突 2，非法状态、扩展名、行清单含换行或双流超过 64 MiB 返回 3，缺失仓库或 Git 返回 4，权限不足 5，每个 Git 子进程超时 30 秒返回 124。差异范围内有未合并项时在状态和扩展名过滤之前返回 git_failed/1。未跟踪枚举独立于已跟踪冲突。仓库损坏、异常状态、非法 UTF-8、路径或 NUL 协议、可能漏项的 Git 诊断均失败，不输出部分清单。标准流失败返回 1，下游仍须检查退出码。
- Windows 和 Linux 原生验收用隔离仓库对照上述命令，覆盖无 HEAD、干净树、双重修改、忽略、增删改、改名、合并冲突、子目录、中文空格、减号和 Linux 换行路径。比对原始 NUL、索引和磁盘内容，另验资源预算、协议和负例。

## v0.10.0 两棵树的变更明细

`gitrecent --net --range base..topic --renames --status AMR --json` 比较解析后的两个提交。省略 `--files-only` 时输出变更明细，保留文件清单和原历史摘要两种调用。历史触及次数不参与状态判断，工作树、索引和中间提交不参与比较。空结果成功退出 0。

- 明细和带新选项的清单使用一次 `git diff-tree -r --no-commit-id --name-status -z --no-ext-diff --no-textconv --no-color`，后接改名策略、两个提交号和 `-- [pathspec...]`。默认 `--no-renames`，改名列为删除 D 和新增 A。显式 `--renames` 用 `--find-renames=50%`，以 Git 的 R 和相似度为准。受路径限定、候选数、Git 版本与配置影响，不能据此认定业务身份。M 含内容或可执行位变化，T 指类型变化（如普通文件变为符号链接），不枚举未变化项。原无筛选净变化清单沿用 v0.9 的 `--name-only` 及字节预算。
- `--status` 接受 AMDRT 中不重复的大写字母拼接，任意排列，取并集。例如 `--status MD`。空串、重复字母、未知值为 invalid_status/3。两项新选项均须 `--net`，含 R 须显式 `--renames`。净变化须有 `--range A..B`，不接受提交限定、分组或热力图。用法冲突退出 2。保留范围与资源错误、单个子进程 30 秒及双流合计 64 MiB 上限。损坏、未知状态和不完整的 NUL 记录即使被筛掉也按 git_failed/1 拒绝，不写半份结果。
- Git 先应用 pathspec，仅覆盖改名一侧时可能得到 A 或 D。随后按状态和 `--extensions` 同时筛选。按唯一结果路径 `path`（R 为新路径、D 为原路径）匹配扩展名并以 Ordinal 升序排列。明细路径相对仓库根。人类轨每条一行，状态和 JSON 引号路径间用 TAB，R 显示相似度及旧、新路径。默认首行给出数量，`-v` 另给端点，`-q` 只列记录，`--json` 优先。机器轨沿用外壳，成功时 `result` 包含 `repo`、`range`（expression、from_sha、to_sha）、布尔 `renames`、原文 `status`（省略为 null）、`paths`、规范化 `extensions`（省略为 null）、`change_count` 和 `changes`。每条含 `status`、`path`、`old_path`、`similarity`。仅 R 的末两项为原路径和 0–100 的整数，其余均为 null。无提交次数或截断标志。
- `gitrecent --net --range base..topic --renames --status R --files-only -0` 仅输出改名后的清单路径。沿用当前目录前缀、行模式换行拒绝、NUL 无损输出和 `--existing` 当前普通文件检查。显式开启改名时不自动加入旧名。清单仍与 JSON、quiet、verbose 互斥。`--zero` 与 `--existing` 仅用于清单。
- 验证真实仓库的增改删、改名两端、类型变化、改后还原、正反向、路径筛选、特殊字节、空集，另用分块输入验证损坏记录和错误优先级。不查复制、不估算提交次数、不改索引或工作树。

## v0.9.0 两个版本的最终文件变化

`gitrecent --files-only --net --range base..topic` 比较两个提交的树。历史清单回答哪些路径被提交触及，净变化只列两个端点仍有差异的路径。先改后还原的文件会从净变化中消失。允许反向、分叉和相同端点，直接比较，不寻找共同祖先，不纳入未提交修改。

- v0.9 的 `--net` 须配合 `--files-only` 和 `--range A..B`。沿用清单互斥规则，另与 `--limit`、`--author`、`--days`、`--since`、`--first-parent` 互斥，组合错误在运行 Git 前按 usage/2 拒绝。三点范围、端点缺失或不可解析按 invalid_range/3 处理。清单不接受 JSON，旧摘要 JSON 保持。
- 两端分别解析为完整提交号，再执行一次 `git diff-tree --no-commit-id --no-renames --no-ext-diff --no-textconv --no-color -r --name-only -z A B -- [pathspec...]`。对照 Git 的两树比较，保留增删、模式变化、改名两端和 Git 链接路径，按仓库相对路径 Ordinal 去重升序。Git 处理路径筛选，扩展名过滤、`-0`、当前目录前缀、换行拒绝和 `--existing` 沿用现有清单。空清单退出 0。
- 比较使用严格 UTF-8 和 NUL 记录，丢失终止符、空记录和非法相对路径按 git_failed/1 失败。每次 Git 30 秒，范围两流合计最多 64 MiB。净变化不遍历历史，不适用候选提交上限。超限返回 range_too_large/3，超时返回 timeout/124，不输出部分清单。
- 历史清单仍用同一次日志查询。解析时按提交去重，按已选提交及扩展名计数，复用摘要路径排序，跳过全部提交和作者的存储。保留显式上限的多取一条和完整范围的候选保护。用同一合成日志对比旧摘要和清单路径结果、测量托管分配字节。分配量不代表端到端时延或常驻内存。

## v0.8.0 触及文件清单与大提交

- `gitrecent --files-only` 按现有 JSON `files[]` 顺序列路径，每条末尾一个 LF。与 `git log --name-only` 对齐，来自同一次查询和过滤，按 Git 原路径区分大小写去重，提交触及次数降序、同次数按路径 Ordinal 升序。空仓、空范围和过滤为空都成功且不写字节。默认只查历史，不做两棵树的净差异，也不按磁盘现状过滤。含已删文件，改名按 Git 实际列名，历史旧名可能已不存在。下游读取的是当前工作树，缺失、链接和目录按下游自身规则处理。
- 保留 Git 的 `/` 分隔。清单在原路径前加从进程当前目录到工作树根的相对前缀（同目录省略，跨盘用绝对根，单独的文件名 `-` 输出为 `./-` 以兼容下游），从子目录或别处传 repo 也能交给同一目录的下游。pathspec 和 JSON 路径继续相对仓库根。默认清单不展开路径、不检查文件存在性。行模式遇 CR 或 LF 在写出前退出 3，提示用 `--files-only -0`。与 `git ls-files -z` 同样，`-0` / `--zero` 为每条路径追加一个 NUL，原样保留空白、中文、换行、引号等，重定向为无 BOM UTF-8。
- `--existing` 在历史路径去重后仅保留当前工作树中的普通文件。只查元数据，既不检查是否仍受跟踪，也不保证随后仍然可读。允许同名重建的未跟踪普通文件，不发现历史以外的未跟踪文件。跳过缺失、目录、FIFO、设备、工作树根以下任一分量为链接或 Windows 重解析点的路径。检查与消费之间无锁，无法防并发替换。元数据访问被拒时退出 5，其他读取失败退出 1，写出前完成所有检查，避免残缺清单。
- `--zero`、`--existing` 须与 `--files-only` 同用。清单不与 `--json`、quiet、verbose、group、heatmap 混用；不兼容组合在启动 Git 前用 usage/2 拒绝。未启用清单时沿用原默认输出、JSON 字段、范围截断与过滤语义。原有查询示例外增加 `gitrecent --files-only` 和 `gitrecent --files-only -0` 的逐字测试。
- `rev-parse --show-toplevel` 只剥离一个协议 LF（Windows 兼容一对 CRLF），Unix 路径末尾的 CR、LF、空白必须保留。核过 Gitwhy，现仅这两个产品需要该处理，未满足规范 §5 三工具提取条件。测试共用相同边界，各产品保持独立进程治理。
- 并发按块严格解码两流，分行解析日志，不缓存整份字节和整份解码文本，不为大提交创建整份拆行数组。保留结果仍占用与命中记录和路径数量有关的内存，无恒定内存承诺。普通模式不加日志总量上限；Git 单行最多 67108864 个 UTF-16 码元，非日志命令成功输出最多保留 65536 个码元，协议异常按 git_failed/1 处理。诊断只保留前 65536 个码元并标识截断，丢弃部分仍严格验证。范围继续按原始字节计 stdout 与 stderr 合计 64 MiB、100000 个完整范围候选、每次 Git 30 秒。不交付部分结果。
- 验收含真实仓库特殊根与路径、过滤/改名/删除、单次 log、UTF-8 跨块与损坏尾部、完整范围与超限对照。另用相同批量夹具测普通和范围的输出一致性及资源消耗。字节管道举例见[手册](../user/tools/gitrecent.md)。

## v0.7.2 日常帮助

在选项前展示最近提交查询，注明 Git 仓库和引用要求。前 15 行提供首条实际调用，完整参数继续可查。原有命令、数据输出和退出码不变。

## v0.7.1 兼容补丁

普通文件重定向及双流合写保留实际写入顺序。

## 1. 一句话定位

查看近期提交、作者和文件变更，并按条件筛选。只读查询一个 Git 工作树，支持两点范围摘要、两端净变化和提交前清单。

## 2. 命令面

```
gitrecent [options] [repo] [--] [pathspec...]
gitrecent [--repo <目录>] --staged-content <路径>
gitrecent --completion <bash|zsh|pwsh>
gitrecent --man
```

入口形态论证（conventions §1.1）：gitrecent 只有一个核心动作——"给出近期变更摘要"，没有相互独立的操作或工作流，故采用**平坦式**（无子命令）。`repo` 是名词参数；`pathspec` 是过滤范围；选项只修饰范围与输出形态。外部 pathspec 建议以 `--` 分隔，避免与 flag / `repo` 混淆（conventions §1.1）。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 当前分支 `git log` 摘要：提交列表、作者计数、文件触及计数；`--limit` / `--days` / `--author`；工作树路径；双轨输出 | 最小可用集 |
| v0.2（已发布） | `--since` 原始 git 时间串；可选路径过滤（`repo` 之后的位置参数或 `--` 后的 pathspec）；`--first-parent` | 已发布 `gitrecent-v0.2.0` |
| v0.3（已发布） | `--group directory`：把触及文件按仓库相对路径的第一段目录聚合（只读分组，不是 gitk） | 已发布 `gitrecent-v0.3.0` |
| v0.3.1（已发布） | 无新 flag。log 用 NUL 分隔并按字节反引用 C 引用；引号内原样 Unicode 与转义字节按严格 UTF-8 合并；无提交且 `for-each-ref` 没有引用诊断才算空仓，损坏引用是 `git_failed` | 已发布 `gitrecent-v0.3.1` |
| v0.4（已发布） | `--extensions <csv>`：先按原有 limit/time/author/pathspec 做那一次 `git log`，再过滤各提交的文件；提交、作者、文件与 `--group directory` 都从过滤后的同一序列汇总 | 已发布 `gitrecent-v0.4.0`。不补抓提交凑 `--limit`；未指定时字段缺省，无文件提交仍保留 |
| v0.5（已发布） | 布尔 `--heatmap`：对已经选出、并经过 `--extensions` 过滤的同一提交集合按作者日期的原偏移日历日计数 | 已发布 `gitrecent-v0.5.0`。每提交一次；不补窗口、不再查 git；未传 flag 时字段缺省 |
| v0.6（已发布） | `--range A..B`：`reachable(B)` 减去 `reachable(A)`。端点交给 `git rev-parse --verify --end-of-options <端点>^{commit}`，日志只带确认后的 OID。未写 `--limit` 时取完整范围且 `limit` 为 null；显式 limit 多取一条判断 `truncated` 后再截取，然后才做扩展名过滤。完整范围最多 100000 个候选提交，范围查询 stdout/stderr 合计最多 64MiB，超时仍为 30 秒。超限 `range_too_large` / 3，不输出半截摘要 | 不重做日期、作者、first-parent、pathspec、扩展名、目录分组和 heatmap；它们仍消费这一次 log 的同一候选集合 |

| v0.6.1（历史版本） | 无新 flag。使用无BOM UTF8 writer；当时的捕获管道验证不能证明真实控制台。CP936屏幕问题由0.7修复 | 只修入口输出装配，结束恢复原 writer、保留底层句柄；不改变 stdin、控制台代码页、查询、JSON字段与退出码；旧0.6.0标签保持 |

v0.6 兼容：不传 `--range` 时，默认仍是 10 条，`--limit` / `--days` / `--since` / `--author` / `--first-parent` / `--group` / `--extensions` / `--heatmap` / `[repo]` / pathspec 的语义、退出码与人类轨布局与 v0.5 一致。当前 `--json` 的 `version` 为 `0.13.1`；既有字段含义不变，且**不**出现 `range`。不传 `--heatmap` 时仍不出现 `heatmap`。`--extensions`、`--group directory` 与 `--heatmap` 都只消费**已经选出的**那一次 `git log` 结果，禁止第二套 `git log`。范围模式也是这一次 log，不在过滤之后为了凑满 `--limit` 再查。

后续扩展**不得**把 gitrecent 做成 gitk 或交互式历史编辑器；任何写操作若将来出现，必须带 `--dry-run`。本版**不做写操作**。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--staged-content <路径>` | 只向管道或文件输出一个索引普通文件，可用 `--repo <目录>` 指定仓库 |
| `--net` | 配合 `--range A..B` 比较端点，可选 `--files-only` |
| `--staged` / `--unstaged` / `--untracked` | 分别查询暂存、未暂存或未跟踪变化，一次选一种 |
| `--renames` | 净变化或已跟踪差异按 Git 相似度识别改名 |
| `--status AMDRT` | 净变化或已跟踪差异按状态集合筛选 |
| `--files-only` | 默认仅列历史触及路径，相对当前目录，默认 LF 结尾 |
| `--existing` | 清单仅列当前工作树中仍是普通文件的路径 |
| `-0, --zero` | 为清单中每条路径追加 NUL，替代 LF |
| `--json` | 机器轨输出（见 §4） |
| `-q, --quiet` | 只输出结果本身：仅文件排行 `count<TAB>path`，无表头 |
| `-v, --verbose` | 详细模式：提交行用完整 sha、完整 ISO 时间、`Name <email>`，并在每条提交下列出文件 |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h` / `--help` / `-V, --version` | 短帮助 / 完整帮助 / 版本 |
| `--completion <bash\|zsh\|pwsh>` / `--man` | 单独生成补全脚本 / 完整手册，不查询仓库 |

本工具无修改系统状态的操作，故不提供 `--dry-run`。

### 2.2 参数与行为

#### `[repo] [--] [pathspec...]` — 工作树与可选路径过滤

对一个 Git 工作树做只读摘要。省略 `repo` 则使用进程当前目录。可以是工作树根，也可以是工作树内任意子目录（解析为 `git rev-parse --show-toplevel`）。

```bash
gitrecent                                # 当前目录所在仓库的近期摘要
gitrecent --days 7 --json                # 近 7 天变更的机器轨摘要
gitrecent --since "2 weeks ago" --json   # 用 git 能懂的时间串截断
gitrecent --first-parent                 # 只沿第一父提交走合并历史
gitrecent -- README.md                   # 只看触及该路径的提交
gitrecent --group directory --limit 5    # 按顶层目录聚合触及文件
gitrecent --extensions cs,md             # 只保留这些扩展名的文件变更
gitrecent --heatmap --json               # 已选提交按作者日期的日历日计数
gitrecent --range base..topic --json     # 两个修订之间的提交摘要
```

范围选项：

| Flag | 默认 | 规则 |
|------|------|------|
| `--limit N` | 10；与 `--range` 同用且未显式给出时不套用默认，`result.limit` 为 null | 显式给出时仍是 **1–1000**；越界 → `error.code="invalid_limit"`，退出码 **3**。范围模式下未写本项则查询完整范围，不能暗中改成 10 |
| `--days N` | 省略（不按日期截） | 映射为单个参数 `git log --since=N days ago`，与 `--limit` 同时生效；范围 **1–36500**；越界 → `error.code="invalid_days"`，退出码 **3**。上界只约束本工具；窗口由本机 git approxidate 解释（过大的 N 可能落到 git 无法表示的时间并得到空列表，仍是退出码 0） |
| `--since S` | 省略 | 原样交给 `git log --since=`（git approxidate：如 `2 weeks ago`、`2024-01-01`、`yesterday`）。本工具**不**二次解析。空白串 → `error.code="invalid_since"`，退出码 **3**。git 因该时间串非零退出 → `error.code="git_failed"`，退出码 **1**（部分 git 版本会吞掉无法识别的串并成功）。含空格的时间串须作为**一个**参数（加引号） |
| `--author S` | 省略 | 原样交给 `git log --author=`（Git 子串/正则语义，**无 `me` 别名**） |
| `--first-parent` | 关 | 传给 `git log --first-parent`：合并提交只沿第一父提交。默认关闭（与 v0.1 / 默认 `git log` 一致） |
| `--group MODE` | 省略（不分组） | 只接受 **`directory`**（Ordinal 精确匹配）。把选定提交触及的文件按仓库相对路径的**第一段目录**聚合，见下「目录分组」。省略时人类轨不加 directories 段，JSON `group`/`groups` 为 `null`（v0.2 布局兼容）。其它值（含空白、`heatmap`、`extensions`）→ `error.code="invalid_group"`，退出码 **3** |
| `--extensions CSV` | 省略（不过滤扩展名） | 逗号分隔的扩展名。各项 trim，允许一个前导点，规范化为小写 `.ext`，按首次出现去重。指定后只保留文件名扩展名匹配的路径，并删掉因此没有任何文件的提交。见下「扩展名过滤」 |
| `--heatmap` | 关 | 布尔开关。对过滤后的同一提交集合按作者日期 `%aI` 的原偏移日历日计数。见下「按日计数」 |
| `--range A..B` | 省略（最近 `--limit` 条，默认 10） | 只接受**一个**两点范围，两端都非空。历史查询取 `reachable(B)` 减去 `reachable(A)`，显式 `--net` 时直接比较两端提交的树，**不**要求 A 是 B 的祖先。见下「两点范围」 |

`--days` 与 `--since` **互斥**：同时给出 → `error.code="usage"`，退出码 **2**（尚未 spawn git）。`--days` 是「最近 N 天」的糖；需要 git 原始时间串时用 `--since`。两点范围可以和 `--days` / `--since` / `--author` / `--first-parent` / pathspec 一起交给同一次 `git log`，组合语义就是 Git 自己的语义。

路径过滤：

- `repo` 之后的额外位置参数，以及 `--` 之后的 token，都是 pathspec，**按给出顺序拼接**后原样交给 `git log -- <pathspec...>`
- 省略全部 pathspec：不过滤路径（与 v0.1 相同）
- **单个位置参数且未写在 `--` 之后时仍是 `repo`**（v0.1 兼容）：`gitrecent src/` 表示「把 `src/` 当工作树位置」，不是「过滤到 `src/`」
- 当前仓库按路径过滤须写 `gitrecent -- src/` 或 `gitrecent . -- src/`
- 以 `-` 开头的 pathspec 必须放在 `--` 之后（否则视为未知 flag，`error.code="usage"`，退出码 **2**；已进入命令动作，`--json` 有 envelope）
- 不解释 git pathspec 语法（含 glob、`:(glob)` 等），也不把 pathspec 改成绝对路径
- 空的 `--`（后面没有任何 token）与未过滤相同

目录分组（`--group directory`）：

- 输入是**已经选出的**提交及其 `files[]`（同一份 `git log --name-only`），再按路径第一段聚合；**禁止**再 spawn 一次 git
- 路径以 `/` 或 `\` 分段（git `--name-only` 通常是 `/`）；第一段 = 第一个分隔符之前的部分
- **无斜杠的顶层文件**（`README.md`、`.gitignore`）归 **`_`**（写死；名为 `_` 的顶层目录与顶层文件同组，接受此碰撞）
- `.github/workflows/ci.yml` 的组名是 `.github`，不是 `_`
- 每组：`name`（第一段或 `_`）、`files`（组内唯一路径数）、`commits`（至少触及该组一个文件的选定提交数）
- 排序：`commits` 降序，同计数再 `files` 降序，再 `name` 的 Ordinal
- 可与 `--limit` / `--days` / `--since` / `--author` / `--first-parent` / pathspec / `--extensions` 同用：先按 git 条件选出提交，再按扩展名过滤文件，最后分组
- `-q` 仍只输出文件排行，不加 directories 块（quiet 语义与 v0.2 相同）

扩展名过滤（`--extensions`）：

- 在**任何** git 子进程之前校验。非法值 → `error.code="invalid_extensions"`，退出码 **3**，不 spawn git。选项存在但缺少值仍是用法错误，退出码 **2**（解析期，与其它缺值 flag 相同）
- CSV 按逗号拆开，各项 trim。允许恰好一个前导点；规范化为小写且带点的 `.ext`。`.CS`、`cs`、`.cs` 都是 `.cs`，按规范化结果的首次出现去重，保留该顺序
- 整段空白、空项、去掉一个前导点后为空、剩余部分含 `.`、路径分隔符（`/`、`\`）或 glob 字符（`*`、`?`、`[`、`]`）都是 `invalid_extensions`。不把这些交给 git
- 先执行原来那一次 `git log`（`--limit` / `--days` / `--since` / `--author` / `--first-parent` / pathspec 照旧，**不**把扩展名传给 git，也**不**为了凑满 limit 再查一次）
- 扩展名取文件名里**最后一个非首位、非末位的 `.`** 直到文件名结尾，与规范化列表做 OrdinalIgnoreCase 比较。文件名是 Git 路径按 `/` 分段后的最后一段；不把 `\` 当成分隔符（Unix 文件名里的反斜杠留在文件名中）
- `archive.tar.gz` 是 `.gz`；`.gitignore`、没有 `.`、以及 `.` 只出现在文件名末尾的路径没有扩展名
- 只删除过滤后文件列表为空的提交。未指定本选项时，原来就没有文件的提交保持原样
- 提交列表、作者计数、文件触及计数、`--group directory` 的组都从这同一份过滤后的提交序列生成。`repo` / `branch` / `head` 仍是仓库元数据，不随过滤改变
- 过滤后零条提交：退出码 **0**，列表为空（分组已指定时 `groups` 为 `[]`）
- 指定时 JSON 增加 `extensions`（规范化列表）。未指定时该字段缺省，不写 `null`

按日计数（`--heatmap`）：

- 输入是**已经选出并经过 `--extensions` 过滤**的提交序列，与作者计数、文件触及计数、`--group directory` 同源。每条提交计一次，与该提交的文件数无关；无文件提交只要还留在序列里就计一次
- 日历日取 `%aI` 中第一个 `T` 之前的原文。`2026-01-01T23:30:00-05:00` 归 `2026-01-01`，即使对应 UTC 已是次日。不换算 UTC，不换算本机时区，也不改 `committed_at`（仍是完整 `%aI`）
- 只输出计数大于 0 的日期，按日期字符串的 Ordinal 升序（零填充的 `YYYY-MM-DD` 即时间升序）。不填补 `--days` / `--since` 窗口里没有提交的日期
- 不把 `--heatmap` 传给 git，也不为了凑满 `--limit` 或补空洞再 spawn 一次 `git log`
- 各桶 `commits` 之和等于 `commit_count`。过滤后或空仓零条提交：退出码 **0**，`heatmap` 为 `[]`
- 未传本 flag：JSON **不写** `heatmap` 键；人类轨不加 heatmap 段
- 传入时 JSON 为 `heatmap: [{ "date", "commits" }, ...]`。默认与 `-v` 在全文末尾追加日期计数表（若有 directories 段，则在其后）。`-q` 仍只输出文件排行。同时给出 `--json` 时只写 JSON
- 可与现有过滤及 `--group directory` 同用。不新增 `--group heatmap`；`--group heatmap` 仍是 `invalid_group`，退出码 **3**
- 不画图形日历

两点范围（`--range`）：

- 只接受一个两点表达式 `A..B`。两端 trim 后都必须非空。三点（`A...B`）、省略端点（`A..`、`..B`、`..`）、同一值里再出现一组 `..`、以及重复 `--range` 都是 `error.code="invalid_range"`，退出码 **3**。缺值仍是用法错误，退出码 **2**
- 语法在任何 git 子进程之前判定。本工具不自写 revision 解释器：端点原样交给 `git rev-parse --verify --end-of-options <端点>^{commit}`（`ArgumentList`，不经 shell）。附注标签会被 `^{commit}` 剥到提交。支持分支、标签、提交以及 SHA-1 / SHA-256 全长 OID
- 解析成功后，同一次 `git log` 只追加已确认的 `<to-oid> --not <from-oid>`。不再把用户写下的范围表达式传给 log
- 语义是 Git 的 `reachable(B) \ reachable(A)`。A 不必是 B 的祖先；反向范围、分叉两边都按这个差集。同端点得到空集合，退出码 **0**
- 端点跑过 git 仍不能解析成提交（未知引用、blob、tree）→ `invalid_range` / **3**。这一步之前的仓库身份检查不变：路径不存在、不是工作树、找不到 git 仍是 **4**；权限 **5**；超时 **124**；其它 git 失败仍是 **1**
- 未写 `--limit`：`-n` 取 100001。解析后超过 100000 条候选 → `error.code="range_too_large"`，退出码 **3**，不输出看起来完整的摘要。成功时 `result.limit` 为 null，`range.truncated` 为 false
- 显式 `--limit N`：`-n` 取 N+1。多出来的那一条只用来把 `truncated` 设为 true，然后丢掉，**再**做 `--extensions`。不为了在过滤后凑满 N 再查一次。`truncated` 描述的是扩展名过滤之前还有没有候选
- 范围查询的 stdout 与 stderr 合计最多 64MiB。读取按块累计，超限立刻结束**本次** git 进程并返回 `range_too_large` / **3**，禁止先读完再判断。既有 30 秒超时不变
- 日期、作者、`--first-parent`、pathspec 与范围一起交给这一次 log。`--group` / `--extensions` / `--heatmap` 仍从截取后的同一候选集合计算
- `repo` / `branch` / `head` 仍是当前工作树身份，不能拿去冒充范围终点。JSON 在开启时增加 `range`：`expression`（用户写下的表达式）、`from_sha`、`to_sha`、`truncated`。未开启时不写该键
- 人类轨在 head 之下增加 `range` 与 `status`（`complete` 或 `truncated`）。`-q` 仍只输出文件排行。空范围成功，列表为空

输入来源：

- 给出 `repo`：必须存在且为目录；Windows 上同时接受 `/` 与 `\`
- 省略 `repo`：使用 `Environment.CurrentDirectory`
- 以 `-` 开头且不是单独 `-`、也不是 `--` 之后的参数视为未知 flag；真实目录名以 `-` 开头时请写 `./-dir`
- v0.1 **不**把 `-` 当作 stdin；v0.3 仍不做 stdin

Git 调用（I/O，不是纯函数）：

- 通过 `ProcessStartInfo` + `ArgumentList` spawn 本机 `git`，不经 shell，不引 LibGit2Sharp
- 固定注入 `-C <repo> -c core.quotepath=false -c i18n.logOutputEncoding=utf-8`。`quotepath=false` 避免把非 ASCII 字节写成八进制；`logOutputEncoding` 覆盖仓库或用户配置，保证提交说明按 UTF-8 输出。引号、反斜杠和控制字符仍会被 Git 用 C 字符串引用，解析时按字节反引用再 UTF-8 解码
- 子进程环境只追加 `GIT_TERMINAL_PROMPT=0`、`GIT_OPTIONAL_LOCKS=0`、`GCM_INTERACTIVE=Never`，不修改用户环境
- stdout/stderr 按 **UTF-8** 解码
- 子进程超时 **30s** → 退出码 **124**
- 未传 `--range` 时日志格式不变：`git log --pretty=format:%H%x00%an%x00%ae%x00%aI%x00%s --name-only -n <limit> [--since=...] [--author=...] [--first-parent] [-- <pathspec>...]`
- 传入 `--range` 时，先对每个端点执行 `rev-parse --verify --end-of-options <端点>^{commit}`。log 变为同一 pretty 格式，`-n` 为显式 limit+1 或 100001，并在 pathspec 之前追加 `<to-oid> --not <from-oid>`。范围查询的 stdout/stderr 合计超过 64MiB 即终止该进程
- 字段分隔符是 NUL（`%x00`）。作者名、邮箱或主题中的 Unit Separator 仍属于原字段
- `--days N` → 单个参数 `--since=N days ago`；`--since S` → 单个参数 `--since=S`
- 有 pathspec 时在选项之后插入 `--`，再逐个追加 pathspec（避免被 git 当成修订）
- 默认跟随 `git log`（当前分支）。**不传** `--first-parent` 时行为与 v0.1 相同（**不**加 `-m`）。合并提交常无文件列表，对应 `files` 为空数组
- 尚未产生任何提交的仓库：`symbolic-ref HEAD` 成功，`rev-parse --verify HEAD` 的 stderr 整段只是 `Needed a single revision` 或 `does not have any commits yet`，且只读 `for-each-ref --format=%(objectname)` 没有对象、没有诊断时成功，空列表，`head` 为 `null`。`verify` 正文里再混有其它诊断，或 `for-each-ref` 报告损坏引用，都是 `git_failed`，不得当成空仓。`bad object`、空 stderr 同样不是空仓

以下示例使用仓库 `C:/src/sample`。第一次提交在 `config/app.toml` 中设置日志目录和超时时间，第二次提交只修改第一行的日志目录。

成功时人类轨（默认）来自同一 `RecentSummary`：

```
repo       C:/src/sample
branch     main
head       d1b228e
commits    2
authors    1
files      1

commits
d1b228e  2026-09-17  林舟  fix: 修正日志目录路径
709d0e9  2026-09-16  林舟  feat: 配置日志目录和超时时间

authors
2  林舟 <lin@example.com>

files
2  config/app.toml
```

缺省（无 `--group` 且无 `--heatmap`）到 files 为止。`--group directory` 时在 files 之后追加：

```
directories
2  1  config
```

directories 段：左列 commits、中列 files、右列组名。

`--heatmap` 时在全文末尾（directories 段之后，若有）追加：

```
heatmap
2026-09-16  1
2026-09-17  1
```

heatmap 段：左列日历日，右列该日提交数（右对齐）。只列非空日期，升序。未传 flag 时没有这段；过滤后没有提交时只有段标题、没有数据行。`-q` 不加这段。

- `repo`：`git rev-parse --show-toplevel` 原样
- `branch`：`git rev-parse --abbrev-ref HEAD`
- `--range` 时在 `head` 与 `commits` 之间增加两行：`range` 是用户写下的表达式，`status` 为 `complete` 或 `truncated`。未传 `--range` 时没有这两行
- `head`：当前 `HEAD` 完整 sha 的短 7 位；无提交时为 `-`。它描述仓库身份，不是范围终点
- 默认提交行：短 sha、作者日期的日历日（`%aI` 的 `T` 之前）、作者名、subject
- `-v` 提交行：完整 sha、完整 `%aI`、`Name <email>`，随后缩进两空格列出该提交文件
- `-q`：只输出文件排行，`count` + TAB + `path`，无表头；无文件时 stdout 为空
- 作者按 name+email 聚合，计数降序，同计数再按 name、email 的 Ordinal
- 文件按「被多少条选定提交触及」计数（单提交内重复路径只计一次），计数降序，同计数再按 path 的 Ordinal
- 仅当 `--group directory` 时，在 files 段之后追加 **directories** 段：两列计数（commits、files）右对齐，然后是组名。缺省不加此段
- 仅当 `--heatmap` 时，在全文末尾追加 **heatmap** 段。缺省不加此段；`-q` 即使传了 `--heatmap` 也不加
- 颜色只装饰标签/状态，无色时信息不丢失
- 人类轨**不**回显 `--since` / `--first-parent` / pathspec / `--group` / `--extensions` / `--heatmap` 这些查询开关本身（查询条件只在 `--json` 的 `since` / `first_parent` / `paths` / `group` / `extensions`；`heatmap` 数组是计数结果，不是开关回显）。`--range` 是例外：人类轨显示表达式和完整/截断状态，`-q` 仍然不显示

失败场景：

- `--limit` 越界 → `error.code="invalid_limit"`，退出码 **3**
- `--days` 越界 → `error.code="invalid_days"`，退出码 **3**
- `--since` 为空白串 → `error.code="invalid_since"`，退出码 **3**
- `--group` 不是精确的 `directory`（含空白串）→ `error.code="invalid_group"`，退出码 **3**
- `--extensions` 为空、空项、去掉前导点后为空、含内部点 / 路径分隔符 / glob 字符 → `error.code="invalid_extensions"`，退出码 **3**（尚未 spawn git）
- `--range` 不是单个两点范围，或端点不能解析为提交 → `error.code="invalid_range"`，退出码 **3**。语法错误尚未 spawn git
- 范围超过 100000 个候选提交，或该次范围查询的 stdout/stderr 合计超过 64MiB → `error.code="range_too_large"`，退出码 **3**，不写摘要
- `--days` 与 `--since` 同时给出 → `error.code="usage"`，退出码 **2**
- 路径存在但不是目录（作为 `repo`）→ `error.code="not_a_directory"`，退出码 **3**
- `repo` 路径不存在 / 空路径 → `error.code="not_found"`，退出码 **4**
- 目录存在但不是 git 工作树（含裸仓）→ `error.code="not_a_repo"`，退出码 **4**
- PATH 上找不到 `git` → `error.code="git_not_found"`，退出码 **4**
- `git` 子进程非零且不是「不是仓库 / 尚无提交」→ `error.code="git_failed"`，退出码 **1**
- 无权读仓库或执行 git → `error.code="permission_denied"`，退出码 **5**
- git 子进程超过 30s → `error.code="timeout"`，退出码 **124**
- 未知 flag、flag 缺值 → 退出码 **2**（解析期，人类轨写 stderr；`--json` 未成功进入命令动作时不保证 envelope）

### 2.3 stdin 批处理

v0.3 **不做** stdin / JSONL 批处理。`repo` 省略表示当前目录，不是从 stdin 读路径列表。

## 3. 退出码表

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 已生成摘要、明细或清单，含空结果 |
| 1 | 一般性失败 | Git 查询或协议失败、已跟踪查询遇到未解决的冲突、文件检查或标准流失败 |
| 2 | 用法错误 | 未知 flag、缺值、来源或选项组合冲突 |
| 3 | 输入无效 | `--limit` / `--days` 越界、`--since` 空白、分组、扩展名或状态非法、`--range` 语法或端点无法解析、范围过大、行清单含 CR/LF、`repo` 不是目录 |
| 4 | 资源不存在 | `repo` 路径不存在、不是 git 工作树、git 不在 PATH |
| 5 | 权限不足 | 无权读该目录或执行 git |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | git 子进程超过 30s |

v0.6 实际可能出现的退出码：0、1、2、3、4、5、124。`--range` 不新增退出码数字；过大与非法范围都是 **3**，用 `error.code` 区分。

## 4. JSON 输出

### 4.1 Envelope

只查看该文件最近一次提交，运行 `gitrecent --json --limit 1 -- config/app.toml`。

```json
{
  "tool": "gitrecent",
  "version": "0.13.1",
  "command": "gitrecent",
  "ok": true,
  "result": {
    "repo": "C:/src/sample",
    "branch": "main",
    "head": "d1b228ea858d46441b4281286d4a9094aa651026",
    "limit": 1,
    "days": null,
    "since": null,
    "author": null,
    "first_parent": false,
    "paths": [
      "config/app.toml"
    ],
    "commit_count": 1,
    "author_count": 1,
    "file_count": 1,
    "commits": [
      {
        "sha": "d1b228ea858d46441b4281286d4a9094aa651026",
        "short_sha": "d1b228e",
        "author_name": "林舟",
        "author_email": "lin@example.com",
        "committed_at": "2026-09-17T22:00:00+08:00",
        "subject": "fix: 修正日志目录路径",
        "files": [
          "config/app.toml"
        ]
      }
    ],
    "authors": [
      {
        "name": "林舟",
        "email": "lin@example.com",
        "commits": 1
      }
    ],
    "files": [
      {
        "path": "config/app.toml",
        "commits": 1
      }
    ],
    "group": null,
    "groups": null
  },
  "error": null
}
```

I/O / 用法失败（未形成摘要）：

```json
{
  "tool": "gitrecent",
  "version": "0.13.1",
  "command": "gitrecent",
  "ok": false,
  "result": null,
  "error": {
    "code": "not_a_repo",
    "message": "not a git work tree: 'C:\\Temp\\plain'"
  }
}
```

`--group directory` 成功时 `group` 为 `"directory"`，`groups` 为数组（可空）。示意：

```json
"group": "directory",
"groups": [
  { "name": "config", "files": 1, "commits": 2 }
]
```

平坦设计下 `command` 恒为 `"gitrecent"`。`committed_at` 取自 git `%aI`（作者日期，与默认 `git log` 一致）。

### 4.2 result schema

下表描述历史摘要。显式 `--net` 时人类轨与 JSON 共用 `NetSummary`，详见本文开头的 v0.10.0 变更明细。以下为一次仅有改名时的 `result` 示例，提交号为合成值。

```json
{
  "repo": "/work/example",
  "range": {
    "expression": "base..topic",
    "from_sha": "1111111111111111111111111111111111111111",
    "to_sha": "2222222222222222222222222222222222222222"
  },
  "renames": true,
  "status": "R",
  "paths": [],
  "extensions": null,
  "change_count": 1,
  "changes": [{"status": "R", "path": "new.cs", "old_path": "old.cs", "similarity": 100}]
}
```

| 字段 | 可空性 | 说明 |
|------|--------|------|
| `repo` | 否 | `show-toplevel` 路径 |
| `branch` | 否 | `--abbrev-ref HEAD` |
| `head` | 无提交时 `null` | `HEAD` 完整 sha |
| `limit` | `--range` 且未显式给 `--limit` 时为 `null` | 其它情况是实际使用的 `--limit`（默认 10）。null 表示完整范围，不是省略该键 |
| `days` | 未指定时 `null` | `--days`；与 `--since` 互斥 |
| `since` | 未指定时 `null` | `--since` 原样；与 `--days` 互斥 |
| `author` | 未指定时 `null` | `--author` 原样 |
| `first_parent` | 否 | 是否传了 `--first-parent` |
| `paths` | 否 | 交给 git 的 pathspec 数组；未过滤时 `[]` |
| `extensions` | 未指定时字段缺省 | 仅当传入 `--extensions` 时出现，值为规范化后的 `.ext` 列表。未指定时**不写该键**（不是 `null`） |
| `group` | 未指定时 `null` | 仅 `"directory"`；缺省 `null` |
| `commit_count` | 否 | `commits.length` |
| `author_count` | 否 | `authors.length` |
| `file_count` | 否 | `files.length` |
| `commits` | 否 | 见下表；过滤后可为 `[]` |
| `authors` | 否 | name+email 聚合 |
| `files` | 否 | 路径触及计数 |
| `groups` | 未分组时 `null` | `--group directory` 时为数组；每项 `name` + `files` + `commits`。0 命中为 `[]` |
| `heatmap` | 未指定时字段缺省 | 仅当传入 `--heatmap` 时出现。元素为 `date`（原偏移日历日）+ `commits`（该日提交数，每提交一次）。0 条提交为 `[]`。未指定时**不写该键**（不是 `null`） |
| `range` | 未指定时字段缺省 | 仅当传入 `--range` 时出现。`expression` 是用户写下的两点表达式；`from_sha` / `to_sha` 是 rev-parse 确认的提交 OID；`truncated` 在扩展名过滤之前判定。未指定时**不写该键**（不是 `null`）。`repo` / `branch` / `head` 仍是仓库身份 |

`commits[]` 元素：`sha`、`short_sha`（7 位）、`author_name`、`author_email`、`committed_at`、`subject`、`files`（字符串数组，可空数组）。

`authors[]` 元素：`name`、`email`、`commits`。

`files[]` 元素：`path`、`commits`。

`groups[]` 元素：`name`、`files`（组内唯一路径数）、`commits`（触及该组的选定提交数）。与人类轨 directories 段同源，禁止第二套 git log。

`heatmap[]` 元素：`date`、`commits`。与人类轨 heatmap 段同源，来自过滤后的同一 `commits[]`，禁止第二套 git log。各元素 `commits` 之和等于 `commit_count`。

指定 `--extensions cs,.MD` 时，上述对象另增 `"extensions": [".cs", ".md"]`。`commits` / `authors` / `files` / `groups` / `heatmap` 都已经按该列表过滤。未指定时没有 `extensions` 键。

指定 `--heatmap` 时另增例如：

```json
"heatmap": [
  { "date": "2026-09-16", "commits": 1 },
  { "date": "2026-09-17", "commits": 1 }
]
```

未指定时没有 `heatmap` 键。上面的成功示例未传 `--heatmap`，因此结果里不出现该键。

指定 `--range base..topic` 且未写 `--limit` 时另增例如：

```json
"limit": null,
"range": {
  "expression": "base..topic",
  "from_sha": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
  "to_sha": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
  "truncated": false
}
```

未指定时没有 `range` 键。上面的成功示例未传 `--range`，因此结果里不出现该键，`limit` 仍是数字。

历史摘要的人类轨与 `--json` 轨共用 `RecentSummary`（conventions §3.1）。`extensions`、`heatmap` 与 `range` 仅在有值时序列化；`heatmap` 的值可以是空数组。`limit` 在完整范围模式下写 `null`。

### 4.3 错误码（error.code）

`usage` · `invalid_limit` · `invalid_days` · `invalid_since` · `invalid_group` · `invalid_extensions` · `invalid_status` · `invalid_range` · `range_too_large` · `not_a_directory` · `invalid_path` · `not_found` · `not_a_repo` · `git_not_found` · `git_failed` · `permission_denied` · `timeout`

## 5. 平台与编码规则

- 路径参数在 Windows 上同时接受 `/` 与 `\`；Linux/macOS 按 POSIX 路径
- 所有文本按 UTF-8 处理（conventions §4）；git log 解析器将 CRLF / CR 规范为 LF
- `core.quotepath=false` 且 `i18n.logOutputEncoding=utf-8`：中文等 Unicode 文件名与提交说明按 UTF-8 进入结果。Git 仍会引用引号、反斜杠和控制字符；同一对引号里可以混有原样 Unicode 与转义。解析器把未转义字符的 UTF-8 字节和反转义字节按严格 UTF-8 合并，`files` 里是仓库路径本身，不是带引号的转义文本。非法转义或孤立代理项是 `git_failed`
- Git 可执行文件名：`git`（Windows 上即 PATH 中的 `git.exe`）
- v0.3 只支持**工作树**；裸仓视为 `not_a_repo`
- 本机必须安装 Git；工具不捆绑 git

## 6. 非目标

- ❌ 不做 gitk / TUI / 分页浏览 / 交互式历史
- ❌ 不做交互式 rebase、commit、push、reset、checkout、stash 或任何写操作
- ❌ 不做 LibGit2Sharp / libgit2（AOT 与原生库负担；本工具是进程调用 + 文本解析）
- ❌ 不做图形日历 / 贡献图；`--heatmap` 只输出非空日期的计数
- ❌ 不为 `--heatmap` 追加 `git log`、不填补 `--days` / `--since` 空洞、不把作者日期换算成 UTC 或本机时区
- ❌ `--group` 只接受 `directory`，不接受 `heatmap`，也不按扩展名再分组（扩展名是文件过滤，不是分组键）
- ❌ 不做裸仓、`--all` 全引用、blame、`gitwhy`
- ❌ 不做 stdin 路径列表 / JSONL 批处理
- ❌ 不做三点范围、省略端点、多组范围，历史模式不把范围当成日期窗口或两棵树的净 diff
- ❌ 不自写 revision 语法解释器；端点只交给官方 `rev-parse --verify`
- ❌ 超限不返回截断结果来冒充完整摘要；不为凑满 `--limit` 在扩展名过滤后再查一次 git
- 使用 `--man` 和 `--completion` 生成手册和补全，`--help` 和手册均列出退出码。

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 解析 | 2.0.10 | ConsoleAppFramework | 与 pathx/whichx/timex/jsoncheck 同一官方库；Microsoft Learn 确认 trim-friendly / AOT-capable | ✅ |
| System.Text.Json | envelope 源生成序列化 | 运行时自带（.NET 10） | Newtonsoft.Json | 禁反射序列化；`JsonSerializerContext` 源生成 | ✅ |
| 本机 `git` | 仓库查询（I/O） | 用户环境 | LibGit2Sharp | 使用进程调用与文本解析；无额外原生库 | N/A（外部进程） |

无第三方 Git 库。测试依赖（xunit 等）不入发布物。不抽取 gitwhy 的 Git 调用层（产品独立；conventions §5）。

## 8. AOT 发布配置（C# 线）

csproj 采用 [conventions.md §9.2](../conventions.md) 标准模板（`PublishAot` + `InvariantGlobalization` + `StripSymbols`）。`InvariantGlobalization` 已在 `Directory.Build.props` 全局启用。AOT 不支持交叉编译，各 RID 在对应平台编译（CI 矩阵见 conventions §11）。

| RID | 产物命名 |
|-----|----------|
| `win-x64` | `gitrecent.exe` |
| `linux-x64` | `gitrecent` |

体积与冷启动预算见 conventions §9.3。`JsonOut.ToolVersion` 与 csproj `<Version>` 必须同为 `0.13.1`。

## 9. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Gitrecent/` + `xutils-dotnet/tests/Gitrecent.Tests/`，挂入 `XUtils.slnx`（v0.1 已挂入，本版不改 slnx）
- 分层对齐 conventions §14：`Program.cs` 纯入口 + `Cli/` + `Cli/Commands/RootCommand.cs` + `Cli/GitProcess.cs`（I/O）+ `Core/GitLogParser.cs`（纯函数）+ `Output/` + `Docs/`；目录不映射命名空间
- Git 是 I/O：spawn 与编码在 `GitProcess`；解析与聚合在 `GitLogParser`（NUL 字段分隔、C 引用反引用）；禁止把 `git log` 当成纯函数去 mock 掉真实进程路径
- `--` 分隔在入口拆开（对齐 runx/timex）：`--` 之后全部是 pathspec，不交给 System.CommandLine 当 flag
- 命令级 golden：人类轨与 `--json` 轨双覆盖；`--help` 每条示例均有对应测试（§2.2 九条，含临时仓库上的 `gitrecent --group directory --limit 5`、`--extensions cs,md`、`--heatmap --json` 与 `--range base..topic --json`）；命令级 Git 用例都在**隔离的临时真实 git 仓库**上跑（空的全局/系统配置、空模板、空 hooks，清掉 `HOME` / `GIT_DIR` 等继承变量，不读用户 Git 配置），含 `--since` 日期截断、路径过滤、`--first-parent` 合并线、`--group directory` 顶层 `_` 与第一段聚合
- 两点范围：同端点、反向与非祖先、分叉与合并、附注标签、非法端点、SHA-256、超过十条的默认完整范围、显式 limit 的边界与截断、过滤后为空、特殊 pathspec、提交数与输出字节上限、范围 log 超时。旧命令不出现 `range`，默认仍是 10 条。Git 行为测试不得往 xutils 本仓提交
- 扩展名：纯函数覆盖大小写、点文件、多重后缀、反斜杠不分段；临时仓库覆盖混合提交、零匹配、limit 先于过滤、pathspec/group 组合、无选项仍保留无文件提交、非法值不 spawn、只执行原来那一次 `git log`
- 按日计数：纯函数覆盖跨偏移午夜（不换算 UTC）、同日多文件只计一次、无文件提交仍计数、空结果为 `[]`、不填补空洞、未传 flag 时字段缺省；临时仓库覆盖作者日期与提交者日期不同、空仓、扩展名滤空、与 `--group directory` 组合、quiet 仍只输出文件排行、`--json` 优先，以及有无 `--heatmap` 都只 spawn 一次原来的 `git log`
- 必测跨平台用例：Windows 路径 `/` 与 `\`；UTF-8 中文文件名；解析器吞 CRLF；分组同时接受 `/` 与 `\` 分段。扩展名只按 `/` 取文件名

## 10. v0.6 范围冻结

v0.6 交付两个修订之间的提交摘要：`--range A..B` 按 `reachable(B)` 减 `reachable(A)` 做一次有界 `git log`，再沿用现有扩展名、目录分组和按日计数。不覆盖 `gitrecent-v0.5.0`。三点范围、自写修订解释器、超限后的伪完整摘要、图形日历、裸仓、man/completion、写操作均不进入本标签。

## 11. v0.6.1 维护冻结

CP936 私有控制台实证0.6.0成功JSON/verbose、缺失路径人类/JSON和help输出非UTF8（五项0/5，退出码符合但内容损坏）。仅Main装配两个无BOM UTF8 writer，finally恢复、leaveOpen，不更改共享控制台编码或stdin。进程内命令测试调用内部Run；真实Main通过私有CP936子进程回归。既有完整契约在Windows/Linux完整solution、对应平台AOT专项矩阵、九help示例与原smoke重验；64MiB/100000/30秒默认边界另用受控helper实跑，明确区别真实Git。未引入新能力或依赖。

## v0.7.0 日常查询、帮助与终端契约

本包两任务为查看近期提交/作者/文件摘要，以及按时间、作者、路径、扩展名或两点范围缩小查询并分组。保持默认10条、limit1..1000、days1..36500/since互斥、物理--后pathspec和repo归属、扩展名只过滤已选提交、原作者偏移日期heatmap、range完整范围100000候选/64MiB/30秒子进程及truncated规则。JSON字段/退出码语义延续，不增历史编辑/网络抓取/分支写入、签名验证或stdin批处理；版本0.7.0。

### 终端和默认行为

先使用旧0.6.1实际产物保留CP936/65001的真CONOUT与UTF8捕获/文件对照，不能以原管道测试证明屏幕。入口最外层独占使用已验收XUtils.Cli.StandardStreams，stdout/stderr分别按句柄判断：真Windows终端Unicode，其余无BOM UTF8；保留底层句柄与原Console，读写失败1/简洁中文恢复，不改变宿主CP/模式。不配置stdin，查询输入来自argv/仓库；子Git继续关闭stdin、非交互、无shell启动。

默认repo当前目录，单一位置参数仍是repo，包括gitrecent、gitrecent.exe及其相对路径；解析时显式加入根标识，防止官方解析器把首repo误当程序名吞掉。后续位置参数和物理--后的token为原样pathspec，并保留顺序。不得为帮助或补全重写这些既有入口，也不把repo路径当批量stdin名称。

响应文件沿用System.CommandLine官方逐行分词、引号、空白行与整行#注释规则，识别BOM；嵌套文件名相对进程cwd，不改成父文件目录。一次解析用显式栈与活动路径检测循环、缓存规范化路径内容，深层嵌套不消耗递归调用栈；自引用/互引用、缺失、目录或非普通文件返回usage/2，--json下同源错误报告。同一打开句柄核定普通文件，合法文件链接保留；Unix非阻塞打开后拒绝FIFO/设备/目录，保留共享读建议锁。物理--后不展开响应文件，响应文件内--保留官方解析语义。查询/参数错误的人类提示给出恢复方式，机器轨沿用同一错误模型；解析期--json错误也核验，不漏出异常栈。

### Git与资源边界

继续使用成熟Git CLI及ProcessStartInfo.ArgumentList，修订先经rev-parse --verify --end-of-options解析确认OID，路径只放git log的--后。保留NUL字段/文件C引用反解码、一次log同源聚合和原超时/范围预算。先用合成仓库实际核验Git配置对固定格式/非必要外部程序的影响、非法或不可读repo、UTF8路径/元数据、两个输出通道及进程退出后管道边界；已复现违背只读摘要或固定格式契约的缺陷按成熟Git选项/系统API修复，保留原失败，不自造Git协议或一概禁用所有用户配置。新的规范错误分类补充须写清触发与旧/新行为；不改变合法范围、路径、过滤或日期语义。

所有测试仓库/作者/提交/路径/配置均合成并在私有目录，准备git commit时隔离全局/系统配置、hooks、templates与继承GIT_*注入；查询产品的既有Git语义不因测试隔离而擅自全面重写。替身Git只证明argv/环境/超时/输出边界，真实Git另覆盖路径与仓库语义。只结束自己创建的进程，不操作用户另开的Git。

### 帮助与离线接入

根定位“查看近期提交、作者和文件变更，并按条件筛选。”，短选项表、h/V中文及真实可跑例子，无envelope/历史/gitk对照/通用错误表重复。时间/路径/range适用限制在任务描述简明保留，完整错误/字段/标准/资源边界放man。原9条帮助功能流程保留测试，当前示例重新逐条消费。

新增平坦--completion <bash|zsh|pwsh>/--man，单独生成不读仓库/调用Git/执行候选/写profile；普通repo目录completion/man不被抢。不能与repo/pathspec或显式查询选项/--json混用，重复/false工件2拒绝，帮助/版本短路保留。三shell只用成熟目录/文件/枚举API，repo目录和pathspec的文件提示与实际归属一致；不执行修订或Pointer样查询做补全。Bash4+、zsh标准compinit、PowerShell7实际消费，宿主零候选回退、未实跑macOS和屏幕非BMP glyph限制按事实披露，不使用异常/假候选绕过。

### 验收固定

双平台完整.NET Release、NativeAOT零警告、原工具smoke和实际AOT当前全部示例/两任务/旧范围/过滤/目录/heatmap/合法与负例；Windows CP936/65001×native/pwsh真屏幕正负控制/中文作者主题文件/帮助/错误/独立双流与混合文件/UTF8精确管道文件/宿主CP模式；Git argv/非交互stdin/配置与严格输出/超时预算/取消或断管有界处理和自身两流写失败；三shell实际消费/实际man。
### v0.7.0 原生基线与修复裁决

使用隔离仓库复现本地 Git 配置对查询的影响。发送 SIGINT 后，验证本次启动的 Git 进程及其子进程均已退出。

按只读固定日志契约，log显式使用--no-show-signature、--no-ext-diff、--no-textconv、--no-color，禁用与摘要无关的外部签名/转换或终端修饰；不一概关闭用户Git配置。依据[Git config](https://git-scm.com/docs/git-config)与[Git log](https://git-scm.com/docs/git-log)官方参数；不提供签名验证能力。只设子Git LC_ALL=C保持诊断分类，不改宿主locale。双pipe原始字节并行读取，严格UTF8，不用U+FFFD掩盖无效数据；保持合法U+FFFD字符本身可用。损坏输出沿用git_failed/1，不输出半份摘要。

进程退出与双pipe共用原30秒CTS，范围原64MiB合计上限与100000候选上限不变，普通模式未新增字节阈值。到期关闭自己的pipe并结束自己启动的存活Git树；不按名称猜杀外部进程。Main仅为Ctrl+C注册当前Git清理，清理后仍沿用默认系统信号终止，不新增cancelled JSON/退出1语义。启动与登记用同一短锁防止CtrlC启动间隙漏掉新Git，最终输出前检查中断，不把被中断查询误报成功。

Windows旧bad|repo、NUL等非法仓库路径误报not_found/4，按conventions输入无效纠正为invalid_path/3，新增该错误码；合法路径/目录/普通缺失/权限仍分别按既有语义处理。File.GetAttributes保留真实权限/语法异常而不以Path.Exists的false吞掉错误。带--json的缺值解析错误旧版只有stderr，改为既有usage错误报告/2。上述触发、旧新行为和原始红证据明确，不将纠错称为完全无行为变化。
### 0.7 实施核实与边界（本版本事实）

旧安装0.6.1在CP936真实控制台帮助与中文不存在仓库诊断乱码，CP65001正常；旧Linux实际AOT复现配置log.showSignature调用外部签名程序、非法UTF8文件名/输出替换后成功、父Git先退出但后代持有管道超过原30秒，以及SIGINT后本次Git树仍活跃。原红证据保留于任务run，修复产物另命名，不混写旧证据。

0.7以StandardStreams独占整个Main的输出生命周期，不配置输入：本工具没有stdin查询能力。Git双输出流按原始字节并发读取，成功后严格UTF8解码；范围合计64MiB与每Git30秒预算保持，后者包含进程退出和双流EOF。退出父进程的后代不扫描重建归属；关闭本次管道使继续写管道的后代收到断管。CtrlC只清当前登记的Git树，并保留原系统信号退出类别，不新增cancelled报告。

帮助实际展示11条例子，保留原9条功能例的真实仓库测试，并增加3种补全生成与手册测试。补全读取固定选项和目录项，沿目录向上寻找.git标记定位pathspec根；不读Git配置文件、不调用Git、不猜修订或作者值。PowerShell公开原生API在零候选时可能回退宿主文件名，验收单列，不用非法空CompletionResult或替换全局TabExpansion2掩盖。

人类错误保留原始错误首行，增加一条对应恢复建议；JSON错误不附人类文本。解析缺值错误在--json下返回原usage/2报告，不启动Git。Windows非法字符与设备路径由4纠正为invalid_path/3，普通缺失4、权限5、非目录3保持。完整手册解释退出码、UTF8、Git配置边界与资源上限，-h不重复通用错误表。

补全实现依据[zsh官方Completion System文档](https://zsh.sourceforge.io/Doc/Release/Completion-System.html)：首个repo位置调用只列目录的_path_files -/，避免_files按file-patterns继续回退all-files；pathspec位置仍用_files -W就近工作树根。PowerShell零候选的宿主文件回退单列精确路径，不能把./--man冒充--man选项。

完整中文手册使用[GNU groff正式zh本地化宏](https://www.gnu.org/software/groff/manual/groff-man-pages.pdf)处理汉字换行，机器字段枚举加可断行空格；不改用户排版寄存器、不吞troff告警。验收使用Linux实际man -l默认排版，stderr必须为空；生成的roff依赖GNU groff的zh.tmac，Windows仅生成、不声称在Windows渲染。
