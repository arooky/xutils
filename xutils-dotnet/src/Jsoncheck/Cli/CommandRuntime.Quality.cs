using System.CommandLine;
using System.Globalization;

namespace Jsoncheck;

internal static partial class CommandRuntime
{
    internal static bool QualityRequested(ParseResult parsed, GlobalOptions options)
        => parsed.GetResult(options.Quality) is { Implicit: false }
            || parsed.GetResult(options.SampleLimit) is { Implicit: false };

    internal static int QualityFailure(bool json, string code, int exit)
    {
        string message = code == "invalid_pointer" ? "请检查 JSON Pointer 的开头与转义。"
            : "质量汇总须指定 --input-format jsonl --quality。每个指针只声明一次，--sample-limit 取 0 至 100。请查看 --help 核对互斥选项。";
        if (json) Console.WriteLine(JsonOut.Quality(null, code, message));
        else Console.Error.WriteLine("jsoncheck: " + message);
        return exit;
    }

    private static int SummarizeQuality(RunContext ctx, ParseResult parsed, GlobalOptions options, string[] files)
    {
        Option[] incompatible = [options.Get, options.Pretty, options.SortKeys, options.Structure,
            options.Pointer, options.Baseline, options.Man, options.Completion];
        int limit = 10;
        if (parsed.GetResult(options.Quality) is not { IdentifierTokenCount: 1, Implicit: false }
            || RunContext.ReadInputFormat(parsed, options.InputFormat) != "jsonl"
            || incompatible.Any(o => parsed.GetResult(o) is { Implicit: false }) || ContainsStdinMix(files)
            || parsed.GetResult(options.SampleLimit) is { Implicit: false } requested
                && (requested.IdentifierTokenCount != 1
                    || !int.TryParse(parsed.GetValue(options.SampleLimit), NumberStyles.None, CultureInfo.InvariantCulture, out limit)
                    || limit is < 0 or > 100))
            throw JsoncheckException.Usage("无效的质量报告参数。");

        AssertionPlan plan = ctx.ReadAssertions(parsed, options.Assertions) ?? new([PointerAssertion.Parse("")]);
        if (plan.Assertions.Select(a => a.Pointer).Distinct(StringComparer.Ordinal).Count() != plan.Assertions.Count)
            throw JsoncheckException.Usage("质量报告的每个指针只能声明一次。");
        ctx = ctx with { Assertions = plan, InputFormat = "jsonl" };
        var report = new QualityReport(plan.Assertions, limit);
        if (files.Length == 0) files = ["-"];
        for (int i = 0; i < files.Length; i++)
        {
            string file = files[i];
            try
            {
                if (string.IsNullOrWhiteSpace(file)) throw JsoncheckException.InvalidPath("输入路径无效");
                WithInput(file, stream =>
                {
                    foreach (var frame in JsonlFramer.Read(stream))
                        report.Count(i + 1, CheckRecord(ctx, file, frame));
                    return 0;
                });
            }
            catch (JsoncheckException error) { report.InputError(i + 1, error); }
            catch (Exception e) when (file == "-" && e is IOException or UnauthorizedAccessException)
            { report.InputError(i + 1, JsoncheckException.PermissionDenied(file)); }
        }
        if (ctx.Json) WriteStdoutLine(JsonOut.Quality(report, report.ErrorCode, "记录校验失败或输入不完整，请查看汇总与样本。"));
        else WriteStdout(report.Format(ctx.Quiet));
        return report.ExitCode;
    }
}
