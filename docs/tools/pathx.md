# pathx — 路径解释与转换工具

> 版本：v0.8.4 · 技术栈：C#/.NET · 修订：2026-12-06；兼容补丁范围及验收与交付事实见本批记录。
> 遵循 [docs/conventions.md](../conventions.md) 全局契约

本文面向维护者，记录命令行为、边界与验收要求。日常用法请先运行 `pathx -h` 或 `pathx <命令> -h`；完整参考可运行 `pathx man`。

## v0.8.4 兼容补丁

修复共享标准文本流在普通文件重定向或 stdout/stderr 合流时缓存文件位置，可能覆盖已有输出的问题；改用真实系统顺序写入，保留 UTF-8、控制台 Unicode、断管失败及既有 CLI/JSON/退出码。验收与独立产品标签见本批记录。

## 1. 一句话定位

对路径字符串做**纯词法**的解释、比较与转换（规范化、绝对化、相对化、拼接、拆分、父目录提取、扩展名替换、绝对性判定、同一性比较、包含关系判定、最长公共目录、格式转换、URI、shell 引用），默认不触碰文件系统；仅 `resolve` 与 `same --physical` 例外。`change-extension` 不重命名文件。`is-under` / `commonpath` 是词法结果，**不是**文件系统安全边界。

## 2. 命令面

```
pathx <subcommand> [args] [flags]
```

### 2.0 版本分期

| 阶段 | 子命令 | 说明 |
|------|--------|------|
| **v0.1（已发布）** | `normalize` `absolute` `relative` `split` | 纯词法四命令 + stdin 批处理 + `--json`；已实现、测试并以 `pathx-v0.1.0` 发布（§10） |
| **v0.2（已实现）** | `same` `resolve` `convert` `uri` `quote` `isabs` | "后续扩展"五命令 + 候选清单升格的 `isabs`；§2.3 为定稿规格，v0.2 已按本文档实现，落地于 `xutils-dotnet/src/Pathx/` |
| **v0.3（已发布）** | `basename` `completion` + 全局 `-0/--zero` + `relative --base` + 多平台 AOT 交付策略 | §2.4 为定稿规格（含裁决记录）；已实现、合入 master 并以 `pathx-v0.3.0` 打标签发布；发布策略见 §9.1；AI 增强层经用户决断**明确不做**（§6） |
| **v0.4（已发布）** | `man` + 全局 `--read0` + 边界测试强化 + man 页发布产物 | §2.6 为定稿规格（含裁决记录）；`--read0` 兑现 v0.3 暂缓项，`man` 兑现此前推迟的 Man 文档项；边界测试必测清单见 §7；发布产物扩展见 §9.2 |
| **v0.5（已发布）** | `join` + CanonicalRootKey UNC 边界修正 | §2.7 为定稿规格（含裁决记录）；`join` 对标 Node/Go/Python 的词法拼接；修正 server-only UNC 根尾分隔符的 `same`/`relative` 同一性判定（§2.3 裁决记录） |
| **v0.6（已发布）** | `dirname` + `is-under` | §2.8 为定稿规格（含裁决记录）；`dirname` 对标 GNU coreutils/Node/Python 的父目录提取；`is-under` 对标 Python `PurePath.is_relative_to()` 的路径包含判定；已合入 master 并以 `pathx-v0.6.0` 打标签发布 |
| **v0.7（已发布）** | `commonpath` + `is-under` 非安全边界声明 | §2.9 为定稿规格；`commonpath` 对标 Python `os.path.commonpath`（组件前缀）；本版不纳入 `with-name` / glob；已合入 master 并以 `pathx-v0.7.0` 打标签发布 |
| **v0.7.1（已发布）** | 无新子命令 | POSIX 实现定义根 `//` 按 Unix 规则 Ordinal 比较大小写（§2.3）；不新增 flag；不覆盖 `pathx-v0.7.0` |
| **v0.8（已发布）** | `change-extension` | §2.10 为定稿规格；纯词法替换或删除最后一个扩展名，零文件系统 I/O，不做真实重命名；`with-suffix` 以此兑现 |
| **v0.8.1（历史修复）** | 无新子命令 | UTF-8 标准流、POSIX 物理拼接、字面选项与 shell 引用兼容修复；cmd 边界收窄（§2.3/末节） |
| **v0.8.2（已发布）** | 无新子命令 | Windows 真控制台 Unicode 输出与严格屏幕门禁；管道/文件仍为无 BOM UTF-8，不改宿主代码页 |

v0.2+ 候选清单五项已全部裁决完毕，去向见 §2.3 末尾《候选清单定稿去向》；v0.4 范围已定稿（§2.6），对标遗留项已全部终局裁决（§2.6《对标遗留项最终去向》）；v0.5 从遗留项中采纳 `join`（§2.7）；v0.6 从遗留项中采纳 `dirname`/`is-under`（§2.8）；v0.7 采纳 `commonpath`（§2.9）；v0.8 以 `change-extension` 兑现 `with-suffix`（§2.10）。无遗留待决候选。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4） |
| `-q, --quiet` | 只输出结果本身 |
| `-v, --verbose` | 详细模式（如显示词法处理步骤） |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `--as <auto\|windows\|unix>` | 平台风格选择：输入解释规则 + 输出分隔符风格，默认 `auto`（见下；各子命令适用性见 §2.4 全量适用矩阵） |
| `-0, --zero` | 人类轨输出以 NUL（`\0`）代替换行分隔（v0.3，见下；与 `--json` 互斥 → 退出码 **2**；适用性见 §2.4 矩阵） |
| `--read0` | stdin 批处理的输入记录终止符由换行改为 NUL（v0.4，定稿规格见 §2.6；仅 `<path>` 为 `-` 时合法，非批处理或不适用命令传入 → 退出码 **2**） |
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

- `auto` 的风格判定：按参数出现顺序扫描**显式输入**（`normalize`/`split` 的 `<path>`；`absolute` 的 `<path>`、再显式 `--base`；`relative` 的 `<from>`、再 `<to>`，v0.3 起再显式 `--base`（§2.4）；v0.3 `basename` 的 `<path>`），取首个出现的分隔符；全部显式输入均无分隔符时回退当前平台本机风格。`normalize` 对无分隔符输入原样输出的既有规则不变
- 默认 base（cwd）以及相对路径绝对化时引入的 cwd 始终按当前平台本机规则解析，**不参与** `auto` 判定、不受 `--as` 解释约束；仅其输出分隔符按最终风格呈现，盘符保留（如 `C:/proj/foo`，与 v0.2 `convert --to unix` 的盘符保留规则一致）
- 显式 `--base` 与 `<from>`/`<to>` 按同一 `--as` 模式解释；强制模式不对"不匹配该风格"的输入做任何智能纠正（纯词法，按规则处理即可）
- `--as` 不改变 `split` 的 `kind` 判定语义（`kind` 描述解释后的输入结构，如 `--as windows` 下 `/foo` 仍为 `kind=unix`，仅输出分隔符变为 `\`），也不做盘符 ↔ `/mnt/<x>` 映射——**`wsl` 不是本选项的合法取值**，Windows↔WSL 转换是 v0.2 `convert --to wsl` 的职责；`--as wsl` 及其他非法取值 → 退出码 **2**
- stdin 批处理（§2.5）下 `--as` 对每行独立生效；`auto` 逐行独立判定风格
- v0.1 的 `normalize` / `absolute` / `relative` / `split` 四个词法子命令接受 `--as`；v0.2 各子命令的适用性已定稿于 §2.3《stdin 批处理与 `--as` 适用矩阵》：`isabs` 与 `same`（词法模式）支持，`resolve` / `convert` / `uri` / `quote` 及 `same --physical` 不支持（显式传入 → 退出码 **2**）；v0.3 起含 `basename` / `completion` 与 `-0` 列的全量矩阵见 §2.4

```bash
pathx normalize "C:/proj/./a/../b" --as windows   # → C:\proj\b
pathx normalize "src\..\lib" --as unix            # `\` 是普通字符，单一组件 → 原样输出 src\..\lib
pathx absolute "foo" --as unix                    # Windows 下 cwd=C:\proj → C:/proj/foo
```

#### 全局选项 `-0, --zero`（v0.3）

人类轨输出的记录分隔符由换行改为 NUL（`\0`），对接 `find -print0` / `xargs -0` 等 NUL 分隔管道；路径含换行等极端字符时不破坏记录边界。

精确语义（定稿，含裁决理由）：

- **全局 flag（裁决）**：`-0` 与 `--json`/`-q` 同属"输出形态"维度，对所有产生 stdout 数据结果的命令统一生效，按命令逐个声明既冗余又易漂移；唯一例外是 `completion`（输出为脚本工件而非数据记录，显式传入 → 退出码 **2**，见 §2.4 矩阵）
- **与 `--json` 互斥（裁决：同时传入 → 退出码 2，不采纳"NUL 分隔 JSONL"）**：JSONL 的"每行一个对象"本身就是机器轨的记录分隔协议，jq 等消费方按换行解析；NUL 分隔 JSONL 是非标准形态，会制造第三种输出契约。且机器轨无此需求——JSON 字符串转义（`\n`）已保证含换行路径在 JSONL 中无歧义，`--json` 自身即是换行安全的解
- **非批处理（单路径参数）下同样生效（裁决）**：输出结果后以 NUL 结尾代替行尾换行——同一 flag 在单条与批处理两种模式下语义统一（对齐 GNU `sort -z` / `grep -Z` 不区分单多记录的惯例），脚本无需按模式区分行为
- 仅作用于**人类轨 stdout**；stderr 不受影响：错误与提示仍按行输出、面向人类（conventions §3.1，stderr 不参与管道数据）
- 判定类命令（`isabs` / `same`）的人类轨单词输出同样以 NUL 结尾；退出码语义不变
- stdin 批处理（§2.5）下每行结果以 NUL 结尾；某行失败时 stderr 错误行不受 `-0` 影响
- **输入侧 NUL 分隔读取（`--read0`）v0.3 裁决为暂缓**（当时理由：输出侧已闭环"pathx → `xargs -0`"下游管道；上游需求在 Windows 主场景中弱，先交付输出侧观察需求）；**v0.4 已纳入并定稿（§2.6）**——观察期结束，与 `-0` 组合闭环"`find -print0` → pathx → `xargs -0`"全 NUL 管道

```bash
find . -name '*.cpp' | pathx normalize - -0 | xargs -0 -n1 echo   # NUL 分隔对接 xargs -0
pathx normalize "./a/../b" -0        # 输出 b\0（NUL 结尾，无换行）
pathx normalize - -0 --json          # 退出码 2（与 --json 互斥）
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

> v0.3 起新增 `--base <dir>` 选项（仅当 `to` 位于 base 下时输出相对路径，否则回退输出绝对路径），定稿规格见 §2.4；`--base` 缺省时行为与本节 v0.1 契约完全一致。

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

stdin 批处理：支持 `-`（单 `<path>` 参数）；批处理下退出码仍取所有行最大值（false 行贡献 1，§2.5）。

```bash
pathx isabs "C:\proj\a"          # → true（退出码 0）
pathx isabs "../x" && echo yes   # → false（退出码 1，yes 不打印）
```

边界用例：`C:foo` → true/windows；`\foo` → true/unix；`C:\a` `--as unix` → false/relative；`//server/share` → true/unc；`\\?\C:\x` → true/windows；空字符串 → 退出码 3；`-` 在 `<path>` 位置 → 触发 stdin 批处理（与其他单路径命令一致，§2.5）。

#### `same <a> <b> [--physical] [--ci]` — 同一性判断

判断两个路径是否指向同一位置。

签名：`pathx same <a> <b> [--physical] [--ci] [--as <auto|windows|unix>] [全局 flag]`

| 选项 | 说明 |
|------|------|
| `--physical` | 物理模式：触碰文件系统，比较真实身份（见下） |
| `--ci` | 强制忽略大小写比较（仅词法模式有效；与 `--physical` 同时传入 → 退出码 **2**，物理模式比较的是文件身份而非字符串，大小写选项无意义） |
| `--as` | 仅词法模式接受（决定两输入的解释规则，`auto` 按 `<a>`、再 `<b>` 的顺序判定风格，与 v0.1 `relative` 的 `<from>`/`<to>` 规则同构）；与 `--physical` 同时传入 → 退出码 **2** |

**词法模式（默认，纯词法）**：两路径各自绝对化（基于 cwd，规则同 `absolute`）+ 规范化后逐组件比较；不要求路径存在。

- 大小写策略**与 v0.1 `relative` 完全一致**（同一比较原语）：Windows 风格根（盘符 / UNC / `\\?\` 前缀）→ 根与组件均按 OrdinalIgnoreCase；Unix 根 → Ordinal（大小写敏感）；`--ci` 强制全部 OrdinalIgnoreCase（覆盖 Unix 根场景，如 macOS 默认大小写不敏感卷）。**POSIX 实现定义根 `//`（`--as unix` 下恰好两个前导 `/`，后面没有 server 组件）是 Unix 根，不是 UNC**：组件按 Ordinal 比较。联合解析下的 `//server` / `\\server` 仍是 UNC 根，忽略大小写。不得因 `//` 以双分隔符开头就套用 Windows 风格，也不得把 `\\?\` 长路径前缀形态改判成裸 server-only UNC（后者的尾分隔符归一见下条，长路径前缀显式排除）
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

**CanonicalRootKey UNC 边界裁决（v0.5）**：**裸** server-only UNC 根（`\\server`，无 share、无 `\\?\` 前缀）的尾分隔符**不参与** `same`/`relative` 的同一性判定：`\\server` 与 `\\server\` 视为同一根。该归一**仅作用于比较键 CanonicalRootKey**，不改变 `normalize`/`split` 的输出（根路径尾分隔符仍按 §2.2 根例外保留）。因此自 v0.5 起可能出现 `same=true` 但 `resolved_a≠resolved_b` 的状态（如 `\\server` 与 `\\server\` 经各自绝对化+规范化后保留各自尾分隔符形态，但 CanonicalRootKey 相等→根相同→判定 same），这是**既定裁决而非缺陷**。理由：UNC 根的尾分隔符是书写习惯而非结构差异（Windows API 对 `\\server` 与 `\\server\` 等价处理），`same` 的职责是判定“是否指向同一位置”而非字节比较；该修正同样影响 `relative` 的跨根判定（同根则不报 `no_relative_path`）。仅修正这一窄边界（**裸** server-only UNC 根的尾分隔符），完整 UNC `\\server\share` 不受影响。**显式排除项（裁决边界，v0.5 定稿）**：任何带 `\\?\` 长路径前缀的形态**不在**归一范围内，一律保持 v0.4 行为——既不含退化的 `\\?\` 本身（`same '\\?' '\\?\'` → different，退出码 **1**；同对 `relative` → `no_relative_path`，退出码 **1**），也不含 `\\?\UNC\<server>` / `\\?\UNC\<server>\`（同样 different / `no_relative_path`）。理由：① `\\?\` 前缀是 Win32 的「关闭路径解析」开关，其后字符按字面直通内核，尾分隔符在该语义下**不是**书写习惯而是字面字节，上述「Windows API 等价处理」的前提不成立；② `\\?`（server 名为 `?` 的 UNC 根）与退化前缀 `\\?\` 是两个不相干的形态，若把前缀的比较键 `//?/` 一并剥尾会使其与 `//?` 撞键，把 v0.4 的 different 静默翻成 same——属未承诺的裁决扩张；③ 收窄到「裸」形态可把变更半径锁到最小且可穷举验证（实现+文档+护栏 golden 三者一致）。注：`\\?\` 前缀下**既有**的键归一（分隔符统一、Windows 风格忽略大小写、盘符相对形式 `\\?\C:` → `\\?\C:\`）不受本排除项影响，仍照常生效。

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

stdin 批处理：支持 `-`（单 `<path>` 参数）；某行不存在/无权限时错误写 stderr 继续处理，最终退出码取最大值（§2.5）。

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

stdin 批处理：支持 `-`（单 `<path>` 参数）；不可转换行错误写 stderr 继续处理（§2.5）。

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
| `cmd` | 双引号包裹；引用时末尾反斜杠加倍。含 `%`、`!`、内嵌双引号、NUL、CR/LF → `unquotable` / 3（v0.8.1 适用边界） | **不支持**（退出码 2）：cmd 无通用逐字符转义机制（`^` 仅在非引号上下文生效且规则随解析阶段变化），提供伪"raw"形式会产生安全隐患，显式拒绝优于静默错误 |
| `auto` | 探测后按上表对应 shell 处理 | 同左；探测结果为 cmd 时 `--raw` → 退出码 2 |

- **无需引用的路径原样输出**：字符串非空且不含对应 shell 需转义/引用的任何字符（bash/powershell 按各自 `--raw` 转义集判定；cmd 按空格/控制字符与 `&` `|` `<` `>` `^` `(` `)` 判定；含 `%`、`!`、双引号、NUL、CR/LF 先拒绝（3））；`--raw` 下同理
- cmd 仅面向直接调用遵循 Windows 常规 argv 解析的原生程序，不适用于 CALL、二次解析、批处理参数传递或 cmd 内建命令。
- PowerShell 的智能引号 U+2018/U+2019/U+201C/U+201D 与 Unicode 空白按解析器规则引用；单引号类含智能单引号双写，raw 空白与智能引号前置反引号（CR/LF 仍拒绝）。Bash raw 按 Unicode 标量转义，不拆代理对。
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

