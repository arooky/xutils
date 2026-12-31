namespace Gitrecent;

/// <summary>
/// --help 附加段落：示例与退出码表（conventions §1.3 / §2）。
/// 每条示例都是真实可运行形态且有对应测试（示例即契约，conventions §6）。
/// </summary>
internal static class HelpText
{
    internal const string Short = """
        gitrecent  查看近期提交和未提交的文件变化

        进入已有提交的 Git 仓库，先看摘要，再按文件筛选。
          gitrecent
          gitrecent --limit 5 -- README.md

        第一个位置参数是仓库目录。文件名放在 -- 后。
        没有匹配的提交也会成功。

          --staged           查看已暂存的变化
          --unstaged         查看跟踪文件的未暂存变化
          --files-only -0    只输出以 NUL 分隔的路径
          --staged-content   读取一个暂存文件的原始字节

        按路径读取的是磁盘内容，可能与暂存版本不同。
        暂存原文可能含敏感信息，只能输出到管道或文件。

        完整选项和退出码见 gitrecent --help
        """;

    /// <summary>示例段（转发 RootCommand.Examples，就近维护于命令装配处，conventions §14.2）。</summary>
    internal const string Examples = RootCommand.Examples;

    /// <summary>退出码表（conventions §2；gitrecent 无自定义码段）。</summary>
    internal const string ExitCodeTable = """
        退出码:
          0    成功（含无匹配提交）
          1    git 子进程失败、文件类型或标准流读写失败
          2    用法错误
          3    输入无效（limit/days 越界、since 空白、group/extensions/range/status 非法、范围过大，路径不是目录或行清单含换行）
          4    资源不存在（路径/仓库/git）
          5    权限不足
          124  超时
        """;

    /// <summary>"示例 + 退出码表"附加段。</summary>
    internal static string Extra => """
        --files-only 默认列历史触及路径。--net 比较两端，默认改名按删除和新增处理，排除已还原的改动。
        提交前选 --staged、--unstaged 或 --untracked 之一，不与 --net、--range 或提交筛选同用。
        省略repo时查询当前仓库；单独一个位置参数是repo。
        --staged-content 输出索引原文。已暂存的空文件返回 0，只有添加意向返回 4，无法确认记录格式返回 1。
        必须先检查退出码，失败时不要把零字节当成空文件继续处理。
        当前仓库筛选文件用 gitrecent -- README.md；减号开头的仓库用 ./-repo。
        路径相对仓库根目录；-- 后全是路径筛选。没有匹配提交也返回0。
        摘要和诊断转义标题、作者和路径中的控制字符与反斜杠。读取原字段用 --json。
        历史排行 -q 重定向和 --files-only 保留原路径，可能含控制字符。传递文件名请用 --files-only -0。

        """;
}
