# 开发检查与候选构建

[日常 CI](../../.github/workflows/ci.yml) 只读仓库内容。推送标签不会启动该工作流。候选验收与正式发布分开进行，发布前请查[分发说明](distribution.md)。成品不依赖 mise 或本仓库的开发工具链。Scoop 添加 bucket 和 Git 查询需要 Git。

## 选择运行方式

| 触发方式 | 范围 | 通过后能确认什么 |
|---|---|---|
| 分支推送、PR，差异未涉及产品或公共构建输入 | `contract` | 脚本契约、源码版本和交付保护测试通过 |
| 分支推送、PR，命中产品或共享输入 | `affected` | 上述检查通过，且选中的工具在 Linux x64 上通过常规测试 |
| 手动选择 `contract`，也是默认项 | `contract` | 只执行契约检查 |
| 手动选择 `candidate` | `candidate` | 双平台构建、包验证、独立消费及最终门禁通过后，才可采用本次候选 |

分支推送只比较本次变更，按运行 ID 分开执行。紧接着推送文档时，前一次源码检查仍会继续。同一 PR 的新版合并结果覆盖完整差异，可以取消旧检查。手动任务按分支和检查类型单独排队，不会取消正在运行的任务。GitHub 默认只在同组保留一个待运行任务，重复提交时只保留最新的等待项。

### 哪些改动会触发测试

[ci.py](../../scripts/ci.py) 的 `route` 读取事件和检出的 Git 快照。分支推送比较推送前后的提交，PR 比较目标分支基线和平台检出的合并结果。首次推送新分支用它与默认分支的共同祖先。改名同时考虑原路径和新路径。无法取回旧对象或确定共同祖先时，保守选择三栈。事件 SHA 和检出提交不符、基线格式非法时直接报错。

- .NET 的 `src` 和 `tests` 按项目名匹配，测试辅助项目随产品选择。共享组件、SDK 和全局配置展开到整个解决方案。
- Go 的 `cmd` 和 `internal` 按工具名匹配。Sizex 仍使用 `cli`、`core`、`output`。每次选择都包含 `cliio` 的测试，修改该共享目录或模块清单则测全模块。
- C++ 的 `apps` 和 `tests` 按工具匹配。构建默认预设的测试依赖后，按产品名筛选 CTest，空选择按失败处理。共享库、CMake 配置和依赖清单触发整栈。
- 公共夹具生成器和公共 smoke 脚本触发三栈常规测试，单品 smoke 片段触发对应产品测试。专项 smoke 仍须单独执行。

`contract` 作业先跑 [ci-contract 回归集合](../development/testing.md)并复核原件，再检查便携包、开发入口、渠道材料和兼容清单。日常[版本检查](version-index.md)只认证源码一致性。`required` 始终核对四个前置作业，漏项、多项、取消、失败或不应跳过的作业被跳过都会阻断。

| 范围 | contract | build | packages | consumer |
|---|---|---|---|---|
| contract | 成功 | 跳过 | 跳过 | 跳过 |
| affected | 成功 | 成功 | 跳过 | 跳过 |
| candidate | 成功 | 成功 | 成功 | 成功 |

仅最后一行对应 `fullCertification=true`。完整候选执行 Go test/vet 及普通 Release CTest，另有 [Go race 与漏洞检查](../development/go-quality.md)和 [Linux ASan+UBSan](../development/cpp-quality.md) 仍按本地要求执行。

## 获取手动候选

1. 在 Actions 选择“开发检查与候选构建”，指定待验收分支，选择 `certification=candidate`。确认所选提交有本轮所需的完整历史。
2. 两个平台各构建 30 个工具和 3 份历史升级夹具。`packages` 检查 66 个包的路径、来源、许可和摘要，再篡改一个副本，确认校验失败且没有生成可用索引。复验原包时必须得到相同的索引。只有通过全部检查的复验目录才能生成便携包。
3. 等待两个 `consumer` 和最终 `required` 都成功。消费作业只下载当次工件，逐件对照便携包及分发原件，运行本平台全部命令、安装、升级和回退检查。工件在消费前已经上传，下载按钮出现本身不能证明通过。
4. 保存运行编号、源码 SHA 和独立核对的校验和文件摘要。下载同轮 `portable-release` 并解开外层工件包，目录应只有 `xutils-portable-win-x64.zip`、`xutils-portable-linux-x64.zip` 和 `SHA256SUMS`。它们是内部候选。用[本地预览入口](../development/mise.md)生成待审查的公开附件、软件源和 `review.json`。

