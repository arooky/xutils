# recentx — 按所选时间戳列出目录树里最近变化的文件

> 状态：v0.7.2 分批扫描目录 · 技术栈：Go · 版本目标：0.7.2

## v0.7.2 分批扫描目录

查一个很大的目录树时，用 `recentx --top 5 .` 只保留最靠前的五个排名候选。仍然扫描所有需要检查的目录项，后读到的文件也可能排在前面。没有 `--top` 时会返回所有命中项。

- Go 的 [os.ReadDir](https://pkg.go.dev/os#ReadDir) 一次取完整个目录并按名称排序。Recentx 改用 [File.ReadDir](https://pkg.go.dev/os#File.ReadDir)，每次最多取 256 项。读取顺序由文件系统决定。排名按选定时间降序，同一时间按完整展示路径的字节升序，截断后再分组。错误和跳过的链接仍按逐级名称顺序列出。
- 只暂存待访问的子目录路径，关闭当前目录后再逐个处理，避免深树同时占用多层目录句柄。子目录在实际访问前复查，已变成链接的项仍跳过。扫描期间目录可能变化，不提供一致性快照。
- 一批同时返回条目和错误时，根目录读取失败按顶层错误处理，不返回部分排名。子目录读取失败时保留已取得的条目，记录错误并返回 1。两批之间及处理每项前检查取消，不能强制打断正在进行的系统调用。
- 在 `xutils-go` 下运行 `go test -run '^$' -bench '^BenchmarkScanDirectory$' -benchmem ./internal/recentx/core`，可分别观察普通目录、单层大目录和深树。`B/op` 是每次扫描的累计分配量，进程峰值需另行测量。

## 按故障时间定位文件

`recentx --since 2026-12-01 --until 2026-12-12 .` 包含本地 12 月 1 日至 12 日两个完整日期及其间各天。日期按本地日历计算，结束日使用次日零点作为排他上界。单独提供任一端点时另一方向不限。只指定时分或时分秒时使用扫描开始时的本地日期，跨午夜请写出完整日期时间。两个端点都只给时刻时不会自动跨天。

- 起点包含，精确时刻的终点不包含。支持严格的 YYYY-MM-DD、HH:MM、HH:MM:SS 以及带显式时区的 RFC 3339 时间戳（T、Z 或 ±HH:MM，秒可带 1 到 9 位小数）。不接受缺失或重复的本地时刻，请用显式偏移消除夏令时歧义。日期边界若遇无法唯一定位的零点也须改用显式时间戳。
- `--time` 选择的 mtime、atime、ctime 同时用于区间和排名。与 `--within` 取交集，先筛选再取全局前 K 项及分组。扫描对象仍为普通文件，允许用 `--type file` 明示。原有排除、深度、NUL 输出、分组和错误规则保持。
- 不可解析、起点不早于排他终点等情况返回 3 和 invalid_time_range。无效类型为 3 和 invalid_input。缺少选项值仍为 2。访问根目录前检查。零命中成功。仅在显式提供边界时，JSON result 的 since 和 until 分别回显规范化的含起点和不含终点，带实际偏移，格式为 RFC 3339 Nano。
- 验收覆盖日期与时刻、时区、夏令时、起止相等与颠倒、相对窗口交集、深度和前 K 项、机器与 NUL 清单。

[日常用法与示例](../user/tools/recentx.md) · [源码版本核对](../workflow/version-index.md)

> 遵循 [docs/conventions.md](../conventions.md) 全局契约

<details>
<summary>早期方案和版本沿革</summary>

> 分期依据：v0.1 已发布按 mtime 列出最近文件（`--within` / `--top`）。v0.2 已发布 **`--max-depth <N>`** 与 **`--exclude <glob>`**。v0.3 已发布 **`--group`**。v0.4 只做 **`--time mtime|atime|ctime`**：排序与 `--within` 都改用所选时间戳。v0.4.1 是稳定化补丁。v0.5 新增 **`--group-by directory|extension`**，并完整保留布尔 `--group`。缺省仍不分组。不做 git、find 谓词。
> recentx 是 Go 项目（`xutils-go/`）的第八个工具。落地路径：`cmd/recentx` + `internal/recentx/{cli,core,output}`（避开 sizex 已占用的 `internal/{cli,core,output}`）。`release-go.yml` 的 `recentx-v*` 已覆盖。

</details>

## v0.7.1 保留目录参数指向的对象

Unix 按文件系统顺序解析目录中的链接和其后的 `..`。例如 `link` 指向 `real/target` 时，扫描 `link/../data` 应检查 `real/data`。递归和展示路径均保留该参数，便于重新打开。Windows 维持既有平台规则。终点链接策略、排除模式、退出码与 JSON 结构不变。

目录分组用原路径直接父目录。用同名子目录、不同文件与时间戳验证非空清单、精确上界、排除和分组。与 [logx](logx.md) 联用时注意它使用 UTC 日期并包含精确上界，文件修改时间与事件时间也可能不同。

## v0.6.0 路径清单与全局前 K 项

- `-0` / `--zero` 输出以 NUL 结尾的路径，便于脚本传递含空格、制表符或换行的文件名。默认展示与 JSON 字段保持原样，版本升至 0.6.0。
- 按本机目录层级限制深度。Unix 文件名中的反斜杠不增加层级，既有 glob 规则保持不变。
- 遍历时逐项筛选时间窗。指定 `--top K` 时仅保留至多 K 个排名候选，仍遍历所有应访问的节点并报告错误。未指定时保留所有命中项。

## v0.5.3 日常使用

根帮助首例为 `recentx --top 5 .`。只读扫描当前目录树，按修改时间从新到旧列出最多五个文件。未知选项、缺值和无效选项值在标准错误中用中文说明。保留原有机器错误消息、默认结果、退出码和参数语义。

## v0.5.2 输出失败契约修复

人读/quiet 与 JSON 结果在 stdout 写入失败时诊断到 stderr 并返回 1。已写出的部分字节无法撤回，不在损坏的 stdout 上追加错误 envelope。帮助、版本、业务结果与成功路径的诊断输出均检查首个写入错误；短写且未返回 error 按 io.ErrShortWrite 处理，失败后不再向同一底层流写入。退出码优先级：已有业务非零码保持；仅原成功（0）转换为 I/O 失败（1）。正常数据内容与 JSON 字段保持不变。回归通过真实 CLI 注入立即失败与部分写入后失败的 writer，保留旧红新绿证据；不新增 flag 或依赖。 Unix 原生 fd1/fd2 的真实无读端管道可能在错误返回给 CLI 前由 Go 默认 SIGPIPE 终止；本次 Linux 实测为信号 13（父进程 returncode=-13，shell 常呈现 141），不把该平台信号终止冒写成显式返回 1。上述退出码优先级适用于能够返回到 CLI 的 I/O 错误。

## 1. 一句话定位

recentx 列出用户指定目录下按 **所选时间戳**（缺省 **mtime**，可选 atime / ctime）最近变化的普通文件，可用 `--within` / `--top` / `--max-depth` / `--exclude` 收窄，可选 **`--group`** 按父目录聚合，或用 **`--group-by directory|extension`** 显式选择分组键；**只读扫描文件系统时间，不是 find 全家桶，不做 git**。

核心边界（防止功能膨胀）：

- 只扫一棵目录树的普通文件时间戳并按新→旧排序；不读内容、不统计体积、不比较两个路径。
- v0.5 只增加扩展名分组与显式分组键；不做 git、不做 find 谓词组合、不引入第四种 `btime`。
- 文件系统时间是 I/O，不是纯函数；测试用 `t.TempDir()` 实建树并用 `Chtimes` / `SetFileTime` / `UtimesNano` 造时戳，禁止把 mtime/atime/ctime 当成纯计算。分组本身（`GroupFiles`）与按字段选择（`SelectRecent`）是纯函数，作用在已读到的条目上。

### 1.1 与 newerx / gitrecent 的分界

| | recentx | newerx | gitrecent |
|--|---------|--------|-----------|
| 动作 | 扫一棵树，谁最近 | 比两个文件谁新 | 仓库近期提交摘要 |
| 读什么 | 文件系统 mtime / atime / ctime（`--time` 选用） | 两个文件的 mtime | spawn `git` |
| 输入 | 一个目录（可省略为 `.`） | 恰好两个普通文件 | 一个 git 工作树 |
| 退出码语义 | 列出类：扫描完成=0（无论有无命中） | 检查类：第一严格更新=0，否则=1 | 列出类：摘要完成=0 |

脚本里「这个目录刚动过哪些文件」用 recentx；「源文件是否比产物新」用 newerx；「git 最近提交了什么」用 gitrecent。不改 newerx / gitrecent。

### 1.2 对标与取舍

| 工具 | 核心能力 | recentx 采纳 | recentx 不采纳 |
|------|----------|-------------|---------------|
| `find -print0` | 以 NUL 分隔路径 | 每个路径原样写出并追加 NUL，仅将单独的 `-` 写成 `./-` | 不引入表达式或执行命令 |
| `find -mtime` + `ls -t` | 按时间列文件 | 只读、递归、所选时间戳降序 | find 谓词全家桶、`-type` 组合、执行 `-exec`、GNU `find -maxdepth` 从 `.` 起算的编号 |
| `git log --since` | 近期变更 | `--within` 时间窗语义 | spawn git、作者、提交 |
| 早期方案「recent files」 | 最近变化的文件 | `--within` / `--top` / `--group` 按父目录聚合；`--group-by extension` 按扩展名聚合；`--time` 选时戳 | 其它分组键、相对时间人类化（`2 min`） |
| sizex v0.2 `--exclude` | glob 排除 | 分隔符归一 `/` 后 `path.Match`；相对路径 + 裸名；可重复 OR | 不复制 sizex 源码；不引入 `-x` / `--max-visited` / 进度 |

入口形态（conventions §1.1）：只有一个核心动作——「列出这棵树里最近的文件」，故 **平坦式**（无子命令）。`path` 是名词参数。

## 2. 命令面

```
recentx [选项] [路径]
```

平坦设计下 JSON `command` 字段恒等于工具名 `recentx`。

| 位置参数 | 约束 |
|----------|------|
| `[路径]` | 0 个时默认当前目录 `.`；至多 1 个；必须是目录 |
| 空字符串 / 仅空白 | 输入无效（退出码 **3**），不发起遍历 |
| 多余位置参数 | 用法错误（退出码 **2**） |

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 递归列出普通文件，按 mtime 新→旧；`--within` / `--top`；JSON 机器轨；不跟随链接 | 最小可用集；已实现、合入 master 并以 `recentx-v0.1.0` 打标签发布 |
| v0.2（已发布） | `--max-depth <N>`（0=仅顶层文件，缺省不限制）；`--exclude <glob>` 可重复 | 已实现并以 `recentx-v0.2.0` 打标签发布 |
| v0.3（已发布） | `--group`：按父目录聚合已选出的文件 | 已实现并以 `recentx-v0.3.0` 打标签发布 |
| v0.4（已发布） | `--time mtime\|atime\|ctime`：排序与 `--within` 用所选时间戳 | 已发布 `recentx-v0.4.0`（本补丁不覆盖）。省略 `--time` 时与 v0.3 兼容（当时 envelope `version` 为 `0.4.0`；JSON 增加 `time_field: "mtime"`） |
| v0.4.1（已发布） | 无新 flag。时长溢出不再回绕；顶层列出失败与深层部分失败分开；Windows FILETIME 按秒换算，避免纳秒溢出 | 不扩命令面；已发布 `recentx-v0.4.1`（本版不覆盖） |
| **v0.6（本版）** | `-0` / `--zero`、本机路径深度、时间窗与有界前 K 项 | 过滤顺序、分组、部分失败和取消契约不变 |
| v0.5 | `--group-by directory\|extension`：显式分组键；`extension` 按 basename 后缀分组 | `--group` 仍是布尔且单独使用时按父目录分组。未指定 `--group-by` 时，人类轨与 JSON 除 `version` 外与 v0.4.1 相同 |

v0.4 兼容说明：不传 `--time`（或显式 `--time mtime`）时，扫描范围、排序、`--within`、人类轨 `mtime<TAB>path`、`-q` 仅完整路径、过滤顺序（`--exclude` → `--max-depth` → `--within` → 全局 `--top`）与 v0.3 相同。JSON `result` 增加 `time_field`（缺省 `"mtime"`）；`files[]` 仍有 `path` + `mtime`，不含 `atime` / `ctime` 键。后续扩展**不得**把 recentx 做成 find 或 gitrecent。

v0.4.1 兼容：命令面与 v0.4.0 相同，不新增 flag。`--within` 超出 `time.Duration` 正区间时为 `invalid_within`、退出码 **3**，不再回绕。顶层列出根目录失败时 `result` 为 null（权限不足为 **5**，其它 I/O 为 **1**）；深层失败仍保留已发现文件（退出码 **1**）。Windows FILETIME 按秒与余数换算。envelope `version` 与 `-V` 为 `0.4.1`。

v0.5 兼容：单独 `--group`、或不传任何分组选项时，分组键、人类轨和 JSON 字段与 v0.4.1 相同；唯一允许的字节差异是 envelope `version` 与 `-V` 变为 `0.5.0`。`--group` **保持布尔**，不改成必填字符串。显式 `--group-by` 才启用新键，并在 JSON 增加 `group_by`。过滤顺序仍是 `--exclude` → `--max-depth` → `--within` → 全局时间与路径排序 → 全局 `--top` → 分组。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `RecentReport` |
| `-q, --quiet` | 只输出结果本身。未分组时每行一个完整路径。目录分组时每块仍含目录行，其下每行一个基名。扩展名分组时每块仍含组标题，其下每行一个完整路径。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 向 **stderr** 输出扫描摘要（访问文件数、命中数、跳过的链接）；`-vv` 追加每个跳过的链接路径；**stdout 结果轨不受 verbose 影响** |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本（`recentx 0.7.2`） |

本工具无修改系统状态的操作，故不提供 `--dry-run`。

### 2.2 工具选项

| 选项 | 默认 | 规则 |
|------|------|------|
| `-0, --zero` | 关闭 | 每个完整展示路径后追加一个 NUL。允许 `-q`，与 `--json` 或启用分组冲突时退出 **2**；见 §2.2.5 |
| `--within DUR` | 省略（不按时间窗过滤） | 只保留 `now - 选用时间戳 ≤ DUR` 的文件；未来时间戳（时钟漂移）视为最近并保留。格式见下。非法 → `error.code="invalid_within"`，退出码 **3** |
| `--top N` | 省略（不截断） | 按选用时间戳排序后最多保留 N 条。范围 **1–10000**；越界 / 非正整数 → `error.code="invalid_top"`，退出码 **3**。与分组同用时仍按**全局**选用时间戳截断，不是每组各 top |
| `--max-depth N` | 省略（不限制深度，与 v0.1 兼容） | 见 §2.2.1。负值 → `error.code="invalid_max_depth"`，退出码 **3**。缺值 → pflag 用法错误，退出码 **2** |
| `--exclude GLOB` | 省略（不排除） | 见 §2.2.2。可重复。空模式或 glob 语法非法 → `error.code="invalid_exclude"`，退出码 **3**。缺值 → 退出码 **2** |
| `--group` | 省略（不分组，与 v0.2 兼容） | 见 §2.2.3。布尔 flag，无短 flag、无参数。单独出现时按直接父目录分组。不得改成字符串 |
| `--group-by KEY` | 省略（不因本 flag 分组） | 见 §2.2.3。只接受 `directory` / `extension`。出现即启用分组。缺值 → 退出码 **2**。未知值 → `invalid_group_by`，退出码 **3**。与显式 `--group=false` 冲突 → 退出码 **2** |
| `--time FIELD` | 省略（`mtime`，与 v0.3 兼容） | 见 §2.2.4。只接受 `mtime` / `atime` / `ctime`。未知值或空值 → 退出码 **2**。缺值 → pflag 用法错误，退出码 **2** |

`--within` 字面量（写死）：

- 形态：`整数` + 单位，单位为 `s` / `m` / `h` / `d`（秒 / 分 / 时 / 天），大小写不敏感。例：`30s`、`5m`、`2h`、`7d`。
- 整数必须 ≥ 1。不接受 Go `time.ParseDuration` 的复合串（如 `1h30m`）、不接受纯数字、不接受 `ms`。
- 先 `TrimSpace`；空字符串（flag 给了值但是空白）→ 退出码 **3**。
- 换算后的时长必须落在 `time.Duration` 能表示的正区间内（上限约 292 年）。超出 → `error.code="invalid_within"`，退出码 **3**。不得回绕成负数或更短窗口后继续扫描。

过滤与排序（写死）：

- 时钟：一次 `Lstat` / `DirEntry.Info()` 读出 mtime、atime、ctime（平台含义见 §2.2.4 / §5），比较与展示一律 **UTC**。
- `now` 在一次扫描开始时冻结（注入时钟便于测试；生产用 `time.Now()`）。遍历和过滤都用这一次的值，不在中途再次取时钟。
- `--within` 保留 `now - 选用时间戳 ≤ DUR` 的文件，**含等于 DUR 的边界**。时间戳晚于该 `now` 的文件（未来）保留。
- 排序：选用时间戳 **降序**；相同时按展示路径 **Ordinal**（字节序，`string <`）升序。`--top` 在这次全局排序之后截断，然后再分组。
- 遍历中先应用 `--exclude`，再应用 `--max-depth`（排除判断先于深度截断；被排除项不占用深度层级）。选出候选后再按选用时间戳过滤 `--within`，最后截 `--top`。若分组（单独 `--group`，或显式 `--group-by`），再对**已经选出的** `files[]` 分组。组顺序是最终文件序列里分组键的首次出现顺序，组内保持该顺序。不得先按组取 top。
- 遍历时先统计访问数，再逐项按冻结的时钟和选用时间过滤。指定 K 时用标准库 `container/heap` 维护最差项在堆顶的候选集。新项优于堆顶才替换，最后只对保留项排序、格式化时间、分组。排名空间 O(K)，每项至多 O(log K)。当前批次、待访问的子目录路径、错误和跳过的链接记录另计。未限定 K 时，内存还随命中项数增长。
- 读文件系统时间是 I/O，不得把文件系统当成纯函数。

#### 2.2.1 `--max-depth`（v0.2）

深度按**相对扫描根的路径分隔段**计算：只把本机路径分隔符归一为 `/` 后，普通文件的深度 = `/` 的个数。扫描根下的直接文件深度为 **0**；`sub/file` 为 1；`sub/deep/file` 为 2。

- Linux/macOS 文件名与目录名里的 `\` 是普通字符。根下文件 `a\b` 深度为 0，`a\b/c` 为 1。此规则独立于 §2.2.2 模式匹配。
- **省略**（flag 未出现）：不限制，整棵树递归，与 v0.1 相同。
- **`0`**：只列出扫描根下的普通文件，不进入子目录。
- **`N ≥ 1`**：只列出深度 ≤ N 的普通文件；更深的子目录 `SkipDir`，不发起更深 I/O。
- **不是** GNU `find -maxdepth`：find 把起始点 `.` 算作深度 0、其下文件为 1。recentx 的 `0` 明确表示「仅顶层文件」。
- JSON：未指定时 `max_depth` 为 `null`；指定时为整数值（含 `0`）。
- 无短 flag（不用 `-d`，避免与其它工具深度语义混淆）。

#### 2.2.2 `--exclude`（v0.2）

口径对齐 sizex v0.2（文档语义，**不复制 sizex 源码**）：

- **匹配算法**：相对扫描根的路径与 pattern 都先把 `\` 归一为 `/`，再用标准库 `path.Match`（零新依赖、跨平台 `'/'` 语义）。
- **层级穿透**：对每个节点取 `filepath.Rel`（失败时退回完整路径），对相对路径与裸文件名各匹配一次，以支持 `--exclude "build"` 命中任意深度下的 `build`。
- **命中行为**：命中项不列入结果；命中目录则 `SkipDir`（不下钻）。排除是过滤，不是错误。
- **大小写**：一律 **case-sensitive**（即便 Windows 文件系统不敏感）。
- **多次指定**：`--exclude` 可重复（StringArray），逻辑 OR。
- **JSON**：未指定时 `exclude` 为 `null`；指定时为调用方给出的 pattern 数组（原样字面量）。

#### 2.2.3 `--group` 与 `--group-by`（v0.3 / v0.5）

聚合已经选出的文件。先过滤、排序、全局 `--top`，再分组。人类轨与 `--json` 共用同一 `RecentReport`。

- **两个 flag 都省略**：不分组。人类轨仍为每行 `选用时间戳<TAB>path`；JSON `group` 为 `false`，`groups` 为 `null`，**没有** `group_by` 键。
- **单独 `--group`**（布尔出现，且未写 `--group-by`）：按**直接父目录**分组，与 v0.4.1 相同。`group` 为 `true`；`groups` 为数组（0 命中时为 `[]`，不是 `null`）。JSON **不**增加 `group_by`，组对象仍只有 `dir` / `count` / `files`，没有 `extension`。
- **显式 `--group-by directory`**：同样按直接父目录分组，并自动启用分组（不必再写 `--group`）。人类轨与单独 `--group` 相同。JSON 增加 `group_by: "directory"`，组结构仍是 `dir` / `count` / `files`。
- **显式 `--group-by extension`**：按扩展名分组，并自动启用分组。JSON 增加 `group_by: "extension"`。组对象使用 `extension` / `count` / `files`，**不**把扩展名写入 `dir`，也**不**输出 `dir`。无扩展名的 `extension` 是 `""`，不是省略、不是 `null`。
- **`--group` 与 `--group-by` 同用**：`--group`（true）不冲突，键以 `--group-by` 为准。显式 `--group=false` 与任意 `--group-by` 冲突 → 退出码 **2**，`error.code="usage_error"`，不扫描。
- **取值**：只接受小写 `directory` / `extension`。`Directory`、`ext`、空字符串 → `invalid_group_by`，退出码 **3**。flag 缺值（`--group-by` 后面没有参数）是 pflag 用法错误，退出码 **2**。
- 顶层 `files[]` **始终**保留选出的全集；`count` 仍等于 `files.length`。`groups[].files` 是 `files[]` 的划分，不增不删，组内顺序与全集里的相对顺序一致。
- **目录键**：展示路径的立即父目录，保留 Unix 中间链接后的父目录分量。扫描根下的直接文件归到该根那一组。没有命中文件的目录不出现。
- **扩展名键**：只看 basename。取**最后一个既不是首字符、也不是末字符的 `.`**，其后的后缀规范化为小写，并保留这个点。没有这样的点则为无扩展名。
  - `a.tar.gz` / `app.tar.gz` → `.gz`（不是 `.tar.gz`）
  - `File.TXT` → `.txt`
  - `.hidden.txt` → `.txt`（首位的点不算，后面的点算）
  - `.gitignore`、无点的 `readme`、末尾点的 `readme.` → 无扩展名 `""`
  - `a.b.` → `.b.`（末位的点自身不合格，它前面那个点合格，后缀含末尾点）
- **组顺序**：最终文件序列中分组键**首次出现**的顺序。组内保持该序列的原顺序。
- **`--top`**：仍是全局截断后再分组，不是每组各 top。
- **无短 flag**（不用 `-g`）。不接受 `directory` / `extension` 以外的键。
- 合法分组不新增退出码。非法 `--group-by` 复用 **2** / **3**。

人类轨（目录分组，含单独 `--group` 与 `--group-by directory`）：

```
<dir>
<stamp><TAB><basename>
<stamp><TAB><basename>

<dir>
<stamp><TAB><basename>
```

- 目录行：`groups[].dir`（单独一行，无 TAB）。
- 其下文件：`选用时间戳<TAB>基名`。JSON 里 `groups[].files[].path` 仍是完整展示路径。
- `-q`：目录行 + 基名，无时间戳。

人类轨（`--group-by extension`）：

```
.ext
<stamp><TAB><full path>
<stamp><TAB><full path>

(no extension)
<stamp><TAB><full path>
```

- 有扩展名的标题就是键本身（`.ext`，小写、含点）。无扩展名的标题是 `(no extension)`，对应 JSON `extension: ""`。
- 组内显示**完整路径**，避免跨目录同 basename 混在同一扩展名组里无法区分。
- `-q` 仍保留组标题，其下每行一个完整路径，无时间戳。
- 组与组之间空一行；最后一组后无多余空行（进程仍以换行结束 stdout）。
- 无命中时 stdout 为空，退出码仍为 **0**；分组时 JSON `groups` 为 `[]`。

#### 2.2.4 `--time`（v0.4）

选用哪一种文件系统时间戳来排序与做 `--within`。人类轨第一列与 JSON 的选用字段同源。

| 值 | 含义（写死） |
|----|----------------|
| `mtime`（缺省） | 最后写入时间。Windows `LastWriteTime`；Unix `stat.mtime`。与 v0.3 行为相同 |
| `atime` | 最后访问时间。Windows `LastAccessTime`；Unix `stat.atime`。Windows 上可能被策略关掉或不更新 |
| `ctime` | Windows：`CreationTime`（创建时间）。Linux / macOS：`stat.ctime`（inode 元数据变更时间，**不是** birth / `btime`） |

规则：

- **省略**（flag 未出现）：`mtime`。人类轨第一列为 mtime；JSON `time_field` 为 `"mtime"`；`files[]` 只有 `path` + `mtime`（无 `atime` / `ctime` 键）。
- **显式 `mtime`**：与省略相同（便于脚本写死字段）。
- **`atime` / `ctime`**：排序与 `--within` 用该字段。人类轨第一列为该字段的 UTC RFC3339Nano。JSON `time_field` 为对应值；每条 `files[]` **仍给 `mtime`**，并另给选用字段；未选用的另一字段 **省略**。
- 只接受小写字面量 `mtime` / `atime` / `ctime`。`MTIME`、`birth`、`btime`、空字符串均视为未知 → 退出码 **2**，`error.code="usage_error"`。
- 无短 flag（不用 `-t`，避免与 GNU find `-mtime` / `-atime` 编号语义混淆）。
- 不引入第四种 `btime` / birth。平台含义见上表，不在运行时改写字段名。

Windows `LastAccessTime` 可能不准或被禁用：测试用显式 `SetFileTime` / syscall 造时戳；读回对不上则 skip 并注明。ctime 在 Windows 用 `CreationTime`，在 Linux/macOS 用 `ctime`，契约不把二者当成同一种「创建时间」。

#### 2.2.5 `-0` / `--zero`（v0.6）

- 按最终 `files[]` 顺序逐个输出完整展示路径的原始字节和一个 `0x00`。保留相对路径、空白、换行和 Unix 非 UTF-8 字节。仅当整个展示路径为 `-` 时写成 `./-`，避免下游将其解释为标准输入。无时间、颜色、标题、引号、转义或额外换行。零命中输出零字节。
- 允许 `-q`、`--group=false`。与 `--json`、`--group` 或 `--group-by` 冲突时不扫描，返回 2 并诊断至 stderr；指定 JSON 时沿用 `usage_error` 错误信封，不输出路径流。详细信息仍只写 stderr，`-q` 优先。
- 深层部分失败仍输出已选路径并返回 1。可返回的写失败沿用首错及短写规则，见 v0.5.2。收到中断信号沿用原有行为。

### 2.3 扫描规则

- 只列出 **普通文件**。不把目录自身列入结果。
- 顶层路径必须存在且为目录；普通文件 / 其它类型 → `error.code="not_a_directory"`，退出码 **3**。
- **不跟随**符号链接 / junction / 其它重解析点：不进入、不把链接本身列入结果。
- Windows：凡带 `FILE_ATTRIBUTE_REPARSE_POINT` 的项一律跳过（v0.4 仍不复制 sizex 的 ReparseTag 精判）。
- Unix：`ModeSymlink` 跳过。
- 设备文件、socket 等非普通文件：跳过。
- 先对顶层路径 `Lstat`：不存在 → 退出码 **4**；无权限 → 退出码 **5**。
- 顶层目录能够 `Lstat`，但列出根目录本身失败：权限不足 → 退出码 **5**（`permission_denied`，`result` 为 null）；其它 I/O 错误 → 退出码 **1**（`io_error`，`result` 为 null）。这是顶层失败，不是部分成功。
- 深层遍历出错（子项无权限等）：跳过该子树，已发现的文件仍进入 `result`，错误记入 `result.errors`，退出码 **1**（`partial_failure`）。
- Windows 上路径同时接受 `/` 与 `\`。
- 单独 `-` 按字面路径处理（通常不存在 → 退出码 4）；v0.4 **不**把 `-` 当作 stdin。
- 以 `-` 开头且不是单独 `-` 的参数视为未知 flag；真实目录名以 `-` 开头时请写 `./-dir`。

成功时人类轨（默认，无 `--group`）每行：

```
<stamp><TAB><path>
```

`stamp` 为选用时间戳的 UTC RFC3339Nano（`Z` 后缀）。缺省 `--time mtime` 时即 mtime，与 JSON `files[].mtime` 同源。`-q` 时每行仅路径。无命中时 stdout 为空，退出码仍为 **0**。分组时见 §2.2.3。

### 2.4 stdin 批处理

v0.4 **不做** stdin / `-`。从 stdin 读路径列表见 §6。

### 2.5 示例即契约（`--help` 内嵌，每条都有对应测试）

以下示例真实可运行。夹具由 `samples/generate.ps1` 幂等生成。契约是命令行、输出结构与退出码——夹具文件的精确时间戳随生成时刻而变，测试断言排序方向、字段形状、深度/排除范围、分组块结构、`--time` 字段选择与退出码，不锁死绝对时间戳。

示例 1 — 列出夹具树中按 mtime 最近的文件：

```bash
recentx samples/fixtures/tree
# → stdout: 每行 mtime<TAB>path，新→旧
# → 退出码: 0
```

示例 2 — JSON 机器轨，最多 3 条：

```bash
recentx --json --top 3 samples/fixtures/tree
# → stdout: 单个 JSON envelope，ok=true，result.files 长度 ≤ 3，group=false，groups=null，time_field=mtime
# → 退出码: 0
```

示例 3 — 只下到相对根深度 1（根下直接文件为 0，`src/main.cpp` 为 1）：

```bash
recentx --max-depth 1 samples/fixtures/tree
# → stdout: 仅深度 ≤ 1 的普通文件（含 src/main.cpp、docs/README.md、build/release-notes.md）
# → 退出码: 0
```

示例 4 — 排除名为 `build` 的目录及其内容：

```bash
recentx --exclude build samples/fixtures/tree
# → stdout: 不含 build 子树中的路径
# → 退出码: 0
```

示例 5 — 按父目录聚合：

```bash
recentx --group samples/fixtures/tree
# → stdout: 每个目录一块（目录路径一行，其下 mtime<TAB>基名）；至少含 src 与 docs 两块
# → 退出码: 0
```

示例 6 — 按 atime 排序：

```bash
recentx --time atime samples/fixtures/tree
# → stdout: 每行 atime<TAB>path，新→旧
# → 退出码: 0
```

示例 7 — 按扩展名聚合（`app.tar.gz` 归入 `.gz`，组内是完整路径）：

```bash
recentx --group-by extension samples/fixtures/tree
# → stdout: 标题为 .cpp / .hpp / .md / .gz 等；文件行是 mtime<TAB>完整路径
# → 退出码: 0
```

示例 8 — 显式按父目录聚合（人类轨与单独 `--group` 相同）：

```bash
recentx --group-by directory samples/fixtures/tree
# → stdout: 每个目录一块（目录路径一行，其下 mtime<TAB>基名）
# → 退出码: 0
```

示例 9 — 输出最多三个最近文件的 NUL 路径清单：

```bash
recentx --zero --top 3 samples/fixtures/tree
# 每条完整路径后紧跟一个 NUL，退出码 0
```

`--within` 的精确边界、未来时间戳和时长溢出用注入时钟覆盖，不写入 `--help`。文件系统用例用 `t.TempDir()` + `Chtimes` / `SetFileTime`（间隔 ≥2s，避开 FAT 2s 粒度）设时戳并读回；读回与请求不一致则跳过并注明，不用 `sleep` 赌时序。`--time mtime` 与缺省一致性、未知 `--time` 退出 2 同样用命令级测试覆盖。`--top` 与分组同用时「全局截断后再分组」同样用临时树覆盖。大写后缀、点文件、多重后缀、空扩展、跨目录同名、显式 `--group=false` 冲突和非法 `--group-by` 用临时树或纯函数覆盖，不改 `samples/generate.ps1`。atime/ctime 造不出可区分时戳则 skip 并注明。Unix 不能把 ctime 写成任意时刻。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

**listing 语义（写死）**：recentx 是列出扫描结果的工具，不是「没有最近文件=否」的检查器。

- **扫描成功（含 0 条命中）→ 0**。`ok=true`，`files` 可为 `[]`。
- **不**用 1 表示「未发现文件」。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 顶层目录扫描完成且无深层跳过项（无论是否命中文件） |
| 1 | 一般性失败 / 部分失败 | 可返回的输出失败，或深层子项无权限或遍历出错：仍输出已发现项，JSON 把跳过项收进 `result.errors` |
| 2 | 用法错误 | `--zero` 与 JSON 或启用分组冲突、未知 flag、多余位置参数、flag 缺值、未知 / 空 `--time`、`--group-by` 缺值、显式 `--group=false` 与 `--group-by` 冲突 |
| 3 | 输入无效 | 空路径、顶层不是目录、`--within` / `--top` / `--max-depth`（负值） / `--exclude`（空或非法 glob）非法、`--group-by` 未知值（`invalid_group_by`） |
| 4 | 资源不存在 | **顶层**指定路径不存在 |
| 5 | 权限不足 | **顶层**路径本身无权限访问 |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | 预留（v0.5 无超时控制，不会出现） |

信号处理：收到 SIGINT/SIGTERM 时停止遍历，退出 130 / 143（shell 惯例）。

v0.5 实际可能出现的退出码：**0、1、2、3、4、5、130、143**。退出码 124 预留不出现。不新增退出码数字。命中 `--exclude`、`--max-depth` 截断、合法 `--group` / `--group-by` 或合法 `--time` 本身不产生新退出码（过滤 / 展示，不是错误）。未知 `--group-by` 复用 **3**，缺值与 `--group=false` 冲突复用 **2**。

## 4. JSON 输出

### 4.1 Envelope

成功（示意；真实路径与时间戳随调用而变）。无 `--group`、缺省 `--time mtime`：

```json
{
  "tool": "recentx",
  "version": "0.7.2",
  "command": "recentx",
  "ok": true,
  "result": {
    "root": "samples/fixtures/tree",
    "within": null,
    "top": 3,
    "max_depth": null,
    "exclude": null,
    "group": false,
    "time_field": "mtime",
    "count": 3,
    "files": [
      {
        "path": "samples/fixtures/tree/src/main.cpp",
        "mtime": "2026-09-17T10:00:02.0000000Z"
      }
    ],
    "groups": null,
    "errors": []
  },
  "error": null
}
```

`--time atime` 时 `time_field` 为 `"atime"`，每条文件仍给 `mtime`，并另给 `atime`（无 `ctime` 键）。`--time ctime` 同理，给 `mtime` + `ctime`。

有 `--group`（示意分块；`files` 仍是全集，`groups` 是其按父目录的划分）：

```json
{
  "tool": "recentx",
  "version": "0.7.2",
  "command": "recentx",
  "ok": true,
  "result": {
    "root": "samples/fixtures/tree",
    "within": null,
    "top": null,
    "max_depth": null,
    "exclude": null,
    "group": true,
    "time_field": "mtime",
    "count": 2,
    "files": [
      {
        "path": "samples/fixtures/tree/src/main.cpp",
        "mtime": "2026-09-17T10:00:02.0000000Z"
      },
      {
        "path": "samples/fixtures/tree/docs/README.md",
        "mtime": "2026-09-17T10:00:01.0000000Z"
      }
    ],
    "groups": [
      {
        "dir": "samples/fixtures/tree/src",
        "count": 1,
        "files": [
          {
            "path": "samples/fixtures/tree/src/main.cpp",
            "mtime": "2026-09-17T10:00:02.0000000Z"
          }
        ]
      },
      {
        "dir": "samples/fixtures/tree/docs",
        "count": 1,
        "files": [
          {
            "path": "samples/fixtures/tree/docs/README.md",
            "mtime": "2026-09-17T10:00:01.0000000Z"
          }
        ]
      }
    ],
    "errors": []
  },
  "error": null
}
```

未指定 `--within` 时 `within` 为 `null`；未指定 `--top` 时 `top` 为 `null`；未指定 `--max-depth` 时 `max_depth` 为 `null`；未指定 `--exclude` 时 `exclude` 为 `null`。未分组时 `group` 为 `false`、`groups` 为 `null`，且不出现 `group_by`。单独 `--group` 时 `group` 为 `true`、`groups` 为目录组数组，同样不出现 `group_by`。只有显式 `--group-by` 才增加 `group_by`（`"directory"` 或 `"extension"`）。`time_field` 恒为 `mtime` / `atime` / `ctime`（省略 `--time` 时为 `mtime`）。无命中时 `files` 为 `[]`，`count` 为 0，`ok` 仍为 true；若同时分组，`groups` 为 `[]`。

`--group-by extension` 时组对象用 `extension` 而不是 `dir`（示意；无扩展名是空字符串）：

```json
{
  "group": true,
  "group_by": "extension",
  "count": 2,
  "files": [],
  "groups": [
    {
      "extension": ".gz",
      "count": 1,
      "files": [
        {
          "path": "samples/fixtures/tree/build/Debug/obj/x64/artifacts/app.tar.gz",
          "mtime": "2026-09-17T10:00:02.0000000Z"
        }
      ]
    },
    {
      "extension": "",
      "count": 1,
      "files": [
        {
          "path": "samples/fixtures/tree/.gitignore",
          "mtime": "2026-09-17T10:00:01.0000000Z"
        }
      ]
    }
  ]
}
```

上面只摘 `result` 里与分组有关的字段。`files` 仍是选出的全集，与 `groups[].files` 的并集一致；示例里把顶层 `files` 写成 `[]` 只是为了缩短，实现不得省略已选出的文件。

顶层不存在：

```json
{
  "tool": "recentx",
  "version": "0.7.2",
  "command": "recentx",
  "ok": false,
  "result": null,
  "error": {
    "code": "not_found",
    "message": "no-such-recentx-path: 路径不存在"
  }
}
```

部分失败：`ok=false`，`result` 仍给出已发现项，`error.code="partial_failure"`。

用法 / 输入错误：`result` 为 `null`，`error.code` 为 `usage_error` / `invalid_input` / `invalid_within` / `invalid_top` / `invalid_max_depth` / `invalid_exclude` / `invalid_group_by` / `not_a_directory`。未知 `--time`、`--group-by` 缺值、以及 `--group=false` 与 `--group-by` 冲突走 `usage_error`。未知 `--group-by` 走 `invalid_group_by`。

### 4.2 result schema

人类轨与 `--json` 轨共用 `RecentReport`（conventions §3.1）。目录分组写死为 **`groups[].dir` + `groups[].files[]`**。扩展名分组写死为 **`groups[].extension` + `groups[].files[]`**，不是 `files[].dir`，也不把扩展名塞进 `dir`。

| 字段 | 可空性 | 说明 |
|------|--------|------|
| `root` | 否 | 调用方给出的路径（省略时为 `.`） |
| `within` | 未指定时 `null` | `--within` 原样字面量 |
| `top` | 未指定时 `null` | `--top` 整数值 |
| `max_depth` | 未指定时 `null` | `--max-depth` 整数值（含 `0`） |
| `exclude` | 未指定时 `null` | `--exclude` 原样 pattern 数组 |
| `group` | 否 | 是否分组；未分组为 `false`。单独 `--group` 或显式 `--group-by` 为 `true` |
| `group_by` | 未显式 `--group-by` 时省略 | 仅 `"directory"` 或 `"extension"`。单独 `--group` 不输出此键 |
| `time_field` | 否 | `mtime` / `atime` / `ctime`；省略 `--time` 时为 `mtime` |
| `count` | 否 | `files.length`（过滤与截断之后；分组不改变此值） |
| `files` | 否 | 选出的全集，见下表；可为 `[]` |
| `groups` | 未分组时 `null` | 分组时为数组。目录组含 `dir`、`count`、`files[]`（无 `extension`）。扩展名组含 `extension`、`count`、`files[]`（无 `dir`；无扩展名为 `""`）。0 命中为 `[]` |
| `errors` | 否 | 深层跳过项；无则 `[]` |

`files[]` 元素：`path`（完整展示路径）、`mtime`（UTC RFC3339Nano，`Z` 后缀，**始终给出**）。选用 atime 时另给 `atime`；选用 ctime 时另给 `ctime`；未选用的字段省略。`groups[].files[]` 元素同形，是顶层 `files[]` 的划分。

`errors[]` 元素：`path`、`code`、`message`。

### 4.3 错误码（error.code）

`usage_error` · `invalid_input` · `invalid_within` · `invalid_top` · `invalid_max_depth` · `invalid_exclude` · `invalid_group_by` · `not_a_directory` · `not_found` · `permission_denied` · `partial_failure` · `io_error`

## 5. 平台与编码规则

- 路径参数在 Windows 上同时接受 `/` 与 `\`；Linux/macOS 按 POSIX 路径
- 所有文本按 UTF-8 处理（conventions §4）；`--zero` 是字节流，见 §2.2.5
- 本工具不读文件内容，故无 CRLF/LF 文本语义；命令级文本输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）
- 时间戳一律按 UTC 比较与展示；不报告本地时区
- JSON 用 `encoding/json` + `SetEscapeHTML(false)`，非 ASCII 文件名原样输出
- 读文件系统时间是 I/O，不得把文件系统当成纯函数；`GroupFiles` / `SelectRecent` / `ParseTimeField` 是纯函数
- **mtime**：Windows `LastWriteTime`；Unix `mtime`
- **atime**：Windows `LastAccessTime`（可能被 NtfsDisableLastAccessUpdate 等策略关掉；测试造不出可区分值则 skip）。读取文件不保证更新 atime，测试不得靠「读一次就会变新」来造顺序。Unix `atime`
- **ctime**：Windows `CreationTime`；Linux/macOS inode `ctime`（chmod 等元数据变更会更新；**不是** birth）。契约写死平台含义，不把 Windows 创建时间与 Unix ctime 当成同一种语义
- Windows 这三个字段都是 FILETIME：自 1601-01-01 UTC 起的 100ns 计数。换算按秒和余数拆开，保留 100ns 与 UTC，覆盖 Unix epoch 之前以及超出 int64 纳秒范围的时刻。不得把整段间隔乘进 int64 纳秒，否则早期文件会回绕成未来时间并误入 `--within`
- 排序、`--within` 边界和时长溢出用注入的 `now` 验证。I/O 用例显式设时戳并读回；读回对不上则跳过并说明。不得用 `sleep` 赌 ctime 先后。Unix 上 ctime 不能写成调用方指定的时刻
- 跨平台显式用例：Windows `/` 与 `\`；临时文件时间戳间隔 ≥2s；`--within` 过滤；`--top` 截断；`--max-depth 0` 仅顶层；`--exclude` 分隔符归一后 `path.Match`；空目录 → `files=[]` / 退出码 0；`--group` 按立即父目录分块且 JSON 无 `group_by`；`--group-by directory` 人类轨与 `--group` 相同并写出 `group_by`；`--group-by extension` 的大写后缀、点文件、多重后缀、空扩展、跨目录同名、全局 top、首现组序与空结果；显式 `--group=false` 冲突退出 2；未知 `--group-by` 退出 3；`--time mtime` 与缺省一致；未知 `--time` 退出 2；能造出 atime/ctime 时按选用字段排序

## 6. 非目标

- ❌ 不做 find 谓词全家桶（`-name` / `-type` / `-exec` / `-delete`）
- ❌ 不做 `directory` / `extension` 以外的分组键；`--group` 不改成字符串
- ❌ 不做 git / spawn git（那是 gitrecent）
- ❌ 不做两文件谁新（那是 newerx）
- ❌ 不做空文件/空目录检查（那是 emptyx）
- ❌ 不做体积统计（那是 sizex）、不做行统计（那是 linex）
- ❌ 不做第四种 `btime` / birth；ctime 的平台含义见 §2.2.4，不在 Unix 上伪装成创建时间
- ❌ 不做 touch、复制时间戳、修改文件时间（测试夹具里的 SetFileTime 不是产品功能）
- ❌ 不做从 stdin 读路径或 `-` 表示 stdin
- ❌ 不做 man / completion（v0.5 仍不交付；本工具没有这两份工件，新选项只同步 `--help`）
- ❌ 不做修改系统状态的操作，因此不提供 `--dry-run`
- ❌ 不把 GNU `find -maxdepth` 的从 `.` 起算编号当作本工具深度语义

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架。Go 线「AOT 兼容性」列填 **N/A**。

### 7.1 库

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 解析（短/长 flag、`-vv` 计数、`--exclude` StringArray、`--group` 布尔、`--group-by` 字符串、`--time` 字符串） | 已在 `xutils-go/go.mod` 的 v1.0.x | 标准库 `flag`；Cobra | 与 emptyx / exitx 同一解析器；Cobra 对平坦工具过重。**本阶段不改 go.mod**（无新 module） | N/A |
| `os` / `io/fs` / `path` / `path/filepath` / `syscall` | 只读遍历、平台时戳、`--exclude` 的 `path.Match`、分组用 `Dir`/`Base` | 标准库 | `golang.org/x/sys` | 文件系统是 I/O；exclude 用 `path.Match` 保证跨平台 `'/'` 语义；时戳用标准库 `syscall`，不把 x/sys 提成直接依赖 | N/A |
| `time` | `--within` 与选用时间戳比较 | 标准库 | — | 自定义 `整数+s/m/h/d` 解析，不引入第三方 duration 库 | N/A |
| `encoding/json` | 机器轨 | 标准库 | — | `SetEscapeHTML(false)`，对齐 emptyx / exitx | N/A |

不引入 Cobra。不把遍历抽成跨工具共享库。不 import sizex 的 `internal/core`。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.6 | 说明 |
|------|------|------|
| `xutils-go/go.mod` | 不改 | 无新 module；复用已有 pflag |
| `scripts/smoke/cases/recentx.ps1` | 改 | 只改 recentx 段，核验版本、帮助、NUL 输出及组合冲突 |
| `.github/workflows/release-go.yml` | 不改 | 标签白名单已有 `recentx-v*` |
| `README.md` | 改 | 只改工具状态表 recentx 行 |
| `docs/conventions.md` | 不改 | 不扩写全局规范 |
| `samples/generate.ps1` | 不改 | `--help` 示例与 smoke 使用已有 `tree` 夹具（含 `.cpp` / `.hpp` / `.md` / `app.tar.gz`） |
| `xutils-go/internal/*` 共享提取 | 不提取 | 独立 `internal/recentx`；不改时间采集、链接策略或排序 |

不改 emptyx / newerx / gitrecent / sizex 行为与 golden。

v0.4.1 只把 recentx 的版本串从 `0.4.0` 改为 `0.4.1`。v0.5 把版本串改为 `0.5.0`（`core.Version`、帮助示例、`-V`、README recentx 行、smoke 里 recentx 的 `-V` 与 `--json` 版本期望），并只在 recentx 段追加 `--group-by` 用例。不改其他工具的 smoke 用例，不改 `go.mod`，不改 CI。

## 8. 发布配置（Go 线）

下方列出 `CGO_ENABLED=0` 的构建命令。交叉编译不能证明目标平台已通过原生验收或已公开发行。旧版 `release-go.yml` 已移除。

```bash
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -o dist/recentx.exe ./cmd/recentx
CGO_ENABLED=0 GOOS=linux   GOARCH=amd64 go build -o dist/recentx     ./cmd/recentx
CGO_ENABLED=0 GOOS=darwin  GOARCH=arm64 go build -o dist/recentx     ./cmd/recentx
```

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `recentx.exe` |
| `linux-x64` / `osx-arm64` | `recentx` |

- 版本目标 `0.7.2`，保留既有版本。
- `-V/--version` 输出 `recentx 0.7.2`。
- 项目位置：`xutils-go/cmd/recentx/` + `xutils-go/internal/recentx/{cli,core,output}`。
- 验证：`go test ./...` 与 `go vet ./...`；每条 `--help` 示例有对应测试；人类轨与 `--json` 双覆盖。Windows 本机实跑；未在某平台实跑不得声称该平台运行通过。

## 9. 实现与测试要点

- 分层对齐 emptyx / exitx：`cli` 装配 pflag / 颜色 / 调度；`core` 做遍历、选择与分组并产出 `RecentReport`；`output` 只渲染该 report。
- `ParseWithin` / `ParseTop` / `ParseMaxDepth` / `ParseTimeField` / `ValidateExclude` / `SelectRecent` / `MatchExclude` / `GroupFiles` 纯函数并单测；`Lstat` / `ReadDir` / `Chtimes` / `SetFileTime` 在 walk 与命令级测试中实跑，禁止把文件系统时间当纯计算。
- 命令级：进程内 `cli.Run`；人类轨与 `--json` 双覆盖。
- `--help` 首例及其余九条示例均有对应测试。v0.6 增加 Unix 反斜杠路径、特殊文件名逐字节对照、空结果与错误、三时间字段随机差分、候选容量、大目录实扫和同输入选择基准。
- 必测：Windows `/` 与 `\`；空目录退出 0；`--top 1` 只留最新；`--within` 丢掉过旧文件；时间戳间隔 ≥2s；顶层不是目录 → 3；不存在 → 4；`--max-depth 0` 仅顶层文件；`--max-depth` 负值 → 3；`--exclude` 裸名与 glob；空/非法 glob → 3；Windows 上 `/` 与 `\` 的 exclude 模式等价；exclude 大小写敏感；无分组时 `groups==null` 且行格式不变；单独 `--group` 的人类块（目录行 + 基名）与 JSON `groups[]` 同源，且 JSON 无 `group_by` / `extension`；`--group-by directory` 人类轨与 `--group` 相同，JSON 多 `group_by`；`--group-by extension` 覆盖大写后缀、点文件、多重后缀、空扩展、跨目录同名、全局 top、首现组序、空结果与双轨同源；显式 `--group=false` 与 `--group-by` 冲突 → 2；未知 `--group-by` → 3 / `invalid_group_by`；缺值 → 2；`--top` 与分组同用时全局截断后再分组；`--exclude` / `--max-depth` 先过滤再分组；缺省与 `--time mtime` 一致；未知 `--time` → 2；`--time atime` JSON 含 `mtime`+`atime`、无 `ctime`；能造出 atime 时排序与 `--within` 跟 atime 走（造不出则 skip）。
- 交叉点（最小）：见 §7.2。

## 10. v0.5 范围冻结

v0.5 只交付 §2.0「v0.5」行：`--group-by directory|extension`，并保留布尔 `--group`。git、find 谓词、stdin、其它分组键、btime、man/completion、时间采集、链接策略、排序契约、go.mod 与 CI 不得以「顺便」名义进入本版。

## 11. v0.5.1 兼容补丁与专属验收冻结

本补丁恢复既定契约，不新增选项或分组键。非整数或超出整数范围的 `--top` 与越界值统一为 `3 / invalid_top`，缺值仍是 `2 / usage_error`。禁止 NUL 的路径按输入无效 `3 / invalid_input` 处理，不进入遍历。顶层链接即便附尾分隔符也不得跟随（`3 / not_a_directory`）。真实 SIGTERM 中止扫描返回既定的143，SIGINT仍为130，保留收到的信号而非固定按SIGINT返回。旧 `--group` JSON 不增加 `group_by`；显式 `--group-by`、时间字段与遍历部分失败口径保持既定设计。补丁 envelope / --version / 帮助版本为 `0.5.1`，旧 `recentx-v0.5.0` 标签保留。

验收：Windows 与普通用户 Linux/WSL 全 module mod verify、test -json ./... -count=1、vet；CGO_ENABLED=0、-trimpath、-ldflags '-s -w' 的明确 dist 产物实跑八帮助例、双轨/quiet/verbose/颜色、时间实际设置读回、权限/链接/非普通文件与完整矩阵、原 smoke。纯选择测试精确覆盖三时间字段边界/未来/路径同序/全局top；Unix ctime 与实际stat一致，不任意赋值、不sleep赌先后；条件skip须保留读回原因，不以未执行为通过。macOS未实跑如实保留。本批事实/完整SHA/日志见 本批记录。
