# recentx — 按 mtime 列出目录树里最近变化的文件

> 状态：v0.3 本版定稿 · 技术栈：Go · 版本目标：0.3.0 · 日期：2026-09-18
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 分期依据：v0.1 已发布按 mtime 列出最近文件（`--within` / `--top`）。v0.2 已发布 **`--max-depth <N>`** 与 **`--exclude <glob>`**。v0.3 只做 **`--group`**：按父目录聚合已选出的文件。缺省不加 `--group`，列出顺序与字段与 v0.2 兼容。不做 atime/ctime、find 谓词、git。
> recentx 是 Go 项目（`xutils-go/`）的第八个工具。落地路径：`cmd/recentx` + `internal/recentx/{cli,core,output}`（避开 sizex 已占用的 `internal/{cli,core,output}`）。`release-go.yml` 的 `recentx-v*` 已覆盖。

## 1. 一句话定位

recentx 列出用户指定目录下按 **mtime（最后写入时间）** 最近变化的普通文件，可用 `--within` / `--top` / `--max-depth` / `--exclude` 收窄，可选 **`--group`** 按父目录聚合；**只读扫描文件系统时间，不是 find 全家桶，不做 git**。

核心边界（防止功能膨胀）：

- 只扫一棵目录树的普通文件 mtime 并按新→旧排序；不读内容、不统计体积、不比较两个路径。
- v0.3 只升格 `--group`；不做 git、不做 atime/ctime、不做谓词组合。
- 文件系统时间是 I/O，不是纯函数；测试用 `t.TempDir()` 实建树并 `Chtimes`，禁止把 mtime 当成纯计算。分组本身（`GroupFiles`）是纯函数，作用在已选出的 `files[]` 上。

### 1.1 与 newerx / gitrecent 的分界

| | recentx | newerx | gitrecent |
|--|---------|--------|-----------|
| 动作 | 扫一棵树，谁最近 | 比两个文件谁新 | 仓库近期提交摘要 |
| 读什么 | 文件系统 mtime | 两个文件的 mtime | spawn `git` |
| 输入 | 一个目录（可省略为 `.`） | 恰好两个普通文件 | 一个 git 工作树 |
| 退出码语义 | 列出类：扫描完成=0（无论有无命中） | 检查类：第一严格更新=0，否则=1 | 列出类：摘要完成=0 |

脚本里「这个目录刚动过哪些文件」用 recentx；「源文件是否比产物新」用 newerx；「git 最近提交了什么」用 gitrecent。

### 1.2 对标与取舍

| 工具 | 核心能力 | recentx 采纳 | recentx 不采纳 |
|------|----------|-------------|---------------|
| `find -mtime` + `ls -t` | 按时间列文件 | 只读、递归、mtime 降序 | find 谓词全家桶、`-type` 组合、执行 `-exec`、GNU `find -maxdepth` 从 `.` 起算的编号 |
| `git log --since` | 近期变更 | `--within` 时间窗语义 | spawn git、作者、提交 |
| 早期方案「recent files」 | 最近变化的文件 | `--within` / `--top` / `--group` 按父目录聚合 | `--group` 按扩展名或其它键、相对时间人类化（`2 min`） |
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
| **v0.3（本版）** | `--group`：按父目录聚合已选出的文件 | 本文档定稿范围；不传 `--group` 时列出顺序与 `files[]` 字段与 v0.2 相同（envelope `version` 升为 `0.3.0`；JSON 增加 `group: false`、`groups: null`） |
| v0.4+（扩展，仅记录不实现） | atime/ctime | 见 §6 |

