"""Linux 单品输入、材料与密钥选择边界。APT 实装见 apt-lifecycle.sh。"""
import hashlib
import json
import os
import shutil
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import Mock, patch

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
                            raw.replace(b'Size: ', b'Size: 9'),
                            raw.replace(b'_all.deb', b'_amd64.deb'),
                            raw.replace(b'Filename: pool', b'Filename: ../pool'),
                            raw + b'\n\n' + raw):
                with self.assertRaises(ValueError):
                    linux.check_index(self.payload, changed)

    def test_deb_rechecks_elf_even_if_manifest_claims_static(self):
        _, docs = linux.files_for(self.payload, self.row)
        actual = dict(needed=['libstdc++.so.6'], symbolVersions=['GLIBCXX_3.4.34'])
        with patch.dict(linux.BINARY, elf=Mock(return_value=actual)):
            with self.assertRaisesRegex(ValueError, 'dnsx.*GLIBCXX_3.4.34'):
                linux.runtime_dependencies(self.payload, 'dnsx', docs)
            actual['symbolVersions'] = ['GLIBCXX_3.4.32']
            with self.assertRaisesRegex(ValueError, '动态依赖记录'):
                linux.runtime_dependencies(self.payload, 'dnsx', docs)

    @unittest.skipUnless(shutil.which('dpkg'), '需要 dpkg 版本比较')
    def test_deb_rejects_newer_package_floor_without_rewriting_it(self):
        (self.payload / 'debian').mkdir()
        actual = dict(needed=['libstdc++.so.6'], symbolVersions=['GLIBCXX_3.4.32'])
        docs = {'materials/headx/dependencies.json': json.dumps(actual)}
        original = linux.run
        def command(*args, **kwargs):
            if args[0] == 'dpkg-shlibdeps':
                return ('shlibs:Depends=' + depends).encode()
            return original(*args, **kwargs)

        with patch.dict(linux.BINARY, elf=Mock(return_value=actual)), patch.object(linux, 'run', command):
            depends = 'libc6 (>= 2.38), libgcc-s1 (>= 4.3), libstdc++6 (>= 14)'
            self.assertEqual(linux.runtime_dependencies(self.payload, 'headx', docs), depends)
            for depends in ('libc6 (>= 2.40)', 'libgcc-s1 (>= 15)', 'libc6 (>= 2.38), libstdc++6 (>= 15)'):
                with self.subTest(depends=depends), self.assertRaisesRegex(ValueError, 'headx.*Ubuntu 24.04'):
                    linux.runtime_dependencies(self.payload, 'headx', docs)

    @patch.dict(linux.BINARY, elf=Mock(return_value=dict(needed=[], symbolVersions=[])))
    def test_git_tools_identify_runtime_and_local_command(self):
        for name in ('gitrecent', 'gitwhy'):
            with self.subTest(tool=name):
                binary = f'bin/{name}'
                (self.payload / binary).write_bytes(self.binary)
                self.docs = self.docs.rename(self.payload / 'materials' / name)
                row = dict(self.row, tool=name, executable=binary)
                _, docs = linux.files_for(self.payload, row)
                guide = docs['README.zh-CN.md'].decode()
                self.assertRegex(guide, r'(?i)\bgit\b')
                self.assertIn(name, guide)
                self.assertEqual(linux.runtime_dependencies(self.payload, name, docs), 'git')

    def test_single_tool_payload(self):
        (self.payload / 'bin/other').write_bytes(b'excluded')
        binary, docs = linux.files_for(self.payload, self.row)
        self.assertEqual(binary, self.binary)
        self.assertNotIn('bin/other', docs)
        self.assertEqual(json.loads(docs['versions.json'])['tools'], [self.row])


@unittest.skipUnless(sys.platform == 'linux' and all(shutil.which(name) for name in
                     ('gpg', 'gpgv', 'gpgconf', 'dpkg-scanpackages', 'dpkg-deb')), '需要 Linux、GPG 和 Debian 打包工具')
class RepositoryTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        temp = TemporaryDirectory()
        cls.addClassCleanup(temp.cleanup)
        home = Path(temp.name)
        cls.gpg = ['gpg', '--no-options', '--homedir', home, '--batch', '--no-tty',
                   '--pinentry-mode', 'loopback', '--passphrase', '']
        cls.addClassCleanup(linux.run, 'gpgconf', '--homedir', home, '--kill', 'all')
        linux.run(*cls.gpg, '--quick-gen-key', 'xutils private test only <apt@example.invalid>', 'ed25519', 'sign', '1d')
        keys = linux.run(*cls.gpg, '--with-colons', '--list-secret-keys').decode().splitlines()
        cls.fingerprint = next(row.split(':')[9] for row in keys if row.startswith('fpr:'))

    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.repo = Path(tmp.name)
        self.dist = self.repo / 'dists/stable'
        self.pool = self.repo / 'pool/main/x'
        self.pool.mkdir(parents=True)
        tools = patch.object(linux, 'TOOLS', {'dnsx'})
        tools.start()
        self.addCleanup(tools.stop)
        self.versions = {'dnsx': '1.0.0'}
        self.suite = '2026.12.13'
        config = dict(publisher='fixture', site_url='https://example.invalid', descriptions={'dnsx': '测试命令'})
        with patch.dict(linux.BINARY, elf=Mock(return_value=dict(needed=[], symbolVersions=[]))):
            linux.deb(self.pool, config, 'xutils-dnsx', '1.0.0-1',
                      {'LICENSE': b'MIT', 'materials/dnsx/dependencies.json': b'{"needed":[]}'}, executable=b'never run')
        linux.deb(self.pool, config, 'xutils-all', self.suite + '-1', {'LICENSE': b'MIT'},
                  depends='xutils-dnsx (>= 1.0.0-1)')
        linux.sign_repository(self.repo, (self.gpg, self.fingerprint), config)

    def verify(self):
        linux.verify_repository(self.repo, self.fingerprint, self.versions, self.suite)

    def test_signed_repository_and_scoop_packages_stay_out_of_release(self):
        import delivery as d
        import publish
        cfg = dict(publisher='fixture', site_url='https://example.invalid', descriptions={'dnsx': '测试命令'},
                   suite_version=self.suite, repo='fixture/xutils', license='MIT')
        with (TemporaryDirectory() as folder, patch.object(d, 'TOOLS', {'dnsx'}),
              patch.object(d.ci, 'source_version', return_value=self.versions['dnsx']),
              patch.object(d, 'configuration', return_value=cfg)):
            payload, stage = Path(folder) / 'payload', Path(folder) / 'stage'
            win = payload / 'win-x64'
            d.save(win / 'LICENSE', 'MIT')
            d.save(win / 'bin/dnsx.exe', b'never run')
            d.save(payload / 'linux-x64/bin/dnsx', b'never run')
            docs = win / 'materials/dnsx'
            d.save(docs / 'dependencies.json', '{}')
            d.save(docs / 'licenses/source.txt', b'license')
            d.save(docs / 'third-party.json', d.p.encoded([dict(file='licenses/source.txt', sha256=d.p.sha(b'license'))]))
            row = dict(tool='dnsx', version='1.0.0', executable='bin/dnsx.exe', artifactSha256=d.p.sha(b'never run'))
            d.save(win / 'versions.json', d.p.encoded(dict(format=1, platform='win-x64', tools=[row])))
            d.windows.generate(win, stage, cfg)
            shutil.copytree(self.repo, stage / 'site/apt')
            d.save(stage / 'site/apt/index.html', '软件源')
            d.save(stage / 'site/index.html', '下载')
            d.suite(payload, stage / 'assets', self.suite)
            size = d.attachments(stage, self.suite, self.fingerprint)
            review = d.p.encoded(dict(version=self.suite, repository=cfg['repo'], local_paths=[], retained={},
                                      registry_sha256='', fingerprint=self.fingerprint, site_bytes=size,
                                      files=d.digests(stage)))
            d.save(stage / 'review.json', review)
            _, _, site = publish.inspect(stage, d.p.sha(review))
            self.assertEqual({f.name for f in (stage / 'assets').iterdir()}, publish.assets(self.suite))
            self.assertIn('downloads/dnsx/1.0.0/windows-x64.zip', site)
            self.assertIn('apt/pool/main/x/xutils-dnsx_1.0.0-1_amd64.deb', site)
            (stage / 'site/apt/xutils.gpg').write_bytes(b'changed')
            with self.assertRaisesRegex(ValueError, '审核后'):
                publish.inspect(stage, d.p.sha(review))

    def test_exact_identity_allows_retained_pool_but_rejects_stale_index(self):
        self.verify()
        (self.pool / 'xutils-dnsx_0.9.0-1_amd64.deb').write_bytes(b'old package, not indexed')
        self.verify()
        with self.assertRaisesRegex(ValueError, '版本'):
            linux.verify_repository(self.repo, self.fingerprint, self.versions, '2026.12.14')
        with self.assertRaisesRegex(ValueError, '依赖'):
            linux.verify_repository(self.repo, self.fingerprint, {'dnsx': '1.0.1'}, self.suite)
        with self.assertRaisesRegex(ValueError, '指纹'):
            linux.verify_repository(self.repo, '0'*40, self.versions, self.suite)
        keyring = self.repo / linux.KEYRING
        keyring.write_bytes(keyring.read_bytes() * 2)
        with self.assertRaisesRegex(ValueError, '公钥'):
            self.verify()

    def test_valid_but_unrelated_clearsign_is_rejected(self):
        other = self.repo / 'other'
        other.write_bytes((self.dist / 'Release').read_bytes().replace(b'Label: xutils', b'Label: different'))
        linux.run(*self.gpg, '--yes', '--local-user', self.fingerprint, '--output', self.dist / 'InRelease',
                  '--clearsign', other)
        with self.assertRaisesRegex(ValueError, '明文'):
            self.verify()

    def test_binary_signed_message_cannot_replace_inrelease(self):
        linux.run(*self.gpg, '--yes', '--local-user', self.fingerprint, '--output', self.dist / 'InRelease',
                  '--sign', self.dist / 'Release')
        with self.assertRaisesRegex(ValueError, '签名文件格式'):
            self.verify()

    def test_tampered_signatures_indices_and_package(self):
        for name in ['InRelease', 'Release.gpg', 'main/binary-amd64/Packages', 'main/binary-amd64/Packages.gz',
                     '../../pool/main/x/xutils-dnsx_1.0.0-1_amd64.deb']:
            with self.subTest(name=name):
                target = self.dist / name
                original = target.read_bytes()
                # 保持签名装甲格式，确认 gpgv 确实能拒绝错误签名。
                if name in ('InRelease', 'Release.gpg'):
                    pos = original.index(b'-----BEGIN PGP SIGNATURE-----')
                    pos = original.index(b'\n\n', pos) + 2
                    target.write_bytes(original[:pos] + (b'A' if original[pos] != 65 else b'B') + original[pos + 1:])
                else:
                    target.write_bytes(b'X' + original[1:])
                with self.assertRaises(ValueError):
                    self.verify()
                target.write_bytes(original)

    def test_inconsistent_gzip_with_matching_hash(self):
        packages = (self.dist / 'main/binary-amd64/Packages').read_bytes()
        other = linux.gzip.compress(packages + b'\n', mtime=0)
        (self.dist / 'main/binary-amd64/Packages.gz').write_bytes(other)
        release = linux.release_bytes(linux.formatdate(usegmt=True), packages, other)
        with patch.object(linux, 'verify_signatures', return_value=release), self.assertRaisesRegex(ValueError, '两种索引'):
            self.verify()


if __name__ == '__main__':
    unittest.main()
