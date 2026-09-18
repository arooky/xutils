# gitwhy — 解释一个路径最近一次是谁改的

> 状态：v0.2 本版定稿 · 技术栈：C#/.NET · 版本目标：0.2.0
> 遵循 [docs/conventions.md](../conventions.md) 全局契约

## 1. 一句话定位

gitwhy 解释**一个路径最近一次**是谁在哪个提交里改的（commit / author / date / message，可选 +/- 行数）；**只读，spawn 本机 git，不是 gitk，不做任何写操作**。

核心边界（防止功能膨胀）：

- 只回答「这个路径最后一次变更」；不做 blame、不做提交长列表、不做交互浏览。
- 恰好一个路径参数；平坦式；Git 是 I/O，测试必须在临时真实仓库上 spawn git。
- 不捆绑 git、不引 LibGit2Sharp。
- v0.2 只增加可选 `--follow`；缺省不加，与 v0.1 兼容。

### 1.1 与 gitrecent 的分界

| | gitwhy | gitrecent |
|--|--------|-----------|
| 动作 | 盯**单个路径**的最后一次变更 | 扫仓库**近期摘要**（提交/作者/文件排行） |
| 输入 | 必需 `<path>` | 可选 `[repo]`（默认 cwd） |
| 输出 | 一条提交：sha / 作者 / 日期 / subject，可选 +/- | 多条提交 + 作者计数 + 文件触及 |
| 无历史 | 退出码 **4**（`no_history`） | 空列表仍成功（退出码 0） |

脚本里「这个文件最后是谁动的」用 gitwhy；「仓库最近动过什么」用 gitrecent。不复制 gitrecent 的 `--limit` / `--days` / `--author` / `--since` / `--first-parent`。**不改 gitrecent。**

### 1.2 对标与取舍

| 工具 | 核心能力 | gitwhy 采纳 | gitwhy 不采纳 |
|------|----------|-------------|---------------|
| `git log -1 -- path` | 路径最后一次提交 | 默认动作；pretty + numstat | 自定义 pretty 模板、pager |
| `git log --follow` | 跨重命名追踪 | v0.2 `--follow` → `git log --follow -1` | 长列表、自定义 pretty |
| `git blame -L` | 按行归责 | 无 | `--line` blame |
| gitk | 交互浏览 | 无 | TUI、`--history` |

入口形态（conventions §1.1）：只有一个核心动作——「解释路径最后一次变更」，故 **平坦式**（无子命令）。`<path>` 是名词参数；`--stat` / `--follow` 是修饰。

## 2. 命令面

```
gitwhy [options] <path>
```

平坦设计下 JSON `command` 字段恒等于工具名 `gitwhy`。

| 位置参数 | 约束 |
|----------|------|
| `<path>` | 必需；恰好一个 git pathspec（文件或目录） |
| 空字符串 / 仅空白 | 输入无效（退出码 **3**），不发起查询 |

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 单路径 `git log -1`：sha / 作者 / 日期 / subject；`--stat` 显示 +/-；双轨输出 | 最小可用集；标签 `gitwhy-v0.1.0` |
| **v0.2（本版）** | `--follow`：跨重命名追踪该路径最后一次变更（spawn `git log --follow -1`） | 缺省不加 `--follow`，与 v0.1 兼容 |
| 更后（仅记录不实现） | `--line` blame、`--history` 长列表 | 见 §6 |
| 更后 | gitk / TUI、写操作、裸仓 | 明确非目标，见 §6 |

v0.2 兼容：不传 `--follow` 时，spawn 仍为 `git log -1`（无 `--follow`）；人类轨布局、退出码与既有 JSON 字段含义与 v0.1 一致。`--json` 的 `version` 升为 `0.2.0`，并**追加**默认字段 `follow=false`。

v0.2 扩展**不得**把 gitwhy 做成 gitk 或交互式历史编辑器。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `WhyReport` |
| `-q, --quiet` | 只输出结果本身：一行短 sha。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式：完整 sha、完整 `%aI`、`Name <email>`，并打印 +/- |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本 |

本工具无修改系统状态的操作，故不提供 `--dry-run`。

工具专有选项：

| Flag | 默认 | 说明 |
|------|------|------|
| `--stat` | 关 | 人类轨追加 `insertions` / `deletions`。JSON **始终**带这两个字段（与是否传 `--stat` 无关） |
| `--follow` | 关 | 传给 `git log --follow`：跨重命名追踪该路径最后一次变更。缺省关闭（与 v0.1 / 默认 `git log -1` 一致）。git 限制：仅对**单个文件**有效；目录 pathspec 时 git 忽略 `--follow`，本工具不额外拦截或改退出码 |

### 2.2 参数与行为

#### `<path>` — 待查询的 git 路径

