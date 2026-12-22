using System.Diagnostics;
using System.Text;
using Xunit.Abstractions;

namespace Gitrecent.Tests;

public class ChangeListTests(ITestOutputHelper output)
{
    [Fact]
    public void Changes_OnlyPathsMatchDetailedProjectionWithLessAllocation()
    {
        const int count = 12000;
        string[] paths = Enumerable.Range(0, count).Select(i => $"src/文件 {i:D5}.cs").ToArray();
        string input = string.Concat(paths.Reverse().Select(p => $"R090\0old/{p}\0{p}\0"));
        byte[] expected = Encoding.UTF8.GetBytes(string.Join('\0', paths) + '\0');

        // 保留原命令的明细解析与二次物化作对照，两侧都写入同一种内存输出。
        byte[] Project(bool light)
        {
            var parser = new NetChanges(true, "R", [".cs"], filesOnly: light);
            parser.Append(input);
            IEnumerable<string> selected;
            if (light) selected = parser.CompletePaths();
            else
            {
                FileItem[] files = parser.Complete().Select(c => new FileItem(c.Path, 1)).ToArray();
                selected = files.Select(f => f.Path);
            }
            using var stream = new MemoryStream(expected.Length);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
            foreach (string path in selected)
            {
                writer.Write(path);
                writer.Write('\0');
            }
            writer.Flush();
            return stream.ToArray();
        }

        long Measure(bool light)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            byte[] bytes = Project(light);
            var elapsed = Stopwatch.GetElapsedTime(start);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            output.WriteLine($"轻量={light}，{count} 路径，分配 {allocated} 字节，{elapsed.TotalMilliseconds:F3} ms，输出 {bytes.Length} 字节");
            Assert.Equal(expected, bytes);
            return allocated;
        }

        Assert.Equal(expected, Project(false));
        Assert.Equal(expected, Project(true));
        for (int i = 0; i < 5; i++)
        {
            long first = Measure(i % 2 != 0);
            long second = Measure(i % 2 == 0);
            Assert.True(i % 2 == 0 ? second < first : first < second);
        }
    }

    [Fact]
    public void OnlyPaths_SortDistinctAfterFilteringAndRejectIncompleteTail()
    {
        var parser = new NetChanges(true, "AR", [".cs"], filesOnly: true);
        parser.Append("A\0z.cs\0R100\0old\0a.cs\0M\0b.cs\0A\0z.cs\0A\0A.cs\0A\0b.md\0");
        Assert.Equal(["A.cs", "a.cs", "z.cs"], parser.CompletePaths());
        var broken = new NetChanges(true, "A", null, filesOnly: true);
        broken.Append("A\0good\0R100\0old\0");
        Assert.Throws<GitrecentException>(() => broken.CompletePaths());
    }
}
