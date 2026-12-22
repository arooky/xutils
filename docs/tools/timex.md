# timex — 命令计时器

> 版本：v0.7.1 · 技术栈：C#/.NET · 修订：2026-12-22 · 输出隔离任务

[日常用法与示例](../user/tools/timex.md) · [源码版本核对](../workflow/version-index.md)

> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> v0.5.0 新增成对选项 `--min-time D --max-runs N`：按未舍入的累计测量时长或测量轮次上限停止。不改单轮 `--timeout`、资源定义、统计公式与子进程输出继承。v0.4.1 的超大 `--timeout` 收口保持有效。

## v0.7 子进程输出策略

```text
timex [options] [--discard-child-output | --child-output-dir DIR] -- COMMAND [ARGS...]
```

- 与常用计时工具的输出控制一致，将被测程序的输出去向与计时报告分开选择。默认仍直接继承标准输入、输出和错误，`--json` 本身不重定向任何子进程流。两项新选项均要求命令行中实际写出 `--`，不可重复、互斥、不能和生成手册或补全同用，错误返回 `usage_error` / 2。分隔符之后仍按原样转交参数。
- `--discard-child-output` 并行读取并丢弃子进程标准输出和标准错误。`--child-output-dir DIR` 在用户提供的已有可信目录内独占新建 `stdout.bin` 和 `stderr.bin`。二者都保留标准输入。选项改变子进程看到的输出设备，可能影响缓冲、颜色和耗时。比较时请保持策略与磁盘条件一致。
- 文件模式在首次启动前开好两个文件。预热和正式轮共用同一对文件，每个流按实际轮次连续保存原字节，不插入分隔符、不重编码，不保证两个流之间的全局顺序。输出可能包含机密，目录应仅允许可信用户访问。已有路径绝不覆盖，不主动删除或替换文件。目录不可用、创建冲突、写入或收尾失败返回 `child_output_error` / 1，无成功结果。打开失败不启动子进程。中途失败、取消或超时可能留下空文件或部分字节，请换目录重试。
- 子进程退出后等待两个管道结束，计时包含管道读取写出。单轮超时和取消覆盖收尾，仍为 `timeout` / 124 和 `cancelled` / 1。若后台后代继续持有管道，直接子进程退出后最多再等 3 秒，届时按输出失败中止，不接管已经独立运行的后代。不设置超时时，仍允许被测命令本身持续运行。
- 成功报告结构不变。`--json` 配合任一隔离选项可独立解析 stdout。非零子进程退出仍记入各轮，计时成功仍返回 0。报告仍含命令参数，请勿把秘密写在参数中。验收覆盖三流继承、多轮原字节、大双流、失败轮、取消、超时、文件冲突及帮助首例。

## v0.6.2 日常帮助

把一次计时放到选项之前，提示预热及重复执行的副作用。前 15 行提供首条实际调用，完整参数继续可查。原有命令、数据输出和退出码不变。双平台验收

## v0.6.1 兼容补丁

普通文件重定向及双流合写保留实际写入顺序。详见共享标准流修复与验收。

同时恢复已有用法错误契约：使用物理 `--` 时，其前未知选项返回 `usage_error`/2且不启动子进程；其后参数逐字交给子命令。未写物理 `--` 时，已有隐式命令和已知 runner 选项的双重归属保持；help/version仍先短路。原T11旧产物未知flag启动负例保留，新版以真实journal负例与前后分隔正例验收。验收与独立产品标签见本批记录。

## 1. 一句话定位

timex 测量任意命令的执行时间，支持固定轮次、按累计测量时长自动采样、预热与超时控制，输出 min/max/avg/median/stddev/p95/p99 统计；计时器不改变系统环境，被测命令按用户选择执行。

## 2. 命令面

```
timex [options] -- <command> [arguments...]
timex --completion <bash|zsh|pwsh>
timex --man
```

入口形态论证（conventions §1.1）：timex 只有一个核心动作——"给一条命令计时"，没有相互独立的操作或工作流，故采用**平坦式**（无子命令）。被计时的命令及其参数一律置于 `--` 之后，避免与 timex 自身选项混淆。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| **v0.1（已发布）** | 单次/多轮计时、预热、超时、min/max/avg/median/total 统计、双轨输出 | 最小可用集 |
| **v0.2（已发布）** | conventions §14 四层分层（行为零变化）、统计新增 `stddev_ms`、`--resources` Windows 资源报告 | 分层 + 统计扩展 + Windows 资源采集 |
| **v0.3（已发布）** | ① 百分位数 `p95_ms`/`p99_ms`（`count < 20` → null）；② 环境快照 `result.environment`（`--json` 轨恒定输出，人类轨 `-v` 显示）；③ 跨平台资源采集（Linux/macOS 走 `getrusage(RUSAGE_CHILDREN)` 差值法） | 统计深化 + 复现性上下文 + 资源采集跨平台 |
| v0.4（已发布） | ① Unix 峰值内存诚实化：`ru_maxrss` 不可做差，逐轮仅在创新高时给出，否则 `null`；Linux 存活期读 `/proc/<pid>/status` 的 `VmHWM` 作为该轮直接子进程高水位下界；② 失败轮次默认仍记录且 timex 仍返回 0，但人类轨 stderr 提示、`statistics.nonzero_runs` 计数，`--exclude-failures` 使非 0 轮不进入 min/max/avg/p95 | 已实现并以 `timex-v0.4.0` 打标签；当时 envelope `version` 为 `0.4.0` |
| v0.4.1（已发布） | 无新 flag。单段或累计后无法落入 `TimeSpan` 的 `--timeout` 视为非法时长（`invalid_duration` / 退出码 3）；`0s` / `0ms` 仍非法 | 不扩命令面、不升 minor、不改资源采集与统计语义；已发布 `timex-v0.4.1`（本版不覆盖） |
| v0.5.0（已发布） | 成对选项 `--min-time D --max-runs N`：累计未舍入测量时长达到 D，或完成 N 轮测量后停止 | 与显式 `--runs` 互斥；预热不计入预算；未开启时 JSON 不写 `sampling`。envelope 与 `-V` 为 `0.5.0`；不覆盖 `timex-v0.4.1` |
| v0.5.1（已发布） | 标准流 UTF8、长合法超时及解析期 JSON 错误修复 | 当时捕获流验收不能证明真实屏幕，0.6另补 CP936 真屏幕红绿对照 |
| v0.6.0（已发布） | 任务帮助、补全/手册、真实终端输出、命令绑定定位与按实际轮次分配 | 保留隐式双重归属与已有响应文件行为；子进程三流仍直接继承 |
| v0.7.0 | 可选丢弃或分开保存子进程输出 | 仅在显式选用时改变输出，详见文首 |
| v0.7.1 | 启动前复核取消和单轮时限，拒绝换算为零的时长 | 见 §2.2.1 |

