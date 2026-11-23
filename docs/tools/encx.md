# encx — 文本编码与换行检查/转换

> 状态：v0.12.0 实现与本地验收通过，集成归档状态见本批记录 · 技术栈：C++（CMake + vcpkg）· 当前版本目标：0.12.0 · 日期：2026-11-24
> 当前默认入口、帮助和验收要求见下方 v0.12.0 节；旧版本段落保留演进记录，不代表本版已经验收通过。

## v0.12.0：默认只读检查与日常帮助

直接使用 `encx FILE...` 检查编码、BOM和换行，等价于 `encx inspect FILE...`，两种调用必须共用原模型和执行逻辑。目录递归、stdin `-`、expect和控制字符选项沿用inspect契约。默认入口不执行转换、换行改写或备份。

显式 `inspect/find/convert/newline/completion/man` 继续有效。第一个未被选项占用的位置token恰好是这些名称时优先显式命令；要检查同名文件，使用 `encx -- inspect` 或 `encx inspect -- inspect`。`--`后的所有token仅是路径，不再识别子命令或选项。选项值不能被误认为命令。根`-h/--help`及`-V/--version`保持元信息用途，无参数保持既有用法错误与帮助行为。

根帮助只介绍用途、默认检查、几个独立操作和最常用例子；完整编码列表、具体转换限制、JSON字段和通用退出码放在对应子帮助或手册。检查/查找特有0/1含义在相应帮助解释。根和各操作至少两条真实例逐条测试，不依赖仓库samples路径才能理解；测试自行准备示例文件。补全同时覆盖默认文件和显式操作，同名/减号名/引用路径不得被误执行。

本版不新增编码或自动检测范围，不改变exact往返、转换写回及F01文件保全契约，不增加交互确认或统一总命令。旧版 0.11.2 的交付记录保留在历史附录；本版验收前不宣称已交付。

本版安全补充：POSIX 文件读取采用 `O_NONBLOCK` 打开，并对同一打开句柄执行 `fstat` 后读取，消除预检查后路径被换成 FIFO 导致永久等待的窗口。普通文件的检测与转换结果不变，非普通文件仍按原 `io_error` / 1 拒绝；不承诺正在被其他进程写入的普通文件具有快照一致性。Linux 确定性链接包装回归在生产 `open` 前将普通文件换成 FIFO，必须及时返回失败；该测试不修改生产构建的系统调用。

本版输出失败补充：所有命令返回前检查 C++ 与 C 标准输出/错误流的写入及刷新状态。Windows 断管等输出失败返回 1，stdout 失败尽可能向 stderr 写一条中文诊断；POSIX 保持系统 SIGPIPE 行为。输出报告失败不代表已完成的文件写回自动回滚，调用方不得因报告失败直接假定文件未变。真实 OS 无读端管道回归覆盖帮助、版本、补全、手册、检查、JSON错误、stdin转换和错误流。

## 1. 一句话定位

encx 检查文本文件的编码、BOM 与换行，并在白名单内做编码转换或换行统一；**`inspect` / `find` 只读；`convert` / `newline` 对真实路径就地改写，对单独 `-` 把结果写到 stdout；必须支持 `--dry-run`**。

核心边界（防止功能膨胀）：

- 只做「编码/BOM/换行的检查 + 有限转码 + 换行统一 + 按 `--not` 反选扫描 + inspect 控制字符报告 + 递归 `--exclude` + 单独 `-` 的 stdin 过滤器 + convert/newline 可选 `--backup`」，不做完整 iconv、不按哈希核对、不看文件头猜类型（hashx / headx，§6）。
- 检测白名单：`utf-8` · `utf-8-bom` · `utf-16le` · `utf-16be` · `gbk` · `gb18030`。`convert` 另接受显式 `iso-8859-1`、`shift-jis`、`cp932` 与 `windows-1252`。不开放任意编码名、`//IGNORE`、`//TRANSLIT`，也不把 CP932 / Windows-1252 当成别名。
- 检测确定性：BOM → UTF-16 启发式 → NUL 则 binary → 严格 UTF-8 → 合法 GBK → 含四字节的合法 GB18030 → `unknown`。不引入 uchardet / ICU。
- `convert` 不统一换行；`newline` 编码感知（解码后改换行再按原编码+BOM 写回），禁止对 UTF-16 做 naive 字节替换。stdout 过滤器同样走这条编解码路径。
- `find` 缺省列出「不是无 BOM 的 utf-8」。`--not` 可改为白名单内任一编码，按 inspect 的 canonical 严格比较。缺省时 `utf-8-bom` / UTF-16 / GBK / gb18030 / binary / unknown 均命中。空文件与纯 ASCII 按检测为 `utf-8`。stdin 整份当作一个文件，规则相同。
- 单独一个 `-` 表示 stdin；缺路径不隐式读 stdin。`-` 不得与真实路径混用。

## 2. 命令面

```
encx [options] <path>...
encx <subcommand> [options] [--exclude <glob>]... <path>...
encx completion bash|zsh|pwsh
encx man
```

入口规则：最常用的检查直接使用 `encx FILE...`。扫描、转换和换行改写保留明确动词，避免默认检查意外写回。`encx inspect FILE...` 作为兼容入口继续有效；命令同名文件用 `encx -- NAME` 检查。

JSON 的 `command` 记录实际操作（`inspect` / `find` / `convert` / `newline`）；默认检查仍为 `inspect`，与显式入口共用数据模型。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 result 模型 |
| `-q, --quiet` | 只输出结果本身：`inspect` 每文件一行 `path encoding newline`；`find` 每命中一行路径；`convert`/`newline` 对**文件**只打印发生（或 dry-run 将发生）变更的路径。stdin 过滤器人类轨非 dry-run 时 stdout **只**放转换体，`-q` 不另印路径。JSON 轨不受 `-q` 影响。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式，向 **stderr** 输出每文件 size / 检测备注；可叠加 `-vv`。stdout 结果轨不受 verbose 影响。stdin 过滤器人类轨非 dry-run 时，`converted` / `rewrote newlines` 状态行仅 `-v` 写 stderr |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用（conventions §3.3）。颜色仅点缀人类轨 Encoding/Newline 标签，无色时键名与取值仍在 |
| `-h, --help` / `-V, --version` | 帮助 / 版本。版本输出 `encx 0.12.0` |
| `--dry-run` | **仅 `convert` / `newline`**：报告将改哪些文件（或 stdin 将发生的变更），不写盘、**不吐转换体**、**不写 `.bak`**。`inspect` / `find` 只读，不提供本 flag |
| `--backup` | **v0.7，仅 `convert` / `newline`**。对真实路径且即将写回（`changed=true`、非 `--dry-run`）时，写回前把已读原字节复制为同目录 `<文件名>.bak`（如 `main.cpp.bak`；已存在则覆盖）。`changed=false` 不写 `.bak`。stdin `-` 不写 `.bak`；对 `-` 传本 flag → **2**。`inspect` / `find` 不提供本 flag（传入 → **2**）。缺省不加，与 v0.6 兼容。无短 flag |
| `--exclude <glob>` | **v0.4**。可重复。inspect / find / convert / newline 递归时排除匹配 glob 的子路径（§2.8）。缺省不排除。空模式或非法 glob → **3**。缺值 → **2**。无短 flag。单独 `-` 的 stdin 不走 glob |

### 2.2 编码名

检测 canonical（`inspect` / `find` / `newline` 以及 `convert --from auto` 的 JSON 一律小写）：

`utf-8` · `utf-8-bom` · `utf-16le` · `utf-16be` · `gbk` · `gb18030`

检测别名（解析后规范到上述 canonical）：`utf8`、`utf8-bom`、`utf-16-le`、`utf-16-be`、`UTF-8`、`gb-18030` 等大小写变体。大小写只折叠 ASCII。`auto` 仅用于 `convert` / `newline` 的 `--from`（默认），表示走检测。检测白名单外的名称 → 退出码 **2**。

`convert --from/--to` 额外接受：

| canonical | 别名 | iconv 名 |
|-----------|------|----------|
| `iso-8859-1` | `latin-1`、`latin1` | `ISO-8859-1` |
| `shift-jis` | `shift_jis`、`sjis` | `SHIFT_JIS` |
| `cp932` | `ms932` | `CP932` |
| `windows-1252` | `cp1252` | `WINDOWS-1252` |

别名同样只做 ASCII 大小写折叠。`iso8859-1`、`shiftjis`、`windows1252`、`cp-932`、`windows-31j` 不是别名。CP932 与 Shift_JIS、Windows-1252 与 ISO-8859-1 是独立编码。用户字符串不直接传给 iconv，不追加 `//IGNORE` 或 `//TRANSLIT`。这四种显式目标都不加 BOM。`--from` 显式指定后按该编码解释全部原始字节，不用检测结果覆盖；ISO-8859-1 里形似 UTF BOM 的字节也是内容。

写回约定：

- `utf-8`：无 BOM；若源有 UTF-8 BOM 则剥离
- `utf-8-bom`：写入 `EF BB BF`
- `utf-16le` / `utf-16be`：**不写 BOM**（不以 `FF FE` / `FE FF` 开头）。BOM 只作为 `inspect`/`detect` 的识别信号（有则报 `utf-16le`/`utf-16be`；无则走 NUL 启发式）
- `gbk` / `gb18030`：无 BOM

`utf-8` 与 `utf-8-bom` **严格区分**（`--expect-encoding` 与 `find --not` 亦然）。`gbk` 与 `gb18030` 在 `find --not` 上同样严格区分：纯 GBK 字节仍判 `gbk`。

### 2.3 `inspect <path>... [--control-characters] [--exclude <glob>]...` — 报告编码与换行

对每个路径：普通文件直接检查；目录递归普通文件（**不跟随**目录符号链接 / junction，对齐 hashx `manifest`）；文件符号链接跟随目标。递归时 `--exclude` 命中则跳过（§2.8）。扫描根自身（含作为顶层给出的单文件、以及 `inspect -` 的 stdin）不参与 glob。

```bash
encx inspect samples/fixtures/tree/src/main.cpp
# → stdout 键值块：File / Encoding / Newline / BOM / Binary / Valid UTF8
# → 退出码 0
```

检测顺序（命中即停，确定性）：

1. 空文件 → `encoding=utf-8`，`newline=none`，`binary=false`，`valid_utf8=true`
2. BOM `EF BB BF` → `utf-8-bom`（其余字节决定 `valid_utf8`）
3. BOM `FF FE` → `utf-16le`；`FE FF` → `utf-16be`
4. 偶数长度且奇/偶位 NUL 启发式 → `utf-16le` / `utf-16be`（无 BOM）
5. 含 NUL → `binary`（`encoding` JSON 为 `null`）
6. 严格 UTF-8（含纯 ASCII）→ `utf-8`
7. 含高字节且字节结构合法 GBK → `gbk`
8. 含 GBK 不能表示的四字节序列（`81–FE 30–39 81–FE 30–39`）且整体合法 GB18030 → `gb18030`
9. 其余 → `unknown`（`encoding` JSON 为 `null`）

