# scripts 用途与维护入口

开发时先看[开发任务与可选 mise](../docs/development/mise.md)。可直接执行 `python -B scripts/dev.py check` 查看工具版本与路径。`build whichx --dry-run` 和 `test whichx --dry-run` 只展开命令。合并标题默认取任务范围最新的非合并提交，可在 `Integrate` 请求中用单行 `title` 指明实际改动，任务 ID 写入正文，收尾与协调任务标明归档。

[日常 CI](../docs/workflow/ci.md) 在分支推送和 PR 上运行脚本契约并按变更选择 Linux 产品测试。手动 `candidate` 执行双平台构建、篡改检查、聚合、独立消费和最终核对。`portable-release` 是内部工件，只有同轮全部门禁成功后才可用它生成[交付预览](../docs/workflow/distribution.md)。正式发布与日常 CI 分开。旧标签触发器和草稿接续入口已停用。

本清单保留 T04 开工基线 `65874dfc5893b0f090286cf4ec021c953c9528dc` 的 75 个文件，另外登记现行开发、回归和交付脚本。“未发现自动调用”只表示没有确认调用者。下列路径均相对 `scripts/`。

## 检查根帮助中的第一条示例

准备好本平台可信的三十个程序和它们需要的动态库，放在同一目录，从仓库根运行以下命令。将 `bin` 换成实际目录，输出文件必须尚不存在。

```sh
python -B scripts/tests/daily-help.py --bin bin --plan scripts/tests/daily-help.json --output help-report.json
```

检查器在临时目录调用每个程序的 `-h`、`--help` 和不存在的长选项。报告保留实物指纹、标准输出、错误输出、退出状态，以及清单中指定的命令第一次完整出现的位置。清单按人读帮助时的首例维护，不从帮助里拼接或执行命令。默认目标为前 15 行。显示宽度按常见中文和英文字符宽度估算，不代表所有终端的实际排版。只验证部分工具时可用另存的 JSON 子集。正负对照运行 `python -B scripts/tests/daily-help.Tests.py`。

## smoke 维护约定

Go 本地质量入口是 `go-quality.py`，固定策略 `go-quality.json`，详见 [适用范围、准备与恢复](../docs/development/go-quality.md)。只在相关 Go 改动时按双平台实跑，不自动接入停止中的 CI。`go-quality.Tests.py` 检查解析与真实负控制，不能代替产品全模块门禁。

公开入口仍为 `pwsh scripts/smoke.ps1`，保留 `-Tool/-Build/-Generate/-FixturesRoot/-Json/-BinariesRoot`；默认 all，大小写不敏感，非法工具拒绝。`-Json` 固定写入口旁的 `scripts/smoke-report.json`，UTF-8 无 BOM；`ci.py` 使用 `summary.failed == 0` 且 `summary.passed > 0`。`smoke-selected-logx.py` 只调用入口/参数并消费固定报告，不解析原大文件。`samples/generate.ps1` 末尾只打印运行命令，不调用 smoke。

新增或维护用例时，改 `smoke/cases/<tool>.ps1`；新增登记只改 `smoke/tools.ps1`。条目顺序控制旧定位/报告字段顺序，`CaseOrder` 控制旧用例顺序（sizex 仍第 3），`DotnetRequired` 保留原来前 8 个 .NET 工具缺产物退出 2 的边界，不能顺手统一行为。登记同时供参数校验/补全、构建筛选、路径绑定与报告使用。说明文字中的工具示例不承担可执行登记职责。

所有实现文件由入口在同一作用域 dot-source，不能改为 `&` 或套函数：工具段依赖局部夹具、辅助函数、验证闭包及 `$script:Results/$script:StdErrFile`。29 个工具段保持原文；watchfile 仅作下述精确夹具写入修正，各段统一附加完成尾注；入口检查准备/工具段尾注并传播提前 exit，报告的最终退出码也传回入口。`$RepoRoot/$ReportPath` 在公开入口确定，不受被加载文件的 `$PSScriptRoot` 改变。各工具文件是内部片段，不能独立启动。

唯一夹具修正是 watchfile 的 `--diff --once` 用例：父 Windows 全量复验观察到旧 `WriteAllText` 的独立截断事件，使 `--debounce 0` 提前读到空文件，退出 0 但 diff 没有 `CHANGED_LINE`；失败原件为本批 `run/windows-final-r2/all-failed.json`、`watchfile-fixture-failure.json`。现改用 `FileMode.Open` 打开已有文件，以一次 `Write(bytes)` 写入更长的 UTF-8 无 BOM 内容，再 Flush/Dispose；不调用 SetLength，不改为 rename，不增加等待/重试。原 `CHANGED_LINE` 断言、8 秒超时和 debounce 0 均保留；结构检查只允许这一精确转换，其他字节仍严格相同。

开发模式仍按原栈定位/构建/SKIP；显式 `-BinariesRoot` 仅取所选产品，不回退 Debug/PATH、不自动补建产品，与 `-Build` 互斥。显式模式仍可能构建 retryx/portcheck/dnsx 等辅助测试桩；这是原夹具准备，不是产品回退。公共执行器的原超时、断言、双流、stdin 与失败退出不变。

本次回归入口（在仓库根手工执行；证据目录必须全新）：

```powershell
python scripts/tests/smoke-contract.Tests.py --run .ci-local/t04-dev/contract-unique
python scripts/tests/script-catalog.Tests.py
```

