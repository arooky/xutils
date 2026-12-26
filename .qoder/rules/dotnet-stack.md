---
trigger: glob
globs: "xutils-dotnet/**"
---

# xutils C# 与 .NET

遵循 [项目规范](../../docs/conventions.md) §5–§6、§9、§14 和 [.NET 工具链说明](../../docs/development/dotnet-toolchain.md)。

- .NET 10，使用 System.CommandLine。源码在 `xutils-dotnet/src/<Tool>/`，测试在 `tests/<Tool>.Tests/`，加入 `XUtils.slnx`。入口、命令、核心、输出和帮助按 §14 分层，新增命令同步帮助、补全、man、源生成和测试。
- SDK 和 runtime 按仓库配置固定。NuGet 审计保留 `true/all/low`，不得压制 NU1900–NU1905。使用私有工具链与缓存，不改系统 SDK 或 PATH。
- 唯一发布形态为 Native AOT 单文件。禁运行时反射和动态加载，JSON 必须用 System.Text.Json 的 `JsonSerializerContext` 源生成。核实依赖 AOT 和裁剪兼容性，IL2xxx、IL3xxx 视为错误。路径词法比较用 ordinal 语义。
- xUnit 命令级测试用 golden 或 Verify 覆盖双轨。进程内 Console 重定向须串行，`InternalsVisibleTo` 仅给测试程序集。在目标平台编译和实跑 Release AOT，按 §9.3 测体积与首次启动。
