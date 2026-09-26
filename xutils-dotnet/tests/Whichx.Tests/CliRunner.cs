using Whichx;

namespace Whichx.Tests;

/// <summary>命令级测试的一次调用结果（stdout/stderr 换行统一为 \n 便于 golden 比较）。</summary>
internal sealed record CliResult(int Exit, string StdOut, string StdErr);

/// <summary>平台特异用例的条件跳过：仅 Windows 生效（如 PATHEXT 语义）。</summary>
internal sealed class WindowsOnlyFactAttribute : FactAttribute
{
    public WindowsOnlyFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "仅 Windows：PATHEXT / 大小写不敏感语义";
        }
    }
}

/// <summary>
/// 仅 Windows 且临时目录所在盘之外另有一个可切换的盘符根时运行。
/// 发现期写入 Skip，xUnit 2 会把它计为跳过而不是通过。
/// </summary>
internal sealed class WindowsCrossVolumeFactAttribute : FactAttribute
{
    public WindowsCrossVolumeFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "仅 Windows：跨盘符 relative";
            return;
        }
        string tempRoot = Path.GetPathRoot(Path.GetTempPath()) ?? "";
        if (tempRoot.Length < 2 || tempRoot[1] != ':')
        {
            Skip = "无法判断临时目录盘符，跳过跨根 relative 断言";
            return;
        }
        char tempDrive = char.ToUpperInvariant(tempRoot[0]);
        char otherDrive = tempDrive == 'C' ? 'D' : 'C';
        if (!Directory.Exists($@"{otherDrive}:\"))
        {
            Skip = $"无跨盘根 {otherDrive}:\\，跳过跨根 relative 断言";
        }
    }
}

/// <summary>平台特异用例的条件跳过：仅 Unix 生效（如执行权限位）。</summary>
internal sealed class UnixOnlyFactAttribute : FactAttribute
{
    public UnixOnlyFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "仅 Unix：执行权限位语义";
        }
    }
}

