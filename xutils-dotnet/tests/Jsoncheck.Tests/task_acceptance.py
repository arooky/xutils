"""指定Jsoncheck AOT的当前帮助示例、恢复、严格输入和输出/文件句柄边界；仅自建数据。"""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys

p = argparse.ArgumentParser(description=__doc__)
p.add_argument('executable', type=Path)
p.add_argument('--fixtures', required=True, type=Path)
p.add_argument('--report', required=True, type=Path)
a = p.parse_args()
exe, root = a.executable.resolve(), a.fixtures.resolve()
root.mkdir(parents=True, exist_ok=False)
original = '{"ok":true,"name":"中文😀","a":{"b":1}}'.encode('utf-8')
(root / 'config.json').write_bytes(original)
(root / 'a.json').write_text('{}', encoding='utf-8')
(root / 'b.json').write_text('[]', encoding='utf-8')
(root / 'bad.json').write_text('{"invalid":}', encoding='utf-8')
(root / 'events.jsonl').write_text('{"ok":true}\n{"ok":false}\n', encoding='utf-8')
for name in ['completion', 'man', '--pretty', '@literal']:
    (root / name).write_text('{}', encoding='utf-8')
rows, completed, unexpected = [], False, None
env = {**os.environ, 'NO_COLOR': '1', 'DOTNET_SYSTEM_IO_DISABLEFILELOCKING': '0'}
flags = subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0

def save():
    a.report.write_text(json.dumps(dict(executable=str(exe), sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),
        completed=completed, unexpected_failure=unexpected, records=rows,
        passed=sum(row['passed'] for row in rows), failed=sum(not row['passed'] for row in rows)),
        ensure_ascii=False, indent=2), encoding='utf-8')

def failed(kind, error, trace):
    global unexpected
    unexpected = dict(type=kind.__name__, reason=str(error)); save()
    sys.__excepthook__(kind, error, trace)
sys.excepthook = failed

def call(name, args, code=0, data=b'', validate=lambda out, err: not err):
    row = dict(name=name, args=args, expected=code, passed=False); rows.append(row)
    r = subprocess.run([str(exe), *args], cwd=root, env=env, input=data,
                       capture_output=True, creationflags=flags, timeout=12)
    row.update(code=r.returncode, stdout_base64=base64.b64encode(r.stdout).decode(),
               stderr_base64=base64.b64encode(r.stderr).decode())
    save()
    out, err = r.stdout.decode('utf-8', 'strict'), r.stderr.decode('utf-8', 'strict')
    assert r.returncode == code and not r.stdout.startswith(b'\xef\xbb\xbf') and not r.stderr.startswith(b'\xef\xbb\xbf') and validate(out, err), row
    row['passed'] = True; save()
    return out

short = call('根短帮助', ['-h'])
assert 'jsoncheck --help' in short and '空行' in short and '敏感' in short
assert [line.strip() for line in short.splitlines() if line.startswith('  jsoncheck ')] == [
    'jsoncheck config.json', 'jsoncheck --get /name config.json']
help_text = call('完整帮助', ['--help'])
expected = ['jsoncheck config.json', 'jsoncheck a.json b.json', 'jsoncheck --json -',
    'jsoncheck --pretty --sort-keys config.json', 'jsoncheck --get /name config.json',
    'jsoncheck --assert /name --assert string:/name config.json',
    'jsoncheck --input-format jsonl --get /ok events.jsonl',
    'jsoncheck --input-format jsonl --quality --assert boolean:/ok --sample-limit 5 events.jsonl --json',
    'jsoncheck --input-format jsonl --quality --rules rules.json events.jsonl',
    'jsoncheck diff before.json after.json --structure',
    'jsoncheck diff before.json after.json --structure --pointer /api --json',
    'jsoncheck --baseline before.json first.json second.json --json',
    'jsoncheck --baseline before.json --input-format jsonl --pointer /api rows.jsonl',
    'jsoncheck --completion bash > jsoncheck-completion.bash', 'jsoncheck --man > jsoncheck.1']
