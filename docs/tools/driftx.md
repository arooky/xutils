# driftx — 本机环境快照与差异

> 状态：v0.11.2 快照实际写入目录 · 技术栈：Go · 版本目标：0.11.2

## v0.11.2 快照实际写入目录

在 Linux 私有目录中令 `jump` 指向 `real/sub`、`real/snap` 指向 `data.json`，并在当前目录和 `real` 下各准备一个 `data.json`。`readlink jump/../snap` 读出的链接文本相对 `real` 生效，`driftx snapshot --scope path jump/../snap` 应只更新 `real/data.json`。旧版在计算链接父目录和临时文件目录时先折叠了 `jump/..`，可能覆盖当前目录的同名文件。

Unix 按原顺序访问目录组件。相对链接的目标从实际父目录继续查找，反斜杠是文件名字符。临时文件和最终替换使用同一目录前缀，不能按字面路径选取另一目录。缺失目录或悬空链接返回 4，普通文件作为中间目录返回 3。Windows 使用既有系统路径规则。

写入临时文件、刷盘、关闭后，在请求替换前再次检查取消。此时已收到取消就删除本次临时文件并保存原快照。替换已经提交后不回滚。路径中的目录和链接应由调用者控制，本工具不锁住其他进程的目录更名和链接修改。

## 0.11.1 校验显式传入的工具清单路径

`driftx snapshot --tools-file= state.json` 返回 `invalid_path` / 3，不采集环境、不探测版本，也不覆盖已有文件。省略选项或提供真正的空文件仍使用默认名单。与 `--vars-file` 一样，按 pflag 的 `Changed` 判断是否指定了选项，再校验最终值。这样能区分未传与显式空串。缺值仍返回用法错误 2。`check` 先检查基线，`diff` 忽略清单。

## 0.11.0 验证项目环境要求

`driftx verify [--probe-version] [--json|-q] requirements.json` 只读检查当前进程能否满足一份项目要求。只查询规则列出的工具、变量和原生 PATH 成员，不生成或修改快照，不安装和修改环境。除通用的帮助、版本、颜色、详细与精简开关，仅接受 `--probe-version`。混用其他命令专属开关、参数数量错误返回 2。以下规则检查 git、一个变量和 PATH。

```json
{"schema":"driftx.requirements.v1","tools":[{"name":"git","version":"git version 2.50.0"}],"env":[{"name":"CI","state":"nonempty"}],"path":[{"entry":"/opt/build/bin","state":"present"}]}
```

- 严格 UTF-8 单份 JSON 对象，可有开头 BOM。schema 必需，tools、env、path 为可选数组，合计 1～4096 项，整个文件至多 1 MiB。字段名区分大小写，不接受重复成员（含转义）、未知字段、null、错误类型、重复规则或尾随值。无效规则返回 3 和 `invalid_requirements`，只报告类别或位置，校验整份规则后才开始采集。读取沿用普通文件检查及 3/4/5，拒绝目录和 stdin。
- 工具要求为名称和可选的 version。名称由 ASCII 字母、数字、下划线开头，其后还可用点、加号和连字符。仅按当前进程 LookPath 查找，未命中不能断言机器未安装。版本要求仅用于内置的 git、go、python、python3、node、dotnet、cmake、gcc、docker、pwsh，须为非空、无控制字符且无首尾空白的字符串。默认不执行命令，未探测的版本不能判为符合。仅显式给 `--probe-version` 时对这些带版本要求的工具调用固定的版本参数，每个最多 1 秒，按已有首个非空输出行逐字比较，不解析版本范围。调用者须信任 PATH 中的相应工具。文件不接受程序路径、命令行、脚本或自定义参数。
- 环境变量名规则同 vars-file，禁止 PATH，状态为 unset、empty 或 nonempty。PATH 规则的 entry 是一个条目，state 为 present 或 absent，仅比较原生列表成员，保留有效空白和内部空段，不查存在性、不解析链接。Windows 忽略名称大小写并按已有模式归一斜线与路径尾分隔符，Unix 区分大小写。按相同规则识别重复条件。
- [报告契约](../schemas/driftx-output.schema.json) 新增 command=verify。全部满足为 0，不满足或无法确认返回 1、`requirements_not_met` 及完整结果。示例 `{"satisfied":false,"failed":1,"checks":[{"kind":"tool","index":1,"name":"git","status":"version_not_probed"}]}`。按 tool、env、path 顺序，每类索引从 1 开始，path 不带 name。状态为 ok 或 tool_not_found、tool_lookup_failed、version_not_probed、version_timeout、version_unavailable、version_mismatch、env_unset、env_empty、env_nonempty、path_missing、path_present。env 失败时状态表示实际观察。人类轨给出结论和各项原因，quiet 只列未满足项，JSON 优先。两轨及详细诊断均不输出变量原值、PATH 条目、实际工具路径和版本原文。
- 对照本机 PowerShell `Get-Command -CommandType Application driftx-xm13-synthetic-missing-tool` 的未命中结果。采用按名称查找的任务，单独呈现未命中与查找失败。使用 Go 标准库 JSON 分词、filepath.SplitList、现有工具查找与版本探针，不增加依赖。验收覆盖两平台合成环境、无外部执行、版本匹配及未知、字段严格性、大小限制、状态、PATH、双轨、帮助示例、补全、Schema 正负例及 smoke。
- 版本探测回归拆分启动就绪与业务超时。仍用 200ms 实测挂起进程的超时和实际回收，另以独立有界启动检查验证夹具写入的 PID 与进程身份、就绪后取消和回收。生产探测时限不改。

## 0.10.0 复用状态快照的范围与名单

用 `driftx check --use-snapshot-scope states.json` 对照自描述的 v2 状态基线。适合从另一台机器收到状态快照、没有原清单文件时逐项比对。与按当前参数采集的普通 check 共用读取、状态投影、PATH 处理和差异报告。默认写出 v1 的行为不变。无新依赖、无外部版本探测、无全量环境枚举、无自动修改快照或系统。

- 新开关仅适用于 check。与显式 `--scope`、`--tools-file`、`--vars-file`、`--native-path`、`--probe-version` 冲突，读文件前返回 2。状态投影强制生效，可重复声明 `--env-state-only`。基线仍须通过整份文档校验。v1 无法证明采集范围，此模式以 `invalid_snapshot` 返回 3，普通 check 和 diff 保留兼容。
- 按规范顺序的 `capture_scope` 选择类别，逐一按 `env_states[].name` 和 `tools[].name` 的文件顺序查询，不追加冻结名，不重读清单。仅比较未设置、空串、非空三态，不比较或输出隐藏值。工具仅通过当前 LookPath 查找名称，拒绝路径式或含控制字符的工具名，不执行任何基线指定的路径、命令或版本查询。只比较是否找到及位置，基线即使有版本也不作为变化依据。需比较版本时，用普通 check 并明确指定可信名单及探测选项。
- v2 新快照选中 path 时记录布尔字段 `native_path`，复用时沿用其值。旧 v2 缺此字段时使用默认拆分，无法确认旧基线是否用过原生模式，诊断提示该限制。主机名和时间不比，系统与架构仍比较。
- [JSON 输出契约](../schemas/driftx-output.schema.json) 中 check 结果新增可选 `use_snapshot_scope:true`。此时 `scope` 为基线范围，`probe_version:false`，`diff.env_comparison="state_only"`，选中工具时 `tools_comparison="location_only"`。人类轨明示只比状态和工具位置，精简模式仍只列变化。同为 0，异为 1 且保留报告，参数错误 2，快照非法 3，缺失 4，权限不足 5。普通调用不增加上述报告字段。
- 在结构体绑定前以 Go 标准库 JSON 分词器逐对象核对解码后的成员名。重复成员（含转义后相同）、已知字段大小写别名、v2 未声明字段、非工具位置与版本的 null 字段或混入原值、工具重名等均为 `invalid_snapshot`，不回显输入片段。v1 仍接受缺少旧可选元数据、工具版本和无关扩展字段。v1 和 v2 的成员语义按各自版本验证，记录名称仍按既有精确区分大小写规则。
- 验收用合成探针核对实际读取名称、顺序和次数，覆盖预检查零采集、无外部执行、三态、旧 v2 与新路径模式、v1 回归、双轨与二进制示例。

## 0.9.0 只记录变量状态

在私有目录执行 `driftx snapshot --scope env --env-state-only states.json`，再用 `driftx check --scope env states.json` 检查变量是否缺失、为空或非空。两次采集的非空值不同不算变化。沿用 Go 标准库 `os.LookupEnv` 的值和存在标志，区分未设置与空字符串。状态只能说明是否设置及是否为空，不能判断配置值是否正确。只查询冻结的 16 个名称和 `--vars-file` 追加的名称，不枚举环境，不计算值的摘要、长度或相等性标记。

默认行为仍按以下 v1 章节执行。新增选项和 v2 规则如下。

- `snapshot` 显式指定 `--env-state-only` 才写 v2，`--dry-run --json` 使用相同文档。该选项也可用于 `diff` 和 `check`，让旧快照中的变量仅按状态参与比较。显式使用时范围必须包含 env，否则用法错误 2。未显式选择范围时仍采集全部三类。
- 仅隐藏 env 类原值。名称、状态、主机名、系统、架构和时间仍可见。选中 path 或 tools 时，PATH 条目、工具位置以及显式探测得到的版本首行仍可见，可能独立包含敏感信息。子进程也可能读取环境。需要限制这些信息时只选 `--scope env`。不修改既有快照，不提供加密或对其他输出的全文脱敏。
- `diff` 任一输入为 v2，或 `check` 使用 v2 基线时，选中的 env 自动按状态比较。现场采集直接保留状态。混用 v1 时仅投影旧值的存在及空值状态，即使旧侧独有的记录也不输出原值。对比旧文档不会改变原文件。未选择 env 时不比较变量。诊断、详细模式和 JSON 共用同一报告。
- Windows/Linux x64 验收使用合成探针和隔离进程，覆盖三态、名单差异、旧新双向比较、范围不同、无写盘预览、非法文档和输出失败。按本批记录执行本地门禁，无新增依赖或远端操作。

## v0.8.1 日常使用

根帮助首例为 `driftx snapshot --scope path env.json`。在新建的私有空目录里保存 PATH 快照。已有同名文件将被替换，路径可能包含个人信息。未知选项、缺值和无效选项值在标准错误中用中文说明。保留原有机器错误消息、默认结果、退出码和参数语义。