/// <summary>临时目录构造的假 PATH 环境（含假可执行文件），用后即删。</summary>
internal sealed class TempPath : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("whichx-test-").FullName;

    /// <summary>创建子目录并返回全路径。</summary>
    public string Dir(string name)
    {
        string dir = Path.Combine(Root, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>创建假可执行文件（Unix 上附加执行权限位），返回全路径。</summary>
    public static string Exe(string dir, string fileName)
    {
        string fullPath = Path.Combine(dir, fileName);
        File.WriteAllText(fullPath, "");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(fullPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        return fullPath;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>
/// 进程内调用 whichx 的共享骨架与夹具辅助：Console 重定向与环境变量都是进程级共享状态，
/// 因此所有命令级用例（CliTests / CliV2Tests / CliV3Tests）经同一把全局锁串行执行。
/// 各测试文件以 <c>using static</c> 引入本类，用例正文无需限定名。
/// </summary>
internal static class CliRunner
{
    /// <summary>Console 重定向与环境变量均为进程级共享状态，必须串行。</summary>
    private static readonly Lock Gate = new();

    /// <summary>测试用 PATHEXT 声明（小写，使词法拼接输出与创建的文件名逐字一致）。</summary>
    public const string TestPathExt = ".com;.exe";

    /// <summary>
    /// 进程内运行 whichx：先替换 PATH / PATHEXT（null 表示删除该变量），运行后恢复；
    /// stdout/stderr 的换行统一为 \n 便于 golden 比较。
    /// </summary>
    public static CliResult Run(string? stdin, string? path, string? pathExt, params string[] args)
        => RunCore(null, stdin, path, pathExt, null, null, null, null, args, out _, out _, out _);

    /// <summary>
    /// 进程内运行 whichx 并临时切换工作目录：cwd 非 null 时在锁内保存旧 cwd、设为新 cwd，finally 恢复；
    /// 用于 --relative 等依赖 cwd 的用例，避免进程级状态泄漏到其他串行用例（设计文档 §2.7.3）。
    /// </summary>
    public static CliResult RunInCwd(string? cwd, string? stdin, string? path, string? pathExt, params string[] args)
        => RunCore(cwd, stdin, path, pathExt, null, null, null, null, args, out _, out _, out _);

    /// <summary>
    /// 在同一把全局锁内设置额外环境变量、调用、再恢复调用前的原值（含原本未设置）。
    /// 不在锁外改写，也不把变量清成 null 来代替恢复。
    /// </summary>
    public static CliResult RunWithVariables(
        IReadOnlyDictionary<string, string?> variables,
        string? cwd,
        string? stdin,
        string? path,
        string? pathExt,
        params string[] args)
        => RunCore(cwd, stdin, path, pathExt, variables, null, null, null, args, out _, out _, out _);

    /// <summary>
    /// 与 <see cref="RunWithVariables"/> 相同，但在锁内读出该变量的进入值与恢复后的值再返回。
    /// 调用方只断言这两个返回值，不再在锁外读环境。
    /// </summary>
    public static (CliResult Result, string? Before, string? After) RunWithVariablesObserved(
        string name,
        IReadOnlyDictionary<string, string?> variables,
        string? cwd,
        string? stdin,
        string? path,
        string? pathExt,
        params string[] args)
    {
        CliResult result = RunCore(
            cwd, stdin, path, pathExt, variables, null, null, name, args,
            out _, out string? before, out string? after);
        return (result, before, after);
    }

    /// <summary>
    /// 锁内先写入 seed，再以 during 覆盖同一变量并运行，然后恢复到 seed。
    /// Observed 是恢复到 seed 之后读到的值；Before/After 是进入锁时与最终恢复后的值，都在锁内读取。
    /// </summary>
    public static (CliResult Result, string? Observed, string? Before, string? After) RunOverSeed(
        string name,
        string seed,
        string? during,
        string? cwd,
        string? stdin,
        string? path,
        string? pathExt,
        params string[] args)
    {
        CliResult result = RunCore(
            cwd, stdin, path, pathExt,
            new Dictionary<string, string?> { [name] = during },
            name, seed, name, args, out string? observed, out string? before, out string? after);
        return (result, observed, before, after);
    }

    /// <summary>
    /// 在全局锁内重定向 Console 后执行已注入环境的调用。
    /// 供直接驱动 CommandRuntime 的用例使用（假探针 / 计数检查器），不改 PATH。
    /// </summary>
    public static CliResult Invoke(Func<int> action)
    {
        lock (Gate)
        {
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            TextReader oldIn = Console.In;
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
                Console.SetOut(outWriter);
                Console.SetError(errWriter);
                int exit = action();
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
            }
        }
    }

    /// <summary>
    /// Run / RunInCwd / RunWithVariables 的共享实现：
    /// PATH、PATHEXT、cwd、Console 与额外环境变量的保存、设置、调用、恢复都在同一把全局锁内完成。
    /// </summary>
    private static CliResult RunCore(
        string? cwd,
        string? stdin,
        string? path,
        string? pathExt,
        IReadOnlyDictionary<string, string?>? variables,
        string? seedName,
        string? seedValue,
        string? observeName,
        string[] args,
        out string? observedSeed,
        out string? observedBefore,
        out string? observedAfter)
    {
        lock (Gate)
        {
            observedSeed = null;
            observedBefore = observeName is null ? null : Environment.GetEnvironmentVariable(observeName);
            observedAfter = null;
            string? oldPath = Environment.GetEnvironmentVariable("PATH");
            string? oldPathExt = Environment.GetEnvironmentVariable("PATHEXT");
            // cwd 非 null 时才保存旧值，避免无谓的进程级状态读写
            string? oldCwd = cwd is null ? null : Environment.CurrentDirectory;
            var savedVariables = new List<(string Name, string? Value)>();
            if (variables is not null)
            {
                foreach (KeyValuePair<string, string?> pair in variables)
                {
                    savedVariables.Add((pair.Key, Environment.GetEnvironmentVariable(pair.Key)));
                }
            }
            if (seedName is not null && (variables is null || !variables.ContainsKey(seedName)))
            {
                savedVariables.Add((seedName, Environment.GetEnvironmentVariable(seedName)));
            }
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            TextReader oldIn = Console.In;
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
                if (seedName is not null)
                {
                    Environment.SetEnvironmentVariable(seedName, seedValue);
                }
                if (variables is not null)
                {
                    foreach (KeyValuePair<string, string?> pair in variables)
                    {
                        Environment.SetEnvironmentVariable(pair.Key, pair.Value);
                    }
                }
                Environment.SetEnvironmentVariable("PATH", path);
                Environment.SetEnvironmentVariable("PATHEXT", pathExt);
                if (cwd is not null)
                {
                    Environment.CurrentDirectory = cwd;
                }
                Console.SetOut(outWriter);
                Console.SetError(errWriter);
                if (stdin is not null)
                {
                    Console.SetIn(new StringReader(stdin));
                }
                int exit = Program.Main(args);
                if (seedName is not null)
                {
                    Environment.SetEnvironmentVariable(seedName, seedValue);
                    observedSeed = Environment.GetEnvironmentVariable(seedName);
                }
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
                Environment.SetEnvironmentVariable("PATH", oldPath);
                Environment.SetEnvironmentVariable("PATHEXT", oldPathExt);
                for (int i = savedVariables.Count - 1; i >= 0; i--)
                {
                    Environment.SetEnvironmentVariable(savedVariables[i].Name, savedVariables[i].Value);
                }
                if (oldCwd is not null)
                {
                    Environment.CurrentDirectory = oldCwd;
                }
                if (observeName is not null)
                {
                    observedAfter = Environment.GetEnvironmentVariable(observeName);
                }
            }
        }
    }

    /// <summary>平台可执行文件名（Windows 追加 .exe；测试统一声明小写 PATHEXT 以对齐词法拼接输出）。</summary>
    public static string ExeName(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    /// <summary>以平台分隔符拼接 PATH。</summary>
    public static string JoinPath(params string[] dirs) => string.Join(Path.PathSeparator, dirs);

    /// <summary>JSON 字符串值中的反斜杠转义。</summary>
    public static string J(string s) => s.Replace("\\", "\\\\");
}
