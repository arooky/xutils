"""timex 已提交产物的双平台专项验收；仅操作本次新建夹具与进程。"""
import argparse
import ctypes
import hashlib
import json
import math
import os
from pathlib import Path
import signal
import shutil
import statistics
import subprocess
import sys
import time

p = argparse.ArgumentParser(description=__doc__)
p.add_argument('--executable', required=True)
p.add_argument('--run-directory', required=True)
p.add_argument('--allow-dirty', action='store_true', help='仅诊断草稿，记录未提交状态；正式验收禁止使用')
a = p.parse_args()
exe = str(Path(a.executable).resolve())
run = Path(a.run_directory).resolve()
run.mkdir(exist_ok=False, parents=True)
repo = Path.cwd()
quiet_creation = subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0
sha = subprocess.check_output(['git', 'rev-parse', 'HEAD'], text=True, creationflags=quiet_creation).strip()
worktree_dirty = bool(subprocess.check_output(['git','status','--porcelain'],text=True, creationflags=quiet_creation).strip())
assert not worktree_dirty or a.allow_dirty, '正式验收要求干净的已提交源码'
cases = []
completed = False
semantic_failure = None
preparation_env = dict(os.environ)
for key in list(preparation_env):
    if key.startswith('GIT_') or key == 'TIMEX_UNDER_TEST': preparation_env.pop(key)
home = run / 'home'; home.mkdir()
temporary = home / 'tmp'; temporary.mkdir()
global_git = home / 'gitconfig'; global_git.write_text('', encoding='utf-8')
env = {key: os.environ[key] for key in ['PATH','DOTNET_ROOT','DOTNET_ROOT_X64','SystemRoot','WINDIR','COMSPEC',
       'RestoreConfigFile','NUGET_PACKAGES'] if key in os.environ}
env.update(HOME=str(home), USERPROFILE=str(home), NO_COLOR='1', GIT_CONFIG_NOSYSTEM='1',
           GIT_CONFIG_GLOBAL=str(global_git), DOTNET_CLI_HOME=str(home),
           DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_GENERATE_ASPNET_CERTIFICATE='false')
env.update(TEMP=str(temporary), TMP=str(temporary), TMPDIR=str(temporary))
env.setdefault('NUGET_PACKAGES', str(Path.home()/'.nuget/packages'))
preparation_env.update(env)

def save():
    (run / 'summary.json').write_text(json.dumps(dict(sha=sha, platform=sys.platform,
        executable=exe, executable_sha256=hashlib.sha256(Path(exe).read_bytes()).hexdigest(),
        worktree_dirty=worktree_dirty, diagnostic_allow_dirty=a.allow_dirty,
        completed=completed, semantic_failure=semantic_failure, cases=cases), ensure_ascii=False, indent=2), encoding='utf-8')

def record_uncaught(kind, error, trace):
    global semantic_failure
    semantic_failure = dict(type=kind.__name__, message=str(error), last_case=cases[-1]['name'] if cases else None)
    save()
    sys.__excepthook__(kind, error, trace)

sys.excepthook = record_uncaught

def call(name, argv, expected=0, cwd=None, stdin=None, preparation=False, timeout=90):
    row = dict(name=name, sha=sha, argv=list(map(str, argv)), cwd=str(cwd or repo),
               expected=expected, preparation=preparation, passed=False)
    prefix = run / name
    started = time.perf_counter()
    try:
        r = subprocess.run(argv, cwd=cwd or repo, env=preparation_env if preparation else env, input=stdin,
                           stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=timeout,
                           creationflags=subprocess.CREATE_NO_WINDOW if os.name=='nt' else 0)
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
    text = r.stdout.decode('utf-8')
    o = json.loads(text)
    assert o['tool'] == 'timex' and o['version'] == '0.8.0' and o['command'] == 'timex'
    assert o['ok'] and o['error'] is None
    assert '\x1b[' not in text
    return o['result']

def failed(r, code):
    o = json.loads(r.stdout.decode('utf-8'))
    assert o['tool']=='timex' and o['version']=='0.8.0' and o['command']=='timex'
    assert o['ok'] is False and o['result'] is None and o['error']['code'] == code

