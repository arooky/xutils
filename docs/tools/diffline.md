# diffline — 两个文本文件的行级差异摘要

> 状态：v0.5.3 受控空间回溯维护 · 技术栈：C#/.NET · 版本目标：0.5.3 · 日期：2026-11-23
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 分期依据：v0.4.3 已发布非普通文件在打开前拒绝（`diffline-v0.4.3`，本版不覆盖）。v0.5 只允许 **左右两个输入里最多一个精确的 `-`** 表示从 stdin 读取文本字节。不改 Myers、不改 trim / collapse / ignore-case 顺序、不扩展完整 diff 或递归比较。禁止 `--mode json` / `--mode properties`（会和 envelope 的 `--json` 搅在一起）。不做目录递归、统一 diff 正文、三路合并；不得做成 git diff。不改 linex。v0.5.1 只修复 v0.5.0 延后解码造成的错误优先级和 stdin 等待退化，不重做已完成的单侧 stdin，不新增 flag。

## 1. 一句话定位

diffline 对**两个文本输入**做行级差异摘要（增/删/改块数、首处变更行号）；**只读，不是完整 diff / git diff，也不是合并工具**。两侧默认是普通文件；v0.5 起最多一侧可以是精确的 `-`，表示从 stdin 读取文本。v0.2 起可用 `--ignore-space` 在比较前去掉每行首尾空白；v0.3 起可用 `--ignore-case` 按 OrdinalIgnoreCase 比较行；v0.4 起可用 `--collapse-space` 把行内连续空格/TAB 折成单个空格。

## 2. 命令面

