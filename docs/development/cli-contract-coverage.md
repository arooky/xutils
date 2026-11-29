# CLI 外部契约覆盖与维护责任

本页是现有契约和证据的索引，复核基线为 `0658b3c4432cbcab77da0fd2edf8e82c5fee06c4`（2026-11-29）。规则仍以[规范](../conventions.md)为准，工具能力以各自设计为准；不新增统一命令框架、stdin、补全或平台承诺。用户任务完成条件见[维护说明](maintenance.md)，交付状态见基线。

## 怎样读这份表

“支持”说明当前设计和实现存在该能力，不表示本次运行了产品。下表的两项任务是代表集合的入口，不替代各版本全部必需用例。七维分别为默认值、stdin、多输入、过滤、输出、错误恢复、补全；“不适用”必须有产品边界理由，“未提供”不自动成为下一版本欠交。

- **历史包**：有后继任务帮助、代表任务和补全的验收记录；沿原 SHA、平台和限制引用，本次未重跑。
- **补表**：已有可用产品与原测试，需要补齐统一任务覆盖或具体体验证据，不能据此判为功能失败。
- **待证**：有明确静态线索或证据缺口，尚不能声称动态复现或修复通过。不同路径的绿色回归不能覆盖它。

本机证据根下文记为 `RUNS=<git-common-dir>/xutils-workflow/runs`。这些路径不是安装地址，普通 clone 不自动包含原始日志；没有材料时按任务 ID 向当前收口负责人取得保全包，先校验 manifest/hash，不把本页摘要当作原始证据。随 Git 的批卡与测试入口提供恢复线索；可迁移证据包按证据归档说明导出与验证，本页不另建导出器。

## 30 工具代表任务与证据入口

