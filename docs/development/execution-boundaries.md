# 六工具执行边界专项

T11以外部真实产物消费入口冻结六工具的共同承诺与有意差异。产品实现保持独立，本专项不提取执行框架、不改变CLI/JSON/退出码/版本，也不把长期候选当欠交。仅Windows x64和Linux x64原生实跑；F10云端及Watchfile历史偶发追查保持停止。

## 六工具契约矩阵

版本身份复用 `version-index.py` 的有效声明解析，注释中的旧版本不参与判定，实际重复声明仍失败。报告的执行器输入摘要同时包含该解析器；缺少或改变这一输入不能复用为同一次验证。

| 工具 | argv与stdin | 子双流和JSON | 子命令非0 | 取消、时限与所属资源 |
|---|---|---|---|---|
| [Timex](../tools/timex.md) | `--`后ArgumentList逐项传递，三流直接继承，不消费stdin作批处理 | 子stdout与报告共享stdout；`--json`不保证整个stdout是单个JSON，子stderr继承 | 计时完成自身0，`timings[].exit_code`保留子码 | Ctrl+C/Ctrl+Break取消自身1；单轮timeout124；当前仍存活父的所属进程树终止。不是独立进程组/Job沙箱 |
| [Retryx](../tools/retryx.md) | os/exec无隐式shell；重试继续消费同一stdin，首轮耗尽后次轮EOF，不重放 | 人读子stdout原轨；JSON子stdout改到stderr，报告独占stdout | 按重试选择/预算，最终子码保留并透传；真实子126/127不能误报未启动 | Unix SIGINT/TERM转组并清理，130/143；Windows私有Job取消130。正常结束Unix保留后台，Windows关闭Job清后台，属于既有差异 |
| [Runx](../tools/runx.md) | ArgumentList无隐式shell；stdin继承 | 双流原字节捕获；`--tee`仅到stderr，JSON报告独占stdout | 自身1，`result.exit_code`保留子码；正常子0自身0 | 超时124、取消1，结果子码null；当前父存活时树杀。父已退出、后代持管道时保证有界取消排空并关闭本次读端，不新增脱离后代杀树保证 |
| [Exitx](../tools/exitx.md) | `run --`后无隐式shell；stdin继承 | 子stdout与stderr均归自己的stderr，stdout只解释报告 | 正常结束的解释成功自身恒0，`result.code`保留子码 | 没有包装超时/取消树杀承诺。Unix子信号结果未定义，不把RealRunner的-1变成CLI约定，不合成128+signal |
| [Waitx](../tools/waitx.md) | 探测不消费stdin，满足后无隐式shell直接传argv | 人读有命令时stdout仅子流；JSON子stdout归stderr，报告独占stdout | 条件满足后子码透传，`exec.exit_code`保留；未找到127、启动失败126 | 等待timeout124只约束探测，不套后续命令；等待信号不spawn；执行取消130/143清私有组/Job。正常成功两平台均保留后台 |
| [Watchfile](../tools/watchfile.md) | 监视stdin不适用，不读路径列表；then按argv直接执行 | 监视事件按人读/JSONL；本专项不为then新增跨平台三流继承保证 | once命令非0自身1，事件`then_exit_code`保留真实126/127；缺失/启动失败4；长跑命令失败继续 | timeout仅once等事件，非then超时。Ctrl+C/SIGTERM只停监视并等待then，不杀then；不能套其他工具的取消清理断言 |

共同点只有适用的`--`分隔、参数不经额外shell解释、结果与实际子状态对应及自己的错误分类。主动脱离进程组/Job或运行时枚举边界的程序不新增保证。测试的组/Job外自建哨兵必须存活；正常保留与不承诺杀子进程也是需要验证的结果。

## 新增实证缺口与既有覆盖

