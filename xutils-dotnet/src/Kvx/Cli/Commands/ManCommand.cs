using System.CommandLine;

namespace Kvx;

/// <summary>man 子命令：内嵌 roff 手册页输出（设计文档 §2.7）。输出是文档工件而非查询数据。</summary>
internal static class ManCommand
{
    public const string Examples = """
        示例:
          kvx man                      # 输出 roff 手册页到 stdout
          kvx man | man -l -           # 直接用 man 阅读器预览
        """;

    public static Command Build(GlobalOptions globals)
    {
        // 无参数。多余参数 → 解析错误 → 退出码 2（§2.7）
        var command = new Command("man", "Man 手册页输出：输出内嵌 roff 模板到 stdout");

        command.SetAction(parseResult =>
        {
            if (ArtifactCommands.Reject(parseResult, globals, "man", "文档工件") is int rejected)
            {
                return rejected;
            }

            Console.Write(ManPage.Text);
            return ExitCodes.Ok;
        });
        return command;
    }
}
