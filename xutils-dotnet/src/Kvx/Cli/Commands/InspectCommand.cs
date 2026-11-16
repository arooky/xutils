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
          kvx inspect --format auto app.toml
          kvx inspect --format yaml app.yaml
        """;

    public static Command Build(GlobalOptions globals)
    {
        var fileArgument = new Argument<string>("file")
        {
            Description = "kv 文件路径；- 表示从 stdin 读取整个文档",
        };
        var command = new Command("inspect", "列出简单 key=value 文件中的键（默认不打印值）");
        command.Arguments.Add(fileArgument);
        // 与根命令共享同一选项实例，子命令前后两种写法都成立；不挂到 completion / man。
        command.Options.Add(globals.Format);
        command.Options.Add(globals.Reveal);
        command.SetAction(parseResult => CommandRuntime.Inspect(parseResult, globals, fileArgument));
        return command;
    }
}
