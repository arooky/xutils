# whichx — 命令解析与 PATH 诊断工具

> 状态：v0.7.1 Unix 执行权限修正 · 技术栈：C#/.NET · 版本目标：0.7.1 · 修订：2026-12-12
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 第一版仅命令解析与 PATH 目录诊断，`--trace` / `--env` / 版本探测为后续扩展

## 1. 一句话定位

按 PATH 顺序查找命令，诊断同名遮蔽、缺失目录和重复目录。只读查询，不改 PATH，不执行目标命令。

## 2. 命令面

```
whichx [options] <name>...
whichx <resolve|path|completion|man> [args] [options]
```

v0.7 默认日常查询采用 `whichx [options] <name>...`，成功只返回选中路径；`-a/--all` 逐条返回全部命中。`resolve/path/completion/man` 作为首个名称时保留管理/解释入口，查询同名命令用 `whichx -- path` 或 `whichx resolve path`。过去否决默认入口的理由由本版明确消歧规则替代；显式 resolve 的既有输出保持兼容。

### 2.0 版本分期

| 阶段 | 子命令 / 能力 | 说明 |
|------|--------------|------|
| **v0.1（第一版）** | `resolve`（含 stdin 批处理）· `path`（全量诊断 + `--missing` + `--duplicates`） | 最小可用集，即"第一版功能"+ 后续扩展中的两项 PATH 诊断 |
| v0.2+（扩展） | `resolve --trace` · `--env <file>` · `resolve --probe-version` | "后续扩展"；本文档一并设计，实现按期交付 |
| v0.3 | `resolve --all`（`-a`）· `path` 人类轨按严重性分组 | 呈现层优化：对齐 GNU `which -a` 用户预期与问题聚焦的诊断报告；其余候选（--compare / --hash / --register-apps / -r 递归等）经研究推迟或否决，不在本版范围 |
| v0.4 | `completion` · `man` · Docs 三件套补全 · 命令面守护测试 · 测试结构重整 | 补齐 conventions §14.1 合规缺口（Docs/ 三件套）；为后续版本建立新增命令的完整轨道（六项联动修改面全走通） |
| **v0.5（已发布）** | `resolve --stat`（候选文件元数据）· `resolve --hash`（SHA-256/64 内容指纹）· `resolve --relative`（相对 cwd 路径）· 全局 `-0/--zero`（NUL 结尾输出）· CliValidation 互斥校验 · Docs 三件套同步 · ToolVersion 0.5.0 | enrichment 三件套 + NUL 输出；零新增 NuGet 依赖；已实现、合入 master 并以 `whichx-v0.5.0` 打标签发布 |
| **v0.6（已发布）** | `resolve --why`（选中原因 + 结构化遮蔽分类 + 查找范围声明）· Docs 三件套同步 · ToolVersion 0.6.0 | 解释轴 opt-in；零 I/O、零新增 NuGet、零新退出码；绝对 PATH 项的默认输出与无 `--why` 的 JSON 仍与 v0.5 一致（版本号除外）。已实现、合入 master 并以 `whichx-v0.6.0` 打标签发布 |
| **v0.6.1（已发布）** | 无新 flag。相对 PATH 命中改为已捕获 cwd 下的词法绝对路径；Unix 反斜杠按文件名保留；环境变量观察与恢复在同一把锁内。ToolVersion 0.6.1 | 稳定化补丁；不扩命令面、不新增退出码。不覆盖 `whichx-v0.6.0` |
| **v0.6.2（已发布）** | 无新 flag。`--env` 按 BOM 识别既有兼容编码并用严格解码器；畸形或截断的 UTF-8/UTF-16/UTF-32 为 `invalid_env_file`（退出码 3），不再替换为 U+FFFD。保留 PowerShell 重定向产生的带 BOM UTF-16 LE 快照。ToolVersion 0.6.2 | 稳定化补丁；不扩命令面、不新增退出码、不新增 error.code。不覆盖 `whichx-v0.6.1` |
| **v0.6.3（已发布）** | 无新 flag。`--env` 在打开前跟随链接确认目标为普通文件；FIFO、设备、socket 及指向它们的链接返回 `invalid_env_file`（退出码 3），不再阻塞。ToolVersion 0.6.3 | 稳定化补丁；不扩命令面、不新增退出码、不新增 error.code。不覆盖 `whichx-v0.6.2` |
| **v0.6.4（已发布）** | 无新 flag。空 `--env` 与平台非法路径不再泄漏 `ArgumentException`，归一为既有 `env_file_not_found`（退出码 4）。保留 v0.6.3 的普通文件探测。ToolVersion 0.6.4 | 稳定化补丁；不扩命令面、不新增退出码、不新增 error.code。不覆盖 `whichx-v0.6.3` |
| **v0.7（本版）** | 默认查询、多名称、--read0、同名消歧、帮助/补全及真实终端修复 | 完整范围与验收见末节；显式resolve兼容保留 |
| **v0.6.5（历史修复）** | 无新 flag。标准流固定 UTF-8，修复 Windows 代码页损坏 Unicode；Unix 在执行权限位之前跟随链接确认普通候选文件，排除 FIFO/socket/设备。ToolVersion 0.6.5 | 恢复 §5 既定契约；不新增命令、字段、错误码或退出码；不覆盖旧标签 |

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4）——早期方案的 `--format json` 定稿为全局保留字 `--json`（conventions §1.2） |
| `-q, --quiet` | 只输出结果本身：`resolve` 仅打印 Selected 单行（传统 which 形态；v0.3 起 `--all -q` 改为全部命中每行一个，见 §2.5）；`path` 仅打印目录路径本身（无序号与标注） |
| `-v, --verbose` | 详细模式，可叠加 `-vv`（计数型，级别 = 出现次数）：级别 1 输出 PATH/PATHEXT 统计、环境变量占位符展开与相对目录项提示；级别 ≥2（仅 `resolve`）追加逐目录探测说明；均写 stderr，`-q` 时抑制 |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本（`--help` 含真实示例与退出码表，conventions §1.3/§2） |
| `-0, --zero` | 人类轨输出以 NUL 结尾替代换行（v0.5 新增；与 `--json` 互斥，工件命令拒绝；详见 §2.7.4） |

whichx 是纯只读查询工具，无修改系统状态的操作，故不提供 `--dry-run`。

### 2.2 子命令（v0.1 第一版）

#### `resolve <command>` — 命令解析

对命令名执行与操作系统一致的 PATH 搜索，输出 Selected（首个命中，即实际会被执行的文件）、Candidates（全部命中及次序）与 PATH precedence（命中目录在 PATH 中的序号）。只探测文件存在性与可执行性，不执行任何候选。

```bash
whichx resolve dotnet          # → Selected / Candidates / PATH precedence 三段报告
whichx resolve dotnet -q       # → 仅输出 C:\Program Files\dotnet\dotnet.exe（传统 which 形态）
whichx resolve git --json      # → 标准 envelope（见 §4.1）
```

人类轨输出：

```
Command: dotnet

Selected:
  C:\Program Files\dotnet\dotnet.exe

Candidates:
  1. C:\Program Files\dotnet\dotnet.exe
  2. D:\Scoop\shims\dotnet.exe

PATH precedence:
  [04] C:\Program Files\dotnet
  [11] D:\Scoop\shims
```

