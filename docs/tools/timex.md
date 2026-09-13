# timex — 命令计时器

> 状态：设计定稿 · 技术栈：C#/.NET · 版本目标：0.2.0
> 遵循 [docs/conventions.md](../conventions.md) 全局契约

## 1. 一句话定位

timex 测量任意命令的执行时间，支持多轮重复计时、预热与超时控制，输出 min/max/avg/median/stddev 统计；**不修改系统状态**。

## 2. 命令面

```
timex [options] -- <command> [arguments...]
```

入口形态论证（conventions §1.1）：timex 只有一个核心动作——"给一条命令计时"，没有相互独立的操作或工作流，故采用**平坦式**（无子命令）。被计时的命令及其参数一律置于 `--` 之后，避免与 timex 自身选项混淆。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| **v0.1（已发布）** | 单次/多轮计时、预热、超时、min/max/avg/median/total 统计、双轨输出 | 最小可用集 |
| **v0.2（当前）** | conventions §14 四层分层（行为零变化）、统计新增 `stddev_ms`、`--resources` Windows 资源报告 | 分层 + 统计扩展 + 资源采集 |
| v0.3+（规划） | 跨平台资源采集（`getrusage`/`wait4` spike 先行）、百分位数（p95 等）、环境快照 | 后续扩展 |

`compare` 子命令已从路线图移出：违反 conventions §1.1 平坦设计裁决，shell 组合 `--json` 输出已覆盖对比需求（见 §6 非目标）。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4） |
| `-q, --quiet` | 只输出平均值 |
| `-v, --verbose` | 详细模式（可叠加，说明一律写 stderr）：`-v` 输出计时配置（轮数/预热/超时/资源采集开关）与非 0 退出轮次标注，`-vv` 每轮结束追加资源诊断行（仅 `--resources` 且 Windows），`-q` 时全部抑制；被计时命令自身的 stdout/stderr 从不被捕获或重定向，而是由子进程直接继承 timex 的句柄 |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本 |

本工具无修改系统状态的操作，不提供 `--dry-run`。

### 2.2 工具选项

| 选项 | 默认 | 说明 |
|------|------|------|
| `--runs <N>` | 1 | 执行轮数（正整数） |
| `--warmup <N>` | 0 | 预热轮数（不计入统计） |
| `--timeout <duration>` | 无 | 单轮超时（格式：`500ms`, `5s`, `1.5s`, `1m`, `1m30s`） |
| `--resources` | false | 采集被计时命令的资源用量（v0.2 仅 Windows 完整；其它平台字段为 null，`-v` 时 stderr 提示不支持）。峰值内存为尽力而为的下界估计，见 §4.2 |

### 2.3 示例（即契约）

```bash
timex -- dotnet build                          # 单次计时
timex --runs 5 --warmup 1 -- dotnet build      # 1 轮预热 + 5 轮统计
timex --timeout 10s -- long-running-app        # 超时 10s 后终止
timex --json --runs 3 -- echo hello            # JSON 机器轨输出
timex --runs 10 --resources -- dotnet build    # 10 轮统计 + 资源报告
```

### 2.4 stdin 批处理

v0.1 不支持 stdin 批处理。见 §6 非目标。

## 3. 退出码表

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 所有轮次执行完成（被测命令可能非 0，timex 仍报告成功） |
| 1 | 命令失败 | 被计时命令无法启动（找不到可执行文件或权限不足） |
| 2 | 用法错误 | 缺少命令参数、非法 flag、`--runs 0` |
| 3 | 输入无效 | `--timeout` 格式错误、`--runs` 非正整数 |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | `--timeout` 到期，子进程被终止（对齐 GNU timeout） |

v0.1 实际可能出现的退出码：0、1、2、3、124。

**退出码透传语义（红线）**：timex 的职责是"给命令计时"，计时这件事只要完成就返回 0。被计时命令自身的非 0 退出码**不透传为 timex 的退出码**，只体现在结果数据的 `timings[].exit_code` 中（`-v` 时额外在 stderr 标注该轮次）。只有 timex 自身的错误（命令无法启动=1、用法错误=2、输入无效=3、超时=124）才改变退出码。

