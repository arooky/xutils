"""pathx 指定产物的双平台黑盒验收；所有文件、链接和 shell 接收器均为私有合成数据。"""
import argparse
import base64
import ctypes
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import time

# 本脚本 CP936 场景只验管道字节；屏幕门禁在下方单独执行真实 ReadConsoleOutputW 检查。
if len(sys.argv) > 1 and sys.argv[1] == '--cp936-child':
    request = json.load(sys.stdin)
    kernel = ctypes.windll.kernel32
    assert kernel.SetConsoleCP(936) and kernel.SetConsoleOutputCP(936)
    before = [kernel.GetConsoleCP(), kernel.GetConsoleOutputCP()]
    child = subprocess.run(request['command'], cwd=request['cwd'], env=request['env'],
                           input=base64.b64decode(request['input']), capture_output=True, timeout=10)
    json.dump(dict(code=child.returncode, out=base64.b64encode(child.stdout).decode(),
                   err=base64.b64encode(child.stderr).decode(), before=before,
                   after=[kernel.GetConsoleCP(), kernel.GetConsoleOutputCP()]), sys.stdout)
    sys.exit(0)

parser = argparse.ArgumentParser()
parser.add_argument('executable')
parser.add_argument('--fixtures', required=True)
parser.add_argument('--report', required=True)
parser.add_argument('--version', default='0.8.9')
parser.add_argument('--help-review', action='store_true', help='仅帮助/58条帮助例子/完整手册，用于文案返修；默认仍跑完整门禁')
args = parser.parse_args()
exe = Path(args.executable).resolve()
root = Path(args.fixtures).resolve()
root.mkdir(parents=True, exist_ok=False)
report = Path(args.report).resolve()
report.parent.mkdir(parents=True, exist_ok=True)
repo = Path(__file__).resolve().parents[3]
sha = subprocess.check_output(['git', '-C', str(repo), 'rev-parse', 'HEAD'], text=True).strip()
win = os.name == 'nt'
records = []
env = {**os.environ, 'NO_COLOR': '1', 'PX_TOKEN': 'CANARY', 'PX_BANG': 'BANG'}


def save():
    report.write_text(json.dumps(dict(sha=sha, executable=str(exe),
        sha256=hashlib.sha256(exe.read_bytes()).hexdigest(), bytes=exe.stat().st_size,
        platform='win-x64' if win else 'linux-x64', uid=None if win else os.getuid(),
        dirty=bool(subprocess.check_output(['git','-C',str(repo),'status','--porcelain'])),
        cwd=str(root), shell='Python subprocess，shell 消费逐项记录',
        passed=sum(r['status'] == 'PASS' for r in records),
        failed=sum(r['status'] == 'FAIL' for r in records), skipped=0, cases=records),
        ensure_ascii=False, indent=2), encoding='utf-8')


def case(name, argv, expected=0, body=b'', check=lambda o, e: not e,
         command=None, held=False, cp936=False, timeout=20):
    row = dict(name=name, command=command or [str(exe), *argv], expected=expected,
               input=base64.b64encode(body).decode(), status='FAIL')
    records.append(row)
    started = time.monotonic()
    try:
        if cp936:
            si = subprocess.STARTUPINFO()
            si.dwFlags = subprocess.STARTF_USESHOWWINDOW
            si.wShowWindow = 0
            kernel = ctypes.windll.kernel32
            parent_before = [kernel.GetConsoleCP(), kernel.GetConsoleOutputCP()]
            child = subprocess.run([sys.executable, str(Path(__file__).resolve()), '--cp936-child'],
                input=json.dumps(dict(command=row['command'], cwd=str(root), env=env,
                                      input=row['input'])).encode(), capture_output=True,
                startupinfo=si, creationflags=subprocess.CREATE_NEW_CONSOLE, timeout=20)
            assert child.returncode == 0, child.stderr
            result = json.loads(child.stdout)
            code, out, err = result['code'], base64.b64decode(result['out']), base64.b64decode(result['err'])
            row.update(console_before=result['before'], console_after=result['after'])
            assert result['before'] == result['after'] == [936, 936]
            assert parent_before == [kernel.GetConsoleCP(), kernel.GetConsoleOutputCP()]
        elif held:
            child = subprocess.Popen(row['command'], cwd=root, env=env, stdin=subprocess.PIPE,
                stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                creationflags=subprocess.CREATE_NO_WINDOW if win else 0)
            try:
                code = child.wait(timeout=5)
            except subprocess.TimeoutExpired:
                child.kill()
                child.communicate()
                raise
            out, err = child.communicate()
        else:
            child = subprocess.run(row['command'], cwd=root, env=env, input=body,
                capture_output=True, timeout=timeout,
                creationflags=subprocess.CREATE_NO_WINDOW if win else 0)
            code, out, err = child.returncode, child.stdout, child.stderr
        row.update(actual=code, stdout_base64=base64.b64encode(out).decode(),
                   stderr_base64=base64.b64encode(err).decode())
        o, e = out.decode('utf-8', errors='strict'), err.decode('utf-8', errors='strict')
        row.update(stdout=o, stderr=e)
        assert code == expected, (code, expected)
        assert check(o.replace('\r\n', '\n'), e.replace('\r\n', '\n')), (o, e)
        row['status'] = 'PASS'
    except Exception as error:
        row['reason'] = repr(error)
    row['seconds'] = time.monotonic() - started
    save()
    print(name + ': ' + row['status'], flush=True)
    return row


