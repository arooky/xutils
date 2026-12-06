// 仅用于受控Git进程协议/资源边界验收，不代替真实Git集成。
using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
internal static class Program
{
    private static int Main(string[] args)
    {
        string mode=Environment.GetEnvironmentVariable("GITWHY_BOUNDARY_MODE")??"protocol";
        string? trace=Environment.GetEnvironmentVariable("GITWHY_BOUNDARY_TRACE");
        if(trace is not null) File.AppendAllText(trace,(Environment.GetEnvironmentVariable("GIT_TERMINAL_PROMPT")??"")+"\u001e"+string.Join('\u001e',args)+"\n",new UTF8Encoding(false));
        bool Has(string value)=>Array.IndexOf(args,value)>=0;
        if(mode=="move-head")
        {
            var start=new System.Diagnostics.ProcessStartInfo(Environment.GetEnvironmentVariable("GITWHY_REAL_GIT")!){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string arg in args) start.ArgumentList.Add(arg);
            using var child=System.Diagnostics.Process.Start(start)!;ForwardAndWait(child);
            if(child.ExitCode!=0)return child.ExitCode;
            if(Has("--end-of-options"))
            {
                var move=new System.Diagnostics.ProcessStartInfo(Environment.GetEnvironmentVariable("GITWHY_REAL_GIT")!){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(string arg in new[]{"-C",args[Array.IndexOf(args,"-C")+1],"update-ref","refs/heads/master",Environment.GetEnvironmentVariable("GITWHY_MOVE_OID")!})move.ArgumentList.Add(arg);
                using var moving=System.Diagnostics.Process.Start(move)!;ForwardAndWait(moving);return moving.ExitCode;
            }
            return 0;
        }
        using Stream output=Console.OpenStandardOutput();
        void Write(string text)=>output.Write(Encoding.UTF8.GetBytes(text));
        string oid=new('a',40);
        if(Has("--show-toplevel")){Write(args[Array.IndexOf(args,"-C")+1]+"\n");return 0;}
        if(Has("--verify"))
        {
            if(Has("--end-of-options")&&mode=="bad-oid"){Write("not-an-oid\n");return 0;}
            if(Has("--end-of-options")&&mode=="multi-oid"){Write(oid+"\n"+oid+"\n");return 0;}
            Write(Has("--end-of-options")?oid+"\n":new string('c',40)+"\n");return 0;
        }
        if(Has("ls-tree")){Write("100644 blob "+oid+"\tREADME.md\0");return 0;}
        if(!Has("blame")){Console.Error.WriteLine("unexpected helper invocation");return 1;}
        if(mode=="timeout"){Thread.Sleep(45000);return 0;}
        if(mode=="source-error"){Console.Error.WriteLine("failure\n\tSOURCE-LINE-MUST-NOT-ECHO");return 1;}
        string sha=mode=="zeros40"?new string('0',40):mode=="zeros64"?new string('0',64):new string('b',40);
        string Record(int n)=>sha+" "+n+" "+n+" 1\nauthor Author"+n+"\nauthor-mail <a@example.invalid>\nauthor-time 1577836800\nauthor-tz +0000\nsummary subject"+n+"\nboundary\nfilename README.md\n\tSOURCE-LINE-MUST-NOT-ECHO\n";
        byte[] header=Encoding.UTF8.GetBytes(Record(1)+(mode=="partial"?"":Record(2)));
        output.Write(header);output.Flush();
        if(mode.StartsWith("bytes-",StringComparison.Ordinal))
        {
            long remaining=long.Parse(mode[6..],System.Globalization.CultureInfo.InvariantCulture)-header.Length;
            using Stream error=Console.OpenStandardError();byte[] chunk=new byte[8192];Array.Fill(chunk,(byte)'x');
            while(remaining>0){int n=(int)Math.Min(remaining,chunk.Length);error.Write(chunk,0,n);remaining-=n;}
            error.Flush();
        }
        return 0;
    }

    // 无窗口进程显式并发转发原始双流，保留真实Git字节，不经文本解码或串行读取。
    private static void ForwardAndWait(System.Diagnostics.Process process)
    {
        using Stream output=Console.OpenStandardOutput();
        using Stream error=Console.OpenStandardError();
        Task stdout=process.StandardOutput.BaseStream.CopyToAsync(output);
        Task stderr=process.StandardError.BaseStream.CopyToAsync(error);
        process.WaitForExit();
        Task.WaitAll(stdout,stderr);
    }
}
