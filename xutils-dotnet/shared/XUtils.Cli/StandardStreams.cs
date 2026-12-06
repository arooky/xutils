using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace XUtils.Cli;

/// <summary>只装配标准文本流；不改变代码页/控制台模式，不参与命令生命周期或原始字节转发。</summary>
public static partial class StandardStreams
{
    /// <summary>输出控制台用Unicode，重定向用无BOM UTF8。输入默认保留；显式启用才装配Unicode控制台/UTF8输入。</summary>
    public static IDisposable Open(bool configureInput = false)
    {
        TextReader? input = null;
        if (configureInput)
        {
            nint handle = OperatingSystem.IsWindows() ? GetStdHandle(-10) : 0;
            input = OperatingSystem.IsWindows() && GetConsoleMode(handle, out _) != 0
                ? new UnicodeConsoleReader(buffer => ReadFromConsole(handle, buffer))
                : new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        }
        return new StreamScope(input, CreateOutput(-11), CreateOutput(-12));
    }

    public static int Run(Func<int> action, bool configureInput = false)
    {
        ArgumentNullException.ThrowIfNull(action);
        using IDisposable scope = Open(configureInput);
        return action();
    }

    public static async Task<int> RunAsync(Func<Task<int>> action, bool configureInput = false)
    {
        ArgumentNullException.ThrowIfNull(action);
        using IDisposable scope = Open(configureInput);
        return await action().ConfigureAwait(false);
    }

    private static TextWriter CreateOutput(int standardHandle)
    {
        if (OperatingSystem.IsWindows())
        {
            nint handle = GetStdHandle(standardHandle);
            if (GetConsoleMode(handle, out _) != 0)
                return new UnicodeConsoleWriter(buffer => WriteToConsole(handle, buffer));
        }
        // Console.OpenStandardOutput的内部ConsoleStream会忽略部分断管错误。
        // 标准句柄可能与子进程或另一标准流共享文件位置；必须使用系统顺序写入，不能缓存位置。
        nint rawHandle = OperatingSystem.IsWindows() ? GetStdHandle(standardHandle) : standardHandle == -11 ? 1 : 2;
        var stream = new SequentialOutputStream(buffer => WriteToHandle(rawHandle, buffer));
        return new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
    }

    internal delegate int WriteBytes(ReadOnlySpan<byte> buffer);

    /// <summary>不查询或缓存位置、不拥有标准句柄；每次写入跟随系统当前文件位置。</summary>
    internal sealed class SequentialOutputStream(WriteBytes writeBytes) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            while (!buffer.IsEmpty)
            {
                int written = writeBytes(buffer);
                if (written <= 0 || written > buffer.Length) throw new IOException("标准流写入未取得有效进展。");
                buffer = buffer[written..];
            }
        }
    }

    private static unsafe int WriteToHandle(nint handle, ReadOnlySpan<byte> buffer)
    {
        fixed (byte* pointer = buffer)
        {
            if (OperatingSystem.IsWindows())
            {
                if (WriteFile(handle, pointer, (uint)buffer.Length, out uint written, 0) == 0)
                    throw new IOException("无法写入标准流。", new Win32Exception(Marshal.GetLastPInvokeError()));
                return checked((int)written);
            }
            nint count;
            do { count = UnixWrite((int)handle, pointer, (nuint)buffer.Length); }
            while (count < 0 && Marshal.GetLastPInvokeError() == 4); // EINTR：保持剩余字节，重试同一次写入。
            if (count < 0) throw new IOException("无法写入标准流。", new Win32Exception(Marshal.GetLastPInvokeError()));
            return checked((int)count);
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static unsafe partial int WriteFile(nint handle, byte* buffer, uint count, out uint written, nint overlapped);

    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    private static unsafe partial nint UnixWrite(int descriptor, byte* buffer, nuint count);

    internal sealed class StreamScope : IDisposable
    {
        private readonly TextReader oldInput = Console.In;
        private readonly TextWriter oldOutput = Console.Out;
        private readonly TextWriter oldError = Console.Error;
        private readonly TextReader? input;
        private readonly TextWriter output;
        private readonly TextWriter error;
        private bool disposed;

        internal StreamScope(TextReader? input, TextWriter output, TextWriter error)
        {
            this.input = input; this.output = output; this.error = error;
            if (input is not null) Console.SetIn(input);
            Console.SetOut(output); Console.SetError(error);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { output.Flush(); error.Flush(); }
            finally
            {
                // 即使Flush失败也恢复调用方的Console，不关闭宿主句柄或原writer。
                Console.SetIn(oldInput); Console.SetOut(oldOutput); Console.SetError(oldError);
                try { input?.Dispose(); }
                finally { try { output.Dispose(); } finally { error.Dispose(); } }
            }
        }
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
                // 若系统只接受代理对的前半部，无法安全重试剩余半部；显式失败，避免下一次传入孤低代理项。
                if (written < count && char.IsHighSurrogate(buffer[(int)written - 1]) && char.IsLowSurrogate(buffer[(int)written]))
                    throw new IOException("控制台部分写入切断了Unicode代理对。");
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

    internal delegate int ReadCharacters(Span<char> buffer);

    internal sealed class UnicodeConsoleReader(ReadCharacters readCharacters) : TextReader
    {
        private readonly char[] buffer = new char[256];
        private int position;
        private int count;
        private bool ended;
        private bool atLineStart = true;

        private bool Fill()
        {
            if (position < count) return true;
            if (ended) return false;
            position = 0; count = readCharacters(buffer);
            if (count < 0 || count > buffer.Length) throw new IOException("控制台返回了无效的读取长度。");
            // Windows交互式文本的行首Ctrl+Z表示EOF；重定向路径仍完整保留字节内容。
            if (count == 0 || (atLineStart && buffer[0] == '\u001A')) { ended = true; count = 0; return false; }
            return true;
        }

        public override int Peek() => Fill() ? buffer[position] : -1;
        public override int Read()
        {
            if (!Fill()) return -1;
            char value = buffer[position++]; atLineStart = value is '\r' or '\n'; return value;
        }
        public override int Read(char[] target, int index, int length) => Read(target.AsSpan(index, length));
        public override int Read(Span<char> target)
        {
            if (target.IsEmpty || !Fill()) return 0;
            int length = Math.Min(target.Length, count - position);
            buffer.AsSpan(position, length).CopyTo(target); position += length; atLineStart = target[length - 1] is '\r' or '\n'; return length;
        }
    }

    private static unsafe int ReadFromConsole(nint handle, Span<char> buffer)
    {
        fixed (char* pointer = buffer)
        {
            if (ReadConsoleW(handle, pointer, (uint)buffer.Length, out uint read, 0) == 0)
                throw new IOException("无法读取控制台。", new Win32Exception(Marshal.GetLastPInvokeError()));
            return (int)read;
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static unsafe partial int ReadConsoleW(nint input, char* buffer, uint chars, out uint read, nint control);
}