| 工具 | 任务一 | 任务二 | 当前证据入口与边界 |
|---|---|---|---|
| [pathx](../tools/pathx.md) | 规范化路径或批处理路径 | 计算相对路径及跨根结果 | 历史包：0.8.3，F03 表 P02；源码测试 `xutils-dotnet/tests/Pathx.Tests` |
| [whichx](../tools/whichx.md) | 直接查命令选中路径 | 查多名称、全部命中或解析原因 | 历史包：查询批卡，P01 |
| [timex](../tools/timex.md) | 单次外部命令计时 | 预热后重复测量并汇总 | 历史包：0.6 收尾，P04 |
| [retryx](../tools/retryx.md) | 对临时失败做有限重试 | 按退出码或错误文本选择重试并限制总时长 | 历史包：0.4 任务与执行边界 |
| [waitx](../tools/waitx.md) | 等文件或服务就绪后执行命令 | 等指定进程退出 | 历史包：任务包、0.10.1 输出修复 |
| [portcheck](../tools/portcheck.md) | 检查一个明确地址是否可连 | 从 stdin 清单逐个检查目标 | 补表：发布契约、`internal/portcheck/cli/release_contract_test.go`；0.4.1 输出矩阵及受控监听代表任务见 `output_failure_test.go`、`release_output*_test.go` 与返修批卡 |
| [dnsx](../tools/dnsx.md) | 查询名字的指定 DNS 记录 | 重复查询或与系统解析对照 | 历史包：0.12 任务包；业务验证使用自建 DNS stub |
| [emptyx](../tools/emptyx.md) | 找零字节文件 | 找空目录并排除构建目录 | 补表：0.4.4 帮助与示例、`internal/emptyx/cli/example_contract_test.go`；根示例已在自建树实际命中（含 `build` 排除）；0.4.3 输出失败已注入/真实断管回归 |
| [exitx](../tools/exitx.md) | 解释一个状态码 | 运行命令后解释结果，或显式传入 last 环境值 | 补表：原验收、`internal/exitx/cli/example_contract_test.go`；last 已明确环境传递，输出待证 |
| [recentx](../tools/recentx.md) | 找目录中最近变化的文件 | 限时间或扩展名分组查看 | 补表：原验收、`internal/recentx/cli/example_contract_test.go`；输出待证 |
| [urlx](../tools/urlx.md) | 解析 URL 或 stdin URL 清单 | 修改查询参数或接合相对引用 | 补表：0.9.2 验收、`internal/urlx/cli/example_contract_test.go`；query 修改已存在，输出待证 |
| [logx](../tools/logx.md) | 从静态日志筛选事件并合并时间线 | 跟随增长日志并带上下文输出事件 | 补表：0.11.1 资源包、`internal/logx/cli/example_contract_test.go`；静态输出已查错，follow 回调待证 |
| [diffline](../tools/diffline.md) | 判断两份文本有哪些变化 | 按空白或大小写规则比较并读摘要 | 历史包：0.6 收尾，P08；不重开已交付 F04 |
| [driftx](../tools/driftx.md) | 保存选定范围的环境快照 | 比较两快照或检查当前环境变化 | 历史包：0.7 任务与资源边界 |
| [sizex](../tools/sizex.md) | 查看目录逻辑大小或占用大小 | 同次扫描定位最大普通文件 | 0.8.1 根帮助任务优先、用途分组及六条强行为示例：`internal/cli/example_contract_test.go` 的 `TestRootHelp_TaskExamples`；原 0.8 完整能力包 回归保留；主结果写失败已查错 |
| [proctree](../tools/proctree.md) | 按 PID/名称查看子树和祖先 | 持续观察同一查询并消费 JSONL | 历史包：0.6 任务包 |
| [hashx](../tools/hashx.md) | 直接计算一个或多个文件摘要 | 生成或核对校验清单 | 历史包：0.13 默认摘要与资源 |
| [headx](../tools/headx.md) | 判断文件类型并预览有限头部 | 查看支持格式的结构摘要 | 历史包：0.14.2 任务与读取安全 |
| [encx](../tools/encx.md) | 默认只读检查编码/BOM/换行 | 明确转换编码或换行并按需备份 | 历史包：0.12 任务包；F01 旧碰撞已修 |
| [watchfile](../tools/watchfile.md) | 观察已有文件或目录变化 | 过滤事件后执行指定命令 | 补表：0.8.1 原验收、`tests/watchfile`；真实任务根例与输出待证；F10 另有占用 |
| [pidofx](../tools/pidofx.md) | 按名称得到 PID | 加路径/内存等字段诊断匹配进程 | 补表：0.6.2 专项、`tests/pidofx`；名称 CR/LF 已修，输出待证 |
| [ownx](../tools/ownx.md) | 查指定端口的持有者 | 查指定进程的文件、端点或映射 | 补表：0.10 资源查询、`tests/ownx`；maps 已交付，输出待证 |
| [jsoncheck](../tools/jsoncheck.md) | 检查配置 JSON 或 JSONL | 读取 JSON Pointer 或只读美化 | 历史包：0.8 收尾，P05 |
| [gitrecent](../tools/gitrecent.md) | 查看近期提交摘要 | 按时间/路径等条件缩小范围 | 历史包：0.7 收尾，P06 |
| [linex](../tools/linex.md) | 统计文本行数与文本指标 | 找超长行或查看固定分桶 | 历史包：0.6 收尾，P07 |
| [newerx](../tools/newerx.md) | 比较两个节点修改时间 | 递归找目录最新节点再比较 | 历史包：0.5 收尾，P09 |
| [envx](../tools/envx.md) | 查询当前环境中的变量 | 从配置取值或拆分 PATH | 历史包：0.6，P03；`xutils-dotnet/tests/Envx.Tests/task_acceptance.py` |
| [kvx](../tools/kvx.md) | 只读取得配置值 | 比较两份所支持方言的配置 | 历史包：0.8 任务包，P11；有限 TOML/YAML 覆盖保持 |
| [gitwhy](../tools/gitwhy.md) | 找路径最后一次变化 | 查看一行或修订范围内行的归属 | 历史包：0.6 任务包，P10 |
| [runx](../tools/runx.md) | 执行命令并保留记录 | 查看记录或导出已捕获原始输出 | 历史包：0.7 任务包，P12；本轮 F13 停止任务仍独立保留，不接手 |

