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
          准备两份 UTF-8 文本 before.txt 和 after.txt，另存一份调整过空白的 normalized.txt。
          先用同一文件验证读取，再比较两份文件。相同返回 0，有差异返回 1。
          diffline before.txt before.txt
          diffline --json before.txt after.txt
          diffline --ignore-space --collapse-space --ignore-case before.txt normalized.txt
          用 - 时通过管道提供一侧的文本。
          diffline - after.txt
          diffline before.txt -
          diffline -v before.txt after.txt
          下列重定向会创建或覆盖文件。
          diffline --completion bash > diffline-completion.bash
          diffline --man > diffline.1
        """;

    /// <summary>
    /// 构建完整装配的根命令。<paramref name="globals"/> 经 out 回传，
    /// 供入口在解析错误路径读取 --no-color。
    /// </summary>
    internal static System.CommandLine.RootCommand Build(out GlobalOptions globals, string[]? literalPaths=null)
    {
        var root = new System.CommandLine.RootCommand(
            "比较两个文本的行级变化，并汇总增、删、改块与首次变化位置。")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        GlobalOptions attached = GlobalOptions.AttachTo(root);
        globals = attached;

        var leftArgument = new Argument<string>("left")
        {
            Description = "左侧文本文件；- 读取标准输入", Arity=ArgumentArity.ZeroOrOne,
        };
        var rightArgument = new Argument<string>("right")
        {
            Description = "右侧文本文件；- 读取标准输入", Arity=ArgumentArity.ZeroOrOne,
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
        root.Options.Add(new VersionOption("--version", "-V") { Action = new VersionAction(),Description="查看版本" });

        HelpOption helpOption = root.Options.OfType<HelpOption>().First();
        helpOption.Description="查看用法和示例";
        helpOption.Action = new DifflineHelpAction(root);

        root.SetAction(parseResult => CommandRuntime.Execute(parseResult, attached, leftArgument, rightArgument,literalPaths??[]));
        return root;
    }
}
