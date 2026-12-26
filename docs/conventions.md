# xutils 全局规范（CLI 契约）

所有 xutils 工具无论用什么语言实现，都必须遵守本契约。目标：用户学会一个 xutils 工具，就等于学会了全部。

产品设计追求**轻量、专业、确定、可解释、可组合**。日常操作要短，复杂问题能查到判断依据。启动和处理成本按受验平台衡量，行为边界以标准、实现和可复现样例为据。产品投入优先级、实现复杂度与共享组件提取分别评估。

## 1. 命令行界面

### 1.1 命名与结构

- 工具名：小写、无连字符，如 `pathx`、`whichx`、`timex`
- 命令面按**标准现代跨平台 CLI 规范**设计（POSIX 约定 + clig.dev + Microsoft CLI 指南），不刻意规避也不滥用子命令：
  - 工具只有一个核心动作 → 平坦设计（`<tool> [options] <args>`），命令名即动词（如 timex、retryx、waitx）
  - 工具包含多个独立操作/工作流 → 子命令（`<tool> <verb> [args]`），如 `pathx normalize`
  - 判断标准：参数是名词（对什么执行）、选项是修饰（怎样执行）、子命令是动词（执行什么操作）
- 避免大量互斥的“动作型选项”（`--create`/`--delete`/`--list` 共存）——出现时改为子命令
- 子命令用动词或名词单数：`normalize`、`convert`、`inspect`、`diff`
- 传递外部命令一律使用 `--` 分隔：`timex --runs 10 -- dotnet build`

### 1.2 Flag 约定（跨工具统一保留字）

| Flag | 含义 |
|------|------|
| `-h, --help` | 帮助（System.CommandLine / flag·pflag / CLI11 默认风格即可，但示例段必须存在） |
| `-V, --version` | 版本号，输出格式 `<tool> <semver>` |
| `--json` | 机器可读输出（见 §3） |
| `-q, --quiet` | 只输出结果本身，抑制提示性信息 |
| `-v, --verbose` | 详细模式，可叠加 `-vv` |
| `--no-color` | 禁用颜色；同时必须尊重 `NO_COLOR` 环境变量与非 TTY 检测 |
| `--dry-run` | 任何会修改系统状态的操作必须支持（详见 §12） |

- 长 flag 使用 kebab-case：`--ignore-space`、`--longer-than`
- 布尔 flag 默认为 false，不设计 `--no-xxx` 与 `--xxx` 成对出现（`--no-color` 除外）

### 1.3 帮助文本

- `--help` 必须包含：一句话描述、USAGE、示例（至少 2 条真实可运行的例子）
- 示例优先展示最常见用法，而非最全参数

### 1.4 按任务设计默认结果和帮助

- 单值查询直接给值，列表在终端保持列可辨识，比较突出变化，诊断先给结论和依据，执行报告交代完成状态。需要时再展开细节。参数、管道、JSON、退出码和副作用有变化时，按 §7 更新设计、测试与说明。
- 用简洁中文说明用途、常用调用和错误恢复，保留原样命令、字段和技术名词。在示例前说明必要准备，尤其是写文件、启动进程、重复执行和网络访问。把开发历史和验收步骤留在维护文档。只有影响日常判断的返回值需要就近说明，完整表仍按 §2 提供。
- 能区分观察不全与确实不存在时，保留可用结果并指出限制。关键数据不可读按契约失败。声明采集范围、推断依据和无法确认的部分，区分未采集、未发现、读取失败。不得用零值冒充未知。格式无法表达时修改设计，按 §7 处理已发布接口。
- 终端显示与管道字节分开验证，覆盖典型成功、空结果、错误与中文输入。不同程序、安装路径和二进制版本分别取证。

## 2. 退出码

