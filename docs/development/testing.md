# 本地持续回归

从仓库根运行下列命令。将运行结果写入 `.ci-local/` 或仓库外的独立目录。提交测试用例和预期结果，不提交实测日志、验收报告或本机路径。入口使用 Python 3.12+，执行阶段还需要 Git。Windows 使用 `python`，Linux 可换为 `python3`。请选用本机原生 PowerShell 7，WSL 中用 Linux Git 能正常读取的 clone。完整版本检查需要本地 `master`、产品标签及历史提交；无需访问项目 Actions。

```text
python scripts/regression.py list
python scripts/regression.py list --profiles
python scripts/regression.py run --profile local-cli --evidence .ci-local/versions-01
python scripts/regression.py run --profile local-interfaces --input products=/path/to/bin --evidence .ci-local/interfaces-01
python scripts/regression.py run --check resource-baselines --input products=/path/to/bin --input baseline=/path/to/previous --evidence .ci-local/resources-01
python scripts/regression.py run --check directory-scale --input products=/path/to/bin --input baseline=/path/to/previous --evidence .ci-local/directories-01
python scripts/regression.py plan --check version-source skills-mirror
python scripts/regression.py plan --profile cpp
python scripts/regression.py plan --profile dotnet
python scripts/regression.py run --check version-source skills-mirror --evidence .ci-local/source-01
python scripts/regression.py verify --evidence .ci-local/source-01
```

`directory-scale` 是可单独运行的目录对照。两个目录各提供 Sizex、Emptyx、Linex 的同平台旧新程序，Linux 需有 GNU `/usr/bin/time`。它在新证据目录下临时创建 5 万个同级文件、空目录和多层小文件，交替执行三轮。Sizex 对照单路和四路并发，Emptyx 校验全部空项，Linex 分别只统计 txt 文件和完整输出所有文件明细。夹具生成和删除不计入各程序耗时。按预先设定的内容检查逻辑字节、空项、行数和结果顺序，再对照两版完整结果。原始双流、样本、程序摘要和计量方法保存在 `directory-scale/measure`。峰值为每轮整个进程的工作集或最大 RSS，耗时含启动和输出。比较同机同配置的中位数并检查各轮离散程度，不能由单次波动推断提速。硬链接、权限错误和扫描时目录变化另用单品专项核实。

