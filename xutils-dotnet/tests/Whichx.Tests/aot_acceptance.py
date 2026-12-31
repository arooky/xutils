"""whichx 指定产物验收；只使用合成环境/文件，从不启动候选。"""
import argparse
import base64
import ctypes
import hashlib
import itertools
import json
import os
from pathlib import Path
import socket
import subprocess
import sys
import time

if len(sys.argv)>1 and sys.argv[1]=='--cp936-child':
    req=json.load(sys.stdin)
    k=ctypes.windll.kernel32
    assert k.SetConsoleCP(936) and k.SetConsoleOutputCP(936)
    before=[k.GetConsoleCP(),k.GetConsoleOutputCP()]
    p=subprocess.run(req['command'],cwd=req['cwd'],env=req['env'],input=base64.b64decode(req['input']),capture_output=True,timeout=8)
    json.dump(dict(code=p.returncode,out=base64.b64encode(p.stdout).decode(),err=base64.b64encode(p.stderr).decode(),before=before,after=[k.GetConsoleCP(),k.GetConsoleOutputCP()]),sys.stdout)
    sys.exit(0)

p=argparse.ArgumentParser()
p.add_argument('--marker-dir');p.add_argument('executable');p.add_argument('--fixtures',required=True);p.add_argument('--report',required=True);p.add_argument('--version',default='0.7.8')
a=p.parse_args();exe=Path(a.executable).resolve();root=Path(a.fixtures).resolve();root.mkdir(parents=True,exist_ok=False)
report=Path(a.report).resolve();win=os.name=='nt';sep=';' if win else ':';ext='.EXE' if win else '';cases=[]
# 环境只包含测试所需的合成数据，框架依赖诊断产物沿用私有运行时引导。
env={'PATH':'','PATHEXT':'.CMD;.EXE','NO_COLOR':'1'}
if os.environ.get('DOTNET_ROOT'):env['DOTNET_ROOT']=os.environ['DOTNET_ROOT']

def save():
    report.write_text(json.dumps(dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),platform='win-x64' if win else 'linux-x64',uid=None if win else os.getuid(),cwd=str(root),passed=sum(c['status']=='PASS' for c in cases),failed=sum(c['status']=='FAIL' for c in cases),skipped=0,cases=cases),ensure_ascii=False,indent=2),encoding='utf-8')

def case(name,args,expected=0,body=b'',check=lambda o,e:True,cp936=False,held=False):
    c=dict(name=name,command=[str(exe),*args],expected=expected,input=base64.b64encode(body).decode(),status='FAIL');cases.append(c);start=time.monotonic()
    try:
        if cp936:
            si=subprocess.STARTUPINFO();si.dwFlags=subprocess.STARTF_USESHOWWINDOW;si.wShowWindow=0
            before=[ctypes.windll.kernel32.GetConsoleCP(),ctypes.windll.kernel32.GetConsoleOutputCP()]
            q=subprocess.run([sys.executable,str(Path(__file__).resolve()),'--cp936-child'],input=json.dumps(dict(command=c['command'],cwd=str(root),env=env,input=c['input'])).encode(),capture_output=True,startupinfo=si,creationflags=subprocess.CREATE_NEW_CONSOLE,timeout=15)
            assert q.returncode==0,q.stderr
            d=json.loads(q.stdout);code,out,err=d['code'],base64.b64decode(d['out']),base64.b64decode(d['err']);c['console']=d['before'];c['console_after']=d['after']
            assert before==[ctypes.windll.kernel32.GetConsoleCP(),ctypes.windll.kernel32.GetConsoleOutputCP()]
            assert d['before']==d['after'], '产品不得改写共享控制台代码页'
        elif held:
            q=subprocess.Popen(c['command'],cwd=root,env=env,stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE,creationflags=subprocess.CREATE_NO_WINDOW if win else 0)
            try:q.wait(timeout=5)
            except subprocess.TimeoutExpired:q.kill();q.communicate();raise
            out,err=q.communicate();code=q.returncode
        else:
            q=subprocess.run(c['command'],cwd=root,env=env,input=body,capture_output=True,timeout=5,creationflags=subprocess.CREATE_NO_WINDOW if win else 0)
            code,out,err=q.returncode,q.stdout,q.stderr
        c.update(actual=code,stdout_base64=base64.b64encode(out).decode(),stderr_base64=base64.b64encode(err).decode())
        o=out.decode('utf-8',errors='strict').replace('\r\n','\n');e=err.decode('utf-8',errors='strict').replace('\r\n','\n');c.update(stdout=o,stderr=e)
        assert code==expected,(code,expected)
        assert '\x1b' not in o+e
        assert check(o,e),(o,e)
        c['status']='PASS'
    except Exception as x:c['reason']=repr(x)
    c['seconds']=time.monotonic()-start;save();print(name+': '+c['status'],flush=True)
    return c

