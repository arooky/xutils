"""只用合成 ZIP 夹具验证索引读写和异常路径，不运行包内程序。"""
import importlib.util
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch


def load(path):
    spec = importlib.util.spec_from_file_location(path.stem, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


scripts = Path(__file__).resolve().parents[1]
index = load(scripts/'package-index.py')
fixtures = load(scripts/'tests/portable-release.Tests.py')
platform = 'win-x64'
tag = 'win-x64-20261212.1'


class PackageIndexTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.bundle = Path(tmp.name)/'测试 分发'
        self.path = self.bundle.parent/'win-x64.tsv'
        self.original = ''.join(f'{tool}\t0.1.0\t{"a"*64}\t{tag}\n' for tool in sorted(index.TOOLS)).encode()
        self.path.write_bytes(self.original)

    def test_format(self):
        self.assertEqual(len(index.read_index(self.path, platform)), len(index.TOOLS))
        lines = self.original.splitlines(keepends=True)
        for data in [b'', self.original[:-1], self.original.replace(b'\n', b'\r\n'), b'\xef\xbb\xbf'+self.original,
                     lines[0]+self.original, b''.join(reversed(lines)),
                     self.original.replace(b'0.1.0', b'0.01.0'), self.original.replace(b'a'*64, b'a'*63),
                     self.original.replace(b'whichx', b'../whichx'), self.original.replace(b'\t', b' ')]:
            self.path.write_bytes(data)
            with self.subTest(prefix=data[:30]), self.assertRaises(ValueError):
                index.read_index(self.path, platform)
        for invalid in ['win-x64-20261212/..', 'linux-x64-20261212', 'win-x64-20261212.x',
                        'whichx-v0.1.1', 'hashx-v0.1.0', 'win-x64-20261212\n']:
            with self.subTest(tag=invalid), self.assertRaises(ValueError):
                index.check_row(platform, 'whichx', '0.1.0', 'a'*64, invalid)

    def test_index_changes_follow_the_target_batch(self):
        tools = index.TOOLS - {'envx'} | {'newtool'}
        fixtures.make_bundle(self.bundle, tools=tools)
        args = self.path, platform, self.bundle, tag
        with patch.object(index, 'TOOLS', tools):
            self.assertEqual(index.read_index(self.path, platform).keys(), index.TOOLS - {'newtool'} | {'envx'})
            with self.assertRaises(ValueError):
                index.update(*args)
            index.update(*args, write=True)
            self.assertEqual(index.read_index(self.path, platform).keys(), tools)
            index.update(*args)
            self.path.write_bytes(self.path.read_bytes().split(b'\n', 1)[1])
            with self.assertRaises(ValueError):
                index.update(*args)
        with self.assertRaisesRegex(ValueError, '工具集合'):
            index.update(*args, write=True)

    def test_write_compare_and_current(self):
        fixtures.make_bundle(self.bundle)
        for target in sorted(index.package.PLATFORMS):
            path = self.path.with_name(target + '.tsv')
            args = path, target, self.bundle, target + '-20261212'
            index.update(*args, write=True)
            index.update(*args)
            rows = index.read_index(path, target)
            raw = (self.bundle/f'packages/whichx-1.2.3-{target}.zip').read_bytes()
            self.assertEqual(rows['whichx'], ('1.2.3', index.package.sha(raw), args[-1]))

    def test_one_tool_and_immutable_digest(self):
        fixtures.make_bundle(self.bundle)
        args = self.path, platform, self.bundle, 'whichx-v1.2.3', 'whichx'
        with self.assertRaises(ValueError):
            index.update(*args)
        self.assertEqual(self.path.read_bytes(), self.original)
        index.update(*args, write=True)
        updated = self.path.read_bytes()
        other = [line for line in self.original.splitlines() if not line.startswith(b'whichx\t')]
        self.assertEqual([line for line in updated.splitlines() if not line.startswith(b'whichx\t')], other)
        version, digest, release = index.read_index(self.path, platform)['whichx']
        self.assertEqual((version, release), ('1.2.3', 'whichx-v1.2.3'))
        altered = updated.replace(digest.encode(), b'b'*64)
        self.path.write_bytes(altered)
        with self.assertRaisesRegex(ValueError, '同版本'):
            index.update(*args, write=True)
        self.assertEqual(self.path.read_bytes(), altered)

    def test_tampered_zip(self):
        fixtures.make_bundle(self.bundle)
        (self.bundle/'packages/whichx-1.2.3-win-x64.zip').write_bytes(b'bad')
        with self.assertRaisesRegex(ValueError, 'hash'):
            index.update(self.path, platform, self.bundle, tag, write=True)
        self.assertEqual(self.path.read_bytes(), self.original)


if __name__ == '__main__':
    unittest.main()
