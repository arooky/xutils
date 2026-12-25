# 开发脚本

在仓库根目录运行。示例使用 Python 3.12 及以上版本，Linux 上可将 `python` 换成 `python3`。

| 任务 | 从这里开始 |
| --- | --- |
| 查看工具链版本和路径 | `python -B scripts/dev.py check` |
| 构建一个工具 | `python -B scripts/dev.py build whichx` |
| 测试一个工具 | `python -B scripts/dev.py test whichx` |
| 查看专项检查和所需输入 | `python -B scripts/regression.py list` |
| 准备发行、预览或恢复中断的发布 | [发行步骤](../docs/workflow/distribution.md) |

构建和测试命令加 `--dry-run` 可先检查调用计划。技术栈的准备步骤见[开发导航](../docs/development/README.md)。使用 mise 时见[任务说明](../docs/development/mise.md)。

## 检查根帮助中的第一条示例

准备好本平台可信的三十个程序和它们需要的动态库，放在同一目录，从仓库根运行以下命令。将 `bin` 换成实际目录，输出文件必须尚不存在。

```sh
python -B scripts/tests/daily-help.py --bin bin --plan scripts/tests/daily-help.json --output help-report.json
```

检查器在临时目录调用每个程序的 `-h`、`--help` 和不存在的长选项。报告保留实物指纹、标准输出、错误输出、退出状态，以及清单中指定的命令第一次完整出现的位置。清单按人读帮助时的首例维护，不从帮助里拼接或执行命令。默认目标为前 15 行。显示宽度按常见中文和英文字符宽度估算，不代表所有终端的实际排版。只验证部分工具时可用另存的 JSON 子集。正负对照运行 `python -B scripts/tests/daily-help.Tests.py`。

## 核对实际程序和冒烟结果

先准备 [测试夹具](../samples/) 和本次平台的实物。下面的 `bin` 换成所测目录，报告须写入已有的私有目录，示例假定已创建 `.ci-local`。

```powershell
pwsh -NoProfile -File scripts/smoke.ps1 -Tool whichx -BinariesRoot bin -Json -ReportPath .ci-local/whichx-smoke.json
```

- `-BinariesRoot` 只读取指定的产品，不能与 `-Build` 同用。缺少产物时不回退到 PATH 或 Debug。部分用例仍会编译自己的辅助程序。需要独立夹具时使用 `-FixturesRoot`，首次可配合 `-Generate`。
- 指定 `-ReportPath` 会拒绝覆盖旧文件。只传 `-Json` 时仍会覆盖 `scripts/smoke-report.json`。完整候选、C++ 严格检查和 Logx 专项分别写入各自的证据目录。
- 运行后逐项核对实际命令、退出码、输出和跳过原因。脚本可在有 SKIP 时退出 0。完整候选要求每个工具的版本用例通过，逐条检查失败并核对汇总。C++ 严格检查拒绝任何 SKIP。其他约定必验项也须逐项通过。
- 用 [工具登记](smoke/tools.ps1) 维护执行顺序，在 `smoke/cases/<tool>.ps1` 修改用例。片段与入口共享夹具、局部变量和结果集合，须在同一作用域加载。保留提前退出检测、原始双流和失败传播。

[结构与进程差分测试](tests/smoke-contract.Tests.py) 以冻结入口为参照，核对每项获准的版本、用例及夹具变更，默认报告仍对照原字段。Watchfile 夹具以一次写入替代先截断再写入，保留原有内容断言和超时。合成差分不能替代真实平台验收。

```sh
python -B scripts/tests/smoke-contract.Tests.py --run .ci-local/smoke-contract-01
```

## .NET 工具链入口

