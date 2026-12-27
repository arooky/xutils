"""差量打包黑盒回归：原ZIP复用、真实身份升级及拒绝变化材料。"""
import copy
import importlib.util
import json
from pathlib import Path
import shutil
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


class ProbeIdentityTests(unittest.TestCase):
    def test_help_requires_text_and_success_without_timeout(self):
        valid = dict(exitCode=0, stdout=' \t用法\r\n')
        self.assertTrue(consumer.valid_help_probe(valid))
        for response in (dict(exitCode=0), valid | dict(stdout=None), valid | dict(stdout=''),
                         valid | dict(stdout='\t\r\n\u3000'), valid | dict(exitCode=False),
                         valid | dict(exitCode=1), valid | dict(timedOut=True)):
            with self.subTest(response=response):
                self.assertFalse(consumer.valid_help_probe(response))

    def test_error_probe_rejects_empty_or_whitespace_diagnostics(self):
        for field in ('code', 'message'):
            for value in ('', ' \t\r\n'):
                model = dict(tool='headx', version='0.1.0', ok=False,
                             error=dict(code='invalid_option', message='无效选项'))
                model['error'][field] = value
                with self.subTest(field=field, value=value):
                    self.assertFalse(consumer.valid_json_probe(
                        dict(exitCode=2, stdout=json.dumps(model)), 'headx', '0.1.0'))

    def test_success_probe_requires_successful_query_and_complete_identity(self):
        model = dict(tool='pathx', version='0.8.6', ok=True, error=None)
        valid = dict(exitCode=0, stdout=json.dumps(model))
        self.assertTrue(consumer.valid_json_probe(valid, 'pathx', '0.8.6'))
        cases = [valid | dict(exitCode=1), valid | dict(exitCode=False), valid | dict(timedOut=True),
                 valid | dict(stdout='[]'), valid | dict(stdout='invalid'),
                 valid | dict(stdout=json.dumps({k: v for k, v in model.items() if k != 'ok'})),
                 valid | dict(stdout=json.dumps({k: v for k, v in model.items() if k != 'error'}))]
        for change in [dict(tool='urlx'), dict(version='0.8.7'), dict(ok=False), dict(ok='true'),
                       dict(error={'code': 'failed', 'message': '失败'})]:
            cases.append(valid | dict(stdout=json.dumps(model | change)))
        for response in cases:
            with self.subTest(response=response):
                self.assertFalse(consumer.valid_json_probe(response, 'pathx', '0.8.6'))

    def test_intentionally_invalid_probe_requires_expected_error(self):
        for tool, code in [('whichx', 1), ('portcheck', 3), ('runx', 4), ('headx', 2)]:
            model = dict(tool=tool, version='0.1.0', ok=False,
                         error=dict(code='expected_error', message='固定输入触发的预期错误'))
            valid = dict(exitCode=code, stdout=json.dumps(model))
            with self.subTest(tool=tool):
                self.assertTrue(consumer.valid_json_probe(valid, tool, '0.1.0'))
                for actual_code in (0, 124, 5):
                    self.assertFalse(consumer.valid_json_probe(valid | dict(exitCode=actual_code), tool, '0.1.0'))
                for change in [dict(ok=True), dict(error=None), dict(error='failed'),
                               dict(error={'code': '', 'message': '错误'}), dict(error={'code': 'failed'})]:
                    self.assertFalse(consumer.valid_json_probe(
                        valid | dict(stdout=json.dumps(model | change)), tool, '0.1.0'))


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
        for i in range(10):
            for platform in ['win-x64', 'linux-x64']:
                binary = self.root / ('binary-' + str(i) + '-' + platform)
                binary.write_bytes(fake_binary(platform))
                row = dict(tool='tool' + str(i), version='0.2.0', platform=platform, sourceCommit='a' * 40, tag='tool' + str(i) + '-v0.2.0', tagCommit='b' * 40, artifactSha256=p.sha(binary.read_bytes()), binary=str(binary), thirdParty=[], embeddedBuildPaths={'count': 0}, sourceProof={}, dependencies={'imports': []} if platform == 'win-x64' else {'needed': [], 'static': True})
                if platform == 'linux-x64':
                    row['dependencies']['symbolVersions'] = []
                self.rows.append(row)
                if i < 2:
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

    def consumer_checks(self, *, full=False, different=False):
        manager = self.root / 'manager.py'
        shutil.copyfile(self.base / 'release-package.py', manager)
        if different:
            with manager.open('ab') as stream:
                stream.write(b'\n# test\n')
        pins = consumer.pin_inputs(p, self.base, manager)
        index = p.verify_bundle(self.base)
        calls = []

        def probe(exe, args, timeout):
            calls.append(args[2])
            result = subprocess.run([exe, *args], cwd=self.root, input=b'', capture_output=True, timeout=timeout)
            return dict(exitCode=result.returncode, stdout=result.stdout, stderr=result.stderr)

        checks = consumer.ManagerChecks(p, self.base, manager, index, pins, probe, full)
        return checks, calls

    def test_consumer_uses_archive_counts_for_single_platform(self):
        from unittest.mock import patch
        index = p.verify_bundle(self.base)
        verify = p.verify_bundle

        # 旧校验器的默认值对应整批双平台包，单平台包必须传入自己的数量。
        def old_verify(bundle, *, current=index['currentPackages'], historical=index['historicalFixtures']):
            return verify(bundle, current=current, historical=historical)

        rows = [row for row in index['artifacts'] if row['platform'] == p.SYSTEM]
        history = sum(row['historical'] for row in rows)
        index.update(artifacts=rows, currentPackages=len(rows) - history, historicalFixtures=history)
        self.write_index(self.base, index)
        with patch.object(p, 'verify_bundle', old_verify):
            self.assertEqual(consumer.verify_inputs(p, self.base, native_only=True), index)
            with self.assertRaisesRegex(ValueError, '各平台'):
                consumer.verify_inputs(p, self.base, native_only=False)
            index['currentPackages'] += 1
            self.write_index(self.base, index)
            with self.assertRaisesRegex(ValueError, '包数'):
                consumer.verify_inputs(p, self.base, native_only=True)

    def test_consumer_real_setup_install_and_rollback(self):
        checks, calls = self.consumer_checks()
        for row in checks.index['artifacts']:
            consumer.verify_artifact(p, self.base, row, check_current=True)
        root = self.root / 'private'
        for tool in ('tool0', 'tool1'):
            checks.apply(root, tool, 'initial')
            before = checks.run('status', root, tool)
            checks.apply(root, tool, 'idempotent')
            self.assertEqual(before, checks.run('status', root, tool))
        self.assertEqual(calls, ['setup', 'status', 'setup', 'status', 'install', 'status', 'install', 'status'])
        for group in ('historical', 'delta'):
            for tool in ('tool0', 'tool1'):
                old = next(x for x in checks.index['artifacts'] if x['tool'] == tool and
                           x['historical'] and x['platform'] == p.SYSTEM)
                private = self.root / (group + '-' + tool)
                p.initialize(private)
                p.install(self.base / old['package'], private, tool=tool, version=old['version'], package_hash=old['sha256'])
                checks.apply(private, tool, group)
                self.assertEqual(p.current(private, tool)['current'], checks.native[tool]['sha256'])
                checks.run('rollback', private, tool)
                self.assertEqual(p.current(private, tool)['current'], old['sha256'])
        self.assertEqual(calls[8:], ['setup', 'rollback'] * 3 + ['install', 'rollback'])
        checks.finish()
        self.assertEqual(checks.report['mode'], 'representative')
        self.assertEqual((checks.report['setupCalls'], checks.report['installCalls']), (5, 3))
        self.assertTrue(checks.report['finalBundleVerified'])

    def test_consumer_full_setup_and_legacy(self):
        for full, mode in [(True, 'full-requested'), (False, 'full-different-manager')]:
            checks, calls = self.consumer_checks(full=full, different=not full)
            for tool in ('tool0', 'tool1'):
                checks.apply(self.root / mode, tool, 'initial')
            checks.finish()
            self.assertEqual(calls, ['setup', 'setup'])
            self.assertEqual(checks.report['mode'], mode)
        for old in [dict(checks.index, format=0), dict(checks.index, format=True)]:
            self.assertEqual(consumer.setup_mode(p, old, old['verifierSha256'], False), 'full-legacy')
        self.assertEqual(consumer.setup_mode(object(), checks.index, checks.index['verifierSha256'], False), 'full-legacy')

    def test_consumer_tampering_and_historical_rejected(self):
        checks, calls = self.consumer_checks()
        private = self.root / 'private'
        checks.apply(private, 'tool0', 'initial')
        old = next(x for x in checks.index['artifacts'] if x['historical'])
        with self.assertRaisesRegex(ValueError, '历史升级夹具'):
            consumer.verify_artifact(p, self.base, dict(old, historical=False), check_current=True)
        for path in checks.pins:
            raw = path.read_bytes()
            path.write_bytes(raw + b' ')
            with self.assertRaisesRegex(ValueError, '文件改变'):
                checks.apply(private, 'tool1', 'initial')
            path.write_bytes(raw)
        self.assertEqual(calls, ['setup'])
        selected = self.base / checks.native['tool1']['package']
        raw = selected.read_bytes()
        selected.write_bytes(raw[:-1] + bytes([raw[-1] ^ 1]))
        with self.assertRaisesRegex(ValueError, 'install/tool1'):
            checks.apply(private, 'tool1', 'initial')
        self.assertEqual(calls, ['setup', 'install'])
        self.assertIsNone(p.state_read(private, 'tool1'))
        selected.write_bytes(raw)
        checks.apply(private, 'tool1', 'initial')
        (self.base / checks.native['tool2']['package']).write_bytes(b'damaged')
        with self.assertRaisesRegex(ValueError, 'hash'):
            checks.finish()
        self.assertFalse(checks.report['finalBundleVerified'])
        self.assertFalse(checks.report['bundleUnmodified'])

    def test_consumer_without_manager_uses_bundled_install(self):
        from unittest.mock import patch
        work = self.root / 'unmanaged'
        report = self.root / 'report.json'
        args = ['consume-distribution.py', '--bundle', str(self.base), '--work', str(work), '--output', str(report)]
        real_run = subprocess.run

        def stop_at_product(command, *args, **kwargs):
            if Path(command[0]).stem.startswith('tool'):
                self.assertEqual(command[1:], ['--version'])
                self.assertEqual(Path(command[0]), Path(p.current(work / 'install', 'tool0')['executable']))
                raise ValueError('已验证随包安装，停止在合成程序探针之前')
            return real_run(command, *args, **kwargs)

        with patch.object(sys, 'argv', args), patch.object(subprocess, 'run', stop_at_product):
            with self.assertRaisesRegex(ValueError, '已验证随包安装'):
                consumer.main()
        partial = p.loads(report.read_bytes())
        self.assertNotIn('manager', partial)
        self.assertEqual(len(partial['verified']), len(self.rows) + len(self.history))
        self.assertFalse(partial['ok'])

    def test_missing_library_must_actually_fail_without_changing_install(self):
        folder = self.root / 'tool'
        folder.mkdir()
        exe = folder / 'example.exe'
        exe.write_bytes(b'PE')
        dll = folder / 'library.dll'
        dll.write_bytes(b'DLL')
        def reject(path, args):
            self.assertFalse((path.parent / dll.name).exists())
            return dict(exitCode=1)
        failures = list(consumer.missing_libraries(exe, self.root, {}, reject))
        self.assertEqual(failures, [dict(tool='example', file='library.dll', exitCode=1)])
        self.assertEqual(dll.read_bytes(), b'DLL')
        elf = folder / 'another'
        elf.write_bytes(b'ELF')
        (folder / 'dependencies.json').write_bytes(p.encoded(dict(needed=['libexample.so'])))
        for i, (code, stderr) in enumerate(((0, 'libexample.so'), (1, 'other'), (1, 'libexample.so'))):
            base = self.root / str(i)
            base.mkdir()
            def probe(path, args, env):
                self.assertTrue((Path(env['LD_LIBRARY_PATH'])/'libexample.so').exists())
                return dict(exitCode=code, stderr=stderr)
            result = consumer.missing_libraries(elf, base, {}, probe)
            if i < 2:
                with self.assertRaises(ValueError):
                    list(result)
            else:
                self.assertEqual(list(result), [dict(tool='another', file='libexample.so', exitCode=1)])

    def consume_one(self, **inputs):
        from unittest.mock import patch
        self.input.write_bytes(p.encoded(dict(artifacts=self.rows[:2], **inputs)))
        base = self.root / 'first'
        self.run_build(base)
        report = self.root / 'first.json'
        args = ['consume-distribution.py', '--bundle', str(base), '--work', str(self.root / 'work'),
                '--output', str(report)]
        def fake_probe(command, **kwargs):
            self.assertEqual(Path(command[0]).stem, 'tool0')
            if command[1:] == ['--version']:
                return subprocess.CompletedProcess(command, 0, b'tool0 0.2.0\n', b'')
            if command[1:] == ['--help']:
                return subprocess.CompletedProcess(command, 0, b'usage\n', b'')
            error = dict(code='usage_error', message='invalid option')
            model = dict(tool='tool0', version='0.2.0', ok=False, error=error)
            return subprocess.CompletedProcess(command, 2, p.encoded(model), b'')
        with patch.object(sys, 'argv', args), patch.object(consumer, 'subprocess') as process:
            process.run.side_effect = fake_probe
            consumer.main()
        return p.loads(report.read_bytes())

    def test_first_install_does_not_require_history_or_particular_tools(self):
        results = self.consume_one()
        self.assertTrue(results['ok'])
        self.assertEqual(results['nativeTools'], 1)
        self.assertEqual(results['upgrades'], [])

    def test_same_version_historical_package_cannot_be_skipped(self):
        current = next(row for row in self.rows[:2] if row['platform'] == p.SYSTEM)
        binary = self.root / 'historical'
        binary.write_bytes(fake_binary(p.SYSTEM) + b'other build')
        old = dict(current, binary=str(binary), artifactSha256=p.sha(binary.read_bytes()))
        with self.assertRaisesRegex(ValueError, '不是真实跨版'):
            self.consume_one(historical=[old])

    def test_consumer_full_setup_requires_manager(self):
        work = self.root / 'unused'
        result = subprocess.run([sys.executable, '-B', str(SCRIPTS / 'consume-distribution.py'),
                                 '--bundle', str(self.base), '--output', str(self.root / 'output.json'),
                                 '--work', str(work), '--full-setup'], capture_output=True, timeout=20)
        self.assertEqual(result.returncode, 2)
        self.assertIn(b'--full-setup', result.stderr)
        self.assertIn(b'--manager', result.stderr)
        self.assertFalse(work.exists())

    def test_consumer_rejects_failed_json_identity_and_preserves_exit_code(self):
        self.assert_rejected_identity(b'usage\n', 1)

    def test_consumer_rejects_blank_help_with_expected_json_error(self):
        self.assert_rejected_identity(b' \t\r\n', 2)

    def assert_rejected_identity(self, help_stdout, json_exit):
        from unittest.mock import patch
        work = self.root / 'json-identity'
        report = self.root / 'json-identity-report.json'
        args = ['consume-distribution.py', '--bundle', str(self.base), '--work', str(work), '--output', str(report)]
        real_run = subprocess.run

        def fake_probe(command, *args, **kwargs):
            if Path(command[0]).stem.startswith('tool'):
                tool = Path(command[0]).stem
                if command[1:] == ['--version']:
                    return subprocess.CompletedProcess(command, 0, (tool + ' 0.2.0\n').encode(), b'')
                if command[1:] == ['--help']:
                    return subprocess.CompletedProcess(command, 0, help_stdout, b'')
                self.assertEqual(command[1:], ['--json', '--f11-invalid-option'])
                model = dict(tool=tool, version='0.2.0', ok=False,
                             error=dict(code='failed', message='无效选项'))
                return subprocess.CompletedProcess(command, json_exit, json.dumps(model).encode(), b'original error')
            return real_run(command, *args, **kwargs)

        with patch.object(sys, 'argv', args), patch.object(subprocess, 'run', fake_probe):
            with self.assertRaisesRegex(ValueError, '本平台实物身份不符'):
                consumer.main()
        partial = p.loads(report.read_bytes())
        self.assertFalse(partial['ok'])
        self.assertEqual(partial['installed'], [])
        self.assertEqual(len(partial['probes']), 3)
        self.assertEqual(partial['probes'][1]['stdout'], help_stdout.decode())
        self.assertEqual(partial['probes'][-1]['exitCode'], json_exit)
        self.assertEqual(partial['probes'][-1]['stderr'], 'original error')

    def test_unchanged_zip_bytes_reused(self):
        output = self.root / 'unchanged'
        self.run_build(output, base=self.base)
        index = p.verify_bundle(output)
        self.assertEqual(index['delta'], dict(rebuiltPackages=0, reusedPackages=len(self.rows)+len(self.history), previousPackages=0))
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
        self.assertEqual(index['delta'], dict(rebuiltPackages=2, reusedPackages=len(self.rows)+len(self.history)-2, previousPackages=2))
        delta = p.loads((output / 'delta-upgrades.json').read_bytes())
        for pair in delta['upgrades']:
            old = pair['previous']
            self.assertIn(old['package'], index['companions'])
            p.read_package(output / old['package'], expected_tool='tool9', expected_version='0.2.0', expected_hash=old['sha256'])
            self.assertEqual((self.base / ('packages/' + Path(old['package']).name)).read_bytes(), (output / old['package']).read_bytes())

    def second_generation(self):
        rows = copy.deepcopy(self.rows)
        for row in rows:
            if row['tool'] == 'tool9':
                row.update(version='0.3.0', tag='tool9-v0.3.0', sourceCommit='c' * 40, tagCommit='d' * 40)
        self.input.write_bytes(p.encoded(dict(artifacts=rows, historical=self.history)))
        output = self.root / 'second-generation'
        self.run_build(output, base=self.base)
        return rows, output

    def test_next_delta_keeps_prior_companion_zip_bytes_and_separate_identity(self):
        rows, base = self.second_generation()
        for row in rows:
            if row['tool'] == 'tool9':
                row.update(version='0.4.0', tag='tool9-v0.4.0', sourceCommit='e' * 40, tagCommit='f' * 40)
        self.input.write_bytes(p.encoded(dict(artifacts=rows, historical=self.history)))
        output = self.root / 'third-generation'
        self.run_build(output, base=base)
        index = p.verify_bundle(output)
        previous = p.previous_packages(output, index)
        self.assertEqual(len(previous), 4)
        self.assertEqual({x['version'] for x in previous}, {'0.2.0', '0.3.0'})
        delta = p.loads((output / 'delta-upgrades.json').read_bytes())
        self.assertEqual(len(delta['upgrades']), 2)
        self.assertEqual(len(delta['retainedPrevious']), 2)
        for old in delta['retainedPrevious']:
            self.assertEqual((base / old['package']).read_bytes(), (output / old['package']).read_bytes())
        self.assertEqual(sum(not x['historical'] for x in index['artifacts']), len(self.rows))

    def rewrite_delta(self, bundle, change):
        index = p.loads((bundle / 'index.json').read_bytes())
        delta = p.loads((bundle / 'delta-upgrades.json').read_bytes())
        change(delta)
        (bundle / 'delta-upgrades.json').write_bytes(p.encoded(delta))
        index['companions']['delta-upgrades.json'] = p.sha((bundle / 'delta-upgrades.json').read_bytes())
        self.write_index(bundle, index)

    def write_index(self, bundle, index):
        (bundle / 'index.json').write_bytes(p.encoded(index))
        (bundle / 'SHA256SUMS').write_text('\n'.join([
            *(x['sha256']+'  '+x['package'] for x in index['artifacts']),
            *(digest+'  '+name for name, digest in index['companions'].items()),
            p.sha((bundle / 'index.json').read_bytes())+'  index.json'])+'\n', encoding='utf-8')

    def test_prior_companion_wrong_provenance_rejected_even_with_consistent_outer_hashes(self):
        _, base = self.second_generation()
        self.rewrite_delta(base, lambda d: d['upgrades'][0]['previous'].update(sourceCommit='e' * 40))
        with self.assertRaisesRegex(ValueError, '前版来源'):
            p.verify_bundle(base)
        self.run_build(self.root / 'bad-prior-source', base=base, expected=1)

    def test_prior_companion_wrong_platform_and_unlisted_zip_rejected(self):
        _, base = self.second_generation()
        self.rewrite_delta(base, lambda d: d['upgrades'][0]['previous'].update(platform='wrong-x64'))
        with self.assertRaisesRegex(ValueError, '身份不符'):
            p.verify_bundle(base)
        self.rewrite_delta(base, lambda d: d.update(upgrades=[]))
        with self.assertRaisesRegex(ValueError, '恰好覆盖'):
            p.verify_bundle(base)

    def add_valid_retained_package(self, bundle, tool, version, *, wrong_path=False):
        index = p.loads((bundle / 'index.json').read_bytes())
        original = next(x for x in index['artifacts'] if not x['historical'] and x['platform'] == p.SYSTEM)
        meta, payload, _ = p.read_package(bundle / original['package'])
        payload.pop('.package.zip')
        payload.pop('manifest.json')
        old_exe = meta['executable']
        meta.update(tool=tool, version=version, tag=tool+'-v'+version,
                    executable=tool+('.exe' if p.SYSTEM == 'win-x64' else ''))
        payload[meta['executable']] = payload.pop(old_exe)
        proof = p.loads(payload['provenance.json'])
        proof.update({k: meta[k] for k in ('tool', 'version', 'tag')})
        payload['provenance.json'] = p.encoded(proof)
        name = ('other-packages/' if wrong_path else 'previous-packages/')+f'{tool}-{version}-{p.SYSTEM}.zip'
        (bundle / name).parent.mkdir(exist_ok=True)
        digest = p.build(meta, payload, bundle / name)
        row = {k: meta[k] for k in ('tool', 'version', 'platform', 'sourceCommit', 'tag', 'tagCommit', 'artifactSha256')}
        row.update(package=name, sha256=digest, historical=False)
        # 此包自身合法且外层hash重新一致；拒绝依据应为继承前版的语义范围。
        p.read_package(bundle / name, expected_hash=digest)
        index['companions'][name] = digest
        (bundle / 'index.json').write_bytes(p.encoded(index))
        self.rewrite_delta(bundle, lambda d: d.update(retainedPrevious=[row]))

    def test_retained_companion_rejects_other_tool_future_version_and_wrong_directory(self):
        _, base = self.second_generation()
        cases = [('tool99', '0.1.0', False, 'current工具平台'),
                 ('tool0', '99.0.0', False, '版本更早'),
                 ('tool0', '0.1.5', True, 'previous-packages')]
        for i, (tool, version, wrong_path, error) in enumerate(cases):
            with self.subTest(tool=tool, version=version, wrong_path=wrong_path):
                copy = self.root / ('invalid-retained-'+str(i))
                shutil.copytree(base, copy)
                self.add_valid_retained_package(copy, tool, version, wrong_path=wrong_path)
                with self.assertRaisesRegex(ValueError, error):
                    p.verify_bundle(copy)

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


