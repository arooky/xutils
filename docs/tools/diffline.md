# diffline — 两个文本文件的行级差异摘要

> 版本：v0.6.7 · 技术栈 C#/.NET · 修订于 2026-12-23

[日常用法与示例](../user/tools/diffline.md) · [源码版本核对](../workflow/version-index.md)

> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 分期依据：v0.4.3 已发布非普通文件在打开前拒绝（`diffline-v0.4.3`，本版不覆盖）。v0.5 只允许 **左右两个输入里最多一个精确的 `-`** 表示从 stdin 读取文本字节。不改 Myers、不改 trim / collapse / ignore-case 顺序、不扩展完整 diff 或递归比较。禁止 `--mode json` / `--mode properties`（会和 envelope 的 `--json` 搅在一起）。不做目录递归、统一 diff 正文、三路合并；不得做成 git diff。不改 linex。v0.5.1 只修复 v0.5.0 延后解码造成的错误优先级和 stdin 等待退化，不重做已完成的单侧 stdin，不新增 flag。

## v0.6.7 长行、重复行与大量差异

对照 GNU diffutils 3.12 实测，`diff a b` 会列出不同行的正文，内容相同返回 0，有差异返回 1，文件不存在返回 2。这里继续只给行级摘要和块位置，缺失文件按套件约定返回 4。以三行文本仅第二行不同为例，GNU diff 给出 `2c2` 和原文，本工具给出 `changed 1`、`first 2`，JSON 另含完整块位置。

本版验收要求如下。

- 旧版可完成的同一对输入，逐块对照行号、数量、顺序和种类。覆盖无公共行、少量或大量按序公共行、重复行、交叉、移动、混合空白和跨块 Unicode。沿用 Myers 并列选择规则。不得用哈希值代替相等比较。
- 维持 64 MiB 工作区和 1 GiB 输入与结果估算预算，保留边界测试。索引容纳不下或有多种对齐时回到精确搜索。预算不足或输出前取消时，JSON 只给一个完整失败对象，结果为空。
- 用相同平台、同型实物和同一批输入各测至少三轮，核对程序摘要、双流及原退出码。记录长行、重复、稀疏、大量差异和小文件的进程峰值与耗时，另量取消响应。

## v0.6.6 响应文件路径与展开限制

Unix 由系统按原路径顺序打开 `@jump/../args.rsp`。链接目录与 `..` 不能提前相消，普通文件后接 `/../` 也不会退回同名文件。Windows 沿用系统完整路径规则。只在一次解析内按区分大小写的路径缓存成功读取的内容。Unix 合并中间的 `.` 和重复分隔符，保留 `..`，不同链接拼写可能分别读取。嵌套路径仍相对进程工作目录，保留 System.CommandLine 逐行分词、引号、整行注释和 BOM 识别。

每次调用最多累计读取和展开 8 MiB 文件字节、65,536 个文件内分词、4,096 次响应文件引用。字节包括 BOM 和注释，分词包括嵌套的 `@文件`。顶层、空文件和缓存命中都按次计入引用，重复展开也重计相应字节和分词。三项分别限制长行、密集短参数和空文件反复引用，仍允许两次引用同一条 1,500 层的普通短路径链。超限按用法错误返回 2。业务文本的限制不变，需把字面量 `@left.txt` 与 `@right.txt` 放在命令行的 `--` 后。

## 当前契约和资源边界

日常命令和退出码以第 2、3 节为准。机器输出见第 4 节和[可校验的 JSON Schema](../schemas/diffline-output.schema.json)。比较结果不同时仍有完整结果及 `different` 错误，输入失败时结果为 null。旧版示例的版本号只表示当时的输出。

比较规范化后的行。没有公共行时整段为一个改块。所有公共行在两侧都唯一且顺序一致时，它们组成唯一的最长公共子序列，逐段统计间隙即可。先给较短一侧建开放寻址表，`n` 行用 `2n+1` 个 32 位槽，0 为空。每槽用 23 位存从 1 开始的行号，8 位存哈希片段，1 位标记重复。哈希只用于定位和排除不匹配项，碰撞时逐段核对全文。建表与查询时检查取消。首次扫描暂存前 16 个差异块，超过时按真实块数一次分配结果并复扫填充。工作区还计入这 16 个块的 320 字节和 256 字节余量。

公共行重复、交叉或索引超过 64 MiB 工作区预算时，放弃整份索引并回到精确 Myers。沿用原有并列选择和预算口径。设两侧行数之和为 N，最短编辑距离为 D，首次搜索按 `2N+1` 个整数的前沿和 N 个整数的脚本预留，已知 D 后按原全宽和实际层数核算重放预算。实际重放数组只访问对角线 `[-D,D]`，每步记录编辑前的左坐标，插入时按位取反。脚本仅含 D 个整数，连续相等行由坐标差恢复。重复或交叉的高差异输入仍可能需要较长时间。

### 大文本输入与结果内存

普通文件和重定向输入按块严格解码 UTF-8，首个 BOM 只去掉一次。每次最多读取 16,384 个 UTF-16 代码单元。分行时完成首尾空白处理，再按需折叠空格和 TAB。跨块保留未完成的行、CRLF 和连续空白的状态。无末尾换行的全空白行即使规范化为空也算一行。

比较前保留两侧行序列。短行与上一行逐字相同时复用字符串，满 64 行后另用 256 个固定槽查找非相邻的重复短行。跨块长行从规范化后的行首每 16,384 个代码单元切段，若段尾正好拆开代理对，则多收一个代码单元。相邻完全相同的整段可共用字符串。哈希、相等和取消检查都逐段执行，比较时不拼出第二份整行。JSON 使用源生成序列化，分段暂存 UTF-8，详细文本保留生成时的分段缓冲。成功生成且检查取消后才开始写出。

除算法的 64 MiB 工作区外，两侧行和结果共用 **1 GiB 估算预算**。新行按 32 字节加每个 UTF-16 代码单元 2 字节估算，空串及已复用的短行无需重计。长行按逻辑长度保守计入重复段，超过 16,384 个代码单元时另按 `64 × (1 + ⌊长度 / 16384⌋)` 字节预留分段对象和引用数组。跨块读取时计入当前行、32 KiB 尾段和分段余量，完成后切换为保留行计数。行引用表按容量和指针宽度计，扩容时计入旧表。差异结果按每块 512 字节预留数组及输出空间。估算依据是处理时保留的数据，无法从文件字节数直接推断。固定大小的读入和复用缓冲、运行时、垃圾回收时机和系统缓冲都会影响进程峰值，这两项预算均不承诺进程内存硬上限。

