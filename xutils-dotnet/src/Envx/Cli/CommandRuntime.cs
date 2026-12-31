using System.CommandLine;
using System.CommandLine.Parsing;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Text;
using Microsoft.Win32.SafeHandles;
using XUtils.Cli;

namespace Envx;

/// <summary>
/// 命令运行骨架：读指定目标环境块、KEY=VALUE 文件，或在 --file 精确为 - 时读原始 stdin。
/// 可选列出全部或拆分 PATH 类值、双轨输出与异常映射（conventions §3）。
/// 装配由 Cli/Commands/RootCommand 负责，执行编排收敛到本类。环境块、读文件、读 stdin 与 Directory.Exists 是 I/O。
/// </summary>
internal static partial class CommandRuntime
{
    internal const string FileTarget = "file";

    /// <summary>执行一次查询或列出并写出人类轨或 envelope；返回进程退出码。</summary>
    internal static int Execute(
        ParseResult parseResult,
        GlobalOptions globals,
        Argument<string[]> nameArgument)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        // 仅解析器识别的 -- 之后才是字面名称。末尾的 -- 不能改变前面名称的含义。
        int literalCount = parseResult.Tokens.SkipWhile(token => token.Type != TokenType.DoubleDash).Skip(1).Count();
        try
        {
            if (ctx.FilePath is not null && ctx.TargetSpecified)
            {
                throw EnvxException.Usage("--file cannot be combined with --target");
            }

            string[] names = parseResult.GetValue(nameArgument) ?? [];
            bool check = parseResult.GetResult(globals.Check) is { Implicit: false };
            bool nonEmpty = parseResult.GetResult(globals.NonEmpty) is { Implicit: false };
            if (nonEmpty && !check)
                throw EnvxException.Usage("--non-empty 需要与 --check 同用");
            bool fromList = parseResult.GetResult(globals.NamesFrom) is { Implicit: false };
            bool reveal = parseResult.GetValue(globals.Reveal);
            if (reveal && (check || fromList || ctx.Split || names.Length != 0))
                throw EnvxException.Usage("--reveal 仅用于列出全部变量，不能与名称、--check、--names-from 或 --split 同用");
            if (fromList)
            {
                if (!check || names.Length != 0 || ctx.TargetSpecified || ctx.FilePath is not null ||
                    parseResult.GetResult(globals.Split) is { Implicit: false } ||
                    parseResult.GetResult(globals.NamesFrom) is OptionResult { IdentifierTokenCount: > 1 })
                    throw EnvxException.Usage("--names-from 只能与 --check 一起检查当前进程，不能混用位置名称、--target、--file 或 --split");
                string? input = parseResult.GetValue(globals.NamesFrom);
                if (string.IsNullOrWhiteSpace(input)) throw EnvxException.InvalidPath("名称清单路径为空");
                names = EnvNameList.Parse(input == "-" ? ReadNamesStdin() : ReadTextFile(input, nameList: true));
            }
            else if (check)
            {
                if (parseResult.GetResult(globals.Split) is { Implicit: false } || names.Length == 0)
                    throw EnvxException.Usage("--check 至少需要一个名字，且不能与 --split 同用");
                for (int i = 0; i < names.Length; i++)
                    ValidateQuery(ctx, names[i], i >= names.Length - literalCount);
            }

            string? name = names.FirstOrDefault();
            // 只有参数与 "-" Ordinal 相等才读 stdin。./- 仍走普通文件，错误优先级不提前。
            bool stdin = string.Equals(ctx.FilePath, "-", StringComparison.Ordinal);
            if (stdin && !check)
            {
                ValidateQuery(ctx, name, literalCount > 0);
            }

            Dictionary<string, string>? fileMap = null;
            string targetToken;
            string? filePath = ctx.FilePath;
            EnvironmentVariableTarget bclTarget = EnvironmentVariableTarget.Process;
            if (filePath is not null)
            {
                if (string.IsNullOrWhiteSpace(filePath))
                {
                    throw EnvxException.InvalidPath("file path is empty");
                }

                fileMap = stdin ? ReadStdin() : EnvFileParser.Parse(ReadTextFile(filePath, nameList: false));
                targetToken = FileTarget;
            }
            else
            {
                string? parsedTarget = EnvTarget.Parse(ctx.Target);
                if (parsedTarget is null)
                {
                    throw EnvxException.InvalidTarget($"unknown target '{ctx.Target}'");
                }

                EnvTarget.EnsureSupported(parsedTarget);
                bclTarget = EnvTarget.ToBcl(parsedTarget);
                targetToken = parsedTarget;
            }

            if (check)
            {
                var comparer = fileMap is null && OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
                var states = new Dictionary<string, string>(comparer);
                var checks = new EnvCheck[names.Length];
                for (int i = 0; i < names.Length; i++)
                {
                    string requested = names[i];
                    if (!states.TryGetValue(requested, out string? state))
                    {
                        string? raw = fileMap is null
                            ? ReadVariable(requested, bclTarget, targetToken)
                            : fileMap.GetValueOrDefault(requested);
                        state = EnvCheck.StateOf(raw);
                        states.Add(requested, state);
                    }
                    checks[i] = EnvCheck.For(requested, state, nonEmpty);
                }
                var checkedNames = new EnvCheckReport(targetToken, filePath, nonEmpty, checks,
                    fromList ? EnvCheckSummary.Count(checks) : null);
                if (ctx.Json) Console.WriteLine(JsonOut.CheckEnvelope(checkedNames));
                else Console.Write(checkedNames.ToHumanText(ctx.Quiet, ctx.Verbose > 0));
                return checkedNames.Passed ? ExitCodes.Ok : ExitCodes.ResultNo;
            }

            if (!stdin)
            {
                ValidateQuery(ctx, name, literalCount > 0);
            }

            if (name is null)
            {
                EnvListReport listed = fileMap is null
                    ? ReadAll(bclTarget, targetToken, reveal)
                    : ListFile(fileMap, filePath!, reveal);
                WriteList(ctx, listed);
                return ExitCodes.Ok;
            }

            string? value = fileMap is null
                ? ReadVariable(name, bclTarget, targetToken)
                : fileMap.TryGetValue(name, out string? fileValue) ? fileValue : null;
            bool exists = value is not null;
            IReadOnlyList<EnvEntry>? entries = null;
            if (ctx.Split && exists)
            {
                entries = SplitEntries(value!);
            }

            var report = new EnvReport(name, exists, value, targetToken, fileMap is null ? null : filePath, ctx.Split, entries);
            WriteResult(ctx, report);
            return exists ? ExitCodes.Ok : ExitCodes.ResultNo;
        }
        catch (EnvxException e)
        {
            return Fail(ctx, e);
        }
    }

    /// <summary>
    /// 校验名称与 <c>--split</c>。stdin 必须在读取前调用，避免打开的管道卡住用法错误。
    /// 普通文件与环境块仍在打开之后调用，缺文件等既有错误优先于名称错误。
    /// </summary>
    private static void ValidateQuery(RunContext ctx, string? name, bool literalName)
    {
        if (name is null)
        {
            if (ctx.Split)
            {
                throw EnvxException.Usage("--split requires a variable name");
            }

            return;
        }

        if (name == "-" && (!literalName || ctx.FilePath is null))
        {
            throw EnvxException.InvalidName("单独的 - 仅可作为配置键查询，请在 --file 的路径后写 -- -");
        }

        if (!literalName && name.StartsWith('-'))
        {
            throw EnvxException.Usage(name.Contains('=') ? "unknown option" : $"unknown option '{name}'");
        }

        string? invalid = EnvName.InvalidReason(name);
        if (invalid is not null)
        {
            throw EnvxException.InvalidName(invalid);
        }
    }

    /// <summary>
    /// 从标准输入读至 EOF 再解析。重定向保留原始字节，真实Windows控制台按Unicode读取。
    /// 流失败为 <c>io_error</c>，不解析已读到的部分字节。
    /// </summary>
    private static Dictionary<string, string> ReadStdin()
    {
        try
        {
            if (OperatingSystem.IsWindows() && !Console.IsInputRedirected)
            {
                // 真实CONIN$没有UTF8字节协议：先按Unicode读取；严格编码后复用同一BOM/UTF8/行解析流程。
                using var bytes = new MemoryStream(Utf8Strict.GetBytes(Console.In.ReadToEnd()), writable: false);
                return ParseStdin(bytes);
            }
            return ParseStdin(Console.OpenStandardInput());
        }
        catch (EncoderFallbackException)
        {
            throw EnvxException.InvalidEncoding("invalid Unicode input");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            throw EnvxException.IoError("failed to read stdin");
        }
    }

    private static string ReadNamesStdin()
    {
        try
        {
            if (!OperatingSystem.IsWindows() || Console.IsInputRedirected)
                return ReadNamesStream(Console.OpenStandardInput());

            // Windows 终端返回 UTF-16。编码器要跨块保留可能被拆开的代理对。
            using var output = new MemoryStream();
            using (var writer = new StreamWriter(output, Utf8Strict, 4096, leaveOpen: true))
            {
                char[] chars = new char[4096];
                int count;
                while ((count = Console.In.Read(chars, 0, chars.Length)) != 0)
                {
                    writer.Write(chars, 0, count);
                    if (output.Length > EnvNameList.MaxBytes) throw NameListTooLarge();
                }
            }
            if (output.Length > EnvNameList.MaxBytes) throw NameListTooLarge();
            return DecodeUtf8(output.ToArray());
        }
        catch (EncoderFallbackException)
        {
            throw EnvxException.InvalidEncoding("名称清单含无效 Unicode 字符");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            throw EnvxException.IoError("无法从标准输入读取名称清单");
        }
    }

    private static EnvxException NameListTooLarge()
        => EnvxException.InvalidInput("名称清单不能超过 1 MiB");

    // 同一打开句柄上至多读取上限再加一个字节，也适用于管道和读取期间增长的文件。
    internal static string ReadNamesStream(Stream input)
    {
        using var bytes = new MemoryStream();
        byte[] chunk = new byte[8192];
        while (true)
        {
            int remaining = EnvNameList.MaxBytes - (int)bytes.Length;
            int read = input.Read(chunk, 0, Math.Min(chunk.Length, remaining + 1));
            if (read == 0) return DecodeUtf8(bytes.ToArray());
            if (read > remaining) throw NameListTooLarge();
            bytes.Write(chunk, 0, read);
        }
    }

    /// <summary>读完整份原始流并解析。I/O 失败不返回部分映射。</summary>
    internal static Dictionary<string, string> ParseStdin(Stream input)
    {
        byte[] bytes;
        try
        {
            using var buffer = new MemoryStream();
            input.CopyTo(buffer);
            bytes = buffer.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // 固定诊断，不附带异常原文或已读字节，避免把正文带出去。
            throw EnvxException.IoError("failed to read stdin");
        }

        return EnvFileParser.Parse(DecodeUtf8(bytes));
    }

    /// <summary>读指定目标环境块。返回 null 表示未设置；空字符串表示已设置且值为空。</summary>
    private static string? ReadVariable(string name, EnvironmentVariableTarget target, string token)
    {
        try
        {
            return Environment.GetEnvironmentVariable(name, target);
        }
        catch (ArgumentException)
        {
            throw EnvxException.InvalidName("name is invalid");
        }
        catch (PlatformNotSupportedException)
        {
            throw EnvxException.UnsupportedTarget($"target '{token}' is not supported on this OS");
        }
    }

    /// <summary>枚举指定目标环境块全部变量，按名字 Ordinal 排序。环境块是 I/O。</summary>
    private static EnvListReport ReadAll(EnvironmentVariableTarget target, string token, bool reveal)
    {
        System.Collections.IDictionary vars;
        try
        {
            vars = Environment.GetEnvironmentVariables(target);
        }
        catch (PlatformNotSupportedException)
        {
            throw EnvxException.UnsupportedTarget($"target '{token}' is not supported on this OS");
        }

        var list = new List<EnvVariable>(vars.Count);
        foreach (System.Collections.DictionaryEntry entry in vars)
        {
            string key = (string)entry.Key!;
            list.Add(new EnvVariable(key, reveal ? entry.Value as string ?? "" : null));
        }

        list.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return new EnvListReport(token, File: null, list);
    }

    /// <summary>
    /// 严格 UTF-8 解码器。非法或截断字节抛 <see cref="DecoderFallbackException"/>，不带 BOM 前缀。
    /// 读取走字节，避免 StreamReader 按 UTF-16/UTF-32 BOM 改判编码。
    /// </summary>
    private static readonly UTF8Encoding Utf8Strict =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Win32 <c>ERROR_INVALID_NAME</c>（123）的 HRESULT。
    /// Windows 对 <c>|</c> 等非法文件名抛 <see cref="IOException"/>，不是 <see cref="ArgumentException"/>。
    /// Unix 上该字符可以是合法文件名，不会返回这个码，因此不能按字符本身拒绝。
    /// </summary>
    private const int HResultInvalidName = unchecked((int)0x8007007B);

    /// <summary>
    /// 打开并读取配置或名称清单。读取时只使用已经核定类型的句柄。
    /// 目录、FIFO、设备、socket 及指向它们的链接在读取正文之前拒绝；实际读取句柄再次核定类型。
    /// </summary>
    private static string ReadTextFile(string path, bool nameList)
    {
        string label = nameList ? "--names-from" : path;
        byte[] bytes;
        try
        {
            // GetAttributes 对 Unix FIFO 返回 Normal，不能据此打开。
            if (!IsRegularFile(path))
            {
                throw EnvxException.NotFound($"file not found: {label}");
            }

            // 路径探测只维持既有错误优先级；实际读取句柄必须再次核定类型且不能重新按路径打开。
            using Stream input = OpenRegularReadStream(path);
            if (nameList) return ReadNamesStream(input);
            using var buffer = new MemoryStream();
            input.CopyTo(buffer);
            bytes = buffer.ToArray();
        }
        catch (EnvxException e) when (nameList && e.Code == "not_found")
        {
            throw EnvxException.NotFound("找不到普通名称清单文件");
        }
        catch (ArgumentException)
        {
            throw EnvxException.InvalidPath($"invalid path: {label}");
        }
        catch (NotSupportedException)
        {
            throw EnvxException.InvalidPath($"invalid path: {label}");
        }
        catch (PathTooLongException)
        {
            throw EnvxException.InvalidPath($"invalid path: {label}");
        }
        catch (UnauthorizedAccessException)
        {
            throw EnvxException.PermissionDenied($"permission denied: {label}");
        }
        catch (FileNotFoundException)
        {
            throw EnvxException.NotFound($"file not found: {label}");
        }
        catch (DirectoryNotFoundException)
        {
            throw EnvxException.NotFound($"file not found: {label}");
        }
        catch (IOException ex) when (ex.HResult == HResultInvalidName)
        {
            throw EnvxException.InvalidPath($"invalid path: {label}");
        }
        catch (IOException)
        {
            // 能走到这里说明不是「不存在」，也不是非法文件名。
            // 拒绝访问或共享冲突都算读不了，不能再报 not_found，也不能改判成输入错误。
            // 诊断不附带异常原文，避免把路径以外的系统文本带出去。
            throw EnvxException.PermissionDenied($"permission denied: {label}");
        }

        return DecodeUtf8(bytes);
    }

    /// <summary>剥离 UTF-8 BOM 后严格解码。坏字节不替换，也不改判为 UTF-16/UTF-32。</summary>
    private static string DecodeUtf8(byte[] bytes)
    {
        ReadOnlySpan<byte> payload = bytes;
        if (payload.Length >= 3 && payload[0] == 0xEF && payload[1] == 0xBB && payload[2] == 0xBF)
        {
            payload = payload[3..];
        }

        try
        {
            return Utf8Strict.GetString(payload);
        }
        catch (DecoderFallbackException)
        {
            // 诊断不含文件正文，避免把坏字节或替换字符写出去。
            throw EnvxException.InvalidEncoding("invalid UTF-8 encoding");
        }
    }

    /// <summary>把文件解析表编成列出报告，按名字 Ordinal 排序。</summary>
    private static EnvListReport ListFile(Dictionary<string, string> map, string path, bool reveal)
    {
        var list = new List<EnvVariable>(map.Count);
        foreach (KeyValuePair<string, string> pair in map)
        {
            list.Add(new EnvVariable(pair.Key, reveal ? pair.Value : null));
        }

        list.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return new EnvListReport(FileTarget, path, list);
    }

    /// <summary>
    /// 拆分已设置的值并探测每个目录是否存在。探测失败按 missing，不改退出码。
    /// </summary>
    private static IReadOnlyList<EnvEntry> SplitEntries(string value)
    {
        bool isWindows = OperatingSystem.IsWindows();
        IReadOnlyList<string> tokens = PathLikeSplit.Tokenize(value, isWindows);
        IReadOnlyList<int?> duplicates = PathLikeSplit.DuplicateOf(tokens, isWindows);
        var entries = new EnvEntry[tokens.Count];
        for (int i = 0; i < tokens.Count; i++)
        {
            entries[i] = new EnvEntry(i + 1, tokens[i], Missing: !DirectoryExists(tokens[i]), duplicates[i]);
        }

        return entries;
    }

    private static bool DirectoryExists(string path)
    {
        try
        {
            return Directory.Exists(path);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void WriteResult(RunContext ctx, EnvReport report)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope(report));
            return;
        }

        Console.Write(ctx.Quiet
            ? report.ToQuietText()
            : report.ToHumanBlock(ctx.Color, verbose: ctx.Verbose >= 1));
    }

    private static void WriteList(RunContext ctx, EnvListReport report)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.ListEnvelope(report));
            return;
        }

        Console.Write(report.ToHumanText(ctx.Quiet));
    }

    private static int Fail(RunContext ctx, EnvxException e)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.FailEnvelope(e));
        }
        else
        {
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {DisplayText.Escape(e.Message)}");
            Console.Error.WriteLine(e.Code switch
            {
                "usage" => "用 envx --help 检查变量名和各选项的组合。",
                "invalid_input" => "请缩短名称或将名称清单分批检查。",
                "invalid_name" => "请提供一个不含 = 或 NUL 的非空变量名；减号名称放在 -- 之后。",
                "invalid_target" or "unsupported_target" => "--target 只接受 process、user、machine；后两项仅 Windows 可用。",
                "invalid_line" => "请检查指定行的 KEY=VALUE 格式；不支持 export 前缀。",
                "invalid_encoding" => "请使用 UTF-8 输入。请检查是否有 UTF-16、坏字节或截断序列。",
                "invalid_path" or "not_found" => "请确认 --file 或 --names-from 指向普通文件，也可用 - 从标准输入读取。",
                "permission_denied" => "请检查文件的读取权限与共享占用。",
                "io_error" => "请确认输入来源可继续读取。未返回部分结果。",
                _ => "用 envx --help 查看查询用法。",
            });
        }

        return e.ExitCode;
    }

    /// <summary>
    /// 打开前确认路径是普通文件。Windows 用属性句柄（不列父目录）；Unix 用跟随链接的 statx/stat。
    /// 失败时抛出与 <see cref="File.GetAttributes"/> 同类的异常，交给 <see cref="ReadTextFile"/> 分类。
    /// </summary>
    private static bool IsRegularFile(string path)
    {
        // BCL 在打开前拒绝内嵌 NUL。原生 stat / CreateFileW 会在 NUL 处截断，把非法路径看成另一个文件。
        if (path.Contains('\0'))
        {
            throw new ArgumentException("invalid path");
        }

        if (OperatingSystem.IsWindows())
        {
            return IsWindowsRegularFile(path);
        }

        return IsUnixRegularFile(path);
    }

    /// <summary>
    /// CreateFileW 只请求 FILE_READ_ATTRIBUTES。命名管道、NUL/CON 等由 GetFileType 拒绝。
    /// 目录仍是 disk 类型，靠句柄属性拒绝。
    /// </summary>
    private static bool IsWindowsRegularFile(string path)
    {
        using SafeFileHandle handle = OpenWindowsAttributes(path);
        return IsWindowsRegularHandle(handle);
    }

    private static bool IsWindowsRegularHandle(SafeFileHandle handle)
    {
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

    private static SafeFileHandle OpenWindowsAttributes(string path) => OpenWindowsFile(path, FileReadAttributes);

    private static SafeFileHandle OpenWindowsFile(string path, uint desiredAccess)
    {
        string full = Path.GetFullPath(path);
        if (TryCreateFileHandle(full, desiredAccess, out SafeFileHandle? handle, out int error))
        {
            return handle!;
        }

        string extended = ToExtendedWin32Path(full);
        if (!string.Equals(extended, full, StringComparison.Ordinal)
            && TryCreateFileHandle(extended, desiredAccess, out handle, out error))
        {
            return handle!;
        }

        // 路径已经是命名管道，但实例被占满。这不是权限不足。
        if (error == ErrorPipeBusy)
        {
            throw EnvxException.NotFound($"file not found: {path}");
        }

        throw Win32ToIoException(error);
    }

    private static bool TryCreateFileHandle(string path, uint desiredAccess, out SafeFileHandle? handle, out int error)
    {
        SafeFileHandle opened = CreateFileW(
            path,
            desiredAccess,
            desiredAccess == GenericRead ? FileShareReadDelete : FileShareAll,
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
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return path;
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return @"\\?\UNC\" + path[2..];
        }

        return @"\\?\" + path;
    }

    /// <summary>先核定所打开句柄的类型，再交给FileStream；Unix打开FIFO不会等待写端。</summary>
    internal static Stream OpenRegularReadStream(string path)
    {
        if (path.Contains('\0')) throw new ArgumentException("invalid path");
        SafeFileHandle handle;
        if (OperatingSystem.IsWindows())
        {
            handle = OpenWindowsFile(path, GenericRead);
        }
        else
        {
            // Linux/macOS常量来自各自fcntl.h；只读普通文件不受O_NONBLOCK影响。
            int flags = OperatingSystem.IsMacOS() ? 0x4 | 0x1000000 : 0x800 | 0x80000;
            int fd;
            do { fd = UnixOpen(path, flags); } while (fd < 0 && Marshal.GetLastPInvokeError() == 4);
            if (fd < 0) throw ErrnoToIoException(Marshal.GetLastPInvokeError());
            handle = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
        }

        try
        {
            bool regular = OperatingSystem.IsWindows()
                ? IsWindowsRegularHandle(handle)
                : UnixHandleFileTypeOrThrow(handle) == UnixRegular;
            if (!regular) throw EnvxException.NotFound($"file not found: {path}");
            if (!OperatingSystem.IsWindows()) LockUnixReadHandle(handle);
            return new FileStream(handle, FileAccess.Read);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>保持.NET FileShare.Read在Unix上的共享建议锁：只把锁冲突视为失败。</summary>
    private static void LockUnixReadHandle(SafeFileHandle handle)
    {
        bool disabled = AppContext.TryGetSwitch("System.IO.DisableFileLocking", out bool setting)
            ? setting
            : Environment.GetEnvironmentVariable("DOTNET_SYSTEM_IO_DISABLEFILELOCKING") is string value
                && (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));
        if (disabled) return;
        int rc;
        do { rc = FLock(handle.DangerousGetHandle().ToInt32(), 1 | 4); }
        while (rc < 0 && Marshal.GetLastPInvokeError() == 4);
        int wouldBlock = OperatingSystem.IsMacOS() ? 35 : 11;
        if (rc < 0 && Marshal.GetLastPInvokeError() == wouldBlock) throw new IOException("file is locked");
        // 与.NET一致：文件系统不支持建议锁等其他错误，不降低普通文件的可读性。
    }

    private static uint UnixHandleFileTypeOrThrow(SafeFileHandle handle)
    {
        int fd = handle.DangerousGetHandle().ToInt32();
        if (OperatingSystem.IsLinux())
        {
            try
            {
                if (TryStatx(string.Empty, follow: true, out uint type, out int errno, fd, AtEmptyPath)) return type;
                if (errno != UnixEnosys) throw ErrnoToIoException(errno);
            }
            catch (EntryPointNotFoundException) { }
        }

        (int offset, int width) = UnixModeField();
        IntPtr buffer = Marshal.AllocHGlobal(StatBufferBytes);
        try
        {
            if (FStat(fd, buffer) != 0) throw ErrnoToIoException(Marshal.GetLastPInvokeError());
            uint mode = width == 2 ? unchecked((ushort)Marshal.ReadInt16(buffer, offset)) : unchecked((uint)Marshal.ReadInt32(buffer, offset));
            return mode & UnixTypeMask;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static Exception Win32ToIoException(int error) => error switch
    {
        ErrorFileNotFound => new FileNotFoundException(),
        ErrorPathNotFound => new DirectoryNotFoundException(),
        ErrorAccessDenied => new UnauthorizedAccessException(),
        ErrorInvalidName or ErrorBadPathName or ErrorFilenameExcedRange => new ArgumentException("invalid path"),
        _ => new IOException($"file type probe failed: {error}"),
    };

    /// <summary>Unix：跟随链接的一次 statx，没有 statx 时改用 stat。FIFO 与指向 FIFO 的链接都不必打开。</summary>
    private static bool IsUnixRegularFile(string path)
        => UnixFileTypeOrThrow(path, follow: true) == UnixRegular;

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
                // 旧 libc 没有 statx，改用 stat。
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
    private static bool TryStatx(string path, bool follow, out uint type, out int errno, int directoryFd = AtFdcwd, int extraFlags = 0)
    {
        type = 0;
        errno = 0;
        IntPtr buffer = Marshal.AllocHGlobal(StatBufferBytes);
        try
        {
            int flags = (follow ? 0 : AtSymlinkNofollow) | extraFlags;
            int rc = Statx(directoryFd, path, flags, StatxType, buffer);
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
    /// macOS st_mode 在偏移 4（uint16）。Linux arm/arm64 的 glibc stat 中 st_mode 在偏移 16；x86/x64 在偏移 24。
    /// statx 成功时不会走到这里。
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
    private const uint GenericRead = 0x80000000;
    private const uint FileShareAll = 0x00000007;
    private const uint FileShareReadDelete = 0x00000005;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileTypeDisk = 0x0001;
    private const uint FileTypeRemote = 0x8000;
    private const int AtFdcwd = -100;
    private const int AtSymlinkNofollow = 0x100;
    private const int AtEmptyPath = 0x1000;
    private const uint StatxType = 0x1;
    private const int UnixEnosys = 38;
    private const uint UnixTypeMask = 0xF000;
    private const uint UnixRegular = 0x8000;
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

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int UnixOpen(string path, int flags);

    [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static partial int FStat(int fd, IntPtr buffer);

    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static partial int FLock(int fd, int operation);
}
