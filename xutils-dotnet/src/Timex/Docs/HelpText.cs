namespace Timex;

/// <summary>
/// --help 附加段落：示例与计时完成语义。
/// 每条示例都是真实可运行形态且有对应测试（示例即契约，conventions §6）。
/// </summary>
internal static class HelpText
{
    /// <summary>示例段（转发 RootCommand.Examples，就近维护于命令装配处，conventions §14.2）。</summary>
    internal const string Examples = RootCommand.Examples;

    internal static string Extra => $"{Examples}\n\n计时选项放前，用 -- 隔离被测参数；省略 -- 时，同名选项可能同时影响计时与子命令。\n计时完成返回 0；被测命令的非 0 退出仍会记录。\n默认继承三流。配合 --json 可选择丢弃或分开保存子进程输出。两项互斥，含预热，保留标准输入。\n外部命令直接执行；shell 内建请通过其 shell 运行。";
}
