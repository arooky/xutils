# newerx — 两个现有文件谁更新（mtime）

> 状态：v0.1 已发布 · 技术栈：C#/.NET · 版本目标：0.1.0
> 遵循 [docs/conventions.md](../conventions.md) 全局契约

## 1. 一句话定位

newerx 比较**两个现有普通文件**的最后写入时间（mtime），用退出码表达「第一参数是否严格更新」；**只读检查器，不是 make、不是 glob 多源、不是 `--stale` 依赖图**。

核心边界（防止功能膨胀）：

- 只比两个已存在文件的 `LastWriteTimeUtc`；不读内容、不统计体积、不找空。
- v0.1 恰好两个路径参数；不做多源、不做目录递归、不做规则引擎。
- 文件系统时间是 I/O，不是纯函数；测试用临时文件实建并 `SetLastWriteTimeUtc`，禁止把 mtime 当成纯计算。

### 1.1 与 emptyx 的分界

| | newerx | emptyx |
|--|--------|--------|
| 动作 | 比较两个文件谁更新 | 列出零字节文件与空目录 |
| 读什么 | 只读 mtime（不打开内容） | 只看 `Size()` / 目录项 |
| 退出码语义 | 检查类：第一参数严格更新=0，否则=1 | 列出类：扫描完成=0（无论有无空项） |
| 输入 | 恰好两个普通文件 | 零或多个路径（默认 `.`） |

脚本里「源文件是否比产物新」用 newerx；「这里有哪些空文件/空目录」用 emptyx。

### 1.2 对标与取舍

| 工具 | 核心能力 | newerx 采纳 | newerx 不采纳 |
|------|----------|-------------|---------------|
| POSIX `[ a -nt b ]` | 第一路径 mtime 严格新于第二则真 | 退出码 0/1；相同时为否 | shell 表达式、目录语义 |
| GNU `make` | 多源依赖是否过期 | 无 | 规则、glob、多源、自动构建 |
| 早期方案 newerx | 文件新旧比较 | 两文件 mtime 比较本身 | 「0 第一更新 / 1 第二更新 / 2 相同 / 3 不存在 / 4 读取失败」——**禁止**，与 conventions §2 冲突 |

入口形态（conventions §1.1）：只有一个核心动作——「比较两个文件的 mtime」，故 **平坦式**（无子命令）。`first` / `second` 是名词参数。

**退出码不得照搬早期方案。** 用法=2，路径无效=3，文件不存在=4，权限=5；谁更新/是否相同只用 **0 与 1**。

## 2. 命令面

```
newerx [options] <first> <second>
```

平坦设计下 JSON `command` 字段恒等于工具名 `newerx`。

| 位置参数 | 约束 |
|----------|------|
| `<first>` | 必需；第一文件路径 |
| `<second>` | 必需；第二文件路径 |
| 空字符串 / 仅空白 | 输入无效（退出码 **3**），不发起比较 |

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| **v0.1（第一版）** | 恰好两个普通文件的 mtime 比较；双轨输出；第一严格更新=0，否则=1（含相同） | 最小可用集 |
| v0.2+（仅记录不实现） | `--tolerance`、比较目录自身 mtime | 见 §6 |
| 更后 | glob 多源、`--stale` 依赖图、make 规则 | 明确非目标，见 §6 |

v0.2+ 扩展**不得**把 newerx 做成 make。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `NewerReport` |
| `-q, --quiet` | 只输出结果本身：人类轨一行 `first` / `second` / `equal`；**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式：人类轨在摘要后追加 `first_ticks` / `second_ticks`（UTC ticks） |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本 |

本工具无修改系统状态的操作，故不提供 `--dry-run`。

v0.1 **无工具专有选项**。

### 2.2 参数与行为

#### `<first> <second>` — 待比较的两个普通文件

必须恰好两个路径参数。比较的是 **UTC 最后写入时间**，不是内容、不是 atime/ctime。

