"""在临时练习目录执行 30 条已审定的帮助首例，逐项记录语义、环境阻塞和失败。"""
import argparse
from contextlib import contextmanager
import hashlib
import json
import os
from pathlib import Path
import re
import shlex
import shutil
import socket
import subprocess
import tempfile
import time
import zipfile


# 清单只用于比对。实际执行的工具、参数、管道输入均固定，尤其不把文本交给 shell。
CASES = {
    'diffline': ['before.txt', 'before.txt'],
    'dnsx': ['localhost'],
    'driftx': ['snapshot', '--scope', 'path', 'env.json'],
    'emptyx': ['--kind', 'file', '.'],
    'encx': ['README.txt'],
    'envx': ['PATH'],
    'exitx': ['127'],
    'gitrecent': [],
    'gitwhy': ['README.md'],
    'hashx': ['verify', '--root', '.', 'SHA256SUMS'],
    'headx': ['demo.zip'],
    'jsoncheck': ['config.json'],
    'kvx': ['inspect', 'app.env'],
    'linex': ['notes.txt'],
    'logx': ['--contains', 'refused', '-'],
    'newerx': ['source.txt', 'build.txt'],
    'ownx': ['8080'],
    'pathx': ['normalize', './src/../src/main.cpp'],
    'pidofx': ['pidofx'],
    'portcheck': ['127.0.0.1:8080'],
    'proctree': ['--name', 'proctree'],
    'recentx': ['--top', '5', '.'],
    'retryx': ['--', 'hostname'],
    'runx': ['--', 'runx', '--version'],
    'sizex': ['.'],
    'timex': ['--', 'git', '--version'],
    'urlx': ['https://user@example.com:8443/api?a=1#result'],
    'waitx': ['--once', 'file', '.'],
    'watchfile': ['watchfile-demo', '--once', '--timeout', '8s'],
    'whichx': ['git'],
}
FILES = {
    'diffline': {'before.txt': 'before\n'},
    'emptyx': {'empty.txt': '', 'other.txt': 'x'},
    'encx': {'README.txt': '练习文字\n'},
    'hashx': {'before.txt': 'abc', 'SHA256SUMS': hashlib.sha256(b'abc').hexdigest() + '  before.txt\n'},
    'jsoncheck': {'config.json': '{"x":1}'},
    'kvx': {'app.env': 'PORT=8080\n'},
    'linex': {'notes.txt': 'line1\nline2\n'},
    'newerx': {'source.txt': 'new\n', 'build.txt': 'old\n'},
    'sizex': {'a.txt': '123', 'b.txt': '4567'},
}
GIT_CASES = {'gitrecent', 'gitwhy', 'timex', 'whichx'}
OBSERVERS = {'ownx', 'pidofx', 'proctree', 'watchfile'}


class Blocked(Exception):
    """当前环境缺少首例所需的前置条件。"""


def ensure(condition, message):
    if not condition:
        raise ValueError(message)


def distinct(pairs):
    result = {}
    for name, value in pairs:
        ensure(name not in result, '清单重复声明工具')
        result[name] = value
    return result


def validate(plan):
    ensure(isinstance(plan, dict) and plan.keys() == CASES.keys(), '清单必须恰好覆盖已审定的 30 个工具')
    for tool, args in CASES.items():
        prefix = ['echo', 'connection refused', '|'] if tool == 'logx' else []
        ensure(isinstance(plan[tool], str) and shlex.split(plan[tool]) == [*prefix, tool, *args],
               f'{tool} 首例已变化，需要先核对调用参数和语义')


