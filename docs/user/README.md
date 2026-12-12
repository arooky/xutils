# 使用 xutils

从[按任务找工具](tasks.md)选择命令；尚未安装请先看[安装与更新](install.md)。每个工具独立运行，不需要先启动其他 xutils 工具。

## 第一次运行

以下示例使用 PowerShell 7；命令已在 Windows x64 当前安装版本实跑。本页没有把这些结果当作 Linux 或其他系统的验证。

```powershell
whichx --version
whichx -h
whichx pathx
pathx normalize 'docs/../README.md'
pathx normalize 'docs/../README.md' --json
```

`whichx pathx` 返回找到的程序路径；`pathx normalize` 只整理路径字符串，示例结果为 `README.md`，不要求该文件存在，也不会重命名文件。加 `--json` 后返回机器可读结果。

先用 `<工具> -h` 看日常用法；有子命令时再看 `<工具> <子命令> -h`。完整内置参考的入口依工具而定，例如 `whichx man`、`pathx man`，也有工具使用 `--man`，以各自帮助为准。[任务导航](tasks.md)中的工具链接先给出两个具体用法。要查全部参数、限制、JSON 或错误码，请沿各页末尾的链接进入完整契约。

## 输出与脚本

默认输出适合人阅读；需要稳定字段时选 `--json`。stdout 放结果，stderr 放提示和诊断，应分别保存；不要把 stderr 合并进 JSON 再解析。`--no-color` 禁用颜色，工具也会识别 `NO_COLOR` 与非终端输出。仅在工具帮助支持时使用 `--quiet`、`--dry-run` 等选项。

退出码 `0` 表示成功，检查或比较类工具的 `1` 也可能表示“条件不成立”或“有差异”；应查该工具参考再判断。通用错误包括 `2` 用法错误、`3` 输入无效、`4` 资源不存在、`5` 权限不足、`124` 超时；自定义码与准确语义见各工具参考。完整约定见[退出码规范](../conventions.md#2-退出码)。

## 接着做什么

- 文件体积、内容和最近变化：看[文件任务](tasks.md#路径与文件)。
- 配置或日志处理：看[文本与配置](tasks.md#文本与配置)。
- 命令找不到、版本与预期不同、中文显示异常：看[排错](install.md#排错)。
- 想构建或修改工具：转到[开发导航](../development/README.md)。