def write(path,data):
    path=Path(path);path.parent.mkdir(parents=True,exist_ok=True);path.write_bytes(data if isinstance(data,bytes) else data.encode());return path

def candidate(directory,name,data=None):
    f=write(directory/(name+ext),data or (b'@echo marker>EXECUTED\r\n' if win else b'#!/bin/sh\necho marker>EXECUTED\n'))
    if not win:f.chmod(0o755)
    return f

def snapshot(name,path,pathext='.CMD;.EXE'):
    return write(root/name,json.dumps(dict(path=path,pathext=pathext),ensure_ascii=False))

def errcode(code,has_result=False):
    return lambda o,e:not e and json.loads(o)['error']['code']==code and json.loads(o)['ok'] is False and (json.loads(o)['result'] is not None)==has_result

def result(o):return json.loads(o)['result']

b1=root/'bin one';b2=root/'目录 العربية 😀';b1.mkdir();b2.mkdir()
selected=candidate(b1,'probe');second=candidate(b2,'probe')
for name in ['dotnet','git','python','path']:candidate(b1,name)
uc=candidate(b2,'工具😀')
env['PATH']=str(b1)+sep+str(b2);env['PATHEXT']='.EXE;.CMD'
snap=snapshot('terminal-a.json',env['PATH'],env['PATHEXT'])
write(root/'tools.txt','dotnet\npython\n')
case('版本',['--version'],check=lambda o,e:o=='whichx '+a.version+'\n' and not e)
for command in [[],['resolve'],['path'],['completion'],['man']]:
    case('帮助-'+('/'.join(command) or 'root'),command+['--help'],check=lambda o,e:'示例:' in o and '退出码:' in o and not e)
# 逐条帮助示例。管道的上游是私有tools.txt，man阅读器另外验证；不修改profile。
examples=[['git'],['-a','git'],['--','path'],['resolve','dotnet'],['path','--missing'],['resolve','dotnet','-q'],['resolve','git','--json'],['resolve','python','--all'],['resolve','python','--all','-q'],['resolve','python','--trace'],['resolve','dotnet','--probe-version'],['resolve','dotnet','--stat'],['resolve','dotnet','--hash'],['resolve','dotnet','--relative'],['resolve','python','--why'],['resolve','python','--all','--why'],['resolve','python','--why','--json'],['resolve','dotnet','--env','terminal-a.json'],['resolve','-'],['resolve','-','--json'],['path'],['path','--duplicates','--json'],['completion','bash'],['completion','pwsh'],['man'],['man']]
for i,args in enumerate(examples):case('帮助示例-'+str(i+1),args,body=(root/'tools.txt').read_bytes() if args[:2]==['resolve','-'] else b'')
case('候选序与双轨模型',['resolve','probe','--json'],check=lambda o,e:result(o)['selected']==str(selected) and [c['path'] for c in result(o)['candidates']]==[str(selected),str(second)] and not e)
case('quiet',['resolve','probe','-q'],check=lambda o,e:o==str(selected)+'\n' and not e)
case('all-quiet',['resolve','probe','--all','-q'],check=lambda o,e:o==str(selected)+'\n'+str(second)+'\n' and not e)
case('all-报告',['resolve','probe','--all'],check=lambda o,e:'Selected:\n  '+str(selected) in o and 'shadowed by 1' in o and str(second) in o and not e)
case('all-不改变JSON',['resolve','probe','--all','--json'],check=lambda o,e:[c['path'] for c in result(o)['candidates']]==[str(selected),str(second)] and set(result(o))=={'command','selected','candidates'} and not e)
case('verbose',['resolve','probe','-vv','-q'],check=lambda o,e:o==str(selected)+'\n' and not e)
case('verbose通道',['resolve','probe','-vv'],check=lambda o,e:'Selected:' in o and 'PATH' in e and '探测' in e)
case('未命中',['resolve','missing','--why','--json'],1,check=lambda o,e:errcode('not_found',True)(o,e) and result(o)['lookup']['scope']=='process_path' and 'selection' not in result(o))
for invalid in ['',r'a\b','a/b']:
    case('非法命令-'+repr(invalid),['resolve',invalid,'--json'],3,check=errcode('invalid_command_name'))