def result(o):
    value = json.loads(o)
    assert set(value) == {'tool', 'version', 'command', 'ok', 'result', 'error'}
    assert value['tool'] == 'pathx' and value['version'] == args.version
    assert value['ok'] is True and value['error'] is None
    return value['result']


def failure(code):
    def check(o, e):
        value = json.loads(o)
        return not e and value['ok'] is False and value['result'] is None and value['error']['code'] == code
    return check


def human(text):
    return lambda o, e: o == text + '\n' and not e


def usage(o, e):
    return not o and bool(e) and '\x1b' not in e


(root / 'target').mkdir()
(root / 'target' / 'file.txt').write_text('私有合成数据\n', encoding='utf-8')
(root / 'target' / 'sub').mkdir()
(root / 'current').symlink_to('target/sub', target_is_directory=True)
(root / 'file-link').symlink_to('target/file.txt')
(root / 'hard-link').hardlink_to(root / 'target' / 'file.txt')
(root / 'dangling').symlink_to('missing')
(root / 'loop-a').symlink_to('loop-b')
(root / 'loop-b').symlink_to('loop-a')
(root / '示例.cpp').write_text('// 合成\n', encoding='utf-8')
commands = ['normalize', 'absolute', 'relative', 'split', 'isabs', 'same', 'resolve', 'convert',
            'uri', 'quote', 'basename', 'join', 'dirname', 'is-under', 'commonpath',
            'change-extension', 'completion', 'man']
case('版本', ['--version'], check=human('pathx ' + args.version))
helps = {}
for command in ['', *commands]:
    row = case('帮助-' + (command or 'root'), ([command] if command else []) + ['--help'],
               check=lambda o, e: '示例:' in o and '用法错误' not in o and '标准流读写失败' not in o and not e)
    helps[command] = row.get('stdout', '')