def verify_stats(b, excluded=False):
    ts = b['timings']
    xs = [t['duration_ms'] for t in ts if not excluded or t['exit_code'] == 0]
    s = b['statistics']
    assert s['count'] == len(xs)
    assert s['nonzero_runs'] == sum(t['exit_code'] != 0 for t in ts)
    if not xs:
        assert s['total_ms'] == 0
        assert all(s[k] is None for k in ('min_ms','max_ms','avg_ms','median_ms','stddev_ms','p95_ms','p99_ms'))
        return
    xs.sort()
    metrics = dict(min_ms=min(xs), max_ms=max(xs), total_ms=sum(xs),
        avg_ms=statistics.mean(xs), median_ms=statistics.median(xs),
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
using var stdout = new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false),leaveOpen:true){AutoFlush=true};
using var stderr = new StreamWriter(Console.OpenStandardError(),new UTF8Encoding(false),leaveOpen:true){AutoFlush=true};
if (OperatingSystem.IsWindows()) SetConsoleCtrlHandler(Ignore, true);
string? Get(string key) { int i=Array.IndexOf(args,key); return i<0 ? null : args[i+1]; }
string? journal=Get("--journal");
if(journal is not null) File.AppendAllText(journal,Environment.ProcessId+"\n");
if(Get("--argv") is string argv) File.WriteAllText(argv,JsonSerializer.Serialize(args));
if(args.Contains("--emit")) { stdout.WriteLine("继承stdout-你好-🙂");stderr.WriteLine("继承stderr-你好-🙂"); }
if(Get("--stdin") is string input) { using var reader=new StreamReader(Console.OpenStandardInput(),new UTF8Encoding(false,true),false); File.WriteAllText(input,reader.ReadToEnd()); }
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
alias_root=Path(h).parent
for name in ['1s','man','completion','--man']:
    shutil.copy2(h,alias_root/(name+('.exe' if os.name=='nt' else '')))
env['PATH']=str(alias_root)+os.pathsep+env['PATH']

r=product('version',['-V']);assert r.stdout.strip()==b'timex 0.8.0' and not r.stderr
helptext=product('help',['--help']).stdout.decode('utf-8')
for example in ['timex -- git --version','timex --runs 5 --warmup 1 -- git --version',
 'timex --timeout 5s -- git --version','timex --min-time 500ms --max-runs 20 -- git --version',
 'timex --json -- git --version', 'timex --json --discard-child-output -- git --version','timex --json --child-output-dir . -- git --version',
 'timex --completion bash > timex-completion.bash','timex --man > timex.1']:
    assert example in helptext
for index, options in enumerate([[], ['--runs','5','--warmup','1'], ['--timeout','5s'], ['--min-time','500ms','--max-runs','20']],1):
    product('help-current-example-'+str(index),options,['git','--version'])
r=product('help-current-example-5',['--json'],['git','--version'])
assert body(r)['child_output']=='stderr' and r.stderr.startswith(b'git version ')
split=run/'split';split.mkdir()
for index, options in enumerate([['--discard-child-output'], ['--child-output-dir','.']],6):
    r=product('help-current-example-'+str(index),['--json',*options],['git','--version'],cwd=split)
    assert not r.stderr and json.loads(r.stdout)['ok'] and body(r)['timings'][0]['exit_code']==0
    assert body(r)['child_output']==('discard' if index==6 else 'files')
    if index==6: assert not list(split.iterdir())
saved=(split/'stdout.bin').read_bytes()
assert saved.startswith(b'git version ') and (split/'stderr.bin').read_bytes()==b''
failed(product('split-conflict',['--json','--child-output-dir','.'],['git','--version'],expected=1,cwd=split),'child_output_error')
assert (split/'stdout.bin').read_bytes()==saved
completion=product('help-current-example-8',['--completion','bash']);assert completion.stdout.startswith(b'# timex') and not completion.stderr
(run/'timex-completion.bash').write_bytes(completion.stdout)
manual=product('help-current-example-9',['--man']);assert manual.stdout.startswith(b'.TH TIMEX 1') and not manual.stderr
(run/'timex.1').write_bytes(manual.stdout)
gitrepo=run/'gitrepo';gitrepo.mkdir();template=run/'git-template';template.mkdir()
call('prepare-private-git',['git','init','--template='+str(template),str(gitrepo)],preparation=True)
b=body(product('manual-quiet-json',['--json','--runs','3'],['git','diff','--quiet'],cwd=gitrepo));assert b['runs']==3
verify_stats(b)

