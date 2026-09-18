# envx — 环境变量只读查询

> 状态：v0.3 本版定稿 · 技术栈：C#/.NET · 版本目标：0.3.0
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 分期依据：v0.2 已发布无参数列出当前进程环境块。v0.3 只做 **`--target process|user|machine`**（缺省 `process`，与 v0.2 兼容）。不做 set/unset、不写 User/Machine、不读 `.env`。不改 whichx。

## 1. 一句话定位

envx 查看指定目标环境块里一个变量是否存在及其值，或在无名称参数时列出该环境块的全部变量；可选把 PATH 类值按平台分隔符拆开并标注 missing / duplicate。缺省目标是当前进程。**只读查询，不是 set/unset，不是 whichx，不是 setx。**

核心边界（防止功能膨胀）：

- 只读 `Environment.GetEnvironmentVariable(..., target)` / `GetEnvironmentVariables(target)`；不写 User/Machine 注册表，不改环境。
- v0.3：`--target process|user|machine`，缺省 `process`。不传 `--target` 时查/列行为与 v0.2 相同（仅 `version` 升位）。不做 `.env` 文件、不做 set/unset。
- Windows 上 `user`/`machine` 走对应 BCL 目标。非 Windows 上若 OS 不支持该目标 → 退出码 **3**（`unsupported_target`），不假装写成注册表，也不让 BCL 把 User/Machine 静默落到 Process。
- 环境块是 I/O，不是纯函数；进程目标测试必须 `SetEnvironmentVariable` 实写进程环境再读。测试**禁止**写入 User/Machine。

### 1.1 与 whichx 的分界

| | envx | whichx |
|--|------|--------|
| 动作 | 查一个环境变量是否存在及其值；无参数时列出全部 | 解析命令会执行哪个文件 |
| PATH | `--split` 时按分隔符拆开并标 missing/duplicate | `path` 子命令专做 PATH 健康检查，服务于命令解析 |
| 退出码 | 存在=0，不存在=1；列出完成=0 | `resolve` 未命中=1；`path` 发现缺失/重复=1 |
| 写环境 | 不做 | 不做 |

脚本里「这个变量有没有、值是什么 / 某目标环境块有哪些变量」用 envx；「系统会执行哪个 git」用 whichx。`envx --split PATH` 与 `whichx path` 可能看起来像，但前者是通用 PATH 类变量拆分，后者绑定命令解析语义（PATHEXT、占位符展开、候选次序）。不复制 whichx 的 resolve / PATHEXT / `--env` 快照。

### 1.2 对标与取舍

| 工具 | 核心能力 | envx 采纳 | envx 不采纳 |
|------|----------|-----------|-------------|
| POSIX `printenv` 无参数 | 列出全部 `NAME=value` | 无位置参数列出；人类轨 `NAME=value` | 环境块原始顺序（本版按名字 Ordinal 排序） |
| POSIX `printenv NAME` | 打印值；未设置非零 | 存在才给出值 | — |
| POSIX `test -n "${NAME+x}"` | 区分未设置与空值 | 空值仍算存在（退出码 0） | shell 表达式 |
| Windows `set NAME` | 列出前缀匹配 | 精确一名；无参数列出全部 | 前缀匹配、赋值 |
| Windows `setx` | 写入 User/Machine | 只读对应目标 | 任何写入 |

入口形态（conventions §1.1）：只有一个核心动作——「查看指定目标的环境块」，故 **平坦式**（无子命令）。`[name]` 是名词参数；省略则列出；`--split` / `--target` 是修饰。

## 2. 命令面

```
envx [options] [name]
```

平坦设计下 JSON `command` 字段恒等于工具名 `envx`。

| 位置参数 | 约束 |
|----------|------|
| `[name]` | 可选；给出时恰好一个环境变量名 |
| 省略 | 列出指定目标环境块全部变量 |
| 空字符串 / 仅空白 / 单独 `-` | 输入无效（退出码 **3**），不发起查询 / 不列出 |
| 名称含 `=` 或 NUL | 输入无效（退出码 **3**） |

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 查一个进程环境变量的存在与值；`--split` 按平台分隔符拆开并标 missing/duplicate；双轨输出；存在=0、不存在=1 | 最小可用集 |
| v0.2（已发布） | 无位置参数时列出当前进程环境块全部变量（对齐 printenv 无参数；人类轨 `NAME=value`，`-q` 只印 `NAME`） | 已合入并以 `envx-v0.2.0` 打标签 |
| **v0.3（本版）** | `--target process\|user\|machine`（缺省 `process`） | 本文档定稿范围 |
| v0.4+（仅记录不实现） | 从 `.env` 文件读 | 见 §6 |
| 更后 | set / unset / 持久化写入 | 明确非目标，见 §6 |

