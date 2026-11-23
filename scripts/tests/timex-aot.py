"""timex 已提交产物的双平台专项验收；仅操作本次新建夹具与进程。"""
import argparse
import ctypes
import hashlib
import json
import math
import os
from pathlib import Path
import signal
import statistics
import subprocess
import sys
import time

p = argparse.ArgumentParser(description=__doc__)
p.add_argument('--executable', required=True)
p.add_argument('--run-directory', required=True)
a = p.parse_args()
exe = str(Path(a.executable).resolve())
run = Path(a.run_directory).resolve()
run.mkdir(exist_ok=False, parents=True)
repo = Path.cwd()
sha = subprocess.check_output(['git', 'rev-parse', 'HEAD'], text=True).strip()
cases = []
env = dict(os.environ)
env.pop('TIMEX_UNDER_TEST', None)
env['DOTNET_GENERATE_ASPNET_CERTIFICATE'] = 'false'

def save():
    (run / 'summary.json').write_text(json.dumps(dict(sha=sha, platform=sys.platform,
        executable=exe, executable_sha256=hashlib.sha256(Path(exe).read_bytes()).hexdigest(),
        cases=cases), ensure_ascii=False, indent=2), encoding='utf-8')

def call(name, argv, expected=0, cwd=None, stdin=None, preparation=False, timeout=90):
    row = dict(name=name, sha=sha, argv=list(map(str, argv)), cwd=str(cwd or repo),
               expected=expected, preparation=preparation, passed=False)
    prefix = run / name
    started = time.perf_counter()
    try:
        r = subprocess.run(argv, cwd=cwd or repo, env=env, input=stdin,
                           stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=timeout)
        prefix.with_suffix('.stdout').write_bytes(r.stdout)
        prefix.with_suffix('.stderr').write_bytes(r.stderr)
        row.update(exit_code=r.returncode, elapsed_ms=(time.perf_counter()-started)*1000)
        assert r.returncode == expected, (name, r.returncode, r.stderr[-4000:])
        row['passed'] = True
        return r
    except Exception as e:
        row['failure'] = repr(e)
        raise
    finally:
        cases.append(row)
        save()

def product(name, options, child=None, expected=0, **kw):
    return call(name, [exe, *options, *(['--', *child] if child else [])], expected, **kw)

def body(r):
    # 子进程直接继承双流；只在已知的子输出之后解析timex envelope。
    text = r.stdout.decode('utf-8')
    start = text.index('{"tool":"timex"')
    o = json.loads(text[start:])
    assert o['tool'] == 'timex' and o['version'] == '0.5.1' and o['command'] == 'timex'
    assert o['ok'] and o['error'] is None
    assert '\x1b[' not in text
    return o['result']

def failed(r, code):
    o = json.loads(r.stdout.decode('utf-8'))
    assert o['ok'] is False and o['result'] is None and o['error']['code'] == code

def verify_stats(b, excluded=False):
    ts = b['timings']
    xs = [t['duration_ms'] for t in ts if not excluded or t['exit_code'] == 0]
    s = b['statistics']
    assert s['count'] == len(xs)
    assert s['nonzero_runs'] == sum(t['exit_code'] != 0 for t in ts)
    xs.sort()
    metrics = dict(min_ms=min(xs, default=0), max_ms=max(xs, default=0), total_ms=sum(xs),
        avg_ms=statistics.mean(xs) if xs else 0, median_ms=statistics.median(xs) if xs else 0,
        stddev_ms=statistics.stdev(xs) if len(xs)>1 else 0)
    for k, v in metrics.items():
        assert abs(s[k]-v) <= .000501, (k, s[k], v)
    for key, q in [('p95_ms', .95), ('p99_ms', .99)]:
        if len(xs)<20:
            assert s[key] is None
        else:
            rank=q*(len(xs)-1); lo=math.floor(rank)
            assert abs(s[key]-(xs[lo]+(rank-lo)*(xs[lo+1]-xs[lo]))) <= .000501

