# hashx — 文件哈希与目录清单工具

> 状态：v0.14.4 · 技术栈：C++（CMake + vcpkg）· 版本目标：0.14.4 · 日期：2026-12-30

> 遵循 [docs/conventions.md](../conventions.md) 全局契约

## 现行契约

直接给出文件路径即可计算 SHA-256 摘要，等价于显式使用 `hash`。若文件名与动作同名，用 `hashx -- hash` 或 `hashx ./hash` 指定文件。比较两个文件用 `compare`，生成与核对清单用 `manifest` 和 `verify`，聚合重复文件及比较目录树用 `duplicates` 和 `diff`。

- [标准输入的四种用法](#28-stdin)区分内容、换行路径列表、NUL 路径列表和校验清单。数据命令返回[单个 JSON 结果](#4-json-输出)，比较或核对有差异时另看[退出码表](#3-退出码表)。
- 不改输入文件。大清单、排序和分组可能使用私有临时数据库，具体限制见[流式输入与工作区](#v013-流式输入与私有工作区补充设计)。
- [非目标](#6-非目标)界定写入边界。工具自行写清单文件仍是文末 §10 的候选。

### v0.14.4 核对时保留文件身份

在同一工作目录运行 `hashx manifest demo --json | hashx verify -`，文件未变时应逐项显示 `OK`。另一路径是用 `hashx verify SHA256SUMS` 读取 GNU 行。两种清单都要能按原名打开文件。

用 Python 3 的文件接口和解码器对照这一边界。`open("abc\0.bak", "rb")` 抛出 `ValueError`，将同一字符串直接传给以 NUL 结尾的文件接口却可能打开 `abc`。因此 GNU 解析器在核对任何项目之前拒绝带 NUL 的路径。Windows 还需在转成宽字符之前拒绝非法 UTF-8，Linux 的 GNU 文本保留原始路径字节。

`b"x\xff".decode("utf-8", "replace")` 和 `"x\ufffd"` 相等，严格解码前者则会失败。JSON 清单要供下一次核对使用，必须在写出首字节前按严格 UTF-8 检查将保存的路径。检查复用路径列表的解码规则，合法 U+FFFD 正常通过。保持 v1、v2 的字段不变，不增加字节转义格式。

### v0.14.3 先核对可信清单

下载场景从 `hashx verify --root . SHA256SUMS` 开始。沿用 GNU 校验和清单的摘要、两个空格、文件名写法，以及 `sha256sum -c` 逐项显示 `OK` 或 `FAILED` 的习惯。保留单独的 `compare` 用于本地两份文件，不增加粘贴摘要的参数。清单须来自可信渠道。`--root` 只决定相对路径的起点，清单内容和来源需分别确认。

原来的详细诊断只列预期和实际摘要，缺失项往往只有预期值。现在 `-v` 在 stderr 给出带引号的路径和原因，保留已有摘要与错误细节。stdout、安静模式、退出码、JSON 各项状态保持不变。两项均通过、改动同长度文件一个字节、缺一项，分别验收 0、1、1，并对照 `match`、`mismatch`、`missing`。

### v0.14.2 说明空路径清单的处理

`hashx hash --files0-from -` 要求至少一条路径。零字节输入、空项和末项缺少 NUL 都是 `invalid_input`，退出 3，`result=null`。延续此约束以免把没有核对任何目标误当作已取得摘要。与 `sizex --read0 -` 对空流和非空末项的处理有意不同。上游可能已写出部分路径才报告失败，必须整批成功时应先核对生产者退出码。核对的是原始字节，不能先经过会重新补齐终止符的转换。见[管道对照](../development/path-pipes.md)。

### v0.14.1 严格核对与清单完整性

- 分别用正常及缺失文件的 GNU 清单对照 `sha256sum --check -`。正常项显示 OK，缺失项显示 FAILED，存在缺失时退出 1。Hashx 延续逐项核对，并用 `--strict` 检查指定目录中是否还有未收录的文件。
- 对 v1、v2 和 GNU 清单，`verify --strict` 都要求实际可列举的目录根。即使文件清单为空，根目录不存在仍返回 4，无权列举返回 5，根是普通文件返回 3。这些错误在核对前报告，`result=null`。非严格 v1 与 GNU 核对仍只检查列出的条目。
- 根下目录无法列举、目录项无法读取或枚举中断时，保留成功核对的记录并返回 1 / `verify_failed`。扫描错误计入 `checked` 与 `errored`，v1、GNU 记在 `files`，v2 记在 `directories`。除明确排除的路径外，v2 保留跳过目录链接的检查错误。v1 与 GNU 的额外文件扫描按原规则略过目录链接。三种格式都不在额外扫描时进入目录链接。
- JSON 清单必须有 `files` 数组和每个文件的非空摘要。拒绝所用字段重复、显式失败、非空错误记录、声明的文件计数不符及无效根目录字符串，返回 3 / `invalid_manifest`。旧 v1 允许省略 `size` 和 `file_count`，未指定算法和根时按 SHA-256、当前目录核对。v2 与离线比较保持既有更严格的字段要求。
- 声明大小时，比较的是与摘要来自同一次读取的实际字节数。零字节也需匹配。大小不符返回 1，条目为 `mismatch`，附 `size_mismatch` 及预期与实读字节数，`-v` 可见。未声明大小的旧 v1 及 GNU 清单只比对摘要。

### v0.14.0 离线清单与目录结构

- `hashx manifest --directories demo --json > before.json` 按现有遍历、排除、链接与失败规则记录目录结构。只接受目录根，普通文件根退出 3。缺省仍输出 `hashx/manifest/v1`。显式请求时输出 `hashx/manifest/v2`，原字段不变，增加 `directory_count` 及按 UTF-8 字节序排列的 `directories` 相对路径字符串数组，含空目录和所有中间目录，根隐含。文本轨另列 `dir  路径/`，只用 JSON 保存结构化清单。
- `hashx verify before.json --root backup --strict` 自动识别 v2，先检查目录根，再按清单检查各目录是否存在且类型正确。JSON 新增 `directories`，每项含 `path`、`status`（match、missing、error、extra）和 `error`（错误对象或 null）。原合计覆盖目录和文件，extra 不计 checked。普通核对允许额外项，`--strict` 另报多余目录及无法完整扫描的项目。`--exclude` 只影响额外扫描。文本轨目录以 / 结尾，quiet 仅列失败路径。v1 和 GNU 仍按文件核对。
- `hashx diff --manifests before.json after.json [--renames]` 只打开两个指定的 JSON 文件，忽略各自的 root 取值，不访问所指文件、目录或标准输入。普通 `diff 左目录 右目录` 不推断文件格式。离线只接受同一 schema、同一算法、完整成功的清单。v1 与 v2 不能混比。校验相对路径、重复及冲突、v2 父目录闭合、声明的计数、长度匹配的十六进制摘要与非负字节数。按 UTF-8 区分大小写归并相对路径，同路径大小或摘要有差异则计修改。新旧根名、清单生成版本及原记录顺序不参与比较。文件变目录表现为删除文件和新增目录，反向同理。
- JSON 的 `diff` 结果保留 `algorithm,left,right,added,removed,changed,errors`，两侧为清单参数，新增 `mode="manifests"`、`schema` 和非负文件计数 `added_count,removed_count,changed_count,unchanged_count`。v2 另给 `added_directories,removed_directories` 路径数组及 `unchanged_directory_count`。仅 `--renames` 增加 `rename_candidates`，按相同摘要和大小将删除、新增的路径归为 `{hash,size,removed,added}`，两侧分别排序并各列一次。候选仅表示摘要与大小一致，无法证明真实改名或来源可信，不改变增删计数。多对多不展开路径组合。复用分页存储及分组索引。
- 人类轨报告非空分组并汇总数量，quiet 省略汇总，JSON 不受 quiet 影响。相同为 0，不同为 1 / `not_equal` 且保留结果。离线与 `--exclude`、`--progress`、`-` 混用，普通目录比较传 `--renames` 或显式算法与清单不符为 2。无效、不完整或互不兼容的清单为 3 / `invalid_manifest`，清单不存在为 4、拒绝访问为 5、读失败为 1，其余错误均无比较结果。保留原有只读与临时工作区边界。
- 例测覆盖移走源树后的离线比较、同内容多对多、嵌套空目录和类型切换、v1/v2、损坏与部分清单、算法冲突、严格核对及双轨输出。

**历史记录**按原版本保留。§2 的子节版本标注用于追溯功能来源，旧版验收目标仅适用于当时的交付。参见[长文维护入口](../development/contract-layers.md)。

<details>
<summary>近期版本记录与设计依据（保留对应版本的范围和验收条件）</summary>

## v0.13.2 日常用法

从单文件摘要和内容比较入手，区分摘要、文件名、比较结果及来源可信度。根帮助先列准备步骤和示例，再列完整选项。人类轨对未知选项指出具体参数，JSON 保留原有解析消息。沿用原有选项、数据布局、JSON 字段及退出码。

## v0.13.1 Windows 控制台

在正常返回前刷新结果与诊断，恢复本次调用切换的控制台输入和输出代码页。帮助、版本与用法错误也遵循此规则。重定向字节和命令接口保持不变。强制终止和其他进程同时修改共享控制台的情况不保证隔离。
> 当前能力：直接计算文件摘要，比较内容，生成和核验清单，查重复文件及目录差异。本版默认入口、资源边界和验收见v0.13.0章节；旧版演进移至文末。

## v0.13 日常任务与停止条件

本版解决两项任务：（一）直接得到一至多个文件或stdin内容的摘要；（二）生成目录清单、筛选后核对内容及额外文件。默认`hashx [选项] <文件>...`与显式`hashx hash ...`完全同源，缺省sha256，默认GNU校验和行，`-q`只输出摘要，JSON仍为command=hash及现有模型。全部原子命令保留，目录仍显式manifest，转换/删除/写盘不在本工具中。

动作消歧按选项和值的结构判断首个对象：八个既有命令名仍选择显式动作；同名文件用`hashx -- hash`或`hashx ./hash`。第一个对象选中默认摘要后，后续文件名即使叫compare/man也作为文件。--algorithm/-a和路径清单的值不当成动作。默认入口支持--files-from/--files0-from、--progress与既有互斥；缺对象仍用法错误，不隐式读取stdin。显式`-`才读取内容。解析错误必须在I/O之前返回；默认入口合法路径不存在为4，不再把普通路径误报未知子命令。

根帮助只保留定位、两种调用、常用选项、4条真实例子与进一步帮助；每个子帮助至少2条可运行例子。退出码详表、完整边界与算法注意事项放man；比较/核对的0成功与1不一致仍就近解释。错误指出对象/原因及可用的帮助入口，JSON结构不变。bash/zsh/pwsh首层同时补全文件与显式命令，已选默认文件后的补全只补文件；--后不再补动作。

任务矩阵：默认摘要支持多文件、显式stdin、路径清单、算法选择、JSON和quiet，单文件失败后继续处理其余文件；筛选由目录manifest/verify--strict的--exclude提供，文件组本身直接由调用方选择。清单核对支持JSON/GNU清单文件或stdin、--root、--strict及筛选，不把stdin既当清单又当内容。自动修复/删除不属于只读核对任务。两任务均须实跑中文/空格/动作同名路径、缺失混合、双轨、文件补全与不执行输入内容。

安全复核包含普通文件/文件链接/目录链接/特殊文件拒绝、损坏/越界清单、解析失败前不读stdin、算法流式读取、命令行与进度对控制字符的展示，以及不读取未选业务秘密。本版发现的可复现缺陷须连同负例修复，未证实推断与已测边界分别记录。

停止条件：两任务矩阵与全部根/子帮助示例通过；原有8命令回归和Windows/Linux实际Release全量CTest、版本/产物哈希、补全消费及安全专项。新能力为兼容minor0.13.0，不按flag拆版本；没有新证据不持续增选项。macOS未实跑单列。
### v0.13 文件打开竞态修复

所有文件输入统一通过FileInput持有原生句柄：POSIX以O_NONBLOCK|O_CLOEXEC打开后fstat实际对象，只接受普通文件；Windows以CreateFileW打开后GetFileType/GetFileInformationByHandle检查，后续读取不再按路径重开。保持合法文件链接跟随、原字节摘要、权限/不存在分类，拒绝特殊文件且不挂起。只读句柄在失败/异常路径由RAII关闭。文件内容并发变化仍不承诺一致性快照；本修复针对类型切换后阻塞，不扩展写盘能力。修复产物必须用同一探针--require-safe覆盖三类任务且零挂起。

</details>

## 读写与工作区边界

### v0.13 流式输入与私有工作区补充设计

目录遍历的待处理队列、跳过项、目录计划和结果列表均使用相同分页序列；去重按大小和摘要的磁盘索引逐组读取，单个重复组不建立路径数组；两树比较按排序清单归并，strict按参数化索引精确查找。组与路径仍保持既有稳定字节序，不以近似集合代替。临时目录位于被扫描树中时，按目录身份排除本进程的私有根，避免内部数据库进入业务结果；其他进程或用户目录不按名称前缀排除。

为保持既有清单输入范围，不新增字节或条数硬上限。路径清单按块分隔、逐条校验，JSON目录清单使用nlohmann SAX，GNU校验和逐行解析；先完整读取和校验再访问业务文件。清单记录、目录计划、摘要/核对结果使用同一结果模型的有界内存序列，超过256KiB或1024项时溢写到SQLite私有临时数据库。strict精确成员查询使用参数化磁盘索引；顺序按原记录id，目录排序按UTF-8字节序键和id。JSON逐项格式化，输出先暂存到同样有界的块序列，避免资源错误后泄露半份JSON。小型日常任务与help/version无需可写临时目录。

SQLite每连接cache_size固定4MiB、mmap关闭、temp_store=FILE，超过缓存的实际分页由平台VFS处理；不使用:memory:。单条字段和解析嵌套栈仍随最大单条输入增长；整体记录数和输出体积不进入内存数组。业务文件只读，允许自动清理的内部临时工作区。Windows进程私有根由CSPRNG和独占CreateDirectory建立，受保护DACL仅当前用户/SYSTEM；POSIX mkdtemp根0700，SQLite临时文件0600。首次连接前只设置本进程SQLite临时目录，不修改用户/系统环境。SQLite空文件名数据库使用DELETEONCLOSE，句柄关闭自动删除，根仅尝试空目录删除，不递归删除未知文件。强制杀进程可能留下空根，不能以清理为由删除未知内容。

工作区是可丢弃的查询中间数据，不需要崩溃持久化；仅此私有数据库关闭journal/synchronous，不影响项目安全审计或用户数据库。临时目录不可用、磁盘满、分配失败均为真实io_error/1、result=null，不谎称输入无效，不通过缩小合法输入范围放行。已有异常掩码恢复导致terminate的核心辅助函数红回归保留，修复后同时覆盖成功及I/O失败。

依赖：vcpkg sqlite3，当前基线解析3.51.2，CMake unofficial::sqlite3::sqlite3。采用成熟分页、B树、参数化SQL与VFS临时文件，避免自造磁盘索引。Windows动态triplet增加sqlite3.dll，发布包必须记录它；x64-windows-static配静态CRT不应依赖该DLL，需实际构建运行。Linux x64-linux静态库链接形态实测。

依据：[SQLite连接与空文件名私有临时数据库](https://www.sqlite.org/c3ref/open.html)、[临时文件](https://www.sqlite.org/tempfiles.html)、[页缓存设置](https://www.sqlite.org/pragma.html#pragma_cache_size)。这些资料只用于实现边界，不替代Windows/Linux实际权限、落盘、顺序、SQL注入负例、磁盘满及资源测量门禁。

## 1. 一句话定位

hashx 计算文件内容哈希、比较两个文件是否同内容、为目录生成确定性清单并按清单核对、按内容哈希列举重复普通文件、按相对路径与内容哈希比较两棵目录树；**业务文件只读，不覆盖或删除；大型清单可使用自动清理的私有临时工作区**。

核心边界（防止功能膨胀）：

- 只做「内容哈希 + 目录清单 + 按清单核对 + 重复文件列举 + 两棵树 diff」，不做重复文件删除/硬链接去重写盘、把一侧同步到另一侧、文件监视或写回（那是清理工具 / driftx / watchfile 的领域，§6）。
- 清单只出现在 **stdout**（人类轨 GNU 校验和行，或 `--json` envelope）；不提供 `-o/--output` 写盘。需要落盘时由调用方重定向。
- `hash` 只接受文件（及 stdin `-`）；目录走 `manifest`。缺省不跟随目录符号链接 / junction；`manifest --follow`/`-L` 才进入目标。
- 哈希始终按**原始字节**（二进制模式），不做换行转换、编码转码或 BOM 剥离（那是 encx 的领域）。

## 2. 命令面

```
hashx [options] <path>...
hashx <subcommand> [options] [args]
```

入口形态论证（conventions §1.1）：hashx 包含多个独立操作（计算哈希、两文件比较、生成清单、按清单核对、列举重复文件、比较两棵树），子命令是动词、参数是名词。若做成平坦式，必然出现 `--check` / `--manifest` 等互斥动作型选项，违反「避免大量互斥动作选项」的裁决。故采用**子命令式**。

对标：GNU `md5sum`/`sha256sum`（平坦 + `-c`）、`b3sum`、RHash、hashdeep、PowerShell `Get-FileHash`。xutils 侧把 `-c` 升格为 `verify` 子命令，把目录递归升格为 `manifest`。

<details>
<summary>历史版本分期与兼容说明（§2.0）</summary>

### 2.0 版本分期

| 阶段 | 子命令 / 能力 | 说明 |
|------|--------------|------|
| v0.1（已发布） | `hash` `compare` `manifest` `verify`；算法 `md5`/`sha1`/`sha256`/`sha512`（默认 `sha256`）；只读；双轨输出；`verify` 只认 hashx JSON envelope | 最小可用集 |
| v0.1.1（已发布补丁） | 单文件 `manifest`：`root` 为父目录或 `"."`，`path` 为文件名，与 `verify` 的 join 规则一致 | 不扩命令面；轻量标签 `hashx-v0.1.1` 不覆盖 |
| v0.2（已发布） | `verify` 消费 GNU 两空格 / `*` 校验和行（与 `sha256sum -c` 互操作）；JSON envelope 路径不变；`compare --fast`：size 不同则不再哈希 | 已发布 `hashx-v0.2.0`（本版不覆盖） |
| v0.3（已发布） | `verify --strict`：清单未收录、但根下多出来的普通文件也算失败（退出码 1，`status=extra`） | 已发布 `hashx-v0.3.0`（本版不覆盖） |
| v0.4（已发布） | `manifest --follow`/`-L`：跟随目录符号链接与 Windows junction 进入目标；祖先链判环（Unix `dev+inode`，Windows 卷序列号+文件索引）；环跳过并 stderr 警告；兄弟 DAG 汇聚不是环 | 已发布 `hashx-v0.4.0`（本版不覆盖） |
| v0.5（已发布） | `duplicates <root>`：按内容哈希聚合重复普通文件；人类轨每组一块（hex 一行，随后路径）；JSON `command=duplicates`，`groups[].hash` + `groups[].paths`；无重复组 → 退出码 **0** 且 `groups` 为 `[]`；可选 `--quick` 先按 size 分桶、同 size 才哈希 | 已发布 `hashx-v0.5.0`（本版不覆盖） |
| v0.6（已发布） | `diff <root-a> <root-b>`：按相对路径 + 内容哈希比较两棵目录树；人类轨分组列出路径；JSON `command=diff`，`added[]` / `removed[]` / `changed[]`（changed 带 `left_hash`/`right_hash`）；无差异 → 退出码 **0**；有差异 → **1**（检查类） | 已发布 `hashx-v0.6.0`（本版不覆盖） |
| v0.7（已发布） | `-a/--algorithm blake3`：六子命令（`hash` / `compare` / `manifest` / `verify` / `duplicates` / `diff`）同一套算法旗标接受规范名 `blake3`；默认摘要 32 字节 / 64 hex（非 XOF）；缺省仍 `sha256` | 已发布 `hashx-v0.7.0`（本版不覆盖） |
| v0.7.1（已发布） | 无新 flag | JSON `hashx/manifest/v1`：错误字段类型稳定为退出码 **3** / `invalid_manifest`，nlohmann::json 异常不穿透；`files[].path` 必须是非空相对路径，拒绝绝对路径与任何 `..` 分量。GNU 校验和仍允许绝对路径。已发布 `hashx-v0.7.1`（本版不覆盖） |
| v0.7.2（已发布） | 无新 flag | FIFO、socket、字符/块设备等非普通文件（含符号链接目标）不再当成普通文件。`hash`/`compare` 以及顶层 `manifest`/`diff` 根、`verify` 清单路径立即退出码 **3** / `invalid_input`，不打开。已发布 `hashx-v0.7.2`（本版不覆盖） |
| v0.7.3（已发布） | 无新 flag | `duplicates` 在 size 分桶前拒绝目录内指向非普通文件的符号链接：普通模式与 `--quick` 都记 `errors`（`invalid_input`），退出码 **1**，不打开、不因 size 唯一而漏报。无法列出的顶层目录为 `permission_denied` / **5**；深层目录记入 `errors` 并退出码 **1**。不能成功返回空清单。已发布 `hashx-v0.7.3`（本版不覆盖） |
| v0.8.0（已发布） | 可重复 `--exclude <glob>` | `manifest` / `duplicates` / `diff`：相对遍历根匹配则排除，目录命中整棵剪枝。`verify --exclude` 只能与 `--strict` 同用，只过滤 `status=extra` 的扫描；清单内条目仍核对。`hash` / `compare` 传 `--exclude` → **2**。清单字段形状不变。已发布 `hashx-v0.8.0`（本版不覆盖） |
| v0.9.0（已发布） | `verify -` | 清单参数**精确为** `-` 时，从 stdin 读取原始字节到 EOF（Windows 为二进制模式），再走与文件相同的 JSON/GNU 解析、`VerifyReport` 与核对。`result.manifest` 仍是 `-`。`./-` 仍是文件。不新增格式、路径列表或容量上限。已发布 `hashx-v0.9.0`（本版不覆盖） |
| v0.10.0（已发布） | `hash --files-from <list-file\|->` | 路径清单每行一个路径（严格 UTF-8，可选 BOM，LF/CRLF），保序保重复，不 trim、不去引号、不展开。整份读完并校验后才哈希；清单级失败 `result=null`、人类轨只写 stderr。值精确为 `-` 时 stdin 是路径清单。与位置路径互斥、只能出现一次。只属于 `hash`。已发布 `hashx-v0.10.0`（本版不覆盖） |
| v0.11.0（已发布） | `hash --files0-from <file\|->` | NUL 分隔的严格 UTF-8 路径清单，必须以 NUL 结尾。不 trim、不去 BOM；CR/LF 与开头 U+FEFF 属于路径内容。整份校验后才哈希；清单级失败 `result=null`。与位置路径、`--files-from` 互斥，只能出现一次，只属于 `hash`。可访问符号链接指向不可搜索目录中的清单时，两种清单入口都是 **5**。已发布 `hashx-v0.11.0`（本版不覆盖） |
| v0.11.1（已发布） | 无新 flag | 用法错误（退出码 **2** / `usage_error`）的 JSON `command` 取 CLI11 已记入解析状态的唯一子命令；尚未识别子命令时为 `hashx`。不扫描 argv。`result=null`，不进入业务回调，不读取文件 |
| v0.12.0（已交付） | `completion bash\|zsh\|pwsh`、`man`；六个数据子命令 `--progress` | 静态工件 stdout 二进制 LF；进度仅 stderr TTY 且非 quiet，最多 10 Hz；不安装，不改结果字节（仅版本升级） |
| **v0.12.1（本版补丁）** | 无新命令或选项 | 补全区分选项值、命令、`--` 与光标位置，保持特殊路径字面安全；版本唯一源为 hashx 的 CMake 定义，缺定义拒绝编译；数据命令与 progress 不变 |
| 后续（仅记录不实现） | 写盘 `-o` | 见 §10 |

v0.7 兼容：不传 `--algorithm blake3` 时，六子命令行为与 v0.6 一致（除 envelope `version` 升为 `0.7.0`）。`--follow` 仍仅 `manifest`，不接到 `diff`/`duplicates`/`hash`/`compare`/`verify`。保留 v0.1 / v0.1.1 / v0.2 / v0.3 / v0.4 / v0.5 / v0.6 测试。

v0.7.1 兼容：命令面与 JSON 形状与 v0.7.0 一致（除 envelope `version` 升为 `0.7.1`）。hashx 自己生成的相对路径清单行为不变。手写 JSON 若字段类型错误、`files[]` 不是对象、或 `files[].path` 为空 / 绝对 / 含 `..` 分量，现在退出码 **3**（`invalid_manifest`），不再因 nlohmann 异常中断，也不再按绝对路径或 `..` 打开 root 之外的文件。GNU 校验和行的绝对路径仍原样打开。不新增 flag。保留 v0.7 测试。

v0.7.2 兼容：命令面与 JSON 形状与 v0.7.1 一致（除 envelope `version` 升为 `0.7.2`）。目录、普通文件、指向普通文件的符号链接行为不变。直接路径或符号链接目标若是 FIFO、socket、字符设备或块设备，`hash`/`compare` 现在退出码 **3**（`invalid_input`），在打开之前返回，不再阻塞。不新增 flag。保留 v0.7.1 测试。

v0.7.3 兼容：命令面与 JSON 形状与 v0.7.2 一致（除 envelope `version` 升为 `0.7.3`）。普通文件、指向普通文件的符号链接、目录链接、`manifest --follow`、路径排序，以及 `duplicates` 的非目录根（含非普通文件及其符号链接：不打开、`groups` 为空、退出码 **0**）保持不变。目录内非符号链接的非普通文件仍跳过。目录内指向非普通文件的符号链接在 `duplicates` / `duplicates --quick` 中于分桶前记 `invalid_input`，退出码 **1**。无法列出目录时顶层退出码 **5**，深层退出码 **1**。不新增 flag。保留 v0.7.2 测试。

v0.8 兼容：不传 `--exclude` 时，六子命令的遍历、哈希、人类轨与退出码与 v0.7.3 一致；JSON 形状不变，仅 envelope `version` 升为 `0.8.0`。v0.7.2 的非普通文件分类与 v0.7.3 的权限分类不变。传入 `--exclude` 不往清单写入 pattern，不新增 `exclude` 键，`files[]` 仍是 `{ path, size, hash }`，`schema` 仍是 `hashx/manifest/v1`。保留 v0.7.3 测试。

v0.9 兼容：清单参数不是精确的 `-` 时，六子命令的遍历、哈希、核对、人类轨与退出码与 v0.8.0 一致；JSON 形状不变，仅 envelope `version` 升为 `0.9.0`。`hash` / `compare` 的 `-` 仍是内容字节流。`manifest` / `duplicates` / `diff` 仍不接受 `-`。`verify -` 不新增 flag、不改清单 schema、不把 JSON 的路径限制套到 GNU 路径上。JSON `result.root`、GNU 默认 `"."`、`--root` 相对当前工作目录、`--strict` / `--exclude`、显式 `--algorithm`，以及 GNU 64 hex 与 `blake3` 的消歧，都与文件入口相同。保留 v0.8.0 测试。

v0.10 兼容：不传 `--files-from` 时，六子命令的命令面、人类轨、JSON 形状与退出码与 v0.9.0 一致，仅 envelope `version` 升为 `0.10.0`。`hash -` 仍哈希 stdin 内容字节；`verify -` 不变。`hash` 零位置路径且无 `--files-from` 仍是用法错误 **2**。`--files-from` 不接到 `compare` / `manifest` / `verify` / `duplicates` / `diff`（传入 → **2**）。不新增 NUL 分隔模式、写盘、递归清单或进度条。保留 v0.9.0 测试。

v0.11 兼容：不传 `--files0-from` 时，六子命令的命令面、人类轨、JSON 形状与退出码与 v0.10.0 一致，仅 envelope `version` 升为 `0.11.0`。`--files-from` 仍按行解析，并只剥开头一个 UTF-8 BOM。`hash -` 与 `verify -` 不变。`--files0-from` 只属于 `hash`，最多一次，与位置路径以及 `--files-from` 互斥；缺值、重复或混用 → **2**，在任何读取之前（stdin 仍打开也立即退出）。清单按二进制整份读取，必须是严格 UTF-8、以 NUL 分隔并以 NUL 结尾。空输入、空记录、记录精确为 `-`、非法 UTF-8、缺少末尾 NUL → **3**，不哈希任何已通过的前缀。不 trim、不去 BOM；CR、LF 与开头 U+FEFF 属于路径内容。`./-` 仍是文件。保序保重复，相对当前工作目录。清单级失败 `result=null`。条目级失败继续，退出码取各条目最大值。人类轨按记录原文打印路径；记录含 CR/LF 时机器消费使用 JSON。可访问符号链接指向不可搜索目录中的清单时，`--files-from` 与 `--files0-from` 都是 `permission_denied` / **5**；悬空链接仍是 **4**。不做任意字节路径、`hashx/manifest/v1` 升级、man / completion。保留 v0.10.0 测试。

v0.11.1 兼容：不新增 flag，不改 NUL 清单的解析、哈希、人类轨，以及成功路径的 JSON 形状；仅 envelope `version` 升为 `0.11.1`。用法错误（退出码 **2** / `usage_error`）发生在业务回调之前。此时 JSON `command` 取 CLI11 已经记入 `parsed_subcommands_` 的唯一子命令名（`hash` / `compare` / `manifest` / `verify` / `duplicates` / `diff`）。还没有识别出子命令时（缺少子命令、未知命令，或 `--files-from` / `--files0-from` 出现在子命令之前），`command` 为 `hashx`。不扫描 argv：选项值和路径即使与某个子命令同名，也不当作 `command`。`result` 仍为 null；`--json` 下 stderr 仍为空。不进入业务回调，不读取文件或 stdin。`--json` 作为独立 flag 写在子命令前或子命令后，`command` 相同。紧跟在 `--files-from` / `--files0-from` 后面、被 CLI11 收成该选项的值时，它是路径，不是这条规则的另一种摆法。保留 v0.11.0 测试。

v0.12 兼容：六个数据子命令的 stdout、JSON schema、错误语义、哈希与遍历顺序与 v0.11.1 一致，仅 envelope `version` 升为 `0.12.0`。`--progress` 仅改变 TTY stderr；非 TTY 或 `-q` 的 stderr 与不加时逐字节相同，既有 `-v`/`-vv` 语义不变。不新增依赖，不改根 CMake、workflow 或其它工具。

v0.12.1 兼容：只修复静态补全上下文与过期版本 fallback，不改变六个数据命令、退出码、JSON 形状或 progress 契约，仅 envelope `version` 升为 `0.12.1`。原 v0.12.0 CMake 产物版本正确；旧 `version.hpp` 的 `0.11.1` fallback 不再保留，缺少 `HASHX_VERSION` 必须报编译错误，由 `apps/hashx/CMakeLists.txt` 唯一提供版本。

</details>

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 六个数据子命令的机器轨输出（见 §4），双轨同源；工件命令不接受 |
| `-q, --quiet` | 只输出结果本身：`hash` 仅打印摘要 hex；`compare` 无 stdout（只靠退出码）；`manifest` 仅文件行、无合计；`verify` 仅打印未通过的路径；`duplicates` 仍打印各组（无组则 stdout 空）；`diff` 仍打印非空分组（无差异则 stdout 空），无 stderr 合计。JSON 轨不受 `-q` 影响。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式，向 **stderr** 输出每文件大小与耗时；可叠加 `-vv` 追加已读字节（既有非动画诊断）。stdout 不受影响；与进度同用时先清行再写诊断 |
| `--progress` | 六个数据子命令接受；opt-in 单行进度，仅 stderr TTY 且非 `-q`。可与 `--json` 同用，只影响 stderr；非 TTY 静默忽略 |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用（conventions §3.3）。颜色仅用于 `verify` 人类轨的 OK/FAILED 标签，无色时改为纯文本 `OK`/`FAILED`，信息不丢失 |
| `-h, --help` / `-V, --version` | 帮助 / 版本。版本输出 `hashx 0.14.4` |
| `-a, --algorithm <name>` | 哈希算法：`md5` · `sha1` · `sha256`（默认）· `sha512` · `blake3`。大小写不敏感，只接受这些规范名（拒绝 `sha-256` / `blake-3` / `b3`）。JSON 与人类轨一律输出小写规范名。非法取值 → 退出码 **2**。`verify` 读 **JSON** 清单时以清单内 `algorithm` 为准；若同时传入本 flag 且与清单字面不一致 → 退出码 **2**。GNU 64 hex 与 `blake3` 的消歧见 §2.5 |

**不提供 `--dry-run`**：结果写到 stdout，工具不改源文件，也不自行保存清单。大任务可能使用私有临时工作区。

**不提供 `-o/--output`**：写盘会打破只读边界，并强制引入 `--dry-run`（conventions §1.2 / §12）。v0.1 用 shell 重定向落盘。

### 2.2 `hash <path>...` — 计算文件内容哈希

对每个路径做流式哈希。路径必须是**普通文件**或 `-`（stdin 字节流）。目录、不存在、无权限等按 §3 报错策略处理。

```bash
hashx hash samples/fixtures/tree/src/main.cpp
# → stdout: deac66ccb79f6d31c0fa7d358de48e083c15c02ff50ec1ebd4b64314b9e6e196  samples/fixtures/tree/src/main.cpp
# → stderr: (空)
# → 退出码 0
```

人类轨格式对齐 GNU `sha256sum` **二进制语义、两空格分隔**（见 §5.4）：`<hex><两个空格><path>`，hex **小写**，一行一个文件。`-q` 时只输出 `<hex>`（多文件仍一行一个 hex）。

规则：

- 缺省算法 `sha256`。空文件合法，SHA-256 为 `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855`（NIST 空消息向量，必测）。
- 零个路径参数 → 用法错误，退出码 **2**（**不**隐式读 stdin，避免 Windows 上误卡住；stdin 必须显式 `-`）。
- 路径是目录 → `error.code="is_directory"`，该条目退出码 **3**（应改用 `manifest`）。
- 路径是符号链接且目标为普通文件 → **跟随**并哈希目标内容（checksum 惯例）；目标不存在 → 该条目 **4**。
- 目录符号链接 / junction 当作目录 → `is_directory` / **3**（与「hash 不递归」一致）。
- 路径是 FIFO、socket、字符设备或块设备，或符号链接的目标是这些类型 → `error.code="invalid_input"`，该条目退出码 **3**，预检发现异常时不打开。预检通过后仍核对实际打开的句柄，避免路径替换后误读特殊文件。
- 多文件：**不 fail-fast**，逐个处理，最终退出码取各条目中的**最大**值（对齐 GNU `sha256sum` 批处理；与 sizex 顶层 fail-fast 不同，因为 `hash` 的多个路径就是一批独立对象）。
- `-` 可与其它路径混用；stdin 以二进制读到 EOF，人类轨路径字段为 `-`。
- `--exclude` 不属于 `hash`。传入 → 退出码 **2**（未知 flag），进入 I/O 前。

#### `hash --files-from <list-file|->`（v0.10）

从路径清单逐行读取要哈希的路径，等价于把这些路径按原顺序写成位置参数。

```bash
hashx hash --files-from paths.txt
echo samples/fixtures/tree/src/main.cpp | hashx hash --files-from -
```

命令面：

- 只属于 `hash`，最多出现一次，与所有位置路径互斥。缺值、重复、与位置路径混用、既无位置路径也无 `--files-from` → `usage_error` / **2**，在任何读取之前（stdin 未关闭也立即退出）。
- 值**精确为** `-` 时 stdin 是路径清单，不是被哈希的内容。`hash -`（位置参数）仍哈希 stdin 内容字节，语义不变。`./-` 是普通文件路径。

清单格式：

- 严格 UTF-8，可选一个 UTF-8 BOM（仅开头）。行尾 LF 或 CRLF，可混用；最后一行可无换行。末尾单个换行不产生空记录。
- 每行原样就是一个路径：保序、保重复；不 trim 首尾空白、不去引号、不展开变量 / glob / `~`、不递归读取嵌套清单。以 `-` 开头的记录（`-` 本身除外）是普通路径。
- 相对路径按**进程当前工作目录**解析，不按清单文件所在目录。
- 以下任一 → `invalid_input` / **3**，整份清单拒绝：清单为空（含只有 BOM）、空记录（空行）、非法 UTF-8（含过长编码、代理项、超出 U+10FFFF、截断）、NUL 字节、不跟 LF 的裸 CR、记录精确为 `-`（清单内不能再引用 stdin；文件名为 `-` 请写 `./-`）。

读取与校验：

- 整份清单先读到 EOF、解码并校验，全部通过后才开始哈希。任何清单级失败都不产生部分结果：JSON `result` 为 `null`，人类轨 stdout 为空、只在 stderr 写一行诊断。
- 清单文件不存在 → `not_found` / **4**；无权限 → `permission_denied` / **5**；是目录、FIFO / socket / 设备等非普通文件，或指向它们的符号链接 / junction → `invalid_input` / **3**，在打开之前判定（不阻塞）。读取中途失败 → `io_error` / **1**。
- 清单通过后每条路径按本节上述 `hash` 规则逐个处理：复用同一 `exec_hash` / `HashReport`，不 fail-fast，退出码取各条目最大值；`--algorithm`、`-q`、`partial_failure` 与双轨输出语义与位置参数完全一致。人类轨与 JSON `files[].path` 都是清单中的原始记录。
- 本 flag 不做 NUL 分隔（那是 `--files0-from`）、写盘、递归清单、进度条；其它子命令不接受 `--files-from`。

#### `hash --files0-from <file|->`（v0.11）

从 NUL 分隔的路径清单读取要哈希的路径。打开规则、整份校验后才哈希、以及通过后的逐条处理与 `--files-from` 相同，复用同一个 `exec_hash` / `HashReport`。

```bash
hashx hash --files0-from paths0.txt
printf '%s\0' samples/fixtures/tree/src/main.cpp | hashx hash --files0-from -
```

命令面：

- 只属于 `hash`，最多出现一次。与所有位置路径、以及 `--files-from` 互斥。缺值、重复、与位置路径混用、与 `--files-from` 同现、既无位置路径也无任一清单 flag → `usage_error` / **2**，在任何读取之前（stdin 未关闭也立即退出）。
- 值**精确为** `-` 时 stdin 是这条 NUL 分隔清单，不是被哈希的内容。`hash -` 仍哈希 stdin 内容字节。`./-` 是普通文件路径。其它子命令传入 `--files0-from` → **2**。

清单格式：

- 文件或 stdin 都按**二进制**整份读到干净 EOF，再校验；通过后才哈希。严格 UTF-8。记录以 NUL 分隔，整份**必须以 NUL 结尾**。末尾那个 NUL 只是终止符，不额外产生空记录。
- 不 trim、不去 BOM、不去引号、不展开变量 / glob / `~`。CR、LF 以及开头的 U+FEFF（UTF-8 字节 `EF BB BF`）都属于路径内容，不是分隔符，也不剥掉。
- 保序、保重复。相对路径按**进程当前工作目录**解析，不按清单文件所在目录。以 `-` 开头的记录（`-` 本身除外）是普通路径。
- 以下任一 → `invalid_input` / **3**，整份拒绝，已经能解析的前缀也**零次哈希**：空输入、空记录（开头就是 NUL，或连续 NUL）、非法 UTF-8（含过长编码、代理项、超出 U+10FFFF、截断）、不以 NUL 结尾（末记录未终止）、记录精确为 `-`（文件名为 `-` 请写 `./-`）。

读取、失败与输出：

- 清单文件不存在 → `not_found` / **4**；无权限 → `permission_denied` / **5**；是目录、FIFO / socket / 设备等非普通文件，或指向它们的符号链接 / junction → `invalid_input` / **3**，在打开之前判定。读取中途失败 → `io_error` / **1**。任何清单级失败：JSON `result` 为 `null`，人类轨 stdout 为空、只在 stderr 写一行诊断。
- 可访问的符号链接本身能 `lstat`，但其目标落在不可搜索目录中（跟随 `stat` 得到 `EACCES`）→ `permission_denied` / **5**，不是 `not_found` / **4**。悬空链接（`ENOENT`）仍是 **4**。`--files-from` 与 `--files0-from` 共用这一分类。直接打开该不可搜索路径（不是经这条可访问链接）本来就是 **5**。
- 清单通过后每条路径按本节 `hash` 规则逐个处理：不 fail-fast，退出码取各条目最大值。人类轨路径是记录原文（可以含 CR/LF/U+FEFF，因此不能再按行切分）。机器消费使用 JSON `files[].path`。`--algorithm`、`-q`、`partial_failure` 与双轨语义与位置参数一致。
- 不做任意字节路径（必须严格 UTF-8）、写盘、递归清单、进度条，也路径列表不使用目录清单的 v1 或 v2 格式。

### 2.3 `compare <path-a> <path-b>` — 按内容比较两个文件

对两个普通文件用同一算法哈希，判断是否相等。这是检查/比较类命令：用退出码表达结果（conventions §2）。

```bash
hashx compare samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
# → stdout: equal
# → 退出码 0

hashx compare samples/fixtures/tree/src/main.cpp samples/fixtures/tree/docs/README.md
# → stdout: not equal
# → 退出码 1
```

规则：

- 恰好两个路径参数，缺/多 → 退出码 **2**。`-` 至多出现一次（两个都是 `-` 无法两次读完同一 stdin）→ 退出码 **2**。
- 人类轨：相等打印 `equal`，不等打印 `not equal`；`-q` 时 stdout 为空，只靠退出码。`-v` 在 stderr 打印两侧 size 与 hash（`--fast` 跳过哈希时 hash 显示为 `-`）。
- 退出码 **0** = 内容相等；**1** = 内容不等（操作已执行，结果为「否」）。任一侧不存在 **4**、无权限 **5**、为目录 **3**（`is_directory`）、为非普通文件 **3**（`invalid_input`，含指向 FIFO、socket、字符/块设备的符号链接）——这些在比较之前判定，**fail-fast**（无法得出 equal/not equal），不打开非普通文件。`--fast` 在比较 size 之前同样拒绝非普通文件。
- **默认**两侧始终完整哈希（即使 size 已不同；v0.1 兼容）。
- `--fast`（仅 `compare`，kebab-case）：两侧均为普通文件时先 `stat` size；**size 不同则不再哈希**，直接 `not equal` / 退出码 **1**，JSON `left.hash` 与 `right.hash` 为 `null`。size 相同（含两个空文件）仍完整哈希。任一侧为 `-` 时不短路（stdin 必须读完才能定 size，与哈希同成本）。无法读取 size 时回退为完整哈希。
- JSON 的 `equal` 与退出码同源：`equal=true` ↔ 退出码 0；`equal=false` ↔ 退出码 1。
- `--exclude` 不属于 `compare`。传入 → 退出码 **2**，进入 I/O 前。

### 2.4 `manifest [--directories] <root>` — 为目录（或单文件）生成清单

递归收集 `root` 下普通文件，按同一算法哈希，产出确定性清单。`root` 为普通文件时，清单仅含该文件一条：JSON `result.root` 为该文件的**父目录**（输入无父路径时为 `"."`），`files[].path` 为文件名（不含目录），以便 `verify` 按 `join(root, path)` 拼回原文件。

```bash
hashx manifest samples/fixtures/tree
# → stdout: 每行 `<hex>  <相对路径>`，路径用 `/`，按 UTF-8 字节序排序
# → 退出码 0（遍历无跳过时）
```

规则：

- 恰好一个 `root` 参数，缺/多 → 退出码 **2**。`root` 不存在 → **4**；无权限 → **5**。
- 默认只收录普通文件。显式 `--directories` 的 v2 结构见现行契约。
- `--json` 要求输入根路径（含单文件）、`files[].path`、`errors[].path` 和 v2 的 `directories[]` 都是合法 UTF-8。任一不满足则返回 **3** / `invalid_input`，`result=null`，不输出部分清单。被排除的子项和 v1 不记录的空目录无需检查。Linux 文本输出保留名字节。
- 顶层 `root` 若是非普通文件，或符号链接目标不是普通文件 → `invalid_input` / **3**，不打开。目录内的非符号链接非普通文件仍跳过。目录内文件符号链接的目标若不是普通文件 → 不打开，该条目记入 `errors`（`invalid_input`），整次退出码 **1**（部分失败），不阻塞。
- **缺省不跟随**目录符号链接与 Windows junction（避免环）；遇到时 stderr 警告并计入部分失败（退出码 **1**），不进入其子树。文件符号链接：始终跟随并收录目标内容，清单 `path` 用链接路径（相对 root）。
- `--follow`/`-L`（仅 `manifest`，kebab-case）：跟随目录符号链接与 Windows junction **进入目标**，按词法相对路径收录（例如 `junction-to-target/payload.txt`）。判环用**当前 DFS 祖先链**的目标标识集合（Unix `dev+inode`，Windows 卷序列号+文件索引；随进入 push、离开 pop）：仅当跟随目标是「根到当前节点路径上的祖先」时判为环——跳过该链接、stderr 警告、`errors[].code=symlink_loop`、退出码 **1**（部分失败）。**兄弟链接 / DAG 汇聚到同一目标不是环**，照常进入并按各自相对路径收录（可重复计同一内容，v0.4 不去重）。非名字代理重解析点（DEDUP / WOF / CLOUD 等）仍不当目录链接跟随（§5.3）。
- 相对路径：相对 `root`、`/` 分隔、不带前导 `./`、不把 `root` 自身写进 path。Windows 输入 `\` 在清单中规范为 `/`。
- 排序：按相对路径的 UTF-8 字节序（ordinal）升序，保证跨平台字节级可复现。
- 人类轨：GNU 两空格行，一行一个文件；`-q` 不打印 stderr 合计。`-v` 在 stderr 打印 `files=<n> algorithm=sha256 root=...`。
- **stdout 即清单**；不写文件。持久化：`hashx manifest <root> --json > tree.hashes.json`。
- 深层子项无权限：跳过、stderr 警告、该文件不进清单、最终退出码 **1**（部分失败），JSON `errors[]` 记录。无法列出某个目录时同样处理，不能把它当成空目录并成功返回：顶层 `root` 为退出码 **5** / `permission_denied`（`result=null`）；深层目录写入 `errors`（`code=permission_denied`），已经列出的兄弟普通文件仍保留，退出码 **1**。
- **`--exclude <glob>`（v0.8，可重复，无短 flag）**：匹配语义与 encx v0.4 相同。实现复制在 `apps/hashx/src/core/glob.cpp`，不抽 `libs/`。
  - **算法**：相对该次遍历根的路径与 pattern 都先把 `\` 归一为 `/`，再按 Go `path.Match`（`*` / `?` 不跨 `/`；`\\` 为转义）。连续 `*` 与一个 `*` 相同，**不是** gitignore 的跨目录 `**`。`docs/**` 因此只命中 `docs/` 的直接子项；直接子目录被剪枝后，更深层也不会进入。
  - **层级穿透**：对相对路径与裸文件名各匹配一次（OR）。`--exclude "docs"` 命中任意深度下名为 `docs` 的文件或目录；`--exclude "*.md"` 命中任意深度的 `*.md`。
  - **命中**：任一条 pattern 命中即排除。命中文件不进清单、不读内容。命中目录则整棵子树剪枝：不进入、不哈希、不把其中的目录链接记成部分失败。排除是过滤，不是错误，不产生新退出码。
  - **根自身**：扫描根不参与 glob。顶层单文件即使文件名命中仍收录。
  - **大小写**：一律 case-sensitive。`--exclude "*.TXT"` 不匹配 `keep.txt`。
  - **校验**：空模式或非法 glob（如未闭合 `[`）→ `invalid_exclude`，退出码 **3**，进入 I/O 前，`result=null`。缺值 → **2**。
  - **清单形状**：被排除的文件不出现。默认 `schema` 仍为 `hashx/manifest/v1`，不增加 `exclude` 字段，`files[]` 仍是 `{ path, size, hash }`。
  - 可与 `--follow` 同用：先按 glob 决定是否进入，再按 `--follow` 跟随未被排除的目录链接。不传 `--exclude` 时与 v0.7.3 相同。

### 2.5 `verify <manifest-file>` — 按清单核对当前文件

读取清单，按记录的相对路径打开文件、重算哈希并比对。核对类命令：全部匹配退出 **0**，任一失败退出 **1**。

```bash
hashx manifest samples/fixtures/tree --json > tree.hashes.json
hashx verify tree.hashes.json
# → stdout: 每文件一行 `src/main.cpp: OK` 或 `src/main.cpp: FAILED`
# → 全部 OK 时退出码 0；任一 FAILED/MISSING 为 1
```

规则：

- 恰好一个清单参数，缺/多 → **2**。参数**精确等于** `-` 时不按路径打开，改为从 stdin 读取清单原始字节直到 EOF（见下）。其它参数仍是路径：`./-`、`foo/-` 与绝对路径都是文件，不是 stdin。清单文件不存在 → **4**；不可读 → **5**。清单路径是目录 → `invalid_manifest` / **3**。清单路径是 FIFO、socket、设备，或指向它们的符号链接 → `invalid_input` / **3**，不打开。这条非普通文件拒绝只针对路径入口；stdin 没有路径可探测。
- 清单格式按文件内容分流（剥 UTF-8 BOM 与文件头空白后看首字节）：
  1. **JSON envelope**（以 `{` 开头）：必须是 `hashx manifest --json` 的 stdout。`tool`≠`hashx`，或 `command`≠`manifest`，或`result.schema` 不是 `hashx/manifest/v1` 或 `hashx/manifest/v2`，或 JSON 无法解析，或已消费字段类型不符（含 `files` 不是数组、`files[]` 不是对象，以及 `tool` / `command` / `result` / `schema` / `algorithm` / `root` / `path` / `size` / `hash` 类型错误）→ `invalid_manifest`，退出码 **3**。类型错误不得让 nlohmann::json 异常穿透进程。**不以 GNU 回退**。
  2. **GNU 校验和行文本**（不以 `{` 开头）：消费 `sha256sum`/`md5sum` 风格行，与 `sha256sum -c` 互操作。每条非空行 `<hex><两个空格><path>` 或 `<hex> *<path>`（空格 + 星号为二进制标记）。hex 大小写不敏感，内部规范为小写。空行跳过。任一非空行无法解析、摘要长度不是 32/40/64/128、或同一文件内混用多种长度 → `invalid_manifest`，退出码 **3**。不支持 GNU 反斜杠转义文件名（行首 `\`）。
- GNU 行的算法由 hex 长度决定：32=`md5`、40=`sha1`、64=`sha256`、128=`sha512`。64 hex **缺省仍当 `sha256`**（v0.6 兼容）。BLAKE3 默认摘要也是 32 字节 / 64 hex，GNU 行无法单靠长度区分 `blake3` 与 `sha256`。若显式传入 `--algorithm blake3` 且 GNU 推导为 `sha256`（同为 64 hex）→ **允许，以 flag 为准**（消歧，不是退出码 2）。JSON envelope 的 `algorithm` 是权威源：`--algorithm` 与 JSON 字面不一致仍退出码 **2**（含 `blake3` vs `sha256`）。其它长度与 flag 不一致仍 **2**（例如 `--algorithm md5` 对 64 hex GNU 行）。
- 路径解析：`actual_path = join(root, files[].path)`。JSON 默认 `root` 取清单 `result.root`（相对路径相对**当前工作目录**）。GNU 无 root 字段，默认 `root` 为 `"."`（相对路径相对 CWD，对齐 `sha256sum -c`）。`--root <dir>` 覆盖（kebab-case）。
- **JSON `files[].path`（v0.7.1）**：必须是非空相对路径。拒绝空串、绝对路径（含 POSIX `/…`、Windows 盘符与 UNC、仅有根目录的 `/foo` 或 `\foo`、盘符相对 `C:foo`）以及任何 `..` 路径分量（含 `../x`、`a/../../b`、`foo/../bar`）。拒绝发生在打开文件之前，`verify` 不会越过 `root` 读取。`result.root` 仍可以是绝对路径，不受此限。
- **GNU 校验和路径**允许绝对路径，按原路径打开。文件或 stdin 中任一文件名含 NUL，或在 Windows 上无法按 UTF-8 严格解码，整份清单返回 **3** / `invalid_manifest`。文本 stdout 为空，JSON 的 `result` 为 `null`。这不影响 `hash --files0-from` 用 NUL 分隔路径的规则。
- 清单中的文件在磁盘上不存在 → 该条 `status=missing`（检查未通过，不是整次命令的退出码 4）。无权限 → `status=error` + `permission_denied`。哈希或声明大小不同 → `status=mismatch`。匹配 → `status=match`。hex 比对前规范为小写。
- **缺省不加 `--strict`**：不因磁盘上多出清单未收录的文件而失败，也不扫描 root（v0.2 兼容）。
- `--strict`（仅 `verify`，kebab-case）：在实际用于拼接的 `root`（清单 `result.root`、GNU 默认 `"."`、或 `--root` 覆盖后）下，按与 **缺省** `manifest`（不加 `--follow`）相同的遍历规则列出普通文件相对路径（收录普通文件与文件符号链接，**不跟随**目录符号链接 / junction；空目录与其它非普通文件忽略）。凡相对路径不在清单 path 集合中的即为 **extra**：该条 `status=extra`，不哈希，`expected`/`actual` 为 `null`，`error.code="extra"`。存在任一 extra → 退出码 **1**。GNU 默认 `root="."` 时 `--strict` 会扫描 CWD，应用 `--root` 限定范围。v0.4 **不**给 `verify` 增加 `--follow`：清单条目仍按 `join(root, path)` 打开（打开文件时跟随路径上的目录链接）；extra 扫描保持 v0.3 不跟随。
- extra **不计入** `checked`（仅统计清单条目和扫描错误）；`result.extra` 为 extra 条数。
- 人类轨：`match` → `OK`，其余（含 extra）→ `FAILED`（`-v` 时 FAILED 行 stderr 附带 expected/actual 或原因）。`-q`：只打印 FAILED 路径（无失败则 stdout 空）。
- **`verify -`（v0.9）**：只有清单参数与字符串 `-` 完全相等时，才从 stdin 读取。读取在 `--exclude` 用法检查之后进行；不带 `--strict` 的 `--exclude` 仍是退出码 **2**，此时不读 stdin。Windows 上先把 stdin 设为二进制模式，不把 CRLF 转成 LF，也不把字节 `0x1A` 当成 EOF。读到**干净 EOF** 后，整段字节交给与文件相同的分流、`parse_manifest_envelope` / `parse_gnu_checksum` 和核对逻辑。带 UTF-8 BOM 的 JSON 与文件入口一样可以解析；GNU 的 BOM 与行尾 CR 仍由现有 GNU 解析去掉。CRLF 的 JSON 文本可以解析。`result.manifest` 就是 `-`，不改写成临时路径。不新增清单格式，不从 stdin 逐行读路径，不设容量上限。
- 空 stdin、只有空白，或内容不是合法 JSON envelope / GNU 校验和行 → 与空文件、坏文件一样：`invalid_manifest` / **3**，`result=null`。合法的空 `files`（或省略 `files`）JSON 清单与文件入口相同：不核对任何条目，缺省退出码 **0**。
- stdin 或清单文件在读完前发生真实读取失败（流 `badbit`，或尚未 EOF 就失败）→ `io_error` / **1**，`result=null`。已经读到的前缀即使本身能解析成合法清单，也不得当成成功。打开文件失败仍是 `permission_denied` / **5**，与读到一半失败区分开。
- **`--exclude <glob>`（v0.8）** 只能与 `--strict` 同用，只过滤「根下多出来的文件」扫描，匹配规则与 §2.4 相同。清单里已收录的条目照常打开并核对，不因路径匹配而跳过。被排除的多余文件不出现 `status=extra`；命中的目录不进入 extra 扫描。不带 `--strict` 传 `--exclude` → 退出码 **2**（`usage_error`），进入 I/O 前：此时清单路径不存在也是 **2**，不是 **4**。不带 `--strict` 时即便 pattern 本身非法，也先按这条用法错误拒绝。带 `--strict` 时，空模式或非法 glob → **3**（`invalid_exclude`），进入 I/O 前。缺值 → **2**。不传 `--exclude` 时 `--strict` 与 v0.7.3 相同。

### 2.6 `duplicates <root>` — 按内容哈希聚合重复普通文件

递归收集 `root` 下普通文件，按内容哈希聚成组；**只输出哈希命中不少于 2 条路径的组**。保留原文件，不删除，也不建立硬链接。

```bash
hashx duplicates samples/fixtures/tree
# → 夹具各文件内容互异：stdout 空
# → stderr: (空)
# → 退出码 0
```

规则：

- 恰好一个 `root` 参数，缺/多 → 退出码 **2**。`root` 不存在 → **4**；无权限 → **5**；空字符串 → **3**。
- 遍历规则与**缺省** `manifest` 相同：只收录普通文件；文件符号链接跟随目标内容，相对 path 用链接路径；**不跟随**目录符号链接 / Windows junction（遇到时 stderr 警告、计入部分失败、退出码 **1**，不进入其子树）。**不提供 `--follow`**（v0.5 不把 `--follow` 接到 `duplicates`：缺省不跟随已能在本树内按内容聚合；跟随会把链接词法路径与目标路径算成「重复」，不是本版目标）。
- `root` 为普通文件时无法构成重复组：`groups` 为空，退出码 **0**。`root` 为其它非目录（含非普通文件及其符号链接）时同样不打开、`groups` 为空、退出码 **0**。目录内非符号链接的非普通文件仍跳过。目录内指向 FIFO、socket、字符设备或块设备的符号链接，在 size 分桶之前判定：普通模式与 `--quick` 都写入 `errors`（`invalid_input`），退出码 **1**，不打开。该链接 size 是否唯一都不漏报。
- 缺省算法与 `hash` 子命令一致：`sha256`。`-a/--algorithm` 全局可用，含 `blake3`。
- **`--quick`（仅 `duplicates`，kebab-case）**：先拒绝目录内指向非普通文件的符号链接，再按 `stat` size 给其余普通文件分桶；**仅当同一 size 的普通文件不少于 2 个时才对这些文件做内容哈希**。size 唯一的普通文件不哈希、不进入任何组。size 不同则内容必不同，故 `--quick` 与缺省的最终 `groups` 一致；差异仅在于少做哈希。已确认为普通文件之后，`stat` size 失败仍记 `errors[]`（`io_error`）。指向非普通文件的符号链接走 `invalid_input`，不进入 size 分桶。
- 成组规则：同一算法下内容哈希相同且路径数 ≥ 2。独一份哈希（含全部文件内容互异）**不出现在输出中**。两个空文件内容相同，构成一组。
- 硬链接：按打开后的字节聚合（同一内容进同一组）；**不**把硬链接写成去重手段，不改磁盘。
- 路径：相对 `root`、`/` 分隔、不带前导 `./`。组内路径按 UTF-8 字节序升序。组间按 `hash` hex 字节序升序。保证跨平台可复现。
- 人类轨：每组一块——第一行小写 hex，随后每行一条路径；组与组之间空一行。无重复组时 stdout 为空。`-q` 仍打印各组（结果本身），不打印 stderr 合计。`-v` 在 stderr 打印 `groups=<n> algorithm=sha256 root=...`。
- JSON `command` 恒为 `duplicates`。`result.groups[].hash` 为小写 hex；`result.groups[].paths` 为字符串数组。
- **无重复组 → 退出码 0**，JSON `groups` 为 `[]`（不是退出码 1）。本命令是列举，不是「有重复则为否」的检查命令；有重复组时同样退出码 **0**（顶层 I/O 失败或遍历部分失败除外）。
- 深层子项无权限：跳过、stderr 警告、不进入组、最终退出码 **1**（部分失败），JSON `errors[]` 记录（与 `manifest` 一致）。无法列出的深层目录同样记入 `errors`（`permission_denied`），不能成功返回空的 `groups`。顶层 root 无法列出时仍是退出码 **5**。
- **`--exclude <glob>`（v0.8）** 与 §2.4 同一组规则，可重复。被排除的文件不参与 size 分桶，也不做内容哈希；命中目录整棵剪枝。`--quick` 同样适用。空模式或非法 glob → **3**，进入 I/O 前。缺值 → **2**。不往 `result` 写入 `exclude` 字段。不传 `--exclude` 时与 v0.7.3 相同。

### 2.7 `diff <root-a> <root-b>` — 按相对路径与内容哈希比较两棵目录树

离线形式 `diff --manifests [--renames] <旧清单> <新清单>` 见上文 v0.14.0。以下为直接比较目录的规则。

递归收集两侧普通文件，按相对路径对齐后比较内容哈希。检查/比较类命令：无差异退出 **0**，有差异退出 **1**。两侧目录只读，不删除或同步文件。

```bash
hashx diff samples/fixtures/tree samples/fixtures/tree
# → stdout 空
# → 退出码 0
```

规则：

- 恰好两个路径参数，缺/多 → 退出码 **2**。任一侧空字符串 → **3**。任一侧顶层不存在 → **4**；顶层无权限 → **5**。
- 遍历规则与**缺省** `manifest` 相同：只收录普通文件；文件符号链接跟随目标内容，相对 path 用链接路径；**不跟随**目录符号链接 / Windows junction（遇到时 stderr 警告、计入部分失败、退出码 **1**，不进入其子树）。**不提供 `--follow`**（v0.6 不把 `--follow` 接到 `diff`）。两侧各自 `walk_manifest(..., follow=false)`。读文件是 I/O。任一侧顶层路径是非普通文件（或指向非普通文件的符号链接）→ `invalid_input` / **3**，不打开，fail-fast。
- `root` 为普通文件时与缺省 `manifest` 相同：该侧清单仅含该文件一条（`path` 为文件名）。
- 分类（相对各自 root、`/` 分隔、不带前导 `./`）：
  - **added**：路径只在 right
  - **removed**：路径只在 left
  - **changed**：两侧都有且内容哈希不同
  - 哈希失败的路径不进入三类列表，只进 `errors[]`
- 路径与 `changed[]` 均按 UTF-8 字节序升序，保证跨平台可复现。
- 人类轨：仅输出非空组。组头一行 `added` / `removed` / `changed`，随后每行一条相对路径（changed 组人类轨只列路径，哈希在 JSON）。组与组之间空一行。无差异时 stdout 为空。`-q` 仍打印这些组（结果本身），不打印 stderr 合计。`-v` 在 stderr 打印 `added=<n> removed=<n> changed=<n> algorithm=sha256 left=... right=...`。
- JSON `command` 恒为 `diff`。`result.left` / `result.right` 为用户输入原样。`changed[]` 为 `{ path, left_hash, right_hash }`，hex 小写。
- **无差异 → 退出码 0**（三类皆空且无遍历失败）。**有差异 → 退出码 1**（检查类，结果为「否」），顶层 `error.code="not_equal"`。仅遍历跳过、三类皆空 → 退出码 **1**，`error.code="partial_failure"`。有差异且有跳过时仍为 **1**，顶层 `not_equal`（`errors[]` 仍在 result）。
- 顶层 fail-fast（2/3/4/5）时 `result=null`。左侧先判定；左侧 3/4/5 时不走右侧。
- **`--exclude <glob>`（v0.8）** 两侧都按 §2.4 的同一组规则排除后再分类。只存在于被排除子树里的路径不产生 added / removed / changed。空模式或非法 glob → **3**，进入 I/O 前。缺值 → **2**。不传 `--exclude` 时与 v0.7.3 相同。

### 2.7.1 `completion <bash|zsh|pwsh>` 与 `man` — 静态工件

- `hashx completion bash|zsh|pwsh` 输出内嵌静态脚本；恰好一个 shell，缺参或未知 shell → **2**。`hashx man` 输出静态 roff，多余参数 → **2**。
- stdout 使用二进制模式，统一 LF、无 CR；不读业务文件、不写盘、不安装 shell profile 或 man-db。
- 工件拒绝 `--json`、算法和数据选项（含 `--progress`）→ **2**；quiet/verbose/no-color 不改变静态文本。
- 补全按命令覆盖全部八子命令及短/长 flag；算法值 `md5 sha1 sha256 sha512 blake3`，shell 值 `bash zsh pwsh`。文件名不能因空格或引号拆开。man 包含全部命令面、退出码表和示例。
- v0.12.1：仅消费光标前的上下文；选项值优先于命令识别，即使值为 `completion` / `man` / `hash` 或以 `-` 开头，也不改变命令。已识别命令后的路径不重新识别为命令；`completion` 仅补一个 shell 参数，`man` 不补路径；未知枚举不回退文件候选。
- `-a` / `--algorithm` 接受空前缀、分离值、`-ash`、`--algorithm=sh`；Bash 还处理默认 `COMP_WORDBREAKS` 将 `=` 分为独立词或值前缀的形态，只能由其所属选项决定值类型。`--root` / `--files-from` / `--files0-from` 为路径值，支持分离与等号附着；`--exclude` 为字面 glob 输入，不误荐命令、算法或路径。
- 参数结束符 `--` 后不再解释选项（正在等待选项值时的 `--` 仍是该值）；数据命令补字面路径，工件命令仍按位置参数个数补全。通用展示选项只在未结束的选项上下文提供；工件命令不推荐数据选项。
- 路径保留空格、单引号、换行、Unicode、`$`、反引号及通配符等字节；Bash 用带引号 glob 与数组保留候选，PowerShell 用字面路径枚举和单引号转义插入，不执行表达式、变量展开或命令替换。家目录只安全展开 `~/`（Bash 另支持账户数据库中的 `~user/`、`~+/`、`~-/`），不使用 eval，不读取 profile、不自动安装。zsh 采用原生补全接口处理引用和文件路径，审查相同的值/命令/结束符语义，未实跑时明确标注。

### 2.7.2 `--progress` — 只读哈希进度

- 只在 stderr TTY 且非 quiet 时以单行 `\r` 刷新，最多 10 Hz；形态为 `[已完成文件数/总数] 已读字节/总字节 (百分比) 当前相对路径`。
- 总量来自哈希前 stat/遍历结果；`duplicates --quick` 只计需要哈希的桶。不改变哈希、处理顺序或错误语义。取总量失败不制造业务错误。
- stdin 内容、`verify -` 或总量未知时只显示已读字节，不编造百分比。文件增长时百分比不超过 100%。路径控制字符转为单行安全文本。
- 结束、错误或任何其它 stderr 诊断之前清掉已有进度行；失败也清行，不能交错。非 TTY 或 quiet 不写控制字节。
- core 只暴露终端无关的回调（已读字节、已完成文件数/总数、可选总字节和当前路径），不依赖 CLI11、不判断 TTY；绘制、节流和 TTY 检测位于 cli/output，可注入假 TTY、时钟和 stderr。

### 2.8 stdin

| 场景 | 行为 |
|------|------|
| `hash -` | ✅ 哈希 stdin **内容**（字节流） |
| `compare` 一侧为 `-` | ✅ 该侧读 stdin 内容 |
| `verify` 的清单参数精确为 `-` | ✅ 读 stdin **清单字节**到 EOF，再按 §2.5 核对。`./-` 仍是文件 |
| `hash --files-from -` | ✅ 从 stdin 逐行读**路径清单**（v0.10），见 §2.2。只有 `--files-from` 的值精确为 `-` 时才这样解释；位置参数 `-` 仍是内容 |
| `hash --files0-from -` | ✅ 从 stdin 按 NUL 分隔读**路径清单**（v0.11），见 §2.2。二进制读到 EOF，必须以 NUL 结尾 |
| `manifest` / `duplicates` / `diff` 的 `-` | ❌ 不做 |

`verify -` 不是 conventions §4 的「`-` 表示路径列表」；路径列表只走显式 `hash --files-from -` 或 `hash --files0-from -`，不与 `hash -` 的内容语义冲突。JSONL 批处理 envelope 也不出现。见 §6。

### 2.9 示例即契约（`--help` 内嵌，每条都有对应测试）

`--help`（根命令或相应子命令）至少包含下列可运行示例。路径使用仓库夹具 `samples/fixtures/tree`（`samples/generate.ps1` 幂等生成）。`src/main.cpp` 内容固定为 `int main() { return 0; }\n`（LF，无 BOM），SHA-256 为 `deac66ccb79f6d31c0fa7d358de48e083c15c02ff50ec1ebd4b64314b9e6e196`，BLAKE3 为 `6c84de2fc78eac3b43babff520ef5cd691037576e0169a0d14dfd93ad91acd62`。**示例即契约**：测试跑真实命令行，断言退出码、人类轨列格式与 JSON 字段形状；该夹具文件的摘要可写死（生成器保证字节稳定）。

示例 1 — 单文件哈希（默认 sha256）：

```bash
hashx hash samples/fixtures/tree/src/main.cpp
# → stdout: deac66ccb79f6d31c0fa7d358de48e083c15c02ff50ec1ebd4b64314b9e6e196  samples/fixtures/tree/src/main.cpp
# → 退出码 0
```

示例 2 — 两文件比较（相同）：

```bash
hashx compare samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
# → stdout: equal
# → 退出码 0
```

示例 3 — JSON 机器轨：

```bash
hashx hash --json samples/fixtures/tree/src/main.cpp
# → stdout: 单个 JSON envelope（§4.1），result.files[0].hash 为上列 hex，size 为 25
# → 退出码 0
```

示例 4 — 目录清单 + 核对（两条命令组成闭环；`--help` 可写成注释中的两行）：

```bash
hashx manifest samples/fixtures/tree --json
hashx verify tree.hashes.json
```

测试中：先 `manifest --json` 捕获 stdout 写入临时文件，再 `verify` 该临时文件，断言全 `match`、退出码 0。不把临时清单提交进仓库。

示例 5 — GNU 两空格清单核对（与 `sha256sum -c` 同行格式；`--help` 可写成注释中的两行）：

```bash
hashx hash samples/fixtures/tree/src/main.cpp
hashx verify sums.txt
```

测试中：把示例 1 的人类轨 stdout（两空格行）写入临时 `sums.txt`，再 `verify`，断言 `OK`、退出码 0。另测 `*` 标记行与 JSON envelope 回归。

示例 6 — `compare --fast`（size 不同短路）：

```bash
hashx compare --fast samples/fixtures/tree/src/main.cpp samples/fixtures/tree/docs/README.md
# → stdout: not equal
# → 退出码 1
```

示例 7 — `verify --strict`（根下多出清单未收录的普通文件也失败）：

```bash
hashx verify --strict tree.hashes.json
# → 清单条目均 match 且无多余文件时退出码 0
# → 根下多出未收录普通文件时该路径 FAILED，退出码 1
```

测试中：在临时目录生成清单后写入一个未收录普通文件，不加 `--strict` 断言退出码 0；加 `--strict`（必要时 `--root` 限定该临时目录）断言退出码 1、JSON `status=extra`。不把临时清单与多余文件提交进仓库。

示例 8 — `manifest --follow`（跟随目录链接进入目标）：

```bash
hashx manifest --follow samples/fixtures/links
# → 跟随 junction-to-target（及若存在的目录 symlink）进入目标并收录词法相对路径
# → 缺省不加 --follow 时不进入目录链接（v0.3 兼容）
```

测试中：夹具或临时 junction/symlink 存在时断言 `--follow` 清单含链接下文件、缺省不含；临时树构造兄弟 DAG（两链接指向同一目标）断言两条路径均收录且无 `symlink_loop`；构造指向祖先的环断言 `errors[].code=symlink_loop`、stderr 警告、退出码 1、遍历终止。Windows 造不出链接则 skip 并注明。

示例 9 — `duplicates`（夹具 tree 无重复组）：

```bash
hashx duplicates samples/fixtures/tree
# → stdout 空
# → 退出码 0
```

测试中：跑真实命令行，断言退出码 0、stdout 空；`--json` 时 `command=duplicates`、`groups` 为 `[]`、`ok=true`。

示例 10 — `duplicates --quick`（先按 size 分桶）：

```bash
hashx duplicates --quick samples/fixtures/tree
# → 与缺省相同：无同内容组时 stdout 空、退出码 0
```

测试中：对夹具断言 `--quick` 与缺省均为退出码 0、`groups` 空。另用临时目录写入两份相同内容的普通文件（不提交进仓库），断言人类轨「hex 一行 + 随后路径」、JSON `groups[].hash` 与 `groups[].paths`（路径 UTF-8 字节序）；再加一个不同 size 的文件后 `--quick` 仍只报那一组。

示例 11 — `diff` 无差异（夹具 tree 对自身）：

```bash
hashx diff samples/fixtures/tree samples/fixtures/tree
# → stdout 空
# → 退出码 0
```

测试中：跑真实命令行，断言退出码 0、stdout 空；`--json` 时 `command=diff`、`added`/`removed`/`changed` 均为 `[]`、`ok=true`。

示例 12 — `diff` 有差异（临时两棵树仅一文件不同）：

```bash
hashx diff left-tree right-tree
# → 人类轨出现 `added`（或 `removed`/`changed`）分组与该相对路径
# → 退出码 1
```

测试中：临时目录构造两棵树（不提交进仓库），共享同名同内容文件，右侧多一个普通文件；断言退出码 1、人类轨含 `added` 与该路径；`--json` 时 `command=diff`、`ok=false`、`error.code=not_equal`、`added` 含该路径。另测同路径不同内容 → `changed` 带 `left_hash`/`right_hash`；左侧多文件 → `removed`。

示例 13 — `hash --algorithm blake3`（夹具 main.cpp）：

```bash
hashx hash --algorithm blake3 samples/fixtures/tree/src/main.cpp
# → stdout: 6c84de2fc78eac3b43babff520ef5cd691037576e0169a0d14dfd93ad91acd62  samples/fixtures/tree/src/main.cpp
# → 退出码 0
```

测试中：跑真实命令行，断言退出码 0、人类轨 hex 小写两空格行；`--json` 时 `algorithm` 为 `blake3`、`files[0].hash` 为上列 hex。不传本 flag 时缺省仍为 sha256（v0.6 兼容）。另测 GNU 64 hex 清单不加 flag 仍按 sha256 核对；同一 GNU 行加 `--algorithm blake3` 以 blake3 核对（消歧，不是退出码 2）；JSON envelope `algorithm=blake3` 与 `--algorithm sha256` → 退出码 2。

示例 14 — `manifest --exclude`（目录命中则剪枝）：

```bash
hashx manifest --exclude "docs" samples/fixtures/tree
# → docs/ 整棵子树不进清单；src/ 与 build/ 仍在
# → 退出码 0
```

测试中：`--json` 断言 `schema` 仍为 `hashx/manifest/v1`，无 `exclude` 键，`files[]` 仍只有 `path` / `size` / `hash`；含 `src/main.cpp`，不含 `docs/` 前缀。另在临时目录覆盖多条 `--exclude`、`*` 不跨 `/`、大小写敏感、`\` 归一、扫描根与顶层单文件不被排除、目录剪枝后不再报目录链接。

示例 15 — `duplicates --exclude`：

```bash
hashx duplicates --exclude "build" samples/fixtures/tree
# → stdout 空
# → 退出码 0
```

测试中：夹具无重复组，断言退出码 0、stdout 空、JSON `groups` 为 `[]`。另在临时目录放两份相同内容，以及被排除子树里的第三份相同内容，断言该第三份不进组；`--quick` 与缺省的 `paths` 一致。

示例 16 — `diff --exclude`（两侧同一组规则）：

```bash
hashx diff --exclude "docs" samples/fixtures/tree samples/fixtures/tree
# → stdout 空
# → 退出码 0
```

测试中：夹具对自身断言退出码 0、stdout 空。另在临时两棵树里，被排除目录中的只在一侧出现的文件不产生 added/removed；未被排除的差异仍报告。

示例 17 — `verify --strict --exclude`（只过滤 extra）：

```bash
hashx verify --strict --exclude "*.bin" tree.hashes.json
# → 清单内匹配 *.bin 的条目仍核对
# → 根下多出的 *.bin 不报 extra；其它多余普通文件仍 FAILED
```

测试中：临时目录先生成清单（含 `noise.bin`），再写入未收录的 `extra.bin` 与 `extra.txt`。`--strict --exclude "*.bin"` 时 `noise.bin` 仍为 `match`，`extra.bin` 不出现，`extra.txt` 为 `status=extra`，退出码 1。只剩被排除的多余文件时退出码 0。

示例 18 — `verify -`（stdin 清单，与文件同一套核对）：

```bash
hashx manifest samples/fixtures/tree --json | hashx verify -
# → 生产者退出码 0，消费者 stdout 每文件一行 OK，消费者退出码 0
# → --json 时 result.manifest 为 "-"
```

测试中：先跑 `manifest --json`，断言生产者退出码 0，再把其 stdout 原样交给 `verify -`，断言消费者退出码 0。另测 GNU stdin、BOM/CRLF、空/坏输入、`./-` 文件，以及生产者失败时两个退出码都要检查。

示例 19 — `hash --files-from`（路径清单文件）：

```bash
hashx hash --files-from paths.txt
# paths.txt 每行一个路径，相对当前工作目录
# → stdout: 按清单顺序每条一行 <hex>  <记录原文>，重复记录重复输出
# → 退出码：各条目最大值
```

测试中：临时目录写清单（含中文、首尾空格、`-` 开头文件名与重复记录），cwd 设为临时目录，断言输出顺序、路径原文与摘要等于逐个位置参数 `hash` 的结果；另以不同 cwd 证明相对路径按 cwd 而非清单目录解析。

示例 20 — `hash --files-from -`（stdin 是路径清单）：

```bash
echo samples/fixtures/tree/src/main.cpp | hashx hash --files-from -
# → stdout: deac66ccb79f6d31c0fa7d358de48e083c15c02ff50ec1ebd4b64314b9e6e196  samples/fixtures/tree/src/main.cpp
# → 退出码 0
```

测试中：stdin 以原始字节写入清单（含 CRLF、BOM），断言与文件清单同一结果；同时断言 `hash -` 仍哈希 stdin 内容字节，清单记录 `-` → 3，`./-` 为普通文件。

示例 21 — `hash --files0-from`（NUL 分隔路径清单文件）：

```bash
hashx hash --files0-from paths0.txt
# paths0.txt 为严格 UTF-8，每条路径后跟 NUL，文件以 NUL 结尾
# → stdout: 按清单顺序每条一行 <hex>  <记录原文>
# → 退出码：各条目最大值
```

测试中：临时目录写入以 NUL 结尾的清单（含重复记录），cwd 设为该目录，断言顺序、路径原文与摘要。另换 cwd，证明相对路径按 cwd 解析。缺少末尾 NUL 时退出码 3、`result=null`，已写好的前缀一条都不哈希。

示例 22 — `hash --files0-from -`（stdin 是 NUL 分隔路径清单）：

```bash
printf '%s\0' samples/fixtures/tree/src/main.cpp | hashx hash --files0-from -
# → stdout: deac66ccb79f6d31c0fa7d358de48e083c15c02ff50ec1ebd4b64314b9e6e196  samples/fixtures/tree/src/main.cpp
# → 退出码 0
```

测试中：把带末尾 NUL 的路径字节写入 stdin（不经会截断 NUL 的文本管道），断言退出码 0 与示例 1 同一摘要。Windows 另用含 `0x1A` 的二进制 stdin，证明未在 Ctrl+Z 处截断。

示例 23–25 — 交互工件与 opt-in 进度：

```bash
hashx completion bash
hashx man
hashx hash --progress samples/fixtures/tree/src/main.cpp
```

测试分别断言 LF 静态工件、命令树覆盖，以及进度不改变示例 1 stdout；另覆盖 zsh/pwsh、未知 shell → 2 和工件 `--json` → 2。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填 hashx 触发场景，不改写 0–5/124 的含义。

| 退出码 | 含义 | hashx 触发场景 |
|--------|------|----------------|
| 0 | 成功 | 静态 `completion` / `man`；`hash`/`manifest` 全部条目成功（含 `--files-from` / `--files0-from`）；`compare` 内容相等；`verify` 全部 match（`--strict` 时且无 extra）；`duplicates` 遍历完成（无论 `groups` 是否为空）；`diff` 两棵树无差异且无遍历失败 |
| 1 | 一般性失败 / 结果为否 | `compare` 内容不等；`diff` 存在 added/removed/changed；`verify` 存在 mismatch/missing/error/extra；读取清单（含 `verify -`、`hash --files-from`、`hash --files0-from`）中途失败（`io_error`，`result=null`）；`hash`/`manifest`/`duplicates`/`diff` 部分失败（多文件中有失败，或遍历跳过） |
| 2 | 用法错误 | 工件缺参/多参/未知 shell 或传 `--json`/数据选项；未知子命令/flag、缺少必需参数、`--algorithm` 非法值、`verify --algorithm` 与清单不一致、`compare` 两个 `-`、零路径的 `hash`、`hash`/`compare` 传 `--exclude`、`--exclude` 缺值、`verify` 不带 `--strict` 传 `--exclude`；`--files-from` / `--files0-from` 缺值、重复、彼此混用或与位置路径混用，或其它子命令传入它们 |
| 3 | 输入无效 | 对目录做 `hash`/`compare`（`is_directory`）；对 FIFO、socket、字符/块设备等非普通文件（含符号链接目标）做 `hash`/`compare`，或将其作为顶层 `manifest`/`diff` 根、`verify` 清单路径（`invalid_input`，不打开）；清单 JSON 无法解析、schema 不符、字段类型无效，或 JSON `files[].path` 不是非空相对路径，或 GNU 行无法解析（`invalid_manifest`），严格核对的根不是目录或 `manifest --json` 无法无损写入路径（`invalid_input`）；路径参数为空字符串；`hash --files-from` 清单为空、含空记录 / 非法 UTF-8 / NUL / 裸 CR / 记录 `-`；`hash --files0-from` 清单为空、含空记录 / 非法 UTF-8 / 缺少末尾 NUL / 记录 `-`；任一路径清单是目录、非普通文件、指向它们的链接（`invalid_input`，不哈希任何条目）；`--exclude` 空模式或 glob 语法非法（`invalid_exclude`；`verify` 不带 `--strict` 时不先走到这条，见 §2.5） |
| 4 | 资源不存在 | **顶层**目标不存在：`hash` 唯一路径不存在；`compare`/`diff` 任一侧不存在；`manifest`/`duplicates` 的 root 不存在；`verify` 的清单文件、严格核对的根目录或 `hash --files-from` / `--files0-from` 路径清单不存在（含悬空符号链接） |
| 5 | 权限不足 | 顶层目标（或清单文件、两种路径清单）无权限读取，或严格核对时无权列举根目录。可访问符号链接指向不可搜索目录中的清单也是 **5** |
| 10-63 | 工具自定义 | 暂无占用（v0.1 不占用自定义段） |
| 124 | 超时 | 预留（v0.1 无超时控制，此码不会出现） |

v0.12.1 实际可能出现的退出码：**0、1、2、3、4、5**（10–63 与 124 不出现）。命中 `--exclude` 本身不产生新退出码。`verify -`、`hash --files-from` 与 `hash --files0-from` 不新增退出码。用法错误的 JSON `command` 见 §4.1，不改变本表。

报错策略：

- **`hash` 多文件**：continue，最终退出码 = 各条目退出码的最大值。仅当**恰好一个**路径且该路径不存在/无权限时，整次命令直接 4/5（与「最大值」一致）。JSON 始终带 `result.files`（失败条目 `ok=false`）。`--files-from` / `--files0-from` 清单通过后与位置参数完全相同；清单本身失败（不存在 / 无权限 / 非普通文件 / 格式无效 / 读中途失败）则顶层 fail-fast，`result=null`，人类轨 stdout 为空，不哈希任何条目。
- **`compare` / `manifest` 的 root / `duplicates` 的 root / `diff` 任一侧 root / `verify` 的清单文件**：顶层 fail-fast，`result=null`。`verify -` 的真实读取失败同样是顶层 fail-fast（`io_error` / **1**，`result=null`），即使已读前缀能解析也不进入核对。
- **`manifest`/`duplicates`/`diff` 深层**与 **`verify` 各条目**：收集后给出汇总；verify 条目失败不中止后续条目（要一次看清全部 FAILED）。`diff` 有差异时仍给出完整三类列表。
- 用法/输入错误（2/3）发生在 I/O 之前，`result=null`。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。成功路径和已进入业务的失败，`command` 为子命令名（`hash` / `compare` / `manifest` / `verify` / `duplicates` / `diff`）。用法错误时：CLI11 已识别唯一子命令则用该名字；尚未识别则为 `hashx`。判定来自 CLI11 的 `parsed_subcommands_`，不扫描 argv。

成功示例（对应 §2.9 示例 3）：

```json
{
  "tool": "hashx",
  "version": "0.14.4",
  "command": "hash",
  "ok": true,
  "result": {
    "algorithm": "sha256",
    "files": [
      {
        "path": "samples/fixtures/tree/src/main.cpp",
        "size": 25,
        "hash": "deac66ccb79f6d31c0fa7d358de48e083c15c02ff50ec1ebd4b64314b9e6e196",
        "ok": true,
        "error": null
      }
    ]
  },
  "error": null
}
```

出错示例 — 单文件不存在（退出码 4）：

```json
{
  "tool": "hashx",
  "version": "0.14.4",
  "command": "hash",
  "ok": false,
  "result": {
    "algorithm": "sha256",
    "files": [
      {
        "path": "does-not-exist.bin",
        "size": null,
        "hash": null,
        "ok": false,
        "error": { "code": "not_found", "message": "路径不存在：does-not-exist.bin" }
      }
    ]
  },
  "error": { "code": "not_found", "message": "路径不存在：does-not-exist.bin" }
}
```

`compare` 内容不等（退出码 1，`ok=false`，`result` 保留两侧摘要）：

```json
{
  "tool": "hashx",
  "version": "0.14.4",
  "command": "compare",
  "ok": false,
  "result": {
    "algorithm": "sha256",
    "left": { "path": "a.bin", "size": 10, "hash": "..." },
    "right": { "path": "b.bin", "size": 12, "hash": "..." },
    "equal": false
  },
  "error": { "code": "not_equal", "message": "文件内容不一致" }
}
```

用法错误（退出码 2）形状：`ok=false`，`result=null`，`error.code="usage_error"`。`command` 是 CLI11 已识别的唯一子命令；六个子命令的缺参数、未知 flag，以及 `hash` 上 `--files-from` / `--files0-from` 的缺值、重复、互斥，都算已识别。根上没有子命令、未知命令，或这两个清单 flag 出现在子命令之前，`command` 为 `hashx`。不把选项值或路径当成子命令，即使它们的名字恰好是 `hash` / `compare` / `manifest` / `verify` / `duplicates` / `diff`。这条失败不进入业务回调，不打开文件，不读 stdin。`--json` 在子命令前或后（作为独立 flag）结果相同。人类轨仍只写 stderr，stdout 为空。

> **定稿决策**：`hash` 即使失败也保留 `result.files`，便于脚本一次拿到每个路径的状态；`compare` 在「已完成两次哈希」时保留 `result`（含 `equal=false`）；`diff` 在「已完成两侧遍历」时保留 `result`（含三类列表），与 whichx/sizex「部分失败时 result 仍可读」一致。仅 fail-fast（用法错误、compare/diff 缺文件、manifest root 不存在、清单文件不存在）时 `result=null`。

### 4.2 各子命令 result schema

**`hash`** — `result`：

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `algorithm` | string | 否 | 小写规范名 |
| `files` | array | 否 | 与命令行路径或清单记录同序（含 `-`；`--files0-from` 的路径可含 CR/LF） |

`files[]`：`path`（string）、`size`（int64，失败时 `null`）、`hash`（小写 hex，失败时 `null`）、`ok`（bool）、`error`（`{code,message}` 或 `null`）。

**`compare`** — `result`：

| 字段 | 类型 | 说明 |
|------|------|------|
| `algorithm` | string | 小写规范名 |
| `left` / `right` | object | `{ path, size, hash }`。未传 `--fast` 时两侧均已哈希，`hash` 为小写 hex。`--fast` 因 size 不同跳过哈希时 `hash` 为 `null`，`size` 仍在。 |
| `equal` | bool | 与退出码 0/1 同源 |

**`manifest`** — `result`（此对象即清单载荷，`verify` 从 envelope 取出）：

| 字段 | 类型 | 说明 |
|------|------|------|
| `schema` | string | 默认 `hashx/manifest/v1`，传 `--directories` 时为 `hashx/manifest/v2` |
| `directory_count` / `directories` | integer / array | 仅 v2，目录条数与按 UTF-8 字节序排列的相对路径数组 |
| `algorithm` | string | 小写规范名 |
| `root` | string | 用于 `verify` 拼接的根：目录输入时为该目录路径；单文件时为父目录（无父路径则为 `"."`），**不是**把输入路径原样回显 |
| `file_count` | integer | `files` 长度 |
| `files` | array | `{ path, size, hash }`，path 为 `/` 相对路径，已排序 |
| `errors` | array | 跳过项 `{ path, code, message }`，无则 `[]` |

**`verify`** — `result`：

| 字段 | 类型 | 说明 |
|------|------|------|
| `algorithm` | string | 来自清单 |
| `manifest` | string | 清单参数原样。文件路径保持用户输入；stdin 时为 `-` |
| `root` | string | 实际用于拼接的 root（含 `--root` 覆盖后） |
| `checked` / `matched` / `mismatched` / `missing` / `errored` / `extra` | integer | 计数。`checked` 计清单条目及严格扫描错误（不含 extra）；`extra` 仅 `--strict` 时可能非 0，缺省为 0 |
| `files` | array | `{ path, status, expected, actual, error }` |
| `directories` | array | 仅 v2，`{ path, status, error }`，状态及错误含义同文件，目录类型不符为 `error` |

`status`：`match` · `mismatch` · `missing` · `error` · `extra`。`expected`/`actual` 在 match/mismatch 时为 hex，missing/error/extra 时 `actual` 为 `null`；extra 时 `expected` 亦为 `null`。大小不符时 `error.code` 为 `size_mismatch`。`error` 在 `status=error` 或 `status=extra` 时非 null（extra 的 `error.code` 恒为 `"extra"`）。

**`duplicates`** — `result`：

| 字段 | 类型 | 说明 |
|------|------|------|
| `algorithm` | string | 小写规范名 |
| `root` | string | 用户输入的 root（原样回显） |
| `quick` | bool | 是否传入 `--quick` |
| `group_count` | integer | `groups` 长度 |
| `groups` | array | `{ hash, paths }`；仅含路径数 ≥ 2 的组；组按 `hash` 字节序，`paths` 按 UTF-8 字节序 |
| `errors` | array | 跳过项 `{ path, code, message }`，无则 `[]` |

无重复组时 `groups` 为 `[]`、`group_count` 为 0、退出码 0（顶层失败除外）。顶层 fail-fast（2/3/4/5）时 `result=null`。

**`diff`** — `result`（离线时两侧参数为清单路径，新增字段见 v0.14.0）：

| 字段 | 类型 | 说明 |
|------|------|------|
| `algorithm` | string | 小写规范名 |
| `left` / `right` | string | 用户输入的两侧 root（原样回显） |
| `added` | array | 只在 right 的相对路径字符串，UTF-8 字节序 |
| `removed` | array | 只在 left 的相对路径字符串，UTF-8 字节序 |
| `changed` | array | `{ path, left_hash, right_hash }`；hex 小写；按 `path` UTF-8 字节序 |
| `errors` | array | 跳过项 `{ path, code, message }`，无则 `[]` |

无差异时三类数组均为 `[]`、退出码 0（顶层失败除外）。有差异时 `ok=false`、`error.code="not_equal"`、退出码 1，`result` 仍保留三类列表。顶层 fail-fast（2/3/4/5）时 `result=null`。

序列化：非 ASCII 路径原样 UTF-8，不 `\uXXXX` 转义（nlohmann-json 关闭 ASCII escaping）。人类轨与 JSON 轨共用同一 C++ 结构体（§7）。

### 4.3 错误码（error.code）

`usage_error` · `invalid_input` · `invalid_manifest` · `invalid_exclude` · `is_directory` · `not_found` · `permission_denied` · `not_equal` · `verify_failed` · `size_mismatch` · `partial_failure` · `io_error` · `extra` · `symlink_loop`

对应：

| code | 退出码 | 场景 |
|------|--------|------|
| `usage_error` | 2 | 非法 flag/参数组合；`hash`/`compare` 传 `--exclude`；`--exclude` 缺值；`verify` 不带 `--strict` 传 `--exclude`；`--files-from` / `--files0-from` 缺值、重复、彼此混用或与位置路径混用；`hash` 既无路径也无任一清单 flag |
| `invalid_input` | 3 | 空路径、`manifest --json` 的路径含非法 UTF-8；`hash --files-from` 或 `--files0-from` 清单内容无效，或清单路径不是普通文件；`hash`/`compare` 接到非普通文件（含符号链接目标）；顶层 `manifest`/`diff` 根或 `verify` 清单路径不是普通文件且不是目录 |
| `invalid_exclude` | 3 | `--exclude` 空模式或 glob 语法非法。进入 I/O 前，`result=null`。`verify` 未带 `--strict` 时先返回 `usage_error` |
| `invalid_manifest` | 3 | 清单不是支持的 v1 或 v2 envelope、字段类型无效、JSON `files[].path` 不是非空相对路径，或 GNU 校验和行无法解析（含路径中的 NUL 和 Windows 上的非法 UTF-8）。也包括失败清单、文件计数不符或缺少文件数组与必要字段 |
| `is_directory` | 3 | `hash`/`compare` 接到目录 |
| `not_found` | 4 | 顶层路径、清单文件或路径清单不存在（含悬空符号链接） |
| `permission_denied` | 5 | 顶层无权限。跟随可访问符号链接读取清单时，目标目录不可搜索（`EACCES`）也是此码 |
| `not_equal` | 1 | `compare` 内容不等；`diff` 存在 added/removed/changed |
| `verify_failed` | 1 | `verify` 存在未通过条目（含 extra 和扫描错误） |
| `size_mismatch` | 1 | 清单声明大小与实读字节数不同，条目状态为 `mismatch` |
| `partial_failure` | 1 | `hash` 多文件部分失败，或 `manifest`/`duplicates`/`diff` 深层跳过 |
| `io_error` | 1 | 读中途 I/O 错误（EIO 等）。清单文件、`verify -`、`hash --files-from` 或 `hash --files0-from` 路径清单在干净 EOF 之前失败时，顶层即此码，`result=null`；已读前缀能解析也不算成功。条目级读失败仍在 `files[].error` |
| `extra` | 1 | `--strict` 时清单未收录的多余普通文件（条目级 `files[].error.code`；顶层仍为 `verify_failed`） |
| `symlink_loop` | 1 | `manifest --follow` 时目录链接目标为当前 DFS 祖先（条目级 `errors[].code`；顶层仍为 `partial_failure`） |

`files[].error.code` 与顶层共用同一命名空间（`not_found` / `permission_denied` / `is_directory` / `invalid_input` / `io_error` / `extra`）。

## 5. 平台与编码规则

### 5.1 路径与 UTF-8

- 所有文本输入按 UTF-8 处理（conventions §4）。Windows 下进程入口将宽命令行转为 UTF-8；打开文件使用能容纳 Unicode 的 API（`std::filesystem` + 适当的 UTF-8 区域或 `_wfopen`）。
- Windows 同时接受 `/` 与 `\`（conventions §4）。清单内相对路径**恒为 `/`**。
- 长路径 `>260`：必要时加 `\\?\` 前缀；测试须有显式用例（§8.3）。
- 输出回显：`hash`/`compare` 的 `path` 用用户输入原样；`manifest`/`verify`/`duplicates` 的相对 path 用规范 `/` 形式；`diff` 的 `left`/`right` 用用户输入原样，三类列表相对 path 用规范 `/` 形式。

### 5.2 流式读取

- 按块读取（实现建议 64 KiB，**非契约**，可调），喂给 OpenSSL EVP（md5/sha*）或 BLAKE3 C API 的 `blake3_hasher_update`；禁止为求哈希把整个文件读进内存。读文件是 I/O。
- 流式读取可限制处理大文件时的内存占用。

### 5.3 符号链接与 Windows 重解析点

- **文件符号链接**：`hash` / `compare` / `manifest` / `duplicates` / `diff` 跟随，哈希目标内容。
- **目录符号链接与 junction**：`hash`/`compare` 视为目录（拒绝）。`manifest` **缺省不跟随**，警告并记入 `errors`（`partial_failure`）。`--follow`/`-L` 时进入目标，用祖先链判环（Unix `dev+inode`，Windows 卷序列号+文件索引）；环记 `symlink_loop` 并跳过；兄弟 DAG 汇聚不是环。`duplicates` / `diff` **不跟随**目录链接（与缺省 `manifest` 相同），不提供 `--follow`。
- 非名字代理重解析点（DEDUP / WOF / CLOUD 等）：按普通文件读其打开后的字节（与 sizex.md §5.3 同一分类立场：不当目录链接跟随）。v0.1 不保证对所有 reparse tag 做精细分类测试，但不得把目录 junction 当文件哈希。FIFO、socket、字符设备、块设备不是这类重解析点：`is_regular_file` 为假时不打开（v0.7.2）。非名字代理重解析点若仍被判定为普通文件，则继续按普通文件读取。

### 5.4 二进制模式与 GNU 行格式

- **始终按二进制哈希**：任何平台都不把 CR/LF 互转。Windows 上不得用文本模式 `ifstream`。`verify -`、`hash --files-from -` 与 `hash --files0-from -` 同样在读取前把 stdin 设为二进制模式。行清单里的 CRLF 与 `0x1A` 原样交给解析器；NUL 清单里的 `0x1A`、CR、LF 也原样保留，不能在 Ctrl+Z 处截断。
- 人类轨 **输出**采用 GNU `sha256sum` 的「两空格」行，**不**写 `*` 二进制标记（我们没有 text 模式，星号没有信息量）。
- `verify` **输入**同时接受两空格与 ` *`（空格 + 星号），以便消费 `sha256sum` 默认二进制行。
- hex 字母小写输出；核对时大小写不敏感。

### 5.5 算法与摘要长度

| 规范名 | 摘要字节 | hex 长度 |
|--------|----------|----------|
| `md5` | 16 | 32 |
| `sha1` | 20 | 40 |
| `sha256` | 32 | 64 |
| `sha512` | 64 | 128 |
| `blake3` | 32 | 64 |

提供 MD5/SHA-1 仅为核对既有清单；默认仍 SHA-256。`blake3` 只用默认 32 字节输出，不做 XOF 可变长度。文档与 `--help` 不把 MD5 宣传为安全算法。GNU 行 64 hex 缺省推导为 `sha256`；与 `blake3` 的消歧见 §2.5。

## 6. 非目标

- ❌ 不做写盘（`-o`）、不做修改/删除文件，因此不做 `--dry-run`。
- ❌ 不做重复文件删除或硬链接去重写盘（`duplicates` 只列举，不改磁盘）。
- ❌ 不做把一侧目录同步到另一侧（`diff` 只报告，不改磁盘）。
- ❌ 不做文件监视（那是 watchfile）。
- ❌ 不做编码/换行转换（那是 encx）；不做「看文件头猜类型」（那是 headx）。
- ❌ 不做路径词法变换（那是 pathx）；不做体积统计（那是 sizex）。
- ❌ 不做 SHA-3 / CRC 等未列算法；不做 BLAKE3 XOF 可变输出长度。
- ❌ 不做 gitignore 式跨目录 `**`、默认黑名单或尊重 `.gitignore`。v0.8 只做可重复 `--exclude`（`path.Match`，见 §2.4）。显式目录结构见 v0.14.0。
- ❌ 路径列表只做 `hash --files-from`（v0.10，按行）与 `hash --files0-from`（v0.11，NUL 分隔且必须严格 UTF-8）。不做任意字节路径、递归 / 嵌套清单、清单内 glob / 变量展开、按清单目录解析相对路径；不接到其它子命令。路径列表不使用目录清单的 v1 或 v2 格式。
- ❌ 不做 GNU 反斜杠转义文件名；不做 BSD `SHA256 (file) = hex` 格式。
- ❌ 不做 AI 增强层（确定性哈希工具，conventions §12 对本工具不启用）。
- ❌ 不做写盘 `-o`（§10），不把工件安装进 shell profile / man-db。`verify -` 只读清单字节；两种 `hash` 路径清单只读、不输出到文件。`--follow` 仅 `manifest`，不接到 `hash`/`compare`/`verify`/`duplicates`/`diff`。不改依赖，不改 sizex，不提取公共库。

## 7. 架构

hashx 是 C++ 线首个工具。本节把 conventions §14（C# 四层）翻译为 **C++ 兄弟版**，并记录与 C#/Go 的差异，供将来固化跨语言分层。六子命令已按契约实现（`cli/` / `core/` / `output/`，未抽 `libs/`）。v0.2 在 `core/` 增加 GNU 校验和行解析。v0.3 在 `verify` 增加 `--strict` 多余文件扫描（不哈希 extra）。v0.4 在 `manifest` 增加 `--follow`/`-L` 与祖先链判环（`core/walk` + 平台 `dir_id`）。v0.5 在 `core/` 增加 `duplicates` 按哈希聚组（`--quick` 先按 size 分桶）。v0.6 在 `core/` 增加 `diff`：两侧缺省 `walk_manifest` 后按 path+hash 分类。v0.7 在 `core/` 增加 `blake3`：`digest_stream` 对 `Algorithm::Blake3` 走官方 C API，md5/sha* 仍 OpenSSL EVP；`verify` 对 GNU 64 hex 与显式 `--algorithm blake3` 做同长度消歧。v0.8 在 `core/glob.cpp` 复制 encx 的 `path.Match`，供 `manifest` / `duplicates` / `diff` / `verify --strict` 使用，不抽 `libs/`。v0.9 在 `core/stream_read` 把清单字节读到干净 EOF；`verify -` 与清单文件共用这段读取结果之后的解析和核对。v0.10 在 `core/files_from` 增加路径清单读取与严格解析（纯函数 `parse_files_from` + 复用 `stream_read`），`cli/` 只在清单通过后把路径交给既有 `exec_hash`，不另写哈希路径。v0.11 在同一文件增加 `parse_files0_from` / `load_files0_from`，仍在清单通过后调用 `exec_hash`。`inspect_path` 跟随符号链接时，把 `EACCES` 分为权限不足，不改其它路径种类。

### 7.1 目录（骨架已引入）

```
xutils-cpp/
├─ CMakeLists.txt              # 项目根（交叉点，§9.3）
├─ vcpkg.json                  # 清单模式依赖（交叉点，§9.3）
├─ apps/
│  └─ hashx/
│     ├─ CMakeLists.txt
│     └─ src/
│        ├─ main.cpp           # 薄入口：装配 CLI11、调用执行、返回退出码
│        ├─ cli/               # 选项结构、子命令装配、颜色/TTY、帮助示例常量
│        ├─ core/              # 流式哈希（EVP + blake3）、遍历、glob 排除、清单排序、GNU 校验和行解析、duplicates 聚组、diff 两树分类；禁依赖 CLI11
│        └─ output/            # 人类轨与 JSON 轨，共用 core 的同一 result 结构
├─ libs/                       # 空，直到第三个 C++ 工具才考虑抽取
└─ tests/
   └─ hashx/                   # doctest：core 单测 + 拉起可执行文件的 golden
```

> **共享库延迟提取（conventions §5）**：`cli/core/output` 是 **hashx 内部**分层，**不**提取 `libs/xutils-cli`。提取时机与 C# 的 `XUtils.Cli`、Go 的 `internal/cliout` 相同：三个工具出现会因同一原因一起变化的代码时再抽。

### 7.2 分层职责

| C# 层（§14） | C++（hashx） | 约束 |
|--------------|--------------|------|
| `Program.cs` | `apps/hashx/src/main.cpp` | 不含哈希算法 |
| `Cli/` + `Cli/Commands/` | `cli/`（每子命令一翻译单元） | 只编排；算法在 `core/` |
| `Core/` | `core/` | 流式哈希与遍历；**禁止 include CLI11**；可用 `std::filesystem` 做 I/O（哈希不是纯字符串变换；I/O 与 EVP / blake3 更新放 core，golden 测可执行文件，摘要向量测可注入 `istream`） |
| `Output/` | `output/` | 双轨同源；nlohmann-json 只出现在本层 |
| `Docs/` | `cli/` 内示例、`docs/` 内静态 completion / man | LF 二进制输出；守护测试与真实 CLI11 命令树对齐 |

与 C#/Go 的差异（本工具额外记录）：

1. **CLI 解析**：CLI11（conventions §5），可用子命令；保留 flag 语义仍走 conventions，不跟 CLI11 默认退出码。
2. **错误模型**：core 返回 `std::expected` 或显式 result 结构，不把「文件不存在」用异常表达；CLI11 解析失败映射退出码 2。
3. **JSON**：nlohmann-json，**无** .NET 源生成约束；仍禁止两套模型。
4. **构建**：CMake + vcpkg 清单模式；单文件发布靠静态链接（MSVC `/MT` 或对应 triplet），**不**交叉编译——各平台在该平台编译（与 .NET AOT 相同，与 Go 不同）。
5. **测试**：doctest（比 Catch2 更轻，cpp-stack 允许二者，首个工具选定 doctest）。

### 7.3 依赖评估

按 [conventions.md §10](../conventions.md) 六列。C++ 线「AOT 兼容性」列填 **N/A**。

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| CLI11 | CLI 解析（子命令、短长 flag、`-vv`） | vcpkg `cli11` 最新稳定 2.x | Boost.Program_options；手工 `getopt` | conventions §5 指定 C++ 用 CLI11；子命令式与保留 flag 都能覆盖；header-only，体积小 | N/A |
| OpenSSL | EVP 流式 MD5/SHA-1/SHA-256/SHA-512 | vcpkg `openssl` 3.x | Crypto++；Windows CNG + 各平台分派；自研 SHA-256 | 一条 EVP 流式 API 覆盖既有 md5/sha*；vcpkg 三平台成熟。Crypto++ 更重；纯 CNG 要维护三套代码 | N/A |
| blake3 | 官方 C 实现流式 BLAKE3（默认 32 字节） | vcpkg `blake3` 1.8.3（baseline `e5a1490e14`，不加 tbb） | 自研；把 BLAKE3 接进 OpenSSL provider | 官方实现、CMake 目标 `BLAKE3::blake3`、与 OpenSSL 并存；不 bump baseline、不另装一份 vcpkg | N/A |
| nlohmann-json | `--json` envelope | vcpkg `nlohmann-json` 3.x | jsoncpp；手写拼接 | header-only，schema 清晰；手写易与人类轨漂移。仅 output 层引用 | N/A |
| doctest | 单测与命令级测试驱动 | vcpkg `doctest` 2.x | Catch2 | cpp-stack 允许二者；doctest 编译更快、header-only，适合小工具。**仅测试，不入发布物** | N/A |
| C++20 标准库 | `filesystem` / `format` / iostream | 实现自带 | `{fmt}` | 2026 年 MSVC/GCC/Clang 对 `std::format` 已够用，不额外加 fmt | N/A |

除测试用 doctest 外，发布物依赖为 CLI11 + OpenSSL + nlohmann-json + blake3。`xutils-cpp/vcpkg.json` 已锁定 `builtin-baseline` `e5a1490e14`（scoop vcpkg 仓库含此提交）。本机 `VCPKG_ROOT` 指向 `scoop prefix vcpkg`，不用 VS 自带 vcpkg、不另装第二份 vcpkg。本机安装解析为 CLI11 2.6.1、OpenSSL 3.6.1、nlohmann-json 3.12.0、doctest 2.4.12、blake3 1.8.3。

## 8. 测试计划

对齐 conventions §6 三层（单元 / golden / smoke）。C++ 用 doctest；命令级拉起 `hashx` 可执行文件。

### 8.1 核心单元测试（可注入 `istream`，不依赖真实大文件）

- NIST/RFC 向量：空消息 SHA-256；`"abc"` 的 MD5/SHA-1/SHA-256/SHA-512。
- BLAKE3 官方向量：空消息 `af1349b9f5f9a1a6a0404dea36dcc9499bcb25c9adc112b7cc9a93cae41f3262`；`"abc"` `6437b3ac38465133ffb63b75273a8db548c558465d79db03fd359c6cd5bd9d85`。
- 分块边界：输入长度 = 0、63、64、65、64KiB±1（相对建议块大小）。
- 清单排序：故意乱序插入后输出 path 字节序。
- 算法名规范化：`SHA256`/`sha256` 同为 `sha256`；`BLAKE3`/`blake3` 同为 `blake3`；`sha-256` / `blake-3` / `b3` 非法 → 用法错误。
- GNU 行解析：两空格、`*`、空行跳过、非法行、混长度、hex 大小写。64 hex 推导仍为 `sha256`。绝对路径原样保留。
- 路径清单解析（`parse_files_from`）：LF / CRLF / 混合 / 无末尾换行、BOM 仅剥一次、记录原样（空白、引号、`$VAR`、glob、`-` 开头）、保序保重复；空清单、仅 BOM、空记录、记录 `-`、裸 CR、NUL、过长编码 / 代理项 / 超范围 / 截断 UTF-8 → 拒绝。读取中途失败为 `io_error` 且不解析前缀；清单不存在 / 是目录 / 空路径的分类。
- NUL 清单解析（`parse_files0_from`）：必须以 NUL 结尾；末尾 NUL 不产生空记录；连续 NUL、空输入、记录 `-`、非法 UTF-8 拒绝；不剥 BOM，CR/LF 与 U+FEFF 留在路径里；保序保重复。坏的末记录（未以 NUL 结尾，或最后一条非法）整份拒绝，不返回已解析前缀。
- JSON manifest：非对象 `files` 项、错误字段类型（`tool` / `command` / `result` / `schema` / `algorithm` / `root` / `files` / `path` / `size` / `hash`）返回 `invalid_manifest` 且不抛 nlohmann 异常；绝对路径与 `..` 分量拒绝；`dir/a.txt` 接受。

### 8.2 命令级 golden（人类轨 + `--json`）

- §2.9 二十二条示例逐条对应测试（含 GNU verify、`compare --fast`、`verify --strict`、`manifest --follow`、`duplicates` / `duplicates --quick`、`diff` 无差异 / 有差异、`hash --algorithm blake3`、`manifest` / `duplicates` / `diff` 的 `--exclude`、`verify --strict --exclude`、`verify -`、`hash --files-from` 文件与 stdin、`hash --files0-from` 文件与 stdin）。管道用例同时断言生产者与消费者退出码。
- `--exclude`：临时目录覆盖命中与目录剪枝、多条 pattern、扫描根与顶层单文件不排除、大小写敏感、`\` 归一。`duplicates` / `duplicates --quick` 不把被排除文件放进组。`diff` 两侧用同一组规则。`verify --strict` 下被排除的多余文件不报 extra，清单内匹配条目仍核对。`hash` / `compare` 传 `--exclude`、缺值、以及不带 `--strict` 的 `verify --exclude` → 2。空模式与未闭合 `[` → 3。
- `hash` 多文件、`-q` 只输出 hex、`-` stdin。
- `compare` 相等 0 / 不等 1；`--fast` size 不同 JSON `hash` 为 `null`；不传 `--fast` 时 size 不同仍哈希（v0.1 兼容）。
- `manifest` 相对路径 `/`、排序稳定、`--json` 含 `schema`。
- 单文件 `manifest`：JSON `root` 为父目录（或 `"."`），`path` 为文件名；落盘后 `verify` 退出 0。
- `verify` JSON envelope 全匹配 0；故意改一字节后 mismatch 1（v0.1 兼容）。
- `verify` JSON：非对象 `files` 项、`size` 为字符串 → 退出码 3、`invalid_manifest`、`result=null`；绝对 `files[].path` 与 `../` 即使目标文件哈希正确也退出码 3，不读取 root 之外；合法相对路径 `sub/a.txt` 退出码 0。
- `verify` GNU 两空格与 `*` 全匹配 0；非法 GNU 行 3。绝对路径的 GNU 行仍按该路径打开并匹配（退出码 0）。
- `verify --strict`：临时树多出未收录普通文件 → 退出码 1、`status=extra`；不加 `--strict` 仍 0；无多余文件时 `--strict` 仍 0。
- `duplicates`：夹具 tree 无重复组 → 退出码 0、人类轨空、JSON `groups=[]`；临时两份相同内容 → 一组，`hash`/`paths` 齐；`--quick` 与缺省 `groups` 一致；不同 size 的第三份文件不进组。
- `--help` 示例与测试一一对应（conventions §6）。
- `diff`：夹具 tree 对自身 → 退出码 0、人类轨空、JSON 三类 `[]`；临时两棵树仅一文件不同 → 退出码 1、人类轨分组、JSON `added`/`removed`/`changed` 形状（`changed` 含 `left_hash`/`right_hash`）。
- `blake3`：夹具 `hash --algorithm blake3` 人类轨与 JSON；缺省 `hash` 仍 sha256；GNU 64 hex 无 flag 仍 sha256；GNU + `--algorithm blake3` 消歧闭环；JSON `algorithm=blake3` 与 `--algorithm sha256` → 2。
- POSIX：临时 FIFO，以及指向该 FIFO 的符号链接，交给 `hash`、`compare`、`compare --fast` → 退出码 3、`invalid_input`，stdout 无摘要。测试限时等待，超时则 SIGKILL 并 `waitpid`，不得留下阻塞进程。非 POSIX 不编译该用例。同目录普通文件仍可哈希。
- POSIX：目录内 FIFO 与指向它的符号链接交给 `duplicates` 与 `duplicates --quick` → 链接记 `errors`（`invalid_input`），退出码 **1**，重复普通文件仍成组；FIFO 本身仍跳过。同一 FIFO 及其链接作为 `duplicates` 根仍是退出码 **0**、`groups` 为空。作为 `manifest` / `diff` 根与 `verify` 清单路径仍是退出码 **3** / `invalid_input`。`verify -` 不改变这条路径拒绝。测试限时，超时则 SIGKILL 并 `waitpid`。非 POSIX 不编译。
- `verify -`：JSON 与 GNU、带 BOM 的 GNU、CRLF、空输入、坏输入、合法空 `files`、match / mismatch / missing / extra、JSON `root` 与 GNU 默认 `"."` 相对 CWD、`--root`、sha256 与 blake3、JSON `../` 拒绝、GNU 绝对路径仍打开、参数 `./-` 仍是文件、字节 `0x1A` 之后的尾巴不能被截断后当成成功。读取中途失败由可注入 `istream` 覆盖：前缀即使是合法清单也返回失败，调用方不得解析。
- `hash --files-from`：缺值、重复、与位置路径混用、两者皆无、其它子命令传入 → 2，且 stdin 保持打开时也立即退出（对照组：`hash -` 在 stdin 未关闭时必须阻塞到限时）。清单文件与 stdin 两种入口；中文、空格、`-` 开头文件名，`--files-from=-list.txt`；重复记录与 cwd 差异；不 trim / 不去引号 / 不展开；md5 / sha1 / sha256 / sha512 / blake3 与逐个位置参数摘要一致；多路径混合失败（不存在 / 目录）在两轨与 `-q` 下退出码取最大值、`partial_failure`；stdin 原始字节（CRLF、BOM、`0x1A` 之后的记录）；清单级拒绝（11 种坏内容 × 文件 / stdin、不存在、目录、空路径）两轨均 `result=null`、人类轨 stdout 空。Windows：清单去掉读取权限 → 5；指向目录的 junction → 3。POSIX：FIFO、指向 FIFO 的链接、目录链接作为清单 → 3 且不阻塞；指向普通文件的链接正常；悬空链接 → 4；清单内 FIFO 记录 → 条目 3；mode `000` 清单 → 5（root 跳过）。
- `hash --files0-from`：缺值、重复、与位置路径或 `--files-from` 混用、其它子命令传入 → 2，且 stdin 保持打开时立即退出（对照组：单独的 `--files0-from -` 在 stdin 未关闭时阻塞到限时）。末尾 NUL、连续 NUL、非法 UTF-8、开头 U+FEFF 留在路径中、重复记录、cwd 相对、坏末记录时 `result=null` 且零次哈希。人类轨打印记录原文；含 CR/LF 的路径以 JSON 为准。Windows：二进制 stdin 含 `0x1A` 时不在 Ctrl+Z 截断。POSIX：文件名含 CR 与 LF 的记录能哈希；可访问符号链接指向 mode `000` 目录中的清单，`--files-from` 与 `--files0-from` 都是 **5**（root 跳过）。悬空链接仍是 **4**。
- v0.11.1 用法错误 JSON `command`：六个子命令的缺参数与未知 flag；`--files-from` / `--files0-from` 缺值、重复、互斥；`--json` 在子命令前后；根上未知命令与缺少子命令时 `command=hashx`；选项值或路径恰似子命令名时不改 `command`。`usage_error`、退出码 2、`result=null`。stdin 保持打开时立即退出，不进入读清单回调。`--files0-from --json` 把 `--json` 当成路径值，清单不存在仍是 4。成功 `hash --json` 的摘要不变。
- POSIX：非特权用户下，mode `000` 的顶层目录交给 `manifest` / `duplicates` → 退出码 **5** / `permission_denied`，`result=null`。深层 mode `000` 子目录 → `errors` 含 `permission_denied`，退出码 **1**，兄弟普通文件仍保留。特权用户无法构造该场景时 skip。非 POSIX 不编译。

### 8.2.1 v0.12 回归与门禁

- CLI11 命令树枚举全部八子命令及短/长 flag，守护三份补全与 man 全覆盖（含算法/shell 枚举）；工件无 CR，未知 shell → 2。
- 假 TTY、捕获 stderr、可控时钟：10 Hz 节流、结束清行、与 verbose 不交错、未知总量仅字节。非 TTY / quiet stderr 不变；六子命令两轨 stdout 逐字节不变；既有 golden 全保留。
- Windows PowerShell：default configure/build、完整 ctest、`pwsh scripts/smoke.ps1 -Tool hashx -Build`（SKIP 不算通过）；唯一目录 Ninja Release，实跑 version/help、三种 completion/man，真实终端自建几百 MiB 临时文件进度。
- 提交后 WSL 普通用户在 mktemp 新目录克隆本分支并比对 HEAD；生成 samples，以 `$HOME/vcpkg` 与 mise 构建 default、完整 ctest；Release 实跑 bash 工件（bash -n）、man（man/groff 可用则渲染，否则记录 skip）与终端临时文件进度。pipefail 开启，日志在仓库外。
- diff --check 干净；任一必需门禁缺失则保留工作、停止集成。缺依赖不安装、不改环境；本次临时大文件用完删除。

### 8.2.2 v0.12.1 补全维护回归与门禁

- 真实 Bash / PowerShell：算法分离值、空值、短选项附着值、长选项等号值；Bash 的 `--root = sh` / `--files-from = sh` / `--files0-from = sh` 不得返回 sha 系列；错误枚举即使有同名前缀文件也不兜底。选项值恰好像命令、`--` 后负号路径、光标中间与后方文本、第二个 shell 位置参数、工件旗标隔离均有正反断言。
- 自建路径夹具覆盖空格、单引号、换行、Unicode、美元符号、反引号、方括号、负号与等号；安全插入后仍为一个字面参数，不执行插值或命令替换。家目录/账户查询用隔离夹具，不访问真实秘密。Windows 不支持的换行文件名在真实 Linux shell 门禁补验。
- 实现阶段允许从源码提取静态脚本轻量运行全部上下文用例；该结果不等同实际二进制验收。Windows / Linux 均需新 Debug 完整构建与 CTest、独立 Release 完整构建与 CTest、实际产物 version/help/man/三份补全逐字对照与 hashx smoke（零 SKIP）。Linux 用指定提交的唯一 clone、普通用户；zsh 无环境则只做静态与导出对照，明确未运行，不安装依赖。
- MSVC 使用独立短路径缓存，核实 showIncludes 前缀、非空头依赖与实际导出字节，不复用失效旧 Debug 工件。日志绑定提交、平台、命令、退出码与产物 SHA256。

### 8.3 跨平台显式用例

- Windows `/` 与 `\` 都能打开同一文件，摘要相同。
- 夹具 `src/main.cpp` 为 LF，三平台摘要均为 `deac66cc…e196`。
- 非 ASCII 文件名：`samples/fixtures/names/中文文件名.txt`，JSON 不 `\u` 转义。
- 长路径 `>260`（Windows）。
- 文件符号链接：摘要等于目标（夹具 `samples/fixtures/links/symlink-to-file.txt`，无权限创建则 skip）。
- 目录 junction：缺省 `manifest` 不跟随 `junction-to-target`；`--follow` 进入并收录 `junction-to-target/` 下文件（夹具不存在则 skip）。
- `--follow` 祖先环：临时树中目录链接指向祖先 → `symlink_loop`、stderr 警告、退出码 1、遍历终止。
- `--follow` 兄弟 DAG：两链接指向同一目标 → 两条相对路径均收录，无 `symlink_loop`。
- 空文件摘要。
- 目录交给 `hash` → 退出码 3。
- POSIX FIFO 与指向 FIFO 的符号链接交给 `hash` / `compare` / `compare --fast` → 退出码 3、`invalid_input`，不打开。测试回收子进程，不得留下阻塞进程。非 POSIX 不执行。
- POSIX：`duplicates` / `duplicates --quick` 对目录内 FIFO 链接记 `invalid_input` 且不打开；`manifest` / `diff` 根与 `verify` 清单路径沿用退出码 3。非特权用户的无权限根为退出码 5，深层子目录为退出码 1。非 POSIX 不执行。

### 8.4 退出码用例（0/1/2/3/4/5 各至少一条）

- 0：`hash` 成功；`compare` 相等；`verify` 全匹配；`duplicates` 无重复组；`duplicates` 有重复组；`diff` 无差异。
- 1：`compare` 不等；`diff` 有差异；`verify` mismatch；`verify --strict` extra；`manifest` 跳过不可跟随的目录链接（若夹具存在）；`manifest --follow` 环（若能构造链接）。
- 2：未知 flag；`hash` 无参数；非法 `--algorithm`；`--files-from` / `--files0-from` 缺值、重复、彼此混用或与位置路径混用。`--json` 时 `command` 为已识别子命令，未识别时为 `hashx`。
- 3：`hash` 指向目录；POSIX 上 `hash`/`compare` 指向 FIFO 或指向 FIFO 的符号链接（`invalid_input`）；`verify` 非 JSON；JSON manifest 字段类型错误、非对象 `files` 项、绝对路径或 `../`。
- 4：路径不存在；清单文件不存在；`--files-from` / `--files0-from` 路径清单不存在；悬空符号链接清单仍是 4。
- 5：顶层无权限（Unix 对文件去读权限，或对目录去掉列出权限；Windows 若无法构造则 skip 并注明）。Windows：临时目录去掉当前用户的列出权限后，作为 `diff` 任一侧根 → 退出码 **5** / `permission_denied`，`result=null`。深层无权限目录为退出码 1，不是 5。POSIX：可访问符号链接指向不可搜索目录中的两种路径清单 → **5**。

### 8.5 smoke（第三层，不阻塞构建）

已纳入 `scripts/smoke.ps1`（交叉点，§9.3）：`ValidateSet` 含 `hashx`；Ninja 产物 `xutils-cpp/build/apps/hashx/hashx.exe`；cmake/ninja/vcpkg 不可用时 SKIP。

## 10. 未来演进（先记录，不实现）

| 演进项 | 说明 | 归属 |
|--------|------|------|
| `-o/--output` + `--dry-run` | 若确需工具自己写清单文件，必须同时给 `--dry-run` | 按需 |
| 空目录条目 | 清单记录目录结构 | 已在 v0.14.0 实现 |

TTY 进度与 man / completion 已升格为 v0.12.0 完整功能包，不再列为未来候选。

## 历史设计演进

早期设计。第一版 file/compare，第二阶段 manifest/verify。v0.1 将两阶段合成最小可用集——**哈希与清单，只读**。v0.2 把 GNU 校验和 `verify` 与 `compare --fast` 升格为定稿。v0.3 把 `verify --strict` 升格为定稿。v0.4 把 `manifest --follow`/`-L` 从 §10 升格为本版定稿。v0.5 把 `duplicates` 从 §10 升格为本版定稿：按内容哈希聚合重复普通文件；可选 `--quick` 先按 size 分桶。v0.6 把 `diff` 从 §10 升格为本版定稿：按相对路径 + 内容哈希比较两棵目录树，报告 added / removed / changed。v0.7 把 `--algorithm blake3` 从 §10 升格为本版定稿：六子命令同一套算法旗标接受规范名 `blake3`；缺省仍 `sha256`。v0.7.1 是补丁：不新增 flag、不升 minor、不改依赖。JSON `hashx/manifest/v1` 的错误字段类型稳定返回退出码 3 / `invalid_manifest`，不让 nlohmann::json 异常穿透；`files[].path` 必须是非空相对路径，拒绝绝对路径与任何 `..` 分量。GNU 校验和清单仍允许绝对路径。v0.7.2 是补丁：不新增 flag、不升 minor、不改依赖。`inspect_path` 不再把 FIFO、socket、字符设备、块设备等非普通文件当成普通文件；直接路径与符号链接目标都必须是普通文件，否则 `hash`/`compare` 立即退出码 **3** / `invalid_input`，不打开。目录、普通文件、指向普通文件的符号链接行为不变。v0.7.3 是补丁：不新增 flag、不升 minor、不改依赖。`duplicates` 在按 size 分桶之前拒绝目录内指向非普通文件的符号链接（普通模式与 `--quick` 都记 `invalid_input`，退出码 **1**，不打开、不漏报）。无法列出目录时，顶层为 `permission_denied` / **5**，深层记入 `errors` 并退出码 **1**，不能成功返回空清单。不做写盘 `-o`、SHA-3/CRC/XOF、删除/硬链接去重写盘、把一侧同步到另一侧。不把 `--follow` 接到 `diff`/`duplicates`/`hash`/`compare`/`verify`。v0.8 把 `--exclude` / glob 从 §10 升格为定稿：只新增可重复 `--exclude <glob>`，匹配语义对齐 encx v0.4（复制实现，不抽共享库）。`manifest` / `duplicates` / `diff` 用它过滤遍历；`verify` 只能与 `--strict` 同用，且只过滤多余文件扫描。不改清单格式 `hashx/manifest/v1`，不做写盘 `-o`、`--files-from`。v0.9 把 `verify -` 升格为定稿：只有清单参数精确为 `-` 时，从 stdin 读取原始字节到 EOF，再走与文件相同的 JSON/GNU 解析和核对。v0.10 把路径列表升格为定稿：只给 `hash` 新增 `--files-from <list-file|->`，从严格 UTF-8 文本逐行读取要哈希的路径，整份读完并校验后才开始哈希，复用 `hash` 的逐条处理与退出码取最大值。v0.11 只给 `hash` 新增 `--files0-from <file|->`：同一套打开与逐条哈希，清单改为严格 UTF-8、NUL 分隔且必须以 NUL 结尾；不剥 BOM，CR/LF 与开头 U+FEFF 属于路径内容。跟随可访问符号链接读取清单时，目标目录不可搜索（EACCES）记为权限不足 **5**，不再误报 **4**。v0.11.1 是补丁：不新增 flag、不升 minor、不改依赖、不重做 NUL 清单。用法错误的 JSON `command` 取 CLI11 已识别的唯一子命令；尚未识别时为 `hashx`。不扫描 argv。退出码仍是 **2**，`result=null`，不进入业务回调、不读取文件。
