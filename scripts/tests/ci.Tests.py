"""F10路由、只读默认权限、候选来源与包/索引篡改的正负回归。"""
import importlib.util
import copy
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.dont_write_bytecode = True
ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location('ci', ROOT/'scripts/ci.py')
ci = importlib.util.module_from_spec(spec)
spec.loader.exec_module(ci)
spec = importlib.util.spec_from_file_location('package_tests', ROOT/'scripts/tests/release-package.Tests.py')
fixtures = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixtures)
spec = importlib.util.spec_from_file_location('release_gate', ROOT/'scripts/release-gate.py')
gate = importlib.util.module_from_spec(spec)
spec.loader.exec_module(gate)


class Contract(unittest.TestCase):
    def test_workflow_routing_and_release_barrier(self):
        text = (ROOT/'.github/workflows/ci.yml').read_text()
        self.assertIn('permissions:\n  contents: read', text)
        self.assertEqual(text.count('contents: write'), 1)
        self.assertIn('needs: [contract, required]', text)
        self.assertIn("github.event_name == 'push' && startsWith(github.ref, 'refs/tags/')", text)
        self.assertIn("all(v['result']=='success'", text)
        self.assertIn('codex/f10-ci-negative-build', text)
        self.assertIn('codex/f10-ci-negative-package', text)
        self.assertNotIn('--clobber', text)
        self.assertEqual(text.count('gh release create'), 1)
        release = text.split('  release:', 1)[1]
        self.assertLess(release.index('python bundle/release-gate.py'), release.index('gh release create'))
        self.assertIn('if ($LASTEXITCODE) { exit $LASTEXITCODE }', release)
        self.assertEqual(sorted(p.name for p in (ROOT/'.github/workflows').glob('*.yml')), ['ci.yml'])
        consumer = text.split('  consumer:', 1)[1].split('  required:', 1)[0]
        for forbidden in ('actions/checkout@', 'setup-go@', 'setup-dotnet@', 'actions/cache@'):
            self.assertNotIn(forbidden, consumer)

    def test_known_history_is_distinct_and_three_stacks(self):
        self.assertEqual(set(ci.HISTORY), {'whichx', 'retryx', 'proctree'})
        for tool, (version, sha) in ci.HISTORY.items():
            self.assertRegex(sha, r'^[0-9a-f]{40}$')
            subprocess.run(['git', 'cat-file', '-e', sha+'^{commit}'], cwd=ROOT, check=True)
        self.assertEqual(len(ci.DOTNET)+len(ci.GO)+len(ci.CPP), 30)

    def test_branch_never_releases(self):
        for ref in ('refs/heads/master', 'refs/heads/codex/f10-ci', 'refs/pull/12/merge', 'refs/heads/codex/f10-ci-negative-build'):
            self.assertEqual(ci.route(ref, 'a'*40), {'release': False})

    def test_all_thirty_source_versions_parse(self):
        for tool in set(ci.DOTNET)|ci.GO|ci.CPP:
            with self.subTest(tool=tool):
                self.assertRegex(ci.source_version(tool), r'^\d+\.\d+\.\d+$')

    def test_direct_process_timing_preserves_raw_streams(self):
        with tempfile.TemporaryDirectory() as temp:
            build = ci.Build.__new__(ci.Build)
            build.logs = Path(temp)
            build.commands = []
            raw_out, raw_err = b'raw\r\n', '中文\n'.encode('utf-8')
            command = [sys.executable, '-c', f'import os; os.write(1, {raw_out!r}); os.write(2, {raw_err!r})']
            self.assertEqual(build.run(command, process_only=True), raw_out.decode('utf-8'))
            self.assertEqual((build.logs/'000.stdout').read_bytes(), raw_out)
            self.assertEqual((build.logs/'000.stderr').read_bytes(), raw_err)
            self.assertEqual(build.commands[0]['stdoutSha256'], ci.p.sha(raw_out))
            self.assertGreater(build.last_seconds, 0)
            self.assertIn('wait返回立即止', build.commands[0]['timingMethod'])

    def test_nativeaot_build_dependencies_are_explicit(self):
        for rid in ('win-x64', 'linux-x64'):
            for tool in ('whichx', 'kvx'):
                names = {'System.CommandLine/2.0.10', 'Microsoft.DotNet.ILCompiler/10.0.15',
                         f'runtime.{rid}.Microsoft.DotNet.ILCompiler/10.0.15', 'Microsoft.NET.ILLink.Tasks/10.0.15'}
                if tool == 'kvx':
                    names.add('YamlDotNet/18.1.0')
                actual = {name:dict(sha512='合成包hash') for name in names}
                details = ci.net_package_roles(actual, tool, rid)
                self.assertEqual(len(details['buildOnlyPackages']), 3)
                self.assertEqual(len(details['distributedManagedPackages']), 2 if tool == 'kvx' else 1)
                with self.assertRaises(ValueError):
                    ci.net_package_roles({**actual, 'Unknown.Package/1.0.0':dict(sha512='未知')}, tool, rid)
                bad = dict(actual); bad.pop('Microsoft.DotNet.ILCompiler/10.0.15'); bad['Microsoft.DotNet.ILCompiler/10.0.14'] = dict(sha512='错误版本')
                with self.assertRaises(ValueError):
                    ci.net_package_roles(bad, tool, rid)

    def test_vcpkg_status_versions_and_install_state(self):
        for key in ('Version', 'Version-Semver', 'Version-String', 'Version-Date'):
            text = f'Package: example\n{key}: 1.2.3\nPort-Version: 2\nArchitecture: x64-windows-static\nAbi: fixture-abi\nStatus: install ok installed\n'
            self.assertEqual(ci.installed_package(text, 'example', 'x64-windows-static')['version'], '1.2.3#2')
            with self.assertRaises(ValueError):
                ci.installed_package(text.replace('install ok installed', 'purge ok not-installed'), 'example', 'x64-windows-static')
            with self.assertRaises(ValueError):
                ci.installed_package(text, 'example', 'x64-linux')

    def test_exact_collection_source_and_path_guards(self):
        sha = 'a'*40
        rows = []
        for rid in ('win-x64', 'linux-x64'):
            for tool in set(ci.DOTNET)|ci.GO|ci.CPP:
                version = ci.source_version(tool)
                rows.append(dict(tool=tool, platform=rid, version=version, sourceCommit=sha,
                                 historical=False, package=f'packages/{tool}-{version}-{rid}.zip'))
            for tool, (version, source) in ci.HISTORY.items():
                rows.append(dict(tool=tool, platform=rid, version=version, sourceCommit=source,
                                 historical=True, package=f'historical-upgrade-fixtures/{tool}-{version}-{rid}.zip'))
        ci.validate_collection(rows, sha)
        mutations = [(0, 'tool', 'unknownx'), (0, 'sourceCommit', 'b'*40),
                     (0, 'package', '../outside.zip'), (30, 'sourceCommit', 'c'*40),
                     (30, 'version', '9.9.9'), (30, 'historical', 'true')]
        for i, key, value in mutations:
            bad = copy.deepcopy(rows); bad[i][key] = value
            with self.subTest(key=key, value=value), self.assertRaises(ValueError):
                ci.validate_collection(bad, sha)
        # 同步改包路径仍不能把其他版本包冒充当前源码版本。
        bad = copy.deepcopy(rows)
        bad[0]['version'] = '99.0.0'
        bad[0]['package'] = f'packages/{bad[0]["tool"]}-99.0.0-{bad[0]["platform"]}.zip'
        with self.assertRaisesRegex(ValueError, '源码声明'):
            ci.validate_collection(bad, sha)

    def test_malformed_unknown_tags_rejected(self):
        for ref in ('refs/tags/pathx-v1', 'refs/tags/pathx-v1.2.3-rc', 'refs/tags/unknownx-v1.2.3', 'refs/tags/pathx-v01.2.3'):
            with self.assertRaises(ValueError):
                ci.route(ref, 'a'*40)

    def test_annotated_exact_sha_and_source_version(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            project = root/'Pathx.csproj'
            project.write_text('<Project><Version>0.1.0</Version></Project>')
            def git(*args):
                return subprocess.check_output(['git', '-c', 'user.name=F10 Test', '-c', 'user.email=f10@example.invalid', *args], cwd=root, text=True).strip()
            git('init', '-q'); git('add', '.'); git('commit', '-qm', '合成夹具')
            sha = git('rev-parse', 'HEAD')
            git('tag', '-a', 'pathx-v0.1.0', '-m', '合成标签，仅临时仓库')
            git('tag', 'pathx-v0.2.0')
            with patch.object(ci, 'ROOT', root), patch.object(ci, 'DOTNET', {'pathx': project}):
                self.assertTrue(ci.route('refs/tags/pathx-v0.1.0', sha)['release'])
                with self.assertRaises(ValueError):
                    ci.route('refs/tags/pathx-v0.1.0', 'b'*40)
                with self.assertRaises(ValueError):
                    ci.route('refs/tags/pathx-v0.2.0', sha)
                project.write_text('<Project><Version>9.9.9</Version></Project>')
                with self.assertRaises(ValueError):
                    ci.route('refs/tags/pathx-v0.1.0', sha)

    def test_candidate_absent_tag_not_forged(self):
        obj = fixtures.PackageTests()
        obj.setUp()
        try:
            meta, payload, _ = ci.p.read_package(obj.one)
            meta.update(releaseKind='candidate', tagCommit=None)
            proof = ci.p.loads(payload['provenance.json']); proof['tagCommit'] = None
            payload['provenance.json'] = ci.p.encoded(proof)
            payload.pop('manifest.json'); payload.pop('.package.zip')
            out = obj.base/'candidate.zip'
            ci.p.build(meta, payload, out)
            accepted, _, _ = ci.p.read_package(out)
            self.assertIsNone(accepted['tagCommit'])
            invalid = dict(accepted); invalid.pop('releaseKind')
            with self.assertRaises(ValueError):
                ci.p.metadata(invalid)
        finally:
            obj.doCleanups()


class RemoteReleaseTagTests(unittest.TestCase):
    repo = 'example/xutils'
    tag = 'pathx-v0.1.0'
    commit = 'a'*40
    outer = '1'*40
    inner = '2'*40

    def documents(self):
        return {
            f'repos/{self.repo}/git/ref/tags/{self.tag}': dict(ref='refs/tags/'+self.tag, object=dict(type='tag', sha=self.outer)),
            f'repos/{self.repo}/git/tags/{self.outer}': dict(sha=self.outer, tag=self.tag, object=dict(type='commit', sha=self.commit)),
        }

    def check(self, documents):
        return gate.remote_tag(self.repo, self.tag, self.commit, lambda endpoint:documents[endpoint])

    def test_exact_remote_annotated_commit(self):
        self.assertEqual(self.check(self.documents())['commit'], self.commit)
        documents = self.documents()
        documents[f'repos/{self.repo}/git/tags/{self.outer}']['object'] = dict(type='tag', sha=self.inner)
        documents[f'repos/{self.repo}/git/tags/{self.inner}'] = dict(sha=self.inner, tag='nested', object=dict(type='commit', sha=self.commit))
        self.assertEqual(len(self.check(documents)['chain']), 2)

    def test_moved_remote_tag_blocks_release(self):
        documents = self.documents()
        documents[f'repos/{self.repo}/git/tags/{self.outer}']['object']['sha'] = 'b'*40
        with self.assertRaisesRegex(ValueError, '已移动'):
            self.check(documents)

    def test_lightweight_and_unknown_objects_rejected(self):
        documents = self.documents()
        documents[f'repos/{self.repo}/git/ref/tags/{self.tag}']['object'] = dict(type='commit', sha=self.commit)
        with self.assertRaisesRegex(ValueError, '轻量'):
            self.check(documents)
        documents = self.documents()
        documents[f'repos/{self.repo}/git/tags/{self.outer}']['object']['type'] = 'tree'
        with self.assertRaisesRegex(ValueError, '未知'):
            self.check(documents)

    def test_remote_tag_cycle_rejected(self):
        documents = self.documents()
        documents[f'repos/{self.repo}/git/tags/{self.outer}']['object'] = dict(type='tag', sha=self.inner)
        documents[f'repos/{self.repo}/git/tags/{self.inner}'] = dict(sha=self.inner, tag='nested', object=dict(type='tag', sha=self.outer))
        with self.assertRaisesRegex(ValueError, '循环'):
            self.check(documents)

    def test_candidate_packages_cannot_be_formal_release(self):
        with tempfile.TemporaryDirectory() as temp:
            bundle = Path(temp)
            (bundle/'index.json').write_text('{}', encoding='utf-8')
            rows = [dict(tool='pathx', version='0.1.0', tag=self.tag, platform=rid, historical=False,
                         sourceCommit=self.commit, tagCommit=self.commit, package=rid+'.zip', sha256='b'*64)
                    for rid in ('win-x64', 'linux-x64')]
            with patch.object(gate.p, 'verify_bundle', return_value=dict(artifacts=rows)), patch.object(gate.p, 'read_package', return_value=(dict(releaseKind='candidate'), {}, 'b'*64)):
                with self.assertRaisesRegex(ValueError, '候选包'):
                    gate.verified_release(bundle, self.tag, self.commit)
            with patch.object(gate.p, 'verify_bundle', return_value=dict(artifacts=rows)), patch.object(gate.p, 'read_package', return_value=(dict(releaseKind='release'), {}, 'b'*64)):
                self.assertEqual(len(gate.verified_release(bundle, self.tag, self.commit)['assets']), 2)

    def test_bundle_hash_identity_and_negative_control(self):
        obj = fixtures.PackageTests(); obj.setUp()
        try:
            bundle = obj.base/'bundle'; bundle.mkdir(); (bundle/'packages').mkdir()
            target = bundle/'packages/testx-0.1.0.zip'; target.write_bytes(obj.one.read_bytes())
            meta, _, _ = ci.p.read_package(target)
            row = {k:meta[k] for k in ('tool', 'version', 'platform', 'sourceCommit', 'tag', 'tagCommit', 'artifactSha256')}
            row.update(package='packages/'+target.name, sha256=ci.p.sha(target.read_bytes()), historical=False)
            ci.finish_bundle(bundle, [row], 1, 0)
            self.assertEqual(ci.p.verify_bundle(bundle, current=1, historical=0)['currentPackages'], 1)
            original = (bundle/'index.json').read_bytes()
            value = ci.p.loads(original); value['artifacts'][0]['sourceCommit'] = 'c'*40
            (bundle/'index.json').write_bytes(ci.p.encoded(value))
            with self.assertRaises(ValueError):
                ci.p.verify_bundle(bundle, current=1, historical=0)
            # 即使同步索引hash，来源与真实包不一致仍拒绝。
            sums = (bundle/'SHA256SUMS').read_text().replace(ci.p.sha(original), ci.p.sha((bundle/'index.json').read_bytes()))
            (bundle/'SHA256SUMS').write_text(sums)
            with self.assertRaises(ValueError):
                ci.p.verify_bundle(bundle, current=1, historical=0)
            (bundle/'index.json').write_bytes(original)
            ci.finish_bundle(bundle, [row], 1, 0)
            target.write_bytes(target.read_bytes()+b'F10 tampered')
            with self.assertRaises(ValueError):
                ci.p.verify_bundle(bundle, current=1, historical=0)
        finally:
            obj.doCleanups()


class PackageTamperControlTests(unittest.TestCase):
    def create_inputs(self, root):
        sha = os.environ.get('GITHUB_SHA') or subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip()
        inputs = root/'inputs'
        for rid in ('win-x64', 'linux-x64'):
            bundle = inputs/rid/'bundle'
            (bundle/'packages').mkdir(parents=True)
            (bundle/'historical-upgrade-fixtures').mkdir()
            rows = []
            items = [(tool, ci.source_version(tool), sha, False) for tool in sorted(set(ci.DOTNET)|ci.GO|ci.CPP)]
            items += [(tool, version, source, True) for tool, (version, source) in ci.HISTORY.items()]
            for tool, version, source, historic in items:
                exe = tool+('.exe' if rid == 'win-x64' else '')
                binary = fixtures.binary(rid)+tool.encode()
                meta = dict(format=2, tool=tool, version=version, platform=rid, sourceCommit=source,
                            tag=tool+'-v'+version, tagCommit=None, releaseKind='candidate',
                            executable=exe, artifactSha256=ci.p.sha(binary))
                proof = {key:meta[key] for key in ('tool', 'version', 'platform', 'sourceCommit', 'tag', 'tagCommit', 'artifactSha256')}
                proof['fixtureOnly'] = True
                payload = {exe:binary, 'LICENSE':b'MIT fixture', 'README.zh-CN.md':'合成单元夹具，不执行'.encode(),
                           'provenance.json':ci.p.encoded(proof), 'dependencies.json':b'{}', 'third-party.json':b'[]'}
                if tool == 'encx' and rid == 'win-x64':
                    payload.update({name:b'fixture' for name in ci.p.RELINK})
                if tool == 'watchfile' and rid == 'win-x64':
                    payload['libcrypto-3-x64.dll'] = b'fixture'
                relative = ('historical-upgrade-fixtures' if historic else 'packages')+f'/{tool}-{version}-{rid}.zip'
                digest = ci.p.build(meta, payload, bundle/relative)
                rows.append(dict(tool=tool, version=version, platform=rid, sourceCommit=source, tag=meta['tag'],
                                 tagCommit=None, artifactSha256=meta['artifactSha256'], package=relative, sha256=digest, historical=historic))
            ci.finish_bundle(bundle, rows, 30, 3)
        return inputs

    def test_real_aggregate_subprocess_hash_rejection_and_clean_recheck(self):
        # 单元夹具验证编排；Actions中本入口必须使用同轮原生构建的真实66包，不能用这些合成头。
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            inputs = self.create_inputs(root)
            evidence = root/'evidence'
            ci.tamper_check(inputs, evidence)
            report = ci.read(evidence/'report.json')
            self.assertTrue(report['ok'])
            self.assertEqual([row['exitCode'] for row in report['commands']], [0, 1, 0])
            self.assertTrue(report['badPackageResult']['hashMismatch'])
            self.assertTrue(report['badPackageResult']['noPublishableIndex'])
            self.assertTrue(report['originalInputsUnchanged'])
            self.assertEqual(report['cleanIndexSha256Before'], report['cleanIndexSha256After'])
            self.assertNotEqual(report['tamper']['originalPackageSha256'], report['tamper']['badPackageSha256'])

    def test_bad_acceptance_or_unrelated_failure_never_passes_control(self):
        real_run = subprocess.run
        for code, stderr in ((0, b''), (1, b'unrelated failure')):
            with self.subTest(code=code), tempfile.TemporaryDirectory() as temp:
                root = Path(temp)
                inputs = self.create_inputs(root)
                evidence = root/'evidence'
                def run(command, **kwargs):
                    if '--inputs' in command and 'bad-inputs' in command[command.index('--inputs')+1]:
                        return subprocess.CompletedProcess(command, code, b'', stderr)
                    return real_run(command, **kwargs)
                with patch.object(ci.subprocess, 'run', side_effect=run):
                    with self.assertRaisesRegex(ValueError, '明确hash拒绝'):
                        ci.tamper_check(inputs, evidence)
                self.assertFalse(ci.read(evidence/'report.json')['ok'])


if __name__ == '__main__':
    unittest.main(verbosity=2)
