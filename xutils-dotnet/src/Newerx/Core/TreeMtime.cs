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
        using MetadataNode node = MetadataNode.Open(path);
        if (node.IsLink) throw NewerxException.NotAFile(path);
        if (!node.IsDirectory) throw NewerxException.RecursiveRequiresDirectory(path);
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

    private sealed class DirFrame(MetadataNode node, string relative) : IDisposable
    {
        internal MetadataNode Node { get; } = node;
        internal string Relative { get; } = relative;
        internal List<string> Names { get; } = node.Names();
        internal int Index { get; set; }
        public void Dispose() => Node.Dispose();
    }

    private static EffectiveMtime ReadEffectiveCore(string path)
    {
        string rootFull = Path.GetFullPath(path);
        BeforeEnumerate?.Invoke(rootFull);
        using MetadataNode root = MetadataNode.Open(rootFull, enumerate: true);
        if (root.IsLink) throw NewerxException.NotAFile(path);
        if (!root.IsDirectory) throw NewerxException.RecursiveRequiresDirectory(path);
        var descendants = new List<ObservedNode>();
        var stack = new Stack<DirFrame>();
        stack.Push(new DirFrame(root, ""));
        try
        {
            while (stack.Count > 0)
            {
                DirFrame frame = stack.Peek();
                if (frame.Index == frame.Names.Count) { stack.Pop().Dispose(); continue; }
                string name = frame.Names[frame.Index++];
                string full = Path.Combine(frame.Node.FullPath, name);
                BeforeReadEntry?.Invoke(full);
                using MetadataNode child = MetadataNode.Open(full, parent: frame.Node, name: name);
                if (child.IsLink) continue;
                string relative = frame.Relative.Length == 0 ? name : frame.Relative + "/" + name;
                descendants.Add(new ObservedNode(child.MtimeUtc, full, relative));
                if (!child.IsDirectory) continue;
                BeforeEnumerate?.Invoke(full);
                MetadataNode directory = MetadataNode.Open(full, enumerate: true, parent: frame.Node, name: name);
                if (directory.IsLink) { directory.Dispose(); continue; }
                if (!directory.IsDirectory) { directory.Dispose(); throw NewerxException.RecursiveRequiresDirectory(full); }
                try { stack.Push(new DirFrame(directory, relative)); }
                catch { directory.Dispose(); throw; }
            }
        }
        finally { while (stack.Count > 0) stack.Pop().Dispose(); }
        return SelectEvidence(root.MtimeUtc, rootFull, descendants);
    }
}
