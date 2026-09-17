# linex — 文本行统计器

> 状态：v0.1 已发布 · 技术栈：C#/.NET · 版本目标：0.1.0
> 遵循 [docs/conventions.md](../conventions.md) 全局契约

## 1. 一句话定位

linex 统计一份文本或一棵目录里的行数（总行、空行、非空、最长行），可用扩展名过滤目录展开；**只读，不是 cloc/scc，不做语言识别、直方图或注释分类**。

## 2. 命令面

```
linex [options] [path...]
```

入口形态论证（conventions §1.1）：linex 只有一个核心动作——"统计文本行"，没有相互独立的操作或工作流，故采用**平坦式**（无子命令）。`path` 是名词参数，选项只修饰扫描范围与输出形态。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| **v0.1（第一版）** | 文件 / 目录 / stdin 行统计；总行、空行、非空、最长行；目录递归 + `--extensions` 过滤；双轨输出 | 最小可用集 |
| v0.2+（扩展） | `--longer-than` 超长行列表、简单直方图 | 本文档一并设计边界；本版不实现 |
| 更后 | 语言识别、注释/空白分类、cloc 兼容报表 | 明确非目标，见 §6 |

v0.2+ 扩展**不得**把 linex 做成代码统计平台。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4） |
| `-q, --quiet` | 只输出结果本身：人类轨一行四个整数 `lines empty nonempty longest` |
| `-v, --verbose` | 详细模式：人类轨在摘要前输出每个计入文件的一行明细 |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本 |

本工具无修改系统状态的操作，故不提供 `--dry-run`。

### 2.2 参数与行为

#### `[path...]` — 待统计的文件、目录或 stdin

省略路径时默认统计当前目录 `.`。可给多个路径，结果**合并为一份汇总**（同一规范化路径只计一次）。路径为 `-` 时，把 stdin **整份**当作一个名为 `-` 的文本。

```bash
linex samples/fixtures/tree/src/main.cpp          # 统计单个文件
linex --extensions md --json samples/fixtures/tree  # 目录展开并按扩展名过滤，输出 envelope
```

输入来源：

