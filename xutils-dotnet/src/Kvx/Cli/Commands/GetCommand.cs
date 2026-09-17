using System.CommandLine;

namespace Kvx;

/// <summary>get 子命令：取一个键的值（设计文档 §2.2）。</summary>
internal static class GetCommand
{
    public const string Examples = """
        示例:
          kvx get app.env DB_HOST
          kvx get --json app.env DB_HOST
        """;

    public static Command Build(GlobalOptions globals)
    {
        var fileArgument = new Argument<string>("file")
        {
            Description = "kv 文件路径；- 表示从 stdin 读取整个文档",
        };
        var keyArgument = new Argument<string>("key")
        {
            Description = "要读取的键名（大小写敏感）",
        };
        var command = new Command("get", "读取简单 key=value 文件中的一个键");
        command.Arguments.Add(fileArgument);
        command.Arguments.Add(keyArgument);
        command.SetAction(parseResult => CommandRuntime.Get(parseResult, globals, fileArgument, keyArgument));
        return command;
    }
}
