"""本地实物资源对照。两目录各含 <工具> 或 <工具>/<工具>，Windows 使用 .exe。
输出写入全新目录。保留原脚本门禁，计时含进程启动。Diffline 另以同一个计时器交替采集多轮，不承诺稳定加速。
"""

import argparse
import ctypes
import hashlib
import json
import os
from pathlib import Path
import platform
import subprocess
import sys
import statistics
import math
import signal
import time
import traceback


ROOT = Path(__file__).resolve().parents[2]
TESTS = ROOT / 'xutils-dotnet/tests'
WINDOWS = os.name == 'nt'
PEAK = 'GetProcessMemoryInfo.PeakWorkingSetSize' if WINDOWS else 'GNU time %M，最大 RSS（KiB×1024）'


def check(condition, message):
    if not condition:
        raise ValueError(message)


def digest(path):
    value = hashlib.sha256()
    with path.open('rb') as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b''):
            value.update(block)
    return value.hexdigest()


def read_json(path):
    return json.loads(path.read_text(encoding='utf-8'))


def identify(folder, tool):
    name = tool + ('.exe' if WINDOWS else '')
    choices = [p for p in (folder / name, folder / tool / name) if p.is_file()]
    check(len(choices) == 1, f'{folder} 中需要唯一的 {name}')
    path = choices[0].resolve()
    result = subprocess.run([path, '--version'], capture_output=True, stdin=subprocess.DEVNULL,
                            timeout=15, check=True)
    tokens = result.stdout.decode().split()
    check(not result.stderr and len(tokens) == 2 and tokens[0] == tool, f'版本输出异常 {path}')
    return dict(path=str(path), version=tokens[1], sha256=digest(path))


def helper(folder, *argv):
    with (folder / 'helper.stdout').open('xb') as out, (folder / 'helper.stderr').open('xb') as err:
        subprocess.run(argv, stdin=subprocess.DEVNULL, stdout=out, stderr=err, check=True)


def windows_peak(process):
    # 保留已退出进程的句柄，避免毫秒级进程在首次采样前结束。
    class Counters(ctypes.Structure):
        _fields_ = [('size', ctypes.c_uint32), ('faults', ctypes.c_uint32), ('peak', ctypes.c_size_t),
                    ('rest', ctypes.c_size_t * 7)]
    values = Counters()
    if not ctypes.windll.psapi.GetProcessMemoryInfo(ctypes.c_void_p(int(process._handle)),
                                                   ctypes.byref(values), ctypes.sizeof(values)):
        raise ctypes.WinError()
    return values.peak


def measure(folder, prefix, executable, args, expected_exit):
    command = [executable['path'], *args]
    if not WINDOWS:
        evidence = folder / (prefix + '.peak-kib')
        command = ['/usr/bin/time', '-q', '-f', '%M', '-o', evidence, '--', *command]
    output = folder / (prefix + '.stdout')
    error = folder / (prefix + '.stderr')
    with output.open('xb') as out, error.open('xb') as err:
        start = time.perf_counter()
        with subprocess.Popen(command, cwd=folder, stdin=subprocess.DEVNULL, stdout=out, stderr=err,
                              start_new_session=not WINDOWS) as process:
            if WINDOWS:
                try:
                    code = process.wait(timeout=60)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait()
                    raise
            else:
                # POSIX 的带超时等待可能轮询，短命令会产生阶梯状的误差。
                def deadline(_signum, _frame):
                    raise subprocess.TimeoutExpired(command, 60)

                previous = signal.signal(signal.SIGALRM, deadline)
                signal.alarm(60)
                try:
                    code = process.wait()
                except subprocess.TimeoutExpired:
                    try:
                        os.killpg(process.pid, signal.SIGKILL)
                    except ProcessLookupError:
                        pass
                    process.wait()
                    raise
                finally:
                    signal.alarm(0)
                    signal.signal(signal.SIGALRM, previous)
            elapsed = (time.perf_counter() - start) * 1000
            peak = windows_peak(process) if WINDOWS else int(evidence.read_text()) * 1024
    check(code == expected_exit and not error.stat().st_size, f'{prefix} 退出码 {code} 或诊断异常，见 {error}')
    envelope = read_json(output)
    check(envelope['version'] == executable['version'], f'{prefix} 版本不符')
    return envelope, dict(ms=elapsed, peak_bytes=peak, exit=code, method=PEAK)


def pair(name, runs, **info):
    check(set(runs) == {'baseline', 'candidate'}, f'{name} 缺少对照')
    for label, row in runs.items():
        check(row['ms'] > 0 and row['peak_bytes'] > 0, f'{name} {label} 缺少有效资源数据')
    return dict(case=name, **info, **runs)