- 给出文件路径：按文件读取；Windows 上路径同时接受 `/` 与 `\`
- 给出目录：递归展开普通文件（不跟随符号链接 / junction / 其他重解析点）
- 参数为 `-`：从 stdin 读取整个流
- `--extensions` **只过滤目录展开**；显式文件参数与 stdin 始终计入
- 以 `-` 开头且不是单独 `-` 的参数视为未知 flag；真实文件名以 `-` 开头时请写 `./-file`
- 空路径字符串 → 退出码 **3**

行规则（v0.1 定稿）：

- 编码：输入按 **UTF-8** 处理；UTF-8 BOM 可接受并剥离后再统计
- 换行：识别 `LF` / `CRLF` / 单独 `CR`；行长度**不含**换行符
- 空文件 → 0 行；末尾换行**不**额外产生空行（`a\n` 为 1 行）
- 无结尾换行的最后一行仍计入
- **空行**：去掉换行后长度为 0，或每个 Unicode 标量均为空白（`Rune.IsWhiteSpace`）
- **最长行**：该行 Unicode 标量个数（rune count，不是 UTF-16 代码单元、不是显示列）
- 目录展开时，前 8 KiB 含 `NUL` 的文件视为二进制并跳过（计入 `errors`，退出码 1）；显式文件参数即使含 `NUL` 也按 UTF-8 文本统计
- 重叠路径按规范化绝对路径去重（Windows 上忽略大小写）

成功时人类轨（默认）输出摘要，字段来自同一 `LineReport`：

```
files      3
lines      42
empty      8
nonempty   34
longest    87
longest_in src/foo.cs
```

- `files`：计入的文件数（含 stdin 这一份）
- `lines` = `empty` + `nonempty`
- `longest_in`：拥有最长行的文件路径；0 个文件时省略该行，JSON 中为 `null`
- 并列最长时取遍历中先出现的那一个（文件按 Ordinal 路径排序后稳定）

`-q` 时 stdout 仅：

```
42 8 34 87
```

`-v` 且非 `-q` 时，摘要前先输出每个文件一行（空格对齐）：`lines empty nonempty longest path`。`-q` 与 `-v` 同现时 `-q` 优先。

失败场景：

- 顶层路径不存在 → `error.code="not_found"`，退出码 **4**
- 顶层路径无权访问 → `error.code="permission_denied"`，退出码 **5**
- 显式文件不是普通文件（例如把目录误当成需要 `--extensions` 以外的“文件打开失败”之外：目录走展开）——对显式路径：目录=展开；其他非普通文件 → `error.code="not_a_file"`，退出码 **3**
- 显式文件 / stdin 非法 UTF-8 → `error.code="invalid_encoding"`，退出码 **3**
- `--extensions` 分词后为空（如 `--extensions ,`）→ `error.code="invalid_extensions"`，退出码 **3**
- 目录展开中个别文件读失败 / 非法 UTF-8 / 二进制跳过 → 汇总仍输出，`errors` 非空，退出码 **1**，`error.code="partial_failure"`
- 未知 flag → 退出码 **2**（解析期，人类轨写 stderr；`--json` 未成功进入命令动作时不保证 envelope）

### 2.3 stdin 批处理

v0.1 **不做**逐行路径批处理。`-` 表示把 stdin **整份**当作一份文本统计。从 stdin 读路径列表见 §6。

### 2.4 示例即契约

以下两条写入 `--help`，每条都有对应测试：

```bash
linex samples/fixtures/tree/src/main.cpp
linex --extensions md --json samples/fixtures/tree
```

夹具由 `samples/generate.ps1` 幂等生成。契约是命令行、字段形状与退出码；`main.cpp` 夹具内容为一行 C++ 占位，断言 `lines=1`。

## 3. 退出码表

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 统计完成且无跳过项 |
| 1 | 一般性失败 / 结果为否 | 目录展开部分文件跳过或读失败（仍给出可统计部分） |
| 2 | 用法错误 | 未知 flag、非法选项组合 |
| 3 | 输入无效 | 非法 UTF-8（显式文件/stdin）、空路径、非普通文件、非法 `--extensions` |
| 4 | 资源不存在 | 顶层路径不存在 |
| 5 | 权限不足 | 无权读取顶层路径 |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | 预留（v0.1 无超时控制，不会出现） |

v0.1 实际可能出现的退出码：0、1、2、3、4、5。

## 4. JSON 输出

### 4.1 Envelope

成功：

```json
{
  "tool": "linex",
  "version": "0.1.0",
  "command": "linex",
  "ok": true,
  "result": {
    "files": 3,
    "lines": 42,
    "empty": 8,
    "nonempty": 34,
    "longest": 87,
    "longest_path": "src/foo.cs",
    "items": [
      {
        "path": "src/foo.cs",
        "lines": 20,
        "empty": 4,
        "nonempty": 16,
        "longest": 87
      }
    ],
    "errors": []
  },
  "error": null
}
```

部分失败（`ok=false` 且 `result` 仍给出已统计部分；`error.code="partial_failure"`）：

```json
{
  "tool": "linex",
  "version": "0.1.0",
  "command": "linex",
  "ok": false,
  "result": {
    "files": 1,
    "lines": 10,
    "empty": 1,
    "nonempty": 9,
    "longest": 40,
    "longest_path": "a.txt",
    "items": [
      {
        "path": "a.txt",
        "lines": 10,
        "empty": 1,
        "nonempty": 9,
        "longest": 40
      }
    ],
    "errors": [
      {
        "path": "b.bin",
        "code": "binary_file",
        "message": "skipped binary file: 'b.bin'"
      }
    ]
  },
  "error": {
    "code": "partial_failure",
    "message": "1 path(s) skipped"
  }
}
```

I/O / 用法类、尚未形成报告时：`ok=false`，`result` 为 `null`，`error` 非空。平坦设计下 `command` 恒为 `"linex"`。

### 4.2 result schema

| 字段 | 可空性 | 说明 |
|------|--------|------|
| `files` | 否 | 计入的文件数 |
| `lines` | 否 | 总行 |
| `empty` | 否 | 空行 |
| `nonempty` | 否 | 非空行 |
| `longest` | 否 | 全局最长行 rune 数；无文件时为 0 |
| `longest_path` | 无文件时 `null` | 拥有最长行的路径 |
| `items` | 否（可空数组） | 每个计入文件一份 `FileStat` |
| `errors` | 否（可空数组） | 跳过项；无跳过时为 `[]` |

`items[]`：`path`, `lines`, `empty`, `nonempty`, `longest`（均不可空）。

`errors[]`：`path`, `code`, `message`。

人类轨与 `--json` 轨共用 `LineReport`（conventions §3.1）。

### 4.3 错误码（error.code）

`partial_failure` · `invalid_encoding` · `invalid_path` · `invalid_extensions` · `not_a_file` · `not_found` · `permission_denied` · `binary_file` · `usage`

`binary_file` 只出现在 `result.errors[]`（目录展开跳过），不单独作为进程级失败码。

## 5. 平台与编码规则

- 路径参数在 Windows 上同时接受 `/` 与 `\`；Linux/macOS 按 POSIX 路径
- 所有文本输入按 UTF-8 处理（conventions §4）；UTF-8 BOM 可接受
- 换行风格只影响切分，不报告 LF/CRLF（那是 encx 的领域）
- 扩展名匹配使用 **OrdinalIgnoreCase**（`cs` 与 `.CS` 相同）；路径比较 Windows 上忽略大小写，其他平台 Ordinal
- 目录展开不跟随重解析点；显式路径交给操作系统打开语义
- 读文件是 I/O，不得把文件系统当成纯函数

## 6. 非目标

- ❌ 不做语言识别、按语言汇总（那是 cloc / scc 的领域）
- ❌ 不做注释 vs 代码 vs 空白的分类全家桶
- ❌ 不做直方图、`--longer-than`（v0.1；若做也只进后续小版本）
- ❌ 不做编码探测或转码（那是 encx）
- ❌ 不做体积统计（那是 sizex）
- ❌ 不做空文件/空目录检查与删除（那是 emptyx）
- ❌ 不做从 stdin 逐行读路径列表
- ❌ 不做 `--exclude` glob、尊重 `.gitignore`、跳过 `node_modules` 默认黑名单
- ❌ 不做并行扫描、进度条
- ❌ 不做 man / completion（v0.1 不交付）

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 解析 | 2.0.10 | ConsoleAppFramework | 与 pathx/jsoncheck 同一官方库；Microsoft Learn 确认 trim-friendly / AOT-capable | ✅ |
| System.Text.Json | envelope 源生成序列化 | 运行时自带（.NET 10） | Newtonsoft.Json | 禁反射序列化；`JsonSerializerContext` 源生成 | ✅ |

无第三方解析库。测试依赖（xunit 等）不入发布物。

## 8. AOT 发布配置（C# 线）

csproj 采用 [conventions.md §9.2](../conventions.md) 标准模板（`PublishAot` + `InvariantGlobalization` + `StripSymbols`）。`InvariantGlobalization` 已在 `Directory.Build.props` 全局启用。AOT 不支持交叉编译，各 RID 在对应平台编译（CI 矩阵见 conventions §11）。

| RID | 产物命名 |
|-----|----------|
| `win-x64` | `linex.exe` |
| `linux-x64` / `osx-arm64` | `linex` |

体积与冷启动预算见 conventions §9.3。`JsonOut.ToolVersion` 与 csproj `<Version>` 必须同为 `0.1.0`。

## 9. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Linex/` + `xutils-dotnet/tests/Linex.Tests/`，挂入 `XUtils.slnx`
- 分层对齐 conventions §14：`Program.cs` 纯入口 + `Cli/` + `Cli/Commands/RootCommand.cs` + `Core/` + `Output/` + `Docs/`；目录不映射命名空间
- `LineCounter.Count(ReadOnlySpan<char>)` 纯函数，零 I/O；文件/目录/stdin 读取在 `CommandRuntime`
- 命令级 golden：人类轨与 `--json` 轨双覆盖；`--help` 两条示例均有对应测试（§2.4）
- 必测跨平台用例：CRLF 与 LF 行数一致；UTF-8 中文行的 rune 长度；Windows 路径 `/` 与 `\`；末尾换行不产生额外空行
- 交叉点（最小）：`XUtils.slnx`、`scripts/smoke.ps1` ValidateSet `linex`、`.github/workflows/release-dotnet.yml` 标签 `linex-v*`；冒烟使用已有 `samples/fixtures/tree`，不改其他工具行为

## 10. v0.1 范围冻结

本版只交付 §2.0 第一行。语言识别、直方图、注释分类、`.gitignore` 排除不得以“顺便”名义进入本版。
