"""标准流真实普通文件/管道顺序与 Timex 输出分流回归；只创建本次私有夹具。"""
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
    parser.add_argument('--probe', type=Path)
    parser.add_argument('--timex', type=Path)
    parser.add_argument('--out', required=True, type=Path)
    args = parser.parse_args()
    assert args.probe or args.timex, '至少指定一个本次实物'
    root = args.out.resolve()
    root.mkdir(parents=True, exist_ok=False)
    rows = []
    flags = subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0

    def check(name, action):
        row = dict(name=name, passed=False)
        rows.append(row)
        try:
            action(row)
            row['passed'] = True
        except Exception as error:
            row['error'] = repr(error)

    if args.probe:
        probe = str(args.probe.resolve())
        for mode in ['--order', '--order-error', '--order-merged']:
            for offset in [0, 7]:
                name = f'probe-file-{mode[2:]}-offset{offset}'

                def file_case(row, mode=mode, offset=offset, name=name):
                    path = root / (name + '.bin')
                    prefix = b'prefix:'[:offset]
                    with path.open('w+b', buffering=0) as output:
                        output.write(prefix + b'_' * 12)
                        output.seek(offset)
                        redirect = dict(stdout=output, stderr=output) if mode == '--order-merged' else (
                            dict(stdout=subprocess.PIPE, stderr=output) if mode == '--order-error' else
                            dict(stdout=output, stderr=subprocess.PIPE))
                        child = subprocess.run([probe, mode], **redirect, timeout=10, creationflags=flags)
                    data = path.read_bytes()
                    row.update(exit_code=child.returncode, actual_base64=base64.b64encode(data).decode())
                    assert child.returncode == 0 and data == prefix + b'ABC' + b'_' * 9, row
                    assert not (child.stdout or child.stderr), (child.stdout, child.stderr)
                check(name, file_case)

            def pipe_case(row, mode=mode):
                redirect = dict(stdout=subprocess.PIPE, stderr=subprocess.STDOUT if mode == '--order-merged' else subprocess.PIPE)
                child = subprocess.run([probe, mode], **redirect, timeout=10, creationflags=flags)
                actual = child.stderr if mode == '--order-error' else child.stdout
                row.update(exit_code=child.returncode, actual_base64=base64.b64encode(actual).decode())
                assert child.returncode == 0 and actual == b'ABC', row
            check(f'probe-pipe-{mode[2:]}', pipe_case)

    if args.timex:
        timex = str(args.timex.resolve())
        child_path = root / 'child.py'
        child_path.write_text("import os\nos.write(1, b'child-out\\n')\nos.write(2, b'child-err\\n')\nraise SystemExit(7)\n", encoding='utf-8')
        for json_mode, verbose, count in [(True, False, 1), (True, False, 3), (False, False, 1), (False, True, 3)]:
            for route in ['pipe', 'files', 'merged']:
                name = f'timex-{route}-json{int(json_mode)}-verbose{int(verbose)}-runs{count}'

                def timex_case(row, json_mode=json_mode, verbose=verbose, count=count, route=route, name=name):
                    argv = [timex, '--no-color', '--runs', str(count)]
                    if json_mode:
                        argv.append('--json')
                    if verbose:
                        argv.append('-v')
                    argv += ['--', sys.executable, str(child_path)]
                    row['command'] = argv
                    if route == 'pipe':
                        result = subprocess.run(argv, capture_output=True, timeout=30, creationflags=flags)
                        output, error = result.stdout, result.stderr
                    else:
                        with (root / (name + '.stdout')).open('wb') as out, (root / (name + '.stderr')).open('wb') as err:
                            result = subprocess.run(argv, stdout=out, stderr=out if route == 'merged' else err, timeout=30, creationflags=flags)
                        output = (root / (name + '.stdout')).read_bytes()
                        error = (root / (name + '.stderr')).read_bytes()
                    row.update(exit_code=result.returncode, stdout_base64=base64.b64encode(output).decode(), stderr_base64=base64.b64encode(error).decode())
                    assert result.returncode == 0, row
                    diagnostics = output if route == 'merged' else error
                    assert (diagnostics if json_mode else output).count(b'child-out\n') == count, row
                    assert diagnostics.count(b'child-err\n') == count, row
                    if json_mode:
                        # 仅调用方主动合并标准流时才会有前缀。
                        start = output.index(b'{"tool":"timex"') if route == 'merged' else 0
                        envelope = json.loads(output[start:])
                        assert envelope['ok'] and envelope['result']['runs'] == count
                        assert all(t['exit_code'] == 7 for t in envelope['result']['timings'])
                    else:
                        decoded = diagnostics.decode('utf-8', 'strict')
                        assert '轮以非 0 退出' in decoded, row
                        if verbose:
                            assert decoded.index('计时') < decoded.index('child-err\n') < decoded.index('轮以非 0 退出'), row
                check(name, timex_case)

        # JSON 只解析报告后缀；子进程的任意原始字节必须完整、按原顺序保留。
        binary_out = b'out\x00\xff\r\n' + '中文😀'.encode('utf-8') + b'\n'
        binary_err = b'err\x00\x80\xff\r\n' + '错误'.encode('utf-8') + b'\n'
        binary_child = root / 'binary-child.py'
        binary_child.write_text(f'import os\nos.write(1, {binary_out!r})\nos.write(2, {binary_err!r})\nraise SystemExit(7)\n', encoding='utf-8')
        for count in [1, 3]:
            for route in ['pipe', 'files', 'merged']:
                name = f'timex-binary-{route}-runs{count}'

                def binary_case(row, count=count, route=route, name=name):
                    argv = [timex, '--json', '--runs', str(count), '--', sys.executable, str(binary_child)]
                    row['command'] = argv
                    if route == 'pipe':
                        result = subprocess.run(argv, capture_output=True, timeout=30, creationflags=flags)
                        output, error = result.stdout, result.stderr
                    else:
                        with (root / (name + '.stdout')).open('wb') as out, (root / (name + '.stderr')).open('wb') as err:
                            result = subprocess.run(argv, stdout=out, stderr=out if route == 'merged' else err, timeout=30, creationflags=flags)
                        output = (root / (name + '.stdout')).read_bytes()
                        error = (root / (name + '.stderr')).read_bytes()
                    size = len(binary_out) + len(binary_err)
                    start = size * count if route == 'merged' else 0
                    data = output[:start] if route == 'merged' else error
                    row.update(exit_code=result.returncode, stdout_base64=base64.b64encode(output).decode(),
                               stderr_base64=base64.b64encode(error).decode())
                    assert result.returncode == 0 and len(data) == size * count, row
                    assert route != 'merged' or not error, row
                    for i in range(0, len(data), size):
                        assert data[i:i+size] in (binary_out + binary_err, binary_err + binary_out), row
                    envelope = json.loads(output[start:])
                    assert envelope['result']['child_output'] == 'stderr'
                    assert envelope['ok'] and envelope['result']['runs'] == count
                    assert all(t['exit_code'] == 7 for t in envelope['result']['timings'])
                check(name, binary_case)

    artifacts = {key: dict(path=str(value.resolve()), sha256=hashlib.sha256(value.read_bytes()).hexdigest())
                 for key, value in [('probe', args.probe), ('timex', args.timex)] if value}
    report = dict(platform='win-x64' if os.name == 'nt' else 'linux-x64', artifacts=artifacts,
                  records=rows, passed=sum(row['passed'] for row in rows), failed=sum(not row['passed'] for row in rows))
    (root / 'summary.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps(dict(passed=report['passed'], failed=report['failed'], report=str(root / 'summary.json')), ensure_ascii=False))
    return int(bool(report['failed']))


if __name__ == '__main__':
    raise SystemExit(main())