class LicenseSources(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.repo = self.root / 'repo'
        subprocess.run(['git', 'init', '-q', str(self.repo)], check=True, capture_output=True)
        subprocess.run(['git', '-C', str(self.repo), '-c', 'user.name=fixture',
                        '-c', 'user.email=fixture@example.invalid', 'commit', '-q', '--allow-empty', '-m', '夹具'],
                       check=True, capture_output=True)
        self.base = self.root / 'materials'
        (self.base / 'licenses').mkdir(parents=True)
        self.inputs = dict(artifacts=[], sources=[])
        self.original = self.root / '原许可.txt'
        self.original.write_bytes(b'original license\r\n')
        self.license = dict(component='fixture/module', version='v1.2.3', path=str(self.original),
                            sha256=p.sha(self.original.read_bytes()), source='https://example.invalid/module.zip',
                            basis='测试夹具原许可与hash')

    def prepare(self, licenses, expected=0):
        (self.base / 'inputs-with-history.json').write_bytes(p.encoded(self.inputs))
        manifest = self.root / 'manifest.json'
        manifest.write_bytes(p.encoded(dict(snapshot='a'*40, artifacts=[], licenseSources=licenses)))
        output = self.root / 'output'
        result = subprocess.run([sys.executable, '-B', str(SCRIPTS / 'prepare-delta-distribution.py'),
                                 '--repo', str(self.repo), '--manifest', str(manifest), '--base-materials', str(self.base),
                                 '--vcpkg', str(self.repo), '--output', str(output)], capture_output=True)
        self.assertEqual(result.returncode, expected, result.stderr.decode('utf-8', 'replace'))
        self.assertEqual(p.loads((self.base / 'inputs-with-history.json').read_bytes()), self.inputs)
        return output

    def test_preserved_license_bytes_source_and_hash_are_carried(self):
        output = self.prepare([self.license])
        source = p.loads((output / 'inputs-with-history.json').read_bytes())['sources'][0]
        self.assertEqual(source['source'], self.license['source'])
        self.assertEqual(source['sha256'], self.license['sha256'])
        self.assertEqual((output / source['file']).read_bytes(), b'original license\r\n')

    def test_changed_license_original_is_rejected(self):
        self.original.write_bytes(b'changed license\n')
        self.prepare([self.license], expected=1)

    def test_same_version_different_license_hash_is_rejected(self):
        self.inputs['sources'] = [dict(component=self.license['component'], version=self.license['version'],
                                       sha256='0'*64, file='licenses/old.txt')]
        self.prepare([self.license], expected=1)


class DotnetBinding(unittest.TestCase):
    """防止新.NET进入Go分支或跨runtime/平台/包版本套用旧许可。"""
    def setUp(self):
        spec = importlib.util.spec_from_file_location('delta_prepare', SCRIPTS / 'prepare-delta-distribution.py')
        self.prepare = importlib.util.module_from_spec(spec); spec.loader.exec_module(self.prepare)
        self.data = b'NativeAOT 10.0.15+' + b'a' * 40
        self.props = b'<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework><XutilsRuntimeVersion>10.0.15</XutilsRuntimeVersion><RuntimeFrameworkVersion>$(XutilsRuntimeVersion)</RuntimeFrameworkVersion><InvariantGlobalization>true</InvariantGlobalization></PropertyGroup></Project>'
        self.project = b'<Project><ItemGroup><PackageReference Include="System.CommandLine" Version="2.0.10"/></ItemGroup></Project>'
        self.original = dict(dependencies=dict(stack='dotnet-nativeaot', runtime='10.0.15', runtimeCommit='a'*40), thirdParty=[
            dict(component='dotnet-runtime', version='10.0.15', source='https://www.nuget.org/packages/Microsoft.NETCore.App.Runtime.win-x64/10.0.15'),
            dict(component='dotnet-runtime-third-party', version='10.0.15', source='https://www.nuget.org/packages/Microsoft.NETCore.App.Runtime.win-x64/10.0.15'),
            dict(component='System.CommandLine', version='2.0.10')])

    def bind(self, platform='win-x64'):
        return self.prepare.dotnet_binding(self.data, self.original, platform, self.project, self.props)

    def test_same_runtime_project_and_platform_license_are_bound(self):
        dependency, licenses = self.bind()
        self.assertEqual(dependency['runtimeCommit'], 'a'*40)
        self.assertEqual(dependency['packageVersionBasis']['packages'], {'System.CommandLine':'2.0.10'})
        self.assertEqual(licenses, self.original['thirdParty'])

    def test_projects_follow_build_tree_and_reject_missing_or_ambiguous_entries(self):
        paths = ['xutils-dotnet/src/Newtool/Newtool.csproj', 'xutils-go/cmd/newgo/main.go',
                 'xutils-cpp/apps/newcpp/CMakeLists.txt']
        for tool, project in zip(('newtool', 'newgo', 'newcpp'), paths):
            self.assertEqual(self.prepare.project_path(tool, paths), project)
        for bad in ([], paths + ['xutils-go/cmd/newtool/main.go']):
            with self.assertRaisesRegex(ValueError, '唯一'):
                self.prepare.project_path('newtool', bad)

    def test_new_product_uses_its_own_materials_without_a_previous_package(self):
        from unittest.mock import patch
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root/'licenses').mkdir()
            (root/'inputs-with-history.json').write_bytes(p.encoded(dict(artifacts=[], sources=[])))
            binary = root/'newtool'
            binary.write_bytes(self.data)
            rows = []
            for platform in sorted(p.PLATFORMS):
                row = copy.deepcopy(self.original)
                row.update(tool='newtool', platform=platform, version='1.0.0', path=str(binary),
                           sha256=p.sha(self.data), productionPaths=['xutils-dotnet/src/Newtool'],
                           sourceCommit='a'*40, acceptedSha='a'*40, tagCommit='a'*40,
                           tag='newtool-v1.0.0', evidence=[])
                for item in row['thirdParty']:
                    if platform == 'linux-x64' and item['component'].startswith('dotnet-runtime'):
                        item['component'] += '-linux'
                        item['source'] = item['source'].replace('win-x64', platform)
                    item['file'] = 'licenses/' + item['component'] + '.txt'
                    (root/item['file']).write_bytes(b'license')
                    item['sha256'] = p.sha(b'license')
                rows.append(row)

            def output(cmd, **kwargs):
                if cmd[0] == 'wsl.exe':
                    return 'fixture' if 'encoding' in kwargs else p.encoded(dict(symbolVersions=[]))
                if cmd[3] == 'show':
                    return self.project if cmd[4].endswith('.csproj') else self.props
                return {'cat-file':'tag', 'rev-parse':'a'*40, 'ls-tree':'xutils-dotnet/src/Newtool/Newtool.csproj',
                        'diff':''}[cmd[3]]

            def run(name, entries):
                manifest = root/'manifest.json'
                manifest.write_bytes(p.encoded(dict(snapshot='a'*40, artifacts=entries)))
                args = ['prepare', '--repo', tmp, '--base-materials', tmp, '--manifest', str(manifest),
                        '--output', str(root/name)]
                with patch.object(sys, 'argv', args), patch.object(subprocess, 'check_output', output), \
                        patch.object(self.prepare.deps, 'pe', return_value={'imports':[]}):
                    self.prepare.main()

            run('new', rows)
            result = p.loads((root/'new/inputs-with-history.json').read_bytes())
            self.assertEqual({x['platform'] for x in result['artifacts']}, p.PLATFORMS)
            self.assertEqual([x['thirdParty'] for x in result['artifacts']], [x['thirdParty'] for x in rows])
            for name, entries in [('partial', rows[:1]), ('duplicate', rows + rows[:1])]:
                with self.subTest(name=name), self.assertRaisesRegex(ValueError, '平台'):
                    run(name, entries)
            for field, value, error in [('thirdParty', [], '许可'), ('dependencies', {}, 'runtime'),
                                        ('sha256', '0'*64, 'hash'), ('tagCommit', 'b'*40, '标签')]:
                with self.subTest(field=field), self.assertRaisesRegex(ValueError, error):
                    run(field, [dict(rows[0], **{field:value}), rows[1]])
            (root/'inputs-with-history.json').write_bytes(p.encoded(result))
            with self.assertRaisesRegex(ValueError, '严格升级'):
                run('same', rows)

    def test_changed_runtime_commit_requires_new_license_binding(self):
        self.data = self.data.replace(b'a'*40, b'b'*40)
        with self.assertRaisesRegex(ValueError, 'runtime与原许可绑定不一致'): self.bind()

    def test_missing_or_ambiguous_runtime_marker_rejected(self):
        for value in [b'no runtime', self.data + b' 10.0.16+' + b'b'*40]:
            self.data = value
            with self.assertRaisesRegex(ValueError, '标记缺失或有歧义'): self.bind()

    def test_cross_platform_runtime_license_rejected(self):
        with self.assertRaisesRegex(ValueError, '许可平台不匹配'): self.bind('linux-x64')

    def test_mislabeled_platform_source_rejected(self):
        self.original['thirdParty'][0]['source'] = 'https://www.nuget.org/packages/Microsoft.NETCore.App.Runtime.linux-x64/10.0.15'
        with self.assertRaisesRegex(ValueError, '来源版本或平台不匹配'): self.bind()

    def test_changed_package_or_missing_yaml_license_rejected(self):
        self.project = self.project.replace(b'2.0.10', b'2.0.11')
        with self.assertRaisesRegex(ValueError, '依赖与许可版本不一致'): self.bind()
        self.project = self.project.replace(b'2.0.11', b'2.0.10').replace(b'</ItemGroup>', b'<PackageReference Include="YamlDotNet" Version="18.1.0"/></ItemGroup>')
        with self.assertRaisesRegex(ValueError, '依赖与许可版本不一致'): self.bind()

    def test_build_props_runtime_mismatch_rejected(self):
        self.props = self.props.replace(b'>10.0.15<', b'>10.0.16<')
        with self.assertRaisesRegex(ValueError, '固定版本不匹配'): self.bind()


