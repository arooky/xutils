#!/usr/bin/env python3
"""Envx原生产物任务/负例/字节验收；仅使用自建夹具和白名单子进程环境。"""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('executable', type=Path)
    parser.add_argument('--fixtures', required=True, type=Path)
    parser.add_argument('--report', required=True, type=Path)
    args = parser.parse_args()
    exe = args.executable.resolve()
    root = args.fixtures.resolve()
    root.mkdir(parents=True, exist_ok=False)
    existing = root / '存在 空格;目录'
    existing.mkdir()
    missing = root / '未创建'
    entries = [str(existing), str(missing), str(existing)]
    # Windows方言允许引号保护分号；Unix分号本身不是PATH分隔符。
    path = os.pathsep.join('"' + p + '"' if os.name == 'nt' else p for p in entries)
    env = {'PATH': path, 'ENVX_SYNTHETIC': '中文值😀', 'ENVX_EMPTY': '', 'NO_COLOR': '1'}
    if os.name == 'nt':
        env['SystemRoot'] = os.environ['SystemRoot']
    results = []

    def run(name, argv, code=0, data=b'', expect=None, contains=(), err_contains=(), check=None):
        item = {'name': name, 'argv': argv, 'expected_exit': code}
        try:
            child = subprocess.run([str(exe), *argv], input=data, capture_output=True,
                                   env=env, cwd=root, timeout=15)
            item.update(exit=child.returncode, stdout_base64=base64.b64encode(child.stdout).decode(),
                        stderr_base64=base64.b64encode(child.stderr).decode())
            out = child.stdout.decode('utf-8', errors='strict')
            err = child.stderr.decode('utf-8', errors='strict')
            assert child.returncode == code, (child.returncode, code, out, err)
            assert not child.stdout.startswith(b'\xef\xbb\xbf')
            assert not child.stderr.startswith(b'\xef\xbb\xbf')
            assert '\x1b[' not in out + err
            if expect is not None:
                assert child.stdout == expect, (child.stdout, expect)
            for text in contains:
                assert text in out, text
            for text in err_contains:
                assert text in err, text
            if code == 0:
                assert not err, err
            if check:
                assert check(out, err) is not False, '结果模型断言失败'
            item['passed'] = True
            return child.stdout
        except Exception as error:
            item.update(passed=False, error=repr(error))
            return b''
        finally:
            results.append(item)

    def query(out, _):
        value = json.loads(out)
        assert value['version'] == '0.9.2'
        assert value['result']['value'] == '中文值😀'
        assert value['result']['exists'] is True

    def split(out, _):
        value = json.loads(out)['result']
        assert value['count'] == 3 and value['missing'] == 1 and value['duplicates'] == 1
        assert [e['raw'] for e in value['entries']] == entries
        assert value['entries'][2]['duplicate_of'] == 1

    def error_code(expected):
        def check(out, err):
            obj = json.loads(out)
            assert not obj['ok'] and obj['result'] is None and obj['error']['code'] == expected
            assert not err
        return check

    run('version', ['--version'], contains=('envx 0.9.2',))
    help_bytes = run('help', ['--help'], contains=('查询变量', '查看用法和示例', '查看版本', 'envx --split PATH'))
    help_text = help_bytes.decode('utf-8')
    for forbidden in ['envelope', '机器轨', '标准流读写失败', '通用退出码', '静态模板', '内嵌roff']:
        results.append({'name': 'help-no-' + forbidden, 'passed': forbidden not in help_text})
    run('default-query', ['ENVX_SYNTHETIC'], contains=('name', 'ENVX_SYNTHETIC', '中文值😀'))
    run('quiet-query', ['-q', 'ENVX_SYNTHETIC'], expect='中文值😀\n'.encode())
    run('empty-is-present', ['-q', 'ENVX_EMPTY'], expect=b'\n')
    run('missing', ['-q', 'ENVX_ABSENT'], code=1, expect=b'')
    run('query-json', ['--json', 'ENVX_SYNTHETIC'], check=query)
    run('query-verbose', ['-v', 'ENVX_SYNTHETIC'], contains=('source', 'process', 'length'))
    run('quiet-wins', ['-q', '-v', 'ENVX_SYNTHETIC'], expect='中文值😀\n'.encode())
    run('example-path', ['PATH'], contains=tuple(str(p).replace('\\', '\\\\') for p in (existing, missing)))
    run('example-split', ['--split', 'PATH'], contains=('missing', 'duplicate'))
    run('split-json', ['--json', '--split', 'PATH'], check=split)
    run('split-quiet', ['-q', '--split', 'PATH'], expect=('\n'.join(entries) + '\n').encode())
    run('list', [], contains=('ENVX_SYNTHETIC\n', 'ENVX_EMPTY\n'), check=lambda out, err: '=' not in out)
    run('list-reveal', ['--reveal'], contains=('ENVX_SYNTHETIC=中文值😀', 'ENVX_EMPTY='))
    run('example-list-names', ['-q'], contains=('ENVX_SYNTHETIC\n', 'ENVX_EMPTY\n'),
        check=lambda out, err: out.index('ENVX_EMPTY') < out.index('ENVX_SYNTHETIC'))
    run('list-json', ['--json'], check=lambda out, err: {'name': 'ENVX_SYNTHETIC'} in json.loads(out)['result']['variables'] and '中文值' not in out)
    config = root / '.env'
    config.write_bytes(('\ufeff# 合成配置\nFOO=首次\nFOO=中文值😀\nEMPTY=\nQUOTED="保留 引号"\n'
                        'completion=普通变量\nman=普通手册名\n--man=减号名称\nPATH=' + path + '\n').encode())
    run('example-check', ['--check', 'PATH', 'ENVX_DEMO'], code=1,
        expect=b'non_empty\tPATH\nmissing\tENVX_DEMO\n')
    run('example-check-non-empty', ['--check', '--non-empty', '--file', '.env', 'FOO', 'EMPTY'],
        code=1, expect=b'non_empty\tFOO\nempty\tEMPTY\n')
    run('check-quiet', ['--check', '-q', 'ENVX_EMPTY', 'ENVX_SYNTHETIC'], expect=b'')
    names = b'ENVX_SYNTHETIC\r\nENVX_EMPTY\nENVX_ABSENT\nENVX_SYNTHETIC'
    (root / 'names.txt').write_bytes(b'\xef\xbb\xbf' + names)
    run('names-file', ['--check', '--names-from', 'names.txt'], code=1,
        expect=('non_empty\tENVX_SYNTHETIC\nempty\tENVX_EMPTY\nmissing\tENVX_ABSENT\n'
                'non_empty\tENVX_SYNTHETIC\n汇总\t总数 4，缺失 1，空值 1，通过 3\n').encode())

    def check_name_list(out, err):
        obj = json.loads(out)
        assert not err and '中文值' not in out
        assert not obj['ok'] and obj['error']['code'] == 'check_failed'
        result = obj['result']
        assert set(result) == {'target', 'file', 'non_empty', 'checks', 'summary'}
        assert result['target'] == 'process' and result['file'] is None and result['non_empty']
        assert result['summary'] == {'total': 4, 'missing': 1, 'empty': 1, 'passed': 2}
        assert [c['name'] for c in result['checks']] == names.decode().splitlines()
        assert all(set(c) == {'name', 'state', 'passed'} for c in result['checks'])
        assert [c['passed'] for c in result['checks']] == [True, False, False, True]

    run('names-stdin', ['--check', '--non-empty', '--names-from', '-', '--json'], data=names, code=1, check=check_name_list)
    run('names-quiet', ['--check', '--names-from', '-', '-q', '-v'], data=names, code=1, expect=b'ENVX_ABSENT\n')
    run('names-all-pass', ['--check', '--names-from', '-', '-q'], data=b'ENVX_EMPTY\nENVX_SYNTHETIC', expect=b'')
    run('names-bad-assignment', ['--check', '--names-from', '-', '--json'], data=b'PATH\nKEY=never-echo',
        code=3, check=lambda out, err: 'never-echo' not in out + err and error_code('invalid_name')(out, err))
    run('names-invalid-utf8', ['--check', '--names-from', '-', '--json'], data=b'PATH\n\xf0',
        code=3, check=error_code('invalid_encoding'))
    run('names-empty', ['--check', '--names-from', '-', '--json'], code=3, check=error_code('invalid_name'))
    run('names-too-large', ['--check', '--names-from', '-', '--json'], data=b'A' * 1048577,
        code=3, check=error_code('invalid_input'))
    run('names-conflict', ['--check', '--names-from', '-', '--file', '-', '--json'], code=2, check=error_code('usage'))

    def check_states(out, err):
        obj = json.loads(out)
        assert not err and '中文值' not in out and 'value' not in out
        assert not obj['ok'] and obj['error']['code'] == 'check_failed'
        assert obj['result'] == dict(target='file', file='-', non_empty=True, checks=[
            dict(name='FOO', state='non_empty', passed=True),
            dict(name='EMPTY', state='empty', passed=False),
            dict(name='foo', state='missing', passed=False),
            dict(name='FOO', state='non_empty', passed=True)])
    run('check-stdin-json', ['--json', '--check', '--non-empty', '--file', '-', 'FOO', 'EMPTY', 'foo', 'FOO'],
        code=1, data=config.read_bytes(), check=check_states)
    run('example-file-query', ['--file', '.env', 'FOO'], contains=('中文值😀',))
    run('file-last-wins-json', ['--json', '--file', '.env', 'FOO'], check=query)
    run('file-empty', ['-q', '--file', '.env', 'EMPTY'], expect=b'\n')
    run('file-quotes-raw', ['-q', '--file', '.env', 'QUOTED'], expect='"保留 引号"\n'.encode())
    (root / '--man').write_text('FOO=显式文件值\n', encoding='utf-8')
    run('flag-name-file-explicit-value', ['-q', '--file=--man', 'FOO'], expect='显式文件值\n'.encode())
    for name, value in [('completion', '普通变量'), ('man', '普通手册名'), ('--man', '减号名称')]:
        run('literal-name-' + name, ['--file', '.env', '-q', '--', name], expect=(value + '\n').encode())
    data = 'FOO=中文值😀\nEMPTY=\n'.encode()
    run('example-stdin-query', ['--file', '-', 'FOO'], data=data, contains=('中文值😀',))
    run('stdin-quiet', ['-q', '--file', '-', 'FOO'], data=data, expect='中文值😀\n'.encode())
    run('stdin-BOM', ['-q', '--file', '-', 'FOO'], data=b'\xef\xbb\xbf' + data, expect='中文值😀\n'.encode())
    run('stdin-no-env-fallback', ['-q', '--file', '-', 'ENVX_SYNTHETIC'], code=1, data=data, expect=b'')
    long_value = ('中😀' * 20000) + '\x00内嵌\x1a结束'
    run('stdin-long-unicode-NUL-CtrlZ', ['-q', '--file', '-', 'LONG'],
        data=('LONG=' + long_value + '\n').encode(), expect=(long_value + '\n').encode())
    for name, payload, reason in [('bad-utf8', b'FOO=ok\nBAD=\xff', 'invalid_encoding'),
                                  ('truncated-utf8', b'FOO=\xe4\xb8', 'invalid_encoding'),
                                  ('utf16-not-accepted', b'\xff\xfeF\0=\0x\0', 'invalid_encoding'),
                                  ('bad-line', b'FOO=ok\ninvalid secret sentinel', 'invalid_line'),
                                  ('export-not-supported', b'export FOO=sentinel', 'invalid_line')]:
        run(name, ['--json', '--file', '-', 'FOO'], code=3, data=payload, check=error_code(reason))
    for name, argv in [('split-needs-name', ['--split']), ('file-target-conflict', ['--file', '-', '--target', 'process']),
                       ('unknown-flag', ['--unknown']), ('extra-name', ['FOO', 'BAR']),
                       ('missing-file-value', ['--file']), ('missing-shell', ['--completion']),
                       ('bad-shell', ['--completion', 'fish']), ('docs-query-conflict', ['--man', '--file', '-']),
                       ('docs-both', ['--man', '--completion', 'bash']), ('docs-duplicate', ['--man', '--man'])]:
        run(name, argv, code=2, expect=b'')
    run('invalid-name-json', ['--json', 'BAD=NAME'], code=3, check=error_code('invalid_name'))
    run('unknown-target', ['--json', '--target', 'unknown'], code=3, check=error_code('invalid_target'))
    run('missing-file', ['--json', '--file', '缺失配置.env'], code=4, check=error_code('not_found'))
    run('directory-not-file', ['--json', '--file', str(existing)], code=4, check=error_code('not_found'))
    if os.name != 'nt':
        for target in ['user', 'machine']:
            run('unsupported-' + target, ['--json', '--target', target, 'ENVX_SYNTHETIC'], code=3, check=error_code('unsupported_target'))
        fifo = root / 'pipe.env'
        os.mkfifo(fifo)
        run('FIFO-not-file', ['--json', '--file', str(fifo)], code=4, check=error_code('not_found'))
        for device in ['/dev/null', '/dev/zero']:
            run('device-not-file-' + device, ['--json', '--file', device], code=4, check=error_code('not_found'))
    for shell in ['bash', 'zsh', 'pwsh']:
        script = run('completion-' + shell, ['--completion', shell], contains=('# envx', '--file', '--target', '--completion', '--man'))
        (root / ('envx-completion.' + shell)).write_bytes(script)
    manual = run('manual', ['--man'], contains=('.TH ENVX 1', '0.9.2', '.SH EXIT STATUS', '.SH EXAMPLES'))
    (root / 'envx.1').write_bytes(manual)
    run('redirect-file-source', ['-q', '--file', '.env', 'FOO'], expect='中文值😀\n'.encode())
    # 独立文件重定向：不经捕获流解码，不让文本模式掩盖BOM、换行或非BMP损失。
    output_file = root / '输出 空格;😀.txt'
    with output_file.open('wb') as output:
        child = subprocess.run([str(exe), '-q', '--file', str(config), 'FOO'], stdout=output,
                               stderr=subprocess.PIPE, env=env, cwd=root, timeout=15)
    results.append({'name': 'real-output-file-bytes', 'passed': child.returncode == 0 and not child.stderr and output_file.read_bytes() == '中文值😀\n'.encode()})
    for channel, argv in [('stdout', ['-q', '--file', str(config), 'FOO']),
                          ('stderr', ['--file', str(root / '缺失配置.env'), 'FOO'])]:
        read_fd, write_fd = os.pipe()
        os.close(read_fd)
        try:
            other = 'stderr' if channel == 'stdout' else 'stdout'
            child = subprocess.Popen([str(exe), *argv], env=env, cwd=root,
                                     **{channel: write_fd, other: subprocess.PIPE})
            os.close(write_fd)
            write_fd = -1
            out, err = child.communicate(timeout=10)
            passed = child.returncode == 1
            if channel == 'stdout':
                passed = passed and err == 'envx: 标准流读写失败。\n'.encode()
            else:
                passed = passed and not out
            results.append(dict(name=channel + '-closed-pipe', passed=passed, exit=child.returncode,
                                stdout_base64=base64.b64encode(out or b'').decode(),
                                stderr_base64=base64.b64encode(err or b'').decode()))
        finally:
            if write_fd != -1:
                os.close(write_fd)
            if child.poll() is None:
                child.kill()
                child.communicate()
    report = {'executable': str(exe), 'sha256': hashlib.sha256(exe.read_bytes()).hexdigest(),
              'platform': sys.platform, 'fixtures': str(root), 'results': results,
              'passed': sum(r['passed'] for r in results), 'failed': sum(not r['passed'] for r in results)}
    args.report.parent.mkdir(parents=True, exist_ok=True)
    args.report.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
    print(f"{report['passed']}通过，{report['failed']}失败；报告：{args.report}")
    for result in results:
        if not result['passed']:
            print(result)
    return bool(report['failed'])


if __name__ == '__main__':
    sys.exit(main())
