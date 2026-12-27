"""本机管理契约。真实消费另加 --bundle <可信完整离线目录>。"""
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import tomllib
import unittest

sys.dont_write_bytecode = True
ENTRY = Path(__file__).resolve().parents[1]/'xutils-local.py'
spec = importlib.util.spec_from_file_location('setup_fixtures', ENTRY.parent/'tests/release-setup.Tests.py')
fixture = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixture)
pkg = fixture.p
with (ENTRY.parents[1]/'distribution.toml').open('rb') as stream:
    TOOLS = {tool for group in tomllib.load(stream)['tools'].values() for tool in group}


class Contract(unittest.TestCase):
    def setUp(self):
        self.fixture = fixture.SetupContract()
        self.addCleanup(self.fixture.doCleanups)
        self.fixture.setUp()
        self.root = self.fixture.root
        self.bundle = self.fixture.bundle
        self.flat = self.fixture.base/'平铺 bin'
        self.flat.mkdir()
        self.path = self.flat
        self.fixture.rows.clear()
        self.fixture.add_package('0.9.0', tool='pathx')
        self.fixture.finish()

    def cli(self, *args, code=0, machine=True):
        argv = [sys.executable, '-B', str(ENTRY), *map(str, args), '--root', str(self.root)]
        if machine:
            argv.append('--json')
        result = subprocess.run(argv, cwd=self.flat.parent, capture_output=True, timeout=120,
                                env=dict(os.environ, PATH=str(self.path), PYTHONUTF8='1'))
        stdout, stderr = result.stdout.decode('utf-8'), result.stderr.decode('utf-8')
        self.assertEqual(result.returncode, code, (stdout, stderr))
        if code:
            self.assertFalse(stdout)
            self.assertTrue(stderr)
            self.assertNotIn('Traceback', stderr)
            return stderr
        self.assertFalse(stderr)
        return json.loads(stdout)['tools'] if machine else stdout

    def update(self, *extra, code=0):
        return self.cli('update', '--tool', 'pathx', '--bundle', self.bundle, *extra, code=code)

    def test_status_and_scope(self):
        self.assertIn('受管 未安装', self.cli('status', '--tool', 'pathx', machine=False))
        rows = self.cli('status', '--all')
        self.assertEqual([row['tool'] for row in rows], sorted(TOOLS))
        self.assertNotIn('treex', [r['tool'] for r in rows])
        for args in [('status', '--tool', 'treex'), ('status', '--tool', '../pathx'),
                     ('update', '--bundle', self.bundle), ('rollback',), ('check',),
                     ('status', '--bundle', self.bundle), ('update', '--all', '--tool', 'pathx')]:
            self.cli(*args, code=2)
        self.cli('update', '--bundle', self.bundle, '--all', code=1)
        self.assertFalse(self.root.exists())

    def test_offline_status_without_version_auditor(self):
        folder = self.flat.parent/'scripts'
        folder.mkdir()
        for name in ('xutils-local.py', 'release-package.py'):
            shutil.copyfile(ENTRY.parent/name, folder/name)
        (folder.parent/'distribution.toml').write_text('[tools.test]\nnewtool="New"\n')
        result = subprocess.run([sys.executable, '-B', folder/ENTRY.name, 'status', '--root', self.root,
                                 '--all', '--json'], capture_output=True, check=True, timeout=15)
        self.assertEqual([row['tool'] for row in json.loads(result.stdout)['tools']], ['newtool'])

    def test_dry_run_and_real_upgrade(self):
        check = self.cli('check', '--tool', 'pathx', '--bundle', self.bundle)
        self.assertEqual(check, self.update('--dry-run'))
        self.assertEqual(check[0]['action'], 'install')
        self.assertFalse(self.root.exists())
        first = self.update()[0]
        self.assertFalse(first['previous'])
        self.assertFalse(self.update()[0]['changed'])
        before = self.fixture.snapshot()
        self.cli('rollback', '--tool', 'pathx', code=1)
        self.fixture.rows.clear()
        self.fixture.add_package('0.10.0', tool='pathx')
        self.fixture.finish()
        self.assertEqual(self.update('--dry-run')[0]['action'], 'update')
        self.assertEqual(before, self.fixture.snapshot())
        latest = self.update()[0]
        self.assertEqual((latest['managed'], latest['previous']), ('0.10.0', '0.9.0'))
        self.assertEqual(self.cli('rollback', '--tool', 'pathx', '--dry-run')[0]['managed'], '0.10.0')
        restored = self.cli('rollback', '--tool', 'pathx')[0]
        self.assertEqual((restored['managed'], restored['previous']), ('0.9.0', '0.10.0'))

    def test_reject_flat_root_and_untrusted_path(self):
        poison = self.flat/('pathx.cmd' if os.name == 'nt' else 'pathx')
        marker = self.flat.parent/'executed'
        data = b'@echo bad>executed\n' if os.name == 'nt' else b'#!/bin/sh\necho bad > executed\n'
        poison.write_bytes(data)
        poison.chmod(0o755)
        installed = self.update()[0]
        self.assertEqual(installed['lookup']['source'], 'external')
        self.assertIsNone(installed['lookup']['version'])
        self.path = Path(installed['executable']).parent
        self.assertEqual(self.cli('status', '--tool', 'pathx')[0]['lookup']['source'], 'managed')
        self.root = self.flat
        self.update(code=1)
        self.assertEqual(list(self.flat.iterdir()), [poison])
        self.assertEqual(poison.read_bytes(), data)
        self.assertFalse(marker.exists())

    def test_corruption_and_lock(self):
        first = self.update()[0]
        lock = self.root/'.install.lock'
        lock.write_bytes(b'1')
        self.update(code=1)
        self.assertEqual(lock.read_bytes(), b'1')
        lock.unlink()
        path = Path(first['executable'])
        path.write_bytes(b'changed')
        self.cli('status', '--tool', 'pathx', code=1)
        self.update(code=1)
        self.assertEqual(path.read_bytes(), b'changed')

    def test_downgrade_bundle_damage_and_foreign_files(self):
        self.update()
        keep = self.root/'user.txt'
        keep.write_bytes(b'keep')
        self.fixture.rows.clear()
        row = self.fixture.add_package('0.8.0', tool='pathx')
        self.fixture.finish()
        before = self.fixture.snapshot()
        self.assertEqual(self.cli('check', '--bundle', self.bundle, '--tool', 'pathx')[0]['action'], 'newer')
        self.update(code=1)
        (self.bundle/row['package']).write_bytes(b'damaged')
        self.update('--dry-run', code=1)
        self.update(code=1)
        self.assertEqual(before, self.fixture.snapshot())

    def test_same_version_wrong_package(self):
        self.update()
        before = self.fixture.snapshot()
        (self.bundle/self.fixture.rows[0]['package']).unlink()
        self.fixture.rows.clear()
        self.fixture.add_package('0.9.0', tool='pathx', dependencies={'different': True})
        self.fixture.finish()
        self.assertEqual(self.cli('check', '--bundle', self.bundle, '--tool', 'pathx')[0]['action'], 'conflict')
        self.update(code=1)
        self.assertEqual(before, self.fixture.snapshot())

    def test_path_copy_is_external(self):
        first = self.update()[0]
        exe = Path(first['executable'])
        shutil.copy2(exe, self.flat/exe.name)
        found = self.cli('status', '--tool', 'pathx')[0]['lookup']
        self.assertEqual((found['source'], found['version']), ('external', '0.9.0'))


