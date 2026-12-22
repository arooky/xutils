using System.Text;

namespace Runx;

/// <summary>
/// <c>run.json</c> 的落盘与只读装载（I/O）。写出用同目录临时文件再原子 rename。
/// 装载不启动进程，只核对已有文件并按需有界读取尾段。
/// </summary>
internal static class RunRecordStore
{
    internal static void Write(string directory, RunReport report, RunxException? error)
    {
        using var outputDirectory = OutputDirectory.Open(directory);
        Write(outputDirectory, report, error);
    }

    internal static void Write(OutputDirectory directory, RunReport report, RunxException? error)
    {
        RunReport stored = report with
        {
            Env = null,
            TailBytes = null,
            StdoutTail = null,
            StderrTail = null,
        };
        // 只限制实际落盘的字节，包含 JSON 转义、重复出现的命令参数和末尾 LF。
        byte[] bytes = Encoding.UTF8.GetBytes(JsonOut.Record(stored, error) + "\n");
        if (bytes.Length > RunRecord.MaxBytes)
        {
            throw RunxException.RecordTooLarge();
        }

        string finalPath = Path.Combine(directory.FullName, RunRecord.FileName);
        string tempName = directory.TemporaryName();
        try
        {
            using (var stream = directory.CreateTemporary(tempName))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            directory.Replace(tempName, RunRecord.FileName);
        }
        catch (RunxException)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            if (Directory.Exists(finalPath)) throw RunxException.InvalidOut(directory.FullName);
            throw RunxException.PermissionDenied(finalPath);
        }
        catch (IOException)
        {
            throw RunxException.InvalidOut(directory.FullName);
        }
        catch (ArgumentOutOfRangeException e) when (e.ParamName == "value")
        {
            // Unix 文件限额也可能在缓冲刷盘或 Dispose 时以 value 越界上报。
            throw RunxException.InvalidOut(directory.FullName);
        }
        finally
        {
            directory.DeleteTemporary(tempName);
        }
    }

    /// <summary>读取记录目录并还原报告。可选尾段从已存文件有界 seek，不把整文件读入内存。</summary>
    internal static RunReport Load(string dir, int? tailBytes)
    {
        // v1 无摘要且不读尾段时保留只查长度的权限契约。
        if (tailBytes is null)
        {
            string full = ResolvePath(dir);
            string path = Path.Combine(full, RunRecord.FileName);
            EnsurePublished(full);
            RunReport legacy = ReadRecord(path);
            if (legacy.Digests is null)
            {
                try
                {
                    CheckSize(new FileInfo(Path.Combine(full, "stdout")).Length, legacy.StdoutBytes);
                    CheckSize(new FileInfo(Path.Combine(full, "stderr")).Length, legacy.StderrBytes);
                }
                catch (IOException e) when (e is FileNotFoundException or DirectoryNotFoundException)
                {
                    throw RunxException.InvalidRecord("缺少捕获文件");
                }
                EnsurePublished(full);
                CheckLegacy(path, strict: false);
                return legacy;
            }
        }
        return WithCaptures(dir, strict: false, (_, report, stdout, stderr) =>
            tailBytes is int limit ? report with
            {
                TailBytes = limit,
                StdoutTail = TailSegment.From(TailCapture.Read(stdout, limit), report.StdoutBytes, limit),
                StderrTail = TailSegment.From(TailCapture.Read(stderr, limit), report.StderrBytes, limit),
            } : report);
    }

    private static void CheckLegacy(string path, bool strict)
    {
        // 读到旧记录后新写者可能已完成整轮发布，新写者只写 v2。
        if (ReadRecord(path, strict).RecordVersion != 1)
            throw RunxException.InvalidRecord("记录已被替换");
    }

    private static void EnsurePublished(string full)
    {
        try { File.GetAttributes(Path.Combine(full, OutputDirectory.Incomplete)); }
        catch (IOException e) when (e is FileNotFoundException or DirectoryNotFoundException) { return; }
        throw RunxException.InvalidRecord("记录尚未发布，可能仍在写入或上次写入中断");
    }

    internal static T WithCaptures<T>(string dir, bool strict, Func<string, RunReport, Stream, Stream, T> read)
        => WithOpenCaptures(dir, strict, (full, report, stdout, stderr) =>
        {
            Verify(report, stdout, stderr);
            return read(full, report, stdout, stderr);
        });

    private static void Verify(RunReport report, Stream stdout, Stream stderr)
    {
        if (report.Digests is { } expected &&
            (CaptureDigests.Compute(stdout) != expected.Stdout || CaptureDigests.Compute(stderr) != expected.Stderr))
            throw RunxException.InvalidRecord("捕获文件内容与记录不符");
    }

    internal static Comparison Compare(string before, string after, bool textDiff, bool byteDiff, ComparisonInputs? reports)
        => WithOpenCaptures(before, true, (_, left, leftOut, leftErr) =>
        {
            bool verified = false;
            try
            {
                return WithOpenCaptures(after, true, (_, right, rightOut, rightErr) =>
                {
                    var stdout = RecordComparison.CompareStream(leftOut, rightOut, textDiff,
                        left.Digests?.Stdout, right.Digests?.Stdout, byteDiff);
                    var stderr = RecordComparison.CompareStream(leftErr, rightErr, textDiff,
                        left.Digests?.Stderr, right.Digests?.Stderr, byteDiff);
                    verified = true;
                    return RecordComparison.Result(left, right, stdout, stderr, reports);
                });
            }
            catch (Exception e) when (!verified && e is IOException or RunxException { Code: not "invalid_record" })
            {
                // 后一目录缺失或读取失败时，保留前一份记录损坏优先的错误分类。
                Verify(left, leftOut, leftErr);
                throw;
            }
        });

    // 只固定句柄并复核版本与长度。两个调用方都必须在交付结果前核验完整内容。
    private static T WithOpenCaptures<T>(string dir, bool strict, Func<string, RunReport, Stream, Stream, T> read)
    {
        string full = ResolvePath(dir);
        try
        {
            EnsurePublished(full);
            string path = Path.Combine(full, RunRecord.FileName);
            RunReport report = ReadRecord(path, strict);
            using var stdout = OpenCapture(full, "stdout", strict);
            using var stderr = OpenCapture(full, "stderr", strict);
            void Validate()
            {
                CheckSize(stdout.Length, report.StdoutBytes);
                CheckSize(stderr.Length, report.StderrBytes);
            }
            Validate();
            EnsurePublished(full);
            if (report.Digests is null) CheckLegacy(path, strict);
            T result = read(full, report, stdout, stderr);
            Validate();
            return result;
        }
        catch (EndOfStreamException)
        {
            throw RunxException.InvalidRecord("记录读取期间被截断");
        }
        catch (UnauthorizedAccessException)
        {
            throw RunxException.PermissionDenied(full);
        }
    }

    private static string ResolvePath(string dir)
    {
        try
        {
            string full = Path.GetFullPath(dir);
            if (File.Exists(full)) throw RunxException.InvalidRecord("记录路径不是目录");
            return full;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw RunxException.InvalidRecord("记录目录路径无效");
        }
    }

    private static void CheckSize(long actual, long expected)
    {
        if (actual != expected) throw RunxException.InvalidRecord("捕获文件长度与记录不符");
    }

    private static RunReport ReadRecord(string path, bool strict = false)
    {
        try
        {
            if (Directory.Exists(path)) throw RunxException.InvalidRecord("run.json 必须为文件");
            using var stream = RecordInput.Open(path, strict);
            long length = stream.Length;
            if (length > RunRecord.MaxBytes) throw RunxException.InvalidRecord("run.json 超过记录大小限制");
            byte[] bytes = new byte[(int)length];
            stream.ReadExactly(bytes);
            if (stream.Length != length) throw RunxException.InvalidRecord("run.json 长度发生变化");
            return RunRecord.Parse(DecodeRecord(bytes));
        }
        catch (DecoderFallbackException)
        {
            throw RunxException.InvalidRecord("run.json 字符编码无效");
        }
        catch (IOException e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw RunxException.RecordNotFound(path);
        }
    }

    private static string DecodeRecord(ReadOnlySpan<byte> bytes)
    {
        // 保留 StreamReader 原先识别的 BOM，但不能让自动检测换回使用替换字符的解码器。
        // 小端 UTF-32 与小端 UTF-16 的前两个字节相同，先检查较长的 BOM。
        Encoding encoding = bytes switch
        {
            [0xff, 0xfe, 0, 0, ..] => new UTF32Encoding(false, true, true),
            [0, 0, 0xfe, 0xff, ..] => new UTF32Encoding(true, true, true),
            [0xff, 0xfe, ..] => new UnicodeEncoding(false, true, true),
            [0xfe, 0xff, ..] => new UnicodeEncoding(true, true, true),
            [0xef, 0xbb, 0xbf, ..] => new UTF8Encoding(true, true),
            _ => new UTF8Encoding(false, true),
        };
        return encoding.GetString(bytes[encoding.Preamble.Length..]);
    }

    private static FileStream OpenCapture(string full, string name, bool strict)
    {
        string path = Path.Combine(full, name);
        try
        {
            if (Directory.Exists(path)) throw RunxException.InvalidRecord("捕获路径必须为文件");
            return RecordInput.Open(path, strict);
        }
        catch (IOException e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw RunxException.InvalidRecord("缺少捕获文件");
        }
    }
}
