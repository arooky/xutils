# jsoncheck — JSON 语法与基本结构校验器

> 状态：v0.1 已发布 · 技术栈：C#/.NET · 版本目标：0.1.0
> 遵循 [docs/conventions.md](../conventions.md) 全局契约

## 1. 一句话定位

jsoncheck 校验一份 JSON 文档的语法与基本结构（文件或 stdin），并在失败时报告错误位置；**只读、不改写输入，不是 jq，不做任意查询语言，也不做 schema 生态全家桶**。

## 2. 命令面

```
jsoncheck [options] [file]
```

入口形态论证（conventions §1.1）：jsoncheck 只有一个核心动作——"校验一份 JSON"，没有相互独立的操作或工作流，故采用**平坦式**（无子命令）。`file` 是名词参数，选项只修饰校验/输出形态。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| **v0.1（第一版）** | 单文档 RFC 8259 语法校验、错误行列定位、根类型/深度/根成员计数、文件或 stdin、双轨输出 | 最小可用集 |
| v0.2+（扩展） | `--pretty` 只读美化打印、`--duplicate-keys` 重复键报告、多文件汇总 | 本文档一并设计边界；本版不实现 |
| 更后 | `--get` JSON Pointer 查询、`--set`/`--diff`/`--sort-keys`、JSON Schema | 明确非目标，见 §6 |

v0.2+ 扩展**不得**把 jsoncheck 做成 jq 替代品；查询/改写若将来出现，也必须保持只读默认、修改操作带 `--dry-run`。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4） |
| `-q, --quiet` | 只输出结果本身：人类轨仅一行 `valid` 或 `invalid` |
| `-v, --verbose` | 详细模式（说明一律写 stderr）：语法失败时追加出错行摘录与 `^` 指针 |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本 |

本工具无修改系统状态的操作，故不提供 `--dry-run`。

### 2.2 参数与行为

#### `[file]` — 待校验的 JSON 文档

读取一份完整 JSON 值（object / array / string / number / boolean / null），做 RFC 8259 严格解析，并统计基本结构。

```bash
jsoncheck config.json          # 校验文件中的 JSON
jsoncheck --json -             # 从 stdin 读取并输出 envelope
```

输入来源：

