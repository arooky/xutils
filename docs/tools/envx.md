# envx — 环境变量只读查询

> 版本：v0.9.2 · 技术栈：C#/.NET · 修订：2026-12-31。

> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 既有范围：保留只读查询与严格配置方言，修复真实Windows终端输入输出并提供任务帮助、静态补全和手册。已发布的v0.6.0范围及验收在文末；此前分期记录用于说明兼容来源。`./-`仍是普通文件，不做环境注入或写入。

## 现行契约

名字来自文件或管道时用[名称清单](#v080-从名称清单检查进程环境)。直接传入名称时用[多变量检查](#v070-多变量检查)，需要排除空字符串再加 `--non-empty`。单名查询会输出值，省略名称时只列出变量名。需要全部值时须[显式请求](#v090-显式列出全部变量值)。来源、名称和拆分规则见[参数与行为](#22-参数与行为)，管道输入用[标准输入规则](#23-stdin)。

检查未全部通过时仍报告全部状态，见[退出码表](#3-退出码表)与[机器结果](#4-json-输出)。§2.0 及文末各版记录用于核对旧调用与兼容修复。

## v0.9.2 名称与值的显示

`envx --file -` 逐行列名，`envx --check --names-from -` 逐行检查，任一缺失仍返回 1。两种模式的 `-q` 也转义名称。普通单名摘要、`--reveal` 的值、`--split` 的条目和错误诊断遵循同一显示规则。反斜杠、换行、回车、制表、ESC 分别显示为 `\\`、`\n`、`\r`、`\t`、`\x1b`。其他控制字符、Unicode 行段分隔符和双向控制符按码位显示，例如 `\u202e`。排序、匹配、长度统计和目录检查使用原文。

同类接口取舍（规范 §10.1）。Windows 上的 PowerShell 7.7.0 隔离进程用 `[Environment]::SetEnvironmentVariable` 在进程内设置含 ESC 和 U+202E 的合成名称及含制表的值。`Get-ChildItem Env: -Name` 返回原名，`[Environment]::GetEnvironmentVariable` 按原名读到原值。脚本要保留这些字符可读 `--json` 的 `name`、`value` 和 `entries[].raw`，列表须加 `--reveal` 才有值。单名 `-q` 和 `-q --split` 继续输出原值和拆分条目，供管道使用。默认列表与状态检查不显示值。

## v0.9.1 配置键的校验与查询

`envx --file .env` 默认只列键名。查询名为 `-` 的键用 `envx --file .env -- -`，检查多个键用 `envx --check --file .env -- - --demo`。两者都接受来自标准输入的配置。只在解析器识别的 `--` 后按字面处理这些名称，避免把选项误当成名称。裸位置名 `-` 仍返回 3，使用 `--file -` 时也无需等管道关闭。进程、用户和计算机环境的查询及进程名称清单保留原限制。

同类接口取舍（规范 §10.1）。在 Windows 上用 PowerShell 7.7.0（.NET 11.0.0）启动隔离进程，以 `[Environment]::SetEnvironmentVariable` 设置名为 `-` 和 `XU_SYNTHETIC_J04` 的合成变量。`[Environment]::GetEnvironmentVariable` 可以读取前者，给后者的名称追加 NUL 和 `ONE` 仍会读到原变量。为避免把不同键误认为同名，配置键和查询名称都拒绝 NUL。单独的 `-` 是可区分的配置键，沿用已有的 `--` 写法。配置值中的 NUL 和引号按原文保留。

## v0.9.0 显式列出全部变量值

省略名称时，`envx`、`envx --target process`、Windows 的 `user` 和 `machine` 目标、`envx --file .env` 与 `envx --file -` 默认只列名称。有人会把列表贴到工单里，任何名字下都可能保存凭据。此前环境块和配置文件均把原值放入 `EnvListReport`，文本只在 `-q` 下省略值，JSON 总是写出。现在构造报告时便省去未请求的原值。名称、来源和文件路径仍可能包含私人信息。

- 文本按名称 Ordinal 排序。`-v` 不显示值。JSON 的 `result.variables` 各项只有 `name`，省略 `value`。配置仍需完整解析和校验。
- 迁移需要全量值的旧脚本时，请在受控环境下给列出命令加 `--reveal`。文本恢复 `NAME=value`，JSON 各项增加字符串 `value`，空值保留为空字符串。文本 `-q` 始终只列名称。JSON 不受 `-q` 影响。
- `--reveal` 不带参数，仅用于列表。与位置名、`--check`、`--names-from`、`--split`、`--man` 或 `--completion` 混用时返回 2，在读取输入前拒绝。单名查询和拆分仍会显示对应内容。检查仍只给状态，空格算非空，缺失、空值与非空各自独立。

同类工具取舍（规范 §10.1，2026-12-29）。Windows 上的 PowerShell 7.7.0 隔离进程设置 `XU_EXAMPLE=sample` 后，`Get-ChildItem Env:XU_EXAMPLE -Name` 得到 `XU_EXAMPLE`，`(Get-Item Env:XU_EXAMPLE).Value` 得到 `sample`。采用分开列名与取值的做法。保留 `printenv` 风格的全量文本输出供显式请求，避免默认把值写入终端或日志。验收同时检查无名列表不含合成原值、显式导出保留空值与空格、单名查询可读、检查结果不变，以及冲突用法不读取标准输入。

## v0.8.0 从名称清单检查进程环境

在 `names.txt` 每行写一个名字，例如 `PATH` 和 `ENVX_DEMO`，再运行 `envx --check --names-from names.txt`。用 `envx --check --non-empty --names-from - --json` 从标准输入读同一份清单，额外要求值非空。`printenv PATH ENVX_DEMO` 只打印已找到的值，缺项返回 1。Envx 检查按输入顺序逐一给出名字和状态，重复项分别计数，便于排查缺项而无需记录值。

- 只检查当前进程。`--names-from` 需要 `--check`，只能出现一次。不能混用位置名、`--target`（包括显式 `process`）、`--file`、`--split`、补全或手册。组合错误返回 2，在读清单之前结束。`-` 表示标准输入，`./-` 仍是普通文件。
- 文件和重定向输入采用严格 UTF-8，可带一个起始 BOM。Windows 交互式控制台按 Unicode 读入后以 UTF-8 计量。用 LF 或 CRLF 分行，最后一行可不带换行。无注释、引号、转义或裁剪规则，`#` 和开头的减号按名字处理。不允许空清单、空白行、单独的 `-`、`=`、NUL 或孤立 CR。上述错误返回 3 和 `invalid_name`，编码错误为 `invalid_encoding`。清单不接受赋值内容，错误诊断不包含原行。
- 清单最多 1 MiB（含 BOM 与换行）、65,536 项，单名最多 32,767 个 UTF-16 代码单元。超限返回 3 和 `invalid_input`。文件沿用配置文件的普通文件及读取句柄校验，缺失或非普通文件返回 4，拒绝读取返回 5。标准输入读取失败返回 1 和 `io_error`。整份校验通过才查询，任何输入错误都没有部分结果。
- 每项与位置名检查相同。清单模式末尾增加总数、缺失数、空值数和通过数，`-q` 只列未通过的名字。JSON 保留 `target="process"`、`file=null`、`non_empty` 和 `checks`，仅清单模式还提供 `result.summary`，含 `total`、`missing`、`empty`、`passed` 四个整数。默认空值也通过，启用 `--non-empty` 时空值不通过。全部满足返回 0，否则返回 1 和 `check_failed`，保留所有状态和汇总。检查报告不含变量值或值长度。

## v0.7.0 多变量检查

`envx --check [--non-empty] [--target 目标 | --file 来源] 名称…` 沿用平坦命令。默认逐项检查存在性，空字符串也通过。加 `--non-empty` 要求每项都存在且长度大于零，不去空格、不解释引号。全部通过返回 0，任一不满足返回 1，仍报告每一项。与逐个运行 `printenv` 相比，检查只报告状态，便于在构建日志中排查配置。

- 至少一个名字，禁止和 `--split`、手册、补全混用，`--non-empty` 需要 `--check`。组合错误为 2。全部名字先按单名规则验证，错误为 3，不读取 stdin，不输出部分检查。减号开头名称放在 `--` 后。非检查模式下仍拒绝多个名字。
- 按输入顺序保留原拼写和重复项。同一来源按其键比较规则复用首次查询状态。Windows 环境按 OrdinalIgnoreCase，Linux 环境按 Ordinal，文件和 stdin 两端均按 Ordinal，配置重复定义仍取最后一条。每次调用只解析一次配置，环境按请求名读取，不承诺原子快照。
- 默认每行 `状态<TAB>名称`，状态为 `missing`、`empty`、`non_empty`。名称中的反斜杠、制表符及换行转义为 `\\`、`\t`、`\r`、`\n`。人类轨 `-q` 只列未通过的名字，全通过无输出。`-v` 只追加来源，`-q` 优先。任何检查模式均不输出变量值或长度。
- JSON 使用原 envelope。检查专属 `result` 含 `target`、`file`、`non_empty`（是否要求非空）和 `checks` 数组，每项仅含 `name`、`state`、`passed`。全部通过时 `ok=true,error=null`，未通过时 `ok=false,error.code=check_failed`，两者都保留完整检查结果。参数、来源、解析或读取失败仍按原错误表处理，JSON 语义错误的 `result=null`。单查、列表、拆分结果字段不变。
- 帮助示例 `envx --check PATH ENVX_DEMO`、`envx --check --non-empty --file .env FOO EMPTY`。以临时进程变量、真实文件、管道核对三态及两种判定，覆盖空白、大小写、重复、非法后项、来源错误、文档互斥、无原值及旧契约。

## v0.6.2 日常帮助

先列出查询和拆分 PATH 的示例并改用中文栏目。前 15 行提供首条实际调用，完整参数继续可查。原有命令、数据输出和退出码不变。

## v0.6.1 兼容补丁

普通文件重定向及双流合写保留实际写入顺序。

## 1. 一句话定位

检查多个变量是否存在或非空、查询环境变量、从 KEY=VALUE 配置文本取值，或拆分 PATH 并标注缺失及重复目录。默认读取当前进程环境。省略名称且未开启检查时默认只列名称，显示全部值需加 `--reveal`。`--file -` 从标准输入读取配置，`./-` 仍表示名为 `-` 的文件。所有查询均只读。

本文面向维护者，记录命令契约和验收要求。日常使用见 `envx -h`，完整参考见 `envx --man`。

核心边界（防止功能膨胀）：

- 缺省只读 `Environment.GetEnvironmentVariable(..., target)` / `GetEnvironmentVariables(target)`；不写 User/Machine 注册表，不改环境。
- v0.4：`--file <path>` 只读解析 KEY=VALUE 文本。查单名 / 列出都针对该文件。不把文件合并进进程环境，不 `SetEnvironmentVariable`，不递归 include。
- v0.5：`--file` 参数与 `-` Ordinal 相等时，用原始标准输入读至 EOF，再走与普通文件相同的严格 UTF-8 和 `EnvFileParser`。不经 `Console.In` 文本重编码。查询 / 列出 / `--split` 只看这份解析表，不回退进程环境。`./-` 仍按普通文件探测。
- `--file` 与 `--target` 同现 → 退出码 **2**。缺省不加 `--file` 时查/列行为与 v0.3 相同（仅 `version` 升位）。
- Windows 上 `user`/`machine` 走对应 BCL 目标。非 Windows 上若 OS 不支持该目标 → 退出码 **3**（`unsupported_target`），不假装写成注册表，也不让 BCL 把 User/Machine 静默落到 Process。
- 环境块、读文件与读 stdin 都是 I/O，不是纯函数；进程目标测试必须 `SetEnvironmentVariable` 实写进程环境再读；`--file` 测试必须实建临时文件再读；`--file -` 测试必须由子进程写入原始字节。测试**禁止**写入 User/Machine，禁止读取真实秘密。

### 1.1 与 whichx / kvx 的分界

| | envx | whichx | kvx |
|--|------|--------|-----|
| 动作 | 查一个变量是否存在及其值；无参数时只列名称 | 解析命令会执行哪个文件 | inspect / get / 只读 diff 配置文件 |
| 数据源 | 进程 / User / Machine 环境块，或 `--file` 的 KEY=VALUE 文本 | PATH 上的可执行文件 | `.env` / INI / TOML 子集 |
| PATH | `--split` 时按分隔符拆开并标 missing/duplicate | `path` 子命令专做 PATH 健康检查 | 不做 |
| 退出码 | 存在=0，不存在=1；列出完成=0；文件不存在=4 | `resolve` 未命中=1；`path` 发现缺失/重复=1 | get 缺键=1；diff 有差异=1 |
| 写环境 | 不做 | 不做 | 不做 |

脚本里「这个变量有没有、值是什么 / 某目标环境块或一份 `.env` 文本里有哪些变量」用 envx；「系统会执行哪个 git」用 whichx；「这份配置文件 inspect/get/diff（含 `export` 前缀、INI、TOML）」用 kvx。`envx --split PATH` 与 `whichx path` 可能看起来像，但前者是通用 PATH 类变量拆分，后者绑定命令解析语义（PATHEXT、占位符展开、候选次序）。不复制 whichx 的 resolve / PATHEXT / `--env` 快照。不复制 kvx 的 `export` 剥离、INI 节、TOML。

### 1.2 对标与取舍

| 工具 | 核心能力 | envx 采纳 | envx 不采纳 |
|------|----------|-----------|-------------|
| POSIX `printenv` 无参数 | 列出全部 `NAME=value` | 无位置参数列名称，显式 `--reveal` 时输出 `NAME=value` | 环境块原始顺序（本版按名字 Ordinal 排序） |
| POSIX `printenv NAME` | 打印值；未设置非零 | 存在才给出值 | — |
| POSIX `test -n "${NAME+x}"` | 区分未设置与空值 | 空值仍算存在（退出码 0） | shell 表达式 |
| Windows `set NAME` | 列出前缀匹配 | 精确一名，无参数列出名称 | 前缀匹配、赋值 |
| Windows `setx` | 写入 User/Machine | 只读对应目标 | 任何写入 |
| dotenv / `.env` | `KEY=value`、`#` 注释、`export` 前缀、加载进环境 | 单行 `KEY=VALUE`、整行 `#` 注释、空行跳过 | **`export` 前缀（非法行退出 3）**、插值、多行值、引号展开、加载进进程环境、递归 include |

入口形态（conventions §1.1）：只有一个核心动作——「查看指定目标的变量」，故 **平坦式**（无子命令）。`[name]` 是名词参数；省略则列出；`--split` / `--target` / `--file` 是修饰。

## 2. 命令面

```
envx [options] [name]
envx [options] --reveal
envx [options] --check [--non-empty] name [name ...]
envx [options] --check [--non-empty] --names-from <path|->
```

平坦设计下 JSON `command` 字段恒等于工具名 `envx`。

| 位置参数 | 约束 |
|----------|------|
| `[name]` | 普通查询可选一个。检查时使用位置名称或名称清单，二者互斥 |
| 省略 | 普通查询默认列出指定目标的全部变量名。检查时未提供 `--names-from` 则返回 2 |
| 单独 `-` | 仅在指定 `--file` 且名称位于 `--` 之后时允许，其他情况返回 3 |
| 空字符串 / 仅空白 | 输入无效（退出码 **3**），不发起查询 / 不列出 |
| 名称含 `=` 或 NUL | 输入无效（退出码 **3**） |

### 2.0 版本分期

<details>
<summary>展开历次版本的能力与兼容差异</summary>

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 查一个进程环境变量的存在与值；`--split` 按平台分隔符拆开并标 missing/duplicate；双轨输出；存在=0、不存在=1 | 最小可用集 |
| v0.2（已发布） | 无位置参数时列出当前进程环境块全部变量（对齐 printenv 无参数；人类轨 `NAME=value`，`-q` 只印 `NAME`） | 已合入并以 `envx-v0.2.0` 打标签 |
| v0.3（已发布） | `--target process\|user\|machine`（缺省 `process`） | 已合入并以 `envx-v0.3.0` 打标签 |
| v0.4（已发布） | `--file <path>` 从 KEY=VALUE 文本只读解析 | 已合入并以 `envx-v0.4.0` 打标签 |
| v0.4.1（已发布） | 不新增 flag。`--file` 收紧为严格 UTF-8；区分文件不存在与读失败；Windows 非法文件名映射为 `invalid_path` | 已合入并以 `envx-v0.4.1` 打标签。不覆盖 `envx-v0.4.0` |
| v0.4.2（已发布） | 不新增 flag。`--file` 在打开前拒绝目录以外的非普通文件（FIFO、字符/块设备、socket，以及指向它们的链接），与目录一样返回 `not_found`（退出码 4） | 已合入并以 `envx-v0.4.2` 打标签。不覆盖 `envx-v0.4.1` |
| v0.5.0（已发布） | 不新增 flag。`--file` 参数精确为 `-` 时从原始标准输入读整份 KEY=VALUE 至 EOF；`./-` 仍是普通文件 | envelope `version` 与 `-V` 为 `0.5.0`。读取 stdin 失败为 `io_error`（退出码 1，`result` 为 null）。不覆盖 `envx-v0.4.2` |
| v0.5.1（已发布） | 兼容修复 trim 规则：Unicode 空白行与其缩进的整行注释应跳过；值保持原样。双平台专属验收补齐 | 不新增 flag、字段或错误码，不覆盖旧标签 |
| **v0.6.0（已发布）** | 真实Windows终端Unicode输入输出、任务帮助、`--completion`及`--man`；修复`--`后的减号名称查询 | 严格UTF8重定向、既有JSON字段及业务0/1保留；详细范围见文末 |
| v0.8.0 | `--check --names-from` | 读取清单并汇总各项状态 |
| v0.9.0 | `--reveal` | 只在显式请求时列出所有值 |
| v0.9.1 | 配置键 | 拒绝名称中的 NUL，允许通过 `-- -` 查询单减号键 |
| v0.9.2 | 终端显示 | 名称与值可见转义，单名安静查询保留原值 |
| v0.7.0 | `--check`、`--non-empty` | 多变量状态检查，见文首 |
| 更后 | set / unset / 持久化写入 / dotenv 注入 | 明确非目标，见 §6 |

</details>

v0.4 兼容：不传 `--file` 时，查询/列出规则、人类轨摘要、`--target`、退出码与 v0.3 相同。JSON `result` 增加可空 `file`（缺省 `null`）；当时 envelope `version` 升为 `0.4.0`。`--file` 时 `target` 为 `"file"`，`file` 为调用方给出的路径原文。

v0.4.1 兼容：命令面与 v0.4.0 相同，不做 set/unset。envelope `version` 与 `-V` 为 `0.4.1`。相对 v0.4.0，`--file` 按严格 UTF-8 解码（非法或截断序列为 `invalid_encoding`，退出码 3）；文件不存在为退出码 4，已确认存在后的读失败为退出码 5；Windows 非法文件名映射为 `invalid_path`（退出码 3）。

v0.4.2 兼容：命令面与 v0.4.1 相同，不新增 flag、不新增 `error.code`、不升 minor。相对 v0.4.1，`--file` 指向 FIFO、字符/块设备、socket，以及指向它们的符号链接时，在打开前返回 `not_found`（退出码 4），不再阻塞，也不再把 `/dev/null` 读成空文件。普通文件、指向普通文件的符号链接、权限不足 5、Windows 非法文件名 `invalid_path` 与严格 UTF-8 不变。envelope `version` 与 `-V` 为 `0.4.2`。

v0.5.0 兼容：不传精确的 `--file -` 时，查询 / 列出、普通文件探测与错误优先级、`--target`、人类轨与 JSON `result` 字段集合与 v0.4.2 相同，仅 envelope `version` 与 `-V` 升为 `0.5.0`。`--file -` 的 `target` 仍为 `"file"`，`file` 为 `"-"`。空 stdin 等价空 map。读 stdin 失败为 `io_error`（退出码 1，`result` 为 null）。`--file` 与显式 `--target` 冲突、无名称的 `--split`、非法名称在读取 stdin 之前拒绝。普通文件仍先探测再校验名称，错误优先级不变。

v0.4+ 扩展**不得**把 envx 做成 `setx` 或 dotenv 注入器。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4）。查单名与人类轨来自同一 `EnvReport`；列出与人类轨来自同一 `EnvListReport` |
| `-q, --quiet` | 只输出结果本身：查单名、未拆分时 stdout 一行即值；`--split` 时每行一个条目原文；未设置时 stdout 为空。无参数列出时每行只印 `NAME`。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式：查单名时人类轨追加 `source <target>` 与 `length`（原始值字符数；未设置时 length 为 0）。`--file` 时 `source` 为 `file`。列出时不增加摘要行或值 |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本。版本输出 `envx 0.7.0` |

本工具无修改系统状态的操作，故不提供 `--dry-run`。

工具专有选项：

| Flag | 说明 |
|------|------|
| `--split` | 若变量存在，按平台 PATH 分隔符拆开条目并标注 missing / duplicate。未设置时仍按「不存在」处理，不拆。**无 `<name>` 时为用法错误（退出码 2）** |
| `--target <store>` | 读取目标：`process`（缺省）、`user`、`machine`。取值大小写敏感，仅接受这三个小写词。与 `--file` 同现 → 退出码 **2** |
| `--names-from <path>` | 与 `--check` 一起逐行检查进程环境，`-` 读标准输入。文件、编码和大小限制见[名称清单](#v080-从名称清单检查进程环境) |
| `--reveal` | 仅列出时，显式请求全部原值。文本 `-q` 只列名称，JSON 保留显式请求的值 |
| `--check` | 逐项检查一个或多个名字，保留顺序和重复项，不返回变量值 |
| `--non-empty` | 与 `--check` 同用，要求每项的值均非空。两开关均不接受附带值 |
| `--file <path>` | 从该路径的 KEY=VALUE 文本只读解析，不读进程环境。参数精确为 `-` 时改为读原始 stdin 至 EOF。缺省不加 |
| `--completion <shell>` | 单独生成bash、zsh或pwsh补全；不查询配置/环境，不占用位置名 |
| `--man` | 单独输出完整手册 |

### 2.2 参数与行为

#### `--file <path>`（v0.4）

把数据源从环境块换成一份文本文件。查单名与无参数列出都只看该文件；**不读、不写进程环境**，不把文件合并进 `Environment`。

```bash
envx --file .env
envx --file .env FOO
envx --json --file .env FOO
envx --split --file .env PATH
```

规则：

- `--file` 与 `--target` 同现 → `error.code="usage"`，退出码 **2**。在读文件 / 读环境块之前判定（显式写出 `--target` 即算同现，含 `--target process`）
- `--file` 缺路径 → 退出码 **2**（解析期）
- 路径为空 / 仅空白 / 含当前 OS 非法字符 → `error.code="invalid_path"`，退出码 **3**。Windows 上 `|` 等非法文件名由系统以 `IOException`（`ERROR_INVALID_NAME`）拒绝，仍映射为 3，而不是权限错误。Unix 上 `|` 可以是合法文件名，不因该字符本身拒绝
- 文件不存在（含目录及其他非普通文件）→ `error.code="not_found"`，退出码 **4**。不回落到进程环境。不用 `File.Exists == false` 概括权限失败（无权限时它也返回 false）
- 无权读文件，或已确认文件存在之后的拒绝访问 / 共享冲突 → `error.code="permission_denied"`，退出码 **5**。不把其余 `IOException` 改判成输入错误。诊断只含路径与原因，不回显文件正文，也不转储进程环境
- 读文件是 I/O；测试必须实建临时文件，禁止把磁盘内容当成纯计算
- `--file` 字节按严格 UTF-8 解码：接受并剥离 UTF-8 BOM（`EF BB BF`）。非法首字节、非法后续字节或截断的多字节序列 → `error.code="invalid_encoding"`，退出码 **3**。不替换成 U+FFFD，不输出已读到的部分键值。合法字符 U+FFFD（字节 `EF BF BD`）是普通值，不因此拒绝。不根据 UTF-16/UTF-32 BOM 切换编码。行结束为 `\n` / `\r\n` / `\r`。stdin 与普通文件共用这套解码，不另做 UTF-16 或 shell dotenv
- 解析器是纯函数（输入文本 → 键值表）；打开/读取文件与读取 stdin 在运行时
- 参数与 `-` Ordinal 相等时走下文「`--file -`」，不把 `-` 当字面路径。`./-`、`.\-` 以及其他路径仍走本节的普通文件探测与错误映射

文件方言（**不是** dotenv 注入器，也不是 kvx 的 dotenv/INI 方言）：

- 跳过空行（trim 后长度为 0）
- 跳过整行注释：trim 后以 `#` 开头
- 其余行必须是 `KEY=VALUE`：按**第一个** `=` 切开。缺 `=` → `error.code="invalid_line"`，退出码 **3**（首条非法行即失败，不部分输出）
- 键取第一个 `=` 左侧去掉两端空白后的内容。若为空或含 NUL，返回 `invalid_line` 和退出码 **3**。只报告行号和原因，不回显原行
- 值：`=` 右侧原样保留（含前导/尾随空白、嵌入 `#`、引号字符）；不剥引号、不插值、不把 `#` 当行内注释
- **`export` 前缀是非法行**：trim 后若以 `export` + 空白（空格或 TAB）开头 → `invalid_line`，退出码 **3**。不剥离关键字。`export=1`（键名为 `export`、无空白）仍合法
- 重复键：**后写覆盖**（last wins）；列出按名字 **Ordinal** 排序（与环境块列出同一取舍）
- 查找按名字 **Ordinal** 精确匹配（大小写敏感），**不**沿用 Windows 进程环境的大小写不敏感语义
- 不做递归 include / `source` / 多文件
- `--split` 仍可对文件里已设置的 PATH 类值生效（分隔符与 missing/duplicate 规则同环境块）

`--file` 可与查单名、列出、`--split` 组合；`--split` 仍要求有 `<name>`。列出人类轨不因 `--file` 额外打摘要行；JSON `result.target` 为 `"file"`，`result.file` 为路径原文（stdin 时为 `"-"`）。

#### `--file -`（v0.5）

只有 `--file` 的参数与字符串 `-` 按 Ordinal 完全相等时，从原始标准输入读到 EOF，作为整份 KEY=VALUE 文本。`./-`、`.\-` 以及任何其他路径都不是这个哨兵。

```bash
envx --file -
envx --file - FOO
envx --json --file - FOO
envx --split --file - PATH_LIKE
```

规则：

- 字节来自 `Console.OpenStandardInput()`，读至 EOF。不用 `Console.In`、`StreamReader` 或控制台代码页，因此非法 UTF-8 不会先被重编码成 U+FFFD
- 读完后的解码与解析复用普通文件：可选剥离 UTF-8 BOM、严格 UTF-8、`EnvFileParser`。不新增 UTF-16/UTF-32，不接受 `export` 前缀、插值或引号展开
- 键 Ordinal、重复键后写覆盖、值原样保留、列出按名字 Ordinal 排序，与文件相同
- 查询、列出、`--split` 都来自这份解析表，绝不调用 `GetEnvironmentVariable` / `GetEnvironmentVariables`
- 报告沿用 `target="file"`、`file="-"`。不增加、不删除 result 字段
- 空流（0 字节）等价空 map：列出退出码 **0**（`variables` 为 `[]`）；查询缺失键退出码 **1**（`not_set`，result 仍是报告）
- 坏字节 → `invalid_encoding`，退出码 **3**；坏行 → `invalid_line`，退出码 **3**。`result` 为 null，不输出部分键值，诊断不回显正文
- 读取 stdin 本身失败（流抛出 I/O 错误）→ `error.code="io_error"`，退出码 **1**，`result` 为 null。不解析已读到的部分字节，诊断不含正文，也不把该失败改判成 `permission_denied` 或 `not_found`
- 下列错误在读取 stdin **之前**拒绝。stdin 保持打开、对端不关闭时，这些调用也必须退出，不能卡在读 EOF：`--file` 与显式 `--target` 同现（退出码 **2**）、无名称却 `--split`（退出码 **2**）、非法名称（退出码 **3**，含空、仅空白、未放在 `--` 后的单独 `-`、含 `=` 或 NUL）、以 `-` 开头且不是单独 `-` 的未知选项（退出码 **2**）
- 普通文件的错误优先级不变：仍先探测并读取，再校验名称与 `--split`。缺文件再加上非法名称，或无名称的 `--split`，仍是 `not_found`（退出码 **4**），不会提前变成 2 或 3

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
- 与 `--file` 同现 → 退出码 **2**（见上）

#### 无 `[name]` — 列出全部变量（v0.2；v0.3 按 `--target` 选块；v0.4 亦可按 `--file`）

省略名称参数时，读取**指定目标**的全部变量，按变量名 **Ordinal** 升序输出。Hashtable 无序，Ordinal 排序是对 printenv「块序」的显式取舍，便于测试与人类阅读。`--file` 时列出该文件解析后的键（后写覆盖之后），同样 Ordinal 排序。

```bash
envx
envx -q
envx --json
envx --target process
envx --file .env
```

规则：

- 数据源是环境块或文件 I/O，不是纯函数；进程目标测试须 `SetEnvironmentVariable` 实写再读。测试禁止写 User/Machine。`--file` 测试须实建临时文件
- 默认文本每行 `NAME`。显式 `--reveal` 后每行 `NAME=value`，值为空时输出 `NAME=`。值原样写出，包含嵌入换行。
- 列出人类轨不着色（信息不依赖颜色）
- `-q` 每行只印 `NAME`，包括与 `--reveal` 同用时
- `-v` 不额外打摘要行；`-q` 与 `-v` 同现时 `-q` 优先
- `--json` 使用列出专用 result（`listed=true` + `variables` + `target` + `file`），不把字段并进单名 `EnvReport`，以免破坏 v0.1 字段形状
- `--split` 无名称 → 退出码 **2**（`error.code="usage"`）
- 列出完成 → 退出码 **0**（含空环境块 / 空文件）；不是检查类「结果为否」

#### `[name]` — 待查询的环境变量名

给出名称时恰好查询这一名。查询的是 `--target` 指定的环境块，或 `--file` 指定的文件。缺省 `process` 且无 `--file` 时行为与 v0.3 一致。

```bash
envx PATH
envx --json PATH
envx --target process PATH
envx --file .env FOO
```

输入来源：

- 名称按调用方原样用于查询与输出
- 环境块：Windows 上查找大小写不敏感（操作系统语义），Unix 大小写敏感
- `--file`：查找 **Ordinal** 精确匹配，Windows 上 `FOO` 与 `foo` 也是两名
- 减号开头的名称放在 `--` 后，如 `-- -Name`。单独的 `-` 只允许用于 `--file` 的字面查询和检查。
- 空串、仅空白或不符合上述限制的单独 `-` 返回 **3**。
- 单名查询多传位置参数返回 **2**。

存在性规则（v0.1 定稿，v0.4 沿用；`--file` 查的是解析表而不是 `GetEnvironmentVariable`）：

- 环境块：`Environment.GetEnvironmentVariable(name, target)` 返回 `null` → **未设置**，退出码 **1**
- `--file`：解析表中无该键 → **未设置**，退出码 **1**（不回落进程环境）
- 返回空字符串 / 文件中 `KEY=` → **已设置且值为空**，退出码 **0**
- 返回非空字符串 → **已设置**，退出码 **0**
- 读环境块与读文件都是 I/O，不得当成纯函数
- 不写、不展开条目内的 `%VAR%` / `$VAR`（该目标给出的已是所见的值；Windows User/Machine 上 BCL 可能展开 `REG_EXPAND_SZ`，本版不另做展开）

成功（已设置）时人类轨（默认）输出摘要，字段来自同一 `EnvReport`：

```
name     PATH
exists   true
value    C:\\Windows\\system32;C:\\Windows
```

未设置时人类轨仍输出摘要（`exists false`，无 `value` 行），退出码 **1**；JSON `ok=false` 且 `error.code="not_set"`，`result` 仍给出报告。

`-q` 时：已设置则 stdout 为值本身（可为空行）；未设置则 stdout 为空。

`-v` 且非 `-q` 时，摘要后追加（`source` 为实际目标词：缺省 `process`，`--file` 时为 `file`）：

```
source   process
length   <int>
```

`-q` 与 `-v` 同现时 `-q` 优先。

#### `--split` — PATH 类拆分

仅当给出 `<name>` 且变量**已设置**时拆分。分隔符：Windows `;`，Unix `:`（`Path.PathSeparator`）。无 `<name>` 时 `--split` 为用法错误（退出码 **2**）。可与 `--target` / `--file` 组合：拆的是该目标上的值。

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
[01] C:\\Windows\\system32
[02] D:\\OldTools              missing
[03] C:\\Windows\\system32      duplicate of [01]
```

`-q --split`：每行一个条目原文（无 missing/duplicate 标注）。统计写入 JSON / 默认人类轨。

失败场景：

- 多余位置参数 / 未知 flag / `--split` 无名称 / `--file` 与 `--target` 同现 / `--file` 缺路径 → 退出码 **2**（解析期或进入动作后的 usage；人类轨写 stderr；`--json` 未成功进入命令动作时不保证 envelope）
- 空名称 / 未按配置键规则使用的 `-` / 含 `=` 或 NUL → `error.code="invalid_name"`，退出码 **3**
- 未知 `--target` → `error.code="invalid_target"`，退出码 **3**
- 当前 OS 不支持该 `--target` → `error.code="unsupported_target"`，退出码 **3**
- `--file` 路径为空或含非法字符 → `error.code="invalid_path"`，退出码 **3**
- `--file` 非法行（缺 `=`、空键、键含 NUL、`export` 前缀）→ `error.code="invalid_line"`，退出码 **3**
- `--file` 含非法或截断 UTF-8（含 stdin）→ `error.code="invalid_encoding"`，退出码 **3**（`result` 为 `null`，不输出部分键值，也不把坏字节换成 U+FFFD）
- `--file` 文件不存在（含目录及其他非普通文件）→ `error.code="not_found"`，退出码 **4**。不适用于精确的 `--file -`
- `--file` 无权读取，或文件已存在但读取失败 → `error.code="permission_denied"`，退出码 **5**。stdin 读失败不是 5
- `--file -` 读取原始流失败 → `error.code="io_error"`，退出码 **1**（`result` 为 `null`，无部分结果、诊断不含正文）
- 变量未设置 → `error.code="not_set"`，退出码 **1**（`result` 仍给出报告）

查询完成且变量已设置 → 退出码 **0**（`ok=true`），无论值是否为空、拆分后是否有 missing/duplicate。列出完成 → 退出码 **0**。

### 2.3 stdin

`--check --names-from -` 从标准输入读取[逐行名称清单](#v080-从名称清单检查进程环境)，只查进程环境。

`--file` 参数精确为 `-` 时，读的是整份 KEY=VALUE 文本，不是名称列表。一次调用只读到 EOF 一次。`envx --file - -- -` 从管道中查询名为 `-` 的配置键，省略中间的 `--` 则返回 **3**。

### 2.4 常用任务示例（帮助选取其中常用项，每条都有对应测试）

以下示例真实可运行。缺省与 `--target process` 读取**当前进程**环境块（环境块是 I/O）；默认开发机上 `PATH` 已设置。`--file` 示例在含 `.env` 的目录下运行（测试用临时文件）。

示例 1 — 列出全部变量：

```bash
envx
# → stdout: 每行 NAME（Ordinal 排序），含 PATH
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

示例 4 — 从 `.env` 列出：

```bash
envx --file .env
# → stdout: 每行 NAME（该文件解析结果，Ordinal 排序）
# → 退出码: 0
```

示例 5 — 从 `.env` 查一名：

```bash
envx --file .env FOO
# → stdout: name / exists true|false / value（存在时）
# → 退出码: 0（FOO 在文件中）或 1（不在）
```

示例 6 — 从原始 stdin 列出：

```bash
envx --file -
# 标准输入是整份 KEY=VALUE 文本（可为空）
# → stdout: 每行 NAME（解析结果，Ordinal 排序）
# → 退出码: 0
```

示例 7 — 从原始 stdin 查一名：

```bash
envx --file - FOO
# → stdout: name / exists true|false / value（存在时）
# → 退出码: 0（FOO 在 stdin 中）或 1（不在）
```

「未设置=1 / 空值=0 / `--split` missing+duplicate / `-q` 只印 NAME / 未知 target=3 / `--file` 与 `--target` 同现=2 / 文件不存在=4 / `export` 前缀=3 / `--file -` 坏 UTF-8=3 / 读 stdin 失败=`io_error`」用测试覆盖；其中「临时 `.env` 查存在=0 / 不存在=1」覆盖示例 5，「原始字节 stdin 列出 / 查 FOO」覆盖示例 6 与 7。`--file -` 的用法错误与非法名称在 stdin 保持打开时仍须退出。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

**检查语义（查单名）**：envx 回答「这个环境变量是否已设置」。

- **已设置（含空值）→ 0**。
- **未设置 → 1**。JSON 用 `exists=false` 与 `error.code="not_set"` 表达。

**列出语义（无名称）**：列出完成 → **0**（不是检查类「结果为否」）。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 / 结果为是 | 全部检查通过；变量已设置（值可为空）；无参数时列出完成 |
| 1 | 一般性失败 / 结果为否 | 检查未全部通过（`check_failed`，保留全部状态）；变量未设置（`not_set`，result 仍在）；`--file -` 或 `--names-from -` 读取 stdin 失败（`io_error`，result 为 null） |
| 2 | 用法错误 | `--reveal` 用于列表以外的操作、`--names-from` 缺路径或与其他来源混用、未知 flag、多余名称参数、`--split` 无名称、`--target` 缺值、`--file` 缺路径、`--file` 与 `--target` 同现 |
| 3 | 输入无效 | 空或超限清单、空名称、未按配置键规则使用的 `-`、名称含 `=` 或 NUL、未知 `--target`、当前 OS 不支持该 `--target`、`--file` 路径为空或含非法字符、文件或 stdin 含非法行（缺 `=` / 空键 / 键含 NUL / `export` 前缀）、文件或 stdin 含非法或截断 UTF-8 |
| 4 | 资源不存在 | `--file` 或 `--names-from` 指定的文件不存在（含目录及其他非普通文件） |
| 5 | 权限不足 | `--file` 或 `--names-from` 无权读取，或普通文件已存在但读取失败。拆分条目无权限仍按 missing。stdin 读失败走退出码 1 的 `io_error` |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | 预留（本版无超时控制，不会出现） |

本版实际可能出现的退出码：**0、1、2、3、4、5**。退出码 124 预留不出现。环境变量未设置仍走退出码 1，不占用 4。

## 4. JSON 输出

### 4.1 Envelope

已设置（查单名；相对 v0.3 增加 `file`）：

```json
{
  "tool": "envx",
  "version": "0.9.2",
  "command": "envx",
  "ok": true,
  "result": {
    "name": "PATH",
    "exists": true,
    "value": "C:\\Windows\\system32;C:\\Windows",
    "target": "process",
    "file": null,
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

`--file` 且已设置（示意）。`--file -` 时字段集合相同，`file` 为 `"-"`：

```json
{
  "tool": "envx",
  "version": "0.9.2",
  "command": "envx",
  "ok": true,
  "result": {
    "name": "FOO",
    "exists": true,
    "value": "bar",
    "target": "file",
    "file": ".env",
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
  "version": "0.9.2",
  "command": "envx",
  "ok": false,
  "result": {
    "name": "ENVX_NO_SUCH_VAR",
    "exists": false,
    "value": null,
    "target": "process",
    "file": null,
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
  "version": "0.9.2",
  "command": "envx",
  "ok": true,
  "result": {
    "name": "PATH",
    "exists": true,
    "value": "C:\\Windows;C:\\Windows;D:\\Old",
    "target": "process",
    "file": null,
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
  "version": "0.9.2",
  "command": "envx",
  "ok": true,
  "result": {
    "listed": true,
    "target": "process",
    "file": null,
    "count": 2,
    "variables": [
      {"name": "FOO"},
      {"name": "PATH"}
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
| `target` | 否 | `"process"` / `"user"` / `"machine"` / `"file"`；缺省为 `"process"` |
| `file` | 未用 `--file` 时 `null` | 调用方给出的路径原文；不用 `--file` 时为 `null` |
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

人类轨与 `--json` 轨共用 `EnvReport`（conventions §3.1）。相对 v0.3 增加 `file`；`--file` 时 `target` 为 `"file"`；其余字段形状不变。

### 4.3 result schema（列出）

| 字段 | 可空性 | 说明 |
|------|--------|------|
| `listed` | 否 | 恒为 `true`，与查单名 result 区分 |
| `target` | 否 | `"process"` / `"user"` / `"machine"` / `"file"`；缺省为 `"process"` |
| `file` | 未用 `--file` 时 `null` | 调用方给出的路径原文 |
| `count` | 否 | 变量个数 |
| `variables` | 否 | 数组；空环境块 / 空文件为 `[]` |
| `variables[].name` | 否 | 该目标中的变量名 |
| `variables[].value` | 仅显式 `--reveal` 时存在 | 原始字符串，空值保留为 `""`。默认省略此字段 |

人类轨与 `--json` 轨共用 `EnvListReport`。AOT 下 lookup 走 `EnvelopeDto`+`EnvResultDto`；list 走 `ListEnvelopeDto`+`EnvListResultDto`（源生成，不反射）。

### 4.4 错误码（error.code）

检查模式未全部通过时用 `check_failed`，退出码 1，结果字段见文首 v0.7.0。

`not_set` · `check_failed` · `invalid_input` · `invalid_name` · `invalid_target` · `unsupported_target` · `invalid_path` · `invalid_line` · `invalid_encoding` · `not_found` · `permission_denied` · `io_error` · `usage`

`not_set` 只在查询完成且变量未设置时与 `result` 一同出现。`io_error` 只在 `--file -` 读取原始流失败时出现，退出码 1，`result` 为 null，与 `not_set` 不同。除 `check_failed` 外，其余错误尚未形成报告，`result` 为 `null`。

## 5. 平台与编码规则

- 进程环境变量仍按操作系统返回的字符串读取，不做文件那套字节校验。`--file` 的普通文件与精确 `-` 的原始 stdin 都按严格 UTF-8 读取：剥离 UTF-8 BOM；非法或截断序列为 `invalid_encoding`（退出码 3），不替换成 U+FFFD，不切换到 UTF-16/UTF-32。合法 U+FFFD（`EF BF BD`）保留。stdin 不经 `Console.In` 重编码。读流失败为 `io_error`（退出码 1）
- 标准输出与标准错误按无 BOM 的 UTF-8 写出，不用 Windows 控制台代码页改写中文等非 ASCII 值。个别重定向句柄拒绝切换编码时不因此失败
- 环境块：Windows 查找大小写不敏感；Linux/macOS 大小写敏感。跨平台显式用例：同一进程内设置 `EnvxCase` 后查 `envxcase`——Windows 命中、Unix 未设置
- `--file`：查找 Ordinal 大小写敏感。跨平台显式用例：文件写 `FOO=bar` 后查 `foo` → 未设置（退出码 1），含 Windows
- `--target user|machine` 仅 Windows 支持；非 Windows 退出码 3（`unsupported_target`）。跨平台显式用例：Unix 上 `envx --target user PATH` → 3
- 列出按名字 Ordinal 排序（大小写敏感排序键；Windows 环境块上 `Path` 与 `PATH` 不会同时出现；文件里可以同时有 `FOO` 与 `foo`）
- `--split` 分隔符：Windows `;`，Unix `:`
- 路径类条目在 Windows 上 `/` 与 `\` 在重复判定中视为相同；存在性探测交给操作系统
- 读环境块、读 `--file`、读 `--file -` 与 `Directory.Exists` 都是 I/O，不得当成纯函数
- 命令级输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）
- 跨平台显式用例：Windows `/` 与 `\` 重复；Unix 冒号拆分；空值 vs 未设置；无参数列出含实测写入的进程变量；进程专有变量在 `user`/`machine` 上看不见；`--file` 不读进程环境；文件不存在 → 4

## 6. 非目标

- ❌ 不做 set / unset / `setx` / 写入 User 或 Machine（`--target` 只读）
- ❌ 不做 dotenv 注入：不把文件合并进进程环境，不 `SetEnvironmentVariable`
- ❌ 不做 `export` 前缀剥离（非法行退出 3；完整 dotenv 方言是 kvx）
- ❌ 不做递归 include / `source` / 多文件合并
- ❌ 不做引号展开、插值、多行值、行内 `#` 注释
- ❌ 不做命令解析、PATHEXT、PATH 占位符展开（那是 whichx）
- 名称清单只支持逐行检查当前进程，不支持用名称清单导出变量值、指定其他环境或使用 NUL 分隔符。
- ❌ 不做环境快照 diff（可组合：两次 `envx --json` + diffline）
- ❌ 不做前缀匹配（Windows `set NAME`）
- ❌ 不做修改系统状态的操作，因此不提供 `--dry-run`
- ❌ 不在非 Windows 上模拟 User/Machine 注册表

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 解析 | 2.0.10 | ConsoleAppFramework | 与 pathx/newerx 同一官方库；Microsoft Learn 确认 trim-friendly / AOT-capable | ✅ |
| System.Text.Json | envelope 源生成序列化 | 运行时自带（.NET 10） | Newtonsoft.Json | 禁反射序列化；`JsonSerializerContext` 源生成 | ✅ |

无第三方环境/文件系统库。测试依赖（xunit 等）不入发布物。不抽取 whichx 的 `PathDiagnostics`、不抽取 kvx 的 `KvParser`（尚未出现「相同且会因同一原因一起变化」的代码，conventions §5；envx 文件方言刻意比 kvx 更窄）。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.4 | 说明 |
|------|------|------|
| `docs/tools/envx.md` | 改 | 本版定稿 |
| `xutils-dotnet/src/Envx/` | 改 | `--file` 实现与版本升位 |
| `xutils-dotnet/tests/Envx.Tests/` | 改 | `--file` 用例；保留 v0.1–v0.3 兼容测试 |
| `scripts/smoke.ps1` | 改 | 版本串 `0.4.0`；追加 `--file` 夹具用例 |
| `samples/generate.ps1` | 改 | 生成 `samples/fixtures/envx/.env` |
| `README.md` | 改 | envx 行升到 v0.4.0 |
| `xutils-dotnet/XUtils.slnx` | 不改 | v0.1 已挂入 |
| `docs/conventions.md` | 不改 | 不扩写全局规范 |

不改 whichx / kvx / newerx 或其他工具行为与 golden。

v0.4.1 只把版本串从 `0.4.0` 改为 `0.4.1`（`JsonOut.ToolVersion`、csproj `<Version>`、`-V`、README envx 行、smoke 里 envx 的版本期望）。不改其他工具的 smoke 用例。

v0.4.2 只把版本串从 `0.4.1` 改为 `0.4.2`（`JsonOut.ToolVersion`、csproj `<Version>`、`-V`、README envx 行、smoke 里 envx 的版本期望），并把 `--file` 的非普通文件拒绝收进本标签。不改其他工具的 smoke 用例，不改依赖。

v0.5.0 把版本串改为 `0.5.0`（同上五处），并让 `--file -` 读原始 stdin。`scripts/smoke.ps1` 只改 envx 段：无 `--file` 的查询改到清空继承环境的隔离子进程，只设置合成变量与 stub PATH，可执行文件用绝对路径。不删原有覆盖。不改其他工具用例，不改 `samples/generate.ps1`，不改依赖，不改全局规范与 CI。

## 8. AOT 发布配置（C# 线）

csproj 采用 [conventions.md §9.2](../conventions.md) 标准模板（`PublishAot` + `InvariantGlobalization` + `StripSymbols`）。`InvariantGlobalization` 已在 `Directory.Build.props` 全局启用。AOT 不支持交叉编译，各 RID 在对应平台编译（CI 矩阵见 conventions §11）。

| RID | 产物命名 |
|-----|----------|
| `win-x64` | `envx.exe` |
| `linux-x64` | `envx` |

体积与冷启动预算见 conventions §9.3。构建时从 `Envx.csproj` 的 `<Version>` 生成版本常量，供 `JsonOut.ToolVersion` 引用。文件类型探测用 `LibraryImport`（源生成 P/Invoke），csproj 因此打开 `AllowUnsafeBlocks`；不新增 NuGet 依赖。stdin 使用 BCL `Stream`，不新增依赖。

## 9. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Envx/` + `xutils-dotnet/tests/Envx.Tests/`，挂入 `XUtils.slnx`
- 分层对齐 conventions §14：`Program.cs` 纯入口 + `Cli/` + `Cli/Commands/RootCommand.cs` + `Core/` + `Output/` + `Docs/`；目录不映射命名空间
- `EnvName.InvalidReason`、`EnvTarget.Parse`、`PathLikeSplit.Tokenize`、`EnvFileParser.Parse` 为纯函数，零 I/O；`GetEnvironmentVariable` / `GetEnvironmentVariables`、按 UTF-8 读取文件字节、从 `Console.OpenStandardInput` 读至 EOF 与 `Directory.Exists` 在 `CommandRuntime`。`EnvTarget.EnsureSupported` 读 OS 身份，不是环境块 I/O
- 命令级 golden：人类轨与 `--json` 轨双覆盖；`--help` 每条示例均有对应测试（§2.4）：无参数列出、查单名 `PATH`、`--target process PATH`、`--file .env` 列出、`--file .env FOO`（临时 `.env` 存在=0 / 不存在=1）、`--file -` 列出、`--file - FOO`（原始字节存在=0 / 不存在=1）
- 必测：空值 vs 未设置 vs 仅空白值；值含空格 / 中文 / `=` / 引号且不展开 `$` / `%`；Windows `/` 与 `\` 重复；`--split` 标注 missing；名称含 `=` → 退出码 3；未知 `--target` → 3（`invalid_target`）；非 Windows `user`/`machine` → 3（`unsupported_target`）；进程专有变量 `process` 可见而 `user`/`machine` 为 `not_set`（Windows）；Windows `--target machine` 只读现有 Machine 变量（如 `windir`/`OS`），测试不写 User/Machine；同一进程设置 `EnvxCase` 后查 `envxcase`（Windows 命中、Unix 未设置），报告名保持调用方原文；`SetEnvironmentVariable` 写入后无参数列出能看到该名；`-q` 列出只印 NAME；`--split` 无名称 → 2；`--file` 查存在=0 / 不存在=1；`--file` 与 `--target` 同现 → 2；文件不存在 → 4；目录 → 4；Linux 上 FIFO、指向 FIFO 的符号链接、`/dev/null` → 4（`not_found`，外部进程带超时，临时目录自建自清）；指向普通文件的符号链接仍读到值；存在但读失败 → 5；空文件列出 = 0；UTF-8 BOM 可查到首键；非法首字节 / 中间字节 / 截断多字节 → `invalid_encoding` 且无部分结果；合法 U+FFFD 与中文保留；UTF-16/UTF-32 不切换编码；LF/CRLF/CR；重复键后写覆盖且按 Ordinal 排序；`export` 前缀 → 3 且诊断不回显该行正文；`--file` 不读进程环境；文件内查找大小写敏感；`--file -` 原始字节、BOM、坏 UTF-8、空流、CR/LF/CRLF、重复键、空值、`--split`、大小写、`./-` 仍是文件、查询不回退进程环境、错误不泄露正文、stdin 保持打开时参数错误提前退出；读流失败为 `io_error` / 1 且不解析部分字节；缺文件加非法名称或无名称 `--split` 仍是 4
- 交叉点（最小）：见 §7.2

## 10. v0.4 范围冻结

v0.4 只交付只读 `--file` KEY=VALUE 解析。v0.4.1 不新增 flag，只收紧已有 `--file` 的编码、缺文件与非法路径语义。v0.4.2 不新增 flag、不新增 `error.code`、不升 minor，只把非普通文件在打开前收成 `not_found`（退出码 4）。v0.5.0 不新增 flag，只把 `--file` 参数精确为 `-` 的输入改为原始 stdin 整份文本，并增加 `io_error`。普通文件行为与 v0.4.2 相同。set/unset、dotenv 注入、`export` 剥离、递归 include、从 stdin 读名称列表、写入 User/Machine、whichx 式命令解析不得以“顺便”名义进入本版。不覆盖 `envx-v0.4.2`。

## 11. v0.5.1 兼容维护与验收

v0.5.1 按 `char.IsWhiteSpace` 判断行首空白，覆盖 U+2003、U+00A0、垂直制表符和换页符。空行与缩进注释应跳过，保留值中的空白，坏行仍返回 `invalid_line` 和退出码 3。`export` 后的分隔符仍限于空格和 TAB。

本版必须在 Windows win-x64 与 Linux linux-x64 普通用户完成全 solution Release、显式 Native AOT、version/help、全部七帮助例、严格 UTF-8/文件类型/权限/stdin/输出与合成敏感值黑盒及原 smoke。独立指定产物验收器：`python xutils-dotnet/tests/Envx.Tests/aot_acceptance.py <绝对AOT路径> --fixtures <私有目录> --report <报告路径>`。smoke 的普通构建与 AOT 分别记录实际路径和哈希；零 IL2xxx/IL3xxx、审计开启。

## v0.6.0 定稿：任务帮助、终端与脚本接入

两项日常任务：一、限定查询一个进程变量，区分已设置（包括空字符串）0和未设置1，或无名称时列出目标全部变量名，显式 `--reveal` 才列出原值；二、从一份KEY=VALUE文件或--file -读取表并查询/列出/拆分PATH类变量，显示missing/duplicate。保持单一目标/单名称、文件键大小写Ordinal、重复键后写覆盖及既有JSON字段/错误码；不写环境，不注入，不合并多个文件。命令参数多输入仍按既有配置整表多记录处理；额外位置名拒绝2并指向正确用法，不改成另一种未定义协议。

### 标准流与输入安全

入口使用父已验收XUtils.Cli.StandardStreams，在命令最外层独占Console生命周期；不调用Console.InputEncoding/OutputEncoding或SetConsoleCP/Mode。stdout/stderr各自按句柄：真实Windows控制台Unicode，重定向/Unix文本无BOM UTF8。默认输入配置仅在真实Windows控制台使用Unicode读取；管道/文件的--file -继续从Console.OpenStandardInput读取原始字节，严格UTF8，坏字节不能先经替换解码而变成合法文本。真实CONIN$通过共享ReadConsoleW读至EOF后走同一个EnvFileParser，不依赖CP936/65001；EOF/Ctrl+C和原代码页/模式保留。普通文件读取仍保持原资源类型/权限/编码/路径校验。

CLI使用成熟System.CommandLine；解析错误给当前任务和--help入口，已知EnvxException/退出码映射保留。标准流失败一般失败1与简洁中文诊断，不把内部调用栈或半份JSON当正常结果。stderr重定向诊断同样UTF8；非致命未预期调用故障保持1，取消不改成功。

配置资源补充：2026-11-24自建普通文件/FIFO链接原子切换，第4次调用证实先探测路径再File.ReadAllBytes重新打开会阻塞。修复保留既有打开前探测以维持资源/错误优先级，再只打开一次实际读取句柄并核定其类型；Unix以O_NONBLOCK打开，按该fd的statx/fstat拒绝FIFO等资源，再用同一SafeFileHandle读取。Windows以GENERIC_READ打开并用同一句柄的GetFileType/GetFileInformationByHandle核定，不按路径重新打开。普通文件及指向普通文件的链接继续支持；静态特殊资源仍4，权限/共享读取失败仍5。反复替换文件的内容快照不作新增保证，但不能因路径换成FIFO而阻塞等写端。

兼容读取共享语义：Windows读取句柄禁止写共享，允许读与删除/重命名共享；Unix维持.NET FileShare.Read的非阻塞共享建议锁，已被FileShare.None独占的配置继续5且不回显正文，不因改用原生open而绕过既有锁。按.NET规则，仅EWOULDBLOCK锁冲突失败，文件系统不支持建议锁等错误不使原可读普通文件失败；尊重System.IO.DisableFileLocking及对应环境配置。实现依据：[.NET SafeFileHandle.Unix](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Private.CoreLib/src/Microsoft/Win32/SafeHandles/SafeFileHandle.Unix.cs)、[Linux open](https://man7.org/linux/man-pages/man2/open.2.html)、[statx](https://man7.org/linux/man-pages/man2/statx.2.html)、[Windows CreateFileW](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-createfilew)与[GetFileType](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getfiletype)。本轮实际交付平台为Windows/Linux x64，macOS兼容分支不冒称本轮实跑。

### 帮助与静态工件

平坦入口仍envx [options] [name]。新增--completion <bash|zsh|pwsh>与--man，避免占用既有变量名completion/man；以减号开头变量名通过--传递。工件模式独立于查询：不能带名称、--file/--target/--split或--json等查询选项；非法组合2在读配置/环境之前拒绝。--help/--version仍优先生效。--completion输出静态脚本，--man输出内嵌UTF8 roff；均离线，不执行Envx/候选、不写profile。

根帮助围绕查询、整表、配置输入、PATH拆分、补全/手册，至少两条真实可运行例子且逐条有测试；不显示envelope/机器轨/历史补丁表。根帮助只保留0已设置/1未设置的业务结果，不堆叠通用错误码。完整方言/JSON/错误退出码在本设计与man，不把根帮助当开发历史。

三shell使用成熟补全API：root适用参数、--target枚举、--file路径、--completion枚举；一般变量位置可只补导出的变量名，不读取变量值；文件配置模式不误建议当前进程变量。已有completion/man变量名仍按查询，不通过位置分派偷换。root/帮助/静态模板和枚举守护并实际加载消费，包含空格/中文/分号路径与参数边界，不eval候选。

补全逐项消费选项值，`--file=--man`里的`--man`仍是路径值，`--target user`不会退回进程变量名；互斥的file/target、查询模式的文档选项和第二个变量名不建议。`--`之后只按名称处理。Bash用Readline文件引用、zsh用_files、PowerShell用CompletionCompleters.CompleteFilename处理文件候选，三者都不执行候选或加载文件正文。

v0.6.0 根帮助七条例子为`envx PATH`、`envx --split PATH`、`envx --file .env FOO`、`envx --file - FOO`、`envx -q`、生成bash补全及生成man文件。单元测试和指定产物任务验收使用合成环境/配置逐条覆盖，完整手册仍保留其他有效调用方式。已知业务错误保留原机器码与诊断，附中文恢复提示；解析器错误指向根帮助。

### 验收和边界

Windows/Linux全.NET Release、原生AOT、原工具smoke、帮助例子、两任务/负例、三shell真实消费；Windows CP936/65001×native/pwsh stdout/stderr独立/混合重定向/UTF8精确字节与宿主保护，真实CONIN键盘事件、EOF/Ctrl+C。私有环境只传合成变量/必要系统启动变量，不读取或记录宿主秘密，不操作User/Machine；输入坏UTF8、BOM、空值、重复键、含NUL/换行数据和资源类型负例明确按既有方言验证。单一配置整表内存随实际输入/映射增长，本版不凭空设新大小阈值或承诺不受内存限制。

Windows 控制台的 UTF-16 输出和重定向字节分别验证。字节正确无法保证所有终端都能显示非 BMP 字形。