Go 路径以 `xutils-go/` 为根，C++ 路径以 `xutils-cpp/` 为根。上表共 20 项有后继历史任务包、10 项需补表；这是证据组织状态，不是 20 项本次重新通过、10 项产品失败。

## 七维契约矩阵

每行沿同名设计与上表证据读取。**输出**列只描述模式，**恢复**列专门保留不足；不把模式存在当作所有双流/断管路径通过。`三 shell` 指已提供 Bash、Zsh、PowerShell 静态脚本；生成脚本、真实消费、是否安装到用户 profile 是三件事，本任务不安装。没有补全的十项保持“未提供/待任务决策”，不强造新能力。

| 工具 | 默认值/入口 | stdin | 多输入 | 过滤/选择 | 输出模式 | 错误恢复/待证 | 补全 |
|---|---|---|---|---|---|---|---|
| pathx | 按路径动作调用 | 适用动作 `-`，逐行/NUL | 按动作及批处理 | 词法动作，不作目录筛选 | 人读/JSON，逐项结果 | 真实输入、断管与中文历史包；跨根结果沿设计 | 三 shell |
| whichx | 名称直入得选中路径 | 独占 `-`，逐行/NUL | 多名称/逐条 JSONL | 名称/PATH；`--all` 选全部命中 | 默认纯路径/详情/JSONL/NUL | 未命中与诊断入口保留；stdin 是 UTF8 字节契约 | 三 shell |
| timex | 单命令单次计时 | 直接继承给子进程 | 重复同一 argv；不读命令列表 | 预热、次数与时间预算 | 计时人读/JSON；子流借用 | 超时/取消及子树历史包；不转码子流 | 三 shell |
| retryx | 单命令，默认三次/间隔一秒 | 一次性流；不重放 | 尝试同一命令；非命令清单 | 退出码/错误文本/退避 | 人读/JSON及约定子流 | 取消/隔离/历史记录资源、断管历史包 | 三 shell |
| waitx | 指定 kind 与一个目标 | 不读目标清单；子进程继承 | 单目标；不做 AND/OR | 类型条件、反向条件等 | 人读/JSON | 0.10.1 结果写失败修复；超时/执行边界沿设计 | 三 shell |
| portcheck | 一次 TCP；UDP 显式选 | `-` 逐行目标，先全校验 | 批量来自 stdin，串行 | 地址族、协议、超时 | 人读/JSON；批量 JSONL | 0.4.1 首错/短写；单目标 Unix SIGPIPE 与批量退出1分验，非零/预检优先级保持 | 未提供；待决策 |
| dnsx | 显式名字，默认 A/AAAA | 显式清单 | 有界保序查询/重复 | 类型、服务器/系统对照 | 人读/JSON/批量约定 | 取消、暂存及结果发布历史包 | 三 shell |
| emptyx | 显式路径；省略按设计当前目录 | 不读路径清单 | 多路径 | kind、深度、exclude、跟随 | 路径/JSON | 部分失败沿原设计；结果写失败由 0.4.3 首错/短写/真实断管回归；0.4.4 根示例改为自建树实际命中 | 未提供；待决策 |
| exitx | 数值直入；另有 last/run | 不读码清单；run 子进程继承 | 一个码或一条命令 | domain | 解释人读/JSON/quiet | last 须环境变量；成功解释输出失败静态待证 | 未提供；待决策 |
| recentx | 当前目录，默认修改时间 | 不读路径清单 | 单根目录，不是缺陷 | within/top/time/exclude/group | 列表/分组/JSON | 深层部分失败；成功结果写失败静态待证 | 未提供；待决策 |
| urlx | URL 直入解析，不联网 | parse 独占 `-` 逐行 | stdin 批量；非任意多位置项 | normalize、query set 等动作 | 分量/URL/JSON/JSONL | 坏输入和脱敏已有回归；成功写失败静态待证 | 未提供；待决策 |
| logx | 明确日志文件/目录，默认静态扫描 | 独占 `-`，文本或 JSONL 记录 | 多文件/目录合并；follow 本次选定文件 | level/since/until/contains/regex/context/exclude | 时间线/JSON；follow JSONL | 静态 runStatic 已处理写失败；follow OnEvent 回调静态待证，F05 资源包保持 | 未提供；待决策 |
| diffline | 明确给出左右输入 | 至多一侧 `-` | 一对文本，不作目录 diff | 空白/大小写预处理 | 变化摘要/JSON | 相同0/不同1、取消和输入故障历史包；保留 F04 预算 | 三 shell |
| driftx | snapshot/diff/check | 不以 `-` 读取清单/快照 | 比较两快照；非批量目标 | scope、显式工具/变量名 | 人读/JSON/快照文件 | 原子写权限、子进程和首错历史包 | 三 shell |
| sizex | 当前目录，默认逻辑大小；0.8.1 六条日常任务例 | 独占 `-`，逐行/NUL | 多路径 | exclude、挂载/深度、Top-N | 人读/精确字节/JSON | 深层部分失败；主结果写失败已返回1，非全路径证明 | 未提供；非本批欠交 |
| proctree | 无筛选查看进程树 | 不读 PID 清单 | 单个 PID/名称条件；名称可匹配多个根，watch 同一查询 | PID/名称/祖先/depth/字段 | 树/表/JSON，watch JSONL | 深树、断管、信号历史包；非原子进程快照 | 三 shell |
| hashx | 文件直入摘要 | 显式内容 `-` 或 verify 清单 `-` | 多文件、路径清单、目录动作 | 算法；目录 exclude/strict | 摘要/清单/人读/JSON | 单文件失败继续、清单/临时资源/断管历史包 | 三 shell |
| headx | 文件路径直入查看 | 显式 `-`，预算沿格式 | 多路径逐项处理 | 指定格式、有限结构/预览选项 | 类型/摘要/JSON | 缺失项继续、同句柄读取及断管历史包 | 三 shell |
| encx | 文件直入只读 inspect | 单独 `-`，按动作内容流 | 多路径/目录递归 | expect/not/control/exclude | 报告/JSON；转换输出沿动作 | 原子写/备份/读取竞争/双流失败历史包 | 三 shell |
| watchfile | 单个已有目标，默认非递归 | 不读路径清单 | 单根加 recursive；非多根 | ext/exclude/hash/debounce | 事件/JSONL/quiet | 原 rename 共享读取已修；flush 后未查状态静态待证 | 未提供；待决策 |
| pidofx | 名称直入，一行 PID | 不读名称清单；`-` 是名称 | 多名并集/去重 | 精确名、命令行子串、字段 | PID/字段/JSON | 消失/权限字段沿设计；ostream 失败静态待证 | 未提供；待决策 |
| ownx | 端口直入；另有资源动作 | 不读目标清单 | 各动作单资源/PID | 资源类型与 PID | 列表/JSON/quiet | 无结果/权限/部分失败按动作；ostream 静态待证 | 未提供；待决策 |
| jsoncheck | 文件；按设计从 stdin 校验 | 显式 `-` 或无文件情形 | 多文件/JSONL | Pointer、根类型、重复键 | valid/invalid、JSON、只读 pretty | 严格编码、响应文件、断管与恢复历史包 | 三 shell |
| gitrecent | 当前仓库近期提交 | 不读取 | 路径条件/修订范围；非仓库清单 | 时间、作者、路径等 | 摘要/JSON/quiet | Git 参数/超时/取消/双流历史包 | 三 shell |
| linex | 当前目录行统计 | 独占 `-` 整份文本 | 多路径/目录 | 扩展名、超长阈值/指标投影 | 行数/分桶/列表/JSON | 同句柄资源、真实输入/断管历史包；旧 fd0 情形不冒称修复 | 三 shell |
| newerx | 明确两节点比较 | 不消费 stdin | 一对节点；递归找各自最新项 | tolerance、recursive | 赢家/JSON/quiet | 等时及容差0/1、权限/资源、断管历史包 | 三 shell |
| envx | 默认当前进程；无名称列变量 | `--file -` 读整份配置 | 单变量/单配置；PATH 多条不算多输入 | 指定变量、target 与 split | 值/拆分/JSON | 只读 User/Machine；配置同句柄、真实输入/双流历史包 | 三 shell |
| kvx | inspect/get/diff，沿当前方言 | 支持 `-`；格式限制沿设计 | 两份 diff；非任意配置列表 | key/section、有限格式投影 | 值/差异/JSON | 严格编码、配置/响应资源、断管历史包 | 三 shell |
| gitwhy | 一个路径查最后变更 | 不读取 | 一路径/行范围；非路径清单 | line/history/revision/lines/follow | 摘要/归属/JSON/quiet | Git 参数、取消/双流历史包；P10 屏幕实物差异单列 | 三 shell |
| runx | 默认执行一条 `-- argv` | 子进程继承，不读命令列表 | 一条命令；历史记录按命令查询 | show/output 等记录动作 | 报告/JSON；raw 原字节导出 | 历史0.7边界；本轮 F13 停止，不能据此全关安全审查 | 三 shell |

