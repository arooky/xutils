# exitx — 退出码解释器

> 状态：v0.1 已发布 · 技术栈：Go · 版本目标：0.1.0
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 负责人：xutils-go 线 · 日期：2026-09-17
> exitx 是 Go 项目（`xutils-go/`）的第七个工具，与 waitx / retryx / sizex / portcheck / dnsx / emptyx 同线。落地路径：`cmd/exitx` + `internal/exitx/{cli,core,output}`（避开 sizex 已占用的 `internal/{cli,core,output}`）。

## 1. 一句话定位

exitx 解释用户给出的**一个**退出码/状态码（十进制或 `0x` 十六进制）：常见 POSIX/shell 与一小撮常见 Windows NTSTATUS/Win32；**不是 winerror.h 百科全书**，默认不修改系统状态。

核心边界（防止功能膨胀）：

- 只做「把这一串数字翻译成已知含义」，不执行命令、不读 `$LASTEXITCODE`、不连数据库。
- v0.1 只收录**常见** POSIX/shell 码与一小撮 Win32 / NTSTATUS；未收录仍算成功解释（给出进制换算，`matches` 可为空）。
- 输入必须由用户显式给出；不做 `exitx last`、不做 `exitx run --`、不做 sqlite 域。
- 查表是纯函数；与 I/O 无关。跨平台差异只在输入字面量（`0x`/`0X`、有符号十进制）上有显式用例。

### 1.1 与 retryx / waitx / timex 的分界

| | exitx | retryx | waitx / timex |
|--|-------|--------|----------------|
| 动作 | 解释一个已有的码 | 按退出码重试命令 | 等待 / 计时命令 |
| 输入 | 数字字面量 | `-- command` | `-- command` 或条件 |
| 退出码 0 | **成功解释**（与被解释的码是否为 0 无关） | 被包命令最终成功 | 条件成立 / 计时完成 |
| 不做什么 | 不跑程序 | 不解释码的含义 | 不解释码的含义 |

脚本里「这个 127 / `0xC0000005` 是什么意思」用 exitx；「失败了再跑」用 retryx。

### 1.2 对标与取舍

| 工具 | 核心能力 | exitx 采纳 | exitx 不采纳 |
|------|----------|-------------|---------------|
| bash 惯例 / `sysexits.h` 常识 | 0/1/2/126/127/128+n | 常见 POSIX/shell 表 + 信号合成 | 全量 `sysexits.h`、errno 全家桶 |
| Win32 `net helpmsg` / `FormatMessage` | 把码变成一句话 | 一小撮最常见 Win32（含 cmd 9009） | 调用系统 `net helpmsg`、整份 winerror.h |
| NTSTATUS 头文件 | `0xC0000005` 等 | 一小撮崩溃/拒绝访问常见码 | 全量 ntstatus.h、HRESULT 百科 |

入口形态（conventions §1.1）：只有一个核心动作——「解释这一个码」，故 **平坦式**（无子命令）。`<code>` 是名词参数。

## 2. 命令面

```
exitx [选项] <code>
```

`command` 字段恒等于工具名 `exitx`（对齐 sizex / dnsx / emptyx 平坦式惯例）。

| 位置参数 | 约束 |
|----------|------|
| 单参数 `<code>` | 非空；UTF-8；十进制（可带符号）或 `0x`/`0X` 十六进制 |
| 缺省 / 多余 | 用法错误（退出码 **2**） |

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| **v0.1（第一版）** | 解释一个码；十进制/`0x` 十六进制；有符号/无符号换算；POSIX/shell + 一小撮 Win32/NTSTATUS；JSON 机器轨 | 最小可用集 |
| v0.2+（仅记录不实现） | `exitx last`、`exitx run --`、`--domain posix\|win32\|ntstatus\|errno`、sqlite 域、HRESULT 百科 | 见 §6 |

### 2.1 全局 flag（继承全局契约）

保留 flag 语义严格遵循 conventions §1.2，长 flag 一律 kebab-case，不改义。

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `ExplainReport` |
| `-q, --quiet` | 只输出结果本身：stdout 每行一个 `name`（无匹配则为 `unknown`）；抑制 stderr 详细信息；**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 向 **stderr** 输出解析摘要（输入、位模式、匹配数）；`-vv` 追加每条匹配的 domain/name |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用 |
| `-h, --help` | 帮助，含 ≥2 条真实可运行示例（§2.4） |
| `-V, --version` | 版本，输出 `exitx 0.1.0` |