## 0.8.0 比较可信度与 PATH

保留 `driftx.snapshot.v1` 读写、默认 JSON、默认拆分及原退出码。0/1 和 `identical` 只回答选中字段的记录是否相同，不能保证机器环境完整相同。旧快照没有范围、清单或探测条件。只有一侧记录的名字不能证明另一侧不存在，`found=false` 只表示没有拿到可用路径，`version=null` 不等于版本相同或工具消失。建议使用同样的范围、清单和路径模式采集，再加 `--diagnostics` 查看差异原因。

snapshot、diff 和 check 均接受以下两个独立布尔开关。

- `--native-path` 在采集时使用当前操作系统的 Go `filepath.SplitList`。Windows 将引号内的分号保留在同一段并移除引号，Unix 保留有效空白。保留内部空段、顺序和重复，整串为空得到空数组。比较两份 PATH 条目时不修剪首尾空白，仍按各自平台处理大小写、斜线和尾部分隔符。仅改变 PATH 数组，不改变工具查找、工具路径比较和环境变量。diff 不重新拆解已保存的条目。旧快照已经丢失的字符无法恢复，换模式请重新采集。
- `--diagnostics` 添加采集或比较说明。人类轨写 stderr，`-q` 抑制说明。机器轨仅在有结果时增加 `result.diagnostics`，包含 `native_path` 布尔值和有序 `notes` 数组。项为 `{side,scope,name?,code,message}`，脚本使用 code，message 为中文提示。诊断不写入快照，不附加变量原值、工具路径、错误原文或探测输出。已有详细输出和快照仍可能含敏感数据。原始输入文件不可读、格式错误仍按既有退出码失败，不输出部分成功。没有 `--probe-version` 绝不执行版本命令，不因基线内容扩大查询。

| 诊断来源 | 代码及含义 |
|---|---|
| current（现场） | `not_collected` 本次范围或名单未采集，`path_unset` PATH 未设置，`path_empty` PATH 为空，`legacy_path_loss` 原始 PATH 用默认拆分和原生规则所得不同 |
| current/tools | `lookup_miss` 未取得匹配，`lookup_restricted` 当前目录或权限限制，`lookup_failed` 其他查找错误。查找受限时也给普通人读警告，不断言未安装。系统 LookPath 可能把中间访问失败归并为普通未命中 |
| current/tools | `version_skipped` 未开启，`version_timeout` 超时，`version_nonzero` 非零，`version_start_failed` 启动失败，`version_empty` 无首行 |
| baseline（check）、left/right（diff） | `conditions_unknown` 无法确认 v1 采集条件，`empty_unknown` 所选集合为空，`entry_unknown` 名字未记录，`lookup_unknown` 无可用查找结果，`version_unknown` 版本未知。只对选中范围诊断，v1 永不猜测未采集或失败原因 |

对照依据为本轮固定 Go 1.27.4 的 src/path/filepath/path_windows.go、path_unix.go 及同机 Envx/Driftx 路径实验。对包含分号的 Windows 引号段和 Unix 尾空白，默认规则会丢失原意，保留旧规则可复查已有基线。原生模式只处理条目边界，不替代命令解析；系统查找可能忽略不可访问候选，不能凭未命中断定未安装。

例如用 `driftx snapshot --scope path --native-path env.json` 保存，再用 `driftx check --scope path --native-path --diagnostics --json env.json` 检查。原生模式和诊断只适用于明确指定它们的调用，读旧快照时不自动启用。验收包含两个平台的实际拆分、空段与顺序、旧结果和磁盘兼容、名单差异、受限查找及版本失败、关键输入失败与双流路由。

[日常用法与示例](../user/tools/driftx.md) · [源码版本核对](../workflow/version-index.md)

本版另按[双平台 Go 门禁](../development/go-quality.md)使用 Go 1.27.5。Driftx 实物链接 x/sys v0.50.0，x/net 与 x/text 为共享模块依赖。以下 0.7.1 说明仅记录旧版本。

## v0.7.1 依赖维护范围

沿用既有完整能力与 CLI、JSON 字段、退出码及默认行为。共享模块升级为 x/net v0.62.0、x/text v0.43.0、x/sys v0.49.0，本工具仅把实际链接的依赖计为运行依赖；双平台实际依赖与许可证随本次优化产物保存。版本变化用于区分新依赖构建，旧标签和旧实物保持。验收复用同源全模块门禁，并在本版本上重跑受影响包、帮助/版本、专属实物与 smoke。详情见依赖维护批卡。

本工具 Windows/Linux 均实际链接 x/sys v0.49.0；x/net 与 x/text 只在共享模块图，不计为本工具运行依赖。

## 0.7 本次设计与完成条件

两项常用任务：保存当前选定范围的环境快照；用 diff/check 判断两份快照或当前环境是否发生变化。保留原命令、位置参数、JSON 字段/顺序、变量原值和检查类0/1。新增独立管理选项 `--completion bash|zsh|pwsh`，只输出脚本；与业务/管理选项或位置参数冲突退出2。根帮助引导任务，snapshot/diff/check 各自提供相关选项、至少两条实跑示例及恢复提示。stdin 与多目标仍按原命令面。

先复现安全违约：Windows覆盖受限快照，临时文件与最终文件不得扩大原目标DACL；创建临时文件时传入显式受保护的目标DACL，不能写完后补ACL。新文件仍系统默认DACL，Unix仍0644受umask影响。Unix使用非阻塞打开并对已打开句柄验证普通文件，防止stat后交换FIFO造成阻塞；保留原有指向普通文件的链接。

版本探测总时限覆盖直接进程、子孙与管道排空。独立Unix进程组/Windows Job限定本次拥有的树；Windows挂起创建、先入Job再恢复，失败先终止尚未执行的子进程。超时终止拥有的树、关闭泄漏管道兜底，仍version=null并沿用警告与成功采集语义。辅助探测不能成为持久后台服务入口；取消细节依据实证和规范确定，不暗改其他工具正常结束契约。

本工具stdout写失败返回1并只向stderr诊断，不输出第二份JSON；Unix保留SIGPIPE惯例。完整Windows/Linux全module test/vet、优化产物、任务/帮助例/三shell补全、权限/文件/进程/输出安全负例。原始失败及精确命令存20261124-driftx-ux运行目录。保留新文件默认与敏感原值契约，不新增SDK或改变全局规范。

0.7 明确取消行为：Unix SIGINT退出130、SIGTERM退出143；Windows Ctrl+C/Ctrl+Break均映射Interrupt退出130。取消版本采集时先结束自身进程组/Job及管道，不写快照、不修改check基线、不发布部分业务JSON，只向stderr诊断。此为本版新增明确行为；普通单工具1秒超时仍仅version=null，采集整体成功。探测正常结束也清理隔离后代；Unix不能防御主动setsid脱离进程组的恶意程序，但deadline仍关闭自己持有的管道以保证返回。Windows无法安全入Job时在恢复前终止子进程并报告该工具启动失败，绝不先运行后补隔离。

Windows实现保留ACE授权并保护暂存/目标DACL不新增目录继承ACE；可能将原本可继承更新的DACL标记为protected，以防重命名时注入较宽父目录ACE。AUTO_INHERITED控制位是系统继承处理记录，不作为授权变化；测试比较其余DACL/ACE。新文件仍默认DACL，不在本包增加私有新文件契约。

> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 负责人：xutils-go 线 · 日期：2026-11-16
> driftx 是 Go 项目（`xutils-go/`）的工具。落地路径：`cmd/driftx` + `internal/driftx/{cli,core,output}`（避开 sizex 已占用的 `internal/{cli,core,output}`）。早期方案中的 resolve / plan / apply、注册表 / VS 工作负载 / 证书 **本版不做**。

## 1. 一句话定位

driftx 按要求文件核对项目环境，也可把本机选定的环境（PATH 条目、若干常见工具的 which、一组显式环境变量名）写成 JSON 快照，比较两份快照，或用**当前选定采集范围**直接对照一份基线；**不是 apply/plan**，不是 envx。v0.3 可对已找到的工具只读 spawn 版本旗标。v0.4 可用 `--tools-file` 追加额外工具名并入 `LookPath`（及可选 `--probe-version`）。v0.5 的 `check` 在内存里采集一次再比较，不写第二份快照。v0.6 在 `snapshot` / `check` 上增加 `--vars-file`，只追加明确列出的变量名；`diff` 忽略该选项。

核心边界（防止功能膨胀）：

- 支持 `snapshot`、`diff`、`check` 和 `verify`。verify 仅读取项目规则列出的条件，见文首。没有 apply、plan 或 resolve，不写回环境。`check` 不调用 `WriteDocument`，不修改基线，不修改系统。
- snapshot 和普通 check 缺省范围冻结：PATH 拆条 + 冻结 10 个常见工具 `LookPath` + 冻结 16 个环境变量名。`--scope` 开关三类；`--tools-file` 在冻结工具后追加名；v0.6 `--vars-file` 在冻结变量后追加名，不改变冻结表或 PATH 拆条规则。版本探测仍只在 `tools` 打开且显式 `--probe-version` 时执行冻结 argv。不做注册表、VS 工作负载、证书、Windows 服务。
- 写快照文件是 I/O；读 `--tools-file` / `--vars-file`、逐名 `LookupEnv`、`LookPath`、子进程版本探测、时钟、主机名都是 I/O。比较两份已加载文档可以纯函数化。禁止把「当前机器环境」、读清单文件或 spawn 当成纯计算；不枚举、不修改环境。
- 快照文件、`--json` 和 `--verbose` 差异细节可能含环境变量敏感原值；用户只应列出任务必要变量，测试只用合成值。默认人类 diff / check 仍只显示变量名字与变化，不新增原值展示或脱敏机制。

### 1.1 与 envx / whichx 的分界

| | driftx | envx | whichx |
|--|--------|------|--------|
| 动作 | 快照一小撮环境；比较两份快照；或对照一份基线与当前采集，按要求文件检查项目环境 | 查**一个**进程环境变量 | 解析命令会执行哪个文件 |
| 读什么 | PATH + 冻结工具名（可加 `--tools-file`；可选 spawn 版本旗标）+ 冻结变量名（可加 `--vars-file`，只逐名 LookupEnv） | 当前进程环境块里恰好一名 | PATHEXT / 候选次序 / `--why` |
| 写 | 只有 `snapshot` 写 JSON 文件（`--dry-run` 不写）。`check` 不落盘 | 不做 | 不做 |
| 退出码检查语义 | `diff` / `check` 无差异=0，有差异=1 | 未设置=1 | `resolve` 未命中=1 |
| which | `os/exec.LookPath`，只记录路径 | 不 which | 完整命令解析 |

