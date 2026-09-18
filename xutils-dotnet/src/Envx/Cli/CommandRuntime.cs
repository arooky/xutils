using System.CommandLine;
using System.CommandLine.Parsing;

namespace Envx;

/// <summary>
/// 命令运行骨架：读指定目标环境块、可选列出全部或拆分 PATH 类值、双轨输出与异常映射（conventions §3）。
/// 装配由 Cli/Commands/RootCommand 负责，执行编排收敛到本类。环境块与 Directory.Exists 是 I/O。
/// </summary>
internal static class CommandRuntime
{
    /// <summary>执行一次查询或列出并写出人类轨或 envelope；返回进程退出码。</summary>
    internal static int Execute(
        ParseResult parseResult,
        GlobalOptions globals,
        Argument<string?> nameArgument)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            string? parsedTarget = EnvTarget.Parse(ctx.Target);
            if (parsedTarget is null)
            {
                throw EnvxException.InvalidTarget($"unknown target '{ctx.Target}'");
            }

            EnvTarget.EnsureSupported(parsedTarget);
            EnvironmentVariableTarget bclTarget = EnvTarget.ToBcl(parsedTarget);

            string? name = parseResult.GetValue(nameArgument);
            if (name is null)
            {
                if (ctx.Split)
                {
                    throw EnvxException.Usage("--split requires a variable name");
                }

                EnvListReport listed = ReadAll(bclTarget, parsedTarget);
                WriteList(ctx, listed);
                return ExitCodes.Ok;
            }

            if (name != "-" && name.StartsWith('-'))
            {
                throw EnvxException.Usage($"unknown option '{name}'");
            }

            string? invalid = EnvName.InvalidReason(name);
            if (invalid is not null)
            {
                throw EnvxException.InvalidName(invalid);
            }

            string? value = ReadVariable(name, bclTarget, parsedTarget);
            bool exists = value is not null;
            IReadOnlyList<EnvEntry>? entries = null;
            if (ctx.Split && exists)
            {
                entries = SplitEntries(value!);
            }

            var report = new EnvReport(name, exists, value, parsedTarget, ctx.Split, entries);
            WriteResult(ctx, report);
            return exists ? ExitCodes.Ok : ExitCodes.ResultNo;
        }
        catch (EnvxException e)
        {
            return Fail(ctx, e);
        }
    }

    /// <summary>读指定目标环境块。返回 null 表示未设置；空字符串表示已设置且值为空。</summary>
    private static string? ReadVariable(string name, EnvironmentVariableTarget target, string token)
    {
        try
        {
            return Environment.GetEnvironmentVariable(name, target);
        }
        catch (ArgumentException)
        {
            throw EnvxException.InvalidName("name is invalid");
        }
        catch (PlatformNotSupportedException)
        {
            throw EnvxException.UnsupportedTarget($"target '{token}' is not supported on this OS");
        }
    }

    /// <summary>枚举指定目标环境块全部变量，按名字 Ordinal 排序。环境块是 I/O。</summary>
    private static EnvListReport ReadAll(EnvironmentVariableTarget target, string token)
    {
        System.Collections.IDictionary vars;
        try
        {
            vars = Environment.GetEnvironmentVariables(target);
        }
        catch (PlatformNotSupportedException)
        {
            throw EnvxException.UnsupportedTarget($"target '{token}' is not supported on this OS");
        }

        var list = new List<EnvVariable>(vars.Count);
        foreach (System.Collections.DictionaryEntry entry in vars)
        {
            string key = (string)entry.Key!;
            string value = entry.Value as string ?? "";
            list.Add(new EnvVariable(key, value));
        }

        list.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return new EnvListReport(token, list);
    }

    /// <summary>
    /// 拆分已设置的值并探测每个目录是否存在。探测失败按 missing，不改退出码。
    /// </summary>
    private static IReadOnlyList<EnvEntry> SplitEntries(string value)
    {
        bool isWindows = OperatingSystem.IsWindows();
        IReadOnlyList<string> tokens = PathLikeSplit.Tokenize(value, isWindows);
        IReadOnlyList<int?> duplicates = PathLikeSplit.DuplicateOf(tokens, isWindows);
        var entries = new EnvEntry[tokens.Count];
        for (int i = 0; i < tokens.Count; i++)
        {
            entries[i] = new EnvEntry(i + 1, tokens[i], Missing: !DirectoryExists(tokens[i]), duplicates[i]);
        }

        return entries;
    }

    private static bool DirectoryExists(string path)
    {
        try
        {
            return Directory.Exists(path);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void WriteResult(RunContext ctx, EnvReport report)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope(report));
            return;
        }

        Console.Write(ctx.Quiet
            ? report.ToQuietText()
            : report.ToHumanBlock(ctx.Color, verbose: ctx.Verbose >= 1));
    }

    private static void WriteList(RunContext ctx, EnvListReport report)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.ListEnvelope(report));
            return;
        }

        Console.Write(ctx.Quiet ? report.ToQuietText() : report.ToHumanText());
    }

    private static int Fail(RunContext ctx, EnvxException e)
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
