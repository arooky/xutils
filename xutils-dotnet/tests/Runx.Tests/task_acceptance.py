"""Runx真实产物任务与边界；每项保留argv、双流、退出码，不操作业务记录。"""
import argparse,base64,hashlib,json,os,signal,subprocess,sys,time
from pathlib import Path
p=argparse.ArgumentParser();p.add_argument('executable',type=Path);p.add_argument('--fixtures',type=Path,required=True);p.add_argument('--report',type=Path,required=True);a=p.parse_args();exe=a.executable.resolve();root=a.fixtures.resolve();root.mkdir(parents=True,exist_ok=False);rows=[]
env={k:v for k,v in os.environ.items() if k.upper() in ['PATH','SYSTEMROOT','WINDIR','TEMP','TMP','HOME','DOTNET_ROOT','PATHEXT']};env.update(NO_COLOR='1',RUNX_SYNTHETIC_SECRET='synthetic-secret-中文😀')
def run(name,args,code=0,check=lambda r:True,data=None,timeout=12):
 t=time.monotonic();r=subprocess.run([str(exe),*map(str,args)],cwd=root,env=env,input=data,capture_output=True,timeout=timeout)
 ok=r.returncode==code and check(r);rows.append(dict(name=name,argv=list(map(str,args)),exit=r.returncode,expected=code,elapsed=time.monotonic()-t,stdout_base64=base64.b64encode(r.stdout).decode(),stderr_base64=base64.b64encode(r.stderr).decode(),passed=bool(ok)));return r
j=lambda r:json.loads(r.stdout)
run('版本',['-V'],check=lambda r:r.stdout.strip()==b'runx 0.14.0' and not r.stderr)
for cmd in [[],['show'],['output'],['compare']]:run('帮助-'+str(cmd),[*cmd,'-h'],check=lambda r:'示例' in r.stdout.decode() and not r.stderr)
for shell,marker in [('bash',b'complete -F'),('zsh',b'compdef'),('pwsh',b'Register-ArgumentCompleter')]:run('补全-'+shell,['--completion',shell],check=lambda r:marker in r.stdout)
run('手册',['--man'],check=lambda r:b'.TH RUNX' in r.stdout)
for args in [['--man','--json'],['--man','show','absent'],['output','absent','--man'],['--completion','bash','--','bad'],['--man=false'],['runx','--dry-run','--','bad'],['--raw'],['--tee=show','absent'],['show'],['output']]:run('无效组合-'+str(args),args,2)
(root/'cycle.rsp').write_text('@cycle.rsp');run('循环响应',['@cycle.rsp'],2,lambda r:'循环' in r.stderr.decode())
(root/'args.rsp').write_text('--dry-run\n--json\n',encoding='utf-16');run('BOM响应',['@args.rsp','--','不存在 中文😀','--json','@literal'],check=lambda r:j(r)['result']['argv']==['不存在 中文😀','--json','@literal'])
# 用实际被测程序演示 PATH 中的自查询。
old_path=env['PATH']
try:
 env['PATH']=str(exe.parent)+os.pathsep+old_path
 run('简明帮助预览',['--dry-run','--','runx','--version'],check=lambda r:bool(r.stdout) and not r.stderr)
 run('根帮助自查询',['--','runx','--version'],check=lambda r:bool(r.stdout) and not r.stderr)
finally:
 env['PATH']=old_path
# 以安装的dotnet执行根帮助中的实际示例，环境不包含宿主秘密。
for label,options in [('普通',[]),('json',['--json']),('tee',['--tee']),('env',['--env','--json']),('tail-json',['--tail-bytes','256','--json']),('tail',['--tail-bytes','256'])]:
 run('帮助执行例-'+label,[*options,'--','dotnet','--version'],check=lambda r:bool(r.stdout))
run('帮助记录例',['--out','runx-out','--','dotnet','--version'])
for args in [['show','runx-out','--json'],['show','runx-out','--tail-bytes','256'],['output','runx-out','--stream','stdout','--offset','0','--limit','4','--json'],['output','runx-out','--stream','stderr','-q'],['output','runx-out','--raw']]:run('帮助历史例-'+str(args),args)
for name in ('before','after'):
 run('比较帮助记录-'+name, ['--out',name,'--','dotnet','--version'])
