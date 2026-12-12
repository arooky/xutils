# F11 离线分发包与隔离消费

当前交付入口为日常使用更新。`RUNS/20261212-daily-ux/bundle-01/` 有 202 个包，含 60 个当前包、6 份历史夹具、60 个本次前版和 76 个继承前版。三十个工具各有两份新实物。上轮 142 个 ZIP 均保留原始字节。

本轮双平台使用随包 `release-package.py` 执行 setup、status 和 rollback。20261212 稳定化的 142 包、20261210 的 122 包与 20261202 的 100 包目录保持只读。使用后者须另取新版管理器，见安装入口任务。用户步骤见[安装说明](../user/install.md)。

Windows x64、Linux x64 各提供 30 个独立的当前 ZIP。统一索引、校验与安装脚本和中文入口随包提供。个人安装另按本批记录核对。本批未覆盖 macOS，未修改持久 PATH，未推送远端。

项目经用户明确授权采用 MIT，版权署名 `2026 xutils contributors`，标准法律文本保留英文。项目许可不替代第三方许可。第三方来源矩阵记录实际版本、原文 hash、正式来源及判据；系统与依赖矩阵逐 60 份实物记录链接形态、系统库、ABI 和有证支持范围。

## 交付结构和身份

分发目录含 `README.zh-CN.md`、`LICENSE`、`release-package.py`、`consume-distribution.py`、`index.json`、`SHA256SUMS`、`packages/`、`historical-upgrade-fixtures/`、`delta-upgrades.json` 与 `previous-packages/`。只有 60 个当前包参与安装选择。每个前版必须与对应当前包的工具和平台一致，版本严格更早，路径精确匹配身份。

每个包的 `manifest.json` 为 format=2，绑定工具、三段版本、目标平台、**实际构建提交**、产品标签及标签提交、原实物 hash、主程序名称和全有效载荷的大小/hash。全部原实物保留原字节；未把产品标签提交冒充构建提交。`provenance.json` 附前轮来源清单 hash、原始来源类型、必要原证据指纹和原等价规则；原始本机路径、token、详细日志不随包。校验和是完整性检查，不提供发布者签名认证，索引和校验器须来自可信渠道。

每包另含项目 `LICENSE`、中文说明、`dependencies.json`、`third-party.json` 和许可原文。Windows 版 Watchfile 和 Hashx 各自携带本次导入的 `libcrypto-3-x64.dll`，实物指纹相同。Hashx 还随附 `blake3.dll` 和 `sqlite3.dll`。Encx 随附 `iconv-2.dll` 及 LGPL 重链材料。

## 支持基线与必要条件

本批声明支持基线限定为实际验收环境：Windows 11 x64 build 26300；Ubuntu 26.04 x86_64、WSL2 Linux 6.18.58.1、glibc 2.43。不是宣称这些是程序理论最早可运行版本，也不声称所有更早或更晚系统通过。其他系统应在独立目录验证后再自行采用。

矩阵按原实物记录 PE 导入、ELF NEEDED 与符号版本。PE 的系统版本字段不能证明全部动态 API 均可用。Linux ELF 的符号下限仅为必要条件。逐包依赖、导入符号和 ABI 以包内材料为准。

七个 C++ 工具的 Windows 当前版本均需 MSVC v14 x64 动态运行库。已验收的基线为 `14.51.36247.0`。由用户按官方渠道预装符合基线的运行库。Windows UCRT/API-set 由系统提供，包内不附系统 DLL。

Go 逐件使用 `go version -m` 记录工具链、模块和 CGO。Driftx 0.8.0 采用 Go 1.27.5、pflag v1.0.10、x/sys v0.50.0，双平台 CGO_ENABLED=0。Emptyx 0.4.4 的 Linux 实物仍依赖 libc。NativeAOT 无需托管 .NET 运行时，系统库前提见各包。安装器只读预检关键 Windows 运行库及 Linux 系统库与必要符号。

## 许可闭包

.NET 真实实物均内嵌 runtime `10.0.15+8e0f8ed2312954727f8919d7d1c2f78b483b4ee7`；分别携带 Windows/Linux 原 runtime pack 的 LICENSE 和 THIRD-PARTY-NOTICES。两平台文本规范化后相同，但原件行尾不同，未用 Windows 文件冒充 Linux 来源。System.CommandLine 2.0.10、Kvx 的 YamlDotNet 18.1.0 按实际 NuGet nuspec 对应源码提交取许可。

Go 按实际工具链、模块版本及校验和绑定原始许可。C++ 按构建提交的 vcpkg 清单、锁定基线、安装前缀状态与版本头、实际链接记录核对。Hashx 的 Linux 版 BLAKE3 与 SQLite 许可原文跟原材料仅有换行差异，保留各平台实际字节和独立指纹。

Windows Encx 动态使用 GNU libiconv 1.18#3，按 LGPL 2.1 分发。Linux 版使用系统 libc 内置 iconv。Windows 的 `relink/` 提供上游源码、实际三个补丁与端口配方、构建提交对应的 C++ 源码、原对象与实际导入库、重链入口及修改和调试说明。原链接使用 `charset.lib`，运行时未导入 charset DLL。原对象重链后验证了版本和 Shift-JIS 日文到 UTF-8 的实际字节转换。重链结果独立保留，分发使用原受验实物。旧版静态包保持原布局。

原二进制与必要重链对象含编译器嵌入的工程/PDB/依赖源码诊断路径；这是已分类披露的原实物属性。本轮不改写其字节，不声称全包零构建路径。公开清单和说明不含开发机原始日志或凭据。

## 安全校验与私有安装

