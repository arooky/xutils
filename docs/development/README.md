# 开发导航

使用命令请看[入门示例](../user/README.md)。准备修改代码时，先选择一个工具，确认它的用法、实现和测试位置。

## 从单个工具开始

已安装 Python 3.12+ 时，在仓库根执行下列命令。Linux 可用 `python3`。先查看本机条件和计划，再按需去掉 `--dry-run`。

```text
python -B scripts/dev.py check
python -B scripts/dev.py build whichx --dry-run
python -B scripts/dev.py test whichx --dry-run
```

[开发任务与可选 mise 配置](mise.md)说明如何从任意目录调用、选定单品或技术栈、构建全套及生成本地预览。使用 mise 时可把前缀 `python -B scripts/dev.py` 换成 `mise run`。项目只声明 Python 和 Go 版本及开发工作目录，.NET SDK 准备与 C++ 依赖仍使用各自原有入口。

普通推送没有 CI 入口。已有面向 master 的 PR 时，向其源分支推送会更新 PR，启用 Actions 后按差异选择检查。需要双平台候选时，按[手动候选说明](../workflow/ci.md#获取手动候选)核对来源与校验值。候选不会自动发布。

## 找到对应的设计和测试

从[任务列表](../user/tasks.md)找到工具。`docs/user/tools/` 中的手册提供可操作的示例，`docs/tools/` 中的同名文件说明参数、输出、退出码和限制。新增工具可从[设计模板](../templates/tool-design-template.md)开始。

- 修改命令行为前，先核对 [CLI 规范](../conventions.md) 和[命令契约](cli-contract-coverage.md)。
- 修改结构化输出时，核对 [JSON 示例与 Schema](output-schemas.md) 和[旧版读者兼容性](schema-compat.md)。
- 修改公共实现前，确认[共享范围](reuse-assessment.md)，按[测试指南](testing.md)选择受影响的工具，并查看[跳过项](skip-audit.md)。
- 准备交付时，核对[版本与安装结果](../workflow/version-index.md)，再看[合入方式](../workflow/README.md)和[发行步骤](../workflow/distribution.md)。

## 从哪里改起

新克隆先检查源码版本。版本与标签、技能镜像、分发包、工具链和三栈实物的检查入口见[本地持续回归](testing.md)。

| 技术栈 | 实现和测试 | 开发环境 |
| --- | --- | --- |
| C# | [源码](../../xutils-dotnet/src/) · [测试](../../xutils-dotnet/tests/) | [固定 SDK 与 Native AOT](dotnet-toolchain.md) |
| Go | [命令](../../xutils-go/cmd/) · [实现和测试](../../xutils-go/internal/) | [测试、竞争检测和漏洞检查](go-quality.md) |
| C++ | [应用](../../xutils-cpp/apps/) · [库](../../xutils-cpp/libs/) · [测试](../../xutils-cpp/tests/) | [CMake、vcpkg 与检测器](cpp-quality.md) |

[开发脚本](../../scripts/README.md)提供专项检查入口。需要文件样本时，可用[样本生成器](../../samples/generate.ps1)在独立目录创建，避免将实际用户数据带入测试。

## 维护资料

评估后续改动时可查[维护目标](maintenance.md)。

使用编码助手时可查 [AGENTS.md](../../AGENTS.md)。
