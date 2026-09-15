# timex — 命令计时器

> 状态：设计定稿 · 技术栈：C#/.NET · 版本目标：0.3.0
> 遵循 [docs/conventions.md](../conventions.md) 全局契约

## 1. 一句话定位

timex 测量任意命令的执行时间，支持多轮重复计时、预热与超时控制，输出 min/max/avg/median/stddev/p95/p99 统计；**不修改系统状态**。

## 2. 命令面

```
timex [options] -- <command> [arguments...]
```

入口形态论证（conventions §1.1）：timex 只有一个核心动作——"给一条命令计时"，没有相互独立的操作或工作流，故采用**平坦式**（无子命令）。被计时的命令及其参数一律置于 `--` 之后，避免与 timex 自身选项混淆。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| **v0.1（已发布）** | 单次/多轮计时、预热、超时、min/max/avg/median/total 统计、双轨输出 | 最小可用集 |
| **v0.2（已发布）** | conventions §14 四层分层（行为零变化）、统计新增 `stddev_ms`、`--resources` Windows 资源报告 | 分层 + 统计扩展 + Windows 资源采集 |
| **v0.3（当前）** | ① 百分位数 `p95_ms`/`p99_ms`（`count < 20` → null）；② 环境快照 `result.environment`（`--json` 轨恒定输出，人类轨 `-v` 显示）；③ 跨平台资源采集（Linux/macOS 走 `getrusage(RUSAGE_CHILDREN)` 差值法） | 统计深化 + 复现性上下文 + 资源采集跨平台 |

`compare` 子命令已从路线图移出：违反 conventions §1.1 平坦设计裁决，shell 组合 `--json` 输出已覆盖对比需求（见 §6 非目标）。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4） |
| `-q, --quiet` | 只输出平均值 |
| `-v, --verbose` | 详细模式（可叠加，说明一律写 stderr）：`-v` 输出计时配置（轮数/预热/超时/资源采集开关）与非 0 退出轮次标注，并在人类轨结果块末尾追加 `Environment:` 段（os/arch、cpus、memory、cwd；环境快照属结果数据，随人类轨走 stdout），`-vv` 每轮结束追加资源诊断行（仅 `--resources`，字段集按平台分派：Windows 报峰值内存、Linux/macOS 报最大常驻集），`-q` 时全部抑制；被计时命令自身的 stdout/stderr 从不被捕获或重定向，而是由子进程直接继承 timex 的句柄 |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本 |

本工具无修改系统状态的操作，不提供 `--dry-run`。

### 2.2 工具选项

| 选项 | 默认 | 说明 |
|------|------|------|
| `--runs <N>` | 1 | 执行轮数（正整数） |
| `--warmup <N>` | 0 | 预热轮数（不计入统计） |
| `--timeout <duration>` | 无 | 单轮超时（格式：`500ms`, `5s`, `1.5s`, `1m`, `1m30s`） |
| `--resources` | false | 采集被计时命令的资源用量（v0.3 起 Windows/Linux/macOS **全平台支持，字段集因平台而异**：Windows 报峰值工作集/分页内存 + CPU 三分量，Linux/macOS 报最大常驻集 + CPU 三分量 + 缺页/上下文切换四计数；其余平台字段为 null，`-v` 时 stderr 提示不支持）。Windows 峰值内存为尽力而为的下界估计，Unix `max_rss_bytes` 为 `ru_maxrss` 高水位，见 §4.2 |

### 2.3 示例（即契约）

```bash
timex -- dotnet build                          # 单次计时
timex --runs 5 --warmup 1 -- dotnet build      # 1 轮预热 + 5 轮统计
timex --timeout 10s -- long-running-app        # 超时 10s 后终止
timex --json --runs 3 -- echo hello            # JSON 机器轨输出
timex --runs 10 --resources -- dotnet build    # 10 轮统计 + 资源报告（Windows/Linux/macOS）
timex --runs 30 --json -- dotnet test          # 30 轮统计含 p95/p99 百分位与环境快照
```

### 2.4 stdin 批处理

截至 v0.3 不支持 stdin 批处理。见 §6 非目标。