# 不运行真实仓库build/test；最小自建测试项目中一个确定性测试。
mini=run/'mini';mini.mkdir()
(mini/'Mini.csproj').write_text('''<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><IsTestProject>true</IsTestProject><IsPackable>false</IsPackable></PropertyGroup><ItemGroup><PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1"/><PackageReference Include="xunit" Version="2.9.3"/><PackageReference Include="xunit.runner.visualstudio" Version="3.1.4"/></ItemGroup></Project>''',encoding='utf-8')
(mini/'Check.cs').write_text('public class Check { [Xunit.Fact] public void One(){Xunit.Assert.Equal(2,1+1);} }',encoding='utf-8')
call('prepare-mini',['dotnet','test',str(mini/'Mini.csproj'),'-p:NuGetAudit=true','-p:NuGetAuditMode=all','-p:UseSharedCompilation=false'],preparation=True)
product('retained-build-once',[],['dotnet','build','--no-restore'],cwd=mini)
product('retained-build-warmup',['--runs','5','--warmup','1'],['dotnet','build','--no-restore'],cwd=mini)
# long-running-app等价于本helper：无业务副作用、20秒有界、10秒仍存活，必须超时124。
product('retained-timeout',['--timeout','10s'],[h,'--block'],expected=124)
echo=['cmd','/d','/c','echo','hello'] if os.name=='nt' else ['echo','hello']
b=body(product('retained-nonquiet-child-json',['--json','--runs','3'],echo));assert b['runs']==3
product('retained-resources-build',['--runs','10','--resources'],['dotnet','build','--no-restore'],cwd=mini)
b=body(product('retained-30-run-percentiles',['--runs','30','--json'],['dotnet','test','--no-restore'],cwd=mini,timeout=180));verify_stats(b)
# flaky-cmd等价于有界确定性非零helper；排除失败的核心判据是exit!=0，不依赖随机性。
product('retained-exclude-failures',['--runs','5','--exclude-failures'],[h,'--exit','7'])
product('retained-auto-sampling',['--min-time','2s','--max-runs','20'],['dotnet','build','--no-restore'],cwd=mini)

journal=run/'invalid-starts.txt'
invalid=[(['--t11-invalid'],2,'usage_error'),(['--t11-invalid=value'],2,'usage_error'),(['-Z'],2,'usage_error'),
 (['--min-time','1s'],2,'usage_error'),(['--max-runs','2'],2,'usage_error'),
 (['--min-time','1s','--max-runs','2','--runs','1'],2,'usage_error'),
 (['--min-time','1s','--min-time','2s','--max-runs','2'],2,'usage_error'),
 (['--min-time','1s','--max-runs','2','--max-runs','3'],2,'usage_error'),
 (['--runs','0'],2,'usage_error'),(['--warmup','-1'],2,'usage_error'),
 (['--man'],2,'usage_error'),(['--man=false'],2,'usage_error'),
 (['--completion','bash'],2,'usage_error'),(['--completion','fish'],2,'usage_error')]
for flag in ['--min-time','--timeout']:
    for value in ['0s','0ms','0.00001ms','-1s','abc','1h','9'*300+'s','600000000000s600000000000s']:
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
failed(product('empty-command',['--json'],[''],expected=2),'usage_error')
failed(product('large-runs-first-timeout',['--json','--runs','2147483647','--timeout','1ms'],[h,'--block'],expected=124),'timeout')
# 一刻度为合法时长。启动前已经耗尽时不能继续执行命令，错误优先于命令不存在。
expired = product('expired-before-start', ['--json','--timeout','0.0001ms'], [str(run/'nonexistent')], expected=124)
failed(expired, 'timeout')
assert '0.0001ms' in json.loads(expired.stdout)['error']['message']
failed(product('spawn-missing',['--json'],[str(run/'nonexistent')],expected=1),'command_not_found')
nonexe=run/'不可执行.txt';nonexe.write_text('not executable',encoding='utf-8')
failed(product('spawn-invalid',['--json'],[str(nonexe)],expected=1),'command_failed')

b=body(product('long-valid-timeout',['--json','--timeout','100000m'],[h]))
assert b['runs']==1
raw_input=run/'raw-inherited-input.bin';raw_payload=bytes(range(256))*128
raw_code="import os,sys,pathlib;b=sys.stdin.buffer.read();pathlib.Path(sys.argv[1]).write_bytes(b);os.write(1,b'\\xffRAW-OUT\\n'+b);os.write(2,b'\\xfeRAW-ERR\\n'+b[::-1])"
raw=product('raw-child-streams',[],[sys.executable,'-c',raw_code,str(raw_input)],stdin=raw_payload)
assert raw.stdout.startswith(b'\xffRAW-OUT\n'+raw_payload) and raw.stderr==b'\xfeRAW-ERR\n'+raw_payload[::-1]
assert raw_input.read_bytes()==raw_payload
# 两路输出无跨流顺序保证。分别核对大块二进制数据，双流小样本另测。
for fd in (1,2):
    emit=f'import sys,os;os.write({fd},sys.stdin.buffer.read())'
    raw=product('raw-json-'+str(fd),['--json'],[sys.executable,'-c',emit],stdin=raw_payload)
    assert body(raw)['child_output']=='stderr' and raw.stderr==raw_payload

