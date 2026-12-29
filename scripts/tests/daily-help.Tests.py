"""根帮助检查器的正负对照，只使用自建文本和受控进程结果。"""
import importlib.util
from pathlib import Path
import subprocess
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location('daily_help', Path(__file__).with_name('daily-help.py'))
daily = importlib.util.module_from_spec(spec)
spec.loader.exec_module(daily)


class HelpTests(unittest.TestCase):
    def test_short_help(self):
        good = ('jsoncheck  检查文件\n  jsoncheck config.json\n  jsoncheck --get /name config.json\n'
                '空行报错，留意敏感内容。详见 jsoncheck --help\n')
        full = '完整选项与退出码'
        check = daily.inspect_short
        self.assertFalse(check('jsoncheck', good + '中' * 30, full))
        edge = '中\t' * 7 + 'abcd'
        self.assertFalse(check('jsoncheck', good + edge, full))
        for bad in (good + '中' * 31, good + edge + 'e', good + '\n' * 20, good.replace('敏感', ''),
                    good.replace('--get', '--getx'), good.replace('jsoncheck --help', '--help'),
                    good.replace('检查文件', 'check')):
            with self.subTest(bad=bad):
                self.assertTrue(check('jsoncheck', bad, full))
        self.assertTrue(check('jsoncheck', good, good))
        self.assertTrue(check('jsoncheck', good, '选项'))

    def sample(self, line, example='headx demo.zip', title='文件类型', limit=4):
        return daily.inspect_help('headx', f'{title}\n\n  {line}\n  -h, --help\n', example, limit)

    def test_multilingual(self):
        row = self.sample('终端 A：headx demo.zip  查看文件头')
        self.assertEqual((row['exampleLine'], row['errors']), (3, []))
        self.assertEqual(daily.width('中a\u0301'), 3)
        self.assertEqual(self.sample('headx demo.zip', title='文' * 31)['rowsToExample'],
                         {'60': 4, '80': 3, '120': 3})

    def test_tabs_follow_display_columns(self):
        for line, expected in [('\t\t', 16), ('a\t' * 7, 56), ('中\t' * 8, 64),
                               ('中文测试\t', 16), ('😀\tA', 9), ('e\u0301abcdef\t', 8)]:
            with self.subTest(line=line):
                self.assertEqual(daily.width(line), expected)

    def test_tabs_at_wrap_boundary(self):
        for suffix, columns, rows in [('abcd', 60, 3), ('abcde', 61, 4)]:
            with self.subTest(columns=columns):
                row = self.sample('headx demo.zip', title='中\t' * 7 + suffix)
                self.assertEqual(row['maxWidth'], columns)
                self.assertEqual(row['rowsToExample'], {'60': rows, '80': 3, '120': 3})

    def test_root_usage_is_not_example(self):
        for line in ('headx <path>', 'headx demo.zip.more', 'headx demo.zip --verbose',
                     '请执行 headx demo.zip', 'my-headx demo.zip'):
            with self.subTest(line=line):
                self.assertIsNone(self.sample(line)['exampleLine'])

    def test_pipeline_and_quote(self):
        command = 'echo 你好 | logx --contains "你好" -'
        row = daily.inspect_help('logx', '查日志\n    ' + command + '\n--help', command, 2)
        self.assertFalse(row['errors'])

    def test_reject_bad_layout(self):
        for path in ('samples/fixtures/example', 'samples\\fixtures\\example'):
            command = 'headx ' + path
            self.assertTrue(self.sample(command, command)['errors'])
        self.assertTrue(self.sample('headx demo.zip', title='文件头\nOPTIONS:')['errors'])
        self.assertTrue(self.sample('headx demo.zip', limit=2)['errors'])
        with self.assertRaises(ValueError):
            self.sample('abc', 'abc')

    @patch.object(subprocess, 'run')
    def test_channel_and_exit(self, run):
        message = '选项无效'.encode()
        flag = '--xutils-unknown-option'
        for code, out, err, good in [(2, b'', message, True), (2, message, b'', False),
                                     (0, b'', message, False), (2, b'', b'bad option', False),
                                     (2, b'', message + b'\x1b[0m', False)]:
            run.return_value = subprocess.CompletedProcess([], code, out, err)
            self.assertEqual(not daily.probe('headx', flag, '.')['errors'], good)
        run.return_value = subprocess.CompletedProcess([], 0, b'\xff', b'')
        with self.assertRaises(UnicodeDecodeError):
            daily.probe('headx', '-h', '.')


if __name__ == '__main__':
    unittest.main()