# 每条实际帮助示例一一映射；管道/重定向使用自建数据与文件，不写 profile。
examples = [
('root-1', ['normalize', './src/../src/main.cpp'], 0, 'src/main.cpp', b''),
('root-2', ['split', r'D:\Project\src\main.cpp', '--json'], 0, None, b''),
('normalize-1', ['normalize', './src/../src/main.cpp'], 0, 'src/main.cpp', b''),
('normalize-2', ['normalize', 'C:\\proj\\.\\a\\..\\b\\'], 0, 'C:\\proj\\b', b''),
('normalize-3', ['normalize', 'C:/proj/./a/../b', '--as', 'windows'], 0, 'C:\\proj\\b', b''),
('normalize-4', ['normalize', '-', '--read0', '-0'], 0, None, './示例.cpp\0'.encode()),
('absolute-1', ['absolute', r'src\Program.cs', '--base', r'D:\Project'], 0, r'D:\Project\src\Program.cs', b''),
('absolute-2', ['absolute', r'D:\data\..\logs', '--base', r'C:\ignored'], 0, r'D:\logs', b''),
('relative-1', ['relative', r'D:\Project\src', r'D:\Project\tests'], 0, r'..\tests', b''),
('relative-2', ['relative', '/a/b', '/a/c/d'], 0, '../c/d', b''),
('relative-3', ['relative', r'D:\proj\src', r'D:\proj\docs', '--base', r'D:\proj'], 0, r'..\docs', b''),
('relative-4', ['relative', r'D:\proj\src', r'D:\other\lib', '--base', r'D:\proj'], 0, r'D:\other\lib', b''),
('split-1', ['split', r'D:\Project\src\main.cpp'], 0, None, b''),
('split-2', ['split', 'archive.tar.gz', '--json'], 0, None, b''),
('isabs-1', ['isabs', r'C:\proj\a'], 0, 'true', b''),
('isabs-2', ['isabs', '../x'], 1, 'false', b''),
('isabs-3', ['isabs', r'C:\a', '--as', 'unix'], 1, 'false', b''),
('same-1', ['same', r'C:\X\a', r'c:\x\a'], 0, 'same', b''),
('same-2', ['same', '/A', '/a', '--ci'], 0, 'same', b''),
('same-3', ['same', '/A', '/a'], 1, 'different', b''),
('resolve-1', ['resolve', '.'], 0, str(root), b''),
('resolve-2', ['resolve', './current', '--json'], 0, None, b''),
('convert-1', ['convert', r'C:\Users\User\Project', '--to', 'wsl'], 0, '/mnt/c/Users/User/Project', b''),
('convert-2', ['convert', '/mnt/d/data', '--to', 'windows'], 0, r'D:\data', b''),
('convert-3', ['convert', r'D:\x', '--to', 'wsl', '--preserve-case'], 0, '/mnt/D/x', b''),
('uri-1', ['uri', r'D:\a b.txt'], 0, 'file:///D:/a%20b.txt', b''),
('uri-2', ['uri', '--decode', 'file:///D:/a%20b.txt'], 0, r'D:\a b.txt', b''),
('uri-3', ['uri', r'\\server\share\x'], 0, 'file://server/share/x', b''),
('quote-1', ['quote', r'D:\Program Files\App', '--shell', 'powershell'], 0, "'D:\\Program Files\\App'", b''),
('quote-2', ['quote', "/tmp/a b's file", '--shell', 'bash'], 0, "'/tmp/a b'\\''s file'", b''),
('quote-3', ['quote', 'a b', '--shell', 'bash', '--raw'], 0, 'a\\ b', b''),
('basename-1', ['basename', 'src/archive.tar.gz', '--strip', '.gz'], 0, 'archive.tar', b''),
('basename-2', ['basename', r'C:\proj\Main.TXT', '--strip', '.txt'], 0, 'Main.TXT', b''),
('basename-3', ['basename', '-', '--strip', '.cpp', '-0'], 0, None, './示例.cpp\n'.encode()),
('basename-4', ['basename', '-', '--read0', '--json'], 0, None, './示例.cpp\0'.encode()),
('join-1', ['join', '--as', 'unix', 'usr', 'local', 'bin'], 0, 'usr/local/bin', b''),
('join-2', ['join', '--as', 'windows', 'C:\\', 'Users', 'alice'], 0, 'C:\\Users\\alice', b''),
('join-3', ['join', '--as', 'unix', 'a', 'b', '../c'], 0, 'a/c', b''),
('join-4', ['join', '--as', 'unix', '/a', '/b'], 0, '/a/b', b''),
('dirname-1', ['dirname', 'a/b/c.txt'], 0, 'a/b', b''),
('dirname-2', ['dirname', '/foo/bar/'], 0, '/foo', b''),
('dirname-3', ['dirname', 'file.txt'], 0, '.', b''),
('dirname-4', ['dirname', '-'], 0, 'a\nc', b'a/b\nc/d\n'),
('is-under-1', ['is-under', '--base', '/usr', '/usr/local/bin'], 0, 'true', b''),
('is-under-2', ['is-under', '--base', '/usr', '/etc/passwd'], 1, 'false', b''),
('is-under-3', ['is-under', '--base', '/usr', '/usr', '--or-self'], 0, 'true', b''),
('is-under-4', ['is-under', '--base', '/usr', '-'], 0, 'true\ntrue', b'/usr/lib\n/usr/bin\n'),
('commonpath-1', ['commonpath', '/usr/lib', '/usr/local/lib'], 0, '/usr', b''),
('commonpath-2', ['commonpath', '--as', 'windows', r'C:\Users\a', r'C:\Users\b'], 0, r'C:\Users', b''),
('commonpath-3', ['commonpath', '-'], 0, 'a/b', b'a/b/c\na/b/d\n'),
('change-extension-1', ['change-extension', 'a.tar.gz', '--to', 'txt'], 0, 'a.tar.txt', b''),
('change-extension-2', ['change-extension', '.gitignore', '--to', 'bak'], 0, '.gitignore.bak', b''),
('change-extension-3', ['change-extension', 'a.txt', '--to', ''], 0, 'a', b''),
('change-extension-4', ['change-extension', '-', '--to', 'txt'], 0, 'src/a.tar.txt\nMakefile.txt', b'src/a.tar.gz\nMakefile\n'),
('completion-1', ['completion', 'bash'], 0, None, b''),
('completion-2', ['completion', 'pwsh'], 0, None, b''),
('man-1', ['man'], 0, None, b''),
('man-2', ['man'], 0, None, b''),
]
actual_example_count = sum(sum(line.strip().startswith(('pathx ', 'find ', 'printf '))
    for line in text.split('示例:', 1)[1].split('注意:', 1)[0].split('退出码:', 1)[0].splitlines())
    for text in helps.values())
