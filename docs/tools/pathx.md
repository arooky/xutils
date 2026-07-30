# pathx — 路径解释与转换工具

> 状态：设计定稿 · 技术栈：C#/.NET（dotnet 线首个工具）· 版本目标：0.2.0 · 修订：2026-07-30
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 第一版仅 normalize / absolute / relative / split，其余为后续扩展
> 变更记录：2026-07-30 依同类工具对标调研（realpath / cygpath / wslpath / PowerShell / Python pathlib / Node.js path / Go filepath）新增 split `extensions[]`（§2.2）、全局选项 `--as`（§2.1）、v0.2+ 候选清单（§2.3）
> 变更记录：2026-07-30 **v0.2 定稿**——§2.3 六子命令（same / resolve / convert / uri / quote / isabs）由概述升格为定稿规格；候选清单五项全部裁决（均纳入，仅 `quote --raw` 的 cmd 组合部分否决）；§2.4 / §3 / §4 相应扩展；v0.1 已定稿契约无任何变更
> 变更记录：2026-07-30 **v0.2 评审修复**——quote 元字符集扩大（powershell 补 `|` `<` `>` `*` `?`，cmd 补 `!`）；`--raw`（bash/powershell）含换行/回车改判 `unquotable`；auto 探测措辞由“尾部匹配”改为“整体匹配已知清单”（§2.3/§4.3）

## 1. 一句话定位

对路径字符串做**纯词法**的解释、比较与转换（规范化、绝对化、相对化、拆分、绝对性判定、同一性比较、格式转换、URI、shell 引用），默认不触碰文件系统；仅 `resolve` 与 `same --physical` 例外。

## 2. 命令面

```
pathx <subcommand> [args] [flags]
```

### 2.0 版本分期

| 阶段 | 子命令 | 说明 |
|------|--------|------|
| **v0.1（已发布）** | `normalize` `absolute` `relative` `split` | 纯词法四命令 + stdin 批处理 + `--json`；已实现、测试并以 `pathx-v0.1.0` 发布（§10） |
| **v0.2（已实现）** | `same` `resolve` `convert` `uri` `quote` `isabs` | "后续扩展"五命令 + 候选清单升格的 `isabs`；§2.3 为定稿规格，v0.2 已按本文档实现，落地于 `xutils-dotnet/src/Pathx/` |

v0.2+ 候选清单五项已全部裁决完毕，去向见 §2.3 末尾《候选清单定稿去向》；v0.3+ 新候选另行开列。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4） |
| `-q, --quiet` | 只输出结果本身 |
| `-v, --verbose` | 详细模式（如显示词法处理步骤） |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `--as <auto\|windows\|unix>` | 平台风格选择：输入解释规则 + 输出分隔符风格，默认 `auto`（见下；各子命令适用性见 §2.3 全局决策矩阵） |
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
- v0.1 的 `normalize` / `absolute` / `relative` / `split` 四个词法子命令接受 `--as`；v0.2 各子命令的适用性已定稿于 §2.3《stdin 批处理与 `--as` 适用矩阵》：`isabs` 与 `same`（词法模式）支持，`resolve` / `convert` / `uri` / `quote` 及 `same --physical` 不支持（显式传入 → 退出码 **2**）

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

### 2.3 子命令（v0.2 定稿）

v0.2 六命令按是否触碰文件系统显式分为两组（§1 定位的例外清单）：

| 分组 | 命令 | 说明 |
|------|------|------|
| **纯词法**（不触碰文件系统） | `isabs`、`same`（默认词法模式）、`convert`、`uri`、`quote` | 不检查存在性；任意平台处理任意风格路径（`same` 词法绝对化与 `uri` encode 的 cwd 依赖除外） |
| **触碰文件系统** | `resolve`、`same --physical` | 要求路径存在；可能产生退出码 **4**（not_found）/ **5**（permission_denied） |

#### `isabs <path>` — 绝对性判定

判定路径是否为绝对（带根）路径。纯词法，不检查存在性。候选清单升格项（来源：PowerShell `Split-Path -IsAbsolute` / Node.js `path.isAbsolute`）。

签名：`pathx isabs <path> [--as <auto|windows|unix>] [全局 flag]`

选项：无专属选项；接受全局 `--as`（决定输入解释规则，如 `--as unix` 下 `C:\a` 是单一相对组件 → false）。

判定规则（与 v0.1 词法核心的根拆分完全一致，即与 `split` 的 `root != null` 等价）：