case('JSONL混合',['resolve','-','--why','--json'],3,body='probe\nmissing\na/b\n\n \n工具😀\n'.encode(),check=lambda o,e:len(o.splitlines())==4 and json.loads(o.splitlines()[0])['selected']==str(selected) and json.loads(o.splitlines()[1])['selected'] is None and json.loads(o.splitlines()[2])['error']['code']=='invalid_command_name' and json.loads(o.splitlines()[3])['command']=='工具😀' and not e)
case('批处理错误继续',['resolve','-'],3,body=b'probe\na/b\nmissing\nprobe\n',check=lambda o,e:o.count('probe ->')==2 and 'a/b' in e and 'missing' in e)
for args,text in [(['resolve','probe','-q','-0'],str(selected)+'\0'),(['resolve','probe','--all','-q','-0'],str(selected)+'\0'+str(second)+'\0'),(['path','-q','-0'],str(b1)+'\0'+str(b2)+'\0')]:
    case('NUL-'+repr(args),args,check=lambda o,e,t=text:o==t and not e)
case('批处理NUL',['resolve','-','-q','-0'],body=b'probe\nprobe\n',check=lambda o,e:o==(str(selected)+'\0')*2 and not e)
# enrichment全部32组合，why/all始终叠加；哈希与实际私有字节比较。
axes=['--stat','--hash','--relative','--trace','--probe-version']
for mask in range(32):
    flags=[f for i,f in enumerate(axes) if mask&(1<<i)]
    def validate(o,e,flags=flags):
        d=result(o);c=d['candidates'][0]
        return not e and d['selected']==str(selected) and d['lookup']['scope']=='process_path' and all((key in c)==(flag in flags) for flag,key in zip(axes,['size_bytes','content_hash','relative','trace','file_version'])) and ('--stat' not in flags or c['size_bytes']==selected.stat().st_size) and ('--hash' not in flags or c['content_hash']==hashlib.sha256(selected.read_bytes()).hexdigest()[:16]) and ('--relative' not in flags or c['relative']==os.path.relpath(selected,root))
    case('组合-'+str(mask),['resolve','probe','--why','--all','--json',*flags],check=validate)
# PATH重复与缺失计数、过滤并集与原序。
snapshot('diagnostics.json',str(b1)+sep+str(root/'missing')+sep+str(b1))
for flags,indices in [([], [1,2,3]),(['--missing'],[2]),(['--duplicates'],[3]),(['--missing','--duplicates'],[2,3])]:
    case('path过滤-'+repr(flags),['path','--env','diagnostics.json','--json',*flags],1,check=lambda o,e,indices=indices:json.loads(o)['ok'] and not e and result(o)['missing_count']==1 and result(o)['duplicate_count']==1 and [x['index'] for x in result(o)['entries']]==indices)
case('why重复',['resolve','probe','--env','diagnostics.json','--why','--json'],check=lambda o,e:result(o)['candidates'][1]['shadow']==dict(kind='duplicate_path_entry',by=1) and result(o)['lookup']['scope']=='env_snapshot' and not e)
snapshot('relative.json','bin one'+sep+'目录 العربية 😀')
case('捕获cwd相对PATH',['resolve','probe','--env','relative.json','--relative','--json'],check=lambda o,e:result(o)['selected']==str(selected) and result(o)['candidates'][0]['relative']==os.path.relpath(selected,root) and not e)
case('path相对项保留',['path','--env','relative.json','-q'],check=lambda o,e:o=='bin one\n目录 العربية 😀\n' and not e)
# env解码与类型，resolve/path同错误映射。
# 两处同名候选都能单独选中。直接写键名，避免字典先合并重复字段。
for i, target in enumerate([selected, second]):
    lookup = write(root/f'single-{i}.json', json.dumps(
        {'PATH': target.parent.name, 'extra': {'path': 'ignored'}, **({'PATHEXT': '.EXE'} if i else {})}))
    case(f'快照单一搜索目录-{i}', ['--json', '--env', lookup.name, 'probe'],
         check=lambda o,e,t=target: not e and result(o)['selected'] == str(t))

def duplicate_error(o, e):
    return (errcode('invalid_env_file')(o, e) and
            all(value not in json.loads(o)['error']['message'] for value in [b1.name, b2.name, '.private']))

