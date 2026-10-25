# runx — 跑一条命令并报告退出码、耗时与输出体积

> 状态：v0.3.1 稳定化补丁 · 技术栈：C#/.NET · 版本目标：0.3.1 · 修订：2026-10-05
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 分期依据：v0.2 已发布（`--tee`）。v0.3 只做 **`--env`**：在仍 spawn `--` argv 的同时，把**子进程将继承的**进程环境块快照进同一 `RunReport`（键值字典，稳定按键 Ordinal）。缺省不加 `--env`，JSON `result` 形状与 v0.2 兼容（省略 `env`）。人类轨默认不打印整表；`-v` 打键数量；`--json` 才出 env。不要做成 driftx/envx（不写快照文件、不 diff、不 `--target user|machine`、不加载 `.env`）。禁止进程树、replay、pack zip、网络溯源。不改 timex / retryx / envx。v0.3.1 不新增 flag、不升 minor、不改 timex 或公共框架：单段或累计后无法落入 `TimeSpan` 的 `--timeout` 收成 `invalid_duration` / 退出码 3；正时长规则不变（`0s` 仍非法）。

## 1. 一句话定位

runx 运行用户给出的**一条**命令（`--` 后 argv），报告子进程退出码、墙钟耗时、stdout/stderr **字节数**；可选把捕获的输出落到 `--out` 目录；可选 `--tee` 在捕获的同时把子进程输出实时转发到 runx 的 stderr；可选 `--env` 把子进程将继承的环境块快照进同一结果。**不是 timex**（timex 专注多轮计时统计），**不是 envx / driftx**（不查询/列举环境、不写快照文件、不 diff），**不是完整飞行记录器**：不做 replay、不做 pack zip、不做进程树/网络溯源。子进程与环境块是 I/O。

### 阶段目标与长期方向

2026-10-24 明确：上述收缩是当前版本边界，不是永久放弃执行记录工具的长期目标。完整运行记录、离线查看/输出回放、可控重跑、打包与脱敏、进一步资源观测可以分别作为后续完整阶段设计；不要求 v0.3.1 做完这些才算完成。查看历史输出与重新执行命令是两种不同操作，后者会产生真实副作用，须另行授权与设计 `--dry-run`、输入信任、环境/秘密保护及平台边界，不能承诺任意命令的确定性重现或等同容器隔离。本轮不实现这些能力，不改变 timex / retryx / envx 的职责。

核心边界（当前版本）：

- 只跑一次、只报告这一次；不统计 min/max/avg，不预热，不重复执行（那是 timex）。
- 不重试（那是 retryx）。
- 默认不经 shell；`--` 后第一个 token 即可执行文件名。
- 子进程 stdout/stderr **始终捕获**以便计字节；人类轨 stdout **只放 runx 报告**，不混入子进程输出。要保留原始输出请用 `--out`；要看实时输出请用 `--tee`（转发到 runx stderr，不污染 stdout）。
- `--env` 只快照**当前进程环境块**（子进程默认继承此块）；不写文件、不 diff、不改环境、不读 `.env`。

### 1.1 与 timex / retryx 的分界

| | runx | timex | retryx |
|--|------|-------|--------|
| 动作 | 跑一次并报告结果 | 给命令计时（可多轮） | 失败则按策略重试 |
| 子进程非 0 | runx 退出 **1**（**不透传**真实码） | timex 仍 **0** | **透传**最后一次退出码 |
| 输出 | 退出码 + 耗时 + 字节数；可选落盘；可选 `--tee` 到 stderr；可选 `--env` 快照 | 统计摘要；子进程继承 stdio | 进度在 stderr；命令输出透传 |
| 非目标交叉 | 不做多轮统计 | 不做输出捕获/落盘 | 不做单次执行报告 |

脚本里「这条命令这次跑得怎样、输出有多大、继承了哪些环境变量」用 runx；「它平均要多久」用 timex；「失败了再试」用 retryx。**不改 timex / retryx。**

### 1.2 与 envx / driftx 的分界

