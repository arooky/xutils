"""差量打包黑盒回归：原ZIP复用、真实身份升级及拒绝变化材料。"""
import copy
import importlib.util
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

sys.dont_write_bytecode = True
SCRIPTS = Path(__file__).parents[1]
spec = importlib.util.spec_from_file_location('package', SCRIPTS / 'release-package.py')
p = importlib.util.module_from_spec(spec)
spec.loader.exec_module(p)
consumer_spec = importlib.util.spec_from_file_location('consumer', SCRIPTS / 'consume-distribution.py')
consumer = importlib.util.module_from_spec(consumer_spec)
consumer_spec.loader.exec_module(consumer)


def fake_binary(platform):
    import struct
    if platform == 'win-x64':
        data = bytearray(128)
        data[:2] = b'MZ'
        struct.pack_into('<I', data, 60, 80)
        data[80:86] = b'PE\0\0\x64\x86'
        return bytes(data)
    return b'\x7fELF\x02\x01' + b'\0' * 12 + b'\x3e\0' + b'\0' * 50


class DeltaPackaging(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.materials = self.root / 'materials'
        self.materials.mkdir()
        self.license = self.root / 'LICENSE'
        self.license.write_bytes(b'fixture license\n')
        self.rows = []
        self.history = []
        for i in range(30):
            for platform in ['win-x64', 'linux-x64']:
                binary = self.root / ('binary-' + str(i) + '-' + platform)
                binary.write_bytes(fake_binary(platform))
                row = dict(tool='tool' + str(i), version='0.2.0', platform=platform, sourceCommit='a' * 40, tag='tool' + str(i) + '-v0.2.0', tagCommit='b' * 40, artifactSha256=p.sha(binary.read_bytes()), binary=str(binary), thirdParty=[], embeddedBuildPaths={'count': 0}, sourceProof={}, dependencies={'imports': []} if platform == 'win-x64' else {'needed': [], 'static': True})
                self.rows.append(row)
                if i < 3:
                    older = copy.deepcopy(row)
                    older.update(version='0.1.0', tag='tool' + str(i) + '-v0.1.0')
                    self.history.append(older)
        self.input = self.root / 'input.json'
        self.input.write_bytes(p.encoded(dict(artifacts=self.rows, historical=self.history)))
        self.base = self.root / 'base'
        self.run_build(self.base)

    def run_build(self, output, *, base=None, expected=0):
        args = [sys.executable, '-B', str(SCRIPTS / 'build-distribution.py'), '--inputs', str(self.input), '--materials', str(self.materials), '--license', str(self.license), '--output', str(output)]
        if base:
            args += ['--base-bundle', str(base)]
        result = subprocess.run(args, capture_output=True)
        self.assertEqual(result.returncode, expected, result.stderr.decode('utf-8', 'replace'))

    def test_unchanged_zip_bytes_reused(self):
        output = self.root / 'unchanged'
        self.run_build(output, base=self.base)
        index = p.verify_bundle(output)
        self.assertEqual(index['delta'], dict(rebuiltPackages=0, reusedPackages=66, previousPackages=0))
        for row in index['artifacts']:
            self.assertEqual((self.base / row['package']).read_bytes(), (output / row['package']).read_bytes())

    def test_changed_product_has_old_pair_and_other_zip_bytes_unchanged(self):
        rows = copy.deepcopy(self.rows)
        for row in rows:
            if row['tool'] == 'tool9':
                row.update(version='0.3.0', tag='tool9-v0.3.0', sourceCommit='c' * 40, tagCommit='d' * 40)
        self.input.write_bytes(p.encoded(dict(artifacts=rows, historical=self.history)))
        output = self.root / 'changed'
        self.run_build(output, base=self.base)
        index = p.verify_bundle(output)
        self.assertEqual(index['delta'], dict(rebuiltPackages=2, reusedPackages=64, previousPackages=2))
        delta = p.loads((output / 'delta-upgrades.json').read_bytes())
        for pair in delta['upgrades']:
            old = pair['previous']
            self.assertIn(old['package'], index['companions'])
            p.read_package(output / old['package'], expected_tool='tool9', expected_version='0.2.0', expected_hash=old['sha256'])
            self.assertEqual((self.base / ('packages/' + Path(old['package']).name)).read_bytes(), (output / old['package']).read_bytes())

    def test_license_change_cannot_silently_reuse(self):
        self.license.write_bytes(b'changed\n')
        self.run_build(self.root / 'bad-license', base=self.base, expected=1)

    def test_dependency_change_cannot_silently_reuse(self):
        self.rows[0]['dependencies']['newDeclaration'] = True
        self.input.write_bytes(p.encoded(dict(artifacts=self.rows, historical=self.history)))
        self.run_build(self.root / 'bad-dependency', base=self.base, expected=1)

    def test_bad_original_binary_hash_rejected(self):
        Path(self.rows[0]['binary']).write_bytes(b'changed')
        self.run_build(self.root / 'bad-binary', base=self.base, expected=1)

    def test_damaged_base_rejected_before_copy(self):
        row = p.loads((self.base / 'index.json').read_bytes())['artifacts'][0]
        (self.base / row['package']).write_bytes(b'damaged')
        output = self.root / 'bad-base'
        self.run_build(output, base=self.base, expected=1)
        self.assertFalse(output.exists())

    def test_overlapping_historical_and_delta_keep_both_real_transactions(self):
        rows = copy.deepcopy(self.rows)
        for row in rows:
            if row['tool'] == 'tool0':
                row.update(version='0.3.0', tag='tool0-v0.3.0', sourceCommit='c' * 40, tagCommit='d' * 40)
        self.input.write_bytes(p.encoded(dict(artifacts=rows, historical=self.history)))
        output = self.root / 'overlap'
        self.run_build(output, base=self.base)
        current = next(x for x in p.verify_bundle(output)['artifacts'] if x['tool'] == 'tool0' and x['platform'] == p.SYSTEM and not x['historical'])
        historic = next(x for x in p.loads((output / 'index.json').read_bytes())['artifacts'] if x['tool'] == 'tool0' and x['platform'] == p.SYSTEM and x['historical'])
        delta = next(x['previous'] for x in p.loads((output / 'delta-upgrades.json').read_bytes())['upgrades'] if x['platform'] == p.SYSTEM)
        work = self.root / 'overlap-consumer'
        work.mkdir()
        completed = []
        for plan in consumer.upgrade_plan(work, [(historic, current)], [(delta, current)]):
            private, old = plan['private'], plan['old']
            p.initialize(private)
            user = private / '用户文件.txt'
            user.write_text('两个不同旧版均须保留', encoding='utf-8')
            p.install(output / old['package'], private, tool='tool0', version=old['version'], package_hash=old['sha256'])
            p.install(output / current['package'], private, tool='tool0', version=current['version'], package_hash=current['sha256'])
            p.rollback(private, 'tool0')
            self.assertEqual(p.current(private, 'tool0')['version'], old['version'])
            self.assertEqual(user.read_text(encoding='utf-8'), '两个不同旧版均须保留')
            completed.append((plan['kind'], old['version']))
        self.assertEqual(completed, [('historical', '0.1.0'), ('delta', '0.2.0')])


if __name__ == '__main__':
    unittest.main(verbosity=2)
