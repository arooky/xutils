# linex — 文本行统计器

> 版本：v0.8.1 · 技术栈：C#/.NET · 修订：2026-12-30

> 遵循 [docs/conventions.md](../conventions.md) 全局契约

<details>
<summary>早期方案和版本沿革</summary>

> 分期依据：v0.3 已发布 `--histogram`（`linex-v0.3.0`，本版不覆盖）。v0.3.1 已发布行统计边界收紧（`linex-v0.3.1`，本版不覆盖）。v0.3.2 已发布多文件汇总 64 位累加（`linex-v0.3.2`，本版不覆盖）。v0.3.3 已发布显式非普通文件拒绝（`linex-v0.3.3`，本版不覆盖）。v0.4 已发布静态 `completion` / `man`（`linex-v0.4.0`，本版不覆盖）。v0.5 一次交付 `--text-metrics`（bytes、scalars、words），不拆成三个版本。不做语言识别、注释分类、cloc 报表、`--exclude` 或 `.gitignore`，不宣称 POSIX/GNU wc，不做磁盘分配或编码探测。

</details>

## v0.8.1 Linux 目录中无法解码的名称

`linex src` 递归统计目录并输出摘要。若 `x�.txt` 中间的 U+FFFD（字节 `EF BF BD`）和只有字节 `FF` 的另一个名称在解码后变成相同的字符串，按路径去重会漏掉一个文件，还可能报告统计完整。

对照 GNU findutils 4.10.0 的 `find . -type f -print0`，NUL 分隔的字节流可以区分两者。Linex 的路径用于打开文件、去重和显示，要求能无损表示为 Unicode。Linux 在已固定的目录中用 `readdir64` 单次读取原始名称，按目录记录长度限定读取范围，严格解码 UTF-8。合法的 U+FFFD 照常处理。只有通过解码的名称才参与后续排序、类型检查和扩展名筛选。Windows 继续使用原生的 Unicode 名称。

每个无法解码的名称跳过一次。文件类型和后缀均不作推断，即使设置了 `--extensions` 也记录错误。文本诊断指出所在目录，JSON 的 `result.errors[]` 以该目录为 `path`，`code` 为 `invalid_encoding`。保留其余统计，返回 1 和 `partial_failure`。如果错误发生在输入的 `--files0-from` 清单本身，仍在扫描前拒绝整份清单并返回 3。

## v0.8.0 定位最长行与超长行

查出超长行时，`--longer-than` 按路径和行号列出所有严格超出阈值的行。只要一个位置时，`-v` 的摘要追加 `longest_at 路径:行号`。没有任何行时显示 `longest_at 无行`。默认摘要和 `-q` 不变，依赖详细文本路径的调用者可改读 JSON 的 `longest_at`。

