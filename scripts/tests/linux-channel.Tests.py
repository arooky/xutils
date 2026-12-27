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
        (self.docs / 'dependencies.json').write_text('{"needed":[],"symbolVersions":[]}')
        self.row = dict(tool='dnsx', version='1.0.0', path='bin/dnsx', sourceCommit='a'*40,
                        sha256=hashlib.sha256(self.binary).hexdigest())
        self.config = dict(publisher='arooky', site_url='https://example.invalid/xutils', suite_version='2026.12.13')
        self.manifest = dict(platform='linux-x64', tools=[self.row])

    def test_missing_tool(self):
        (self.payload / 'versions.json').write_text(json.dumps(self.manifest))
        self.config['descriptions'] = {'dnsx': '查询', 'extra': '新增'}
        with self.assertRaisesRegex(ValueError, '套件不符'):
            linux.generate(self.payload, self.payload / 'apt', self.config, 'test')

    def test_ambiguous_key(self):
        with patch.object(linux, 'run', return_value=b'sec:1\nsec:2\n'):
            with self.assertRaisesRegex(ValueError, '唯一'):
                linux.signing_key('test')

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
    def test_apt_installs_git_without_manual_steps(self):
        for name in ('gitrecent', 'gitwhy'):
            with self.subTest(tool=name):
                binary = f'bin/{name}'
                (self.payload / binary).write_bytes(self.binary)
                self.docs = self.docs.rename(self.payload / 'materials' / name)
                row = dict(self.row, tool=name, path=binary)
                _, docs = linux.files_for(self.payload, row)
                guide = docs['README.zh-CN.md'].decode()
                self.assertNotIn('请先安装 Git', guide)
                self.assertIn(f'{name} --help', guide)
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
        # 临时密钥不进入用户的默认密钥环。
        env = patch.dict(os.environ, GNUPGHOME=str(home))
        env.start()
        cls.addClassCleanup(env.stop)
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
        self.versions = {'dnsx': '1.0.0'}
        self.suite = '2026.12.13'
        self.config = dict(publisher='fixture', site_url='https://example.invalid', suite_version=self.suite,
                           descriptions={'dnsx': '测试命令'})
        with patch.dict(linux.BINARY, elf=Mock(return_value=dict(needed=[], symbolVersions=[]))):
            linux.deb(self.pool, self.config, 'xutils-dnsx', '1.0.0-1',
                      {'LICENSE': b'MIT', 'materials/dnsx/dependencies.json': b'{"needed":[]}'}, executable=b'never run')
        linux.deb(self.pool, self.config, 'xutils-all', self.suite + '-1', {'LICENSE': b'MIT'},
                  depends='xutils-dnsx (>= 1.0.0-1)')
        linux.sign_repository(self.repo, self.fingerprint, self.config, self.versions)

    def verify(self):
        return linux.verify_repository(self.repo, self.fingerprint, self.versions, self.suite)

    def test_embedded_public_key(self):
        self.assertEqual(linux.signing_key('apt@example.invalid'), self.fingerprint)
        source = (self.repo / 'xutils.sources').read_text()
        self.assertEqual(source.splitlines()[:5], ['Types: deb', 'URIs: https://example.invalid/apt',
                                                  'Suites: stable', 'Components: main', 'Architectures: amd64'])
        self.assertIn('Signed-By:\n -----BEGIN PGP PUBLIC KEY BLOCK-----\n .\n', source)
        self.assertNotIn('PRIVATE KEY', source)
        self.assertNotIn('Trusted:', source)

    def test_new_tool_reuse_removal_and_catch_up(self):
        # 旧索引没有追加工具。用补发版本模拟跳过一次套件发行。
        original = self.pool / 'xutils-dnsx_1.0.0-1_amd64.deb'
        rows = [{'tool': 'dnsx', 'version': '1.0.0'}, {'tool': 'newx', 'version': '1.3.0'}]
        cfg = dict(self.config, descriptions={'dnsx': '查询', 'newx': '新增'}, suite_version='2026.12.15')
        added, removed = self.repo / 'added', self.repo / 'removed'
        (self.repo / 'LICENSE').write_bytes(b'MIT')
        docs = {'LICENSE': b'MIT', 'materials/newx/dependencies.json': b'{"needed":[]}'}
        with (patch.object(linux.delivery.verify, 'read_manifest', return_value={'tools': rows}),
              patch.object(linux, 'files_for', return_value=(b'never run', docs)) as read,
              patch.dict(linux.BINARY, elf=Mock(return_value=dict(needed=[], symbolVersions=[])))):
            linux.generate(self.repo, added, cfg, 'apt@example.invalid', self.repo)
            read.assert_called_once_with(self.repo, rows[1])
            self.assertEqual((added / 'pool/main/x' / original.name).read_bytes(), original.read_bytes())
            rows.pop(0)
            rows[0]['version'] = '2.0.0'
            cfg.update(descriptions={'newx': '变更'}, suite_version='2026.12.16')
            linux.generate(self.repo, removed, cfg, 'apt@example.invalid', added)
            result = linux.verify_repository(removed, self.fingerprint)
            self.assertEqual(set(result), {'xutils-newx', 'xutils-all'})
            self.assertEqual(result['xutils-newx']['Version'], '2.0.0-1')
            self.assertEqual(result['xutils-all']['Depends'], 'xutils-newx (>= 2.0.0-1)')
            self.assertTrue((removed / 'pool/main/x/xutils-newx_1.3.0-1_amd64.deb').is_file())
            self.assertEqual((removed / 'pool/main/x' / original.name).read_bytes(), original.read_bytes())
            # 上版撤下的原件仅为旧客户端保留，不在签名索引中。禁止用同版重新制包。
            rows.append({'tool': 'dnsx', 'version': '1.0.0'})
            cfg['descriptions']['dnsx'] = '恢复'
            cfg['suite_version'] = '2026.12.17'
            read.return_value = b'never run', {'LICENSE': b'MIT', 'materials/dnsx/dependencies.json': b'{"needed":[]}'}
            with self.assertRaisesRegex(ValueError, '撤下'):
                linux.generate(self.repo, self.repo / 'restored', cfg, 'apt@example.invalid', removed)
            rows[-1]['version'] = '1.0.1'
            restored = self.repo / 'updated'
            linux.generate(self.repo, restored, cfg, 'apt@example.invalid', removed)
            self.assertEqual(linux.verify_repository(restored, self.fingerprint)['xutils-dnsx']['Version'], '1.0.1-1')
            rows.pop()
            del cfg['descriptions']['dnsx']
            rows[0]['version'] = '1.0.0'
            with self.assertRaisesRegex(ValueError, '降级'):
                linux.generate(self.repo, self.repo / 'older', cfg, 'apt@example.invalid', removed)

    def test_signed_index_rejects_tampered_previous_before_reuse(self):
        (self.pool / 'xutils-dnsx_1.0.0-1_amd64.deb').write_bytes(b'changed')
        rows = [{'tool': 'dnsx', 'version': '1.0.0'}]
        with patch.object(linux.delivery.verify, 'read_manifest', return_value={'tools': rows}):
            with self.assertRaisesRegex(ValueError, '摘要错误'):
                linux.generate(self.repo, self.repo / 'next', self.config, 'apt@example.invalid', self.repo)

    def test_reused_deb_above_runtime_baseline_is_rejected_before_signing(self):
        with patch.object(linux, 'runtime_dependencies', return_value='libc6 (>= 2.39), libstdc++6 (>= 15)'):
            linux.deb(self.pool, self.config, 'xutils-dnsx', '1.0.0-1', {'LICENSE': b'MIT'}, executable=b'never run')
        packages = linux.package_index(self.repo)
        with self.assertRaisesRegex(ValueError, r'dnsx.*libstdc\+\+6.*Ubuntu 24\.04'):
            linux.check_index(self.repo, packages, self.versions, self.suite)

    def test_exact_identity_allows_retained_pool_but_rejects_stale_index(self):
        self.verify()
        (self.pool / 'xutils-dnsx_0.9.0-1_amd64.deb').write_bytes(b'old package, not indexed')
        self.verify()
        with self.assertRaisesRegex(ValueError, '版本'):
            linux.verify_repository(self.repo, self.fingerprint, self.versions, '2026.12.14')
        with self.assertRaisesRegex(ValueError, '依赖'):
            linux.verify_repository(self.repo, self.fingerprint, {'dnsx': '1.0.1'}, self.suite)
        with self.assertRaises(ValueError):
            linux.verify_repository(self.repo, '0'*40)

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
