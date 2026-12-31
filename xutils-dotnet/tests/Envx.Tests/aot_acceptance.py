"""指定 envx 产物的跨平台黑盒验收；环境、文件与 stdin 全为合成数据。"""
import argparse
import base64
import ctypes
import hashlib
import json
import os
import pathlib
import socket
import subprocess
import sys
import time

if len(sys.argv) > 1 and sys.argv[1] == '--cp936-child':
    request = json.load(sys.stdin)
    kernel = ctypes.windll.kernel32
    assert kernel.SetConsoleCP(936) and kernel.SetConsoleOutputCP(936)
    before = kernel.GetConsoleOutputCP()
    p = subprocess.run(request['command'], input=base64.b64decode(request['input']),
                       cwd=request['cwd'], env=request['env'], capture_output=True, timeout=5)
    json.dump(dict(actual=p.returncode, stdout=base64.b64encode(p.stdout).decode(),
                   stderr=base64.b64encode(p.stderr).decode(), console_cp=before), sys.stdout)
    sys.exit(0)

p = argparse.ArgumentParser()
p.add_argument('executable')
p.add_argument('--fixtures', required=True)
p.add_argument('--report', required=True)
p.add_argument('--version', default='0.9.2')
a = p.parse_args()
exe = pathlib.Path(a.executable).resolve()
root = pathlib.Path(a.fixtures).resolve()
root.mkdir(parents=True, exist_ok=False)
report = pathlib.Path(a.report).resolve()
win = os.name == 'nt'
sep = ';' if win else ':'
value = '中文 العربية 😀 �'
env = {'PATH': 'X:/synthetic' if win else '/synthetic', 'FOO': 'synthetic-process',
       'EMPTY': '', 'SPACE': '   ', 'CaseKey': 'case', 'Z': 'last', 'A': 'first'}
# 框架依赖产物可在诊断阶段使用；AOT 不需要该引导变量。
if os.environ.get('DOTNET_ROOT'):
    env['DOTNET_ROOT'] = os.environ['DOTNET_ROOT']
cases = []

def save():
    report.write_text(json.dumps(dict(executable=str(exe), sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),
        cwd=str(root), platform='win-x64' if win else 'linux-x64', uid=None if win else os.getuid(),
        passed=sum(c['status']=='PASS' for c in cases), failed=sum(c['status']=='FAIL' for c in cases),
        skipped=0, cases=cases), ensure_ascii=False, indent=2), encoding='utf-8')

def case(name, args, expected=0, body=b'', check=lambda out, err: True, held=False, cp936=False):
    entry = dict(name=name, command=[str(exe), *args], expected=expected,
                 input=base64.b64encode(body).decode(), held_stdin=held, status='FAIL')
    cases.append(entry)
    started = time.monotonic()
    try:
        if cp936:
            startup = subprocess.STARTUPINFO()
            startup.dwFlags = subprocess.STARTF_USESHOWWINDOW
            startup.wShowWindow = 0
            before = ctypes.windll.kernel32.GetConsoleOutputCP()
            req = dict(command=entry['command'], cwd=str(root), env=env, input=entry['input'])
            q = subprocess.run([sys.executable, str(pathlib.Path(__file__).resolve()), '--cp936-child'],
                input=json.dumps(req).encode(), capture_output=True, startupinfo=startup,
                creationflags=subprocess.CREATE_NEW_CONSOLE, timeout=12)
            assert q.returncode == 0, q.stderr
            data = json.loads(q.stdout)
            assert data['console_cp'] == 936
            assert ctypes.windll.kernel32.GetConsoleOutputCP() == before
            code, stdout, stderr = data['actual'], base64.b64decode(data['stdout']), base64.b64decode(data['stderr'])
            entry['console_cp'] = 936
        elif held:
            with subprocess.Popen(entry['command'], cwd=root, env=env, stdin=subprocess.PIPE,
                                  stdout=subprocess.PIPE, stderr=subprocess.PIPE) as q:
                try:
                    q.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    q.kill()
                    q.communicate()
                    raise
                stdout, stderr = q.communicate()
                code = q.returncode
        else:
            q = subprocess.run(entry['command'], cwd=root, env=env, input=body, capture_output=True, timeout=5)
            code, stdout, stderr = q.returncode, q.stdout, q.stderr
        entry.update(actual=code, stdout_base64=base64.b64encode(stdout).decode(), stderr_base64=base64.b64encode(stderr).decode())
        out, err = stdout.decode('utf-8', errors='strict').replace('\r\n','\n'), stderr.decode('utf-8', errors='strict').replace('\r\n','\n')
        entry.update(stdout=out, stderr=err)
        assert code == expected, (code, expected)
        assert '\x1b' not in out+err
        assert check(out, err), (out, err)
        entry['status'] = 'PASS'
    except Exception as ex:
        entry['reason'] = repr(ex)
    entry['seconds'] = time.monotonic()-started
    save()
    print(name+': '+entry['status'], flush=True)

