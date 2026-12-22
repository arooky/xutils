using System.CommandLine;
using System.Globalization;

namespace Jsoncheck;

internal static partial class CommandRuntime
{
    internal static bool QualityRequested(ParseResult parsed, GlobalOptions options)
        => parsed.GetResult(options.Quality) is { Implicit: false }
            || parsed.GetResult(options.Rules) is { Implicit: false }
            || parsed.GetResult(options.SampleLimit) is { Implicit: false };

    internal static int QualityFailure(bool json, string code, int exit)
    {
        string message = code switch
        {
            "invalid_pointer" => "请检查 JSON Pointer 的开头与转义。",
            "invalid_encoding" => "请将规则文件保存为 UTF-8。",
            "invalid_rules" => "质量规则无效。请核对 jsoncheck.rules.v1 格式、断言和大小限制。",
            "invalid_path" or "not_a_file" => "请为 --rules 指定有效的本地普通文件。",
            "not_found" => "找不到质量规则文件。",
            "permission_denied" => "无法读取质量规则文件，请检查权限和文件占用。",
            _ => "质量汇总须指定 --input-format jsonl --quality。每个指针只声明一次，--sample-limit 取 0 至 100。--rules 只接受一个文件，不能与内联检查同用。",
        };
        if (json) Console.WriteLine(JsonOut.Quality(null, code, message));
        else Console.Error.WriteLine("jsoncheck: " + message);
        return exit;
    }

    private static QualityRules ReadRules(string path)
    {
        // 不把规则路径交给 stdin 分支，也不接受网络或设备命名空间。
        if (path.Contains("://", StringComparison.Ordinal)
            || path.Length >= 2 && path[0] is '/' or '\\' && path[1] is '/' or '\\')
            throw JsoncheckException.InvalidPath("请使用本地规则文件。");
        return WithFileAccess(path, () =>
        {
            using var file = OpenRegularFile(path);
            var bytes = new byte[QualityRules.MaxBytes + 1];
            int count = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            return QualityRules.Parse(bytes.AsMemory(0, count));
        });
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

        AssertionPlan plan;
        long? minRecords = null;
        if (parsed.GetResult(options.Rules) is { Implicit: false } rules)
        {
            if (rules.IdentifierTokenCount != 1 || rules.Tokens.Count != 1
                || parsed.GetResult(options.Assertions) is { Implicit: false }
                || parsed.GetResult(options.ExpectType) is { Implicit: false }
                || parsed.GetResult(options.DuplicateKeys) is { Implicit: false })
                throw JsoncheckException.Usage("规则文件不能与内联检查同用。");
            var checks = ReadRules(rules.Tokens[0].Value);
            ctx = ctx with { ExpectType = checks.ExpectType, DuplicateKeys = checks.DuplicateKeys };
            plan = checks.Plan;
            minRecords = checks.MinRecords;
        }
        else
        {
            plan = ctx.ReadAssertions(parsed, options.Assertions) ?? new([PointerAssertion.Parse("")]);
            if (plan.Assertions.Select(a => a.Pointer).Distinct(StringComparer.Ordinal).Count() != plan.Assertions.Count)
                throw JsoncheckException.Usage("质量报告的每个指针只能声明一次。");
        }
        ctx = ctx with { Assertions = plan, InputFormat = "jsonl" };
        var report = new QualityReport(plan.Assertions, limit, minRecords);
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