发行只需下载 `portable-release`。以下工件用于排查与复核，均保留 1 天。需要正式签名时，须在候选过期前完成审批和下载。

- `native-win-x64`、`native-linux-x64` 各保存 33 个 ZIP。`distribution-index` 保存汇总索引、摘要、许可和消费脚本。旧工作流重复上传的完整 `distribution-candidate` 已取消。
- 两个消费作业分别在干净目录下载三个工件。将索引解压到 `bundle`，两份原生工件分别解压到 `native` 下的同名目录。`check-portable.py` 通过 `--native-root` 读取这两个目录，只还原索引中列出的 ZIP，按包核对摘要。核实 66 个包和便携包后才运行本机程序。
- `ci-contract-evidence`、`build-evidence-<平台>`、`package-tamper-evidence`、`consumer-evidence-<平台>` 保存各阶段证据。

## 构建输入、证据与缓存

普通命令和首次启动测量均在 Popen 前打开独立 `.stdout.capture` / `.stderr.capture`，wait 使用原 5400 秒上限，文件捕获不依赖后代关闭管道。根进程退出后按各文件当时长度封存只创建一次的 `.stdout` / `.stderr`；后代延后写入只能改 capture，不能改变已记录字节及 hash。进程非零、超时、启动异常和日志 I/O 异常均阻断；超时即使调用者期望 124 也失败，并另存实际根进程退出码、有界进程树清理结果。Windows taskkill 和根进程 wait、Linux 进程组终止等待均有界，不提高 5400 秒或 workflow 180 分钟预算。

每条命令保存 argv/cwd 的 `commandSha256`、可得的源码 SHA、实际退出码、双流 hash、状态和错误，先写不可变 `NNN.command.json`，再原子替换 `commands.json` 汇总。首次启动额外保存同一条 `.startup.json`；计时仍只包 Popen 前至 wait 返回，CPU/API/封存不进入原测量窗。日志写入失败尽力保全 capture/单条记录及独立 evidence-errors，原进程非零或超时优先报告，成功进程遇日志异常也失败。完全不可写的磁盘无法承诺新文件；已有原件保留，禁止假报证据完整。复验使用全新 Build 输出目录，已有命令号和 CTest 原件拒绝覆盖。

CTest 全量 verbose 运行，finally 等价的归档路径保全 `Testing/Temporary`（含中断时的 `.tmp`），记录命令 hash、实际退出与 case 旁路 start/reenter/end。`ci_trace.hpp` 仅在 `XUTILS_CI_TEST_TRACE=1` 写 stderr 并 flush，不筛选用例、不修改断言。

### 精确依赖缓存

构建作业只缓存依赖。先准备本平台编译器，再由 `ci.py cache-plan` 采集实际 C/C++ 编译器字节与版本输出 hash、MSVC toolset/Windows SDK、平台/x64、锁定 .NET SDK/runtime、Release 配置、triplet 集合、builtin-baseline、当前及固定历史 manifest、NuGet 项目/策略/源配置和历史 Whichx 项目 hash，生成两类独立精确键。

NuGet 仅保存 `.ci-cache/nuget`；vcpkg 仅保存 `.ci-cache/vcpkg-binary`，并设置 `clear;files,<本轮目录>,readwrite`，由 vcpkg 自身 ABI 再校验。Windows key 明确包含 static/dynamic 两种 triplet，归档按 ABI 分离。无 restore 前缀、跨平台恢复、cache-hit 条件或缓存产品包；安装树、编译目录、已打包 ZIP 和来源证明都不缓存。每次照常恢复依赖、保持 NuGet true/all/low 审计、核对 vcpkg 固定 Git 基线，再从当前源码构建。来源/依赖/许可/包 hash/独立消费硬门禁不变。

