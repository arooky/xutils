using System.Runtime.InteropServices;

namespace Gitrecent;

/// <summary>沿用标准流的顺序写语义。Console.OpenStandardOutput 会吞掉部分断管错误。</summary>
internal static partial class RawOutput
{
    internal static unsafe void Write(ReadOnlySpan<byte> bytes)
    {
        nint handle = OperatingSystem.IsWindows() ? GetStdHandle(-11) : 1;
        while (!bytes.IsEmpty)
        {
            GitProcess.ThrowIfInterrupted();
            fixed (byte* pointer = bytes)
            {
                int size = Math.Min(bytes.Length, 65536);
                int written;
                if (OperatingSystem.IsWindows())
                {
                    if (WriteFile(handle, pointer, size, out written, 0) == 0) throw new IOException();
                }
                else
                {
                    written = (int)UnixWrite(1, pointer, (nuint)size);
                    if (written < 0 && Marshal.GetLastPInvokeError() == 4) continue; // EINTR
                }
                if (written <= 0 || written > size) throw new IOException();
                bytes = bytes[written..];
            }
        }
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetStdHandle(int type);

    [LibraryImport("kernel32.dll")]
    private static unsafe partial int WriteFile(nint handle, byte* buffer, int count, out int written, nint overlapped);

    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    private static unsafe partial nint UnixWrite(int descriptor, byte* buffer, nuint count);
}