## 4. JSON 输出

### 4.1 Envelope

成功示例：

```json
{
  "tool": "timex",
  "version": "0.2.0",
  "command": "timex",
  "ok": true,
  "result": {
    "command": "dotnet build",
    "runs": 5,
    "warmup_runs": 1,
    "timings": [
      {
        "run": 1,
        "duration_ms": 1234.5,
        "exit_code": 0,
        "resources": {
          "peak_working_set_bytes": 104857600,
          "peak_paged_memory_bytes": 52428800,
          "user_cpu_ms": 335.0,
          "privileged_cpu_ms": 92.5,
          "total_cpu_ms": 427.5
        }
      },
      {
        "run": 2,
        "duration_ms": 1189.2,
        "exit_code": 0,
        "resources": {
          "peak_working_set_bytes": 101711872,
          "peak_paged_memory_bytes": 51380224,
          "user_cpu_ms": 306.5,
          "privileged_cpu_ms": 84.0,
          "total_cpu_ms": 390.5
        }
      }
    ],
    "statistics": {
      "count": 5,
      "min_ms": 1100.0,
      "max_ms": 1350.0,
      "avg_ms": 1220.5,
      "median_ms": 1210.0,
      "stddev_ms": 88.316,
      "total_ms": 6102.5
    },
    "resources": {
      "peak_working_set_bytes": 104857600,
      "peak_paged_memory_bytes": 52428800,
      "user_cpu_ms": 320.5,
      "privileged_cpu_ms": 88.25,
      "total_cpu_ms": 408.75
    }
  },
  "error": null
}
```

> 上例为 `timex --runs 5 --warmup 1 --resources -- dotnet build` 在 Windows 上的输出（`timings` 仅列出前 2 轮，其余 3 轮同形）。逐轮 `resources` 与顶层聚合 `resources` 形状完全相同；顶层聚合中 peak 取各轮最大值（故 `104857600` 即第 1 轮）、CPU 取各轮平均值（5 轮平均后为 `320.5`/`88.25`/`408.75`）。
>
> `timings[]` 每项含可空 `resources`；`result` 含顶层可空 `resources` 聚合对象。未开 `--resources` 或非 Windows 平台时，两处 `resources` 字段仍存在但值为 `null`（schema 形状稳定，消费方无需判空），逐轮项形如 `{ "run": 1, "duration_ms": 1234.5, "exit_code": 0, "resources": null }`。
>
> CPU 三个分量各自独立 `Math.Round(_, 3)`，因此 `total_cpu_ms` 与 `user_cpu_ms + privileged_cpu_ms` 可能相差 ±0.001 ms（取整尾差，非计算错误）。

出错示例：

```json
{
  "tool": "timex",
  "version": "0.2.0",
  "command": "timex",
  "ok": false,
  "result": null,
  "error": {
    "code": "invalid_duration",
    "message": "无法解析超时参数 'abc'，期望格式如 '30s'、'1m'、'500ms'"
  }
}
```

### 4.2 result schema

| 字段 | 类型 | 说明 |
|------|------|------|
| `command` | string | 被计时的完整命令 |
| `runs` | int | 统计轮数 |
| `warmup_runs` | int | 预热轮数 |
| `timings` | array | 每轮结果 `{ run, duration_ms, exit_code, resources }`；`resources` 为可空对象（未开 `--resources` 或非 Windows 时为 null） |
| `statistics` | object | `{ count, min_ms, max_ms, avg_ms, median_ms, stddev_ms, total_ms }` |
| `resources` | object? | 顶层聚合资源用量 `{ peak_working_set_bytes, peak_paged_memory_bytes, user_cpu_ms, privileged_cpu_ms, total_cpu_ms }`；未开 `--resources` 或非 Windows 时为 null |

