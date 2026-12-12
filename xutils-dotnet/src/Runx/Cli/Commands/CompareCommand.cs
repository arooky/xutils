using System.CommandLine;

namespace Runx;

internal static class CompareCommand
{
    public const string Examples = """
        示例（以下两次执行需要 dotnet，写入时请使用新目录）:
          runx --out before -- dotnet --version
          runx --out after -- dotnet --version
          runx compare before after
          runx compare before after --text-diff --json
        """;

    internal static Command Build(GlobalOptions globals, ToolOptions tools, bool separator)
    {
        var before = new Argument<string>("before");
        var after = new Argument<string>("after");
        var text = new Option<bool>("--text-diff") { Description = "显示有限前缀中的首个差异行号" };
        var command = new Command("compare", "只读比较两份执行记录") { before, after, text };
        command.SetAction(p =>
        {
            var context = RunContext.From(p, globals);
            if (separator || ShowRuntime.ExecutionOptionSpecified(p, globals, tools)
                || p.GetResult(tools.TailBytes) is { Implicit: false })
                return Usage(context.Json);

            Comparison result;
            try
            {
                result = RecordComparison.Compare(p.GetRequiredValue(before), p.GetRequiredValue(after), p.GetValue(text));
            }
            catch (RunxException error) { return Fail(context.Json, error); }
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