脚本里「这个变量现在有没有、值是什么」用 envx；「系统会执行哪个 git」用 whichx；「把这台机器的一小撮环境冻成文件、跟另一份比」用 driftx。本版 **不**调用 envx/whichx，**不**复制 whichx 的 PATHEXT / 占位符 / `--why`。

### 1.2 对标与取舍

| 工具 | 核心能力 | driftx 采纳 | driftx 不采纳 |
|------|----------|-------------|---------------|
| 早期方案 `driftx snapshot/diff` | 环境 Git 的最小闭环 | 子命令 snapshot / diff / check；JSON 文件；`--scope` 取值 `path` / `tools` / `env`；只读版本探测；`--tools-file` 追加工具名；v0.6 `--vars-file` 追加显式变量名；check 用当前范围对照基线 | resolve / plan / apply；`--scope dotnet`；环境枚举/修改；从基线路径启动程序或按基线名字扩大采集；把空数组猜成 scope |
| POSIX `which` / `command -v` | PATH 上找可执行文件 | `exec.LookPath`（含 Windows PATHEXT 的 OS 语义） | whichx 的健康检查、`--stat`/`--hash` |
| `<tool> --version` | 打印版本首行 | 冻结清单或 `--tools-file` 额外名上 `found=true` 时只读 spawn；超时/非零 → `version=null` | 解析 semver、比较「是否够新」、调用 envx/whichx；按额外名改冻结旗标表 |
| GNU `diff` / diffline | 逐行文本差 | 无 | 统一 diff；快照是结构化比较，不是 diffline |
| envx | 查一个变量 | 只读环境块 | 单变量查询、`--split` 标注 missing/duplicate |

按 conventions §1.1 使用 snapshot、diff、check 和 verify 四个子命令。

## 2. 命令面

```
driftx snapshot [选项] <file>
driftx diff [选项] <left> <right>
driftx check [选项] <baseline>
driftx verify [选项] <requirements.json>
```

缺少子命令、未知子命令 → 退出码 **2**。全局 flag 可出现在子命令之前或之后（如 `driftx --json snapshot env.json` 与 `driftx snapshot --json env.json` 等价；`check` 同样）。

### 2.0 当前能力

verify 只读验证项目环境要求，检查工具、可选版本、变量状态和 PATH 成员。snapshot 保存快照、diff 比较快照、check 对照当前环境。范围为path/tools/env，支持额外工具和变量清单、显式版本探测。支持按动作帮助与独立 shell 补全。默认磁盘格式为 v1，变量状态快照使用 v2。历史交付与范围从工作流记录和Git历史恢复，不以历史补丁说明代替当前使用说明。

### 2.1 全局 flag（继承全局契约）

保留 flag 语义严格遵循 conventions §1.2，长 flag 一律 kebab-case，不改义。

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一结果模型 |
| `-q, --quiet` | 只输出结果本身（见各子命令）。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式，向 **stderr** 写摘要（snapshot：主机名与时间；diff：变更的左右值） |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用 |
| `--dry-run` | **仅 snapshot**：采集但不写文件。与 `diff` / `check` 同现时忽略（二者都不修改系统状态；check 本身也不落盘） |
| `--scope <token>` | **snapshot、diff 与 check**：采集/比较范围，取值 `path` / `tools` / `env`（§2.1.1） |
| `--env-state-only` | 仅记录或比较环境变量的名称和状态，显式指定须包含 env 范围，见 §4.6 |
| `--native-path` | 采集和比较 PATH 时使用上文原生规则 |
| `--diagnostics` | 说明采集范围及比较限制，机器轨增加 result.diagnostics |
| `--probe-version` | **snapshot 与 check**：对 `found=true` 的工具（冻结清单 + `--tools-file` 额外名）只读 spawn 版本旗标（§2.1.2）。verify 仅对规则中有版本要求的内置工具进行显式探测。缺省 **关**。与 `diff` 同现时忽略（diff 只比较已写入的 `version`） |
| `--tools-file <path>` | **snapshot 与 check**：额外工具名清单（§2.1.3）。缺省 **不加**。与 `diff` 同现时忽略。check 只在基线验证通过之后读取 |
| `--vars-file <path>` | **snapshot 与 check**：显式额外变量名清单（§2.1.4）。缺省 **不加**；`env` 关闭仍读校验。与 `diff` 同现时忽略，不读文件。check 在完整基线、tools-file 校验后读取 |
| `-h, --help` | 显示根或当前动作的帮助及真实示例（§2.4） |
| `--completion <shell>` | 独立生成bash/zsh/pwsh补全，详见§2.4 |
| `-V, --version` | 版本，输出 `driftx 0.11.2` |

`--dry-run` 必须提供：snapshot 会写文件（conventions §1.2）。不成对 `--no-dry-run`。不成对 `--no-version`。

无 `-o` / `--output`（文件路径用位置参数）。

#### 2.1.1 `--scope`

取值只能是小写 `path`、`tools`、`env`（PATH 条目 / 工具 which / 环境变量名）。**不是** `--scope dotnet`，也不是自定义工具名或变量名（额外工具名走 `--tools-file`，额外变量名走 `--vars-file`，均不是 scope token）。

解析：

- 可重复：`--scope path --scope tools`
- 可逗号分隔：`--scope path,tools`；逗号两侧空白忽略
- 可混用：`--scope path --scope env,tools`
- 重复 token 取并集；规范顺序恒为 `path`、`tools`、`env`（与输入顺序无关）
- **缺省**（未出现 `--scope`）等于三者全开，与 v0.1 快照文档形状兼容：`path` 为 PATH 非空条目，`tools` 冻结 10 项（未传 `--tools-file` 时），`env` 冻结 16 项（未传 `--vars-file` 时）
- 未知 token（`foo`、`PATH`、`dotnet`）、解析后为空（`--scope ,`）→ `error.code="usage_error"`，退出码 **2**
- `--scope` 缺值 → pflag 用法错误，退出码 **2**

snapshot：只采集选中类。未选中的字段仍存在于文档中，值为空数组 `[]`（保持 `driftx.snapshot.v1` 字段集）。未选中类跳过对应采集 I/O（`tools` 关闭则不 `LookPath`、不 spawn 版本；`env` 关闭则不查冻结或额外变量名；`path` 关闭则不拆 PATH）。**出现 `--tools-file` / `--vars-file` 时仍读取并校验各自文件**（缺文件仍退出 4），即使对应 scope 未选中；两者同给时先 tools-file 后 vars-file，失败不采集、不写快照。元数据（`captured_at` / `os` / `arch` / `hostname` / `path_separator`）始终写入。

diff：只比较选中类。未选中类的差异**不计入** `identical`：`path` 关闭时 `path.equal=true` 且 `added`/`removed` 为空；`tools` / `env` 关闭时对应数组为 `[]`。`os` / `arch` **始终比较**（不属于 `--scope`）。`check` 使用同一规则。v1 快照没有 scope 字段，**不得**把空数组猜成“采集时关掉了某一类”。

#### 2.1.2 `--probe-version` 与冻结版本旗标

缺省关。打开后，仅当 `--scope` 含 `tools` 且该条目 `LookPath` 成功（`found=true`）时，对 **LookPath 解析出的路径**（不是再 which 一次名字，也不是基线文档里的路径）只读 spawn 下表旗标。未找到：`found=false`、`path=null`、`version=null`，**不 spawn**。`--tools-file` 追加的名字同样走此规则。`check` 与 `snapshot` 共用这张表和超时 / `null` / 警告语义。未探测时当前 `version` 保持 `null`，不把基线里的版本字符串抄过来冒充已知版本。

旗标表写死（argv 不含程序名；本版不因 `--tools-file` 改表、不接受自定义旗标）：

| 工具名 | 版本 argv |
|--------|-----------|
| `git` | `--version` |
| `go` | `version` |
| `python` | `--version` |
| `python3` | `--version` |
| `node` | `--version` |
| `dotnet` | `--version` |
| `cmake` | `--version` |
| `gcc` | `--version` |
| `docker` | `--version` |
| `pwsh` | `--version` |

捕获规则：

- 合并 stdout 与 stderr（部分工具把版本打到 stderr，如旧版 `python --version`），取**第一条非空行**，去掉首尾空白与一行内尾随 `\r`。
- 退出码 0 且首行非空 → `version` 为该行。
- 超时、非零退出、启动失败、首行为空 → `version=null`，并向 **stderr** 写一行警告（`-q` / `--json` 抑制提示，JSON 里仍是 `null`）。snapshot **仍退出 0**（采集本身不因单个工具版本失败而失败）。
- **单工具超时上限 1s**（`context` 取消）。不把 snapshot 变成退出码 124；124 仍预留、本版不出现。
- 子进程是 I/O。测试注入可执行夹具或短超时；禁止把 spawn 当纯函数。只执行 LookPath 已经解析出的路径和冻结 argv，不再按工具名搜索 PATH。单次探测最多保留 64KiB 输出，超出部分丢弃并排空管道；超时后结束本次隔离进程树，并关闭自己持有的读管道；辅助探测正常返回也清理隔离后代。
- 额外工具名不在上表时，argv 仍为 `--version`（与表中非 `go` 行相同）。`go` 无论来自冻结清单还是文件去重后的唯一条目，仍用 `version`。

#### 2.1.3 `--tools-file`

缺省不加。打开后读取 `<path>`，把额外工具名**追加**到冻结 10 项之后再 `LookPath`（及可选 `--probe-version`）。**不**改 PATH 拆条或冻结 16 个环境变量名；v0.6 追加变量名须另用 `--vars-file`（§2.1.4），不是本选项的职责。

文件格式（读文件是 I/O）：

- UTF-8；剥 BOM；LF / CRLF / 单独 CR 均可。
- 一行一个工具名；首尾空白忽略。
- 空行、trim 后以 `#` 开头的整行注释 → 跳过。不支持行内 `#` 注释（`git # foo` 的整行视为工具名 `git # foo`）。
- 去重：trim 后与已有项**字符串相等**则跳过（大小写敏感；冻结清单在前，文件内先出现者优先）。
- 非法 UTF-8 → `error.code="invalid_path"`，退出码 **3**。

路径与失败：