`smoke-contract.Tests.py` 默认用稳定 Git 基线原件，也可 `--original <冻结旧入口>`。先逐字比较 29 工具段及公共执行器/夹具，watchfile 仅允许精确旧写入语句到新写法的白名单转换（仅统一 CRLF，并识别固定完成/维护尾注），再在自建隔离仓库用伪产物跑旧/新进程差分，并保全命令/退出码/双流/JSON。合成回归不等于 30 产品验收；真实 Windows/Linux 产物抽查由任务负责人独立记录。依赖恢复、SDK HOME、NuGet 与 TEMP/TMP 都限制在 `--run`；不清共享缓存，不替换本机工具。

## .NET 工具链入口

人工入口和故障恢复见[开发说明](../docs/development/dotnet-toolchain.md)。轻量 `dotnet-checkout` 已登记到 repository/ci-contract；真实 SDK 版本生成守护属于独立 dotnet 集合，要求显式固定 host 和已存在的任务缓存输入，不自动下载 SDK、不替代产品矩阵。这里只改变本地登记，历史 F10 的远端失败和停止记录不变。以下文件也是本清单的一部分：

| 路径 | 用途 | 依赖与副作用 |
|---|---|---|
| `dotnet-toolchain.py` | 固定 SDK 准备、完整性检查、隔离执行与精确缓存恢复 | Python 3.12+；官方 HTTPS、任务私有目录与仓库外 TEMP，不改全局安装 |
| `dotnet-sdk.json` | 两平台 SDK 官方 URL/SHA512 与版本 | 数据清单；和 global.json/runtime 保持一致 |
| `tests/dotnet-toolchain.Tests.py` | 目录身份、锁、归档安全、复用/恢复与退出传播合成回归 | Python 标准库；自建临时目录，不代替真实 AOT 验收 |
| `tests/dotnet-build.Tests.py` | .NET 行尾及版本生成回归，保护字节夹具、增量更新与配置拒绝 | 默认仅 Python/Git；`--sdk-only --dotnet <host> --cache <任务目录>` 运行真实 SDK 守护并隔离缓存，缺 host 拒绝；原 `--dotnet` 追加模式兼容，不代替产品矩阵 |

## 开发、候选与渠道交付

| 路径 | 用途 | 调用与副作用 |
|---|---|---|
| `dev.py` | 按工具名或技术栈检查、构建与测试，转交打包和预览 | Python 3.12+。检查及构建测试的 `--dry-run` 不生成产物，执行时使用实际技术栈 |
| `tests/dev.Tests.py` | 验证项目配置、单品路由、参数和失败退出 | 日常 CI，无需安装 mise 或产品工具链 |
| `delivery.py` | 将已核验的内部候选转换为套件、单品、软件源和审核清单 | Linux 或 WSL，预览写全新目录并使用临时签名，生成过程不上传 |
| `publish.py` | 处理审核后的正式发布 | check 离线核验，draft 部署站点，finish 发布 GitHub Release。日常 CI 不写远端 |
| `channels/privacy.py` | 公开前检查原生文件和重链材料中的开发者路径 | 预览仅列相对文件名，正式签名拒绝带个人路径的输入 |
| `tests/privacy.Tests.py` | 验证开发路径检测及发布阻断 | 合成输入 |
| `channels/reuse.py` | 按受信历史登记复用已发行的同版本单品 | 只用原件，不以相同版本替换内容 |
| `tests/reuse.Tests.py` | 核对同版本复用和异常阻断 | 不发布 |
| `channels/windows.py` | 从 Windows 便携目录生成单品 ZIP、Scoop bucket 及待审 WinGet 清单 | 供 delivery.py 调用，本地生成不会提交外部清单 |
| `channels/linux.py` | 制作 Linux 单品压缩包、Debian 包和签名 APT 仓库 | 供 delivery.py 调用，使用 Linux 打包工具和指定的 GnuPG 环境 |
| `tests/release-workflow.Tests.py` | 私有审核工作流的来源、摘要与签名隔离检查 | 日常 CI 使用合成响应，Linux 另模拟导入或组装失败后的清理，无需正式密钥 |
| `tests/delivery.Tests.py` | 检查交付输入和发布边界 | 日常 CI，使用测试材料 |
| `tests/windows-channel.Tests.py` | Windows 清单、摘要和许可检查 | 日常 CI，使用临时文件 |
| `tests/linux-channel.Tests.py` | Linux 输入、材料和签名选择检查 | 日常 CI，独立于 APT 实装 |
| `tests/scoop-lifecycle.ps1` | 从本地预览验证 Scoop 生命周期 | Windows PowerShell 7.4+，使用 Scoop 副本与隔离目录 |
| `tests/apt-lifecycle.sh` | 验证 APT 包安装、更新与移除 | 普通 Linux 用户、临时密钥、离线源和用户命名空间 |

## 根目录脚本

日常本地检查从[持续回归说明](../docs/development/testing.md)选择 ID，原始命令、所需输入和输出范围见登记表。