## 3. 退出码表

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 所有轮次执行完成（被测命令可能非 0，timex 仍报告成功） |
| 1 | 命令失败 | 被计时命令无法启动（找不到可执行文件或权限不足） |
| 2 | 用法错误 | 缺少命令参数、非法 flag、`--runs 0` |
| 3 | 输入无效 | `--timeout` 格式错误、`--runs` 非正整数 |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | `--timeout` 到期，子进程被终止（对齐 GNU timeout） |

截至 v0.3 实际可能出现的退出码：0、1、2、3、124。

**退出码透传语义（红线）**：timex 的职责是"给命令计时"，计时这件事只要完成就返回 0。被计时命令自身的非 0 退出码**不透传为 timex 的退出码**，只体现在结果数据的 `timings[].exit_code` 中（`-v` 时额外在 stderr 标注该轮次）。只有 timex 自身的错误（命令无法启动=1、用法错误=2、输入无效=3、超时=124）才改变退出码。

## 4. JSON 输出

### 4.1 Envelope

成功示例（Windows）：

```json
{
  "tool": "timex",
  "version": "0.3.0",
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
          "total_cpu_ms": 427.5,
          "max_rss_bytes": null,
          "minor_page_faults": null,
          "major_page_faults": null,
          "voluntary_context_switches": null,
          "involuntary_context_switches": null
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
          "total_cpu_ms": 390.5,
          "max_rss_bytes": null,
          "minor_page_faults": null,
          "major_page_faults": null,
          "voluntary_context_switches": null,
          "involuntary_context_switches": null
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
      "total_ms": 6102.5,
      "p95_ms": null,
      "p99_ms": null
    },
    "resources": {
      "peak_working_set_bytes": 104857600,
      "peak_paged_memory_bytes": 52428800,
      "user_cpu_ms": 320.5,
      "privileged_cpu_ms": 88.25,
      "total_cpu_ms": 408.75,
      "max_rss_bytes": null,
      "minor_page_faults": null,
      "major_page_faults": null,
      "voluntary_context_switches": null,
      "involuntary_context_switches": null
    },
    "environment": {
      "os_name": "Microsoft Windows 10.0.26200",
      "os_version": "10.0.26200.0",
      "os_arch": "x64",
      "processor_count": 8,
      "total_memory_bytes": 17179869184,
      "cwd": "C:\\Users\\dev\\project"
    }
  },
  "error": null
}
```

> 上例为 `timex --runs 5 --warmup 1 --resources -- dotnet build` 在 Windows 上的输出（`timings` 仅列出前 2 轮，其余 3 轮同形）。逐轮 `resources` 与顶层聚合 `resources` 形状完全相同；顶层聚合中 peak 取各轮最大值（故 `104857600` 即第 1 轮）、CPU 取各轮平均值（5 轮平均后为 `320.5`/`88.25`/`408.75`）。
>
> `timings[]` 每项含可空 `resources`；`result` 含顶层可空 `resources` 聚合对象。未开 `--resources` 或平台不支持时，两处 `resources` 字段仍存在但值为 `null`（schema 形状稳定，消费方无需判空），逐轮项形如 `{ "run": 1, "duration_ms": 1234.5, "exit_code": 0, "resources": null }`。
>
> CPU 三个分量各自独立 `Math.Round(_, 3)`，因此 `total_cpu_ms` 与 `user_cpu_ms + privileged_cpu_ms` 可能相差 ±0.001 ms（取整尾差，非计算错误）。
>
> **百分位与环境快照（v0.3）**：`p95_ms`/`p99_ms` 为 `null` 是因为 `count = 5 < 20`（样本不足，见 §4.2）；`--runs 20` 及以上时两字段为数值。`environment` 与 `--runs`/`--warmup`/`--resources` 无关，`--json` 轨**恒定输出**（失败轨 `result` 为 null 时自然不出现）；`cwd` 原样输出不做归一，Windows 路径在 JSON 中以 `\\` 转义。

同一条命令在 Linux/macOS 上的 `resources` 形态（逐轮与顶层聚合形状相同；`peak_*` 为 Windows 专属，Unix 无对应量故恒为 0）：

