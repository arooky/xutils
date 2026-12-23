"""通过实际程序检查 NUL 清单。每个用例只读私有临时目录中的业务夹具。"""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

exe = Path(sys.argv[1]).resolve()
flag = '--files0-from'


def run(*args, data=b'', code=0, human=False):
    command = [exe, *([] if human else ['--json']), *args]
    result = subprocess.run(command, cwd=root, input=data, capture_output=True, timeout=10)
    if result.returncode != code:
        raise AssertionError((args, code, result.returncode, result.stdout, result.stderr))
    if human:
        return result
    return json.loads(result.stdout)


def invalid(*args, code=3, error='invalid_path', data=b''):
    doc = run(*args, code=code, data=data)
    if doc['ok'] or doc['result'] is not None or doc['error']['code'] != error:
        raise AssertionError(doc)


with tempfile.TemporaryDirectory(prefix='files0-') as folder:
    root = Path(folder)
    names = ['-', '--json', '@path', 'man', 'completion', ' 中文 文件', '\ufeff保留', '😀', '-']
    if os.name != 'nt':
        names += ['a\r\nb', '尾空格 ', ' ']
    content = b'hello\r\n'
    for name in names:
        (root/name).write_bytes(content)
    entries = ''.join(name+'\0' for name in names).encode()
    source = root/'清单 文件.bin'
    source.write_bytes(entries)
    doc = run(flag, source.name)
    assert doc == run(flag, '-', data=entries)
    files = doc['result']['files']
    assert [row['path'] for row in files] == names
    assert all(r['ok'] and r['size'] == len(content) for r in files)
    assert run(flag, '-', data=b'')['result']['files'] == []
    assert run(flag, '-', human=True).stdout == b''
    human = run(flag, '不存在', code=4, human=True)
    assert not human.stdout and human.stderr
    assert run(flag, '-', data=b'man\0', human=True).stdout
    partial = run(flag, '-', code=4, data=b'missing\0man\0')
    assert partial['error']['code'] == 'partial_failure'
    assert [r['ok'] for r in partial['result']['files']] == [False, True]

    # 同一份清单里的诊断相互独立，缺失路径不影响其余格式。
    (root/'空.zip').write_bytes(b'PK\x05\x06'+bytes(18))
    (root/'short.zip').write_bytes(b'PK\x03\x04')
    batch = '空.zip\0missing\0man\0short.zip\0'.encode()
    mixed = run('--entries', '--diagnose', flag, '-', code=4, data=batch)
    assert mixed['error']['code'] == 'partial_failure'
    empty, missing, plain, short = mixed['result']['files']
    assert empty['zip']['diagnostic'] == {'status': 'empty', 'reason': 'empty_directory'}
    assert empty['zip']['entries'] == [] and not missing['ok'] and plain['zip'] is None
    assert short['zip']['diagnostic'] == {'status': 'incomplete', 'reason': 'end_not_found'}
    invalid('--entries', '--diagnose', flag, '-', data=batch[:-1])

    # 清单来源名恰好为工件命令，不能转入 man 分派。
    (root/'man').write_bytes(b'-\0')
    assert run(flag, 'man')['result']['files'][0]['path'] == '-'
    (root/'man').write_bytes(content)
    for bad in [b'\0', b'man\0\0', b'man\0cut', b'man', b'-\0truncated']:
        invalid(flag, '-', data=bad)
    for bad in [b'\xff', b'\xc0\x80', b'\xed\xa0\x80', b'\xf4\x90\x80\x80', b'\xf0\x90']:
        invalid(flag, '-', error='invalid_encoding', data=b'man\0'+bad+b'\0')
    invalid(flag, 'missing', code=4, error='not_found')
    invalid(flag, '.')
    for usage in [(flag,), (flag, '-', '-'), (flag, '-', '--', 'man'), (flag, '-', flag, '-')]:
        invalid(*usage, code=2, error='usage_error')
    if os.name != 'nt':
        (root/'link').symlink_to(source)
        invalid(flag, 'link')
        os.mkfifo(root/'pipe')
        invalid(flag, 'pipe')
        invalid(flag, '/dev/null')
        if os.geteuid() != 0:
            source.chmod(0)
            try:
                invalid(flag, source.name, code=5, error='permission_denied')
            finally:
                source.chmod(0o600)
    for shell in ['bash', 'zsh', 'pwsh']:
        assert flag.encode() in run('completion', shell, human=True).stdout
    assert run(flag, '-', '--hex', '2', data=b'-\0')['result']['files'][0]['hex'] == '6865'
    assert run(flag, '-', data=b'.\0', code=3)['result']['files'][0]['error']['code'] == 'is_directory'
    assert run('--pe', flag, '-', data=b'man\0', code=3)['error']['code'] == 'invalid_input'
    assert source.read_bytes() == entries and all((root/n).read_bytes() == content for n in names)
