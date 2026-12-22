import argparse
import base64
import concurrent.futures
import hashlib
import json
import os
import pathlib
import socket
import subprocess
import time
import ctypes
import sys

if len(sys.argv) == 2 and sys.argv[1] == '--cp936-child':
    request = json.loads(sys.stdin.buffer.read())
    assert os.name == 'nt'
    assert ctypes.windll.kernel32.SetConsoleOutputCP(936)
    assert ctypes.windll.kernel32.GetConsoleOutputCP() == 936
    child = subprocess.run(request['command'], cwd=request['cwd'],
                           input=base64.b64decode(request['input_base64']),
                           capture_output=True, timeout=5)
    sys.stdout.write(json.dumps(dict(actual=child.returncode, console_cp=936,
                                    stdout_base64=base64.b64encode(child.stdout).decode(),
                                    stderr_base64=base64.b64encode(child.stderr).decode())))
    raise SystemExit(0)

console_cp = ctypes.windll.kernel32.GetConsoleOutputCP() if os.name == 'nt' else 65001
native_encoding = f'cp{console_cp}' if console_cp else 'utf-8'

parser = argparse.ArgumentParser(description='直接验收指定 jsoncheck AOT 产物，不查找 bin 目录')
parser.add_argument('executable')
parser.add_argument('--fixtures', required=True)
parser.add_argument('--report', required=True)
options = parser.parse_args()
exe = pathlib.Path(options.executable).resolve()
fixtures = pathlib.Path(options.fixtures).resolve()
fixtures.mkdir(parents=True, exist_ok=False)
report = pathlib.Path(options.report).resolve()
results = []
completed = False
unexpected_failure = None


def write(name, data):
    path = fixtures / name
    path.write_bytes(data.encode('utf-8') if isinstance(data, str) else data)
    return name


write('config.json', '{"ok":true,"name":"xutils"}')
write('dup.json', '{"a":1,"a":2}')
write('a.json', '{"a":1}')
write('b.json', '[1,2]')
write('good.json', '{}')
write('bad.json', '{"a":1,}')
write('events.jsonl', '{"ok":true}\n{"ok":false}\n')


def rows(output):
    return [json.loads(line) for line in output.splitlines() if line]


def envelope(output):
    return json.loads(output)


def save():
    report.write_text(json.dumps(dict(
        executable=str(exe), sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),
        platform='win-x64' if os.name == 'nt' else 'linux-x64',
        cwd=str(fixtures), cases=results, completed=completed, unexpected_failure=unexpected_failure,
        passed=sum(r['status'] == 'PASS' for r in results),
        failed=sum(r['status'] == 'FAIL' for r in results), skipped=0),
        ensure_ascii=False, indent=2), encoding='utf-8')


def on_unexpected(error_type, error, trace):
    global unexpected_failure
    unexpected_failure = dict(type=error_type.__name__, reason=str(error))
    save()
    sys.__excepthook__(error_type, error, trace)
sys.excepthook = on_unexpected


