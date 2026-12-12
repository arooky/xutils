# Go 平台跳过与抖动审计

## 范围与判断顺序

这项只读检查叠加在[Go 质量门禁](go-quality.md)的普通测试和 race 报告上。保持两端原生测试、漏洞检查、资源阈值和专属产物验收各自的结论。审计不执行被测程序，不追踪报告中的命令、工作目录、产物路径或网络地址，不自动重试。

先比对两份 `go-quality.py` 的 `report.json`，要求同一完整源提交、正确的 Windows 和 Linux 目标、成功的门禁状态，且普通与 race 结果都有完整的计数及跳过明细。只按报告旁固定的 `test.stdout`、`race.stdout` 读取 Go JSON 事件，并核对各自的 `stdoutHash`、终态、逐项跳过与总数。缺失的旁证不能当作通过。race 单列排除的 Logx 堆预算必须在普通测试中有同名 PASS，保留原阈值，不把该排除项计作 SKIP。发布实物的非插桩子进程不会增加 race 覆盖。

可选优化验收报告按平台分别提供，支持多份相同布局的独立专属报告。每份要求 `status=passed`、同一 `sourceSha`、相应 `platform`、带有工具名、源码提交及实物 SHA-256 的 `artifacts`、`tests` 计数、`skips` 明细及 `commands` 中退出码为 0 的 `artifact-tests`。只取固定的 `commands/artifact-tests/stdout.bin`，与 `files["stdout.bin"]` 核对后逐项查找相同包和测试名的 PASS。单凭构建成功、同工具 smoke 或汇总通过数不能证明该专测运行过。报告与日志须由可信验收过程保全，哈希校验不能替代来源认证或二进制复验。

另一种可选补证来自已有的 Exitx、Retryx、Urlx 专属运行器。按执行顺序重复传 `--dedicated-windows` 或 `--dedicated-linux`，每侧同时给 `--prior-windows` 或 `--prior-linux` 的留存实物索引及 `--dedicated-source` 的测试源码提交。只读指定的报告、索引及每次报告旁的 `stdout.bin`。核对记录的每个产品哈希、事件哈希、包与测试终态、子项失败及整组退出码。专属报告没有平台和源码字段，平台由对应的独立索引绑定，源码由调用者核对运行器的提交锁后显式声明。索引能确认使用的留存实物，不能证明这些旧二进制由当前测试源码构建。

整组失败时保留独立包的通过证据。失败用例须有同平台同实物的后续通过才可补足，前次失败仍进入复核。Exitx 助手哈希发生变化算条件改变。没有生成测试事件的准备失败可用 `--setup-failure-windows` 或 `--setup-failure-linux` 单独传入启动器的非零退出状态文件，只记作准备失败，不能推断任何测试已运行或其根因。带有历史失败的材料即使全部补验通过也保留复核标记。

## 使用与验收

使用 Python 3.10 或更新版本及标准库，在仓库根执行。路径均为本机已有的报告，保留其相邻事件文件。

```sh
python -B scripts/tests/go-skip-audit.py windows/report.json linux/report.json --optimized-windows win-products/report.json --optimized-linux linux-products/report.json --json
python -B scripts/tests/go-skip-audit.Tests.py
```

一条唯一记录由 Go 完整包路径和测试名（含子测试）确定。普通、race、优化实物和平台只记作观察维度，单个身份只进入一个类别。多份优化报告对同一身份若既有跳过又有通过，保留冲突并复核。原始跳过次数与去重后的用例数分别列示。两端专属 PASS 会保留对应的模块 SKIP。

| 分类 | 最低证据 |
|---|---|
| `platform` | 已知包、测试、跳过平台和明确理由一致，且另一端相同层级确有 PASS |
| `artifact_verified` | 模块明确要求专属产物，所有跳过平台都有同源、同工具、同用例的实物 PASS |
| `artifact_pending` | 已知专属测试仍缺至少一端的实物 PASS |
| `both_skipped` | 两端同名都跳过，且无法由已知专属门禁解释 |
| `unknown` | 新身份、理由变化、对端缺对应层级 PASS、跳过与通过相冲突或其他证据不足 |

历史事项另设维度，不与跳过测试数量相加。`--history history.json` 接受经过整理的有序记录，`cases` 为数组，每项有 `id`、`platform`（windows 或 linux）、`scope`（test、race、optimized、dotnet）和至少两次 `attempts`。每次给出 `status`（failed 或 passed）、`sourceSha`（40 位 Git 提交）、`setupSha256`（环境、配置与夹具指纹）、`evidenceSha256`（该次原件摘要）。同一身份不能重复，失败与成功不能复用同一份原件。先失败、后来在相同源码和条件下通过，记为 `flaky_candidate`，不据此断言根因或抹去首次失败。改变代码或条件再通过记为 `changed_context`。最后一次仍失败记为 `unresolved`。没有提供历史不代表没有抖动。历史输入是调用方整理的观察，不代替原始日志审核。

默认中文摘要。`--json` 输出各平台观察量、唯一身份分类、缺证平台、匿名历史项与结论。只公开规则表中已知的测试标识。未知名称和历史标识仅给出 SHA-256 指纹，避免直接暴露参数化用例中的路径、输出或业务信息。指纹用于关联，不提供保密保证。退出 0 表示所给证据没有待核对项，1 表示失败、双方跳过或未知项，10 表示仅有待专属验收或需复核的恢复记录。用法错误为 2，报告不完整、来源不一致、哈希或计数冲突为 3，缺文件和权限不足分别为 4、5。缺少必须的旁证应补回原件，不重跑已有有效证据。

## 抖动复核

以 Gitrecent 的 1500 层响应文件为例，先保存首次命令、退出码、标准流、平台、构建配置、源提交和受控夹具摘要。区分夹具准备超时、文件读取失败、调用栈溢出和行为断言不符。对照同提交同条件下的定点增量结果，检查实际读取次数仍为 1500、最终参数保持原有语义、未递归耗尽调用栈。改过实现、改变路径长度或启用不同插桩时单列差异。只有出现新的可检验假设才定点复验；不得靠提高超时、减少深度、放宽断言、改成跳过或重复运行到绿来关闭问题。首次失败和最后结果一起归档。

## 复核两端的报告

把 Windows 和 Linux 的原始报告目录分别指定为 `win_dir` 和 `linux_dir`，保留报告旁的事件文件。在仓库根目录执行以下命令。

```sh
python -B scripts/tests/go-skip-audit.py "$win_dir/report.json" "$linux_dir/report.json" --json
```

某个测试只在指定的优化程序上运行时，应补充相同源码版本的专属报告。用 `--dedicated-source` 指定测试使用的完整提交号，并与两端实际检出的提交核对。保留首次失败和后续复测的输入，分别说明是否更换了程序、测试助手或运行条件。