任一预算不足时返回 1，JSON 中 `error.code` 为 `resource_limit`，`result` 为 null。提示注明所需字节和预算，可缩小比较范围。读取前后、跨块复制、搜索、回溯、收块和输出前检查取消，取消时返回 1 和 `cancelled`。二者均不输出部分比较结果。普通文件底层的同步读取和已经开始的输出不能保证即时中断。

### v0.6.4 重复、交叉与大段移动

先用相同输入记录旧版逐块结果、耗时和进程峰值，分别覆盖重复公共行、次序交叉的公共行和整块移动，保留无共同、相同和局部变化对照。优化仅针对确需 Myers 的精确搜索，不新增选项、不改变分行、预处理、删除优先规则、JSON 结构或退出码。大段移动仍按插入和删除表示。

前沿第 d 层对角线 k 对应 (d+k)/2 次删除、(d-k)/2 次插入。删除不会超过左侧 n 行，插入不会超过右侧 m 行，所以只需计算 max(-d,d-2m) 到 min(d,2n-d)。二分回溯已知当前末层 D 的目标对角线 K，前驱每步只能移动一个对角线，重算第 d 层时再与 [K-(D-d), K+(D-d)] 取交集。其每个候选的两个潜在前驱都在上一层对应区间内，边缘仍按原规则判定。不靠启发式挑选公共行。回溯末半段之后重新读取当前目标，从而为前半段收紧范围。首层初始化与路径相等扫描仍按原逻辑。

工作区按原始完整前沿宽度、层数和脚本核算，仍限 64 MiB，无额外索引。重放仅复制上层可能使用的前驱区间。每层、每 64 条对角线及每 1024 行相等扫描检查取消。新增旧实现逐块差分、精确预算临界和高差异取消验收，耗时只记录实测，不承诺固定倍数。


## 历史兼容说明

### v0.6.2 日常帮助

前置文本比较示例，标明输入准备和差异退出码。前 15 行提供首条实际调用，完整参数继续可查。原有命令、数据输出和退出码不变。双平台验收

### v0.6.1 兼容补丁

普通文件重定向及双流合写保留实际写入顺序。详见共享标准流修复与验收。

## 1. 一句话定位

比较两个文本的行级变化，并汇总增、删、改块与首次变化位置。左右两个输入须明确给出，最多一侧可用标准输入；可组合首尾空白、行内空格/TAB和大小写规则。

## 2. 命令面

```
diffline [options] <left> <right>
diffline --completion <bash|zsh|pwsh>
diffline --man
```

入口形态论证（conventions §1.1）：diffline 只有一个核心动作——"比较两个文本输入并给出行级摘要"，没有相互独立的操作或工作流，故采用**平坦式**（无子命令）。`left` / `right` 是名词参数，选项只修饰比较与输出形态。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 两个普通文本文件的行级 Myers 摘要：增块 / 删块 / 改块计数、首处变更行号；双轨输出；相同=0、有差异=1 | 最小可用集；标签 `diffline-v0.1.0` |
| v0.2（已发布） | `--ignore-space`：比较前去掉每行首尾空白；Ordinal 仍区分大小写 | 标签 `diffline-v0.2.0`；不传该 flag 时比较规则与 v0.1 相同 |
| v0.3（已发布） | `--ignore-case`：行比较改 OrdinalIgnoreCase；可与 `--ignore-space` 同用（先 Trim 再忽略大小写） | 标签 `diffline-v0.3.0`；不传该 flag 时比较规则与 v0.2 相同 |
| v0.4（已发布） | `--collapse-space`：比较前把行内连续空格/TAB 折成单个空格；可与 `--ignore-space` / `--ignore-case` 同用（先 Trim，再折叠，再忽略大小写） | 标签 `diffline-v0.4.0`（本版不覆盖）；不传该 flag 时比较规则与 v0.3 相同（当时 envelope `version` 为 `0.4.0`，不新增 result 字段） |
| v0.4.1（已发布） | 无新 flag。平台拒绝的路径回到退出码 3；单侧空比较不再做平方分配 | 不扩命令面；envelope 与 `-V` 为 `0.4.1`；不覆盖 `diffline-v0.4.0` |
| v0.4.2（已发布） | 无新 flag。非 Windows 上超长文件名或超过 PATH_MAX 的路径按不存在处理，退出码 4；Windows 上超长组件仍是退出码 3 | 不扩命令面、不升 minor、不改依赖；envelope 与 `-V` 为 `0.4.2`；不覆盖 `diffline-v0.4.1` |
| v0.4.3（已发布） | 无新 flag、无新 error.code。两个参数在打开前必须是普通文件：FIFO、字符设备（如 `/dev/null`）、指向 FIFO 的符号链接返回 `not_a_file`（退出码 3），不阻塞 | 不扩命令面、不升 minor、不改依赖；envelope 与 `-V` 为 `0.4.3`；不覆盖 `diffline-v0.4.2`。Windows 保留设备名仍是 `invalid_path` |
| v0.5.0（已发布） | 无新 flag、无新 error.code、不改 JSON `result` 字段。左右参数仍必须显式给出两个；其中最多一个精确的 `-` 表示从 stdin 读文本字节到 EOF。两个 `-` 在任何读取前返回用法错误 2 | 标签 `diffline-v0.5.0`（不覆盖 `diffline-v0.4.3`）；envelope 与 `-V` 为 `0.5.0`。`./-` 仍是普通文件。比较算法与相同/不同退出码不变 |
| v0.5.1（已发布） | 无新 flag、无新 error.code、不改 JSON `result` 字段，不重做一侧 stdin。两个普通文件恢复左 `ReadFile`+`DecodeUtf8`、再右 `ReadFile`+`DecodeUtf8`。一侧为 `-` 时，先完整读取并解码普通文件，成功后才读取并解码 stdin | 标签 `diffline-v0.5.1`（本版不覆盖 `diffline-v0.5.0`）；envelope 与 `-V` 为 `0.5.1`。双 `-` 仍在读取前返回用法错误 2。比较算法、正常输入输出与路径错误分类不变 |
| v0.5.2（已发布） | 无新 flag、error.code 或 result 字段。修复 Windows 非 UTF-8 控制台代码页下的重定向 stdout/stderr 编码违约，入口固定无 BOM UTF-8 writer；不切换代码页，保留原始字节 stdin 与按侧解码 | 新附注标签 `diffline-v0.5.2`，不覆盖旧标签；envelope 与 `-V` 为 `0.5.2`。比较、预处理、路径分类、双轨布局和退出码不变 |
| v0.5.3（已发布） | 无新flag；精确检查点重放回溯、64MiB算法工作区预算、Ctrl+C取消读取/比较；新增resource_limit/cancelled，退出1 | 结果schema与原tie-break保持；详见§11 |
| **v0.6.0（已发布）** | 真实终端输入输出、同句柄类型核定、参数身份/失败恢复、平坦补全手册和任务帮助 | 保留F04算法/预算/取消及正常结果；新增io_error/1，错误附加值明确usage/2 |
| 更后（仅记录不实现） | `--mode json` / `--mode properties` 结构化比较 | 见 §6 |
| 更后 | 目录递归 diff、统一 diff 正文、三路合并、补丁应用 | 明确非目标，见 §6 |