def case(name, args, expected=0, stdin=b'', validate=lambda out, err: True, env=None,
         stdout_encoding='utf-8', cp936=False):
    started = time.monotonic()
    entry = dict(name=name, command=[str(exe), *args], expected=expected,
                 input_base64=base64.b64encode(stdin).decode(), status='FAIL')
    results.append(entry)
    try:
        if cp936:
            startup = subprocess.STARTUPINFO()
            startup.dwFlags = subprocess.STARTF_USESHOWWINDOW
            startup.wShowWindow = 0
            request = dict(command=[str(exe), *args], cwd=str(fixtures),
                           input_base64=base64.b64encode(stdin).decode())
            helper = subprocess.run([sys.executable, str(pathlib.Path(__file__).resolve()), '--cp936-child'],
                                    input=json.dumps(request).encode(), capture_output=True, timeout=10,
                                    env=env, startupinfo=startup, creationflags=subprocess.CREATE_NEW_CONSOLE)
            assert helper.returncode == 0, helper.stderr.decode('utf-8')
            response = json.loads(helper.stdout)
            assert response['console_cp'] == 936
            entry['console_cp'] = 936
            proc = subprocess.CompletedProcess(request['command'], response['actual'],
                                               base64.b64decode(response['stdout_base64']),
                                               base64.b64decode(response['stderr_base64']))
        else:
            proc = subprocess.run([str(exe), *args], input=stdin, cwd=fixtures,
                                  capture_output=True, timeout=10, env=env)
        entry.update(actual=proc.returncode,
                     stdout_base64=base64.b64encode(proc.stdout).decode(),
                     stderr_base64=base64.b64encode(proc.stderr).decode())
        entry.update(stdout_encoding=stdout_encoding, stderr_encoding='utf-8')
        assert not proc.stdout.startswith(b'\xef\xbb\xbf') and not proc.stderr.startswith(b'\xef\xbb\xbf')
        out = proc.stdout.decode(stdout_encoding)
        err = proc.stderr.decode(entry['stderr_encoding'])
        entry.update(stdout=out, stderr=err)
        assert proc.returncode == expected, f'期望退出 {expected}，实际 {proc.returncode}'
        assert validate(out, err), '内容断言失败'
        entry['status'] = 'PASS'
    except subprocess.TimeoutExpired as error:
        entry.update(actual=124, timed_out=True, reason='进程超过 10 秒',
                     stdout_base64=base64.b64encode(error.stdout or b'').decode(),
                     stderr_base64=base64.b64encode(error.stderr or b'').decode())
    except Exception as error:
        entry['reason'] = str(error)
    entry['seconds'] = time.monotonic()-started
    save()
    return entry.get('stdout', '')


def error_case(name, args, code, error, stdin=b'', record=False):
    return case(name, args, code, stdin, lambda out, err:
                not err and not envelope(out)['ok'] and
                envelope(out)['error']['code'] == error and
                ((envelope(out)['result'] is not None) if record else
                 (envelope(out)['result'] is None)))


help_text = case('帮助', ['--help'], stdout_encoding='utf-8',
                 validate=lambda out, err: not err and '示例:' in out)
case('版本', ['--version'], validate=lambda out, err: not err and out.strip() == 'jsoncheck 0.14.0')
examples = [
    ['config.json'], ['--json', '-'], ['--pretty', 'config.json'],
    ['--duplicate-keys', 'dup.json'], ['a.json', 'b.json'], ['good.json', 'bad.json'],
    ['--get', '/a/b'], ['--expect-type', 'object', 'config.json'],
    ['--pretty', '--sort-keys', 'config.json'], ['--input-format', 'jsonl', 'events.jsonl'],
    ['--input-format', 'jsonl', '--get', '/ok', '-'],
]
pretty = '{\n  "ok": true,\n  "name": "xutils"\n}\n'
sorted_pretty = '{\n  "name": "xutils",\n  "ok": true\n}\n'
validators = [
    lambda out, err: out.startswith('valid\n') and 'properties 2' in out and not err,
    lambda out, err: envelope(out)['ok'] and envelope(out)['result']['source'] == '-' and not err,
    lambda out, err: out == pretty and not err,
    lambda out, err: out.startswith('invalid\n') and 'duplicate object key' in out and not err,
    lambda out, err: len(out.splitlines()) == 2 and all(x.startswith('valid  ') for x in out.splitlines()) and not err,
    lambda out, err: len(out.splitlines()) == 2 and out.startswith('valid  ') and '\ninvalid  ' in out and not err,
    lambda out, err: out == '1\n' and not err,
    lambda out, err: out.startswith('valid\n') and 'root_kind  object' in out and not err,
    lambda out, err: out == sorted_pretty and not err,
    lambda out, err: out == 'valid  events.jsonl  record_line=1\nvalid  events.jsonl  record_line=2\n' and not err,
    lambda out, err: out == '1\n2\n' and not err,
]
for index, args in enumerate(examples):
    text = 'jsoncheck ' + ' '.join(args)
    stdin = b'{"a":{"b":1}}' if index == 6 else b'{"ok":1}\n{"ok":2}\n' if index == 10 else b'{"ok":true}'
    case(f'保留功能示例 {index+1}', args, 1 if index in (3, 5) else 0, stdin,
         lambda out, err, i=index, text=text: validators[i](out, err))

