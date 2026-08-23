# timex — 命令计时器

> 状态：设计定稿 · 技术栈：C#/.NET · 版本目标：0.1.0
> 遵循 [docs/conventions.md](../conventions.md) 全局契约

## 1. 一句话定位

timex 测量任意命令的执行时间，支持多轮重复计时、预热与超时控制，输出 min/max/avg/median 统计；**不修改系统状态**。

## 2. 命令面

```
timex [options] -- <command> [arguments...]
```

入口形态论证（conventions §1.1）：timex 只有一个核心动作——"给一条命令计时"，没有相互独立的操作或工作流，故采用**平坦式**（无子命令）。被计时的命令及其参数一律置于 `--` 之后，避免与 timex 自身选项混淆。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| **v0.1（第一版）** | 单次/多轮计时、预热、超时、统计输出 | 最小可用集 |
| v0.2+（扩展） | `compare` 子命令、百分位数、环境快照 | 后续扩展 |

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4） |
| `-q, --quiet` | 只输出平均值 |
| `-v, --verbose` | 详细模式（输出每轮的 stdout/stderr） |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本 |

本工具无修改系统状态的操作，不提供 `--dry-run`。

### 2.2 工具选项

| 选项 | 默认 | 说明 |
|------|------|------|
| `--runs <N>` | 1 | 执行轮数（正整数） |
| `--warmup <N>` | 0 | 预热轮数（不计入统计） |
| `--timeout <duration>` | 无 | 单轮超时（格式：`500ms`, `5s`, `1.5s`, `1m`, `1m30s`） |

### 2.3 示例（即契约）

```bash
timex -- dotnet build                          # 单次计时
timex --runs 5 --warmup 1 -- dotnet build      # 1 轮预热 + 5 轮统计
timex --timeout 10s -- long-running-app        # 超时 10s 后终止
timex --json --runs 3 -- echo hello            # JSON 机器轨输出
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

## 4. JSON 输出

### 4.1 Envelope

成功示例：

```json
{
  "tool": "timex",
  "version": "0.1.0",
  "command": "timex",
  "ok": true,
  "result": {
    "command": "dotnet build",
    "runs": 5,
    "warmup_runs": 1,
    "timings": [
      { "run": 1, "duration_ms": 1234.5, "exit_code": 0 },
      { "run": 2, "duration_ms": 1189.2, "exit_code": 0 }
    ],
    "statistics": {
      "count": 5,
      "min_ms": 1100.0,
      "max_ms": 1350.0,
      "avg_ms": 1220.5,
      "median_ms": 1210.0,
      "total_ms": 6102.5
    }
  },
  "error": null
}
```

出错示例：

```json
{
  "tool": "timex",
  "version": "0.1.0",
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
| `timings` | array | 每轮结果 `{ run, duration_ms, exit_code }` |
| `statistics` | object | `{ count, min_ms, max_ms, avg_ms, median_ms, total_ms }` |

所有时间字段单位为毫秒（double），保留 1 位小数。人类轨与机器轨来自同一数据模型（conventions §3.1）。

### 4.3 错误码（error.code）

`command_not_found` · `command_failed` · `invalid_duration` · `usage_error` · `timeout`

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
- ❌ v0.1 不做 `compare` 子命令（v0.2 预留）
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
- 核心逻辑纯函数化（CommandTimer、DurationParser、StatisticsCalculator），与 I/O 分离
- 命令级 golden/snapshot 测试，人类轨与 `--json` 轨双覆盖
- 每条 §2.3 示例均有对应测试
- 必测跨平台用例：
  - Windows vs Linux 进程启动与超时终止行为
  - 进程树清理（`Kill(entireProcessTree: true)`）
  - 超时边界（精度容差 ±20%）
  - 被测命令非 0 退出码时的行为（timex 仍返回 0）
