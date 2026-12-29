# newerx — 比较两个路径谁更新

> 版本：v0.5.6 · 技术栈：C#/.NET · 修订于 2026-12-30

## v0.5.6 Linux 递归比较时核对目录项名称

`newerx --recursive src build` 比较两棵树中最新的节点，并给出各自的证据路径。如果源目录有两个看起来都叫 `x�.txt` 的文件，一个中间是合法的 U+FFFD（字节 `EF BF BD`），另一个只有字节 `FF`，用替换字符解码再打开会两次读取前者。后者即使更新，脚本也可能误判为无需重建。

对照 GNU findutils 4.10.0 的 `find . -type f -print0`，NUL 分隔的输出能原样保留这两种名称。Newerx 需要返回能定位证据的 Unicode 路径。Linux 从已固定的父目录描述符枚举，用 `readdir64` 读取原始名称，在按名称打开后代前严格解码 UTF-8。遇到无法解码的名称立即停止，报告所在目录，返回 3 和 `invalid_path`。文本不输出比较结果，JSON 的 `result` 为 `null`。不按显示文本推测具体文件，也不跳过该项继续选取赢家。

合法的 U+FFFD 正常参与比较。默认只比较两个节点时不枚举后代。Windows 继续从目录句柄获取 UTF-16 名称。两端保留原有证据排序和链接规则。

## v0.5.5 区分无需重建和检查失败

