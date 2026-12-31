# proctree — 只读进程树查询

> 状态：v0.8.1 当前契约 · 技术栈：C++20（CMake + vcpkg）· 日期：2026-12-31

v0.6.1 兼容修复让 CLI11 参数解析错误在 stderr 给出中文说明、原始错因和 `proctree --help`。JSON 保留 usage_error 和原消息，退出码仍为 2。Windows 正常退出在双流刷新后恢复本次切换的控制台代码页，强制终止无法保证恢复。验收覆盖中文、重定向、未知选项、帮助、双平台 CTest 和 Linux 检测器。

> 遵循 [docs/conventions.md](../conventions.md) 全局契约。平台为 Windows x64 / Linux x64；不覆盖历史产品标签。

## v0.8.1 每个进程节点占一行

用 `proctree --pid 1234 --depth 0` 核对一个进程时，默认显示一行 `名称 [PID]`。Linux 的 `comm` 允许名称内含换行。原生测试用 `prctl(PR_SET_NAME)` 设置测试进程名，再按名称和 PID 分别查询。若把名称内的换行当成节点边界，就会多出一行，若删除换行则无法区分原名。沿用 `pidofx -v` 文本字段的控制字符写法，并把字面反斜杠显示成 `\\`，让换行 `\n` 与两个字符 `\\n` 可以区分。

树节点名称、路径、账户及人读诊断保留中文，把回车和制表显示成 `\r`、`\t`，其他 C0、DEL 和无效 UTF-8 字节显示为 `\xHH`，C1、行段分隔符和双向控制符显示为 `\uHHHH`。高亮只包围转义后的名称。匹配仍使用原名，按名称无匹配返回 1，指定 PID 不存在返回 4。JSON 和 JSONL 的有效 UTF-8 字段解码后保留原值，DOT 沿用自身的引号串规则，`-q` 仍只列 PID。

## v0.8.0 默认按需采集

为脚本取得进程关系时，使用 `proctree --json`。沿用下节 `pstree PID` 与按列查询 `ps` 的对照。选择序列化格式不应自动扩大进程详情采集。快照和监控默认使用原 `--minimal` 的结构，普通节点只有 `pid`、`ppid`、`name` 和 `children`。增加 `--show memory` 只读取内存，不读取账户、路径、会话、WOW64 或命令行。请求 `--format dot` 时才增加图。采集计数器分别验证未请求字段的系统读取和 DOT 构造均为零。

旧脚本确需原全字段和图时改用 `--json --full`。`--minimal` 仍可用，二者不能并用，单独离开 `--json` 也返回 2。Linux 完整命令行可能含敏感参数。无论模式如何，进程名、查询名和自选列仍可能包含私密信息。

祖先链从最外层算起。`--ancestors` 遇到深度上限并挡住了至少一个匹配目标时，`result.target_truncated` 为 true，非静默文本在标准错误提示增加深度。仅截断孩子时 `truncated` 为 true，`target_truncated` 仍为 false。两者均保留查询成功状态。

## v0.7.1 按展示范围构树和读取详情

只查看指定进程及其直接子进程时，可用 `proctree --name proctree --depth 1 --show memory`。`--depth 0` 只保留展示根。若同时指定 `--ancestors`，层数从最外侧祖先计算，目标也可能在显示范围之外。

- 枚举仍须建立完整的 PID、父 PID 和名称索引。先由父边确定孤点与环，再按深度创建展示节点，保留原来的排序、计数和告警。仅因断开环回边而停止时，`truncated` 为假。有实际子节点被深度限制挡住时才为真。同名匹配可产生重叠的结果树，`process_count` 仍计每次展示。
- 使用 `--pid`、`--name` 或 `--depth` 时，每拍只为可见的不同 PID 打开进程读取所请求的详情。重叠节点共用该拍首次读取的值。Linux 保留枚举时的 `stat` 启动刻度，固定目标的 `/proc/<pid>` 目录再复核刻度，之后通过该目录读取命令行、路径、内存和身份。Windows 完整机器结果仍在枚举时查询会话，以保留无法打开进程时可读的会话。打开句柄后，只有进程仍活动、创建时间不晚于快照起点，才读取路径、内存、账户或 WOW64。
- 枚举后无法确认身份或进程已消失时，保留已观察的节点，无法补读的字段按既有规则显示为不可用。时间分辨率和系统时钟变化仍会影响身份判断，同一个进程也可能在采集期间更换程序。快照和父子关系均非原子。无范围限制的全量查询仍在枚举时按列采集，省去二次打开。
- 同机以 `pstree PID` 查看子树，`ps -p PID -o pid,ppid,comm` 核实父 PID。实测不可见的高位 PID 使前者返回空输出和 0，后者只显示表头并返回 1。Proctree 沿用按 PID 不存在返回 4、按名称无匹配返回 1 的契约。两者都须先排除枚举中断。

## v0.7.0 精简机器结果与字段诊断

仿照按列查看进程表的用法，需要进程关系时运行 `proctree --json --minimal`，需要内存时增加 `--show memory`。沿用 v0.6.3 实测的 Windows Toolhelp 和 Linux procfs 采集路径。默认文本树与完整机器输出的字段形状保持。Linux 命令行读取失败现返回 `null`，只有读取成功且格式化后为空才返回 `""`。命令行参数可能含敏感内容，精简模式不读取它们。

- `--minimal` 必须与 `--json` 同用，否则退出 2。快照和监控行都在成功结果的 `query` 中标记 `minimal: true`。每个节点仅保留 `pid`、`ppid`、`name`、`children`。可用 `--show` 选择 `path`（Windows 为 `exe_path`，Linux 为 `exe`）、`memory` 和 `user`。所选字段无法取得时仍出现，值为 null。Linux 查用户名需要 UID，但不在精简结果中附送 UID。仅 `--format dot` 生成并输出 `result.dot`。精简时 `-v` 和 `-q` 均不改变所选字段或图。按本次枚举选择采集项，保留已有树、深度、重复匹配和排序规则。
- `--diagnostics` 按节点说明详情字段 `exe_path/session_id/wow64/uid/cmdline/exe/memory/user` 的采集状态。完整与精简 JSON 都将状态放在节点 `field_status`，文本与 DOT 写到 stderr，仅含 PID、键和状态，`-q` 抑制文本诊断。诊断不增加字段采集，不重复敏感值。状态 `available` 表示已获得，`empty` 表示得到空字符串，`unavailable` 表示请求了但无法获得（如权限、进程消失、账户无法解析），`not_requested` 表示未请求，`not_applicable` 表示平台不适用。进程表自带的状态或线程数不列入详情诊断。
- 成功、错误以及监控每一拍共用[输出 Schema](../schemas/proctree-output.schema.json)。错误不附节点或诊断，沿用原退出码。参数解析错误在进入监控前返回单个错误对象。下文中的全量输出规则仅适用于 `--json --full`。
- 验收保留全量调用计数、深树和失败拍恢复，增加精简按列采集、显式 DOT、诊断与静默、命令行空值及读取错误、真实 CLI 和监控行回归。不增加进程控制或新的系统查询。