```json
"resources": {
  "peak_working_set_bytes": 0,
  "peak_paged_memory_bytes": 0,
  "user_cpu_ms": 12.345,
  "privileged_cpu_ms": 3.456,
  "total_cpu_ms": 15.801,
  "max_rss_bytes": 8388608,
  "minor_page_faults": 1234,
  "major_page_faults": 0,
  "voluntary_context_switches": 56,
  "involuntary_context_switches": 3
}
```

> Unix 侧顶层聚合：`max_rss_bytes` 取各轮最大值（`ru_maxrss` 高水位语义，见 §4.2），CPU 三分量与四个计数取各轮平均值（计数四舍五入为整数）。`environment` 形状不变，仅取值随平台而异：`os_name` 为发行版/系统描述（如 `Ubuntu 24.04.1 LTS`、`macOS 15.1`），`os_version` 为内核版本，`os_arch` 为 `x64`/`arm64`，`cwd` 为 POSIX 路径（如 `/home/user/project`）。

出错示例：

```json
{
  "tool": "timex",
  "version": "0.3.0",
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
| `timings` | array | 每轮结果 `{ run, duration_ms, exit_code, resources }`；`resources` 为可空对象（未开 `--resources` 或平台不支持时为 null） |
| `statistics` | object | `{ count, min_ms, max_ms, avg_ms, median_ms, stddev_ms, total_ms, p95_ms, p99_ms }` |
| `statistics.p95_ms` / `statistics.p99_ms` | double? | **v0.3 新增**：百分位耗时，线性插值算法 `rank = p*(n-1)`（与 numpy/hyperfine 默认一致）；`count < 20` 时为 **null**（样本不足，百分位无统计意义）。人类轨 `Summary:` 在 null 时整行省略 |
| `resources` | object? | 顶层聚合资源用量（字段集见下三行）；未开 `--resources` 或平台不支持时为 null |
| `resources.peak_working_set_bytes` / `resources.peak_paged_memory_bytes` | long | **Windows 专属**（存活期轮询采样，为真峰值的下界）；Unix 无对应量，恒为 **0** |
| `resources.user_cpu_ms` / `privileged_cpu_ms` / `total_cpu_ms` | double | **全平台**：Windows 读 `GetProcessTimes`，Linux/macOS 取 `ru_utime`/`ru_stime` 差值；三者各自独立保留 3 位小数 |
| `resources.max_rss_bytes` / `minor_page_faults` / `major_page_faults` / `voluntary_context_switches` / `involuntary_context_switches` | long? | **v0.3 新增，Unix（Linux/macOS）专属**：依次为 `ru_maxrss`（已归一化为字节）、`ru_minflt`/`ru_majflt` 差值、`ru_nvcsw`/`ru_nivcsw` 差值；Windows 恒为 **null**。`max_rss_bytes` 是否为 null 即消费方的**平台判据**（字段恒存在，schema 形状稳定） |
| `environment` | object | **v0.3 新增**：环境快照，`--json` 轨**恒定输出**（与 `--runs`/`--warmup`/`--resources` 无关）；人类轨仅 `-v` 及以上追加 `Environment:` 段（只展 os/arch、cpus、memory、cwd 四行，`os_version` 仅机器轨输出）。子字段见下 |
| `environment.os_name` | string | `RuntimeInformation.OSDescription`（Windows 形如 `Microsoft Windows 10.0.26200`，Linux 为发行版描述，macOS 形如 `macOS 15.1`） |
| `environment.os_version` | string | `Environment.OSVersion.Version`（Windows 为 OS 版本号，Unix 为内核版本） |
| `environment.os_arch` | string | 小写架构标识：`x64` / `arm64` / `x86` / `arm` |
| `environment.processor_count` | int | `Environment.ProcessorCount`（受 cgroup CPU 配额/Job Object 亲和性影响，不等于物理核心数） |
| `environment.total_memory_bytes` | long | `GC.GetGCMemoryInfo().TotalAvailableMemoryBytes`：**GC 可见总可用内存**（近似物理内存，受 cgroup/Job Object 限制影响，**不是精确物理内存**） |
| `environment.cwd` | string | 调用时的工作目录（原样输出不归一；Windows 为反斜杠形式，JSON 中 `\\` 转义） |

时间字段单位为毫秒（double）。**精度校准**：JSON 轨的逐轮耗时与全部统计字段（含 `stddev_ms`、`p95_ms`、`p99_ms`）保留 3 位小数；人类轨表格 ms 列、`Summary:` 各行与 `-q` 输出保留 1 位小数。`stddev_ms` 为样本标准差（N-1 无偏估计），`count < 2` 时为 0；`p95_ms`/`p99_ms` 在 `count < 20` 时为 null。两者阈值行为**刻意不一致**：0 对标准差是合理占位（单样本无离散度），但对百分位是错误陈述（会被误读为“p95 就是 0 ms”），故宁可置 null。人类轨与机器轨来自同一数据模型（conventions §3.1）。

**资源字段语义**：

- **Windows（v0.2 起）**：`peak_working_set_bytes` / `peak_paged_memory_bytes` 是**尽力而为的下界估计**，不是精确峰值——采样只在进程确证存活时进行，最后一次采样与真实退出之间存在 ≤ 轮询间隔（1ms 起指数退避至 50ms 上限）的盲区；因 OS 侧峰值单调不减，报告值恒 ≤ 真峰值（**绝不高估**），但存活期 <1ms 的亚毫秒命令可能只采到一次极小值而明显低报（极短命命令建议配 `--runs` 多轮取最大以收窄误差）。`*_cpu_ms` 在进程退出后一次性读取，无此盲区。采集机制见 §9。
- **Linux/macOS（v0.3 起）**：`max_rss_bytes` 为 `ru_maxrss` 高水位标记（**不可差值**），逐轮取 wait 返回后的 after 原值，语义为“**截至该轮的跨轮最大值**”（RUSAGE_CHILDREN 累计高水位单调不减），故顶层聚合取 max 仍为全局最大值、语义正确。四个计数（缺页/上下文切换）与 CPU 时间是**每轮独立差值**（非单调量），顶层聚合取平均，语义为“典型单轮用量”。单位归一：Linux `ru_maxrss` 为 KB → ×1024 转字节，macOS 原值已为字节。
- **平台判据**：消费方按 `max_rss_bytes` 是否为 null 区分 Unix/Windows 字段集，不依赖 `environment.os_name` 字串匹配。

### 4.3 错误码（error.code）

`command_not_found` · `command_failed` · `invalid_duration` · `usage_error` · `timeout` · `cancelled`（Ctrl+C 中断计时，退出码 1）

## 5. 平台与编码规则

- 进程创建使用 `System.Diagnostics.Process`（跨平台）
- 超时终止使用 `Process.Kill(entireProcessTree: true)`（.NET 5+ 跨平台树杀进程）
- 命令解析：`--` 后的所有内容视为外部命令+参数；第一个 token 为可执行文件名，后续为其参数
- Windows 上命令查找遵循 PATHEXT 规则（由 OS 自动处理，因为使用 `UseShellExecute=false` + `FileName`）
- 资源采集的平台差异（v0.3）：Windows 读 `Process` 属性（存活期轮询峰值 + 退出后 CPU），Linux/macOS 以 `[LibraryImport("libc")]` 源生成 P/Invoke 调 `getrusage(RUSAGE_CHILDREN)` 取差值（macOS 由运行时映射到 libSystem，库名沿用仓内 `Pathx` 先例），其余平台降级 null；采集失败一律不影响计时与退出码（详见 §9）
- 所有文本输出按 UTF-8 编码

## 6. 非目标

- ❌ 不做性能剖析（profiling）——那是 dotnet-trace/perf 等专业工具的领域
- ❌ 不做持续监控/守护进程模式——那是 watchfile 的领域
- ❌ 不做环境隔离/沙箱执行
- ❌ 不做分布式基准测试
- ❌ 不做 GNU time `-f` 格式串：占位符即契约面庞大、`%x` 与退出码透传语义冲突、与双轨同源原则存在张力
- ❌ Windows/Linux/macOS 之外的平台不做资源采集（字段为 null）。v0.2 的“仅 Windows”限制已在 v0.3 以 `getrusage` 差值法解除
- ❌ 不用 `wait4`/自实现 `posix_spawn` 替换 .NET 的 wait 路径：差值法已满足精度需求，接管 wait 会重写超时/取消/进程树清理三条已验证路径（风险远大于收益）
- ❌ 不逐轮重读环境快照（每次调用只捕获一次，见 §9），也不采集 CPU 频率/负载等易变噪声量
- ❌ 不做 `compare` 子命令（违反 §1.1 平坦设计裁决；shell 组合 `--json` 已覆盖）
- ❌ 截至 v0.3 不做 stdin 批处理

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 参数解析 | 2.0.10 | 手写解析 | 全仓统一版本，成熟稳定 | ✅ |
| System.Diagnostics.Process | 子进程创建与管理 | BCL 内置 | — | .NET 标准库，跨平台 | ✅ |
| System.Diagnostics.Stopwatch | 高精度计时 | BCL 内置 | DateTime | Ticks 级精度，不受系统时钟调整影响 | ✅ |
| `libc.getrusage`（v0.3） | Linux/macOS 子进程资源采集 | OS 内置 | `/proc` 解析、`wait4`、`Process.PeakWorkingSet64`（Unix 不可用） | POSIX 标准接口；差值法无需接管 .NET 的 wait 路径，零第三方依赖 | ✅（`[LibraryImport]` 源生成） |
| `GC.GetGCMemoryInfo`（v0.3） | 环境快照的总可用内存 | BCL 内置 | `GlobalMemoryStatusEx`/`sysctl` P/Invoke | 零 P/Invoke 即得跨平台近似值，且语义与 .NET 运行时一致 | ✅ |

无需额外 NuGet 包（v0.3 引入首个 P/Invoke，仍为 OS 内置符号，无第三方依赖）。测试阶段依赖（xUnit + coverlet）不入发布物。

## 8. AOT 发布配置

csproj 采用 [conventions.md §9.2](../conventions.md) 标准模板（`PublishAot` + `InvariantGlobalization` + `StripSymbols`）。AOT 不支持交叉编译，各 RID 在对应平台编译（CI 矩阵见 conventions §11）。

| RID | 产物命名 |
|-----|----------|
| `win-x64` | `timex.exe` |
| `linux-x64` / `osx-arm64` | `timex` |

体积预算 <15MB，冷启动预算 <100ms。

v0.3 起 csproj 额外开启 `AllowUnsafeBlocks=true`：`[LibraryImport]` 源生成为 `getrusage` 生成的编组桩需要 unsafe 上下文（即使参数为 blittable struct 也如此，同 `Pathx/Core/PathPhysical.cs` 先例）；`struct rusage` 以 18 个 `long` 槽映射（平台布局易变处不用强类型字段名），不引入任何反射或动态加载，AOT 兼容性不变。

## 9. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Timex/` + `tests/Timex.Tests/`
- **分层（conventions §14）**：`Core/`（CommandTimer/DurationParser/TimexException/ExitCodes/ResourceSnapshot/UnixRUsage 纯函数与执行骨架）、`Output/`（Results/EnvironmentDto 数据模型与 JsonOut 序列化）、`Docs/`（HelpText 文档工件）、`Cli/`（GlobalOptions/RunContext/ConsoleMode/HelpAction/EnvironmentProbe/CommandRuntime 运行支撑）与 `Cli/Commands/`（RootCommand 装配）；`namespace Timex;` 保持不变（目录不映射命名空间，§14.3）。**v0.3 新增件的归层裁决**：`UnixRUsage` 的差值计算（`TryBuildDelta`）与 `RUsage` 结构映射是纯函数（不触系统调用）故归 `Core/`，平台限制只落在真正发起 P/Invoke 的 `Capture` 上；`EnvironmentProbe` 含环境读取副作用（Environment/RuntimeInformation/GC）故归 `Cli/`，捕获后以不可变对象注入 `Core`（对齐 `Whichx/Cli/ToolEnvironment.cs` 先例）；`EnvironmentDto` 为纯数据载体归 `Output/`，并在 `JsonOut` 的 `TimexJsonContext` 追加 `[JsonSerializable]` 注册（AOT 下遗漏则运行时失败）
- 核心逻辑纯函数化（CommandTimer、DurationParser、统计计算、ResourceSnapshot 聚合），与 I/O 分离
- `stddev_ms` 采用 Welford 单遍在线算法（数值稳定），与既有 min/max/total 同循环融合；样本标准差 N-1，`count < 2` 时为 0，`Math.Round(_, 3)` 对齐精度
- **百分位数（v0.3）**：`CommandTimer.Percentile(sorted, p)` 在已为 median 维护的排序副本上以**线性插值**求得（`rank = p*(n-1)`，`lower = floor(rank)`，按 `frac` 在相邻两值间插值），与 numpy/hyperfine 默认一致，无需额外排序开销；阈值 `count < 20 → null`（统计意义不足），与 `stddev_ms` 的 `count < 2 → 0` 形成**刻意的不一致**：0 对 stddev 是合理占位（单样本无离散度），对百分位却是错误陈述。人类轨 `Summary:` 以可空元组数组驱动渲染，null 行直接跳过（不留空行），因此 p95/p99 无需为人类轨单独分支
- **Unix 资源采集（v0.3）**：采用 `getrusage(RUSAGE_CHILDREN)` **差值法**——不替换 .NET 的 wait 路径；`WaitForExitAsync` 返回后子进程已被收割，rusage 已折入 RUSAGE_CHILDREN 累计量（POSIX 保证 wait 系调用返回前完成折算），前后快照差值即为该子进程的资源用量。`ru_maxrss` 为高水位标记**不可差值**，逐轮取 after 原值。单位归一化：Linux KB→bytes ×1024，macOS 原值已为字节；`timeval.tv_usec` 统一按低 32 位截断，规避 macOS 的 int32+填充位污染。合理性校验（差值非负、maxrss>0）失败降级 null，等同 v0.2 的非 Windows 行为。前快照在**停表之前**、后快照在**停表之后**取，syscall 耗时不混入挂钟时间；隐含前提为 timex 逐轮串行执行（两次快照之间不会有其它子进程被收割，差值不会串轮），预热轮的贡献已落在前快照基线内
- **环境快照（v0.3）**：采集逻辑归 Cli 层（`EnvironmentProbe.Capture()`，对齐 `Whichx/Cli/ToolEnvironment.cs` 先例），Core 仅透传不可变对象（`CommandTimer.ExecuteAsync` 的 `environment` 参数）。`total_memory_bytes` 取 `GC.GetGCMemoryInfo().TotalAvailableMemoryBytes`（**零 P/Invoke**），语义为 GC 可见总可用内存（近似物理内存，受 cgroup/Job Object 影响）；`os_arch` 统一转小写。每次调用**捕获一次**（不逐轮重读：一次计时内环境不变，逐轮重读只会引入噪声与开销），同一快照同时供给 `--json` 轨（恒定输出）与人类轨 `-v` 段（双轨同源）
- **Windows 资源采集为两阶段**（零 P/Invoke，全部读取包 try/catch 降级，非 Windows 首行短路返回 null；Linux/macOS 走上方 `UnixRUsage` 差值法路径）：
  - 阶段一 `ResourceSnapshot.SamplePeak(Process, ref peakWorkingSet, ref peakPaged)`——**进程存活期轮询采样峰值内存**。`CommandTimer.ExecuteOnceAsync` 在 `--resources` 且 Windows 时不走 `WaitForExitAsync`，改走 `WaitForExit(pollInterval)` 指数退避轮询（1ms 起、逐次倍增、上限 50ms），每次醒来 `Refresh()` 后读 `PeakWorkingSet64` / `PeakPagedMemorySize64` 并与已累计值取较大者。**设计缘由**：.NET 在进程退出后关闭内存查询句柄，届时读 `PeakWorkingSet64` 抛 `InvalidOperationException`，峰值只能在存活期取得；OS 内部维护真实峰值，轮询只负责“读出来”，故早期密集采样以覆盖短命命令、后期退避以降低长命命令的采样开销（每次仅 `Refresh` + 两次属性读，微秒级）。`WaitForExit(interval)` 在进程退出时立即返回，轮询本身不损计时精度。
  - 阶段二 `ResourceSnapshot.TryCapture(Process, peakWorkingSetBytes, peakPagedMemoryBytes)`——**进程退出后组合快照**：峰值内存直接采用阶段一所得（退出后已不可读），CPU 时间（`UserProcessorTime` / `PrivilegedProcessorTime` / `TotalProcessorTime`）在退出后读取（`GetProcessTimes` 作用于已退出进程句柄，可靠）。调用时机在 `stopwatch.Stop()` 之后、进程 `Dispose` 之前，资源读取耗时不混入挂钟时间。
  - 轮询**仅在 `--resources` 开启且 Windows 时激活**：未开启、或 Linux/macOS（差值法无需存活期轮询）时走原始 `await WaitForExitAsync(effective)`，计时路径与 v0.1 完全一致。取消令牌在进入轮询前与每次 `WaitForExit(pollInterval)` 返回后各检查一次（`WaitForExit(interval)` 本身不可中断，故检测延迟上界为一个轮询间隔），触发时统一走 `Kill(entireProcessTree: true)` 后映射为超时 124 或上抛 Ctrl+C。异常一律降级——采样落空至多导致峰值偏低（下界估计，见 §4.2），绝不影响计时主流程、结果数据与退出码。
  - 预热轮照常执行但结果被丢弃，故不采集资源（省去被丢弃的存活期轮询开销）；顶层聚合 `Aggregate` 为纯函数，**按数据而非按 OS 分派平台**（任一项含 Unix 字段即走 Unix 聚合，避免平台名单在两处漂移）：Windows 路径 peak 取各轮 max、CPU 取各轮 avg；Unix 路径 `max_rss` 取各轮 max、CPU 三分量与四个计数取各轮 avg（计数四舍五入为整数）；均忽略 null 项，全 null 时返回 null。
  - 人类轨与 `-vv` 诊断行的**字段集按数据分派**（`ResourceSnapshot.IsUnix` 即 `MaxRssBytes is not null`）：Windows 报峰值内存四行（与 v0.2 逐字节一致），Unix 报最大常驻集 + CPU 三行 + 缺页/上下文切换四行；平台支持面由 `ResourceSnapshot.PlatformSupported` 单一判据提供（人类轨“不支持”说明与 Cli 层 `-v` 提示共用）。