v0.3 兼容说明：不传 `--group` 时，扫描范围、人类轨 `mtime<TAB>path`、`-q` 仅完整路径、过滤顺序（`--exclude` → `--max-depth` → `--within` → 全局 `--top`）与 v0.2 相同。JSON `result` 增加 `group` / `groups`：未指定 `--group` 时分别为 `false` / `null`。后续扩展**不得**把 recentx 做成 find 或 gitrecent。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `RecentReport` |
| `-q, --quiet` | 只输出结果本身。无 `--group` 时每行一个完整路径；有 `--group` 时每块仍含目录行，其下每行一个基名。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 向 **stderr** 输出扫描摘要（访问文件数、命中数、跳过的链接）；`-vv` 追加每个跳过的链接路径；**stdout 结果轨不受 verbose 影响** |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本（`recentx 0.3.0`） |

本工具无修改系统状态的操作，故不提供 `--dry-run`。

### 2.2 工具选项

| 选项 | 默认 | 规则 |
|------|------|------|
| `--within DUR` | 省略（不按时间窗过滤） | 只保留 `now - mtime ≤ DUR` 的文件；未来 mtime（时钟漂移）视为最近并保留。格式见下。非法 → `error.code="invalid_within"`，退出码 **3** |
| `--top N` | 省略（不截断） | 排序后最多保留 N 条。范围 **1–10000**；越界 / 非正整数 → `error.code="invalid_top"`，退出码 **3**。与 `--group` 同用时仍按**全局** mtime 截断，不是每组各 top |
| `--max-depth N` | 省略（不限制深度，与 v0.1 兼容） | 见 §2.2.1。负值 → `error.code="invalid_max_depth"`，退出码 **3**。缺值 → pflag 用法错误，退出码 **2** |
| `--exclude GLOB` | 省略（不排除） | 见 §2.2.2。可重复。空模式或 glob 语法非法 → `error.code="invalid_exclude"`，退出码 **3**。缺值 → 退出码 **2** |
| `--group` | 省略（不分组，与 v0.2 兼容） | 见 §2.2.3。布尔 flag，无短 flag、无参数。出现即为 true |

`--within` 字面量（写死）：

- 形态：`整数` + 单位，单位为 `s` / `m` / `h` / `d`（秒 / 分 / 时 / 天），大小写不敏感。例：`30s`、`5m`、`2h`、`7d`。
- 整数必须 ≥ 1。不接受 Go `time.ParseDuration` 的复合串（如 `1h30m`）、不接受纯数字、不接受 `ms`。
- 先 `TrimSpace`；空字符串（flag 给了值但是空白）→ 退出码 **3**。

过滤与排序（写死）：

- 时钟：`os.Lstat` / `DirEntry.Info()` 的 `ModTime()`，比较与展示一律 **UTC**。
- `now` 在一次扫描开始时冻结（注入时钟便于测试；生产用 `time.Now()`）。
- 排序：mtime **降序**；相同时按展示路径 **Ordinal**（字节序，`string <`）升序。
- 遍历中先应用 `--exclude`，再应用 `--max-depth`（排除判断先于深度截断；被排除项不占用深度层级）。选出候选后再过滤 `--within`，最后截 `--top`。若指定 `--group`，再对**已经选出的** `files[]` 按父目录分组。
- 读 mtime 是 I/O，不得把文件系统当成纯函数。

#### 2.2.1 `--max-depth`（v0.2）

深度按**相对扫描根的路径分隔段**计算：把相对路径分隔符归一为 `/` 后，普通文件的深度 = `/` 的个数。扫描根下的直接文件深度为 **0**；`sub/file` 为 1；`sub/deep/file` 为 2。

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

#### 2.2.3 `--group`（v0.3）

按**立即父目录**聚合已经选出的文件。先过滤、再分组；人类轨与 `--json` 共用同一 `RecentReport`。

