"""验证版本差异接口，复用已有便携分发夹具，不启动探测程序。"""
import importlib.util
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.dont_write_bytecode = True
HERE = Path(__file__).resolve().parent
SCRIPT = HERE.parent/'version-diff.py'


def load(path):
    spec = importlib.util.spec_from_file_location(path.stem, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


diff = load(SCRIPT)
fixture = load(HERE/'portable-release.Tests.py')


class VersionDiffTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.inventory = self.root/'源码.json'
        self.index = self.root/'win-x64.tsv'
        self.snapshot = self.root/'安装.json'
        self.source = dict(schemaVersion=1, commit='a'*40, scope='source', ok=True, issues=[],
                           tools=[dict(tool=name, effectiveVersion='1.2.3', sourceIssues=[])
                                  for name in sorted(diff.versions.TOOLS)])
        self.index.write_bytes(''.join(f"{r['tool']}\t1.2.3\t{'c'*64}\twin-x64-20260101\n"
                                      for r in self.source['tools']).encode())
        self.capture = dict(schemaVersion=1, platform='windows', sourceCommit='b'*40, tools=[])
        self.measured = dict(tool='whichx', expectedVersion='1.2.3', actualVersion='1.2.3',
                             selectedPath='PRIVATE_PATH', status='matches-source-version', sha256='f'*64,
                             versionProbe=dict(exitCode=0, stdout='whichx 1.2.3\r\n', stderr='PRIVATE_STDERR'))

    def invoke(self, *extra, code=0, text=False):
        self.inventory.write_bytes(json.dumps(self.source).encode())
        self.snapshot.write_bytes(json.dumps(self.capture).encode())
        command = [sys.executable, '-B', '-X', 'utf8', SCRIPT, '--inventory', self.inventory,
                   '--platform', 'win-x64', *extra]
        if '--bundle' not in extra:
            command.extend(['--index', self.index])
        if not text:
            command.append('--json')
        result = subprocess.run(command, capture_output=True, cwd=self.root, timeout=30)
        self.assertEqual(result.returncode, code, result)
        self.assertNotIn(b'PRIVATE_', result.stdout+result.stderr)
        if code in (0, 1):
            self.assertFalse(result.stderr)
            return result.stdout.decode() if text else json.loads(result.stdout)
        self.assertTrue(result.stderr)
        self.assertFalse(result.stdout)

    def test_git_source_query(self):
        from argparse import Namespace
        args = Namespace(inventory=None, index=self.index, ref='HEAD~1', bundle=None,
                         platform='win-x64', installed=None, tool=['whichx'])
        with patch.object(diff.versions, 'audit', return_value=self.source) as audit:
            self.assertTrue(diff.compare(args)['ok'])
            audit.assert_called_once_with(HERE.parents[1], 'HEAD~1', scope='source')

    def test_index_only(self):
        report = self.invoke()
        self.assertTrue(report['ok'])
        self.assertEqual(len(report['tools']), len(diff.versions.TOOLS))
        self.assertEqual({r['recordedStatus'] for r in report['tools']}, {'not-requested'})
        self.assertIsNone(report['installationSourceCommit'])
        self.assertIn('whichx\t1.2.3\t1.2.3\t-\tnot-requested', self.invoke('--tool', 'whichx', text=True))

    def test_changed_tool_set_reports_both_sides(self):
        self.source['tools'] = [r for r in self.source['tools'] if r['tool'] != 'envx']
        self.source['tools'].append(dict(tool='newtool', effectiveVersion='1.2.3', sourceIssues=[]))
        report = self.invoke(code=1)
        self.assertEqual(report['differentTools'], 2)
        rows = {r['tool']: r for r in report['tools']}
        self.assertEqual(rows['newtool']['differences'], ['distribution-missing'])
        self.assertIsNone(rows['newtool']['packageSha256'])
        self.assertEqual(rows['envx']['differences'], ['source-missing'])
        self.assertIsNone(rows['envx']['sourceVersion'])
        self.invoke('--tool', 'whichx')
        self.invoke('--tool', 'newtool', code=1)
        self.invoke('--tool', 'envx', code=1)
        self.invoke('--tool', 'unknown', code=2)
        bundle = self.root/'旧批次'
        fixture.make_bundle(bundle)
        self.assertEqual(self.invoke('--bundle', bundle, code=1)['differentTools'], 2)

    def test_compare_against_current_source_not_old_status(self):
        self.capture['tools'] = [self.measured]
        args = ('--installed', self.snapshot, '--tool', 'whichx')
        self.measured.update(expectedVersion='1.2.2', status='version-drift')
        report = self.invoke(*args)
        self.assertEqual(report['installationSourceCommit'], 'b'*40)
        self.assertEqual(report['differentTools'], 0)
        source = next(row for row in self.source['tools'] if row['tool'] == self.measured['tool'])
        source['effectiveVersion'] = '1.2.4'
        self.index.write_bytes(self.index.read_bytes().replace(b'whichx\t1.2.3', b'whichx\t1.2.2'))
        report = self.invoke(*args, code=1)
        self.assertEqual(report['differentTools'], 1)
        self.assertEqual(report['tools'][0]['differences'], ['source-distribution-version',
                         'source-installation-version', 'distribution-installation-version'])

    def test_unavailable_is_not_success(self):
        self.capture['tools'] = [dict(self.measured, status='changed-during-probe'),
                                 dict(tool='envx', status='not-on-external-path'),
                                 dict(tool='logx', status='probe-timeout')]
        report = self.invoke('--installed', self.snapshot, code=1)
        self.assertEqual(report['differentTools'], len(diff.versions.TOOLS))
        self.assertEqual({r['recordedStatus'] for r in report['tools']},
                         {'changed-during-probe', 'missing-record', 'not-on-external-path', 'probe-timeout'})
        for row in report['tools']:
            self.assertEqual(row['differences'], ['installation-unavailable'])
            self.assertIsNone(row['installedVersion'])
            self.assertIsNone(row['installedSha256'])

    def test_bundle_does_not_compare_package_digest_or_historical(self):
        bundle = self.root/'离线 分发'
        fixture.make_bundle(bundle)
        args = ('--bundle', bundle, '--installed', self.snapshot, '--tool', 'whichx')
        self.capture['tools'] = [self.measured]
        report = self.invoke(*args, code=1)
        row = report['tools'][0]
        self.assertEqual(row['distributionVersion'], '1.2.3')
        self.assertEqual(row['differences'], ['distribution-installation-hash'])
        self.measured['sha256'] = row['artifactSha256']
        self.invoke(*args)
        (bundle/'packages/whichx-1.2.3-win-x64.zip').write_bytes(b'broken')
        self.invoke(*args, code=3)

    def test_reject_invalid_probe(self):
        for change in [dict(exitCode=False), dict(timedOut=True), dict(stdout='other 1.2.3')]:
            with self.subTest(change=change):
                self.capture['tools'] = [dict(self.measured, versionProbe=dict(self.measured['versionProbe'], **change))]
                self.invoke('--installed', self.snapshot, code=3)

    def test_reject_invalid_evidence(self):
        for key, override in [('platform', 'linux'), ('schemaVersion', True), ('tools', [self.measured]*2),
                              ('tools', [dict(self.measured, actualVersion='1.2.4')]),
                              ('tools', [dict(self.measured, tool='../other')])]:
            with self.subTest(key=key):
                original = self.capture[key]
                self.capture[key] = override
                self.invoke('--installed', self.snapshot, code=3)
                self.capture[key] = original
        self.invoke('--installed', self.root/'absent.json', code=4)
        invalid = self.root/'invalid.json'
        invalid.write_bytes(b'{"schemaVersion":1,"schemaVersion":2}')
        self.invoke('--installed', invalid, code=3)
        self.invoke('--ref', 'HEAD', code=2)
        self.source['tools'][0]['sourceIssues'] = ['PRIVATE_ISSUE']
        self.invoke('--tool', 'whichx', code=3)


if __name__ == '__main__':
    unittest.main()
