using System.CommandLine;

namespace Pathx;

/// <summary>man 子命令：内嵌 roff 手册页输出（设计文档 §2.6）。输出是文档工件而非路径数据。</summary>
internal static class ManCommand
{
    /// <summary>man 的示例段（设计文档 §2.6 man 代码块）。</summary>
    public const string Examples = """
        示例:
          pathx man > pathx.1                       # 生成 man 页源文件
          pathx man | man -l -                      # Linux 下直接预览（man-db 的 -l 读 stdin）
        """;

    public static Command Build(GlobalOptions globals)
    {
        // 无参数：13 命令单页形态；多余参数 → 解析错误 → 退出码 2（§2.6 man 签名）
        var command = new Command("man", "Man 手册页输出：输出内嵌 roff 模板（man 1 格式）到 stdout（重定向到 man 目录或管道预览）");

        command.SetAction(parseResult =>
        {
            RunContext ctx = RunContext.From(parseResult, globals);
            // 输出是文档工件而非路径数据：--json / -0 / --as 显式传入一律用法错误，
            // 不采纳静默降级（与 completion 既有裁决一致，§2.6）；--read0 由解析层统一拦截
            if (ctx.Json)
            {
                return CommandRuntime.UsageError(ctx, "man: 不接受 --json（输出是文档工件，无 JSON 形态）");
            }
            if (ctx.Zero)
            {
                return CommandRuntime.UsageError(ctx, "man: 不接受 -0/--zero（输出是多行文档，不是路径列表）");
            }
            if (CliValidation.AsSpecified(parseResult))
            {
                return CommandRuntime.UsageError(ctx, "man: 不接受 --as（文档内容与路径风格无关）");
            }
            Console.Write(ManPage.Text);
            return ExitCodes.Ok;
        });
        return command;
    }
}
