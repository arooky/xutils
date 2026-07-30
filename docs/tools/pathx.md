# pathx — 路径解释与转换工具

> 状态：设计定稿 · 技术栈：C#/.NET（dotnet 线首个工具）· 版本目标：0.1.0 · 修订：2026-07-30
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 第一版仅 normalize / absolute / relative / split，其余为后续扩展
> 变更记录：2026-07-30 依同类工具对标调研（realpath / cygpath / wslpath / PowerShell / Python pathlib / Node.js path / Go filepath）新增 split `extensions[]`（§2.2）、全局选项 `--as`（§2.1）、v0.2+ 候选清单（§2.3）

## 1. 一句话定位

对路径字符串做**纯词法**的解释、比较与转换（规范化、绝对化、相对化、拆分、格式转换、URI、shell 引用），默认不触碰文件系统；仅 `resolve` 与 `same --physical` 例外。

## 2. 命令面

```
pathx <subcommand> [args] [flags]
```

### 2.0 版本分期

| 阶段 | 子命令 | 说明 |
|------|--------|------|
| **v0.1（第一版）** | `normalize` `absolute` `relative` `split` | 纯词法四命令 + stdin 批处理 + `--json`，即"第一版功能" |
| v0.2+（扩展） | `same` `resolve` `convert` `uri` `quote` | "后续扩展"；本文档一并设计，实现按期交付 |

此外 §2.3 末尾维护一份 v0.2+ **候选清单（未定稿）**，来自同类工具对标调研。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4） |
| `-q, --quiet` | 只输出结果本身 |
| `-v, --verbose` | 详细模式（如显示词法处理步骤） |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `--as <auto\|windows\|unix>` | 平台风格选择：输入解释规则 + 输出分隔符风格，默认 `auto`（见下；v0.1 生效于四个词法子命令） |
| `-h, --help` / `-V, --version` | 帮助 / 版本 |

pathx 无修改系统状态的操作，故不提供 `--dry-run`。

#### 全局选项 `--as <auto|windows|unix>`（v0.1）

对标 Node.js `path.win32` / `path.posix` 的显式模式选择。`--as` 同时决定两件事：**输入解释规则**与**输出分隔符风格**。

