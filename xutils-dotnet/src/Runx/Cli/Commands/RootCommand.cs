using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Parsing;

namespace Runx;

/// <summary>工具选项（--timeout / --out / --tee / --env / --context / --tail-bytes）。</summary>
internal sealed record ToolOptions(
    Option<string?> Timeout,
    Option<string?> OutDir,
    Option<bool> Tee,
    Option<bool> Env,
    Option<bool> Context,
    Option<string?> TailBytes);

/// <summary>
/// runx 根命令装配：平坦执行路径 + 只读 show 子命令（conventions §1.1）。
/// 全局选项 + 工具选项 + -V/--version + --help 一次装配。入口 Program 只负责 -- 分隔解析、
/// help/version 短路与解析错误输出。
/// 注意：本类名与 System.CommandLine.RootCommand 同名，故对后者的引用一律全限定。
/// </summary>
internal static class RootCommand
{
    /// <summary>示例段。show 两行来自 <see cref="ShowCommand.Examples"/>。示例即契约。</summary>
    public const string Examples =
        """
        示例:
          runx -- dotnet --version
          runx --json -- dotnet --version
          runx --tee -- dotnet --version
          runx --env --json -- dotnet --version
          runx --tail-bytes 256 --json -- dotnet --version
          runx --tail-bytes 256 -- dotnet --version
        """
        + "\n" + ShowCommand.Examples + OutputCommand.Examples
        + """

        --out 会写入 run.json。argv 原样记录，可能含秘密；记录不含环境变量值，也不含尾段。
        --tail-bytes 是显式开启：尾段可能含秘密，base64 不是脱敏。
        show 只读查看记录，不启动进程，也不是重跑。
        """;

    /// <summary>
    /// 构建完整装配的根命令。<paramref name="globals"/> 经 out 回传，
    /// 供入口在解析错误路径读取 --no-color。被执行命令 token 在进入解析器前已从 -- 后摘出。
    /// </summary>
    internal static System.CommandLine.RootCommand Build(
        string[] explicitCommand,
        bool hadSeparator,
        out GlobalOptions globals,
        out ToolOptions tools)
    {
        var root = new System.CommandLine.RootCommand(
            "运行命令并记录结果，查看或导出已捕获的输出。")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        GlobalOptions attached = GlobalOptions.AttachTo(root);
        globals = attached;

        var timeoutOption = new Option<string?>("--timeout")
        {
            Description = "超时（如 500ms / 5s / 1m30s）：到期终止整个进程树并返回 124",
            HelpName = "duration",
        };
        var outOption = new Option<string?>("--out")
        {
            Description = "把捕获的 stdout/stderr 原样写入该目录，并在报告阶段写入 run.json（argv 可能含秘密；不含环境变量值与尾段）",
            HelpName = "dir",
        };
        var teeOption = new Option<bool>("--tee")
        {
            Description = "捕获计数的同时，把子进程 stdout/stderr 实时转发到 runx 的 stderr",
        };
        var envOption = new Option<bool>("--env")
        {
            Description = "把子进程将继承的环境块快照进 result（人类轨默认不打印；-v 打键数量；--json 才出键值）",
        };
        var tailOption = new Option<string?>("--tail-bytes")
        {
            Description = "显式开启：每一路报告末尾至多 N 个原始字节（十进制 1..1048576）。执行时取自本次捕获；show 时从已存文件有界读取。可能含秘密，base64 不是脱敏；不写入 run.json",
            HelpName = "N",
            Arity = ArgumentArity.ExactlyOne,
            Recursive = true,
        };
        var contextOption = new Option<bool>("--context")
        {
            Description = "附带启动目录、平台、映像路径及其依据，路径可能敏感",
        };
        root.Options.Add(contextOption);
        root.Options.Add(timeoutOption);
        root.Options.Add(outOption);
        root.Options.Add(teeOption);
        root.Options.Add(envOption);
        root.Options.Add(tailOption);
        ToolOptions attachedTools = new(timeoutOption, outOption, teeOption, envOption, contextOption, tailOption);
        tools = attachedTools;
        var completion = new Option<string?>("--completion") { Description = "生成shell补全脚本", HelpName = "bash|zsh|pwsh" };
        completion.AcceptOnlyFromAmong("bash", "zsh", "pwsh");
        var man = new Option<bool>("--man") { Description = "生成完整手册" };
        root.Options.Add(completion); root.Options.Add(man);
        root.Subcommands.Add(ShowCommand.Build(attached, attachedTools, hadSeparator));

        root.Subcommands.Add(CompareCommand.Build(attached, attachedTools, hadSeparator));
        root.Subcommands.Add(OutputCommand.Build(attached, attachedTools, hadSeparator));

        for (int i = root.Options.Count - 1; i >= 0; i--)
        {
            if (root.Options[i] is VersionOption)
            {
                root.Options.RemoveAt(i);
            }
        }
        root.Options.Add(new VersionOption("--version", "-V") { Action = new VersionAction(), Description = "查看版本" });

        HelpOption helpOption = root.Options.OfType<HelpOption>().First();
        helpOption.Description = "查看用法和示例";
        helpOption.Action = new RunxHelpAction();


        root.SetAction(async (parseResult, ct) =>
        {
            if (parseResult.GetResult(completion) is { Implicit: false } || parseResult.GetResult(man) is { Implicit: false })
            {
                bool invalid = hadSeparator ||
                    root.Options.Where(o => o != completion && o != man && o != attached.NoColor)
                        .Any(o => parseResult.GetResult(o) is { Implicit: false }) ||
                    parseResult.GetResult(completion) is OptionResult { IdentifierTokenCount: > 1 } ||
                    parseResult.GetResult(man) is OptionResult { IdentifierTokenCount: > 1 } ||
                    parseResult.GetResult(completion) is { Implicit: false } && parseResult.GetResult(man) is { Implicit: false } ||
                    parseResult.GetResult(man) is { Implicit: false } && !parseResult.GetValue(man);
                if (invalid) { Console.Error.WriteLine("补全和手册请单独使用，如 runx --man。"); return ExitCodes.Usage; }
                Console.Write(parseResult.GetValue(completion) is string shell ? CompletionScripts.For(shell) : ManPage.Text);
                return ExitCodes.Ok;
            }
            return await CommandRuntime.ExecuteAsync(parseResult, attached, attachedTools, explicitCommand, hadSeparator, ct);
        });
        return root;
    }
}