| | runx `--env` | envx | driftx |
|--|--------------|------|--------|
| 动作 | 跑一条命令时顺带快照**将继承的**进程环境块 | 只读查询/列出指定目标环境块 | 本机环境快照文件与 diff |
| 数据落点 | 同一 `RunReport`（仅 `--json` 出键值） | stdout 查询结果 | 快照文件 |
| 目标选择 | 仅当前进程（继承块） | `--target process\|user\|machine` | 本机状态 |
| 非目标 | 不写文件、不 diff、不加载 `.env` | 不 spawn 命令 | 不跑用户命令 |

「先跑再看这次继承了什么」用 runx `--env`；「这个变量在 user/machine 上是什么 / 列出环境块」用 envx；「两份本机快照差在哪」用 driftx。**不改 envx / driftx。**

### 1.3 入口形态

只有一个核心动作——「运行一条命令并报告」，故 **平坦式**（无子命令，conventions §1.1）。被执行命令及其参数一律置于 `--` 之后（conventions §1.1：传递外部命令一律使用 `--`）。JSON `command` 字段恒等于工具名 `runx`。

```
runx [options] -- <command> [arguments...]
```

`--` **强制**：缺少 `--`、或 `--` 后没有命令 → 用法错误（退出码 **2**）。

## 2. 命令面

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 单次 spawn、墙钟耗时、stdout/stderr 字节数、`--timeout`、`--out` 落盘、`--dry-run`、Ctrl+C 转发给子进程树、双轨输出 | 已发布 `runx-v0.1.0` |
| v0.2（已发布） | `--tee`：捕获并计数（及可选 `--out`）的同时，把子进程 stdout/stderr 实时转发到 runx stderr | 已发布 `runx-v0.2.0`（本版不覆盖） |
| v0.3（已发布） | `--env`：把子进程将继承的进程环境块快照进同一 result（键值字典，键 Ordinal 升序）；缺省不加则 JSON 形状与 v0.2 兼容 | 已发布 `runx-v0.3.0`（本版不覆盖）；当时 envelope `version` 为 `0.3.0` |
| **v0.3.1（本版补丁）** | 无新 flag。单段或累计后无法落入 `TimeSpan` 的 `--timeout` 视为非法时长（`invalid_duration` / 退出码 3） | 不扩命令面、不升 minor、不改依赖、不改 timex；envelope 与 `-V` 为 `0.3.1`；正时长规则不变；不覆盖 `runx-v0.3.0` |
| v0.4+（仅记录不实现） | 进程树/资源、replay / pack zip / 网络溯源 | 见 §6 |

v0.3 兼容：不传 `--env` 时，人类轨摘要、`--tee` / `--out` / `--timeout` / `--dry-run` 行为与 v0.2 相同（v0.3.0 的 envelope `version` 为 `0.3.0`）。`--json` 无 `--env` 时 **省略** `result.env`。v0.3.1 兼容：命令面、退出码与 `result` 字段与 v0.3.0 相同，仅 envelope `version` 为 `0.3.1`；超大 `--timeout` 不再漏出未捕获异常。本阶段不把 runx 做成 timex、envx、driftx；完整执行记录方向须按 §1 的阶段说明另行设计，不能由本版选项扩展顺带实现。`--env` **不是**环境查询工具，也不是快照文件。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `RunReport` |
| `-q, --quiet` | 只输出结果本身：一行子进程退出码（十进制）。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式：人类轨追加 `command` / `argv` 原文，以及 `--out` 路径（若有）；若同时 `--env`，再追加环境块**键数量**（不打印键名或值）。说明性提示写 stderr |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本（`--version` 输出 `runx 0.3.1`） |
| `--dry-run` | 不 spawn、不写 `--out`；报告将要执行的命令后退出 **0**（无 `--tee` 可转发的流）。与 `--env` 组合时仍快照将继承的环境块 |

runx 会启动任意用户命令（子进程可改系统状态），且 `--out` 写文件系统，故提供 `--dry-run`。

工具专有选项：