left, right = json.dumps(b1.name), json.dumps(b2.name)
for i, fields in enumerate([
    f'"path":{left},"path":{right}',
    f'"PATH":{left},"path":{right}',
    f'"path":{right},"PATH":{left}',
    rf'"path":{left},"p\u0061th":{right}',
]):
    lookup = write(root/f'duplicate-{i}.json', '{' + fields + '}')
    case(f'快照重复字段-{i}', ['--json', '--env', lookup.name, 'probe'], 3, check=duplicate_error)

duplicate_ext = write(root/'duplicate-ext.json', rf'{{"path":{left},"PATHEXT":".private","path\u0065xt":".EXE"}}')
case('快照重复扩展名字段', ['--json', '--env', duplicate_ext.name, 'probe'], 3, check=duplicate_error)
case('重复字段先于stdin失败', ['resolve', '-', '--json', '--env', duplicate_ext.name], 3,
     check=duplicate_error, held=True)
case('重复扩展名字段诊断', ['path', '--env', duplicate_ext.name], 3,
     check=lambda o,e: not o and 'pathext' in e and '.private' not in e and b1.name not in e)
# 合法快照末尾加空格。超出边界的唯一差别是一个字节，BOM 一同计入。
limit=write(root/'limit.json',(b'\xef\xbb\xbf'+snap.read_bytes()).ljust(8*1024*1024,b' '))
case('快照含BOM恰好8MiB',['resolve','probe','--env',limit.name,'--json'],check=lambda o,e:result(o)['selected']==str(selected) and not e)
with limit.open('ab') as f:f.write(b' ')
case('超限快照先于stdin失败',['resolve','-','--env',limit.name,'--json'],3,check=errcode('invalid_env_file'),held=True)
case('超限快照静默诊断',['path','-q','--env',limit.name],3,check=lambda o,e:not o and '8 MiB' in e)
if not win:
    sub=root/'target'/'sub';sub.mkdir(parents=True)
    (root/'jump').symlink_to(sub,target_is_directory=True)
    # 错误的词法折叠将打开无写端的 FIFO。case 对子进程设置 5 秒超时。
    os.mkfifo(root/'unfolded.json')
    write(root/'target'/'unfolded.json',snap.read_bytes())
    case('链接后跟父目录',['resolve','probe','--env','jump/../unfolded.json','--json'],check=lambda o,e:result(o)['selected']==str(selected) and not e)
text=json.dumps(dict(path=env['PATH']),ensure_ascii=False)
encodings=[('utf8',b'', 'utf-8'),('utf8bom',b'\xef\xbb\xbf','utf-8'),('utf16le',b'\xff\xfe','utf-16-le'),('utf16be',b'\xfe\xff','utf-16-be'),('utf32le',b'\xff\xfe\0\0','utf-32-le'),('utf32be',b'\0\0\xfe\xff','utf-32-be')]
for name,bom,encoding in encodings:
    write(root/(name+'.json'),bom+text.encode(encoding))
    case('合法BOM-'+name,['resolve','probe','--env',name+'.json','--json'],check=lambda o,e:result(o)['selected']==str(selected) and not e)
bad=[b'',b'\xff',b'\xef\xbb',b'{"path":"\xc3"}',b'\xff\xfe{',b'\xfe\xff\xd8\0',b'\xff\xfe\0\0{',b'\0\0\xfe\xff\0\0\xd8\0',b'{}',b'[]',b'{"path":7}',b'null']
for i,data in enumerate(bad):
    write(root/('bad'+str(i)),data)
    for cmd in [['path'],['resolve','-']]:case('非法快照-'+str(i)+'-'+cmd[0],[*cmd,'--env','bad'+str(i),'--json'],3,check=errcode('invalid_env_file'),held=cmd[0]=='resolve')
write(root/'replacement.json',json.dumps(dict(path=str(b1),extra='�'),ensure_ascii=False))
case('合法替换字符',['resolve','probe','--env','replacement.json','--json'],check=lambda o,e:result(o)['selected']==str(selected) and not e)
for path in ['',str(root/'missing.json'),str(b1),str(root/('env|snap.json' if win else 'a'*256))]:
    for cmd in [['path'],['resolve','-']]:case('缺失非法路径-'+repr(path)+'-'+cmd[0],[*cmd,'--env',path,'--json'],4,check=errcode('env_file_not_found'),held=cmd[0]=='resolve')
