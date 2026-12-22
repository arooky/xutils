# Go race 与漏洞检查

Urlx 既有三个目标的显式有界覆盖引导变异见 [Urlx fuzz](urlx-fuzz.md)。普通全模块测试只执行 fuzz seed；专项变异不替代本页 Windows/Linux 原生 test/vet/race 和漏洞门禁，不改变现有排除项、预算或云端停止约束。

修改 Go 源码、依赖、共享测试、夹具或本门禁时，在 Windows/Linux x64 分别运行下面的本地门禁。它覆盖单 module 中的 11 个工具；纯文档修改只检查文档。其他架构和操作系统尚未建立本门禁基线，不能用交叉编译代替实跑。F10 仍停止，本入口没有接入或触发云端。

## 门禁做什么

| 检查 | 范围与通过条件 |
|---|---|
| 准备与依赖 | 固定 Go、govulncheck；原生 CGO=1 与 C 编译器可用；生成夹具；官方代理恢复依赖并通过 `go mod verify` |
| 普通测试 | `go test -count=1 -json ./...`，CGO=1；所有有测试的包通过，Logx 原 16 MiB 内存上限测试必须实际通过 |
| 静态检查 | `go vet ./...`，CGO=1；失败阻断 |
| race | `go test -race -count=1 -json -skip '^TestLargeNoMatchStreamingKeepsLiveHeapBounded$' ./...`；任何测试失败或数据竞争阻断 |
| 产品漏洞 | `govulncheck -json -db https://vuln.go.dev ./cmd/...`，CGO=0、CGO=1 各一次 |
| 测试漏洞 | `govulncheck -json -db https://vuln.go.dev -test ./...`，CGO=1；测试代码可达漏洞也阻断 |

漏洞门禁按完整 symbol/source 扫描判断：可达函数级发现阻断；模块级、导入包级发现保留公告、修复版本和轨迹，列为风险报告，不等于证明可利用，也不等于没有风险。不设公告豁免表。扫描器异常、缺数据库、输出损坏、缺包、版本错误均失败；JSON 输出返回 0 仍须检查发现。日期和数据库更新时间均保存在报告，结果只代表当次数据库，不宣称永久安全或完整安全审计。

race 只覆盖实际执行的插桩代码。测试里 `go build` 启动的普通产品/辅助进程没有自动插桩；Dnsx 明确用 CGO=0 构建子程序，不能设置全局 `GOFLAGS=-race` 强行改变它。此门禁不替代专属发布产物、三 shell 补全、真实终端和产品性能验收。每次测试的 SKIP 原因写入报告，平台不适用与缺发布专属产物分别阅读；缺 Go、缺标准夹具、root 绕过权限等准备不足直接失败。

唯一 race 排除项是 Logx 的堆内存测量：初始插桩基线在两平台均超原预算，普通构建按原断言通过。Go 官方说明 race 存在显著内存开销，不能用插桩进程证明普通产品资源预算；该测试仍在每次普通全模块门禁中强制通过，未改源码或阈值。其他功能、超时和负例全部保留。

任务内固定 `GORACE=atexit_sleep_ms=0`：去掉检测器退出前的默认 1 秒休眠，避免 Driftx 的 1 秒 FIFO 防阻塞测试在输出 PASS 后被误判；检测、报告和失败退出仍开启。Linux 使用短 `/tmp/xg-*` 路径，避免 AF_UNIX 路径长度限制。不会增加测试超时或把失败改成 SKIP。

## 工具准备

版本和官方下载/hash 统一维护在 [go-quality.json](../../scripts/go-quality.json)：Go **1.27.5**、govulncheck **v1.10.0**；Windows 已验收便携 w64devkit **2.11.0**，Linux 已验收系统 GCC **15.2.0**。Linux 编译器版本记录在报告，实际 race 能力由编译和运行验证；不要求替换系统 GCC。Windows 另检查 `libsynchronization.a` 可定位。

先查现有工具，版本与能力满足即可复用。否则仅在任务私有目录下载：按策略中的 Go 平台 URL 取包，先核 SHA256 再解压；Windows 编译器也先核 hash，再用已有 7-Zip 解开 `.7z.exe`，无需运行自解压程序。Linux 可用 `sha256sum` 与 `tar -xzf`，Windows 可用 `Get-FileHash` 与 `Expand-Archive`。包、下载 URL、hash 和解压位置记入任务证据，禁止清空共享缓存或改系统 PATH。

