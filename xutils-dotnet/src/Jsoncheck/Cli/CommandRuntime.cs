using System.CommandLine;
using System.CommandLine.Parsing;
using System.Text;
using System.Text.Json;

namespace Jsoncheck;

/// <summary>
/// 命令运行骨架：读取输入、调用纯函数核心、双轨输出与异常映射（conventions §3）。
/// 装配由 Cli/Commands/RootCommand 负责，执行编排收敛到本类。
/// </summary>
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
        string source = string.IsNullOrEmpty(file) ? "-" : file;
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

    private static byte[] ReadStdin()
    {
        // 进程内测试经 Console.SetIn 注入；真实管道走 Console.In 的 UTF-8 文本流。
        string text = Console.In.ReadToEnd();
        return Encoding.UTF8.GetBytes(text);
    }

    private static byte[] ReadFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw JsoncheckException.InvalidPath("path is empty");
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
        catch (IOException)
        {
            throw JsoncheckException.PermissionDenied(path);
        }
    }
}
