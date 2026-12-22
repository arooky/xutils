using System.Runtime.InteropServices;

namespace Whichx.Tests;

/// <summary>发现和执行采用同一判据。仅查询卷根，不在候选盘创建文件或枚举内容。</summary>
internal static class CrossDrive
{
    internal static string? Find(string path)
    {
        string? root = Path.GetPathRoot(path);
        if (root is not { Length: 3 } || root[1] != ':') return null;
        return Select(root, Directory.GetLogicalDrives(), LocalVolume);
    }

    internal static string? Select(string source, IEnumerable<string> roots, Func<string, string?> volume)
    {
        string? current = volume(source);
        if (current is null) return null;
        foreach (string root in roots)
        {
            if (root.Equals(source, StringComparison.OrdinalIgnoreCase)) continue;
            if (volume(root) is string id && !id.Equals(current, StringComparison.OrdinalIgnoreCase))
                return root;
        }
        return null;
    }

    private static string? LocalVolume(string root)
    {
        var drive = new DriveInfo(root);
        if (drive.DriveType != DriveType.Fixed || !drive.IsReady || !Directory.Exists(root)) return null;
        // 同一卷可有多个盘符，必须比较卷标识。
        char[] id = new char[64];
        return GetVolumeNameForVolumeMountPointW(root, id, id.Length)
            ? new string(id).TrimEnd('\0') : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string root, [Out] char[] name, int length);
}