assert [line.strip() for line in help_text.splitlines() if line.startswith('  jsoncheck ')][5:] == expected
assert '查看版本' in help_text and '查看用法和示例' in help_text and 'envelope' not in help_text and '退出码:' in help_text
call('示例-校验文件', ['config.json'], validate=lambda out, err: out.startswith('valid\n') and not err)
call('示例-多文件', ['a.json', 'b.json'], validate=lambda out, err: len(out.splitlines()) == 2 and not err)
call('示例-标准输入JSON报告', ['--json', '-'], data=original, validate=lambda out, err: json.loads(out)['ok'] and not err)
call('示例-美化排序', ['--pretty', '--sort-keys', 'config.json'], validate=lambda out, err: json.loads(out) == json.loads(original) and out.index('"a"') < out.index('"name"') < out.index('"ok"') and not err)
call('示例-Pointer取值', ['--get', '/name', 'config.json'], validate=lambda out, err: json.loads(out) == '中文😀' and not err)
call('示例-多条件断言', ['--assert', '/name', '--assert', 'string:/name', 'config.json'],
     validate=lambda out, err: out.startswith('valid\n') and out.count('status=passed') == 2 and not err)
call('示例-汇总质量', ['--input-format', 'jsonl', '--quality', '--assert', 'boolean:/ok', '--sample-limit', '5', 'events.jsonl', '--json'], validate=lambda out, err:
    json.loads(out)['result']['pointers'][0]['types']['boolean'] == 2 and not err)
(root / 'rules.json').write_text('{"schema":"jsoncheck.rules.v1","assertions":["boolean:/ok"]}', encoding='utf-8')
quality_rules = ['--input-format', 'jsonl', '--quality', '--rules', 'rules.json']
call('示例-复用规则', [*quality_rules, 'events.jsonl'], validate=lambda out, err:
    out.startswith('记录 2，通过 2，失败 0') and '指针 "/ok"，预期 boolean，通过 2' in out and not err)
value_rules = {"schema": "jsoncheck.rules.v1", "assertions": ["string:/service", "number:/status", "string:/msg"],
               "min_records": 1, "non_empty": ["/msg"], "enums": {"/service": ["api", "web"]}}
(root / '中文 规则.json').write_bytes(json.dumps(value_rules).encode())
value_args = [*quality_rules[:-1], '中文 规则.json', '--json', '-v']
good = '{"service":"api","status":200,"msg":"完成"}'.encode()
bad = b'{"service":"private","status":503,"msg":""}'
(root / '第一 份').write_bytes(good + b'\r\n')
(root / '第二 份').write_bytes(good + b'\n' + bad)
(root / '空文件').write_bytes(b'')
call('最低行数拒绝空文件', [*value_args, '空文件'], 1, validate=lambda out, err: not err
     and json.loads(out)['error']['code'] == 'quality_failed'
     and json.loads(out)['result']['min_records_met'] is False and json.loads(out)['result']['invalid'] == 0)
call('旧规则仍接受空文件', [*quality_rules, '--json', '空文件'], validate=lambda out, err: not err
     and 'min_records_met' not in out and 'empty_strings' not in out and 'enum_mismatches' not in out)
call('规则检查管道', [*value_args, '-'], data=good, validate=lambda out, err: not err
     and json.loads(out)['result']['min_records_met'] is True and '完成' not in out and 'api' not in out)
report = json.loads(call('跨文件同一行多个问题', [*value_args, '第一 份', '第二 份'], 1,
    validate=lambda out, err: not err and all(s not in out for s in ('private', 'api', 'web', '503', '完成'))))['result']
assert (report['records'], report['valid'], report['assertion_failures']) == (3, 2, 1)
assert report['pointers'][0]['enum_mismatches'] == report['pointers'][2]['empty_strings'] == 1
assert [(s['source_index'], s['record_line'], s['code']) for s in report['samples']] == [
    (2, 2, 'enum_mismatch'), (2, 2, 'empty_string')]
# 保持 stdin 打开，不发送任何字节。读取业务流后才拒绝规则会导致超时。
(root / 'private.json').write_text('{"schema":"jsoncheck.rules.v1","assertions":["/private~2"]}', encoding='utf-8')
invalid_paths = [('private.json', 'invalid_rules')]
for i, extra in enumerate([{"min_records": -1}, {"non_empty": ["/status"]},
                           {"enums": {"/msg": ["private", "private"]}}]):
    name = f'private-{i}.json'
    (root / name).write_bytes(json.dumps(value_rules | extra).encode())
    invalid_paths.append((name, 'invalid_rules'))
(root / 'private-big.json').write_bytes(json.dumps(value_rules).encode().ljust(65537))
invalid_paths.append(('private-big.json', 'invalid_rules'))
if os.name == 'posix':
    os.mkfifo(root / 'private.fifo')
    invalid_paths.append(('private.fifo', 'not_a_file'))