- 盘符（`C:\x`、`C:/x`）、UNC（`\\server\share`）、`\\?\` 前缀、`/` 开头 → 绝对
- **盘符相对形式 `C:foo` 判为绝对**：v0.1 词法核心既定行为将 `C:` 解释为根 `C:\`（不建模每盘符独立 cwd），isabs 与其保持一致；此处**有意区别于** Node.js `path.win32.isAbsolute("C:foo") === false`，差异已在本条显式记录
- 单前导分隔符（`\foo`）在联合解析下拆出根 → 绝对（`kind=unix`）
- 空路径 → `error.code="invalid_path"`，退出码 **3**（与 v0.1 各命令的空路径语义一致）

退出码：**0 = 绝对，1 = 相对**（检查类命令用退出码表达结果，conventions §2）。退出码 1 时 `ok=true`、`error=null`——"相对"是合法判定结果而非错误（与 `same` 同规则）。

人类轨：输出 `true` 或 `false` 单词一行。JSON 轨 result：

```json
{ "input": "C:\\proj\\a", "absolute": true, "kind": "windows" }
```

result schema：

| 字段 | 类型 | 说明 |
|------|------|------|
| `input` | string | 原始输入 |
| `absolute` | bool | 是否绝对 |
| `kind` | string | 同 `split` 的 `kind`：`windows` / `unc` / `unix` / `relative`（相对路径时为 `relative`，不为 null） |

stdin 批处理：支持 `-`（单 `<path>` 参数）；批处理下退出码仍取所有行最大值（false 行贡献 1，§2.4）。

```bash
pathx isabs "C:\proj\a"          # → true（退出码 0）
pathx isabs "../x" && echo yes   # → false（退出码 1，yes 不打印）
```

边界用例：`C:foo` → true/windows；`\foo` → true/unix；`C:\a` `--as unix` → false/relative；`//server/share` → true/unc；`\\?\C:\x` → true/windows；空字符串 → 退出码 3；`-` 在 `<path>` 位置 → 触发 stdin 批处理（与其他单路径命令一致，§2.4）。

#### `same <a> <b> [--physical] [--ci]` — 同一性判断

判断两个路径是否指向同一位置。

签名：`pathx same <a> <b> [--physical] [--ci] [--as <auto|windows|unix>] [全局 flag]`

| 选项 | 说明 |
|------|------|
| `--physical` | 物理模式：触碰文件系统，比较真实身份（见下） |
| `--ci` | 强制忽略大小写比较（仅词法模式有效；与 `--physical` 同时传入 → 退出码 **2**，物理模式比较的是文件身份而非字符串，大小写选项无意义） |
| `--as` | 仅词法模式接受（决定两输入的解释规则，`auto` 按 `<a>`、再 `<b>` 的顺序判定风格，与 v0.1 `relative` 的 `<from>`/`<to>` 规则同构）；与 `--physical` 同时传入 → 退出码 **2** |

**词法模式（默认，纯词法）**：两路径各自绝对化（基于 cwd，规则同 `absolute`）+ 规范化后逐组件比较；不要求路径存在。

