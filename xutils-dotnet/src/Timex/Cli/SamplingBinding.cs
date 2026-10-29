using System.CommandLine;
using System.CommandLine.Parsing;

namespace Timex;

/// <summary>
/// 读取成对的 <c>--min-time</c> / <c>--max-runs</c>。
/// 缺项、重复、与显式 <c>--runs</c> 冲突在这里抛出用法错误（退出码 2）；
/// 时长与轮次上限的非法值由既有解析器抛出输入无效（退出码 3）。
/// 两项都未出现时返回 null，固定轮次路径保持不变。
/// </summary>
internal static class SamplingBinding
{
    internal readonly record struct Selection(SamplingBudget Budget, string MinTimeText);

    /// <summary>未开启自动采样时返回 null。调用方必须在启动子进程之前调用。</summary>
    internal static Selection? Read(ParseResult parseResult, ToolOptions tools)
    {
        OptionResult? min = parseResult.GetResult(tools.MinTime);
        OptionResult? max = parseResult.GetResult(tools.MaxRuns);
        bool minSet = Specified(min);
        bool maxSet = Specified(max);
        if (minSet)
        {
            RequireOnce(min!, "--min-time", "时长");
        }

        if (maxSet)
        {
            RequireOnce(max!, "--max-runs", "整数");
        }

        if (minSet != maxSet)
        {
            throw TimexException.UsageError("--min-time 与 --max-runs 必须同时指定");
        }

        if (!minSet)
        {
            return null;
        }

        if (Specified(parseResult.GetResult(tools.Runs)))
        {
            throw TimexException.UsageError("--min-time/--max-runs 与显式 --runs 互斥");
        }

        string minText = min!.Tokens[0].Value;
        TimeSpan duration = DurationParser.Parse(minText);
        int maxRuns = SamplingPolicy.ParseMaxRuns(max!.Tokens[0].Value);
        return new Selection(new SamplingBudget(duration.TotalMilliseconds, maxRuns), minText);
    }

    /// <summary>用户在命令行上写出了该选项。未出现时解析器仍可能放一个 Implicit 结果。</summary>
    private static bool Specified(OptionResult? result)
        => result is { Implicit: false, IdentifierTokenCount: > 0 };

    private static void RequireOnce(OptionResult result, string flag, string valueName)
    {
        if (result.IdentifierTokenCount != 1 || result.Tokens.Count != 1)
        {
            throw TimexException.UsageError($"{flag} 只能指定一次，且必须带一个{valueName}");
        }
    }
}