## v0.6.3 枚举完整性和按需采集

进程树用来核对可见的父子关系。与 `pstree`、`Get-Process` 一样，普通视图先给名称和 PID，额外信息随输出需要采集。保留现有命令、查询范围、顺序、缺失值、监控节奏和双轨结果。

- 打开进程表和首次枚举失败沿用原有 `permission_denied` 规则。Linux 每次 `readdir` 前清零 errno，返回空且 errno 为零才正常结束。Windows 在 `Process32NextW` 失败时立即取错误码，仅 `ERROR_NO_MORE_FILES` 视作结束。中途因权限不足（Linux EACCES 或 EPERM，Windows ERROR_ACCESS_DENIED 或 ERROR_PRIVILEGE_NOT_HELD）失败返回 5，其他中断返回 1 和 `io_error`。丢弃整拍数据，不能据此报告没有匹配、目标不存在或正常树。单个 PID 消失、可选字段不可读仍按原约定处理。一次查询和单次监控按该拍状态退出，连续监控输出该拍错误后仍可重试。
- 默认文本树、仅 PID 的 `-q` 和没有附加列的 DOT 只需要进程表中的标识、父子关系与名称。Linux 的 stat 和 comm 仍须读取。Windows 不再为这些模式打开进程或查询会话。普通文本和 DOT 按 `--show` 的列请求路径、内存、用户。Linux 仅用户列需要 UID 和用户名查询。`-v` 补路径，`-q` 优先，不读取这些详情或构造 DOT。精简 JSON 只有请求 DOT 才生成图，完整模式始终附图。
- 单次测试通过真实系统枚举获取可用节点后，在下一次取项时注入正常结束、权限失败和其他 I/O 失败。验证失败拍无残留节点、JSON 错误及监控恢复。另以真实自进程和调用次数对照默认、quiet、详细列、DOT 和 JSON。保留现有子进程、目录和真实 OS 回归。完整门禁见[本地任务记录]。不添加产品故障开关、持久配置或写进程操作。

## v0.6.2 日常用法

从当前程序演示子树和父进程链，说明同名进程、快照与进程号的关系。根帮助先列准备步骤和示例，再列完整选项。人类轨对未知选项指出具体参数，JSON 保留原有解析消息。沿用原有选项、数据布局、JSON 字段及退出码。

## 0. v0.6.0 冻结范围

本版覆盖两项任务：按 PID/名称查询子树、祖先链与路径/内存/用户字段；持续观察同一查询并以人类输出或 JSONL 交给后续程序。保留平坦入口、原有查询范围、排序、depth 截断、JSON 字段与退出码。新增独立 `--completion bash|zsh|pwsh` 与 `--man`，按任务组织帮助。

修复自有结果/错误流写失败后仍成功或继续轮询、最大合法 timeout 的时间计算回绕，以及深树构建、复制、销毁、人类/JSON/DOT 输出的递归栈风险。不限制进程数或深度来避开有效负例；不增加杀进程、信号发送或其它业务能力。旧 RSS/duration 溢出和 Linux comm 字节保真回归保持。

历史 v0.5.2 仅去掉 `/proc/<pid>/comm` 内核追加的一个 LF，完整保留名称自身 CR/LF，包括重复换行与 15 字节边界；本版继续保持该兼容行为。

## 1. 一句话定位

proctree 按父子关系展示当前进程快照（pstree 现代版）；**只读，不杀进程、不改优先级、不碰句柄/模块枚举**。

核心边界（防止功能膨胀）：

- 只做「枚举进程 + 组树 + 按 pid/name 过滤展示 + 可选列 + 可选 Graphviz + 可选定时刷新」，不做 kill / 优先级 / 句柄 / 模块 / 端口映射（那是 ownx / pidofx 路线，§6）。
- 输出是进程表**快照**（`--watch` 时重复拍）：Windows Toolhelp 快照近似一致；Linux `/proc` 枚举非原子（消失的 PID 跳过，ppid 指向已消失进程则升格为根）。进程表与时钟都是 I/O。
- 字段因平台而异，全量 schema 键始终出现，本平台不适用则为 `null`（§5）。
- 不提供位置参数，避免 `1234` 是 PID 还是名字的歧义。

## 2. 命令面

```
proctree [options]
proctree --pid <pid>
proctree --pid <pid> --ancestors
proctree --name <name>
proctree --name <name> --ancestors
proctree --pid <pid> --show path
proctree --name <name> --show path,memory,user
proctree --pid <pid> --format dot
proctree --watch --once
proctree --json --watch --once
proctree --name proctree --json --minimal --show memory --diagnostics
proctree --completion bash|zsh|pwsh
proctree --man
```

入口形态论证（conventions §1.1）：proctree 只有一个核心动作——「查询进程树」。参数是名词（pid / name），选项是修饰（`--depth`、`--ancestors`、`--show`、`--format`、`--watch`、`--interval`、`--once`、`--timeout`、`--json`）。`--pid` / `--name` 不是另一套动词，故采用**平坦式**。若做成 `proctree show` / `proctree kill` 子命令，会把尚未批准的杀进程升格进命令面。

对标：Linux `pstree`、PowerShell `Get-Process`、Process Explorer。xutils 侧把树展示做成双轨输出。本版新增帮助配套的静态补全与手册，不做交互 TUI。

JSON envelope 的 `command` 字段恒为工具名 `proctree`（对齐 sizex / timex / headx 平坦式惯例）。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 平坦式；全树 / `--pid` 子树 / `--name` 匹配；`--depth`；只读；双轨输出；Win32 Toolhelp + Linux `/proc` | 最小可用集 |
| v0.1.1（已发布） | `--help` 注明 Linux `comm` 最长 15 字节（`TASK_COMM_LEN`） | 不扩命令面；对齐已有标签 `proctree-v0.1.1` |
| v0.2（已发布） | `--ancestors`：从 `--pid` / `--name` 目标沿 ppid 走到森林根；目标节点仍带子树；祖先路径上的旁系兄弟不出现 | 已实现、合入 master 并以 `proctree-v0.2.0` 打标签发布（本版不覆盖） |
| v0.3（已发布） | `--show path,memory,user`：人类轨按请求追加列；JSON 始终含 `memory`/`user`（及既有 `exe_path`/`exe`） | 已实现、合入 master 并以 `proctree-v0.3.0` 打标签发布（本版不覆盖） |
| v0.4（已发布） | `--format dot`：人类轨输出 Graphviz `digraph`；JSON 同一棵展示树外加 `result.dot` | 已实现、合入 master 并以 `proctree-v0.4.0` 打标签发布（本版不覆盖） |
| v0.5（已发布） | `--watch`：按 `--interval` 轮询同一套枚举；`--once` / `--timeout`；TTY 清屏；非 TTY 每拍完整输出；`--json` 为 JSONL | 已实现、合入 master 并以 `proctree-v0.5.0` 打标签发布（本版不覆盖） |
| v0.5.1（已发布） | 无新 flag | `rss_pages_to_bytes`：驻留页 × 页大小超过 `uint64_t` 返回空；`parse_duration` 超出 `chrono::milliseconds` 的 `ms` / `s` / `m` 为 `invalid_input` / 退出码 3；envelope `version` 升为 `0.5.1` |
| v0.5.2（已交付） | 无新 flag | Linux comm只去除内核追加的一个LF，保留名称自身CR/LF；精确匹配与两轨名字不丢字节 |
| **v0.6.1** | 中文参数指引和控制台恢复 | 命令、结果和退出码保持 |
| v0.6.0 | 任务帮助、静态补全、roff 手册与输出/时间/深树可靠性修复 | 查询和 JSON 模型兼容 |
| v0.6.3 | 检测枚举中断并按输出需要采集详情 | 沿用现有参数和机器字段 |
| 后续候选（仅记录） | macOS `sysctl`/`libproc` | 见 §10 |

