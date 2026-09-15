using System.CommandLine;
using System.CommandLine.Parsing;

namespace Whichx;

/// <summary>
/// 全局选项集合，便于各子命令统一读取（设计文档 §2.1）。
/// 定义与装配集中于此：Program 只负责调用，命令类只负责读值。
/// </summary>
internal sealed record GlobalOptions(
    Option<bool> Json,
    Option<bool> Quiet,
    Option<int> Verbose,
    Option<bool> NoColor,
    Option<bool> Zero)
{
    /// <summary>构建全局选项并挂载到根命令（conventions §1.2 保留 flag；Recursive 使其对所有子命令生效）。</summary>
    internal static GlobalOptions AttachTo(RootCommand root)
    {
        var jsonOption = new Option<bool>("--json")
        {
            Description = "机器可读输出（envelope；stdin 批处理时为 JSONL）",
            Recursive = true,
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "只输出结果本身：resolve 仅打印 Selected 单行；path 仅打印目录路径本身",
            Recursive = true,
        };
        // -v 可叠加（-vv）：计数型选项，级别 = 出现次数（设计文档 §2.1）
        var verboseOption = new Option<int>("--verbose", "-v")
        {
            Description = "详细模式（说明写 stderr），可叠加 -vv：级别 1 输出 PATH/PATHEXT 统计与提示，级别 ≥2 追加 resolve 逐目录探测说明",
            Recursive = true,
            Arity = ArgumentArity.Zero,
            CustomParser = result => result.Parent is OptionResult optionResult
                ? optionResult.IdentifierTokenCount
                : 0,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "禁用颜色（同时尊重 NO_COLOR 环境变量与非 TTY 检测）",
            Recursive = true,
        };
        var zeroOption = new Option<bool>("--zero", "-0")
        {
            Description = "人类轨输出以 NUL 结尾（对接 xargs -0）；与 --json 互斥",
            Recursive = true,
        };

        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(zeroOption);

        return new GlobalOptions(jsonOption, quietOption, verboseOption, noColorOption, zeroOption);
    }
}