Portcheck 0.4.1 已增加受控监听成功与混合批量的帮助示例和代表任务断言，原始双平台结果随返修批卡保全；Emptyx 已由 0.4.4 展示实际找到空项（见 `20261130-emptyx-help`）；Watchfile 应展示有界真实事件与触发。Logx/Sizex/Ownx 的根帮助仍较长，应按任务分层；Recentx/Pidofx 可将系统 API、schema 与非目标说明移到详细参考。Urlx 已有 query 修改、Exitx 已解释 last 环境传递，不能重复报成未实现。

## 三栈组件的维护责任与复验影响

责任按现有[工作流](../workflow/README.md)落实：工具设计中的技术栈维护者维护长期契约，当前变更完整负责人对受影响入口、测试、文档和收口负责；明确委派时，批卡指定的父负责人承担独立复核与集成。这里不指定虚构永久人员、不把共享组件修改自动授权为全仓重写。

| 范围/当前组件 | 维护与调用者责任 | 改动影响及复验入口 |
|---|---|---|
| .NET `shared/XUtils.Cli` | C# 线维护标准流分流/恢复、短写和句柄所有权；产品负责显式输入选择、异常/退出码、取消、raw 通道。Whichx 仍独立维护自己的同类封装 | [组件说明](../../xutils-dotnet/shared/XUtils.Cli/README.md)、`tests/XUtils.Cli.Tests`；`scripts/tests/dotnet-terminal-contract.py`、`standard-streams-byte-contract.py` 与各产品 `console_acceptance.py`/`task_acceptance.py`。改共享流先完整 solution，再按所有实际引用者核真屏幕/字节/输入/输出失败；不据合成 Probe 放行产品 |
| Go `internal/cliio/ResultWriter` | Go 线维护首错/短写小组件；Driftx/Dnsx 及 Portcheck0.4.1 使用，调用方仍负责诊断/退出码及生命周期。不能把子进程借用流机械包装为文本结果流 | `result_writer_test.go`、`internal/{driftx,dnsx}/cli` 的真实管道/取消/ux 回归；完整 module test/vet，实际受影响优化产物与 strict smoke。Portcheck 的单目标/批量退出码适配沿其 §2.6；Waitx/Retryx/Sizex 的局部实现沿各自专项，不为统一形式重写 |
| C++ 工具局部 `cli`/`output` | C++ 线各工具负责人维护 CLI11 参数与 nlohmann JSON/系统流适配；`libs` 目前没有公共 CLI 库。维护责任已存在，不能把空 libs 当作必须造 SDK 的证据 | `tests/<tool>`、各工具 Release 外部进程/断管/任务脚本；完整 CTest 与实际 Release smoke。Hashx/Headx/Encx/Proctree 后继专项先参考；Pidofx/Ownx/Watchfile 的状态检查线索须先红例确认 |
| 跨栈外部契约与脚本 | 当前横切变更负责人维护共同行为用例及适用矩阵；产品负责人维护退出码、字段和特有边界。共享脚本的结构与参数变动要记录受影响工具 | [规范 §1/§3](../conventions.md)、[CI 说明](../workflow/ci.md)、`scripts/smoke.ps1`、`scripts/ci.py`/`scripts/tests/ci.Tests.py`。smoke 只覆盖已列断言，不替代真实屏幕、标准流故障或业务安全；同提交同环境证据复用需保留原 SHA/hash/等价依据 |

