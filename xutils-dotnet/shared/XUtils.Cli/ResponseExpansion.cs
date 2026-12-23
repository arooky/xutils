using System.CommandLine;
using System.CommandLine.Parsing;
using System.Text;

namespace XUtils.Cli;

/// <summary>
/// 只在单次命令解析内缓存。顶层替换和嵌套文件均按每次引用扣减预算，
/// 包括空文件、注释和后来被其他文件替换的参数。绑定复核只看已冻结的结果。
/// </summary>
internal abstract class ResponseExpansion<TError> where TError : Exception
{
    private const int ByteLimit = 8 * 1024 * 1024;
    private const int TokenLimit = 65_536;
    private const int FileLimit = 4_096;

    private sealed record Content(string[] Tokens, int Bytes);
    private sealed record Replacement(string[]? Tokens, string? Error, int Bytes, int Count, int Files);

    private readonly Func<string, Stream> open;
    private readonly Func<string, TError> usage;
    private readonly Dictionary<string, Content> contents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Replacement> replacements = new(StringComparer.Ordinal);
    private int bytesLeft = ByteLimit, tokensLeft = TokenLimit, filesLeft = FileLimit;

    internal ParserConfiguration Configuration { get; }
    internal int FileReadCount => contents.Count;

    protected ResponseExpansion(Func<string, Stream> open, Func<string, TError> usage)
    {
        this.open = open;
        this.usage = usage;
        Configuration = new ParserConfiguration { ResponseFileTokenReplacer = Replace };
    }

    protected virtual bool IsFrozen => false;
    protected virtual bool StopAtSeparator => false;
    protected virtual bool BindLiteral(List<string> arguments, string value) => false;

    protected string[]? CachedTokens(string key) =>
        replacements.TryGetValue(key, out var entry) ? entry.Tokens : null;

    protected bool Replace(string token, out IReadOnlyList<string>? tokens, out string? error)
    {
        if (IsFrozen && !replacements.ContainsKey(token))
            throw usage("无法定位原参数，请将路径放在 -- 后。");

        int bytes = bytesLeft, count = tokensLeft, files = filesLeft;
        try
        {
            if (!replacements.TryGetValue(token, out var entry))
            {
                var result = ReadExpanded(token);
                entry = new(result, null, bytes - bytesLeft, count - tokensLeft, files - filesLeft);
                replacements.Add(token, entry);
            }
            else if (!IsFrozen)
            {
                Charge(entry.Bytes, entry.Count, entry.Files);
            }
            tokens = entry.Tokens;
            error = entry.Error;
            return error is null;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or TError)
        {
            tokens = null;
            error = failure is TError ? failure.Message : $"无法读取响应文件：'{token}'";
            // 缓存重放超限也要冻结为失败。参数归属复核不可重复展开已拒绝的顶层替换。
            replacements[token] = new(null, error, bytes - bytesLeft, count - tokensLeft, files - filesLeft);
            return false;
        }
    }

    private void Charge(int bytes, int tokens, int files)
    {
        if (files > filesLeft) throw usage("响应文件累计引用不能超过 4096 次。");
        if (bytes > bytesLeft) throw usage("响应文件累计输入不能超过 8 MiB。");
        if (tokens > tokensLeft) throw usage("响应文件累计分词不能超过 65536 个。");
        bytesLeft -= bytes;
        tokensLeft -= tokens;
        filesLeft -= files;
    }

    private static string Key(string path)
    {
        if (OperatingSystem.IsWindows()) return Path.GetFullPath(path);
        // Unix 由 open 按原顺序遍历目录、链接和 ..。不可把 regular/../a 当成 a，
        // 也不可让 file/. 退化成普通文件。只合并重复分隔符和中间的单点。
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (path.Contains('\0')) throw new ArgumentException("路径含 NUL", nameof(path));
        if (path == ".") return Environment.CurrentDirectory;
        string full = Path.IsPathRooted(path) ? path : Path.Join(Environment.CurrentDirectory, path);
        if (!full.Contains("/./", StringComparison.Ordinal) && !full.Contains("//", StringComparison.Ordinal))
            return full;

        var key = new StringBuilder();
        foreach (Range range in full.AsSpan().Split('/'))
        {
            var part = full.AsSpan(range);
            if (range.End.GetOffset(full.Length) < full.Length && (part.IsEmpty || part.SequenceEqual("."))) continue;
            key.Append('/').Append(part);
        }
        return key.ToString();
    }

    private string[] ReadExpanded(string token)
    {
        var active = new HashSet<string>(contents.Comparer);
        var stack = new Stack<(string Key, string[] Tokens, int Next)>();
        var result = new List<string>();
        bool literal = false;
        void Push(string path)
        {
            Charge(0, 0, 1);
            string key = Key(path);
            if (!active.Add(key)) throw usage($"响应文件出现循环引用：'{key}'");
            if (!contents.TryGetValue(key, out var content))
            {
                content = ReadFile(key);
                contents.Add(key, content);
            }
            else Charge(content.Bytes, content.Tokens.Length, 0);
            stack.Push((key, content.Tokens, 0));
        }

        Push(token);
        while (stack.TryPop(out var frame))
        {
            if (frame.Next == frame.Tokens.Length)
            {
                active.Remove(frame.Key);
                continue;
            }
            string value = frame.Tokens[frame.Next++];
            stack.Push(frame);
            if (!literal && BindLiteral(result, value)) continue;
            // 嵌套路径相对进程当前目录，与 System.CommandLine 一致。
            if (!literal && value.Length > 1 && value[0] == '@') Push(value[1..]);
            else
            {
                result.Add(value);
                if (StopAtSeparator && value == "--") literal = true;
            }
        }
        return result.ToArray();
    }

    private Content ReadFile(string path)
    {
        int before = bytesLeft;
        using Stream input = open(path);
        if (input.CanSeek && input.Length > bytesLeft) throw usage("响应文件累计输入不能超过 8 MiB。");
        using var bounded = new BoundedInput(input, this);
        using var reader = new StreamReader(bounded, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var values = new List<string>();
        while (reader.ReadLine() is string line)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed[0] == '#') continue;
            foreach (string part in CommandLineParser.SplitCommandLine(trimmed))
            {
                Charge(0, 1, 0);
                values.Add(part);
            }
        }
        return new(values.ToArray(), before - bytesLeft);
    }

    // 在解码和 ReadLine 分配前限制实际读取，即使普通文件正在增长或报告长度为零。
    private sealed class BoundedInput(Stream input, ResponseExpansion<TError> owner) : Stream
    {
        public override int Read(Span<byte> buffer)
        {
            int read = input.Read(buffer[..Math.Min(buffer.Length, owner.bytesLeft + 1)]);
            owner.Charge(read, 0, 0);
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
