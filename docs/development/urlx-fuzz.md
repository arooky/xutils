# Urlx 三目标有界 fuzz

仅复用 Go 内建 `FuzzParseNoPanic`、`FuzzCodecRoundTrip`、`FuzzSetPreservesUntouched`，不改变 Urlx 0.9.4 产品行为、版本或既有断言。普通 `go test` 执行 seed；本入口必须证明 baseline 完成、实际启动两个 worker、变异执行数超过 baseline。有限运行不代表全面覆盖、正确性或安全证明。

## 运行

需要 Python 3.11+、Git 与 [Go 质量策略](../../scripts/go-quality.json) 固定的原生 Windows/Linux x64 Go。任务私有缓存父目录先创建，源码必须已提交且干净，输出目录必须全新。官方模块代理和 checksum database 保持开启；外部 GO/CGO 选项和产品测试实物变量会清除。驱动独占复制受跟踪的 Go module，独立 GOCACHE/GOMODCACHE/TEMP，不修改原仓库。

在仓库根 PowerShell 运行（路径替换为本任务私有目录）：

```powershell
python scripts/tests/urlx-fuzz.Tests.py
python scripts/urlx-fuzz.py run --go "$taskRoot/go/bin/go.exe" --cache "$taskRoot/cache" --output "$run/windows-fuzz"
python scripts/urlx-fuzz.py verify --evidence "$run/windows-fuzz"
```

Linux 使用 `python3` 与 Linux Go 路径，在普通用户的原生 clone 运行相同入口。统一回归入口也可显式选择：

```powershell
python scripts/regression.py plan --profile urlx-fuzz
python scripts/regression.py run --profile urlx-fuzz --input "go=$taskRoot/go/bin/go.exe" --input "cache=$taskRoot/cache" --evidence "$run/regression-fuzz"
python scripts/regression.py verify --evidence "$run/regression-fuzz"
```

该集合只覆盖本平台的轻量契约与三目标真实变异；全模块 test/vet/race、产品 CGO0/1 与含测试 govulncheck 仍须按 [Go 门禁](go-quality.md) 分别通过。`urlx-fuzz-contract` 进入 repository，真实变异不进入 repository 或 ci-contract；不恢复 F10 云端。

## 冻结预算与失败边界

默认每目标60秒，可用重复 `--target <完整目标名>` 选子集，`--seconds` 仅接受1至120的整数秒；未知、重复目标与无界0都拒绝。逐目标串行 `-run=^$ -fuzz=^目标$ -fuzzminimizetime=20s -parallel=2 -p=2`；GOMAXPROCS=2，GOMEMLIMIT=256MiB。minimize 的20秒是每次尝试预算；每目标外层硬 wall 为 fuzz 秒数加120秒，包含编译、baseline、变异与 minimize。普通准备命令180秒，Git30秒，所有受控命令共用1200秒 wall 截止。Windows Job / Linux进程组在成功、失败、超时均清理后代。

每命令双流合计8MiB、任务缓存及工作副本合计2GiB、源码副本64MiB、失败 corpus 总16MiB且最多64文件。执行期间采样，结束后强制最终检查；越界终止并失败。GOMEMLIMIT 是每Go进程软限制，采样也不是文件系统硬配额，不宣称 OS 硬资源隔离。源码和驱动前后hash、SHA和干净状态都核对；后续来源核查或清理失败不能被子进程退出0掩盖。

`report.json`、`report.sha256` 及原始双流记录命令、退出码、平台、Go、SHA、预算、执行数、new interesting、测试二进制hash和原件清单。`verify` 严格拒绝缺件、篡改、非法路径、失败输入来源/选择器不一致及仅baseline报告。报告hash用于损坏检测，不是签名。成功覆盖缓存和测试二进制随独占临时树回收；失败输入按目标和原受验SHA立即复制保全。保全超限不截断输入，不删除未保全原树，并明确报告残留路径。

## 失败重放与真实负控制

先保全原件，再在独立工作树/clone检出报告里的原SHA，以 `--case 目标名/corpus文件名` 重放，输出必须另选全新目录：

```powershell
python scripts/urlx-fuzz.py replay --repo "$originalRepo" --go "$taskRoot/go/bin/go.exe" --cache "$taskRoot/cache" --output "$run/replay" --evidence "$run/windows-fuzz" --case "FuzzParseNoPanic/报告中的文件名"
python scripts/tests/urlx-fuzz.Tests.py --go "$taskRoot/go/bin/go.exe" --cache "$taskRoot/cache" --output "$run/native-controls"
```

重放只运行一个确定性 `go test -run=^目标/文件名$`，不继续变异；非零、超时、后续来源变化或清理失败都返回非零。重放报告不作为真实变异通过报告。原SHA、输入路径/hash、原件登记、文件名与选择器全部校验后才复制；禁止把任意路径交给重放。

证据目录的 `--case` 重放覆盖本轮新生成并登记的失败文件；已提交的 corpus/seed 从原受验SHA源码恢复，用普通 `go test -run=^目标/文件名$` 复现，驱动不会把它们重复登记为本轮新输入。

显式真实负控制使用独立合成模块：安全seed后进入变异得到故障，保全输入，在原SHA重放失败，再提交合成修复并以同一输入通过；另验证三目标变异正对照、错误固定版本、报告/原件缺失及篡改、超时与正常退出后代清理。合成故障不计为产品发现。产品如出现故障，先保留最小输入和重放证据，再按产品兼容修复身份处理，不能放松断言或用 workflow 隐去产品改动。
