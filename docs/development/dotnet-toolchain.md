# .NET 工具链与依赖准备

本入口解决开发机默认 SDK 不一致、旧 AOT 编译器被漏洞审计阻断，以及私有缓存损坏后的重复排障。固定使用 **SDK 10.0.115、runtime/AOT 10.0.15**，不随下载当天的 latest 改变。默认 SDK 10.0.402 曾带入被审计阻断的 10.0.13 编译器；SDK 的版本号与 runtime 的版本号不能互相推算。

产品 `xutils-dotnet/src/**/*.cs` 由仓库属性固定 LF 检出，避免 C# 原始字符串随 `core.autocrlf` 改变。该保证适用于遵循仓库属性的正常 Git 检出；手工改写构建输入不在此保证内。原始字符串中的嵌入换行为 LF，`Console.WriteLine` 等显式宿主行终止仍遵循原实现；man/completion 的既有 LF-only 契约保持。测试、原始字节夹具及历史候选不做归一化或改标。

12 个产品 csproj 通过 `XutilsGenerateToolVersion=true` 启用构建期常量，项目本地唯一的无条件 `Version` 字面量为唯一产品版本源。公共 targets 在编译前写入 `obj/.../Xutils.ToolVersion.g.cs`，`JsonOut.ToolVersion` 引用其中的 const，版本输出、JSON 与 man 继续使用原有载体；没有运行时反射或文档解析。版本未变不触碰生成文件，修改项目 Version 会触发增量重编译。缺失、重复、非法 SemVer、属性表达式及参数覆盖版本均失败；SDK 默认 `1.0.0` 不替代产品声明。shared、测试、helper 和仅复制 props 的外部工程不启用该策略。

## 三个配置各管什么

| 配置 | 职责 |
|---|---|
| [global.json](../../global.json) | 精确选择 SDK，`rollForward=disable`、`allowPrerelease=false`。系统缺这个 SDK 时标准 dotnet 命令明确失败。 |
| [Directory.Build.props](../../xutils-dotnet/Directory.Build.props) 与 [targets](../../xutils-dotnet/Directory.Build.targets) | 固定 runtime/AOT，审计 true/all/low，告警视为错误；restore/build 拒绝降低审计、改变 runtime 或压制相关告警。 |
| [dotnet-sdk.json](../../scripts/dotnet-sdk.json) | Windows/Linux x64 官方归档 URL、SHA512；准备脚本核对版本一致性。 |

[nuget.config](../../xutils-dotnet/nuget.config) 明确固定包源和审计源为 nuget.org。NU1900（审计源查询失败）、NU1901–NU1904（漏洞）、NU1905（审计源没有漏洞信息）均阻断；IL2xxx/IL3xxx 也不能豁免。目标只防止正常构建参数误降级，不是运行不可信 MSBuild 项目的安全沙箱。

