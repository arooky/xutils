# F10 双平台 CI/CD 设计

本流程从 GitHub 提交源码恢复依赖，在 Windows Server 2025 x64 与 Ubuntu 24.04 x64 原生完成三栈完整测试、Release / NativeAOT、30 工具身份探测和分发打包。每个平台构建 30 当前包及 Whichx 0.6.5、Retryx 0.3.1、Proctree 0.5.2 的历史源码重建夹具；汇总为 60 当前包与 6 夹具后，由全新消费作业只下载分发 artifact，隔离运行校验、安装、升级回退和故障测试。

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

Windows 在 wait 完成、总计时停止后，利用仍存活的 CPython `Popen._handle` 只读调用 `GetProcessTimes`，不按 PID 重开句柄；采集发生在 Popen 上下文结束前。创建/退出 FILETIME 以十进制字符串保全 100ns 单位整数，另记录进程寿命及聚合内核/用户 CPU 秒数；100ns 是表示单位，不承诺该精度。该字段仅 Windows 存在，Linux 只记录同次进程可得的单调时钟与父 CPU，不伪造 Windows 数据。`ctypes` 也仅在 Windows 采集函数内导入，不新增依赖。

诊断异常显式写入 errors，不能当支持缺失仍通过。命令本身非零或等待失败保留原错误优先级；strict 模式 NativeAOT 总时间达到 100ms 仍优先报原预算失败，hosted-report 也须诊断完整后才允许继续。成功命令若诊断失败仍阻断打包。原双流与诊断先写证据，再执行预算/诊断完整性判定，超预算可从既有 `build-evidence-<平台>` artifact 读取全部字段。进程寿命、CPU 与创建分段只能缩小原因范围，不能单凭低 CPU 或后续 help 较快归因于系统扫描；本次不增加暖机、重复采样、产品初始化改动或关闭扫描措施。

## 路由与发布门禁

PR、分支 push 和手动运行仅上传候选 artifact。合法 `<tool>-v<三段版本>` tag 路由仍需源码版本、附注 tag、tag 目标 SHA 严格一致。所有构建、汇总、消费与契约检查成功后，唯一 release job 才可获取 contents:write，上传本次已经消费验收的同字节两个平台独立包。已有 Release 或资产拒绝覆盖，不使用 clobber。

发布前 `release-gate.py` 再校验分发索引与正式双平台包，只读读取远端附注对象并解析最终 commit 必须等于本次 GITHUB_SHA；轻量标签、未知对象、循环、移动后的目标均阻断，失败不会调用创建 Release。[GitHub CLI 说明](https://cli.github.com/manual/gh_release_create)中的 `--verify-tag` 只保证远端标签存在，`--target` 用于缺标签时自动创建的目标，不能代替此项来源复核。检查与后续创建仍不是服务端原子事务；版本标签在发布流程触发后不得移动，不声称消除服务端竞态。本轮不新增真实产品标签或试发正式 Release。

默认权限 contents:read；并发组按 ref 隔离，发布不会取消；各 job 有明确超时，artifact 保留 14 天。无缓存是有效路径，缓存不构成来源证据。手动 failure_control=build / package 提供可观察故意失败路径；负控制无发布副作用，失败必需作业阻断最终门禁和发布。

每次正常 packages 作业还对同轮真实包运行 `tamper-check`：先用独立 aggregate 子进程校验干净输入，在私有副本对一个 ZIP 等长翻转一位，再以真实子进程要求明确 hash 不符退出且无可发布索引；若坏包被接受、错误原因不符或生成索引则整个作业失败。原输入快照必须不变，随后再次 aggregate 干净输入并要求前后索引 hash 相同，再进入正常汇总与独立消费。`package-tamper-evidence` 单独保存源码 SHA、原包/坏包 hash、修改位置、命令退出码和双流指纹，避免为实物负例重复构建三栈。该同轮实物阻断与真实故意 build 失败的 required 阻断分别取证；保留手动 package 故意失败模式，不把未运行的临时分支写为通过。

## 门禁及交接

冻结门禁以本批任务卡为准：local-workflow-contract、remote-build-windows、remote-build-linux、remote-packages-provenance、remote-consumer-windows、remote-consumer-linux、release-failure-control、scope-and-docs。本文件是设计，不预写远端成功。独立父验收、真实 Actions run 与下载 hash、主干复验及清理事实由本批记录补充。
