"""T11外部专项的来源、证据拒绝与真实有界收容正负控制。"""
import copy
import importlib.util
import json
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location('execution_boundaries', ROOT / 'scripts/execution-boundaries.py')
gate = importlib.util.module_from_spec(spec)
spec.loader.exec_module(gate)


class ContractTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix='t11-')
        self.root = Path(self.temp.name)

    def tearDown(self):
        self.temp.cleanup()

    def test_timex_stderr_preserves_each_stream_without_global_order(self):
        out, err = gate.OUT, gate.ERR
        # Linux 上 exit-126、exit-127 的实测顺序。另覆盖两路都有分段的情况。
        merged = out[:65536] + err + out[65536:]
        for data in (out + err, err + out, merged, err[:3] + out[:7] + err[3:] + out[7:]):
            self.assertTrue(gate.timex_streams_match(data))
        invalid = {
            '丢失末字节': merged[:-1],
            '重复末字节': merged + merged[-1:],
            '等长替换': merged[:65536] + b'!' + merged[65537:],
            '等长重复整路': out + out,
            'stdout 内乱序': out[:2][::-1] + merged[2:],
            'stderr 内乱序': merged[:65536] + err[:2][::-1] + merged[65538:],
        }
        for reason, data in invalid.items():
            with self.subTest(reason=reason):
                self.assertFalse(gate.timex_streams_match(data))

    def test_source_versions_ignore_comments_but_reject_real_duplicates(self):
        cases = [
            ('retryx', 'xutils-go/internal/retryx/core/report.go', '// Version = "0.0.1"\n',
             'const Version = "0.4.2"\n', '', '0.4.2'),
            ('watchfile', 'xutils-cpp/apps/watchfile/CMakeLists.txt', '# set(WATCHFILE_VERSION_VALUE "0.0.1")\n',
             'set(WATCHFILE_VERSION_VALUE "0.8.4")\n',
             'target_compile_definitions(watchfile PRIVATE WATCHFILE_VERSION="${WATCHFILE_VERSION_VALUE}")\n', '0.8.4'),
        ]
        for tool, relative, comment, declaration, injection, expected in cases:
            with self.subTest(tool=tool):
                source = self.root / relative
                source.parent.mkdir(parents=True)
                source.write_text(comment + declaration + injection, encoding='utf-8')
                with patch.object(gate, 'ROOT', self.root):
                    self.assertEqual(gate.source_version(tool), expected)
                    source.write_text(declaration * 2 + injection, encoding='utf-8')
                    with self.assertRaises(ValueError):
                        gate.source_version(tool)

    def fixture(self):
        evidence = self.root / 'build.log'
        evidence.write_text('合成来源，只验输入校验，不冒充产品构建', encoding='utf-8')
        data = dict(schema=1, platform='win-x64' if os.name == 'nt' else 'linux-x64', source_sha=gate.git('rev-parse', 'HEAD'), source_trees=gate.source_trees('HEAD'), build_evidence=[dict(path=str(evidence), sha256=gate.digest(evidence))], tools={name: dict(path=str(Path(sys.executable).resolve()), sha256=gate.digest(sys.executable), configuration='native-aot' if name in ('timex', 'runx') else 'release') for name in gate.TOOLS})
        return data

    def test_manifest_requires_six_native_matching_source_and_hash(self):
        good = self.fixture()
        path = self.root / 'manifest.json'
        gate.save(path, good)
        self.assertEqual(set(gate.manifest(path)['tools']), set(gate.TOOLS))
        variants = []
        item = copy.deepcopy(good); del item['tools']['watchfile']; variants.append(item)
        item = copy.deepcopy(good); item['platform'] = 'linux-x64' if os.name == 'nt' else 'win-x64'; variants.append(item)
        item = copy.deepcopy(good); item['tools']['runx']['sha256'] = '0'*64; variants.append(item)
        item = copy.deepcopy(good); item['tools']['runx']['configuration'] = 'debug'; variants.append(item)
        item = copy.deepcopy(good); item['source_trees']['global.json'] = '0'*40; variants.append(item)
        item = copy.deepcopy(good); item['build_evidence'] = []; variants.append(item)
        item = copy.deepcopy(good); item['build_evidence'][0]['sha256'] = '0'*64; variants.append(item)
        for data in variants:
            with self.subTest(data=data):
                gate.save(path, data)
                with self.assertRaises((ValueError, KeyError)):
                    gate.manifest(path)

    def test_per_tool_build_identity_preserves_only_proven_equivalent_inputs(self):
        data = self.fixture()
        data['schema'] = 2
        for tool, item in data['tools'].items():
            item['source_sha'] = data['source_sha']
            item['source_trees'] = {name: data['source_trees'][name] for name in gate.tool_inputs(tool)}
        path = self.root / 'per-tool.json'
        gate.save(path, data)
        self.assertEqual(gate.manifest(path)['schema'], 2)
        for tool in gate.TOOLS:
            bad = copy.deepcopy(data)
            key = gate.tool_inputs(tool)[0]
            bad['tools'][tool]['source_trees'][key] = '0'*40
            gate.save(path, bad)
            with self.assertRaises(ValueError):
                gate.manifest(path)
        bad = copy.deepcopy(data)
        bad['tools']['timex']['source_trees'] = {'xutils-go': data['source_trees']['xutils-go']}
        gate.save(path, bad)
        with self.assertRaises(ValueError):
            gate.manifest(path)

    def test_real_worker_success_control(self):
        # 本平台真实解释器夹具完成才可通过；这不是六产品业务验收。
        root = self.root / 'good'
        request = dict(root=str(root), tool='control', case='control-success')
        result = gate.execute_case(request)
        self.assertTrue(result['passed'])
        result = gate.read(root / 'case.json')
        self.assertTrue(result['passed'])
        self.assertTrue(result['containment_after_observation']['passed'])

    def test_real_timeout_and_output_limit_fail_and_contain_owned_tree(self):
        for case, seconds in [('control-timeout', 2), ('control-output', 6), ('control-mid-publish', 2)]:
            with self.subTest(case=case):
                root = self.root / case
                result = gate.execute_case(dict(tool='control', case=case, root=str(root)), seconds=seconds)
                self.assertFalse(result['passed'])
                self.assertIn(result['status'], ('failed', 'timeout'))
                self.assertTrue((root / 'control-pids.json').is_file(), '负控制必须真正发布所属身份')
                for record in gate.read(root / 'control-pids.json'):
                    process = gate.from_record(record)
                    self.assertFalse(process.alive(), '负控制后仍有本次父子进程')
                    process.close()
                self.assertTrue((root / 'emergency-containment.json').is_file())
                if case == 'control-mid-publish' and os.name != 'nt':
                    cleanup = gate.read(root / 'emergency-containment.json')
                    self.assertTrue(any(row['active_before_containment'] and not row['active_after_containment'] for row in cleanup['records']), '脱离外层进程组的自建leaf必须由创建身份兜底实际收容，不能只靠killpg而假绿')
                if case == 'control-output':
                    self.assertGreater((root / 'stdout.bin').stat().st_size, gate.OUTPUT_LIMIT)
                    self.assertFalse((root / 'overflow.bin').exists(), '负控必须来自真实子stdout')

    @unittest.skipUnless(os.name == 'nt', '无窗口console API仅Windows适用；Linux信号另由原生专项验收')
    def test_windows_signal_console_is_allocated_without_window(self):
        result = gate.execute_case(dict(tool='control', case='control-hidden-console', root=str(self.root / 'hidden-console')))
        self.assertTrue(result['passed'])
        self.assertEqual(result['observation']['console']['mode'], 'ALLOC_CONSOLE_MODE_NO_WINDOW')
        self.assertFalse(result['observation']['console']['visible'])

    def test_creation_identity_mismatch_refuses_unrelated_live_process(self):
        import subprocess
        root = self.root / 'identity'
        root.mkdir()
        child = subprocess.Popen([sys.executable, str(ROOT / 'scripts/execution-boundaries.py'), '_helper', 'leaf', str(root)], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0)
        record = gate.wait_file(root / 'leaf.json', child)
        actual = gate.from_record(record)
        try:
            wrong = dict(record, created=record['created'] + '-wrong')
            unrelated = gate.from_record(wrong)
            self.assertFalse(unrelated.alive())
            unrelated.close()
            self.assertTrue(actual.alive(), '创建身份不匹配时不得误杀同号活进程')
        finally:
            actual.close()
            child.wait(timeout=3)

    def test_corrupt_parent_record_does_not_skip_independent_leaf_containment(self):
        import subprocess
        root = self.root / 'corrupt'
        root.mkdir()
        child = subprocess.Popen([sys.executable, str(ROOT / 'scripts/execution-boundaries.py'), '_helper', 'leaf', str(root)], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0)
        record = gate.wait_file(root / 'leaf.json', child)
        (root / 'pids.json').write_text('{damaged', encoding='utf-8')
        errors = gate.contain(root)
        self.assertTrue(errors, '损坏身份必须披露')
        process = gate.from_record(record)
        self.assertFalse(process.alive(), '损坏父记录不得跳过独立leaf身份收容')
        process.close()
        child.wait(timeout=3)

    def test_verify_rejects_failure_missing_duplicate_and_tampered_original(self):
        rows = []
        gate.save(self.root / 'manifest.json', self.fixture())
        for tool, case in gate.cases():
            folder = self.root / (tool + '-' + case)
            folder.mkdir()
            detail = dict(tool=tool, case=case, passed=True, containment_after_observation={'passed': True})
            for name in ('request.json', 'worker.stdout', 'worker.stderr', 'observed.json'):
                (folder / name).write_text('合成原件', encoding='utf-8')
            commands = []
            for label in ('version', 'help') if case == 'identity' else ('product',):
                command = dict(argv=[str(Path(sys.executable).resolve()), '--' + label], exit_code=0)
                for channel in ('stdin', 'stdout', 'stderr'):
                    name = label + '.' + channel
                    (folder / name).write_bytes(b'synthetic')
                    command[channel] = name
                commands.append(command)
            gate.save(folder / 'commands.json', commands)
            gate.save(folder / 'case.json', detail)
            rows.append(dict(tool=tool, case=case, passed=True, status='passed', exit_code=0, observation=detail))
        files = {path.relative_to(self.root).as_posix(): gate.digest(path) for path in self.root.rglob('*') if path.is_file()}
        report = dict(schema=1, sha=gate.git('rev-parse', 'HEAD'), build_source_sha=gate.git('rev-parse', 'HEAD'), source_trees=gate.source_trees('HEAD'), platform='win-x64' if os.name == 'nt' else 'linux-x64', source_stable=True, input_files={name: gate.digest(ROOT / name) for name in ('scripts/execution-boundaries.py', 'scripts/regression.py', 'scripts/regression-checks.json', 'scripts/version-index.py')}, cases=rows, files=files, ok=True)
        gate.save(self.root / 'report.json', report)
        self.assertEqual(gate.verify(self.root), 0)
        variants = [dict(report, ok=False), dict(report, source_stable=False), dict(report, cases=rows[:-1]), dict(report, cases=rows+[rows[0]]), dict(report, files={})]
        wrong = copy.deepcopy(report); wrong['files']['/absolute-outside.bin'] = '0'*64; variants.append(wrong)
        wrong = copy.deepcopy(report); wrong['cases'][0]['observation']['passed'] = False; variants.append(wrong)
        wrong = copy.deepcopy(report); del wrong['files'][next(key for key in files if key.endswith('/case.json'))]; variants.append(wrong)
        wrong = copy.deepcopy(report); del wrong['files'][next(key for key in files if key.endswith('/version.stdout'))]; variants.append(wrong)
        wrong = copy.deepcopy(report); del wrong['input_files']['scripts/version-index.py']; variants.append(wrong)
        wrong = copy.deepcopy(report); wrong['input_files']['scripts/version-index.py'] = '0'*64; variants.append(wrong)
        for bad in variants:
            gate.save(self.root / 'report.json', bad)
            with self.assertRaises(ValueError):
                gate.verify(self.root)
        gate.save(self.root / 'report.json', report)
        first = self.root / (rows[0]['tool'] + '-' + rows[0]['case']) / 'observed.json'
        first.write_text('篡改原件', encoding='utf-8')
        with self.assertRaises(ValueError):
            gate.verify(self.root)


if __name__ == '__main__':
    unittest.main(verbosity=2)