本地回归验证相同输入键相同、每类隔离输入变化导致 miss、空缓存仍走同一构建调用；这不等于已验证 Actions 服务热命中、恢复字节或耗时。缓存缺失只导致正常恢复，不使产品检查跳过；损坏缓存/依赖恢复错误仍硬失败，先查原件再定点修复，不以旧产品包替代当前来源。

## 冻结输入和来源

Windows 候选和历史夹具发布 NativeAOT 程序时禁用原生调试符号，避免 PE 记录 PDB 的本机路径。MSVC 和 vcpkg 的临时目录指向`RUNNER_TEMP` 下的独立目录，避免静态库记录用户目录。Windows vcpkg 缓存已换新键，Linux 与 NuGet 的缓存策略保持不变。正式发行仍须对全部二进制和重链材料进行路径检查。

- .NET SDK 10.0.115 / runtime 10.0.15、Go 1.27.5；C++ 使用项目 builtin-baseline 指定的官方 vcpkg Git 提交。runner 自带 VS/CMake/Ninja/系统编译器版本逐命令记录，实际版本与 ImageVersion 随来源记录。
- SDK 选择器在构建私有目录生成，所有 dotnet 命令在该目录调用并使用绝对项目路径；global.json 禁止滚动到 runner 预装的新 SDK，其 hash 作为构建输入记录，不在源码 checkout 写未跟踪选择器。Python 标准流显式 UTF-8，避免 Windows 默认代码页破坏中文日志。
- 当前包 sourceCommit 固定 checkout 的实际完整 SHA；tag 是产品身份名，tagCommit 单独解析，不等同 build SHA。普通候选包不宣称已正式发布。历史夹具通过固定 Git 提交恢复源码重建，不推送历史标签，不复制新程序伪造旧版本。
- 许可来自实际恢复 NuGet、Go module、vcpkg 安装树；ELF / PE 依赖从当前文件读取。Windows Watchfile 另用动态 OpenSSL 构建并携带实际 DLL；其他 C++ 工具的 vcpkg 库静态链接，系统 C++ 运行库按实际导入另列。Encx 随当前对象、静态库、libiconv 原源码及实际端口补丁、应用源码和重链接入口，并实际重链验证。
- 原始命令双流与退出码保存在构建证据 artifact，内部候选只附命令/日志 hash、run URL、实际工具链与依赖身份。包不含开发机历史路径输入。二进制和重链对象可能包含 runner 工程路径，按实物披露。
- NativeAOT 首次 `--version` 保留同一次原始测量：stdout/stderr 文件句柄先打开，Popen 创建前起计、wait 返回立即停止，随后才读双流、解码及记录 hash；不含管道读取线程建立/排空开销，不清操作系统页缓存。依据[规范](../conventions.md) 第 9.3 节，共享 runner 显式使用报告/告警模式，本机或固定环境默认仍严格按 100ms 拒绝。

Windows Encx 重链优先复用构建阶段已取得的 libiconv 归档，仍核对端口声明和固定 SHA512。坏缓存直接报错，仅缺缓存时才从 GNU 官方来源取回。内部包按许可保留精确配方、补丁、源码及重链对象。公开材料的筛选与复核见[分发说明](distribution.md)。

### 显式性能模式与环境边界

