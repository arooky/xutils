"""用实际子进程核对退出状态、重试历史、命令摘要与原始参数。"""

import argparse
import json
import os
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import unittest

WINDOWS = os.name == 'nt'
PYTHON = [sys.executable, '-I', '-c']
RETRY = ['--max-attempts', '2', '--delay', '0', '--fail-on-exit', '143']


class ProcessResults(unittest.TestCase):
    def setUp(self):
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory(prefix='xutils-results-')))

    def exe(self, tool):
        return BIN / (tool + ('.exe' if WINDOWS else ''))

    def invoke(self, tool, code, *args):
        p = subprocess.run([self.exe(tool), '--json', *args], cwd=self.root, input=b'',
                           capture_output=True, timeout=10)
        self.assertEqual(p.returncode, code, (p.args, p.stdout, p.stderr))
        return json.loads(p.stdout), p.stderr

    def history(self, report, reason, codes, timed_out=False):
        self.assertEqual(report['error']['code'], reason)
        result = report['result']
        self.assertEqual(result['attempts_used'], len(codes))
        self.assertEqual(result['final_exit_code'], codes[-1])
        self.assertEqual([(v['attempt'], v['exit_code'], v['timed_out']) for v in result['history']],
                         [(i, code, timed_out) for i, code in enumerate(codes, 1)])

    def check_child(self, argv, number, *, signal=False):
        info, _ = self.invoke('exitx', 0, 'run', '--', *argv)
        detail = info['result']
        if signal:
            self.assertTrue({'code', 'input', 'value'}.isdisjoint(detail))
            self.assertEqual(detail['signal'], {'number': 15, 'name': 'SIGTERM'})
        else:
            self.assertEqual(detail['code'], number)
            self.assertNotIn('signal', detail)

        signed = number if number < 2**31 else number - 2**32
        timing, _ = self.invoke('timex', 0, '--', *argv)
        self.assertEqual([v['exit_code'] for v in timing['result']['timings']], [signed])
        record, _ = self.invoke('runx', 1, '--', *argv)
        self.assertEqual(record['result']['exit_code'], signed)
        self.assertEqual(record['error']['code'], 'nonzero_exit')

        if signal:
            report, _ = self.invoke('retryx', 255, *RETRY, '--', *argv)
            self.history(report, 'retries_exhausted', [-1, -1])
        elif number == 143:
            report, _ = self.invoke('retryx', 143, *RETRY, '--', *argv)
            self.history(report, 'fail_on_triggered', [143])
        else:
            report, _ = self.invoke('retryx', number, '--max-attempts', '1', '--', *argv)
            self.history(report, 'retries_exhausted', [number])

    @unittest.skipIf(WINDOWS, 'Unix 子进程信号')
    def test_child_signal_and_exit_143(self):
        self.check_child(['sh', '-c', 'exit 143'], 143)
        self.check_child(['sh', '-c', 'kill -TERM "$$"'], 143, signal=True)

    @unittest.skipUnless(WINDOWS, 'Windows 进程状态')
    def test_windows_status(self):
        for value in (259, 0xC0000005):
            # 主动返回指定位型，无需引发进程异常。
            argv = [*PYTHON, f'import ctypes; ctypes.windll.kernel32.ExitProcess(ctypes.c_uint({value}))']
            self.check_child(argv, value)
            if value == 259:
                report, _ = self.invoke('retryx', value, *RETRY[:-1], '3', '--', *argv)
                self.history(report, 'retries_exhausted', [259, 259])

    def test_retry_rule_range(self):
        for flag in ('--fail-on-exit', '--retry-on-exit'):
            for code in (-1, 259):
                with self.subTest(flag=flag, code=code):
                    report, _ = self.invoke('retryx', 2, f'{flag}={code}', '--', *PYTHON,
                                            "open('unexpected', 'w').close()")
                    self.assertEqual(report['error']['code'], 'usage_error')
                    self.assertFalse((self.root / 'unexpected').exists())

    def test_exit_124_is_a_completed_sample(self):
        timed, _ = self.invoke('timex', 0, '--', *PYTHON, 'import sys; sys.exit(124)')
        self.assertEqual(timed['result']['timings'][0]['exit_code'], 124)

    def test_timeout_and_exit_124(self):
        # 单独计数，防止只检查历史而漏掉多执行或少执行的副作用。
        count = self.root / 'started'
        for option, action, reason, calls in [
            ([], 'sys.exit(124)', 'retries_exhausted', 2),
            (['--timeout', '700ms'], 'time.sleep(5)', 'retries_exhausted', 2),
            (['--timeout-total', '700ms'], 'time.sleep(5)', 'timeout', 1),
        ]:
            with self.subTest(option=option):
                count.write_bytes(b'')
                script = "import time,sys\nwith open('started','ab') as f: f.write(b'x')\n" + action
                report, _ = self.invoke('retryx', 124, *RETRY, *option, '--', *PYTHON, script)
                self.history(report, reason, [124] * calls, timed_out=bool(option))
                self.assertEqual(count.read_bytes(), b'x' * calls)

    def test_outer_cancellation_and_timeout(self):
        # 沿用已有的独立工作进程、私有信号会话和子进程树清理检查。
        execute = runpy.run_path(str(Path(__file__).resolve().parents[1] / 'execution-boundaries.py'))['execute_case']
        cases = [(t, 'cancel-int') for t in ('timex', 'runx', 'retryx')]
        cases += [(t, 'timeout-tree') for t in ('timex', 'runx')]
        if not WINDOWS:
            cases.append(('retryx', 'cancel-term'))
        for tool, case in cases:
            with self.subTest(tool=tool, case=case):
                folder = self.root / f'{tool}-{case}'
                row = execute(dict(root=str(folder), tool=tool, case=case, executable=str(self.exe(tool))))
                self.assertTrue(row['passed'], row)
                report = json.loads((folder / 'stdout.bin').read_bytes())
                timeout = case == 'timeout-tree'
                if tool == 'retryx':
                    self.history(report, 'interrupted', [143 if case == 'cancel-term' else 130])
                else:
                    self.assertEqual(report['error']['code'], 'timeout' if timeout else 'cancelled')
                    if tool == 'timex':
                        self.assertIsNone(report['result'])
                    else:
                        result = report['result']
                        self.assertIsNone(result['exit_code'])
                        self.assertIs(result['timed_out'], timeout)
                        self.assertIs(result['cancelled'], not timeout)

    def compare(self, before, after):
        p = subprocess.run([self.exe('runx'), 'compare', before, after, '--json'], cwd=self.root,
                           input=b'', capture_output=True, timeout=10)
        self.assertEqual(p.returncode, 1, (p.stdout, p.stderr))
        diff = json.loads(p.stdout)
        self.assertFalse(diff['result']['command_changed'])
        self.assertTrue(diff['result']['argv_changed'])
        self.assertFalse(diff['result']['equal'])
        return diff['result']

    def test_only_arguments_changed(self):
        for folder, args in [('one', ['a b']), ('two', ['"a', 'b"'])]:
            self.invoke('runx', 0, '--out', folder, '--', *PYTHON, 'pass', *args)
        result = self.compare('one', 'two')
        for stream in ('stdout', 'stderr'):
            self.assertFalse(result[stream]['content_changed'])

    def test_arguments(self):
        echo = [*PYTHON, 'import sys,json; print(json.dumps(sys.argv[1:]))']
        summaries = {}
        for folder, args, tail in [
            ('one', ['a b'], '"a b"'), ('two', ['"a', 'b"'], '"a b"'),
            ('space', [' '], '" "'), ('empty', [''], '""'),
            ('quote', ['a"b'], 'a"b'), ('newline', ['a\nb'], 'a\nb'),
        ]:
            with self.subTest(folder=folder):
                argv = [*echo, *args]
                timed, out = self.invoke('timex', 0, '--', *argv)
                self.assertEqual(json.loads(out), args)
                run, _ = self.invoke('runx', 0, '--out', folder, '--', *argv)
                self.assertEqual(json.loads((self.root / folder / 'stdout').read_bytes()), args)
                shown, _ = self.invoke('runx', 0, 'show', folder)
                for report in (run, shown):
                    self.assertEqual(report['result']['argv'], argv)
                for report in (run, timed):
                    self.assertTrue(report['result']['command'].endswith(' ' + tail), report)
                summaries[folder] = timed['result']['command']
        self.assertEqual(summaries['one'], summaries['two'])
        self.compare('one', 'two')

    @unittest.skipIf(WINDOWS, 'Unix 外部 printf 示例')
    def test_printf_example(self):
        for name, args, expected in [('one', ['a b'], b'a b\n'), ('two', ['"a', 'b"'], b'"a\nb"\n')]:
            self.invoke('runx', 0, '--out', name, '--', 'printf', r'%s\n', *args)
            self.assertEqual((self.root / name / 'stdout').read_bytes(), expected)
        self.compare('one', 'two')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bin', required=True, type=Path, help='含 exitx、retryx、runx 和 timex 的目录')
    BIN = parser.parse_args().bin.resolve(strict=True)
    unittest.main(argv=[__file__], verbosity=2)