v0.5 兼容：不加 `--watch` 时，人类轨与 v0.4 相同（树或 `--format dot`；含 `--show` / `-v`）。JSON envelope `version` 当时升为 `0.5.0`；`query.watch` / `query.once` / `query.interval` 为加性字段（未传 `--watch` 时分别为 `false` / `false` / `null`）。保留 v0.1 / v0.2 / v0.3 / v0.4 测试。

v0.5.1 兼容：命令面、退出码表与 JSON 字段形状与 v0.5.0 相同（envelope `version` 升为 `0.5.1`）。可表示的 RSS 乘积与可表示的 duration 不变。页大小非正、`statm` 读失败，以及乘积超过 `uint64_t` 时 `memory` 仍为 `null`，不改退出码。超出 `chrono::milliseconds` 的 duration 不再回绕成更短或负间隔，而是退出码 3。`0` / `0ms` 仍按原规则：`--interval` 拒绝非正；`--timeout` 的 `0` / `0ms` 仍为 124。不覆盖 `proctree-v0.5.0`。

### 2.0.1 管理入口

`--completion bash|zsh|pwsh` 输出静态脚本，`--man` 输出 roff；均须独立使用，不接受查询、watch、JSON 或帮助版本选项混用。混用、缺值、空值或非法 shell 退出 2，stdout 为空，诊断写 stderr；正常产物无 BOM、LF 换行，不读取快照、不改 profile。补全提供选项与字段/格式/时长候选；PID/名称由用户输入，不执行名称或文件内容。数值候选不是取值上限。PowerShell 无候选时宿主可能回退文件补全，本脚本不修改宿主全局行为。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `QueryResult`。无 `--watch` 时为单个 pretty envelope；`--watch` 时为 JSONL |
| `--minimal` | 与 `--json` 同用，显式选择默认的按需采集模式 |
| `--full` | 与 `--json` 同用，采集全部详情并附图，与 `--minimal` 互斥 |
| `--diagnostics` | 按节点说明字段状态，见文首 |
| `-q, --quiet` | 只输出结果本身：人类轨打印展示树内每个 PID，一行一个（深度优先）。JSON 轨不受 `-q` 影响。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式：人类轨在树行右侧追加本平台路径字段（Windows `exe_path` / Linux `exe`；无路径则省略该后缀）。可叠加 `-vv`：stderr 追加 `process_count=<n> platform=<...>`。stdout 结果轨的树结构不受 `-vv` 影响 |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用（conventions §3.3）。颜色仅点缀过滤目标的 `name`，无色时仍打印 `name [pid]`，信息不丢失 |
| `-h, --help` / `-V, --version` | 帮助 / 版本。版本输出 `proctree 0.8.1` |

**不提供 `--dry-run`**：proctree 是只读工具，无任何修改系统状态的操作，故 `--dry-run` 无意义、不实现。

### 2.2 过滤与深度

| Flag | 说明 |
|------|------|
| `--pid <pid>` | 以该进程为根，带全部后代。与 `--name` 互斥 |
| `--name <name>` | 每个匹配进程各成一棵（带后代）。与 `--pid` 互斥 |
| `--depth <n>` | 从展示根起的最大层数。`n=0` 只打印根、不打印孩子。缺省不限制。必须是 ≥0 的整数 |
| `--ancestors` | 从 `--pid` / `--name` 的每个目标沿 ppid 走到本次快照的森林根，输出「根→…→目标」一条链；目标节点仍带其后代（与单独 `--pid`/`--name` 相同）。祖先路径上的旁系兄弟不出现。无配对 `--no-ancestors` |
| `--show <cols>` | 人类轨在树行右侧按指定顺序追加列。逗号分隔，白名单仅 `path`、`memory`、`user`（大小写敏感）。空白会 trim；空段、空参数、未知列名 → 退出码 **2**。重复列名按首次出现去重。无配对 `--no-show`。缺省不加 `--show` 时人类轨与 v0.2 相同。与 `--format dot` 组合时映射为 DOT `label` 额外列（§2.3.1） |
| `--format <fmt>` | 人类轨输出格式。仅允许 `dot`（大小写敏感）。缺省不加本 flag：人类轨仍是树。未知取值、空参数 → 退出码 **2**。无配对 `--no-format`。不成对 `--format json`（机器轨仍是全局 `--json`） |
| `--watch` | 定时刷新进程树快照。按 `--interval` 轮询同一套枚举与渲染，不杀进程。无配对 `--no-watch`。缺省不加本 flag，与 v0.4 相同（只打一拍） |
| `--interval <duration>` | 拍与拍之间的间隔。缺省 **`1s`**。格式与 watchfile 相同：`Nms` / `Ns` / `Nm`（及字面 `0`）。必须 **> 0**；`0` / `0ms`、非法形态，或超出 `std::chrono::milliseconds` 可表示范围的 `ms` / `s` / `m` → 退出码 **3**。不得先转成有符号再按单位换算。未配 `--watch` 却传本 flag → **2** |
| `--once` | 只打一拍后退出（退出码即该拍；成功为 **0**）。未配 `--watch` 却传本 flag → **2** |
| `--timeout <duration>` | **仅与 `--once` 联用** 的等待上限。进入循环时截止已到且第一拍尚未写出 → **124**。未配 `--once` 却传本 flag → **2**。非法形态，或超出 `std::chrono::milliseconds` 可表示范围的 `ms` / `s` / `m` → **3**（不是 124）。允许 `0` / `0ms`：截止已过，不打第一拍即 124 |

规则：

