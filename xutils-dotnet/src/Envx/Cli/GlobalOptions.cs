using System.CommandLine;
using System.CommandLine.Parsing;

namespace Envx;

/// <summary>
/// 全局选项集合（conventions §1.2 保留 flag；只读查询，无 --dry-run）。
/// envx 为平坦设计（无子命令），故选项不需 Recursive。
/// </summary>
internal sealed record GlobalOptions(
    Option<bool> Json,
    Option<bool> Quiet,
    Option<int> Verbose,
    Option<bool> NoColor,
    Option<bool> Split,
    Option<bool> Reveal,
    Option<bool> Check,
    Option<bool> NonEmpty,
    Option<string> Target,
    Option<string?> File,
    Option<string?> NamesFrom,
    Option<string?> Completion,
    Option<bool> Man)
{
    /// <summary>构建全局选项并挂载到根命令。</summary>
    internal static GlobalOptions AttachTo(System.CommandLine.RootCommand root)
    {
        var jsonOption = new Option<bool>("--json")
        {
            Description = "输出 JSON 结果",
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "只显示结果；列出时只显示名称",
        };
        var verboseOption = new Option<int>("--verbose", "-v")
        {
            Description = "单名查询显示来源与长度，列出时不增加变量值",
            Arity = ArgumentArity.Zero,
            CustomParser = result => result.Parent is OptionResult optionResult
                ? optionResult.IdentifierTokenCount
                : 0,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "不使用颜色",
        };
        var splitOption = new Option<bool>("--split")
        {
            Description = "拆分 PATH 类变量并标注缺失和重复目录",
        };
        var revealOption = new Option<bool>("--reveal")
        {
            Description = "仅列出时显示全部变量值，包括敏感值。JSON 同样生效",
            Arity = ArgumentArity.Zero,
        };
        var checkOption = new Option<bool>("--check")
        {
            Description = "逐个检查变量是否存在；不显示值，-q 只列未通过的名字",
            Arity = ArgumentArity.Zero,
        };
        var nonEmptyOption = new Option<bool>("--non-empty")
        {
            Description = "与 --check 同用，要求所有变量都非空",
            Arity = ArgumentArity.Zero,
        };
        var targetOption = new Option<string>("--target")
        {
            Description = "读取目标（默认 process，不与 --file 同用）",
            HelpName = "process|user|machine",
            DefaultValueFactory = static _ => EnvTarget.Process,
        };
        var fileOption = new Option<string?>("--file")
        {
            Description = "从 KEY=VALUE 配置查询；- 表示读取输入（不与 --target 同用）",
            HelpName = "path",
            Arity = ArgumentArity.ExactlyOne,
        };

        var namesFromOption = new Option<string?>("--names-from")
        {
            Description = "与 --check 同用，从 UTF-8 文件或 - 逐行读取名称，检查当前进程并汇总",
            HelpName = "path",
            Arity = ArgumentArity.ExactlyOne,
        };

        var completionOption = new Option<string?>("--completion")
        {
            Description = "生成 shell 补全脚本（单独使用）",
            HelpName = "shell", Arity = ArgumentArity.ExactlyOne,
        };
        completionOption.AcceptOnlyFromAmong("bash", "zsh", "pwsh");
        var manOption = new Option<bool>("--man") { Description = "查看完整手册（单独使用）" };
        root.Options.Add(completionOption);
        root.Options.Add(manOption);
        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(splitOption);
        root.Options.Add(revealOption);
        root.Options.Add(checkOption);
        root.Options.Add(nonEmptyOption);
        root.Options.Add(targetOption);
        root.Options.Add(fileOption);
        root.Options.Add(namesFromOption);

        return new GlobalOptions(jsonOption, quietOption, verboseOption, noColorOption, splitOption, revealOption, checkOption, nonEmptyOption, targetOption, fileOption, namesFromOption, completionOption, manOption);
    }
}