def environment(folder, work, tool):
    env = {k: os.environ[k] for k in ('SystemRoot', 'WINDIR', 'PATHEXT', 'COMSPEC') if k in os.environ}
    paths = [str(folder)]
    if tool in GIT_CASES or tool == 'retryx':
        program = 'hostname' if tool == 'retryx' else 'git'
        command = shutil.which(program)
        if not command:
            raise Blocked(f'未找到本机 {program}')
        paths.append(str(Path(command).absolute().parent))
    env.update(HOME=str(work), USERPROFILE=str(work), TEMP=str(work), TMP=str(work), TMPDIR=str(work),
               PATH=os.pathsep.join(paths), NO_COLOR='1', LANG='C.UTF-8', GIT_CONFIG_NOSYSTEM='1',
               GIT_CONFIG_GLOBAL=os.devnull, GIT_TERMINAL_PROMPT='0')
    return env


def prepare(tool, work, env):
    for name, data in FILES.get(tool, {}).items():
        (work / name).write_bytes(data.encode())
    if tool in ('gitrecent', 'gitwhy'):
        (work / 'README.md').write_bytes(b'daily\n')
        git = shutil.which('git', path=env['PATH'])
        for args in (['init', '-q', '-b', 'daily'], ['add', 'README.md'],
                     ['-c', 'user.name=Demo', '-c', 'user.email=demo@example.invalid', 'commit', '-qm', 'daily-fixture']):
            step = subprocess.run([git, *args], cwd=work, env=env, input=b'', capture_output=True, timeout=10)
            if step.returncode:
                raise Blocked(f'临时 Git 仓库准备失败，{args[-1]} 退出码 {step.returncode}')
    elif tool == 'headx':
        with zipfile.ZipFile(work / 'demo.zip', 'w') as archive:
            archive.writestr('demo.txt', 'demo')
    elif tool == 'newerx':
        os.utime(work / 'build.txt', (1700000000, 1700000000))
        os.utime(work / 'source.txt', (1700000060, 1700000060))
    elif tool == 'recentx':
        for index in range(6):
            path = work / f'{index}.txt'
            path.write_bytes(b'x')
            timestamp = 1700000000 + 60 * index
            os.utime(path, (timestamp, timestamp))
    elif tool == 'watchfile':
        (work / 'watchfile-demo').mkdir()


@contextmanager
def listening(tool):
    if tool not in ('ownx', 'portcheck'):
        yield
        return
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as listener:
        try:
            if os.name == 'nt':
                listener.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
            listener.bind(('127.0.0.1', 8080))
            listener.listen()
        except OSError as error:
            raise Blocked(f'无法独占监听 127.0.0.1:8080，系统错误 {error.errno}') from error
        yield


def invoke(exe, tool, work, env):
    data = b'connection refused\n' if tool == 'logx' else b''
    with subprocess.Popen([str(exe), *CASES[tool]], cwd=work, env=env, stdin=subprocess.PIPE,
                          stdout=subprocess.PIPE, stderr=subprocess.PIPE) as proc:
        try:
            if tool == 'watchfile':
                # 模拟另一终端新建文件。给慢启动留出几次机会，间隔大于默认防抖窗口。
                for index in range(5):
                    time.sleep(0.65)
                    if proc.poll() is not None:
                        break
                    (work / 'watchfile-demo' / f'event-{index}.txt').write_bytes(b'new\n')
            out, err = proc.communicate(data, timeout=12)
        finally:
            if proc.poll() is None:
                proc.kill()
                proc.communicate(timeout=3)
        return proc.pid, proc.returncode, out, err