- `--pid` 与 `--name` 同时出现 → 退出码 **2**（`usage_error`）。
- `--ancestors` 未搭配 `--pid` 或 `--name` → 退出码 **2**（全树已经含祖先，单独升格无意义）。
- 无 `--pid` 且无 `--name`：整棵森林。ppid 不在快照内、或 `pid==ppid` 的节点当根；其余分量各取环内最小 PID 升格为根，每环向 stderr 警告一次。
- `--pid`：PID 不在快照 → **4**（`not_found`）。PID 0 在 Windows 上可能是 Idle，存在则合法。
- `--pid` 非整数或 CLI11 无法解析为无符号 32 位 → **2**。
- `--name` 空字符串 → **3**（`invalid_input`）。
- `--name` 零匹配 → **1**（`no_match`，操作已执行结果为否）。
- `--name` 多个匹配：多个根，按 pid 升序。若某匹配是另一匹配的后代，**两棵都输出**（各自带子树）。
- `--depth` 非法（负数、非整数）→ **2**。
- `--ancestors`：沿 ppid 走到森林根（ppid 不在快照、或 `pid==ppid`、或破环升格的根）。向上走遇到环则停在已访问节点并向 stderr 警告（同 §5.5）。目标已是森林根时，输出与不加 `--ancestors` 相同。
- `--name` + `--ancestors`：每个匹配各自一条祖先链；若两匹配共享前缀，**两棵都输出**（与 v0.1「匹配是另一匹配后代仍两棵都出」一致）。多根按**目标 pid**（匹配进程）升序，不按森林根 pid。
- `--depth` 从**展示根**起算（有 `--ancestors` 时展示根是森林根，不是目标）。
- 子节点在每层按 **pid 升序**，保证同一次快照内人类轨/JSON 顺序稳定。祖先链上每层通常只有一个孩子，排序无可见影响。
- `--show` 可与全树 / `--pid` / `--name` / `--ancestors` / `--depth` 组合。列语义写死：
  - `path`：本平台可执行路径。Windows 用 `exe_path`（`QueryFullProcessImageNameW`）；Linux 用 `exe`（`readlink /proc/<pid>/exe`）。无路径则该后缀省略（同 `-v`）。
  - `memory`：字节整数。Windows 工作集（`GetProcessMemoryInfo` 的 `WorkingSetSize`）；Linux RSS（`/proc/<pid>/statm` 第二字段 × 页大小）。打不开、读失败、页大小非正，或乘积超过 `uint64_t` 则为缺省，人类轨省略该后缀。禁止无符号回绕。
  - `user`：Windows 账户名（`OpenProcessToken` + `LookupAccountSidW`，有域则 `DOMAIN\user`）；Linux 实 UID 对应的用户名（`getpwuid_r`）。失败则人类轨省略。
- `-v` 仍按 v0.2 在 `[pid]` 后追加路径。若 `--show` 已含 `path`，路径只打印一次（按 `--show` 列顺序）。若 `-v` 且 `--show` 不含 `path`，路径仍按 v0.2 出现在 `--show` 其它列之前。
- `-q` 仍只打印 PID，不受 `--show` / `--format` 影响。
- `--format` 可与全树 / `--pid` / `--name` / `--ancestors` / `--depth` / `--show` / `--watch` 组合。未知 `--format` → **2**，发生在快照之前。
- `--watch` 可与全树 / `--pid` / `--name` / `--ancestors` / `--depth` / `--show` / `--format` 组合。每拍走同一套 `take_snapshot` + `build_forest` + `format_dot` / 树渲染，禁止另写一套构图逻辑。
- 第一拍立刻输出，不先睡 `--interval`。`--once` 从不 sleep。
- 未配 `--watch` 却传 `--once` 或 `--interval` → **2**。未配 `--once` 却传 `--timeout` → **2**（因此 `--timeout` 实际上要求 `--watch --once`）。
- `--watch` 非 TTY：**禁止拒绝**。每拍完整打一遍（树 / DOT / `-q` PID 列表）。TTY 且人类轨（非 `--json`）：每拍先输出 `\x1b[2J\x1b[H` 再画；`--json` 不清屏。
- `--json --watch`：stdout 为 JSONL，每拍一行紧凑完整 envelope，禁止包成数组。无 `--watch` 的 `--json` 仍是单个 pretty envelope。
- 长跑（`--watch` 且无 `--once`）：不接受 `--timeout`；Ctrl+C 优雅停止、退出 **0**。该拍若为 1/4/5，按无 `--watch` 同样写错误后**继续**轮询（不是 wait-until）。2/3 只发生在进循环前。

名字匹配（写死）：

- **Windows**：对 Toolhelp `szExeFile` **大小写不敏感**。查询可带或不带 `.exe`（`explorer` 匹配 `explorer.exe`；`explorer.exe` 亦匹配）。不匹配完整路径。
- **Linux**：对 `/proc/<pid>/comm` **精确匹配**（内核 comm 最长 15 字节，截断后的名字才是匹配键；文档与 `--help` 注明）。不匹配 `cmdline` 的 argv0。

### 2.3 人类轨

默认树形。过滤目标（`--pid` 指定的那一个，或 `--name` 的每个匹配）在 TTY 且允许颜色时点缀名称；无 `--pid`/`--name` 时点缀各展示根。`--ancestors` 着色的是目标节点，不是森林根。无色时纯文本。

```
explorer.exe [1234]
├── notepad.exe [5678]
└── cmd.exe [9012]
    └── ping.exe [3456]
```

`-v` 示例（有路径时）：

```
explorer.exe [1234]  C:\\Windows\\explorer.exe
```

规则：

- `-q`：展示树内每个节点的 PID，一行一个，深度优先；无名字、无框线、无 `--show` 列、无 DOT。
- `--show`：在 `name [pid]`（及 `-v` 路径，若适用）之后，按列顺序以两个空格分隔追加有值的列；缺值省略，不打印 `null`。
- `--format dot`：人类轨不打印框线树，改为 Graphviz `digraph`（§2.3.1）。JSON 轨仍输出 envelope（含 `roots` 与 `result.dot`）。
- `--watch`：每拍人类轨与无 `--watch` 时相同。TTY 清屏重画（§2.2）；非 TTY 每拍完整追加。不是交互 TUI（无按键绑定、无光标选择）。
- 失败（退出码 2/3，以及进循环前的 4/5/`--name` 零匹配的 1）：人类轨不写 stdout 树 / DOT；错误写 stderr。`--json` 仍输出 envelope。`--watch --once` 下该拍的 1/4/5 仍按无 `--watch` 写错误后以该拍退出码结束。`--watch --once --timeout` 到期（124）人类轨不写 stdout。
- 不把颜色当作唯一信息。DOT 无颜色。

### 2.3.1 `--format dot`

成功时 stdout 为单个 Graphviz 有向图，从**同一棵展示树**投影（与 JSON `roots` 同源，禁止另走一遍快照或另组树）：

```
digraph {
  1234 [label="explorer.exe"];
  5678 [label="notepad.exe"];
  1234 -> 5678;
}
```

规则（写死）：