govulncheck 使用固定模块版本与 Go checksum database 校验，不使用 `@latest`。以下是 PowerShell 子进程准备示例（路径替换成自己的任务目录；只影响该进程）。Linux 使用相同环境变量，PATH 分隔符为 `:`：

```powershell
$taskRoot = 'C:/src/xutils/.ci-local/my-go-task'
$env:PATH = "$taskRoot/go/bin;" + $env:PATH
$env:GOENV = 'off'
$env:GOTOOLCHAIN = 'local'
$env:GOWORK = 'off'
$env:GOPROXY = 'https://proxy.golang.org'
$env:GOSUMDB = 'sum.golang.org'
$env:GOPATH = "$taskRoot/gopath"
$env:GOMODCACHE = "$taskRoot/mod"
$env:GOCACHE = "$taskRoot/build"
$env:GOBIN = "$taskRoot/bin"
$env:CGO_ENABLED = '0'
'GOFLAGS','GOPRIVATE','GONOSUMDB','GONOPROXY' | ForEach-Object { Remove-Item "Env:$_" -ErrorAction SilentlyContinue }
go install golang.org/x/vuln/cmd/govulncheck@v1.10.0
go version -m "$taskRoot/bin/govulncheck.exe"
```

还需要 Python 3.11+、Git、PowerShell 7；本轮实际 Python 支持 `hashlib.file_digest`。官方服务访问属于准备/审计，业务用例仍使用本地夹具，不调用项目云端。固定版本变更须更新策略并复验，不为审计通过设置 `GOSUMDB=off`。

## 运行与读取结果

先提交修改，工作树必须干净。在 Windows 原生 PowerShell 运行；Linux 在原生环境/WSL 普通用户下用 Linux 路径运行同一脚本：

```powershell
python scripts/go-quality.py --go "$taskRoot/go/bin/go.exe" --govulncheck "$taskRoot/bin/govulncheck.exe" --cc "$taskRoot/compiler/w64devkit/bin/gcc.exe" --cache $taskRoot --output "$taskRoot/gate-01"
```

`--output` 必须全新；`--cache` 应是任务私有目录，可复用本任务的模块/构建缓存，不凭缓存命中跳过测试（固定 `-count=1`）。脚本显式清除外部 GO/CGO 选项、旧产物覆盖，保持官方代理和校验。临时目录由本次独占创建并清理；不删除指定的缓存和证据。每个子命令 900 秒上限，超时终止进程树并失败，不能用扩大超时代替排障。

`report.json` 给出源码 SHA/文件 hash、工具 hash、平台、命令/耗时/退出码、stdout/stderr hash、跳过明细、三组漏洞结果和临时目录清理结果。退出 0 只表示本地范围通过。若存在模块/包级公告，仍要阅读 `vulnerabilities.*.findings`。原始双流留在同目录。

### 官方数据库偶发缺少更新时间

默认调用和统一回归入口遇到缺失的 `db_last_modified` 仍会失败。要在同一次运行中保留已通过的准备、test、vet 和 race，可在启动门禁时显式加上 `--retry-missing-db-time`。沿用上面的工具路径，另选全新输出目录。

```powershell
python scripts/go-quality.py --go "$taskRoot/go/bin/go.exe" --govulncheck "$taskRoot/bin/govulncheck.exe" --cc "$taskRoot/compiler/w64devkit/bin/gcc.exe" --cache $taskRoot --output "$taskRoot/gate-02" --retry-missing-db-time
```

仅当官方扫描进程退出 0、stderr 为空、配置中缺失该键、其他协议和扫描范围检查通过且没有可达发现时，才允许重扫。空值、无效时间、非零退出、损坏输出、缺包和可达发现均直接阻断。重扫从产品 CGO=0 开始，重新运行产品 CGO=1 和含测试 CGO=1，即使先前有部分扫描通过也全部重做。三组共用 **120 秒**，只重扫一轮，任一失败即停止。若服务仍不可用，待其恢复后用新目录完整执行。没有跨运行导入报告的入口。

同一进程固定使用已核对的原生目标、命令参数、环境和私有缓存。启用此选项时，`gopath`、`mod`、`build` 不得重定向，三者与临时目录、原件目录互不嵌套。重扫前和最终通过前复核干净提交、源码、策略、脚本、工具、平台和目录身份，并对照内存中的命令记录重读双流、校验 SHA-256 和退出码。任何错配均失败。仍需保证工作树与缓存独占。