v0.4.1 兼容：命令面、退出码、资源字段与统计语义与 v0.4.0 相同，仅 envelope `version` 为 `0.4.1`；超大 `--timeout` 不再漏出未捕获异常。超时仍必须大于 0。

v0.5.0 兼容：不传 `--min-time` / `--max-runs` 时，命令面、退出码、资源字段、统计公式和 JSON 形状与 v0.4.1 相同；唯一允许的字节差异是 envelope `version` 与 `-V` 变为 `0.5.0`。开启自动采样后 `result.runs` 为实际测量轮数，并额外写出 `result.sampling`。

`compare` 子命令已从路线图移出：违反 conventions §1.1 平坦设计裁决，shell 组合 `--json` 输出已覆盖对比需求（见 §6 非目标）。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4） |
| `-q, --quiet` | 只输出平均值 |
| `-v, --verbose` | 详细模式（可叠加，说明一律写 stderr）：`-v` 输出计时配置（固定轮数或自动采样目标与上限/预热/超时/资源采集/排除失败轮开关）与逐轮非 0 退出标注，并在人类轨结果块末尾追加 `Environment:` 段（os/arch、cpus、memory、cwd；环境快照属结果数据，随人类轨走 stdout），`-vv` 每轮结束追加资源诊断行（仅 `--resources`，字段集按平台分派：Windows 报峰值内存、Linux 报该轮 `VmHWM` 下界、macOS 仅在该轮创新高时报 `ru_maxrss`），`-q` 时全部抑制；被计时命令默认继承 timex 的标准句柄，显式输出策略见 §2.2。**v0.4**：非 0 退出的摘要提示在人类轨默认写出（不必 `-v`）；`--json` 轨只把计数放进 `statistics.nonzero_runs`，不额外写 stderr |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本 |
| `--completion <bash\|zsh\|pwsh>` | 单独生成当前会话可加载的补全脚本，不启动命令、不写 profile |
| `--man` | 单独输出完整手册，不启动命令 |

本工具无修改系统状态的操作，不提供 `--dry-run`。

### 2.2 工具选项

| 选项 | 默认 | 说明 |
|------|------|------|
| `--runs <N>` | 1 | 执行轮数（正整数） |
| `--warmup <N>` | 0 | 预热轮数（不计入统计） |
| `--timeout <duration>` | 无 | 单轮超时（格式：`500ms`, `5s`, `1.5s`, `1m`, `1m30s`）。必须大于 0。单段或累计后不是有限值，或超出 `TimeSpan`，为 `invalid_duration` / 退出码 3 |
| `--discard-child-output` | false | 丢弃两路子输出，需显式 `--`，不能同时保存 |
| `--child-output-dir DIR` | 无 | 在已有目录独占新建两份输出文件，需显式 `--`，不能同时丢弃 |
| `--resources` | false | 采集被计时命令的资源用量（Windows/Linux/macOS **全平台支持，字段集因平台而异**：Windows 报峰值工作集/分页内存 + CPU 三分量，Linux/macOS 报最大常驻集 + CPU 三分量 + 缺页/上下文切换四计数；其余平台字段为 null，`-v` 时 stderr 提示不支持）。Windows 峰值内存为尽力而为的下界估计；Unix `max_rss_bytes` **不是**可做差的累计 CPU，见 §4.2 |
| `--exclude-failures` | false | **v0.4**：非 0 退出轮次仍写入 `timings[]` 且 timex 仍返回 0，但不进入 `statistics` 的 min/max/avg/median/stddev/total/p95/p99；`statistics.nonzero_runs` 仍计全部非 0 轮。默认关闭（失败轮进入统计，与 v0.3 兼容）。**v0.5**：只影响上述时间统计，不追加补成功轮次，也不改变资源聚合与采样预算 |
| `--min-time <duration>` | 无 | **v0.5**：自动采样的累计测量目标。时长语法与 `--timeout` 相同，必须为正且可落入 `TimeSpan`。必须与 `--max-runs` 同时出现 |
| `--max-runs <N>` | 无 | **v0.5**：自动采样的测量轮次上限，整数闭区间 `1..100000`。必须与 `--min-time` 同时出现 |

#### 2.2.1 `--timeout`（v0.1 起，v0.4.1 收口）

时长格式：`500ms`、`5s`、`1.5s`、`1m`、`1m30s`；单位 ∈ `ms|s|m`；可多段相加；允许前后空白。必须 **大于 0**：`0s` / `0ms`、负值、缺单位、未知单位均为非法。单段或累计后不是有限值，或超出 `TimeSpan` 可表示范围，同样是 `error.code="invalid_duration"`，退出码 **3**（`DurationParser` 将此处的 `OverflowException` 转为输入错误；入口另对标准流失败和非内存耗尽、非取消的异常提供失败兜底，不替代时长校验）。

从 v0.7.1 起，先累计各段再转换为 `TimeSpan`，换算结果须至少一刻度（0.0001ms）。`--timeout` 和 `--min-time` 都拒绝 `0.00001ms`，返回 3，不创建子命令输出文件，也不启动预热。刻度是参数表示精度，实际调度无法保证百纳秒级响应。

