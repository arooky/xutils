"""准备器的合成边界回归；真实SDK/审计和双平台产品验收另行执行。"""
import hashlib
import importlib.util
import io
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile
import tempfile
import time
import unittest
from unittest.mock import patch
import zipfile

sys.dont_write_bytecode = True
ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location('toolchain', ROOT/'scripts/dotnet-toolchain.py')
m = importlib.util.module_from_spec(spec)
spec.loader.exec_module(m)


class StrategyTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(prefix='xutils-t06-contract-')
        self.base = Path(self.tmp.name)
        self.ctx = m.Context(ROOT, self.base/'work')

    def tearDown(self):
        receipt = self.ctx.root/'temporary-directory.json'
        if receipt.exists():
            temp = Path(m.read(receipt)['path'])
            assert m.read(temp/m.MARKER) == dict(format=1, workRoot=str(self.ctx.root))
            shutil.rmtree(temp)
        self.tmp.cleanup()

    def initialize(self):
        with self.ctx.exclusive(initialize=True):
            pass

    def fake_sdk(self):
        self.initialize()
        self.ctx.sdk.mkdir()
        self.ctx.exe.write_bytes('测试占位，不作为实际SDK执行'.encode())
        m.save(self.ctx.root/'sdk-files.json', dict(policy=self.ctx.policy['fingerprint'], files=m.tree_manifest(self.ctx.sdk)))

    def test_policy_matches_selector_runtime_and_stopped_ci(self):
        p = m.policy(ROOT)
        self.assertEqual(p['sdk'], '10.0.115')
        self.assertEqual(p['runtime'], '10.0.15')
        self.assertIn("dotnet-version: '"+p['sdk']+"'", (ROOT/'.github/actions/toolchain/action.yml').read_text(encoding='utf-8'))

    def test_unknown_nonempty_directory_rejected(self):
        self.ctx.root.mkdir()
        (self.ctx.root/'user.txt').write_text('保留')
        with self.assertRaisesRegex(ValueError, '接管'):
            self.initialize()
        self.assertEqual((self.ctx.root/'user.txt').read_text(), '保留')

    def test_existing_identity_can_be_reused(self):
        self.initialize()
        before = (self.ctx.root/m.MARKER).read_bytes()
        self.initialize()
        self.assertEqual(before, (self.ctx.root/m.MARKER).read_bytes())

    def test_mismatched_identity_rejected(self):
        self.initialize()
        (self.ctx.root/m.MARKER).write_text('{}')
        with self.assertRaisesRegex(ValueError, '身份'):
            self.initialize()

    def test_busy_lock_not_stolen(self):
        self.initialize()
        (self.ctx.root/'operation.lock').write_text('仍在执行')
        with self.assertRaisesRegex(ValueError, '正在使用'):
            self.initialize()
        self.assertEqual((self.ctx.root/'operation.lock').read_text(), '仍在执行')

    def test_failure_releases_owned_lock(self):
        with self.assertRaisesRegex(ValueError, '合成失败'):
            with self.ctx.exclusive(initialize=True):
                raise ValueError('合成失败')
        self.assertFalse((self.ctx.root/'operation.lock').exists())

    def test_root_link_rejected(self):
        target = self.base/'outside';target.mkdir()
        self.ctx.root.symlink_to(target, target_is_directory=True)
        with self.assertRaisesRegex(ValueError, '链接'):
            self.initialize()
        self.assertFalse((target/m.MARKER).exists())

    def test_nested_cache_link_rejected(self):
        self.initialize()
        target = self.base/'outside';target.mkdir()
        (self.ctx.root/'packages').rmdir()
        (self.ctx.root/'packages').symlink_to(target, target_is_directory=True)
        with self.assertRaisesRegex(ValueError, '链接'):
            self.initialize()
        self.assertEqual(list(target.iterdir()), [])

    def test_sdk_complete_files_verified(self):
        self.fake_sdk()
        m.verify_sdk(self.ctx)

    def test_sdk_corruption_rejected_before_execution(self):
        self.fake_sdk();self.ctx.exe.write_bytes('已损坏'.encode())
        with self.assertRaisesRegex(ValueError, '完整性'):
            m.verify_sdk(self.ctx)

    def test_sdk_added_file_rejected(self):
        self.fake_sdk();(self.ctx.sdk/'unexpected.dll').write_bytes('新增'.encode())
        with self.assertRaisesRegex(ValueError, '完整性'):
            m.verify_sdk(self.ctx)

    def test_incomplete_sdk_rejected(self):
        self.initialize();self.ctx.sdk.mkdir()
        with self.assertRaisesRegex(ValueError, '尚未完整'):
            m.verify_sdk(self.ctx)

    def test_prepare_reuses_verified_sdk_without_download(self):
        self.fake_sdk()
        with patch.object(m, 'download', side_effect=AssertionError('复用不应下载')):
            with self.ctx.exclusive():
                m.prepare(self.ctx)

    def test_repair_only_exact_package_preserves_neighbor(self):
        self.initialize()
        bad = self.ctx.root/'packages/example/1.0.0';bad.mkdir(parents=True)
        (bad/'bad.nupkg').write_bytes('坏'.encode())
        good = bad.parent/'1.0.1';good.mkdir();(good/'good').write_bytes('好'.encode())
        with self.ctx.exclusive():
            m.repair(self.ctx, package='Example', version='1.0.0')
        self.assertFalse(bad.exists());self.assertEqual((good/'good').read_bytes(), '好'.encode())
        self.assertEqual(len(list((self.ctx.root/'quarantine').iterdir())), 1)

    def test_package_path_traversal_rejected(self):
        self.initialize()
        for package, version in [('../user','1.0'),('ok','../1'),('/root','1'),('ok','C:')]:
            with self.subTest(package=package, version=version), self.assertRaises(ValueError):
                m.repair(self.ctx, package=package, version=version)

    def test_http_repair_quarantines_only_private_http(self):
        self.initialize()
        (self.ctx.root/'http/cache').write_bytes('缓存'.encode())
        with self.ctx.exclusive():
            m.repair(self.ctx, http=True)
        self.assertEqual(list((self.ctx.root/'http').iterdir()), [])
        self.assertTrue((self.ctx.root/'packages').exists())

    def test_zip_traversal_rejected(self):
        archive = self.base/'bad.zip'
        with zipfile.ZipFile(archive, 'w') as z:
            z.writestr('../escaped', '不能写出')
        with self.assertRaisesRegex(ValueError, '越界'):
            m.extract(archive, self.base/'stage')
        self.assertFalse((self.base/'escaped').exists())

    def test_tar_link_escape_rejected(self):
        archive = self.base/'bad.tar.gz'
        with tarfile.open(archive, 'w:gz') as t:
            info=tarfile.TarInfo('escape');info.type=tarfile.SYMTYPE;info.linkname='../outside'
            t.addfile(info)
        with self.assertRaises(tarfile.FilterError):
            m.extract(archive, self.base/'stage')

    def test_download_requires_https(self):
        with self.assertRaisesRegex(ValueError, 'HTTPS'):
            m.download('http://example.invalid/a.zip', self.base/'a.zip', '0'*128)

    def test_download_hash_failure_not_promoted(self):
        response = io.BytesIO('坏归档'.encode());response.url='https://example.invalid/a.zip'
        with patch.object(m, 'urlopen', return_value=response), self.assertRaisesRegex(ValueError, 'SHA512'):
            m.download(response.url, self.base/'a.zip', '0'*128)
        self.assertFalse((self.base/'a.zip').exists())
        self.assertEqual((self.base/'a.zip.partial').read_bytes(), '坏归档'.encode())

    def test_download_success_promotes_only_verified_bytes(self):
        response = io.BytesIO('合成归档'.encode());response.url='https://example.invalid/a.zip'
        expected = hashlib.sha512(response.getvalue()).hexdigest()
        with patch.object(m, 'urlopen', return_value=response):
            m.download(response.url, self.base/'a.zip', expected)
        self.assertEqual(m.digest(self.base/'a.zip','sha512'), expected)

    def test_child_environment_does_not_change_parent(self):
        self.initialize()
        before = dict(os.environ)
        env = self.ctx.environment()
        self.assertEqual(dict(os.environ), before)
        self.assertEqual(env['NuGetAudit'], 'true')
        self.assertEqual(env['DOTNET_GENERATE_ASPNET_CERTIFICATE'], 'false')
        self.assertEqual(env['DOTNET_ADD_GLOBAL_TOOLS_TO_PATH'], 'false')
        self.assertTrue(Path(env['NUGET_PACKAGES']).is_relative_to(self.ctx.root))
        self.assertFalse(Path(env['TEMP']).is_relative_to(ROOT))

    def test_persistent_sdk_operations_not_accepted(self):
        self.fake_sdk()
        with self.assertRaisesRegex(ValueError, '仅承接'):
            m.run(self.ctx, ['workload','install','anything'], 10)

    def test_timeout_returns_124_and_stops_child(self):
        self.fake_sdk()
        original = subprocess.Popen
        children = []
        def child(command, **options):
            if command[0] != str(self.ctx.exe):
                return original(command, **options)
            result = original([sys.executable, '-c', 'import time;time.sleep(60)'], **options)
            children.append(result)
            return result
        started = time.monotonic()
        with self.ctx.exclusive(), patch.object(m.subprocess, 'Popen', side_effect=child):
            self.assertEqual(m.run(self.ctx, ['--version'], 0.1), 124)
        self.assertLess(time.monotonic()-started, 10)
        self.assertIsNotNone(children[0].poll())
        records = [m.read(p) for p in (self.ctx.root/'logs').glob('*.json')]
        self.assertTrue(any(r.get('timedOut') for r in records))

    def test_output_forward_failure_not_success(self):
        self.fake_sdk()
        original = subprocess.Popen
        def child(command, **options):
            return original([sys.executable, '-c', 'print("evidence")'], **options)
        class Broken:
            @property
            def buffer(self): return self
            def write(self, value): raise OSError('合成输出失败')
        with self.ctx.exclusive(), patch.object(m.subprocess, 'Popen', side_effect=child), patch.object(m.sys, 'stdout', Broken()):
            self.assertEqual(m.run(self.ctx, ['--version'], 10), 1)
        record = m.read(next((self.ctx.root/'logs').glob('*.json')))
        self.assertTrue(record['outputErrors'])
        self.assertIn(b'evidence', (self.ctx.root/'logs'/record['stdout']).read_bytes())

    def test_policy_mismatch_rejected_even_with_python_optimized(self):
        copied = self.base/'source'
        copied.mkdir()
        for name in m.policy(ROOT)['inputs']:
            target = copied/name; target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(ROOT/name, target)
        selector = m.read(copied/'global.json'); selector['sdk']['rollForward'] = 'latestPatch'
        (copied/'global.json').write_text(json.dumps(selector), encoding='utf-8')
        result = subprocess.run([sys.executable, '-O', str(ROOT/'scripts/dotnet-toolchain.py'), '--repo', str(copied), '--work', str(self.base/'never-created'), 'prepare'], capture_output=True)
        self.assertNotEqual(result.returncode, 0)
        self.assertFalse((self.base/'never-created').exists())

    def test_repair_sdk_reuses_official_archive(self):
        self.fake_sdk()
        archive = self.ctx.root/'downloads/fake.zip'
        with zipfile.ZipFile(archive, 'w') as z:
            z.writestr(self.ctx.exe.name, '合成新SDK')
        self.ctx.policy['platforms'][self.ctx.rid] = dict(url='https://example.invalid/fake.zip', sha512=m.digest(archive, 'sha512'))
        version = subprocess.CompletedProcess([], 0, b'10.0.115\n', b'')
        with self.ctx.exclusive(), patch.object(m, 'download', side_effect=AssertionError('不得重复下载')), patch.object(m.subprocess, 'run', return_value=version):
            m.repair(self.ctx, sdk=True)
            m.verify_sdk(self.ctx)
        self.assertEqual(self.ctx.exe.read_text(), '合成新SDK')
        self.assertEqual(len(list((self.ctx.root/'quarantine').iterdir())), 2)

    def test_real_child_exit_and_raw_streams_preserved(self):
        self.fake_sdk()
        original = subprocess.Popen
        def child(command, **options):
            return original([sys.executable,'-c','import sys;sys.stdout.buffer.write(bytes([0,255]));sys.stderr.write("negative");sys.exit(7)'], **options)
        class Capture:
            def __init__(self): self.buffer = io.BytesIO()
        output, error = Capture(), Capture()
        with self.ctx.exclusive(), patch.object(m.subprocess, 'Popen', side_effect=child), patch.object(m.sys, 'stdout', output), patch.object(m.sys, 'stderr', error):
            self.assertEqual(m.run(self.ctx, ['--version'], 10), 7)
        self.assertEqual(output.buffer.getvalue(), bytes([0,255]))
        record = m.read(next((self.ctx.root/'logs').glob('*.json')))
        self.assertEqual(record['exitCode'], 7)
        self.assertEqual((self.ctx.root/'logs'/record['stdout']).read_bytes(), bytes([0,255]))
        self.assertEqual((self.ctx.root/'logs'/record['stderr']).read_bytes(), b'negative')


if __name__ == '__main__':
    unittest.main(verbosity=2)
