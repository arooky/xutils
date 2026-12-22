# exitx — 退出码解释器

> 状态：v0.5.0 退出状态与信号 · 技术栈：Go · 版本目标：0.5.0

[日常用法与示例](../user/tools/exitx.md) · [源码版本核对](../workflow/version-index.md)

> 遵循 [docs/conventions.md](../conventions.md) 全局契约

<details>
<summary>早期方案和版本沿革</summary>

> 分期依据：v0.3 已发布（`last` 读 `LASTEXITCODE`）。v0.4 只做动词 **`exitx run -- <argv>`**：不经 shell spawn 该命令，取其退出码，再用现有解释表输出（与对显式数字调用同一数据模型；JSON `command=run`，含 `argv` 与 `code`）。exitx 自身退出码仍按解释规则：解释成功恒 **0**，子进程码只出现在 `result`（不透传；对齐 runx「真实码在 result」）。缺 `--` 或 argv 空 → **2**。找不到可执行文件 → **4**。可与 `--domain` 组合。不做 sqlite 域、HRESULT 百科、errno 全家桶。不要做成 runx（不计耗时、不计字节、不 `--out`/`--tee`）或 retryx。子进程是 I/O。不改 runx。v0.4.1 不新增 flag、不升 minor：把已进 master 的状态码边界、`last` 与 `run` 回归收成补丁。当时未定义的 Unix 信号终止自 v0.5.0 起见 §2.1.4。
> exitx 是 Go 项目（`xutils-go/`）的第七个工具，与 waitx / retryx / sizex / portcheck / dnsx / emptyx 同线。落地路径：`cmd/exitx` + `internal/exitx/{cli,core,output}`（避开 sizex 已占用的 `internal/{cli,core,output}`）。`release-go.yml` 的 `exitx-v*` 已覆盖。

</details>

## v0.5.0 识别 Unix 子进程的终止信号

`run` 读取子进程的实际等待状态。正常退出仍查原表，Unix 信号终止走独立的 `signal` 结果，详见 §2.1.4。[输出 Schema](../schemas/exitx-output.schema.json) 分别约束直接查询、`last`、`run` 的数字结果、信号结果与错误。未新增选项。

## v0.4.3 日常使用

根帮助首例为 `exitx 127`。查询数值 127 的可能含义。解释成功时 exitx 返回 0，具体原因要结合产生该值的程序。未知选项、缺值和无效选项值在标准错误中用中文说明。保留原有机器错误消息、默认结果、退出码和参数语义。

## v0.4.2 输出失败契约修复

人读/quiet 与 JSON 结果在 stdout 写入失败时诊断到 stderr 并返回 1。已写出的部分字节无法撤回，不在损坏的 stdout 上追加错误 envelope。帮助、版本、业务结果与成功路径的诊断输出均检查首个写入错误；短写且未返回 error 按 io.ErrShortWrite 处理，失败后不再向同一底层流写入。退出码优先级：已有业务非零码保持；仅原成功（0）转换为 I/O 失败（1）。正常数据内容与 JSON 字段保持不变。子进程 stdout/stderr 仍传给调用方原始 stderr，结果流跟踪不包装或接管子流。回归通过真实 CLI 注入立即失败与部分写入后失败的 writer，保留旧红新绿证据；不新增 flag 或依赖。 Unix 原生 fd1/fd2 的真实无读端管道可能在错误返回给 CLI 前由 Go 默认 SIGPIPE 终止；本次 Linux 实测为信号 13（父进程 returncode=-13，shell 常呈现 141），不把该平台信号终止冒写成显式返回 1。上述退出码优先级适用于能够返回到 CLI 的 I/O 错误。

## 1. 一句话定位

exitx 解释**一个**退出码/状态码：常见 POSIX/shell 与一小撮常见 Windows NTSTATUS/Win32；**不是 winerror.h 百科全书**。码可以是用户给出的十进制/`0x` 字面量，或由动词 `last` 从环境变量 `LASTEXITCODE` 读取，或 v0.4 起由动词 `run --` 从不经 shell 的子进程退出码取得。v0.2 起可用 `--domain` 只列出指定域。

核心边界（防止功能膨胀）：

- 核心仍是「把这一串数字翻译成已知含义」。`run` 只为取码而 spawn，不是 runner。
- v0.1 只收录**常见** POSIX/shell 码与一小撮 Win32 / NTSTATUS；未收录仍算成功解释（给出进制换算，`matches` 可为空）。本版不扩表。
- `last` **只读**进程环境变量 `LASTEXITCODE`（十进制整数）。不读父 shell 的 `$LASTEXITCODE` / `%errorlevel%`，不 Attach 父进程，不读 PowerShell 内部状态。环境是 I/O。
- `run` **不经 shell** 启动 `--` 后指定的程序，解释退出码或报告实际终止信号。不计耗时、不计字节、不 `--out`/`--tee`、不重试。子进程是 I/O。
- 不做 sqlite 域。不改 runx。
- 查表是纯函数。`last` 的环境读取与 `run` 的 spawn 是 I/O，取得码之后的查表与显式数字调用相同。

### 1.1 与 retryx / waitx / timex / runx 的分界

| | exitx | retryx | waitx / timex | runx |
|--|-------|--------|----------------|------|
| 动作 | 解释一个码（可先 `run --` 取码） | 按退出码重试命令 | 等待 / 计时命令 | 跑命令并报告耗时/字节 |
| 输入 | 数字字面量，或 `last` 读 `LASTEXITCODE`，或 `run -- argv` | `-- command` | `-- command` 或条件 | `-- command` |
| 退出码 0 | **成功解释**（与被解释的码是否为 0 无关） | 被包命令最终成功 | 条件成立 / 计时完成 | 被包命令成功 |
| 不做什么 | 不透传子进程码；不计耗时/字节；无 `--out`/`--tee` | 不解释码的含义 | 不解释码的含义 | 不解释码的含义 |