- **省略**（flag 未出现）：不分组。人类轨仍为每行 `mtime<TAB>path`；JSON `group` 为 `false`，`groups` 为 `null`。`files[]` 顺序与字段与 v0.2 相同。
- **出现**：`group` 为 `true`；`groups` 为数组（0 命中时为 `[]`，不是 `null`）。顶层 `files[]` **始终**保留选出的全集（完整展示路径 + `mtime`）；`count` 仍等于 `files.length`。`groups[].files` 是 `files[]` 的划分，不增不删。
- **分组键**：展示路径的立即父目录 `filepath.Dir(path)`。扫描根下的直接文件归到 `root` 那一组。没有命中文件的目录不出现。
- **组顺序**：按全局 mtime 排序后**首次出现**的父目录（即组内最新文件越新越靠前）。组内文件保持全局 mtime 降序；相同时 Ordinal。
- **`--top`**：仍按全局 mtime 截断后再分组，不是每组各 top。
- **无短 flag**（不用 `-g`）。不接受分组键参数；不做按扩展名或其它键聚合。
- 不新增退出码：`--group` 本身不会失败。

人类轨（`--group`，stdout）：每个目录一块。

```
<dir>
<mtime><TAB><basename>
<mtime><TAB><basename>

<dir>
<mtime><TAB><basename>
```

- 目录行：`groups[].dir`（单独一行，无 TAB）。
- 其下文件：`mtime<TAB>基名`（相对该父目录；立即父目录下相对路径就是 `filepath.Base`）。JSON 里 `groups[].files[].path` 仍是完整展示路径。
- `-q`：目录行 + 基名，无 mtime。
- 组与组之间空一行；最后一组后无多余空行（进程仍以换行结束 stdout）。
- 无命中时 stdout 为空，退出码仍为 **0**。

### 2.3 扫描规则

- 只列出 **普通文件**。不把目录自身列入结果。
- 顶层路径必须存在且为目录；普通文件 / 其它类型 → `error.code="not_a_directory"`，退出码 **3**。
- **不跟随**符号链接 / junction / 其它重解析点：不进入、不把链接本身列入结果。
- Windows：凡带 `FILE_ATTRIBUTE_REPARSE_POINT` 的项一律跳过（v0.3 仍不复制 sizex 的 ReparseTag 精判）。
- Unix：`ModeSymlink` 跳过。
- 设备文件、socket 等非普通文件：跳过。
- 先对顶层路径 `Lstat`：不存在 → 退出码 **4**；无权限 → 退出码 **5**。
- 深层遍历出错（子项无权限等）：跳过该子树，记入 `result.errors`，继续，退出码 **1**。
- Windows 上路径同时接受 `/` 与 `\`。
- 单独 `-` 按字面路径处理（通常不存在 → 退出码 4）；v0.3 **不**把 `-` 当作 stdin。
- 以 `-` 开头且不是单独 `-` 的参数视为未知 flag；真实目录名以 `-` 开头时请写 `./-dir`。

成功时人类轨（默认，无 `--group`）每行：

```
<mtime><TAB><path>
```

`mtime` 为 UTC RFC3339Nano（`Z` 后缀），与 JSON `files[].mtime` 同源。`-q` 时每行仅路径。无命中时 stdout 为空，退出码仍为 **0**。有 `--group` 时见 §2.2.3。

### 2.4 stdin 批处理

v0.3 **不做** stdin / `-`。从 stdin 读路径列表见 §6。

### 2.5 示例即契约（`--help` 内嵌，每条都有对应测试）

以下示例真实可运行。夹具由 `samples/generate.ps1` 幂等生成。契约是命令行、输出结构与退出码——夹具文件的精确 mtime 随生成时刻而变，测试断言排序方向、字段形状、深度/排除范围、分组块结构与退出码，不锁死绝对时间戳。

示例 1 — 列出夹具树中按 mtime 最近的文件：

```bash
recentx samples/fixtures/tree
# → stdout: 每行 mtime<TAB>path，新→旧
# → 退出码: 0
```

示例 2 — JSON 机器轨，最多 3 条：

```bash
recentx --json --top 3 samples/fixtures/tree
# → stdout: 单个 JSON envelope，ok=true，result.files 长度 ≤ 3，group=false，groups=null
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

