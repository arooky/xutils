"""候选构建必须先消除开发路径。这里只用临时端口和本地编译器，无需恢复依赖。"""
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import xml.etree.ElementTree as ET

sys.dont_write_bytecode = True
ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT/'scripts'))
import ci
from channels import privacy


class BuildPaths(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.source = Path(work.name).resolve()/'developer project'
        self.build = self.source/'out release'
        self.vcpkg = self.source/'tools'
        self.recipes = {'openssl': 'vcpkg_from_github(\n    PATCHES\n)\n    no-tests\n'
                                   '    include("${CMAKE_CURRENT_LIST_DIR}/windows/portfile.cmake")\n',
                        'libiconv': 'vcpkg_configure_make(\n)\nvcpkg_install_make()\n',
                        'cli11': 'vcpkg_cmake_install()\n'}
        for port, recipe in self.recipes.items():
            path = self.vcpkg/'ports'/port/'portfile.cmake'
            path.parent.mkdir(parents=True)
            path.write_text(recipe, encoding='utf-8', newline='\r\n')

    def options(self, triplet):
        with patch.object(ci, 'WIN', 'windows' in triplet):
            args = ci.cpp_release_options(self.source, self.build, self.vcpkg, triplet)
        for port, recipe in self.recipes.items():
            path = self.vcpkg/'ports'/port/'portfile.cmake'
            self.assertEqual(recipe.replace('\n', '\r\n').encode(), path.read_bytes())
        ports = Path(args[0].removeprefix('-DVCPKG_OVERLAY_PORTS='))
        self.assertEqual(ports, self.build/'release-ports')
        openssl = (ports/'openssl/portfile.cmake').read_text(encoding='utf-8')
        self.assertIn('    no-filenames\n', openssl)
        self.assertIn('    PATCHES\n        openssl-runtime-paths.patch\n', openssl)
        diff = (ports/'openssl/openssl-runtime-paths.patch').read_bytes()
        self.assertNotIn(b'\r', diff)
        self.assertIn(b'/usr/lib/x86_64-linux-gnu/ossl-modules', diff)
        self.assertIn(rb'$win_commonroot\\SSL', diff)
        return args, ports, openssl

    def test_windows_static_relink_maps_both_source_and_object_names(self):
        args, ports, _ = self.options('x64-windows-static')
        self.assertIn('/experimental:deterministic', args[-1])
        self.assertLess(args[-1].index(str(self.build)), args[-1].index(str(self.source)+'='))
        for name in ('cli11', 'libiconv'):
            port = (ports/name/'portfile.cmake').read_text(encoding='utf-8')
            self.assertIn('CURRENT_BUILDTREES_DIR', port)
            self.assertIn('/experimental:deterministic', port)
            self.assertIn('/pathmap:', port)
        self.assertLess(port.index('OBJECTS_RES_yes = libiconv.res.lo'), port.index('vcpkg_configure_make('))
        self.assertIn('vcpkg_install_make()', port)

    def test_windows_dll_uses_compiler_basename_and_pdb_response_file(self):
        _, ports, openssl = self.options('x64-windows')
        self.assertNotIn('_LINK_', openssl)
        self.assertIn('FILENAME compiler', openssl)
        self.assertIn('"${compiler} $(LIB_CFLAGS)"', openssl)
        self.assertLess(openssl.index('/PDBALTPATH:%_PDB%$target{ld_resp_delim}'),
                        openssl.index('windows/portfile.cmake'))
        self.assertEqual([p.name for p in ports.iterdir()], ['openssl'])

    def test_linux_does_not_use_msvc_flags(self):
        args, _, openssl = self.options('x64-linux')
        self.assertNotIn('_LINK_', openssl)
        self.assertIn('-ffile-prefix-map=', args[-1])
        self.assertNotIn('MSVC', ' '.join(args))

    def test_changed_port_stops_configuration(self):
        (self.vcpkg/'ports/openssl/portfile.cmake').write_text('changed', encoding='utf-8')
        with self.assertRaisesRegex(ValueError, 'openssl'):
            ci.cpp_release_options(self.source, self.build, self.vcpkg, 'x64-linux')

    def test_local_aot_release_and_candidate_both_disable_pdb(self):
        targets = ET.parse(ROOT/'xutils-dotnet/Directory.Build.targets')
        group, = [g for g in targets.findall('PropertyGroup') if g.find('NativeDebugSymbols') is not None]
        for value in ('Release', 'PublishAot', 'win-x64'):
            self.assertIn(value, group.attrib['Condition'])
        self.assertEqual(group.findtext('NativeDebugSymbols'), 'false')
        self.assertEqual(group.findtext('DebugType'), 'none')
        build = object.__new__(ci.Build)
        build.net_driver = self.source
        with patch.object(ci, 'WIN', True), patch.object(build, 'run') as run:
            build.publish_dotnet('tool.csproj', self.build)
        self.assertIn('-p:NativeDebugSymbols=false', run.call_args.args[0])

    @unittest.skipUnless(os.name == 'nt' and shutil.which('cl'), '需要 Windows x64 MSVC 开发环境')
    def test_msvc_emits_relative_codeview_object_and_file_macro(self):
        args, _, _ = self.options('x64-windows-static')
        source = self.source/'probe.cpp'
        source.write_text('const char *path = __FILE__;\n', encoding='ascii')
        obj = self.build/'probe.obj'
        flags = args[-1].split('=', 1)[1]
        subprocess.run(['cl', '/nologo', '/c', '/Z7', str(source), '/Fo'+str(obj)],
                       cwd=self.build, env=dict(os.environ, _CL_=flags), check=True, timeout=30)
        data = obj.read_bytes()
        privacy.check_binary(data, obj.name)
        self.assertNotIn(str(self.source).encode(), data)
        self.assertIn(rb'.\src\probe.cpp', data)
        self.assertIn(rb'.\out\probe.obj', data)


if __name__ == '__main__':
    unittest.main()
