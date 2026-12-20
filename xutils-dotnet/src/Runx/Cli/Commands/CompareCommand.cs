using System.CommandLine;
using System.CommandLine.Parsing;

namespace Runx;

internal static class CompareCommand
{
    public const string Examples = """
        示例（以下两次执行需要 dotnet，写入时请使用新目录）:
          runx --out before -- dotnet --version
          runx --out after -- dotnet --version
          runx compare before after
          runx compare before after --text-diff --json
          runx compare before after --byte-diff --json
        已有 Driftx 差异报告和对应两次 dotnet 查找报告时：
          runx compare before after --drift-report delta.json
          runx compare before after --which-before left.json --which-after right.json --json
        """;

    internal static Command Build(GlobalOptions globals, ToolOptions tools, bool separator)
    {
        var before = new Argument<string>("before");
        var after = new Argument<string>("after");
        var text = new Option<bool>("--text-diff") { Description = "显示有限前缀中的首个差异行号" };
        var bytes = new Option<bool>("--byte-diff") { Description = "定位两路完整输出的首差字节偏移（从 0 开始）" };
        var drift = new Option<string>("--drift-report") { Description = "Driftx diff JSON 报告" };
        var whichBefore = new Option<string>("--which-before") { Description = "前次 Whichx 查找报告" };
        var whichAfter = new Option<string>("--which-after") { Description = "后次 Whichx 查找报告" };
        var command = new Command("compare", "只读比较两份执行记录") { before, after, text, bytes, drift, whichBefore, whichAfter };
        command.SetAction(p =>
        {
            var context = RunContext.From(p, globals);
            if (separator || ShowRuntime.ExecutionOptionSpecified(p, globals, tools)
                || p.GetResult(tools.TailBytes) is { Implicit: false }
                || new Option[] { drift, whichBefore, whichAfter }.Any(o => p.GetResult(o) is OptionResult { IdentifierTokenCount: > 1 }))
                return Usage(context.Json);

            string? delta = p.GetValue(drift), a = p.GetValue(whichBefore), b = p.GetValue(whichAfter);
            if ((a is null) != (b is null) || delta == "" || a == "" || b == "")
                return Fail(context.Json, RunxException.Usage("报告路径不能为空，--which-before 和 --which-after 须成对指定。"));
            ComparisonInputs? reports = delta is null && a is null ? null : new(delta, a, b);
            Comparison result;
            try
            {
                result = RecordComparison.Compare(p.GetRequiredValue(before), p.GetRequiredValue(after),
                    p.GetValue(text), p.GetValue(bytes), reports);
            }
            catch (RunxException error)
            {
                // 诊断模式不向外传递可能含记录路径的消息。
                if ((reports is not null || p.GetValue(bytes)) && error.Code is "record_not_found" or "permission_denied" or "invalid_record")
                    return Fail(context.Json, new RunxException(error.Code, error.Code switch
                    {
                        "record_not_found" => "找不到执行记录",
                        "permission_denied" => "无权读取记录或报告",
                        _ => "执行记录无效或未发布",
                    }, error.ExitCode));
                return Fail(context.Json, error);
            }
            catch (IOException)
            {
                return Fail(context.Json, new RunxException("compare_io", "读取比较记录失败", ExitCodes.CompareIo));
            }

            try
            {
                Console.Write(context.Json ? JsonOut.Compare(result) + "\n" : result.Render(context.Quiet, context.Verbose > 0));
                return result.Equal ? ExitCodes.Ok : ExitCodes.ResultNo;
            }
            catch (IOException)
            {
                Console.Error.WriteLine("写入比较结果失败");
                return ExitCodes.CompareIo;
            }
        });
        return command;
    }

    internal static int Usage(bool json)
        => Fail(json, RunxException.Usage("请指定两个记录目录，查看 runx compare --help 获取示例。"));

    private static int Fail(bool json, RunxException error)
    {
        if (json) Console.WriteLine(JsonOut.FailEnvelope(error, "compare"));
        else Console.Error.WriteLine(error.Message);
        return error.ExitCode;
    }
}
