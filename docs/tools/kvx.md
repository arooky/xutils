# kvx — 简单 key=value 配置只读检查器

> 版本：v0.11.2 · 技术栈：C#/.NET · 修订：2026-12-23 · 规则检查任务

[日常用法与示例](../user/tools/kvx.md) · [源码版本核对](../workflow/version-index.md)

> 遵循 [docs/conventions.md](../conventions.md) 全局契约

## v0.11.2 响应文件路径与展开限制

Unix 由系统按原路径顺序打开 `@jump/../args.rsp`。链接目录与 `..` 不能提前相消，普通文件后接 `/../` 也不会退回同名文件。Windows 沿用系统完整路径规则。只在一次解析内按区分大小写的路径缓存成功读取的内容。Unix 合并中间的 `.` 和重复分隔符，保留 `..`，不同链接拼写可能分别读取。嵌套路径仍相对进程工作目录，保留 System.CommandLine 逐行分词、引号、整行注释和 BOM 识别。

每次调用最多累计读取和展开 8 MiB 文件字节、65,536 个文件内分词、4,096 次响应文件引用。字节包括 BOM 和注释，分词包括嵌套的 `@文件`。顶层、空文件和缓存命中都按次计入引用，重复展开也重计相应字节和分词。三项分别限制长行、密集短参数和空文件反复引用，仍允许两次引用同一条 1,500 层的普通短路径链。超限按用法错误返回 2。命令行中 `--` 后的参数按字面传递。不要在响应文件里保存机密值。

<details>
<summary>早期方案和版本沿革</summary>

> 分期依据：v0.2 已发布（INI `[section]` → `section.key`）。v0.3 只做 **`--format toml`**：inspect/get/diff 把 TOML 表映射为 `section.key`，标量值为字符串（数字/布尔按字面规范化进契约）。缺省不加 `--format`，仍走 v0.2 的 env/INI 方言。未知 `--format` → 退出码 2。只要 TOML 子集，不要 YAML。不做自动 `--format` 探测、set/写回。不得做成 jq。不改 envx / jsoncheck。v0.3.1 不新增 flag，只收已有稳定化修复，不覆盖 `kvx-v0.3.0`。v0.3.2 不新增 flag、不改依赖：打开路径前确认是普通文件，FIFO / socket / 设备及指向它们的符号链接不再进入读内容。不覆盖 `kvx-v0.3.1`。v0.4 不新增数据 flag、不改依赖：补齐 `completion` / `man` 与 conventions §14.1 `Docs/` 三件套。不覆盖 `kvx-v0.3.2`。v0.5 不新增方言、不写配置、不合并：`diff` 最多一侧用精确 `-` 从 stdin 读取整份文档。不覆盖 `kvx-v0.4.0`。v0.6 只加显式 `--format auto`：按文件名后缀白名单（`.toml` / `.env` / `.ini`）选既有两种方言，不嗅探内容、不回退、不读 stdin；缺省仍是 env/INI。不覆盖 `kvx-v0.5.0`。

</details>

## v0.11.1 升级 YAML 解析依赖

