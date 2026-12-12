# CLI 外部契约覆盖与维护责任

工具的命令面见各行设计，版本和本地标签查当前交付表，共用契约见[规范](../conventions.md)。本页列出代表任务和对应的验收证据。F03 的实物表与首次输出调查冻结于 2026-11-29 的 `0658b3c4432cbcab77da0fd2edf8e82c5fee06c4`；后继批次沿各自的受验版本和平台解读。维护范围见[维护说明](maintenance.md)。


## 怎样读这份表

“支持”说明当前设计和实现存在该能力，不表示本次运行了产品。下表的两项任务是代表集合的入口，不替代各版本全部必需用例。七维分别为默认值、stdin、多输入、过滤、输出、错误恢复、补全；“不适用”必须有产品边界理由，“未提供”不自动成为下一版本欠交。

- **历史包**：有后继任务帮助、代表任务和补全的验收记录；沿原 SHA、平台和限制引用，本次未重跑。
- 专项记录只证明实际覆盖的路径。后继修复或补证时，更新对应工具的证据入口与矩阵单元格；版本、合入及本机释放沿交付表和原任务查询。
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
| [portcheck](../tools/portcheck.md) | 检查一个明确地址是否可连 | 从 stdin 清单逐个检查目标 | 发布契约；0.4.1 输出矩阵与受控监听示例 |
| [dnsx](../tools/dnsx.md) | 查询名字的指定 DNS 记录 | 重复查询或与系统解析对照 | 历史包：0.12 任务包；业务验证使用自建 DNS stub |
| [emptyx](../tools/emptyx.md) | 找零字节文件 | 找空目录并排除构建目录 | 0.4.3 输出修复；0.4.4 帮助与示例在自建目录验证零字节文件、空目录与排除 build |
| [exitx](../tools/exitx.md) | 解释一个状态码 | 运行命令后解释结果，或显式传入 last 环境值 | last 环境传递及示例；0.4.2 解释结果、帮助和诊断写失败 |
| [recentx](../tools/recentx.md) | 找目录中最近变化的文件 | 限时间或扩展名分组查看 | 查找、分组与示例；0.5.2 成功结果写失败 |
| [urlx](../tools/urlx.md) | 解析 URL 或 stdin URL 清单 | 修改查询参数或接合相对引用 | 解析与 query 修改；0.9.3 单项与 stdin JSONL 输出失败 |
| [logx](../tools/logx.md) | 从静态日志筛选事件并合并时间线 | 跟随增长日志并带上下文输出事件 | 0.11.1 静态扫描资源验收；0.11.2 follow 首错取消；0.11.3 帮助分层与真实追加 |
| [diffline](../tools/diffline.md) | 判断两份文本有哪些变化 | 按空白或大小写规则比较并读摘要 | 历史包：0.6 收尾，P08；不重开已交付 F04 |
| [driftx](../tools/driftx.md) | 保存选定范围的环境快照 | 比较两快照或检查当前环境变化 | 历史包：0.7 任务与资源边界 |
| [sizex](../tools/sizex.md) | 查看目录逻辑大小或占用大小 | 同次扫描定位最大普通文件 | 0.8 完整能力包；0.8.1 六条根帮助任务及行为断言 |
| [proctree](../tools/proctree.md) | 按 PID/名称查看子树和祖先 | 持续观察同一查询并消费 JSONL | 历史包：0.6 任务包 |
| [hashx](../tools/hashx.md) | 直接计算一个或多个文件摘要 | 生成或核对校验清单 | 历史包：0.13 默认摘要与资源 |
| [headx](../tools/headx.md) | 判断文件类型并预览有限头部 | 查看支持格式的结构摘要 | 历史包：0.14.2 任务与读取安全 |
| [encx](../tools/encx.md) | 默认只读检查编码/BOM/换行 | 明确转换编码或换行并按需备份 | 历史包：0.12 任务包；F01 旧碰撞已修 |
| [watchfile](../tools/watchfile.md) | 观察已有文件或目录变化 | 过滤事件后执行指定命令 | 0.8.1 重命名读取验收；0.8.2 两条真实帮助任务与输出故障专项，实物与门禁结论以本批记录为准 |
| [pidofx](../tools/pidofx.md) | 按名称得到 PID | 加路径/内存等字段诊断匹配进程 | 0.6.2 名称 CR/LF 专项；0.6.3 输出与刷新失败 |
| [ownx](../tools/ownx.md) | 查指定端口的持有者 | 查指定进程的文件、端点或映射 | 0.10 资源查询；0.10.1 输出与刷新失败；0.10.2 分层帮助与真实查询 |
| [jsoncheck](../tools/jsoncheck.md) | 检查配置 JSON 或 JSONL | 读取 JSON Pointer 或只读美化 | 历史包：0.8 收尾，P05 |
| [gitrecent](../tools/gitrecent.md) | 查看近期提交摘要 | 按时间/路径等条件缩小范围 | 历史包：0.7 收尾，P06 |
| [linex](../tools/linex.md) | 统计文本行数与文本指标 | 找超长行或查看固定分桶 | 历史包：0.6 收尾，P07 |
| [newerx](../tools/newerx.md) | 比较两个节点修改时间 | 递归找目录最新节点再比较 | 历史包：0.5 收尾，P09 |
| [envx](../tools/envx.md) | 查询当前环境中的变量 | 从配置取值或拆分 PATH | 历史包：0.6，P03；`xutils-dotnet/tests/Envx.Tests/task_acceptance.py` |
| [kvx](../tools/kvx.md) | 只读取得配置值 | 比较两份所支持方言的配置 | 历史包：0.8 任务包，P11；有限 TOML/YAML 覆盖保持 |
| [gitwhy](../tools/gitwhy.md) | 找路径最后一次变化 | 查看一行或修订范围内行的归属 | 历史包：0.6 任务包，P10 |
| [runx](../tools/runx.md) | 执行命令并保留记录 | 查看记录或导出已捕获原始输出 | 0.7.0 记录与导出，P12；0.7.1 捕获写入与回压故障 |