脚本里「这个 127 / `0xC0000005` 是什么意思」用 `exitx 127`；「刚才那条命令的码是什么意思」先把码写入 `LASTEXITCODE` 再 `exitx last`；「跑这条命令并解释它的码」用 `exitx run -- …`；「失败了再跑」用 retryx；「去跑命令并报告耗时/字节」用 runx。`run` 不得长成 runx / retryx。不改 runx。

### 1.2 对标与取舍

| 工具 | 核心能力 | exitx 采纳 | exitx 不采纳 |
|------|----------|-------------|---------------|
| bash 惯例 / `sysexits.h` 常识 | 0/1/2/126/127/128+n | 常见 POSIX/shell 表 + 信号合成 | 全量 `sysexits.h`、errno 全家桶 |
| Win32 `net helpmsg` / `FormatMessage` | 把码变成一句话 | 一小撮最常见 Win32（含 cmd 9009） | 调用系统 `net helpmsg`、整份 winerror.h |
| NTSTATUS 头文件 | `0xC0000005` 等 | 一小撮崩溃/拒绝访问常见码 | 全量 ntstatus.h、HRESULT 百科 |
| PowerShell `$LASTEXITCODE` / cmd `errorlevel` | 父 shell 记住上一次外部命令退出码 | 只读同名**环境变量** `LASTEXITCODE` | Attach 父进程、读 PS 内部状态、猜 `%errorlevel%` |
| runx / retryx | spawn `--` 后命令 | 不经 shell 的 LookPath + `exec.Command`；缺 `--` → 2；找不到 → 4 | 耗时、字节数、`--out`/`--tee`、重试、透传/0-1 映射子进程码 |

入口形态（conventions §1.1）：默认核心动作仍是「解释这一个码」，故 **平坦** `exitx <code>`。`last` / `run` 是独立动词（「解释上一次退出码」/「跑命令再解释其退出码」），占用首个位置参数。`<code>` 是名词参数；`--domain` 是修饰。传递外部命令一律使用 `--` 分隔。

## 2. 命令面

```
exitx [选项] <code>
exitx [选项] last
exitx [选项] run -- <命令> [参数...]
```

调度：pflag 吃掉全局 flag 后，**第一个位置参数**精确匹配 `run`（大小写敏感）则走 run；精确匹配 `last` 则走 last；否则整段仍当 `<code>` 解析。

JSON `command` 字段：

| 动作 | `command` |
|------|-----------|
| 平坦解释 `<code>` | `"exitx"`（对齐 sizex / dnsx / emptyx 平坦式惯例） |
| last | `"last"` |
| run | `"run"` |

用法错误在尚未识别动词时为 `"exitx"`；`last` 的多余参数 / `no_last` 为 `"last"`；`run` 缺 `--` / argv 空 / `run` 与 `--` 之间还有位置参数 / `command_not_found` 为 `"run"`。

| 位置参数 | 约束 |
|----------|------|
| 单参数 `<code>` | 非空；UTF-8；十进制（可带符号）或 `0x`/`0X` 十六进制 |
| 动词 `last` | 无后续位置参数；码来自环境变量 `LASTEXITCODE`（§2.1.2） |
| 动词 `run --` | 必须有 `--`；`--` 后 argv 非空；`run` 与 `--` 之间不得再有位置参数（§2.1.3） |
| 缺省 / 多余 | 用法错误（退出码 **2**） |

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 解释一个码；十进制/`0x` 十六进制；有符号/无符号换算；POSIX/shell + 一小撮 Win32/NTSTATUS；JSON 机器轨；同时列出所有命中域 | 最小可用集；已实现、合入 master 并以 `exitx-v0.1.0` 打标签发布 |
| v0.2（已发布） | `--domain posix\|win32\|ntstatus\|errno`：可重复；缺省仍列出全部命中 | 已实现、合入 master 并以 `exitx-v0.2.0` 打标签发布。未知 domain → 退出码 3。不扩常见表、不收录 errno 条目 |
| v0.3（已发布） | 动词 `exitx last`：只读环境变量 `LASTEXITCODE`（十进制整数）；解释规则 / `--domain` / 人类轨 / JSON `result` 与显式数字调用相同（`command=last`） | 已实现、合入 master 并以 `exitx-v0.3.0` 打标签发布。未设置或非整数 → 退出码 3、`error.code=no_last` |
| v0.4（已发布） | 动词 `exitx run -- <argv>`：不经 shell spawn，取其退出码再走现有解释表（`command=run`，`result` 含 `argv` 与 `code`）；解释成功恒 0 | 已实现、合入 master 并以 `exitx-v0.4.0` 打标签发布（本补丁不覆盖）。缺 `--` / argv 空 → 2。LookPath 失败 → 4、`command_not_found`。可与 `--domain` 组合。不做 sqlite / HRESULT / errno 全家桶 |
| v0.4.1（历史补丁） | 无新 flag。锁定十进制与 `0x` 极值、未知码、`LASTEXITCODE` 与 `run --` 的既有行为 | 不扩命令面；envelope 与 `-V` 为 `0.4.1`；不覆盖 `exitx-v0.4.0`。当时未定义的 Unix 信号终止自 v0.5.0 起见 §2.1.4 |
| v0.5+（扩展，仅记录不实现） | sqlite 域、HRESULT 百科、errno 全家桶 | 见 §6 |

v0.2 兼容说明：不传 `--domain` 时，解析规则、稳定域序、人类轨值块+按域列出、`-q` 每行一个 name、JSON `result` 字段集合与 v0.1 相同。`--domain` 只过滤 `matches`，不改查表本身。

v0.3 兼容说明：不传 `last` 时，`<code>` 解析、`--domain`、人类轨与 JSON `result` 与 v0.2 相同（envelope `version` 升为 `0.3.0`，不新增 result 字段）。v0.2 把单独的字面量 `last` 当无法解析的码（退出 3、`invalid_input`）。v0.3 将其保留为动词。

v0.4 兼容说明：不传 `run` 时，`<code>` / `last` / `--domain`、人类轨与 JSON `result` 与 v0.3 相同（envelope `version` 升为 `0.4.0`；平坦/`last` 成功时仍无 `argv`/`code`）。v0.3 把单独的字面量 `run` 当无法解析的码（退出 3、`invalid_input`）。本版将其保留为动词。