def jvalue(expected):
    return lambda o,e: json.loads(o)['result']['value'] == expected and not e

def error(code, result_null=True):
    def validate(o,e):
        d=json.loads(o)
        return d['ok'] is False and d['error']['code']==code and (d['result'] is None if result_null else d['result'] is not None) and not e
    return validate

def write(name, body):
    (root/name).write_bytes(body if isinstance(body, bytes) else body.encode())
    return name

write('.env', 'FOO=file\nEMPTY=\nSPACE=   \nCaseKey=one\ncasekey=two\n')
write('-', 'FOO=literal-dash\n')
write('目录-العربية.env', 'FOO='+value+'\n')
write('empty.env', b'')
directory=root/'目录';directory.mkdir()
path_value=str(directory)+sep+str(directory)+sep+str(root/'missing')
write('path.env', 'PATH_LIKE='+path_value+'\n')

case('版本', ['--version'], check=lambda o,e:o=='envx '+a.version+'\n' and not e)
case('帮助', ['--help'], check=lambda o,e:all(x in o for x in ['envx PATH','envx --file - FOO','查询结果：0 已设置']) and '退出码:' not in o and not e)
case('文档组合在读取stdin前拒绝', ['--man','--file','-'], expected=2, held=True,
     check=lambda o,e:not o and '请单独使用' in e)
case('补全组合在读取stdin前拒绝', ['--completion','bash','--file','-'], expected=2, held=True,
     check=lambda o,e:not o and '请单独使用' in e)
case('关闭文档选项不会意外查询环境', ['--man=false'], expected=2,
     check=lambda o,e:not o and '请单独使用' in e)
case('关闭文档选项在读取stdin前拒绝', ['--man=false','--file','-'], expected=2, held=True,
     check=lambda o,e:not o and '请单独使用' in e)
case('示例1-合成环境列出', [], check=lambda o,e:'FOO\n' in o and '=' not in o and not e)
case('示例2-PATH', ['PATH'], check=lambda o,e:'X:/synthetic' in o if win else '/synthetic' in o)
case('示例3-process', ['--target','process','PATH'])
case('示例4-文件列出', ['--file','.env'], check=lambda o,e:o=='CaseKey\nEMPTY\nFOO\nSPACE\ncasekey\n' and not e)
case('示例5-文件查询', ['--file','.env','FOO'], check=lambda o,e:'file' in o and 'synthetic-process' not in o)
case('示例6-stdin列出', ['--file','-'], body=b'FOO=stdin\n', check=lambda o,e:o=='FOO\n' and not e)
case('示例7-stdin查询', ['--file','-','FOO'], body=b'FOO=stdin\n', check=lambda o,e:'stdin' in o and 'synthetic-process' not in o)
for key, expected in [('FOO','synthetic-process'),('EMPTY',''),('SPACE','   ')]:
    case('process-'+key,['--json',key],check=jvalue(expected))