assert actual_example_count == len(examples), (actual_example_count, len(examples))
for name, argv, code, text, body in examples:
    case('帮助示例-' + name, argv, code, body,
         check=human(text) if text is not None else (lambda o, e: bool(o) and not e))

# 父明确要求文案返修只复验影响范围；完整模式的矩阵/负例/真屏幕门禁保持默认。
if args.help_review:
    case('完整手册错误契约', ['man'], check=lambda o,e: 'EXIT STATUS' in o and '用法错误' in o and '标准流读写失败' in o and not e)
    save()
    print(json.dumps(dict(passed=sum(r['status']=='PASS' for r in records), failed=sum(r['status']=='FAIL' for r in records),help_examples=len(examples),scope='帮助/例子/手册专项，非完整产品门禁'),ensure_ascii=False))
    sys.exit(1 if any(r['status']=='FAIL' for r in records) else 0)

# 完整18命令与全局选项矩阵。stdin均使用自建记录；拒绝组合保持输入管道开启以证明确实提前拒绝。
matrix = {
 'normalize': ['a/./b'], 'absolute': ['./child'], 'relative': ['/a', '/a/b'],
 'split': ['a/b.txt'], 'isabs': ['/a'], 'same': ['/a', '/a'], 'resolve': ['target/file.txt'],
 'convert': [r'C:\a', '--to', 'wsl'], 'uri': [r'D:\a b.txt'],
 'quote': ['a b', '--shell', 'bash'], 'basename': ['a/b.txt'], 'join': ['a', 'b'],
 'dirname': ['a/b.txt'], 'is-under': ['/a/b', '--base', '/a'],
 'commonpath': ['/a/b', '/a/c'], 'change-extension': ['a.txt', '--to', 'md'],
 'completion': ['bash'], 'man': []}
as_supported = set(commands) - {'resolve', 'convert', 'uri', 'quote', 'completion', 'man'}
stdin_supported = set(commands) - {'relative', 'same', 'join', 'completion', 'man', 'commonpath'}
for command, tail in matrix.items():
    invocation = [command, *tail]
    case('矩阵-默认-' + command, invocation)
    case('矩阵-quiet-verbose-' + command, [*invocation, '-q', '-v', '--no-color'])
    case('矩阵-as-' + command, [*invocation, '--as', 'auto'], 0 if command in as_supported else 2,
         check=(lambda o, e: bool(o)) if command in as_supported else usage, held=command not in as_supported)
    for flag in ['--json', '-0']:
        accepted = command not in {'completion', 'man'}
        case('矩阵-' + flag + '-' + command, [*invocation, flag], 0 if accepted else 2,
             check=(lambda o, e: bool(result(o)) and not e) if flag == '--json' and accepted
             else (lambda o, e: o.endswith('\0') and not e) if accepted else usage)
    case('矩阵-read0非stdin-' + command, [*invocation, '--read0'], 2, check=usage, held=True)
    case('矩阵-json与zero互斥-' + command, [*invocation, '--json', '-0'], 2, check=usage, held=True)
    if command in stdin_supported:
        batch = [command, '-', *tail[1:]]
        body = (tail[0] + '\n' + tail[0] + '\n').encode()
        case('矩阵-stdin-' + command, batch, body=body,
             check=lambda o, e: bool(o) and not e)
        case('矩阵-JSONL-' + command, [*batch, '--json'], body=body,
             check=lambda o, e: len(o.splitlines()) == 2 and all('tool' not in json.loads(x) for x in o.splitlines()) and not e)
        case('矩阵-read0-zero-' + command, [*batch, '--read0', '-0'], body=(tail[0] + '\0' + tail[0] + '\0').encode(),
             check=lambda o, e: o.count('\0') == 2 and o.endswith('\0') and not e)
        case('矩阵-空流-' + command, [*batch, '--read0'], check=lambda o, e: not o and not e)

