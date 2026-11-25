using System.CommandLine;
using System.CommandLine.Parsing;

namespace Timex;

/// <summary>按SCL绑定Token身份定位隐式命令来源，不把选项里同值的token误当命令。</summary>
internal static class CommandBinding
{
    internal static string[] Restore(string[] rawArgs, ParseResult parsed,
        Argument<string[]> commandArgument, ResponseFileCache responses)
    {
        Token? first = parsed.GetResult(commandArgument)?.Tokens.FirstOrDefault();
        if (first is null) return [.. parsed.UnmatchedTokens];
        int tokenIndex = -1;
        for (int i = 0; i < parsed.Tokens.Count; i++)
            if (ReferenceEquals(parsed.Tokens[i], first)) { tokenIndex = i; break; }
        if (tokenIndex < 0) throw TimexException.UsageError("无法定位原命令参数；请将被测命令放在 -- 后。");

        // 用同一成熟解析器的冻结响应替换结果定位原始参数区间；兼容=、:、短选项组合与嵌套响应。
        // 二分只解析原始前缀，不运行命令，也不重新读取响应文件。
        int low = 1, high = rawArgs.Length;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            int count = ParserInput.Parse(parsed.CommandResult.Command, rawArgs[..middle], responses).Tokens.Count;
            if (count > tokenIndex) high = middle;
            else low = middle + 1;
        }
        int start = low - 1;
        if (rawArgs[start].StartsWith('@'))
        {
            // 既有响应文件入口按SCL绑定后的参数执行；不能把响应中的命令误恢复为字面@路径。
            return [.. parsed.GetValue(commandArgument) ?? [], .. parsed.UnmatchedTokens];
        }
        return rawArgs[start..];
    }
}
