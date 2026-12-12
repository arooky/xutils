# 双平台构建与发行

完整候选与正式发布流程从 GitHub 提交源码恢复依赖，在 Windows Server 2025 x64 与 Ubuntu 24.04 x64 原生完成既有 F10 三栈测试、Release / NativeAOT、30 工具身份探测和分发打包。每个平台构建 30 当前包及 Whichx 0.6.5、Retryx 0.3.1、Proctree 0.5.2 的历史源码重建夹具；汇总为 60 当前包与 6 夹具后，由全新消费作业只下载分发 artifact，隔离运行校验、安装、升级回退和故障测试。日常触发使用下面的轻量契约范围，不能据其成功宣称完整候选通过。

## 平台单品发行

已验收的 ZIP 可以按工具、平台单独发行。Windows 和 Linux 使用独立清单 [win-x64.tsv](../../scripts/win-x64.tsv) 和 [linux-x64.tsv](../../scripts/linux-x64.tsv)。每行依次为工具名、产品版本、ZIP 的 SHA-256 和来源标签，使用 TAB 分隔，LF 换行。标签可以是旧的单品版本标签或平台日期批次（同日追加 `.1` 等）。一个工具可以单独更新其中一个平台，其他行保持不动。清单记录安装版本，仓库源码版本可能更新。

先完成对应产品与平台的正常验收，再在工作树内用 `package-index.py` 核对可信分发目录。更新清单时加 `--write`，只更新某个工具时再加 `--tool whichx`。新标签必须尚未使用，发布命令只选取清单中指向该标签的行。平台批次不改写产品附注标签，也不会触发旧的全量源码构建。同步新清单前确认实物可用，上传前通过本地安装测试和主干 CI。以下绝对路径和新标签仅作示例。

```powershell
python -B 'C:\src\xutils\scripts\package-index.py' --platform win-x64 --bundle 'D:\Delivery\bundle' --tag win-x64-20261213 --tool whichx --write
```

在合入、推送且主干 CI 通过后，从干净主干运行以下命令。默认只做离线预检，确认要发行时再加 `--stage`。Linux 只需改用对应的 `linux-x64-` 平台标签。

```powershell
python -B 'C:\src\xutils\scripts\publish-packages.py' --bundle 'D:\Delivery\bundle' --tag win-x64-20261213
```

本地逐包核对版本、内容、许可与来源材料，准备 GitHub 草稿并上传独立 ZIP、该平台脚本、完整平台清单和 `SHA256SUMS`。上传中断可对同一提交重新执行，已传正确文件会保留，拒绝覆盖异物。上传后比对全部附件摘要，再推送绑定草稿编号和清单哈希的单个平台附注标签。[平台发行工作流](../../.github/workflows/packages.yml) 核对主干 CI、标签目标、清单、草稿身份和每个资产的 GitHub SHA-256，再将该草稿发布。无需 Actions artifact 中转，不执行草稿中的程序。发布完成后核对 Release 和实际下载。已推标签不要重复创建，云端临时故障使用原运行的重新执行功能。原有便携套件和单品源码标签流程保持兼容。

## 日常检查和发行

日常推送（包括 master）、PR 和默认手动运行检查脚本契约及便携包正负例。显式选择 `candidate` 才进行双平台全量候选构建。源码发行推送**一个**普通附注标签即执行完整构建、验收和发行。已有双平台验收件时，按下方草稿流程交付。无需先手动运行相同候选、推送所有本地标签或为整套软件触发 30 次流水线。

| 触发方式 | 成功后的产物 |
|---|---|
| 普通推送、PR、手动 contract | 脚本和源码版本检查结果，不声称通过产品全测 |
| 手动 candidate | 本提交的双平台分发材料和 `portable-release`，供下载试用 |
| `<tool>-v<三段版本>` 附注标签 | 选中工具的两个独立 ZIP，工具的源码版本与标签须匹配 |
| `xutils-v<三段版本>` 普通附注标签 | 一份套件 Release，两个平台各一个便携 ZIP，加 `SHA256SUMS` |