```
diffline [options] <left> <right>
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
| **v0.5.3（本版）** | 无新flag；精确检查点重放回溯、64MiB算法工作区预算、Ctrl+C取消读取/比较；新增resource_limit/cancelled，退出1 | 结果schema与原tie-break保持；详见§11 |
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
| `-h, --help` / `-V, --version` | 帮助 / 版本（`diffline 0.5.3`） |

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
- 参数**精确等于** `-` 时，这一侧从 stdin 读取原始字节直到 EOF，再走与文件完全相同的严格 UTF-8 / BOM 解码和分行。最多一侧可以是 `-`。`left` / `right` 结果字段原样保留 `-`
- 两个参数都是 `-` → 退出码 **2**（`usage`）。必须在打开文件或读取 stdin **之前**返回；stdin 一直不关闭也不能等待
- `./-` 与其他含 `-` 的路径仍是实际文件，不表示 stdin。以 `-` 开头且不是单独 `-` 的参数视为未知 flag；真实文件名以 `-` 开头时请写 `./-file`
- 非 `-` 的参数必须是普通文件；Windows 上路径同时接受 `/` 与 `\`
- 缺少参数、多余参数 → 退出码 **2**
- 空路径字符串 → 退出码 **3**
- 当前平台拒绝的路径语法 → `error.code="invalid_path"`，退出码 **3**。包括非法字符，以及 Windows 上会落到设备或报路径语法错误的名字（如 `NUL`、`CON`、`NUL:`、`\\.\NUL`，以及含 `|`、`?`、`*` 的路径）。不打开这些路径，诊断不转发系统异常原文，也不把它们报成缺失（4）或权限不足（5）。本平台允许作为普通文件名创建的拼写（例如当前 Windows 上的 `nul.txt`）仍按普通文件处理：不存在是 **4**，读到内容再按行比较。Unix 上超长文件名或路径按不存在处理，退出码 **4**；Windows 上超长组件仍按本条拒绝
- 非 stdin 的参数在打开前确认是普通文件。Unix 用跟随链接的 `statx` / `stat`；Windows 用 `CreateFileW(FILE_READ_ATTRIBUTES)` 加 `GetFileType`，非磁盘类型拒绝。FIFO、字符设备（`/dev/null`）以及指向它们的路径都是 `not_a_file`，不打开、不阻塞。目录与重解析点（含指向普通文件或 FIFO 的符号链接）仍在探测前拒绝，不跟随读取目标。读取中的异常按原分类结构化返回，不泄漏未处理异常
- 两个参数都是普通文件时，按左 `ReadFile` + `DecodeUtf8`、再右 `ReadFile` + `DecodeUtf8`。左侧解码失败就不再读取右侧，所以左侧非法 UTF-8 优先于右侧不存在、目录或非普通文件。左路径先失败时仍用原来的路径错误分类，不解码右侧
- stdin 使用 `Console.OpenStandardInput` 读到 EOF，不用 `Console.In`（后者会把非法字节换成 U+FFFD）。非法 UTF-8 仍是 `invalid_encoding` / 退出码 **3**，来源名是 `-`。只有一侧是 `-` 时，先完整读取并解码另一侧普通文件，成功后才读取并解码 stdin；普通文件已经失败（含非法 UTF-8、不存在、目录、非普通文件）时不读 stdin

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

- 缺参数 / 多余位置参数 / 未知 flag → 退出码 **2**（解析期，人类轨写 stderr；`--json` 未成功进入命令动作时不保证 envelope）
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

以下七条写入 `--help`，每条都有对应测试：

```bash
diffline samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
diffline --json samples/fixtures/tree/src/main.cpp samples/fixtures/tree/docs/README.md
diffline --ignore-space samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
diffline --ignore-case samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
diffline --collapse-space samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
diffline - samples/fixtures/tree/src/main.cpp
diffline samples/fixtures/tree/docs/README.md -
```

夹具由 `samples/generate.ps1` 幂等生成。第一条：同一文件，退出码 0，`identical=true`。第二条：`main.cpp` 与 `README.md` 各一行且文本不同，退出码 1，`changed=1`，`first_line=1`。第三条：同一文件加 `--ignore-space`，退出码 0。第四条：同一文件加 `--ignore-case`，退出码 0。第五条：同一文件加 `--collapse-space`，退出码 0。第六条：stdin 与 `main.cpp` 字节相同，退出码 0，`left` 为 `-`。第七条：`README.md` 与 stdin 文本不同，退出码 1，`right` 为 `-`。首尾空白被忽略的行为由命令级测试用临时文件覆盖：左右仅首尾空白不同时，缺省退出 1，传 `--ignore-space` 退出 0。仅大小写不同时，缺省退出 1，传 `--ignore-case` 退出 0。行内连续空白不同时（`foo  bar` 与 `foo bar`），缺省退出 1，传 `--collapse-space` 退出 0。三 flag 同用时先 Trim，再折叠行内空白，再忽略大小写。这些比较开关对 stdin 一侧同样生效，顺序不变。

## 3. 退出码表

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 两文件行序列相同（含 `--ignore-space` 去首尾空白后相同，或 `--ignore-case` 忽略大小写后相同，或 `--collapse-space` 折叠行内空白后相同） |
| 1 | 一般性失败 / 结果为否 | 两文件有行级差异 |
| 2 | 用法错误 | 未知 flag、缺少或多余路径参数、两个参数都是 `-` |
| 3 | 输入无效 | 空路径、当前平台拒绝的路径语法、非普通文件、非法 UTF-8（文件或 stdin）、stdin 读取失败 |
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
  "version": "0.5.3",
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
  "version": "0.5.3",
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

`different` · `resource_limit` · `cancelled` · `invalid_encoding` · `invalid_path` · `not_a_file` · `not_found` · `permission_denied` · `usage`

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

体积与冷启动预算见 conventions §9.3。`JsonOut.ToolVersion` 与 csproj `<Version>` 必须同为 `0.5.3`。

## 9. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Diffline/` + `xutils-dotnet/tests/Diffline.Tests/`，挂入 `XUtils.slnx`
- 分层对齐 conventions §14：`Program.cs` 纯入口 + `Cli/` + `Cli/Commands/RootCommand.cs` + `Core/` + `Output/` + `Docs/`；目录不映射命名空间
- `LineSplitter.Split` / `LineSplitter.TrimEnds` / `LineSplitter.CollapseSpace` 与 `LineDiffer.Compare` 纯函数，零 I/O；文件读取在 `CommandRuntime`
- `--ignore-space` 在切分之后、Myers 之前调用 `TrimEnds`；缺省路径不得 trim
- `--collapse-space` 在可选 Trim 之后、Myers 之前调用 `CollapseSpace`；缺省路径不得折叠；只折叠空格与 TAB
- `--ignore-case` 把 Myers 行相等改为 `StringComparison.OrdinalIgnoreCase`；缺省仍为 Ordinal；三 flag 同用时先 Trim，再折叠，再忽略大小写
- 单侧行序列为空时直接给出唯一增块或删块，不分配 Myers 的整幅 V 快照。v0.5.3 两侧非空时使用相同 Myers 与 tie-break 的检查点重放，算法工作区和取消见 §11
- JSON `hunks[].kind` 与人类轨 `-v` 使用同一组小写词：`add` / `delete` / `change`
- 命令级 golden：人类轨与 `--json` 轨双覆盖；`--help` 七条示例均有对应测试（§2.4）
- `scripts/tests/diffline-aot.Tests.ps1` 显式指定可执行产物，以原始 stdin 字节、持续打开 stdin、完整 schema 与七条原样相对路径示例覆盖契约；原始双流和真实退出码逐条保全
- `WindowsUtf8OutputTests.cs` 调用 `scripts/tests/diffline-utf8.Tests.ps1`，在独立 CP936 控制台验证 Unicode JSON、人类摘要、错误、帮助与 stdin，缺少 pwsh 在 Windows 不算跳过
- 必测：左右仅首尾空白不同时缺省退出 1、`--ignore-space` 退出 0；`--ignore-space` 单独使用仍不折叠行内空白、仍区分大小写
- 必测：左右仅大小写不同时缺省退出 1、`--ignore-case` 退出 0；两 flag 同用时 `" Foo "` 与 `" foo "` 退出 0；JSON 不出现 `ignore_case`
- 必测：`foo  bar` 与 `foo bar` 缺省退出 1、`--collapse-space` 退出 0；TAB 混合同样折叠；仅折叠不 trim；三开关同用时先 Trim 再折叠再忽略大小写；JSON 不出现 `collapse_space`
- 必测跨平台用例：CRLF 与 LF 且行文本相同 → 退出码 0；UTF-8 中文行 Ordinal 比较；Windows 路径 `/` 与 `\`；末尾换行不产生额外空行；插入一行只计 1 个增块而不是整文件改块
- 必测 Unix：300 字符的缺失文件名，以及总长超过 PATH_MAX 的缺失路径，都是退出码 4（`not_found`）。Windows 上超长组件仍是退出码 3
- 打开前探测文件类型，通过后才 `ReadAllBytes`。Unix 跟随链接 `statx`/`stat`；Windows `CreateFileW(FILE_READ_ATTRIBUTES)` + `GetFileType`，非磁盘类型拒绝。目录、重解析点仍先按属性拒绝。Windows `NUL`/`CON` 等保留设备名仍是 `invalid_path`
- 精确 `-` 不走路径探测。`Console.OpenStandardInput` 读到 EOF 后调用同一个 `DecodeUtf8` / `Split`。两个 `-` 在探测和读取之前抛 `usage`。两个普通文件按左 `ReadFile`+`DecodeUtf8`、再右 `ReadFile`+`DecodeUtf8`。只有一侧是 `-` 时，先完整读取并解码另一侧普通文件，成功后才读取并解码 stdin。stdin 的 `IOException` / `UnauthorizedAccessException` 映射为 `invalid_path`（消息 `failed to read stdin`，退出码 3），不泄漏未处理异常
- `./-` 按普通文件读取。名为 `-` 的文件要用 `./-` 访问；参数 `-` 不会打开当前目录里的这个文件
- 必测 Linux：FIFO 在左右两个参数位、`/dev/null`、指向 FIFO 的符号链接都是退出码 3（`not_a_file`），`--json` 的 `error.code` 正确。FIFO 用例有超时保护，夹具在临时目录里由测试自己 `mkfifo` 并清理。超时只终止测试自己启动的子进程
- 必测 stdin：左右各一侧；空输入；UTF-8 BOM；非法 UTF-8；CR / LF / CRLF；无末尾换行；`--ignore-space` / `--ignore-case` / `--collapse-space`；人类轨与 `--json` 的 `left`/`right` 保留 `-`；两个 `-` 在 stdin 保持打开时迅速退出 2；`./-` 仍比较该文件且不消费用于制造差异的 stdin 字节
- 必测解码顺序：左文件仅含非法 UTF-8、右文件不存在时，真实子进程退出码 3（`invalid_encoding`），不是 4。左右两种 stdin 位置在 stdin 保持打开时，坏 UTF-8 普通文件已经返回 3，且 `--json` envelope 完整。文件不存在、目录、非普通文件仍在读取 stdin 之前按原分类失败。左路径缺失配右侧坏 UTF-8 仍是 4
- 交叉点（最小）：`scripts/smoke.ps1` 的 diffline 段把 `-V` 与 envelope `version` 期望改为 `0.5.2`，保留原始字节一侧 stdin 与双 `-`，并覆盖坏左文件配缺失右文件、以及 stdin 仍打开时的坏普通文件。`README.md` diffline 行同步为 v0.5.2。`XUtils.slnx` 与 `.github/workflows/release-dotnet.yml` 的 `diffline-v*` 已覆盖，不改。不改其他工具行为，不改 `samples/generate.ps1`，不改 linex，不改全局规范与依赖。本工具没有 completion / man 工件，不新造子命令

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
