# emptyx — 空文件与空目录检查器

> 状态：v0.5.3 普通目录分批扫描 · 技术栈：Go · 版本目标：0.5.3

[日常用法与示例](../user/tools/emptyx.md) · [源码版本核对](../workflow/version-index.md)

> 遵循 [docs/conventions.md](../conventions.md) 全局契约

<details>
<summary>早期方案和版本沿革</summary>

> 分期依据：v0.3 已发布 `--max-depth` / `--exclude`。v0.4 只做 **`-L/--follow`**：跟随目录符号链接与 Windows junction 进入目标，祖先链判环。缺省不跟随，列出行为与 v0.3 兼容。不做 `--remove`（即便带 `--dry-run` 也不做）。
> emptyx 是 Go 项目（`xutils-go/`）的第六个工具，与 waitx / retryx / sizex / portcheck / dnsx 同线。落地路径：`cmd/emptyx` + `internal/emptyx/{cli,core,output}`（避开 sizex 已占用的 `internal/{cli,core,output}`）。`release-go.yml` 的 `emptyx-v*` 已覆盖。

</details>

## v0.5.3 普通目录分批扫描

例如 `emptyx --kind dir demo` 即使在开头找到一个空目录，也要检查余下的名字和子树。对照 [Go 标准库目录读取接口](https://go.dev/src/os/dir.go)，`os.ReadDir("demo")` 一次返回按文件名排序的目录项，失败时可能同时返回部分条目和错误。这里改用打开目录后的 `File.ReadDir(n)`，以正数分批取目录项。目录项的类型只用于安排处理顺序，仍以 `Lstat` 确认当前对象。每批数量只影响单批工作内存和单次读取的范围，不限制目录大小。

- 普通目录读到 `io.EOF` 才算枚举完成。只请求目录、只请求文件、遇到隐藏项或匹配排除规则，都不能提前结束本层。只有抵达深度边界、不再访问子项时，才在读到第一个名字后结束。未读到任何名字且正常结束，才可报告空目录。
- 普通目录中无须输出的普通文件只计数，跳过被排除的项。需要处理的子项按文件名排序，保持错误和跳过链接的深度优先顺序。进入下一层之前关闭目录。多根按参数顺序去重，最终结果仍按展示路径排序。待处理的子目录、链接、命中和错误较多时，内存仍随之增长。
- 打开或枚举失败时，丢弃该目录尚未确认的子项。根失败不返回部分报告，深层失败记录该目录并保留其它成功分支。已经读到的名字在查询时消失，按子项访问失败处理，父目录仍非空。扫描不提供原子快照，新增或删除的条目是否可见取决于文件系统和时机。
- 验收包括首项及末项命中、无命中、五万同级文件、多层和多空目录。核对读取项数、取消、句柄释放、权限、部分读取错误、增删、链接、去重、访问计数与输出顺序。对同一夹具重复测量实物与核心扫描分配。

## v0.5.2 深度边界按需读取

该版普通目录遍历沿用 Go 标准库 `os.ReadDir` 的按文件名排序结果，保留跨目录和多根结果的最终排序。执行 `emptyx --max-depth 0 demo` 时，直接子目录只请求一个目录项（`File.ReadDir(1)`）。打开或读取失败仍记录错误，未取得目录项且读到 `io.EOF` 才认定为空。发现首项后不再继续枚举，后续批次可能出现的错误也不再探测。

例如 `demo/a` 为空、`demo/b` 只有 `.hidden`、`demo/c` 只有 `skip.txt` 时，`emptyx --max-depth 0 --exclude skip.txt demo` 只报告 `demo/a`。排除项、隐藏项和链接都占用实际目录项，未进入的子项不计入访问统计。

## v0.5.1 保留目录参数指向的对象

Unix 按文件系统顺序解析目录中的链接和其后的 `..`。例如 `link` 指向 `real/target` 时，扫描 `link/../data` 应检查 `real/data`。递归和展示路径均保留该参数，便于重新打开。Windows 维持既有平台规则。终点链接策略、排除模式、退出码与 JSON 结构不变。

多根扫描时，词法绝对路径相同但对应不同对象的项不得互相覆盖。重复输入仍只展示一次。通过两个有同名空文件的根校验子目录、排除、深度、JSON、quiet 和 NUL 清单。

## v0.5.0 路径清单与扫描修正

将命中项交给按 NUL 分隔路径的下游工具，文件名中的空格、制表符与换行都原样保留。用现有 pflag 和 Go 标准库实现，复用排序、去重后的 `EmptyReport.Items`，不增加依赖、不读取 stdin、不删除文件。默认显示、JSON 字段与退出码表不变。另修复目录链接根带尾分隔符时意外进入目标、Linux 文件名含反斜杠时深度虚高两处问题。

- 对标 Ubuntu GNU findutils 4.10.0 本机实验。在只含空文件 `file` 的目录执行 `find . -empty -print0 | od -An -tx1` 得到 `2e 2f 66 69 6c 65 00`，缺失根报错并退出 1。沿用每项末尾的 NUL，保留 emptyx 自己的路径展示、排序和缺失根退出码 4。
- Windows/Linux x64 验收覆盖尾分隔符链接、跟随、祖先环、权限、深度与排除、示例、零命中、参数冲突、部分失败和输出故障，逐字节核对路径清单。全量门禁与实物检查按任务卡执行。

## v0.4.5 日常使用

根帮助首例为 `emptyx --kind file .`。只读查找当前目录树里的零字节文件。结果为空时也能成功退出。未知选项、缺值和无效选项值在标准错误中用中文说明。保留原有机器错误消息、默认结果、退出码和参数语义。

## v0.4.3 输出失败契约修复

人读/quiet 与 JSON 结果在 stdout 写入失败时诊断到 stderr 并返回 1。已写出的部分字节无法撤回，不在损坏的 stdout 上追加错误 envelope。帮助、版本、业务结果与成功路径的诊断输出均检查首个写入错误；短写且未返回 error 按 io.ErrShortWrite 处理，失败后不再向同一底层流写入。退出码优先级：已有业务非零码保持；仅原成功（0）转换为 I/O 失败（1）。正常数据内容与 JSON 字段保持不变。回归通过真实 CLI 注入立即失败与部分写入后失败的 writer，保留旧红新绿证据；不新增 flag 或依赖。 Unix 原生 fd1/fd2 的真实无读端管道可能在错误返回给 CLI 前由 Go 默认 SIGPIPE 终止；本次 Linux 实测为信号 13（父进程 returncode=-13，shell 常呈现 141），不把该平台信号终止冒写成显式返回 1。上述退出码优先级适用于能够返回到 CLI 的 I/O 错误。

## v0.4.4 帮助与代表任务示例

0.4.3 已修复输出失败契约，本补丁不重做。旧根帮助示例只扫描 `samples/fixtures/tree`（该夹具无空项），能证明“空结果仍成功”，却教不会用户如何找到空文件或空目录。本版只改帮助文案、示例行为测试与相应文档/smoke 断言，不改扫描语义。

- 根帮助说明：默认扫描省略路径时的当前目录并递归、只读不删除、默认不跟随目录链接（`-L` 才跟随）、无空项仍退出 0。
- 主要示例改为“找零字节文件”（`--kind file`）与“找空目录并排除构建目录”（`--kind dir --exclude build`），另保留 `--json`、`--max-depth 0`、`-q` 三条常用示例；全部以用户自己的目录 `.` 运行，不依赖仓库夹具。
- 帮助保留简短退出码层次，完整错误细节留在本设计与参考文档；不引入删除、stdin、补全或 man，不新增 flag，不改 JSON 字段与退出码语义。
- 示例测试改为在 `t.TempDir()` 自建的树（零字节文件、非空文件、空目录、非空目录、`build/` 内含空项、嵌套子目录）中实际命中，断言命中集合、排序、`--exclude` 效果与人类/JSON 双轨一致；空结果成功、错误输入、深层部分失败、权限、链接与 0.4.3 输出故障测试全部保留。
- 用户文档补充“准备演示目录”的 PowerShell 与 bash 步骤，两平台分别实跑验证。
- 版本源 `core.Version`、README、smoke 断言与 envelope `version` 同步为 `0.4.4`；不覆盖既有标签。

## 1. 一句话定位

emptyx 检查用户指定路径下的**零字节文件**与**空目录**并列出；**默认只读、不删除**。可用 `--kind` / `--max-depth` / `--exclude` 收窄范围；`-L/--follow` 进入目录链接。

核心边界（防止功能膨胀）：

- 只报告「空」，不统计体积（那是 sizex）、不读文本做行统计（那是 linex）。
- 只区分零字节普通文件与空目录；不做 `--remove`，不做 deep-empty 全家桶。
- 文件系统是 I/O，不是纯函数；测试用 `t.TempDir()` 实建树，禁止把遍历当成纯计算。

### 1.1 与 sizex / linex 的分界

| | emptyx | sizex | linex |
|--|--------|-------|-------|
| 动作 | 列出空项 | 统计体积 | 统计文本行 |
| 读内容 | 不读（只看 `Size()` / `ReadDir`） | 不读内容，累加字节 | 读文本分行 |
| 「空」 | 零字节文件 / 无目录项的目录 | `0 B` 仍是体积结果 | 空行 = 空白行，不是空文件 |
| 删除 | 不做 | 只读 | 只读 |

脚本里「这里有哪些空文件/空目录」用 emptyx；「这块占多少字节」用 sizex；「有多少行」用 linex。`--max-depth` / `--exclude` / `-L` 只收窄或扩展 emptyx 的扫描范围，不得把 emptyx 做成 sizex。

### 1.2 对标与取舍

| 工具 | 核心能力 | emptyx 采纳 | emptyx 不采纳 |
|------|----------|-------------|---------------|
| `find -empty` | 列出空文件与空目录 | 只读列出、递归；缺省不跟随链接 | `-delete`、谓词组合、`-depth` 全家桶 |
| `find -L` | 跟随目录链接进入目标 | `-L/--follow` 仅目录符号链接与 junction；祖先链判环 | 跟随文件符号链接并当成普通文件；`--no-follow` 成对 flag |
| `rmdir` | 删除空目录 | 空目录判定（无目录项） | 任何删除 |
| GNU `find -empty` 对目录 | 目录无条目即为空 | 同左 | 把「只含空文件的目录」也当空（deep-empty） |
| sizex / hashx `-L` | 祖先链判环（Unix `dev+inode`，Windows 卷序列号+文件索引）；兄弟 DAG 不是环 | 文档语义对齐；**不复制源码** | 不引入 `-x` / `--max-visited` / `--no-follow` / 进度 |
| sizex / recentx `--exclude` | glob 排除 | 分隔符归一 `/` 后 `path.Match`；相对路径 + 裸名；可重复 OR | 不复制 sizex / recentx 源码 |

入口形态（conventions §1.1）：只有一个核心动作——「列出指定路径下的空项」，故 **平坦式**（无子命令）。`path` 是名词参数；`--kind` / `--max-depth` / `--exclude` / `-L/--follow` 是修饰。

## 2. 命令面

```
emptyx [选项] [路径...]
```

`command` 字段恒等于工具名 `emptyx`（对齐 sizex / dnsx / linex 平坦式惯例）。

| 位置参数 | 约束 |
|----------|------|
| `[路径...]` | 0 个时默认当前目录 `.`；可多个；UTF-8；Windows 同时接受 `/` 与 `\` |
| 空字符串 / 仅空白 | 输入无效（退出码 **3**），不发起遍历 |

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 递归列出零字节文件与空目录；多路径；JSON 机器轨；不跟随链接 | 最小可用集；已实现、合入 master 并以 `emptyx-v0.1.0` 打标签发布 |
| v0.2（已发布） | `--kind file\|dir`：可重复或逗号分隔；缺省等于两者都列出 | 已实现、合入 master 并以 `emptyx-v0.2.0` 打标签发布 |
| v0.3（已发布） | `--max-depth <N>`（0=仅顶层，缺省不限制）；`--exclude <glob>` 可重复 | 已实现、合入 master 并以 `emptyx-v0.3.0` 打标签发布 |
| v0.4（已发布） | `-L/--follow`：跟随目录符号链接与 Windows junction 进入目标；祖先链判环 | 已发布 `emptyx-v0.4.0`（本补丁不覆盖）。不传 `-L` 时列出行为与 v0.3 相同（当时 envelope `version` 为 `0.4.0`） |
| v0.4.1（已交付补丁） | 无新 flag。用真实目录树锁住空文件、空目录、过滤计数、跟随判环和字面路径的现有契约 | 不扩命令面；envelope 与 `-V` 为 `0.4.1`；不覆盖 `emptyx-v0.4.0` |
| **v0.4.2（已交付补丁）** | 修复扫描根能 `Lstat` 但不能 `ReadDir` 时错误归为深层部分失败的问题 | 普通根、多根中的拒绝根及 `-L` 根目录链接均返回 `5 / permission_denied`、`result=null`；深层错误仍保留部分结果；无新 flag |
| v0.4.3（已交付补丁） | 修复结果写入 stdout 失败被误报为成功 | 首错后不再写同一流，成功路径转退出码 1；已有业务非零码保留；不新增 flag |
| **v0.4.4（已交付补丁）** | 重写根帮助与代表任务示例，示例改为实际找到空项的行为测试 | 不改扫描语义、flag、JSON 字段或退出码；版本串同步 `0.4.4` |
| v0.4.5 | 日常帮助、错误提示与首例 | 保留原有参数 |
| v0.5.0 | `-0/--zero` 路径清单、链接根与深度修正 | 默认文本与 JSON 结构不变 |
| 后续候选（仅记录不实现） | `--remove`（必须 `--dry-run` 可测） | 见 §6 |

v0.4 兼容说明：不传 `-L/--follow` 时，扫描范围、`--kind` 过滤、人类轨 `kind<TAB>path`、`-q` 仅路径、`--max-depth` / `--exclude` 与 v0.3 相同。JSON `result` 增加 `follow`（bool，缺省 `false`）。不新增 `kinds` 字段。后续扩展**不得**把 `--remove` 做成无 `--dry-run` 的删除。

v0.4.1 兼容：命令面与 v0.4.0 相同，不新增 flag，不改变扫描语义。只把已进 master 的只读扫描边界回归收进本标签。envelope `version` 与 `-V` 为 `0.4.1`。

v0.4.2 兼容：恢复已有顶层权限错误契约；此前误报 `1 / partial_failure` 的根目录枚举失败改为退出 5，JSON 不返回先前根的部分结果。默认不跟随链接、深层目录部分失败与祖先链判环不变。envelope `version` 与 `-V` 为 `0.4.2`。不引入依赖、删除能力或新输出字段。

v0.4.4 兼容：命令面、扫描规则、JSON schema 与退出码表与 v0.4.3 相同，只改帮助文案、示例测试、用户演示步骤与版本串。envelope `version` 与 `-V` 为 `0.4.4`。

### 2.1 全局 flag（继承全局契约）

保留 flag 语义严格遵循 conventions §1.2，长 flag 一律 kebab-case，不改义。

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `EmptyReport` |
| `-0, --zero` | 路径清单，每项以 NUL 结束，可与 `-q` 共用，与 `--json` 互斥（§4.4） |
| `-q, --quiet` | 只输出路径，默认每行一个，`-0` 时按 NUL 分隔；抑制 stderr 详细信息；**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 向 **stderr** 输出遍历摘要（访问文件/目录数、跳过的链接、空项计数）；`-vv` 追加每个跳过的链接路径；**stdout 结果轨不受 verbose 影响** |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用 |
| `--kind <token>` | 只列出指定种类（§2.1.1） |
| `--max-depth <N>` | 限制相对扫描根的深度（§2.2.1） |
| `--exclude <glob>` | 排除匹配 glob 的路径，可重复（§2.2.2） |
| `-L, --follow` | 跟随目录符号链接与 Windows junction 进入目标（§2.2.3）；缺省不跟随 |
| `-h, --help` | 帮助，含 ≥2 条真实可运行示例（§2.4） |
| `-V, --version` | 版本，输出 `emptyx 0.5.3` |

**不提供 `--dry-run`**：emptyx 默认不修改系统状态，扫描是只读遍历；`--dry-run` 无意义、不实现。本版也不做 `--remove`，因此没有「先 dry-run 再删」的路径。

**不提供 `--no-follow`**：conventions §1.2 不鼓励成对 `--xxx`/`--no-xxx`（`--no-color` 除外）。sizex 的 `--no-follow` 是该工具的显式豁免，emptyx 不复制。缺省即不跟随。

### 2.1.1 `--kind`（v0.2，本版保留）

取值只能是小写 `file`、`dir`（与 JSON `items[].kind` 相同）。**不是** `FILE`、`files`、`directory`。

- 可重复：`--kind file --kind dir`
- 可逗号分隔：`--kind file,dir`；逗号两侧空白忽略
- 可混用：`--kind file --kind dir,file`
- 重复 token 去重（并集）：`--kind file --kind file` 等于只开 `file`
- **缺省**（未出现 `--kind`）等于两者都开，与 v0.1 列出行为兼容
- 未知 token（`foo`、`FILE`、`files`）、解析后为空（`--kind ,`）→ `error.code="usage_error"`，退出码 **2**
- `--kind` 缺值 → pflag 用法错误，退出码 **2**

过滤发生在写入 `items` 时：未选中的 kind 不进入 `items`。随后按 `items` 重算 `empty_files` / `empty_dirs`，与人类轨同源。`--kind file` 时 `empty_dirs=0` 且不输出 dir 行；`--kind dir` 时 `empty_files=0` 且不输出 file 行。

`--verbose` 的 `visited files/dirs` 是实际发生的 I/O 访问计数：不受 `--kind` 裁剪，但受 `--exclude` / `--max-depth` 裁剪（被跳过的子树不再访问）。`-L` 进入的目录计入 visited。`empty_files` / `empty_dirs` 与结果轨一致。

### 2.2 扫描规则

「空」的定义（写死）：

- **空文件**：`Lstat` 后为普通文件且 `Size()==0`。不打开、不读内容。仅含空白或换行的文件字节数 > 0，**不是**空文件。
- **空目录**：读到末尾且目录项数量为 **0**（Go 的 `ReadDir` 不含 `.` / `..`）。目录里只要有任意条目（含空文件、子目录、链接）就**不是**空目录——「只含空文件的目录」是 deep-empty，本版不做。
- 顶层路径本身若是空目录或零字节文件，列入结果（仍受 `--kind` / `--max-depth` / `--exclude` 过滤；扫描根自身不参与 `--exclude` glob）。
- 顶层路径是非空目录时，递归其子树（受 `--max-depth` 限制），**不**把该顶层目录自身报成空。

链接与重解析点（缺省，与 v0.3 相同）：

- **不跟随**符号链接 / junction / 其它重解析点：不进入、不把链接本身报成空文件或空目录。
- Windows：凡带 `FILE_ATTRIBUTE_REPARSE_POINT` 的项一律跳过（不复制 sizex 的 ReparseTag 精判）。
- Unix：`ModeSymlink` 跳过。
- 被跳过的链接仍占用父目录的一个目录项，因此父目录不是空目录。

其它：

- 设备文件、socket 等非普通文件、非目录：跳过，不报为空项。
- 多路径：分别扫描后合并；按展示路径 **Ordinal** 稳定排序；同一规范化绝对路径只保留首次（Windows 比较时忽略大小写）。去重键用 `filepath.Abs`，Unix 含中间父目录分量的不同写法发生键冲突时另核对实际对象，**不** `EvalSymlinks`（否则兄弟 DAG 会被去重吞掉）。
- 先对全部顶层路径做 `Lstat`：任一不存在 → 退出码 **4**（不遍历）；任一顶层无权限 → 退出码 **5**（不遍历）。
- 顶层目录的 `Lstat` 成功不保证可枚举；实际进入扫描根的 `ReadDir` 若因权限失败，同样返回 **5**、`permission_denied`、`result=null`，人类轨 stdout 为空。即使先前扫描根已发现空项，也不输出该部分报告。`-L` 跟随的顶层目录链接适用相同规则，错误展示保留输入的链接路径；不传 `-L` 时仍只跳过链接。
- 深层遍历出错（子项无权限等）：跳过该子树，记入 `result.errors`，继续，退出码 **1**。
- 遍历中先应用 `--exclude`，再应用 `--max-depth`（排除判断先于深度截断；被排除项不占用深度层级）。`--kind` 在写入 `items` 时过滤。跟随发生在排除与深度判断之后：被排除的链接不进入；深度截断的子树不进入。

#### 2.2.1 `--max-depth`（v0.3）

深度按**相对扫描根的路径分隔段**计算：只数本机路径分隔符。Linux 下 `a\b` 是一个文件名，反斜杠不增加深度。`--exclude` 的 glob 归一规则仍按 §2.2.2。扫描根下的直接文件与直接子目录深度为 **0**；`sub/z.txt` 与 `sub/empty` 为 1；`sub/deep/z.txt` 为 2。扫描根本身（相对路径 `.`）视为深度 0，若它是空目录或零字节文件仍可列入结果。跟随后的词法路径同样按段计深（`via-link/z.txt` 为 1）。

- **省略**（flag 未出现）：不限制，整棵树递归，与 v0.2 相同。
- **`0`**：只列出扫描根下的直接空文件与空目录（含根自身若为空），不进入子目录继续列出更深空项。判定某个深度 0 的子目录是否为空仍对该目录请求一个目录项，但随后不再下钻。
- **`N ≥ 1`**：只列出深度 ≤ N 的空项；当目录内直接子项的深度会超过 N 时不再下钻，不发起更深 I/O。扫描根始终进入，以便列出深度 0 的子项。
- **不是** GNU `find -maxdepth`：find 把起始点 `.` 算作深度 0、其下文件为 1。emptyx 的 `0` 明确表示「仅顶层」。
- JSON：未指定时 `max_depth` 为 `null`；指定时为整数值（含 `0`）。
- 无短 flag（不用 `-d`，避免与 sizex 的深度/输出语义混淆）。
- 负值 → `error.code="invalid_max_depth"`，退出码 **3**。缺值 → pflag 用法错误，退出码 **2**。
- 命中深度截断本身不产生新退出码（过滤，不是错误）。

#### 2.2.2 `--exclude`（v0.3）

口径对齐 sizex / recentx v0.2（文档语义，**不复制源码**）：

- **匹配算法**：相对扫描根的路径与 pattern 都先把 `\` 归一为 `/`，再用标准库 `path.Match`（零新依赖、跨平台 `'/'` 语义）。
- **层级穿透**：对每个节点取 `filepath.Rel`（失败时退回完整路径），对相对路径与裸文件名各匹配一次，以支持 `--exclude "build"` 命中任意深度下的 `build`。
- **命中行为**：命中项不列入结果；命中目录则不下钻。排除是过滤，不是错误。
- **根自身**：扫描根不参与 glob（避免 `--exclude` 把用户明确给出的顶层路径静默丢掉）。
- **大小写**：一律 **case-sensitive**（即便 Windows 文件系统不敏感）。
- **多次指定**：`--exclude` 可重复（StringArray），逻辑 OR。
- **JSON**：未指定时 `exclude` 为 `null`；指定时为调用方给出的 pattern 数组（原样字面量）。
- 空模式或 glob 语法非法 → `error.code="invalid_exclude"`，退出码 **3**。缺值 → 退出码 **2**。

#### 2.2.3 `-L/--follow`（v0.4）

缺省不跟随，与 v0.3 兼容。加上 `-L` 或 `--follow` 后：

- **跟随对象**：目录符号链接与 Windows junction。进入目标后按**词法相对路径**收录空项（例如 `via-link/z.txt`，而不是解析后的真实路径）。
- **不跟随**：文件符号链接（即使用了 `-L` 也不把链接报成空文件）；`os.Stat` 后不是目录的重解析点（DEDUP / WOF / CLOUD 等非目录目标仍跳过）。不复制 sizex 的 ReparseTag 精判。
- **祖先链判环**（对齐 sizex / hashx，文档语义，**不复制源码**）：遍历时维护当前 DFS 祖先链的目标标识集合。Unix 用 `dev+inode`（`syscall.Stat`），Windows 用卷序列号+文件索引（`GetFileInformationByHandle`）。进入目录（含跟随后的目标）时 push，离开时 pop。仅当跟随目标已是「根到当前节点路径上的祖先」时判为环——跳过该链接、`errors[].code="symlink_loop"`、退出码 **1**（部分失败），遍历终止于该链接、不死循环。
- **兄弟 DAG 不是环**：两个链接指向同一目标照常进入；展示路径不同可各列一次。判环只与当前祖先栈比较，不与全局已访问集合比较。
- 顶层路径本身是目录链接：缺省跳过该根，`-L` 时进入目标。根末尾即使带一个或多个本机分隔符也遵守此规则。预检与遍历仅为识别链接去掉尾分隔符，保留卷根、文件系统根和原始输入回显。普通文件带尾分隔符仍按系统原有行为处理。检查范围是根的最后一个路径分量，不防御中间分量的链接或并发替换。
- 跟随后的空目录以链接的展示路径列入结果（目标目录读到末尾且无条目）。
- JSON：`follow` 恒为 bool；未指定 `-L` 时为 `false`。
- 不提供 `--no-follow`。`-L` 是开关，缺省关闭。

### 2.3 stdin 批处理

本版 **不支持** `-` 从 stdin 逐行读入路径。参数 `-` 按字面路径处理（通常不存在 → 退出码 4）。见 §6。

### 2.4 示例即契约（`--help` 内嵌，每条都有对应测试）

v0.4.4 起示例以用户自己的目录 `.` 运行，不再依赖仓库夹具，也不要求先理解 `samples/`。契约是命令行、输出结构与退出码；测试在 `t.TempDir()` 自建的树中运行同一命令并断言实际命中项。

根帮助示例命令（按用途说明）：

```text
示例：
  # 找零字节文件：扫描当前目录及子目录（每行 file<TAB>路径）
  emptyx --kind file .
  #   没有零字节文件时 stdout 为空，退出码仍为 0

  # 找空目录，并排除任意层级的构建目录
  emptyx --kind dir --exclude build .
  #   --exclude 可重复；被排除的目录不进入、也不列出

  # 机器轨：同一结果以 JSON 输出
  emptyx --json --kind file .
  #   单个 JSON envelope，result.items 列出命中项

  # 只看顶层
  emptyx --max-depth 0 .

  # 只输出路径（每行一个）
  emptyx -q --kind dir .

  # 用 NUL 分隔完整路径
  emptyx -0 --kind file .
```

| # | 示例命令 | 行为断言（测试树见 §2.4.1） |
|---|----------|------------------------------|
| 1 | `emptyx --kind file .` | 人类轨按路径升序输出 `file\tbuild/empty.txt`、`file\tsub/z.txt`、`file\tz.txt`；不含非空文件与非空目录 |
| 2 | `emptyx --kind dir --exclude build .` | 输出 `dir\tempty`、`dir\tsub/deeper`；`build/` 下空目录与空文件都不出现（排除不进入） |
| 3 | `emptyx --json --kind file .` | `ok=true`、`version="0.5.3"`，`result.items` 与示例 1 的命中集合一致，`empty_files=3`、`empty_dirs=0` |
| 4 | `emptyx --max-depth 0 .` | 只输出深度 0 的 `dir\tempty` 与 `file\tz.txt`；`sub/`、`build/` 内项不出现 |
| 5 | `emptyx -q --kind dir .` | stdout 每行仅路径：`build/empty-cache`、`empty`、`sub/deeper`；不带 `dir<TAB>` 前缀 |
| 6 | `emptyx -0 --kind file .` | 与示例 1 的三条路径相同，每条路径后仅一个 NUL |

发现空项与未发现空项**均为退出码 0**；`--exclude`/`--max-depth` 过滤本身不产生新退出码。零字节文件 / 空目录 /「目录含空文件不算空目录」/ 逗号与重复 `--kind` / 非法 token / 深度截断 / glob 排除 / `-L` 进入 junction / 兄弟 DAG / 祖先环等分类用例继续用 `t.TempDir()` 覆盖，不写入 `--help`。Windows 造不出 junction 则 Skip 并注明。

#### 2.4.1 准备演示目录（用户文档步骤，两平台分别实跑）

只想尝试示例时可先准备一个同时含零字节文件、非空文件、空目录、非空目录和 `build/` 的目录。PowerShell 7（Windows）：

```powershell
$demo = Join-Path $env:TEMP ('emptyx-demo-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $demo, "$demo\empty", "$demo\sub\deeper", "$demo\build\empty-cache" | Out-Null
New-Item -ItemType File -Path "$demo\z.txt", "$demo\sub\z.txt", "$demo\build\empty.txt" | Out-Null
Set-Content -Path "$demo\n.txt", "$demo\sub\n.txt" -Value 'x'
Set-Location $demo
emptyx --kind file .
```

bash（Linux/macOS）：

```bash
demo="$(mktemp -d)"
mkdir -p "$demo/empty" "$demo/sub/deeper" "$demo/build/empty-cache"
: > "$demo/z.txt"; : > "$demo/sub/z.txt"; : > "$demo/build/empty.txt"
printf 'x\n' > "$demo/n.txt"; printf 'x\n' > "$demo/sub/n.txt"
cd "$demo"
emptyx --kind file .
```

两次运行都应列出 `file<TAB>build/empty.txt`、`file<TAB>sub/z.txt`、`file<TAB>z.txt`（Windows 路径分隔符显示为 `\`），退出码 0；示例 2 应排除 `build/` 下的两项，得到 `dir<TAB>empty` 与 `dir<TAB>sub/deeper`。演示目录是用户自建的临时输入，不属于仓库夹具；用完可自行删除。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

**listing 语义（写死）**：emptyx 是列出扫描结果的工具，不是「找到空项=失败」或「没有空项=否」的检查器。

- **扫描成功（含 0 条空项）→ 0**。`ok=true`，`items` 可为 `[]`。
- **不**用 1 表示「未发现空项」，也**不**用 1 表示「发现了空项」。`--kind` / `--max-depth` / `--exclude` 把范围收窄后若 `items` 为空，仍为 **0**。
- `-L` 遇到祖先环 → **1**（部分失败），仍输出已发现的非环空项。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 全部顶层路径扫描完成且无深层跳过项（无论是否发现空项） |
| 1 | 一般性失败 / 部分失败 | 原成功转输出失败时首错即停。深层无权限、遍历出错或 `-L` 祖先环（`symlink_loop`）时仍输出已发现项，JSON 把跳过项收进 `result.errors` |
| 2 | 用法错误 | 未知 flag、非法 `--kind`、flag 缺值、`--zero` 与 `--json` 同用 |
| 3 | 输入无效 | 路径参数为空字符串或仅空白；`--max-depth` 负值；`--exclude` 空模式或 glob 语法非法 |
| 4 | 资源不存在 | **顶层**指定路径不存在 |
| 5 | 权限不足 | **顶层**路径本身无权限访问 |
| 10–63 | 工具自定义 | 暂无占用 |
| 124 | 超时 | 预留（本版无超时控制，不会出现） |

信号处理：收到 SIGINT/SIGTERM 时停止遍历，退出 130 / 143（shell 惯例）。

本版实际可能出现的退出码：**0、1、2、3、4、5、130、143**。退出码 124 预留不出现。命中 `--exclude` 或 `--max-depth` 截断本身不产生新退出码（过滤，不是错误）。祖先环计入 `errors[]`，退出码 1。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。平坦式：`command` 恒为 `"emptyx"`。

成功（示意；真实路径随调用而变）：

```json
{
  "tool": "emptyx",
  "version": "0.5.3",
  "command": "emptyx",
  "ok": true,
  "result": {
    "roots": ["."],
    "max_depth": null,
    "exclude": null,
    "follow": false,
    "empty_files": 1,
    "empty_dirs": 1,
    "items": [
      {"path": "empty", "kind": "dir"},
      {"path": "z.txt", "kind": "file"}
    ],
    "errors": []
  },
  "error": null
}
```

`samples/fixtures/tree` 无空项时 `items` 为 `[]`，`empty_files` / `empty_dirs` 为 0，`ok` 仍为 true。`--kind file` 时 `empty_dirs` 为 0 且 `items` 不含 `kind=dir`。未指定 `--max-depth` 时 `max_depth` 为 `null`；未指定 `--exclude` 时 `exclude` 为 `null`。`follow` 恒为 bool：未指定 `-L` 时为 `false`。本版 **不** 在 result 中新增 `kinds` 字段。

顶层不存在（`emptyx --json no-such-emptyx-path`）：

```json
{
  "tool": "emptyx",
  "version": "0.5.3",
  "command": "emptyx",
  "ok": false,
  "result": null,
  "error": {
    "code": "not_found",
    "message": "no-such-emptyx-path: 路径不存在"
  }
}
```

部分失败：`ok=false`，`result` 仍给出已发现项，`error.code="partial_failure"`。祖先环时 `errors[]` 含 `code="symlink_loop"`。

用法 / 输入错误：`result` 为 `null`，`error.code` 为 `usage_error` / `invalid_input` / `invalid_max_depth` / `invalid_exclude`。非法 `--kind` 为 `usage_error`。

### 4.2 result schema

人类轨与 `--json` 同源，均渲染同一 `EmptyReport`。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `roots` | string[] | 非空 | 用户给出的顶层路径（缺省为 `["."]`） |
| `max_depth` | int \| null | 可空 | 未指定 `--max-depth` 时为 `null`；指定时为整数值（含 `0`） |
| `exclude` | string[] \| null | 可空 | 未指定 `--exclude` 时为 `null`；指定时为调用方给出的 pattern 数组 |
| `follow` | bool | 非空 | 是否跟随目录链接；缺省 `false` |
| `empty_files` | int | 非空 | `items` 中 `kind=file` 的条数（已按 `--kind` 过滤） |
| `empty_dirs` | int | 非空 | `items` 中 `kind=dir` 的条数（已按 `--kind` 过滤） |
| `items` | object[] | 非空数组（可空元素） | 空项列表；无空项或被过滤空时为 `[]` |
| `items[].path` | string | 非空 | 展示路径（保留用户给出的根前缀；跟随后为词法路径） |
| `items[].kind` | string | 非空 | `file` 或 `dir` |
| `errors` | object[] | 非空数组（可空元素） | 深层跳过项；无则 `[]` |
| `errors[].path` | string | 非空 | 出错路径 |
| `errors[].code` | string | 非空 | 见 §4.3 |
| `errors[].message` | string | 非空 | 人类可读说明 |

无 `bytes` 字段（体积归 sizex）。无 `lines` 字段（行统计归 linex）。无 `kinds` 字段（过滤只体现在 `items` 与计数）。

### 4.3 错误码（error.code）

`not_found` · `permission_denied` · `partial_failure` · `io_error` · `symlink_loop` · `usage_error` · `invalid_input` · `invalid_max_depth` · `invalid_exclude`

| error.code | 退出码 | 触发场景 |
|------------|--------|----------|
| `not_found` | 4 | 顶层路径不存在 |
| `permission_denied` | 5 | 顶层路径无权限（深层同码但计入 `result.errors`，总退出码 1） |
| `partial_failure` | 1 | 深层至少一项跳过；envelope 顶层 `error` |
| `io_error` | 1 | 深层其它 I/O 错误（计入 `result.errors`） |
| `symlink_loop` | 1 | `-L` 跟随目录链接时目标已是当前路径祖先（计入 `result.errors`；顶层 envelope `partial_failure`） |
| `usage_error` | 2 | 未知 flag / 非法 `--kind` / flag 缺值 / `--zero` 与 `--json` 同用 |
| `invalid_input` | 3 | 空路径字符串 / 仅空白 |
| `invalid_max_depth` | 3 | `--max-depth` 为负值 |
| `invalid_exclude` | 3 | `--exclude` 空模式或 glob 语法非法 |

### 4.4 双轨输出

| 模式 | stdout | stderr |
|------|--------|--------|
| 人类轨 | 每行 `kind<TAB>path`（`file` / `dir`）；无空项则空；`-q` 时每行仅 path | `-v`/`-vv` 遍历摘要；用法/输入错误 |
| `--json` | 单个 envelope | 无进度（`--json` 隐含 quiet）；错误细节在 envelope 内 |
| `-0/--zero` | 每条完整展示路径原始字节后写一个 `0x00`，包括最后一条。无类型、标题、样式、转义、附加换行或 BOM，零命中写零字节 | 摘要与错误沿用文本轨 |

仅在 NUL 清单中将恰为 `-` 的路径写成 `./-`，避免下游 hashx 因记录恰为 `-` 而拒绝清单。相对路径仍为相对路径。Unix 文件名的非 UTF-8 字节原样写出。`-q` 不改变清单字节，`-v` 仅影响 stderr。与 `--json` 同用时不扫描，按 JSON 用法错误返回 `usage_error`、`result=null`、退出码 2。深层部分失败仍输出成功项，顶层致命错误不输出路径。写失败按 v0.4.3 首错规则处理。

颜色仅用于人类轨 stderr；不依赖颜色传达唯一信息。人类轨 stdout 不用颜色（管道友好）。

人类轨默认形态（示意；列为 TAB）：

```
dir	empty
file	z.txt
```

`--kind file` 时只输出 `file` 行。排序：展示路径 Ordinal 升序（先按 path，path 相同时 `dir` 先于 `file` 不会出现——同一路径只会有一种 kind）。

## 5. 平台与编码规则

- 所有文本按 UTF-8 处理（conventions §4）。
- 路径参数在 Windows 上同时接受 `/` 与 `\`。
- 本工具不读文件内容，故无 CRLF/LF 文本语义；按行输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）。
- 跨平台显式用例：Windows `/` 与 `\`、UTF-8 文件名（中文路径）、零字节 vs 非零字节、空目录 vs 「只含空文件的目录」、`--kind file` / `--kind dir`、`--max-depth`、`--exclude` 分隔符归一、Windows junction / Unix 目录符号链接的 `-L`（造不出链接则 Skip 并注明）。
- 遍历是 I/O：单测用 `t.TempDir()` 实建树。交叉编译成功 ≠ 该平台运行验证通过。

## 6. 非目标

- ❌ 不做 `--remove` / 删除 / 移动（即便带 `--dry-run` 也不做；本版明确不做）。
- ❌ 不做 deep-empty（目录只含空文件或只含空子树也当空）。
- ❌ 不做按内容判断「空白文件」（不读文本；那会碰到 linex 的空行语义）。
- ❌ 不做体积统计、人类可读单位、`--disk-usage`（那是 sizex）。
- ❌ 不做行数 / 最长行 / `--extensions`（那是 linex）。
- ❌ 不做 `--no-follow`、不跟随文件符号链接、不引入 `--max-visited`。
- ❌ 不做 stdin 路径批处理、配置文件、man 页、shell 补全（v0.4 仅 `--help`）。
- ❌ 不做修改系统状态的操作，因此不提供 `--dry-run`。

## 7. 依赖评估

### 7.1 库

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 解析（短/长 flag、`-vv` 计数、`--kind` / `--exclude` StringArray、`-L/--follow`） | 已在 `xutils-go/go.mod` 的 v1.0.x | 标准库 `flag`；Cobra | 与 sizex / retryx / waitx / portcheck / dnsx / driftx 同一解析器；Cobra 对平坦工具过重。**本阶段不改 go.mod**（无新 module） | N/A |
| `os` / `io/fs` / `path` / `path/filepath` / `syscall` | 只读遍历、`Lstat` / `ReadDir`、`--exclude` 的 `path.Match`、祖先链 `dirID` | 标准库 | doublestar 等 | glob 排除与 dirID 用标准库足够，零新依赖 | N/A |
| `encoding/json` | 机器轨 | 标准库 | — | `SetEscapeHTML(false)`，对齐 dnsx / portcheck | N/A |
| `context` | 中断取消 | 标准库 | — | SIGINT/SIGTERM 停遍历 | N/A |

不引入 Cobra。不把 sizex 的 `internal/core` walk 或 recentx 的 exclude 实现抽成共享库。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.5.3 | 说明 |
|------|------|------|
| `xutils-go/go.mod` | 不改 | 无新 module；复用已有 pflag |
| `scripts/smoke/cases/emptyx.ps1` | 改 | emptyx 段版本与帮助示例断言随本版同步；代表任务用临时目录含空文件/空目录/`build` 排除 |
| `.github/workflows/release-go.yml` | 不改 | `emptyx-v*` 已覆盖 |
| `README.md` | 不改 | 首页按任务列出工具，版本见源码索引 |
| `docs/conventions.md` | 不改 | 不扩写全局规范 |
| `samples/generate.ps1` | 不改 | v0.4.4 起根示例改用用户自建演示目录（§2.4.1），不再扫描 `tree` 夹具；跟随用例用临时 junction |
| `xutils-go/internal/*` 共享提取 | 不提取 | 独立 `internal/emptyx` |

不改 sizex / linex / dnsx / waitx / retryx / portcheck / recentx / hashx 行为与 golden。

v0.4.1 只把 emptyx 的版本串从 `0.4.0` 改为 `0.4.1`（`core.Version`、帮助示例、`-V`、README emptyx 行、smoke 里 emptyx 的 `-V` 与 `--json` 版本期望）。不改其他工具的 smoke 用例，不改 `go.mod`。

## 8. 发布配置（Go 线）

下方列出 `CGO_ENABLED=0` 的构建命令。交叉编译不能证明目标平台已通过原生验收或已公开发行。旧版 `release-go.yml` 已移除。本次仅做 Windows/Linux 本地验收，不操作发行流程。

```bash
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -o dist/emptyx.exe ./cmd/emptyx
CGO_ENABLED=0 GOOS=linux   GOARCH=amd64 go build -o dist/emptyx     ./cmd/emptyx
CGO_ENABLED=0 GOOS=darwin  GOARCH=arm64 go build -o dist/emptyx     ./cmd/emptyx
```

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `emptyx.exe` |
| `linux-x64` / `osx-arm64` | `emptyx` |

- 源码版本 `0.5.3`。
- `-V/--version` 输出 `emptyx 0.5.3`。
- 项目位置：`xutils-go/cmd/emptyx/` + `xutils-go/internal/emptyx/{cli,core,output}`。
- 验证：`go test ./...` 与 `go vet ./...`；每条 `--help` 示例有对应测试；人类轨与 `--json` 双覆盖。Windows 本机实跑；未在某平台实跑不得声称该平台运行通过。

## 9. 实现与测试要点

- 分层对齐 dnsx：`cli` 装配 pflag / 颜色 / 调度；`core` 做 `Lstat`/`ReadDir` 遍历并产出 `EmptyReport`；`output` 只渲染该 report。
- `--kind` / `--exclude` / `--max-depth` 校验为纯函数并单测；遍历仍是 I/O：用 `t.TempDir()` 覆盖零字节文件、非空文件、空目录、含空文件的目录、`--kind file` / `--kind dir`、深度截断、glob 排除、缺路径=4、Windows `/` 与 `\`、`-L` 进入目录链接、兄弟 DAG、祖先环。
- `-L` 遍历用递归 `ReadDir`（`filepath.WalkDir` 不进入符号链接目录），祖先栈随进入 push、离开 pop。
- 命令级：进程内 `cli.Run`；人类轨与 `--json` 双覆盖。
- 根帮助六条示例均有对应行为测试：在 `t.TempDir()` 自建树中按帮助原样运行，断言人类轨行集合、JSON items/计数与 `-q` 路径；不再依赖仓库夹具或 Skip。逗号分隔、重复 `--kind`、非法 token、负 `--max-depth`、空/非法 `--exclude` 用单测覆盖。造不出目录链接则 Skip 并注明。
- 不把遍历写成无 I/O 的假纯函数。不复制 sizex / recentx / hashx 源码。

v0.4 只交付 §2.0「v0.4」行：`-L/--follow`。`--remove` 不得以「顺便」名义进入。v0.4.1 不新增 flag，只把已进 master 的只读扫描边界回归收进本标签。

### 9.1 v0.4.2 验收范围

- Windows 用自建临时目录 ACL、Linux 用非 root 用户 chmod 构造“`Lstat` 成功、`ReadDir` 返回权限错误”的真实场景；只恢复自建目录权限。普通根、多根拒绝根、`-L` 根链接以及深层目录均覆盖核心结果与 CLI 人类/JSON 双轨。
- 顶层失败不得泄露半成功报告；深层失败保留成功空项、`result.errors` 与退出码 1；默认不跟随和现有环检测继续回归。
- 两平台在同一已提交代码上运行全 module `go test ./...`、`go vet ./...`、优化单文件构建、version/help、关键 CLI 和 emptyx smoke。权限用例或 smoke 的跳过不算本次验收通过；平台实跑、提交和日志由本批记录归档。
- emptyx smoke 的目录链接夹具按平台使用 Windows junction 或 Unix symlink；清理先移除已核实的链接本身，再检查自建根目录归属，避免依赖 Windows `cmd.exe` 或跟随链接删除目标。

### 9.2 v0.4.4 验收范围

- 自建目录同时含零字节文件、非空文件、空目录、非空目录、`build/`（内含零字节文件与空目录）与嵌套子目录；五条 `--help` 示例在原样命令下分别断言命中集合、排序与排除效果，必须实际找到空项，不能只断言退出 0；人类轨、JSON 与 `-q` 同源。
- 每条根帮助示例都有对应测试；§2.4.1 的 PowerShell 与 bash 准备步骤分别在两平台实跑并核对输出。
- 保留并继续通过：空结果仍成功、空路径/非法 `--max-depth`/非法 `--exclude` 用法与输入错误、深层部分失败（祖先环）与权限用例、链接默认跳过与 `-L` 跟随，以及 0.4.3 输出故障（立即失败与短写）测试。
- Windows 与 Linux 分别在同一提交上运行 `go test ./...`、`go vet ./...`；各平台 `go build -trimpath -ldflags="-s -w" -o dist/emptyx(.exe) ./cmd/emptyx`。
- 各工作树根运行 `pwsh scripts/smoke.ps1 -Tool emptyx -BinariesRoot xutils-go/dist -Generate -Json`；归档真实产物的 `-h`、`-V`、代表任务输出、smoke JSON 与产物 SHA256。
- 人工通读完整 `-h`：定位、用法、常用选项、示例、简短退出码层次清晰；不以字符串存在代替文案判断。
- 先保留旧帮助在新断言下的红例（帮助内容断言失败）与新帮助的绿例；门禁失败按契约修复，不跳过、不删除有效断言。