| Flag | 默认 | 说明 |
|------|------|------|
| `--timeout <duration>` | 无 | 超时后终止**整个进程树**并返回 **124**。格式与 timex 相同：`500ms`、`5s`、`1.5s`、`1m`、`1m30s`（正数，多段相加）。单段或累计后不是有限值，或超出 `TimeSpan`，仍是非法时长 |
| `--out <dir>` | 无 | 把捕获的子进程 stdout/stderr **原样字节**分别写入 `<dir>/stdout` 与 `<dir>/stderr`（无扩展名）。目录不存在则递归创建；已有文件则覆盖 |
| `--tee` | 关 | 在仍捕获并计数（及可选 `--out`）的同时，把子进程 stdout/stderr **实时**转发到 **runx 的 stderr**。runx 报告仍独占 stdout。`--json` 时子进程流仍走 stderr，envelope 仍在 stdout。`--tee` 是流选项，**不**进入 JSON `result` |
| `--env` | 关 | 把**子进程将继承的**当前进程环境块快照进同一 `RunReport`。人类轨默认不打印整表（避免刷屏与泄密）；`-v` 只打键数量；**只有 `--json` 才输出 `result.env` 键值字典**（键按 Ordinal 升序）。`--env` 可能含秘密，不要把 JSON 提交到日志；测试与 smoke **不断言具体密钥值** |

`--timeout` 非法、非正、或单段/累计后无法落入 `TimeSpan` → 退出码 **3**（`invalid_duration`）。正时长规则不变：`0s` / `0ms` 仍非法。`--out` 指向已存在的普通文件、或为空/空白 → 退出码 **3**（`invalid_out`）。创建目录或写入失败因权限 → 退出码 **5**。

`--env` 不是查询单个变量、不是 `--target`、不是写 `.env`；未知附加词（如 `runx --env PATH -- cmd`）按未匹配 token 处理 → 用法错误 **2**。

### 2.2 参数与行为

#### `-- <command> [arguments...]` — 运行一条命令

不经 shell、不解释命令内容。第一个 token 为可执行文件名（Windows 上由 OS 按 PATH / PATHEXT 解析），其余为 `ProcessStartInfo.ArgumentList`。cwd 与环境变量继承 runx 自身；stdin **继承**（不重定向），以便管道与交互输入。stdout/stderr **重定向捕获**（I/O，不是纯函数）。

默认人类轨（同一 `RunReport`）：

```
exit      0
duration  12.345 ms
stdout    14
stderr    0
```

- `exit`：子进程退出码（dry-run / 超时 / 取消尚未得到正常退出码时打印 `-`）
- `duration`：`Stopwatch` 墙钟毫秒，与 JSON `duration_ms` 同源，保留 3 位小数
- `stdout` / `stderr`：捕获字节数（不是字符数；跨平台换行差异计入字节）
- `-v`：追加 `command` 行（空格拼接并按需加引号）；若有 `--out` 再追加 `out` 行
- `-v --env`：再追加 `env        <N> keys`（只打数量，不打键名或值）
- 无 `-v` 的 `--env`：人类轨与 v0.2 相同，不打印环境表
- `-q`：stdout 仅一行子进程退出码；无正常退出码时 stdout 为空（仍走对应失败退出码）。`-q --env` 仍不打印环境
- 颜色只装饰标签，无色时信息不丢失
- `--tee`：子进程 stdout 与 stderr **都**转发到 runx stderr，不加前缀；两路写入加锁，避免单次 Write 交错。人类可读进度/输出流走 stderr，runx 报告仍独占 stdout

失败场景：

- 缺 `--` / `--` 后无命令 / 未知 flag → 退出码 **2**（解析期；`--json` 未进入命令动作时不保证 envelope）
- `--timeout` 格式非法、非正、或单段/累计后不是有限值或超出 `TimeSpan` → `error.code="invalid_duration"`，退出码 **3**（不把 `OverflowException` 漏出进程；入口不做 catch-all）
- `--out` 为空、或路径已存在且不是目录 → `error.code="invalid_out"`，退出码 **3**
- 可执行文件找不到 → `error.code="command_not_found"`，退出码 **4**（`result` 为 null，无 `env`）
- 无权启动进程或无权创建/写入 `--out` → `error.code="permission_denied"`，退出码 **5**
- `--timeout` 到期、进程树被终止 → `error.code="timeout"`，退出码 **124**（报告仍含已捕获字节与耗时；若 `--env` 则仍带环境快照）
- Ctrl+C：转发给子进程（终止整个进程树），`error.code="cancelled"`，退出码 **1**
- 子进程正常结束且退出码为 0 → runx 退出 **0**（`ok=true`）
- 子进程正常结束且退出码非 0 → runx 退出 **1**（`ok=false`，`error.code="nonzero_exit"`；**真实码只在 result.exit_code**）

