using System.CommandLine;

namespace Kvx;

/// <summary>diff 子命令：只读比较两份 kv 映射（设计文档 §2.2）。</summary>
internal static class DiffCommand
{
    public const string Examples = """
        示例:
          kvx diff dev.env prod.env
          kvx --json diff dev.env prod.env
          kvx diff --format toml left.toml right.toml
          kvx diff --format auto left.toml right.toml
          kvx diff --format yaml left.yaml right.yml
          kvx diff - right.env
          kvx diff left.env -
        """;

    public static Command Build(GlobalOptions globals)
    {
        var leftArgument = new Argument<string>("left")
        {
            Description = "左侧 kv 文档；精确 - 表示从 stdin 读取整份文档",
        };
        var rightArgument = new Argument<string>("right")
        {
            Description = "右侧 kv 文档；精确 - 表示从 stdin 读取整份文档",
        };
        var command = new Command("diff", "只读比较两份简单 key=value 文档（最多一侧从 stdin 读取）");
        command.Arguments.Add(leftArgument);
        command.Arguments.Add(rightArgument);
        command.Options.Add(globals.Format);
        command.Options.Add(globals.Reveal);
        command.SetAction(parseResult => CommandRuntime.Diff(parseResult, globals, leftArgument, rightArgument));
        return command;
    }
}
