"""测量 Linex 路径清单解析、完整输入准备和实际重复文件查询的资源消耗。"""
import argparse
import json
from pathlib import Path
import platform
import runpy
import shutil
import statistics
import subprocess
import time
import tempfile


TIMER = Path(__file__).with_name('resource-baselines.py')
BASE = runpy.run_path(str(TIMER))
check, digest = BASE['check'], BASE['digest']
SIZES = (10_000, 100_000, 1_000_000)
CASES = {'empty_last': (3, 'invalid_path'), 'missing_first': (4, 'not_found'), 'repeated': (0, None)}
ARGS = ['--files0-from', 'paths.bin', '--json']


def name(index):
    return f'case-{index:06d}.txt'


def prepare(work):
    for i in range(16):
        (work / name(i)).write_bytes(f'row-{i:06d}\nsecond\n'.encode('ascii'))
    (work / name(16)).write_bytes(b'last\n\nthird\n')


def make_list(work, count, case):
    """按固定大小的块生成清单，不在驱动进程保留百万个对象。"""
    manifest = work / 'paths.bin'
    cycle = [(name(i) + '\0').encode('ascii') for i in range(16)]
    block = b''.join(cycle[1:] + cycle[:1]) * 256
    with manifest.open('wb') as stream:
        stream.write(cycle[0] if case == 'repeated' else (name(999999) + '\0').encode('ascii'))
        full, rest = divmod(count - 2, 4096)
        for _ in range(full):
            stream.write(block)
        stream.write(block[:rest * 16])
        stream.write(b'\0' if case == 'empty_last' else (name(16) + '\0').encode('ascii'))
    length = manifest.stat().st_size
    check(length == count * 16 - (15 if case == 'empty_last' else 0), '清单长度错误')
    return dict(bytes=length, sha256=digest(manifest))


def verify(report, case):
    _, error = CASES[case]
    check(report['tool'] == 'linex' and report['ok'] is (error is None), '工具身份或状态不符')
    data = report['result']
    if error:
        check(data is None and report['error']['code'] == error, '预检错误类别或优先级不符')
        return
    check(report['error'] is None and not data['errors'], '结果包含意外错误')
    check((data['files'], data['lines'], data['empty'], data['nonempty']) == (17, 35, 1, 34),
          '汇总值不符，可能发生截断或未按预期去重')
    actual = [(item['path'], item['lines'], item['empty']) for item in data['items']]
    expected = [(name(i), 2, 0) for i in range(16)] + [(name(16), 3, 1)]
    check(actual == expected, '逐项计数、顺序或独有末项不符')
    check(data['longest_at'] == dict(path=name(0), line=1, length=10),
          '重复清单中并列最长行应能定位到首个文件的第一行')


def windows_million_queries(work, label, exe):
    """Windows 百万条真实查询已超出通用计时器的 60 秒上限。仅这格使用更长的有界等待。"""
    out = work / (label + '.stdout')
    err = work / (label + '.stderr')
    with out.open('xb') as stdout, err.open('xb') as stderr:
        start = time.perf_counter()
        with subprocess.Popen([exe['path'], *ARGS], cwd=work, stdin=subprocess.DEVNULL,
                              stdout=stdout, stderr=stderr) as process:
            try:
                code = process.wait(timeout=180)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait(timeout=10)
                raise
            elapsed = (time.perf_counter() - start) * 1000
            peak = BASE['windows_peak'](process)
    check(code == 0 and not err.stat().st_size, f'{label} 退出码 {code} 或诊断异常')
    envelope = BASE['read_json'](out)
    check(envelope['version'] == exe['version'], '版本不符')
    return envelope, dict(ms=elapsed, peak_bytes=peak, exit=code, method=BASE['PEAK'])


def measure(output, executable, work, count, case, turn, evidence):
    label = f'{count}-{case}-{turn}'
    fingerprint = make_list(work, count, case)
    check(fingerprint == evidence.setdefault('input', fingerprint), '重复测量的输入字节不一致')
    long_case = BASE['WINDOWS'] and case == 'repeated' and count == 1_000_000
    row = dict(label=label, passed=False, timeout_seconds=180 if long_case else 60)
    evidence['samples'].append(row)
    try:
        if long_case:
            report, sample = windows_million_queries(work, label, executable)
        else:
            report, sample = BASE['measure'](work, label, executable, ARGS, CASES[case][0])
        row.update(sample)
        check(sample['peak_bytes'] > 0 and sample['ms'] > 0, '缺少有效的进程峰值或耗时')
        verify(report, case)
        row['passed'] = True
    except subprocess.TimeoutExpired:
        row['timed_out'] = True
        raise
    finally:
        for suffix in ('.stdout', '.stderr', '.peak-kib'):
            path = work / (label + suffix)
            if path.is_file():
                shutil.copyfile(path, output / path.name)


def summarize(evidence):
    for metric in ('ms', 'peak_bytes'):
        values = [s[metric] for s in evidence['samples']]
        evidence[metric] = dict(min=min(values), median=statistics.median(values), max=max(values))


def run(folder, output, repeat, report, size=None, scenario=None):
    exe = BASE['identify'](folder, 'linex')
    report.update(version=exe['version'], sha256=exe['sha256'], timer_sha256=digest(TIMER),
                  script_sha256=digest(Path(__file__)))
    check(exe['version'] == '0.8.1', '本次设计要求 Linex 0.8.1')
    with tempfile.TemporaryDirectory(prefix='linex-scale-') as tmp:
        work = Path(tmp)
        prepare(work)
        for count in SIZES:
            if size is not None and size != count:
                continue
            cases = report['results'][str(count)] = {
                key: dict(expected_exit=code, expected_error=error, samples=[])
                for key, (code, error) in CASES.items() if not scenario or key == scenario}
            names = list(cases)
            for turn in range(1, repeat + 1):
                for case in names:
                    measure(output, exe, work, count, case, turn, cases[case])
                names = names[1:] + names[:1]
            for case, evidence in cases.items():
                summarize(evidence)
                print(f"{count:>7} {case:>14} {evidence['ms']['median']:>9.2f} ms "
                      f"{evidence['peak_bytes']['median']/2**20:>7.2f} MiB", flush=True)
    check(digest(Path(exe['path'])) == exe['sha256'], '测量期间程序文件发生变化')
    report['passed'] = True


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bin', type=Path, required=True, help='包含 Linex 0.8.1 的可信程序目录')
    parser.add_argument('--output', type=Path, required=True, help='新建的结果目录')
    parser.add_argument('--repeat', type=int, default=3, choices=(1, 2, 3, 4, 5), help='每个场景运行次数')
    parser.add_argument('--count', type=int, choices=SIZES, help='只测指定记录数')
    parser.add_argument('--case', choices=CASES, help='只测指定场景')
    args = parser.parse_args()
    output = args.output.resolve()
    try:
        output.mkdir(exist_ok=False, parents=True)
    except OSError:
        parser.error('无法新建结果目录，请检查路径和权限')
    report = dict(platform=platform.system(), architecture=platform.machine(), repeat=args.repeat,
                  args=ARGS, method=BASE['PEAK'], passed=False, results={})
    try:
        run(args.bin.resolve(), output, args.repeat, report, args.count, args.case)
    except Exception as error:
        report['error'] = f'{type(error).__name__} {error}'
        print('测量未通过', report['error'])
    with (output / 'summary.json').open('x', encoding='utf-8') as stream:
        json.dump(report, stream, indent=2, ensure_ascii=False)
        stream.write('\n')
    return 0 if report['passed'] else 1


if __name__ == '__main__':
    raise SystemExit(main())