class RealBundle(unittest.TestCase):
    cli = Contract.cli

    def test_install_and_rollback(self):
        with tempfile.TemporaryDirectory(prefix='xutils-local-') as tmp:
            self.root = Path(tmp)/'私有 根'
            self.flat = self.path = Path(tmp)/'flat'
            self.flat.mkdir()
            bundle = Path(sys.argv[2]).resolve()
            index = pkg.verify_bundle(bundle)
            native = [r for r in index['artifacts'] if r['platform'] == pkg.SYSTEM]
            current = {r['tool'] for r in native if not r['historical']}
            self.assertEqual(current, TOOLS)
            previous = {}
            pkg.initialize(self.root)
            for target in native:
                tool = target['tool']
                if not target['historical'] or tool not in current:
                    continue
                pkg.install(bundle/target['package'], self.root, tool=tool, version=target['version'],
                            package_hash=target['sha256'])
                before = previous[tool] = pkg.current(self.root, tool)
                exe = Path(before['executable'])
                shutil.copy2(exe, self.flat/exe.name)
            args = ['update', '--bundle', bundle, '--all']
            plan = self.cli(*args, '--dry-run')
            self.assertEqual({r['tool'] for r in plan if r['action'] == 'install'}, current - previous.keys())
            self.assertEqual({r['tool'] for r in plan if r['action'] == 'update'}, previous.keys())
            self.assertEqual(len(list((self.root/'state').iterdir())), len(previous))
            result = self.cli(*args)
            self.assertEqual({r['tool'] for r in result}, current)
            self.assertTrue(all(r['changed'] and r['managed'] == r['candidate'] for r in result))
            if not previous:
                self.assertFalse(any(r['changed'] for r in self.cli(*args)))
                return
            for row in result:
                if row['tool'] in previous:
                    self.assertEqual(row['lookup']['source'], 'external')
                    self.assertEqual(row['lookup']['version'], previous[row['tool']]['version'])
                    self.assertNotEqual(row['managed'], row['lookup']['version'])
            restored = self.cli('rollback', '--all')
            self.assertEqual({r['tool'] for r in restored if r['changed']}, previous.keys())
            for tool, before in previous.items():
                self.assertEqual(pkg.current(self.root, tool)['current'], before['current'])


if __name__ == '__main__':
    suite = unittest.defaultTestLoader.loadTestsFromTestCase(Contract)
    if len(sys.argv) == 3 and sys.argv[1] == '--bundle':
        suite.addTests(unittest.defaultTestLoader.loadTestsFromTestCase(RealBundle))
    elif len(sys.argv) > 1:
        raise SystemExit('用法：python scripts/tests/xutils-local.Tests.py [--bundle 可信完整离线目录]')
    sys.exit(0 if unittest.TextTestRunner(verbosity=2).run(suite).wasSuccessful() else 1)
