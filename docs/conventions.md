# xutils 全局规范（CLI 契约）

所有 xutils 工具无论用什么语言实现，都必须遵守本契约。目标：用户学会一个 xutils 工具，就等于学会了全部。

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
xutils-dotnet/           # C# 项目（XUtils.sln + Directory.Build.props）
├─ src/<Tool>/           #   如 src/Pathx、src/Whichx、src/Timex、src/Retryx、src/Waitx
├─ shared/XUtils.Cli/    #   公共库，第三个工具完成后才提取（见下）
└─ tests/<Tool>.Tests/
xutils-cpp/              # C++ 项目（CMake + vcpkg）
├─ apps/<tool>/          #   如 apps/headx、apps/encx、apps/hashx、apps/proctree
├─ libs/
└─ tests/
xutils-go/               # Go 项目（单 module）
├─ cmd/<tool>/           #   如 cmd/sizex、cmd/portcheck、cmd/dnsx
└─ internal/cliout/
docs/tools/<tool>.md     # 设计文档：命令面、退出码、JSON schema、示例
```

- 每个工具独立拥有：命令名、帮助文档、版本号、测试、发布包；同仓库内用**独立版本标签**（`pathx-v0.2.0`、`whichx-v0.1.0`），避免被共同版本号绑死
- 先统一“规则”（本契约），不提前统一“代码”：不建统一扫描器/节点模型/命令生命周期/插件系统/DI 容器
- 提取公共库的时机：**当三个工具出现相同代码，且这些代码会因同一个原因一起变化时**；C# 线提取物仅限 `XUtils.Cli`（ExitCodes / ConsoleMode / JsonOutput / DurationParser / CancellationHandler / DiagnosticWriter），不提取 BaseCommand、CommandApplication 等伪框架
- Go 小工具用 `flag`/`pflag` 即可，不必 Cobra；C++ 用 CLI11（可只用其平坦选项能力）

## 6. 测试

- 核心逻辑：单元测试（纯函数化，与 I/O 分离）
- 命令级：golden/snapshot 测试，覆盖人类轨与 `--json` 轨
  - C#：xUnit；断言形态推荐 `Verify` snapshot 或手写 golden 字符串断言，两者均满足双轨契约要求（pathx 当前实践为手写 golden）
  - Go：`os/exec` + golden files（`testdata/`）
  - C++：`doctest` 或 `Catch2`
- 每条 `--help` 示例都必须有对应测试（示例即契约）
- 跨平台注意点（路径分隔符、换行、编码）必须有显式用例
- 涉及 Console 重定向的进程内 CLI 测试必须串行执行（进程级锁，Console 为进程共享状态）；未来公共库阶段可抽公共 CliHarness；`InternalsVisibleTo` 仅允许授予测试程序集

## 7. 版本与发布

- SemVer；0.x 阶段允许破坏性变更但需在 CHANGELOG 标注
- 发布物为单文件二进制：Go/C++ 原生单文件；C# 线使用 **Native AOT 单文件（`PublishAot`）**（详见 §9）
- 目标平台：优先 `win-x64`，其次 `linux-x64`，`osx-arm64` 按需

## 8. 设计文档先行

每个工具动工前，`docs/tools/<tool>.md` 必须先敲定以下内容：

1. 一句话定位（解决什么问题）
2. 完整命令面（所有子命令 + flag）
3. 退出码表（含自定义段 10-63 的语义）
4. JSON 输出 schema 与示例
5. 非目标（明确不做什么，防止膨胀）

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
- **AOT 不支持交叉编译**：各 RID 产物必须在对应平台上编译，多平台发布依赖 CI 矩阵（见 §11）
- 仓库已在 `Directory.Build.props` 全局开启 `InvariantGlobalization` 时，工具 csproj 可仅配置 `PublishAot`/`StripSymbols`，并可用 `Condition="'$(_IsPublishing)' == 'true'"` 限定在 publish 阶段生效，不影响普通 build/test 与测试项目引用（以 `Pathx.csproj` 为参考实践）

### 9.3 预算（初估，待 pathx 首次 AOT 发布后用实测校准）

| 指标 | 预算 |
|------|------|
| 单文件体积 | < 15MB |
| `--version` 冷启动 | < 100ms |

### 9.4 InvariantGlobalization 与 Unicode 路径

`InvariantGlobalization=true` 与 Unicode 路径处理**不冲突**：路径词法比较（如 pathx）使用 ordinal 语义，不依赖 ICU 文化敏感比较；该设置仅去除文化相关排序/格式化能力，不影响 UTF-8/Unicode 字符串本身的处理。此结论已核实，勿再反复争论。

## 10. 依赖选型评估框架

- 原则：**不建全局依赖清单**，每个工具独立评估；选型理由写入该工具设计文档
- 每个工具在 `docs/tools/<tool>.md` 中列《依赖评估表》，列格式：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 解析 | 2.0.10 | ConsoleAppFramework | 官方库；Microsoft Learn 确认 trim-friendly / AOT-capable | ✅ |

- 评估维度：功能匹配度、跨平台性、AOT/trimming 兼容、维护活跃度、体积影响

## 11. CI 与发布流程

### 11.1 GitHub Actions 三平台矩阵骨架（C# 线）

首阶段可只启用 `win-x64`，矩阵按需展开：

```yaml
jobs:
  publish:
    strategy:
      matrix:
        include:
          - os: windows-latest
            rid: win-x64
          - os: ubuntu-latest
            rid: linux-x64
          - os: macos-latest
            rid: osx-arm64
    runs-on: ${{ matrix.os }}
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
      - run: dotnet publish src/<Tool> -c Release -r ${{ matrix.rid }}
```

### 11.2 发布检查清单

- [ ] AOT 发布零警告（IL2xxx/IL3xxx 全清）
- [ ] `--version` / `--help` 冒烟通过
- [ ] 二进制体积对照 §9.3 预算
- [ ] 独立版本标签 `<tool>-v<semver>`（如 `pathx-v0.1.0`）推送后触发 Release

## 12. AI 增强层

AI 只是增强层，不是工具存在的理由；工具本身必须具有确定、可靠、可组合的基础能力。

- 未配置模型时，工具核心功能必须完整可用；AI 仅用于摘要、解释、排序、候选修复等增强场景
- 任何会修改系统状态的操作必须支持 `--dry-run`（§1.2 保留 flag）并生成 diff 供人工审核
- AI 输出不得进入 `--json` 机器轨的结构化结果字段，避免破坏 schema 稳定性与双轨同源原则（§3）