`--within` 与确定性排序用 `t.TempDir()` + `Chtimes`（间隔 ≥2s，避开 FAT 2s 粒度）覆盖，不写入 `--help`。`--top` 与 `--group` 同用时「全局截断后再分组」同样用临时树覆盖。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

**listing 语义（写死）**：recentx 是列出扫描结果的工具，不是「没有最近文件=否」的检查器。

- **扫描成功（含 0 条命中）→ 0**。`ok=true`，`files` 可为 `[]`。
- **不**用 1 表示「未发现文件」。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 顶层目录扫描完成且无深层跳过项（无论是否命中文件） |
| 1 | 一般性失败 / 部分失败 | 深层子项无权限或遍历出错：仍输出已发现项，JSON 把跳过项收进 `result.errors` |
| 2 | 用法错误 | 未知 flag、多余位置参数、flag 缺值 |
| 3 | 输入无效 | 空路径、顶层不是目录、`--within` / `--top` / `--max-depth`（负值） / `--exclude`（空或非法 glob）非法 |
| 4 | 资源不存在 | **顶层**指定路径不存在 |
| 5 | 权限不足 | **顶层**路径本身无权限访问 |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | 预留（v0.3 无超时控制，不会出现） |

信号处理：收到 SIGINT/SIGTERM 时停止遍历，退出 130 / 143（shell 惯例）。

v0.3 实际可能出现的退出码：**0、1、2、3、4、5、130、143**。退出码 124 预留不出现。命中 `--exclude`、`--max-depth` 截断或 `--group` 本身不产生新退出码（过滤 / 展示，不是错误）。

## 4. JSON 输出

### 4.1 Envelope

成功（示意；真实路径与 mtime 随调用而变）。无 `--group`：

