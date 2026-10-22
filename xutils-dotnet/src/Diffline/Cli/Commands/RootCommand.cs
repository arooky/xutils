using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Parsing;

namespace Diffline;

/// <summary>
/// diffline 根命令装配（平坦设计，无子命令，conventions §1.1）：全局选项 + left/right 参数 +
/// -V/--version + --help + 执行动作一次性装配完整。入口 Program 只负责 help/version 短路与解析错误输出。
/// 注意：本类名与 System.CommandLine.RootCommand 同名，故对后者的引用一律全限定。
/// </summary>
internal static class RootCommand
{
    /// <summary>示例段（平坦设计：diffline [options] &lt;left&gt; &lt;right&gt;）。示例即契约，就近维护于命令装配处。</summary>
    public const string Examples = """
        示例:
          diffline samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
          diffline --json samples/fixtures/tree/src/main.cpp samples/fixtures/tree/docs/README.md
          diffline --ignore-space samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
          diffline --ignore-case samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
          diffline --collapse-space samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
          diffline - samples/fixtures/tree/src/main.cpp
          diffline samples/fixtures/tree/docs/README.md -
        """;

    /// <summary>
    /// 构建完整装配的根命令。<paramref name="globals"/> 经 out 回传，
    /// 供入口在解析错误路径读取 --no-color。
    /// </summary>
    internal static System.CommandLine.RootCommand Build(out GlobalOptions globals)
    {
        var root = new System.CommandLine.RootCommand(
            "diffline — 两个文本输入的行级差异摘要（增/删/改块数、首处变更行号）；最多一侧为 stdin；不是完整 diff")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        GlobalOptions attached = GlobalOptions.AttachTo(root);
        globals = attached;

        var leftArgument = new Argument<string>("left")
        {
            Description = "左侧文本文件；精确的 - 表示从 stdin 读取",
        };
        var rightArgument = new Argument<string>("right")
        {
            Description = "右侧文本文件；精确的 - 表示从 stdin 读取",
        };
        root.Arguments.Add(leftArgument);
        root.Arguments.Add(rightArgument);

        for (int i = root.Options.Count - 1; i >= 0; i--)
        {
            if (root.Options[i] is VersionOption)
            {
                root.Options.RemoveAt(i);
            }
        }
        root.Options.Add(new VersionOption("--version", "-V") { Action = new VersionAction() });

        HelpOption helpOption = root.Options.OfType<HelpOption>().First();
        helpOption.Action = new DifflineHelpAction((HelpAction)helpOption.Action!);

        root.SetAction(parseResult => CommandRuntime.Execute(parseResult, attached, leftArgument, rightArgument));
        return root;
    }
}