**退出码不透传（写死）**：runx 的退出码表达「这次运行在 runx 语义下是否成功」，**不**把子进程的 3/4/5/124 等原样当作 runx 的退出码。子进程 `7` 仍使 runx 返回 `1`。这与 timex（始终 0）和 retryx（透传）都不同，避免脚本把「被跑命令的用法错误」误判成「runx 用法错误」。

Ctrl+C：runx 捕获 `CancelKeyPress`（`e.Cancel = true` 以免自身先退），再 `Process.Kill(entireProcessTree: true)` 终止子进程树后写出报告。不模拟 POSIX SIGINT 与 Windows `CTRL_C_EVENT` 的细粒度差异。

捕获策略：子进程 stdout/stderr 以**原始字节**写入临时文件（若给了 `--out` 则直接写入目标文件），按文件长度计字节；无 `--out` 时删除临时文件。默认不把子进程输出回放到终端（保证 runx stdout 只有报告；`--json` 不被污染）。`--tee` 是唯一的实时回放开关：捕获照旧，同时把到达的字节实时转发到 runx stderr（UTF-8 Decoder，小缓冲 Flush）。

`--env` 快照：读取 `Environment.GetEnvironmentVariables()`（当前进程块，即 `ProcessStartInfo` 默认继承块；**不**读 user/machine 注册表）。在 spawn / `--dry-run` / 超时 / 取消的报告路径挂上同一字典；键按 **Ordinal** 升序；值为 null 时记为 `""`。环境块是 I/O，不是纯函数。

### 2.3 stdin 批处理

截至 v0.3 **不做** stdin / JSONL 批处理。runx 不把 `-` 当成命令列表；子进程继承调用方 stdin。

### 2.4 示例即契约（`--help` 内嵌，每条都有对应测试）

示例使用 `dotnet --version`（真实可执行文件，Windows 上不是 shell 内建）。在已安装 .NET SDK 的环境执行即可。

示例 1 — 跑一次并报告：

```bash
runx -- dotnet --version
# → stdout: exit / duration / stdout / stderr
# → 退出码: 0（dotnet --version 成功时）
```

示例 2 — JSON 机器轨：

```bash
runx --json -- dotnet --version
# → stdout: 单个 JSON envelope；result.exit_code=0，result.stdout_bytes>0；无 result.env
# → 退出码: 0
```

示例 3 — `--tee` 实时转发到 stderr：

```bash
runx --tee -- dotnet --version
# → stderr: 子进程 stdout/stderr 实时输出（dotnet 版本字符串）
# → stdout: 仍是 exit / duration / stdout / stderr 报告
# → 退出码: 0（dotnet --version 成功时）
```

示例 4 — `--env` 快照继承环境块（仅 JSON 出键值）：

```bash
runx --env --json -- dotnet --version
# → stdout: envelope；result.env 为对象且含 PATH 类键（Windows 上常见 Path）
# → 退出码: 0（dotnet --version 成功时）
# → 不要把输出提交到日志：env 可能含秘密
```

超时 / 非 0 / `--out` 落盘用测试夹具覆盖，不写入 `--help`（`--help` 示例必须原样可运行）。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 子进程正常结束且退出码为 0；或 `--dry-run` 完成 |
| 1 | 一般性失败 / 结果为否 | 子进程正常结束且退出码非 0；Ctrl+C 取消 |
| 2 | 用法错误 | 缺少 `--`、缺少命令、未知 flag |
| 3 | 输入无效 | `--timeout` 无法解析、非正，或单段/累计超出 `TimeSpan`；`--out` 路径非法 |
| 4 | 资源不存在 | 可执行文件找不到 |
| 5 | 权限不足 | 无权启动进程或无权写 `--out` |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | `--timeout` 到期，子进程树被终止 |

