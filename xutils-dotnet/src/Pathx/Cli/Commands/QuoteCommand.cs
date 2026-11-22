using System.CommandLine;

namespace Pathx;

/// <summary>quote 子命令：shell 引用/转义（设计文档 §2.3）。不修改路径内容，仅按目标 shell 规则表达。</summary>
internal static class QuoteCommand
{
    /// <summary>quote 的示例段。</summary>
    public const string Examples = """
        示例:
          pathx quote "D:\Program Files\App" --shell powershell # → 'D:\Program Files\App'
          pathx quote "/tmp/a b's file" --shell bash           # → '/tmp/a b'\''s file'
          pathx quote "a b" --shell bash --raw                 # → a\ b
        注意:
          cmd 仅用于直接调用原生程序；含 %、!、双引号、NUL、CR/LF 时 unquotable/3；不适用于 CALL、二次解析或内建命令。
        """;

    public static Command Build(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要引用的字符串；使用 - 从 stdin 逐行读入",
        };
        var shellOption = new Option<string>("--shell")
        {
            Description = "目标 shell（默认 auto：按 PSModulePath / SHELL 环境线索探测，再按平台回退）",
            DefaultValueFactory = _ => PathQuote.Auto,
            HelpName = "auto|bash|powershell|cmd",
        };
        shellOption.AcceptOnlyFromAmong(
            PathQuote.Auto, PathQuote.Bash, PathQuote.PowerShell, PathQuote.Cmd);
        var rawOption = new Option<bool>("--raw")
        {
            Description = "仅转义特殊字符、不加外层引号（bash / powershell 有效；cmd 下不支持）",
        };
        var command = new Command("quote", "shell 引用：输出可安全粘贴到目标 shell 的引用/转义形式（不修改路径内容）");
        command.Arguments.Add(pathArgument);
        command.Options.Add(shellOption);
        command.Options.Add(rawOption);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            string requested = parseResult.GetRequiredValue(shellOption);
            bool raw = parseResult.GetValue(rawOption);
            RunContext ctx = RunContext.From(parseResult, globals);
            if (CliValidation.AsSpecified(parseResult))
            {
                return CommandRuntime.UsageError(ctx, "quote: 不接受 --as（不解释路径结构，仅按字符转义）");
            }

            string shell = requested;
            if (requested == PathQuote.Auto)
            {
                shell = PathQuote.DetectShellFromEnvironment();
                if (ctx.Verbose && !ctx.Quiet)
                {
                    Console.Error.WriteLine($"pathx: --shell auto 探测结果 {shell}（依据：PSModulePath / SHELL / 平台回退）");
                }
            }
            if (shell == PathQuote.Cmd && raw)
            {
                // cmd 无通用逐字符转义机制，伪 raw 形式有安全隐患 → 显式拒绝（§2.3 quote）
                return CommandRuntime.UsageError(ctx, "quote: --shell cmd 不支持 --raw（cmd 无安全的逐字符转义机制）");
            }

            return path == "-"
                ? CommandRuntime.RunStdinBatch(ctx, line => PathQuote.Quote(line, shell, raw))
                : CommandRuntime.RunSingle("quote", ctx, () => PathQuote.Quote(path, shell, raw));
        });
        return command;
    }
}