helper = run / 'helper'
helper.mkdir()
(helper / 'Helper.csproj').write_text('''<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><AssemblyName>timex-验收-helper</AssemblyName></PropertyGroup></Project>''', encoding='utf-8')
(helper / 'Program.cs').write_text(r'''
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
Console.InputEncoding = new UTF8Encoding(false);
Console.OutputEncoding = new UTF8Encoding(false);
if (OperatingSystem.IsWindows()) SetConsoleCtrlHandler(Ignore, true);
string? Get(string key) { int i=Array.IndexOf(args,key); return i<0 ? null : args[i+1]; }
string? journal=Get("--journal");
if(journal is not null) File.AppendAllText(journal,Environment.ProcessId+"\n");
if(Get("--argv") is string argv) File.WriteAllText(argv,JsonSerializer.Serialize(args));
if(args.Contains("--emit")) { Console.WriteLine("继承stdout-你好-🙂");Console.Error.WriteLine("继承stderr-你好-🙂"); }
if(Get("--stdin") is string input) File.WriteAllText(input,Console.In.ReadToEnd());
if(Get("--spawn") is string pidfile) {
    var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false};
    start.ArgumentList.Add("--block");start.ArgumentList.Add("--ready");start.ArgumentList.Add(pidfile+".ready");
    var child=Process.Start(start)!; File.WriteAllText(pidfile,child.Id.ToString());
}
if(Get("--ready") is string ready) File.WriteAllText(ready,Environment.ProcessId.ToString());
if(args.Contains("--resource")) {
    byte[] data=new byte[16*1024*1024];for(int i=0;i<data.Length;i+=4096)data[i]=1;
    var sw=Stopwatch.StartNew();long n=0;while(sw.ElapsedMilliseconds<100)n++;
    Thread.Sleep(80);GC.KeepAlive(data);GC.KeepAlive(n);
}
if(args.Contains("--block")) Thread.Sleep(20000);
if(Get("--sleep") is string sleep)Thread.Sleep(int.Parse(sleep));
return int.Parse(Get("--exit") ?? "0");
[DllImport("kernel32.dll")] static extern bool SetConsoleCtrlHandler(Handler handler,bool add);
static bool Ignore(uint type)=>true;
delegate bool Handler(uint type);
''', encoding='utf-8')
call('prepare-helper', ['dotnet','build',str(helper/'Helper.csproj'),'-c','Release','--nologo',
     '-p:NuGetAudit=true','-p:NuGetAuditMode=all','-p:UseSharedCompilation=false'], preparation=True)
h = str(helper / 'bin/Release/net10.0' / ('timex-验收-helper.exe' if os.name=='nt' else 'timex-验收-helper'))

r=product('version',['-V']);assert r.stdout.strip()==b'timex 0.5.1' and not r.stderr
helptext=product('help',['--help']).stdout.decode('utf-8')
for example in ['timex -- dotnet build','timex --runs 5 --warmup 1 -- dotnet build',
 'timex --timeout 10s -- long-running-app','timex --json --runs 3 -- echo hello',
 'timex --runs 10 --resources -- dotnet build','timex --runs 30 --json -- dotnet test',
 'timex --runs 5 --exclude-failures -- flaky-cmd','timex --min-time 2s --max-runs 20 -- dotnet build']:
    assert example in helptext

