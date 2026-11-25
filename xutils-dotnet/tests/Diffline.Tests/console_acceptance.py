"""Diffline真实Windows控制台门禁；屏幕正负控制与独立stdout/stderr路由；不配置输入。"""
import argparse
import base64
import ctypes as c
from ctypes import wintypes as w
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
sys.dont_write_bytecode = True


def output_worker(request_path, observer_path):
    # 复用成熟屏幕观察器；额外核对输入/输出模式，不能仅检测代码页。
    kernel = c.WinDLL('kernel32', use_last_error=True)
    kernel.CreateFileW.argtypes = [w.LPCWSTR, w.DWORD, w.DWORD, c.c_void_p, w.DWORD, w.DWORD, w.HANDLE]
    kernel.CreateFileW.restype = w.HANDLE
    kernel.GetConsoleMode.argtypes = [w.HANDLE, c.POINTER(w.DWORD)]
    kernel.CloseHandle.argtypes = [w.HANDLE]
    handles = [kernel.CreateFileW(name, 0xC0000000, 3, None, 3, 0, None) for name in ['CONIN$', 'CONOUT$']]
    def modes():
        result = []
        for handle in handles:
            mode = w.DWORD()
            if not kernel.GetConsoleMode(handle, c.byref(mode)):
                raise c.WinError(c.get_last_error())
            result.append(mode.value)
        return result
    before = modes()
    try:
        spec = importlib.util.spec_from_file_location('diffline_screen_observer', observer_path)
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
        module.worker(request_path)
        request = json.loads(Path(request_path).read_text(encoding='utf-8'))
        report = Path(request['report'])
        row = json.loads(report.read_text(encoding='utf-8'))
        after = modes()
        channel = request.get('channel', 'stdout')
        text = row['file_text'].get(channel, row['rendered'])
        row['all_expected'] = all(value in text for value in request['expected_all'])
        expected_channels=request.get('expected_channels')
        if expected_channels:
            files=row['file_text']
            row['all_expected']=all(all(value in files.get(channel,row['rendered']) for value in values) for channel,values in expected_channels.items())
            row['has_expected']=row['all_expected']
            routes=True
            for channel,values in expected_channels.items():
                if channel in files:
                    routes &= all(value not in row['rendered'] for value in values)
                    routes &= all(value not in files[channel] for other,other_values in expected_channels.items() if other!=channel for value in other_values)
            if len(files)==2:routes &= not row['rendered']
            row['routes_ok']=bool(routes)

        row.update(input_mode_before=before[0], input_mode_after=after[0],
                   output_mode_expected=row['console_mode'], output_mode_after=after[1],
                   modes_preserved=before[0] == after[0] and row['console_mode'] == after[1])
        report.write_text(json.dumps(row, ensure_ascii=False, indent=2), encoding='utf-8')
    finally:
        for handle in handles:
            kernel.CloseHandle(handle)


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('executable', nargs='?', type=Path)
    p.add_argument('--out', type=Path)
    p.add_argument('--pwsh')
    p.add_argument('--screen-worker', required=True, type=Path)
    p.add_argument('--input-worker', type=Path)
    p.add_argument('--output-worker')
    p.add_argument('--input-only', action='store_true')
    p.add_argument('--diagnose', action='store_true')
    a = p.parse_args()
    a.screen_worker = a.screen_worker.resolve()
    if a.input_worker: a.input_worker = a.input_worker.resolve()
    if os.name != 'nt':
        p.error('需要Windows真实控制台API')
    if a.output_worker:
        return output_worker(a.output_worker, a.screen_worker)
    exe = a.executable.resolve()
    root = a.out.resolve()
    root.mkdir(parents=True, exist_ok=False)
    env = {key: os.environ[key] for key in ['PATH', 'PATHEXT', 'SystemRoot', 'WINDIR', 'TEMP', 'TMP'] if key in os.environ}
    env.update(NO_COLOR='1', HOME=str(root), USERPROFILE=str(root), XDG_CONFIG_HOME=str(root))
    config=root/'中文 左侧😀.txt';config.write_text('第一行😀\n第二行\n',encoding='utf-8')
    right=root/'中文 右侧😀.txt';right.write_bytes(config.read_bytes())
    different=root/'变化中文.txt';different.write_text('变化😀\n第二行\n',encoding='utf-8')
    long_left=root/'长文本左侧.txt';long_right=root/'长文本右侧.txt'
    long_left.write_text('\n'.join('keep'+str(i) for i in range(1800)),encoding='utf-8')
    long_right.write_text('\n'.join(('keep' if i%2 else 'change')+str(i) for i in range(1800)),encoding='utf-8')
    cases=[('help',['-h'],['文本','比较'],0,'stdout'),
           ('same',[str(config),str(right)],['中文 左侧','中文 右侧'],0,'stdout'),
           ('different',[str(config),str(different)],['变化中文.txt','中文 左侧'],1,'stdout'),
           ('error',[str(config),str(root/'不存在的中文文本.txt')],['不存在的中文文本.txt'],4,'stderr'),
           ('long-output',['-v',str(long_left),str(long_right)],['change left=1 right=1','change left=1799 right=1799','长文本左侧.txt'],1,'stdout')]
    rows = []
    kernel = c.WinDLL('kernel32')
    before = [kernel.GetConsoleCP(), kernel.GetConsoleOutputCP()]
    digest = hashlib.sha256(exe.read_bytes()).hexdigest()
    startup = subprocess.STARTUPINFO()
    startup.dwFlags = subprocess.STARTF_USESHOWWINDOW
    startup.wShowWindow = 0

    def child_worker(command, report, **request):
        request_path = report.with_name(report.stem + '-request.json')
        request_path.write_text(json.dumps(dict(command=command, report=str(report), **request), ensure_ascii=False), encoding='utf-8')
        if 'line' in request:
            cmd = [sys.executable, str(a.input_worker), '--worker', str(request_path)]
        else:
            cmd = [sys.executable, str(Path(__file__).resolve()), '--screen-worker', str(a.screen_worker), '--output-worker', str(request_path)]
        child = subprocess.run(cmd, capture_output=True, startupinfo=startup, creationflags=subprocess.CREATE_NEW_CONSOLE, timeout=25, env=env, cwd=root)
        report.with_name(report.stem + '-worker-stderr.bin').write_bytes(child.stderr)
        if child.returncode or not report.exists():
            raise RuntimeError((cmd, child.returncode, child.stdout, child.stderr))
        return json.loads(report.read_text(encoding='utf-8'))

    for name, argv, expected, code, output_channel in cases:
        # 此处只执行help或合成配置查询，不列出/读取宿主环境块。
        pipe = subprocess.run([str(exe), *argv], capture_output=True, timeout=15, env=env)
        stream, other = (pipe.stdout, pipe.stderr) if output_channel=='stdout' else (pipe.stderr, pipe.stdout)
        decoded = stream.decode('utf-8', 'strict')
        channels=None
        if channels:
            decoded=pipe.stdout.decode('utf-8','strict')
            other=b''
            pipe_channels={'stdout':pipe.stdout.decode('utf-8','strict'),'stderr':pipe.stderr.decode('utf-8','strict')}
            assert all(all(value in pipe_channels[channel] for value in values) for channel,values in channels.items())
            assert all(value not in pipe_channels[other] for channel,values in channels.items() for value in values for other in channels if other!=channel)
        rows.append(dict(name=name + '-pipe', passed=pipe.returncode == code and all(value in decoded for value in expected) and not other and not pipe.stdout.startswith(b'\xef\xbb\xbf') and not pipe.stderr.startswith(b'\xef\xbb\xbf')))
        for cp in [936, 65001]:
            for shell in ['native', 'pwsh']:
                command = [str(exe), *argv]
                if shell == 'pwsh':
                    quote = lambda s: "'" + s.replace("'", "''") + "'"
                    command = [a.pwsh, '-NoLogo', '-NoProfile', '-NonInteractive', '-Command', '& ' + ' '.join(quote(s) for s in command) + '; exit $LASTEXITCODE']
                for redirect in ['console', 'stdout-file', 'stderr-file', 'files']:
                    report = root / f'{name}-{cp}-{shell}-{redirect}.json'
                    row = child_worker(command, report, cp=cp, expected=expected[0], expected_all=expected,
                                       channel=output_channel, redirects=redirect, expected_channels=channels)
                    row['passed'] = all(row[k] for k in ['has_expected', 'controls_ok', 'routes_ok', 'bytes_ok', 'modes_preserved', 'all_expected']) and row['cp_before'] == row['cp_after'] and row['exit_code'] == code
                    rows.append(dict(name=report.stem, passed=row['passed'], evidence=str(report)))
    if a.input_worker:
        for label, value in [('short', '中文😀'), ('long', '中' * 1534 + '😀'), ('boundary', '中' * 1535 + '😀')]:
            for cp in [936, 65001]:
                for cancel in [False, True]:
                    report = root / f'input-{label}-{cp}-{"cancel" if cancel else "eof"}.json'
                    comparison=root/f'input-{label}.txt';comparison.write_bytes((value+'\r\n').encode('utf-8'))
                    row = child_worker([str(exe), '--json', '-', str(comparison)], report,
                        cp=cp, line=value, cancel=cancel, require_output_before_eof=False)
                    passed = all(row[key] for key in ['capture_started_before_input', 'capture_complete', 'utf8_valid', 'environment_preserved', 'environment_stable_during_read', 'events_consumed', 'waited_for_more_input']) and not row['capture_errors'] and not row['timed_out'] and not row['stderr_base64'] and not row['stdout_before_end_base64'] and not row['stderr_before_end_base64']
                    out = base64.b64decode(row['stdout_base64'])
                    if cancel:
                        try:
                            body=json.loads(out.decode('utf-8','strict'));passed = passed and row['ctrl_c_delivery_enabled'] and row['cancel_response_ms']<2000 and row['exit_code']==1 and body['result'] is None and body['error']['code']=='cancelled'
                        except (ValueError,KeyError):passed=False
                    else:
                        try:
                            body = json.loads(out.decode('utf-8', 'strict'))['result']
                            exact = body['identical'] and body['added']==body['deleted']==body['changed']==0 and body['first_line'] is None
                            passed = passed and row['exit_code']==0 and exact
                        except (ValueError, KeyError, TypeError): passed=False
                    rows.append(dict(name=report.stem, passed=passed, evidence=str(report)))
    after = [kernel.GetConsoleCP(), kernel.GetConsoleOutputCP()]
    result = dict(executable=str(exe), sha256=digest, completed=True, screen_worker_sha256=hashlib.sha256(a.screen_worker.read_bytes()).hexdigest(),
                  input_worker_sha256=hashlib.sha256(a.input_worker.read_bytes()).hexdigest() if a.input_worker else None,
                  records=rows, parent_before=before, parent_after=after,
                  passed=sum(r['passed'] for r in rows), failed=sum(not r['passed'] for r in rows),
                  scope='中文屏幕字符、帮助/路径结果/错误与正负控制；非BMP glyph不由ReadConsoleOutputW证明。真实CONIN短长文字与UTF8文件精确比较，EOF与F04取消结果独立断言，并连续观察CP/模式和EOF/CtrlC。', diagnose=a.diagnose)
    (root / 'summary.json').write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
    print(f"{result['passed']}通过，{result['failed']}失败；报告：{root / 'summary.json'}")
    return int((bool(result['failed']) and not a.diagnose) or before != after or hashlib.sha256(exe.read_bytes()).hexdigest() != digest)


if __name__ == '__main__':
    sys.exit(main())
