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
        => RunCore(null, stdin, path, pathExt, args);

    /// <summary>
    /// 进程内运行 whichx 并临时切换工作目录：cwd 非 null 时在锁内保存旧 cwd、设为新 cwd，finally 恢复；
    /// 用于 --relative 等依赖 cwd 的用例，避免进程级状态泄漏到其他串行用例（设计文档 §2.7.3）。
    /// </summary>
    public static CliResult RunInCwd(string? cwd, string? stdin, string? path, string? pathExt, params string[] args)
        => RunCore(cwd, stdin, path, pathExt, args);

    /// <summary>Run / RunInCwd 的共享实现：全部进程级共享状态（PATH/PATHEXT/cwd/Console）的保存与恢复均在全局锁内完成。</summary>
    private static CliResult RunCore(string? cwd, string? stdin, string? path, string? pathExt, string[] args)
    {
        lock (Gate)
        {
            string? oldPath = Environment.GetEnvironmentVariable("PATH");
            string? oldPathExt = Environment.GetEnvironmentVariable("PATHEXT");
            // cwd 非 null 时才保存旧值，避免无谓的进程级状态读写
            string? oldCwd = cwd is null ? null : Environment.CurrentDirectory;
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            TextReader oldIn = Console.In;
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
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
                if (oldCwd is not null)
                {
                    Environment.CurrentDirectory = oldCwd;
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