预热、固定轮次与自动采样共用启动检查。轮次之间和实际启动之前观察到调用方取消或控制台中断时返回 1 / `cancelled`。启动前还会按单调时钟检查本轮剩余时长，已到期就直接返回 124 / `timeout`。同时观察到取消与到期时优先处理取消。最终检查与系统创建进程之间仍存在时间窗口，已经启动的进程沿用终止进程树和回收逻辑。

本机 Linux 对照中，`timeout 1s true` 静默返回 0，`timeout 0.03s sleep 1` 静默返回 124。Timex 沿用超时码 124，同时区分用户取消和非法时长，以免把无效配置当成已执行的计时任务。

#### 2.2.2 `--min-time` / `--max-runs`（v0.5）

两项必须同时出现，并与**显式** `--runs` 互斥。只写其中一项、同一选项重复出现，或与命令行上写出的 `--runs` 同时出现，都在启动子进程前返回退出码 **2**（`usage_error`）。未写出的 `--runs` 仍取默认 1，不构成冲突。

`D` 走 §2.2.1 的时长语法。非正、无法解析，或单段/累计后无法落入 `TimeSpan`，为 `invalid_duration` / 退出码 **3**。`N` 必须是 `1..100000` 的整数；空值、非整数或越界为 `invalid_max_runs` / 退出码 **3**。缺 token（flag 在但没有值）仍是用法错误 **2**。

开启后忽略默认 `--runs`。先按既有规则跑完 `--warmup`（含单轮 `--timeout`），再开始测量预算。预热轮不计累计时间、不计 `result.runs`、不采集资源，也不进入 `timings[]`。

测量轮顺序执行。每一轮把**未舍入**的实际测量时长加入累计；停止比较用这份累计，不能把已经保留三位小数的 `duration_ms` 再加总。达到 `D`（累计 ≥ 目标）或完成 `N` 轮即停止，先发生者为准。同一轮两项都满足时 `stop_reason` 为 `min_time`。非 0 退出的测量轮同样消耗时间和轮次；`--exclude-failures` 只把这些轮排除出既有时间统计，不补跑成功轮。资源聚合仍对 `timings[]` 里已有的快照按 v0.4 规则计算。

`D` 是累计测量目标，不是墙钟硬截止。当前轮仍只受既有单轮 `--timeout` 与取消控制。超时仍是 **124**，取消仍是 `cancelled` / **1**，都不会改成“采样未完成”的新退出码，也不输出半份成功 envelope。达到 `N` 但累计未达到 `D` 是正常完成：退出码 **0**，`target_met` 为 false。

`result.runs` 为实际完成的测量轮数（1..N），不是请求的上限。未开启自动采样时不写 `result.sampling`，成功 JSON 除 `version` 外与 v0.4.1 相同。`-q` 仍只输出平均毫秒数。人类轨在非 quiet 时显示目标、实际累计、是否达标和停止原因，与 `sampling` 同源。

### 2.3 示例（即契约）

```bash
timex -- dotnet build                          # 单次计时
timex --runs 5 --warmup 1 -- dotnet build      # 1 轮预热 + 5 轮统计
timex --timeout 10s -- long-running-app        # 超时 10s 后终止
timex --json --runs 3 -- git diff --quiet     # Git工作区中的静默命令，得到完整JSON
timex --runs 10 --resources -- dotnet build    # 10 轮统计 + 资源报告（Windows/Linux/macOS）
timex --runs 30 --json -- dotnet test          # 30 轮统计含 p95/p99 百分位与环境快照
timex --runs 5 --exclude-failures -- flaky-cmd # 5 轮计时，非 0 轮不进入统计
timex --min-time 2s --max-runs 20 -- dotnet build # 累计测量到 2s 或 20 轮即停
```

默认子进程输出与报告共享通道；上面的 dotnet build/test 会自行输出，带 --json 也不意味着整个 stdout 是单份 JSON。需要完整 JSON 时可显式丢弃或分开保存两路子输出。当前 -h 的八条示例逐条实测。

### 2.4 stdin 批处理

截至 v0.4 不支持 stdin 批处理。见 §6 非目标。

## 3. 退出码表

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 所有轮次执行完成（被测命令可能非 0，timex 仍报告成功） |
| 1 | 一般性失败 | 被计时命令无法启动（找不到可执行文件或权限不足）、取消、子输出隔离失败、标准流读写失败或入口兜底失败 |
| 2 | 用法错误 | 缺少命令参数、非法 flag、`--runs 0`；`--min-time` / `--max-runs` 缺项、重复，或与显式 `--runs` 冲突 |
| 3 | 输入无效 | `--timeout` 或 `--min-time` 格式非法、非正（含 `0s` / `0ms`），或单段/累计超出 `TimeSpan`；`--max-runs` 不是 `1..100000` 的整数 |
| 4 | 资源不存在 | 全局保留；本工具不直接产生，命令启动失败沿用 1 |
| 5 | 权限不足 | 全局保留；本工具不直接产生，命令启动权限不足沿用 1 |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | `--timeout` 到期，子进程被终止（对齐 GNU timeout） |

截至 v0.7.1 实际可能出现的退出码：0、1、2、3、124；4、5 与 10-63 保留。超大 `--timeout` / `--min-time` 仍是 3，不是未捕获异常。`--exclude-failures` 不改变退出码。自动采样达到轮次上限但未达到目标仍是 0。

**退出码透传语义（红线）**：timex 的职责是"给命令计时"，计时这件事只要完成就返回 0。被计时命令自身的非 0 退出码**不透传为 timex 的退出码**，只体现在结果数据的 `timings[].exit_code` 中（`-v` 时额外在 stderr 标注该轮次）。只有 timex 自身的错误（命令无法启动或隔离子输出失败=1、用法错误=2、输入无效=3、超时=124）才改变退出码。

## 4. JSON 输出

### 4.1 Envelope