规则：
- Selected 恒等于 Candidates 首项；候选次序 = PATH 目录序优先，同目录内 Windows 按 PATHEXT 声明序（§5），与 CreateProcess / shell 的实际选择一致
- PATH precedence 段由 candidates 的 `directory` / `path_index` 去重派生（人类轨与机器轨同一数据模型，conventions §3.1）；序号为 1-based
- 输出为"目录 + 文件名"词法拼接的绝对路径；不解析符号链接、不还原真实大小写（那是 v0.2 `--trace` 与 pathx `resolve` 的领域）
- 相对 PATH 目录项（`.`、`quoted bin`、盘符相对、根相对）在探测前用**已捕获的** `ToolEnvironment.Cwd` 做词法绝对化：只折叠 `.` / `..`，Core 不读当前环境、不访问文件系统来解析符号链接、不执行候选。已经是绝对路径的目录项保持原词法（含 `/` 与 `\`），不做风格转换。空 cwd 时无法绝对化，保留相对拼接。此前 `PATH=.` 命中 `.\probe.EXE` 是缺陷，不是兼容基线。Unix 上 `\` 是文件名字符，分段和尾分隔符只认 `/`；Windows 同时认 `\` 与 `/`，盘符相对与 UNC 不变
- `path` 子命令仍显示 PATH 条目原文（包括 `.`）、保持原序、重复诊断与相对目录项提示；不把诊断行改写成绝对路径。`--relative` 仍是 `Path.GetRelativePath(cwd, 绝对候选路径)`，跨根为 null，人类轨省略该行
- 重复 PATH 目录导致的重复命中原样保留（反映真实搜索次序），治理归 `path --duplicates`
- 未命中 → `error.code="not_found"`，退出码 **1**（结果为否，与传统 which 语义一致；JSON 形态见 §4.1）
- 命令名含路径分隔符（`/` 或 `\`）、盘符或平台非法文件名字符，或为空串 → `error.code="invalid_command_name"`，退出码 **3**（whichx 只做 PATH 搜索，不解析路径式调用如 `bin/dotnet`）
- Windows PATH 目录项含环境变量占位符（如 `%SystemRoot%\System32`）时，**先展开再探测**（对齐系统构建环境块后的实际搜索行为），`-v` 时 stderr 提示展开项数；未定义的变量保持字面原样。展开发生在进程启动的环境捕获阶段，输出路径为展开后目录的词法拼接
- PATH 未设置或为空 → 按未命中处理（退出码 **1**），`-v` 时 stderr 说明

#### `path [--missing] [--duplicates]` — PATH 诊断

对 PATH 本身做健康检查。无 flag 时输出全量报告（每项的序号、存在性、重复标注）；`--missing` 仅列不存在的目录；`--duplicates` 仅列重复目录；两 flag 可同时给出（过滤条件取并集）。发现任何问题 → 退出码 **1**（检查型命令用退出码表达结果，conventions §2；`ok` 仍为 `true`，对齐 pathx `same` 先例）。

```bash
whichx path                    # 全量报告；无问题 → 退出码 0
whichx path --missing          # 仅缺失目录；发现任意缺失 → 退出码 1
whichx path --duplicates --json
```

人类轨全量报告示例：

```
[01] C:\Windows\system32
[02] C:\Windows
[07] D:\OldTools              missing
[11] C:\Windows               duplicate of [02]
```

统计行（如 `2 problems: 1 missing, 1 duplicate`）写 stderr（提示性信息，stdout 只放结果数据，conventions §3.1），`-q` 时抑制。

规则：
- 重复判定为**纯词法**规范化比较：剥离目录项两端双引号（Windows PATH 语义）、去尾部分隔符；Windows 额外忽略大小写与 `/`/`\` 差异；不解析符号链接、不展开环境变量；`duplicate_of` 指向首次出现项的序号
- 空项（连续分隔符产生）跳过、不占序号；相对目录项（如 `.`）按当前工作目录解释后探测存在性，`-v` 时提示；含环境变量占位符的目录项按展开后的实际目录探测存在性（与 `resolve` 同款展开），显示与重复判定仍用原样原文。`path` 的 stdout 不把相对项改写成绝对路径
- 存在性探测失败（如无权限）按不存在处理并在 `-v` 时 stderr 说明，不报退出码 5（v0.1 决策，见 §3）
- PATH 未设置 → 空清单、计数为 0、退出码 **0**，stderr 警告

### 2.3 子命令与选项（v0.2+ 扩展）

> v0.2 已实现本节全部三项能力（`--trace` / `--env` / `--probe-version`）。

#### `resolve <command> --trace` — shim / 符号链接 / 脚本转发判定

对每个候选做**只读**类型判定并输出转发链：`binary`（普通可执行文件）、`symlink`（符号链接，含链式目标）、`shim`（Scoop shim、App Execution Alias 等启动垫片）、`script`（`.cmd`/`.bat`/shell 脚本转发）。判定手段限于读文件头、重解析点元数据与文本内容，**绝不执行候选**。

```bash
whichx resolve python --trace          # → 每个候选附类型与转发目标
whichx resolve dotnet --trace --json   # → candidates 元素追加 trace 对象（§4.2）
```

- 无法识别的类型输出 `"unknown"`，不视为错误
- trace 对象语义（v0.2 实现时定稿）：`target` 为直接转发/链接目标（无法只读解析时为 `null`，如 App Execution Alias）；`chain` 为完整解析链，首元素为候选自身，无可解析的转发目标时为 `[]`
- 判定序（v0.2 实现时定稿）：Windows：符号链接（`FileSystemInfo.LinkTarget` 逐跳追踪，防环 + 8 跳上限）→ App Execution Alias（0 字节重解析点）→ Scoop shim（旁置 `.shim` 文件的 `path =` 行）→ `.cmd`/`.bat` 转发（含 `%*` 行启发式提取，`%~dp0` 按脚本目录展开）→ MZ 魔数；Unix：符号链接 → shebang 脚本（`exec` 行提取）→ ELF/Mach-O 魔数；余为 `unknown`
- 人类轨在候选行下缩进展示 `trace: {type} -> 链后续跳`；stdin 批处理时扩展字段仅 JSONL 行携带，人类轨保持紧凑单行形态
- v0.1 不提供本 flag；Scoop shim 与 App Execution Alias 在 v0.1 仅作为普通文件命中（§5）

#### `--env <file>` — 环境快照替换（`resolve` 与 `path` 均接受）

从 JSON 快照文件读取 `path` / `pathext` 替代当前进程环境，做**只读**的"在那个环境下会解析到什么"查询。快照格式：`{ "path": "<PATH 原文>", "pathext": "<PATHEXT 原文，可省略>" }`，由用户自行导出（如 PowerShell：`@{ path = $env:PATH; pathext = $env:PATHEXT } | ConvertTo-Json > terminal-a.json`）。

```bash
whichx resolve dotnet --env terminal-a.json
whichx resolve dotnet --env terminal-b.json    # 两次调用 + diff 即完成环境对比（组合式）
```

- 快照文件不存在或路径是目录 → `error.code="env_file_not_found"`，退出码 **4**
- 快照格式非法（非 JSON 或缺 `path` 字段）→ `error.code="invalid_env_file"`，退出码 **3**；文件存在但不可读同按格式非法处理（v0.2 实现时定稿）
- 文件类型（v0.6.3）：只打开普通文件；探测跟随符号链接检查最终目标。FIFO、设备、socket 及指向它们的链接在读取前返回 `invalid_env_file`、退出码 **3**，不得等待写端或读取设备；普通文件链接仍可读
- 空路径与平台非法路径（v0.6.4）：`--env` 为空字符串、被运行时判定为空路径的空白，或被平台拒绝的路径（路径中的 NUL、Windows 非法文件名、超长路径、Unix 上超过名称长度上限的分量）在打开前归一为 `env_file_not_found`、退出码 **4**。不得把 `ArgumentException` 或 `PathTooLongException` 泄漏到 stderr；JSON 模式 stdout 仍是完整 envelope，不得为空或混入异常文本。这与 v0.6.3 之前 `File.Exists` 对这类路径返回 false 的结果一致。不得退回“只做存在性判断后直接读取”，文件类型探测保持上一条
- 编码（v0.6.2）：先按 BOM 识别与 `File.ReadAllText` 相同的既有兼容编码，再对去掉 BOM 后的正文使用严格解码器。无 BOM 视为 UTF-8。BOM 对照：`EF BB BF` → UTF-8；`FF FE` 且其后不是 `00 00` → UTF-16 LE；`FE FF` → UTF-16 BE；`FF FE 00 00` → UTF-32 LE；`00 00 FE FF` → UTF-32 BE。BOM 本身不进入 JSON 正文
- 畸形或截断的字节（非法 UTF-8、未完成的 UTF-8 序列、奇数长度或未完成的 UTF-16/UTF-32）不替换为 U+FFFD，返回 `invalid_env_file`，退出码 **3**。诊断信息不包含文件正文，也不包含 U+FFFD
- Windows PowerShell 5.1 的 `ConvertTo-Json` 经 `>` 重定向写出带 BOM 的 UTF-16 LE，仍然可读。不把 UTF-16 整类拒绝。PowerShell 7 的 `>` 默认为无 BOM 的 UTF-8，同样可读。正文里已经是合法 UTF-8 的 U+FFFD 字符（字节 `EF BF BD`）仍接受；被拒绝的是解码器无法翻译的字节
- 语义细节（v0.2 实现时定稿）：快照键名大小写不敏感（宽容 PowerShell 导出）；`pathext` 省略时沿用当前进程值；快照 PATH 目录项的环境变量占位符仍按当前进程环境展开（快照仅含两字段，取当前环境为最佳近似）；stdin 批处理下快照加载失败直接结束，不读 stdin
- 仅做单快照替换语义；持续性环境漂移对比是 driftx 的领域（§6）

#### `resolve <command> --probe-version` — 版本探测（只读）

早期方案的 `whichx dotnet --version` 与全局保留字 `-V/--version` 冲突，定稿改名 `--probe-version`。探测手段为**只读**：Windows 读取 PE VERSIONINFO 资源；无法只读获取时输出 `null`。**绝不通过执行目标命令获取版本**——核心边界（§1）不因该功能松动。

```bash
whichx resolve dotnet --probe-version          # → 每个候选附文件版本（可为 null）
whichx resolve java --probe-version --json
```

- 实现（v0.2 定稿）：`FileVersionInfo.GetVersionInfo` 只读解析 PE 版本资源（非反射，AOT 兼容，由 IsAotCompatible + TreatWarningsAsErrors 构建验证无 IL 警告）；非 PE / 无版本信息 / 不可访问 → `null`（空串归一 `null`），不视为错误
- 人类轨在候选行下缩进展示 `version: {版本}`，探测无结果展示 `version: (none)`；可与 `--trace` 组合

### 2.4 stdin 批处理（v0.1 起支持）

仅 `resolve` 支持 `-` 从 stdin 逐行读入命令名（`path` 无输入参数，不适用）。典型场景：批量核对开发环境依赖清单。

```bash
Get-Content tools.txt | whichx resolve -
cat tools.txt | whichx resolve - --json        # 每行一个 JSON 对象（JSONL）
```

- 人类轨：每行输出紧凑单行形态 `<command> -> <selected>`；某行失败（未命中/名称非法）时错误写 stderr，继续处理后续行
- 机器轨：JSONL，每行一个完整 result 对象（`command` 字段即对应输入行），不带外层 envelope；未命中行 `selected` 为 `null`、`candidates` 为 `[]`；名称非法等异常行**同样输出一行**（保证一行输入一行输出），形如 `{"command":"bin/dotnet","selected":null,"candidates":[],"error":{"code":"invalid_command_name","message":"…"}}`，错误不另写 stderr
- 空行与全空白行直接跳过：不产生输出、不计入退出码（便于直接投喂带尾随空行的清单文件）
- 最终退出码 = 所有行中出现过的**最大**退出码（全部命中为 0）

### 2.5 v0.3 扩展：`resolve --all` 与 `path` 分组报告

> v0.3 范围仅本节两项，均为**呈现层**变化：JSON / JSONL 轨输出与 schema 完全不变（数据中立），退出码表无新增。

#### `resolve <command> --all`（短形式 `-a`）— 人类轨展示全部命中

对齐 GNU `which -a` 的用户预期。核对既有契约：人类轨三段报告的 Candidates 段自 v0.1 起已完整列举全部命中（JSON 轨 `candidates` 亦然），故 `--all` 不引入新数据，只改变**人类轨呈现**：

```bash
whichx resolve python --all           # → Candidates 每行标注 selected / shadowed by 1
whichx resolve python --all -q        # → 全部命中每行一个（GNU which -a 形态）
```

- 三段报告（非 `-q`）：`--all` 时 Candidates 段每个候选行尾部追加对齐标注——首项 `selected`，其余 `shadowed by 1`（引用 Candidates 段首项序号，即实际会被执行的候选）；标注列按最长候选路径 +2 空格对齐（与 `path` 报告同款对齐规则）。**不带 `--all` 时输出与 v0.2 逐字节一致**
- `-q --all`：输出全部命中，每行一个绝对路径，PATH 序（`which -a` 传统形态）；不带 `--all` 的 `-q` 仍仅输出 Selected 单行
- stdin 批处理：非 `-q` 人类轨每个命中输出一行 `<command> -> <path>`（PATH 序，首行即 selected；§2.4 的紧凑单行形态为不带 `--all` 时的默认）；`-q` 时全部命中每行一个路径；未命中/非法行行为不变
- `--json` / JSONL：schema 与输出**完全不变**（`candidates` 本就完整）——`--all` 与 `--json` 组合合法但对机器轨无影响（字节级一致）
- 与 `--trace` / `--probe-version` 组合：正交——`trace:` / `version:` 注解行仍按候选逐一展示，`--all` 仅追加候选行尾标注；批处理下扩展字段仍仅 JSONL 行携带（v0.2 决策不变）
- 未命中、退出码、`-V`/`--help` 全局语义均不变

#### `path` 人类轨按严重性分组（呈现优化，无新 flag）

v0.2 → v0.3 人类轨变化：全量报告（无 `--missing`/`--duplicates` 过滤）在**存在任何 missing 或 duplicate 时**改为按严重性分组输出；组序 `Missing:` > `Duplicates:` > `Notes:`（相对目录项等警告）> `OK:`，组内保持 PATH 原序，空组省略，组间以空行分隔；条目行格式与行内标注与 v0.2 逐字相同（仅新增组标题行与空行），标注列对齐宽度仍按全部显示条目统一计算：

```
Missing:
[07] D:\OldTools              missing