Go 路径以 `xutils-go/` 为根，C++ 路径以 `xutils-cpp/` 为根。每行两项代表任务。查实际执行的版本、平台、跳过与产物时，沿该行专项或 F03 编号回到原记录。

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
| exitx | 数值直入；另有 last/run | 不读码清单；run 子进程继承 | 一个码或一条命令 | domain | 解释人读/JSON/quiet | last 须环境变量；0.4.2 已验解释结果写失败，run 保留子流 | 未提供；待决策 |
| recentx | 当前目录，默认修改时间 | 不读路径清单 | 单根目录，不是缺陷 | within/top/time/exclude/group | 列表/分组/JSON | 深层部分失败；0.5.2 已验成功结果首错及短写 | 未提供；待决策 |
| urlx | URL 直入解析，不联网 | parse 独占 `-` 逐行 | stdin 批量；非任意多位置项 | normalize、query set 等动作 | 分量/URL/JSON/JSONL | 坏输入和脱敏已有回归；0.9.3 已验单项、批量写失败 | 未提供；待决策 |
| logx | 明确日志文件/目录，默认静态扫描 | 独占 `-`，文本或 JSONL 记录 | 多文件/目录合并；follow 本次选定文件 | level/since/until/contains/regex/context/exclude | 时间线/JSON；follow JSONL | 静态扫描检查写错；0.11.2 起 follow 首错触发取消，stdin 持续开放也能退出 | 未提供；待决策 |
| diffline | 明确给出左右输入 | 至多一侧 `-` | 一对文本，不作目录 diff | 空白/大小写预处理 | 变化摘要/JSON | 相同0/不同1、取消和输入故障历史包；保留 F04 预算 | 三 shell |
| driftx | snapshot/diff/check | 不以 `-` 读取清单/快照 | 比较两快照；非批量目标 | scope、显式工具/变量名 | 人读/JSON/快照文件 | 原子写权限、子进程和首错历史包 | 三 shell |
| sizex | 当前目录，默认逻辑大小；0.8.1 六条日常任务例 | 独占 `-`，逐行/NUL | 多路径 | exclude、挂载/深度、Top-N | 人读/精确字节/JSON | 深层部分失败；主结果写失败已返回1，非全路径证明 | 未提供；非本批欠交 |
| proctree | 无筛选查看进程树 | 不读 PID 清单 | 单个 PID/名称条件；名称可匹配多个根，watch 同一查询 | PID/名称/祖先/depth/字段 | 树/表/JSON，watch JSONL | 深树、断管、信号历史包；非原子进程快照 | 三 shell |
| hashx | 文件直入摘要 | 显式内容 `-` 或 verify 清单 `-` | 多文件、路径清单、目录动作 | 算法；目录 exclude/strict | 摘要/清单/人读/JSON | 单文件失败继续、清单/临时资源/断管历史包 | 三 shell |
| headx | 文件路径直入查看 | 显式 `-`，预算沿格式 | 多路径逐项处理 | 指定格式、有限结构/预览选项 | 类型/摘要/JSON | 缺失项继续、同句柄读取及断管历史包 | 三 shell |
| encx | 文件直入只读 inspect | 单独 `-`，按动作内容流 | 多路径/目录递归 | expect/not/control/exclude | 报告/JSON；转换输出沿动作 | 原子写/备份/读取竞争/双流失败历史包 | 三 shell |
| watchfile | 单个已有目标，默认非递归 | 不读路径清单 | 单根加 recursive；非多根 | ext/exclude/hash/debounce | 事件/JSONL/quiet | 原 rename 共享读取已修；0.8.2 实测断管/dev_full，首错停止且保留既有非零码 | 未提供；待决策 |
| pidofx | 名称直入，一行 PID | 不读名称清单；`-` 是名称 | 多名并集/去重 | 精确名、命令行子串、字段 | PID/字段/JSON | 消失/权限字段沿设计；0.6.3 已验写入与刷新失败 | 未提供；待决策 |
| ownx | 端口直入；另有资源动作 | 不读目标清单 | 各动作单资源/PID | 资源类型与 PID | 列表/JSON/quiet | 无结果/权限/部分失败按动作；0.10.1 已验写入与刷新失败 | 未提供；待决策 |
| jsoncheck | 文件；按设计从 stdin 校验 | 显式 `-` 或无文件情形 | 多文件/JSONL | Pointer、根类型、重复键 | valid/invalid、JSON、只读 pretty | 严格编码、响应文件、断管与恢复历史包 | 三 shell |
| gitrecent | 当前仓库近期提交 | 不读取 | 路径条件/修订范围；非仓库清单 | 时间、作者、路径等 | 摘要/JSON/quiet | Git 参数/超时/取消/双流历史包 | 三 shell |
| linex | 当前目录行统计 | `-` 读整份文本，可与文件合并；重复 `-` 只计一次 | 多路径/目录 | 扩展名、超长阈值/指标投影 | 行数/分桶/列表/JSON | 同句柄资源、真实输入/断管历史包；旧 fd0 情形不冒称修复 | 三 shell |
| newerx | 明确两节点比较 | 不消费 stdin | 一对节点；递归找各自最新项 | tolerance、recursive | 赢家/JSON/quiet | 等时及容差0/1、权限/资源、断管历史包 | 三 shell |
| envx | 默认当前进程；无名称列变量 | `--file -` 读整份配置 | 单变量/单配置；PATH 多条不算多输入 | 指定变量、target 与 split | 值/拆分/JSON | 只读 User/Machine；配置同句柄、真实输入/双流历史包 | 三 shell |
| kvx | inspect/get/diff，沿当前方言 | 支持 `-`；格式限制沿设计 | 两份 diff；非任意配置列表 | key/section、有限格式投影 | 值/差异/JSON | 严格编码、配置/响应资源、断管历史包 | 三 shell |
| gitwhy | 一个路径查最后变更 | 不读取 | 一路径/行范围；非路径清单 | line/history/revision/lines/follow | 摘要/归属/JSON/quiet | Git 参数、取消/双流历史包；P10 屏幕实物差异单列 | 三 shell |
| runx | 默认执行一条 `-- argv` | 子进程继承，不读命令列表 | 一条命令；历史记录按命令查询 | show/output 等记录动作 | 报告/JSON；raw 原字节导出 | 0.7.1 已验捕获侧文件保全与回压故障终止；P12 为 0.7.0 原件 | 三 shell |

