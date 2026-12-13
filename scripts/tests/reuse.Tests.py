"""同版复用、异版跳过及错误原件隔离。只构造本地测试数据。"""
import io
from pathlib import Path
import shutil
import sys
import tarfile
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import Mock
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from channels import linux, reuse, windows

p = windows.pkg


class ReuseTests(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        base = Path(tmp.name)
        self.root, self.out, self.site = base / 'payload', base / 'out', base / 'prior'
        self.out.mkdir()
        self.config = dict(publisher='arooky', site_url='https://example.invalid/xutils', license='MIT',
                           suite_version='2026.12.14', descriptions={'dnsx': 'DNS', 'logx': '日志'})
        self.names = reuse._names('dnsx', '1.0.0')
        self.payload(b'new')

    def payload(self, data):
        for rid in (reuse.WIN, reuse.LINUX):
            base = self.root / rid
            (base / 'bin').mkdir(parents=True, exist_ok=True)
            (base / 'LICENSE').write_bytes(b'MIT')
            rows = []
            for name in ('dnsx', 'logx'):
                exe = 'bin/' + name + ('.exe' if rid == reuse.WIN else '')
                (base / exe).write_bytes(data)
                folder = base / 'materials' / name
                (folder / 'licenses').mkdir(parents=True, exist_ok=True)
                (folder / 'licenses/go.txt').write_bytes(data)
                (folder / 'third-party.json').write_bytes(p.encoded([dict(file='licenses/go.txt', sha256=p.sha(data))]))
                (folder / 'dependencies.json').write_bytes(b'{"needed":[]}')
                rows.append(dict(tool=name, version='1.0.0', tag=name + '-v1.0.0', releaseKind='candidate',
                                 tagCommit='f' * 40, sourceCommit=p.sha(data)[:40], executable=exe,
                                 artifactSha256=p.sha(data), packageSha256='1' * 64))
            (base / 'versions.json').write_bytes(p.encoded(dict(format=1, platform=rid, tools=rows,
                                                               indexSha256='2' * 64)))

    def prior(self, *, corrupt_deb=False):
        self.payload(b'old')
        win, tar, deb = [self.site / n for n in self.names]
        windows.generate(self.root / reuse.WIN, self.site.parent / 'original', self.config)
        win.parent.mkdir(parents=True)
        with zipfile.ZipFile(self.site.parent / 'original/site' / self.names[0]) as original:
            files = {key: original.read(key) for key in original.namelist()}
        # 原件 README 与当前生成器不同，确认 apply 同时纠正 Scoop 和 WinGet。
        files['README.zh-CN.md'] = b'old guide'
        windows._zip(win, files)
        base = self.root / reuse.LINUX
        row = p.loads((base / 'versions.json').read_bytes())['tools'][0]
        body, docs = linux.files_for(base, row)
        linux.archive(tar, row, body, docs)
        deb.parent.mkdir(parents=True)
        linux.deb(deb.parent, self.config, 'xutils-dnsx', '1.0.0-1', docs,
                  executable=b'wrong' if corrupt_deb else body)
        self.payload(b'new')
        return {n: p.sha((self.site / n).read_bytes()) for n in self.names}

    def restore(self, registry):
        reuse.restore(self.root, self.out, self.config, registry, lambda name, digest: (self.site / name).read_bytes())

    @unittest.skipUnless(shutil.which('dpkg-deb'), '需要 dpkg-deb')
    def test_reuse_one_tool_in_both_suites(self):
        registry = self.prior()
        self.restore(registry)
        indices = []
        for rid in (reuse.WIN, reuse.LINUX):
            base = self.root / rid
            doc = p.loads((base / 'versions.json').read_bytes())
            indices.append(doc['indexSha256'])
            for row, value in zip(doc['tools'], (b'old', b'new')):
                self.assertEqual((base / row['executable']).read_bytes(), value)
                self.assertEqual((base / 'materials' / row['tool'] / 'licenses/go.txt').read_bytes(), value)
                self.assertEqual(row['sourceCommit'], p.sha(value)[:40])
        self.assertEqual(indices[0], indices[1])
        self.assertNotEqual(indices[0], '2' * 64)
        windows.generate(self.root / reuse.WIN, self.out, self.config)
        for key in self.names[1:]:
            reuse._save(self.out / 'site' / key, b'new archive')
        reuse.apply(self.root, self.out, self.config)
        for key, digest in registry.items():
            self.assertEqual(p.sha((self.out / 'site' / key).read_bytes()), digest)
        digest = registry[self.names[0]]
        bucket = p.loads((self.out / 'repo/bucket/dnsx.json').read_bytes())
        self.assertEqual(bucket['architecture']['64bit']['hash'], digest)
        self.assertIn(digest.upper(), next((self.out / 'winget').rglob('*.dnsx.yaml')).read_text('utf8'))

    @unittest.skipUnless(shutil.which('dpkg-deb'), '需要 dpkg-deb')
    def test_deb_disagreement_does_not_modify_payload(self):
        with self.assertRaisesRegex(ValueError, 'deb 与 Linux'):
            self.restore(self.prior(corrupt_deb=True))
        self.assertEqual((self.root / 'win-x64/bin/dnsx.exe').read_bytes(), b'new')

    def test_unregistered_version_unchanged(self):
        fetch = Mock()
        reuse.restore(self.root, self.out, self.config, {'downloads/dnsx/0.9.0/linux-x64.tar.gz': '0'*64}, fetch)
        fetch.assert_not_called()
        reuse.apply(self.root, self.out, self.config)
        self.assertFalse(any(self.out.iterdir()))
        self.assertEqual(p.loads((self.root / 'linux-x64/versions.json').read_bytes())['indexSha256'], '2' * 64)

    def test_partial_registration(self):
        with self.assertRaisesRegex(ValueError, '不完整'):
            self.restore({self.names[0]: '0' * 64})

    def test_digest(self):
        with self.assertRaisesRegex(ValueError, '摘要'):
            reuse.restore(self.root, self.out, self.config, dict.fromkeys(self.names, '0' * 64), lambda *_: b'bad')

    def test_shared_dll_conflict(self):
        dlls = {}
        reuse._bind_dlls(dlls, {'bin/libcrypto-3-x64.dll': b'first'})
        with self.assertRaisesRegex(ValueError, 'DLL 冲突'):
            reuse._bind_dlls(dlls, {'bin/libcrypto-3-x64.dll': b'other'})

    def test_extra_or_missing_zip_member(self):
        file = self.out / 'a.zip'
        windows._zip(file, {'valid': b'ok'})
        for names in (set(), {'valid', 'missing'}):
            with self.assertRaises(ValueError):
                reuse._archive(file.read_bytes(), names, windows_zip=True)

    def test_forbidden_tar_members(self):
        for name, kind in [('../escape', tarfile.REGTYPE), ('safe', tarfile.SYMTYPE)]:
            output = io.BytesIO()
            with tarfile.open(fileobj=output, mode='w:gz') as archive:
                member = tarfile.TarInfo(name)
                member.type = kind
                member.size = 1
                archive.addfile(member, io.BytesIO(b'x'))
            with self.assertRaises(ValueError):
                reuse._archive(output.getvalue(), {'safe'})

    def test_version_mismatch(self):
        row = p.loads((self.root / 'win-x64/versions.json').read_bytes())['tools'][0]
        files = windows._files(self.root / reuse.WIN, row)
        with self.assertRaises(ValueError):
            reuse._previous(files, reuse.WIN, dict(row, version='2.0.0'))


if __name__ == '__main__':
    unittest.main()