边界用例：无特殊字符 `/tmp/plain` → 原样；内嵌单引号（各 shell 见规则表）；powershell 下 `|` `<` `>` `*` `?` 触发引用（如 `C:\logs\error.txt|Get-Process` → `'C:\logs\error.txt|Get-Process'`，防管道/重定向/通配符注入）；cmd 下 `%PATH%` / `!PATH!` / 内嵌双引号 / NUL → `unquotable`（3）；cmd 下 `a b\` → `"a b\\"`（保留传给原生程序的末尾反斜杠）；`--shell cmd --raw` → 退出码 2；含换行符 + cmd → 退出码 3；含换行符 + `--raw`（bash/powershell）→ 退出码 3；空字符串 → `''`；Unicode（中文/emoji）不转义不编码，仅按引号规则包裹；`--as` 显式传入 → 退出码 2。

#### stdin 批处理与 `--as` 适用矩阵（v0.2 全局决策）

> 本表保留为 v0.2 裁决记录；v0.3 起含 `basename` / `completion` 与 `-0` 列的**全量适用矩阵**见 §2.4，两表对 v0.1/v0.2 命令的结论完全一致。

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

### 2.4 子命令与选项（v0.3 定稿，已实现）

v0.3 不改变 v0.1/v0.2 任何已定稿契约：新增两个子命令（`basename` / `completion`）、一个全局选项（`-0/--zero`，规格在 §2.1）与 `relative` 的 `--base` 选项。分组：`basename` 与 `relative --base` 均为**纯词法**（不触碰文件系统）；`completion` 不处理路径，输出脚本工件。

#### `basename <path> [--strip <suffix>]` — 末组件提取与后缀移除

对标 GNU `basename [-s SUFFIX]`。提取路径末组件，可选移除指定后缀。纯词法，不检查存在性。

**命令形态裁决：新子命令，而非扩展 `split --strip`**。理由：`split` 的职责是"一次拆出全部结构成分"（多字段结果），`basename` 的职责是"取一个字符串供管道拼接"（单值结果），二者输出契约不同；给 `split` 加 `--strip` 会让一个选项联动改写多个字段（`file_name`/`stem`/`extension` 全部受影响），契约复杂化；新子命令职责单一，GNU 用户脚本迁移直观（`basename x.txt .txt` ≈ `pathx basename x.txt --strip .txt`）。

签名：`pathx basename <path> [--strip <suffix>] [--as <auto|windows|unix>] [全局 flag]`

| 选项 | 说明 |
|------|------|
| `--strip <suffix>` | 可选，单值；从末组件尾部移除该后缀（匹配规则见下）；空字符串或重复传入 → 退出码 **2** |

规则（定稿，含裁决理由）：

- 剥离尾部分隔符后取最后一个组件（对齐 GNU：`a/b/` → `b`）；**不做规范化**（`a/b/..` → `..`，对齐 GNU basename 的纯字面行为；需要折叠先接 `normalize`）
- 根路径（无组件）→ 输出根本身（`/` → `/`；`C:\` → `C:\`，对齐 GNU `basename /` → `/`）；`--strip` 对根输出不生效（`stripped=false`）
- `--strip` 匹配：仅当末组件以 suffix 结尾**且不等于整个末组件**时移除（GNU 行为：`basename .txt .txt` → `.txt`，不移除）；不匹配 → 原样返回（`stripped=false`，非错误）；suffix 含分隔符 → 永不匹配末组件 → 原样返回（非错误）
- **大小写敏感性裁决：固定 Ordinal（字节精确）**，不随 `--as`/平台变化。理由：后缀移除是对末组件的字面字符串操作，不是路径同一性判定（后者是 `same` 的职责）；GNU `basename -s` 即字节精确；若引入平台大小写语义，同一输入在不同平台产出不同字符串，破坏纯词法命令跨平台结果一致的原则。Windows 用户直觉（`.TXT` 匹配 `.txt`）与本裁决的差异已在本条显式记录
- **多值 `--strip` 裁决：不支持**，重复传入 → 退出码 **2**。理由：多后缀引入匹配优先级与"移除一个还是链式移除"的歧义（`a.tar.gz` 传 `--strip .gz --strip .tar` 期望什么？）；GNU `-s` 也仅单值；多后缀场景用 `split` 的 `extensions[]` 数据或管道二次调用表达
- 空路径 → `invalid_path`，退出码 **3**（与其他命令一致）
- `--as` 决定输入解释规则（`--as unix` 下 `C:\a\b.txt` 是单一组件 → 整体即末组件）；输出通常不含分隔符，仅根路径输出跟随风格

人类轨：输出结果单行。JSON 轨 result：

```json
{ "input": "src/archive.tar.gz", "basename": "archive.tar", "suffix": ".gz", "stripped": true }
```

result schema：

| 字段 | 类型 | 说明 |
|------|------|------|
| `input` | string | 原始输入 |
| `basename` | string | 提取（含后缀移除）后的结果 |
| `suffix` | string \| null | `--strip` 传入的后缀；未传入为 `null` |
| `stripped` | bool \| null | 是否实际发生了移除；未传 `--strip` 为 `null` |

stdin 批处理：支持 `-`（单 `<path>` 参数，§2.5）。

```bash
pathx basename "src/archive.tar.gz" --strip .gz     # → archive.tar
pathx basename "C:\proj\Main.TXT" --strip .txt      # → Main.TXT（Ordinal，不移除）
find . -name '*.cpp' | pathx basename - --strip .cpp -0 | xargs -0 -n1 echo
```

边界用例：`a/b/` → `b`（尾分隔符剥离）；`a/b/..` → `..`（不规范化）；`.txt` `--strip .txt` → `.txt`（整名相等不移除，`stripped=false`）；`x.txt` `--strip .md` → `x.txt`（不匹配，`stripped=false`）；`a.tar.gz` `--strip .tar.gz` → `a`；`/` → `/`；`C:\` → `C:\`；空路径 → 退出码 3；`--strip ""` → 退出码 2；重复 `--strip` → 退出码 2；`--as unix` 下 `C:\a\b.txt` `--strip .txt` → `C:\a\b`（整体是单一组件）；`-` 在 `<path>` 位置 → stdin 批处理。

#### `relative <from> <to> [--base <dir>]` — 相对化回退阈（v0.3 扩展）

对标 GNU `realpath --relative-base` 的"仅在有意义时输出相对路径"：仅当 `to` 位于 `base` 目录之下时输出 `from`→`to` 相对路径，否则回退输出 `to` 的绝对形态。纯词法判定，不触碰文件系统。

兼容性：`--base` 为可选选项，位置参数 `<from>` `<to>` 不变；**`--base` 缺省时行为与 v0.1 契约（§2.2）逐字一致**，v0.1 已定稿契约无任何变更。

精确语义（定稿，含裁决理由）：

- `from`/`to`/`base` 各自绝对化（基于 cwd，规则同 `absolute`）+ 规范化后判定；"`to` 位于 `base` 之下"= 逐组件前缀比较（含 `to` 等于 `base` 自身），大小写策略与 `relative` 既有比较原语完全一致（Windows 风格根 OrdinalIgnoreCase / Unix 根 Ordinal，§2.3 same 同源）
- 在 `base` 下 → 输出常规 `from`→`to` 相对路径（既有算法不变）；不在 → 输出 `to` 的绝对化+规范化形态，退出码 **0**（回退是合法结果，非错误）
- **裁决：仅判定 `to`，不要求 `from` 也在 `base` 下**。GNU realpath 要求 `--relative-to` 目录同样位于 base 下、否则一并回退绝对；本工具的回退判据只回答"`to` 用相对形式表达是否有意义"，`from` 是调用方显式给定的锚点、其位置由调用方自控；需要 GNU 双重判定时可另行组合判定 `from`。与 GNU 的差异已在本条显式记录
- 跨根行为（既有规则沿用）：`to` 与 `base` 不同根 → 必不在 `base` 下 → 回退绝对路径，退出码 0；`from` 与 `to` 跨根且 `to` 位于 `base` 下 → 仍为既有 `no_relative_path`，退出码 **1**（`--base` 不改变该错误契约）
- `base` 空字符串 → `invalid_path`，退出码 **3**（与空路径语义一致）
- `--as`：`base` 按同一模式解释；`auto` 风格判定扫描顺序为 `<from>`、`<to>`、显式 `--base`（§2.1 已同步）
- **JSON 字段裁决：扩展既有 schema 而非新 schema；`relative` 字段名不改**。新增 `base` 与 `fell_back_to_absolute` 两字段（未传 `--base` 时语义上为 `null` 且在 JSON 输出中省略字段；缺失字段与 `null` 等价，旧消费方字节不变，向后兼容）；回退时 `relative` 字段承载绝对路径——不为回退引入第二输出字段或改名（如 `output`），避免破坏 v0.1 契约；回退语义由 `fell_back_to_absolute: true` 显式标注，消费方无需猜测

JSON 轨 result（回退场景示例）：

```json
{
  "from": "D:\\proj\\src",
  "to": "D:\\other\\lib",
  "relative": "D:\\other\\lib",
  "base": "D:\\proj",
  "fell_back_to_absolute": true
}
```

result schema（v0.3 扩展后全量）：

| 字段 | 类型 | 说明 |
|------|------|------|
| `from` / `to` | string | 原始输入 |
| `relative` | string | 最终输出：相对路径，或回退时 `to` 的绝对形态 |
| `base` | string \| null | 绝对化+规范化后的 base；未传 `--base` 时语义上为 `null` 且在 JSON 输出中省略字段（缺失与 `null` 等价） |
| `fell_back_to_absolute` | bool \| null | 是否发生回退；未传 `--base` 时语义上为 `null` 且在 JSON 输出中省略字段（缺失与 `null` 等价） |

```bash
pathx relative D:\proj\src D:\proj\docs --base D:\proj    # → ..\docs（to 在 base 下）
pathx relative D:\proj\src D:\other\lib --base D:\proj    # → D:\other\lib（回退绝对，退出码 0）
```

边界用例：`to` 等于 `base` → 在 base 下（输出相对路径）；`to` 为 `base` 的同名前缀非子目录（`D:\proj2` vs base `D:\proj`）→ 不在 base 下（逐组件比较，非字符串前缀）→ 回退；Windows 风格根下 `D:\PROJ\x` vs base `d:\proj` → 在 base 下（OrdinalIgnoreCase）；`to` 与 `base` 跨盘符 → 回退（退出码 0）；`from` 与 `to` 跨盘符且 `to` 在 base 下 → `no_relative_path`（退出码 1，既有规则）；`base` 为相对路径 → 先基于 cwd 绝对化；`base` 空字符串 → 退出码 3；未传 `--base` → v0.1 行为与 schema 新字段为 `null`。

#### `completion <bash|zsh|pwsh>` — Shell 补全脚本生成

向 stdout 输出对应 shell 的静态补全脚本，用户 source/写入 profile 后获得子命令、选项名与枚举值的 Tab 补全。

**调研结论（System.CommandLine 2.0.10，定稿依据）**：内建补全路线为 RootCommand 默认启用的 suggest 指令 + `dotnet-suggest` 全局工具 + 各 shell shim 脚本（官方文档：用户须 `dotnet tool install -g dotnet-suggest` 并逐可执行文件注册）；另有 `ParseResult.GetCompletions()` 可编程获取补全项；cmd 无可插拔补全机制（官方确认）。

**生成方式裁决：手写静态模板脚本，不依赖 dotnet-suggest，也不做"每次 Tab 回调 pathx"的动态方案**。理由：

1. dotnet-suggest 路线要求用户安装 .NET 全局工具，违背"非重装化"单文件 AOT 定位（conventions §7/§9），直接否决
2. 动态回调（脚本内调 suggest 指令 / `GetCompletions`）零外部依赖，但每次 Tab 击键冷启动一次进程，且 suggest 指令的输出格式是库内部约定而非公开稳定契约；其唯一收益"命令面自动同步"可由更便宜的守护测试获得，否决
3. 静态模板：脚本零运行时依赖、内容可审计（用户 source 前可读）、离线可用；漂移风险用**命令面守护测试**封堵——测试枚举实际命令树的全部子命令名/选项名/枚举值，断言三份模板逐一包含（"示例即契约"的同款机制）

**维护约定**：任何命令面变更（新增/改名子命令、选项、枚举值）必须同步更新三份模板，守护测试使漂移成为构建失败而非静默过期。

签名：`pathx completion <shell>`；`<shell>` ∈ `bash` | `zsh` | `pwsh`；缺失或不支持的取值（含 `cmd`、`fish`）→ 退出码 **2**。fish/nushell 列入 v0.4+ 候选（§6）。

取值命名说明（裁决）：`completion` 的取值对齐 shell 可执行文件名（`bash`/`zsh`/`pwsh`），而 `quote --shell` 的 `powershell` 是转义方言名（Windows PowerShell 5 与 pwsh 同方言）——两者维度不同（宿主程序 vs 引用方言），取值不互认（`completion powershell` → 2；`quote --shell pwsh` → 2），差异已在本条显式记录。补全脚本面向 PowerShell 7+（`Register-ArgumentCompleter` 在 5.1 也可用，但不作承诺不作测试）。

脚本内容契约（实现按此写模板）：

- `bash`：`complete -F _pathx_complete -o default pathx`；补全子命令名、对应命令的选项名与枚举值（`--to`、`--shell`、`--as`、`completion` 的 shell 参数）；路径位置回退默认文件名补全
- `zsh`：原生 `compdef` 函数（不经 bashcompinit），补全范围同上
- `pwsh`：`Register-ArgumentCompleter -Native -CommandName pathx`，补全范围同上
- 三份脚本均不含机器特定路径（可提交进 dotfiles）；脚本假定 `pathx` 在 `PATH` 中

适用性（裁决，见本节末全量矩阵）：`completion` 输出的是脚本工件而非路径数据结果，双轨原则针对数据结果，故 `--json` / `--as` / `-0` 均不适用（显式传入 → 退出码 **2**）；`-q`/`-v`/`--no-color` 静默无效果（无提示性输出/着色可抑制，不报错）；stdin 不适用。

退出码：**0** 成功输出脚本；**2** 缺失/不支持的 shell 名、或传入不适用选项。无 3/4/5 场景。

```bash
pathx completion bash >> ~/.bashrc        # 写入 profile
pathx completion pwsh >> $PROFILE         # PowerShell 7+ profile
```

边界用例：`completion bash` → 脚本含全部 12 个子命令名（守护测试断言）；`completion cmd` → 退出码 2；`completion fish` → 退出码 2；`completion`（缺参数）→ 退出码 2；`completion powershell` → 退出码 2（取值不互认，见上）；`completion bash --json` → 退出码 2；`completion pwsh -0` → 退出码 2；`completion zsh --as unix` → 退出码 2。

#### stdin / `--as` / `-0` 全量适用矩阵（v0.3 定稿）

> 本表保留为 v0.3 裁决记录；v0.4 起含 `man` 行与 `--read0` 列的 **14 命令全量矩阵**见 §2.6，两表对 v0.1–v0.3 命令的结论完全一致。

本表为 v0.1–v0.3 全部命令的适用矩阵，对 v0.1/v0.2 命令的结论与 §2.3 既有矩阵完全一致；`-0` 列为 v0.3 新增（✅ 含非批处理单条输出，§2.1；与 `--json` 并用一律 → 2）：

| 命令 | stdin `-` 批处理 | `--as` | `-0` | 分组 |
|------|------------------|--------|------|------|
| `normalize` | ✅ | ✅ | ✅ | 纯词法（v0.1） |
| `absolute` | ✅ | ✅ | ✅ | 纯词法（v0.1） |
| `relative` | ❌（双路径） | ✅ | ✅ | 纯词法（v0.1，v0.3 加 `--base`） |
| `split` | ✅ | ✅ | ✅ | 纯词法（v0.1） |
| `isabs` | ✅ | ✅ | ✅ | 纯词法（v0.2） |
| `same` | ❌（双路径） | ✅ 仅词法模式 | ✅ | 词法 / `--physical` 触碰文件系统（v0.2） |
| `resolve` | ✅ | ❌（2） | ✅ | 触碰文件系统（v0.2） |
| `convert` | ✅ | ❌（2） | ✅ | 纯词法（v0.2） |
| `uri` | ✅ | ❌（2） | ✅ | 纯词法（v0.2） |
| `quote` | ✅ | ❌（2） | ✅ | 纯词法（v0.2） |
| `basename` | ✅ | ✅ | ✅ | 纯词法（v0.3） |
| `completion` | ❌ | ❌（2） | ❌（2） | 脚本工件输出（v0.3；`--json` 亦 → 2） |

### 2.5 stdin 批处理（v0.1 起支持）

所有接受单个 `<path>` 参数的子命令（normalize / absolute / split / isabs / resolve / convert / uri / quote，v0.3 起含 basename）支持 `-` 从 stdin 逐行读入；v0.4 起可用全局 `--read0` 将输入记录终止符由换行切换为 NUL（定稿规格见 §2.6，本节"行"的语义在 `--read0` 下相应替换为"NUL 终止记录"，错误处理与退出码汇总规则不变）：

```bash
Get-ChildItem -Name | pathx normalize -
cat paths.txt | pathx convert - --to wsl --json    # 每行一个 JSON 对象（JSONL）
```

- 人类轨：逐行输出结果；某行失败时错误写 stderr，继续处理后续行；`-0` 下每行结果改以 NUL 结尾（§2.1，stderr 不受影响）
- 机器轨：JSONL，每行一个完整 result 对象（含 `input` 字段用于对应输入行），不带外层 envelope；与 `-0` 互斥（§2.1）
- 最终退出码 = 所有行中出现过的**最大**退出码（全部成功为 0）；判定类命令（isabs）的"结果为否"行同样计入（false 行贡献 1）

### 2.6 子命令与选项（v0.4 定稿，已交付）

v0.4 不改变 v0.1–v0.3 任何已定稿契约（机器轨兼容性红线，见 §10）：新增一个全局选项（`--read0`）与一个子命令（`man`）；不传新 flag、不调新命令时，全部既有命令的双轨输出、退出码与 JSON schema 字节级不变。分组：`--read0` 作用于 stdin 批处理输入层，不改变任何命令的词法语义；`man` 与 `completion` 同组，输出文档工件而非路径数据。

#### 全局选项 `--read0` — 输入侧 NUL 分隔读取

stdin 批处理（`<path>` 为 `-`）时，输入记录的终止符由换行改为 NUL（`\0`），对接 `find -print0` 等 NUL 分隔上游；与输出侧 `-0` 组合即得全 NUL 管道，含换行/回车的极端路径全链路不破坏记录边界。

精确语义（定稿，含裁决理由）：

- **命名裁决：`--read0`，仅长名，不采纳 `-z/--null`**。理由：① 方向自明——本工具已有输出侧 `-0/--zero`，再引入 `-z/--null` 无法从名字区分方向；`--read0` 字面即"读取侧 NUL"，与 `-0`（输出侧）构成对称命名对，语义对标 `xargs -0`（只管读）；② GNU 的 `-z/--null` 在不同工具中语义漂移（`sort -z` 输入输出同时切换、`grep -Z` 仅输出、`xargs -0` 仅输入），不是可对齐的稳定约定，采纳它反而诱导用户从 GNU 习惯推断出"输入输出同时切换"的错误预期；③ 输入/输出两侧独立开关比单一双侧开关更可组合（可 NUL 读入、换行输出给人看，或反之）；不设短名：低频脚本向 flag，不占用短字母空间
- **仅批处理合法（裁决：非批处理传入 → 退出码 2，不静默忽略）**：`--read0` 描述的是"如何读 stdin"，普通位置参数调用下不存在 stdin 读取，该 flag 无任何可生效的语义；静默忽略会掩盖管道拼接错误（用户以为在批处理而实际不是），与本工具集"不适用即 2"的一贯风格一致（同 `--as` 对 resolve 的处理）。同理，不支持 stdin 批处理的命令（`relative` / `same` / `completion` / `man`）传入 → 退出码 **2**（见本节矩阵）
- **NUL 是记录终止符而非分隔符**：`a\0b\0` → 记录 `a`、`b`（尾随 NUL 不产生幻影空记录，对齐 `find -print0` 输出形态）；流末尾无 NUL 的残片（`a\0b`）仍作为一条记录处理（容错，与行协议下末行无换行符同义）；空流（0 字节）→ 0 条记录，退出码 0（与行协议空 stdin 一致）
- **空记录（连续 NUL，如 `a\0\0b\0`）对齐各命令既有空输入语义（v0.2 既有裁决，不新设规则）**：普遍为 `invalid_path`、该记录贡献退出码 **3**（错误写 stderr，继续处理后续记录）；唯一例外 `quote`（空字符串是合法可引用值，输出对应 shell 的空引号，§2.3 quote 既有规则）
- **NUL 模式下不剥尾随 CR（裁决：记录内容原样，含 `\r` `\n` 均保留）**：行协议下剥 CR/LF 是文本协议对 Windows CRLF 的适配；NUL 协议是二进制协议，存在的全部理由就是字节精确传递任意合法文件名（含换行/回车的路径正是其目标场景），`find -print0` 产出的也是原始字节无 CR 约定；剥 CR 会静默损坏尾部含 `\r` 的合法文件名，与协议目的相悖
- **与 `--json` / `-0` 的正交组合矩阵（裁决：输入侧与输出侧完全正交，无新增互斥）**：

  | 组合 | 行为 |
  |------|------|
  | `--read0`（单独） | NUL 读入，人类轨换行输出（记录含换行时输出边界有歧义——属用户自担，与 `xargs -0` 不强制输出形态同理，不报错） |
  | `--read0 -0` | 全 NUL 管道：NUL 读入 + NUL 输出，推荐形态 |
  | `--read0 --json` | ✅ 合法：NUL 读入 + JSONL 输出（JSON 字符串转义已保证含换行路径无歧义，机器轨自身换行安全） |
  | `-0 --json`（含与 `--read0` 三者并用） | 退出码 **2**（v0.3 既有互斥，§2.1，不变） |

- `--as` 与 `--read0` 无交互：`--as` 管记录内容的解释，`--read0` 管记录边界，逐记录独立判定风格的既有规则（§2.1）不变
- 退出码汇总、逐记录错误写 stderr 继续处理等批处理规则（§2.5）全部不变，仅"行"替换为"NUL 终止记录"

```bash
find . -name '*.cpp' -print0 | pathx normalize - --read0 -0 | xargs -0 -n1 echo   # 全 NUL 管道
find . -print0 | pathx basename - --read0 --json                                  # NUL 读入 + JSONL
pathx normalize "./a/../b" --read0            # 退出码 2（非批处理，--read0 不适用）
```

边界用例：`a\0b\0` → 两条记录；`a\0b`（无尾随 NUL）→ 两条记录；`a\0\0b\0` → 中间空记录 → stderr 报 invalid_path、继续处理、最终退出码 3（`quote` 下该记录输出空引号、不报错）；记录 `a\r` → 原样处理（不剥 CR）；记录含 `\n` → 作为普通字符参与词法处理；空流 → 退出码 0；`pathx relative a b --read0` → 退出码 2；`pathx completion bash --read0` → 退出码 2；`pathx normalize - --read0 -0 --json` → 退出码 2（`-0 --json` 既有互斥）。

#### `man` — Man 手册页输出

向 stdout 输出 pathx 的 man 手册页 roff 源（man 1 格式），用户重定向到 man 目录或直接管道预览。此前"推迟"的 Man 文档项至本版兑现。

**交付方式裁决：新子命令 `pathx man` 输出内嵌静态 roff 模板（方案 b）**，三方案比较：

1. 方案 a（仓库内静态 roff 源文件随产物分发）：❌ 否决——man 页与二进制脱钩，单文件分发场景（只下载一个 exe）拿不到 man，违背"非重装化"单文件定位（conventions §7）；守护测试需跨文件读仓库路径，测试依赖仓库布局
2. 方案 b（`pathx man` 输出内嵌模板）：✅ 采纳——对齐 `completion` 已验证的"静态内嵌模板 + 命令面守护测试"模式：二进制自包含（单文件即完整交付物）、离线可用、AOT 零反射；发布产物中的 `pathx.1` 由 CI 执行 `pathx man` 重定向生成（§9.2），单一事实来源在二进制内
3. 方案 c（构建期从 pathx.md 生成）：❌ 否决——本文档是含裁决记录与实现要点的设计文档（近千行），与 man 页（用户参考卡）粒度与受众不同；自动抽取需引入 pandoc 类外部依赖或自写解析器，产物质量不可控且构建链复杂化

**漂移守护（对齐 CompletionGuardTests 思路）**：`ManGuardTests` 枚举实际命令树的全部子命令名/选项名/枚举值，断言 man 模板逐一包含；另断言 `.TH` 行版本串与 `--version` 同源一致、EXIT STATUS 段含全部退出码 0/1/2/3/4/5。命令面变更时 man 模板不同步即构建失败而非静默过期（维护约定同 §2.4 completion）。

**语言裁决：正文中文，段落标题保留 man 英文惯例形态（NAME/SYNOPSIS/…）**。理由：① 项目规范为中文文档，且 `--help` 已是中文——man 与 --help 是同一用户界面的两种呈现，语言割裂（help 中文、man 英文）违背双轨同源精神；② man 惯例英文的收益（发行版收录、国际受众）不在本项目目标内；③ 段落标题保留英文大写是 man 工具链的生态锚点——`lexgrog`/`apropos` 解析 NAME 段建 whatis 库依赖 `NAME` 标题与 `名字 \- 描述` 行形态，这是"man 惯例"中真正有机器消费价值的部分，予以兑现；模板为 UTF-8，面向 man-db/groff 现代版本（UTF-8 经 preconv 支持，不作古老 troff 兼容性承诺）

签名：`pathx man`（无参数；14 命令单页形态，不做 per-subcommand 分页——单工具命令面规模下分页徒增安装复杂度）；多余参数 → 退出码 **2**。

内容结构（roff 模板按此写，段序固定）：

| 段 | 内容 |
|----|------|
| `.TH PATHX 1` | 日期、`pathx <version>`（与 `--version` 同源，守护测试断言）、`xutils` |
| NAME | `pathx \- 路径解释与转换工具`（lexgrog 可解析形态） |
| SYNOPSIS | `pathx <subcommand> [args] [flags]` 总形态 + 14 子命令逐条签名 |
| DESCRIPTION | §1 一句话定位 + 纯词法/触碰文件系统分组说明 |
| COMMANDS | 14 子命令逐条：签名、一行职责、专属选项 |
| OPTIONS | 全局 flag 表（§2.1 全量，含适用性例外提示） |
| EXIT STATUS | §3 退出码表全量（0/1/2/3/4/5/124） |
| EXAMPLES | 从各命令 `--help` 示例中选取（示例即契约，与测试同源） |
| SEE ALSO | `realpath(1)`, `basename(1)`, `cygpath(1)`, `xargs(1)` 与项目仓库地址 |

适用性（裁决，同 `completion` 同组同规则）：`man` 输出的是文档工件而非路径数据结果，双轨原则针对数据结果，故 `--json` / `--as` / `-0` / `--read0` 均不适用（显式传入 → 退出码 **2**，不采纳"用 --json 时输出纯文本无 JSON 轨"——静默降级会让脚本误以为拿到了机器轨，与 completion 既有裁决一致）；`-q`/`-v`/`--no-color` 静默无效果（无提示性输出/着色可抑制，不报错）；stdin 不适用。

退出码：**0** 成功输出 roff 源；**2** 多余参数或不适用选项。无 1/3/4/5 场景。

**命令面联动（维护约定触发）**：新增 `man` 子命令属命令面变更，`completion` 三份模板（bash/zsh/pwsh）须同步加入 `man`；命令面守护测试的子命令断言数由 12 增为 13（§2.4 边界用例中"全部 12 个子命令名"为 v0.3 历史记录，守护测试按实际命令树枚举自动覆盖）。

```bash
pathx man > pathx.1                          # 生成 man 页源文件
pathx man | man -l -                         # Linux 下直接预览（man-db 的 -l 读 stdin）
sudo sh -c 'pathx man > /usr/local/share/man/man1/pathx.1'   # 安装到本机 man 目录
```

边界用例：`man` 输出含全部 17 个子命令名与全部退出码（守护测试断言）；`.TH` 版本串与 `pathx --version` 一致（守护测试断言）；`man extra` → 退出码 2；`man --json` → 退出码 2；`man -0` → 退出码 2；`man --as unix` → 退出码 2；`man --read0` → 退出码 2；`man -q` → 正常输出（静默无效果）。

#### stdin / `--as` / `-0` / `--read0` 全量适用矩阵（v0.4 定稿，v0.5/v0.6/v0.7/v0.8 扩展）

本表为 v0.1–v0.8 全部 18 命令的适用矩阵，对 v0.1–v0.3 命令的 stdin/`--as`/`-0` 结论与 §2.4 既有矩阵完全一致；`--read0` 列为 v0.4 新增（✅ 仅当本次调用实际以 `-` 触发批处理时合法，普通位置参数调用下传入一律 → 2，见本节 `--read0` 裁决）；`join` 行为 v0.5 新增；`dirname`/`is-under` 行为 v0.6 新增；`commonpath` 行为 v0.7 新增（stdin `-` 为**聚合一次**而非逐行 JSONL）；`change-extension` 行为 v0.8 新增（逐记录 JSONL，同 `dirname`）：

| 命令 | stdin `-` 批处理 | `--as` | `-0` | `--read0` | 分组 |
|------|------------------|--------|------|-----------|------|
| `normalize` | ✅ | ✅ | ✅ | ✅ | 纯词法（v0.1） |
| `absolute` | ✅ | ✅ | ✅ | ✅ | 纯词法（v0.1） |
| `relative` | ❌（双路径） | ✅ | ✅ | ❌（2） | 纯词法（v0.1，v0.3 加 `--base`） |
| `split` | ✅ | ✅ | ✅ | ✅ | 纯词法（v0.1） |
| `isabs` | ✅ | ✅ | ✅ | ✅ | 纯词法（v0.2） |
| `same` | ❌（双路径） | ✅ 仅词法模式 | ✅ | ❌（2） | 词法 / `--physical` 触碰文件系统（v0.2） |
| `resolve` | ✅ | ❌（2） | ✅ | ✅ | 触碰文件系统（v0.2） |
| `convert` | ✅ | ❌（2） | ✅ | ✅ | 纯词法（v0.2） |
| `uri` | ✅ | ❌（2） | ✅ | ✅ | 纯词法（v0.2） |
| `quote` | ✅ | ❌（2） | ✅ | ✅ | 纯词法（v0.2） |
| `basename` | ✅ | ✅ | ✅ | ✅ | 纯词法（v0.3） |
| `completion` | ❌ | ❌（2） | ❌（2） | ❌（2） | 脚本工件输出（v0.3；`--json` 亦 → 2） |
| `man` | ❌ | ❌（2） | ❌（2） | ❌（2） | 文档工件输出（v0.4；`--json` 亦 → 2） |
| `join` | ❌（多段参数） | ✅ | ✅ | ❌（2） | 纯词法（v0.5；多路径命令，同 `relative`/`same`） |
| `dirname` | ✅ | ✅ | ✅ | ✅ | 纯词法（v0.6） |
| `is-under` | ✅ | ✅ | ✅ | ✅ | 纯词法（v0.6；判定类命令，同 `isabs`/`same`） |
| `commonpath` | 聚合（唯一参数为 `-` 时读入全部记录算一次，产出一条结果，不是 JSONL） | ✅ | ✅ | ✅（仅 `-`） | 纯词法（v0.7；≥2 条路径） |
| `change-extension` | ✅ | ✅ | ✅ | ✅ | 纯词法（v0.8；`--to` 必填；零文件系统 I/O） |

#### 对标遗留项最终去向（v0.4 终局裁决）

对此前历轮对标调研（realpath / cygpath / wslpath 等，§头部变更记录）与评审中浮现但未纳入的全部遗留项一次性标注终局去向，后续版本规划不再重复翻查；历史决策不翻案：

| 遗留项 | 最终去向 | 理由 |
|--------|----------|------|
| `--validate`（路径有效性检查） | 长期候选（P2，不排期） | 维持既有 P2 评级不翻案："有效性"规则集随平台/文件系统而变（保留名、非法字符、组件长度上限），规则表维护成本高且易假阳性；确有需求时以独立子命令另行立项 |
| mixed 格式（cygpath `-m` 风格 `C:/x`） | ❌ 否决（终局） | 功能已被覆盖：`convert --to unix` 对盘符路径输出即为 `C:/x`（盘符保留 + 正斜杠，§2.3 转换规则表），与 cygpath `-m` 语义等价；再设 `--to mixed` 是同义重复 |
| DOS 8.3 短名生成（cygpath `-d` 方向） | ❌ 否决（终局） | 生成 8.3 必须查询文件系统且卷可禁用 8.3（fsutil 8dot3name），结果非确定、不可移植，与 §1 纯词法定位冲突；反方向（8.3 → 长名展开）`resolve` 已交付 |
| `--stream`（流式处理模式） | ❌ 否决（终局） | stdin 批处理本就逐记录读取、逐记录输出、错误即时写 stderr（§2.5），无整体缓冲聚合；独立 flag 无增量语义 |
| Docker 路径集成（容器挂载映射） | ❌ 否决（终局） | 容器路径映射取决于运行时挂载表（`-v` 参数），无词法固定规则（对比 wsl `/mnt/<x>` 是稳定约定）；超出 §1 纯词法定位 |
| fish / nushell 补全 | 长期候选（不排期） | 维持 v0.3 裁决；模板与守护测试机制已就绪，出现真实需求时增量成本低 |
| Man 文档 | ✅ 纳入 v0.4（本节 `man`） | 此前"推迟"至本版兑现 |
| 输入侧 `--read0` | ✅ 纳入 v0.4（本节 `--read0`） | v0.3 暂缓项至本版兑现 |
| AI 增强层 | ❌ 永久性非目标（§6，v0.3 用户决断） | 已终局，不再列入任何候选池 |
| `join`（词法拼接，Node path.join / Go filepath.Join / Python os.path.join） | ✅ 纳入 v0.5（§2.7） | 业界三大语言运行时均提供，纯词法、零文件系统访问，与 §1 定位完全契合；实现复用 `normalize` 核心，增量成本低 |
| `dirname`（GNU coreutils） | ✅ 纳入 v0.6（§2.8） | 功能虽被 `split` 的 `dir` 字段覆盖，但独立子命令在管道场景下无需 `--json` + `jq` 即可直接取父目录，与 `basename` 对称（单一输出、批处理友好），真实脚本需求确认 |
| `with-suffix`（替换/添加扩展名） | ✅ 纳入 v0.8，命令名为 `change-extension`（§2.10） | 只替换最后一个扩展名（沿用 `SplitExtensions`）；空 `--to` 表示删除；非空扩展名不带点且不得含 `.` `/` `\`；不做真实重命名 |
| `is-under`（判定路径是否位于某目录下） | ✅ 纳入 v0.6（§2.8） | 功能虽可由 `relative --base` 间接表达，但独立子命令提供退出码直接表达结果（无需解析输出），脚本可读性与健壮性更佳，对标 Python `PurePath.is_relative_to()`，真实需求确认 |
| `commonpath`（最长公共目录，Python `os.path.commonpath`） | ✅ 纳入 v0.7（§2.9） | 组件前缀而非字符前缀；纯词法、零文件系统访问，与 §1 定位契合；stdin `-` 聚合一次而非 JSONL |

至此对标候选池清空：`with-suffix` 已由 v0.8 `change-extension` 兑现。仍为长期候选、不排期的只剩 `--validate` 与 fish / nushell 补全；它们不进入版本规划默认议程。

### 2.7 子命令（v0.5 定稿，已交付）

v0.5 不改变 v0.1–v0.4 任何已定稿契约（机器轨兼容性红线，见 §10）：新增一个子命令（`join`）与一项比较键边界修正（CanonicalRootKey UNC，裁决记录已在 §2.3）。`join` 为**纯词法**（不触碰文件系统），归入 `--as` 适用的词法命令组。

#### `join <segment> <segment>...` — 词法拼接

对标 Node.js `path.join` / Go `filepath.Join` / Python `os.path.join`（语义差异见下）。将多个路径段按**组件语义**组合为一条路径，折叠规则与 `normalize` **完全相同**（折叠重复分隔符、词法折叠 `.`/`..`、`..` 在根处截断）；根只从**第一个段**拆取一次且不再参与后续词法解析（见下「拼接规则」）。纯词法，不检查存在性，不解析符号链接。

签名：`pathx join <segment> <segment>... [--as <auto|windows|unix>] [全局 flag]`

| 选项 | 说明 |
|------|------|
| `--as <auto\|windows\|unix>` | 平台风格选择，规则与 `normalize`/`absolute` **完全一致**（决定输入解释规则 + 输出分隔符风格，§2.1）；`auto` 风格判定扫描顺序为全部 `<segment>` 按位置从左到右，取首个出现的分隔符 |

精确语义（定稿，含裁决理由）：

- **可变参数**：至少 2 段；少于 2 段 → 退出码 **2**（用法错误，缺少必需参数）
- **拼接规则（结构化组合，v0.5 定稿）**：对**第一个段**拆根一次得 `(root, rest)`，`root` 一经确定即**不再参与后续词法解析**；第一段的 `rest` 与其后各段一律按组件语义折叠进同一组件列表（套用与 `normalize` 完全相同的折叠算法：空组件与 `.` 吸收、`..` 弹出前段且在根处截断，§2.2），最后以符合 `--as` 风格的单个分隔符渲染 `root` + 组件列表。**不采纳**「在相邻段之间插入分隔符后对拼接串整体 `normalize`」的字面实现：当首段是以分隔符结尾的纯根（`/`、`//`、`\\?\`）时，插入的分隔符会与根尾分隔符相邻形成双前导分隔符而被**重新拆根**——`join --as unix / a` 得 `//a`、`join --as windows / a` 甚至被误拆成 UNC（server=a）而得 `\\a`、`join --as unix // a` 被降级为 `/a`——既违反下一条「根的归属」，也背离本节对齐的 Node（`path.posix.join('/','a') === '/a'`）与 Go（`filepath.Join("/","a") == "/a"`）。两者差异**仅在「根只拆一次」**，折叠语义与规范化输出与 `normalize` 逐项一致
- **根的归属**：结果的根来自**第一个段**；后续段的前导分隔符只当作普通分隔符，**不会重置**整条路径
- **与 Python `os.path.join` 的显式差异（裁决）**：Python 的 `os.path.join` 在后段为绝对路径时会重置整条结果（丢弃前段）；pathx `join` **不采纳此语义**——“重置”是“基于新根重建”的语义，属于 `absolute --base` 的职责（将相对路径基于给定 base 绝对化）；`join` 的职责是纯拼接+规范化，对齐 Node.js `path.join` 与 Go `filepath.Join`（两者均不重置）。差异已在本条显式记录
- **空段** → `error.code="invalid_path"`，退出码 **3**（与 pathx 其它命令对空路径的处理一致）
- **`--as` 风格对分隔符插入的影响**：`windows` 插入 `\`；`unix` 插入 `/`；`auto` 跟随输入中首个出现的分隔符（与 `normalize` 的 `auto` 规则同源）。该不变式在 `join` 入口固化（`windows` ⇒ 输出分隔符恒为 `\`、`unix` ⇒ 恒为 `/`，仅 `auto` 跟随探测结果），不一致组合不得静默传播到渲染层
- **退化输入不得裸崩**：`join` 是唯一会**合成**中间路径串的命令，因此对退化形态负额外责任：组合过程不得产生会使拆根递归到空串而抛 `IndexOutOfRangeException` 的中间串（它不是 `PathxException`，会逃出错误通道变成裸 .NET 栈写 stderr + 退出码 1 + `--json` 无 envelope，违反 §3 与本节退出码表）；拆根原语对空/退化输入一律返回确定结果或抛 `PathxException`
- **stdin 批处理**：不支持（多段参数，同 `relative`/`same` 的双路径限制，§2.3）；`--read0` 传入 → 退出码 **2**

退出码：**0** 成功；**2** 用法错误（<2 段、`--as` 非法值、传入 `--read0`）；**3** `invalid_path`（空段）。不用 4/5，不新增退出码，不占用 10-63。

人类轨：输出单个拼接+规范化后的路径（换行结尾，或配 `-0` 时 NUL 结尾）。JSON 轨 result：

```json
{
  "segments": ["usr", "local", "bin"],
  "result": "usr/local/bin"
}
```

result schema：

| 字段 | 类型 | 说明 |
|------|------|------|
| `segments` | string[] | 原始输入段数组（按位置顺序） |
| `result` | string | 拼接+规范化后的结果路径 |

```bash
pathx join --as unix usr local bin            # → usr/local/bin
pathx join --as windows "C:\" Users alice     # → C:\Users\alice
pathx join --as unix a b ../c                 # → a/c
pathx join --as unix /a /b                    # → /a/b（演示后段绝对不重置）
```

边界用例：`join a`（仅 1 段）→ 退出码 2；`join "" b`（空段）→ 退出码 3；`join --as unix a/ /b`（后段前导分隔符）→ `a/b`（前导分隔符不重置，规范化折叠重复分隔符）；`join --as unix .. a`→ `../a`（前导 `..` 无法折叠时保留）；`join --as windows C:\ ..\x`→ `C:\x`（根之上 `..` 吸收）；`join --as unix a b --read0` → 退出码 2；`join --as unix a b --json -0` → 退出码 2（`-0 --json` 既有互斥）。

首段纯根边界用例（v0.5 定稿，验证「根恒取自第一段」）：`join --as unix / usr local bin` → `/usr/local/bin`；`join --as unix / a` → `/a`（同 Node/Go）；`join / a`（auto）→ `/a`；`join --as windows / a` → `\a`（**绝不得**误拆成 UNC 而输出 `\\a`）；`join --as unix // a` → `//a`（POSIX 实现定义根不被降级，§2.1）；`join --as unix / .` → `/`、`join --as unix / .. ..` → `/`（根之上 `.`/`..` 吸收后仍渲染原根，不得升格为 `//`）；`join --as unix / /a` → `/a`；`join --as windows \\?\ a` → `\\?\a`（长路径前缀原样保留）；`join --as windows '\' '?\'` → `\?`（退出码 **0**，退化输入不得合成 `\\?\` 中间串而裸崩）。