Duplicates:
[11] C:\Windows               duplicate of [02]

Notes:
[05] .                        relative entry

OK:
[01] C:\Windows\system32
[02] C:\Windows
```

- 同时命中多类的条目归**最高严重性**组（如既 missing 又 duplicate → `Missing:` 组），行内保留完整标注不丢信息
- `Notes:` 组仅在分组模式下出现，收纳相对目录项（标注 `relative entry`）；相对项**不计入** problems 统计与退出码（与 v0.1 语义一致，`-v` 的 stderr 提示不变）
- 无任何 missing / duplicate 时：保持 v0.1/v0.2 平铺形态（即使存在相对目录项也不分组）——健康 PATH 的输出零变化
- `--missing` / `--duplicates` 过滤模式：保持平铺（过滤结果本就单一类别），输出与 v0.2 一致
- `-q`：仍仅目录路径平铺（不分组不标注）；`--json`：字段与顺序**完全不变**（分组只是渲染层重排，JSON 轨 `entries` 恒为 PATH 原序）；统计行（stderr）与退出码语义不变

### 2.6 v0.4 扩展：`completion` 与 `man`

> 本节两个子命令属**工件输出命令**（输出文档制品而非查询数据），与 `resolve` / `path` 的数据查询命令分属两组：不适用双轨输出原则（无机器轨）、不参与 stdin 批处理、不受 `--env` 等数据选项影响。交付本节即补齐 conventions §14.1 `Docs/` 三件套（`HelpText` · `CompletionScripts` · `ManPage`）的合规缺口——whichx 现有实现只有 `Docs/HelpText.cs`。v0.4 不改变 v0.1–v0.3 任何已定稿契约（机器轨兼容性红线，见本节末与 §10）。

#### `completion <shell>` — Shell 补全脚本生成

向 stdout 输出对应 shell 的静态补全脚本，用户 source / 写入 profile 后获得子命令名、选项名与枚举值的 Tab 补全。

签名：`whichx completion <shell>`；`<shell>` ∈ `bash` | `zsh` | `pwsh`，由 System.CommandLine 的 `AcceptOnlyFromAmong` 在**解析层**裁决（取值非法即解析错误，不进业务代码）。无参数或取值不在枚举内（含 `cmd`、`fish`、`powershell`）→ 退出码 **2**。

生成方式（裁决，沿用 pathx v0.3 已验证结论）：**手写静态模板、编译期常量字符串**（`Docs/CompletionScripts.cs`），不做运行时生成、不依赖 `dotnet-suggest`、不做"每次 Tab 回调 whichx"的动态方案——conventions §14.3 明令禁止 man / completion 运行时生成；漂移风险由命令面守护测试封堵（见本节末《守护测试》）。

脚本内容契约（实现按此写模板）：

- `bash`：`complete -F _whichx_complete -o default whichx`；补全子命令名、各子命令选项名与枚举取值（`completion` 的 shell 参数）；命令名位置回退默认文件名补全
- `zsh`：原生 `compdef` 函数（不经 bashcompinit），补全范围同上
- `pwsh`：`Register-ArgumentCompleter -Native -CommandName whichx`，面向 PowerShell 7+（5.1 不作承诺不作测试），补全范围同上
- 三份脚本均不含机器特定路径（可提交进 dotfiles），假定 `whichx` 在 `PATH` 中
- 全局选项 `--json` / `-q` / `-v` / `--no-color` 一并列入补全候选，并在模板内按命令标注适用性（工件命令不适用 `--json`）

退出码：**0** 成功输出脚本；**2** 缺失/非法 shell 名或传入不适用选项。无 1/3/4/5 场景。

选项适用性（裁决）：

| 选项 | 行为 | 机制 |
|------|------|------|
| `--json` | 退出码 **2** + stderr 错误信息 | 工件命令不适用机器轨；**显式拒绝而非静默降级**——静默输出纯文本会让脚本误以为拿到了 JSON 轨（沿用 pathx 裁决） |
| `--env` / `--all` / `--trace` / `--probe-version` / `--missing` / `--duplicates` | 退出码 **2** | 数据查询命令的专属选项，未在本命令注册 → System.CommandLine 解析错误 |
| `-q` / `-v` / `--no-color` | 静默无效果（不报错） | 递归全局选项，工件输出无提示性内容与着色可抑制 |
| stdin `-` | 不适用 | 无输入参数，`-` 按非法 shell 名处理 → 退出码 2 |

示例（`--help`、man 页与测试三者同源，逐条配测试——铁律 6）：

```bash
whichx completion bash          # 输出 Bash 补全脚本
whichx completion pwsh > whichx-complete.ps1   # 保存到文件
```

边界用例：`completion bash` → 脚本含全部 4 个子命令名（resolve / path / completion / man，守护测试断言）；`completion`（缺参数）→ 2；`completion cmd` → 2；`completion fish` → 2；`completion powershell` → 2（取值对齐 shell 可执行文件名，与方言名不互认）；`completion bash --json` → 2；`completion zsh --env x.json` → 2；`completion pwsh -q` → 正常输出（静默无效果）。

#### `man` — Man 手册页输出

向 stdout 输出 whichx 的内嵌 roff 手册页（man 1 格式），用户重定向到 man 目录或直接管道预览。

交付方式（裁决，沿用 pathx v0.4）：**新子命令输出内嵌静态 roff 模板**（`Docs/ManPage.cs` 编译期常量）。不采用"仓库内静态 roff 文件随产物分发"（man 页与二进制脱钩，单文件分发场景拿不到 man）与"构建期从本文档生成"（需引入外部解析依赖，产物质量不可控）；发布产物中的 `whichx.1` 由 CI 执行 `whichx man` 重定向生成，单一事实来源在二进制内。

签名：`whichx man`（无参数；单页形态，不做 per-subcommand 分页）。多余位置参数 → 退出码 **2**。

模板硬约束（守护测试逐条断言）：

- `.TH WHICHX 1` 行的版本串由 `JsonOut.ToolVersion` 拼接（**禁硬编码**字面量），保证与 `-V/--version` 及 JSON envelope `version` 字段三者同源
- 全文 **LF** 行尾（跨平台字节一致；Windows 上构建与运行均不得引入 CRLF）
- 选项连字符一律写 roff 转义 `\-`（如 `\-\-json`、`\-\-env`），避免被 roff 当作减号/连字重排
- 正文中文、段落标题保留 man 英文大写惯例形态（NAME/SYNOPSIS/…）——`lexgrog`/`apropos` 建 whatis 库依赖 `NAME` 标题与 `名字 \- 描述` 行形态；模板为 UTF-8，面向 man-db/groff 现代版本（对齐 pathx v0.4 语言裁决）

内容结构（段序固定）：

| 段 | 内容 |
|----|------|
| `.TH WHICHX 1` | 日期、`whichx <version>`（与 `--version` 同源，守护测试断言）、`xutils` |
| NAME | `whichx \- 命令解析与 PATH 诊断工具`（lexgrog 可解析形态） |
| SYNOPSIS | `whichx [options] <name>...
whichx <resolve|path|completion|man> [args] [options]` 总形态 + 4 子命令逐条签名 |
| DESCRIPTION | §1 一句话定位 + 只读边界（绝不修改 PATH、绝不执行目标命令） |
| COMMANDS | 4 子命令逐条：签名、一行职责、专属选项 |
| OPTIONS | 全局 flag 表（§2.1 全量，含工件命令的适用性例外提示） |
| EXIT STATUS | §3 退出码表全量（0/1/2/3/4/5/10-63/124） |
| EXAMPLES | 从各命令 `Examples` 常量中选取（示例即契约，与 `--help` / 测试同源） |
| SEE ALSO | `which(1)`, `whereis(1)`, `type(1)`, `Get-Command` 与项目仓库地址 |

退出码：**0** 成功输出 roff 手册页；**2** 多余参数或传入不适用选项。无 1/3/4/5 场景。

选项适用性（裁决，与 `completion` 同组同规则）：`--json` → 退出码 **2** + stderr 错误信息；`--env` / `--all` / `--trace` / `--probe-version` / `--missing` / `--duplicates` 未注册 → 退出码 **2**；`-q` / `-v` / `--no-color` 静默无效果；stdin 不适用。

示例：

```bash
whichx man                      # 输出 roff 手册页到 stdout
whichx man | man -l -           # 直接用 man 阅读器预览
```

边界用例：`man` 输出含全部 4 个子命令名与全部退出码（守护测试断言）；`.TH` 版本串与 `whichx --version` 一致；输出不含 CR 字节；`man extra` → 2；`man --json` → 2；`man --env x.json` → 2；`man -q` → 正常输出（静默无效果）。

#### 守护测试（漂移封堵）

- `CompletionGuardTests`：从 `Program.BuildRootCommand()` 取**真实命令树**（非硬编码清单），遍历全部子命令名、选项名（含长/短形式与别名）与枚举取值，逐一断言三份模板（bash/zsh/pwsh）均包含——模板漏项即构建失败，而非静默过期
- `ManGuardTests`：同样遍历真实命令树断言 man 模板覆盖率；另断言四条硬约束——`.TH` 版本串与 `JsonOut.ToolVersion` 同源、全文 LF-only（不含 `\r`）、选项连字符均为 `\-` 转义（不出现裸 `--`）、EXIT STATUS 段全量覆盖 §3 退出码表
- 维护约定（conventions §14.4）：任何命令面变更（新增/改名子命令、选项、枚举值）必须同步三份补全模板与 man 模板，守护测试使漂移成为构建失败

前置结构改造：守护测试需遍历命令树，故 `Program` 须提取 `BuildRootCommand()`（`Main` 只保留解析与调用）；退出码常量独立为 `Core/ExitCodes.cs`（conventions §14.1 Core/ 职责），供命令类与测试共用。

#### 命令面联动（conventions §14.4 六项，本版全走通）

| # | 联动项 | 本版落点 |
|---|--------|----------|
| 1 | 命令树装配处注册 | `BuildRootCommand()` 内 `CompletionCommand.Build(globals)` / `ManCommand.Build(globals)`；同一清单以注释形式固定在该处 |
| 2 | 命令类内 `Examples` 常量 | `CompletionCommand.Examples` / `ManCommand.Examples`（各 ≥2 条真实可运行示例） |
| 3 | `Output/` 结果类型 + `JsonSerializable` 注册 | **不适用**（工件命令不产生 JSON result，`--json` 直接拒绝） |
| 4 | `Docs/` 三处工件同步 | `HelpText`（const 转发 Examples）· `CompletionScripts`（新增）· `ManPage`（新增）→ 三件套补齐 |
| 5 | 守护测试 + 命令级 golden 测试 | `CompletionGuardTests` / `ManGuardTests` / `CliV4Tests` |
| 6 | stdin 批处理选项白名单 | **不适用**（v0.7 `--read0` 仅适用默认查询/resolve 的 stdin，path 与工件命令拒绝） |

#### 机器轨兼容性

v0.4 **不改变**任何既有 JSON schema、字段、退出码或 error.code 枚举：`resolve` / `path` 的 envelope、JSONL、result 字段与顺序、error.code 四项集合全部字节级不变；`completion` / `man` 不产生 JSON result（传入 `--json` 直接拒绝，退出码 2），因此 §4.2 result schema 表与 §4.3 错误码表**不新增行**。唯一允许的字节变化是 envelope `version` 字段随 `ToolVersion` 升位由 `"0.3.0"` 变为 `"0.4.0"`（§4.1 三处示例已同步）。

### 2.7 v0.5 扩展：enrichment 三件套 + NUL 输出

> v0.5 新增三项 resolve 专属 enrichment 选项（`--stat` / `--hash` / `--relative`）与一个全局输出 flag（`-0/--zero`）。enrichment 选项与现有 `--trace` / `--probe-version` 正交，可任意组合；`-0` 与 `--json` 互斥。本版零新增 NuGet 依赖、零新增退出码、零新增 error.code。

#### 2.7.1 resolve --stat

只读探测每个候选的文件大小与最后修改时间。

- **人类轨**：候选行下追加缩进注解 `stat: {N} bytes, modified {ISO 8601 UTC}`（与 `trace:` / `version:` 同款格式）；不可访问时 `stat: (inaccessible)`
- **JSON 轨**：ExtendedCandidate 追加两个条件字段（仅 `--stat` 请求时出现，未请求时整体省略）：
  - `size_bytes`（int64 | null）：文件字节长度；不可访问 → null
  - `modified_utc`（string | null）：ISO 8601 UTC 格式 `yyyy-MM-ddTHH:mm:ssZ`；不可访问 → null
- **I/O 实现**：`IFileInspector.Stat(path)` → 单次 `FileInfo` 调用取 Length + LastWriteTimeUtc；try/catch IOException / UnauthorizedAccessException → null

#### 2.7.2 resolve --hash

只读计算每个候选的内容指纹。

- **算法**：SHA-256 截断前 8 字节（16 字符小写 hex）。原始规划为 BLAKE2b，但 .NET 10 BCL 不含 BLAKE2b；SHA-256 有 SHA-NI 硬件加速、`SHA256.HashData(Stream)` 原生流式支持，对文件指纹场景性能更优，故替换。
- **人类轨**：候选行下追加缩进注解 `hash: {16-char hex}`；不可访问时 `hash: (inaccessible)`
- **JSON 轨**：ExtendedCandidate 追加条件字段（仅 `--hash` 请求时出现）：
  - `content_hash`（string | null）：16 字符小写 hex；不可访问 → null
- **I/O 实现**：`IFileInspector.ContentHash(path)` → `FileStream(Read, ReadWrite, bufferSize: 81920)` + `SHA256.HashData(stream)` 取前 8 字节 `Convert.ToHexStringLower`。**禁止 File.ReadAllBytes**（大文件 OOM 红线）。FileShare.ReadWrite 保证不锁定正在被写入的候选。
- **性能预期**：典型 CLI 可执行文件 < 200KB，单次 hash < 1ms（SHA-NI）；批处理 1000 行 × 平均 2 候选 × 100KB → 预期 < 5s。
- **算法替换记录**：原始规划 BLAKE2b → 实际采用 SHA-256/64。理由：.NET 10 BCL 不含 BLAKE2b（`System.Security.Cryptography` 无此实现，引入第三方包违反零依赖约束）；SHA-256 具备 SHA-NI 硬件加速且 `SHA256.HashData(Stream)` 原生支持流式计算，无需额外内存分配。

#### 2.7.3 resolve --relative

追加候选相对于当前工作目录的路径。

- **人类轨**：候选行下追加缩进注解 `relative: {path}`；跨根无有效相对路径时不输出此行
- **JSON 轨**：ExtendedCandidate 追加条件字段（仅 `--relative` 请求时出现）：
  - `relative`（string | null）：`Path.GetRelativePath(cwd, candidate.Path)` 的结果；跨根（Windows 不同盘符、UNC vs 本地）时 GetRelativePath 返回原绝对路径 → 检测后输出 null
- **cwd 来源**：`ToolEnvironment.Cwd`（进程启动时 `Environment.CurrentDirectory` 捕获一次，不受 `--env` 影响）
- **计算层**：Cli 层（需读环境 = 有副作用），Core 层不引入 cwd 概念
- **跨平台**：Windows 路径比较用 OrdinalIgnoreCase；Unix 用 Ordinal
- **跨根检测**：`Path.GetRelativePath` 返回值若仍以 rooted path 开头（`Path.IsPathRooted` == true），说明跨根，输出 null

#### 2.7.4 全局 -0/--zero

人类轨输出以 NUL（`\0`）结尾替代换行，适配 `xargs -0` / `find -print0` 管道惯例。

- **作用域**：全局 flag（`Recursive = true`），对所有子命令生效
- **行为**：`WriteHuman(ctx, value)` → `ctx.Zero ? Console.Write(value + '\0') : Console.WriteLine(value)`
- **互斥**：`-0 × --json` → 解析层拒绝（CliValidation.ValidateGlobals），exit 2 + stderr 错误消息
- **工件命令拒绝**：`man -0` / `completion <shell> -0` → exit 2（文档工件非记录列表）
- **批处理**：`resolve - -0` 每行结果以 NUL 结尾（一行输入一个 NUL 终止记录）
- **-q -0**（主要用例）：`resolve -q -0` → `{selected}\0`；`resolve --all -q -0` → `{p1}\0{p2}\0...`
- **path -q -0**：每目录 NUL 结尾
- **path（非 -q）+ -0**：合法，整块分组报告以 NUL 结尾（非常规用法，不拒绝）
- **stderr 不受影响**：错误、警告、verbose 提示仍按行输出

#### 2.7.5 适用矩阵

| flag | resolve | path | completion | man |
|------|---------|------|-----------|-----|
| `--stat` | ✅ | ❌（exit 2） | ❌ | ❌ |
| `--hash` | ✅ | ❌（exit 2） | ❌ | ❌ |
| `--relative` | ✅ | ❌（exit 2） | ❌ | ❌ |
| `-0/--zero` | ✅ | ✅ | ❌（exit 2） | ❌（exit 2） |

注：`--stat`/`--hash`/`--relative` 为 resolve 专属选项（非全局），注册在 ResolveCommand 内，path/completion/man 传入时由 System.CommandLine 解析层自动以 exit 2 拒绝（unrecognized option）。

#### 2.7.6 正交性声明

`--stat`、`--hash`、`--relative`、`--trace`、`--probe-version` 为独立 enrichment axis，可任意组合。组合时 ExtendedCandidate 按固定字段序输出：path / directory / path_index / trace / file_version / size_bytes / modified_utc / content_hash / relative。人类轨注解行按同一顺序缩进展示。

#### 2.7.7 EnrichmentFlags 重构

`CommandRuntime.Enrich` 签名从多参数改为 `Enrich(ResolveResult, ToolEnvironment, in EnrichmentFlags)`，其中：

```csharp
internal readonly record struct EnrichmentFlags(bool Trace, bool ProbeVersion, bool Stat, bool Hash, bool Relative);
```

任何 flag 为 true 时走 ExtendedResolveResult 路径；全部 false 时返回原 ResolveResult（v0.1 字节级兼容）。

#### 2.7.8 v0.5 机器轨兼容性

- `--stat` / `--hash` / `--relative` 为条件字段：未请求时 JSON 输出与 v0.4 字节级一致（字段不出现）
- `-0/--zero` 与 `--json` 互斥，不影响机器轨
- envelope `version` 字段随 ToolVersion 升位由 `"0.4.0"` 变为 `"0.5.0"`
- 既有 error.code 集合不变（四项）；新增的互斥拒绝走 exit 2 + stderr，不产生 JSON error
- v0.1–v0.4 全部 golden 断言不变（版本号除外）

### 2.8 v0.6 扩展：`resolve --why`（选中原因 / 遮蔽分类 / 查找范围）

> v0.6 新增 resolve 专属 opt-in 开关 `--why`。它是**解释轴**，不是文件 I/O enrichment：只从已有候选列表（`path` / `directory` / `path_index`）与平台规则派生结论，**不读候选文件、不执行候选、不枚举目录**。与 `--trace` / `--probe-version` / `--stat` / `--hash` / `--relative` / `--all` 正交，可任意组合。绝对 PATH 项的默认三段报告、无 `--why` 的 JSON、候选顺序、`-0` 与 enrichment 成本边界均与 v0.5 一致（envelope `version` 升位除外）。相对 PATH 项的 `selected` / `path` / `directory` 现为捕获 cwd 下的词法绝对路径，不再与旧的相对拼接输出字节级兼容。零新增 NuGet 依赖、零新增退出码、零新增 error.code。

#### 2.8.1 定位与边界

`--why` 解释的是 **whichx 本进程环境中的 PATH 查询**（`--env` 时为快照 PATH），**不是**调用者 shell 的完整解析。独立进程无法读取父 shell 的 alias、function、builtin 与命令 hash；不得模拟后冒充真实结果。对照：

- `where.exe` 默认搜 cwd + PATH；whichx **不搜 cwd**（§5）
- PowerShell `Get-Command` 先解析 Alias / Function / Cmdlet；whichx 只覆盖 Application（PATH）层
- POSIX `command -v` / `type` 必须看当前 shell 执行环境；whichx 作为独立进程做不到
- CreateProcess 另搜应用目录 / System32 / Windows；whichx 不对齐该序列
- POSIX 空 PATH 前缀表示 cwd；whichx 跳过空项且不占序号（§2.2，保持）

#### 2.8.2 命令面

```bash
whichx resolve python --why
whichx resolve python --all --why
whichx resolve python --why --json
```

- **短形式**：无（避免与 `-V`/`-v`/`-q`/`-a`/`-0` 混淆）
- **适用**：仅 `resolve`；`path` / `completion` / `man` 传入由解析层拒绝 → 退出码 **2**
- **`-q`**：人类轨仍只输出路径（与 enrichment 相同：quiet 丢弃解释）；`-q --json --why` 机器轨携带字段
- **stdin 批处理**：人类轨保持紧凑单行（解释字段仅 JSONL 携带，与 `--trace` 同款）
- **未命中**：人类轨仍只写 stderr（不输出 Lookup 块）；`--json` 时 `candidates=[]`、`selection` 省略、`lookup` 仍出现（查询已执行）

#### 2.8.3 遮蔽分类（纯函数，零 I/O）

每个非首项候选相对 Selected（Candidates[1]，`by` 恒为 1）判定，优先级：

| `shadow.kind` | 条件 | 人类轨用语 |
|---------------|------|-----------|
| `duplicate_path_entry` | 与 Selected 词法路径相同（Windows OrdinalIgnoreCase） | `duplicate PATH entry` |
| `later_pathext` | 同目录（`PathDiagnostics.NormalizeForComparison`）但路径不同 | `same directory, later PATHEXT` |
| `later_path_directory` | 其余（更后的 PATH 目录） | `later PATH directory` |

Unix 无 PATHEXT：同目录同名即路径相同，只会落到 `duplicate_path_entry` 或 `later_path_directory`，不会出现 `later_pathext`。

JSON（仅 `--why` 且非首项时出现于该候选对象；首项省略 `shadow`）：

```json
"shadow": { "kind": "later_path_directory", "by": 1 }
```

#### 2.8.4 选中原因与查找范围

result 级条件字段（仅 `--why` 请求时出现）：

| 字段 | 类型 | 说明 |
|------|------|------|
| `selection.path_index` | int | 命中目录在 PATH 中的 1-based 序号；未命中时整段 `selection` 省略 |
| `selection.extension` | string \| null | Windows：Selected 文件扩展名（词法，含点）；无扩展名或 Unix → `null` |
| `lookup.scope` | `"process_path"` \| `"env_snapshot"` | 本进程 PATH 或 `--env` 快照 |
| `lookup.skipped` | string[] | 故意未搜索的域；Windows 含 `app_paths`，Unix 不含 |

`lookup.skipped` 固定序：

- 全平台：`cwd` · `shell_aliases` · `shell_functions` · `shell_builtins` · `shell_hash` · `empty_path_entries`
- Windows 在 `cwd` 之后插入 `app_paths`

人类轨（非 `-q`）在 Selected 下追加 `why:` 行，报告末尾追加 `Lookup:` 段：

```
Selected:
  C:\Python\python.exe
     why: PATH[04], PATHEXT .exe

