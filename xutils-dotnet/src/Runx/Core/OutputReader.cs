namespace Runx;

internal static class OutputReader
{
    internal static OutputSlice Read(string dir, string name, long offset, long? limit, Action<byte[], int>? destination)
    {
        return RunRecordStore.WithCaptures(dir, strict: true, (full, report, stdout, stderr) =>
        {
            Stream source = name == "stdout" ? stdout : stderr;
            long total = name == "stdout" ? report.StdoutBytes : report.StderrBytes;
            long available = Math.Max(0, total - offset);
            long count = Math.Min(available, limit ?? available);
            byte[] preview = [];
            if (count > 0)
            {
                source.Position = offset;
                if (destination is null)
                {
                    preview = new byte[checked((int)count)];
                    source.ReadExactly(preview);
                }
                else
                {
                    CopyRange(source, destination, count);
                }
            }
            return new OutputSlice(full, name, total, offset, count, count < available,
                Convert.ToBase64String(preview), System.Text.Encoding.UTF8.GetString(preview));
        });
    }

    internal static void CopyRange(Stream source, Action<byte[], int> destination, long count)
    {
        byte[] buffer = new byte[65536];
        while (count > 0)
        {
            int wanted = (int)Math.Min(count, buffer.Length);
            int read = source.Read(buffer, 0, wanted);
            if (read == 0) throw new EndOfStreamException();
            destination(buffer, read);
            count -= read;
        }
    }
}
