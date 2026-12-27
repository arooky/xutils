"""离线包攻击面与私有安装事务回归；夹具版本不冒充产品跨版验收。"""
import importlib.util
import io
import json
import os
from pathlib import Path
import stat
import struct
import subprocess
import sys
import tempfile
import unittest
import zipfile

sys.dont_write_bytecode = True
spec = importlib.util.spec_from_file_location('package', Path(__file__).parents[1]/'release-package.py')
p = importlib.util.module_from_spec(spec)
spec.loader.exec_module(p)


def binary(platform):
    if platform == 'win-x64':
        b = bytearray(128)
        b[:2] = b'MZ'
        struct.pack_into('<I', b, 60, 80)
        b[80:86] = b'PE\0\0\x64\x86'
        return bytes(b)
    return b'\x7fELF\x02\x01'+b'\0'*12+b'\x3e\0'+b'\0'*50


class PackageTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix='xutils-package-test-')
        self.addCleanup(self.temp.cleanup)
        self.base = Path(self.temp.name)
        self.root = self.base/'install'
        p.initialize(self.root)
        self.one = self.create('0.1.0')
        self.two = self.create('0.2.0')

    def create(self, version, platform=p.SYSTEM):
        executable = 'testx'+('.exe' if platform == 'win-x64' else '')
        data = binary(platform)+version.encode()
        meta = dict(format=2,tool='testx',version=version,platform=platform,executable=executable,
                    sourceCommit='a'*40,tagCommit='b'*40,tag='testx-v'+version,artifactSha256=p.sha(data))
        provenance = {k:meta[k] for k in ('tool','version','platform','sourceCommit','tag','tagCommit','artifactSha256')}
        payload = {executable:data,'LICENSE':b'MIT','README.zh-CN.md':b'doc',
                   'provenance.json':p.encoded(provenance),'dependencies.json':b'{}','third-party.json':b'[]'}
        target = self.base/f'{version}-{platform}.zip'
        p.build(meta,payload,target)
        return target

    def install(self, path=None, **kwargs):
        path = path or self.one
        return p.install(path,self.root,tool='testx',version=path.name.split('-')[0],
                         package_hash=p.sha(path.read_bytes()),**kwargs)

    def rewrite(self, change):
        with zipfile.ZipFile(self.one) as archive:
            values = [(i,archive.read(i)) for i in archive.infolist()]
        values = change(values)
        output = self.base/'bad.zip'
        with zipfile.ZipFile(output,'w') as archive:
            for i,data in values:
                archive.writestr(i,data)
        return output

    def snapshot(self):
        return {x.relative_to(self.root).as_posix():p.sha(x.read_bytes())
                for x in self.root.rglob('*') if x.is_file()}

    def test_valid_and_expected_identity(self):
        p.read_package(self.one,expected_tool='testx',expected_version='0.1.0',expected_platform=p.SYSTEM)
        for field,value in [('expected_tool','otherx'),('expected_version','9.0.0'),
                            ('expected_platform','linux-x64' if p.SYSTEM=='win-x64' else 'win-x64'),('expected_hash','0'*64)]:
            with self.subTest(field=field),self.assertRaises(ValueError):
                p.read_package(self.one,**{field:value})

    def dynamic(self, tool='encx', mutate=None):
        exe = tool + '.exe'
        main = binary('win-x64')
        dll = bytearray(main)
        struct.pack_into('<H', dll, 80 + 22, 0x2000)
        files = p.CPP_DLL[tool]
        meta = dict(format=2, tool=tool, version='1.0.0', platform='win-x64', executable=exe,
                    sourceCommit='a'*40, tagCommit='b'*40, tag=tool+'-v1.0.0', artifactSha256=p.sha(main))
        payload = {exe: main, 'LICENSE': b'MIT', 'README.zh-CN.md': b'doc', 'provenance.json': p.encoded(meta)}
        if tool == 'encx':
            payload.update({key: b'fixture' for key in p.DYNAMIC_RELINK})
        deps = dict(imports=[], bundledRuntime=[])
        licenses = []
        for name, component in files.items():
            payload[name] = bytes(dll)
            deps['imports'].append(dict(library=name.upper()))
            deps['bundledRuntime'].append(dict(file=name, version='1.2.3', sha256=p.sha(dll)))
            license_name = 'licenses/' + component + '.txt'
            payload[license_name] = b'fixture'
            licenses.append(dict(component=component, version='1.2.3', file=license_name, sha256=p.sha(b'fixture')))
        if mutate:
            mutate(payload, deps)
        payload['dependencies.json'] = p.encoded(deps)
        payload['third-party.json'] = p.encoded(licenses)
        p.build(meta, payload, self.base / (tool + '.zip'))

    def test_dynamic_cpp_imports_match_exact_licenses_and_dll_bytes(self):
        for tool in ('encx', 'hashx', 'watchfile'):
            with self.subTest(tool=tool):
                self.dynamic(tool)

    def test_archived_candidate_dll_requires_bound_digest_and_matching_component(self):
        import unittest.mock
        self.dynamic("hashx")
        path = self.base / "hashx.zip"
        meta, files, _ = p.read_package(path)
        del files[".package.zip"], files["manifest.json"]
        meta["releaseKind"] = "candidate"
        deps = p.loads(files["dependencies.json"])
        del deps["bundledRuntime"]
        deps["components"] = [dict(component=c, version="1.2.3") for c in p.CPP_DLL["hashx"].values()]
        # 模拟旧打包器，实际读取及断言使用当前校验器。
        for wrong in (False, True):
            if wrong:
                deps["components"][0]["version"] = "9.9.9"
            files["dependencies.json"] = p.encoded(deps)
            target = self.base / f"archived-{wrong}.zip"
            with unittest.mock.patch.object(p, "verify_bytes"):
                digest = p.build(meta.copy(), files, target)
            with self.assertRaises(ValueError):
                p.read_package(target)
            if wrong:
                with self.assertRaisesRegex(ValueError, "DLL 版本"):
                    p.read_package(target, expected_hash=digest)
            else:
                p.read_package(target, expected_hash=digest)

    def test_reject_missing_unrelated_duplicate_or_changed_dll(self):
        for change in (
                lambda files, deps: files.pop('iconv-2.dll'),
                lambda files, deps: files.update({'blake3.dll': files['iconv-2.dll']}),
                lambda files, deps: deps['imports'].clear(),
                lambda files, deps: deps['bundledRuntime'].clear(),
                lambda files, deps: deps['bundledRuntime'].append(deps['bundledRuntime'][0]),
                lambda files, deps: deps['bundledRuntime'][0].update(sha256='0'*64),
                lambda files, deps: deps['bundledRuntime'][0].update(version='1.2.4')):
            with self.subTest(change=change), self.assertRaises(ValueError):
                self.dynamic(mutate=change)

    def test_reject_exe_renamed_to_dll_even_if_digest_rebound(self):
        def swap(files, deps):
            files['iconv-2.dll'] = files['encx.exe']
            deps['bundledRuntime'][0]['sha256'] = p.sha(files['iconv-2.dll'])
        with self.assertRaisesRegex(ValueError, 'x64 PE DLL'):
            self.dynamic(mutate=swap)

    def test_static_encx_retains_historical_charset_library(self):
        def original(files, deps):
            files.pop('iconv-2.dll')
            files['relink/charset-debug.lib'] = files.pop('relink/charset.lib')
            deps.clear()
        self.dynamic(mutate=original)

    def test_dynamic_encx_requires_matching_relink_layout(self):
        for change in (lambda files, deps: files.pop('relink/iconv.lib'),
                       lambda files, deps: files.pop('relink/charset.lib'),
                       lambda files, deps: files.update({'relink/charset-debug.lib': b'old'})):
            with self.assertRaises(ValueError):
                self.dynamic(mutate=change)

    def test_reject_unsafe_names(self):
        for name in ('../escape','/escape','C:/escape','a\\escape','a/../escape','a//b',
                     'a./b','CON.txt','x\x00y','a:ads','a/./b'):
            with self.subTest(name=name),self.assertRaises(ValueError):
                p.safe_name(name)

    def test_archive_path_traversal(self):
        bad = self.rewrite(lambda values:values+[(zipfile.ZipInfo('../escape'),b'x')])
        before = self.snapshot()
        with self.assertRaises(ValueError):
            p.install(bad,self.root,tool='testx',version='0.1.0',package_hash=p.sha(bad.read_bytes()))
        self.assertEqual(before,self.snapshot())
        self.assertFalse((self.base/'escape').exists())

    def test_duplicate_casefold_member(self):
        bad = self.rewrite(lambda values:values+[(zipfile.ZipInfo('license'),b'x')])
        with self.assertRaises(ValueError): p.read_package(bad)

    def test_duplicate_json_key(self):
        bad = self.rewrite(lambda values:[(i,b'{"format":2,"format":2}') if i.filename=='manifest.json' else (i,d) for i,d in values])
        with self.assertRaises(ValueError): p.read_package(bad)

    def test_missing_member(self):
        bad = self.rewrite(lambda values:[(i,d) for i,d in values if i.filename!='LICENSE'])
        with self.assertRaises(ValueError): p.read_package(bad)

    def test_tamper_payload(self):
        bad = self.rewrite(lambda values:[(i,b'bad') if i.filename=='LICENSE' else (i,d) for i,d in values])
        with self.assertRaises(ValueError): p.read_package(bad)

    def test_extra_payload(self):
        bad = self.rewrite(lambda values:values+[(zipfile.ZipInfo('unexpected.exe'),b'x')])
        with self.assertRaises(ValueError): p.read_package(bad)

    def test_symlink_member(self):
        def change(values):
            for i,d in values:
                if i.filename=='LICENSE': i.external_attr=(stat.S_IFLNK|0o777)<<16
            return values
        with self.assertRaises(ValueError): p.read_package(self.rewrite(change))

    def test_directory_member(self):
        with self.assertRaises(ValueError): p.read_package(self.rewrite(lambda v:v+[(zipfile.ZipInfo('licenses/'),b'')]))

    def test_install_upgrade_rollback(self):
        self.install()
        user = self.root/'用户文件.txt'
        user.write_text('保留')
        first = p.current(self.root,'testx')
        self.install(self.two)
        self.assertEqual(p.current(self.root,'testx')['version'],'0.2.0')
        p.rollback(self.root,'testx')
        self.assertEqual(p.current(self.root,'testx')['executable'],first['executable'])
        self.assertEqual(user.read_text(),'保留')
        self.assertEqual(self.install()['current'],first['current'])

    def test_downgrade_rejected(self):
        self.install(self.two)
        before = self.snapshot()
        with self.assertRaises(ValueError): self.install()
        self.assertEqual(before,self.snapshot())

    def test_failed_extract_keeps_old(self):
        self.install()
        before = self.snapshot()
        def fail(point):
            if point=='extracted': raise OSError('注入磁盘故障')
        with self.assertRaises(OSError): self.install(self.two,fault=fail)
        self.assertEqual(before,self.snapshot())

    def test_failed_switch_keeps_old(self):
        self.install()
        old = p.current(self.root,'testx')
        def fail(point):
            if point=='before-switch': raise OSError('注入切换故障')
        with self.assertRaises(OSError): self.install(self.two,fault=fail)
        self.assertEqual(p.current(self.root,'testx'),old)
        self.install(self.two)
        self.assertEqual(p.current(self.root,'testx')['version'],'0.2.0')

    def test_concurrent_lock_preserves_install(self):
        self.install()
        before = self.snapshot()
        with p.lock(self.root):
            with self.assertRaises(FileExistsError): self.install(self.two)
        self.assertEqual(before,self.snapshot())

    def test_second_process_lock_rejected(self):
        self.install();before=self.snapshot()
        with p.lock(self.root):
            result=subprocess.run([sys.executable,str(Path(p.__file__)),'install',str(self.two),
                    '--root',str(self.root),'--tool','testx','--version','0.2.0',
                    '--sha256',p.sha(self.two.read_bytes())],capture_output=True)
            self.assertNotEqual(result.returncode,0)
        self.assertEqual(before,self.snapshot())

    def test_missing_system_dependency_before_mutation(self):
        self.install();before=self.snapshot();original=p.preflight
        def missing(meta,payload):raise ValueError('模拟目标系统缺少必需动态库')
        p.preflight=missing
        try:
            with self.assertRaises(ValueError):self.install(self.two)
        finally:p.preflight=original
        self.assertEqual(before,self.snapshot())

    def test_locked_old_executable_upgrade_and_rollback(self):
        self.install()
        target=Path(p.current(self.root,'testx')['executable'])
        if os.name=='nt':
            import ctypes
            create=ctypes.windll.kernel32.CreateFileW;create.restype=ctypes.c_void_p
            handle=create(str(target),0x80000000,1,None,3,0,None)
            self.assertNotEqual(handle,ctypes.c_void_p(-1).value)
            try:
                self.install(self.two);p.rollback(self.root,'testx')
            finally:ctypes.windll.kernel32.CloseHandle(ctypes.c_void_p(handle))
        else:
            with target.open('rb'):
                self.install(self.two);p.rollback(self.root,'testx')
        self.assertEqual(p.current(self.root,'testx')['version'],'0.1.0')

    def test_state_path_escape_rejected(self):
        self.install()
        state = self.root/'state/testx.json'
        value = p.loads(state.read_bytes());value['previous']='../../escape'
        state.write_bytes(p.encoded(value))
        before = self.snapshot()
        with self.assertRaises(ValueError): p.rollback(self.root,'testx')
        self.assertEqual(before,self.snapshot())
        with self.assertRaises(ValueError): p.current(self.root,'../../escape')

    def test_installed_tamper_rejected(self):
        self.install()
        target = Path(p.current(self.root,'testx')['executable'])
        target.write_bytes(b'bad')
        before = self.snapshot()
        with self.assertRaises(ValueError): self.install(self.two)
        self.assertEqual(before,self.snapshot())

    def test_broken_current_can_rollback(self):
        self.install();self.install(self.two)
        Path(p.current(self.root,'testx')['executable']).write_bytes(b'broken')
        p.rollback(self.root,'testx')
        self.assertEqual(p.current(self.root,'testx')['version'],'0.1.0')

    def test_broken_previous_cannot_rollback(self):
        self.install()
        first = Path(p.current(self.root,'testx')['executable'])
        self.install(self.two)
        first.write_bytes(b'broken')
        before = self.snapshot()
        with self.assertRaises(ValueError): p.rollback(self.root,'testx')
        self.assertEqual(before,self.snapshot())

    def test_edited_manifest_cannot_hide_tamper(self):
        self.install()
        target = Path(p.current(self.root,'testx')['executable'])
        target.write_bytes(b'bad')
        manifest = target.parent/'manifest.json'
        value = p.loads(manifest.read_bytes())
        value['files'][target.name] = dict(bytes=3,sha256=p.sha(b'bad'))
        value['artifactSha256'] = p.sha(b'bad')
        manifest.write_bytes(p.encoded(value))
        with self.assertRaises(ValueError): p.current(self.root,'testx')

    def test_root_and_release_link_rejected(self):
        self.install()
        outside = self.base/'outside';outside.mkdir()
        link = self.base/'linked'
        if os.name=='nt':
            subprocess.run(['cmd','/c','mklink','/J',str(link),str(self.root)],capture_output=True,check=True)
            self.addCleanup(lambda:os.rmdir(link))
        else:
            link.symlink_to(self.root,target_is_directory=True)
        with self.assertRaises(ValueError): p.current(link,'testx')
        release = Path(p.current(self.root,'testx')['executable']).parent
        child = release/'licenses'
        if os.name=='nt':
            subprocess.run(['cmd','/c','mklink','/J',str(child),str(outside)],capture_output=True,check=True)
            self.addCleanup(lambda:os.rmdir(child))
        else:
            child.symlink_to(outside,target_is_directory=True)
        with self.assertRaises(ValueError): p.current(self.root,'testx')

    def test_new_root_only(self):
        with self.assertRaises(FileExistsError): p.initialize(self.root)
        with self.assertRaises(ValueError): p.initialize(Path('relative'))

    def test_verify_extract_single_snapshot(self):
        old = p.read_package
        def replace_after_read(path,**expected):
            value = old(path,**expected)
            path.write_bytes('已被另进程替换'.encode())
            return value
        p.read_package = replace_after_read
        try: self.install()
        finally: p.read_package = old
        self.assertEqual(p.current(self.root,'testx')['version'],'0.1.0')


if __name__=='__main__':
    unittest.main(verbosity=2)