- 大小写策略**与 v0.1 `relative` 完全一致**（同一比较原语）：Windows 风格根（盘符 / UNC / `\\?\` 前缀）→ 根与组件均按 OrdinalIgnoreCase；Unix 根 → Ordinal（大小写敏感）；`--ci` 强制全部 OrdinalIgnoreCase（覆盖 Unix 根场景，如 macOS 默认大小写不敏感卷）
- 两路径分属不同风格根（如 `C:\x` vs `/x`）→ 合法判定，结果"不同"（退出码 1），不报错；分隔符风格差异（`C:/x` vs `C:\x`）不影响同一性
- 空路径（任一参数）→ `invalid_path`，退出码 **3**

**物理模式（`--physical`，触碰文件系统）**：两路径各自按 `resolve` 的 `-P` 语义解析（跟随符号链接/junction、还原真实大小写、展开 8.3 短名）后比较**文件真实身份**：Windows 下比较 volume serial + FileID（`GetFileInformationByHandle`），POSIX 下比较 `st_dev` + `st_ino`；身份相同即"相同"，硬链接指向同一 inode 也判相同。无法取得身份信息的文件系统回退为比较两侧解析后路径字符串（按平台默认大小写规则）。

- 任一路径不存在 → `error.code="not_found"`，退出码 **4**（message 指明哪个路径）；无权访问 → `permission_denied`，退出码 **5**

退出码：**0 = 相同，1 = 不同**（脚本可直接 `pathx same a b && ...`）；退出码 1 时 `ok=true`、`error=null`。

人类轨：输出 `same` 或 `different` 单词一行。JSON 轨 result（同一数据模型）：

```json
{
  "a": "./config.json",
  "b": "./src/../config.json",
  "mode": "lexical",
  "ignore_case": true,
  "same": true,
  "resolved_a": "D:/proj/config.json",
  "resolved_b": "D:/proj/config.json"
}
```

result schema：

| 字段 | 类型 | 说明 |
|------|------|------|
| `a` / `b` | string | 原始输入 |
| `mode` | string | `"lexical"` \| `"physical"` |
| `ignore_case` | bool \| null | 本次比较实际生效的大小写策略（词法模式：`--ci` 或 Windows 风格根默认为 true；物理模式按身份比较，固定为 `null`） |
| `same` | bool | 判定结果 |
| `resolved_a` / `resolved_b` | string | 参与比较的两侧形态：词法模式为绝对化+规范化结果；物理模式为物理解析后路径 |

stdin 批处理：**不支持**（双路径参数，理由见 §2.3 末《stdin 批处理与 `--as` 适用矩阵》）。

```bash
pathx same ./config.json ./src/../config.json        # 词法模式 → same（退出码 0）
pathx same D:\proj\link D:\real\dir --physical       # 物理模式：比较文件真实身份
pathx same /tmp/A /tmp/a --ci                        # 强制忽略大小写 → same
```

边界用例：`C:\X` vs `c:\x`（词法，默认）→ same；`/A` vs `/a`（词法，默认）→ different，加 `--ci` → same；相对 vs 绝对（同位置）→ same；跨盘符 → different（非错误）；硬链接两名（`--physical`）→ same；符号链接与目标（词法）→ different、（`--physical`）→ same；`--physical --ci` → 退出码 2；一侧不存在（`--physical`）→ 退出码 4。

#### `resolve <path> [-P | -L]` — 物理解析

返回规范物理路径：跟随符号链接与 junction，Windows 下还原真实大小写、展开 8.3 短名。**触碰文件系统，要求路径存在**。

签名：`pathx resolve <path> [-P|--physical] [-L|--logical] [全局 flag]`

| 选项 | 说明 |
|------|------|
| `-P, --physical`（默认） | 物理顺序：**先逐组件解析符号链接，后折叠 `..`**——`..` 作用于链接目标的父目录（语义对齐 GNU `realpath` 默认行为） |
| `-L, --logical` | 逻辑顺序：**先词法折叠 `..`，后对结果整体解析符号链接**——`..` 作用于链接本身所在目录（语义对齐 GNU `realpath -L`） |

- `-P` 与 `-L` 同时传入 → 退出码 **2**（互斥，不采纳 GNU "后者覆盖前者"——显式报错比静默覆盖更符合本工具集"用法错误即 2"的一贯风格，差异已在本条显式记录）
- 两种顺序下最终结果均为完全解析的物理路径（无符号链接残留）；差异仅在 `..` 的归属：`/a/link/..`（link → `/x/y`）在 `-P` 下为 `/x`，在 `-L` 下为 `/a`（再对 `/a` 解析链接）
- 相对路径先基于 cwd 绝对化再解析；输出一律为当前平台本机风格的绝对路径（Windows 下 `\`、保留盘符真实大小写；POSIX 下 `/`），**不接受 `--as`**（物理路径属于当前平台，风格转换是 `convert` 的职责）
- 输入带 `\\?\` 前缀时输出保留前缀；输入不带时输出不添加
- 错误映射：路径（含任意中间组件）不存在 → `not_found`，退出码 **4**；中间目录无权访问 → `permission_denied`，退出码 **5**；符号链接循环（如 a→b→a）→ `symlink_loop`，退出码 **3**（输入形式合法但内容无法处理）；空路径 → `invalid_path`，退出码 **3**

人类轨：输出解析后路径单行。JSON 轨 result：

```json
{ "input": "./current", "resolved": "D:\\Project\\releases\\v2", "mode": "physical", "is_symlink": true }
```

result schema：

| 字段 | 类型 | 说明 |
|------|------|------|
| `input` | string | 原始输入 |
| `resolved` | string | 解析后的物理绝对路径 |
| `mode` | string | `"physical"` \| `"logical"` |
| `is_symlink` | bool | **输入路径本身**（末端组件，绝对化后、解析前）是否为符号链接/junction；中间组件含链接不影响此字段 |

stdin 批处理：支持 `-`（单 `<path>` 参数）；某行不存在/无权限时错误写 stderr 继续处理，最终退出码取最大值（§2.4）。

```bash
pathx resolve ./current          # → D:\Project\releases\v2（跟随符号链接）
pathx resolve C:\PROGRA~1        # → C:\Program Files（8.3 短名展开 + 真实大小写）
```

边界用例：`c:\windows` → `C:\Windows`（大小写还原，含盘符）；`link/..` 在 `-P`/`-L` 下结果不同（见上）；链接循环 → 退出码 3；目标不存在的悬空链接 → 退出码 4（全链路含最终目标必须存在，即对齐 GNU realpath `-e` 的严格语义而非其默认的"末端组件可不存在"，差异已在本条显式记录）；根路径 `C:\` → 原样（退出码 0）；`--as windows` 显式传入 → 退出码 2。

#### `convert <path> --to <windows|unix|wsl> [--preserve-case]` — 格式转换

纯词法的路径风格转换。输入按联合解析规则解释（同 `--as auto` 的输入规则；不接受 `--as`，因为目标风格由 `--to` 完全决定，再叠加输入解释开关只会制造歧义）。转换前先做词法规范化（同 `normalize`）。

签名：`pathx convert <path> --to <windows|unix|wsl> [--preserve-case] [全局 flag]`

| 选项 | 说明 |
|------|------|
| `--to <windows\|unix\|wsl>` | 必需；目标风格。缺失或非法取值 → 退出码 **2** |
| `--preserve-case` | 保留盘符原大小写：`--to wsl` 不将盘符转小写（`D:\x` → `/mnt/D/x`，适配非默认挂载配置）；`--to windows` 不将 `/mnt/<x>` 的盘符转大写（`/mnt/d/x` → `d:\x`）；对 `--to unix` 无效果（盘符本就原样保留，静默允许不报错） |

转换规则表（定稿；未列出的组合均为"原样保留结构 + 仅换分隔符"）：

| 输入结构 | `--to windows` | `--to unix` | `--to wsl` |
|-----------|----------------|-------------|------------|
| 盘符 `C:\x` / `C:/x` | `C:\x` | `C:/x`（盘符保留，大小写不变） | `/mnt/c/x`（盘符转小写，除非 `--preserve-case`） |
| WSL 挂载 `/mnt/<x>/...`（`<x>` 为单个 ASCII 字母，大小写均识别） | `<X>:\...`（盘符转大写，除非 `--preserve-case`） | `/mnt/<x>/...`（原样） | `/mnt/<x>/...`（原样，视为已是 wsl 风格） |
| `/mnt` 或 `/mnt/`（无盘符组件）/ `/mnt/xy`（非单字母） | 普通 Unix 路径，非挂载点 → `unsupported_conversion`（见下） | 原样 | 原样 |
| UNC `\\server\share\x` | `\\server\share\x` | `//server/share/x` | `unsupported_conversion`（WSL 对 UNC 无稳定 `/mnt` 映射；wslpath 依赖实际挂载表，超出纯词法职责） |
| `\\?\C:\x` / `\\?\UNC\...` | 保留前缀原样输出 | `unsupported_conversion`（`\\?\` 语法仅 Windows 有意义） | `unsupported_conversion` |
| Unix 绝对 `/a/b`（非 `/mnt/<x>`） | `unsupported_conversion`（无盘符可还原） | 原样 | 原样（WSL 内部绝对路径本就合法） |
| 相对路径 `a\b` / `a/b` | `a\b`（仅换分隔符） | `a/b`（仅换分隔符） | `a/b`（仅换分隔符；相对路径与挂载点无关，**不报错**——修正早期概述中"无盘符相对路径 → wsl 报错"的设想，对齐 `wslpath` 对相对路径的实际行为） |

- 不可转换组合 → `error.code="unsupported_conversion"`，退出码 **3**；空路径 → `invalid_path`，退出码 **3**
- 输出分隔符：`windows` → `\`；`unix` / `wsl` → `/`；与输入分隔符无关

人类轨：输出转换后路径单行。JSON 轨 result：

```json
{ "input": "C:\\Users\\User\\Project", "to": "wsl", "converted": "/mnt/c/Users/User/Project" }
```

result schema：

| 字段 | 类型 | 说明 |
|------|------|------|
| `input` | string | 原始输入 |
| `to` | string | 目标风格：`windows` / `unix` / `wsl` |
| `converted` | string | 转换结果 |

stdin 批处理：支持 `-`（单 `<path>` 参数）；不可转换行错误写 stderr 继续处理（§2.4）。

```bash
pathx convert "C:\Users\User\Project" --to wsl     # → /mnt/c/Users/User/Project
pathx convert "/mnt/d/data" --to windows           # → D:\data
pathx convert "D:\x" --to wsl --preserve-case      # → /mnt/D/x
```

边界用例：`/mnt/c` 无尾部组件 → `C:\`；`/mnt/C/x` → `C:\x`（挂载盘符大写也识别）；`C:` 裸盘符 → wsl 为 `/mnt/c`；`C:\a\..\b` → 先规范化再转换 → `/mnt/c/b`；UNC → wsl → 退出码 3；`\\?\C:\x` → unix → 退出码 3；`--to` 缺失 → 退出码 2；`--as` 显式传入 → 退出码 2。

#### `uri <path>` / `uri --decode <uri>` — file URI 互转

file:// URI 互转（RFC 8089 + RFC 3986）。纯词法（encode 方向的相对路径绝对化需要 cwd，但不验证存在性）。

签名：`pathx uri <path-or-uri> [--decode] [全局 flag]`

| 选项 | 说明 |
|------|------|
| `--decode` | 反向：file URI → 路径。缺省为正向（路径 → URI） |

**方向选择定稿：显式 `--decode`，不做自动检测**。理由：`file:` 开头的字符串在词法上也是合法的相对路径（如目录名就叫 `file:`），自动检测会产生静默歧义；显式选项使两个方向的输入域各自封闭、可预测，且与脚本中"方向已知"的实际使用场景匹配。

**正向（encode）规则**：

- 相对路径先基于 cwd 绝对化（同 `absolute`）再转 URI；转换前先词法规范化
- 盘符：`D:\x` → `file:///D:/x`（盘符大小写保留，冒号不编码，RFC 8089 习惯形式）
- UNC：`\\server\share\x` → `file://server/share/x`（server 进入 authority 位）；`\\?\UNC\server\share\x` 同此；`\\?\C:\x` 去前缀后同盘符规则
- Unix 绝对：`/a/b` → `file:///a/b`
- 百分号编码（RFC 3986）：非保留字符（ALPHA / DIGIT / `-._~`）与路径分隔 `/` 之外的字符全部编码；非 ASCII 先 UTF-8 字节化再逐字节编码（`测` → `%E6%B5%8B`）；空格 → `%20`（不用 `+`）；十六进制大写（`%2F` 而非 `%2f`）

