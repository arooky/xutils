using System.CommandLine;
using System.CommandLine.Parsing;

namespace Jsoncheck;

/// <summary>
/// 全局选项集合（conventions §1.2 保留 flag；只读校验，无 --dry-run）。
/// 保留平坦校验入口，比较动作由显式选项消歧。
/// </summary>
internal sealed record GlobalOptions(
    Option<bool> Json,
    Option<bool> Quiet,
    Option<int> Verbose,
    Option<bool> NoColor,
    Option<bool> Pretty,
    Option<bool> DuplicateKeys,
    Option<string?> Get,
    Option<string[]> Assertions,
    Option<string> ExpectType,
    Option<bool> SortKeys,
    Option<string> InputFormat,
    Option<string?> Completion,
    Option<bool> Man,
    Option<bool> Structure,
    Option<string?> Pointer,
    Option<string?> Baseline)
{
    /// <summary>构建全局选项并挂载到根命令。</summary>
    internal static GlobalOptions AttachTo(System.CommandLine.RootCommand root)
    {
        var jsonOption = new Option<bool>("--json")
        {
            Description = "输出JSON报告；多文件或JSONL逐条一行",
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "每份文档只显示 valid 或 invalid",
        };
        var verboseOption = new Option<int>("--verbose", "-v")
        {
            Description = "校验失败时显示出错行摘录",
            Arity = ArgumentArity.Zero,
            CustomParser = result => result.Parent is OptionResult optionResult
                ? optionResult.IdentifierTokenCount
                : 0,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "不使用颜色",
        };
        var prettyOption = new Option<bool>("--pretty")
        {
            Description = "美化打印一份JSON，不改文件",
        };
        var duplicateKeysOption = new Option<bool>("--duplicate-keys")
        {
            Description = "检查重复对象键；发现时校验未通过",
        };
        var getOption = new Option<string?>("--get")
        {
            Description = "按JSON Pointer取值；JSON仅单文档，JSONL可逐条取值",
            HelpName = "pointer",
            Arity = ArgumentArity.ExactlyOne,
        };
        var assertionsOption = new Option<string[]>("--assert")
        {
            Description = "检查节点存在或类型，每次一条，可重复",
            HelpName = "[type:]pointer",
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = false,
        };
        var expectTypeOption = new Option<string>("--expect-type")
        {
            Description = "要求原文档根类型：object/array/string/number/boolean/null",
            HelpName = "type",
            Arity = ArgumentArity.ExactlyOne,
            // 直接取 token 原文。不能把参数字符串 "null" 解析成未指定。
            CustomParser = result => result.Tokens.Count == 0 ? "" : result.Tokens[0].Value,
        };
        expectTypeOption.AcceptOnlyFromAmong("object", "array", "string", "number", "boolean", "null");
        var sortKeysOption = new Option<bool>("--sort-keys")
        {
            Description = "配合 --pretty 按键名排序；数组顺序不变",
        };
        var inputFormatOption = new Option<string>("--input-format")
        {
            Description = "选择 json（默认）或 jsonl（逐行校验）",
            HelpName = "format",
            Arity = ArgumentArity.ExactlyOne,
            CustomParser = result => result.Tokens.Count == 0 ? "" : result.Tokens[0].Value,
        };

        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(prettyOption);
        root.Options.Add(sortKeysOption);
        root.Options.Add(duplicateKeysOption);
        root.Options.Add(getOption);
        root.Options.Add(assertionsOption);
        root.Options.Add(expectTypeOption);
        root.Options.Add(inputFormatOption);
        var completionOption = new Option<string?>("--completion")
        {
            Description = "生成shell补全脚本（单独使用）",
            HelpName = "shell", Arity = ArgumentArity.ExactlyOne,
        };
        completionOption.AcceptOnlyFromAmong("bash", "zsh", "pwsh");
        var manOption = new Option<bool>("--man") { Description = "查看完整手册（单独使用）" };
        root.Options.Add(completionOption);
        root.Options.Add(manOption);

        var structure = new Option<bool>("--structure") { Description = "配合 diff 比较两个文件的结构，隐藏值" };
        var pointer = new Option<string?>("--pointer")
        {
            Description = "配合 diff 或 --baseline 选择同一路径的子树",
            Arity = ArgumentArity.ExactlyOne, HelpName = "pointer",
        };
        var baseline = new Option<string?>("--baseline")
        {
            Description = "以一个普通 JSON 文件为基准，逐项比较文件或 JSONL 记录的结构",
            Arity = ArgumentArity.ExactlyOne, HelpName = "file",
        };
        root.Options.Add(baseline);
        root.Options.Add(structure);
        root.Options.Add(pointer);
        return new GlobalOptions(
            jsonOption, quietOption, verboseOption, noColorOption, prettyOption, duplicateKeysOption, getOption,
            assertionsOption, expectTypeOption, sortKeysOption, inputFormatOption, completionOption, manOption, structure, pointer, baseline);
    }
}
