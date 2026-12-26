"""同版复用、异版跳过及错误原件隔离。只构造本地测试数据。"""
import io
from pathlib import Path
import shutil
import sys
import tarfile
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import Mock, patch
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
        self.config = dict(publisher='arooky', repo='arooky/xutils', site_url='https://example.invalid/xutils', license='MIT',
                           suite_version='2026.12.14', descriptions={'dnsx': 'DNS', 'logx': '日志'})
        self.names = reuse._names('dnsx', '1.0.0')
        self.payload(b'new')

    def payload(self, data, version='1.0.0'):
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
                rows.append(dict(tool=name, version=version, tag=name + '-v' + version, releaseKind='candidate',
                                 tagCommit='f' * 40, sourceCommit=p.sha(data)[:40], executable=exe,
                                 artifactSha256=p.sha(data), packageSha256='1' * 64))
            (base / 'versions.json').write_bytes(p.encoded(dict(format=1, platform=rid, tools=rows,
                                                               indexSha256='2' * 64)))

    def prior(self, *, corrupt_deb=False, depends=''):
        self.payload(b'old')
        win, deb = [self.site / n for n in self.names]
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
        deb.parent.mkdir(parents=True)
        # 用短字节区分新旧程序，直接指定旧包依赖，仍由 dpkg-deb 制包。
        with patch.object(linux, 'runtime_dependencies', return_value=depends):
            linux.deb(deb.parent, self.config, 'xutils-dnsx', '1.0.0-1', docs,
                      executable=b'wrong' if corrupt_deb else body)
        self.payload(b'new')
        return {n: p.sha((self.site / n).read_bytes()) for n in self.names}

    def restore(self, registry):
        reuse.restore(self.root, self.out, self.config, registry, lambda name, digest: (self.site / name).read_bytes())

    def registry(self, dnsx='1.0.0', logx='0.9.0', date='2026.12.13'):
        meta = f'apt/pool/main/x/xutils-all_{date}-1_all.deb'
        keys = [*reuse._names('dnsx', dnsx), *reuse._names('logx', logx), meta,
                f'downloads/xutils-all/{date}/windows-x64.zip']
        return dict(version=date, fingerprint='A' * 40, files={key: p.sha(key.encode()) for key in keys})

    @unittest.skipUnless(shutil.which('dpkg-deb'), '需要 dpkg-deb')
    def test_reuse_one_tool_in_both_suites(self):
        registry = self.prior(depends='libc6 (>= 2.39), libstdc++6 (>= 14)')
        release = self.registry()
        release['files'].update(registry)
        # dnsx 原样复用，logx 更新。两个渠道都从软件源读取受审原件。
        site = self.config['site_url'] + '/'
        keep = release['files'].keys() - registry.keys()
        objects = {site + name: name.encode() for name in keep}
        for name in self.names:
            objects[site + name] = (self.site / name).read_bytes()
        fetch = Mock(side_effect=lambda url, digest: objects[url])
        retained = reuse.prepare(self.root, self.out, self.config, release, fetch)
        self.assertCountEqual([call.args for call in fetch.call_args_list],
                              [(url, p.sha(data)) for url, data in objects.items()])
        self.assertEqual(retained, {key: release['files'][key] for key in keep})
        self.assertEqual({f.relative_to(self.root / 'retained').as_posix(): f.read_bytes()
                          for f in (self.root / 'retained').rglob('*') if f.is_file()},
                         {key: key.encode() for key in keep})
        self.assertFalse(any(self.out.iterdir()))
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
        self.assertEqual(bucket['architecture']['64bit']['url'], site + self.names[0])
        self.assertIn(digest.upper(), next((self.out / 'winget').rglob('*.dnsx.yaml')).read_text('utf8'))

    @unittest.skipUnless(shutil.which('dpkg-deb'), '需要 dpkg-deb')
    def test_rejects_reused_deb_above_runtime_baseline(self):
        registry = self.prior(depends='libc6 (>= 2.39), libstdc++6 (>= 15)')
        with self.assertRaisesRegex(ValueError, r'dnsx.*libstdc\+\+6.*Ubuntu 24\.04'):
            self.restore(registry)
        self.assertEqual((self.root / reuse.LINUX / 'bin/dnsx').read_bytes(), b'new')
        self.assertFalse((self.root / 'reused.json').exists())

    @unittest.skipUnless(shutil.which('dpkg-deb'), '需要 dpkg-deb')
    def test_same_version_license_set_changed(self):
        registry = self.prior()
        folder = self.root / reuse.WIN / 'materials/dnsx'
        (folder / 'licenses/go.txt').rename(folder / 'licenses/go-new.txt')
        manifest = folder / 'third-party.json'
        manifest.write_bytes(manifest.read_bytes().replace(b'licenses/go.txt', b'licenses/go-new.txt'))
        with self.assertRaisesRegex(ValueError, 'dnsx 1.0.0 的 win-x64 原件与本次材料不符'):
            self.restore(registry)
        self.assertEqual((self.root / reuse.WIN / 'bin/dnsx.exe').read_bytes(), b'new')
        self.assertFalse((self.root / 'reused.json').exists())

    def test_numeric_upgrade_fetches_only_replaced_packages(self):
        self.payload(b'new', version='1.10.0')
        registry = self.registry(dnsx='1.9.0', date='2026.9.30')
        fetch = Mock(side_effect=lambda url, digest: url.removeprefix(self.config['site_url'] + '/').encode())
        retained = reuse.prepare(self.root, self.out, self.config, registry, fetch)
        self.assertEqual(retained, registry['files'])
        self.assertEqual(fetch.call_count, 6)
        self.assertFalse((self.root / 'reused.json').exists())

    def test_invalid_history_rejected_before_fetch(self):
        valid = self.registry()
        files = valid['files']
        missing = {k: v for k, v in files.items() if k != self.names[1]}
        invalid = [
            None, files, dict(valid, extra=None), dict(valid, fingerprint='a' * 40),
            dict(valid, files={**files, self.names[0]: 'bad'}),
            dict(valid, files=missing), dict(valid, files={**files, 'downloads/xutils-all/2026.12.12/windows-x64.zip': '0'*64}),
            dict(valid, files={**missing, 'apt/pool/main/x/xutils-logx_0.8.0-1_amd64.deb': '0'*64}),
            dict(valid, files={**missing, 'downloads/dnsx/1.1.0/linux-x64.tar.gz': '0'*64}),
            dict(valid, files={**missing, 'downloads/dnsx/../linux-x64.tar.gz': '0'*64}),
            dict(valid, files={**missing, 'downloads/../bad': '0'*64}),
            self.registry(date='2026.12.14'), self.registry(date='2027.1.1'),
            self.registry(date='2026.2.29'), self.registry(date='2026.01.1'), self.registry(date='2026.12345678901.1'),
            self.registry(dnsx='1.10.0'),
        ]
        self.payload(b'new', version='1.9.0')
        fetch = Mock()
        for i, item in enumerate(invalid):
            with self.subTest(i=i), self.assertRaises(ValueError):
                reuse.prepare(self.root, self.out, self.config, item, fetch)
        fetch.assert_not_called()
        self.assertFalse((self.root / 'retained').exists())

    def test_disagreement_and_corrupt_retention_never_replace_payload(self):
        registry = self.registry()
        index = self.root / reuse.LINUX / 'versions.json'
        doc = p.loads(index.read_bytes())
        doc['tools'][1]['version'] = '0.8.0'
        index.write_bytes(p.encoded(doc))
        fetch = Mock()
        with self.assertRaisesRegex(ValueError, '双端'):
            reuse.prepare(self.root, self.out, self.config, registry, fetch)
        fetch.assert_not_called()
        self.payload(b'new')
        with self.assertRaisesRegex(ValueError, '摘要'):
            reuse.prepare(self.root, self.out, self.config, registry, lambda url, digest: b'wrong')
        self.assertFalse((self.root / 'retained').exists())
        self.assertFalse((self.root / 'reused').exists())
        self.assertEqual((self.root / 'win-x64/bin/dnsx.exe').read_bytes(), b'new')

    @unittest.skipUnless(shutil.which('dpkg-deb'), '需要 dpkg-deb')
    def test_deb_disagreement_does_not_modify_payload(self):
        with self.assertRaisesRegex(ValueError, '来源、身份或程序摘要'):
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
