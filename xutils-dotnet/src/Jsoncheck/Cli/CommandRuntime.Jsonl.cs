using System.Text;
using System.Text.Json;

namespace Jsoncheck;

/// <summary>stdout 写失败。调用方停止，不再写 envelope。</summary>
internal sealed class StdoutWriteException : Exception;

internal static partial class CommandRuntime
{
    /// <summary>供测试注入会中断的流，确认未读完的字节不会被当成一条 JSON。</summary>
    internal static int ConsumeJsonlForTests(RunContext ctx, Stream stream, string source, bool multi)
        => ReadJsonl(ctx, stream, source, multi);

    private static int ExecuteJsonl(RunContext ctx, string[] files)
    {
        int exit = ExitCodes.Ok;
        bool multi = files.Length >= 2;
        foreach (string file in files)
        {
            try
            {
                int fileExit = CheckJsonl(ctx, file, multi);
                if (fileExit > exit)
                {
                    exit = fileExit;
                }
            }
            catch (JsoncheckException e)
            {
                if (!multi)
                {
                    throw;
                }

                WriteIoError(ctx, file, e);
                if (e.ExitCode > exit)
                {
                    exit = e.ExitCode;
                }
            }
        }

        return exit;
    }

    private static int CheckJsonl(RunContext ctx, string file, bool multi)
    {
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

        if (file == "-")
        {
            Stream stdin = OpenJsonlStdin(out bool ownsStdin);
            try
            {
                return ReadJsonl(ctx, stdin, file, multi);
            }
            finally
            {
                if (ownsStdin)
                {
                    stdin.Dispose();
                }
            }
        }

        using FileStream stream = OpenJsonlFile(file);
        return ReadJsonl(ctx, stream, file, multi);
    }

    private static int ReadJsonl(RunContext ctx, Stream stream, string source, bool multi)
    {
        int exit = ExitCodes.Ok;
        bool emitted = false;
        using IEnumerator<JsonlFrame> frames = JsonlFramer.Read(stream).GetEnumerator();
        while (true)
        {
            bool moved;
            try
            {
                moved = frames.MoveNext();
            }
            catch (EncoderFallbackException)
            {
                throw JsoncheckException.InvalidEncoding(source);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 未读完的缓冲留在分帧器里，不会作为记录交出。
                JsoncheckException error = ex is IOException io && IsPathSyntaxIo(io)
                    ? JsoncheckException.InvalidPath($"invalid path: '{source}'")
                    : JsoncheckException.PermissionDenied(source);
                if (!emitted && !multi)
                {
                    throw error;
                }

                WriteIoError(ctx, source, error);
                return error.ExitCode > exit ? error.ExitCode : exit;
            }

            if (!moved)
            {
                return exit;
            }

            JsonlFrame frame = frames.Current;
            CheckResult result = CheckRecord(ctx, source, frame);
            WriteJsonlResult(ctx, result, frame.Content);
            emitted = true;
            int recordExit = result.Valid
                ? ExitCodes.Ok
                : result.ErrorCode == "invalid_encoding"
                    ? ExitCodes.InvalidInput
                    : ExitCodes.ResultNo;
            if (recordExit > exit)
            {
                exit = recordExit;
            }
        }
    }

    private static CheckResult CheckRecord(RunContext ctx, string source, JsonlFrame frame)
    {
        try
        {
            CheckResult result = JsonChecker.Check(
                frame.Content,
                source,
                pretty: false,
                duplicateKeys: ctx.DuplicateKeys,
                jsonPointer: ctx.Get,
                expectedType: ctx.ExpectType,
                sortKeys: false,
                allowLeadingBom: false,
                assertions: ctx.Assertions);
            return result with { RecordLine = frame.RecordLine };
        }
        catch (JsoncheckException ex) when (ex.Code == "invalid_encoding")
        {
            return CheckResult.InvalidEncoding(source, frame.Content.Length, frame.RecordLine);
        }
    }

    private static void WriteJsonlResult(RunContext ctx, CheckResult result, byte[] record)
    {
        if (ctx.Json)
        {
            WriteStdoutLine(JsonOut.Envelope(result));
        }
        else if (result.Valid && result.Get is JsonElement node)
        {
            WriteStdout(JsonChecker.FormatCompact(node));
        }
        else if (ctx.Quiet)
        {
            WriteStdout(result.ToQuietLine() + "\n");
        }
        else
        {
            WriteStdout(result.ToJsonlLine(ctx.Color));
        }

        if (!result.Valid && ctx.Verbose >= 1 && !ctx.Quiet && result.Line is long line && result.Column is long column)
        {
            WriteExcerpt(ctx, record, line, checked((int)column), result.Duplicates is { Length: > 0 });
        }
    }

    /// <summary>
    /// 真实标准输入走原始字节。测试替换的 StreamReader 若能寻址，也读它的底层流，避免 UTF-8 替换把坏字节藏掉。
    /// </summary>
    private static Stream OpenJsonlStdin(out bool owns)
    {
        if (ReferenceEquals(Console.In, StdinCapture.Initial))
        {
            owns = false;
            return Console.OpenStandardInput();
        }

        if (Console.In is StreamReader reader && reader.BaseStream.CanSeek)
        {
            reader.BaseStream.Position = 0;
            owns = false;
            return reader.BaseStream;
        }

        owns = true;
        return new Utf8TextReaderStream(Console.In);
    }
}