unicode_value = 'العربية \U00020000'
unicode_input = json.dumps({'a': unicode_value}, ensure_ascii=False).encode('utf-8')
for mode in ('json', 'jsonl'):
    for machine in (False, True):
        args = ['--input-format', mode, *(['--json'] if machine else []), '--get', '/a', '-']
        case(f'Unicode 取值 {mode}/{machine}', args, stdin=unicode_input,
             cp936=os.name == 'nt', validate=lambda out, err, machine=machine:
             (envelope(out)['result']['get'] if machine else json.loads(out)) == unicode_value and
             'العربية' in out and not out.startswith('\ufeff') and not err)
for machine in (False, True):
    case(f'Unicode 美化 {machine}', [*(['--json'] if machine else []), '--pretty', '-'],
         stdin=unicode_input, cp936=os.name == 'nt', validate=lambda out, err, machine=machine:
         json.loads(envelope(out)['result']['pretty'] if machine else out)['a'] == unicode_value and
         'العربية' in out and not out.startswith('\ufeff') and not err)
unicode_path = write('العربية.json', unicode_input)
case('Unicode 路径双轨机器轨', ['--json', unicode_path], cp936=os.name == 'nt',
     validate=lambda out, err: envelope(out)['result']['source'] == unicode_path and not err)
case('Unicode 路径人类轨', [unicode_path, 'good.json'], cp936=os.name == 'nt',
     validate=lambda out, err: unicode_path in out and out.startswith('valid  ') and not err)

jsonl = ['--json', '--input-format', 'jsonl']
case('质量报告隐藏输入并限制样本', [*jsonl, '--quality', '--assert', 'boolean:/ok', '--sample-limit', '1', '-'], 1,
     b'{"ok":true}\r\n{"ok":"quality-private"}\n{}', lambda out, err: not err and 'quality-private' not in out
     and json.loads(out)['result']['samples'] == [dict(source_index=1, record_line=2, pointer='/ok', code='type_mismatch')]
     and json.loads(out)['result']['omitted'] == 1)
case('JSONL 空输入', [*jsonl, '-'], validate=lambda out, err: not out and not err)
case('JSON 空输入失败', ['--json', '-'], 1, validate=lambda out, err:
     envelope(out)['error']['code'] == 'invalid_json' and 'record_line' not in envelope(out)['result'] and not err)
case('默认 JSON 不猜 JSONL', ['--json', '-'], 1, b'1\n2\n', lambda out, err:
     envelope(out)['error']['code'] == 'invalid_json' and 'record_line' not in envelope(out)['result'] and not err)
for text in (b'1\n2', b'1\r\n2\r\n'):
    case('LF/CRLF/末行', [*jsonl, '-'], stdin=text, validate=lambda out, err:
         len(rows(out)) == 2 and [r['result']['bytes'] for r in rows(out)] == [1, 1] and
         [r['result']['record_line'] for r in rows(out)] == [1, 2] and not err)
case('无 LF 的尾 CR 属于内容', [*jsonl, '-'], stdin=b'1\r', validate=lambda out, err:
     len(rows(out)) == 1 and rows(out)[0]['result']['bytes'] == 2 and not err)
case('空行/纯空白后继续', [*jsonl, '-'], 1, b'\n \t\r\n1\n', lambda out, err:
     len(rows(out)) == 3 and [r['ok'] for r in rows(out)] == [False, False, True] and
     [r['result']['bytes'] for r in rows(out)] == [0, 2, 1] and not err)
case('全部根类型', [*jsonl, '-'], stdin=b'{}\n[]\n"s"\n1\ntrue\nfalse\nnull\n', validate=lambda out, err:
     [r['result']['root_kind'] for r in rows(out)] == ['object', 'array', 'string', 'number', 'boolean', 'boolean', 'null'] and not err)