v0.3 / v0.3.1 实际可能出现的退出码：0、1、2、3、4、5、124（与 v0.1 / v0.2 相同）。`--env` 不新增退出码。v0.3.1 不新增 error.code。

**不透传**：子进程自己的退出码出现在结果数据里，不成为 runx 进程退出码（0/1 映射除外：子进程 0 → 0，子进程非 0 → 1）。

## 4. JSON 输出

### 4.1 Envelope

成功示例（无 `--env`，`result` 形状与 v0.2 兼容，省略 `env`）：

```json
{
  "tool": "runx",
  "version": "0.3.1",
  "command": "runx",
  "ok": true,
  "result": {
    "command": "dotnet --version",
    "argv": ["dotnet", "--version"],
    "exit_code": 0,
    "duration_ms": 45.125,
    "stdout_bytes": 14,
    "stderr_bytes": 0,
    "out_dir": null,
    "timeout_ms": null,
    "timed_out": false,
    "cancelled": false,
    "dry_run": false
  },
  "error": null
}
```

`--json --env` 时在 `result` 增加 `env`（键按 Ordinal 升序；下例值为示意，**不是**契约断言）：

```json
{
  "tool": "runx",
  "version": "0.3.1",
  "command": "runx",
  "ok": true,
  "result": {
    "command": "dotnet --version",
    "argv": ["dotnet", "--version"],
    "exit_code": 0,
    "duration_ms": 45.125,
    "stdout_bytes": 14,
    "stderr_bytes": 0,
    "out_dir": null,
    "timeout_ms": null,
    "timed_out": false,
    "cancelled": false,
    "dry_run": false,
    "env": {
      "OS": "Windows_NT",
      "Path": "..."
    }
  },
  "error": null
}
```

子进程非 0（操作已执行，结果为否；result 仍填充，对齐 retryx 在失败时保留报告）：

```json
{
  "tool": "runx",
  "version": "0.3.1",
  "command": "runx",
  "ok": false,
  "result": {
    "command": "cmd /c exit 7",
    "argv": ["cmd", "/c", "exit", "7"],
    "exit_code": 7,
    "duration_ms": 12.5,
    "stdout_bytes": 0,
    "stderr_bytes": 0,
    "out_dir": null,
    "timeout_ms": null,
    "timed_out": false,
    "cancelled": false,
    "dry_run": false
  },
  "error": {
    "code": "nonzero_exit",
    "message": "command exited with code 7"
  }
}
```

未能启动（无 result）：

```json
{
  "tool": "runx",
  "version": "0.3.1",
  "command": "runx",
  "ok": false,
  "result": null,
  "error": {
    "code": "command_not_found",
    "message": "command 'no-such-runx-cmd' not found or not executable"
  }
}
```

`--json --tee`：envelope 仍在 stdout（schema 不变，无 `tee` 字段）；子进程流在 stderr，不得污染 envelope。

`--env` 可能含秘密：不要在日志、测试 golden、smoke 里断言具体密钥值；smoke 只断言 `env` 为对象且含 PATH 类键。

### 4.2 result schema

| 字段 | 类型 | 说明 |
|------|------|------|
| `command` | string | 空格拼接的命令行（含空格的 token 加双引号） |
| `argv` | string[] | `--` 后原始 token |
| `exit_code` | int? | 子进程退出码；dry-run / 超时 / 取消为 **null** |
| `duration_ms` | double? | 墙钟毫秒，保留 3 位小数；dry-run 为 **null** |
| `stdout_bytes` | long | 捕获的 stdout 字节数（dry-run 为 0） |
| `stderr_bytes` | long | 捕获的 stderr 字节数（dry-run 为 0） |
| `out_dir` | string? | 调用方给出的 `--out` 原样；未指定为 **null** |
| `timeout_ms` | double? | 解析后的超时毫秒；未指定为 **null** |
| `timed_out` | bool | 是否因 `--timeout` 被终止 |
| `cancelled` | bool | 是否因 Ctrl+C 被终止 |
| `dry_run` | bool | 是否 `--dry-run`（未真正 spawn） |
| `env` | object? | 仅 `--env`：子进程将继承的环境块，键值均为 string，键 Ordinal 升序。未传 `--env` 时**省略**该字段（不是 `null`） |

