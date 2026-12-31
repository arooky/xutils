# 机器输出的兼容性验证

把待测的本机可执行文件放在同一目录。使用 Python 3 和带有 Draft 2020-12 支持的 jsonschema 4.x。在仓库根运行下列命令，只验证一个工具时可以加 `--tool logx`。依赖只用于开发测试。测试调用指定的本机二进制，需事先核对来源。

```sh
python -B scripts/tests/output-schemas.py --bin <本机实物目录>
```

若在读取实物输出前就报 `rpds.rpds` 导入失败，先用执行校验的同一个解释器运行 `python -B -c "import sys, rpds.rpds; print(sys.executable, rpds.rpds.__file__)"`。检查私有依赖目录中的扩展是否匹配解释器版本与架构。例如 Windows x64 的 `rpds.cp315-win_amd64.pyd` 需要对应的 CPython 3.15。切换解释器时也要检查 `PYTHONPATH`，避免继续加载另一版本的依赖。

| 生产者 | 读取方式 | 判断要点 |
|---|---|---|
| [Runx](../schemas/runx-output.schema.json) | 执行、show、output、compare 各一个对象 | 预演没有执行时间和退出码。目录冲突时为 `invalid_out`，`result` 为 null。捕获或发布失败也可能没有结果，需核对是否已启动。比较总有两路 `byte_diff` 和 `context`，缺少来源时对应变化为 null。磁盘记录另受记录格式约束 |
| [Logx](../schemas/logx-output.schema.json) | 静态输出校验整个对象，跟随模式每行用 `#/$defs/line` | 计算占比时 `ratio_key_filtered` 表明是否按同一键筛选过分母，`omitted` 计未展示的命中次数。终端转义不改变 JSON 解码值。统计对象不能当作跟随事件。输入为 JSONL 时另设输入选项 |
| [Diffline](../schemas/diffline-output.schema.json) | 每次一个对象 | 相同、不同和输入错误分开判断。不同仍有结果，每个差异块的种类与左右行数必须对应 |
| [Jsoncheck](../schemas/jsoncheck-output.schema.json) | 按命令面选择相应结果 | 实际类型中的字符串 `"null"` 表示找到空值，缺失节点没有实际类型。结构比较按下标输出路径。基准模式每份输入或每条记录输出一个 JSON 对象 |
| [Whichx](../schemas/whichx-output.schema.json) | 查命令或列路径 | 路径编号从 1 开始，首选是给定查找范围内的首个候选。快照的搜索字段重复时返回 `invalid_env_file` 和空结果。转发目标只作线索，不能据此判断当前 Shell 会调用什么 |
| [Envx](../schemas/envx-output.schema.json) | 单查、列出、拆分、检查 | 配置键非空且不含 NUL。枚举默认仅列名称，`--reveal` 才带 `value`。检查只返回名称、状态与通过标志，名称清单另附计数汇总 |
| [Kvx](../schemas/kvx-output.schema.json) | 查看、查询、比较、模板检查 | `inspect` 和普通 `diff` 默认省略值。`--reveal` 显示全部条目的值，`get` 直接返回指定值。模板检查未通过时仍返回问题清单 |
| [Driftx](../schemas/driftx-output.schema.json) | 快照、比较和核对的命令输出 | 包含环境变量的快照默认只保存状态，`--env-values` 显式采集原值。仅 `snapshot` 可报告 `snapshot_conflict`，此时 `result` 为 null。磁盘快照另有格式 |
| [Recentx](../schemas/recentx-output.schema.json) | 一次扫描 | 分组计数与总数一致。时间上界不含终点 |
| [Emptyx](../schemas/emptyx-output.schema.json) | 一次扫描 | 文件和目录分别计数 |
| [Sizex](../schemas/sizex-output.schema.json) | 大小统计 | 路径字节数非负，损坏清单须拒绝 |
| [Pidofx](../schemas/pidofx-output.schema.json) | 查询进程 | 仅匹配命令行时 `queries` 为 null。`--show-command-line` 显式回显，未读到为 null。`command_line_unavailable` 表示不可读的数量 |
| [Ownx](../schemas/ownx-output.schema.json) | 查询本机资源 | TCP 监听记录的 PID 未确认时为 `null`。`--explain` 的 `evidence.bindings` 按监听地址列出已确认 PID 和未归属记录数。关键数据不可读时不能将缺失字段视为空列表 |
| [Dnsx](../schemas/dnsx-output.schema.json) | 解析记录 | 重复查询的 `with_records` 只计已完成且有记录的轮次，单次查询省略。分别核对集合一致性和各轮是否启动 |
| [Encx](../schemas/encx-output.schema.json) | 编码检查和转换 | `inspect` 与 `find` 的 `encoding_basis` 描述判定依据，`ascii` 和 `empty` 不能确定来源编码。预检备份冲突时 `result` 为 null，写入时才发现的冲突保留逐文件结果 |
| [Exitx](../schemas/exitx-output.schema.json) | 数字解释、`last` 和 `run` | 正常退出核对有符号、无符号、十六进制与匹配列表。直接退出 143 保留数字，Unix 真实信号终止单列信号编号和名称 |
| [Gitrecent](../schemas/gitrecent-output.schema.json) | 提交与文件汇总 | 路径列表为纯文本或NUL时不套用JSON信封 |
| [Gitwhy](../schemas/gitwhy-output.schema.json) | 历史、单行、区间和归属比较 | 单行工作树查询省略 `revision`，区间按提交中的行号对齐。比较时区分仅一侧、两侧都有和均缺失 |
| [Hashx](../schemas/hashx-output.schema.json) | 摘要、校验、比较、清单、重复项与差异 | 默认 v1，v2 保留空目录。核对文件大小、计数和严格扫描失败。离线改名候选不代表确定的移动 |
| [Headx](../schemas/headx-output.schema.json) | 文件头 | 默认 `magic` 和 `text.preview` 为 null。`--preview` 和 `--hex N` 分别控制预览与指定字节数。ZIP 可选诊断核对目录状态、原因和读取上限 |
| [Linex](../schemas/linex-output.schema.json) | 行统计 | `longest_at` 包含路径、从 1 开始的行号和 Unicode 标量数。无行时为 `null`。清单格式错误要整体拒绝 |
| [Newerx](../schemas/newerx-output.schema.json) | 时间关系 | 先确认比较完成，再读 `newer`。较旧与相等均可返回 1，缺失和无权读取分别返回 4 和 5 |
| [Pathx](../schemas/pathx-output.schema.json) | 路径子命令 | 单条对象按 `command` 区分，物理解析核对末段链接状态，批量另核对顺序 |
| [Portcheck](../schemas/portcheck-output.schema.json) | 单目标与批量探测 | `result.status` 说明本次结果，`reachable` 仅在 TCP 连通或 UDP 收到应答时为真。坏行在探测前整体拒绝 |
| [Proctree](../schemas/proctree-output.schema.json) | 默认精简进程树与显式完整视图 | `--full` 返回旧版完整字段。`target_truncated` 表示祖先视图中的目标超出深度。诊断区分未请求、不可读、空值与正常值 |
| [Retryx](../schemas/retryx-output.schema.json) | 尝试历史与末次退出码 | 以 `ok` 判断策略是否成功。策略失败时即使 `final_exit_code` 为 0，外层也返回非零 |
| [Timex](../schemas/timex-output.schema.json) | 计时报告 | stdout 仅一份 JSON。`child_output` 标明子进程输出去向，默认 stderr，可丢弃或分文件保存 |
| [Urlx](../schemas/urlx-output.schema.json) | 地址解析、编码、解码 | 分解时非空密码遮蔽为 `***`，输入和规范化地址同步处理。查询项保留同名参数和顺序。`output_utf8` 为 false 时，`output_hex` 保存完整解码字节。 |
| [Waitx](../schemas/waitx-output.schema.json) | 条件观察 | 越界 PID 在探测前返回 `invalid_input` 和空结果。`file` 默认检查存在，`non_empty: true` 表示要求非空普通文件。稳定时间仅用于非单次、非反转的文件观察 |
| [Watchfile](../schemas/watchfile-output.schema.json) | 每批事件一行 | 检查每批都有布尔字段 `result.overflowed`。合并为 `mixed` 也要保留收到的溢出通知 |