run('比较帮助例',['compare','before','after'],check=lambda r:r.stdout.decode().startswith('一致'))
run('比较帮助JSON例',['compare','before','after','--text-diff','--json'],check=lambda r:j(r)['result']['equal'])
run('首差偏移帮助例',['compare','before','after','--byte-diff','--json'],
    check=lambda r:all(j(r)['result'][s]['byte_diff']['first_changed_offset'] is None for s in ('stdout','stderr')))
# 离线诊断只消费现有报告，报告中的路径和消息均为合成的隐私标记。
delta = dict(tool='driftx',version='0.11.0',command='diff',ok=False,
    error=dict(code='not_identical',message='secret'),
    result=dict(left='secret',right='secret',identical=False,scope=['path'],os_changed=False,arch_changed=False,
                path=dict(equal=False,reordered=True,added=[],removed=[]),tools=[],env=[]))
(root/'delta.json').write_text(json.dumps(delta),encoding='utf-8')
for side in ('left','right'):
 path=f'/secret/{side}/dotnet'
 report=dict(tool='whichx',version='0.7.0',command='resolve',ok=True,error=None,
    result=dict(command='dotnet',selected=path,candidates=[dict(path=path,directory='/secret/'+side,path_index=1)]))
 (root/(side+'.json')).write_text(json.dumps(report),encoding='utf-8')
run('比较环境帮助例',['compare','before','after','--drift-report','delta.json'],
    check=lambda r:'仅顺序变化' in r.stdout.decode() and b'secret' not in r.stdout+r.stderr)
run('比较查找帮助例',['compare','before','after','--which-before','left.json','--which-after','right.json','--json'],
    check=lambda r:j(r)['result']['diagnostics']['resolution']['selected_changed'] and b'secret' not in r.stdout+r.stderr)
run('拒绝无效报告',['compare','before','after','--drift-report','left.json','--json'],3,
    lambda r:j(r)['error']['code']=='invalid_report' and b'secret' not in r.stdout+r.stderr)
if os.name != 'nt':
 os.mkfifo(root/'report.fifo')
 run('报告管道有界拒绝',['compare','before','after','--drift-report','report.fifo','--json'],3,
     lambda r:j(r)['error']['code']=='invalid_report',timeout=4)
run('同长度内容旧记录',['--out','history','--',sys.executable,'-c','import os;os.write(1,b"old");os.write(2,b"err")'])
run('比较不同',['compare','before','history','--json'],1,lambda r:j(r)['error']['code']=='different' and j(r)['result']['argv_changed'] and b'os.write' not in r.stdout)
# 同一条命令，只有两路原始输出变化。前缀外的变化与二进制严格前缀分别定位。
names = ('旧 记录', '新 记录')
streams = ('stdout', 'stderr')
captures = [(b'x'*65536 + b'private-A', b'\x00\xff'), (b'x'*65536 + b'private-B', b'\x00\xff\r\n')]
copy = 'import os,pathlib;[os.write(i,pathlib.Path(s).read_bytes()) for i,s in enumerate(("stdout","stderr"),1)]'
for name, pair in zip(names, captures):
    for stream, data in zip(streams, pair):
        (root/stream).write_bytes(data)
    run('保存双流-'+name, ['--out',name,'--',sys.executable,'-I','-c',copy,'secret-arg'])
expected = [next((i for i,(x,y) in enumerate(zip(a,b)) if x != y), min(len(a),len(b))) for a,b in zip(*captures)]
args = ['compare',*names,'--byte-diff','--text-diff']
def snapshot():
    return {p:(p.stat().st_mtime_ns,hashlib.sha256(p.read_bytes()).hexdigest()) for name in names for p in (root/name).iterdir()}
saved = snapshot()
def private(r):
    return not r.stderr and all(x not in r.stdout for x in [b'private-',b'secret-arg',b'os.write',b'\x1b',
        *(digest.encode() for _,digest in saved.values())])
def offsets(r):
    result = j(r)['result']
    return private(r) and not result['argv_changed'] and not result['command_changed'] and all(
        result[s]['content_changed'] and result[s]['byte_diff']['first_changed_offset'] == n
        and result[s]['text_diff']['status'] == status for s,n,status in zip(streams,expected,('prefix_equal','binary')))
def defaults(r):
    result = j(r)['result']
    return (private(r) and not result['equal'] and 'diagnostics' not in result
            and all(v is None for v in result['context'].values())
            and all('text_diff' not in result[s] and result[s]['byte_diff']['first_changed_offset'] == n
                    for s,n in zip(streams,expected)))