| 文件 | 用途 | 调用与副作用 |
|---|---|---|
| `cpp-quality.py` | Windows/Linux 本地 C++ 质量入口 | 私有构建、完整 CTest、普通 Release 资源预算和 Linux 插桩；可追加严格 smoke，生成来源与原件清单；见 [开发说明](../docs/development/cpp-quality.md) |
| `tests/cpp-quality.Tests.py` | C++ 质量入口参数、缺项和失败传播回归 | 显式传入本次 Linux 检测夹具可验证父进程吞错后的门禁失败 |
| `regression.py` | 按 ID 或集合预览、执行、复查本地回归 | 保存策略快照，重算本平台应验集合并核验缺项、子报告及原件 |
| `regression-checks.json` | 本地检查及 repository/dotnet/go/cpp/ci-contract 集合登记 | 记录平台、前提、用途、触发建议、argv、超时、结果契约及覆盖边界 |
| `tests/regression.Tests.py` | 统一入口契约 | 普通用户使用临时 Git 仓库和真实子进程验证失败传播、清理与原件 |
| `go-quality.py` | Go 双平台原生本地 test/vet/race 与漏洞门禁 | 人工调用；固定工具路径、官方依赖/漏洞服务、私有缓存/证据，生成夹具；不调用 CI |
| `go-quality.json` | Go/扫描器版本、数据库、官方包 hash 与 race 适用范围 | go-quality.py 读取的策略数据；版本变化需复验 |
| `tests/go-quality.Tests.py` | 解析/失败传播与真实 race、合成漏洞负控制 | 人工本地回归；显式五个路径参数才运行真实负控制，不替代产品门禁 |
| `execution-boundaries.py` | 六工具外部原生执行边界与原件复查 | 显式来源清单/六工具Release或AOT，私有进程/控制台及有界证据；[说明](../docs/development/execution-boundaries.md) |
| `tests/execution-boundaries.Tests.py` | 专项来源/失败传播/真实超时与双流上限收容回归 | Python标准库/Git，自建进程两层正负控制；不构建产品、不触发云端 |
| `urlx-fuzz.py` | Urlx 三个既有目标的有界本地变异、原件复查与确定性重放 | 显式固定 Go、任务缓存与新证据目录；完整预算及失败保全见 [说明](../docs/development/urlx-fuzz.md)，不触发云端 |
| `tests/urlx-fuzz.Tests.py` | 有界 fuzz 目标、预算、证据和进程树契约 | 默认轻量检查；显式 Go/cache/output 才运行独立合成模块真实负控制，与产品发现分开 |

路径相对本目录；各文件的参数块/argparse 是人工调用的准确接口，表中链接是维护/历史证据位置。每项未单列依赖的 Python 工具使用标准库。

