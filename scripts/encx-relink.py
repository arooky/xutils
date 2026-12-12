"""Encx Windows 原对象重链接入口：在 VS x64 Native Tools 环境中运行。"""
import argparse
from pathlib import Path
import subprocess

p = argparse.ArgumentParser(description=__doc__)
p.add_argument('--link',type=Path,required=True,help='已安装且获授权的Microsoft x64 link.exe绝对路径')
p.add_argument('--iconv',type=Path,required=True,help='原版或修改后重建的 iconv.lib（静态库或 DLL 导入库）')
p.add_argument('--charset',type=Path,help='可替换 charset.lib，默认使用包内配套库')
p.add_argument('--output',type=Path,required=True,help='新输出文件，不能覆盖已有文件')
a = p.parse_args()
if not a.link.is_absolute() or not a.iconv.is_absolute() or not a.output.is_absolute():
    raise ValueError('路径须显式绝对路径')
if a.charset and not a.charset.is_absolute():raise ValueError('charset 路径须为绝对路径')
if a.output.exists():raise ValueError('输出已存在，拒绝覆盖')
base = Path(__file__).resolve().parent
charset = a.charset or (base/'charset.lib' if (base/'charset.lib').is_file() else base/'charset-debug.lib')
command = [str(a.link),'/NOLOGO','/INCREMENTAL:NO','/MACHINE:X64','/SUBSYSTEM:CONSOLE',
           '/OUT:'+str(a.output),'/MANIFEST:EMBED',"/MANIFESTUAC:level='asInvoker' uiAccess='false'",
           *[str(base/n) for n in ('main.obj','run.obj','utf8.obj','execute.obj',
                                  'encx_core.lib','encx_output.lib','CLI11.lib')],
           str(a.iconv),str(charset),
           'bcrypt.lib','kernel32.lib','user32.lib','gdi32.lib','winspool.lib','shell32.lib',
           'ole32.lib','oleaut32.lib','uuid.lib','comdlg32.lib','advapi32.lib']
subprocess.run(command,check=True,cwd=base)
