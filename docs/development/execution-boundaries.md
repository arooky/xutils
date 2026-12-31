# 六工具执行边界专项

用 Windows x64 与 Linux x64 原生程序检查外部命令的参数、输入输出、退出状态和进程清理。六个工具都直接传递参数。需要 shell 解释时显式启动 shell。

## 六工具契约矩阵

| 工具 | 输入和输出 | 子进程状态 | 时限和取消 |
|---|---|---|---|
| [Timex](../tools/timex.md) | 须用 `--` 分隔被测命令。默认继承三条流，`--json` 下子进程两路输出默认写 stderr，stdout 仅含报告 | 计时成功返回 0，`timings[].exit_code` 保存子进程退出码 | 单轮超时返回 124，Ctrl+C 或 Ctrl+Break 取消返回 1。父进程仍在运行时终止所属进程树 |
| [Retryx](../tools/retryx.md) | 各次尝试共用 stdin，读完后不重放。文本模式保留子进程 stdout，JSON 模式将其转往 stderr | 按策略判定成败。策略失败而子码为 0 时返回 1，保留末次子码。区分真实的 126、127 和启动错误 | Unix 转发 SIGINT、SIGTERM 到进程组并清理，返回 130、143。Windows 取消私有 Job 返回 130。正常结束时 Unix 保留后台进程，Windows 关闭 Job 并清理 |
| [Runx](../tools/runx.md) | 继承 stdin，按字节捕获双流。`--tee` 只写 stderr，JSON 报告独占 stdout | 子进程正常退出时，`result.exit_code` 保存原值。子码为零时返回 0，否则返回 1 | 超时返回 124，取消返回 1，子码为 `null`。父进程存活时终止进程树。父进程已退出而后代持有管道时，取消会在有限时间内关闭读端，后代可能仍在运行 |
| [Exitx](../tools/exitx.md) | `run --` 继承 stdin，子进程双流都写到 stderr，stdout 只给出解释 | 解释成功返回 0。正常退出给出 `result.code`。Unix 直接子进程因信号终止时给出 `result.signal.name`、`result.signal.number`，省略 `code` | 不提供包装命令超时或进程树清理 |
| [Waitx](../tools/waitx.md) | 探测不读 stdin。空文件算存在，`--non-empty` 另行要求非空。条件满足后直接执行命令。文本模式的 stdout 只保留子输出，JSON 模式将子输出转往 stderr | 透传子码并记录 `exec.exit_code`。找不到命令返回 127，启动失败返回 126 | 超时 124 只约束探测。等待时取消不会启动命令，执行时取消清理私有组或 Job，返回 130 或 143。正常结束时两平台均保留后台进程 |
| [Watchfile](../tools/watchfile.md) | 从参数读取监视路径。`--json --then` 的 stdout 只写逐行事件，子命令双流都写到 stderr | `then_exit_code` 记录实际子码。单次模式下子命令非零返回 1，缺失或启动失败返回 4。持续模式继续监视 | `--once --timeout` 约束等候变化，截止前收到的变化仍可触发命令。收到停止请求后不再启动新命令，等待已启动命令结束 |

进程主动脱离进程组或 Job 时，清理行为受系统和运行库限制。组外哨兵应始终存活。

## 代表用例

每个工具都检查身份、正常启动后返回非零值、子码 126 和 127、缺失命令及启动前参数错误。下面几组容易混淆的行为需要分别核对。

- Timex 的 `invalid-before-spawn` 和 `invalid-runs-before-spawn` 分别覆盖 `--` 前未知选项和 `--runs 0`。均应返回 2，且未产生子进程的参数或就绪标记。
- Timex 的 `io-nonzero`、`exit-126` 和 `exit-127` 要求 stdout 只含计时报告。子进程两路输出合并到 stderr 时允许交错，逐字节核对每一路的内容与内部顺序。
- Retryx 的 `retry-stdin` 第一次读完输入后返回 7，第二次读到 EOF 后成功。Retryx 和 Waitx 逐项比较参数，保留空串、引号前反斜杠、尾部空白与选项字面量。
- Exitx 的 `io-nonzero` 检查真实 stdin 和子进程双流的字节去向。区分按退出码解释和按 Unix 信号解释时，另查[工具用例](../../xutils-go/internal/exitx/cli/)。
- Waitx 的 `wait-timeout-scope` 使用 50 ms 的等待预算。条件满足后让命令运行 150 ms，再显式释放，检查它能正常结束。
- Watchfile 的 `then-cancel-int` 和 Linux 的 `then-cancel-term` 在命令运行时停止监视，检查已启动的命令能否完成。
- Runx 的 `cancel-int` 先确认忽略信号的父子两层都在运行，再检查取消后两者均已退出、组外哨兵仍然存活。Timex、Retryx 和 Waitx 另按适用场景检查取消、超时与正常保留后台进程的差异。

