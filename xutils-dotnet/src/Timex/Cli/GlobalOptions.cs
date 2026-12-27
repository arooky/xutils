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
    Option<bool> NoColor,
    Option<string?> Completion,
    Option<bool> Man)
{
    /// <summary>构建全局选项并挂载到根命令（RootCommand 为 System.CommandLine 类型，与本命名空间装配器同名，故全限定）。</summary>
    internal static GlobalOptions AttachTo(System.CommandLine.RootCommand root)
    {
        var jsonOption = new Option<bool>("--json")
        {
            Description = "只向 stdout 写 JSON 报告，子进程输出默认去 stderr",
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "只显示平均耗时（毫秒），无样本时显示 N/A",
        };
        // -v 可叠加（-vv）：计数型选项，级别 = 出现次数
        var verboseOption = new Option<int>("--verbose", "-v")
        {
            Description = "显示执行配置；-vv 再显示逐轮资源信息",
            Arity = ArgumentArity.Zero,
            CustomParser = result => result.Parent is OptionResult optionResult
                ? optionResult.IdentifierTokenCount
                : 0,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "不使用颜色",
        };
        var completionOption = new Option<string?>("--completion")
        {
            Description = "生成 shell 补全脚本（单独使用）",
            HelpName = "shell", Arity = ArgumentArity.ExactlyOne,
        };
        completionOption.AcceptOnlyFromAmong("bash", "zsh", "pwsh");
        var manOption = new Option<bool>("--man") { Description = "查看完整手册（单独使用）" };

        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(completionOption);
        root.Options.Add(manOption);

        return new GlobalOptions(jsonOption, quietOption, verboseOption, noColorOption, completionOption, manOption);
    }
}
