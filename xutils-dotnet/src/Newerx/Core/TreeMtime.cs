namespace Newerx;

/// <summary>递归比较观察到的一个普通文件或普通子目录。</summary>
internal readonly record struct ObservedNode(DateTime MtimeUtc, string FullPath, string RelativePath);

/// <summary>一侧的有效 mtime 与证据绝对路径。</summary>
internal readonly record struct EffectiveMtime(DateTime MtimeUtc, string EvidencePath);

/// <summary>
/// 目录树有效 mtime（设计文档 §2.1.2）。只读属性与目录项，不打开文件内容，不跟随重解析点。
/// 遍历使用堆上的显式栈，深度不受调用栈限制；只压入普通目录，故链接不能把遍历撑成环。
/// </summary>
internal static class TreeMtime
{
    /// <summary>测试与生产扫描共用的门闩。钩子只在持有此锁时设置。</summary>
    internal static readonly object ScanGate = new();

    /// <summary>测试钩子：准备读取一个已枚举条目的属性之前调用。生产为 null。</summary>
    internal static Action<string>? BeforeReadEntry;

    /// <summary>测试钩子：准备枚举一个普通目录之前调用。生产为 null。</summary>
    internal static Action<string>? BeforeEnumerate;

    /// <summary>
    /// 确认路径是非重解析点目录。文件 → invalid_path；重解析点 → not_a_file；缺失 → not_found。
    /// </summary>
    internal static void EnsureRecursiveRoot(string path)
    {
        FileAttributes attr = ReadAttributes(path);
        if (IsReparse(attr))
        {
            throw NewerxException.NotAFile(path);
        }

        if (!IsDirectory(attr))
        {
            throw NewerxException.RecursiveRequiresDirectory(path);
        }
    }

    /// <summary>扫描一棵目录树。调用方应先对两侧 <see cref="EnsureRecursiveRoot"/>，以便非法组合在遍历前失败。</summary>
    internal static EffectiveMtime ReadEffective(string path)
    {
        lock (ScanGate)
        {
            return ReadEffectiveCore(path);
        }
    }

    /// <summary>
    /// 在已观察到的节点中选择证据。根的 mtime 由参数单独给出，不放入 <paramref name="descendants"/>。
    /// 并列时根优先；否则相对路径（调用方已把分隔符归一为 <c>/</c>）按 Ordinal 取最小。输入顺序不影响结果。
    /// </summary>
    internal static EffectiveMtime SelectEvidence(
        DateTime rootMtime,
        string rootFullPath,
        IReadOnlyList<ObservedNode> descendants)
    {
        DateTime bestTime = rootMtime;
        string bestPath = rootFullPath;
        string? bestRelative = null;

        foreach (ObservedNode node in descendants)
        {
            int cmp = DateTime.Compare(node.MtimeUtc, bestTime);
            if (cmp > 0)
            {
                bestTime = node.MtimeUtc;
                bestPath = node.FullPath;
                bestRelative = node.RelativePath;
                continue;
            }

            if (cmp < 0 || bestRelative is null)
            {
                continue;
            }

            if (string.CompareOrdinal(node.RelativePath, bestRelative) < 0)
            {
                bestPath = node.FullPath;
                bestRelative = node.RelativePath;
            }
        }

        return new EffectiveMtime(bestTime, bestPath);
    }

    private readonly record struct DirFrame(string FullPath, string RelativePath);

    private static EffectiveMtime ReadEffectiveCore(string path)
    {
        EnsureRecursiveRoot(path);
        string rootFull = Path.GetFullPath(path);
        DateTime rootMtime = ReadMtimeUtc(path);
        var descendants = new List<ObservedNode>();
        var stack = new Stack<DirFrame>();
        stack.Push(new DirFrame(rootFull, ""));

        while (stack.Count > 0)
        {
            DirFrame frame = stack.Pop();
            BeforeEnumerate?.Invoke(frame.FullPath);
            foreach (string child in EnumerateChildren(frame.FullPath))
            {
                BeforeReadEntry?.Invoke(child);
                FileAttributes attr = ReadAttributes(child);
                if (IsReparse(attr))
                {
                    continue;
                }

                string name = Path.GetFileName(child);
                string relative = frame.RelativePath.Length == 0 ? name : frame.RelativePath + "/" + name;
                DateTime mtime = ReadMtimeUtc(child);
                string full = Path.GetFullPath(child);
                descendants.Add(new ObservedNode(mtime, full, relative));
                if (IsDirectory(attr))
                {
                    stack.Push(new DirFrame(full, relative));
                }
            }
        }

        return SelectEvidence(rootMtime, rootFull, descendants);
    }

    private static List<string> EnumerateChildren(string dir)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(dir).ToList();
        }
        catch (UnauthorizedAccessException)
        {
            throw NewerxException.PermissionDenied(dir);
        }
        catch (FileNotFoundException)
        {
            throw NewerxException.NotFound(dir);
        }
        catch (DirectoryNotFoundException)
        {
            throw NewerxException.NotFound(dir);
        }
        catch (IOException ex) when (IsNotFound(ex))
        {
            throw NewerxException.NotFound(dir);
        }
        catch (IOException)
        {
            throw NewerxException.PermissionDenied(dir);
        }
    }

    private static FileAttributes ReadAttributes(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (ArgumentException)
        {
            throw NewerxException.InvalidPath($"invalid path: '{path}'");
        }
        catch (NotSupportedException)
        {
            throw NewerxException.InvalidPath($"invalid path: '{path}'");
        }
        catch (FileNotFoundException)
        {
            throw NewerxException.NotFound(path);
        }
        catch (DirectoryNotFoundException)
        {
            throw NewerxException.NotFound(path);
        }
        catch (UnauthorizedAccessException)
        {
            throw NewerxException.PermissionDenied(path);
        }
        catch (IOException ex) when (IsNotFound(ex))
        {
            throw NewerxException.NotFound(path);
        }
        catch (IOException)
        {
            throw NewerxException.PermissionDenied(path);
        }
    }

    private static DateTime ReadMtimeUtc(string path)
    {
        try
        {
            return DateTime.SpecifyKind(File.GetLastWriteTimeUtc(path), DateTimeKind.Utc);
        }
        catch (UnauthorizedAccessException)
        {
            throw NewerxException.PermissionDenied(path);
        }
        catch (FileNotFoundException)
        {
            throw NewerxException.NotFound(path);
        }
        catch (DirectoryNotFoundException)
        {
            throw NewerxException.NotFound(path);
        }
        catch (IOException ex) when (IsNotFound(ex))
        {
            throw NewerxException.NotFound(path);
        }
        catch (IOException)
        {
            throw NewerxException.PermissionDenied(path);
        }
    }

    private static bool IsReparse(FileAttributes attr) => (attr & FileAttributes.ReparsePoint) != 0;

    private static bool IsDirectory(FileAttributes attr) => (attr & FileAttributes.Directory) != 0;

    private static bool IsNotFound(IOException ex)
    {
        const int ErrorFileNotFound = 2;
        const int ErrorPathNotFound = 3;
        int code = ex.HResult & 0xFFFF;
        return code is ErrorFileNotFound or ErrorPathNotFound;
    }
}