# 根解析、词法操作与明确不采用的平台API习惯。
for path, style, output in [
 ('C:foo', 'auto', 'C:foo'), ('C:foo', 'unix', 'C:foo'),
 ('C:/a/../b', 'windows', 'C:\\b'), ('a\\..\\b', 'unix', 'a\\..\\b'),
 ('//A/../B', 'unix', '//B'), ('///a//b/..', 'unix', '/a'),
 (r'\\server', 'windows', r'\\server'), (r'\\server\share\..\x', 'windows', r'\\server\share\x'),
 ('\\\\server\\', 'windows', '\\\\server\\'),
 (r'\\?\C:\a\..\b', 'windows', r'\\?\C:\b'),
 ('😀/e\u0301/../é', 'unix', '😀/é'), ('a/ /b', 'unix', 'a/ /b')]:
    case('normalize根-' + repr((path, style)), ['normalize', path, '--as', style], check=human(output))
for a, b, style, expected in [(r'\\server', '\\\\server\\', 'auto', 0),
 (r'\\?', '\\\\?\\', 'auto', 1), (r'\\?\UNC\server', '\\\\?\\UNC\\server\\', 'auto', 1),
 ('//A', '//a', 'unix', 1), ('C:\\A', 'c:/a', 'auto', 0), ('/é', '/e\u0301', 'unix', 1)]:
    case('same根-' + repr((a, b)), ['same', a, b, '--as', style, '--json'], expected,
         check=lambda o, e, expected=expected: result(o)['same'] is (expected == 0) and not e)
    case('relative根-' + repr((a, b)), ['relative', a, b, '--as', style, '--json'],
         1 if a.startswith('\\\\?') else 0,
         check=failure('no_relative_path') if a.startswith('\\\\?') else lambda o, e: bool(result(o)) and not e)
case('盘符相对isabs', ['isabs', 'C:foo', '--json'], check=lambda o, e: result(o)['absolute'] and result(o)['kind'] == 'windows' and not e)
case('盘符相对absolute', ['absolute', 'C:foo', '--as', 'windows'], check=human('C:\\foo'))
case('盘符相对split', ['split', 'C:foo', '--json'], check=lambda o, e: result(o)['root'] == 'C:' + os.sep and result(o)['components'] == ['foo'] and not e)
case('relative跨根', ['relative', 'C:\\a', 'D:\\b', '--json'], 1, check=failure('no_relative_path'))
case('relative阈值跨根回退', ['relative', 'C:\\a', 'D:\\b', '--base', 'C:\\a', '--json'], check=lambda o, e: result(o)['fell_back_to_absolute'] is True and result(o)['relative'] == 'D:\\b' and not e)
case('basename不折叠', ['basename', 'a/b/..'], check=human('..'))
case('dirname折叠', ['dirname', 'a/b/..'], check=human('.'))
for segments, style, output in [(['/','a'],'unix','/a'), (['//','a'],'unix','//a'),
 (['/a','/b'],'unix','/a/b'), (['/','a'],'windows','\\a'), (['\\','?\\'],'windows','\\?')]:
    case('join根-' + repr(segments), ['join', *segments, '--as', style], check=human(output))
for target, base, extra, code in [('/a','/a',[],1),('/a','/a',['--or-self'],0),('/ab','/a',[],1),('/a/../a/b','/a',[],0),('D:\\b','C:\\a',[],1),('//a/B','//a/b',['--as','unix'],1)]:
    case('is-under词法-' + repr((target,base,extra)), ['is-under',target,'--base',base,*extra,'--json'],code,
         check=lambda o,e,code=code: result(o)['is_under'] is (code==0) and not e)
