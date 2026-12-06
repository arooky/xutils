using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

// 只接受本任务合成环境，不读用户配置；用于实际NativeAOT进程/输出协议及Git调用外部程序的观察。
string mode = Environment.GetEnvironmentVariable("GITWHY_PROBE_MODE") ?? "";
string? journal = Environment.GetEnvironmentVariable("GITWHY_PROBE_JOURNAL");
if (journal is null) return 2;
Write("started", null);
try
{
    if (mode == "gpg")
    {
        Output("synthetic-gpg-was-invoked\n");
        return 1;
    }
    if (mode == "child") { Thread.Sleep(45_000); return 0; }
    if (mode == "holding-child")
    {
        for (int i = 0; i < 180; i++)
        {
            NativeOutput.Error("holding-output-pipe\n");
            Thread.Sleep(250);
        }
        return 0;
    }
    if (mode == "hang")
    {
        int first = Console.OpenStandardInput().ReadByte();
        Write("stdin", first);
        // 显式stdin EOF同时令Windows以STARTF_USESTDHANDLES传入继承的双输出；NoWindow下不能依赖默认句柄初始化。
        var child = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
        child.Environment["GITWHY_PROBE_MODE"] = "child";
        using Process ownedChild = Process.Start(child)!;
        ownedChild.StandardInput.Close();
        Thread.Sleep(45_000);
        return 0;
    }

    int command = Array.FindIndex(args, value => value is "rev-parse" or "symbolic-ref" or "log" or "blame" or "ls-tree");
    if (command < 0) return 2;
    if (args[command] == "symbolic-ref") { Output("master\n"); return 0; }
    if (args[command] == "rev-parse")
    {
        if (args.Contains("--show-toplevel"))
        {
            int repoIndex = Array.IndexOf(args, "-C");
            if (mode == "pipe-hold")
            {
                var child = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
                child.Environment["GITWHY_PROBE_MODE"] = "holding-child";
                using Process ownedChild = Process.Start(child)!;
                ownedChild.StandardInput.Close();
            }
            Output(args[repoIndex + 1] + "\n");
        }
        else Output(new string(args[^1].StartsWith("right", StringComparison.Ordinal) ? 'b' : 'a', 40) + "\n");
        return 0;
    }
    if (args[command] == "ls-tree") { Output("100644 blob " + new string('a', 40) + "\tfile.txt\0"); return 0; }
    if (mode == "invalid-output")
    {
        Console.OpenStandardOutput().Write(new byte[] { 0xFF });
        return 0;
    }
    if (mode is "range-overflow" or "range-at-cap")
    {
        using Stream output = Console.OpenStandardOutput();
        using Stream error = NativeOutput.OpenError();
        byte[] block = Enumerable.Repeat((byte)'x', 128 * 1024).ToArray();
        byte[] header = Encoding.UTF8.GetBytes(new string('a', 40) + " 1 1 1\nauthor Probe\nauthor-mail <probe@example.invalid>\nauthor-time 1700000000\nauthor-tz +0000\nsummary cap-check\nfilename file.txt\n\tline\n");
        output.Write(header);
        int remaining = 64 * 1024 * 1024 - header.Length;
        while (remaining > 0)
        {
            int length = Math.Min(remaining, block.Length);
            error.Write(block, 0, length); remaining -= length;
        }
        if (mode == "range-overflow") error.WriteByte((byte)'x');
        return 0;
    }
    return 2;
}
catch (IOException)
{
    if (mode == "holding-child") Write("pipe-closed", null);
    return 1;
}

void Output(string text) => Console.OpenStandardOutput().Write(Encoding.UTF8.GetBytes(text));

void Write(string phase, int? first)
{
    var row = new ProbeRecord(Environment.ProcessId, mode, phase, args, first,
        Environment.GetEnvironmentVariable("GIT_TERMINAL_PROMPT"),
        Environment.GetEnvironmentVariable("GIT_OPTIONAL_LOCKS"),
        Environment.GetEnvironmentVariable("GCM_INTERACTIVE"),
        Environment.GetEnvironmentVariable("LC_ALL"));
    File.AppendAllText(journal, JsonSerializer.Serialize(row, ProbeJsonContext.Default.ProbeRecord) + "\n");
}

internal sealed record ProbeRecord(int Pid, string Mode, string Phase, string[] Args, int? StdinFirstByte,
    string? Prompt, string? OptionalLocks, string? GcmInteractive, string? Locale);
[JsonSerializable(typeof(ProbeRecord))]
internal sealed partial class ProbeJsonContext : JsonSerializerContext;
