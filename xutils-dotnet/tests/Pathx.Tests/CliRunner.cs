namespace Pathx.Tests;

/// <summary>命令级测试的一次调用结果（stdout/stderr 换行统一为 \n 便于 golden 比较）。</summary>
internal sealed record CliResult(int Exit, string StdOut, string StdErr);

/// <summary>
/// 进程内调用 pathx 的共享骨架：Console 重定向与环境变量都是进程级共享状态，
/// 因此所有命令级用例（含 v0.1 与 v0.2 各测试类）经同一把全局锁串行执行。
/// </summary>
internal static class CliRunner
{
    /// <summary>Console 重定向 / 环境变量为进程级共享状态，必须串行。</summary>
    private static readonly Lock Gate = new();

    /// <summary>进程内运行 pathx。</summary>
    public static CliResult Run(string? stdin, params string[] args)
        => Run(stdin, environment: null, args);

    /// <summary>
    /// 进程内运行 pathx，并在同一把锁内临时覆盖指定环境变量（用于 quote 的 --shell auto 探测），
    /// 运行结束后无论成功与否都恢复原值。
    /// </summary>
    public static CliResult RunWithEnvironment(
        string? stdin, (string Name, string? Value)[] environment, params string[] args)
        => Run(stdin, environment, args);

    private static CliResult Run(string? stdin, (string Name, string? Value)[]? environment, string[] args)
    {
        lock (Gate)
        {
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            TextReader oldIn = Console.In;
            var savedEnvironment = new List<(string Name, string? Value)>();
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
                if (environment is not null)
                {
                    foreach ((string name, string? value) in environment)
                    {
                        savedEnvironment.Add((name, Environment.GetEnvironmentVariable(name)));
                        Environment.SetEnvironmentVariable(name, value);
                    }
                }
                Console.SetOut(outWriter);
                Console.SetError(errWriter);
                if (stdin is not null)
                {
                    Console.SetIn(new StringReader(stdin));
                }
                int exit = Program.Main(args);
                return new CliResult(
                    exit,
                    outWriter.ToString().ReplaceLineEndings("\n"),
                    errWriter.ToString().ReplaceLineEndings("\n"));
            }
            finally
            {
                Console.SetOut(oldOut);
                Console.SetError(oldErr);
                Console.SetIn(oldIn);
                foreach ((string name, string? value) in savedEnvironment)
                {
                    Environment.SetEnvironmentVariable(name, value);
                }
            }
        }
    }
}
