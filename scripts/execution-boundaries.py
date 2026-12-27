"""六工具执行边界的显式原生产物消费专项；只操作自建夹具与进程。"""
import argparse
import contextlib
import ctypes
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import signal
import subprocess
import sys
import time

ROOT = Path(__file__).resolve().parents[1]
_version_spec = importlib.util.spec_from_file_location('version_index', ROOT / 'scripts/version-index.py')
versions = importlib.util.module_from_spec(_version_spec)
_version_spec.loader.exec_module(versions)
TOOLS = ('timex', 'retryx', 'runx', 'exitx', 'waitx', 'watchfile')
INPUTS = ('global.json', 'xutils-dotnet', 'xutils-go', 'xutils-cpp')
DRIVER_INPUTS = ('scripts/execution-boundaries.py', 'scripts/regression.py',
                 'scripts/regression-checks.json', 'scripts/version-index.py')
OUTPUT_LIMIT = 8 * 1024 * 1024
SIGNAL_CONSOLE = False
PAYLOAD = ('合成中文😀\x00\r\n'.encode() + bytes(range(256))) * 257
OUT = b'T11-OUT:' + PAYLOAD
ERR = b'T11-ERR:' + PAYLOAD[::-1]
TOKENS = ['', ' ', '中文😀 空格', 'a"b', 'a\\"b c', 'C:\\space path\\', '\\', '@literal', '--json', '--help', ';|&', '$(touch t11-never)']


def require(value, message):
    if not value:
        raise ValueError(message)


def timex_streams_match(data):
    """允许两路按任意粒度交错，但各路的字节和顺序必须完整。"""
    if len(data) != len(OUT) + len(ERR):
        return False
    # 两路可能出现相同字节。保留所有可行的 stdout 前缀长度，避免贪心误判。
    prefixes = {0}
    for offset, byte in enumerate(data):
        following = set()
        for i in prefixes:
            j = offset - i
            if i < len(OUT) and OUT[i] == byte:
                following.add(i + 1)
            if j < len(ERR) and ERR[j] == byte:
                following.add(i)
        if not following:
            return False
        prefixes = following
    return len(OUT) in prefixes


