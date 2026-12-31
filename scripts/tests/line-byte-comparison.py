"""核对 diffline 与 hashx 手册中同一组文件的行比较和字节摘要。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile


def check_case(folder, work, content, line_exit):
    original = b'abc'
    (work / 'before.txt').write_bytes(original)
    (work / 'copy.txt').write_bytes(content)

    def check(condition, message):
        if not condition:
            raise AssertionError(f'copy.txt={content!r}，{message}')

    def run(tool, code, *args):
        exe = folder / (tool + ('.exe' if os.name == 'nt' else ''))
        proc = subprocess.run([exe, *args, 'before.txt', 'copy.txt'], cwd=work,
                              input=b'', capture_output=True, timeout=10)
        check(proc.returncode == code, f'{tool} 应返回 {code}，实际返回 {proc.returncode}')
        check(not proc.stderr, f'{tool} 写入了意外的诊断')
        return proc.stdout.decode('utf-8')

    report = json.loads(run('diffline', line_exit, '--json'))
    result = report['result']
    if line_exit == 3:
        check(result is None and report['error']['code'] == 'invalid_encoding',
              '坏编码应报告解码失败且没有比较结果')
    else:
        same = line_exit == 0
        check(result['identical'] is same, '行比较结论不符')
        check(report['error'] is None if same else report['error']['code'] == 'different',
              '行比较错误码不符')
        check((result['added'], result['deleted'], result['changed'], result['first_line']) ==
              ((0, 0, 0, None) if same else (1, 0, 0, 2)), '差异块计数或首行不符')
        extra = dict(kind='add', left_start=2, left_count=0, right_start=2, right_count=1)
        check(result['hunks'] == ([] if same else [extra]), '差异块位置或长度不符')

    equal = original == content
    code = 0 if equal else 1
    text = run('hashx', code, 'compare')
    check(text.splitlines() == ['equal' if equal else 'not equal'], '摘要比较文本不符')
    report = json.loads(run('hashx', code, 'compare', '--json'))
    result = report['result']
    check(result['equal'] is equal and result['algorithm'] == 'sha256', '摘要比较结论或算法不符')
    for side, data in [('left', original), ('right', content)]:
        check(result[side]['size'] == len(data) and result[side]['hash'] == hashlib.sha256(data).hexdigest(),
              f'{side} 的大小或摘要与原始字节不符')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bin', type=Path, required=True, help='含 diffline 和 hashx 的程序目录')
    folder = parser.parse_args().bin.resolve(strict=True)
    cases = [(b'abc', 0), (b'abc\n', 0), (b'abc\r\n', 0), (b'abc\n\n', 1), (b'abc\xff', 3)]
    with tempfile.TemporaryDirectory() as tmp:
        for content, line_exit in cases:
            check_case(folder, Path(tmp), content, line_exit)
    print(f'diffline 与 hashx 的 {len(cases)} 组行和字节对照通过')


if __name__ == '__main__':
    main()