**命令面联动（维护约定触发）**：新增 `join` 子命令属命令面变更，`completion` 三份模板（bash/zsh/pwsh）须同步加入 `join`；`man` roff 模板须同步加入 `join`；命令面守护测试的子命令断言数由 13 增为 14。

### 2.8 子命令（v0.6 定稿，已交付）

v0.6 不改变 v0.1–v0.5 任何已定稿契约（机器轨兼容性红线，见 §10）：新增两个子命令（`dirname`、`is-under`），均为**纯词法**（不触碰文件系统），归入 `--as` 适用的词法命令组。

#### `dirname <path>` — 父目录提取

对标 GNU coreutils `dirname`、Node.js `path.dirname`、Python `PurePath.parent`、Go `filepath.Dir`。从路径中提取父目录部分（纯词法操作，不访问文件系统）。与 `split` 的关系：`dirname` 输出等价于 `pathx split <path>` 的 `dir` 字段，但作为独立命令提供单一输出（无需 `--json` 即可脚本使用），与 `basename` 对称。

签名：`pathx dirname <path> [--as <auto|windows|unix>] [全局 flag]`

| 参数/选项 | 说明 |
|------|------|
| `<path>` | 要提取父目录的路径；使用 `-` 从 stdin 逐行读入 |
| `--as <auto\|windows\|unix>` | 平台风格选择，规则与 `normalize`/`basename` **完全一致**（§2.1） |
| `--read0` | stdin 批处理时以 NUL 为记录终止符（仅 `<path>` 为 `-` 时合法，§2.6） |

