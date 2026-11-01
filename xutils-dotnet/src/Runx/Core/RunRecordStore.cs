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
        RunReport stored = report with
        {
            Env = null,
            TailBytes = null,
            StdoutTail = null,
            StderrTail = null,
        };
        string json = JsonOut.Record(stored, error);
        string finalPath = Path.Combine(directory, RunRecord.FileName);
        string tempPath = Path.Combine(directory, RunRecord.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            using (var stream = new FileStream(
                tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                byte[] bytes = utf8.GetBytes(json + "\n");
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            // 目标若是目录，路径本身无效，不是权限问题。临时文件在 finally 删除。
            if (Directory.Exists(finalPath))
            {
                throw RunxException.InvalidOut(directory);
            }

            File.Move(tempPath, finalPath, overwrite: true);
        }
        catch (RunxException)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            throw RunxException.PermissionDenied(finalPath);
        }
        catch (IOException)
        {
            throw RunxException.InvalidOut(directory);
        }
        finally
        {
            TryDelete(tempPath);
        }
    }

    /// <summary>读取记录目录并还原报告。可选尾段从已存文件有界 seek，不把整文件读入内存。</summary>
    internal static RunReport Load(string dir, int? tailBytes)
    {
        string full = ResolveDirectory(dir);
        string recordPath = Path.Combine(full, RunRecord.FileName);
        if (!File.Exists(recordPath))
        {
            throw Directory.Exists(recordPath)
                ? RunxException.InvalidRecord("run.json 不是合法的 runx 记录")
                : RunxException.RecordNotFound(recordPath);
        }

        RunReport report = RunRecord.Parse(ReadText(recordPath));
        EnsureSize(Path.Combine(full, "stdout"), report.StdoutBytes, "stdout");
        EnsureSize(Path.Combine(full, "stderr"), report.StderrBytes, "stderr");
        if (tailBytes is not int limit)
        {
            return report;
        }

        return report with
        {
            TailBytes = limit,
            StdoutTail = ReadTail(Path.Combine(full, "stdout"), report.StdoutBytes, limit),
            StderrTail = ReadTail(Path.Combine(full, "stderr"), report.StderrBytes, limit),
        };
    }

    private static string ResolveDirectory(string dir)
    {
        string full;
        try
        {
            full = Path.GetFullPath(dir);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw RunxException.InvalidRecord("invalid record path");
        }

        if (Directory.Exists(full))
        {
            return full;
        }

        throw File.Exists(full)
            ? RunxException.InvalidRecord("record path is not a directory")
            : RunxException.RecordNotFound(dir);
    }

    private static string ReadText(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Length > RunRecord.MaxBytes)
            {
                throw RunxException.InvalidRecord("run.json 不是合法的 runx 记录");
            }

            return File.ReadAllText(path, Encoding.UTF8);
        }
        catch (RunxException)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            throw RunxException.PermissionDenied(path);
        }
        catch (IOException)
        {
            throw RunxException.PermissionDenied(path);
        }
    }

    private static void EnsureSize(string path, long expected, string name)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != expected)
            {
                throw RunxException.InvalidRecord($"record {name} is missing or its size does not match run.json");
            }
        }
        catch (RunxException)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            throw RunxException.PermissionDenied(path);
        }
        catch (IOException)
        {
            throw RunxException.PermissionDenied(path);
        }
    }

    private static TailSegment ReadTail(string path, long totalBytes, int limit)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            byte[] tail = TailCapture.Read(stream, limit);
            return TailSegment.From(tail, totalBytes, limit);
        }
        catch (FileNotFoundException)
        {
            throw RunxException.InvalidRecord("record stdout/stderr size does not match run.json");
        }
        catch (UnauthorizedAccessException)
        {
            throw RunxException.PermissionDenied(path);
        }
        catch (IOException)
        {
            throw RunxException.PermissionDenied(path);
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