- 命令级 golden/snapshot 测试，人类轨与 `--json` 轨双覆盖
- 每条 §2.3 示例均有对应测试
- 必测跨平台用例：
  - Windows vs Linux 进程启动与超时终止行为
  - 进程树清理（`Kill(entireProcessTree: true)`）
  - 超时边界（精度容差 ±20%）
  - 被测命令非 0 退出码时的行为（timex 仍返回 0）
  - 资源采集在不支持的平台降级 null（不抛异常）；Linux/macOS 上 `UnixRUsage.TryBuildDelta` 的差值/高水位/单位归一与合理性校验降级（合成快照纯函数单测，不依赖真实内核）
  - `struct rusage` 布局与内核 ABI 对齐（尺寸/偏移断言），macOS `tv_usec` 填充位污染的高位截断用例
  - `--resources` 人类轨 `Resources:` 段与 `--json` 轨同源（Windows 四行指标 / Unix 八行指标 / 不支持平台的提示行；未开启时两轨都不产出）
  - 多轮 `--resources` 聚合：Windows 顶层 `peak_working_set_bytes` 等于各轮最大值、Unix 顶层 `max_rss_bytes` 等于各轮最大值，`user_cpu_ms` 等于各轮平均值
  - `-v` ConfigNote 尾段的资源开关状态（`资源采集 开/关`）与不支持平台提示行
  - **百分位（v0.3）**：`count < 20` 时 `p95_ms`/`p99_ms` 为 null（JSON 轨字段仍存在）、`count = 20` 时线性插值值与手算一致、全同值样本 p95=p99=min=max；人类轨 `Summary:` 在 20 轮时出 p95/p99 行、在 3 轮时**不出**该行
  - **环境快照（v0.3）**：`EnvironmentProbe.Capture()` 六字段均非空且 `processor_count > 0`/`total_memory_bytes > 0`；`--json` 轨恒定包含 `result.environment`（即使单轮、未开 `--resources`）；人类轨默认**不含** `Environment:` 段、`-v` 时包含（双轨同源验证）