| 退出码 | 含义 |
|--------|------|
| 0 | 成功 |
| 1 | 一般性失败（操作执行了但结果为"否"/失败，如比较不一致、检查不通过） |
| 2 | 用法错误（参数/flag 非法，未执行任何操作） |
| 3 | 输入无效（参数格式正确但内容无法处理，如路径非法、编码无法识别） |
| 4 | 资源不存在（文件/目录/命令/进程找不到） |
| 5 | 权限不足 |
| 10-63 | 工具自定义语义退出码，必须写入该工具 design.md |
| 124 | 超时（对齐 GNU timeout） |

- 检查/比较类命令用退出码表达结果（如 `newerx a b`：0=更新，1=不更新），方便脚本组合
- 退出码表必须出现在工具的 `--help` 或 man 文档中

## 3. 输出

### 3.1 双轨输出原则

- **人类轨（默认）**：可读、可着色、可对齐；写到 stdout
- **机器轨（`--json`）**：单个 JSON 对象或 JSONL；与人类轨来自**同一数据模型**，禁止两套逻辑
- 提示、警告、进度一律写 stderr；stdout 只放结果数据（保证管道友好）

### 3.2 JSON 输出格式

```json
{
  "tool": "pathx",
  "version": "0.1.0",
  "command": "normalize",
  "ok": true,
  "result": { "..." : "..." },
  "error": null
}
```

- 字段用 snake_case
- 出错时 `ok=false`，`error` 为 `{ "code": "<machine_code>", "message": "<human message>" }`
- 列表型结果输出 JSONL 时每行一个完整对象，不带外层包装

### 3.3 颜色与终端

- 颜色仅用于人类轨；检测顺序：`--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用
- 不依赖颜色传达唯一信息（无色时信息不丢失）

## 4. 输入

- 支持 `-` 表示 stdin（适用的场景下）
- 路径参数在 Windows 上同时接受 `/` 与 `\`
- 所有文本输入按 UTF-8 处理；需要处理其他编码的工具（如 encx）显式声明

## 5. 目录与项目组织（按技术栈项目）

组织原则：**产品独立、代码暂时并置、规范提前统一、实现延迟复用**。每个工具生成独立可执行文件（pathx.exe、whichx.exe …），不做统一 xutils 总命令。

```
xutils-dotnet/           # C# 工具线（XUtils.slnx + Directory.Build.props）
├─ src/<Tool>/           #   如 src/Pathx、src/Whichx、src/Timex、src/Retryx、src/Waitx
├─ shared/XUtils.Cli/    #   已提取 StandardStreams / ResponseFileInput；其他组件仍按下述条件评估
└─ tests/<Tool>.Tests/
xutils-cpp/              # C++ 项目（CMake + vcpkg）
├─ apps/<tool>/          #   如 apps/headx、apps/encx、apps/hashx、apps/proctree
├─ libs/                #   已提取 Windows 控制台代码页作用域保护
└─ tests/
xutils-go/               # Go 项目（单 module）
├─ cmd/<tool>/           #   如 cmd/sizex、cmd/portcheck、cmd/dnsx
└─ internal/            #   多数工具在 <tool>/{cli,core,output}
                        #   sizex 沿用 cli/core/output；共享写出边界在 cliio/