| 取值 | 输入解释规则 | 输出分隔符 |
|------|--------------|------------|
| `auto`（默认） | 联合解析：`/` 与 `\` 均为分隔符，识别盘符、UNC、`\\?\` 前缀（现状行为，保持不变） | 跟随输入中首个出现的分隔符 |
| `windows` | 与 `auto` 相同（Windows 本身同时接受 `/` 与 `\`） | 强制 `\` |
| `unix` | POSIX 规则：仅 `/` 是分隔符；`\` 是普通文件名字符；不识别盘符 / UNC / `\\?\` 前缀（如 `C:\a` 是单一相对组件） | 强制 `/` |

精确语义（实现者无需再做决策）：

- `auto` 的风格判定：按参数出现顺序扫描**显式输入**（`normalize`/`split` 的 `<path>`；`absolute` 的 `<path>`、再显式 `--base`；`relative` 的 `<from>`、再 `<to>`），取首个出现的分隔符；全部显式输入均无分隔符时回退当前平台本机风格。`normalize` 对无分隔符输入原样输出的既有规则不变
- 默认 base（cwd）以及相对路径绝对化时引入的 cwd 始终按当前平台本机规则解析，**不参与** `auto` 判定、不受 `--as` 解释约束；仅其输出分隔符按最终风格呈现，盘符保留（如 `C:/proj/foo`，与 v0.2 `convert --to unix` 的盘符保留规则一致）
- 显式 `--base` 与 `<from>`/`<to>` 按同一 `--as` 模式解释；强制模式不对"不匹配该风格"的输入做任何智能纠正（纯词法，按规则处理即可）
- `--as` 不改变 `split` 的 `kind` 判定语义（`kind` 描述解释后的输入结构，如 `--as windows` 下 `/foo` 仍为 `kind=unix`，仅输出分隔符变为 `\`），也不做盘符 ↔ `/mnt/<x>` 映射——**`wsl` 不是本选项的合法取值**，Windows↔WSL 转换是 v0.2 `convert --to wsl` 的职责；`--as wsl` 及其他非法取值 → 退出码 **2**
- stdin 批处理（§2.4）下 `--as` 对每行独立生效；`auto` 逐行独立判定风格
- v0.1 仅 `normalize` / `absolute` / `relative` / `split` 四个词法子命令接受 `--as`；v0.2+ 子命令是否支持在各自定稿时决定

```bash
pathx normalize "C:/proj/./a/../b" --as windows   # → C:\proj\b
pathx normalize "src\..\lib" --as unix            # `\` 是普通字符，单一组件 → 原样输出 src\..\lib
pathx absolute "foo" --as unix                    # Windows 下 cwd=C:\proj → C:/proj/foo
```

### 2.2 子命令（v0.1 第一版）

#### `normalize <path>` — 词法规范化

折叠 `.`、`..`、重复分隔符。纯词法，不检查存在性，不解析符号链接。

```bash
pathx normalize "./src/../src/main.cpp"     # → src/main.cpp
pathx normalize "C:\proj\.\a\..\b\"         # → C:\proj\b
```

规则：
- 输出分隔符风格跟随输入（以输入中首个出现的分隔符为准；无分隔符则原样输出）——即全局 `--as auto` 的默认行为，可用 `--as` 强制（§2.1）
- 前导 `..` 无法折叠时保留（`../x` → `../x`）
- 根之上的 `..` 吸收（`C:\..\x` → `C:\x`，`/..` → `/`）
- 去除尾部分隔符（根路径除外）

#### `absolute <path> [--base <dir>]` — 绝对化

以 `--base`（默认当前工作目录）为基准词法拼接并规范化。不解析符号链接。

```bash
pathx absolute "../config"
pathx absolute "src\Program.cs" --base "D:\Project"   # → D:\Project\src\Program.cs
```

> 注：本示例遵循 §2.1 `--as auto` 判定规则——输出分隔符跟随显式输入中首个出现的分隔符（此处 `<path>` 的 `\`）；若输入写作 `src/Program.cs`，则输出为 `/` 风格的 `D:/Project/src/Program.cs`。

#### `relative <from> <to>` — 相对化

计算从 `from` 到 `to` 的相对路径。两参数先各自绝对化再词法比较。

```bash
pathx relative "D:\Project\src" "D:\Project\tests"   # → ..\tests
```

- 跨盘符 / 不同 UNC 根之间不存在相对路径：`ok=false`，`error.code="no_relative_path"`，退出码 **1**

#### `split <path>` — 结构拆分

拆出路径的结构成分。

```bash
pathx split "D:\Project\src\main.cpp"
```

人类轨输出：

```
kind       windows
root       D:\
dir        D:\Project\src
components Project, src, main.cpp
file_name  main.cpp
stem       main
extension  cpp
extensions cpp
```

JSON 轨 result 示例（多扩展名场景）：

```json
{
  "input": "archive.tar.gz",
  "kind": "relative",
  "root": null,
  "dir": null,
  "components": ["archive.tar.gz"],
  "file_name": "archive.tar.gz",
  "stem": "archive.tar",
  "extension": "gz",
  "extensions": ["tar", "gz"]
}
```

`kind` 取值：`windows`（盘符）、`unc`（`\\server\share`）、`unix`（`/` 开头）、`relative`。

扩展名规则（`extension` 与 `extensions` 共用同一切分逻辑；`extensions` 对标 Python pathlib 的 `.suffixes`，两字段均**不带点**）：

1. 切分只作用于 `file_name`：若 `file_name` 以 `.` 结尾，则整体无扩展名；否则先剥离全部前导 `.`（隐藏文件语义），再按 `.` 分段——首段计入 `stem`，其余各段按原顺序构成 `extensions`
2. `extension` 恒等于 `extensions` 的最后一项；`extensions` 为空时 `extension` 为 `null`
3. `stem` 定义不变：`file_name` 去掉最后一个扩展名及其点；`extensions` 为空时 `stem = file_name`
4. 边界用例：
   - `a.tar.gz` → `stem="a.tar"`、`extension="gz"`、`extensions=["tar","gz"]`
   - `main.cpp` → `stem="main"`、`extension="cpp"`、`extensions=["cpp"]`
   - `Makefile`（无 `.`）→ `extension=null`、`extensions=[]`、`stem="Makefile"`
   - `.gitignore`（隐藏文件）→ `stem=".gitignore"`、`extension=null`、`extensions=[]`
   - `.tar.gz`（文件名本身以 `.` 开头）→ 前导点剥离后按 `tar.gz` 切分 → `stem=".tar"`、`extension="gz"`、`extensions=["gz"]`
   - 以 `.` 结尾（`a.`、`a.tar.`）→ `extension=null`、`extensions=[]`、`stem=file_name`
   - 连续点按字面切分产生空段：`a..b` → `stem="a."`、`extension="b"`、`extensions=["","b"]`（与 pathlib `.suffixes` 行为一致）
   - `file_name` 为 `null`（如根路径 `C:\`）→ `extension` 与 `extensions` 均为 `null`（不适用字段为 `null`）；`file_name` 存在但无扩展名时 `extensions=[]`
5. 人类轨中 `extensions` 与 `components` 同样以逗号列表显示；空数组时该行值留空

### 2.3 子命令（v0.2+ 扩展）

#### `same <a> <b> [--physical]` — 同一性判断

判断两个路径是否指向同一位置。

```bash
pathx same ./config.json ./src/../config.json        # 词法模式
pathx same D:\proj\link D:\real\dir --physical       # 物理模式
```

- 默认**词法模式**：各自绝对化 + 规范化后按平台规则比较（Windows 忽略大小写与分隔符差异）；不要求路径存在
- `--physical`：解析符号链接/junction、还原真实大小写后比较；任一路径不存在 → 退出码 **4**
- 结果用退出码表达：**0 = 相同，1 = 不同**（脚本可直接 `pathx same a b && ...`）

#### `resolve <path>` — 物理解析

返回规范物理路径：跟随符号链接与 junction，Windows 下还原真实大小写、展开 8.3 短名。**要求路径存在**。

```bash
pathx resolve ./current          # → D:\Project\current 的物理真实路径
pathx resolve C:\PROGRA~1        # → C:\Program Files
```

- 路径不存在 → 退出码 **4**；无权限访问 → **5**

#### `convert <path> --to <windows|unix|wsl>` — 格式转换

纯词法的路径风格转换。

```bash
pathx convert "C:\Users\User\Project" --to unix    # → C:/Users/User/Project
pathx convert "C:\Users\User\Project" --to wsl     # → /mnt/c/Users/User/Project
pathx convert "/mnt/d/data" --to windows           # → D:\data
```

| 目标 | 规则 |
|------|------|
| `windows` | 分隔符 `\`；`/mnt/<x>/...` 还原为 `<X>:\...` |
| `unix` | 分隔符 `/`；盘符保留（`C:/...`） |
| `wsl` | `<X>:\...` → `/mnt/<x>/...`（盘符转小写） |

- 无法转换的组合（如 UNC → wsl、无盘符相对路径 → wsl）→ `error.code="unsupported_conversion"`，退出码 **3**

#### `uri <path>` / `uri --decode <uri>` — file URI 互转

```bash
pathx uri "D:\测试文件\a b.txt"    # → file:///D:/%E6%B5%8B%E8%AF%95%E6%96%87%E4%BB%B6/a%20b.txt
pathx uri --decode "file:///D:/a%20b.txt"   # → D:\a b.txt
```

- 相对路径先绝对化（基于 cwd）再转 URI
- UNC：`\\server\share\x` ↔ `file://server/share/x`
- `--decode` 输入非 `file:` scheme → `error.code="not_file_uri"`，退出码 **3**