v0.4.1 兼容：命令面与 v0.4.0 相同，不新增 flag。解释规则、退出码、`last` / `run` 语义与 v0.4.0 相同。envelope `version` 与 `-V` 为 `0.4.1`。v0.5.0 起按 §2.1.4 处理 Unix 信号终止，不把 -1 规定成状态码，不合成 128+signal。

后续扩展**不得**把 exitx 做成 runx / retryx 或 winerror.h 百科。

### 2.1 全局 flag（继承全局契约）

保留 flag 语义严格遵循 conventions §1.2，长 flag 一律 kebab-case，不改义。

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `ExplainReport`。`run` 时子进程 stdout 改走 stderr，stdout 只放 envelope |
| `-q, --quiet` | 只输出结果本身：stdout 每行一个 `name`（无匹配则为 `unknown`）；抑制 stderr 详细信息；**-q 与 -v 同现时 -q 优先**。`run` 时子进程自身 stdout/stderr 仍转到 stderr |
| `-v, --verbose` | 向 **stderr** 输出解析摘要（输入、位模式、匹配数）；`-vv` 追加每条匹配的 domain/name |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用 |
| `--domain <token>` | 只列出指定域（§2.1.1）；可与 `last` / `run` 组合 |
| `-h, --help` | 帮助，含 ≥2 条真实可运行示例（§2.4） |
| `-V, --version` | 版本，输出 `exitx 0.5.0` |

**不提供 `--dry-run`**：查表本身不改系统状态；`run` 的副作用由被跑命令负责（对齐 retryx / waitx）。`--dry-run` 无意义、不实现。

### 2.1.1 `--domain`（v0.2）

取值只能是小写 `posix`、`win32`、`ntstatus`、`errno`（与 JSON `matches[].domain` 相同）。**不是** `POSIX`、`Win32`、`NTSTATUS`、`Errno`。

- 可重复：`--domain posix --domain win32`
- 重复 token 去重（并集）：`--domain posix --domain posix` 等于只开 `posix`
- **缺省**（未出现 `--domain`）等于列出全部命中域，与 v0.1 兼容
- **不**把逗号当分隔：`--domain posix,win32` 是未知 token
- 未知 token（`foo`、`POSIX`、`sqlite`、`hresult`）、空白 token（`--domain ""`）→ `error.code="invalid_input"`，退出码 **3**
- `--domain` 缺值 → pflag 用法错误，退出码 **2**

`errno` 是合法过滤域，但本版**不收录 errno 表**（errno 全家桶仍是非目标）。`--domain errno` 在现有表下 `matches` 为 `[]`，仍退出 **0**。

过滤发生在查表之后：先按 §2.2 得到全部命中，再只保留选中域。`matches` 稳定序仍是 **posix → win32 → ntstatus**（与 flag 书写顺序无关；本版无 errno 命中）。`--domain posix` 把 Win32/NTSTATUS 滤掉后若 `matches` 为空，仍为 **0**。`--verbose` 的 `matches=` 计数与结果轨一致（已过滤）。

本版 **不** 在 result 中新增 `domains` 字段。

### 2.1.2 `last`（v0.3）

解释「上一次退出码」。子进程**看不到**父 shell 的 `$LASTEXITCODE` / `errorlevel`，因此本工具**只读环境变量** `LASTEXITCODE`。调用方必须自己写入，例如：

```bash
# POSIX
false
LASTEXITCODE=$? exitx last
```

```powershell
# PowerShell：必须写 $env:LASTEXITCODE，不是 $LASTEXITCODE
cmd /c exit 1
$env:LASTEXITCODE = "$LASTEXITCODE"
exitx last
```

规则（写死）：

- 名称恰好 `LASTEXITCODE`（大小写按操作系统环境块惯例；Go `os.LookupEnv`）。不读 `LastExitCode`、`ERRORLEVEL`、`?`。
- 用 `LookupEnv` 区分「未设置」与「空值」。未设置、空 / 仅空白、非十进制整数（含 `0x` 十六进制、`1.5`、`foo`）、超出 §2.2 十进制 32 位范围 → `error.code="no_last"`，退出码 **3**。`result` 为 `null`。
- 合法值：trim 后的有符号/无符号**十进制整数**，范围与显式 `<code>` 的十进制分支相同（非负 ≤ `uint32`；负值落入 `int32` 再按补码转 uint32）。**不**接受 `0x`/`0X` 十六进制（那不是十进制整数）。
- 解析成功后的查表、`--domain` 过滤、人类轨值块、`-q`、JSON `result` 字段与 `exitx <该十进制字面量>` **完全相同**。唯一差别：envelope `command` 为 `"last"`；`result.input` 为 trim 后的环境值。
- `last` 后面再跟位置参数 → 用法错误（退出码 **2**），`command` 为 `"last"`。
- 禁止 Attach 父进程、禁止读 PowerShell 运行时内部状态、禁止扫描控制台历史。环境是 I/O：测试必须 `Setenv` / `Unsetenv`，不得把「上一次退出码」当成纯函数。

`last` 可与 `--json` / `-q` / `-v` / `--domain` 组合：`exitx --json last`、`exitx --domain posix last`。

### 2.1.3 `run --`（v0.4）

本节描述调用约定和正常退出。Unix 信号终止时的结果见 §2.1.4。

解释「刚跑过的这条命令的退出码」。外部命令必须放在 `--` 之后（conventions §1.1）。**不经 shell**：`exec.LookPath(argv[0])` + `exec.Command(resolved, argv[1:]...)`。用户把 `cmd` / `sh` 写进 argv 才跑它们。

```bash
# Windows
exitx run -- cmd /c exit 1
```

```bash
# POSIX
exitx run -- false
# 或
exitx run -- sh -c "exit 1"
```

规则（写死）：

