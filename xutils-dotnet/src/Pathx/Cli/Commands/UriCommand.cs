using System.CommandLine;

namespace Pathx;

/// <summary>uri 子命令：file URI 互转（RFC 8089 + RFC 3986，设计文档 §2.3）。</summary>
internal static class UriCommand
{
    /// <summary>uri 的示例段。</summary>
    public const string Examples = """
        示例:
          pathx uri "D:\a b.txt"                               # → file:///D:/a%20b.txt
          pathx uri --decode "file:///D:/a%20b.txt"            # → D:\a b.txt
          pathx uri "\\server\share\x"                         # → file://server/share/x
        """;

    public static Command Build(GlobalOptions globals)
    {
        var inputArgument = new Argument<string>("path-or-uri")
        {
            Description = "待转换的路径（默认方向）或 file URI（--decode）；使用 - 从 stdin 逐行读入",
        };
        var decodeOption = new Option<bool>("--decode")
        {
            Description = "反向：file URI → 路径（缺省为路径 → URI）",
        };
        var command = new Command("uri", "file URI 互转（RFC 8089 + RFC 3986；方向由 --decode 显式指定）");
        command.Arguments.Add(inputArgument);
        command.Options.Add(decodeOption);

        command.SetAction(parseResult =>
        {
            string input = parseResult.GetRequiredValue(inputArgument);
            bool decode = parseResult.GetValue(decodeOption);
            RunContext ctx = RunContext.From(parseResult, globals);
            if (CliValidation.AsSpecified(parseResult))
            {
                return CommandRuntime.UsageError(ctx, "uri: 不接受 --as（URI 形式由 RFC 固定）");
            }

            UriResult Compute(string value) => decode
                ? PathUri.Decode(value)
                : PathUri.Encode(value, Environment.CurrentDirectory, PathLexical.NativeStyle);

            return input == "-"
                ? CommandRuntime.RunStdinBatch(ctx, Compute)
                : CommandRuntime.RunSingle("uri", ctx, () => Compute(input));
        });
        return command;
    }
}