for mode in ('json', 'jsonl'):
    for source in ('stdin', 'file'):
        data = b'\xef\xbb\xbf{}' + (b'\n1\n' if mode == 'jsonl' else b'')
        path = write(f'bom-{mode}.dat', data)
        args = ['--json', '--input-format', mode, '-' if source == 'stdin' else path]
        case(f'{mode}/{source} BOM', args, 1 if mode == 'jsonl' else 0,
             data if source == 'stdin' else b'', lambda out, err, mode=mode:
             (len(rows(out)) == 2 and rows(out)[0]['error']['code'] == 'invalid_json' and
              rows(out)[0]['result']['bytes'] == 5 and rows(out)[1]['ok'] and not err) if mode == 'jsonl' else
             (envelope(out)['ok'] and envelope(out)['result']['bytes'] == 2 and not err))
        data = b'\xff' + (b'\n1\n' if mode == 'jsonl' else b'')
        path = write(f'encoding-{mode}.dat', data)
        case(f'{mode}/{source} 非法 UTF-8', ['--json', '--input-format', mode, '-' if source == 'stdin' else path], 3,
             data if source == 'stdin' else b'', lambda out, err, mode=mode:
             (len(rows(out)) == 2 and rows(out)[0]['error']['code'] == 'invalid_encoding' and
              rows(out)[0]['result']['record_line'] == 1 and rows(out)[0]['result']['line'] is None and
              rows(out)[0]['result']['bytes'] == 1 and rows(out)[1]['ok'] and not err) if mode == 'jsonl' else
             (envelope(out)['error']['code'] == 'invalid_encoding' and envelope(out)['result'] is None and not err))
case('原始字节 LF 分帧/多字节坏记录继续', [*jsonl, '-'], 3, b'"\xe4\n1\n', lambda out, err:
     len(rows(out)) == 2 and rows(out)[0]['error']['code'] == 'invalid_encoding' and rows(out)[1]['ok'] and not err)
case('非法编码优先于 BOM', [*jsonl, '-'], 3, b'\xef\xbb\xbf\xff\n', lambda out, err:
     rows(out)[0]['error']['code'] == 'invalid_encoding' and rows(out)[0]['result']['bytes'] == 4 and not err)
case('深度 64/65 后继续', [*jsonl, '-'], 1, b'['*64+b']'*64+b'\n'+b'['*65+b']'*65+b'\n1\n', lambda out, err:
     len(rows(out)) == 3 and rows(out)[0]['result']['depth'] == 64 and not rows(out)[1]['ok'] and rows(out)[2]['ok'] and not err)
write('mix.jsonl', '{"a":1,"a":2}\n{}\n{"a":null}\n')
case('歧义/不存在/null 区别', [*jsonl, '--get', '/a', 'mix.jsonl'], 1, validate=lambda out, err:
     len(rows(out)) == 3 and [rows(out)[i]['error']['code'] for i in (0, 1)] == ['ambiguous_pointer', 'not_found'] and
     all('get' not in rows(out)[i]['result'] for i in (0, 1)) and rows(out)[2]['ok'] and 'get' in rows(out)[2]['result'] and
     rows(out)[2]['result']['get'] is None and not err)
case('多文件/重复路径/缺文件继续', [*jsonl, 'events.jsonl', 'missing.jsonl', 'events.jsonl'], 4, validate=lambda out, err:
     len(rows(out)) == 5 and rows(out)[2]['result'] is None and rows(out)[2]['error']['code'] == 'not_found' and
     [rows(out)[i]['result']['record_line'] for i in (0, 1, 3, 4)] == [1, 2, 1, 2] and not err)
for mode in ('json', 'jsonl'):
    args = ['--json', '--input-format', mode]
    data = b'{"a":1,"\\u0061":2}' + (b'\n' if mode == 'jsonl' else b'')
    error_case(f'{mode} 解码同名歧义', [*args, '--get', '/a', '-'], 1, 'ambiguous_pointer', data, True)
    error_case(f'{mode} 重复键优先根类型', [*args, '--duplicate-keys', '--expect-type', 'array', '--get', '/a', '-'], 1, 'duplicate_keys', data, True)
    error_case(f'{mode} 根类型优先求值', [*args, '--expect-type', 'array', '--get', '/missing', '-'], 1, 'type_mismatch', b'{}', True)
    error_case(f'{mode} 目录读取前拒绝', [*args, str(fixtures)], 3, 'not_a_file')
    error_case(f'{mode} 缺文件', [*args, 'missing.json'], 4, 'not_found')
