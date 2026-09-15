using System.CommandLine;

namespace Whichx;

/// <summary>man 子命令：内嵌 roff 手册页输出（设计文档 §2.6）。输出是文档工件而非查询数据。</summary>
internal static class ManCommand
{
    /// <summary>man 的示例段（设计文档 §2.6 man 代码块）。</summary>
    public const string Examples = """
        示例:
          whichx man                      # 输出 roff 手册页到 stdout
          whichx man | man -l -           # 直接用 man 阅读器预览
        """;

    public static Command Build(GlobalOptions globals)
    {
        // 无参数：4 命令单页形态；多余参数 → 解析错误 → 退出码 2（§2.6 man 签名）
        var command = new Command("man", "Man 手册页输出：输出内嵌 roff 模板（man 1 格式）到 stdout（重定向到 man 目录或管道预览）");

        command.SetAction(parseResult =>
        {
            RunContext ctx = RunContext.From(parseResult, globals);
            // 输出是文档工件而非查询数据：--json 显式传入一律用法错误（§2.6 适用矩阵）
            if (ctx.Json)
            {
                Console.Error.WriteLine(
                    $"{ConsoleMode.ErrorPrefix(ctx.Color)} man: 不接受 --json（输出是文档工件，无 JSON 形态）");
                return ExitCodes.Usage;
            }
            if (ctx.Zero)
            {
                Console.Error.WriteLine(
                    $"{ConsoleMode.ErrorPrefix(ctx.Color)} man: 不接受 -0/--zero（输出是多行文档工件，不是记录列表）");
                return ExitCodes.Usage;
            }
            Console.Write(ManPage.Text);
            return ExitCodes.Ok;
        });
        return command;
    }
}