精确语义（定稿，含裁决理由）：

- **纯词法操作**：不访问文件系统，不检查路径存在性，不解析符号链接
- **尾部分隔符先去除再取父目录**：输入 `/foo/bar/` 等价于 `/foo/bar`，输出 `/foo`（与 GNU dirname 行为一致）
- **算法**：复用 `SplitRoot` 拆根 + `CollapseSegments` 折叠组件（含尾部空组件吸收）+ 去掉最后一个组件 + `Render` 渲染输出；与 `split` 的 `dir` 计算完全同源
- **无目录部分的路径** → 输出 `.`（当前目录，与 GNU dirname / Node path.dirname 一致）
- **纯根路径不可再上溯** → 输出根本身：`/` → `/`；`C:\` → `C:\`；UNC 根 `\\server\share` → `\\server\share`
- **UNC 路径**：`\\server\share\dir\file` → `\\server\share\dir`；`\\server\share\file` → `\\server\share`（UNC 根为 server+share）
- **空字符串** → `error.code="invalid_path"`，退出码 **3**
- **stdin 批处理**：支持（`<path>` 为 `-` 时触发），每行独立计算，错误即时写 stderr 并继续，最终退出码取最大值（§2.5）
- **参数形态裁决**：采纳单路径参数（非可变参数），与 `basename`/`split`/`normalize` 等单路径命令一致；多路径场景通过 stdin 批处理覆盖。区别于 GNU dirname 的可变参数，理由：保持 pathx 单路径命令契约一致性、与 JSON envelope 单结果模式契合、与 Read0Applicable 白名单的 `Argument<string>` 检查兼容

退出码：**0** 成功；**2** 用法错误（`--as` 非法值、非批处理传 `--read0`）；**3** `invalid_path`（空路径）。不用 1/4/5，不新增退出码。

人类轨：输出单个父目录路径（换行结尾，或配 `-0` 时 NUL 结尾）。JSON 轨 result：

```json
{
  "input": "a/b/c.txt",
  "dirname": "a/b"
}
```

result schema：

| 字段 | 类型 | 说明 |
|------|------|------|
| `input` | string | 原始输入路径 |
| `dirname` | string | 提取的父目录路径 |

```bash
pathx dirname a/b/c.txt                     # → a/b
pathx dirname /foo/bar/                     # → /foo
pathx dirname file.txt                      # → .
pathx dirname --as windows "\\\\server\\share\\dir\\file"  # → \\server\share\dir
printf 'a/b\nc/d\n' | pathx dirname -      # → a\nc
```

边界用例：`dirname ""` → 退出码 3；`dirname /` → `/`；`dirname C:\` → `C:\`；`dirname \\server\share` → `\\server\share`（UNC 根不可上溯）；`dirname a/b/..` → `.`（`..` 折叠后为单组件 `a`，无目录部分）；`dirname .` → `.`；`dirname ..` → `.`；`dirname --as unix 'C:\a\b.txt'` → `.`（unix 模式下 `\` 是普通字符，整体为单一组件，无目录部分）；`dirname a --read0`（非批处理）→ 退出码 2；`dirname a --json -0` → 退出码 2（`-0 --json` 既有互斥）。

#### `is-under --base <base> <target>` — 路径包含判定

对标 Python 3.9 `PurePath.is_relative_to()`、PowerShell 路径包含判定。判定目标路径是否位于基准路径之下（纯词法比较，不访问文件系统）。与 `relative` 的关系：`is-under` 在语义上等价于 `relative --base <base> <target>` 不以 `..` 开头，但作为独立判定命令提供退出码直接表达结果，更适合脚本条件判断。

签名：`pathx is-under --base <base> <target> [--or-self] [--as <auto|windows|unix>] [全局 flag]`

| 参数/选项 | 说明 |
|------|------|
| `--base <path>` | 基准路径（必需；缺失 → 解析错误 → 退出码 2） |
| `<target>` | 目标路径；使用 `-` 从 stdin 逐行读入 |
| `--or-self` | 含自身（默认严格子目录语义：自身不算 under） |
| `--as <auto\|windows\|unix>` | 平台风格选择，规则与 `same`/`relative` **完全一致**（§2.1） |
| `--read0` | stdin 批处理时以 NUL 为记录终止符（仅 `<target>` 为 `-` 时合法，§2.6） |

精确语义（定稿，含裁决理由）：

- **纯词法比较**：不访问文件系统，不检查存在性，不解析符号链接
- **不是文件系统安全边界**：符号链接 / junction / 8.3 短名 / 卷大小写 / TOCTOU 均可绕过；不得当 jail、chroot 或授权检查使用（§6）
- **归一化后比较**：对 base 和 target 各自调用 `AbsoluteParts`（基于 cwd 绝对化 + 词法规范化），然后逐组件前缀比较；等价于 `relative --base` 的 under 判定逻辑
- **根必须相同**：跨根（如 `C:\` vs `D:\`、不同 UNC server）→ `is_under=false`，退出码 **1**（合法判定而非错误，ok=true）
- **大小写敏感性**：Windows 风格根（盘符/UNC/`\\?\`）不敏感（OrdinalIgnoreCase）；Unix 根敏感（Ordinal），含 POSIX 实现定义根 `//`（§2.3）；与 `same` 命令保持一致的跨平台策略
- **默认严格子目录语义（裁决）**：`--base /usr /usr` → `is_under=false`，退出码 1。理由：“under”的自然语义是“在…之下”，自身不算“之下”；与 Python `is_relative_to()` 的差异显式记录（Python 自身返回 True）；提供 `--or-self` flag 包含自身（此时 `--base /usr /usr` → `is_under=true`，退出码 0）
- **UNC 路径**：正确比较根部分（server+share），根不同则直接 `is_under=false`
- **空 base 或空 target** → `error.code="invalid_path"`，退出码 **3**
- **stdin 批处理**：支持（`<target>` 为 `-` 时触发），`--base` 固定，每行 target 独立判定，错误即时写 stderr 并继续，最终退出码取最大值（§2.5）
- **auto 输出分隔符扫描顺序（裁决）**：`--as auto` 时输出分隔符按 **target → base** 顺序扫描各显式输入取首个出现的分隔符（`DetectSeparator(style, native, target, base)`）。理由：target 是主判定对象，优先保证其风格正确归一；base 仅参与根/组件前缀比较，其分隔符风格次之；两者皆无分隔符时回退本机分隔符（§2.1）

退出码：**0** 是 under；**1** 不是 under；**2** 用法错误（缺少 `--base`、`--as` 非法值、非批处理传 `--read0`）；**3** `invalid_path`（空路径）。不用 4/5，不新增退出码。

人类轨：输出 `true` 或 `false`（换行结尾，或配 `-0` 时 NUL 结尾）。JSON 轨 result：

```json
{
  "input": "/usr/local/bin",
  "base": "/usr",
  "or_self": false,
  "is_under": true,
  "resolved_input": "/usr/local/bin",
  "resolved_base": "/usr"
}
```

result schema：

| 字段 | 类型 | 说明 |
|------|------|------|
| `input` | string | 原始输入 target 路径 |
| `base` | string | 原始输入 base 路径 |
| `or_self` | bool | 是否含自身（`--or-self` flag） |
| `is_under` | bool | 判定结果 |
| `resolved_input` | string | target 归一化后的绝对路径 |
| `resolved_base` | string | base 归一化后的绝对路径 |