def gitrecent(folder, binaries):
    fixtures, report = folder / 'fixtures', folder / 'report.json'
    helper(folder, sys.executable, '-B', TESTS / 'Gitrecent.Tests/large_acceptance.py',
           binaries['candidate']['path'], '--baseline', binaries['baseline']['path'],
           '--fixtures', fixtures, '--report', report)
    data = read_json(report)
    check(data['paths'] == 50000 and len(data['runs']) == 4, '大提交样本不完整')
    method = PEAK if WINDOWS else '每 20ms 读取主进程 VmHWM，运行中采样下界'
    rows = []
    for mode in ('ordinary', 'range'):
        runs = {}
        hashes = set()
        for run in data['runs']:
            if run['mode'] != mode:
                continue
            label = run['label']
            check(run['passed'] and run['exit'] == 0 and run['sha256'] == binaries[label]['sha256'],
                  f'{label} {mode} 结果或实物不符')
            hashes.add(digest(fixtures / (label + mode + '.out')))
            runs[label] = dict(ms=run['seconds'] * 1000, peak_bytes=run['process_peak_kib'] * 1024,
                               exit=run['exit'], method=method)
        check(len(hashes) == 1, f'{mode} 前后输出不同')
        rows.append(pair(mode, runs, paths=data['paths'], stdout_sha256=hashes.pop()))
    return rows


def jsoncheck(folder, binaries):
    inputs = folder / 'inputs'
    helper(folder, sys.executable, '-B', TESTS / 'Jsoncheck.Tests/benchmark_inputs.py', inputs)
    cases = read_json(inputs / 'cases.json')
    check([case.get('assertions', 0) for case in cases] == [0, 0, 1, 128], 'JSON 样本不完整')
    rows = []
    for i, case in enumerate(cases):
        args = case['argv']
        source = inputs / args[1]
        size = source.stat().st_size
        check(i >= 2 or size == (10, 100)[i] * 1024**2, '数组字节数不符')
        expected = case['expected']
        pointers = [arg.split(':', 1)[1] for arg in args[3::2]]
        check(len(pointers) == case.get('assertions', 0), '断言参数数量不符')
        results, runs = {}, {}
        for label, exe in binaries.items():
            prefix = f'{label}-{i}'
            env, runs[label] = measure(inputs, prefix, exe, args, 0)
            result = results[label] = env['result']
            check(env['tool'] == 'jsoncheck' and env['ok'] is True and env['error'] is None
                  and result['valid'] is True and result['bytes'] == size and result['source'] == source.name
                  and all(result[k] == v for k, v in expected.items()), f'{prefix} 校验摘要不符')
            assertions = result.get('assertions') or []
            check([a['pointer'] for a in assertions] == pointers and
                  all(a['passed'] is True and a['expected_type'] == a['actual_type'] == 'number'
                      and a['error_code'] is None for a in assertions), f'{prefix} 断言顺序、类型或结果不符')
        check(results['baseline'] == results['candidate'], f'{case["name"]} 前后结果不符')
        rows.append(pair(case['name'], runs, input_bytes=size, input_sha256=digest(source)))
    return rows


def distribution(samples):
    """所有样本均计入，P95 采用最近秩，少于 20 次不作推断。"""
    values = sorted(item['ms'] for item in samples)
    center = statistics.median(values)
    return dict(ms=center, median_ms=center,
                mad_ms=statistics.median(abs(x - center) for x in values),
                p95_ms=values[math.ceil(0.95 * len(values)) - 1] if len(values) >= 20 else None,
                min_ms=values[0], max_ms=values[-1],
                peak_bytes=max(item['peak_bytes'] for item in samples),
                exit=samples[0]['exit'], method=PEAK, samples=samples)


def timed_diff(samples, name, binaries, repeats):
    """在原专项门禁之外，以完全相同的采集方法对照两个版本。"""
    left, right = [samples / f'{side}-{name}.txt' for side in ('left', 'right')]
    expected = read_json(samples / f'fixed-{name}.stdout')
    status = 0 if expected['ok'] else 1
    args = ['--json', left, right]
    reference = {k: expected[k] for k in ('tool', 'command', 'ok', 'result', 'error')}
    normalized = json.dumps(reference, sort_keys=True, ensure_ascii=False).encode()
    logs = {key: [] for key in binaries}
    for index in range(repeats):
        for label in (list(binaries) if index % 2 == 0 else list(reversed(binaries))):
            prefix = f'paired-{name}-{index}-{label}'
            doc, row = measure(samples, prefix, binaries[label], args, status)
            check(all(doc[k] == value for k, value in reference.items()), f'{prefix} 结果不一致')
            if label == 'candidate':
                check(row['peak_bytes'] <= 64 * 1024**2, f'{prefix} 峰值超过 64 MiB')
            row['stdout_sha256'] = digest(samples / f'{prefix}.stdout')
            logs[label].append(row)
    return pair(name, {k: distribution(v) for k, v in logs.items()}, repeats=repeats,
                left_sha256=digest(left), right_sha256=digest(right),
                normalized_sha256=hashlib.sha256(normalized).hexdigest())