新克隆用上面的 `version-source` 检查已提交的源码和设计。文档按[规范 §6](../conventions.md#6-测试)审阅。涉及发行文档生成时，用 `python scripts/regression.py run --check delivery --evidence .ci-local/docs-01` 核对生成结果。

`repository` 包含默认执行 `full` 的 `version-index`。具备完整历史、本地 master 和受信的产品附注标签后，再按需选择整个集合或单项检查。缺少标签时按[版本索引](../workflow/version-index.md)核实，不要为通过检查补造标签。

```text
python scripts/regression.py run --profile repository --evidence .ci-local/repository-01
python scripts/regression.py run --check version-index --evidence .ci-local/tags-01
```

`list` 列出每项适用平台、输入、命令和触发建议。`plan` 展开所选 argv，允许预览尚未提供的输入。这两个操作只读登记文件。按改动选择一项或多项 ID，`run` 按参数顺序串行执行，遇子检查失败仍收集其余结果。每次使用新目录，已存在的目录会被拒绝。建议选择仓库外或已忽略的 `.ci-local` 目录，以便需要干净树的原生检查正常工作。

## 应验集合与边界

`--profile` 声明改动涉及的范围，可选多个集合。单独使用时按登记顺序运行本平台必需项；和 `--check` 合用时只运行显式 ID，适合诊断，但遗漏必需项时退出非零。`plan --profile` 返回展开命令与应验/遗漏/不适用清单，预览不表示已验收。未知/重复/空集合、集合没有本平台适用项均拒绝。不同集合引用同一检查时只运行一次。不自动猜测 Git 改动或忽略外部专项。

| 集合 | 明确适用的改动 | 必需范围与额外责任 |
|---|---|---|
| repository | 仓库索引、回归入口、工作流与基础脚本 | 核对源码和附注标签、镜像、安装事务、.NET 准备与 Git 检出、Go 解析、回归入口、C++ 驱动。产品构建另验 |
| dotnet | .NET 产品源码检出属性、公共构建输入、版本生成或工具链策略 | 真实 Git 检出与合成工程的 SDK 生成/增量/配置拒绝；显式提供固定 SDK host 和已存在的任务缓存目录，两平台各跑。不等于完整 solution、产品 AOT、smoke 或发布认证 |
| go | Go 源码、依赖、测试或质量门禁 | Go 解析与本平台原生 test/vet/race/漏洞扫描；两平台各跑。受影响产品的优化实物、smoke、终端、补全和分发另按产品契约验收 |
| cpp | C++ 源码、依赖、测试、构建或质量驱动 | 驱动自检、普通 Debug/Release 完整 CTest；Release 的原 Hashx 预算与七工具严格 smoke；Linux 另含 ASan+UBSan 和吞错父进程负控制。Windows sanitizer 不计作已覆盖 |
| urlx-fuzz | 对 Urlx 运行限时模糊测试 | 两个平台分别在干净工作树上使用固定版本的 Go 和独占缓存。`urlx-fuzz-native` 执行实际变异，`repository` 中的 `urlx-fuzz-contract` 只检查脚本行为。预算、失败样本和重放见[专项说明](urlx-fuzz.md) |
| ci-contract | 候选或公共编排修改 | 版本、打包、篡改、路由、来源和渠道的工程回归。日常按依赖选取子集，见[检查范围](../workflow/ci.md) |

共享组件按实际调用者扩展验收：Go `cliio` 改动除全模块门禁，还检查实际引用产品的失败/取消/退出映射；C++ 构建/依赖影响七工具，按本集合全量构建，产品专项仍按各自设计；.NET 标准流/响应文件改动须完整 solution、适用 AOT 与所有实际调用方专项，这些外部实物检查需分别运行。发布仍按规范 §11.2 核对来源、许可、安装/升级/回退；任何集合通过都不自动完成发布。

| 检查 ID | 何时选择 | 实际证据 |
|---|---|---|
| version-index | 修改版本来源或标签解析 | 当前 SHA 的 30 工具与附注标签 |
| version-source、version-contract | 日常 CI 或源码/设计/备用声明版本改动 | source显式校验当前30工具且不认证tag/交付；后者保留真实临时Git负例并验证source/full边界，默认完整version-index门禁不变 |
| skills-mirror | 修改六个技能或其生成镜像 | 默认只读的镜像一致性检查 |
| daily-help-contract、daily-examples-contract、go-skip-audit-contract | 修改帮助检查器、首例执行器、首例清单或 Go 跳过审计 | 使用合成文本、进程结果和临时证据的自测；纳入 repository 与 ci-contract，不替代产品实跑 |
| delivery、candidate、windows-channel、linux-channel、privacy | 修改渠道、公开材料或发行输入 | 本地核对来源、摘要、签名、同版本复用、发行重试及开发路径。Scoop 与 APT 的[实物升级验收](../workflow/distribution.md#隔离验证)另做 |
| release-package | 修改离线包、安装或回滚事务 | 自建归档和安装目录中的安全回归 |
| release-setup | 修改离线 setup 或唯一 current 选择 | 合成可信索引、历史/前版误选、真实管理子进程及失败保全；不代替30工具实物消费 |
| dotnet-preparation | 修改 SDK、审计或缓存准备策略 | 模拟 SDK、临时缓存与子进程。Windows 普通用户需要可创建测试目录链接的环境 |
| dotnet-checkout | 修改 Git 属性、.NET 行尾输入或日常契约集合 | 真实 core.autocrlf=false/true 检出，逐字节保护源码 LF、CRLF/二进制和坏编码夹具；仅需 Git，不调用 SDK |
| dotnet-build | 修改 .NET 公共构建输入、版本生成或固定工具链策略 | 显式固定 SDK 的真实生成、增量和无效配置；验证实际 SDK/runtime，保持审计 true/all/low。缺 host/缓存记 missing 并非零，SDK/配置/断言失败记 failed 并传播；不自动准备 SDK |
| go-parser | 修改 Go 测试事件或漏洞分级 | 合成事件与失败传播的解析检查 |
| go-native | 修改 Go 源码、依赖或测试 | 选定原生平台上的完整质量门禁，需要显式输入及官方依赖/漏洞服务 |
| runner-contract、cpp-contract | 修改统一入口/策略或 C++ 驱动 | 使用真实子进程及 CTest 合成仓库的契约检查，C++ 自检需要 CMake/CTest |
| cpp-debug、cpp-release、cpp-sanitizers | 修改 C++ 源码、依赖、测试或构建 | 当前平台真实构建；最后一项仅 Linux。显式传入构建根、依赖目录和 Bash，见下方 |

## 结果与扩展

技能镜像由同一维护源生成，可逐文件自动比较。修改规范时还需按 §15 检查 Cursor 和 Qoder 的规则摘要。脚本只比较两个编辑器各自的六个技能目录。

`report.json` 记录开始前的 Git SHA、脏树状态、平台、执行顺序、每项实际 argv、原始退出码与六类计数。各 ID 子目录含 `stdout.bin`、`stderr.bin`；有登记子报告的通过项还记录结果文件和 SHA256。汇总 SHA256 另存 `report.sha256`。`verify` 读回汇总与已登记原件并重新计算哈希。保留失败轮次，复验另选新目录。

schema 3 另保存原字节 `catalog.json` 及 hash、显式选择、profile、应验集合、不适用原因、遗漏项和覆盖状态。`complete` 只表示所声明集合在本次平台的必需项都通过；`incomplete` 包括遗漏/缺前提/失败；只按 ID 运行标为 `unscoped`。`verify` 从快照重新推导集合并核对整张结果表，不能删掉 required/selected/结果行来冒充完整。它同时重读子报告成功字段；声明原件清单的 C++ 报告还核对源码 SHA 和每个原件。hash 用于发现证据变动，不提供外部签名认证。schema 1/2 仍可复查，但明确标为 `legacy-selection-only`，不会获得新集合完整认证。

| 状态 | 判据 |
|---|---|
| passed | 已实际执行、退出 0、声明的结果文件通过检查 |
| failed | 子进程非零、启动/清理或结果校验失败。子报告无效时仍记录子进程的真实退出码 |
| timeout | 超出登记时间，终止本次进程组或 Windows Job。没有自然退出码时写 null |
| missing | 选中检查缺少命令、外部文件或所需目录 |
| inapplicable | 选中检查不适用于本平台 |
| not-run | 已登记但本次未选，单列计数 |

运行与复查仅在所有选中项通过且声明集合没有缺项时返回 0；集合预期不适用项单列，不伪造 passed；调用者显式选择不适用检查仍非零。未知/空集合、配置、报告、哈希异常均返回非零。JSON 结果写 stdout，运行进度与错误写 stderr。子检查内部的 SKIP、Go 公告层级和产品边界以原始报告为准；仅运行 go-parser 不会刷新真实扫描结论。

新增可持续检查时，在[静态登记表](../../scripts/regression-checks.json)添加唯一 ID，填写用途、适用平台、前提、工具、输入类型、argv、触发建议、有界超时与结果契约，并明确哪些 profile 必须引用。默认日志在每个 ID 的证据子目录。`{python}` 使用当前解释器，`{evidence}` 展开为该检查的独占目录，具名输入通过 `--input 名称=路径` 传入，目录输入可附安全相对后缀。`result` 可声明相对 JSON 文件、成功字段及预期标量；`manifest: true` 要求子报告同时含本次源码 `sha` 和非空 `files` 相对原件/hash。选择能用退出码和证据明确判断结果的现有脚本；保留其原有验收条件。修改入口后运行 `python scripts/tests/regression.Tests.py`。

## 实物与原生验收

以下命令中的尖括号替换为本次路径。显式指定工具链、实物和新证据位置。私存完整提交号、平台、配置、工作目录、实际命令、stdout、stderr、原进程退出码及产物路径和 SHA-256。PowerShell 及时读取 `$LASTEXITCODE`，Bash 管道逐段取 `PIPESTATUS`，避免末端成功掩盖上游失败。复用时保留原提交和摘要，说明输入、平台和检查为何等价。失败原件与复验结果分别保留。

在实际运行专项的环境中，按需使用[本机预检](../../scripts/tests/native-preflight.py)（Python 3.12+）。每次只查一项。结果以退出码和 UTF-8 JSON 的 `ok` 为准。退出 0 表示该前提已确认，1 表示检查失败，2 表示用法错误。预检不会安装依赖或修改系统配置。

- Windows 运行 `python -B scripts/tests/native-preflight.py --cross-drive`。检查系统临时目录所在盘和另一个可切换的本地固定卷，比较卷标识，排除同卷别名。只切换子进程目录，不枚举卷内文件。Whichx 仍须在测试报告中核对 `Resolve_Relative_CrossDrive_Null` 确实通过。没有可用卷时该用例列为跳过。
- Linux 运行 `python3 -B scripts/tests/native-preflight.py --zsh zsh`。末项可换成实际消费补全的程序路径。预检用 `-f` 执行临时脚本，沿用当前 `FPATH`，实际加载 `zsh/complete` 与 `compinit` 并检查补全注册。缺模块或函数目录时先核对私有 Zsh 的模块路径及 `FPATH`。即使退出 0，若子进程有诊断或缺少预期结果也会失败。产品脚本的补全候选和真实终端交互另验。

预检脚本的独立回归用 `python -B scripts/tests/native-preflight.Tests.py`，Linux 用 `python3`。

- **.NET 全栈和发布**。先运行 `python scripts/dotnet-toolchain.py --work <任务缓存> prepare`，再运行 `python scripts/dotnet-toolchain.py --work <任务缓存> run -- test xutils-dotnet/XUtils.slnx -c Release`。单工具另用同一入口执行 `run -- publish <项目.csproj> -c Release -r <本机RID> -p:PublishAot=true -o <产物目录>`。需要目标平台编译器、固定 SDK/runtime、官方依赖恢复与审计。[.NET 准备与恢复](dotnet-toolchain.md)
- **.NET 构建输入专项**。复用可用的固定 SDK，缺 SDK 时显式执行上述 prepare；预先创建本任务独占缓存父目录，再运行 `python scripts/regression.py run --profile dotnet --input dotnet=<固定SDK-host> --input dotnet-cache=<任务缓存目录> --evidence <新证据目录>`，随后 `verify --evidence <同目录>`。每次只在缓存父目录下创建并清理独占缓存；原始构建日志归档在证据目录。单独 `--check dotnet-checkout` 仅验证检出；该 ID 的通过不能代替 dotnet 集合。原脚本 `--dotnet <host>` 追加模式继续可用，`--sdk-only` 缺 host 必须拒绝。
- **Go 全模块**。选用与策略匹配的原生 Go、govulncheck、C 编译器，准备任务专属缓存目录，然后运行 `python scripts/regression.py run --check go-native --input go=<Go路径> --input govulncheck=<扫描器路径> --input cc=<编译器路径> --input cache=<任务缓存目录> --evidence <新目录>`。内层脚本执行全模块 test/vet、适用 race 与三组漏洞扫描；另行执行真实负控制时，向 `python scripts/tests/go-quality.Tests.py` 同时传入 `--go`、`--govulncheck`、`--cc`、`--cache`、`--output` 五个路径。[Go 原生门禁与覆盖边界](go-quality.md)
- **C++ 全栈**。按 [C++ 准备说明](cpp-quality.md)进入本机编译器环境，设置本子进程 `VCPKG_ROOT` 和私有缓存。预先建立独占构建根与依赖目录，执行 `python scripts/regression.py run --profile cpp --input cpp-build=<构建根> --input cpp-deps=<依赖目录> --input bash=<本平台Bash可执行文件> --evidence <新证据目录>`。各配置自动使用不同子目录；不跨平台或编译器复用构建树。Windows Bash 可来自 Git for Windows，Linux 使用原生 Bash。每项保存质量子报告、完整 CTest 和原件 hash，Release 追加七工具 smoke，Linux 追加完整检测构建。[仓库 preset](../../xutils-cpp/CMakePresets.json)
- **发布产物 smoke**。对本平台完整产物目录和独立夹具运行 `pwsh scripts/smoke.ps1 -Tool all -BinariesRoot <产物根> -FixturesRoot <夹具目录> -Generate -Json -ReportPath <新报告文件>`。报告父目录须已存在，每轮使用新文件。仅调整 smoke 结构时，差分回归另跑 `python scripts/tests/smoke-contract.Tests.py --run <新目录>`，需要 Git 历史、PowerShell 7 与 .NET 10 SDK。[smoke 参数与产物布局](../../scripts/README.md)
- **产品专项与真实终端**。例如 `python scripts/tests/encx-acceptance.py --repo <仓库> --exe <本平台Encx> --logs <新日志目录>`；Linux 故障注入另传 `--fault-library <本次夹具库>`。Windows 经典控制台使用 `python scripts/tests/dotnet-terminal-contract.py --config <用例JSON> --pwsh <pwsh.exe> --out <新目录>`，配置需含 artifacts、实物 path/tool 与各 case 的 args/channel/contains/exit_code。使用普通用户本地控制台会话；诊断选项另作故障取证。各产品的 AOT、PTY、补全与资源验收按产品设计及清单选入口。[专项脚本清单](../../scripts/README.md)

### 跨工具手册示例

将对应的本机程序放入同一目录。各行可以单独运行，只需准备该行列出的工具。

| 要核对的结论 | 程序 | 在仓库根运行 |
| --- | --- | --- |
| [退出状态与参数边界](execution-boundaries.md#代表用例) | exitx、retryx、runx、timex | `python -B scripts/tests/process-results.py --bin ./bin` |
| [路径在交接后能否复用](path-pipes.md) | recentx、emptyx、sizex、encx、pathx | `python -B scripts/tests/path-reuse.py --bin ./bin` |
| [行比较和字节摘要](../user/tools/diffline.md#末尾换行和额外空行) | diffline、hashx | `python -B scripts/tests/line-byte-comparison.py --bin ./bin` |

### 核实 smoke 报告

只传 `-Json` 时仍会写入固定的 `scripts/smoke-report.json`。运行前另存要留的旧文件，结束后立即保存新报告。提前退出可能没有新报告，先核对生成时间、工具、实物和夹具路径，避免误用上一轮结果。

逐项对照预期用例和 `cases` 中的命令、退出码、双流及状态。脚本退出 0 仍可能包含 SKIP。必需用例缺失、失败或跳过都须查明原因并补验通过。非必需的跳过项单列原因和未覆盖范围。

## 本地接口回归

上例的实物目录按平台准备。接口集合使用[全部 30 款机器输出](output-schemas.md)涉及的程序与运行库。另备 Git、Bash、PowerShell 7.4+、支持 Draft 2020-12 的 jsonschema 4.x，并为帮助首例保留本机端口 8080。详见[文件管道](path-pipes.md)、[六组任务](../user/task-chains.md)和[首例验收](task-coverage.md)。每次使用新证据目录。临时回环监听用于核对自己的 PID，不对外连接。固定种子变异同时检查可预期结果和错误边界。资源对照单独选择，目录中的 Gitrecent、Jsoncheck、Diffline 各放对应平台的新旧版。查看报告时按平台区分权限跳过与通过。手工指定的本地集合不加入云端任务。