单独核对[退出状态对照](../user/tools/exitx.md#四个工具怎样记录退出状态)和[参数边界](../user/tools/runx.md#核对参数边界)时，准备四款本机程序，运行 `python -B scripts/tests/process-results.py --bin ./bin`。脚本用临时文件计数实际执行次数，并借用本专项的隔离进程测试取消和超时。Unix 检查子进程信号和外部 `printf` 示例，Windows 检查高位状态码。完整的六工具验收仍按下文执行。

## 构建来源与显式入口

按[.NET](dotnet-toolchain.md)、[Go](go-quality.md) 和 [C++](cpp-quality.md) 的构建说明准备原生程序。Timex 和 Runx 使用 Release Native AOT，其他四项使用普通优化 Release。保留源提交、工具链来源和版本、构建配置、实际命令、双流、退出码与产物 SHA-256。

来源清单有两种格式。版本解析使用 `version-index.py`，忽略注释中的旧版本，拒绝重复的有效声明。解析器也计入执行器输入摘要。

- `schema=1` 的 `platform` 为 `win-x64` 或 `linux-x64`。`source_sha` 对应构建提交，`source_trees` 记录该提交的 `global.json`、`xutils-dotnet`、`xutils-go` 和 `xutils-cpp` 四个 Git 对象 ID。`tools` 恰含六个工具，每项提供绝对 `path`、`sha256` 和 `configuration`（`native-aot` 或 `release`）。`build_evidence` 列出构建日志路径和摘要，不能为空。
- `schema=2` 允许组合多个构建。顶层保留组合提交和上述四项输入，每个工具另列实际构建的 `source_sha` 和对应的 `source_trees`。C# 同时核对 `global.json` 和 `xutils-dotnet`，Go 与 C++ 分别核对自己的目录。每项都要与实际构建和组合提交一致。

复用产物时保留原始提交、工作区状态和构建证据。执行提交的四项输入均与清单一致时才可复用。输入有变的工具需要重建。

在干净且已提交的工作区运行，输出目录必须全新。

```powershell
python scripts/tests/execution-boundaries.Tests.py
python scripts/execution-boundaries.py run --manifest <本平台六工具来源清单.json> --output <本次唯一证据目录>
python scripts/execution-boundaries.py verify --evidence <本次唯一证据目录>
```

也可通过回归脚本运行同一组检查。缺少来源清单时无法执行。

```powershell
python scripts/regression.py run --profile execution-boundaries --input execution-manifest=<来源清单.json> --evidence <全新集合证据目录>
python scripts/regression.py verify --evidence <集合证据目录>
```

Linux 使用 `python3`，以普通用户运行。脚本只消费现成的程序。用同一批程序分别运行[冒烟检查](testing.md#核实-smoke-报告)，核对失败和必需项跳过情况，保留各自的原始报告。

## 失败、硬界限与清理

单个场景最长运行 15 秒。每隔至多 250 ms 采样一次，双流和夹具证据合计达到 8 MiB 时停止。采样间隔内可能短暂超出该值。断言失败、启动错误、超时、超限、缺产物或来源不符均返回非零。

- `observed.json` 记录产品实际退出码、信号前存活情况、产品结束后所属进程与哨兵的状态。测试随后清理，`case.json` 的 `containment_after_observation` 单独记录清理结果。外层超时写入 `emergency-containment.json`，场景判失败。
- 测试只清理身份已确认的进程。Linux 对照 `/proc` 的启动时间，Windows 对照 `GetProcessTimes` 并持有进程句柄。单份身份记录损坏时报告错误，继续清理其他已确认的进程。
- Windows 非信号用例使用 `CREATE_NO_WINDOW`。信号用例需要 Windows 11 24H2 起的 [AllocConsoleWithOptions](https://learn.microsoft.com/en-us/windows/console/allocconsolewithoptions) 与 [ALLOC_CONSOLE_MODE_NO_WINDOW](https://learn.microsoft.com/en-us/windows/console/alloc-console-options)。缺少 API 即失败，不借用用户控制台。
- `verify` 复核场景是否完整、命令引用的输入和双流、退出码、执行器与构建来源、Git 输入等价性和逐文件 SHA-256。摘要只能校验完整性。保留失败原件，区分产品、夹具与执行器故障。执行器自身的超时和超限对照不能替代产品实测。
