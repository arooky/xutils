# 本地持续回归

从仓库根运行下列命令。入口使用 Python 3.12+，执行阶段还需要 Git。Windows 使用 `python`，Linux 可换为 `python3`。请选用本机原生 PowerShell 7，WSL 中用 Linux Git 能正常读取的 clone。完整版本检查需要本地 `master`、产品标签及历史提交；无需访问项目 Actions。

```text
python scripts/regression.py list
python scripts/regression.py verify --evidence .ci-local/regression-01
```

`list` 列出每项适用平台、输入、命令和触发建议。`plan` 展开所选 argv，允许预览尚未提供的输入。这两个操作只读登记文件。按改动选择一项或多项 ID，`run` 按参数顺序串行执行，遇子检查失败仍收集其余结果。每次使用新目录，已存在的目录会被拒绝。建议选择仓库外或已忽略的 `.ci-local` 目录，以便需要干净树的原生检查正常工作。

| 检查 ID | 何时选择 | 实际证据 |
|---|---|---|
| version-index | 修改版本来源、标签解析或基线表 | 当前 SHA 的 30 工具索引与八列表 |
| script-catalog | 调整 scripts 清单或调用链 | Git 文件清单、冻结基线与关键调用点 |
| workflow、workflow-closeout | 修改工作流脚本、v2 收尾或恢复逻辑 | 临时 Git 仓库中的真实协议操作。需要 Git、pwsh、可写临时目录及链接/联接能力 |
| release-package | 修改离线包、安装或回滚事务 | 自建归档和安装目录中的安全回归 |
| dotnet-preparation | 修改 SDK、审计或缓存准备策略 | 模拟 SDK、临时缓存与子进程。Windows 普通用户需要可创建测试目录链接的环境 |
| go-parser | 修改 Go 测试事件或漏洞分级 | 合成事件与失败传播的解析检查 |
| go-native | 修改 Go 源码、依赖或测试 | 选定原生平台上的完整质量门禁，需要显式输入及官方依赖/漏洞服务 |

## 结果与扩展

`report.json` 记录开始前的 Git SHA、脏树状态、平台、执行顺序、每项实际 argv、原始退出码与六类计数。各 ID 子目录含 `stdout.bin`、`stderr.bin`；有登记子报告的通过项还记录结果文件和 SHA256。汇总 SHA256 另存 `report.sha256`。`verify` 读回汇总与已登记原件并重新计算哈希。保留失败轮次，复验另选新目录。

| 状态 | 判据 |
|---|---|
| passed | 已实际执行、退出 0、声明的结果文件通过检查 |
| failed | 子进程非零、启动/清理或结果校验失败。子报告无效时仍记录子进程的真实退出码 |
| timeout | 超出登记时间，终止本次进程组或 Windows Job。没有自然退出码时写 null |
| missing | 选中检查缺少命令、外部文件或所需目录 |
| inapplicable | 选中检查不适用于本平台 |
| not-run | 已登记但本次未选，单列计数 |

运行与复查仅在所有选中项通过时返回 0；未知/空集合、配置、报告、哈希异常均返回非零。JSON 结果写 stdout，运行进度与错误写 stderr。子检查内部的 SKIP、Go 公告层级和产品边界以原始报告为准。T06 历史 Go 结果为每组 8 项模块级公告、0 项包级、0 项可达；仅运行 go-parser 不会刷新该结论。

新增可持续检查时，在[静态登记表](../../scripts/regression-checks.json)添加唯一 ID，填写用途、适用平台、前提、工具、输入类型、argv、触发建议、有界超时与结果契约。默认日志在每个 ID 的证据子目录。`{python}` 使用当前解释器，`{evidence}` 展开为该检查的独占目录，具名输入通过 `--input 名称=路径` 传入。`result` 可声明相对 JSON 文件、成功字段及预期标量。选择能用退出码和证据明确判断结果的现有脚本；保留其原有验收条件。修改入口后运行 `python scripts/tests/regression.Tests.py`，修改清单时另运行 `python scripts/tests/script-catalog.Tests.py`。

## 实物与原生验收

以下命令中的尖括号是必须替换的本次路径。显式传入实物、工具链和新证据位置，按对应产品设计核对来源、配置、版本、SHA256、跳过项和双平台结果。上面的八项持续集合只证明仓库状态和脚本契约。

- **.NET 全栈和发布**。先运行 `python scripts/dotnet-toolchain.py --work <任务缓存> prepare`，再运行 `python scripts/dotnet-toolchain.py --work <任务缓存> run -- test xutils-dotnet/XUtils.slnx -c Release`。单工具另用同一入口执行 `run -- publish <项目.csproj> -c Release -r <本机RID> -p:PublishAot=true -o <产物目录>`。需要目标平台编译器、固定 SDK/runtime、官方依赖恢复与审计。[.NET 准备与恢复](dotnet-toolchain.md)
- **Go 全模块**。选用与策略匹配的原生 Go、govulncheck、C 编译器，准备任务专属缓存目录，然后运行 `python scripts/regression.py run --check go-native --input go=<Go路径> --input govulncheck=<扫描器路径> --input cc=<编译器路径> --input cache=<任务缓存目录> --evidence <新目录>`。内层脚本执行全模块 test/vet、适用 race 与三组漏洞扫描；另行执行真实负控制时，向 `python scripts/tests/go-quality.Tests.py` 同时传入 `--go`、`--govulncheck`、`--cc`、`--cache`、`--output` 五个路径。[Go 原生门禁与覆盖边界](go-quality.md)
- **C++ 全栈**。在 `xutils-cpp` 目录，使用本机编译器、Ninja、CMake 与固定基线的 vcpkg，将当前子进程的 `VCPKG_ROOT` 指向准备好的 vcpkg。运行 `cmake --preset default -B <新构建目录> -DCMAKE_BUILD_TYPE=Release`、`cmake --build <构建目录>`、`ctest --test-dir <构建目录> -C Release --output-on-failure --no-tests=error`。另一维护任务的检测接口待其独立验收后登记。[仓库 preset](../../xutils-cpp/CMakePresets.json)
- **发布产物 smoke**。对本平台完整产物目录及本次夹具运行 `pwsh scripts/smoke.ps1 -Tool all -BinariesRoot <产物根> -FixturesRoot <夹具目录> -Generate -Json`。归档固定写出的 smoke 报告并逐项检查 FAIL/SKIP。仅修改 smoke 结构时，兼容性差分另跑 `python scripts/tests/smoke-contract.Tests.py --run <新目录>`，需要 Git 历史、PowerShell 7 与 .NET 10 SDK。[smoke 参数与产物布局](../../scripts/README.md)
- **产品专项与真实终端**。例如 `python scripts/tests/encx-acceptance.py --repo <仓库> --exe <本平台Encx> --logs <新日志目录>`；Linux 故障注入另传 `--fault-library <本次夹具库>`。Windows 经典控制台使用 `python scripts/tests/dotnet-terminal-contract.py --config <用例JSON> --pwsh <pwsh.exe> --out <新目录>`，配置需含 artifacts、实物 path/tool 与各 case 的 args/channel/contains/exit_code。使用普通用户本地控制台会话；诊断选项另作故障取证。各产品的 AOT、PTY、补全与资源验收按产品设计及清单选入口。[专项脚本清单](../../scripts/README.md)