- `--` **强制**：原始 argv 中必须出现 `--`（判定用用户传入的原始参数，**不**用 `protectNegativeCodes` 为有符号十进制插入的 `--`）。缺 `--`、`--` 后 argv 空、`run` 与 `--` 之间还有位置参数 → `error.code="usage_error"`，退出码 **2**，`command` 为 `"run"`。`result` 为 `null`。
- LookPath 失败 → `error.code="command_not_found"`，退出码 **4**，`command` 为 `"run"`。`result` 为 `null`。
- LookPath 成功但进程未能启动 → `error.code="spawn_failed"`，退出码 **1**，`command` 为 `"run"`。`result` 为 `null`。
- 子进程正常结束（含退出码非 0）后：把该退出码按 **int → uint32 位模式**（负 Windows 码按补码，与显式有符号十进制相同）交给现有 `Lookup`。exitx **自身退出码恒为 0**。子进程码只出现在 `result.code`，**不透传**（若与「检查类」冲突：契约写死解释成功恒 0）。
- `result.code` 是 Go `ExitCode()` 的原值，`result.input` 是它的十进制原文（`strconv.Itoa`）。64 位 Windows 上这个 int 是 `GetExitCodeProcess` 所得 uint32 的零扩展（`0xC0000005` → `3221225477`），不是先压成 int32 的 `-1073741819`。`value.unsigned` 与 `value.signed` 仍是低 32 位的两种视图，位模式必须一致。Unix 退出码只有 8 位，不能用子进程表达 32 位 NTSTATUS。
- JSON：`command` 为 `"run"`。`result` 与 `exitx <该十进制字面量>` 同一数据模型，并增加：
  - `argv`：`--` 后原始 token（未 LookPath 解析前的用户写法）
  - `code`：子进程退出码（Go `ExitCode()`，含 0；非 omitempty）
  - `input`：该码的十进制字面量（`strconv.Itoa`，与 `exitx <该字面量>` / `last` 同位）
- `--domain` 过滤、人类轨值块、`-q` 每行一个 name 与显式数字调用相同。人类轨在值块前多两行同源字段：`命令：`（argv 空格拼接）与 `退出码：`（十进制 `code`）。`-q` 仍只输出 name，不含命令行。
- 子进程 stdin 继承 exitx；stdout 与 stderr **都转到 exitx 的 stderr**，保证 stdout 只放解释结果 / JSON envelope。不计耗时、不计字节、不捕获落盘。
- cwd 与环境变量继承 exitx 自身。无超时控制、不杀进程树、不注入额外环境变量。
- 子进程是 I/O：命令级测试必须真实 spawn（或注入 `Runner` 测 LookPath 失败）；不得把 spawn 当成纯函数。`ExplainRun`（argv + 已取得的码 → report）是纯函数并单测。

`run` 可与 `--json` / `-q` / `-v` / `--domain` 组合：`exitx --json run -- cmd /c exit 1`、`exitx --domain posix run -- cmd /c exit 1`。

### 2.1.4 Unix 信号终止

