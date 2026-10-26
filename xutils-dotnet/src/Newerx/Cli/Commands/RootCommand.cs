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
          newerx samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
          newerx --json samples/fixtures/tree/src/main.cpp samples/fixtures/tree/docs/README.md
          newerx --tolerance 1s samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
          newerx samples/fixtures/tree/src samples/fixtures/tree/docs
          newerx --recursive samples/fixtures/tree/src samples/fixtures/tree/docs
        """;

    /// <summary>
    /// 构建完整装配的根命令。<paramref name="globals"/> 经 out 回传，
    /// 供入口在解析错误路径读取 --no-color。
    /// </summary>
    internal static System.CommandLine.RootCommand Build(out GlobalOptions globals)
    {
        var root = new System.CommandLine.RootCommand(
            "newerx — 比较两个现有文件或目录谁更新（mtime）；目录缺省只比节点自身，--recursive 比树内最新；不是 make")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        GlobalOptions attached = GlobalOptions.AttachTo(root);
        globals = attached;

        var firstArgument = new Argument<string>("first")
        {
            Description = "第一路径（普通文件或目录）",
        };
        var secondArgument = new Argument<string>("second")
        {
            Description = "第二路径（普通文件或目录）",
        };
        root.Arguments.Add(firstArgument);
        root.Arguments.Add(secondArgument);

        var toleranceOption = new Option<string?>("--tolerance")
        {
            Description = "mtime 容差（如 500ms / 1s / 1.5s）；缺省 0，|Δt|≤容差视为相同",
            HelpName = "duration",
        };
        var recursiveOption = new Option<bool>("--recursive")
        {
            Description = "目录对目录：有效 mtime 取根及普通后代的最新 LastWriteTimeUtc，并给出证据路径",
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
        root.Options.Add(new VersionOption("--version", "-V") { Action = new VersionAction() });

        HelpOption helpOption = root.Options.OfType<HelpOption>().First();
        helpOption.Action = new NewerxHelpAction((HelpAction)helpOption.Action!);

        root.SetAction(parseResult => CommandRuntime.Execute(
            parseResult, attached, firstArgument, secondArgument, toleranceOption, recursiveOption));
        return root;
    }
}
