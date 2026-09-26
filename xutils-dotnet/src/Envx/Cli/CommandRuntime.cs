using System.CommandLine;
using System.CommandLine.Parsing;
using System.Text;

namespace Envx;

/// <summary>
/// 命令运行骨架：读指定目标环境块或 KEY=VALUE 文件、可选列出全部或拆分 PATH 类值、双轨输出与异常映射（conventions §3）。
/// 装配由 Cli/Commands/RootCommand 负责，执行编排收敛到本类。环境块、读文件与 Directory.Exists 是 I/O。
/// </summary>
internal static class CommandRuntime
{
    internal const string FileTarget = "file";

    /// <summary>执行一次查询或列出并写出人类轨或 envelope；返回进程退出码。</summary>
    internal static int Execute(
        ParseResult parseResult,
        GlobalOptions globals,
        Argument<string?> nameArgument)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            if (ctx.FilePath is not null && ctx.TargetSpecified)
            {
                throw EnvxException.Usage("--file cannot be combined with --target");
            }

            Dictionary<string, string>? fileMap = null;
            string targetToken;
            string? filePath = ctx.FilePath;
            EnvironmentVariableTarget bclTarget = EnvironmentVariableTarget.Process;
            if (filePath is not null)
            {
                if (string.IsNullOrWhiteSpace(filePath))
                {
                    throw EnvxException.InvalidPath("file path is empty");
                }

                fileMap = ReadFile(filePath);
                targetToken = FileTarget;
            }
            else
            {
                string? parsedTarget = EnvTarget.Parse(ctx.Target);
                if (parsedTarget is null)
                {
                    throw EnvxException.InvalidTarget($"unknown target '{ctx.Target}'");
                }

                EnvTarget.EnsureSupported(parsedTarget);
                bclTarget = EnvTarget.ToBcl(parsedTarget);
                targetToken = parsedTarget;
            }

            string? name = parseResult.GetValue(nameArgument);
            if (name is null)
            {
                if (ctx.Split)
                {
                    throw EnvxException.Usage("--split requires a variable name");
                }

                EnvListReport listed = fileMap is null
                    ? ReadAll(bclTarget, targetToken)
                    : ListFile(fileMap, filePath!);
                WriteList(ctx, listed);
                return ExitCodes.Ok;
            }

            if (name != "-" && name.StartsWith('-'))
            {
                throw EnvxException.Usage($"unknown option '{name}'");
            }

            string? invalid = EnvName.InvalidReason(name);
            if (invalid is not null)
            {
                throw EnvxException.InvalidName(invalid);
            }

            string? value = fileMap is null
                ? ReadVariable(name, bclTarget, targetToken)
                : fileMap.TryGetValue(name, out string? fileValue) ? fileValue : null;
            bool exists = value is not null;
            IReadOnlyList<EnvEntry>? entries = null;
            if (ctx.Split && exists)
            {
                entries = SplitEntries(value!);
            }