docs/tools/<tool>.md     # 设计文档：命令面、退出码、JSON schema、示例
```

- 每个工具独立拥有：命令名、帮助文档、版本号、测试、发布包；同仓库内用**独立版本标签**（`pathx-v0.2.0`、`whichx-v0.1.0`），避免被共同版本号绑死
- 先统一“规则”（本契约），不提前统一“代码”：不建统一扫描器/节点模型/命令生命周期/插件系统/DI 容器
- 提取公共库的时机：**当三个工具出现相同代码，且这些代码会因同一个原因一起变化时**；先核对有意的行为差异，不凭文件同名提取。C# 公共组件放在 `shared/XUtils.Cli/`，目前已实现标准文本流 `StandardStreams` 和响应文件底层打开器 `ResponseFileInput`；原规划的 ExitCodes / ConsoleMode / JsonOutput / DurationParser / CancellationHandler / DiagnosticWriter 是允许评估的小组件范围，不是已实现清单。不提取 BaseCommand、CommandApplication 等伪框架，不统一产品业务模型
- Go 已提取 `internal/cliio` 的结果写出边界；`internal/{cli,core,output}` 是 Sizex 的现有内部实现，不是所有工具的共享框架。其余工具各自使用 `internal/<tool>/`；本节记录现状，不授权目录迁移。C++ 的 `libs/scoped_console_utf8.hpp` 仅在连接控制台时临时切换代码页，普通返回在最后一次刷新后恢复。强制终止或多个进程同时操作同一控制台时不保证隔离
- Go 小工具用 `flag`/`pflag` 即可，不必 Cobra；C++ 用 CLI11（可只用其平坦选项能力）

## 6. 测试

- 核心逻辑：单元测试（纯函数化，与 I/O 分离）
- 命令级：golden/snapshot 测试，覆盖人类轨与 `--json` 轨
  - C#：xUnit；断言形态推荐 `Verify` snapshot 或手写 golden 字符串断言，两者均满足双轨契约要求（pathx 当前实践为手写 golden）
  - Go：`os/exec` + golden files（`testdata/`）
  - C++：`doctest` 或 `Catch2`
- C++ 源码、依赖、测试和构建改动按 [C++ 本地质量门禁](development/cpp-quality.md)执行。Windows/Linux x64 各跑项目目标严格告警的普通 Debug、Release 与完整 CTest；Linux 增跑覆盖项目库、CLI、测试及助手的 ASan+UBSan 和正负对照。发布冒烟及资源预算只用普通 Release，缺运行库、漏跑或未认证配置单列。纯文档按影响核查。
- Go 源码、依赖、共享测试/夹具和门禁改动须按 [Go 本地质量门禁](development/go-quality.md)在 Windows/Linux x64 实跑：固定工具链、普通全模块 test/vet、适用 race 与产品/测试可达漏洞检查。唯一 race 排除的 Logx 堆预算仍须在普通测试按原阈值通过；普通子程序不算插桩覆盖，模块/包级漏洞与 SKIP 另行披露。纯文档只做文档检查；交叉编译不能当作目标平台实跑
- 每条 `--help` 示例都必须有对应测试（示例即契约）
- 按读者的任务审阅实际渲染，用实物核对示例，检查页面已有链接的目标。工具覆盖查命令清单和手册，交付内容查发行文件。测试不规定页面结构、入口、示例或措辞。
- 跨平台注意点（路径分隔符、换行、编码）必须有显式用例
- 涉及 Console 重定向的进程内 CLI 测试必须串行执行（进程级锁，Console 为进程共享状态）；未来公共库阶段可抽公共 CliHarness；`InternalsVisibleTo` 仅允许授予测试程序集

### 6.1 三层测试体系

| 层 | 形态 | 位置 | 作用 |
|----|------|------|------|
| 第一层 | 单元测试 | `tests/` 内测试框架（xUnit / go test / doctest） | 验证纯函数化核心逻辑，与 I/O 分离 |
| 第二层 | golden/snapshot 命令级测试 | `tests/`（+ `testdata/` 或 snapshot 文件） | 逐字冻结命令输出，**人类轨与 `--json` 轨都要覆盖**，示例即契约 |
| 第三层 | smoke 探索测试 | `samples/` + `scripts/smoke.ps1` | 在真实夹具上跑典型选项组合，供人工查看与 AI 验收 |

- 夹具：`samples/` 下的测试夹具由 `samples/generate.ps1` **幂等生成**（重复执行结果一致，可随时删除重建），不手工维护
- 冒烟：`scripts/smoke.ps1` 对指定工具跑典型选项组合，展示退出码与输出，并检查期望退出码及用例声明的输出断言；任一失败使脚本返回非零。可读报告仍需人工/AI 核对，不能替代完整测试
- 前两层必须全绿。按工具设计和本次约定逐项核对必需的 smoke。任一必需项失败、跳过或缺失都要补验，即使脚本退出 0。按[本地回归说明](development/testing.md#实物与原生验收)及时保全报告。云端实际覆盖另行核实。

## 7. 版本与发布

- 首次公开发行前，本地标签、开发包和内部协作记录只用于追溯。未发布的旧接口或内部协议无需保留兼容实现。现行设计、示例和测试应一致，真实使用者依赖的接口要先核实影响。
- 0.x 允许破坏性变更，须在 CHANGELOG 标注。新增用户能力升 minor，保持既有用法的修复升 patch。版本号由交付内容决定，不按选项数量或批次划分。已公开接口的变化要说明对调用者的影响和迁移办法。
- 每工具交付独立可执行程序：Go/C++ 为原生程序；C# 线使用 **Native AOT 单文件（`PublishAot`）**（详见 §9）。单个主程序不等于完整分发包只有一个文件；实际动态库、许可及需附的源码/重链材料必须随包保留，不能只复制 EXE。当前已验收包和依赖边界见[分发说明](workflow/distribution.md)
- 目标平台优先 `win-x64`、其次 `linux-x64`；`osx-arm64` 仅按明确目标另行实施和验收，不因目录或设计中列出即承诺当前有包。当前 CI 配置为双平台，见 §11
- 各工具独立使用 SemVer。套件用发行日期 `YYYY.M.D`（月日不补零），可包含未变动的工具。版本从源码读取，渠道清单从同一份发布输入生成。
- [CHANGELOG](../CHANGELOG.md) 记录用户能感知的变化。需要调整用法或脚本时，说明影响和迁移办法。版本来源查 Git，测试结果按 §13 私存。
- 只有确实交付工具新版本才创建 `<tool>-v<semver>` 附注标签，指向通过验收的主干提交。多个工具可指向同一提交。文档、流程和未发布的开发修改不打产品标签。保留已有标签，包括历史轻量标签，不移动或补造。

### 7.1 本版本完成与维护

- 完成标准以设计文档中明确的版本范围为准。开工时固定用户可完成的任务、输入输出、支持平台与验收条件
- 已定能力实现齐全、契约与回归一致、约定门禁通过且版本/文档对齐，即可结束本版本开发；合入按 §13 执行。未完成的必需门禁单列为待验收，不混称缺少产品功能
- 本版本交付后进入维护；已知违约缺陷仍须修复，但不会抹去已交付能力。下一版本须有明确用户价值和有效授权，长期候选不自动进入开发范围
- 在交付回复中说明实际验证的平台和结果，区分本地标签与正式发行。

## 8. 设计文档先行

每个工具动工前，`docs/tools/<tool>.md` 必须先敲定以下内容：

1. 一句话定位（解决什么问题）
2. 完整命令面（本版本所有子命令 + flag）
3. 退出码表（含自定义段 10-63 的语义）
4. JSON 输出 schema 与示例
5. 非目标（区分本版本不做、长期候选与产品职责外）
6. 采用的标准/方言、依赖依据、实现限制与本版本验收条件

### 8.1 按完整功能包推进

- 以一个可独立使用、可验收的用户任务组包，连同输入、处理、双轨输出、错误路径、帮助和测试一起交付；不机械拆成“一个选项一个版本”
- 同工具、同能力路径的简单遗留与已复现小缺陷可以随该包收口；独立复杂算法、跨平台后端、危险副作用另行设计，不借合包扩大授权或隐藏验收缺口
- 当前职责收缩不代表永久取消长期产品方向。基础 CLI 先建立可靠接口与平台经验，runx 的执行记录/回放、ownx 的资源占用诊断等长期目标另按完整阶段推进；长期目标本身不授权重放命令、释放资源或修改系统
- 已完成的工具可以不继续找下一项。logx 的目标是处理日志的 CLI，不以服务端日志平台为终点

## 9. Native AOT 规范（C# 线）

C# 线所有工具以 Native AOT 单文件为唯一发布形态。

### 9.1 强制约束

- 禁止运行时反射与动态程序集加载（`Assembly.LoadFrom`、`Reflection.Emit`、`Activator.CreateInstance(Type)` 动态发现等）
- JSON 序列化必须使用 System.Text.Json **源生成**（`JsonSerializerContext`）；禁用反射式序列化，**含匿名类型序列化**
- 第三方库引入前必须确认 AOT/trimming 兼容性（见 §10 评估框架）
- `IL2xxx`/`IL3xxx` trim/AOT 分析警告一律视为错误（配合 `TreatWarningsAsErrors`，已在 `Directory.Build.props` 全局启用）

### 9.2 标准发布配置模板

```xml
<PropertyGroup>
  <PublishAot>true</PublishAot>
  <InvariantGlobalization>true</InvariantGlobalization>
  <StripSymbols>true</StripSymbols>
