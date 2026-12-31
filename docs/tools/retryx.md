# retryx — 命令重试执行器

> 状态：v0.5.0 区分策略结果与命令退出码 · 技术栈：Go · 版本目标：0.5.0

## v0.5.0 策略结果与命令退出码

脚本需要同时判断「任务是否通过」和「最后一次命令返回什么」。[recur 的条件和报告](https://github.com/dbohdan/recur) 分别记录条件结果和各次退出码。Retryx 沿用现有 `ok`、`result.final_exit_code` 和 `result.history[].exit_code` 表达这两个结果，保留直接运行命令的简单用法，不增加表达式语言或兼容开关。

每次执行完成后，按以下顺序判定。总超时和外部取消另见 §8。

1. `--fail-on-exit` 命中立即失败，优先于所有重试条件。
2. `--retry-on-stderr` 命中，或非零退出码符合重试范围时，继续尝试。次数耗尽则失败。
3. 其余情况下，退出码 0 表示成功。非零退出码表示失败且无需再试，报告 `not_retryable`，即使这次恰好用完次数也一样。

策略失败时，Retryx 透传命令的非零码。命令返回 0 时，Retryx 自身改为退出 1。这样 shell 的条件执行和 JSON 的 `ok` 一致，历史仍能区分「命令报错」和「命令正常退出但未通过策略」。旧版在后者会退出 0，脚本升级后应检查失败分支。

## v0.4.3 时长校验

`--delay`、`--max-delay`、`--timeout`、`--timeout-total` 及其短选项按 §3.2 的默认值和 Go 时长语法处理。每次提供的值都必须有效。重复指定合法值时沿用最后一个。显式空串（含等号后留空和独立空参数）、纯空白、格式错误、溢出或负时长均在查找命令前返回 3，JSON 为 `invalid_input` 且 `result=null`。选项末尾缺值或紧跟分隔符 `--` 返回 2（`usage_error`）。分隔符后的参数原样传递。`--retry-on-stderr` 的空串仍表示关闭匹配。

本机对照 WSL 的 uutils coreutils 0.10.0。运行 `timeout 1s true` 和 `timeout 0 true` 均无输出且返回 0，`timeout 0.1s sleep 1` 返回 124，`timeout '' true` 和 `timeout 1z true` 均诊断错误并返回 125。Retryx 同样区分零和空串，保留 Go 的毫秒和组合单位，以及本工具的输入错误码 3。验收用自建命令记录启动次数，非法输入必须为零次，显式零值和省略选项分别验证间隔与重试。

## v0.4.3 取消报告

Retryx 收到中断或终止信号时，`--json` 保留完整结果，并在 `error` 中返回 `interrupted` 和中文取消说明。按实际取消事件判定，详见 §8.4。保留原有退出码、进程隔离、信号转发和超时规则。

## v0.4.2 日常使用

根帮助首例为 `retryx -- hostname`。确认 hostname 可用后查看主机名。失败会重新执行命令，只重试能安全重复的操作。未知选项、缺值和无效选项值在标准错误中用中文说明。保留原有机器错误消息、默认结果、退出码和参数语义。

## v0.4.1 依赖维护范围

沿用既有完整能力与 CLI、JSON 字段、退出码及默认行为。共享模块升级为 x/net v0.62.0、x/text v0.43.0、x/sys v0.49.0，本工具仅把实际链接的依赖计为运行依赖。

本工具 Windows 实际链接 x/sys/windows v0.49.0；Linux 不链接这三项变化模块。共享模块图不等于产品运行依赖。
> 负责人：xutils-go 线 · 日期：2026-11-24
> retryx 位于Go单module，当前v0.4.1完整包包含任务帮助、三shell补全、进程取消/隔离与历史资源边界修复；保留三退避策略、选择重试、双超时、种子、输出及stdin一次性语义。

## 1. 一句话定位

命令失败时按指定间隔重试，成功、达到次数上限或超时后结束。支持固定、线性和指数退避，以及按退出码或错误输出决定是否重试。默认直接显示命令输出；`--json` 将命令输出送到 stderr，并在 stdout 返回重试结果。

本文面向维护者，记录命令行为、限制和验收要求。日常用法见 `retryx -h`。被执行命令可能修改文件或产生其他副作用；retryx 不撤销这些操作，重复执行前应确认命令适合重试。

核心边界（防止功能膨胀）：

- 只做"重试调度"，不做条件表达式引擎（那是 Starlark/recur 的领域，§6）。
- 不缓冲命令输出（默认透传，`--json` 时 stdout 重定向至 stderr，§5）。
- 不做并行命令执行——一次只运行一个命令实例。
- 不做 stdin 重放（延后，§10）。

## 2. 对标工具

| 工具 | 语言 | 核心能力 | retryx 取舍 |
|------|------|----------|-------------|
| kadwanev/retry | Bash | `-t tries`, `-s sleep`, `-m min`, `-x max`，指数退避，透传退出码 | 采纳透传退出码与指数退避；不采纳 Bash-only 限制 |
| tirsen/retry-cli | Node.js | `-n retries`, `-f factor`, `-t min-timeout`, `--randomize` | 采纳因子概念（`--backoff-factor`）；不采纳 Node.js 依赖 |
| demoray/retry-cli | Rust | `--attempts`, `--min-duration`, `--max-duration`, `--jitter(0~1)`, `--factor` | 采纳 jitter 理念；简化为 bool 开关（±25%）而非连续参数 |
| dbohdan/recur | Go | `-a attempts`, `-b backoff`, `-d delay`, `-j jitter`, `-m max-delay`, `-t timeout`, `-c condition`，JSON report，环境变量注入 | **最接近对标**：采纳三退避策略、环境变量注入、JSON report；不采纳 `--condition`（Starlark 引擎过重，§6） |
| curl `--retry` | C | `--retry N`, `--retry-delay`, `--retry-max-time`, `--max-time` | 采纳双超时模型（单次 + 全局） |
| Ansible `retries/delay/until` | Python | 常数延迟 + 条件表达式 | 仅参考概念，不采纳 YAML DSL |
| K8s PodFailurePolicy | — | `onExitCodes` In/NotIn 白名单/黑名单 | 采纳退出码白名单/黑名单设计（`--retry-on-exit` / `--fail-on-exit`） |
| Polly (.NET) | C# | Constant/Linear/Exponential 三策略，`UseJitter(±25%)`，`ShouldHandle` 谓词，`MaxDelay` | 采纳三策略命名与 ±25% jitter 幅度 |

## 3. 命令面

```
retryx [选项] -- 命令 [命令参数...]
```

入口形态论证（conventions §1.1）：retryx 只有一个核心动作——"重试执行命令"，没有相互独立的操作或工作流，故采用**平坦式**（无子命令），命令名即动词。`command` 字段恒等于工具名 `retryx`（对齐 sizex/timex 平坦式惯例，§4.1）。

`--` 分隔符**强制要求**：retryx 的选项与被执行命令的参数必须用 `--` 分隔（conventions §1.1"传递外部命令一律使用 `--` 分隔"），否则命令参数会被 pflag 误解析为 retryx 选项。缺少 `--` 且无可执行命令 → 用法错误（退出码 2）。

### 3.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| **v0.1（已发布）** | 三退避策略、jitter、双超时、退出码白/黑名单、stderr 模式匹配、JSON 报告、环境变量注入；Unix 进程组终止；Windows 仅 Kill 直接子进程 | `retryx-v0.1.0` |
| v0.2（已发布） | Windows 超时/信号时用 Job Object 终止**整个进程树**（`CreateJobObject` + `AssignProcessToJobObject` + `TerminateJobObject`）。Unix 继续进程组。不改退避策略，不加 `--condition` / stdin 重放 / Fibonacci | 已发布 `retryx-v0.2.0`（本补丁不覆盖） |
| **v0.2.1（已发布）** | 无新 flag。单次 `--timeout` 在进程恢复执行后才起算；夹具原子发布 pidfile，测试在有界时间内区分未发布与进程树未回收 | `retryx-v0.2.1` |
| **v0.2.2（已发布）** | 无新 flag。`--retry-on-stderr` 单行匹配上限 1 MiB：不超过上限的完整行仍按 Go RE2 匹配；超长行完整透传但不匹配，丢弃该行缓存后后续正常行继续匹配。不停止读 stderr，也不关闭读端 | `retryx-v0.2.2` |
| **v0.2.3（已发布）** | 无新 flag。LookPath 仅 `exec.ErrNotFound`（PATH 未命中）与 `fs.ErrNotExist`（显式路径不存在）记 127 `command_not_found` 且不进入重试；`exec.ErrDot` 维持 127 且不重试。其余 LookPath 错误（Unix 上含分隔符路径不可执行或为目录）进入尝试循环，Start 失败得到 126 并进入重试判定。Windows 行为不变 | 稳定化补丁，不扩命令面 |
| **v0.3.0（已发布）** | `--seed <uint64>`：显式诊断种子，默认仍随机。必须与 `--jitter` 同用；缺值、重复、非法、溢出或未启用 jitter 在启动子进程前退出 2。每次运行独立 `PCG(seed, 0)`，不改全局随机状态。决定重试的间隔只抽样一次并缓存完整 `DelayBreakdown`，失败预告、sleep、verbose 与 `history.delay_before_ms` 同源。不新增 JSON 字段 | 同一种子多实例会削弱并发打散。不做 stdin 重放、缓冲、条件引擎、进程树重构 |
| **v0.3.1（兼容补丁）** | Windows 显式路径指向已存在目录或非可执行普通文件时，即使 LookPath 返回 ErrNotExist/ErrNotFound，仍由 Start 判定 126 并参与重试。仅对含路径分隔符或卷名的明确路径在原错误为不存在时核实对象；PATH 未命中、真正不存在与 ErrDot 保持 127。不增加 flag、JSON 字段或新进程后端。补齐指定优化产物的双平台专属验收 | 原始 v0.3.0 失败与旧附注标签保留；完整 module test/vet、发布黑盒/五帮助例/杀树/超长 stderr/smoke 及 Linux race 为必需门禁 |
| 未来候选（无版本承诺） | `--condition` 表达式、stdin 重放、输出缓冲、Fibonacci 退避 | 见 §10 |

### 3.1 全局 flag（继承全局契约）

保留 flag 语义严格遵循 conventions §1.2，长 flag 一律 kebab-case，不改义。

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `RetryReport` struct（§7 双轨同源） |
| `-q, --quiet` | 只输出结果本身：抑制 stderr 上的 `retryx:` 前缀进度信息（尝试号、延迟倒计时），仅保留最终结果；命令自身 stdout/stderr 仍透传；**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式，向 **stderr** 输出每次尝试的计时、退避计算细节（基础延迟 × 因子 = 实际延迟，jitter 扰动值）；支持叠加 `-vv`，追加子进程 PID、环境变量注入详情 |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用（conventions §3.3） |
| `-h, --help` | 帮助，含 ≥2 条真实可运行示例（§3.4，示例即契约） |
| `-V, --version` | 版本，输出 `retryx 0.5.0`（格式 `<tool> <semver>`，conventions §1.2） |

**不提供 `--dry-run`**：retryx 本身不修改系统状态（只调度命令执行），命令的副作用由命令自身负责；`--dry-run` 对调度器无意义、不实现。

### 3.2 工具选项

| 选项 | 短 | 类型 | 默认 | 说明 |
|------|-----|------|------|------|
| `--max-attempts <N>` | `-n` | int | `3` | 最大尝试次数（含首次执行）；`N < 1` → 用法错误（退出码 2） |
| `--delay <duration>` | `-d` | duration | `1s` | 基础延迟，Go duration 格式（`500ms`、`2s`、`1m30s`）；非法格式 → 输入无效（退出码 3） |
| `--backoff <strategy>` | `-b` | string | `constant` | 退避策略：`constant` / `linear` / `exponential`；非法值 → 用法错误（退出码 2） |
| `--backoff-factor <F>` | | float | `2.0` | 指数退避因子（仅 `--backoff exponential` 时有效）；`F < 1.0` → 用法错误（退出码 2） |
| `--max-delay <duration>` | `-m` | duration | `0`（无上限） | 单次延迟封顶；`0` 表示不封顶 |
| `--jitter` | `-j` | bool | `false` | 开启随机抖动：在实际延迟基础上施加 ±25% 均匀扰动 |
| `--seed <N>` | | uint64 | （未设置，仍随机） | 诊断用十进制种子。`0` 有效。必须与 `--jitter` 同用。缺省不固定种子。同一种子多实例会削弱并发打散。见 §3.3.1 |
| `--timeout <duration>` | `-t` | duration | `0`（无超时） | 单次尝试超时；超时后终止子进程，该次退出码视为 `124`；`0` 表示不超时 |
| `--timeout-total <duration>` | | duration | `0`（无超时） | 全局超时（所有尝试 + 所有延迟总和）；超时后立即终止当前子进程并结束重试循环，退出码 `124` |
| `--retry-on-exit <codes>` | | []int | （空=非零全重试） | 用逗号分隔退出码，如 `1,2,3`。仅筛选非零退出码。允许填写 `0`，但它本身不触发重试。仅填 `0` 时，没有非零码能通过此筛选 |
| `--fail-on-exit <codes>` | | []int | （空） | 逗号分隔。命中立即失败，包括 `0`。优先于退出码重试和 stderr 匹配 |
| `--retry-on-stderr <regex>` | | string | （空） | stderr 的完整行匹配该正则时触发重试（即使退出码为 0）；正则为 Go RE2 语法；单行匹配上限 1 MiB（超过的行透传但不匹配，见 §8.5）；空字符串表示不启用 |

**选项优先级与冲突裁决**：

- `--retry-on-exit` 与 `--fail-on-exit` 同现时：先检查 `--fail-on-exit`（黑名单优先），命中则立即终止；未命中再检查 `--retry-on-exit`（白名单）。
- `--retry-on-stderr` 与退出码判定**独立**：退出码判定为"可重试"时直接重试，无需检查 stderr；退出码判定为"不可重试"（成功或不在白名单中）但 stderr 匹配时，仍触发重试。即：`should_retry = exit_code_retryable OR stderr_matched`（但 `fail_on_exit` 一票否决）。
- `--timeout-total` 耗尽时无论当前尝试状态，一律终止（优先级高于 `--max-attempts`）。

### 3.3 退避公式

```
attempt_delay(n) = min(max_delay, base_delay × factor(n)) + jitter_offset

factor(n):
  constant:    1                          （每次延迟相同）
  linear:      n                          （第 n 次重试，1-based）
  exponential: backoff_factor^(n-1)       （首次重试 factor=1，第二次=factor，第三次=factor²…）

jitter_offset（--jitter 开启时）: computed_delay × uniform_random(-0.25, +0.25)
jitter_offset（--jitter 关闭时）: 0

约束：
- max_delay = 0 时不封顶（computed_delay 原样使用）
- 最终 attempt_delay ≥ 0（jitter 可能使延迟略低于计算值，但不会为负）
- n 从 1 开始计数（首次重试的 n=1）
```

示例（`--delay 1s --backoff exponential --backoff-factor 2 --max-delay 30s`）：

| 重试次序 n | factor(n) | 计算延迟 | 封顶后 | +jitter 范围 |
|------------|-----------|----------|--------|--------------|
| 1 | 2⁰=1 | 1s | 1s | 0.75s ~ 1.25s |
| 2 | 2¹=2 | 2s | 2s | 1.5s ~ 2.5s |
| 3 | 2²=4 | 4s | 4s | 3s ~ 5s |
| 4 | 2³=8 | 8s | 8s | 6s ~ 10s |
| 5 | 2⁴=16 | 16s | 16s | 12s ~ 20s |
| 6 | 2⁵=32 | 32s | **30s** | 22.5s ~ 37.5s→**30s** |

### 3.3.1 诊断种子与计划延迟同源

`--seed` 只用于诊断复现，**不是**默认路径。未给出时不固定种子，jitter 仍每次随机。无论是否指定种子，v0.3.0 起每个决定重试的间隔都只抽样一次：失败预告与随后的 sleep 不再各抽一次。

| 规则 | 契约 |
|------|------|
| 语法 | 只接受十进制 `uint64`。`0` 有效，上限 `18446744073709551615`。不接受正负号、小数、科学计数、十六进制、二进制、空串或空白 |
| 组合 | 必须同时启用 `--jitter` |
| 拒绝时机 | 缺值、重复指定、非法、溢出，或给出了 `--seed` 但未启用 `--jitter`：退出码 **2**（`usage_error`）。在 `LookPath` 与启动子进程之前拒绝 |
| PRNG | 每次运行单独构造 `math/rand/v2` 源，映射固定为 `PCG(seed, 0)`，即 `rand.New(rand.NewPCG(seed, 0))`。不读取、不改写全局随机状态 |
| 抽样 | 每个**决定重试**的间隔只调用一次 `ComputeDelay`，并缓存完整 `DelayBreakdown`。失败预告（`retrying in`）、随后的 `sleep`、`-v` 退避细节、以及下一次尝试的 `history.delay_before_ms` 共用这一份。禁止为预告再抽样一次 |
| 不抽样 | 成功、`--fail-on-exit`、白名单未命中、或已达 `--max-attempts` 因而不再重试时，该间隔不调用 `ComputeDelay` |
| 输出模式 | `-q` / `--json` / `-v` / `-vv` 只改变是否打印，不改变抽样次数或计划延迟 |
| 相同意味着 | 相同种子、相同退避参数、相同重试前缀（同样多次「决定重试」）时，计划延迟序列相同 |
| 不保证 | 墙钟耗时、命令本身的结果、超时或信号打断之后的尝试次数 |
| JSON | **不**新增字段，也不把种子写入 envelope。`version` 仍是工具版本 |

jitter 的产品目的仍是打散并发重试。多个实例如果共用同一个 `--seed`，会走出同一条抖动序列，打散效果变弱。诊断时再显式传入；生产并发不要共享种子。

### 3.4 历史五例契约（保留回归；当前帮助见v0.4任务设计）

以下五条示例真实可运行。**契约是命令行、输出结构与退出码**——未指定 `--seed` 时计时数值为示意值，测试断言结构与退出码而非精确毫秒。指定 `--seed` 的示例保证计划延迟可复现，测试比较同一重试前缀的两次运行，不把墙钟写死。

示例 1 — 基础重试（默认 3 次、常数延迟 1s）：

```bash
retryx -- curl -sf https://example.com/health
# → 命令 stdout/stderr: 透传
# → stderr（retryx 进度）: retryx: attempt 1/3 failed (exit 7), retrying in 1s...
#                            retryx: attempt 2/3 failed (exit 7), retrying in 1s...
#                            retryx: attempt 3/3 succeeded
# → 退出码: 0（任一次成功即 0）
```

示例 2 — 指数退避 + jitter + 单次超时：

```bash
retryx --max-attempts 5 --delay 2s --backoff exponential --jitter --timeout 30s -- npm run build
# → 退避序列: ~2s, ~4s, ~8s, ~16s（±25% jitter）
# → 单次超时 30s，超时退出码视为 124 并继续重试
# → 成功退出 0，耗尽时透传最后一次非零码
```

示例 3 — 退出码白名单 + 全局超时：

```bash
retryx --retry-on-exit 1,126 --timeout-total 60s -- ./flaky-script.sh
# → 仅退出码 1 或 126 触发重试。0 成功，其余非零码立即失败，报告 not_retryable
# → 全局 60s 超时后无论状态立即终止，退出码 124
```

示例 4 — JSON 机器轨：

```bash
retryx --json --max-attempts 2 --delay 500ms -- false
# → stdout（单个 JSON envelope）:
# {"tool":"retryx","version":"0.5.0","command":"retryx","ok":false,
#  "result":{"attempts_used":2,"attempts_max":2,"final_exit_code":1,
#            "total_duration_ms":550.2,"backoff":"constant",
#            "history":[{"attempt":1,"exit_code":1,"duration_ms":5.1,"delay_before_ms":0,"timed_out":false},
#                       {"attempt":2,"exit_code":1,"duration_ms":4.8,"delay_before_ms":500.0,"timed_out":false}]},
#  "error":{"code":"retries_exhausted","message":"2 attempts exhausted, last exit code: 1"}}
# → stderr: (命令自身输出重定向至 stderr)
# → 退出码: 1（透传最后一次命令退出码）
```

示例 5 — 诊断种子（必须与 `--jitter` 同用；默认同进程仍随机）：

```bash
retryx --jitter --seed 1 --max-attempts 3 --delay 200ms -- false
# → 计划延迟由 PCG(1, 0) 决定；相同种子、参数与重试前缀再次运行，delay_before_ms 相同
# → 同一种子的多个实例会削弱并发打散
# → 退出码: 1（透传最后一次命令退出码）
```

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。retryx 是平坦式工具，`command` 恒等于工具名 `retryx`（对齐 sizex/timex 惯例）。

成功示例（命令在第二次尝试成功）：

```json
{
  "tool": "retryx",
  "version": "0.5.0",
  "command": "retryx",
  "ok": true,
  "result": {
    "attempts_used": 2,
    "attempts_max": 3,
    "final_exit_code": 0,
    "total_duration_ms": 3250.5,
    "backoff": "exponential",
    "history": [
      {
        "attempt": 1,
        "exit_code": 1,
        "duration_ms": 1200.3,
        "delay_before_ms": 0,
        "timed_out": false
      },
      {
        "attempt": 2,
        "exit_code": 0,
        "duration_ms": 1050.2,
        "delay_before_ms": 1000.0,
        "timed_out": false
      }
    ]
  },
  "error": null
}
```

出错示例一 —— 重试耗尽（`ok=false`，`result` 保留完整历史）：

```json
{
  "tool": "retryx",
  "version": "0.5.0",
  "command": "retryx",
  "ok": false,
  "result": {
    "attempts_used": 3,
    "attempts_max": 3,
    "final_exit_code": 1,
    "total_duration_ms": 7500.8,
    "backoff": "constant",
    "history": [
      {"attempt": 1, "exit_code": 1, "duration_ms": 500.1, "delay_before_ms": 0, "timed_out": false},
      {"attempt": 2, "exit_code": 1, "duration_ms": 498.7, "delay_before_ms": 1000.0, "timed_out": false},
      {"attempt": 3, "exit_code": 1, "duration_ms": 501.3, "delay_before_ms": 1000.0, "timed_out": false}
    ]
  },
  "error": {"code": "retries_exhausted", "message": "3 attempts exhausted, last exit code: 1"}
}
```

出错示例二 —— 全局超时（退出码 124）：

```json
{
  "tool": "retryx",
  "version": "0.5.0",
  "command": "retryx",
  "ok": false,
  "result": {
    "attempts_used": 2,
    "attempts_max": 5,
    "final_exit_code": 124,
    "total_duration_ms": 60001.2,
    "backoff": "exponential",
    "history": [
      {"attempt": 1, "exit_code": 1, "duration_ms": 30000.5, "delay_before_ms": 0, "timed_out": true},
      {"attempt": 2, "exit_code": 124, "duration_ms": 29000.7, "delay_before_ms": 1000.0, "timed_out": true}
    ]
  },
  "error": {"code": "timeout", "message": "total timeout 60s exceeded after 2 attempts"}
}
```

出错示例三 —— 命令未找到（退出码 127）：

```json
{
  "tool": "retryx",
  "version": "0.5.0",
  "command": "retryx",
  "ok": false,
  "result": null,
  "error": {"code": "command_not_found", "message": "executable not found: nonexist-cmd"}
}
```

出错示例四 —— 用法错误（退出码 2）/ 输入无效（退出码 3），`result` 均为 `null`，`error.code` 分别为 `usage_error` / `invalid_input`。

### 4.2 result schema

`result` 对象：

| 字段 | 类型 | 可空/默认 | 说明 |
|------|------|-----------|------|
| `attempts_used` | integer | 非空 | 实际执行的尝试次数 |
| `attempts_max` | integer | 非空 | `--max-attempts` 配置值 |
| `final_exit_code` | integer | 非空 | 最后一次尝试的退出码（单次超时为 124）。尚无尝试时使用调度器的退出码 |
| `total_duration_ms` | float | 非空 | 从首次尝试开始到最后一次尝试结束的总耗时（含所有延迟），单位毫秒 |
| `backoff` | string | 非空 | 使用的退避策略名：`"constant"` / `"linear"` / `"exponential"` |
| `history` | array | 非空 | 每次尝试的记录，元素 schema 见下表 |

`history[]` 元素：

| 字段 | 类型 | 可空/默认 | 说明 |
|------|------|-----------|------|
| `attempt` | integer | 非空 | 尝试序号（1-based） |
| `exit_code` | integer | 非空 | 该次命令退出码（超时终止为 124） |
| `duration_ms` | float | 非空 | 该次命令执行耗时（不含延迟），单位毫秒 |
| `delay_before_ms` | float | 非空 | 该次尝试前的等待延迟（首次恒为 0），单位毫秒 |
| `timed_out` | bool | 非空 | 该次是否因 `--timeout` 超时被终止 |

### 4.3 错误码（error.code）

| error.code | 退出码 | 触发场景 |
|------------|--------|----------|
| `retries_exhausted` | 透传末次非零码，末次为 0 时退出 1 | 仍符合重试条件，但已用完尝试次数 |
| `not_retryable` | 透传非零码 | 非零码不在 `--retry-on-exit` 范围内，且没有命中停止规则或 stderr 重试规则 |
| `timeout` | 124 | `--timeout-total` 全局超时触发 |
| `interrupted` | 130 或 143 | Retryx 收到中断或终止信号，或调用方取消调度 |
| `command_not_found` | 127 | PATH 未命中（`exec.ErrNotFound`）、显式路径不存在（`fs.ErrNotExist`），或 `exec.ErrDot`。不可执行与目录不是此码 |
| `usage_error` | 2 | flag 解析失败、非法选项组合、`--max-attempts < 1`、`--seed` 缺值/重复/非法/溢出或未与 `--jitter` 同用 |
| `invalid_input` | 3 | duration 格式非法、正则表达式编译失败 |
| `fail_on_triggered` | 透传非零码，命中 0 时退出 1 | `--fail-on-exit` 命中，立即失败 |
| `resource_error` | 1 | 历史或完整JSON私有存储创建/写入/读取失败，停止后续尝试，不输出截断业务报告 |

## 5. 双轨输出规则

### 5.1 stdout/stderr 职责分离

retryx 的 stdout/stderr 处理比纯计算工具复杂——存在**三方输出**：retryx 自身信息、命令的 stdout、命令的 stderr。裁决如下：

**人类轨（默认，无 `--json`）**：

| 输出源 | 目标 | 说明 |
|--------|------|------|
| 命令 stdout | retryx 的 stdout（直接透传） | 管道友好，`retryx -- cmd \| grep pattern` 正常工作 |
| 命令 stderr | retryx 的 stderr（直接透传） | 命令错误信息与 retryx 进度信息共享 stderr |
| retryx 进度 | stderr，带 `retryx:` 前缀 | 如 `retryx: attempt 1/3 failed (exit 1), retrying in 1s...` |

**机器轨（`--json`）**：

| 输出源 | 目标 | 说明 |
|--------|------|------|
| JSON envelope | retryx 的 **stdout** | stdout 只放结果数据（conventions §3.1） |
| 命令 stdout | retryx 的 **stderr**（重定向） | 避免命令输出与 JSON envelope 混合污染 stdout |
| 命令 stderr | retryx 的 stderr（透传） | 不变 |
| retryx 进度 | **抑制**（`--json` 隐含 quiet） | JSON envelope 已包含完整历史，无需重复进度 |

**`-q/--quiet` 模式**：抑制 stderr 上的 `retryx:` 前缀进度信息，命令自身 stdout/stderr 透传不受影响。

### 5.2 退出码透传规则

| 场景 | retryx 退出码 |
|------|---------------|
| 命令退出 0，未命中 `--fail-on-exit` 或 stderr 重试规则 | **0**（成功，立即停止） |
| 重试耗尽或 `--fail-on-exit` 命中 | **透传末次非零码，末次为 0 时退出 1** |
| 非零码不在重试范围且未命中其他规则 | **透传该次命令退出码** |
| `--timeout-total` 全局超时 | **124** |
| 最后一次单次 `--timeout` 超时且重试耗尽 | **124** |
| 找到但无法启动 | **126**（进入重试判定；耗尽或不再重试时透传 126） |
| 命令未找到 | **127** |
| retryx 自身用法/输入错误 | **2** 或 **3** |

Unix 直接子进程因信号终止时，Retryx 沿用 Go 返回的 `-1` 记录本轮并判定重试，不合成 `128 + 信号编号`。若最终以 `-1` 退出，Shell 看到 255。Retryx 自身处理取消时走 `interrupted` 分支。`--retry-on-exit` 和 `--fail-on-exit` 仅接受 0 到 255，既不能指定 `-1`，也不能指定 Windows 超出此范围的状态码。匹配时保留完整数值。

## 6. 颜色处理

- 颜色仅用于人类轨的 `retryx:` 进度信息：尝试失败用**黄色**，成功用**绿色**，超时/致命错误用**红色**。
- 检测顺序：`--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用（conventions §3.3）。
- 不依赖颜色传达唯一信息——无色时进度信息内容完整，仅缺少 ANSI 着色。
- `--json` 模式不输出进度信息，颜色无关。

## 7. 环境变量

### 7.1 retryx 注入给子进程的环境变量

| 变量名 | 值 | 说明 |
|--------|-----|------|
| `RETRYX_ATTEMPT` | 当前尝试号（1-based 整数字符串） | 子进程可据此调整行为（如首次 warm-up、后续 aggressive） |
| `RETRYX_MAX_ATTEMPTS` | `--max-attempts` 值（整数字符串） | 子进程可知晓总预算 |

注入方式：在子进程的环境中**追加/覆盖**这两个变量，其余环境继承 retryx 自身环境（透传 `os.Environ()`）。

### 7.2 retryx 尊重的环境变量

| 变量名 | 说明 |
|--------|------|
| `NO_COLOR` | 非空时禁用颜色（conventions §3.3） |

## 8. 错误处理策略

`--seed` 的缺值、重复、非法、溢出，以及未同时启用 `--jitter`，都在 `exec.LookPath` 与启动子进程之前拒绝（退出码 2）。计划延迟的单次抽样见 §3.3.1，与下面的进程错误分类无关。

### 8.1 命令未找到

- 启动子进程前使用 `exec.LookPath` 检查可执行文件是否存在。
- 仅 `exec.ErrNotFound`（PATH 搜索未命中）或 `fs.ErrNotExist`（显式路径不存在）→ 立即报错，**不进入重试循环**（重试也不会有不同结果），退出码 127，`error.code` 为 `command_not_found`。
- `exec.ErrDot` 维持既有处理：同样 127、`command_not_found`、不进入重试，也不改用 LookPath 返回的路径。

### 8.2 子进程启动失败

- 其余 LookPath 错误不记 127。Unix 上含分隔符的路径不可执行时为 `EACCES` 或 `fs.ErrPermission`，目录为 `EISDIR`。此时使用调用方给出的路径进入尝试循环。
- `exec.Command.Start()` 返回错误（如权限不足、文件非可执行格式、目标是目录）→ 视为命令退出码 126（shell 惯例：found but not executable），进入重试判定。`--retry-on-exit 126` 会再次尝试。JSON 的 `error.code` 不得是 `command_not_found`。
- v0.3.1：Windows 的 LookPath 对显式已存在目录或无可执行扩展名普通文件也可能返回 fs.ErrNotExist/exec.ErrNotFound。仅在明确路径（含分隔符或卷名）且原错误为不存在时用 os.Stat 核实；对象确实存在则交给 Start，得到 126 并进入重试。真正不存在、PATH 未命中与 exec.ErrDot 保持 127，不尝试执行当前目录的同名裸命令。

### 8.3 超时终止

- 单次 `--timeout`：子进程已挂入进程树并恢复执行之后才开始计时（`RunRequest.Timeout`）。Windows 上 `CREATE_SUSPENDED`、加入 Job、恢复进程的窗口**不计入**该预算，避免进程尚未运行即被判 124。超时后终止**整个进程树**（§9），标记 `timed_out=true`，该次退出码视为 124，继续重试判定。父 context 若已到期（全局超时或取消），仍立即终止，不另开更长的单次预算。
- 全局 `--timeout-total`：从调度开始计算（含延迟与上述挂起窗口），超时后终止当前进程树并**跳出重试循环**，最终退出码 124。

### 8.4 信号处理

- retryx 收到 SIGINT/SIGTERM 时：转发信号给当前**进程树**，等待退出，然后 retryx 自身以退出码 130（SIGINT）/ 143（SIGTERM）退出（shell 惯例）。Windows 上将 Ctrl+C 视为中断，用 Job Object 终止整树（无 POSIX 信号）。
- **不重试**信号终止（非命令逻辑失败）。
- 取消时 `ok=false`，`error.code="interrupted"`，`error.message` 用中文说明取消及已尝试次数。启动前取消时 `attempts_used=0`、`history=[]`。正在运行时取消，记录本次退出 130 或 143，`timed_out=false`。间隔中取消不追加尝试，`final_exit_code` 保留上一次尝试的退出码，Retryx 自身仍退出 130 或 143。
- 子命令自行退出 130 或 143 时，仍按重试策略处理。默认重试耗尽返回 `retries_exhausted`。总超时返回 `timeout` 和 124。验收分别覆盖运行中、开始前和间隔中取消，核对历史与实际启动次数，另以同码普通退出对照。

### 8.5 `--retry-on-stderr` 实现

- 子进程 stderr 同时写入调用方 stderr（实时透传）和一条 `io.Pipe`。匹配在单独的协程里读这条 pipe，**一直读到写端关闭**。不得在中途停止读取，也不得关闭读端：pipe 没有缓冲，停读会使后续写入堵住，子进程和 `cmd.Wait` 不再返回；关闭读端则会让子进程收到 broken pipe。
- 按行匹配。行界是 LF；匹配前去掉至多一个行尾 CR，与 `bufio.ScanLines` 一致。末尾没有换行的最后一段，只要没超长，仍然参与匹配。
- **单行匹配上限是 1 MiB**（1<<20 字节）。长度按去掉结尾 LF、并去掉至多一个行尾 CR 之后的内容计算。完整且不超过该上限的行用 Go RE2（`regexp.Match`）判断，语义与对这一整行做正则匹配相同。
- 超过 1 MiB 的行：剩余字节继续读完并原样透传，直到 LF 或 EOF，但**整行不参与匹配**。一旦判定超长，立刻丢弃该行已经缓存的匹配内容。下一行如果重新落在 1 MiB 以内，继续按同一规则匹配。
- 不靠加大 `bufio.Scanner` 的 token 上限来回避。Scanner 在超长 token 处会停止消费，pipe 随之堵死。
- 命令退出后综合判定：`should_retry = exit_code_retryable OR stderr_matched`（`fail_on_exit` 一票否决）。
- 正则编译失败（非法 RE2 语法）→ 输入无效（退出码 3），**在启动子进程前即校验**。

## 9. 平台差异（进程树终止）

子进程超时或被信号终止时，须确保子进程**及其派生的子进程树**全部被终止，避免孤儿进程。v0.2 起两端都杀整树。

| 平台 | 终止策略 | Go 实现 |
|------|----------|---------|
| Linux | 创建新进程组（`Setpgid`），kill 整个进程组 | `syscall.SysProcAttr{Setpgid: true}` + `syscall.Kill(-pgid, SIGKILL)` |
| macOS | 同 Linux（POSIX 进程组） | 同上 |
| Windows | 创建 Job Object，进程以 `CREATE_SUSPENDED` 启动后立刻 `AssignProcessToJobObject`，再恢复挂起进程；超时/信号时 `TerminateJobObject` | `golang.org/x/sys/windows`：`CreateJobObject` + `SetInformationJobObject(JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE)` + `AssignProcessToJobObject` + `Toolhelp32` + `ResumeThread`+ `TerminateJobObject` |

**v0.4 Windows裁决**：保留成熟x/sys/windows Job后端；挂起启动后加入私有Job，随后以官方Toolhelp32/ResumeThread恢复自己创建的进程。隔离/恢复失败终止尚未运行或已关联Job的进程并报告126，不再静默降级。单次超时从恢复后计时；正常结束仍关闭KILL_ON_JOB_CLOSE Job。

平台差异通过构建标签文件拆分（`process_unix.go` / `process_windows.go`），由 `core` 暴露统一接口。不改 waitx / runx / timex。

## 10. 非目标

- ❌ 不做 `--condition`（Starlark/CEL 表达式条件引擎）——引入脚本运行时过重，v0.1 起用 `--retry-on-exit` + `--retry-on-stderr` 覆盖主要场景（§3.2），完整条件表达式延后；**v0.3.0 仍不做**。
- ❌ 不做 `--hold-stdout` / `--hold-stderr`（输出缓冲后重放）——破坏管道实时性，透传即可。**v0.3.0 仍不做**。
- ❌ 不做 `--replay-stdin`（stdin 重放给每次尝试）——stdin 是流式一次性的，缓冲并重放需大量内存且语义复杂；**v0.3.0 仍不做**。
- ❌ 不做 `--reset`（退避重置：连续成功 N 次后重置退避计数器）——只有单次命令执行序列，无"连续成功"概念。
- ❌ 不做 `--fib`（Fibonacci 退避）——三种策略已覆盖主流需求；**v0.3.0 不改退避策略种类**。
- ✅ `--seed` 仅作显式诊断选项（v0.3.0，§3.3.1）。默认仍随机。同一种子多实例会得到相同抖动序列，削弱并发打散；这是使用者的取舍，不是默认行为。
- ❌ 不做进程树重构——v0.2 的 Windows Job Object / Unix 进程组保持原样，v0.3.0 不改终止路径。
- ❌ 不做 `--fail-script`（失败后执行回调脚本）——属编排系统职责，不是重试器的。
- ❌ 不做并行命令执行——retryx 的语义是"重试同一个命令"，非"并行跑多个命令"。
- ❌ 不做配置文件支持——所有参数通过 CLI flag 传入，保持单一调用姿势。
- ❌ 不做 stdin 批处理（`-` 读入多条命令）——一次只执行一条命令。
- 不生成 man 页，也不自动修改 Shell 配置。可单独使用 `--completion bash|zsh|pwsh` 生成补全脚本。

## 11. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架（六列硬格式）。Go 线"AOT 兼容性"列填 **N/A**。

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 参数解析（短/长 flag、`-vv` 计数） | v1.0.x（最新稳定） | 标准库 `flag`；Cobra | 复用 sizex 已引入的 pflag：retryx 需成对短/长 flag（`-n/--max-attempts`、`-d/--delay`、`-b/--backoff`、`-j/--jitter`、`-t/--timeout`）与 `-vv` 计数叠加，标准库 `flag` 不支持；Cobra 对平坦工具过重 | N/A |
| `os/exec` | 子进程执行与生命周期管理 | 标准库 | — | Go 标准库，`Command`/`LookPath`/`Process.Kill` 覆盖需求 | N/A |
| `time` | 计时、延迟、duration 解析 | 标准库 | — | `time.ParseDuration` 原生支持 Go duration 格式；`time.Timer`/`time.After` 用于延迟 | N/A |
| `math/rand/v2` | jitter 随机数生成 | 标准库 | — | 未指定 `--seed` 时用全局 `Float64()`（默认仍随机）。`--seed` 时每次运行 `rand.New(rand.NewPCG(seed, 0))`，固定 `PCG(seed, 0)`，不改全局随机状态 | N/A |
| `regexp` | `--retry-on-stderr` 正则匹配 | 标准库 | — | Go RE2 语法，编译期校验、无回溯爆炸风险 | N/A |
| `context` | 超时控制（单次 + 全局） | 标准库 | — | `context.WithTimeout`/`WithDeadline` 与 `exec.CommandContext` 原生集成 | N/A |
| `encoding/json` | JSON 机器轨序列化 | 标准库 | — | 配 `SetEscapeHTML(false)`，对齐 sizex 做法 | N/A |
| `bufio` | stderr 有界逐行读取（`--retry-on-stderr`） | 标准库 | — | 持续读完 pipe；不超过 1 MiB 的完整行才做 RE2 匹配；超长行丢弃匹配缓存后继续读 | N/A |
| `syscall` / `os` | 进程组管理（Unix）与信号处理 | 标准库 | — | Unix：`Setpgid`/`Kill(-pgid)` 终止进程树 | N/A |
| `golang.org/x/sys/windows` | Windows Job Object 进程树 | v0.49.0（`xutils-go/go.mod`） | 手写 `kernel32` lazy syscall；仅 `os.Process.Kill()` | **必须引入**：标准库无 `CreateJobObject`/`AssignProcessToJobObject`/`TerminateJobObject` 封装；手写 syscall 易错且无类型。仅 `process_windows.go` 导入（`//go:build windows`），Unix 构建不链接。不引入重试库 | N/A |

除 pflag 与（仅 Windows 源文件导入的）`golang.org/x/sys` 外全部为 Go 标准库，**无第三方重试库依赖**。pflag 已在 `go.mod` 中（sizex 共享）。v0.2 **最小**改动 `go.mod`：只增加 `golang.org/x/sys`。

## 12. 架构

### 12.1 目录结构

复用 sizex 已建立的 `xutils-go/` 单 module 布局：

```
xutils-go/
├─ go.mod                     # 单 module（已有，pflag 已声明）
├─ cmd/
│  └─ retryx/
│     └─ main.go              # 薄入口：调用 internal/retryx/cli.Run()，os.Exit(退出码)
└─ internal/
   ├─ cli/ core/ output/      # sizex 包，本工具不改动
   └─ retryx/                 # 独立包：分层对齐 cli/core/output，但不与 sizex 混包（§12.3）
      ├─ cli/
      │  ├─ cli.go            # pflag 装配、全局选项结构、组合校验、颜色/TTY 检测
      │  ├─ help.go           # --help 示例常量
      │  └─ testdata/golden/  # 稳定输出的 golden（如 --help）
      ├─ core/
      │  ├─ retry.go          # 重试调度主循环（纯逻辑，I/O 通过接口注入）
      │  ├─ backoff.go        # 退避公式计算（纯函数）
      │  ├─ report.go         # RetryReport 数据模型
      │  ├─ process.go        # 子进程执行接口（跨平台统一；Start 后 attach/release 钩子）
      │  ├─ process_unix.go   # Unix 进程组管理
      │  └─ process_windows.go# Windows Job Object（v0.2：挂起启动、入 Job、TerminateJobObject）
      └─ output/
         ├─ human.go          # 人类轨渲染（进度信息）
         └─ json.go           # JSON 轨渲染（envelope）
```

### 12.2 分层职责

| 层 | 职责 | 禁止 |
|----|------|------|
| `cmd/retryx/main.go` | 薄入口：调用 `cli.Run()` → `os.Exit(code)` | 不含业务逻辑 |
| `internal/cli` | pflag 定义/解析、选项组合校验、颜色/TTY 检测、阶段化调度 | 不含退避计算逻辑 |
| `internal/core` | 退避公式（纯函数）、重试循环调度、RetryReport 数据模型、子进程接口 | **禁止依赖 cli/output 包**，用接口注入 I/O |
| `internal/output` | 人类轨/JSON 轨双轨渲染，共用 core 的同一 RetryReport struct | 不含重试逻辑 |

### 12.3 共享库延迟提取裁决

与 sizex §7.1 裁决一致：retryx 与 sizex 的 `internal/{cli,core,output}` **结构相似但内容不同**，v0.2 仍**不提取**跨工具共享库。不改 waitx / runx / timex。

## 13. 测试策略

对齐 conventions §6 三层测试体系。Go 线用 `go test` + `testdata/` golden files。

### 13.1 核心纯函数单元测试（`internal/core`）

- **退避计算**：给定 `base_delay`、`backoff` 策略、`factor`、`n`、`max_delay`，验证 `attempt_delay(n)` 精确值（jitter 关闭时）。
- **jitter 范围**：开启 jitter 时，多次采样验证结果落在 `[delay×0.75, delay×1.25]` 区间。
- **退出码判定**：`--retry-on-exit` 白名单 / `--fail-on-exit` 黑名单 / 默认（非0全重试）的 should_retry 逻辑。
- **全局超时计算**：deadline 耗尽后不再发起新尝试。
- **诊断种子（v0.3.0）**：`PCG(seed, 0)` 的首个抽样位型固定；种子 `0` 与 `uint64` 上限均可复现。三种退避及 `--max-delay` 封顶下，重试循环的计划延迟与单独按同一顺序调用 `ComputeDelay` 的结果一致。每个决定重试的间隔只抽样一次；成功、黑名单、白名单未命中、次数耗尽都不抽样。`Observer == nil`（quiet / JSON）与 verbose 观察者得到同一 `history.delay_before_ms`。独立的两次 `NewJitterSource(同一种子)` 互不推进对方的序列。

### 13.2 命令级 golden 测试（`testdata/`，双轨覆盖）

- 使用**确定性脚本**作为被测命令（如 `sh -c "exit 1"` / `cmd /C exit 1`），避免真实 I/O 不确定性。
- 覆盖人类轨与 `--json` 轨两套 golden。
- **计时容差**：golden 比对时 `duration_ms`/`total_duration_ms`/`delay_before_ms` 字段采用**结构断言**（字段存在、类型正确、非负），不写死精确毫秒值。
- `--backoff constant/linear/exponential` × `--max-attempts 1/3/5` 组合逐一覆盖。

### 13.3 跨平台显式用例（conventions §6 末条硬要求）

- 进程终止：Unix 进程组 kill / Windows Job Object `TerminateJobObject`；子进程再 spawn 孙子、超时或取消后**父子都不得残留**。夹具在孙进程已 `Start` 之后用同目录临时文件 `Sync` + `Rename` 原子发布 pidfile，写入或启动失败写明 `retryx-helper:` 后退出且不进入挂起。测试在有界时间内等待该文件：缺失且 stderr 含「写入 pidfile」为写入失败；进程在发布前退出为未就绪；发布后曾观察到存活、回收后仍存活为杀树失败。不得靠加大超时、插入 sleep 或自动重跑掩盖。Windows 本机必须实跑该用例。
- 信号转发：SIGINT 时子进程组收到信号并退出（Unix 专属测试，Windows skip）；Windows 中断走 Job Object 杀树。
- 路径分隔符：命令参数含路径时 Windows `/` 与 `\` 均正确传递。
- 换行：stderr 逐行匹配在 CRLF（Windows）与 LF（Unix）下均正确；末尾无换行的最后一段，未超过 1 MiB 时仍匹配。
- `--retry-on-stderr` 超长行：夹具自行生成超过 1 MiB 的 stderr（只把字节数传给夹具，内容不进 argv）。无换行的超长输出必须在测试自带的截止时间内结束，字节完整透传，且不因该行触发重试。超长行结束后的下一行若匹配，仍须重试。旧实现停读时应在截止时间失败，而不是拖死测试进程。只清理测试自己启动的进程。

### 13.4 退出码用例

| 退出码 | 测试场景 |
|--------|----------|
| 0 | 命令首次成功 / 重试后成功 |
| 1 | 命令退出 0 但命中停止规则，或 stderr 一直匹配直至次数耗尽。JSON 记录原始 0 和具体失败原因 |
| 透传 | 非零命令退出码 9 未命中 `--retry-on-exit 7` 时只执行一次，报告 `not_retryable`。命中 7 并耗尽次数则透传 7，报告 `retries_exhausted` |
| 2 | `--max-attempts 0` / 未知 flag / 缺少 `--` / `--seed` 缺值、重复、非法、溢出或未启用 `--jitter`（夹具不得启动） |
| 3 | `--delay notaduration` / `--retry-on-stderr "[invalid"` |
| 124 | `--timeout-total 1s` + 命令 `sleep 10` |
| 126 | Unix：0644 普通文件或目录作为命令；`--retry-on-exit 126` 会重试。Windows：显式存在目录、无扩展名或其他非可执行文件由 Start 失败得到 126 |
| 127 | `retryx -- nonexist-command-xyz` |

### 13.5 示例即契约（conventions §6 / AGENTS 铁律）

§3.4 的历史五例均保留功能回归；当前根帮助四条业务例及三条补全例另由真实产物逐条运行：逐条以确定性命令运行，断言 stdout/stderr 结构与退出码（未指定种子时计时数值以容差断言，不硬编码）。示例 5 用同一 `--seed` 跑两次，断言计划延迟一致，并确认非法 `--seed` 不会启动夹具。

### 13.6 smoke 探索（第三层，本补丁必需门禁）

`scripts/smoke.ps1` 已纳入 retryx。v0.2 追加「子进程再 spawn 孙子、超时后孙子不得残留」用例（Windows 本机实跑；用测试夹具 `internal/retryx/testdata/helper -spawn-hang`）。v0.3 本工具段核对 `--version` 为 `retryx 0.3.1`，用固定 `--seed` 断言两次运行的计划延迟一致，并断言未启用 `--jitter` 的 `--seed` 退出码为 2。

## 14. 发布

按[Go 质量检查](../development/go-quality.md)在 Windows x64 和 Linux x64 构建并验证。套件打包和单独安装见[发行说明](../workflow/distribution.md)。

## 15. 退出码表

退出码语义严格继承 conventions §2，本表只填 retryx 的触发场景，不改写 0-5/124 的含义。

| 退出码 | 含义 | retryx 触发场景 |
|--------|------|----------------|
| 0 | 成功 | 命令退出 0 且没有命中停止规则或 stderr 重试规则 |
| 1 | 一般失败 | 策略失败且命令退出 0，暂存资源故障、输出失败或临时文件清理失败，也可能由命令透传 |
| 透传 | 最后一次命令退出码 | 重试耗尽、命中停止规则或未通过退出码筛选时，透传末次非零码 |
| 2 | 用法错误 | 未知 flag、缺少 `--`、`--max-attempts < 1`、`--backoff` 非法值、`--backoff-factor < 1`、`--fail-on-exit` 与 `--retry-on-exit` 格式非法、`--seed` 缺值、重复、非十进制 uint64、溢出，或给出 `--seed` 但未启用 `--jitter` |
| 3 | 输入无效 | `--delay`/`--timeout`/`--timeout-total`/`--max-delay` duration 格式非法、`--retry-on-stderr` 正则编译失败 |
| 10-63 | 工具自定义 | 暂无自定义（占位保留，retryx 未占用任何自定义退出码） |
| 124 | 超时 | `--timeout-total` 全局超时触发；或最后一次尝试因 `--timeout` 超时且重试耗尽 |
| 126 | 找到但无法启动 | 命令已定位但 `Start` 失败。来源：Unix 上含分隔符且不可执行（`EACCES` / `fs.ErrPermission`）或目录（`EISDIR`）时，LookPath 错误进入尝试循环后由 Start 得到 126，并进入重试判定。Windows 上已存在的普通文件仍是 LookPath 成功后再由 Start 失败得到 126 |
| 127 | 命令未找到 | `exec.LookPath` 返回 `exec.ErrNotFound`（PATH 未命中）或 `fs.ErrNotExist`（显式路径不存在）。`exec.ErrDot` 维持 127 且不进入重试 |
| 130、143 | 取消 | 收到中断退出 130，Unix 收到 SIGTERM 退出 143。子命令也可能自行返回相同数字 |

v0.2.3 起，126 由「找到但无法启动」产生并进入重试判定，耗尽后透传 126。实际可能出现的退出码：**0、1、2、3、124、126、127，以及命令退出码透传值**（透传值范围 1-255，取决于被重试命令）。相对 v0.2.2，不可执行的显式路径与目录不再误报为 127。v0.3.0 不新增退出码；`--seed` 的用法错误仍是 2，且发生在启动子进程之前。

> 仅看退出码无法区分命令返回 1 和命令返回 0 但策略失败。其他固定码也可能与命令退出码相同。需要区分时请检查 `--json` 的 `error.code` 和 `result.final_exit_code`。

### 15.1 v0.3.1 专属平台验收

使用明确的 `RETRYX_TEST_BINARY` 绝对路径选择新构建的优化 dist 产物，既有命令级回归和 `TestArtifact_CompleteContract` 实跑该路径；纯函数、解析/颜色优先级单测仍直接调用待测函数。未设置时发布专属组明确 SKIP，不冒称已经验收产物。帮助五例保留全部 retryx 参数及默认值，仅以任务私有 helper 等价替换 curl/npm/脚本/false，验证同样的输出/退出语义，不访问真实业务服务，不声称执行原公网命令。Windows/Linux 全 module test/vet、CGO=0 优化构建与产物黑盒、真实信号/超时杀树、超长 stderr 及原 smoke 均须通过；Linux 另须 CGO=1 race。

## v0.4.0 用户任务与资源安全设计（2026-11-24冻结）

两常见任务是临时失败后有限重试至成功，以及按退出码/错误文本选重试并限制单次与总时长。默认3次、间隔1秒、单外部命令；`--`强制分隔，argv不经shell解释，stdin是一次性流，后续尝试只读取尚未消费部分，不做重放或多命令列表。帮助按任务/等待/筛选/输出分组，当前示例逐条真实二进制验证，旧五例功能回归保留。新增独立管理选项`--completion bash|zsh|pwsh`，混合任何执行选项/位置/外部argv报2；`--`后的同名参数原样交给命令。脚本只补选项/固定枚举，不执行目标、不联网。

取消沿用130/143，超时124；Unix向本次组转发信号，最多1秒宽限后终止整组，包括快速父退出后余下后代；Windows挂起创建独立控制台组、入私有Job后仅用官方线程API恢复，任一步隔离失败必须终止尚未恢复的进程并返回启动失败126，禁止静默降级。单次超时仍从恢复执行后起算。按父明确裁决保留正常结束差异：Windows正常关闭既有KILL_ON_JOB_CLOSE Job会清理其后台后代，Unix正常结束不额外杀后台；取消/超时两平台均清理仍在组/Job内的子孙，不影响无关进程。主动脱离隔离边界不在保证范围。

历史资源：禁止按用户max-attempts巨大预分配。内存最多保留1024条AttemptRecord，小初始容量64；每条仅包含两个int、两个float64和bool，不含stderr/命令文本，运行时结构40字节左右且实际按平台Sizeof验证。超过阈值后把既有和后续记录顺序写入私有文件，定长33字节（四个64位字段和一个bool）；用标准encoding/binary和math转换，不累计段索引。AttemptsUsed/FinalExitCode独立计数/缓存，完整JSON history仍同序逐条输出，不截断也不重新还原大slice。内存/溢写路径报告字段完全一致，资源一般失败为退出1/resource_error，不属于输入无效。

最终JSON必须有界：溢写报告先流式写完整JSON到私有结果暂存文件，检查写入、Sync和可读取性后再发布stdout；失败时stdout尚未发布业务报告，可输出小型result=null/resource_error失败对象并返回1。stdout断管/写入失败只报告输出错误并返回1，不能冒称成功，也不能在已部分输出后再拼第二个JSON。输出仍来自同一RetryReport模型，字段、顺序、缩进和数组完整性保留。私有文件在全部成功/失败/取消/读写故障路径关闭删除，首次溢写/追加失败立即停止后续尝试。

临时文件安全：Unix任务私有目录0700、文件0600/O_EXCL；Windows先建立空随机目录，设置受保护DACL，仅当前用户SID与SYSTEM完全控制，再创建任何内容文件，ACL失败即一般资源失败并清理空目录；不得把0600误称WindowsACL。不使用用户业务路径，不修改系统环境或防病毒排除。

非有限backoff-factor在启动命令前拒绝为用法错误2，避免NaN/Inf进入duration计算。完整验收包含Windows/Linux全Go module test/vet、优化产物版号/全部帮助例/两个真实任务/原smoke、Bash/Zsh/PowerShell真实消费、真实取消/忽略信号子孙/快速父退出/隔离与spawn失败/无关哨兵、Linux race，以及大量历史强制溢写的内存/文件/句柄/等价输出、写失败/读损坏/磁盘满模拟/权限/清理/断管负例。macOS未实际运行不得称通过；不改变既有外部JSON schema。

v0.4补充边界：历史阶段私有文件/句柄各1，JSON暂存发布阶段峰值各2（历史+结果），不含继承stdin/stdout/stderr与Go运行时。该阈值约束历史工作区，不声称约束整个进程或用户输出。实际50000条逐条解码完整JSON验证记录完整；GC前后差值仅表示保留内存，不作为过程峰值证据。峰值由独立子进程Windows内核PeakWorkingSetSize/PeakPagefileUsage和Linux wait4 ru_maxrss的规模增长对照验证。巨大有限指数因子导致pow/Duration溢出时，计算与实际延迟饱和为Duration最大正值，零基础延迟仍为零，jitter及max-delay仍生效；不是让溢出产生负等待或CPU忙循环。NaN/Inf因子在执行前拒绝2。Windows隔离失败的最终错误包含安全启动原因。

本版JSON输出失败契约：Windows写失败必须退出1并仅向stderr诊断，不能记录错误后返回0；Unix在目标命令已结束后的JSON发布阶段临时监听SIGPIPE，使EPIPE可被处理，关闭删除私有历史与结果暂存后退出1。此处目的为保证溢写清理和错误可观察，不改变子程序的信号设置；真实shell SIGPIPE trap回归验证原样生效。发布前的资源故障允许输出一份小型result=null/resource_error失败对象；发布后的stdout断管不追加第二份JSON。其他工具的Unix SIGPIPE/141属于已有独立约定，本包不回写已发布工具。

标准流分支补充：retryx自身help/version/completion及JSON成功/用法错误/输入错误/解析错误报告，Windows真实stdout断管均必须非0（1）并向stderr解释；Unix元信息输出保留既有SIGPIPE/shell141，JSON因私有溢写清理需求按前述发布阶段处理为1。外部命令仍使用原stdout/stderr继承，不为错误记录器添加额外管道，不重解释第三方程序自己的输出错误退出状态。已补全真实OS断管分支矩阵，不以假Writer或仅成功路径替代。
