# C++ 本地质量门禁

修改 C++ 源码、测试、依赖或构建声明时，在 Windows x64 与 Linux x64 分别运行普通 Debug、普通 Release 和完整 CTest。Linux 另跑 ASan+UBSan。发布冒烟和资源预算使用同次普通 Release 实物。纯文档改动运行对应文档检查。固定依赖取自 `xutils-cpp/vcpkg.json` 的 builtin-baseline。

## 准备与执行

Linux x64 发行候选在更新过的 Ubuntu 24.04 amd64 上构建。在配置 CMake、恢复 vcpkg 依赖前设置 `export CC=gcc-13 CXX=g++-13`，使用新的构建目录。不要混用新版发行版的头文件、库和旧构建缓存。日常调试仍可使用其他编译器。

发行脚本用 `readelf` 检查每个程序。若报告符号超出基线，用 `readelf -W --version-info <程序>` 定位，再在目标环境重建程序和依赖。即使编译器版本相同，链接的系统库也可能不同。制包时保留 `dpkg-shlibdeps` 的实际要求，禁止手工调低依赖。最后在 Ubuntu 24.04 和 26.04 分别验证安装、运行与升级。

需要原生 x64 CMake ≥3.25、Ninja、Python 3、PowerShell 7、Bash、Git 和 vcpkg。Windows 使用 MSVC x64 开发人员环境与 Git for Windows Bash；Linux 使用普通用户和 GCC 或 Clang，检测构建还要求该编译器的 ASan、UBSan 运行库。将 `VCPKG_ROOT` 指向已核实的 vcpkg 根目录。必要依赖由 vcpkg 按清单恢复、校验。缓存可用 `VCPKG_DOWNLOADS`、`VCPKG_BINARY_SOURCES` 指向任务私有路径，已有包缓存可作为只读源。`CMAKE_BUILD_PARALLEL_LEVEL` 控制并发。

从仓库根选择当前任务的构建目录。同平台同编译器可共用 `--deps-dir`，各配置分开建树；更换平台、编译器、triplet 或基线时使用新目录。Windows 示例在 PowerShell 中运行，按 Git for Windows 的默认目录结构定位 Bash。若使用其他安装布局，将 `$bash` 设为对应的 `bash.exe` 路径。

```powershell
$bash = (Resolve-Path -LiteralPath (Join-Path (git --exec-path) '../../../bin/bash.exe')).Path
python scripts/cpp-quality.py quality-debug --build-dir .ci-local/b-quality-debug --deps-dir .ci-local --bash "$bash"
python scripts/cpp-quality.py release --build-dir .ci-local/b-release --deps-dir .ci-local --bash "$bash"
```

在 Linux 原生文件系统中的本任务 clone 运行以下命令。目录可替换为任务专属绝对路径。

```sh
python3 scripts/cpp-quality.py quality-debug --build-dir ../b-quality-debug --deps-dir ..
python3 scripts/cpp-quality.py release --build-dir ../b-release --deps-dir ..
python3 scripts/cpp-quality.py linux-sanitizers --build-dir ../b-san --deps-dir ..
python3 scripts/tests/cpp-quality.Tests.py --probe ../b-san/tests/quality/xutils_sanitizer_control
```

驱动生成仓库测试夹具，使用 Ninja、固定 triplet、测试开启的 configure preset 和私有 vcpkg 安装目录，全构建并执行 `ctest --output-on-failure --no-tests=error`。默认开发 preset 仍是 Debug。严格模式要求补全测试的两种 shell。各次运行在构建目录下新建 `quality-*`，保存登记清单、CTest JUnit 和完整测试日志。退出非零时查对应命令的双流，以及 CTest 的 `Testing/Temporary/LastTest.log`。验收时同时保全 SHA、缓存配置和实际产物散列。`scripts/tests/cpp-quality.Tests.py` 可单独运行参数、空测试、漏项和失败传播回归。

也可传 `--report-dir <全新目录>` 固定本次证据位置；已存在目录拒绝且不覆盖。报告包含真实源码 SHA、平台、配置、成功状态及原件 SHA256，失败保留原件并记录 `passed: false`。Linux 检测配置还自动运行上述吞错父进程负控制。普通 Release 可加 `--smoke`，自动核对七工具版本/帮助及严格 smoke、通过 `-ReportPath` 分别保存七份 smoke 报告和实物摘要；其他配置拒绝该选项。完整命令双流由调用者或[统一回归入口](testing.md)保存。统一入口的 `cpp` 集合已登记各配置及驱动自检，两平台必须分别实跑。

