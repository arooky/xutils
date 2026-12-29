"""首例执行器的清单、语义、阻塞与报告保护。测试不启动真实工具。"""
import contextlib
import io
import json
from pathlib import Path
import runpy
import sys
import tempfile
import unittest
from unittest.mock import patch


HERE = Path(__file__).parent
EXAMPLES = runpy.run_path(str(HERE / 'daily-examples.py'))
PLAN = json.loads((HERE / 'daily-help.json').read_text(encoding='utf-8-sig'))


class DailyExamplesTests(unittest.TestCase):
    def test_only_approved_argv(self):
        EXAMPLES['validate'](PLAN)
        for tool, text in [('runx', 'runx -- hostname'), ('logx', 'echo other | logx --contains refused -'),
                           ('gitrecent', 'gitrecent && git status'), ('extra', 'extra')]:
            with self.subTest(tool=tool), self.assertRaises(ValueError):
                EXAMPLES['validate']({**PLAN, tool: text})
        with self.assertRaises(ValueError):
            json.loads('{"x":"a","x":"b"}', object_pairs_hook=EXAMPLES['distinct'])

    def test_output_assertions_reject_empty_success(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            (work / 'before.txt').write_bytes(b'before\n')
            (work / 'env.json').write_bytes(b'{}')
            for tool in PLAN:
                with self.subTest(tool=tool), self.assertRaises(ValueError):
                    EXAMPLES['check'](tool, work, {'PATH': tmp}, 12345, '', '')

    def test_hashx_first_example_checks_the_listed_download(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            EXAMPLES['prepare']('hashx', work, {})
            self.assertEqual(PLAN['hashx'], 'hashx verify --root . SHA256SUMS')
            self.assertEqual((work / 'before.txt').read_bytes(), b'abc')
            digest = 'ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad'
            self.assertEqual((work / 'SHA256SUMS').read_bytes(), f'{digest}  before.txt\n'.encode())
            check = EXAMPLES['check']
            check('hashx', work, {}, 1, 'before.txt: OK\n', '')
            for text in ('before.txt: FAILED', 'other.txt: OK', digest + '  before.txt'):
                with self.subTest(text=text), self.assertRaises(ValueError):
                    check('hashx', work, {}, 1, text, '')

    def test_busy_loopback_does_not_probe_another_service(self):
        with tempfile.TemporaryDirectory() as tmp, patch('socket.socket') as create:
            fake = create.return_value.__enter__.return_value
            fake.bind.side_effect = OSError(98, '占用')
            for tool in ('portcheck', 'ownx'):
                folder = Path(tmp)
                (folder / (tool + ('.exe' if sys.platform == 'win32' else ''))).touch()
                with patch('subprocess.Popen') as popen:
                    row = EXAMPLES['report'](tool, PLAN[tool], folder)
                    popen.assert_not_called()
                self.assertEqual(row['status'], 'blocked')
                self.assertIn('8080', row['reason'])
                self.assertIn('98', row['reason'])

    def test_observation_denied_and_wrong_pid_are_distinct(self):
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp)
            (folder / ('pidofx.exe' if sys.platform == 'win32' else 'pidofx')).touch()
            report = EXAMPLES['report']
            for code, status in [(5, 'blocked'), (0, 'failed')]:
                with patch.dict(report.__globals__, invoke=lambda *_: (12345, code, b'99999\n', b'private')):
                    row = report('pidofx', PLAN['pidofx'], folder)
                self.assertEqual(row['status'], status)
                self.assertNotIn('private', json.dumps(row))

    def test_never_overwrites_an_existing_report(self):
        with tempfile.TemporaryDirectory() as tmp:
            output = Path(tmp) / 'report.json'
            output.write_bytes(b'original')
            with patch.object(sys, 'argv', ['test', '--bin', tmp, '--output', str(output)]), \
                    contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit) as error:
                EXAMPLES['main']()
            self.assertEqual(error.exception.code, 2)
            self.assertEqual(output.read_bytes(), b'original')


if __name__ == '__main__':
    unittest.main()
