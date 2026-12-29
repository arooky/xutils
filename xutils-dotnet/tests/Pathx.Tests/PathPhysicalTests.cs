using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Pathx;
using Xunit.Abstractions;

namespace Pathx.Tests;

/// <summary>
/// 物理集成测试的临时目录夹具（设计文档 §7：真实临时目录 + 真实链接）。
/// 每个测试类实例持有独立子目录，Dispose 递归删除（.NET 的递归删除不跟随重解析点，
/// 因此只会删掉链接本身，不会误删链接目标）。
/// </summary>
internal sealed class TempTree : IDisposable
{
    /// <summary>符号链接创建能力探测结果：null 表示可用，否则为不可用原因（用于用例跳过说明）。</summary>
    public static readonly string? SymlinkSkipReason = ProbeSymlink();

    /// <summary>junction 创建能力探测结果：null 表示可用，否则为不可用原因。</summary>
    public static readonly string? JunctionSkipReason = ProbeJunction();

    /// <summary>本次测试的临时根目录（原始拼接形式）。</summary>
    public string Root { get; }

    /// <summary>临时根目录经物理解析归一后的形式（%TEMP% 自身可能含 8.3 短名或链接）。</summary>
    public string RealRoot { get; }

    public TempTree()
    {
        Root = Path.Combine(Path.GetTempPath(), "pathx-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(Root);
        RealRoot = PathPhysical.Resolve(Root, logical: false).Resolved;
    }

    /// <summary>相对本次临时根拼出原始路径（入参用 / 分隔，自动换为本机分隔符）。</summary>
    public string At(string relative) => Combine(Root, relative);

    /// <summary>相对归一后的临时根拼出期望路径。</summary>
    public string RealAt(string relative) => Combine(RealRoot, relative);

    /// <summary>创建目录（含中间层级）并返回其原始路径。</summary>
    public string NewDir(string relative)
    {
        string path = At(relative);
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>创建文件（含中间目录）并返回其原始路径。</summary>
    public string NewFile(string relative, string content = "x")
    {
        string path = At(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>创建符号链接（目标可为绝对或相对；相对目标由 OS 按链接所在目录解释）。</summary>
    public string NewSymlink(string relative, string target, bool directory)
    {
        string link = At(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        if (directory)
        {
            Directory.CreateSymbolicLink(link, target);
        }
        else
        {
            File.CreateSymbolicLink(link, target);
        }
        return link;
    }

    /// <summary>创建 Windows junction（目录型重解析点，非符号链接）。</summary>
    public string NewJunction(string relative, string target)
    {
        string link = At(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        if (!NativeLinks.TryCreateJunction(link, target))
        {
            throw new InvalidOperationException($"无法创建 junction：{link}");
        }
        return link;
    }

    /// <summary>创建硬链接（Windows CreateHardLinkW / POSIX libc link）。</summary>
    public string NewHardLink(string relative, string existingFile)
    {
        string link = At(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        NativeLinks.CreateHardLink(link, existingFile);
        return link;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // 含 junction / 链接闭环时递归删除会报错，回退到不跟随重解析点的逐层删除
            DeleteTree(Root);
        }
        catch (UnauthorizedAccessException)
        {
            DeleteTree(Root);
        }
    }

    /// <summary>
    /// 递归删除：不跟随重解析点（junction / 目录符号链接只删链接本身），
    /// 否则递归删除会因链接目标或链接闭环报错甚至误删目标内容。
    /// </summary>
    private static void DeleteTree(string path)
    {
        try
        {
            var dir = new DirectoryInfo(path);
            if (!dir.Exists)
            {
                return;
            }
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                dir.Delete();
                return;
            }
            foreach (FileInfo file in dir.EnumerateFiles())
            {
                file.Delete();
            }
            foreach (DirectoryInfo child in dir.EnumerateDirectories())
            {
                DeleteTree(child.FullName);
            }
            dir.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 清理尽力而为：残留的临时目录由系统回收，不影响断言结论
        }
    }

    private static string Combine(string root, string relative)
        => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// 探测本机能否创建符号链接：Windows 需开发者模式或管理员权限，
    /// 不可用时相关用例跳过并在测试输出中注明原因（§7）。
    /// </summary>
    private static string? ProbeSymlink()
    {
        string probe = Path.Combine(Path.GetTempPath(), "pathx-probe-" + Guid.NewGuid().ToString("N")[..12]);
        try
        {
            Directory.CreateDirectory(probe);
            string target = Path.Combine(probe, "target.txt");
            File.WriteAllText(target, "x");
            File.CreateSymbolicLink(Path.Combine(probe, "link.txt"), target);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return $"本机不允许创建符号链接（{e.GetType().Name}: {e.Message}）——Windows 需开发者模式或管理员权限";
        }
        finally
        {
            DeleteTree(probe);
        }
    }

    private static string? ProbeJunction()
    {
        if (!OperatingSystem.IsWindows())
        {
            return "junction 是 Windows 专有的目录型重解析点，其他平台不适用";
        }
        string probe = Path.Combine(Path.GetTempPath(), "pathx-probe-" + Guid.NewGuid().ToString("N")[..12]);
        try
        {
            Directory.CreateDirectory(Path.Combine(probe, "target"));
            return NativeLinks.TryCreateJunction(Path.Combine(probe, "j"), Path.Combine(probe, "target"))
                ? null
                : "本机无法创建 junction（mklink /J 调用失败）";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"本机无法创建 junction（{e.GetType().Name}: {e.Message}）";
        }
        finally
        {
            DeleteTree(probe);
        }
    }
}

/// <summary>测试用链接创建原语（BCL 未提供硬链接与 junction 的托管 API）。</summary>
internal static partial class NativeLinks
{
    /// <summary>创建硬链接：两个目录项指向同一 inode / FileID，用于验证 same --physical。</summary>
    public static void CreateHardLink(string linkPath, string existingFile)
    {
        if (OperatingSystem.IsWindows())
        {
            if (!CreateHardLinkW(linkPath, existingFile, IntPtr.Zero))
            {
                throw new IOException($"CreateHardLinkW 失败（Win32 错误 {Marshal.GetLastWin32Error()}）");
            }
            return;
        }
        if (Link(existingFile, linkPath) != 0)
        {
            throw new IOException($"link(2) 失败（errno {Marshal.GetLastWin32Error()}）");
        }
    }

    /// <summary>用 mklink /J 创建 junction（无托管 API；失败返回 false 由调用方转为跳过原因）。</summary>
    public static bool TryCreateJunction(string linkPath, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }
        var startInfo = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("/c");
        startInfo.ArgumentList.Add("mklink");
        startInfo.ArgumentList.Add("/J");
        startInfo.ArgumentList.Add(linkPath);
        startInfo.ArgumentList.Add(target);
        using Process? process = Process.Start(startInfo);
        if (process is null)
        {
            return false;
        }
        process.WaitForExit(30_000);
        return process.HasExited && process.ExitCode == 0 && Directory.Exists(linkPath);
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateHardLinkW", SetLastError = true,
        StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateHardLinkW(string fileName, string existingFileName, IntPtr securityAttributes);

    [LibraryImport("libc", EntryPoint = "link", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Link(string existingPath, string newPath);
}

/// <summary>
/// resolve 的物理解析集成测试（设计文档 §2.3 resolve 边界用例清单逐条落地）。
/// 触碰真实文件系统：临时目录内创建文件/目录/符号链接/junction，测试结束自动清理。
/// </summary>
public sealed class ResolvePhysicalTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    /// <summary>符号链接不可用时跳过（返回 true 表示应跳过），并把原因写入测试输出。</summary>
    private bool SkipWithoutSymlink()
    {
        if (TempTree.SymlinkSkipReason is not { } reason)
        {
            return false;
        }
        output.WriteLine($"SKIP: {reason}");
        return true;
    }

    private bool SkipWithoutJunction()
    {
        if (TempTree.JunctionSkipReason is not { } reason)
        {
            return false;
        }
        output.WriteLine($"SKIP: {reason}");
        return true;
    }

    /// <summary>非 Windows 平台无 8.3 短名与不敏感大小写，相关用例跳过。</summary>
    private bool SkipOffWindows()
    {
        if (OperatingSystem.IsWindows())
        {
            return false;
        }
        output.WriteLine("SKIP: 真实大小写还原与 8.3 短名展开是 Windows 专有语义");
        return true;
    }

    [Fact]
    public void ExistingFile_ResolvedToRealPath()
    {
        _tree.NewFile("a.txt");
        ResolveResult r = PathPhysical.Resolve(_tree.At("a.txt"), logical: false);
        Assert.Equal(_tree.RealAt("a.txt"), r.Resolved);
        Assert.Equal(_tree.At("a.txt"), r.Input);
        Assert.Equal("physical", r.Mode);
        Assert.False(r.IsSymlink);
    }

    /// <summary>相对路径基于 cwd 绝对化（不改动进程 cwd，只断言与 cwd 的解析一致）。</summary>
    [Fact]
    public void Dot_ResolvesToCurrentDirectory()
    {
        ResolveResult r = PathPhysical.Resolve(".", logical: false);
        Assert.Equal(PathPhysical.Resolve(Environment.CurrentDirectory, logical: false).Resolved, r.Resolved);
    }

    [Fact]
    public void DotDot_FoldedAgainstRealDirectories()
    {
        _tree.NewFile("sub/x.txt");
        ResolveResult r = PathPhysical.Resolve(_tree.At("sub/../sub/x.txt"), logical: false);
        Assert.Equal(_tree.RealAt("sub/x.txt"), r.Resolved);
    }

    [Fact]
    public void TrailingSeparatorAndDot_Accepted()
    {
        _tree.NewDir("d");
        Assert.Equal(_tree.RealAt("d"), PathPhysical.Resolve(_tree.At("d/."), logical: false).Resolved);
    }

    [Theory]
    [InlineData("file/..")]
    [InlineData("file/.")]
    [InlineData("file/")]
    [InlineData("file//../other")]
    public void NonDirectory_CannotBeTraversed(string relative)
    {
        _tree.NewFile("file");
        _tree.NewFile("other");
        PathxException e = Assert.Throws<PathxException>(() => PathPhysical.Resolve(_tree.At(relative), logical: false));
        Assert.Equal("not_found", e.Code);
        Assert.Equal(ExitCodes.NotFound, e.ExitCode);
        Assert.Contains("file", e.Message);
    }

    [Fact]
    public void SymlinkToFile_CannotBeTraversed()
    {
        if (SkipWithoutSymlink())
        {
            return;
        }
        _tree.NewSymlink("alias", _tree.NewFile("file"), directory: false);
        foreach (string suffix in new[] { "/", "/.", "/.." })
        {
            PathxException e = Assert.Throws<PathxException>(
                () => PathPhysical.Resolve(_tree.At("alias") + suffix, logical: false));
            Assert.Equal("not_found", e.Code);
            Assert.Equal(ExitCodes.NotFound, e.ExitCode);
        }
        Assert.Equal(_tree.RealRoot, PathPhysical.Resolve(_tree.At("alias/.."), logical: true).Resolved);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AfterLinkedParent_FlagDescribesActualLeaf(bool physicalLink)
    {
        if (SkipWithoutSymlink())
        {
            return;
        }
        _tree.NewSymlink("alias", _tree.NewDir("real/dir"), directory: true);
        _tree.NewSymlink(physicalLink ? "real/item" : "item", _tree.NewFile("file"), directory: false);
        _tree.NewFile(physicalLink ? "item" : "real/item");
        string path = _tree.At("alias/../item");
        ResolveResult physical = PathPhysical.Resolve(path, logical: false);
        ResolveResult logical = PathPhysical.Resolve(path, logical: true);
        Assert.Equal(physicalLink, physical.IsSymlink);
        Assert.Equal(!physicalLink, logical.IsSymlink);
        Assert.Equal(_tree.RealAt(physicalLink ? "file" : "real/item"), physical.Resolved);
        Assert.Equal(_tree.RealAt(physicalLink ? "item" : "file"), logical.Resolved);
        Assert.True(PathPhysical.Resolve(_tree.At("alias/."), logical: false).IsSymlink);
        Assert.False(PathPhysical.Resolve(_tree.At("alias/.."), logical: false).IsSymlink);
    }

    [Theory]
    [InlineData(@"\\server\share")]
    [InlineData(@"\\?\UNC\server\share")]
    public void ParentOf_CannotEscapeUncShare(string root)
    {
        // 与真实路径遍历共用根拆分和父级逻辑，保持离线，不访问 SMB。
        var (prefix, rest) = PathLexical.SplitRoot(root + @"\dir\..");
        Assert.Equal(root, prefix);
        Assert.Equal(@"dir\..", rest);
        Assert.Equal(root, PathPhysical.ParentOf(root + @"\dir", root, '\\'));
        Assert.Equal(root, PathPhysical.ParentOf(root, root, '\\'));
    }

    /// <summary>真实大小写还原：输入全小写，输出为磁盘上的实际大小写（§2.3）。</summary>
    [Fact]
    public void RealCase_RestoredFromDisk()
    {
        if (SkipOffWindows())
        {
            return;
        }
        _tree.NewFile("MixedCase/File.TXT");
        string lowered = _tree.At("mixedcase/file.txt").ToLowerInvariant();
        ResolveResult r = PathPhysical.Resolve(lowered, logical: false);
        Assert.EndsWith(Path.Combine("MixedCase", "File.TXT"), r.Resolved, StringComparison.Ordinal);
        Assert.Equal(_tree.RealAt("MixedCase/File.TXT"), r.Resolved);
    }

    /// <summary>盘符大小写还原：c:\windows → C:\Windows（§2.3 边界用例）。</summary>
    [Fact]
    public void SystemRoot_DriveLetterUppercased()
    {
        if (SkipOffWindows())
        {
            return;
        }
        Assert.Equal(@"C:\Windows", PathPhysical.Resolve(@"c:\windows", logical: false).Resolved);
    }

    /// <summary>8.3 短名展开：C:\PROGRA~1 → C:\Program Files（§2.3 --help 示例）。</summary>
    [Fact]
    public void ShortName_Expanded()
    {
        if (SkipOffWindows())
        {
            return;
        }
        Assert.Equal(@"C:\Program Files", PathPhysical.Resolve(@"C:\PROGRA~1", logical: false).Resolved);
    }

    /// <summary>根路径原样返回、退出码 0（§2.3 边界用例）。</summary>
    [Fact]
    public void RootPath_ReturnedAsIs()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(@"C:\", PathPhysical.Resolve(@"C:\", logical: false).Resolved);
        }
        else
        {
            Assert.Equal("/", PathPhysical.Resolve("/", logical: false).Resolved);
        }
    }

    /// <summary>\\?\ 前缀：输入带则输出保留（§2.3）。</summary>
    [Fact]
    public void ExtendedLengthPrefix_Preserved()
    {
        if (SkipOffWindows())
        {
            return;
        }
        ResolveResult r = PathPhysical.Resolve(@"\\?\C:\Windows", logical: false);
        Assert.StartsWith(@"\\?\", r.Resolved, StringComparison.Ordinal);
        Assert.EndsWith(@"C:\Windows", r.Resolved, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingLeaf_NotFound()
    {
        PathxException e = Assert.Throws<PathxException>(
            () => PathPhysical.Resolve(_tree.At("nope.txt"), logical: false));
        Assert.Equal("not_found", e.Code);
        Assert.Equal(ExitCodes.NotFound, e.ExitCode);
    }

    [Fact]
    public void MissingIntermediateComponent_NotFound()
    {
        PathxException e = Assert.Throws<PathxException>(
            () => PathPhysical.Resolve(_tree.At("nope/child.txt"), logical: false));
        Assert.Equal("not_found", e.Code);
        Assert.Equal(ExitCodes.NotFound, e.ExitCode);
    }

    [Fact]
    public void EmptyPath_InvalidPath()
    {
        PathxException e = Assert.Throws<PathxException>(() => PathPhysical.Resolve("", logical: false));
        Assert.Equal("invalid_path", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }

    /// <summary>末端为符号链接：跟随到目标，且 is_symlink 描述输入路径本身 → true（§2.3）。</summary>
    [Fact]
    public void SymlinkLeaf_FollowedAndFlagged()
    {
        if (SkipWithoutSymlink())
        {
            return;
        }
        string target = _tree.NewFile("real/data.txt");
        string link = _tree.NewSymlink("link.txt", target, directory: false);

        ResolveResult r = PathPhysical.Resolve(link, logical: false);
        Assert.Equal(_tree.RealAt("real/data.txt"), r.Resolved);
        Assert.True(r.IsSymlink);
    }

    /// <summary>相对链接目标按链接所在目录解释。</summary>
    [Fact]
    public void SymlinkWithRelativeTarget_ResolvedAgainstLinkDirectory()
    {
        if (SkipWithoutSymlink())
        {
            return;
        }
        _tree.NewFile("nest/real.txt");
        string link = _tree.NewSymlink("nest/alias.txt", "real.txt", directory: false);

        Assert.Equal(_tree.RealAt("nest/real.txt"), PathPhysical.Resolve(link, logical: false).Resolved);
    }

    /// <summary>中间组件是链接、末端是普通文件 → is_symlink 为 false（§4.2 字段语义）。</summary>
    [Fact]
    public void IntermediateSymlink_LeafNotFlagged()
    {
        if (SkipWithoutSymlink())
        {
            return;
        }
        _tree.NewFile("real/data.txt");
        _tree.NewSymlink("alias", _tree.At("real"), directory: true);

        ResolveResult r = PathPhysical.Resolve(_tree.At("alias/data.txt"), logical: false);
        Assert.Equal(_tree.RealAt("real/data.txt"), r.Resolved);
        Assert.False(r.IsSymlink);
    }

    /// <summary>悬空链接（目标不存在）→ not_found，退出码 4（§2.3，对齐 GNU realpath -e）。</summary>
    [Fact]
    public void DanglingSymlink_NotFound()
    {
        if (SkipWithoutSymlink())
        {
            return;
        }
        string link = _tree.NewSymlink("dangling.txt", _tree.At("gone.txt"), directory: false);

        PathxException e = Assert.Throws<PathxException>(() => PathPhysical.Resolve(link, logical: false));
        Assert.Equal("not_found", e.Code);
        Assert.Equal(ExitCodes.NotFound, e.ExitCode);
    }

    /// <summary>
    /// link/.. 在 -P 与 -L 下结果不同（§2.3 核心差异）：
    /// -P 先解链接 → .. 作用于目标父目录；-L 先折叠 .. → 得到链接自身所在目录。
    /// </summary>
    [Fact]
    public void LinkDotDot_PhysicalDiffersFromLogical()
    {
        if (SkipWithoutSymlink())
        {
            return;
        }
        _tree.NewDir("real/dir");
        _tree.NewDir("a");
        string link = _tree.NewSymlink("a/link", _tree.At("real/dir"), directory: true);

        Assert.Equal(_tree.RealAt("real"), PathPhysical.Resolve(link + "/..", logical: false).Resolved);
        Assert.Equal(_tree.RealAt("a"), PathPhysical.Resolve(link + "/..", logical: true).Resolved);
    }

    /// <summary>链接循环 a→b→a → symlink_loop，退出码 3（§2.3）。</summary>
    [Fact]
    public void SymlinkLoop_ExitThree()
    {
        if (SkipWithoutSymlink())
        {
            return;
        }
        // 先建 a→b（此刻 b 尚不存在，符号链接允许悬空），再建 b→a 闭环
        _tree.NewSymlink("loop-a", _tree.At("loop-b"), directory: true);
        _tree.NewSymlink("loop-b", _tree.At("loop-a"), directory: true);

        PathxException e = Assert.Throws<PathxException>(
            () => PathPhysical.Resolve(_tree.At("loop-a"), logical: false));
        Assert.Equal("symlink_loop", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }

    /// <summary>junction 与符号链接同为重解析点，同样被跟随（§7）。</summary>
    [Fact]
    public void Junction_Followed()
    {
        if (SkipWithoutJunction())
        {
            return;
        }
        _tree.NewFile("real/data.txt");
        string junction = _tree.NewJunction("j", _tree.At("real"));

        ResolveResult r = PathPhysical.Resolve(Path.Combine(junction, "data.txt"), logical: false);
        Assert.Equal(_tree.RealAt("real/data.txt"), r.Resolved);
    }
}

/// <summary>same --physical 的文件身份比较集成测试（设计文档 §2.3 same 边界用例清单）。</summary>
public sealed class SamePhysicalTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    private bool SkipWithoutSymlink()
    {
        if (TempTree.SymlinkSkipReason is not { } reason)
        {
            return false;
        }
        output.WriteLine($"SKIP: {reason}");
        return true;
    }

    /// <summary>硬链接两个名字指向同一 FileID/inode → same（词法比较则为 different）。</summary>
    [Fact]
    public void HardLink_TwoNames_AreSame()
    {
        string file = _tree.NewFile("origin.txt");
        string link = _tree.NewHardLink("hard.txt", file);

        SameResult physical = PathPhysical.SamePhysical(file, link);
        Assert.True(physical.Same);
        Assert.Equal("physical", physical.Mode);
        Assert.Null(physical.IgnoreCase);

        SameResult lexical = PathLexical.SameLexical(
            file, link, PathStyle.Auto, Environment.CurrentDirectory, PathLexical.NativeStyle,
            PathLexical.NativeSeparator, forceIgnoreCase: false);
        Assert.False(lexical.Same);
    }

    /// <summary>符号链接与其目标：词法 different、物理 same（§2.3 边界用例）。</summary>
    [Fact]
    public void Symlink_AndTarget_PhysicalSameLexicalDifferent()
    {
        if (SkipWithoutSymlink())
        {
            return;
        }
        string target = _tree.NewFile("real.txt");
        string link = _tree.NewSymlink("alias.txt", target, directory: false);

        Assert.True(PathPhysical.SamePhysical(link, target).Same);
        Assert.False(PathLexical.SameLexical(
            link, target, PathStyle.Auto, Environment.CurrentDirectory, PathLexical.NativeStyle,
            PathLexical.NativeSeparator, forceIgnoreCase: false).Same);
    }

    /// <summary>同一文件的不同写法（大小写 / . / ..）→ same。</summary>
    [Fact]
    public void SameFile_DifferentSpellings_AreSame()
    {
        _tree.NewFile("dir/f.txt");
        SameResult r = PathPhysical.SamePhysical(_tree.At("dir/f.txt"), _tree.At("dir/./../dir/f.txt"));
        Assert.True(r.Same);
        Assert.Equal(r.ResolvedA, r.ResolvedB);
    }

    [Fact]
    public void DifferentFiles_AreDifferent()
    {
        SameResult r = PathPhysical.SamePhysical(_tree.NewFile("a.txt"), _tree.NewFile("b.txt"));
        Assert.False(r.Same);
        // “不同”是合法判定：退出码 1，仍为 ok=true（§2.3）
        Assert.Equal(ExitCodes.ResultNo, ((IHumanOutput)r).ExitCode);
    }

    /// <summary>内容相同但不同文件 → different（物理比较身份而非内容）。</summary>
    [Fact]
    public void SameContentDifferentFiles_AreDifferent()
    {
        Assert.False(PathPhysical.SamePhysical(
            _tree.NewFile("x.txt", "same-bytes"), _tree.NewFile("y.txt", "same-bytes")).Same);
    }

    /// <summary>一侧不存在 → not_found，退出码 4（§2.3 边界用例）。</summary>
    [Fact]
    public void MissingOperand_NotFound()
    {
        string file = _tree.NewFile("a.txt");
        PathxException e = Assert.Throws<PathxException>(() => PathPhysical.SamePhysical(file, _tree.At("gone.txt")));
        Assert.Equal("not_found", e.Code);
        Assert.Equal(ExitCodes.NotFound, e.ExitCode);
    }
}

/// <summary>resolve / same --physical 的命令级测试（双轨输出、退出码、stdin 批处理、help 示例即契约）。</summary>
public sealed class PhysicalCliTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    private static CliResult Run(string? stdin, params string[] args) => CliRunner.Run(stdin, args);

    private bool SkipWithoutSymlink()
    {
        if (TempTree.SymlinkSkipReason is not { } reason)
        {
            return false;
        }
        output.WriteLine($"SKIP: {reason}");
        return true;
    }

    /// <summary>HelpText.ResolveExamples 第 1 条：pathx resolve "." → 当前目录的完整物理路径。</summary>
    [Fact]
    public void ResolveExample1_Dot()
    {
        CliResult r = Run(null, "resolve", ".");
        Assert.Equal(0, r.Exit);
        Assert.Equal(PathPhysical.Resolve(".", logical: false).Resolved + "\n", r.StdOut);
    }

    /// <summary>HelpText.ResolveExamples 第 2 条：--json 下 is_symlink 标识入参本身是否为链接。</summary>
    [Fact]
    public void ResolveExample2_JsonCarriesIsSymlink()
    {
        CliResult r = Run(null, "resolve", ".", "--json");
        Assert.Equal(0, r.Exit);
        Assert.StartsWith("""{"tool":"pathx","version":"0.8.8","command":"resolve","ok":true,"result":{""", r.StdOut);
        Assert.Contains("\",\"mode\":\"physical\",\"is_symlink\":false},\"error\":null}", r.StdOut);
    }

    /// <summary>-P 与 -L 同时传入 → 退出码 2（§2.3）。</summary>
    [Fact]
    public void ResolveBothModes_UsageError()
    {
        CliResult r = Run(null, "resolve", ".", "-P", "-L");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("-L", r.StdErr);
    }

    /// <summary>不接受 --as → 退出码 2（§2.3 适用矩阵）。</summary>
    [Fact]
    public void ResolveWithAs_UsageError()
    {
        CliResult r = Run(null, "resolve", ".", "--as", "windows");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("--as", r.StdErr);
    }

    /// <summary>-P 为默认：显式传入与不传结果一致。</summary>
    [Fact]
    public void ResolvePhysicalIsDefault()
    {
        _tree.NewFile("a.txt");
        Assert.Equal(
            Run(null, "resolve", _tree.At("a.txt")).StdOut,
            Run(null, "resolve", _tree.At("a.txt"), "-P").StdOut);
    }

    [Fact]
    public void ResolveLogical_ModeReportedAsLogical()
    {
        _tree.NewFile("a.txt");
        CliResult r = Run(null, "resolve", _tree.At("a.txt"), "-L", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Contains("\",\"mode\":\"logical\",\"is_symlink\":false}", r.StdOut);
    }

    [Fact]
    public void FileParent_IsRejectedOnlyWhenWalkingTheFile()
    {
        string file = _tree.NewFile("资料/说明.txt");
        string path = file + "/..";
        string valid = _tree.At("资料");
        Assert.Equal(0, Run(null, "same", path, valid).Exit);
        Assert.Equal(_tree.RealAt("资料") + "\n", Run(null, "resolve", path, "-L").StdOut);
        foreach (string[] args in new[]
        {
            new[] { "resolve", path, "--json" },
            new[] { "same", path, valid, "--physical", "--json" },
            new[] { "same", valid, path, "--physical", "--json" },
        })
        {
            CliResult r = Run(null, args);
            Assert.Equal(ExitCodes.NotFound, r.Exit);
            Assert.Equal("", r.StdErr);
            Assert.Contains("\"code\":\"not_found\"", r.StdOut);
            Assert.Contains("not a directory", r.StdOut);
        }
        CliResult batch = Run($"{path}\r\n{valid}\n", "resolve", "-");
        Assert.Equal(ExitCodes.NotFound, batch.Exit);
        Assert.Equal(_tree.RealAt("资料") + "\n", batch.StdOut);
        Assert.Contains("说明.txt", batch.StdErr);
    }

    /// <summary>不存在 → 退出码 4，JSON 轨 error.code=not_found（§4.3）。</summary>
    [Fact]
    public void ResolveMissing_ExitFourNotFound()
    {
        CliResult r = Run(null, "resolve", _tree.At("gone.txt"), "--json");
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Contains("""{"tool":"pathx","version":"0.8.8","command":"resolve","ok":false,"result":null,"error":{"code":"not_found",""", r.StdOut);
    }

    [Fact]
    public void ResolveMissing_HumanTrackWritesStderrOnly()
    {
        CliResult r = Run(null, "resolve", _tree.At("gone.txt"));
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("gone.txt", r.StdErr);
    }

    /// <summary>resolve 支持 stdin 批处理（§2.3 适用矩阵）：失败行只写 stderr，不中断后续行。</summary>
    [Fact]
    public void ResolveStdinBatch_ContinuesAfterMissing()
    {
        _tree.NewFile("a.txt");
        _tree.NewFile("b.txt");
        CliResult r = Run(
            $"{_tree.At("a.txt")}\n{_tree.At("gone.txt")}\n{_tree.At("b.txt")}\n", "resolve", "-");
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Equal($"{_tree.RealAt("a.txt")}\n{_tree.RealAt("b.txt")}\n", r.StdOut);
        Assert.Contains("gone.txt", r.StdErr);
    }

    [Fact]
    public void ResolveStdinBatch_Jsonl()
    {
        _tree.NewFile("a.txt");
        CliResult r = Run($"{_tree.At("a.txt")}\n", "resolve", "-", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Contains("\",\"mode\":\"physical\",\"is_symlink\":false}", r.StdOut);
        Assert.DoesNotContain("\"tool\":", r.StdOut);
    }

    /// <summary>符号链接：人类轨输出目标真实路径，JSON 轨 is_symlink=true。</summary>
    [Fact]
    public void ResolveSymlink_DualTrack()
    {
        if (SkipWithoutSymlink())
        {
            return;
        }
        string target = _tree.NewFile("real/data.txt");
        string link = _tree.NewSymlink("link.txt", target, directory: false);

        CliResult human = Run(null, "resolve", link);
        Assert.Equal(0, human.Exit);
        Assert.Equal(_tree.RealAt("real/data.txt") + "\n", human.StdOut);

        CliResult json = Run(null, "resolve", link, "--json");
        Assert.Contains("\"is_symlink\":true", json.StdOut);
    }

    /// <summary>链接循环 → 退出码 3，error.code=symlink_loop（§4.3）。</summary>
    [Fact]
    public void ResolveSymlinkLoop_ExitThree()
    {
        if (SkipWithoutSymlink())
        {
            return;
        }
        _tree.NewSymlink("loop-a", _tree.At("loop-b"), directory: true);
        _tree.NewSymlink("loop-b", _tree.At("loop-a"), directory: true);

        CliResult r = Run(null, "resolve", _tree.At("loop-a"), "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("\"code\":\"symlink_loop\"", r.StdOut);
    }

    /// <summary>same --physical：硬链接两名 → same，退出码 0。</summary>
    [Fact]
    public void SamePhysical_HardLink_HumanTrack()
    {
        string file = _tree.NewFile("origin.txt");
        string link = _tree.NewHardLink("hard.txt", file);

        CliResult r = Run(null, "same", file, link, "--physical");
        Assert.Equal(0, r.Exit);
        Assert.Equal("same\n", r.StdOut);
    }

    /// <summary>same --physical JSON 轨：mode=physical，ignore_case=null（§4.2 schema）。</summary>
    [Fact]
    public void SamePhysical_JsonSchema()
    {
        string file = _tree.NewFile("origin.txt");
        string link = _tree.NewHardLink("hard.txt", file);

        CliResult r = Run(null, "same", file, link, "--physical", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Contains("\"mode\":\"physical\",\"ignore_case\":null,\"same\":true", r.StdOut);
    }

    [Fact]
    public void SamePhysical_DifferentFiles_ExitOne()
    {
        CliResult r = Run(null, "same", _tree.NewFile("a.txt"), _tree.NewFile("b.txt"), "--physical");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("different\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>一侧不存在 → 退出码 4（§2.3 边界用例）。</summary>
    [Fact]
    public void SamePhysical_MissingOperand_ExitFour()
    {
        CliResult r = Run(null, "same", _tree.NewFile("a.txt"), _tree.At("gone.txt"), "--physical", "--json");
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Contains("\"code\":\"not_found\"", r.StdOut);
    }

    /// <summary>符号链接与目标：默认词法 different（退出码 1），--physical 下 same（退出码 0）。</summary>
    [Fact]
    public void SameLexicalVsPhysical_OnSymlink()
    {
        if (SkipWithoutSymlink())
        {
            return;
        }
        string target = _tree.NewFile("real.txt");
        string link = _tree.NewSymlink("alias.txt", target, directory: false);

        Assert.Equal(ExitCodes.ResultNo, Run(null, "same", link, target).Exit);
        Assert.Equal(0, Run(null, "same", link, target, "--physical").Exit);
    }
}

/// <summary>
/// 退出码 5（permission_denied）映射的最小保证：无论 ACL 集成用例在本机是否跳过，
/// error.code 与退出码的映射本身必有断言（§4.3）。
/// </summary>
public class PermissionDeniedMappingTests
{
    [Fact]
    public void PermissionDenied_MapsToCodeAndExitFive()
    {
        PathxException e = PathxException.PermissionDenied(@"C:\locked");
        Assert.Equal("permission_denied", e.Code);
        Assert.Equal(ExitCodes.PermissionDenied, e.ExitCode);
        Assert.Contains(@"C:\locked", e.Message);
    }
}

/// <summary>
/// 退出码 5（permission_denied）的命令级集成测试（§2.3 / §4.3，评审修复）：
/// 文件属性可通过枚举父目录获得。仅对私有夹具拒绝这两项权限，验证后依次还原。
/// Windows 以外平台的普通用户权限由独立的命令验收覆盖。
/// </summary>
public sealed class PermissionDeniedCliTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    private static CliResult Run(string? stdin, params string[] args) => CliRunner.Run(stdin, args);

    [Fact]
    public void ResolveAndSamePhysical_DeniedFile_ExitFive()
    {
        if (!OperatingSystem.IsWindows())
        {
            output.WriteLine("SKIP: FileSecurity/ACL 是 Windows 专有 API，POSIX 权限场景不在本用例覆盖范围");
            return;
        }
        string locked = _tree.NewFile("private/locked.txt");
        Assert.Equal(0, Run(null, "resolve", locked).Exit);
        var fileInfo = new FileInfo(locked);
        DirectoryInfo directory = fileInfo.Directory!;
        FileSecurity fileAcl = fileInfo.GetAccessControl(AccessControlSections.Access);
        DirectorySecurity directoryAcl = directory.GetAccessControl(AccessControlSections.Access);
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var denyAttributes = new FileSystemAccessRule(identity.User!, FileSystemRights.ReadAttributes, AccessControlType.Deny);
        var denyListing = new FileSystemAccessRule(identity.User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        fileAcl.AddAccessRule(denyAttributes);
        directoryAcl.AddAccessRule(denyListing);
        fileInfo.SetAccessControl(fileAcl);
        try
        {
            directory.SetAccessControl(directoryAcl);
            // 探测 deny 是否真正生效（备份/特权令牌可能绕过 ACL），未生效则跳过
            try
            {
                File.GetAttributes(locked);
                output.WriteLine("SKIP: 本机令牌未受 Deny ACE 约束（如特权令牌），无法构造权限拒绝场景");
                return;
            }
            catch (UnauthorizedAccessException)
            {
                // deny 生效，进入正式断言
            }

            // resolve 人类轨：stdout 空，错误只写 stderr，退出码 5
            CliResult human = Run(null, "resolve", locked);
            Assert.Equal(ExitCodes.PermissionDenied, human.Exit);
            Assert.Equal("", human.StdOut);
            Assert.Contains("permission denied", human.StdErr);

            // resolve JSON 轨：ok=false，error.code=permission_denied（§4.3）
            CliResult json = Run(null, "resolve", locked, "--json");
            Assert.Equal(ExitCodes.PermissionDenied, json.Exit);
            Assert.Contains("\"ok\":false", json.StdOut);
            Assert.Contains("\"code\":\"permission_denied\"", json.StdOut);

            // same --physical 同样映射退出码 5 与 permission_denied
            CliResult same = Run(null, "same", _tree.NewFile("other.txt"), locked, "--physical", "--json");
            Assert.Equal(ExitCodes.PermissionDenied, same.Exit);
            Assert.Contains("\"code\":\"permission_denied\"", same.StdOut);
        }
        finally
        {
            try
            {
                directoryAcl.RemoveAccessRuleSpecific(denyListing);
                directory.SetAccessControl(directoryAcl);
            }
            finally
            {
                fileAcl.RemoveAccessRuleSpecific(denyAttributes);
                fileInfo.SetAccessControl(fileAcl);
            }
        }
        Assert.Equal(0, Run(null, "resolve", locked).Exit);
    }
}
