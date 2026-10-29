using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Parsing;

namespace Gitwhy;

/// <summary>
/// gitwhy 根命令装配（平坦设计，无子命令，conventions §1.1）：全局选项 + path 参数 +
/// -V/--version + --help + 执行动作一次性装配完整。入口 Program 只负责 help/version 短路与解析错误输出。
/// 注意：本类名与 System.CommandLine.RootCommand 同名，故对后者的引用一律全限定。
/// </summary>
internal static class RootCommand
{
    /// <summary>示例段（平坦设计：gitwhy [options] &lt;path&gt;）。示例即契约，就近维护于命令装配处。</summary>
    public const string Examples = """
        示例:
          gitwhy README.md
          gitwhy --json README.md
          gitwhy --follow README.md
          gitwhy --line 1 README.md
          gitwhy --history 2 README.md
          gitwhy --lines 1:2 README.md
          gitwhy --revision HEAD --line 1 README.md
        """;

    /// <summary>
    /// 构建完整装配的根命令。<paramref name="globals"/> 经 out 回传，
    /// 供入口在解析错误路径读取 --no-color。
    /// </summary>
    internal static System.CommandLine.RootCommand Build(out GlobalOptions globals)
    {
        var root = new System.CommandLine.RootCommand(
            "gitwhy — 解释路径最近一次变更，或历史快照中某一行区间的归属；只读，不是 gitk")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        GlobalOptions attached = GlobalOptions.AttachTo(root);
        globals = attached;

        var pathArgument = new Argument<string>("path")
        {
            Description = "要查询最后一次变更的路径（文件或目录）",
        };
        root.Arguments.Add(pathArgument);

        for (int i = root.Options.Count - 1; i >= 0; i--)
        {
            if (root.Options[i] is VersionOption)
            {
                root.Options.RemoveAt(i);
            }
        }
        root.Options.Add(new VersionOption("--version", "-V") { Action = new VersionAction() });

        HelpOption helpOption = root.Options.OfType<HelpOption>().First();
        helpOption.Action = new GitwhyHelpAction((HelpAction)helpOption.Action!);

        root.SetAction(parseResult => CommandRuntime.Execute(parseResult, attached, pathArgument));
        return root;
    }
}