Candidates:
  1. C:\Python\python.exe
  2. D:\Scoop\shims\python.exe
     why: shadowed by 1 (later PATH directory)

PATH precedence:
  [04] C:\Python
  [11] D:\Scoop\shims

Lookup:
  scope: this-process PATH
  not searched: cwd, App Paths, aliases, functions, builtins, shell hash, empty PATH entries
  note: this-process PATH query; not caller-shell resolution
```

`--env` 时 `scope:` 为 `env snapshot PATH`。Unix 的 `why:` 行仅 `PATH[nn]`（无 PATHEXT 段）。

`--all --why`：候选行尾标注由 `shadowed by 1` 变为 `shadowed by 1 (later PATH directory)` 等；**单独 `--all` 与 v0.3/v0.5 逐字节一致**。`--why` 不带 `--all` 时 Candidates 行本身不加尾注，遮蔽原因走缩进 `why:` 行（与 `trace:` 同款）。

#### 2.8.5 字段序与正交性

ExtendedCandidate 字段序：path / directory / path_index / **shadow** / trace / file_version / size_bytes / modified_utc / content_hash / relative。

ExtendedResolveResult 顶层：command / selected / candidates / **selection** / **lookup**。

`--why` 并入 `EnrichmentFlags.Why`：任一 flag 为 true 走 Extended 路径；全 false 仍返回原 `ResolveResult`。`--why` 不触发 `IFileInspector` 任何方法。

#### 2.8.6 适用矩阵（相对 v0.5 增量）

| flag | resolve | path | completion | man |
|------|---------|------|-----------|-----|
| `--why` | ✅ | ❌（exit 2） | ❌ | ❌ |

#### 2.8.7 v0.6 机器轨兼容性

- 未传 `--why`：JSON 不出现 `shadow` / `selection` / `lookup`。绝对 PATH 项与 v0.5 字节级一致（仅 envelope `version` `"0.5.0"` → `"0.6.0"`）。相对 PATH 项的命中路径改为词法绝对路径，旧相对输出不在兼容范围内
- `--all` 不改变 JSON；`--why` 才改变
- 既有 error.code 集合不变；`--why` 传入非 resolve → 解析层 exit 2
- 候选顺序、`-0`、quiet 延迟 enrichment 均不变
- v0.6.1：无新字段。envelope `version` 为 `"0.6.1"`
- v0.6.2：无新字段、无新 error.code。envelope `version` 为 `"0.6.2"`。合法快照的字段形状不变。原先会被替换成 U+FFFD 后继续解析的畸形快照改为退出码 3
- v0.6.3：无新字段、无新 error.code。envelope `version` 为 `"0.6.3"`。FIFO、设备、socket 及指向它们的链接由可能阻塞改为读取前返回既有 `invalid_env_file`
- v0.6.4：无新字段、无新 error.code。envelope `version` 为 `"0.6.4"`。空路径与平台非法 `--env` 从泄漏未处理异常（退出码 1、stdout 空）改回既有 `env_file_not_found`（退出码 4）

## 3. 退出码表

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | `resolve` 命中；`path` 检查未发现问题 |
| 1 | 一般性失败 / 结果为否 | `resolve` 命令未命中（与传统 which 语义一致）；`path` 发现缺失或重复目录 |
| 2 | 用法错误 | 管理动作的多余参数、缺少必需名称/参数、非法 flag |
| 3 | 输入无效 | 命令名含路径分隔符/盘符/非法字符或为空串；v0.2+ `--env` 快照格式非法；v0.6.2 起快照编码非法（畸形或截断的 UTF-8/UTF-16/UTF-32）；v0.6.3 起快照路径为 FIFO、设备、socket 或指向它们的链接 |
| 4 | 资源不存在 | v0.2+ `--env` 快照文件不存在或路径是目录；v0.6.4 起空路径与平台非法路径同样归入此码，不新增错误码（**注意**：命令未命中不用 4——`resolve` 是检查型命令，"结果为否"归退出码 1） |
| 5 | 权限不足 | （预留；v0.1 对无法读取的 PATH 目录按不存在处理并 `-v` 提示，不报 5） |
| 10-63 | 暂无占用 | — |
| 124 | 超时 | （预留，无长耗时操作） |

v0.3 实际可能出现的退出码为 0 / 1 / 2 / 3 / 4（4 仅 `--env` 快照文件不存在；v0.3 两项能力均为呈现层变化，不引入新退出码）。

v0.4 实际退出码集合仍为 0 / 1 / 2 / 3 / 4（completion/man 仅使用 0 与 2；不引入新退出码）。

v0.5 实际退出码集合仍为 0 / 1 / 2 / 3 / 4（`--stat`/`--hash`/`--relative` 为 resolve 专属选项，传入其他子命令由解析层拒绝 → 2；`-0 × --json` 互斥拒绝 → 2；不引入新退出码）。

v0.6 实际退出码集合仍为 0 / 1 / 2 / 3 / 4（`--why` 为 resolve 专属选项，传入其他子命令由解析层拒绝 → 2；不引入新退出码）。v0.6.3 仅把非普通 `--env` 输入归入既有退出码 3。v0.6.4 仅把空 `--env` 与平台非法路径归入既有退出码 4。

## 4. JSON 输出

现行结构的可执行契约为 [Whichx 输出 Schema](../schemas/whichx-output.schema.json)（JSON Schema 2020-12）；[试点说明](../development/whichx-json-contract.md)区分 envelope/JSONL、字段扩展、参数相关断言与验证边界。Schema 不改变以下产品约定。

### 4.1 Envelope

```json
{
  "tool": "whichx",
  "version": "0.7.1",
  "command": "resolve",
  "ok": true,
  "result": {
    "command": "dotnet",
    "selected": "C:\\Program Files\\dotnet\\dotnet.exe",
    "candidates": [
      { "path": "C:\\Program Files\\dotnet\\dotnet.exe", "directory": "C:\\Program Files\\dotnet", "path_index": 4 },
      { "path": "D:\\Scoop\\shims\\dotnet.exe", "directory": "D:\\Scoop\\shims", "path_index": 11 }
    ]
  },
  "error": null
}
```

未命中时（`ok=false` 出错示例一）：

```json
{
  "tool": "whichx",
  "version": "0.7.1",
  "command": "resolve",
  "ok": false,
  "result": { "command": "foo", "selected": null, "candidates": [] },
  "error": { "code": "not_found", "message": "command 'foo' not found in PATH" }
}
```

> 定稿决策：`not_found` 时 `result` 不置 `null` 而是保留 `selected=null`、`candidates=[]`——未命中仍是有信息量的查询结果（确认搜索已执行且候选为空），脚本可统一从 `result` 读取，且与 stdin 批处理 JSONL 未命中行同构（§2.4）；`error` 字段同时表达"结果为否"供统一错误处理。conventions §3.2 只约定出错时 `ok=false` 与 `error` 的形状，未强制 `result` 为 `null`。

命令名非法时（`ok=false` 出错示例二，`result` 为 `null`——本例操作未执行）：

```json
{
  "tool": "whichx",
  "version": "0.7.1",
  "command": "resolve",
  "ok": false,
  "result": null,
  "error": { "code": "invalid_command_name", "message": "command name must not contain path separators: 'bin/dotnet'" }
}
```

### 4.2 各子命令 result schema

| 子命令 | result 字段 |
|--------|-------------|
| `resolve` | `command`, `selected`（string，**未命中为 `null`**）, `candidates[]`（未命中为 `[]`；元素：`path`, `directory`, `path_index`(int, 1-based)；v0.2+ `--trace` 时元素追加 `trace`：`{ "type": "binary"\|"symlink"\|"shim"\|"script"\|"unknown", "target": string\|null, "chain": [] }`；v0.2+ `--probe-version` 时元素追加 `file_version`(string\|null)；v0.3 `--all` 不改变本 schema——仅人类轨呈现变化） |
| `path` | `separator`(";"\|":"), `entries[]`（元素：`index`(int, 1-based), `directory`, `exists`(bool), `duplicate_of`(int\|null，**非重复为 `null`**)）, `missing_count`(int), `duplicate_count`(int)（`--missing`/`--duplicates` 只过滤 `entries`，两个计数恒为全量统计；v0.3 人类轨分组不影响本 schema——`entries` 恒为 PATH 原序） |

人类轨的 PATH precedence 段、`path` 的 missing / duplicate 标注均由上述同一数据模型渲染，禁止两套逻辑（conventions §3.1）。

#### v0.5 ExtendedCandidate 新增条件字段

以下字段仅在对应 flag 请求时出现于 `candidates[]` 元素中，未请求时整体省略（字节级兼容 v0.4）：

| 字段 | 类型 | 条件 | 说明 |
|------|------|------|------|
| `size_bytes` | int64 \| null | `--stat` 请求时出现 | 文件字节长度；不可访问 → null |
| `modified_utc` | string \| null | `--stat` 请求时出现 | ISO 8601 UTC `yyyy-MM-ddTHH:mm:ssZ`；不可访问 → null |
| `content_hash` | string \| null | `--hash` 请求时出现 | SHA-256 前 8 字节小写 hex（16 chars）；不可访问 → null |
| `relative` | string \| null | `--relative` 请求时出现 | 相对 cwd 路径；跨根 → null |

字段序固定（§2.7.6 / §2.8.5）：path / directory / path_index / shadow / trace / file_version / size_bytes / modified_utc / content_hash / relative。`shadow` 仅 `--why` 且非首项时出现。

#### v0.6 result 级条件字段（仅 `--why`）

| 字段 | 类型 | 说明 |
|------|------|------|
| `selection` | object \| 省略 | 未命中时省略；含 `path_index`(int)、`extension`(string\|null) |
| `lookup` | object | `scope`（`process_path`\|`env_snapshot`）、`skipped`(string[]) |
| `candidates[].shadow` | object \| 省略 | 非首项：`kind`（`later_path_directory`\|`later_pathext`\|`duplicate_path_entry`）、`by`(int，恒为 1) |

### 4.3 错误码（error.code）

`not_found` · `invalid_command_name` · `env_file_not_found`（v0.2+）· `invalid_env_file`（v0.2+）

与 §2/§3 失败场景一一对应：`not_found` → 退出码 1；`invalid_command_name` → 3；`env_file_not_found` → 4（不存在、目录，以及 v0.6.4 起的空路径与平台非法路径）；`invalid_env_file` → 3（格式非法、编码非法，或 v0.6.3 起的非普通文件，同一错误码）。`path` 检查发现问题不产生 error code（`ok=true` + 退出码 1，检查型结果由退出码与 result 计数表达）。

## 5. 平台与编码规则

本工具的核心复杂度即平台差异，规则全部在此定稿：

**Windows（win-x64）**
- PATH 分隔符为 `;`；目录项可被双引号包裹（按 Windows PATH 语义剥离）
- **PATHEXT**：同目录内的匹配顺序严格按 PATHEXT 环境变量的声明序（典型如 `.COM;.EXE;.BAT;.CMD;…`）；PATHEXT 未设置时回退该 Windows 默认序。初版示例的固定序（`.exe`/`.cmd`/`.bat`/`.com`）定稿为按 PATHEXT 实际值，以对齐真实的 shell 解析行为
- 命令名匹配规则：① 不含 `.` → 逐 PATHEXT 扩展尝试 `<name><ext>`，**不**命中无扩展名同名文件（shell 不会执行它，初版示例的空扩展项不予采纳）；② 已含 PATHEXT 内扩展名 → 仅精确匹配；③ 含 `.` 但尾段不在 PATHEXT → 先精确匹配、再按 PATHEXT 序追加
- 文件名与 PATHEXT 匹配均**大小写不敏感**（OrdinalIgnoreCase）
- Scoop shim 与 App Execution Alias（`%LOCALAPPDATA%\Microsoft\WindowsApps` 下的 0 字节重解析点）客观存在于典型 PATH 中：v0.1 仅作为普通文件命中，不判定类型——判定是 v0.2 `--trace` 的职责
- 不模拟 cmd.exe 的隐式当前目录搜索（历史行为；PowerShell 与现代 `NoDefaultCurrentDirectoryInExePath` 语义均不搜索 cwd）

**Unix（linux-x64 / osx-arm64）**
- PATH 分隔符为 `:`；无 PATHEXT 概念（忽略该环境变量），仅精确名匹配
- 文件名**大小写敏感**；macOS 默认文件系统虽大小写不敏感，whichx 仍按字面名探测、交由文件系统裁决，不做大小写枚举
- 跟随符号链接确认目标是常规文件，并通过系统的 [access(path, X_OK)](https://man7.org/linux/man-pages/man2/access.2.html) 检查调用用户的执行权限（真实 UID/GID）。探测失败就跳过，保留后续候选的原 PATH 序号。即使其他用户或组有执行位，调用用户无权执行时也不命中。
- 只判断查询时的权限。文件内容、解释器是否有效、查询后文件变化和 shell 别名都可能影响实际执行。

**编码**
- 命令名、PATH 文本与 stdout/stderr 按 UTF-8 处理（conventions §4）；命令名与 PATH 中的 Unicode（中文、空格）原样处理
- `--env` 快照文件是例外（§2.3）：按 BOM 接受 UTF-8、UTF-16 LE/BE、UTF-32 LE/BE，无 BOM 视为 UTF-8，并用严格解码器。这是为了读 Windows PowerShell 5.1 重定向写出的带 BOM UTF-16 LE，不是把 whichx 做成通用转码器
- 输出路径保留系统原生分隔符风格，不做风格转换（转换是 pathx 的领域）

## 6. 非目标

- ❌ 不执行目标命令——包括版本探测：v0.2 `--probe-version` 只读 PE 版本资源，绝不启动进程
- ❌ 不修改 PATH（只读查询；`path` 诊断只报告问题，不提供也不执行修复写操作）
- ❌ 不做 shell 级 alias / function / 内建命令解析——alias 与 function 存在于各 shell 进程内存中，whichx 作为独立进程无法可靠获取；该职责归各 shell 自带的 `Get-Command` / `type` / `command -v`
- ❌ v0.1 不查询注册表 App Paths（`HKLM\...\App Paths` 属 ShellExecute 解析域而非 PATH 搜索；如未来纳入须先在本文档升格为正式设计）
- ❌ 不做环境漂移持续对比（那是 driftx 的领域；v0.2 `--env` 仅做只读快照替换查询，对比由两次调用 + diff 组合完成）
- ❌ v0.1 不判定 shim / 符号链接 / 脚本转发类型（那是 v0.2 `--trace` 的职责）
- ❌ 不做路径风格转换与词法处理（那是 pathx 的领域）
- ~~v0.4 不引入 `resolve --hash`~~ → **v0.5 已兑现**（§2.7.2：SHA-256 截断前 8 字节）
- ~~v0.4 不引入 `resolve --stat`~~ → **v0.5 已兑现**（§2.7.1：size_bytes + modified_utc）
- ~~v0.4 不引入 `-0/--zero`~~ → **v0.5 已兑现**（§2.7.4：全局 NUL 结尾输出）
- ~~v0.4 不引入 `resolve --relative`~~ → **v0.5 已兑现**（§2.7.3：相对 cwd 路径）
- ❌ 不做 `resolve` 未命中建议（did-you-mean）——须扩张 IExecutableProbe 接口引入目录枚举 I/O，改变 §2.2"只探测存在性"核心特征；v0.6 仍不做
- ❌ v0.6 不把 `--why` 写成调用者 shell 的完整解析（alias / function / builtin / hash 不可知）；不执行 mise/asdf shim 猜真实工具路径；不默认改搜索范围（cwd / App Paths / 空 PATH 项）

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 解析 | 2.0.10（与 Pathx 同版本） | ConsoleAppFramework（暂无必要） | 官方库、自动帮助；Microsoft Learn 确认 trim-friendly / AOT-capable | ✅ |
| System.Text.Json | JSON 轨 | 内置（源生成模式） | — | 内置零外部依赖；AOT 下强制 `JsonSerializerContext` 源生成 | ✅ |
| Unix libc | 文件类型、执行权限 | 系统自带，POSIX access | 手工检查权限位 | 系统按调用者身份检查，跟随链接，无需自行推算组权限 | LibraryImport 源生成 |

产品未引入额外 NuGet 包。测试沿用 xUnit + 手写 golden 字符串断言，并以仅测试依赖 JsonSchema.Net 9.7.0 执行输出结构契约（不进入产品或 AOT 发布物）。v0.4 零新增依赖：completion 与 man 均为编译期常量字符串（conventions §14.3），不引入任何外部包。

v0.5 零新增 NuGet 依赖：`--hash` 使用 BCL 内置 `System.Security.Cryptography.SHA256`（已在框架引用中，无需额外包）；`--stat` 使用 `System.IO.FileInfo`；`--relative` 使用 `System.IO.Path.GetRelativePath`；`-0/--zero` 纯输出层逻辑。

v0.6 零新增 NuGet 依赖：`--why` 为候选列表上的纯函数分类 + 呈现，不引入文件系统 API。

## 8. AOT 发布配置

csproj 采用 [conventions.md §9.2](../conventions.md) 标准模板（`PublishAot` + `InvariantGlobalization` + `StripSymbols`；参考 `Pathx.csproj` 的 publish 阶段条件化实践）。因 AOT 不支持交叉编译，三个 RID 各在对应平台编译（CI 矩阵见 conventions §11）：

```bash
# Windows
dotnet publish src/Whichx -c Release -r win-x64
# Linux
dotnet publish src/Whichx -c Release -r linux-x64
# macOS (Apple Silicon)
dotnet publish src/Whichx -c Release -r osx-arm64
```

| RID | 产物命名 |
|-----|----------|
| `win-x64` | `whichx.exe` |
| `linux-x64` / `osx-arm64` | `whichx` |

体积与冷启动预算见 conventions §9.3（初估，待实测校准）。

## 9. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Whichx/`，测试在 `xutils-dotnet/tests/Whichx.Tests/`（conventions §5；公共库 `shared/XUtils.Cli/` 待第三个工具完成后才提取）
- 核心逻辑纯函数化：PATH 原文、PATHEXT 原文、平台规则（分隔符/大小写/扩展名匹配）与文件探测接口**全部由调用方注入**，核心内不读环境变量、不直接触碰静态文件系统 API——从而可在任意平台单测全部平台规则（含 Unix 执行权限位在 Windows 上的模拟）
- 命令级测试：xUnit，人类轨与 `--json` 轨双覆盖（手写 golden 字符串断言，对齐 pathx 实践）；`--help` 中每条示例均有对应测试（示例即契约）；`--help` 含退出码表（conventions §2）；Console 相关测试串行执行（conventions §6）
- 必测跨平台用例：自定义 PATHEXT 声明序、Windows 大小写不敏感命中、`;` 与 `:` 拆分、Unix 执行权限位（有/无 x 位）、引号包裹的 PATH 目录项、重复/缺失目录判定、相对与空 PATH 项、Unicode 目录名、PATH 未设置
- 发布：Native AOT 单文件（§8）；与未来项目的关系——whichx 几乎就是 driftx resolve 的独立前身

