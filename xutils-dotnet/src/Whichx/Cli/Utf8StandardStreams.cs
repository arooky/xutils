using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Whichx;

/// <summary>控制台写 Unicode；重定向标准流写无 BOM UTF-8，不修改宿主代码页。</summary>
internal static partial class Utf8StandardStreams
{
    internal static int Run(Func<int> action)
    {
        TextReader oldIn = Console.In;
        TextWriter oldOut = Console.Out;
        TextWriter oldError = Console.Error;
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        using var input = new StreamReader(Console.OpenStandardInput(), encoding, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        using TextWriter output = CreateOutput(-11, Console.OpenStandardOutput(), encoding);
        using TextWriter error = CreateOutput(-12, Console.OpenStandardError(), encoding);
        try
        {
            Console.SetIn(input);
            Console.SetOut(output);
            Console.SetError(error);
            return action();
        }
        finally
        {
            Console.SetIn(oldIn);
            Console.SetOut(oldOut);
            Console.SetError(oldError);
        }
    }

    private static TextWriter CreateOutput(int standardHandle, Stream stream, Encoding encoding)
    {
        // stdout/stderr 必须分别探测，支持其中一条重定向、另一条仍连接控制台。
        if (OperatingSystem.IsWindows())
        {
            nint handle = GetStdHandle(standardHandle);
            if (GetConsoleMode(handle, out _) != 0)
            {
                return new UnicodeConsoleWriter(buffer => WriteToConsole(handle, buffer));
            }
        }
        return new StreamWriter(stream, encoding, leaveOpen: true) { AutoFlush = true };
    }

    internal delegate uint WriteCharacters(ReadOnlySpan<char> value);

    internal sealed class UnicodeConsoleWriter(WriteCharacters writeCharacters) : TextWriter
    {
        private char pendingHighSurrogate;
        public override Encoding Encoding => Encoding.Unicode;
        public override void Write(char value) => Write(new ReadOnlySpan<char>(in value));
        public override void Write(string? value) => Write(value.AsSpan());
        public override void Write(char[] buffer, int index, int count) => Write(buffer.AsSpan(index, count));

        public override void Write(ReadOnlySpan<char> buffer)
        {
            if (buffer.IsEmpty) return;
            if (pendingHighSurrogate != 0)
            {
                char previous = pendingHighSurrogate;
                pendingHighSurrogate = '\0';
                if (char.IsLowSurrogate(buffer[0]))
                {
                    ReadOnlySpan<char> pair = [previous, buffer[0]];
                    WriteCore(pair);
                    buffer = buffer[1..];
                }
                else WriteCore("\uFFFD");
            }
            // Write(char) 也可分两次交付代理对；保持与一次 Write(string) 相同的字符语义。
            if (!buffer.IsEmpty && char.IsHighSurrogate(buffer[^1]))
            {
                pendingHighSurrogate = buffer[^1];
                buffer = buffer[..^1];
            }
            WriteCore(buffer);
        }

        private void WriteCore(ReadOnlySpan<char> buffer)
        {
            while (!buffer.IsEmpty)
            {
                int count = Math.Min(buffer.Length, 16 * 1024);
                if (count < buffer.Length && char.IsHighSurrogate(buffer[count - 1])) count--;
                uint written = writeCharacters(buffer[..count]);
                if (written == 0 || written > count) throw new IOException("控制台写入未取得有效进展。");
                buffer = buffer[(int)written..];
            }
        }

        public override void Flush()
        {
            if (pendingHighSurrogate == 0) return;
            pendingHighSurrogate = '\0';
            WriteCore("\uFFFD");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Flush();
            base.Dispose(disposing);
        }
    }

    private static unsafe uint WriteToConsole(nint handle, ReadOnlySpan<char> buffer)
    {
        fixed (char* pointer = buffer)
        {
            if (WriteConsoleW(handle, pointer, (uint)buffer.Length, out uint written, 0) == 0)
                throw new IOException("无法写入控制台。", new Win32Exception(Marshal.GetLastPInvokeError()));
            return written;
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint GetStdHandle(int nStdHandle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int GetConsoleMode(nint hConsoleHandle, out uint lpMode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static unsafe partial int WriteConsoleW(nint hConsoleOutput, char* lpBuffer, uint nNumberOfCharsToWrite, out uint lpNumberOfCharsWritten, nint lpReserved);
}