class GoBindingTests(unittest.TestCase):
    def test_native_go_info_must_match_exact_build_and_modules(self):
        spec = importlib.util.spec_from_file_location('delta_prepare', SCRIPTS / 'prepare-delta-distribution.py')
        prepare = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(prepare)
        path = 'example.invalid/demo/cmd/driftx'
        modules = [dict(module='example.invalid/sys', version='v0.50.0', sum='h1:fixture')]
        proof = dict(path=path, toolchain='go1.27.5', modules=modules, cgo='0')
        entry = dict(tool='driftx', sourceCommit='a'*40, goBuild=proof)
        settings = {'vcs.revision': 'a'*40, 'vcs.modified': 'false', 'CGO_ENABLED': '0'}
        args = ['\tpath\t' + path, entry, proof['toolchain'], modules, settings]
        prepare.go_identity(*args)
        for index, wrong in ((0, '\tpath\texample.invalid/cmd/other'), (2, 'go1.27.4'), (3, []),
                             (4, {**settings, 'vcs.revision': 'b'*40}), (4, {**settings, 'vcs.modified': 'true'})):
            attempted = args.copy()
            attempted[index] = wrong
            with self.subTest(index=index), self.assertRaisesRegex(ValueError, '构建身份'):
                prepare.go_identity(*attempted)


