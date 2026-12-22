using System.Text;
using System.Text.Json;

namespace Runx.Tests;

public partial class ShowTests
{
    [Theory]
    [InlineData("FF")]
    [InlineData("E4B8")]
    [InlineData("EDA080")]
    [InlineData("C080")]
    public void InvalidEncoding_StopsAllReaders(string hex)
    {
        using var pair = new RecordPair();
        pair.Save("before", 1);
        string dir = Path.Combine(pair.Root, "before");
        string path = Path.Combine(dir, "run.json");
        byte[] json = File.ReadAllBytes(path);
        int index = json.AsSpan().IndexOf("secret\""u8) + "secret"u8.Length;
        Assert.True(index > "secret"u8.Length);
        File.WriteAllBytes(path, [.. json[..index], .. Convert.FromHexString(hex), .. json[index..]]);
        foreach (var result in new[] {
            RunIn(pair.Root, "show", "before", "--json"),
            RunIn(pair.Root, "compare", "before", "before", "--byte-diff", "--text-diff", "--json") })
        {
            AssertInvalid(result);
            Assert.Empty(result.StdErr);
            Assert.DoesNotContain("secret", result.StdOut);
            Assert.Equal(JsonValueKind.Null, Envelope(result.StdOut).GetProperty("result").ValueKind);
        }
        var error = Assert.Throws<RunxException>(() => OutputReader.Read(dir, "stdout", 0, null,
            (_, _) => Assert.Fail("记录损坏时不得导出原字节")));
        Assert.Equal("invalid_record", error.Code);
        Assert.Equal(3, error.ExitCode);
        Assert.DoesNotContain("secret", error.Message);
    }

    [Fact]
    public void RecordEncoding_StrictEvenWithBomAndUnknownField()
    {
        using var pair = new RecordPair();
        pair.Save("before", 1);
        string dir = Path.Combine(pair.Root, "before");
        string path = Path.Combine(dir, "run.json");
        string json = File.ReadAllText(path);
        foreach (var (encoding, bad) in new (Encoding, byte[])[] {
            (Encoding.UTF8, [0xff]), (Encoding.Unicode, [0, 0xd8]),
            (Encoding.BigEndianUnicode, [0xd8, 0]), (Encoding.UTF32, [0, 0, 0x11, 0]),
            (new UTF32Encoding(true, true), [0, 0x11, 0, 0]) })
        {
            File.WriteAllBytes(path, [.. encoding.GetPreamble(), .. encoding.GetBytes("{\"extra\":\""),
                .. bad, .. encoding.GetBytes("\"," + json[1..])]);
            var error = Assert.Throws<RunxException>(() => RunRecordStore.Load(dir, null));
            Assert.Equal("invalid_record", error.Code);
        }

        File.WriteAllText(path, json.PadRight((int)RunRecord.MaxBytes - 3), Encoding.UTF8);
        Assert.Equal("secret", RunRecordStore.Load(dir, null).Command);
        File.AppendAllText(path, " ");
        Assert.Equal("invalid_record", Assert.Throws<RunxException>(() => RunRecordStore.Load(dir, null)).Code);
    }

    [Fact]
    public void RecordEncoding_AcceptsLiteralReplacementCharacterAndLegacyBoms()
    {
        using var pair = new RecordPair();
        pair.Save("before", 1);
        string path = Path.Combine(pair.Root, "before", "run.json");
        string json = File.ReadAllText(path).Replace("secret", "中\uFFFD😀");
        foreach (var encoding in new Encoding[] { new UTF8Encoding(false), Encoding.UTF8,
            Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF32, new UTF32Encoding(true, true) })
        {
            File.WriteAllText(path, json, encoding);
            Assert.Equal("中\uFFFD😀", RunRecordStore.Load(Path.GetDirectoryName(path)!, null).Command);
        }
    }
}