**不提供 `--dry-run`**：exitx 默认不修改系统状态，解释是纯查表；`--dry-run` 无意义、不实现。

v0.1 **无工具专有选项**（无 `--domain`）。

### 2.2 解析与匹配规则

输入解析（失败 → 退出码 **3**，`error.code=invalid_input`，**不**当用法错误）：

- 先 `TrimSpace`。空 / 仅空白由 CLI 在「缺参数」之后拦截：若位置参数存在但 trim 后为空 → **3**。
- `0x` / `0X` 前缀：其余部分按十六进制解析，必须落入 **uint32**（含 `0`）。单独 `0x`、非法数字、超出 32 位 → **3**。
- 否则按十进制解析（允许前导 `+`/`-`）：非负值必须 ≤ `uint32` 最大值；负值必须落入 **int32**，再按补码转为 uint32 位模式（因此 `-1073741819` 与 `0xC0000005` 同位）。
- 不把无 `0x` 的 `C0000005` 当十六进制（无法解析 → **3**）。
- 不把前导零十进制当八进制：`0127` = 127。

匹配（写死；可同时命中多个域，稳定序 **posix → win32 → ntstatus**）：

- **posix**：仅当位模式 ≤ 255。命中常见表则给出名字；`129–159`（`128+n`，n=1..31）未在表中时合成为 `SIG*`（信号名未知则 `signal_<n>`）。`128` 本身按 bash「无效的 exit 参数」收录，**不**合成 signal 0。
- **win32**：仅命中 v0.1 小表（含 cmd.exe 惯例 **9009**，注明不是 winerror.h 官方码）。
- **ntstatus**：仅命中 v0.1 小表（如 `0xC0000005`）。
- 三域都未命中：**仍退出 0**，`matches` 为 `[]`，人类轨写明未收录。这不是失败，也**不**占用退出码 1。

v0.1 常见表（实现与测试锁死；扩表属 v0.2+）：

POSIX/shell：`0` success、`1` general_error、`2` misuse_of_shell_builtin、`126` command_not_executable、`127` command_not_found、`128` invalid_exit_argument、`124` timeout、`130` SIGINT、`137` SIGKILL、`139` SIGSEGV、`143` SIGTERM、`255` out_of_range。

Win32：`0` ERROR_SUCCESS、`1` ERROR_INVALID_FUNCTION、`2` ERROR_FILE_NOT_FOUND、`3` ERROR_PATH_NOT_FOUND、`5` ERROR_ACCESS_DENIED、`6` ERROR_INVALID_HANDLE、`32` ERROR_SHARING_VIOLATION、`87` ERROR_INVALID_PARAMETER、`183` ERROR_ALREADY_EXISTS、`267` ERROR_DIRECTORY、`1223` ERROR_CANCELLED、`9009` CMD_COMMAND_NOT_FOUND。

NTSTATUS：`0x00000000` STATUS_SUCCESS、`0xC0000001` STATUS_UNSUCCESSFUL、`0xC0000005` STATUS_ACCESS_VIOLATION、`0xC0000008` STATUS_INVALID_HANDLE、`0xC0000017` STATUS_NO_MEMORY、`0xC0000022` STATUS_ACCESS_DENIED、`0xC0000034` STATUS_OBJECT_NAME_NOT_FOUND、`0xC000013A` STATUS_CONTROL_C_EXIT、`0xC0000135` STATUS_DLL_NOT_FOUND、`0xC0000142` STATUS_DLL_INIT_FAILED、`0xC0000409` STATUS_STACK_BUFFER_OVERRUN、`0x80000003` STATUS_BREAKPOINT、`0x80000004` STATUS_SINGLE_STEP。

### 2.3 stdin 批处理

v0.1 **不支持** `-` 从 stdin 逐行读入。参数 `-` 按字面码处理（无法解析 → 退出码 3）。见 §6。

### 2.4 示例即契约（`--help` 内嵌，每条都有对应测试）

以下示例真实可运行，不依赖 samples 夹具。契约是命令行、输出结构与退出码。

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

被解释的码是 127 或 `0xC0000005` **不影响** exitx 自身退出码：成功解释一律为 **0**。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。**禁止**用 0/1/2 表达「被解释的码是成功/失败/用法」。

