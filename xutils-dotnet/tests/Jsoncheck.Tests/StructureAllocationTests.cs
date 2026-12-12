using System.Text.Json;
using Xunit.Abstractions;

namespace Jsoncheck.Tests;

public class StructureAllocationTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EqualStructures(bool wide)
    {
        var values = Enumerable.Range(0, 10000);
        string left = wide ? "{" + string.Join(",", values.Select(i => $"\"k{i}\":1")) + "}"
            : "[" + string.Join(",", values.Select(_ => "[[[[0]]]]")) + "]";
        string right = wide ? "{" + string.Join(",", values.Reverse().Select(i => $"\"k{i}\":2")) + "}"
            : left.Replace("0", "2", StringComparison.Ordinal);
        using var before = JsonDocument.Parse(left);
        using var after = JsonDocument.Parse(right);
        Assert.True(StructureDiff.Compare(before.RootElement, after.RootElement, "", []).Equal);
        long start = GC.GetAllocatedBytesForCurrentThread();
        var result = StructureDiff.Compare(before.RootElement, after.RootElement, "", []);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.True(result.Equal);
        Assert.Empty(result.Changes);
        output.WriteLine($"基准分配 宽对象={wide} 元素数=10000 比较器线程分配={allocated} 字节");
    }
}