def digest(path):
    with Path(path).open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def save(path, data):
    path = Path(path)
    temporary = path.with_name(path.name + f'.tmp-{os.getpid()}')
    temporary.write_text(json.dumps(data, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    os.replace(temporary, path)


def read(path):
    return json.loads(Path(path).read_text(encoding='utf-8-sig'))


def git(*args):
    return subprocess.check_output(['git', *args], cwd=ROOT, text=True).strip()


def source_trees(sha):
    return {name: git('rev-parse', f'{sha}:{name}') for name in INPUTS}


def environment():
    # 只继承运行所需的白名单，不记录宿主环境或任何真实秘密。
    allowed = {'PATH', 'SYSTEMROOT', 'WINDIR', 'COMSPEC', 'PATHEXT', 'TEMP', 'TMP', 'TMPDIR', 'HOME'}
    result = {key: value for key, value in os.environ.items() if key.upper() in allowed}
    result.update(NO_COLOR='1', PYTHONUTF8='1')
    return result


def tool_inputs(name):
    return ('global.json', 'xutils-dotnet') if name in ('timex', 'runx') else ('xutils-cpp',) if name == 'watchfile' else ('xutils-go',)


def source_version(name):
    return versions.source_version(name, ROOT)


def provenance(data, target_sha='HEAD', external=True):
    platform = 'win-x64' if os.name == 'nt' else 'linux-x64'
    require(data['schema'] in (1, 2) and data['platform'] == platform, '来源清单格式或原生平台错误')
    require(set(data['tools']) == set(TOOLS), '来源清单必须恰好包括六工具')
    target = source_trees(target_sha)
    require(data['source_trees'] == source_trees(data['source_sha']) == target, '产品组合快照与验收源码不等价')
    if external:
        require(not git('status', '--porcelain', '--', *INPUTS), '产品输入含未提交修改')
    for name, item in data['tools'].items():
        expected = 'native-aot' if name in ('timex', 'runx') else 'release'
        require(item['configuration'] == expected, f'{name}不是规定的Release/AOT产物')
        if data['schema'] == 2:
            inputs = tool_inputs(name)
            actual = source_trees(item['source_sha'])
            require(set(item['source_trees']) == set(inputs) and item['source_trees'] == {key: actual[key] for key in inputs} == {key: target[key] for key in inputs}, f'{name}实际构建输入与组合快照不等价')
        require(Path(item['path']).is_absolute(), f'{name}产物不是显式绝对路径')
        if external:
            require(digest(item['path']) == item['sha256'], f'{name}产物hash不符')
    require(data['build_evidence'], '构建来源原件为空')
    if external:
        for item in data['build_evidence']:
            require(Path(item['path']).is_absolute() and digest(item['path']) == item['sha256'], '构建来源日志hash不符')
    return data


def manifest(path):
    return provenance(read(path))


class Owned:
    """保留本次确证的进程身份；清理不凭进程名或旧PID猜测。"""
    def __init__(self, pid, expected=None):
        self.pid = pid
        self.expected = expected
        self.created = None
        self.handle = None
        self.start = None
        if os.name == 'nt':
            from ctypes import wintypes as w
            self.api = ctypes.WinDLL('kernel32', use_last_error=True)
            self.api.OpenProcess.argtypes = [w.DWORD, w.BOOL, w.DWORD]
            self.api.OpenProcess.restype = w.HANDLE
            self.api.WaitForSingleObject.argtypes = [w.HANDLE, w.DWORD]
            self.api.TerminateProcess.argtypes = [w.HANDLE, w.UINT]
            self.api.CloseHandle.argtypes = [w.HANDLE]
            self.handle = self.api.OpenProcess(0x101001, False, pid)
            self.api.GetProcessTimes.argtypes = [w.HANDLE, ctypes.POINTER(w.FILETIME), ctypes.POINTER(w.FILETIME), ctypes.POINTER(w.FILETIME), ctypes.POINTER(w.FILETIME)]
            if self.handle:
                created, exited, kernel, user = (w.FILETIME() for _ in range(4))
                require(self.api.GetProcessTimes(self.handle, ctypes.byref(created), ctypes.byref(exited), ctypes.byref(kernel), ctypes.byref(user)), '读取本次进程创建身份失败')
                self.created = str((created.dwHighDateTime << 32) | created.dwLowDateTime)
        else:
            self.start = self.stat()[1]
            self.created = self.start

    def stat(self):
        try:
            fields = Path(f'/proc/{self.pid}/stat').read_text().rsplit(')', 1)[1].split()
            return fields[0], fields[19]
        except OSError:
            return None, None

    def alive(self):
        if self.expected is not None and self.created != self.expected:
            return False
        if os.name == 'nt':
            return bool(self.handle and self.api.WaitForSingleObject(self.handle, 0) == 258)
        state, start = self.stat()
        return self.start is not None and start == self.start and state not in (None, 'Z')

    def close(self):
        if self.alive():
            if os.name == 'nt':
                if not self.api.TerminateProcess(self.handle, 125):
                    # 外层Job可能已经发起终止，等待真实句柄落定再判断，不能把存活误报为通过。
                    self.api.WaitForSingleObject(self.handle, 3000)
                    require(not self.alive(), '本任务进程收容失败')
            else:
                # starttime相等后才给本次记录的进程发信号。
                os.kill(self.pid, signal.SIGKILL)
        deadline = time.monotonic() + 3
        while self.alive() and time.monotonic() < deadline:
            time.sleep(.01)
        require(not self.alive(), f'自建进程未收容：{self.pid}')
        if self.handle:
            self.api.CloseHandle(self.handle)
            self.handle = None


def identity():
    process = Owned(os.getpid())
    result = dict(pid=os.getpid(), created=process.created)
    if process.handle:
        process.api.CloseHandle(process.handle)
        process.handle = None
    return result


def from_record(record):
    require(isinstance(record, dict) and isinstance(record.get('pid'), int) and isinstance(record.get('created'), str), '自建进程记录缺少创建身份，拒绝按PID清理')
    return Owned(record['pid'], record['created'])


def quiet_signals():
    signal.signal(signal.SIGINT, signal.SIG_IGN)
    if hasattr(signal, 'SIGTERM'):
        signal.signal(signal.SIGTERM, signal.SIG_IGN)
    if hasattr(signal, 'SIGBREAK'):
        signal.signal(signal.SIGBREAK, signal.SIG_IGN)


def helper(mode, root, rest):
    root = Path(root)
    if mode == 'leaf':
        quiet_signals()
        save(root / 'leaf.json', identity())
        time.sleep(40)
        return 0
    if mode in ('tree', 'background', 'flood-tree', 'tree-before-parent-record'):
        quiet_signals()
        with open(os.devnull, 'wb') as null:
            leaf = subprocess.Popen([sys.executable, __file__, '_helper', 'leaf', str(root)], stdin=subprocess.DEVNULL, stdout=null, stderr=null, creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0, start_new_session=os.name != 'nt' and mode == 'tree-before-parent-record')
        deadline = time.monotonic() + 5
        while not (root / 'leaf.json').exists() and time.monotonic() < deadline:
            time.sleep(.01)
        require((root / 'leaf.json').exists(), '后代未就绪')
        if mode == 'tree-before-parent-record':
            time.sleep(40)
        save(root / 'pids.json', [identity(), read(root / 'leaf.json')])
        if mode == 'flood-tree':
            os.write(1, b'x' * (OUTPUT_LIMIT + 1024 * 1024))
        if mode in ('tree', 'flood-tree'):
            time.sleep(40)
        return 0
    if mode == 'then-hold':
        quiet_signals()
        save(root / 'pids.json', [identity()])
        deadline = time.monotonic() + 10
        while not (root / 'release').exists() and time.monotonic() < deadline:
            time.sleep(.01)
        require((root / 'release').exists(), 'then未收到有界释放夹具')
        (root / 'completed').write_text('完成', encoding='utf-8')
        return 0
    if mode == 'sentinel':
        quiet_signals()
        save(root / 'sentinel.json', identity())
        time.sleep(40)
        return 0
    if mode == 'retry-stdin':
        data = sys.stdin.buffer.read()
        index = os.environ['RETRYX_ATTEMPT']
        (root / ('stdin-' + index)).write_bytes(data)
        return 7 if index == '1' else 0
    if mode in ('io', 'watch-io', 'watch-event'):
        code = int(rest[0])
        if mode == 'watch-event' and not (root / 'ready').exists():
            code = 0
        save(root / 'argv.json', rest[1:])
        (root / 'stdin').write_bytes(sys.stdin.buffer.read() if mode == 'io' else b'')
        if mode == 'io':
            os.write(1, OUT)
            os.write(2, ERR)
        (root / 'ready').write_text('就绪', encoding='utf-8')
        return code
    raise ValueError('未知自建夹具模式')


def wait_file(path, process=None, seconds=6):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        if path.exists():
            try:
                return read(path) if path.suffix == '.json' else path.read_bytes()
            except (ValueError, OSError):
                pass
        require(process is None or process.poll() is None, '产品在自建夹具就绪前退出')
        time.sleep(.01)
    raise TimeoutError('自建夹具就绪超过硬界限')


def console():
    """仅信号用例创建无窗口会话；绝不调用可见AllocConsole或事后隐藏。"""
    global SIGNAL_CONSOLE
    if os.name != 'nt':
        return
    from ctypes import wintypes as w
    class Options(ctypes.Structure):
        _fields_ = [('mode', w.DWORD), ('useShowWindow', w.BOOL), ('showWindow', w.WORD)]
    api = ctypes.WinDLL('kernel32', use_last_error=True)
    allocate = getattr(api, 'AllocConsoleWithOptions', None)
    require(allocate is not None, '信号专项需要支持无窗口AllocConsoleWithOptions的Windows；不回退可见控制台')
    allocate.argtypes = [ctypes.POINTER(Options), ctypes.POINTER(w.DWORD)]
    allocate.restype = ctypes.c_long
    api.GetConsoleWindow.restype = w.HWND
    api.GetConsoleProcessList.argtypes = [ctypes.POINTER(w.DWORD), w.DWORD]
    user = ctypes.WinDLL('user32', use_last_error=True)
    user.IsWindowVisible.argtypes = [w.HWND]
    user.IsWindowVisible.restype = w.BOOL
    api.FreeConsole()
    options, result = Options(2, True, 0), w.DWORD()
    require(allocate(ctypes.byref(options), ctypes.byref(result)) == 0 and result.value == 1, '创建无窗口私有信号会话失败')
    require(not user.IsWindowVisible(api.GetConsoleWindow()), '无窗口控制台出现可见窗口，拒绝继续')
    pids = (w.DWORD * 8)()
    count = api.GetConsoleProcessList(pids, 8)
    require(count >= 1 and os.getpid() in pids[:min(count, 8)], '无窗口控制台会话归属无法核实')
    SIGNAL_CONSOLE = True
    return dict(api='AllocConsoleWithOptions', mode='ALLOC_CONSOLE_MODE_NO_WINDOW', visible=False, worker_pid=os.getpid())


def interrupt(process, name):
    if os.name == 'nt':
        api = ctypes.WinDLL('kernel32', use_last_error=True)
        require(api.GenerateConsoleCtrlEvent(1, process.pid), '私有组Ctrl+Break发送失败')
    else:
        os.kill(process.pid, signal.SIGTERM if name == 'term' else signal.SIGINT)


def argv_for(tool, exe, command, root, options=None):
    options = options or []
    if tool == 'exitx':
        return [exe, '--json', *options, 'run', '--', *command]
    if tool == 'waitx':
        return [exe, '--json', *options, '--once', 'file', str(root), '--', *command]
    if tool == 'retryx':
        return [exe, '--json', '-n', '1', *options, '--', *command]
    if tool == 'watchfile':
        watch = root / 'watch'
        watch.mkdir(exist_ok=True)
        return [exe, str(watch), '--json', '--poll', '50ms', '--once', '--timeout', '2s', '--debounce', '0', '--initial', *options, '--then', '--', *command]
    return [exe, '--json', *options, '--', *command]


def product(root, argv, data=b'', label=None):
    stdin = root / ((label or 'product') + '.stdin')
    stdout = root / ((label + '.stdout') if label else 'stdout.bin')
    stderr = root / ((label + '.stderr') if label else 'stderr.bin')
    stdin.write_bytes(data)
    commands = read(root / 'commands.json') if (root / 'commands.json').exists() else []
    commands.append(dict(argv=argv, cwd=str(root), stdin=stdin.name, stdout=stdout.name, stderr=stderr.name))
    save(root / 'commands.json', commands)
    streams = [stdin.open('rb'), stdout.open('wb'), stderr.open('wb')]
    try:
        child = subprocess.Popen(argv, stdin=streams[0], stdout=streams[1], stderr=streams[2], cwd=root,
                                 env=environment(), creationflags=(subprocess.CREATE_NEW_PROCESS_GROUP if SIGNAL_CONSOLE else subprocess.CREATE_NO_WINDOW) if os.name == 'nt' else 0)
        captured = Owned(child.pid)
        commands[-1]['process'] = dict(pid=child.pid, created=captured.created)
        if captured.handle:
            captured.api.CloseHandle(captured.handle)
            captured.handle = None
        save(root / 'commands.json', commands)
        child._t11_root, child._t11_index = root, len(commands) - 1
        return child, streams
    except Exception:
        for stream in streams:
            stream.close()
        raise


def finish(child, streams, seconds=7):
    try:
        code = child.wait(timeout=seconds)
        commands = read(child._t11_root / 'commands.json')
        commands[child._t11_index]['exit_code'] = code
        save(child._t11_root / 'commands.json', commands)
    finally:
        for stream in streams:
            stream.close()
    return code


def worker(spec):
    root = Path(spec['root'])
    tool, case = spec['tool'], spec['case']
    exe = spec.get('executable')
    console_observation = console() if case.startswith(('cancel-', 'then-cancel-')) or case == 'control-hidden-console' else None
    row = dict(tool=tool, case=case, console=console_observation, passed=False, product_cleanup_observed=None, containment_after_observation=None)
    owned, child, streams = [], None, []
    helper_cmd = lambda mode, *rest: [sys.executable, __file__, '_helper', mode, str(root), *map(str, rest)]
    try:
        if case == 'control-hidden-console':
            require(os.name == 'nt' and console_observation['visible'] is False, '无窗口会话控制失败')
        elif case == 'control-success':
            child, streams = product(root, helper_cmd('io', 0, *TOKENS), PAYLOAD)
            require(finish(child, streams) == 0, '真实成功控制未完成')
            streams = []
            require((root / 'stdin').read_bytes() == PAYLOAD and read(root / 'argv.json') == TOKENS and (root / 'stdout.bin').read_bytes() == OUT and (root / 'stderr.bin').read_bytes() == ERR, '真实成功控制的四流/参数不符')
        elif case.startswith('control-'):
            child, streams = product(root, helper_cmd('flood-tree' if case == 'control-output' else 'tree-before-parent-record' if case == 'control-mid-publish' else 'tree'))
            pids = [wait_file(root / 'leaf.json', child)] if case == 'control-mid-publish' else wait_file(root / 'pids.json', child)
            save(root / 'control-pids.json', pids)
            time.sleep(40)
        elif case == 'identity':
            start = time.perf_counter()
            child, streams = product(root, [exe, '--version'], label='version')
            code = finish(child, streams)
            elapsed = (time.perf_counter() - start) * 1000
            streams = []
            require(code == 0 and (root / 'version.stdout').read_bytes().strip() == f'{tool} {source_version(tool)}'.encode(), '版本身份不符')
            require(not (root / 'version.stderr').read_bytes(), '版本写入stderr')
            row.update(version_elapsed_ms=elapsed, binary_bytes=Path(exe).stat().st_size)
            # 首次启动预算由构建负责人独立记录；这里的计时只作专项诊断。
            child, streams = product(root, [exe, '--help'], label='help')
            require(finish(child, streams) == 0 and len((root / 'help.stdout').read_bytes()) > 30, '帮助不可用')
            streams = []
        elif case in ('io-nonzero', 'exit-126', 'exit-127'):
            target = 7 if case == 'io-nonzero' else int(case.removeprefix('exit-'))
            mode = 'watch-event' if tool == 'watchfile' else 'io'
            argv = argv_for(tool, exe, helper_cmd(mode, target, *TOKENS), root)
            child, streams = product(root, argv, PAYLOAD)
            if tool == 'watchfile':
                wait_file(root / 'ready', child)
                (root / 'watch' / 'probe.txt').write_text('真实变化', encoding='utf-8')
            code = finish(child, streams)
            streams = []
            out, err = (root / 'stdout.bin').read_bytes(), (root / 'stderr.bin').read_bytes()
            expected = {'timex': 0, 'runx': 1, 'retryx': target, 'exitx': 0, 'waitx': target, 'watchfile': 1}[tool]
            require(code == expected, f'自身退出码违约：{code} != {expected}')
            require(read(root / 'argv.json') == TOKENS, 'argv未逐项原样传递')
            if tool != 'watchfile':
                require((root / 'stdin').read_bytes() == PAYLOAD, 'stdin未原样继承')
            if tool == 'timex':
                require(timex_streams_match(err), 'Timex 子进程双流未原样写入 stderr')
                body = json.loads(out)
                require(body['result']['child_output'] == 'stderr', 'Timex 未标明子进程输出去向')
                require(body['ok'] and body['result']['timings'][0]['exit_code'] == target, 'Timex非0结果错误')
            elif tool == 'runx':
                body = json.loads(out)
                require(body['result']['exit_code'] == target and body['result']['stdout_bytes'] == len(OUT) and body['result']['stderr_bytes'] == len(ERR) and not err, 'Runx捕获/非0映射错误')
            elif tool == 'watchfile':
                body = json.loads(out)
                require(body['ok'] is False and body['error']['code'] == 'then_failed' and body['result']['then_exit_code'] == target, 'Watchfile未保留真实then子退出码')
            else:
                body = json.loads(out)
                require(err.count(OUT) == 1 and err.count(ERR) == 1 and len(err) == len(OUT) + len(ERR), '子双流未完整归stderr')
                value = body['result']['final_exit_code'] if tool == 'retryx' else body['result']['code'] if tool == 'exitx' else body['result']['exec']['exit_code']
                require(value == target, '结果中的子码未保留')
            row.update(exit_code=code, child_exit_code=target, argv_exact=True, stdin_exact=tool != 'watchfile')
        elif case == 'retry-stdin':
            argv = [exe, '--json', '-n', '2', '-d', '1ms', '--', *helper_cmd('retry-stdin')]
            child, streams = product(root, argv, PAYLOAD)
            require(finish(child, streams) == 0, '第二attempt未成功')
            streams = []
            require((root / 'stdin-1').read_bytes() == PAYLOAD and (root / 'stdin-2').read_bytes() == b'', '重试意外重放stdin')
            require(json.loads((root / 'stdout.bin').read_bytes())['result']['attempts_used'] == 2, '未实际执行两次attempt')
        elif case in ('invalid-before-spawn', 'invalid-runs-before-spawn'):
            options = ['--runs', '0'] if case == 'invalid-runs-before-spawn' else ['--t11-invalid']
            child, streams = product(root, argv_for(tool, exe, helper_cmd('io', 0, *TOKENS), root, options))
            require(finish(child, streams) == 2 and not (root / 'ready').exists() and not (root / 'argv.json').exists(), '用法错误未在spawn前拒绝')
            streams = []
        elif case == 'missing':
            command = [str(root / 't11-definitely-missing')]
            child, streams = product(root, argv_for(tool, exe, command, root))
            code = finish(child, streams)
            streams = []
            expected = {'timex': 1, 'runx': 4, 'retryx': 127, 'exitx': 4, 'waitx': 127, 'watchfile': 4}[tool]
            require(code == expected, f'缺失命令分类错误：{code} != {expected}')
            require(not (root / 'pids.json').exists(), '缺失命令意外启动')
            row['exit_code'] = code
        elif case in ('cancel-int', 'cancel-term', 'timeout-tree', 'normal-background', 'wait-timeout-scope', 'then-cancel-int', 'then-cancel-term'):
            # 哨兵单独创建，不属于被测wrapper的进程组/私有Job。
            sentinel_root = root / 'sentinel'
            sentinel_root.mkdir()
            with open(os.devnull, 'wb') as null:
                sentinel = subprocess.Popen([sys.executable, __file__, '_helper', 'sentinel', str(sentinel_root)], stdin=subprocess.DEVNULL, stdout=null, stderr=null, env=environment(), creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0, start_new_session=os.name != 'nt')
            wait_file(sentinel_root / 'sentinel.json', sentinel)
            sentinel_id = from_record(read(sentinel_root / 'sentinel.json'))
            owned.append(sentinel_id)
            options = []
            mode = 'background' if case == 'normal-background' else 'then-hold' if case.startswith('then-') or case == 'wait-timeout-scope' else 'tree'
            if case == 'timeout-tree':
                options = ['--timeout', '700ms']
            if case == 'wait-timeout-scope':
                options = ['--timeout', '50ms']
            child, streams = product(root, argv_for(tool, exe, helper_cmd(mode), root, options))
            pids = wait_file(root / 'pids.json', child)
            watched = [from_record(record) for record in pids]
            owned.extend(watched)
            require(mode == 'background' or all(proc.alive() for proc in watched), '发送前所属进程未存活')
            row['owned_before'] = [proc.pid for proc in watched if proc.alive()]
            if case.startswith('then-'):
                interrupt(child, 'term' if case.endswith('term') else 'int')
                time.sleep(.15)
                require(child.poll() is None and all(proc.alive() for proc in watched), 'Watchfile取消越界杀then或提前退出')
                row['then_alive_after_signal'] = True
                (root / 'release').write_text('释放', encoding='utf-8')
                code = finish(child, streams)
                require(code == 0 and (root / 'completed').exists(), 'Watchfile未等then真实完成')
            elif case == 'wait-timeout-scope':
                time.sleep(.15)
                require(child.poll() is None and all(proc.alive() for proc in watched), '等待预算错误地限制后续命令')
                (root / 'release').write_text('释放', encoding='utf-8')
                code = finish(child, streams)
                require(code == 0 and (root / 'completed').exists(), 'Waitx未完成后续命令')
            else:
                if case.startswith('cancel-'):
                    interrupt(child, 'term' if case.endswith('term') else 'int')
                code = finish(child, streams)
                expected = 0 if case == 'normal-background' else 124 if case == 'timeout-tree' else (1 if tool in ('runx', 'timex') else 143 if case.endswith('term') else 130)
                require(code == expected, f'取消/超时/正常完成退出码错误：{code} != {expected}')
                deadline = time.monotonic() + 2
                must_clean = case != 'normal-background' or tool == 'retryx' and os.name == 'nt'
                while must_clean and any(proc.alive() for proc in watched) and time.monotonic() < deadline:
                    time.sleep(.01)
                alive = [proc.pid for proc in watched if proc.alive()]
                row['product_cleanup_observed'] = dict(owned_alive=alive, expected_clean=must_clean, sentinel_alive=sentinel_id.alive())
                require(not alive if must_clean else watched[-1].alive(), '产品清理或正常后台保留违约；尚未执行finally收容')
                if case.startswith('cancel-') and tool == 'runx':
                    body = json.loads((root / 'stdout.bin').read_bytes())
                    require(body['result']['cancelled'] and body['result']['exit_code'] is None, 'Runx取消结果错误')
            streams = []
            require(sentinel_id.alive(), '被测产品误伤组/Job外哨兵')
            row['exit_code'] = code
        else:
            raise ValueError('未登记专项case')
        row['passed'] = True
    except Exception as error:
        row['failure'] = f'{type(error).__name__}: {error}'
    finally:
        # 此快照在任何测试收容前保存，不允许finally制造产品清理通过。
        save(root / 'observed.json', row)
        if child is not None and child.poll() is None:
            child.kill()
            child.wait(timeout=3)
        for stream in streams:
            stream.close()
        # 各份身份原子发布且独立解析；一份错误不能阻止其他已确证身份收容。
        cleanup_errors = contain(root, owned)
        row['containment_after_observation'] = dict(passed=not cleanup_errors, errors=cleanup_errors)
        row['passed'] &= not cleanup_errors
        save(root / 'case.json', row)
    return 0 if row['passed'] else 1


def contain(root, processes=None, observations=None):
    processes = list(processes or [])
    errors = []
    records = []
    for file in (root / 'pids.json', root / 'leaf.json', root / 'sentinel' / 'sentinel.json', root / 'commands.json'):
        if not file.exists():
            continue
        try:
            values = read(file)
            if file.name == 'commands.json':
                records.extend(item['process'] for item in values if 'process' in item)
            else:
                records.extend(values if isinstance(values, list) else [values])
        except Exception as error:
            errors.append(f'{file.name}: {type(error).__name__}: {error}')
    known = {(proc.pid, proc.created) for proc in processes}
    for record in records:
        try:
            key = (record['pid'], record['created'])
            if key not in known:
                processes.append(from_record(record))
                known.add(key)
        except Exception as error:
            errors.append(f'身份拒绝：{error}')
    for proc in reversed(processes):
        try:
            before = proc.alive()
            proc.close()
            if observations is not None:
                observations.append(dict(pid=proc.pid, created=proc.created, active_before_containment=before, active_after_containment=False))
        except Exception as error:
            errors.append(f'{proc.pid}: {error}')
    return errors


def cases():
    items = [(tool, case) for tool in TOOLS for case in ('identity', 'io-nonzero', 'exit-126', 'exit-127', 'missing', 'invalid-before-spawn')]
    items += [('timex', 'invalid-runs-before-spawn'), ('retryx', 'retry-stdin'), ('waitx', 'wait-timeout-scope')]
    for tool in ('timex', 'runx', 'retryx', 'waitx'):
        items += [(tool, 'cancel-int')]
        if tool in ('retryx', 'waitx') and os.name != 'nt':
            items += [(tool, 'cancel-term')]
    items += [(tool, 'timeout-tree') for tool in ('timex', 'runx', 'retryx')]
    items += [(tool, 'normal-background') for tool in ('retryx', 'waitx', 'exitx')]
    items += [('watchfile', 'then-cancel-int')]
    if os.name != 'nt':
        items += [('watchfile', 'then-cancel-term')]
    return items


def executor():
    spec = importlib.util.spec_from_file_location('t11_regression', ROOT / 'scripts/regression.py')
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def execute_case(spec, seconds=15):
    root = Path(spec['root'])
    root.mkdir(parents=True, exist_ok=False)
    request = root / 'request.json'
    save(request, spec)
    def guard():
        require(sum(path.stat().st_size for path in root.rglob('*') if path.is_file()) <= OUTPUT_LIMIT, '专项双流/证据超过8MiB硬上限')
    with (root / 'worker.stdout').open('wb') as out, (root / 'worker.stderr').open('wb') as err:
        try:
            status, code = executor().execute([sys.executable, str(Path(__file__).resolve()), '_worker', str(request)], seconds, out, err, environment(), cwd=root, guard=guard, windows_no_window=True)
        except Exception as error:
            status, code = 'failed', None
            save(root / 'driver-error.json', {'error': str(error)})
    details = read(root / 'case.json') if (root / 'case.json').exists() else None
    if details is None or status != 'passed':
        # 外层硬截止后，隔离子进程组可能不在执行器组内；只按本次私有夹具发布的PID做收容。
        cleanup = []
        errors = contain(root, observations=cleanup)
        save(root / 'emergency-containment.json', dict(records=cleanup, errors=errors))
    return dict(tool=spec['tool'], case=spec['case'], status=status, exit_code=code, passed=status == 'passed' and code == 0 and details is not None and details['passed'], observation=details)


def run(manifest_path, output):
    data = manifest(manifest_path)
    started_sha = git('rev-parse', 'HEAD')
    driver_inputs = {name: digest(ROOT / name) for name in DRIVER_INPUTS}
    require(not git('status', '--porcelain'), '正式专项要求干净已提交工作树')
    output.mkdir(parents=True, exist_ok=False)
    save(output / 'manifest.json', data)
    rows = []
    for tool, case in cases():
        row = execute_case(dict(tool=tool, case=case, root=str(output / (tool + '-' + case)), executable=data['tools'][tool]['path']))
        rows.append(row)
        print(f'{tool}/{case}: ' + ('通过' if row['passed'] else '失败'), flush=True)
    files = {path.relative_to(output).as_posix(): digest(path) for path in output.rglob('*') if path.is_file()}
    stable = started_sha == git('rev-parse', 'HEAD') and not git('status', '--porcelain') and all(digest(ROOT / name) == expected for name, expected in driver_inputs.items()) and all(digest(item['path']) == item['sha256'] for item in data['tools'].values())
    report = dict(schema=1, sha=started_sha, input_files=driver_inputs, source_stable=bool(stable), platform=data['platform'], build_source_sha=data['source_sha'], source_trees=data['source_trees'], cases=rows, files=files, ok=bool(stable) and all(row['passed'] for row in rows))
    save(output / 'report.json', report)
    return 0 if report['ok'] else 1


def verify(output):
    report = read(output / 'report.json')
    require(report['schema'] == 1 and report['ok'] and report['source_stable'], '专项原运行未通过或运行中来源改变')
    require(report['platform'] == ('win-x64' if os.name == 'nt' else 'linux-x64'), '专项报告平台错误')
    require(set(report['input_files']) == set(DRIVER_INPUTS) and all(digest(executor().safe_file(ROOT, name)) == expected for name, expected in report['input_files'].items()), '专项执行器输入已改变')
    require({(item['tool'], item['case']) for item in report['cases']} == set(cases()) and len(report['cases']) == len(cases()), '专项case缺项/重复或平台不符')
    require(all(item['passed'] and item['status'] == 'passed' and item['exit_code'] == 0 for item in report['cases']), '专项存在失败')
    require(isinstance(report['files'], dict) and report['files'], '专项原件清单为空')
    required = {'manifest.json'}
    snapshot = read(executor().safe_file(output, 'manifest.json'))
    require(snapshot['schema'] in (1, 2) and snapshot['platform'] == report['platform'] and snapshot['source_sha'] == report['build_source_sha'] and snapshot['source_trees'] == report['source_trees'] and set(snapshot['tools']) == set(TOOLS), '来源快照与专项汇总不一致')
    provenance(snapshot, report['sha'], external=False)
    for tool, binary in snapshot['tools'].items():
        require(binary['configuration'] == ('native-aot' if tool in ('timex', 'runx') else 'release'), '来源快照构建配置错误')
    for item in report['cases']:
        prefix = item['tool'] + '-' + item['case']
        required.update(prefix + '/' + name for name in ('request.json', 'commands.json', 'worker.stdout', 'worker.stderr', 'observed.json', 'case.json'))
        commands = read(executor().safe_file(output, prefix + '/commands.json'))
        require(isinstance(commands, list) and len(commands) == (2 if item['case'] == 'identity' else 1), '产品命令原件缺项')
        for index, command in enumerate(commands):
            require(command['argv'] and command['argv'][0] == snapshot['tools'][item['tool']]['path'] and type(command['exit_code']) is int, '产品命令身份或实际退出码缺失')
            if item['case'] == 'identity':
                require(command['argv'][1:] == [['--version'], ['--help']][index] and command['exit_code'] == 0, 'identity必须保留version/help两个真实成功命令')
            for channel in ('stdin', 'stdout', 'stderr'):
                relative = prefix + '/' + command[channel]
                executor().safe_file(output, relative)
                required.add(relative)
        detail = read(executor().safe_file(output, prefix + '/case.json'))
        require(detail == item['observation'] and detail['passed'] and detail['containment_after_observation']['passed'], 'case原件与汇总不一致')
    require(required <= report['files'].keys(), '专项缺少必需原件')
    actual = {path.relative_to(output).as_posix() for path in output.rglob('*') if path.is_file() and path != output / 'report.json'}
    require(actual == report['files'].keys(), '专项原件有遗漏或未登记文件')
    for relative, expected in report['files'].items():
        path = executor().safe_file(output, relative)
        require(digest(path) == expected, '专项原件hash不符')
    require(report['source_trees'] == source_trees(report['sha']) == source_trees(report['build_source_sha']), '专项与构建来源不等价')
    print('专项完整原件及产品输入等价核验通过')
    return 0


def main():
    if len(sys.argv) > 1 and sys.argv[1] == '_helper':
        return helper(sys.argv[2], sys.argv[3], sys.argv[4:])
    if len(sys.argv) > 1 and sys.argv[1] == '_worker':
        return worker(read(sys.argv[2]))
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest='action', required=True)
    command = sub.add_parser('run')
    command.add_argument('--manifest', type=Path, required=True)
    command.add_argument('--output', type=Path, required=True)
    sub.add_parser('verify').add_argument('--evidence', type=Path, required=True)
    args = parser.parse_args()
    try:
        return run(args.manifest.resolve(), args.output.resolve()) if args.action == 'run' else verify(args.evidence.resolve())
    except Exception as error:
        print(f'执行边界专项失败：{type(error).__name__}: {error}', file=sys.stderr)
        return 1


if __name__ == '__main__':
    raise SystemExit(main())