```json
{
  "tool": "recentx",
  "version": "0.3.0",
  "command": "recentx",
  "ok": true,
  "result": {
    "root": "samples/fixtures/tree",
    "within": null,
    "top": 3,
    "max_depth": null,
    "exclude": null,
    "group": false,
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

有 `--group`（示意分块；`files` 仍是全集，`groups` 是其按父目录的划分）：

```json
{
  "tool": "recentx",
  "version": "0.3.0",
  "command": "recentx",
  "ok": true,
  "result": {
    "root": "samples/fixtures/tree",
    "within": null,
    "top": null,
    "max_depth": null,
    "exclude": null,
    "group": true,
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

未指定 `--within` 时 `within` 为 `null`；未指定 `--top` 时 `top` 为 `null`；未指定 `--max-depth` 时 `max_depth` 为 `null`；未指定 `--exclude` 时 `exclude` 为 `null`。未指定 `--group` 时 `group` 为 `false`、`groups` 为 `null`。无命中时 `files` 为 `[]`，`count` 为 0，`ok` 仍为 true；若同时 `--group`，`groups` 为 `[]`。

顶层不存在：

```json
{
  "tool": "recentx",
  "version": "0.3.0",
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

用法 / 输入错误：`result` 为 `null`，`error.code` 为 `usage_error` / `invalid_input` / `invalid_within` / `invalid_top` / `invalid_max_depth` / `invalid_exclude` / `not_a_directory`。

### 4.2 result schema

人类轨与 `--json` 轨共用 `RecentReport`（conventions §3.1）。选型写死为 **`groups[].dir` + `groups[].files[]`**，不是 `files[].dir`。

| 字段 | 可空性 | 说明 |
|------|--------|------|
| `root` | 否 | 调用方给出的路径（省略时为 `.`） |
| `within` | 未指定时 `null` | `--within` 原样字面量 |
| `top` | 未指定时 `null` | `--top` 整数值 |
| `max_depth` | 未指定时 `null` | `--max-depth` 整数值（含 `0`） |
| `exclude` | 未指定时 `null` | `--exclude` 原样 pattern 数组 |
| `group` | 否 | `--group` 是否出现；未出现为 `false` |
| `count` | 否 | `files.length`（过滤与截断之后；分组不改变此值） |
| `files` | 否 | 选出的全集，见下表；可为 `[]` |
| `groups` | 未分组时 `null` | `--group` 时为数组；每项含 `dir`、`count`、`files[]`。0 命中为 `[]` |
| `errors` | 否 | 深层跳过项；无则 `[]` |

`files[]` 元素：`path`（完整展示路径）、`mtime`（UTC RFC3339Nano，`Z` 后缀）。`groups[].files[]` 元素同形，是顶层 `files[]` 的划分。

`errors[]` 元素：`path`、`code`、`message`。

### 4.3 错误码（error.code）

`usage_error` · `invalid_input` · `invalid_within` · `invalid_top` · `invalid_max_depth` · `invalid_exclude` · `not_a_directory` · `not_found` · `permission_denied` · `partial_failure` · `io_error`

## 5. 平台与编码规则

- 路径参数在 Windows 上同时接受 `/` 与 `\`；Linux/macOS 按 POSIX 路径
- 所有文本按 UTF-8 处理（conventions §4）
- 本工具不读文件内容，故无 CRLF/LF 文本语义；命令级输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）
- mtime 一律按 UTC 比较与展示；不报告本地时区
- JSON 用 `encoding/json` + `SetEscapeHTML(false)`，非 ASCII 文件名原样输出
- 读 mtime 是 I/O，不得把文件系统当成纯函数；`GroupFiles` 是纯函数
- 跨平台显式用例：Windows `/` 与 `\`；临时文件 mtime 间隔 ≥2s；`--within` 过滤；`--top` 截断；`--max-depth 0` 仅顶层；`--exclude` 分隔符归一后 `path.Match`；空目录 → `files=[]` / 退出码 0；`--group` 按立即父目录分块；`--top` 与 `--group` 同用时全局截断

## 6. 非目标

- ❌ 不做 find 谓词全家桶（`-name` / `-type` / `-exec` / `-delete`）
- ❌ 不做按扩展名 / 其它键的 `--group`；本版只按立即父目录
- ❌ 不做 git / spawn git（那是 gitrecent）
- ❌ 不做两文件谁新（那是 newerx）
- ❌ 不做空文件/空目录检查（那是 emptyx）
- ❌ 不做体积统计（那是 sizex）、不做行统计（那是 linex）
- ❌ 不做 atime / ctime / 创建时间；只看 mtime
- ❌ 不做 touch、复制时间戳、修改文件时间
- ❌ 不做从 stdin 读路径或 `-` 表示 stdin
- ❌ 不做 man / completion（v0.3 不交付）
- ❌ 不做修改系统状态的操作，因此不提供 `--dry-run`
- ❌ 不把 GNU `find -maxdepth` 的从 `.` 起算编号当作本工具深度语义

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架。Go 线「AOT 兼容性」列填 **N/A**。

### 7.1 库

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 解析（短/长 flag、`-vv` 计数、`--exclude` StringArray、`--group` 布尔） | 已在 `xutils-go/go.mod` 的 v1.0.x | 标准库 `flag`；Cobra | 与 emptyx / exitx 同一解析器；Cobra 对平坦工具过重。**本阶段不改 go.mod**（无新 module） | N/A |
| `os` / `io/fs` / `path` / `path/filepath` | 只读遍历、`Lstat` mtime、`--exclude` 的 `path.Match`、分组用 `Dir`/`Base` | 标准库 | — | 文件系统是 I/O；exclude 用 `path.Match` 保证跨平台 `'/'` 语义 | N/A |
| `time` | `--within` 与 mtime 比较 | 标准库 | — | 自定义 `整数+s/m/h/d` 解析，不引入第三方 duration 库 | N/A |
| `encoding/json` | 机器轨 | 标准库 | — | `SetEscapeHTML(false)`，对齐 emptyx / exitx | N/A |

不引入 Cobra。不把遍历抽成跨工具共享库。不 import sizex 的 `internal/core`。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.3 | 说明 |
|------|------|------|
| `xutils-go/go.mod` | 不改 | 无新 module；复用已有 pflag |
| `scripts/smoke.ps1` | 改 | 追加两层目录 `--group` 最小用例；版本断言升到 `0.3.0` |
| `.github/workflows/release-go.yml` | 不改 | 标签白名单已有 `recentx-v*` |
| `README.md` | 改 | 工具状态表 recentx 行升到 v0.3.0 |
| `docs/conventions.md` | 不改 | 不扩写全局规范 |
| `samples/generate.ps1` | 不改 | `--help` 示例与 smoke 使用已有 `tree` 夹具（含 `src/`、`docs/` 两层） |
| `xutils-go/internal/*` 共享提取 | 不提取 | 独立 `internal/recentx` |

不改 emptyx / newerx / gitrecent / sizex 行为与 golden。

## 8. 发布配置（Go 线）

C# Native AOT 模板不适用。发布形态：`CGO_ENABLED=0` 交叉编译静态单文件（conventions §7）。目标 `win-x64` / `linux-x64` / `osx-arm64`。复用 `release-go.yml`（v0.3 不改 workflow）。

```bash
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -o dist/recentx.exe ./cmd/recentx
CGO_ENABLED=0 GOOS=linux   GOARCH=amd64 go build -o dist/recentx     ./cmd/recentx
CGO_ENABLED=0 GOOS=darwin  GOARCH=arm64 go build -o dist/recentx     ./cmd/recentx
```

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `recentx.exe` |
| `linux-x64` / `osx-arm64` | `recentx` |

- 版本 `0.3.0`，独立附注标签 `recentx-v0.3.0`。不覆盖 `recentx-v0.2.0`。
- `-V/--version` 输出 `recentx 0.3.0`。
- 项目位置：`xutils-go/cmd/recentx/` + `xutils-go/internal/recentx/{cli,core,output}`。
- 验证：`go test ./...` 与 `go vet ./...`；每条 `--help` 示例有对应测试；人类轨与 `--json` 双覆盖。Windows 本机实跑；未在某平台实跑不得声称该平台运行通过。

## 9. 实现与测试要点

- 分层对齐 emptyx / exitx：`cli` 装配 pflag / 颜色 / 调度；`core` 做遍历、选择与分组并产出 `RecentReport`；`output` 只渲染该 report。
- `ParseWithin` / `ParseTop` / `ParseMaxDepth` / `ValidateExclude` / `SelectRecent` / `MatchExclude` / `GroupFiles` 纯函数并单测；`Lstat` / `WalkDir` / `Chtimes` 在 walk 与命令级测试中实跑，禁止把 mtime 当纯计算。
- 命令级：进程内 `cli.Run`；人类轨与 `--json` 双覆盖。
- `--help` 五条示例均有对应测试。
- 必测：Windows `/` 与 `\`；空目录退出 0；`--top 1` 只留最新；`--within` 丢掉过旧文件；mtime 间隔 ≥2s；顶层不是目录 → 3；不存在 → 4；`--max-depth 0` 仅顶层文件；`--max-depth` 负值 → 3；`--exclude` 裸名与 glob；空/非法 glob → 3；Windows 上 `/` 与 `\` 的 exclude 模式等价；exclude 大小写敏感；无 `--group` 时 `groups==null` 且行格式不变；`--group` 人类块（目录行 + 基名）与 JSON `groups[]` 同源；`--top` 与 `--group` 同用时全局截断后再分组；`--exclude` / `--max-depth` 先过滤再分组。
- 交叉点（最小）：见 §7.2。

## 10. v0.3 范围冻结

本版只交付 §2.0「v0.3」行：`--group` 按父目录聚合。git、find 谓词、atime/ctime、stdin、按扩展名分组不得以「顺便」名义进入本版。
