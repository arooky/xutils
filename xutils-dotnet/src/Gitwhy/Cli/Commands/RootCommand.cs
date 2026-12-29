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
          需要 Git。进入仓库后，将 README.md 换成已提交的文件。
          gitwhy README.md
          gitwhy --json README.md
          gitwhy --follow README.md
          编辑器已保存的行号按工作树查询，尚未提交的行返回 4。
          gitwhy --line 1 README.md
          以下两条按 HEAD 中的行号查询。工作树插入或删除行后，行号可能不同。
          gitwhy --lines 1:1 README.md
          gitwhy --revision HEAD --line 1 README.md
          gitwhy --line 1 README.md --show-files
          gitwhy README.md --show-files
          gitwhy --history 2 README.md
          下面的范围需要文件至少有两行。
          gitwhy --lines 1:2 README.md
          比较示例需要上一个提交，按行号对照，不跟随行移动。
          gitwhy --compare HEAD~1 --lines 1:2 README.md
          下列重定向会创建或覆盖文件。
          gitwhy --completion bash > gitwhy-completion.bash
          gitwhy --man > gitwhy.1
        """;

    /// <summary>
    /// 构建完整装配的根命令。<paramref name="globals"/> 经 out 回传，
    /// 供入口在解析错误路径读取 --no-color。
    /// </summary>
    internal static System.CommandLine.RootCommand Build(out GlobalOptions globals, string[]? literalPaths = null)
    {
        var root = new System.CommandLine.RootCommand(
            "查看文件最近由谁修改，或查询指定行与历史快照的归属。")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        GlobalOptions attached = GlobalOptions.AttachTo(root);
        globals = attached;

        var pathArgument = new Argument<string>("path")
        {
            Description = "要查询的文件或目录路径",
            Arity = ArgumentArity.ZeroOrOne,
        };
        root.Arguments.Add(pathArgument);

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
        helpOption.Action = new GitwhyHelpAction();

        root.SetAction(parseResult => CommandRuntime.Execute(parseResult, attached, pathArgument, literalPaths ?? []));
        return root;
    }
}