**反向（decode）规则**：

- 仅接受 `file:` scheme（大小写不敏感）；其他 scheme 或无 scheme → `error.code="not_file_uri"`，退出码 **3**
- authority 为空或 `localhost` → 本机路径；其他 authority → UNC `\\<host>\<share>\...`
- `file:///D:/x`（及 `file:///d|/x` 的古体竖线形式）→ 盘符路径；输出分隔符：盘符/UNC → `\`，其余 → `/`
- 非法百分号序列（`%ZZ`、截断的 `%E6`）或解码后含 NUL → `error.code="invalid_uri"`，退出码 **3**；含 query/fragment（`?`/`#` 部分）→ `invalid_uri`（file URI 不应携带，静默丢弃会隐蔽丢信息）

人类轨：输出 URI 或路径单行。JSON 轨 result（两方向共用同一 schema，不适用字段为 null）：

```json
{ "input": "D:\\测试\\a b.txt", "direction": "encode", "uri": "file:///D:/%E6%B5%8B%E8%AF%95/a%20b.txt", "path": null }
```

result schema：

| 字段 | 类型 | 说明 |
|------|------|------|
| `input` | string | 原始输入（路径或 URI） |
| `direction` | string | `"encode"` \| `"decode"` |
| `uri` | string \| null | encode 方向的结果；decode 方向为 null |
| `path` | string \| null | decode 方向的结果；encode 方向为 null |