- `--tools-file` 缺值 → pflag 用法错误，退出码 **2**。
- 空串、仅空白、单独 `-` → `error.code="invalid_path"`，退出码 **3**。
- 路径指向已有目录，或跟随链接后不是普通文件（FIFO、设备、指向它们的符号链接）→ `error.code="not_a_file"`，退出码 **3**。不打开该路径。
- 文件不存在 → `error.code="not_found"`，退出码 **4**。
- 无权读取 → `error.code="permission_denied"`，退出码 **5**。

行为：

- 未出现 `--tools-file`：`tools` 仍为冻结 10 项（与 v0.3 快照形状兼容）。
- 文件存在但有效名为空（仅空行/注释）：等同未追加，仍为冻结 10 项。
- `--scope` 不含 `tools`：仍读文件；`tools` 仍为 `[]`，不 LookPath、不 spawn。
- 与 `diff` 同现时忽略（不读文件；diff 只比较已写入的 `tools[]`）。
- 与 `check` 同现时：基线必须先通过校验；然后读取该文件。文件失败则不采集、不探测。`--scope` 不含 `tools` 时仍读文件，但 `tools` 仍为 `[]`，不 LookPath、不 spawn。
- 重复指定时只校验最后一个 `--tools-file` 的值，末次为空串也会被拒绝。不接受逗号分隔多路径。
- 额外名仍走 `exec.LookPath`，不调用 whichx。

#### 2.1.4 `--vars-file`

v0.6 在 `snapshot` / `check` 上读取 `<path>`，仅把显式列出的额外环境变量名追加到冻结 16 项之后；`diff` 接受选项但完全忽略，不读文件、不校验路径或内容。不是 dotenv，不加载变量值，不设置、删除或枚举环境；PATH 始终走专用 `path` 字段。

文件格式与上限（必须整份校验后才采集）：

- **严格 UTF-8**；仅文件开头可有一次 UTF-8 BOM，解析时剥离。其他位置的 BOM（含重复 BOM）拒绝，非法 UTF-8 拒绝。接受 LF / CRLF / 单独 CR 换行。
- 每行先 trim 首尾空白；空行、trim 后以 `#` 开头的整行注释忽略。
- 每个有效行只能是一个 **ASCII** 名称，完全匹配 `[A-Za-z_][A-Za-z0-9_]*`。不允许值、赋值或行内注释：`NAME=value`、`NAME value`、`NAME # comment` 均非法；非 ASCII 名称、NUL 等同样非法。
- **拒绝 PATH 的全部大小写变体**，例如 `PATH`、`Path`、`path`、`pAtH`；不能通过本清单把 PATH 混入 `env[]`。
- 原始文件最多 **1 MiB（1,048,576 字节，含 BOM）**；有效行最多 **4096 行（忽略空行/整行注释后、去重前计数，包含与冻结名重复的行）**。恰好上限可接受；重复行不能绕过行数上限。读取有界，检测超界后不继续无界读取。
- 非法编码/BOM、非法名称、PATH 变体、字节或有效行超界 → `error.code="invalid_path"`，退出码 **3**；`result=null`，不采集、不探测、不写快照。

选项、路径与读失败：

- 用 pflag String 选项；**后给的 `--vars-file` 覆盖前值**，只读取最终路径；不合并多个文件、不接受逗号分隔多路径。
- 用 pflag **`Changed("vars-file")`** 区分未给与显式空路径：未给不读清单；显式 `--vars-file ""` / `--vars-file=` 不得当作未给。
- 缺值 → pflag `usage_error`，退出码 **2**（diff 也不能绕过参数解析错误）。空串、仅空白或单独 `-` → `invalid_path`，退出码 **3**，不从 stdin 读取。
- 路径不存在 → `not_found` / **4**；权限不足 → `permission_denied` / **5**。
- 打开前 stat 并跟随符号链接，必须是普通文件；目录、FIFO、设备、socket 或指向它们的符号链接 → `not_a_file` / **3**，不打开、不阻塞。指向普通文件的链接按目标读取，断链仍是 `not_found` / **4**。
- 其他文件系统/读取失败沿既有 **`mapFSError`** 映射，未归入缺失或权限的读失败为 `invalid_snapshot` / **3**；不新增 error.code，不把这些失败误改成内容错误 `invalid_path`。

采集、身份与兼容：

- 未给选项，或清单只有 BOM/空行/注释：`env` 打开时仍为冻结 16 项。
- 合并顺序：**冻结 16 项在前，额外名按文件首次出现顺序在后**。按 **Ordinal 字符串精确相等（大小写敏感）** 去重，不排序、不大小写折叠。例如 `HOME` 与冻结项重复而被跳过；`Home` 则是独立快照键。
- Windows 的 `os.LookupEnv` 本身不区分大小写，`HOME` 与 `Home` 可能读取同一个 OS 变量；**快照键仍是精确身份**，两者不能合并。Unix 查询与快照键均区分大小写。
- 未设置为 `set=false, value=null`；已设置为空串为 `set=true, value=""`，不将二者等同；值原样保留，不做 trim、展开或赋值。
- 名称通过 **`CaptureConfig.ExtraVars`** 注入 **`CaptureEx`**；采集只调用 **`Probe.LookupEnv`** 查询冻结与额外名，不调用 `os.Environ` 等环境枚举，不修改环境。`env` 关闭时仍读取并校验清单，但 `env=[]`，不 LookupEnv 这些变量。
- `snapshot` 两份清单按 tools-file → vars-file 校验后才采集；`check` 严格按参数 → 完整基线校验 → tools-file → vars-file → **唯一一次 CaptureEx** → 现有 `DiffDocumentsWithScope`（§2.2）。清单失败零采集/零探测；不按基线名字扩大 LookupEnv，不执行基线工具路径，不写文件。
- 磁盘仍是 **`driftx.snapshot.v1`**，额外项只使用现有 `env[].{name,set,value}`；不新增 vars-file metadata 或磁盘 scope，不从空数组猜采集范围。CLI 报告现有 `scope` 保持原义。diff 沿现有有序并集：冻结名优先，其余按左侧首次顺序再右侧首次顺序，键精确去重。
- **无新选项时结果字节不变（除 version）**。快照文件 / JSON / verbose 可能暴露敏感原值；只列必要变量，夹具只用合成变量。默认人类 diff / check 只显示名字与变化，保持不变。

### 2.2 子命令

#### `verify <requirements.json>` — 只读验证项目环境

详见文首 0.11.0 的规则、报告和边界。

#### `snapshot <file>` — 把本机一小撮环境写成 JSON 文件

采集当前进程所见的 PATH、工具清单的 `LookPath`、冻结与显式额外环境变量名（受 `--scope` 裁剪；`--tools-file` 追加工具名；`--vars-file` 追加变量名；`--probe-version` 时另 spawn 版本），写入 `<file>`。磁盘上的文件是 **快照文档**（§4.5），不是 CLI envelope。显式清单先 tools-file 后 vars-file 完整校验，之后才采集或写盘。

```bash
driftx snapshot env.json
driftx --json snapshot env.json
driftx snapshot --scope path env.json
driftx snapshot --scope tools --probe-version env.json
driftx snapshot --scope tools --tools-file extra.txt env.json
driftx snapshot --scope env --vars-file vars.txt env.json
```

规则：