- 图头为 `digraph {`，图尾为 `}`。节点声明在前、边在后（先声明子节点再写父→子边）。
- **节点**：Graphviz 节点 ID 为十进制 `pid`；`label` 为进程 `name`（UTF-8）。特殊字符按 DOT 引号串转义：`\` → `\\`，`"` → `\"`，换行 → `\n`。
- **边**：展示树中每个孩子一条 `ppid -> pid`（即父节点 pid → 子节点 pid）。升格为根的孤儿**不**画到快照外父进程的边。多根森林仍是**一个** `digraph`。
- `--show`：按列顺序把有值的列追加进 `label`，以 `\n` 分隔（`name` 在前）。缺值省略。`-v` 且 `--show` 不含 `path` 时，路径仍出现在其它 `--show` 列之前（与树轨一致）。
- `--depth` / `--ancestors` / `--pid` / `--name` 只影响展示树，进而影响 DOT；不另实现一套过滤。
- `--json --format dot`：人类轨不打印；envelope 的 `query.format` 为 `"dot"`，`result.dot` 与「不加 `--json` 时 stdout」字节级相同（含末尾换行）。
- 指定 `--full` 且未指定 `--format` 时，`--json` 仍带 `result.dot`（从同一棵树生成）与 `query.format="tree"`。

### 2.4 stdin

不适用。本版不从 stdin 读 PID 列表，也不把 `-` 当进程名。见 §6。

### 2.5 示例即契约（`--help` 内嵌，每条都有对应测试）

输出因机器而异，测试断言退出码与 JSON 字段形状，**不断言整棵树文本**。

示例 1 — 全树：

```bash
proctree
# → stdout: 进程树（至少含当前 proctree 自身）
# → 退出码 0
```

示例 2 — JSON：

```bash
proctree --json
# → stdout: 单个 JSON envelope（§4.1），tool=proctree，ok=true，result.platform 为 windows 或 linux
# → 退出码 0
```

示例 3 — 按名自发现：

```bash
proctree --name proctree
# → stdout: 以本工具进程为根的子树（Windows 匹配 proctree.exe）
# → 退出码 0
```

示例 4 — 从本工具走到森林根：

```bash
proctree --name proctree --ancestors
# → stdout: 森林根到本工具进程的祖先链（目标仍带子树；Windows 匹配 proctree.exe）
# → 退出码 0
```

示例 5 — 追加路径列：

```bash
proctree --name proctree --show path
# → stdout: 以本工具进程为根的子树，行右侧追加本平台路径（有路径时）
# → 退出码 0
```

示例 6 — Graphviz：

```bash
proctree --name proctree --format dot
# → stdout: 以本工具进程为根的 Graphviz digraph（含该进程 pid）
# → 退出码 0
```

示例 7 — 刷新一拍后退出（smoke 必须能结束）：

```bash
proctree --watch --once
# → stdout: 一棵与无 --watch 时相同的进程树（非 TTY 完整输出，不清屏）
# → 退出码 0
```

示例 8 — JSONL 一拍：

```bash
proctree --json --watch --once
# → stdout: 一行紧凑完整 JSON envelope（不是数组）
# → 退出码 0
```

示例 9 — 仅列出本次查询展示的 PID，供只读核对：

```bash
proctree --name proctree -q
```

示例 10 — 仅附内存值和字段状态

```bash
proctree --name proctree --json --minimal --show memory --diagnostics
```

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填 proctree 触发场景，不改写 0–5/124 的含义。

| 退出码 | 含义 | proctree 触发场景 |
|--------|------|-------------------|
| 0 | 成功 | 成功出树（全树、`--pid` 命中、`--name` 至少一命中）；`--watch --once` 第一拍成功；长跑 Ctrl+C 优雅停止 |
| 1 | 一般性失败 / 结果为否 | `--name` 零匹配（`no_match`）；`--watch --once` 该拍零匹配。进程表枚举中途 I/O 失败（`io_error`）或输出失败也返回 1 |
| 2 | 用法错误 | 未知 flag、单独 `--minimal` 或 `--full`、两者并用、`--pid`+`--name`、单独 `--ancestors`、非法 `--depth`、无法解析的 `--pid`、非法 `--show` 列名/空段/空参数、未知或空 `--format`、未配 `--watch` 却传 `--once`/`--interval`、未配 `--once` 却传 `--timeout` |
| 3 | 输入无效 | `--name` 为空；macOS 等非目标平台（`unsupported_platform`）；`--interval`/`--timeout` 非法 duration，或超出 `chrono::milliseconds` 可表示范围；`--interval` 非正（含 `0` / `0ms`） |
| 4 | 资源不存在 | `--pid` 指定进程不在本次快照 |
| 5 | 权限不足 | 快照本身失败（Toolhelp `CreateToolhelp32Snapshot` 失败，或无法读 `/proc`），以及枚举中途权限不足 |
| 10-63 | 工具自定义 | 暂无占用（本版不占用自定义段） |
| 124 | 超时 | `--watch --once --timeout` 到期仍未写出第一拍 |

本版实际可能出现的退出码：**0、1、2、3、4、5、124**（本机 Windows 实跑覆盖 0/1/2/3/4/124；5 若无法构造则测试 skip 并注明，**不要**把「快照失败退出 5」硬造成 Windows 必过用例；macOS 的 3 仅在该平台出现）。`--show` / `--format` 不新增退出码（非法列名、未知格式走 2）。`--watch` 组合错误走 2；duration 非法或超出 `chrono::milliseconds` 可表示范围走 3。

报错策略：

- 单进程的路径/会话/WOW64/内存/用户查询失败 → 该**字段**为 `null`，**不**把整次命令打成 5。
- 用法/输入错误（2/3）发生在快照之前或平台不受支持时，`result=null`。
- `--pid` 不存在（4）与 `--name` 零匹配（1）：`result=null`。
- `--watch --once --timeout` 到期（124）：`result=null`，`error.code="timeout"`。不写第一拍。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。`command` 恒为 `proctree`。

成功示例（对应 §2.5 示例 2，仅展示一个节点）：

```json
{
  "tool": "proctree",
  "version": "0.8.1",
  "command": "proctree",
  "ok": true,
  "result": {
    "platform": "windows",
    "query": { "kind": "all", "pid": null, "name": null, "ancestors": false, "show": [], "format": "tree", "watch": false, "once": false, "interval": null, "minimal": true },
    "process_count": 1,
    "truncated": false,
    "target_truncated": false,
    "roots": [
      {
        "pid": 0,
        "ppid": 0,
        "name": "System Idle Process",
        "children": []
      }
    ]
  },
  "error": null
}
```

出错示例 — PID 不在快照（退出码 4）：

```json
{
  "tool": "proctree",
  "version": "0.8.1",
  "command": "proctree",
  "ok": false,
  "result": null,
  "error": { "code": "not_found", "message": "进程不存在：4294967294" }
}
```

`--name` 零匹配（退出码 1，`ok=false`）：

```json
{
  "tool": "proctree",
  "version": "0.8.1",
  "command": "proctree",
  "ok": false,
  "result": null,
  "error": { "code": "no_match", "message": "没有匹配的进程：no-such-proctree-name-xyz" }
}
```

用法错误（退出码 2）：`result=null`，`error.code="usage_error"`。