> 注：v0.1 早期概述中 schema 为"encode/decode 各两字段"，定稿改为四字段统一 schema（不适用为 null），与 split 的 null 语义一致，便于消费方固定解析。

stdin 批处理：支持 `-`（单 `<path-or-uri>` 参数；`--decode` 下每行是一个 URI）。

```bash
pathx uri "D:\测试文件\a b.txt"             # → file:///D:/%E6%B5%8B%E8%AF%95%E6%96%87%E4%BB%B6/a%20b.txt
pathx uri --decode "file:///D:/a%20b.txt"    # → D:\a b.txt
```

边界用例：`\\server\share\x` → `file://server/share/x`，反向还原；`file://localhost/D:/x` → `D:\x`；`file:/D:/x`（单斜杠形式，RFC 8089 合法）→ `D:\x`；`http://x` → 退出码 3（not_file_uri）；`file:///a%ZZb` → 退出码 3（invalid_uri）；相对路径 encode → 先绝对化；空输入 → 退出码 3（invalid_path）；`--as` 显式传入 → 退出码 2。

#### `quote <path> [--shell <auto|bash|powershell|cmd>] [--raw]` — shell 引用

输出可安全粘贴到目标 shell 的引用/转义形式。纯词法，不验证路径存在性，不修改路径内容（不规范化、不换分隔符）。

签名：`pathx quote <path> [--shell <auto|bash|powershell|cmd>] [--raw] [全局 flag]`

| 选项 | 说明 |
|------|------|
| `--shell <auto\|bash\|powershell\|cmd>` | 目标 shell，默认 `auto`（探测规则见下）；非法取值 → 退出码 **2** |
| `--raw` | 仅转义特殊字符、不加外层引号（bash/powershell 有效；`--shell cmd` 下不支持 → 退出码 **2**，见转义规则表备注） |

**`auto` 探测顺序（定稿）**：不探测父进程（AOT 下跨平台父进程链探测成本高、不可靠，且管道/脚本中父进程常非目标 shell），改用低成本环境线索，按以下顺序取首个命中项：

1. 环境变量 `PSModulePath` 存在且非空（PowerShell 会设置，含被 PowerShell 启动的子进程）且当前平台为 Windows → `powershell`
2. 环境变量 `SHELL` 非空（POSIX 惯例，登录 shell）→ 按其文件名**整体匹配已知 POSIX shell 清单**（`bash`/`zsh`/`sh`/`dash`）→ `bash`（zsh/sh 的单引号规则与 bash 兼容）；其他值不匹配则继续下一条。采用整体匹配而非尾部匹配是安全考量：避免 fish 等以 `sh` 结尾但转义规则不同的 shell 被误判为 bash，产生不安全的引用形式
3. 回退：Windows → `powershell`，其他平台 → `bash`（与早期概述的默认值一致）