## 告警与检测覆盖

- 普通构建保留既有默认选项。质量 preset 对项目库、CLI、测试和子进程助手单独应用编译选项。MSVC 使用 /W4、/permissive-；未使用参数、格式串类型、缺少返回值对应 C4100、C4477、C4715 升为错误。GCC/Clang 使用 -Wall、-Wextra、-Wpedantic；unused-parameter、format、return-type 升为错误。其他告警继续输出。vcpkg 依赖按其自身构建规则处理。
- Linux 检测构建给每个项目编译单元传入 `-fsanitize=address,undefined -fno-sanitize-recover=all -fno-omit-frame-pointer`，可执行文件也带检测器链接参数。驱动逐项核对编译数据库。第三方二进制采用清单版本的普通库。CTest 实跑必须覆盖登记集和平台必需项；Linux 的 encx 系统调用夹具仅在 Linux 登记。
- ASan 使用运行库的进程诊断文件。GCC 组合运行库的 UBSan 有时只向 stderr 输出，因此检测可执行文件还通过运行库报告回调把位置、类型与消息追加到本次私有日志。回调只在检测配置链接。[运行库接口](https://github.com/llvm/llvm-project/blob/main/compiler-rt/lib/ubsan/ubsan_monitor.cpp)
- 测试助手即使吞掉子进程状态，出现非预期诊断仍使质量入口失败。正常对照要求退出 0 且无错误输出；两个错误对照分别要求非零退出并核对堆边界和有符号溢出的具体报告。隔离负控制还用返回 0 的父进程验证报告可以单独触发门禁失败。
- 普通 Release 执行 Hashx 已有 `acceptance.py --resource`，包括大输入、目录及五次峰值测量，逐次要求大于 0 且小于 96 MiB。所有功能 CTest 在普通与检测配置中照常运行。平台条件跳过从完整日志逐项披露。
- 全产品的 ASan 与 UBSan 组合在 Linux 验证。Windows MSVC 的 ASan 仅验证过独立 x64 样本，不能推及 Windows 全产品或 Clang 构建。

## 普通 Release 冒烟

版本使用 `version-index.py` 的同一有效声明解析：只读取当前工具的构建声明，忽略注释和其他工具的变量；重复声明、缺少宏注入或实物版本不符仍失败。

对七个工具分别取普通 Release 的 `apps/<工具>` 目录作为 `-BinariesRoot`。Windows 应含同次 vcpkg applocal DLL，Linux 另核实动态链接解析。逐个运行其中的主程序 `--version`、`--help` 以及 `pwsh scripts/smoke.ps1 -Tool <工具> -BinariesRoot <目录> -Json -ReportPath <新报告文件>`。报告父目录须已存在，每个工具使用独立文件。逐项确认工具路径、版本、SHA256、有实跑用例且 failed/skipped 都为 0。交付只使用普通 Release，流程改动沿用产品原版本与标签。

## Windows 控制台状态

用[外部终端检查器](../../scripts/tests/dotnet-terminal-contract.py)执行普通 Release 程序。它使用独立隐藏窗口，可以检查其他原生程序。示例在仓库根用 PowerShell 7 运行，`$build` 指向普通 Release 目录，`$logs` 指向任务专属的新目录。

```powershell
$exe = (Resolve-Path -LiteralPath (Join-Path $build 'apps/encx/encx.exe')).Path
$cases = @(
    @{ args = @('-h'); contains = '检查文本编码和换行'; channel = 'stdout'; exit_code = 0 }
    @{ args = @('--xutils-unknown-option'); contains = '参数有误'; channel = 'stderr'; exit_code = 2 }
)
New-Item -ItemType Directory -Path $logs -ErrorAction Stop | Out-Null
$cfg = Join-Path $logs 'config.json'
@{ artifacts = @(@{ tool = 'encx'; path = $exe; cases = $cases }) } |
    ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $cfg -Encoding utf8
python -B scripts/tests/dotnet-terminal-contract.py --config $cfg --pwsh (Get-Command pwsh).Source --out (Join-Path $logs 'screen')
if ($LASTEXITCODE -ne 0) { throw '终端验证未通过' }
```

替换产品名、文件路径及两条真实预期即可验证其他程序。检查原生与 PowerShell 两种调用、936 与 65001 两套初始代码页、控制台与重定向、管道字节和输出通道。两条命令共 34 项。看似可读但退出时代码页改变同样算失败。保留 `summary.json`、控制用例和原始输出。强制结束或外部程序同时更改控制台不在该测试覆盖中。
