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
    return doc['error']['message']


def check_limits():
    # 第一个四字节码点的首字节在 64 KiB 块末，文件和管道的分块可以不同。
    long_name = 'x' * 169
    pad = 'y' * 84
    for name in [long_name, pad]:
        (root/name).write_bytes(b'text\n')
    prefix = ((long_name + '\0') * 385 + pad + '\0').encode()
    assert len(prefix) == 65535
    paths = [long_name] * 385 + [pad, '😀', '-']
    payload = prefix + '😀\0-\0'.encode()
    batch = root/'跨块.bin'
    batch.write_bytes(payload)
    doc = run(flag, batch.name)
    assert doc == run(flag, '-', data=payload)
    assert [f['path'] for f in doc['result']['files']] == paths
    for tail, error in [(b'\xf0\x90\0', 'invalid_encoding'), (b'\xc0', 'invalid_encoding'),
                        (b'cut', 'invalid_path'), (b'\0', 'invalid_path')]:
        batch.write_bytes(prefix + tail)
        invalid(flag, batch.name, error=error)
        invalid(flag, '-', data=prefix + tail, error=error)
    invalid(flag, '-', data=b'\0\xff\0', error='invalid_encoding')

    # 超一字节时写端仍开着，程序须立即拒绝，不得等到下个 NUL 或 EOF。
    over = b'x' * (96 * 1024 + 1)
    with subprocess.Popen([exe, '--json', flag, '-'], cwd=root, stdin=subprocess.PIPE,
                          stdout=subprocess.PIPE, stderr=subprocess.PIPE) as process:
        try:
            process.stdin.write(over)
            process.stdin.flush()
            assert process.wait(timeout=5) == 3
            body = json.loads(process.stdout.read())
            assert body['result'] is None and body['error']['code'] == 'invalid_path'
            assert '96 KiB' in body['error']['message'] and not process.stderr.read()
        finally:
            if process.poll() is None:
                process.kill()
    many = b'-\0' * 100001
    large = (b'x' * 1023 + b'\0') * 16383 + b'x' * 1024 + b'\0'
    assert len(large) == 16 * 1024 * 1024 + 1
    for data, limit in [(over + b'\0', '96 KiB'), (many, '100000'), (large, '16 MiB')]:
        batch.write_bytes(data)
        assert limit in invalid(flag, batch.name)
        assert limit in invalid(flag, '-', data=data)
        human = run('-q', flag, batch.name, code=3, human=True)
        assert not human.stdout and limit.encode() in human.stderr
        assert batch.read_bytes() == data
    if os.name == 'nt':
        invalid(flag, 'NUL')
        # 首块均合法，锁住下一字节使同一句柄的第二次 ReadFile 失败。
        import msvcrt
        batch.write_bytes(b'-\0' * 32769)
        with batch.open('r+b') as handle:
            handle.seek(65536)
            msvcrt.locking(handle.fileno(), msvcrt.LK_NBLCK, 1)
            try:
                invalid(flag, batch.name, code=1, error='io_error')
            finally:
                msvcrt.locking(handle.fileno(), msvcrt.LK_UNLCK, 1)
    else:
        # 管道首项合法，第二次非阻塞读取返回 EAGAIN，不得当作正常 EOF。
        fd, writer = os.pipe()
        try:
            os.set_blocking(fd, False)
            os.write(writer, b'-\0')
            p = subprocess.run([exe, '--json', flag, '-'], cwd=root, stdin=fd, capture_output=True, timeout=5)
        finally:
            os.close(fd)
            os.close(writer)
        assert p.returncode == 1 and not p.stderr
        body = json.loads(p.stdout)
        assert body['result'] is None and body['error']['code'] == 'io_error'
    with (root/'write-only.bin').open('wb') as output:
        p = subprocess.run([exe, '--json', flag, '-'], cwd=root, stdin=output, capture_output=True, timeout=5)
    assert p.returncode == 1 and not p.stderr
    body = json.loads(p.stdout)
    assert body['result'] is None and body['error']['code'] == 'io_error'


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
    (root/'empty.bin').write_bytes(b'')
    assert run(flag, 'empty.bin')['result']['files'] == []
    check_limits()
    assert run(flag, '-', human=True).stdout == b''
    human = run(flag, '不存在', code=4, human=True)
    assert not human.stdout and human.stderr
    assert run(flag, '-', data=b'man\0', human=True).stdout
    partial = run(flag, '-', code=4, data=b'missing\0man\0')
    assert partial['error']['code'] == 'partial_failure'
    assert [r['ok'] for r in partial['result']['files']] == [False, True]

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
    assert run('inspect', flag, source.name) == doc
    assert run('find', flag, source.name)['result']['match_count'] == 0
    assert run('find', flag, '-', '--not', 'utf-16le', data=b'-\0', code=1)['result']['match_count'] == 1
    assert run('inspect', flag, '-', '--expect-newline', 'lf', data=b'-\0', code=1)['error']['code'] == 'expect_mismatch'
    sub = root/'dir'
    sub.mkdir()
    (sub/'keep').write_bytes(content)
    (sub/'skip.bin').write_bytes(content)
    kept = run(flag, '-', '--exclude', '*.bin', data=b'dir\0')['result']['files']
    assert len(kept) == 1 and kept[0]['path'].endswith('keep')
    for command, target in [('convert', 'utf-16le'), ('newline', 'lf')]:
        # 即使前面已有可改写的位置路径，末尾出现清单选项也须在写入前拒绝。
        earlier = root/'earlier'
        earlier.write_bytes(content)
        saved = root/'earlier.bak'
        saved.write_bytes(b'keep')
        bad = b'earlier\0' + b'-\0' * 32768 + b'\xfe\0'
        (root/'bad.bin').write_bytes(bad)
        before = {p: (p.stat().st_mtime_ns, p.read_bytes()) for p in (earlier, saved)}
        entries_before = set(root.rglob('*'))
        for options in [[], ['--dry-run'], ['--backup'], ['--dry-run', '--backup']]:
            invalid(command, flag, source.name, '--to', target, *options, code=2, error='usage_error')
            for name in ['bad.bin', '-']:
                invalid(command, 'earlier', '--to', target, *options, flag, name, data=bad,
                        code=2, error='usage_error')
                assert set(root.rglob('*')) == entries_before
                assert all((p.stat().st_mtime_ns, p.read_bytes()) == prior for p, prior in before.items())
        saved.unlink()
    assert source.read_bytes() == entries and all((root/n).read_bytes() == content for n in names)
    assert not list(root.glob('*.bak'))