成功示例（Windows）：

```json
{
  "tool": "timex",
  "version": "0.7.1",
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
      "p99_ms": null,
      "nonzero_runs": 0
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

> 上例为 `timex --runs 5 --warmup 1 --resources -- dotnet build` 在 Windows 上的输出（`timings` 仅列出前 2 轮，其余 3 轮同形）。未开启自动采样，故对象里**没有** `sampling` 键。逐轮 `resources` 与顶层聚合 `resources` 形状完全相同；顶层聚合中 peak 取各轮最大值（故 `104857600` 即第 1 轮）、CPU 取各轮平均值（5 轮平均后为 `320.5`/`88.25`/`408.75`）。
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
  "version": "0.7.1",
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
| `runs` | int | 测量轮数。固定 `--runs` 时等于请求轮数；自动采样时等于实际完成的测量轮数（不含预热） |
| `warmup_runs` | int | 预热轮数 |
| `timings` | array | 每轮结果 `{ run, duration_ms, exit_code, resources }`；`resources` 为可空对象（未开 `--resources` 或平台不支持时为 null） |
| `statistics` | object | `{ count, min_ms, max_ms, avg_ms, median_ms, stddev_ms, total_ms, p95_ms, p99_ms, nonzero_runs }` |
| `statistics.p95_ms` / `statistics.p99_ms` | double? | **v0.3 新增**：百分位耗时，线性插值算法 `rank = p*(n-1)`（与 numpy/hyperfine 默认一致）；`count < 20` 时为 **null**（样本不足，百分位无统计意义）。人类轨 `Summary:` 在 null 时整行省略 |
| `statistics.nonzero_runs` | int | **v0.4 新增**：`timings[]` 中 `exit_code != 0` 的轮次数（含被 `--exclude-failures` 排除出其余统计量的轮次）。人类轨多轮 `Summary:` 在 `> 0` 时追加 `nonzero` 行（单位为轮，不是 ms） |
| `resources` | object? | 顶层聚合资源用量（字段集见下三行）；未开 `--resources` 或平台不支持时为 null |
| `resources.peak_working_set_bytes` / `resources.peak_paged_memory_bytes` | long | **Windows 专属**（存活期轮询采样，为真峰值的下界）；Unix 无对应量，恒为 **0** |
| `resources.user_cpu_ms` / `privileged_cpu_ms` / `total_cpu_ms` | double | **全平台**：Windows 读 `GetProcessTimes`，Linux/macOS 取 `ru_utime`/`ru_stime` 差值；三者各自独立保留 3 位小数 |
| `resources.max_rss_bytes` / `minor_page_faults` / `major_page_faults` / `voluntary_context_switches` / `involuntary_context_switches` | long? | **Unix 专属**：缺页/上下文切换为每轮 `getrusage` 差值；`max_rss_bytes` 见下条。Windows 五字段恒为 **null**。**v0.4 平台判据**改为 `minor_page_faults` 是否为 null（Unix 成功采集时该字段为数字，可为 0）；不再用 `max_rss_bytes` 判平台——未创新高或采样失败时它可为 null |
| `resources.max_rss_bytes`（逐轮） | long? | **v0.4 语义修正**：不是把 `ru_maxrss` 做差。Linux 为该轮直接子进程 `VmHWM` 存活期采样（下界，单位字节）；macOS（及 Linux 采样失败时的回退）仅当本轮 `ru_maxrss` **严格大于**前快照时给出 after 原值（此时才等于该轮峰值），否则 **null**（未知，且 ≤ 既有水位）。预热轮会被 wait，其高水位留在前快照里，不再抬高「未创新高」的计时轮。顶层聚合取各轮非 null 的 max；若全部为 null 则顶层亦为 null。**不是**进程树同时占用之和 |
| `environment` | object | **v0.3 新增**：环境快照，`--json` 轨**恒定输出**（与 `--runs`/`--warmup`/`--resources` 无关）；人类轨仅 `-v` 及以上追加 `Environment:` 段（只展 os/arch、cpus、memory、cwd 四行，`os_version` 仅机器轨输出）。子字段见下 |
| `environment.os_name` | string | `RuntimeInformation.OSDescription`（Windows 形如 `Microsoft Windows 10.0.26200`，Linux 为发行版描述，macOS 形如 `macOS 15.1`） |
| `environment.os_version` | string | `Environment.OSVersion.Version`（Windows 为 OS 版本号，Unix 为内核版本） |
| `environment.os_arch` | string | 小写架构标识：`x64` / `arm64` / `x86` / `arm` |
| `environment.processor_count` | int | `Environment.ProcessorCount`（受 cgroup CPU 配额/Job Object 亲和性影响，不等于物理核心数） |
| `environment.total_memory_bytes` | long | `GC.GetGCMemoryInfo().TotalAvailableMemoryBytes`：**GC 可见总可用内存**（近似物理内存，受 cgroup/Job Object 限制影响，**不是精确物理内存**） |
| `environment.cwd` | string | 调用时的工作目录（原样输出不归一；Windows 为反斜杠形式，JSON 中 `\\` 转义） |
| `sampling` | object? | **v0.5**：仅自动采样时出现；未开启时**省略该键**（不是 `null`）。人类轨 `Sampling:` 与之同源；`-q` 不打印 |
| `sampling.min_time_ms` | double | 目标时长的毫秒数，保留 3 位小数 |
| `sampling.max_runs` | int | 测量轮次上限 `N` |
| `sampling.elapsed_ms` | double | 各测量轮未舍入时长之和，再保留 3 位小数。不是 `statistics.total_ms`（后者仍是已舍入 `duration_ms` 之和，可在 0.001 ms 边界与 `elapsed_ms` 不同） |
| `sampling.target_met` | bool | 未舍入累计是否 ≥ 目标。达到 `N` 但未达标时为 false，进程仍退出 0 |
| `sampling.stop_reason` | string | `min_time` 或 `max_runs`。同一轮两项都满足时为 `min_time` |

时间字段单位为毫秒（double）。**精度校准**：JSON 轨的逐轮耗时、全部统计字段（含 `stddev_ms`、`p95_ms`、`p99_ms`）以及 `sampling.min_time_ms` / `sampling.elapsed_ms` 保留 3 位小数；人类轨表格 ms 列、`Summary:`、`Sampling:` 的目标/实际与 `-q` 输出保留 1 位小数。停止判定使用未舍入累计，不用这三位小数。自动采样成功示例（字段顺序同一次序列化；此处只列 `sampling`）：

```json
"sampling": {
  "min_time_ms": 2000.0,
  "max_runs": 20,
  "elapsed_ms": 2001.25,
  "target_met": true,
  "stop_reason": "min_time"
}
```

达到上限但未达标时 `target_met` 为 false、`stop_reason` 为 `max_runs`，`ok` 仍为 true。`stddev_ms` 为样本标准差（N-1 无偏估计），`count < 2` 时为 0；`p95_ms`/`p99_ms` 在 `count < 20` 时为 null。两者阈值行为**刻意不一致**：0 对标准差是合理占位（单样本无离散度），但对百分位是错误陈述（会被误读为“p95 就是 0 ms”），故宁可置 null。人类轨与机器轨来自同一数据模型（conventions §3.1）。

**资源字段语义**：

- **Windows（v0.2 起）**：`peak_working_set_bytes` / `peak_paged_memory_bytes` 是**尽力而为的下界估计**，不是精确峰值——采样只在进程确证存活时进行，最后一次采样与真实退出之间存在 ≤ 轮询间隔（1ms 起指数退避至 50ms 上限）的盲区；因 OS 侧峰值单调不减，报告值恒 ≤ 真峰值（**绝不高估**），但存活期 <1ms 的亚毫秒命令可能只采到一次极小值而明显低报（极短命命令建议配 `--runs` 多轮取最大以收窄误差）。`*_cpu_ms` 在进程退出后一次性读取，无此盲区。采集机制见 §9。
- **Linux/macOS CPU 与计数（v0.3 起）**：四个计数与 CPU 时间是**每轮独立差值**（可减），顶层聚合取平均，语义为“典型单轮用量”。单位归一：Linux `ru_maxrss` 为 KB → ×1024 转字节，macOS 原值已为字节。
- **Unix 峰值（v0.4）**：`ru_maxrss` 是高水位，**禁止做差**。逐轮不得把「截至目前的跨轮最大值」宣传为该轮峰值。Linux 优先用该 pid 的 `VmHWM` 存活期采样（直接子进程下界，与 Windows `PeakWorkingSet64` 同构，仍**不是**进程树之和）。macOS 无 `/proc`：仅在本轮抬高 `RUSAGE_CHILDREN.ru_maxrss` 时报告 after 原值，否则 null。Linux man：`RUSAGE_CHILDREN` 的 `ru_maxrss` 是最大单个孩子的 RSS，不是进程树同时占用。
- **平台判据（v0.4）**：消费方按 `minor_page_faults` 是否为 null 区分 Unix/Windows 字段集，不依赖 `max_rss_bytes`，也不依赖 `environment.os_name` 字串匹配。

### 4.3 错误码（error.code）

`command_not_found` · `command_failed` · `child_output_error` · `invalid_duration` · `invalid_max_runs` · `usage_error` · `timeout` · `cancelled`（Ctrl+C 中断计时，退出码 1）

`invalid_max_runs`（v0.5）：`--max-runs` 的 token 不是 `1..100000` 的整数。退出码 **3**。缺项、重复和与显式 `--runs` 的冲突仍是 `usage_error` / **2**，不占用这个码。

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
- ❌ 截至 v0.4 不做 stdin 批处理
- ❌ 不把 Unix 峰值宣传为进程树同时占用或精确每轮 RSS；不做 `wait4` 替换 .NET wait 路径（v0.3 非目标仍有效）
- ❌ 不做 hyperfine 式默认中止、离群检测、markdown/csv 导出（已有 `--json`）
- ❌ v0.5 不做 `compare`、prepare/cleanup、失败重试、命令重放、离群剔除或环境隔离。自动采样只按累计测量时长和轮次上限停止，不改上述非目标
- ❌ 不把 `--min-time` 做成墙钟硬截止，采样本身不改变子进程输出策略

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 参数解析 | 2.0.10 | 手写解析 | 全仓统一版本，成熟稳定 | ✅ |
| System.Diagnostics.Process | 子进程创建与管理 | BCL 内置 | — | .NET 标准库，跨平台 | ✅ |
| System.Diagnostics.Stopwatch | 高精度计时 | BCL 内置 | DateTime | Ticks 级精度，不受系统时钟调整影响 | ✅ |
| `libc.getrusage`（v0.3） | Linux/macOS 子进程资源采集 | OS 内置 | `/proc` 解析、`wait4`、`Process.PeakWorkingSet64`（Unix 不可用） | POSIX 标准接口；差值法无需接管 .NET 的 wait 路径，零第三方依赖 | ✅（`[LibraryImport]` 源生成） |
| `GC.GetGCMemoryInfo`（v0.3） | 环境快照的总可用内存 | BCL 内置 | `GlobalMemoryStatusEx`/`sysctl` P/Invoke | 零 P/Invoke 即得跨平台近似值，且语义与 .NET 运行时一致 | ✅ |

无需额外 NuGet 包（v0.3 引入首个 P/Invoke；v0.4 Linux `VmHWM` 读 `/proc` 文本，仍无第三方依赖）。测试阶段依赖（xUnit + coverlet）不入发布物。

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
- **Unix 资源采集（v0.3 差值 + v0.4 峰值诚实化）**：CPU/缺页/上下文切换仍用 `getrusage(RUSAGE_CHILDREN)` 差值法，不替换 .NET wait 路径。`ru_maxrss` **禁止做差**：`TryBuildDelta` 仅当 after > before 时写入 `max_rss_bytes`，相等则为 null（未知）。Linux `--resources` 时与 Windows 同走存活期轮询，读 `/proc/<pid>/status` 的 `VmHWM`（KB→字节）覆盖逐轮 `max_rss_bytes`（直接子进程下界；`/proc` 解析为纯函数 `ParseVmHwm` 便于单测）。macOS 无 `/proc`，仍走 `WaitForExitAsync` + 创新高才报告。合理性校验改为差值非负、`ru_maxrss >= 0`（不再因 maxrss==0 整块丢弃）。前快照在停表之前、后快照在停表之后；预热轮不采集，但其 wait 已折入前快照，故未创新高的计时轮不会再把预热峰值写成「该轮峰值」。`IsUnix` 以 `MinorPageFaults is not null` 为准。
- **失败轮次（v0.4）**：`ComputeStatistics` 增加 `nonzero_runs`；`--exclude-failures` 时只对 `exit_code == 0` 的轮次算 min/max/avg 等，`timings[]` 仍含失败轮。人类轨非 `-q` 时默认 stderr 提示非 0 轮次数；`--json` 不额外写 stderr。不默认中止、不改 timex 退出码。
- **超大超时（v0.4.1）**：`DurationParser` 在单段换算或累计后不是有限值，或 `TimeSpan.FromMilliseconds` 抛 `OverflowException` 时，抛 `InvalidDuration`（退出码 3，`error.code=invalid_duration`）。仅在该处将溢出转换为输入错误；入口仍有标准流与非致命异常的失败兜底。`milliseconds <= 0`（含 `0s` / `0ms`）的拒绝保持不变。`--min-time` 复用同一解析器。
- **自动采样（v0.5）**：停止判定是纯函数（未舍入累计、已完成测量轮数、目标、上限 → 是否停止及原因）。真实测量在 `ExecuteOnce` 内保留 `Stopwatch` 未舍入毫秒，输出的 `duration_ms` 仍先 `Math.Round(_, 3)`。预热、资源采集、每轮回调和 `ComputeStatistics` 沿用现有路径；不重写进程树终止、Unix wait 或资源定义。控制台取消不在控制台线程里终止进程。Windows 原生处理函数对 Ctrl+C/Ctrl+Break 返回已处理，并取消计时令牌；计时线程再用既有 `Kill(entireProcessTree: true)` 清理后以取消（退出码 1）返回。关闭控制台等无法继续执行的信号仍在处理函数里同步终止当前子进程树。`sampling` 用 `WhenWritingNull` 省略，避免未开启时写出 `null` 破坏旧形状。
- **环境快照（v0.3）**：采集逻辑归 Cli 层（`EnvironmentProbe.Capture()`，对齐 `Whichx/Cli/ToolEnvironment.cs` 先例），Core 仅透传不可变对象（`CommandTimer.ExecuteAsync` 的 `environment` 参数）。`total_memory_bytes` 取 `GC.GetGCMemoryInfo().TotalAvailableMemoryBytes`（**零 P/Invoke**），语义为 GC 可见总可用内存（近似物理内存，受 cgroup/Job Object 影响）；`os_arch` 统一转小写。每次调用**捕获一次**（不逐轮重读：一次计时内环境不变，逐轮重读只会引入噪声与开销），同一快照同时供给 `--json` 轨（恒定输出）与人类轨 `-v` 段（双轨同源）
- **Windows 资源采集为两阶段**（零 P/Invoke，全部读取包 try/catch 降级，非 Windows 首行短路返回 null；Linux/macOS 走上方 `UnixRUsage` 差值法路径）：
  - 阶段一 `ResourceSnapshot.SamplePeak(Process, ref peakWorkingSet, ref peakPaged)`——**进程存活期轮询采样峰值内存**。`CommandTimer.ExecuteOnceAsync` 在 `--resources` 且 Windows 时不走 `WaitForExitAsync`，改走 `WaitForExit(pollInterval)` 指数退避轮询（1ms 起、逐次倍增、上限 50ms），每次醒来 `Refresh()` 后读 `PeakWorkingSet64` / `PeakPagedMemorySize64` 并与已累计值取较大者。**设计缘由**：.NET 在进程退出后关闭内存查询句柄，届时读 `PeakWorkingSet64` 抛 `InvalidOperationException`，峰值只能在存活期取得；OS 内部维护真实峰值，轮询只负责“读出来”，故早期密集采样以覆盖短命命令、后期退避以降低长命命令的采样开销（每次仅 `Refresh` + 两次属性读，微秒级）。`WaitForExit(interval)` 在进程退出时立即返回，轮询本身不损计时精度。
  - 阶段二 `ResourceSnapshot.TryCapture(Process, peakWorkingSetBytes, peakPagedMemoryBytes)`——**进程退出后组合快照**：峰值内存直接采用阶段一所得（退出后已不可读），CPU 时间（`UserProcessorTime` / `PrivilegedProcessorTime` / `TotalProcessorTime`）在退出后读取（`GetProcessTimes` 作用于已退出进程句柄，可靠）。调用时机在 `stopwatch.Stop()` 之后、进程 `Dispose` 之前，资源读取耗时不混入挂钟时间。
  - 轮询在 `--resources` 且 **Windows 或 Linux** 时激活：Linux 读 `VmHWM` 而非 `PeakWorkingSet64`。macOS 与未开 `--resources` 仍走 `WaitForExitAsync`。
  - 预热轮照常执行但结果被丢弃，故不采集资源；顶层聚合 `Aggregate` 为纯函数，**按数据而非按 OS 分派平台**（`IsUnix`）：Windows 路径 peak 取各轮 max、CPU 取各轮 avg；Unix 路径 `max_rss` 取各轮非 null 的 max（全 null 则 null）、CPU/计数取平均。
  - 人类轨与 `-vv` 的字段集按 `IsUnix`（`MinorPageFaults is not null`）分派：Unix 在 `max_rss_bytes` 为 null 时跳过 max rss 行，仍输出 CPU 与计数。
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
  - **峰值诚实化（v0.4）**：`TryBuildDelta` 合成用例——after==before 时 `max_rss_bytes` 为 null 且 `IsUnix` 仍为 true；after>before 时取 after 归一化值；`ParseVmHwm` 解析典型 `/proc` 文本。Linux 实跑：`--resources` 逐轮 `max_rss_bytes` 为正（`VmHWM`）。多轮聚合只对非 null 取 max。
  - **失败轮次（v0.4）**：默认人类轨 stderr 含非 0 提示、JSON `nonzero_runs` 与 `timings[].exit_code` 同源；`--exclude-failures` 时统计 count 不含失败轮、`timings[]` 仍保留；timex 退出码仍为 0。统计用合成 `RunTiming` 确定性单测，进程夹具用 `Fixtures.ExitThree`。
  - **超大超时（v0.4.1）**：parser 单段超大与累计溢出 → `invalid_duration` / 退出码 3；CLI `--json` 仍有 envelope（`result` 为 null）；smoke 同两条。`0s` / `0ms` 仍非法。
  - **自动采样（v0.5）**：纯函数覆盖恰好达标、同一轮同时达到两条件（原因 `min_time`）、零时长与极短未舍入累计（不得用已舍入 `duration_ms` 做判断）。执行循环覆盖全失败、`--exclude-failures` 不补成功轮、预热不计入预算且不采集资源、取消后不再启动下一轮。真实进程用自建 helper 记录启动次数：正常停止、超时/取消后无自建子进程残留、`--resources` 与参数转发。进程内 Console 重定向不代替真实 stdout。帮助示例有对应可运行测试。smoke 只追加本工具用例。

### v0.4.1 交付状态（已发布补丁）

- 无新 flag、无新退出码、无新 error.code、不改依赖、不改资源采集与统计语义。已发布标签 `timex-v0.4.1`。本版不覆盖该标签。

### v0.5.0 交付状态（已发布）

- 新增 `--min-time` 与 `--max-runs`。新错误码仅 `invalid_max_runs`（退出码 3）。退出码表仍是 0、1、2、3、124。
- csproj `<Version>` 与 `JsonOut.ToolVersion` 均为 `0.5.0`。`-V/--version` 输出 `timex 0.5.0`。
- 未开启自动采样时成功 JSON 不包含 `sampling`。统计、资源与子进程输出继承保持 v0.4.1 语义。
- 独立附注标签 `timex-v0.5.0`。不覆盖 `timex-v0.4.1`。不做 compare、prepare/cleanup、重试、命令重放、离群剔除或环境隔离。

### v0.5.1 修复设计冻结（2026-11-23）

- Windows 控制台使用 CP936 时，将 Native AOT 程序的 `--help` 重定向到文件，按严格 UTF-8 解码。检查中文帮助、错误输出和 JSON，防止重定向受控制台代码页影响。
- 只修 timex 自身标准双流编码：入口安装无 BOM UTF-8 writer，退出恢复 writer；不改控制台输入/输出代码页、不改 stdin、不捕获/重定向子进程句柄。帮助、成功 JSON/人类轨与错误/详细 stderr 都覆盖。子进程自身双流编码仍由子进程决定。
- 无新 flag/字段/退出码/依赖，不改采样、资源、统计、超时/取消与继承语义；依据 conventions §7 兼容修复升 patch，版本输出/envelope 升 0.5.1，不覆盖 timex-v0.5.0。
- 门禁：先独立 CP936 私有隐藏控制台红回归，断言标准双流严格无 BOM UTF-8、中文/补充平面字符无损、输入输出代码页仍 936；修复后完整 solution、双平台本机 AOT/八帮助例/专项/smoke与两轮 self-review。

### v0.5.1 同范围补充冻结

- 合法长时限红证据：7234f48 AOT `--json --timeout 100000m -- cmd /d /c exit 0` 在spawn前漏出CancellationTokenSource.CancelAfter的ArgumentOutOfRangeException。100000m可落入TimeSpan，按现有设计应正常计时，不得新增时长上限或改为3。对超出系统单次定时器上限的时长分段等待，按实际累计单调时间计算剩余；轮结束释放任务私有定时器，原单轮超时/取消分类保持，不新增用户调度能力。
- 解析期JSON红证据：两平台重复 `--min-time` 返回2但stdout为空、stderr纯文本。按既有JSON契约应为usage_error envelope；人类轨、帮助短路和spawn前拒绝不变。修正解析期错误映射，不增error.code。
- 增加确定性解析期envelope回归、真实短命进程带长合法timeout回归、分段定时到期/释放回归；AOT矩阵保留重复选项严格JSON和长合法时限成功，真实取消与超时分别核码并检查自建进程树。

## v0.6.0 任务帮助、脚本接入与终端契约

本包两项任务：单次测量一个外部命令，以及预热后多轮统计/既有累计时长采样。保留统计/资源/采样模型、非0子命令仅入结果而计时完成0、超时124和取消1；不增加compare、shell字符串执行、stdin批处理、输出捕获/重定向协议。版本为0.6.0，父独立验收与最终集成收口。

### 终端与子进程

仅timex自己的报告/诊断接入主干已验收XUtils.Cli.StandardStreams，Main最外层独占作用域，不设Console编码、不改变CP或控制台模式。真实Windows终端按Unicode API输出，重定向/Unix为无BOM UTF8，stdout/stderr独立判断；IO故障返回1并给简洁中文诊断，不把框架异常栈当用户提示。保持原输入与子进程标准句柄继承，不配置Unicode stdin、不捕获或重编码被计时进程的输出。原始字节、交互输入由子进程直接处理，不能因修timex报告就改变其协议。

子进程输出与计时结果共用通道；需要完整可解析JSON时，被测命令应保持静默，或由用户显式选择的shell在命令内部重定向。timex不隐式调用shell，因此echo等shell内建不能一概作为跨平台外部命令例子。帮助选择真实git外部命令展示计时、预热、超时和采样；JSON的静默命令用法及平台资源定义放完整手册。所有例子在自建临时环境/仓库实跑，不读真实秘密或业务Git数据。

### 帮助与离线工件

根一句定位为给外部命令计时，支持预热、重复测量和自动采样。通过System.CommandLine公开Command/Option元数据定制Usage为timex [options] -- COMMAND [ARGS...]，不保留重复括号。选项描述尽量一行，-h/-V中文；不堆envelope/机器轨/补丁历史或通用退出码表，仅解释计时完成0不透传被测退出码。完整退出码表（含保留4/5/10-63）、采样/资源限制、shell区别和输出共享在man/本设计。

新增平坦--completion <bash|zsh|pwsh>与--man，单独生成离线工件，不启动子进程；不占用外部命令completion/man的位置名。物理--后的同名参数始终是子命令argv。工件不能与计时命令或显式计时选项组合；显式--man=false不得退回执行命令。支持q/v/no-color呈现选项，不为生成工件读宿主命令环境值或配置内容。三shell只用成熟命令/文件补全API和离线选项集合，不执行候选，不写profile，不把runner选项补到--后的子命令参数位置。

### 参数归属的现有事实与兼容核定

2026-11-24使用自建NativeAOT journal子进程证实0.5.1：--timeout值1s与命令名1s重复时，子argv多出一个1s；未分隔的命令后--runs 2既传给子进程，又让timex执行2次。公开SCL Token是引用对象，ArgumentResult.Tokens绑定到ParseResult.Tokens中的具体对象；不得继续用值相等的Array.IndexOf猜来源。

实际@文件行为已记录在run/argv-response-baseline.json：纯响应文件的runner前置选项+命令当前可用；前置重复值与响应中的命令混用会恢复成字面1s @rsp而失败。物理--之后的@名称和--json=literal逐字保真是必须保留的契约。SCL默认响应文件展开未在旧帮助/设计声明，本包不凭依赖默认宣传新功能，也不无证据全面禁用；保持可用响应文件与旧隐式归属，修复绑定定位及重复读取，具体事实和回归见本节末尾。不得为定位原参数再次读取响应文件，不改其他工具。

### 验收

Windows/Linux实际全.NET Release、原生AOT零IL/编译警告、原工具smoke与实际AOT两任务/示例/负例；Windows真屏幕CP936/65001×native/pwsh、双通道/混合文件/UTF8精确字节与原CP/模式；被测进程原始stdout/stderr/stdin、实际取消与超时子进程树；三shell真实补全/手册消费。现有WindowsUtf8OutputTests使用捕获管道，只证明字节/CP，不能再当屏幕显示通过；其有效负例保留并补真正屏幕观察器。全进程Console共享不能同进程并发装配，工具入口独占；macOS兼容代码不冒称本轮实际运行。HelpBuilder在2.0.10为internal（已由实际编译与[官方源码](https://github.com/dotnet/command-line-api/blob/v2.0.10/src/System.CommandLine/Help/HelpBuilder.cs)核实），不反射私有布局API；选项名称/别名/参数名/描述从实际命令元数据生成，保持帮助与解析同源。

本版兼容范围：保留已可用响应文件行为与旧隐式双重归属，仅修复绑定定位及重复读文件。未写--时命令后的已知runner选项仍会影响timex，也可能继续转发给子命令；这是已知歧义，未宣称消除。准确用法为runner选项放前，用物理--隔离child参数；新归属将改变既有可用调用，留待用户明确选择。定位按ArgumentResult中的Token对象身份，在同一SCL解析器及冻结响应替换结果中查原始前缀，不按字符串值找位置。

2026-11-25 返修：入口和原始前缀定位统一显式传入解析器根标识，用户 argv 的首项即使为 `timex` 也保留为被测命令。仍按绑定 Token 引用身份定位，响应替换缓存冻结后不重读，物理 `--` 后逐字转发；不改变合法隐式选项的双重归属。独立原生子程序与实际 AOT 红绿回归入口为 `scripts/tests/timex-command-name.py`。

规模安全补充：旧0.5.1对--runs 2147483647在首轮之前按请求数预分配List，实际返回1并打印OutOfMemoryException调用栈，甚至未进入所选的1ms单轮超时。现改为按实际已完成轮数增长，不新增轮数阈值/拒绝值，首轮仍按原超时/取消执行。该合成负例与Whichx历史134根因未知事项无关，不作历史诊断替代。

验收支撑同步：原AOT矩阵保留统计、资源、采样、取消与继承负例；原假定help八例改为保留功能矩阵，并另加当前六条实际git/工件例与手册静默JSON例。测量SDK构建前已单独审计恢复，测量时--no-restore避免业务夹具二次网络准备；准备与业务环境分开，业务采用白名单启动环境/私有HOME/TMP/Git配置，夹具不再通过Console编码setter改宿主CP。摘要只有所有语义断言完成才completed=true，未捕获断言保留全局失败，不能只按进程退出码计成功。

补全最低环境为Bash4+、zsh标准compinit函数或PowerShell7；静态脚本不带外部补全框架，不运行候选。--后补外部应用及文件，不把别名/函数/shell内建误称直接可执行命令；Windows仅补可直接启动的.exe/.com。macOS未本轮实跑，不将系统Bash3.2称作已覆盖。

PowerShell原生补全在数值/时长空值位置收到零候选后，会继续显示宿主文件候选；这是[官方实现](https://github.com/PowerShell/PowerShell/blob/v7.6.0/src/System.Management.Automation/engine/CommandCompletion/CompletionCompleters.cs)的回退行为。脚本不建议伪造数值、不输出会触发异常的空候选，也不替换全局TabExpansion2。实际消费者单列此限制，不能声称这些位置完全没有文件候选。

空字符串命令与缺少命令同为用法错误2，JSON保持usage_error；旧空命令的框架InvalidOperation栈/退出1红证据保留，实际不可执行命令仍按既有1处理。