def check(tool, work, env, pid, out, err):
    """断言受控输入对应的结果。失败消息不包含 PATH、主机名或其他进程信息。"""
    if tool not in ('waitx', 'retryx', 'ownx', 'pidofx', 'proctree'):
        ensure(not err, '成功时标准错误应为空')
    text = out.strip()
    words = ' '.join(text.split())
    if tool == 'diffline':
        ensure(all(v in words for v in ('identical true', 'added 0', 'deleted 0', 'changed 0')), '相同文件应无差异')
    elif tool == 'dnsx':
        ensure(re.search(r'(?m)^\s*(127\.0\.0\.1|::1)\s*$', out), 'localhost 应解析到回环地址')
    elif tool == 'driftx':
        snapshot = json.loads((work / 'env.json').read_text(encoding='utf-8'))
        ensure('written true' in words and snapshot['path'] == env['PATH'].split(os.pathsep)
               and not snapshot['tools'] and not snapshot['env'], '快照应仅包含指定的 PATH 数据')
    elif tool == 'emptyx':
        ensure(words == 'file empty.txt', '只应列出空文件')
    elif tool == 'encx':
        ensure('Encoding: UTF-8' in words and 'Newline: LF' in words and 'Binary: false' in words,
               '应为 UTF-8 和 LF 的文本')
    elif tool == 'envx':
        displayed = env['PATH'].replace('\\', '\\\\')
        ensure('name PATH exists true' in words and text.endswith(displayed), '应显示本次练习的 PATH，反斜杠按人读规则转义')
    elif tool == 'exitx':
        ensure('127' in words and 'command_not_found' in words, '应解释 127 对应的命令未找到')
    elif tool in ('gitrecent', 'gitwhy'):
        expected = 'commits 1' if tool == 'gitrecent' else 'path README.md'
        ensure(expected in words and 'daily-fixture' in words and 'Demo' in words, '未找到练习仓库的唯一提交')
    elif tool == 'hashx':
        ensure(text == 'before.txt: OK', '示例清单中的文件未通过核对')
    elif tool == 'headx':
        ensure('Kind: zip' in words and '50 4b 03 04' in words, '未识别 ZIP 文件头')
    elif tool == 'jsoncheck':
        ensure(words.startswith('valid ') and 'root_kind object properties 1' in words, '应为一个属性的合法 JSON 对象')
    elif tool == 'kvx':
        ensure('count 1 duplicates 0' in words and 'PORT' in words and '8080' not in words, '应只列出 PORT 键')
    elif tool == 'linex':
        ensure('lines 2 empty 0 nonempty 2' in words and 'longest 5' in words, '应统计两条非空行')
    elif tool == 'logx':
        ensure(len(text.splitlines()) == 1 and text.endswith('connection refused'), '应输出唯一匹配的管道记录')
    elif tool == 'newerx':
        ensure(words.startswith('newer first first source.txt second build.txt'), '源文件应晚于构建产物')
    elif tool == 'ownx':
        ensure(re.search(rf'(?m)^{os.getpid()}\s', out), '端口归属应包含练习监听进程')
    elif tool == 'pathx':
        ensure(text.replace('\\', '/') == 'src/main.cpp', '路径应消除中间的父目录')
    elif tool == 'pidofx':
        ensure(str(pid) in text.split(), '应能查到本次 pidofx 自身')
    elif tool == 'portcheck':
        ensure(words.startswith('127.0.0.1:8080 open '), '应连通本次监听的回环端口')
    elif tool == 'proctree':
        ensure(re.search(rf'proctree(?:\.exe)? \[{pid}\]', text), '进程树应包含本次 proctree 自身')
    elif tool == 'recentx':
        names = [line.split('\t')[-1] for line in text.splitlines()]
        ensure(names == [f'{i}.txt' for i in range(5, 0, -1)], '应按时间倒序返回最近五个文件')
    elif tool == 'retryx':
        ensure(text == socket.gethostname() and 'attempt 1/3 succeeded' in err, 'hostname 首次调用应成功')
    elif tool == 'runx':
        ensure(re.fullmatch(r'exit 0 duration \S+ ms stdout [1-9]\d* stderr 0', words), '子命令应成功输出版本')
    elif tool == 'sizex':
        ensure(words == '7 B .', '应统计两个文件的七个字节')
    elif tool == 'timex':
        ensure('git version ' in words and 'Duration:' in words and 'Exit code: 0' in words, '应输出 Git 版本和计时')
    elif tool == 'urlx':
        ensure(all(v in words for v in ('scheme: https', 'host: example.com', 'port: 8443', 'path: /api',
                                        'a = 1', 'fragment: result')), 'URL 组成部分不符')
    elif tool == 'waitx':
        ensure(words.startswith('file . ready '), '当前练习目录应已存在')
    elif tool == 'watchfile':
        ensure(re.search(r'event-[0-4]\.txt', text) and re.search('created|modified|mixed', text),
               '未收到练习目录中新建文件的事件')
    elif tool == 'whichx':
        expected = shutil.which('git', path=env['PATH'])
        ensure(expected and Path(text).samefile(expected), '应定位到本次练习使用的 Git')
    else:
        raise ValueError('尚未为该工具定义结果断言')