for path, expected_code in invalid_paths:
    args = ['--input-format', 'jsonl', '--quality', '--rules', str(root / path), '--json', '-v', '-']
    with subprocess.Popen([str(exe), *args], cwd=root, env=env, stdin=subprocess.PIPE,
                          stdout=subprocess.PIPE, stderr=subprocess.PIPE, creationflags=flags) as child:
        try:
            child.wait(timeout=12)
        except subprocess.TimeoutExpired:
            child.kill()
            raise
        out, err = child.communicate()
    failure = json.loads(out)
    rows.append(dict(name='规则失败先于标准输入-' + expected_code, args=args, code=child.returncode,
        stdout_base64=base64.b64encode(out).decode(), stderr_base64=base64.b64encode(err).decode(),
        passed=child.returncode == 3 and not err and failure['result'] is None
        and failure['error']['code'] == expected_code and b'private' not in out))
    save()
call('示例-JSONL逐条取值', ['--input-format', 'jsonl', '--get', '/ok', 'events.jsonl'], validate=lambda out, err: out == 'true\nfalse\n' and not err)
(root / 'before.json').write_text('{"api":{"id":7788,"old":1}}', encoding='utf-8')
(root / 'after.json').write_text('{"api":{"id":"secret","new":null}}', encoding='utf-8')
(root / 'first.json').write_bytes((root / 'before.json').read_bytes())
(root / 'second.json').write_bytes((root / 'after.json').read_bytes())
(root / 'rows.jsonl').write_bytes((root / 'first.json').read_bytes() + b'\r\n' + (root / 'second.json').read_bytes())
call('示例-按基准检查多文件', ['--baseline', 'before.json', 'first.json', 'second.json', '--json'], 1,
     validate=lambda out, err: not err and 'secret' not in out and '7788' not in out
     and [json.loads(row)['ok'] for row in out.splitlines()] == [True, False])
call('示例-按基准检查JSONL', ['--baseline', 'before.json', '--input-format', 'jsonl', '--pointer', '/api', 'rows.jsonl'], 1,
     validate=lambda out, err: not err and '第 1 行  结构相同' in out and '第 2 行  结构不同' in out and 'secret' not in out)
diff = ['diff', 'before.json', 'after.json', '--structure']
call('示例-结构变化', diff, 1, validate=lambda out, err: not err and '类型变化 "/api/id"' in out
     and 'secret' not in out and '7788' not in out)
call('示例-子树结构变化', [*diff, '--pointer', '/api', '--json'], 1,
     validate=lambda out, err: not err and 'secret' not in out and '7788' not in out
     and json.loads(out)['error']['code'] == 'structure_mismatch'
     and [item['kind'] for item in json.loads(out)['result']['changes']] == ['type_changed', 'added', 'missing'])
call('同一结构', ['diff', 'before.json', 'before.json', '--structure', '-q'],
     validate=lambda out, err: out == 'equal\n' and not err)
call('无法比较', ['diff', 'bad.json', 'before.json', '--structure', '--json'], 3,
     validate=lambda out, err: json.loads(out)['error']['code'] == 'invalid_json' and not err)
completion = call('示例-补全', ['--completion', 'bash'], validate=lambda out, err: out.startswith('# jsoncheck') and not err)
(root / 'jsoncheck-completion.bash').write_text(completion, encoding='utf-8')
manual = call('示例-手册', ['--man'], validate=lambda out, err: out.startswith('.TH JSONCHECK 1') and '0.15.0' in out and not err)
(root / 'jsoncheck.1').write_text(manual, encoding='utf-8')
call('普通文件名不被工件抢占', ['completion', 'man'])
call('显式分隔后文件逐字保留', ['--', '--pretty', '@literal'])
call('未知选项仍用法错误', ['--not-an-option', '--', '--pretty'], 2, validate=lambda out, err: not out and bool(err))
for args in [['--expect-type', 'true'], ['--get'], ['--unknown-option']]:
    call('解析期JSON-' + args[0], ['--json', *args], 2,
         validate=lambda out, err: json.loads(out)['error']['code'] == 'usage' and not err)