`--json --watch`：每拍一行紧凑 envelope（JSONL），禁止 `[{...},{...}]` 数组包装。`--json --watch --once` 恰好一行。无 `--watch` 的 `--json` 仍是单个 pretty 对象。

`--watch --once --timeout` 到期（退出码 124）：`result=null`，`error.code="timeout"`（pretty 或 JSONL 一行，视是否 `--watch`；本场景必有 `--watch`，故为一行 JSONL）。

### 4.2 result schema

顶层 `result`（成功时）：

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `platform` | string | 否 | `windows` 或 `linux` |
| `query` | object | 否 | `{ kind, pid, name, ancestors, show, format, watch, once, interval }`。`kind` 为 `all` · `pid` · `name`。未用的 `pid`/`name` 为 `null`。`ancestors` 为 bool，未传 `--ancestors` 时为 `false`。`show` 为字符串数组，按 `--show` 去重后的列顺序；未传时为 `[]`。`format` 为 `"tree"` 或 `"dot"`；未传 `--format` 时为 `"tree"`。`watch` 为 bool，未传 `--watch` 时为 `false`。`once` 为 bool，未传 `--once` 时为 `false`。`interval` 在 `--watch` 时为原文字符串（缺省 `"1s"`），否则 `null`（v0.5 加性字段） |
| `process_count` | integer | 否 | 展示树节点数（深度截断之后） |
| `truncated` | bool | 否 | 是否因 `--depth` 丢掉了更深层孩子 |
| `target_truncated` | bool | 否 | 祖先链上的目标是否因深度限制而未显示 |
| `dot` | string | 否 | 从 `roots` 生成的 Graphviz 文本（含末尾换行）。只在 `--format dot` 或 `--full` 时出现 |
| `roots` | array | 否 | 展示根列表，已按 pid 升序 |

全量模式下每个节点字段**始终出现**：

| 字段 | 类型 | Windows | Linux |
|------|------|---------|-------|
| `pid` | uint32 | 非 null | 非 null |
| `ppid` | uint32 | 非 null | 非 null |
| `name` | string | `szExeFile` | `/proc/<pid>/comm`（仅去掉内核追加的一个LF，保留名称自身CR/LF） |
| `exe_path` | string\|null | `QueryFullProcessImageNameW`，拒绝则 `null` | **恒 `null`** |
| `session_id` | integer\|null | `ProcessIdToSessionId`，失败则 `null` | **恒 `null`** |
| `thread_count` | integer\|null | Toolhelp `cntThreads` | **恒 `null`** |
| `wow64` | bool\|null | `IsWow64Process`，打不开则为 `null` | **恒 `null`** |
| `state` | string\|null | **恒 `null`** | `/proc/<pid>/stat` 状态字母（`R`/`S`/`D`/`Z`/`T` 等） |
| `uid` | integer\|null | **恒 `null`** | `/proc/<pid>/status` 的 `Uid:` 实 UID |
| `cmdline` | string\|null | **恒 `null`** | `/proc/<pid>/cmdline`，内部 `\0` 改为空格，去尾部空白；成功读到空值则 `""`，读取失败则 `null` |
| `exe` | string\|null | **恒 `null`** | `readlink /proc/<pid>/exe`，失败 `null` |
| `memory` | integer\|null | 工作集字节，`GetProcessMemoryInfo` 失败则 `null` | RSS 字节（`statm` 驻留页 × 页大小）。读失败、页大小非正或乘积超过 `uint64_t` 则 `null` |
| `user` | string\|null | 账户名（有域则 `DOMAIN\user`），打不开或查找失败则 `null` | 实 UID 用户名（`getpwuid_r`），失败则 `null` |
| `children` | array | 子节点，同 schema | 同左 |

序列化：非 ASCII 进程名原样 UTF-8，不 `\uXXXX` 转义。人类轨与 JSON 轨共用同一 C++ 结构体；`result.dot` 由 `format_dot(roots)` 一次生成。

### 4.3 错误码（error.code）

`usage_error` · `invalid_input` · `unsupported_platform` · `not_found` · `no_match` · `io_error` · `permission_denied` · `timeout`

| code | 退出码 | 场景 |
|------|--------|------|
| `usage_error` | 2 | 非法 flag/参数组合、无法解析的 pid/depth、非法 `--show`、未知或空 `--format`、`--once`/`--interval` 未配 `--watch`、`--timeout` 未配 `--once` |
| `invalid_input` | 3 | `--name` 为空；`--interval`/`--timeout` 非法 duration，或超出 `chrono::milliseconds` 可表示范围；`--interval` 非正 |
| `unsupported_platform` | 3 | 非 Windows/Linux（本版含 macOS） |
| `not_found` | 4 | `--pid` 不在快照 |
| `no_match` | 1 | `--name` 零匹配 |
| `io_error` | 1 | 枚举中途遇到非权限 I/O 错误 |
| `permission_denied` | 5 | 无法取得进程快照，或枚举期间权限不足 |
| `timeout` | 124 | `--watch --once --timeout` 到期未写出第一拍 |

## 5. 平台与编码规则

### 5.1 Windows

- 枚举：`CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS)` + `Process32FirstW` / `Process32NextW`。
- 打开进程仅用 `PROCESS_QUERY_LIMITED_INFORMATION`（及 `IsWow64Process` / `GetProcessMemoryInfo` / `OpenProcessToken` 所需的查询权限）。**永不**请求 `PROCESS_TERMINATE`、`PROCESS_VM_READ`、`PROCESS_SUSPEND_RESUME`。
- 可执行路径：`QueryFullProcessImageNameW`，UTF-16 → UTF-8。
- 进程名：`szExeFile` 经 UTF-16 → UTF-8。
- 内存：`GetProcessMemoryInfo` → `WorkingSetSize`（字节）。
- 用户：`OpenProcessToken(TOKEN_QUERY)` + `GetTokenInformation(TokenUser)` + `LookupAccountSidW`。
- 受保护进程（Idle、部分 System、CSRss 等）打不开时，路径/WOW64/内存/用户为 `null`，节点仍出现。
- `--ancestors` 只读 `PROCESSENTRY32W.th32ParentProcessID`（已在快照内），不再次 `OpenProcess`。

### 5.2 Linux

- 枚举：读 `/proc` 下纯数字目录。某 PID 在读 `stat` 前消失则跳过。
- `ppid`/`state`：解析 `/proc/<pid>/stat`（`comm` 在括号内，可含空格）。
- `comm`：`/proc/<pid>/comm`，仅去掉内核追加的一个LF，保留名称自身CR/LF。匹配键最长 15 字节（内核截断）。
- `cmdline`：二进制读，`\0` → 空格。
- `exe`：`readlink`，无权限或内核线程 → `null`。
- `memory`：读 `/proc/<pid>/statm` 第二字段（驻留页）× `sysconf(_SC_PAGESIZE)`。页大小非正或乘积超过 `uint64_t` 则为 `null`，禁止无符号回绕。换算是可注入纯函数 `rss_pages_to_bytes`；`/proc` 与 `sysconf` 仍是 I/O。
- `user`：已解析的实 UID 经 `getpwuid_r` 得到用户名；查找失败 → `null`（`uid` 数字字段仍可有值）。
- 快照**非原子**：组树时 ppid 已不在本次成功枚举集合中 → 该节点升格为根。
- `--ancestors` 沿 `/proc/<pid>/stat` 已解析的 ppid 上走，不另开枚举。