v0.3 兼容：不传 `--target`（或显式 `--target process`）时，查询/列出规则、人类轨摘要、退出码与 v0.2 相同。JSON `result` 增加必填 `target`（缺省 `"process"`）；envelope `version` 升为 `0.3.0`。

v0.3+ 扩展**不得**把 envx 做成 `setx` 或 dotenv 管理器。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4）。查单名与人类轨来自同一 `EnvReport`；列出与人类轨来自同一 `EnvListReport` |
| `-q, --quiet` | 只输出结果本身：查单名、未拆分时 stdout 一行即值；`--split` 时每行一个条目原文；未设置时 stdout 为空。无参数列出时每行只印 `NAME`。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式：查单名时人类轨追加 `source <target>` 与 `length`（原始值字符数；未设置时 length 为 0）。列出时不额外打摘要行（保持 printenv 形态） |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本。版本输出 `envx 0.3.0` |

本工具无修改系统状态的操作，故不提供 `--dry-run`。

工具专有选项：

| Flag | 说明 |
|------|------|
| `--split` | 若变量存在，按平台 PATH 分隔符拆开条目并标注 missing / duplicate。未设置时仍按「不存在」处理，不拆。**无 `<name>` 时为用法错误（退出码 2）** |
| `--target <store>` | 读取目标：`process`（缺省）、`user`、`machine`。取值大小写敏感，仅接受这三个小写词 |

### 2.2 参数与行为

#### `--target process|user|machine`（v0.3）

缺省 `process`，与 v0.2 的数据源相同。合法取值只有 `process`、`user`、`machine`（小写）。

```bash
envx --target process PATH
envx --target user
envx --json --target machine PATH
```

规则：

- 解析后、读环境块之前校验取值。未知取值（含空串、`Process`、`foo`）→ `error.code="invalid_target"`，退出码 **3**。不走 System.CommandLine `AcceptOnlyFromAmong`（该路径在本仓是解析错误、退出码 2）
- `process`：任意平台；`Environment.GetEnvironmentVariable(name, Process)` / `GetEnvironmentVariables(Process)`
- `user` / `machine`：仅 Windows。调用 BCL 之前用 `OperatingSystem.IsWindows()` 判断；非 Windows → `error.code="unsupported_target"`，退出码 **3**。不把 Unix 假装成注册表，也不依赖 BCL 把 User/Machine 静默落到 Process（否则会像「未设置」）
- 捕获 `PlatformNotSupportedException` 同样映射为 `unsupported_target`（退出码 3）
- 只读。禁止 `SetEnvironmentVariable` 写 User/Machine，禁止写注册表
- `--target` 可与查单名、列出、`--split` 组合；`--split` 仍要求有 `<name>`
- 列出人类轨不因 `--target` 额外打摘要行；JSON `result.target` 始终给出实际目标

#### 无 `[name]` — 列出全部变量（v0.2；v0.3 按 `--target` 选块）

省略名称参数时，读取**指定目标**环境块的全部变量，按变量名 **Ordinal** 升序输出。Hashtable 无序，Ordinal 排序是对 printenv「块序」的显式取舍，便于测试与人类阅读。

```bash
envx
envx -q
envx --json
envx --target process
```

规则：

- 数据源是环境块 I/O，不是纯函数；进程目标测试须 `SetEnvironmentVariable` 实写再读。测试禁止写 User/Machine
- 人类轨（默认）每行 `NAME=value`；值为空时仍输出 `NAME=`；值原样写出（含嵌入换行，与 printenv 相同，不转义）
- 列出人类轨不着色（信息不依赖颜色）
- `-q` 每行只印 `NAME`
- `-v` 不额外打摘要行；`-q` 与 `-v` 同现时 `-q` 优先
- `--json` 使用列出专用 result（`listed=true` + `variables` + `target`），不把字段并进单名 `EnvReport`，以免破坏 v0.1 字段形状
- `--split` 无名称 → 退出码 **2**（`error.code="usage"`）
- 列出完成 → 退出码 **0**（含空环境块）；不是检查类「结果为否」

