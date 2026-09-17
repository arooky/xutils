# recentx — 按 mtime 列出目录树里最近变化的文件

> 状态：v0.1 已发布 · 技术栈：Go · 版本目标：0.1.0
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 负责人：xutils-go 线 · 日期：2026-09-17
> recentx 是 Go 项目（`xutils-go/`）的第八个工具。落地路径：`cmd/recentx` + `internal/recentx/{cli,core,output}`（避开 sizex 已占用的 `internal/{cli,core,output}`）。

## 1. 一句话定位

recentx 列出用户指定目录下按 **mtime（最后写入时间）** 最近变化的普通文件，可用 `--within` / `--top` 收窄；**只读扫描文件系统时间，不是 find 全家桶，不做 git**。

核心边界（防止功能膨胀）：

- 只扫一棵目录树的普通文件 mtime 并按新→旧排序；不读内容、不统计体积、不比较两个路径。
- v0.1 不做 `--group`、不做 git、不做 atime/ctime、不做谓词组合。
- 文件系统时间是 I/O，不是纯函数；测试用 `t.TempDir()` 实建树并 `Chtimes`，禁止把 mtime 当成纯计算。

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
| `find -mtime` + `ls -t` | 按时间列文件 | 只读、递归、mtime 降序 | find 谓词全家桶、`-type` 组合、执行 `-exec` |
| `git log --since` | 近期变更 | `--within` 时间窗语义 | spawn git、作者、提交 |
| 早期方案「recent files」 | 最近变化的文件 | `--within` / `--top` | `--group` 按目录聚合 |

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
| **v0.1（第一版）** | 递归列出普通文件，按 mtime 新→旧；`--within` / `--top`；JSON 机器轨；不跟随链接 | 最小可用集 |
| v0.2+（仅记录不实现） | `--group`、`--max-depth`、`--exclude`、atime/ctime | 见 §6 |

v0.2+ 扩展**不得**把 recentx 做成 find 或 gitrecent。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `RecentReport` |
| `-q, --quiet` | 只输出结果本身：stdout 每行一个路径；**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 向 **stderr** 输出扫描摘要（访问文件数、命中数、跳过的链接）；`-vv` 追加每个跳过的链接路径；**stdout 结果轨不受 verbose 影响** |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本（`recentx 0.1.0`） |

本工具无修改系统状态的操作，故不提供 `--dry-run`。

### 2.2 工具选项

| 选项 | 默认 | 规则 |
|------|------|------|
| `--within DUR` | 省略（不按时间窗过滤） | 只保留 `now - mtime ≤ DUR` 的文件；未来 mtime（时钟漂移）视为最近并保留。格式见下。非法 → `error.code="invalid_within"`，退出码 **3** |
| `--top N` | 省略（不截断） | 排序后最多保留 N 条。范围 **1–10000**；越界 / 非正整数 → `error.code="invalid_top"`，退出码 **3** |

`--within` 字面量（写死）：

- 形态：`整数` + 单位，单位为 `s` / `m` / `h` / `d`（秒 / 分 / 时 / 天），大小写不敏感。例：`30s`、`5m`、`2h`、`7d`。
- 整数必须 ≥ 1。不接受 Go `time.ParseDuration` 的复合串（如 `1h30m`）、不接受纯数字、不接受 `ms`。
- 先 `TrimSpace`；空字符串（flag 给了值但是空白）→ 退出码 **3**。

过滤与排序（写死）：

- 时钟：`os.Lstat` / `DirEntry.Info()` 的 `ModTime()`，比较与展示一律 **UTC**。
- `now` 在一次扫描开始时冻结（注入时钟便于测试；生产用 `time.Now()`）。
- 排序：mtime **降序**；相同时按展示路径 **Ordinal**（字节序，`string <`）升序。
- 先过滤 `--within`，再截 `--top`。
- 读 mtime 是 I/O，不得把文件系统当成纯函数。

### 2.3 扫描规则

