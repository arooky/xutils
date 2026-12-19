# scripts 用途与维护入口

开发时先看[开发任务与可选 mise](../docs/development/mise.md)。可直接执行 `python -B scripts/dev.py check` 查看工具版本与路径。`build whichx --dry-run` 和 `test whichx --dry-run` 只展开命令。提交与协作见[开发与合入](../docs/workflow/README.md)。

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
| `tests/dev.Tests.py` | 验证项目配置、单品路由、参数和失败退出 | 按变更选择，无需安装 mise 或产品工具链 |
| `delivery.py` | 将已核验的内部候选转换为套件、单品、软件源和审核清单 | Linux 或 WSL，预览写全新目录并使用临时签名，生成过程不上传 |
| `publish.py` | 处理审核后的正式发布 | check 离线核验，draft 部署站点，finish 发布 GitHub Release。日常 CI 不写远端 |
| `channels/privacy.py` | 检查原生文件和重链材料中的开发路径 | 单品打包、本机预览和正式发行均拒绝含开发路径的输入 |
| `tests/privacy.Tests.py` | 验证开发路径检测及发布阻断 | 合成输入 |
| `openssl-runtime-paths.patch`、`tests/build-paths.Tests.py` | 隔离 OpenSSL 默认运行路径，检查原生程序与重链材料的构建配置 | 仅修改构建目录内的端口副本 |
| `channels/reuse.py` | 按受信历史登记复用已发行的同版本单品 | 只用原件，不以相同版本替换内容 |
| `tests/reuse.Tests.py` | 核对同版本复用和异常阻断 | 不发布 |
| `channels/windows.py` | 从 Windows 便携目录生成单品 ZIP、Scoop bucket 及待审 WinGet 清单 | 供 delivery.py 调用，本地生成不会提交外部清单 |
| `channels/linux.py` | 制作 Linux 单品压缩包、Debian 包和签名 APT 仓库 | 供 delivery.py 调用，使用 Linux 打包工具和指定的 GnuPG 环境 |
| `candidate.py` | 下载指定运行的原始候选，正式签名前再核对 | 仅授权后只读访问私仓 Actions，测试使用模拟接口 |
| `tests/delivery.Tests.py` | 检查交付输入和发布边界 | 日常 CI，使用测试材料 |
| `tests/windows-channel.Tests.py` | Windows 清单、摘要和许可检查 | 日常 CI，使用临时文件 |
| `tests/linux-channel.Tests.py` | Linux 输入、材料和签名选择检查 | 日常 CI，独立于 APT 实装 |
| `tests/scoop-lifecycle.ps1` | 从本地预览验证 Scoop 生命周期 | Windows PowerShell 7.4+，使用 Scoop 副本与隔离目录 |
| `tests/apt-lifecycle.sh` | 验证 APT 包安装、更新与移除 | 普通 Linux 用户、临时密钥、离线源和用户命名空间 |

## 选择脚本

- [回归检查](../docs/development/testing.md)说明如何按改动范围选择测试。运行 `python scripts/regression.py list` 查询可用检查，命令、前提和超时由 [regression-checks.json](regression-checks.json) 管理。
- [版本索引](../docs/workflow/version-index.md)直接核对提交里的产品版本和标签。[安装差异](../docs/development/version-diff.md)比较实际文件与发行清单。
- 测试集中在 [tests](tests/)。多个 PowerShell UTF-8 用例由 .NET 测试调用。修改共享库或编排时要覆盖实际调用方，包括打包、消费和被拒绝的错误输入。
- 历史离线包与源码备份的复核方法见来源说明与恢复说明。早期诊断和补建脚本只适用于对应版本。