for args in [[],['resolve'],['--unknown-option'],['resolve','probe','--bogus'],['completion','fish'],['man','extra'],['man','--json'],['man','-0'],['completion','bash','--json'],['completion','bash','-0'],['resolve','probe','--json','-0']]+[[c,'--'+f] for c in ['path','man'] for f in ['stat','hash','relative','why','trace','probe-version']]:
    case('用法-'+repr(args),args,2,check=lambda o,e:not o and bool(e))
# 工件LF与全命令面、版本、保留选项；不安装。
for shell in ['bash','zsh','pwsh']:
    c=case('补全-'+shell,['completion',shell],check=lambda o,e:all(x in o for x in ['resolve','path','completion','man','--why','--hash','--zero']) and not e)
    if 'stdout_base64' in c:
        raw=base64.b64decode(c['stdout_base64']);assert b'\r' not in raw;write(root/('completion.'+shell),raw)
c=case('man工件',['man'],check=lambda o,e:o.startswith('.TH WHICHX') and 'whichx '+a.version in o and all(x in o for x in ['EXIT STATUS','resolve','completion','124']) and not e)
if 'stdout_base64' in c:
    raw=base64.b64decode(c['stdout_base64']);assert b'\r' not in raw;write(root/'whichx.1',raw)
case('Unicode',['resolve','工具😀','--json'],check=lambda o,e:result(o)['selected']==str(uc) and not e)
if win:
    for device in ['NUL',r'\\.\NUL']:
        for cmd in [['path'],['resolve','-']]:case('Windows设备-'+device+'-'+cmd[0],[*cmd,'--env',device,'--json'],3,check=errcode('invalid_env_file'),held=cmd[0]=='resolve')
    cmd=write(b1/'probe.CMD',b'@echo marker>EXECUTED\r\n');env['PATHEXT']='.CMD;.EXE'
    case('PATHEXT声明序',['resolve','PrObE','--why','--json'],check=lambda o,e:result(o)['selected'].endswith('PrObE.CMD') and result(o)['candidates'][1]['shadow']['kind']=='later_pathext' and not e)
    case('含已知扩展只精确',['resolve','probe.exe','--json'],check=lambda o,e:len(result(o)['candidates'])==2 and result(o)['selected'].endswith('probe.exe') and not e)
    candidate(b1,'tool.ext');write(b1/'tool.ext',b'data')
    case('未知扩展精确优先',['resolve','tool.ext','--json'],check=lambda o,e:result(o)['selected']==str(b1/'tool.ext') and len(result(o)['candidates'])==2 and not e)
    env['PATHEXT']='.EXE;.CMD'
    for args,body,check in [(['resolve','工具😀','--json'],b'',lambda o,e:result(o)['selected']==str(uc) and not e),(['resolve','工具😀','-q'],b'',lambda o,e:o==str(uc)+'\n' and not e),(['resolve','-','--json'],'工具😀\n'.encode(),lambda o,e:json.loads(o)['selected']==str(uc) and not e),(['resolve','a/😀'],b'',lambda o,e:not o and '😀' in e)]:
        case('CP936管道字节（非屏幕）-'+repr(args),args,3 if 'a/😀' in args else 0,body=body,check=check,cp936=True)
