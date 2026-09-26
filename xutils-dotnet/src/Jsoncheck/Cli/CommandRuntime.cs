using System.CommandLine;
using System.CommandLine.Parsing;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Jsoncheck;

/// <summary>
/// 命令运行骨架：读取输入、调用纯函数核心、双轨输出与异常映射（conventions §3）。
/// 装配由 Cli/Commands/RootCommand 负责，执行编排收敛到本类。
/// </summary>
/// <summary>在任何测试替换 <see cref="Console.In"/> 之前记住进程最初的标准输入。</summary>
internal static class StdinCapture
{
    internal static TextReader Initial { get; private set; } = TextReader.Null;

    [ModuleInitializer]
    internal static void Capture() => Initial = Console.In;
}

internal static class CommandRuntime
{
    /// <summary>执行一次或多次校验并写出人类轨或 envelope/JSONL；返回进程退出码。</summary>
    internal static int Execute(ParseResult parseResult, GlobalOptions globals, Argument<string[]> fileArgument)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            string[] files = parseResult.GetValue(fileArgument) ?? [];
            if (files.Length == 0)
            {
                files = ["-"];
            }

            if (ContainsStdinMix(files))
            {
                throw JsoncheckException.Usage("stdin '-' cannot be mixed with other paths");
            }

            foreach (string file in files)
            {
                if (file != "-" && file.StartsWith('-'))
                {
                    throw JsoncheckException.Usage($"unknown option '{file}'");
                }
            }

            bool multi = files.Length >= 2;
            if (multi && ctx.Pretty)
            {
                throw JsoncheckException.Usage("--pretty is only valid with a single document");
            }

            if (multi && ctx.Get is not null)
            {
                throw JsoncheckException.Usage("--get is only valid with a single document");
            }

            if (ctx.Pretty && ctx.Get is not null)
            {
                throw JsoncheckException.Usage("--pretty cannot be combined with --get");
            }