</PropertyGroup>
```

- RID 矩阵：`win-x64`（首要）、`linux-x64`、`osx-arm64`（按需）
- **AOT 平台编译要求**：各 RID 产物必须在对应平台上编译、实跑；开发验收可以使用本机或 WSL 对应平台环境，不要求只能在 CI 中完成。远端发布按 §11 的 CI 矩阵执行，交叉编译不能代替目标平台验收
- 仓库已在 `Directory.Build.props` 全局开启 `InvariantGlobalization` 时，工具 csproj 可仅配置 `PublishAot`/`StripSymbols`，并可用 `Condition="'$(_IsPublishing)' == 'true'"` 限定在 publish 阶段生效，不影响普通 build/test 与测试项目引用（以 `Pathx.csproj` 为参考实践）

### 9.3 现行预算与测量边界

| 指标 | 预算 |
|------|------|
| 单文件体积 | < 15MB |
| `--version` 冷启动 | < 100ms |

本机与固定环境验收默认严格执行上述首次启动预算。GitHub 共享 runner 的单次首次 `--version` 测量采用明确启用的性能报告模式：保留原始总墙钟、分段、诊断及双流，记录 `passed` / `exceeded`；达到 100ms 时必须发出 Actions warning 并写入作业摘要，启动性能这一项不阻断共享 runner 流水线。脚本默认仍为严格模式，不能仅因处于 CI 自动放宽；报告模式须验证 GitHub 托管 runner 身份并记录实际环境。禁止预热、平均值/中位数或后续采样覆盖首次结果，诊断错误仍阻断。该规则不降低 15MB 体积、AOT/IL 警告、功能、来源或分发消费等其他门禁，也不等于已完成固定环境性能认证；固定环境认证另行安排。

### 9.4 InvariantGlobalization 与 Unicode 路径

`InvariantGlobalization=true` 与 Unicode 路径处理**不冲突**：路径词法比较（如 pathx）使用 ordinal 语义，不依赖 ICU 文化敏感比较；该设置仅去除文化相关排序/格式化能力，不影响 UTF-8/Unicode 字符串本身的处理。此结论已核实，勿再反复争论。

### 9.5 .NET 工具链与依赖准备

- 根 `global.json` 固定 SDK，禁止滚动选择或预览；`xutils-dotnet/Directory.Build.props` 固定 runtime/AOT。可用版本、官方归档及 SHA512 记录在 `scripts/dotnet-sdk.json`，三处须一致，升级必须重新核实官方元数据并完成受影响 .NET 测试及本平台 AOT。
- NuGet 审计保持 `true/all/low`，明确使用 nuget.org 的审计源；NU1900–NU1905、IL2xxx/IL3xxx 视为错误，不关闭审计、不压制告警、不临时降级 runtime。审计源不可用或发现漏洞即保留失败，不能把本地缓存命中当作最新漏洞数据库验收。
- 缺固定 SDK 或缓存损坏时使用[任务内准备与恢复入口](development/dotnet-toolchain.md)：官方下载、校验、解包、私有 SDK/NuGet/CLI HOME、子进程环境及仓库外测试 TEMP；不改系统 SDK/PATH、不清共享缓存。恢复只隔离明确 SDK 或包的精确版本，保留失败和恢复回执。
- 当前准备入口验证 Windows/Linux x64；macOS/其他架构另行准备与验收。准备成功不等于产品验收、分发来源认证或性能认证。与现有 CI 的版本保持兼容。

## 10. 依赖选型评估框架

- 原则：每个工具独立评估，选型理由写入该工具设计文档；**不以一份全局选型表替代工具评估**。现有 Go module、vcpkg 清单和交付依赖矩阵承担实际解析/交付记录职责，不等于统一所有工具的依赖选型。实现延迟复用限制的是仓库内公共抽象，不是禁止第三方依赖
- **标准优先，成熟实现优先**：协议、格式与平台行为按正式标准及官方文档设计，优先官方标准库/系统 API；不足时采用维护可靠的成熟库，不为“零依赖”重写解析器或发明私有规则
- 写明标准名称、版本/方言、依赖版本、覆盖范围和限制。兼容模式显式选择，不把 JSONC、JSONL 或 JSON Schema 混称为 JSON 的“小版本”；资源上限是实现限制，不是新的协议语法
- 小而精限制产品职责，不任意裁剪已承诺标准。确实只读部分元数据或只支持特定能力时如实声明，不能冒称完整验证器；已承诺部分的协议含义仍须正确。自行实现的有限适配也须有规范依据与边界回归，不强制为几行胶水引入新包
- 每个工具在 `docs/tools/<tool>.md` 中列《依赖评估表》，列格式：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 解析 | 2.0.10 | ConsoleAppFramework | 官方库；Microsoft Learn 确认 trim-friendly / AOT-capable | ✅ |

- 评估维度：标准覆盖与功能匹配度、跨平台性、AOT/trimming 兼容、许可证、维护与安全更新、体积及分发影响。依赖不满足时记录具体原因，不以笼统“不加依赖”代替评估

### 10.1 同类工具对标

设计或改变命令行为时，选取一个实际任务，核对成熟产品或系统接口的官方资料、实现或可复现实验。在设计中说明最短调用、默认输出、常见失败、实现边界和取舍。对可度量的性能主张写明输入规模、环境和指标。已有有效证据按原版本引用，区分文档调研、源码审查和同机实测。仅在存在具体产品需求时扩展功能。

用户示例放在 `docs/user/tools/<tool>.md`，从任务导航进入。`docs/tools/<tool>.md` 只维护当前行为、兼容约束和必要的设计取舍。修复缺陷时补可复现的回归用例，历史过程和运行结果不写入设计，也不链接私存文件。

## 11. CI 与发布流程

### 11.1 检查范围

- [日常检查](../.github/workflows/ci.yml)只检查面向 master 的 PR。没有推送触发器，更新已有 PR 的分支仍会触发 PR 检查。文档改动不构建产品。单品修改验证该工具，共享变化覆盖所有受影响工具。脚本回归按输入选择。日常作业写日志和摘要，不上传工件。
- [手动候选](../.github/workflows/candidate.yml)仅限主干。双平台原生构建和测试、真实包篡改阻断、隔离安装与升级回退均为必要步骤。失败、跳过或缺失任何必要步骤都不能作为发行依据。额外的用量统计不影响测试结论。
- 原生程序、动态库与重链对象不得泄漏开发路径。单品打包和预览发现即阻断，正式签名不豁免。
- 在读者需要采取行动的地方写清必要条件。区分安装方式、运行要求和实测环境，不把示例或测试矩阵当成支持范围。发布说明聚焦用户可用的功能、变化及必要的迁移。
- [本地发行准备](workflow/distribution.md)验证候选身份和文件，正式签名仅在受控本机进行。标签不触发构建或发行。工作流定义不代表已在远端通过。
- [检查与预算](workflow/ci.md)说明云端覆盖和本地补验。§6 的原生、审计、检测器、性能及行为要求不因云端范围缩小而减少。

### 11.2 发布检查清单

- [ ] 对本次实际提交和目标平台完成所属栈的必需测试、Release 构建；C# Native AOT 零 IL2xxx/IL3xxx 警告
- [ ] 实跑本次产物的 `--version`、`--help`、约定 smoke 和代表任务；未执行/跳过分列
- [ ] C# 体积与首次启动对照 §9.3；共享 runner 的报告模式不当作固定环境性能认证
- [ ] 包含来源绑定、hash、依赖、许可和实际系统要求；验证公开渠道的隔离安装、更新和卸载。旧离线回退证据仅适用于历史介质
- [ ] 本地产品附注标签 `<tool>-v<semver>` 指向通过验收的主干提交；流程/文档不打产品标签
- [ ] 正式发行使用当前项目仓库和一份 README。首次公开前核对将公开的历史与文件，展示首页、发行说明、实际附件和安装更新办法，取得确认。不得用测试签名对外发布。产品标签只记录独立版本，双平台套件共用一条发行记录
- [ ] Release 只上传 Windows 和 Linux 整套便携包及 `SHA256SUMS`。单个命令通过 Windows 的 Scoop 或 Linux 的 APT 安装。软件源文件独立于发行附件，站点快照只在本地保留。已发布的同版文件保持原字节。验证签名、安装和失败恢复，核对正式发行后先部署并验证软件源，再更新 Scoop 清单。WinGet 社区提交另行批准

## 12. AI 增强层

AI 只是增强层，不是工具存在的理由；工具本身必须具有确定、可靠、可组合的基础能力。

本节只约束产品向使用者提供的 AI 增强能力。开发协作见 §13。

- 未配置模型时，工具核心功能必须完整可用；AI 仅用于摘要、解释、排序、候选修复等增强场景
- 任何会修改系统状态的操作必须支持 `--dry-run`（§1.2 保留 flag）并生成 diff 供人工审核
- AI 输出不得进入 `--json` 机器轨的结构化结果字段，避免破坏 schema 稳定性与双轨同源原则（§3）

## 13. 开发与合入

按独立功能或缺陷组织变更。实现、测试和相应的帮助文档一起提交。并行开发时使用独立工作树，合入前检查共享文件的差异。

运行日志和评审材料保存在仓库外。仓库保留可复用的测试、最小夹具和预期结果。

提交标题遵循 Conventional Commits，用中文说明变更对象和效果。

## 14. C# 工具线分层布局标准

适用范围：`xutils-dotnet/` 下所有 C# CLI 工具。pathx 已按本标准落地（v0.4.0 后的内部重构，行为零变化），whichx 及后续新工具在新增或重构时一律对齐。

### 14.1 四层目录职责

单个工具的源码目录按下列四层组织，`Program.cs` 只作纯入口：

```
src/<Tool>/
├─ Program.cs          # 纯入口：命令树装配、解析错误输出、全局校验调度（百行量级，不含业务逻辑）
├─ Cli/                # 运行支撑层
│  └─ Commands/        # 命令装配层：每个子命令一个文件
├─ Core/               # 纯函数核心 + 异常与退出码
├─ Output/             # 结果类型与 JSON 序列化
└─ Docs/               # 文档工件：帮助、补全、man 静态模板
```

| 层 | 职责 | 约束 |
|----|------|------|
| `Cli/` | 全局选项定义（`GlobalOptions`）、单次运行上下文（`RunContext`）、单条/批处理运行骨架（`CommandRuntime`）、解析级组合校验（`CliValidation`）、颜色与终端检测（`ConsoleMode`）、帮助动作包装（`HelpAction`） | 只做流程编排与 I/O 装配，不含领域算法 |
| `Cli/Commands/` | 每命令一文件：`internal static class XxxCommand`，暴露 `public static Command Build(GlobalOptions globals)`，动作在 `Build` 内注册（内联委托；逻辑较长时提为同类内私有静态方法），并持有 `public const string Examples` | 只做参数装配与结果拼装，算法一律下沉 `Core/` |
| `Core/` | 纯函数核心（`static` 方法，`输入 -> Result`，零 I/O、不读 cwd 与环境），以及工具异常类型与退出码常量 | **禁止依赖 System.CommandLine**，保证核心可脱离 CLI 独立单测 |
| `Output/` | 双轨输出的同源数据模型（Result 类型）与 JSON 序列化上下文（`JsonSerializerContext` 源生成，§9.1） | 人类轨与机器轨共用同一 Result，禁止两套模型（§3.1） |
| `Docs/` | `HelpText`（`--help` 附加段落门面）、`CompletionScripts`（bash/zsh/pwsh 模板）、`ManPage`（roff 模板） | 一律为编译期常量字符串，不做运行时生成 |

### 14.2 就近原则

- 命令的示例文本以**命令类内的 `Examples` 常量为唯一源**，与该命令的参数定义就近维护
- `Docs/HelpText` 仅作 `const` 转发门面（`public const string XxxExamples = XxxCommand.Examples;`），由编译器在编译期折叠，无运行时开销，也不产生第二份示例文本
- man / completion 模板中的命令面信息由守护测试与真实命令树对齐（见 §14.4），不靠人工比对

### 14.3 禁止项（架构裁决）

- **不建 `ICommand` 接口、`BaseCommand` 抽象基类或运行时命令注册表**：静态类 + `Build` 静态方法在 AOT 下零反射、调用链可静态追踪，且阅读单个命令无需跨继承层跳转；这与 §5“不提取 BaseCommand、CommandApplication 等伪框架”属同一裁决
- **目录不映射命名空间**：全部文件统一保持工具根命名空间（如 `namespace Pathx;`），分层只体现在物理目录上；由此引入分层不产生 `using` 变更，测试代码零改动（重构前后测试全绿即行为不变的证据）
- **man / completion 不做运行时生成**：维持静态模板 + 命令面守护测试的组合，避免为生成器引入反射式命令树遍历（§9.1）

### 14.4 新增命令的联动修改面

新增一个子命令必须同步下列各项，缺一项即出现行为、文档与测试不一致（同一清单以注释形式固定在 `Program` 装配命令树处）：

1. `Program` 的命令树装配处注册 `XxxCommand.Build(globals)`
2. 命令类内的 `Examples` 常量（`--help` 示例）
3. `Output/` 新增结果类型，并在 JSON 序列化上下文补 `JsonSerializable` 注册（AOT 序列化必需，§9.1）
4. `Docs/` 三处文档工件同步：`HelpText`、`CompletionScripts`、`ManPage`
5. 命令面守护测试（completion / man）与命令级 golden 测试同步（§6）
6. 若该命令支持 stdin 批处理，扩展批处理选项（如 `--read0`）的适用命令白名单

## 15. 编辑器与项目技能

[开发入口](../AGENTS.md)汇总命令契约和验证入口。涉及公共规则的变更先更新本规范，再核对开发入口、`.cursor/rules/` 和 `.qoder/rules/` 中对应的条款。使用这些编辑器或项目技能不是构建和测试的前提。

六个技能只在明确点名时使用。只在 `.agents/skills/` 修改技能及其配置。Cursor 和 Qoder 的副本由同一脚本生成。修改技能后在仓库根目录执行以下命令，第二条命令只检查差异。

```powershell
pwsh -NoProfile -File scripts/sync-agent-skills.ps1 -Write
pwsh -NoProfile -File scripts/sync-agent-skills.ps1
```