else:
    assert os.getuid()!=0, 'Unix 权限专项必须使用普通用户'
    # 无权进入的目录不能借 .. 折叠成 cwd，再误选同名文件。
    candidate(root,'probe')
    locked=root/'closed'
    locked.mkdir()
    snapshot('parents.json','closed/..:bin one')
    locked.chmod(0)
    try:
        assert not os.access(locked/'..',os.F_OK)
        case('无权读取目录仍按目录处理',['path','--env','closed','--json'],4,check=errcode('env_file_not_found'))
        case('目录无搜索权限时保留回退序号',['resolve','probe','--env','parents.json','--why','--json'],
             check=lambda o,e:not e and result(o)['selected']==str(selected)
             and result(o)['selection']['path_index']==2 and len(result(o)['candidates'])==1)
        case('目录无搜索权限时诊断原条目',['path','--env','parents.json','--json'],1,
             check=lambda o,e:not e and result(o)['missing_count']==1
             and result(o)['entries'][0]['directory']=='closed/..' and not result(o)['entries'][0]['exists'])
    finally:
        locked.chmod(0o700)
    denied=candidate(b1,'blocked')
    denied.chmod(0o611)
    assert not os.access(denied,os.X_OK)
    (b1/'alias').symlink_to(denied.name)
    for name in ['blocked','alias']:
        case('无权执行-'+name,[name,'--json'],1,check=lambda o,e:errcode('not_found',True)(o,e) and result(o)['selected'] is None and result(o)['candidates']==[])
    fallback=candidate(b2,'blocked')
    case('跳过无权执行的同名文件',['-a','blocked'],check=lambda o,e:o==str(fallback)+'\n' and not e)
    case('跳过无权执行的链接',['resolve','alias','--trace','--hash','--json'],1,check=errcode('not_found',True))
    case('保留候选原序号',['resolve','blocked','--why','--json'],check=lambda o,e:not e and result(o)['selected']==str(fallback) and result(o)['selection']['path_index']==2 and result(o)['candidates']==[dict(path=str(fallback),directory=str(b2),path_index=2)])
    denied.chmod(0o100)
    case('恢复执行权限后重新命中',['blocked','alias'],check=lambda o,e:not e and o==str(denied)+'\n'+str(b1/'alias')+'\n')
    noexec=write(b1/'noexec','data');noexec.chmod(0o644)
    case('无执行位',['resolve','noexec','--json'],1,check=errcode('not_found',True))
    case('大小写敏感',['resolve','PROBE','--json'],1,check=errcode('not_found',True))
    back=root/'back\\';back.mkdir();bp=candidate(back,'probe');snapshot('back.json',str(back))
    case('Unix反斜杠目录名',['resolve','probe','--env','back.json','--json'],check=lambda o,e:result(o)['selected']==str(bp) and not e)
    (b1/'link').symlink_to(selected.name)
    case('候选链接',['resolve','link','--trace','--json'],check=lambda o,e:result(o)['candidates'][0]['trace']['type']=='symlink' and result(o)['candidates'][0]['trace']['target']==str(selected) and not e)
    (root/'env-link').symlink_to(snap.name)
    case('普通快照链接',['path','--env','env-link','--json'],check=lambda o,e:json.loads(o)['ok'] and not e)
    sock=socket.socket(socket.AF_UNIX);sock.bind(str(root/'env-socket'))
    os.mkfifo(root/'env-fifo');(root/'fifo-link').symlink_to('env-fifo')
    (root/'device-link').symlink_to('/dev/null');(root/'socket-link').symlink_to('env-socket')
    unreadable=write(root/'unreadable.json',text);unreadable.chmod(0)
    for path in ['env-fifo','fifo-link','env-socket','socket-link','/dev/null','device-link','unreadable.json']:
        for cmd in [['path'],['resolve','-']]:case('非普通不可读-'+path+'-'+cmd[0],[*cmd,'--env',path,'--json'],3,check=errcode('invalid_env_file'),held=cmd[0]=='resolve')
    # FIFO具有x位仍不是常规文件，必须在enrichment读取之前排除。
    os.mkfifo(b1/'executable-fifo',0o755)
    for flags in [[],['--trace'],['--hash'],['--probe-version']]:case('候选FIFO-'+repr(flags),['resolve','executable-fifo','--json',*flags],1,check=errcode('not_found',True))
    sock.close();unreadable.chmod(0o600)
if a.marker_dir:
    import shutil
    marker=root/'marker';shutil.copytree(a.marker_dir,marker)
    env['PATH']=str(marker)
    marker_exe=marker/('marker.exe' if win else 'marker')
    def marker_check(o,e):
        c=result(o)['candidates'][0]
        return not e and result(o)['selected']==str(marker/('marker.EXE' if win else 'marker')) and (c['file_version']=='9.8.7.6' if win else c['file_version'] is None) and c['content_hash']==hashlib.sha256(marker_exe.read_bytes()).hexdigest()[:16] and not (root/'EXECUTED').exists()
    case('自建可执行PE版本不执行',['resolve','marker','--trace','--probe-version','--stat','--hash','--relative','--why','--json'],check=marker_check)
    env['PATH']=str(b1)+sep+str(b2)
case('零执行标记',['resolve','probe','--trace','--probe-version','--stat','--hash','--relative','--why','--json'],check=lambda o,e:result(o)['selected']==str(selected) and not (root/'EXECUTED').exists() and not e)
assert not (root/'EXECUTED').exists(),'候选被执行'
save();sys.exit(1 if any(c['status']=='FAIL' for c in cases) else 0)