# 不运行真实仓库build/test；最小自建测试项目中一个确定性测试。
mini=run/'mini';mini.mkdir()
(mini/'Mini.csproj').write_text('''<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><IsTestProject>true</IsTestProject><IsPackable>false</IsPackable></PropertyGroup><ItemGroup><PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1"/><PackageReference Include="xunit" Version="2.9.3"/><PackageReference Include="xunit.runner.visualstudio" Version="3.1.4"/></ItemGroup></Project>''',encoding='utf-8')
(mini/'Check.cs').write_text('public class Check { [Xunit.Fact] public void One(){Xunit.Assert.Equal(2,1+1);} }',encoding='utf-8')
call('prepare-mini',['dotnet','test',str(mini/'Mini.csproj'),'-p:NuGetAudit=true','-p:NuGetAuditMode=all','-p:UseSharedCompilation=false'],preparation=True)
product('help-example-1',[],['dotnet','build'],cwd=mini)
product('help-example-2',['--runs','5','--warmup','1'],['dotnet','build'],cwd=mini)
# long-running-app等价于本helper：无业务副作用、20秒有界、10秒仍存活，必须超时124。
product('help-example-3',['--timeout','10s'],[h,'--block'],expected=124)
echo=['cmd','/d','/c','echo','hello'] if os.name=='nt' else ['echo','hello']
b=body(product('help-example-4',['--json','--runs','3'],echo));assert b['runs']==3
product('help-example-5',['--runs','10','--resources'],['dotnet','build'],cwd=mini)
b=body(product('help-example-6',['--runs','30','--json'],['dotnet','test'],cwd=mini,timeout=180));verify_stats(b)
# flaky-cmd等价于有界确定性非零helper；排除失败的核心判据是exit!=0，不依赖随机性。
product('help-example-7',['--runs','5','--exclude-failures'],[h,'--exit','7'])
product('help-example-8',['--min-time','2s','--max-runs','20'],['dotnet','build'],cwd=mini)

journal=run/'invalid-starts.txt'
invalid=[(['--min-time','1s'],2,'usage_error'),(['--max-runs','2'],2,'usage_error'),
 (['--min-time','1s','--max-runs','2','--runs','1'],2,'usage_error'),
 (['--min-time','1s','--min-time','2s','--max-runs','2'],2,'usage_error'),
 (['--min-time','1s','--max-runs','2','--max-runs','3'],2,'usage_error'),
 (['--runs','0'],2,'usage_error'),(['--warmup','-1'],2,'usage_error')]
for flag in ['--min-time','--timeout']:
    for value in ['0s','0ms','-1s','abc','1h','9'*300+'s','600000000000s600000000000s']:
        opts=[flag,value]+(['--max-runs','2'] if flag=='--min-time' else [])
        invalid.append((opts,3,'invalid_duration'))
for v in ['0','100001','-1','1.5','abc','+3']:
    invalid.append((['--min-time','1s','--max-runs',v],3,'invalid_max_runs'))
for i,(opts,code,error) in enumerate(invalid):
    failed(product(f'invalid-{i:02}', ['--json',*opts],[h,'--journal',str(journal)],expected=code),error)
    assert not journal.exists(), '非法参数启动了helper'
for i,opts in enumerate([['--min-time'],['--min-time','1s','--max-runs'],['--timeout']]):
    product(f'missing-token-{i}',opts,[h,'--journal',str(journal)],expected=2)
    assert not journal.exists()
failed(product('missing-command',['--json'],expected=2),'usage_error')
failed(product('spawn-missing',['--json'],[str(run/'nonexistent')],expected=1),'command_not_found')
nonexe=run/'不可执行.txt';nonexe.write_text('not executable',encoding='utf-8')
failed(product('spawn-invalid',['--json'],[str(nonexe)],expected=1),'command_failed')

b=body(product('long-valid-timeout',['--json','--timeout','100000m'],[h]))
assert b['runs']==1
raw=product('raw-child-streams',['--json'],[sys.executable,'-c',"import os;os.write(1,b'\\xffRAW-OUT\\n');os.write(2,b'\\xfeRAW-ERR\\n')"])
assert raw.stdout.startswith(b'\xffRAW-OUT\n') and raw.stderr==b'\xfeRAW-ERR\n'
assert json.loads(raw.stdout[raw.stdout.index(b'{"tool":"timex"'):])['ok']
for n in [1,2,19,20,21]:
    b=body(product(f'statistics-{n}',['--json','--runs',str(n)],[h]))
    assert b['runs']==n and 'sampling' not in b and b['resources'] is None
    assert b['environment']['processor_count']>0 and b['environment']['cwd']==str(repo)
    verify_stats(b)
