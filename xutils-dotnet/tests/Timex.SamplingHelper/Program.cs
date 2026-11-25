using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization;

// timex v0.5 真实进程夹具：把每次启动记到 journal，可选地再拉起一个会停留的子进程。
// 不写 stdout，避免污染继承到 timex 标准输出上的结果。

if (OperatingSystem.IsWindows())
{
    // 忽略 Ctrl+Break，避免进程组信号把夹具自己打死，从而绕过 timex 的进程树终止。
    WinIgnoreBreak.Install();
}

string? journal = null;
int sleepMs = 0;
int exitCode = 0;
int spawnChildMs = 0;
string? childPidPath = null;
string? childJournal = null;
string? rawStdout = null;
string? rawStderr = null;
string? stdinCopy = null;
string? argvJson = null;

try
{
    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--journal":
                journal = Next(args, ref i);
                break;
            case "--sleep-ms":
                sleepMs = int.Parse(Next(args, ref i), CultureInfo.InvariantCulture);
                break;
            case "--exit-code":
                exitCode = int.Parse(Next(args, ref i), CultureInfo.InvariantCulture);
                break;
            case "--spawn-child-ms":
                spawnChildMs = int.Parse(Next(args, ref i), CultureInfo.InvariantCulture);
                break;
            case "--child-pid":
                childPidPath = Next(args, ref i);
                break;
            case "--child-journal":
                childJournal = Next(args, ref i);
                break;
            case "--raw-stdout": rawStdout = Next(args, ref i); break;
            case "--raw-stderr": rawStderr = Next(args, ref i); break;
            case "--stdin-copy": stdinCopy = Next(args, ref i); break;
            case "--argv-json": argvJson = Next(args, ref i); break;
        }
    }
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}

if (string.IsNullOrEmpty(journal))
{
    Console.Error.WriteLine("missing --journal");
    return 2;
}

WriteJournal(journal, args);
if (argvJson is not null) File.WriteAllText(argvJson, JsonSerializer.Serialize(args, HelperJsonContext.Default.StringArray));
if (rawStdout is not null) Console.OpenStandardOutput().Write(File.ReadAllBytes(rawStdout));
if (rawStderr is not null) Console.OpenStandardError().Write(File.ReadAllBytes(rawStderr));
if (stdinCopy is not null)
{
    using Stream output = File.Open(stdinCopy, FileMode.CreateNew, FileAccess.Write);
    Console.OpenStandardInput().CopyTo(output);
}

if (spawnChildMs > 0)
{
    if (string.IsNullOrEmpty(childPidPath) || string.IsNullOrEmpty(childJournal))
    {
        Console.Error.WriteLine("spawn requires --child-pid and --child-journal");
        return 2;
    }

    string self = Environment.ProcessPath ?? throw new InvalidOperationException("no process path");
    var childStart = new ProcessStartInfo(self) { UseShellExecute = false };
    childStart.ArgumentList.Add("--journal");
    childStart.ArgumentList.Add(childJournal);
    childStart.ArgumentList.Add("--sleep-ms");
    childStart.ArgumentList.Add(spawnChildMs.ToString(CultureInfo.InvariantCulture));
    childStart.ArgumentList.Add("--exit-code");
    childStart.ArgumentList.Add("0");
    Process child = Process.Start(childStart) ?? throw new InvalidOperationException("child did not start");
    WriteText(childPidPath, child.Id.ToString(CultureInfo.InvariantCulture));
}

if (sleepMs > 0)
{
    Thread.Sleep(sleepMs);
}

return exitCode;

static string Next(string[] argv, ref int index)
{
    if (index + 1 >= argv.Length)
    {
        throw new InvalidOperationException("missing option value");
    }

    index++;
    return argv[index];
}

static void WriteJournal(string path, string[] argv)
{
    WriteText(path, Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "\t" + string.Join("\t", argv) + Environment.NewLine, append: true);
}

static void WriteText(string path, string text, bool append = false)
{
    string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
    if (!string.IsNullOrEmpty(directory))
    {
        Directory.CreateDirectory(directory);
    }

    if (append)
    {
        File.AppendAllText(path, text);
    }
    else
    {
        File.WriteAllText(path, text);
    }
}

static class WinIgnoreBreak
{
    private delegate bool ConsoleCtrlDelegate(uint ctrlType);

    private static readonly ConsoleCtrlDelegate Ignore = static _ => true;

    [SupportedOSPlatform("windows")]
    internal static void Install() => SetConsoleCtrlHandler(Ignore, true);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll")]
    private static extern bool SetConsoleCtrlHandler(ConsoleCtrlDelegate handler, bool add);
}

[JsonSerializable(typeof(string[]))]
internal partial class HelperJsonContext : JsonSerializerContext;