[Go ProcessState.ExitCode](https://pkg.go.dev/os#ProcessState.ExitCode) 在信号终止时返回 `-1`。`RealRunner` 在转换为数字前先检查 `syscall.WaitStatus.Signaled()`。只有它为真才从 `Signal()` 读取编号，用 [unix.SignalName](https://pkg.go.dev/golang.org/x/sys/unix#SignalName) 查当前平台的名称。名称表未收录时显示 `signal_<编号>`。这一路径与说明数字约定的 `128+n` 表互相独立。

下例在 Unix 的独立子进程中向自身发送 SIGTERM，exitx 返回 0。

```sh
exitx --json run -- sh -c 'kill -TERM "$$"'
```

```json
{
  "tool": "exitx",
  "version": "0.5.0",
  "command": "run",
  "ok": true,
  "result": {
    "argv": ["sh", "-c", "kill -TERM \"$$\""],
    "signal": {"number": 15, "name": "SIGTERM"},
    "matches": []
  },
  "error": null
}
```

- 文本显示命令、信号名和编号，`-q` 只显示名称，`-v` 的摘要列出名称和编号。
- 信号结果没有 `code`、`input` 和 `value`。`--domain` 校验仍生效，但只过滤数值查表的命中项。
- 正常 `exit 143` 仍输出 `code: 143`，即使数字约定表给出 SIGTERM，也不会出现 `signal` 字段。若父 shell 代为执行并转换了退出码，只能观察该 shell 本身的状态。Windows 按退出码处理，保留 `0xFFFFFFFF` 等高位值。

### 2.2 解析与匹配规则

输入解析（失败 → 退出码 **3**，`error.code=invalid_input`，**不**当用法错误；`last` 路径见 §2.1.2，失败码为 `no_last`；`run` 在 spawn 成功后不再走字面量解析，见 §2.1.3）：

- 先 `TrimSpace`。空 / 仅空白由 CLI 在「缺参数」之后拦截：若位置参数存在但 trim 后为空 → **3**。
- `0x` / `0X` 前缀：其余部分按十六进制解析，必须落入 **uint32**（含 `0`）。单独 `0x`、非法数字、超出 32 位 → **3**。仅适用于显式 `<code>`，**不**适用于 `LASTEXITCODE`，**不**适用于 `run` 的 `code`（`code` 已是整数）。
- 否则按十进制解析（允许前导 `+`/`-`）：非负值必须 ≤ `uint32` 最大值；负值必须落入 **int32**，再按补码转为 uint32 位模式（因此 `-1073741819` 与 `0xC0000005` 同位）。
- 不把无 `0x` 的 `C0000005` 当十六进制（无法解析 → **3**）。
- 不把前导零十进制当八进制：`0127` = 127。

匹配（写死；可同时命中多个域，稳定序 **posix → win32 → ntstatus**）：

- **posix**：仅当位模式 ≤ 255。命中常见表则给出名字；`129–159`（`128+n`，n=1..31）未在表中时合成为 `SIG*`（信号名未知则 `signal_<n>`）。`128` 本身按 bash「无效的 exit 参数」收录，**不**合成 signal 0。
- **win32**：仅命中 v0.1 小表（含 cmd.exe 惯例 **9009**，注明不是 winerror.h 官方码）。
- **ntstatus**：仅命中 v0.1 小表（如 `0xC0000005`）。
- **errno**：本版无条目。
- 所选域都未命中：**仍退出 0**，`matches` 为 `[]`，人类轨写明未收录。这不是失败，也**不**占用退出码 1。

v0.1 常见表（实现与测试锁死；本版不扩表）：

POSIX/shell：`0` success、`1` general_error、`2` misuse_of_shell_builtin、`126` command_not_executable、`127` command_not_found、`128` invalid_exit_argument、`124` timeout、`130` SIGINT、`137` SIGKILL、`139` SIGSEGV、`143` SIGTERM、`255` out_of_range。

Win32：`0` ERROR_SUCCESS、`1` ERROR_INVALID_FUNCTION、`2` ERROR_FILE_NOT_FOUND、`3` ERROR_PATH_NOT_FOUND、`5` ERROR_ACCESS_DENIED、`6` ERROR_INVALID_HANDLE、`32` ERROR_SHARING_VIOLATION、`87` ERROR_INVALID_PARAMETER、`183` ERROR_ALREADY_EXISTS、`267` ERROR_DIRECTORY、`1223` ERROR_CANCELLED、`9009` CMD_COMMAND_NOT_FOUND。

NTSTATUS：`0x00000000` STATUS_SUCCESS、`0xC0000001` STATUS_UNSUCCESSFUL、`0xC0000005` STATUS_ACCESS_VIOLATION、`0xC0000008` STATUS_INVALID_HANDLE、`0xC0000017` STATUS_NO_MEMORY、`0xC0000022` STATUS_ACCESS_DENIED、`0xC0000034` STATUS_OBJECT_NAME_NOT_FOUND、`0xC000013A` STATUS_CONTROL_C_EXIT、`0xC0000135` STATUS_DLL_NOT_FOUND、`0xC0000142` STATUS_DLL_INIT_FAILED、`0xC0000409` STATUS_STACK_BUFFER_OVERRUN、`0x80000003` STATUS_BREAKPOINT、`0x80000004` STATUS_SINGLE_STEP。

### 2.3 stdin 批处理

v0.4 **不支持** `-` 从 stdin 逐行读入。参数 `-` 按字面码处理（无法解析 → 退出码 3）。`run` 的子进程继承 exitx 的 stdin。见 §6。

### 2.4 示例即契约（`--help` 内嵌，每条都有对应测试）

以下示例真实可运行，不依赖 samples 夹具。契约是命令行、输出结构与退出码。`last` 两条须在测试里显式 `Setenv` / `Unsetenv`（环境是 I/O）。`run` 两条须真实 spawn（子进程是 I/O）；Windows 用 `cmd /c exit 1`，POSIX 测试用 `sh -c "exit 1"` / `false` 等价覆盖。

示例 1 — 解释 shell「命令未找到」：

```bash
exitx 127
# → stdout: 值块 + POSIX/shell command_not_found
# → 退出码: 0
```

示例 2 — JSON 机器轨解释 NTSTATUS 访问违例：

```bash
exitx --json 0xC0000005
# → stdout: 单个 JSON envelope，ok=true，result.matches 含 ntstatus STATUS_ACCESS_VIOLATION
# → 退出码: 0
```

示例 3 — 只看 POSIX/shell 域（码 `1` 缺省会同时命中 Win32）：

```bash
exitx --domain posix 1
# → stdout: 值块 + POSIX/shell general_error（不含 Win32）
# → 退出码: 0
```

示例 4 — 解释环境变量 `LASTEXITCODE`（须先写入环境，不是父 shell 变量）：

```bash
LASTEXITCODE=1 exitx last
# → stdout: 值块 + POSIX/shell general_error + Win32 ERROR_INVALID_FUNCTION（与 exitx 1 相同）
# → JSON command: last；result.input: "1"
# → 退出码: 0
```

示例 5 — 未设置 `LASTEXITCODE`：

```bash
exitx last
# → 未设置或非整数：error.code=no_last
# → 退出码: 3
```

示例 6 — 跑命令并解释其退出码（Windows；POSIX 用 `false` 或 `sh -c "exit 1"`）：

```bash
exitx run -- cmd /c exit 1
# → stdout: 命令行 + 退出码 1 + 值块（与 exitx 1 相同）
# → 退出码: 0（解释成功；不透传 1）
```

示例 7 — JSON 机器轨 run：

```bash
exitx --json run -- cmd /c exit 1
# → stdout: 单个 JSON envelope，ok=true，command=run，result.code=1，result.argv 含 cmd /c exit 1
# → 退出码: 0
```

被解释的码是 127 / `0xC0000005` / 1 **不影响** exitx 自身退出码：成功解释一律为 **0**。未知 `--domain`、逗号写法、大小写变体、`LASTEXITCODE=0xC0000005`、缺 `--`、找不到可执行文件等分类用例用单测覆盖，不写入 `--help`。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。**禁止**用 0/1/2 表达「被解释的码是成功/失败/用法」。

**解释语义（写死）**：exitx 是查表翻译工具，不是检查器。

- **成功解析并给出解释（含 matches 为空，含 `--domain` 滤空，含 `run` 子进程非 0）→ 0**。`ok=true`。
- **不**用 1 表示「未收录」或「被解释的码非 0」。子进程码只出现在 `result`。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 输入解析成功并完成解释（无论是否命中常见表）；`last` 读到合法十进制整数并完成解释；`run` spawn 成功并完成解释（无论子进程码是否为 0） |
| 1 | 一般性失败 / 结果为否 | `run` 时 LookPath 成功但进程未能启动（`spawn_failed`）。**不用 1 表示子进程非 0 或未收录** |
| 2 | 用法错误 | 未知 flag、缺参数、多余参数、`--domain` 缺值、`last` 后还有位置参数、`run` 缺 `--` / argv 空 / `run` 与 `--` 之间还有位置参数 |
| 3 | 输入无效 | 不是十进制 / `0x` 十六进制，或超出 32 位范围；未知 `--domain`；`last` 时 `LASTEXITCODE` 未设置或非十进制整数 |
| 4 | 资源不存在 | `run` 时 `LookPath` 找不到可执行文件（`command_not_found`）。缺环境变量仍走 3 / `no_last`，不走 4 |
| 5 | 权限不足 | v0.4 **不占用**（启动权限问题归入 1 / `spawn_failed`） |
| 10–63 | 工具自定义 | 暂无占用 |
| 124 | 超时 | 预留（v0.4 无超时控制，不会出现） |

v0.4 实际可能出现的退出码：**0、1、2、3、4**。退出码 5 / 124 预留不出现。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。平坦解释：`command` 为 `"exitx"`。`last`：`command` 为 `"last"`。`run`：`command` 为 `"run"`。

成功（`exitx --json 0xC0000005`）：

```json
{
  "tool": "exitx",
  "version": "0.5.0",
  "command": "exitx",
  "ok": true,
  "result": {
    "input": "0xC0000005",
    "value": {
      "unsigned": 3221225477,
      "signed": -1073741819,
      "hex": "0xC0000005"
    },
    "matches": [
      {
        "domain": "ntstatus",
        "name": "STATUS_ACCESS_VIOLATION",
        "meaning": "进程试图读写无效内存。"
      }
    ]
  },
  "error": null
}
```

成功（`LASTEXITCODE=1 exitx --json last`）：与 `exitx --json 1` 的 `result` 相同，但 `"command": "last"`，`"input": "1"`。

成功（`exitx --json run -- cmd /c exit 1`）：与 `exitx --json 1` 的 `value` / `matches` 相同，但 `"command": "run"`，并含 `argv` 与 `code`：

```json
{
  "tool": "exitx",
  "version": "0.5.0",
  "command": "run",
  "ok": true,
  "result": {
    "input": "1",
    "argv": ["cmd", "/c", "exit", "1"],
    "code": 1,
    "value": {
      "unsigned": 1,
      "signed": 1,
      "hex": "0x1"
    },
    "matches": [
      {
        "domain": "posix",
        "name": "general_error",
        "meaning": "一般性错误（结果为否）。"
      },
      {
        "domain": "win32",
        "name": "ERROR_INVALID_FUNCTION",
        "meaning": "不正确的函数。"
      }
    ]
  },
  "error": null
}
```

无法解析（`exitx --json not-a-code`）：

```json
{
  "tool": "exitx",
  "version": "0.5.0",
  "command": "exitx",
  "ok": false,
  "result": null,
  "error": {
    "code": "invalid_input",
    "message": "not-a-code: 无法解析为十进制或 0x 十六进制状态码"
  }
}
```

`last` 未设置（`exitx --json last` 且环境无 `LASTEXITCODE`）：`ok=false`，`command` 为 `"last"`，`result` 为 `null`，`error.code` 为 `no_last`。

`run` 找不到命令（`exitx --json run -- nosuch-exitx-cmd-xyz`）：`ok=false`，`command` 为 `"run"`，`result` 为 `null`，`error.code` 为 `command_not_found`。

未知 domain（`exitx --json --domain sqlite 1`）：`ok=false`，`result` 为 `null`，`error.code` 为 `invalid_input`。

用法错误：`result` 为 `null`，`error.code` 为 `usage_error`。

### 4.2 result schema

人类轨与 `--json` 同源，均渲染同一 `ExplainReport`。信号终止时只有 `argv`、`signal`、`matches` 三项，其他成功结果均有 `input`、`value`、`matches`。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `input` | string | 非空 | trim 后的用户字面量；`last` 时为 trim 后的 `LASTEXITCODE` 值；`run` 时为子进程退出码的十进制字面量 |
| `argv` | string[] | 可省略 | 仅 `run`：`--` 后原始 token |
| `code` | number | 可省略 | 仅 `run` 正常结束时提供子进程退出码（含 0） |
| `signal.number` | number | 可省略 | 仅 `run` 信号终止时提供真实编号 |
| `signal.name` | string | 可省略 | 仅 `run` 信号终止时提供平台名称或 `signal_<编号>` |
| `value.unsigned` | number | 非空 | uint32 位模式 |
| `value.signed` | number | 非空 | 同一位模式的 int32 |
| `value.hex` | string | 非空 | `0x` + 大写十六进制（无多余前导零，至少一位） |
| `matches` | object[] | 数组，允许为空 | 命中项；未收录或被 `--domain` 滤空时为 `[]` |
| `matches[].domain` | string | 非空 | `posix` / `win32` / `ntstatus`（`errno` 合法但本版无条目） |
| `matches[].name` | string | 非空 | 符号名 |
| `matches[].meaning` | string | 非空 | 一句中文说明 |

平坦解释与 `last` **不**输出 `argv` / `code`（`omitempty`）。无顶层 `errno` / `sqlite` / `hresult` / `domains` / `lastexitcode` / `duration_ms` / `bytes` 字段。

### 4.3 错误码（error.code）

`usage_error` · `invalid_input` · `no_last` · `command_not_found` · `spawn_failed`

| error.code | 退出码 | 触发场景 |
|------------|--------|----------|
| `usage_error` | 2 | 未知 flag / 缺参数 / 多余参数 / `--domain` 缺值 / `last` 后还有位置参数 / `run` 缺 `--` 或 argv 空或 `run` 与 `--` 之间还有位置参数 |
| `invalid_input` | 3 | 字面量无法解析为 32 位状态码；未知 `--domain` |
| `no_last` | 3 | `last` 时 `LASTEXITCODE` 未设置、为空、非十进制整数或超出 32 位十进制范围 |
| `command_not_found` | 4 | `run` 时 `LookPath` 找不到可执行文件 |
| `spawn_failed` | 1 | `run` 时 LookPath 成功但进程未能启动 |

### 4.4 双轨输出

| 模式 | stdout | stderr |
|------|--------|--------|
| 人类轨 | 信号终止见 §2.1.4；`run` 正常退出时先命令行+退出码，再值块（hex / unsigned / signed）+ 按域列出 name 与 meaning；无匹配时写「未收录的常见码」；`-q` 时每行一个 name（无匹配则为 `unknown`） | `-v`/`-vv` 解析摘要；用法/输入错误 / `no_last` / `command_not_found`；`run` 时子进程 stdout/stderr |
| `--json` | 单个 envelope | 无进度（`--json` 隐含 quiet）；错误细节在 envelope 内；`run` 时子进程 stdout/stderr |

颜色仅用于人类轨 stderr；不依赖颜色传达唯一信息。人类轨 stdout 不用颜色（管道友好）。

人类轨默认形态（示意，`exitx 0xC0000005`）：

```
值：
  0xC0000005
  3221225477
  -1073741819

Windows NTSTATUS:
  STATUS_ACCESS_VIOLATION
    进程试图读写无效内存。
```

`run` 人类轨在值块前增加（示意）：

```
命令：cmd /c exit 1
退出码：1

值：
  0x1
  1
  1
```

码 `1` 缺省可同时列出 POSIX/shell 与 Windows Win32 两块。`--domain posix 1`、`--domain posix last`（`LASTEXITCODE=1`）与 `--domain posix run -- cmd /c exit 1` 只输出 POSIX/shell 块。有匹配的域才输出对应块。

## 5. 平台与编码规则

- 所有文本按 UTF-8 处理（conventions §4）。
- 无路径参数；不读文件，故无 `/` vs `\`、无 CRLF/LF 文件语义（`run` 的 argv 原样透传，含 `/` 与 `\`）。
- 命令级输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）。
- 跨平台显式用例：`0x` 与 `0X`、大小写十六进制、有符号十进制与无符号同位、非法 UTF-8 空白以外的垃圾字面量、`0127` 不当八进制。
- `last` 跨平台：调用方写入环境变量 `LASTEXITCODE`；PowerShell 必须用 `$env:LASTEXITCODE`，**不能**指望子进程看见 `$LASTEXITCODE`。
- `run` 跨平台：Windows 本机用 `cmd /c exit 1`；POSIX 用 `false` 或 `sh -c "exit 1"`。Windows 上无 PATH 的名字按 Go `LookPath` 补 `.exe` 规则。子进程：标准库 `os/exec`，不经 shell。
- 查表是纯函数：单测不触碰文件系统。`LASTEXITCODE` 与子进程是 I/O：命令级测试必须实写/清除进程环境或真实 spawn。交叉编译成功 ≠ 该平台运行验证通过。

## 6. 非目标

- ❌ 不做 Attach 父进程、不读 PowerShell 内部状态、不读 cmd `errorlevel` / bash `$?`（那些不是环境变量）。
- ❌ 不做 sqlite 域、errno 全家桶、HRESULT / winerror.h / ntstatus.h 百科全书。
- ❌ 不做 runx：不计耗时、不计字节、不 `--out`/`--tee`、不把子进程码透传为 exitx 退出码。不改 runx。
- ❌ 不做 retryx：不重试、无退避、无退出码白/黑名单。
- ❌ 不做调用系统 `net helpmsg` / `FormatMessage`（离线小表，结果确定）。
- ❌ 不做 stdin 批处理、配置文件、man 页、shell 补全（v0.4 仅 `--help`）。
- ❌ 不提供 `--dry-run`（查表无副作用；`run` 的副作用归被跑命令）。
- ❌ 本版不扩 POSIX/Win32/NTSTATUS 常见表，不收录 errno 条目。`last` 不接受十六进制环境值。`run` 无超时。

## 7. 依赖评估

### 7.1 库

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 解析（短/长 flag、`-vv` 计数、`--domain` StringArray、`--` 分隔） | 已在 `xutils-go/go.mod` 的 v1.0.x | 标准库 `flag`；Cobra | 与 sizex / retryx / waitx / portcheck / dnsx / emptyx 同一解析器；Cobra 对平坦工具过重。**本阶段不改 go.mod**（无新 module） | N/A |
| `strconv` | 十进制 / 十六进制解析；`run` 的 `input` | 标准库 | — | 32 位范围校验足够 | N/A |
| `os.LookupEnv` | `last` 读 `LASTEXITCODE` | 标准库 | 读父进程；Windows API | 只读环境；区分未设置与空值。环境是 I/O | N/A |
| `os/exec` | `run`：LookPath + 不经 shell spawn | 标准库 | 复制 retryx `process.go` | 无超时、无 Job Object；学 waitx 薄封装，不复制 retryx 文件 | N/A |
| `encoding/json` | 机器轨 | 标准库 | — | `SetEscapeHTML(false)`，对齐 dnsx / emptyx | N/A |

不引入 Cobra。不调用 Windows API。不 Attach 父进程。不把码表抽成跨工具共享库。不改 go.mod。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.4 | 说明 |
|------|------|------|
| `xutils-go/go.mod` | 不改 | 无新 module；复用已有 pflag；`os/exec` 是标准库 |
| `scripts/smoke.ps1` | 改 | `--version` 期望改为 `0.4.0`；追加 `exitx --json run -- cmd /c exit 1`。|
| `.github/workflows/release-go.yml` | 不改 | `exitx-v*` 已覆盖 |
| `README.md` | 改 | 工具状态表 exitx 行升到 v0.4.0 |
| `docs/conventions.md` | 不改 | 不扩写全局规范 |
| `samples/generate.ps1` | 不改 | `run` 用 `cmd /c exit 1`，无新夹具 |
| `xutils-go/internal/*` 共享提取 | 不提取 | 独立 `internal/exitx` |

不改 sizex / emptyx / dnsx / waitx / retryx / portcheck / recentx / urlx / runx 行为与 golden。本版只改 exitx 段与 README 的 exitx 行。

v0.4.1 只把 exitx 的版本串从 `0.4.0` 改为 `0.4.1`（`core.Version`、帮助示例、当前版本测试、`-V`、README exitx 行、smoke 里 exitx 的 `-V` 与 `--json` 版本期望）。不改其他工具的 smoke 用例，不改 `go.mod`。不新增 flag。当时未定义的 Unix 信号终止自 v0.5.0 起见 §2.1.4。

## 8. 发布配置（Go 线）

下方列出 `CGO_ENABLED=0` 的构建命令。交叉编译不能证明目标平台已通过原生验收或已公开发行。旧版 `release-go.yml` 已移除。

```bash
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -o dist/exitx.exe ./cmd/exitx
CGO_ENABLED=0 GOOS=linux   GOARCH=amd64 go build -o dist/exitx     ./cmd/exitx
CGO_ENABLED=0 GOOS=darwin  GOARCH=arm64 go build -o dist/exitx     ./cmd/exitx
```

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `exitx.exe` |
| `linux-x64` / `osx-arm64` | `exitx` |

- 源码版本 `0.5.0`。保留附注标签 `exitx-v0.4.1`，不覆盖 `exitx-v0.4.0`。
- `-V/--version` 输出 `exitx 0.5.0`。
- 项目位置：`xutils-go/cmd/exitx/` + `xutils-go/internal/exitx/{cli,core,output}`。
- 验证：`go test ./...` 与 `go vet ./...`；每条 `--help` 示例有对应测试（含 `LASTEXITCODE=1`、未设置、`run -- cmd /c exit 1`）；人类轨与 `--json` 双覆盖。Windows 本机实跑；未在某平台实跑不得声称该平台运行通过。

## 9. 实现与测试要点

- 分层对齐 dnsx / emptyx：`cli` 装配 pflag / 颜色 / 调度；`core` 做解析与查表并产出 `ExplainReport`；`output` 只渲染该 report。`last` 的 `LookupEnv` 与 `run` 的 LookPath/spawn 留在 `cli`（I/O）；`ParseLast` / `ExplainRun` 是纯函数并单测。
- 解析与查表纯函数化并单测：`127`、`0xC0000005` / `0XC0000005` / `-1073741819` / `3221225477` 同位、`1` 双域、`5` 仅 Win32、`9009`、未收录码退出 0、非法字面量退出 3。
- `--domain` 解析为纯函数（`ParseDomainTokens`）并单测：缺省=全部命中、可重复去重、未知 token / `POSIX` / `sqlite` / 逗号写法 → 3、`--domain errno` 滤空仍 0、`--domain posix` 滤掉 Win32。
- `ParseLast`：未设置 / 空 / `foo` / `0xC0000005` / `1.5` / 超出范围 → `no_last`；`1` / `0` / `-1` / `0127` 与对应显式十进制同位。
- `ExplainRun`：`code=1` 与 `exitx 1` 的 `value`/`matches` 同位；`argv`/`code` 写入 report；`command=run`；exitx 退出码 0。负 Windows 码 `uint32(int)` 补码与显式有符号十进制同位。
- 命令级：进程内 `cli.Run`；`t.Setenv("LASTEXITCODE", "1")` 与 `Unsetenv`；人类轨与 `--json` 双覆盖；`command=last`。`--domain posix last` 滤掉 Win32。
- `run` 命令级（I/O）：Windows `cmd /c exit 1`、POSIX `sh -c "exit 1"`；自身退出码 **0**；JSON `command=run`、`code=1`、`argv` 为原始 token；`--domain posix` 滤掉 Win32。缺 `--` / 空 argv → 2。注入 `Runner` 测 LookPath 失败 → 4。
- 边界回归：十进制与 `0x`、MinInt32 / MaxInt32 / MaxUint32、超界、非法字符与空输入；uint32 位模式与 int32 视图一致；未收录的合法码仍退出 0（`-q` 为 `unknown`）。`last` 只读 `LASTEXITCODE`，缺失或非法为 `no_last`，不读父 shell 内部状态。`run` 用合成程序验证 `--`、LookPath / 启动失败、参数原样传递、双流进 stderr、非零子进程码不透传。Unix 信号终止见 §2.1.4，真实 SIGTERM 与正常退出 143 分开验证。
- `--help` 七条示例均有对应测试（含 `LASTEXITCODE=1`、未设置、`run -- cmd /c exit 1`）。
- 跨平台显式用例：`0x`/`0X`、有符号十进制、`0127` 不当八进制、UTF-8 非法字面量。
- 查表仍是纯函数；不把 `--domain` 过滤写成 I/O。环境读取与子进程不要当成纯函数。

v0.4 只交付动词 `exitx run --`。v0.4.1 不新增 flag、不升 minor，只把已合入的状态码边界、`last` 与 `run` 回归收成补丁。v0.5.0 增加 §2.1.4 的信号结果。sqlite 域、HRESULT 百科、errno 全家桶不得以「顺便」名义进入本版。

### 9.1 当前版本专属产物验收（2026-11-22）

`TestReleaseArtifact` 必须以绝对路径显式指定 `EXITX_TEST_BINARY`（本平台优化dist）和 `EXITX_TEST_HELPER`（自建argsink）；不自行构建/回退exitx。完整module默认有意跳过该专属组，另指定dist运行时不得跳过。

产物组覆盖数字极值/非法/未知码、完整小表与字面128+n、稳定域过滤组合、last显式隔离环境、run真实spawn与原样argv/stdin/双流、人类/quiet/JSON、查找失败4和启动失败1、七帮助例。Windows真实子码高位验证uint32原值与int32视图；Linux 的正常退出码为 8 位，信号终止由独立测试验证。例6/7在Windows实跑cmd，在Linux使用自建helper exit 1等价验证；记录真实argv，不冒称执行cmd。smoke按平台实跑cmd或sh，沿用自身4/1错误分类，不套用retryx的127/126。

两平台完整module verify/test/vet、指定dist构建与专属组、原smoke及其前后产物哈希绑定已提交SHA，原日志和条件skip逐项记录在本批任务归档；macOS未实跑。测试夹具只用合成数据，环境不读父shell内部状态。