- `<file>` 必需；恰好一个路径。Windows 上同时接受 `/` 与 `\`。
- 单独 `-`、空串、仅空白 → `error.code="invalid_path"`，退出码 **3**（本版不从 stdin 写快照）。
- 路径指向已有目录，或跟随链接后不是普通文件（FIFO、设备、指向它们的符号链接）→ `error.code="not_a_file"`，退出码 **3**。不打开该路径。
- 父目录不存在 → `error.code="not_found"`，退出码 **4**。
- 无权写入 → `error.code="permission_denied"`，退出码 **5**。
- 已有普通文件：**覆盖**（不交互）。覆盖是 I/O。先解析实际写入目标，在该目标所在目录创建临时文件，把完整 JSON 写入、`Sync`、关闭后，再原子替换该目标。Windows 使用 `MoveFileExW`（`MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH`）；其他平台使用同目录 `rename`。替换之前的任何失败，以及替换本身失败，都必须保留目标原字节并删除本次临时文件。禁止先删除旧目标再重试替换。只读目标仍为 `permission_denied`（退出码 5），不替换。
- **新文件**（请求路径不存在，且该路径不是已存在的符号链接）：临时文件模式 `0644`，受 umask 影响。创建后不再 chmod 抬高权限。
- **已有普通文件的权限**：临时文件在写入任何快照字节之前，权限位（`mode & 0777`）不得宽于该文件。以目标权限位创建，并在写入前 chmod 到该权限位（抵消 umask 清位；不会在文件已含数据后才放宽）。替换后目标权限位与覆盖前相同。不复制 setuid / setgid / sticky。`0600` 不得变成 `0644`。Windows 覆盖时在创建临时文件时绑定已有目标的受保护 DACL，避免引入更宽的父目录继承权限。新文件使用默认 DACL。
- **文件符号链接**（含相对链接与链接链）：跟随到最终非符号链接。相对目标相对于链接所在目录的物理目录解析（先解析父目录里的符号链接），不相对于进程工作目录。Unix 将请求路径和链接目标中的 `..` 留给系统按顺序解析，Windows 继续显式解析链接目标的目录部分。最终文件缺失仍是断链。临时文件建在最终普通文件所在目录，原子替换的是该文件；原始链接节点与链接文本保持不变。链接链逐级跟随，最多 40 跳。成环或超过上限则失败，退出码 **3**（`invalid_path`），不修改链上任何节点，不创建临时文件。
- **断链**：链上某一跳的目标不存在则失败，退出码 **4**（`not_found`）。不创建缺失目标，不把符号链接换成普通文件。
- **目录**：请求路径经跟随（`stat`）后是目录，含指向目录的符号链接 → `not_a_file`，退出码 **3**。不删除目录，不替换链接。下层写入在确认目标是目录时直接失败，不创建临时文件、不删除目录。
- **非普通文件**：请求路径经跟随（`stat`）后不是普通文件（FIFO、字符设备、套接字，含指向它们的符号链接）→ `not_a_file`，退出码 **3**。不打开该路径，不创建临时文件，不修改 FIFO 或链接。目标不存在时仍按新普通文件创建。
- `--dry-run`：仍采集并出报告，`written=false`，不创建/不覆盖文件。
- 缺少 `<file>`、多余位置参数、未知 flag、未知子命令、非法 `--scope`、显式 `--env-state-only` 但不含 env、`--tools-file` / `--vars-file` 缺值 → 退出码 **2**。
- `--tools-file` / `--vars-file` 指向的清单不存在 → 退出码 **4**（先于采集与写快照）。vars-file 内容/上限无效、非普通文件、权限与其他读失败按 §2.1.4 返回 **3 / 4 / 5**；`--dry-run` 或关闭 env 也不跳过清单校验。
- 采集本身：某个工具未找到、某个变量未设置、某个版本探测失败 **不是失败**，记入文档后退出 **0**。

人类轨（默认，三者全开）：

```
file     env.json
written  true
os       windows
path     42
tools    6/10 found
env      9/16 set
```

`--scope path` 时 `tools` 为 `0/0 found`、`env` 为 `0/0 set`（空数组；信息不靠颜色）。

`-q`：stdout 一行即目标路径（dry-run 仍打印该路径）。
`-v` 且非 `-q`：stderr 追加 `driftx: captured_at=... hostname=...`。

#### `diff <left> <right>` — 比较两份快照

读取两份 §4.5 文档，按结构化字段比较（不是逐行文本 diff；那是 diffline）。`--scope` 只影响比较集合，不改读入校验。`--probe-version` 忽略。`--tools-file` / `--vars-file` 忽略，不读取或校验清单（显式空 vars-file、坏内容、缺失路径也忽略；flag 缺值仍是 pflag 用法错误）。

```bash
driftx diff before.json after.json
driftx --json diff before.json after.json
driftx diff --scope path before.json after.json
```

比较集合：

- **始终计入**：`os`、`arch`
- **受 `--scope` 开关，缺省全开**：PATH 条目（顺序敏感；Windows 下比较前规范化大小写与 `/` `\`）、工具名的 found/path/**version**、环境变量的 set/value
- **不计入差异**：`captured_at`、`hostname`（元数据；`-v` 可在 stderr 打印）

PATH 比较（仅 `--scope` 含 `path` 时）：

- 规范化后序列相同 → path 无差异。
- 多重集合相同但顺序不同 → `reordered=true`，`added`/`removed` 为空。
- 其余 → `removed`（仅左）/ `added`（仅右），原文保留。
- 空 PATH 条目（连续分隔符）采集时已跳过，不占位置。

工具 / 环境变量（仅对应 scope 打开时）：

- 名称按现有有序并集比较：冻结名优先，其余按左侧首次出现顺序，再按右侧首次出现顺序追加；Ordinal 精确去重，变量键不因 Windows LookupEnv 的大小写语义而合并。不因 `--vars-file` 新增另一套 diff。
- 两侧 found/set 且值相等 → 不列出。工具路径采用平台规范化，还比较 `version`（缺字段或 `null` 与空串等同）；环境变量值原文精确比较，未设置与空值不同。
- 仅左侧有（工具 found 或变量 set）→ `only_left`。
- 仅右侧有 → `only_right`。
- 两侧都有但工具路径/版本或变量值不同 → `changed`。工具 `left`/`right`：路径不同时为路径；路径相同而仅 version 不同时为版本字符串（缺失为 `null`）；环境变量为对应原值。

失败场景：

- 文件不是合法 UTF-8 JSON、缺少必需字段、`schema` 不是 `driftx.snapshot.v1` → `error.code="invalid_snapshot"`，退出码 **3**。
- 路径为空 / `-` / 指向目录或非普通文件 → `error.code="invalid_path"` 或 `not_a_file`，退出码 **3**。
- 文件不存在 → `error.code="not_found"`，退出码 **4**。
- 无权读取 → `error.code="permission_denied"`，退出码 **5**。
- 缺参 / 多余参数 / 未知 flag / 非法 `--scope` / 显式 `--env-state-only` 但不含 env / `--tools-file` 或 `--vars-file` 缺值 → 退出码 **2**。

检查语义（写死）：

- 无差异 → 退出码 **0**，`ok=true`。
- 有差异 → 退出码 **1**，`ok=false`，`error.code="not_identical"`，**`result` 仍给出完整差异报告**。

人类轨（默认，无差异）：

```
left       before.json
right      after.json
identical  true
```

有差异时 `identical  false`，并列出 path / tools / env 段（无色时信息不丢失；颜色仅点缀 +/-）。未选中的 scope 不出现差异行。

`-q`：无差异时 stdout 为空；有差异时每行一条：`path - <entry>` / `path + <entry>` / `path reordered` / `tool <name>` / `env <name>` / `os` / `arch`。
`-v` 且非 `-q`：stderr 打印变更项的左右值。

#### `check <baseline>` — 用当前选定采集范围对照一份基线

读取一份 §4.5 文档作为左值，按当前 `--scope`、`--tools-file`、`--vars-file`、`--probe-version` 在内存中采集一次作为右值，再交给与 `diff` 相同的比较。不调用 `WriteDocument`，不生成第二份磁盘快照，不修改基线，不修改系统。`--dry-run` 与 `diff` 一样无额外作用。

```bash
driftx check env.json
driftx --json check env.json
driftx check --scope path env.json
driftx check --scope tools --probe-version --tools-file extra.txt env.json
driftx check --scope env --vars-file vars.txt env.json
```

顺序写死（与各 flag 在命令行中的出现次序无关）：

1. 校验参数。缺参、多余参数、非法 `--scope`、flag 缺值 → 退出码 **2**。此时不读基线、不读工具表或变量表、不采集。
2. 完整读取并验证 `<baseline>`（普通文件、UTF-8、JSON、`schema`、`path`/`tools`/`env` 必须是数组）。scope 关闭也不能跳过相应字段校验。失败立即返回，不读 `--tools-file` / `--vars-file`，零采集、零探测。
3. 仅当 pflag `Changed("tools-file")` 时读取并校验最终路径和清单。显式空路径是 `invalid_path` / **3**。失败不读 vars-file，不采集、不探测。
4. 仅当 pflag `Changed("vars-file")` 时读取并完整校验最终 `--vars-file` 路径与内容。显式空路径是 `invalid_path` / **3**；`env` 关闭仍读校验。失败零采集、零探测，不写文件。
5. **恰好一次 `CaptureEx`**，通过 `CaptureConfig.ExtraVars` 注入追加变量名。只按冻结名和本次显式清单调用 `Probe.LookupEnv`，绝不按基线名字扩大查询，不枚举/修改环境。版本探测只使用本次 `LookPath` 得到的路径和既定 `VersionArgs`。超时、非零、空输出仍是 `version=null` 加 stderr 警告；`-q` / `--json` 抑制警告。绝不执行基线文档中的路径或参数。
6. 用 `CompareDocuments` 比较选中记录。左标识是用户给出的基线路径，右标识是逻辑 `current`（不是文件路径，也不创建这个名字的文件）。

v1 快照**不记录** scope 或 vars-file metadata。不得把空 `tools` / `env` / `path` 猜成“当时没采这一类”，不得补齐字段或升级 schema。部分基线必须在 `check` 上使用与采集时匹配的 `--scope`、`--tools-file`、`--vars-file` 和 `--probe-version`。基线中的额外变量不会自动变成当前采集清单。

比较规则与 `diff` 相同：

- PATH 顺序敏感；Windows 忽略大小写并把 `/` 与 `\` 视为相同；Unix 区分大小写。
- 工具比较 found / path / version；环境变量比较 set / value。未设置与空串不同。
- `os` / `arch` 始终计入。`captured_at` / `hostname` 不算漂移。
- `--probe-version` 缺省关。基线里已有版本字符串、当前未探测因而为 `null` 时，这是差异，不是“未知所以相同”。

退出：

- 相同 → **0**，`ok=true`。
- 有差异 → **1**，`ok=false`，`error.code="not_identical"`，`result` 仍是完整 CheckReport。
- 用法 **2**；坏快照或非普通文件 **3**；不存在 **4**；权限 **5**。

人类轨（无差异）：

```
baseline   env.json
current    current
identical  true
```

有差异时 `identical  false`，随后的 os / arch / path / tools / env 段与 `diff` 同一投影。

`-q`：无差异时 stdout 为空；有差异时行格式与 `diff -q` 相同。减号一侧是基线，加号一侧是 current。
`-v` 且非 `-q`：stderr 写基线、`current`、本次 `captured_at`，以及变更项左右值。版本探测警告与 snapshot 相同。

### 2.3 stdin 批处理

本版 **不支持** `-` 从 stdin 读快照或批处理。见 §6。

### 2.4 帮助与示例即契约

根帮助给出保存快照、对照当前环境两项任务，并指向snapshot/diff/check动作帮助。动作已经带目标、全局flag位于动作前后时，--help仍路由到该动作。`--`之后的文本不抢作管理选项。diff帮助隐藏被兼容接受但忽略的采集flag，check隐藏dry-run；原参数解析语义不变。

根帮助先给出 PATH 示例 `driftx snapshot --scope path env.json` 和 `driftx check --scope path env.json`，另保留默认范围两例：`driftx snapshot env.json`、`driftx check env.json`。snapshot 动作五例包括 `driftx snapshot --scope env --env-state-only states.json`、`driftx snapshot --scope path env.json`、`driftx snapshot --scope tools --probe-version env.json`、`driftx snapshot --scope tools --tools-file extra.txt env.json`、`driftx snapshot --scope env --vars-file vars.txt env.json`。diff 动作三例包括 `driftx diff --scope env --env-state-only before.json after.json`、`driftx diff before.json after.json`、`driftx diff --scope path before.json after.json`。check 动作五例包括 `driftx check --scope env states.json`、`driftx check env.json`、`driftx check --scope path env.json`、`driftx check --scope tools --probe-version --tools-file extra.txt env.json`、`driftx check --scope env --vars-file vars.txt env.json`。

extra.txt每行一个工具名，vars.txt每行一个变量名；帮助先说明此准备。比较前用snapshot创建before/after，check使用与基线采集时相同的scope、清单与探测设置。历史 11 条与新增的 3 条示例逐条实跑，不删除原功能负例。帮助路由、清单示例和优化产物任务矩阵分别有回归。

补全由`driftx --completion bash|zsh|pwsh`生成。仅允许一次completion，不得混合任何动作、位置参数、--边界或其他flag；冲突和未知shell退出2、stdout为空。脚本加载后只补全动作、flag和固定枚举，不执行目标命令、AST或网络请求。Bash/Zsh可补文件路径；PowerShell文件位置沿用宿主默认补全。真实三shell消费与无执行哨兵由测试验证，不以脚本字符串包含关键字代替。

### 2.5 冻结目录（v0.1 写死，v0.2–v0.7 不改名单；额外名只追加）

工具名（`exec.LookPath`，冻结 10 个，顺序固定；仅 `--scope` 含 `tools` 时写入）。v0.4 `--tools-file` **追加**在这 10 项之后，不改本表：

`git` · `go` · `python` · `python3` · `node` · `dotnet` · `cmake` · `gcc` · `docker` · `pwsh`

环境变量名（冻结 16 个，不含 PATH——PATH 走专用 `path` 字段；顺序固定；仅 `--scope` 含 `env` 时写入）。v0.6 `--vars-file` 按 §2.1.4 精确去重后追加在这 16 项之后，不改本表；拒绝 PATH 的全部大小写变体：

`PATHEXT` · `HOME` · `USERPROFILE` · `GOPATH` · `GOROOT` · `JAVA_HOME` · `PYTHONHOME` · `PYTHONPATH` · `NODE_PATH` · `DOTNET_ROOT` · `TEMP` · `TMP` · `SHELL` · `COMSPEC` · `USER` · `USERNAME`

PATH：`LookupEnv("PATH")` 后按 `os.PathListSeparator` 硬拆（Windows `;`，Unix `:`）。默认去掉首尾空白并跳过空段，不识别引号内分号。可显式使用上文原生模式。

版本旗标见 §2.1.2。未找到的工具 `found=false` 且 `path=null` 且 `version=null`。未设置的变量 `set=false` 且 `value=null`；已设置但值为空串算 set。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

**检查语义（写死）**：`diff` 与 `check` 回答「比较集合内是否相同」。比较集合 = `os`/`arch` + `--scope` 选中类。`check` 的右值是当前内存采集，不是另一份文件。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 / 结果为是 | snapshot 已采集（dry-run 未写盘也算成功；个别工具版本探测失败仍算成功）；diff / check 无差异，verify 全部满足 |
| 1 | 一般性失败 / 结果为否 | diff/check 有差异或 verify 未满足（完整 result）；本工具stdout输出失败（stderr诊断） |
| 2 | 用法错误 | 未知子命令、未知 flag、缺参数、多余参数、非法 `--scope`、显式 `--env-state-only` 但不含 env、`--tools-file` / `--vars-file` 缺值 |
| 3 | 输入无效 | 空路径（含显式空 vars-file）、`-`、非普通文件、非法 JSON、错误 schema、非法项目规则；vars-file 编码/BOM/名称/PATH/上限无效或其他读取失败（§2.1.4） |
| 4 | 资源不存在 | 要求文件、快照或基线、父目录或不存在的 `--tools-file` / `--vars-file` |
| 5 | 权限不足 | 读/写被拒绝（含 tools-file / vars-file） |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | 预留（单工具版本探测超时不提升为命令 124） |

信号取消退出130（SIGINT/Windows中断）或143（Unix SIGTERM）；不在业务JSON中伪装为超时。Unix stdout断管保留SIGPIPE，shell通常显示141。

业务退出码：**0、1、2、3、4、5**。退出码 124 预留不出现。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。子命令式：`command` 为 `"snapshot"`、`"diff"`、`"check"` 或 `"verify"`；尚未识别子命令时为 `"driftx"`。

成功 snapshot（`driftx --json snapshot env.json`，未探测版本）：

```json
{
  "tool": "driftx",
  "version": "0.11.2",
  "command": "snapshot",
  "ok": true,
  "result": {
    "file": "env.json",
    "written": true,
    "dry_run": false,
    "scope": ["path", "tools", "env"],
    "path_count": 2,
    "tools_found": 1,
    "tools_total": 10,
    "env_set": 1,
    "env_total": 16,
    "snapshot": {
      "schema": "driftx.snapshot.v1",
      "captured_at": "2026-09-17T15:00:00Z",
      "os": "windows",
      "arch": "amd64",
      "hostname": "dev-pc",
      "path_separator": ";",
      "path": ["C:\\Windows\\system32", "C:\\Windows"],
      "tools": [{"name": "git", "found": true, "path": "C:\\Program Files\\Git\\cmd\\git.exe", "version": null}],
      "env": [{"name": "HOME", "set": false, "value": null}]
    }
  },
  "error": null
}
```

（`tools` / `env` 示意为截断；缺省 `--scope` 且未给清单时写出完整冻结目录。`--probe-version` 且探测成功时 `version` 为版本首行字符串；`--vars-file` 的额外项只追加到现有 `env[]`，不增加报告或磁盘 metadata / scope 字段。快照、JSON 及 verbose 可能含敏感原值。）

diff 有差异（`ok=false` 且 `result` 仍在）：

```json
{
  "tool": "driftx",
  "version": "0.11.2",
  "command": "diff",
  "ok": false,
  "result": {
    "left": "before.json",
    "right": "after.json",
    "identical": false,
    "scope": ["path", "tools", "env"],
    "os_changed": false,
    "arch_changed": false,
    "path": {
      "equal": false,
      "reordered": false,
      "removed": ["C:\\OldTools"],
      "added": ["D:\\NewTools"]
    },
    "tools": [
      {"name": "gcc", "change": "only_left", "left": "C:\\mingw\\gcc.exe", "right": null}
    ],
    "env": [
      {"name": "JAVA_HOME", "change": "changed", "left": "C:\\Java\\11", "right": "C:\\Java\\17"}
    ]
  },
  "error": {
    "code": "not_identical",
    "message": "snapshots differ"
  }
}
```

用法 / 尚未形成报告时：`ok=false`，`result` 为 `null`，`error` 非空。

check 有差异（`diff.right` 是逻辑 `current`，不是路径）：

```json
{
  "tool": "driftx",
  "version": "0.11.2",
  "command": "check",
  "ok": false,
  "result": {
    "baseline": "env.json",
    "scope": ["path", "tools", "env"],
    "probe_version": false,
    "captured_at": "2026-11-16T12:00:00Z",
    "diff": {
      "left": "env.json",
      "right": "current",
      "identical": false,
      "scope": ["path", "tools", "env"],
      "os_changed": false,
      "arch_changed": false,
      "path": {"equal": true, "reordered": false, "removed": [], "added": []},
      "tools": [],
      "env": [{"name": "HOME", "change": "changed", "left": "/old", "right": "/new"}]
    }
  },
  "error": {"code": "not_identical", "message": "snapshots differ"}
}
```

`captured_at` 是本次内存采集时间，不是基线里的时间。`probe_version` 反映本次 flag，缺省 `false`。

### 4.2 各子命令 result schema

| 子命令 | result 字段 |
|--------|-------------|
| `verify` | `satisfied`、`failed`、`checks[]`（见文首） |
| `snapshot` | `file`（非空）、`written`、`dry_run`、`scope`（规范序非空数组）、`path_count`、`tools_found`、`tools_total`、`env_set`、`env_total`、`snapshot`（完整文档，非空） |
| `diff` | `left`、`right`、`identical`、`scope`、`os_changed`、`arch_changed`、`path.{equal,reordered,removed,added}`、`tools[]`、`env[]` |
| `check` | `baseline`、`scope`、`probe_version`、`captured_at`、`diff`（DiffReport；`right` 恒为 `current`） |

`scope` 恒为 `path` / `tools` / `env` 的子集，规范顺序，至少一项。缺省为三者全开。

`tools[]` / `env[]` 无变更时为 `[]`（不用 null）。`change` 取值：`only_left` · `only_right` · `changed`。`left`/`right` 在缺失一侧为 `null`。

人类轨与 `--json` 同源，均渲染同一 `SnapshotReport` / `DiffReport` / `CheckReport` / `VerifyReport`。

### 4.3 错误码（error.code）

`usage_error` · `invalid_path` · `not_a_file` · `invalid_snapshot` · `not_found` · `permission_denied` · `not_identical` · `invalid_requirements` · `requirements_not_met`

| error.code | 退出码 | 触发场景 |
|------------|--------|----------|
| `usage_error` | 2 | 未知子命令 / 未知 flag / 缺参 / 多余参数 / 非法 `--scope` / 显式 `--env-state-only` 但不含 env / `--tools-file` 或 `--vars-file` 缺值 |
| `invalid_path` | 3 | 空路径、仅空白、单独 `-`；`--tools-file` 空/`-`/非法 UTF-8；`--vars-file` 显式空路径、非法 UTF-8/BOM/名称/赋值/行内注释、PATH 任意大小写、原始字节或有效行超界 |
| `not_a_file` | 3 | 路径是目录或其他非普通文件（快照、基线、`--tools-file`、`--vars-file`；含 FIFO、设备、socket、指向它们的符号链接），打开前拒绝 |
| `invalid_snapshot` | 3 | 非法 JSON、错误 schema、缺字段；vars-file 其他读失败沿既有 mapFSError 映射 |
| `not_found` | 4 | 要求文件、快照或基线、父目录或不存在的 `--tools-file` / `--vars-file`（含断链） |
| `permission_denied` | 5 | 读/写权限不足（含 `--tools-file` / `--vars-file`） |
| `invalid_requirements` | 3 | 要求文件格式、内容或大小不合要求 |
| `requirements_not_met` | 1 | 至少一项不符合或无法确认（保留完整报告） |
| `not_identical` | 1 | diff 或 check 有差异（与 result 同时出现） |

### 4.4 双轨输出

| 模式 | stdout | stderr |
|------|--------|--------|
| 人类轨 | 摘要块；`-q` 时 snapshot 一行路径、diff / check 无差异为空 | `-v` 摘要；版本探测警告；用法/输入错误 |
| `--json` | 单个 envelope | 无进度（`--json` 隐含 quiet）；错误细节在 envelope 内 |

颜色仅用于人类轨；不依赖颜色传达唯一信息。

### 4.5 磁盘快照文档（schema `driftx.snapshot.v1`）

UTF-8 JSON，缩进 2 空格，`SetEscapeHTML(false)`。这是跨机器搬运的文件，**不含** CLI envelope。**不含** `scope` 字段（范围只存在于 CLI 报告），v0.6 **不新增 vars-file metadata 或 scope**。`check` 不补写这些字段，也不把 schema 升到新版本。schema 仍为 `v1`：`tools[]` 的 `version` 可选（旧文件缺该键视为 `null`）；额外变量只使用现有 `env[]` 字段。

| 字段 | 说明 |
|------|------|
| `schema` | 恒为 `driftx.snapshot.v1` |
| `captured_at` | UTC RFC3339；diff **忽略** |
| `os` / `arch` | `runtime.GOOS` / `GOARCH`；diff **计入** |
| `hostname` | 采集失败则为 `""`；diff **忽略** |
| `path_separator` | `";"` 或 `":"` |
| `path` | PATH 非空条目数组；`--scope` 不含 `path` 时为 `[]` |
| `tools` | 冻结 10 项（未 `--tools-file` 或有效名为空时），每项 `name`/`found`/`path`/`version`；有额外名则更长；不含 `tools` 时为 `[]` |
| `env` | 冻结 16 项在前（未给 `--vars-file` 或无有效额外名时），其后为按首次顺序精确去重的额外变量；每项 `name`/`set`/`value`，未设置 false/null 与已设置空串 true/"" 不同；scope 不含 `env` 时为 `[]` |

`tools[].version`：探测成功为首行字符串；未找到、未探测、超时、非零、空输出均为 `null`。读入时剥 UTF-8 BOM；LF / CRLF 均可。非法 UTF-8 → `invalid_snapshot`。

`path` / `tools` / `env` 必须是 JSON 数组：缺字段为缺少必需字段；`null` 或其他非数组类型为类型错误；`[]` 是合法空集合。不因此把 `captured_at`、`hostname`、`os`、`arch`、`path_separator` 或 `tools[].version` 改成新的必填（`version` 缺键仍视为 `null`）。磁盘文件仍是快照文档，不是 CLI envelope。

### 4.6 环境变量状态快照与比较

`schema` 为 `driftx.snapshot.v2`。沿用 §4.5 的元数据、path 和 tools。原值数组 `env` 必须为空数组。新增 `capture_scope`，为含 env 的规范顺序范围数组，以及非空 `env_states` 数组。状态记录只有 `name` 和 `state` 两个字段。以下是截取的示意。

```json
{
  "schema": "driftx.snapshot.v2",
  "capture_scope": ["env"],
  "path": [], "tools": [], "env": [],
  "env_states": [
    {"name": "HOME", "state": "nonempty"},
    {"name": "JAVA_HOME", "state": "empty"},
    {"name": "GOPATH", "state": "unset"}
  ]
}
```

- `unset` 表示没有设置，`empty` 表示已设为空串，`nonempty` 包含纯空白。名称须符合 §2.1.4 且精确唯一。状态缺失、枚举值错误、混入原值、范围矛盾等按 `invalid_snapshot` 退出 3。旧版本无法读取 v2，不将 v2 当作 v1 的空 env 快照。
- `env_total` 按记录数统计，`env_set` 包括空串与非空。状态比较在 `diff` 的 result 或 `check` 的 result.diff 增加 `env_comparison="state_only"`。人读明确原值未比较。env 差异的 `left` 与 `right` 为状态名，未记录该名称的一侧为 null，按 `only_left` 或 `only_right` 报告。即使另一侧为 unset 也算名单差异。两侧均记录且状态不同用 `changed`。与状态投影不兼容的旧值结构按 `invalid_snapshot` 处理。
- 仅在所选范围内判断记录是否一致。与 v2 比较时，仅一侧有采集记录的类别列入 `scope_mismatch`，算差异 1。v1 空数组不能证明采集过。选中但有侧缺少采集证据时另列 `scope_gaps`。上述两个数组为空时省略。相同的未采集项不算差异。状态相同返回 0 只表示所比较记录一致，不能证明隐藏的原值或未采集项相同。`-q` 仍只列变化，完整判断范围可用 JSON 查看。

## 5. 平台与编码规则

- 所有文本按 UTF-8 处理（conventions §4）。
- 路径参数在 Windows 上同时接受 `/` 与 `\`。
- PATH / 工具路径比较：Windows 忽略大小写，并把 `/` 与 `\` 视为相同；去尾部分隔符，但保留 `C:` 与 `C:\` 的区别。Unix 大小写敏感、不转换分隔符。
- `LookPath` 使用当前进程 PATH（Windows 含 PATHEXT）。这是进程 I/O，测试须注入探针或实建临时 PATH，禁止把 which 当纯函数。
- `--tools-file` / `--vars-file` 读盘是 I/O。测试写临时文件覆盖空行/`#`/BOM/LF/CRLF/CR/缺文件；vars-file 另覆盖严格名称、PATH 拒绝、大小写精确身份与上限。禁止把清单解析当「未读盘也能得到名字」。解析字节本身可纯函数化。
- Windows `os.LookupEnv` 不区分大小写，但快照变量键与去重恒为 Ordinal 精确身份；Unix LookupEnv 区分大小写。额外名仅逐名 `Probe.LookupEnv`，不枚举环境。
- 版本 spawn 使用 LookPath 得到的绝对路径 + 冻结 argv，超时 1s。测试须注入夹具或短超时，禁止把 spawn 当纯函数。
- 命令级输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）。
- 跨平台显式用例：Windows `/` 与 `\` 的 PATH 条目在 diff 中视为相同；Unix 冒号拆分；CRLF 快照与 tools-file 可读，vars-file 的 LF / CRLF / CR 均可读；Windows 名称查询不区分大小写与快照键精确身份须分开测试。
- 交叉编译成功 ≠ 该平台运行验证通过。

## 6. 非目标

- ❌ 不做 `apply` / `plan` / `resolve`（早期方案后续阶段；本版明确不是配置器）。
- ❌ 不做注册表、VS 工作负载、证书、Windows 服务、文件版本清单。
- ❌ 不做 `--scope dotnet`、任意自定义 scope 名。
- 不做 dotenv / 变量赋值、环境枚举或修改；v0.6 `--vars-file` **只**追加显式变量名，`--tools-file` **只**追加工具名；不从基线自动扩大采集。
- ❌ 不做 `-o/--output`、stdin 批处理。
- ❌ 不做单变量查询（那是 envx）；不做命令解析全家桶（那是 whichx）。
- ❌ 不做逐行文本 diff（那是 diffline）。
- ❌ 不做 man，保留已有 shell 补全。
- ❌ 不改 envx / whichx 行为与 golden。
- ❌ 不调用 envx / whichx 二进制。

## 7. 依赖评估

### 7.1 库

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 解析（短/长 flag、`-vv` 计数、`--scope` StringArray、`--tools-file`、`--vars-file` String 与 Changed） | 已在 `xutils-go/go.mod` 的 v1.0.x | 标准库 `flag`；Cobra | 与 urlx / sizex 等同一解析器；Cobra 过重。Changed 区分未给与显式空 vars-file；pflag 版本保持，变化依赖见文首 | N/A |
| `os/exec.LookPath` | 常见工具 which | 标准库 | 自写 PATH 扫描；调用 whichx | 用户指定不改 whichx；LookPath 是 OS which | N/A |
| `os/exec.CommandContext` | 只读 spawn 版本旗标 | 标准库 | 调 whichx；解析文件版本资源 | 子进程是 I/O；1s 超时；不引入新 module | N/A |
| `encoding/json` | 快照文件与机器轨 | 标准库 | — | `SetEscapeHTML(false)`，对齐 urlx | N/A |

不引入 Cobra。不抽跨工具共享库。不依赖 envx/whichx 二进制。

### 7.2 本包文件边界

Driftx源码/测试/设计、补全PTY测试及smoke中本工具版本/当前帮助断言。最小`internal/cliio.ResultWriter`来自Waitx/Retryx/Driftx第三处相同写失败事实：只追踪首次错误/短写并阻止重复写，退出码和诊断由调用方负责；外部Writer契约测试验证。不管理flag、进程或业务，不回写已交付工具。

本版同步当前版本、严格版本断言、README 与本工具 smoke。

## 8. 发布配置（Go 线）

C# Native AOT 模板不适用。发布形态：`CGO_ENABLED=0` 交叉编译静态单文件（conventions §7）。目标 `win-x64` / `linux-x64` / `osx-arm64`。本轮仅完成 Windows/Linux 本地优化产物与验收，入口为 `scripts/smoke.ps1`；历史 `release-go.yml` 已不存在，不用它声明当前标签路由。未实跑 macOS，不 push 或查询/触发项目 Actions。

```bash
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -trimpath -ldflags="-s -w" -o dist/driftx.exe ./cmd/driftx
CGO_ENABLED=0 GOOS=linux   GOARCH=amd64 go build -trimpath -ldflags="-s -w" -o dist/driftx     ./cmd/driftx
CGO_ENABLED=0 GOOS=darwin  GOARCH=arm64 go build -trimpath -ldflags="-s -w" -o dist/driftx     ./cmd/driftx
```

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `driftx.exe` |
| `linux-x64` / `osx-arm64` | `driftx` |

- 当前版本 `0.11.2`，目标本地附注标签 `driftx-v0.11.2`；保留 `driftx-v0.7.1` 及全部历史标签。本地附注标签与远端发布分层记录，不覆盖旧标签。
- `-V/--version` 输出 `driftx 0.11.2`。
- 项目位置：`xutils-go/cmd/driftx/` + `xutils-go/internal/driftx/{cli,core,output}`。
- 每条 `--help` 示例有对应测试，含三条状态快照示例；人类轨 / `--json` / quiet / verbose 双轨及投影覆盖。门禁必须全量执行，不以只测 driftx 或交叉编译代替。

### 8.1 v0.7 验收门禁与证据口径

| 平台 | 必须运行的门禁 | 验证口径 |
|------|----------------|----------|
| Windows / PowerShell | 在授权 worktree 的 `xutils-go` 运行全量 `go test ./...`、`go vet ./...`，设置 `CGO_ENABLED=0` 后优化 `go build -trimpath -ldflags="-s -w"`；运行 `scripts/smoke.ps1`，含 driftx 合成环境与临时 vars.txt 的 snapshot/check、diff 忽略及版本 `0.8.0` 用例 | 记录命令、退出码与日志；不得用 Git Bash 局部测试替代 PowerShell 全量门禁 |
| Linux / 普通用户 | 在临时 clone（含当前待验收提交）运行全量 `go test ./...`、`go vet ./...`、`CGO_ENABLED=0` 优化 build 与实际 CLI 用例；临时目录实跑 FIFO/socket/符号链接打开前拒绝、读取权限 / 0600 保持、失败保留旧字节 / 清理临时文件与原子替换 | 必须普通用户，root 无法证明拒绝读取的权限用例；不触碰真实系统目录或真实秘密 |
| macOS / arm64 | 目标交叉编译可记录，运行验证尚未完成 | **macOS 未验**；交叉编译成功不代表运行通过 |

Windows / Linux 的实际通过结论须以全量运行日志确认；未附运行证据时不得写成已通过，不能从设计或“本地交付”字样推断。

### 8.2 历史0.6可恢复专项验收

`internal/driftx/cli/binary_acceptance*_test.go` 补充进程级验收；普通全量测试独立构建待测程序，专项通过 `DRIFTX_ACCEPT_BINARY` 显式指定本次 `dist/driftx.exe`（Windows）或 `dist/driftx`（Linux）的绝对路径，再执行 `go test -count=1 -v ./internal/driftx/...`。该环境键仅由测试读取，不是产品选项。验收日志逐进程记录产物路径、参数、工作目录、期望与实际退出码，单个命令上限 5 秒；完整模块 test/vet 仍是独立必需门禁。

所有产品子进程使用清空后的合成环境；假工具验证显式探测与冻结 argv。11 条帮助示例逐条执行，使用临时同名文件及匹配 scope 的前置快照。专项同时覆盖语法与原始字节/去重前行数上限、错误优先级、双轨与静默、schema/scope、Linux 普通用户的特殊文件拒绝和权限。可注入探针的既有测试负责证明唯一采集、精确查询顺序、失败零采集，以及 Sync/原子替换故障时旧字节与临时文件清理；进程测试验证实际产物行为，两者联合取证。

2026-11-23 批次与证据索引见专项记录。本节只增加可恢复验收方法，当时维持 0.6.0，不修改历史标签或 v1 schema；通过状态以该记录绑定的实际 SHA 和日志为准。

## 9. 实现与测试要点

- 分层对齐 urlx：`cli` 装配 pflag / 颜色 / 调度；`core` 产出 `SnapshotReport` / `DiffReport` / `CheckReport`；`output` 只渲染。采集通过可注入 `Probe`（LookupEnv / LookPath / VersionOf / Now / Hostname / GOOS / 分隔符）；v0.6 只向现有 `CaptureConfig` 注入 `ExtraVars`，不枚举/修改环境，不按基线名字扩大查询。
- PATH 拆分与路径规范化、`--scope` 解析、tools-file / vars-file 字节解析与有序去并为纯函数并单测；`LookupEnv`、`LookPath`、读清单、版本 spawn、写文件、时钟为 I/O。`--scope` 关闭 `tools` 或未 `--probe-version` 时测试探针不得被 spawn；关闭 env 不查询冻结或额外变量，仍校验显式 vars-file。`check` 在坏基线或任一清单失败时不得调用 `CaptureEx`。
- Unix 上 FIFO、指向 FIFO 的符号链接与临时目录里的套接字，在 `diff` 两侧、`--tools-file`、`--vars-file`、snapshot 目标和 `check` 基线上须在打开前返回 `not_a_file`（退出码 3）；FIFO 仍是 FIFO，且没有残留临时文件。diff 自身不打开 vars-file，即使它是 FIFO/socket。字符设备用可注入的文件元数据验证，不打开、不扫描、不清理真实 `/dev`。用例放在 `t.TempDir()`，并加超时，避免回归时卡死。
- 写快照是 I/O。覆盖测试须先放入旧字节：临时目录中正常覆盖后内容为新文档且无 `.driftx-*.tmp`；`Sync` 失败与替换失败（目标为目录）时旧字节或目录保留，临时文件不残留。相对文件链接与链接链只更新最终普通文件，链接文本不变；`s -> real/sub` 且 `link -> s/../t.json` 时新内容落在 `real/t.json`，字面 `./t.json` 不得被创建或覆盖。失败后链接与旧目标原字节都不变。断链不创建目标、不把链接换成普通文件。指向目录的链接保持 `not_a_file`，目录与链接都保留。Unix 上 `0600` 覆盖后仍为 `0600`，且替换前临时文件权限不宽于 `0600`；新文件与同目录按 `0644` 创建（受 umask）的权限一致。Windows 上可构造的文件链接须实跑。禁止把写盘当纯函数，禁止用真实秘密当夹具。
- 命令级：进程内 `cli.RunWith` 注入完整合成 Probe，不把真实 PATH / 环境写成快照。需要真实子进程的版本夹具清空继承环境，只留启动所需白名单和合成变量。版本探测用 testdata 夹具覆盖成功首行 / stderr 首行 / 非零 / 超时。`--tools-file` 覆盖注释/空行/去重/缺文件/目录。
- vars-file 解析单测：严格 UTF-8、开头单 BOM / 内部或重复 BOM 拒绝、LF / CRLF / CR、trim、空行 / 整行注释、纯 ASCII 名称、赋值 / 值 / 行内注释 / NUL / 非 ASCII 拒绝、PATH 全部大小写变体拒绝。原始 1,048,576 字节（含 BOM）与 4096 有效行的恰好上限 / 超一边界；重复冻结名或额外名仍计入去重前行数，空行 / 注释不计数。
- vars-file 路径与 CLI 单测：未给 vs Changed 显式空（含 `--vars-file=`）、仅空白 / `-`、缺值 2、后值覆盖且不读取前文件、缺失 4、权限 5、目录 / 非普通文件打开前 `not_a_file` / 3、其他读失败沿 mapFSError 为 `invalid_snapshot` / 3。关闭 env 与 dry-run 仍读校验；diff 对空、缺失、坏内容、FIFO/socket 清单完全忽略且零清单读取。
- 采集单测：冻结 16 项优先，额外首次顺序，Ordinal 精确去重；冻结重复名不重查，大小写不同的名保留独立键；Windows LookupEnv 不区分大小写但键身份精确，Unix 查询区分大小写。合成 Probe 记录查询，断言仅冻结与显式 ExtraVars，无环境枚举、无修改；未设置 false/null 与空值 true/""、原值保留；关闭 env 返回 `[]`。
- `check` 覆盖相同与差异、scope、PATH 重排与平台大小写、环境缺失与空值、额外工具/变量、版本关闭 / 失败 / 超时。记录调度顺序：参数 → 完整基线 → tools-file → vars-file → 唯一一次 CaptureEx → 现有 diff；坏基线阻止两份清单读取，坏工具表阻止变量表读取，坏变量表零采集 / 零探测；scope 关闭不减弱基线校验。基线额外名不扩大 LookupEnv，历史工具路径不执行，基线字节不变，无 current 或第二份快照文件。
- diff / check 复用现有有序并集，冻结优先、额外左再右、精确身份；默认人类轨只列变量名字与变化，默认 v1 比较的 JSON / verbose 保留原值。状态模式见 §4.6。无新选项时对照 v0.5 合成 golden，stdout/stderr/磁盘字节均不变（除 version）；默认 v1 不新增 metadata 或磁盘 scope。
- `--help` 示例均有对应测试（临时目录 + 合成探针；示例 6 与 9 写 `extra.txt`；新增 10、11 预先写 `vars.txt`，11 的基线由 10 创建，覆盖相同 / 合成差异）。逗号分隔与重复 `--scope` 用单测覆盖；所有夹具禁止真实秘密。
- 跨平台显式用例：Windows `/` `\` PATH 条目视为相同；Unix 冒号拆分；CRLF JSON 与 tools-file 可读，vars-file 三种换行；空值 vs 未设置，Windows 查询大小写语义 vs 精确键身份。
- 门禁按 §8.1：Windows PowerShell 全量 test/vet/优化 build/smoke；Linux 普通用户临时 clone 全量运行及 FIFO/socket/权限/原子替换；macOS 未验，不将交叉编译当作实跑。
- 交叉点（最小）：见 §7.2。

## 10. v0.4 范围冻结

v0.4 只交付 `--tools-file` 追加工具名并入 LookPath（及可选 `--probe-version`）。该历史范围已发布，不在 v0.5 / v0.6 重开。

## 11. v0.5 范围冻结（历史，已完成）

v0.5 已完成 snapshot / diff / check；该版新增 `check`：基线快照直接对照当时冻结采集范围及显式工具表，并同包收口验收对真实环境与真实系统目录的依赖。不做 apply/plan，不升级 `driftx.snapshot.v1`，不从空数组推断 scope，不执行基线中的路径。不改冻结 PATH/env 键表，不覆盖 `driftx-v0.4.4`。v0.5 当时不交付 `--vars-file`；该历史范围保留，不以 v0.6 新能力倒改其完成条件。

## 12. v0.6 范围冻结（历史）

v0.6当时只新增 `snapshot` / `check --vars-file` 的完整用户任务包：严格有界的显式变量名清单、追加采集、现有差异比较、示例 10/11、合成测试与跨平台门禁。`diff` 接受但不读清单；冻结 16 项在前、额外首次顺序、Ordinal 精确身份；仅通过 CaptureConfig.ExtraVars 与 Probe.LookupEnv 查询，不枚举/修改环境。

check 固定参数 → 完整基线 → tools-file → vars-file → 唯一一次 CaptureEx → 现有 diff；不按基线名字扩大采集，不执行基线工具路径，不写文件。无新选项时结果字节不变（除 version），保留 v1 schema、不新增 metadata / 磁盘 scope。快照 / JSON / verbose 可能含敏感原值，用户只列必要变量，默认人类 diff 名字与变化不变。门禁与未验平台按 §8.1 记录；本地交付不等同远端 Release，不覆盖历史标签。

## 13. 0.7 安全实现依据与实证

微软[文件安全](https://learn.microsoft.com/en-us/windows/win32/fileio/file-security-and-access-rights)说明默认新文件继承父目录DACL，[新对象安全描述符](https://learn.microsoft.com/en-us/windows/win32/secauthz/security-descriptors-for-new-objects)说明SE_DACL_PROTECTED阻止继承。本实现通过CreateFile的SecurityAttributes在创建时绑定目标DACL，避免数据落盘前存在宽松窗口。沿用MoveFileEx原子替换，不引入ReplaceFile的部分失败契约。

Go[os/exec](https://pkg.go.dev/os/exec)说明非文件Writer的Wait会等待复制管道；因此本版持有并排空管道，独立deadline负责关闭读端并终止拥有的组/Job，不把直接进程退出当成探测结束。Unix非阻塞打开后验证句柄类型，普通文件链接、UTF-8与原子替换契约保持。

Windows原始DACL扩大、双平台600ms探测拖到5秒、Linux四种FIFO交换阻塞的先红日志保存在20261124-driftx-ux。测试仅合成值、独占文件与进程；真实取消同时保留无关哨兵。最终完成状态以父独立验收及本批记录为准，不以本设计预称通过。