```bash
newerx samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
newerx --json samples/fixtures/tree/src/main.cpp samples/fixtures/tree/docs/README.md
```

输入来源：

- 两个参数都必须是普通文件；Windows 上路径同时接受 `/` 与 `\`
- 以 `-` 开头且不是单独 `-` 的参数视为未知 flag；真实文件名以 `-` 开头时请写 `./-file`
- 单独 `-` 按字面路径处理（通常不存在 → 退出码 4）；v0.1 **不**把 `-` 当作 stdin
- 缺少参数、多余参数 → 退出码 **2**
- 空路径字符串 → 退出码 **3**

mtime 规则（v0.1 定稿）：

- 时钟：`File.GetLastWriteTimeUtc`（先 `GetAttributes` 判定存在与类型；缺失文件上直接取 mtime 可能返回 1601 而不抛）
- 比较：UTC `DateTime` 严格大于 / 小于 / 相等
- 先读 first 再读 second，遇错即停
- 读 mtime 是 I/O，不得把文件系统当成纯函数
- 同一路径出现两次：两次读取的 mtime 相同则 `newer=equal`，退出码 **1**

成功时人类轨（默认）输出摘要，字段来自同一 `NewerReport`：

```
newer        first
first        a.txt
second       b.txt
first_mtime  2026-09-17T06:00:00.0000000Z
second_mtime 2026-09-17T05:00:00.0000000Z
```

`newer` 为 `first` / `second` / `equal`。相同时人类轨仍输出完整块，`newer` 为 `equal`。

`-q` 时 stdout 仅一行：`first` 或 `second` 或 `equal`。

`-v` 且非 `-q` 时，摘要后追加：

```
first_ticks  <int64>
second_ticks <int64>
```

`-q` 与 `-v` 同现时 `-q` 优先。

失败场景：

- 缺参数 / 多余位置参数 / 未知 flag → 退出码 **2**（解析期，人类轨写 stderr；`--json` 未成功进入命令动作时不保证 envelope）
- 空路径 → `error.code="invalid_path"`，退出码 **3**
- 路径存在但不是普通文件（目录、重解析点等）→ `error.code="not_a_file"`，退出码 **3**
- 路径不存在 → `error.code="not_found"`，退出码 **4**
- 无权读取属性 / mtime → `error.code="permission_denied"`，退出码 **5**

比较完成且第一参数 mtime **严格新于** 第二 → 退出码 **0**（`ok=true`）。
比较完成且第一参数更旧 → 退出码 **1**（`error.code="not_newer"`，`result` 仍给出报告）。
比较完成且两文件 mtime **相同** → 退出码 **1**（`error.code="equal"`，`result` 仍给出报告；人类轨 `newer equal`，JSON `newer="equal"`）。**不用退出码 2 表示相同。**

### 2.3 stdin 批处理

v0.1 **不做** stdin / `-`。从 stdin 读路径对见 §6。

### 2.4 示例即契约（`--help` 内嵌，每条都有对应测试）

以下示例真实可运行。夹具由 `samples/generate.ps1` 幂等生成。

示例 1 — 同一文件（mtime 相同）：

```bash
newerx samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
# → stdout: newer = equal
# → 退出码: 1
```

示例 2 — JSON 机器轨（两份夹具文件；谁更新取决于夹具写入顺序，不锁死赢家）：

```bash
newerx --json samples/fixtures/tree/src/main.cpp samples/fixtures/tree/docs/README.md
# → stdout: 单个 JSON envelope；result.newer 为 first / second / equal 之一
# → 退出码: 0 或 1
```

确定性「第一更新=0 / 第二更新=1」用临时文件 + `SetLastWriteTimeUtc` 覆盖，不写入 `--help`。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

**检查语义（写死）**：newerx 回答「第一参数是否严格更新」。

- **第一参数 mtime 严格新于第二 → 0**。
- **否则（更旧或相同）→ 1**。相同时 JSON 用 `newer="equal"` 区分，退出码仍为 1。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 / 结果为是 | 第一参数 mtime 严格新于第二 |
| 1 | 一般性失败 / 结果为否 | 第一参数更旧，或两文件 mtime 相同 |
| 2 | 用法错误 | 未知 flag、缺少或多余路径参数 |
| 3 | 输入无效 | 空路径、非法路径、非普通文件（目录 / 重解析点） |
| 4 | 资源不存在 | 第一或第二路径不存在 |
| 5 | 权限不足 | 无权读取第一或第二文件的属性 / mtime |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | 预留（v0.1 无超时控制，不会出现） |

v0.1 实际可能出现的退出码：**0、1、2、3、4、5**。退出码 124 预留不出现。

## 4. JSON 输出

### 4.1 Envelope

第一参数更新：

```json
{
  "tool": "newerx",
  "version": "0.1.0",
  "command": "newerx",
  "ok": true,
  "result": {
    "first": "a.txt",
    "second": "b.txt",
    "first_mtime": "2026-09-17T06:00:00.0000000Z",
    "second_mtime": "2026-09-17T05:00:00.0000000Z",
    "newer": "first"
  },
  "error": null
}
```

第二参数更新（`ok=false` 且 `result` 仍给出报告；`error.code="not_newer"`）：

```json
{
  "tool": "newerx",
  "version": "0.1.0",
  "command": "newerx",
  "ok": false,
  "result": {
    "first": "a.txt",
    "second": "b.txt",
    "first_mtime": "2026-09-17T05:00:00.0000000Z",
    "second_mtime": "2026-09-17T06:00:00.0000000Z",
    "newer": "second"
  },
  "error": {
    "code": "not_newer",
    "message": "first is not newer"
  }
}
```

mtime 相同（`ok=false`；`error.code="equal"`；退出码仍为 **1**，不是 2）：

```json
{
  "tool": "newerx",
  "version": "0.1.0",
  "command": "newerx",
  "ok": false,
  "result": {
    "first": "a.txt",
    "second": "a.txt",
    "first_mtime": "2026-09-17T06:00:00.0000000Z",
    "second_mtime": "2026-09-17T06:00:00.0000000Z",
    "newer": "equal"
  },
  "error": {
    "code": "equal",
    "message": "mtime is equal"
  }
}
```

I/O / 用法类、尚未形成报告时：`ok=false`，`result` 为 `null`，`error` 非空。平坦设计下 `command` 恒为 `"newerx"`。

`first_mtime` / `second_mtime` 为 UTC ISO-8601（`Z` 后缀）。

### 4.2 result schema

| 字段 | 可空性 | 说明 |
|------|--------|------|
| `first` | 否 | 第一路径（调用方原样） |
| `second` | 否 | 第二路径（调用方原样） |
| `first_mtime` | 否 | 第一文件 UTC mtime |
| `second_mtime` | 否 | 第二文件 UTC mtime |
| `newer` | 否 | `"first"` / `"second"` / `"equal"` |

人类轨与 `--json` 轨共用 `NewerReport`（conventions §3.1）。

### 4.3 错误码（error.code）

`not_newer` · `equal` · `invalid_path` · `not_a_file` · `not_found` · `permission_denied` · `usage`

`not_newer` 与 `equal` 只在比较成功且结果为否时与 `result` 一同出现。

## 5. 平台与编码规则

- 路径参数在 Windows 上同时接受 `/` 与 `\`；Linux/macOS 按 POSIX 路径
- 本工具不读文件内容，故无 CRLF/LF 文本语义；命令级输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）
- mtime 一律按 UTC 比较与展示；不报告本地时区
- 路径打开与属性读取交给操作系统
- 读 mtime 是 I/O，不得把文件系统当成纯函数
- 跨平台显式用例：Windows `/` 与 `\`；同一文件两次 → equal / 退出码 1；临时文件设定 mtime 间隔 ≥2s（避开 FAT 2s 粒度）

## 6. 非目标

- ❌ 不做 make / 构建系统 / 规则文件
- ❌ 不做 glob 多源（`newerx target src/**/*.cpp`）
- ❌ 不做 `--stale` 依赖图或依赖清单
- ❌ 不做目录递归、把目录当普通文件比较（目录 → 退出码 3）
- ❌ 不做 atime / ctime / 创建时间比较（v0.1 只比 LastWriteTimeUtc）
- ❌ 不做 touch、复制时间戳、修改文件时间
- ❌ 不做空文件/空目录检查（那是 emptyx）
- ❌ 不做行统计（那是 linex）、不做内容 diff（那是 diffline）、不做体积（那是 sizex）
- ❌ 不做从 stdin 读路径对或 `-` 表示 stdin
- ❌ 不做 man / completion（v0.1 不交付）
- ❌ 不做修改系统状态的操作，因此不提供 `--dry-run`

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 解析 | 2.0.10 | ConsoleAppFramework | 与 pathx/linex/diffline 同一官方库；Microsoft Learn 确认 trim-friendly / AOT-capable | ✅ |
| System.Text.Json | envelope 源生成序列化 | 运行时自带（.NET 10） | Newtonsoft.Json | 禁反射序列化；`JsonSerializerContext` 源生成 | ✅ |

无第三方文件系统库。测试依赖（xunit 等）不入发布物。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.1 | 说明 |
|------|------|------|
| `xutils-dotnet/XUtils.slnx` | 改 | 挂入 Newerx 与 Newerx.Tests |
| `scripts/smoke.ps1` | 改 | `-Tool` ValidateSet 增加 `newerx`；最小用例 |
| `.github/workflows/release-dotnet.yml` | 改 | 标签白名单 `newerx-v*`；项目映射 `xutils-dotnet/src/Newerx` |
| `README.md` | 改 | 工具状态表增加一行（目录登记，不改已发布工具行为） |
| `docs/conventions.md` | 不改 | 不扩写全局规范 |
| `samples/generate.ps1` | 不改 | `--help` 示例使用已有 `tree` 夹具 |

不改 diffline / emptyx / linex 或其他工具行为与 golden。

## 8. AOT 发布配置（C# 线）

csproj 采用 [conventions.md §9.2](../conventions.md) 标准模板（`PublishAot` + `InvariantGlobalization` + `StripSymbols`）。`InvariantGlobalization` 已在 `Directory.Build.props` 全局启用。AOT 不支持交叉编译，各 RID 在对应平台编译（CI 矩阵见 conventions §11）。

| RID | 产物命名 |
|-----|----------|
| `win-x64` | `newerx.exe` |
| `linux-x64` / `osx-arm64` | `newerx` |

体积与冷启动预算见 conventions §9.3。`JsonOut.ToolVersion` 与 csproj `<Version>` 必须同为 `0.1.0`。

## 9. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Newerx/` + `xutils-dotnet/tests/Newerx.Tests/`，挂入 `XUtils.slnx`
- 分层对齐 conventions §14：`Program.cs` 纯入口 + `Cli/` + `Cli/Commands/RootCommand.cs` + `Core/` + `Output/` + `Docs/`；目录不映射命名空间
- `NewerCompare.Compare(DateTime, DateTime)` 纯函数，零 I/O；`GetAttributes` / `GetLastWriteTimeUtc` 在 `CommandRuntime`
- 命令级 golden：人类轨与 `--json` 轨双覆盖；`--help` 两条示例均有对应测试（§2.4）
- 必测跨平台用例：Windows 路径 `/` 与 `\`；同一文件两次 → 退出码 1 且 `newer=equal`；临时文件 mtime 间隔 ≥2s 的第一更新=0 / 第二更新=1
- 交叉点（最小）：见 §7.2

## 10. v0.1 范围冻结

本版只交付 §2.0 第一行。make、glob 多源、`--stale`、目录 mtime、atime/ctime 不得以“顺便”名义进入本版。