[工具链说明](../docs/development/dotnet-toolchain.md)介绍如何准备固定版本和恢复缓存。`dotnet-checkout` 使用临时仓库验证检出与构建条件。涉及真实 SDK 的检查须指定已安装的 host 和独立缓存目录。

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
| `delivery.py` | 获取候选、预览和签名 | Linux 或 WSL。`prepare` 联网核对同轮工件并生成预览，正式签名沿用原参数加 `--production`。已有本地工件时按[离线演练](../docs/workflow/distribution.md#仅做离线演练)运行 `preview` |
| `publish.py` | 核验和发布 | `check` 离线核验。`draft` 准备草稿与附件，`finish` 发布，`channels` 部署软件源并核对线上文件后更新 Scoop，`verify` 只读回验。分步操作和中断恢复见[发行步骤](../docs/workflow/distribution.md#审核与正式发布) |
| `channels/privacy.py` | 检查原生文件和重链材料中的开发路径 | 单品打包、本机预览和正式发行均拒绝含开发路径的输入 |
| `tests/privacy.Tests.py` | 验证开发路径检测及发布阻断 | 合成输入 |
| `openssl-runtime-paths.patch`、`tests/build-paths.Tests.py` | 隔离 OpenSSL 默认运行路径，检查原生程序与重链材料的构建配置 | 仅修改构建目录内的端口副本 |
| `channels/reuse.py` | 按受信历史登记复用已发行的同版本单品 | 只用原件，不以相同版本替换内容 |
| `tests/reuse.Tests.py` | 核对同版本复用和异常阻断 | 不发布 |
| `channels/windows.py` | 为 Scoop 生成 ZIP 和 bucket 清单，另存 WinGet 待审清单 | 供 delivery.py 调用，本地生成不会提交外部清单 |
| `channels/linux.py` | 制作 DEB 和签名 APT 仓库 | 供 delivery.py 调用，使用 Linux 打包工具和指定的 GnuPG 环境 |
| `candidate.py` | 供 `delivery.py prepare` 获取和复核原始候选 | 仅授权后读取项目 Actions，测试使用模拟接口 |
| `tests/delivery.Tests.py` | 核对文档链接、上传附件、渠道更新和中断恢复 | 按变更选择，使用临时材料和模拟远端 |
| `tests/windows-channel.Tests.py` | Windows 清单、摘要和许可检查 | 日常 CI，使用临时文件 |
| `tests/linux-channel.Tests.py` | Linux 输入、材料和签名选择检查 | 日常 CI，独立于 APT 实装 |
| `tests/scoop-lifecycle.ps1` | 从本地预览验证 Scoop 生命周期 | Windows PowerShell 7.4+，使用 Scoop 副本与隔离目录 |
| `tests/apt-lifecycle.sh` | 验证 APT 包安装、更新与移除 | 普通 Linux 用户、临时密钥、离线源和用户命名空间 |

## 选择脚本

- 在 [回归清单](regression-checks.json) 中查命令、依赖和超时，或运行 `python -B scripts/regression.py list`。按[测试指南](../docs/development/testing.md)选范围。Go 的 [原生质量检查](../docs/development/go-quality.md) 和 C++ 的 [编译与检测器检查](../docs/development/cpp-quality.md) 有各自的平台前提。
- [版本索引](../docs/workflow/version-index.md)核对已提交的源码。用 [version-diff.py](../docs/development/version-diff.md) 比较分发与安装记录。采集新快照会运行本机程序，须先确认来源。
- [release-package.py](release-package.py) 同时供打包、候选消费和渠道校验导入。[binary-dependencies.py](binary-dependencies.py) 也供历史升级夹具和增量分发调用。修改共享接口后要覆盖调用者、消费过程和拒绝错误输入的路径。
- .NET 的 `WindowsUtf8OutputTests.cs` 会调用 [tests](tests/) 中相应的 `*-utf8.Tests.ps1`。专项脚本还可能间接调用 `console-render-probe.py`。判断脚本是否仍在使用时，要查项目中的调用方。
- 离线交付来源和恢复演练保留原仓批次信息。`rebuild-delivery.py` 与 `f11-manifest.py` 依赖当时的材料，`phase1-verify.py` 要求复现当时的故障。当前质量检查使用上面的回归清单。