**解释语义（写死）**：exitx 是查表翻译工具，不是检查器。

- **成功解析并给出解释（含 matches 为空）→ 0**。`ok=true`。
- **不**用 1 表示「未收录」或「被解释的码非 0」。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 输入解析成功并完成解释（无论是否命中常见表） |
| 1 | 一般性失败 / 结果为否 | v0.1 **不占用**（预留；不用 1 表示未收录） |
| 2 | 用法错误 | 未知 flag、缺参数、多余参数 |
| 3 | 输入无效 | 不是十进制 / `0x` 十六进制，或超出 32 位范围 |
| 4 | 资源不存在 | v0.1 **不占用**（无文件系统查找） |
| 5 | 权限不足 | v0.1 **不占用** |
| 10–63 | 工具自定义 | 暂无占用 |
| 124 | 超时 | 预留（v0.1 无超时控制，不会出现） |

v0.1 实际可能出现的退出码：**0、2、3**。退出码 1 / 4 / 5 / 124 预留不出现。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。平坦式：`command` 恒为 `"exitx"`。

成功（`exitx --json 0xC0000005`）：

```json
{
  "tool": "exitx",
  "version": "0.1.0",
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

无法解析（`exitx --json not-a-code`）：

```json
{
  "tool": "exitx",
  "version": "0.1.0",
  "command": "exitx",
  "ok": false,
  "result": null,
  "error": {
    "code": "invalid_input",
    "message": "not-a-code: 无法解析为十进制或 0x 十六进制状态码"
  }
}
```

用法错误：`result` 为 `null`，`error.code` 为 `usage_error`。

### 4.2 result schema

人类轨与 `--json` 同源，均渲染同一 `ExplainReport`。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `input` | string | 非空 | trim 后的用户字面量 |
| `value.unsigned` | number | 非空 | uint32 位模式 |
| `value.signed` | number | 非空 | 同一位模式的 int32 |
| `value.hex` | string | 非空 | `0x` + 大写十六进制（无多余前导零，至少一位） |
| `matches` | object[] | 非空数组（可空元素） | 命中项；未收录时为 `[]` |
| `matches[].domain` | string | 非空 | `posix` / `win32` / `ntstatus` |
| `matches[].name` | string | 非空 | 符号名 |
| `matches[].meaning` | string | 非空 | 一句中文说明 |

无 `errno` / `sqlite` / `hresult` 字段。

### 4.3 错误码（error.code）

`usage_error` · `invalid_input`

| error.code | 退出码 | 触发场景 |
|------------|--------|----------|
| `usage_error` | 2 | 未知 flag / 缺参数 / 多余参数 |
| `invalid_input` | 3 | 字面量无法解析为 32 位状态码 |

### 4.4 双轨输出

| 模式 | stdout | stderr |
|------|--------|--------|
| 人类轨 | 值块（hex / unsigned / signed）+ 按域列出 name 与 meaning；无匹配时写「未收录的常见码」；`-q` 时每行一个 name（无匹配则为 `unknown`） | `-v`/`-vv` 解析摘要；用法/输入错误 |
| `--json` | 单个 envelope | 无进度（`--json` 隐含 quiet）；错误细节在 envelope 内 |

颜色仅用于人类轨 stderr；不依赖颜色传达唯一信息。人类轨 stdout 不用颜色（管道友好）。

人类轨默认形态（示意）：

```
值：
  0xC0000005
  3221225477
  -1073741819

Windows NTSTATUS:
  STATUS_ACCESS_VIOLATION
    进程试图读写无效内存。
