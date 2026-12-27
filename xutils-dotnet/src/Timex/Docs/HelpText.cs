namespace Timex;

/// <summary>
/// --help 附加段落：示例与计时完成语义。
/// 每条示例都是真实可运行形态且有对应测试（示例即契约，conventions §6）。
/// </summary>
internal static class HelpText
{
    /// <summary>示例段（转发 RootCommand.Examples，就近维护于命令装配处，conventions §14.2）。</summary>
    internal const string Examples = RootCommand.Examples;

    internal static string Extra => $"{Examples}\n\n计时选项放前，必须用 -- 分隔被测命令及其参数。\n计时完成返回 0；被测命令的非 0 退出仍会记录。\n文本模式默认继承三流。--json 默认将子进程输出转到 stderr，stdout 只写一份报告。\n也可丢弃或分开保存两路输出。两项互斥，含预热，保留标准输入。\n外部命令直接执行；shell 内建请通过其 shell 运行。";
}