v0.4 兼容说明：不传 `--collapse-space` 时**不**折叠行内空白；不传 `--ignore-case` 时，行相等仍为 **Ordinal**（区分大小写）；不传 `--ignore-space` 时仍**含首尾空白**。人类轨布局、退出码与 JSON `result` 字段集合与 v0.3 / v0.2 / v0.1 相同。后续扩展**不得**把 `--mode` 做成与全局 `--json` 冲突的输出形态，也不得把 diffline 做成 git diff / 合并工具。

v0.4.2 兼容：命令面、Windows 路径拒绝规则与 JSON `result` 字段与 v0.4.1 相同，仅 envelope `version` 为 `0.4.2`。非 Windows 上超长文件名或超过 PATH_MAX 的路径改为退出码 **4**（`not_found`）。

v0.4.3 兼容：命令面、退出码表、JSON `result` 字段与错误码集合与 v0.4.2 相同，仅 envelope `version` 为 `0.4.3`。不存在、权限不足、目录、普通文件和 Windows 保留设备名的分类不变。非普通文件在打开前拒绝。

v0.5.0 兼容：不传 `-` 时，路径检查、比较规则、人类轨布局、退出码与 JSON `result` 字段集合与 v0.4.3 相同，仅 envelope `version` 为 `0.5.0`。`-` 只在参数**精确等于**这一个字符时表示 stdin；`./-` 与其他路径仍按文件打开。结果里的 `left` / `right` 原样保留调用方写下的 `-`，不改成占位路径。

v0.5.1 兼容：命令面、退出码表、JSON `result` 字段与错误码集合与 v0.5.0 相同，仅 envelope `version` 与 `-V` 为 `0.5.1`。v0.5.0 把两侧字节都读完才一起 `DecodeUtf8`，左侧非法 UTF-8 会被右侧 `not_found` 盖过；坏 UTF-8 普通文件与 stdin 组合时也会先等 stdin 关闭。本版恢复按侧解码：两个普通文件先左后右，每一侧读完立刻解码；只有一侧是 `-` 时，普通文件读取并解码成功后才读 stdin。因此仅含非法 UTF-8 的左文件配缺失的右文件返回 `invalid_encoding` / **3**，而不是 `not_found` / **4**。坏 UTF-8 普通文件在左右两种 stdin 位置上，都在 stdin 仍打开时返回 **3**，且 `--json` envelope 完整。文件不存在、目录、非普通文件仍按原分类，在读取 stdin 或打开会阻塞的目标之前失败。左路径本身缺失时仍是 `not_found` / **4**，不提前解码右侧。双 `-` 仍在任何读取前返回 **2**。路径 token 预检、stdin 原始字节、结果 `left` / `right` 原样 `-`、文件类型防护、比较算法与正常比较输出不变。

v0.5.2 兼容：私有 Windows CP936 子进程已实证成功 JSON、人类摘要、错误消息和帮助不是有效 UTF-8。仅将标准输出双流固定为无 BOM UTF-8，并在进程内调用结束后恢复 writer；不修改共享控制台 Input/Output 代码页，不设置 stdin 文本解码。Windows/Linux 必需全 solution Release、本机 Native AOT、指定产物完整契约矩阵与七帮助示例、原 smoke，另实跑 Windows 私有 CP936 正负例。旧失败与全部原始双流保留，macOS 本轮未实跑。源码、帮助、JSON、README 与 smoke 版本为0.5.2。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4） |
| `-q, --quiet` | 只输出结果本身：人类轨一行四个整数 `added deleted changed first` |
| `-v, --verbose` | 详细模式：人类轨在摘要前输出每个 hunk 一行（种类与左右起始行） |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `--ignore-space` | 比较前去掉每行首尾空白（§2.2.1）；缺省关闭 |
| `--ignore-case` | 行比较改 OrdinalIgnoreCase（§2.2.2）；缺省关闭 |
| `--collapse-space` | 比较前把行内连续空格/TAB 折成单个空格（§2.2.3）；缺省关闭 |
| `--completion <shell>` | 独立生成bash/zsh/pwsh补全；不组合输入路径、比较选项、JSON或手册；不抢位置名completion/man |
| `--man` | 独立输出完整手册；补全/手册可用quiet/verbose/no-color，内容不变 |
| `-h, --help` / `-V, --version` | 帮助 / 版本（`diffline 0.6.5`） |

本工具无修改系统状态的操作，故不提供 `--dry-run`。

### 2.2 参数与行为

#### `<left> <right>` — 待比较的两个文本输入

必须恰好两个参数。比较的是**解码后的行序列**（不含换行符），不是字节级 memcmp。

```bash
diffline samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
diffline --json samples/fixtures/tree/src/main.cpp samples/fixtures/tree/docs/README.md
diffline --ignore-space samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
diffline --ignore-case samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
diffline --collapse-space samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
diffline - samples/fixtures/tree/src/main.cpp
diffline samples/fixtures/tree/docs/README.md -
```

输入来源：

