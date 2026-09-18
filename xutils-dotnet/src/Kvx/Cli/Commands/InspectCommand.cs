using System.CommandLine;

namespace Kvx;

/// <summary>inspect 子命令：列出文件中的键（设计文档 §2.2）。</summary>
internal static class InspectCommand
{
    public const string Examples = """
        示例:
          kvx inspect app.env
          kvx inspect --json app.env
          kvx inspect --format toml app.toml
        """;

    public static Command Build(GlobalOptions globals)
    {
        var fileArgument = new Argument<string>("file")
        {
            Description = "kv 文件路径；- 表示从 stdin 读取整个文档",
        };
        var command = new Command("inspect", "列出简单 key=value 文件中的键（默认不打印值）");
        command.Arguments.Add(fileArgument);
        command.SetAction(parseResult => CommandRuntime.Inspect(parseResult, globals, fileArgument));
        return command;
    }
}