必须恰好一个路径参数。查询的是该路径在当前工作树历史中**最后一次**被触及的提交；加上 `--follow` 时，按 git 的重命名检测沿该文件的前身继续找最后一次变更。

```bash
gitwhy README.md
gitwhy --json README.md
gitwhy --follow README.md
```

输入来源：

- Windows 上路径同时接受 `/` 与 `\`
- 以 `-` 开头且不是单独 `-` 的参数视为未知 flag；真实路径以 `-` 开头时请写 `./-file` 或 `-- -file`
- 单独 `-` 按字面路径处理（通常无历史 → 退出码 4）；**不**把 `-` 当作 stdin
- 缺少参数、多余参数 → 退出码 **2**
- 空路径字符串 → 退出码 **3**
- **不要求**工作区里该路径当前仍存在：已删除但仍有历史的路径可以查到最后一次变更（**不提供 `--deleted` 旗标**）
- 目录按 git pathspec：该树最后一次触及

仓库发现与 Git 调用（I/O，不是纯函数）：

- 对 `<path>` 做 `GetFullPath`；从「路径父目录（文件存在时）/ 路径自身（目录存在时）/ 父目录存在时用父目录 / 否则 cwd」出发
- `git -C <start> rev-parse --show-toplevel` 得到工作树根
- pathspec 用相对 toplevel 的 `/` 路径交给 `git log`
- 通过 `ProcessStartInfo` + `ArgumentList` spawn 本机 `git`，不经 shell，不引 LibGit2Sharp
- 固定注入 `-C <toplevel> -c core.quotepath=false`
- 环境变量 `GIT_TERMINAL_PROMPT=0`
- stdout/stderr 按 **UTF-8**
- 子进程超时 **30s** → 退出码 **124**
- 缺省日志：`git log -1 --pretty=format:%H%x1f%an%x1f%ae%x1f%aI%x1f%s --numstat -- <pathspec>`
- `--follow`：`git log --follow -1 --pretty=format:%H%x1f%an%x1f%ae%x1f%aI%x1f%s --numstat -- <pathspec>`
- 无 `-m` / `--first-parent`
- 尚无任何提交的仓库、未跟踪路径、从未提交过的路径：退出码 **4**，`error.code="no_history"`

成功时人类轨（默认）来自同一 `WhyReport`：

```
path     README.md
commit   d1b9298
author   Rooky
date     2026-09-17
message  chore: 纳入 Cursor 技能与规则镜像，并忽略评审 diff 残留
```

- `path`：调用方给出的路径原样
- `commit`：完整 sha 的短 7 位
- `author`：作者名（不含邮箱）
- `date`：作者日期 `%aI` 的日历日（`T` 之前）
- `message`：subject（`%s`）
- `-v`：完整 sha、完整 `%aI`、`Name <email>`，并打印 `insertions` / `deletions`
- `--stat`（非 `-q`）：在默认摘要后追加 `insertions` / `deletions`
- `-q`：stdout 仅一行短 sha；无历史时走失败路径（无空成功）
- 二进制 numstat（`-`）时 `insertions` / `deletions` 为 `null`；人类轨打印 `-`
- 目录 pathspec 多行 numstat：数值行求和；全部为二进制则 `null`
- 颜色只装饰标签，无色时信息不丢失
- 人类轨**不**回显 `--follow`（查询条件只在 `--json` 的 `follow`）

失败场景：

- 缺参数 / 多余位置参数 / 未知 flag → 退出码 **2**（解析期，人类轨写 stderr；`--json` 未成功进入命令动作时不保证 envelope）
- 空路径 → `error.code="invalid_path"`，退出码 **3**
- 目录存在但不是 git 工作树（含裸仓）→ `error.code="not_a_repo"`，退出码 **4**
- 路径无历史（未跟踪 / 从未提交 / 空仓）→ `error.code="no_history"`，退出码 **4**
- PATH 上找不到 `git` → `error.code="git_not_found"`，退出码 **4**
- `git` 子进程非零且不是「不是仓库 / 尚无提交 / 无历史」→ `error.code="git_failed"`，退出码 **1**
- 无权读仓库或执行 git → `error.code="permission_denied"`，退出码 **5**
- git 子进程超过 30s → `error.code="timeout"`，退出码 **124**

查到最后一次提交 → 退出码 **0**（`ok=true`）。

### 2.3 stdin 批处理

**不做** stdin / JSONL 批处理。`path` 省略是用法错误，不是从 stdin 读路径列表。

### 2.4 示例即契约（`--help` 内嵌，每条都有对应测试）

以下示例真实可运行。它们读取**当前目录所在 git 工作树**中的 `README.md`（Git 是 I/O）；在本仓库根执行即可。

示例 1 — 查询 README.md 最后一次变更：

```bash
gitwhy README.md
# → stdout: path / commit / author / date / message
# → 退出码: 0（该路径有历史时）
```

示例 2 — JSON 机器轨：

```bash
gitwhy --json README.md
# → stdout: 单个 JSON envelope；result.sha 为完整提交；result.subject 非空；result.follow 为 false
# → 退出码: 0（该路径有历史时）
```

示例 3 — 跨重命名追踪：

```bash
gitwhy --follow README.md
# → stdout: 与示例 1 相同布局的最后一次变更（沿重命名链）
# → 退出码: 0（该路径有历史时）
```

「无历史=4 / 非仓=4 / `--stat` +/- / 临时仓 rename 与 `--follow` 差异」用临时真实 git 仓库覆盖，不写入 `--help`。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

**查找语义（写死）**：gitwhy 查找「这个路径的最后一次变更记录」。

- **查到提交 → 0**。
- **非 git 工作树 → 4**（`not_a_repo`）。
- **路径无历史 → 4**（`no_history`）。查找类：记录不存在，**不用退出码 1**。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 已定位该路径最后一次变更提交 |
| 1 | 一般性失败 / 结果为否 | git 子进程失败（非「不是仓库」、非「无历史 / 尚无提交」） |
| 2 | 用法错误 | 未知 flag、缺少或多余路径参数 |
| 3 | 输入无效 | 空路径 |
| 4 | 资源不存在 | 不是 git 工作树、路径无历史、git 不在 PATH |
| 5 | 权限不足 | 无权读该目录或执行 git |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | git 子进程超过 30s |

v0.2 实际可能出现的退出码：**0、1、2、3、4、5、124**（与 v0.1 相同；`--follow` 不新增退出码）。

## 4. JSON 输出

### 4.1 Envelope

成功：

```json
{
  "tool": "gitwhy",
  "version": "0.2.0",
  "command": "gitwhy",
  "ok": true,
  "result": {
    "path": "README.md",
    "repo": "C:/src/xutils",
    "sha": "d1b9298f0e4f076469fa9e9284813ba75d99694e",
    "short_sha": "d1b9298",
    "author_name": "Rooky",
    "author_email": "rooky@example.com",
    "committed_at": "2026-09-17T22:00:00+08:00",
    "subject": "chore: 纳入 Cursor 技能与规则镜像，并忽略评审 diff 残留",
    "insertions": 12,
    "deletions": 3,
    "follow": false
  },
  "error": null
}
```

无历史 / 非仓等查找失败（`ok=false`，`result` 为 `null`）：

```json
{
  "tool": "gitwhy",
  "version": "0.2.0",
  "command": "gitwhy",
  "ok": false,
  "result": null,
  "error": {
    "code": "no_history",
    "message": "no commit history for path 'untracked.txt'"
  }
}
```

用法 / 输入无效、尚未形成报告时：`ok=false`，`result` 为 `null`，`error` 非空。平坦设计下 `command` 恒为 `"gitwhy"`。`committed_at` 取自 git `%aI`（作者日期）。二进制文件的 `insertions` / `deletions` 为 `null`。

### 4.2 result schema

| 字段 | 可空性 | 说明 |
|------|--------|------|
| `path` | 否 | 调用方给出的路径原样 |
| `repo` | 否 | `show-toplevel` 路径 |
| `sha` | 否 | 完整提交哈希 |
| `short_sha` | 否 | 短 7 位 |
| `author_name` | 否 | `%an` |
| `author_email` | 否 | `%ae` |
| `committed_at` | 否 | `%aI` |
| `subject` | 否 | `%s` |
| `insertions` | 二进制或无数值为 `null` | `--numstat` 新增行 |
| `deletions` | 二进制或无数值为 `null` | `--numstat` 删除行 |
| `follow` | 否 | 是否传了 `--follow`；缺省 `false` |

人类轨与 `--json` 轨共用 `WhyReport`（conventions §3.1）。JSON 始终包含 `insertions` / `deletions`，不因省略 `--stat` 而缺失。JSON 始终包含 `follow`，不因省略 `--follow` 而缺失。

### 4.3 错误码（error.code）

`usage` · `invalid_path` · `not_a_repo` · `no_history` · `git_not_found` · `git_failed` · `permission_denied` · `timeout`

## 5. 平台与编码规则

- 路径参数在 Windows 上同时接受 `/` 与 `\`；Linux/macOS 按 POSIX 路径
- 所有文本按 UTF-8 处理（conventions §4）；git log 解析器将 CRLF / CR 规范为 LF
- `core.quotepath=false`，中文等 Unicode 文件名按 UTF-8 原样进入 `path` / numstat
- Git 可执行文件名：`git`（Windows 上即 PATH 中的 `git.exe`）
- 只支持**工作树**；裸仓视为 `not_a_repo`
- 本机必须安装 Git；工具不捆绑 git
- Git 是 I/O，不得把 `git log` 当成纯函数

## 6. 非目标

- ❌ 不做 gitk / TUI / 分页浏览
- ❌ 不做交互式 rebase、commit、push、reset、checkout、stash 或任何写操作
- ❌ 不做 LibGit2Sharp / libgit2（AOT 与原生库负担；本工具是进程调用 + 文本解析）
- ❌ 不做 `--line` blame（按行归责）
- ❌ 不做 `--history` 提交长列表（那更接近 git log / gitrecent）
- ❌ 不做 `--deleted` 旗标（已删除路径若仍有历史，直接 `git log -- path` 即可）
- ❌ 不做裸仓、`--all` 全引用
- ❌ 不做 stdin 路径列表 / JSONL 批处理
- ❌ 不做仓库近期摘要（那是 gitrecent）
- ❌ 不做 man / completion（本版不交付；对齐 gitrecent 首发范围）

`--follow` 已在 v0.2 交付，不再列为非目标。不得借 `--follow` 做成 gitk。

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 解析 | 2.0.10 | ConsoleAppFramework | 与 pathx/gitrecent/envx 同一官方库；Microsoft Learn 确认 trim-friendly / AOT-capable | ✅ |
| System.Text.Json | envelope 源生成序列化 | 运行时自带（.NET 10） | Newtonsoft.Json | 禁反射序列化；`JsonSerializerContext` 源生成 | ✅ |
| 本机 `git` | 仓库查询（I/O） | 用户环境 | LibGit2Sharp | 与 gitrecent 相同：进程调用与文本解析；无额外原生库 | N/A（外部进程） |

无第三方 Git 库。测试依赖（xunit 等）不入发布物。不抽取 gitrecent 的 `GitProcess`（尚未出现「相同且会因同一原因一起变化」的第三个调用方，conventions §5）。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.2 | 说明 |
|------|------|------|
| `xutils-dotnet/src/Gitwhy` 与 `tests/Gitwhy.Tests` | 改 | 本版实现与测试 |
| `scripts/smoke.ps1` | 改 | 追加一次带 `--follow` 的仓库内路径；version `0.2.0` |
| `README.md` | 改 | gitwhy 行升到 v0.2.0 |
| `xutils-dotnet/XUtils.slnx` | 不改 | v0.1 已挂入 |
| `.github/workflows/release-dotnet.yml` | 不改 | `gitwhy-v*` 已覆盖 |
| `docs/conventions.md` | 不改 | 不扩写全局规范 |
| `samples/generate.ps1` | 不改 | **不**造 `.git` 夹具 |
| gitrecent 源码 / 测试 | 不改 | 产品独立 |

## 8. AOT 发布配置（C# 线）

csproj 采用 [conventions.md §9.2](../conventions.md) 标准模板（`PublishAot` + `InvariantGlobalization` + `StripSymbols`）。`InvariantGlobalization` 已在 `Directory.Build.props` 全局启用。AOT 不支持交叉编译，各 RID 在对应平台编译（CI 矩阵见 conventions §11）。

| RID | 产物命名 |
|-----|----------|
| `win-x64` | `gitwhy.exe` |
| `linux-x64` / `osx-arm64` | `gitwhy` |

体积与冷启动预算见 conventions §9.3。`JsonOut.ToolVersion` 与 csproj `<Version>` 必须同为 `0.2.0`。

## 9. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Gitwhy/` + `xutils-dotnet/tests/Gitwhy.Tests/`，挂入 `XUtils.slnx`
- 分层对齐 conventions §14：`Program.cs` 纯入口 + `Cli/` + `Cli/Commands/RootCommand.cs` + `Cli/GitProcess.cs`（I/O）+ `Core/GitLogParser.cs`（纯函数）+ `Output/` + `Docs/`；目录不映射命名空间
- Git 是 I/O：spawn 与编码在 `GitProcess`；解析在 `GitLogParser`；禁止把 `git log` 当成纯函数去 mock 掉真实进程路径
- 命令级 golden：人类轨与 `--json` 轨双覆盖；`--help` 三条示例均有对应测试（§2.4）；命令级用例在**临时真实 git 仓库**上跑
- `--follow` 必须在临时仓里 `git mv` 造重命名，再对照本机 `git log --follow -1` 的 sha / subject
- 缺省不加 `--follow` 的兼容性用例必须保留
- 必测跨平台用例：Windows 路径 `/` 与 `\`；UTF-8 中文文件名；解析器吞 CRLF；二进制 numstat → `null`
- 交叉点（最小）：见 §7.2

## 10. v0.2 范围冻结

v0.2 只交付 §2.0 本版行。`--line`、`--history`、`--deleted` 旗标、裸仓、man/completion 均不进入本标签。