根帮助的受控监听、空目录、日志追加、目录大小与资源查询分别见上表 Portcheck、Emptyx、Logx、Sizex、Ownx 专项。Recentx/Pidofx 的进一步帮助分层属于非阻断体验候选，不自动新增man工件承诺。Watchfile 0.8.2 的两条有界真实事件/触发任务已完成双平台验收，见本地交付卡；不再列为待补证。

## 三栈组件的维护责任与复验影响

责任按现有[工作流](../workflow/README.md)落实：工具设计中的技术栈维护者维护长期契约，当前变更完整负责人对受影响入口、测试、文档和收口负责；明确委派时，批卡指定的父负责人承担独立复核与集成。这里不指定虚构永久人员、不把共享组件修改自动授权为全仓重写。

| 范围/当前组件 | 维护与调用者责任 | 改动影响及复验入口 |
|---|---|---|
| .NET `shared/XUtils.Cli` | C# 线维护标准流与响应文件底层打开器。产品负责显式输入、异常/退出码、解析/缓存与 raw 通道。Whichx 的标准流封装仍独立 | [组件说明](../../xutils-dotnet/shared/XUtils.Cli/README.md)、`tests/XUtils.Cli.Tests`；`scripts/tests/dotnet-terminal-contract.py`、`standard-streams-byte-contract.py` 与各产品 `console_acceptance.py`/`task_acceptance.py`。改共享流先完整 solution，再按所有实际引用者核真屏幕/字节/输入/输出失败；不据合成 Probe 放行产品。响应打开器的六个实际调用方及双平台 AOT 差分见T05 专项 |
| Go `internal/cliio/ResultWriter` | Go 线维护首错/短写小组件；Driftx、Dnsx、Portcheck 和上述 Go 输出修复五工具使用，调用方仍负责诊断/退出码及生命周期。不能把子进程借用流机械包装为文本结果流 | `result_writer_test.go`、`internal/{driftx,dnsx}/cli` 的真实管道/取消/ux 回归；按[Go 质量门禁](go-quality.md)核对双平台 test/vet/race 与可达性扫描，另验受影响优化产物与 strict smoke。Portcheck 的单目标/批量退出码适配沿其 §2.6；Waitx/Retryx/Sizex 的局部实现沿各自专项，不为统一形式重写 |
| C++ 工具局部 `cli`/`output` | C++ 线各工具负责人维护 CLI11 参数与 nlohmann JSON/系统流适配；`libs` 目前没有公共 CLI 库。维护责任已存在，不能把空 libs 当作必须造 SDK 的证据 | `tests/<tool>`、各工具 Release 外部进程/断管/任务脚本；完整 CTest 与实际 Release smoke。Hashx/Headx/Encx/Proctree 后继专项先参考；Pidofx/Ownx 见双平台输出专项，Watchfile 0.8.2 的真实输出故障及帮助任务已由本地专项交付，历史偶发不混算 |
| 跨栈外部契约与脚本 | 当前横切变更负责人维护共同行为用例及适用矩阵；产品负责人维护退出码、字段和特有边界。共享脚本的结构与参数变动要记录受影响工具 | [规范 §1/§3](../conventions.md)、[CI 说明](../workflow/ci.md)、`scripts/smoke.ps1`、`scripts/ci.py`/`scripts/tests/ci.Tests.py`。smoke 只覆盖已列断言，不替代真实屏幕、标准流故障或业务安全；同提交同环境证据复用需保留原 SHA/hash/等价依据 |

