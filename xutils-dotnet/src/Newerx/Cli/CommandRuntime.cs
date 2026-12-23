using System.CommandLine;
using System.CommandLine.Parsing;

namespace Newerx;

/// <summary>
/// 命令运行骨架：读取两个文件或目录节点的 mtime、调用纯函数核心、双轨输出与异常映射（conventions §3）。
/// 装配由 Cli/Commands/RootCommand 负责，执行编排收敛到本类。读 mtime 是 I/O。
/// </summary>
internal static class CommandRuntime
{
    /// <summary>执行一次比较并写出人类轨或 envelope；返回进程退出码。</summary>
    internal static int Execute(
        ParseResult parseResult,
        GlobalOptions globals,
        Argument<string> firstArgument,
        Argument<string> secondArgument,
        Option<string?> toleranceOption,
        Option<bool> recursiveOption,
        string[] literalPaths)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            int? documentation = DocumentationMode.TryExecute(parseResult, globals, firstArgument, secondArgument, toleranceOption, recursiveOption, literalPaths);
            if (documentation is not null) return documentation.Value;
            string[] paths = new[] {parseResult.GetValue(firstArgument), parseResult.GetValue(secondArgument)}
                .Where(value=>value is not null).Select(value=>value!).Concat(literalPaths).ToArray();
            if (paths.Length != 2) throw NewerxException.Usage("需要且只接受两个路径；例如 newerx source.txt build.txt。");
            string first=paths[0], second=paths[1];

            string? toleranceText = parseResult.GetValue(toleranceOption);
            TimeSpan tolerance = toleranceText is null ? TimeSpan.Zero : DurationParser.Parse(toleranceText);
            bool recursive = parseResult.GetValue(recursiveOption);

            ValidatePathToken(first);
            ValidatePathToken(second);

            NewerReport report = recursive
                ? CompareTrees(first, second, tolerance)
                : CompareNodes(first, second, tolerance);
            WriteResult(ctx, report);
            return report.Newer == NewerSide.First ? ExitCodes.Ok : ExitCodes.ResultNo;
        }
        catch (NewerxException e)
        {
            return Fail(ctx, e);
        }
    }

    private static void ValidatePathToken(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw NewerxException.InvalidPath("路径不能为空");
        }
    }

    /// <summary>缺省路径：只读两个节点自身。不进入树扫描。</summary>
    private static NewerReport CompareNodes(string first, string second, TimeSpan tolerance)
    {
        DateTime firstMtime = ReadMtimeUtc(first);
        DateTime secondMtime = ReadMtimeUtc(second);
        NewerSide newer = NewerCompare.Compare(firstMtime, secondMtime, tolerance);
        return new NewerReport(first, second, firstMtime, secondMtime, newer);
    }

    /// <summary>
    /// 先确认两侧都是非重解析点目录，再分别扫描。任一侧失败则整次比较失败，不宣布赢家。
    /// </summary>
    private static NewerReport CompareTrees(string first, string second, TimeSpan tolerance)
    {
        using MetadataNode firstRoot = TreeMtime.OpenRecursiveRoot(first);
        using MetadataNode secondRoot = TreeMtime.OpenRecursiveRoot(second);
        EffectiveMtime firstNode = TreeMtime.ReadEffective(firstRoot);
        EffectiveMtime secondNode = TreeMtime.ReadEffective(secondRoot);
        NewerSide newer = NewerCompare.Compare(firstNode.MtimeUtc, secondNode.MtimeUtc, tolerance);
        return new NewerReport(
            first,
            second,
            firstNode.MtimeUtc,
            secondNode.MtimeUtc,
            newer,
            firstNode.EvidencePath,
            secondNode.EvidencePath);
    }

    /// <summary>属性与时间来自同一个元数据句柄；不读取内容，不跟最终重解析点。</summary>
    private static DateTime ReadMtimeUtc(string path)
    {
        using MetadataNode node = MetadataNode.Open(path);
        if (node.IsLink) throw NewerxException.NotAFile(path);
        return node.MtimeUtc;
    }

    private static void WriteResult(RunContext ctx, NewerReport report)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope(report));
            return;
        }

        Console.Write(ctx.Quiet
            ? report.ToQuietLine() + "\n"
            : report.ToHumanBlock(ctx.Color, verbose: ctx.Verbose >= 1));
    }

    private static int Fail(RunContext ctx, NewerxException e)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.FailEnvelope(e));
        }
        else
        {
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {e.Message}");
        }

        return e.ExitCode;
    }
}