`python scripts/ci.py build --output <私有目录>` 默认 `--performance-mode strict`，即使进程中存在 CI 环境变量也不会自动放宽。唯一共享 runner 构建命令显式传 `--performance-mode hosted-report`；脚本要求 `GITHUB_ACTIONS=true`、`RUNNER_ENVIRONMENT=github-hosted`、Windows/Linux X64、有效 runner 名称/run ID 和 `GITHUB_STEP_SUMMARY`，不接受本机或 self-hosted 误用。模式与实际 runner 名称、OS/架构、镜像版本、run/job 身份写入性能记录；环境字段仅作声明和审计，不是独立的身份认证协议。[GitHub 默认变量](https://docs.github.com/en/actions/reference/workflows-and-actions/variables)定义该 runner 环境标识。

每个 NativeAOT 首次版本测量记录 `performanceStatus=passed`（小于100ms）或 `exceeded`（达到100ms）、模式、100ms参考阈值和原总时间。`evidence/performance.json` 汇总同次分段/诊断与原始双流位置/hash，`NNN.startup.json` / `commands.json` 和包内 `dependencies.json` 也标记性能状态。hosted-report 的 exceeded 必须输出真实 `::warning` 并写 job summary，passed 写摘要但不发超标告警；告警/摘要正文只用源码已知工具名、固定平台/枚举与数值，外部 runner 名称不拼入正文。不能关闭或吞掉超标告警。标准工作流始终上传 evidence，因此成功与失败都保留原字节。

性能对象只有一套 format=1 schema：`performanceMode`、`performanceStatus`、`totalWallSeconds`、`thresholdMilliseconds=100`、`versionStartupMilliseconds`、`measurementScope=same-first-version-process`、`certificationScope`（`github-hosted-observation` / `strict-budget-check`）、`fixedEnvironmentCertified=false`、`tool`、`platform`、`runner`。同一对象在 `performance.json.measurements[].performance`、对应命令与独立启动 JSON 的 `.performance`、包内 `dependencies.json.startupPerformance` 逐项相同。汇总条目外层另存 `sourceCommit`、`startupTiming`、`startupEvidence` 和原 stdout/stderr 相对路径/hash，不创建另一套性能判定。兼容旧消费者的 `dependencies.versionStartupMilliseconds` 同样取自该次原总时间。

共享 runner 的启动超标这一项不再阻断，但诊断错误、进程非零、AOT体积/IL警告、功能、依赖/许可、来源、篡改、独立消费等检查继续硬失败。本机/固定环境 strict 模式不变；不预热、不用平均/中位数或后续采样覆盖首次。共享环境的数据不能替代固定环境性能认证。

### 同次首次进程的诊断

主干首次启动超预算时保留原始失败，不以随后运行、预热或中位数替代第一次结果。`commands.json` 的该条命令另附 `startupTiming`，并以同目录 `<命令号>.startup.json` 保存独立诊断及双流 hash。总 `seconds` 仍由 Popen 前至 wait 返回后两次单调时钟之差决定；只在 Popen 返回处增加一个时钟读数，用来分解 Popen 与 wait，两段之和必须等于原总时间。日志句柄先开，父进程 CPU 采样在计时窗前后，CPU 差的范围略宽于墙钟窗，不将 CPU 时间替代总墙钟或用于放行。

Windows 在 wait 完成、总计时停止后，利用仍存活的 CPython `Popen` 对象持有的原 `_handle` 只读调用 `GetProcessTimes`，不按 PID 重开句柄；采集时原对象仍由本次 run 持有。创建/退出 FILETIME 以十进制字符串保全 100ns 单位整数，另记录进程寿命及聚合内核/用户 CPU 秒数；100ns 是表示单位，不承诺该精度。该字段仅 Windows 存在，Linux 只记录同次进程可得的单调时钟与父 CPU，不伪造 Windows 数据。`ctypes` 也仅在 Windows 采集函数内导入，不新增依赖。

诊断异常显式写入 errors，不能当支持缺失仍通过。命令本身非零或等待失败保留原错误优先级；strict 模式 NativeAOT 总时间达到 100ms 仍优先报原预算失败，hosted-report 也须诊断完整后才允许继续。成功命令若诊断失败仍阻断打包。原双流与诊断先写证据，再执行预算/诊断完整性判定，超预算可从既有 `build-evidence-<平台>` artifact 读取全部字段。进程寿命、CPU 与创建分段只能缩小原因范围，不能单凭低 CPU 或后续 help 较快归因于系统扫描；本次不增加暖机、重复采样、产品初始化改动或关闭扫描措施。

## 历史边界

- F10 批次保留当时的远端失败、账单阻断、Ownx 夹具调查与 Watchfile 历史问题。2026 年 12 月 3 日按批准范围改用双平台本地完整验收结案，历史远端结果保持原样。相关调查继续停止。
- 此前的 CI 与交付批次记录当时的套件和标签流程。旧版标签自动发布、草稿接续、故意失败分支和手动故障开关都已退出日常 CI。当前仍在每次完整候选内验证真实坏包拒绝与干净输入复验。
- 历史单品 TSV 供版本差异核对和本地离线兼容。清单能通过格式检查不代表旧发行附件仍可下载。`release-gate.py` 仍随内部完整包保留，相关测试检验历史标签的类型、来源和摘要。日常 CI 无发布写权限。
