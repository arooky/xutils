# 跨工具复用评估

## 本次决定

本页按 [conventions §5](../conventions.md#5-目录与项目组织按技术栈项目) 评估 `xm13-audit` 的产品输入 `695f953716f140e79b2387985751a3d6a601d498`。保留独立可执行文件、版本、命令、错误码映射、数据模型和产品测试。**沿用已有底层组件，本批不新增公共运行库。** 最值得进一步验证的是 .NET 响应文件的展开与缓存。先证明行为等价，暂不迁移调用方。

提取前要同时回答三件事。至少三个工具是否已有相同实现，是否会因同一原因一起修改，哪些有意差异必须继续由产品决定。三个语言都有某个功能、三个工具都有同名文件、测试都调用外部程序，都不足以证明有同一份代码要提取。以下决策用于维护讨论，没有增加跨仓门禁或变更产品范围。

| 领域 | 共同变化的候选 | 反例与现有差异 | 本次取舍 |
|---|---|---|---|
| NUL 路径清单 | 分隔符、UTF-8 校验、短读与损坏尾项的测试语料 | 零字节、字面 `-`、是否接受末项缺 NUL、先校验还是边读边处理均有差异 | 共用字节夹具及期望矩阵，保留各读取器 |
| 输出与诊断 | 原生控制台、重定向、颜色开关、首次短写失败 | 原始导出、子进程继承、按行事件与一次性结果的刷新时机不同 | 维护已提取的底层边界，不共用结果模型和退出策略 |
| 响应文件 | 普通文件打开、循环检测、逐层展开、重复读取缓存 | Timex 冻结已读替换，Newerx 绑定定位依赖缓存，部分工具自管打开 | 继续共享打开器，先差分测试展开器 |
| Git 调用 | 不经 shell 的参数传递、并发排空双流、超时收束 | 仅两个生产者，仓库身份、查询协议与输出上限适用范围有差异 | 保留两套产品入口，复用仓库夹具与边界用例 |
| 超时与子进程 | 单调时钟、取消竞态、仅回收本次启动的子进程 | 等待、重试、测量、记录与查询的截止范围不同 | 先复用测试助手的输入行为，执行策略留在各产品 |
| 测试支撑 | 夹具、进程调用、证据索引、跨工具验收 | 稳定排序、隐私、原子写回、平台能力和资源预算都需产品断言 | 公共脚本只承担共同操作，产品保留预期与负例 |

## 1. 路径清单

[跨工具管道](path-pipes.md)已有生产端与消费端的实际组合。Gitrecent 的最终净变化、Recentx 的时间排序和 Emptyx 的筛选各有含义，路径编码相同也不应共用遍历器。消费者必须保留独立的错误优先级和逐项处理规则。

- C++ [Headx](../../xutils-cpp/apps/headx/src/cli/execute.cpp) 从流逐项读到 NUL，[Encx](../../xutils-cpp/apps/encx/src/cli/execute.cpp) 先检查输入字节再拆项。两者接受零字节清单、拒绝末项缺终止符，字面连字符可以指文件。[Hashx](../../xutils-cpp/apps/hashx/src/core/files_from.cpp) 还要支持逐行格式和有界工作区，NUL 清单拒绝零字节输入以及精确为 `-` 的条目。把三者统一成逐条回调，可能在发现损坏尾项前就读取了不应访问的路径。
- Linex 的严格输入与 Sizex 的 `--read0` 都支持空结果，但后者可接受末项缺 NUL。各自的重复路径、部分失败、统计单位与资源上限独立。Encx 清单也不能因共用读取器而开放写回动作。
- 继续使用[管道测试](../../scripts/tests/path-pipes.py)和各产品的输入测试。空输入、连续 NUL、无尾 NUL、含 BOM 文件名、无效 UTF-8、字面连字符、重复路径、上游先写后失败都要分别核对生产者退出码、实际字节、消费者退出码与副作用。三款同栈产品若将来确实需要共同修复分块边界，先用同一批输入证明分隔器可以独立于错误策略和存储策略演变。

## 2. 结果输出、标准流和颜色

- .NET [StandardStreams](../../xutils-dotnet/shared/XUtils.Cli/StandardStreams.cs) 负责文本句柄、编码与作用域恢复。[TerminalColor](../../xutils-dotnet/shared/XUtils.Cli/TerminalColor.cs) 只做颜色判定。控制台字符显示、重定向 UTF-8 与原始字节分别验证。Runx 的 `output --raw` 必须保持原字节，Timex 的子输出可能继承、丢弃或分流。通用文本写出器不能替产品决定这些行为。
- Go [cliio.ResultWriter](../../xutils-go/internal/cliio/result_writer.go) 保存首次错误并拒绝继续写到底层流。诊断文本、取消和退出码由调用方确定。给子进程传递文件句柄与包一层 `io.Writer` 的可观测语义不同。Sizex 的 `internal/cli`、`core` 与 `output` 仍属于 Sizex。
- C++ [控制台代码页保护](../../xutils-cpp/libs/scoped_console_utf8.hpp)在作用域内临时切换并恢复，[CLI11 中文适配](../../xutils-cpp/libs/cli11_zh.hpp)负责参数提示。Hashx 的分页结果和 Proctree 的深树及逐拍 JSONL 有不同的内存、写失败和刷新要求。保留独立序列化与诊断，不能据字段名相同合成通用 JSON 输出模型。

下一次底层变更先列出真实调用方，检查断管、短写、零进展、stderr 失败、混合重定向顺序、颜色禁用、调用返回后的句柄与控制台恢复。使用[实物字节测试](../../scripts/tests/standard-streams-byte-contract.py)、[重定向顺序测试](../../scripts/tests/standard-streams-order-contract.py)及对应产品的真实终端测试。合成探针不能代替调用产品的端到端检查。

## 3. 响应文件

[ResponseFileInput](../../xutils-dotnet/shared/XUtils.Cli/ResponseFileInput.cs) 已隔离普通文件打开及非普通对象拒绝。Gitrecent、Gitwhy、Jsoncheck、Kvx、Newerx、Runx 由产品适配器调用，保留本地异常与错误呈现。六工具专项记录该边界原有的验证范围。

[Gitrecent](../../xutils-dotnet/src/Gitrecent/Cli/ResponseFileCache.cs)、[Gitwhy](../../xutils-dotnet/src/Gitwhy/Cli/ResponseFileCache.cs)、[Runx](../../xutils-dotnet/src/Runx/Cli/ResponseFileCache.cs) 已出现相近的替换缓存、内容缓存与显式栈。若修复深层展开、重复读取或循环检测，三者可能因同一原因变化。下一步只评估本次解析内的展开和缓存，不把业务参数绑定、命令定位或异常文案移入公共层。

反例见 [Timex](../../xutils-dotnet/src/Timex/Cli/ResponseFileCache.cs) 的原始替换委托与冻结状态、[Linex](../../xutils-dotnet/src/Linex/Cli/ResponseFileCache.cs) 的产品打开入口。按文件字面身份缓存、按平台忽略大小写、遇别名合并路径会产生不同读取次数。不能把重复引用当成循环，也不能用全局缓存让后续调用看到前次内容。

提取条件是三个候选分别对照现有实现。固定嵌套、重复、循环、大小写别名、引用空格、首行 BOM、文件缺失、被替换和非普通文件。逐项比较分词、错误定位、读取次数、解析后是否再次打开及原生 AOT 输出。Gitrecent 另保留两次引用同一条 1500 层链时实际读取 1500 次、最终限制生效且不误判循环的断言。见[响应输入测试](../../scripts/tests/response-input.Tests.py)与[增量复核](skip-audit.md)。

## 4. Git 子进程

[Gitrecent](../../xutils-dotnet/src/Gitrecent/Cli/GitProcess.cs) 需要分支、HEAD、工作树根及历史或净变化文件。 [Gitwhy](../../xutils-dotnet/src/Gitwhy/Cli/GitProcess.cs) 关注是否有 HEAD、行归属和关联历史。两者都有约束 Git 子进程、排空双流和中断清理的理由，但只有两个产品。测试里创建临时仓库的 Git 调用不算第三个生产者。

即使两边都出现 30 秒与 64 MiB，也要保留各命令的适用范围。不能把历史范围读取上限机械套到身份查询或所有命令。先共享夹具的组织方式，覆盖无提交、分离 HEAD、子目录、异常修订、特殊路径、改名后还原、输出刚好到限与超限，以及取消时留下后代进程。分别对照原生 Git 输出、首错位置和退出码。若未来有第三个真实调用者，再评估只封装安全参数传递、双流排空和本次启动的进程句柄。

## 5. 超时、重试和进程生命周期

[Waitx](../tools/waitx.md) 先等待条件，再按请求启动后续命令。 [Retryx](../tools/retryx.md) 分别管理本次尝试、退避和总预算。 [Timex](../tools/timex.md) 区分预热与统计轮次，[Runx](../tools/runx.md) 还要保存已写出的执行记录。 [Exitx](../tools/exitx.md) 解释状态，不能把被解释的数值当作自身超时。[Proctree](../tools/proctree.md) 和 [Pidofx](../tools/pidofx.md) 的查询对象只供观察，不能交给进程回收逻辑。

Go 的 Waitx、Retryx 在 Unix 上可见进程组准备代码，Windows 有各自的平台实现。不同语言出现相近流程不满足同栈提取条件。继续在各自产品中选择何时启动计时、何时禁止启动、怎样透传信号以及何时关闭输出。可共用的试验场景包括截止到达前后就绪、首字节后阻塞、双流写满、启动失败、后代持有管道和用户中断。测量实际启动次数、最终退出码、已持久化字节和剩余子进程，仅核对本次创建的私有进程树。

## 6. 测试支撑与后续变更

[日常首例](../../scripts/tests/daily-examples.py)、[任务链路](../../scripts/tests/task-chains.py)、[输出验证](../../scripts/tests/output-schemas.py) 可以共用受控目录、固定参数、双流捕获、超时和证据摘要的约定。三者仍有不同的失败语义。首例需区分环境阻塞和产品失败，链路需检查上游失败后是否阻止消费，Schema 需让损坏结果被拒绝。不能用同一个由产品输出自动生成的预期值证明产品正确。

公共测试支撑如需提取，先在三个实际脚本中逐字核对重复实现和共同变更原因。以独立答案保留正负控制，覆盖非零退出带有效结果、两流不同编码、超时清理、真实条件跳过、原件缺失及摘要不符。对比迁移前后的用例身份、命令参数、输出字节摘要、退出码及跳过原因。使用同提交或等价输入的证据，不因文档评估重跑已通过的重型门禁。发现行为差异就把策略留在产品侧，并沿原有[测试入口](testing.md)做对应范围的增量复核。