for mode in ['json', 'jsonl']:
    call('严格坏字节-' + mode, ['--json', '--input-format', mode, '-'], 3, b'\xff\n',
         lambda out, err: json.loads(out)['error']['code'] == 'invalid_encoding' and not err)
    call('NUL不当EOF-' + mode, ['--json', '--input-format', mode, '-'], 1, b'{}\x00\n',
         lambda out, err: json.loads(out)['error']['code'] == 'invalid_json' and not err)
    call('CtrlZ不当EOF-' + mode, ['--json', '--input-format', mode, '-'], 1, b'{}\x1a\n',
         lambda out, err: json.loads(out)['error']['code'] == 'invalid_json' and not err)
call('JSON接受BOM', ['--json', '-'], data=b'\xef\xbb\xbf{}', validate=lambda out, err: json.loads(out)['ok'] and json.loads(out)['result']['bytes'] == 2 and not err)
call('JSONL拒绝BOM', ['--json', '--input-format', 'jsonl', '-'], 1, b'\xef\xbb\xbf{}\n', lambda out, err: json.loads(out)['error']['code'] == 'invalid_json' and not err)
call('JSONL空流', ['--input-format', 'jsonl', '-'], validate=lambda out, err: not out and not err)
call('坏记录后恢复', ['--json', '--input-format', 'jsonl', '-'], 3,
     original + b'\n{bad}\n\xff\n{}\n', lambda out, err: [row['ok'] for row in map(json.loads, out.splitlines())] == [True, False, False, True] and not err)
call('坏文件和缺文件后恢复', ['--json', 'config.json', 'bad.json', 'missing.json', 'a.json'], 4,
     validate=lambda out, err: [row['ok'] for row in map(json.loads, out.splitlines())] == [True, False, False, True] and not err)
for exclusive in [False, True]:
    if os.name == 'nt':
        import ctypes as c
        from ctypes import wintypes as w
        kernel = c.WinDLL('kernel32', use_last_error=True)
        kernel.CreateFileW.argtypes = [w.LPCWSTR, w.DWORD, w.DWORD, c.c_void_p, w.DWORD, w.DWORD, w.HANDLE]
        kernel.CreateFileW.restype = w.HANDLE
        kernel.CloseHandle.argtypes = [w.HANDLE]
        handle = kernel.CreateFileW(str(root / 'config.json'), 0x80000000, 0 if exclusive else 1, None, 3, 0, None)
        assert handle != c.c_void_p(-1).value, c.get_last_error()
        close = lambda: kernel.CloseHandle(handle)
    else:
        import fcntl
        held = (root / 'config.json').open('rb')
        fcntl.flock(held, (fcntl.LOCK_EX if exclusive else fcntl.LOCK_SH) | fcntl.LOCK_NB)
        close = held.close
    try:
        call('独占锁映射5' if exclusive else '共享读锁仍可读', ['--json', 'config.json'], 5 if exclusive else 0,
             validate=lambda out, err: not err and (json.loads(out)['error']['code'] == 'permission_denied' if exclusive else json.loads(out)['ok']))
        if exclusive:
            call('无法读取规则先于数据失败', ['--input-format', 'jsonl', '--quality', '--rules', 'config.json',
                '--json', 'missing.json'], 5, validate=lambda out, err: not err and 'config.json' not in out
                and json.loads(out)['error']['code'] == 'permission_denied' and json.loads(out)['result'] is None)
    finally:
        close()
call('释放锁后可恢复读取', ['--json', 'config.json'], validate=lambda out, err: json.loads(out)['ok'] and not err)
for name, args, channel in [('帮助断管', ['-h'], 'stdout'),
                            ('规则报告断管', [*quality_rules, '--json', 'events.jsonl'], 'stdout'), ('错误通道断管', ['missing.json'], 'stderr')]:
    child = subprocess.Popen([str(exe), *args], cwd=root, env=env, stdout=subprocess.PIPE,
                             stderr=subprocess.PIPE, creationflags=flags)
    getattr(child, channel).close(); setattr(child, channel, None)
    out, err = child.communicate(timeout=12)
    out, err = out or b'', err or b''
    rows.append(dict(name=name, code=child.returncode, stdout_base64=base64.b64encode(out).decode(),
        stderr_base64=base64.b64encode(err).decode(), passed=child.returncode == 1 and
        not out and ('Exception' not in err.decode('utf-8', 'strict')) and (bool(err) if channel == 'stdout' else not err)))
    save()
assert (root / 'config.json').read_bytes() == original
completed = True; save()
assert all(row['passed'] for row in rows)
print(f'{len(rows)}项任务/输入输出边界通过')