for exclude in [False,True]:
    opts=['--json','--runs','3']+(['--exclude-failures'] if exclude else [])
    b=body(product('nonzero-'+str(exclude),opts,[h,'--exit','7']))
    assert all(t['exit_code']==7 for t in b['timings']);verify_stats(b,exclude)
for reason,options,expected_runs in [('min_time',['--min-time','1ms','--max-runs','1'],1),
 ('max_runs',['--min-time','30m','--max-runs','3'],3)]:
    j=run/(reason+'.journal')
    b=body(product('sampling-'+reason,['--json','--warmup','2',*options],[h,'--journal',str(j)]))
    assert len(j.read_text().splitlines())==expected_runs+2 and b['warmup_runs']==2
    assert b['runs']==expected_runs and len(b['timings'])==expected_runs
    assert b['sampling']['stop_reason']==reason and b['sampling']['target_met']==(reason=='min_time')
    verify_stats(b)
j=run/'excluded-budget.journal'
b=body(product('sampling-failures',['--json','--exclude-failures','--min-time','30m','--max-runs','3'],[h,'--journal',str(j),'--exit','9']))
assert len(j.read_text().splitlines())==3 and b['sampling']['stop_reason']=='max_runs'
verify_stats(b,True)
argvfile=run/'参数.json';inputfile=run/'输入.txt'
forward=['--json','-q','a b','引号"与反斜杠\\','', '你好🙂', '--', '|&;$()']
child=[h,'--argv',str(argvfile),'--stdin',str(inputfile),'--emit',*forward]
r=product('argv-stdin-streams',['--json'],child,stdin='输入🙂\n第二行\r\n'.encode())
assert json.loads(argvfile.read_text(encoding='utf-8'))==child[1:]
assert inputfile.read_bytes()=='输入🙂\n第二行\r\n'.encode()
assert r.stdout.startswith('继承stdout-你好-🙂'.encode()) and r.stderr.decode('utf-8').strip()=='继承stderr-你好-🙂'
body(r)
for opts,name in [(['-q','-vv'],'quiet'),(['-q','--json','-vv'],'quiet-json'),(['-v'],'verbose'),(['-vv','--resources'],'verbose-resources')]:
    r=product(name,opts,[h,'--resource'])
    if name=='quiet': assert not r.stderr and __import__('re').fullmatch(rb'[0-9]+\.[0-9]\r?\n',r.stdout)
    elif name=='quiet-json': assert not r.stderr;body(r)
    else: assert 'Environment:' in r.stdout.decode() and r.stderr and b'\x1b[' not in r.stdout+r.stderr

b=body(product('resources',['--json','--resources','--runs','3','--warmup','1'],[h,'--resource']))
rs=[t['resources'] for t in b['timings']];agg=b['resources']
assert all(r is not None for r in rs)
for key in ['user_cpu_ms','privileged_cpu_ms','total_cpu_ms']:
    assert abs(agg[key]-statistics.mean(r[key] for r in rs)) <= .000501
for r in rs:
    assert r['user_cpu_ms']>=0 and r['privileged_cpu_ms']>=0 and abs(r['total_cpu_ms']-r['user_cpu_ms']-r['privileged_cpu_ms'])<=.00101
if os.name=='nt':
    for key in ['max_rss_bytes','minor_page_faults','major_page_faults','voluntary_context_switches','involuntary_context_switches']:
        assert all(r[key] is None for r in rs) and agg[key] is None
    for key in ['peak_working_set_bytes','peak_paged_memory_bytes']:
        assert agg[key]==max(r[key] for r in rs)
    assert agg['peak_working_set_bytes']>0
else:
    assert all(r['max_rss_bytes']>0 and r['peak_working_set_bytes']==r['peak_paged_memory_bytes']==0 for r in rs)
    assert agg['max_rss_bytes']==max(r['max_rss_bytes'] for r in rs)
    for key in ['minor_page_faults','major_page_faults','voluntary_context_switches','involuntary_context_switches']:
        assert all(r[key]>=0 for r in rs) and abs(agg[key]-statistics.mean(r[key] for r in rs))<=.50001