class CppRuntimeTests(unittest.TestCase):
    def setUp(self):
        spec = importlib.util.spec_from_file_location('delta_prepare', SCRIPTS / 'prepare-delta-distribution.py')
        self.prepare = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(self.prepare)
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.folder = Path(self.temp.name)
        self.name = 'iconv-2.dll'
        self.path = self.folder / self.name
        # 最小 x64 PE32+ DLL 夹具，不含节和导入，仅供只读检查。
        data = bytearray(fake_binary('win-x64') + bytes(256))
        data[103] = 0x20
        data[104:106] = bytes((0x0b, 0x02))
        self.path.write_bytes(data)
        self.entry = dict(bundledRuntime=[dict(file=self.name, path=str(self.path),
                         sha256=p.sha(data), source='夹具', version='1.18#3')])
        self.row = dict(tool='encx', version='1.0.0', thirdParty=[dict(component='libiconv', version='1.18#3')])
        self.deps = dict(imports=[dict(library=self.name)])

    def test_actual_pe_and_import_library_versions_are_bound(self):
        self.prepare.cpp_runtime(self.row, self.deps, self.entry)
        self.assertEqual(self.deps['bundledRuntime'][0]['imports'], [])
        self.assertEqual(self.row['extraFiles'], {self.name: str(self.path)})

    def test_new_cpp_license_is_saved_without_global_copy(self):
        (self.folder / 'licenses').mkdir()
        path = self.folder / 'copyright'
        path.write_bytes(b'first license\r\n')
        item = dict(component='lib', version='1', file='licenses/lib.txt', sha256=p.sha(path.read_bytes()))
        for platform in sorted(p.PLATFORMS):
            source = dict(item, path=str(path), platform=platform)
            entry = dict(platform=platform, thirdParty=[item], cppLicenseSources=[source])
            stored, = self.prepare.cpp_licenses(entry, entry, {}, self.folder)
            target = self.folder / stored['file']
            self.assertEqual(target.read_bytes(), path.read_bytes())
        target.write_bytes(b'different license')
        with self.assertRaisesRegex(ValueError, '冲突'):
            self.prepare.cpp_licenses(entry, entry, {}, self.folder)
        self.assertEqual(target.read_bytes(), b'different license')
        for name in ('unrelated.txt', 'licenses/../outside.txt', 'licenses/bad.exe'):
            item['file'] = name
            with self.subTest(name=name), self.assertRaises(ValueError):
                self.prepare.cpp_licenses(entry, entry, {}, self.folder)

    def test_platform_license_keeps_exact_line_endings_and_strict_content(self):
        folder = self.folder / 'licenses'
        folder.mkdir()
        old = b'first\r\nsecond\r\n'
        current = b'first\nsecond\n'
        (folder / 'lib.txt').write_bytes(old)
        path = self.folder / 'copyright'
        path.write_bytes(current)
        original = dict(thirdParty=[dict(component='lib', version='1', file='licenses/lib.txt', sha256=p.sha(old))])
        source = dict(component='lib', version='1', path=str(path), sha256=p.sha(current), platform='linux-x64')
        entry = dict(platform='linux-x64', cppLicenseSources=[source])
        item, = self.prepare.cpp_licenses(original, entry, {}, self.folder)
        self.assertEqual((self.folder / item['file']).read_bytes(), current)
        self.assertEqual(item['sha256'], p.sha(current))
        self.assertEqual((folder / 'lib.txt').read_bytes(), old)
        self.assertNotEqual(item['file'], original['thirdParty'][0]['file'])
        with self.assertRaisesRegex(ValueError, '平台'):
            self.prepare.cpp_licenses(original, {**entry, 'platform': 'win-x64'}, {}, self.folder)
        path.write_bytes(b'first\nchanged\n')
        with self.assertRaisesRegex(ValueError, 'hash'):
            self.prepare.cpp_licenses(original, entry, {}, self.folder)
        source['sha256'] = p.sha(path.read_bytes())
        with self.assertRaisesRegex(ValueError, '内容冲突'):
            self.prepare.cpp_licenses(original, entry, {}, self.folder)

    def test_changed_dll_same_version_not_reused(self):
        self.path.write_bytes(self.path.read_bytes() + b'changed')
        with self.assertRaisesRegex(ValueError, 'hash'):
            self.prepare.cpp_runtime(self.row, self.deps, self.entry)

    def test_missing_pe_import_is_rejected(self):
        self.deps['imports'].clear()
        with self.assertRaisesRegex(ValueError, '导入'):
            self.prepare.cpp_runtime(self.row, self.deps, self.entry)

    def test_static_objects_cannot_supply_new_dynamic_recipe(self):
        self.entry['relink'] = dict.fromkeys(p.RELINK)
        with self.assertRaisesRegex(ValueError, '重链材料'):
            self.prepare.encx_relink(self.row, self.entry, self.folder, self.folder)


if __name__ == '__main__':
    unittest.main(verbosity=2)
