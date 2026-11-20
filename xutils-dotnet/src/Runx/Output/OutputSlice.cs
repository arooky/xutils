namespace Runx;

internal sealed record OutputSlice(string RecordDir, string Stream, long TotalBytes, long Offset,
    long Bytes, bool Truncated, string Base64, string Text)
{
    internal string Render(bool quiet)
    {
        string content = TailSegment.Escape(Text);
        if (quiet) return content;
        return $"{Stream} offset={Offset} bytes={Bytes} total={TotalBytes}\n{content}{(Truncated ? " [truncated]" : "")}\n";
    }
}

internal sealed record OutputEnvelope(string Tool, string Version, string Command, bool Ok, OutputSlice Result, ErrorDto? Error);