for argv, code, output in [(['/usr/lib','/usr/local'],0,'/usr'), (['C:\\a','D:\\a'],1,None),
 (['foo','bar'],1,None), (['/a','a'],3,None), (['.','foo/..'],0,'.'),
 (['//A/x','//a/y','--as','unix'],0,'//'), (['C:\\Users\\A','c:\\users\\B'],0,'C:\\Users')]:
    case('commonpath词法-'+repr(argv),['commonpath',*argv,'--json'],code,
         check=(lambda o,e,output=output: result(o)['common']==output and not e) if code==0 else failure('invalid_path' if code==3 else 'no_common_path'))
for body, options, code in [(b'a/b\na/c\n',[],0),(b'a/b\n\na/c\n',[],3),(b'',[],2),(b'a\0',['--read0'],2),(b'a/b\0a/c',['--read0'],0)]:
    case('commonpath聚合-'+repr((body,options)),['commonpath','-',*options,'--json'],code,body,
         check=(lambda o,e: len(o.splitlines())==1 and result(o)['common']=='a' and not e) if code==0 else failure('invalid_path') if code==3 else usage)
for value, extension, output in [('a.tar.gz','md','a.tar.md'),('a.tar.gz','','a.tar'),('.gitignore','txt','.gitignore.txt'),('.tar.gz','txt','.tar.txt'),('a.','txt','a..txt'),('a.','','a.'),('a/b.txt/','md','a/b.md'),('./../a.txt','md','./../a.md'),('a//b.txt','md','a//b.md'),('foo/../','txt','foo/..'),('C:foo.txt','md','C:'+os.sep+'foo.md'),('😀.txt','测','😀.测')]:
    case('扩展名-'+repr((value,extension)),['change-extension',value,'--to',extension],check=human(output))
for extension in ['.txt','tar.gz','a/b','a\\b']:
    case('非法扩展名提前拒绝-'+extension,['change-extension','-','--to',extension,'--json'],3,held=True,check=failure('invalid_extension'))
for body, options, output, code in [(b'a/./b\r\nc/../d\n',[],'a/b\nd\n',0),(b'a\0\0b\0',['--read0','-0'],'a\0b\0',3),(b'a\r\0b\nc\0',['--read0','-0'],'a\r\0b\nc\0',0),(b'a\0b',['--read0','--json'],None,0)]:
    case('stdin分帧-'+repr((body,options)),['normalize','-',*options],code,body,
         check=(lambda o,e,output=output,code=code:o==output and bool(e)==(code==3)) if output is not None else lambda o,e:[json.loads(x)['input'] for x in o.splitlines()]==['a','b'] and not e)
case('非法记录两侧不丢失',['normalize','-','--read0','-0'],3,b'left\0\xff\0./-\0right',
     check=lambda o,e:o=='left\0./-\0right\0' and 'UTF-8' in e and '2' in e)
case('含换行的首项不影响后续空记录编号',['normalize','-','--read0','-0'],3,b'a\nb\0\0c\0',
     check=lambda o,e:o=='a\nb\0c\0' and e=='pathx: 第 2 条记录：路径为空\n')
case('非法行不替换',['normalize','-'],3,b'left\r\n\xc0\xaf\r\nright',
     check=lambda o,e:o=='left\nright\n' and 'UTF-8' in e)
case('非法编码拒绝聚合',['commonpath','-','--json'],3,b'a/b\n\xff\na/c\n',check=failure('invalid_path'))
case('quote空记录',['quote','-','--read0','--shell','bash'],body=b'\0',check=human("''"))
for argv in [[],['unknown'],['join','a'],['relative','a'],['same','a'],['is-under','/a'],['change-extension','a'],['convert','a'],['resolve','-','-P','-L'],['same','a','b','--physical','--ci'],['same','a','b','--physical','--as','auto'],['quote','-','--shell','cmd','--raw'],['basename','-','--strip',''],['basename','-','--strip','.x','--strip','.y'],['completion','powershell'],['quote','x','--shell','pwsh'],['man','extra']]:
    case('用法提前拒绝-'+repr(argv),argv,2,held=True,check=usage)
for literal in ['--as','--as=unix']:
    case('字面参数-'+literal,['quote','--shell','bash','--',literal],check=human(literal))
for value, code in [('http://x',3),('file:///a%ZZ',3),('file:///a%E6',3),('file:///a%00b',3),('file:///a?b',3)]:
    case('URI负例-'+value,['uri','--decode',value,'--json'],code,check=failure('not_file_uri' if value.startswith('http:') else 'invalid_uri'))