case('未设置',['--json','ENVX_SYNTHETIC_MISSING'],1,check=error('not_set',False))
case('quiet未设置',['-q','ENVX_SYNTHETIC_MISSING'],1,check=lambda o,e:not o and not e)
case('process大小写',['--json','casekey'],0 if win else 1,check=jvalue('case') if win else error('not_set',False))
case('Ordinal列出',['--json'],check=lambda o,e:json.loads(o)['result']['variables']==[{'name':k} for k in sorted(env)] and not e)
case('quiet列出',['-q'],check=lambda o,e:o==''.join(k+'\n' for k in sorted(env)) and not e)
case('verbose列出',['-v'],check=lambda o,e:o==''.join(k+'\n' for k in sorted(env)) and not e)
case('显式列出值',['--reveal'],check=lambda o,e:o==''.join(k+'='+env[k].replace('\\','\\\\')+'\n' for k in sorted(env)) and not e)
case('显式列出值JSON',['--reveal','--json'],check=lambda o,e:json.loads(o)['result']['variables']==[{'name':k,'value':env[k]} for k in sorted(env)] and not e)
case('拒绝不相容的列出值选项后不读stdin',['--file','-','--reveal','FOO'],expected=2,held=True,check=lambda o,e:not o and '--reveal' in e)
case('quiet覆盖verbose',['-q','-vv','FOO'],check=lambda o,e:o=='synthetic-process\n' and not e)
case('verbose查询',['-vv','FOO'],check=lambda o,e:'source       process' in o and 'length' in o and not e)
for target in ['user','machine']:
    # 只读明确非敏感既有名称 PATH，不枚举；Windows 与 BCL/注册表只读基准比较。
    if win:
        import winreg
        hive=winreg.HKEY_CURRENT_USER if target=='user' else winreg.HKEY_LOCAL_MACHINE
        key='Environment' if target=='user' else r'SYSTEM\CurrentControlSet\Control\Session Manager\Environment'
        try:
            with winreg.OpenKey(hive,key) as h: expected=winreg.QueryValueEx(h,'PATH')[0]
        except FileNotFoundError: expected=None
        case(target+'非敏感名称',['--json','--target',target,'PATH'],0 if expected is not None else 1,
             check=jvalue(expected) if expected is not None else error('not_set',False))
    else:
        case(target+'非Windows',['--json','--target',target,'PATH'],3,check=error('unsupported_target'))
for target in ['Process','','unknown']:
    case('非法目标-'+target,['--json','--target',target,'FOO'],3,check=error('invalid_target'))
case('文件大小写',['--json','--file','.env','foo'],1,check=error('not_set',False))
for name, body in [('BOM',b'\xef\xbb\xbfFOO=bom\n'),('LF',b'FOO=ok\nB=2\n'),('CRLF',b'FOO=ok\r\nB=2\r\n'),('CR',b'FOO=ok\rB=2\r'),('重复键',b'FOO=old\nFOO=last\n'),('U+FFFD','FOO=�\n'.encode()),('Unicode','FOO='+value+'\n')]:
    if isinstance(body,str):body=body.encode()
    expected='bom' if name=='BOM' else 'last' if name=='重复键' else '�' if name=='U+FFFD' else value if name=='Unicode' else 'ok'
    filename=write(name+'.env',body)
    for source,args in [('file',['--file',filename]),('stdin',['--file','-'])]:
        case(source+'-'+name,['--json',*args,'FOO'],body=body,check=jvalue(expected))
for whitespace in ['\u2003','\u00a0','\v\f']:
    body=(whitespace+'\n'+whitespace+'# synthetic\nFOO='+whitespace+'literal'+whitespace+'\n').encode()
    filename=write('whitespace.env',body)
    for source,args in [('file',['--file',filename]),('stdin',['--file','-'])]:
        case(source+'-trim-'+repr(whitespace),['--json',*args,'FOO'],body=body,check=jvalue(whitespace+'literal'+whitespace))
for i, body in enumerate([b'FOO=secret\nBAD=\xff',b'FOO=\xe4\xb8',b'\xef\xbb\xbfFOO=\xc0\x80',b'\xff\xfeF\0=\0x\0',b'\xff\xfe\0\0']):
    filename=write('bad.env',body)
    for source,args in [('file',['--file',filename]),('stdin',['--file','-'])]:
        case(source+'-坏编码-'+str(i),['--json',*args],3,body=body,check=lambda o,e:error('invalid_encoding')(o,e) and 'secret' not in o+e)