三栈共享的是外部要求：stdout 只放结果、stderr 诊断、人读/JSON 同源、保留 flags 与退出码、颜色优先级、真实失败不能误报成功。实现细节按宿主与产品设计不同：Windows 控制台 Unicode API 与字节流分流；Unix 有保留系统 SIGPIPE 的工具，也有 Dnsx 等显式映射 io_error/1 的入口，不能全仓统一覆写；Go `io.Writer` 短写和 C++ `ostream` 失败状态要各自正确传递。子进程原始字节、持续事件 JSONL、一次性 stdin 不应压成一种通用输出框架。

### F12 保持开放的准确范围

本页没有修改产品。基线中 Urlx/Emptyx/Exitx/Recentx 的 `cli.go::emitOutcome` 输出失败后仍可能返回原成功码；Logx 的完整 Run 调用链在静态扫描时提前进入已处理写错的 `runStatic`，不能只看末尾 `emitOutcome` 就说静态扫描错误返回0，实际待证路径是 follow 的 `ctl.OnEvent` 回调吞写错。Pidofx/Ownx 的 `cli/run.cpp` 和 Watchfile `flush_group` 未核输出流失败状态。这些是本页冻结基线的**静态线索**，不是本页动态复现。未来合入应以新任务记录更新本索引，不能把本页文档提交称为代码已修。

