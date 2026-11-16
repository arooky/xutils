using System.CommandLine;

namespace Kvx;

/// <summary>get 子命令：取一个键的值（设计文档 §2.2）。</summary>
internal static class GetCommand
{
    public const string Examples = """
        示例:
          kvx get app.env DB_HOST
          kvx get --json app.env DB_HOST
          kvx get app.ini database.host
          kvx get --section database app.ini host
          kvx get --format toml app.toml database.host
          kvx get --format auto --section database app.ini host
          kvx get --format yaml --section database.connection app.yaml host
        """;

    public static Command Build(GlobalOptions globals)
    {
        var fileArgument = new Argument<string>("file")
        {
            Description = "kv 文件路径；- 表示从 stdin 读取整个文档",
        };
        var keyArgument = new Argument<string>("key")
        {
            Description = "要读取的键名或限定名 section.key（大小写敏感）",
        };
        var sectionOption = new Option<string?>("--section")
        {
            Description = "节名；与 <key> 组成限定名 section.key。env/INI 可含点，TOML 表名不含点，YAML 为点分父路径",
            HelpName = "name",
        };
        var command = new Command("get", "读取简单 key=value 文件中的一个键");
        command.Arguments.Add(fileArgument);
        command.Arguments.Add(keyArgument);
        command.Options.Add(sectionOption);
        command.Options.Add(globals.Format);
        command.Options.Add(globals.Reveal);
        command.SetAction(parseResult =>
            CommandRuntime.Get(parseResult, globals, fileArgument, keyArgument, sectionOption));
        return command;
    }
}