#### `[name]` — 待查询的环境变量名

给出名称时恰好查询这一名。查询的是 `--target` 指定的环境块。缺省 `process` 时行为与 v0.2 一致。

```bash
envx PATH
envx --json PATH
envx --target process PATH
```

输入来源：

- 名称按调用方原样用于查询与输出；Windows 上查找大小写不敏感（操作系统语义），Unix 大小写敏感
- 以 `-` 开头且不是单独 `-` 的参数视为未知 flag；真实名称以 `-` 开头时请写 `-- -Name`（不额外提供 `--name`）
- 单独 `-`、空串、仅空白 → 退出码 **3**
- 多余位置参数 → 退出码 **2**

存在性规则（v0.1 定稿，v0.3 沿用，读取带 target）：

- `Environment.GetEnvironmentVariable(name, target)` 返回 `null` → **未设置**，退出码 **1**
- 返回空字符串 → **已设置且值为空**，退出码 **0**
- 返回非空字符串 → **已设置**，退出码 **0**
- 读环境块是 I/O，不得把环境当成纯函数
- 不写、不展开条目内的 `%VAR%` / `$VAR`（该目标给出的已是所见的值；Windows User/Machine 上 BCL 可能展开 `REG_EXPAND_SZ`，本版不另做展开）

成功（已设置）时人类轨（默认）输出摘要，字段来自同一 `EnvReport`：

```
name     PATH
exists   true
value    C:\Windows\system32;C:\Windows
```

未设置时人类轨仍输出摘要（`exists false`，无 `value` 行），退出码 **1**；JSON `ok=false` 且 `error.code="not_set"`，`result` 仍给出报告。

`-q` 时：已设置则 stdout 为值本身（可为空行）；未设置则 stdout 为空。

`-v` 且非 `-q` 时，摘要后追加（`source` 为实际 `--target` 词，缺省 `process`）：

```
source   process
length   <int>
```

`-q` 与 `-v` 同现时 `-q` 优先。

#### `--split` — PATH 类拆分

仅当给出 `<name>` 且变量**已设置**时拆分。分隔符：Windows `;`，Unix `:`（`Path.PathSeparator`）。无 `<name>` 时 `--split` 为用法错误（退出码 **2**）。可与 `--target` 组合：拆的是该目标上的值。

规则：

