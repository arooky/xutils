"""用微型 PE/ELF 夹具验证便携包，不运行程序。"""
import hashlib
import sys
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch
import zipfile

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'scripts'))
import delivery as d
portable = d.verify.portable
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
                 currentPackages=len(tools) * len(p.PLATFORMS), historicalFixtures=0, artifacts=[])
    folder = 'packages'
    (bundle/folder).mkdir()
    version = '1.2.3'
    for tool in sorted(tools):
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
                payload['relink/relink.py'] = (ROOT/'scripts/encx-relink.py').read_bytes()
            dependencies.update(startupPerformance={'test': 1}, validatedSystem='testing',
                                buildOnlyPackages=['compiler'], actualRestoredPackages={'compiler': {}},
                                buildDependencyScope='build-only', components=[dict(component='openssl',
                                version='1', installedAbi='internal', spdxSha256='audit')])
            payload['dependencies.json'] = p.encoded(dependencies)
            path = f'{folder}/{tool}-{version}-{platform}.zip'
            sums[path] = p.build(meta, payload, bundle/path)
            index['artifacts'].append(dict(proof, historical=False, package=path, sha256=sums[path]))
    (bundle/'index.json').write_bytes(p.encoded(index))
    sums['index.json'] = p.sha(p.encoded(index))
    (bundle/'SHA256SUMS').write_bytes(''.join(f'{v}  {k}\n' for k, v in sums.items()).encode())
    return index



def prepare_fixture(bundle, out):
    with (patch.object(d, 'recipe', side_effect=lambda data: data),
          patch.object(d.ci, 'LIBICONV_SHA512', hashlib.sha512(b'relink').hexdigest())):
        return d.prepare(bundle, out, '2026.12.27')


class PortableTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.bundle = Path(temporary.name)/'bundle'
        self.output = self.bundle.parent/'out'

    def test_incompatible_bundle_cannot_be_repacked(self):
        make_bundle(self.bundle, headx_symbols=['GLIBCXX_3.4.34'])
        with self.assertRaisesRegex(ValueError, 'headx.*GLIBCXX_3.4.34'):
            prepare_fixture(self.bundle, self.output)
        self.assertFalse(self.output.exists())

    def test_complete_deterministic(self):
        make_bundle(self.bundle)
        digest = prepare_fixture(self.bundle, self.output)
        self.assertEqual(digest, prepare_fixture(self.bundle, self.bundle.parent/'again'))
        self.assertEqual(set(d.check(self.output, digest)['tools']), portable.TOOLS)
        with zipfile.ZipFile(next(self.output.glob('*.zip'))) as archive:
            doc = p.loads(archive.read('versions.json'))
            self.assertEqual(set(doc), {'tools', 'platform'})
            for row in doc['tools']:
                self.assertEqual(set(row), {'tool', 'version', 'sourceCommit', 'path', 'sha256'})
                deps = p.loads(archive.read(f"materials/{row['tool']}/dependencies.json"))
                self.assertNotIn('startupPerformance', deps)
                self.assertNotIn('validatedSystem', deps)
                self.assertFalse({'buildOnlyPackages', 'actualRestoredPackages', 'buildDependencyScope'} & deps.keys())
                self.assertEqual(deps['components'], [dict(component='openssl', version='1')])
            self.assertNotIn('materials/encx/relink/project-source.tar.gz', archive.namelist())
            self.assertIn('materials/encx/relink/port-recipe.zip', archive.namelist())

    def test_missing_relink_object_fails_in_final_package(self):
        make_bundle(self.bundle)
        prepare_fixture(self.bundle, self.output)
        stage = self.bundle.parent / 'stage'
        d.verify.unpack(next(self.output.glob('*.zip')).read_bytes(), 'win-x64', stage)
        (stage / 'materials/encx/relink/main.obj').unlink()
        with self.assertRaisesRegex(ValueError, '材料'):
            d.verify.check_payload(stage, 'win-x64')

    def test_packaging_rejects_changed_material_before_issuing_checksums(self):
        make_bundle(self.bundle)
        suite = d.suite
        for name in ('win-x64/materials/encx/relink/main.obj', 'linux-x64/materials/headx/dependencies.json'):
            output = self.output.with_name(Path(name).stem)
            def change(root, out, version):
                path = root / name
                data = path.read_bytes()
                path.write_bytes(data + b' ' if path.suffix == '.json' else data[:-1] + bytes([data[-1] ^ 1]))
                suite(root, out, version)

            with self.subTest(name=name), patch.object(d, 'suite', change):
                with self.assertRaisesRegex(ValueError, '原件'):
                    prepare_fixture(self.bundle, output)
                self.assertFalse(output.exists())

    def test_collected_files_must_match_verified_package_manifest(self):
        make_bundle(self.bundle)
        read = p.read_package
        for rid, tool, name in (
                ('win-x64', 'encx', 'relink/main.obj'),
                ('win-x64', None, 'libcrypto-3-x64.dll'),
                ('linux-x64', 'headx', 'headx'),
                ('linux-x64', 'headx', 'licenses/openssl.txt'),
                ('linux-x64', 'headx', 'third-party.json')):
            def changed(*args, **kwargs):
                meta, payload, digest = read(*args, **kwargs)
                if meta['platform'] == rid and name in payload and (tool is None or meta['tool'] == tool):
                    payload[name] += b' '
                return meta, payload, digest

            output = self.output.with_name(Path(name).name)
            with self.subTest(name=name), patch.object(p, 'read_package', changed):
                with self.assertRaisesRegex(ValueError, '原件'):
                    prepare_fixture(self.bundle, output)
                self.assertFalse(output.exists())

    def test_private_binary_stops_release_before_packaging(self):
        make_bundle(self.bundle)
        collect = portable.collect

        def dirty(bundle, rows, license_data, rid):
            files, expected = collect(bundle, rows, license_data, rid)
            if rid == 'win-x64':
                files['materials/encx/relink/main.obj'] += rb'C:\Users\private-name\build\main.cpp'
            return files, expected

        with patch.object(portable, 'collect', dirty), patch.object(d, 'suite') as suite:
            with self.assertRaisesRegex(ValueError, 'main.obj'):
                prepare_fixture(self.bundle, self.output)
            suite.assert_not_called()
        self.assertFalse(self.output.exists())

    def test_new_tool_and_missing_tool(self):
        tools = portable.TOOLS | {'another'}
        make_bundle(self.bundle, tools=tools)
        with patch.object(portable, 'TOOLS', tools):
            rows, _ = portable.verified_inputs(self.bundle)
            self.assertEqual(set(rows), {(tool, rid) for tool in tools for rid in p.PLATFORMS})
            with patch.object(portable, 'TOOLS', tools | {'missing'}), self.assertRaisesRegex(ValueError, '完整覆盖'):
                portable.verified_inputs(self.bundle)

    def test_conflicting_runtime_leaves_no_partial_output(self):
        make_bundle(self.bundle, conflict=True)
        with self.assertRaisesRegex(ValueError, '同名运行库'):
            prepare_fixture(self.bundle, self.output)
        self.assertFalse(self.output.exists())

    def test_reject_modified_input(self):
        index = make_bundle(self.bundle)
        (self.bundle/index['artifacts'][0]['package']).write_bytes(b'broken')
        with self.assertRaisesRegex(ValueError, 'hash'):
            prepare_fixture(self.bundle, self.output)
        self.assertFalse(self.output.exists())

    def test_reject_replacement_even_with_correct_count(self):
        make_bundle(self.bundle, tools=portable.TOOLS - {'envx'} | {'fake'})
        with self.assertRaisesRegex(ValueError, '完整覆盖'):
            prepare_fixture(self.bundle, self.output)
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


    def test_loader_failure_reports_abi_only(self):
        failure = subprocess.CompletedProcess([], 1, stdout=b'', stderr=b'/private/location: GLIBCXX_3.4.34 not found')
        with tempfile.TemporaryDirectory() as work, patch.object(subprocess, 'run', return_value=failure), self.assertRaises(ValueError) as caught:
            d.verify.probe(Path(work), [dict(tool='headx', version='0.14.4', path='bin/headx')])
        self.assertIn('GLIBCXX_3.4.34', str(caught.exception))
        self.assertNotIn('/private/location', str(caught.exception))

    def test_wrong_native_version(self):
        with patch.object(subprocess, 'run', return_value=subprocess.CompletedProcess([], 0, stdout=b'envx 0.1.0')):
            with self.assertRaisesRegex(ValueError, '--version'):
                d.verify.probe(self.output.parent, [dict(tool='envx', version='1.2.3', path='bin/envx')])


if __name__ == '__main__':
    unittest.main()