#### `quote <path> [--shell <powershell|cmd|bash>]` — shell 引用

输出可安全粘贴到目标 shell 的引用/转义形式。

```bash
pathx quote "D:\Program Files\App" --shell powershell   # → 'D:\Program Files\App'
pathx quote "/tmp/a b's file" --shell bash              # → '/tmp/a b'\''s file'
```

- `--shell` 默认值：Windows → `powershell`，其他平台 → `bash`
- 无需引用的路径原样输出

#### v0.2+ 候选清单（候选，未定稿）

以下候选来自同类工具对标调研（realpath / cygpath / wslpath / PowerShell / Python pathlib / Node.js path / Go filepath），仅记录意向，实现前必须在本文档升格为正式设计：

| 候选 | 来源工具 | 一句话理由 |
|------|----------|-----------|
| `isabs <path>` 子命令 | PowerShell `Split-Path -IsAbsolute` / Node.js `path.isAbsolute` | 布尔判定路径绝对性，退出码 0/1 表达，脚本组合的最小原语 |
| `same --ci` | PowerShell / cygpath | 强制忽略大小写比较，覆盖 Windows 等大小写不敏感场景（默认词法模式仅按平台规则） |
| `resolve -L/--logical` 与 `-P/--physical` | GNU realpath | 控制 `..` 折叠与符号链接解析的先后顺序，消除符号链接下 `..` 的语义歧义 |
| `quote --raw` | Bash `printf %q` 类转义惯例 | 仅转义特殊字符、不加外层引号，便于脚本模板嵌入 |
| `convert --preserve-case` | cygpath `-m` 等混合模式 | 转换时保留盘符原大小写（现行 wsl 规则强制小写），适配非默认挂载配置 |

