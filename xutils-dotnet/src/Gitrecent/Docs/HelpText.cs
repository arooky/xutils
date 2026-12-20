namespace Gitrecent;

/// <summary>
/// --help 附加段落：示例与退出码表（conventions §1.3 / §2）。
/// 每条示例都是真实可运行形态且有对应测试（示例即契约，conventions §6）。
/// </summary>
internal static class HelpText
{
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
        当前仓库筛选文件用 gitrecent -- README.md；减号开头的仓库用 ./-repo。
        路径相对仓库根目录；-- 后全是路径筛选。没有匹配提交也返回0。

        """;
}