# 真实信号和超时分别留证，子孙就绪文件握手，不用固定sleep猜同步。
def wait_file(path, process, seconds=8):
    end=time.monotonic()+seconds
    while time.monotonic()<end:
        if path.exists() and path.stat().st_size:return
        assert process.poll() is None, '就绪前进程退出'
        time.sleep(.01)
    raise TimeoutError(str(path))

def alive(pid):
    if os.name=='nt':
        k=ctypes.windll.kernel32
        k.OpenProcess.restype=ctypes.c_void_p
        handle=k.OpenProcess(0x1000,False,pid)
        if not handle:return False
        code=ctypes.c_ulong();k.GetExitCodeProcess(ctypes.c_void_p(handle),ctypes.byref(code));k.CloseHandle(ctypes.c_void_p(handle))
        return code.value==259
    stat=Path(f'/proc/{pid}/stat')
    return stat.exists() and stat.read_text().split(')')[1].strip().split()[0]!='Z'

for cancel in [False,True]:
    name='real-cancel' if cancel else 'real-timeout'
    j=run/(name+'.journal');pidfile=run/(name+'.pid');ready=run/(name+'.ready')
    argv=[exe,'--json','--min-time','30s','--max-runs','4']+(['--timeout','100000m'] if cancel else ['--timeout','3s'])
    argv+=['--',h,'--journal',str(j),'--spawn',str(pidfile),'--ready',str(ready),'--block']
    if cancel and os.name=='nt':
        k=ctypes.windll.kernel32
        # 无窗口的伪控制台也可能已附着；只分离本执行器，再创建自己的隐藏控制台。
        k.FreeConsole()
        assert k.AllocConsole(), ctypes.GetLastError()
        k.GetConsoleWindow.restype=ctypes.c_void_p
        ctypes.windll.user32.ShowWindow(ctypes.c_void_p(k.GetConsoleWindow()),0)
    row=dict(name=name,sha=sha,argv=argv,cwd=str(repo),preparation=False,passed=False)
    process=subprocess.Popen(argv,stdout=subprocess.PIPE,stderr=subprocess.PIPE,env=env,
        creationflags=subprocess.CREATE_NEW_PROCESS_GROUP if os.name=='nt' else 0)
    childpid=None
    try:
        wait_file(ready,process);wait_file(pidfile,process);wait_file(Path(str(pidfile)+'.ready'),process)
        childpid=int(pidfile.read_text());parentpid=int(ready.read_text())
        assert alive(parentpid) and alive(childpid)
        if cancel:
            if os.name=='nt':assert k.GenerateConsoleCtrlEvent(1,process.pid)
            else:os.kill(process.pid,signal.SIGINT)
        out,err=process.communicate(timeout=12)
        (run/(name+'.stdout')).write_bytes(out);(run/(name+'.stderr')).write_bytes(err)
        row.update(exit_code=process.returncode,parent_pid=parentpid,child_pid=childpid)
        assert process.returncode==(1 if cancel else 124),row
        failed(subprocess.CompletedProcess(argv,process.returncode,out,err),'cancelled' if cancel else 'timeout')
        end=time.monotonic()+5
        while time.monotonic()<end and (alive(parentpid) or alive(childpid)):time.sleep(.01)
        assert not alive(parentpid) and not alive(childpid), '自建进程未清理'
        assert len(j.read_text().splitlines())==1
        row['passed']=True
    except Exception as e:
        row['failure']=repr(e);raise
    finally:
        if process.poll() is None:process.kill();process.wait()
        for pid in [int(ready.read_text()) if ready.exists() else None,childpid]:
            if pid and alive(pid):
                if os.name=='nt':subprocess.run(['taskkill','/PID',str(pid),'/T','/F'],capture_output=True)
                else:os.kill(pid,signal.SIGKILL)
        cases.append(row);save()
print(json.dumps(dict(sha=sha,total=len(cases),passed=sum(x['passed'] for x in cases)),ensure_ascii=False))