| 边界 | 本次可重复case | 既有有效覆盖与本次补缺原因 |
|---|---|---|
| 六工具身份/正常非0与缺失命令 | 各工具`identity/io-nonzero/exit-126/exit-127/missing/invalid-before-spawn` | 现有逐工具测试保留；外部同夹具明确不统一自身码、结果子码和流策略；Watchfile真实事件保留then126/127 |
| Timex两种前置拒绝 | `timex/invalid-before-spawn`、`timex/invalid-runs-before-spawn` | 分别运行物理`--`前未知flag及`--runs 0`，各自独立目录/命令/双流，均须退出2且helper的argv/就绪marker不存在；未知flag旧红保留。既定隐式双重归属只适用于未写`--`时命令后的已知runner选项，不能据此放行显式分隔符前未知flag |
| Retryx两attempt stdin | `retryx/retry-stdin` | `task_contract_test.go`原stdin例只成功一次；新例首轮读完退出7、第二轮看到EOF后成功，结果必须实际两attempt |
| Retryx/Waitx argv精确边界 | `io-nonzero`等直接数组比较 | 原`task_contract_test.go`/`exec_tree_test.go`已有空格、中文、shell符号；新增空token、引号前斜杠、带空白尾斜杠和保留flag原样，不用Join掩盖元素边界 |
| Exitx真实CLI stdin与双流 | `exitx/io-nonzero` | `run_stable_test.go`已有真实双流洪流与正常子码；新增CLI真实stdin及两路原字节归stderr组合 |
| Watchfile等待then取消 | `then-cancel-int`、Linux另`then-cancel-term` | 原`cancel_acceptance.py`仅空闲/防抖pending；`test_spawn.cpp`的EINTR是SIGUSR1。新helper忽略控制信号，先确认其存活；给wrapper私有组Ctrl+Break（Windows）或仅wrapper PID SIGINT/TERM（Linux），helper仍活，释放夹具后必须完成marker，wrapper再正常结束 |
| Runx取消真树 | `runx/cancel-int` | 原`cancel_acceptance.py`只有单层Python子。新例父与后代在信号前均存活、忽略信号，产品返回后核两层均退出且组外哨兵仍活；再做测试收容，不能由finally制造通过 |
| 已有取消/超时与正常后台差异 | Timex/Retryx/Waitx的`cancel-*`、适用`timeout-tree`、`normal-background` | Timex已有`timex-aot.py`真树；Retryx/Waitx已有真实OS信号、fast-parent、忽略信号后代和哨兵（`exec_tree_safety_test.go`、`exec_tree_test.go`）。这些不是新发现的缺口，本专项只锁定共同入口的代表正负对照 |
| Waitx预算范围 | `wait-timeout-scope` | 原有等待/执行测试保持；新外部例在50ms等待预算后继续持有150ms的已启动命令，显式释放后成功 |

现有测试路径分别在`xutils-dotnet/tests/{Timex,Runx}.Tests/`、`xutils-go/internal/{retryx,waitx,exitx}/cli/`及`xutils-cpp/tests/watchfile/`。本包不修改这些栈测试、不声称重跑所有既有测试。今后源码/依赖/栈测试/构建发生变化，仍按[规范](../conventions.md)运行对应完整质量门禁，外部专项不能替代。

## 构建来源与显式入口

先按[.NET准备](dotnet-toolchain.md)、[Go策略](go-quality.md)在任务私有根准备固定版本，原生构建Timex/Runx Release Native AOT、Retryx/Exitx/Waitx普通优化Release、Watchfile普通Release。每个构建负责人保存实际命令/配置、完整源码SHA、工具链官方来源及适用hash、原双流/退出码、产物hash和适用依赖。AOT15MB/首次version100ms预算不改，不预热覆盖首次结果。