run('默认定位与上下文缺口', ['compare',*names], 1,
    lambda r:private(r) and '两次均未采集' in r.stdout.decode() and all(f'偏移 {n}（'.encode() in r.stdout for n in expected))
run('默认定位机器输出', ['compare',*names,'--json'], 1, defaults)
run('机器输出优先于静默', ['compare',*names,'-q','--json'], 1, defaults)
run('完整双流定位', [*args,'--json'], 1, offsets)
run('详细定位不泄漏', [*args,'-v'], 1, lambda r:private(r) and all(f'偏移 {n}（'.encode() in r.stdout for n in expected))
run('静默仅结论', [*args,'-q'], 1, lambda r:private(r) and r.stdout.decode().strip()=='有差异')
assert saved == snapshot()
metadata = root/names[1]/'run.json'
original = metadata.read_bytes()
assert b'secret-arg' in original
for bad in (b'\xff', b'\xe4\xb8'):
    metadata.write_bytes(original.replace(b'secret-arg', b'secret-arg'+bad))
    for command in (['show', names[1]], ['output', names[1]], args):
        run('拒绝坏编码-'+bad.hex()+command[0], [*command,'--json'], 3,
            lambda r:private(r) and j(r)['error']['code']=='invalid_record' and j(r)['result'] is None)
    run('坏编码不得导出-'+bad.hex(), ['output',names[1],'--raw'], 3,
        lambda r:not r.stdout and r.stderr and b'secret-arg' not in r.stderr)
metadata.write_bytes(original)
for s,n in zip(streams,expected):
    run('偏移衔接输出-'+s, ['output',names[1],'--stream',s,'--offset',str(n),'--limit','1','--raw'],
        check=lambda r:r.stdout==captures[1][streams.index(s)][n:n+1])
for name, pair in zip(names,captures):
    for s, data in zip(streams,pair):
        path = root/name/s
        path.write_bytes(data[:-1]+bytes([data[-1]^1]))
        run('拒绝末字节篡改-'+name+s, [*args,'--json'], 3,
            lambda r:private(r) and j(r)['error']['code']=='invalid_record' and j(r)['result'] is None)
        path.write_bytes(data)
if os.name != 'nt':
    path = root/names[1]/'stderr'
    path.rename(root/'real-stderr')
    path.symlink_to(root/'real-stderr')
    run('定位拒绝链接', [*args,'--json'], 3, lambda r:j(r)['error']['code']=='invalid_record')
# 子程序每次启动追加一字节。先验证新记录可读，再逐字节比对碰撞前后的全部目录项。
counter=root/'starts'
counted=[sys.executable,'-I','-c',
    'import os,sys; open("starts","ab").write(b"x"); os.write(1,sys.argv[1].encode()); os.write(2,b"err")']
recordDir=root/'fresh'
recordDir.mkdir()
(recordDir/'other').write_bytes(b'keep')
run('无冲突只启动一次',['--json','--out',recordDir,'--',*counted,'first'],
    check=lambda r:j(r)['ok'] and counter.read_bytes()==b'x' and (recordDir/'other').read_bytes()==b'keep')
run('完整记录回读',['show',recordDir,'--json'],check=lambda r:j(r)['result']['stdout_bytes']==5)
def snapshot(d):
    return {p.name:p.read_bytes() for p in d.iterdir()}
for name in ['complete','stdout','stderr','run.json','.runx-incomplete']:
    out=recordDir
    if name!='complete':
        out=root/('conflict-'+name)
        out.mkdir()
        (out/name).write_bytes(b'' if name=='.runx-incomplete' else b'keep\x00\xff')
    before=snapshot(out)
    for preview in [True,False]:
        run(('预演' if preview else '执行')+'保护已有项-'+name,
            ['--json','--out',out, *(['--dry-run'] if preview else []),'--',*counted,'second'],3,
            lambda r:j(r)['error']['code']=='invalid_out' and '新目录' in j(r)['error']['message']
            and j(r)['result'] is None and counter.read_bytes()==b'x' and snapshot(out)==before)