- 给出路径：按文件读取；Windows 上路径同时接受 `/` 与 `\`
- 参数为 `-`，或**省略** `file`：从 stdin 读取**整个流**作为一份文档（不是逐行 JSONL 批处理）
- 以 `-` 开头且不是单独 `-` 的参数视为未知 flag（避免 `--no-such-flag` 被当成文件名）；真实文件名以 `-` 开头时请写 `./-file`
- 多余位置参数 → 退出码 **2**

解析规则（v0.1 定稿）：

- 编码：输入按 **UTF-8** 处理；UTF-8 BOM 可接受并剥离后再解析
- 注释、尾随逗号、JSONC、多份顶层值、NDJSON：一律视为语法失败
- 重复对象键：System.Text.Json 默认后写覆盖，v0.1 **不报告**（v0.2+ `--duplicate-keys`）
- 嵌套深度上限跟随 `JsonDocument` 默认 **64**；超限视为语法/结构失败（退出码 1）
- 整份输入读入内存；不提供流式/超大文件模式

成功时人类轨（默认）输出结构摘要，字段来自同一 `CheckResult`：

```
valid
source     config.json
root_kind  object
properties 18
depth      2
bytes      1234
```

- `root_kind`：`object` / `array` / `string` / `number` / `boolean` / `null`
- `properties`：仅根为 object 时输出，值为根对象直接属性个数
- `elements`：仅根为 array 时输出，值为根数组直接元素个数
- `depth`：最大嵌套深度。标量与空容器为 **1**；`{"a":1}` 为 **2**；`[[]]` 为 **2**
- `bytes`：去掉 UTF-8 BOM 后的字节数
- `source`：文件路径原样回显，stdin 为 `-`

语法失败时人类轨 stdout（检查结果，不是提示）：

```
invalid
source     config.json
line       14
column     9
message    ...
```

- `line` / `column` 均为 **1-based**；`column` 是该行内的 **UTF-8 字节偏移**（不是显示列、不是码点列）
- `message` 来自解析器（System.Text.Json），不另造一套诊断文案
- 退出码 **1**（操作已执行，结果为否）
- `-v` 时在 stderr 追加出错行摘录与 `^` 指针；无色时信息不丢失
- `-q` 时 stdout 仅 `invalid`（或成功时仅 `valid`），不输出摘要块

失败场景：

- JSON 语法/结构不通过 → `error.code="invalid_json"`，退出码 **1**
- 非法 UTF-8 字节 → `error.code="invalid_encoding"`，退出码 **3**
- 路径存在但是目录或其他非普通文件 → `error.code="not_a_file"`，退出码 **3**
- 空路径字符串 → `error.code="invalid_path"`，退出码 **3**
- 文件不存在 → `error.code="not_found"`，退出码 **4**
- 无权读取 → `error.code="permission_denied"`，退出码 **5**
- 未知 flag、多余位置参数 → 退出码 **2**（解析期，人类轨写 stderr；`--json` 未成功进入命令动作时不保证 envelope）

### 2.3 stdin 批处理

v0.1 **不做**逐行 JSONL 批处理。`-` / 省略参数表示把 stdin **整份**当作一个 JSON 值。多文档、JSONL 见 §6。

## 3. 退出码表

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 文档是合法 JSON |
| 1 | 一般性失败 / 结果为否 | 语法或基本结构校验不通过（含超深度、尾随内容、空输入） |
| 2 | 用法错误 | 未知 flag、多余位置参数 |
| 3 | 输入无效 | 非法 UTF-8、空路径、路径不是普通文件 |
| 4 | 资源不存在 | 文件不存在 |
| 5 | 权限不足 | 无权读取该文件 |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | 预留（v0.1 无长耗时操作，不会出现） |

v0.1 实际可能出现的退出码：0、1、2、3、4、5。

## 4. JSON 输出

### 4.1 Envelope

成功：

```json
{
  "tool": "jsoncheck",
  "version": "0.1.0",
  "command": "jsoncheck",
  "ok": true,
  "result": {
    "source": "config.json",
    "valid": true,
    "root_kind": "object",
    "property_count": 18,
    "element_count": null,
    "depth": 2,
    "bytes": 1234,
    "line": null,
    "column": null,
    "message": null
  },
  "error": null
}
```

语法失败（`ok=false` 且 `result` 仍给出定位，供机器消费；`error` 为 conventions §3.2 的 `{code,message}`）：

```json
{
  "tool": "jsoncheck",
  "version": "0.1.0",
  "command": "jsoncheck",
  "ok": false,
  "result": {
    "source": "config.json",
    "valid": false,
    "root_kind": null,
    "property_count": null,
    "element_count": null,
    "depth": null,
    "bytes": 40,
    "line": 14,
    "column": 9,
    "message": "..."
  },
  "error": {
    "code": "invalid_json",
    "message": "..."
  }
}
```

I/O 类失败（未形成检查结果）：`ok=false`，`result` 为 `null`，`error` 非空。平坦设计下 `command` 恒为 `"jsoncheck"`。

### 4.2 result schema

| 字段 | 可空性 | 说明 |
|------|--------|------|
| `source` | 否 | 文件路径或 `"-"` |
| `valid` | 否 | 是否通过语法校验 |
| `root_kind` | 失败时 `null` | `object` / `array` / `string` / `number` / `boolean` / `null` |
| `property_count` | 根非 object 或失败时 `null` | 根对象直接属性个数 |
| `element_count` | 根非 array 或失败时 `null` | 根数组直接元素个数 |
| `depth` | 失败时 `null` | 最大嵌套深度（§2.2） |
| `bytes` | 否 | 去 BOM 后的 UTF-8 字节数（语法失败时仍给出已读长度） |
| `line` | 成功时 `null` | 1-based 行号 |
| `column` | 成功时 `null` | 1-based 行内 UTF-8 字节列 |
| `message` | 成功时 `null` | 解析器诊断原文 |

人类轨与 `--json` 轨共用 `CheckResult`（conventions §3.1）。

### 4.3 错误码（error.code）

`invalid_json` · `invalid_encoding` · `invalid_path` · `not_a_file` · `not_found` · `permission_denied` · `usage`

## 5. 平台与编码规则

- 路径参数在 Windows 上同时接受 `/` 与 `\`；Linux/macOS 按 POSIX 路径
- 所有文本输入按 UTF-8 处理（conventions §4）；UTF-8 BOM 可接受
- JSON 空白允许 LF / CR / CRLF；字符串内未转义控制字符仍非法
- 错误列是 UTF-8 字节列，含多字节字符的行不要按终端显示列理解
- 换行风格本身不是校验目标（那是 encx 的领域）

## 6. 非目标

- ❌ 不做 jq / JSONPath / JMESPath 任意查询（`--get` 即便将来出现也只限 JSON Pointer）
- ❌ 不做 JSON Schema / OpenAPI 校验生态
- ❌ 不做原地改写、`--set`、原子写回（那会变成编辑器）
- ❌ 不做 `--pretty` / `--sort-keys` 格式化写回（v0.1；美化若做也只进 stdout）
- ❌ 不做 JSONL / NDJSON / JSONC / 注释 / 尾随逗号兼容
- ❌ 不做 YAML / TOML / XML
- ❌ 不做重复键报告（v0.1；STJ 后写覆盖）
- ❌ 不做多文件差异（`--diff`）
- ❌ 不做流式无限大文件；v0.1 整份读入内存
- ❌ 不做 man / completion（v0.1 不交付；对齐 timex 首发范围）

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 解析 | 2.0.10 | ConsoleAppFramework | 与 pathx/whichx/timex 同一官方库；Microsoft Learn 确认 trim-friendly / AOT-capable | ✅ |
| System.Text.Json | 解析与 envelope 源生成序列化 | 运行时自带（.NET 10） | Newtonsoft.Json | 禁反射序列化；`JsonSerializerContext` 源生成；`JsonDocument`/`JsonException` 提供行列 | ✅ |

无第三方 JSON 库。测试依赖（xunit 等）不入发布物。

## 8. AOT 发布配置（C# 线）

csproj 采用 [conventions.md §9.2](../conventions.md) 标准模板（`PublishAot` + `InvariantGlobalization` + `StripSymbols`）。`InvariantGlobalization` 已在 `Directory.Build.props` 全局启用。AOT 不支持交叉编译，各 RID 在对应平台编译（CI 矩阵见 conventions §11）。

| RID | 产物命名 |
|-----|----------|
| `win-x64` | `jsoncheck.exe` |
| `linux-x64` / `osx-arm64` | `jsoncheck` |

体积与冷启动预算见 conventions §9.3。`JsonOut.ToolVersion` 与 csproj `<Version>` 必须同为 `0.1.0`。

## 9. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Jsoncheck/` + `xutils-dotnet/tests/Jsoncheck.Tests/`，挂入 `XUtils.slnx`
- 分层对齐 conventions §14：`Program.cs` 纯入口 + `Cli/` + `Cli/Commands/RootCommand.cs` + `Core/` + `Output/` + `Docs/`；目录不映射命名空间
- `JsonChecker.Check(ReadOnlySpan<byte>, source)` 纯函数，零 I/O；文件/stdin 读取在 `CommandRuntime`
- 命令级 golden：人类轨与 `--json` 轨双覆盖；`--help` 两条示例均有对应测试（§2.2）
- 必测跨平台用例：CRLF 文档仍合法；UTF-8 中文键值合法；错误列按字节；Windows 路径 `/` 与 `\`
- 交叉点（最小）：`XUtils.slnx`、`scripts/smoke.ps1` ValidateSet `jsoncheck`、`.github/workflows/release-dotnet.yml` 标签 `jsoncheck-v*`；`samples/generate.ps1` 增加 `json/` 夹具供冒烟

## 10. v0.1 范围冻结

v0.1 只交付 §2.0 第一行。`--pretty`、重复键、多文件、查询、schema、man/completion 均不进入本标签。