| 路径 | 类别 | 用途与已证调用/人工位置 | 依赖与副作用 | 维护位置 |
|---|---|---|---|---|
| `agent-workflow-closeout.ps1` | 库 | v2收尾/摘要/清理检查；agent-workflow.ps1顶部dot-source | PowerShell7/Git；随主入口可写运行态/Git | agent-workflow.ps1及请求接口 |
| `binary-dependencies.py` | 库兼CLI | collect-upgrade-fixtures.py导入/WSL调用，prepare-delta-distribution.py跨平台调用 | Python/readelf等；只读解析PE/ELF，不执行实物 | 同名脚本main与导入者 |
| `build-distribution.py` | 本地分发 | distribution-delta.Tests.py实际子进程调用；人工顺序见分发说明 | Python/release-package库；创建新分发包/索引，读取许可实物 | ../docs/workflow/distribution.md |
| `verify-download.py` | 发行验证 | 用独立摘要核对下载件、源码版本和内容 | 仅在临时目录执行对应平台的程序 | ../docs/workflow/ci.md |
| `tests/verify-download.Tests.py` | 自动化测试 | 下载件正反例 | 临时合成材料 | ../docs/workflow/ci.md |
| `install.ps1` | 历史离线兼容 | Windows 旧单品安装、更新与卸载 | PowerShell 7，安装和更新提供 `-PackageDir` | ../docs/user/install.md |
| `install.sh` | 历史离线兼容 | Linux 旧单品安装、更新与卸载 | Bash、unzip，安装和更新提供 `--package-dir` | ../docs/user/install.md |
| `win-x64.tsv` | 历史单品清单 | Windows 单品版本、哈希、标签 | 旧版离线脚本及版本差异核对读取 | ../docs/user/install.md |
| `linux-x64.tsv` | 历史单品清单 | Linux 单品版本、哈希、标签 | 旧版离线脚本及版本差异核对读取 | ../docs/user/install.md |
| `package-index.py` | 维护者入口 | 核对各平台历史单品清单 | 日常 CI 核对清单，写入须显式 --write | ../docs/workflow/ci.md |
| `tests/install.Tests.ps1` | 安装测试 | 临时目录安装与卸载、更新保护、模拟 PATH | Windows 实包专项 | ../docs/user/install.md |
| `tests/install.Tests.sh` | 安装测试 | 临时 HOME 安装、卸载与保护 | Linux 实包专项 | ../docs/user/install.md |
| `tests/package-index.Tests.py` | 自动化测试 | 清单与包异常负例 | 日常 CI | ../docs/workflow/ci.md |
| `check-portable.py` | 发行校验 | 双平台候选消费核验 | --native-root 按索引还原 66 个包，逐件比对 ZIP，--smoke 只运行本机程序 | ../docs/workflow/ci.md |
| `portable-release.py` | 发行打包 | CI 与本地从可信完整分发包生成两份 ZIP 和校验和 | Python 3.11+，不写入现用安装 | ../docs/workflow/ci.md |
| `tests/portable-release.Tests.py` | 自动化测试 | 便携包正负例 | 临时合成双平台材料 | ../docs/workflow/ci.md |
| `ci.py` | CI配置调用 | ../.github/workflows/ci.yml调用 route/affected/gate/cache-plan/build/tamper-check，后者调用 aggregate，plan 只读预览 | Python/三栈工具链；构建/打包/本地验收/不可变双流证据 | ../docs/workflow/ci.md |
| `collect-upgrade-fixtures.py` | 历史材料准备 | 分发说明列出人工生成顺序；未发现CI直接调用 | Python/WSL/binary-dependencies库；读取六份已留存旧实物，写新材料 | ../docs/workflow/distribution.md |
| `consume-distribution.py` | CI配置调用/人工 | ci.yml调用脱仓副本；build-distribution.py/ci.py复制为bundle伴随入口；可用 `--manager` 验收冻结包，同版默认首尾全验、代表性 setup 和逐包 install，追加 `--full-setup` 可逐次运行 setup | Python/release-package库；私有安装、运行本平台产品并写消费证据 | ../docs/workflow/distribution.md |
| `delivery-evidence.py` | 库兼CLI/来源回归 | f11-manifest.py与delivery-evidence.Tests.py导入；人工命令见来源说明 | Python/Git/Go及installed-status库；读显式原件、写核验报告 | ../docs/workflow/delivery-provenance.md |
| `encx-relink.py` | 分发伴随CLI | ci.py与finalize-distribution-inputs.py复制为relink.py | Python/VS link.exe；使用明确对象库生成新exe，不替换安装 | ../docs/workflow/distribution.md |
| `export-evidence.py` | 持续本地回归/CLI | test_export_evidence.py黑盒调用；f15-seven-archive.py专项调用 | Python标准库；逐文件白名单导出ZIP/独立验包 | ../docs/workflow/evidence-archive.md |
| `f11-manifest.py` | 历史整理 | 未发现自动调用；人工位置为main(repo,run)的两个位置参数 | Python/delivery-evidence库；依赖固定20261128-f09等历史相邻目录，写清单 | ../docs/workflow/batches/20261128-f11.md；复跑先核历史路径 |
| `f11-run-check.py` | 历史包装/可手工复用 | 未发现自动调用；顶部argparse：--output/--name及后续命令 | Python/Git；执行显式命令并保全双流/退出码/哈希 | 同名脚本main；不等于门禁本身 |
| `finalize-distribution-inputs.py` | 历史材料准备 | 分发说明列出人工顺序；读取encx-relink.py | Python/Git/vcpkg明确缓存；写许可/重链材料，不改缓存 | ../docs/workflow/distribution.md |
| `installed-status.py` | 库兼CLI/外部审计 | delivery-evidence.py导入；自身导入version-index.py | Python/Git；读取PATH/归档并执行--version，写审计报告 | ../docs/workflow/version-index.md |
| `prepare-delta-distribution.py` | 本地分发 | 分发说明差量入口；未发现CI直接调用 | Python/Git/WSL/readelf/Go/vcpkg；读已证原件、可下载官方许可，写新材料 | ../docs/workflow/distribution.md |
| `prepare-distribution.py` | 历史材料准备 | 分发说明列出人工顺序；未发现CI直接调用 | Python/Go工具/原NuGet与Go缓存/Linux运行时包；按固定来源通过官方HTTPS下载System.CommandLine、YamlDotNet及实际Go版本LICENSE，读取缓存许可并写新材料 | ../docs/workflow/distribution.md |
| `rebuild-delivery.py` | 历史补建 | 未发现自动调用；人工main的--repo/--tool/--output等参数 | Python/Git/Go；仅emptyx/exitx指定历史版本，创建源码快照并真实编译 | ../docs/workflow/batches/20261128-f11.md；不是日常全量构建 |
| `release-gate.py` | 历史验证库 | 完整离线包随附，ci.Tests.py 导入验证历史保护逻辑 | 人工执行可用 gh 只读查询远端标签，CI 测试使用模拟输入 | ../docs/workflow/ci.md；本次未查询云端 |
| `release-package.py` | 库兼CLI/CI回归 | ci.py、build/prepare/consume/release-gate等导入；release-package与release-setup回归 | Python标准库；setup从可信bundle唯一current安装/更新，低层verify/init/install/status/rollback兼容 | ../docs/user/install.md及../docs/workflow/distribution.md |
| `smoke.ps1` | CI配置间接调用/人工 | ci.py调用-Tool all -Json -BinariesRoot并消费固定报告；smoke-selected-logx.py调用 | PowerShell7/明确产品/夹具；可构建/生成、创建临时进程与localhost、写固定报告 | 本页smoke维护约定与../docs/conventions.md |
| `source-backup.py` | 持续本地回归/人工 | source-backup-contract真实Git黑盒；显式create/verify | Python标准库/Git；只备份master与全部本地tag，独立临时库验bundle，不复制运行态或配置 | ../docs/workflow/source-recovery.md |
| `version-index.py` | 库兼CLI/CI间接调用/持续本地回归 | installed-status.py导入；ci-contract显式source；repository默认full；version-index.Tests.py回归 | Python/Git/PowerShell7；调用Inspect同源解析，source不认证tag/交付，full契约保持 | ../docs/workflow/version-index.md |
| `xutils-local.py` | 人工本机管理 | 导入 release-package.py，支持查看、离线检查、更新、回退 | Python 3.11+，仅显式操作受管私有根，不执行 PATH 目标 | ../docs/user/install.md |

## tests 脚本与夹具

