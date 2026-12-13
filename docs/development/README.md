# 开发导航

只想使用工具，请从[用户入口](../user/README.md)或[按任务找工具](../user/tasks.md)开始。此页服务构建、修改和维护工作，历史资料继续留在原目录。

## 从单个工具开始

已安装 Python 3.12+ 时，在仓库根执行下列命令。Linux 可用 `python3`。先查看本机条件和计划，再按需去掉 `--dry-run`。

```text
python -B scripts/dev.py check
python -B scripts/dev.py build whichx --dry-run
python -B scripts/dev.py test whichx --dry-run
```

[开发任务与可选 mise 配置](mise.md)说明如何从任意目录调用、选定单品或技术栈、构建全套及生成本地预览。使用 mise 时可把前缀 `python -B scripts/dev.py` 换成 `mise run`。项目只声明 Python 和 Go 版本及开发工作目录，.NET SDK 准备与 C++ 依赖仍使用各自原有入口。

分支推送和 PR 先做脚本契约检查，再按实际差异追加 Linux 定向测试。需要双平台候选时，按[手动候选说明](../workflow/ci.md#获取手动候选)核对完整结果及 `portable-release`。候选不会自动发布。

## 推荐阅读顺序

1. [CLI 规范](../conventions.md)：唯一规范事实源，先理解命令、双流、退出码、JSON、版本与隔离规则。
2. [工具设计入口](../user/tasks.md)：选择具体工具后打开它的设计文档，确认已批准范围、限制和验收条件；新工具使用[设计模板](../templates/tool-design-template.md)。
3. 交付基线与[版本/安装审计](../workflow/version-index.md)：查当前提交、版本和验收事实，区分源码、包、安装。
4. [CI/CD 说明](../workflow/ci.md)与[工作流](../workflow/README.md)：了解本地与远端门禁、证据、独立分支/工作树及任务交接；分发包维护另见[分发说明](../workflow/distribution.md)。

已有工具继续做什么、何时停止，见[维护目标与停止条件](maintenance.md)：按完整能力包填写代表任务、默认输出与资源接受条件，区分修复、候选和交付阶段。

维护评审先看三十款工具的分级及下一项证据和[共享实现评估](reuse-assessment.md)。核对机器行为可查[当前实物](output-schemas.md)、[旧版读者](schema-compat.md)和[测试跳过项](skip-audit.md)。

逐工具代表任务、七维能力边界、终端证据与三栈组件维护责任，见 [CLI 外部契约覆盖索引](cli-contract-coverage.md)；支持能力、历史验收与待证事项分别记录。

修改 .NET 工具前先按[工具链与依赖准备](dotnet-toolchain.md)选择固定 SDK/runtime、保持漏洞审计并准备任务内缓存；准备失败和定点恢复也从此入口查。

修改 Go 工具、依赖或测试前，按 [Go race 与漏洞检查](go-quality.md)准备固定工具，在 Windows/Linux x64 运行本地门禁；查看 race 覆盖边界、模块级公告和实际 SKIP，不把本地通过写成 F10 云端通过。

## 从哪里改起

运行版本、镜像、协议、分发包和准备器检查，或选择需要实物的三栈门禁，见[本地持续回归](testing.md)。

- [.NET 工具源码](../../xutils-dotnet/src/)与[测试](../../xutils-dotnet/tests/)：工具分项目，发布形态为 Native AOT；JSON 使用源生成。
- [Go 命令入口](../../xutils-go/cmd/)与[内部实现](../../xutils-go/internal/)：同一 module，按工具组织实现与测试。
- [C++ 工具源码](../../xutils-cpp/apps/)、[测试](../../xutils-cpp/tests/)与[CMake 配置](../../xutils-cpp/CMakeLists.txt)：CMake/vcpkg 管理构建及依赖。
- [辅助脚本](../../scripts/)与[样本生成器](../../samples/generate.ps1)：构建/验收入口和可重复夹具；不要把真实用户数据用于试验。

C++ 本地构建、完整 CTest、检测器和发布冒烟命令见 [C++ 本地质量门禁](cpp-quality.md)。

构建测试应按具体工具设计、现有[CI 配置](../../.github/workflows/ci.yml)和[门禁说明](../workflow/ci.md)选择对应栈与平台。C++ 默认 preset 为 Debug，验收 Release 时要显式设置构建配置；.NET 发布检查须包含 AOT，交叉编译不能代替目标平台执行。当前权威命令放在这些原入口，本页不再复制一份会漂移的构建清单。

## 开发流程与资料分层

合并时让标题说明实际变化。`Integrate` 请求可选填单行 `title`，如 `fix(whichx): 修正带空格路径的查找结果`。省略时采用本次验收范围最新的非合并提交标题，保留原提交类型与作用域。任务 ID 进入正文。协调归档和 v2 的 `scope=closeout` 会对尚未注明归档的标题追加“（归档）”。已合并的提交不会因恢复或重试改写。

- **用户资料**：[使用入口](../user/README.md)、[任务导航](../user/tasks.md)、[安装更新](../user/install.md)、[用户变更记录及条目格式](../../CHANGELOG.md)。
- **开发依据**：[规范](../conventions.md)、[工具设计](../user/tasks.md)、[设计模板](../templates/tool-design-template.md)；不在导航页另造契约。
- **维护与历史**：[工作流索引](../workflow/README.md)、批次记录、阶段评估。历史判断不自动等于当前产品状态。
