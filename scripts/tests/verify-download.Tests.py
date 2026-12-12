"""合成下载件验收，只模拟本机探测，不运行测试夹具。"""
import copy
import importlib.util
import io
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import zipfile

spec = importlib.util.spec_from_file_location('verify_download', Path(__file__).resolve().parents[1]/'verify-download.py')
download = importlib.util.module_from_spec(spec)
spec.loader.exec_module(download)
fixtures = download.ci.module('tests/portable-release.Tests')
p = download.p


class DownloadTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        tmp = tempfile.TemporaryDirectory()
        cls.addClassCleanup(tmp.cleanup)
        root = Path(tmp.name)
        cls.output = root/'download'
        fixtures.make_bundle(root/'bundle')
        download.portable.build(root/'bundle', cls.output)
        cls.files = {}
        for path in cls.output.glob('*.zip'):
            with zipfile.ZipFile(path) as archive:
                files = {info.filename: (info, archive.read(info)) for info in archive.infolist()}
            info, data = files['versions.json']
            doc = p.loads(data)
            # 复用原有微型包，使用检出树的真实版本声明。
            for row in doc['tools']:
                row['version'] = download.ci.source_version(row['tool'])
                row['tag'] = row['tool'] + '-v' + row['version']
            files['versions.json'] = info, p.encoded(doc)
            cls.files[path.name] = files

    def write(self, mutate=None):
        sums = []
        for name, original in sorted(self.files.items()):
            files = dict(original)
            if mutate and name.endswith('win-x64.zip'):
                mutate(files)
            data = io.BytesIO()
            with zipfile.ZipFile(data, 'w') as archive:
                for path, (info, blob) in files.items():
                    item = copy.copy(info)
                    item.filename = path
                    archive.writestr(item, blob)
            (self.output/name).write_bytes(data.getvalue())
            sums.append(f'{p.sha(data.getvalue())}  {name}\n')
        raw = ''.join(sums).encode()
        (self.output/'SHA256SUMS').write_bytes(raw)
        return p.sha(raw)

    def test_native_only(self):
        pin = self.write()
        for platform in sorted(p.PLATFORMS):
            with self.subTest(platform=platform), patch.object(p, 'current_platform', return_value=platform):
                def check(root, rows):
                    self.assertTrue(root.is_absolute())
                    for row in rows:
                        path = root/row['executable']
                        self.assertEqual(path.suffix, '.exe' if platform == 'win-x64' else '')
                        self.assertEqual(p.sha(path.read_bytes()), row['artifactSha256'])
                    self.assertEqual(len(list((root/'bin').iterdir())), 31 if platform == 'win-x64' else 30)
                with patch.object(download.checker, 'probe', side_effect=check) as probe:
                    result = download.verify(self.output, pin.upper())
                    self.assertEqual(result, dict(ok=True, platform=platform, nativeTools=30, probes=60))
                    probe.assert_called_once()
                    self.assertFalse(probe.call_args.args[0].exists())

    def test_untrusted_checksum_or_archive(self):
        pin = self.write()
        with patch.object(download.checker, 'probe') as probe:
            with self.assertRaisesRegex(ValueError, '外部固定摘要'):
                download.verify(self.output, '0'*64)
            (self.output/'xutils-portable-win-x64.zip').write_bytes(b'changed')
            with self.assertRaisesRegex(ValueError, '摘要'):
                download.verify(self.output, pin)
            probe.assert_not_called()

    def test_manifest_rejected_even_with_new_pin(self):
        def mutate(files):
            info, data = files['versions.json']
            doc = p.loads(data)
            doc['tools'][0].update(changes)
            files['versions.json'] = info, p.encoded(doc)
        for changes in (dict(version='0.0.0'), dict(executable='../outside.exe'), dict(executable='bin/ENVX.exe'),
                        dict(historical=True), dict(artifactSha256='0'*64), dict(tool='fake')):
            with self.subTest(changes=changes), patch.object(download.checker, 'probe') as probe:
                with self.assertRaises(ValueError):
                    download.verify(self.output, self.write(mutate))
                probe.assert_not_called()

    def test_invalid_payload_never_executed(self):
        cases = [
            lambda files: files.pop('materials/encx/relink/main.obj'),
            lambda files: files.pop('materials/envx/licenses/openssl.txt'),
            lambda files: files.update({'bin/other.exe': files['bin/envx.exe']}),
            lambda files: files.update({'../envx.exe': files['bin/envx.exe']}),
            lambda files: files.update({'bin/envx.exe': files['bin/whichx.exe']}),
            lambda files: files.update({'historical-upgrade-fixtures/old.zip': files['bin/envx.exe']}),
        ]
        for i, modify in enumerate(cases):
            with self.subTest(case=i), patch.object(download.checker, 'probe') as probe:
                with self.assertRaises(ValueError):
                    download.verify(self.output, self.write(modify))
                probe.assert_not_called()


if __name__ == '__main__':
    unittest.main()