case('URIUnicode编码',['uri','D:\\测😀\\a b'],check=human('file:///D:/%E6%B5%8B%F0%9F%98%80/a%20b'))
for path,to,expected in [('\\\\server\\share','wsl',3),('\\\\?\\C:\\a','unix',3),('/mnt/xy','windows',3)]:
    case('转换负例-'+repr((path,to)),['convert',path,'--to',to,'--json'],expected,check=failure('unsupported_conversion'))
# 真实物理层，只使用当前私有树。
for source,logical,output in [('current/..',False,root/'target'),('current/..',True,root),('file-link',False,root/'target'/'file.txt')]:
    case('物理解析-'+source+str(logical),['resolve',source,*(['-L'] if logical else [])],check=human(str(output)))
shutil.copyfile(root/'target/file.txt',root/'copy.txt')
case('硬链接名称不同',['same','hard-link','target/file.txt'],1,check=human('different'))
for a,b,code in [('file-link','target/file.txt',0),('hard-link','target/file.txt',0),('copy.txt','target/file.txt',1),('target','target/sub',1)]:
    case('物理身份-'+a,['same',a,b,'--physical','--json'],code,check=lambda o,e,code=code:result(o)['same'] is (code==0) and result(o)['ignore_case'] is None and not e)
for path in ['target/file.txt/..', 'target/file.txt/.', 'target/file.txt/', 'file-link/..', 'file-link/']:
    case('非目录组件-'+path,['resolve',path,'--json'],4,check=failure('not_found'))
case('同一性拒绝越过文件',['same','target/file.txt/..','target','--physical','--json'],4,check=failure('not_found'))
case('逻辑折叠文件上级',['resolve','target/file.txt/..','-L'],check=human(str(root/'target')))
(root/'item').write_text('同名对照', encoding='utf-8')
(root/'target'/'item').symlink_to('file.txt')
for opts, linked, expected in [([],True,root/'target'/'file.txt'), (['-L'],False,root/'item')]:
    case('链接后上级的末段-'+str(linked),['resolve','current/../item',*opts,'--json'],
         check=lambda o,e,linked=linked,expected=expected: not e and result(o)['is_symlink'] is linked
         and result(o)['resolved'] == str(expected))
for path,code,error in [('missing',4,'not_found'),('dangling',4,'not_found'),('loop-a',3,'symlink_loop')]:
    case('物理错误-'+path,['resolve',path,'--json'],code,check=failure(error))
if not win:
    (root/'dir\\').mkdir();(root/'dir\\'/'child').write_text('合成',encoding='utf-8')
    case('POSIX反斜杠目录',['resolve',str(root/'dir\\'/'child')],check=human(str(root/'dir\\'/'child')))
    blocked=root/'blocked';blocked.mkdir();(blocked/'file').write_text('合成',encoding='utf-8');blocked.chmod(0)
    try:case('普通用户权限拒绝',['resolve',str(blocked/'file'),'--json'],5,check=failure('permission_denied'))
    finally:blocked.chmod(0o700)
else:
    for argv,body,code,check in [(['normalize','العربية😀/a/../测'],b'',0,human('العربية😀/测')),
      (['normalize','-','--json'],'العربية😀/测\n'.encode(),0,lambda o,e:json.loads(o)['input']=='العربية😀/测' and not e),
      (['--bad😀'],b'',2,lambda o,e:not o and '😀' in e),
      (['normalize','-'],'\n😀\n'.encode(),3,lambda o,e:o=='😀\n' and '第 1 条记录：路径为空' in e)]:
        case('CP936管道字节（非屏幕验收）-'+repr(argv),argv,code,body,check,cp936=True)
case('物理NUL记录失败后继续', ['resolve', '-', '--json'], 3,
     body=b'a\0b\ntarget/file.txt\n',
     check=lambda o,e: json.loads(o)['input']=='target/file.txt' and 'path contains NUL' in e)
# 超长输入只经stdin，避免操作系统argv上限；默认词法不查询真实文件系统。
long_path=('a/'*20001)+'😀'
case('超长词法stdin',['normalize','-','--json'],body=(long_path+'\n').encode(),check=lambda o,e:json.loads(o)['normalized']==long_path and not e)