```bash
pathx is-under --base /usr /usr/local/bin   # → true（退出码 0）
pathx is-under --base /usr /etc/passwd      # → false（退出码 1）
pathx is-under --base /usr /usr --or-self   # → true（退出码 0，含自身）
pathx is-under --base /usr /usr             # → false（退出码 1，严格子目录）
printf '/usr/lib\n/usr/bin\n' | pathx is-under --base /usr -  # → true\ntrue
```

注意：纯词法判定，**不是**文件系统安全边界（符号链接 / junction / 8.3 / 卷大小写 / TOCTOU 均可绕过）。

边界用例：`is-under --base /usr /usr` → false（退出码 1，严格）；`is-under --base /usr /usr --or-self` → true（退出码 0）；`is-under --base /usr /usr/local` → true；`is-under --base "" /a` → 退出码 3（空 base）；`is-under --base /a ""` → 退出码 3（空 target）；`is-under --base C:\ D:\x` → false（跨根）；`is-under --base \\server\share \\server\share\dir` → true；`is-under --base \\server\share \\other\share\dir` → false（不同 UNC 根）；`is-under --base /a /a/../a/b` → true（归一化后比较）；`is-under --base /a /a` → false；`is-under /a`（缺少 --base）→ 退出码 2；`is-under --base /a /b --read0`（非批处理）→ 退出码 2；`is-under --base /a /b --json -0` → 退出码 2。

**命令面联动（维护约定触发）**：新增 `dirname`/`is-under` 两个子命令属命令面变更，`completion` 三份模板（bash/zsh/pwsh）须同步加入 `dirname`/`is-under`；`man` roff 模板须同步加入 `dirname`/`is-under`；命令面守护测试的子命令断言数由 14 增为 16。

### 2.9 子命令（v0.7 定稿，已交付）

v0.7 不改变 v0.1–v0.6 任何已定稿契约（机器轨兼容性红线，见 §10）：新增一个子命令（`commonpath`），为**纯词法**（不触碰文件系统、不读 cwd），归入 `--as` 适用的词法命令组。本版**不**纳入 `with-name`、**不**做 glob。`is-under` 仅增补非安全边界声明（§2.8/§6），判定语义不变。

#### `commonpath <path> <path>...` — 最长公共目录

对标 Python `os.path.commonpath`（**组件前缀**，不是 `os.path.commonprefix` 的字符前缀）。对每条路径拆根 + 折叠 `.`/`..`/重复分隔符后，取公共组件前缀并渲染。零文件系统访问、不读 cwd。

签名：`pathx commonpath <path> <path>... [--as <auto|windows|unix>] [全局 flag]`；唯一参数为 `-` 时从 stdin 读入**全部**记录再计算**一次**（产出一条结果，不是逐行 JSONL）。

| 参数/选项 | 说明 |
|------|------|
| `<path> <path>...` | 至少 2 条路径；少于 2 条 → 退出码 **2**；唯一参数为 `-` 时从 stdin 聚合 |
| `--as <auto\|windows\|unix>` | 平台风格选择，规则与 `normalize`/`dirname` **完全一致**（§2.1） |
| `--read0` | stdin 聚合时以 NUL 为记录终止符（**仅**唯一参数为 `-` 时合法，否则 → 退出码 **2**） |

精确语义（定稿，含裁决理由）：

- **组件前缀而非字符前缀**：`/usr/lib` 与 `/usr/local/lib` → `/usr`，**不得**得到 `/usr/l`
- **混用绝对/相对** → `error.code="invalid_path"`，退出码 **3**（对齐 Python `ValueError: Can't mix absolute and relative paths`）
- **跨根**（不同盘符、不同 UNC server/share）或相对路径折叠后无公共组件（如 `foo` 与 `bar`）→ `error.code="no_common_path"`，退出码 **1**
- **大小写**：Windows 风格根 OrdinalIgnoreCase，其余 Ordinal（与 `is-under`/`same` 一致，含 POSIX `//` 根，§2.3）；输出拼写取**第一条**路径的根与公共组件
- **尾部分隔符 / `.` / `..`**：先按 `normalize` 同源规则折叠再比较；`/usr/lib/` 与 `/usr/lib` → `/usr/lib`；`.` 与 `foo/..` → `.`
- **空路径** → `invalid_path`，退出码 **3**
- **stdin `-`**：把全部记录聚合成**一次** `commonpath` 计算，人类轨一条结果、`--json` **一条 envelope**（不是 JSONL）。空流或不足 2 条 → 退出码 **2**。记录内容原样参与比较（`--read0` 不剥 CR/LF，§2.6）。空记录是空路径：整次聚合失败（`invalid_path`，退出码 **3**，一条错误结果），不按 §2.6 逐记录批处理那样写出已成功的行并继续
- **auto 输出分隔符**：扫描全部显式路径（含 stdin 聚合后的记录），取首个出现的分隔符（`DetectSeparator`）
- **不能当安全边界**：同 `is-under`（§6）

退出码：**0** 计算出公共目录；**1** `no_common_path`；**2** 用法错误（<2 条、非 `-` 传 `--read0`、`--as` 非法值、`-0 --json`）；**3** `invalid_path`。不用 4/5，不新增退出码。

人类轨：只输出公共路径本身。JSON 轨 result：

```json
{
  "paths": ["/usr/lib", "/usr/local/lib"],
  "common": "/usr"
}
```

result schema：

| 字段 | 类型 | 说明 |
|------|------|------|
| `paths` | string[] | 原始输入路径（顺序保留） |
| `common` | string | 公共目录（按 `--as` 风格渲染） |

```bash
pathx commonpath /usr/lib /usr/local/lib              # → /usr
pathx commonpath --as windows "C:\Users\a" "C:\Users\b"  # → C:\Users
printf 'a/b/c\na/b/d\n' | pathx commonpath -          # → a/b
```

边界用例：`commonpath /usr/lib /usr/local` → `/usr`（组件前缀，不是 `/usr/l`）；`commonpath C:\a D:\a` → 退出码 1（跨盘符）；`commonpath \\server\share\a \\server\share\b` → `\\server\share`；`commonpath \\server\share\a \\other\share\b` → 退出码 1（不同 UNC 根）；`commonpath /usr usr` → 退出码 3（混用绝对/相对）；`commonpath foo bar` → 退出码 1；`commonpath a` → 退出码 2；`commonpath "" a` → 退出码 3；`commonpath a/b c/d --read0`（非 `-`）→ 退出码 2；`commonpath a/b c/d --json -0` → 退出码 2。

**命令面联动（维护约定触发）**：新增 `commonpath` 属命令面变更，`completion` 三份模板须同步加入 `commonpath`（无专属选项，与 `dirname`/`join` 同组）；`man` roff 模板须同步加入 `commonpath`；命令面守护测试的子命令断言数由 16 增为 17。

### 2.10 子命令（v0.8 定稿，已交付）

v0.8 不改变 v0.1–v0.7.1 任何已定稿命令的 result schema（机器轨兼容性红线，见 §10）。envelope `version` 升至 `0.8.0` 是允许的 golden 例外。新增一个子命令 `change-extension`，**纯词法**、**零文件系统 I/O**、**不做真实重命名**。它兑现对标遗留项 `with-suffix`（§2.6），命令名用 `change-extension`：动作是改扩展名字符串，不是 `with-name`，也不是写盘。

#### `change-extension <path> --to <extension>` — 替换或删除最后一个扩展名

签名：`pathx change-extension <path> --to <extension> [--as <auto|windows|unix>] [全局 flag]`

| 参数/选项 | 说明 |
|------|------|
| `<path>` | 要处理的路径；使用 `-` 从 stdin 逐记录读入 |
| `--to <extension>` | **必填**。新扩展名，**不带点**。空字符串表示删除最后一个扩展名。未传 → 退出码 **2** |
| `--as <auto\|windows\|unix>` | 分隔符解释与输出风格，规则与 `dirname`/`basename` 一致（§2.1） |
| `--read0` | stdin 批处理时以 NUL 为记录终止符（仅 `<path>` 为 `-` 时合法，§2.6） |

精确语义（定稿）：

- **零文件系统 I/O**：不检查存在性，不解析符号链接，不调用会触盘的 API，不重命名
- **不 Trim**：路径与 `--to` 的值都不做 Trim，也不偷偷去掉尾点。`" a.txt"` 的前导空格保留；`a.` 的尾点保留
- **扩展名合法性**：空字符串合法（删除）。非空值不得含 `.`、`/`、`\`（Ordinal，不认全角点）。非法值 → `error.code="invalid_extension"`，退出码 **3**。这是整次调用的选项错误：在读 stdin 之前失败**一次**（`--json` 时一条 envelope，不是逐记录 JSONL）
- **只替换最后一个扩展名**，切分规则与 `PathLexical.SplitExtensions` 相同（§2.2）：以 `.` 结尾的末组件视为无扩展名；否则剥掉前导 `.` 再按 `.` 分段，最后一段是扩展名
  - `a.tar.gz` + `txt` → `a.tar.txt`；空 `--to` → `a.tar`
  - `.gitignore` 无扩展名，添加 → `.gitignore.txt`；删除不变
  - `.tar.gz` → `.tar.txt`
  - `a.` 无扩展名：删除仍是 `a.`；添加 → `a..txt`
- **非根先剥尾部分隔符，再处理末组件**。`a/b.txt/` 与 `a/b.txt` 一样得到 `a/b.md`（`--to md`）。尾随分隔符不保留
- **纯根不追加扩展**：`/`、POSIX `//`、`C:\`、UNC 根 `\\server\share`（含尾随根分隔符的形态）输出根本身，分隔符按 `--as` 归一。`\\server\share\` 的输出根不另带尾分隔符（沿用 `SplitRoot` 的根记号）
- **末组件恰好是 `.` 或 `..` 时不追加扩展**：`foo/../` 剥尾后是 `foo/..`，输出仍是 `foo/..`（分隔符按风格替换）。删除同样不变，因为它们没有扩展名
- **保留前缀点段和重复分隔符**。禁止用会折叠 `.` / `..` / 空段的 `Split`、`Normalize`、`CollapseSegments` 把路径重拼出来。`./../a.txt` → `./../a.md`；`a//b.txt` → `a//b.md`（`--as windows` 时分隔符换成 `\`，重数保留：`a\\b.md`）；`foo/./bar.txt` 不折叠成 `foo/bar.txt`
- **根边界仍用 `SplitRoot` 定位**（盘符、UNC、`\\?\`、POSIX `//`），根记号用 `NormalizeRootSeparators` 渲染。这只决定根与其余部分的分界，不折叠根后面的点段。盘符相对 `C:foo.txt` 在 windows/auto 下根是 `C:\`，输出 `C:\foo.md`；`--as unix` 下 `\` 与盘符都不是根，`C:foo.txt` 是单一组件 → `C:foo.md`
- **分隔符解释与输出遵守 `--as`**：`auto` / `windows` 把 `/` 与 `\` 都当分隔符，输出分别跟随输入首个分隔符或强制 `\`；`unix` 只把 `/` 当分隔符，`\` 是文件名里的普通字符（`a\b.txt` → `a\b.md`）。只替换分隔符字符，不合并重复分隔符
- **空路径**沿用 `invalid_path`，退出码 **3**
- **stdin 批处理**：`<path>` 为 `-` 时逐记录计算，人类轨逐行、`--json` 为 JSONL（不是 envelope）。错误写 stderr 并继续，退出码取最大值（§2.5）。空记录是空路径。`--read0` 与 `-0` 沿用既有记录协议；`-0` 与 `--json` 互斥 → **2**

退出码：**0** 成功；**2** 用法错误（缺少 `--to`、`--as` 非法值、非批处理传 `--read0`、`-0 --json`）；**3** `invalid_path` 或 `invalid_extension`。不用 1/4/5，不新增退出码。

人类轨：只输出新路径。JSON 轨 result：

```json
{
  "input": "a.tar.gz",
  "path": "a.tar.txt"
}
```

result schema：

| 字段 | 类型 | 说明 |
|------|------|------|
| `input` | string | 原始输入路径（不剥尾分隔符、不 Trim） |
| `path` | string | 替换或删除扩展名后的路径 |

```bash
pathx change-extension a.tar.gz --to txt             # → a.tar.txt
pathx change-extension .gitignore --to bak           # → .gitignore.bak
pathx change-extension a.txt --to ""                 # → a
printf 'src/a.tar.gz\nMakefile\n' | pathx change-extension - --to txt
```

边界用例：`change-extension a.txt`（缺少 `--to`）→ 退出码 2；`change-extension a.txt --to ""` → `a`（真实空 argv，不是未传）；`change-extension a.txt --to .txt` / `--to tar.gz` / `--to a/b` / `--to a\b` → `invalid_extension`，退出码 3；`change-extension "" --to txt` → `invalid_path`，退出码 3；`change-extension a. --to txt` → `a..txt`；`change-extension a. --to ""` → `a.`；`change-extension . --to txt` → `.`；`change-extension .. --to txt` → `..`；`change-extension / --to txt` → `/`；`change-extension --as windows C:\ --to txt` → `C:\`；`change-extension --as windows \\server\share\a.tar.gz --to txt` → `\\server\share\a.tar.txt`；`change-extension --as windows C:foo.txt --to md` → `C:\foo.md`；`change-extension --as unix 'a\b.txt' --to md` → `a\b.md`；`change-extension ./../a.txt --to md` → `./../a.md`；`change-extension a//b.txt --to md` → `a//b.md`；stdin 空记录继续并贡献退出码 3；`change-extension a.txt --read0 --to txt` → 2；`change-extension a.txt --json -0 --to txt` → 2。

**命令面联动（维护约定触发）**：`completion` 三份模板加入 `change-extension` 与专属 `--to`。该 `--to` 是自由扩展名，**不得**复用 `convert --to` 的 `windows|unix|wsl` 枚举。`man` roff 模板同步加入本命令。`Read0Applicable` 白名单加入 `change-extension`。命令面守护测试的子命令断言数由 17 增为 18。新增 `ChangeExtensionResult` 登记 `PathxJsonContext`。

## 3. 退出码表

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 含 `same` 判定为"相同"、`isabs` 判定为"绝对"；`relative --base` 回退输出绝对路径（v0.3，回退非错误）；v0.4 `man` 成功输出、`--read0` 空流 0 条记录；v0.5 `join` 拼接成功；v0.6 `dirname` 提取成功、`is-under` 判定为"是 under"；v0.7 `commonpath` 计算出公共目录；v0.8 `change-extension` 替换或删除扩展名成功 |
| 1 | 结果为否 | `same` 不同；`isabs` 相对；`relative` 跨根无相对路径（含 `--base` 下 from/to 跨根）；v0.6 `is-under` 判定为"不是 under"；v0.7 `commonpath` 无公共目录（`no_common_path`） |
| 2 | 用法错误 | 未知子命令、缺少必需参数、非法 flag；互斥选项组合（`same --physical --ci`、`resolve -P -L`、`quote --shell cmd --raw`、v0.3 `-0 --json` 并用）；向不适用命令传 `--as`/`-0`/`--json`（§2.4 矩阵）；v0.3 `completion` 缺失/不支持的 shell 名、`basename --strip` 空值或重复传入；v0.4 非批处理或不适用命令传 `--read0`、`man` 多余参数或不适用选项（§2.6 矩阵）；v0.5 `join` <2 段、`--as` 非法值、传入 `--read0`（§2.7）；v0.6 `dirname` `--as` 非法值、非批处理传 `--read0`；`is-under` 缺少 `--base`、`--as` 非法值、非批处理传 `--read0`（§2.8）；v0.7 `commonpath` <2 条、非 `-` 传 `--read0`、`--as` 非法值（§2.9）；v0.8 `change-extension` 缺少 `--to`、非批处理传 `--read0`、`--as` 非法值 |
| 3 | 输入无效 | 路径含非法内容/为空（含 v0.3 `relative --base` 的空 base、v0.4 `--read0` 的空记录、v0.5 `join` 的空段、v0.6 `dirname`/`is-under` 的空路径、v0.7 `commonpath` 空路径或混用绝对/相对、v0.8 `change-extension` 空路径或非法扩展名 `invalid_extension`）、不支持的转换组合、非 file URI、非法 URI 编码、符号链接循环、cmd 下不可引用（含换行） |
| 4 | 资源不存在 | `resolve` / `same --physical` 的路径（含中间组件、悬空链接目标）不存在 |
| 5 | 权限不足 | `resolve` / `same --physical` 遇到无权访问的中间目录 |
| 124 | 超时 | （预留，无长耗时操作） |

10-63 自定义段：**暂无占用**。v0.1 实际可能出现的退出码仅 0 / 1 / 2 / 3；v0.2 起 `resolve` 与 `same --physical` 可能出现 4 / 5；v0.3 新增命令/选项不引入新退出码（`basename`/`completion` 仅 0/2/3，`relative --base` 沿用 0/1/2/3）；v0.4 同样不引入新退出码（`man` 仅 0/2；`--read0` 不改变各命令既有退出码集合，空记录复用 3）；v0.5 同样不引入新退出码（`join` 仅 0/2/3；CanonicalRootKey 修正不改变退出码语义，仅改变 `same`/`relative` 在特定 UNC 边界下的判定结果）；v0.6 同样不引入新退出码（`dirname` 仅 0/2/3；`is-under` 仅 0/1/2/3）；v0.7 同样不引入新退出码（`commonpath` 仅 0/1/2/3，复用 1 表达 `no_common_path`）。v0.8 同样不引入新退出码（`change-extension` 仅 0/2/3；`invalid_extension` 复用退出码 3）。