- 两个参数都必须显式给出。省略任一侧不会自动改读 stdin；不接受路径列表，也不把 stdin 读第二次
- 参数**精确等于** `-` 时，这一侧从 stdin 读取文本。重定向输入与文件共用分块 UTF-8 严格解码、BOM 处理和分行规则。最多一侧可以是 `-`。`left` / `right` 结果字段原样保留 `-`
- 两个参数都是 `-` → 退出码 **2**（`usage`）。必须在打开文件或读取 stdin **之前**返回；stdin 一直不关闭也不能等待
- `./-` 与其他含 `-` 的路径仍是实际文件，不表示 stdin。以 `-` 开头且不是单独 `-` 的参数视为未知 flag；真实文件名以 `-` 开头时请写 `./-file`
- 非 `-` 的参数必须是普通文件；Windows 上路径同时接受 `/` 与 `\`
- 缺少参数、多余参数 → 退出码 **2**
- 空路径字符串 → 退出码 **3**
- 当前平台拒绝的路径语法 → `error.code="invalid_path"`，退出码 **3**。包括非法字符，以及 Windows 上会落到设备或报路径语法错误的名字（如 `NUL`、`CON`、`NUL:`、`\\.\NUL`，以及含 `|`、`?`、`*` 的路径）。不打开这些路径，诊断不转发系统异常原文，也不把它们报成缺失（4）或权限不足（5）。本平台允许作为普通文件名创建的拼写（例如当前 Windows 上的 `nul.txt`）仍按普通文件处理：不存在是 **4**，读到内容再按行比较。Unix 上超长文件名或路径按不存在处理，退出码 **4**；Windows 上超长组件仍按本条拒绝
- 非 stdin 的参数在打开前确认是普通文件。Unix 用跟随链接的 `statx` / `stat`；Windows 用 `CreateFileW(FILE_READ_ATTRIBUTES)` 加 `GetFileType`，非磁盘类型拒绝。FIFO、字符设备（`/dev/null`）以及指向它们的路径都是 `not_a_file`，不打开、不阻塞。目录与重解析点（含指向普通文件或 FIFO 的符号链接）仍在探测前拒绝，不跟随读取目标。读取中的异常按原分类结构化返回，不泄漏未处理异常
- 两个参数都是普通文件时，左侧先完成解码与分行，再处理右侧。左侧解码失败就不再读取右侧，所以左侧非法 UTF-8 优先于右侧不存在、目录或非普通文件。左路径先失败时仍用原来的路径错误分类，不解码右侧
- 重定向和 Unix stdin 借用标准输入句柄读取严格 UTF-8，Windows 交互终端通过共享的 Unicode 读取器分块读入。非法 UTF-8 仍是 `invalid_encoding` / 退出码 **3**，来源名是 `-`。只有一侧是 `-` 时，先完整读取并解码另一侧普通文件，成功后才读取并解码 stdin；普通文件已经失败（含非法 UTF-8、不存在、目录、非普通文件）时不读 stdin

行规则（v0.4 定稿；缺省与 v0.3 / v0.2 / v0.1 相同）：

- 编码：输入按 **UTF-8** 处理；UTF-8 BOM 可接受并剥离后再比较
- 换行：识别 `LF` / `CRLF` / 单独 `CR`；行内容**不含**换行符。因此仅换行风格不同、行文本相同 → **视为相同**
- 空文件 → 0 行；末尾换行**不**额外产生空行（`a\n` 为 1 行）
- 无结尾换行的最后一行仍计入
- 行相等缺省使用 **Ordinal**（区分大小写；缺省**不**去掉首尾空白、**不**折叠行内空白）
- 读文件是 I/O，不得把文件系统当成纯函数

预处理顺序写死（各开关缺省关闭，未开启的步骤跳过）：

1. 切分行
2. 若 `--ignore-space`：每行 `Trim`
3. 若 `--collapse-space`：把行内连续空格/TAB 折成单个空格
4. 若 `--ignore-case`：Myers 行相等改 OrdinalIgnoreCase，否则 Ordinal

#### 2.2.1 `--ignore-space`（v0.2）

比较前对每一行去掉首尾空白，再做相等判断。

- 作用点：切分行之后、Myers 比较之前；**不**改变原文件行数，hunk 的 1-based 行号仍对应原文件行序
- 空白：Unicode 空白字符（.NET `string.Trim()` / `char.IsWhiteSpace`），包括空格、水平制表符、不间断空格等
- **单独使用时不**折叠行内空白：`foo  bar` 与 `foo bar` 仍不同
- 仅空白的行变成空行，与本来的空行相同
- 单独使用时仍区分大小写：` Foo ` 与 ` foo ` 在仅 `--ignore-space` 下仍不同
- 缺省关闭：不传该 flag 时 `"foo "` 与 `"foo"` 不同（v0.1 行为）
- 此 flag 是比较开关，**不**写入 JSON `result`（不新增字段）

#### 2.2.2 `--ignore-case`（v0.3）

行比较改用 **OrdinalIgnoreCase**。

- 作用点：切分行（以及可选的 `TrimEnds` / `CollapseSpace`）之后、Myers 比较之时；**不**改变原文件行数
- 缺省关闭：不传该 flag 时 `Hello` 与 `hello` 不同（v0.2 行为）
- 可与 `--ignore-space` 同用：先 Trim 再忽略大小写。因此 `" Foo "` 与 `" foo "` 在两 flag 同现时相同
- **单独使用时不**折叠行内空白，**不**做文化相关大小写（InvariantGlobalization 下的 OrdinalIgnoreCase）
- 此 flag 是比较开关，**不**写入 JSON `result`（不新增 `ignore_case` 字段）；人类轨也不单独展示该开关

#### 2.2.3 `--collapse-space`（v0.4）

比较前把每一行内的连续空白折成单个空格，再做相等判断。

- 作用点：切分行（以及可选的 `TrimEnds`）之后、Myers 比较之前；**不**改变原文件行数
- 空白：仅 ASCII 空格（`U+0020`）与水平制表符（`U+0009` / TAB）；连续一段折成**一个**空格。不删除、不折叠其他 Unicode 空白（如不间断空格）
- **不**去掉首尾空白：仅 `--collapse-space` 时 `" foo"` 与 `"foo"` 仍不同（首尾各一段空白会折成单个空格，但仍保留）；去首尾需另传 `--ignore-space`
- 因此 `foo  bar`（两个空格）与 `foo bar`（一个空格）在 `--collapse-space` 下相同；`foo\t\tbar` 与 `foo bar` 也相同
- 缺省关闭：不传该 flag 时 `foo  bar` 与 `foo bar` 不同（v0.3 行为）
- 可与 `--ignore-space` / `--ignore-case` 同用，顺序见上文：先 Trim，再折叠，再忽略大小写
- 此 flag 是比较开关，**不**写入 JSON `result`（不新增 `collapse_space` 字段）；人类轨也不单独展示该开关

差异块（hunk）规则：

- 用 Myers 最短编辑脚本把两份行序列对齐，再把连续的非相等编辑收成块
- **增块**：块内只有插入
- **删块**：块内只有删除
- **改块**：块内同时有删除与插入（相邻的删+增算一块改，不拆成一删一增）
- `added` / `deleted` / `changed` 计的是**块数**，不是行数
- **首处变更行号** `first_line`：第一块差异在左文件中的 1-based 行号；纯插入发生在文件开头时为 **1**；两文件相同时为 `null`

成功时人类轨（默认）输出摘要，字段来自同一 `DiffReport`：

```
identical  false
left       a.txt
right      b.txt
added      1
deleted    0
changed    2
first      4
```

两文件相同时 `identical` 为 `true`，省略 `first` 行（JSON 中 `first_line` 为 `null`）。

`-q` 时 stdout 仅：

```
1 0 2 4
```

四个整数为 `added deleted changed first`；相同时 `first` 输出 `0`。

`-v` 且非 `-q` 时，摘要前先输出每个 hunk 一行：`kind left=<n> right=<m>`（`kind` 为 `add` / `delete` / `change`）。`-q` 与 `-v` 同现时 `-q` 优先。

失败场景：

- 缺参数、多余位置参数、未知flag或非法选项附加值 → 退出码 **2**。比较入口指定`--json`时输出完整usage错误；人类错误写stderr并给恢复建议。文档生成组合错误仍独立写stderr/2
- 两个参数都是精确的 `-` → 退出码 **2**（`error.code="usage"`）。在打开文件或读取 stdin 之前返回；stdin 不关闭也不等待。此时已进入命令动作，`--json` 给出 envelope
- 空路径、当前平台拒绝的路径语法 → `error.code="invalid_path"`，退出码 **3**。Unix 上超长文件名或路径按不存在处理，退出码 **4**
- 路径存在但不是普通文件（目录、重解析点、FIFO、字符设备等）→ `error.code="not_a_file"`，退出码 **3**。在打开前判定，FIFO 不会阻塞
- 非法 UTF-8 → `error.code="invalid_encoding"`，退出码 **3**。两个普通文件先解码左侧：左侧非法时不再读取右侧。与 stdin 组合时，普通文件非法 UTF-8 在读取 stdin 之前返回，stdin 不关闭也不等待
- 路径不存在 → `error.code="not_found"`，退出码 **4**。Unix 上超长文件名或超过 PATH_MAX 的路径同样是 **4**，消息为 `path does not exist: '<path>'`
- 无权读取 → `error.code="permission_denied"`，退出码 **5**

比较完成且两文件相同 → 退出码 **0**；比较完成且有差异 → 退出码 **1**（`error.code="different"`，`result` 仍给出摘要）。

### 2.3 stdin

v0.5 的 `-` **只**表示这一侧的文本内容，不是路径列表，也不是批处理。不提供省略参数自动读 stdin，不提供 `--read0`，不能两侧同时消费 stdin。从 stdin 读路径对或路径列表仍见 §6。

### 2.4 示例即契约

当前以下八条写入`--help`，由本工具task_acceptance.py在实际AOT逐条执行；原七条samples路径业务回归继续保留在C#及原AOT脚本。

```bash
diffline before.txt before.txt
diffline --json before.txt after.txt
diffline --ignore-space --collapse-space --ignore-case before.txt normalized.txt
diffline - after.txt
diffline before.txt -
diffline -v before.txt after.txt
diffline --completion bash > diffline-completion.bash
diffline --man > diffline.1
```


## 3. 退出码表

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 两文件行序列相同（含 `--ignore-space` 去首尾空白后相同，或 `--ignore-case` 忽略大小写后相同，或 `--collapse-space` 折叠行内空白后相同） |
| 1 | 一般性失败 / 结果为否 | 两文件有差异、工作区或输入与结果预算不足、用户取消或标准流失败 |
| 2 | 用法错误 | 未知 flag、缺少或多余路径参数、两个参数都是 `-` |
| 3 | 输入无效 | 空路径、当前平台拒绝的路径语法、非普通文件、非法 UTF-8（文件或 stdin） |
| 4 | 资源不存在 | 左或右路径不存在。Unix 上超长文件名或路径同样记为不存在 |
| 5 | 权限不足 | 无权读取左或右文件 |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | 预留（v0.4 无超时控制，不会出现） |

v0.5.3 实际可能出现的退出码：0、1、2、3、4、5。资源不足/取消为一般性失败1，不增加自定义退出码。v0.5.1原有退出码也是0、1、2、3、4、5。与 v0.5.0 / v0.4.3 / v0.3 / v0.2 / v0.1 相同，无新增自定义码。错误优先级变化不新增退出码：左侧非法 UTF-8 配右侧缺失从 **4** 改回 **3**。

## 4. JSON 输出

### 4.1 Envelope

相同：

```json
{
  "tool": "diffline",
  "version": "0.6.5",
  "command": "diffline",
  "ok": true,
  "result": {
    "left": "a.txt",
    "right": "b.txt",
    "identical": true,
    "added": 0,
    "deleted": 0,
    "changed": 0,
    "first_line": null,
    "hunks": []
  },
  "error": null
}
```

有差异（`ok=false` 且 `result` 仍给出摘要；`error.code="different"`）：

```json
{
  "tool": "diffline",
  "version": "0.6.5",
  "command": "diffline",
  "ok": false,
  "result": {
    "left": "a.txt",
    "right": "b.txt",
    "identical": false,
    "added": 0,
    "deleted": 0,
    "changed": 1,
    "first_line": 4,
    "hunks": [
      {
        "kind": "change",
        "left_start": 4,
        "left_count": 1,
        "right_start": 4,
        "right_count": 1
      }
    ]
  },
  "error": {
    "code": "different",
    "message": "files differ"
  }
}
```

I/O / 用法类、尚未形成报告时：`ok=false`，`result` 为 `null`，`error` 非空。平坦设计下 `command` 恒为 `"diffline"`。`result` 字段集合与 v0.1 / v0.2 / v0.3 相同，**不**增加 `ignore_space` / `ignore_case` / `collapse_space`。

### 4.2 result schema

| 字段 | 可空性 | 说明 |
|------|--------|------|
| `left` | 否 | 左参数（调用方原样；stdin 时为 `-`） |
| `right` | 否 | 右参数（调用方原样；stdin 时为 `-`） |
| `identical` | 否 | 行序列是否相同（若传 `--ignore-space` / `--ignore-case` / `--collapse-space`，则是按对应规则比较后的结果） |
| `added` | 否 | 增块数 |
| `deleted` | 否 | 删块数 |
| `changed` | 否 | 改块数 |
| `first_line` | 相同时 `null` | 第一块差异的左文件 1-based 行号 |
| `hunks` | 否（可空数组） | 有序差异块；相同时为 `[]` |

`hunks[]`：`kind`（`add` / `delete` / `change`）、`left_start`、`left_count`、`right_start`、`right_count`（均不可空；纯插入时 `left_count=0`，纯删除时 `right_count=0`）。

人类轨与 `--json` 轨共用 `DiffReport`（conventions §3.1）。

### 4.3 错误码（error.code）

`different` · `resource_limit` · `cancelled` · `io_error` · `invalid_encoding` · `invalid_path` · `not_a_file` · `not_found` · `permission_denied` · `usage`

`different` 只在比较成功且有差异时与 `result` 一同出现。

## 5. 平台与编码规则

- 路径参数在 Windows 上同时接受 `/` 与 `\`；Linux/macOS 按 POSIX 路径
- 所有文本输入按 UTF-8 处理（conventions §4）；UTF-8 BOM 可接受
- stdout/stderr 固定无 BOM UTF-8；Windows 不切换控制台代码页，stdin 仍按原始字节读取
- 换行风格只影响切分：LF 与 CRLF 且行文本相同 → 视为相同（完整 unified diff / 换行报告是其他工具的领域）
- 行比较缺省使用 **Ordinal**；`--ignore-space` 只去首尾空白；`--collapse-space` 只把行内连续空格/TAB 折成单个空格；`--ignore-case` 改用 OrdinalIgnoreCase；三 flag 同用时先 Trim，再折叠，再忽略大小写
- 路径打开交给操作系统
- 读文件是 I/O，不得把文件系统当成纯函数

## 6. 非目标

- ❌ 不做完整 unified / context / side-by-side diff 正文（那是 git diff / diffutils 的领域）
- ❌ 不做三路合并、冲突标记、补丁生成或 `patch` 应用
- ❌ 不做 `--mode json` / `--mode properties`（会和 envelope 的 `--json` 搅在一起；结构化比较若做也只进后续小版本，且须另开命令面）
- ❌ 不做目录递归 diff、对目录树 walk
- ❌ 不做二进制 / 哈希比较（那是 hashx 的领域）
- ❌ 不做编码探测或转码（那是 encx）
- ❌ 不做行统计（那是 linex）
- ❌ 不做省略参数后自动读 stdin，不做从 stdin 读路径对或路径列表，不做两侧同时读 stdin
- ❌ 不做 git 仓库感知、rename 检测、word-diff
- ❌ 不做 man / completion 子命令（v0.5 仍不交付；本版只更新 `--help` 里的示例与参数说明）

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 解析 | 2.0.10 | ConsoleAppFramework | 与 pathx/linex 同一官方库；Microsoft Learn 确认 trim-friendly / AOT-capable | ✅ |
| System.Text.Json | envelope 源生成序列化 | 运行时自带（.NET 10） | Newtonsoft.Json | 禁反射序列化；`JsonSerializerContext` 源生成 | ✅ |

无第三方 diff 库（Myers 自实现）。测试依赖（xunit 等）不入发布物。v0.5 与 v0.5.1 都不新增依赖。

## 8. AOT 发布配置（C# 线）

csproj 采用 [conventions.md §9.2](../conventions.md) 标准模板（`PublishAot` + `InvariantGlobalization` + `StripSymbols`）。`InvariantGlobalization` 已在 `Directory.Build.props` 全局启用。AOT 不支持交叉编译，各 RID 在对应平台编译（CI 矩阵见 conventions §11）。

| RID | 产物命名 |
|-----|----------|
| `win-x64` | `diffline.exe` |
| `linux-x64` / `osx-arm64` | `diffline` |

体积与冷启动预算见 conventions §9.3。构建时从 `Diffline.csproj` 的 `<Version>` 生成版本常量，供 `JsonOut.ToolVersion` 引用。

## 9. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Diffline/` + `xutils-dotnet/tests/Diffline.Tests/`，挂入 `XUtils.slnx`
- 分层对齐 conventions §14：`Program.cs` 纯入口 + `Cli/` + `Cli/Commands/RootCommand.cs` + `Core/` + `Output/` + `Docs/`；目录不映射命名空间
- `CommandRuntime` 打开并核实句柄，`LineSplitter.Read` 分块读取、解码、分行和预处理，`LineDiffer.Compare` 只比较已规范化的行
- `--ignore-space` 在切分之后、Myers 之前调用 `TrimEnds`；缺省路径不得 trim
- `--collapse-space` 在可选 Trim 之后、Myers 之前调用 `CollapseSpace`；缺省路径不得折叠；只折叠空格与 TAB
- `--ignore-case` 把 Myers 行相等改为 `StringComparison.OrdinalIgnoreCase`；缺省仍为 Ordinal；三 flag 同用时先 Trim，再折叠，再忽略大小写
- 单侧行序列为空时直接给出唯一增块或删块，不分配 Myers 的整幅 V 快照。v0.5.3 两侧非空时使用相同 Myers 与 tie-break 的检查点重放，算法工作区和取消见 §11
- JSON `hunks[].kind` 与人类轨 `-v` 使用同一组小写词：`add` / `delete` / `change`
- 命令级 golden：人类轨与 `--json` 轨双覆盖；当前 `--help` 八条示例均由 `task_acceptance.py` 对实际 AOT 执行，原七条业务流程由原 AOT 驱动继续回归（§2.4）
- `scripts/tests/diffline-aot.Tests.ps1` 显式指定可执行产物，以原始 stdin 字节、持续打开 stdin、完整 schema 与七条原样相对路径示例覆盖契约；原始双流和真实退出码逐条保全
- `WindowsUtf8OutputTests.cs` 调用 `scripts/tests/diffline-utf8.Tests.ps1`，在独立 CP936 控制台验证 Unicode JSON、人类摘要、错误、帮助与 stdin，缺少 pwsh 在 Windows 不算跳过
- 必测：左右仅首尾空白不同时缺省退出 1、`--ignore-space` 退出 0；`--ignore-space` 单独使用仍不折叠行内空白、仍区分大小写
- 必测：左右仅大小写不同时缺省退出 1、`--ignore-case` 退出 0；两 flag 同用时 `" Foo "` 与 `" foo "` 退出 0；JSON 不出现 `ignore_case`
- 必测：`foo  bar` 与 `foo bar` 缺省退出 1、`--collapse-space` 退出 0；TAB 混合同样折叠；仅折叠不 trim；三开关同用时先 Trim 再折叠再忽略大小写；JSON 不出现 `collapse_space`
- 必测跨平台用例：CRLF 与 LF 且行文本相同 → 退出码 0；UTF-8 中文行 Ordinal 比较；Windows 路径 `/` 与 `\`；末尾换行不产生额外空行；插入一行只计 1 个增块而不是整文件改块
- 必测 Unix：300 字符的缺失文件名，以及总长超过 PATH_MAX 的缺失路径，都是退出码 4（`not_found`）。Windows 上超长组件仍是退出码 3
- 前置路径和类型检查后，业务文本以 NOFOLLOW/OPEN_REPARSE_POINT 打开并核定同一句柄为普通磁盘文件，之后读取；目录、重解析点仍拒绝。Windows `NUL`/`CON` 等保留设备名仍是 `invalid_path`
- 精确 `-` 不走路径探测；Windows 真 CONIN 使用 Unicode 投影，重定向和 Unix stdin 借用实际句柄读取严格原始字节。两个 `-` 在探测和读取之前抛 `usage`。两个普通文件先完整解码左侧，再处理右侧。只有一侧是 `-` 时，先完整读取并解码另一侧普通文件，成功后才读取并解码 stdin。真正不可读句柄映射为 `io_error`/1，不泄漏未处理异常；启动前 fd0 历史不由当前句柄推断
- `./-` 按普通文件读取。名为 `-` 的文件要用 `./-` 访问；参数 `-` 不会打开当前目录里的这个文件
- 必测 Linux：FIFO 在左右两个参数位、`/dev/null`、指向 FIFO 的符号链接都是退出码 3（`not_a_file`），`--json` 的 `error.code` 正确。FIFO 用例有超时保护，夹具在临时目录里由测试自己 `mkfifo` 并清理。超时只终止测试自己启动的子进程
- 必测 stdin：左右各一侧；空输入；UTF-8 BOM；非法 UTF-8；CR / LF / CRLF；无末尾换行；`--ignore-space` / `--ignore-case` / `--collapse-space`；人类轨与 `--json` 的 `left`/`right` 保留 `-`；两个 `-` 在 stdin 保持打开时迅速退出 2；`./-` 仍比较该文件且不消费用于制造差异的 stdin 字节
- 必测解码顺序：左文件仅含非法 UTF-8、右文件不存在时，真实子进程退出码 3（`invalid_encoding`），不是 4。左右两种 stdin 位置在 stdin 保持打开时，坏 UTF-8 普通文件已经返回 3，且 `--json` envelope 完整。文件不存在、目录、非普通文件仍在读取 stdin 之前按原分类失败。左路径缺失配右侧坏 UTF-8 仍是 4
- 交叉点（最小）：`scripts/smoke/cases/diffline.ps1` 核对 `--version` 和 JSON 中的版本 `0.6.5`，保留原始字节一侧 stdin 与双 `-`、坏左文件配缺失右文件、stdin 仍打开时的坏普通文件。本轮严格指定 AOT 验收使用可审计私有副本，不引入其他工具的脚本改动。`XUtils.slnx` 已包含 Diffline。旧版 `release-dotnet.yml` 已移除。本工具通过平坦选项生成 completion/man，不新造子命令；不改其他工具行为、样本生成器或全局规范

## 10. v0.5.2 范围冻结

v0.5.0 已交付一侧 stdin，v0.5.1 已修复按侧解码顺序。本版只固定 stdout/stderr 的无 BOM UTF-8 writer，不改变控制台代码页、stdin、比较算法、预处理、JSON schema、路径错误分类或退出码。完整 diff 正文、目录递归、`--mode json/properties`、路径列表批处理、man / completion 子命令不得以“顺便”名义进入本版。

## 11. v0.5.3 资源修复范围（F04）

保留原 Myers forward、删除优先 tie-break、最短编辑脚本及连续编辑收块规则，不用近似差异或输入大小拒绝替代优化。先以较短侧的Ordinal/OrdinalIgnoreCase HashSet判断是否无共同规范化行，无交集时直接形成唯一整段改块；索引按64×较短侧行数+256字节保守纳入预算，预算不足跳过索引而不拒绝。存在交集时采用按编辑距离区间二分的检查点重放回溯：首次搜索只保留一幅 V；回溯复用每层一幅 V，精确重放原前沿并按原规则反向取步。N 为两侧行数之和，D 为最短编辑距离，前沿活跃空间 O(N log(D+1))，不再 O(ND)；重算最坏时间 O(ND log(D+1))。这是保留已有 tie-break 的检查点方案，不冒称 Myers 原论文的线性空间 middle-snake 实现。

算法工作区预算为 64 MiB，计无交集索引的保守占用，或同时活跃的 int 前沿数组及最多 N 个编辑操作，输入文本/行、返回 hunks 和运行时开销另计，不代表进程总内存上限。首次前沿与脚本预算先检查；D 已知后按所需层数核算，未超预算才分配回溯层；相同/少差异输入不按最坏 D 预拒绝。超出预算返回退出 1、error.code=resource_limit、result=null，诊断含所需/预算字节及建议分段比较。它属于操作资源失败，不把内容判成非法输入；正常差异仍退出 1 且 result 非空、code=different。不新增 flag，不限制文件字节大小。

Ctrl+C 取消读取/比较：退出 1、error.code=cancelled、result=null；人读消息 stderr、JSON 完整 envelope。前沿每轮/每64条对角线、相等扫描每1024行检查 token；文件和 stdin 分块读取支持取消。测试可向纯核心注入 token 和更小工作区预算，不引入用户侧隐藏环境开关。

版本来源、帮助和 JSON 为0.5.3；完整既有契约、七帮助示例、双平台 Release 全 solution/AOT/原 smoke 必须通过。新增旧算法穷举/随机重复行差分、相同/少差异/高差异规模与分配预算、工作区边界、取消与较大高差异产物内存/耗时样本。引用：[Myers 原论文](https://neil.fraser.name/writing/diff/myers.pdf) 的最短路径/重算空间思想；[GNU diffutils 官方说明](https://www.gnu.org/s/diffutils/manual/html_node/Overview.html) 说明近似启发式可改变最短性，本版不用该取舍。无新依赖，维持 AOT 兼容。

### 11.1 真实验收与限制


真实Windows Ctrl+C曾暴露同步stdin管道不响应CancellationToken，原失败保留；用可取消等待修复后计算中和stdin保持打开均在2秒内返回完整cancelled envelope。同步stdin底层读取可能仍在后台等待，进程退出终止后台线程；仅取消本命令等待，不改变控制台代码页。

系统SDK10.0.402默认ILCompiler10.0.13触发NU1903（GHSA-p3jp-9v83-76w9），未关审计；正式产物复用官方SDK10.0.404/runtime10.0.15私有工具链，下载及SHA512证据由本批任务卡引用。MacOS本轮未实跑。



## 12. v0.6.0 日常任务、帮助与标准流完整包

两任务为明确给出左右文本、检查相同0/差异1，以及组合首尾空白/连续空格TAB/大小写预处理后比较并取得摘要。默认仍要求两个输入，最多一个精确-；./-为实际文件；不新增路径列表/批次/目录/完整diff。原Myers精确hunk、tie-break、64MiB活跃工作区、resource_limit与cancelled一般失败1、预处理顺序、严格UTF8/BOM/分行/原JSON模型和左/右解码优先级保持，Core/LineDiffer不重写。

新增独立平坦--completion <bash|zsh|pwsh>/--man，不抢名为completion/man的普通输入；组合路径/统计/--json/彼此时明确拒绝，帮助/版本正常短路。原物理--后的输入身份保留，包括@和减号路径，不按相同字符串集合猜归属；响应文件原有可用行为不凭依赖默认扩大宣传、不全面禁用。根帮助一句任务定位、单份短表、中文h/V和真实可运行例子；只简明说明0/1业务结果，通用错误码/字段/资源限制放完整man。三shell用成熟API，按两位置/单stdin/选项适用矩阵提出安全候选，不执行工具/候选或修改profile；实际原生shell消费验证。


实际普通文件类型探测与再次FileStream打开存在窗口，先在AOT普通文件/FIFO、socket、链接原子交换保留红，再用同句柄非阻塞/NOFOLLOW类型核定读取，保留前置Windows路径检查、原错误优先级、共享读锁和取消等待；不以静态FIFO拒绝代替竞态。没有目录扫描，不引入祖先遍历框架。本工具内使用成熟系统API，不依赖Linex未集成分支或造CoreSDK。



### 0.6 实物基线与首轮修复

已验收F04 AOT14404766e49960baeb301f55d61f93ae71739e4d的生产与当前主干同源。Windows97项真实屏幕/输入74通过23失败：20项CP936中文屏幕损坏；短/1534/1535汉字末😀的CP936真实CONIN EOF返回invalid_encoding/3，CP65001正常，取消和宿主保护正常。Windows真实只写stdin旧返回invalid_path/3；stdout断管旧仍0，stderr断管旧仍4，合法中文/坏UTF8正负控制正常。观察器v1对result=null提前停止的原记录保留，v2只纠正该错误分类，不改期望。

Linux左右两侧各普通文件/FIFO、socket、最终符号链接共六类原子切换均红：左FIFO首次/右FIFO第5次阻塞；左右socket误报permission_denied/5；左右链接分别第3次/首次读到合成不同目标并错误给出差异结果。仅本任务合成夹具，不读取真实用户文件，原红完整保留。修复在原前置路径/类型检查之后，用实际NOFOLLOW+NONBLOCK或Win OPEN_REPARSE_POINT打开并核定同一句柄，保留原FileShare.Read/Unix建议共享锁、取消和按侧解码。ENXIO明确非普通3，权限/缺失分类不放宽；不在此工具引入目录遍历框架。

标准输出接主干成熟终端scope，原输出包装移除，不切换宿主CP/模式；IO失败必须报告1。stdin借用同一实际句柄，不以ConsoleStream静默EOF掩盖不可读错误；新增error.code=io_error、result=null、退出1，机器/人类轨仍走同一异常模型，不把读取失败宣称路径语法错误。输出断管在Main最外层映射1并给简洁恢复，禁默认框架打印CLR栈。F04算法、64MiB工作区、resource_limit/cancelled与正常差异1均不改。Windows本工具原167项163通过4Linux-only skip，算法核心没有差异。


本包另实证SCL2.0.10的附加布尔值边界：`--json=wat right.txt`会把wat当左输入，若两个合成文件同文即返回0成功；公开ParseResult显示--json无值、wat绑定左位置。布尔flag本无任意字符串文件取值，这不是受支持的新输入格式。补一层基于真实Option<bool>名称/别名的附加值核验，仅允许true/false；保留SCL实际响应文件代理，不自己重读/分词，不改原有效独立true/false消费。物理--后的同名文件仍逐字保留；若原意是比较wat文件，用`--json wat right.txt`。已有响应文件合法调用和嵌套默认读取策略不变，错误用法在比较输入文件读取前返回usage/2。补全按实际布尔值绑定跳过独立true/false，不能误占左右文件位置；特殊同名文件可写./或--。



Zsh观察器一版在ZLE捕获函数中调用外部base64，触发异步重绘插入输出，19项误报保留；改为原生printf NUL参数转储，私有PTY仅关闭输出OPOST以防换行路径被改写，宿主终端不变。相同AOT绿证明是观察器问题，非产品引用缺陷；不执行候选。Bash观察器对引用值base64编码，PowerShell用公开Parser，避免分行或手工去引号误判。三shell的两个输入槽位、独立true/false绑定、预处理可组合、文档独立、同名普通路径和特殊字符均实际消费。


同根因再以原F04 AOT实证无值`--verbose=wat right.txt`及`-v=wat right.txt`也会读取wat并0成功；这两种附加用法并非已声明的verbose等级。护栏据真实Option元数据对无值选项拒绝附加取值，同时保留`-vv wat right.txt`和`--`后同名字面文件。原original-attached-option-baseline.json完整保留；不是仅修一个flag或按相同字符串集合猜位置。


同根因覆盖短选项bundling：原F04 `-vv=wat`、`-vq=wat`、`-qwat`、`-vwat`配right.txt也全部错误读取wat并0成功，original-bundled-option-baseline.json保留。适配层用同一SCL公开ParseResult核对单个选项是否把附加内容下沉位置，不手写短选项分词；纯元数据探测明确关闭响应文件替换，不能额外读取配置。合法`-qfalse`、`-vq=false`、`-vqfalse`及`-vv`继续回归，物理--后的字面名称不做此核验。此后应重建并绑定新产物；e177全.NET/原AOT/资源/取消绿保留按影响范围复验，不能冒称新SHA运行旧产物。


### 2026-11-25 返修范围与恢复入口

冻结0.6 AOT已复现人类入口首个 `diffline` 被当根标识吞掉；`diffline.exe`、左右互换与 JSON 是正控制，不能用同内容夹具掩盖身份错误。Main 和纯元数据 probe 统一显式根标识，原物理 `--` 字面参数、短选项及布尔附加值护栏不删除。单测根名来自当前宿主；实际 AOT 独立驱动 `argument_acceptance.py` 使用固定工具名及不同内容，两种入口分别验收。

原响应文件直接递归替换存在自环/互环崩溃或超时、目录异常返回一般失败，以及 Linux FIFO 阻塞。只修已证实边界：用 SCL 官方逐行分词保持引号、整行注释、BOM与 cwd 相对嵌套语义；每个规范化路径单次读取、显式活动栈拒绝循环；普通文件同句柄非阻塞核定，合法响应文件链接继续可用。业务文本仍拒绝最终链接，响应读取失败统一解析用法错误2，不更改设备 stdin 范围。共享读取/取消与 F04 核心算法不改变，新增缓存回读、循环、目录和实际特殊节点回归。
