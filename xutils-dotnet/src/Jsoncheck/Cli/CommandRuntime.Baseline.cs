using System.Text.Encodings.Web;
using System.Text.Json;

namespace Jsoncheck;

internal static partial class CommandRuntime
{
    private static int CompareBatch(RunContext ctx, BaselineCommand request)
    {
        int exit = ExitCodes.Ok;
        try
        {
            using var baseline = StructureDiff.Parse(WithInput(request.Baseline, stream => ReadDocument(stream, "基准文件")), "基准文件");
            StructureDiff.ValidateBaseline(baseline.RootElement, request.Tokens);
            foreach (string file in request.Files)
            {
                try
                {
                    WithInput(file, input =>
                    {
                        if (request.Jsonl)
                        {
                            foreach (var frame in JsonlFramer.Read(input))
                            {
                                if (frame.Oversized.HasValue) Emit(file, frame.RecordLine, null, JsoncheckException.InputTooLarge());
                                else Compare(frame.Content, frame.RecordLine);
                            }
                        }
                        else Compare(ReadDocument(input, "待查输入"), null);
                        return 0;
                    });
                }
                catch (JsoncheckException error) { Emit(file, null, null, error); }
                catch (IOException) when (file == "-") { Emit(file, null, null, JsoncheckException.PermissionDenied(file)); }

                void Compare(ReadOnlyMemory<byte> input, long? line)
                {
                    try
                    {
                        using var candidate = StructureDiff.Parse(input, "待查输入", request.Jsonl);
                        var result = StructureDiff.Compare(baseline.RootElement, candidate.RootElement, request.Pointer, request.Tokens);
                        Emit(file, line, result, null);
                    }
                    catch (JsoncheckException error) { Emit(file, line, null, error); }
                }
            }
        }
        catch (JsoncheckException error) { Emit(request.Baseline, null, null, error); }
        return exit;

        void Emit(string file, long? line, DiffResult? result, JsoncheckException? error)
        {
            exit = Math.Max(exit, error?.ExitCode ?? (result!.Equal ? ExitCodes.Ok : ExitCodes.ResultNo));
            if (ctx.Json) WriteStdoutLine(JsonOut.Baseline(file, line, result, error));
            else if (ctx.Quiet) WriteStdout(result?.Format(true) ?? "error\n");
            else
            {
                string source = JsonEncodedText.Encode(file, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString();
                string position = line is null ? "" : $" 第 {line} 行";
                WriteStdout($"\"{source}\"{position}  " + (result?.Format(false) ?? $"无法比较（{error!.Code}）\n"));
            }
        }
    }
}