## 4. JSON 输出

### 4.1 Envelope（单路径调用）

```json
{
  "tool": "pathx",
  "version": "0.8.2",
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
  "version": "0.8.2",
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
| `relative` | `from`, `to`, `relative`, `base`(string\|null), `fell_back_to_absolute`(bool\|null)（后两字段 v0.3 新增，未传 `--base` 时语义上为 `null` 且在 JSON 输出中省略字段；缺失字段与 `null` 等价，旧消费方字节不变，向后兼容，§2.4） |
| `split` | `input`, `kind`, `root`, `dir`, `components[]`, `file_name`, `stem`, `extension`, `extensions[]`（不适用的字段为 `null`；`file_name` 存在但无扩展名时 `extensions` 为 `[]`，切分规则见 §2.2 split） |
| `isabs` | `input`, `absolute`(bool), `kind`（§2.3 isabs） |
| `same` | `a`, `b`, `mode`("lexical"\|"physical"), `ignore_case`(bool\|null), `same`(bool), `resolved_a`, `resolved_b`（§2.3 same） |
| `resolve` | `input`, `resolved`, `mode`("physical"\|"logical"), `is_symlink`(bool)（§2.3 resolve） |
| `convert` | `input`, `to`, `converted`（§2.3 convert） |
| `uri` | `input`, `direction`("encode"\|"decode"), `uri`, `path`（两方向统一 schema，不适用字段为 `null`，§2.3 uri） |
| `quote` | `input`, `shell`, `raw`(bool), `quoted`（§2.3 quote） |
| `basename` | `input`, `basename`, `suffix`(string\|null), `stripped`(bool\|null)（v0.3，§2.4 basename） |
| `completion` | 不适用（脚本工件输出，`--json` 显式传入 → 退出码 2，§2.4） |
| `man` | 不适用（文档工件输出，`--json` 显式传入 → 退出码 2，v0.4，§2.6） |
| `join` | `segments`(string[]), `result`（v0.5，§2.7） |
| `dirname` | `input`, `dirname`（v0.6，§2.8） |
| `is-under` | `input`, `base`, `or_self`(bool), `is_under`(bool), `resolved_input`, `resolved_base`（v0.6，§2.8） |
| `commonpath` | `paths`(string[]), `common`（v0.7，§2.9；stdin `-` 仍为单条 envelope，不是 JSONL） |
| `change-extension` | `input`, `path`（v0.8，§2.10；stdin `-` 为 JSONL） |

### 4.3 错误码（error.code）

| 错误码 | 退出码 | 产生命令 | 说明 |
|--------|--------|----------|------|
| `invalid_path` | 3 | 全部（quote 除外，空输入合法） | 空路径等无法处理的输入 |
| `no_relative_path` | 1 | `relative` | 跨盘符 / 不同 UNC 根 |
| `no_common_path` | 1 | `commonpath` | 跨根或相对路径无公共组件（v0.7，§2.9） |
| `invalid_extension` | 3 | `change-extension` | `--to` 非空且含 `.`、`/` 或 `\`（v0.8，§2.10）。空字符串不是非法值，表示删除 |
| `unsupported_conversion` | 3 | `convert` | 不可转换组合（§2.3 转换规则表） |
| `not_file_uri` | 3 | `uri --decode` | 非 `file:` scheme |
| `invalid_uri` | 3 | `uri --decode` | 非法百分号编码、含 NUL、含 query/fragment |
| `unquotable` | 3 | `quote` | 目标 shell 无法安全表达（如 cmd + 换行符；`--raw` + 换行/回车，bash/powershell 续行符语义） |
| `symlink_loop` | 3 | `resolve`、`same --physical` | 符号链接循环 |
| `not_found` | 4 | `resolve`、`same --physical` | 路径（含中间组件、悬空链接目标）不存在 |
| `permission_denied` | 5 | `resolve`、`same --physical` | 无权访问中间目录 |

触碰文件系统的两命令（`resolve`、`same --physical`）的 error.code 枚举固定为：`invalid_path` / `symlink_loop` / `not_found` / `permission_denied`，不引入其他值。

v0.3 **不新增 error.code**：`basename` 与 `relative --base` 仅复用 `invalid_path`（空路径/空 base）与既有 `no_relative_path`；`completion` 的失败全部是用法错误（退出码 2，不进 JSON envelope）。

v0.4 **同样不新增 error.code**：`--read0` 的空记录复用 `invalid_path`（各命令既有空输入语义，§2.6）；`man` 的失败全部是用法错误（退出码 2，不进 JSON envelope）。JSON envelope / JSONL 形态与全部既有 result schema 字节级不变（§10 兼容性红线）。

v0.5 **同样不新增 error.code**：`join` 仅复用 `invalid_path`（空段）；用法错误（<2 段、`--as` 非法值、`--read0`）为退出码 2，不进 JSON envelope；CanonicalRootKey 修正不引入新 error.code，仅改变 `same`/`relative` 在特定边界下的判定结果。JSON envelope 结构与全部既有 result schema 字节级不变（§10 兼容性红线）。

v0.6 **不新增既有命令的 error.code**：`dirname` 与 `is-under` 仅复用 `invalid_path`（空路径）；用法错误为退出码 2，不进 JSON envelope；`is-under` 判定为 false 时 ok=true、退出码 1（合法判定而非错误，同 `isabs`/`same` 既有模式）。JSON envelope 结构与全部既有 result schema 字节级不变（§10 兼容性红线）。

v0.7 **新增 error.code `no_common_path`**（仅 `commonpath`，退出码 1）：跨根或相对路径无公共组件。混用绝对/相对与空路径仍复用 `invalid_path`。既有命令的 result schema 与 error.code 枚举不变；envelope `version` 升至 `0.7.0`（允许的 golden 例外，§10）。

v0.7.1 **不新增 error.code、不新增退出码、不改命令面**：POSIX 实现定义根 `//` 的大小写比较固定为 Ordinal（§2.3）。envelope `version` 升至 `0.7.1`（允许的 golden 例外）。

v0.8 **新增 error.code `invalid_extension`**（仅 `change-extension`，退出码 3）：非空 `--to` 含 `.`、`/` 或 `\`。空路径仍复用 `invalid_path`。既有命令的 result schema 与 error.code 枚举不变；envelope `version` 升至 `0.8.0`（允许的 golden 例外，§10）。

## 5. 平台与编码规则

- Windows 路径解析支持：盘符（`C:\`）、UNC（`\\server\share`）、长路径前缀（`\\?\`，输出时保留）、正反斜杠混用输入
- 所有输入按 UTF-8 处理；输出 URI 时按 RFC 8089 + RFC 3986 百分号编码
- 词法子命令在任何平台上都能处理任何风格的路径（在 Linux 上也能 normalize / convert / uri Windows 路径），解释规则可用全局 `--as` 强制（适用矩阵见 §2.4）；仅 `resolve`、`same --physical`、`absolute`/`uri`/`same`/`relative --base` 的 cwd 依赖受当前平台约束

## 6. 非目标

- ❌ 不做 glob / 通配符展开（`*`、`?` 视为普通字符）
- ❌ 不做环境变量展开（`%VAR%`、`$VAR`、`~` 均视为字面量）
- ❌ 不做文件内容与元数据操作（大小、时间戳、哈希——那是 sizex / hashx 的领域）
- ❌ 不做批量重命名或任何写文件系统的操作
- ❌ 除 `resolve` 与 `same --physical` 外，不验证路径存在性
- ❌ 不处理 `file:` 之外的 URI scheme
- ❌ 不做 shell 补全脚本与 man 手册页以外的 shell 深度集成（v0.3 `completion` 与 v0.4 `man` 均为该条豁免的静态文档/脚本工件本身，非深度集成）
- ❌ **不做 AI 增强层（v0.3 用户决断，永久性非目标）**：pathx 是确定性、可组合的纯路径工具，conventions §12 的 AI 增强层对本工具不启用（非"未配置模型时可用"的弱约束，而是明确不做）
- ❌ fish / nushell 补全脚本不做，长期候选不排期（v0.4 终局裁决，§2.6 去向表）
- ❌ mixed 格式、DOS 8.3 短名生成、`--stream`、Docker 路径集成均已终局否决；`--validate` 长期候选不排期（理由见 §2.6《对标遗留项最终去向》）；`dirname`/`is-under` 已纳入 v0.6（§2.8）；`commonpath` 已纳入 v0.7（§2.9）；`with-suffix` 已由 v0.8 `change-extension` 兑现（§2.10，纯词法，不做真实重命名）；本工具不做 `with-name`、不做 glob
- ❌ **`is-under` / `commonpath` 不是文件系统安全边界**：纯词法结果；符号链接 / junction / 8.3 短名 / 卷大小写 / TOCTOU 均可绕过，不得当 jail、chroot 或授权检查使用

## 7. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Pathx/`（项目结构；测试在 `xutils-dotnet/tests/Pathx.Tests/`，公共库 `shared/XUtils.Cli/` 待第三个工具完成后才提取）
- 依赖预期：`System.CommandLine`（命令解析）、`System.Text.Json`（JSON 轨）；人类轨着色可选 `Spectre.Console`；**词法核心零额外依赖**——不直接依赖 `Path`/`Path.GetFullPath` 的平台相关行为，自建解析以保证任意平台处理任意风格路径
- 词法核心纯函数化（`static` 纯方法，`string -> Result`），与 I/O、cwd、平台检测完全隔离，便于在任意平台单测全部路径风格
- 命令级测试：xUnit，人类轨与 `--json` 轨双覆盖；当前实践为手写 golden 字符串断言（`Verify` snapshot 为推荐形态之一，两者均满足 conventions §6 双轨契约要求）；`--help` 中每条示例均有对应测试
- v0.2 实现要点：
  - `isabs` / `same`（词法）/ `convert` / `uri` / `quote` 的核心仍为纯函数（复用 `PathLexical` 的根拆分与比较原语，新增逻辑同样 `string -> Result` 零 I/O）
  - `resolve` 与 `same --physical` 的文件系统访问隔离到独立类（如 `PathPhysical`）：.NET API 优先（`FileSystemInfo.ResolveLinkTarget` / `Path.GetFullPath`）；Windows 真实大小写 / 8.3 展开 / FileID 需 P/Invoke（`GetFinalPathNameByHandle` / `GetFileInformationByHandle`，AOT 兼容，`DllImport`/`LibraryImport` 均无反射）；测试用临时目录 + 真实符号链接（Windows 下无管理员权限时 junction 替代，无法创建则 skip 并标注原因）
  - 新增 result 类型逐个登记 `PathxJsonContext`（源生成，conventions §9.1）
- v0.3 实现要点（已实现）：
  - `basename` 与 `relative --base` 复用 `PathLexical` 纯函数原语（根拆分、逐组件前缀比较）；`--strip` 为末组件的字面 Ordinal 操作，零 I/O
  - `-0` 在输出层统一实现：人类轨 writer 的记录终止符参数化（`\n` | `\0`），各命令逻辑不感知；与 `--json` 的互斥校验在解析层统一处理
  - `completion` 三份模板为嵌入常量字符串（bash/zsh/pwsh）；**命令面守护测试**枚举命令树全部子命令名/选项名/枚举值，断言三份模板逐一包含（§2.4 completion 维护约定）
  - 新增 `BasenameResult` 登记 `PathxJsonContext`；`RelativeResult` 扩展 `base`/`fell_back_to_absolute` 字段
  - 必测：§2.4 各命令边界用例逐条、`-0 --json` 互斥退出码 2、全量适用矩阵逐命令验证、`--help` 新增示例逐条对应测试（示例即契约）
- v0.4 实现要点（已交付）：
  - `--read0` 在 stdin 读取器层统一实现：批处理读取器的记录终止符参数化（行协议 | NUL 协议），与 v0.3 `-0` 输出层参数化同构，各命令逻辑不感知；NUL 协议下按字节流读取（不经 `Console.In.ReadLine`，避免换行预切分与 CR 剥离），UTF-8 解码在记录切分后逐记录进行；"仅批处理合法"校验在解析层统一处理（同 `-0 --json` 互斥的实现位置）
  - `man` roff 模板为嵌入常量字符串（同 completion 模式）；`.TH` 版本串与 `JsonOut.ToolVersion` 同源（拼接而非硬编码，守护测试断言一致性）；`ManGuardTests` 断言见 §2.6
  - `completion` 三份模板同步加入 `man` 子命令（命令面变更维护约定，既有守护测试自动报警）
  - 无新增 result 类型，`PathxJsonContext` 不变；无新增外部依赖
  - 必测：§2.6 各裁决边界用例逐条（`--read0` 记录切分/空记录/不剥 CR/组合矩阵、`man` 守护与不适用选项）、13 命令全量适用矩阵逐命令验证、`--help` 新增示例逐条对应测试（示例即契约）；另见 §7.1《v0.4 边界测试强化必测清单》
- v0.5 实现要点（已交付）：
  - `join` 复用 `PathLexical` 的规范化核心（与 `normalize` 同一套纯函数原语，零 I/O）；组合逻辑为**结构化**而非裸字符串拼接（§2.7「拼接规则」）：只对第一段 `SplitRoot` 一次，`root` 不再参与后续词法解析，其余各段经 `CollapseSegments`/`FoldInto` 折叠进同一组件列表后由 `Render` 输出，实现增量仍极低（不另造第二份折叠规则）
  - `SplitRoot` 入口对空串加守卫：退化输入（如裸 `\\?\` 前缀）会递归到空串，无守卫则 `input[0]` 越界抛 `IndexOutOfRangeException`——它不是 `PathxException`，会逃出 `CommandRuntime` 的错误通道而违反 §3 退出码宪法；守卫后一律返回确定的 `(null, "")`
  - CanonicalRootKey 修正：**裸** server-only UNC 根的尾分隔符在输入 CanonicalRootKey 时剥离（修正位置是比较键函数本身，拆根逻辑 `SplitUncRoot` 不变）；任何 `\\?\` 前缀形态（root 以 `\\?\` 开头者，结构性前缀，与拆根同源）**显式排除**、原样返回键（§2.3 裁决边界）；仅影响 `same`/`relative` 的比较键，不改变 `normalize`/`split` 的输出逻辑
  - 新增 `JoinResult` 登记 `PathxJsonContext`（源生成，conventions §9.1）；字段为 `segments`(string[]) + `result`(string)
  - `completion` 三份模板同步加入 `join` 子命令；`man` roff 模板同步加入 `join`（命令面变更维护约定，既有守护测试自动报警）
  - 无新增外部依赖
  - 必测：§2.7 各边界用例逐条（含首段纯根组）、`join` 退化输入不裸崩（`'\' '?\'` 双风格 + JSON 轨）、14 命令全量适用矩阵逐命令验证、`--help` 新增示例逐条对应测试（示例即契约）、`same`/`relative` 的 `\\server` vs `\\server\` UNC 边界用例与 `\\?\` 前缀排除项护栏（§7.1）
- v0.6 实现要点（已交付）：
  - `dirname` 复用 `PathLexical` 的 `SplitRoot` + `CollapseSegments` + `Render` 纯函数原语（与 `split` 的 dir 计算同源，零 I/O）；算法为“拆根 + 折叠组件 + 去掉最后一个组件 + 渲染”，无组件时输出根或 `.`
  - `is-under` 复用 `AbsoluteParts` + `RootsEqual` + 逐组件前缀比较（与 `relative --base` 的 under 判定同源）；大小写策略复用 `IsWindowsStyleRoot`（与 `same` 一致）；`--or-self` 为组件数相等时额外判定
  - 新增 `DirnameResult`、`IsUnderResult` 登记 `PathxJsonContext`（源生成，conventions §9.1）
  - `completion` 三份模板同步加入 `dirname`/`is-under`；`man` roff 模板同步加入 `dirname`/`is-under`（命令面变更维护约定，既有守护测试自动报警）
  - `Read0Applicable` 白名单加入 `dirname`/`is-under`（两者首参数均为 `Argument<string>`，`is-under` 的 `--base` 是 Option 不占 Arguments[0]）
  - 无新增外部依赖
  - 必测：§2.8 各边界用例逐条（dirname 7 个规格示例 + 边界；is-under 跨根/UNC/归一化/or-self/空输入）、`--help` 新增示例逐条对应测试（示例即契约）、16 命令全量适用矩阵逐命令验证、命令面守护测试子命令数 14→16
