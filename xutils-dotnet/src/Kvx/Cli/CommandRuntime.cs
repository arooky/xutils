using System.CommandLine;
using System.CommandLine.Parsing;
using System.Runtime.CompilerServices;
using System.Text;

namespace Kvx;

/// <summary>在测试替换 <see cref="Console.In"/> 之前记住进程最初的标准输入。</summary>
internal static class StdinCapture
{
    internal static TextReader Initial { get; private set; } = TextReader.Null;

    [ModuleInitializer]
    internal static void Capture() => Initial = Console.In;
}

/// <summary>
/// 命令运行骨架：读文件或 stdin、调用纯函数核心、双轨输出与异常映射（conventions §3）。
/// 读文件是 I/O，不得下沉 Core。
/// </summary>
internal static class CommandRuntime
{
    private static readonly UTF8Encoding Utf8Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    internal static int Inspect(ParseResult parseResult, GlobalOptions globals, Argument<string> fileArgument)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            string file = RequirePath(parseResult, fileArgument, allowStdin: true);
            KvDocument doc = Load(file, parseResult, globals);
            var result = InspectResult.From(file, doc);
            WriteInspect(ctx, result);
            return ExitCodes.Ok;
        }
        catch (KvxException e)
        {
            return Fail(ctx, "inspect", e);
        }
    }

    internal static int Get(
        ParseResult parseResult,
        GlobalOptions globals,
        Argument<string> fileArgument,
        Argument<string> keyArgument,
        Option<string?> sectionOption)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            string file = RequirePath(parseResult, fileArgument, allowStdin: true);
            string? key = parseResult.GetValue(keyArgument);
            if (string.IsNullOrWhiteSpace(key))
            {
                throw KvxException.InvalidKey("key is empty");
            }

            string? sectionFlag = parseResult.GetValue(sectionOption);
            string qualified;
            string requestedSection;
            if (sectionFlag is null)
            {
                qualified = key;
                requestedSection = "";
            }
            else
            {
                string section = sectionFlag.Trim();
                // 节名模式随方言：env/INI 可含点；TOML 表名不含点（设计文档 §2.2 / §2.4 / §2.4.1）。
                string? format = parseResult.GetValue(globals.Format);
                bool sectionOk = string.Equals(format, "toml", StringComparison.Ordinal)
                    ? TomlParser.IsValidName(section)
                    : KvParser.IsValidKey(section);
                if (section.Length == 0 || !sectionOk)
                {
                    throw KvxException.InvalidSection(
                        section.Length == 0 ? "section is empty" : "invalid section");
                }

                qualified = KvParser.Qualify(section, key);
                requestedSection = section;
            }

            KvDocument doc = Load(file, parseResult, globals);
            KvAssignment? found = doc.Find(qualified);
            var result = found is null
                ? new GetResult(file, qualified, requestedSection, Exists: false, Value: null, Line: null)
                : new GetResult(file, found.Key, found.Section, Exists: true, found.Value, found.Line);
            KvxException? error = result.Exists ? null : KvxException.MissingKey(qualified);
            WriteGet(ctx, result, error);
            return result.Exists ? ExitCodes.Ok : ExitCodes.ResultNo;
        }
        catch (KvxException e)
        {
            return Fail(ctx, "get", e);
        }
    }

    internal static int Diff(
        ParseResult parseResult,
        GlobalOptions globals,
        Argument<string> leftArgument,
        Argument<string> rightArgument)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            string left = RequirePath(parseResult, leftArgument, allowStdin: false);
            string right = RequirePath(parseResult, rightArgument, allowStdin: false);
            KvDocument leftDoc = Load(left, parseResult, globals);
            KvDocument rightDoc = Load(right, parseResult, globals);
            DiffResult result = DiffResult.Compare(left, leftDoc, right, rightDoc);
            KvxException? error = result.Identical ? null : KvxException.NotIdentical();
            WriteDiff(ctx, result, error);
            return result.Identical ? ExitCodes.Ok : ExitCodes.ResultNo;
        }
        catch (KvxException e)
        {
            return Fail(ctx, "diff", e);
        }
    }

    private static string RequirePath(ParseResult parseResult, Argument<string> argument, bool allowStdin)
    {
        string? file = parseResult.GetValue(argument);
        if (string.IsNullOrWhiteSpace(file))
        {
            throw KvxException.InvalidPath("path is empty");
        }

        if (file == "-")
        {
            if (!allowStdin)
            {
                throw KvxException.InvalidPath("stdin is not supported by diff");
            }

            return file;
        }

        if (file.StartsWith('-'))
        {
            throw KvxException.Usage($"unknown option '{file}'");
        }

        return file;
    }

    private static KvDocument Load(string source, ParseResult parseResult, GlobalOptions globals)
    {
        byte[] utf8 = source == "-" ? ReadStdin() : ReadFile(source);
        ReadOnlySpan<byte> payload = StripBom(utf8);
        string text;
        try
        {
            text = Utf8Strict.GetString(payload);
        }
        catch (DecoderFallbackException)
        {
            throw KvxException.InvalidEncoding(source);
        }

        return ParseByFormat(text, parseResult.GetValue(globals.Format));
    }

    /// <summary>缺省 env/INI；仅 <c>toml</c> 换方言。未知取值由 CLI 解析层拒绝（退出码 2）。</summary>
    private static KvDocument ParseByFormat(string text, string? format)
    {
        if (string.IsNullOrEmpty(format))
        {
            return KvParser.Parse(text);
        }

        if (format.Equals("toml", StringComparison.Ordinal))
        {
            return TomlParser.Parse(text);
        }

        throw KvxException.Usage($"unknown --format '{format}'");
    }

    private static void WriteInspect(RunContext ctx, InspectResult result)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope("inspect", result));
            return;
        }

        Console.Write(ctx.Quiet
            ? result.ToQuietText()
            : result.ToHumanBlock(ctx.Color, verbose: ctx.Verbose, reveal: ctx.Reveal));
    }

    private static void WriteGet(RunContext ctx, GetResult result, KvxException? error)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope("get", result, error));
            return;
        }

        Console.Write(ctx.Quiet ? result.ToQuietText() : result.ToHumanBlock(ctx.Color));
    }

    private static void WriteDiff(RunContext ctx, DiffResult result, KvxException? error)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope("diff", result, error));
            return;
        }

        Console.Write(ctx.Quiet
            ? result.ToQuietText()
            : result.ToHumanBlock(ctx.Color, verbose: ctx.Verbose, reveal: ctx.Reveal));
    }

    private static int Fail(RunContext ctx, string command, KvxException e)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope(command, result: null, e));
        }
        else
        {
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {e.Message}");
        }

        return e.ExitCode;
    }

    private static byte[] ReadStdin()
    {
        // 进程内测试用 Console.SetIn 注入的是 Unicode 文本，没有原始字节。
        // 真实重定向的 stdin 必须读原始字节：控制台解码会把非法 UTF-8 换成 U+FFFD，退出码不再是 3。
        if (Console.IsInputRedirected && ReferenceEquals(Console.In, StdinCapture.Initial))
        {
            using var buffer = new MemoryStream();
            Console.OpenStandardInput().CopyTo(buffer);
            return buffer.ToArray();
        }

        return Encoding.UTF8.GetBytes(Console.In.ReadToEnd());
    }

    private static byte[] ReadFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw KvxException.InvalidPath("path is empty");
        }

        try
        {
            var attr = File.GetAttributes(path);
            if ((attr & FileAttributes.Directory) != 0)
            {
                throw KvxException.NotAFile(path);
            }

            return File.ReadAllBytes(path);
        }
        catch (KvxException)
        {
            throw;
        }
        catch (ArgumentException)
        {
            throw KvxException.InvalidPath($"invalid path: '{path}'");
        }
        catch (FileNotFoundException)
        {
            throw KvxException.NotFound(path);
        }
        catch (DirectoryNotFoundException)
        {
            throw KvxException.NotFound(path);
        }
        catch (UnauthorizedAccessException)
        {
            throw KvxException.PermissionDenied(path);
        }
        catch (IOException) when (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            // 非法路径字符随当前平台（Unix 上 '|' 可以是文件名）。语法错误不是权限不足。
            throw KvxException.InvalidPath($"invalid path: '{path}'");
        }
        catch (IOException)
        {
            throw KvxException.PermissionDenied(path);
        }
    }

    private static ReadOnlySpan<byte> StripBom(byte[] utf8)
    {
        if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
        {
            return utf8.AsSpan(3);
        }

        return utf8;
    }
}