def diffline(folder, binaries, repeats=7):
    samples = folder / 'samples'
    helper(folder, 'pwsh', '-NoProfile', '-NonInteractive', '-File',
           ROOT / 'scripts/tests/diffline-resources.Tests.ps1', '-Executable', binaries['candidate']['path'],
           '-BaselineExecutable', binaries['baseline']['path'], '-RunDirectory', samples)
    rows = {}
    kinds = ('same', 'small', 'high', 'shared', 'repeated', 'crossing', 'moved')
    for count, group in [(2000, kinds), (4000, kinds[2:]), (8000, ('high',))]:
        for kind in group:
            rows[f'{kind}-{count}'] = {}
    for item in read_json(samples / 'summary.json'):
        label = {'baseline': 'baseline', 'fixed': 'candidate'}[item['variant']]
        name = f'{item["kind"]}-{item["countPerSide"]}'
        check(label not in rows[name] and item['passed'] and item['sha256'].lower() == binaries[label]['sha256'],
              f'{name} 结果或实物不符')
        rows[name][label] = dict(ms=item['elapsedMs'], peak_bytes=item['peakWorkingSetBytes'],
                                 exit=item['exit'], method=item['peakMethod'])
    # 专项门禁只对候选运行此样本。追加旧版，保持原候选的 64 MiB 门禁。
    name = 'high-8000'
    args = ['--json', samples / f'left-{name}.txt', samples / f'right-{name}.txt']
    old, rows[name]['baseline'] = measure(samples, 'baseline-' + name, binaries['baseline'], args, 1)
    new = read_json(samples / f'fixed-{name}.stdout')
    check(old['error']['code'] == 'different' and old['result'] == new['result'], '8000 行前后结果不符')
    # 首轮门禁用于证明结果与资源上限。对外比较只使用交替复测数据。
    for case, runs in rows.items():
        pair(case, runs)
    return [timed_diff(samples, case, binaries, repeats) for case in rows]


def main():
    tools = {'gitrecent': gitrecent, 'jsoncheck': jsoncheck, 'diffline': diffline}
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bin', type=Path, required=True, help='候选实物目录')
    parser.add_argument('--baseline', type=Path, required=True, help='基线实物目录')
    parser.add_argument('--out', type=Path, required=True, help='全新结果与样本目录')
    parser.add_argument('--tool', choices=tools, action='append', help='仅测指定工具，可重复，默认全部')
    parser.add_argument('--repeats', type=int, default=7, help='Diffline 每个样本交替实测次数，默认 7')
    args = parser.parse_args()
    if args.repeats < 2:
        parser.error('至少复测两次，以便交换两个版本的运行顺序')
    if platform.system() not in ('Windows', 'Linux'):
        parser.error('仅支持 Windows 和 Linux')
    args.out.mkdir(parents=True, exist_ok=False)
    root = args.out.resolve()
    os.environ.update(POWERSHELL_TELEMETRY_OPTOUT='1', POWERSHELL_UPDATECHECK='Off')
    report = dict(os=platform.system(), arch=platform.machine(), tools={}, passed=True)
    for name in dict.fromkeys(args.tool or tools):
        folder = root / name
        folder.mkdir()
        entry = report['tools'][name] = {}
        try:
            binaries = entry['binaries'] = dict(baseline=identify(args.baseline, name),
                                                candidate=identify(args.bin, name))
            check(binaries['baseline']['sha256'] != binaries['candidate']['sha256'], f'{name} 实物相同')
            entry['pairs'] = (diffline(folder, binaries, args.repeats) if name == 'diffline'
                              else tools[name](folder, binaries))
            for exe in binaries.values():
                check(digest(Path(exe['path'])) == exe['sha256'], f'{name} 运行中实物变更')
            print(f'{name} 通过 {len(entry["pairs"])} 组实物对照', flush=True)
        except Exception as exc:
            entry['error'] = str(exc)
            report['passed'] = False
            traceback.print_exc()
    with (root / 'summary.json').open('x', encoding='utf-8') as out:
        json.dump(report, out, ensure_ascii=False, indent=2)
    return 0 if report['passed'] else 1


if __name__ == '__main__':
    sys.exit(main())