时间字段单位为毫秒（double）。**精度校准**：JSON 轨的逐轮耗时与全部统计字段（含 `stddev_ms`）保留 3 位小数；人类轨表格 ms 列与 `-q` 输出保留 1 位小数。`stddev_ms` 为样本标准差（N-1 无偏估计），`count < 2` 时为 0。人类轨与机器轨来自同一数据模型（conventions §3.1）。

**资源字段语义**：`peak_working_set_bytes` / `peak_paged_memory_bytes` 是**尽力而为的下界估计**，不是精确峰值——采样只在进程确证存活时进行，最后一次采样与真实退出之间存在 ≤ 轮询间隔（1ms 起指数退避至 50ms 上限）的盲区；因 OS 侧峰值单调不减，报告值恒 ≤ 真峰值（**绝不高估**），但存活期 <1ms 的亚毫秒命令可能只采到一次极小值而明显低报（极短命命令建议配 `--runs` 多轮取最大以收窄误差）。`*_cpu_ms` 在进程退出后一次性读取，无此盲区。采集机制见 §9。

### 4.3 错误码（error.code）

`command_not_found` · `command_failed` · `invalid_duration` · `usage_error` · `timeout` · `cancelled`（Ctrl+C 中断计时，退出码 1）

## 5. 平台与编码规则

- 进程创建使用 `System.Diagnostics.Process`（跨平台）
- 超时终止使用 `Process.Kill(entireProcessTree: true)`（.NET 5+ 跨平台树杀进程）
- 命令解析：`--` 后的所有内容视为外部命令+参数；第一个 token 为可执行文件名，后续为其参数
- Windows 上命令查找遵循 PATHEXT 规则（由 OS 自动处理，因为使用 `UseShellExecute=false` + `FileName`）
- 所有文本输出按 UTF-8 编码

## 6. 非目标

- ❌ 不做性能剖析（profiling）——那是 dotnet-trace/perf 等专业工具的领域
- ❌ 不做持续监控/守护进程模式——那是 watchfile 的领域
- ❌ 不做环境隔离/沙箱执行
- ❌ 不做分布式基准测试
- ❌ 不做 GNU time `-f` 格式串：占位符即契约面庞大、`%x` 与退出码透传语义冲突、与双轨同源原则存在张力
- ❌ v0.2 不做非 Windows 资源采集（待 v0.3 `getrusage`/`wait4` spike 验证后落地）
- ❌ 不做 `compare` 子命令（违反 §1.1 平坦设计裁决；shell 组合 `--json` 已覆盖）
- ❌ v0.1 不做 stdin 批处理

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 参数解析 | 2.0.10 | 手写解析 | 全仓统一版本，成熟稳定 | ✅ |
| System.Diagnostics.Process | 子进程创建与管理 | BCL 内置 | — | .NET 标准库，跨平台 | ✅ |
| System.Diagnostics.Stopwatch | 高精度计时 | BCL 内置 | DateTime | Ticks 级精度，不受系统时钟调整影响 | ✅ |

无需额外 NuGet 包。测试阶段依赖（xUnit + coverlet）不入发布物。

## 8. AOT 发布配置

csproj 采用 [conventions.md §9.2](../conventions.md) 标准模板（`PublishAot` + `InvariantGlobalization` + `StripSymbols`）。AOT 不支持交叉编译，各 RID 在对应平台编译（CI 矩阵见 conventions §11）。

| RID | 产物命名 |
|-----|----------|
| `win-x64` | `timex.exe` |
| `linux-x64` / `osx-arm64` | `timex` |

体积预算 <15MB，冷启动预算 <100ms。