## 10. 交付状态

> 仓库实现已对齐本文档 v0.1–v0.6；后续任何命令面 / 退出码 / JSON schema 变更须同步更新本设计文档。本任务不实现 App Paths、did-you-mean 或新 enrichment。

### v0.4 交付状态（已发布）

> 本节规格已定稿（§2.6 全部裁决点均留裁决理由）。实现与测试已交付，合入 master 并以 `whichx-v0.4.0` 打标签发布。

#### 机器轨兼容性红线

v0.4 不改变任何既有 JSON schema、字段、退出码或 error.code 枚举。新增的 `completion` 与 `man` 子命令输出工件文本（非 JSON），传入 `--json` 直接拒绝（退出码 2）。既有 v0.1–v0.3 全部人类轨输出、JSON 字节序列、退出码与 golden 断言不变（唯一例外：版本号字段随 ToolVersion 升位从 `"0.3.0"` 变为 `"0.4.0"`）。

#### 交付清单

| 项 | 状态 |
|---|---|
| `Docs/CompletionScripts.cs`（bash/zsh/pwsh 模板） | ✅ 已交付 |
| `Docs/ManPage.cs`（roff 手册页） | ✅ 已交付 |
| `Cli/Commands/CompletionCommand.cs` | ✅ 已交付 |
| `Cli/Commands/ManCommand.cs` | ✅ 已交付 |
| `Program.BuildRootCommand()` 提取 | ✅ 已交付 |
| `Core/ExitCodes.cs` 独立 | ✅ 已交付 |
| `CompletionGuardTests.cs` | ✅ 已交付 |
| `ManGuardTests.cs` | ✅ 已交付 |
| `CliRunner.cs` + CliTests 按版本拆分 | ✅ 已交付 |
| `CliV4Tests.cs`（golden 用例） | ✅ 已交付 |

