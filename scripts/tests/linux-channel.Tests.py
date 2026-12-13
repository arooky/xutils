"""Linux 单品输入、材料与密钥选择边界。APT 实装见 apt-lifecycle.sh。"""
import hashlib
import json
import os
import shutil
from pathlib import Path
import sys
import tarfile
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from channels import linux


class ChannelTests(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.payload = Path(tmp.name)
        self.binary = b'ELF fixture'
        self.docs = self.payload / 'materials/dnsx'
        (self.payload / 'bin').mkdir()
        (self.payload / 'bin/dnsx').write_bytes(self.binary)
        (self.payload / 'LICENSE').write_bytes(b'MIT')
        (self.docs / 'licenses').mkdir(parents=True)
        (self.docs / 'licenses/go.txt').write_bytes(b'Go')
        records = [{'file': 'licenses/go.txt', 'sha256': hashlib.sha256(b'Go').hexdigest()}]
        (self.docs / 'third-party.json').write_text(json.dumps(records))
        (self.docs / 'dependencies.json').write_text('{"needed":[]}')
        self.row = dict(tool='dnsx', version='1.0.0', executable='bin/dnsx',
                        artifactSha256=hashlib.sha256(self.binary).hexdigest())
        self.config = dict(publisher='arooky', site_url='https://example.invalid/xutils', suite_version='2026.12.13')
        self.manifest = dict(format=1, platform='linux-x64',
                             tools=[dict(self.row, tool=t, executable='bin/' + t) for t in linux.TOOLS])

    def validate(self):
        (self.payload / 'versions.json').write_text(json.dumps(self.manifest))
        linux.validate(self.payload, self.config)

    def test_manifest(self):
        self.validate()
        self.manifest['tools'][0]['version'] = '../1.0.0'
        with self.assertRaises(ValueError):
            self.validate()
        self.manifest['tools'].pop(0)
        with self.assertRaises(ValueError):
            self.validate()

    def test_config_injection(self):
        self.config['site_url'] += '\nTrusted: yes'
        with self.assertRaises(ValueError):
            self.validate()

    def test_fail_closed_before_invoking_gpg(self):
        with patch.dict(os.environ, {}, clear=True), patch.object(linux, 'run') as command:
            with self.assertRaises(ValueError):
                linux.signing_key()
            command.assert_not_called()

    def test_binary_tamper(self):
        (self.payload / 'bin/dnsx').write_bytes(b'changed')
        with self.assertRaises(ValueError):
            linux.files_for(self.payload, self.row)

    def test_license_tamper(self):
        (self.docs / 'licenses/go.txt').write_bytes(b'changed')
        with self.assertRaises(ValueError):
            linux.files_for(self.payload, self.row)

    def test_unlisted_material(self):
        (self.docs / 'private').write_bytes(b'private')
        with self.assertRaises(ValueError):
            linux.files_for(self.payload, self.row)

    @unittest.skipUnless(shutil.which('dpkg-scanpackages') and shutil.which('dpkg-deb'), '需要 Debian 打包工具')
    def test_index_preserves_utf8_and_matches_deb(self):
        pool = self.payload / 'pool/main/x'
        pool.mkdir(parents=True)
        linux.deb(pool, self.config, 'xutils-all', '1.0.0-1', {'LICENSE': b'MIT'})
        with patch.object(linux, 'TOOLS', set()):
            raw = linux.package_index(self.payload)
            self.assertIn('xutils 全部工具的依赖包\n', raw.decode('utf-8'))
            for changed in (raw.replace('包\n'.encode(), b'\xe5\x8c\n'),
                            raw.replace('依赖包'.encode(), '依赖'.encode()),
                            raw.replace(b'1.0.0-1', b'1.0.0-2'),
                            raw.replace(b'xutils-all', b'xutils-other'),
                            raw.replace(b'SHA256: ', b'SHA256: 0'),
                            raw + b'\n\n' + raw):
                with self.assertRaises(ValueError):
                    linux.check_index(self.payload, changed)

    def test_reproducible_single_tool(self):
        (self.payload / 'bin/other').write_bytes(b'excluded')
        args = linux.files_for(self.payload, self.row)
        a, b = self.payload / 'a.tar.gz', self.payload / 'b.tar.gz'
        for path in (a, b):
            linux.archive(path, self.row, *args)
        self.assertEqual(a.read_bytes(), b.read_bytes())
        with tarfile.open(a) as tar:
            self.assertNotIn('bin/other', tar.getnames())
            self.assertEqual(tar.getmember('bin/dnsx').mode, 0o755)
            self.assertEqual(tar.extractfile('bin/dnsx').read(), self.binary)
            self.assertEqual(json.load(tar.extractfile('versions.json'))['tools'], [self.row])
        with self.assertRaises(FileExistsError):
            linux.archive(a, self.row, *args)


if __name__ == '__main__':
    unittest.main()
