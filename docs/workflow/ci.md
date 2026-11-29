# F10 双平台 CI/CD 设计

本流程从 GitHub 提交源码恢复依赖，在 Windows Server 2025 x64 与 Ubuntu 24.04 x64 原生完成三栈完整测试、Release / NativeAOT、30 工具身份探测和分发打包。每个平台构建 30 当前包及 Whichx 0.6.5、Retryx 0.3.1、Proctree 0.5.2 的历史源码重建夹具；汇总为 60 当前包与 6 夹具后，由全新消费作业只下载分发 artifact，隔离运行校验、安装、升级回退和故障测试。

## 冻结输入和来源

- .NET SDK 10.0.115 / runtime 10.0.15、Go 1.27.4；C++ 使用项目 builtin-baseline 指定的官方 vcpkg Git 提交。runner 自带 VS/CMake/Ninja/系统编译器版本逐命令记录，实际版本与 ImageVersion 随来源记录。
- SDK 选择器在构建私有目录生成，所有 dotnet 命令在该目录调用并使用绝对项目路径；global.json 禁止滚动到 runner 预装的新 SDK，其 hash 作为构建输入记录，不在源码 checkout 写未跟踪选择器。Python 标准流显式 UTF-8，避免 Windows 默认代码页破坏中文日志。
- 当前包 sourceCommit 固定 checkout 的实际完整 SHA；tag 是产品身份名，tagCommit 单独解析，不等同 build SHA。普通候选包不宣称已正式发布。历史夹具通过固定 Git 提交恢复源码重建，不推送历史标签，不复制新程序伪造旧版本。
- 许可来自实际恢复 NuGet、Go module、vcpkg 安装树；ELF / PE 依赖从当前文件读取。Windows Watchfile 另用动态 OpenSSL 构建并携带实际 DLL；其他 C++ 工具的 vcpkg 库静态链接，系统 C++ 运行库按实际导入另列。Encx 随当前对象、静态库、libiconv 原源码及实际端口补丁、应用源码和重链接入口，并实际重链验证。
- 原始命令双流与退出码保存在构建证据 artifact，公开包只附命令/日志 hash、run URL、实际工具链与依赖身份。包不含开发机历史路径输入。二进制和重链对象可能包含 runner 工程路径，按实物披露。
- NativeAOT 首次 `--version` 仍严格按 100ms 预算判定：原始 stdout/stderr 文件句柄先打开，Popen 创建前起计、wait 返回立即停止，随后才读双流、解码及记录 hash；不含管道读取线程建立/排空开销，不清操作系统页缓存。计时器对照不能替代新云端实物实测，实际超预算继续阻断。

## 路由与发布门禁

PR、分支 push 和手动运行仅上传候选 artifact。合法 `<tool>-v<三段版本>` tag 路由仍需源码版本、附注 tag、tag 目标 SHA 严格一致。所有构建、汇总、消费与契约检查成功后，唯一 release job 才可获取 contents:write，上传本次已经消费验收的同字节两个平台独立包。已有 Release 或资产拒绝覆盖，不使用 clobber。

发布前 `release-gate.py` 再校验分发索引与正式双平台包，只读读取远端附注对象并解析最终 commit 必须等于本次 GITHUB_SHA；轻量标签、未知对象、循环、移动后的目标均阻断，失败不会调用创建 Release。[GitHub CLI 说明](https://cli.github.com/manual/gh_release_create)中的 `--verify-tag` 只保证远端标签存在，`--target` 用于缺标签时自动创建的目标，不能代替此项来源复核。检查与后续创建仍不是服务端原子事务；版本标签在发布流程触发后不得移动，不声称消除服务端竞态。本轮不新增真实产品标签或试发正式 Release。

默认权限 contents:read；并发组按 ref 隔离，发布不会取消；各 job 有明确超时，artifact 保留 14 天。无缓存是有效路径，缓存不构成来源证据。手动 failure_control=build / package 提供可观察故意失败路径；负控制无发布副作用，失败必需作业阻断最终门禁和发布。

每次正常 packages 作业还对同轮真实包运行 `tamper-check`：先用独立 aggregate 子进程校验干净输入，在私有副本对一个 ZIP 等长翻转一位，再以真实子进程要求明确 hash 不符退出且无可发布索引；若坏包被接受、错误原因不符或生成索引则整个作业失败。原输入快照必须不变，随后再次 aggregate 干净输入并要求前后索引 hash 相同，再进入正常汇总与独立消费。`package-tamper-evidence` 单独保存源码 SHA、原包/坏包 hash、修改位置、命令退出码和双流指纹，避免为实物负例重复构建三栈。该同轮实物阻断与真实故意 build 失败的 required 阻断分别取证；保留手动 package 故意失败模式，不把未运行的临时分支写为通过。

## 门禁及交接

冻结门禁以本批任务卡为准：local-workflow-contract、remote-build-windows、remote-build-linux、remote-packages-provenance、remote-consumer-windows、remote-consumer-linux、release-failure-control、scope-and-docs。本文件是设计，不预写远端成功。独立父验收、真实 Actions run 与下载 hash、主干复验及清理事实由本批记录补充。