这些工作已有并行负责人，不是无人处理：`20261129-go-output-record` 及 `20261129-{urlx,emptyx,exitx,recentx,logx}` 由 `/root/go_output_contract` 实施，原红例与修复验收跟踪 `RUNS/20261129-go-output/` 和其协调树中的 `docs/workflow/batches/20261129-go-output.md`；父已反馈动态红例，产品尚未合入本页基线。`20261129-cpp-output-{pidofx,ownx}` 由对应 C++ 负责人推进验收，记录在 `RUNS/20261129-cpp-output/` 及同名批卡；Watchfile 不在这两工具包范围，仍要处理同 F10 的实际重叠。尚未合入的批卡不作当前仓库有效链接，接手者由运行态 taskRecord 找实际路径，按最新日志判断阶段，不以这里的阶段快照代替 ready/合入/Release。

Portcheck 的原静态线索已在 0.4.1 单独返修：基线 `5daddce7` 上新增受控 writer 与 Windows 优化产物真实断管实跑为红，证明单目标成功写失败仍返回0、help/version 忽略写错和短写遗漏。现入口分别闩锁双流并汇总首错，保留单目标已有非零码、批量 JSON 预检写失败→1、Unix 单目标默认 SIGPIPE 与批量接管的区别；测试和原始日志见返修批卡，不把它冒称为另五工具包成果。Sizex 主结果 `WriteJSON`/`WriteHuman` 已检查错误并返回1，可作对照；help/version/诊断等其他路径仍按实际矩阵核验，不以一条绿色推全工具通过。Waitx0.10.1 旧 Windows 断管成功问题已修，不重复列为当前缺陷。

文档责任表和已覆盖用例可以先收口；F12 的产品输出路径必须在对应任务提供证据后才能关闭。没有依据要求跨语言 CoreSDK、C++ 公共 SDK 或强制全工具复用同一代码。
