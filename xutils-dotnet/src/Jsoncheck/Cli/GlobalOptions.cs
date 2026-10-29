using System.CommandLine;
using System.CommandLine.Parsing;

namespace Jsoncheck;

/// <summary>
/// 全局选项集合（conventions §1.2 保留 flag；只读校验，无 --dry-run）。
/// jsoncheck 为平坦设计（无子命令），故选项不需 Recursive。
/// </summary>
internal sealed record GlobalOptions(
    Option<bool> Json,
    Option<bool> Quiet,
    Option<int> Verbose,
    Option<bool> NoColor,
    Option<bool> Pretty,
    Option<bool> DuplicateKeys,
    Option<string?> Get,
    Option<string> ExpectType,
    Option<bool> SortKeys,
    Option<string> InputFormat)
{
    /// <summary>构建全局选项并挂载到根命令。</summary>
    internal static GlobalOptions AttachTo(System.CommandLine.RootCommand root)
    {
        var jsonOption = new Option<bool>("--json")
        {
            Description = "机器可读输出：单文件为 envelope，多文件为 JSONL（每文件一行完整 envelope）",
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "只输出结果本身：单文件一行 valid 或 invalid；多文件每文件一行",
        };
        var verboseOption = new Option<int>("--verbose", "-v")
        {
            Description = "详细模式（说明写 stderr）：校验失败时追加出错行摘录",
            Arity = ArgumentArity.Zero,
            CustomParser = result => result.Parent is OptionResult optionResult
                ? optionResult.IdentifierTokenCount
                : 0,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "禁用颜色（同时尊重 NO_COLOR 环境变量与非 TTY 检测）",
        };
        var prettyOption = new Option<bool>("--pretty")
        {
            Description = "只读美化打印到 stdout（仅单文档，不改文件）",
        };
        var duplicateKeysOption = new Option<bool>("--duplicate-keys")
        {
            Description = "报告重复对象键（未开启时不报告、不当失败）",
        };
        var getOption = new Option<string?>("--get")
        {
            Description = "按 RFC 6901 JSON Pointer 取出节点；引用的对象成员不唯一时求值失败，不返回候选值（仅单文档，只读取、不写回）",
            Arity = ArgumentArity.ExactlyOne,
        };
        var expectTypeOption = new Option<string>("--expect-type")
        {
            Description = "断言原文档根类型：object、array、string、number、boolean 或 null（true/false 都是 boolean）",
            HelpName = "type",
            Arity = ArgumentArity.ExactlyOne,
            // 直接取 token 原文。不能把参数字符串 "null" 解析成未指定。
            CustomParser = result => result.Tokens.Count == 0 ? "" : result.Tokens[0].Value,
        };
        expectTypeOption.AcceptOnlyFromAmong("object", "array", "string", "number", "boolean", "null");
        var sortKeysOption = new Option<bool>("--sort-keys")
        {
            Description = "配合 --pretty：递归按键名（Ordinal）稳定排序对象成员；数组顺序不变，只读不写回",
        };
        var inputFormatOption = new Option<string>("--input-format")
        {
            Description = "输入格式：json（默认，整份文档）或 jsonl（按 LF 分帧）。不按扩展名或内容猜测",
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
        root.Options.Add(expectTypeOption);
        root.Options.Add(inputFormatOption);

        return new GlobalOptions(
            jsonOption, quietOption, verboseOption, noColorOption, prettyOption, duplicateKeysOption, getOption,
            expectTypeOption, sortKeysOption, inputFormatOption);
    }
}
