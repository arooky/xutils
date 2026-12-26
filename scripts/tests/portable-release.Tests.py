"""用微型 PE/ELF 夹具验证便携包，不运行程序。"""
import importlib.util
import os
import sys
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch
import zipfile

ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location('portable', ROOT/'scripts/portable-release.py')
portable = importlib.util.module_from_spec(spec)
spec.loader.exec_module(portable)
p = portable.package


def image(platform, dll=False):
    if platform == 'linux-x64':
        return b'\x7fELF\x02\x01' + bytes(12) + b'\x3e\0'
    return b'MZ' + bytes(58) + (64).to_bytes(4, 'little') + b'PE\0\0\x64\x86' + bytes(16) + bytes([0, 32 if dll else 0])


def make_bundle(bundle, conflict=False, tools=portable.TOOLS, headx_symbols=()):
    bundle.mkdir()
    license_data = (ROOT/'LICENSE').read_bytes()
    companions = {'LICENSE': license_data, 'release-package.py': b'raise RuntimeError()'}
    for name, data in companions.items():
        (bundle/name).write_bytes(data)
    sums = {name: p.sha(data) for name, data in companions.items()}
    index = dict(format=1, companions=sums.copy(), verifierSha256=sums['release-package.py'],
                 currentPackages=60, historicalFixtures=6, artifacts=[])
    for historic in (True, False):
        folder = 'historical-upgrade-fixtures' if historic else 'packages'
        (bundle/folder).mkdir()
        version = '0.1.0' if historic else '1.2.3'
        for tool in (['whichx', 'retryx', 'proctree'] if historic else sorted(tools)):
            for platform in sorted(p.PLATFORMS):
                exe = tool + ('.exe' if platform == 'win-x64' else '')
                raw = image(platform) + tool.encode() + version.encode()
                proof = dict(tool=tool, version=version, platform=platform, sourceCommit='a'*40,
                             tag=f'{tool}-v{version}', tagCommit=None, artifactSha256=p.sha(raw))
                meta = dict(proof, format=2, executable=exe, releaseKind='candidate')
                license_name = 'licenses/openssl.txt'
                record = dict(component='openssl', version='1', file=license_name,
                              sha256=p.sha(b'license'), source='https://example.org')
                dependencies = {} if platform == 'win-x64' else dict(symbolVersions=headx_symbols if tool == 'headx' else [])
                payload = {exe: raw, 'LICENSE': license_data, 'README.zh-CN.md': b'old',
                           'provenance.json': p.encoded(proof), license_name: b'license',
                           'third-party.json': p.encoded([record])}
                if platform == 'win-x64' and tool in ('hashx', 'watchfile'):
                    name = 'libcrypto-3-x64.dll'
                    payload[name] = image(platform, True) + (b'different' if tool == 'watchfile' and conflict else b'')
                    dependencies['imports'] = [dict(library=name)]
                    dependencies['bundledRuntime'] = [dict(file=name, version='1', sha256=p.sha(payload[name]))]
                if platform == 'win-x64' and tool == 'encx':
                    payload.update({name: b'relink' for name in sorted(p.RELINK)})
                payload['dependencies.json'] = p.encoded(dependencies)
                path = f'{folder}/{tool}-{version}-{platform}.zip'
                sums[path] = p.build(meta, payload, bundle/path)
                index['artifacts'].append(dict(proof, historical=historic, package=path, sha256=sums[path]))
    (bundle/'index.json').write_bytes(p.encoded(index))
    sums['index.json'] = p.sha(p.encoded(index))
    (bundle/'SHA256SUMS').write_bytes(''.join(f'{v}  {k}\n' for k, v in sums.items()).encode())
    return index


class PortableTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.bundle = Path(temporary.name)/'bundle'
        self.output = self.bundle.parent/'out'

    def test_incompatible_bundle_cannot_be_repacked(self):
        make_bundle(self.bundle, headx_symbols=['GLIBCXX_3.4.34'])
        with self.assertRaisesRegex(ValueError, 'headx.*GLIBCXX_3.4.34'):
            portable.build(self.bundle, self.output)
        self.assertFalse(self.output.exists())

    def test_complete_deterministic(self):
        index = make_bundle(self.bundle)
        portable.build(self.bundle, self.output)
        other = self.output.parent/'again'
        portable.build(self.bundle, other)
        checksum = (self.output/'SHA256SUMS').read_bytes()
        self.assertEqual(checksum, (other/'SHA256SUMS').read_bytes())
        self.assertEqual(len(checksum.splitlines()), 2)
        for platform in sorted(p.PLATFORMS):
            path = self.output/f'xutils-portable-{platform}.zip'
            self.assertIn(f'{p.sha(path.read_bytes())}  {path.name}\n'.encode(), checksum)
            with zipfile.ZipFile(path) as archive:
                versions = p.loads(archive.read('versions.json'))
                self.assertEqual(versions['indexSha256'], p.sha(p.encoded(index)))
                self.assertEqual(versions['platform'], platform)
                self.assertEqual(len(versions['tools']), 30)
                self.assertEqual({r['tool'] for r in versions['tools']}, portable.TOOLS)
                for row in versions['tools']:
                    self.assertEqual(row['version'], '1.2.3')
                    self.assertEqual(row['releaseKind'], 'candidate')
                    self.assertIsNone(row['tagCommit'])
                    self.assertEqual(p.sha(archive.read(row['executable'])), row['artifactSha256'])
                    self.assertEqual((archive.getinfo(row['executable']).external_attr >> 16) & 0o777, 0o755)
                    self.assertEqual(archive.read(f"materials/{row['tool']}/licenses/openssl.txt"), b'license')
                self.assertFalse(any(n.endswith('.zip') and not n.startswith('materials/encx/relink/')
                                     for n in archive.namelist()))
                if platform == 'win-x64':
                    self.assertEqual(archive.namelist().count('bin/libcrypto-3-x64.dll'), 1)
                    self.assertEqual(archive.read('materials/encx/relink/relink.py'), b'relink')
        with self.assertRaises(ValueError):
            portable.build(self.bundle, self.output)
        self.assertEqual(checksum, (self.output/'SHA256SUMS').read_bytes())

    def test_conflicting_runtime_leaves_no_partial_output(self):
        make_bundle(self.bundle, conflict=True)
        with self.assertRaisesRegex(ValueError, '同名文件冲突'):
            portable.build(self.bundle, self.output)
        self.assertFalse(self.output.exists())

    def test_reject_modified_historical_input(self):
        index = make_bundle(self.bundle)
        (self.bundle/index['artifacts'][0]['package']).write_bytes(b'broken')
        with self.assertRaisesRegex(ValueError, 'hash'):
            portable.build(self.bundle, self.output)
        self.assertFalse(self.output.exists())

    def test_reject_replacement_even_with_sixty_valid_packages(self):
        make_bundle(self.bundle, tools=portable.TOOLS - {'envx'} | {'fake'})
        with self.assertRaisesRegex(ValueError, '完整覆盖'):
            portable.build(self.bundle, self.output)
        self.assertFalse(self.output.exists())

    def test_ci_dependencies_and_licenses(self):
        dependencies = dict(stack='dotnet-nativeaot', runtime='10.0.15',
                            startupPerformance=dict(runner=dict(RUNNER_NAME='GitHub Actions 2',
                                                                RUNNER_ENVIRONMENT='github-hosted')),
                            distributedManagedPackages=['System.CommandLine/2.0.10'])
        records = [dict(component=name, version=version, source='https://example.org') for name, version in (
            ('dotnet-runtime-LICENSE.TXT', '10.0.15'), ('dotnet-runtime-THIRD-PARTY-NOTICES.TXT', '10.0.15'),
            ('System.CommandLine', '2.0.10'))]
        payload = {'LICENSE': b'MIT\r\n', 'dependencies.json': p.encoded(dependencies),
                   'third-party.json': p.encoded(records)}
        portable.public_text('dependencies.json', payload['dependencies.json'])
        portable.check_licenses(dict(tool='whichx'), payload, b'MIT\n')
        payload['third-party.json'] = p.encoded(records[1:])
        with self.assertRaisesRegex(ValueError, 'NativeAOT'):
            portable.check_licenses(dict(tool='whichx'), payload, b'MIT\n')

    def test_markdown_escape_is_not_a_network_path(self):
        portable.public_text('manual.md', r'反斜杠显示为 `\\`。'.encode())
        for path in (r'`\\server\share`', r'\\server\share', r'`\\?\C:\Users\test`', r'/home/test/file'):
            with self.subTest(path=path), self.assertRaises(ValueError):
                portable.public_text('manual.md', (r'`\\` ' + path).encode())
        with self.assertRaises(ValueError):
            portable.public_text('plain.txt', rb'`\\`')

    def test_public_text_checks_nested_credentials_and_plain_text(self):
        with self.assertRaisesRegex(ValueError, '敏感字段'):
            portable.public_text('metadata.json', b'{"items":[{"Access_Token":123}]}')
        with self.assertRaisesRegex(ValueError, '疑似凭据'):
            portable.public_text('notes.md', b'Authorization: Bearer example')
        portable.public_text('notes.md', b'Use the --password option.')

    def test_reject_unlicensed_and_private_material(self):
        with self.assertRaisesRegex(ValueError, '第三方许可'):
            portable.check_licenses({}, {'LICENSE': b'MIT', 'dependencies.json': b'{}',
                                         'third-party.json': b'[]'}, b'MIT')
        for data in [b'{"path":"\\u002fhome/test/private"}', b'{"path":"C:\\\\Users\\\\test"}',
                     b'{"to\\u006ben":"x"}', b'{"notes":"ghp_01234567890123456789"}']:
            with self.subTest(data=data), self.assertRaises(ValueError):
                portable.public_text('dependencies.json', data)
        with self.assertRaises(ValueError):
            portable.public_text('licenses/empty.txt', b'  \n')


class CheckPortableTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        temporary = tempfile.TemporaryDirectory()
        cls.addClassCleanup(temporary.cleanup)
        cls.root = Path(temporary.name)
        cls.bundle = cls.root/'bundle'
        cls.output = cls.root/'portable'
        make_bundle(cls.bundle)
        portable.build(cls.bundle, cls.output)
        # 模拟消费者只收到检查器和可信的单包校验器。
        for name in ('check-portable.py', 'release-package.py'):
            (cls.root/name).write_bytes((ROOT/'scripts'/name).read_bytes())
        spec = importlib.util.spec_from_file_location('detached', cls.root/'check-portable.py')
        cls.checker = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(cls.checker)
        cls.consumer = portable.local_script('consume-distribution')

    def test_offline_and_native_probes(self):
        def probe(args, **kwargs):
            exe = Path(args[0])
            self.assertTrue(exe.is_absolute())
            self.assertTrue(exe.is_file())
            self.assertEqual(exe.parent.name, 'bin')
            self.assertEqual(kwargs['env']['PATH'], str(kwargs['cwd']))
            self.assertFalse(list(kwargs['cwd'].iterdir()))
            self.assertNotIn('LD_LIBRARY_PATH', kwargs['env'])
            return subprocess.CompletedProcess(args, 0, stdout=(exe.stem + ' 1.2.3').encode())
        with patch.object(self.checker, 'subprocess') as processes:
            run = processes.run
            run.side_effect = probe
            self.assertEqual(self.checker.check(self.bundle, self.output)['nativeTools'], 0)
            run.assert_not_called()
            result = self.checker.check(self.bundle, self.output, True)
            self.assertEqual(result['nativeTools'], 30)
            self.assertEqual(run.call_count, 60)
            self.assertEqual({(Path(c.args[0][0]).stem, c.args[0][1]) for c in run.call_args_list},
                             {(tool, flag) for tool in portable.TOOLS for flag in ('--version', '--help')})
            self.assertFalse(Path(run.call_args.args[0][0]).exists())

    def native_inputs(self, rid):
        """保留原生索引，另附汇总作业给出的单平台 ZIP 与不可改写的双端校验表。"""
        folder = Path(tempfile.mkdtemp(dir=self.root))
        native, portable_dir = folder/'bundle', folder/'portable'
        native.mkdir()
        portable_dir.mkdir()
        index = p.loads((self.bundle/'index.json').read_bytes())
        rows = [r for r in index['artifacts'] if r['platform'] == rid]
        for row in rows:
            target = native/row['package']
            target.parent.mkdir(exist_ok=True)
            target.write_bytes((self.bundle/row['package']).read_bytes())
        for name in ('release-package.py', 'consume-distribution.py', 'check-portable.py'):
            data = (ROOT/'scripts'/name).read_bytes()
            (native/name).write_bytes(data)
            index['companions'][name] = p.sha(data)
        (native/'LICENSE').write_bytes((self.bundle/'LICENSE').read_bytes())
        index.update(artifacts=rows, currentPackages=30, historicalFixtures=3,
                     verifierSha256=index['companions']['release-package.py'])
        (native/'index.json').write_bytes(p.encoded(index))
        sums = {**index['companions'], 'index.json': p.sha(p.encoded(index)),
                **{r['package']: r['sha256'] for r in rows}}
        (native/'SHA256SUMS').write_bytes(''.join(f'{v}  {k}\n' for k, v in sums.items()).encode())
        for name in ('SHA256SUMS', f'xutils-portable-{rid}.zip'):
            (portable_dir/name).write_bytes((self.output/name).read_bytes())
        pins = dict(native_only=True, smoke=True, index_sha256=p.sha((self.bundle/'index.json').read_bytes()),
                    sums_sha256=p.sha((self.output/'SHA256SUMS').read_bytes()))
        return native, portable_dir, pins

    def test_native_only_detached(self):
        for rid in sorted(p.PLATFORMS):
            bundle, directory, pins = self.native_inputs(rid)
            before = (bundle/'index.json').read_bytes()
            self.assertNotEqual(p.sha(before), pins['index_sha256'])
            with (self.subTest(platform=rid), patch.object(self.checker.p, 'current_platform', return_value=rid),
                  patch.object(self.checker, 'probe') as probe, patch.object(sys, 'argv', [
                      'check-portable.py', '--bundle', str(bundle), '--portable', str(directory),
                      '--native-only', '--smoke', '--index-sha256', pins['index_sha256'],
                      '--sums-sha256', pins['sums_sha256']]), patch('builtins.print') as output):
                self.checker.main()
                report = p.loads(output.call_args.args[0])
                self.assertEqual(report['aggregateIndexSha256'], pins['index_sha256'])
                self.assertEqual(report['checkedPlatforms'], [rid])
                self.assertEqual((report['currentPackages'], report['historicalPackages']), (30, 3))
                self.assertEqual((report['nativeTools'], report['probes']), (30, 60))
                self.assertEqual({t['tool'] for t in probe.call_args.args[1]}, portable.TOOLS)
                self.assertEqual((bundle/'index.json').read_bytes(), before)
                with self.assertRaises(ValueError):
                    self.checker.check(bundle, self.output)
                with self.assertRaises(ValueError):
                    self.checker.check(bundle, self.output, **pins)
                self.assertEqual(probe.call_count, 1)

    def test_native_only_requires_original_pins_and_both_checksum_rows(self):
        bundle, directory, pins = self.native_inputs(p.current_platform())
        sums = directory/'SHA256SUMS'
        original = sums.read_bytes()
        first, last = original.splitlines(keepends=True)
        with patch.object(self.checker, 'probe') as probe:
            for override in (dict(index_sha256=None), dict(sums_sha256=None), dict(smoke=False),
                             dict(index_sha256=p.sha((bundle/'index.json').read_bytes())), dict(sums_sha256='0'*64)):
                with self.subTest(override=override), self.assertRaises(ValueError):
                    self.checker.check(bundle, directory, **(pins | override))
            for bad in (first, first + first, last + first, first + last.rstrip(), original + b'\n',
                        original.replace(b'  ', b' '), original.replace(b'linux-x64', b'../linux-x64')):
                sums.write_bytes(bad)
                with self.subTest(sums=bad), self.assertRaisesRegex(ValueError, 'SHA256SUMS'):
                    self.checker.check(bundle, directory, **(pins | dict(sums_sha256=p.sha(bad))))
            probe.assert_not_called()

    def test_native_only_rejects_foreign_bundle_and_tampering(self):
        rid = p.current_platform()
        other, = p.PLATFORMS - {rid}
        bundle, directory, pins = self.native_inputs(rid)
        foreign, other_dir, _ = self.native_inputs(other)
        with patch.object(self.checker, 'probe') as probe:
            with self.assertRaisesRegex(ValueError, '平台'):
                self.checker.check(foreign, directory, **pins)
            with self.assertRaisesRegex(ValueError, '平台'):
                self.consumer.verify_inputs(p, foreign, True)
            with self.assertRaises(ValueError):
                self.consumer.verify_inputs(p, bundle, False)
            for folder in ('historical-upgrade-fixtures', 'packages'):
                source = next((bundle/folder).glob('*.zip'))
                data = source.read_bytes()
                source.write_bytes(data + b'changed')
                with self.subTest(folder=folder), self.assertRaisesRegex(ValueError, 'hash'):
                    self.checker.check(bundle, directory, **pins)
                with self.assertRaisesRegex(ValueError, 'hash'):
                    self.consumer.verify_inputs(p, bundle, True)
                source.write_bytes(data)
            archive = next(directory.glob('*.zip'))
            original = p.sha(archive.read_bytes())
            archive.write_bytes(next(other_dir.glob('*.zip')).read_bytes())
            with self.assertRaisesRegex(ValueError, 'SHA256SUMS'):
                self.checker.check(bundle, directory, **pins)
            sums = directory/'SHA256SUMS'
            sums.write_bytes(sums.read_bytes().replace(original.encode(), p.sha(archive.read_bytes()).encode()))
            with self.assertRaisesRegex(ValueError, '便携包'):
                self.checker.check(bundle, directory, **(pins | dict(sums_sha256=p.sha(sums.read_bytes()))))
            probe.assert_not_called()

    def test_native_consumer_real_transactions_with_synthetic_processes(self):
        # 运行随包校验器的安装、幂等、故障及回退，绝不启动夹具程序。
        rid = p.current_platform()
        bundle, _, _ = self.native_inputs(rid)
        # 安装树包含完整摘要目录，避免在 Windows 的深层沙盒临时路径下越过 MAX_PATH。
        tmp = tempfile.TemporaryDirectory(dir=Path.cwd() if os.name == 'nt' and len(tempfile.gettempdir()) > 90 else None)
        self.addCleanup(tmp.cleanup)
        work = Path(tmp.name)/'private'
        output = bundle.parent/'report.json'

        def run(command, **options):
            exe = Path(command[0])
            self.assertTrue(exe.is_relative_to(work))
            env = options['env']
            self.assertNotIn('XUTILS_FIXTURE_PRIVATE', env)
            self.assertNotIn('LD_PRELOAD', env)
            self.assertEqual(env['PATH'], str(work/'path-poison'))
            if exe.parent.name.startswith('missing-') or 'LD_LIBRARY_PATH' in env:
                return subprocess.CompletedProcess(command, 1, b'', b'expected failure')
            version = '0.1.0' if exe.read_bytes().endswith(b'0.1.0') else '1.2.3'
            if '--json' in command:
                # 固定探针既有成功查询，也有预期的查找失败、无效输入、缺失文件和用法错误。
                code = {'pathx': 0, 'urlx': 0, 'exitx': 0, 'whichx': 1, 'dnsx': 3,
                        'portcheck': 3, 'driftx': 4, 'runx': 4, 'sizex': 4}.get(exe.stem, 2)
                error = None if code == 0 else dict(code='fixture_error', message='预期的探针错误')
                model = dict(tool=exe.stem, version=version, ok=code == 0, error=error)
                return subprocess.CompletedProcess(command, code, p.encoded(model), b'')
            self.assertIn(command[1:], (['--version'], ['--help']))
            text = f'{exe.stem} {version}' if '--version' in command else f'用法 {exe.stem}'
            return subprocess.CompletedProcess(command, 0, text.encode(), b'')

        args = ['consume-distribution.py', '--bundle', str(bundle), '--work', str(work), '--output', str(output), '--native-only']
        with (patch.object(sys, 'argv', args), patch.dict(os.environ, XUTILS_FIXTURE_PRIVATE='private'),
              patch.object(self.consumer.platform, 'platform', return_value='fixture'),
              patch.object(self.consumer.subprocess, 'run', side_effect=run), patch('builtins.print')):
            self.consumer.main()
        report = p.loads(output.read_bytes())
        self.assertTrue(report['ok'] and report['pathPoisonNotExecuted'])
        self.assertEqual((report['currentPackages'], report['historicalPackages'], report['nativeTools']), (30, 3, 30))
        self.assertEqual(report['checkedPlatforms'], [rid])
        self.assertEqual(len(report['verified']), 33)
        self.assertEqual({r['tool'] for r in report['installed']}, portable.TOOLS)
        self.assertEqual({r['tool'] for r in report['upgrades']}, {'whichx', 'retryx', 'proctree'})
        self.assertTrue(all(r['rollback'] and r['failedInstallUnchanged'] and r['userFilePreserved'] for r in report['upgrades']))
        self.assertNotEqual(report['dependencyFailure']['exitCode'], 0)

    def test_tampered_zip_even_with_new_checksums(self):
        for i, name in enumerate(['../extra', 'extra', 'bin/envx.exe', 'versions.json',
                                  'materials/envx/licenses/openssl.txt', 'materials/encx/relink/relink.py']):
            with self.subTest(name=name):
                directory = self.root/f'tampered-{i}'
                directory.mkdir()
                for path in self.output.glob('*.zip'):
                    target = directory/path.name
                    if 'linux' in path.name:
                        target.write_bytes(path.read_bytes())
                        continue
                    with zipfile.ZipFile(path) as src, zipfile.ZipFile(target, 'x') as dst:
                        for item in src.infolist():
                            data = src.read(item)
                            dst.writestr(item, b'x' * len(data) if item.filename == name else data)
                        if name not in src.namelist():
                            dst.writestr(name, b'extra')
                sums = [f'{p.sha(path.read_bytes())}  {path.name}\n' for path in sorted(directory.glob('*.zip'))]
                (directory/'SHA256SUMS').write_bytes(''.join(sums).encode())
                with patch.object(self.checker, 'subprocess') as processes, self.assertRaises(ValueError):
                    self.checker.check(self.bundle, directory, True)
                processes.run.assert_not_called()

    def test_bad_checksum_stops_smoke(self):
        directory = self.root/'bad-checksum'
        directory.mkdir()
        for path in self.output.glob('*.zip'):
            (directory/path.name).write_bytes(path.read_bytes())
        (directory/'SHA256SUMS').write_bytes(b'')
        with patch.object(self.checker, 'subprocess') as processes, self.assertRaisesRegex(ValueError, 'SHA256SUMS'):
            self.checker.check(self.bundle, directory, True)
        processes.run.assert_not_called()

    def test_loader_failure_reports_abi_only(self):
        failure = subprocess.CompletedProcess([], 1, stdout=b'', stderr=b'/private/location: GLIBCXX_3.4.34 not found')
        with tempfile.TemporaryDirectory() as work, patch.object(subprocess, 'run', return_value=failure), self.assertRaises(ValueError) as caught:
            self.checker.probe(Path(work), [dict(tool='headx', version='0.14.4', executable='bin/headx')])
        self.assertIn('GLIBCXX_3.4.34', str(caught.exception))
        self.assertNotIn('/private/location', str(caught.exception))

    def test_wrong_native_version(self):
        with patch.object(subprocess, 'run', return_value=subprocess.CompletedProcess([], 0, stdout=b'envx 0.1.0')):
            with self.assertRaisesRegex(ValueError, '--version'):
                self.checker.probe(self.root, [dict(tool='envx', version='1.2.3', executable='bin/envx')])


if __name__ == '__main__':
    unittest.main()