人类轨与机器轨来自同一 `RunReport`（conventions §3.1）。`--tee` 不进入此模型。`--env` 进入模型，但人类轨默认不渲染键值。

### 4.3 错误码（error.code）

`usage` · `invalid_duration` · `invalid_out` · `command_not_found` · `command_failed` · `permission_denied` · `nonzero_exit` · `timeout` · `cancelled`

## 5. 平台与编码规则

- 进程创建使用 `System.Diagnostics.Process`，`UseShellExecute=false`，`ArgumentList` 传参，不经 shell
- 超时与 Ctrl+C 均使用 `Process.Kill(entireProcessTree: true)`（.NET 5+ 跨平台树杀）
- 命令查找：Windows 遵循 PATH / PATHEXT；Unix 遵循 PATH。内建命令（如 Windows `echo`）不是可执行文件，必须写 `cmd /c echo ...` 或改用真实二进制（`--help` 示例因此用 `dotnet --version`）
- `--out` 路径在 Windows 上同时接受 `/` 与 `\`
- 捕获按**原始字节**，不按 UTF-8 转码后再计数；runx 自身的人类轨 / JSON 输出为 UTF-8
- `--tee` 转发：捕获仍是原始字节；写入 runx stderr 时用 UTF-8 `Decoder` 流式解码并 Flush（约 4KiB 缓冲），以便实时可见且进程内 `Console.SetError` 测试可观测
- `--env`：Windows 环境块键大小写不敏感，JSON 保留进程块里的**原始键名**（常见 `Path` 而非 `PATH`）；排序按 Ordinal 比较原始键名。Unix 常见 `PATH`
- 墙钟计时用 `Stopwatch`，含进程创建开销
- 子进程 stdin 继承；stdout/stderr 重定向
- `--env` 可能含秘密，文档与测试不得把真实密钥写进仓库

## 6. 非目标

- ❌ 不做多轮计时、预热、百分位、资源采集（那是 **timex**）
- ❌ 不做失败重试与退避（那是 **retryx**）
- ❌ 不做环境查询/列出/`--target user|machine`（那是 **envx**）；不改 envx
- ❌ 不写快照文件、不 diff 两份环境（那是 **driftx**）
- ❌ 不加载 `.env`、不 set/unset、不清理 env 再跑、不做环境隔离 / 沙箱
- ❌ 不做 replay / 按记录重跑
- ❌ 不做 pack zip / 红acted 打包
- ❌ 不做进程树、文件触及、网络溯源（完整飞行记录器；v0.4+ 再议）
- ❌ 不做 shell 解析（不走 `cmd /c` 或 `sh -c` 包裹，除非用户把它们写在 `--` 之后）
- ❌ 不做默认把子进程输出回放到 runx **stdout**（会破坏报告与 `--json`）；`--tee` 只转发到 **stderr**
- ❌ 人类轨默认不打印环境整表（避免刷屏与泄密）
- ❌ 截至 v0.3 不做 stdin 命令批处理、不做 JSONL
- ❌ 不改 timex / retryx / envx 的行为或文档契约

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 参数解析 | 2.0.10 | 手写解析 | 全仓统一版本 | ✅ |
| System.Diagnostics.Process | 子进程创建与管理 | BCL 内置 | — | .NET 标准库，跨平台 | ✅ |
| System.Diagnostics.Stopwatch | 墙钟计时 | BCL 内置 | DateTime | 不受系统时钟调整影响 | ✅ |
| System.Environment | 读取当前进程环境块 | BCL 内置 | ProcessStartInfo.Environment | 与默认继承块同源；不走 user/machine | ✅ |
| System.Text.Json 源生成 | `--json` envelope | BCL 内置 | Newtonsoft | conventions §9.1 强制源生成 | ✅ |

无需额外第三方包。测试阶段依赖（xUnit + coverlet）不入发布物。时长解析在本工具内实现（不抽共享库；尚未满足「三个工具同一原因一起变」）。

## 8. AOT 发布配置

csproj 采用 [conventions.md §9.2](../conventions.md) 标准模板（`PublishAot` + `InvariantGlobalization` + `StripSymbols`）。AOT 不支持交叉编译，各 RID 在对应平台编译（CI 矩阵见 conventions §11）。

| RID | 产物命名 |
|-----|----------|
| `win-x64` | `runx.exe` |
| `linux-x64` / `osx-arm64` | `runx` |

体积预算 <15MB，冷启动预算 <100ms。`JsonOut.ToolVersion` 与 csproj `<Version>` 必须同为 `0.3.1`。不覆盖 `runx-v0.3.0`。

## 9. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Runx/` + `tests/Runx.Tests/`
- 分层（conventions §14）：`Program.cs` 纯入口 + `Cli/` + `Cli/Commands/` + `Core/` + `Output/` + `Docs/`；`namespace Runx;`；目录不映射命名空间
- `DurationParser`、`RunReport` 格式化为纯函数；`CommandRunner` 与 `EnvironmentSnapshot` 是 I/O（文件系统 + 进程 + 时钟 + 环境块），测试必须真 spawn / 真读环境
- 命令级覆盖人类轨与 `--json`；`--help` 四条示例各有对应测试
- 必测（保留 v0.1 / v0.2）：
  - Windows vs Unix 启动夹具（`cmd /c` vs `/bin/sh -c`）
  - `--out` 同时接受 `/` 与 `\`（Windows）
  - 捕获字节与落盘文件长度一致；换行计入字节（不把 CRLF 规范化后再计数）
  - 子进程非 0 → runx 退出 1，JSON `exit_code` 为真实码（不透传）
  - 找不到命令 → 4；非法 timeout → 3；缺 `--` → 2
  - 单段超大与累计溢出的 `--timeout` → `invalid_duration` / 3，且 `--json` 仍有 envelope（`result` 为 null）；`0s` 仍为非法正时长
  - `--timeout` 短于 sleep 夹具 → 124，进程树被杀
  - `--dry-run` 不 spawn、不创建 `--out`
  - `--json` stdout 可解析且不被子进程输出污染
  - `--tee`：stderr 含子进程输出，stdout 仍是报告；`--json --tee` envelope 可解析；`--tee --out` 落盘字节与计数一致；无 `--tee` 时 echo 用例 stderr 仍空
  - 无 `--env` 的 `--json`：`result` **没有** `env` 属性
  - `--env --json`：`env` 为对象；含 PATH 类键（`PATH` / `Path` 大小写不敏感）；键数组 Ordinal 有序；可用测试进程内自设夹具键做正确性，**不断言机器上的秘密值**
  - 人类轨 `--env`：stdout 不含夹具值；`-v --env` 含键数量；`-q --env` 仍只退出码
  - `--dry-run --env --json` 仍带 `env`（将继承、未 spawn）
- 交叉点（最小）：`scripts/smoke.ps1` 的 runx 段把版本断言升到 `0.3.1` 并追加单段超大 / 累计溢出 `--timeout`；`README.md` 只改 runx 行。`XUtils.slnx` 与 `.github/workflows/release-dotnet.yml` 的 `runx-v*` 已覆盖，不改。不改 timex / retryx / envx，不改公共框架。

## 10. v0.3.1 交付状态（本版补丁）

- 无新 flag、无新退出码、无新 error.code、不改依赖、不升 minor。csproj `<Version>` 与 `JsonOut.ToolVersion` 均为 `0.3.1`。`-V/--version` 输出 `runx 0.3.1`。
- `--timeout` 单段超大，或各段合法但累计超出 `TimeSpan`，均为 `invalid_duration`，退出码 **3**；`--json` 仍给出 envelope（`result` 为 `null`）。溢出只在 `DurationParser` 内把 `OverflowException` 收成 `RunxException`，入口不做 catch-all。
- 正时长规则不变：`0s` / `0ms` / 负值仍是 `invalid_duration`。
- 独立附注标签 `runx-v0.3.1`。不覆盖 `runx-v0.3.0`。
