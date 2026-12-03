"""简化安装入口的真实子进程正负对照；合成实物不冒充30工具消费。"""
import importlib.util
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import tempfile
import unittest
import zipfile

sys.dont_write_bytecode = True
SOURCE = Path(__file__).resolve().parents[1]/'release-package.py'
spec = importlib.util.spec_from_file_location('package', SOURCE)
p = importlib.util.module_from_spec(spec)
spec.loader.exec_module(p)


class SetupContract(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory(prefix='xutils-setup-')
        self.addCleanup(tmp.cleanup)
        self.base = Path(tmp.name)/'中文 空格'
        self.base.mkdir()
        self.bundle = self.base/'可信 分发'
        self.bundle.mkdir()
        self.entry = self.bundle/'release-package.py'
        shutil.copyfile(SOURCE, self.entry)
        self.root = self.base/'私有 安装'
        self.rows = []
        self.previous = []
        self.add_package('0.9.0')
        self.finish()

    def add_package(self, version, *, tool='testx', target=p.SYSTEM, historical=False,
                    directory=None, dependencies=None):
        executable = tool+('.exe' if target == 'win-x64' else '')
        if target == 'win-x64':
            binary = bytearray(128)
            binary[:2] = b'MZ'
            struct.pack_into('<I', binary, 60, 80)
            binary[80:86] = b'PE\0\0\x64\x86'
            binary = bytes(binary)
        else:
            binary = b'\x7fELF\x02\x01'+b'\0'*12+b'\x3e\0'+b'\0'*50
        binary += version.encode()
        meta = dict(format=2, tool=tool, version=version, platform=target, executable=executable,
                    sourceCommit='a'*40, tagCommit='b'*40, tag=tool+'-v'+version,
                    artifactSha256=p.sha(binary))
        proof = {k:meta[k] for k in ('tool', 'version', 'platform', 'sourceCommit', 'tag', 'tagCommit', 'artifactSha256')}
        proof['historicalUpgradeFixture'] = historical
        payload = {executable:binary, 'LICENSE':b'MIT', 'README.zh-CN.md':'中文说明'.encode(),
                   'provenance.json':p.encoded(proof), 'dependencies.json':p.encoded(dependencies or {}),
                   'third-party.json':b'[]'}
        directory = directory or ('historical-upgrade-fixtures' if historical else 'packages')
        name = f'{directory}/{tool}-{version}-{target}.zip'
        path = self.bundle/name
        path.parent.mkdir(exist_ok=True)
        digest = p.build(meta, payload, path)
        row = {k:meta[k] for k in ('tool', 'version', 'platform', 'sourceCommit', 'tag', 'tagCommit', 'artifactSha256')}
        row.update(package=name, sha256=digest, historical=historical)
        (self.previous if directory == 'previous-packages' else self.rows).append(row)
        return row

    def finish(self):
        companions = {'release-package.py':p.sha(self.entry.read_bytes())}
        if self.previous:
            delta = dict(format=1, upgrades=[], retainedPrevious=self.previous)
            (self.bundle/'delta-upgrades.json').write_bytes(p.encoded(delta))
            companions['delta-upgrades.json'] = p.sha((self.bundle/'delta-upgrades.json').read_bytes())
            companions.update({row['package']:row['sha256'] for row in self.previous})
        self.index = dict(format=1, artifacts=self.rows, verifierSha256=companions['release-package.py'],
                          currentPackages=sum(x.get('historical') is False for x in self.rows),
                          historicalFixtures=sum(x.get('historical') is True for x in self.rows),
                          companions=companions)
        self.write_index()

    def write_index(self):
        (self.bundle/'index.json').write_bytes(p.encoded(self.index))
        sums = {row['package']:row['sha256'] for row in self.rows}
        sums.update(self.index['companions'])
        sums['index.json'] = p.sha((self.bundle/'index.json').read_bytes())
        (self.bundle/'SHA256SUMS').write_text(''.join(f'{digest}  {name}\n' for name, digest in sums.items()), encoding='utf-8')

    def cli(self, expected, *args, host=None):
        argv = [sys.executable, '-B', str(self.entry), *map(str, args)]
        if host:
            # 仅测试子进程替换平台探测；生产命令没有覆盖本机平台的开关/环境变量。
            code = ('import platform,runpy,sys; '
                    f'platform.system=lambda:{host[0]!r}; platform.machine=lambda:{host[1]!r}; '
                    'sys.argv=sys.argv[1:]; runpy.run_path(sys.argv[0],run_name="__main__")')
            argv = [sys.executable, '-B', '-c', code, str(self.entry), *map(str, args)]
        result = subprocess.run(argv, cwd=self.base, capture_output=True, timeout=30,
                                env=dict(os.environ, PYTHONUTF8='1', PYTHONDONTWRITEBYTECODE='1'))
        self.assertEqual(result.returncode, expected, (result.stdout, result.stderr))
        self.assertNotIn(b'Traceback', result.stderr)
        if expected:
            self.assertEqual(result.stdout, b'')
            self.assertTrue(result.stderr)
            return result
        self.assertEqual(result.stderr, b'')
        return json.loads(result.stdout)

    def setup(self, expected=0, *, tool='testx', root=None, host=None):
        return self.cli(expected, 'setup', '--bundle', self.bundle, '--tool', tool,
                        '--root', self.root if root is None else root, host=host)

    def status(self):
        return self.cli(0, 'status', '--root', self.root, '--tool', 'testx')

    def snapshot(self):
        return {x.relative_to(self.root).as_posix():p.sha(x.read_bytes())
                for x in self.root.rglob('*') if x.is_file()}

    def upgrade_bundle(self, dependencies=None):
        self.rows.clear()
        self.add_package('0.10.0', dependencies=dependencies)
        self.finish()

    def rewrite_package(self, row, change):
        path = self.bundle/row['package']
        with zipfile.ZipFile(path) as archive:
            values = [(i, archive.read(i)) for i in archive.infolist()]
        with zipfile.ZipFile(path, 'w') as archive:
            for info, data in change(values):
                archive.writestr(info, data)
        row['sha256'] = p.sha(path.read_bytes())
        self.write_index()

    def test_first_install_and_help_examples(self):
        result = self.setup()
        self.assertEqual(result['version'], '0.9.0')
        self.assertEqual(result['platform'], p.SYSTEM)
        self.assertEqual(result['previous'], None)
        self.assertTrue(Path(result['executable']).is_file())
        self.assertEqual(self.status()['executable'], result['executable'])
        help_result = subprocess.run([sys.executable, str(self.entry), '--help'], capture_output=True, check=True)
        self.assertIn(b'setup --bundle . --tool whichx --root', help_result.stdout)
        self.assertIn(b'status --root', help_result.stdout)

    def test_repeat_is_idempotent(self):
        one = self.setup()
        before = self.snapshot()
        self.assertEqual(one, self.setup())
        self.assertEqual(before, self.snapshot())

    def test_numeric_upgrade_status_and_rollback(self):
        one = self.setup()
        (self.root/'用户文件.txt').write_text('保留', encoding='utf-8')
        self.upgrade_bundle()
        two = self.setup()
        self.assertEqual(two['version'], '0.10.0')
        self.assertEqual(two['previous'], one['current'])
        self.cli(0, 'rollback', '--root', self.root, '--tool', 'testx')
        self.assertEqual(self.status()['executable'], one['executable'])
        self.assertEqual((self.root/'用户文件.txt').read_text(encoding='utf-8'), '保留')
        self.assertEqual(self.setup()['version'], '0.10.0')

    def test_first_install_cannot_rollback(self):
        self.setup()
        before = self.snapshot()
        self.cli(1, 'rollback', '--root', self.root, '--tool', 'testx')
        self.assertEqual(before, self.snapshot())

    def test_historical_previous_and_loose_newer_are_never_current(self):
        self.upgrade_bundle()
        self.add_package('0.9.0', directory='previous-packages')
        self.add_package('99.0.0', historical=True)
        (self.bundle/'packages/testx-999.0.0.zip').write_bytes('任意目录文件不参与推荐'.encode())
        self.finish()
        self.assertEqual(self.setup()['version'], '0.10.0')

    def test_previous_false_identity_cannot_enter_artifacts(self):
        old = self.add_package('0.8.0', directory='previous-packages')
        self.rows[:] = [old]
        self.previous.clear()
        self.finish()
        self.setup(1)
        self.assertFalse(self.root.exists())

    def test_historical_path_cannot_claim_current(self):
        self.rows.clear()
        row = self.add_package('0.8.0', historical=True)
        row['historical'] = False
        self.finish()
        self.setup(1)
        self.assertFalse(self.root.exists())

    def test_historical_provenance_cannot_claim_current(self):
        self.rows.clear()
        row = self.add_package('0.8.0', historical=True, directory='packages')
        row['historical'] = False
        self.finish()
        self.setup(1)
        self.assertFalse(self.root.exists())

    def test_missing_tool_or_platform_cannot_fallback(self):
        self.setup(1, tool='absentx')
        self.assertFalse(self.root.exists())
        self.rows.clear()
        self.add_package('0.9.0', target='linux-x64' if p.SYSTEM == 'win-x64' else 'win-x64')
        self.finish()
        self.setup(1)
        self.assertFalse(self.root.exists())

    def test_historical_only_cannot_fallback(self):
        self.rows[0]['historical'] = True
        self.add_package('0.9.0', tool='otherx')
        self.finish()
        self.setup(1)
        self.assertFalse(self.root.exists())

    def test_duplicate_current_is_rejected(self):
        self.add_package('0.10.0')
        self.finish()
        self.setup(1)
        self.assertFalse(self.root.exists())

    def test_missing_explicit_historical_identity_is_rejected(self):
        self.rows[0].pop('historical')
        self.finish()
        self.setup(1)
        self.assertFalse(self.root.exists())

    def test_unsupported_hosts_fail_before_any_mutation(self):
        for host in [('Darwin', 'x86_64'), ('Windows', 'ARM64'), ('Linux', 'aarch64'), ('Linux', 'i686')]:
            with self.subTest(host=host):
                self.setup(1, host=host)
                self.assertFalse(self.root.exists())

    def test_bad_hash_keeps_installed_content(self):
        self.setup()
        before = self.snapshot()
        self.upgrade_bundle()
        self.rows[0]['sha256'] = '0'*64
        self.write_index()
        self.setup(1)
        self.assertEqual(before, self.snapshot())

    def test_bad_index_hash_does_not_create_root(self):
        with (self.bundle/'index.json').open('ab') as stream:
            stream.write(b'\n')
        self.setup(1)
        self.assertFalse(self.root.exists())

    def test_bad_zip_with_updated_hash_keeps_installed_content(self):
        self.setup()
        before = self.snapshot()
        self.upgrade_bundle()
        path = self.bundle/self.rows[0]['package']
        path.write_bytes('不是ZIP'.encode())
        self.rows[0]['sha256'] = p.sha(path.read_bytes())
        self.write_index()
        self.setup(1)
        self.assertEqual(before, self.snapshot())

    def test_missing_license_or_dependency_material_keeps_old(self):
        self.setup()
        before = self.snapshot()
        self.upgrade_bundle()
        row = self.rows[0]
        raw = (self.bundle/row['package']).read_bytes()
        for name in ('LICENSE', 'dependencies.json'):
            with self.subTest(name=name):
                (self.bundle/row['package']).write_bytes(raw)
                self.rewrite_package(row, lambda values:[(i,d) for i,d in values if i.filename != name])
                self.setup(1)
                self.assertEqual(before, self.snapshot())

    def test_missing_system_dependency_before_initialization_and_update(self):
        self.setup()
        before = self.snapshot()
        missing = {'imports':[{'library':'msvcp140-xutils-missing.dll'}]} if p.SYSTEM == 'win-x64' else {'needed':['lib-xutils-deliberately-absent.so']}
        self.upgrade_bundle(missing)
        self.setup(1)
        self.assertEqual(before, self.snapshot())
        fresh = self.base/'另一个新根'
        self.setup(1, root=fresh)
        self.assertFalse(fresh.exists())

    def test_existing_unowned_relative_and_missing_parent_rejected(self):
        self.root.mkdir()
        sentinel = self.root/'自有文件'
        sentinel.write_bytes('保留'.encode())
        self.setup(1)
        self.assertEqual(sentinel.read_bytes(), '保留'.encode())
        self.setup(1, root=Path('relative'))
        self.setup(1, root=self.base/'缺失父目录'/'new')
        self.assertFalse((self.base/'缺失父目录').exists())

    def test_busy_root_and_downgrade_keep_old(self):
        self.setup()
        old = self.rows[0]
        self.upgrade_bundle()
        lock = self.root/'.install.lock'
        lock.write_text(str(os.getpid()), encoding='ascii')
        before = self.snapshot()
        self.setup(1)
        self.assertEqual(before, self.snapshot())
        lock.unlink()
        self.setup()
        self.rows[:] = [old]
        self.finish()
        before = self.snapshot()
        self.setup(1)
        self.assertEqual(before, self.snapshot())

    def test_wrong_cli_arguments_report_usage(self):
        self.cli(2, 'setup', '--bundle', self.bundle, '--tool', 'testx')
        self.cli(2, 'setup', '--bundle', self.bundle, '--tool', 'testx', '--root', self.root, '--platform', p.SYSTEM)
        self.setup(1, tool='../testx')
        self.assertFalse(self.root.exists())

    def test_malformed_index_has_no_traceback(self):
        for key, value in [('format', True), ('currentPackages', True), ('artifacts', {}), ('companions', [])]:
            original = self.index[key]
            self.index[key] = value
            (self.bundle/'index.json').write_bytes(p.encoded(self.index))
            with self.subTest(key=key):
                self.setup(1)
                self.assertFalse(self.root.exists())
            self.index[key] = original


if __name__ == '__main__':
    unittest.main(verbosity=2)
