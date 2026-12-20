using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Parsing;

namespace Newerx;

/// <summary>
/// newerx 根命令装配（平坦设计，无子命令，conventions §1.1）：全局选项 + first/second 参数 +
/// -V/--version + --help + 执行动作一次性装配完整。入口 Program 只负责 help/version 短路与解析错误输出。
/// 注意：本类名与 System.CommandLine.RootCommand 同名，故对后者的引用一律全限定。
/// </summary>
internal static class RootCommand
{
    /// <summary>示例段（平坦设计：newerx [options] &lt;first&gt; &lt;second&gt;）。示例即契约，就近维护于命令装配处。</summary>
    public const string Examples = """
        示例:
          用自己的源文件和构建结果替换下列文件。第一个更新时返回 0，否则返回 1。
          newerx source.txt build.txt
          newerx --json source.txt build.txt
          newerx --tolerance 1s source.txt build.txt
          目录示例需要 src 和 build。加 --recursive 检查子项并显示两侧最新路径。
          newerx src build
          newerx --recursive src build
          下列重定向会创建或覆盖文件。
          newerx --completion bash > newerx-completion.bash
          newerx --man > newerx.1
        """;

    /// <summary>
    /// 构建完整装配的根命令。<paramref name="globals"/> 经 out 回传，
    /// 供入口在解析错误路径读取 --no-color。
    /// </summary>
    internal static System.CommandLine.RootCommand Build(out GlobalOptions globals, string[]? literalPaths = null)
    {
        var root = new System.CommandLine.RootCommand(
            "比较两个路径谁更新；默认只看节点自身，加 --recursive 比较目录树。")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        GlobalOptions attached = GlobalOptions.AttachTo(root);
        globals = attached;

        var firstArgument = new Argument<string>("first")
        {
            Description = "第一路径", Arity=ArgumentArity.ZeroOrOne,
        };
        var secondArgument = new Argument<string>("second")
        {
            Description = "第二路径", Arity=ArgumentArity.ZeroOrOne,
        };
        root.Arguments.Add(firstArgument);
        root.Arguments.Add(secondArgument);

        var toleranceOption = new Option<string?>("--tolerance")
        {
            Description = "把指定时间差以内视为相同，如 500ms、1s、1m30s",
            HelpName = "duration",
        };
        var recursiveOption = new Option<bool>("--recursive")
        {
            Description = "比较两棵目录树内最新节点，并列出证据路径",
            DefaultValueFactory = _ => false,
        };
        root.Options.Add(toleranceOption);
        root.Options.Add(recursiveOption);

        for (int i = root.Options.Count - 1; i >= 0; i--)
        {
            if (root.Options[i] is VersionOption)
            {
                root.Options.RemoveAt(i);
            }
        }
        root.Options.Add(new VersionOption("--version", "-V") { Action = new VersionAction(), Description="查看版本" });

        HelpOption helpOption = root.Options.OfType<HelpOption>().First();
        helpOption.Description="查看用法和示例";
        helpOption.Action = new NewerxHelpAction(root);

        root.SetAction(parseResult => CommandRuntime.Execute(
            parseResult, attached, firstArgument, secondArgument, toleranceOption, recursiveOption, literalPaths ?? []));
        return root;
    }
}
