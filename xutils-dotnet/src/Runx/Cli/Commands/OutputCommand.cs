using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;

namespace Runx;

internal static class OutputCommand
{
    internal const string Help = """
        runx output <dir> [--stream stdout|stderr] [--offset N] [--limit N] [--raw] [--json] [-q] [-v] [--no-color]

        从 --out 记录目录读取历史输出。默认流 stdout、字节偏移 0、预览上限 4096。
        --limit 接受 1..1048576；--raw 省略上限时导出至 EOF，只接受管道或重定向。
        --json 写结构化结果，与 --raw 互斥。base64 与文本预览可能含秘密。
        -q, --quiet 只显示转义后的预览。-v, --verbose 向 stderr 显示读取元数据。
        --no-color 禁用颜色。-h, --help 显示帮助。

        示例（先执行 runx --out runx-out -- dotnet --version）：
        """;

    internal const string Examples = "\n  runx output runx-out --stream stdout --offset 0 --limit 4 --json\n  runx output runx-out --stream stderr -q\n";

    internal static Command Build(GlobalOptions globals, ToolOptions tools, bool separator)
    {
        var dir = new Argument<string>("dir") { Description = "已有的 --out 记录目录" };
        var stream = new Option<string>("--stream") { Description = "选择 stdout（默认）或 stderr" };
        var offset = new Option<string>("--offset") { Description = "原始字节偏移，默认 0" };
        var limit = new Option<string>("--limit") { Description = "1..1048576 字节，默认预览 4096，raw 默认至 EOF" };
        var raw = new Option<bool>("--raw") { Description = "向管道或重定向导出原始字节" };
        var cmd = new Command("output", "只读预览或导出历史捕获") { dir, stream, offset, limit, raw };
        cmd.SetAction(p =>
        {
            var ctx = RunContext.From(p, globals);
            bool binary = p.GetValue(raw);
            try
            {
                if (separator || ShowRuntime.ExecutionOptionSpecified(p, globals, tools)
                    || p.GetResult(tools.TailBytes) is { Implicit: false }
                    || new Option[] { stream, offset, limit }.Any(o => p.GetResult(o) is OptionResult { IdentifierTokenCount: > 1 }))
                    throw RunxException.Usage("output 的参数组合无效");
                if (binary && (ctx.Json || !Console.IsOutputRedirected))
                    throw RunxException.Usage("--raw 需要重定向 stdout，且不能与 --json 同用");

                string name = p.GetValue(stream) ?? "stdout";
                if (name is not ("stdout" or "stderr"))
                    throw new RunxException("invalid_stream", "--stream 仅接受 stdout 或 stderr", ExitCodes.InvalidInput);
                long start = Number(p.GetValue(offset), 0, long.MaxValue) ?? 0;
                long? count = Number(p.GetValue(limit), 1, 1048576) ?? (binary ? null : 4096L);
                Action<byte[], int>? destination = binary ? RawStdout.Write : null;
                OutputSlice result;
                try
                {
                    result = OutputReader.Read(p.GetRequiredValue(dir), name, start, count, destination);
                }
                catch (IOException)
                {
                    throw new RunxException("output_io", "读取或写入输出失败", ExitCodes.ResultNo);
                }
                if (ctx.Verbose > 0)
                    Console.Error.WriteLine($"{name}: offset={start} bytes={result.Bytes} total={result.TotalBytes}");
                if (!binary)
                    return RawStdout.WriteText(ctx.Json ? JsonOut.Output(result) + "\n" : result.Render(ctx.Quiet), ExitCodes.Ok);
                return ExitCodes.Ok;
            }
            catch (Exception e) when (e is RunxException or IOException or UnauthorizedAccessException)
            {
                var error = e switch
                {
                    RunxException known => known,
                    UnauthorizedAccessException => RunxException.PermissionDenied("output"),
                    _ => new RunxException("output_io", "读取或写入输出失败", ExitCodes.ResultNo),
                };
                if (ctx.Json && !binary && e is not IOException)
                    return RawStdout.WriteText(JsonOut.FailEnvelope(error, "output") + "\n", error.ExitCode);
                else
                    Console.Error.WriteLine(error.Message);
                return error.ExitCode;
            }
        });
        return cmd;
    }

    private static long? Number(string? value, long min, long max)
    {
        if (value is null) return null;
        if (value.Length == 0 || value.Any(c => c is < '0' or > '9')
            || !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed)
            || parsed < min || parsed > max)
            throw new RunxException("invalid_range", "字节范围需要有效的 ASCII 十进制整数", ExitCodes.InvalidInput);
        return parsed;
    }
}