换行：在**已解码文本**上统计 `\r\n` / `\n` / `\r`（CRLF 为一组）→ `lf` · `crlf` · `cr` · `mixed` · `none`。binary / unknown 的 `newline` 为 `none`。UTF-16 必须先解码，禁止只扫原始字节。

规则：

- 零个路径 → 用法错误 **2**（不隐式 stdin；stdin 必须显式 `-`）
- `-`：读 stdin **全部**字节；`path` 为 `-`；`size` 为已读长度。必须是**唯一**路径参数
- `-` 与真实路径同时出现，或出现多个 `-` → 退出码 **2**（进入 I/O 前）
- 多路径 / 目录：**不 fail-fast**，最终退出码取各条目最大值
- 顶层路径不存在 **4**、无权限 **5**；空字符串路径 **3**
- 顶层目录无法列出（打开目录被拒绝）是无权限 **5**（`permission_denied`）。不得把它当成空目录并以退出码 **0**、空 `files` 成功返回
- 顶层显式文件打开被拒绝是无权限 **5**（`permission_denied`）。打开成功之后读取中途失败是 `io_error` / **1**
- POSIX：非普通文件在打开前判定，io_error/1，不阻塞。`stat` 失败仍按原打开路径分类。目录内直接 FIFO 仍跳过。find / convert / newline 与 inspect 共用这一读取入口
- 深层目录无法列出，或目录遍历得到的文件打开被拒绝：该失败必须出现在 stderr 与 JSON（条目 `partial_failure`），最终退出码 **1**；已经列出的可读兄弟继续检查。命中 `--exclude` 的路径仍不打开、不报权限
- 目录链接在遍历中跳过并 stderr 警告，计入 **1**（`partial_failure`）
- `--expect-encoding <name>` / `--expect-newline <lf|crlf|cr|none>`：该文件检测结果与期望不完全相等 → 该条目失败、退出码 **1**（`expect_mismatch`）
- `-q`：`path encoding newline`（缺失的 encoding 打 `-`）；失败条目不打 stdout，错误在 stderr。**`--control-characters` 不改变 `-q` 形状**（脚本用 JSON 取 count）
- 人类轨 Encoding 可用友好名（`UTF-8 with BOM`），JSON 只用 canonical
- `--control-characters`：见 §2.3.1。缺省不加该 flag，人类轨与 JSON 均不出现控制字符字段

### 2.3.1 `--control-characters` — 报告 C0/C1/DEL（v0.3）

只修饰 `inspect`。`find` / `convert` / `newline` 不接受本 flag（未知 flag → 退出码 **2**）。

统计对象是 **Unicode 码位**（文本编码先按检测结果解码为 UTF-8 再按码位计；binary / unknown / 解码失败则按原始字节 0x00–0xFF 当作码位）。计入：

- C0：U+0000–U+001F，**不含** TAB（U+0009）、LF（U+000A）、CR（U+000D）
- DEL：U+007F
- C1：U+0080–U+009F

因此 ESC（U+001B）与 NUL（U+0000）计入；UTF-8 多字节续字节 `0x80–0x9F` **不**当 C1（必须先解码）。含 NUL 的文件仍按 §2.3 检测为 `binary`，但开启本 flag 时仍报告 count。

本 flag **只报告、不改退出码**：含控制字符仍退出 **0**（除非该条目另有 expect / I/O 错误）。inspect 不是「结果为否」检查命令。

双轨同源（同一 `FileReport`）：

| 轨 | flag 关闭（缺省，与 v0.2 同形） | flag 开启 |
|----|--------------------------------|-----------|
| 人类轨默认 | 无 `Control chars` 行 | 增加一行 `Control chars: <n>`（`n=0` 也打印） |
| `--json` | 无这两键 | `has_control_characters`（bool）+ `control_character_count`（integer，≥0） |
| `-q` | `path encoding newline` | 同左 |

空文件：`control_character_count=0`，`has_control_characters=false`。失败条目（打不开）这两字段省略。

```bash
encx inspect --control-characters samples/fixtures/tree/src/main.cpp
# → Control chars: 0
# → 退出码 0
```

### 2.4 `convert <path>... --to <encoding> [--from auto|<encoding>] [--dry-run] [--backup] [--exclude <glob>]...` — 转码并写回

将文本转为 `--to` 指定编码：检测白名单及 §2.2 四种显式遗留编码。v0.11 仅 `convert --from/--to` 增加 `cp932`（别名 `ms932`）与 `windows-1252`（别名 `cp1252`）；检测、`auto`、`find --not`、`inspect --expect-encoding` 与 `newline --from` 白名单不变。默认 `--from auto`。缺 `--to` → **2**。

```bash
encx convert samples/fixtures/tree/src/main.cpp --from utf-8 --to utf-8-bom --dry-run
# → stdout: would convert ... : utf-8 -> utf-8-bom
# → 不写盘；退出码 0
```

规则：

- 无 `--dry-run`、路径为真实文件：就地改写。先在同目录以不可预测名称 `.encx.tmp.<随机部分>` 建立临时对象（POSIX 为 0700 私有目录内的文件）（Windows 系统随机数 + CREATE_NEW；POSIX mkdtemp(0700) + openat(O_EXCL|O_NOFOLLOW)），通过取得的原生句柄完整写入、刷新并检查关闭成功后，再替换目标。已有旁侧文件或链接不打开、不截断；失败通过仍持有的文件句柄或私有目录句柄清理，只清理本次创建的文件。成功后不留临时文件。替换失败时删除本次临时文件并**保留原目标**（已有空目录不得被删掉再换成文件）。POSIX：`rename` 失败后直接返回失败，不得 `remove` 目标再重试。Windows：DuplicateHandle 守护句柄保留 DELETE 权限，写句柄关闭后通过 SetFileInformationByHandle(FileRenameInfo) 提交；失败通过同句柄 FileDispositionInfo 删除，不按路径重新打开临时文件。POSIX：固定私有目录 dirfd，以 renameat 提交、unlinkat 清理 payload，最后 rmdir 私有空目录。`newline` 写回走同一路径
- `--backup`（v0.7）：仅真实路径、`changed=true`、非 `--dry-run` 时，在 replace **之前**把已读原字节写成同目录 `<文件名>.bak`（已存在则覆盖）。backup 失败则不写目标，该条目 `io_error`、退出 **1**。`changed=false` 不写 `.bak`（已有 `.bak` 也不删）。JSON 不新增 `backup` 键；人类轨不打印 `.bak` 路径
- 单独 `-`（v0.5）：读 stdin 全部字节，**不写盘、不写 `.bak`**。对 `-` 传 `--backup` → 退出码 **2**（进入 I/O 前，`usage_error`）。人类轨且非 `--json` 且非 `--dry-run` 时，stdout **只**放转码后的字节（Windows 二进制模式，避免擅自改换行）；状态行不写 stdout（`-v` 时写 stderr）。`--json` 占用 stdout，故不吐转换体，envelope 的 `files[0].path` 为 `-`
- 有 `--dry-run`：只报告将发生的变更，字节与 mtime 不变、**不写 `.bak`**（可与 `--backup` 同现）；stdin 模式下 stdout **不吐转换体**（人类轨 `would convert - : ...`）
- 递归时 `--exclude` 命中的文件不转码、不出现在 `files[]`（§2.8）
- 读取边界与 `inspect` 相同：顶层目录无法列出或顶层显式文件打开被拒绝 → **5**；深层权限失败可见且为 **1**，可读兄弟仍转换；读取中途失败 → `io_error` / **1**。`--dry-run` 只验证该读取边界，不写盘、不写 `.bak`。权限分类不改变已成功读到的字节及其转码结果
- 转码按 Unicode 码位，**不**改换行序列
- 输出字节与输入完全相同 → `changed=false`；文件路径不写盘，退出 **0**。stdin 过滤器人类轨非 dry-run / 非 JSON 时仍把（相同）字节写到 stdout
- `--from auto` 且检测为 binary / unknown：该参数是**文件或单独 `-`** → 条目 **3** `binary_file` / `unsupported_encoding`（stdin 不吐转换体）；该文件来自**目录遍历** → 跳过、警告、最终 **1**
- `--from` 显式指定：按该编码解码，失败 → **3** `decode_error`（目录内同为该条目失败，continue）。`iso-8859-1`、`shift-jis`、`cp932` 与 `windows-1252` 及其别名只在 `convert --from/--to` 合法
- 先把整个文件解码再编码；整份编解码成功后才输出转换体，且 `changed=true` 才进入既有 backup / atomic_write。编解码失败不改原件、已有 `.bak` 或符号链接，不留 `.encx.tmp`；stdin 不吐部分转换体。成功写回的链接契约不变；替换失败仍保留原件，备份语义与 v0.7 相同
- 显式遗留编码沿用 exact 往返：非法或截断输入、目标无法表示的字符、iconv 成功但返回非可逆次数，或反向转换字节与输入不同，均为 `decode_error` / **3**。不得静默丢字节或替换成问号。Shift_JIS 既有欧元、表情、Unicode 标签字符与不可逆反斜杠 / ASCII 波浪号拒绝不变；CP932 的后端映射差异及重复映射拒绝见 §5
- Windows-1252 未分配字节 `81/8D/8F/90/9D` 在解码输入与编码输出两端明确拒绝（`decode_error` / **3**），不依赖后端宽松程度
- `utf-16` 与四种显式遗留目标写回都不加 BOM
- 已是目标编码但 BOM/字节不同（例如 utf-8 → utf-8-bom）→ `changed=true`
- utf-16 写回（含 stdout）**不写 BOM**
- `--to gb18030` / `--from gb18030` 仅经 libiconv 的 `GB18030` 名。仅含 GBK 双字节的输出，inspect 仍报 `gbk`（检测顺序优先）

### 2.5 `newline <path>... --to <lf|crlf|cr> [--from auto|<encoding>] [--dry-run] [--backup] [--exclude <glob>]...` — 统一换行

解码后替换已有换行序列，再按**原编码 + 原 BOM 策略**写回。缺 `--to` → **2**。`--to` 只接受 `lf` / `crlf` / `cr`。

```bash
encx newline samples/fixtures/tree/src/main.cpp --to crlf --dry-run
# → stdout: would rewrite newlines ... : lf -> crlf
# → 不写盘；退出码 0
```

规则：

