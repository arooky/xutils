namespace Newerx;

/// <summary>根的相对路径为空，后代的相对路径以 / 分隔。</summary>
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
    internal static MetadataNode OpenRecursiveRoot(string path)
    {
        MetadataNode node = MetadataNode.Open(path, enumerate: OperatingSystem.IsLinux());
        if (!node.IsLink && node.IsDirectory) return node;
        node.Dispose();
        throw node.IsLink ? NewerxException.NotAFile(path) : NewerxException.RecursiveRequiresDirectory(path);
    }

    internal static EffectiveMtime ReadEffective(string path)
    {
        using MetadataNode root = OpenRecursiveRoot(path);
        return ReadEffective(root);
    }

    /// <summary>扫描一棵已经核实的目录树。复查以验证时取得的目录句柄为准。</summary>
    internal static EffectiveMtime ReadEffective(MetadataNode root)
    {
        lock (ScanGate)
        {
            BeforeEnumerate?.Invoke(root.FullPath);
            // NtOpenFile 的空相对名和 openat 的 "." 都表示句柄自身。
            // 复查时间并按需申请枚举权限，避免再次解析输入路径时切换到同名目录。
            using MetadataNode directory = MetadataNode.Open(root.FullPath, enumerate: true, parent: root,
                name: OperatingSystem.IsWindows() ? "" : ".");
            if (directory.IsLink) throw NewerxException.NotAFile(root.FullPath);
            if (!directory.IsDirectory) throw NewerxException.RecursiveRequiresDirectory(root.FullPath);
            return ReadEffectiveCore(directory);
        }
    }

    /// <summary>同一时刻按相对路径 Ordinal 取最小值。根的空路径先于所有后代。</summary>
    internal static ObservedNode SelectEvidence(ObservedNode best, ObservedNode candidate)
    {
        int comparison = DateTime.Compare(candidate.MtimeUtc, best.MtimeUtc);
        if (comparison != 0) return comparison > 0 ? candidate : best;
        return string.CompareOrdinal(candidate.RelativePath, best.RelativePath) < 0 ? candidate : best;
    }

    private sealed class DirFrame(MetadataNode node, string relative) : IDisposable
    {
        internal MetadataNode Node { get; } = node;
        internal string Relative { get; } = relative;
        internal List<string> Names { get; } = node.Names();
        internal int Index { get; set; }
        public void Dispose()
        {
            // 根句柄由验证方持有。栈只负责自己打开的后代。
            if (Relative.Length != 0) Node.Dispose();
        }
    }

    private static EffectiveMtime ReadEffectiveCore(MetadataNode root)
    {
        var best = new ObservedNode(root.MtimeUtc, root.FullPath, "");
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
                // 较旧的文件无需拼接相对路径。目录仍要入栈，其后代可能更新。
                if (!child.IsDirectory && child.MtimeUtc < best.MtimeUtc) continue;
                string relative = frame.Relative.Length == 0 ? name : frame.Relative + "/" + name;
                if (!child.IsDirectory)
                {
                    best = SelectEvidence(best, new ObservedNode(child.MtimeUtc, full, relative));
                    continue;
                }
                BeforeEnumerate?.Invoke(full);
                MetadataNode directory = MetadataNode.Open(full, enumerate: true, parent: frame.Node, name: name);
                if (directory.IsLink) { directory.Dispose(); continue; }
                if (!directory.IsDirectory) { directory.Dispose(); throw NewerxException.RecursiveRequiresDirectory(full); }
                try { stack.Push(new DirFrame(directory, relative)); }
                catch { directory.Dispose(); throw; }
                // 避免将初次探测的旧时间或已被链接替换的目录留作证据。
                best = SelectEvidence(best, new ObservedNode(directory.MtimeUtc, full, relative));
            }
        }
        finally { while (stack.Count > 0) stack.Pop().Dispose(); }
        return new EffectiveMtime(best.MtimeUtc, best.FullPath);
    }
}