body = b'-="sample\0one"\n--demo=second\n-Name=\n'
filename = write('dash.env', body)
for source, args in [('file', ['--file', filename]), ('stdin', ['--file', '-'])]:
    case(source+'-列出减号键', ['--json', *args], body=body,
         check=lambda o,e: not e and json.loads(o)['result']['variables'] == [
             {'name': '-'}, {'name': '--demo'}, {'name': '-Name'}])
    case(source+'-单减号键值保真', ['--json', *args, '--', '-'], body=body, check=jvalue('"sample\0one"'))
    case(source+'-减号前缀', [*args, '-q', '--', '--demo'], body=body, check=lambda o,e: o == 'second\n' and not e)
    case(source+'-减号键批查', [*args, '--check', '--', '-', '--demo', '-Name'], body=body,
         check=lambda o,e: not e and o == 'non_empty\t-\nnon_empty\t--demo\nempty\t-Name\n')
for body in [b'FOO=ENVX_SYNTHETIC_SECRET\nINVALID_ENVX_SYNTHETIC_SECRET\n',b'export FOO=ENVX_SYNTHETIC_SECRET\n',b'=ENVX_SYNTHETIC_SECRET\n',
             b'ENTRY=ok\r\nENTRY\0ONE=ENVX_SYNTHETIC_SECRET\n']:
    filename=write('bad-line.env',body)
    for source,args in [('file',['--file',filename]),('stdin',['--file','-'])]:
        case(source+'-坏行不泄漏-'+str(len(cases)),['--json',*args],3,body=body,check=lambda o,e:error('invalid_line')(o,e) and 'ENVX_SYNTHETIC_SECRET' not in o+e)
case('人类错误不泄漏',['--file','bad-line.env'],3,check=lambda o,e:not o and 'envx:' in e and 'ENVX_SYNTHETIC_SECRET' not in e)
for source,args in [('file',['--file','empty.env']),('stdin',['--file','-'])]:
    case(source+'空流列出',['--json',*args],check=lambda o,e:json.loads(o)['result']['variables']==[] and not e)
    case(source+'不回退process',['--json',*args,'FOO'],1,check=error('not_set',False))
case('精确./-',['--json','--file','./-','FOO'],held=True,check=jvalue('literal-dash'))
case('split结果',['--json','--split','--file','path.env','PATH_LIKE'],check=lambda o,e:(lambda r:r['count']==3 and r['missing']==1 and r['duplicates']==1 and r['entries'][1]['duplicate_of']==1)(json.loads(o)['result']) and not e)
case('split quiet',['-q','--split','--file','path.env','PATH_LIKE'],check=lambda o,e:o==path_value.replace(sep,'\n')+'\n' and not e)
case('stdin split',['--json','--split','--file','-','PATH_LIKE'],body=('PATH_LIKE='+path_value).encode(),check=lambda o,e:json.loads(o)['result']['duplicates']==1)
case('Unicode路径',['--json','--file','目录-العربية.env','FOO'],check=jvalue(value))
case('Unicode quiet',['-q','--file','目录-العربية.env','FOO'],check=lambda o,e:o==value+'\n' and not e)
for args, expected, code in [(['--file','-','--target','process','FOO'],2,'usage'),(['--file','-','--split'],2,'usage'),(['--file','-',''],3,'invalid_name'),(['--file','-','   '],3,'invalid_name'),(['--file','-','-'],3,'invalid_name'),(['--file','-','A=B'],3,'invalid_name'),(['--file','-','--unknown'],2,'usage'),(['--file'],2,None),(['--target'],2,None),(['FOO','BAR'],2,None)]:
    case('提前错误-'+repr(args),['--json',*args],expected,held=True,check=error(code) if code else lambda o,e:bool(e))
for args in [['--split'],['A=B']]:
    case('文件错误优先-'+str(args),['--json','--file','missing.env',*args],4,held=True,check=error('not_found'))
for path in ['missing.env',str(directory)]:
    case('不存在或目录-'+path,['--json','--file',path],4,held=True,check=error('not_found'))