case('多条件区分缺失、类型不符与空值', ['--json', '--assert', '/missing', '--assert', 'string:/x',
     '--assert', 'null:/x', '-'], 1, stdin=b'{"x":null}', validate=lambda out, err:
     not err and json.loads(out)['error']['code'] == 'assertion_failed' and
     [(a['actual_type'], a['error_code']) for a in json.loads(out)['result']['assertions']] ==
     [(None, 'not_found'), ('null', 'type_mismatch'), ('null', None)])
case('空 Pointer 保留重复成员', ['--get', '', '-'], stdin=b'{"a":1,"a":2}', validate=lambda out, err: out == '{"a":1,"a":2}\n' and not err)
case('未引用重复键不影响节点', ['--get', '/ok', '-'], stdin=b'{"a":1,"a":2,"ok":3}', validate=lambda out, err: out == '3\n' and not err)
case('Pointer 转义', ['--get', '/a~1b/~0', '-'], stdin=b'{"a/b":{"~":4}}', validate=lambda out, err: out == '4\n' and not err)
for pointer in ('/01', '/-', '/2147483648'):
    error_case('数组索引不命中 '+pointer, ['--json', '--get', pointer, '-'], 1, 'not_found', b'[1]', True)
case('断言原根而非 get 节点', ['--json', '--expect-type', 'object', '--get', '/a', '-'], stdin=b'{"a":1}', validate=lambda out, err:
     envelope(out)['result']['expected_type'] == 'object' and envelope(out)['result']['get'] == 1 and not err)
error_case('JSONL Pointer 语法读取前拒绝', [*jsonl, '--get', '/~2', 'missing.json'], 3, 'invalid_pointer')
error_case('JSON 语法优先 Pointer 语法', ['--json', '--get', '/~2', '-'], 1, 'invalid_json', b'{]', True)
for args in ([*jsonl, '--pretty'], [*jsonl, '--sort-keys'], ['--json', '--sort-keys'], ['--json', '--pretty', '--get', '/a']):
    error_case('非法组合读取前拒绝', [*args, 'missing.json'], 2, 'usage')
case('未知 flag', ['--not-an-option'], 2, validate=lambda out, err: not out and bool(err))
case('错误类型读取前拒绝', ['--expect-type', 'Object', 'missing.json'], 2, validate=lambda out, err: not out and 'does not exist' not in err)
case('quiet/verbose 分轨', ['-q', '-v', '--input-format', 'jsonl', '-'], 1, b'1\n{]\n', lambda out, err: out == 'valid\ninvalid\n' and not err)
case('verbose 非法编码继续', ['-v', '--input-format', 'jsonl', '-'], 3, b'\xff\n1\n', lambda out, err:
     'record_line=1' in out and 'record_line=2' in out and '\ufffd' not in out and '^' not in err)
case('verbose 字节列', ['--json', '-v', '-'], 1, '{"中":1,}'.encode(), lambda out, err:
     envelope(out)['result']['column'] == 10 and '^' in err and '^' not in out)
case('NO_COLOR 非 TTY 完整信息', ['--no-color', 'config.json'], env={**os.environ, 'NO_COLOR':'1'}, validate=lambda out, err:
     '\x1b' not in out+err and out.startswith('valid\n') and 'root_kind  object' in out)
complex_doc = b'{"b":1,"a":[{"y":1,"x":2},2,1],"b":3}'
formatted = case('递归稳定排序/保留重复键', ['--pretty', '--sort-keys', '-'], stdin=complex_doc, validate=lambda out, err:
                 out == '{\n  "a": [\n    {\n      "x": 2,\n      "y": 1\n    },\n    2,\n    1\n  ],\n  "b": 1,\n  "b": 3\n}\n' and not err)
case('排序双轨同源', ['--json', '--pretty', '--sort-keys', '-'], stdin=complex_doc, validate=lambda out, err:
     envelope(out)['result']['pretty'] == formatted and not err)
case('排序幂等', ['--pretty', '--sort-keys', '-'], stdin=formatted.encode(), validate=lambda out, err: out == formatted and not err)
case('美化不写回', ['--pretty', 'config.json'], validate=lambda out, err:
     (fixtures/'config.json').read_bytes() == b'{"ok":true,"name":"xutils"}' and not err)
