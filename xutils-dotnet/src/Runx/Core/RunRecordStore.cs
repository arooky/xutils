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
        if (tailBytes is not int limit)
        {
            string full = ResolvePath(dir);
            RunReport report = ReadRecord(Path.Combine(full, RunRecord.FileName));
            CheckSize(CaptureLength(full, "stdout"), report.StdoutBytes);
            CheckSize(CaptureLength(full, "stderr"), report.StderrBytes);
            return report;
        }
        return WithCaptures(dir, strict: false, (_, report, stdout, stderr) => report with
            {
                TailBytes = limit,
                StdoutTail = TailSegment.From(TailCapture.Read(stdout, limit), report.StdoutBytes, limit),
                StderrTail = TailSegment.From(TailCapture.Read(stderr, limit), report.StderrBytes, limit),
            });
    }

    internal static T WithCaptures<T>(string dir, bool strict, Func<string, RunReport, Stream, Stream, T> read)
    {
        string full = ResolvePath(dir);
        try
        {
            RunReport report = ReadRecord(Path.Combine(full, RunRecord.FileName), strict);
            using var stdout = OpenCapture(full, "stdout", strict);
            using var stderr = OpenCapture(full, "stderr", strict);
            void Validate()
            {
                CheckSize(stdout.Length, report.StdoutBytes);
                CheckSize(stderr.Length, report.StderrBytes);
            }
            Validate();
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

    private static long CaptureLength(string full, string name)
    {
        try { return new FileInfo(Path.Combine(full, name)).Length; }
        catch (IOException e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw RunxException.InvalidRecord("缺少捕获文件");
        }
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
            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true);
            return RunRecord.Parse(reader.ReadToEnd());
        }
        catch (IOException e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw RunxException.RecordNotFound(path);
        }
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

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