- v0.7 实现要点（已交付）：
  - `commonpath` 复用 `PathLexical` 的 `SplitRoot` + `CollapseSegments` + `RootsEqual` + `Render`（零 I/O、不读 cwd）；混用绝对/相对抛 `invalid_path`，跨根或相对无公共组件抛 `no_common_path`
  - stdin `-` 走 `CommandRuntime.ReadAllStdinRecords` 聚合一次，`RunSingle` 产出一条 envelope（不是 JSONL）
  - 新增 `CommonPathResult` 登记 `PathxJsonContext`；`PathxException.NoCommonPath` 的 `error.code` 为 `no_common_path`
  - `completion` 三份模板同步加入 `commonpath`（无专属选项）；`man` roff 模板同步加入 `commonpath`；`HelpText.ExtraFor` 增加 `commonpath` 分支
  - `Read0Applicable` 对 `commonpath` 特殊处理：仅当路径参数数组长度为 1 且值为 `-`
  - 无新增外部依赖；本版不做 `with-name` / glob
  - 必测：§2.9 词法矩阵（Unix `/usr`、Windows 盘符、UNC 同 share/不同 share、混用 abs/rel、`foo`+`bar`、大小写拼写取首条、尾部分隔符、`..` 折叠、`.`+`foo/..`）、`--help` 三条示例、JSON envelope、stdin 聚合非 JSONL、`--read0`、<2 条→2、空路径→3、`-0`、`--json -0`→2、非 `-` 传 `--read0`→2、命令面守护 16→17
- v0.8 实现要点（本版）：
  - `change-extension` 只改末组件。非根先剥尾部分隔符；纯根与末组件 `.` / `..` 不追加扩展。扩展名切分复用 `SplitExtensions`，不 Trim、不消除尾点
  - 重建路径时禁止 `Normalize` / `Split` / `CollapseSegments`。前缀中的 `.`、`..` 与重复分隔符原样保留，只按 `--as` 替换分隔符字符。根边界用 `SplitRoot` + `NormalizeRootSeparators`
  - 零文件系统 I/O。非法 `--to` 在读 stdin 之前以 `invalid_extension` 失败一次
  - 新增 `ChangeExtensionResult`（`input`、`path`）登记 `PathxJsonContext`；`PathxException.InvalidExtension`
  - `completion` 三份模板加入 `change-extension`；其 `--to` 不复用 `convert` 的风格枚举。`man` / `HelpText` 同步。`Read0Applicable` 白名单加入 `change-extension`
  - 无新增外部依赖
  - 必测：隐藏文件、多点名、尾点、无扩展、Unicode、根/UNC/盘符相对、混合分隔符、`--as unix` 反斜杠字面量、`./`/`../` 前缀不折叠、空 `--to` 的真实 argv、非法扩展名、stdin 空记录、`--read0`/`-0`/`--json` 组合、每条 `--help` 示例、命令面守护 17→18
- 必测跨平台用例：正反斜杠混用、UNC、`\\?\` 前缀、Unicode（中文/空格/引号）路径、前导 `..`、根之上的 `..`、盘符大小写；v0.2 追加：§2.3 各命令边界用例清单逐条覆盖、互斥选项组合退出码 2、`--as` 适用矩阵逐命令验证
- 发布：Native AOT 单文件（`PublishAot`，win-x64 优先，见 §9），符合"非重装化"单文件目标

### 7.1 v0.4 边界测试强化必测清单（不改功能行为，仅声明必测项）

以下清单为 v0.4 实现阶段必须补齐的边界断言；**全部预期行为由既有词法规则推导，不引入任何新行为**——若实现与预期不符属实现 bug，不得以改规格方式"修复"：

| 类别 | 必测用例 | 预期行为与依据 |
|------|----------|----------------|
| emoji / 代理对路径 | `normalize "😀/a/../b"`、`split "C:\📁\file.🌟.txt"`、`basename "👨‍👩‍👧.txt" --strip .txt`（ZWJ 序列） | 词法层把非分隔符字符一律当作不透明字符序列（§5 UTF-8 处理）：代理对/ZWJ 不拆分、不正规化、原样回写；`extensions` 切分仅按 `.` 字符（§2.2），emoji 不影响切分 |
| NFC/NFD 不做规范化（显式断言） | NFC `é`（U+00E9）与 NFD `é`（U+0065 U+0301）的同形路径：`normalize` 各自原字节回写；`same`（词法）判 different；`basename --strip` NFC 后缀不匹配 NFD 末组件 | 词法比较为 Ordinal/OrdinalIgnoreCase 码位比较（§2.3 same、§2.4 basename），不含 Unicode 规范化；与 macOS HFS+ 等文件系统行为的差异属物理层职责，词法层显式不接管 |
| 超长路径（>260） | 300+ 字符盘符路径的 `normalize`/`split`/`isabs`；含 `..` 折叠后仍 >260 | 纯词法字符串操作无 MAX_PATH 概念（§1 不触碰文件系统；自建解析不经 Win32 API，§7）：结果与短路径同规则，不截断不报错 |
| 超长路径（>32767） | 40000+ 字符路径的 `normalize` 与 stdin 批处理单记录 | 同上：无 NT 路径长度上限概念，线性处理正常返回（性能非断言目标，仅正确性）；`\\?\` 前缀路径同规则（§5 前缀保留） |
| 仅空白字符组件 | `normalize "a/ /b"`（空格组件）、`basename "a/　"`（全角空格）、`split " "`、`isabs " "` | 空白不是分隔符也不是空：" " 是合法组件（不同于空字符串 → invalid_path 的既有裁决），原样保留不修剪；Windows API 的尾随空格/点剪裁是物理层行为，词法层不模拟 |
| UNC 边界补充 | `\\server`（无 share）的 `split`/`isabs`/`normalize`；`\\server\share` 恰为根；`//server/share/x` 正斜杠 UNC 的 `same` 与 `convert --to windows`；`\\?\UNC\server\share` 的 `isabs`/`split` | 既有拆根规则（实现 `SplitUncRoot`：share 缺失时 server 单独成根）：`\\server` → `kind=unc`、`root=\\server`、组件空；根之上 `..` 吸收（§2.2）；分隔符风格不影响 `same` 同一性（§2.3） |
| UNC server-only 根同一性（v0.5） | `same "\\\\server" "\\\\server\\"`（词法模式）；`relative "\\\\server\\a" "\\\\server\\b"`（跨尾分隔符形式） | v0.5 CanonicalRootKey 裁决（§2.3）：**裸** `\\server` 与 `\\server\` 视为同一根 → `same` 判定 same（退出码 0）；`relative` 不报 `no_relative_path`，正常计算相对路径；`resolved_a`/`resolved_b` 可能不同（既定裁决而非缺陷） |
| `\\?\` 前缀排除项（v0.5 裁决边界） | `same '\\?' '\\?\'`；`same '\\?\UNC\server' '\\?\UNC\server\'`；上述两对的 `relative`；核心级 `CanonicalRootKey` 键相异断言 | §2.3 裁决**只**覆盖裸 server-only UNC 根：任何 `\\?\` 前缀形态显式排除、保持 v0.4 行为 → 两对均 different（退出码 1）、`relative` 均 `no_relative_path`（退出码 1）；同时必验目标修复不被误伤（`\\server` vs `\\server\` 仍 same，退出码 0）与 `\\?\` 前缀下既有键归一（大小写、`\\?\C:` → `\\?\C:\`）不变 |
| 盘符相对形式交叉 | `C:foo` 的 `split`/`normalize`/`absolute`（已有 isabs 用例，补齐其余命令） | v0.1 既定行为：`C:` 解释为根 `C:\`（§2.3 isabs 裁决记录），各命令一致 |
| 控制字符路径 | 含 `\t`、`\x1b`（ESC）的路径的 `normalize`/`quote`/`uri` | 词法层透明传递；`uri` 按 RFC 3986 百分号编码（`\t` → `%09`）；`quote` 按各 shell 引用规则（非换行/回车控制符不触发 unquotable） |

清单定位：上表是**断言强化**而非行为变更——全部预期均由 §2.1–§2.5/§5 既有规则推导；测试落地位置为 `Pathx.Tests` 新增 V4 边界用例类（命名对齐既有 `PathV2Tests`/`PathV3Tests` 惯例）。

### 7.2 架构分层（v0.4.0 后的内部重构）

**定位：纯内部结构调整，行为零变化**——命令面、输出文本、退出码、JSON schema 与测试断言全部不变，仅调整源文件的物理组织。分层标准的通用定义见 [conventions.md §14](../conventions.md)（C# 工具线分层布局标准），本节只记录 pathx 的落地形态。

`xutils-dotnet/src/Pathx/` 为“`Program.cs` 入口 + 四层目录”布局：

| 层 | 文件 | 职责 |
|----|------|------|
| 入口 | `Program.cs`（百行量级） | 命令树装配、解析错误输出、`--help`/`-V` 短路、全局校验调度；不含业务逻辑 |
| `Cli/` | `GlobalOptions`、`RunContext`、`CommandRuntime`、`CliValidation`、`ConsoleMode`、`HelpAction` | 运行支撑：全局选项、运行上下文、单条/批处理骨架、解析级组合校验（`-0`×`--json` 互斥、`--read0` 仅批处理）、颜色检测、帮助包装 |
| `Cli/Commands/` | 18 个命令类（normalize … change-extension 各一文件） | 每命令 `internal static class XxxCommand` + `public static Command Build(GlobalOptions)` + `public const string Examples` |
| `Core/` | `PathLexical`、`PathPhysical`、`PathConvert`、`PathQuote`、`PathUri`、`PathxException`、`ExitCodes` | 纯函数核心与异常/退出码，不依赖 System.CommandLine（§7“词法核心纯函数化”的物理体现） |
| `Output/` | `Results`、`JsonOut` | 双轨同源的 Result 类型与 `PathxJsonContext` 源生成序列化 |
| `Docs/` | `HelpText`、`CompletionScripts`、`ManPage` | `--help` 附加段落门面、三份补全模板、roff 模板（均为编译期常量） |

关键裁决（完整论据见 conventions §14.2–§14.3）：

- 示例文本就近维护在命令类的 `Examples` 常量，`Docs/HelpText` 退化为 `const` 转发门面（编译期折叠，不产生第二份示例文本）
- 不引入 `ICommand` 接口 / `BaseCommand` 抽象基类 / 运行时注册表——静态类 + `Build` 方法在 AOT 下零反射、调用链可静态追踪
- 目录不映射命名空间，全部文件保持 `namespace Pathx;`，因此 `Pathx.Tests` 零改动，重构前后测试全绿即行为不变的证据
- `man`/`completion` 维持静态模板 + 守护测试（`ManGuardTests` / `CompletionGuardTests`），不做运行时生成

新增子命令的联动修改面（注册、`Examples`、Results + `JsonSerializable`、三份文档工件、守护与 golden 测试、`--read0` 白名单）按 conventions §14.4 执行，同一清单以注释形式固定在 `Program.BuildRootCommand` 处。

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

### 9.1 多平台交付策略（v0.3 定稿）

目标 RID 矩阵：`win-x64`（首要）/ `linux-x64` / `osx-arm64`（与 conventions §7/§9.2 一致）。

现实约束：Native AOT 不支持交叉编译（conventions §9.2），本机为 Windows，无法在本地产出或验证 linux-x64 / osx-arm64 产物。

**交付方式裁决：仓库提供 GitHub Actions workflow 文件 + 本地仅验证 win-x64**：

- 仓库提供 `.github/workflows/release-dotnet.yml`，按 conventions §11.1 三平台矩阵骨架实例化，由 `<tool>-v*` 标签推送触发（如 `pathx-v0.3.0`），各 runner 上执行 `dotnet publish -r <rid>` + `--version`/`--help` 冒烟（conventions §11.2）后上传 Release 产物
- **本版仅"提供配置，不在本地验证多平台产物"**：workflow 待仓库推送远端后生效；本地交付验证范围限 win-x64 AOT 发布 + 冒烟 + 体积预算对照（conventions §9.3）
- 替选方案否决记录：本地 Docker/WSL 编译 linux-x64 可行但 osx-arm64 无解，且引入本机环境依赖，CI 矩阵一次覆盖三平台更简单；等待 .NET 官方交叉 AOT 无时间表，不作依赖
- linux-x64 / osx-arm64 产物的冒烟验证（`--version`/`--help`）在 CI 对应 runner 上执行，不计入本地交付门禁

### 9.2 man 页发布产物（v0.4 定稿）

**裁决：`pathx.1` 加入 GitHub Release 产物**。理由：成本极低（CI 各 runner 已持有刚冒烟验证过的二进制，一条重定向命令即得产物）；包管理器封装（Homebrew formula / deb 打包等场景）惯例从 Release 直接取 man 页而非运行二进制生成；与方案 b 不矛盾——单一事实来源仍在二进制内（`pathx man`），Release 中的 `pathx.1` 只是 CI 执行该命令的导出件，不存在第二份手维护源。

`release-dotnet.yml` 变更（v0.4 实现阶段落地）：

- 仅在 `linux-x64` job 上新增一步：`./publish/linux-x64/pathx man > dist/pathx.1`，随既有 `gh release upload` 一并上传——man 页内容平台无关（守护测试保证与命令面同源），三平台各传一份是冗余；选 linux runner 因 man 页的主消费场景在 Linux，且可顺带 `man -l` 可解析性冒烟（`groff` 预装）
- 产物命名：`pathx.1`（不带版本号——安装目标文件名固定为 `man1/pathx.1`，版本信息在 `.TH` 行内）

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

### v0.3 交付状态（已发布）

- 本文档 §2.1（`-0/--zero`）/ §2.4（`basename`、`relative --base`、`completion`、全量适用矩阵）/ §9.1（多平台 AOT 交付策略）为 v0.3 定稿规格，所有裁决点均已留裁决理由记录；实现与测试已交付，合入 master 并以 `pathx-v0.3.0` 打标签发布
- v0.1/v0.2 已定稿契约无任何变更；`relative` 的 result schema 为向后兼容扩展（新字段未传 `--base` 时语义上为 `null` 且在 JSON 输出中省略，缺失与 `null` 等价，§2.4）
- 实现阶段注意事项（均已落实）：命令面守护测试与三份补全模板同步交付（§2.4 completion 维护约定）；`.github/workflows/release-dotnet.yml` 为仓库级共享文件，本地不验证多平台产物（§9.1）；`--help` 新增示例逐条配测试（示例即契约）

### v0.4 交付状态（已发布）

- 本文档 §2.6（`--read0`、`man`、适用矩阵、对标遗留项最终去向）/ §7.1（边界测试强化必测清单）/ §9.2（man 页发布产物）为 v0.4 定稿规格；实现与测试已交付，合入 master 并以 `pathx-v0.4.0` 打标签发布
- **机器轨兼容性红线**：v0.1–v0.3 已定契约字节级不变——不传 `--read0`、不调 `man` 时，全部既有命令的人类轨输出、JSON envelope/JSONL 字节序列、退出码、error.code 枚举与既有测试 golden 断言全部不变

### v0.5 交付状态（已发布）

- 本文档 §2.7（`join`）/ §2.3（CanonicalRootKey UNC 边界裁决）/ §2.6（14 命令全量适用矩阵扩展、对标遗留项去向更新）/ §7.1（UNC server-only 根同一性必测项）为 v0.5 定稿规格，所有裁决点均已留裁决理由记录；实现与测试已交付，合入 master 并以 `pathx-v0.5.0` 打标签发布
- **机器轨兼容性红线**：v0.1–v0.4 已定契约不变——不调 `join` 时，全部既有命令的人类轨输出、JSON envelope/JSONL 字节序列、退出码、error.code 枚举与既有测试 golden 断言全部不变
- 实现阶段注意事项（均已落实）：`completion` 三份模板同步加入 `join`；`man` roff 模板同步加入 `join`；新增 `JoinResult` 登记 `PathxJsonContext`；`--help` 新增示例逐条配测试（示例即契约）

### v0.6 交付状态（已发布）

- 本文档 §2.8（`dirname`、`is-under`）/ §2.6（16 命令全量适用矩阵扩展、对标遗留项去向更新）为 v0.6 定稿规格，所有裁决点均已留裁决理由记录；实现与测试已交付，合入 master 并以 `pathx-v0.6.0` 打标签发布
- **机器轨兼容性红线**：v0.1–v0.5 已定契约不变——不调 `dirname`/`is-under` 时，全部既有命令的人类轨输出、JSON envelope/JSONL 字节序列、退出码、error.code 枚举与既有测试 golden 断言全部不变；v0.6 不新增也不修改任何既有 result schema 字段、不新增 error.code、不新增退出码（§3/§4）；既有测试在 v0.6 实现后必须全部原样通过（允许的唯一例外：命令面守护测试因新增 `dirname`/`is-under` 子命令而更新断言集，§2.8 命令面联动）
- 实现阶段注意事项：`completion` 三份模板同步加入 `dirname`/`is-under`；`man` roff 模板同步加入 `dirname`/`is-under`；新增 `DirnameResult`/`IsUnderResult` 登记 `PathxJsonContext`；`Read0Applicable` 白名单加入 `dirname`/`is-under`；`--help` 新增示例逐条配测试（示例即契约）

### v0.7 交付状态（已发布）

- 本文档 §2.9（`commonpath`）/ §2.8 与 §6（`is-under` 非安全边界声明）/ §2.6（17 命令全量适用矩阵）为 v0.7 定稿规格；实现与测试已交付，合入 master 并以 `pathx-v0.7.0` 打标签发布
- **机器轨兼容性红线**：v0.1–v0.6 已定契约不变——不调 `commonpath` 时，全部既有命令的人类轨输出、JSON envelope/JSONL 字节序列、退出码、既有 error.code 枚举不变；允许的唯一 golden 例外是 envelope `version` 从 `0.6.0` 升至 `0.7.0`。v0.7 新增 `no_common_path`（仅 `commonpath`）
- 本版不做 `with-name`、不做 glob、不 push
- 实现阶段注意事项：`completion`/`man`/`HelpText` 六项联动；`Read0Applicable` 对 `commonpath` 的 `-` 聚合特殊处理；新增 `CommonPathResult` 登记 `PathxJsonContext`

### v0.7.1 交付状态（已发布）

- 无新子命令、无新 flag。POSIX 实现定义根 `//` 按 Unix 规则 Ordinal 比较大小写（§2.3）；`pathx-v0.7.0` 不覆盖
- envelope `version` 升至 `0.7.1`（允许的 golden 例外）。JSON schema、退出码与命令面不变