来源：[微软 SDK 选择说明](https://learn.microsoft.com/en-us/dotnet/core/tools/global-json)、[NuGet 审计说明](https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages)、[.NET 10 官方发布元数据](https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json)。固定版本表示本次验证的组合，不代表永久没有新漏洞；新审计发现仍应阻断。

固定 ILLink 默认会把冗余抑制诊断 `IL2121` 加入 NoWarn；公共 props 显式开启 `_TrimmerShowRedundantSuppressions`，保留严格告警门禁。这个参数与当前固定 ILLink 绑定，升级时要核对官方 targets 并重新验证 AOT，不能简单删除防护或忽略所有 IL 告警。

## 在任务目录准备和运行

前提：Python 3.12+、目标平台的 Native AOT 本机编译依赖；Windows 使用 MSVC 工具链，Linux 使用 clang 与系统开发库。脚本不安装系统编译器。首次 SDK 下载约两百 MB，依赖恢复也需要访问官方源；Windows/Linux 必须各自在本平台执行。

在当前任务 worktree 根目录执行，`--work` 选该任务独占位置；下面的名称仅为示例，不要复用其他活跃任务的目录：

```powershell
python scripts/dotnet-toolchain.py --work .ci-local/my-task-dotnet prepare
python scripts/dotnet-toolchain.py --work .ci-local/my-task-dotnet run -- test xutils-dotnet/XUtils.slnx -c Release
python scripts/dotnet-toolchain.py --work .ci-local/my-task-dotnet run -- publish xutils-dotnet/src/Pathx/Pathx.csproj -c Release -r win-x64 -p:PublishAot=true -o .ci-local/my-task-pathx
```

Linux 用 `python3` 和 `linux-x64`。默认单次命令超时 900 秒，超时结束本次子进程树并返回 124；这不是产品性能预算。`run` 接受 build/test/publish/restore/msbuild/--info/--version，不承担 workload 或系统安装。

准备流程为固定 HTTPS 下载 → SHA512 → 防越界解包 → SDK 文件清单 → 实际版本核验。重复 `prepare` 验证现有文件后复用，不重复下载；`verify` 只校验 SDK、不执行 SDK或联网，但仍取得本任务锁。策略文件改变后使用新目录，旧目录保留诊断，不能改身份标记伪装复用。

`run` 只改变子进程环境：私有 SDK、NuGet 包/HTTP缓存、CLI HOME，关闭编译服务器复用；显式设置 `DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false`，禁止 SDK 首次使用将私有 CLI HOME 的 tools 路径追加到用户 PATH；该开关见 [Microsoft 环境变量说明](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-environment-variables#dotnet_add_global_tools_to_path)。不改机器或用户环境。测试 TEMP 在宿主临时目录下独立创建，并拒绝位于任何 Git 仓库内部，防止测试误发现父仓库。路径记录在 `temporary-directory.json`，归属标记绑定 `--work`。

每次执行在 `logs/` 保存实际命令、配置 hash、SDK/runtime、退出码、原始 stdout/stderr 及 hash；失败不会被改记为通过。输出保存或转发失败也返回失败。命令参数与输出可能包含调用者传入的敏感信息，不能直接将整个目录公开；正常构建无需向入口传入凭据。任务验收另外绑定实际源码提交、产物 hash 与平台，不以准备记录替代产品来源记录。

## 失败后按原因恢复

| 现象 | 处理 |
|---|---|
| 缺指定 SDK / 系统默认版本不同 | 使用上述 prepare/run；不删除或替换系统安装。 |
| Windows Native AOT 先报“输入行太长”，随后找不到 `link` 或返回 9009 | 先确认已安装 MSVC x64 工具和 Windows SDK。用同版本 ILCompiler 的 `build\findvcvarsall.bat x64` 对照原 PATH 与精简 PATH。若仅长 PATH 失败，在构建子进程中保留所需的 SDK、系统目录和开发工具路径，确认探测返回链接器目录和库路径后再发布。无需修改系统 PATH。 |
| NU1901–NU1904 报漏洞 | 保留失败，核对漏洞与受影响包；选择已修复版本并重新验收。恢复缓存不能修复真实漏洞。 |
| NU1900 / NU1905 | 核对官方源连通性与审计信息，再原命令重试；不关闭审计、不换空审计源。缓存命中不能证明最新数据库已查询。 |
| SHA512 不符或 SDK 文件损坏/缺失 | `repair --sdk` 隔离本任务旧 SDK 与清单，重新校验官方归档后构建；坏下载也隔离保留。 |
| 某个包的指定版本损坏 | `repair --package 包ID --version 精确版本` 只隔离该私有缓存目录，随后重新 restore；其他版本和全局缓存不动。 |
| HTTP 缓存确定损坏 | `repair --http-cache` 仅隔离本任务 HTTP 缓存，再 restore。 |
| operation.lock 残留 | 读锁中 PID并确认原进程结束、无人使用，再删除这个锁。脚本不会按超时擅自抢锁。 |
| 未知非空目录、链接/junction、策略变化 | 停止复用，保留现场并选新任务目录；不强制接管。 |

```powershell
python scripts/dotnet-toolchain.py --work .ci-local/my-task-dotnet verify
python scripts/dotnet-toolchain.py --work .ci-local/my-task-dotnet repair --sdk
python scripts/dotnet-toolchain.py --work .ci-local/my-task-dotnet repair --package Microsoft.DotNet.ILCompiler --version 10.0.15
python scripts/dotnet-toolchain.py --work .ci-local/my-task-dotnet run -- restore xutils-dotnet/XUtils.slnx --force
```

修复不是自动重试到成功。`quarantine/` 保留被替换对象，`logs/` 记录原因与去向；中断的解包目录也保留。只有重新恢复和真实验收通过才能收尾。

## 构建输入的持续回归

`dotnet-checkout` 已进入 repository/ci-contract，使用真实 Git 检出验证产品源码 LF 与字节夹具，不需要 SDK、不下载、不构建产品。修改行尾属性、公共构建输入、版本生成或固定工具链策略时，在 Windows/Linux 分别运行独立 dotnet 集合；先复用可用固定 SDK，缺 SDK 时显式 prepare。该集合仅用合成工程验证生成、增量与非法配置，不替代完整 solution 和受影响产品 AOT/smoke。

```powershell
python scripts/regression.py run --check dotnet-checkout --evidence .ci-local/my-task-checkout
New-Item -ItemType Directory -Path .ci-local/my-task-build-cache
python scripts/regression.py run --profile dotnet --input dotnet=.ci-local/my-task-dotnet/sdk/dotnet.exe --input dotnet-cache=.ci-local/my-task-build-cache --evidence .ci-local/my-task-build-guards
python scripts/regression.py verify --evidence .ci-local/my-task-build-guards
```

Linux 改用 `python3`、`mkdir -p` 和固定 SDK 的 `sdk/dotnet` 路径。`dotnet`/`dotnet-cache` 都是显式必需输入；缺前提记 missing 并退出非零，SDK 错误或断言失败记 failed，原构建双流/退出码仍保留。守护创建独占临时 NuGet/CLI HOME/缓存并清理，设置只影响子进程；实际 SDK/runtime 必须匹配本仓库固定值，审计保持 true/all/low。`scripts/tests/dotnet-build.Tests.py --dotnet <host>` 仍兼容原追加模式；`--sdk-only` 没有 `--dotnet` 会直接拒绝，不能只跑检出便称 SDK 通过。

## 升级与清理

升级时同时核对 SDK 选择器、runtime、SDK 官方清单及现有 CI 版本的兼容性，重新生成官方 hash，运行策略测试、全 .NET Release 测试、受影响平台 AOT 与实物 smoke。

任务结束先保存必要 logs、来源/校验记录、验收产物及失败原因，再确认进程退出、精确路径和归属标记，清理本任务工作目录及 `temporary-directory.json` 指向的独有 TEMP。SDK与包缓存可从固定来源再生，无需每次重复归档完整缓存；未知或共享内容保持原位。

支持 Windows 和 Linux x64。各项目显式指定第三方依赖版本，没有仓库级 `packages.lock.json`。固定 SDK 和 runtime 后，恢复依赖仍受包源可用性影响，审计结果仍随漏洞数据库变化。