套件编号与单品版本分开。约定用年、月、日三个整数，月日不补零。选择未使用的编号和已核对的主干提交。单次推送一个标签，禁用自动跟随其余标签。套件不改写单品的版本或发布历史。每份当前包的构建来源必须与本次提交一致，且有本次套件标签记录。发布前须核对已上传的两个 ZIP 和完整候选包，并在两个原生环境从下载件独立运行版本和帮助。构建、聚合、下载验收和发布用同一轮实物。任一必需检查失败则停止发布。成功后在 [Releases](https://github.com/arooky/xutils/releases) 核对三个附件。

已有可信完整分发目录时，也可离线执行 `portable-release.py` 的 `--bundle` 和 `--output`，输出目录须为新目录。用 `check-portable.py` 的 `--bundle`、`--portable` 和 `--smoke` 分平台验证。离线验收不冒充 Actions 通过。

Windows 的 proctree 子进程同时排空输出和错误流，30 秒后强制回收并报告进程及已读取字节数。两平台该测试组限时 180 秒，云端 CTest 未指定独立时限的组默认 300 秒。整套 90 分钟的兜底时限保留。

在源码路线中，Linux 构建与消费仍使用 Ubuntu 24.04。预先验收的 2026.12.12 便携套件在 Ubuntu 26.04 构建，单独的草稿发布作业以 Ubuntu 26.04 检验。二者的系统兼容范围按各自包内依赖判断。

## 已有双平台验收件时直接发行

`publish-portable.py` 接收 `--bundle`（可信完整离线目录）、`--portable`（只含两份 ZIP 和 SHA256SUMS 的验收目录）和 `--tag`（未使用的套件标签）。两个目录都用绝对路径。默认只在本地预检。请确认两个平台均已通过 `check-portable.py --smoke`，产品来源、版本与主干一致。增加 `--publish` 后，入口核对本机主干、远端提交和对应 CI，创建私有仓库内的草稿并比对三个附件的服务端 SHA-256。上传中断保留草稿，先查明原因，勿移动已有标签。

入口写入一行附注 `Xutils-Portable: <草稿编号> <SHA256SUMS 的 SHA-256>`，只推送这一个标签。CI 的 `portable` 路线继续执行契约测试，明确声明未在云端重编译。通过后由唯一有写权限的发布作业下载该草稿，逐件核对清单、源码版本、程序和许可，在隔离目录运行 Linux 程序。运行程序的步骤不传发布令牌。提交、远端附注标签、草稿与资产摘要复核一致后，才将同一草稿转正。单品和普通套件标签仍走原有的完整源码流水线。

如果原标签已推送、草稿未发布且发行器需要修复，可从主干手动运行工作流，保持默认 contract 和 none，填写 `resume_tag` 为原套件标签。只接受有唯一草稿编号和校验和摘要的附注标签，原提交须已在主干历史中，三栈产品源码、许可和 SDK 选择文件不变。按原提交核对草稿、标签和下载件。禁止用该入口恢复普通源码发行、移动标签或覆盖已发布版本。

日常检查和既验套件只向日志及作业摘要写入检查状态和报告摘要，不占用 Actions 制品存储。源码全构建仍需 Actions 制品存储来跨作业传送实物。存储耗尽时先处理额度或选择已通过本地双平台验收的成品，不把未通过的构建当作可用产物。已发布的附件与临时制品分开管理。

## 20261202 本地恢复与认证层次（历史记录）

本节记录 F10 本地恢复时点，当时未授权项目 Actions 查询、触发或 push；后续远端操作的实际授权及结果以原批次记录为准。原任务 `20261129-f10-ci-watchfile-fixture` 保持旧协议、`validating` 和冻结的 `watchfile-fixture` / `remote-ci`；旧失败、账单阻断回执与云端运行记录保留，不因本地通过进入 ready。以下配置不预写远端验收成功。

- 分支 push、PR、默认手动 `certification=contract`：通过统一 `regression.py` 的 `ci-contract` 集合运行当前30工具源码版本一致性、真实版本负例、脚本清单、F10 执行器/路由/缓存/发布阻断、安装安全事务、runner、C++ 驱动与 Go 解析器契约。既有 repository/go/cpp 集合保留原责任；本集合不执行全 Go 模块或全 C++ 产品构建。
- master push、显式手动 `certification=candidate`、手动 build/package 负控制、保留的两个负控制分支：执行原双平台构建→66 包来源/实物篡改负例→双平台独立消费→required。候选不创建正式 Release。
- 产品 tag：强制完整路由，不接受轻量退回；只有 push 事件、合法附注 tag、版本/源码 SHA 一致并通过完整 required 后才进入唯一 release 写入口。

`required` 名称保持稳定，`ci.py gate` 根据 scope 精确检查四个作业。contract 要求 contract=success、其余三项=skipped，并明确写 `fullCertification=false`；candidate/release 要求四项全部 success，缺项、未知项、skipped、cancelled、failed 都拒绝。contract 失败或没有合法 scope 也失败。轻量成功不构成产品认证凭据，分支保护如何绑定 PR merge SHA 与 push head SHA 留任务 4 实际核验。

日常版本门禁复用 `version-index.py --scope source` 和既有真实 Git 负例，不要求尚未发布的候选已有产品 tag；默认 full 索引及正式发布的附注标签/master/交付表校验保持。source 使用 Inspect 同一模型在标签检查前的 `sourceIssues`，报告明确只认证源码一致性，不可生成完整交付表。checkout 只从已 fetch 的真实 origin/master 补本地 master 引用，不创建 tag 或远端引用。备用声明漂移在 source/full 两范围都必须失败。[完整版本索引说明](version-index.md)记录范围与负例。

并发键由真实 head 仓库、规范化 `refs/heads/<分支>` 和 scope 组成：同仓库 push/PR/默认手动契约共组，fork PR 按 fork 仓库隔离；同分支显式 candidate 与完整 master push 共完整组，轻量事件无法取消完整组；每个 tag 单独 release 组且不取消。未加入 event_name。到达顺序仍可能使 push/PR 互相取消；concurrency 只限制活动执行，不是已完成运行的去重账本，也不证明两种提交的检查绑定正确。[GitHub 并发语义](https://docs.github.com/en/actions/how-tos/write-workflows/choose-when-workflows-run/control-workflow-concurrency)要求在真实平台观察这些边界，不能用本地字符串比较替代。

完整路由当前沿用原 F10 的 Go test/vet 与普通 Release CTest。后续本地规范增加的 Go race/govulncheck、Linux ASan+UBSan 尚未接入云端；不会把 Go 解析器或 C++ 驱动自检记成原生检测覆盖。本地 Go/C++ 源码改动仍分别按 [Go](../development/go-quality.md) / [C++](../development/cpp-quality.md) 门禁验收。后续如将这些原生检查接入云端，应复用 go/cpp 驱动替换对应旧命令，避免同时再跑另一套全模块/全 C++；增加正式认证范围须先确认，不能在此轮悄悄增减。

### 不可变执行证据

20261203 的 Windows `ownx_tests` 云端失败发生在夹具前置条件：进程句柄等待退出后，第一次 Toolhelp 快照仍包含该 PID。进程退出信号与快照可见性按各自观测判断，不把一次退出等待等同于快照已移除。仅测试夹具对新鲜快照做最多 2000ms 的有界同步，快照 API 错误直接失败、活进程或持续可见不得放行；不重试业务查询，后续退出码 4、`not_found` 和空 result 断言保持。用可控时钟/可见性序列回归覆盖延迟移除、持续可见、零预算和错误传播，并保留真实挂起进程的存活负例。相关测试变化要求两平台普通 Debug/Release 完整 CTest、Linux ASan+UBSan、原正负控制、同次普通 Release 冒烟和预算全部通过后，才重试一次远端候选。

原云端失败证据保留；额外句柄保留的 10 轮未复现该瞬间状态，不能据此声称查明云端具体引用或 PID 重用来源。首次中文过滤实际未选中用例，不能作为重复通过证据；针对性验收改用 ASCII suite/filter，并强制核对实际用例数量，空选择直接失败。[Windows 进程终止说明](https://learn.microsoft.com/en-us/windows/win32/procthread/terminating-a-process)仅用于区分进程退出与对象生命周期，不把它当作本机已经复现 Toolhelp 延迟的证据。此修复不改变 Ownx 产品版本、查询逻辑、输出或退出码契约。

`ci-contract` 生成、校验和上传使用同一个 `.ci-contract/` 目录。[上传 action 的参数定义](https://github.com/actions/upload-artifact/blob/v4/action.yml)默认排除隐藏文件，因此仅该目录的上传步骤显式设置 `include-hidden-files: true`；上传范围仍限该目录，保留 `if: always()`、找不到文件即失败和 14 天留存。契约回归核对生成/校验/上传路径一致，并在隐藏路径缺少显式包含时拒绝，防止测试通过后因原件未上传而阻断后续构建。

普通命令和首次启动测量均在 Popen 前打开独立 `.stdout.capture` / `.stderr.capture`，wait 使用原 5400 秒上限，文件捕获不依赖后代关闭管道。根进程退出后按各文件当时长度封存只创建一次的 `.stdout` / `.stderr`；后代延后写入只能改 capture，不能改变已记录字节及 hash。进程非零、超时、启动异常和日志 I/O 异常均阻断；超时即使调用者期望 124 也失败，并另存实际根进程退出码、有界进程树清理结果。Windows taskkill 和根进程 wait、Linux 进程组终止等待均有界，不提高 5400 秒或 workflow 180 分钟预算。

每条命令保存 argv/cwd 的 `commandSha256`、可得的源码 SHA、实际退出码、双流 hash、状态和错误，先写不可变 `NNN.command.json`，再原子替换 `commands.json` 汇总。首次启动额外保存同一条 `.startup.json`；计时仍只包 Popen 前至 wait 返回，CPU/API/封存不进入原测量窗。日志写入失败尽力保全 capture/单条记录及独立 evidence-errors，原进程非零或超时优先报告，成功进程遇日志异常也失败。完全不可写的磁盘无法承诺新文件；已有原件保留，禁止假报证据完整。复验使用全新 Build 输出目录，已有命令号和 CTest 原件拒绝覆盖。

CTest 全量 verbose 运行，finally 等价的归档路径保全 `Testing/Temporary`（含中断时的 `.tmp`），记录命令 hash、实际退出与 case 旁路 start/reenter/end。`ci_trace.hpp` 仅在 `XUTILS_CI_TEST_TRACE=1` 写 stderr 并 flush，不筛选用例、不修改断言；七入口的原 0ad 内容已移交 Watchfile 0.8.2 任务作为共同验收支撑。历史 d7 的具体挂起 case 不能从后来的复现倒推。

### 精确依赖缓存

新增缓存保持 `actions/cache@v4`，不引入对现有 Actions runtime 的升级；[官方 cache 参数](https://github.com/actions/cache)与 [vcpkg 二进制缓存](https://learn.microsoft.com/en-us/vcpkg/users/binarycaching)作为设计依据。先准备本平台编译器，再由 `ci.py cache-plan` 采集实际 C/C++ 编译器字节与版本输出 hash、MSVC toolset/Windows SDK、平台/x64、锁定 .NET SDK/runtime、Release 配置、triplet 集合、builtin-baseline、当前及固定历史 manifest、NuGet 项目/策略/源配置和历史 Whichx 项目 hash，生成两类独立精确键。

NuGet 仅保存 `.ci-cache/nuget`；vcpkg 仅保存 `.ci-cache/vcpkg-binary`，并设置 `clear;files,<本轮目录>,readwrite`，由 vcpkg 自身 ABI 再校验。Windows key 明确包含 static/dynamic 两种 triplet，归档按 ABI 分离。无 restore 前缀、跨平台恢复、cache-hit 条件或缓存产品包；安装树、编译目录、已打包 ZIP 和来源证明都不缓存。每次照常恢复依赖、保持 NuGet true/all/low 审计、核对 vcpkg 固定 Git 基线，再从当前源码构建。来源/依赖/许可/包 hash/独立消费硬门禁不变。

本地回归验证相同输入键相同、每类隔离输入变化导致 miss、空缓存仍走同一构建调用；这不等于已验证 Actions 服务热命中、恢复字节或耗时。缓存缺失只导致正常恢复，不使产品检查跳过；损坏缓存/依赖恢复错误仍硬失败，先查原件再定点修复，不以旧产品包替代当前来源。

### 任务 4 预算与恢复边界

用户后续明确恢复账户/预算并授权后，最多执行一次最终 candidate 全链，父独审和集成后最多一次 master 全链；失败先下载/分析原始双流与耗时，再给具体修复/重验方案，不自动连续重跑，不为每个局部脚本修改触发完整链。当前账户状态未知。先前 run 46258042657 的两平台构建成功及 smoke 629/629 不补记 packages/consumer；后者因账单/支出限额未完成，原回执保留。

任务 4 应核对候选实际 SHA、PR/push/手动/正式 tag 分组与 required-check 绑定，记录缓存精确键及实际命中/失效、双配置 vcpkg 恢复、全部 build/packages/consumer/坏包负例和同字节下载 hash。先前 Windows 68m30、Linux 17m23 只是历史参考，不能据键设计承诺节省时长。正式发布仍保持原平台、消费和真实坏包阻断；本轮不恢复云端、不产生新产品 tag、不改变 strict/hosted-report 性能政策。

## 冻结输入和来源

- .NET SDK 10.0.115 / runtime 10.0.15、Go 1.27.4；C++ 使用项目 builtin-baseline 指定的官方 vcpkg Git 提交。runner 自带 VS/CMake/Ninja/系统编译器版本逐命令记录，实际版本与 ImageVersion 随来源记录。
- SDK 选择器在构建私有目录生成，所有 dotnet 命令在该目录调用并使用绝对项目路径；global.json 禁止滚动到 runner 预装的新 SDK，其 hash 作为构建输入记录，不在源码 checkout 写未跟踪选择器。Python 标准流显式 UTF-8，避免 Windows 默认代码页破坏中文日志。
- 当前包 sourceCommit 固定 checkout 的实际完整 SHA；tag 是产品身份名，tagCommit 单独解析，不等同 build SHA。普通候选包不宣称已正式发布。历史夹具通过固定 Git 提交恢复源码重建，不推送历史标签，不复制新程序伪造旧版本。
- 许可来自实际恢复 NuGet、Go module、vcpkg 安装树；ELF / PE 依赖从当前文件读取。Windows Watchfile 另用动态 OpenSSL 构建并携带实际 DLL；其他 C++ 工具的 vcpkg 库静态链接，系统 C++ 运行库按实际导入另列。Encx 随当前对象、静态库、libiconv 原源码及实际端口补丁、应用源码和重链接入口，并实际重链验证。
- 原始命令双流与退出码保存在构建证据 artifact，公开包只附命令/日志 hash、run URL、实际工具链与依赖身份。包不含开发机历史路径输入。二进制和重链对象可能包含 runner 工程路径，按实物披露。
- NativeAOT 首次 `--version` 保留同一次原始测量：stdout/stderr 文件句柄先打开，Popen 创建前起计、wait 返回立即停止，随后才读双流、解码及记录 hash；不含管道读取线程建立/排空开销，不清操作系统页缓存。依据用户明确批准和 conventions §9.3，共享 runner 显式使用报告/告警模式，本机或固定环境默认仍严格按 100ms 拒绝。

### 显式性能模式与环境边界

`python scripts/ci.py build --output <私有目录>` 默认 `--performance-mode strict`，即使进程中存在 CI 环境变量也不会自动放宽。唯一共享 runner 构建命令显式传 `--performance-mode hosted-report`；脚本要求 `GITHUB_ACTIONS=true`、`RUNNER_ENVIRONMENT=github-hosted`、Windows/Linux X64、有效 runner 名称/run ID 和 `GITHUB_STEP_SUMMARY`，不接受本机或 self-hosted 误用。模式与实际 runner 名称、OS/架构、镜像版本、run/job 身份写入性能记录；环境字段仅作声明和审计，不是独立的身份认证协议。[GitHub 默认变量](https://docs.github.com/en/actions/reference/workflows-and-actions/variables)定义该 runner 环境标识。

每个 NativeAOT 首次版本测量记录 `performanceStatus=passed`（小于100ms）或 `exceeded`（达到100ms）、模式、100ms参考阈值和原总时间。`evidence/performance.json` 汇总同次分段/诊断与原始双流位置/hash，`NNN.startup.json` / `commands.json` 和包内 `dependencies.json` 也标记性能状态。hosted-report 的 exceeded 必须输出真实 `::warning` 并写 job summary，passed 写摘要但不发超标告警；告警/摘要正文只用源码已知工具名、固定平台/枚举与数值，外部 runner 名称不拼入正文。不能关闭或吞掉超标告警。标准工作流始终上传 evidence，因此成功与失败都保留原字节。

性能对象只有一套 format=1 schema：`performanceMode`、`performanceStatus`、`totalWallSeconds`、`thresholdMilliseconds=100`、`versionStartupMilliseconds`、`measurementScope=same-first-version-process`、`certificationScope`（`github-hosted-observation` / `strict-budget-check`）、`fixedEnvironmentCertified=false`、`tool`、`platform`、`runner`。同一对象在 `performance.json.measurements[].performance`、对应命令与独立启动 JSON 的 `.performance`、包内 `dependencies.json.startupPerformance` 逐项相同。汇总条目外层另存 `sourceCommit`、`startupTiming`、`startupEvidence` 和原 stdout/stderr 相对路径/hash，不创建另一套性能判定。兼容旧消费者的 `dependencies.versionStartupMilliseconds` 同样取自该次原总时间。

共享 runner 的启动超标这一项不再阻断，但诊断错误、进程非零、AOT体积/IL警告、功能、依赖/许可、来源、篡改、独立消费及发布门禁继续硬失败。本机/固定环境 strict 模式不变；不预热、不用平均/中位数或后续采样覆盖首次。此处是用户批准的验收范围调整，不声称解决历史慢启动根因，也不代表完成固定环境性能认证；固定环境认证另行安排，本轮不启动。

### 同次首次进程的诊断

主干首次启动超预算时保留原始失败，不以随后运行、预热或中位数替代第一次结果。`commands.json` 的该条命令另附 `startupTiming`，并以同目录 `<命令号>.startup.json` 保存独立诊断及双流 hash。总 `seconds` 仍由 Popen 前至 wait 返回后两次单调时钟之差决定；只在 Popen 返回处增加一个时钟读数，用来分解 Popen 与 wait，两段之和必须等于原总时间。日志句柄先开，父进程 CPU 采样在计时窗前后，CPU 差的范围略宽于墙钟窗，不将 CPU 时间替代总墙钟或用于放行。

Windows 在 wait 完成、总计时停止后，利用仍存活的 CPython `Popen` 对象持有的原 `_handle` 只读调用 `GetProcessTimes`，不按 PID 重开句柄；采集时原对象仍由本次 run 持有。创建/退出 FILETIME 以十进制字符串保全 100ns 单位整数，另记录进程寿命及聚合内核/用户 CPU 秒数；100ns 是表示单位，不承诺该精度。该字段仅 Windows 存在，Linux 只记录同次进程可得的单调时钟与父 CPU，不伪造 Windows 数据。`ctypes` 也仅在 Windows 采集函数内导入，不新增依赖。

诊断异常显式写入 errors，不能当支持缺失仍通过。命令本身非零或等待失败保留原错误优先级；strict 模式 NativeAOT 总时间达到 100ms 仍优先报原预算失败，hosted-report 也须诊断完整后才允许继续。成功命令若诊断失败仍阻断打包。原双流与诊断先写证据，再执行预算/诊断完整性判定，超预算可从既有 `build-evidence-<平台>` artifact 读取全部字段。进程寿命、CPU 与创建分段只能缩小原因范围，不能单凭低 CPU 或后续 help 较快归因于系统扫描；本次不增加暖机、重复采样、产品初始化改动或关闭扫描措施。

## 路由与发布门禁

日常 PR、普通分支 push 与默认手动 contract 仅记录脚本契约摘要，不产产品包；显式手动 candidate 上传候选 artifact。合法 `<tool>-v<三段版本>` tag 路由仍需源码版本、附注 tag、tag 目标 SHA 严格一致。所有构建、汇总、消费与契约检查成功后，唯一 release job 才可获取 contents:write，按标签类型上传本次已经消费验收的单品或套件。已有 Release 或资产拒绝覆盖，不使用 clobber。

发布前 `release-gate.py` 再校验分发索引与正式双平台包，只读读取远端附注对象并解析最终 commit 必须等于本次 GITHUB_SHA；轻量标签、未知对象、循环、移动后的目标均阻断，失败不会调用创建 Release。[GitHub CLI 说明](https://cli.github.com/manual/gh_release_create)中的 `--verify-tag` 只保证远端标签存在，`--target` 用于缺标签时自动创建的目标，不能代替此项来源复核。检查与后续创建仍不是服务端原子事务；版本标签在发布流程触发后不得移动，不声称消除服务端竞态。历史 F10 不新增真实产品标签。

默认权限 contents:read；并发组按 head 仓库、ref 和认证层次隔离，发布不会取消；各 job 有明确超时，完整构建的临时 artifact 保留 1 天，正式发行附件不受该保留期影响。无缓存是有效路径，缓存不构成来源证据。手动 failure_control=build / package 强制完整路由并提供可观察故意失败路径；负控制无发布副作用，失败必需作业阻断最终门禁和发布。

每次正常 packages 作业还对同轮真实包运行 `tamper-check`：先用独立 aggregate 子进程校验干净输入，在私有副本对一个 ZIP 等长翻转一位，再以真实子进程要求明确 hash 不符退出且无可发布索引；若坏包被接受、错误原因不符或生成索引则整个作业失败。原输入快照必须不变，随后再次 aggregate 干净输入并要求前后索引 hash 相同，再进入正常汇总与独立消费。`package-tamper-evidence` 单独保存源码 SHA、原包/坏包 hash、修改位置、命令退出码和双流指纹，避免为实物负例重复构建三栈。该同轮实物阻断与真实故意 build 失败的 required 阻断分别取证；保留手动 package 故意失败模式，不把未运行的临时分支写为通过。

## 门禁及交接

### F10 本次本地完整收口

用户于 2026-12-03 明确跳过后续云端构建，并要求完成 F10、使用本地构建。原 task 保持旧协议与身份，通过带批准和完整等价证据的 Recover 将 `remote-ci/windows-linux-x64` 一对一替代为 `local-ci-full/windows-linux-x64`；Watchfile 既有门禁保留，历史云端失败不改记通过。使用固定 SDK/Go/vcpkg，在 Windows 和 Linux 原生执行同一 `ci.py build` 完整三栈链，默认 strict 性能、AOT/审计和体积标准保持。每平台当前 30 包及历史 3 夹具，合计 66 包须聚合校验、同轮真实篡改拒绝并干净复验，再在两平台离源码消费同字节分发包，保留升级/回退、依赖失败与污染 PATH 控制。当前本地执行的 provenance 标记 `execution=local-native/runUrl=null`，不虚造 Actions 链接；正式发布路由和阻断规则保持，不创建 Release、不 push。

Windows Encx 重链优先读取实际 `VCPKG_DOWNLOADS`（未设置则 vcpkg/downloads）的 `libiconv-1.18.tar.gz`，仍核固定 SHA512 且实际端口须声明相同 digest。已存在的坏缓存硬失败；缺缓存才从固定 GNU HTTPS 原站取回并严格核 hash。复用构建时已获取的原源码，避免打包阶段重复下载导致独立网络失败；不改变许可、对应源码/补丁/对象和真实重链验证要求。

冻结门禁以本批任务卡为准：local-workflow-contract、remote-build-windows、remote-build-linux、remote-packages-provenance、remote-consumer-windows、remote-consumer-linux、release-failure-control、scope-and-docs。本文件是设计，不预写远端成功。独立父验收、真实 Actions run 与下载 hash、主干复验及清理事实由本批记录补充。
