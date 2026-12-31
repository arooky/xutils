# runx — 跑一条命令并报告退出码、耗时与输出体积

> 版本：v0.14.0 · 技术栈：C#/.NET · 修订：2026-12-29

> 遵循 [docs/conventions.md](../conventions.md) 全局契约

## v0.14.0 一屏查看运行入口

沿用 [ripgrep 的分级帮助](https://github.com/BurntSushi/ripgrep/blob/master/GUIDE.md#L996-L999)，用 `runx -h` 回忆分隔符、预览、执行和记录风险，完整选项与退出说明见 `runx --help`。直接传 `-h` 时允许前后附带一个 `--no-color`。在解析响应文件或执行参数前只识别这三种完整参数序列，子命令、其他组合和 `--` 之后的命令参数保留原行为。短版面向 80×24 窗口，示例与风险提示在 60 列中文终端也应完整可读。

排查环境时先区分三种依据。Driftx 对照目录顺序，Whichx 给出当时的查找结果，Runx 比较实际输出与已采集的路径来源。以两个目录的同名程序互换顺序为反例，目录集合相同仍可改变首选。没有旧基线可用 `driftx verify` 检查当前要求，不能补齐上一次运行的路径。只比较 PATH 时，诊断中的工具和变量变化数保持 null。缺少运行上下文时，查找报告不能代替执行时的证据。

## v0.13.0 直接读懂两次运行的差异

`runx compare before after` 只需要两份已有记录。原实现把首差定位绑在 `--byte-diff` 上，还在两侧都没有上下文时省略整项。相同长度的文件即使被判为不同，用户仍需再读一次记录才能定位差异，也无法从报告得知缺少执行位置的证据。

沿用下文 GNU `cmp` 的实测取舍，普通比较默认定位首差，按原始字节从 0 开始计数，方便衔接 `runx output --offset`。两路独立计算。仅 `-q` 的文本仍只给结论，可在两个 v2 摘要不同时省去定位。普通比较在 v2 完整性校验的同一次读取中定位，公共前缀越长，逐块比较的工作越多。旧版 v1 长度不同时也要比较公共部分才能定位。缓冲区不随文件长度增长。比较不访问记录声明的命令或工作目录。

`--byte-diff` 继续接受。比较 JSON 总含两路 `byte_diff` 和 `result.context`。依赖可选字段的脚本应改看偏移与来源的值。两次都没采集时，两个来源和三项变化均为 null。没有主动传入报告时省略 `diagnostics`。命令、参数、路径和双流原文不进入摘要。查询失败也不显示私有目录名。`show`、执行输出与磁盘记录的结构不变。

验收以相同命令生成两份记录，历史退出码由 0 变为 7，等长 stdout 的第一个不同字节偏移为 65537，二进制 stderr 的偏移为 2。默认比较返回 1，未采集的上下文不作归因。仅耗时或上下文采集范围不同返回 0。核对两侧文件内容和修改时间不变、没有再次启动子程序，目录内未显式传入的无效报告不影响判定。

## v0.12.0 保留已有记录和中断现场

`--out` 每次只写一份新记录。若目录中已有 `stdout`、`stderr`、`run.json` 或 `.runx-incomplete`，返回 3（`invalid_out`），不启动命令，不替换已有目录项。JSON 的 `result` 为 `null`。其他名称不妨碍保存。没有覆盖选项。用固定目录反复写入的调用方需为每次执行分配新路径。记录格式仍为 v2，历史读取不变。

对照 .NET `File.Open(path, FileMode.CreateNew)`，首次创建返回可写句柄，再次创建同一文件抛出 `IOException` 并保留原内容。runx 采用同样的独占创建语义，还要在启动前一次检查四个名字，避免最后才发现 `run.json` 被占用。`--dry-run` 检查已有目录，但不抢锁、不创建文件、不预留名字。

Windows 在固定的目录中独占新建标记并复核其他名字，避免两次检查之间已有另一份记录发布。Unix 先取得目录的非阻塞排他锁，再相对该目录检查和创建。捕获使用独占新文件，命令启动前再次核对报告名。即使在执行期间出现同名报告，发布也必须拒绝替换。发生竞争或 I/O 故障时可能留下未完成标记和部分捕获。三个文件没有整体回滚保证。

**捕获与发布的边界。** 在 WSL 的 v9fs 挂载盘上，给已打开的临时捕获文件改名后，写入仍成功，但从原句柄查询长度可能返回 `ENOENT`。子进程已经运行，失败发生在生成报告、校验捕获时。直接以最终名称独占创建两路文件，始终使用原句柄完成写入、读尾段和摘要计算。只有 `run.json` 先写同目录草稿，刷盘并关闭后才发布。Windows 使用不覆盖的移动，Unix 使用 `linkat` 创建最终目录项再清理草稿，兼容不支持 `RENAME_NOREPLACE` 的挂载盘。无法建立硬链接时保留未完成状态，禁止退回覆盖式重命名。

准备、启动、捕获、校验和发布分别跟踪。错误码与退出码沿用原契约，诊断区分尚未启动、启动失败和已启动。不得根据缺失的 `run.json` 或空 `result` 推断可以重试。验收用同一 Linux 实物在本地盘、临时目录及挂载盘记录一次，核对两路内容、摘要、`show` 和启动计数，再验证同名冲突。用进程文件大小限额分别触发捕获和发布失败。

验收用计数子程序覆盖已有完整记录、单个保留名和中断标记，检查启动次数为零、目录项及内容不变。新目录启动一次，记录可回读。另测符号链接、硬链接、断链、同目录并发、预演后冲突及执行期间出现报告。

## v0.11.2 按实际目录处理上级路径

写入时逐级打开原始目录项。以 `--out step/../out` 为例，`step` 必须是已经存在的普通目录。若为符号链接、Windows 联接、普通文件或缺失项，命令在创建捕获和启动子进程之前返回 3（`invalid_out`）。合法的 `..` 回到已固定的父目录，在根处仍停在根。最后一个 `..` 之后的缺失目录仍可逐级创建。预演不创建目录，不保证实写时目录可用。

读取历史目录允许经过目录链接。Linux 使用系统 `openat` 按输入顺序解析目录并以 `O_PATH | O_DIRECTORY` 固定，后续标记、`run.json`、两路捕获和旧记录长度检查始终使用该目录。若 `step` 指向 `real/sub`，读取 `step/../out` 就查看 `real/out`。含 `..` 时 `output` 的 `record_dir` 保留可重新解析的绝对路径拼写。路径中普通文件充当目录返回 3，缺失目录返回 4。Windows 读取沿用系统完整路径规则。子项策略不变，`show` 可读取末段链接，`output`、`compare` 拒绝末段链接。

## v0.11.2 响应文件路径与展开限制

Unix 由系统按原路径顺序打开 `@jump/../args.rsp`。链接目录与 `..` 不能提前相消，普通文件后接 `/../` 也不会退回同名文件。Windows 沿用系统完整路径规则。只在一次解析内按区分大小写的路径缓存成功读取的内容。Unix 合并中间的 `.` 和重复分隔符，保留 `..`，不同链接拼写可能分别读取。嵌套路径仍相对进程工作目录，保留 System.CommandLine 逐行分词、引号、整行注释和 BOM 识别。

每次调用最多累计读取和展开 8 MiB 文件字节、65,536 个文件内分词、4,096 次响应文件引用。字节包括 BOM 和注释，分词包括嵌套的 `@文件`。顶层、空文件和缓存命中都按次计入引用，重复展开也重计相应字节和分词。三项分别限制长行、密集短参数和空文件反复引用，仍允许两次引用同一条 1,500 层的普通短路径链。超限按用法错误返回 2。命令行的 `--` 之后全部传递给子命令，不展开其中的 `@`。响应文件解析失败不会创建记录或启动子命令。

## v0.11.1 读取历史记录

`show`、`output` 和 `compare` 在解析 JSON 前严格解码整份 `run.json`，包括未知字段。新记录仍写 UTF-8。兼容旧读取器识别的 UTF-8 BOM 及带 BOM 的大小端 UTF-16、UTF-32。无 BOM 按 UTF-8 读取。1 MiB 上限按原文件字节数计算，包含 BOM。无效或残缺的编码一律返回 3（`invalid_record`），不回显原文，不提供部分结果。合法 U+FFFD 可正常读取。此规则适用于 v1 和 v2，捕获内容仍按原字节处理，`--tee` 仍用替换解码。

本机对照可将 `b'{"k":"\xff"}'` 或 `b'{"k":"\xe4\xb8"}'` 用 Python 写入 `bad.json`（字符串内分别为非法字节和残缺字符）。`json.load(open("bad.json", encoding="utf-8-sig"))` 正常时返回解析值，这两种输入均抛出 `UnicodeDecodeError`。Runx 沿用严格失败语义，用 .NET 内置解码器兼容上述历史 BOM，避免错误详情带出记录内容。

比较时，先固定两份记录的捕获句柄，再按 stdout、stderr 分别处理。v2 每侧在同一次顺读中计算 SHA-256、比较原始字节并按需分析首块。标记、长度、摘要任一检查失败都不返回部分结果。若后一目录缺失或无法读取，仍先核实前一份记录。v1 保留长度与版本复核，不推断摘要。任意外部并发改写仍不保证快照一致。

计量使用 `ComparisonReadTests`，Release 下每侧 4 MiB，合用两个诊断选项。比较一次后，计数流记录下一次比较读取的字节数和当前线程的托管分配。覆盖开头、末尾、相同与尾部损坏。验证每侧读取 4 MiB，合计 8 MiB，线程分配低于 256 KiB。计量包括完整性校验，排除元数据解析、磁盘、进程启动、首次缓冲租用和原生内存。异常路径可能为核对错误优先级单独复查前一份记录。

## v0.11.0 定位两路输出的首个不同字节

`runx compare before after --byte-diff` 只读两份已有记录，分别给出 stdout 和 stderr 在完整原始输出中的首差偏移。可与 `--text-diff`、成对的 Whichx 报告和 Driftx 报告合用。不重跑命令、不探测环境、不修改记录，也不展示命令、参数值、正文、字节值或摘要。

- 偏移与 `runx output --offset` 一致，从 0 开始，用 64 位整数累计。逐字节保留 NUL、无效 UTF-8 和换行差异。一边是另一边的严格前缀时取短流长度。相同流显示“内容相同”。静默文本只给总判定，详细文本另给记录版本。
- `--json` 优先于静默。自 v0.13.0 起，`result.stdout` 和 `result.stderr` 都包含 `byte_diff`，例如 `{"before_bytes":3,"after_bytes":3,"content_changed":true,"byte_diff":{"first_changed_offset":2}}`。内容相同则 `first_changed_offset` 为 null。行号仍只分析前 65536 字节，`prefix_equal` 和 `binary` 都可伴随有效偏移。
- 判定和退出码沿用下文比较契约。一致为 0，差异为 1，命令、参数和历史退出状态仍参与判定，耗时不参与。用法错误 2，无效或未完成记录、无效报告 3，缺记录或报告 4，权限不足 5，比较读写失败 10。失败不提供部分偏移。
- 每侧的比较缓冲至多 65536 字节，文本诊断共用首块。找到首差后停止定位，v2 继续校验至末尾。仅判定差异时，两个不同的摘要经完整核验后即可证明差异。摘要相同仍比较原始字节。保留标记检查、链接拒绝和同句柄读取，空间不随文件长度增长。使用 .NET 内置流和源生成 JSON，无新依赖。
- 验收覆盖空流、短读、首尾及 65535/65536 边界、超过 32 位的偏移、严格前缀、二进制、换行、双流独立变化、完整性失败、组合诊断、双轨隐私、帮助、补全和两平台实物。

本机 Linux x64 使用 GNU cmp 3.12 对照。在空目录执行 `printf abc > a`、`printf abd > b`、`printf ab > c`。`cmp a a` 静默返回 0，`cmp a b` 报第 3 个字符、第 1 行并返回 1，`cmp a c` 在 2 字节后报 EOF 并返回 1，`cmp a missing` 诊断缺文件并返回 2。Runx 沿用只定位首差的做法，后两种有效差异的偏移均为 2，缺记录按本工具契约返回 4。

## v0.10.0 离线运行环境诊断

对照 [Driftx 的差异报告](../schemas/driftx-output.schema.json) 和 [Whichx 的命令查找报告](../schemas/whichx-output.schema.json)，解释两次执行的环境差异和命令选择。沿用 `compare`，两类输入可独立使用或合并。只读显式指定的本地记录和报告，不枚举环境、不调用其他工具、不执行记录内容，也不访问报告中列出的路径。

```sh
runx compare before after --drift-report delta.json
runx compare before after --which-before left.json --which-after right.json --json
```

- `--drift-report FILE` 接收一份 `driftx diff --json` 输出。左侧对应 before，右侧对应 after，顺序由调用者保证。接受无变化或有变化（`not_identical`）的结果。核对范围、PATH 顺序和增删、工具和环境差异条目、操作系统与架构变化、范围缺口和一致性判定。保留原报告范围，范围外计数和变化为 null，缺口不等于确认不存在。仅转述上游比较，状态比较不能证明原值相等。
- `--which-before FILE` 与 `--which-after FILE` 成对传入，各接收一份 `whichx --json` 的 resolve 输出，接受成功或未找到（`not_found`）。逐侧核对查询名与对应 `argv[0]` 完全一致。选中项须为候选首项，未命中则无候选。报告的候选数只表示列出的数量。PATH 序号从 1 开始。仅按原字符串区分大小写比较路径，不做路径展开、查找或文件身份校验。记录的进程映像可能是解释器，显式路径可能只是推断，查找时点也可能不同，不把不一致推定为失败原因。
- 每个新选项最多一次，缺值、重复、配对不全或与执行选项混用按用法错误返回 2。先校验两份 Runx 记录，再依次读 Driftx、前后 Whichx。每份报告最多 1 MiB，UTF-8 可带 BOM 的单个 JSON 对象，深度上限 32，禁止重复属性、注释、尾逗号、JSONL 多对象和末段链接，按打开的文件句柄检查普通文件。沿用命令行响应文件规则。报告要求标准 envelope，校验诊断所用字段及其关系，忽略无关扩展，不认证来源。无效报告返回 3（`invalid_report`），找不到报告返回 4（`report_not_found`），权限不足 5，比较读写失败 10。失败无部分诊断。
- 成功读取后只增加 [result.diagnostics](../schemas/runx-output.schema.json)，不传对应选项就省略对应段。环境或查找变化不改变 `equal`、`ok`、退出码或双流比较。人类轨给出同源中文摘要，quiet 仍只给执行记录比较结论，JSON 优先。诊断模式两轨、详细输出和错误均不回显输入路径、命令、参数、环境变量名值、版本原文、捕获内容或上游消息。原始报告仍可能含秘密，需单独保护。
- `diagnostics.drift` 含 `scope`、`identical`、`os_changed`、`arch_changed`、`path_changed`、`path_reordered`、`path_added`、`path_removed`、`tool_changes`、`env_changes`、`env_state_only`、`scope_gaps`、`scope_mismatch`。后两项按上游报告列出范围代码，未报告时为空数组。`diagnostics.resolution` 的 `before`、`after` 各有 `found`、`candidate_count`、`path_index` 和 `matches_recorded_path`，未命中时后两项为 null，缺少记录路径也无法判断是否匹配。仅在前后命令名相同时给出 `selected_changed`，从未命中转为命中或反向均算变化，两边均未命中为 false，不同命令名为 null。
- 使用 .NET 10 内置 JSON 解析和现有源生成输出，不增加依赖。验收覆盖两类报告独用与组合、缺口及未命中、历史记录、脱敏、错误和长度边界、旧比较行为、帮助示例、补全与冒烟。

## v0.9.0 执行上下文与记录校验

定位是解释两次执行的结果为何可能不同。沿用 §2 的命令与退出码，新增执行选项 `--context`。默认不采集。示例 `runx --context --out before -- dotnet --version` 会启动程序并写入新记录，需使用没有冲突的目录。`show`、`output`、`compare` 均拒绝执行选项，绝不执行记录或访问其中声明的路径。

- `--context` 在 `result.context` 增加如 `{"working_directory":"/work","platform":"linux","executable_path":"/usr/bin/dotnet","path_source":"process_image"}`，`--out` 原样写入 v2。`show --json` 回读，执行和查看的人类轨用 `-v` 显示。路径可能敏感。保持 `--env` 单独显式请求且只输出到本次报告，记录不含环境快照、PATH 列表或尾段。
- `working_directory` 为启动前工作目录，无法取得为 null。`platform` 为 windows、linux、macos 或 other。参考 `System.Diagnostics.Process.MainModule.FileName` 读取已启动子进程的映像路径（`process_image`），可能为脚本解释器、启动器或已切换的映像，无文件身份认证。进程已退出、受限或 `--dry-run` 时仅把 argv[0] 显式给出的路径按启动目录作词法推断（`explicit_path`），不搜索 PATH、不检查文件存在性。无法确认时用 `unavailable` 和 null。采集失败不改变命令退出状态。
- 比较结果总是包含 `result.context`，如 `{"before_source":"process_image","after_source":null,"working_directory_changed":null,"platform_changed":null,"executable_path_changed":null}`。来源 null 表示该侧未采集。三项变化按原字符串 Ordinal 比较，缺值为 null，路径来源不同时也不判断映像路径变化。人类轨提供同一诊断。比较两轨均不显示路径原值。诊断不计入 `equal` 或退出码。两侧均无上下文时，五项均为 null。
- `show`、`output`、`compare` 在输出数据前统一检查 v1/v2。拒绝已知字段的重复定义（包括转义等价键）、非有限或负时长和超时时间、损坏上下文、状态冲突，均为 `invalid_record` / 3，不回显字段值。保留未知耗时 null 和历史舍入为 0 的毫秒数。执行参数的毫秒数达到 4294967295 时已超出定时器上限，启动前返回 3 和 `invalid_duration`。正常退出必须有整数退出码，0 对应 `ok=true` 与 `error=null`，非零对应 `ok=false` 与 `nonzero_exit`。超时与取消互斥，均要求退出码 null、`ok=false` 和对应的 `timeout` 或 `cancelled`，超时还要求 `timeout_ms` 有值。只认执行记录，不承诺能从显示串反推 argv。仍按 v2 整流验证两路 SHA-256，按前后顺序检查目录并固定句柄，比较时按流同步校验，未发布、权限和缺失分类不变。
- 采用 .NET 10 的源生成 JSON 和系统进程接口，无新增依赖。不重放、补写旧记录或采集进程环境。Windows/Linux x64 回归覆盖历史合法状态、重名和矛盾记录、短进程降级、上下文脱敏、完整捕获校验、帮助和实际示例。完整机器字段见[输出 Schema](../schemas/runx-output.schema.json)。

## v0.8.0 记录一致性与离线比较

运行一条命令并保存可验证的执行记录，也可直接比较两次执行的结果。以下为现行规则，后文历次版本说明保留当时的边界。

### 发布和读取

- 真实 `--out` 执行独占创建 `.runx-incomplete`。Windows 成功时按句柄删除标记。Unix 在目录锁内相对固定目录句柄操作标记。已有的空标记同样受保护。
- 从本次已刷新的捕获句柄计算原字节 SHA-256，关闭捕获后发布 v2 记录，最后移除标记。非零、超时和取消如常形成记录。启动、捕获、超限、发布失败或中途强制终止都可能留下标记和未配套文件。请保留现场，勿手动删除标记冒充有效记录。检查命令副作用后再决定是否换新目录执行。
- show、output 和 compare 在打开前与固定两路句柄后检查标记，拒绝未完成记录（`invalid_record` / 3）。兼容 v1，仅读长度验证其历史内容，同时复核记录防止并发换成 v2。v2 在返回报告、切片或导出任何原字节前从同一对打开句柄核验两路长度和摘要，时间与捕获总长度成正比，内存有界。output 与 compare 严格拒绝链接子项，show 保留末段链接读取语义。请在可信本地目录使用同版本读写，不保证旧工具遵守标记、任意外部并发篡改、断电持久性或跨目录同一时刻快照。无签名，无法认证记录来源或检测记录与捕获一起被伪造。

### 比较契约

`runx compare BEFORE AFTER [--byte-diff] [--text-diff] [--drift-report FILE] [--which-before FILE --which-after FILE] [--json] [-q] [-v] [--no-color]`。两个参数为已有目录，均只读。本机对照 Git 的 `git diff --no-index --quiet BEFORE AFTER`，相同静默返回 0，差异返回 1，缺文件同样返回 1 并给出诊断。Runx 默认给出中文结果，`-q` 仅输出结论，`-v` 增加记录版本。比较不打印命令正文、参数值、输出原文、摘要哈希或环境，不执行记录中的命令或访问其中的路径，无补丁、重跑或时间阈值。

[机器 Schema](../schemas/runx-output.schema.json) 的 `command=compare` 返回以下 result 字段。

- `equal` 仅在 `command_changed`（命令显示串）、`argv_changed`（按顺序、大小写和 token 边界比较）、退出码、超时或取消状态、任一路内容均无变化时为 true。`before` / `after` 含 `record_version`、`exit_code`、`timed_out`、`cancelled`、`duration_ms`。`duration_delta_ms` 为后减前，未知时为 null。耗时、记录版本、目录和超时设置不影响结论。
- `stdout` / `stderr` 含 `before_bytes`、`after_bytes`、`content_changed`。按原始字节比较，保留 CRLF、二进制与空流差异。默认提供 `byte_diff.first_changed_offset`（见文首）。仅 `--text-diff` 加入 `text_diff`，每侧至多检查前 65536 字节。严格 UTF-8 且无 NUL 时按 LF 分行，报告首个不同的行号（从 1 开始，含换行差别）。`status` 为 `equal`、`different`、`prefix_equal` 或 `binary`（无效文本），`first_changed_line` 无法确定时为 null，`truncated` 指前缀有截断。窗口末尾不完整的 UTF-8 字符不单独判为二进制。摘要不影响整流比较结论。
- 一致 0，`ok=true`。差异 1，`ok=false`，`error.code=different`，保留完整比较结果。用法或混执行选项 2，损坏或不完整 3，缺目录或记录 4，权限 5。以上通用码均不能表达非输入、非权限的读写失败，1 已表示有差异，因此比较专用 I/O 错误为 10（`compare_io`）。工具错误 `result=null`，终端写失败不保证完整 envelope。

验收覆盖 v1 兼容、同长度篡改、占用/中断与恢复、启动失败、超限和发布失败、双流文本和二进制、历史失败、耗时波动、双轨防泄露、帮助例、补全和实物 smoke。

## v0.7.5 日常帮助

前置一次执行示例，解析失败时提示如何分隔命令参数。前 15 行提供首条实际调用，完整参数继续可查。原有命令、数据输出和退出码不变。

## v0.7.4 参数错误提示

通用参数解析失败时保留原诊断，退出码仍为 2，stdout 为空。人类轨在 stderr 末尾追加一次中文用法提示。执行入口指向 runx --help，查看记录时指向 runx show --help。output 继续使用已有的专用提示。显式 --json 保持原有错误输出。

## v0.7.3 记录大小修复

`--out` 会在子进程执行、两路捕获刷盘后发布 `run.json`。若最终记录超过 1 MiB，返回 **3** 和 `invalid_out`，JSON 报告中的 `result` 为 null。命令已经执行，重试前请检查副作用。保留两路捕获和未完成标记。

Windows 与 Linux x64 均验证恰好到限、超出一字节、多字节及 JSON 转义、原记录保全和双轨输出。Linux 另用单个可实际传递的长参数验证。记录格式仍为 v1，不新增选项或依赖。

## v0.7.1 已发布补丁范围：输出写入安全

已有 `--out` 目录的 stdout/stderr 末段链接不能导致旁侧文件被截断。自 v0.12.0 起同名目录项本身也受保护。

捕获持有独占创建的新文件句柄。第二路打开、写入、刷盘、关闭或发布失败不报告成功，已打开资源按作用域释放，私有临时项尽力清理。

输出目录按根到叶逐级打开/创建并拒绝符号链接、Windows junction/reparse 目录。Windows 持有不共享删除的祖先目录句柄，Linux/macOS 以 openat(O_DIRECTORY|O_NOFOLLOW) 固定目录句柄，并以 linkat/unlinkat 相对该句柄发布/清理；目录被重命名时不转向后来替入的链接目标。捕获持续写已创建句柄，不按最终路径重开。无 `--out` 时捕获使用独占新建的临时文件并在关闭时删除。

真实文件大小限额故障沿既有分类返回：捕获写入/刷盘/关闭失败为 `output_io`/1，记录发布失败为 `invalid_out`/3；不返回成功报告，未发布的记录临时项清理。两路捕获独立观察失败；任一路失败立即终止本次子进程树并收尾，不等待另一管道自然结束而受输出回压阻塞。

边界：调用者应使用自己信任、非恶意共享写入的输出目录；不构成对同身份攻击者、子进程主动改写目录、挂载点切换或已打开新文件被另建硬链接的沙箱。随机临时项仅属本次任务；不承诺断电一致性、既有文件 ACL/硬链接关系保留、多文件原子快照或安全擦除。已有 show 非 strict 读取语义保持。双平台旧红新绿、末段链接/硬链接/run.json/目录链接/最终项竞争、第二路失败与写/关闭/替换故障纳入本版验收。

实现依据：[POSIX rename](https://pubs.opengroup.org/onlinepubs/9799919799/functions/rename.html)、[Linux openat](https://man7.org/linux/man-pages/man2/openat.2.html)、[Windows CreateFile](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-createfilew) 与 [.NET File.Move](https://learn.microsoft.com/en-us/dotnet/api/system.io.file.move)。采用系统 API/BCL，不新增依赖。
## v0.7.0 历史批准范围

本版完成执行记录与历史输出两组任务的终端、帮助和安全边界。保留全部既有execute/show/output能力、v1记录schema、JSON字段和退出码，当前envelope版本为0.7.0。新增独立 `runx --completion <bash|zsh|pwsh>` 与 `runx --man`，不启动子进程、不读记录、不写shell profile。工件不能与执行分隔符、show/output或业务选项混用；help/version仍短路。普通执行argv在物理 `--` 后原样交子进程，根标识不属于用户参数。

标准文本流：Windows真实控制台使用Unicode API，重定向无BOM UTF8，不改变宿主CP/模式、不装配stdin。捕获和 `output --raw` 始终精确原字节；`--tee` **保持原契约的流式UTF8替换解码文本转发**，不是二进制透传。转发端写入或收尾失败时仍释放捕获句柄。

范围内修复：响应参数循环/非普通输入有界拒绝，保持官方分词及BOM/注释/cwd嵌套规则；严格output记录子项按实际打开句柄确认普通文件及拒绝最终链接，show/tail原非strict语义保持。已有timeout/cancel覆盖子进程等待及双流排空；不新增无timeout的固定截止，不承诺终止任意已脱离登记树的daemon，不保证多文件记录的原子快照。

根、show和output帮助各有真实任务例子；完整错误码/字段/限制在man与本设计。验收包括双平台完整Release测试及本机AOT、全部帮助例、指定AOT严格smoke、Windows真屏幕/混合路由、二进制捕获/raw与tee文本、双流失败/超时取消、记录同句柄资源边界/秘密负例、真实三shell及Linuxman。macOS/ARM与非BMPglyph不冒称已验收。

中文 man 使用 groff 官方 `zh.tmac` 中文断行规则与左对齐排版；在 UTF-8 设备上保留正常自动换行，避免两端对齐中文长段的调整告警。

## v0.6.0 历史输出

`runx output <dir> [--stream stdout|stderr] [--offset N] [--limit N] [--raw] [--json] [-q] [-v] [--no-color]`

只读指定目录内的 v1 run.json、stdout 和 stderr，沿用记录解析与两路长度校验。历史失败、超时或取消均可成功读取，返回 0。记录中的命令、路径与环境不作为操作指令。默认选 stdout，两路的结果都写到本工具 stdout。offset 默认 0，允许 0..Int64.MaxValue。预览 limit 默认 4096，显式 limit 限 1..1048576。数值仅接受 ASCII 十进制，无效或溢出返回 invalid_range/3。空文件、偏移等于或超过 EOF 均成功返回空范围。未知流返回 invalid_stream/3。

人类轨与 JSON 共用范围结果。标准 envelope 的 command 为 output，result 包含 record_dir（实际目录绝对路径）、stream、total_bytes、offset（请求值）、bytes（实际数）、truncated（返回范围之后还有字节）、base64 与 text。按字节截取后以 UTF-8 替换解码，人类轨转义控制字符和反斜杠，quiet 仅显示安全文本，verbose 可显示读取元数据。argv、捕获内容和 base64 均可能含秘密。

raw 仅可输出到管道或重定向，省略 limit 时从 offset 流式导出至 EOF。保留所有原始字节，无 BOM、换行或 envelope。raw 与 JSON 或终端 stdout 冲突，退出 2。中途失败仅在 stderr 诊断，已输出字节无法回滚。预览内存随 limit 有界，raw 使用固定缓冲。output 拒绝链接子项。长度校验无法保证原子快照或认证内容完整性。

缺参数、重复单值选项、未知选项、执行分隔符及 --timeout、--tee、--env、--out、--dry-run、--tail-bytes 返回 2，在访问记录前检查。根命令 -- 之后仍按执行 argv 处理。缺记录 record_not_found/4，记录损坏、版本不支持或捕获缺失、长度变化 invalid_record/3，权限不足 permission_denied/5，其他输出 I/O 失败 output_io/1。保留旧执行、show 与 tail 契约。不重跑，不修改或迁移记录，不还原双流交错顺序，不新增索引、打包、脱敏或资源观测。

先用 `runx --out runx-out -- dotnet --version` 创建记录，再使用 `runx output runx-out --stream stdout --offset 0 --limit 4 --json` 或 `runx output runx-out --stream stderr -q`。

<details>
<summary>早期方案和版本沿革</summary>

> 分期依据：v0.2 已发布（`--tee`）。v0.3 已发布（`--env`）。v0.3.1 已发布（超大 `--timeout` 收成 `invalid_duration`）。v0.4.0 已发布（显式 `--tail-bytes` 把已捕获末尾原字节放进同一次 `RunReport`）。**v0.5.0 只做「这一次执行」的落盘记录与离线查看**：使用 `--out <dir>` 且子进程已经启动、进入报告阶段时，在 stdout/stderr 刷盘之后再写 `<dir>/run.json`；`runx show <dir>` 从该目录还原同一份 `RunReport`，可选 `--tail-bytes` 从已存文件有界读取尾段。show 不启动进程，不是 replay，也不是重跑。不传 `--out` 时，除版本号外执行路径与 v0.4.0 相同。不改 timex / retryx / envx。

</details>

## v0.7.2 兼容补丁

普通文件重定向及双流合写保留实际写入顺序。

## 1. 一句话定位

runx 运行用户给出的**一条**命令（`--` 后 argv），报告子进程退出码、墙钟耗时、stdout/stderr **字节数**；可选把捕获的输出落到 `--out` 目录，并在同一目录写入一份执行记录 `run.json`；可选 `--tee` 在捕获的同时把子进程输出实时转发到 runx 的 stderr；可选 `--env` 把子进程将继承的环境块快照进**这一次报告**（不写入 `run.json`）；可选 `--tail-bytes` 把每一路捕获的**末尾原字节**放进这一次报告（不写入 `run.json`）。`runx show <dir>` 只读还原该记录。**不是 timex**（timex 专注多轮计时统计），环境差异使用显式指定的 Driftx 报告，命令查找使用成对的 Whichx 报告，详见文首，**不是重跑器或日志归档器**，**不是完整飞行记录器**：不做 replay、不按记录重跑、不做 pack zip、不做可检索历史、不做进程树/网络溯源。子进程、捕获文件与环境块是 I/O。

### 阶段目标与长期方向

2026-10-24 明确：上述收缩是当时版本边界，不是永久放弃执行记录工具的长期目标。完整运行记录、离线查看/输出回放、可控重跑、打包与脱敏、进一步资源观测可以分别作为后续完整阶段设计。查看历史输出与重新执行命令是两种不同操作，后者会产生真实副作用，须另行授权与设计输入信任、环境/秘密保护及平台边界，不能承诺任意命令的确定性重现或等同容器隔离。v0.4.0 只增加**这一次执行**的有界尾段。v0.5.0 只增加**这一次** `--out` 目录上的 `run.json` 与只读 `show`；不实现回放、重跑、打包、脱敏或历史索引；不改变 timex / retryx / envx 的职责。

核心边界（当前版本）：

- 只跑一次、只报告这一次；不统计 min/max/avg，不预热，不重复执行（那是 timex）。
- 不重试（那是 retryx）。
- 默认不经 shell；`--` 后第一个 token 即可执行文件名。
- 子进程 stdout/stderr **始终捕获**以便计字节；人类轨 stdout **只放 runx 报告**，不混入子进程输出。要保留原始输出请用 `--out`；要看实时输出请用 `--tee`（转发到 runx stderr，不污染 stdout）。
- `--env` 只快照**当前进程环境块**（子进程默认继承此块）；不写文件、不 diff、不改环境、不读 `.env`。
- `--tail-bytes` 只从**这一次**已经捕获的字节里取尾段。它不截断 `--out` 文件，不改变 `--tee` 转发，不缩短执行，也不代替完整捕获。
- `--out` 的 `run.json` 是这一次报告的落盘副本，不是环境快照，也不是尾段副本。`show` 只读这份副本和已经落下的 stdout/stderr 文件。

### 1.1 与 timex / retryx 的分界

| | runx | timex | retryx |
|--|------|-------|--------|
| 动作 | 跑一次并报告结果 | 给命令计时（可多轮） | 失败则按策略重试 |
| 子进程非 0 | runx 退出 **1**（**不透传**真实码） | timex 仍 **0** | **透传**最后一次退出码 |
| 输出 | 退出码 + 耗时 + 字节数；可选落盘；可选 `--tee` 到 stderr；可选 `--env` 快照 | 统计摘要；子进程继承 stdio | 进度在 stderr；命令输出透传 |
| 非目标交叉 | 不做多轮统计 | 不做输出捕获/落盘 | 不做单次执行报告 |

脚本里「这条命令这次跑得怎样、输出有多大、继承了哪些环境变量」用 runx；「它平均要多久」用 timex；「失败了再试」用 retryx。**不改 timex / retryx。**

### 1.2 与 envx / driftx 的分界

| | runx `--env` | envx | driftx |
|--|--------------|------|--------|
| 动作 | 跑一条命令时顺带快照**将继承的**进程环境块 | 只读查询/列出指定目标环境块 | 本机环境快照文件与 diff |
| 数据落点 | 同一 `RunReport`（仅 `--json` 出键值） | stdout 查询结果 | 快照文件 |
| 目标选择 | 仅当前进程（继承块） | `--target process\|user\|machine` | 本机状态 |
| 非目标 | 不写文件、不 diff、不加载 `.env` | 不 spawn 命令 | 不跑用户命令 |

「先跑再看这次继承了什么」用 runx `--env`；「这个变量在 user/machine 上是什么 / 列出环境块」用 envx；「两份本机快照差在哪」用 driftx。**不改 envx / driftx。**

### 1.3 入口形态

执行仍是核心动作——「运行一条命令并报告」。被执行命令及其参数一律置于 `--` 之后（conventions §1.1：传递外部命令一律使用 `--`）。因此执行路径保持平坦：

```
runx [options] -- <command> [arguments...]
```

`--` **强制**：缺少 `--`、或 `--` 后没有命令 → 用法错误（退出码 **2**）。执行路径的 JSON `command` 恒等于工具名 `runx`。

离线查看是另一个独立操作：它的参数是记录目录（名词），动作是查看（动词），不启动进程，也不接受 `--` 后的外部命令。按 conventions §1.1，第二个独立操作使用子命令，而不是再加一个与执行互斥的动作型 flag：

```
runx show <dir> [--tail-bytes N] [--json] [-q] [-v] [--no-color]
```

`runx show <dir>` 不会走进执行路径，因为执行必须带 `--`。`runx -- show` 仍然执行名为 `show` 的程序。show 的 JSON `command` 为 `show`。

## 2. 命令面

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 单次 spawn、墙钟耗时、stdout/stderr 字节数、`--timeout`、`--out` 落盘、`--dry-run`、Ctrl+C 转发给子进程树、双轨输出 | 已发布 `runx-v0.1.0` |
| v0.2（已发布） | `--tee`：捕获并计数（及可选 `--out`）的同时，把子进程 stdout/stderr 实时转发到 runx stderr | 已发布 `runx-v0.2.0`（本版不覆盖） |
| v0.3（已发布） | `--env`：把子进程将继承的进程环境块快照进同一 result（键值字典，键 Ordinal 升序）；缺省不加则 JSON 形状与 v0.2 兼容 | 已发布 `runx-v0.3.0`（本版不覆盖）；当时 envelope `version` 为 `0.3.0` |
| v0.3.1（已发布） | 无新 flag。单段或累计后无法落入 `TimeSpan` 的 `--timeout` 视为非法时长（`invalid_duration` / 退出码 3） | 已发布 `runx-v0.3.1`（本版不覆盖）；正时长规则不变 |
| v0.4.0（已发布） | `--tail-bytes N`：显式把每一路捕获的末尾至多 N 个原始字节放进同一报告 | 已发布 `runx-v0.4.0`。不覆盖 `runx-v0.3.1` |
| **v0.5.0（历史版本）** | `--out` 额外写 `run.json`；只读子命令 `show` 离线还原同一份 `RunReport` | 见 §2.1 / §2.5 / §4。执行路径的退出码与输出形状不变，仅 envelope 与 `-V` 为 `0.5.0`。不覆盖 `runx-v0.4.0` |
| v0.6.0（历史版本） | 只读 `output` 范围预览与原字节导出 | 读取失败记录本身仍为成功，不执行记录中的命令 |
| v0.7.0（历史版本） | 标准文本终端、任务帮助、补全/man、参数与记录资源边界、超时排空及转发失败释放 | 既有 JSON schema、v1 记录与退出码不变，范围见文首 |
| **v0.7.1（已发布）** | 输出目录固定句柄、捕获原子替换与旁侧链接目标保全 | 无新选项、schema 或退出码；见文首 |
| v0.7.2（历史版本） | 修复重定向和合流时标准文本写入覆盖 | 保留原有 UTF-8 及断管语义 |
| v0.7.3 | 按最终 UTF-8 字节判定记录能否发布 | 见 §2.5。超过 1 MiB 返回 3，保留旧记录 |
| v0.7.5 | 帮助先列日常任务 | 人类轨先给中文纠正建议 |
| **v0.14.0** | `-h` 显示简明帮助 | `--help` 和子命令帮助保留完整参考 |
| **v0.13.0** | 比较默认给出首差和上下文缺口 | 旧选项保留，脚本按来源和偏移的值判读 |
| **v0.12.0** | 目录冲突时不启动，已有记录和中断现场保留 | 改为每次使用新目录，见文首 |
| **v0.11.1** | 严格读取记录元数据，比较时同步核验捕获内容 | 编码损坏返回 3，比较结果字段不变 |
| **v0.11.0** | 用 `compare --byte-diff` 定位每路输出的首差偏移 | 覆盖完整原始输出，见文首 |
| **v0.10.0** | 通过 Driftx 与 Whichx 离线报告诊断执行环境 | 仅扩展 compare，见文首 |
| **v0.9.0** | 可选执行上下文、状态一致性检查、只读比较诊断 | 仍写 v2，见文首 |
| **v0.8.0** | 同目录发布保护、v2 内容校验、compare 离线比较 | 写入 v2，兼容 v1，见文首 |
| v0.7.4 | 解析失败追加中文帮助入口 | 保留原始原因、错误码和机器轨 |
| 后续（仅记录不实现） | 进程树/资源、replay / pack zip / 网络溯源、日志归档、按记录重跑、历史索引 | 见 §6 |

v0.3 兼容：不传 `--env` 时，人类轨摘要、`--tee` / `--out` / `--timeout` / `--dry-run` 行为与 v0.2 相同（v0.3.0 的 envelope `version` 为 `0.3.0`）。`--json` 无 `--env` 时 **省略** `result.env`。v0.3.1 兼容：命令面、退出码与 `result` 字段与 v0.3.0 相同，仅 envelope `version` 为 `0.3.1`。v0.4.0 兼容：不传 `--tail-bytes` 时，人类轨摘要、`--tee` / `--out` / `--timeout` / `--dry-run` / `--env` 行为与 v0.3.1 相同，仅 envelope `version` 与 `-V` 为 `0.4.0`；`--json` **省略** `result.tail_bytes`、`result.stdout_tail`、`result.stderr_tail`。v0.5.0 兼容：不传 `--out` 时，执行路径与 v0.4.0 相同，仅版本号为 `0.5.0`。传 `--out` 时，stdout/stderr 文件规则不变，并额外写 `run.json`；终端上的人类轨 / `--json` **不**因此多出 `record_version`，也 **不**因落盘而删掉本次 `--env` / `--tail-bytes` 字段。本阶段不把 runx 做成 timex、envx、driftx、重跑器或飞行记录器。`--env` **不是**环境查询工具，也不是快照文件。`--tail-bytes` **不是**捕获上限，也不是脱敏。`show` **不是** replay。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `RunReport` |
| `-q, --quiet` | 只输出结果本身：一行子进程退出码（十进制）。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式在人类轨追加 `command` 摘要和 `--out` 路径（若有）。若同时使用 `--env`，再追加环境块**键数量**（不打印键名或值）。说明性提示写 stderr |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本（`--version` 输出 `runx 0.11.1`） |
| `--dry-run` | 不 spawn、不写 `--out`（因此也不写 `run.json`）；报告将要执行的命令后退出 **0**（无 `--tee` 可转发的流）。与 `--env` 组合时仍快照将继承的环境块 |

runx 会启动任意用户命令（子进程可改系统状态），且 `--out` 写文件系统，故提供 `--dry-run`。

工具专有选项：

| Flag | 默认 | 说明 |
|------|------|------|
| `--timeout <duration>` | 无 | 超时后终止**整个进程树**并返回 **124**。格式与 timex 相同：`500ms`、`5s`、`1.5s`、`1m`、`1m30s`（正数，多段相加）。单段或累计后不是有限值，或超出 `TimeSpan`，仍是非法时长 |
| `--out <dir>` | 无 | 把捕获的子进程 stdout/stderr **原样字节**分别写入 `<dir>/stdout` 与 `<dir>/stderr`（无扩展名）。目录不存在则递归创建；已有文件则覆盖。子进程已启动且进入报告阶段时，在这两份文件刷盘之后再写 `<dir>/run.json`（见 §2.5） |
| `--tee` | 关 | 在仍捕获并计数（及可选 `--out`）的同时，把子进程 stdout/stderr **实时**转发到 **runx 的 stderr**。runx 报告仍独占 stdout。`--json` 时子进程流仍走 stderr，envelope 仍在 stdout。`--tee` 是流选项，**不**进入 JSON `result` |
| `--env` | 关 | 把**子进程将继承的**当前进程环境块快照进同一 `RunReport`。人类轨默认不打印整表（避免刷屏与泄密）；`-v` 只打键数量；**只有 `--json` 才输出 `result.env` 键值字典**（键按 Ordinal 升序）。`--env` 可能含秘密，不要把 JSON 提交到日志；测试与 smoke **不断言具体密钥值** |
| `--tail-bytes <N>` | 关 | **显式开启**才把每一路捕获的末尾至多 N 个原始字节放进报告。N 只接受十进制整数 **1..1048576**（仅 ASCII 数字，允许前导零；数值必须落在闭区间内）。缺值或重复指定 → 退出码 **2**。空值、非十进制整数（含符号、小数、空白、进制前缀）或越界 → 退出码 **3**（`invalid_tail_bytes`）。校验在创建捕获文件或启动子进程之前完成。尾段可能含秘密；**base64 不是脱敏** |

`--timeout` 非法、非正、或单段/累计后无法落入 `TimeSpan` → 退出码 **3**（`invalid_duration`）。正时长规则不变：`0s` / `0ms` 仍非法。`--out` 指向已存在的普通文件、或为空/空白 → 退出码 **3**（`invalid_out`）。创建目录或写入失败因权限 → 退出码 **5**。`--tail-bytes` 的用法错误与输入无效见上表；它不新增 10–63 或 124 的含义。

`--env` 不是查询单个变量、不是 `--target`、不是写 `.env`；未知附加词（如 `runx --env PATH -- cmd`）按未匹配 token 处理 → 用法错误 **2**。

### 2.2 参数与行为

#### `-- <command> [arguments...]` — 运行一条命令

不经 shell、不解释命令内容。第一个 token 为可执行文件名（Windows 上由 OS 按 PATH / PATHEXT 解析），其余为 `ProcessStartInfo.ArgumentList`。cwd 与环境变量继承 runx 自身；stdin **继承**（不重定向），以便管道与交互输入。stdout/stderr **重定向捕获**（I/O，不是纯函数）。

默认人类轨（同一 `RunReport`）：

```
exit      0
duration  12.345 ms
stdout    14
stderr    0
```

- `exit`：子进程退出码（dry-run / 超时 / 取消尚未得到正常退出码时打印 `-`）
- `duration`：`Stopwatch` 墙钟毫秒，与 JSON `duration_ms` 同源，保留 3 位小数
- `stdout` / `stderr`：捕获字节数（不是字符数；跨平台换行差异计入字节）
- `-v`：追加 `command` 行（空格拼接并按需加引号）；若有 `--out` 再追加 `out` 行
- `-v --env`：再追加 `env        <N> keys`（只打数量，不打键名或值）
- 无 `-v` 的 `--env`：人类轨与 v0.2 相同，不打印环境表
- `-q`：stdout 仅一行子进程退出码；无正常退出码时 stdout 为空（仍走对应失败退出码）。`-q --env` 仍不打印环境。`-q --tail-bytes` 仍不打印尾段（保持原有退出码输出）
- 颜色只装饰标签，无色时信息不丢失
- `--tee`：子进程 stdout 与 stderr **都**转发到 runx stderr，不加前缀；两路写入加锁，避免单次 Write 交错。人类可读进度/输出流走 stderr，runx 报告仍独占 stdout
- `--tail-bytes`：默认人类轨在字节数之后追加 `tail_bytes` 以及分路的 `stdout_tail` / `stderr_tail` 预览。预览来自与机器轨相同的 `text`，再转义控制字符（`\`、`\n`、`\r`、`\t`，其余 C0/DEL/C1 写成 `\uXXXX`），因此输出里的终端控制序列不会被执行。`truncated=true` 时该行末尾带 ` [truncated]`。空流仍有该行，预览为空。`--dry-run` 只回显 `tail_bytes`，不打印两路尾段

失败场景：

- 缺 `--` / `--` 后无命令 / 未知 flag → 退出码 **2**（解析期；`--json` 未进入命令动作时不保证 envelope）
- `--tail-bytes` 缺值或重复指定 → 退出码 **2**（解析期或进入动作后、创建文件与 spawn 之前）
- `--tail-bytes` 空值、非法或越界 → `error.code="invalid_tail_bytes"`，退出码 **3**（`result` 为 null；尚未创建捕获文件、尚未 spawn）
- `--timeout` 格式非法、非正、或单段/累计后不是有限值或超出 `TimeSpan` → `error.code="invalid_duration"`，退出码 **3**（不把 `OverflowException` 漏出进程；入口不做 catch-all）
- `--out` 为空、或路径已存在且不是目录、或目录内已有保留名 → `error.code="invalid_out"`，退出码 **3**
- 可执行文件找不到 → `error.code="command_not_found"`，退出码 **4**（`result` 为 null，无 `env`；**不写** `run.json`，因为子进程没有启动）
- 无权启动进程或无权创建/写入 `--out`（含 `run.json`）→ `error.code="permission_denied"`，退出码 **5**
- `run.json` 写入失败但不是权限问题 → `error.code="invalid_out"`，退出码 **3**。此时不把本次运行当成成功落盘：终端不输出成功报告，`--json` 的 `result` 为 null。已经刷盘的 stdout/stderr 文件可能留下，临时文件不残留
- `--timeout` 到期、进程树被终止 → `error.code="timeout"`，退出码 **124**（报告仍含已捕获字节与耗时；若 `--env` 则终端报告仍带环境快照；若 `--tail-bytes` 则终端尾段来自已捕获字节；若 `--out` 则此时仍写 `run.json`）
- Ctrl+C：转发给子进程（终止整个进程树），`error.code="cancelled"`，退出码 **1**（若 `--tail-bytes`，尾段同样来自已捕获字节）
- 子进程正常结束且退出码为 0 → runx 退出 **0**（`ok=true`）
- 子进程正常结束且退出码非 0 → runx 退出 **1**（`ok=false`，`error.code="nonzero_exit"`；**真实码只在 result.exit_code**；尾段不改变该含义）
- 可执行文件找不到或无权启动 → 仍是 `result=null`，没有尾段（启动失败没有可报告的捕获）

**退出码不透传（写死）**：runx 的退出码表达「这次运行在 runx 语义下是否成功」，**不**把子进程的 3/4/5/124 等原样当作 runx 的退出码。子进程 `7` 仍使 runx 返回 `1`。这与 timex（始终 0）和 retryx（透传）都不同，避免脚本把「被跑命令的用法错误」误判成「runx 用法错误」。

Ctrl+C：runx 捕获 `CancelKeyPress`（`e.Cancel = true` 以免自身先退），再 `Process.Kill(entireProcessTree: true)` 终止子进程树后写出报告。不模拟 POSIX SIGINT 与 Windows `CTRL_C_EVENT` 的细粒度差异。

捕获策略：子进程 stdout/stderr 以**原始字节**写入新建普通文件（若给了 `--out` 则在固定目录中独占创建，再从同一已打开句柄写入），按文件长度计字节；无 `--out` 时删除临时文件。删除不是安全擦除。默认不把子进程输出回放到终端（保证 runx stdout 只有报告；`--json` 不被污染）。`--tee` 是唯一的实时回放开关：捕获照旧，同时把到达的字节实时转发到 runx stderr（UTF-8 Decoder，小缓冲 Flush）。

`--tail-bytes`：drain 与 flush 完成之后，用**已经打开的捕获句柄**（`--tee` 时先解开 `TeeStream`，仍读内层捕获流）有界读取每一路末尾至多 N 字节。不按路径重新打开，也不把整个捕获读入内存；额外内存 O(N)。`truncated` 当且仅当该路捕获总字节数大于 N。`base64` 是这段原字节的保真表示；`bytes` 是实际保留量；`text` 用 UTF-8 替换解码同一段字节（可截在字符或行中间，不表示字符完整）。空流为 `bytes=0`、`base64=""`、`text=""`、`truncated=false`。正常成功、子进程非零、超时和取消都走这条路径。`--out` 文件仍是完整原始输出。`--tee` 转发行为不变。stdin 继续继承。N 不是执行时限，也不新增 drain 超时。`--dry-run` 校验 N 并回显 `tail_bytes`，省略 `stdout_tail` / `stderr_tail`，不 spawn、不创建文件。

`--env` 快照：读取 `Environment.GetEnvironmentVariables()`（当前进程块，即 `ProcessStartInfo` 默认继承块；**不**读 user/machine 注册表）。在 spawn / `--dry-run` / 超时 / 取消的报告路径挂上同一字典；键按 **Ordinal** 升序；值为 null 时记为 `""`。环境块是 I/O，不是纯函数。终端报告可以带 `env`；`run.json` **不**写这些键值。

### 2.3 stdin 批处理

不支持 stdin 或 JSONL 批处理。runx 不把 `-` 当成命令列表，子进程继承调用方 stdin。`show`、`output` 和 `compare` 不读 stdin。

### 2.4 示例即契约（`--help` 内嵌，每条都有对应测试）

下列示例使用 `dotnet --version`，需要已安装 .NET SDK。比较帮助还提供 `runx compare before after --byte-diff --json` 等只读示例，先按帮助在两个新目录保存记录。测试见 `Compare_HelpExamples` 和 `task_acceptance.py`。

示例 1 — 跑一次并报告：

```bash
runx -- dotnet --version
# → stdout: exit / duration / stdout / stderr
# → 退出码: 0（dotnet --version 成功时）
```

示例 2 — JSON 机器轨：

```bash
runx --json -- dotnet --version
# → stdout: 单个 JSON envelope；result.exit_code=0，result.stdout_bytes>0；无 result.env
# → 退出码: 0
```

示例 3 — `--tee` 实时转发到 stderr：

```bash
runx --tee -- dotnet --version
# → stderr: 子进程 stdout/stderr 实时输出（dotnet 版本字符串）
# → stdout: 仍是 exit / duration / stdout / stderr 报告
# → 退出码: 0（dotnet --version 成功时）
```

示例 4 — `--env` 快照继承环境块（仅 JSON 出键值）：

```bash
runx --env --json -- dotnet --version
# → stdout: envelope；result.env 为对象且含 PATH 类键（Windows 上常见 Path）
# → 退出码: 0（dotnet --version 成功时）
# → 不要把输出提交到日志：env 可能含秘密
```

示例 5 — `--tail-bytes` 显式取尾段（仅 JSON 出结构化尾段）：

```bash
runx --tail-bytes 256 --json -- dotnet --version
# → stdout: envelope；result.tail_bytes=256
# → result.stdout_tail / result.stderr_tail 各有 base64、bytes、truncated、text
# → 退出码: 0（dotnet --version 成功时）
# → 尾段可能含秘密；base64 不是脱敏。只有显式传入 --tail-bytes 才出现这些字段
```

示例 6 — 人类轨尾段预览（控制字符已转义）：

```bash
runx --tail-bytes 256 -- dotnet --version
# → stdout: 原有 exit / duration / stdout / stderr，并追加 tail_bytes 与分路预览
# → 退出码: 0（dotnet --version 成功时）
```

示例 7 — 把这一次执行记到目录（含 `run.json`）：

```bash
runx --out runx-out -- dotnet --version
# → stdout: 仍是 exit / duration / stdout / stderr 报告
# → runx-out/stdout、runx-out/stderr 为原始捕获；runx-out/run.json 为记录
# → 退出码: 0（dotnet --version 成功时）
# → argv 原样写入记录，可能含秘密；记录不含环境变量值，也不含尾段
```

示例 8 — 离线查看刚才的记录（不启动进程）：

```bash
runx show runx-out --json
# → stdout: 单个 JSON envelope；command=show；result 与记录中的 RunReport 相同
# → 退出码: 0（记录有效即 0；被记录的子进程退出码只在 result.exit_code）
# → 不 spawn，不重跑，不回放完整 stdout
```

超时 / 非 0 / 二进制尾段 / 记录损坏用测试夹具覆盖，不写入 `--help`（`--help` 示例必须原样可运行）。

### 2.5 执行记录与 `show`

#### `run.json`

只在同时满足下列条件时写入 `<dir>/run.json`：

1. 调用方传了 `--out <dir>`；
2. 子进程已经启动（`command_not_found` / 启动期 `permission_denied` 不写）；
3. runx 进入报告阶段，包括子进程退出码 0、非 0、`--timeout` 导致的 124、以及取消。

写入发生在 `<dir>/stdout` 与 `<dir>/stderr` 刷盘并关闭之后。`--dry-run` 不创建目录、不写任何文件。不传 `--out` 时不写记录，执行行为与 v0.4.0 相同（当前版本号为 `0.11.1`）。

文件内容是与本次 `--json` **同一模型**的 envelope，并增加记录格式版本：

| 字段 | 类型 | 说明 |
|------|------|------|
| `tool` | string | 恒为 `runx` |
| `version` | string | 写入时的工具版本（本版 `0.11.1`） |
| `command` | string | 恒为 `runx`（这是执行记录，不是 show 的输出） |
| `record_version` | int | 记录格式版本，写入 **2**，兼容读取 **1** |
| `stdout_sha256` / `stderr_sha256` | string | v2 必填，各为 64 位小写十六进制摘要 |
| `ok` | bool | 与当时 `--json` 相同：成功为 true；非 0、超时、取消为 false |
| `result` | object | 当时的 `RunReport`，但 **省略** `env`、`tail_bytes`、`stdout_tail`、`stderr_tail` |
| `error` | object \| null | 与当时 `--json` 相同；成功为 null |

`argv` 按 `--` 后的原始 token 记录，不做脱敏。`--help` 必须提示 argv 可能含秘密。环境变量键值与尾段可能含秘密，**不**写入记录；终端上的 `--json` 仍按 v0.4 规则输出它们。写入和读取共用 1 MiB（1,048,576 字节，含上限）。写入按去掉环境与尾段、完成 JSON 转义的 UTF-8 字节加末尾 LF 计数。参数同时出现在 `command` 与 `argv` 中，系统允许的命令行仍可能超限。超限不创建记录临时文件，不截断或替换记录。读取既有超限文件仍返回 3 和 `invalid_record`。

在同一目录独占创建临时文件，写完并刷盘后发布为 `run.json`。Windows 使用禁止覆盖的移动操作，Unix 使用 `linkat` 创建最终名字，再清理草稿名。临时名仅在本次成功创建后才清理。写入因权限失败返回 5（`permission_denied`），其余发布失败返回 3（`invalid_out`），不再沿用子进程的结果。

#### `runx show <dir>`

只读。打开记录目录、读取 `run.json`、按记录中的字节数核对 `<dir>/stdout` 与 `<dir>/stderr`，再按需有界读取尾段。**不**调用进程创建，**不**重跑 `argv`，**不**修改记录目录。

接受的选项只有 `--tail-bytes`、`--json`、`-q` / `--quiet`、`-v` / `--verbose`、`--no-color`（可出现在 `show` 前或后）。拒绝执行类选项 `--timeout`、`--tee`、`--env`、`--out`、`--dry-run`，以及 `--`。拒绝时退出码 **2**，不读记录，不启动进程。

校验：

- `tool` 必须为 `runx`，envelope `command` 必须为 `runx`，`record_version` 必须为整数 1 或 2，v2 校验双流摘要。
- 字段类型必须符合上表与 §4.2。`result` 必须存在，且 `dry_run` 为 false。`result` 中若出现非空 `env` 或任一尾段字段 → `invalid_record`（错误信息不得回显这些值）。
- `stdout` / `stderr` 文件必须存在，且长度（字节）分别等于 `stdout_bytes` / `stderr_bytes`。缺文件或大小不符都是记录损坏，不是「目录不存在」。
- JSON 用 System.Text.Json 源生成反序列化。解析异常一律视为损坏，异常文本不得进入错误信息（避免把 argv 或其它秘密打到 stderr）。

`--tail-bytes N` 复用 v0.4 的取值规则（十进制整数 1..1048576；缺值或重复为 **2**，空值 / 非法 / 越界为 **3** / `invalid_tail_bytes`）和尾段对象 schema。从已存文件有界 seek 读取，不把整文件读入内存。未传时 show 的结果 **省略** 尾段字段。

输出使用同一个 `RunReport` 与同一套人类轨 / JSON 轨渲染。JSON envelope 的 `command` 为 `show`，`version` 为**当前** runx 版本。记录有效时 `ok=true`、`error=null`。被记录的子进程退出码、超时和取消只出现在 `result` 里，**不**变成 show 的 `error`，也 **不**透传为 show 的进程退出码。因此查看一份 124 超时记录时，show 仍退出 **0**，`result.timed_out` 为 true，`result.exit_code` 为 null。`-q` 仍只打印记录中的子进程退出码行（超时 / 取消为空行），进程退出码仍是 0。`-v` 可打印记录中的 command 与 out 路径；没有 `env` 就不打印键数量。show **不**把完整 stdout/stderr 回放到自己的 stdout。

show 自身退出码：

| 退出码 | error.code | 触发场景 |
|--------|------------|----------|
| 0 | — | 记录有效（与被记录的子进程是否成功无关） |
| 2 | `usage` | 缺少 `<dir>`、未知 flag、执行类选项、出现 `--`、`--tail-bytes` 缺值或重复 |
| 3 | `invalid_record` | JSON 损坏、不是 runx 记录、`record_version` 缺失或不为 1 或 2、字段类型不符、含 env/尾段、大小不符或捕获文件缺失、记录超过 1 MiB、路径非法 |
| 3 | `invalid_tail_bytes` | `--tail-bytes` 空值、非法或越界（尚未读记录） |
| 4 | `record_not_found` | `<dir>` 不存在，或目录存在但 `run.json` 不存在 |
| 5 | `permission_denied` | 无权读目录、`run.json` 或捕获文件 |

路径在 Windows 上同时接受 `/` 与 `\`。捕获文件按原始字节核对，不把 CRLF 规范化成 LF。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 子进程正常结束且退出码为 0；或 `--dry-run` 完成；或 `show`、`output` 读到有效记录，或 `compare` 比较一致 |
| 1 | 一般性失败 / 结果为否 | 子进程正常结束且退出码非 0；Ctrl+C 取消，或 `compare` 比较有差异。`show` 不使用 1 |
| 2 | 用法错误 | 缺命令、缺目录、未知选项、选项组合无效，或 `compare` 的查找报告未成对提供 |
| 3 | 输入无效 | 时长、输出范围或路径无效，记录写入失败、损坏或未发布，或诊断报告无效 |
| 4 | 资源不存在 | 可执行文件、记录目录、`run.json` 或指定的诊断报告不存在 |
| 5 | 权限不足 | 无权启动进程、读写记录或读取报告 |
| 10 | `compare_io` | 比较时的 I/O 失败 |
| 11-63 | 暂无占用 | 预留 |
| 124 | 超时 | `--timeout` 到期，子进程树被终止。`show` 不使用 124 |

v0.3 / v0.3.1 / v0.4.0 / v0.5.0 执行路径实际可能出现的退出码：0、1、2、3、4、5、124（与 v0.1 / v0.2 相同）。`--env` 与 `--tail-bytes` 不新增退出码。v0.4.0 新增 error.code `invalid_tail_bytes`（仍是退出码 3）。v0.5.0 新增 `invalid_record`（退出码 3）与 `record_not_found`（退出码 4），只用于 `show` 与记录校验。执行路径成功、非零、超时、取消的退出码含义不变。记录写失败时，本次执行的退出码改为 5 或 3。

**不透传**：执行路径上，子进程自己的退出码出现在结果数据里，不成为 runx 进程退出码（0/1 映射除外：子进程 0 → 0，子进程非 0 → 1）。`show` 更进一步：记录有效时进程退出码恒为 0，被记录的退出码只在 `result.exit_code`。

## 4. JSON 输出

### 4.1 Envelope

成功示例（无 `--env`，`result` 形状与 v0.2 兼容，省略 `env`）：

```json
{
  "tool": "runx",
  "version": "0.11.1",
  "command": "runx",
  "ok": true,
  "result": {
    "command": "dotnet --version",
    "argv": ["dotnet", "--version"],
    "exit_code": 0,
    "duration_ms": 45.125,
    "stdout_bytes": 14,
    "stderr_bytes": 0,
    "out_dir": null,
    "timeout_ms": null,
    "timed_out": false,
    "cancelled": false,
    "dry_run": false
  },
  "error": null
}
```

`--json --env` 时在 `result` 增加 `env`（键按 Ordinal 升序；下例值为示意，**不是**契约断言）：

```json
{
  "tool": "runx",
  "version": "0.11.1",
  "command": "runx",
  "ok": true,
  "result": {
    "command": "dotnet --version",
    "argv": ["dotnet", "--version"],
    "exit_code": 0,
    "duration_ms": 45.125,
    "stdout_bytes": 14,
    "stderr_bytes": 0,
    "out_dir": null,
    "timeout_ms": null,
    "timed_out": false,
    "cancelled": false,
    "dry_run": false,
    "env": {
      "OS": "Windows_NT",
      "Path": "..."
    }
  },
  "error": null
}
```

子进程非 0（操作已执行，结果为否；result 仍填充，对齐 retryx 在失败时保留报告）：

```json
{
  "tool": "runx",
  "version": "0.11.1",
  "command": "runx",
  "ok": false,
  "result": {
    "command": "cmd /c exit 7",
    "argv": ["cmd", "/c", "exit", "7"],
    "exit_code": 7,
    "duration_ms": 12.5,
    "stdout_bytes": 0,
    "stderr_bytes": 0,
    "out_dir": null,
    "timeout_ms": null,
    "timed_out": false,
    "cancelled": false,
    "dry_run": false
  },
  "error": {
    "code": "nonzero_exit",
    "message": "command exited with code 7"
  }
}
```

未能启动（无 result）：

```json
{
  "tool": "runx",
  "version": "0.11.1",
  "command": "runx",
  "ok": false,
  "result": null,
  "error": {
    "code": "command_not_found",
    "message": "command 'no-such-runx-cmd' not found or not executable"
  }
}
```

显式 `--tail-bytes 8` 且 stdout 捕获超过 8 字节、stderr 为空时（`text` 按替换解码，下例为示意）：

```json
{
  "tool": "runx",
  "version": "0.11.1",
  "command": "runx",
  "ok": true,
  "result": {
    "command": "dotnet --version",
    "argv": ["dotnet", "--version"],
    "exit_code": 0,
    "duration_ms": 45.125,
    "stdout_bytes": 14,
    "stderr_bytes": 0,
    "out_dir": null,
    "timeout_ms": null,
    "timed_out": false,
    "cancelled": false,
    "dry_run": false,
    "tail_bytes": 8,
    "stdout_tail": {
      "base64": "Li4uLi4uLi4=",
      "bytes": 8,
      "truncated": true,
      "text": "........"
    },
    "stderr_tail": {
      "base64": "",
      "bytes": 0,
      "truncated": false,
      "text": ""
    }
  },
  "error": null
}
```

未传 `--tail-bytes` 时省略 `tail_bytes`、`stdout_tail`、`stderr_tail`（不是 `null`）。`--dry-run --tail-bytes` 写入 `tail_bytes`，省略两个尾段对象。`--json` 仍独占 stdout。执行路径的 envelope **没有** `record_version`；该字段只出现在 `run.json`。

`run.json`（兼容读取的 v1 旧记录，无 env、无尾段）：

```json
{
  "tool": "runx",
  "version": "0.7.5",
  "command": "runx",
  "record_version": 1,
  "ok": true,
  "result": {
    "command": "dotnet --version",
    "argv": ["dotnet", "--version"],
    "exit_code": 0,
    "duration_ms": 45.125,
    "stdout_bytes": 14,
    "stderr_bytes": 0,
    "out_dir": "runx-out",
    "timeout_ms": null,
    "timed_out": false,
    "cancelled": false,
    "dry_run": false
  },
  "error": null
}
```

`runx show runx-out --json` 使用同一 `result`，但 envelope 的 `command` 为 `show`，且不带 `record_version`。记录里的超时或非 0 只留在 `result`；show 自身 `ok=true`、`error=null`。

`--json --tee`：envelope 仍在 stdout（无 `tee` 字段）；子进程流在 stderr，不得污染 envelope。尾段对象在终端 envelope 内，不替代 `--tee`，也不写入 `run.json`。

`--env` 可能含秘密：不要在日志、测试 golden、smoke 里断言具体密钥值；smoke 只断言终端 `env` 为对象且含 PATH 类键。`run.json` 与 `show` 输出不得含这些值。

### 4.2 result schema

| 字段 | 类型 | 说明 |
|------|------|------|
| `command` | string | 显示摘要。空参数、含空格或制表符的参数外加双引号，各项用空格拼接。不能从摘要还原 `argv` |
| `argv` | string[] | `--` 后原始 token |
| `exit_code` | int? | 子进程退出码；dry-run / 超时 / 取消为 **null** |
| `duration_ms` | double? | 墙钟毫秒，保留 3 位小数；dry-run 为 **null** |
| `stdout_bytes` | long | 捕获的 stdout 字节数（dry-run 为 0） |
| `stderr_bytes` | long | 捕获的 stderr 字节数（dry-run 为 0） |
| `out_dir` | string? | 调用方给出的 `--out` 原样；未指定为 **null** |
| `timeout_ms` | double? | 解析后的超时毫秒；未指定为 **null** |
| `timed_out` | bool | 是否因 `--timeout` 被终止 |
| `cancelled` | bool | 是否因 Ctrl+C 被终止 |
| `dry_run` | bool | 是否 `--dry-run`（未真正 spawn） |
| `env` | object? | 仅 `--env`：子进程将继承的环境块，键值均为 string，键 Ordinal 升序。未传 `--env` 时**省略**该字段（不是 `null`） |
| `tail_bytes` | int? | 仅 `--tail-bytes`：调用方给出的 N。未传时**省略**。`--dry-run` 仍回显该字段 |
| `stdout_tail` | object? | 仅实际执行且显式 `--tail-bytes`：stdout 尾段。`--dry-run` 或未传时**省略** |
| `stderr_tail` | object? | 与 `stdout_tail` 相同，对应 stderr |

尾段对象：

| 字段 | 类型 | 说明 |
|------|------|------|
| `base64` | string | 末尾原字节的 base64；空流为 `""`。保真，不是脱敏 |
| `bytes` | int | 实际保留的字节数，`0..N` |
| `truncated` | bool | 当且仅当该路捕获总字节数大于 N |
| `text` | string | 同一尾段的 UTF-8 替换解码。可以截在字符或行中间 |

人类轨与机器轨来自同一 `RunReport`（conventions §3.1）。人类轨预览是 `text` 的转义显示，不另做一次解码。`--tee` 不进入此模型。`--env` 进入模型，但人类轨默认不渲染键值。`--tail-bytes` 进入模型；`-q` 不渲染尾段。

### 4.3 错误码（error.code）

`different` · `compare_io` · `usage` · `invalid_duration` · `invalid_out` · `invalid_tail_bytes` · `invalid_stream` · `invalid_range` · `invalid_record` · `invalid_report` · `report_not_found` · `command_not_found` · `record_not_found` · `command_failed` · `permission_denied` · `output_io` · `nonzero_exit` · `timeout` · `cancelled`

## 5. 平台与编码规则

- 进程创建使用 `System.Diagnostics.Process`，`UseShellExecute=false`，`ArgumentList` 传参，不经 shell
- 超时与 Ctrl+C 均使用 `Process.Kill(entireProcessTree: true)`（.NET 5+ 跨平台树杀）
- 命令查找：Windows 遵循 PATH / PATHEXT；Unix 遵循 PATH。内建命令（如 Windows `echo`）不是可执行文件，必须写 `cmd /c echo ...` 或改用真实二进制（`--help` 示例因此用 `dotnet --version`）
- `--out` 路径在 Windows 上同时接受 `/` 与 `\`
- 捕获按**原始字节**，不按 UTF-8 转码后再计数；runx 自身的人类轨 / JSON 输出为 UTF-8
- `--tee` 转发：捕获仍是原始字节；写入 runx stderr 时用 UTF-8 `Decoder` 流式解码并 Flush（约 4KiB 缓冲），以便实时可见且进程内 `Console.SetError` 测试可观测
- `--env`：Windows 环境块键大小写不敏感，JSON 保留进程块里的**原始键名**（常见 `Path` 而非 `PATH`）；排序按 Ordinal 比较原始键名。Unix 常见 `PATH`
- `--tail-bytes`：尾段按捕获文件中的原始字节切片，不因平台换行做规范化。`text` 使用 UTF-8 替换（U+FFFD），不尝试补全窗口外的残缺字符。人类轨转义控制字符后再写 stdout
- 墙钟计时用 `Stopwatch`，含进程创建开销
- 子进程 stdin 继承；stdout/stderr 重定向
- `--env` 可能含秘密，文档与测试不得把真实密钥写进仓库

## 6. 非目标

- ❌ 不做多轮计时、预热、百分位、资源采集（那是 **timex**）
- ❌ 不做失败重试与退避（那是 **retryx**）
- ❌ 不做环境查询/列出/`--target user|machine`（那是 **envx**）；不改 envx
- ❌ 不写快照文件、不 diff 两份环境（那是 **driftx**）
- ❌ 不加载 `.env`、不 set/unset、不清理 env 再跑、不做环境隔离 / 沙箱
- ❌ 不做 replay / 按记录重跑。`show` 只还原报告，不重新执行 argv
- ❌ 不做 pack zip / 红acted 打包 / `--redact`
- ❌ 不做进程树、文件触及、网络溯源（完整飞行记录器；后续再议）
- ❌ 不写可检索历史，不做记录列表或索引；仅查看调用方给出的一或两个 `--out` 目录
- ❌ `--tail-bytes` 不是全量日志归档，也不做安全擦除
- ❌ 不把尾段 base64 当作脱敏
- ❌ 不因 N 截断 `--out` 或临时捕获文件；未指定 `--timeout` 时不加排空截止。本版将既有 timeout/cancel 覆盖到排空阶段，不新增超时选项
- ❌ 不加 `--cwd`、replay、pack 或环境注入
- ❌ 不做 shell 解析（不走 `cmd /c` 或 `sh -c` 包裹，除非用户把它们写在 `--` 之后）
- ❌ 不做默认把子进程输出回放到 runx **stdout**（会破坏报告与 `--json`）；`--tee` 只转发到 **stderr**。`show` 也不回放完整捕获
- ❌ 人类轨默认不打印环境整表（避免刷屏与泄密）。`run.json` 不写环境键值
- ❌ 截至 v0.5 不做 stdin 命令批处理、不做 JSONL
- ❌ 不改 timex / retryx / envx 的行为或文档契约

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 参数解析 | 2.0.10 | 手写解析 | 全仓统一版本 | ✅ |
| System.Diagnostics.Process | 子进程创建与管理 | BCL 内置 | — | .NET 标准库，跨平台 | ✅ |
| System.Diagnostics.Stopwatch | 墙钟计时 | BCL 内置 | DateTime | 不受系统时钟调整影响 | ✅ |
| System.Environment | 读取当前进程环境块 | BCL 内置 | ProcessStartInfo.Environment | 与默认继承块同源；不走 user/machine | ✅ |
| System.Text.Json 源生成 | `--json` envelope | BCL 内置 | Newtonsoft | conventions §9.1 强制源生成 | ✅ |

无需额外第三方包。测试阶段依赖（xUnit + coverlet）不入发布物。时长解析在本工具内实现（不抽共享库；尚未满足「三个工具同一原因一起变」）。

## 8. AOT 发布配置

csproj 采用 [conventions.md §9.2](../conventions.md) 标准模板（`PublishAot` + `InvariantGlobalization` + `StripSymbols`）。AOT 不支持交叉编译，各 RID 在对应平台编译（CI 矩阵见 conventions §11）。

| RID | 产物命名 |
|-----|----------|
| `win-x64` | `runx.exe` |
| `linux-x64` | `runx` |

体积预算 <15MB，冷启动预算 <100ms。`JsonOut.ToolVersion` 与 csproj `<Version>` 必须同为 `0.14.0`。不覆盖 `runx-v0.4.0`。JSON 继续源生成；记录 DTO 与尾段类型纳入 `RunxJsonContext`。反序列化 `run.json` 也只走该上下文。

## 9. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Runx/` + `tests/Runx.Tests/`
- 分层（conventions §14）：`Program.cs` 纯入口 + `Cli/` + `Cli/Commands/` + `Core/` + `Output/` + `Docs/`；`namespace Runx;`；目录不映射命名空间
- `DurationParser`、`RunReport` 格式化为纯函数；`CommandRunner` 与 `EnvironmentSnapshot` 是 I/O（文件系统 + 进程 + 时钟 + 环境块），测试必须真 spawn / 真读环境
- 命令级覆盖人类轨与 `--json`，根帮助和子命令示例均有对应测试
- 必测（保留 v0.1 / v0.2 / v0.3 / v0.4）：
  - Windows vs Unix 启动夹具（`cmd /c` vs `/bin/sh -c`）
  - `--out` 同时接受 `/` 与 `\`（Windows）
  - 捕获字节与落盘文件长度一致；换行计入字节（不把 CRLF 规范化后再计数）
  - 子进程非 0 → runx 退出 1，JSON `exit_code` 为真实码（不透传）
  - 找不到命令 → 4；非法 timeout → 3；缺 `--` → 2
  - 单段超大与累计溢出的 `--timeout` → `invalid_duration` / 3，且 `--json` 仍有 envelope（`result` 为 null）；`0s` 仍为非法正时长
  - `--timeout` 短于 sleep 夹具 → 124，进程树被杀
  - `--dry-run` 不 spawn、不创建 `--out`
  - `--json` stdout 可解析且不被子进程输出污染
  - `--tee`：stderr 含子进程输出，stdout 仍是报告；`--json --tee` envelope 可解析；`--tee --out` 落盘字节与计数一致；无 `--tee` 时 echo 用例 stderr 仍空
  - 无 `--env` 的 `--json`：`result` **没有** `env` 属性
  - `--env --json`：`env` 为对象；含 PATH 类键（`PATH` / `Path` 大小写不敏感）；键数组 Ordinal 有序；可用测试进程内自设夹具键做正确性，**不断言机器上的秘密值**
  - 人类轨 `--env`：stdout 不含夹具值；`-v --env` 含键数量；`-q --env` 仍只退出码
  - `--dry-run --env --json` 仍带 `env`（将继承、未 spawn）
- v0.4.0 必测：
  - `--tail-bytes` 的 1 与 1048576 接受；0、1048577、空值、符号、小数、空白、非数字在创建 `--out` 与 spawn 之前失败（缺值/重复为 2，空值/非法/越界为 3）
  - 两路不同长度；0 / N / N+1 字节；大于拷贝缓冲的输出。完整捕获长度与 `stdout_bytes` / `stderr_bytes` 不被 N 截断
  - NUL、ESC、非法 UTF-8、多字节字符被截断；人类轨预览不含原始 ESC；`text` 与 JSON 同源
  - 成功、子进程非零、超时、取消都带尾段；退出码与 `exit_code` 含义不变；启动失败 `result=null`
  - stdin 仍继承；`--out` / `--tee` / `--json` / `-q` / `--dry-run` 组合符合本节
  - 未传选项时 JSON 不含 `tail_bytes` / `stdout_tail` / `stderr_tail`；`--dry-run` 只有 `tail_bytes`
  - `--env` 组合只用白名单合成变量做断言，不打印当前真实环境
- v0.5.0 必测：
  - `--out` 后目录含 `stdout`、`stderr`、`run.json`；`run.json` 的 `record_version` 现为 2，`result` 与当时报告一致，且没有 `env` 与尾段。终端 `--json` 仍无 `record_version`
  - 执行后 `show` 的人类轨与该次报告相同；`show --json` 的 `command` 为 `show`，`result` 与记录相同，进程退出码 0
  - 超时记录（执行退出码 124）可被 `show` 还原：`result.timed_out=true`，show 退出码 0
  - `--env` 时终端 JSON 仍有夹具键；`run.json` 文本不含夹具值
  - 篡改捕获大小、删除 stderr、损坏 JSON、`tool` 不对、`record_version` 不为 1 或 2 → 3 / `invalid_record`；目录或 `run.json` 不存在 → 4 / `record_not_found`
  - `show` 加 `--timeout` / `--tee` / `--env` / `--out` / `--dry-run` / `--` → 2，且不启动进程
  - `show --tail-bytes` 的尾段字节与同一次执行时的 v0.4 尾段一致；未传则省略
  - 原子写：成功或失败后目录里都没有临时文件。启动失败不写 `run.json`
  - Windows 上 `show` 的目录同时接受 `/` 与 `\`。捕获含 CRLF 与 LF 时按原始字节计数，show 报告同一字节数
  - `runx -- show` 仍按执行路径找名为 show 的程序，不进入子命令