原帮助把第一项没有更新概括为“否则返回 1”，没有说明比较失败时应停止判断。保留现有比较、文本、JSON 与退出码，改进帮助、手册与脚本分支。与 [GNU test 的时间比较](https://github.com/coreutils/coreutils/blob/master/src/test.c#L163-L174) 对照，第二项缺失时仍返回 4。仅凭 4 无法确认是首次构建，错误的输入名和输出名都可能造成缺失。是否首次构建由调用方另行确认。

验收使用固定修改时间。第一项比第二项更新且差值超过容差时返回 0，第二项更新、相等或绝对差值恰等于容差时返回 1，保留比较结果。缺失返回 4，无法读取元数据或枚举递归目录时返回 5，JSON 的 `result` 为 `null`。文件内容不可读不等于时间不可读。用无法枚举的私有目录验证 5，同时检查两种 Shell 收到非 0、1 的状态时均停止并传递失败。

## v0.5.4 实际比较路径

Linux 下，若 `jump` 指向 `real/sub`，`newerx jump/../input other` 比较的是 `real/input` 和 `other`。用 `stat -c %Y jump/../input other` 可分别看到这两个时间，`test jump/../input -nt other` 返回 0 表示第一项更新。对已存在的普通文件，尾部加 `/`、`/.` 或作中间目录时，`stat` 报错。Newerx 沿用目录组件无法解析时的 `not_found`，返回 4，不输出胜者。Windows 保留原有的系统完整路径规则，普通文件末尾指定目录分隔符也返回 4。

Linux 把比较路径的中间组件和 `..` 直接交给 `openat`。只去掉末尾的分隔符和 `/.` 来检查最终节点，并在同一元数据句柄上确认目录要求。末段链接即使写成 `link/` 或 `link/.` 也拒绝，返回 3。递归扫描两侧均使用通过验证的根目录句柄，证据的根路径来自 `/proc/self/fd`。这和目录项枚举一样要求能访问进程自己的文件描述符。扫描期间中间链接改指别处，不能把已打开的根替换成另一棵树。证据记录观察时的绝对路径，不保证改名后仍可按原名访问。

两端在枚举前都基于已验证的句柄复查根目录和时间，并按已打开的父目录句柄访问后代。Windows 复查时申请目录枚举权限，证据仍按原始根的完整路径展示。子目录在准备枚举时再次核实类型，以实际用于枚举的句柄所读时间参与比较。复查时已变成链接的子目录直接跳过，不再保留先前探测到的时间。扫描期间仍可能发生后续变动，结果只反映逐项观察到的状态。

## v0.5.4 响应文件路径与展开限制

Unix 由系统按原路径顺序打开 `@jump/../args.rsp`。链接目录与 `..` 不能提前相消，普通文件后接 `/../` 也不会退回同名文件。Windows 沿用系统完整路径规则。只在一次解析内按区分大小写的路径缓存成功读取的内容。Unix 合并中间的 `.` 和重复分隔符，保留 `..`，不同链接拼写可能分别读取。嵌套路径仍相对进程工作目录，保留 System.CommandLine 逐行分词、引号、整行注释和 BOM 识别。

每次调用最多累计读取和展开 8 MiB 文件字节、65,536 个文件内分词、4,096 次响应文件引用。字节包括 BOM 和注释，分词包括嵌套的 `@文件`。顶层、空文件和缓存命中都按次计入引用，重复展开也重计相应字节和分词。三项分别限制长行、密集短参数和空文件反复引用，仍允许两次引用同一条 1,500 层的普通短路径链。超限按用法错误返回 2。位置复核只重放成功结果，不重读文件，也不重复计费。被拒绝的替换不能在复核时再次展开。

## v0.5.3 递归扫描的资源与验收

`newerx --recursive src build` 分别扫描两侧。每侧先以根为证据，每读到一个非链接后代就按 §2.1.2 更新当前证据。单侧只需保留一条候选记录，扫描成功才返回绝对路径和 UTC 时间。比较两侧时才应用容差。命令、文本、单个 JSON 对象和退出码沿用 §2–4，版本号升至 `0.5.3`。读失败时丢弃候选，不输出部分比较结果。

扫描仍需完整遍历。显式栈保留活动祖先目录的句柄、路径和各自的名称列表，深树会增加栈和句柄开销，宽目录会增加名称表开销。路径长度、系统句柄限额和文件系统时间精度仍会影响实际结果。进程内存没有固定上限。

- 用原版的整表选择规则对照空树、深窄树、浅宽树和固定种子的随机顺序。读回落盘时间，检查并列根、非 ASCII 名称、分隔符、两侧交换、容差边界、消失、拒绝访问及链接替换。
- 在同一平台交替运行优化前后的 Release Native AOT，复用同一批目录，核对退出码、证据、时间及双流。记录进程峰值、句柄采样和墙钟。另在 Release 托管进程中用 `GC.GetAllocatedBytesForCurrentThread` 测单次 `ReadEffective` 的分配差值，区分累计分配与驻留内存。用宽树验证分配下降，不依赖单次耗时。

复测时先按[首次启动预算](../conventions.md#93-现行预算与测量边界)记录各自第一次 `--version`。再用以下两棵树分别与空目录做 `--json --recursive` 比较。

1. 宽树建 128 个子目录，每个放 320 个空文件。目录名为 `资料 000` 至 `资料 127`。深树从根向下建 64 层名为 `d` 的目录，只在最深层放 32 个空文件。
2. 文件从 0 编号，例如 `演示😀-004-abcdefghijklmnop.txt`。每个目录打乱创建顺序，文件时间设为 Unix 秒 1700000000 加编号除以 5 的余数。最后将所有目录时间设为 1700000000 并读回。两棵树均应选中编号 004，宽树应落在 `资料 000`。
3. 每版跑五次，每轮交换先后顺序。Windows 取峰值工作集，Linux 用 `/usr/bin/time -f %M` 取最大驻留集。约每 2 毫秒采样一次句柄数或文件描述符数，短暂峰值可能漏采。各指标分别取中位数。托管探针先读空目录，再只计被测树的分配，保持各自的 Release 核心实现不变。

## v0.5.2 日常帮助

用本地源文件和构建结果演示时间比较，移除帮助对仓库样本的依赖。前 15 行提供首条实际调用，完整参数继续可查。原有命令、数据输出和退出码不变。

## 本版任务与边界

比较源文件与产物的修改时间，或加 `--recursive` 比较两棵目录树内最新节点。默认只看两个节点自身，第一路径严格更新返回0，否则返回1（第二更新、相同或落在容差内）。不读内容、不消费stdin、不写文件、不加文件锁，不承诺整树快照。单独 `-` 是字面路径。

比较命令为 `newerx [options] <first> <second>`，选项见 §2.1。单独调用 `--completion <bash|zsh|pwsh>` 或 `--man` 生成补全脚本或手册，不能同时传比较路径、`--recursive`、`--tolerance` 或 `--json`。普通路径名 `man` 和 `completion` 仍可比较。完整退出码和 JSON 字段见 §3、§4。

元数据读取要在同一个打开句柄上读取属性和UTC时间；最终链接/重解析点拒绝3，递归后代链接跳过。Windows只申请属性读取（枚举目录另需列目录权限），共享读/写/删除，不申请排他锁；Windows仍可能因系统的活动后代句柄约束暂时拒绝目录改名，扫描异常沿既有permission_denied/5整次失败，不承诺并发改名一定成功。Linux O_PATH只获取元数据，不读取FIFO/socket/设备内容，也不要求文件内容读权限。现有特殊节点只读mtime能力保留，不把原“普通”一词解读为删除FIFO回归。目录后代按已持有父目录句柄解析单段名称，防止原路径在枚举后被替换成外部链接；实际Win/Linux验证，其他平台保持原路径实现并披露未做竞态实跑。根/后代消失4、无权限5，任一扫描失败result=null不得宣布赢家。根优先与同时间相对路径Ordinal选证据规则不变。

输入参数保留System.CommandLine响应文件文法和单次读取。已实证其默认读文件器内部递归会对循环引用栈溢出，因此改为BCL逐行读取并调用官方公开CommandLineParser.SplitCommandLine；保留逐行Trim、整行#注释、引号、BOM识别、相对进程cwd的嵌套路径和合法文件链接。显式栈与活动规范化路径检测循环，失败usage/2，每个规范化路径文本只读一次；按同一读取句柄核定普通文件，FIFO/socket不作为响应参数文件。比较路径的特殊节点metadata能力不受此限制。响应文件读取原文本属于配置读取，不是比较文件内容。实现依据[官方默认读文件器与公开分词调用](https://source.dot.net/System.CommandLine/Parsing/StringExtensions.cs.html)，只替换递归展开及资源读取，不自造引号文法。物理 `--` 后两个路径按argv原样归属，不按文本值去重。Main传入的用户argv与显式根标识分开交给解析器，第一路径名为newerx或其绝对路径时仍是输入，不被吞作根命令；同名路径及响应文件内同名路径均实际回归。非法布尔或无值选项附加文本不得落成路径；自由字符串 `--tolerance -1s` 仍是非法时长3。解析期JSON错误用usage/2，工件混合错误写stderr/2。

输出最外层独占共享StandardStreams，仅处理本工具stdout/stderr；Windows真实控制台Unicode，管道/文件无BOM UTF8，各流独立，不改宿主代码页/模式，不配置输入。输出失败返回1，尽量在可用stderr给简洁诊断，不暴露运行时栈。

双平台完整.NET Release/AOT及原脚本、原smoke-Build、全部示例、两任务、容差/错误恢复/响应文件/减号输入/不读stdin、真实WindowsCP936/65001双流与混合重定向、Unicode精确字节、资源原子切换、三shell实际消费与man为交付门禁。AOT必须零IL警告，原失败保留，不用管道假称真屏幕。

参考：[.NET按句柄mtime](https://learn.microsoft.com/dotnet/api/system.io.file.getlastwritetimeutc)、[Linux O_PATH/openat](https://man7.org/linux/man-pages/man2/open.2.html)、[Windows相对RootDirectory](https://learn.microsoft.com/windows/win32/api/ntdef/ns-ntdef-_object_attributes)、[NtOpenFile](https://learn.microsoft.com/windows-hardware/drivers/ddi/ntifs/nf-ntifs-ntopenfile)、[按句柄枚举](https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-getfileinformationbyhandleex)、[FILE_FULL_DIR_INFO](https://learn.microsoft.com/windows/win32/api/winbase/ns-winbase-file_full_dir_info)。

## 平台限制

路径回退无法提供相同的竞态保证。终端字形和排版取决于宿主，内存占用随目录树与响应参数规模增长。

## v0.5.1 兼容补丁

普通文件重定向及双流合写保留实际写入顺序。

## 1. 一句话定位

newerx 比较**两个现有可读取元数据的非链接文件系统节点**的最后写入时间（mtime），用退出码表达「第一参数是否严格更新」；**只读检查器，不是 make、不是 glob 多源、不是 `--stale` 依赖图**。缺省时目录只比该目录**节点自身**的 mtime。`--recursive` 时两侧都必须是非重解析点目录，有效 mtime 取根及非链接后代节点的最新 `LastWriteTimeUtc`，并给出证据路径。v0.2 起可用 `--tolerance` 把文件系统时间抖动当成相同。

核心边界（防止功能膨胀）：

- 只比两个已存在路径的 `LastWriteTimeUtc`；不读内容、不统计体积、不找空。
- 缺省不递归子项。`--recursive` 只读根与非链接后代节点的属性和目录项，不打开文件内容，不跟随重解析点。
- 恰好两个路径参数；不做多源、不做规则引擎。
- 文件系统时间是 I/O，不是纯函数；测试用临时文件/目录实建并 `SetLastWriteTimeUtc`，禁止把 mtime 当成纯计算。

### 1.1 与 emptyx 的分界

| | newerx | emptyx |
|--|--------|--------|
| 动作 | 比较两个文件或目录谁更新 | 列出零字节文件与空目录 |
| 读什么 | 缺省只读节点 mtime；`--recursive` 只读后代属性与目录项（不打开内容） | 只看 `Size()` / 目录项 |
| 退出码语义 | 检查类：第一参数严格更新=0，否则=1 | 列出类：扫描完成=0（无论有无空项） |
| 输入 | 恰好两个可读取元数据的非链接文件系统节点；`--recursive` 时必须是两个非重解析点目录 | 零或多个路径（默认 `.`） |

脚本里「源文件是否比产物新」或「这个目录节点是否比那个新」用 newerx；要问「哪棵目录树里有更新的普通节点」时加 `--recursive`。「这里有哪些空文件/空目录」用 emptyx。递归列出树里最近变化的文件是 recentx，不是 newerx。

### 1.2 对标与取舍

| 工具 | 核心能力 | newerx 采纳 | newerx 不采纳 |
|------|----------|-------------|---------------|
| GNU `test a -nt b` | 第一路径 mtime 严格新于第二则真 | 退出码 0/1；相同时为否；文件与目录均可 | shell 表达式、跟随符号链接 |
| GNU `make` | 多源依赖是否过期 | 无 | 规则、glob、多源、自动构建 |
| 早期方案 newerx | 文件新旧比较 | 两路径 mtime 比较本身 | 「0 第一更新 / 1 第二更新 / 2 相同 / 3 不存在 / 4 读取失败」——**禁止**，与 conventions §2 冲突 |

在 Linux 的临时目录中对照系统的 `test`。以下命令要求目录中还没有 `src`、`build` 和 `missing`。在 Ubuntu 上分别用 uutils 的 `/usr/bin/test` 和 GNU coreutils 的 `/usr/bin/gnutest` 实测，三次判断均无文本输出，返回值一致。

```sh
mkdir src
touch -d 2026-06-01 src/main
touch -d 2026-01-01 src build
/usr/bin/test src/main -nt build   # 返回 0
/usr/bin/test src -nt build        # 返回 1，只看目录自身
/usr/bin/test src -nt missing      # 返回 0，右侧缺失
```

newerx 保留默认只看节点的行为，两侧都必须存在，缺失返回 4。把 `build` 换成同日期的空目录后，`newerx --recursive src build` 才能用 `src/main` 作为第一侧更新的证据。

入口形态（conventions §1.1）：只有一个核心动作——「比较两个路径谁更新」，故 **平坦式**（无子命令）。`first` / `second` 是名词参数；`--tolerance` 与 `--recursive` 是修饰。

**退出码不得照搬早期方案。** 用法=2，路径无效=3，路径不存在=4，权限=5；谁更新/是否相同只用 **0 与 1**。

## 2. 命令面

```
newerx [options] <first> <second>
```

平坦设计下 JSON `command` 字段恒等于工具名 `newerx`。

| 位置参数 | 约束 |
|----------|------|
| `<first>` | 必需；第一路径（可读取元数据的非链接文件系统节点） |
| `<second>` | 必需；第二路径（可读取元数据的非链接文件系统节点） |
| 空字符串 / 仅空白 | 输入无效（退出码 **3**），不发起比较 |

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 恰好两个普通文件的 mtime 比较；双轨输出；第一严格更新=0，否则=1（含相同） | 最小可用集；已实现、合入 master 并以 `newerx-v0.1.0` 打标签发布 |
| v0.2（已发布） | `--tolerance <duration>`：`\|t1-t2\| ≤ tolerance` 视为相同（仍退出 1） | 已实现并以 `newerx-v0.2.0` 打标签；不传 `--tolerance` 时比较行为与 v0.1 相同 |
| v0.3（已发布） | 两个参数都可以是可读取元数据的非链接文件系统节点；目录只比该目录节点自身的 `LastWriteTimeUtc`，不递归子项 | 已实现并以 `newerx-v0.3.0` 打标签；保留 `--tolerance`；当时 envelope `version` 为 `0.3.0`，不新增 result 字段 |
| v0.3.1（已发布） | 无新 flag。单段或累计后无法落入 `TimeSpan` 的 `--tolerance` 视为非法时长（`invalid_duration` / 退出码 3） | 已实现并以 `newerx-v0.3.1` 打标签；不覆盖 `newerx-v0.3.0` |
| **v0.4.0（已发布）** | 显式 `--recursive`：两侧都是非重解析点目录时，有效 mtime 为根及非链接后代节点 `LastWriteTimeUtc` 的最大值，并输出证据路径 | 缺省仍只比节点自身；不跟随重解析点；扫描失败不宣布赢家；envelope 与 `-V` 为 `0.4.0`；不覆盖 `newerx-v0.3.1` |

v0.3 兼容说明：两个参数仍是普通文件、且不传 `--tolerance` 时，比较规则、人类轨字段、`-q` 一行、JSON `result` 字段集合与 v0.2 相同（v0.3.0 的 envelope `version` 为 `0.3.0`）。目录不再触发 `not_a_file`。v0.3.1 兼容：命令面、退出码与 `result` 字段与 v0.3.0 相同，仅 envelope `version` 为 `0.3.1`。

v0.4 兼容：不传 `--recursive` 时，比较规则、人类轨字段、`-q` 一行、JSON `result` 字段集合与 v0.3.1 相同，仅 envelope `version` 与 `-V` 为 `0.4.0`。传 `--recursive` 时才增加证据路径。后续扩展**不得**把 newerx 做成 make。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `NewerReport` |
| `-q, --quiet` | 只输出结果本身：人类轨一行 `first` / `second` / `equal`；**-q 与 -v 同现时 -q 优先**；不输出证据路径 |
| `-v, --verbose` | 详细模式：人类轨在摘要后追加 `first_ticks` / `second_ticks`（UTC ticks）。`--recursive` 时 ticks 属于有效 mtime |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `--tolerance <duration>` | mtime 容差（§2.1.1）；缺省不传等于 0；比较的是节点 mtime 或有效 mtime |
| `--recursive` | 目录对目录：有效 mtime 取根及非链接后代节点的最新 `LastWriteTimeUtc`，并给出证据路径（§2.1.2） |
| `-h, --help` / `-V, --version` | 帮助 / 版本（`--version` 输出 `newerx 0.5.4`） |

本工具无修改系统状态的操作，故不提供 `--dry-run`。

`--tolerance` 与 `--recursive` 是本工具专有选项（kebab-case），不是 conventions §1.2 保留 flag。

### 2.1.1 `--tolerance`（v0.2，v0.3 / v0.4 保留）

比较前把两个 UTC mtime 的绝对差与容差比较。`--recursive` 时这两个时刻是两侧的**有效 mtime**，不是未经扫描的目录节点时间。

- **`|t1-t2| ≤ tolerance`** → 视为相同：`newer=equal`，`error.code="equal"`，退出码 **1**（与「非严格更新」一致，不新增退出码）。
- **超出容差**且第一时刻更大 → `newer=first`，退出码 **0**。
- **超出容差**且第二时刻更大 → `newer=second`，`error.code="not_newer"`，退出码 **1**。

缺省（未出现 `--tolerance`）等于 `TimeSpan.Zero`：必须时刻相等才 `equal`，与 v0.1 完全一致。人类轨默认摘要块不输出容差；效果只体现在 `newer` 与退出码。

时长格式对齐 timex / runx：`500ms`、`1s`、`1.5s`、`1m`、`1m30s`；单位 ∈ `ms|s|m`；可多段相加；允许前后空白。非法形态 → `error.code="invalid_duration"`，退出码 **3**。单段或累计后不是有限值，或超出 `TimeSpan` 可表示范围，同样是 `invalid_duration` / 退出码 **3**（不把 `OverflowException` 漏出进程）。

与 timex **超时**的唯一差别：`0s` / `0ms` **合法**（显式精确比较，等价于不传 flag）。负值（`-1s`）、缺单位（`5`）、未知单位（`5x`、`1h`）、空串 / 仅空白 → 非法。

`--tolerance` 出现但缺参数 → System.CommandLine 用法错误，退出码 **2**。

确定性「容差内=1 / 容差外=0」用临时文件 + `SetLastWriteTimeUtc` 覆盖，不写入 `--help`。

### 2.1.2 `--recursive`（v0.4）

仅当 `first` 与 `second` **都是非重解析点目录**时合法。先检查第一路径，再检查第二路径；遇错即停，不发起比较。

- 文件 + 文件、文件 + 目录、目录 + 文件：`error.code="invalid_path"`，退出码 **3**。不得静默退回节点比较。
- 显式根是重解析点（符号链接、junction 等）：仍是 `error.code="not_a_file"`，退出码 **3**。
- 根不存在：`not_found` / **4**。根或检查阶段权限失败：`permission_denied` / **5**。

两侧都合法时，每侧的**有效 mtime** 是下列节点 `LastWriteTimeUtc` 的最大值：

- 根目录本身（必须参与）
- 所有普通文件
- 所有普通子目录
- 其他可读取元数据的非链接节点，例如 Linux FIFO

空目录的有效值与证据都是根目录。

证据路径是取得该最大值的节点。同侧最大值并列时：

1. 根的 mtime 等于最大值 → 证据就是根。
2. 否则在相对根路径上选择。分隔符一律归一为 `/`，按 Ordinal、区分大小写取最小者。
3. 选择不得依赖目录枚举顺序或创建顺序。

证据路径从已核实的根目录绝对路径开始，追加扫描到的各段名称。Linux 按实际打开的根目录定位，Windows 沿用系统完整路径。`first` / `second` 字段保留调用方原样字符串。

遍历：

- 只读属性和目录项，不打开、不读取文件内容。隐藏项与系统项参与（它们仍是普通文件或普通目录）。
- 不跟随符号链接、junction 或其他重解析点。嵌套重解析点自身及其子树都不参与，因此指向祖先的链接不会形成循环。
- 用显式栈做深度优先遍历。只压入普通目录，栈帧数随当前深度增长。
- 任一根或非链接后代节点的属性读取失败，或普通目录枚举权限失败：整次比较 `permission_denied` / **5**，`result=null`。
- 扫描中路径消失：`not_found` / **4**，`result=null`。
- Linux 在判断后代类型前检查目录项名称。名称无法按 UTF-8 解码时返回 `invalid_path` / **3**，`result=null`。
- 不得用部分扫描结果宣布赢家。
- 观察到的是遍历当时的 mtime，不承诺整树快照。不加锁、不重试、不设取消协议、不算内容哈希。

有效 mtime 仍交给 `NewerCompare` 与 `--tolerance`。`-q` 仍只输出 `first` / `second` / `equal`。`-v` 的 ticks 使用有效 mtime。

### 2.2 参数与行为

#### `<first> <second>` — 待比较的两个可读取元数据的非链接文件系统节点

必须恰好两个路径参数。比较的是 **UTC 最后写入时间**，不是内容、不是 atime/ctime。缺省时目录只读该目录节点自身的 mtime，不递归子项、不取子树最新。允许文件 vs 文件、目录 vs 目录、文件 vs 目录。`--recursive` 的额外约束见 §2.1.2。

```bash
newerx source.txt build.txt
newerx --json source.txt build.txt
newerx --tolerance 1s source.txt build.txt
newerx src build
newerx --recursive src build
```

输入来源：

- 两个参数必须是可读取元数据的非链接文件系统节点；Windows 上路径同时接受 `/` 与 `\`
- 以 `-` 开头且不是单独 `-` 的参数视为未知 flag；真实文件名以 `-` 开头时请写 `./-file`，或置于物理 `--` 之后
- 单独 `-` 按字面路径处理（通常不存在 → 退出码 4）；**不**把 `-` 当作 stdin
- 缺少参数、多余参数 → 退出码 **2**
- 空路径字符串 → 退出码 **3**

mtime 规则：

- 时钟：`File.GetLastWriteTimeUtc`（先 `GetAttributes` 判定存在与类型；缺失路径上直接取 mtime 可能返回 1601 而不抛）。缺省对目录返回该节点自身的 LastWriteTimeUtc，不枚举子项
- `--recursive` 的有效 mtime 见 §2.1.2；非递归路径仍走原有 `ReadMtimeUtc`，不进入树扫描
- 比较：UTC `DateTime` 差值的绝对值与 `--tolerance` 比较；缺省容差 0 时退化为严格大于 / 小于 / 相等
- 先读 first 再读 second，遇错即停；非法 duration 在读路径之前拒绝
- 读 mtime 是 I/O，不得把文件系统当成纯函数
- 同一路径出现两次：两次读取的 mtime 相同则 `newer=equal`，退出码 **1**（任意合法容差下仍相同）
- 创建或改写子项可能刷新父目录 mtime（平台相关）；newerx 不补偿、不跟随，只读调用当下观察到的时间

成功时人类轨（默认）输出摘要，字段来自同一 `NewerReport`：

```
newer        first
first        a.txt
second       b.txt
first_mtime  2026-09-17T06:00:00.0000000Z
second_mtime 2026-09-17T05:00:00.0000000Z
```

`--recursive` 时在两条 mtime 之后、verbose ticks 之前追加证据路径（标签列加宽，缺省模式的五行间距不变）：

```
first_evidence_path  C:\abs\file.txt
second_evidence_path C:\abs\dir
```

`newer` 为 `first` / `second` / `equal`。相同时（含容差内）人类轨仍输出完整块，`newer` 为 `equal`。

`-q` 时 stdout 仅一行：`first` 或 `second` 或 `equal`。

`-v` 且非 `-q` 时，摘要后追加：

```
first_ticks  <int64>
second_ticks <int64>
```

`-q` 与 `-v` 同现时 `-q` 优先。

失败场景：

- 缺参数 / 多余位置参数 / 未知 flag / `--tolerance` 缺参数 → 退出码 **2**（解析期，人类轨写 stderr；`--json` 解析错误返回 usage envelope）
- 空路径 → `error.code="invalid_path"`，退出码 **3**
- `--recursive` 时任一侧不是目录（文件与目录混用或两个文件）→ `error.code="invalid_path"`，退出码 **3**
- Linux 递归遇到非 UTF-8 目录项名称 → `error.code="invalid_path"`，退出码 **3**
- 非法 duration → `error.code="invalid_duration"`，退出码 **3**
- 显式路径是链接或重解析点 → `error.code="not_a_file"`，退出码 **3**
- 路径不存在，或递归扫描中消失 → `error.code="not_found"`，退出码 **4**
- 无权读取属性 / mtime，或递归扫描中无权枚举目录 → `error.code="permission_denied"`，退出码 **5**

比较完成且第一参数 mtime **严格新于** 第二（超出容差）→ 退出码 **0**（`ok=true`）。
比较完成且第一参数更旧（超出容差）→ 退出码 **1**（`error.code="not_newer"`，`result` 仍给出报告）。
比较完成且两路径 mtime **相同或落入容差** → 退出码 **1**（`error.code="equal"`，`result` 仍给出报告；人类轨 `newer equal`，JSON `newer="equal"`）。**不用退出码 2 表示相同。**

### 2.3 stdin 批处理

不从 stdin 读取路径对。单独的 `-` 是字面路径。

### 2.4 示例即契约（`--help` 内嵌，每条都有对应测试）

准备两个现有文件 `source.txt`、`build.txt` 和两个目录 `src`、`build`。以下五次比较中，第一侧严格更新返回 0，其余正常比较返回 1。第三条将一秒以内的差异视为相同，最后一条才检查子项并显示两侧证据路径。

```sh
newerx source.txt build.txt
newerx --json source.txt build.txt
newerx --tolerance 1s source.txt build.txt
newerx src build
newerx --recursive src build
```

以下两条分别输出补全脚本和手册，重定向会创建或覆盖文件。

```sh
newerx --completion bash > newerx-completion.bash
newerx --man > newerx.1
```

[实物行为测试](../../xutils-dotnet/tests/Newerx.Tests/task_acceptance.py) 使用临时夹具运行这些示例。原仓库样本仍用于独立回归。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

**检查语义（写死）**：newerx 回答「第一参数是否严格更新」（超出 `--tolerance` 才算严格）。`--recursive` 时「mtime」指有效 mtime。

- **第一参数 mtime 超出容差且新于第二 → 0**。
- **否则（更旧、相同、或落入容差）→ 1**。相同时 JSON 用 `newer="equal"` 区分，退出码仍为 1。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 / 结果为是 | 第一参数 mtime 超出容差且新于第二；帮助、版本、man、completion 成功 |
| 1 | 一般性失败 / 结果为否 | 第一参数更旧，或两路径 mtime 相同 / 落入容差；标准输出或错误输出写入失败 |
| 2 | 用法错误 | 未知 flag、缺少或多余路径参数、`--tolerance` 缺参数 |
| 3 | 输入无效 | 空路径、非法路径、链接或重解析点、非法 duration、`--recursive` 时任一侧不是目录 |
| 4 | 资源不存在 | 第一或第二路径不存在；递归扫描中路径消失 |
| 5 | 权限不足 | 无权读取属性 / mtime；递归扫描中无权读取后代属性或枚举目录 |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | 预留（本版无超时控制，不会出现） |

本版实际可能出现的退出码：**0、1、2、3、4、5**。退出码 124 预留不出现。缺省仍禁止「文件 vs 不存在」走比较：不存在 → **4**，不是 1。递归扫描失败同样不走 0/1。

## 4. JSON 输出

[JSON Schema](../schemas/newerx-output.schema.json) 描述单次比较的输出。递归证据路径成对出现，扫描失败时整个 `result` 为 `null`。

### 4.1 Envelope

第一参数更新（缺省，无证据字段）：

```json
{
  "tool": "newerx",
  "version": "0.5.4",
  "command": "newerx",
  "ok": true,
  "result": {
    "first": "a.txt",
    "second": "b.txt",
    "first_mtime": "2026-09-17T06:00:00.0000000Z",
    "second_mtime": "2026-09-17T05:00:00.0000000Z",
    "newer": "first"
  },
  "error": null
}
```

第二参数更新（`ok=false` 且 `result` 仍给出报告；`error.code="not_newer"`）：

```json
{
  "tool": "newerx",
  "version": "0.5.4",
  "command": "newerx",
  "ok": false,
  "result": {
    "first": "a.txt",
    "second": "b.txt",
    "first_mtime": "2026-09-17T05:00:00.0000000Z",
    "second_mtime": "2026-09-17T06:00:00.0000000Z",
    "newer": "second"
  },
  "error": {
    "code": "not_newer",
    "message": "first is not newer"
  }
}
```

mtime 相同或落入容差（`ok=false`；`error.code="equal"`；退出码仍为 **1**，不是 2）：

```json
{
  "tool": "newerx",
  "version": "0.5.4",
  "command": "newerx",
  "ok": false,
  "result": {
    "first": "a.txt",
    "second": "a.txt",
    "first_mtime": "2026-09-17T06:00:00.0000000Z",
    "second_mtime": "2026-09-17T06:00:00.0000000Z",
    "newer": "equal"
  },
  "error": {
    "code": "equal",
    "message": "mtime is equal"
  }
}
```

`--recursive` 成功时 `result` 在 `newer` 之后增加两个必填字符串（缺省模式这两个键不出现，不是 `null`）：

```json
{
  "tool": "newerx",
  "version": "0.5.4",
  "command": "newerx",
  "ok": true,
  "result": {
    "first": "left",
    "second": "right",
    "first_mtime": "2026-06-01T12:00:00.0000000Z",
    "second_mtime": "2026-01-01T00:00:00.0000000Z",
    "newer": "first",
    "first_evidence_path": "C:\\tree\\left\\sub\\nest\\winner.txt",
    "second_evidence_path": "C:\\tree\\right"
  },
  "error": null
}
```

I/O / 用法类、尚未形成报告时：`ok=false`，`result` 为 `null`，`error` 非空。平坦设计下 `command` 恒为 `"newerx"`。

`first_mtime` / `second_mtime` 为 UTC ISO-8601（`Z` 后缀）。**不**把 `tolerance` 或路径种类写入 result。

### 4.2 result schema

| 字段 | 可空性 | 说明 |
|------|--------|------|
| `first` | 否 | 第一路径（调用方原样） |
| `second` | 否 | 第二路径（调用方原样） |
| `first_mtime` | 否 | 第一路径 UTC mtime。缺省为节点自身；`--recursive` 为有效 mtime |
| `second_mtime` | 否 | 第二路径 UTC mtime。缺省为节点自身；`--recursive` 为有效 mtime |
| `newer` | 否 | `"first"` / `"second"` / `"equal"` |
| `first_evidence_path` | 仅 `--recursive` | 第一侧证据的绝对路径。缺省模式无此键 |
| `second_evidence_path` | 仅 `--recursive` | 第二侧证据的绝对路径。缺省模式无此键 |

人类轨与 `--json` 轨共用 `NewerReport`（conventions §3.1）。缺省模式的字段集合与 v0.3.1 相同。

### 4.3 错误码（error.code）

`not_newer` · `equal` · `invalid_path` · `invalid_duration` · `not_a_file` · `not_found` · `permission_denied` · `usage`

`not_newer` 与 `equal` 只在比较成功且结果为否时与 `result` 一同出现。`invalid_duration` 在比较开始前出现，`result` 为 `null`。`invalid_path` 也用于 `--recursive` 遇到非目录。`not_a_file` 仅用于重解析点等非普通文件/目录；**普通目录不再使用此码**。`not_found` 与 `permission_denied` 在递归扫描中一旦出现，`result` 为 `null`，不附带部分赢家。

## 5. 平台与编码规则

- 路径参数在 Windows 上同时接受 `/` 与 `\`，Linux 按 POSIX 路径处理。证据绝对路径的分隔符随运行时平台。
- 比较时不读文件内容。文本摘要与静默行以 LF 换行，JSON 用宿主行尾。重定向为无 BOM 的 UTF-8
- mtime 一律按 UTC 比较与展示；不报告本地时区
- 路径打开与属性读取交给操作系统；递归遍历不打开文件内容，特殊文件（FIFO 等）只取属性时间
- 读 mtime 是 I/O，不得把文件系统当成纯函数
- 跨平台显式用例：Windows `/` 与 `\`；同一文件两次 → equal / 退出码 1；临时文件设定 mtime 间隔 ≥2s（避开 FAT 2s 粒度）的第一更新=0；容差内（例如 200ms 间隔 + `--tolerance 1s`）→ equal / 退出码 1；两目录比较只看节点 mtime（子文件刻意设得更新也不改变目录赢家）；文件 vs 目录混合在缺省模式下合法；`--recursive` 的深层文件、根目录、空目录、并列路径、非目录拒绝、重解析点不跟随

符号链接与 junction 的创建受平台权限约束。测试无法创建时必须写明原因并跳过，不得当成通过。权限测试只操作自建临时目录。

## 6. 非目标

- ❌ 不做 make / 构建系统 / 规则文件
- ❌ 不做 glob 多源（`newerx target src/**/*.cpp`）
- ❌ 不做 `--stale` 依赖图或依赖清单
- ❌ 缺省不递归；递归必须显式 `--recursive`，且只接受两个非重解析点目录
- ❌ 不做跟随重解析点 / 符号链接比较目标（重解析点根 → 退出码 3；嵌套重解析点不参与）
- ❌ 不做整树快照、文件锁、重试、取消协议或内容哈希
- ❌ 不做 atime / ctime / 创建时间比较（只比 LastWriteTimeUtc）
- ❌ 不做 touch、复制时间戳、修改文件时间
- ❌ 不做空文件/空目录检查（那是 emptyx）
- ❌ 不做行统计（那是 linex）、不做内容 diff（那是 diffline）、不做体积（那是 sizex）、不做树内最近变化列表（那是 recentx）
- ❌ 不做从 stdin 读路径对或 `-` 表示 stdin
- man 与 Bash/Zsh/PowerShell completion 按本版命令面交付。
- ❌ 不做修改系统状态的操作，因此不提供 `--dry-run`

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 解析 | 2.0.10 | ConsoleAppFramework | 与 pathx/linex/diffline 同一官方库；Microsoft Learn 确认 trim-friendly / AOT-capable | ✅ |
| System.Text.Json | envelope 源生成序列化 | 运行时自带（.NET 10） | Newtonsoft.Json | 禁反射序列化；`JsonSerializerContext` 源生成 | ✅ |

无第三方文件系统库。时长解析拷贝自 timex 的 `DurationParser`（延迟复用，不抽公共库）；与超时语义的差别见 §2.1.1（允许 0）。目录树遍历留在 Newerx 内部的显式栈，不提取公共扫描库。测试依赖（xunit 等）不入发布物。

### 7.2 交叉点文件（v0.1–v0.4 历史范围）

| 文件 | v0.1 | v0.2 | v0.3 | v0.4 | 说明 |
|------|------|------|------|------|------|
| `xutils-dotnet/XUtils.slnx` | 改 | 不改 | 不改 | 不改 | v0.1 已挂入 Newerx 与 Newerx.Tests |
| `scripts/smoke.ps1` | 改 | 改 | 改 | 改 | 只改 newerx 段：版本升到 0.4.0，并追加递归深层证据用例 |
| `README.md` | 改 | 改 | 改 | 改 | 只改 newerx 行 |
| `docs/conventions.md` | 不改 | 不改 | 不改 | 不改 | 不扩写全局规范 |
| `samples/generate.ps1` | 不改 | 不改 | 不改 | 不改 | `--help` 示例使用已有 `tree` 夹具 |

不改 diffline / emptyx / linex / kvx / gitwhy / runx 或其他工具行为与 golden。

## 8. AOT 发布配置（C# 线）

csproj 采用 [conventions.md §9.2](../conventions.md) 标准模板（`PublishAot` + `InvariantGlobalization` + `StripSymbols`）。`InvariantGlobalization` 已在 `Directory.Build.props` 全局启用。AOT 不支持交叉编译，各 RID 在对应平台编译（CI 矩阵见 conventions §11）。

| RID | 产物命名 |
|-----|----------|
| `win-x64` | `newerx.exe` |
| `linux-x64` | `newerx` |

体积与冷启动预算见 conventions §9.3。`JsonOut.ToolVersion` 与 csproj `<Version>` 必须同为 `0.5.4`。

## 9. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Newerx/` + `xutils-dotnet/tests/Newerx.Tests/`，挂入 `XUtils.slnx`
- 分层对齐 conventions §14：`Program.cs` 纯入口 + `Cli/` + `Cli/Commands/RootCommand.cs` + `Core/` + `Output/` + `Docs/`；目录不映射命名空间
- `NewerCompare.Compare(DateTime, DateTime, TimeSpan)` 纯函数，零 I/O，本版不改签名。`DurationParser` 不改。全局 flag 不改
- `RootCommand` 增加工具专有 `--recursive` 并传入 `CommandRuntime`。非递归仍走 `CommandRuntime.ReadMtimeUtc`
- `TreeMtime` 在 Newerx 内部用显式栈遍历。并列证据由与枚举顺序无关的选择函数决定：根优先，否则相对路径（`/` + Ordinal）最小。JSON 字段走源生成：缺省 `NewerResultDto` 不含证据键；仅递归比较完成时使用带证据字段的 DTO
- 命令级 golden：人类轨与 `--json` 轨双覆盖；`--help` 七条示例均有对应测试（§2.4）
- 必测：深层文件最新、根目录最新、空目录、空目录对非空目录、first/second/equal；容差内 equal 与容差外 first/second；缺省目录节点旧契约不变且 JSON 无证据键；同 mtime 根优先；相对路径 Ordinal 并列，且创建顺序与字典序相反（`/` 与 `\` 归一后 `a/b` 先于 `a0`）；`--recursive` 对 file/file、file/dir、dir/file 退出 3；嵌套 symlink/junction 不跟随、指向祖先不循环、显式链接根 `not_a_file`；无法创建链接时按平台跳过并写明原因；不可读子目录、扫描中消失、特殊文件不打开内容（权限与链接只碰自建临时目录）；深树显式栈；Windows `/` 与 `\`；JSON 证据路径、人类轨、quiet、verbose
- 交叉点（最小）：见 §7.2

## 10. 历史版本范围记录

v0.4 历史范围只交付 §2.0 的 v0.4.0 行（显式递归比较两棵目录树的有效最新 mtime 与证据路径）。make、glob 多源、`--stale`、内容 diff、最近文件列表、跟随重解析点、整树快照、atime/ctime 不得以“顺便”名义进入本版。

### v0.4.1 历史交付目标

- `--recursive` 为唯一新 flag。无新退出码、无新 error.code、不新增包、不改 AOT 模板、不改 `NewerCompare` 与 `DurationParser`。
- csproj `<Version>` 与 `JsonOut.ToolVersion` 均为 `0.4.1`。`-V/--version` 输出 `newerx 0.4.1`。
- 缺省模式的 result 字段集合与人类轨五行（除版本号外）与 v0.3.1 兼容。
- 独立附注标签 `newerx-v0.4.1`；保留 `newerx-v0.4.0` 与 `newerx-v0.3.1`。

### v0.4.1 兼容维护冻结（2026-11-23）

v0.4.1 修复 Windows 控制台使用 CP936 时标准输出和标准错误未按 UTF-8 写入的问题。`Main` 为两个流设置无 BOM 的 UTF-8 写入器，退出时通过 `finally` 恢复原写入器。`leaveOpen` 保留底层标准句柄。控制台代码页、标准输入、时间戳比较、CLI 和 JSON 字段、退出码及支持平台均不变。

回归覆盖标准流、五条帮助示例和 AOT 专项。在完整解决方案上运行测试，并在 Windows、Linux 原生环境核对 AOT 程序。