探测结果写入 result 的 `shell` 字段（双轨可见，可预测性优先）；`-v` 时探测依据写 stderr。

**转义规则表（定稿）**：

| shell | 默认（加引号） | `--raw`（仅转义） |
|-------|----------------|--------------------|
| `bash` | 单引号包裹；内嵌 `'` → `'\''`（POSIX 惯例） | 对 `\` `'` `"` \` `$` 空格及其他非 `[A-Za-z0-9_./:=@%+-]` 字符逐个前置 `\`（对齐 `printf %q` 惯例）；含换行/回车 → `unquotable`（见下） |
| `powershell` | 单引号包裹；内嵌 `'` → `''`（单引号双写） | 对 PowerShell 元字符（空格 `'` `"` \` `$` `(` `)` `{` `}` `;` `,` `@` `&` `#` `[` `]` `|` `<` `>` `*` `?`）逐个前置 \`（反引号转义）；含换行/回车 → `unquotable`（见下） |
| `cmd` | 双引号包裹；内嵌 `"` → `""`；`%` → `%%`（防变量展开） | **不支持**（退出码 2）：cmd 无通用逐字符转义机制（`^` 仅在非引号上下文生效且规则随解析阶段变化），提供伪"raw"形式会产生安全隐患，显式拒绝优于静默错误 |
| `auto` | 探测后按上表对应 shell 处理 | 同左；探测结果为 cmd 时 `--raw` → 退出码 2 |