来源清单是本机显式输入，格式为`schema=1`、本平台`platform=win-x64|linux-x64`、构建原`source_sha`、`source_trees`四项（`global.json`、`xutils-dotnet`、`xutils-go`、`xutils-cpp`在该提交的Git对象ID）、恰好六工具`tools`字典，以及非空`build_evidence`日志路径/hash数组。每工具包含绝对`path`、`sha256`、`configuration=native-aot|release`。兼容的`schema=2`允许组合快照与各工具实际构建提交分开：顶层`source_sha/source_trees`仍是已提交的组合快照；每个tool必须另有真实`source_sha`及精确`source_trees`。Timex/Runx核`global.json+xutils-dotnet`，Go三工具核`xutils-go`，Watchfile核`xutils-cpp`，分别与实际构建SHA及组合快照对应树逐项相等，缺键/错树/缩小范围都拒绝。各构建原SHA、dirty/可证明的产品输入状态、配置/工具链和原件保留；组合快照不是六工具全都在该SHA重新构建的声明。依赖修复只改变.NET时，可保留输入未变的Go/C++原实物，受影响Timex/Runx必须消费新的合规AOT与来源。身份版本直接读取当前工具既有源码唯一版本字面量，避免为每次正常patch硬编码旧版本。这份清单由实际构建证据支撑，结构校验不等于可以用自填字段认证未知二进制。构建原SHA始终保留；当前提交四项输入逐项相同才允许严格等价消费，不将旧日志改标当前SHA。

在干净已提交仓库中运行，证据目录必须全新：

```powershell
python scripts/tests/execution-boundaries.Tests.py
python scripts/execution-boundaries.py run --manifest <本平台六工具来源清单.json> --output <本次唯一证据目录>
python scripts/execution-boundaries.py verify --evidence <本次唯一证据目录>
```

也可显式选择登记集合；缺来源清单不是SKIP，通过不了完整专项：

```powershell
python scripts/regression.py run --profile execution-boundaries --input execution-manifest=<来源清单.json> --evidence <全新集合证据目录>
python scripts/regression.py verify --evidence <集合证据目录>
```

Linux使用`python3`并以普通用户运行。驱动不会构建产品、下载工具链、恢复云端或读取环境秘密。既有smoke另对同次六工具实物逐个执行并及时复制固定JSON；零FAIL/必需SKIP后才能作为冻结门禁通过。

## 失败、硬界限与清理

单场景外层15秒硬截止，业务等待也有较短截止；每场景双流/夹具证据合计以8MiB为采样停止阈值（检查间隔不超过250ms），它不是OS硬配额。真实产品stderr不被吞掉，stdout/stderr存原字节文件；任何断言、启动错误、超时、超限、缺产物或来源不符均返回非0。原件报告含运行开始即冻结且结束复查的执行SHA/驱动输入hash、构建原SHA、产品输入、case状态和逐文件SHA256，verify重新核case完整性、命令引用的输入/双流/实际退出码、来源快照一致性、Git等价与原件hash；hash是完整性校验，不是可信签名。

`observed.json`先记录产品实际退出码、信号前存活及产品结束后所属PID/哨兵状态，然后才做测试收容；`case.json`另记`containment_after_observation`。外层截止的应急收容单列`emergency-containment.json`，该场景始终失败。身份文件先原子发布；各独立父/leaf/哨兵身份逐件解析，单份损坏会记录错误并继续收容其他确证身份。Windows持有本次进程句柄，Linux对照helper发布的/proc启动时刻、Windows对照GetProcessTimes创建时间后只清理本次确证身份，不按名字扫杀；外层复用既有`regression.execute`隔离。Windows非信号case使用CREATE_NO_WINDOW且不分配控制台；仅信号case使用Windows11 24H2起的[AllocConsoleWithOptions](https://learn.microsoft.com/en-us/windows/console/allocconsolewithoptions)及[ALLOC_CONSOLE_MODE_NO_WINDOW](https://learn.microsoft.com/en-us/windows/console/alloc-console-options)在创建时指定无窗口会话；外层握手/worker、非信号产品与helper/leaf全链显式CREATE_NO_WINDOW，外层复用执行器仅本专项启用windows_no_window选项、其他调用默认语义保持。缺API直接失败，不回退可见分配/事后隐藏，不改默认终端设置，组外哨兵单独启动，不操作用户控制台/真实程序。

驱动契约用真实成功夹具、真实父子两层超时、仅leaf身份已发布时的中途截止（Linux该自建leaf独立session，必须在外层killpg后仍由创建身份兜底实际收容）和真实子双流超限负控制验证失败传播/收容；合成来源/证据只验证拒绝契约，不冒充六产品验收。失败原件保留，先按契约区分产品违约与测试/夹具错误；不得改旧断言、删有效负例、用SKIP或放宽预算凑通过。