`release-package.py verify` 校验时不执行载荷，拒绝重复 JSON 键、缺件、大小/hash 不符、大小写冲突/重复路径、路径穿越/绝对路径/Windows ADS/保留设备名、链接/目录/特殊文件/加密成员、错误主程序平台魔数和身份。包内有效载荷采用显式允许列表；Watchfile 必需 DLL、Encx 完整重链材料不得缺失。ZIP 原始/解压大小和成员数量受限。

安装必须显式指定绝对私有根。低层 `install` 要求先 `init`；简化 `setup --bundle ... --tool ... --root ...` 在完整 bundle/包/必要依赖校验通过后，为不存在的根调用同一 init；已有目录必须通过原私有根验证，不自动认领平铺 bin 或任意目录。路径链含符号链接或 Windows junction/reparse 时拒绝。验证保留同一 bytes 快照提取，避免验证后重新打开 ZIP 的替换窗口。每个发布目录保存原 ZIP 快照，并绑定目录内容地址，后续不信任可被编辑的解包清单。

setup 只支持探测到的 Windows/Linux x64，没有手动伪装平台开关。选择只读取可信 format=1 索引 `artifacts`：`historical` 必须是显式布尔值，current 必须为 false 且路径精确为 `packages/<tool>-<version>-<platform>.zip`，同工具/本机平台恰好一项。历史目录、`delta-upgrades.json` 的 previous/retainedPrevious 和额外 ZIP 都不是候选；不比较字符串或猜最高版本。整个目录仍由原 verify_bundle 校验，随后调用原 install/preflight 事务；stdout 输出已校验 current/previous/version/executable/platform 的 JSON，错误沿既有退出1、参数用法错误退出2。

所有工具共用同一安装事务，没有按产品分支的升级实现。发布目录不可变，升级不覆盖旧 EXE；最后原子替换单工具状态文件。升级严格增加版本，同包重复安装幂等；回退验证 previous 完整后切换，允许当前载荷损坏时恢复。previous 损坏时拒绝且状态不变。用户文件位于私有根自有目录中，不放 releases/state。失败保留旧 current；切换前故障可能保留未激活的完整新发布目录，重试可复用。

并发用排他文件锁立即拒绝，不按年龄抢占。异常进程退出可能留下 `.install.lock`；先核实锁内 PID 已结束且没有安装进程，再由使用者处理该私有锁。没有自动清理历史发布目录；仅记录最近两个激活状态，不能声称任意历史版本都可一键回退。并发恶意同用户改写安装根不在文件完整性工具可认证的威胁模型中；安装目录应由使用者控制。

## 构建与复验入口



20261128历史基线材料生成按顺序使用 `prepare-distribution.py`、`finalize-distribution-inputs.py`、`collect-upgrade-fixtures.py`、`build-distribution.py`。参数见各脚本 `--help`；前两者明确接收前轮实物清单、NuGet/Go 缓存、实际 Linux runtime pack、原 C++ 依赖/重链保全证据和官方 vcpkg registry。它们是本批历史实物适配流程，不是宣称已完成新的远端 CI/CD。以后产生新版本时，须给对应新实物和依赖来源，不直接套用本批版本。

完整性与消费均可只用分发目录运行，Python 3.11 以上、无需 pip：

```text
python <本轮可信管理脚本> setup --bundle <分发目录> --tool <工具> --root <私有根绝对路径>
python release-package.py verify <包路径> --tool <工具> --version <版本> --sha256 <可信索引包hash>
python release-package.py init --root <全新私有根绝对路径>
python release-package.py install <包路径> --root <私有根绝对路径> --tool <工具> --version <版本> --sha256 <可信索引包hash>
python release-package.py status --root <私有根绝对路径> --tool <工具>
python release-package.py rollback --root <私有根绝对路径> --tool <工具>
python consume-distribution.py --bundle <分发目录绝对路径> --manager <分发目录绝对路径>/release-package.py --work <全新验收目录绝对路径> --output <报告绝对路径>
python <本轮consume-distribution.py> --bundle <冻结分发目录> --manager <本轮可信release-package.py> --work <全新离仓验收目录> --output <报告绝对路径>
```

Linux 通常用 `python3`。消费脚本复制完整分发目录到仓库外任务私有目录，所有程序按安装后的绝对路径执行，PATH 设为带陷阱的私有目录；version/help/固定 JSON 探针不执行业务网络或用户数据操作。Gitwhy 使用缺 path 的 `--json` 用法错误路径；“不存在文件”会先识别 Git 仓库，不能作为无外部命令探针，此根因已同时修正旧审计脚本。

可选 `--manager` 将可信管理脚本复制到离仓目录的独立 `manager/`。仓库新版消费脚本对同版管理器与支持的索引先全验分发目录，再通过 `setup` 验证首次安装、首次重复安装、三栈历史代表及首次差量升级。其余安装调用真实 `install`，指定首验确认的当前包、版本和 SHA-256。每次调用检查索引、校验和清单及管理脚本，最后再次全验分发目录。30 个工具仍逐一安装和重复安装，按 `status` 取得实物路径，真实旧包逐一升级并在私有目录回退，保留故障注入、身份负例和子进程双流。

若要逐次核验 `setup` 的选包过程，给上面的 `--manager` 命令追加 `--full-setup`。管理脚本哈希不同或旧格式缺少相关接口时也逐次运行 `setup`。报告的 `manager.mode`、`setupCalls`、`installCalls` 和 `finalBundleVerified` 记录实际路径、次数及末次全验结果。省略 `--manager` 时仍直接使用随包安装库。已封存的分发目录保留原有脚本和构建身份，复核旧包时可从仓库根运行 `python -B scripts/consume-distribution.py` 并传入上述参数。
