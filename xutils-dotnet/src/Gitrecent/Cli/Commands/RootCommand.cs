using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Parsing;

namespace Gitrecent;

/// <summary>
/// 查询选项（--limit / --days / --since / --author / --first-parent / --group / --extensions / --heatmap / --range 与 repo / pathspec）。
/// 装配由 RootCommand 负责，运行骨架按本记录读值。
/// </summary>
internal sealed record QueryOptions(
    Option<int> Limit,
    Option<int?> Days,
    Option<string?> Since,
    Option<string?> Author,
    Option<bool> FirstParent,
    Option<string?> Group,
    Option<string?> Extensions,
    Option<bool> Heatmap,
    Option<string[]> Range,
    Argument<string?> Repo,
    Argument<string[]> Paths);

/// <summary>
/// gitrecent 根命令装配（平坦设计，无子命令，conventions §1.1）：全局选项 + 查询选项 +
/// [repo] [--] [pathspec...] + -V/--version + --help + 执行动作一次性装配完整。
/// 入口 Program 只负责 -- 分隔、help/version 短路与解析错误输出。
/// 注意：本类名与 System.CommandLine.RootCommand 同名，故对后者的引用一律全限定。
/// </summary>
internal static class RootCommand
{
    /// <summary>示例段（平坦设计：gitrecent [options] [repo] [--] [pathspec...]）。示例即契约，就近维护于命令装配处。</summary>
    public const string Examples = """
        示例:
          gitrecent                                当前目录所在仓库的近期摘要
          gitrecent --days 7 --json                近 7 天变更的机器轨摘要
          gitrecent --since "2 weeks ago" --json   用 git 能懂的时间串截断
          gitrecent --first-parent                 只沿第一父提交走合并历史
          gitrecent -- README.md                   只看触及该路径的提交
          gitrecent --group directory --limit 5    按顶层目录聚合触及文件
          gitrecent --extensions cs,md             只保留这些扩展名的文件变更
          gitrecent --heatmap --json               已选提交按作者日期的日历日计数
          gitrecent --range base..topic --json     两个修订之间的提交摘要
        """;

    /// <summary>
    /// 构建完整装配的根命令。<paramref name="dashPaths"/> 是入口拆出的 `--` 之后 pathspec。
    /// <paramref name="globals"/> 经 out 回传，供入口在解析错误路径读取 --no-color。
    /// </summary>
    internal static System.CommandLine.RootCommand Build(
        string[] dashPaths,
        out GlobalOptions globals,
        out QueryOptions query)
    {
        var root = new System.CommandLine.RootCommand(
            "gitrecent — 列出仓库近期提交、作者与文件变更；只读，不是 gitk")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        GlobalOptions attached = GlobalOptions.AttachTo(root);
        globals = attached;

        var limitOption = new Option<int>("--limit")
        {
            Description = "最多取 N 条提交（默认 10，范围 1-1000；--range 未写本项时不套用默认）",
            DefaultValueFactory = _ => GitLogParser.DefaultLimit,
        };
        var daysOption = new Option<int?>("--days")
        {
            Description = "只看最近 N 天（git log --since=N days ago）；与 --since 互斥",
        };
        var sinceOption = new Option<string?>("--since")
        {
            Description = "git 能懂的时间串（原样交给 git log --since）；与 --days 互斥",
        };
        var authorOption = new Option<string?>("--author")
        {
            Description = "按作者过滤（交给 git log --author，无 me 别名）",
        };
        var firstParentOption = new Option<bool>("--first-parent")
        {
            Description = "只沿第一父提交（git log --first-parent）",
        };
        var groupOption = new Option<string?>("--group")
        {
            Description = "按顶层目录聚合触及文件（仅 directory）",
        };
        var extensionsOption = new Option<string?>("--extensions")
        {
            Description = "只保留这些扩展名的文件（逗号分隔，如 cs,.md）；在已选出的提交上过滤",
        };
        var heatmapOption = new Option<bool>("--heatmap")
        {
            Description = "按已选提交的作者日期日历日计数（不补窗口、不再查一次 git）",
        };
        var rangeOption = new Option<string[]>("--range")
        {
            Description = "两个修订 A..B：reachable(B) 减去 reachable(A)。未写 --limit 时取完整范围",
            Arity = ArgumentArity.ZeroOrMore,
            CustomParser = result =>
            {
                var values = new string[result.Tokens.Count];
                for (int i = 0; i < result.Tokens.Count; i++)
                {
                    values[i] = result.Tokens[i].Value;
                }
                return values;
            },
        };
        rangeOption.Validators.Add(result =>
        {
            if (result.Tokens.Count == 0)
            {
                result.AddError("Required argument missing for option: '--range'.");
            }
        });
        root.Options.Add(limitOption);
        root.Options.Add(daysOption);
        root.Options.Add(sinceOption);
        root.Options.Add(authorOption);
        root.Options.Add(firstParentOption);
        root.Options.Add(groupOption);
        root.Options.Add(extensionsOption);
        root.Options.Add(heatmapOption);
        root.Options.Add(rangeOption);

        var repoArgument = new Argument<string?>("repo")
        {
            Description = "工作树路径；省略表示当前目录。单独一个位置参数仍是 repo，不是 pathspec",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var pathsArgument = new Argument<string[]>("pathspec")
        {
            Description = "可选路径过滤；建议写在 -- 之后",
            Arity = ArgumentArity.ZeroOrMore,
        };
        root.Arguments.Add(repoArgument);
        root.Arguments.Add(pathsArgument);

        query = new QueryOptions(
            limitOption, daysOption, sinceOption, authorOption, firstParentOption, groupOption, extensionsOption, heatmapOption, rangeOption, repoArgument, pathsArgument);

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

        QueryOptions attachedQuery = query;
        root.SetAction(parseResult => CommandRuntime.Execute(parseResult, attached, attachedQuery, dashPaths));
        return root;
    }
}
