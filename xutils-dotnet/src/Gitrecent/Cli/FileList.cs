using System.Runtime.InteropServices;

namespace Gitrecent;

internal static partial class FileList
{
    internal static void Write(string repo, IEnumerable<string> paths, bool zero, bool existing)
    {
        string prefix = Path.GetRelativePath(Environment.CurrentDirectory, repo);
        if (OperatingSystem.IsWindows()) prefix = prefix.Replace('\\', '/');
        prefix = prefix == "." ? "" : prefix.TrimEnd('/') + "/";
        List<string>? selected = existing ? [] : null;
        // 来源只有已排序的内存集合。无过滤的 NUL 清单无需再遍历一遍。
        if (!zero || existing)
        {
            foreach (string path in paths)
            {
                if (existing && !IsRegular(repo, path)) continue;
                if (!zero && (prefix.AsSpan().ContainsAny('\r', '\n') || path.AsSpan().ContainsAny('\r', '\n')))
                    throw new GitrecentException("invalid_path", "路径包含换行，请改用 --files-only -0。", ExitCodes.InvalidInput);
                selected?.Add(path);
            }
        }

        GitProcess.ThrowIfInterrupted();
        foreach (string path in selected ?? paths)
        {
            Console.Write(prefix.Length == 0 && path == "-" ? "./" : prefix);
            Console.Write(path);
            Console.Write(zero ? '\0' : '\n');
        }
    }

    // 只探测类型，不打开内容。逐段拒绝链接，历史目录被换成链接时不列入其目标文件。
    private static bool IsRegular(string root, string path)
    {
        string current = root;
        try
        {
            foreach (Range range in path.AsSpan().Split('/'))
            {
                string part = path[range];
                if (part is "" or "." or ".." || part.Contains('\0'))
                    throw GitrecentException.GitFailed("Git 文件路径无效");
                if (OperatingSystem.IsWindows() && (part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                    || part.EndsWith('.') || part.EndsWith(' ') || CommandRuntime.ContainsWindowsDevice(part)))
                    return false;
                current = Path.Join(current, part);
                FileAttributes attributes = File.GetAttributes(current);
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0) return false;
                bool directory = (attributes & FileAttributes.Directory) != 0;
                if (range.End.GetOffset(path.Length) == path.Length)
                    return !directory && (OperatingSystem.IsWindows() || IsUnixRegular(current));
                if (!directory) return false;
            }
            return false;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (UnauthorizedAccessException) { throw GitrecentException.PermissionDenied(current); }
        catch (IOException) { throw new GitrecentException("file_check_failed", "无法检查历史路径的文件类型。", ExitCodes.ResultNo); }
    }

    // FileAttributes 无法区分 Unix 普通文件、设备和 FIFO。lstat 不跟随末级链接且无需打开文件。
    private static unsafe bool IsUnixRegular(string path)
    {
        byte* buffer = stackalloc byte[512];
        int status;
        do { status = LStat(path, (nint)buffer); }
        while (status < 0 && Marshal.GetLastPInvokeError() == 4);
        if (status != 0)
        {
            return Marshal.GetLastPInvokeError() switch
            {
                2 or 20 => false, // ENOENT、ENOTDIR
                1 or 13 => throw new UnauthorizedAccessException(),
                _ => throw new IOException(),
            };
        }
        // 与本仓 ResponseFileInput 的原生 stat ABI 一致：Darwin、Linux ARM、Linux x64。
        int offset = OperatingSystem.IsMacOS() ? 4
            : RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64 ? 16 : 24;
        uint mode = OperatingSystem.IsMacOS() ? *(ushort*)(buffer + offset) : *(uint*)(buffer + offset);
        return (mode & 0xf000) == 0x8000;
    }

    [LibraryImport("libc", EntryPoint = "lstat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int LStat(string path, nint buffer);
}
