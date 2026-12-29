using System.Text;

namespace Pathx;

/// <summary>
/// 命令运行骨架：单路径调用与 stdin 批处理的共享执行/输出/异常映射逻辑（conventions §3）。
/// 各命令类只提供“计算委托”，双轨输出与退出码收敛统一由本类负责。
/// </summary>
internal static class CommandRuntime
{
    /// <summary>用法错误：消息写 stderr（双轨一致，JSON 轨不产出 envelope），退出码 2（conventions §2）。</summary>
    internal static int UsageError(RunContext ctx, string message)
    {
        Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.Color)} {message}");
        return ExitCodes.Usage;
    }

    /// <summary>详细模式说明写 stderr（-q 时抑制，conventions §3.1）。</summary>
    internal static void VerboseNote(RunContext ctx, char sep)
    {
        if (ctx.Verbose && !ctx.Quiet)
        {
            Console.Error.WriteLine($"pathx: 解释风格 --as {ctx.Style.ToString().ToLowerInvariant()}，输出分隔符 '{sep}'");
        }
    }

    /// <summary>
    /// 人类轨结果输出：默认换行结尾；-0/--zero 时以 NUL 结尾（单路径与批处理统一，§2.1）。
    /// stderr 的提示与错误不受 -0 影响，始终按行输出。
    /// </summary>
    internal static void WriteHuman(RunContext ctx, string value)
    {
        if (ctx.Zero)
        {
            Console.Write(value);
            Console.Write('\0');
        }
        else
        {
            Console.WriteLine(value);
        }
    }

    /// <summary>单路径调用：人类轨输出结果，JSON 轨输出 envelope（conventions §3）。</summary>
    internal static int RunSingle<T>(string commandName, RunContext ctx, Func<T> compute)
        where T : IHumanOutput
    {
        try
        {
            T result = compute();
            if (ctx.Json)
            {
                Console.WriteLine(JsonOut.Envelope(commandName, result));
            }
            else
            {
                WriteHuman(ctx, result.HumanValue);
            }
            // 判定类命令用退出码表达结果（isabs / same），其余命令成功即 0
            return result.ExitCode;
        }
        catch (PathxException e)
        {
            if (ctx.Json)
            {
                Console.WriteLine(JsonOut.Envelope(commandName, null, e));
            }
            else
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.Color)} {e.Message}");
            }
            return e.ExitCode;
        }
    }

    /// <summary>
    /// stdin 批处理：逐记录处理（行协议默认 | NUL 协议 --read0，§2.5/§2.6）；
    /// 错误按输入记录编号写 stderr 并继续，最终退出码取最大值。
    /// 由各命令决定如何处理空记录，quote 可以引用空字符串。
    /// </summary>
    internal static int RunStdinBatch<T>(RunContext ctx, Func<string, T> compute)
        where T : IHumanOutput
    {
        int worst = ExitCodes.Ok;
        long index = 0;
        foreach (string? record in ReadStdinRecords(ctx))
        {
            index++;
            if (record is null)
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.Color)} 第 {index} 条记录不是合法 UTF-8");
                worst = Math.Max(worst, ExitCodes.InvalidInput);
                continue;
            }
            try
            {
                T result = compute(record);
                if (ctx.Json)
                {
                    Console.WriteLine(JsonOut.Line(result));
                }
                else
                {
                    // 仅保护规范化后的清单路径。不能改写 basename、quote 等命令的普通值。
                    string value = result.HumanValue;
                    WriteHuman(ctx, ctx.Zero && ctx.Read0 && result is NormalizeResult && value == "-" ? "./-" : value);
                }
                worst = Math.Max(worst, result.ExitCode); // 判定类命令的“结果为否”行同样计入（§2.4）
            }
            catch (PathxException e)
            {
                string message = record.Length == 0 && e.Code == "invalid_path"
                    ? "路径为空"
                    : e.Message;
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.Color)} 第 {index} 条记录：{message}");
                worst = Math.Max(worst, e.ExitCode);
            }
        }
        return worst;
    }

    /// <summary>
    /// 读取 stdin 全部记录（供 commonpath 聚合计算，§2.9：一次调用产出一条结果，不是逐行 JSONL）。
    /// </summary>
    internal static string[]? ReadAllStdinRecords(RunContext ctx)
    {
        var paths = new List<string>();
        foreach (string? record in ReadStdinRecords(ctx))
        {
            if (record is null) return null;
            paths.Add(record);
        }
        return [.. paths];
    }

    private static IEnumerable<string?> ReadStdinRecords(RunContext ctx)
    {
        if (ctx.Redirected)
        {
            using Stream input = Console.OpenStandardInput();
            foreach (string? record in PathRecords.Read(input, ctx.Read0)) yield return record;
            yield break;
        }
        foreach (string record in ReadStdinRecords(ctx.Read0)) yield return record;
    }

    /// <summary>
    /// stdin 记录读取器：记录终止符参数化（行协议 | NUL 协议，与 v0.3 输出侧 -0 同构，§2.6）。
    /// NUL 协议逐字符读取、不经 ReadLine（无换行预切分、不剥尾随 CR，记录内容原样）；
    /// NUL 不出现在 UTF-8 多字节序列中，字符层按 '\0' 切分与字节层切分等价；
    /// NUL 是终止符而非分隔符：尾随 NUL 无幻影空记录，流末尾无 NUL 的残片容错为一条记录
    /// （对齐行协议末行无换行符）；空流 → 0 条记录。
    /// </summary>
    private static IEnumerable<string> ReadStdinRecords(bool read0)
    {
        if (!read0)
        {
            string? line;
            while ((line = Console.In.ReadLine()) is not null)
            {
                yield return line;
            }
            yield break;
        }
        var record = new StringBuilder();
        int c;
        while ((c = Console.In.Read()) != -1)
        {
            if (c == '\0')
            {
                yield return record.ToString(); // 空记录（连续 NUL）照常产出，由各命令既有空输入语义处理
                record.Clear();
            }
            else
            {
                record.Append((char)c);
            }
        }
        if (record.Length > 0)
        {
            yield return record.ToString();
        }
    }
}