case('空白路径',['--json','--file','   '],3,held=True,check=error('invalid_path'))
case('非法路径按平台',['--json','--file','bad|name.env'],3 if win else 4,check=error('invalid_path' if win else 'not_found'))
if win:
    for device in ['NUL',r'\\.\NUL']:
        case('设备-'+device,['--json','--file',device],4,held=True,check=error('not_found'))
    # 自建命名管道仅用于文件类型拒绝；服务端保持未连接，客户端不得等待正文。
    kernel=ctypes.windll.kernel32
    kernel.CreateNamedPipeW.restype=ctypes.c_void_p
    pipe_name=r'\\.\pipe\envx-verify-'+str(os.getpid())
    pipe=kernel.CreateNamedPipeW(pipe_name,3,0,1,4096,4096,0,None)
    assert pipe != ctypes.c_void_p(-1).value
    try:case('Windows命名管道打开前拒绝',['--json','--file',pipe_name],4,held=True,check=error('not_found'))
    finally:kernel.CloseHandle(ctypes.c_void_p(pipe))
    locked=root/'locked.env' ;locked.write_text('TOKEN=ENVX_SYNTHETIC_SECRET')
    kernel=ctypes.windll.kernel32
    kernel.CreateFileW.restype=ctypes.c_void_p
    handle=kernel.CreateFileW(str(locked),0x80000000,0,None,3,0,None)
    assert handle != ctypes.c_void_p(-1).value
    try:
        case('Windows共享拒读',['--json','--file',str(locked)],5,check=lambda o,e:error('permission_denied')(o,e) and 'ENVX_SYNTHETIC_SECRET' not in o+e)
        case('名称清单-Windows共享拒读',['--json','--check','--names-from',str(locked)],5,
             check=lambda o,e:error('permission_denied')(o,e) and 'ENVX_SYNTHETIC_SECRET' not in o+e)
    finally:kernel.CloseHandle(ctypes.c_void_p(handle))
    for args in [['--json','--file','目录-العربية.env','FOO'],['-q','--file','目录-العربية.env','FOO'],['--json','--file','-','FOO'],['--no-color','-v','--file','目录-العربية.env','FOO']]:
        case('受控CP936-'+repr(args),args,body=('FOO='+value).encode(),cp936=True,check=jvalue(value) if '--json' in args else (lambda o,e:value in o and 'source' in o and not e) if '-v' in args else lambda o,e:o==value+'\n' and not e)
else:
    assert os.getuid()!=0
    denied=root/'denied.env';denied.write_text('TOKEN=ENVX_SYNTHETIC_SECRET');denied.chmod(0)
    try:
        case('Linux权限',['--json','--file',str(denied)],5,check=lambda o,e:error('permission_denied')(o,e) and 'ENVX_SYNTHETIC_SECRET' not in o+e)
        case('名称清单-Linux权限',['--json','--check','--names-from',str(denied)],5,
             check=lambda o,e:error('permission_denied')(o,e) and 'ENVX_SYNTHETIC_SECRET' not in o+e)
    finally:denied.chmod(0o600)
    fifo=root/'fifo';os.mkfifo(fifo)
    sock=socket.socket(socket.AF_UNIX);sock.bind(str(root/'socket'))
    try:
        for name,target in [('regular-link','.env'),('fifo-link','fifo'),('dir-link','目录'),('broken-link','absent')]:
            (root/name).symlink_to(target)
        case('普通文件链接',['--json','--file','regular-link','FOO'],check=jvalue('file'))
        for path in ['fifo','fifo-link','socket','dir-link','broken-link','/dev/null','/dev/zero','/dev/tty']:
            case('非普通文件-'+path,['--json','--file',path],4,held=True,check=error('not_found'))
            case('名称清单-非普通文件-'+path,['--json','--check','--names-from',path],4,held=True,check=error('not_found'))
        # 用目录作为 stdin 文件描述符制造真实 read(2) EISDIR，确保不是空流。
        fd=os.open(root,os.O_RDONLY)
        try:
            for title,args in [('真实stdin读失败',['--file','-']), ('名称清单-真实stdin读失败',['--check','--names-from','-'])]:
                command=[str(exe),'--json',*args]
                q=subprocess.run(command,stdin=fd,capture_output=True,env=env,cwd=root,timeout=5)
                ok=q.returncode==1 and error('io_error')(q.stdout.decode(),q.stderr.decode())
                cases.append(dict(name=title,command=command,expected=1,actual=q.returncode,status='PASS' if ok else 'FAIL',
                                  stdout_base64=base64.b64encode(q.stdout).decode(),stderr_base64=base64.b64encode(q.stderr).decode(),
                                  stdout=q.stdout.decode(),stderr=q.stderr.decode()))
        finally:os.close(fd)
    finally:sock.close()
save()
sys.exit(1 if any(c['status']!='PASS' for c in cases) else 0)