- Windows：引号内的 `;` 不拆；剥离条目两端双引号。Unix：按 `:` 硬拆，无引号规则
- 空项（连续分隔符产生）跳过、不占序号
- 每条标注 `missing`：按**目录**探测 `Directory.Exists`（相对项相对 cwd）；探测失败（含无权限）按 missing，**不**因此改退出码 5
- 重复判定为**纯词法**规范化：去尾部分隔符；Windows 额外忽略大小写与 `/` `\` 差异，并保留 `C:` vs `C:\` 区别（对齐 whichx path 的词法规则，但不抽共享库）；`duplicate_of` 指向首次出现项的 1-based 序号；不解析符号链接、不展开嵌套变量
- missing / duplicate **只作标注**，不改变退出码：变量存在仍为 **0**。这与 whichx `path`「发现问题=1」不同——envx 的检查问题是「变量在不在」
- 未设置时 `--split` 不产生 `entries`（`null`），退出码仍 **1**

`--split` 人类轨（默认；`value` 行省略，改列出条目）：

```
name        PATH
exists      true
separator   ;
count       3
missing     1
duplicates  1
[01] C:\Windows\system32
[02] D:\OldTools              missing
[03] C:\Windows\system32      duplicate of [01]
```

`-q --split`：每行一个条目原文（无 missing/duplicate 标注）。统计写入 JSON / 默认人类轨。

失败场景：

- 多余位置参数 / 未知 flag / `--split` 无名称 → 退出码 **2**（解析期或进入动作后的 usage；人类轨写 stderr；`--json` 未成功进入命令动作时不保证 envelope）
- 空名称 / `-` / 含 `=` 或 NUL → `error.code="invalid_name"`，退出码 **3**
- 未知 `--target` → `error.code="invalid_target"`，退出码 **3**
- 当前 OS 不支持该 `--target` → `error.code="unsupported_target"`，退出码 **3**
- 变量未设置 → `error.code="not_set"`，退出码 **1**（`result` 仍给出报告）

查询完成且变量已设置 → 退出码 **0**（`ok=true`），无论值是否为空、拆分后是否有 missing/duplicate。列出完成 → 退出码 **0**。

### 2.3 stdin 批处理

本版 **不做** stdin / 多名称。从 stdin 读名称列表见 §6。

### 2.4 示例即契约（`--help` 内嵌，每条都有对应测试）

以下示例真实可运行。缺省与 `--target process` 读取**当前进程**环境块（环境块是 I/O）；默认开发机上 `PATH` 已设置。

示例 1 — 列出全部变量：

```bash
envx
# → stdout: 每行 NAME=value（Ordinal 排序）；含 PATH=...
# → 退出码: 0
```

示例 2 — 查询 PATH 是否存在：

```bash
envx PATH
# → stdout: name / exists true / value <本机 PATH>
# → 退出码: 0（PATH 已设置时）
```

示例 3 — 显式进程目标（与缺省一致）：

```bash
envx --target process PATH
# → stdout: 与「envx PATH」相同
# → 退出码: 0（PATH 已设置时）
```

「未设置=1 / 空值=0 / `--split` missing+duplicate / `-q` 只印 NAME / 未知 target=3」用测试覆盖，不写入 `--help`。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

**检查语义（查单名）**：envx 回答「这个环境变量是否已设置」。

- **已设置（含空值）→ 0**。
- **未设置 → 1**。JSON 用 `exists=false` 与 `error.code="not_set"` 表达。

**列出语义（无名称）**：列出完成 → **0**（不是检查类「结果为否」）。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 / 结果为是 | 变量已设置（值可为空）；无参数时列出完成 |
| 1 | 一般性失败 / 结果为否 | 变量未设置 |
| 2 | 用法错误 | 未知 flag、多余名称参数、`--split` 无名称、`--target` 缺值 |
| 3 | 输入无效 | 空名称、单独 `-`、名称含 `=` 或 NUL、未知 `--target`、当前 OS 不支持该 `--target` |
| 4 | 资源不存在 | 预留（环境变量未设置走退出码 1，不占用 4） |
| 5 | 权限不足 | 预留（读环境块不报 5；拆分条目无权限按 missing） |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | 预留（本版无超时控制，不会出现） |

本版实际可能出现的退出码：**0、1、2、3**。退出码 4、5、124 预留不出现。

## 4. JSON 输出

### 4.1 Envelope

已设置（查单名；相对 v0.2 增加 `target`，`version` 为 `0.3.0`）：

```json
{
  "tool": "envx",
  "version": "0.3.0",
  "command": "envx",
  "ok": true,
  "result": {
    "name": "PATH",
    "exists": true,
    "value": "C:\\Windows\\system32;C:\\Windows",
    "target": "process",
    "split": false,
    "separator": null,
    "count": null,
    "missing": null,
    "duplicates": null,
    "entries": null
  },
  "error": null
}
```

未设置（`ok=false` 且 `result` 仍给出报告；`error.code="not_set"`）：

```json
{
  "tool": "envx",
  "version": "0.3.0",
  "command": "envx",
  "ok": false,
  "result": {
    "name": "ENVX_NO_SUCH_VAR",
    "exists": false,
    "value": null,
    "target": "process",
    "split": false,
    "separator": null,
    "count": null,
    "missing": null,
    "duplicates": null,
    "entries": null
  },
  "error": {
    "code": "not_set",
    "message": "environment variable is not set"
  }
}
```

`--split` 且已设置（示意）：

```json
{
  "tool": "envx",
  "version": "0.3.0",
  "command": "envx",
  "ok": true,
  "result": {
    "name": "PATH",
    "exists": true,
    "value": "C:\\Windows;C:\\Windows;D:\\Old",
    "target": "process",
    "split": true,
    "separator": ";",
    "count": 3,
    "missing": 1,
    "duplicates": 1,
    "entries": [
      {"index": 1, "raw": "C:\\Windows", "missing": false, "duplicate_of": null},
      {"index": 2, "raw": "C:\\Windows", "missing": false, "duplicate_of": 1},
      {"index": 3, "raw": "D:\\Old", "missing": true, "duplicate_of": null}
    ]
  },
  "error": null
}
```

无参数列出（另一份 result 形状，单 envelope，不用 JSONL）：

```json
{
  "tool": "envx",
  "version": "0.3.0",
  "command": "envx",
  "ok": true,
  "result": {
    "listed": true,
    "target": "process",
    "count": 2,
    "variables": [
      {"name": "FOO", "value": "bar"},
      {"name": "PATH", "value": "C:\\Windows"}
    ]
  },
  "error": null
}
```

用法 / 输入无效、尚未形成报告时：`ok=false`，`result` 为 `null`，`error` 非空。平坦设计下 `command` 恒为 `"envx"`。

### 4.2 result schema（查单名）

| 字段 | 可空性 | 说明 |
|------|--------|------|
| `name` | 否 | 调用方给出的变量名原样 |
| `exists` | 否 | 是否已设置 |
| `value` | 未设置时 `null` | 原始值；已设置时可为空字符串 |
| `target` | 否 | `"process"` / `"user"` / `"machine"`；缺省为 `"process"` |
| `split` | 否 | 是否请求了 `--split` |
| `separator` | 未拆分时 `null` | `";"` 或 `":"` |
| `count` | 未拆分时 `null` | 非空条目数 |
| `missing` | 未拆分时 `null` | missing 条数 |
| `duplicates` | 未拆分时 `null` | duplicate 条数 |
| `entries` | 未拆分或未设置时 `null` | 条目数组；拆分后无条目时为 `[]` |
| `entries[].index` | 否 | 1-based |
| `entries[].raw` | 否 | 拆出的原文（Windows 已剥引号） |
| `entries[].missing` | 否 | 目录不存在 |
| `entries[].duplicate_of` | 非重复时 `null` | 首次出现项的 index |

人类轨与 `--json` 轨共用 `EnvReport`（conventions §3.1）。相对 v0.2 增加 `target`；其余字段形状不变。

### 4.3 result schema（列出）

| 字段 | 可空性 | 说明 |
|------|--------|------|
| `listed` | 否 | 恒为 `true`，与查单名 result 区分 |
| `target` | 否 | `"process"` / `"user"` / `"machine"`；缺省为 `"process"` |
| `count` | 否 | 变量个数 |
| `variables` | 否 | 数组；空环境块为 `[]` |
| `variables[].name` | 否 | 该目标环境块中的变量名 |
| `variables[].value` | 否 | 原始值；已设置可为空字符串 |

人类轨与 `--json` 轨共用 `EnvListReport`。AOT 下 lookup 走 `EnvelopeDto`+`EnvResultDto`；list 走 `ListEnvelopeDto`+`EnvListResultDto`（源生成，不反射）。

### 4.4 错误码（error.code）

`not_set` · `invalid_name` · `invalid_target` · `unsupported_target` · `usage`

`not_set` 只在查询完成且变量未设置时与 `result` 一同出现。`invalid_target` / `unsupported_target` 尚未形成报告，`result` 为 `null`。

## 5. 平台与编码规则

- 变量名与值按 UTF-8 处理（conventions §4）
- Windows 查找大小写不敏感；Linux/macOS 大小写敏感。跨平台显式用例：同一进程内设置 `EnvxCase` 后查 `envxcase`——Windows 命中、Unix 未设置
- `--target user|machine` 仅 Windows 支持；非 Windows 退出码 3（`unsupported_target`）。跨平台显式用例：Unix 上 `envx --target user PATH` → 3
- 列出按名字 Ordinal 排序（大小写敏感排序键；Windows 上 `Path` 与 `PATH` 不会同时出现）
- `--split` 分隔符：Windows `;`，Unix `:`
- 路径类条目在 Windows 上 `/` 与 `\` 在重复判定中视为相同；存在性探测交给操作系统
- 读环境块与 `Directory.Exists` 都是 I/O，不得当成纯函数
- 命令级输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）
- 跨平台显式用例：Windows `/` 与 `\` 重复；Unix 冒号拆分；空值 vs 未设置；无参数列出含实测写入的进程变量；进程专有变量在 `user`/`machine` 上看不见

## 6. 非目标

- ❌ 不做 set / unset / `setx` / 写入 User 或 Machine（`--target` 只读）
- ❌ 不做 `.env` 文件读写、dotenv 加载（见 v0.4+）
- ❌ 不做命令解析、PATHEXT、PATH 占位符展开（那是 whichx）
- ❌ 不做从 stdin 读名称列表或批处理
- ❌ 不做环境快照 diff（可组合：两次 `envx --json` + diffline）
- ❌ 不做前缀匹配（Windows `set NAME`）
- ❌ 不做 man / completion（本版不交付）
- ❌ 不做修改系统状态的操作，因此不提供 `--dry-run`
- ❌ 不在非 Windows 上模拟 User/Machine 注册表

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 解析 | 2.0.10 | ConsoleAppFramework | 与 pathx/newerx 同一官方库；Microsoft Learn 确认 trim-friendly / AOT-capable | ✅ |
| System.Text.Json | envelope 源生成序列化 | 运行时自带（.NET 10） | Newtonsoft.Json | 禁反射序列化；`JsonSerializerContext` 源生成 | ✅ |

无第三方环境/文件系统库。测试依赖（xunit 等）不入发布物。不抽取 whichx 的 `PathDiagnostics`（尚未出现「相同且会因同一原因一起变化」的代码，conventions §5）。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.3 | 说明 |
|------|------|------|
| `xutils-dotnet/src/Envx/` | 改 | `--target` 实现与版本升位 |
| `xutils-dotnet/tests/Envx.Tests/` | 改 | target 用例；保留 v0.1/v0.2 兼容测试 |
| `scripts/smoke.ps1` | 改 | 版本串 `0.3.0`；追加 `--target process` 与未知 target 退出 3 |
| `README.md` | 改 | envx 行升到 v0.3.0 |
| `xutils-dotnet/XUtils.slnx` | 不改 | v0.1 已挂入 |
| `.github/workflows/release-dotnet.yml` | 不改 | `envx-v*` 已覆盖 |
| `docs/conventions.md` | 不改 | 不扩写全局规范 |
| `samples/generate.ps1` | 不改 | `--help` 示例使用进程环境，无需新夹具 |

不改 whichx / newerx 或其他工具行为与 golden。

## 8. AOT 发布配置（C# 线）

csproj 采用 [conventions.md §9.2](../conventions.md) 标准模板（`PublishAot` + `InvariantGlobalization` + `StripSymbols`）。`InvariantGlobalization` 已在 `Directory.Build.props` 全局启用。AOT 不支持交叉编译，各 RID 在对应平台编译（CI 矩阵见 conventions §11）。

| RID | 产物命名 |
|-----|----------|
| `win-x64` | `envx.exe` |
| `linux-x64` / `osx-arm64` | `envx` |

体积与冷启动预算见 conventions §9.3。`JsonOut.ToolVersion` 与 csproj `<Version>` 必须同为 `0.3.0`。

## 9. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Envx/` + `xutils-dotnet/tests/Envx.Tests/`，挂入 `XUtils.slnx`
- 分层对齐 conventions §14：`Program.cs` 纯入口 + `Cli/` + `Cli/Commands/RootCommand.cs` + `Core/` + `Output/` + `Docs/`；目录不映射命名空间
- `EnvName.InvalidReason` 与 `EnvTarget.Parse` / `PathLikeSplit.Tokenize` 为纯函数，零 I/O；`GetEnvironmentVariable` / `GetEnvironmentVariables` 与 `Directory.Exists` 在 `CommandRuntime`。`EnvTarget.EnsureSupported` 读 OS 身份，不是环境块 I/O
- 命令级 golden：人类轨与 `--json` 轨双覆盖；`--help` 每条示例均有对应测试（§2.4）：无参数列出、查单名 `PATH`、`--target process PATH`
- 必测：空值 vs 未设置；Windows `/` 与 `\` 重复；`--split` 标注 missing；名称含 `=` → 退出码 3；未知 `--target` → 3（`invalid_target`）；非 Windows `user`/`machine` → 3（`unsupported_target`）；进程专有变量 `process` 可见而 `user`/`machine` 为 `not_set`（Windows）；Windows `--target machine` 只读现有 Machine 变量（如 `windir`/`OS`），测试不写 User/Machine；`SetEnvironmentVariable` 写入后无参数列出能看到该名；`-q` 列出只印 NAME；`--split` 无名称 → 2
- 交叉点（最小）：见 §7.2

## 10. v0.3 范围冻结

本版只交付 §2.0「v0.3」行：只读 `--target process|user|machine`。set/unset、`.env`、写入 User/Machine、whichx 式命令解析不得以“顺便”名义进入本版。