def report(tool, example, folder):
    result = dict(example=example, status='failed')
    try:
        exe = folder / (tool + ('.exe' if os.name == 'nt' else ''))
        ensure(exe.is_file() and not exe.is_symlink() and exe.resolve().parent == folder,
               '程序不存在或指向指定目录之外')
        result['sha256'] = hashlib.sha256(exe.read_bytes()).hexdigest()
        with tempfile.TemporaryDirectory(prefix='xutils-首例 ') as temp:
            work = Path(temp)
            env = environment(folder, work, tool)
            prepare(tool, work, env)
            with listening(tool):
                pid, code, out, err = invoke(exe, tool, work, env)
            # 原始输出可能含主机名、环境变量或其他可见进程，报告仅留摘要。
            result.update(exitCode=code, stdoutBytes=len(out), stderrBytes=len(err),
                          stdoutSha256=hashlib.sha256(out).hexdigest(), stderrSha256=hashlib.sha256(err).hexdigest())
            if tool in OBSERVERS and code == 5:
                raise Blocked('系统拒绝观察，退出码 5')
            ensure(code == 0, f'预期成功，实际退出码 {code}')
            check(tool, work, env, pid, out.decode('utf-8'), err.decode('utf-8'))
        result['status'] = 'passed'
    except Blocked as error:
        result.update(status='blocked', reason=str(error))
    except subprocess.TimeoutExpired:
        result.update(reason='首例或练习准备命令超时')
    except UnicodeError:
        result.update(reason='输出不是有效的 UTF-8')
    except OSError as error:
        result.update(reason=f'文件、程序或系统调用失败，系统错误 {error.errno}')
    except (KeyError, TypeError, json.JSONDecodeError):
        result.update(reason='快照字段缺失或内容无效')
    except ValueError as error:
        result.update(reason=str(error))
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bin', type=Path, required=True, help='包含 30 个可信程序的目录')
    parser.add_argument('--output', type=Path, required=True, help='新建的 UTF-8 JSON 验收报告')
    args = parser.parse_args()
    try:
        plan = json.loads(Path(__file__).with_name('daily-help.json').read_text(encoding='utf-8-sig'),
                          object_pairs_hook=distinct)
        validate(plan)
        folder = args.bin.resolve(strict=True)
        ensure(folder.is_dir(), '程序路径必须是目录')
        with args.output.open('x', encoding='utf-8') as stream:
            reports = {tool: report(tool, example, folder) for tool, example in plan.items()}
            counts = {state: sum(row['status'] == state for row in reports.values())
                      for state in ('passed', 'blocked', 'failed')}
            json.dump(dict(**counts, tools=reports), stream, ensure_ascii=False, indent=2)
            stream.write('\n')
    except (OSError, ValueError) as error:
        parser.error(str(error))
    for tool, row in reports.items():
        if row['status'] != 'passed':
            print(tool, '阻塞' if row['status'] == 'blocked' else '失败', row['reason'])
    print('通过 {passed} 项，阻塞 {blocked} 项，失败 {failed} 项'.format(**counts))
    return int(counts['passed'] != len(CASES))


if __name__ == '__main__':
    raise SystemExit(main())