下表的“专项验收”可重复运行，但没有已证据的持续自动调用。缺少历史记录的项明确列出脚本自身参数入口；不能把历史脚本存在或某次批次运行等同为当前 CI 门禁。产品专项由对应 `docs/tools/<tool>.md` 与实际脚本共同维护。

| 路径 | 类别 | 用途与已证调用/人工位置 | 依赖与副作用 |
|---|---|---|---|
| `tests/agent-workflow-closeout.Tests.ps1` | 持续本地回归 | v2兼容/收尾/摘要/清理；检查脚本行为 | PowerShell7/Git；仅自建临时Git仓库/运行态 |
| `tests/agent-workflow.Tests.ps1` | 持续本地回归 | 旧协议完整真实脚本14组；检查脚本行为 | PowerShell7/Git；仅自建临时Git仓库/运行态 |
| `tests/ci.Tests.py` | CI配置间接调用/持续回归 | ci-contract集合调用；导入ci/release-gate/package测试 | Python标准库/CTest；真实私有后代/日志异常、合成路由/缓存/包，无真实云端 |
| `tests/console-render-probe.py` | 专项/诊断兼验收 | phase1-verify仅解析；Newerx console_failure_acceptance.py调用；Pathx/Whichx批次手工验收 | Python/Windows隐藏控制台/pwsh/指定只读产物；诊断reproduced与--acceptance判定不同 |
| `tests/cpp-header-deps.Tests.ps1` | 专项回归 | 未发现自动调用；人工参数-RunDirectory/-Configuration | PowerShell7/CMake/Ninja/MSVC或GCC；私有源码副本构建、改头文件验证依赖 |
| `tests/delivery-evidence.Tests.py` | 持续本地回归 | 来源说明给出python命令；导入delivery-evidence.py | Python/Git；合成提交和来源原件，不运行产品业务 |
| `tests/diffline-aot.Tests.ps1` | 专项验收 | 产品设计与20261123-diffline-verify批次列出命令 | PowerShell7/指定AOT；私有文件/原始stdin/双流 |
| `tests/diffline-cancellation.Tests.ps1` | 专项验收 | 未发现自动调用；人工-Executable/-RunDirectory | PowerShell7/指定产物；私有大输入、取消进程与句柄检查 |
| `tests/diffline-resources.Tests.ps1` | 专项验收 | 未发现自动调用；人工-Executable/-BaselineExecutable/-RunDirectory | PowerShell7/指定产物；合成文件/进程峰值资源证据 |
| `tests/diffline-utf8.Tests.ps1` | 自动.NET测试调用 | Diffline.Tests/WindowsUtf8OutputTests.cs调用 | Windows/PowerShell7/指定产物；私有CP936控制台，不改宿主 |
| `tests/distribution-delta.Tests.py` | 持续本地回归 | 未发现CI调用；unittest入口实际调用build-distribution.py | Python；合成包/材料/Git，验证原ZIP复用/升级拒绝 |
| `tests/dnsx-completion.py` | 专项验收 | 未发现自动调用；顶部argparse供人工传补全工件 | Linux/Python/PTY/Zsh；真实Tab，不执行业务命令 |
| `tests/daily-help.py` | 日常体验验收 | 指定可信程序目录、首例清单、新输出文件 | 分别运行两种根帮助与非法选项，核对中文、标准流和示例位置，估算 60、80、120 列下的折行。不会执行帮助中的命令 |
| `tests/daily-help.json` | 人工核对的三十条根帮助首例 | 作为 daily-help.py 的 --plan 输入 | 只匹配帮助原文，示例的效果另由各产品的真实测试验证 |
| `tests/daily-help.Tests.py` | 检查器对照 | Python 标准库 unittest | 核对准备步骤、标题、路径、管道、退出码及格式的正负样例 |
| `tests/daily-examples.Tests.py` | 首例错误与退出码 | `python -B scripts/tests/daily-examples.Tests.py` | 受控夹具，依赖与对应脚本相同 |
| `tests/go-skip-audit.Tests.py` | 丢失证据和分类规则 | `python -B scripts/tests/go-skip-audit.Tests.py` | 受控夹具，依赖与对应脚本相同 |
| `tests/schema-compat.Tests.py` | 兼容性、待复核与反例 | `python -B scripts/tests/schema-compat.Tests.py` | 受控夹具，依赖与对应脚本相同 |
| `tests/version-diff.Tests.py` | 版本来源与差异 | `python -B scripts/tests/version-diff.Tests.py` | 受控夹具，依赖与对应脚本相同 |
| `tests/daily-examples.py` | 帮助首例 | `--bin <目录> --output <新文件>` | 30 款实物、隔离夹具、回环监听 |
| `tests/schema-compat.py` | 跨版机器输出 | `旧版.json 新版.json --json` | [旧版读者约束](../docs/development/schema-compat.md) |
| `tests/go-skip-audit.py` | 跳过复核 | `windows/report.json linux/report.json --json` | [证据分层](../docs/development/skip-audit.md) |
| `tests/linex-path-scale.py` | 清单规模 | `--bin <目录> --output <新目录>` | [百万条清单](../docs/development/linex-path-scale.md) |
| `tests/go-scale.py` | 分桶与目录 | `--bin <目录> --out <新文件>` | [交替对照](../docs/development/go-scale.md) |
| `version-diff.py` | 版本核对 | `--help` | [源码、分发、安装](../docs/development/version-diff.md) |
| `tests/offline-lifecycle.py` | 离仓升级 | `--help` | 私有候选包安装、升级、失败保留与卸载 |
| `tests/resource-baselines.py` | 资源对照 | `--bin <本版> --baseline <上版> --out <新目录>` | 本地 Git、JSON 和文本差异夹具，保留时间、内存及结果 |
| `tests/structured-fuzz.py` | 可复现输入变异 | `--bin <目录>` | 固定种子核对 Git 路径、JSON 指针、配置、快照、NUL 清单、规则、分桶及基准。用 --group added 单验新增四组 |
| `tests/task-chains.py` | 跨工具实际任务 | `--bin <目录>` | 六组任务与上游故障，允许 --group D01 和 --output 新文件，见[组合示例](../docs/user/task-chains.md) |
| `tests/path-pipes.py` | 文件清单管道验收 | `python -B scripts/tests/path-pipes.py --bin <目录>` | 9 款工具、Git、Bash 与 PowerShell 7.4+，含 Linex、Encx、Headx 的 NUL 清单，见[真实管道](../docs/development/path-pipes.md) |
| `tests/output-schemas.py` | 机器输出验收 | `python -B scripts/tests/output-schemas.py --bin <目录>` | Python、jsonschema 4.x 和指定实物，见[契约说明](../docs/development/output-schemas.md) |
| `tests/cli-versions.py` | 本地版本验收 | [开发入口](../docs/development/cli-versions.md) | 核对 Go、C++ 源码声明及选定的实际程序 |
| `tests/urlx-completion.py` | 专项验收 | Urlx 补全消费测试调用 | Linux、Zsh 和 PTY，加载脚本并实际按 Tab |
| `tests/dotnet-terminal-contract.py` | 专项验收 | f03-final-console.py调用；标准流批次给出人工入口 | Windows/Python/私有控制台/指定只读工具；--diagnose不等于验收通过 |
| `tests/driftx-completion.py` | 专项验收 | 未发现自动调用；顶部argparse人工入口 | Linux/Python/PTY/Zsh；真实Tab，不执行待补全命令 |
| `tests/encx-acceptance.py` | 专项验收 | encx设计给出--repo/--exe/--logs命令；调用encx-completion.ps1 | Python/指定实物；自建文件/进程/双流；Linux可传故障注入库 |
| `tests/encx-atomic-acceptance.py` | 专项验收 | 未发现自动调用；顶部argparse人工入口 | Python/指定实物；自建源/目标与旁侧文件保全 |
| `tests/encx-completion.ps1` | 被调验收脚本 | encx-acceptance.py构造pwsh命令调用 | PowerShell/指定Encx；只在临时会话注册TabExpansion2补全 |
| `tests/encx-consumers.py` | 专项验收 | encx设计给出--artifacts/--logs/--zsh-root命令 | Linux/Python/Bash/Zsh/man/groff；私有工件消费/PTY |
| `tests/encx-faults.c` | 测试夹具源码 | encx设计记录构建为--fault-library；非产品链接 | Linux/C编译器/dlopen；仅明确自建目标的rename/read故障注入 |
| `tests/f03-final-console.py` | 历史专项验收 | 20261130-f03-final-console批次给出--repo/--run/--pwsh；调用dotnet-terminal-contract.py | Windows/Python/保全原件；私有屏幕/UTF8字节/模式验证 |
| `tests/f15-seven-archive.py` | 历史专项归档 | 证据归档说明/20261130-f15-seven-archive批次给出命令；调用export-evidence.py | Python/明确RUNS七版本；只读原证据，写安全派生摘要/ZIP |
| `tests/gitrecent-aot.py` | 专项验收 | 20261123-gitrecent-r2批次记录复跑；读取同名boundary-helper.cs | Python/.NET/Git/指定AOT；自建Git仓库/受控进程，不改用户Git配置 |
| `tests/gitrecent-boundary-helper.cs` | 测试夹具源码 | gitrecent-aot.py读取并写为私有Program.cs | C#/.NET；合成Git替身，仅测试参数/资源边界 |
| `tests/gitrecent-utf8.Tests.ps1` | 自动.NET测试调用 | Gitrecent.Tests/WindowsUtf8OutputTests.cs调用 | Windows/PowerShell7/指定实物；私有CP936控制台 |
| `tests/gitwhy-aot.py` | 专项验收 | 20261126-gitwhy-terminal-ux批次记录；读取gitwhy-boundary-helper.cs | Python/.NET/Git/指定AOT；自建Git与协议/资源边界 |
| `tests/gitwhy-boundary-helper.cs` | 测试夹具源码 | gitwhy-aot.py读取并写为私有Program.cs | C#/.NET；受控Git替身，不代替真实Git集成 |
| `tests/gitwhy-utf8.Tests.ps1` | 自动.NET测试调用 | Gitwhy.Tests/WindowsUtf8OutputTests.cs调用 | Windows/PowerShell7/指定实物；私有CP936控制台 |
| `tests/kvx-resource-probe.py` | 专项验收 | 20261126-kvx-terminal-ux批次记录人工复验 | Python/指定AOT；自建大输入/原始stdin/Unix终端模式 |
| `tests/linex-aot.Tests.ps1` | 专项验收 | 20261122-linex-verify批次列出-Executable/-RunDirectory | PowerShell7/指定AOT；私有文件、帮助示例与错误矩阵 |
| `tests/logx-resources.Tests.ps1` | 专项验收 | 未发现自动调用；人工-Executable/-BaselineExecutable/-RunDirectory | PowerShell7/指定实物；自建日志/峰值资源测量 |
| `tests/newerx-aot.Tests.ps1` | 专项验收 | 20261123-newerx-r1批次列出-Executable/-RunDirectory | PowerShell7/指定AOT；自建文件/mtime/原始stdin |
| `tests/newerx-utf8.Tests.ps1` | 自动.NET测试调用 | Newerx.Tests/WindowsUtf8OutputTests.cs调用 | Windows/PowerShell7/指定实物；私有CP936控制台 |
| `tests/phase1-risk-probe.py` | 历史诊断 | 第一阶段review给出--encx/--diffline/--logx/--out；phase1-verify仅解析 | Windows/Python/指定历史产物；合成故障/资源观察，不是修复验收 |
| `tests/phase1-verify.py` | 历史诊断核对 | 未发现自动调用；顶部argparse人工入口 | Python/历史诊断目录；要求既定故障复现，产品修复后不能作现行全绿门禁 |
| `tests/prepare-standard-streams-probe.py` | 夹具生成CLI | 20261124-dotnet-terminal批次记录人工命令 | Python/版本化夹具；生成私有.NET Probe源码，后续单独原生publish |
| `tests/proctree-completion-zsh.py` | 专项验收 | 未发现自动调用；顶部argparse人工入口 | Linux/Python/PTY/Zsh；真实Tab/ZLE缓冲区，不执行命令 |
| `tests/proctree-completion.bash` | 专项验收 | 未发现自动调用；人工bash本脚本<补全文件> | Bash/source指定补全工件；仅调用补全函数检查词边界 |
| `tests/proctree-completion.ps1` | 专项验收 | 未发现自动调用；人工-Completion<补全文件> | PowerShell/指定工件；临时注册补全并TabExpansion2 |
| `tests/proctree-output-boundaries.py` | 专项验收 | 未发现自动调用；顶部argparse人工入口 | Python/指定实物；输出断管/最大超时，仅查询自建进程 |
| `tests/proctree-tasks.py` | 专项验收 | 未发现自动调用；顶部argparse人工入口 | Python/指定实物；自建进程，帮助示例/两项任务/错误后恢复 |
| `tests/response-input.Tests.py` | 专项验收 | XUtils.Cli README与T05批次给出参数入口；指定六工具旧/新Native AOT差分及Probe边界 | Python/本平台AOT；全新私有夹具、链接、FIFO与受控持有进程 |
| `tests/release-package.Tests.py` | CI配置间接调用/持续回归 | ci-contract集合与ci.py build调用，ci.Tests.py导入 | Python标准库；合成攻击包/私有事务，非产品跨版验收 |
| `tests/release-setup.Tests.py` | CI配置间接调用/持续回归 | ci-contract与repository集合的release-setup；真实子进程执行管理入口 | Python标准库；合成current/历史/前版及失败保全，不执行合成载荷 |
| `tests/retryx-completion.py` | 专项验收 | 未发现自动调用；顶部argparse人工入口 | Linux/Python/PTY/Zsh；真实Tab，不执行命令 |
| `tests/retryx-history-peak.py` | 专项验收 | 未发现自动调用；顶部argparse人工入口 | Python/指定实物；自建子进程，Windows内核峰值/Linux wait4峰值 |
| `tests/script-catalog.Tests.py` | 持续本地回归 | 本页维护入口；核对Git受跟踪脚本及本页清单 | Python/Git；只读文件集合与调用链源文本 |
| `tests/source-backup.Tests.py` | 持续本地回归 | repository集合source-backup-contract；真实bundle与离源读回 | Python/Git；自建临时仓库，附注/多层/轻量tag、私有ref排除与篡改负例 |
| `tests/smoke-contract.Tests.py` | 持续本地回归 | 本页维护入口；比较冻结基线并启动旧/新PowerShell进程 | Python/PowerShell7/.NET10 SDK；仅全新--run私有仓库/伪产物与日志，非产品验收 |
| `tests/smoke-selected-logx.py` | 专项回归 | 20261130-logx-help批次记录；实际调用smoke.ps1公开参数 | Python/PowerShell/指定真实Logx；复制到独占目录，27PASS及缺产物拒绝 |
| `tests/standard-streams-byte-contract.py` | 合成组件验收 | 标准流说明/20261124-dotnet-terminal批次列出命令 | Python/合成AOT Probe；原始字节、恢复、异步、断管，不冒充产品验收 |
| `tests/standard-streams-order-contract.py` | 专项验收 | XUtils.Cli 顺序写出/Timex 继承原字节；人工 `--probe`/`--timex`/`--out` | Python/指定本平台 AOT Probe 或 Timex；私有 FILE/offset/merged/PIPE，不构建、不访问云端 |
| `tests/test_export_evidence.py` | 持续本地回归 | 证据归档说明列出unittest discover命令；实际黑盒调用导出器 | Python标准库；自建文件/秘密负例/ZIP，不收集真实秘密 |
| `tests/timex-aot.py` | 专项验收 | 未发现自动调用；顶部argparse人工入口 | Python/指定实物；私有命令/资源/终端与采样边界 |
| `tests/timex-command-name.py` | 专项验收 | timex设计记录argv首项同名边界；顶部argparse人工入口 | Python/指定Timex实物与--child既有原生夹具；复制并重命名到私有目录、设置子进程PATH并记录argv；不现场构建子程序 |
| `tests/timex-utf8.Tests.ps1` | 自动.NET测试调用 | Timex.Tests/WindowsUtf8OutputTests.cs调用 | Windows/PowerShell7/指定实物；私有CP936控制台 |
| `tests/version-index.Tests.py` | CI间接调用/持续本地回归 | ci-contract与repository的version-contract调用；导入索引/安装审计 | Python/Git/PowerShell7；真实临时Git负例/source-full边界/安装分类，不执行PATH伪目标 |
| `tests/waitx-completion.py` | 专项验收 | 未发现自动调用；顶部argparse人工入口 | Linux/Python/PTY/Zsh；真实Tab，不执行命令 |
| `tests/windows-console-input-probe.py` | 专项验收 | 20261124-dotnet-terminal批次列出人工入口 | Windows/Python/私有CONIN$与WriteConsoleInputW；Unicode/EOF/Ctrl+C，不改宿主控制台 |
| `tests/xutils-local.Tests.py` | 持续本地回归 | Python 运行，另加 --bundle 指向完整可信分发可测本机 30 工具 | Python 3.11+，合成正负例与临时私有根消费，不执行载荷 |

