using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Parsing;

namespace Gitrecent;

/// <summary>
/// gitrecent 根命令装配（平坦设计，无子命令，conventions §1.1）：全局选项 + 查询选项 + [repo] 参数 +
/// -V/--version + --help + 执行动作一次性装配完整。入口 Program 只负责 help/version 短路与解析错误输出。
/// 注意：本类名与 System.CommandLine.RootCommand 同名，故对后者的引用一律全限定。
/// </summary>
internal static class RootCommand
{
    /// <summary>示例段（平坦设计：gitrecent [options] [repo]）。示例即契约，就近维护于命令装配处。</summary>
    public const string Examples = """
        示例:
          gitrecent                     当前目录所在仓库的近期摘要
          gitrecent --days 7 --json     近 7 天变更的机器轨摘要
        """;

    /// <summary>
    /// 构建完整装配的根命令。<paramref name="globals"/> 经 out 回传，
    /// 供入口在解析错误路径读取 --no-color。
    /// </summary>
    internal static System.CommandLine.RootCommand Build(
        out GlobalOptions globals,
        out Option<int> limitOption,
        out Option<int?> daysOption,
        out Option<string?> authorOption,
        out Argument<string?> repoArgument)
    {
        var root = new System.CommandLine.RootCommand(
            "gitrecent — 列出仓库近期提交、作者与文件变更；只读，不是 gitk")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        GlobalOptions attached = GlobalOptions.AttachTo(root);
        globals = attached;

        limitOption = new Option<int>("--limit")
        {
            Description = "最多取 N 条提交（默认 10，范围 1-1000）",
            DefaultValueFactory = _ => GitLogParser.DefaultLimit,
        };
        daysOption = new Option<int?>("--days")
        {
            Description = "只看最近 N 天（git log --since=N days ago）",
        };
        authorOption = new Option<string?>("--author")
        {
            Description = "按作者过滤（交给 git log --author，无 me 别名）",
        };
        root.Options.Add(limitOption);
        root.Options.Add(daysOption);
        root.Options.Add(authorOption);

        repoArgument = new Argument<string?>("repo")
        {
            Description = "工作树路径；省略表示当前目录",
            Arity = ArgumentArity.ZeroOrOne,
        };
        root.Arguments.Add(repoArgument);

        for (int i = root.Options.Count - 1; i >= 0; i--)
        {
            if (root.Options[i] is VersionOption)
            {
                root.Options.RemoveAt(i);
            }
        }
        root.Options.Add(new VersionOption("--version", "-V") { Action = new VersionAction() });

        HelpOption helpOption = root.Options.OfType<HelpOption>().First();
        helpOption.Action = new GitrecentHelpAction((HelpAction)helpOption.Action!);

        Option<int> limit = limitOption;
        Option<int?> days = daysOption;
        Option<string?> author = authorOption;
        Argument<string?> repo = repoArgument;
        root.SetAction(parseResult => CommandRuntime.Execute(parseResult, attached, limit, days, author, repo));
        return root;
    }
}