- 只列出 **普通文件**。不把目录自身列入结果。
- 顶层路径必须存在且为目录；普通文件 / 其它类型 → `error.code="not_a_directory"`，退出码 **3**。
- **不跟随**符号链接 / junction / 其它重解析点：不进入、不把链接本身列入结果。
- Windows：凡带 `FILE_ATTRIBUTE_REPARSE_POINT` 的项一律跳过（v0.1 不复制 sizex 的 ReparseTag 精判）。
- Unix：`ModeSymlink` 跳过。
- 设备文件、socket 等非普通文件：跳过。
- 先对顶层路径 `Lstat`：不存在 → 退出码 **4**；无权限 → 退出码 **5**。
- 深层遍历出错（子项无权限等）：跳过该子树，记入 `result.errors`，继续，退出码 **1**。
- Windows 上路径同时接受 `/` 与 `\`。
- 单独 `-` 按字面路径处理（通常不存在 → 退出码 4）；v0.1 **不**把 `-` 当作 stdin。
- 以 `-` 开头且不是单独 `-` 的参数视为未知 flag；真实目录名以 `-` 开头时请写 `./-dir`。

成功时人类轨（默认）每行：

```
<mtime><TAB><path>
```

`mtime` 为 UTC RFC3339Nano（`Z` 后缀），与 JSON `files[].mtime` 同源。`-q` 时每行仅路径。无命中时 stdout 为空，退出码仍为 **0**。

### 2.4 stdin 批处理

v0.1 **不做** stdin / `-`。从 stdin 读路径列表见 §6。

### 2.5 示例即契约（`--help` 内嵌，每条都有对应测试）

以下示例真实可运行。夹具由 `samples/generate.ps1` 幂等生成。契约是命令行、输出结构与退出码——夹具文件的精确 mtime 随生成时刻而变，测试断言排序方向、字段形状与退出码，不锁死绝对时间戳。

示例 1 — 列出夹具树中按 mtime 最近的文件：

```bash
recentx samples/fixtures/tree
# → stdout: 每行 mtime<TAB>path，新→旧
# → 退出码: 0
```

示例 2 — JSON 机器轨，最多 3 条：

```bash
recentx --json --top 3 samples/fixtures/tree
# → stdout: 单个 JSON envelope，ok=true，result.files 长度 ≤ 3
# → 退出码: 0
```

`--within` 与确定性排序用 `t.TempDir()` + `Chtimes`（间隔 ≥2s，避开 FAT 2s 粒度）覆盖，不写入 `--help`。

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
| 3 | 输入无效 | 空路径、顶层不是目录、`--within` / `--top` 非法 |
| 4 | 资源不存在 | **顶层**指定路径不存在 |
| 5 | 权限不足 | **顶层**路径本身无权限访问 |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | 预留（v0.1 无超时控制，不会出现） |

信号处理：收到 SIGINT/SIGTERM 时停止遍历，退出 130 / 143（shell 惯例）。

v0.1 实际可能出现的退出码：**0、1、2、3、4、5、130、143**。退出码 124 预留不出现。

## 4. JSON 输出

### 4.1 Envelope

成功（示意；真实路径与 mtime 随调用而变）：

```json
{
  "tool": "recentx",
  "version": "0.1.0",
  "command": "recentx",
  "ok": true,
  "result": {
    "root": "samples/fixtures/tree",
    "within": null,
    "top": 3,
    "count": 3,
    "files": [
      {
        "path": "samples/fixtures/tree/src/main.cpp",
        "mtime": "2026-09-17T10:00:02.0000000Z"
      }
    ],
    "errors": []
  },
  "error": null
}
```

未指定 `--within` 时 `within` 为 `null`；未指定 `--top` 时 `top` 为 `null`。无命中时 `files` 为 `[]`，`count` 为 0，`ok` 仍为 true。

顶层不存在：

```json
{
  "tool": "recentx",
  "version": "0.1.0",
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

用法 / 输入错误：`result` 为 `null`，`error.code` 为 `usage_error` / `invalid_input` / `invalid_within` / `invalid_top` / `not_a_directory`。

### 4.2 result schema

人类轨与 `--json` 轨共用 `RecentReport`（conventions §3.1）。

| 字段 | 可空性 | 说明 |
|------|--------|------|
| `root` | 否 | 调用方给出的路径（省略时为 `.`） |
| `within` | 未指定时 `null` | `--within` 原样字面量 |
| `top` | 未指定时 `null` | `--top` 整数值 |
| `count` | 否 | `files.length`（过滤与截断之后） |
| `files` | 否 | 见下表；可为 `[]` |
| `errors` | 否 | 深层跳过项；无则 `[]` |

`files[]` 元素：`path`（展示路径）、`mtime`（UTC RFC3339Nano，`Z` 后缀）。

`errors[]` 元素：`path`、`code`、`message`。

### 4.3 错误码（error.code）

`usage_error` · `invalid_input` · `invalid_within` · `invalid_top` · `not_a_directory` · `not_found` · `permission_denied` · `partial_failure` · `io_error`

## 5. 平台与编码规则

- 路径参数在 Windows 上同时接受 `/` 与 `\`；Linux/macOS 按 POSIX 路径
- 所有文本按 UTF-8 处理（conventions §4）
- 本工具不读文件内容，故无 CRLF/LF 文本语义；命令级输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）
- mtime 一律按 UTC 比较与展示；不报告本地时区
- JSON 用 `encoding/json` + `SetEscapeHTML(false)`，非 ASCII 文件名原样输出
- 读 mtime 是 I/O，不得把文件系统当成纯函数
- 跨平台显式用例：Windows `/` 与 `\`；临时文件 mtime 间隔 ≥2s；`--within` 过滤；`--top` 截断；空目录 → `files=[]` / 退出码 0

## 6. 非目标

- ❌ 不做 find 谓词全家桶（`-name` / `-type` / `-exec` / `-delete`）
- ❌ 不做 `--group` 按目录聚合
- ❌ 不做 git / spawn git（那是 gitrecent）
- ❌ 不做两文件谁新（那是 newerx）
- ❌ 不做空文件/空目录检查（那是 emptyx）
- ❌ 不做体积统计（那是 sizex）、不做行统计（那是 linex）
- ❌ 不做 atime / ctime / 创建时间；v0.1 只看 mtime
- ❌ 不做 touch、复制时间戳、修改文件时间
- ❌ 不做从 stdin 读路径或 `-` 表示 stdin
- ❌ 不做 man / completion（v0.1 不交付）
- ❌ 不做修改系统状态的操作，因此不提供 `--dry-run`

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架。Go 线「AOT 兼容性」列填 **N/A**。

### 7.1 库

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 解析（短/长 flag、`-vv` 计数） | 已在 `xutils-go/go.mod` 的 v1.0.x | 标准库 `flag`；Cobra | 与 emptyx / exitx 同一解析器；Cobra 对平坦工具过重。**本阶段不改 go.mod**（无新 module） | N/A |
| `os` / `io/fs` / `path/filepath` | 只读遍历与 `Lstat` mtime | 标准库 | — | 文件系统是 I/O | N/A |
| `time` | `--within` 与 mtime 比较 | 标准库 | — | 自定义 `整数+s/m/h/d` 解析，不引入第三方 duration 库 | N/A |
| `encoding/json` | 机器轨 | 标准库 | — | `SetEscapeHTML(false)`，对齐 emptyx / exitx | N/A |

不引入 Cobra。不把遍历抽成跨工具共享库。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.1 | 说明 |
|------|------|------|
| `xutils-go/go.mod` | 不改 | 无新 module；复用已有 pflag |
| `scripts/smoke.ps1` | 改 | `-Tool` ValidateSet 增加 `recentx`；沿用 `Resolve-GoToolPath -Name recentx` |
| `.github/workflows/release-go.yml` | 改 | 标签白名单增加 `recentx-v*`；构建路径沿用 `./cmd/${TOOL}` |
| `README.md` | 改 | 工具状态表增加一行（目录登记，不改已发布工具行为） |
| `docs/conventions.md` | 不改 | 不扩写全局规范 |
| `samples/generate.ps1` | 不改 | `--help` 示例使用已有 `tree` 夹具 |
| `xutils-go/internal/*` 共享提取 | 不提取 | 独立 `internal/recentx` |

不改 emptyx / newerx / gitrecent 行为与 golden。

## 8. 发布配置（Go 线）

C# Native AOT 模板不适用。发布形态：`CGO_ENABLED=0` 交叉编译静态单文件（conventions §7）。目标 `win-x64` / `linux-x64` / `osx-arm64`。复用 `release-go.yml`（改动范围见 §7.2）。

```bash
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -o dist/recentx.exe ./cmd/recentx
CGO_ENABLED=0 GOOS=linux   GOARCH=amd64 go build -o dist/recentx     ./cmd/recentx
CGO_ENABLED=0 GOOS=darwin  GOARCH=arm64 go build -o dist/recentx     ./cmd/recentx
```

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `recentx.exe` |
| `linux-x64` / `osx-arm64` | `recentx` |

- 版本 `0.1.0`，独立附注标签 `recentx-v0.1.0`。
- `-V/--version` 输出 `recentx 0.1.0`。
- 项目位置：`xutils-go/cmd/recentx/` + `xutils-go/internal/recentx/{cli,core,output}`。
- 验证：`go test ./...` 与 `go vet ./...`；每条 `--help` 示例有对应测试；人类轨与 `--json` 双覆盖。Windows 本机实跑；未在某平台实跑不得声称该平台运行通过。

## 9. 实现与测试要点

- 分层对齐 emptyx / exitx：`cli` 装配 pflag / 颜色 / 调度；`core` 做遍历与选择并产出 `RecentReport`；`output` 只渲染该 report。
- `ParseWithin` / `SelectRecent` 纯函数并单测；`Lstat` / `WalkDir` / `Chtimes` 在 walk 与命令级测试中实跑，禁止把 mtime 当纯计算。
- 命令级：进程内 `cli.Run`；人类轨与 `--json` 双覆盖。
- `--help` 两条示例均有对应测试。
- 必测：Windows `/` 与 `\`；空目录退出 0；`--top 1` 只留最新；`--within` 丢掉过旧文件；mtime 间隔 ≥2s；顶层不是目录 → 3；不存在 → 4。
- 交叉点（最小）：见 §7.2。

## 10. v0.1 范围冻结

本版只交付 §2.0 第一行。`--group`、git、find 谓词、atime/ctime、stdin 不得以「顺便」名义进入本版。
