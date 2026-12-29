# pidofx — 按进程名列出匹配 PID

> 状态：v0.8.0 分开命令行匹配和显示 · 技术栈：C++（CMake + vcpkg，C++ 线第六个工具）· 版本目标：0.8.0 · 日期：2026-12-29

v0.6.4 兼容修复让 CLI11 参数解析错误在 stderr 给出中文说明、原始错因和 `pidofx --help`。JSON 保留 usage_error 和原消息，退出码仍为 2。Windows 正常退出在双流刷新后恢复本次切换的控制台代码页，强制终止无法保证恢复。验收覆盖中文、重定向、未知选项、帮助、双平台 CTest 和 Linux 检测器。

> 遵循 [docs/conventions.md](../conventions.md) 全局契约

## 现行契约

先按[进程名](#22-位置参数进程名)匹配，再按需增加父进程、路径、启动时间或内存字段。用 `--parent --diagnostics` 区分父进程号与读取失败，详见[枚举与可见性](#v070-枚举与可见性)。

零匹配和部分枚举错误都可能返回 1。脚本请看[错误类别](#4-json-输出)和[退出码](#3-退出码表)。§2.0 记录各字段引入时的兼容条件。

## v0.8.0 分开命令行匹配和显示

在 Ubuntu 上为自建短时进程传入运行时生成的标记，procps-ng 4.0.4 的 `pgrep -f 标记` 只列 PID，`pgrep -af 标记` 才输出完整命令行，目标退出后 `pgrep -f` 返回 1。沿用这个分工，保留 pidofx 的名称精确匹配和字面子串搜索。`-v` 仍表示附进程名，`--json` 只切换格式。

旧版共用匹配和输出开关，导致按参数查找时输出整条命令行，查询词也会进入 JSON。现在匹配后仅按 `--show-command-line` 保留原文。依赖旧输出的脚本需要加这个新选项，并区分 `null` 和空字符串。只显示时按名称命中后再取命令行，避免无关进程的读取失败影响结果。Windows 的 WMI 仍按批获取，按所需 PID 合并和统计。

验收使用运行时生成的标记，检查目标启动前、运行中、退出后的 PID 和双流内容。单测分别注入部分不可读、整批拒绝和整批读取错误，避免把查询失败当作确实没有目标。

<details>
<summary>早期方案和版本沿革</summary>

> 早期设计。v0.5 已发布 **`--started`**。v0.6 把 **内存表** 从 §10 升格为本版定稿：可选 `--memory`，每个匹配进程附带内存字节。缺省不加该 flag 时人类轨与 JSON 进程对象形状与 v0.5 相同（仅 envelope `version` 升为 `0.6.0`）。JSON 字段名写死为 **`rss_bytes`**。Windows 用 `GetProcessMemoryInfo` 的 `WorkingSetSize`（`PROCESS_QUERY_LIMITED_INFORMATION`）；Toolhelp `PROCESSENTRY32` 无工作集字段，无第二来源。Linux 读 `/proc/<pid>/statm` 第二字段（驻留页）× `sysconf(_SC_PAGESIZE)` 换成字节；本版不读 `/proc/<pid>/status` 的 `VmRSS`。页大小与 `/proc` 都是 I/O：换算函数可注入测试。读不到则为 JSON `null`，**不**因此改成退出码 5。禁止假装同一 syscall。只读，不杀进程。不做 `--port`（那是 ownx 的领域）、macOS `libproc`、组树（归 proctree）。不改 proctree / waitx。v0.6.1 是补丁：不新增 flag、不升 minor、不改依赖或 workflow。驻留页 × 页大小超过 `uint64_t` 时换算返回空（JSON `null`），禁止无符号回绕。
> 与 proctree 分界：proctree 出树（已有 `--name` 出子树）；pidofx 出扁平 PID 列表，不复制成第二棵树。`--paths` 只附带路径字符串，`--started` 只附带启动时刻，`--memory` 只附带 RSS 字节，不组树。

</details>

## v0.7.2 命令行搜索中的查询进程

Linux 上用 `pgrep -f 标记`（procps-ng 4.0.4）搜索运行后生成的唯一标记，没有目标时标准输出为空，返回 1。查询参数本身不构成目标。`pidofx --command-line 标记` 沿用这一点，同时保留按字面名称自查的用法。只有查询器自己的 PID 跳过命令行子串匹配。其他进程即使同名或属于父进程，也照常匹配。命令行读取受限仍可能漏掉目标。

若旧脚本唯一的结果来自查询器自己的参数，升级后会得到 `no_match` 和退出码 1。检查工具自身请用 `pidofx pidofx`。JSON 字段和可选信息的采集范围不变。

## v0.7.1 按命中进程读取附加信息

完成进程枚举后，先按名字及可选命令行匹配，再对去重后的 PID 读取路径、启动时刻和内存。Linux 只对命中项读父进程号，同时要求启动时刻时共用一次 `stat` 读取。Windows 直接保留 Toolhelp 已给出的父进程号。命令行本身可参与筛选，`--command-line` 仍会获取可见进程的命令行。

与 `pgrep -x 名称` 一样，Linux 未命中时返回 1。Pidofx 的名字按字面匹配，不把查询当成正则表达式。进程可能在枚举和读取之间退出或被其他进程复用 PID。读不到单项信息时保留命中，路径、启动时刻及内存以 JSON 的 null 表示，父进程号按原有 `--diagnostics` 规则说明是否可用。枚举中断仍丢弃全部结果。

## v0.7.0 枚举与可见性

- 只读查询当前用户在本次快照中可见的进程。会话、权限、PID 命名空间、系统对 `/proc` 的限制及进程退出都可能影响可见范围。快照成功只代表枚举正常结束，零匹配只说明在这个范围内未发现目标。
- Linux 每次 `readdir` 前重置 `errno`，仅在返回空指针且 `errno=0` 时正常结束。Windows `Process32NextW` 返回假后立即读取 `GetLastError`，仅 `ERROR_NO_MORE_FILES` 是正常结束。中途异常丢弃已读记录，不做匹配或后续 WMI 查询。权限拒绝返回 5 / `permission_denied`，其他中断返回 1 / `io_error`。JSON 均为 `ok=false`、`result=null`。人类轨仅在 stderr 说明原因。快照打开失败沿用原约定。
- 新增显式 `--parent --diagnostics` 区分父进程号读取成功与不可用。原有整数 `ppid`、无诊断时的表格和 JSON 字段保持不变。单个进程信息不可读仍按原规则处理。

## v0.6.5 日常用法

按名称查 PID 时说明名称可重复、空结果和快照时效，避免把同名进程当成同一实例。根帮助先列准备步骤和示例，再列完整选项。人类轨对未知选项指出具体参数，JSON 保留原有解析消息。沿用原有选项、数据布局、JSON 字段及退出码。

## 1. 一句话定位

pidofx 按进程名列出本次快照里匹配的 PID（可选附名称、命令行、父 PID、可执行路径、启动时刻、RSS 字节）；**只读，不杀进程、不改优先级、不组树**。v0.6 起可选 `--memory`：每个命中附带内存字节。

核心边界（防止功能膨胀）：

- 只做「枚举进程 + 按名（及可选 cmdline）过滤 + 列出 PID（及可选 ppid / 路径 / 启动时刻 / RSS 字节）」，不做 kill / 端口映射 / 句柄 / 模块（那是 ownx / 后续版本，§6）。
- 输出是**一次快照**：Windows Toolhelp 快照近似一致；Linux `/proc` 枚举非原子（消失的 PID 跳过）。进程枚举是 I/O。
- 与 proctree 分工：proctree 展示父子树；pidofx 按名查扁平列表。禁止把 `--name` 子树复制进本工具。`--parent` 附带数字 ppid，可选诊断其读取状态；`--paths` 只附带路径；`--started` 只附带启动时刻；`--memory` 只附带 RSS 字节，不展开祖先链、不组树。
- 与 ownx 分工：ownx 按监听端口或打开的文件反查进程。禁止把 `--port` 塞进 pidofx。
- 人类默认轨一行一个 PID（管道友好）。经典 Linux `pidof` 用空格分隔同一行；本工具不模仿该格式。

## 2. 命令面

```
pidofx <name>... [options]
```

入口形态论证（conventions §1.1）：pidofx 只有一个核心动作——「按名列出匹配进程」。参数是名词（进程名），选项是修饰（`--json`、`-v`、`--command-line`、`--show-command-line`、`--parent`、`--diagnostics`、`--paths`、`--started`、`--memory`）。做成 `pidofx list` 子命令会把尚未批准的 kill 升格进命令面。故采用**平坦式**。

对标：Linux `pidof`、`pgrep -f` / `pgrep -l`、PowerShell `Get-Process -Name`、`Get-CimInstance Win32_Process`。xutils 侧做成双轨输出；本版不做端口、组树。

JSON envelope 的 `command` 字段恒为工具名 `pidofx`（对齐 sizex / timex / proctree 平坦式惯例）。

### 2.0 版本分期

<details>
<summary>展开历次版本的能力与兼容差异</summary>

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 平坦式；一个或多个进程名；Windows Toolhelp + Linux `/proc/comm`；双轨；`-v` 附名称 | 最小可用集；已实现、合入 master 并以 `pidofx-v0.1.0` 打标签发布 |
| v0.2（已发布） | `--command-line`：名字或 cmdline 子串匹配；`-v` 展示 cmdline；Windows WMI `Win32_Process.CommandLine`；Linux `/proc/<pid>/cmdline` | 已实现、合入 master 并以 `pidofx-v0.2.0` 打标签发布（本版不覆盖） |
| v0.3（已发布） | `--parent`：每个匹配进程附带 ppid；Windows Toolhelp `th32ParentProcessID`；Linux `/proc/<pid>/stat` | 已实现、合入 master 并以 `pidofx-v0.3.0` 打标签发布（本版不覆盖） |
| v0.4（已发布） | `--paths`：每个匹配进程附带可执行路径；Windows `QueryFullProcessImageNameW`（失败再试 Toolhelp 模块 `szExePath`）；Linux `/proc/<pid>/exe` | 已实现、合入 master 并以 `pidofx-v0.4.0` 打标签发布（本版不覆盖） |
| v0.5（已发布） | `--started`：每个匹配进程附带启动时刻（UTC RFC3339）；JSON 字段名写死 `started_at`；Windows `GetProcessTimes`；Linux `/proc/<pid>/stat` `starttime` 换墙钟 | 已实现、合入 master 并以 `pidofx-v0.5.0` 打标签发布（本版不覆盖） |
| v0.6（已发布） | `--memory`：每个匹配进程附带 RSS 字节；JSON 字段名写死 `rss_bytes`；Windows `GetProcessMemoryInfo` `WorkingSetSize`；Linux `/proc/<pid>/statm` 驻留页 × 页大小 | 已实现、合入 master 并以 `pidofx-v0.6.0` 打标签发布（本版不覆盖）；无该 flag 时人类轨与 JSON 进程对象形状与 v0.5 相同（当时 envelope `version` 升为 `0.6.0`） |
| v0.6.1（已发布） | 无新 flag | `rss_pages_to_bytes`：`resident_pages × page_size` 超过 `uint64_t` 时返回空，禁止无符号回绕；envelope `version` 升为 `0.6.1` |
| v0.6.2（已发布） | 无新 flag | Linux读取comm时只移除内核追加的一个LF，保留名称自身末尾CR/LF；维持精确15字节匹配，envelope版本升为`0.6.2` |
| v0.7 | `--parent --diagnostics` 和枚举中断诊断 | 读取状态独立于 ppid 数值，快照中途失败不输出残缺结果 |
| **v0.6.4** | 中文参数指引和控制台恢复 | 命令、结果和退出码保持 |
| v0.6.3 | 无新 flag | 成功查询、帮助和版本在标准输出或诊断流写入/刷新失败时退出 1；既有非零业务退出码不变 |
| 后续候选（仅记录不实现） | `--port`（归 ownx）、macOS `libproc`、杀进程、组树（归 proctree） | 见 §10 |

</details>

v0.6 兼容说明：不传 `--memory` 时，名字匹配、人类默认一行 PID、`-v` 的 `pid<TAB>name`、JSON 进程对象仅 `pid`/`name`（无 `--command-line` 时不出现 `command_line` 键，无 `--parent` 时不出现 `ppid` 键，无 `--paths` 时不出现 `exe_path` 键，无 `--started` 时不出现 `started_at` 键，且**不出现 `rss_bytes` 键**）与 v0.5 相同。后续扩展**不得**把 `--port` 做成 pidofx 的领域，也不得把组树复制进本工具。

v0.6.2 保留 Linux 进程名末尾的 CR/LF，按字节精确匹配。命令、退出码和 JSON 结构不变。

v0.6.1 兼容：命令面、退出码与 JSON 字段形状与 v0.6.0 相同（envelope `version` 升为 `0.6.1`）。可表示的驻留页乘积不变。`page_size<=0`、解析失败，以及乘积超过 `uint64_t` 时 `rss_bytes` 仍为空 / JSON `null`，不改退出码。不覆盖 `pidofx-v0.6.0`。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `QueryResult` |
| `-q, --quiet` | 只输出结果本身：人类轨一行一个 PID。JSON 轨不受 `-q` 影响。**-q 与 -v 同现时 -q 优先**；有 `--parent` / `--paths` / `--started` / `--memory` 时也不打印 ppid / 路径 / 启动时刻 / RSS |
| `-v, --verbose` | 详细模式：无 `--show-command-line` 时每行 `pid<TAB>name`；有 `--parent` / `--paths` / `--started` / `--memory` 时附加列紧挨 PID（见 §2.2.2–§2.2.5）。可叠加 `-vv`：stderr 追加 `match_count=<n> platform=<...>`。stdout 结果轨不受 `-vv` 影响 |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用（conventions §3.3）。颜色仅点缀 `-v` 行的 `name`，无色时仍打印 name，信息不丢失 |
| `-h, --help` / `-V, --version` | 帮助 / 版本。版本输出 `pidofx 0.8.0` |

**不提供 `--dry-run`**：pidofx 是只读工具，无任何修改系统状态的操作，故 `--dry-run` 无意义、不实现。

### 2.2 位置参数：进程名

| 项 | 说明 |
|----|------|
| `<name>...` | 一个或多个进程名。至少一个。多个名为**并集**：任一查询命中即入结果。按 **pid 升序**，同 pid 去重 |

规则：

- 无位置参数 → 退出码 **2**（`usage_error`）。
- 任一名字为空字符串 → 退出码 **3**（`invalid_input`），发生在快照之前。
- 至少一命中 → **0**。
- 零匹配 → **1**（`no_match`，操作已执行结果为否）。
- 不提供 `--name` flag（那是 proctree 的树过滤）；本工具用位置参数。
- 不把 `-` 当作 stdin；`-` 就是要查找的进程名。

名字匹配（写死，与 proctree `--name` 规则对齐，但不组树）：

- **Windows**：对 Toolhelp `szExeFile` **大小写不敏感**。查询可带或不带 `.exe`（`explorer` 匹配 `explorer.exe`；`explorer.exe` 亦匹配）。不匹配完整路径。
- **Linux**：读取 `/proc/<pid>/comm` 时只移除内核记录末尾追加的**一个 LF**，保留名字自身的 CR/LF（它们计入15字节），不做 trim；对 `/proc/<pid>/comm` **精确匹配**（内核 comm 最长 15 字节，截断后的名字才是匹配键；文档与 `--help` 注明）。无 `--command-line` 时不匹配 `cmdline` 的 argv0。

### 2.2.1 命令行匹配和显示

| 选项 | 作用 |
|------|------|
| `--command-line` | 在名称匹配外，允许其他进程的命令行子串命中。仅匹配时，JSON 的 `queries` 为 `null`，省略进程的 `command_line` 字段。 |
| `--show-command-line` | 为命中进程输出命令行原文。单用仍按名称匹配，与上一项同用时恢复查询词和命令行的输出。 |

两项均为无值开关。多个查询词取并集，同一 PID 去重后按 PID 升序输出。Windows 子串匹配仅折叠 ASCII 大小写，Linux 区分大小写。当前查询进程只参与名称匹配。空命令行和未读到的命令行都不参与子串匹配。

- 文本显式显示时追加最后一列，未读到时留空。名称、路径和命令行转义控制字符，防止换行或破坏列边界。`-q` 只输出 PID，省去单纯为显示而做的读取。
- JSON 显式显示时，`command_line` 保留读到的值。空串表示读到了空命令行，`null` 表示未读到。
- 部分不可读仍按可见范围匹配。成功的文本输出在 stderr 提示数量，成功 JSON 的 `command_line_unavailable` 返回计数。若没有命中，`no_match` 的消息也提示数量。查询失败或有待读进程且全部不可读时，按权限拒绝或其他错误分别返回 5 或 1，结果为 `null`。

### 2.2.2 `--parent`（v0.3）

| Flag | 说明 |
|------|------|
| `--parent` | 布尔 flag，无短 flag、不取值。无配对 `--no-parent`。不参与匹配，只附加展示字段 |

有该 flag 时：

- 每个命中进程附带 **ppid**（父进程 ID）。不按 ppid 过滤，不展开祖先，不组树。
- **Windows**：Toolhelp `PROCESSENTRY32W.th32ParentProcessID`（与 pid/name 同一次快照，无额外 I/O）。
- **Linux**：读 `/proc/<pid>/stat`，按内核格式解析括号后的 ppid 字段。读失败或进程已消失则 `ppid=0`，该进程若已有 `comm` 仍可按名命中。
- **人类默认轨**（未 `-v`、未 `-q`）：每行 `pid<TAB>ppid`。有 `--paths` / `--started` / `--memory` 时见 §2.2.3–§2.2.5。
- **仅 `-v` 且未 `-q`**：
  - 无 `--show-command-line`：`pid<TAB>ppid<TAB>name`
  - 有 `--show-command-line`：`pid<TAB>ppid<TAB>name<TAB>command_line`（第四列可空）
  - 有 `--paths` / `--started` / `--memory` 时路径、启动时刻与 RSS 插在 ppid 之后、name 之前，见 §2.2.3–§2.2.5。
- **`-q` 优先**：即使有 `--parent` 也只印 PID。
- JSON 每个 process **增加** `ppid`（uint32，始终出现，非 null）。写死为省略/null 二选一中的「有 flag 才出现、值为整数」：无 `--parent` 时**不得**出现 `ppid` 键。

无该 flag 时不把 ppid 写入输出；JSON 进程对象不出现 `ppid` 键。Windows 仍可在快照结构里带上该字段，但两轨都不得打印。Linux 无该 flag 且无 `--started` 时不读 `/proc/<pid>/stat`。

`--parent` 后面的非 option 词仍是位置参数进程名（例如 `pidofx --parent foo` 表示查询 `foo`）。

#### `--diagnostics`（v0.7）

仅配合 `--parent` 使用，缺少 `--parent` 返回 2 / `usage_error`，不枚举进程。JSON 为每条记录增加 `ppid_status`。人类轨在父 PID 后紧接一列相同的状态，后续列顺序不变。`-q` 人类轨仍只显示 PID，JSON 仍给出诊断。

| `ppid_status` | 含义 |
|---|---|
| `available` | Windows 已取得 Toolhelp 条目或 Linux 已正确解析 stat，原值可以是 0 |
| `unavailable` | Linux 文件不可读、进程消失或字段无效，兼容值 `ppid=0` |

状态只描述本次读数，不能证明父进程仍在运行、此刻可见或 PID 尚未复用。不探测父进程，不尝试提升权限。Linux 同时需要启动时刻时复用该进程的同一份 stat。

### 2.2.3 `--paths`（v0.4）

| Flag | 说明 |
|------|------|
| `--paths` | 布尔 flag，无短 flag、不取值。无配对 `--no-paths`。不参与匹配，只附加展示字段。JSON 字段名写死为 **`exe_path`**（不用 `path`） |

有该 flag 时：

- 每个命中进程附带 **可执行路径**。不按路径过滤，不组树。
- **Windows**：先 `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `QueryFullProcessImageNameW`；失败再试 Toolhelp `CreateToolhelp32Snapshot(TH32CS_SNAPMODULE, pid)` 的第一个模块 `szExePath`。两者都拿不到则为空。
- **Linux**：`readlink /proc/<pid>/exe`。读失败（内核线程、权限、进程已消失）则为空。
- 单 PID 读不到路径**不**改成退出码 5；只有整次快照无权限才是 5。
- **人类默认轨**（未 `-v`、未 `-q`）：
  - 无 `--parent`：每行 `pid<TAB>exe_path`（空路径仍保留 TAB，第二列可空）
  - 有 `--parent`：每行 `pid<TAB>ppid<TAB>exe_path`
  - 有 `--started` / `--memory` 时启动时刻与 RSS 接在路径之后，见 §2.2.4、§2.2.5。
- **仅 `-v` 且未 `-q`**（cmdline 仍在 name 之后）：
  - 无 `--parent`：`pid<TAB>exe_path<TAB>name`；有 `--show-command-line` 再追加 `<TAB>command_line`
  - 有 `--parent`：`pid<TAB>ppid<TAB>exe_path<TAB>name`；有 `--show-command-line` 再追加 `<TAB>command_line`
  - 有 `--started` / `--memory` 时启动时刻与 RSS 接在路径之后、name 之前，见 §2.2.4、§2.2.5。
- **`-q` 优先**：即使有 `--paths` 也只印 PID。
- JSON 每个 process **增加** `exe_path`：读到为 UTF-8 字符串，读不到为 **`null`**。无 `--paths` 时**不得**出现 `exe_path` 键。

无该 flag 时不读取路径；JSON 进程对象不出现 `exe_path` 键。Linux 无该 flag 时不读 `/proc/<pid>/exe`。Windows 无该 flag 时不 `OpenProcess` 取路径、不打模块快照。

`--paths` 后面的非 option 词仍是位置参数进程名（例如 `pidofx --paths foo` 表示查询 `foo`）。

### 2.2.4 `--started`（v0.5）

| Flag | 说明 |
|------|------|
| `--started` | 布尔 flag，无短 flag、不取值。无配对 `--no-started`。不参与匹配，只附加展示字段。JSON 字段名写死为 **`started_at`**（不用 `start_time` / `creation_time`） |

有该 flag 时：

- 每个命中进程附带 **启动时刻**。不按启动时间过滤，不组树。
- **格式**（两轨同源）：UTC RFC3339，秒级，`Z` 后缀，形如 `2026-09-20T05:12:34Z`。无小数、无时区偏移。Windows `FILETIME` 截断到秒；Linux tick 换算后取整数秒。
- **Windows**：`OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `GetProcessTimes` 取 `CreationTime`。Toolhelp `PROCESSENTRY32` **没有**创建时间字段，本版不以 WMI / `NtQuerySystemInformation` 作为第二来源。拿不到则为空。
- **Linux**：读 `/proc/<pid>/stat` 最后一个 `)` 之后第 20 个字段 `starttime`（自开机的 clock ticks），读 `/proc/stat` 的 `btime`（开机 Unix 秒），`sysconf(_SC_CLK_TCK)` 得 HZ，墙钟 Unix 秒 = `btime + starttime / HZ`。`btime` 每个快照读一次。读失败、HZ 无效、或进程已消失则为空。时钟与 `/proc` 都是 I/O，不是纯函数。
- 单 PID 读不到启动时刻**不**改成退出码 5；只有整次快照无权限才是 5。
- **人类默认轨**（未 `-v`、未 `-q`）：启动时刻在 PID 旁打印，列顺序为已有附加列之后（与 `--paths` 叠列规则一致）：
  - 仅 `--started`：每行 `pid<TAB>started_at`（空时刻仍保留 TAB，第二列可空）
  - `--parent --started`：每行 `pid<TAB>ppid<TAB>started_at`
  - `--paths --started`：每行 `pid<TAB>exe_path<TAB>started_at`
  - `--parent --paths --started`：每行 `pid<TAB>ppid<TAB>exe_path<TAB>started_at`
  - 有 `--memory` 时 RSS 接在启动时刻之后，见 §2.2.5。
- **仅 `-v` 且未 `-q`**（cmdline 仍在 name 之后）：
  - 仅 `--started`：`pid<TAB>started_at<TAB>name`；有 `--show-command-line` 再追加 `<TAB>command_line`
  - 有 `--parent` / `--paths` 时按上表在 name 前插入对应列。
  - 有 `--memory` 时 RSS 接在启动时刻之后、name 之前，见 §2.2.5。
- **`-q` 优先**：即使有 `--started` 也只印 PID。
- JSON 每个 process **增加** `started_at`：读到为上述 RFC3339 字符串，读不到为 **`null`**。无 `--started` 时**不得**出现 `started_at` 键。

无该 flag 时不读取启动时刻；JSON 进程对象不出现 `started_at` 键。Linux 无该 flag 且无 `--parent` 时不读 `/proc/<pid>/stat`；无该 flag 时不读 `/proc/stat` 的 `btime`。Windows 无该 flag 时不 `GetProcessTimes`。

`--started` 后面的非 option 词仍是位置参数进程名（例如 `pidofx --started foo` 表示查询 `foo`）。

秒级误差（写入契约）：Linux `btime` 只有秒、`starttime` 按 tick 取整，墙钟相对 NTP 可能偏差。命令级对照允许 **±2 秒**。换算公式本身用注入的 `btime` / `CLK_TCK` / `starttime` 做单测，不把真实时钟当纯函数 mock 掉命令级用例。

### 2.2.5 `--memory`（v0.6）

| Flag | 说明 |
|------|------|
| `--memory` | 布尔 flag，无短 flag、不取值。无配对 `--no-memory`。不参与匹配，只附加展示字段。JSON 字段名写死为 **`rss_bytes`**（不用 `memory` / `working_set`） |

有该 flag 时：

- 每个命中进程附带 **RSS 字节**。不按内存过滤，不组树。
- **单位**（两轨同源）：字节整数，无单位后缀、无千分位。人类轨十进制；JSON 无符号整数。
- **Windows**：`OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `GetProcessMemoryInfo` 取 `PROCESS_MEMORY_COUNTERS.WorkingSetSize`（已是字节）。Toolhelp `PROCESSENTRY32` **没有**工作集字段，本版不以 WMI `WorkingSetSize` / `NtQuerySystemInformation` 作为第二来源。拿不到则为空。
- **Linux**：读 `/proc/<pid>/statm`，取第二字段（resident set size，单位为页），乘以 `sysconf(_SC_PAGESIZE)` 得字节。契约写死这条换算；本版**不**读 `/proc/<pid>/status` 的 `VmRSS`（kB）。页大小每个进程查询时读取（`sysconf`）；`page_size<=0`、解析失败，或乘积超过 `uint64_t` 则为空，禁止无符号回绕。`/proc` 与页大小都是 I/O，不是纯函数。
- 单 PID 读不到 RSS**不**改成退出码 5；只有整次快照无权限才是 5。
- **人类默认轨**（未 `-v`、未 `-q`）：RSS 在已有附加列之后（`--started` 之后）：
  - 仅 `--memory`：每行 `pid<TAB>rss_bytes`（空值仍保留 TAB，第二列可空）
  - `--parent --memory`：每行 `pid<TAB>ppid<TAB>rss_bytes`
  - `--paths --memory`：每行 `pid<TAB>exe_path<TAB>rss_bytes`
  - `--started --memory`：每行 `pid<TAB>started_at<TAB>rss_bytes`
  - `--parent --paths --started --memory`：每行 `pid<TAB>ppid<TAB>exe_path<TAB>started_at<TAB>rss_bytes`
- **仅 `-v` 且未 `-q`**（cmdline 仍在 name 之后）：
  - 仅 `--memory`：`pid<TAB>rss_bytes<TAB>name`；有 `--show-command-line` 再追加 `<TAB>command_line`
  - 有 `--parent` / `--paths` / `--started` 时按上表在 name 前插入对应列。
- **`-q` 优先**：即使有 `--memory` 也只印 PID。
- JSON 每个 process **增加** `rss_bytes`：读到且乘积可装入 `uint64` 时为无符号整数；读不到、页大小无效或乘积溢出为 **`null`**。无 `--memory` 时**不得**出现 `rss_bytes` 键。

无该 flag 时不读取内存；JSON 进程对象不出现 `rss_bytes` 键。Linux 无该 flag 时不读 `/proc/<pid>/statm`。Windows 无该 flag 时不 `GetProcessMemoryInfo`。与 `--paths` / `--started` 叠用时各自 `OpenProcess`，禁止假装同一 syscall。

`--memory` 后面的非 option 词仍是位置参数进程名（例如 `pidofx --memory foo` 表示查询 `foo`）。

工作集/RSS 是瞬时值：两次快照之间可以变化。命令级只断言形状（整数或空/null）与自发现至少一项为正整数；不把两次 `GetProcessMemoryInfo` / `statm` 读数当作必须相等。换算公式本身用注入的驻留页与页大小做单测，覆盖正常值、非正页大小、恰好可表示的边界与溢出边界。

### 2.3 人类轨

默认一行一个 PID，无名字、无表头。

```
6240
9012
```

`-v` 示例（无 `--show-command-line`、无 `--parent`、无 `--paths`、无 `--started`、无 `--memory`）：

```
6240	pidofx.exe
```

`--parent` 示例（无 `-v`）：

```
6240	4120
```

`-v --parent` 示例：

```
6240	4120	pidofx.exe
```

`--paths` 示例（无 `-v`）：

```
6240	C:\...\pidofx.exe
```

`-v --paths` 示例：

```
6240	C:\...\pidofx.exe	pidofx.exe
```

`--parent --paths` 示例（无 `-v`）：

```
6240	4120	C:\...\pidofx.exe
```

`--started` 示例（无 `-v`）：

```
6240	2026-09-20T05:12:34Z
```

`-v --started` 示例：

```
6240	2026-09-20T05:12:34Z	pidofx.exe
```

`--parent --paths --started` 示例（无 `-v`）：

```
6240	4120	C:\...\pidofx.exe	2026-09-20T05:12:34Z
```

`--memory` 示例（无 `-v`）：

```
6240	12345678
```

`-v --memory` 示例：

```
6240	12345678	pidofx.exe
```

`--parent --paths --started --memory` 示例（无 `-v`）：

```
6240	4120	C:\...\pidofx.exe	2026-09-20T05:12:34Z	12345678
```

`-v --show-command-line` 示例：

```
6240	pidofx.exe	"C:\...\pidofx.exe" --show-command-line pidofx
```

`-v --parent --show-command-line` 示例：

```
6240	4120	pidofx.exe	"C:\...\pidofx.exe" --parent --show-command-line pidofx
```

`-v --parent --paths --show-command-line` 示例：

```
6240	4120	C:\...\pidofx.exe	pidofx.exe	"C:\...\pidofx.exe" --parent --paths --show-command-line pidofx
```

规则：

- `-q`：与默认相同，一行一个 PID；并抑制 `-vv` 写到 stderr 的摘要；有 `--show-command-line` / `--parent` / `--paths` / `--started` / `--memory` 时也不打印额外列。
- 失败（退出码 2/3/5，以及零匹配或枚举中断的 1）：人类轨不写 stdout；错误写 stderr。`--json` 仍输出 envelope。
- 不把颜色当作唯一信息。

### 2.4 stdin

不适用。v0.6 不从 stdin 读名字列表。见 §6。

### 2.5 示例即契约（`--help` 内嵌，每条都有对应测试）

输出因机器而异，测试断言退出码与 JSON 字段形状，**不断言具体 PID 数值**（自发现除外：断言至少一命中且 pid 为整数）。

示例 1 — 按名自发现：

```bash
pidofx pidofx
# → stdout: 至少一行 PID（含本工具进程；Windows 匹配 pidofx.exe）
# → 退出码 0
```

示例 2 — JSON：

```bash
pidofx --json pidofx
# → stdout: 单个 JSON envelope（§4.1），tool=pidofx，ok=true，result.platform 为 windows 或 linux，processes 至少一项，进程对象无 command_line 键、无 ppid 键、无 exe_path 键、无 started_at 键、无 rss_bytes 键
# → 退出码 0
```

示例 3 — 命令行匹配 / 展示：

```bash
pidofx --command-line pidofx
# → stdout: 至少一行 PID（自身按名字命中）
# → 退出码 0
```

示例 4 — JSON 按名称或命令行匹配：

```bash
pidofx --json --command-line pidofx
# → stdout: queries 为 null，command_line_unavailable 为未读到的数量，进程对象只含 pid、name
# → 退出码 0
```

示例 5 — 附带 ppid：

```bash
pidofx --parent pidofx
# → stdout: 至少一行 `pid<TAB>ppid`（两列均为十进制整数）
# → 退出码 0
```

示例 6 — JSON 带 ppid：

```bash
pidofx --json --parent pidofx
# → stdout: envelope 同示例 2，且每个 process 含 ppid（uint32，非 null）；无 command_line / exe_path / started_at / rss_bytes 键
# → 退出码 0
```

示例 7 — 附带可执行路径：

```bash
pidofx --paths pidofx
# → stdout: 至少一行 `pid<TAB>exe_path`（第一列为十进制整数；第二列可空）
# → 退出码 0
```

示例 8 — JSON 带 exe_path：

```bash
pidofx --json --paths pidofx
# → stdout: envelope 同示例 2，且每个 process 含 exe_path（string 或 null）；无 command_line / ppid / started_at / rss_bytes 键。自发现至少一项 exe_path 为含 pidofx 的非空字符串
# → 退出码 0
```

示例 9 — 附带启动时刻：

```bash
pidofx --started pidofx
# → stdout: 至少一行 `pid<TAB>started_at`（第一列为十进制整数；第二列为 UTC RFC3339 或空）
# → 退出码 0
```

示例 10 — JSON 带 started_at：

```bash
pidofx --json --started pidofx
# → stdout: envelope 同示例 2，且每个 process 含 started_at（RFC3339 字符串或 null）；无 command_line / ppid / exe_path / rss_bytes 键。自发现至少一项 started_at 为 UTC RFC3339（`YYYY-MM-DDTHH:MM:SSZ`）
# → 退出码 0
```

示例 11 — 附带 RSS 字节：

```bash
pidofx --memory pidofx
# → stdout: 至少一行 `pid<TAB>rss_bytes`（第一列为十进制整数；第二列为十进制整数或空）
# → 退出码 0
```

示例 12 — JSON 带 rss_bytes：

```bash
pidofx --json --memory pidofx
# → stdout: envelope 同示例 2，且每个 process 含 rss_bytes（无符号整数或 null）；无 command_line / ppid / exe_path / started_at 键。自发现至少一项 rss_bytes 为正整数
# → 退出码 0
```

示例 13 — 核对父进程号是否成功读取。

```sh
pidofx --json --parent --diagnostics pidofx
```

成功时每个进程同时含整数 `ppid` 与字符串 `ppid_status`，退出 0。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填 pidofx 触发场景，不改写 0–5/124 的含义。

| 退出码 | 含义 | pidofx 触发场景 |
|--------|------|-----------------|
| 0 | 成功 | 至少一命中 |
| 1 | 一般性失败 / 结果为否 | 零匹配（`no_match`）、非权限类枚举中断或整批命令行查询失败（`io_error`）或可返回的写入失败 |
| 2 | 用法错误 | 未知 flag、缺少进程名、单独使用 `--diagnostics` |
| 3 | 输入无效 | 空名字；macOS 等非目标平台（`unsupported_platform`） |
| 4 | 资源不存在 | v0.6 不按 PID 查询，此码不会出现 |
| 5 | 权限不足 | 枚举期间权限拒绝或快照打开失败（Toolhelp `CreateToolhelp32Snapshot` 失败，或无法读 `/proc`）。命令行整批查询因权限不足失败也返回 5。部分 PID 无法读取命令行、`/proc/<pid>/stat`、`QueryFullProcessImageName` / `/proc/<pid>/exe`、`GetProcessTimes` / `starttime`、`GetProcessMemoryInfo` / `/proc/<pid>/statm` 读失败**不**触发本码 |
| 10-63 | 工具自定义 | 暂无占用（v0.6 不占用自定义段） |
| 124 | 超时 | 预留（v0.6 无超时控制，此码不会出现） |

v0.8 实际可能出现的退出码为 **0、1、2、3、5**。枚举中断的 1 和 5 用受控注入验证，真实环境权限不足另行记录。

报错策略：

- 用法/输入错误（2/3）发生在快照之前或平台不受支持时，`result=null`。
- 零匹配、枚举中断或快照失败（1/5）均为 `result=null`，请结合 `error.code` 区分。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。`command` 恒为 `pidofx`。

成功示例（对应 §2.5 示例 2，processes 已截断；无 `--command-line`、无 `--parent`、无 `--paths`、无 `--started`、无 `--memory`，进程对象无 `command_line` / `ppid` / `exe_path` / `started_at` / `rss_bytes`）：

```json
{
  "tool": "pidofx",
  "version": "0.8.0",
  "command": "pidofx",
  "ok": true,
  "result": {
    "platform": "windows",
    "queries": ["pidofx"],
    "match_count": 1,
    "processes": [
      { "pid": 6240, "name": "pidofx.exe" }
    ]
  },
  "error": null
}
```

成功示例（对应 §2.5 示例 4，有 `--command-line`、无 `--parent`、无 `--paths`、无 `--started`、无 `--memory`）：

```json
{
  "tool": "pidofx",
  "version": "0.8.0",
  "command": "pidofx",
  "ok": true,
  "result": {
    "platform": "windows",
    "queries": null,
    "command_line_unavailable": 0,
    "match_count": 1,
    "processes": [
      { "pid": 6240, "name": "pidofx.exe" }
    ]
  },
  "error": null
}
```

成功示例（对应 §2.5 示例 6，有 `--parent`、无 `--command-line`、无 `--paths`、无 `--started`、无 `--memory`）：

```json
{
  "tool": "pidofx",
  "version": "0.8.0",
  "command": "pidofx",
  "ok": true,
  "result": {
    "platform": "windows",
    "queries": ["pidofx"],
    "match_count": 1,
    "processes": [
      { "pid": 6240, "name": "pidofx.exe", "ppid": 4120 }
    ]
  },
  "error": null
}
```

成功示例（对应 §2.5 示例 8，有 `--paths`、无 `--command-line`、无 `--parent`、无 `--started`、无 `--memory`）：

```json
{
  "tool": "pidofx",
  "version": "0.8.0",
  "command": "pidofx",
  "ok": true,
  "result": {
    "platform": "windows",
    "queries": ["pidofx"],
    "match_count": 1,
    "processes": [
      { "pid": 6240, "name": "pidofx.exe", "exe_path": "C:\\\\...\\\\pidofx.exe" }
    ]
  },
  "error": null
}
```

成功示例（对应 §2.5 示例 10，有 `--started`、无 `--command-line`、无 `--parent`、无 `--paths`、无 `--memory`）：

```json
{
  "tool": "pidofx",
  "version": "0.8.0",
  "command": "pidofx",
  "ok": true,
  "result": {
    "platform": "windows",
    "queries": ["pidofx"],
    "match_count": 1,
    "processes": [
      { "pid": 6240, "name": "pidofx.exe", "started_at": "2026-09-20T05:12:34Z" }
    ]
  },
  "error": null
}
```

成功示例（对应 §2.5 示例 12，有 `--memory`、无 `--command-line`、无 `--parent`、无 `--paths`、无 `--started`）：

```json
{
  "tool": "pidofx",
  "version": "0.8.0",
  "command": "pidofx",
  "ok": true,
  "result": {
    "platform": "windows",
    "queries": ["pidofx"],
    "match_count": 1,
    "processes": [
      { "pid": 6240, "name": "pidofx.exe", "rss_bytes": 12345678 }
    ]
  },
  "error": null
}
```

出错示例 — 零匹配（退出码 1）：

```json
{
  "tool": "pidofx",
  "version": "0.8.0",
  "command": "pidofx",
  "ok": false,
  "result": null,
  "error": { "code": "no_match", "message": "没有匹配的进程：no-such-pidofx-name-xyz" }
}
```

用法错误（退出码 2）：`result=null`，`error.code="usage_error"`。

### 4.2 result schema

顶层 `result`（成功时）：

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `platform` | string | 否 | `windows` 或 `linux` |
| `queries` | string[] | 是 | 仅命令行匹配而不显示时为 `null`，其他时候按原顺序列出查询词 |
| `command_line_unavailable` | integer | 否 | 只在请求匹配或显示命令行时出现。匹配时统计参与读取的快照记录，仅显示时统计名称命中的记录。0 表示所需记录均可读 |
| `match_count` | integer | 否 | `processes` 长度 |
| `processes` | array | 否 | 命中列表，已按 pid 升序、同 pid 去重 |

每个进程字段：

| 字段 | 类型 | 说明 |
|------|------|------|
| `pid` | uint32 | 始终出现，非 null |
| `name` | string | 始终出现。Windows `szExeFile` / Linux `comm`（去尾部换行） |
| `command_line` | string 或 null | 仅 `--show-command-line` 时出现。未读到时为 `null`，读到空值为 `""` |
| `ppid_status` | string | 仅显式 `--parent --diagnostics` 时出现。`available` 或 `unavailable`，见 §2.2.2 |
| `ppid` | uint32 | **仅当传入 `--parent` 时出现**。Windows 为 Toolhelp `th32ParentProcessID`；Linux 为 `/proc/<pid>/stat` 解析出的父 PID。读不到则为 `0`。非 null。无该 flag 时**不得**出现此键 |
| `exe_path` | string\|null | **仅当传入 `--paths` 时出现**。Windows 为 `QueryFullProcessImageNameW`（失败则 Toolhelp 模块 `szExePath`）；Linux 为 `readlink /proc/<pid>/exe`。读到为 UTF-8 字符串，读不到为 **`null`**。无该 flag 时**不得**出现此键。字段名写死为 `exe_path`，不用 `path` |
| `started_at` | string\|null | **仅当传入 `--started` 时出现**。UTC RFC3339 秒级（`YYYY-MM-DDTHH:MM:SSZ`）。Windows 为 `GetProcessTimes` 的 `CreationTime`（截断到秒）；Linux 为 `/proc/<pid>/stat` `starttime` 加 `btime` 除以 `CLK_TCK`。读到为字符串，读不到为 **`null`**。无该 flag 时**不得**出现此键。字段名写死为 `started_at` |
| `rss_bytes` | uint64\|null | **仅当传入 `--memory` 时出现**。Windows 为 `GetProcessMemoryInfo` 的 `WorkingSetSize`（字节）；Linux 为 `/proc/<pid>/statm` 第二字段 × `PAGESIZE`。读到且乘积可装入 `uint64` 时为无符号整数；读不到、页大小无效或乘积溢出为 **`null`**。无该 flag 时**不得**出现此键。字段名写死为 `rss_bytes`，不用 `memory` |

机器轨始终带 `name`；人类默认轨只印 PID（有 `--parent` 时印 `pid<TAB>ppid`，有 `--paths` 时路径紧挨 PID 之后，有 `--started` 时启动时刻接在已有附加列之后，有 `--memory` 时 RSS 接在已有附加列之后），来自同一 `processes`。序列化：非 ASCII 进程名 / cmdline / 路径原样 UTF-8，不 `\uXXXX` 转义。

### 4.3 错误码（error.code）

`usage_error` · `invalid_input` · `unsupported_platform` · `no_match` · `io_error` · `permission_denied`

| code | 退出码 | 场景 |
|------|--------|------|
| `usage_error` | 2 | 非法 flag、缺少进程名、单独使用 `--diagnostics` |
| `invalid_input` | 3 | 空进程名 |
| `unsupported_platform` | 3 | 非 Windows/Linux（v0.6 含 macOS） |
| `no_match` | 1 | 零匹配 |
| `io_error` | 1 | 枚举进程途中发生非权限类错误 |
| `permission_denied` | 5 | 枚举期间权限拒绝或无法取得进程快照（Toolhelp / 无法读 `/proc`）。不含单条 cmdline / stat / 路径 / 启动时刻 / RSS 读失败 |

## 5. 平台与编码规则

### 5.1 Windows

- 枚举：`CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS)` + `Process32FirstW` / `Process32NextW`。
- 记录 `th32ProcessID` 与 `szExeFile`。无 `--paths` 且无 `--started` 且无 `--memory` 时**不** `OpenProcess`，不读 PEB，不查询路径 / 会话 / WOW64。
- 进程名：`szExeFile` 经 UTF-16 → UTF-8。
- 命令行按需通过 WMI 查询 `SELECT ProcessId, CommandLine FROM Win32_Process`，按 PID 合并。缺行或 `VT_NULL` 等非字符串视为不可读。整批查询或枚举中断丢弃结果，权限拒绝返回 5，其余返回 1。
- ppid（仅 `--parent` 输出）：同一 Toolhelp 快照的 `th32ParentProcessID`。无该 flag 时两轨均不输出此字段。
- 路径（仅 `--paths`）：对每个命中进程 `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `QueryFullProcessImageNameW`；失败再 `CreateToolhelp32Snapshot(TH32CS_SNAPMODULE, pid)` 取第一个模块 `szExePath`。两者都失败则该进程路径为空（JSON `null`）。单 PID 失败不把整次快照打成退出码 5。
- 启动时刻（仅 `--started`）：对每个命中进程 `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `GetProcessTimes` 取 `CreationTime`，按 100ns 间隔减去 1601→1970 纪元差、截断为 Unix 秒，再格式化为 UTC RFC3339。Toolhelp 无创建时间字段。失败则该进程时刻为空（JSON `null`）。单 PID 失败不把整次快照打成退出码 5。
- RSS（仅 `--memory`）：对每个命中进程 `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `GetProcessMemoryInfo` 取 `WorkingSetSize`。Toolhelp 无工作集字段。失败则该进程 RSS 为空（JSON `null`）。单 PID 失败不把整次快照打成退出码 5。与 `--paths` / `--started` 叠用时各自 `OpenProcess`。

### 5.2 Linux

- 枚举：读 `/proc` 下纯数字目录。某 PID 在读 `comm` 前消失则跳过。
- `comm`：`/proc/<pid>/comm`，去掉末尾换行。匹配键最长 15 字节（内核截断）。
- 命令行按需读取 `/proc/<pid>/cmdline`。内部 `\0` 改为空格，去掉尾部空白，保留可读的空字符串。单项打开或读取失败记为不可读。
- ppid（仅 `--parent`）：读 `/proc/<pid>/stat`，定位最后一个 `)` 之后解析 state 与 ppid。读失败则为 `0`。无该 flag 且无 `--started` 时不读 `stat`。
- 路径（仅 `--paths`）：`readlink /proc/<pid>/exe`。读失败则为空（JSON `null`）。无该 flag 时不读 `exe`。
- 启动时刻（仅 `--started`）：读 `/proc/<pid>/stat` 的 `starttime`；快照级读一次 `/proc/stat` 的 `btime` 与 `sysconf(_SC_CLK_TCK)`。换算失败则为空（JSON `null`）。无该 flag 时不解析 `starttime`、不读 `btime`。
- RSS（仅 `--memory`）：读 `/proc/<pid>/statm` 第二字段（驻留页）× `sysconf(_SC_PAGESIZE)`。读失败、页大小无效或乘积超过 `uint64_t` 则为空（JSON `null`），禁止无符号回绕。无该 flag 时不读 `statm`。不读 `status` 的 `VmRSS`。
- 快照**非原子**。时钟与页大小是 I/O。

### 5.3 macOS 与其它

v0.6 **非运行目标**。可编译；运行返回 `unsupported_platform`、退出码 **3**。不做 `libproc` / `sysctl` kinfo。

Linux 本机未实跑时，交叉编译成功 ≠ 运行验证通过，发版报告必须注明。

### 5.4 编码

所有文本按 UTF-8 处理（conventions §4）。Windows 入口将宽命令行转为 UTF-8（与 hashx/headx/encx/proctree 相同）。

## 6. 非目标

- ❌ 不杀进程、不改优先级、不发送信号（不是 `kill` / `taskkill`）。
- ❌ 不做 `--port`（那是 ownx 的领域）。
- ❌ 不做进程树、`--depth`、`--pid` 子树、祖先链（那是 proctree 的领域）。`--parent` 附带数字 ppid，可选诊断其读取状态；`--paths` 只附带路径；`--started` 只附带启动时刻；`--memory` 只附带 RSS 字节。
- ❌ 不做从 stdin 读名字列表。
- ❌ 不做 macOS 真实现（v0.6）。
- ❌ 不抽取 `xutils-cpp/libs/`（不改 hashx/headx/encx/proctree/watchfile/ownx 源码与行为）。不改 proctree / waitx。
- ❌ 不做 man / shell 补全；不做 AI 增强层。

## 7. 架构

分层对齐 hashx/headx/encx/proctree（conventions §14 的 C++ 翻译）。**不**提取 `libs/`，**不**链接 `proctree_core`。名字匹配、Linux cmdline 规范化、Linux `/proc/<pid>/stat` ppid / starttime 解析、Windows `QueryFullProcessImageNameW` / `GetProcessTimes` / `GetProcessMemoryInfo` / Linux `readlink /proc/<pid>/exe` / `statm` 允许复制约 20 行。FILETIME / `starttime` 换 Unix 秒与 RFC3339 格式化为可注入的纯函数（`started.cpp`）；`statm` 驻留页 × 页大小为可注入的纯函数（`memory.cpp`）。真实 `GetProcessTimes` / `GetProcessMemoryInfo` / `/proc` 读取仍是 I/O。

```
xutils-cpp/
├─ CMakeLists.txt              # v0.1 已接入；本版不改
├─ vcpkg.json                  # 本版不改
├─ apps/pidofx/
│  ├─ CMakeLists.txt
│  └─ src/
│     ├─ main.cpp
│     ├─ cli/                  # CLI11 平坦选项、帮助示例
│     ├─ core/                 # snapshot_* 为 I/O；match.cpp / started.cpp / memory.cpp 为纯函数
│     └─ output/               # 双轨；nlohmann-json 只出现在本层
└─ tests/pidofx/
```

### 7.1 依赖评估

按 [conventions.md §10](../conventions.md) 六列。C++ 线「AOT 兼容性」列填 **N/A**。

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| CLI11 | 平坦 flag、位置参数进程名 | vcpkg `cli11` 已有 2.x | 手工 getopt | conventions §5；不新增 CLI 库 | N/A |
| nlohmann-json | `--json` envelope | vcpkg `nlohmann-json` 已有 3.x | 手写拼接 | 与 hashx/headx/encx/proctree 同源；仅 output 层 | N/A |
| doctest | 单测与命令级驱动 | vcpkg `doctest` 已有 2.x | Catch2 | 与 hashx 一致。**仅测试，不入发布物** | N/A |
| Win32 Toolhelp | Windows 枚举 pid/name/ppid；模块快照回退路径 | 系统自带 | WTSEnumerateProcesses；NtQuerySystemInformation | 选用 Toolhelp；无需额外依赖 | N/A |
| `QueryFullProcessImageNameW`（kernel32） | Windows 可执行路径 | 系统自带 | `GetModuleFileNameEx` | 选用该 API；失败再试 Toolhelp 模块路径 | N/A |
| `GetProcessTimes`（kernel32） | Windows 进程创建时间 | 系统自带 | WMI `CreationDate` | 选用 PROCESS_TIMES；Toolhelp 无该字段 | N/A |
| `GetProcessMemoryInfo`（psapi） | Windows 工作集字节 | 系统自带 `psapi` | WMI `WorkingSetSize` | 选用 WorkingSet；Toolhelp 无该字段 | N/A |
| WMI (`ole32` / `oleaut32` / `wbemuuid`) | Windows 只读 `Win32_Process.CommandLine` | 系统自带 | `NtQueryInformationProcess` + PEB | 选用 Toolhelp/WMI 能读到的命令行 | N/A |
| `/proc` | Linux 枚举、cmdline、`stat` ppid/starttime、`exe` 路径、`btime`、`statm` RSS | 内核接口 | libprocps | 选用 `/proc`；无第三方 | N/A |
| C++20 标准库 | 容器 / 可选类型 | 实现自带 | — | 匹配纯函数不引入图库 | N/A |

根 `CMakeLists.txt` 不把新 `find_package` 做成全局依赖。OpenSSL 仍只给 hashx，libiconv 仍只给 encx。本机 `VCPKG_ROOT` 用 scoop vcpkg，与已跑通的 hashx/proctree 同一套，不要第二份 vcpkg。Windows 可执行文件链 `shell32`（UTF-8 命令行）；`pidofx_core` 另链 `ole32` / `oleaut32` / `wbemuuid` / `psapi`（仅 Win32）。`QueryFullProcessImageNameW` 与 `GetProcessTimes` 属 kernel32，不新增链接库。

## 8. 测试计划

对齐 conventions §6 三层。匹配是纯函数；快照与命令级测试必须走真实 I/O，**禁止**把 Toolhelp / WMI / `/proc` / `QueryFullProcessImageName` / `GetProcessTimes` / `GetProcessMemoryInfo` 当纯函数 mock 掉命令级用例。FILETIME / Linux `starttime` 换 Unix 秒与 RFC3339 格式化可注入单测；`statm` 驻留页 × 页大小可注入单测。保留全部 v0.1 / v0.2 / v0.3 / v0.4 / v0.5 / v0.6 兼容测试。

### 8.1 核心单元测试（`match.cpp` / `started.cpp` / `memory.cpp`，注入 `vector<ProcessRecord>` 与换算参数）

- Windows：忽略大小写、可省略 `.exe`；前缀不匹配（`note` 不匹配 `notepad.exe`）。
- Linux：精确 comm；大小写敏感；`.exe` 后缀不匹配。
- 多查询并集；同 pid 去重；结果按 pid 升序。
- `--command-line`：名字或 cmdline 子串命中；Windows ASCII 大小写不敏感；Linux 大小写敏感；空 cmdline 不走子串。
- 无 `match_command_line`：cmdline 有内容也不按子串命中。
- `select_matches` 透传 `ppid`（匹配不按父进程过滤）。
- `select_matches` 透传 `exe_path`（匹配不按路径过滤）。
- `select_matches` 透传 `started_at`（匹配不按启动时刻过滤）。
- `select_matches` 透传 `rss_bytes`（匹配不按内存过滤）。
- `format_unix_utc_rfc3339(0)` → `1970-01-01T00:00:00Z`。
- `filetime_100ns_to_unix_sec`：Unix 纪元 FILETIME → 0；早于 1970 → nullopt。
- `linux_starttime_to_unix_sec`：注入 `starttime`/`CLK_TCK`/`btime`；`CLK_TCK<=0` → nullopt。
- `parse_starttime_from_stat`：括号含空格的 comm 仍能取到第 20 字段。
- `parse_statm_resident_pages`：注入 `statm` 文本取第二字段；缺字段 → nullopt。
- `rss_pages_to_bytes`：注入驻留页与页大小；正常值得到字节；`page_size<=0` → nullopt；恰好可表示的乘积保留；超过 `uint64_t` → nullopt，不回绕。

### 8.2 命令级（拉起真实 `pidofx`）

- §2.5 十三条 `--help` 示例各一条测试（退出码 0；JSON `tool`/`ok`/`platform`/`processes`）。
- `--help` 文本含这十三条示例字符串，以及 Linux `comm` 15 字节 / `TASK_COMM_LEN` 说明。
- `-V` → `pidofx 0.8.0`。
- 示例 2：进程对象**不得**含 `command_line` 键，也**不得**含 `ppid` / `exe_path` / `started_at` / `rss_bytes` 键。
- 示例 4：`queries` 为 `null`，进程对象只含 PID 和名称。加 `--show-command-line` 才有 `command_line` 且恢复 `queries`。
- 示例 5：人类轨每行两列十进制整数（`pid<TAB>ppid`）。
- 示例 6：每个 process 的 `ppid` 为 uint32，无 `command_line` / `exe_path` / `started_at` / `rss_bytes` 键。
- 示例 7：人类轨每行 `pid<TAB>exe_path`（第一列为十进制整数）。
- 示例 8：每个 process 含 `exe_path`（string 或 null），无 `command_line` / `ppid` / `started_at` / `rss_bytes` 键；自发现至少一项 `exe_path` 为含 `pidofx` 的非空字符串。
- 示例 9：人类轨每行 `pid<TAB>started_at`（第一列为十进制整数；第二列为空或匹配 `YYYY-MM-DDTHH:MM:SSZ`）。
- 示例 10：每个 process 含 `started_at`（string 或 null），无 `command_line` / `ppid` / `exe_path` / `rss_bytes` 键；自发现至少一项 `started_at` 为 UTC RFC3339。Windows 对本进程 PID 另用 `GetProcessTimes` 对照，允许 ±2 秒。
- 示例 11：人类轨每行 `pid<TAB>rss_bytes`（第一列为十进制整数；第二列为空或十进制整数）。
- 示例 12：每个 process 含 `rss_bytes`（unsigned 或 null），无 `command_line` / `ppid` / `exe_path` / `started_at` 键；自发现至少一项 `rss_bytes` 为正整数。RSS 是瞬时 I/O，不断言与随后另一次 `GetProcessMemoryInfo` 相等。
- `-q --parent` / `-q --paths` / `-q --started` / `-q --memory`：人类轨仍一行一个 PID（无 TAB）。
- 未知 flag → 2；无进程名 → 2。
- 空名字 → 3。
- `no-such-pidofx-name-xyz` → 1。
- 父进程启动后生成唯一标记。用 `--command-line` 搜索，在受控目标启动前、携带标记运行时、退出后依次无匹配、仅命中目标 PID、无匹配。多词中包含 `pidofx` 时仍按名称命中自身。
- 示例 13：真实命中仍含整数 `ppid`，开启诊断才附 `ppid_status`，至少一个自发现读数可用。
- 真实枚举至少一项后注入正常结束、权限拒绝与一般 I/O 失败，检查进程集合、错误码及双轨输出。另验证 `ppid=0` 的两种来源、诊断开关、quiet、非法组合与自发现。
- 5（快照失败）无法构造则 skip 并注明。Windows 本机常规权限下 `CreateToolhelp32Snapshot` 不会失败，禁止把退出 5 写成必过用例。

### 8.3 smoke

`scripts/smoke.ps1`：`ValidateSet` 已含 `pidofx`；`-V` 断言 `0.8.0`、显式父进程读取状态及默认省略、自名命中退出 0、`--json` envelope（无 `command_line` / `ppid` / `exe_path` / `started_at` / `rss_bytes` 键）、零匹配退出 1、保留 `--json --command-line pidofx`、`--json --parent pidofx`、`--json --paths pidofx` 与 `--json --started pidofx`，保留 `--json --memory pidofx`（`rss_bytes` 为无符号整数或 null；自进程应为正整数）。本版不修改发行配置。

## 9. 发布

### 9.1 单文件二进制

- 产物：`pidofx.exe` / `pidofx`。win-x64 优先。C++ 不交叉编译作为发布手段。
- `-V/--version` 输出 `pidofx 0.8.0`。
- 语言标准：C++20。

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `pidofx.exe` |
| `linux-x64` | `pidofx` |

### 9.2 交叉点登记

| 路径 | 本版改动 |
|------|----------|
| `xutils-cpp/apps/pidofx/**`、`xutils-cpp/tests/pidofx/**` | 实现与测试 |
| `scripts/smoke/cases/pidofx.ps1` | 版本串 `0.8.0`、父进程状态与兼容性 |
| `docs/schemas/pidofx-output.schema.json` | 限定隐藏查询、不可读计数及命令行字段 |
| `xutils-cpp/CMakeLists.txt` | 不改（v0.1 已接入） |
| `xutils-cpp/vcpkg.json` | 不改 |
| 发行配置 | 不改 |
| `samples/generate.ps1` | 不改 |
| `docs/conventions.md` | 不改 |
| `xutils-dotnet/**`、`xutils-go/**`、既有 C++ 工具源码 | 不碰 |

## 10. 未来演进（先记录，不实现）

| 演进项 | 说明 | 归属 |
|--------|------|------|
| `--port` | 按监听端口反查 PID | ownx（禁止做进 pidofx） |
| 组树 / 祖先链 | 父子树展示 | proctree（禁止做进 pidofx） |
| 杀进程 | 按名/PID 发信号 | 不做（本工具只读） |
| macOS `libproc` | 真运行支持 | 按需 |
| man / completion | 对齐 pathx | 按需 |

## 输出失败补丁 0.6.3

本补丁不新增命令或字段。成功查询、人读/JSON、quiet/verbose、帮助与版本输出在 C++ 流写入、短写或刷新失败，或底层 C 标准流刷新失败时返回 **1**。标准输出失败只向 stderr 尝试一次诊断，不向 stdout 追加第二份 JSON；stderr 自身失败不递归诊断。既有非零业务退出码（如用法 2、输入 3、资源 4、权限 5）保留原值，不因输出失败覆盖。Linux 默认 SIGPIPE 行为保持，信号终止不强制映射为 1。

Windows 通过无读端管道验证查询、帮助和版本命令。另覆盖短写、抛错和刷新失败，保留已有的非零业务退出码。
