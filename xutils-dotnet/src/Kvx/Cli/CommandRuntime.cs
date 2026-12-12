using System.CommandLine;
using System.CommandLine.Parsing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Kvx;

/// <summary>在测试替换 <see cref="Console.In"/> 之前记住进程最初的标准输入。</summary>
internal static class StdinCapture
{
    internal static TextReader Initial { get; private set; } = TextReader.Null;

    [ModuleInitializer]
    internal static void Capture() => Initial = Console.In;
}

/// <summary>
/// 命令运行骨架：读文件或 stdin、调用纯函数核心、双轨输出与异常映射（conventions §3）。
/// 读文件是 I/O，不得下沉 Core。
/// </summary>
internal static partial class CommandRuntime
{
    private static readonly UTF8Encoding Utf8Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    internal static int Inspect(ParseResult parseResult, GlobalOptions globals, Argument<string> fileArgument)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            string file = RequirePath(parseResult, fileArgument);
            KvDialect dialect = InputFormat.Resolve(parseResult.GetValue(globals.Format), file);
            KvDocument doc = Load(file, dialect);
            var result = InspectResult.From(file, doc);
            WriteInspect(ctx, result);
            return ExitCodes.Ok;
        }
        catch (KvxException e)
        {
            return Fail(ctx, "inspect", e);
        }
        catch (IOException) { return Fail(ctx, "inspect", KvxException.IoError()); }
    }

    internal static int Get(
        ParseResult parseResult,
        GlobalOptions globals,
        Argument<string> fileArgument,
        Argument<string> keyArgument,
        Option<string?> sectionOption)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            string file = RequirePath(parseResult, fileArgument);
            KvDialect dialect = InputFormat.Resolve(parseResult.GetValue(globals.Format), file);
            string? key = parseResult.GetValue(keyArgument);
            if (string.IsNullOrWhiteSpace(key))
            {
                throw KvxException.InvalidKey("key is empty");
            }

            string? sectionFlag = parseResult.GetValue(sectionOption);
            string qualified;
            string requestedSection;
            if (sectionFlag is null)
            {
                qualified = key;
                requestedSection = "";
            }
            else
            {
                string section = sectionFlag.Trim();
                bool sectionOk = dialect switch
                {
                    KvDialect.Toml => TomlParser.IsValidName(section),
                    KvDialect.Yaml => YamlParser.IsValidSection(section),
                    _ => KvParser.IsValidKey(section),
                };
                if (section.Length == 0 || !sectionOk)
                {
                    throw KvxException.InvalidSection(
                        section.Length == 0 ? "section is empty" : "invalid section");
                }

                qualified = KvParser.Qualify(section, key);
                requestedSection = section;
            }

            KvDocument doc = Load(file, dialect);
            KvAssignment? found = doc.Find(qualified);
            var result = found is null
                ? new GetResult(file, qualified, requestedSection, Exists: false, Value: null, Line: null)
                : new GetResult(file, found.Key, found.Section, Exists: true, found.Value, found.Line);
            KvxException? error = result.Exists ? null : KvxException.MissingKey(qualified);
            WriteGet(ctx, result, error);
            return result.Exists ? ExitCodes.Ok : ExitCodes.ResultNo;
        }
        catch (KvxException e)
        {
            return Fail(ctx, "get", e);
        }
        catch (IOException) { return Fail(ctx, "get", KvxException.IoError()); }
    }

    internal static int Diff(
        ParseResult parseResult,
        GlobalOptions globals,
        Argument<string> leftArgument,
        Argument<string> rightArgument,
        Option<bool> keysOnlyOption)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        bool keysOnly = parseResult.GetValue(keysOnlyOption);
        if (keysOnly && ctx.Reveal)
        {
            return Fail(ctx, "diff", KvxException.Usage("--keys-only 不能与 --reveal 同用"));
        }

        try
        {
            // 两侧 token 先校验。两个精确 "-" 在打开文件或读取 stdin 之前拒绝，
            // 避免 stdin 一直不关闭时阻塞等待 EOF。
            string left = ValidateDiffToken(parseResult.GetValue(leftArgument));
            string right = ValidateDiffToken(parseResult.GetValue(rightArgument));
            KvDialect dialect = ResolvePair(left, right, parseResult.GetValue(globals.Format));

            // 严格左→右 Load / 解码 / 解析。左侧失败立即返回，不预读右侧，
            // 以免把现有错误优先级改成 diffline 的「先读文件侧」。
            KvDocument leftDoc = Load(left, dialect);
            KvDocument rightDoc = Load(right, dialect);
            if (keysOnly)
            {
                KeyDiffResult keys = KeyDiffResult.Compare(leftDoc, rightDoc);
                if (ctx.Json)
                {
                    KvxException? difference = keys.Identical ? null
                        : new KvxException("not_identical", "键名或出现次数不同", ExitCodes.ResultNo);
                    Console.WriteLine(JsonOut.Envelope("diff", keys, difference));
                }
                else
                {
                    Console.Write(keys.ToText(ctx.Quiet, ctx.Color));
                }

                return keys.Identical ? ExitCodes.Ok : ExitCodes.ResultNo;
            }

            DiffResult result = DiffResult.Compare(left, leftDoc, right, rightDoc);
            KvxException? error = result.Identical ? null : KvxException.NotIdentical();
            WriteDiff(ctx, result, error);
            return result.Identical ? ExitCodes.Ok : ExitCodes.ResultNo;
        }
        catch (KvxException e)
        {
            // 不传播配置原文、路径或底层解析器消息。
            return Fail(ctx, "diff", keysOnly ? SafeKeyDiffError(e) : e);
        }
        catch (IOException) { return Fail(ctx, "diff", KvxException.IoError()); }
    }

    private static KvDialect ResolvePair(string left, string right, string? format)
    {
        if (left == "-" && right == "-")
        {
            throw KvxException.Usage("at most one input may be '-'");
        }
        // auto 只看文件名：任一侧 stdin 在读取前拒绝；再左→右推断，两侧方言不同也在读取前拒绝。
        if (InputFormat.IsAuto(format) && (left == "-" || right == "-"))
        {
            throw InputFormat.StdinRejected();
        }
        KvDialect leftDialect = InputFormat.Resolve(format, left);
        KvDialect rightDialect = InputFormat.Resolve(format, right);
        if (leftDialect != rightDialect)
        {
            throw KvxException.Usage("--format auto resolved different dialects for left and right");
        }
        return leftDialect;
    }

    internal static int Check(RunContext ctx, string? specification, string? file, string? format, CheckRules? rules)
    {
        string side = "输入";
        try
        {
            string left = ValidateDiffToken(specification);
            string right = ValidateDiffToken(file);
            KvDialect dialect;
            KvDocument required;
            if (rules is null)
            {
                dialect = InputFormat.Resolve(format, right);
                side = "规则文件";
                ReadOnlySpan<byte> payload = StripBom(ReadFile(left));
                try { _ = Utf8Strict.GetCharCount(payload); }
                catch (DecoderFallbackException) { throw KvxException.InvalidEncoding(left); }
                (required, rules) = RuleFile.Parse(payload);
            }
            else
            {
                dialect = ResolvePair(left, right, format);
                side = "模板";
                required = Load(left, dialect);
                rules.ValidateTemplate(required);
            }
            side = "目标";
            CheckResult result = rules.Evaluate(required, Load(right, dialect));
            if (ctx.Json)
            {
                KvxException? error = result.Valid ? null : new("check_failed", "配置检查未通过", ExitCodes.ResultNo);
                Console.WriteLine(JsonOut.Envelope("check", result, error));
            }
            else Console.Write(result.Format(ctx.Quiet));
            return result.Valid ? ExitCodes.Ok : ExitCodes.ResultNo;
        }
        catch (KvxException error)
        {
            if (error.Code == "usage" && side == "模板") throw;
            string position = error.Line is int line ? $"第 {line} 行" : "";
            throw new KvxException(error.Code, $"{side}{position}：{SafeKeyDiffError(error).Message}", error.ExitCode);
        }
    }

    private static KvxException SafeKeyDiffError(KvxException error)
    {
        string message = error.Code switch
        {
            "usage" => "请检查输入方言和标准输入参数，最多一侧可用 -，auto 要求两侧文件方言一致",
            "invalid_encoding" => "配置不是有效的 UTF-8",
            "invalid_rules" => "请检查 JSON 格式、必需键和类型声明",
            "invalid_line" => "配置内容不符合所选格式",
            "unsupported_format" => "无法根据文件名判断格式",
            "not_a_file" => "配置路径未指向普通文件",
            "invalid_path" => "配置路径无效",
            "not_found" => "找不到配置文件",
            "permission_denied" => "读取配置的权限不足",
            _ => "无法读取或解析配置",
        };
        return new KvxException(error.Code, message, error.ExitCode);
    }

    /// <summary>
    /// diff 的一个参数 token。精确 <c>-</c> 是 stdin；<c>./-</c> 仍是路径。
    /// 不读文件、不读 stdin。
    /// </summary>
    private static string ValidateDiffToken(string? raw)
    {
        if (raw == "-")
        {
            return raw;
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            throw KvxException.InvalidPath("path is empty");
        }

        return raw;
    }

    private static string RequirePath(ParseResult parseResult, Argument<string> argument)
    {
        string? file = parseResult.GetValue(argument);
        if (string.IsNullOrWhiteSpace(file))
        {
            throw KvxException.InvalidPath("path is empty");
        }

        if (file == "-")
        {
            return file;
        }

        return file;
    }

    private static KvDocument Load(string source, KvDialect dialect)
    {
        byte[] utf8 = source == "-" ? ReadStdin() : ReadFile(source);
        ReadOnlySpan<byte> payload = StripBom(utf8);
        string text;
        try
        {
            text = Utf8Strict.GetString(payload);
        }
        catch (DecoderFallbackException)
        {
            throw KvxException.InvalidEncoding(source);
        }

        return dialect switch
        {
            KvDialect.Toml => TomlParser.Parse(text),
            KvDialect.Yaml => YamlParser.Parse(text),
            _ => KvParser.Parse(text),
        };
    }

    private static void WriteInspect(RunContext ctx, InspectResult result)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope("inspect", result));
            return;
        }

        Console.Write(ctx.Quiet
            ? result.ToQuietText()
            : result.ToHumanBlock(ctx.Color, verbose: ctx.Verbose, reveal: ctx.Reveal));
    }

    private static void WriteGet(RunContext ctx, GetResult result, KvxException? error)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope("get", result, error));
            return;
        }

        Console.Write(ctx.Quiet ? result.ToQuietText() : result.ToHumanBlock(ctx.Color));
    }

    private static void WriteDiff(RunContext ctx, DiffResult result, KvxException? error)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope("diff", result, error));
            return;
        }

        Console.Write(ctx.Quiet
            ? result.ToQuietText()
            : result.ToHumanBlock(ctx.Color, verbose: ctx.Verbose, reveal: ctx.Reveal));
    }

    internal static int Fail(RunContext ctx, string command, KvxException e)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope(command, result: null, e));
        }
        else
        {
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {e.Message}");
        }

        return e.ExitCode;
    }

    private static byte[] ReadStdin()
    {
        Stream input = ReferenceEquals(Console.In, StdinCapture.Initial)
            // Unix的Console.OpenStandardInput在TTY上经过Console文本读取器，
            // 会替换非法UTF8并临时改终端模式；直接读同一fd保留字节与宿主模式。
            ? OperatingSystem.IsWindows() ? Console.OpenStandardInput()
                : new FileStream(new SafeFileHandle(IntPtr.Zero, ownsHandle: false), FileAccess.Read)
            : new Utf8TextReaderStream(Console.In);
        try
        {
            using var buffer = new MemoryStream();
            input.CopyTo(buffer);
            return buffer.ToArray();
        }
        catch (EncoderFallbackException) { throw KvxException.InvalidEncoding("-"); }
        finally { input.Dispose(); }
    }

    private static byte[] ReadFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw KvxException.InvalidPath("path is empty");
        }

        try
        {
            // NUL/CON 的 GetAttributes 会抛出参数错误，不能把它记成权限不足。
            // 命名管道要在 GetAttributes 之前用句柄看类型：GetAttributes 会占住唯一实例，随后 CreateFile 得到 ERROR_PIPE_BUSY。
            if (OperatingSystem.IsWindows() && (IsWindowsReservedDevice(path) || IsWindowsPipePath(path)))
            {
                if (IsWindowsReservedDevice(path) || !IsWindowsRegularFile(path))
                {
                    throw KvxException.NotAFile(path);
                }
            }

            // GetAttributes 是 stat / GetFileAttributes，不打开 FIFO。
            // 目录、缺失、权限、非法路径仍由下面的 catch 按原分类处理。
            // 设备与命名管道上它可能抛 IOException；那种失败要先让句柄探测定性，不能直接当成权限不足。
            Exception? metadataError = null;
            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    throw KvxException.NotAFile(path);
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                metadataError = ex;
            }
            catch (IOException) when (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            {
                throw KvxException.InvalidPath($"invalid path: '{path}'");
            }
            catch (IOException ex)
            {
                metadataError = ex;
            }

            bool regular;
            try
            {
                // 「不是目录」不等于普通文件。确认之后才读内容。
                regular = IsRegularFile(path);
            }
            catch (Exception ex) when (metadataError is not null && ex is not KvxException)
            {
                throw metadataError;
            }

            if (!regular)
            {
                throw KvxException.NotAFile(path);
            }

            if (metadataError is not null)
            {
                throw metadataError;
            }

            using FileStream input = OpenVerifiedFile(path);
            using var bytes = new MemoryStream();
            input.CopyTo(bytes);
            return bytes.ToArray();
        }
        catch (KvxException)
        {
            throw;
        }
        catch (ArgumentException)
        {
            throw KvxException.InvalidPath($"invalid path: '{path}'");
        }
        catch (FileNotFoundException)
        {
            throw KvxException.NotFound(path);
        }
        catch (DirectoryNotFoundException)
        {
            throw KvxException.NotFound(path);
        }
        catch (UnauthorizedAccessException)
        {
            throw KvxException.PermissionDenied(path);
        }
        catch (IOException) when (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            // 非法路径字符随当前平台（Unix 上 '|' 可以是文件名）。语法错误不是权限不足。
            throw KvxException.InvalidPath($"invalid path: '{path}'");
        }
        catch (IOException)
        {
            throw KvxException.PermissionDenied(path);
        }
    }

    /// <summary>
    /// 打开前确认路径是普通文件。Windows 用属性句柄（不列父目录）；Linux 只做一次跟随链接的 stat。
    /// 失败时抛出与 <see cref="File.GetAttributes"/> 同类的异常，交给 <see cref="ReadFile"/> 原分类。
    /// </summary>
    private static bool IsRegularFile(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return IsWindowsRegularFile(path);
        }

        return IsUnixRegularFile(path);
    }

    /// <summary>
    /// CreateFileW 只请求 FILE_READ_ATTRIBUTES，因此父目录拒绝列目录（RD）时仍能看文件本身。
    /// FindFirstFile 需要父目录列目录权限，会把这种可读文件误报成权限不足。
    /// 命名管道、NUL/CON 等由 GetFileType 拒绝；目录由句柄属性拒绝。确认之后才 ReadAllBytes。
    /// </summary>
    /// <summary>Win32 保留设备名（含 CON.txt 这类带扩展名的形式）不是普通文件。</summary>
    private static bool IsWindowsReservedDevice(string path)
    {
        string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (name.Length == 0)
        {
            return false;
        }

        int dot = name.IndexOf('.');
        string stem = dot > 0 ? name[..dot] : name;
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return stem.Length == 4
            && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
            && stem[3] is >= '1' and <= '9';
    }

    private static bool IsWindowsPipePath(string path)
        => path.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(@"\\?\pipe\", StringComparison.OrdinalIgnoreCase);

    private static bool IsWindowsRegularFile(string path)
    {
        using SafeFileHandle handle = OpenWindowsAttributes(path);
        uint kind = GetFileType(handle) & ~FileTypeRemote;
        if (kind != FileTypeDisk)
        {
            return false;
        }

        if (!GetFileInformationByHandle(handle, out ByHandleFileInformation info))
        {
            throw Win32ToIoException(Marshal.GetLastPInvokeError());
        }

        uint attributes = info.FileAttributes;
        return (attributes & FileAttributeDirectory) == 0 && (attributes & FileAttributeDevice) == 0;
    }

    private static SafeFileHandle OpenWindowsAttributes(string path)
    {
        // GetFullPath 把 / 收成 \。GetAttributes 已成功，这里的非法路径会同样抛 ArgumentException。
        string full = Path.GetFullPath(path);
        if (TryCreateAttributesHandle(full, out SafeFileHandle? handle, out int error))
        {
            return handle!;
        }

        string extended = ToExtendedWin32Path(full);
        if (!string.Equals(extended, full, StringComparison.Ordinal)
            && TryCreateAttributesHandle(extended, out handle, out error))
        {
            return handle!;
        }

        // 路径已经是命名管道，但实例被占满。这不是权限不足。
        if (error == ErrorPipeBusy)
        {
            throw KvxException.NotAFile(path);
        }

        throw Win32ToIoException(error);
    }

    private static bool TryCreateAttributesHandle(string path, out SafeFileHandle? handle, out int error)
    {
        SafeFileHandle opened = CreateFileW(
            path,
            FileReadAttributes,
            FileShareAll,
            IntPtr.Zero,
            OpenExisting,
            FileFlagBackupSemantics,
            IntPtr.Zero);
        if (!opened.IsInvalid)
        {
            handle = opened;
            error = 0;
            return true;
        }

        error = Marshal.GetLastPInvokeError();
        opened.Dispose();
        handle = null;
        return false;
    }

    private static string ToExtendedWin32Path(string path)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (ArgumentException)
        {
            return path;
        }

        if (full.StartsWith(@"\\?\", StringComparison.Ordinal) || full.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return full;
        }

        if (full.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return @"\\?\UNC\" + full[2..];
        }

        return @"\\?\" + full;
    }

    private static Exception Win32ToIoException(int error) => error switch
    {
        ErrorFileNotFound => new FileNotFoundException(),
        ErrorPathNotFound => new DirectoryNotFoundException(),
        ErrorAccessDenied => new UnauthorizedAccessException(),
        ErrorInvalidName or ErrorBadPathName or ErrorFilenameExcedRange => new ArgumentException("invalid path"),
        _ => new IOException($"file type probe failed: {error}"),
    };

    private static bool IsUnixRegularFile(string path)
    {
        // Linux：跟随链接的一次 stat/statx 即可。FIFO 与指向 FIFO 的链接都会落到非普通类型，不必先 lstat。
        if (OperatingSystem.IsLinux())
        {
            return UnixFileTypeOrThrow(path, follow: true) == UnixRegular;
        }

        uint direct = UnixFileTypeOrThrow(path, follow: false);
        if (direct == UnixRegular)
        {
            return true;
        }

        if (direct != UnixSymlink)
        {
            return false;
        }

        return UnixFileTypeOrThrow(path, follow: true) == UnixRegular;
    }

    private static uint UnixFileTypeOrThrow(string path, bool follow)
    {
        if (OperatingSystem.IsLinux())
        {
            try
            {
                if (TryStatx(path, follow, out uint type, out int errno))
                {
                    return type;
                }

                if (errno != UnixEnosys)
                {
                    throw ErrnoToIoException(errno);
                }
            }
            catch (EntryPointNotFoundException)
            {
                // 旧 libc 没有 statx，改用 stat / lstat。
            }
            catch (DllNotFoundException ex)
            {
                throw new IOException("file type probe failed", ex);
            }
        }

        return StatFileTypeOrThrow(path, follow);
    }

    /// <summary>
    /// Linux statx 的 stx_mode 在 UAPI 偏移 28（各架构相同）。只读这一字段，缓冲区留足内核写入。
    /// </summary>
    private static bool TryStatx(string path, bool follow, out uint type, out int errno)
    {
        type = 0;
        errno = 0;
        IntPtr buffer = Marshal.AllocHGlobal(StatBufferBytes);
        try
        {
            int flags = follow ? 0 : AtSymlinkNofollow;
            int rc = Statx(AtFdcwd, path, flags, StatxType, buffer);
            if (rc != 0)
            {
                errno = Marshal.GetLastPInvokeError();
                return false;
            }

            uint mask = unchecked((uint)Marshal.ReadInt32(buffer, 0));
            if ((mask & StatxType) == 0)
            {
                errno = UnixEnosys;
                return false;
            }

            uint mode = unchecked((ushort)Marshal.ReadInt16(buffer, 28));
            type = mode & UnixTypeMask;
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static uint StatFileTypeOrThrow(string path, bool follow)
    {
        (int offset, int width) = UnixModeField();
        IntPtr buffer = Marshal.AllocHGlobal(StatBufferBytes);
        try
        {
            int rc = follow ? Stat(path, buffer) : LStat(path, buffer);
            if (rc != 0)
            {
                throw ErrnoToIoException(Marshal.GetLastPInvokeError());
            }

            uint mode = width == 2
                ? unchecked((ushort)Marshal.ReadInt16(buffer, offset))
                : unchecked((uint)Marshal.ReadInt32(buffer, offset));
            return mode & UnixTypeMask;
        }
        catch (DllNotFoundException ex)
        {
            throw new IOException("file type probe failed", ex);
        }
        catch (EntryPointNotFoundException ex)
        {
            throw new IOException("file type probe failed", ex);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>
    /// macOS st_mode 在偏移 4（uint16，st_ino 仍在偏移 8）。
    /// Linux arm/arm64 的 glibc stat 中 st_mode 在偏移 16；x86/x64 在偏移 24。statx 成功时不会走到这里。
    /// </summary>
    private static (int Offset, int Width) UnixModeField()
    {
        if (OperatingSystem.IsMacOS())
        {
            return (4, 2);
        }

        return RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64
            ? (16, 4)
            : (24, 4);
    }

    private static Exception ErrnoToIoException(int errno)
    {
        // ENOENT / ENOTDIR、EPERM / EACCES、EINVAL 在 Linux 与 macOS 上数值相同。
        if (errno is 2 or 20)
        {
            return new FileNotFoundException();
        }

        if (errno is 1 or 13)
        {
            return new UnauthorizedAccessException();
        }

        if (errno == 22 || (OperatingSystem.IsLinux() && errno == 36) || (OperatingSystem.IsMacOS() && errno == 63))
        {
            return new ArgumentException("invalid path");
        }

        return new IOException($"file type probe failed: {errno}");
    }

    private const int StatBufferBytes = 1024;
    private const uint FileReadAttributes = 0x80;
    private const uint FileShareAll = 0x00000007;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileTypeDisk = 0x0001;
    private const uint FileTypeRemote = 0x8000;
    private const int AtFdcwd = -100;
    private const int AtSymlinkNofollow = 0x100;
    private const uint StatxType = 0x1;
    private const int UnixEnosys = 38;
    private const uint UnixTypeMask = 0xF000;
    private const uint UnixRegular = 0x8000;
    private const uint UnixSymlink = 0xA000;
    private const uint FileAttributeDirectory = 0x10;
    private const uint FileAttributeDevice = 0x40;
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;
    private const int ErrorPipeBusy = 231;
    private const int ErrorInvalidName = 123;
    private const int ErrorBadPathName = 161;
    private const int ErrorFilenameExcedRange = 206;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileType", SetLastError = true)]
    private static partial uint GetFileType(SafeFileHandle file);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation info);

    /// <summary>BY_HANDLE_FILE_INFORMATION。只读取 FileAttributes，其余字段占位以保持布局。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Statx(int dirFd, string path, int flags, uint mask, IntPtr buffer);

    [LibraryImport("libc", EntryPoint = "stat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Stat(string path, IntPtr buffer);

    [LibraryImport("libc", EntryPoint = "lstat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int LStat(string path, IntPtr buffer);

    private static ReadOnlySpan<byte> StripBom(byte[] utf8)
    {
        if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
        {
            return utf8.AsSpan(3);
        }

        return utf8;
    }
}