同机对照 [GNU wc 的最长显示行](https://github.com/coreutils/coreutils/blob/master/src/wc.c)，`wc -L` 以终端列宽衡量，字符宽度受区域设置影响。Linex 以 Unicode 标量计数，组合重音单独计一，非 BMP 表情计一。换行符不计入行长。无命中返回 0，负阈值或无效 UTF-8 返回 3。

计数器每次结行时记下第一行或严格更长的行。统计和量度共用同一遍读取，定位本身不保留正文。汇总按显示路径 Ordinal 顺序跳过零行文件，再从并列最长的文件中选首个，因此同一文件内取最小行号。全为空文件时没有实际位置。旧 `longest_path` 仍可指向排序靠前的空文件，不能据此推断存在第一行。

## v0.7.2 批量目录扫描

在含有多层子目录的目录中运行 `linex --extensions txt --json .`。每次展开目录只枚举一遍，先读本层文件，再按子目录名称的 Ordinal 降序深度优先进入子树。重复传入目录仍会复查。最终文件明细按显示路径的 Ordinal 升序输出，行命中再按行号排序。每个输入目录内，遍历错误按发现顺序列在文件读取错误之前，后者按路径升序排列。

- [.NET 的目录枚举](https://learn.microsoft.com/dotnet/api/system.io.directory.enumeratefilesystementries?view=net-10.0)允许逐项取名，重新遍历会再次查询目录。可在 PowerShell 中用 `[IO.Directory]::EnumerateFileSystemEntries('.')` 核对本层名称。目录不存在或禁止列出时会抛出异常。Linex 需要固定次序，并避免把枚举中途失败的目录当作完整输入，因此每层取完名称后才处理，复用同一列表的尾段排序并保留待访问的子目录。仍按原顺序复查各项属性，包括扩展名不匹配的项。文件与祖先目录仍核验实际句柄。扫描期间的变化可能导致跳过或错误，不提供文件系统快照。
- 同一次调用的普通文件复用读取缓冲区。每份文本独立判断 UTF-8、BOM、二进制前缀、换行和命中。统计完成后，报告接管明细列表，JSON 用[源生成的流式序列化](https://learn.microsoft.com/dotnet/api/system.text.json.jsonserializer.serialize?view=net-10.0)分块交给原标准输出。内存仍随未访问的目录项、祖先深度、去重键、统计明细、错误和命中数增长。文本与 JSON 保留相同的报告范围。
- 验收对照同机同构建类型的三轮完整结果及分配量，覆盖至少 5 万同级文件、扩展名全部排除、独立小文件、深层和多空目录。核对权限不足、目录变动、链接与硬链接、重复输入、管道、坏编码和部分失败。耗时与内存分别报告，不新增文件数上限。

## v0.7.1 路径去重与分块统计

在 Linux 建立目录 `ext/sub` 和指向它的符号链接 `link`，给 `ext/a` 写三行，给当前目录的 `a` 写一行。对照本机 `wc -l link/../a a`（uutils coreutils 0.10.0），两份文件应当合计四行。旧版 Linex 会根据参数顺序只保留一份。现在 `linex link/../a a --json` 保留两个显示路径，重复指定 `ext/a` 仍只计一次。与 wc 的换行计数有别，Linex 也会统计没有末尾换行的尾行。

- 对含有上级目录的 Unix 路径，在属性检查与计算去重键前，先用 `realpath` 解析到最后一个 `/..` 路径分量。其余部分留给原有的末段链接检查。路径清单、响应文件和位置参数采用相同的前缀规则。文件读取仍校验实际打开的句柄，目录遍历仍固定祖先句柄。输出保留首次收到的路径拼写，硬链接不同名称仍分别计数。
- 普通文件和重定向文本每块至多读取 64 KiB，跨块保留至多三个未完成的 UTF-8 字节、换行和分词状态。计数器不保留完整正文或单行。真实 Windows 控制台沿用 Unicode 文本输入。路径清单仍先读完并验证，记录、目录遍历、超长行命中和结果各有独立内存开销。
- 先完成读取，再按目录二进制前缀、严格解码结果判断。无效文件不会贡献超长行命中。单文件行数或行长超出 Int32 时返回 `metrics_overflow` 和退出码 3，避免回绕。
- 不可读的标准输入句柄用于文本时返回 1，在 stderr 提示检查管道或重定向。用于 `--files0-from -` 时按清单权限错误返回 5。
- 回归覆盖 1 字节分块、跨块 CRLF 和 Unicode 标量、截断尾部、清单重叠、实际管道及 16 MiB 单行。内存用例核对统计线程的托管分配量，不代表整个进程的峰值。

## v0.7.0 读取 NUL 路径清单

把查找结果作为一组明确路径交给原统计器。`linex --files0-from <file|-> [--extensions csv] [--histogram | --longer-than N | --text-metrics] [--json] [-q] [-v] [--no-color]`。例如 `linex --files0-from paths.bin --json`。传入一次，不能混用位置路径（包括 `--` 后路径和文本输入 `-`）或工件命令。用法错误为 2。

- 普通文件用同一文件句柄复核类型，拒绝末段链接、目录和设备。`--files0-from -` 从标准输入读取清单，单独位置参数 `-` 仍读取一份文本。清单每项为严格 UTF-8 字节并以单个 NUL 结束，不剥 BOM、不修剪空白或拆 CR/LF。路径相对本次工作目录。`-`、以减号或 `@` 开头的名称和 `man` 等均按字面文件名处理，清单不再解析命令选项或响应文件。
- 清单先整份读取并验证。零字节清单直接返回空报告，`result.files=0`、`result.lines=0`、`result.longest_path=null`，不回落到扫描当前目录。空项或末项缺 NUL 返回 `invalid_path` / 3，坏 UTF-8 返回 `invalid_encoding` / 3。清单或显式目标非普通输入（目标目录按原规则展开）返回 3，缺失 4，权限不足 5。目录内部分失败仍返回 1，成功 0。沿用原有双轨字段、目录扩展名过滤、按规范化绝对路径去重与稳定排序。
- 清单从同一次读取的原始字节预检。先完整校验 UTF-8，再检查末尾 NUL，最后检查首项或中间的空记录，错误优先级与整份解码一致。通过后才依次解码单条路径，不再保留整份 UTF-16 文本、逐项字符串集合和额外的字面标记数组。保留每次文件属性、类型和链接检查，随后按原有规范化路径去重。内存仍随原始清单字节数、不同文件及报告规模增长。
- 对照本机 WSL `wc (uutils coreutils) 0.10.0` 的 `wc --files0-from=-`，空清单返回 0，空项和单独连字符项返回 1，`/dev/null` 有无末尾 NUL 均返回 0。Linex 要求完整终止符以发现截断，清单中的连字符保留为字面名称，避免再次读取 stdin。无新增依赖，不解析 shell、不写回、不处理任意非 UTF-8 文件名字节。清单本身需要与输入字节数相应的空间。Windows/Linux x64 回归覆盖文件、管道、非法字节、空清单、字面名称、目录重叠和双轨。

## v0.6.2 日常帮助

先展示文本统计任务，说明输入文件和目录范围。前 15 行提供首条实际调用，完整参数继续可查。原有命令、数据输出和退出码不变。

## v0.6.1 兼容补丁

普通文件重定向及双流合写保留实际写入顺序。

## 1. 一句话定位

统计文本行数、查找超长行，并汇总文件或目录。可按目录扩展名过滤，附加UTF8字节、Unicode标量和空白分词统计，或查看固定四桶行长直方图。

## 2. 命令面

```
linex [options] [path...]
linex --completion <bash|zsh|pwsh>
linex --man

# 兼容旧调用；同名文件用 ./名称 或物理 -- 消歧
linex completion <bash|zsh|pwsh>
linex man
```

入口形态论证（conventions §1.1）：linex 的核心动作仍是"统计文本行"。`path` 是名词参数，选项只修饰扫描范围与输出形态。`--longer-than` 与 `--histogram` 都是同一动作上的投影，不是另一套动词；二者互斥。`--text-metrics` 仍是这个动作上的附加量度，不是另一个动词，并与上述两种投影互斥。v0.4 在这个平坦入口旁边只增加 `completion` 与 `man` 两个工件命令，**不**把统计改名为 `scan`，已有 `linex [options] [path...]` 调用不用改写。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 文件 / 目录 / stdin 行统计；总行、空行、非空、最长行；目录递归 + `--extensions` 过滤；双轨输出 | 最小可用集 |
| v0.2（已发布） | `--longer-than <N>`：列出 rune 长度 **大于** N 的行（路径+行号+长度；`-q` 只印路径:行号） | 超长行列表 |
| v0.3（已发布） | `--histogram`：按 rune 长度固定四桶 `0–40` / `41–80` / `81–120` / `121+` 计数（含空行） | 已发布 `linex-v0.3.0`（本版不覆盖） |
| v0.3.1（已发布） | 无新 flag。收紧行统计边界；按平台创建目录重解析点；子目录拒绝访问仍保留成功项 | 已发布 `linex-v0.3.1`（本版不覆盖） |
| v0.3.2（已发布） | 无新 flag。多文件汇总 `lines` / `empty` / `nonempty` 与直方图四桶按 64 位整数表示，合计超过 32 位不再回绕 | 已发布 `linex-v0.3.2`（本版不覆盖） |
| v0.3.3（已发布） | 无新 flag。显式非普通文件在读取前拒绝，退出码 **3**（`not_a_file`）。目录展开中的非普通项静默跳过，不写入 `errors` | 已发布 `linex-v0.3.3`（本版不覆盖） |
| v0.4（已发布） | `completion bash\|zsh\|pwsh` 与 `man` | 已发布 `linex-v0.4.0`（本版不覆盖）。静态补全脚本与 roff。不改行统计、不安装 profile |
| v0.5（已发布） | `--text-metrics`：一次启用 bytes、scalars、words | 与 `--histogram`、`--longer-than` 互斥。未启用时不出现 `metrics`。不拆成三个版本 |
| v0.5.1（已发布） | 无新 flag；修复零长度最长路径、可重复扩展名选项、PowerShell 弯单引号引用及 Windows 非 UTF-8 代码页的标准输出/诊断 | 维持行统计、量度、JSON 字段和退出码；不覆盖 `linex-v0.5.0` |
| **v0.6.0（已发布）** | 平坦补全/手册入口；真实终端Unicode、严格stdin、资源切换边界和任务帮助 | 保留原统计模型、既有裸命令和退出码 |
| 后续（仅记录不实现） | 语言识别、注释/空白分类、cloc 兼容报表、POSIX/GNU wc 兼容 | 明确非目标，见 §6 |

v0.3 兼容：不传 `--histogram` 时，扫描规则、人类轨摘要、`--longer-than` 行为、退出码与 `--json` 字段（除 `version`）与 v0.2 一致。v0.3.3 不新增 flag、不改 result 字段名、JSON number 类型、排序与退出码；符号链接、stdin `-`、`--extensions` 与双轨输出形状不变。显式 FIFO、socket、字符设备与块设备在打开前退出码 **3**。目录内同类项不计入 `items`，也不写入 `errors`。汇总计数仍按 64 位整数表示。单文件 `items[]` 计数仍为 32 位整数。v0.4 不改变上述统计规则与 result 字段。v0.5 不改变行统计、末尾换行、BOM 剥离、目录 NUL 跳过、排序、去重与部分失败语义。不传 `--text-metrics` 时，人类轨与 `--json` 字段集合与 v0.4 相同，`metrics` 键不出现；唯一允许的版本字节变化是 `-V` 与 envelope `version` 为 `0.5.0`。不调用 `completion` / `man` 时，stdout 仍只是统计结果。

v0.5.1 仅修复已复现的兼容缺陷：零长度最长行按既定 Ordinal 规则选路径；`--extensions/-e` 按已承诺的可重复选项累积，每次只消费一个值，缺值仍为用法错误；PowerShell 单引号路径引用同时转义 ASCII 单引号、U+2018 与 U+2019；真实进程的 stdout/stderr 明确使用无 BOM UTF-8，不依赖 Windows 控制台代码页且不切换宿主代码页。stdin 仍走原始字节和严格 UTF-8 解码。无新命令、字段、退出码或平台承诺。

后续扩展**不得**把 linex 做成代码统计平台。

### 2.0.1 同名文件与响应文件

解析前显式提供框架根标识，用户首路径仍完整保留。原始参数决定旧裸工件分类，物理 `--` 后路径直接交业务、仍不展开响应文件。保留默认启用的响应文件：官方分词器、逐行空白/整行注释、BOM/引号、相对进程cwd的嵌套及合法普通文件链接；单次解析缓存、显式栈检测循环。响应文件非阻塞打开后校验同句柄普通类型，保持共享读锁及释放；不可读、循环或非普通资源归解析用法错误2，不扩展跨工具框架、不改变文本编码语义。

fd0独立裁定：本轮原生AOT动态观察再次记录启动时fd0被系统探测文件及最终`/dev/urandom`复用；只终止观察器自建进程并保留原超时，不计为“关闭fd0已修复”。Main只能读取当时句柄，不能还原exec前关闭历史；无限设备无EOF不等于不可读句柄。实际同一只写句柄得到退出1、空stdout及标准流失败诊断；`/dev/null` EOF仍成功，普通文件锁拒绝及释放恢复另行验证。保持既有stdin设备兼容，不扩展默认拒绝范围；该历史场景不是本版不可读句柄门禁失败，不阻断既定交付。macOS未验证。Linux目录祖先pin依赖`/proc/self/fd`，不能据Linux实测宣称其他平台等价通过。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4） |
| `-q, --quiet` | 只输出结果本身：默认人类轨一行四个整数 `lines empty nonempty longest`；`--text-metrics` 时在其后追加 `bytes scalars words`；`--longer-than` 时每行只印 `path:line`；`--histogram` 时一行四个桶计数。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式：无 `--longer-than` / `--histogram` 时，人类轨在摘要前输出每个计入文件的一行明细；`--text-metrics` 时该行带逐文件量度。有 `--longer-than` 或 `--histogram` 时不改变列表/直方图列 |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本。版本输出 `linex 0.8.1`。出现在工件命令上时同样优先短路，不输出脚本或手册 |

本工具无修改系统状态的操作，故不提供 `--dry-run`。

工具专有选项：

| Flag | 默认 | 说明 |
|------|------|------|
| `--extensions, -e` | 不过滤 | 目录展开时按扩展名过滤（逗号分隔，如 `cs,md`）；可重复。不作用于显式文件与 stdin |
| `--longer-than <N>` | 关 | 列出 Unicode 标量个数 **大于** N 的行。N 为非负十进制整数。缺省值 / 非整数 → **2**。负数 → **3**（`invalid_longer_than`；须写成 `--longer-than=-1`，否则 `-1` 会被当成未知 flag）。无配对 `--no-longer-than` |
| `--histogram` | 关 | 按 rune 长度固定四桶计数。布尔开关，无取值。无配对 `--no-histogram`。与 `--longer-than` 或 `--text-metrics` 同现 → **2** |
| `--text-metrics` | 关 | 一次启用 bytes、scalars、words。布尔开关，无取值。无配对 `--no-text-metrics`。与 `--histogram` 或 `--longer-than` 同现 → **2**（读取输入前）。可与 `--extensions`、路径、stdin、`--json`、`-q`、`-v`、`--no-color` 组合 |
| `--completion <shell>` | 关 | 生成Bash、Zsh或PowerShell补全，shell仅为bash/zsh/pwsh；独立使用，不组合统计参数、路径、`--json`或`--man` |
| `--man` | 关 | 输出完整手册；独立使用，不组合统计参数、路径、`--json`或`--completion` |

### 2.2 参数与行为

#### `[path...]` — 待统计的文件、目录或 stdin

省略路径时默认统计当前目录 `.`。可给多个路径，结果**合并为一份汇总**（同一规范化路径只计一次）。路径为 `-` 时，把 stdin **整份**当作一个名为 `-` 的文本。

```bash
linex samples/fixtures/tree/src/main.cpp          # 统计单个文件
linex --extensions md --json samples/fixtures/tree  # 目录展开并按扩展名过滤，输出 envelope
linex --longer-than 10 samples/fixtures/tree/src/main.cpp  # 列出超过 10 个 rune 的行
linex --histogram samples/fixtures/tree/src/main.cpp  # 按固定四桶输出行长分布
linex --text-metrics samples/fixtures/tree/src/main.cpp  # 附加字节、标量与空白分词
linex -q --text-metrics samples/fixtures/tree/src/main.cpp  # 安静模式在四列后追加三项
linex completion bash                                 # 输出 Bash 补全脚本
linex man                                             # 输出 roff 手册页
```

输入来源：

- 给出文件路径：按文件读取；Windows 上路径同时接受 `/` 与 `\`
- 给出目录时递归展开普通文件。Linux 先检查目录项名称，无法按 UTF-8 解码的项记入 `errors`。其余项按类型处理，符号链接、junction、其他重解析点和 FIFO 等非普通文件不进入、不当文本、不记入 `errors`。
- 显式路径本身是重解析点 → `not_a_file`，退出码 **3**，不打开链接目标
- 显式路径是 FIFO、socket、字符设备、块设备或其他非普通文件 → `not_a_file`，退出码 **3**，读取内容前判定，不打开
- 参数为 `-`：把 stdin 的**原始字节**整份当作一份 UTF-8 文本（名为 `-`）。非法 UTF-8 → 退出码 **3**（不经控制台编码把非法字节换成 U+FFFD）
- `--extensions` **只过滤目录展开**；显式文件参数与 stdin 始终计入
- 以 `-` 开头且不是单独 `-` 的参数视为未知 flag；真实文件名以 `-` 开头时请写 `./-file`
- 空路径字符串 → 退出码 **3**

行规则（v0.1 定稿，v0.3 沿用）：

- 编码：输入按 **UTF-8** 处理；UTF-8 BOM 可接受并剥离后再统计
- 换行：识别 `LF` / `CRLF` / 单独 `CR`；行长度**不含**换行符
- 空文件 → 0 行；末尾换行**不**额外产生空行（`a\n` 为 1 行）
- 无结尾换行的最后一行仍计入
- **空行**：去掉换行后长度为 0，或每个 Unicode 标量均为空白（`Rune.IsWhiteSpace` / Unicode White_Space，如 U+00A0、U+3000）。U+200B 等格式字符不是空白，该行非空
- **最长行 / `--longer-than` / `--histogram` 长度**：该行 Unicode 标量个数（rune count，不是 UTF-16 代码单元、不是显示列）。非 BMP 标量（如 U+1F600）计 1；组合字符序列按标量个数计，不按字素簇
- 目录展开时，前 8 KiB 含 `NUL` 的文件视为二进制并跳过（计入 `errors`，退出码 1）。NUL 出现在第 8192 字节之后仍按文本。显式文件参数即使含 `NUL` 也按 UTF-8 文本统计（U+0000 计入 rune，不套用目录二进制规则）
- 重叠路径按规范化绝对路径去重（Windows 上忽略大小写）

成功时人类轨（默认，无 `--longer-than`、无 `--histogram`）输出摘要，字段来自同一 `LineReport`：

```
files      3
lines      42
empty      8
nonempty   34
longest    87
longest_in src/foo.cs
```

- `files`：计入的文件数（含 stdin 这一份）
- `lines` = `empty` + `nonempty`。汇总的 `lines` / `empty` / `nonempty` 按 64 位整数累加并输出；单个文件的这三项仍为 32 位整数。多个各自未超过 32 位的文件合计可以超过 2^31−1，不得回绕成负数
- `longest_in`：拥有最长行的文件路径；0 个文件时省略该行，JSON 中为 `null`
- 并列最长时取遍历中先出现的那一个（文件按 Ordinal 路径排序后稳定）；计入的文件即使全为空文件或仅空行，最长为 0 时也返回首个路径。仅没有计入文件时 `longest_path` 为 `null`

`-q` 且无 `--longer-than`、无 `--histogram` 时 stdout 仅：

```
42 8 34 87
```

`-v` 且非 `-q`、无 `--longer-than`、无 `--histogram` 时，摘要前先输出每个文件一行（空格对齐）：`lines empty nonempty longest path`。`-q` 与 `-v` 同现时 `-q` 优先。

#### `--longer-than <N>` — 超长行列表（v0.2）

比较为严格大于：`rune_count > N`。行号 **1-based**，切分规则与摘要统计相同。命中按文件路径 Ordinal、再按行号升序。stdin 的 `path` 为 `-`。

人类轨（默认）stdout **改为列表**，不再打印 `files/lines/...` 摘要块。每行：

```
src/foo.cs:42 187
```

即 `{path}:{line} {length}`。列表不着色（信息不依赖颜色）。无命中时 stdout 为空，退出码仍为 **0**（列出完成，不是检查类「结果为否」）。

`-q` 时每行只印：

```
src/foo.cs:42
```

`--json` 时 stdout 仍是 envelope：保留 v0.1 汇总字段，并写入 `longer_than` 与 `hits`（见 §4）。JSON 轨不受 `-q` 影响。部分失败时仍列出已统计文件中的命中，`errors` 非空，退出码 **1**。

#### `--histogram` — 行长四桶（v0.3）

按该行 Unicode 标量个数归入**固定四桶**（闭区间，桶界写入本契约）：

| 桶 | 条件 |
|----|------|
| `0-40` | `0 <= rune_count <= 40` |
| `41-80` | `41 <= rune_count <= 80` |
| `81-120` | `81 <= rune_count <= 120` |
| `121+` | `rune_count >= 121` |

规则：

- **含空行**：空行（含仅空白行）按其 rune 长度入桶；长度为 0 的空行计入 `0-40`
- 空文件（0 行）四桶均为 0
- 多文件 / 目录 / stdin 合并为一份直方图（同一 `LineReport`）。四桶汇总按 64 位整数累加；单文件分桶仍为 32 位整数
- 切分、编码、换行规则与摘要 / `--longer-than` **同一次切分**，禁止第二套长度算法
- 不做语言识别、不做注释分类、不输出 cloc 报表；直方图只是行长分布

人类轨（默认）stdout **改为四行计数**，不再打印 `files/lines/...` 摘要块。标签右对齐宽度与摘要标签相同（10）：

```
0-40       12
41-80      8
81-120     3
121+       1
```

四行之和等于 `lines`。列表着色规则与摘要标签相同（信息不依赖颜色）。

`-q` 时 stdout 仅一行四个整数（四列）：

```
12 8 3 1
```

顺序固定：`0-40` `41-80` `81-120` `121+`。

`--json` 时 stdout 仍是 envelope：保留 v0.1 汇总字段，并写入 `histogram`（见 §4）。不传 `--histogram` 时 **不出现** `histogram` 键。JSON 轨不受 `-q` 影响。部分失败时仍给出已统计文件的直方图，`errors` 非空，退出码 **1**。

`--histogram` 与 `--longer-than` 同现 → 退出码 **2**（`error.code="usage"`；两个投影互斥）。人类轨写 stderr；若 `--json` 已进入命令动作则输出 envelope。

#### `--text-metrics` — 字节、标量、空白分词（v0.5）

一次启用三项，不拆成三个版本。与 `--histogram`、`--longer-than` 互斥：任一组合在**读取输入之前**返回退出码 **2**（`error.code="usage"`）。可与其余现有输入和遍历选项组合，包括 `--extensions`、多路径、目录、stdin `-`、`--json`、`-q`、`-v`、`--no-color`。

复用一次严格 UTF-8 解码和现有行统计，不第二次读取文件。现有 `lines` / `empty` / `nonempty` / `longest`、末尾换行、BOM 剥离、目录前 8 KiB NUL 跳过、路径排序与去重、部分失败语义全部保留。

| 字段 | 含义 |
|------|------|
| `bytes` | 成功解码输入的原始 UTF-8 字节数，包含前导 BOM 和换行 |
| `scalars` | 去掉**唯一**前导 UTF-8 BOM 之后的全部 Unicode 标量数。换行计入；CRLF 计两个。补充平面字符计 1。中间再次出现的 U+FEFF 计入 |
| `words` | 以 `Rune.IsWhiteSpace` 划分的最长非空白序列数量。连续中文是一个词。组合字符与 ZWJ 不另行分词。U+00A0 是空白，U+200B 不是。这是空白分词，不是自然语言分词 |

规则：

- 非法 UTF-8 在解码失败时退出，不给出量度。显式文件与 stdin 为退出码 **3**（`invalid_encoding`）；目录内个别文件仍进入 `errors`，已成功文件的量度照常汇总，退出码 **1**
- 三个数在逐文件与汇总上都是非负 Int64。单文件在同一次分块读取时累计，汇总用 checked 加法。任一字段合计超出 Int64 → 退出码 **3**（`error.code="metrics_overflow"`），`result` 为 `null`，不回绕，也不改交一份部分报告
- 未启用时 `FileStat` 与 `LineReport` 都不带 `metrics`，旧人类轨与 JSON 字段集合不变
- 不宣称完全兼容 POSIX/GNU `wc`。不做磁盘分配统计、任意二进制大小或编码探测；那些分别是 sizex、encx 的职责。目录内被跳过的二进制文件不进入 `bytes`

启用时默认人类轨在原摘要后追加三行（标签宽度仍为 10）：

```
bytes      25
scalars    25
words      6
```

`-q` 时在原四列后追加三项，顺序固定：

```
1 0 1 24 25 25 6
```

即 `lines empty nonempty longest bytes scalars words`。

`-v` 且非 `-q` 时，每个计入文件的明细在原四列后、路径前追加该文件的 `bytes scalars words`。

`--json` 时 `result.metrics` 与每个 `items[]` 的 `metrics` 为同一对象形状 `{ "bytes", "scalars", "words" }`，三个数都出现。不传该 flag 时这些键都不出现。

失败场景：

- 顶层路径不存在 → `error.code="not_found"`，退出码 **4**
- 顶层路径无权访问 → `error.code="permission_denied"`，退出码 **5**
- 显式文件不是普通文件——对显式路径：普通目录=展开；符号链接 / junction / 其他重解析点以及其他非普通文件（FIFO、socket、字符设备、块设备） → `error.code="not_a_file"`，退出码 **3**（读取前判定，不跟随、不打开）。目录展开中的非普通文件静默跳过，不写入 `errors`
- 显式文件 / stdin 非法 UTF-8 → `error.code="invalid_encoding"`，退出码 **3**
- `--extensions` 分词后为空（如 `--extensions ,`）→ `error.code="invalid_extensions"`，退出码 **3**
- `--longer-than` 为负数 → `error.code="invalid_longer_than"`，退出码 **3**
- `--longer-than` 缺省值或无法解析为整数 → 退出码 **2**
- `--histogram` 与 `--longer-than` 同现 → `error.code="usage"`，退出码 **2**
- `--text-metrics` 与 `--histogram` 或 `--longer-than` 同现 → `error.code="usage"`，退出码 **2**（尚未读取输入）
- 单文件行数或行长超出 Int32，或文本量度汇总超出 Int64 → `error.code="metrics_overflow"`，退出码 **3**，`result` 为 `null`
- 目录展开中个别文件读失败 / 非法 UTF-8 / 二进制跳过 / 子目录无权列出 → 汇总仍输出已统计文件，`errors` 非空，退出码 **1**，`error.code="partial_failure"`。无权列出的子目录记 `errors[].code="permission_denied"`，不丢掉同层已成功的文件
- 未知 flag → 退出码 **2**（解析期，人类轨写 stderr；`--json` 未成功进入命令动作时不保证 envelope）

### 2.3 stdin 批处理

v0.3 **不做**逐行路径批处理。`-` 表示把 stdin **整份**当作一份文本统计。从 stdin 读路径列表见 §6。

### 2.4 示例即契约

以下八条写入 `--help`，每条都有对应测试：

```bash
linex samples/fixtures/tree/src/main.cpp
linex --extensions md --json samples/fixtures/tree
linex --longer-than 10 samples/fixtures/tree/src/main.cpp
linex --histogram samples/fixtures/tree/src/main.cpp
linex --text-metrics samples/fixtures/tree/src/main.cpp
linex -q --text-metrics samples/fixtures/tree/src/main.cpp
linex completion bash
linex man
```

夹具由 `samples/generate.ps1` 幂等生成。契约是命令行、字段形状与退出码；`main.cpp` 夹具内容为一行 C++ 占位，断言 `lines=1`；第三条断言该行 rune 长度大于 10 且人类轨含 `main.cpp:1`；第四条断言该行（24 个 rune）落入 `0-40` 桶。另用合成短/长行文件断言四桶边界与计数。第五条断言该文件（`int main() { return 0; }\n`，25 字节）的行统计仍是 `lines=1`、`longest=24`，且 `bytes=25`、`scalars=25`、`words=6`。第六条断言安静模式为 `1 0 1 24 25 25 6`。第七条断言 stdout 为 Bash 补全脚本且退出码 0；第八条断言 stdout 为 roff 且含 USAGE。

### 2.5 `completion` 与 `man` — 静态工件（v0.4）

默认入口仍是 `linex [options] [path...]`。省略路径时统计当前目录，`-` 仍把 stdin 整份当作一份文本。不新增 `scan` 子命令。

```text
linex completion <bash|zsh|pwsh>
linex man
```

裸词 `completion` 与 `man` 是工件命令，不是扫描路径。同名文件或目录写成 `./completion`、`./man`，或放在 `--` 之后：

```bash
linex ./man                 # 统计名为 man 的路径
linex -- completion         # 统计名为 completion 的路径
linex -e man ./src          # man 是 -e/--extensions 的值，不是 man 命令
linex --longer-than 10 ./man
```

选项值不是命令。`-e` / `--extensions` 与 `--longer-than` 的下一个参数，以及 `--extensions=...`、`--longer-than=...`、`-e=...` 的等号右侧，只当作选项值。`--longer-than man` 是非法整数（退出码 **2**），不输出手册页。`--` 之后的位置参数一律是路径，即使写成 `man` 或 `completion`。

成功时 stdout **只有**一份静态脚本或 roff：UTF-8、无 BOM、LF 行尾，多次运行字节相同，退出码 **0**。不扫描路径，不读 stdin，不创建目录，不修改 shell profile。stdin 即使保持打开且没有数据，命令也立即结束。

| 输入 | 结果 |
|------|------|
| `completion bash` / `zsh` / `pwsh` | 对应静态补全脚本 |
| `man` | 静态 roff（含 USAGE、真实选项、退出码、至少两条可运行示例） |
| 缺少 shell、shell 不是上述三者（含 `fish`、`cmd`、`powershell` 与大小写变体）、多余位置参数 | 退出码 **2**，stdout 空 |
| `--json` 出现在工件命令之前或之后 | 退出码 **2**，stdout 空，诊断在 stderr。不输出 envelope，不新增 JSON 模型 |
| `--extensions` / `-e` / `--longer-than` / `--histogram` / `--text-metrics` 出现在工件命令之前或之后 | 退出码 **2**。不得静默忽略 |
| `-q` / `--quiet`、`-v` / `--verbose`、`--no-color` | 接受，不改变工件字节 |
| `-h` / `--help`、`-V` / `--version` | 与统计入口相同，优先于工件输出和解析错误 |

补全脚本覆盖全部真实 flag、shell 枚举 `bash|zsh|pwsh`，以及统计时的路径上下文。`--longer-than` 的数值位置和 `--extensions` / `-e` 的扩展名位置不补路径。PowerShell 在当前词为空且脚本没有任何输出时会退回路径补全，因此这些位置以及 `man`、已写完 shell 的 `completion` 会给出两个非路径占位 `''` / `""`，避免插入文件。每条路径候选都按该 shell 引用。PowerShell 把路径放进单引号，使分号、`$`、反引号、括号、空格和单引号都按字面插入（内部单引号写成 `''`）。名为 `man` 或 `completion` 的路径候选写成 `./man`、`./completion`，避免补全结果变成工件命令。脚本只在当前进程 source 或注册，不写 profile。

## 3. 退出码表

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 统计/列出/直方图完成且无跳过项（含 `--longer-than` 零命中、空直方图）；或 `completion` / `man` 工件已写出 |
| 1 | 一般性失败 / 结果为否 | 目录展开部分文件跳过或读失败（仍给出可统计部分） |
| 2 | 用法错误 | 未知 flag、非法选项组合、`--longer-than` 缺值或非整数、`--histogram` 与 `--longer-than` 同现、`--text-metrics` 与 `--histogram` 或 `--longer-than` 同现；工件命令缺少 shell、shell 非法、多余参数；工件命令上出现 `--json`、`--extensions` / `-e`、`--longer-than`、`--histogram` 或 `--text-metrics` |
| 3 | 输入无效 | 非法 UTF-8（显式文件/stdin）、空路径、非普通文件、非法 `--extensions`、负的 `--longer-than`、文本量度汇总超出 Int64 |
| 4 | 资源不存在 | 顶层路径不存在 |
| 5 | 权限不足 | 无权读取顶层路径 |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | 预留（v0.3 无超时控制，不会出现） |

v0.3、v0.4 与 v0.5 实际可能出现的退出码：0、1、2、3、4、5。`--longer-than` 零命中不是退出码 1。`--histogram` 四桶全 0 不是退出码 1。`--text-metrics` 不新增 10–63 码。量度汇总溢出是退出码 3，不是 1。工件命令的失败只使用退出码 2，也不产生 JSON envelope。

## 4. JSON 输出

### 4.1 Envelope

成功（无 `--longer-than`、无 `--histogram`、无 `--text-metrics`；含最长行位置）：

`completion` / `man` 没有机器轨。`--json` 与二者同现时退出码为 **2**，stdout 为空，诊断写 stderr。不为工件增加 DTO 或 `JsonSerializable`。

```json
{
  "tool": "linex",
  "version": "0.8.1",
  "command": "linex",
  "ok": true,
  "result": {
    "files": 3,
    "lines": 42,
    "empty": 8,
    "nonempty": 34,
    "longest": 87,
    "longest_path": "src/foo.cs",
    "longest_at": {"path": "src/foo.cs", "line": 1, "length": 87},
    "items": [
      {
        "path": "src/foo.cs",
        "lines": 20,
        "empty": 4,
        "nonempty": 16,
        "longest": 87
      }
    ],
    "errors": []
  },
  "error": null
}
```

`--longer-than` 成功时，在上述 `result` 上**追加**（不删原字段）：

```json
{
  "tool": "linex",
  "version": "0.8.1",
  "command": "linex",
  "ok": true,
  "result": {
    "files": 1,
    "lines": 1,
    "empty": 0,
    "nonempty": 1,
    "longest": 24,
    "longest_path": "samples/fixtures/tree/src/main.cpp",
    "longest_at": {"path": "samples/fixtures/tree/src/main.cpp", "line": 1, "length": 24},
    "items": [
      {
        "path": "samples/fixtures/tree/src/main.cpp",
        "lines": 1,
        "empty": 0,
        "nonempty": 1,
        "longest": 24
      }
    ],
    "errors": [],
    "longer_than": 10,
    "hits": [
      {
        "path": "samples/fixtures/tree/src/main.cpp",
        "line": 1,
        "length": 24
      }
    ]
  },
  "error": null
}
```

不传 `--longer-than` 时 **不出现** `longer_than` / `hits` 键。传了但零命中：`hits` 为 `[]`，`longer_than` 仍为 N。

`--histogram` 成功时，在 v0.1 汇总字段上**追加** `histogram`（不删原字段；不出现 `longer_than` / `hits`）：

```json
{
  "tool": "linex",
  "version": "0.8.1",
  "command": "linex",
  "ok": true,
  "result": {
    "files": 1,
    "lines": 1,
    "empty": 0,
    "nonempty": 1,
    "longest": 24,
    "longest_path": "samples/fixtures/tree/src/main.cpp",
    "longest_at": {"path": "samples/fixtures/tree/src/main.cpp", "line": 1, "length": 24},
    "items": [
      {
        "path": "samples/fixtures/tree/src/main.cpp",
        "lines": 1,
        "empty": 0,
        "nonempty": 1,
        "longest": 24
      }
    ],
    "errors": [],
    "histogram": {
      "0-40": 1,
      "41-80": 0,
      "81-120": 0,
      "121+": 0
    }
  },
  "error": null
}
```

不传 `--histogram` 时 **不出现** `histogram` 键。四键始终同时出现；空文件四值均为 0。`histogram` 四桶之和等于 `lines`。

`--text-metrics` 成功时，在 v0.1 汇总字段上**追加** `metrics`（不删原字段；不出现 `longer_than` / `hits` / `histogram`）。`items[]` 同步追加逐文件 `metrics`：

```json
{
  "tool": "linex",
  "version": "0.8.1",
  "command": "linex",
  "ok": true,
  "result": {
    "files": 1,
    "lines": 1,
    "empty": 0,
    "nonempty": 1,
    "longest": 24,
    "longest_path": "samples/fixtures/tree/src/main.cpp",
    "longest_at": {"path": "samples/fixtures/tree/src/main.cpp", "line": 1, "length": 24},
    "items": [
      {
        "path": "samples/fixtures/tree/src/main.cpp",
        "lines": 1,
        "empty": 0,
        "nonempty": 1,
        "longest": 24,
        "metrics": {
          "bytes": 25,
          "scalars": 25,
          "words": 6
        }
      }
    ],
    "errors": [],
    "metrics": {
      "bytes": 25,
      "scalars": 25,
      "words": 6
    }
  },
  "error": null
}
```

不传 `--text-metrics` 时 **不出现** `metrics` 键。三个数同时出现，均为 JSON number（Int64，不回绕）。汇总溢出时不输出上述 result，改为 `ok=false`、`result=null`、`error.code="metrics_overflow"`。

部分失败（`ok=false` 且 `result` 仍给出已统计部分；`error.code="partial_failure"`）：

```json
{
  "tool": "linex",
  "version": "0.8.1",
  "command": "linex",
  "ok": false,
  "result": {
    "files": 1,
    "lines": 10,
    "empty": 1,
    "nonempty": 9,
    "longest": 40,
    "longest_path": "a.txt",
    "longest_at": {"path": "a.txt", "line": 1, "length": 40},
    "items": [
      {
        "path": "a.txt",
        "lines": 10,
        "empty": 1,
        "nonempty": 9,
        "longest": 40
      }
    ],
    "errors": [
      {
        "path": "b.bin",
        "code": "binary_file",
        "message": "skipped binary file: 'b.bin'"
      }
    ]
  },
  "error": {
    "code": "partial_failure",
    "message": "1 path(s) skipped"
  }
}
```

I/O / 用法类、尚未形成报告时：`ok=false`，`result` 为 `null`，`error` 非空。平坦设计下 `command` 恒为 `"linex"`。

### 4.2 result schema

| 字段 | 可空性 | 说明 |
|------|--------|------|
| `files` | 否 | 计入的文件数（32 位整数） |
| `lines` | 否 | 总行。汇总按 64 位整数表示，JSON 仍为 number |
| `empty` | 否 | 空行。汇总按 64 位整数表示，JSON 仍为 number |
| `nonempty` | 否 | 非空行。汇总按 64 位整数表示，JSON 仍为 number |
| `longest` | 否 | 全局最长行 rune 数（32 位整数）；无文件时为 0 |
| `longest_path` | 无文件时 `null` | 拥有最长行的路径 |
| `longest_at` | 零行时 `null` | 首个实际最长行的位置 `{path, line, length}`，行号从 1 起，长度按 Unicode 标量计 |
| `items` | 否（可空数组） | 每个计入文件一份 `FileStat` |
| `errors` | 否（可空数组） | 跳过项；无跳过时为 `[]` |
| `longer_than` | 仅 `--longer-than` 时出现 | 阈值 N |
| `hits` | 仅 `--longer-than` 时出现 | 超长行命中；零命中为 `[]` |
| `histogram` | 仅 `--histogram` 时出现 | 四桶对象；键为 `0-40` / `41-80` / `81-120` / `121+`。汇总值为 64 位非负整数，JSON 仍为 number |
| `metrics` | 仅 `--text-metrics` 时出现 | `{ bytes, scalars, words }`，三个数都不可空，均为非负 Int64，JSON 仍为 number |

`items[]`：`path`, `lines`, `empty`, `nonempty`, `longest`（均不可空，单文件计数仍为 32 位整数）。不含 per-file 直方图。仅 `--text-metrics` 时追加 `metrics`（三个 Int64）。多文件合计的 `lines` / `empty` / `nonempty` 与 `histogram` 四桶按 64 位整数表示，可以超过 2^31−1，不得回绕。`metrics` 合计用 checked Int64，超出则退出码 **3**，不回绕。

`hits[]`：`path`, `line`（1-based）, `length`（rune 数）；均不可空。不包含行文本。

`errors[]` 包含 `path`、`code`、`message`。名称解码失败时 `path` 指向所在目录，正文解码失败时指向文件。

人类轨与 `--json` 轨共用 `LineReport`（conventions §3.1）。

### 4.3 错误码（error.code）

`partial_failure` · `invalid_encoding` · `invalid_path` · `invalid_extensions` · `invalid_longer_than` · `metrics_overflow` · `not_a_file` · `not_found` · `permission_denied` · `binary_file` · `usage`

`binary_file` 只出现在 `result.errors[]`（目录展开跳过），不单独作为进程级失败码。

## 5. 平台与编码规则

- 路径参数在 Windows 上同时接受 `/` 与 `\`；Linux/macOS 按 POSIX 路径
- 所有文本输入按 UTF-8 处理（conventions §4）；UTF-8 BOM 可接受
- 换行风格只影响切分，不报告 LF/CRLF（那是 encx 的领域）
- 扩展名匹配使用 **OrdinalIgnoreCase**（`cs` 与 `.CS` 相同）；路径比较 Windows 上忽略大小写，其他平台 Ordinal
- 目录展开不跟随重解析点（不进入、不把链接当文本、不记入 `errors`）。显式给出的重解析点同样不跟随，退出码 **3**（`not_a_file`）
- 显式非普通文件（FIFO、socket、字符设备、块设备）在真正读取前判定类型，退出码 **3**（`not_a_file`），不打开。符号链接仍按重解析点处理，不改为跟随目标
- 目录展开中的非普通文件静默跳过，不写入 `errors`，与重解析点相同。探测期间路径消失为 `not_found`，权限不足为 `permission_denied`
- Unix 用跟随链接的 `statx`（不可用时 `stat`）判定已经不是重解析点的路径。Windows 显式路径用 `GetFileType`；目录遍历只看属性（非目录、非重解析项视为普通文件），不为每个目录项 `CreateFile`
- 读文件是 I/O，不得把文件系统当成纯函数

## 6. 非目标

- ❌ 不做语言识别、按语言汇总（那是 cloc / scc 的领域）
- ❌ 不做注释 vs 代码 vs 空白的分类全家桶
- ❌ 不做可配置桶宽、可配置桶数、按字节/显示列分桶
- ❌ 不做编码探测或转码（那是 encx）
- ❌ 不做体积统计、磁盘分配或任意二进制大小（那是 sizex）。`--text-metrics` 的 `bytes` 只计成功解码的 UTF-8 原文，不是文件分配块
- ❌ 不宣称完全兼容 POSIX/GNU `wc`，也不做自然语言分词
- ❌ 不做空文件/空目录检查与删除（那是 emptyx）
- ❌ 不做从 stdin 逐行读路径列表
- ❌ 不做 `--exclude` glob、尊重 `.gitignore`、跳过 `node_modules` 默认黑名单
- ❌ 不做并行扫描、进度条
- ❌ 不把 `completion` / `man` 安装进 shell profile，不做运行时生成，也不做 fish / nushell / cmd 补全（v0.4 只交付 bash、zsh、pwsh 与 man 的静态工件）
- ❌ 不改 encx 行为与 golden

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 解析 | 2.0.10 | ConsoleAppFramework | 与 pathx/jsoncheck 同一官方库；Microsoft Learn 确认 trim-friendly / AOT-capable | ✅ |
| System.Text.Json | envelope 源生成序列化 | 运行时自带（.NET 10） | Newtonsoft.Json | 禁反射序列化；`JsonSerializerContext` 源生成 | ✅ |

无第三方解析库。测试依赖（xunit 等）不入发布物。

## 8. AOT 发布配置（C# 线）

csproj 采用 [conventions.md §9.2](../conventions.md) 标准模板（`PublishAot` + `InvariantGlobalization` + `StripSymbols`）。`InvariantGlobalization` 已在 `Directory.Build.props` 全局启用。AOT 不支持交叉编译，各 RID 在对应平台编译（CI 矩阵见 conventions §11）。

| RID | 产物命名 |
|-----|----------|
| `win-x64` | `linex.exe` |
| `linux-x64` | `linex` |

体积与冷启动预算见 conventions §9.3。`JsonOut.ToolVersion` 与 csproj `<Version>` 必须同为 `0.8.1`。文件类型探测使用 `LibraryImport`，因此 `AllowUnsafeBlocks` 打开；不新增包依赖。`TextMetrics` 登记 `LinexJsonContext`。工件文本仍是编译期常量。

## 9. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Linex/` + `xutils-dotnet/tests/Linex.Tests/`，已挂入 `XUtils.slnx`（本版不改 slnx）
- 分层对齐 conventions §14：`Program.cs` 纯入口 + `Cli/` + `Cli/Commands/RootCommand.cs` + `Core/` + `Output/` + `Docs/`；目录不映射命名空间
- `LineCounter.Count` 纯函数，零 I/O；超长行命中、四桶直方图与摘要在同一次切分中收集。`--text-metrics` 在同一次严格解码之后用同一份文本计算量度，Core 不依赖 CLI 解析类型；文件/目录/stdin 读取仍在 `CommandRuntime`，不第二次读文件
- 命令级 golden：人类轨与 `--json` 轨双覆盖；`--help` 八条示例均有对应测试（§2.4）；合成短/长行文件断言桶计数与边界（40/41、80/81、120/121）
- 汇总溢出：用合成 `FileStat` 覆盖多文件合计超过 32 位。断言总行数不回绕、`lines = empty + nonempty`、四桶之和等于 `lines`，且人类轨与 JSON 轨都写出大于 32 位的正确整数。单文件行计数模型保持 32 位整数。文本量度另用合成 `TextMetrics` 覆盖 Int64 边界，不生成巨型文件；溢出为 `metrics_overflow` / 退出码 3
- 必测跨平台用例：CRLF 与 LF 行数/行号/分桶一致；混合换行；UTF-8 BOM；非法 UTF-8（显式文件与重定向 stdin 退出 3，目录内个别文件进入 `errors` 且成功项仍输出）；UTF-8 中文、非 BMP、组合字符按 rune 而非 UTF-16/显示列；Unicode 空白空行；Windows 路径 `/` 与 `\`；末尾换行不产生额外空行；`--longer-than` 严格大于且零命中退出 0；负阈值退出 3；`--histogram` 含空行、固定桶界，与 `--longer-than` 同现退出 2；目录前 8 KiB 含 NUL 才跳过二进制，显式含 NUL 文件按文本；目录内不跟随重解析点（Windows 为真实 junction，Unix 为真实目录符号链接，覆盖越界与循环），显式重解析点退出 3；子目录无权列出时其余文件仍计入。文件符号链接无法创建时用 xUnit `Fact.Skip` 报告跳过，不能当成通过
- v0.5 必测：空文件、仅 BOM、纯换行、混合 CR/LF/CRLF、末行无换行、ASCII、补充平面、组合字、ZWJ、NBSP、零宽空格、连续中文与含空白中文、非法 UTF-8、stdin 原始字节、多文件汇总、目录 NUL/重解析点跳过、部分失败。断言 `bytes` / `scalars` / `words` 的准确值，且旧行统计不变。未启用时 JSON 无 `metrics`。与 `--histogram` / `--longer-than` 同现时在读取前退出 2。工件命令拒绝 `--text-metrics`
- Linux 进程级：显式 FIFO 与存在的 `/dev/null` 退出 3（`not_a_file`）；含 FIFO 的目录退出 0，FIFO 不在 `items`，`errors` 为空。用例带超时，超时则终止进程树。FIFO 只建在临时目录并删除
- 工件：`Docs/CompletionScripts` 与 `Docs/ManPage` 为静态模板。命令面守护测试枚举真实 flag、shell 枚举，并断言 man 含 USAGE、选项、退出码与至少两条可运行示例。补全在临时 shell 里实际加载，检查路径候选的引用和 `--longer-than` / `--extensions` 值位置不补路径；不修改 profile。roff 只用本机已有的 groff / nroff / mandoc，缺失则跳过并报告，不把未验证的检查接进 CI
- 版本核对覆盖 `-V`、JSON、帮助、手册、输出 Schema 和清单规模测试。

## 10. v0.5 范围冻结

v0.3 只交付 `--histogram`。v0.3.1 不新增 flag，只收束已有行统计边界。v0.3.2 不新增 flag、不升 minor，只把多文件汇总计数改为 64 位整数，避免合法大文件合计回绕。v0.3.3 不新增 flag、不升 minor、不改依赖，只让显式非普通文件在打开前退出 3，并让目录中的非普通项静默跳过。v0.4 只交付静态 `completion` 与 `man`。v0.5 只交付 `--text-metrics` 这一次的 bytes、scalars、words。语言识别、注释分类、cloc 报表、可配置桶宽、`--exclude`、`.gitignore`、流式大文件重构、并行扫描、自然语言分词、wc 兼容、磁盘分配与编码探测不得以“顺便”名义进入本版。