测试逐项验证工具名、实物版本、业务退出码与输出结构，另外构造错误类型、遗漏字段、错用场景和矛盾状态。仅解析 stdout，stderr 保留诊断。每个 Schema 使用自身的定义，验证前拒绝外部引用。字段之间的计数关系、排序、文件变化、流转发和保密要求继续由行为测试验证。Whichx 的独立用例见 [JSON 契约检查](whichx-json-contract.md)。

## 公开前核对敏感字段

运行 `python -B scripts/tests/delivery.Tests.py Delivery.test_public_urlx_password_schema Delivery.test_public_preview_and_source_agree` 核对公开材料。一般敏感属性只能声明字符串类型，不能附带示例或默认值。[Urlx 的结果密码字段](../schemas/urlx-output.schema.json)只能取空字符串或 `***`。改写这条掩码说明时，需同时复核 [公开校验器](../../scripts/delivery.py) 中允许的声明。不要把枚举改成任意字符串，也不要跳过整份 Schema 的检查。

## 升级前后

[兼容性检查](schema-compat.md)将旧读者约束与新生产者结果分开核对。用实物比较之前，先确认两边的工具版本、命令面及输入一致。遇到无法静态判定的引用或组合时保留复核项。每种契约只覆盖明确声明的输出模式。分享前仍需检查路径、键名、参数和环境信息。