# 真实 shell 消费：接收器是本批私有Python，只输出收到的argv，不调用业务命令。
receiver=root/'receiver.py';receiver.write_text('import json,sys;print(json.dumps(sys.argv[1:],ensure_ascii=True))\n',encoding='utf-8')
for shell in ['bash','powershell','cmd']:
    if shell=='bash' and win:continue
    if shell=='cmd' and not win:continue
    samples=['plain','a b','a\tb','中文😀',"a'b",'a&b','a|b','a b\\','']
    if shell=='powershell':samples += ['a\u2018b','a\u2019b','a\u201cb','a\u201db','x\u00a0y','a"b']
    if shell=='bash':samples += ['a\nb','a$b','a"b']
    for raw in ([False] if shell=='cmd' else [False,True]):
        for value in samples:
            if raw and (not value or '\n' in value):continue # raw空行按契约不能独立表示空argv；换行另验拒绝。
            q=case('quote生成-'+repr((shell,raw,value)),['quote',value,'--shell',shell,*(['--raw'] if raw else []),'--json'],check=lambda o,e:bool(result(o)) and not e)
            if q['status']!='PASS':continue
            quoted=json.loads(q['stdout'])['result']['quoted']
            if shell=='powershell':
                consume=[shutil.which('pwsh'),'-NoProfile','-Command',"& '"+sys.executable.replace("'","''")+"' '"+str(receiver).replace("'","''")+"' "+quoted]
            elif shell=='bash':
                import shlex
                consume=['bash','-c','set -euo pipefail; '+shlex.quote(sys.executable)+' '+shlex.quote(str(receiver))+' '+quoted]
            else:
                consume=os.environ['COMSPEC']+' /D /V:ON /S /C '+sys.executable+' '+str(receiver)+' '+quoted
            case('quote真实argv-'+repr((shell,raw,value)),[],command=consume,
                 check=lambda o,e,value=value:json.loads(o)==[value] and not e)
for shell,raw in [('bash',True),('powershell',True),('cmd',False)]:
    for value in ['a\nb','a\rb']:
        case('quote换行拒绝-'+repr((shell,raw,value)),['quote',value,'--shell',shell,*(['--raw'] if raw else []),'--json'],3,check=failure('unquotable'))
for value in ['%PX_TOKEN%','!PX_BANG!','a"b','a\0b']:
    case('cmd批准边界-'+repr(value),['quote','-','--shell','cmd','--json'],3,body=(value+'\n').encode(),check=lambda o,e:not o and bool(e))

# 三份脚本与man固定LF、全部命令/选项/版本，并将发布导出件保存在报告旁。
for shell in ['bash','zsh','pwsh']:
    row=case('补全工件-'+shell,['completion',shell],check=lambda o,e:all(x in o for x in commands) and all(x in o for x in ['--read0','--as','--to','--base','--or-self']) and not e)
    data=base64.b64decode(row['stdout_base64']);assert b'\r' not in data
    (report.parent/('completion.'+shell)).write_bytes(data)
row=case('man发布工件',['man'],check=lambda o,e:o.startswith('.TH PATHX 1 "2026-11-24"') and 'pathx '+args.version in o and all(x in o.replace("\\-", "-") for x in commands) and 'EXIT STATUS' in o and not e)
(report.parent/'pathx.1').write_bytes(base64.b64decode(row['stdout_base64']))
assert b'\r' not in (report.parent/'pathx.1').read_bytes()
# Windows 产品验收必须包含屏幕观察；捕获管道字节不能代替这一门禁。
if win:
    console_out=report.parent/(report.stem+'-console')
    probe=repo/'scripts'/'tests'/'console-render-probe.py'
    case('真实控制台显示门禁',[],command=[sys.executable,str(probe),'--executable',str(exe),
         '--pwsh',shutil.which('pwsh'),'--out',str(console_out),'--acceptance'],timeout=180,
         check=lambda o,e:json.loads(o)['controls_ok'] and not json.loads(o)['reproduced'] and not e)
# 实际补全/roff消费者在独立脚本中执行；未安装zsh/macOS单列为未验，不冒称消费。
save()
print(json.dumps(dict(passed=sum(r['status']=='PASS' for r in records),failed=sum(r['status']=='FAIL' for r in records),help_examples=len(examples)),ensure_ascii=False))
sys.exit(1 if any(r['status']=='FAIL' for r in records) else 0)