将 YamlDotNet 从 18.1.0 升至 [18.1.2](https://www.nuget.org/packages/YamlDotNet/18.1.2)，解决 [GHSA-r5w3-c3gf-w53h](https://github.com/advisories/GHSA-r5w3-c3gf-w53h) 引起的 NuGet 审计错误 NU1903。公告涉及表示模型的节点哈希计算。Kvx 只读取 `Core.Parser` 事件，不调用 `YamlStream.Load`。审计仍覆盖直接和传递依赖，最低级别为 low。

命令、配置投影和退出码保持不变。`kvx check --format yaml --template required.yaml app.yaml` 遇到不支持的锚点、别名或复杂键时返回 3。JSON 报告的 `error.code` 为 `invalid_line`，`result` 为 null，文本及 JSON 均不回显配置值。

## v0.11 复用检查规则

`kvx check --rules <rules.json> <file> [--format toml|yaml|auto] [--json] [-q] [-v] [--no-color]`

把多次部署共用的必需键和校验条件放在一个文件里。沿用 JSON Schema 的 `required` 数组写法，完整格式见[规则文件 Schema](../schemas/kvx-rules.schema.json)。只接受以下四个字段，不解释脚本、路径引用、变量或表达式。

```json
{"required":["PORT","DB.HOST"],"types":{"PORT":"integer"},"non_empty":true,"reject_extra":true}
```

- 每次检查在 `--rules` 和 `--template` 之间选一个。规则文件必须是普通文件，不能用 `-`。拒绝同时指定 `--type`、`--non-empty`、`--reject-extra` 或 `--reveal`，用法错误返回 2。格式只作用于目标。目标可用 `-`，但 auto 仍要求已知后缀的文件。
- 先校验用法和目标方言，再按严格 UTF-8 JSON（允许文件开头有一个 BOM）读取规则，最后才读目标。顶层必须是对象。`required` 必填，按顺序给出不重复的限定键名（`[A-Za-z_][A-Za-z0-9_.-]*`），可为空数组。按 Ordinal 比较，键名使用各方言投影后的名字。`types` 默认为空对象，键必须属于 `required`，值限小写 integer、number、boolean、string。`non_empty` 和 `reject_extra` 为可选布尔值，默认 false。
- 拒绝重复属性（含转义后同名）、未知字段、null、注释和尾逗号。规则结构或内容非法返回 3（`invalid_rules`），编码错误返回 3（`invalid_encoding`），路径或读取问题沿用既有退出码。失败仅报告输入侧和类别，不回显规则内容、路径或底层异常。
- 规则与下述模板共用检查、结果及退出码。`required` 每项相当于模板的一次声明。按数组顺序列缺失、空值及类型错误，按目标顺序报告额外键。键名和预期类型可见，禁止在键名中放入秘密。

## v0.10 按模板检查配置

`kvx check --template .env.example .env` 以模板的限定键清单校验部署配置。与 `diff --keys-only` 的双向对照不同，模板是必需键的单向约束，模板示例值没有约束作用。未启用新命令时，其余输出除版本号外保持不变。沿用各方言解析及安全读取边界，不加载环境、不展开变量、不写回，也不扩充方言。

```text
kvx check --template <template> <file> [--non-empty] [--reject-extra] [--type <key:type>]... [--format toml|yaml|auto] [--json] [-q] [-v] [--no-color]
```

- 必须提供一次模板选项及一个目标。最多一侧为精确的 `-`，先校验参数与方言，再读取及解析模板，最后读取目标。两侧共用一种方言和现有 UTF-8/BOM 处理，支持默认 env/INI、显式 TOML、有限 YAML。显式 auto 沿用后缀白名单，不接收 stdin，拒绝跨方言。`.env.example` 用默认格式读取。拒绝 `--reveal`，所有轨道只报告键名、预期类型、计数和问题类别，解析与读取失败只标明输入侧和错误类别及可用的行号，不回显路径、值、摘要、哈希或底层消息。键名和命令行参数仍须避免携带机密。
- 按 Ordinal 比较限定名。模板每个键都必须存在，模板或目标任一重复均失败，含模板外的重复。默认允许额外键和空值。`--reject-extra` 禁止额外键。`--non-empty` 要求已存在的模板键在目标的最后一次赋值不为空串或纯 Unicode 空白。空模板合法。缺失项不重复计为空或类型错误。
- 可重复 `--type KEY:TYPE`，每个模板键至多一条。类型约束只检查目标最后一次赋值的**投影文本**，不推断原始类型，空白不额外剥除。string 接受任何文本，boolean 仅接受小写 true/false，integer 接受可选正负号与十进制数字，范围为 Int64，允许前导零。number 接受固定区域性下可选正负号、十进制小数点与 e/E 指数的有限 Double 数值（含整数），不接受分组符、NaN 或无穷。数值拒绝内嵌 NUL。非空与类型独立报告。同键多条、未知类型或键未在模板声明均为用法错误 2，最后一项在读完模板后、读目标前判定。
- `--json` 使用 [Kvx 输出 Schema](../schemas/kvx-output.schema.json)，`command=check`。通过返回 0、`ok=true`，未通过返回 1、`ok=false` 和 `error.code=check_failed`。两者都有 `result`，包括 `valid`、`missing`、`duplicates`、`empty`、`extra`、`type_mismatches`，无问题及未启用的类型为 `[]`。缺失、空值、类型错误按模板首次出现顺序，额外键按目标首次出现顺序，重复先模板后补目标独有键。人类轨列问题，`-q` 仅给 valid 或 invalid，JSON 优先。读取或用法失败无结果，退出码沿用 2/3/4/5，标准流错误沿用 1。
- 验收覆盖两侧重复与后写覆盖、缺失和空白区分、按需额外键、类型边界、限定名与大小写、自动后缀、stdin 及非法输入、两轨无泄漏、帮助与补全。

```json
{"valid":false,"missing":["HOST"],"duplicates":[{"key":"USER","template_count":1,"actual_count":2}],"empty":["TOKEN"],"extra":["DEBUG"],"type_mismatches":[{"key":"PORT","expected_type":"integer"}]}
```

## v0.9 仅比较键

`kvx diff --keys-only dev.env prod.env` 用于对照两份配置是否缺键或存在重复次数差异。沿用现有 `diff` 的左右方向和 `inspect` 的限定名、首次出现顺序及 `occurrences` 计数。默认 `diff` 继续比较后写覆盖的值，原 JSON 仍可包含完整原值，分享前注意区分。

- `--keys-only` 是 diff 专属无参开关，写在子命令之后。与 `--reveal` 同用在读取前返回 2 和 `usage`。人类轨和机器轨均不比较、不输出配置值、摘要或哈希。`-v` 不展示值。程序仍读取、解码和校验整份输入，沿用 env/INI、TOML、有限 YAML、auto 与单侧 stdin 的解析规则、大小写敏感的限定键及左侧错误优先级。
- 同名键即使一侧为空值，另一侧为非空值，只要出现次数相同就视为一致。左、右任一侧缺键，或两边同键次数不等，均返回 1、`not_identical` 和完整的键比较结果。键集合及次数一致时返回 0，包括两侧同样重复的情形，常规报告仍列出重复。判断只描述键结构，不能证明配置值相同。
- 结果仅包含 `keys_only: true`、`identical`、`only_left`、`only_right`、`duplicates`。前两个键名数组分别按对应文档首次出现顺序列出另一侧缺失的键。重复列表包含任一侧出现至少两次的键，按左侧首次出现顺序再补右侧独有键。每项只有 `key`、`left_count`、`right_count`，缺失侧计为 0。空列表为 `[]`。示例中右侧缺少 A，B 在左侧重复。

```json
{"keys_only":true,"identical":false,"only_left":["A"],"only_right":[],"duplicates":[{"key":"B","left_count":2,"right_count":1}]}
```

- 人类轨明确标注仅比键并列出缺失项和重复次数。`-q` 沿用 `-键`、`+键`，再以 `~键` 列两侧均存在但次数不等的键，每个差异只列一次，相同时无输出。机器轨不受 `-q` 影响。键名本身可见，不要在键名里存放秘密。
- 读取和解析错误保留错误码、退出码，JSON `result` 为 null。使用固定消息，不回显原文、路径或第三方异常。命令行参数和响应文件在读取配置前解析，不能作为传递机密值的渠道。该模式不修改文件，不合并配置，不提供值相等性推断。回归使用合成值覆盖正常、失败、`-v`、`-q`、JSON、重复和单侧输入。

## v0.8.2 日常帮助

先展示配置检查和读取键值的命令，说明输入准备。前 15 行提供首条实际调用，完整参数继续可查。原有命令、数据输出和退出码不变。双平台验收

## v0.8 终端、任务帮助与配置读取

本版保留 inspect/get/diff/completion/man、env/INI/TOML与有限YAML的全部数据投影及既有错误优先级，不写回、不加载环境、不扩展方言。先完整校验，再由同一模型生成JSON和人类输出。

- 真实Windows控制台通过Unicode API读写，重定向与UnixTTY保留严格UTF8原字节；仅剥离一次前导UTF8 BOM。宿主代码页/模式不改变；命令读取stdin的真实I/O失败映射`io_error`/1，非法编码仍`invalid_encoding`/3。标准流装配阶段尚未进入命令时失败，退出1并尽力向stderr输出固定诊断，不保证JSON envelope。标准输出失败退出1，尽力向stderr诊断，不输出运行时栈。
- 按实际读取句柄确认普通文件，Unix非阻塞防止FIFO切换阻塞；普通文件链接、共享读锁及原路径/权限分类保留。diff仍严格左侧读取/解码/解析后才读右侧。
- 显式区分Main用户argv与根标识，使用官方分词及公开Token身份校验，非法布尔附加值不能成为文件名；物理`--`后参数逐字使用。响应文件保留BOM、逐行注释/引号、相对进程cwd的嵌套规则；循环有界拒绝、非普通响应文件不阻塞。
- 根及所有子帮助突出任务与可运行示例；完整字段/退出表/方言限制见手册。静态补全实际消费bash/pwsh/zsh，不读取配置内容或执行候选，不写profile。
- 默认inspect/diff不输出值，verbose敏感值掩码，get/reveal/JSON显式取值语义保持。24个UTF16代码单元截断预算保持，但不能切断代理对产生坏Unicode；错误不得泄漏配置原文或第三方异常。
- 必需验收为Windows/Linux完整.NET Release、本机AOT、指定产物严格smoke、全部帮助示例/两任务及恢复、真实终端与CONIN长短EOF/CtrlC、严格输入/双断管、文件原子切换、三shell/man、YAML原资源边界和合成秘密负例。历史证据与新SHA分别记录；macOS/ARM及非BMP屏幕字形不作本轮通过声明。

## v0.7 已批准契约（优先于下文历史分期限制）

本版目标 `0.7.0`：同一份有限 YAML 配置投影接入 inspect/get/diff，保留 v0.6 全部旧方言、stdin、文件安全及输出契约。不是完整 YAML 验证器或编辑器。

- `--format toml|auto|yaml`（取值 ordinal 小写）。缺省仍 env/INI；显式 `yaml` 无视后缀、支持 `-`。只有显式 auto 新增 `.yaml` / `.yml`（OrdinalIgnoreCase）；auto stdin 和跨方言 diff 仍在读取前拒绝，不嗅探、不回退。
- 仅在 Kvx 项目引用 YamlDotNet `18.1.2`，使用低层 `Core.Parser` 事件 API。不使用对象反序列化、反射、RepresentationModel 或自写 YAML 语法解析器。
- 单个文档，根必须映射；允许 block/flow 嵌套映射和标量叶子，空映射无叶子；空流或省略根值不是映射，拒绝。引号、转义、注释、literal/folded 块标量由解析器解出。所有值保存解出的 scalar 文本，不转换数字/布尔类型；plain 空值、`~`、`null`/`Null`/`NULL` 拒绝，引用的 `"null"` 与 `""` 有效。
- 键段须为 `[A-Za-z_][A-Za-z0-9_-]*`，段内点禁止；嵌套限定名为父路径加点加本地键，`section` 为完整父路径，根叶子为空串。quoted key 解出后按同一模式验证。键的 parser Mark 行号按实际 API 一基输出。
- 标量重复限定名保留首次顺序、最后值、最后键行号、全部 occurrences。重复映射键（包括空映射）与标量/映射形状冲突拒绝，不合并。限制映射深度 64（根为 1）及最多 100000 次叶子赋值（重复也占预算）；100000 个唯一叶子亦允许，超界退出 3。
- 拒绝序列、复杂键、anchor/alias、merge key `<<`（包括引用形式）、所有显式类型 tag（包括标准 tag、自定义 tag 和裸 `!`）、多文档。语法/结构/资源错误沿用 `invalid_line` / 3，诊断只给一基行号和固定原因，不回显第三方异常消息、键名、配置值或原文。整份校验成功后才输出结果，不部分输出。
- get 接受完整限定键，YAML `--section` 为一个或多个合法键段组成的点分父路径；旧 env/INI/TOML 验证规则不改。diff 最多一侧 `-`、左右同方言、严格左侧先读取解码解析，不预读右侧。
- 继续用 KvDocument/KvAssignment/InspectResult/GetResult/DiffResult；JSON 原值、人类默认无值/verbose 脱敏、reveal 和 get 显式取值语义不改，不新增 schema 字段或退出码。
- 更新本工具设计、help 示例、静态 completion/man、版本、README kvx 行及 smoke kvx 段；不改全局规范、NuGet 源、共享构建配置、CI、其他工具、用户环境。
- 验收：纯解析与 inspect/get/diff 人类/JSON 命令级、真实 stdin、结构拒绝、资源边界、顺序/重复/行号、null/空串、Unicode/CRLF/BOM/非法 UTF-8、section、脱敏、旧方言和静态工件回归；所有新增 help 示例对应外部进程测试。Windows/普通用户 Linux 全量 Release tests、各平台实际 Native AOT 并实跑 YAML inspect/get/diff，FIFO/socket/权限及链接目标打开前拒绝，零 IL2xxx/IL3xxx；smoke 辅助，不替代断言。macOS 未运行单列。必需门禁不齐不集成。

依赖评估见 §7.1。只将 YAML 投影为键和字符串，支持范围以本节为准。

## v0.8.1 兼容补丁

普通文件重定向及双流合写保留实际写入顺序。详见共享标准流修复与验收。

## 1. 一句话定位

kvx **只读检查**简单配置文件（`.env` / `.properties` / 带 `[section]` 的 INI 子集；加 `--format toml` 时为 TOML 标量子集；加 `--format yaml` 时为有限 YAML 映射投影；加 `--format auto` 时按文件名后缀在这三种方言间选择）：**inspect 列出键、get 取一键、diff 只读比较两份文件**。不是 jq，不是完整 INI/TOML/YAML 全家桶，禁止 set / 写回。

核心边界（防止功能膨胀）：

- 只读文件，或 stdin 上的整份文档（inspect/get 的 `-`，以及 diff 最多一侧的精确 `-`）；不改文件、不写环境、不做 dotenv 加载进进程，不做合并。
- v0.1 方言是 `.env` 与 Java `.properties` 的**交集子集**；v0.2 在此之上识别 `[section]`；v0.3 仅在显式 `--format toml` 时换用 TOML 子集，仍不是配置格式全家桶。v0.6 的 `--format auto` 只是「按后缀选这两种之一」的显式开关，不新增方言。
- 读文件是 I/O，不是纯函数；测试必须实建临时文件或夹具再读，禁止把磁盘内容当成纯计算。

### 1.1 与 envx / jsoncheck 的分界

| | kvx | envx | jsoncheck |
|--|-----|------|-----------|
| 读什么 | 磁盘上的 key=value 文件，或 stdin 整份文档（diff 最多一侧；可选 TOML 子集） | 当前进程环境块 | JSON 文档 |
| 动作 | inspect / get / check / 只读 diff | 查一个变量是否存在；无参数列出全部 | 语法与基本结构校验 |
| 写 | 不做 | 不做 | 不做 |
| 退出码检查语义 | get 缺键=1；diff 有差异=1 | 未设置=1 | 非法 JSON=1 |

脚本里「这份 `.env` / `.ini` / 显式 `--format toml` 的 `.toml` 里有没有 `DB_HOST` / `database.host`」用 kvx；「当前进程有没有这个环境变量」用 envx；「这份文件是不是合法 JSON」用 jsoncheck。

### 1.2 对标与取舍

| 工具 | 核心能力 | kvx 采纳 | kvx 不采纳 |
|------|----------|----------|-----------|
| dotenv / `.env` | `KEY=value`、`#` 注释、`export` 前缀、后写覆盖 | 单行赋值、整行注释、可选 `export `、重复键后写覆盖 | 插值、多行值、转义展开、加载进环境 |
| Java `.properties` | `=` / `:` 分隔、`#` / `!` 注释 | 两种分隔符、整行 `#`/`!` | `\` 续行、Unicode 转义、空格键名 |
| INI | `[section]` 分组 | 节头；键的限定名为 `section.key` | 同行赋值、引号节名、`[]` 回到无节、嵌套树、完整 INI 全家桶 |
| TOML | 表、标量、注释 | 显式 `--format toml`：整行 `#`、`[table]`、`key =` 标量（string/int/bool/float）；表映射为 `section.key` | `[[array of tables]]`、inline table、日期、点分键、数组、多行字符串、完整 Tomlyn 全家桶、YAML |
| GNU `diff` / diffline | 逐行文本差 | 按**限定名键集合**比较（不是逐行） | 统一 diff、行号对齐、空白忽略 |
| 早期方案 `kvx set` | 写回配置 | 无 | **禁止** set / 原地编辑 |

入口形态（conventions §1.1）：inspect / get / diff / check 是四个独立动词，故 **子命令式**。文件路径与键名是名词参数。

## 2. 命令面

```
kvx inspect [--format toml|auto|yaml] [options] <file>
kvx get [--format toml|auto|yaml] [--section <name>] [options] <file> <key>
kvx diff [--keys-only] [--format toml|auto|yaml] [options] <left> <right>
kvx check --rules <rules.json> [options] <file>
kvx check --template <template> [--non-empty] [--reject-extra] [--type <key:type>]... [options] <file>
kvx completion <bash|zsh|pwsh>
kvx man
```

缺少子命令、未知子命令 → 退出码 **2**。

### 2.0 版本分期

| 阶段 | 子命令 / 能力 | 说明 |
|------|--------------|------|
| v0.1（已发布） | `inspect` `get` `diff`；简单 kv 方言；人类轨默认不打印值（inspect/diff）；双轨输出 | 最小可用集；`[section]` 视为非法行 |
| v0.2（已发布） | 识别 `[section]`；机器轨键为限定名 `section.key`；无节时 `section` 为空串；get 可用 `--section` 或 `section.key`；diff 按限定名比较 | 已实现、合入 master 并以 `kvx-v0.2.0` 打标签 |
| v0.3（已发布） | `--format toml`：TOML 表 → `section.key`；标量值为字符串；缺省不加 `--format` 仍走 v0.2 env/INI；未知 `--format` → 退出码 2 | 已发布 `kvx-v0.3.0`（本版不覆盖） |
| v0.3.1（已发布） | 不新增 flag。管道 stdout 固定 UTF-8；stdin 非法字节按原始字节拒绝；TOML 表名不含点；非法路径不再记成权限不足；非法键与节名诊断不回显原文 | 已发布 `kvx-v0.3.1`（本版不覆盖） |
| v0.3.2（已发布） | 不新增 flag。直接路径与符号链接目标都必须是普通文件，否则 `not_a_file` / **3**，且不打开。FIFO、socket、字符设备、块设备（含指向它们的符号链接）不再读内容。指向普通文件的符号链接仍跟随。目录、缺失、权限、非法路径分类不变。显式 `-` 仍读 stdin 管道 | 已发布 `kvx-v0.3.2`（本版不覆盖） |
| v0.4（已发布） | `completion` · `man` · Docs 三件套 · 命令面守护测试。不新增数据 flag、不改依赖 | 已发布 `kvx-v0.4.0`（本版不覆盖）。inspect/get/diff 结果字节除版本号外与 v0.3.2 相同 |
| v0.5（已发布） | `diff` 最多一侧为精确 `-` 时从 stdin 读取整份文档。两侧都是 `-` 在读取前为用法错误。不新增方言、不写配置、不合并 | 已发布 `kvx-v0.5.0`（本版不覆盖）。先校验两侧参数 token，再严格左→右 Load / 解码 / 解析。不预读右侧 |
| v0.6（已交付） | 显式 `--format auto`：按文件名后缀白名单推断既有方言（`.toml` → TOML 子集；`.env` / `.ini` → env/INI）。其他后缀 `unsupported_format` / **3**；遇到 stdin `-` 在读取前 **2**；diff 两侧推断不同在读取前 **2** | 只看文件名，不嗅探内容、不回退。缺省与显式 `toml` 行为不变。见 §2.4.2 |
| v0.7 | `--format yaml`：嵌套映射投影为限定键；auto 新增 `.yaml` / `.yml`；所有叶子为字符串；重复标量后写覆盖；形状与资源边界严格拒绝 | YamlDotNet 18.1.0 低层事件解析，保留旧方言、只读、安全文件和双轨 schema。见本版批准契约 |
| v0.8 | 改善终端交互、帮助以及配置读取 | 见文首 v0.8 各节 |
| **v0.9** | `diff --keys-only` 比较限定键及出现次数 | 两轨均无原值，不影响普通比较 |
| **v0.11** | 复用严格 JSON 规则文件 | 详见文首 |
| **v0.10** | 按模板校验键、重复次数、非空及类型 | 详见文首 |
| 后续候选 | 不自动授权扩大方言或写回 | 内容嗅探、完整 TOML/YAML 仍为非目标 |
| 更后 | `set` / 写回 / 原地编辑 | **明确非目标**，见 §6 |

v0.3 兼容：不传 `--format` 时解析、人类轨、查找、退出码与 v0.2 相同。不按扩展名探测方言（v0.6 起仍如此：只有显式 `--format auto` 才看后缀）。

v0.3.1 兼容：命令面、退出码与 result 字段与 `kvx-v0.3.0` 相同，仅 `-V` / 帮助版本与 envelope `version` 为 `0.3.1`。不覆盖 `kvx-v0.3.0`。

v0.3.2 兼容：命令面、退出码与 result 字段与 `kvx-v0.3.1` 相同，仅 `-V` / 帮助版本与 envelope `version` 为 `0.3.2`。普通文件、目录、缺失、权限、非法路径与显式 stdin 行为不变。直接路径或符号链接目标若是 FIFO、socket、字符设备或块设备，inspect/get/diff 在打开前退出码 **3**（`not_a_file`），不再阻塞。不覆盖 `kvx-v0.3.1`。

v0.4 兼容：inspect / get / diff 的人类轨、JSON 字段、退出码与 error.code 与 v0.3.2 相同。唯一允许的字节变化是 `-V` / 帮助版本与 envelope `version` 由 `0.3.2` 变为 `0.4.0`。`completion` / `man` 只输出工件文本，不产生 JSON result；传入 `--json` 退出码 **2**。不新增 result 字段，不新增 error.code，不新增退出码。不覆盖 `kvx-v0.3.2`。

v0.5 兼容：两侧都是普通文件时，inspect / get / diff 的人类轨、JSON 字段、退出码与 error.code 与 v0.4 相同。允许的字节变化是 `-V` / 帮助版本与 envelope `version` 由 `0.4.0` 变为 `0.5.0`。行为变化只发生在 diff 的参数 token：精确 `-` 从 `invalid_path` / **3** 改为这一侧的整份文档；两侧都是精确 `-` 从对左侧立即 `invalid_path` / **3** 改为读取前的 `usage` / **2**（`--json` 时 `result` 为 `null`）。不新增 flag、result 字段、error.code 或退出码。不覆盖 `kvx-v0.4.0`。

v0.6 兼容：不传 `--format` 或传 `--format toml` 时，inspect / get / diff 的人类轨、JSON 字段、退出码与 error.code 与 v0.5 相同（含 stdin 能力）；允许的字节变化是 `-V` / 帮助版本与 envelope `version` 由 `0.5.0` 变为 `0.6.0`。`--format auto` 选中的方言与显式选择该方言时的结果字节相同。新增一个 `--format` 取值 `auto` 与一个 error.code `unsupported_format`（退出码沿用 **3**）。不新增 result 字段或退出码。不覆盖 `kvx-v0.5.0`。

v0.3+ 扩展**不得**把 kvx 做成 jq 或配置全家桶编辑器。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一结果模型 |
| `-q, --quiet` | 只输出结果本身（见各子命令）。**-q 与 -v / `--reveal` 同现时 -q 优先** |
| `-v, --verbose` | inspect/diff 人类轨打印截断或脱敏后的值 |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本。版本输出 `kvx 0.11.1` |

本工具无修改系统状态的操作，故不提供 `--dry-run`。

工具专有选项：

| Flag | 说明 |
|------|------|
| `--reveal` | 人类轨打印完整值（含敏感键）；默认 false。不成对 `--no-reveal`。不影响 `--json`（普通机器轨可含原值），与 `diff --keys-only` 互斥 |
| `--keys-only` | 仅 diff，按键和出现次数比较，详见文首 v0.9 契约 |
| `--section <name>` | **仅 get**：节名，与 `<key>` 组成限定名 `section.key`。不成对 `--no-section`。inspect / diff 不提供。env/INI、`--format toml`、`--format yaml` 与 `--format auto` 均可用；YAML 为点分父路径；auto 时按推断出的真实方言校验节名 |
| `--format toml\|auto\|yaml` | 输入方言。仅允许 `toml`、`auto` 与 `yaml`（ordinal 小写；`TOML` / `Auto` / `YAML` / `detect` 等 → **2**）。缺省（不加本 flag）走 v0.2 env/INI，不看文件名。`toml` 无视后缀。`auto` 只按文件名后缀白名单推断（§2.4.2）。未知取值 / 缺值 → 退出码 **2**。不成对 `--no-format` |

`--format` 与 `--reveal` 挂在根命令，并同时挂在 inspect / get / diff 上（不 Recursive 下推到全部子命令）。因此 `kvx --format toml inspect app.toml` 与 `kvx inspect --format toml app.toml` 仍然等价；`--reveal` 同理。diff 两侧共用同一方言，不做「左 TOML 右 INI」混解（`--format auto` 推断出两种不同方言时在读取前拒绝，退出码 **2**）。completion / man 不注册 `--format`、`--reveal`、`--section`：写在子命令名之后由解析层拒绝（退出码 **2**）；写在子命令名之前虽能被根命令解析，工件命令仍以退出码 **2** 拒绝。`--json` / `-q` / `-v` / `--no-color` 仍是 Recursive 全局选项。

### 2.2 子命令

#### `inspect <file>` — 列出文件中的键

读取一份简单 kv 文件（或 `--format toml` 的 TOML 子集），按**首次出现**顺序列出唯一键（重复键后写覆盖值，但键只出现一次）。列出的键是**限定名**（无节时即原键）。

```bash
kvx inspect app.env
kvx inspect --json app.env
kvx inspect --format toml app.toml
kvx inspect --format auto app.toml
```

输入来源：

- 给出路径：按文件读取；Windows 上路径同时接受 `/` 与 `\`
- 参数为 `-`：从 stdin 读取**整个流**作为一份文档
- 以 `-` 开头且不是单独 `-` 的参数视为未知 flag；真实文件名以 `-` 开头时请写 `./-file`
- 缺少 `file`、多余位置参数 → 退出码 **2**

人类轨（默认）：**只列键，不打印值**。

```
source     app.env
count      3
duplicates 1
DB_HOST
DB_PORT
PASSWORD
```

带节文件（INI 或 TOML 表）列出限定名：

```
source     app.ini
count      2
duplicates 0
database.host
database.port
```

- `duplicates`：被赋值超过一次的**限定名**的个数（后写覆盖仍算成功）
- `-q`：每行一个限定名，无摘要头
- `-v`：在键右侧打印值的人类轨投影（截断 / 脱敏，见 §2.5）
- `--reveal`：人类轨打印完整值（`-q` 仍只列键）

env/INI 与 TOML 空文件或仅注释/空行：`count 0`，退出码 **0**。YAML 根必须映射；空流与省略根无效，`{}` 则为零叶子。

失败场景：

- 首条无法解析的行 → `error.code="invalid_line"`，退出码 **3**（整文件不半解析）
- 非法 UTF-8 → `error.code="invalid_encoding"`，退出码 **3**
- 路径存在但是目录，或其他非普通文件（FIFO、socket、字符设备、块设备，以及指向这些类型的符号链接）→ `error.code="not_a_file"`，退出码 **3**。类型只用目标平台的元数据探测（不把「非目录」当成普通文件，也不先打开再判断），因此不会在 FIFO 上阻塞。指向普通文件的符号链接仍跟随并读取目标内容。目录、不存在、无权限、非法路径的分类与 v0.3.1 相同
- 空路径字符串 → `error.code="invalid_path"`，退出码 **3**
- `--format auto` 且文件名后缀不在白名单 → `error.code="unsupported_format"`，退出码 **3**（读取前裁决，文件不存在也先报这一条）
- `--format auto` 且参数为精确 `-` → `error.code="usage"`，退出码 **2**（读取前裁决，不等 stdin）
- 文件不存在 → `error.code="not_found"`，退出码 **4**
- 无权读取 → `error.code="permission_denied"`，退出码 **5**
- 未知 flag / 缺参 / 多余参数 / 缺子命令 / 未知 `--format` → 退出码 **2**

解析成功 → 退出码 **0**（即使有重复键）。

#### `get [--section <name>] <file> <key>` — 取一个键的值

在解析后的映射里查找恰好一个**限定名**（ordinal、大小写敏感，含 Windows）。

```bash
kvx get app.env DB_HOST
kvx --json get app.env DB_HOST
kvx get app.ini database.host
kvx get --section database app.ini host
kvx get --format toml app.toml database.host
kvx get --format auto --section database app.ini host
```

- `<file>` 规则同 inspect（含 `-` 表示 stdin；`--format auto` 时 `-` 为用法错误）
- `<key>` 必需；空串或仅空白 → `error.code="invalid_key"`，退出码 **3**
- 无 `--section`：把 `<key>` **整段**当作限定名查找（`DB_HOST` 与 `database.host` 都走这条，不按点拆分）
- 有 `--section`：查找 `name + "." + key`（不再拆 `<key>`）。`name` 空/仅空白/不匹配**当前方言**的节名模式 → `error.code="invalid_section"`，退出码 **3**，诊断不回显所给节名。env/INI 用 §2.4 的键模式（可含点）；`--format toml` 用 §2.4.1 的表名模式（不含点）；`--format auto` 用推断出的真实方言（`.toml` 走表名模式，`.env` / `.ini` 走键模式），不按字面值 `auto` 判断
- 校验顺序：路径 token → 方言（auto 的 `-` 与后缀）→ 键 → 节名 → 读取
- 键存在（值可为空字符串）→ 退出码 **0**
- 键不存在 → 退出码 **1**（`error.code="missing_key"`，`result` 仍给出报告）

人类轨（默认；调用方显式取一键，故打印该值，含敏感键）。无节时与 v0.1 同形（无 `section` 行）：

```
source  app.env
key     DB_HOST
exists  true
value   localhost
```

有节时多一行 `section`，`key` 为限定名：

```
source   app.ini
section  database
key      database.host
exists   true
value    localhost
```

不存在时无 `value` 行，`exists false`。

`-q`：存在则 stdout 一行即值（可为空行）；不存在则 stdout 为空。

#### `diff <left> <right>` — 只读比较两份 kv 文档

以下为默认比较。`diff --keys-only` 的结果和判定见文首 v0.9 契约。

比较两份文档**后写覆盖后的限定名键值映射**（不是逐行文本 diff，也不是三方合并）。那是 diffline 的领域。

```bash
kvx diff dev.env prod.env
kvx --json diff dev.env prod.env
kvx diff --format toml left.toml right.toml
kvx diff --format auto left.toml right.toml
kvx diff - right.env
kvx diff left.env -
```

- 恰好两个参数。每个参数要么是路径，要么**精确等于** `-`
- 精确 `-`：这一侧从 stdin 读取**整份原始文档**（不是逐行记录，也不是路径列表），再走与文件相同的 BOM 剥离、严格 UTF-8 与当前方言解析。`left` / `right` 结果字段原样保留 `-`
- 最多一侧是 `-`。两侧都是精确 `-` → 退出码 **2**（`error.code="usage"`，消息 `at most one input may be '-'`）。必须在打开文件或读取 stdin **之前**返回；stdin 一直不关闭也不能等待 EOF。此时已进入命令动作，`--json` 的 `result` 为 `null`
- `./-` 与其他含 `-` 的路径仍是实际文件，不表示 stdin。以 `-` 开头且不是单独 `-` 的参数视为未知 flag（退出码 **2**）；真实文件名以 `-` 开头时请写 `./-file`
- **先校验两侧参数 token，再严格按左→右 Load / 解码 / 解析，遇错立即返回。** 不预读右侧，也不借用 diffline「先读文件侧、失败则不读 stdin」的顺序。左侧解析、编码、缺失、非文件或权限错误优先于右侧的任何错误；左侧已失败时不读取右侧（右侧若是 `-`，stdin 保持未读）
- 空路径或仅空白 → `invalid_path` / **3**，同样在读取之前按左→右裁决
- 两侧共用同一方言（缺省 env/INI，或两边都按 `--format toml`）。缺省与 `toml` 不按扩展名猜测。`--format` 对文件侧与 stdin 侧同样生效
- `--format auto`（v0.6）：校验两侧 token、处理「两侧都是 `-`」之后，任一侧是精确 `-` → `usage` / **2**。再按左→右推断两侧后缀：左侧不支持的后缀先报 `unsupported_format` / **3**，然后才看右侧。两侧推断方言不同 → `usage` / **2**（消息 `--format auto resolved different dialects for left and right`）。以上都在打开任何文件之前。同方言时照常严格左→右 Load / 解码 / 解析，错误优先级与 v0.5 相同
- 映射相同（同一组限定名、每个键 ordinal 值相等）→ 退出码 **0**。比较模型仍是唯一的 `DiffResult`
- 有仅左侧 / 仅右侧 / 同限定名不同值 → 退出码 **1**（`error.code="not_identical"`，`result` 仍给出报告）
- 缺失键与空字符串值不同：一侧没有该限定名是 `only_left` / `only_right`；两侧都有且值都是空串则该键相同；一侧空串、另一侧非空才进入 `different`
- 任一侧路径不存在 → 退出码 **4**；解析/编码/非文件错误同 inspect。显式 `-` 不是文件系统路径，不走 `not_a_file`，也可以是管道。env/INI 与 TOML 的空 stdin（零字节，或只有注释/空行）是有效空文档，退出码仍按比较结果；YAML 空流为 `invalid_line` / **3**，`{}` 才是有效空映射

人类轨（默认；**只列限定名，不打印值**）：

```
left       dev.env
right      prod.env
identical  false
only in dev.env:
  DEBUG
only in prod.env:
  TLS_CERT_PATH
different:
  DB_HOST
```

带节时 only/different 列出限定名（如 `database.host`）。

相同则 `identical  true`，无 only/different 段。

- `-q`：相同时 stdout 为空；不同时每行 `-<key>`（仅左）、`+<key>`（仅右）、`~<key>`（值不同）；`<key>` 为限定名
- `-v` / `--reveal`：在 different 段键右侧投影左右值（脱敏规则同 inspect）；only 段仍只列键

### 2.3 stdin 批处理

v0.5 **不做**逐行多文档批处理，也不把 stdin 读第二次。inspect / get 的 `-`，以及 diff **恰好一侧**的精确 `-`，都表示把 stdin **整份原始字节**当作一个文档。`--format` 缺省或 `toml` 时对文件与 stdin 同样生效，diff 两侧仍共用一个方言；`--format auto` 无文件名可推断，遇到精确 `-` 在读取前退出 **2**（stdin 保持打开也立即返回）。stdin 与文件相同：按原始字节做严格 UTF-8，可剥离 BOM；不经控制台代码页把非法字节换成 U+FFFD。显式 `-` 读的是标准输入，可以是管道；这不是文件系统上的 FIFO，不走 `not_a_file`。

diff 两侧都是精确 `-` 时在读取前拒绝（退出码 2，`result` 为 `null`）。普通文件的类型探测、FIFO 提前拒绝，以及 inspect / get 的 stdin 行为保持不变。重复键、节与 TOML 子集规则不因来源是 stdin 而改变。源路径字段在该侧为 `-`。

### 2.4 方言（缺省：v0.2 env/INI）

解析在 `KvParser.Parse(ReadOnlySpan<char>)`：**纯函数、零 I/O**。字节解码与读文件在 `CommandRuntime`。不加 `--format` 时走本方言，与 v0.2 字节级兼容（除 envelope `version`）。

- 编码：输入按 **UTF-8**；UTF-8 BOM 可接受并剥离后再解码；非法 UTF-8 → 退出码 **3**
- 换行：LF / CR / CRLF 均作为行结束
- 空行（含仅空白）跳过
- 整行注释：去掉可选前导空白后，以 `#`、`!` 或 `;` 开头的行跳过。**不做**行内注释
- 可选 `export ` 前缀：去掉前导空白后若以 `export` + 空白开头，则剥掉该前缀再解析（dotenv）。节头行不走 `export`
- **节头（v0.2）**：去前导空白后若以 `[` 开头，则必须是合法节头，否则该行非法。形式：`[` + 节名 + `]` + 仅尾随空白（` ` / `\t`）。括号内 trim 空白后，节名必须匹配键模式 `^[A-Za-z_][A-Za-z0-9_.-]*$`（ordinal）。当前节从空串开始；之后的赋值属于该节。不能用 `[]` 回到无节。`[]`、未闭合、`]` 后非空白、`[[array]]`、非法节名 → `invalid_line`，退出码 **3**。不做同行 `[sec] key=value`、不做嵌套树、不做引号节名
- 分隔符：键与值之间第一个 `=` 或 `:`
- 本地键：分隔符左侧 trim；必须匹配 `^[A-Za-z_][A-Za-z0-9_.-]*$`（ordinal）。空键、空格键名 → 该行非法
- **限定名**：`section` 为空串时即本地键；否则 `section + "." + 本地键`（例 `[database]` + `host` → `database.host`）。机器轨 `key` 字段始终为限定名；另给 `section` 字段（无节时 `""`）
- 折叠身份是限定名：同节重复键后写覆盖；不同节同名本地键是两条（`a.x` / `b.x`）。无节键 `foo.bar` 与 `[foo]` 下的 `bar` 共用限定名 `foo.bar`，后写覆盖（不另做消歧）
- 值：分隔符右侧去掉**前导**空白，**保留**尾随空白；若整段被成对 `"` 或 `'` 包裹则剥一层。不做 `\n` / `\t` / `\uXXXX` 展开，不做 `${}` / `%VAR%` 插值，不做 `\` 续行
- 重复键：**后写覆盖**（dotenv）；inspect 报告 `duplicate_count` 与每键 `occurrences`，不改退出码
- 首条非法行即失败（`invalid_line`，退出码 3），不继续半解析。诊断为 `invalid line <n>: <reason>`，只含行号和原因，不回显键、节名或该行原文
- 整份读入内存；不提供流式 / 超大文件模式

### 2.4.1 方言（`--format toml`）

解析在 `TomlParser.Parse(ReadOnlySpan<char>)`：**纯函数、零 I/O**。编码 / BOM / 换行 / 读文件与 §2.4 相同。本子集**自行实现**，不引入 Tomlyn 或其他 TOML 库（见 §7）。

写死的允许形：

1. 空行（含仅空白）跳过
2. **整行注释**：去前导空白后以 `#` 开头。不做 `!` / `;` 注释（该行非法）。**不做行内注释**（`key = 1 # x` 为非法行）
3. **表头**：`[name]`，`]` 后仅空白；括号内 trim。`name` 必须匹配 `^[A-Za-z_][A-Za-z0-9_-]*$`（**不含点**）。当前表从空串开始，之后的赋值属于该表。`[]`、未闭合、`]` 后非空白、`[[array of tables]]`、点分表名 `[a.b]`、非法名 → `invalid_line`，退出码 **3**
4. **赋值**：`key = 标量`。仅 `=`（`:` 非法）。`key` 与表名同一模式（不含点，故不做点分键 `a.b = 1`）。`=` 两侧允许空白
5. **标量**（解析后一律变成字符串写入同一 `KvDocument`）：
   - **bool**：整段 token 恰好为 `true` 或 `false`（ordinal 小写）→ 值 `"true"` / `"false"`
   - **integer**：可选 `-` + `0` 或无前导零的十进制（`0` / `-7` / `42`）。无 `+`、无 `_`、无十六进制/八进制/二进制。值字符串等于该 token（`-0` 写作 `"-0"`）
   - **float**：必须含 `.` 或指数 `e`/`E`。形如可选 `-` + 整数部（`0` 或无前导零）+ 可选小数 `.`+数字 + 可选指数。无 `_`、无 `inf`/`nan`。值字符串等于去掉 `=` 右侧前导空白后的**字面 token**（`1.0` → `"1.0"`，`5e-2` → `"5e-2"`）
   - **string**：成对 `"..."`（基本）或 `'...'`（字面）。基本串允许转义 `\\` `\"` `\n` `\t` `\r`；其它转义、未闭合、跨行 → 非法。字面串不做转义、不能含 `'`。剥一层引号后的内容即为值（可为空串）
6. 重复限定名后写覆盖，规则同 §2.4
7. 首条非法行即失败，不半解析。诊断同样不回显表名、键或该行原文（与 §2.4 相同）

明确拒绝（均为 `invalid_line`，退出码 3）：`[[array of tables]]`、inline table `{ a = 1 }`、数组 `[1, 2]`、日期/时间、点分键、点分表名、多行 `"""` / `'''`、quoted key、`export` 前缀、YAML 语法。

限定名与 JSON 字段与 INI 相同：`[database]` + `host = "localhost"` → `key=database.host`，`section=database`，`value=localhost`。无表时 `section` 为空串。

`--format toml` 不是探测：扩展名为 `.env` 的文件若传入本 flag 也按 TOML 子集解析。

### 2.4.2 方言选择（`--format auto`，v0.6）

决策在 `InputFormat.Resolve(flag, token)`：**纯函数、零 I/O**，只看 flag 与参数字符串，在任何打开 / 读取之前完成。它在 env/INI、TOML 子集与有限 YAML 投影之间选择，不改 `KvParser` / `TomlParser`。

| `--format` | 参数 token | 方言 |
|------------|-----------|------|
| 缺省 | 任意（含 `-`） | env/INI（§2.4），**不看文件名** |
| `toml` | 任意（含 `-`） | TOML 子集（§2.4.1），**无视后缀** |
| `yaml` | 任意（含 `-`） | 有限 YAML 投影（本版批准契约），**无视后缀** |
| `auto` | 精确 `-` | `usage` / **2**（无文件名可推断；不读 stdin） |
| `auto` | 文件名后缀 `.toml` | TOML 子集 |
| `auto` | 文件名后缀 `.env` / `.ini` | env/INI |
| `auto` | 文件名后缀 `.yaml` / `.yml` | 有限 YAML 投影 |
| `auto` | 其他 | `unsupported_format` / **3** |

- 后缀取自路径最后一段文件名的最后一个扩展名（`Path.GetFileName` 后 `Path.GetExtension`），按 **OrdinalIgnoreCase** 比较：`APP.TOML`、`App.Ini`、`.ENV` 均命中
- 文件名恰为 `.env` 视为后缀 `.env`，按 env/INI 解析
- 不支持（`unsupported_format` / 3，不猜测、不回退到缺省方言）：`.env.local`、`app.toml.bak` 等多段后缀、无后缀（`config`）、空后缀（`app.`）、以分隔符结尾的路径、`.xml` / `.json` / `.properties` 等其他后缀
- 目录名中的点不参与判断（`dir.toml/app.ini` → env/INI）。Windows 上 `\` 与 `/` 都是分隔符
- `./-` 是路径而非 stdin；其文件名 `-` 无后缀，auto 下为 `unsupported_format` / 3
- 后缀裁决先于读取：文件不存在但后缀不支持时报 `unsupported_format`，不报 `not_found`
- 只看文件名，**不嗅探内容**。内容与后缀不符时（`.toml` 里写 env 语法）照推断出的方言解析，失败即 `invalid_line` / 3
- diff：两侧各自推断，必须得到同一方言，否则读取前 `usage` / 2（见 §2.2 diff）
- get `--section`：按推断出的方言校验节名（见 §2.2 get）
- 诊断：`unsupported_format` 的消息为 `--format auto cannot infer a dialect from file name: '<token>'`，回显的是调用方给的路径，不含文件内容；stdin 拒绝消息为 `--format auto cannot infer a dialect from stdin '-'`

### 2.4.3 YAML 投影（v0.7）

完整允许、拒绝与资源约束见本版批准契约。示例：

```yaml
root: 01
database:
  connection:
    host: localhost
    enabled: TRUE
    empty: ""
```

投影依次为 `root`、`database.connection.host`、`database.connection.enabled`、`database.connection.empty`；值为字符串 `01`、`localhost`、`TRUE`、空串，父路径分别为空、`database.connection`。`get --section database.connection app.yaml host` 与完整限定名取值同源。quoted key 解码后仍验证键段；所有显式 tag（包括裸 `!`）拒绝。根映射深度为 1；重复赋值也计入 100000 的叶子事件预算。

### 2.5 敏感值（人类轨默认）

常规结果模型中的 `value` 在 **`--json` 中输出原文**。`diff --keys-only` 另用 `KeyDiffResult`，人类轨和机器轨均从该无值模型输出。

**限定名**（OrdinalIgnoreCase）含下列子串之一视为敏感：`password`、`secret`、`token`、`apikey`、`api_key`、`private`、`credential`、`passwd`、`auth`。

| 场景 | 人类轨值 |
|------|----------|
| inspect 默认 / `-q` | 不打印值 |
| inspect `-v` | 非敏感：超过 24 个字符则取前 24 个字符加 `…`；敏感：固定 `********`（不泄漏长度） |
| `--reveal` | 完整值（含敏感键）；`-q` 仍优先、不打印值 |
| get | 打印所请求键的完整值（调用方显式取出） |
| diff 默认 / `-q` | 不打印值 |
| diff `-v` / `--reveal` | 同 inspect 的投影规则，用于 `different` 段 |

### 2.6 示例即契约（`--help` 内嵌，每条都有对应测试）

根命令 `--help` 至少两条真实可运行示例，并含一条带 `[section]` 的 get 与一条 `--format toml`（测试在临时目录写入 `app.env` / `app.ini` / `app.toml` 后按示例调用）：

```bash
kvx inspect app.env
kvx get app.env DB_HOST
kvx get app.ini database.host
kvx inspect --format toml app.toml
kvx inspect --format auto app.toml
kvx completion bash
kvx man
```

子命令 `--help` 另附：

```bash
kvx inspect --json app.env
kvx get --json app.env DB_HOST
kvx get --section database app.ini host
kvx get --format toml app.toml database.host
kvx get --format auto --section database app.ini host
kvx diff dev.env prod.env
kvx --json diff dev.env prod.env
kvx diff --format toml left.toml right.toml
kvx diff --format auto left.toml right.toml
kvx diff - right.env
kvx diff left.env -
```

`completion` / `man` 的 `--help` 示例（每条有对应测试；重定向与管道后缀属于 shell，测试只跑 kvx 自身）：

```bash
kvx completion bash
kvx completion pwsh > kvx-complete.ps1
kvx man
kvx man | man -l -
```

`kvx get app.ini database.host` 同时出现在根帮助与 get 帮助中，对应同一条命令级测试即可。`kvx inspect --format toml app.toml` 同时出现在根帮助与 inspect 帮助中，对应同一条命令级测试即可；`kvx inspect --format auto app.toml` 同理。v0.6 的三条 auto 示例（inspect / get / diff）各有外部进程测试，在临时目录写入合成的 `app.toml` / `app.ini` / `left.toml` / `right.toml` 后以该目录为 cwd 调用。`kvx diff - right.env` 与 `kvx diff left.env -` 只出现在 diff 帮助中；对应测试必须用外部进程写入原始 stdin 字节，不能只替换 `Console.In`。

### 2.7 v0.4 扩展：`completion` 与 `man`

> 本节两个子命令属**工件输出命令**（输出文档制品而非查询数据），与 inspect / get / diff 分属两组：不适用双轨输出原则（无机器轨）、不参与 stdin、不受 `--format` / `--reveal` / `--section` 影响。交付本节即补齐 conventions §14.1 `Docs/` 三件套（`HelpText` · `CompletionScripts` · `ManPage`）。v0.4 不改变 v0.1–v0.3.2 任何已定稿数据契约（机器轨兼容性红线，见本节末）。模板是编译期常量，不做运行时生成（conventions §14.3）。本工具不把补全脚本写入任何 shell profile。

#### `completion <shell>` — Shell 补全脚本

签名：`kvx completion <shell>`；`<shell>` ∈ `bash` | `zsh` | `pwsh`，由 System.CommandLine 的 `AcceptOnlyFromAmong` 在解析层裁决。无参数，或取值不在枚举内（含 `cmd`、`fish`、`powershell`）→ 退出码 **2**。多余位置参数 → **2**。

生成方式：**手写静态模板、编译期常量字符串**（`Docs/CompletionScripts.cs`）。不做运行时生成、不依赖 `dotnet-suggest`、不做每次 Tab 回调 kvx 的动态方案。漂移由命令面守护测试封堵：测试遍历真实命令树，断言三份模板覆盖全部子命令名与选项。

脚本输出到 stdout，行尾固定 LF（源文件为 CRLF 时在 `For` 中 `ReplaceLineEndings`，避免 bash/zsh 出现 `$'\r'`）。不读 stdin。

- `bash`：`complete -F _kvx_complete -o default kvx`。子命令探测遍历已输入词，跳过 `-*`；`--format` 与 `--section` 还要跳过紧随的值，使 `kvx --format toml inspect <Tab>` 不会把 `toml` 当成子命令。`--format` 的补全值是 `toml`、`auto` 与 `yaml`（子命令为 completion / man 时不给这些值）。位置参数的路径交给 `-o default`，不用未加引号的 `compgen -f`，避免 IFS 拆开含空格的文件名。
- `zsh`：`compdef _kvx kvx`，补全范围与 bash 一致，同样跳过带值选项的下一个词；`--format` 的值用 `(toml auto yaml)`。
- `pwsh`：`Register-ArgumentCompleter -Native -CommandName kvx`（面向 PowerShell 7+）。用 `$skipNext` 跳过 `--format` / `--section` 的值。上一个词是 `--format` 时只给 `toml` / `auto` / `yaml`（工件命令不给），是 `--section` 时不给候选。不保留未使用的 `$prev`。

工件命令的补全候选不含 `--json`、`--format`、`--reveal`、`--section`。`completion` 的位置参数只提供 `bash` / `zsh` / `pwsh`。

选项适用性：`--json` → 退出码 **2**（stderr 说明不接受）；`--format` / `--reveal` / `--section` 未在本命令注册，写在子命令名之后 → **2**；写在子命令名之前由动作拒绝 → **2**。`-q` / `-v` / `--no-color` 静默无效果。未知 flag（含 `--dry-run`，本工具不提供）→ **2**。

示例（与 `--help`、测试逐条对应）：

```bash
kvx completion bash
kvx completion pwsh > kvx-complete.ps1
```

边界：`completion bash` 的脚本含全部 6 个子命令名（inspect / get / diff / check / completion / man）；`completion` → **2**；`completion cmd` / `fish` / `powershell` → **2**；`completion bash --json` → **2**；`completion bash --format toml` → **2**；`completion zsh --section database` → **2**；`completion pwsh -q` → 正常输出。

#### `man` — roff 手册页

签名：`kvx man`。无位置参数。多余参数 → 退出码 **2**。

交付方式：**新子命令输出内嵌静态 roff 模板**（`Docs/ManPage.cs` 编译期常量）。`.TH` 的版本串与 `JsonOut.ToolVersion` 拼接，和 `kvx --version` 一致，不另硬编码一份版本。正文中文，段落标题保留 man 英文大写惯例（NAME/SYNOPSIS/…），供 `lexgrog` / `apropos` 识别 `NAME`。模板为 UTF-8，面向 man-db/groff。连字符按 roff 写成 `\-`。输出不含 CR。不读 stdin。

内容至少包括：全部子命令（inspect / get / diff / check / completion / man）、全局选项与 get 的 `--section`、完整退出码表（0、1、2、3、4、5、10–63、124）。diff 段写明最多一侧为精确 `-` 时读取整份文档，两侧都是 `-` 在读取前拒绝。退出码 2 覆盖这一用法错误；退出码 3 不再把 diff 的 `-` 写成输入无效。

选项适用性与 `completion` 相同：`--json` → **2**；`--format` / `--reveal` / `--section` 未注册 → **2**；`-q` / `-v` / `--no-color` 静默无效果。

示例：

```bash
kvx man
kvx man | man -l -
```

#### 守护测试

- 从 `Program.BuildRootCommand()` 遍历真实命令树：每个子命令名、每个受守护的选项名与别名（`-x` / `--xxx`；不含 `/h`、`-?`、`/?`）必须出现在三份补全模板和 man 页中。
- completion 的 shell 枚举取自命令树补全候选，三份模板与 man 页都要覆盖 `bash` / `zsh` / `pwsh`。
- man 的 `.TH` 与 `--version` 同源；EXIT STATUS 段覆盖退出码表全部代号，并覆盖 `ExitCodes` 常量。
- 两份工件的输出行尾只有 LF。
- `--help` 新增示例各自有可运行测试。shell 重定向与 `| man -l -` 属于 shell，测试只验证 kvx 自身退出码与 stdout。

#### 机器轨兼容性红线

v0.4 **不改变**任何既有 JSON schema、字段、退出码或 error.code 枚举。inspect / get / diff 的 envelope、result 字段与顺序、error.code 全部字节级不变。`completion` / `man` 不产生 JSON result（传入 `--json` 直接拒绝，退出码 2），因此 §4.2 与 §4.3 **不新增行**。当时唯一允许的字节变化是 envelope `version` 随 `ToolVersion` 由 `"0.3.2"` 变为 `"0.4.0"`。

v0.5 同样不新增 result 字段或 error.code。两侧都是普通文件时，envelope 除 `version` 由 `"0.4.0"` 变为 `"0.5.0"` 外字节级不变。`diff - -` 进入命令动作后给出 envelope，`result` 为 `null`，`error.code` 为已有的 `usage`。

v0.6 不新增 result 字段。缺省与 `--format toml` 下 envelope 除 `version` 由 `"0.5.0"` 变为 `"0.6.0"` 外字节级不变。`--format auto` 的拒绝路径都在命令动作内：`unsupported_format`（新增 error.code，退出码 3）与 `usage`（stdin / 混合方言，退出码 2）均给出 envelope，`result` 为 `null`。`completion` / `man` 仍拒绝 `--format`（含 `auto`），man 页与补全模板只在数据命令的 `--format` 处列出 `auto`。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

**检查语义（写死）**：

- inspect：文件按当前方言解析成功 → **0**
- get：键存在 → **0**；键不存在 → **1**
- diff：映射相同 → **0**；有差异 → **1**。`--keys-only` 只按键名和出现次数判定。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 / 结果为是 | inspect 解析成功；get 键存在；diff 映射相同；check 通过；completion / man 正常输出 |
| 1 | 一般性失败 / 结果为否 | get 键不存在；diff 映射不同；check 未通过。completion / man 不使用 1 |
| 2 | 用法错误 | 缺子命令、未知子命令、未知 flag、缺少或多余参数、未知 `--format`；completion 缺 shell 或 shell 非法；man 多余参数；向 completion / man 传入 `--json` 或未注册的 `--format` / `--reveal` / `--section`；diff 两侧参数都是精确 `-`（读取前拒绝）；`--format auto` 遇到精确 `-`，或 diff 两侧推断方言不同（均读取前拒绝） |
| 3 | 输入无效 | 非法 UTF-8、非法行、空路径、目录或其他非普通文件（含 FIFO、socket、字符/块设备，以及指向它们的符号链接；元数据判定，不打开）、空键名、非法节名、`--format auto` 不支持的文件名后缀（`unsupported_format`） |
| 4 | 资源不存在 | 文件不存在 |
| 5 | 权限不足 | 无权读取该文件 |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | 预留（v0.6 无超时控制，不会出现） |

v0.6 实际可能出现的退出码仍是：**0、1、2、3、4、5**。completion / man 只用 0 与 2。退出码 124 与 10–63 预留不出现。不新增退出码（`unsupported_format` 复用 3）。

## 4. JSON 输出

### 4.1 Envelope

inspect 成功（无节文件；加法字段 `section` 为空串）：

```json
{
  "tool": "kvx",
  "version": "0.11.1",
  "command": "inspect",
  "ok": true,
  "result": {
    "source": "app.env",
    "count": 3,
    "duplicate_count": 1,
    "keys": ["DB_HOST", "RETRY", "PASSWORD"],
    "entries": [
      {"key": "DB_HOST", "section": "", "value": "localhost", "line": 2, "occurrences": 1},
      {"key": "RETRY", "section": "", "value": "2", "line": 5, "occurrences": 2},
      {"key": "PASSWORD", "section": "", "value": "s3cret", "line": 6, "occurrences": 1}
    ]
  },
  "error": null
}
```

inspect 带节（INI 或 `--format toml`；`key` 为限定名）：

```json
{
  "tool": "kvx",
  "version": "0.11.1",
  "command": "inspect",
  "ok": true,
  "result": {
    "source": "app.toml",
    "count": 2,
    "duplicate_count": 0,
    "keys": ["database.host", "database.port"],
    "entries": [
      {"key": "database.host", "section": "database", "value": "localhost", "line": 2, "occurrences": 1},
      {"key": "database.port", "section": "database", "value": "1433", "line": 3, "occurrences": 1}
    ]
  },
  "error": null
}
```

get 键不存在（`ok=false` 且 `result` 仍给出报告）：

```json
{
  "tool": "kvx",
  "version": "0.11.1",
  "command": "get",
  "ok": false,
  "result": {
    "source": "app.env",
    "key": "NO_SUCH",
    "section": "",
    "exists": false,
    "value": null,
    "line": null
  },
  "error": {
    "code": "missing_key",
    "message": "key is not set"
  }
}
```

diff 有差异（`ok=false` 且 `result` 仍给出报告；无节时 `key` 与 v0.1 相同）：

```json
{
  "tool": "kvx",
  "version": "0.11.1",
  "command": "diff",
  "ok": false,
  "result": {
    "left": "dev.env",
    "right": "prod.env",
    "identical": false,
    "only_left": ["DEBUG"],
    "only_right": ["TLS_CERT_PATH"],
    "different": [
      {"key": "DB_HOST", "left": "localhost", "right": "db.prod.example"}
    ]
  },
  "error": {
    "code": "not_identical",
    "message": "key-value maps differ"
  }
}
```

I/O / 用法 / 非法行等尚未形成业务结果时：`ok=false`，`result` 为 `null`，`error` 非空。`command` 为子命令名；根级失败（缺子命令、未知 `--format`）在未进入动作时不保证 envelope（解析期写 stderr，退出码 2）。

### 4.2 各子命令 result schema

[机器输出契约](../schemas/kvx-output.schema.json) 使用 JSON Schema 2020-12。校验时传入完整报告。普通比较和仅键比较的 `result` 必须恰好符合下表中的一种结构，两者都要保留空数组。仅键比较可在 `identical=true` 时列出重复键。两侧次数是否相等由实物测试核对。

| 子命令 | result 字段 |
|--------|-------------|
| inspect | `source`；`count`；`duplicate_count`；`keys`（限定名，首次出现序）；`entries[]`：`key`（限定名）、`section`（无节时 `""`）、`value`（原文 / TOML 标量规范化字符串）、`line`（获胜赋值的 1-based 行号）、`occurrences` |
| get | `source`；`key`（查找用的限定名）；`section`（命中条目的节，未命中且未给 `--section` 时为 `""`；给了 `--section` 则为该节名）；`exists`；`value`（不存在时 `null`）；`line`（不存在时 `null`） |
| check | valid、missing、duplicates、empty、extra、type_mismatches，详见文首 |
| diff（默认） | `left`；`right`；`identical`；`only_left`；`only_right`；`different[]`：`key`（限定名）、`left`、`right`（两侧原文） |
| diff --keys-only | `keys_only`（恒为 true）、`identical`、`only_left`、`only_right`、`duplicates[]`（`key`、`left_count`、`right_count`），不含值或路径 |

人类轨与 `--json` 轨共用上述结果类型（conventions §3.1）。默认比较的敏感值掩码只发生在人类轨投影。`--format` 不进入 result（它是输入方言，不是输出字段）；`--format auto` 推断出的方言同样不进入 result，`source` / `left` / `right` 仍原样回显参数。

### 4.3 错误码（error.code）

`invalid_rules` · `check_failed` · `invalid_line` · `invalid_encoding` · `invalid_path` · `invalid_key` · `invalid_section` · `not_a_file` · `not_found` · `permission_denied` · `missing_key` · `not_identical` · `usage` · `unsupported_format`（v0.6）

`missing_key` / `not_identical` / `check_failed` 与 `result` 同时出现。只有 `check` 的规则文件无效时会返回 `invalid_rules`（退出码 3），此时 `result` 为 `null`。未知 `--format`（含 `AUTO` 等非小写）走解析期 `usage`（退出码 2），不保证 envelope。`unsupported_format`（退出码 3）只由 `--format auto` 产生，`result` 为 `null`。

## 5. 平台与编码规则

- 路径参数在 Windows 上同时接受 `/` 与 `\`；Linux/macOS 按 POSIX 路径
- 所有文本输入按 UTF-8 处理（conventions §4）；UTF-8 BOM 可接受
- 重定向到管道或文件的 stdout（含 `--json` 与人类轨）按 UTF-8 写出，不随控制台代码页变成 GBK 等本地编码；不修改交互式控制台代码页。Windows 上换行仍可能是 CRLF
- 键查找、节名与值比较一律 **Ordinal**（Windows 也不做大小写折叠——这是文件内容，不是 Win32 环境块）
- 换行风格本身不是检查目标（CRLF 文件仍按方言解析）；那是 encx 的领域
- 读文件是 I/O，不得当成纯函数
- 命令级输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim / ReplaceLineEndings）
- 跨平台显式用例：Windows `/` 与 `\` 读同一文件；CRLF 文件；UTF-8 中文**值**

## 6. 非目标

- ❌ 不做 `set` / 写回 / 原地编辑 / 原子保存（早期方案有 `kvx set`，**本工具禁止**）
- ❌ 不做把 `.env` 加载进进程环境（那会变成 envx 的写侧）
- ❌ 不做完整 INI 全家桶（嵌套、同行赋值、引号节名、`[]` 回到无节）；v0.2 只识别 `[section]` 与限定名
- ❌ 不做完整 TOML 全家桶：`[[array of tables]]`、inline table、数组、日期、点分键、多行字符串、quoted key
- 不做完整 YAML、序列、复杂键、anchor/alias、merge key、显式 tag、多文档；只提供批准的有限映射投影。不做 JSON（JSON 是 jsoncheck）
- ❌ 不做按内容嗅探方言；不做缺省自动探测（不加 `--format` 永远是 env/INI）。`--format auto` 只认 `.toml` / `.env` / `.ini` / `.yaml` / `.yml` 后缀白名单，不扩展到 `.env.local`、`.properties`、`.cfg`、`.conf` 等，不回退
- ❌ 不做 diff 混合方言（一侧 TOML、一侧 env/INI）
- ❌ 不做 jq / JSONPath / 嵌套查询
- ❌ 不做 `${VAR}` / `%VAR%` 插值、`\` 续行（env/INI）；TOML 基本串只允许 §2.4.1 列出的转义
- env/INI 不做行内注释；YAML 注释由库按语法解析
- ❌ 不做逐行文本 diff（那是 diffline）
- ❌ 不做 diff 两侧同时读 stdin，也不把 `-` 当成路径列表或逐行记录
- ❌ 不做配置合并或三方合并
- ❌ 不做目录递归、glob、多文件汇总
- ❌ 不做运行时生成 man / completion，也不把补全脚本安装进 shell profile（v0.4 只交付编译期静态模板）
- ❌ 不做修改系统状态的操作，因此不提供 `--dry-run`

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 解析 | 2.0.10 | ConsoleAppFramework | 与 pathx/jsoncheck/envx 同一官方库；Microsoft Learn 确认 trim-friendly / AOT-capable；`--format` 用 `AcceptOnlyFromAmong("toml", "auto", "yaml")` 把未知取值映射为退出码 2 | ✅ |
| System.Text.Json | envelope 源生成序列化 | 运行时自带（.NET 10） | Newtonsoft.Json | 禁反射序列化；`JsonSerializerContext` 源生成 | ✅ |
| YamlDotNet | YAML 词法与语法事件 | 18.1.2 | 其他成熟 YAML 库 | MIT 许可，net10.0 无额外包依赖，沿用已有事件接口 | 用固定 SDK 10.0.115 和 ILCompiler 10.0.15 在 Windows、Linux x64 校验 Native AOT |
| （不引入）Tomlyn 等 TOML 库 | 完整 TOML | — | 自写子集 `TomlParser` | 本版只要 `#` / `[table]` / 标量；拉全家桶会把数组、日期、inline table 带进发布物与 AOT 裁剪面。子集自行实现，测试覆盖拒绝形 | — |

YAML 唯一配置解析依赖为 YamlDotNet，限定 Core 事件 API；不调用对象反序列化或反射绑定。测试依赖（xunit 等）不入发布物。不抽取 envx / jsoncheck 代码（尚未出现「相同且会因同一原因一起变化」的代码，conventions §5）。不改 envx / jsoncheck。

### 7.2 交叉点文件（本版最小范围）

| 文件 | v0.9 | 说明 |
|------|------|------|
| `xutils-dotnet/src/Kvx` 与 `tests/Kvx.Tests` | 改 | 本工具实现与测试 |
| `docs/tools/kvx.md` | 改 | 本设计文档 |
| `docs/user/tools/kvx.md` | 改 | 补充键结构比较示例 |
| `scripts/smoke/cases/kvx.ps1` 与 `scripts/tests/smoke-contract.Tests.py` | 改 | 增加键比较、无值输出及参数冲突用例，更新版本，逐字核对冻结内容 |
| `samples/generate.ps1` | 不改 | 夹具已够用；缺夹具时才重新生成 |
| `README.md` | 无 | 本次依赖升级不改变首页用法 |
| `xutils-dotnet/XUtils.slnx` | 不改 | v0.1 已挂入 |
| `.github/workflows/release-dotnet.yml` | 不改 | `kvx-v*` 已覆盖 |
| `docs/conventions.md` | 不改 | 不扩写全局规范 |

不改 envx / jsoncheck 或其他工具行为与 golden。

## 8. AOT 发布配置（C# 线）

csproj 采用 [conventions.md §9.2](../conventions.md) 标准模板（`PublishAot` + `InvariantGlobalization` + `StripSymbols`）。`InvariantGlobalization` 已在 `Directory.Build.props` 全局启用。AOT 不支持交叉编译，各 RID 在对应平台编译（CI 矩阵见 conventions §11）。

| RID | 产物命名 |
|-----|----------|
| `win-x64` | `kvx.exe` |
| `linux-x64` / `osx-arm64` | `kvx` |

体积与冷启动预算见 conventions §9.3。当前 `JsonOut.ToolVersion` 与 csproj `<Version>` 必须同为 `0.11.1`。不覆盖任何既有标签。本次仅升级既有的 YAML 解析依赖。

## 9. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Kvx/` + `xutils-dotnet/tests/Kvx.Tests/`，挂入 `XUtils.slnx`
- 分层对齐 conventions §14：`Program.cs` 纯入口 + `Cli/` + `Cli/Commands/`（Inspect/Get/Diff/Completion/Man）+ `Core/` + `Output/` + `Docs/`（HelpText、CompletionScripts、ManPage）；目录不映射命名空间
- completion / man 的模板是编译期常量；行尾在取出时归一为 LF。守护测试遍历 `BuildRootCommand()` 的真实命令树
- `KvParser.Parse`、`TomlParser.Parse`、`YamlParser.Parse`、`InputFormat.Resolve` 与 `KvRedact` 为纯函数，零 I/O；`File.ReadAllBytes` / stdin 在 `CommandRuntime`
- 命令级 golden：人类轨与 `--json` 轨双覆盖；`--help` 每条示例均有对应测试（§2.6），对临时 `app.env` / `app.ini` / `app.toml` 发起 I/O
- 必测跨平台用例：CRLF 文件；UTF-8 中文值；Windows 路径 `/` 与 `\`；重复键后写覆盖；敏感键人类轨不默认打印全文；get 缺键=1；diff 差异=1
- 必测节：合法 `[section]`；跨节同名本地键是两条；`--section` 与 `section.key` 同源；无节文件 JSON `section` 为空串且键名不变；非法节头仍 `invalid_line`
- 必测 TOML：`--format toml` 表映射 `section.key`；int/bool/float 字面规范化；缺省不加 `--format` 仍走 env/INI（含 `:` 分隔仍合法）；未知 `--format` 退出码 2；`[[array]]` / 点分键 / inline table 为 `invalid_line`
- 必测 auto（v0.6）：`InputFormat.Resolve` 纯函数表驱动（三种后缀、大小写、文件名 `.env`、`.env.local` / 无后缀 / 其他后缀、目录名带点、`./-`、Windows `\`）；auto 结果与显式方言字节相同（双轨）；缺省遇 `.toml` 文件仍按 env/INI；显式 `toml` 遇 `.env` 仍按 TOML；BOM / CRLF / 中文值；非法 UTF-8；`--section` 按真实方言校验；同方言 diff；混合方言读取前拒绝；左侧不支持后缀优先于右侧；左侧解析错误优先；默认 / `-q` / `-v` / `--reveal` / `--json` 脱敏不变；`AUTO` / `Auto` / `detect` 为 2；completion / man 拒绝 `--format auto`。外部进程保持 stdin 打开时 inspect / get / `diff - x` / `diff x -` / `diff - -` 在时限内退出 2；显式 `toml` 的 stdin diff 不变；三条 auto 帮助示例各有外部进程测试。守护测试断言真实 `--format` 补全候选为 {toml, auto} 且三份模板与 man 页都含这两个值，工件命令分支不提供
- 读路径：`File.GetAttributes` 只用于保留目录 / 缺失 / 权限 / 非法路径分类（它不打开 FIFO）。随后确认普通文件，确认之后才 `ReadAllBytes`。Windows 用 `CreateFileW`（仅 `FILE_READ_ATTRIBUTES`、共享全开、`FILE_FLAG_BACKUP_SEMANTICS`）加 `GetFileType` / `GetFileInformationByHandle`；长路径失败时用 `\\?\` 再试一次。不用 `FindFirstFile`，以免父目录拒绝列目录（RD）而文件本身可读时被记成权限不足。命名管道与 `NUL`/`CON` 不是磁盘文件，目录看句柄属性，均 `not_a_file`。Linux 只做一次跟随链接的 `statx`（失败再 `stat`），不再先 `lstat`；FIFO 与指向 FIFO 的链接都得到非普通类型。macOS 仍用 `lstat`/`stat`。指向普通文件的符号链接继续跟随。探测用 `LibraryImport`（AOT 源生成，无新依赖）；csproj 因此打开 `AllowUnsafeBlocks`
- POSIX：临时 FIFO、指向该 FIFO 的符号链接、指向普通文件的符号链接交给**外部** kvx 进程。FIFO 与 FIFO 链接的人类轨和 `--json` 均为退出码 3 / `not_a_file`；普通文件链接仍读到内容。测试有时限，超时则杀掉进程树；`finally` 只删除本用例创建的临时目录。非 POSIX 不执行该用例，缺平台时不得把跳过当成已实跑
- diff stdin：左右两侧各有外部进程用例，stdin 写入原始字节（含 BOM 与非法 UTF-8），不能只替换 `Console.In`。两侧都是 `-` 时保持 stdin 打开并在时限内退出 2，`--json` 的 `result` 为 `null`。另覆盖空流与空值、`only_left` / `only_right` 方向、`different`、缺省 env/INI 与 `--format toml`、`./-`、左侧解析错误优先于右侧缺失、默认 / `-q` / `-v` / `--reveal` / `--json`，以及全部 `--help` 示例。默认比较仍只用 `DiffResult`；人类轨默认与 `-q` 不打印值
- 必测 YAML：`YamlParserTests` 覆盖映射/flow/块标量/解码文本/键段/重复顺序与次数/一基行号/null/所有不支持形状，以及 64/65 深度、100000/100001 赋值（含重复）。`YamlCliTests` 覆盖双轨同源 schema、get、diff、auto、section、脱敏与完整原值，三动作资源失败无部分结果。`YamlProcessTests` 覆盖真实 UTF-8/BOM/CRLF/stdin、左右读取优先级与保持 stdin 打开、帮助示例、普通链接、FIFO/socket/目标链接与普通用户权限拒绝；缺平台明确跳过。
- v0.7 三条新增帮助示例各有外部进程相对路径夹具测试：`inspect --format yaml app.yaml`、`get --format yaml --section database.connection app.yaml host`、`diff --format yaml left.yaml right.yml`。守护测试保留原有未知后缀/格式拒绝，改用仍不支持的 XML；真实补全候选为 {toml, auto, yaml}。
- 交叉点（最小）：见 §7.2

## 10. 范围冻结

历史版本能力见 §2.0。v0.9 增加 `diff --keys-only`，并沿用仓库的终端颜色判定。更新范围见 §7.2。保留旧 env/INI/TOML、stdin、文件安全和同源输出模型；不改全局规范、共享构建配置、NuGet 源、CI、其他工具或技能。完整 YAML、序列、anchor/alias、merge key、显式 tag、多文档、内容嗅探、混合方言 diff、set/写回、jq 式查询、配置合并和 shell profile 安装均不进入本版。