### v0.8 交付状态（已发布）

- 本文档 §2.10（`change-extension`）/ §2.6（18 命令全量适用矩阵、`with-suffix` 去向）为 v0.8 定稿规格
- **机器轨兼容性红线**：v0.1–v0.7.1 已定命令的 result schema 不变。允许的 golden 例外是 envelope `version` 从 `0.7.1` 升至 `0.8.0`。v0.8 新增 `invalid_extension`（仅 `change-extension`）
- 纯词法，零文件系统 I/O，不做真实重命名。不新增依赖，不改全局规范 / 技能 / CI
- 实现阶段注意事项：`completion` 的 `change-extension --to` 不得复用 `convert --to` 枚举；`man` / `HelpText` / `Read0Applicable` / `ChangeExtensionResult` 六项联动；`--help` 示例逐条配测试

> 仓库实现已对齐本文档 v0.1–v0.8.2；后续任何命令面 / 退出码 / JSON schema 变更须同步更新本设计文档。

### v0.8.1 补丁范围与验收（2026-11-22）

- Windows 标准流固定 UTF-8 无 BOM，恢复既定 Unicode/stdin/stdout/stderr 契约，不修改宿主代码页；同一解析执行函数供进程内回归复用。
- PowerShell 引用按实际解析器处理 U+2018/U+2019/U+201C/U+201D 智能引号与 Unicode 空白，raw 制表符须转义；保留字符内容和既有换行/回车 raw 拒绝。
- **cmd 的适用边界**：含 `%`、`!`、内嵌双引号或 NUL 的字符串以既有 `unquotable` / 3 拒绝，不再生成不可跨上下文可靠消费的形式。其余仅面向 cmd 直接调用遵循 Windows 常规 argv 解析的原生程序；引用字符串末端反斜杠加倍以保留原值。空值仍 `""`；CR/LF 仍拒绝，`--raw` 仍为用法错误2。不适用于 CALL、嵌套/二次展开、批处理参数传递及 cmd 内建命令。§2.3 的规则表与边界用例已同步更新；旧版实际输出保留在本批证据中。
- 四项必需门禁：Windows/普通用户 Linux 全 solution Release、对应平台 Native AOT（零 IL2xxx/IL3xxx，NuGet 审计开启）、指定产物全部帮助例/完整能力与负例/真实 shell argv、原 smoke 独立路径哈希及即时报告保全。macOS 与未实际消费 shell 单列，不改原平台承诺。
- 不新增命令/flag/JSON字段/错误码/依赖，版本0.8.1，旧附注标签保留。所有默认词法命令不新增文件系统访问，change-extension 不重命名，is-under/commonpath 仍不是安全边界。

- Linux 旧版已复现 `resolve` / `same --physical` 对以反斜杠结尾的真实目录错误拼接（not_found/4）；物理拼接改用本机分隔符，POSIX 反斜杠仍是普通字符。该项不改词法命令解释规则。

- 已复现并修复 `--` 后字面 `--as` / `--as=unix` 被误认成全局选项；适用性仅检查解析器认定的选项 token，保留真正显式不适用选项的退出码2。

- Linux 旧版真实 Bash argv 已复现 raw emoji 被拆开UTF-16代理对并变成两个替换字符；按Unicode标量逐个转义，恢复既定Unicode透明传递。PowerShell 解析规则依据 [官方引用规则](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.core/about/about_quoting_rules?view=powershell-7.5)，cmd 边界依据 [官方命令说明](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/cmd)及本批实际消费。

- 本批专属验收器位于 `tests/Pathx.Tests/aot_acceptance.py`，58 条实际帮助示例逐条映射，完整18命令输入/输出矩阵与关键负例，真实shell消费另保留本批工件消费者日志。普通 smoke 明确按本平台目录链接、大小写和原生分隔符断言；保留旧3FAIL/2SKIP，不把夹具/断言纠错误作产品缺陷。

- 第二轮复核已用旧版归档产物复现：默认行协议 `resolve -` 收到含 NUL 的记录会抛出未捕获 ArgumentException/退出1。物理解析入口按已有无效路径契约返回 `invalid_path` / 3；批处理继续后续记录，未新增错误码或改变默认词法命令的透明字符语义。

### v0.8.2 真控制台修复范围与验收（2026-11-23）

- 修复 F02/F03：Windows stdout 与 stderr 各自以 GetConsoleMode 判断真实控制台。控制台使用 WriteConsoleW 输出 Unicode，管道/文件及非 Windows 输出继续使用无 BOM UTF-8；不修改输入/输出代码页、用户 profile 或持久终端设置。stdin 仍按既定 UTF-8 字节流契约读取。
- 采用 [Microsoft WriteConsole 官方接口](https://learn.microsoft.com/en-us/windows/console/writeconsole)；该接口只用于真实控制台，重定向路径继续写流。分块写入处理部分成功与失败，不吞写入错误；Native AOT 使用 LibraryImport 源生成。
- 旧 v0.8.1 CP936 验收仅捕获管道字节，不能证明屏幕显示正确，历史结论由本节纠正。真正屏幕门禁读取 ReadConsoleOutputW 字符单元，有 Unicode 正控制和 CP936 错误字节负控制；错误显示、控制失效、退出码错误、宿主设置变化均失败。
- 同一个 Windows AOT 产物覆盖 CP936/65001、原生/pwsh、帮助/中文结果/中文 stderr、管道/文件/混合重定向、非 ASCII 可执行路径。Linux 保持原全量测试、Release AOT 与黑盒门禁；macOS 本轮未承诺实跑。
- 无新增命令/flag/JSON schema/退出码/依赖，无默认行为取舍；补丁版本 0.8.2。其他 .NET 工具只读扩查，具体修复与独立交付另由总任务负责人记录。

- 补充观察器边界：本机 ReadConsoleOutputW 对直接 WriteConsoleW 的非 BMP 正控制也返回 U+FFFD，不能据此宣称 glyph/字体排版正确。中文仍严格比对原文；含 emoji 的长文本在同一隐藏控制台与独立 Unicode API 参考屏幕逐内容比对。代理对跨 16 KiB 和逐字符写入由可捕获 UTF-16 后端断言，管道/文件精确保留非 BMP Unicode。原失败和正控制证据保留。

## v0.8.3 定稿：真实输入与任务帮助

本版保持18命令、JSON字段/错误码与0/1含义，版本升至0.8.3；不新增子命令或文件副作用。0.8.2已解决Windows真实屏幕输出，本版根据新CONIN$键盘事件基线修复CP936中文输入，不能把新发现混写成旧输出修复失败。

入口在单次CLI生命周期最外层独占调用已父验收的XUtils.Cli.StandardStreams.Run(configureInput:true)：Windows真实stdin按ReadConsoleW读Unicode，重定向与Unix保持无BOM UTF8；stdout/stderr独立按句柄路由，真控制台Unicode、管道/文件UTF8。保留EOF、Ctrl+C、无色规则、原CP/模式与原Console对象；异常仍由既定运行层映射，不将I/O错误当EOF或成功。产品删除重复标准流实现与重复后端单元测试，后端边界由共享组件测试冻结，新增产品真实入口/任务回归不能省略。

两项验收任务：一、normalize规范化单路径/含中文多行stdin，含NUL输入输出、空记录逐条失败继续；二、relative生成相对路径/跨根1/--base回退0，含字面选项路径、Windows与POSIX分隔符。既有多段join/commonpath行为保持，不为多输入盘点重定义单路径命令。completion/man仍原子命令，保留兼容拒绝不适用flag。

F07：根帮助按整理路径、比较定位、转换表示和脚本接入导航；子帮助用当前任务说明和至少两条既有可执行例子。去掉envelope/机器轨与历史版本堆叠，默认退出码说明只保留当前命令的0/1含义及错误类别；完整规范表留设计/man。保留既有示例（追加更可靠示例可行），不为缩短帮助删除实际能力。通过成熟System.CommandLine帮助生成器输出用法/参数，只隐藏当前命令不适用的全局选项并恢复其Hidden状态；解析/校验行为不变。补全三shell同样不建议无效全局选项（脚本文档命令仅给帮助/合法shell），文件位置与枚举按原契约消费，不执行候选。

负例：未知命令/选项、缺参数、--json与NUL互斥、非批处理--read0、字面以减号开头路径用--、空输入/空记录、跨根1与安全边界提示。真实屏幕/输入使用隐藏独立控制台，CP936/65001×native/pwsh与独立路由混合重定向；真CONIN关闭回显、注入中文与EOF/CtrlC，保留事件与原始bytes；UTF8重定向含非BMP/NUL/CtrlZ严格字节验收。非BMPglyph观察器限制继续明确，不改解码假装修好。

除resolve/same --physical外均为词法操作，is-under/commonpath不是文件系统安全边界；既有资源/链接/取消用例必须继续通过。本子任务不ready/Integrate/Release、不改README/版本索引、不push。

标准流异常边界：通过官方InvocationConfiguration关闭默认调用期异常处理器，避免真实断管先打印内部栈再在释放阶段二次诊断；入口统一将IOException映射为1与简洁中文stderr，重定向诊断直接写无BOM UTF8。其他非致命未知故障保持一般失败1，取消与严重运行时故障不转换为成功；本版不增加JSON错误码，因为输出流失败时无法保证结构化结果完整。真实stdout/stderr断管负例与长UTF8/NUL/CtrlZ必须通过。各帮助保留读写失败1含义。

补全消费要求：已选择shell后只建议合法帮助选项，不重复建议第二个shell；这也避免PowerShell原生补全空列表自动回退普通文件的既有行为（官方问题记录 https://github.com/PowerShell/PowerShell/issues/18233 ）。Bash每次回调清空COMPREPLY，不让上次候选污染自由值/无匹配情况。zsh在真实compinit/Tab上下文验证，脚本/文档参数位置仅直接补合法帮助选项，不把子命令位置误作路径。

### F07父审稿定稿（2026-11-24）

父实读指出上一版帮助仍有导航/长描述重复与通用错误码堆叠。根首句固定为“整理路径、拆分文件名、比较或转换路径。默认不访问文件系统。”；只保留一份18条简短任务命令表，不再额外导航。每条动作尽量一行，字段/标准号/实现载体不放根表；词法/实际文件区别放对应子帮助及手册。所有-h移除通用0/2/3表及标准流失败提示；仅same/isabs/is-under/relative/commonpath简明说明0/1业务结果。完整退出表、标准流失败1保留在本设计与man。保留18子命令各至少两条真实例子、适用矩阵与明确限制；业务逻辑不改。

本返修仅文案/帮助断言/必要专属验收适配。父已实跑的终端/断管证据仍有效范围明确保留；文案冻结后对新AOT实际帮助/58例子/受影响帮助显示重新验，不无差别重复全.NET与非帮助终端矩阵。后续.NET工具统一按此标准，Envx未提交骨架暂存未扩展。

真实CONIN观察器补正：父1534汉字/非BMP的原fd3产物测试暴露观察器反压。旧worker先等队列消费，再communicate读取pipe；约4.6KiB输出越过匿名pipe容量后，子进程阻塞在写，尾事件无法消费，cancel可能截断UTF8使报告丢失。观察器现在注入前并发持续排空stdout/stderr，记录队列数/消费耗时/捕获完成及错误，非法UTF8严格失败但仍保存原字节/报告。相同fd3/相同请求修复后四项均通过（事件0、约5–26ms，无延长超时），短四项及4个非法UTF8负控制也通过预期；父另独立重跑相同1534字四项通过。原parent-long-console-input红证据与旧worker副本保留，此结论是观察器修复，不冒称产品长输入缺陷或glyph完整通过。

## 附录：早期设计与变更记录

以下为历史记录，不代表当前版本仍有这些待实现项。当前能力与限制以正文对应命令及版本验收记录为准。

> 第一版仅 normalize / absolute / relative / split，其余为后续扩展
> 变更记录：2026-07-30 依同类工具对标调研（realpath / cygpath / wslpath / PowerShell / Python pathlib / Node.js path / Go filepath）新增 split `extensions[]`（§2.2）、全局选项 `--as`（§2.1）、v0.2+ 候选清单（§2.3）
> 变更记录：2026-07-30 **v0.2 定稿**——§2.3 六子命令（same / resolve / convert / uri / quote / isabs）由概述升格为定稿规格；候选清单五项全部裁决（均纳入，仅 `quote --raw` 的 cmd 组合部分否决）；§2.4 / §3 / §4 相应扩展；v0.1 已定稿契约无任何变更
> 变更记录：2026-07-30 **v0.2 评审修复**——quote 元字符集扩大（powershell 补 `|` `<` `>` `*` `?`，cmd 补 `!`）；`--raw`（bash/powershell）含换行/回车改判 `unquotable`；auto 探测措辞由“尾部匹配”改为“整体匹配已知清单”（§2.3/§4.3）
> 变更记录：2026-07-31 **v0.3 定稿**——新增全局 `-0/--zero`（§2.1）、`basename`（§2.4）、`relative --base`（§2.4）、`completion`（§2.4）与多平台 AOT 交付策略（§9.1）；原 §2.4 stdin 批处理章节顺延为 §2.5；stdin/`--as`/`-0` 全量适用矩阵定于 §2.4；AI 增强层经用户决断明确不做（§6）；实现待交付
> 变更记录：2026-07-31 **v0.3 实现交付与评审修复**——v0.3 全部命令面已按本文档实现于 feat/pathx-v0.3 分支；补全模板子命令探测支持前置全局选项（§2.4 completion）；修正 relative 回退示例分隔符笔误与新字段“语义上 null 且 JSON 中省略”措辞（§2.4/§4.2）；basename 纯函数对空 strip 防御性抛 invalid_path（CLI 层契约不变，仍为退出码 2）
> 变更记录：2026-07-31 **v0.4 定稿**——输入侧 `--read0`（§2.6，v0.3 暂缓项兑现）、`man` 子命令（§2.6，此前推迟的 Man 文档项兑现）、13 命令全量适用矩阵（§2.6）、边界测试强化必测清单（§7）、对标遗留项最终去向裁决完毕（§2.6 去向表）、man 页加入发布产物（§9.2）；v0.1–v0.3 已定契约字节级不变（机器轨兼容性红线，§10）
> 变更记录：2026-09-13 **v0.5 定稿**——新增 `join` 子命令（§2.7，对标 Node path.join / Go filepath.Join）；修正 CanonicalRootKey 边界使 `same`/`relative` 把 **裸** server-only UNC 根 `\\server` 与 `\\server\` 视为同一根（§2.3 裁决记录；`\\?\` 长路径前缀形态显式排除，保持 v0.4 行为）；14 命令全量适用矩阵（§2.6）；v0.1–v0.4 已定契约不变（机器轨兼容性红线，§10）
> 变更记录：2026-09-15 **v0.6 定稿**——新增 `dirname`（§2.8，对标 GNU coreutils dirname / Node path.dirname）与 `is-under`（§2.8，对标 Python PurePath.is_relative_to）两个子命令；16 命令全量适用矩阵（§2.6）；对标遗留项 `dirname`/`is-under` 由"长期候选"升格纳入 v0.6；v0.1–v0.5 已定契约不变（机器轨兼容性红线，§10）
> 变更记录：2026-09-15 **v0.7 定稿**——新增 `commonpath`（§2.9，对标 Python `os.path.commonpath`：组件前缀而非字符前缀）；`is-under` 增补非安全边界声明（§2.8/§6）；17 命令全量适用矩阵（§2.6）；v0.1–v0.6 已定契约不变（机器轨兼容性红线，§10；envelope `version` 升至 0.7.0 为允许的 golden 例外）
> 变更记录：2026-09-23 **v0.7 稳定化澄清**——不新增命令或 flag。澄清 POSIX 实现定义根 `//` 是 Unix 根、按 Ordinal 比较，不得因双前导分隔符当成 UNC（§2.3）；`commonpath` 的 stdin 空记录使整次聚合失败，不按逐记录 JSONL 继续（§2.9）
> 变更记录：2026-09-26 **v0.7.1 稳定化补丁**——不新增命令或 flag。POSIX 实现定义根 `//` 按 Unix 规则 Ordinal 比较大小写（§2.3）。envelope `version` 升至 `0.7.1`。JSON schema、退出码与命令面不变
> 变更记录：2026-10-23 **v0.8 定稿**——新增 `change-extension`（§2.10，纯词法替换或删除最后一个扩展名，不做真实重命名）；18 命令全量适用矩阵（§2.6）；对标遗留项 `with-suffix` 以本命令兑现；v0.1–v0.7.1 已定契约不变（机器轨兼容性红线，§10；envelope `version` 升至 0.8.0 为允许的 golden 例外；新增 `invalid_extension` 仅本命令）