在 `report.json` 中检查 `databaseRetry.trigger`。值为 `null` 表示未触发，触发时记录首轮失败的命令名、`reason` 和首轮 `firstResults`，其中缺时间的一组标为 `passed: false`。在 `commands` 中按名称核对退出码与同名的 `.stdout`、`.stderr` 文件。重扫命令名加 `-retry`，保留首轮原件。确认最终 `status` 为 `passed` 且 `vulnerabilities` 中三组均有有效数据库时间。扫描进程退出 0 本身不足以判定通过。

### 协议与负控制

修改门禁后先运行协议回归，再在两个平台运行真实负控制：

```powershell
python scripts/tests/go-quality.Tests.py
python scripts/tests/go-quality.Tests.py --go "$taskRoot/go/bin/go.exe" --govulncheck "$taskRoot/bin/govulncheck.exe" --cc "$taskRoot/compiler/w64devkit/bin/gcc.exe" --cache $taskRoot --output "$taskRoot/controls-01"
```

无参数时用模拟子进程验证三处缺时间都只重做漏洞扫描、首轮原件可复核、超出共用时限或再次缺时间均失败，并注入可达发现、扫描器故障、源码和双流变化。提供全部五个路径时追加真实负控制，使用独立合成模块和本地合成 OSV 数据库，验证真实 race 能失败、正常对照能通过、扫描器退出 0 的可达发现仍被拒绝、数据库缺失被拒绝。合成公告仅用于本地测试。两类专项均不替代两端全模块和官方数据库实跑。

## 首次基线与限制

### 2026-12-12 双平台门禁更新

Driftx 0.8 批次的首次双平台普通测试、vet 和 race 均通过，随后产品 CGO=0 扫描报告 [GO-2026-7038](https://pkg.go.dev/vuln/GO-2026-7038)、[GO-2026-7049](https://pkg.go.dev/vuln/GO-2026-7049)、[GO-2026-7051](https://pkg.go.dev/vuln/GO-2026-7051)、[GO-2026-7052](https://pkg.go.dev/vuln/GO-2026-7052) 符号可达。按报告修复版固定 Go 1.27.5，并将 x/net 升至 v0.64.0。按该模块声明的下限同步 x/sys v0.50.0 与 x/text v0.44.0。保留不可达与可达发现分层、原审计源、负例及普通堆预算。旧实物仍以原构建为准，云端配置停用期间的历史版本不代表本地验收工具链。

### 后续依赖维护

2026-12-02 的依赖维护选择 `golang.org/x/net v0.62.0`、`golang.org/x/text v0.43.0`，并按 Go 最小版本选择更新 `golang.org/x/sys v0.49.0`。net v0.62.0 覆盖下列七项历史公告，同时要求 text v0.43.0 / sys v0.49.0；不使用 replace 或压低依赖下限绕过其模块声明。正式解析以当前 `go.mod` / `go.sum` 为准。

当次记录的其他可用版本有 net v0.63.0 / text v0.44.0，本次限定为满足已知安全修复与依赖下限的升级。产品影响根据两平台实际包依赖和优化产物核实，升级后扫描、补丁标签和本地收尾见依赖维护批卡。下面的首次基线保留原日期和结果，不是升级后的扫描结论。

### 2026-12-01 首次基线

2026-12-01：Go module 共 49 个包、34 个含测试包，11 个产品入口，5 个第三方模块。未发现产品自身的 cgo 源码或 race 构建标签；仍需 CGO=1 才能运行 race。普通子程序构建分布在多个 CLI 测试中，不能把其黑盒覆盖并入 race 声明。

官方数据库时间 `2026-11-24T15:56:00Z`：两平台产品 CGO0/1 与含测试扫描均记录 8 个模块级公告，导入包/可达函数级均为 0。`golang.org/x/text v0.40.0`：GO-2026-6629（修复 v0.41.0）；`golang.org/x/net v0.57.0`：GO-2026-6603/6610/6611/6612/6617（修复 v0.60.0）、6860/6866（修复 v0.62.0）。本轮建立门禁，不升级产品依赖或重发版本；依赖升级应另以影响范围完成产品回归和交付。

原失败、适用性对照与最终结果见本批记录。工具固定版本不保证未来没有漏洞，真实竞态也可能因测试路径未触达而未被发现。

协议依据：[Go race 文档](https://go.dev/doc/articles/race_detector)、[govulncheck](https://pkg.go.dev/golang.org/x/vuln/cmd/govulncheck)、[Go 漏洞检查](https://go.dev/doc/security/vuln/)。
