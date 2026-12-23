# sizex — 目录/文件体积统计器

> 状态：v0.9.4 分批读取目录 · 技术栈：Go · 版本目标：0.9.4

[日常用法与示例](../user/tools/sizex.md) · [源码版本核对](../workflow/version-index.md)

## v0.9.4 分批读取目录

用 `sizex demo` 查看目录总量。默认统计逻辑字节，同一普通文件的两个硬链接各计一次。对照 GNU du 8.32，`du demo` 默认按分配块计量并去重，`du -alb demo` 可逐项查看逻辑长度并重复计算硬链接。两者不应直接比较目录总数，Sizex 不累加目录自身字节，缺失的顶层路径返回 4，du 返回 1。保留 Sizex 既有命令、错误码、输出与排序规则。

Go 的 [os.ReadDir](https://pkg.go.dev/os#ReadDir) 先收齐整层再按名称排序。[File.ReadDir](https://pkg.go.dev/os#File.ReadDir) 按目录原序分批返回，不保证相邻批次之间有序。每次最多读 256 项，在 64 位平台上单批接口切片的有效元素合计最多 4 KiB，不含名称、系统缓冲和元数据。普通文件直接累加，只将需递归的目录、逐项错误与需要裁定归属的多硬链接按原始名称排序。目录读完并关闭后才使用其汇总。顶层读取出错整批失败，深层读取出错保留目录计数、丢弃该目录未确认的结果并报告一次错误。扫描期间没有文件系统快照，新增、删除、替换的条目可能计入、遗漏或报告访问错误。清单中断在读取和合并期间检查，正在执行的系统调用仍可能延迟响应。

验收使用空目录、深链、并发名额用尽、5 万同级文件、多目录小文件、跨目录硬链接、排除与设备边界、合并顺序、权限不足、分批读取中途失败和中断。比较 `--jobs 1`、`--jobs 4` 的逐级小计、两种字节、错误、文件榜单与进度终值。相同夹具对照至少三次累计分配或峰值工作集，单列两种指标及耗时。可在 `xutils-go` 运行 `go test ./internal/core -run '^$' -bench '^BenchmarkStatPathWide$' -benchtime=1x -benchmem -count=3`，每轮统计 5 万个 1 字节文件，夹具创建不计入遍历时间。

## v0.9.3 按需占用并行名额

同一个目录分别用 `sizex --jobs 1 --json demo` 和 `sizex --jobs 4 --json demo` 统计，目录顺序、计数和体积保持一致。并行度是上限。遍历开始时不再逐一准备空闲名额。当前任务占一个名额，只有实际进入子目录时才尝试占用剩余名额，已满则在当前任务继续。沿用 Go 有缓冲通道的非阻塞发送与接收，不增加依赖。实际并发量仍取决于目录数量和给出的上限。

用小目录在独立进程内核对 1、4 和平台整数最大值，保留命令超时保护与逐字节 JSON 对照。原有硬链接归属、进度、目录访问上限和文件榜规则见 §5.11。

## v0.9.2 保留目录参数指向的对象

Unix 按文件系统顺序解析目录中的链接和其后的 `..`。例如 `link` 指向 `real/target` 时，扫描 `link/../data` 应检查 `real/data`。递归和展示路径均保留该参数，便于重新打开。Windows 维持既有平台规则。终点链接策略、排除模式、退出码与 JSON 结构不变。

串行与并行遍历共用子路径拼接规则。用同名子目录、体积不同的文件，验证位置参数、行清单、NUL 清单、排除、硬链接去重、子目录和最大文件榜。

## v0.9.1 完整预检和分块处理

保留命令、排序、统计含义与单份 [JSON Schema](../schemas/sizex-output.schema.json)。面向 `find demo -type f -print0 | sizex --read0 --json -` 这样的大清单，沿用 GNU du 的 NUL 清单形式，继续逐个报告重复路径并保留整批失败语义。只改变清单的存储与处理，目录递归仍由原遍历器负责。

1. 参数先校验，再按原协议读完清单。记录总量超过 1 MiB（含每条 4 字节长度）后在本次私有临时目录暂存，原始路径字节按长度回放，单条上限不变。扫描错误优先于空记录，空记录优先于文件系统检查。所有顶层路径按输入顺序预检完毕才进入统计，任何顶层致命错误整批失败，不写成功前缀。预检无法阻止外部并发修改。
2. 统计始终按输入顺序，单个顶层报告完成即按选定轨道编码。跨路径保持硬链接首次归属、累计进度、摘要、警告与深层部分失败语义。结果与警告先存储，单独记录逻辑体积与字节范围。无排序时顺序回放，`--sort` 按每 4096 项稳定排序索引，再按相同规则分轮归并，等大项保持输入序。小清单及小结果使用内存，超过预算使用临时磁盘。成功或部分失败仍只返回一份汇总，保留路径顺序、原字段和缩进，不使用 JSONL。
3. 清单与索引按块处理，结果暂存数据超过 4 MiB 转存到磁盘，额外开销包括有界读写缓冲、单条路径、单次顶层遍历及其报告、编码、可选全局硬链接表。暂存磁盘与清单和结果长度成正比，排序索引在归并时至多两份。私有暂存目录从自身遍历中排除，在成功、错误和可处理的中断后清理。中断在清单读入、目录读取、各顶层路径之间、归并或回放时处理，正在进行的系统调用或排序可能延迟响应。强制结束或断电可能残留文件。临时区不可用、存储故障或取消返回 1（`io_error`），发出结果前的致命错误保持 `result=null`。输出期间发生读写失败，已写字节不能撤回，调用方须丢弃不完整结果。无新增依赖。
4. 验收覆盖两种协议、临界字节、清单末尾错误、跨块顺序与稳定排序、摘要与硬链接、深层失败、临时区故障和清理、短写与取消、Unix 非 UTF-8 文件名、百万路径基准。基准用 `go test ./internal/cli -run '^$' -bench '^BenchmarkMillionPaths$' -benchtime=1x -benchmem` 在单次调用中重复统计同一真实文件 `ff` 100 万次，清单、结果和排序索引都超过内存暂存阈值。

## v0.9.0 管道、目录链接与静态补全

保留平坦命令、逻辑大小默认值、双轨模型和退出码。像 `du` 一样支持清单统计，在管道里先检查参数，再等待生产者。顶层链接即使带尾分隔符也按原有不跟随约定处理。

- 单独 `-` 时，负的 `--max-depth` 或 `--max-visited` 先返回 2（`usage_error`），`--jobs` 小于 1、空或语法错误的 `--exclude` 先返回 3（`invalid_input`）。以上情况与原有榜单预检一样，不读 stdin、不访问统计路径。清单内容错误仍按 §2.3 判定。
- stdout 使用既有 Go `cliio.ResultWriter`，普通结果、帮助、版本和补全遇到首个写错误或短写即停止向底层写入，stderr 报告一次输出错误，返回 1。写致命错误的 JSON 信封失败时也报告写错，保留原致命退出码。已输出的字节无法收回，不向损坏的流补写信封。
- 默认和 `--no-follow` 下，顶层末项若为 Unix 符号链接或 Windows 目录联接等名字代理，尾随一个或多个平台分隔符也只计链接自身，报告保留输入拼写。`-L` 沿用跟随语义。只在判断末项链接时忽略尾分隔符，保留根目录、卷根、普通文件和中间路径段的系统语义。不承诺路径隔离或抵抗并发替换。
- `sizex --completion bash`、`sizex --completion zsh`、`sizex --completion pwsh` 分别输出静态脚本（也接受等号形式）。仅独立使用，缺值、不支持的类型、重复、混用参数或路径均为 2。无需访问路径清单。保留 `--` 后的位置路径。候选来自实际可见选项，另含 `--top-by` 和 `--completion` 的分词枚举值。遇到独立的 `--` 后停止提示选项。脚本不会启动 sizex，不安装或修改配置，路径补全由各 Shell 自身提供。
- 验收覆盖精确 1 MiB 与超限、读错与首写错误、真实目录链接、帮助示例、三 Shell 加载与候选消费。Go 原生模糊目标只解析有界字节流，真实路径清单种子随普通测试执行，不将生成的路径交给文件系统。固定版本的完整双平台门禁见任务卡。

## v0.8.3 日常使用

根帮助首例为 `sizex .`。只读统计当前目录的逻辑大小。原有任务顺序和示例保持不变。未知选项、缺值和无效选项值在标准错误中用中文说明。保留原有机器错误消息、默认结果、退出码和参数语义。

## v0.8.2 依赖维护范围

沿用既有完整能力与 CLI、JSON 字段、退出码及默认行为。共享模块升级为 x/net v0.62.0、x/text v0.43.0、x/sys v0.49.0，本工具仅把实际链接的依赖计为运行依赖；双平台实际依赖与许可证随本次优化产物保存。版本变化用于区分新依赖构建，旧标签和旧实物保持。验收复用同源全模块门禁，并在本版本上重跑受影响包、帮助/版本、专属实物与 smoke。详情见依赖维护批卡。

本工具 Windows 实际链接 x/sys/windows v0.49.0；Linux 不链接这三项变化模块。共享模块图不等于产品运行依赖。
> 负责人：xutils-go 线 · 日期：2026-11-29
> sizex 是 Go 项目（`xutils-go/`）的首个工具，也是 Go 线的锚点样例：文件系统 I/O 与纯计算排序分离、测试稳定，用于首次落地并记录 Go 线与 C# 线的分层差异（§7.2）。
> 分期依据：v0.8.0 的大文件定位与占用排序已完整交付（原记录）。v0.8.1 仅完善根帮助的信息层次与代表任务验收：先查看目录大小，再找最大普通文件，需要时调整统计方式；所有已有能力、参数/别名/默认值、输出格式和退出码不变，版本升 patch。保持平坦 CLI，不新增子命令、help 专用 flag、扫描引擎、SDK 或模块依赖，不改其他工具。

### v0.8.1 帮助与任务入口设计

根帮助按“一句话定位 → 用法与缺省当前目录 → 常用任务示例 → 按用途分组选项 → 统计口径与参考 → 退出码”排列。开场不列 JSON schema、API 或高级限制；默认逻辑大小、Top-N 不受展示深度限制、占用与逻辑大小可能不同、硬链接缺省重复计数保留简明说明，精确规则见 §2.2、§4、§5.2/§5.4/§5.12。

六条根示例使用当前目录 `.`，无需安装仓库 samples：`sizex .`、`sizex --max-depth 1 --sort .`、`sizex --top-files 10 .`、`sizex --allocated --bytes .`、`sizex --exclude build .`、`sizex --top-files 5 --top-by allocated --json .`。例子各自说明查看目录、展开对比、找最大文件、查看占用、排除目录或机器消费。stdin/NUL、并行等全部选项仍可查，完整用户参考保留下文历史示例而不全部堆入根帮助。

选项分组复用实际 pflag 定义，不复制参数默认值或维护第二套解析器：查看目录大小（深度、目录排序、精确字节）；找最大文件（Top-N/排名指标）；需要时调整统计方式（占用及别名、去重、排除、设备、跟随/不跟随、护栏、jobs）；输入与输出（read0、JSON、quiet、verbose、颜色、进度）；帮助与版本。分组守护测试保证每个实际 flag 恰好展示一次并冻结默认值/短名。

代表任务在自建目录运行这六条真实 argv；统计任务断言汇总 bytes/files/dirs、精确字节与人类/JSON 同源、子目录排序；找文件任务断言具体普通文件路径和字节降序、深层文件不受默认展示深度限制、零字节与空目录边界。allocated 以同一真实文件系统返回字段验证人类值与排序，不写死跨平台相同占用。既有十三例测试及精确字节、多路径、stdin/NUL、exclude/depth/硬链接/jobs 回归全部保留。四项双平台必需门禁、实物帮助人工层次评审与本地收口见 §8.6。

## 1. 一句话定位

sizex 统计一个或多个路径占用的字节数，输出汇总并可在同一次统计中定位最占空间的普通文件，是 `du -sh` 的现代、干净、可管道版：默认非交互、stdout 只放结果数据、双轨同源；**只读，不修改任何系统状态**。

核心边界（防止功能膨胀）：

- 只做"体积统计、汇总与大文件定位"，不做交互式浏览（那是 ncdu/gdu 的领域，§6）。
- **缺省统计逻辑字节数**（apparent size，文件真实内容字节），与 v0.1/v0.2/v0.3 兼容；`--allocated`（canonical；`--disk-usage` 为长别名）切换人类轨为磁盘占用。JSON 轨始终同时给出 `bytes` 与 `allocated_bytes`（§5.2）。
- **缺省硬链接重复计数**（与 v0.3 兼容）；仅 `--dedupe-hardlinks` 时同一 inode 只计一次 apparent 与 allocated（§5.4）。
- 遍历出错时以退出码 + stderr 表达，绝不吞错、绝不用颜色传达唯一信息。文件系统与 stdin 都是 I/O，占用查询与路径读取不得当成纯函数。
- 单独一个 `-` 从 stdin 逐行读路径；`--read0` 仅在此时把记录终止符改为 NUL。与位置路径混用非法。不传 `-` 时行为与 v0.4 兼容，此时再传 `--read0` 为用法错误。
- **缺省 `--jobs 1` 串行遍历**（与 v0.5 兼容）；`--jobs n`（n≥1）只加快同一套累加，不改变结果口径（§5.11）。

## 2. 命令面

```
sizex [选项] [路径...]
```

入口形态论证（conventions §1.1）：sizex 只有一个核心动作——"统计路径体积"，没有相互独立的操作或工作流，故采用**平坦式**（无子命令），命令名即动词。`command` 字段恒等于工具名 `sizex`（对齐 timex 平坦式惯例，§4.1）。

路径参数语义：

- 省略路径（0 个）时，默认统计当前目录 `.`（**不**隐式读 stdin）。
- 可给定多个路径，逐个统计并各出一行结果（人类轨）/一个数组元素（JSON 轨）。
- 路径可为文件或目录：文件直接取其字节数，目录递归汇总其子树。
- **单独一个 `-`**（v0.5）：从 stdin 逐行读路径，合成一份结果，语义与「多个位置路径」相同（§2.3）。`-` 不得与其他位置路径同时出现。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| **v0.1（第一版）** | 多路径统计、人类可读/精确字节双格式、`--max-depth` 分层小计、`--sort` 降序、符号链接不跟随、JSON 机器轨 | 最小可用集 |
| **v0.2（已发布）** | `--exclude <glob>` 排除模式、`-x/--one-file-system` 跨设备边界、进度指示器（stderr TTY）、`--max-visited <N>` 下钻护栏 | 已实现、合入 master 并以 `sizex-v0.2.0` 打标签发布 |
| **v0.3（已发布）** | `--allocated` 磁盘占用（`--disk-usage` 长别名）；JSON `allocated_bytes`；缺省仍为 apparent size | 已实现、合入 master 并以 `sizex-v0.3.0` 打标签发布（本版不覆盖） |
| **v0.4（已发布）** | `--dedupe-hardlinks`：同一 `(dev,inode)` / Windows `(卷序列号, FileIndex)` 只计一次 apparent 与 allocated；JSON `hardlinks_deduped`；缺省仍各自累计 | 已实现、合入 master 并以 `sizex-v0.4.0` 打标签发布（本版不覆盖） |
| **v0.5（已发布）** | 单独 `-` 从 stdin 逐行读路径（UTF-8，空行跳过）；人类轨一份汇总、`--json` 单个 envelope 的 `paths[]`；与位置路径混用 → 2 | 已实现、合入 master 并以 `sizex-v0.5.0` 打标签发布（本版不覆盖） |
| v0.6（已发布） | `--jobs <n>` 并行遍历目录（n≥1，缺省 1）；结果与 `--jobs 1` 一致；硬链接去重跨 goroutine 加锁；非法 n → 3 | 已发布 `sizex-v0.6.0`（本版不覆盖） |
| v0.6.1（已发布） | 无新 flag。并行硬链接去重按串行 DFS 序归属；同一夹具 `--jobs 1` 与 `--jobs 4` 的汇总一致 | 已发布 `sizex-v0.6.1`（本版不覆盖） |
| **v0.7（已发布）** | `--read0`：单独 `-` 时 stdin 以 NUL 为记录终止符（切分对齐 pathx §2.6） | 只新增这一个 flag；无 `-` 时传入 → 退出码 2；附注标签 `sizex-v0.7.0` |
| **v0.8（已交付）** | 大文件定位与占用排序：`--top-files N` / `--top-by bytes\|allocated` | 已合入 master，附注标签 `sizex-v0.8.0`；同一次遍历、有界候选、确定性硬链接归属（§5.12） |
| **v0.8.1（已交付）** | 根帮助任务分层、用途分组选项、六条日常示例及强行为验收 | 只改帮助呈现与版本元信息，已有命令面、数据模型、输出格式和退出码不变 |
| **v0.9.1** | 路径清单、报告分块及编码说明 | 见文首设计 |
| v0.9.0 | 管道预检、准确的清单记录边界、输出失败、目录链接与静态补全 | 见文首设计 |

### 2.1 全局 flag（继承全局契约）

保留 flag 语义严格遵循 conventions §1.2，长 flag 一律 kebab-case，不改义。

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `SizeReport` struct（§7 双轨同源） |
| `-q, --quiet` | 只输出结果本身：人类轨仅保留顶层路径汇总行，抑制 `--max-depth` 子目录小计明细、文件榜单与 stderr 上的非错误提示（结果数据模型不变，JSON 轨不受影响）；**-q 与 -v 同现时 -q 优先**，抑制 -v 的非错误诊断摘要（遍历统计、跳过项 trace），stderr 只保留错误/致命信息 |
| `-v, --verbose` | 详细模式，向 **stderr** 输出遍历统计摘要（访问路径数/文件数/目录数/字节数/**耗时**）；**`--dedupe-hardlinks` 开启时摘要追加去重次数**；支持叠加 `-vv`，追加每个跳过项、符号链接处理决策与硬链接去重决策；**stdout 结果轨不受 verbose 影响**；与 `-q` 同现时本摘要被 -q 抑制（见上行） |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用（conventions §3.3） |
| `-h, --help` | 帮助，含 ≥2 条真实可运行示例（§2.4，示例即契约） |
| `-V, --version` | 版本，输出 `sizex 0.9.4`（格式 `<tool> <semver>`，conventions §1.2） |

**不提供 `--dry-run`**：sizex 是只读工具，无任何修改系统状态的操作（对齐 timex.md §2.1 末行裁决），故 `--dry-run` 无意义、不实现。

### 2.2 工具选项

| 选项 | 短 | 默认 | 说明 |
|------|----|------|------|
| `--max-depth <N>` | `-d` | `0` | `0` = 仅输出顶层总数（`du -sh` 姿势）；`>0` = 额外展开到第 N 层子目录并打小计。负值 → 用法错误（退出码 2） |
| `--sort` | `-s` | `false` | 开启时结果按 `bytes` **降序**排列（顶层多路径之间、以及同一父目录下的子目录小计各自降序）；关闭时按遍历/文件系统返回序 |
| `--bytes` | `-b` | `false` | 人类轨输出精确整数字节（如 `496`）而非人类可读单位（如 `496 B` / `1.2 KiB`）。**JSON 轨的 `bytes` 字段恒为精确整数，与本选项无关**（双轨同源，§4） |
| `--follow` | `-L` | `false` | 跟随符号链接（配 `--no-follow`；默认 `--no-follow`=不跟随）。需处理 Windows junction/reparse point 与 Unix symlink，并防死循环（§5.3） |
| `--exclude <glob>` | | `[]` | **v0.2 新增**。排除模式，可多次指定（StringArray）；对相对顶层路径做 `path.Match` glob 匹配（先把分隔符归一为 `/`，匹配路径任意层级），命中项不下钻不计数（§5.7） |
| `--one-file-system` | `-x` | `false` | **v0.2 新增**。遍历时不跨越文件系统边界；起始目录的 device ID 作为基准，子目录 device 不同时静默跳过（§5.8） |
| `--max-visited <N>` | | `0` | **v0.2 新增**。仅在 `-L` 模式下生效；限制**累计进入的唯一目录数（含顶层）**，`0` 表示无限制；超限跳过子树 + stderr 警告 + 计入 errors（§5.9） |
| `--no-progress` | | `false` | **v0.2 新增**。显式关闭进度指示器，即便 stderr 为 TTY 也不显示扫描进度（进度 opt-out，§5.10） |
| `--allocated` | | `false` | **v0.3 新增（canonical）**。人类轨按磁盘占用（allocated size）打印；JSON 轨不受本开关影响（始终同时输出 `bytes` 与 `allocated_bytes`，§4.2、§5.2）。`--disk-usage` 是本 flag 的长别名，两者同现等价于开启一次 |
| `--disk-usage` | | `false` | **v0.3 新增**。`--allocated` 的长别名（非 canonical）；帮助中列出以便 `du --disk-usage` 用户发现。不另设短 flag |
| `--dedupe-hardlinks` | | `false` | **v0.4 新增**。开启后，同一文件标识只把 apparent 与 allocated 计入一次（§5.4）；`files`/`dirs` 仍按目录项累计。不加本 flag 时与 v0.3 一样各自累计。无短 flag、无 `--no-dedupe-hardlinks` 成对开关 |
| `--jobs <n>` | | `1` | **v0.6 新增**。并行遍历时的最大工作 goroutine 数。`n≥1`；**缺省写死 1**（与 v0.5 串行字节级兼容，不是换算法）。无短 flag。`n < 1` → 退出码 **3**（§5.11） |
| `--read0` | | `false` | **v0.7 新增**。仅当位置参数恰为单独 `-` 时，把 stdin 记录终止符由换行改为 NUL（§2.3）。无短名。没有 `-` 时传入 → 退出码 **2**，不读 stdin、不遍历 |
| `--completion <shell>` | | 未启用 | 独立输出 Bash、Zsh 或 PowerShell 补全脚本，参数为 `bash`、`zsh` 或 `pwsh` |
| `--top-files <N>` | | 未启用 | **v0.8**。每个顶层返回最多 N 个实际计入的普通文件；N 为十进制整数 1..10000，范围外为 3，缺值或非整数为 2（§5.12） |
| `--top-by <bytes\|allocated>` | | `bytes` | **v0.8**。仅控制文件榜单排序；显式传入必须同时启用 `--top-files`（否则 2），未知值为 3；预检先于 stdin（§5.12） |

> **大小语义开关裁决（v0.3）**：canonical 长 flag 是 `--allocated`；`--disk-usage` 只是别名，不引入 `--apparent` 反向开关——缺省即为 apparent，与 v0.2 兼容。`--sort` 仍按 `bytes`（apparent）降序，双轨同源、不因 `--allocated` 改排序键。进度行与 `-v` 摘要仍报 apparent。
>
> **硬链接去重裁决（v0.4）**：缺省不去重（与 v0.3 及「硬链接重复计数」测试兼容）。`--dedupe-hardlinks` 是 opt-in；去重只作用于普通文件的 `bytes`/`allocated_bytes`，不改 `files` 计数。人类轨默认仍只打印总字节（去重后的合计），去重次数只出现在 JSON `hardlinks_deduped` 与 `-v` stderr 摘要。已见集合在一次调用内跨顶层路径共享（对齐 `du`）。
>
> **并行遍历裁决（v0.6）**：canonical 长 flag 是 `--jobs`，无短 flag、无 `--no-jobs`。缺省 **1**（串行，与 v0.5 兼容）。`n≥1` 的任意值都跑同一套累加；`--jobs 1` 与省略本 flag 等价。`--jobs 0` / 负值是「格式正确但内容无法处理」→ 退出码 **3**（不是用法错误 2：flag 合法且已解析出整数）。缺参数值或非整数仍由 pflag 报错 → 2。结果必须与串行一致：人类轨排序键仍是 `bytes`；顶层 `paths[]` 顺序（输入序 / `--sort` 降序）不变；`--json` 在同一棵树上 `--jobs 1` 与 `--jobs 4` 字节级或规范化后相等（`allocated_bytes` 仍按平台相关字段规范化）。`--dedupe-hardlinks` 已见表跨 goroutine **必须加锁**，禁止重复累计；计数（`bytes` / `allocated_bytes` / `hardlinks_deduped` / `files`）与 `--jobs 1` 一致。stdin `-` 仍先收齐全部路径再进入统计，不边读边扫。`--exclude` / `-x` / `--max-visited` / `--allocated` 语义不变。v0.6.1 兼容：命令面与 JSON 字段形状与 v0.6.0 相同，仅 envelope `version` 升为 `0.6.1`。并行硬链接的首次归属与 `--jobs 1` 的 ReadDir DFS 序一致，各级小计不随调度变化。
>
> **`--read0` 裁决（v0.7）**：仅长名，无短名，不采纳 `-z` / `--null`（与 pathx §2.6 命名裁决相同：读取侧 NUL，避免和「输入输出一起切换」的 GNU 习惯混在一起）。它只描述如何读 stdin，所以没有单独 `-` 时没有可生效的语义；静默忽略会掩盖管道接错。因此没有 `-`、或 `-` 与其他位置路径混用时传入 → 退出码 **2**，不读 stdin、不遍历。与 `--jobs` / `--exclude` / `-x` / `--allocated` / `--dedupe-hardlinks` / `--json` 正交：先按 NUL 收齐路径，再按既有规则统计。不改人类轨格式，不改 JSON 字段形状；envelope `version` 升为 `0.7.0`。

> **`--no-follow` 成对豁免说明**：conventions §1.2 不鼓励 `--xxx`/`--no-xxx` 成对设计（`--no-color` 除外），但 `-L/--follow` 配 `--no-follow` 是 sizex 的**显式豁免**（类比 `--no-color`）：du 生态用户依赖显式声明“不跟随”来覆盖配置文件或未来默认值变更；两者同现时 `--no-follow` 胜。契约体检勿将此成对 flag 判为违反。

人类可读单位规则（`--bytes` 未开启时，`-q`/`--json` 之外的默认人类轨）：

- 采用 1024 进制的二进制单位：`B`、`KiB`、`MiB`、`GiB`、`TiB`、`PiB`。
- `< 1024` 字节：整数 + 空格 + `B`，无小数，如 `0 B`、`512 B`、`1023 B`。
- `>= 1024` 字节：换算到合适单位，保留 **1 位小数**（四舍五入，round half away from zero），如 `1024` → `1.0 KiB`、`1536` → `1.5 KiB`。
- 进位边界：当某单位下的值四舍五入后达到 `1024.0` 时升入下一单位（如 `1023.96 KiB` → `1.0 MiB`）。
- 格式化边界必测：`0` / `1023` / `1024` / GiB 进位（§8.1）。

输出顺序裁决：

- 每个顶层路径的**汇总行始终为该路径的第一行**；`--max-depth>0` 时其后跟随展开的子目录小计行。
- `--sort` 开启时：顶层多路径之间按各自 `bytes` 降序；同一父目录下的子目录小计也按 `bytes` 降序。

### 2.3 stdin 批处理（v0.5 行协议；v0.7 `--read0`）

**触发**：位置参数**恰好**是单独一个 `-`（`sizex -`、`sizex --json -`、`sizex --bytes -`、`sizex --read0 -`）。缺省不传 `-` 时**不**读 stdin，与 v0.4 完全兼容（0 个路径仍默认 `.`）。

**读入契约**（stdin 是 I/O，不得当纯函数）：

- 可移植文本接口使用 UTF-8。清单按字节切分，不额外验证 UTF-8。Unix 将路径原字节交文件系统，人类轨路径保留原字节，Windows 由 Go 的系统路径转换规则决定。JSON 始终是有效 UTF-8，Go encoding/json 将无效 UTF-8 字节替换为 U+FFFD，不保证文件名可逆，两个不同字节串也可能显示相同。
- **行协议**（未传 `--read0`，v0.5，不变）：行尾接受 LF / CRLF（去掉可选的 `\r`）。一行一个路径；**空行跳过**（去掉行尾 `\r` 后长度为 0，或 `TrimSpace` 后为空）。首行若带 UTF-8 BOM（`U+FEFF`）则剥掉，不把 BOM 算进路径。
- **NUL 协议**（`--read0`，v0.7，切分对齐 pathx §2.6）：记录终止符是 NUL（`\0`），不是「分隔符再补一条空记录」。
  - `a\0b\0` → 记录 `a`、`b`（尾随 NUL 不产生空记录，对齐 `find -print0`）。
  - `a\0b`（末尾没有 NUL）→ 仍是记录 `a`、`b`（残片容错，与行协议末行无换行同义）。
  - `a\0\0b\0` → 记录 `a`、空记录、`b`。空记录**不跳过、不 trim**。
  - 仅 `\0` 或连续 NUL 是空记录，不是空流。0 字节空流才是 0 条记录。
  - 记录内的 `\n`、`\r` 和空格原样属于路径，不剥 CR、不 `TrimSpace`。NUL 协议不剥 BOM（二进制记录，字节原样）。
  - 空记录收齐后走本工具既有空路径：`invalid_input`，退出码 **3**，`result=null`，**不遍历**（含其余已收齐的非空记录）。sizex 一次调用只有一份汇总，不采用 pathx 的逐记录继续输出；切分规则与 pathx 相同，失败口径沿用 sizex 的顶层 fail-fast。
- 单条路径允许恰好 1 MiB（1,048,576 字节）。LF、CRLF、NUL 终止符和行协议首行 BOM 不计入，末条无终止符也接受。上限检查先于跳过空白行。单条路径超过上限，或读 stdin 失败 → 顶层致命：`io_error`，退出码 **1**，`result=null`。行协议与 NUL 协议相同。

**输出契约（写死，与现有多路径相同）**：

- **一次调用合成一份结果**，不要每行一个进程、不要 JSONL。先收齐全部记录，再进入统计。
- 人类轨：每个输入路径一行 `<size><TAB><path>`（与 `sizex a b` 相同）；`--max-depth` / `--sort` / `-q` 语义不变。记录内含换行时人类轨的行边界会有歧义，属调用方自担；`--json` 字符串转义保持无歧义。
- `--json`：**单个 envelope**，`result.paths[]` 按输入顺序（`--sort` 时按 `bytes` 降序）对应各 stdin 路径，schema 与位置多路径完全相同。
- 空 stdin（行协议：0 字节或仅空行；NUL 协议：0 字节）→ `paths=[]`，人类轨无输出，退出码 **0**（不回退成 `.`：用户已显式要 stdin）。
- fail-fast / graceful-skip / `--dedupe-hardlinks` 已见表跨顶层共享：与位置多路径相同。`--jobs` / `--exclude` / `-x` / `--allocated` 在收齐之后的语义不变；`--read0 --jobs 4` 与 `--read0 --jobs 1` 在同一批路径上的结果一致。

**混用或 `--read0` 不适用 → 退出码 2**：

- `-` 与任何其他位置路径同时出现（`sizex - foo`、`sizex foo -`、`sizex - -`、`sizex --read0 - foo`）→ `usage_error`，未读 stdin、未遍历。
- 没有单独 `-` 时传入 `--read0`（`sizex --read0`、`sizex --read0 .`、`sizex --read0 foo`）→ `usage_error`，未读 stdin、未遍历。0 个路径仍不会改去读 stdin。
- 要统计名为 `-` 的文件请写 `./-`。

**非目标**：把 `-` 当普通文件名（无 `./` 前缀时）。并行遍历已由 `--jobs` 提供（§5.11）；stdin 路径列表本身仍串行收齐后再统计。

### 2.4 示例即契约（根帮助七例与完整用户参考）

根帮助新增 `sizex --completion bash`，由 `TestSizexCompletion` 验证。保留文首 v0.8.1 设计中的六条当前目录命令，`TestRootHelp_TaskExamples` 逐条在自建目录执行，精确核对汇总、目录排序、最大普通文件路径及双轨字段；零字节与空目录也参与断言。下文保留历版十三例作为完整用户参考，原行为测试继续覆盖，不再把十三例全部放入根帮助。

以下十三条示例真实可运行（路径使用仓库夹具 `samples/fixtures/tree`，由 `samples/generate.ps1` 幂等生成）。**契约是命令行、输出结构与退出码，而非具体字节数**——下列 `496`/`300`/`120`/`76 B`/`dirs:7`/`4096` 等数值均为**示意值**，实际大小随夹具占位文本内容、平台行尾（CRLF/LF）以及文件系统簇大小而变。**示例即契约的落实方式**：测试运行真实命令行于 `samples/fixtures/tree`，断言输出结构（列数、TAB 分隔、JSON 字段形状）与退出码，不写死精确字节（§8.5）。人类轨每行为 `<size><TAB><path>`，**分隔符是 TAB**（对齐 `du` 习惯、便于 `awk`/`cut` 消费，golden 测试已冻结 TAB）；下文示例中的列间隙均代表一个 TAB。JSON 轨实际输出为 2 空格缩进的多行文本（§4.1）。

示例 1 — 人类可读默认（`du -sh` 姿势）：

```bash
sizex samples/fixtures/tree
# → stdout（size 与路径之间为 TAB）:
# 496 B	samples/fixtures/tree
# → stderr: (空)
# → 退出码 0
```

示例 2 — 精确整数字节：

```bash
sizex --bytes samples/fixtures/tree
# → stdout:
# 496	samples/fixtures/tree
# → stderr: (空)
# → 退出码 0
```

示例 3 — 展开一层子目录并按体积降序：

```bash
sizex --max-depth 1 --sort samples/fixtures/tree
# → stdout（父汇总行在首，子目录小计按 bytes 降序；分隔符为 TAB）:
# 496 B	samples/fixtures/tree
# 300 B	samples/fixtures/tree/src
# 120 B	samples/fixtures/tree/docs
# 76 B	samples/fixtures/tree/build
# → stderr: (空)
# → 退出码 0
```

示例 4 — JSON 机器轨（完整 envelope 见 §4.1）：

```bash
sizex --json samples/fixtures/tree
# → stdout（单个 JSON 对象，非 ASCII 不转义）:
# {"tool":"sizex","version":"0.9.4","command":"sizex","ok":true,
#  "result":{"paths":[{"path":"samples/fixtures/tree","bytes":496,"allocated_bytes":4096,"human":"496 B",
#            "type":"dir","files":9,"dirs":7,"hardlinks_deduped":0,"children":[],"errors":[]}]},"error":null}
# → stderr: (空)
# → 退出码 0
```

深层子项无权限时的部分失败示意（非 `--help` 示例，仅说明退出码 1 的行为）：

```bash
sizex --max-depth 2 /some/root
# → stdout: 仍输出可统计部分的汇总与小计
# → stderr: sizex: 警告：跳过 '/some/root/locked'（权限不足）
# → 退出码 1（一般性失败/部分失败；JSON 轨把跳过项收进 result.paths[].errors）
```

示例 5 — 排除模式（v0.2 新增，`--help` 示例即契约）：

```bash
sizex --exclude "build" --exclude "*.tmp" samples/fixtures/tree
# → stdout（size 与路径之间为 TAB）:
# 420 B	samples/fixtures/tree
# → stderr: (空)
# → 退出码 0
# 说明：匹配“build”目录和所有 *.tmp 文件的相对路径，命中项不下钻不计数
```

示例 6 — 跨设备边界禁止（v0.2 新增，`--help` 示例即契约）：

```bash
sizex -x /
# → stdout:
# 12.3 GiB	/
# → stderr: (空)
# → 退出码 0
# 说明：仅统计根文件系统上的内容，跳过挂载在其他设备上的子目录（如 /proc、/mnt 等）
```

示例 7 — 磁盘占用（v0.3 新增，`--help` 示例即契约；canonical `--allocated`，`--disk-usage` 等价）：

```bash
sizex --allocated --bytes samples/fixtures/tree
# → stdout（size 与路径之间为 TAB；打印的是 allocated size 的精确整数，不是 apparent）：
# 4096	samples/fixtures/tree
# → stderr: (空)
# → 退出码 0
# 说明：缺省人类轨仍打印 apparent；加 --allocated 才打印簇占用。JSON 不传本 flag 也含 allocated_bytes。
```

示例 8 — 硬链接去重（v0.4 新增，`--help` 示例即契约；夹具 tree 通常无硬链接，命令仍可运行，结果与不加本 flag 相同）：

```bash
sizex --dedupe-hardlinks --bytes samples/fixtures/tree
# → stdout（size 与路径之间为 TAB；人类轨仍只打印总字节，不去重次数）：
# 496	samples/fixtures/tree
# → stderr: (空)
# → 退出码 0
# 说明：缺省不加本 flag 时硬链接各自累计（与 v0.3 兼容）。JSON 始终含 hardlinks_deduped（本夹具为 0）。
```

示例 9 — stdin 批处理（v0.5 新增，`--help` 示例即契约；合成一份结果，与多路径相同）：

```bash
echo samples/fixtures/tree | sizex -
# → stdout（size 与路径之间为 TAB；路径回显 stdin 该行原文）：
# 496 B	samples/fixtures/tree
# → stderr: (空)
# → 退出码 0
# 说明：单独一个 - 从 stdin 逐行读路径。--json 仍是单个 envelope，paths[] 对应各输入。
# 与位置路径混用（sizex - foo）→ 退出码 2。Windows 上 echo 为 cmd 内建，管道同样适用。
```

示例 10 — 并行遍历（v0.6 新增，`--help` 示例即契约；缺省 `--jobs 1` 与省略本 flag 等价）：

```bash
sizex --jobs 4 samples/fixtures/tree
# → stdout（size 与路径之间为 TAB；与 --jobs 1 / 省略 --jobs 的顶层汇总一致）：
# 496 B	samples/fixtures/tree
# → stderr: (空)
# → 退出码 0
# 说明：--jobs n（n≥1）只并发执行同一套累加。--json 时 --jobs 1 与 --jobs 4 在同一棵树上
# 字节级或规范化后相等。--jobs 0 或负值 → 退出码 3。
```

示例 11 — NUL 记录（v0.7 新增，`--help` 示例即契约；仅与单独 `-` 同用）：

```bash
printf 'samples/fixtures/tree\0' | sizex --read0 -
# → stdout（size 与路径之间为 TAB；路径是去掉终止 NUL 后的原文）：
# 496 B	samples/fixtures/tree
# → stderr: (空)
# → 退出码 0
# 说明：--read0 把记录终止符从换行改成 NUL。末尾有没有 NUL 都是这一条记录。
# 没有 - 时传 --read0（sizex --read0 samples/fixtures/tree）→ 退出码 2，不读 stdin、不遍历。
# Windows 上可用 PowerShell 把 UTF-8 字节（路径后接 0x00）写入该进程的标准输入。
```

示例 12 — 同一次统计定位逻辑大小最大的十个普通文件（v0.8）：

```bash
sizex --top-files 10 samples/fixtures/tree
# 先输出原汇总，再输出标记“排序指标：bytes” 的文件榜单；每行含 bytes、allocated_bytes、路径。
# 候选不足十个时全部列出；退出码 0。
```

示例 13 — 按磁盘占用定位五个文件并交给脚本处理（v0.8）：

```bash
sizex --top-files 5 --top-by allocated --json samples/fixtures/tree
# 单个 envelope；result.paths[0].top_files.rank_by 为 allocated，entries 按占用降序。
# 精确整数来自同一次遍历；退出码 0。
```

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填 sizex 的触发场景，不改写 0-5/124 的含义。

| 退出码 | 含义 | sizex 触发场景 |
|--------|------|----------------|
| 0 | 成功 | 所有顶层路径统计完成，遍历过程无任何跳过项 |
| 1 | 一般性失败 / 部分失败 | **深层**：子项无权限读取或遍历中出错 → 警告写 stderr、跳过该项、继续统计其余，JSON 轨把跳过项收进 `result.paths[].errors`（§4）。**顶层致命**：顶层 `-L` 自身成环（`symlink_loop`）、其它 I/O 错误如 EIO/ESTALE（`io_error`）→ `result=null`、`error` 指明原因，退出码同为 1（§4.3）。**v0.2 新增**：`--max-visited` 超限（`max_visited_exceeded`）计入 errors，退出码 1（部分失败） |
| 2 | 用法错误 | 未知 flag、非法 flag 组合、`--max-depth`/`--max-visited` 负值、`--max-depth` 缺参数值（pflag 解析报错）、**v0.5：`-` 与位置路径混用**、**v0.7：没有单独 `-` 时传入 `--read0`** 等（未执行任何遍历、未读 stdin）。**注**：`--sort` 后误接值不属此类，见下方裁决 |
| 3 | 输入无效 | 路径参数为空字符串 `""`、**v0.7：`--read0` 的空记录（连续 NUL）**、路径含非法字符、`--exclude` 模式为空或 glob 语法非法、**v0.6：`--jobs` 解析出的整数 `n < 1`** 等"格式正确但内容无法处理"的输入 |
| 4 | 资源不存在 | **顶层**指定路径不存在（`not_found`） |
| 5 | 权限不足 | **顶层**路径本身无权限访问（`permission_denied`） |
| 10-63 | 工具自定义 | 暂无自定义（占位保留，sizex v0.1 未占用任何自定义退出码） |
| 124 | 超时 | 预留（sizex 无长耗时/可超时操作，不实现超时控制，此码 v0.1 不会出现） |

v0.1 实际可能出现的退出码：**0、1、2、3、4、5**（退出码 1 含两类来源：深层部分失败 `partial_failure`，以及顶层致命 `symlink_loop`/`io_error`；10-63 自定义段与 124 超时 v0.1 不会出现）。v0.5 把「读 stdin 失败 / 单行过长」归入顶层 `io_error`（退出码 1）；混用 `-` 归入退出码 2。v0.6 把 `--jobs n` 且 `n < 1` 归入退出码 3（`invalid_input`）；`--jobs` 缺值或非整数仍为 pflag 用法错误 2。v0.7 不新增退出码：没有 `-` 的 `--read0` 归入退出码 2（`usage_error`）；NUL 空记录归入退出码 3（`invalid_input`，与空路径相同）；单条 NUL 记录过长或读失败仍是退出码 1（`io_error`）。

v0.2 新增退出码触发场景：`--max-visited` 超限时产生 `max_visited_exceeded` 错误码计入 `errors[]`，退出码 1（部分失败）。`--exclude` 空模式或 glob 语法非法 → 退出码 3（输入无效，遍历未执行）。命中排除与 `-x` 跨设备跳过本身不产生新退出码（过滤，不是错误）。

> **`--sort` 后误接值不是用法错误（裁决）**：`--sort`/`-s` 是 POSIX 布尔 flag（pflag `BoolVarP`），其后紧邻的 token 不被当作选项值，而是位置参数（路径）。故 `sizex --sort foo` 等价于 `sizex --sort -- foo`：开启降序并统计路径 `foo`；若 `foo` 不存在则按顶层资源不存在 → 退出码 4，而非 2。这与 `--max-depth`（需选项值，缺值时 pflag 报错 → 2）不同。

报错策略裁决（顶层 vs 深层，务必区分）：

- **顶层路径**采用 **fail-fast**：遍历开始前先校验所有顶层路径的存在性与可访问性；任一校验失败立即终止，`result=null`，`error` 指明失败路径，退出码取对应码（不存在→4，无权限→5，顶层 `-L` 自身成环 `symlink_loop`→1，其它 I/O 错误 `io_error`→1；多个失败取最先遇到者）。全部顶层路径校验通过后才进入遍历阶段。**v0.5**：stdin 读出的每一行都是顶层路径，同一套 fail-fast。
- **深层子项**采用 **graceful-skip**：遍历阶段遇到无权限/出错的子项时，警告写 stderr、跳过该项、继续统计其余可访问部分，最终以退出码 1 结束；`result` 保留（非 null），跳过项收进对应顶层路径的 `errors` 数组。
- **深层错误统一上浮**：遍历中收集的跳过项一律汇入**顶层**路径报告的 `paths[].errors`（扁平列表），子节点（`children[]`）自身的 `errors` 去重后清空为 `[]`，避免同一跳过项在父子重复出现；由此即便 `--max-depth=0`（子节点不进 `children`）深层错误也不丢失。
- flag 解析/输入校验错误（退出码 2/3）发生在最前，`result=null`。

v0.8 新增参数不引入新退出码：`--top-files` 缺值或不是十进制整数 → **2 / usage_error**；整数超出 `1..10000`（含整数解析溢出）→ **3 / invalid_input**。显式 `--top-by` 没有 `--top-files` → **2 / usage_error**；启用榜单时未知排序值 → **3 / invalid_input**。新选项全部在读取 stdin、校验路径与遍历前完成检查；失败时 `result=null`。空目录、无普通文件和空 stdin 仍成功退出 0。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。sizex 是平坦式工具，`command` 恒等于工具名 `sizex`（对齐 timex 惯例）。

成功示例（对应 §2.4 示例 4）：

```json
{
  "tool": "sizex",
  "version": "0.9.4",
  "command": "sizex",
  "ok": true,
  "result": {
    "paths": [
      {
        "path": "samples/fixtures/tree",
        "bytes": 496,
        "allocated_bytes": 4096,
        "human": "496 B",
        "type": "dir",
        "files": 9,
        "dirs": 7,
        "hardlinks_deduped": 0,
        "children": [],
        "errors": []
      }
    ]
  },
  "error": null
}
```

> 上例 `bytes`/`human`/`files`/`dirs`（`496`/`9`/`7`）均为**示意值**：实际大小随夹具内容与平台行尾（CRLF/LF）而变；`allocated_bytes` 随文件系统簇大小而变。测试断言结构与退出码而非精确字节（§2.4、§8.5）。JSON 比对须把 `allocated_bytes` 当作平台相关字段（规范化后再对 golden）。

`--max-depth>0` 时，`children` 数组递归填充子目录小计对象（与顶层 path 元素的旧字段同 schema，始终省略 `top_files`，见 §4.2）；`--sort` 开启时 `paths` 与各层 `children` 均按 `bytes` 降序。

出错示例一 —— 顶层路径不存在（退出码 4，`result=null`，操作未执行）：

```json
{
  "tool": "sizex",
  "version": "0.9.4",
  "command": "sizex",
  "ok": false,
  "result": null,
  "error": { "code": "not_found", "message": "路径不存在：does-not-exist" }
}
```

出错示例二 —— 深层子项部分失败（退出码 1，`result` 保留，跳过项入 `errors`）：

```json
{
  "tool": "sizex",
  "version": "0.9.4",
  "command": "sizex",
  "ok": false,
  "result": {
    "paths": [
      {
        "path": "/some/root",
        "bytes": 4096,
        "allocated_bytes": 8192,
        "human": "4.0 KiB",
        "type": "dir",
        "files": 12,
        "dirs": 3,
        "hardlinks_deduped": 0,
        "children": [],
        "errors": [
          { "path": "/some/root/locked", "code": "permission_denied", "message": "权限不足" }
        ]
      }
    ]
  },
  "error": { "code": "partial_failure", "message": "存在被跳过的子项，结果为部分统计" }
}
```

出错示例三 —— 顶层路径无权限（退出码 5）/ 用法错误（退出码 2）/ 输入无效（退出码 3），形状同示例一，仅 `error.code` 分别为 `permission_denied` / `usage_error` / `invalid_input`，`result` 均为 `null`。

> **定稿决策（envelope 顶层字段名与形状）**：草案曾把顶层结果写作复数数组 `"results": [...]`。定稿调整为 **单数 `result`，且 `result` 是一个对象**，形如 `{ "paths": [ <每个路径的结果对象>... ] }`。理由：
> 1. **对齐 conventions §3.2 与现网实现**——conventions §3.2 的 envelope 模板、以及 pathx / whichx / timex 三个已落地工具，顶层字段名一律是单数 `result`；sizex 不能自造复数 `results` 破坏跨工具一致性（AGENTS 铁律"双轨输出同源"与"规范唯一事实源"）。
> 2. **保留 `result` 为对象而非裸数组**，是为了给多路径统计留出可扩展的顶层元信息位（未来可加 `total_bytes`、`elapsed_ms` 等而不破坏 schema），同时与 pathx/whichx"`result` 是对象"的形状一致。
> 3. 每个路径的结果对象放进 `result.paths` 数组，多路径天然表达为多元素，单路径也是长度 1 的数组，脚本消费口径统一。
>
> 参照 whichx.md §4.1 的"定稿决策"注释写法：conventions §3.2 只约定 `ok`/`error` 的形状，未强制 `result` 为 `null` 或数组；因此部分失败（退出码 1）时 `result` 保留填充、`error` 同时表达"结果为否"，供脚本统一从 `result` 读取数据、从 `ok`/`error` 判定成败。

### 4.2 result schema

`result` 对象：

| 字段 | 类型 | 说明 |
|------|------|------|
| `paths` | array | 每个顶层路径一个元素，元素 schema 见下表；`--sort` 时按 `bytes` 降序 |

`paths[]` 元素（旧字段同时递归用于 `children[]`；`top_files` 仅出现在启用时的顶层）：

| 字段 | 类型 | 可空/默认 | 说明 |
|------|------|-----------|------|
| `path` | string | 非空 | 该结果对象对应的路径（原样回显输入或展开出的子目录路径） |
| `bytes` | integer(int64) | 非空 | **精确逻辑字节数**（apparent size，§5.2）；JSON 轨恒为整数，不受 `--bytes` / `--allocated` 影响 |
| `allocated_bytes` | integer(int64) | 非空 | **v0.3 新增**。磁盘占用（allocated size，§5.2）；JSON 轨**始终**输出，不因是否传 `--allocated` 而省略。取值随文件系统簇大小/压缩/稀疏而变，测试不断言跨平台精确值 |
| `human` | string | 非空 | 人类可读形式（§2.2 单位规则），**始终按 `bytes`（apparent）格式化**，与缺省人类轨同源；`--allocated` 只改人类轨打印值，不改本字段 |
| `type` | string | 非空 | `"file"` / `"dir"` / `"symlink"`（`--follow` 未开启且顶层路径本身是链接时） |
| `files` | integer | 非空 | 子树内文件数（`type=file` 时为 1）；硬链接去重**不**减少本计数 |
| `dirs` | integer | 非空 | 子树内目录数（`type=dir` 时含自身；`type=file` 时为 0） |
| `hardlinks_deduped` | integer(int64) | 非空，默认 `0` | **v0.4 新增**。本节点子树内因 `--dedupe-hardlinks` 而未计入体积的额外硬链接次数（第一次见到该 inode 计 0，其后每个同 inode 名字 +1）。JSON 轨**始终**输出；未传该 flag 时恒为 `0`。不因去重失败/无法取标识而改变退出码 |
| `children` | array | 默认 `[]` | `--max-depth>0` 时递归填充子目录小计对象（同本表 schema）；`--max-depth=0` 时为 `[]` |
| `errors` | array | 默认 `[]` | 遍历中跳过的子项 `{ path, code, message }`；无跳过时为 `[]`。深层错误统一上浮到所属顶层路径元素的 `errors`，`children[]` 子节点恒为 `[]`（§3 报错策略） |
| `top_files` | object | 未启用时省略 | **v0.8**。仅顶层启用时存在；含 limit、rank_by 和 entries；children 始终省略（§4.2.1） |

`errors[]` 元素：

| 字段 | 类型 | 说明 |
|------|------|------|
| `path` | string | 被跳过的子项路径 |
| `code` | string | machine code，如 `permission_denied`（§4.3） |
| `message` | string | 人类可读原因（与写入 stderr 的警告同源） |

序列化约定：

- **非 ASCII 不转义**——中文/emoji 文件名在 JSON 中原样输出（对齐 pathx 的 `UnsafeRelaxedJsonEscaping` 精神）。Go 侧用标准库 `encoding/json`，且必须 `Encoder.SetEscapeHTML(false)`，避免 `<`/`>`/`&` 被转义为 `\u003c` 等（§5.5）。
- 人类轨与 JSON 轨来自**同一个 Go struct `SizeReport`**（§7），禁止两套结构（conventions §3.1、AGENTS 铁律"双轨输出同源"）。
- stdout 只放 JSON 结果数据；警告/进度/跳过提示一律写 stderr（conventions §3.1）。

#### 4.2.1 可选文件榜单（v0.8）

仅当显式启用 `--top-files N` 时，每个顶层 `paths[]` 元素增加以下对象；未启用时整个字段省略，不输出 null。`children[]` 各级始终不带该字段。

```json
{
  "top_files": {
    "limit": 5,
    "rank_by": "allocated",
    "entries": [
      { "path": "tree/大文件.bin", "bytes": 1048576, "allocated_bytes": 4096 }
    ]
  }
}
```

- `limit`：本次显式 N（1..10000）；`rank_by`：`bytes` 或 `allocated`。
- `entries`：按 §5.12 排序的文件子集，每项仅含路径与两种精确 int64 字节数；没有候选时是 `[]`。
- 路径保留模型原字符串，由标准 JSON 转义；`--bytes`、`--allocated`、quiet 不改变 JSON 模型。
- 单个 envelope 与唯一 `SizeReport` 来源不变；榜单之和不替代任何旧总量字段。

### 4.3 错误码（error.code）

顶层 `error.code`：`not_found` · `permission_denied` · `invalid_input` · `usage_error` · `partial_failure` · `symlink_loop` · `io_error`

一一对应：`not_found`→退出码 4（顶层不存在）；`permission_denied`→退出码 5（顶层无权限）或 `errors[].code`（深层跳过）；`invalid_input`→退出码 3；`usage_error`→退出码 2；`partial_failure`→退出码 1（顶层 `error.code`，汇总“有子项被跳过”）；`symlink_loop`→退出码 1（顶层 `-L` 自身成环，致命）；`io_error`→退出码 1（其它 I/O 错误如 EIO/ESTALE，致命）。

`errors[].code`（深层跳过项的原因码，与顶层 `error.code` 共用同一 machine code 命名空间但不互相替代）：

- `symlink_loop` —— **双重身份**：作 `errors[].code` 时用于 `-L` 跟随时检测到目录环而跳过的深层子项（§5.3），顶层以 `partial_failure` 汇总（退出码 1）；作顶层 `error.code` 时表示**顶层路径自身**在 `-L` 下即成环（无法解析目标），属致命错误（退出码 1，`result=null`）。
- `io_error` —— 其它 I/O 错误（如 EIO/ESTALE）：作顶层 `error.code` 时为致命错误（退出码 1，`result=null`）；作 `errors[].code` 时为深层跳过项原因（顶层以 `partial_failure` 汇总，退出码 1）。
- `permission_denied` / `not_found` —— 深层无权限/不存在跳过项（顶层自身致命时分别 → 5/4）。
- `max_visited_exceeded` —— **v0.2 新增**。`-L` 模式下 `--max-visited <N>` 超限时，被跳过的子树记录此码；顶层以 `partial_failure` 汇总，退出码 1。

区别：顶层 `error.code` 描述整次运行的成败性质，`errors[].code` 描述单个被跳过子项的原因。

## 5. 平台与编码规则

sizex 的核心复杂度即平台差异（文件系统语义），规则在此定稿。

### 5.1 路径与分隔符

- 文本接口按 UTF-8（conventions §4），路径清单保留原字节，详见 §2.3。
- 路径参数在 Windows 上同时接受 `/` 与 `\`（conventions §4），内部统一交给 `path/filepath` 处理，输出回显使用输入原样字符串；`--max-depth>0` 展开出的子目录路径由 `filepath.Join` 生成，Windows 下显示为 `\` 分隔符（顶层行与子行分隔符可能不同，属预期行为）。
- Windows 长路径 `>260` 字符：Go 的 `os`/`io/fs` 在多数场景自动处理长路径，必要时依赖 `\\?\` 前缀；测试须有 `>260` 显式用例（§8.3）。

### 5.2 大小语义（v0.3 裁决）

- **缺省仍是 apparent size**（逻辑字节数，`FileInfo.Size()`），与 v0.1/v0.2 人类轨兼容。
- **`--allocated`（canonical；`--disk-usage` 长别名）** 只切换人类轨打印值为 allocated size；JSON 轨始终同时给出 `bytes`（apparent）与 `allocated_bytes`（allocated），双轨同源同一 `SizeReport`。
- **allocated 平台口径**（文件系统是 I/O，不得当纯函数）：
  - Unix：`st_blocks * 512`（POSIX `stat` 块大小，含簇对齐；稀疏文件的空洞不占块）。
  - Windows：不跟随的链接用 `FILE_FLAG_OPEN_REPARSE_POINT` 打开链接自身，查询 `FILE_STANDARD_INFO.AllocationSize`，失败时回退到链接自身逻辑长度。普通文件用 `GetCompressedFileSizeW`（NTFS 压缩/稀疏的“磁盘上大小”）；失败时回退 `FILE_STANDARD_INFO.AllocationSize`，再失败回退 apparent。
- 目录自身占用的元数据字节**不计入** apparent 与 allocated（只累加子树内文件，与 `du --apparent-size` / `du` 对目录条目的常见口径一致）。
- 占用查询失败不中断遍历：该文件 allocated 回退为 apparent，`-vv` 可 trace；不新增退出码。
- **稀疏文件必须有测试**（§8.3）：构造带空洞的文件，断言 `allocated_bytes < bytes`；卷不支持稀疏时 skip，不得硬失败。
- **不做** `--apparent` 反向 flag（缺省即 apparent）。硬链接 inode 去重已由 `--dedupe-hardlinks` 提供（§5.4）。stdin 批处理已由单独 `-` 提供（§2.3）。并行遍历已由 `--jobs` 提供（§5.11）。

### 5.3 符号链接处理

- 默认**不跟随**符号链接（`--no-follow`，等价 `du` 默认行为）：遇到链接只统计链接本身（`type="symlink"`，`bytes` 取链接目标路径字符串长度或 0，v0.1 定为链接自身 `FileInfo.Size()`），不进入其目标。
- `--follow`/`-L` 开启时跟随链接进入目标统计，必须：
  - **Windows reparse-tag 感知（裁决）**：Windows 重解析点（reparse point）不全是名字代理链接。仅 **symlink 与 junction（名字代理）** 视为链接、`-L` 下跟随；**DEDUP（重复数据删除）、WOF（CompactOS 压缩）、CLOUD（OneDrive 占位）、AF_UNIX（套接字）等非名字代理重解析点按普通文件处理**，计入 `files` 与其 `Size()`，不跟随、不判环。须按 reparse tag 细分而非一律当链接（Go ≥1.23 的 `os.Lstat` 对 DEDUP 保持 regular 语义，§7.2 跨语言差异素材）。Unix symlink 跨平台、语义单一。
  - **防死循环（祖先链判环）**：`--follow` 遍历时维护**当前 DFS 祖先链**的目标标识集合（Unix 用 `dev+inode`，Windows 用卷序列号+文件索引；随递归 push/pop），仅当跟随到的目标是“根到当前节点路径上的祖先”时判为环——继续下钻会无限递归，跳过并警告写 stderr（计入 `errors`，退出码按部分失败 1）。**兄弟链接/DAG 汇聚到同一目标不是环**，照常下钻并重复计数（v0.1 明确不去重，§5.4）。
  - **已知限制（v0.1 有意接受，v0.2 已加护栏）**：`-L` 跟随在 **DAG 密集布局**（多链接汇聚、钻石链）下会对同一目标子树**重复下钻**，遍历代价随汇聚度可达**指数级**；v0.2 新增 `--max-visited` 护栏（§5.9），用户可显式限制下钻规模。

### 5.4 硬链接

- **缺省（不加 `--dedupe-hardlinks`）仍重复计数**：不建 inode 去重表，同一 inode 的多个硬链接各自按 `Size()` 与 allocated 累加（与 `du` 默认去重行为不同，**v0.3 兼容、刻意保留**）。测试须保留「硬链接重复计数」显式用例（§8.3）。
- **`--dedupe-hardlinks`（v0.4）**：对**普通文件**按文件标识去重，同一标识只把 `bytes`（apparent）与 `allocated_bytes` 计入一次：
  - Unix：`(st_dev, st_ino)`，优先从已有 `FileInfo.Sys()` 取，避免额外 stat。
  - Windows：`(VolumeSerialNumber, FileIndexHigh, FileIndexLow)`，经 `GetFileInformationByHandle`；`NumberOfLinks==1` 的项不入已见表。
  - 已见表在**一次调用内跨顶层路径共享**（对齐 `du`：先出现的名字计入体积，后出现的同 inode 名字体积为 0）。
  - `nlink>1` 才登记；取不到标识时该文件按不去重计入，`-vv` 可 trace；不新增退出码。
  - **只去重体积，不去重 `files`/`dirs`**：两个硬链接仍是 `files=2`，`hardlinks_deduped=1`。
  - **v0.6**：`--jobs > 1` 时已见表跨 goroutine 必须加互斥锁；登记与查询在同一临界区完成，禁止两个 worker 同时把同一 inode 当作「首次见到」而重复累计。一次调用内跨顶层路径仍共享同一把锁与同一张表。
  - **归属顺序**按每层文件名升序深度优先。并行只覆盖单目录读取与直接项统计，合并时按与 `--jobs 1` 相同的 DFS 序登记多硬链接。因此各级 `bytes` / `allocated_bytes` / `hardlinks_deduped` 与串行一致，不只是根合计相同。`--sort` 仍按归属后的 `bytes` 排序。
  - 目录硬链接不在本版范围（Unix 通常禁止；Windows 无目录硬链接）。
  - `--max-depth` 子目录小计：先见的子树拿到体积，后见的同 inode 名字在该子节点不再累加；父汇总与去重后的子树一致。
- **与 `-L` DAG 重复下钻**：符号链接跟随在 DAG 布局下对同一目标子树仍可能重复下钻（§5.3 已知限制）；`--dedupe-hardlinks` **不**替代 `--max-visited`，也不对目录目标做 inode 去重。`-L` 跟随后落到普通文件时，按目标文件标识参与去重。
- v0.3 的 `--allocated` 在缺省路径下对硬链接仍各自累计 allocated；与 `--dedupe-hardlinks` 同现时 allocated 也只计一次。

### 5.5 编码与 JSON 转义

- JSON 输出统一 UTF-8，Unix 人类轨路径保留原字节。
- JSON 用 `encoding/json`，`Encoder.SetEscapeHTML(false)`，非 ASCII（中文/emoji 文件名）原样输出不转义为 `\uXXXX`（对齐 §4.2 序列化约定）。

### 5.6 大数与溢出

- 总字节数、`allocated_bytes`、`files`/`dirs` 计数用 `int64`（Go 64 位平台）避免溢出；单个超大目录树（PB 级）累加不越界。
- `bytes` 与 `allocated_bytes` 字段 JSON 序列化为整数（`int64`），不使用浮点，避免大数精度丢失。

### 5.7 `--exclude` 排除模式语义（v0.2 裁决）

- **匹配算法**：相对路径与 pattern 都先把 `\` 归一为 `/`，再用标准库 `path.Match`（零新依赖、跨平台 `'/'` 语义），避免 Windows 上 `filepath.Rel` 返回 `\` 导致含 `/` 的 pattern 静默失效。
- **层级穿透**：匹配路径任意层级——对目录树的每个节点，取其相对于顶层路径的相对路径（`filepath.Rel`；跨卷失败时退回完整路径），依次对每个 exclude pattern 调用 `path.Match`；同时用裸文件名再匹配一次，以支持 `--exclude "build"` 匹配任意深度下的 `build` 目录。
- **命中行为**：命中项不下钻（目录不递归进入）、不计数（不计入 `files`/`dirs`/`bytes`），也不出现在 JSON 轨的 `paths[]`/`children[]` 中——排除项对输出不可见。
- **大小写**：一律 **case-sensitive**（跨平台一致，对齐 dua）。即便 Windows 文件系统大小写不敏感，排除匹配仍区分大小写，避免跨平台行为不一致。
- **多次指定**：`--exclude` 可多次使用（StringArray），每次指定一个 pattern，逻辑关系为 OR（任一命中即排除）。
- **退出码影响**：命中排除是过滤，不是错误。空模式或 glob 语法非法（`path.ErrBadPattern`）在遍历前预校验失败 → 退出码 3（输入无效）。
- **JSON schema 影响**：无。排除项不出现在任何输出字段中。
- **与 `-L` 交互**：`--exclude` 在 `-L` 模式下同样生效，排除判断先于符号链接跟随。
- **与 `--max-depth` 交互**：排除判断先于深度截断，被排除项不占用深度层级。

### 5.8 `-x` / `--one-file-system` 跨设备边界语义（v0.2 裁决）

- **语义**：遍历时不跨越文件系统边界（对齐 `du -x`、`find -xdev`）。
- **device ID 基准**：以每个顶层路径的起始目录的 device ID 为基准；子目录的 device ID 与基准不同时，该子目录及其整个子树静默跳过。
- **实现**：复用现有 `dirID` 基础设施（拆分为 device ID 部分）：
  - Unix：`syscall.Stat_t.Dev`
  - Windows：`GetVolumeInformationByHandleW` 取卷序列号，或 `os.File.Stat()` + `syscall.Win32FileAttributeData.VolumeSerialNumber`
- **跨设备项处理**：静默跳过（不写 stderr 警告）+ `-vv` trace 输出（详细模式下记录“跳过跨设备目录: <path>, devID=<id>”）。
- **退出码影响**：无。跨设备跳过是正常过滤行为，不计入 errors，不影响退出码。
- **JSON schema 影响**：无。跨设备项不出现在输出中。
- **与 `--exclude` 交互**：两者独立生效，`--exclude` 判断在前（glob 匹配不需要 stat，更快）。

### 5.9 `--max-visited` 下钻护栏语义（v0.2 裁决）

- **生效条件**：仅在 `-L`（`--follow`）模式下生效；非 `-L` 模式时此选项被忽略（无警告，因为非 `-L` 不会发生 DAG 重复下钻）。
- **计数对象**：**累计进入的唯一目录数（含顶层）**。仅 `-L` 下递增；度量进入次数上限，而非回溯时递减的祖先链集合大小。`dirID` 取不到仍计数。
- **超限行为**：累计进入数超过 N 时，跳过当前子树 + stderr 警告 + 计入 `errors[]`（machine code: `max_visited_exceeded`）。首次超限记一条逐项错误；其余超限在遍历结束后聚合为一条「另有 N 个目录被跳过」，避免宽目录下海量重复。
- **退出码影响**：超限时退出码 1（部分失败），顶层 `error.code` 为 `partial_failure`。
- **JSON schema 影响**：`errors[]` 可能出现 `max_visited_exceeded` code。
- **默认值**：`0` 表示无限制（保持 v0.1 行为：无护栏）。
- **负值**：用法错误，退出码 2。
- **背景**：解决 §5.3 已知限制——`-L` DAG 密集布局下指数级重复下钻问题，给用户一个显式护栏。

### 5.10 进度指示器语义（v0.2 裁决）

- **启用条件**：`stderrIsTTY && !json && !quiet && !noProgress` 同时满足时自动启用；`--no-progress` 显式关闭（即便 stderr 为 TTY）。
- **刷新频率**：主 goroutine 内 100ms 节流（不另起渲染 goroutine，避免与 `-vv` 并发写 stderr）。快遍历（<100ms）不渲染，结束时也不写清除行。
- **输出格式**：`\r  扫描中... {files} 文件, {dirs} 目录, {human_size}`（`\r` 覆盖行，结束时用空格清除该行）。
- **输出目标**：stderr（不影响 stdout 结果轨，对齐 conventions §3.1 “提示/进度写 stderr”）。
- **多路径**：cli 层维护跨路径基线，进度显示单调递增（core 每个顶层路径从 0 重新累计）。
- **架构设计**：
  - `core` 层 `WalkOptions` 新增 `Progress func(files, dirs, bytes int64)` 回调（可为 nil，表示不报告进度）。
  - `cli` 层根据启用条件注入渲染逻辑（时间节流 + `\r` 覆盖写 + 结束时清除）。
  - `core` 层不知道进度的渲染方式，通过可注入回调解耦渲染与遍历 I/O。
- **退出码/schema 影响**：无。进度是纯展示层，不影响结果数据。
- **与 `-v`/`-vv` 交互**：进度指示器与 verbose trace 可共存（两者都写 stderr，但进度用 `\r` 覆盖，trace 用 `\n` 换行）。`--jobs 1` 时仍同 goroutine 串行写。`--jobs > 1` 时预读线程可能发出 Trace，cli 层用同一把锁保护进度和跟踪输出。

### 5.11 `--jobs` 并行遍历语义（v0.6 裁决）

- 每个工作线程只读一个目录并统计直接项，读取完成后关闭目录。主流程同步读取首个子目录，按名称合并其余兄弟目录。已完成但尚未取回的结果继续占名额。上级占满名额时主流程仍可同步下钻。子任务不递归等待其他任务，取消后主流程收齐已启动的读取再返回。
- **缺省**：`1`（串行）。省略 `--jobs` 与 `--jobs 1` 等价，与 v0.5 兼容。
- 接受本平台可表示的任意正整数。实际并行读取数最多为 `min(n, 64)`，按需启动。Go 1.27 的 [Windows 目录读取实现](https://go.dev/src/os/dir_windows.go) 每个活动目录使用 64 KiB 系统读取缓冲。以 4 MiB 作为这部分缓冲的预算，两平台使用相同的 64 个读取名额。该预算只涵盖同时读取目录的这部分缓冲，不含运行时缓存、目录名称、错误、榜单和报告。
- **非法值**：解析成功但 `n < 1`（`--jobs 0`、`--jobs -1`）→ `invalid_input`，退出码 **3**，未遍历。缺值 / 非整数 → pflag 用法错误，退出码 **2**。
- **结果一致性（写死）**：
  - 人类轨：顶层汇总行、`--sort` 时的降序、`--max-depth` 子目录小计的排序键（`bytes`）与 `--jobs 1` 一致。
  - `--json`：同一棵树上 `--jobs 1` 与 `--jobs 4` 的 `paths[]` 在字节级或规范化后相等（`allocated_bytes` 仍作平台相关字段规范化后再比）。
  - `--dedupe-hardlinks`：`bytes` / `allocated_bytes` / `hardlinks_deduped` / `files` 以及 `--max-depth` 下每一级子目录小计都与 `--jobs 1` 一致。已见表加锁；首次归属按 ReadDir DFS 序，不按完成序（§5.4）。
- **子目录顺序**：`--sort` 关闭时 children 仍按 `ReadDir` 返回序合并（不是完成序），避免并发打乱人类轨 / JSON。
- `--follow` 的祖先链由主流程维护，调度前先判环，合并子树后再弹出目录标识。
- 同时启用 `--follow` 和正数 `--max-visited` 时，按串行 DFS 顺序决定准入，避免提前访问可能超限的兄弟目录。达到上限后仍按 §5.9 报告。
- **stdin `-`**：先收齐全部路径，再按现有多路径流程统计（可在每棵子树内 `--jobs`）；不边读 stdin 边遍历。
- **`--exclude` / `-x` / `--allocated`**：判断顺序与串行相同，不因 `--jobs` 改变。
- 进度由主流程递增。顶层读取时可逐项报告，子目录的直接统计在读取成功后合并，硬链接在裁定归属后更新。
- **退出码 / JSON schema**：无新码、无新字段。`--jobs` 不出现在 envelope 里。
- **不做**：不把顶层多路径默认改成并行 fail-fast 乱序；顶层路径仍按输入顺序校验与统计。

### 5.12 大文件定位与占用排序（v0.8 完整功能包）

命令保持平坦：`sizex [现有选项] --top-files N [--top-by bytes|allocated] [路径...]`。

**输入与兼容**：每个顶层输入各返回最多 N 个文件。`--top-files N` 显式接受十进制整数 `1..10000`；范围外（含整数溢出）为 `3 / invalid_input`，缺值或非整数为 `2 / usage_error`。`--top-by` 默认 `bytes`，仅控制新文件榜单；显式传入但没有 `--top-files` 为 `2 / usage_error`，未知排序值为 `3 / invalid_input`。这些校验先于读取 stdin 和遍历。默认路径 `.`、多位置路径、单独 `-`、`--read0` 均保留先收齐再统计；空 stdin 仍 `paths=[]`、退出 0。未启用时旧输出、旧 JSON 形状及统计行为不变，仅版本升为 0.8.0。

**候选与体积**：只收集现有遍历实际计入的普通文件，不读取文件内容。`--max-depth` 仅控制目录小计展示，不限制榜单查找深度。排除、跨设备或错误跳过的项不入榜；默认不跟随的 symlink 本身不入榜；`-L` 后落到普通文件的项按现有路径与身份规则参加。FIFO、设备、套接字等不入榜，也不能为排名打开这些对象。顶层普通文件可形成一项榜单；空目录或没有普通文件时 `entries=[]`，成功退出 0。

默认每个目录项分别候选，保持硬链接重复计数。`--dedupe-hardlinks` 时，只有按现有 ReadDir DFS 序首次获得体积归属的文件进入候选，已见表在一次调用中跨顶层输入共享；被去重的后续名字不能以零字节入榜。合法零字节首次文件仍是候选。两种大小直接取本次统计已取得的数据，沿用既有 allocated 回退与诊断；不重新 stat 或扫描生成第二套体积。榜单是子集，其和不能替代目录总量。

**确定性排序**：指定指标降序；同值按分隔符归一成 `/` 后的路径进行大小写敏感比较，仍相同再用原始路径最终比较，不依赖 locale 或 goroutine 完成顺序。原 `--sort` 只按 bytes 排顶层和目录小计；原 `--allocated` / `--disk-usage` 只控制原人类汇总的显示值，不隐式修改榜单排序指标。扫描集合相同时，`--jobs 1` 与 `--jobs 4` 的榜单及所有旧统计（含各级小计）必须相同。扫描期间文件系统发生变化时，不承诺榜单一致。

**双轨输出**：JSON 采用 §4.2.1 可选字段；人类轨每个顶层先输出旧汇总及目录小计，再输出明确标注“排序指标：bytes”或“排序指标：allocated” 的文件榜单，表项同时展示 `bytes`、`allocated_bytes` 与路径。`--bytes` 决定两种大小打印精确整数还是既有人类可读单位。quiet 只保留顶层汇总，抑制目录明细与榜单；JSON 保留完整模型。新榜单路径含非图形字符时经 Go `strconv.QuoteToGraphic` 整体安全引用，换行、TAB、ESC 等控制字符被转义；普通路径原样显示，中文保持可读；JSON 保留原模型字符串。stdout 只放结果，进度、警告及 verbose 诊断写 stderr，颜色仍按原优先级。

**失败与资源**：顶层 fail-fast、深层跳过、errors 上浮与退出码不变。深层失败允许保留已统计部分及相应榜单，但必须 `partial_failure` / 退出 1，不称完整结果。每个顶层使用一个最多 N 项的总榜。每个正在读取或等候合并的子目录额外暂存至多 N 个直接候选，只有确定计入体积的普通文件才能进入局部榜，多硬链接逐项等待 DFS 裁决后直接参与总榜。总榜和局部榜都使用有界堆，插入最多 `O(log N)`，最终排序 `O(N log N)`。局部榜在递归前释放，读取失败则整份丢弃。最多有 `min(jobs, 64)` 份局部榜。普通文件无需保留整层或整棵子树的逐项结果，目录、错误、多硬链接仍需按层排序，深层路径尚未合并的记录、全局已见表与展开的目录报告仍可能占用较多内存。没有排名专用第二次全树扫描。文件系统遍历是 I/O，只有比较与有界选择等计算可视作纯函数逻辑测试。

**本版非目标**：TUI、删除清理、内容扫描、重复内容识别、文件类型分类、历史快照、监控、阈值语言、百分比、扩展名汇总及其他统计视图；不改 `--sort` 含义、不替换遍历算法、不把榜单递归写进 children。本完整任务包满足契约与门禁即可维护，未来候选不是本版欠交。

## 6. 非目标

- ❌ 不做交互式 TUI 浏览（那是 ncdu / gdu 的领域）。
- ❌ 不做 `--apparent` 反向开关（缺省即 apparent）。
- ❌ 不做 man 页 / shell 补全脚本（v0.1 仅 `--help`，未来按需）。
- ❌ 不改 hashx / pathx。
- ❌ 不把 `--jobs` 做成换一套累加算法或改排序键。

> **v0.2 已从非目标移除**：`--exclude` 排除模式、跨设备边界 `-x`、`--max-visited` 下钻护栏均已纳入 v0.2 实现范围（见 §5.7–§5.10）。
> **v0.3 已从非目标移除**：磁盘簇占用 / 稀疏文件精算已纳入 `--allocated`（§5.2）。
> **v0.4 已从非目标移除**：硬链接 inode 去重已纳入 `--dedupe-hardlinks`（§5.4）；缺省仍重复计数。
> **v0.5 已从非目标移除**：stdin 批处理已纳入单独 `-`（§2.3）；缺省不传 `-` 时仍不读 stdin。
> **v0.6 已从非目标移除**：并行遍历已纳入 `--jobs`（§5.11）；缺省 1 仍为串行。
> **v0.7 已从非目标移除**：stdin NUL 记录已纳入 `--read0`（§2.3）；未传该 flag 时仍是 v0.5 换行协议。

## 7. 架构

sizex 是 Go 线首个工具，本节把 conventions §14（C# 工具线分层布局标准）翻译为 **Go 兄弟版**，并首次落地即显式记录两语言做法的差异（§7.2），作为将来固化跨语言分层标准的素材。

### 7.1 目录结构

`xutils-go/` 为单 module（`go.mod`，module 名 `github.com/xutils/xutils-go`，本地 module 不发布到 proxy），采用"`cmd/<tool>` 薄入口 + `internal/` 分层"布局：

```
xutils-go/
├─ go.mod                     # 单 module（module github.com/xutils/xutils-go）
├─ cmd/
│  └─ sizex/
│     └─ main.go              # 薄入口：调用 internal/cli 装配→解析→执行→os.Exit(退出码)
└─ internal/
   ├─ cli/                    # pflag 装配、全局选项结构、组合校验、颜色/TTY 检测、--help 示例常量
   ├─ core/                   # 文件系统遍历 I/O、纯计算求和与排序、SizeReport 数据模型、ExitCodes 常量（禁止依赖 flag/输出包）
   └─ output/                 # human 与 json 双轨渲染，共用 core 的同一 SizeReport struct
```

> **共享库延迟提取裁决（conventions §5 / AGENTS 铁律）**：v0.1 是 Go 线唯一工具，`internal/cli`、`internal/core`、`internal/output` 是 **sizex 工具内部**的分层（位于 module 内），**不提取**跨工具的 `internal/cliout` 共享库。命名上暂不加 `sizex` 前缀（当前无歧义）。提取时机遵循 conventions §5"实现延迟复用"——当第二、第三个 Go 工具（如 retryx/waitx）出现与 sizex **相同、且会因同一原因一起变化**的代码时，才提取为 `internal/cliout` 等跨工具共享库，届时 sizex 内部包按需重构对齐。这与 C# 线"第三个工具完成后才提取 `XUtils.Cli`"是同一纪律。

### 7.2 分层职责与 C# 四层映射

sizex 的 Go 分层对齐 conventions §14 的 C# 四层职责，映射如下：

| C# 层（conventions §14） | C# 职责 | Go（sizex）对应 | Go 落地形态 |
|--------------------------|---------|-----------------|-------------|
| `Program.cs` | 纯入口：命令树装配、解析错误输出、全局校验调度 | `cmd/sizex/main.go` | 薄入口：调用 `internal/cli` 装配 pflag、解析、执行、`os.Exit(退出码)`；不含业务逻辑 |
| `Cli/` | 全局选项、运行上下文、运行骨架、组合校验、颜色检测、帮助 | `internal/cli/` | pflag flag 定义与解析、`GlobalOptions` 结构、组合校验（如 `--max-depth` 负值、**v0.5 `-` 与位置路径混用**、**v0.6 `--jobs` 且 `n < 1` → 退出码 3**）、颜色/`NO_COLOR`/TTY 检测、`--help` 示例常量；**v0.5**：从注入的 `io.Reader` 逐行读 stdin（测试可注入，main 传 `os.Stdin`）；**v0.7**：`--read0` 时同一读取器按 NUL 切分，且该 flag 仅在单独 `-` 时合法；**v0.6**：把 `Jobs` 传入 `WalkOptions`，进度回调加锁以承接并发 Progress |
| `Cli/Commands/` | 每子命令一文件（子命令式工具） | —（不适用） | sizex 是平坦式、无子命令，命令装配即 `main` + `internal/cli`，**无 Commands 层** |
| `Core/` | 纯函数核心 + 异常 + 退出码常量，禁依赖 System.CommandLine | `internal/core/` | 文件系统遍历 I/O 与纯计算求和/深度展开/排序、`SizeReport` 数据模型来源、`ExitCodes` 常量；**禁止依赖 flag 与输出包**，用 `error` 返回值而非 panic，保证核心可脱离 CLI 独立单测。**v0.2 新增**：`WalkOptions` 扩展 `Progress func(files, dirs, bytes int64)` 回调、`ExcludePatterns []string`、`OneFileSystem bool`、`MaxVisited int` 字段，保持与 CLI/输出解耦（回调可为 nil）。**v0.3 新增**：`SizeReport.AllocatedBytes`；平台文件 `allocated_unix.go` / `allocated_windows.go` 取占用。**v0.4 新增**：`WalkOptions.DedupeHardlinks` + 跨路径共享 `SeenInodes`；`SizeReport.HardlinksDeduped`；`fileID` 由 Unix `Stat_t` / Windows `ByHandleFileInformation` 分派。**v0.6 新增**：`WalkOptions.Jobs`（缺省 1）；`Jobs>1` 时有界 token 并发子目录、`ReadDir` 序合并 children；`SeenMu` 保护已见表，硬链接首次归属按文件名 DFS 序登记，祖先链和进度计数由主流程维护。读文件系统是 I/O，不得当纯函数 |
| `Output/` | 双轨同源 Result + JSON 源生成序列化 | `internal/output/` | human 与 json 双轨渲染，共用 `core` 的同一 `SizeReport` struct；json 用 `encoding/json` + `SetEscapeHTML(false)` |
| `Docs/` | HelpText / CompletionScripts / ManPage 静态模板 | `internal/cli/`（就近合并） | sizex v0.1 无 man/completion（§6 非目标），`--help` 示例常量就近维护在 `internal/cli`，**不单设 Docs 层**（对齐 conventions §14.2 就近原则） |

**Go 与 C# 做法不同之处（本工具额外记录的跨语言差异，供将来固化跨语言分层标准）**：

1. **CLI 解析库**：Go 用 `pflag`（POSIX 风格短/长 flag 与 `-vv` 计数），而非 C# 的 System.CommandLine（§7.3）。
2. **错误处理模型**：Go 用 `error` 返回值向上传递 + 在 `main` 末尾 `os.Exit(退出码)`，而非 C# 的抛异常（`PathxException`/`TimexException`）+ catch 转退出码。`internal/core` 对外返回 `(result, error)`，不 panic。
3. **平台差异分派**：Go 用**构建标签**（`_windows.go` / `_unix.go` 文件名后缀，编译期选择）处理平台差异，而非 C# 的 `RuntimeInformation.IsOSPlatform(...)` 运行时分支。
4. **Windows 文件系统语义**：Windows 无 block/inode 概念（Go `FileInfo` 无 inode），长路径 `>260` 需 `\\?\` 前缀或依赖 Go 自动处理。**reparse point 须按 tag 细分（C# 侧少见的坑）**：仅 symlink/junction（名字代理）视为链接，DEDUP/WOF(CompactOS)/CLOUD(OneDrive)/AF_UNIX 等非名字代理重解析点按普通文件计入 `files`（§5.3）；Go ≥1.23 的 `os.Lstat` 对 DEDUP 保持 regular 语义，不能仅凭 reparse 属性位一律判链接，须读 reparse tag。C# 用 `FileSystemInfo.LinkTarget`/`Attributes.HasFlag(ReparsePoint)` 判定，语义与此不同，跨语言移植须显式对齐。
5. **Unix 文件系统语义**：Unix 有硬链接（v0.4 起 `--dedupe-hardlinks` 按 `dev+inode` 去重体积，缺省仍重复计数，§5.4）、稀疏文件（apparent vs allocated 差异大，v0.3 用 `st_blocks * 512` 取 allocated，§5.2）、跨设备边界（`du -x`，v0.2 已实现 `-x`，§5.8）。
6. **JSON 序列化约束**：Go 用 `encoding/json`（**无** C# 的 `JsonSerializerContext` 源生成 / 禁反射约束——那是 .NET Native AOT 特有），但同样需注意 escape 行为，必须 `SetEscapeHTML(false)` 保证非 ASCII 原样输出（§5.5）。

### 7.3 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架（六列硬格式）。Go 线"AOT 兼容性"列填 **N/A**（该约束是 C# Native AOT 特有，Go 交叉编译天然单文件静态二进制，无 AOT/trimming 概念）。

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 参数解析（短/长 flag、`-vv` 计数） | v1.0.x（最新稳定） | 标准库 `flag`；Cobra | sizex 命令面需成对短/长 flag（`-d/--max-depth`、`-s/--sort`、`-b/--bytes`、`-L/--follow`、`-x/--one-file-system`、`-q/--quiet`、`-v/--verbose`）与 `-vv` 叠加计数，以及 `--exclude`（StringArray）、`--max-visited`（IntVar）、**v0.6 `--jobs`（IntVar，缺省 1）**：标准库 `flag` 对短长别名与计数支持很别扭（需重复定义、无 shorthand），pflag 提供 POSIX 风格 shorthand 且轻量；**Cobra 对单一动作的平坦工具过重**，违反 conventions §5“Go 小工具用 flag/pflag 即可，不必 Cobra”的小而精原则 | N/A |
| `io/fs` | 类型与哨兵错误（`fs.DirEntry`/`fs.FileInfo`/`fs.ModeSymlink`/`fs.ErrNotExist`/`fs.ErrPermission`） | 标准库 | — | 遍历用 `File.ReadDir` 分批读取（非 `fs.WalkDir`），以便按祖先链判环（§5.3）与深层错误上浮（§3）；`io/fs` 仅提供上述类型与哨兵错误 | N/A |
| `path` / `path/filepath` | 路径拼接/分隔符归一；**v0.2**：`path.Match`（`--exclude` glob，`'/'` 语义）+ `filepath.Rel`（相对路径） | 标准库 | — | Go 标准库；exclude 用 `path.Match` 保证跨平台分隔符一致 | N/A |
| `encoding/json` | JSON 机器轨序列化 | 标准库 | — | Go 标准库，配 `SetEscapeHTML(false)` 满足非 ASCII 不转义（§5.5） | N/A |
| `os` | 目录读取（`File.ReadDir` 分批读取）、文件信息（`Stat`/`Lstat`/`Open`）、退出码、TTY 检测 | 标准库 | — | Go 标准库，跨平台文件与进程接口 | N/A |
| `syscall` | **v0.2**：`-x` 跨设备边界检测需取 device ID（Unix: `Stat_t.Dev`；Windows: `Win32FileAttributeData.VolumeSerialNumber`）。**v0.3**：allocated size（Unix: `Stat_t.Blocks * 512`；Windows: `GetCompressedFileSize` + `GetFileInformationByHandleEx` AllocationSize 回退）。**v0.4**：硬链接标识（Unix: `Stat_t.Dev+Ino`；Windows: `GetFileInformationByHandle` 的卷序列号 + FileIndex） | 标准库 | `golang.org/x/sys` | Go 标准库即可，**本阶段不改 go.mod** | N/A |
| `time` | **v0.2 新增**：进度指示器 100ms 节流用 `time.Since`；`-v` 摘要耗时 | 标准库 | — | Go 标准库 | N/A |
| `sync` | **v0.6 新增**：`--jobs > 1` 时保护 `SeenInodes`、`walkState` 计数与 worker token；标准库，不改 `go.mod` | 标准库 | — | 硬链接去重跨 goroutine 必须有锁（§5.4、§5.11） | N/A |
| `sort` | 结果按 bytes 排序（`--sort`） | 标准库 | — | Go 标准库，稳定排序 | N/A |

**pflag vs 标准库 flag 裁决说明**：标准库 `flag` 只支持单名 flag（`-depth` 或 `--depth`，二者等价但无法同时提供 `-d` 短名与 `--max-depth` 长名的 POSIX 别名），且不支持 `-vv` 计数型叠加——要实现须手工预处理 `os.Args` 或重复注册，代码别扭且易错。pflag 是 Cobra 底层使用的成熟 POSIX flag 库，`StringVarP`/`BoolVarP`/`CountVarP` 原生支持短长别名与计数，且不引入 Cobra 的命令树重量。故选 pflag。

除 pflag 外全部为 Go 标准库，无其他第三方依赖。测试阶段依赖（如断言库，若引入）不入发布物。

## 8. 测试计划

对齐 conventions §6 三层测试体系（单元 / golden / smoke）。Go 线用 `go test` + `testdata/` golden files。

### 8.1 核心测试（文件系统夹具与纯计算测试分开）

- 遍历求和：给定目录树，`bytes`/`allocated_bytes`/`files`/`dirs` 累加正确。
- 深度展开：`--max-depth` = 0/1/2/N 时 `children` 递归层级与小计正确。
- 排序：`--sort` 开启时按 `bytes` 降序（含相等值的稳定序）；`--allocated` 不改排序键。
- 人类可读格式化边界：`0`→`0 B`、`1023`→`1023 B`、`1024`→`1.0 KiB`、GiB 进位（`1023.96 KiB`→`1.0 MiB` 类）、四舍五入 half away from zero。

### 8.2 命令级 golden 测试（`testdata/`，双轨覆盖）

- 覆盖人类轨与 `--json` 轨两套 golden。
- `--max-depth` × `--sort` × `--bytes` 各组合逐一冻结输出。
- golden 比对需注意跨平台换行（§8.3）。
- **v0.2 新增 golden 覆盖**：
  - `--exclude` 单模式 / 多模式组合，确认排除项不出现在输出中。
  - `-x` 跨设备边界跳过（平台相关，Unix 用 tmpfs/bind mount，Windows 用网络驱动器或 subst）。
  - `--max-visited` 超限场景，确认 `errors[]` 中出现 `max_visited_exceeded`、退出码 1。
  - 进度指示器：非 TTY 环境不输出进度（golden 自然满足）；单元测试验证回调触发次数与参数正确性。
- **v0.3 新增**：JSON golden 含 `allocated_bytes` 字段，比对前把整数值规范化（簇大小跨平台不稳定）。人类轨 `--allocated` 不做精确数字 golden，改结构断言。
- **v0.4 新增**：JSON golden 含 `hardlinks_deduped`（缺省夹具为 0）；`--dedupe-hardlinks` 不做精确数字 golden，用临时硬链接夹具做结构断言。信封 `version` 升为 `0.4.0`。
- **v0.5 新增**：stdin `-` 人类轨 / `--json` 结构断言（合成一份 `paths[]`，非 JSONL）；与位置路径混用退出码 2；空行跳过；空 stdin → `paths=[]` 退出码 0。信封 `version` 升为 `0.5.0`。
- **v0.6 新增**：`--jobs 1` 与 `--jobs 4` 对同一夹具的 JSON 字节级或规范化后相等；`--jobs 0` / 负值退出码 3；`--dedupe-hardlinks` + `--jobs 4` 的 `-race` 覆盖并行去重。信封 `version` 当时升为 `0.6.0`。
- **v0.6.1**：无新 flag。同一夹具 `--jobs 1` 与 `--jobs 4`（含 `--dedupe-hardlinks` 与 `--max-depth`）的汇总一致。信封 `version` 升为 `0.6.1`。
- **v0.7 新增**：`--read0 -` 的 NUL 切分（尾随 NUL、末尾无 NUL、空记录、记录内换行/回车/空格不 trim）；没有 `-` 时 `--read0` 退出码 2 且不读 stdin；`--read0 --jobs 4` 与 `--jobs 1` 结果一致。含换行的路径名仅 Unix。信封 `version` 升为 `0.7.0`。每条 `--help` 示例有对应测试。

### 8.3 跨平台显式用例（conventions §6 末条硬要求）

- 路径分隔符：Windows `/` 与 `\` 均接受、输出回显一致。
- 长路径 `>260` 字符（Windows）能正确统计（§5.1）。
- 符号链接不跟随（默认）：链接只计自身、不进入目标（§5.3）。
- `--follow` 防死循环：环状链接被检测并跳过、计入 `errors`、退出码 1。
- 无权限目录跳过：深层无权限子项 → stderr 警告 + 跳过 + 退出码 1 + `errors` 记录。
- 空目录：`bytes=0`、`files=0`、`dirs=1`（含自身）。
- 多路径汇总：多个顶层路径各出一元素/一行。
- 硬链接重复计数：同一 inode 两个硬链接被计两次（缺省，§5.4）。**保留本用例，v0.4 不得改缺省。**
- 非 ASCII 文件名：中文/emoji 在 JSON 轨原样不转义（§5.5）。
- **v0.2 新增**：
  - `--exclude` 大小写敏感性：Windows 上 `--exclude "Build"` 不匹配 `build` 目录（case-sensitive 裁决）。
  - `-x` device ID 跨平台一致性：Unix 用 `Stat_t.Dev`、Windows 用卷序列号，各平台至少一条显式用例。
  - `--max-visited` 负值拒绝：退出码 2（用法错误）。
  - `--max-visited` 非 `-L` 模式忽略：无警告、无错误、正常统计。
- **v0.3 新增**：
  - 稀疏文件：`allocated_bytes < bytes`（Unix `truncate` 空洞；Windows `FSCTL_SET_SPARSE` + 扩展 EOF）。卷不支持稀疏时 skip。
  - 普通密集文件：`allocated_bytes >= 0`，且 `--allocated --bytes` 人类轨打印整数占用。
  - `--allocated` 与 `--disk-usage` 等价（同一 bool）。
  - 不传 `--allocated` 时人类轨仍为 apparent（与 v0.2 字节数一致）。
- **v0.4 新增**：
  - `--dedupe-hardlinks`：同一 inode 两个硬链接 `bytes`/`allocated_bytes` 只计一份，`files=2`，`hardlinks_deduped=1`。
  - 三个名字指向同一 inode：`hardlinks_deduped=2`。
  - 不传该 flag 时 JSON 仍含 `hardlinks_deduped: 0`，体积与 v0.3 一致。
  - `-v` + `--dedupe-hardlinks` 时 stderr 摘要含去重次数；stdout 仍只打印总字节。
  - 平台/文件系统造不出硬链接时 skip，不得硬失败。
- **v0.5 新增**：
  - 单独 `-`：stdin 两行路径 → 人类轨两行、JSON `paths` 长度 2、单个 envelope。
  - `-` 与位置路径混用 → 退出码 2，stdout 无结果（JSON 时 `result=null`）。
  - 空行跳过；缺省不传 `-` 时不读 stdin（无参数仍统计 `.`）。
  - stdin 是 I/O：测试注入 `io.Reader`，不把扫描当纯函数。
- **v0.6 新增**：
  - 同一夹具 `--jobs 1` 与 `--jobs 4` 的 JSON 相等（字节级或规范化 `allocated_bytes` 后）。
  - `--jobs 1` 与省略 `--jobs` 的人类轨 / JSON 一致。
  - `--jobs 0`、`--jobs -1` → 退出码 3，未遍历。
  - `--dedupe-hardlinks` + `--jobs 4`：宽树硬链接 `bytes` 只计一份、`files` 不去重；`go test -race` 覆盖。
  - `--exclude` / `-x` / `--max-visited` / `--allocated` 在 `--jobs 4` 下语义与 `--jobs 1` 相同。
  - stdin `-` 仍先收齐再统计；可与 `--jobs` 同现。
- **v0.6.1**：不新增 flag。硬链接首次归属按 ReadDir DFS 序，`--jobs 1` 与 `--jobs 4` 的各级 `bytes` / `allocated_bytes` / `hardlinks_deduped` 一致。
- **v0.7 新增**：
  - `--read0 -`：`a\0b\0` 与 `a\0b` 都是两条路径；空流 → 退出码 0、`paths=[]`。
  - 空记录（`a\0\0b`）→ 退出码 3，`result=null`，不遍历。
  - 记录内 `\n` / `\r` / 空格原样保留（含换行的文件名仅 Unix，`//go:build unix`）。
  - `sizex --read0`、`sizex --read0 foo` → 退出码 2，不读 stdin。
  - `--read0 --jobs 4 -` 与 `--read0 --jobs 1 -` 的 JSON 一致。

### 8.4 退出码用例（0/1/2/3/4/5 各至少一条）

- 0：正常统计成功。
- 1：深层子项无权限跳过（部分失败）。
- 2：`--max-depth -1` / 未知 flag / flag 组合错误。
- 3：空字符串路径参数。
- 4：顶层路径不存在。
- 5：顶层路径无权限。

### 8.5 示例即契约（conventions §6 / AGENTS 铁律）

根帮助六条目录示例由 `TestRootHelp_TaskExamples` 逐条运行真实 argv，精确断言已知夹具 bytes/files/dirs、普通文件排名和人类/JSON 同源。原十三例的结构与退出码回归继续保留；不把下文参考的示意字节当作真实夹具期望。allocated 只在同一平台文件系统比较真实字段，不写跨平台常数。

### 8.5.1 清单与补全专项

在 `xutils-go` 中运行 `go test -count=1 -run '^(TestPipeline|TestSizexCompletion|FuzzStdinPaths)' ./internal/cli`。普通测试包含真实清单片段与空流、空记录、终止符、非 ASCII、异常字节等种子。用 `go test -run '^$' -fuzz '^FuzzStdinPaths$' -fuzztime=10s -parallel=2 ./internal/cli` 单独执行有界变异。每例最多 16 KiB，按两个协议对照整串切分结果。精确的 1 MiB 限额由单元测试覆盖。

`TestSizexCompletionConsumers` 默认本地构建，设置 `SIZEX_BIN` 可指定待验收的实物绝对路径。必要时按进程设置 `SIZEX_BASH`、`SIZEX_ZSH`、`SIZEX_ZSH_PREFIX`（私有 Zsh 的 usr 上级目录）及 `SIZEX_PWSH`。Bash 加载后验证注册和候选，Zsh 用 Linux PTY 按 Tab 并读取编辑缓冲区，PowerShell 调用 `TabExpansion2`。同名探针监测意外执行。Windows 只要求 Bash 和 PowerShell，Linux 必须覆盖全部三项。

### 8.6 v0.8.1 必需验收

本节保留 v0.8.1 的原交付门禁与现场记录。v0.8.2 依赖补丁的完整模块门禁、输入等同性与最终产品实跑见文首和本批记录。

本版本固定四项：`windows-tests`、`windows-release-smoke`、`linux-tests`、`linux-release-smoke`。两平台分别在 `xutils-go` 运行完整 module 的 `go test ./...`（加 `-count=1` 强制实跑）与 `go vet ./...`。优先复用现有工具链和缓存，必要可信官方准备依 conventions §13.7 执行，保持审计；不替换本机工具、不改 PATH 或持久配置，不查询/操作云端 CI。Release 子进程设置 `CGO_ENABLED=0`，运行 `go build -trimpath -ldflags="-s -w" -o dist/sizex.exe ./cmd/sizex`（Linux 产物为 `dist/sizex`），在根运行 `pwsh scripts/smoke.ps1 -Tool sizex -BinariesRoot xutils-go/dist -Generate -Json`，不传 `-Build`。直接实跑新产物 version/help 与六条根帮助任务，核对实物 hash，人工评审帮助信息层次。Linux 使用最终已提交 SHA 的唯一临时克隆及普通用户，交叉编译不能替代实跑。重型验收按实际资源情况串行执行；当前完整负责人独立完成验收与本地收口。原 v0.8 的固定本机环境限制与验收证据保留在原批次记录，不作为本轮额外禁令。

必需覆盖：旧输出兼容；N 边界/非法值/预检先于 stdin；空目录、单文件、多根、空流、行和 NUL；深层查找与 max-depth 正交；N 大于候选数、零字节、同值稳定比较；可控双指标不同排名；exclude、-x、follow、环、max-visited、权限与部分失败；同目录、跨子目录及跨根硬链接归属，特别是跨根前列去重后递补；jobs1/4 多轮完整结果和各级小计一致；sparse/allocated 平台差异、中文/空格/控制字符路径；human/JSON/quiet/verbose/颜色；启用空数组和未启用省略字段；有界缓存与单次遍历可检验断言。能力依赖分为真实夹具和适当测试缝，不能让新增必需断言全部 SKIP；历史条件跳过另列。原十三条示例回归保留，新增六条根帮助任务强行为测试及选项分组/短名/默认值守护。

指定产物时，旧版冒烟脚本在 `-Tool sizex` 时仍要求无关 .NET 产物；局部支撑修复使定位器先遵守工具选择，再校验选中产物，缺失的 Sizex 仍失败，不回退旧产物或构建。`all` 仍校验全部 .NET 产物；不改变任何工具的 CLI 或用例。Windows 信号门禁在任务专有验收进程中创建独立隐藏控制台并恢复 Ctrl+C 接收，不向宿主控制台发事件、不改其他工具测试或持久环境，原失败与定点复验保留在批次证据中。

每项证据绑定 SHA、baseMaster、平台、完整命令、cwd、退出码、stdout/stderr、产物/hash 与统计，smoke 固定报告立即归档。审查绑定最终 SHA；修复后更新受影响门禁。缺必需门禁保留实现、停止集成。完整任务负责人在门禁与提交绑定的复核完成后，继续按统一流程同步主干、串行集成、创建附注标签、归档记录、安全清理并 Release；默认不 push。原交接阶段的证据与停止边界保留在批次历史中。

### 8.7 smoke 探索（第三层；本版为必需门禁）

`scripts/smoke.ps1` 需纳入 sizex（联动修改面见 §9）。

## 9. 发布

### 9.1 单文件二进制与交叉编译

- 发布形态：交叉编译单二进制，目标平台 `win-x64` / `linux-x64` / `osx-arm64`（conventions §7）。
- **`.NET Native AOT` 规则（conventions §9）不适用 Go 线**——Go 无 `JsonSerializerContext` 源生成、无 IL2xxx/IL3xxx trim 警告、无反射禁令；但"单文件分发"目标一致。
- 与 C# 线的关键差异：**Go 支持交叉编译**（`GOOS`/`GOARCH` 环境变量），可在单一平台构建三平台产物；而 .NET AOT 不支持交叉编译，须各 RID 在对应平台编译（conventions §9.2）。
- 静态编译：`CGO_ENABLED=0`，产出无 C 运行时依赖的静态单文件。

构建示例：

```bash
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -o dist/sizex.exe ./cmd/sizex
CGO_ENABLED=0 GOOS=linux   GOARCH=amd64 go build -o dist/sizex     ./cmd/sizex
CGO_ENABLED=0 GOOS=darwin  GOARCH=arm64 go build -o dist/sizex     ./cmd/sizex
```

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `sizex.exe` |
| `linux-x64` / `osx-arm64` | `sizex` |

### 9.2 版本与标签

- 源码版本 `0.9.4`。
- `-V/--version` 输出 `sizex 0.9.4`。

### 9.3 CI 与联动修改面

- **发布配置与证据边界**：发布/CI 配置不在本轮修改范围。原 v0.8 参考的 `release-go.yml` 当前已不存在，不作为有效入口；本轮本地验收入口为 [`scripts/smoke.ps1`](../../scripts/smoke.ps1)。只实跑 Windows/Linux 本地门禁，不 push、不查询/触发/重跑/等待云端 CI；本地附注标签不等于远端 Release，配置声明也不等于本轮已实测平台。
- **联动修改面（仓库级共享文件，注意合并顺序）**：
  - `scripts/smoke/cases/sizex.ps1` 核对 `sizex 0.9.4` 与 JSON 中的版本。
  - 本版不改 CI/workflow，不沿用历史失效入口或声明云端标签路由已验。
  - 本版不修改共享依赖与其他工具，专属 smoke 及对应结构测试保持严格版本断言。

## 10. 未来演进

### v0.2 已纳入

| 演进项 | 说明 | 状态 |
|--------|------|------|
| `--exclude <glob>` | 排除模式（glob 过滤子路径），标准库 `path.Match`（分隔符归一为 `/`），case-sensitive | ✅ 已纳入 v0.2（§5.7） |
| 跨设备边界 `-x` / `--one-file-system` | `du -x` 语义，不跨文件系统边界统计 | ✅ 已纳入 v0.2（§5.8） |
| `--max-visited` 下钻护栏 | `-L` DAG 密集布局护栏，超限跳过 + 警告 + errors | ✅ 已纳入 v0.2（§5.9） |
| 进度指示器（stderr TTY） | 100ms 定频刷新，`\r` 覆盖行，结束时清除 | ✅ 已纳入 v0.2（§5.10） |

### v0.3 已纳入

| 演进项 | 说明 | 状态 |
|--------|------|------|
| `--allocated` / `--disk-usage` | 磁盘占用（allocated size）；canonical 为 `--allocated`；缺省仍 apparent；JSON `allocated_bytes` | ✅ 已纳入 v0.3（§5.2） |

### v0.4 已纳入

| 演进项 | 说明 | 状态 |
|--------|------|------|
| `--dedupe-hardlinks` | inode / FileIndex 去重 apparent 与 allocated；JSON `hardlinks_deduped`；缺省仍各自累计 | ✅ 已纳入 v0.4（§5.4） |

### v0.5 已纳入

| 演进项 | 说明 | 状态 |
|--------|------|------|
| stdin 批处理 | 单独 `-` 从 stdin 逐行读路径；合成一份 result / 单个 envelope；与位置路径混用 → 2 | ✅ 已纳入 v0.5（§2.3） |

### v0.6 已纳入

| 演进项 | 说明 | 状态 |
|--------|------|------|
| 并行遍历 `--jobs` | 有界 goroutine 并发子目录；结果与串行一致；硬链接去重加锁；非法 n → 3 | ✅ 已发布 `sizex-v0.6.0`（§5.11） |

### v0.6.1 已纳入

| 演进项 | 说明 | 状态 |
|--------|------|------|
| 并行硬链接归属顺序 | 无新 flag。首次计入按串行 DFS 序，同一夹具 `--jobs 1` 与 `--jobs 4` 的汇总一致 | ✅ 已发布 `sizex-v0.6.1`（§5.4） |

### v0.7 已纳入

| 演进项 | 说明 | 状态 |
|--------|------|------|
| `--read0` | 单独 `-` 时 stdin 以 NUL 为记录终止符；切分对齐 pathx §2.6；无 `-` 时退出码 2 | ✅ 已纳入 v0.7（§2.3） |

### v0.8 已纳入（已交付）

| 演进项 | 说明 | 状态 |
|--------|------|------|
| 大文件定位与占用排序 | `--top-files N` 按每根选取普通文件；`--top-by bytes\|allocated` 独立控制排序，复用现有遍历和硬链接归属 | 已合入并打附注标签 `sizex-v0.8.0`（§5.12）；门禁证据见原批次记录 |

### 后续演进（先记录，不实现）

| 演进项 | 说明 | 归属版本 |
|--------|------|----------|
| `--apparent` 显式开关 | 不需要：缺省即 apparent | 不做 |
| 与 pathx/whichx 管道协作 | sizex 输出可被 pathx 规范化、与其他工具组合成管道（stdout 只放结果数据已为此铺路） | 按需 |

### 批量回放的实现约束

保持结果顺序、稳定排序、警告顺序和原有内存上限。回放时按索引区分正文与警告，短间隙可跳过读缓冲内的字节，跳转后再次相邻的记录可恢复连续预读。随机短记录仍按范围读取。比较使用同一批落盘记录，覆盖连续、带警告、分段与分散回放，分别核对正文和警告。不把回放耗时当作端到端遍历耗时。