# 分隔符两侧允许同值。省略边界时必须在启动前拒绝。
for label, options in [('separate',['--timeout','1s']),('equal',['--timeout=1s']),('colon',['--timeout:1s'])]:
    argvfile=run/('binding-'+label+'.json');expected=['--argv',str(argvfile),'字面 空格','--child=value']
    b=body(call('binding-'+label,[exe,'--json',*options,'--','1s',*expected]))
    assert json.loads(argvfile.read_text(encoding='utf-8'))==expected and b['runs']==1
argvfile=run/'legacy-implicit.json';j=run/'legacy-implicit.journal'
expected=['--argv',str(argvfile),'--journal',str(j),'--runs','2']
failed(call('legacy-implicit-dual-ownership',[exe,'--json','1s',*expected],expected=2),'usage_error')
assert not argvfile.exists() and not j.exists()
for mixed in [False,True]:
    argvfile=run/('response-'+str(mixed)+'.json');rsp=run/('response-'+str(mixed)+'.rsp')
    expected=['--argv',str(argvfile)]
    rsp.write_text('--timeout 1s\n' if mixed else '--json\n--runs 2\n',encoding='utf-8')
    args=[exe,*(['--json'] if mixed else []),'@'+str(rsp)]
    b=body(call('response-'+str(mixed),[*args,'--','1s',*expected]))
    assert b['runs']==(1 if mixed else 2) and json.loads(argvfile.read_text())==expected
rsp=run/'implicit.rsp'
rsp.write_text('--json\n1s\n--journal "'+str(j)+'"\n',encoding='utf-8')
failed(call('response-implicit',[exe,'@'+str(rsp)],expected=2),'usage_error')
assert not j.exists()
for name in ['man','completion','--man']:
    argvfile=run/('literal-'+name.strip('-')+('-flag' if name.startswith('-') else '')+'.json')
    expected=['--argv',str(argvfile),'@must-remain-literal.rsp','--json=literal']
    b=body(product('literal-command-'+name,['--json'],[name,*expected]))
    assert b['runs']==1 and json.loads(argvfile.read_text())==expected
for n in [1,2,19,20,21]:
    b=body(product(f'statistics-{n}',['--json','--runs',str(n)],[h]))
    assert b['runs']==n and 'sampling' not in b and b['resources'] is None
    assert b['environment']['processor_count']>0 and b['environment']['cwd']==str(repo)
    verify_stats(b)
for exclude in [False,True]:
    opts=['--json','--runs','3']+(['--exclude-failures'] if exclude else [])
    b=body(product('nonzero-'+str(exclude),opts,[h,'--exit','7']))
    assert all(t['exit_code']==7 for t in b['timings']);verify_stats(b,exclude)
quiet=product('excluded-empty-quiet',['-q','--exclude-failures'],[h,'--exit','7'])
assert quiet.stdout.strip()==b'N/A'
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
assert sorted(r.stderr.decode('utf-8').splitlines())==['继承stderr-你好-🙂','继承stdout-你好-🙂']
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
        class ConsoleOptions(ctypes.Structure):
            _fields_=[('mode',ctypes.c_uint),('use_show_window',ctypes.c_int),('show_window',ctypes.c_ushort)]
        options=ConsoleOptions(2,True,0);allocated=ctypes.c_int()
        k.AllocConsoleWithOptions.argtypes=[ctypes.POINTER(ConsoleOptions),ctypes.POINTER(ctypes.c_int)]
        assert k.AllocConsoleWithOptions(ctypes.byref(options),ctypes.byref(allocated))==0 and allocated.value==1
    row=dict(name=name,sha=sha,argv=argv,cwd=str(repo),preparation=False,passed=False)
    process=subprocess.Popen(argv,stdout=subprocess.PIPE,stderr=subprocess.PIPE,env=env,
        creationflags=(subprocess.CREATE_NEW_PROCESS_GROUP if cancel else subprocess.CREATE_NO_WINDOW) if os.name=='nt' else 0)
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
                if os.name=='nt':subprocess.run(['taskkill','/PID',str(pid),'/T','/F'],capture_output=True,creationflags=subprocess.CREATE_NO_WINDOW)
                else:os.kill(pid,signal.SIGKILL)
        cases.append(row);save()
completed=True
save()
print(json.dumps(dict(sha=sha,total=len(cases),passed=sum(x['passed'] for x in cases),completed=completed),ensure_ascii=False))
