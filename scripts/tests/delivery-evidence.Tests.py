"""来源校验回归：真实Git提交闭包与原始证据正负例，不运行产品业务。"""
import copy
import importlib.util
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.dont_write_bytecode = True
spec = importlib.util.spec_from_file_location('delivery', Path(__file__).parents[1] / 'delivery-evidence.py')
d = importlib.util.module_from_spec(spec)
spec.loader.exec_module(d)


class EvidenceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temp = tempfile.TemporaryDirectory(prefix='xutils-f11-regressions-')
        cls.repo = Path(cls.temp.name)
        def git(*args):
            return subprocess.check_output(['git', '-C', str(cls.repo), *args], stderr=subprocess.DEVNULL).decode().strip()
        cls.git = staticmethod(git)
        git('init', '-q')
        git('config', 'user.name', 'F11回归')
        git('config', 'user.email', 'f11@example.invalid')
        cls.put('xutils-go/go.mod', 'module github.com/xutils/xutils-go\n\ngo 1.26\n')
        cls.put('xutils-go/cmd/portcheck/main.go', 'package main\nimport "github.com/xutils/xutils-go/internal/portcheck/core"\nfunc main() {}\n')
        cls.put('xutils-go/internal/portcheck/core/report.go', 'package core\nconst (\n Version = "0.4.0"\n)\n')
        cls.put('xutils-go/internal/portcheck/core/platform_windows.go', 'package core\n')
        cls.put('xutils-go/internal/portcheck/core/template.txt', '模板资源\n')
        cls.put('xutils-go/internal/portcheck/core/embedded/resource.txt', '嵌入资源\n')
        cls.put('xutils-go/internal/portcheck/core/embed.go', 'package core\nimport _ "embed"\n//go:embed embedded\nvar template string\n')
        cls.put('xutils-go/internal/portcheck/core/testdata/helper/main.go', 'package main\n')
        cls.put('xutils-cpp/CMakeLists.txt', 'cmake_minimum_required(VERSION 3.20)\n')
        git('add', '.')
        git('commit', '-qm', '初始发布源码')
        cls.tagsha = git('rev-parse', 'HEAD')
        git('tag', '-a', 'portcheck-v0.4.0', '-m', '发布')
        git('tag', '-a', 'ownx-v0.10.0', '-m', '发布')
        cls.put('docs/change.md', '仅文档\n')
        git('add', '.')
        git('commit', '-qm', '后续文档')
        cls.buildsha = git('rev-parse', 'HEAD')
        cls.inputs = d.go_inputs(cls.repo, cls.buildsha, 'portcheck')
        cls.entry = dict(tool='portcheck', platform='windows', version='0.4.0', sourceCommit=cls.buildsha,
                         tag='portcheck-v0.4.0', tagCommit=cls.tagsha, sha256='a' * 64, path='unused')
        cls.proof = dict(kind='go-transitive-inputs-v1', tagCommit=cls.tagsha,
                         actualBuildSha=cls.buildsha, inputs=cls.inputs)
        cls.raw = cls.repo / 'raw.json'
        cls.raw.write_text(json.dumps(dict(actualBuildSha=cls.buildsha,
                           artifact=dict(path='old/portcheck.exe', sha256=cls.entry['sha256']))), encoding='utf-8')
        cls.binding = dict(kind='original-json', document=dict(path=str(cls.raw), sha256=d.digest(cls.raw)),
                           buildPointer='/actualBuildSha', artifactPointer='/artifact', hashPointer='/sha256', pathPointer='/path')

    @classmethod
    def put(cls, path, value):
        p = cls.repo / path
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(value, encoding='utf-8')

    @classmethod
    def tearDownClass(cls):
        cls.temp.cleanup()

    def test_equivalent_descendant(self):
        self.assertTrue(d.verify_equivalence(self.repo, self.entry, self.proof)['ok'])

    def test_cpp_entire_tree_equivalent(self):
        entry = dict(self.entry, tool='ownx', tag='ownx-v0.10.0')
        proof = dict(self.proof, kind='cpp-entire-tree-v1', inputs={'xutils-cpp': self.git('rev-parse', self.buildsha + ':xutils-cpp')})
        self.assertTrue(d.verify_equivalence(self.repo, entry, proof)['ok'])
        proof['inputs']['xutils-cpp'] = '0' * 40
        with self.assertRaises(ValueError):
            d.verify_equivalence(self.repo, entry, proof)

    def test_transitive_and_platform_and_resource_inputs(self):
        for path in ['internal/portcheck/core/report.go', 'internal/portcheck/core/platform_windows.go',
                     'internal/portcheck/core/template.txt', 'go.mod']:
            self.assertIn('xutils-go/' + path, self.inputs)
        self.assertIn('xutils-go/internal/portcheck/core/embedded/resource.txt', self.inputs)
        self.assertNotIn('xutils-go/internal/portcheck/core/testdata/helper/main.go', self.inputs)

    def test_missing_input_is_rejected(self):
        proof = copy.deepcopy(self.proof)
        proof['inputs'].pop('xutils-go/internal/portcheck/core/template.txt')
        with self.assertRaisesRegex(ValueError, '缺失|不一致'):
            d.verify_equivalence(self.repo, self.entry, proof)

    def test_forged_blob_is_rejected(self):
        proof = copy.deepcopy(self.proof)
        proof['inputs']['xutils-go/go.mod'] = '0' * 40
        with self.assertRaises(ValueError):
            d.verify_equivalence(self.repo, self.entry, proof)

    def test_wrong_build_sha_rejected(self):
        proof = dict(self.proof, actualBuildSha=self.tagsha)
        with self.assertRaisesRegex(ValueError, '提交'):
            d.verify_equivalence(self.repo, self.entry, proof)

    def test_wrong_tag_sha_rejected(self):
        with self.assertRaisesRegex(ValueError, '提交'):
            d.verify_equivalence(self.repo, self.entry, dict(self.proof, tagCommit='0' * 40))

    def test_wrong_tool_equivalence_rejected(self):
        with self.assertRaisesRegex(ValueError, '规则'):
            d.verify_equivalence(self.repo, dict(self.entry, tool='dnsx'), self.proof)

    def test_original_same_artifact_bound(self):
        self.assertTrue(d.original_binding(self.binding, self.entry))

    def test_wrong_artifact_hash_rejected(self):
        with self.assertRaisesRegex(ValueError, 'hash'):
            d.original_binding(self.binding, dict(self.entry, sha256='b' * 64))

    def test_wrong_tool_original_rejected(self):
        with self.assertRaisesRegex(ValueError, '工具'):
            d.original_binding(self.binding, dict(self.entry, tool='dnsx'))

    def test_wrong_source_original_rejected(self):
        with self.assertRaisesRegex(ValueError, 'SHA'):
            d.original_binding(self.binding, dict(self.entry, sourceCommit='0' * 40))

    def test_tampered_raw_document_rejected(self):
        proof = copy.deepcopy(self.binding)
        proof['document']['sha256'] = '0' * 64
        with self.assertRaisesRegex(ValueError, '证据hash'):
            d.original_binding(proof, self.entry)

    def test_version_drift_rejected(self):
        entry = dict(self.entry, version='9.9.9')
        inventory = dict(tools=[dict(tool='portcheck', effectiveVersion='0.4.0', tag=self.entry['tag'], tagCommit=self.tagsha)])
        self.assertFalse(d.verify_entry(self.repo, entry, inventory, False)['ok'])

    def test_go_metadata_strict_identity(self):
        base = ('x: go1.27.3\n\tpath\tgithub.com/xutils/xutils-go/cmd/portcheck\n'
                '\tbuild\tGOOS=windows\n\tbuild\tGOARCH=amd64\n\tbuild\tvcs.revision=' + self.buildsha + '\n\tbuild\tvcs.modified=false\n')
        for old, new in [('', ''), ('cmd/portcheck', 'cmd/dnsx'), ('modified=false', 'modified=true'),
                         ('GOOS=windows', 'GOOS=linux'), (self.buildsha, '0' * 40)]:
            result = subprocess.CompletedProcess([], 0, base.replace(old, new).encode(), b'')
            with patch.object(d.subprocess, 'run', return_value=result):
                if old:
                    with self.assertRaises(ValueError):
                        d.go_metadata('unused', self.entry)
                else:
                    self.assertEqual(d.go_metadata('unused', self.entry)['exitCode'], 0)

    def test_cross_document_source_chain_and_mixed_separators(self):
        root = self.repo / 'chain'
        root.mkdir(exist_ok=True)
        source = root / 'windows-delivery-source.txt'
        script = root / 'windows.ps1'
        raw = root / 'artifact.json'
        source.write_text(self.buildsha, encoding='utf-8')
        script.write_text('git rev-parse HEAD > windows-delivery-source.txt\ndotnet publish -o windows-delivery-aot\n', encoding='utf-8')
        raw.write_text(json.dumps(dict(actualBuildSha=self.buildsha, path='old/windows-delivery-aot/newerx.exe', sha256='a' * 64)), encoding='utf-8')
        def doc(path):
            return dict(path=str(path).replace('/', '\\'), sha256=d.digest(path))
        proof = dict(self.binding, document=doc(raw), artifactPointer='', buildDocument=doc(raw),
                     sourceChain=dict(sourceOutput=doc(source), buildScript=doc(script)))
        entry = dict(self.entry, tool='newerx')
        self.assertTrue(d.original_binding(proof, entry))
        script.write_text('unrelated output', encoding='utf-8')
        proof['sourceChain']['buildScript'] = doc(script)
        with self.assertRaisesRegex(ValueError, '共同链路'):
            d.original_binding(proof, entry)

    def test_changed_dependency_rejected_even_self_consistent_proof(self):
        # 用单独提交改变传递依赖，证明即便新清单自洽也不能冒称与旧tag等价。
        self.put('xutils-go/internal/portcheck/core/report.go', 'package core\nconst Version = "9.9.9"\n')
        self.git('add', '.')
        self.git('commit', '-qm', '变更生产输入负例')
        sha = self.git('rev-parse', 'HEAD')
        proof = dict(self.proof, actualBuildSha=sha, inputs=d.go_inputs(self.repo, sha, 'portcheck'))
        with self.assertRaisesRegex(ValueError, '不一致'):
            d.verify_equivalence(self.repo, dict(self.entry, sourceCommit=sha), proof)


if __name__ == '__main__':
    unittest.main()
