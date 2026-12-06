// 受控git进程替身，仅验ArgumentList、安全边界与默认资源上限，不冒充真实Git。
using System;
using System.IO;
using System.Text;
using System.Threading;

internal static class Program
{
    private static readonly byte[] Header = Encoding.UTF8.GetBytes(new string('b',40)+"\0作者\0a@example.invalid\02026-01-01T23:30:00-05:00\0主题\n中文.md\n");
    private static int Main(string[] args)
    {
        string? trace=Environment.GetEnvironmentVariable("GITRECENT_BOUNDARY_TRACE");
        if(trace is not null) File.AppendAllText(trace, string.Join('\u001e',new[]{Environment.GetEnvironmentVariable("GIT_TERMINAL_PROMPT"),Environment.GetEnvironmentVariable("GIT_OPTIONAL_LOCKS"),Environment.GetEnvironmentVariable("GCM_INTERACTIVE")})+"\u001e"+string.Join('\u001e',args)+"\n",new UTF8Encoding(false));
        bool Has(string value)=>Array.IndexOf(args,value)>=0;
        if(Has("--show-toplevel")){WriteUtf8Line(args[Array.IndexOf(args,"-C")+1]);return 0;}
        if(Has("symbolic-ref")){WriteUtf8Line("main");return 0;}
        if(Has("--verify")){WriteUtf8Line(new string('a',40));return 0;}
        if(!Has("log")){Console.Error.WriteLine("unexpected helper invocation");return 1;}
        string mode=Environment.GetEnvironmentVariable("GITRECENT_BOUNDARY_MODE")??"protocol";
        if(mode=="timeout"){Thread.Sleep(45000);return 0;}
        using Stream output=Console.OpenStandardOutput();
        if(mode.StartsWith("count-",StringComparison.Ordinal))
        {
            int count=int.Parse(mode[6..],System.Globalization.CultureInfo.InvariantCulture);
            for(int i=0;i<count;i++) output.Write(Header);
            return 0;
        }
        if(mode.StartsWith("bytes-",StringComparison.Ordinal))
        {
            long size=long.Parse(mode[6..],System.Globalization.CultureInfo.InvariantCulture);
            output.Write(Header); output.Flush();
            using Stream error=Console.OpenStandardError();
            byte[] chunk=new byte[8192];Array.Fill(chunk,(byte)'x');
            long remaining=size-Header.Length;
            while(remaining>0){int n=(int)Math.Min(remaining,chunk.Length);error.Write(chunk,0,n);remaining-=n;}
            error.Flush();return 0;
        }
        output.Write(Header);return 0;
    }

    // 模拟Git的UTF-8协议；无控制台子进程不能依赖Console默认编码。
    private static void WriteUtf8Line(string value)
    {
        using Stream output=Console.OpenStandardOutput();
        output.Write(Encoding.UTF8.GetBytes(value+Environment.NewLine));
    }
}