三栈共享的是外部要求：stdout 只放结果、stderr 诊断、人读/JSON 同源、保留 flags 与退出码、颜色优先级、真实失败不能误报成功。实现细节按宿主与产品设计不同：Windows 控制台 Unicode API 与字节流分流；Unix 有保留系统 SIGPIPE 的工具，也有 Dnsx 等显式映射 io_error/1 的入口，不能全仓统一覆写；Go `io.Writer` 短写和 C++ `ostream` 失败状态要各自正确传递。子进程原始字节、持续事件 JSONL、一次性 stdin 不应压成一种通用输出框架。

### F12 本地整改裁决与范围

Go 五工具输出修复覆盖成功路径首错、短写、帮助及适用诊断。已有业务非零码保留，Windows 写错与 Linux 原生 SIGPIPE 分别验收。Logx 的 follow 增加独立取消路径，原静态扫描的处理仍有效。C++ 两工具输出修复验证了 Pidofx、Ownx 成功写入或刷新失败返回 1、已有非零码优先及 Linux SIGPIPE。Portcheck 单目标与批量差异另见0.4.1 专项。上述范围均已有本地产品合入与附注标签。

**Watchfile 0.8.2 输出与帮助专项已验收并本地交付。** 本批记录分别保全 Windows 真实断管、Linux `/dev/full` 与 SIGPIPE 红例。根帮助两个任务、人读/JSON/quiet 事件、持续监视、帮助/版本、诊断及故障 streambuf 沿产品实际路径验证；首错停止，不补第二个 JSON，既有非零码优先。受验 `1b2794dd`、产品合入及附注 `watchfile-v0.8.2` 目标 `9fcee214`，备用声明支撑合入 `52117861`，三任务已清理并released。因此F12最后已知输出缺口已补齐，结合外部矩阵、小组件和三栈维护责任，原F12本地范围关闭，不要求跨语言CoreSDK或无依据全仓重写。