## smoke 内部片段

| 路径 | 类别 | 调用与维护位置 | 依赖与副作用 |
|---|---|---|---|
| `smoke/tools.ps1` | 内部库/片段 | smoke.ps1 加载；唯一登记 | 继承入口作用域；副作用随入口参数，不能独立运行 |
| `smoke/runtime.ps1` | 内部库/片段 | smoke.ps1 加载；公共定位/构建函数、执行器、表格 | 继承入口作用域；副作用随入口参数，不能独立运行 |
| `smoke/prepare.ps1` | 内部库/片段 | smoke.ps1 加载；前置编码、夹具检查/生成、按登记定位/构建与提示 | 继承入口作用域；副作用随入口参数，不能独立运行 |
| `smoke/fixtures.ps1` | 内部库/片段 | smoke.ps1 加载；共享夹具路径绑定 | 继承入口作用域；副作用随入口参数，不能独立运行 |
| `smoke/report.ps1` | 内部库/片段 | smoke.ps1 加载；汇总、固定JSON写出与原失败退出 | 继承入口作用域；副作用随入口参数，不能独立运行 |
| `smoke/cases/diffline.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 diffline 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/dnsx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 dnsx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/driftx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 driftx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/emptyx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 emptyx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/encx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 encx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/envx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 envx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/exitx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 exitx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/gitrecent.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 gitrecent 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/gitwhy.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 gitwhy 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/hashx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 hashx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/headx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 headx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/jsoncheck.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 jsoncheck 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/kvx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 kvx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/linex.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 linex 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/logx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 logx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/newerx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 newerx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/ownx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 ownx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/pathx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 pathx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/pidofx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 pidofx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/portcheck.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 portcheck 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/proctree.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 proctree 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/recentx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 recentx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/retryx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 retryx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/runx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 runx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/sizex.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 sizex 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/timex.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 timex 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/urlx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 urlx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/waitx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 waitx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/watchfile.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 watchfile 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |
| `smoke/cases/whichx.ps1` | 单工具用例片段 | smoke.ps1 按 tools.ps1 的 CaseOrder 加载；维护 whichx 用例 | 原断言/临时夹具/辅助进程/localhost等副作用保持；依赖所选产物 |

## 关键调用链与历史边界

- `agent-workflow.ps1` 加载 `agent-workflow-closeout.ps1`；后者是库，不是缺少独立 CLI 的废脚本。`version-index.py` 调用 Inspect，`installed-status.py` 导入 version-index，`delivery-evidence.py` 导入 installed-status，`f11-manifest.py` 导入 delivery-evidence。
- `release-package.py` 是 CLI 也是多个分发脚本的库；`binary-dependencies.py` 同样兼具库/CLI。修改其导出函数时要复验调用方，不能只跑 `--help`。
- 五个 `*-utf8.Tests.ps1` 被各自 `.NET tests/<Tool>.Tests/WindowsUtf8OutputTests.cs` 实际调用，属于间接自动测试；并非没有 CI 直接文件名就无人运行。`console-render-probe.py` 被 Newerx 的验收脚本调用，Pathx/Whichx 的历史验收也使用它。
- `rebuild-delivery.py` 与 `f11-manifest.py` 依赖历史版本/路径，是历史补建和整理，不推广为一般构建入口。`phase1-verify.py` 明确要求旧诊断故障被复现，不能纳入当前产品应全绿的门禁。
- T02 的旧 `ArtifactPath/Strict/ReportFile/hash` 方案只保全为设计参考，未迁入现行接口。两份 remediation 历史专项脚本未证明完全被覆盖，继续保全于原归档；去向见 T02历史差异。本次既未恢复旧原型，也未把“现行没有自动调用”解释成可删。

维护本清单时同步新增/移动/删除路径和调用证据，再运行 `script-catalog.Tests.py`。该检查只守护清单完整性与少量关键调用链，不推断弃用、不替代实际门禁或自动把专项接入 CI。

T12扩展既有`tests/version-index.Tests.py`：默认full/versions共享模型、tasks精确/active筛选与白名单、runtime未知/损坏、调用禁止断言及真实UTF8 bytes捕获。沿repository集合version-contract运行，不新增runner；Windows CP936仅测试子进程，静态/脚本证据不认证所有IDE。
