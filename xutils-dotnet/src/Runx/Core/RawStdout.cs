using System.Runtime.InteropServices;

namespace Runx;

/// <summary>Console 的标准流会忽略部分断管错误。直接检查系统写入结果，才能报告部分导出。</summary>
internal static partial class RawStdout
{
    [LibraryImport("kernel32.dll")]
    private static partial nint GetStdHandle(int id);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static unsafe partial int WriteFile(nint handle, byte* data, int count, out int written, nint overlapped);

    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    private static unsafe partial nint UnixWrite(int fd, byte* data, nuint count);

    internal static int WriteText(string text, int exitCode)
    {
        try
        {
            if (Console.IsOutputRedirected)
            {
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);
                Write(bytes, bytes.Length);
            }
            else
            {
                Console.Write(text);
            }
            return exitCode;
        }
        catch (IOException)
        {
            Console.Error.WriteLine("标准输出写入失败");
            return ExitCodes.ResultNo;
        }
    }

    internal static unsafe void Write(byte[] buffer, int count)
    {
        fixed (byte* start = buffer)
        {
            int offset = 0;
            while (offset < count)
            {
                int written;
                if (OperatingSystem.IsWindows())
                {
                    if (WriteFile(GetStdHandle(-11), start + offset, count - offset, out written, 0) == 0)
                        throw new IOException("标准输出写入失败");
                }
                else
                {
                    written = (int)UnixWrite(1, start + offset, (nuint)(count - offset));
                    if (written < 0 && Marshal.GetLastPInvokeError() == 4) continue; // EINTR
                }
                if (written <= 0) throw new IOException("标准输出写入失败");
                offset += written;
            }
        }
    }
}