<details>
<summary>首次调查与当时交接原文（含随后补入的 Portcheck 记录）</summary>

本页没有修改产品。基线中 Urlx/Emptyx/Exitx/Recentx 的 `cli.go::emitOutcome` 输出失败后仍可能返回原成功码；Logx 的完整 Run 调用链在静态扫描时提前进入已处理写错的 `runStatic`，不能只看末尾 `emitOutcome` 就说静态扫描错误返回0，实际待证路径是 follow 的 `ctl.OnEvent` 回调吞写错。Pidofx/Ownx 的 `cli/run.cpp` 和 Watchfile `flush_group` 未核输出流失败状态。这些是本页冻结基线的**静态线索**，不是本页动态复现。未来合入应以新任务记录更新本索引，不能把本页文档提交称为代码已修。

这些工作已有并行负责人，不是无人处理：`20261129-go-output-record` 及 `20261129-{urlx,emptyx,exitx,recentx,logx}` 由 `/root/go_output_contract` 实施，原红例与修复验收跟踪 `RUNS/20261129-go-output/` 和其协调树中的 `docs/workflow/batches/20261129-go-output.md`；父已反馈动态红例，产品尚未合入本页基线。`20261129-cpp-output-{pidofx,ownx}` 由对应 C++ 负责人推进验收，记录在 `RUNS/20261129-cpp-output/` 及同名批卡；Watchfile 不在这两工具包范围，仍要处理同 F10 的实际重叠。尚未合入的批卡不作当前仓库有效链接，接手者由运行态 taskRecord 找实际路径，按最新日志判断阶段，不以这里的阶段快照代替 ready/合入/Release。

Portcheck 的原静态线索已在 0.4.1 单独返修：基线 `5daddce7` 上新增受控 writer 与 Windows 优化产物真实断管实跑为红，证明单目标成功写失败仍返回0、help/version 忽略写错和短写遗漏。现入口分别闩锁双流并汇总首错，保留单目标已有非零码、批量 JSON 预检写失败→1、Unix 单目标默认 SIGPIPE 与批量接管的区别；测试和原始日志见返修批卡，不把它冒称为另五工具包成果。Sizex 主结果 `WriteJSON`/`WriteHuman` 已检查错误并返回1，可作对照；help/version/诊断等其他路径仍按实际矩阵核验，不以一条绿色推全工具通过。Waitx0.10.1 旧 Windows 断管成功问题已修，不重复列为当前缺陷。

文档责任表和已覆盖用例可以先收口；F12 的产品输出路径必须在对应任务提供证据后才能关闭。没有依据要求跨语言 CoreSDK、C++ 公共 SDK 或强制全工具复用同一代码。

</details>

本轮[复用评估](reuse-assessment.md)逐项说明哪些边界值得共享、哪些差异需要保留。