- **无需引用的路径原样输出**：字符串非空且不含对应 shell 需转义/引用的任何字符（bash/powershell 按各自 `--raw` 转义集判定；cmd 按空格 `"` `%` `&` `|` `<` `>` `^` `!` 判定，`!` 防 cmd /V:ON delayed expansion 下 `!VAR!` 被展开）；`--raw` 下同理
- 空路径：输出对应 shell 的空引号（bash/powershell `''`、cmd `""`）——空字符串是合法可引用值，**不报错**（与其他命令的空路径语义差异已在本条显式记录：quote 的输入域是"任意待引用字符串"而非"路径结构"）；`--raw` 下空输入输出空行
- 路径含换行符：bash 单引号可安全包裹；powershell 单引号同样安全；cmd 无法安全表达 → `error.code="unquotable"`，退出码 **3**；`--raw` 下 bash/powershell 同样无法安全表达换行/回车（`\` 与反引号前置换行分别是 bash 与 PowerShell 的续行符，换行会被吞掉）→ 同为 `unquotable`，退出码 **3**

人类轨：输出引用后字符串单行。JSON 轨 result：

```json
{ "input": "D:\\Program Files\\App", "shell": "powershell", "raw": false, "quoted": "'D:\\Program Files\\App'" }
```

result schema：

| 字段 | 类型 | 说明 |
|------|------|------|
| `input` | string | 原始输入 |
| `shell` | string | 实际生效的 shell（`auto` 探测后的结果：`bash` / `powershell` / `cmd`，不会是 `auto`） |
| `raw` | bool | 是否 `--raw` 模式 |
| `quoted` | string | 引用/转义结果 |

stdin 批处理：支持 `-`（单 `<path>` 参数）；逐行引用，便于管道拼接命令。

```bash
pathx quote "D:\Program Files\App" --shell powershell   # → 'D:\Program Files\App'
pathx quote "/tmp/a b's file" --shell bash              # → '/tmp/a b'\''s file'
pathx quote "a b" --shell bash --raw                    # → a\ b
```

边界用例：无特殊字符 `/tmp/plain` → 原样；内嵌单引号（各 shell 见规则表）；powershell 下 `|` `<` `>` `*` `?` 触发引用（如 `C:\logs\error.txt|Get-Process` → `'C:\logs\error.txt|Get-Process'`，防管道/重定向/通配符注入）；cmd 下 `%PATH%` → `"%%PATH%%"`；cmd 下 `!PATH!` → `"!PATH!"`（`!` 触发引用，防 delayed expansion）；`--shell cmd --raw` → 退出码 2；含换行符 + cmd → 退出码 3；含换行符 + `--raw`（bash/powershell）→ 退出码 3；空字符串 → `''`；Unicode（中文/emoji）不转义不编码，仅按引号规则包裹；`--as` 显式传入 → 退出码 2。

#### stdin 批处理与 `--as` 适用矩阵（v0.2 全局决策）

| 命令 | stdin `-` 批处理 | `--as` | 分组 |
|------|------------------|--------|------|
| `isabs` | ✅（单路径） | ✅ | 纯词法 |
| `same` | ❌（双路径） | ✅ 仅词法模式（`--physical` 下传入 → 2） | 词法 / `--physical` 触碰文件系统 |
| `resolve` | ✅（单路径） | ❌（传入 → 2；物理路径属于当前平台） | 触碰文件系统 |
| `convert` | ✅（单路径） | ❌（传入 → 2；目标由 `--to` 完全决定） | 纯词法 |
| `uri` | ✅（单路径/单 URI） | ❌（传入 → 2；URI 形式由 RFC 固定） | 纯词法 |
| `quote` | ✅（单路径） | ❌（传入 → 2；不解释路径结构，仅按字符转义） | 纯词法 |

双路径命令（`same`，及 v0.1 的 `relative`）**不支持** stdin 批处理，理由：每行承载两个路径需引入行内分隔符约定（制表符/空格），而路径本身可含任意分隔符候选字符，任何约定都会制造歧义与转义负担；"一侧固定、另一侧批量"的场景用 shell 循环组合单次调用即可，不值得为此破坏"每行一个路径"的简单契约。

#### 候选清单定稿去向（v0.2 裁决完毕）

| 候选 | 裁决 | 去向与理由 |
|------|------|-----------|
| `isabs <path>` 子命令 | ✅ 纳入 | 升格为 v0.2 正式子命令（本节）；实现成本极低（复用词法核心根拆分），脚本组合价值高 |
| `same --ci` | ✅ 纳入 | 词法模式选项（见 `same`）；覆盖 Unix 根大小写不敏感卷场景；与 `--physical` 互斥 |
| `resolve -L/-P` | ✅ 纳入 | 语义对齐 GNU realpath，默认 `-P`（见 `resolve`）；同时传入改为报错而非覆盖 |
| `quote --raw` | ✅ 纳入（cmd 组合除外） | bash/powershell 支持；`--shell cmd --raw` → 退出码 2（cmd 无安全的逐字符转义机制，理由见 `quote` 规则表） |
| `convert --preserve-case` | ✅ 纳入 | 双向生效（wsl 不转小写 / windows 不转大写，见 `convert`）；对 `--to unix` 静默无效果 |

### 2.4 stdin 批处理（v0.1 起支持）

所有接受单个 `<path>` 参数的子命令（normalize / absolute / split / isabs / resolve / convert / uri / quote）支持 `-` 从 stdin 逐行读入：

```bash
Get-ChildItem -Name | pathx normalize -
cat paths.txt | pathx convert - --to wsl --json    # 每行一个 JSON 对象（JSONL）
```

- 人类轨：逐行输出结果；某行失败时错误写 stderr，继续处理后续行
- 机器轨：JSONL，每行一个完整 result 对象（含 `input` 字段用于对应输入行），不带外层 envelope
- 最终退出码 = 所有行中出现过的**最大**退出码（全部成功为 0）；判定类命令（isabs）的"结果为否"行同样计入（false 行贡献 1）

## 3. 退出码表

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 含 `same` 判定为"相同"、`isabs` 判定为"绝对" |
| 1 | 结果为否 | `same` 不同；`isabs` 相对；`relative` 跨根无相对路径 |
| 2 | 用法错误 | 未知子命令、缺少必需参数、非法 flag；互斥选项组合（`same --physical --ci`、`resolve -P -L`、`quote --shell cmd --raw`）；向不适用命令传 `--as`（§2.3 矩阵） |
| 3 | 输入无效 | 路径含非法内容/为空、不支持的转换组合、非 file URI、非法 URI 编码、符号链接循环、cmd 下不可引用（含换行） |
| 4 | 资源不存在 | `resolve` / `same --physical` 的路径（含中间组件、悬空链接目标）不存在 |
| 5 | 权限不足 | `resolve` / `same --physical` 遇到无权访问的中间目录 |
| 124 | 超时 | （预留，无长耗时操作） |

10-63 自定义段：**暂无占用**。v0.1 实际可能出现的退出码仅 0 / 1 / 2 / 3；v0.2 起 `resolve` 与 `same --physical` 可能出现 4 / 5。

## 4. JSON 输出

### 4.1 Envelope（单路径调用）

```json
{
  "tool": "pathx",
  "version": "0.2.0",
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
  "version": "0.2.0",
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
| `isabs` | `input`, `absolute`(bool), `kind`（§2.3 isabs） |
| `same` | `a`, `b`, `mode`("lexical"\|"physical"), `ignore_case`(bool\|null), `same`(bool), `resolved_a`, `resolved_b`（§2.3 same） |
| `resolve` | `input`, `resolved`, `mode`("physical"\|"logical"), `is_symlink`(bool)（§2.3 resolve） |
| `convert` | `input`, `to`, `converted`（§2.3 convert） |
| `uri` | `input`, `direction`("encode"\|"decode"), `uri`, `path`（两方向统一 schema，不适用字段为 `null`，§2.3 uri） |
| `quote` | `input`, `shell`, `raw`(bool), `quoted`（§2.3 quote） |

### 4.3 错误码（error.code）

| 错误码 | 退出码 | 产生命令 | 说明 |
|--------|--------|----------|------|
| `invalid_path` | 3 | 全部（quote 除外，空输入合法） | 空路径等无法处理的输入 |
| `no_relative_path` | 1 | `relative` | 跨盘符 / 不同 UNC 根 |
| `unsupported_conversion` | 3 | `convert` | 不可转换组合（§2.3 转换规则表） |
| `not_file_uri` | 3 | `uri --decode` | 非 `file:` scheme |
| `invalid_uri` | 3 | `uri --decode` | 非法百分号编码、含 NUL、含 query/fragment |
| `unquotable` | 3 | `quote` | 目标 shell 无法安全表达（如 cmd + 换行符；`--raw` + 换行/回车，bash/powershell 续行符语义） |
| `symlink_loop` | 3 | `resolve`、`same --physical` | 符号链接循环 |
| `not_found` | 4 | `resolve`、`same --physical` | 路径（含中间组件、悬空链接目标）不存在 |
| `permission_denied` | 5 | `resolve`、`same --physical` | 无权访问中间目录 |

触碰文件系统的两命令（`resolve`、`same --physical`）的 error.code 枚举固定为：`invalid_path` / `symlink_loop` / `not_found` / `permission_denied`，不引入其他值。

## 5. 平台与编码规则

- Windows 路径解析支持：盘符（`C:\`）、UNC（`\\server\share`）、长路径前缀（`\\?\`，输出时保留）、正反斜杠混用输入
- 所有输入按 UTF-8 处理；输出 URI 时按 RFC 8089 + RFC 3986 百分号编码
- 词法子命令在任何平台上都能处理任何风格的路径（在 Linux 上也能 normalize / convert / uri Windows 路径），解释规则可用全局 `--as` 强制（适用矩阵见 §2.3）；仅 `resolve`、`same --physical`、`absolute`/`uri`/`same` 的 cwd 依赖受当前平台约束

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
- v0.2 实现要点：
  - `isabs` / `same`（词法）/ `convert` / `uri` / `quote` 的核心仍为纯函数（复用 `PathLexical` 的根拆分与比较原语，新增逻辑同样 `string -> Result` 零 I/O）
  - `resolve` 与 `same --physical` 的文件系统访问隔离到独立类（如 `PathPhysical`）：.NET API 优先（`FileSystemInfo.ResolveLinkTarget` / `Path.GetFullPath`）；Windows 真实大小写 / 8.3 展开 / FileID 需 P/Invoke（`GetFinalPathNameByHandle` / `GetFileInformationByHandle`，AOT 兼容，`DllImport`/`LibraryImport` 均无反射）；测试用临时目录 + 真实符号链接（Windows 下无管理员权限时 junction 替代，无法创建则 skip 并标注原因）
  - 新增 result 类型逐个登记 `PathxJsonContext`（源生成，conventions §9.1）
- 必测跨平台用例：正反斜杠混用、UNC、`\\?\` 前缀、Unicode（中文/空格/引号）路径、前导 `..`、根之上的 `..`、盘符大小写；v0.2 追加：§2.3 各命令边界用例清单逐条覆盖、互斥选项组合退出码 2、`--as` 适用矩阵逐命令验证
- 发布：Native AOT 单文件（`PublishAot`，win-x64 优先，见 §9），符合"非重装化"单文件目标

## 8. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 解析 | 2.0.10 | ConsoleAppFramework（暂无必要） | 官方库、自动帮助；Microsoft Learn 确认 trim-friendly / AOT-capable | ✅ |
| System.Text.Json | JSON 轨 | 内置（源生成模式） | — | 内置零外部依赖；AOT 下强制 `JsonSerializerContext` 源生成 | ✅ |
| Verify | 命令级 snapshot 测试 | 测试阶段选定 | 手写 golden files | conventions §6 要求；仅测试依赖，不入发布物 | N/A |
| Spectre.Console | 人类轨着色 | **v0.1 不引入** | ANSI 转义自实现 | normalize 系列无着色需求，需要时 ANSI 转义自实现即可 | ⚠️ 需验证 |

v0.2 **无新增外部依赖**：物理解析用 BCL（`FileSystemInfo.ResolveLinkTarget` 等）+ 直接 P/Invoke（§7），URI 编解码与 shell 转义均自实现（规则已在 §2.3 定死，不依赖 `System.Uri` 的平台相关行为）。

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

### v0.2 交付状态（已实现）

- v0.2 已按本文档实现，落地于 `xutils-dotnet/src/Pathx/`：`isabs` / `same` / `resolve` / `convert` / `uri` / `quote` 六个扩展子命令（§2.3 定稿规格，含 stdin 批处理与双轨输出）
- 候选清单五项已全部裁决并并入各命令规格（§2.3《候选清单定稿去向》），无遗留未决项

> 仓库实现已对齐本文档 v0.1 与 v0.2；后续任何命令面 / 退出码 / JSON schema 变更须同步更新本设计文档。