for data in (b'{"a":1,}', b'/*x*/1', b'01', b'1 2'):
    error_case('严格 JSON 负例', ['--json', '-'], 1, 'invalid_json', data, True)

if os.name == 'nt':
    error_case('Windows 保留设备拒绝', ['--json', 'NUL:'], 3, 'invalid_path')
else:
    write('denied.json', '{}')
    (fixtures/'denied.json').chmod(0)
    try:
        error_case('普通用户权限拒绝', ['--json', 'denied.json'], 5, 'permission_denied')
    finally:
        (fixtures/'denied.json').chmod(0o600)
    os.mkfifo(fixtures/'pipe')
    os.symlink('pipe', fixtures/'pipe-link')
    os.symlink('good.json', fixtures/'good-link')
    sock = socket.socket(socket.AF_UNIX)
    sock.bind(str(fixtures/'socket'))
    try:
        for name in ('pipe', 'pipe-link', 'socket'):
            for mode in ('json', 'jsonl'):
                error_case('Unix 特殊文件拒绝 '+name+'/'+mode, ['--json', '--input-format', mode, name], 3, 'not_a_file')
        case('普通文件链接', ['--json', 'good-link'], validate=lambda out, err: envelope(out)['ok'] and not err)
    finally:
        sock.close()


def streaming(name, args, reject=False, broken=False):
    started = time.monotonic()
    proc = subprocess.Popen([str(exe), *args], cwd=fixtures, stdin=subprocess.PIPE,
                            stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    entry = dict(name=name, command=[str(exe), *args], expected=2 if reject else 1 if broken else 0,
                 status='FAIL', input_base64=base64.b64encode(b'1\n').decode())
    results.append(entry)
    output = b''
    error_output = b''
    try:
        if reject:
            proc.wait(timeout=5)
            output = proc.stdout.read()
        else:
            proc.stdin.write(b'1\n')
            proc.stdin.flush()
            with concurrent.futures.ThreadPoolExecutor(1) as pool:
                pending = pool.submit(proc.stdout.readline)
                try:
                    output = pending.result(timeout=5)
                except concurrent.futures.TimeoutError:
                    proc.kill()
                    entry.update(actual=124, timed_out=True)
                    raise AssertionError('stdin 未关闭时首条未输出')
            assert b'"record_line":1' in output and proc.poll() is None
            if broken:
                proc.stdout.close()
                try:
                    proc.stdin.write(b'1\n'*256)
                    proc.stdin.flush()
                except BrokenPipeError:
                    pass
            proc.stdin.close()
            proc.wait(timeout=5)
        error_output = proc.stderr.read()
        entry.update(actual=proc.returncode, stdout=output.decode('utf-8'), stderr=error_output.decode('utf-8', 'strict'))
        assert proc.returncode == entry['expected']
        if broken:
            assert b'io_error' in error_output
        elif not reject:
            assert not error_output
        entry['status'] = 'PASS'
    except subprocess.TimeoutExpired as error:
        entry.update(actual=124, timed_out=True, reason=str(error))
    except Exception as error:
        entry['reason'] = str(error)
    finally:
        if proc.poll() is None:
            proc.kill()
            proc.wait()
        entry.update(child_exit=proc.returncode, seconds=time.monotonic()-started,
                     stdout_base64=base64.b64encode(output).decode(),
                     stderr_base64=base64.b64encode(error_output).decode())
        for pipe in (proc.stdin, proc.stdout, proc.stderr):
            if pipe and not pipe.closed:
                try:
                    pipe.close()
                except BrokenPipeError:
                    pass
        save()


streaming('JSONL 首条不等 EOF', [*jsonl, '-'])
streaming('非法组合不等 EOF', ['--input-format', 'jsonl', '--pretty', '-'], reject=True)
streaming('stdout 破管有界退出', [*jsonl, '-'], broken=True)
completed=True
save()
print(f"通过 {sum(r['status']=='PASS' for r in results)} / 失败 {sum(r['status']=='FAIL' for r in results)} / 跳过 0")
raise SystemExit(1 if any(r['status'] != 'PASS' for r in results) else 0)