run('旧记录仍可读',['output',recordDir,'--raw'],check=lambda r:r.stdout==b'first')
# 预检查过后才出现报告。不得替换，未完成标记要留下，不能自动重跑。
late=root/'late'
run('执行中出现同名报告',['--json','--out',late,'--',sys.executable,'-I','-c',
    'import pathlib; open("starts","ab").write(b"x"); pathlib.Path("late/run.json").write_bytes(b"keep")'],3,
    lambda r:j(r)['error']['code']=='invalid_out' and j(r)['result'] is None
    and counter.read_bytes()==b'xx' and (late/'run.json').read_bytes()==b'keep'
    and (late/'.runx-incomplete').is_file() and not list(late.glob('.runx-*.tmp')))
# 外层进程可被强制终止。子程序只在夹具中等待短时限和释放信号，避免留下长驻进程。
hold="import pathlib,time;pathlib.Path('started').touch();next((i for i in range(400) if pathlib.Path('release').exists() or time.sleep(.02)),None);pathlib.Path('finished').touch()"
q=subprocess.Popen([str(exe),'--out','interrupted','--',sys.executable,'-c',hold],cwd=root,env=env,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
try:
 for _ in range(200):
  if (root/'started').exists():break
  time.sleep(.02)
 assert (root/'started').exists()
 run('同目录独占',['--out','interrupted','--json','--',sys.executable,'-c',"open('unexpected','w')"],3,lambda r:j(r)['error']['code']=='invalid_out' and not (root/'unexpected').exists())
 run('拒绝读取写入中记录',['show','interrupted','--json'],3,lambda r:j(r)['error']['code']=='invalid_record')
 run('拒绝定位写入中记录',['compare','after','interrupted','--byte-diff','--json'],3,
     lambda r:j(r)['error']['code']=='invalid_record' and j(r)['result'] is None)
finally:
 q.kill();q.wait(timeout=5);(root/'release').touch()
for _ in range(100):
 if (root/'finished').exists():break
 time.sleep(.02)
assert (root/'finished').exists()
run('拒绝导出中断记录',['output','interrupted','--raw'],3,lambda r:not r.stdout)
run('拒绝比较中断记录',['compare','interrupted','after','--json'],3,lambda r:j(r)['result'] is None)
run('中断后拒绝接管',['--out','interrupted','--',*counted,'unexpected'],3,
    lambda r:counter.read_bytes()==b'xx' and (root/'interrupted/.runx-incomplete').is_file())
run('改用新目录',['--out','replacement','--','dotnet','--version'])
run('新目录复核',['compare','replacement','after','-q'])
payload=bytes(range(256))*280+b'\x00\xff\r\n'+ '中文😀'.encode();(root/'source').write_bytes(payload)
code="import os,sys;os.write(1,open('source','rb').read());os.write(2,b'err\\x00\\xff');sys.exit(7)"
run('非零记录',['--json','--out','record','--tail-bytes','13','--',sys.executable,'-c',code],1,lambda r:j(r)['result']['exit_code']==7 and not r.stderr)
assert (root/'record/stdout').read_bytes()==payload and (root/'record/stderr').read_bytes()==b'err\x00\xff'
record=(root/'record/run.json').read_bytes();assert b'RUNX_SYNTHETIC_SECRET' not in record and b'stdout_tail' not in record
run('历史失败读取成功',['show','record','--json'],check=lambda r:j(r)['result']['exit_code']==7)
for stream,data in [('stdout',payload),('stderr',b'err\0\xff')]:
 run('raw-'+stream,['output','record','--stream',stream,'--raw'],check=lambda r:r.stdout==data and not r.stderr)
 run('JSON范围-'+stream,['output','record','--stream',stream,'--offset','1','--limit','9','--json'],check=lambda r:base64.b64decode(j(r)['result']['base64'])==data[1:10])
run('raw与json冲突',['output','record','--raw','--json'],2,lambda r:not r.stdout)
run('输出读取缺记录',['output','missing','--json'],4,lambda r:j(r)['result'] is None)
run('范围溢出',['output','record','--offset','9223372036854775808','--json'],3)
run('短小tee文本保持替换解码',['--tee','--json','--',sys.executable,'-c',"import os;os.write(1,b'\\xff\\xe4\\xb8\\xad')"],check=lambda r:j(r)['ok'] and r.stderr.decode()=='�中')
run('stdin原样继承',['--out','stdin-record','--',sys.executable,'-c','import sys;sys.stdout.buffer.write(sys.stdin.buffer.read())'],data=payload,check=lambda r:(root/'stdin-record/stdout').read_bytes()==payload)
run('显式环境只在当前报告',['--env','--json','--out','env-record','--',sys.executable,'-c','pass'],check=lambda r:j(r)['result']['env']['RUNX_SYNTHETIC_SECRET']==env['RUNX_SYNTHETIC_SECRET'])
assert b'synthetic-secret' not in (root/'env-record/run.json').read_bytes()
# Linux 可以传递 90,000 字节的单个参数。控制字符在 command 和 argv 中各转义一次。
if sys.platform.startswith('linux'):
    arg = '\x01' * 90000
    child = [sys.executable, '-c', 'import os;os.write(1,b"new");os.write(2,b"err")', arg]
    run('超限记录不发布', ['--json', '--out', 'large', '--', *child], 3,
        lambda r: not r.stderr and not j(r)['ok'] and j(r)['result'] is None
        and j(r)['error']['code'] == 'invalid_out' and '命令已执行' in j(r)['error']['message'])
    assert sorted(p.name for p in (root/'large').iterdir()) == ['.runx-incomplete', 'stderr', 'stdout']
    assert (root/'large/stdout').read_bytes() == b'new' and (root/'large/stderr').read_bytes() == b'err'
    run('超限旧记录保全', ['--out', 'record', '--', *child], 3,
        lambda r: not r.stdout and '新目录' in r.stderr.decode() and len(r.stderr) < 500)
    assert (root/'record/run.json').read_bytes() == record
    assert (root/'record/stdout').read_bytes() == payload
    run('冲突优先于超限判定', ['--json', '--out', 'history', '--', *child], 3, lambda r:j(r)['error']['code']=='invalid_out')
    run('保留旧捕获',['output','history','--raw'],check=lambda r:r.stdout==b'old')
run('子进程超时',['--timeout','100ms','--json','--',sys.executable,'-c','import time;time.sleep(5)'],124,lambda r:j(r)['result']['timed_out'])
child="import subprocess,sys;subprocess.Popen([sys.executable,'-c','import time;time.sleep(2)'])"
t=time.monotonic();run('父退出后持管道超时',['--timeout','100ms','--json','--',sys.executable,'-c',child],124,lambda r:j(r)['result']['timed_out'] and time.monotonic()-t<1.8)
# stdout断管应返回1并有界结束，不能被Console吞掉。
rd,wr=os.pipe();os.close(rd)
try:
 q=subprocess.run([str(exe),'--man'],stdout=wr,stderr=subprocess.PIPE,cwd=root,env=env,timeout=8);rows.append(dict(name='stdout断管',exit=q.returncode,passed=q.returncode==1,stderr_base64=base64.b64encode(q.stderr).decode()))
 q=subprocess.run([str(exe),'compare','after','after','--byte-diff'],stdout=wr,stderr=subprocess.PIPE,cwd=root,env=env,timeout=8)
 rows.append(dict(name='定位结果断管',exit=q.returncode,passed=q.returncode==10 and '写入比较结果失败' in q.stderr.decode(),stderr_base64=base64.b64encode(q.stderr).decode()))
finally:os.close(wr)
# Ctrl+C在Windows使用独立控制台观察器；Unix此处发真实SIGINT，仅本次进程。
if os.name!='nt':
 q=subprocess.Popen([str(exe),'--out',str(root/'cancel-record'),'--json','--',sys.executable,'-c',"import pathlib,time,os;pathlib.Path('child.pid').write_text(str(os.getpid()));time.sleep(8)"],cwd=root,env=env,stdout=subprocess.PIPE,stderr=subprocess.PIPE)
 for _ in range(100):
  if (root/'child.pid').exists():break
  time.sleep(.02)
 q.send_signal(signal.SIGINT);out,err=q.communicate(timeout=8);obj=json.loads(out);rows.append(dict(name='真实SIGINT取消',exit=q.returncode,passed=q.returncode==1 and obj['result']['cancelled'],stdout_base64=base64.b64encode(out).decode(),stderr_base64=base64.b64encode(err).decode()))
run('错误后恢复',['-V'],check=lambda r:r.stdout.strip()==b'runx 0.14.0')
report=dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),records=rows,passed=sum(x['passed'] for x in rows),failed=sum(not x['passed'] for x in rows));a.report.write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8');print(json.dumps(dict(passed=report['passed'],failed=report['failed'])));sys.exit(int(bool(report['failed'])))
