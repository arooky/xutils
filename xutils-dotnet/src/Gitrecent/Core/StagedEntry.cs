using System.Buffers.Text;
using System.Globalization;
using System.Text;

namespace Gitrecent;

/// <summary>一次 ls-files 同时绑定模式、对象号、阶段、字面路径和意向位。</summary>
internal static class StagedEntry
{
    internal static string ValidatePath(string path)
    {
        if (OperatingSystem.IsWindows()) path = path.Replace('\\', '/');
        if (path.Length == 0 || path.Contains('\0')
            || path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '/' or '\\'
            || OperatingSystem.IsWindows() && path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':')
            throw Invalid("请使用仓库根相对的完整文件路径。");
        foreach (Range range in path.AsSpan().Split('/'))
            if (path.AsSpan()[range] is "" or "." or "..")
                throw Invalid("路径不能含空段、. 或 ..。");
        return path;
    }

    internal static string ObjectId(string record, string path)
    {
        if (record.Length == 0) throw Missing("索引中没有该路径，请核对大小写和暂存状态。");
        int tab = record.IndexOf('\t');
        int nul = record.IndexOf('\0');
        if (tab < 0 || nul <= tab + 1) throw BadRecord();
        string[] fields = record[..tab].Split(' ');
        if (fields.Length != 3 || !GitProcess.IsFullOid(fields[1])) throw BadRecord();
        if (!record.AsSpan(tab + 1, nul - tab - 1).SequenceEqual(path))
            throw Invalid("请指定一个大小写完全一致的文件，不能指定目录。");
        if (fields[2] is "1" or "2" or "3")
            throw GitrecentException.GitFailed("该路径存在未解决的合并冲突。");
        if (fields[2] != "0") throw BadRecord();
        if (fields[0] is "120000" or "160000" or "040000")
            throw Invalid("索引路径必须是普通文件，不能是链接、子模块或目录。");
        if (fields[0] is not ("100644" or "100755")) throw BadRecord();

        // --debug 没有稳定格式，遇到未知布局或多条记录一律拒绝。
        uint flags = ReadFlags(record.AsSpan(nul + 1));
        const uint IntentToAdd = 0x20000000;
        if ((flags & IntentToAdd) != 0) throw Missing("该路径只有添加意向，请先暂存文件内容。");
        return fields[1];
    }

    private static uint ReadFlags(ReadOnlySpan<char> debug)
    {
        // 不能跳过未知列再搜索 flags，否则将来布局变化可能把占位项当成已暂存的空文件。
        ReadNumber(ref debug, "  ctime: ");
        ReadNumber(ref debug, ":");
        ReadNumber(ref debug, "\n  mtime: ");
        ReadNumber(ref debug, ":");
        ReadNumber(ref debug, "\n  dev: ");
        ReadNumber(ref debug, "\tino: ");
        ReadNumber(ref debug, "\n  uid: ");
        ReadNumber(ref debug, "\tgid: ");
        ReadNumber(ref debug, "\n  size: ");
        const string marker = "\tflags: ";
        if (!debug.StartsWith(marker, StringComparison.Ordinal) || debug[^1] != '\n') throw BadRecord();
        ReadOnlySpan<char> hex = debug[marker.Length..^1];
        if (hex.Length is < 1 or > 8 || hex.ContainsAnyExcept("0123456789abcdefABCDEF")
            || !uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint flags))
            throw BadRecord();
        return flags;
    }

    private static void ReadNumber(ref ReadOnlySpan<char> text, string prefix)
    {
        if (!text.StartsWith(prefix, StringComparison.Ordinal)) throw BadRecord();
        text = text[prefix.Length..];
        int n = 0;
        while (n < text.Length && char.IsAsciiDigit(text[n])) n++;
        if (n is < 1 or > 10 || !uint.TryParse(text[..n], NumberStyles.None, CultureInfo.InvariantCulture, out _))
            throw BadRecord();
        text = text[n..];
    }

    internal static ReadOnlyMemory<byte> Blob(ReadOnlyMemory<byte> response, string oid)
    {
        int lf = response.Span.IndexOf((byte)'\n');
        if (lf < 0 || lf > 100) throw BadRecord();
        ReadOnlySpan<byte> header = response.Span[..lf];
        if (!header.StartsWith(Encoding.ASCII.GetBytes(oid + " "))) throw BadRecord();
        header = header[(oid.Length + 1)..];
        if (header.SequenceEqual("missing"u8)) throw Missing("本地缺少暂存对象，未执行网络抓取。");
        if (!header.StartsWith("blob "u8)) throw Invalid("索引对象不是普通文件内容。");
        if (!Utf8Parser.TryParse(header[5..], out int size, out int consumed) || consumed != header.Length - 5
            || size < 0 || response.Length - lf - 2 != size || response.Span[^1] != '\n') throw BadRecord();
        if (size > GitProcess.MaxRangeOutputBytes) throw Invalid("暂存文件超过 64 MiB。");
        return response.Slice(lf + 1, size);
    }

    private static GitrecentException Invalid(string message) => new("invalid_path", message, ExitCodes.InvalidInput);
    private static GitrecentException Missing(string message)
        => new("not_found", message, ExitCodes.NotFound) { HasGuidance = true };
    private static GitrecentException BadRecord() => GitrecentException.GitFailed("无法确认唯一的索引记录或完整的对象内容。");
}