            var report = new EnvReport(name, exists, value, targetToken, fileMap is null ? null : filePath, ctx.Split, entries);
            WriteResult(ctx, report);
            return exists ? ExitCodes.Ok : ExitCodes.ResultNo;
        }
        catch (EnvxException e)
        {
            return Fail(ctx, e);
        }
    }

    /// <summary>读指定目标环境块。返回 null 表示未设置；空字符串表示已设置且值为空。</summary>
    private static string? ReadVariable(string name, EnvironmentVariableTarget target, string token)
    {
        try
        {
            return Environment.GetEnvironmentVariable(name, target);
        }
        catch (ArgumentException)
        {
            throw EnvxException.InvalidName("name is invalid");
        }
        catch (PlatformNotSupportedException)
        {
            throw EnvxException.UnsupportedTarget($"target '{token}' is not supported on this OS");
        }
    }

    /// <summary>枚举指定目标环境块全部变量，按名字 Ordinal 排序。环境块是 I/O。</summary>
    private static EnvListReport ReadAll(EnvironmentVariableTarget target, string token)
    {
        System.Collections.IDictionary vars;
        try
        {
            vars = Environment.GetEnvironmentVariables(target);
        }
        catch (PlatformNotSupportedException)
        {
            throw EnvxException.UnsupportedTarget($"target '{token}' is not supported on this OS");
        }

        var list = new List<EnvVariable>(vars.Count);
        foreach (System.Collections.DictionaryEntry entry in vars)
        {
            string key = (string)entry.Key!;
            string value = entry.Value as string ?? "";
            list.Add(new EnvVariable(key, value));
        }

        list.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return new EnvListReport(token, File: null, list);
    }

    /// <summary>
    /// 严格 UTF-8 解码器。非法或截断字节抛 <see cref="DecoderFallbackException"/>，不带 BOM 前缀。
    /// 读取走字节，避免 StreamReader 按 UTF-16/UTF-32 BOM 改判编码。
    /// </summary>
    private static readonly UTF8Encoding Utf8Strict =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Win32 <c>ERROR_INVALID_NAME</c>（123）的 HRESULT。
    /// Windows 对 <c>|</c> 等非法文件名抛 <see cref="IOException"/>，不是 <see cref="ArgumentException"/>。
    /// Unix 上该字符可以是合法文件名，不会返回这个码，因此不能按字符本身拒绝。
    /// </summary>
    private const int HResultInvalidName = unchecked((int)0x8007007B);

    /// <summary>打开并读取 KEY=VALUE 文本。读文件是 I/O；解析是纯函数。</summary>
    private static Dictionary<string, string> ReadFile(string path)
    {
        byte[] bytes;
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                throw EnvxException.NotFound($"file not found: {path}");
            }

            bytes = File.ReadAllBytes(path);
        }
        catch (EnvxException)
        {
            throw;
        }
        catch (ArgumentException)
        {
            throw EnvxException.InvalidPath($"invalid path: {path}");
        }
        catch (NotSupportedException)
        {
            throw EnvxException.InvalidPath($"invalid path: {path}");
        }
        catch (PathTooLongException)
        {
            throw EnvxException.InvalidPath($"invalid path: {path}");
        }
        catch (UnauthorizedAccessException)
        {
            throw EnvxException.PermissionDenied($"permission denied: {path}");
        }
        catch (FileNotFoundException)
        {
            throw EnvxException.NotFound($"file not found: {path}");
        }
        catch (DirectoryNotFoundException)
        {
            throw EnvxException.NotFound($"file not found: {path}");
        }
        catch (IOException ex) when (ex.HResult == HResultInvalidName)
        {
            throw EnvxException.InvalidPath($"invalid path: {path}");
        }
        catch (IOException)
        {
            // 能走到这里说明不是「不存在」，也不是非法文件名。
            // 拒绝访问或共享冲突都算读不了，不能再报 not_found，也不能改判成输入错误。
            // 诊断不附带异常原文，避免把路径以外的系统文本带出去。
            throw EnvxException.PermissionDenied($"permission denied: {path}");
        }

        return EnvFileParser.Parse(DecodeUtf8(bytes));
    }

    /// <summary>剥离 UTF-8 BOM 后严格解码。坏字节不替换，也不改判为 UTF-16/UTF-32。</summary>
    private static string DecodeUtf8(byte[] bytes)
    {
        ReadOnlySpan<byte> payload = bytes;
        if (payload.Length >= 3 && payload[0] == 0xEF && payload[1] == 0xBB && payload[2] == 0xBF)
        {
            payload = payload[3..];
        }

        try
        {
            return Utf8Strict.GetString(payload);
        }
        catch (DecoderFallbackException)
        {
            // 诊断不含文件正文，避免把坏字节或替换字符写出去。
            throw EnvxException.InvalidEncoding("invalid UTF-8 encoding");
        }
    }

    /// <summary>把文件解析表编成列出报告，按名字 Ordinal 排序。</summary>
    private static EnvListReport ListFile(Dictionary<string, string> map, string path)
    {
        var list = new List<EnvVariable>(map.Count);
        foreach (KeyValuePair<string, string> pair in map)
        {
            list.Add(new EnvVariable(pair.Key, pair.Value));
        }

        list.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return new EnvListReport(FileTarget, path, list);
    }

    /// <summary>
    /// 拆分已设置的值并探测每个目录是否存在。探测失败按 missing，不改退出码。
    /// </summary>
    private static IReadOnlyList<EnvEntry> SplitEntries(string value)
    {
        bool isWindows = OperatingSystem.IsWindows();
        IReadOnlyList<string> tokens = PathLikeSplit.Tokenize(value, isWindows);
        IReadOnlyList<int?> duplicates = PathLikeSplit.DuplicateOf(tokens, isWindows);
        var entries = new EnvEntry[tokens.Count];
        for (int i = 0; i < tokens.Count; i++)
        {
            entries[i] = new EnvEntry(i + 1, tokens[i], Missing: !DirectoryExists(tokens[i]), duplicates[i]);
        }

        return entries;
    }

    private static bool DirectoryExists(string path)
    {
        try
        {
            return Directory.Exists(path);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void WriteResult(RunContext ctx, EnvReport report)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope(report));
            return;
        }

        Console.Write(ctx.Quiet
            ? report.ToQuietText()
            : report.ToHumanBlock(ctx.Color, verbose: ctx.Verbose >= 1));
    }

    private static void WriteList(RunContext ctx, EnvListReport report)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.ListEnvelope(report));
            return;
        }

        Console.Write(ctx.Quiet ? report.ToQuietText() : report.ToHumanText());
    }

    private static int Fail(RunContext ctx, EnvxException e)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.FailEnvelope(e));
        }
        else
        {
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {e.Message}");
        }

        return e.ExitCode;
    }
}
