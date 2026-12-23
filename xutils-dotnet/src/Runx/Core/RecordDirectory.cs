using Microsoft.Win32.SafeHandles;

namespace Runx;

/// <summary>读取已有记录。Linux 由内核按原顺序解析目录，子项和标记始终相对于同一句柄。</summary>
internal sealed class RecordDirectory : IDisposable
{
    private readonly SafeFileHandle? handle;
    private int? Fd => handle?.DangerousGetHandle().ToInt32();
    internal string FullName { get; }

    internal RecordDirectory(string dir)
    {
        try
        {
            // 保留空串、嵌入 NUL 等校验。含 .. 时不能用按字面折叠后的路径打开或报告目录。
            string normalized = Path.GetFullPath(dir);
            if (!OperatingSystem.IsLinux())
            {
                if (File.Exists(normalized)) throw RunxException.InvalidRecord("记录路径不是目录");
                FullName = normalized;
                return;
            }
            FullName = dir.Split('/').Contains("..")
                ? Path.IsPathRooted(dir) ? dir : Path.Join(Environment.CurrentDirectory, dir)
                : normalized;
            // AT_FDCWD。保留记录目录可经过链接的读策略，严格模式只拒绝末段链接。
            handle = RecordInput.Metadata(-100, FullName, directory: true);
        }
        catch (FileNotFoundException)
        {
            throw RunxException.RecordNotFound(dir);
        }
        catch (UnauthorizedAccessException)
        {
            throw RunxException.PermissionDenied(dir);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw RunxException.InvalidRecord("记录目录路径无效");
        }
    }

    internal FileStream Open(string name, bool strict)
    {
        if (Fd is int fd) return RecordInput.Open(name, strict, fd);
        string path = Path.Combine(FullName, name);
        if (Directory.Exists(path)) throw RunxException.InvalidRecord($"{name} 必须为文件");
        return RecordInput.Open(path, strict);
    }

    internal long LegacyLength(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            using var handle = RecordInput.OpenWindows(Path.Combine(FullName, name), metadataOnly: true);
            if ((File.GetAttributes(handle) & (FileAttributes.Directory | FileAttributes.Device)) != 0)
                throw RunxException.InvalidRecord("捕获路径必须为普通文件");
            return RandomAccess.GetLength(handle);
        }
        if (Fd is not int fd) return new FileInfo(Path.Combine(FullName, name)).Length;
        using var item = RecordInput.Metadata(fd, name);
        if (!RecordInput.IsRegular(item, out long length)) throw RunxException.InvalidRecord("捕获路径必须为普通文件");
        return length;
    }

    internal void EnsurePublished()
    {
        try
        {
            if (Fd is int fd)
            {
                using var marker = RecordInput.Metadata(fd, OutputDirectory.Incomplete, noFollow: true);
            }
            else File.GetAttributes(Path.Combine(FullName, OutputDirectory.Incomplete));
        }
        catch (IOException e) when (e is FileNotFoundException or DirectoryNotFoundException) { return; }
        throw RunxException.InvalidRecord("记录尚未发布，可能仍在写入或上次写入中断");
    }

    public void Dispose() => handle?.Dispose();
}
