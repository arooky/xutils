namespace Linex;

internal static partial class CommandRuntime
{
    private static IEnumerable<string> ReadList(string? source)
    {
        if (string.IsNullOrEmpty(source)) throw LinexException.InvalidPath("清单路径不能为空。");
        try
        {
            byte[] bytes;
            if (source == "-")
            {
                bytes = ReadInput(static input =>
                {
                    using var buffer = new MemoryStream();
                    input.CopyTo(buffer);
                    return buffer.ToArray();
                });
            }
            else
            {
                if ((File.GetAttributes(ResolveParentPrefix(source)) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw LinexException.NotAFile(source);
                AcceptRegularFile(source, topLevel: true, []);
                bytes = ReadRegularBytes(source, source);
            }
            return PathList.Decode(bytes, source);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        { throw LinexException.NotFound(source); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        { throw LinexException.InvalidPath("清单路径无效。"); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        { throw LinexException.PermissionDenied(source); }
    }
}