```

码 `1` 可同时列出 POSIX/shell 与 Windows Win32 两块。有匹配的域才输出对应块。

## 5. 平台与编码规则

- 所有文本按 UTF-8 处理（conventions §4）。
- 无路径参数；不读文件，故无 `/` vs `\`、无 CRLF/LF 文件语义。
- 命令级输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）。
- 跨平台显式用例：`0x` 与 `0X`、大小写十六进制、有符号十进制与无符号同位、非法 UTF-8 空白以外的垃圾字面量、`0127` 不当八进制。
- 查表是纯函数：单测不触碰文件系统。交叉编译成功 ≠ 该平台运行验证通过。

## 6. 非目标

- ❌ 不做 `exitx last`（不读 shell `$LASTEXITCODE` / `errorlevel`）。
- ❌ 不做 `exitx run --`（不执行子进程再解释其退出码；那是 retryx / timex 的领域）。
- ❌ 不做 sqlite 域、errno 全家桶、HRESULT / winerror.h / ntstatus.h 百科全书。
- ❌ 不做 `--domain` 过滤（v0.2+；v0.1 同时列出所有命中域）。
- ❌ 不做调用系统 `net helpmsg` / `FormatMessage`（离线小表，结果确定）。
- ❌ 不做 stdin 批处理、配置文件、man 页、shell 补全（v0.1 仅 `--help`）。
- ❌ 不做修改系统状态的操作，因此不提供 `--dry-run`。

## 7. 依赖评估

### 7.1 库

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 解析（短/长 flag、`-vv` 计数） | 已在 `xutils-go/go.mod` 的 v1.0.x | 标准库 `flag`；Cobra | 与 sizex / retryx / waitx / portcheck / dnsx / emptyx 同一解析器；Cobra 对平坦工具过重。**本阶段不改 go.mod**（无新 module） | N/A |
| `strconv` | 十进制 / 十六进制解析 | 标准库 | — | 32 位范围校验足够 | N/A |
| `encoding/json` | 机器轨 | 标准库 | — | `SetEscapeHTML(false)`，对齐 dnsx / emptyx | N/A |

不引入 Cobra。不调用 Windows API。不把码表抽成跨工具共享库。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.1 | 说明 |
|------|------|------|
| `xutils-go/go.mod` | 不改 | 无新 module；复用已有 pflag |
| `scripts/smoke.ps1` | 改 | `-Tool` ValidateSet 增加 `exitx`；沿用 `Resolve-GoToolPath -Name exitx` |
| `.github/workflows/release-go.yml` | 改 | 标签白名单增加 `exitx-v*`；构建路径沿用 `./cmd/${TOOL}` |
| `README.md` | 改 | 工具状态表增加 exitx 行，并补上当前缺失的 diffline 行（目录登记，不改已发布工具行为） |
| `docs/conventions.md` | 不改 | 不扩写全局规范 |
| `samples/generate.ps1` | 不改 | 解释器无夹具依赖 |
| `xutils-go/internal/*` 共享提取 | 不提取 | 独立 `internal/exitx` |

不改 sizex / emptyx / dnsx / waitx / retryx / portcheck / diffline 行为与 golden。

## 8. 发布配置（Go 线）

C# Native AOT 模板不适用。发布形态：`CGO_ENABLED=0` 交叉编译静态单文件（conventions §7）。目标 `win-x64` / `linux-x64` / `osx-arm64`。复用 `release-go.yml`（改动范围见 §7.2）。

```bash
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -o dist/exitx.exe ./cmd/exitx
CGO_ENABLED=0 GOOS=linux   GOARCH=amd64 go build -o dist/exitx     ./cmd/exitx
CGO_ENABLED=0 GOOS=darwin  GOARCH=arm64 go build -o dist/exitx     ./cmd/exitx
```

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `exitx.exe` |
| `linux-x64` / `osx-arm64` | `exitx` |

- 版本 `0.1.0`，独立附注标签 `exitx-v0.1.0`。
- `-V/--version` 输出 `exitx 0.1.0`。
- 项目位置：`xutils-go/cmd/exitx/` + `xutils-go/internal/exitx/{cli,core,output}`。
- 验证：`go test ./...` 与 `go vet ./...`；每条 `--help` 示例有对应测试；人类轨与 `--json` 双覆盖。Windows 本机实跑；未在某平台实跑不得声称该平台运行通过。

## 9. 实现与测试要点

- 分层对齐 dnsx / emptyx：`cli` 装配 pflag / 颜色 / 调度；`core` 做解析与查表并产出 `ExplainReport`；`output` 只渲染该 report。
- 解析与查表纯函数化并单测：`127`、`0xC0000005` / `0XC0000005` / `-1073741819` / `3221225477` 同位、`1` 双域、`5` 仅 Win32、`9009`、未收录码退出 0、非法字面量退出 3。
- 命令级：进程内 `cli.Run`；人类轨与 `--json` 双覆盖。
- `--help` 两条示例均有对应测试。
- 跨平台显式用例：`0x`/`0X`、有符号十进制、`0127` 不当八进制、UTF-8 非法字面量。