### v0.5 交付状态（已发布）

- 本文档 §2.7（`--stat` / `--hash` / `--relative` / 全局 `-0/--zero`）为 v0.5 定稿规格；实现与测试已交付，合入 master 并以 `whichx-v0.5.0` 打标签发布。csproj `<Version>` 与 `JsonOut.ToolVersion` 均为 `0.5.0`。
- **机器轨兼容性红线**：未传 `--stat` / `--hash` / `--relative` 时 JSON 与 v0.4 字节级一致（条件字段不出现）；`-0` 与 `--json` 互斥，不影响机器轨；唯一允许的字节变化是 envelope `version` `"0.4.0"` → `"0.5.0"`。零新增退出码、零新增 error.code、零新增 NuGet 依赖。
- 本版不做 App Paths、did-you-mean 或目录枚举。

### v0.6 交付状态（已发布）

- 本文档 §2.8（`resolve --why`：选中原因、结构化遮蔽分类、查找范围声明）为 v0.6 定稿规格；实现与测试已交付，合入 master 并以 `whichx-v0.6.0` 打标签发布。csproj `<Version>` 与 `JsonOut.ToolVersion` 均为 `0.6.0`。
- **机器轨兼容性红线**：未传 `--why` 时 JSON 不出现 `shadow` / `selection` / `lookup`。绝对 PATH 项与 v0.5 字节级一致（仅 envelope `version` `"0.5.0"` → `"0.6.0"`）；单独 `--all` 在绝对 PATH 项上与 v0.3/v0.5 逐字节一致。相对 PATH 项命中改为捕获 cwd 下的词法绝对路径，`.\probe.EXE` 这类旧输出不再兼容。零 I/O、零新增退出码、零新增 error.code、零新增 NuGet 依赖。
- **明确不做**：不查询注册表 App Paths；不做未命中 did-you-mean；不把 `--why` 写成调用者 shell 的完整解析；不新增 enrichment 轴。