- 不在文件末尾凭空增减换行（只改已出现的 `\r\n`/`\n`/`\r`）
- 已是目标换行 → `changed=false`；文件路径不写盘、不写 `.bak`
- `--backup` 语义同 `convert`（§2.4）：仅真实路径写回前留 `.bak`；对 `-` 传 `--backup` → **2**
- 单独 `-`（v0.5）：语义同 `convert` 的 stdin 过滤器——结果写 stdout、不写盘、不写 `.bak`；`--dry-run` / `--json` 不吐转换体；人类轨非 dry-run 非 JSON 时 stdout 只放改写后的字节；按原编码+原 BOM 策略编码（utf-16 仍不写 BOM）
- 递归时 `--exclude` 命中的文件不改写、不出现在 `files[]`（§2.8）
- 读取边界与 `inspect` 相同：顶层目录无法列出或顶层显式文件打开被拒绝 → **5**；深层权限失败可见且为 **1**，可读兄弟仍改写；读取中途失败 → `io_error` / **1**。`--dry-run` 只验证该读取边界，不写盘、不写 `.bak`。权限分类不改变已成功读到的字节及其换行结果
- binary / unknown 策略同 `convert`
- UTF-16 必须走解码路径，禁止把 `0A` 当 LF 字节替换

### 2.6 `find <path>... [--not <encoding>] [--exclude <glob>]...` — 列出不等于给定编码的文件

只读扫描。普通文件直接检测；目录**默认递归**普通文件（不跟随目录符号链接 / junction，与 `inspect` 相同）。检测顺序同 §2.3。递归时 `--exclude` 命中则不列入结果、不计入 `match_count`（§2.8）。遍历顺序与 v0.7.3 相同。

`--not` 缺省 `utf-8`。v0.8 接受 §2.2 白名单内全部 canonical 名称及既有别名（`utf8`、`utf8-bom`、`utf-16-le`、`utf-16-be`、`gb-18030` 及大小写变体），解析后规范为 canonical，写入 `result.not`。白名单外的名称（含 `latin-1`、`shift-jis`、`auto`、`binary`）→ 退出码 **2**（`usage_error`），进入 I/O 前。

命中条件：inspect 判定出的 canonical 编码 **严格不等于** `--not` 的 canonical。因此：

- `utf-8` 与 `utf-8-bom` 严格区分。无 BOM 的 utf-8 在 `--not utf-8` 时不命中，在 `--not utf-8-bom` 时命中；有 BOM 的文件反过来
- `gbk` 与 `gb18030` 严格区分。纯 GBK 字节（如 `D6 D0`）仍判 `gbk`，所以 `--not gb18030` 会列出它，`--not gbk` 不列出。四字节 GB18030 反过来
- 纯 ASCII 与空文件按 §2.3 现有判定为 `utf-8`，与其它文件一样参与比较，不另设特例：`--not utf-8` 不列出，`--not gbk` 等会列出
- `binary` / `unknown`（JSON `encoding` 为 `null`）不等于任何白名单名，任意合法 `--not` 都命中
- 只把命中（及顶层/读取失败条目）写入结果；等于 `--not` 的文件不出现在 stdout / `result.files`

这是检查类命令（conventions §2）：用退出码表达「是否发现不等于 `--not` 的文件」。缺省 `--not utf-8` 时，命中集合与 v0.7.3 相同；人类轨与 JSON 除 envelope `version` 升为 `0.8.0` 外字节级一致。有命中时 `error.code` 仍为 `not_utf8`，不新增错误码；缺省时消息仍为「发现 N 个非 utf-8 文件」。

```bash
encx find samples/fixtures/tree
# → stdout 空（夹具均为 utf-8 无 BOM）
# → 退出码 0
```

规则：

- 零个路径 → 用法错误 **2**（不隐式 `.`，不隐式 stdin）
- `-`：读 stdin **全部**字节，当作**一个**文件，`path` 为 `-`。命中规则与普通文件相同（按 `--not` 严格比较；缺省时 utf-8 无 BOM 不列出，其余列出并退出 **1**）。必须是唯一路径参数
- `-` 与真实路径同时出现，或出现多个 `-` → 退出码 **2**（进入 I/O 前）
- 不提供 `--dry-run`、`--control-characters`、`--backup`（传入 → **2**）
- 多路径 / 目录：**不 fail-fast**，最终退出码取最大值
- 顶层不存在 **4**、无权限 **5**；空字符串路径 **3**。顶层目录无法列出或顶层显式文件打开被拒绝均为 **5**（`permission_denied`），不能成功返回空结果
- 深层目录无法列出，或目录遍历得到的文件打开被拒绝：失败可见，`partial_failure`，退出码 **1**；可读兄弟继续扫描。读取中途失败为 `io_error` / **1**。非普通文件在打开前判定，io_error/1，不阻塞。命中 `--exclude` 的路径不打开
- 目录链接跳过并 stderr 警告，计入 **1**（`partial_failure`）
- 人类轨默认每命中一行 `path encoding`（缺失 encoding 打 `-`）；`-q` 只打印 `path`
- 无命中：stdout 空，退出 **0**，`ok=true`，`match_count=0`
- 有命中：stdout 列出命中，退出 **1**，`ok=false`，`error.code="not_utf8"`（若同时有更高优先级条目错误，则取最大退出码，`error` 按 §3 批次规则）
- JSON 轨不受 `-q` 影响

### 2.7 stdin

单独一个 `-` 表示 stdin；缺路径仍退出 **2**（与 v0.4 一样，不隐式 stdin）。读写流是 I/O。

| 场景 | v0.7 |
|------|------|
| `inspect -` | 检查 stdin 全部字节；`path` 为 `-`（`--control-characters` 同样作用于已读字节） |
| `find -` | 把整份 stdin 当一个文件，按 `--not`（缺省 utf-8）严格比较。缺省时 utf-8 无 BOM → 无命中退出 0；否则列出 `-` 并退出 1 |
| `convert -` / `newline -` | 过滤器：转码/换行结果写 stdout，不写盘、不写 `.bak`。`--dry-run` 只报告、不吐转换体。`--json` 只放 envelope、不吐转换体 |
| `convert - --backup` / `newline - --backup` | 退出码 **2**，`error.code="usage_error"`，进入 I/O 前 |
| `-` 与真实路径混用，或多个 `-` | 退出码 **2**，`error.code="usage_error"`，进入 I/O 前 |
| 从 stdin **逐行读路径** | ❌ 不做 |

### 2.8 `--exclude <glob>` — 递归排除（v0.4）

四个子命令共用。口径对齐 emptyx / recentx 的 `path.Match` 语义（文档语义，**不复制源码**，不抽 `libs/`）：

