# F11 离线分发包与隔离消费

当前交付入口为20261210最新.NET补丁差量批次：`RUNS/20261210-dotnet-delta-distribution/bundle-01/`及`materials-01/`。固定30工具两平台60个current，另有6个三栈历史夹具、22个本批真实前版及34个继承前版，共122包。仅封装11个.NET工具的22份已验原生AOT新原件；38未变current与6历史夹具直接复用原ZIP，全部前版保持原字节。产品首次预算、条件SKIP与原构建SHA保留，分发消费不冒称重建产品。

新bundle随附可信 `release-package.py setup` 与消费脚本；双平台明确通过该bundle内管理器执行setup/status/rollback。20261202旧100包目录、脚本、索引和SHA256SUMS保持只读；它的setup须使用另行取得的新版管理器，历史说明见安装入口任务。面向用户的步骤见[安装说明](../user/install.md)。

本轮交付 Windows x64、Linux x64 各 30 个独立 ZIP，以及统一索引、Python 标准库校验/私有安装器和中文入口。不包含 macOS，不扩展 CI/CD，不更新本机安装、持久 PATH 或产品版本，不推送远端。

项目经用户明确授权采用 MIT，版权署名 `2026 xutils contributors`，标准法律文本保留英文。项目许可不替代第三方许可。第三方来源矩阵记录实际版本、原文 hash、正式来源及判据；系统与依赖矩阵逐 60 份实物记录链接形态、系统库、ABI 和有证支持范围。

## 交付结构和身份

分发目录含 `README.zh-CN.md`、`LICENSE`、`release-package.py`、`consume-distribution.py`、`index.json`、`SHA256SUMS`、`packages/`、`historical-upgrade-fixtures/`、`delta-upgrades.json`与`previous-packages/`。历史夹具仅有三栈六份真实旧版，不与60个推荐current混算；本批22个前版与34个继承前版同样单列。继承前版必须属于current的同工具/平台且版本严格更早，路径精确匹配其身份，不能把任意额外工具或未来版包装成历史材料。

每个包的 `manifest.json` 为 format=2，绑定工具、三段版本、目标平台、**实际构建提交**、产品标签及标签提交、原实物 hash、主程序名称和全有效载荷的大小/hash。全部原实物保留原字节；未把产品标签提交冒充构建提交。`provenance.json` 附前轮来源清单 hash、原始来源类型、必要原证据指纹和原等价规则；原始本机路径、token、详细日志不随包。校验和是完整性检查，不提供发布者签名认证，索引和校验器须来自可信渠道。

每包另含项目 `LICENSE`、中文说明、`dependencies.json`、`third-party.json` 和所需许可原文。Windows Watchfile 附原发布归档中 hash 绑定的 OpenSSL DLL。Windows Encx 另附 LGPL 重链材料。

## 支持基线与必要条件

本批声明支持基线限定为实际验收环境：Windows 11 x64 build 26300；Ubuntu 26.04 x86_64、WSL2 Linux 6.18.58.1、glibc 2.43。不是宣称这些是程序理论最早可运行版本，也不声称所有更早或更晚系统通过。其他系统应在独立目录验证后再自行采用。

逐实物的 PE 导入和 ELF NEEDED/版本符号取自真实文件。PE 的 OS/subsystem 标头不是所有动态 API 的最低 Windows 版本证明。Linux ELF 符号下限也不是旧发行版验收：本批 NativeAOT 为 GLIBC 2.34；C++ 为 GLIBC 2.38、CXXABI 1.3.15，GLIBCXX 多为 3.4.32、Headx 为 3.4.34。各包详情优先于此概述。

Ownx、Pidofx、Watchfile 的 Windows 原件需要 MSVC v14 x64 动态运行库。本批已验收的前置版本为 `14.51.36247.0`，使用不低于该基线的官方运行库；本任务不安装系统组件、不从开发机复制系统 DLL。其余早期 C++ 原件主要静态 CRT，不能把此结论套到三个动态 CRT 工具。Windows UCRT/API-set 由系统提供。

Go依每份实际实物`go version -m`记录工具链、模块与CGO。当前Emptyx0.4.4 Linux为CGO_ENABLED=1、依赖libc/GLIBC2.34；Logx0.11.3及本批六个新Go Linux原件均为CGO_ENABLED=0且静态，其余当前Go Linux实物亦为静态。旧Logx0.11.1 CGO1仅属前轮包历史；不概括为全部 Go 零动态依赖。NativeAOT 不依赖托管 .NET 运行时，仍依赖所列系统库。安装器会只读检查关键 Windows 运行库存在性及 Linux 系统库/版本符号必要条件；该预检不代替操作系统兼容认证。

## 许可闭包

.NET 真实实物均内嵌 runtime `10.0.15+8e0f8ed2312954727f8919d7d1c2f78b483b4ee7`；分别携带 Windows/Linux 原 runtime pack 的 LICENSE 和 THIRD-PARTY-NOTICES。两平台文本规范化后相同，但原件行尾不同，未用 Windows 文件冒充 Linux 来源。System.CommandLine 2.0.10、Kvx 的 YamlDotNet 18.1.0 按实际 NuGet nuspec 对应源码提交取许可。

Go 按各实物模块路径、版本和模块 hash 取已恢复模块缓存的 LICENSE，并按各原工具链取 Go 官方许可。C++ 按各实际构建提交的 vcpkg 清单与 builtin-baseline、官方 registry 的版本解析、原平台安装/configure 日志与实际链接 CMake 目标绑定。Ownx 特别核对原构建日志使用的共享缓存版本头。可复用同版本许可文本，但逐实物的依赖版本依据单独保留。

Windows Encx 静态 GNU libiconv 1.18#3 按 LGPL 2.1，Linux Encx 原 CMake 明确使用系统 libc 内置 iconv。Windows 包 `relink/` 提供 libiconv 完整原源码、实际三个补丁与配方、实际构建提交的完整应用 C++ 源码、原对象/所需库、可替换 `--iconv` 和 `--charset` 的重链接入口，以及修改/逆向调试权利说明。原对象重链与真实 Shift-JIS 日文→UTF-8 字节转换已验证，重链产物独立存放，不替换分发原件，不声称重链字节可复现。未把独立 GPL iconv 程序作为可执行文件分发。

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

可选 `--manager` 将本轮可信管理脚本复制到离仓目录的独立 `manager/`，保留 bundle 原字节和两份脚本各自的 hash；全部30工具用 setup 安装和重复安装，status 取路径，真实历史/差量升级用 setup、rollback 验证。低层故障注入和包身份负例继续执行，所有管理子进程双流及非零退出均进入报告。此选项不重建产品，不把旧包的原构建 SHA 改标为本任务脚本 SHA。