            int exit = ExitCodes.Ok;
            foreach (string file in files)
            {
                int fileExit = CheckOne(ctx, file, multi);
                if (fileExit > exit)
                {
                    exit = fileExit;
                }
            }
            return exit;
        }
        catch (JsoncheckException e)
        {
            return Fail(ctx, e);
        }
    }

    private static bool ContainsStdinMix(string[] files)
        => files.Length >= 2 && Array.Exists(files, f => f == "-");

    private static int CheckOne(RunContext ctx, string file, bool multi)
    {
        // 显式空路径不是 stdin。省略参数时调用方已经换成 "-"；单独 "-" 才读标准输入。
        if (string.IsNullOrWhiteSpace(file))
        {
            JsoncheckException empty = JsoncheckException.InvalidPath("path is empty");
            if (!multi)
            {
                throw empty;
            }

            WriteIoError(ctx, file, empty);
            return empty.ExitCode;
        }

        string source = file;
        try
        {
            byte[] utf8 = source == "-" ? ReadStdin() : ReadFile(source);
            CheckResult result = JsonChecker.Check(utf8, source, ctx.Pretty, ctx.DuplicateKeys, ctx.Get);
            WriteResult(ctx, result, utf8, multi);
            return result.Valid ? ExitCodes.Ok : ExitCodes.ResultNo;
        }
        catch (JsoncheckException e)
        {
            if (!multi)
            {
                throw;
            }

            WriteIoError(ctx, source, e);
            return e.ExitCode;
        }
    }

    private static void WriteResult(RunContext ctx, CheckResult result, byte[] utf8, bool multi)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope(result));
        }
        else if (result.Valid && result.Get is JsonElement node)
        {
            Console.Write(JsonChecker.FormatCompact(node));
        }
        else if (ctx.Quiet)
        {
            Console.Write(result.ToQuietLine() + "\n");
        }
        else if (multi)
        {
            Console.Write(result.ToHumanLine(ctx.Color));
        }
        else if (ctx.Pretty && result.Valid && result.Pretty is not null)
        {
            Console.Write(result.Pretty);
        }
        else
        {
            Console.Write(result.ToHumanBlock(ctx.Color));
        }

        if (!result.Valid && ctx.Verbose >= 1 && !ctx.Quiet && result.Line is int line && result.Column is int column)
        {
            string excerpt = JsonChecker.ErrorLine(utf8, line);
            string hint = result.Duplicates is { Length: > 0 } ? "duplicate object key" : "invalid JSON";
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {hint}");
            Console.Error.WriteLine($"  {excerpt}");
            int caret = Math.Max(1, column);
            Console.Error.WriteLine($"  {new string(' ', caret - 1)}^");
        }
    }

    private static void WriteIoError(RunContext ctx, string source, JsoncheckException error)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.FailEnvelope(error));
            return;
        }

        if (ctx.Quiet)
        {
            Console.Write("error\n");
            return;
        }

        Console.Write(CheckResult.ToIoErrorLine(source, error.Code, ctx.Color));
    }

    private static int Fail(RunContext ctx, JsoncheckException e)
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

    private static readonly UTF8Encoding Utf8Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static byte[] ReadStdin()
    {
        // 进程内测试会替换 Console.In。那种注入没有原始字节，按 Unicode 文本再编码成 UTF-8。
        // 真实标准输入若仍用控制台编码 ReadToEnd，非法字节会被换成 U+FFFD，退出码不再是 3。
        if (!ReferenceEquals(Console.In, StdinCapture.Initial))
        {
            return Encoding.UTF8.GetBytes(Console.In.ReadToEnd());
        }

        Encoding previous = Console.InputEncoding;
        Console.InputEncoding = Utf8Strict;
        try
        {
            string text = Console.In.ReadToEnd();
            return Encoding.UTF8.GetBytes(text);
        }
        catch (DecoderFallbackException)
        {
            throw JsoncheckException.InvalidEncoding("-");
        }
        finally
        {
            Console.InputEncoding = previous;
        }
    }

    private static byte[] ReadFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw JsoncheckException.InvalidPath("path is empty");
        }

        if (IsIllegalPath(path))
        {
            throw JsoncheckException.InvalidPath($"invalid path: '{path}'");
        }

        try
        {
            var attr = File.GetAttributes(path);
            if ((attr & FileAttributes.Directory) != 0)
            {
                throw JsoncheckException.NotAFile(path);
            }
            return File.ReadAllBytes(path);
        }
        catch (JsoncheckException)
        {
            throw;
        }
        catch (ArgumentException)
        {
            throw JsoncheckException.InvalidPath($"invalid path: '{path}'");
        }
        catch (FileNotFoundException)
        {
            throw JsoncheckException.NotFound(path);
        }
        catch (DirectoryNotFoundException)
        {
            throw JsoncheckException.NotFound(path);
        }
        catch (UnauthorizedAccessException)
        {
            throw JsoncheckException.PermissionDenied(path);
        }
        catch (PathTooLongException)
        {
            throw JsoncheckException.InvalidPath($"invalid path: '{path}'");
        }
        catch (IOException ex) when (IsPathSyntaxIo(ex))
        {
            throw JsoncheckException.InvalidPath($"invalid path: '{path}'");
        }
        catch (IOException)
        {
            throw JsoncheckException.PermissionDenied(path);
        }
    }

    /// <summary>
    /// 当前平台拒绝的路径语法。Windows 含非法字符、保留设备名及其冒号别名；Unix 上 <c>|</c>、<c>NUL</c>、<c>NUL:</c> 可以是普通文件名。
    /// </summary>
    private static bool IsIllegalPath(string path)
    {
        if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return true;
        }

        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        string name;
        try
        {
            name = Path.GetFileName(path);
        }
        catch (ArgumentException)
        {
            return true;
        }

        // GetFileName(@"\\.\NUL") 为空；末段仍是设备名。盘符路径的文件名不含冒号。
        if (name.Length == 0)
        {
            name = LastPathSegment(path);
        }

        return IsReservedDeviceName(name);
    }

    private static string LastPathSegment(string path)
    {
        string trimmed = path.TrimEnd('\\', '/');
        int slash = trimmed.LastIndexOfAny(['\\', '/']);
        return slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
    }

    /// <summary>
    /// 保留设备名，含大小写、扩展名和冒号别名（<c>NUL:</c>、<c>COM1:</c>）。
    /// 单个字母加冒号是盘符（<c>C:</c>），不是设备别名。
    /// </summary>
    private static bool IsReservedDeviceName(string name)
    {
        if (name.Length == 0)
        {
            return false;
        }

        int colon = name.IndexOf(':');
        if (colon == 1 && char.IsAsciiLetter(name[0]))
        {
            return false;
        }

        string beforeColon = colon >= 0 ? name[..colon] : name;
        int dot = beforeColon.IndexOf('.');
        string stem = (dot >= 0 ? beforeColon[..dot] : beforeColon).TrimEnd(' ', '.');
        return stem.Equals("CON", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)
            || IsNumberedDevice(stem, "COM")
            || IsNumberedDevice(stem, "LPT");
    }

    private static bool IsNumberedDevice(string stem, string prefix)
        => stem.Length == prefix.Length + 1
            && stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && stem[^1] is >= '1' and <= '9';

    /// <summary>
    /// Win32 路径语法错误。共享冲突等其它 <see cref="IOException"/> 仍是权限/读取失败，不改判为 3。
    /// </summary>
    private static bool IsPathSyntaxIo(IOException ex)
    {
        int win32 = ex.HResult & 0xFFFF;
        // ERROR_INVALID_NAME, ERROR_BAD_PATHNAME, ERROR_FILENAME_EXCED_RANGE
        return win32 is 123 or 161 or 206;
    }
}
