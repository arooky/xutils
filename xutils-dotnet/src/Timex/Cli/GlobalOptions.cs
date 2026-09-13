using System.CommandLine;
using System.CommandLine.Parsing;

namespace Timex;

/// <summary>
/// 全局选项集合（conventions §1.2 保留 flag；只读计时，无 --dry-run）。
/// 定义与装配集中于此：入口只负责调用，运行骨架只负责读值。
/// timex 为平坦设计（无子命令），故选项不需 Recursive。
/// </summary>
internal sealed record GlobalOptions(
    Option<bool> Json,
    Option<bool> Quiet,
    Option<int> Verbose,
    Option<bool> NoColor)
{
    /// <summary>构建全局选项并挂载到根命令（RootCommand 为 System.CommandLine 类型，与本命名空间装配器同名，故全限定）。</summary>
    internal static GlobalOptions AttachTo(System.CommandLine.RootCommand root)
    {
        var jsonOption = new Option<bool>("--json")
        {
            Description = "机器可读输出（envelope）",
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "只输出结果本身：仅打印平均耗时的毫秒数",
        };
        // -v 可叠加（-vv）：计数型选项，级别 = 出现次数
        var verboseOption = new Option<int>("--verbose", "-v")
        {
            Description = "详细模式（说明写 stderr）：级别 1 输出计时配置与非 0 退出轮次标注",
            Arity = ArgumentArity.Zero,
            CustomParser = result => result.Parent is OptionResult optionResult
                ? optionResult.IdentifierTokenCount
                : 0,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "禁用颜色（同时尊重 NO_COLOR 环境变量与非 TTY 检测）",
        };

        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);

        return new GlobalOptions(jsonOption, quietOption, verboseOption, noColorOption);
    }
}
