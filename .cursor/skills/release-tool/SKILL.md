---
name: release-tool
description: 验收 xutils 构建产物、核对实物版本、打包或执行已授权的技术发行操作。
---

# 验收与版本交付

按 [项目规范](../../../docs/conventions.md) §6、§7、§9、§11、§13 选择本次获准执行的技术步骤。单独验收或打包不授权打标签、推送或公开发布。

先核对最终改动、目标平台和源码版本。版本应与本次产物的 `--version`、设计、机器输出及分发清单一致。核实涉及的共享代码和使用方，按实际影响选择检查。

- **C#** 按 [.NET 工具链说明](../../../docs/development/dotnet-toolchain.md) 固定 SDK/runtime 和 NuGet 审计，运行 `dotnet test xutils-dotnet/XUtils.slnx`。在目标平台构建并实跑 Release Native AOT，拒绝 IL2xxx/IL3xxx，按 §9.3 验证体积和首次启动。
- **Go** 按 [Go 质量门禁](../../../docs/development/go-quality.md) 在 Windows/Linux x64 实跑全模块 test、vet、适用的 race 和产品及测试可达漏洞检查。保留 Logx 普通测试堆预算，披露未插桩、跳过及模块或包级发现。
- **C++** 按 [C++ 质量门禁](../../../docs/development/cpp-quality.md) 在 Windows/Linux x64 严格构建 Debug 和 Release，跑完整 CTest。Linux 加跑 ASan+UBSan 及正负对照，发布冒烟与预算用普通 Release。

按 `cli-contract-review` 核对本次产物的帮助、示例和关键能力。按需运行 `pwsh scripts/smoke.ps1 -Tool <tool> -BinariesRoot <本次产物目录> -FixturesRoot <独立夹具目录> -Generate -Json -ReportPath <新报告文件>`。父目录须已存在。省略 `-ReportPath` 时，先另存需保留的旧报告，再核实并保存本轮 `scripts/smoke-report.json`。逐项核对必需用例，退出 0 仍可能有 SKIP。缺失、跳过或失败须补验通过后再合入，交叉编译不能替代实跑。

按[实物与原生验收](../../../docs/development/testing.md#实物与原生验收)私存提交号、平台、命令、双流、退出码及产物路径与哈希。日志、实物和验收报告保存在 `.ci-local/` 或仓库外，保留失败原件。复用时核对原提交和等价依据。不要把运行结果写入设计、版本说明或跟踪文件。

仅在交付新版本时，把 `<tool>-v<semver>` 附注标签指向通过验收的主干提交。共享修复可一次合入并按实际版本打多个标签。保留已有标签。首发前的标签和开发包仅供追溯，无需为未发布的旧接口保留兼容实现。套件日期版本采用 `YYYY.M.D`，更新日志只写用户可见的变化和迁移办法。

单品打包和预览发现开发路径即停止，禁止放行旧件。远端操作须有明确授权。日常检查仅面向主干 PR，无工件。源码仓不推预览标签，禁止通过推标签启动发行。完整候选只在主干手动运行，核对来源和摘要后在受控本机签名。按 [分发说明](../../../docs/workflow/distribution.md) 验证来源、依赖、许可、签名和隔离安装、更新、卸载。首次公开前按 §11 核对实际内容并取得授权。不得公开私有材料或使用测试签名发行。

只有获准更新线上发行时才按同一审核件核对已上传的附件和标签，仅补传缺件。按 §11 确认标签指向候选提交，核对整套包及校验文件。软件源上线并核验后再同步 Scoop，失败时从未完成的步骤恢复。