### 5.3 macOS 与其它

本版 **非运行目标**。可编译；运行返回 `unsupported_platform`、退出码 **3**。不做 `libproc` / `sysctl` kinfo。

Linux 本机未实跑时，交叉编译成功 ≠ 运行验证通过，发版报告必须注明。

### 5.4 编码

所有文本按 UTF-8 处理（conventions §4）。Windows 入口将宽命令行转为 UTF-8（与 hashx/headx/encx 相同）。

### 5.5 环与自指

`pid==ppid` 当根。全量查询对同一 PID 以快照最后一条记录为准。先在父边索引中沿链定位真正的环，仅将环上最小 PID 升格为根，保留原 ppid，遍历时切断指回根的边。每个 PID 在截断前恰出现一次，每个环在 stderr 输出一行警告 `proctree: 检测到进程环，已将 pid=<n> 升格为根`。按名称查找仍为每个匹配独立展开子树，允许重叠。组树保证有限深度。`--ancestors` 向上走遇到已访问 pid 时同样停步并警告，不无限循环。

## 6. 非目标

- ❌ 不杀进程、不改优先级、不发送信号（不是 `kill` / `taskkill`）。
- ❌ 不做句柄枚举、模块列表、端口映射（ownx / 进程详情路线）。
- ❌ 不做交互 TUI（无按键、无选择、无滚动视口）。`--watch` 只是定时重拍快照。
- ❌ `--format` 仅 `dot`，不做 mermaid / json（json 是 `--json`）。`--show` 仅白名单 `path,memory,user`，不扩展其它列。
- ❌ 不做从 stdin 读 PID 列表；不做位置参数 `pid-or-name`。
- ❌ 不做 macOS 真实现（本版）。
- ❌ 不抽取 `xutils-cpp/libs/`（不改 hashx/headx/encx/watchfile/pidofx/ownx 源码）。
- ❌ 不做动态进程补全、profile 自动安装或 AI 增强层。

## 7. 架构

分层对齐 hashx/headx/encx（conventions §14 的 C++ 翻译）。**不**提取 `libs/`。

```
xutils-cpp/
├─ CMakeLists.txt              # 交叉点：追加 apps/proctree 与 tests/proctree
├─ vcpkg.json                  # 仅改 description，不追加依赖
├─ apps/proctree/
│  ├─ CMakeLists.txt
│  └─ src/
│     ├─ main.cpp
│     ├─ cli/                  # CLI11 平坦选项、帮助示例、watch 循环（可注入时钟/sleep）
│     ├─ core/                 # snapshot_* 为 I/O；tree.cpp 为纯函数组树；show.cpp 解析 --show；dot.cpp 从展示树生成 Graphviz；duration.cpp 解析 interval/timeout；memory.cpp 为驻留页 × 页大小纯函数
│     └─ output/               # 双轨；nlohmann-json 只出现在本层；--json --watch 为 compact JSONL
└─ tests/proctree/
```

### 7.1 依赖评估

按 [conventions.md §10](../conventions.md) 六列。C++ 线「AOT 兼容性」列填 **N/A**。

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| CLI11 | 平坦 flag、`--pid`/`--name` 互斥 | vcpkg `cli11` 已有 2.x | 手工 getopt | conventions §5；不新增 CLI 库 | N/A |
| nlohmann-json | `--json` envelope | vcpkg `nlohmann-json` 已有 3.x | 手写拼接 | 与 hashx/headx/encx 同源；仅 output 层 | N/A |
| doctest | 单测与命令级驱动 | vcpkg `doctest` 已有 2.x | Catch2 | 与 hashx 一致。**仅测试，不入发布物** | N/A |
| Win32 Toolhelp | Windows 枚举 | 系统自带 | WTSEnumerateProcesses；NtQuerySystemInformation | 选用 Toolhelp；无需额外依赖 | N/A |
| `/proc` | Linux 枚举 | 内核接口 | libprocps | 选用 `/proc`；无第三方 | N/A |
| C++20 标准库 | 容器 / 可选类型 / chrono | 实现自带 | Graphviz 库 | 组树与 DOT 投影均为纯函数；watch 轮询用 `sleep`（时钟是 I/O，测试可注入） | N/A |

根 `CMakeLists.txt` 不把新 `find_package` 做成全局依赖。OpenSSL 仍只给 hashx，libiconv 仍只给 encx。本机 `VCPKG_ROOT` 用 scoop vcpkg。Windows 可执行文件链 `shell32`（UTF-8 命令行，同 encx）；`proctree_core` 另链 `psapi` / `advapi32`（工作集与账户名）。

## 8. 测试计划

对齐 conventions §6 三层。组树是纯函数；快照与命令级测试必须走真实 I/O，**禁止**把 Toolhelp / `/proc` 当纯函数 mock 掉命令级用例。

### 8.1 核心单元测试（`tree.cpp`，注入 `vector<ProcessRecord>`）

- 父子：A←B←C，全树根为 A，C 在 B 下。
- 孤儿：ppid 不在集合 → 该节点为根。
- `pid==ppid` → 根，不无限递归。
- 环 A↔B、环后代 PID 较小、多环及长链挂环：检查唯一性、根选择、告警及截断。以 1000、10000、50000 节点合成表对照；漂亮 JSON 和紧凑 JSONL 逐字节校对使用显式栈，在小样本上与库序列化结果互证。
- `--depth 0` 若有孩子则截掉并令 `truncated=true`。检查仅有环回边时的反例、含祖先时的展示深度、重叠子树及同 PID 详情复用。
- 按 pid 过滤只保留该子树。
- `--ancestors`：A←B←C 且 B 另有旁系 D，`--pid C --ancestors` 根为 A，链上只有 B→C，不含 D；C 的后代仍保留。
- `--ancestors` 目标已是森林根：与单独 `--pid` 相同。
- `--ancestors` 向上遇环：深度有限且有警告。
- 名字匹配：Windows 规则（忽略大小写、可省略 `.exe`）与 Linux 精确 comm。
- `--show` 解析：合法 `path,memory,user`、去空白、去重；非法列名/空段失败。
- `--format` 解析：仅 `dot` 合法；空 / `tree` / `json` / 其它失败。
- `format_dot`：注入父子树，断言含 `digraph`、节点 `pid`/`name`、边 `父 -> 子`；名字含引号时转义；`--show` 列进入 label；孤儿根不画到缺失父进程的边。
- `parse_duration`：合法 `1s` / `500ms` / `1m` / `0` / `0ms`；非法空串、负值、无单位、`1.5s`、`2h`。`ms` / `s` / `m` 恰好落入 `chrono::milliseconds` 时保留；超出则无值，不经有符号转换或单位换算回绕。`0` / `0ms` 仍为 0。
- `rss_pages_to_bytes`：注入驻留页与页大小；正常值得到字节；`page_size<=0` → nullopt；恰好可表示的乘积保留；超过 `uint64_t` → nullopt，不回绕。
- watch 循环（注入 `query` / `now` / `sleep`）：`--once` 不调用 sleep；截止已到未写出第一拍 → 124。

