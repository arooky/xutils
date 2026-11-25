using System.Text;
using Jsoncheck;

namespace Jsoncheck.Tests;

public class Utf8TextReaderStreamTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(255)]
    [InlineData(256)]
    [InlineData(257)]
    public void FragmentedUnicode_EncodesExactlyAcrossSurrogateBoundaries(int size)
    {
        string value = new string('中', 255) + "😀" + new string('文', 1534) + "😀\0\u001A\n";
        using var reader = new ChunkedReader(value, size);
        using var stream = new Utf8TextReaderStream(reader);
        using var output = new MemoryStream();
        stream.CopyTo(output);
        Assert.Equal(new UTF8Encoding(false, true).GetBytes(value), output.ToArray());
    }

    [Fact]
    public void FirstJsonlFrame_IsAvailableBeforeFurtherInputOrEof()
    {
        using var reader = new FirstRecordOnlyReader();
        using var stream = new Utf8TextReaderStream(reader);
        using IEnumerator<JsonlFrame> records = JsonlFramer.Read(stream).GetEnumerator();
        Assert.True(records.MoveNext());
        Assert.Equal("{\"ok\":true}", Encoding.UTF8.GetString(records.Current.Content));
        Assert.Equal(1, records.Current.RecordLine);
        Assert.Throws<IOException>(() => records.MoveNext());
    }

    [Fact]
    public void InvalidUtf16_IsNotSilentlyReplaced()
    {
        using var reader = new StringReader("\uD800");
        using var stream = new Utf8TextReaderStream(reader);
        using var output = new MemoryStream();
        Assert.Throws<EncoderFallbackException>(() => stream.CopyTo(output));
    }

    private sealed class ChunkedReader(string value, int size) : StringReader(value)
    {
        public override int Read(char[] buffer, int index, int count)
            => base.Read(buffer, index, Math.Min(size, count));
    }

    private sealed class FirstRecordOnlyReader : TextReader
    {
        private bool delivered;
        public override int Read(char[] buffer, int index, int count)
        {
            if (delivered) throw new IOException("首记录已可用，不应为它等待后续输入或EOF");
            delivered = true;
            const string value = "{\"ok\":true}\r\n";
            value.CopyTo(0, buffer, index, value.Length);
            return value.Length;
        }
    }
}
