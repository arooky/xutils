# xutils 开发指南

xutils 的 30 个命令分别构建、安装和发布。保持单个命令可以独立使用。项目文档、帮助和提交标题使用中文。

## 定位改动

从[使用场景](docs/user/tasks.md)找到命令。对照 `docs/user/tools/<tool>.md`、`docs/tools/<tool>.md`、实现及测试。新增命令先按[设计模板](docs/templates/tool-design-template.md)明确用户任务、输入输出、非目标和验收条件。修改命令行为时按 [CLI 规范](docs/conventions.md) §10.1 记录与同类工具或标准的取舍。

在仓库根目录用 Python 3.12 或更新版本查看构建和测试计划，Linux 可使用 `python3`。将 `whichx` 换成目标命令。实际执行时去掉 `--dry-run`。

```sh
python -B scripts/dev.py build whichx --dry-run
python -B scripts/dev.py test whichx --dry-run
python -B scripts/version-index.py --scope source
```

## 保持命令契约

- 退出码、保留选项和长选项命名遵循规范 §1–§4。文本与 JSON 使用同一数据模型。结果写 stdout，诊断写 stderr。兼顾管道、无色终端和 Windows、Linux 的路径与编码差异。
- 每个命令的中文帮助至少提供两条可运行示例，逐条对应测试。改动参数、输出或默认行为时同步帮助、手册、示例和相关 Schema。
- 先用最小用例复现缺陷，保留能失败的反例。公共代码变化须检查所有调用者。原生测试、交叉编译和跳过项分开报告。

## 按影响范围验证

- [C#](docs/development/dotnet-toolchain.md) 的实现和测试在 `xutils-dotnet/`。固定 SDK 与运行时，保持 NuGet 审计。仅发布 Native AOT 单文件，JSON 用源生成，IL2xxx、IL3xxx 视为错误。
- [Go](docs/development/go-quality.md) 的入口在 `xutils-go/cmd/`。双平台运行原生测试、vet、适用的 race 和可达漏洞检查。Logx 的堆预算在普通测试中保留。
- [C++](docs/development/cpp-quality.md) 的入口在 `xutils-cpp/apps/`。双平台验证 Debug、Release 和 CTest，Linux 加跑 ASan、UBSan 和正负对照。性能预算使用普通 Release。

纯文档按规范 §6 校验。公开页面不使用成排的导航链接。APT 首次配置只维护 `docs/distribution/apt.md.in`，用 `python -B scripts/dev.py sync-apt` 同步。测试、夹具和预期结果随功能提交，实测日志和评审记录放在 `.ci-local/` 或仓库外。

## 提交和发行

修改前核对工作区，保留已有改动。按[合入说明](docs/workflow/README.md)组织能独立审阅和撤回的提交。使用 Conventional Commits。推送、改写历史、触发云端工作流和公开发行须分别取得授权。预览标签留在本机。签名和软件源更新遵循[发行说明](docs/workflow/distribution.md)。

项目技能仅在明确点名时使用。维护入口为 `.agents/skills/`，镜像同步方法见规范 §15。