## 9. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Timex/` + `tests/Timex.Tests/`
- **分层（conventions §14）**：`Core/`（CommandTimer/DurationParser/TimexException/ExitCodes/ResourceSnapshot 纯函数与执行骨架）、`Output/`（Results 数据模型与 JsonOut 序列化）、`Docs/`（HelpText 文档工件）、`Cli/`（GlobalOptions/RunContext/ConsoleMode/HelpAction/CommandRuntime 运行支撑）与 `Cli/Commands/`（RootCommand 装配）；`namespace Timex;` 保持不变（目录不映射命名空间，§14.3）
- 核心逻辑纯函数化（CommandTimer、DurationParser、统计计算、ResourceSnapshot 聚合），与 I/O 分离
- `stddev_ms` 采用 Welford 单遍在线算法（数值稳定），与既有 min/max/total 同循环融合；样本标准差 N-1，`count < 2` 时为 0，`Math.Round(_, 3)` 对齐精度
- **资源采集为两阶段**（零 P/Invoke，全部读取包 try/catch 降级，非 Windows 首行短路返回 null）：
  - 阶段一 `ResourceSnapshot.SamplePeak(Process, ref peakWorkingSet, ref peakPaged)`——**进程存活期轮询采样峰值内存**。`CommandTimer.ExecuteOnceAsync` 在 `--resources` 且 Windows 时不走 `WaitForExitAsync`，改走 `WaitForExit(pollInterval)` 指数退避轮询（1ms 起、逐次倍增、上限 50ms），每次醒来 `Refresh()` 后读 `PeakWorkingSet64` / `PeakPagedMemorySize64` 并与已累计值取较大者。**设计缘由**：.NET 在进程退出后关闭内存查询句柄，届时读 `PeakWorkingSet64` 抛 `InvalidOperationException`，峰值只能在存活期取得；OS 内部维护真实峰值，轮询只负责“读出来”，故早期密集采样以覆盖短命命令、后期退避以降低长命命令的采样开销（每次仅 `Refresh` + 两次属性读，微秒级）。`WaitForExit(interval)` 在进程退出时立即返回，轮询本身不损计时精度。
  - 阶段二 `ResourceSnapshot.TryCapture(Process, peakWorkingSetBytes, peakPagedMemoryBytes)`——**进程退出后组合快照**：峰值内存直接采用阶段一所得（退出后已不可读），CPU 时间（`UserProcessorTime` / `PrivilegedProcessorTime` / `TotalProcessorTime`）在退出后读取（`GetProcessTimes` 作用于已退出进程句柄，可靠）。调用时机在 `stopwatch.Stop()` 之后、进程 `Dispose` 之前，资源读取耗时不混入挂钟时间。
  - 轮询**仅在 `--resources` 开启且 Windows 时激活**：未开启（或非 Windows）时走原始 `await WaitForExitAsync(effective)`，计时路径与 v0.1 完全一致。取消令牌在进入轮询前与每次 `WaitForExit(pollInterval)` 返回后各检查一次（`WaitForExit(interval)` 本身不可中断，故检测延迟上界为一个轮询间隔），触发时统一走 `Kill(entireProcessTree: true)` 后映射为超时 124 或上抛 Ctrl+C。异常一律降级——采样落空至多导致峰值偏低（下界估计，见 §4.2），绝不影响计时主流程、结果数据与退出码。
  - 预热轮照常执行但结果被丢弃，故不采集资源（省去被丢弃的存活期轮询开销）；顶层聚合 `Aggregate` 为纯函数（peak 取各轮 max、CPU 取各轮 avg，忽略 null 项，全 null 时返回 null）。
- 命令级 golden/snapshot 测试，人类轨与 `--json` 轨双覆盖
- 每条 §2.3 示例均有对应测试
- 必测跨平台用例：
  - Windows vs Linux 进程启动与超时终止行为
  - 进程树清理（`Kill(entireProcessTree: true)`）
  - 超时边界（精度容差 ±20%）
  - 被测命令非 0 退出码时的行为（timex 仍返回 0）
  - 资源采集在非 Windows 平台降级 null（不抛异常）
  - `--resources` 人类轨 `Resources:` 段与 `--json` 轨同源（Windows 四行指标 / 非 Windows 平台提示；未开启时两轨都不产出）
  - 多轮 `--resources` 聚合：顶层 `peak_working_set_bytes` 等于各轮最大值、`user_cpu_ms` 等于各轮平均值
  - `-v` ConfigNote 尾段的资源开关状态（`资源采集 开/关`）与非 Windows 平台提示行