### 8.2 命令级（拉起真实 `proctree`；自行 Spawn 子进程）

- §2.5 十条 `--help` 示例各一条测试（退出码 0；JSON `tool`/`ok`/`platform`）。示例 6 断言 stdout 含 `digraph`。示例 7 `--watch --once` 能结束。示例 8 `--json --watch --once` 为一行 JSON 且非数组。示例 9 逐行校验 PID。
- `--help` 文本含这十条示例字符串。
- `--help` 含 Linux `comm` 15 字节 / `TASK_COMM_LEN` 说明。
- `-V` → `proctree 0.8.1`。
- 未知 flag → 2；`--pid`+`--name` → 2；单独 `--ancestors` → 2；非法 `--depth` → 2；非法 `--show` 列名 → 2；未知 `--format` → 2；`--once` 或 `--interval` 无 `--watch` → 2；`--timeout` 无 `--once` → 2。
- `--name` 空 → 3；非法 `--interval` / 非正 interval → 3。超出 `chrono::milliseconds` 的 `--interval` / `--timeout`（`ms` / `s` / `m`）→ 3，`--json` envelope 为 `invalid_input` 且 `result` 为 null。`--timeout 0` / `0ms` 仍为 124。
- `--pid` 极大且不存在（如 `4294967294`）→ 4。
- `--name no-such-proctree-name-xyz` → 1。
- `--watch --once --timeout 0` → **124**（命令级可复现，不挂死）。
- 管道下 `--watch --once` stdout 不含清屏序列 `\x1b[2J`。
- Windows Toolhelp 与 Linux `/proc`：`CreateProcess` / `fork+sleep` 启动短睡子进程，`--pid` 该 PID 断言 JSON 子树含该 pid；再跑 `--pid … --ancestors`，断言目标与其 `ppid`（若仍在快照）都在展示树内；再跑 `--json --pid … --show path,memory,user`，断言节点含 `memory`/`user` 键（本进程通常非 null）且 `query.show` 为这三列；再跑 `--format dot` 与 `--json --format dot`，断言人类轨 stdout 与 `result.dot` 相同且含 `digraph` 与该 pid。测完结束子进程（测试夹具清理，不是产品功能）。
- 真实环境的权限限制无法安全构造时单列，注入中断的 5 和 1 均为必测。
- 完整 `--json --full` 不加 `--show` 时节点仍有 `memory`/`user` 键（可为 null）；不加 `--format` 时 `query.format` 为 `"tree"` 且仍有 `result.dot`；不加 `--watch` 时 `query.watch` 为 `false` 且 `query.interval` 为 `null`。

### 8.3 smoke

`scripts/smoke.ps1`：保留 `-V`、无参数、`--json`、`--ancestors`、`--show path`、`--format dot`、`--watch --once` 与 `--json --watch --once`。本版版本期望为 `0.8.1`，保留全部既有用例。本轮不改发行配置。smoke 禁止因非 TTY 挂死。

## 9. 发布

### 9.1 单文件二进制

- 产物：`proctree.exe` / `proctree`。win-x64 优先。C++ 不交叉编译作为发布手段。
- `-V/--version` 输出 `proctree 0.8.1`。计划独立附注标签 `proctree-v0.8.1`。不覆盖既有产品标签。
- 语言标准：C++20。

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `proctree.exe` |
| `linux-x64` | `proctree` |

### 9.2 交叉点登记

| 路径 | 本版改动 |
|------|----------|
| `xutils-cpp/apps/proctree/**` | 版本 0.8.1、按需采集、枚举错误与帮助手册 |
| `xutils-cpp/tests/proctree/**` | 保留 RSS/duration/comm/环/孤儿/排序/depth 回归；新增中断和按需采集用例 |
| `xutils-cpp/CMakeLists.txt` | **不改**（v0.1 已接入） |
| `xutils-cpp/vcpkg.json` | **不改** |
| `scripts/smoke/cases/proctree.ps1` | 精简结果、字段状态与本工具版本串 `0.8.1` |
| `scripts/tests/proctree-*` | 输出边界、两项任务、三 shell 实际消费者 |
| `README.md` | proctree 行 0.8.1 实施状态与能力，不宣称远端发布 |
| `samples/generate.ps1` | 不改 |
| `docs/conventions.md` | 不改 |
| 其它 C++ 工具源码 | 不碰 |

## 10. 未来演进（先记录，不实现）

| 演进项 | 说明 | 归属 |
|--------|------|------|
| macOS `libproc` | 真运行支持 | 按需 |
| 位置参数 `pid-or-name` | 若确认歧义可接受 | 按需 |

## 11. 可靠性与资源边界

树的构建、复制、赋值、销毁及人类/JSON/DOT 遍历采用迭代实现，深度判断和计数在构造展示树时完成。销毁使用节点内临时父指针，不在释放过程中另申请工作内存；JSON 标量转义与数值格式继续由 nlohmann-json 负责，容器写出使用迭代遍历，保持原 pretty/compact 格式与字段排序。人类轨只维护当前下降路径的一个缩进串，避免为待访问兄弟复制完整前缀。

这是栈安全保证，不是固定总内存或固定输出量承诺：结果树与 JSON 结果仍需内存，名称多重匹配按既有语义复制每个目标的子树；漂亮 JSON 和人类树缩进总字节数随深度增长，链形树可达二次方。深树回归使用 20000 节点验证原始失败模式，另以 2000 节点验证漂亮 JSON 的缩进格式；没有向产品施加该样本深度限制。混合深宽树、祖先链和重复匹配另有独立进程回归。

结果流/错误流写失败返回 1；Windows 真实断管应及时停止且尽量只写一条诊断，Unix 保留系统 SIGPIPE。watch 每拍刷新并检查两条流，无法输出时停止，不再无限轮询。长跑 Ctrl+C/SIGTERM 仍优雅退出 0。超时比较已过去的毫秒，避免最大合法 duration 转为时钟刻度时回绕；非法 duration 仍按原退出码 3 拒绝。

## 12. 本版验收

Windows/Linux 原生 Release 完整 CTest、本工具 smoke、两项常见任务及十条帮助示例、三个 shell 真实消费、roff 手册渲染、JSON/JSONL 与错误后恢复、输出失败/信号/时间/深度安全负例全部为必需门禁。深树保留 20000 节点与原始失败证据，Linux 另在 1MiB 栈下复验。真实环境无法安全触发的快照权限失败仍单列跳过。单测注入枚举中断，核对退出码、错误对象和下一拍恢复，同时按输出模式统计实际采集调用。