### 2.4 stdin 批处理（v0.1 起支持）

所有接受单个 `<path>` 参数的子命令（normalize / absolute / split / resolve / convert / uri / quote）支持 `-` 从 stdin 逐行读入：

```bash
Get-ChildItem -Name | pathx normalize -
cat paths.txt | pathx convert - --to wsl --json    # 每行一个 JSON 对象（JSONL）
```

- 人类轨：逐行输出结果；某行失败时错误写 stderr，继续处理后续行
- 机器轨：JSONL，每行一个完整 result 对象（含 `input` 字段用于对应输入行），不带外层 envelope
- 最终退出码 = 所有行中出现过的**最大**退出码（全部成功为 0）

## 3. 退出码表

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 含 `same` 判定为"相同" |
| 1 | 结果为否 | `same` 不同；`relative` 跨根无相对路径 |
| 2 | 用法错误 | 未知子命令、缺少必需参数、非法 flag |
| 3 | 输入无效 | 路径含非法字符、不支持的转换组合、非 file URI |
| 4 | 资源不存在 | `resolve` / `same --physical` 的路径不存在（v0.2+） |
| 5 | 权限不足 | `resolve` 遇到无权访问的中间目录（v0.2+） |
| 124 | 超时 | （预留，无长耗时操作） |

10-63 自定义段：**暂无占用**。v0.1 实际可能出现的退出码仅 0 / 1 / 2 / 3。

## 4. JSON 输出

### 4.1 Envelope（单路径调用）

```json
{
  "tool": "pathx",
  "version": "0.1.0",
  "command": "normalize",
  "ok": true,
  "result": { "input": "./src/../src/main.cpp", "normalized": "src/main.cpp" },
  "error": null
}
```

出错时：

```json
{
  "tool": "pathx",
  "version": "0.1.0",
  "command": "relative",
  "ok": false,
  "result": null,
  "error": { "code": "no_relative_path", "message": "no relative path exists between roots 'C:\\' and 'D:\\'" }
}
```

### 4.2 各子命令 result schema

| 子命令 | result 字段 |
|--------|-------------|
| `normalize` | `input`, `normalized` |
| `absolute` | `input`, `base`, `absolute` |
| `relative` | `from`, `to`, `relative` |
| `split` | `input`, `kind`, `root`, `dir`, `components[]`, `file_name`, `stem`, `extension`, `extensions[]`（不适用的字段为 `null`；`file_name` 存在但无扩展名时 `extensions` 为 `[]`，切分规则见 §2.2 split） |
| `same` | `a`, `b`, `mode`("lexical"\|"physical"), `same`(bool), `resolved_a`, `resolved_b` |
| `resolve` | `input`, `resolved`, `is_symlink`(bool) |
| `convert` | `input`, `to`, `converted` |
| `uri` | `input`, `uri`（encode）/ `input`, `path`（decode） |
| `quote` | `input`, `shell`, `quoted` |

### 4.3 错误码（error.code）

`no_relative_path` · `unsupported_conversion` · `not_file_uri` · `invalid_path` · `not_found` · `permission_denied`

## 5. 平台与编码规则

