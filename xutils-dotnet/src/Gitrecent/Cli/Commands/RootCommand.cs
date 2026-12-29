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
    Option<bool> FilesOnly,
    Option<bool> Net,
    Option<string?> StagedContent,
    Option<string?> ContentRepo,
    Option<bool> Staged,
    Option<bool> Unstaged,
    Option<bool> Untracked,
    Option<bool> Renames,
    Option<string?> Status,
    Option<bool> Zero,
    Option<bool> Existing,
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
          请先安装 Git，进入有提交的 Git 仓库。
          gitrecent
          gitrecent --days 7 --json
          gitrecent --since "2 weeks ago" --json
          gitrecent --first-parent
          gitrecent -- README.md
          gitrecent --group directory --limit 5
          gitrecent --extensions cs,md
          gitrecent --heatmap --json
          gitrecent --files-only
          以下清单用 NUL 分隔，适合交给支持该格式的管道。
          gitrecent --files-only -0
          gitrecent --files-only --existing -0
          提交前按来源查询。下游读取工作树当前内容，可能与暂存内容不同。
          gitrecent --staged
          gitrecent --unstaged --json
          gitrecent --untracked --files-only --existing -0
          请将 base 和 topic 换成仓库内已有的两个引用。
          gitrecent --range base..topic --json
          gitrecent --files-only --net --range base..topic
          gitrecent --net --range base..topic --renames --status AMR --json
          gitrecent --net --range base..topic --renames --status R --files-only -0
          下列重定向会创建或覆盖文件。第一条要求索引中有 README.md。
          gitrecent --staged-content README.md > staged.bin
          gitrecent --completion bash > gitrecent-completion.bash
          gitrecent --man > gitrecent.1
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
            "查看近期提交、作者和文件变更，并按条件筛选。")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        GlobalOptions attached = GlobalOptions.AttachTo(root);
        globals = attached;

        var limitOption = new Option<int>("--limit")
        {
            HelpName = "N",
            Description = "最多取1–1000条提交；默认10，范围查询默认不限条数",
            DefaultValueFactory = _ => GitLogParser.DefaultLimit,
        };
        var daysOption = new Option<int?>("--days")
        {
            HelpName = "N",
            Description = "只看最近1–36500天；与 --since 互斥",
        };
        var sinceOption = new Option<string?>("--since")
        {
            HelpName = "time",
            Description = "从指定时间起查看，如 \"2 weeks ago\"；与 --days 互斥",
        };
        var authorOption = new Option<string?>("--author")
        {
            HelpName = "pattern",
            Description = "按Git作者模式筛选，如姓名或邮箱",
        };
        var firstParentOption = new Option<bool>("--first-parent")
        {
            Description = "沿第一父提交查看合并历史",
        };
        var groupOption = new Option<string?>("--group")
        {
            HelpName = "mode",
            Description = "按顶层目录统计文件和提交（directory）",
        };
        var extensionsOption = new Option<string?>("--extensions")
        {
            HelpName = "csv",
            Description = "筛选文件扩展名，逗号分隔，如 cs,md",
        };
        var heatmapOption = new Option<bool>("--heatmap")
        {
            Description = "按作者日期统计每天的提交数",
        };
        var rangeOption = new Option<string[]>("--range")
        {
            HelpName = "A..B",
            Description = "查看B可达而A不可达的提交，如 base..topic",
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
        var filesOnly = new Option<bool>("--files-only")
        {
            Description = "默认列历史触及路径（相对当前目录，含已删路径），每行一条",
        };
        var net = new Option<bool>("--net")
        {
            Description = "比较 --range A..B 两端，显示变更或用 --files-only 列路径",
        };
        var stagedContent = new Option<string?>("--staged-content")
        {
            HelpName = "路径", Arity = ArgumentArity.ExactlyOne,
            Description = "按仓库根相对的字面路径读取索引普通文件，只向管道或文件写原始字节",
        };
        var contentRepo = new Option<string?>("--repo")
        {
            HelpName = "目录", Arity = ArgumentArity.ExactlyOne,
            Description = "为 --staged-content 指定仓库，可用其中的子目录",
        };
        var staged = new Option<bool>("--staged")
        {
            Description = "查看已暂存变化（HEAD 到索引），首次提交前也可用",
        };
        var unstaged = new Option<bool>("--unstaged")
        {
            Description = "查看已跟踪的未暂存变化（索引到工作树）",
        };
        var untracked = new Option<bool>("--untracked")
        {
            Description = "仅列未跟踪且未被忽略的路径，状态为 ?",
        };
        var renames = new Option<bool>("--renames")
        {
            Description = "用 Git 识别改名，清单只列新名；需 --net、--staged 或 --unstaged",
        };
        var status = new Option<string?>("--status")
        {
            HelpName = "AMDRT",
            Description = "筛选新增 A、修改 M、删除 D、改名 R、类型变化 T，如 AM；适用范围同 --renames，R 需 --renames",
        };
        var zero = new Option<bool>("--zero", "-0")
        {
            Description = "用 NUL 分隔清单，保留文件名中的换行；需 --files-only",
        };
        var existing = new Option<bool>("--existing")
        {
            Description = "仅列当前仍为普通文件的路径，跳过链接；需 --files-only",
        };
        root.Options.Add(filesOnly);
        root.Options.Add(net);
        root.Options.Add(stagedContent);
        root.Options.Add(contentRepo);
        root.Options.Add(staged);
        root.Options.Add(unstaged);
        root.Options.Add(untracked);
        root.Options.Add(renames);
        root.Options.Add(status);
        root.Options.Add(zero);
        root.Options.Add(existing);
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
            Description = "仓库目录；省略时使用当前目录",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var pathsArgument = new Argument<string[]>("pathspec")
        {
            Description = "按仓库根相对路径筛选；建议写在 -- 后",
            Arity = ArgumentArity.ZeroOrMore,
        };
        root.Arguments.Add(repoArgument);
        root.Arguments.Add(pathsArgument);

        query = new QueryOptions(
            limitOption, daysOption, sinceOption, authorOption, firstParentOption, groupOption, extensionsOption,
            heatmapOption, rangeOption, filesOnly, net, stagedContent, contentRepo, staged, unstaged, untracked, renames, status, zero, existing,
            repoArgument, pathsArgument);

        for (int i = root.Options.Count - 1; i >= 0; i--)
        {
            if (root.Options[i] is VersionOption)
            {
                root.Options.RemoveAt(i);
            }
        }
        root.Options.Add(new VersionOption("--version", "-V") { Action = new VersionAction(), Description = "查看版本" });

        HelpOption helpOption = root.Options.OfType<HelpOption>().First();
        helpOption.Description = "用 -h 快速查阅，--help 查看完整选项、示例和退出码";
        helpOption.Action = new GitrecentHelpAction();

        QueryOptions attachedQuery = query;
        root.SetAction(parseResult => CommandRuntime.Execute(parseResult, attached, attachedQuery, dashPaths));
        return root;
    }
}
