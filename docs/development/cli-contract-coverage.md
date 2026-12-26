# CLI 外部契约覆盖与维护责任

修改命令时，从下表找到工具设计和冒烟用例。先按[规范](../conventions.md)确定需要保持的行为，再为受影响的输入和错误路径补测试。涉及帮助首例时，查[输入准备和执行方法](task-coverage.md)。

## 30 工具代表任务与证据入口

每行列出两项常见任务。冒烟用例只检查脚本中明确断言的行为。涉及终端、管道故障、超时或进程清理时，按[回归说明](testing.md#实物与原生验收)补对应的原生测试。

| 工具设计 | 任务一 | 任务二 | 冒烟测试 |
|---|---|---|---|
| [pathx](../tools/pathx.md) | 规范化路径或批处理路径 | 计算相对路径及跨根结果 | [用例](../../scripts/smoke/cases/pathx.ps1) |
| [whichx](../tools/whichx.md) | 直接查命令选中路径 | 查多名称、全部命中或解析原因 | [用例](../../scripts/smoke/cases/whichx.ps1) |
| [timex](../tools/timex.md) | 单次外部命令计时 | 预热后重复测量并汇总 | [用例](../../scripts/smoke/cases/timex.ps1) |
| [retryx](../tools/retryx.md) | 对临时失败做有限重试 | 按退出码或错误文本选择重试并限制总时长 | [用例](../../scripts/smoke/cases/retryx.ps1) |
| [waitx](../tools/waitx.md) | 等文件或服务就绪后执行命令 | 等指定进程退出 | [用例](../../scripts/smoke/cases/waitx.ps1) |
| [portcheck](../tools/portcheck.md) | 检查一个明确地址是否可连 | 从 stdin 清单逐个检查目标 | [用例](../../scripts/smoke/cases/portcheck.ps1) |
| [dnsx](../tools/dnsx.md) | 查询名字的指定 DNS 记录 | 重复查询或与系统解析对照 | [用例](../../scripts/smoke/cases/dnsx.ps1) |
| [emptyx](../tools/emptyx.md) | 找零字节文件 | 找空目录并排除构建目录 | [用例](../../scripts/smoke/cases/emptyx.ps1) |
| [exitx](../tools/exitx.md) | 解释一个状态码 | 运行命令后解释结果，或显式传入 last 环境值 | [用例](../../scripts/smoke/cases/exitx.ps1) |
| [recentx](../tools/recentx.md) | 找目录中最近变化的文件 | 限时间或扩展名分组查看 | [用例](../../scripts/smoke/cases/recentx.ps1) |
| [urlx](../tools/urlx.md) | 解析 URL 或 stdin URL 清单 | 修改查询参数或接合相对引用 | [用例](../../scripts/smoke/cases/urlx.ps1) |
| [logx](../tools/logx.md) | 从静态日志筛选事件并合并时间线 | 跟随增长日志并带上下文输出事件 | [用例](../../scripts/smoke/cases/logx.ps1) |
| [diffline](../tools/diffline.md) | 判断两份文本有哪些变化 | 按空白或大小写规则比较并读摘要 | [用例](../../scripts/smoke/cases/diffline.ps1) |
| [driftx](../tools/driftx.md) | 保存选定范围的环境快照 | 比较两快照或检查当前环境变化 | [用例](../../scripts/smoke/cases/driftx.ps1) |
| [sizex](../tools/sizex.md) | 查看目录逻辑大小或占用大小 | 同次扫描定位最大普通文件 | [用例](../../scripts/smoke/cases/sizex.ps1) |
| [proctree](../tools/proctree.md) | 按 PID/名称查看子树和祖先 | 持续观察同一查询并消费 JSONL | [用例](../../scripts/smoke/cases/proctree.ps1) |
| [hashx](../tools/hashx.md) | 直接计算一个或多个文件摘要 | 生成或核对校验清单 | [用例](../../scripts/smoke/cases/hashx.ps1) |
| [headx](../tools/headx.md) | 判断文件类型并预览有限头部 | 查看支持格式的结构摘要 | [用例](../../scripts/smoke/cases/headx.ps1) |
| [encx](../tools/encx.md) | 默认只读检查编码/BOM/换行 | 明确转换编码或换行并按需备份 | [用例](../../scripts/smoke/cases/encx.ps1) |
| [watchfile](../tools/watchfile.md) | 观察已有文件或目录变化 | 过滤事件后执行指定命令 | [用例](../../scripts/smoke/cases/watchfile.ps1) |
| [pidofx](../tools/pidofx.md) | 按名称得到 PID | 加路径/内存等字段诊断匹配进程 | [用例](../../scripts/smoke/cases/pidofx.ps1) |
| [ownx](../tools/ownx.md) | 查指定端口的持有者 | 查指定进程的文件、端点或映射 | [用例](../../scripts/smoke/cases/ownx.ps1) |
| [jsoncheck](../tools/jsoncheck.md) | 检查配置 JSON 或 JSONL | 读取 JSON Pointer 或只读美化 | [用例](../../scripts/smoke/cases/jsoncheck.ps1) |
| [gitrecent](../tools/gitrecent.md) | 查看近期提交摘要 | 按时间/路径等条件缩小范围 | [用例](../../scripts/smoke/cases/gitrecent.ps1) |
| [linex](../tools/linex.md) | 统计文本行数与文本指标 | 找超长行或查看固定分桶 | [用例](../../scripts/smoke/cases/linex.ps1) |
| [newerx](../tools/newerx.md) | 比较两个节点修改时间 | 递归找目录最新节点再比较 | [用例](../../scripts/smoke/cases/newerx.ps1) |
| [envx](../tools/envx.md) | 查询当前环境中的变量 | 从配置取值或拆分 PATH | [用例](../../scripts/smoke/cases/envx.ps1) |
| [kvx](../tools/kvx.md) | 只读取得配置值 | 比较两份所支持方言的配置 | [用例](../../scripts/smoke/cases/kvx.ps1) |
| [gitwhy](../tools/gitwhy.md) | 找路径最后一次变化 | 查看一行或修订范围内行的归属 | [用例](../../scripts/smoke/cases/gitwhy.ps1) |
| [runx](../tools/runx.md) | 执行命令并保留记录 | 查看记录或导出已捕获原始输出 | [用例](../../scripts/smoke/cases/runx.ps1) |

## 七维契约矩阵

| 核对项 | 需要区分的情况 |
|---|---|
| 默认行为 | 省略参数、显式参数与非法组合，各自是否读取输入或产生副作用 |
| 标准输入 | 终端与重定向、空输入、换行与编码、输入被多次引用 |
| 多输入 | 顺序、重复项、部分失败及最终退出码 |
| 过滤与选择 | 无匹配、边界值、筛选顺序与截断 |
| 输出 | 默认文本、静默、详细和 JSON 模式下的结果、诊断与颜色 |
| 错误恢复 | 无权限、断管、取消和超时后已完成的工作、遗留文件与子进程 |
| 补全 | 工具支持哪些 shell，脚本能否生成并由相应 shell 加载 |

只核对工具支持的功能。运行外部程序时，另查[六工具执行边界](execution-boundaries.md)中对参数、标准流和子进程状态的约定。

## 三栈组件的维护责任与复验影响

共享实现的改动需要覆盖实际调用者。各工具负责自身的参数解析、诊断、字段和退出码。

| 范围 | 改动后检查 |
|---|---|
| [.NET 共享组件](../../xutils-dotnet/shared/XUtils.Cli/README.md) | 运行完整解决方案测试。涉及标准流时，检查 Windows 中文屏幕、重定向字节和读写失败。涉及响应文件时，按调用方验证展开、缓存和错误映射 |
| [Go 结果写入器](../../xutils-go/internal/cliio/) | 验证短写与首个错误的传播，再按[Go 质量检查](go-quality.md)核对各调用方的真实管道、取消和退出码。区分结果流和子进程借用的流 |
| [C++ 应用](../../xutils-cpp/apps/) | 按[构建与测试说明](cpp-quality.md)运行 CTest，并用普通 Release 程序检查参数解析、JSON、断管和退出状态 |
| [跨语言脚本](../../scripts/README.md) | 核对所有受影响工具的用例、运行参数和报告。保留各产品对 SIGPIPE、原始字节及持续事件流的不同约定 |

按[版本索引](../workflow/version-index.md)查工具版本和本地标签。