- Windows 路径解析支持：盘符（`C:\`）、UNC（`\\server\share`）、长路径前缀（`\\?\`，输出时保留）、正反斜杠混用输入
- 所有输入按 UTF-8 处理；输出 URI 时按 RFC 8089 + RFC 3986 百分号编码
- 词法子命令在任何平台上都能处理任何风格的路径（在 Linux 上也能 normalize Windows 路径），解释规则可用全局 `--as` 强制（§2.1）；仅 `resolve`、`same --physical`、`absolute`/`uri` 的 cwd 依赖受当前平台约束

## 6. 非目标

- ❌ 不做 glob / 通配符展开（`*`、`?` 视为普通字符）
- ❌ 不做环境变量展开（`%VAR%`、`$VAR`、`~` 均视为字面量）
- ❌ 不做文件内容与元数据操作（大小、时间戳、哈希——那是 sizex / hashx 的领域）
- ❌ 不做批量重命名或任何写文件系统的操作
- ❌ 除 `resolve` 与 `same --physical` 外，不验证路径存在性
- ❌ 不处理 `file:` 之外的 URI scheme
- ❌ 不做 shell 补全脚本以外的 shell 深度集成

## 7. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Pathx/`（项目结构；测试在 `xutils-dotnet/tests/Pathx.Tests/`，公共库 `shared/XUtils.Cli/` 待第三个工具完成后才提取）
- 依赖预期：`System.CommandLine`（命令解析）、`System.Text.Json`（JSON 轨）；人类轨着色可选 `Spectre.Console`；**词法核心零额外依赖**——不直接依赖 `Path`/`Path.GetFullPath` 的平台相关行为，自建解析以保证任意平台处理任意风格路径
- 词法核心纯函数化（`static` 纯方法，`string -> Result`），与 I/O、cwd、平台检测完全隔离，便于在任意平台单测全部路径风格
- 命令级测试：xUnit，人类轨与 `--json` 轨双覆盖；当前实践为手写 golden 字符串断言（`Verify` snapshot 为推荐形态之一，两者均满足 conventions §6 双轨契约要求）；`--help` 中每条示例均有对应测试
- 必测跨平台用例：正反斜杠混用、UNC、`\\?\` 前缀、Unicode（中文/空格/引号）路径、前导 `..`、根之上的 `..`、盘符大小写
- 发布：Native AOT 单文件（`PublishAot`，win-x64 优先，见 §9），符合"非重装化"单文件目标

## 8. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 解析 | 2.0.10 | ConsoleAppFramework（暂无必要） | 官方库、自动帮助；Microsoft Learn 确认 trim-friendly / AOT-capable | ✅ |
| System.Text.Json | JSON 轨 | 内置（源生成模式） | — | 内置零外部依赖；AOT 下强制 `JsonSerializerContext` 源生成 | ✅ |
| Verify | 命令级 snapshot 测试 | 测试阶段选定 | 手写 golden files | conventions §6 要求；仅测试依赖，不入发布物 | N/A |
| Spectre.Console | 人类轨着色 | **v0.1 不引入** | ANSI 转义自实现 | normalize 系列无着色需求，需要时 ANSI 转义自实现即可 | ⚠️ 需验证 |

## 9. AOT 发布配置

csproj 采用 [conventions.md §9.2](../conventions.md) 标准模板（`PublishAot` + `InvariantGlobalization` + `StripSymbols`）。因 AOT 不支持交叉编译，三个 RID 各在对应平台编译（CI 矩阵见 conventions §11）：

```bash
# Windows
dotnet publish src/Pathx -c Release -r win-x64
# Linux
dotnet publish src/Pathx -c Release -r linux-x64
# macOS (Apple Silicon)
dotnet publish src/Pathx -c Release -r osx-arm64
```

| RID | 产物命名 |
|-----|----------|
| `win-x64` | `pathx.exe` |
| `linux-x64` / `osx-arm64` | `pathx` |

体积与冷启动预算见 conventions §9.3（初估，首次 AOT 发布后用实测校准）。

## 10. 原型重审结论（已完成）

原型重审已完成，v0.1 已按本文档实现并落地于 `xutils-dotnet/src/Pathx/`：

### 已完成项

- v0.1 四子命令全量：`normalize` / `absolute` / `relative` / `split`（含 stdin 批处理与双轨输出，§2.2/§2.4）
- `PathLexical.cs` 词法核心：纯函数、零反射，支持盘符 / UNC / `\\?\` 前缀 / Unix / 相对路径与全局 `--as`（§2.1/§5）
- `JsonOut.cs` 已改为 `JsonSerializerContext` 源生成序列化（conventions §9.1，AOT 兼容）
- `-V/--version` 输出 `pathx 0.1.0`；`--help` 含真实示例与退出码表（conventions §1.2/§1.3/§2）
- 命令级 xUnit 测试：人类轨与 `--json` 轨双覆盖，`--help` 每条示例均有对应测试（手写 golden 字符串断言，见 §7）
- `Pathx.csproj` 已含 AOT 发布配置（本文档 §9；`PublishAot`/`StripSymbols` 限 publish 阶段生效）

### 剩余项（归入 v0.2+）

- `same` / `resolve` / `convert` / `uri` / `quote` 五个扩展子命令（§2.3）
- v0.2+ 候选清单的升格评审（§2.3 末尾）

> 仓库实现已对齐本文档 v0.1；后续任何命令面 / 退出码 / JSON schema 变更须同步更新本设计文档。
