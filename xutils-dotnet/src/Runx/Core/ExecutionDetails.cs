using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json.Serialization;

namespace Runx;

/// <summary>子进程映像是一次观察，显式传入的命令路径只是推断。离线读取不解析任何路径。</summary>
internal sealed record ExecutionDetails(
    [property: JsonRequired] string? WorkingDirectory,
    [property: JsonRequired] string Platform,
    [property: JsonRequired] string? ExecutablePath,
    [property: JsonRequired] string PathSource)
{
    internal bool IsValid => Platform is "windows" or "linux" or "macos" or "other"
        && WorkingDirectory is not "" && WorkingDirectory?.Contains('\0') != true
        && (PathSource switch
        {
            "process_image" or "explicit_path" => !string.IsNullOrEmpty(ExecutablePath) && !ExecutablePath.Contains('\0'),
            "unavailable" => ExecutablePath is null,
            _ => false,
        });

    internal static ExecutionDetails Prepare(string command)
    {
        string platform = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux"
            : OperatingSystem.IsMacOS() ? "macos" : "other";
        string? directory = null, path = null;
        try
        {
            directory = Environment.CurrentDirectory;
            if (Path.IsPathFullyQualified(command)
                || command.AsSpan().ContainsAny(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                path = Path.GetFullPath(command, directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // 工作目录可能已被删除，推断失败仍保留已取得的部分。
        }
        return new(directory, platform, path, path is null ? "unavailable" : "explicit_path");
    }

    internal ExecutionDetails Observe(Process process)
    {
        try
        {
            using ProcessModule? module = process.MainModule;
            if (module?.FileName is { Length: > 0 } path && Path.IsPathFullyQualified(path) && !process.HasExited)
                return this with { ExecutablePath = path, PathSource = "process_image" };
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException
            or IOException or UnauthorizedAccessException or ArgumentException)
        {
            // 短进程可能已经退出，系统也可能禁止读取映像。
        }
        return this;
    }
}