### v0.6.1 交付状态（已发布）

- 无新 flag、无新退出码、无新 error.code。csproj `<Version>` 与 `JsonOut.ToolVersion` 均为 `0.6.1`。`-V/--version` 输出 `whichx 0.6.1`。
- 相对 PATH 目录项的命中改为已捕获 cwd 下的词法绝对路径；Unix 上 `\` 按文件名保留；环境变量的进入值与恢复值在同一把锁内读取。绝对 PATH 项与 v0.6.0 的字段形状一致（envelope `version` `"0.6.0"` → `"0.6.1"`）。
- 独立附注标签 `whichx-v0.6.1`。不覆盖 `whichx-v0.6.0`。

### v0.6.2 交付状态（已发布）

- 无新 flag、无新退出码、无新 error.code。csproj `<Version>` 与 `JsonOut.ToolVersion` 均为 `0.6.2`。`-V/--version` 输出 `whichx 0.6.2`。
- `--env` 仍按 BOM 读取既有兼容编码（UTF-8、UTF-16 LE/BE、UTF-32 LE/BE），但解码器在畸形或截断字节上失败，返回 `invalid_env_file`、退出码 3，不再静默替换为 U+FFFD。Windows PowerShell 5.1 `ConvertTo-Json` 重定向产生的带 BOM UTF-16 LE 快照保持可读。合法快照的 JSON 字段形状与 v0.6.1 一致（envelope `version` `"0.6.1"` → `"0.6.2"`）。
- 独立附注标签 `whichx-v0.6.2`。不覆盖 `whichx-v0.6.0` / `whichx-v0.6.1`。

### v0.6.3 交付状态（已发布）

- 无新 flag、无新退出码、无新 error.code。csproj `<Version>` 与 `JsonOut.ToolVersion` 均为 `0.6.3`。`-V/--version` 输出 `whichx 0.6.3`，man 页版本同源。
- `--env` 在打开前跟随链接确认最终目标为普通文件。FIFO、设备、socket 及指向它们的链接返回 `invalid_env_file`、退出码 3；不存在与目录保持 `env_file_not_found`、退出码 4；不可读文件、BOM 兼容、严格解码、resolve/path 输出与 enrichment 行为不变。
- 独立附注标签 `whichx-v0.6.3`。不覆盖既有 whichx 标签。

### v0.6.4 交付状态（已发布）

- 无新 flag、无新退出码、无新 error.code。csproj `<Version>` 与 `JsonOut.ToolVersion` 均为 `0.6.4`。`-V/--version` 输出 `whichx 0.6.4`，man 页版本同源。
- `--env` 的空路径与平台非法路径在 `EnvSnapshot` 边界归一为 `env_file_not_found`、退出码 4，不再泄漏 `ArgumentException`。FIFO、设备、socket、指向它们的链接、不可读文件、BOM 兼容与严格解码保持 v0.6.3 / v0.6.2 契约。合法快照的 JSON 字段形状不变（envelope `version` `"0.6.3"` → `"0.6.4"`）。
- 独立附注标签 `whichx-v0.6.4`。不覆盖既有 whichx 标签。

### v0.6.5 交付范围与验收

- 仅修复已复现的既定契约违约：Windows 非 UTF-8 控制台下重定向 stdout/stderr 与 UTF-8 stdin 不再误编码；Unix 具有 x 位的 FIFO/socket/设备及指向它们的链接不能成为可执行候选，不进入 trace/hash 读取。普通文件及普通文件链接保持原有次序和权限位规则。文件类型探测复用原有系统 API，不新增解析后端。
- 入口统一标准流 UTF-8 无 BOM，不改控制台代码页。进程内测试走相同解析执行函数，真实标准流由进程黑盒覆盖；JSON源生成、LF工件、NUL记录和原有换行语义保持。`--probe-version` 仍只读 PE 元数据，绝不运行候选。
- Windows/Linux 全 solution Release、对应平台 Native AOT、指定产物全部帮助示例及32种 enrichment 组合、CP936 Unicode、快照 BOM/坏编码、类型/权限/链接、JSONL/NUL及原 smoke 为本批必需门禁；原始日志绑定 SHA、实际路径/哈希。专属验收器见 tests/Whichx.Tests/aot_acceptance.py；不持久安装补全，不执行真实业务工具。macOS及未实跑 shell 单列，不改变承诺。
- 无新 CLI/JSON 字段/退出码/error.code/NuGet 依赖。兼容补丁目标 0.6.5；附注标签在通过门禁后的合并提交上创建，旧标签不动。

## v0.7.1 验收范围（2026-12-12）

Linux 普通用户验证所有者无执行权限但组或其他人有执行位的文件及其链接，首项不可用时按原序选择下一项，全不可用时返回 1 与既有 not_found，恢复权限后重新命中。保留非普通文件负例、Windows PATHEXT、所有命令、JSON 结构和退出码。Windows/Linux x64 实跑完整 .NET Release 测试、Native AOT、帮助示例、双轨查询及 smoke。旧版交付事实按下节保留。

## v0.7.0 完整范围与停止条件（2026-11-24）

1. 日常查询：`whichx git` 单路径；`whichx -a git` 全部路径；支持多个名称按输入顺序查询。任一未命中不妨碍其他名称，最大退出码收敛为1/3；无名称或参数非法为2。所有首位管理名称保留，`--` 后的名称不再解释为管理动作/选项；未知普通名称是查询未命中1。
2. 显式 `whichx resolve <name>...` 保留单查询详细报告、原stdin紧凑格式、quiet/all、全部富化选项；增加多名称。直接查询默认纯路径，显式 --trace/--probe-version/--stat/--hash/--relative/--why 时输出所请求详情；-q抑制详情。`-v`仍写stderr，不因默认简洁而失效。全部路径来自同一ResolveResult/ExtendedResolveResult。
3. JSON：单名称继续 `command=resolve` envelope，多个名称与stdin继续既有JSONL（每条result，非法名称含error，未命中selected=null）；不新增字段或另建计算逻辑。--all不改JSON。-0/--zero逐人类路径NUL终止，仍与--json互斥2。
4. 输入：`-`必须是唯一名称；--read0仅与-组合，否则2且不消费stdin。默认stdin逐行、跳过空白行、其余记录保留原文；--read0按NUL分帧，跳过空记录、保留空白/换行等原文，末条无NUL也处理。多名称不接受混入-，避免重复消费stdin。无新退出码/error.code。
5. 帮助：根帮助回答用途、默认查询、常用选项、管理入口及真实例子；详情与完整退出表放man。子帮助按任务写例子，不堆版本记录/envelope等实现术语。三shell补全识别直接查询、选项值、--、同名消歧；仍是静态脚本，不执行候选。
6. Windows stdout/stderr各自检测真实控制台并写Unicode；重定向继续无BOM UTF-8，不切代码页。复用已合入Pathx0.8.2的局部后端，不先抽大框架；stdin本版仍为UTF8字节契约。真控制台验收保留中文严格正负控制和非BMP观察器边界。
7. F15历史134：原始TRX只证明普通Release子进程曾退出134，未保留子进程stderr，根因未知。补测试退出断言的stdout/stderr诊断；Linux普通Release与AOT在同条件（普通快照、链接、FIFO、设备及链接、无效编码）下串行/并发验证。成功仅表示当前未复现，不将其宣称已找到历史根因。
8. 必需门禁：Windows/Linux全量.NET测试、原工具smoke、Release/AOT实物、所有帮助例子、新入口/多名称/stdin/NUL/富化组合/补全实际消费者、真实屏幕/管道/文件/混合重定向、Linux134专项。macOS、所有终端模拟器和真实CONIN$交互输入本轮未验证；不得冒称通过。