- **匹配算法**：相对用户给出的**该次顶层路径**的相对路径与 pattern 都先把 `\` 归一为 `/`，再按 Go `path.Match`（`*` / `?` 不跨 `/`；`\\` 为转义；零新依赖）。
- **层级穿透**：对相对路径与裸文件名各匹配一次（OR），以支持 `--exclude "build"` 命中任意深度下的 `build`，以及 `--exclude "*.bin"` 命中 `noise.bin` / `nested/noise.bin`。
- **命中行为**：命中文件不列入结果、不读内容、不转码/不改换行；命中目录则不下钻。排除是过滤，不是错误，不产生新退出码。
- **根自身**：扫描根不参与 glob（避免把用户明确给出的顶层路径静默丢掉）。顶层单文件即使 basename 命中 pattern 仍处理。单独 `-` 的 stdin 不走 glob。
- **大小写**：一律 **case-sensitive**（即便 Windows 文件系统不敏感）。`--exclude "*.BIN"` 不匹配 `noise.bin`。有显式测试。
- **多次指定**：`--exclude` 可重复，逻辑 OR。
- **JSON**：未指定时 **不输出** `exclude` 键（与 v0.3 同形）；指定时 `result.exclude` 为调用方给出的 pattern 数组（原样字面量）。
- **校验**：空模式或非法 glob（如未闭合 `[`）→ `error.code="invalid_exclude"`，退出码 **3**（进入 I/O 前，`result=null`）。缺值 → 退出码 **2**。

缺省无排除，与 v0.3 兼容。

### 2.10 `completion <shell>` — 补全脚本

签名：`encx completion <shell>`。`<shell>` 恰好是 `bash`、`zsh` 或 `pwsh` 之一。缺参数、多余位置参数，或 `cmd` / `fish` / `powershell` / 大小写变体 → 退出码 **2**。

成功时 stdout **只**输出对应静态脚本，LF、无 BOM。不读取业务文件，不检测编码，不转换，不改写换行，不写入 shell profile。模板是编译期常量，不做运行时命令树生成，也不引入跨工具框架。

拒绝 `--json` 以及数据命令专属选项（`--expect-encoding`、`--expect-newline`、`--control-characters`、`--not`、`--exclude`、`--from`、`--to`、`--dry-run`、`--backup`）：退出码 **2**，stdout 为空，诊断在 stderr。这些选项写在子命令前、后或与 shell 名穿插，都按 **CLI11 已经解析到的子命令** 路由；子命令尚未选定时，只把第一个位置参数当作子命令，不在后续 token 里搜索 `man` / `completion`。因此 `encx inspect man`、`encx inspect completion` 仍是 inspect 的路径。数据命令原来的 JSON 错误 envelope 不变。

`-q` / `--quiet`、`-v` / `--verbose`、`--no-color` 接受，但不改变脚本字节。`-h` / `--help`、`-V` / `--version` 仍是帮助和版本。

Windows 上只有这条成功 stdout 使用二进制模式。帮助、版本、错误以及 inspect / find / convert / newline 不因此改模式。

补全覆盖六个子命令、现有 flag 与别名、编码别名。`auto` 只出现在 convert / newline 的 `--from`。newline 的 `--to` 只有 `lf` / `crlf` / `cr`。`--expect-newline` 才包含 `none`。带空格和 Unicode 的路径按一个词补全，不拆开。

v0.9.1 的 pwsh 路径候选全部作为单个字面参数插入。`CompletionText` 用单引号包裹，路径中的单引号写成两个单引号；`ListItemText` 与 `ToolTip` 是未加引号的路径，与插入文本分开。用户已经输入的单引号或双引号前缀先从匹配用的路径里剥掉，再按剥掉之后的目录前缀补全，替换范围包含该前缀，因此不会再包一层引号。目录分隔符保持用户已经输入的 `/` 或 `\`，不用 `Join-Path` 改写。补全只生成插入文本；回归只解析拼回后的命令，不把文件名当表达式执行。bash / zsh 与 man 正文不因该规则改写。

### 2.11 `man` — roff 手册页

签名：`encx man`。不接收位置参数。多余参数 → 退出码 **2**。

成功时 stdout 只输出静态 roff，LF、无 BOM。`.TH` 里的版本与 `encx --version` 相同。不读取业务文件，不安装到系统 man 目录。选项、错误路由和 Windows 二进制 stdout 与 `completion` 相同。

### 2.12 完整功能回归示例（按任务分配到帮助，非根帮助全文）

路径使用仓库夹具 `samples/fixtures/tree`（`samples/generate.ps1` 幂等生成）。`src/main.cpp` 为 UTF-8 无 BOM、LF。**convert / newline 针对夹具的示例必须带 `--dry-run`**，不改夹具。stdin 示例如 `inspect -` / `convert - --dry-run` 不碰夹具。编码往返、「命中非 utf-8」、含 NUL/ESC 的控制字符、四字节 GB18030、实写 `--backup` 核对 `.bak` 用例用测试/smoke 临时文件，**不改** `samples/generate.ps1`（NUL 与四字节 GB18030 不得进入 `tree/`，否则破坏 find 夹具全 utf-8）。

示例 1 — 检查：

```bash
encx inspect samples/fixtures/tree/src/main.cpp
# → Encoding: UTF-8；Newline: LF；BOM: -；Binary: false；Valid UTF8: true
# → 退出码 0
```

示例 2 — 换行 dry-run：

```bash
encx newline samples/fixtures/tree/src/main.cpp --to crlf --dry-run
# → would rewrite newlines ... : lf -> crlf
# → 退出码 0；文件字节不变
```

示例 3 — 转码 dry-run JSON：

```bash
encx convert samples/fixtures/tree/src/main.cpp --from utf-8 --to utf-8-bom --dry-run --json
# → envelope command=convert，files[0].changed=true，dry_run=true
# → 退出码 0
```

示例 4 — 扫描夹具树（全是 utf-8）：

```bash
encx find samples/fixtures/tree
# → stdout 空
# → 退出码 0
```

示例 5 — 单文件 find JSON：

```bash
encx find --json --not utf-8 samples/fixtures/tree/src/main.cpp
# → envelope command=find，result.not=utf-8，match_count=0，files=[]
# → 退出码 0
```

示例 6 — inspect 控制字符（夹具无控制字符）：

```bash
encx inspect --control-characters samples/fixtures/tree/src/main.cpp
# → Control chars: 0
# → 退出码 0
```

示例 7 — find 排除扩展名（夹具无 `.bin`，排除后仍无命中）：

```bash
encx find --exclude "*.bin" samples/fixtures/tree
# → stdout 空
# → 退出码 0
```

示例 8 — inspect stdin（整份当一个文件）：

```bash
encx inspect -
# stdin 喂一小段 utf-8（如 `hello` 加换行）
# → Encoding: UTF-8；File: -；Newline: LF
# → 退出码 0
```

示例 9 — convert stdin dry-run（不吐转换体）：

```bash
encx convert - --to utf-8-bom --dry-run
# stdin 喂 utf-8 文本
# → would convert - : utf-8 -> utf-8-bom
# → stdout 不含转码后的字节；退出码 0
```

示例 10 — convert 到 gb18030 dry-run（不改夹具）：

```bash
encx convert samples/fixtures/tree/src/main.cpp --from utf-8 --to gb18030 --dry-run
# → 夹具为 UTF-8 ASCII，输出字节与 gb18030 相同：unchanged ... (already gb18030)
# → 退出码 0；文件字节不变
```

示例 11 — convert `--backup` dry-run（不写盘、无 `.bak`）：

```bash
encx convert samples/fixtures/tree/src/main.cpp --from utf-8 --to utf-8-bom --backup --dry-run
# → would convert ... : utf-8 -> utf-8-bom
# → 退出码 0；文件字节不变；同目录无 main.cpp.bak
```

示例 12 — `find --not gbk`（夹具纯 ASCII 判为 utf-8，只读）：

```bash
encx find --not gbk samples/fixtures/tree/src/main.cpp
# → stdout: samples/fixtures/tree/src/main.cpp utf-8
# → 退出码 1；文件字节不变
```

示例 13 — Bash 补全脚本：

```bash
encx completion bash
# → stdout 为 bash 补全脚本，含六个子命令
# → 退出码 0；不读文件、不改 profile
```

示例 14 — roff 手册页：

```bash
encx man
# → stdout 为 roff，.TH 版本与 encx --version 一致
# → 退出码 0
```

示例 15 — convert 到 iso-8859-1 dry-run（不改夹具）：

```bash
encx convert samples/fixtures/tree/src/main.cpp --from utf-8 --to iso-8859-1 --dry-run
# → 夹具为 UTF-8 ASCII：unchanged ... (already iso-8859-1)
# → 退出码 0；文件字节不变
```

示例 16 — 显式 latin-1 别名 dry-run（不改夹具）：

```bash
encx convert samples/fixtures/tree/src/main.cpp --from latin-1 --to utf-8 --dry-run
# → 别名规范为 iso-8859-1；ASCII 往返不变：unchanged ... (already utf-8)
# → 退出码 0；文件字节不变
```

示例 17 — 显式 CP932 dry-run（不改夹具）：

```bash
encx convert samples/fixtures/tree/src/main.cpp --from utf-8 --to cp932 --dry-run
# → ASCII 往返不变，退出码 0；不改夹具
```

示例 18 — 显式 cp1252 别名 dry-run（不改夹具）：

```bash
encx convert samples/fixtures/tree/src/main.cpp --from cp1252 --to utf-8 --dry-run
# → encoding_from=windows-1252，ASCII 往返不变，退出码 0；不改夹具
```

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填 encx 触发场景。

| 退出码 | 含义 | encx 触发场景 |
|--------|------|----------------|
| 0 | 成功 | inspect 全部成功（含 expect 匹配；含 `--control-characters` 报出控制字符；含 `inspect -`）；find 扫描完成且无命中（检测 canonical 等于 `--not`；缺省 utf-8，故无非 utf-8 命中，含 `find -` 为 utf-8、含纯 ASCII）；convert/newline 全部写完或已是目标或 dry-run 报告成功；stdin 过滤器成功写出转换体；completion / man 正常输出脚本或 roff |
| 1 | 一般性失败 / 结果为否 | find 发现至少 1 个 canonical 不等于 `--not` 的文件（缺省即非 utf-8，含 stdin、含 binary/unknown）；`--expect-*` 不匹配；目录遍历跳过（目录链接、内部 binary）；批次部分失败 |
| 2 | 用法错误 | 未知子命令/flag、缺路径、缺 `--to`、非法编码名/换行名、`find --not` 不在编码白名单、`-` 与真实路径混用或多个 `-`、`--exclude` 缺值、对 `-` 传 `--backup`、`inspect`/`find` 传 `--backup`；completion 缺 shell、shell 非法或多余参数；man 多余参数；向 completion / man 传入 `--json` 或数据命令专属选项 |
| 3 | 输入无效 | 空路径；单文件或 stdin binary/unknown 无法转；显式 `--from` 解码失败；`--exclude` 空模式或 glob 语法非法 |
| 4 | 资源不存在 | 顶层路径不存在 |
| 5 | 权限不足 | 顶层路径无权限：顶层目录无法列出，或顶层显式文件打开被拒绝 |
| 10-63 | 工具自定义 | 暂无占用 |
| 124 | 超时 | 预留（v0.11.1 不会出现） |

v0.8.0 实际可能出现的退出码仍为：**0、1、2、3、4、5**。不新增退出码。`find --not` 接受其它白名单名不新增退出码：命中仍是 **1** / `not_utf8`，白名单外仍是 **2** / `usage_error`。命中 `--exclude` 本身不新增退出码。`--control-characters` 不新增退出码。stdin 过滤器不新增退出码。gb18030 不新增退出码。`--backup` 不新增退出码（失败走既有 `io_error` / 1）。写回替换失败（含目标已是目录）同样走既有 `io_error` / 1，不新增退出码。深层权限失败走既有 `partial_failure` / 1，不把深层失败升成退出码 5。非普通文件在打开前判定仍是既有 `io_error` / 1，不新增退出码。

v0.9.0 实际可能出现的退出码仍为：**0、1、2、3、4、5**。completion / man 的成功是 **0**，参数或选项错误是 **2**，不新增退出码。

v0.9.1 实际可能出现的退出码仍为：**0、1、2、3、4、5**。pwsh 路径引用不新增退出码。

v0.10.0 实际可能出现的退出码仍为：**0、1、2、3、4、5**。新编码的非法名仍是 **2**；不可表示或非法字节仍是 **3** / `decode_error`。不新增退出码。

v0.11.1 实际可能出现的退出码仍为：**0、1、2、3、4、5**。CP932 / Windows-1252 的非法名仍是 **2**；非法、不可表示、不可逆输入或 Windows-1252 未分配字节仍是 **3** / `decode_error`。不新增退出码。

报错策略：多路径 continue，最终取最大退出码。用法错误（2）与 `--exclude` 非法（3）在 I/O 前，`result=null`。

Windows 本机若无法稳定构造顶层无权限（退出码 5），测试 SKIP 并注明；Unix 用 `chmod` / `filesystem::permissions`。不为该夹具单开范围。

## 4. JSON 输出

### 4.1 Envelope

```json
{
  "tool": "encx",
  "version": "0.12.0",
  "command": "inspect",
  "ok": true,
  "result": { "files": [] },
  "error": null
}
```

出错（退出码 2）形状：`result=null`，`error.code="usage_error"`。`--exclude` 空/非法（退出码 3）形状：`result=null`，`error.code="invalid_exclude"`。部分失败或 find 有命中时 `ok=false` 且保留 `result`。

### 4.2 各子命令 result schema

**`inspect`**：`result.files[]`

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `path` | string | 否 | 用户路径或 `目录参数/相对路径`（`/` 分隔相对段）；stdin 为 `-` |
| `ok` | bool | 否 | |
| `encoding` | string | 是 | canonical；binary/unknown 为 `null` |
| `newline` | string | 否 | `lf`/`crlf`/`cr`/`mixed`/`none` |
| `bom` | string | 是 | 小写 hex 无空格，无 BOM 为 `null` |
| `binary` | bool | 否 | |
| `valid_utf8` | bool | 否 | 仅 `utf-8` / `utf-8-bom` 且载荷合法时为 true |
| `size` | integer | 是 | 字节数；失败时 `null` |
| `error` | object | 是 | `{code,message}` 或 `null` |
| `has_control_characters` | bool | 否* | 仅 `--control-characters` 且该条目成功打开时出现 |
| `control_character_count` | integer | 否* | 同上；≥0 |

不加 `--control-characters` 时 **不输出** 这两键（v0.2 JSON 形状）。失败条目省略这两键。

未指定 `--exclude` 时 **不输出** `exclude` 键。指定时各子命令的 `result` 增加 `exclude`（string[]，调用方字面量）。

**`find`**：`result.not`（string，canonical；缺省 `utf-8`。v0.8 起为 `--not` 解析后的白名单 canonical，不再恒为 `utf-8`）+ `match_count`（integer，仅计编码命中，不含 I/O 失败、不含被 `--exclude` 跳过的文件）+ `files[]`（字段同 inspect **不含**控制字符键）。`files` 只含命中与失败条目。命中条目 `ok=true`。不新增键。

**`convert`**：`result.dry_run`（bool）+ `files[]`：`path`、`ok`、`encoding_from`、`encoding_to`、`changed`、`error`。不加 `--backup` 时形状与 v0.6 相同；加 `--backup` 时 **不**新增 `backup` 键。

**`newline`**：`result.dry_run` + `files[]`：`path`、`ok`、`encoding`、`newline_from`、`newline_to`、`changed`、`error`。同样不新增 `backup` 键。

### 4.3 错误码（error.code）

`usage_error` · `invalid_input` · `invalid_exclude` · `not_found` · `permission_denied` · `decode_error` · `unsupported_encoding` · `binary_file` · `expect_mismatch` · `not_utf8` · `partial_failure` · `io_error`

| code | 退出码 | 场景 |
|------|--------|------|
| `usage_error` | 2 | 非法 flag/参数组合、缺 `--to`、`find --not` 不在编码白名单、`-` 与真实路径混用或多个 `-`、`--exclude` 缺值、对 `-` 传 `--backup`、`inspect`/`find` 传 `--backup` |
| `invalid_input` | 3 | 空路径 |
| `invalid_exclude` | 3 | `--exclude` 空模式或 glob 语法非法 |
| `not_found` | 4 | 顶层不存在 |
| `permission_denied` | 5 | 顶层无权限：顶层目录无法列出，或顶层显式文件打开被拒绝。深层不用此码 |
| `decode_error` | 3 | 按指定/检测编码解码失败 |
| `unsupported_encoding` | 3 | `--from auto` 得到 unknown（文件或 stdin） |
| `binary_file` | 3 | `--from auto` 得到 binary（文件或 stdin） |
| `expect_mismatch` | 1 | inspect 期望不匹配 |
| `not_utf8` | 1 | find 发现至少 1 个 canonical 不等于 `--not` 的文件（缺省即非 utf-8）。码名保持 `not_utf8`，不新增 error.code |
| `partial_failure` | 1 | 目录链接跳过、深层目录无法列出、目录内文件打开被拒绝，或批次部分失败。失败必须出现在 stderr 与对应 JSON 条目；可读兄弟仍保留 |
| `io_error` | 1 | 打开成功后读取中途失败，或打开失败但不是权限拒绝；POSIX 上非普通文件在打开前判定，io_error/1，不阻塞。也含 `--backup` 写 `.bak` 失败与替换失败。不是「打开被拒绝」的同义词 |

## 5. 平台与编码规则

- 命令行与路径按 UTF-8 处理（conventions §4）。Windows 宽命令行转 UTF-8；打开文件用 Unicode API。Windows 同时接受 `/` 与 `\`。
- 长路径 `>260`：必要时加 `\\?\`。
- 始终按**二进制**读写；Windows 不得用文本模式 ifstream（避免擅自改换行）。
- 文件内容**不是**「一律当 UTF-8」：encx 显式声明处理其它编码（conventions §4 例外）。
- GBK / GB18030 仅经 iconv 的固定 `GBK` / `GB18030` 名。convert 显式的 ISO-8859-1、Shift_JIS、CP932 与 Windows-1252 分别仅经固定 `ISO-8859-1`、`SHIFT_JIS`、`CP932` 与 `WINDOWS-1252` 名。用户字符串不直接传入 iconv，不暴露其它编码名，不追加 `//IGNORE` / `//TRANSLIT`；沿用 exact 往返。
- v0.11 CP932 后端实测：Windows GNU libiconv 1.18 与 Linux glibc 2.43 的 `5C/7E` 均为 U+005C/U+007E，`8160` 分别为 U+301C/U+FF5E。`8740`↔U+2460、`FA40`↔U+2170、`FA5C`↔U+7E8A、`81E0`↔U+2252、`F040`↔U+E000。`ED40` 解为 U+7E8A 但反向选 `FA5C`，`8790` 解为 U+2252 但反向选 `81E0`，因此拒绝。U+2160 的规范字节 GNU 为 `FA4A`、glibc 为 `8754`；U+FFE2 的规范字节 GNU 为 `FA54`、glibc 为 `81CA`；其重复输入（含 `EEF9`）因往返不同拒绝。两端会把 U+301C/U+FF5E 编成 `8160`，但只有各自解码对应的 Unicode 可逆。glibc 把 U+00A5/U+203E 编成 `5C/7E`，exact 拒绝；GNU 直接失败。两端对 U+E0001 标签成功返回 0 却空输出，exact 拒绝。残缺 `82` 为 EINVAL、`827F` 为 EILSEQ。不补 Windows 私有映射或规范化；支持范围为后端的精确可逆交集，不是全部 Windows 有效字节。
- v0.11 Windows-1252：两后端 `80`↔U+20AC、`91/92/93/94`↔U+2018/U+2019/U+201C/U+201D；后端实测也拒绝 `81/8D/8F/90/9D`，encx 仍在解码输入和编码输出显式拒绝，不依赖后端策略。ISO-8859-1 的 `80` 仍是 U+0080，不混称。标签字符吞字节由 exact 拒绝。
- Windows 与 Linux 的 iconv 不是同一实现。已核实：Windows 为 GNU libiconv 1.18（`_LIBICONV_VERSION 0x0112`）；Linux 门禁用发行版 glibc iconv（本版在 Ubuntu glibc 2.43 上实跑）。两端 `SHIFT_JIS` 都把 `0x5C` 解成 U+00A5、`0x7E` 解成 U+203E、`0x8160` 解成 U+301C、`0x815C` 解成 U+2015，并拒绝 `0x8740` / `0xED40` / `0xFA40`。glibc 的正向转换还会把 U+005C 与 U+007E 收成这两个字节，但解码回不去；encx 用反向字节比较拒绝。GNU libiconv 直接对这两个字符返回失败。两端都会在返回值仍为 0 时丢掉 U+E0001 一类标签字符，encx 同样拒绝。GNU libiconv 把用户区 `0xF040` 映到 U+E000；glibc 拒绝该字节。这不是 CP932，也不另补字符表。不声称逐码位跨平台一致或「纯 JIS 子集」。
- macOS 本版未实跑。交叉编译成功 ≠ 运行验证通过。数据命令的 stdin/stdout 按二进制读写（Windows 不得用文本模式）。completion / man 的成功 stdout 在 Windows 上单独使用二进制模式，其它输出不因此改写。

## 6. 非目标

- ❌ 完整 iconv（任意编码名、`//IGNORE`、`//TRANSLIT`）
- ❌ 把 ISO-8859-1、Shift_JIS、CP932 或 Windows-1252 放进检测 / auto，或按疑似字节改判；声称支持全部 Windows 有效字节或私补码表
- ❌ 哈希/清单/核对（hashx）；文件头魔数（headx）；体积统计（sizex）
- ❌ 完整 `.gitignore` / `**` glob
- ❌ `find --not`、`newline --from`、`inspect --expect-encoding` 接受 `iso-8859-1` / `shift-jis` / `cp932` / `windows-1252` 及其别名；`find` / `convert` / `newline` 的 `--control-characters`
- ❌ 从 stdin 逐行读路径列表
- ❌ 抽取 `xutils-cpp/libs/`（会改 hashx/headx；本版禁止碰已发布工具）
- ❌ 改 `samples/generate.ps1`、`docs/conventions.md`、CI workflow
- ❌ 把补全脚本写入用户 profile，或把 man 安装到系统目录
- ❌ AI 增强层

## 7. 架构

分层对齐 hashx/headx（conventions §14 的 C++ 翻译）。**不**提取 `libs/`。

```
xutils-cpp/
├─ CMakeLists.txt              # 交叉点：已含 apps/encx 与 tests/encx（v0.1 落地，本版不改根）
├─ vcpkg.json                  # 已含 libiconv
├─ apps/encx/
│  ├─ CMakeLists.txt           # find_package(Iconv) 仅此处
│  └─ src/
│     ├─ main.cpp
│     ├─ cli/                  # CLI11 子命令、find、--dry-run、--backup、--exclude、stdin `-`、帮助示例、completion/man
│     ├─ docs/                 # completion / man 静态模板。不抽到跨工具库
│     ├─ core/                 # 检测、UTF 编解码、换行、GBK/GB18030、写回、.bak、stdin 读、控制字符计数、path.Match 排除；禁 CLI11
│     └─ output/               # 双轨；nlohmann-json 只出现在本层
└─ tests/encx/
```

### 7.1 依赖评估

按 [conventions.md §10](../conventions.md) 六列。C++ 线「AOT 兼容性」列填 **N/A**。本版不新增依赖。

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| CLI11 | 子命令与保留 flag | vcpkg `cli11` 已有 2.x | 手工 getopt | conventions §5；不新增 CLI 库 | N/A |
| nlohmann-json | `--json` envelope | vcpkg `nlohmann-json` 已有 3.x | 手写拼接 | 与 hashx/headx 同源；仅 output 层 | N/A |
| Iconv::Iconv | GBK / GB18030，以及 convert 显式的 ISO-8859-1 / Shift_JIS / CP932 / Windows-1252 ↔ UTF-8 | Windows：vcpkg GNU libiconv 1.18。Linux：系统 iconv（本版 Ubuntu glibc 2.43） | 手写码表；ICU；把 CP932 当作 Shift_JIS 或 Windows-1252 当作 ISO-8859-1 | 沿用已链接的 iconv，不新加依赖、不私补字符表。遗留编码仅使用固定 `GBK`、`GB18030`、`ISO-8859-1`、`SHIFT_JIS`、`CP932` 与 `WINDOWS-1252` 名。沿用 exact 往返，Windows-1252 未分配字节另作显式守卫；两端映射差异与不可逆拒绝见 §5。不是完整 iconv 产品面 | N/A |
| doctest | 单测与命令级驱动 | vcpkg `doctest` 已有 2.x | Catch2 | 与 hashx 一致。**仅测试，不入发布物** | N/A |
| C++20 标准库 | filesystem / 二进制 I/O | 实现自带 | simdutf | UTF-8/16/BOM/换行手写（学习点）；不另加 UTF 库 | N/A |

根 `CMakeLists.txt` 不把 `find_package(Iconv)` 做成全局依赖。OpenSSL 仍只给 hashx。本机 `VCPKG_ROOT` 用 scoop vcpkg。

## 8. 测试计划

v0.11 追加（保留旧版）：

- CP932：两后端实测 `5C/7E/8160`、扩展 `8740/FA40/FA5C/F040`、重复映射 `ED40/EEF9/8790` 的往返拒绝、残缺双字节；Unicode 非可表示、标签吞字节与非规范映射拒绝。
- Windows-1252：全部 251 个已分配字节往返、euro/弯引号；五个未分配字节及对应控制码位明确拒绝、非法 UTF-8 与不可表示 Unicode 拒绝。
- 文件/stdin 双向、四名称及大小写、非法名称、human/JSON/quiet/verbose、dry-run、backup、无变化、空输入、失败 stdout 无部分结果且原件/已有 bak/链接不变、写入失败保留原字节、目录与 exclude。
- 新 help 示例 17/18 逐条测试；三套 completion 只在 convert 枚举新名称，man/help/版本/README/smoke 同步；检测、auto、find/expect/newline 白名单及旧 Shift_JIS/Latin-1/GBK/GB18030 回归。
- Windows：实际隔离 samples，Debug preset default 全量构建/CTest 与 encx smoke -Build；独立 Ninja Release + 现有 vcpkg toolchain 全量构建/CTest，并针对 Release 可执行文件跑 encx smoke；Release version/help/新增示例逐步核对退出码。
- Linux：唯一临时克隆记录验收 HEAD，普通用户生成 samples，Debug / Release 各全量构建/CTest，并分别对相应可执行文件跑 encx smoke；glibc 映射断言。以上均为必需门禁，不声明已全部通过。macOS 未实跑，不扩平台承诺。

### 8.0 专项复验入口

scripts/tests/encx-acceptance.py --repo <已提交源码树> --exe <独立Release产物> --logs <新的证据目录> 逐命令记录双流、原生码、SHA 和产物哈希；Linux 另传 --fault-library，由 cc -shared -fPIC scripts/tests/encx-faults.c -o <私有目录>/faults.so -ldl 构建。真实 OS 文件限额/权限/FIFO/socket 与精确目标 read/rename 故障注入分组报告，故障库不进入产品链接。
scripts/tests/encx-consumers.py --artifacts <专项证据目录> --logs <新的消费者证据目录> --zsh-root <任务内zsh解包根> 在 Linux 用真实交互 Bash/Zsh 行编辑消费原始脚本，并用 man/groff 消费 roff；Windows 发出的脚本可以作为跨平台工件输入，消费者宿主明确记为 Linux，不冒称 Windows 原生 Bash/Zsh。PowerShell 的编码枚举与 20 类路径由真实 TabExpansion2 验证。
这些入口补充专项证据，不替代完整 CTest 与 smoke。

### 8.1 核心单元测试

保留 v0.1：

- 空缓冲 → utf-8 / none / valid_utf8
- UTF-8 BOM；UTF-16LE/BE encode 不以 BOM 开头，无 BOM 仍能 detect + decode 往返
- 严格 UTF-8 拒绝过长编码
- LF / CRLF / mixed 检测与 `rewrite_newlines` 不在末尾添换行
- GBK「中文」往返（libiconv）；纯 GBK 字节仍 detect 为 `gbk`
- 四字节 GB18030（如 `81 30 81 30`）detect 为 `gb18030`；双字节 + 四字节混合仍为 `gb18030`
- 需四字节的 Unicode（如 😀）`encode_from_utf8` / `decode_to_utf8` 经 `GB18030` 往返
- 含 NUL → binary
- 控制字符：TAB/LF/CR 不计；ESC / DEL / C1（U+0080）计入；UTF-8 续字节不当 C1
- `--exclude`：`path.Match` 大小写敏感；相对路径与裸名；空/非法 pattern；根自身不匹配

### 8.2 命令级 golden

保留 v0.1 / v0.2 / v0.3 / v0.4 / v0.5 / v0.6 全部命令级用例，并追加：

- §2.12 十八条示例逐条对应；convert/newline dry-run 后夹具字节不变；示例 12 只读，夹具字节不变；示例 13 / 14 只输出静态工件
- completion bash / zsh / pwsh：原始 stdout 为 LF、无 BOM，且与静态模板字节相同；`-q` / `-v` / `--no-color` 不改变这些字节
- pwsh 路径补全回归：在临时 `-NoProfile` 会话点源 `encx completion pwsh`，不改 profile、不注册全局补全。自建文件名覆盖空格、Unicode、单引号、分号、`$`、反引号、`&`、圆括号、方括号，以及 `/` 与 `\` 目录前缀和已有引号前缀。`TabExpansion2` 的 `CompletionText` 拼回后只解析：恰好一条语句、恰好一个单引号字面路径参数，解析值等于原路径；显示文本与插入文本分开。不执行文件名携带的文本
- completion 缺参、非法 shell、多余参数，man 多余参数，以及 `--json` 出现在子命令前、中、后：退出码 2，stdout 为空，stderr 有诊断
- 数据命令专属选项出现在 completion / man 上同样退出码 2 且 stdout 为空
- `encx inspect man`、`encx inspect completion` 不输出 roff 或补全脚本；带 `--json` 时仍是 inspect 的 envelope
- 数据命令缺路径或未知 flag 且带 `--json` 时，JSON 错误 envelope 仍在 stdout
- 三份脚本都含六个子命令、现有 flag/别名和编码枚举；man 的 `.TH` 版本与 `--version` 一致，选项连字符为 `\-`
- 字节断言直接检查原始 stdout，不先剥 CR
- 示例 11：`--backup --dry-run` 夹具字节不变、同目录无 `main.cpp.bak`
- 临时文件 `convert --to utf-8-bom --backup`：`.bak` 字节与写回前原文相同；目标已转码
- 临时文件 `--dry-run --backup` 无 `.bak`
- `changed=false`（已是目标编码/换行）不写 `.bak`
- 已有 `.bak` 被覆盖为本次原文
- `convert - --backup` / `newline - --backup` → 2，进入 I/O 前
- `inspect --backup` / `find --backup` → 2
- newline 实写 `--backup`：`.bak` 为原文 LF 字节
- utf-16le 写回仍无 BOM（可顺带 `--backup`）
- 自建临时目录上直接调用 `atomic_write`：替换已有普通文件成功，内容为新字节，`.encx.tmp` 不残留
- 自建临时目录上以已有空目录为目标调用 `atomic_write`：必须失败，该目录仍存在且仍为空，`.encx.tmp` 不残留
- 既有正常替换与 `--backup` 实写 / dry-run / 覆盖用例保留
- `find --not`：每个白名单名（`utf-8`、`utf-8-bom`、`utf-16le`、`utf-16be`、`gbk`、`gb18030`）至少一个用例。匹配文件不列出、退出 0，`result.not` 为 canonical
- 纯 GBK（`D6 D0`）`--not gbk` 不列出；`--not gb18030` 列出且 `encoding=gbk`。四字节 GB18030 反过来
- utf-8 与 utf-8-bom 互相 `--not`：列出对方、不列出自己。纯 ASCII 按检测 `utf-8` 参与比较
- 别名 `utf8`、`utf8-bom`、`utf-16-le`、`UTF-16-BE`、`gb-18030` 规范到 canonical
- `--not latin-1` / `--not shift-jis` → 2，进入 I/O 前（路径不存在也不变成 4）
- 缺省 `--not utf-8` 的命中集合、`error.code=not_utf8` 与消息「发现 N 个非 utf-8 文件」保持 v0.7.3（除 `version`）
- 临时四字节 GB18030 文件 → `inspect` JSON `encoding=gb18030`；`find` 列出并退出 1
- `convert --from utf-8 --to gb18030 --dry-run` 夹具 main.cpp 不改盘
- `convert --to latin-1` / `--from SJIS` 规范为 canonical 并完成显式转换。v0.10 历史：`convert --to cp932` / `--from windows-1252` → 2；v0.11 将这两条拒绝用例改为显式转换正向用例，其它命令拒绝新名称及别名的用例保留
- ISO-8859-1 全部 256 字节往返；`0x80` 是 U+0080 不是欧元；NUL 与 `EF BB BF` 在显式 `--from iso-8859-1` 下是内容，自动检测仍分别是 binary 与 utf-8-bom
- Shift_JIS：`あ`/`ア`/`亜`/`日`/半角 `ｱ`；孤立前导、非法尾字节、`0x8740`/`0xED40`/`0xFA40` 拒绝
- `0x5C`↔U+00A5、`0x7E`↔U+203E、`0x8160`↔U+301C、`0x815C`↔U+2015；U+005C、U+007E、U+FF5E、U+2014 拒绝。GNU libiconv 1.18 的 `0xF040`↔U+E000；glibc 拒绝 `0xF040`
- 欧元、表情、标签字符失败且 stdout 无部分转换体；原件与已有 `.bak` 不变
- 文件、目录、stdin、JSON/quiet/verbose、dry-run/backup/exclude、空文件、无变化 mtime 保持既有写回语义。原子替换失败仍由既有 `atomic_write` 用例覆盖
- `inspect --control-characters` 夹具 main.cpp → `Control chars: 0`、JSON `has_control_characters=false` 且 `control_character_count=0`；不加 flag 时 JSON 无这两键
- 临时文件含 ESC（仍为 utf-8）→ count=1、encoding=utf-8、退出 0
- 临时文件含 NUL+ESC → encoding 为 binary，count≥2、退出 0
- TAB/LF/CR 不计；UTF-8 `C2 80`（U+0080）计 1
- `find --control-characters` → 退出 2
- `find` 夹具树 / 单文件 utf-8 → 退出 0、stdout 空、`match_count=0`
- 临时 utf-8-bom / GBK / binary 文件 → `find` 列出并退出 1；空文件不列出
- `-q` find 只打印路径；`-q` inspect 即使带 `--control-characters` 仍三列
- `find` 零路径 → 2
- `inspect` / `find` / `convert` / `newline`：`-` 与真实路径混用或多个 `-` → 2；混用时不写盘
- `inspect -` 喂 utf-8 → path `-`、encoding utf-8、退出 0
- `find -` 喂 utf-8 → 退出 0、stdout 空；喂 utf-8-bom → 列出 `-` 退出 1
- `convert - --to utf-8-bom` 人类轨 stdout 为带 BOM 的字节、不写盘；`--dry-run` 只报告 `would convert -`、stdout 不含 BOM 体
- `newline - --to crlf` 人类轨 stdout 为 CRLF 字节；`--json` 不吐转换体
- utf-16le 经 stdin convert 写出仍无 BOM
- `find` 不存在 → 4
- Unix 非特权用户、仅用临时目录：不可读扫描根 → inspect/find/convert/newline 均为退出码 **5**、`permission_denied`，不能成功返回空 `files`；不可读显式文件同样是 **5**。深层不可读目录与深层不可读文件 → 退出码 **1**、`partial_failure`，人类轨与 JSON 都能看到该错误，可读兄弟继续处理。权限在用例结束时恢复。convert/newline 用 `--dry-run` 验证读取边界且不写盘；既有真实写回与 `--backup`、空目录替换失败用例保留。打开成功后的读取失败仍是 `io_error`，不是 `permission_denied`。Windows 造不出顶层无权限则 SKIP 并注明；特权用户无法用 mode `000` 构造该场景时不得把它当成通过
- `--help` 示例字符串与测试一一对应
- Windows `/` 与 `\` 打开同一文件 encoding 相同（inspect 与 find）
- 临时树含 utf-8 与 `.bin`：`find` 命中 `.bin` 退出 1；`--exclude "*.bin"` 跳过并退出 0；`--exclude "*.BIN"` 大小写敏感仍命中
- 空 `--exclude` / 非法 `[` → 退出 3、`invalid_exclude`；缺值 → 2
- 扫描根自身不因 glob 被跳过；命中目录不下钻
- convert `--dry-run --exclude` 不列出被跳过文件
- 未指定 `--exclude` 时 JSON 无 `exclude` 键；指定时为 pattern 数组
- 文件系统、stdin/stdout 是 I/O：排除用例用临时目录实建树；过滤器用例经真实管道喂字节
- POSIX 临时目录 `mkfifo`：`read_all_bytes` 快速返回 `io_error` / **1**、字节为空；含 FIFO 的目录 `list_targets` 不列出该 FIFO。指向 FIFO 的符号链接同样及时拒绝；预检查后被替换的路径须由非阻塞打开和同句柄校验拒绝。不访问真实秘密，用例结束清理临时目录。Windows 不构造 FIFO

### 8.3 smoke

`scripts/smoke.ps1`：`ValidateSet` 含 `encx`；本版检查要求：`-V` 期望 0.12.0、inspect 夹具、`newline --dry-run`、`find` 夹具树、临时 NUL/ESC 文件 `inspect --control-characters`、临时树 `find --exclude "*.bin"` 跳过该扩展名、`encx inspect -` 喂一小段 utf-8、临时四字节 GB18030 文件 `inspect --json` 断言 `encoding=gb18030` 且 `version=0.12.0`、临时文件 `convert --to utf-8-bom --backup` 再核对 `.bak` 与原文相同、临时 `0x82 0xA0` 以 `--from shift-jis` 转成 UTF-8「あ」、新增 CP932 / Windows-1252 显式双向转换与别名、Windows-1252 未分配字节拒绝、以及 `completion bash|zsh|pwsh`、缺 shell、`man` 与多余参数。原始字节与 pwsh 引用回归由命令级测试检查，smoke 不替代 exact 往返与输出/写回安全断言。Windows / Linux 的 Debug / Release 各自都必须执行全量 CTest 与 encx smoke；此处描述验收要求，不代表最终验证通过。CI `release-cpp.yml` 的 `encx-v*` 已覆盖，本版不改 workflow。权限用例与 FIFO 用例依赖 POSIX，不放进 Windows smoke。

## 9. 发布

### 9.1 单文件二进制

- 产物：`encx.exe` / `encx`。win-x64 优先。C++ 不交叉编译作为发布手段。
- `-V/--version` 输出 `encx 0.12.0`。目标独立附注标签 `encx-v0.12.0`（不覆盖 `encx-v0.10.0` 及更早标签，另保留 encx-v0.11.0）；Windows / Linux 的 Debug / Release 全量 CTest 与 encx smoke 门禁缺失或失败时，不得集成或发版。macOS 未实跑，不声明运行验证通过。
- 语言标准：C++20。

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `encx.exe` |
| `linux-x64` / `osx-arm64` | `encx` |

### 9.2 交叉点登记

| 路径 | 本版改动 |
|------|----------|
| `xutils-cpp/apps/encx/**`、`xutils-cpp/tests/encx/**` | convert 显式 CP932 / Windows-1252 及别名、固定 iconv 名、exact 往返与未分配字节守卫、输出/写回安全、帮助、man、三套补全与回归；版本 0.12.0。保留 ISO-8859-1 / Shift_JIS 与其它既有回归，不扩检测或其它命令白名单 |
| `xutils-cpp/CMakeLists.txt` | 不改（v0.1 已 add_subdirectory） |
| `xutils-cpp/vcpkg.json` | 不改（已有 libiconv） |
| `.github/workflows/release-cpp.yml` | 不改（`encx-v*` 已覆盖） |
| `scripts/smoke.ps1` | 只改 encx 段：版本期望 0.12.0，并覆盖 CP932 / Windows-1252 显式转换、别名与未分配字节拒绝，保留 Shift_JIS 及既有检查。不改其它工具 |
| `README.md` | 目录表 encx 行更新至本版实际验收状态 |
| `docs/tools/encx.md` | 同步 v0.11 显式转换范围、后端限制、版本、示例、测试与发布门禁；保留 v0.10 历史记录 |
| `samples/generate.ps1` | 不改 |
| `docs/conventions.md` | 不改 |
| `xutils-dotnet/**`、`xutils-go/**`、hashx/headx 源码 | 不碰 |

## 10. 未来演进（先记录，不实现）

| 演进项 | 说明 | 归属 |
|--------|------|------|
| 更多遗留编码 | CP932 与 Windows-1252 已在 v0.11 批准；其它编码仍需单独批准，不做完整 iconv | 按需 |

## 附录：历史版本演进（不作为当前用法或验收状态）

以下保留历史说明；与当前 v0.12.0 规则冲突时，以当前规则为准。

> **v0.11 显式双向转换**：仅 `convert --from/--to` 增加 `cp932`（唯一别名 `ms932`）与 `windows-1252`（唯一别名 `cp1252`），ASCII 大小写不敏感，固定映射到 iconv `CP932` / `WINDOWS-1252`。CP932 不冒充 Shift_JIS，Windows-1252 不冒充 ISO-8859-1。检测、auto、find、expect 与 newline 白名单不扩张。沿用 exact 往返，非法输入、不可逆返回值或反向字节不一致均为 `decode_error` / 3。Windows-1252 未分配字节 `81/8D/8F/90/9D` 在编解码两端明确拒绝，不依赖后端宽松程度。整份编解码成功后才输出或进入 backup / atomic_write；失败不得输出部分结果，不改原件、已有 `.bak` 或符号链接。成功写回的链接契约与换行、dry-run 保持既有语义。不声称接受全部 Windows 有效字节，不私补码表，不开放任意 iconv 名。Windows GNU libiconv 与 Linux glibc 必须分别实测，macOS 未实跑；必需门禁缺失停止集成。
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> v0.6 已发布 **gb18030**。v0.7 把 **`--backup`** 从 §10 升格为本版定稿：仅 `convert` / `newline` 对真实路径写回前，把已读原字节复制为同目录 `<文件名>.bak`（已存在则覆盖）。`changed=false` 不写 `.bak`。`--dry-run` 不写盘也不写 `.bak`。stdin `-` 过滤器不写 `.bak`；对 `-` 传 `--backup` → 2。`inspect` / `find` 传 `--backup` → 2。缺省不加 `--backup`，与 v0.6 兼容。utf-16 写回仍不写 BOM。不做 latin-1 / shift-jis、`find --not` 其它编码。不改 headx。v0.7.1 是补丁：不新增 flag、不升 minor、不改依赖或 workflow，不扩展 `--backup` 契约。`convert` / `newline` 写回仍先写同目录 `<目标>.encx.tmp` 再替换。POSIX 上 `rename` 失败后保留原目标、删除本次临时文件并返回失败，不得先删除目标再重试。Windows `MoveFileExW`（`MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH`）保持原语义。读/写文件是 I/O。v0.7.2 是补丁：不新增 flag、不升 minor、不改依赖或 workflow。目录遍历不得使用会把 `EACCES` 清成空目录的 `skip_permission_denied`。顶层目录无法列出，或顶层显式文件打开被拒绝，为 `permission_denied` / **5**，不能成功返回空 `files`。深层目录无法列出，或目录遍历得到的文件打开被拒绝，必须可见且为部分失败 / **1**，已列出的可读兄弟继续处理。打开成功后的读取失败仍是 `io_error` / **1**。不因该分类改变转码结果、`--exclude` 或遍历顺序。保留 v0.7.1 替换失败不删目标与 `--backup` 语义。v0.7.3 是补丁：不新增 flag、不升 minor、不改依赖或 workflow。POSIX 上非普通文件在打开前判定，io_error/1，不阻塞：`stat`（跟随链接）成功且既非普通文件也非目录时，inspect / find / convert / newline 直接返回，不调用 `open`。`stat` 失败仍走原打开路径，权限、找不到与读取中途失败的分类不变。目录内直接出现的 FIFO 仍跳过。Windows 读取分支不变。v0.8 把 **`find --not` 其它编码**从 §10 升格为本版定稿：`--not` 接受 §2.2 白名单全部 canonical 名及既有别名，按 inspect 判定出的 canonical 编码做严格比较，列出不等于给定值的文件。严格区分 `utf-8` 与 `utf-8-bom`，也严格区分 `gbk` 与 `gb18030`。纯 GBK 字节仍判 `gbk`，所以 `--not gb18030` 会列出它。纯 ASCII 按现有判定结果（`utf-8`）参与比较。白名单外的名称仍 → **2**。缺省仍是 `utf-8`。不新增 flag，不扩编码白名单，不做 latin-1 / shift-jis。`--exclude`、遍历顺序、v0.7.2 权限分类、v0.7.3 FIFO 不阻塞全部不变。JSON 形状不变，只是 envelope `version` 升为 `0.8.0`。
> CMake 根与 `scripts/smoke.ps1` / `.github/workflows/release-cpp.yml` 已覆盖 encx（§9.2）。vcpkg 已有 libiconv，本版不新加依赖。v0.9 补齐 `completion` 与 `man`：静态脚本和 roff，不读业务文件，不改编码白名单、转换、换行和写回，不安装 profile。数据命令 JSON 形状不变，只是 envelope `version` 升为 `0.9.0`。v0.9.1 是补丁：只修 pwsh 路径补全的引用边界。每个路径候选都作为单个字面参数插入：单引号包裹，内部单引号双写；显示文本与插入文本分开。已有引号前缀先剥掉再匹配，目录分隔符沿用用户已经输入的 `/` 或 `\`，不能再包一层把路径改掉，也不把文件名当表达式执行。不改编码白名单、转换、换行和写回，不重做 bash/zsh 补全与 man 正文，不安装 profile。
> **v0.10 只做显式遗留编码转换**：`convert --from/--to` 增加 ISO-8859-1 与 Shift_JIS。不是自动检测扩展，不是完整 iconv。检测顺序与 `auto` 结果不变。`inspect --expect-encoding`、`find --not`、`newline --from` 仍不接受新名称。CP932、Windows-1252 不是别名。不开放任意 iconv 名、`//IGNORE`、`//TRANSLIT`。先完成整个文件的解码与编码，再进入既有 backup / atomic_write。非法或不可表示字符仍是 `decode_error` / **3**，不静默丢字节、不替换成问号。JSON 复用 `encoding_from` / `encoding_to`。不传新名称时，除 envelope `version` 升为 `0.10.0` 外与 v0.9.1 兼容。

> **v0.11.1 关闭失败兼容补丁**：先在 6ca2d903914dc4dd39105180fa06efb4b52ffe2c 的 Linux 普通用户原生产物复现：RLIMIT_FSIZE=1 时小缓冲关闭刷新失败，原件被截断内容替换且返回成功。红回归提交 429d409。修复仅在 atomic_write 替换前显式 close 并检查状态；失败返回既有 io_error/1、保留目标并清本次临时文件，write_backup 共用修复。成功转换、编码白名单/映射、默认语义与 JSON 形状不变，版本为 0.11.1。同包修复 Zsh emulate 关闭 extendedglob 后 _files 报诊断的问题，仅局部恢复标准补全选项，编码枚举/路径语义不变。新增真实 OS 限额回归与可重复专项验收器；原始失败及最终双平台证据见本批记录。历史 encx-v0.11.0（6754f1c40526f2c4d542aee72dcb0d9a89d1e755）保持不动。
> **v0.11.2 文件保全补丁**：修复 F01 固定临时文件名碰撞。新临时文件同目录独占创建，现存文件与链接不会作为临时文件打开。完整写入、刷新、关闭成功后才替换；写入、刷新、关闭与替换失败均保留原目标。并发写入分别使用独占临时文件，最后成功替换的完整结果生效，不承诺更新互斥或合并。目标符号链接仍按既有语义替换链接本身，不改链接所指文件。POSIX 的 0700 私有目录隔离其它 UID 对 payload 的访问；同 UID 的恶意进程可调试/改写本进程和私有命名空间，不作为隔离边界。普通并发 encx 属于支持范围，各自独占目录且不互删。若攻击者可任意改写父目录，可能阻止目录清理；rmdir 只移除空目录，不递归删除。不是跨进程事务锁或沙箱。POSIX 替换保留既有普通目标的权限位，新建文件按 0666 与现有 umask 创建，不读取或修改全局 umask；不承诺保留所有者、ACL、时间戳。CMake 为唯一版本事实源，缺失 ENCX_VERSION 时编译失败。CLI、JSON 与退出码保持兼容。`write_backup` 同路修复。
### 2.0 版本分期

| 阶段 | 子命令 / 能力 | 说明 |
|------|--------------|------|
| v0.1（已发布） | `inspect` `convert` `newline`；白名单五编码；`--dry-run`；目录递归；双轨输出 | 最小可用集 |
| v0.1.1（已发布补丁） | `utf-16le`/`utf-16be` 写回无 BOM（BOM 仅作 detect 信号）；`convert`/`newline` 遇 `-` 在写盘前退出 2 | 不扩命令面；对齐已有标签 `encx-v0.1.1`（本版不覆盖） |
| v0.2（已发布） | `find [--not utf-8]`：只读列出编码不是无 BOM `utf-8` 的文件；默认递归目录 | 已发布 `encx-v0.2.0`（本版不覆盖） |
| v0.3（已发布） | `inspect --control-characters`：报告 C0/C1/DEL 控制字符（不含 TAB/LF/CR） | 已发布 `encx-v0.3.0`（本版不覆盖） |
| v0.4（已发布） | 可重复 `--exclude <glob>`：inspect / find / convert / newline 递归时，相对顶层路径匹配则跳过 | 已发布 `encx-v0.4.0`（本版不覆盖） |
| v0.5（已发布） | 单独 `-` = stdin：inspect / find 整份当一个文件（path `-`）；convert / newline 转换体写 stdout、不写盘；`--dry-run` 只报告不吐转换体；与真实路径混用 → 2 | 已发布 `encx-v0.5.0`（本版不覆盖） |
| v0.6（已发布） | 白名单加入 `gb18030`：inspect 检测、convert `--from`/`--to` 经 libiconv `GB18030`；检测在合法 GBK 之后才报四字节 GB18030 | 已发布 `encx-v0.6.0`（本版不覆盖） |
| v0.7（已发布） | `--backup`：仅 convert / newline 对真实路径写回前留同目录 `<文件名>.bak` | 已发布 `encx-v0.7.0`（本版不覆盖） |
| v0.7.1（已发布） | 无新 flag、不升 minor | POSIX `rename` 失败时保留原目标，清理本次 `<目标>.encx.tmp` 并返回失败；Windows `MoveFileExW` 路径保持原语义。已发布 `encx-v0.7.1`（本版不覆盖） |
| v0.7.2（已发布） | 无新 flag、不升 minor | 顶层无法列出的目录与顶层显式文件的打开拒绝为 `permission_denied` / **5**；深层目录与目录内文件的打开拒绝可见且为部分失败 / **1**；打开成功后的读取失败仍为 `io_error` / **1**。已发布 `encx-v0.7.2`（本版不覆盖） |
| v0.7.3（已发布） | 无新 flag、不升 minor | POSIX 上非普通文件在打开前判定，io_error/1，不阻塞。`stat` 失败仍走原打开路径。目录内直接 FIFO 仍跳过。已发布 `encx-v0.7.3`（本版不覆盖） |
| v0.8（已发布） | `find --not <encoding>` | `--not` 接受白名单全部 canonical 名及既有别名，按 inspect 的 canonical 严格比较。缺省仍 `utf-8`。不新增 flag，不扩白名单。已发布 `encx-v0.8.0`（本版不覆盖） |
| v0.9（已发布） | `completion bash\|zsh\|pwsh` · `man` | 静态补全脚本与 roff。不改编码白名单、转换、换行、写回。不安装 profile。已发布 `encx-v0.9.0`（本版不覆盖） |
| v0.9.1（已发布） | 无新子命令 | pwsh 路径补全把每个路径候选作为单个字面参数插入。已发布 `encx-v0.9.1`（本版不覆盖） |
| v0.10.0（已交付） | `convert --from/--to` 的 `iso-8859-1`、`shift-jis` | 显式解码/编码，检测白名单不变 |
| v0.11.0（已交付） | `convert --from/--to` 的 `cp932`、`windows-1252` | 完整显式双向转换，覆盖文件/stdin、别名、严格往返、未分配字节、输出与写回安全、帮助与测试；不扩检测 |

| **v0.11.1（本版兼容补丁）** | 临时文件关闭失败安全 | 显式检查关闭刷新，失败保留原目标并清本次临时文件；backup 共用同一路径，无新命令/编码/依赖 |

v0.11.1 兼容：JSON 形状、退出码、颜色和保留 flag 不变，envelope version 为 `0.11.1`。不传新编码名时结果与 v0.10.0 一致。保留 Shift_JIS / ISO-8859-1 / GBK / GB18030、检测与无新选项输出回归。本补丁关闭失败按上文纠正，其余成功路径保持兼容。新版本验收要求 Windows GNU libiconv 1.18 与 Linux 普通用户 glibc 在 Debug / Release 四个组合上各执行全量 CTest 和 encx smoke；隔离克隆必须生成忽略的 samples。必需门禁缺失或失败时停止集成；后端映射实测不代表全量门禁已通过。Release 可执行文件须实跑 version/help/新增示例并逐步核对退出码，不以 smoke 替代断言。

v0.7 兼容：不加 `--backup` 时，inspect/find/convert/newline 的 JSON 形状、退出码与人类轨（除 envelope `version` 升为 `0.7.0`）与 v0.6 一致。JSON **不**新增 `backup` 键；人类轨也不打印 `.bak` 路径。纯 GBK 字节（如 `D6 D0`）仍报 `gbk`。`find --not` 仍仅 utf-8（`--not gbk` / `--not gb18030` / `--not utf-8-bom` → 2）。保留 v0.1 / v0.1.1 / v0.2 / v0.3 / v0.4 / v0.5 / v0.6 测试。`utf-16le`/`utf-16be` 写回仍不写 BOM（含 stdout）。

v0.7.1 兼容：命令面、退出码与 JSON 形状与 v0.7.0 一致（除 envelope `version` 升为 `0.7.1`）。`--backup` 契约不变。写回替换失败仍是既有 `io_error`、退出码 **1**。以已有目录（含空目录）作为替换目标时必须失败，原目录保留，`.encx.tmp` 不残留。保留 v0.1 / v0.1.1 / v0.2 / v0.3 / v0.4 / v0.5 / v0.6 / v0.7 测试。

v0.7.2 兼容：命令面与 JSON 形状与 v0.7.1 一致（除 envelope `version` 升为 `0.7.2`）。不新增 flag、不新增 `error.code`。可读文件的检测、转码、换行、`--exclude` 命中与遍历顺序不变。`--backup` 与替换失败不删目标的语义不变。原先被 `skip_permission_denied` 当成空目录成功返回的不可读顶层目录，现在退出码 **5**（`permission_denied`）。深层权限失败不再被吞掉：退出码 **1**（`partial_failure`），可读兄弟仍处理。顶层显式文件打开被拒绝从误记的 `io_error` / **1** 改为 `permission_denied` / **5**；读取中途失败仍是 `io_error` / **1**。保留 v0.7.1 测试。

v0.7.3 兼容：命令面与 JSON 形状与 v0.7.2 一致（除 envelope `version` 升为 `0.7.3`）。不新增 flag、不新增 `error.code`、不改退出码。非普通文件在打开前判定，io_error/1，不阻塞。`stat`（跟随链接）成功且既非普通文件也非目录时，inspect / find / convert / newline 直接返回该失败，不调用 `open`。`stat` 失败则保持原打开路径，权限、找不到与读取中途失败的分类不变。目录遍历中指向 FIFO 的符号链接走同一判定；目录内直接出现的 FIFO 仍跳过。Windows 读取分支不变。保留 v0.7.2 测试。

v0.8 兼容：不新增 flag、不新增 `error.code`、不改退出码、不扩编码白名单。JSON 形状与 v0.7.3 一致，只是 envelope `version` 升为 `0.8.0`。`find --not` 缺省仍是 `utf-8`；`--not utf-8`（含别名 `utf8` / `UTF-8`）的命中集合、人类轨与 JSON（除 `version`）与 v0.7.3 字节级一致，有命中时 `error.code` 仍为 `not_utf8`，消息仍为「发现 N 个非 utf-8 文件」。其它白名单名按同一比较列出不等于该 canonical 的文件。`--exclude`、遍历顺序、v0.7.2 权限分类、v0.7.3 非普通文件在打开前判定全部不变。保留 v0.7.3 测试。

v0.9 兼容：新增 `completion` 与 `man`，不改 inspect / find / convert / newline 的编码白名单、转换、换行和写回。不加这些子命令时，JSON 形状与 v0.8 一致，只是 envelope `version` 升为 `0.9.0`。工件命令成功时 stdout 只有静态脚本或 roff（LF、无 BOM），不产生 JSON envelope。`-q` / `-v` / `--no-color` 不改变工件字节。`--json` 与数据命令专属选项在工件命令上退出码 **2**，stdout 为空，诊断在 stderr。错误按已经解析到的子命令路由：`encx inspect man` 与路径 `completion` 仍是数据命令。保留 v0.8 测试。

v0.9.1 兼容：不新增 flag、不新增子命令、不新增退出码、不改 JSON 形状，只是 envelope `version` 升为 `0.9.1`。编码白名单、转换、换行和写回与 v0.9.0 相同。bash / zsh 补全脚本与 man 正文不改；man 的 `.TH` 版本随 `--version` 变为 `0.9.1`。pwsh 只改路径候选的引用：一律单引号字面插入。不安装 profile。保留 v0.9.0 测试。

v0.10.0 兼容：不新增子命令、不新增 flag、不新增退出码、不新增 JSON 键。不传 `iso-8859-1` / `shift-jis` 及其别名时，inspect / find / convert / newline 的结果与 v0.9.1 相同，只是 envelope `version` 为 `0.10.0`。检测顺序、`auto`、`find --not`、`newline --from`、`--expect-encoding` 都不认识新名称。`convert` 的 `--from` / `--to` 才接受它们。帮助、man 与三套补全按命令区分枚举。保留 v0.9.1 测试；原先「`convert --to latin-1` 退出 2」改为正向用例，其它命令拒绝该名称的用例保留。
